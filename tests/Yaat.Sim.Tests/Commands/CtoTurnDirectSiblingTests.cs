using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A turn-direction direct beside a takeoff clearance ("CTO, TLDCT SUNOL", "CTO, TRDCT SUNOL") folds into the clearance as a
/// direct-fix departure carrying the turn direction, as "CTO, TL 090" folds into a heading departure; beside a clearance whose
/// departure slot is already filled it refuses the transmission as a DCT does.
/// </summary>
public class CtoTurnDirectSiblingTests
{
    private readonly ITestOutputHelper _output;

    public CtoTurnDirectSiblingTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>An IFR B738 holding short of OAK 28R, nothing filed beyond its destination.</summary>
    private static AircraftState HoldingShortOak28R(string callsign, string route)
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = new LatLon(37.728, -122.218),
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KOAK",
                Destination = "KLAX",
                Route = route,
                Altitude = PlannedAltitude.Ifr(35000),
                FlightRules = "IFR",
            },
            Phases = new PhaseList { AssignedRunway = NavigationDatabase.Instance.GetRunway("OAK", "28R") },
        };
        ac.Phases.Add(
            new HoldingShortPhase(
                new HoldShortPoint
                {
                    NodeId = 10,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "28R",
                },
                HoldShortArrival.HeldShort
            )
        );
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private static AircraftState Fixture(string state) => state == "LinedUp" ? LinedUpAircraft.AtOak28R("CTTD1") : HoldingShortOak28R("CTTD1", "");

    private static SimulationEngine Engine(AircraftState ac)
    {
        var groundData = new TestAirportGroundData();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "cto-turn-direct-siblings",
                ScenarioName = "cto-turn-direct-siblings",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        engine.World.GroundLayout = groundData.GetLayout("OAK");
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        engine.World.AddAircraft(ac);
        return engine;
    }

    private CommandResult Send(SimulationEngine engine, AircraftState ac, string text)
    {
        CommandResult result = engine.SendCommand(ac.Callsign, text);
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    [Theory]
    [InlineData("HoldingShort", "CTO, TLDCT SUNOL", TurnDirection.Left)]
    [InlineData("HoldingShort", "CTO, TRDCT SUNOL", TurnDirection.Right)]
    [InlineData("LinedUp", "CTO, TLDCT SUNOL", TurnDirection.Left)]
    [InlineData("LinedUp", "CTO, TRDCT SUNOL", TurnDirection.Right)]
    public void CtoCommaTurnDirect_ClearsWithTheTurnDirectAsTheDeparture(string state, string text, TurnDirection direction)
    {
        AircraftState ac = Fixture(state);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.True(result.Success, result.Message);
        TakeoffPhase takeoff = Assert.Single(ac.Phases!.Phases.OfType<TakeoffPhase>());
        DirectFixDeparture direct = Assert.IsType<DirectFixDeparture>(takeoff.Departure);
        Assert.Equal("SUNOL", direct.FixName);
        Assert.Equal(direction, direct.Direction);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
    }

    [Theory]
    [InlineData("CTO MRH, TLDCT SUNOL", "unable turn left, direct SUNOL: the takeoff clearance already assigns runway heading")]
    [InlineData("CTO MRH, TRDCT SUNOL", "unable turn right, direct SUNOL: the takeoff clearance already assigns runway heading")]
    public void CtoWithTheSlotFilled_TurnDirectRefusesNamingWhatTheClearanceCarries(string text, string expected)
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.False(result.Success, result.Message);
        Assert.Equal(expected, result.Message);
        Assert.DoesNotContain(ac.Phases!.Phases.OfType<LinedUpAndWaitingPhase>(), p => p.HasTakeoffClearance);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>
    /// With the filed route continuing past the fix ("SUNOL ALTAM"), "CTO, TLDCT SUNOL" builds the same departure as the
    /// modifier form "CTO TLDCT SUNOL" given the same aircraft.
    /// </summary>
    [Theory]
    [InlineData("TLDCT")]
    [InlineData("TRDCT")]
    public void CtoCommaTurnDirect_RouteContinuingPastTheFix_BuildsTheModifierFormsDeparture(string verb)
    {
        AircraftState modifier = HoldingShortOak28R("CTTD2", "SUNOL ALTAM");
        CommandResult modifierResult = Send(Engine(modifier), modifier, $"CTO {verb} SUNOL");
        Assert.True(modifierResult.Success, modifierResult.Message);
        AircraftState comma = HoldingShortOak28R("CTTD2", "SUNOL ALTAM");

        CommandResult result = Send(Engine(comma), comma, $"CTO, {verb} SUNOL");

        Assert.True(result.Success, result.Message);
        DirectFixDeparture expected = Assert.IsType<DirectFixDeparture>(Assert.Single(modifier.Phases!.Phases.OfType<TakeoffPhase>()).Departure);
        DirectFixDeparture actual = Assert.IsType<DirectFixDeparture>(Assert.Single(comma.Phases!.Phases.OfType<TakeoffPhase>()).Departure);
        _output.WriteLine($"modifier {expected} comma {actual}");
        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// A pattern exit with a turn direct beside it ("CTO MRC, TLDCT SUNOL") flies the exit: the direct is queued behind it, still
    /// queued once the aircraft is in the exit leg, and flown as the exit completes, as a DCT beside it is.
    /// </summary>
    [Theory]
    [InlineData("CTO MRC, TLDCT SUNOL")]
    [InlineData("CTO MRC, TRDCT SUNOL")]
    public void VfrCtoPatternExitCommaTurnDirect_FliesTheDirectOnceTheExitCompletes(string text)
    {
        AircraftState ac = HoldingShortOak28R("CTTD3", "");
        ac.FlightPlan.FlightRules = "VFR";
        ac.FlightPlan.Altitude = PlannedAltitude.Vfr(5500);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.True(result.Success, result.Message);
        CommandBlock gate = Assert.Single(ac.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.AfterDepartureTurnGate);
        TickUntil(engine, ac, a => a.Phases?.EffectivePhase is PatternExitPhase, 300);
        PatternExitPhase exit = Assert.IsType<PatternExitPhase>(ac.Phases?.EffectivePhase);
        Assert.False(gate.IsApplied, "the direct fired before the pattern exit completed");

        TickUntil(engine, ac, _ => gate.IsApplied, 240);

        Assert.True(gate.IsApplied, "the queued direct never fired");
        Assert.Equal(PhaseStatus.Completed, exit.Status);
        Assert.Equal("SUNOL", string.Join(" ", ac.Targets.NavigationRoute.Select(n => n.Name)));
    }

    private static void TickUntil(SimulationEngine engine, AircraftState ac, Func<AircraftState, bool> reached, int seconds)
    {
        for (int t = 0; (t < seconds) && !reached(ac); t++)
        {
            engine.TickOneSecond();
        }
    }
}
