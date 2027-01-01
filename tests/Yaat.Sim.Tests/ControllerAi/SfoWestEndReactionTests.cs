using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.SfoWestEndStage;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// Ground's release of a jet held short of San Francisco's west end that waits out the pilot's reaction: what has begun by the time the pilot
/// would act on it is never ended by it.
/// </summary>
public class SfoWestEndReactionTests
{
    private const int ReactionSeconds = 10;
    private const string Blocker = "UAL9";

    /// <summary>How far from its hold the jet is when it is given the release: it is still rolling when the pilot would act.</summary>
    private const double NearFt = 450.0;

    /// <summary>Centre to centre, two B738s this far apart stand about a length from each other.</summary>
    private const double AheadFt = 250.0;

    private const string Requested = "[AI-COORD] SFO_GND requests the west end for UAL4607";
    private const string Approved = "[AI-COORD] SFO_TWR approves the west end for UAL4607";

    private readonly ITestOutputHelper _output;

    public SfoWestEndReactionTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>
    /// The instruction is still waiting for its own pilot when Ground gives the release, and takes effect before it: the release is dropped
    /// without a word, and the request goes on where it stood.
    /// </summary>
    [Theory]
    [InlineData("HOLD")]
    [InlineData("GIVEWAY UAL9")]
    public void AWaitThatBeginsBeforeTheReleaseTakesEffect_OutlastsIt(string told)
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = WaitingForItsApproval();
        List<string> terminal = TerminalOf(engine);
        SfoGroundHarness.SpawnParked(new SfoGround(engine, jet.Ground.Layout!), Blocker, "B738", "F21");
        CommandResult given = engine.SendCommand(jet.Callsign, told);
        Assert.True(given.Success, given.Message);
        AiTestFixture.TickUntil(engine, jet.Callsign, ReleasePends, ReactionSeconds - 1);
        Assert.Null(jet.Ground.Hold);

        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => !ReleasePends(aircraft), ReactionSeconds + 2);
        AiTestFixture.Tick(engine, 30);

        Assert.NotNull(jet.Ground.Hold);
        Assert.IsType<HoldingShortPhase>(jet.Phases?.CurrentPhase);
        Assert.Equal([Requested, Approved], said);
        Assert.DoesNotContain(terminal, line => line.Contains("could not apply", StringComparison.Ordinal));
        Assert.Single(engine.ControllerAi!.Coordination.Stretches.OpenRequests("SFO"));

        jet.Ground.Hold = null;
        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Phases?.CurrentPhase is TaxiingPhase, 60);
        Assert.Equal([Requested, Approved, Approved], said);
    }

    /// <summary>A HOLD given after the release is heard after it: the jet is released and then holds.</summary>
    [Fact]
    public void AHoldGivenAfterTheRelease_Stands()
    {
        (SimulationEngine engine, AircraftState jet, _) = WaitingForItsApproval();
        AiTestFixture.TickUntil(engine, jet.Callsign, ReleasePends, 60);
        CommandResult given = engine.SendCommand(jet.Callsign, "HOLD");
        Assert.True(given.Success, given.Message);

        AiTestFixture.Tick(engine, (2 * ReactionSeconds) + 20);

        Assert.NotNull(jet.Ground.Hold);
        Assert.True(jet.GroundSpeed < 0.5, $"it still moves at {jet.GroundSpeed:F1} kt");
    }

    /// <summary>The release waits for the pilot when another jet stops ahead: it does not break the jet out of the detector's stop.</summary>
    [Fact]
    public void AStallThatBeginsBeforeTheReleaseTakesEffect_OutlastsIt()
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = InTheRoom(The28sDepart, position => new ObserverBrain(position));
        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Ground.AssignedTaxiRoute is not null, 60);
        HoldShortPoint hold = Assert.Single(jet.Ground.AssignedTaxiRoute!.HoldShortPoints);
        AiTestFixture.TickUntil(engine, jet.Callsign, IsNearItsHold, 900);
        WithAReactionOf(engine, ReactionSeconds);
        CommandResult released = engine.DispatchAiCommand(engine.ControllerAi!.Brains[0].Position, jet.Callsign, "RES");
        Assert.True(released.Success, released.Message);
        Assert.True(ReleasePends(jet));
        AirportGroundLayout layout = jet.Ground.Layout!;
        AircraftState ahead = SfoGroundHarness.SpawnAt(
            new SfoGround(engine, layout),
            Blocker,
            "B738",
            (layout.Nodes[hold.NodeId], jet.TrueHeading),
            new HoldingInPositionPhase()
        );
        ahead.Position = GeoMath.ProjectPoint(jet.Position, jet.TrueHeading, AheadFt / GeoMath.FeetPerNm);
        bool stalled = false;
        List<string> trace = [];
        double breakSeconds = 0.0;
        for (int second = 0; second < ReactionSeconds + 30; second++)
        {
            stalled = ReleasePends(jet) ? GroundCommandHandler.IsDetectorStalled(jet) : stalled;
            AiTestFixture.Tick(engine, 1);
            double apartFt = GeoMath.DistanceNm(jet.Position, ahead.Position) * GeoMath.FeetPerNm;
            trace.Add($"{jet.GroundSpeed:F0} kt, limit {jet.Ground.SpeedLimit:F0}, {apartFt:F0} ft");
            breakSeconds = Math.Max(breakSeconds, jet.Ground.ConflictBreakRemainingSeconds);
        }

        _output.WriteLine(string.Join("; ", trace));
        Assert.True(stalled, $"the jet was not stopped when the release came due: {string.Join("; ", trace)}");
        Assert.Equal(0.0, breakSeconds);
        Assert.False(hold.IsCleared);

        engine.World.RemoveAircraft(Blocker);
        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Phases?.CurrentPhase is HoldingShortPhase, 120);
        Assert.Equal([Requested], said);
    }

    [Fact]
    public void WithNothingInTheWay_TheReleaseTakesEffect()
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = WaitingForItsApproval();
        AiTestFixture.TickUntil(engine, jet.Callsign, ReleasePends, 60);

        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Phases?.CurrentPhase is TaxiingPhase, ReactionSeconds + 2);

        Assert.Equal([Requested, Approved], said);
    }

    /// <summary>The jet standing at Z2, asked for, its departure just gone, in a room whose pilots take their time.</summary>
    private static (SimulationEngine Engine, AircraftState Jet, List<string> Said) WaitingForItsApproval()
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = HeldInTheRoom(position => new LocalBrain(position));
        Assert.Equal([Requested], said);
        WithAReactionOf(engine, ReactionSeconds);
        engine.World.RemoveAircraft(DepartureCallsign);
        return (engine, jet, said);
    }

    private static void WithAReactionOf(SimulationEngine engine, int seconds)
    {
        engine.Scenario!.CommandRunDelayMinSeconds = seconds;
        engine.Scenario.CommandRunDelayMaxSeconds = seconds;
    }

    private static bool IsNearItsHold(AircraftState jet) =>
        TaxiRouteProgress.NextUnclearedTaxiwayHold(jet, jet.Ground.Layout) is { DistanceFt: < NearFt };

    private static bool ReleasePends(AircraftState aircraft) =>
        aircraft.DeferredDispatches.Exists(pending =>
            pending.IsControllerAi && pending.Payload.Blocks.Exists(block => block.Commands.Exists(command => command is ResumeCommand))
        );

    private static List<string> TerminalOf(SimulationEngine engine)
    {
        List<string> lines = [];
        engine.TerminalEntryEmitted += entry => lines.Add(entry.Message);
        return lines;
    }
}
