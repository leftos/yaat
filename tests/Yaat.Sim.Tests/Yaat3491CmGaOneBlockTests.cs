using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Oracle;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3491: a go-around and an altitude in one block are one go-around carrying that altitude, in either order, on a typed
/// transmission and on a queued block alike — the climb-and-maintain must not cancel the approach the go-around flies. The
/// altitude is an additional instruction to the go-around, which 7110.65 3-8-1's "GO AROUND (additional instructions as
/// necessary)" allows. A block whose go-around cannot take the altitude (it already carries one, or a traffic pattern) is
/// refused whole, and a queued block that can never fold is refused when it is issued, not when it fires.
/// </summary>
public class Yaat3491CmGaOneBlockTests
{
    /// <summary>Ticks a leg to its fix may take before the test calls it hung: at 100 kt, 2,400 s is over 60 nm.</summary>
    private const int HangGuardSeconds = 2400;

    /// <summary>The altitude the blocks below give the go-around.</summary>
    private const int GoAroundFt = 5000;

    /// <summary>How long the two identical runs of <see cref="CmGaFold_SameTypedText_SameStateTree"/> are ticked together.</summary>
    private const int DeterminismSeconds = 60;

    /// <summary>The pilot reaction delay the delayed-transmission tests set, both bounds so the wait is fixed.</summary>
    private const int ReactionDelaySeconds = 5;

