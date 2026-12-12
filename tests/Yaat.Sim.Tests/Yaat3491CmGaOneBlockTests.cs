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
/// YAAT-3491: a go-around and an altitude in one block are one go-around carrying that altitude (7110.65 3-8-1's "additional
/// instructions" form, "go around, climb and maintain 5000"), in either order, on a typed transmission and on a queued block
/// alike — the climb-and-maintain must not cancel the approach the go-around flies. A block whose go-around cannot take the
/// altitude (it already carries one, or a traffic pattern) is refused whole.
/// </summary>
public class Yaat3491CmGaOneBlockTests
{
    /// <summary>Ticks a leg to its fix may take before the test calls it hung: at 100 kt, 2,400 s is over 60 nm.</summary>
    private const int HangGuardSeconds = 2400;

    /// <summary>The altitude the blocks below give the go-around.</summary>
    private const int GoAroundFt = 5000;

    /// <summary>How long the two identical runs of <see cref="CmGaFold_SameTypedText_SameStateTree"/> are ticked together.</summary>
    private const int DeterminismSeconds = 60;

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
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf();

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
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "GA RH 50, CM 050");

        Assert.False(result.Success, result.Message);
        Assert.Equal("GA with CM 5000: give one altitude, as GA 5000 or CM 5000, GA", result.Message);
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
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "GA MLT, CM 050");

        Assert.False(result.Success, result.Message);
        Assert.Equal("GA with CM 5000: give one altitude, as GA 5000 or CM 5000, GA", result.Message);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Phases?.TrafficDirection);
        Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], phase => phase is GoAroundPhase);
    }

    /// <summary>A go-around's own heading is kept when the block's climb is folded into it: one go-around, heading and altitude.</summary>
    [Fact]
    public void GoAroundWithAHeadingBesideAClimbMaintain_FliesOneGoAroundOnThatHeading()
    {
        (SimulationEngine engine, AircraftState aircraft) = EstablishedInsideTheFaf();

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

        GoAroundPhase goAround = AssertOneGoAround(aircraft);
        Assert.True(
            (goAround.TargetAltitude == GoAroundFt) || (goAround.ClimbBeyondTriggerFt == GoAroundFt),
            $"not climbing to {GoAroundFt}: target {goAround.TargetAltitude}, beyond trigger {goAround.ClimbBeyondTriggerFt}"
        );
    }

    /// <summary>
    /// The fold is a pure function of the typed block, so the same typed text on the same setup reaches the same state: a
    /// recording keeps the typed text and a replay re-parses it, and the fold running again there lands on what the live run
    /// had (D4). No scenario JSON is involved — two fresh engines, the same two transmissions, the same ticks, compared through
    /// the oracle's own state-tree diff.
    /// </summary>
    [Fact]
    public void CmGaFold_SameTypedText_SameStateTree()
    {
        (SimulationEngine first, AircraftState firstAircraft) = EstablishedInsideTheFaf();
        (SimulationEngine second, AircraftState secondAircraft) = EstablishedInsideTheFaf();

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

    private static GoAroundPhase AssertOneGoAround(AircraftState aircraft) => Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

    /// <summary>The pilot's readback of the last instruction issued: the go-around's, worded as 7110.65 3-8-1's form.</summary>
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
    /// keeps the published missed approach and levels at the altitude the block gives it (AIM 4-4-10.g). With
    /// <paramref name="pilotAnswers"/>, an AI position staffs SFO so the pilot's readback is queued (<see cref="ReadbackOf"/>).
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) EstablishedInsideTheFaf(bool pilotAnswers = false)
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
