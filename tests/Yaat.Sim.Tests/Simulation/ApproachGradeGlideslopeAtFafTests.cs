using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3116: the approach grade's glideslope offset is measured as the aircraft crosses the final approach fix (on a
/// visual, at the FAF's distance), not where it established on final. KFAT 29R's FAF (STORI) is 4.43 nm from the landing
/// threshold; both aircraft establish 12-16 nm out well below the glideslope and are on it by the FAF.
/// </summary>
public class ApproachGradeGlideslopeAtFafTests
{
    public ApproachGradeGlideslopeAtFafTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void IlsJoinedFromBelow_IsGradedOnTheGlideslopeAtTheFaf()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 270 030 I29RY").Success);

        h.TickUntilFafSample(600);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        double establishedNm = GeoMath.DistanceNm(
            new LatLon(score.EstablishedLat, score.EstablishedLon),
            LandingThreshold.Resolve(h.Runway, h.Layout)
        );
        Assert.True(establishedNm > 8.0, $"established {establishedNm:F1} nm out; the case needs an establishment well outside the FAF");
        Assert.True(h.InsideFaf(h.Aircraft));
        Assert.Equal("A", ApproachEvaluator.ComputeGrade(score));
    }

    [Fact]
    public void VisualEstablishedFarOut_IsGradedOnTheGlideslopeAtTheFafDistance()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 16.4, offsetNm: 0, magneticHeading: 293, altitudeFt: 4200);
        h.Aircraft.Approach.HasReportedFieldInSight = true;
        CommandResult cva = h.Engine.SendCommand(FatFinalHarness.Callsign, "CVA 29R");
        Assert.True(cva.Success, cva.Message);

        h.TickUntilFafSample(600);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.StartsWith("VIS", score.ApproachId, StringComparison.Ordinal);
        Assert.True(h.InsideFaf(h.Aircraft));
        Assert.Equal("A", ApproachEvaluator.ComputeGrade(score));
    }

    /// <summary>Established well outside the FAF: the sample is the first tick inside it, and the establishment value is kept.</summary>
    [Fact]
    public void EstablishedBeforeTheFaf_IsSampledOnTheFirstTickInsideTheFaf()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 270 030 I29RY").Success);

        bool insideBefore = h.TickUntilFafSample(600);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        double sample = Assert.NotNull(score.GlideSlopeDeviationAtFafFt);
        Assert.False(insideBefore, "the aircraft was inside the FAF a tick before the sample");
        Assert.True(h.InsideFaf(h.Aircraft));
        Assert.InRange(sample, -100.0, 100.0);
        Assert.True(
            score.GlideSlopeDeviationFt < -500.0,
            $"establishment GS {score.GlideSlopeDeviationFt:F0} ft; the field keeps the establishment value"
        );
    }

    /// <summary>
    /// A PTACF S-turn that crosses the FAF before it is established is sampled on its establishment tick inside the FAF, not
    /// at the crossing.
    /// </summary>
    [Fact]
    public void EstablishedInsideTheFaf_IsSampledOnTheEstablishmentTick()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 4.6, offsetNm: 1, magneticHeading: 263, altitudeFt: 1800);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTACF 263 018 I29RY").Success);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 300);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.True(h.InsideFaf(h.Aircraft), "the case needs an establishment inside the FAF");
        double sample = Assert.NotNull(score.GlideSlopeDeviationAtFafFt);
        Assert.Equal(score.GlideSlopeDeviationFt, sample);
        Assert.InRange(sample, 300.0, 500.0);
        Assert.Equal("F", ApproachEvaluator.ComputeGrade(score));
    }

    /// <summary>
    /// An approach broken off on a heading outside the FAF never has its glideslope sampled, so it gets no letter grade: the
    /// report and the landing line read n/a, though its establishment glideslope would have cost two demerits.
    /// </summary>
    [Fact]
    public void BrokenOffBeforeTheFaf_IsReportedWithNoGrade()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 270 030 I29RY").Success);
        h.TickUntil(ac => ac.ActiveApproachScore is not null, 600);
        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);

        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "FH 200").Success);
        h.TickUntil(_ => false, 60);

        Assert.False(h.InsideFaf(h.Aircraft));
        Assert.Null(score.GlideSlopeDeviationAtFafFt);
        Assert.True(score.GlideSlopeDeviationFt < -500.0, $"establishment GS {score.GlideSlopeDeviationFt:F0} ft");
        var evaluator = new ApproachEvaluator();
        evaluator.RecordEstablishment(score, []);
        ApproachReportData report = evaluator.BuildReport(600);
        Assert.Equal("n/a", Assert.Single(report.Approaches).Grade);
        Assert.Equal("N/A", report.OverallGrade);
        Assert.Matches(@"Grade: n/a \(GS n/a, GS -\d+ft below at the intercept\)", ApproachEvaluator.FormatLandingBroadcast(score));
    }

    /// <summary>
    /// A score left by an approach broken off outside the FAF is not sampled by a later final approach to the same runway
    /// that is inside the FAF but not yet established.
    /// </summary>
    [Fact]
    public void ReVectoredAfterABreakOff_DoesNotSampleTheOldScoreBeforeEstablishing()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 270 030 I29RY").Success);
        h.TickUntil(ac => ac.ActiveApproachScore is not null, 600);
        ApproachScore abandoned = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "FH 200").Success);
        h.TickUntil(ac => ac.Phases?.CurrentPhase is not FinalApproachPhase, 60);
        Assert.Same(abandoned, h.Aircraft.ActiveApproachScore);

        h.Reposition(alongNm: 4.6, offsetNm: 1, magneticHeading: 263, altitudeFt: 1800);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTACF 263 018 I29RY").Success);
        bool unestablishedInside = false;
        for (int t = 0; (t < 300) && ReferenceEquals(h.Aircraft.ActiveApproachScore, abandoned); t++)
        {
            h.Engine.TickOneSecond();
            unestablishedInside |=
                (h.Aircraft.Phases?.CurrentPhase is FinalApproachPhase)
                && ReferenceEquals(h.Aircraft.ActiveApproachScore, abandoned)
                && h.InsideFaf(h.Aircraft);
        }

        Assert.True(unestablishedInside, "the case needs the new final approach inside the FAF before it establishes");
        Assert.Null(abandoned.GlideSlopeDeviationAtFafFt);
    }

    /// <summary>A final approach that is not established does not sample a score it finds already set.</summary>
    [Fact]
    public void UnestablishedFinal_DoesNotSampleTheScore() => Assert.Null(SampleOnFinal("29R", resumed: false, magneticHeading: 233));

    /// <summary>A resumed final approach does not sample a score for another runway.</summary>
    [Fact]
    public void ScoreForAnotherRunway_IsNotSampled() => Assert.Null(SampleOnFinal("29L", resumed: true, magneticHeading: null));

    /// <summary>A resumed final approach inside the FAF samples the score for its runway: the control for the two above.</summary>
    [Fact]
    public void ResumedFinal_SamplesTheScoreForItsRunway() => Assert.NotNull(SampleOnFinal("29R", resumed: true, magneticHeading: null));

    /// <summary>A landed approach keeps the sample taken at the FAF: nothing writes it after the landing.</summary>
    [Fact]
    public void LandedApproach_KeepsTheSampleTakenAtTheFaf()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 270 030 I29RY").Success);
        h.TickUntilFafSample(600);
        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        double atFaf = Assert.NotNull(score.GlideSlopeDeviationAtFafFt);
        CommandResult cland = h.Engine.SendCommand(FatFinalHarness.Callsign, "CLAND");
        Assert.True(cland.Success, cland.Message);

        h.TickUntil(_ => score.LandedAtSeconds is not null, 600);
        h.TickUntil(_ => false, 30);

        Assert.NotNull(score.LandedAtSeconds);
        Assert.Null(h.Aircraft.ActiveApproachScore);
        Assert.Equal(atFaf, score.GlideSlopeDeviationAtFafFt);
    }

    /// <summary>The landing score's FAF sample is the one stored, so the report grades what the landing line printed.</summary>
    [Fact]
    public void RecordLanding_CopiesTheLandingScoresFafSample()
    {
        var evaluator = new ApproachEvaluator();
        evaluator.RecordEstablishment(GradedScore(null, "29R"), []);
        ApproachScore landed = GradedScore(-20.0, "29R");
        landed.LandedAtSeconds = 300;

        evaluator.RecordLanding(landed);

        ScoredApproach approach = Assert.Single(evaluator.BuildReport(300).Approaches);
        Assert.Equal(-20.0, approach.Score.GlideSlopeDeviationAtFafFt);
        Assert.Equal("A", approach.Grade);
    }

    /// <summary>A landing score with no FAF sample replaces a stored one, so report and landing line both read n/a.</summary>
    [Fact]
    public void RecordLanding_WithNoFafSample_IsNotGraded()
    {
        var evaluator = new ApproachEvaluator();
        evaluator.RecordEstablishment(GradedScore(-20.0, "29R"), []);
        ApproachScore landed = GradedScore(null, "29R");
        landed.LandedAtSeconds = 300;

        evaluator.RecordLanding(landed);

        ScoredApproach approach = Assert.Single(evaluator.BuildReport(300).Approaches);
        Assert.Null(approach.Score.GlideSlopeDeviationAtFafFt);
        Assert.Equal("n/a", approach.Grade);
        Assert.Contains("Grade: n/a", ApproachEvaluator.FormatLandingBroadcast(landed), StringComparison.Ordinal);
    }

    /// <summary>A runway with no published FAF (KSFO 01L) is sampled at the five-mile fallback.</summary>
    [Fact]
    public void RunwayWithoutAFaf_IsSampledAtFiveMiles()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(
            new FinalPlacement
            {
                AirportId = "SFO",
                RunwayId = "01L",
                AlongNm = 8,
                OffsetNm = 0,
                AltitudeFt = 2500,
            }
        );
        Assert.Null(ApproachGateDatabase.GetFafDistanceNm("SFO", "01L", LandingThreshold.DisplacementFt(h.Runway, h.Layout) / GeoMath.FeetPerNm));
        h.Aircraft.Approach.HasReportedFieldInSight = true;
        CommandResult cva = h.Engine.SendCommand(FatFinalHarness.Callsign, "CVA 01L");
        Assert.True(cva.Success, cva.Message);

        bool insideBefore = h.TickUntilFafSample(600);

        Assert.NotNull(h.Aircraft.ActiveApproachScore?.GlideSlopeDeviationAtFafFt);
        Assert.False(insideBefore, "the aircraft was inside five miles a tick before the sample");
        Assert.InRange(h.DistanceToThresholdNm(), 4.75, 5.05);
    }

    /// <summary>The RNAV to 29R is sampled at the runway's table FAF, the one the ILS publishes.</summary>
    [Fact]
    public void DifferentProcedure_IsSampledAtTheRunwaysTableFaf()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        CommandResult ptac = h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 270 030 R29R");
        Assert.True(ptac.Success, ptac.Message);

        bool insideBefore = h.TickUntilFafSample(600);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.StartsWith("R29R", score.ApproachId, StringComparison.Ordinal);
        Assert.NotNull(score.GlideSlopeDeviationAtFafFt);
        Assert.False(insideBefore, "the aircraft was inside the table FAF a tick before the sample");
        double fafNm = Assert.NotNull(
            ApproachGateDatabase.GetFafDistanceNm("FAT", "29R", LandingThreshold.DisplacementFt(h.Runway, h.Layout) / GeoMath.FeetPerNm)
        );
        Assert.InRange(h.DistanceToThresholdNm(), fafNm - 0.25, fafNm + 0.05);
    }

    /// <summary>
    /// YAAT-3137: an approach whose final course is offset from the runway centerline (KDCA X19, the LDA-coded course whose FAF
    /// BESSE is about 2.7 nm off the runway 19 extended centerline) is sampled while established on that course, where it crosses
    /// the runway table's FAF distance (5.74 nm, H19-Z's SUNEY, the table's pick for runway 19) from the landing threshold.
    /// </summary>
    [Fact]
    public void OffsetCourseApproach_IsGradedAtTheRunwaysTableFafDistance()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(
            new FinalPlacement
            {
                AirportId = "DCA",
                RunwayId = "19",
                AlongNm = 8,
                OffsetNm = 0,
                AltitudeFt = 2700,
            }
        );
        double displacementNm = LandingThreshold.DisplacementFt(h.Runway, h.Layout) / GeoMath.FeetPerNm;
        double fafNm = Assert.NotNull(ApproachGateDatabase.GetFafDistanceNm("DCA", "19", displacementNm));
        (double lat, double lon) = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("BESSE"));
        var besse = new LatLon(lat, lon);
        Assert.InRange(fafNm, 5.727, 5.747);
        TrueHeading course = new MagneticHeading(147).ToTrue(h.Aircraft.Declination);
        LatLon start = GeoMath.ProjectPoint(besse, new TrueHeading(course.Degrees + 180.0), 3.5);
        h.Aircraft.Position = start;
        h.Aircraft.TrueHeading = course;
        h.Aircraft.TrueTrack = course;
        h.Aircraft.DeclinationCachePosition = start;
        CommandResult ptac = h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 147 027 X19");
        Assert.True(ptac.Success, ptac.Message);

        LatLon? sampledAt = null;
        for (int t = 0; (t < 600) && (h.Aircraft.ActiveApproachScore?.GlideSlopeDeviationAtFafFt is null); t++)
        {
            // A phase reads the position the tick starts from: the sampling tick's start is where the sample was taken.
            sampledAt = h.Aircraft.Position;
            h.Engine.TickOneSecond();
        }

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.StartsWith("X19", score.ApproachId, StringComparison.Ordinal);
        Assert.NotNull(score.GlideSlopeDeviationAtFafFt);
        LatLon sample = Assert.NotNull(sampledAt);
        double toThresholdNm = GeoMath.DistanceNm(sample, LandingThreshold.Resolve(h.Runway, h.Layout));
        Assert.InRange(toThresholdNm, fafNm - 0.1, fafNm + 0.1);
        var pavementThreshold = new LatLon(h.Runway.ThresholdLatitude, h.Runway.ThresholdLongitude);
        double offCenterlineNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(sample, pavementThreshold, h.Runway.TrueHeading));
        Assert.True(offCenterlineNm > 0.5, $"sampled {offCenterlineNm:F2} nm off the runway centerline");
    }

    /// <summary>A forced PTACF is graded on the glideslope at the FAF too; the forced demerits still apply.</summary>
    [Fact]
    public void ForcedPtac_IsGradedOnTheGlideslopeAtTheFaf()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTACF 270 030 I29RY").Success);

        h.TickUntilFafSample(600);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.True(score.WasForced);
        Assert.InRange(Assert.NotNull(score.GlideSlopeDeviationAtFafFt), -100.0, 100.0);
        Assert.Equal("F", ApproachEvaluator.ComputeGrade(score));
    }

    /// <summary>A runway with no published FAF (KSFO 01L) writes nothing while the aircraft is outside the five-mile fallback.</summary>
    [Fact]
    public void RunwayWithoutAFaf_OutsideFiveMiles_WritesNothing()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(
            new FinalPlacement
            {
                AirportId = "SFO",
                RunwayId = "01L",
                AlongNm = 8,
                OffsetNm = 0,
                AltitudeFt = 2500,
            }
        );
        h.Aircraft.Approach.HasReportedFieldInSight = true;
        CommandResult cva = h.Engine.SendCommand(FatFinalHarness.Callsign, "CVA 01L");
        Assert.True(cva.Success, cva.Message);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 120);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.True(h.DistanceToThresholdNm() > 5.1, $"{h.DistanceToThresholdNm():F2} nm out");
        Assert.Null(score.GlideSlopeDeviationAtFafFt);
    }

    /// <summary>
    /// One tick of a FinalApproachPhase on KFAT 29R, 4 nm out (inside the FAF), with a score for <paramref name="scoreRunwayId"/>
    /// already set; <paramref name="resumed"/> builds it as a resume copy (already established). Returns the FAF sample.
    /// </summary>
    private static double? SampleOnFinal(string scoreRunwayId, bool resumed, double? magneticHeading)
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(
            new FinalPlacement
            {
                AlongNm = 4.0,
                OffsetNm = 0,
                MagneticHeading = magneticHeading,
                AltitudeFt = 1500,
            }
        );
        Assert.True(h.InsideFaf(h.Aircraft));
        h.Aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I29RY",
                AirportCode = "FAT",
                RunwayId = "29R",
                FinalApproachCourse = h.Runway.TrueHeading,
            },
        };
        ApproachScore score = GradedScore(null, scoreRunwayId);
        h.Aircraft.ActiveApproachScore = score;
        var phase = new FinalApproachPhase { SkipInterceptCheck = resumed };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = h.Aircraft,
            Targets = h.Aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            Runway = h.Runway,
            FieldElevation = h.Runway.ElevationFt,
            GroundLayout = h.Layout,
            Logger = NullLogger.Instance,
            ScenarioElapsedSeconds = 120.0,
        };

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        Assert.Same(score, h.Aircraft.ActiveApproachScore);
        return score.GlideSlopeDeviationAtFafFt;
    }

    private static ApproachScore GradedScore(double? gsAtFafFt, string runwayId) =>
        new()
        {
            Callsign = FatFinalHarness.Callsign,
            AircraftType = "B738",
            ApproachId = "I29RY",
            RunwayId = runwayId,
            AirportCode = "FAT",
            IsInterceptAngleLegal = true,
            IsInterceptDistanceLegal = true,
            GlideSlopeDeviationAtFafFt = gsAtFafFt,
        };
}
