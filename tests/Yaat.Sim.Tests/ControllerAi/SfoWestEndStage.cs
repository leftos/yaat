using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>What a departure on a 28 is doing.</summary>
public enum WestEndDoing
{
    LinedUpAndWaiting,
    ClearedForTakeoff,
    Rolling,
    AirborneShortOfZ,
    AirbornePastZ,
}

/// <summary>The staging the west-end tests share: the arrival that comes round it, a departure on a 28, and the cab's brains over them.</summary>
internal static class SfoWestEndStage
{
    public const string The28sDepart = "28/28";
    public const string The01sDepart = "SFOW";
    public const string DepartureCallsign = "SWA28";
    public const string TrailingCallsign = "UAL4608";

    public static ControllerAiConfig Configured(string configuration) =>
        new()
        {
            Seed = 1,
            EnabledPositionIds = [],
            RoleOverrides = AiTestFixture.NoOverrides,
            RunwayInUse = null,
            RunwayConfigurations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["SFO"] = configuration },
        };

    public static (SimulationEngine Engine, AircraftState Jet, AiPositionConfig Ground) LandedAtE(string configuration)
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = SfoNorthSideArrivalTests.LandedAtE();
        engine.Scenario!.ControllerAi = Configured(configuration);
        return (engine, jet, ground);
    }

    public static RunwayInfo Runway(string end) => NavigationDatabase.Instance.GetRunway("SFO", end)!;

    public static DepartureClearanceInfo Clearance(ClearanceType type) => new() { Type = type, Departure = new DefaultDeparture() };

    /// <summary>
    /// A B738 departing on the runway, as its phases and its position show it. One lined up stays there whatever its clearance says, since
    /// nothing satisfies the wait.
    /// </summary>
    public static AircraftState DepartureOn(string end, WestEndDoing doing, AirportGroundLayout layout)
    {
        RunwayInfo runway = Runway(end);
        double alongFt = doing switch
        {
            WestEndDoing.Rolling => 2000.0,
            WestEndDoing.AirborneShortOfZ => 8000.0,
            WestEndDoing.AirbornePastZ => 20000.0,
            _ => 300.0,
        };
        bool airborne = doing is WestEndDoing.AirborneShortOfZ or WestEndDoing.AirbornePastZ;
        var aircraft = new AircraftState
        {
            Callsign = DepartureCallsign,
            AircraftType = "B738",
            Position = GateTraffic.PointAlong(runway, alongFt),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = airborne ? 500.0 : runway.ElevationFt,
            IndicatedAirspeed = airborne ? 150.0 : ((doing == WestEndDoing.Rolling) ? 90.0 : 0.0),
            IsOnGround = !airborne,
            AirportId = "SFO",
            Phases = new PhaseList { AssignedRunway = runway, DepartureRunway = runway },
        };
        aircraft.Ground.Layout = layout;
        aircraft.Phases.DepartureClearance = Clearance(
            (doing == WestEndDoing.LinedUpAndWaiting) ? ClearanceType.LineUpAndWait : ClearanceType.ClearedForTakeoff
        );
        if (airborne)
        {
            aircraft.Phases.Add(new InitialClimbPhase());
        }
        else
        {
            if (doing != WestEndDoing.Rolling)
            {
                aircraft.Phases.Add(new LinedUpAndWaitingPhase());
            }

            aircraft.Phases.Add(new TakeoffPhase());
        }

        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        return aircraft;
    }

    public static AiPositionConfig SfoTower() => TestAiPositions.TowerCab(TestArtccConfig.LoadZoa()!, "SFO_TWR", ControlRole.Local, "SFO");

    /// <summary>The arrival off 28L at E, taxiing to 41-12 with its hold short of Z2, the 28s departing.</summary>
    public static CabRun Taxiing(Func<AiPositionConfig, IPositionBrain[]> brains, bool towerWorked)
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE(The28sDepart);
        TaxiInRequested(jet, "41-12", engine.Scenario!.ElapsedSeconds);
        var run = new CabRun(engine, jet, brains(ground), towerWorked ? [ground, SfoTower()] : [ground]);
        run.Until(() => jet.Ground.AssignedTaxiRoute is not null, 60);
        return run;
    }

    /// <summary>The same, standing at Z2 with its request made and nobody answering.</summary>
    public static CabRun HeldAtZ2(Func<AiPositionConfig, IPositionBrain[]> brains)
    {
        CabRun run = Taxiing(brains, towerWorked: true);
        run.Until(() => (run.Jet.Phases?.CurrentPhase is HoldingShortPhase) && (run.Jet.GroundSpeed < 0.5) && (run.Said.Count > 0), 900);
        return run;
    }

    /// <summary>The arrival asking for its taxi in a room that runs AI Ground and the given Local.</summary>
    public static (SimulationEngine Engine, AircraftState Jet, List<string> Said) InTheRoom(
        string configuration,
        Func<AiPositionConfig, IPositionBrain> localBrain
    )
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE(configuration);
        AiPositionConfig tower = SfoTower();
        engine.ControllerAi = new AiControllerService(
            [new GroundBrain(ground), localBrain(tower)],
            new HeadlessAiStaffing([ground, tower], engine.Scenario!),
            new EngineAiCommandSink(engine),
            Configured(configuration)
        );
        List<string> said = [];
        engine.WarningEmitted += (_, warning) =>
        {
            if (warning.StartsWith("[AI-COORD]", StringComparison.Ordinal))
            {
                said.Add(warning);
            }
        };
        TaxiInRequested(jet, "41-12", engine.Scenario!.ElapsedSeconds);
        return (engine, jet, said);
    }

    /// <summary>The same with the jet standing at Z2 for a departure on 28L that is cleared for takeoff.</summary>
    public static (SimulationEngine Engine, AircraftState Jet, List<string> Said) HeldInTheRoom(Func<AiPositionConfig, IPositionBrain> localBrain)
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = InTheRoom(The28sDepart, localBrain);
        engine.World.AddAircraft(DepartureOn("28L", WestEndDoing.ClearedForTakeoff, jet.Ground.Layout!));
        AiTestFixture.TickUntil(
            engine,
            jet.Callsign,
            aircraft => (aircraft.Phases?.CurrentPhase is HoldingShortPhase) && (aircraft.GroundSpeed < 0.5),
            900
        );
        Assert.NotEmpty(said);
        return (engine, jet, said);
    }

    /// <summary>
    /// A second jet on the first one's route, at least <paramref name="backFt"/> behind its hold at Z2, taxiing to the same stand with the
    /// same hold.
    /// </summary>
    public static AircraftState TrailingJet(CabRun run, double backFt)
    {
        AirportGroundLayout layout = run.Jet.Ground.Layout!;
        List<TaxiRouteSegment> legs = run.Jet.Ground.AssignedTaxiRoute!.Segments;
        int hold = Assert.IsType<HoldingShortPhase>(run.Jet.Phases?.CurrentPhase).HoldShort.NodeId;
        int at = legs.FindIndex(leg => leg.ToNodeId == hold);
        while (GeoMath.DistanceNm(layout.Nodes[legs[at].FromNodeId].Position, layout.Nodes[hold].Position) * GeoMath.FeetPerNm < backFt)
        {
            at--;
        }

        GroundNode from = layout.Nodes[legs[at].FromNodeId];
        var nose = new TrueHeading(legs[at].Edge.DepartureBearing);
        AircraftState trailing = SfoGroundHarness.SpawnAt(
            new SfoGround(run.Engine, layout),
            TrailingCallsign,
            "B738",
            (from, nose),
            new HoldingInPositionPhase()
        );
        string taxi = from.Edges.Any(edge => edge.MatchesTaxiway("Z")) ? "TAXI Z C @41-12 HS Z2" : "TAXI B Z C @41-12 HS Z2";
        CommandResult told = run.Engine.SendCommand(TrailingCallsign, taxi);
        Assert.True(told.Success, told.Message);
        run.World.Add(trailing);
        return trailing;
    }

    /// <summary>
    /// The cab's brains over the engine, tick after tick, on one coordination bus: the jet moves in the engine, and any other aircraft of
    /// <see cref="World"/> stays as it was put. Each command is dispatched as the AI position's and settles at once.
    /// </summary>
    public sealed class CabRun(SimulationEngine engine, AircraftState jet, IPositionBrain[] brains, AiPositionConfig[] staffed)
    {
        public SimulationEngine Engine => engine;

        public AircraftState Jet => jet;

        public List<AircraftState> World { get; } = [jet];

        public AiCoordinationBus Bus { get; } = new();

        public double Now => engine.Scenario!.ElapsedSeconds;

        /// <summary>The lines between the positions, and when each was said.</summary>
        public List<string> Said { get; } = [];

        public List<double> SaidAt { get; } = [];

        public List<string> Issued { get; } = [];

        /// <summary>Each release, with what its aircraft was doing when it was given.</summary>
        public List<(string Callsign, Phase? Phase)> Released { get; } = [];

        public List<AiAnomalyEvent> Anomalies { get; } = [];

        public void For(int seconds)
        {
            for (int second = 0; second < seconds; second++)
            {
                Tick();
            }
        }

        public void Until(Func<bool> reached, int budgetSeconds)
        {
            for (int second = 0; (second < budgetSeconds) && !reached(); second++)
            {
                Tick();
            }

            Assert.True(reached(), $"not within {budgetSeconds} s: {jet.Phases?.CurrentPhase?.Name}; {string.Join(" | ", Issued.Concat(Said))}");
        }

        public AiRuleScope Scope() => new RuleProbe(engine, staffed) { Coordination = Bus }.Scope(World, Now);

        private void Tick()
        {
            AiTestFixture.Tick(engine, 1);
            var sink = new RecordingAiCommandSink();
            AiTickContext context = AiTestFixture.Context(engine, World, staffed, Now, [], sink, Bus);
            Bus.Prune(World, staffed);
            foreach (IPositionBrain brain in brains)
            {
                brain.Tick(context);
            }

            IEnumerable<string> warnings = World.SelectMany(aircraft => aircraft.PendingWarnings);
            foreach (string line in warnings.Where(warning => warning.StartsWith("[AI-COORD]", StringComparison.Ordinal)))
            {
                Said.Add(line);
                SaidAt.Add(Now);
            }

            foreach (AiCommandRequest command in sink.Issued)
            {
                Issued.Add(command.Canonical);
                if (command.Canonical == "RES")
                {
                    Released.Add((command.Callsign, engine.FindAircraft(command.Callsign)?.Phases?.CurrentPhase));
                }

                CommandResult result = engine.DispatchAiCommand(command.From, command.Callsign, command.Canonical);
                Assert.True(result.Success, $"{command.Canonical} was refused: {result.Message}");
                brains.OfType<GroundBrain>().Single().Memos[command.Callsign].Complete(success: true, Now);
            }

            Anomalies.AddRange(engine.Scenario!.AiAnomalies.Drain());
        }
    }
}
