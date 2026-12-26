using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
/// <summary>
/// Tests that EF on a runway parallel to the active FinalApproachPhase performs a
/// 7110.65 §5-9-7 side-step retarget (no phase chain rebuild, no PatternEntry
/// teardrop) instead of the standard "fly to glideslope-TPA intercept" build.
///
/// Uses OAK 28L/28R: parallel pair, ~0.16 nm centerline separation, FAC 292°.
/// </summary>
public sealed class EfParallelSidestepTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly IDisposable _navDbScope;

    public EfParallelSidestepTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
        _navDbScope = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(MakeOak28R(), MakeOak28L()));
    }

    public void Dispose() => _navDbScope.Dispose();

    private static RunwayInfo MakeOak28R()
    {
        return TestRunwayFactory.Make(
            designator: "28R",
            airportId: "KOAK",
            thresholdLat: 37.72481,
            thresholdLon: -122.20472,
            endLat: 37.73046,
            endLon: -122.22220,
            heading: 292,
            elevationFt: 9,
            widthFt: 150
        );
    }

    private static RunwayInfo MakeOak28L()
    {
        return TestRunwayFactory.Make(
            designator: "28L",
            airportId: "KOAK",
            thresholdLat: 37.72227,
            thresholdLon: -122.20601,
            endLat: 37.72871,
            endLon: -122.22590,
            heading: 292,
            elevationFt: 9,
            widthFt: 150
        );
    }

    private static AircraftState MakeAircraftOnFinal28R(double altAgl, double distFromThresholdNm)
    {
        RunwayInfo rwy28R = MakeOak28R();
        // Project the aircraft along the reciprocal of 28R FAC (heading 112°) at the
        // requested distance from the 28R threshold. Aircraft is on the 28R extended
        // centerline, on FAC heading.
        var reciprocal = new TrueHeading((rwy28R.TrueHeading.Degrees + 180) % 360);
        (double Lat, double Lon) pos = GeoMath.ProjectPoint(rwy28R.ThresholdLatitude, rwy28R.ThresholdLongitude, reciprocal, distFromThresholdNm);

        return new AircraftState
        {
            Callsign = "N42416",
            AircraftType = "C172",
            Position = new LatLon(pos.Lat, pos.Lon),
            Altitude = rwy28R.ElevationFt + altAgl,
            TrueHeading = rwy28R.TrueHeading,
            IndicatedAirspeed = 90,
            IsOnGround = false,
            Phases = new PhaseList { AssignedRunway = rwy28R },
        };
    }

    private static PhaseContext BuildCtx(AircraftState ac, RunwayInfo rwy)
    {
        return new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = rwy,
            FieldElevation = rwy.ElevationFt,
            Logger = NullLogger.Instance,
        };
    }

    [Fact]
    public void EfOnParallel_OnFinal_SidestepsWithoutRebuilding()
    {
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 640, distFromThresholdNm: 1.5);

        // Install an active FinalApproachPhase + LandingPhase chain for 28R, mirroring
        // what an aircraft already on 28R short-final would have.
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        var finalApproach = new FinalApproachPhase();
        var landing = new LandingPhase();
        ac.Phases.Add(finalApproach);
        ac.Phases.Add(landing);
        ac.Phases.LandingClearance = ClearanceType.ClearedToLand;
        ac.Phases.ClearedRunwayId = "28R";
        ac.Phases.Start(BuildCtx(ac, rwy28R));

        // Now issue EF 28L — parallel runway sidestep.
        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, $"sidestep should succeed but got: {result.Message}");
        _output.WriteLine($"message: {result.Message}");

        // Phase chain must not be rebuilt — the same FinalApproachPhase instance is still active.
        Assert.Same(finalApproach, ac.Phases.CurrentPhase);
        Assert.Equal(2, ac.Phases.Phases.Count);

        // Assigned runway, destination, and clearance updated to 28L.
        Assert.Equal("28L", ac.Phases.AssignedRunway?.Designator);
        Assert.Equal("28L", ac.Procedure.DestinationRunway);
        Assert.Equal("28L", ac.Phases.ClearedRunwayId);
        Assert.Equal(ClearanceType.ClearedToLand, ac.Phases.LandingClearance);

        // Message says "Sidestep" not "Enter final".
        Assert.Contains("Sidestep", result.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// YAAT-3142: an established approach to 28R sidestepped to 28L before its FAF sample is graded at 28L's FAF: the score is
    /// retargeted to 28L and sampled inside it.
    /// </summary>
    [Fact]
    public void EfSidestepBeforeTheFaf_IsGradedAtTheNewRunwaysFaf()
    {
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 3100, distFromThresholdNm: 10);
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        ApproachScore score = MakeScore("28R");
        ac.ActiveApproachScore = score;
        var finalApproach = new FinalApproachPhase { SkipInterceptCheck = true };
        ac.Phases.Add(finalApproach);
        ac.Phases.Start(BuildCtx(ac, rwy28R));
        finalApproach.OnTick(BuildCtx(ac, rwy28R));
        Assert.Null(score.GlideSlopeDeviationAtFafFt);

        Assert.True(SidestepTo28L(ac).Success);
        RunwayInfo rwy28L = MakeOak28L();
        PlaceOnFinal(ac, rwy28L, altAgl: 950, distFromThresholdNm: 3);
        finalApproach.OnTick(BuildCtx(ac, rwy28L));

        Assert.Same(score, ac.ActiveApproachScore);
        Assert.Equal("28L", score.RunwayId);
        Assert.NotNull(score.GlideSlopeDeviationAtFafFt);
    }

    /// <summary>
    /// YAAT-3142: a sidestep after the FAF sample was taken on the old runway leaves the score as it was: still 28R, its sample
    /// unchanged.
    /// </summary>
    [Fact]
    public void EfSidestepAfterTheFafSample_KeepsTheOldRunwaysScore()
    {
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 950, distFromThresholdNm: 3);
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        ApproachScore score = MakeScore("28R");
        ac.ActiveApproachScore = score;
        var finalApproach = new FinalApproachPhase { SkipInterceptCheck = true };
        ac.Phases.Add(finalApproach);
        ac.Phases.Start(BuildCtx(ac, rwy28R));
        finalApproach.OnTick(BuildCtx(ac, rwy28R));
        double sample = Assert.NotNull(score.GlideSlopeDeviationAtFafFt);

        Assert.True(SidestepTo28L(ac).Success);
        RunwayInfo rwy28L = MakeOak28L();
        PlaceOnFinal(ac, rwy28L, altAgl: 900, distFromThresholdNm: 2.8);
        finalApproach.OnTick(BuildCtx(ac, rwy28L));

        Assert.Same(score, ac.ActiveApproachScore);
        Assert.Equal("28R", score.RunwayId);
        Assert.Equal(sample, score.GlideSlopeDeviationAtFafFt);
    }

    /// <summary>
    /// A sidestep on a final that has not established leaves a score it finds (one abandoned on an earlier approach) on its
    /// runway: only an established phase owns the active score.
    /// </summary>
    [Fact]
    public void EfSidestepOnAnUnestablishedFinal_LeavesTheAbandonedScoresRunway()
    {
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 3100, distFromThresholdNm: 10);
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        ApproachScore abandoned = MakeScore("28R");
        ac.ActiveApproachScore = abandoned;
        var finalApproach = new FinalApproachPhase();
        ac.Phases.Add(finalApproach);
        ac.Phases.Start(BuildCtx(ac, rwy28R));

        Assert.True(SidestepTo28L(ac).Success);

        Assert.Equal("28R", abandoned.RunwayId);
        Assert.Null(abandoned.GlideSlopeDeviationAtFafFt);
    }

    /// <summary>A sidestep leaves a score for a runway other than the one the phase was flying latched on that runway.</summary>
    [Fact]
    public void EfSidestepWithAScoreForAnotherRunway_KeepsItLatched()
    {
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 3100, distFromThresholdNm: 10);
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        ApproachScore other = MakeScore("30");
        ac.ActiveApproachScore = other;
        var finalApproach = new FinalApproachPhase { SkipInterceptCheck = true };
        ac.Phases.Add(finalApproach);
        ac.Phases.Start(BuildCtx(ac, rwy28R));
        finalApproach.OnTick(BuildCtx(ac, rwy28R));

        Assert.True(SidestepTo28L(ac).Success);
        RunwayInfo rwy28L = MakeOak28L();
        PlaceOnFinal(ac, rwy28L, altAgl: 950, distFromThresholdNm: 3);
        finalApproach.OnTick(BuildCtx(ac, rwy28L));

        Assert.Equal("30", other.RunwayId);
        Assert.Null(other.GlideSlopeDeviationAtFafFt);
    }

    /// <summary>
    /// A snapshot restore mid-final makes the active score a new instance; a sidestep before the FAF then lands on the new
    /// runway, and the evaluator still holds one approach for the callsign, landed, on the new runway.
    /// </summary>
    [Fact]
    public void EfSidestepAfterASnapshotRestore_RecordsOneApproachForTheCallsign()
    {
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 3100, distFromThresholdNm: 10);
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        ApproachScore established = MakeScore("28R");
        ac.ActiveApproachScore = established;
        var evaluator = new ApproachEvaluator();
        evaluator.RecordEstablishment(established, []);
        var finalApproach = new FinalApproachPhase { SkipInterceptCheck = true };
        ac.Phases.Add(finalApproach);
        ac.Phases.Start(BuildCtx(ac, rwy28R));
        finalApproach.OnTick(BuildCtx(ac, rwy28R));

        var restored = AircraftState.FromSnapshot(ac.ToSnapshot(), groundLayout: null);
        FinalApproachPhase restoredFinal = Assert.IsType<FinalApproachPhase>(restored.Phases?.CurrentPhase);
        ApproachScore restoredScore = Assert.IsType<ApproachScore>(restored.ActiveApproachScore);
        Assert.NotSame(established, restoredScore);

        Assert.True(SidestepTo28L(restored).Success);
        RunwayInfo rwy28L = MakeOak28L();
        PlaceOnFinal(restored, rwy28L, altAgl: 950, distFromThresholdNm: 3);
        restoredFinal.OnTick(BuildCtx(restored, rwy28L));
        Assert.NotNull(restoredScore.GlideSlopeDeviationAtFafFt);
        restoredScore.LandedAtSeconds = 600;
        evaluator.RecordLanding(restoredScore);

        // No regression: a restored copy that lands where it established still finds its own entry.
        ApproachScore unsidestepped = new()
        {
            Callsign = "N42417",
            AircraftType = "C172",
            ApproachId = "I28R",
            RunwayId = "28R",
            AirportCode = "OAK",
            EstablishedAtSeconds = 300,
        };
        evaluator.RecordEstablishment(unsidestepped, []);
        var unsidesteppedLanding = ApproachScore.FromSnapshot(unsidestepped.ToSnapshot());
        unsidesteppedLanding.LandedAtSeconds = 700;
        evaluator.RecordLanding(unsidesteppedLanding);

        ApproachReportData report = evaluator.BuildReport(700);
        ScoredApproach approach = Assert.Single(report.Approaches, a => a.Score.Callsign == "N42416");
        Assert.Equal(600, approach.Score.LandedAtSeconds);
        Assert.Equal("28L", approach.Score.RunwayId);
        ScoredApproach own = Assert.Single(report.Approaches, a => a.Score.Callsign == "N42417");
        Assert.Same(unsidestepped, own.Score);
        Assert.Equal(700, own.Score.LandedAtSeconds);
        Assert.Equal("28R", own.Score.RunwayId);
    }

    /// <summary>
    /// A go-around leaves the first approach (28L) unlanded in the evaluator; the re-approach establishes on 28R, a snapshot
    /// restore makes its active score a new instance, and a sidestep to 28L lands it. The landing finds the second approach by
    /// its establishment, not the first one's runway: the second is landed on 28L with its FAF sample, the first stays unlanded.
    /// </summary>
    [Fact]
    public void GoAroundThenReapproachThenSidestepAfterRestore_LandsTheSecondApproach()
    {
        var evaluator = new ApproachEvaluator();
        ApproachScore first = MakeScore("28L");
        first.EstablishedAtSeconds = 100;
        evaluator.RecordEstablishment(first, []);

        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 3100, distFromThresholdNm: 10);
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        ApproachScore second = MakeScore("28R");
        second.EstablishedAtSeconds = 300;
        ac.ActiveApproachScore = second;
        evaluator.RecordEstablishment(second, []);
        var finalApproach = new FinalApproachPhase { SkipInterceptCheck = true };
        ac.Phases.Add(finalApproach);
        ac.Phases.Start(BuildCtx(ac, rwy28R));
        finalApproach.OnTick(BuildCtx(ac, rwy28R));

        var restored = AircraftState.FromSnapshot(ac.ToSnapshot(), groundLayout: null);
        FinalApproachPhase restoredFinal = Assert.IsType<FinalApproachPhase>(restored.Phases?.CurrentPhase);
        ApproachScore restoredScore = Assert.IsType<ApproachScore>(restored.ActiveApproachScore);
        Assert.True(SidestepTo28L(restored).Success);
        RunwayInfo rwy28L = MakeOak28L();
        PlaceOnFinal(restored, rwy28L, altAgl: 950, distFromThresholdNm: 3);
        restoredFinal.OnTick(BuildCtx(restored, rwy28L));
        restoredScore.LandedAtSeconds = 600;
        evaluator.RecordLanding(restoredScore);

        Assert.Equal(600, second.LandedAtSeconds);
        Assert.Equal("28L", second.RunwayId);
        Assert.NotNull(second.GlideSlopeDeviationAtFafFt);
        Assert.Null(first.LandedAtSeconds);
        Assert.Equal("28L", first.RunwayId);
    }

    private static ApproachScore MakeScore(string runwayId) =>
        new()
        {
            Callsign = "N42416",
            AircraftType = "C172",
            ApproachId = "I28R",
            RunwayId = runwayId,
            AirportCode = "OAK",
        };

    private static CommandResult SidestepTo28L(AircraftState ac) =>
        PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

    private static void PlaceOnFinal(AircraftState ac, RunwayInfo rwy, double altAgl, double distFromThresholdNm)
    {
        var reciprocal = new TrueHeading((rwy.TrueHeading.Degrees + 180) % 360);
        (double Lat, double Lon) pos = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, reciprocal, distFromThresholdNm);
        ac.Position = new LatLon(pos.Lat, pos.Lon);
        ac.Altitude = rwy.ElevationFt + altAgl;
        ac.TrueHeading = rwy.TrueHeading;
    }

    [Fact]
    public void EfOnParallel_NotOnFinal_DoesNotSidestep()
    {
        // Aircraft cruising at 5 nm out, no active FinalApproachPhase. EF should
        // build the standard pattern entry, not sidestep.
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 2500, distFromThresholdNm: 8);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        Assert.DoesNotContain("Sidestep", result.Message ?? "", StringComparison.OrdinalIgnoreCase);
        // Should have built a fresh chain that includes a PatternEntry phase.
        Assert.Contains(ac.Phases!.Phases, p => p is Yaat.Sim.Phases.Pattern.PatternEntryPhase);
    }

    [Fact]
    public void EfOnParallel_TooLowAgl_Rejected()
    {
        // Aircraft on 28R short final at 200 ft AGL — below the 500 ft sidestep floor.
        // Per AC 120-71, the aircraft is committed; sidestep would force an unstabilized
        // approach on the parallel centerline. Reject.
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 200, distFromThresholdNm: 0.5);
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        var finalApproach = new FinalApproachPhase();
        ac.Phases.Add(finalApproach);
        ac.Phases.Start(BuildCtx(ac, rwy28R));

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("too low", result.Message ?? "", StringComparison.OrdinalIgnoreCase);
        // Phase chain unchanged on rejection — same active FinalApproachPhase instance.
        Assert.Same(finalApproach, ac.Phases.CurrentPhase);
    }

    [Fact]
    public void EfOnSameRunway_DoesNotSidestep()
    {
        // EF for the runway already assigned. Should fall through to standard logic
        // (no sidestep because we're not switching runways).
        AircraftState ac = MakeAircraftOnFinal28R(altAgl: 640, distFromThresholdNm: 1.5);
        RunwayInfo rwy28R = ac.Phases!.AssignedRunway!;
        var finalApproach = new FinalApproachPhase();
        ac.Phases.Add(finalApproach);
        ac.Phases.Start(BuildCtx(ac, rwy28R));

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.DoesNotContain("Sidestep", result.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }
}
