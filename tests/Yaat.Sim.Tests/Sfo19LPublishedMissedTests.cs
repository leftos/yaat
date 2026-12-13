using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3081: a CIFP missed approach whose first leg is fix-less and altitude-terminated (CA, VA) below the
/// missed-approach altitude turns at that leg's altitude, not at the missed-approach altitude, and keeps climbing to it. The
/// KSFO ILS 19L missed approach is "CA 193.8 to 1,100, DF PRTLA at 4,000, hold": the left turn toward PRTLA starts at 1,100.
/// A go-around with an altitude only keeps the published missed approach and levels at that altitude; below the trigger it
/// holds the leg's course. Real KSFO CIFP.
/// </summary>
public class Sfo19LPublishedMissedTests(ITestOutputHelper output)
{
    private const int TriggerFt = 1100;
    private const int PublishedMissedFt = 4000;
    private const double CaCourseMagnetic = 193.8;
    private const double GoAroundDistanceNm = 0.8;

    /// <summary>Case b: the 19L missed approach's CA leg is the turn trigger.</summary>
    [Fact]
    public void TurnTrigger_KsfoI19L_IsTheCaLegAltitude()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Procedure("I19L");
        PrintFirstMissedLeg("I19L", procedure);

        Assert.Equal(
            TriggerFt,
            ApproachCommandHandler.GetMissedApproachTurnTriggerFt(
                procedure,
                ApproachCommandHandler.BuildMissedApproachFixes(
                    procedure,
                    Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSFO", "19L"))
                )
            )
        );
        Assert.Equal(
            PublishedMissedFt,
            ApproachCommandHandler.GetMissedApproachAltitude(
                ApproachCommandHandler.BuildMissedApproachFixes(
                    procedure,
                    Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSFO", "19L"))
                )
            )
        );
    }

    public static TheoryData<string, string[], int?, int> ClimbOutCases() =>
        new()
        {
            { "I19L", ["BERKS", "SHAKE"], TriggerFt, PublishedMissedFt },
            { "I28R", ["CEPIN", "AXMUL"], null, 3000 },
            { "I28L", ["HEMAN", "DUYET"], null, 4000 },
        };

    /// <summary>
    /// Case b: the go-around climb-out target is the trigger when the procedure has one, else the published missed-approach
    /// altitude. 28R (CF VIKYU) and 28L (CF OLYMM) open with a leg to a fix, so they have none.
    /// </summary>
    [Theory]
    [MemberData(nameof(ClimbOutCases))]
    public void ClimbOutTarget_IsTheTriggerOrThePublishedMissedAltitude(string approachId, string[] route, int? trigger, int published)
    {
        (SimulationEngine _, AircraftState aircraft) = Inbound("KSFO", approachId, [.. route], 0, $"CAPP {approachId}");
        CifpApproachProcedure procedure = Procedure(approachId);
        PrintFirstMissedLeg(approachId, procedure);
        ApproachClearance clearance = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);

        Assert.Equal(
            trigger,
            ApproachCommandHandler.GetMissedApproachTurnTriggerFt(
                procedure,
                ApproachCommandHandler.BuildMissedApproachFixes(
                    procedure,
                    Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSFO", clearance.RunwayId))
                )
            )
        );
        Assert.Equal(trigger, clearance.MissedApproachTurnTriggerFt);
        Assert.Equal(published, ApproachCommandHandler.GetMissedApproachAltitude(clearance.MissedApproachFixes));

        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        List<Phase> missed = ApproachCommandHandler.BuildMissedApproachPhases(aircraft);
        Assert.NotEmpty(missed);
        Assert.Equal(trigger ?? published, GoAroundHelper.ResolveClimbOutAltitude(ctx, false, missed));
    }

    /// <summary>Case a: a bare go-around at 0.8 NM turns left toward PRTLA from 1,100, then climbs on to 4,000.</summary>
    [Fact]
    public void BareGoAround_TurnsTowardPrtlaAtTheTrigger_AndClimbsToTheMissedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnShortFinal(GoAroundDistanceNm);
        double mapNm = MapDistanceNm(aircraft);
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        TurnStart turn = TickToTurnStart(engine, aircraft, 300);
        output.WriteLine($"turn toward PRTLA began {turn.Seconds} s after the go-around at {turn.Altitude:F0} ft, {turn.AlongTrackNm:F2} NM");
        AssertTurnAtTheLaterOfTheMapAndTheTrigger(turn, mapNm);
        Assert.True(turn.Seconds <= 45, $"the turn began {turn.Seconds} s after the go-around");

        TickUntil(engine, aircraft, () => aircraft.Altitude >= PublishedMissedFt - 50, 600);
    }

    /// <summary>
    /// A bare go-around inside the final approach fix, 3 NM before the MAP (the 19L threshold), climbs through 1,100 on the
    /// final approach course and does not turn until it passes the MAP (AIM 5-4-21).
    /// </summary>
    [Fact]
    public void BareGoAround_WellBeforeTheMap_ClimbsThroughTheTriggerAndTurnsOnlyPastTheMap()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnShortFinal(3.0);
        double mapNm = MapDistanceNm(aircraft);
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        MagneticHeading start = aircraft.MagneticHeading;
        bool throughTriggerBeforeTheMap = false;
        for (int t = 0; AlongTrackToThresholdNm(aircraft) > mapNm; t++)
        {
            Assert.True(t < 300, "never reached the MAP");
            throughTriggerBeforeTheMap |= (aircraft.Altitude >= TriggerFt + 100) && (AlongTrackToThresholdNm(aircraft) > mapNm + 0.5);
            double off = start.AbsAngleTo(aircraft.MagneticHeading);
            Assert.True(off <= 5.0, $"t={t}: turned {off:F1} deg at {AlongTrackToThresholdNm(aircraft):F2} NM, before the MAP");
            Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
            engine.TickOneSecond();
        }

        Assert.True(throughTriggerBeforeTheMap, "the go-around did not climb through 1,100 before the MAP");
        TurnStart turn = TickToTurnStart(engine, aircraft, 120);
        output.WriteLine($"turn toward PRTLA began {turn.Seconds} s past the MAP at {turn.Altitude:F0} ft, {turn.AlongTrackNm:F2} NM");
        AssertTurnAtTheLaterOfTheMapAndTheTrigger(turn, mapNm);
    }

    /// <summary>
    /// Case c: a go-around with 3,000 only (above the trigger, below the missed altitude) keeps the published missed approach,
    /// turns at 1,100 and levels at 3,000.
    /// </summary>
    [Fact]
    public void AltitudeOnlyGoAround_AboveTheTrigger_TurnsAtTheTriggerAndLevelsAtTheAssignedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnShortFinal(GoAroundDistanceNm);
        double mapNm = MapDistanceNm(aircraft);
        CommandResult result = PatternCommandHandler.TryGoAround(new GoAroundCommand(null, 3000, null, RunwayHeading: false), aircraft, null);
        Assert.True(result.Success, result.Message);
        AssertMissedQueued(aircraft);

        TurnStart turn = TickToTurnStart(engine, aircraft, 300);
        output.WriteLine($"turn toward PRTLA began {turn.Seconds} s after the go-around at {turn.Altitude:F0} ft, {turn.AlongTrackNm:F2} NM");
        AssertTurnAtTheLaterOfTheMapAndTheTrigger(turn, mapNm);

        double highest = aircraft.Altitude;
        for (int t = 0; t < 420; t++)
        {
            engine.TickOneSecond();
            highest = Math.Max(highest, aircraft.Altitude);
        }

        Assert.True(highest <= 3050, $"climbed to {highest:F0}, past the assigned 3,000");
        Assert.InRange(aircraft.Altitude, 2950, 3050);
    }

    /// <summary>
    /// Case c2: a go-around with 1,000 only (below the trigger) holds the CA course level at 1,000 and does not turn; the
    /// go-around is still the running phase, the missed approach queued behind it.
    /// </summary>
    [Fact]
    public void AltitudeOnlyGoAround_BelowTheTrigger_HoldsTheCaCourseLevelAndDoesNotTurn()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnShortFinal(GoAroundDistanceNm);
        CommandResult result = PatternCommandHandler.TryGoAround(new GoAroundCommand(null, 1000, null, RunwayHeading: false), aircraft, null);
        Assert.True(result.Success, result.Message);
        AssertMissedQueued(aircraft);

        double highest = aircraft.Altitude;
        for (int t = 0; t < 120; t++)
        {
            engine.TickOneSecond();
            highest = Math.Max(highest, aircraft.Altitude);
            double off = new MagneticHeading(CaCourseMagnetic).AbsAngleTo(aircraft.MagneticHeading);
            Assert.True(off <= 5.0, $"t={t}: heading {aircraft.MagneticHeading.Degrees:F1} is {off:F1} deg off the CA course");
        }

        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(highest <= 1050, $"climbed to {highest:F0}, past the assigned 1,000");
        Assert.InRange(aircraft.Altitude, 950, 1050);
    }

    /// <summary>Case d: a go-around with a heading flies vectors only: no published missed approach phases.</summary>
    [Fact]
    public void GoAroundWithAHeading_QueuesNoPublishedMissedApproach()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnShortFinal(GoAroundDistanceNm);
        Send(engine, aircraft, "GA 270");

        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        Assert.DoesNotContain(aircraft.Phases!.Phases, p => p is ApproachNavigationPhase { IsMissedApproach: true });
        Assert.Null(aircraft.Phases.ActiveApproach);
    }

    /// <summary>Case e: the trigger survives a snapshot round trip of a cleared 19L approach.</summary>
    [Fact]
    public void ClearedApproach_SnapshotRoundTrip_KeepsTheTurnTrigger()
    {
        (SimulationEngine _, AircraftState aircraft) = Inbound("KSFO", "I19L", ["BERKS", "SHAKE"], 0, "CAPP I19L");
        Assert.Equal(TriggerFt, aircraft.Phases?.ActiveApproach?.MissedApproachTurnTriggerFt);

        AircraftState restored = RoundTrip(aircraft);

        Assert.Equal(TriggerFt, restored.Phases?.ActiveApproach?.MissedApproachTurnTriggerFt);
    }

    /// <summary>
    /// A go-around before the MAP, snapshotted and restored mid-climb, still flies on to the MAP before it turns: the gate is
    /// carried by the go-around's snapshot.
    /// </summary>
    [Fact]
    public void GoAroundBeforeTheMap_SnapshotRoundTrip_StillTurnsOnlyPastTheMap()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnShortFinal(3.0);
        double mapNm = MapDistanceNm(aircraft);
        Send(engine, aircraft, "GA");
        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        AircraftState restored = RoundTrip(aircraft);
        SimulationEngine resumed = NewEngine("SFO");
        resumed.World.AddAircraft(restored);

        MagneticHeading start = restored.MagneticHeading;
        for (int t = 0; AlongTrackToThresholdNm(restored) > mapNm; t++)
        {
            Assert.True(t < 300, "never reached the MAP");
            Assert.IsType<GoAroundPhase>(restored.Phases?.CurrentPhase);
            double off = start.AbsAngleTo(restored.MagneticHeading);
            Assert.True(off <= 5.0, $"t={t}: turned {off:F1} deg at {AlongTrackToThresholdNm(restored):F2} NM, before the MAP");
            resumed.TickOneSecond();
        }

        TurnStart turn = TickToTurnStart(resumed, restored, 120);
        output.WriteLine($"restored: turn toward PRTLA began {turn.Seconds} s past the MAP at {turn.Altitude:F0} ft, {turn.AlongTrackNm:F2} NM");
        AssertTurnAtTheLaterOfTheMapAndTheTrigger(turn, mapNm);
    }

    internal static CifpApproachProcedure Procedure(string approachId) =>
        Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSFO", approachId));

    private void PrintFirstMissedLeg(string approachId, CifpApproachProcedure procedure)
    {
        CifpLeg first = procedure.MissedApproachLegs[0];
        output.WriteLine(
            $"KSFO {approachId} first missed leg: {first.PathTerminator} '{first.FixIdentifier}' course {first.OutboundCourse} "
                + $"altitude {first.Altitude?.Type} {first.Altitude?.Altitude1Ft}"
        );
    }

    /// <summary>
    /// A B738 at 5,000 inbound to BERKS cleared for the ILS 19L (the L15 repro), flown down the final to
    /// <paramref name="distanceNm"/> from the threshold.
    /// </summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft) OnShortFinal(double distanceNm)
    {
        AircraftState aircraft = InboundAircraft("KSFO", "I19L", ["BERKS", "SHAKE"], 0, 5000);
        aircraft.AircraftType = "B738";
        aircraft.IndicatedAirspeed = 180;
        aircraft.FlightPlan.FlightRules = "IFR";
        SimulationEngine engine = NewEngine("SFO");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP I19L");
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSFO", "19L"));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        TickUntil(
            engine,
            aircraft,
            () => (aircraft.Phases?.CurrentPhase is FinalApproachPhase) && (GeoMath.DistanceNm(aircraft.Position, threshold) <= distanceNm),
            2400
        );
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    private static void AssertMissedQueued(AircraftState aircraft)
    {
        PhaseList phases = Assert.IsType<PhaseList>(aircraft.Phases);
        Assert.IsType<GoAroundPhase>(phases.CurrentPhase);
        ApproachNavigationPhase missed = Assert.IsType<ApproachNavigationPhase>(phases.Phases[phases.CurrentIndex + 1]);
        Assert.True(missed.IsMissedApproach);
        Assert.Equal("PRTLA", missed.Fixes[0].Name);
        Assert.NotNull(phases.ActiveApproach);
    }

    private sealed record TurnStart(int Seconds, double Altitude, double AlongTrackNm);

    /// <summary>The turn began at the later of the MAP and the trigger: past the MAP and at or above 1,100.</summary>
    private static void AssertTurnAtTheLaterOfTheMapAndTheTrigger(TurnStart turn, double mapNm)
    {
        Assert.True(turn.AlongTrackNm <= mapNm, $"turned {turn.AlongTrackNm:F2} NM from the threshold, before the MAP at {mapNm:F2} NM");
        Assert.True(turn.Altitude >= TriggerFt - 50, $"turned at {turn.Altitude:F0} ft, below the 1,100 trigger");
    }

    /// <summary>The 19L MAP's distance from the threshold, as the clearance carries it (0.5 NM when it carries none).</summary>
    private static double MapDistanceNm(AircraftState aircraft) => aircraft.Phases?.ActiveApproach?.MapDistanceNm ?? 0.5;

    /// <summary>The aircraft's distance to the 19L threshold along the runway course (negative past it).</summary>
    private static double AlongTrackToThresholdNm(AircraftState aircraft)
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSFO", "19L"));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return -GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading);
    }

    /// <summary>Ticks until the heading has swung more than 5 deg left of the one it started on; the seconds, altitude and place then.</summary>
    private static TurnStart TickToTurnStart(SimulationEngine engine, AircraftState aircraft, int maxSeconds)
    {
        MagneticHeading start = aircraft.MagneticHeading;
        for (int t = 1; t <= maxSeconds; t++)
        {
            engine.TickOneSecond();
            if (start.SignedAngleTo(aircraft.MagneticHeading) < -5.0)
            {
                return new TurnStart(t, aircraft.Altitude, AlongTrackToThresholdNm(aircraft));
            }
        }

        Assert.Fail($"no left turn within {maxSeconds} s; at {aircraft.Altitude:F0} ft heading {aircraft.MagneticHeading.Degrees:F0}");
        return new TurnStart(maxSeconds, aircraft.Altitude, AlongTrackToThresholdNm(aircraft));
    }
}
