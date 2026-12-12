using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3141: 7110.65 5-9-1 has the arrival vectored to intercept the final approach course at an altitude not above the
/// glideslope nor below the minimum glideslope intercept altitude. The approach grade judges the altitude where InterceptCoursePhase
/// captured the localizer of a vectored ILS: more than one dot (0.35 degrees, never under 100 ft) above the glideslope is +2, more
/// than 100 ft under the chart's glideslope intercept altitude is +2. KFAT I29RY's glideslope intercept altitude is SANGO's
/// (the IF) second altitude, 1800 ft.
/// </summary>
public class ApproachGradeInterceptAltitudeTests
{
    private const double JoinNm = 10.0;
    private const double SpawnAlongNm = 11.5;
    private const double SpawnOffsetNm = 2.0;

    public ApproachGradeInterceptAltitudeTests() => TestVnasData.EnsureInitialized();

    /// <summary>Case a: joined 10 nm out 500 ft above the glideslope, over one dot: the intercept term adds exactly 2 demerits.</summary>
    [Fact]
    public void JoinedAboveTheGlideslopeByMoreThanOneDot_AddsTwoDemerits()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        FatFinalHarness h = PtacAt(GlideslopeAltitudeAtJoin() + 500, "I29RY");

        ApproachScore score = GradedAtTheFaf(h);