    [Fact]
    public void ClimbMaintainThenGoAround_InsideTheFaf_FliesOneGoAroundAtTheAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: true);
        aircraft.PendingPilotTransmissions.Clear();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "CM 050, GA");

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = AssertOneGoAround(aircraft);
        Assert.Equal(GoAroundFt, aircraft.Targets.AssignedAltitude);
        Assert.Equal(GoAroundFt, goAround.ClimbBeyondTriggerFt);
        Assert.Equal("go around, climb and maintain 5000", ReadbackOf(aircraft));
    }

    [Fact]
    public void GoAroundThenClimbMaintain_InsideTheFaf_FliesTheSameOneGoAround()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: true);
        aircraft.PendingPilotTransmissions.Clear();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "GA, CM 050");

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = AssertOneGoAround(aircraft);
        Assert.Equal(GoAroundFt, aircraft.Targets.AssignedAltitude);
        Assert.Equal(GoAroundFt, goAround.ClimbBeyondTriggerFt);
        Assert.Equal("go around, climb and maintain 5000", ReadbackOf(aircraft));
    }

    /// <summary>A climb-and-maintain with no go-around in its block still cancels the approach, as it always has.</summary>
    [Fact]
    public void ClimbMaintainAlone_InsideTheFaf_StillCancelsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: false);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "CM 050");

        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Phases?.ActiveApproach);
        Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], phase => phase is GoAroundPhase);
        Assert.Contains(aircraft.PendingWarnings, warning => warning.Contains("cancelled by", StringComparison.Ordinal));
        Assert.Equal(GoAroundFt, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>A go-around that already carries an altitude cannot take a second one: the block is refused whole.</summary>
    [Fact]
    public void GoAroundWithItsOwnAltitudeBesideAClimbMaintain_IsRefusedWhole()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: false);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "GA RH 50, CM 050");

        Assert.False(result.Success, result.Message);
        Assert.Equal("GA with CM 5000: give one altitude, as GA RH 5000 or CM 5000, GA", result.Message);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], phase => phase is GoAroundPhase);
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        Assert.DoesNotContain(aircraft.PendingWarnings, warning => warning.Contains("cancelled by", StringComparison.Ordinal));
    }

    /// <summary>A go-around that already carries a traffic pattern cannot take an altitude alongside it either.</summary>
    [Fact]
    public void GoAroundWithATrafficPatternBesideAClimbMaintain_IsRefusedWhole()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: false);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "GA MLT, CM 050");

        Assert.False(result.Success, result.Message);
        Assert.Equal("GA with CM 5000: give one altitude, as GA MLT 5000 or CM 5000, GA", result.Message);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Phases?.TrafficDirection);
        Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], phase => phase is GoAroundPhase);
    }

    /// <summary>
    /// A descend beside the go-around cannot fold, and the refusal names no altitude: the one a descend carries would sit below
    /// the aircraft. The approach is kept, as nothing of the block applies.
    /// </summary>
    [Fact]
    public void DescendMaintainBesideAGoAround_IsRefusedWithNoNumber()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: false);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DM 020, GA");

        Assert.False(result.Success, result.Message);
        Assert.Equal("GA with DM 2000: give the go-around one climb altitude, as CM then GA", result.Message);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], phase => phase is GoAroundPhase);
    }

    /// <summary>A maintain-present beside the go-around is refused the same way, with no altitude in the refusal.</summary>
    [Fact]
    public void MaintainPresentBesideAGoAround_IsRefusedWithNoNumber()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: false);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "PA, GA");

        Assert.False(result.Success, result.Message);
        Assert.Equal("GA with PA: give the go-around one climb altitude, as CM then GA", result.Message);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], phase => phase is GoAroundPhase);
    }

    /// <summary>
    /// A queued block that can never fold is refused when it is issued, not at its fix: the pilot is told before the
    /// transmission is acknowledged, and nothing of it waits in the queue.
    /// </summary>
    [Fact]
    public void QueuedGoAroundWithTwoAltitudes_IsRefusedWhenIssued()
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = OnSjcLocalizerWithAStepdownAhead();
        int blocksBefore = aircraft.Queue.Blocks.Count;

        CommandResult result = engine.SendCommand(aircraft.Callsign, $"AT {stepdown} GA RH 50, CM 050");

        Assert.False(result.Success, result.Message);
        Assert.Equal("GA with CM 5000: give one altitude, as GA RH 5000 or CM 5000, GA", result.Message);
        Assert.Equal(blocksBefore, aircraft.Queue.Blocks.Count);
    }

    /// <summary>A go-around's own heading is kept when the block's climb is folded into it: one go-around, heading and altitude.</summary>
    [Fact]
    public void GoAroundWithAHeadingBesideAClimbMaintain_FliesOneGoAroundOnThatHeading()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: false);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "GA 030, CM 050");

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = AssertOneGoAround(aircraft);
        Assert.Equal(30.0, goAround.AssignedMagneticHeading?.Degrees);
        Assert.Equal(GoAroundFt, goAround.TargetAltitude);
        Assert.Null(aircraft.Phases?.ActiveApproach);
    }

    /// <summary>A block queued as typed folds when it fires: the go-around at its fix, inside the FAF, climbs to the altitude.</summary>
    [Fact]
    public void QueuedClimbMaintainThenGoAround_FiringInsideTheFaf_FliesOneGoAroundAtTheAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = OnSjcLocalizerWithAStepdownAhead();
        Assert.True(InsideTheFaf(aircraft), "fixture: not inside the published final approach fix");

        Send(engine, aircraft, $"AT {stepdown} CM 050, GA");
        Assert.True(InsideTheFaf(aircraft), $"fixture: the block fired at once, not at {stepdown} ahead");

        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is GoAroundPhase, HangGuardSeconds);

        AssertOneGoAround(aircraft);
        Assert.True(aircraft.Targets.AssignedAltitude == GoAroundFt, $"not assigned {GoAroundFt}: assigned {aircraft.Targets.AssignedAltitude}");

        TickUntil(
            engine,
            aircraft,
            () => (Math.Abs(aircraft.Altitude - GoAroundFt) <= 100) && (Math.Abs(aircraft.VerticalSpeed) < 100),
            HangGuardSeconds
        );
        Assert.True(
            Math.Abs(aircraft.Altitude - GoAroundFt) <= 100,
            $"not levelling at {GoAroundFt}: altitude {aircraft.Altitude:F0}, vertical speed {aircraft.VerticalSpeed:F0}"
        );
    }

    /// <summary>
    /// The fold is a pure function of the typed block, so the same typed text on the same setup reaches the same state: a
    /// recording keeps the typed text and a replay re-parses it, and the fold running again there lands on what the live run
    /// had. No scenario JSON is involved — two fresh engines, the same two transmissions, the same ticks, compared through
    /// the oracle's own state-tree diff.
    /// </summary>
    [Fact]
    public void CmGaFold_SameTypedText_SameStateTree()
    {
        (SimulationEngine first, AircraftState firstAircraft) = EstablishedInsideTheFaf(pilotAnswers: false);
        (SimulationEngine second, AircraftState secondAircraft) = EstablishedInsideTheFaf(pilotAnswers: false);

        foreach ((SimulationEngine engine, AircraftState aircraft) in new[] { (first, firstAircraft), (second, secondAircraft) })
        {
            CommandResult result = engine.SendCommand(aircraft.Callsign, "CM 050, GA");
            Assert.True(result.Success, result.Message);
        }

        for (int t = 1; t <= DeterminismSeconds; t++)
        {
            first.TickOneSecond();
            second.TickOneSecond();
            IReadOnlyList<SnapshotDivergence> divergences = SnapshotTreeDiff.Compare(first.CaptureSnapshot(), second.CaptureSnapshot());
            Assert.True(divergences.Count == 0, $"t={t}: {string.Join("; ", divergences.Take(5))}");
        }
    }

    /// <summary>
    /// A reaction delay holds the transmission: the pilot reads back the one go-around at issue time, the deferral carries
    /// the typed compound, and when the delay fires one go-around flies at the folded altitude.
    /// </summary>
    [Fact]
    public void ReactionDelayedClimbMaintainThenGoAround_FliesOneGoAroundAfterTheDelay()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: true);
        aircraft.PendingPilotTransmissions.Clear();
        engine.Scenario!.CommandRunDelayMinSeconds = ReactionDelaySeconds;
        engine.Scenario.CommandRunDelayMaxSeconds = ReactionDelaySeconds;

        CommandResult result = engine.SendCommand(aircraft.Callsign, "CM 050, GA");

        Assert.True(result.Success, result.Message);
        DeferredDispatch held = Assert.Single(aircraft.DeferredDispatches);
        Assert.True(held.IsReactionDelay, "fixture: the instruction was not held by a reaction delay");
        Assert.Equal("go around, climb and maintain 5000", ReadbackOf(aircraft));
        Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], phase => phase is GoAroundPhase);

        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is GoAroundPhase, HangGuardSeconds);

        GoAroundPhase goAround = AssertOneGoAround(aircraft);
        Assert.Equal(GoAroundFt, aircraft.Targets.AssignedAltitude);
        Assert.Equal(GoAroundFt, goAround.ClimbBeyondTriggerFt);
    }

    /// <summary>
    /// A block that can never fold is refused when it is issued even under a reaction delay: the pilot is told before
    /// anything is held, so nothing waits to fail at its fix, and no read-back goes out for it.
    /// </summary>
    [Fact]
    public void ReactionDelayedDescendMaintainBesideAGoAround_IsRefusedWhenIssued()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: true);
        aircraft.PendingPilotTransmissions.Clear();
        engine.Scenario!.CommandRunDelayMinSeconds = ReactionDelaySeconds;
        engine.Scenario.CommandRunDelayMaxSeconds = ReactionDelaySeconds;

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DM 020, GA");

        Assert.False(result.Success, result.Message);
        Assert.Equal("GA with DM 2000: give the go-around one climb altitude, as CM then GA", result.Message);
        Assert.Empty(aircraft.DeferredDispatches);
        Assert.DoesNotContain(aircraft.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// The accepted side's reaction-delay identity checks must find the typed compound the deferral holds, not the folded one
    /// it judges: a solo student's reaction-delayed instruction whose go-around folds, and which also contacts another
    /// position, takes the pilot off the student's frequency at issue, as any held contact command does.
    /// </summary>
    [Fact]
    public void ReactionDelayedFoldedGoAroundWithAContact_TunesTheSoloPilotAwayAtIssue()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf(pilotAnswers: true);
        aircraft.PendingPilotTransmissions.Clear();
        var student = TrackOwner.CreateStars("SFO_T", "SFO", 3, "O");
        engine.Scenario!.SoloTrainingMode = true;
        engine.Scenario.StudentPosition = student;
        engine.Scenario.CommandRunDelayMinSeconds = ReactionDelaySeconds;
        engine.Scenario.CommandRunDelayMaxSeconds = ReactionDelaySeconds;

        CommandResult result = engine.SendCommand(aircraft.Callsign, "CM 050, GA, CT TWR");

        Assert.True(result.Success, result.Message);
        Assert.True(Assert.Single(aircraft.DeferredDispatches).IsReactionDelay, "fixture: not held by a reaction delay");
        Assert.True(aircraft.IsTunedAwayFrom(student), $"the held instruction left the pilot on {aircraft.TunedPosition}");
    }

    private static GoAroundPhase AssertOneGoAround(AircraftState aircraft) => Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

    /// <summary>The pilot's readback of the last instruction issued: the go-around read back with its added climb.</summary>
    private static string ReadbackOf(AircraftState aircraft)
    {
        PilotTransmission[] readbacks = [.. aircraft.PendingPilotTransmissions.Where(t => t.Kind == PilotTransmissionKind.Readback)];
        return Assert.Single(readbacks).Text;
    }

    private static bool InsideTheFaf(AircraftState aircraft) =>
        (aircraft.Phases?.AssignedRunway is { } runway) && FinalApproachFix.IsInsidePublishedFaf(aircraft, runway, null);

    /// <summary>
    /// KSFO ILS 19L, flown from eight miles outside its first common leg until inside the published final approach fix: its
    /// missed approach turns at its first leg's altitude (CA 193.8 to 1,100, then direct PRTLA at 4,000), the go-around that
    /// keeps the published missed approach — the P/CG "GO AROUND" entry's "execute the published missed approach procedure
    /// or proceed as instructed by ATC" — and levels at the altitude the block gives it, as 7110.65 3-8-1's "(additional
    /// instructions as necessary)" allows. With
    /// <paramref name="pilotAnswers"/>, an AI position staffs SFO so the pilot's readback is queued (<see cref="ReadbackOf"/>).
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) EstablishedInsideTheFaf(bool pilotAnswers)
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSFO", "I19L"));
        List<CifpLeg> common = [.. procedure.CommonLegs];
        Assert.True(common.Count >= 2, "fixture: KSFO ILS 19L has fewer than two common legs");
        LatLon first = FixPosition(common[0].FixIdentifier);
        LatLon second = FixPosition(common[1].FixIdentifier);
        LatLon position = GeoMath.ProjectPoint(first, new TrueHeading(GeoMath.BearingTo(second, first)), 8.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, first)),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KSFO",
                Route = common[0].FixIdentifier,
            },
        };
        aircraft.Targets.AssignedAltitude = 4000;
        aircraft.Targets.TargetAltitude = 4000;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = common[0].FixIdentifier, Position = first });
        aircraft.Approach.Expected = "I19L";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine("SFO");
        if (pilotAnswers)
        {
            ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("fixture: the ZOA ARTCC snapshot is missing");
            engine.Scenario!.SetAiStaffedPositions([TestAiPositions.SfoGround(zoa)]);
        }

        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP I19L");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, HangGuardSeconds);
        TickUntil(engine, aircraft, () => InsideTheFaf(aircraft), HangGuardSeconds);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.True(InsideTheFaf(aircraft), "fixture: not inside the published final approach fix");
        return (engine, aircraft);
    }
}