        double deviation = Assert.NotNull(score.GlideSlopeDeviationAtInterceptFt);
        Assert.InRange(deviation, 400.0, 600.0);
        Assert.True(deviation > OneDotFt(score.InterceptDistanceNm), $"{deviation:F0} ft at {score.InterceptDistanceNm:F2} nm");
        string baseGrade = GradeWithoutTheIntercept(score);
        Assert.Contains(baseGrade, CleanGrades);
        Assert.Equal("D", ApproachEvaluator.ComputeGrade(score));
        Assert.Contains("ft above at the intercept", ApproachEvaluator.FormatLandingBroadcast(score), StringComparison.Ordinal);
    }

    /// <summary>Case b: joined 100 ft below the glideslope, above the chart minimum: no intercept demerit.</summary>
    [Fact]
    public void JoinedBelowTheGlideslopeAboveTheMinimum_HasNoInterceptDemerit()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        FatFinalHarness h = PtacAt(GlideslopeAltitudeAtJoin() - 100, "I29RY");

        ApproachScore score = GradedAtTheFaf(h);

        double deviation = Assert.NotNull(score.GlideSlopeDeviationAtInterceptFt);
        Assert.InRange(deviation, -250.0, 0.0);
        Assert.Equal(ChartGlideSlopeInterceptAltitudeFt(), score.MinGlideSlopeInterceptAltitudeFt);
        Assert.True(Assert.NotNull(score.InterceptAltitudeFt) > ChartGlideSlopeInterceptAltitudeFt());
        Assert.Equal(GradeWithoutTheIntercept(score), ApproachEvaluator.ComputeGrade(score));
    }

    /// <summary>Case c: joined 150 ft above the glideslope at 10 nm, under one dot (about 370 ft there): no demerit.</summary>
    [Fact]
    public void JoinedAboveTheGlideslopeUnderOneDot_HasNoInterceptDemerit()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        FatFinalHarness h = PtacAt(GlideslopeAltitudeAtJoin() + 150, "I29RY");

        ApproachScore score = GradedAtTheFaf(h);

        double deviation = Assert.NotNull(score.GlideSlopeDeviationAtInterceptFt);
        Assert.InRange(deviation, 0.0, 300.0);
        Assert.True(deviation < OneDotFt(score.InterceptDistanceNm), $"{deviation:F0} ft at {score.InterceptDistanceNm:F2} nm");
        Assert.Equal(GradeWithoutTheIntercept(score), ApproachEvaluator.ComputeGrade(score));
    }

    /// <summary>Case d: joined 200 ft under I29RY's glideslope intercept altitude: +2.</summary>
    [Fact]
    public void JoinedBelowTheGlideslopeInterceptAltitude_AddsTwoDemerits()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        double minimumFt = ChartGlideSlopeInterceptAltitudeFt();
        FatFinalHarness h = PtacAt(minimumFt - 200, "I29RY");

        ApproachScore score = GradedAtTheFaf(h);

        Assert.Equal(minimumFt, score.MinGlideSlopeInterceptAltitudeFt);
        Assert.InRange(Assert.NotNull(score.InterceptAltitudeFt), minimumFt - 250, minimumFt - 150);
        Assert.Contains(GradeWithoutTheIntercept(score), CleanGrades);
        Assert.Equal("D", ApproachEvaluator.ComputeGrade(score));
    }

    /// <summary>Case e: a CVA visual join from a heading captures through InterceptCoursePhase, and is not graded for altitude.</summary>
    [Fact]
    public void VisualJoin_SetsNoInterceptField()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 12, offsetNm: 3, magneticHeading: 260, altitudeFt: 4000);
        h.Aircraft.Approach.HasReportedFieldInSight = true;
        CommandResult cva = h.Engine.SendCommand(FatFinalHarness.Callsign, "FH 260, CVA 29R");
        Assert.True(cva.Success, cva.Message);
        Assert.Equal("InterceptCourse", h.Aircraft.Phases?.CurrentPhase?.Name);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 600);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.StartsWith("VIS", score.ApproachId, StringComparison.Ordinal);
        Assert.NotNull(h.Aircraft.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);
        Assert.Null(score.GlideSlopeDeviationAtInterceptFt);
        Assert.Null(score.InterceptAltitudeFt);
        Assert.Null(score.MinGlideSlopeInterceptAltitudeFt);
    }

    /// <summary>Case f: a snapshot taken after the capture and restored before establishment keeps the capture's altitude.</summary>
    [Fact]
    public void SnapshotAfterTheCapture_KeepsTheInterceptAltitude()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        FatFinalHarness h = PtacAt(GlideslopeAltitudeAtJoin() + 500, "I29RY");
        h.TickUntil(ac => ac.Phases?.ActiveApproach?.InterceptCaptureDistanceNm is not null, 600);
        ApproachClearance captured = Assert.IsType<ApproachClearance>(h.Aircraft.Phases?.ActiveApproach);
        double deviation = Assert.NotNull(captured.InterceptCaptureGsDeviationFt);
        Assert.Null(h.Aircraft.ActiveApproachScore);

        string json = JsonSerializer.Serialize(h.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        h.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);

        AircraftState restored = Assert.IsType<AircraftState>(h.Engine.FindAircraft(FatFinalHarness.Callsign));
        ApproachClearance clearance = Assert.IsType<ApproachClearance>(restored.Phases?.ActiveApproach);
        Assert.Equal("I29RY", Assert.IsType<CifpApproachProcedure>(clearance.Procedure).ApproachId);
        Assert.Equal(deviation, clearance.InterceptCaptureGsDeviationFt);
        Assert.Equal(ChartGlideSlopeInterceptAltitudeFt(), clearance.InterceptCaptureMinGsInterceptFt);
        for (int t = 0; (t < 600) && (restored.ActiveApproachScore is null); t++)
        {
            h.Engine.TickOneSecond();
        }

        ApproachScore score = Assert.IsType<ApproachScore>(restored.ActiveApproachScore);
        Assert.Equal(deviation, score.GlideSlopeDeviationAtInterceptFt);
        Assert.Equal(ChartGlideSlopeInterceptAltitudeFt(), score.MinGlideSlopeInterceptAltitudeFt);
    }

    /// <summary>
    /// Determinism: a snapshot restored between the clearance and the capture re-resolves the clearance's procedure from nav
    /// data; the capture reads the minimum from it, and the approach grades as the uninterrupted run does.
    /// </summary>
    [Fact]
    public void SnapshotBeforeTheCapture_ReadsTheMinimumAndGradesAsUninterrupted()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        string uninterrupted = ApproachEvaluator.ComputeGrade(GradedAtTheFaf(PtacAt(ChartGlideSlopeInterceptAltitudeFt() - 200, "I29RY")));

        FatFinalHarness h = PtacAt(ChartGlideSlopeInterceptAltitudeFt() - 200, "I29RY");
        string json = JsonSerializer.Serialize(h.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        h.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState restored = Assert.IsType<AircraftState>(h.Engine.FindAircraft(FatFinalHarness.Callsign));
        ApproachClearance clearance = Assert.IsType<ApproachClearance>(restored.Phases?.ActiveApproach);
        Assert.Equal("I29RY", Assert.IsType<CifpApproachProcedure>(clearance.Procedure).ApproachId);
        Assert.Null(clearance.InterceptCaptureDistanceNm);
        for (int t = 0; (t < 900) && (restored.ActiveApproachScore?.GlideSlopeDeviationAtFafFt is null); t++)
        {
            h.Engine.TickOneSecond();
        }

        ApproachScore score = Assert.IsType<ApproachScore>(restored.ActiveApproachScore);
        Assert.Equal(ChartGlideSlopeInterceptAltitudeFt(), score.MinGlideSlopeInterceptAltitudeFt);
        Assert.Equal("D", uninterrupted);
        Assert.Equal(uninterrupted, ApproachEvaluator.ComputeGrade(score));
    }

    /// <summary>An ILS captured on a JFAC join with no approach clearance in force, then cleared in place: no intercept fields.</summary>
    [Fact]
    public void JoinWithoutAnApproachClearance_CarriesNoInterceptFields()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        int altitudeFt = (int)Math.Round((GlideslopeAltitudeAtJoin() + 500) / 100.0) * 100;
        var h = FatFinalHarness.Build(alongNm: SpawnAlongNm, offsetNm: SpawnOffsetNm, magneticHeading: 270, altitudeFt: altitudeFt);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "JFAC I29RY").Success);
        h.TickUntil(ac => ac.Phases?.ActiveApproach?.InterceptCaptureDistanceNm is not null, 600);
        Assert.True(Assert.IsType<ApproachClearance>(h.Aircraft.Phases?.ActiveApproach).InterceptCapturedOnJoin);

        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP I29RY").Success);
        h.TickUntil(ac => ac.ActiveApproachScore is not null, 600);

        AssertNoInterceptFields(Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore));
    }

    /// <summary>A vectored RNAV (no glideslope) capture carries no intercept fields.</summary>
    [Fact]
    public void VectoredRnav_CarriesNoInterceptFields()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        FatFinalHarness h = PtacAt(GlideslopeAltitudeAtJoin() + 500, "R29R");
        h.TickUntil(ac => ac.ActiveApproachScore is not null, 600);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.StartsWith("R", score.ApproachId, StringComparison.Ordinal);
        Assert.NotNull(h.Aircraft.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);
        AssertNoInterceptFields(score);
    }

    [Fact]
    public void JustOverOneDotAtTenMiles_IsGradedAbove() =>
        Assert.Equal("D", ApproachEvaluator.ComputeGrade(HandBuilt(10, 372, null, null, gsAtFafFt: 0.0)));

    [Fact]
    public void JustUnderOneDotAtTenMiles_IsNotGraded() =>
        Assert.Equal("A", ApproachEvaluator.ComputeGrade(HandBuilt(10, 370, null, null, gsAtFafFt: 0.0)));

    /// <summary>One dot at 2 nm is about 74 ft; the 100 ft floor applies, so 120 ft above is graded.</summary>
    [Fact]
    public void AboveTheFloorAtTwoMiles_IsGradedAbove() =>
        Assert.Equal("D", ApproachEvaluator.ComputeGrade(HandBuilt(2, 120, null, null, gsAtFafFt: 0.0)));

    [Fact]
    public void ExactlyAHundredFeetUnderTheMinimum_IsNotGraded() =>
        Assert.Equal("A", ApproachEvaluator.ComputeGrade(HandBuilt(10, -1800, 1700, 1800, gsAtFafFt: 0.0)));

    [Fact]
    public void MoreThanAHundredFeetUnderTheMinimum_IsGradedBelow() =>
        Assert.Equal("D", ApproachEvaluator.ComputeGrade(HandBuilt(10, -1801, 1699, 1800, gsAtFafFt: 0.0)));

    /// <summary>Owner ruling: no FAF sample with a breached intercept is graded on the intercept terms, and the line says so.</summary>
    [Fact]
    public void NoFafSampleWithABreachedIntercept_IsGradedD()
    {
        ApproachScore score = HandBuilt(10, 500, null, null, gsAtFafFt: null);
        Assert.Equal("D", ApproachEvaluator.ComputeGrade(score));
        Assert.Contains(
            "Grade: D (GS n/a, GS +500ft above at the intercept)",
            ApproachEvaluator.FormatLandingBroadcast(score),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void NoFafSampleAndNoBreach_IsNotGraded() =>
        Assert.Equal(ApproachEvaluator.NoGrade, ApproachEvaluator.ComputeGrade(HandBuilt(10, 100, 3600, 1800, gsAtFafFt: null)));

    /// <summary>RecordLanding copies the landing score's intercept fields onto the stored score, and the grade follows them.</summary>
    [Fact]
    public void RecordLanding_CopiesTheLandingScoresInterceptFields()
    {
        var evaluator = new ApproachEvaluator();
        evaluator.RecordEstablishment(HandBuilt(10, null, null, null, gsAtFafFt: 0.0), []);
        ApproachScore landed = HandBuilt(10, 500, 4000, 1800, gsAtFafFt: 0.0);
        landed.LandedAtSeconds = 400;

        evaluator.RecordLanding(landed);

        ScoredApproach stored = Assert.Single(evaluator.BuildReport(600).Approaches);
        Assert.NotSame(landed, stored.Score);
        Assert.Equal(500, stored.Score.GlideSlopeDeviationAtInterceptFt);
        Assert.Equal(4000, stored.Score.InterceptAltitudeFt);
        Assert.Equal(1800, stored.Score.MinGlideSlopeInterceptAltitudeFt);
        Assert.Equal("D", stored.Grade);
    }

    private static readonly string[] CleanGrades = ["A", "B"];

    private static void AssertNoInterceptFields(ApproachScore score)
    {
        Assert.Null(score.GlideSlopeDeviationAtInterceptFt);
        Assert.Null(score.InterceptAltitudeFt);
        Assert.Null(score.MinGlideSlopeInterceptAltitudeFt);
    }

    /// <summary>
    /// A legal, unforced score captured <paramref name="distanceNm"/> out, <paramref name="gsAtFafFt"/> off the glideslope at the
    /// FAF (null: no FAF sample).
    /// </summary>
    private static ApproachScore HandBuilt(double distanceNm, double? deviationFt, double? altitudeFt, double? minimumFt, double? gsAtFafFt) =>
        new()
        {
            Callsign = FatFinalHarness.Callsign,
            AircraftType = "B738",
            ApproachId = "I29RY",
            RunwayId = "29R",
            AirportCode = "FAT",
            IsInterceptAngleLegal = true,
            IsInterceptDistanceLegal = true,
            InterceptDistanceNm = distanceNm,
            GlideSlopeDeviationAtFafFt = gsAtFafFt,
            GlideSlopeDeviationAtInterceptFt = deviationFt,
            InterceptAltitudeFt = altitudeFt,
            MinGlideSlopeInterceptAltitudeFt = minimumFt,
        };

    /// <summary>
    /// A B738 on a 270 heading cleared PTAC <paramref name="approachId"/> at <paramref name="altitudeFt"/>, rounded to the
    /// clearance's hundreds.
    /// </summary>
    private static FatFinalHarness PtacAt(double altitudeFt, string approachId)
    {
        int hundreds = (int)Math.Round(altitudeFt / 100.0);
        var h = FatFinalHarness.Build(alongNm: SpawnAlongNm, offsetNm: SpawnOffsetNm, magneticHeading: 270, altitudeFt: hundreds * 100);
        CommandResult ptac = h.Engine.SendCommand(FatFinalHarness.Callsign, $"PTAC 270 {hundreds:000} {approachId}");
        Assert.True(ptac.Success, ptac.Message);
        return h;
    }

    private static ApproachScore GradedAtTheFaf(FatFinalHarness h)
    {
        h.TickUntilFafSample(900);
        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.NotNull(score.GlideSlopeDeviationAtFafFt);
        Assert.InRange(score.InterceptDistanceNm, JoinNm - 1.5, JoinNm + 1.5);
        return score;
    }

    /// <summary>The glideslope altitude a B738 flies 10 nm from the 29R threshold.</summary>
    private static double GlideslopeAltitudeAtJoin()
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("FAT", "29R"));
        return GlideSlopeGeometry.AltitudeAtDistance(JoinNm, runway.ElevationFt, AircraftCategory.Jet);
    }

    private static double OneDotFt(double distanceNm) => Math.Max(100.0, distanceNm * 6076.12 * Math.Tan(0.35 * Math.PI / 180.0));

    /// <summary>I29RY's glideslope intercept altitude read straight from the committed CIFP: the GlideSlopeIntercept leg's second altitude.</summary>
    private static double ChartGlideSlopeInterceptAltitudeFt()
    {
        CifpApproachProcedure procedure = CifpParser
            .ParseApproaches(TestVnasData.GetCifpPath()!, "KFAT")
            .Single(p => p.ApproachId.Equals("I29RY", StringComparison.Ordinal));
        CifpLeg leg = procedure.CommonLegs.First(l => l.Altitude is { Type: CifpAltitudeRestrictionType.GlideSlopeIntercept });
        return Assert.NotNull(leg.Altitude?.Altitude2Ft);
    }

    /// <summary>The grade of the same score with its intercept altitude fields cleared, restoring them after.</summary>
    private static string GradeWithoutTheIntercept(ApproachScore score)
    {
        (double? deviation, double? altitude, double? minimum) = (
            score.GlideSlopeDeviationAtInterceptFt,
            score.InterceptAltitudeFt,
            score.MinGlideSlopeInterceptAltitudeFt
        );
        score.GlideSlopeDeviationAtInterceptFt = null;
        score.InterceptAltitudeFt = null;
        score.MinGlideSlopeInterceptAltitudeFt = null;
        string grade = ApproachEvaluator.ComputeGrade(score);
        score.GlideSlopeDeviationAtInterceptFt = deviation;
        score.InterceptAltitudeFt = altitude;
        score.MinGlideSlopeInterceptAltitudeFt = minimum;
        return grade;
    }
}
