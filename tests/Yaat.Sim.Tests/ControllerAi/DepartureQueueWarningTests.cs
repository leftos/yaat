using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// Four departures the AI taxis to runway 30 at KOAK and nobody clears for takeoff: what the AI positions report of the queue.
/// </summary>
public class DepartureQueueWarningTests
{
    private const int QueueBudgetSeconds = 1500;
    private const int WithheldSeconds = 700;
    private const string StuckCallsign = "N5STK";

    /// <summary>The queue's aircraft and the terminal stands they start on, from which runway 30 is reached without crossing another.</summary>
    private static readonly (string Callsign, string Stand)[] Departures = [("N1QU", "29"), ("N2QU", "27"), ("N3QU", "25"), ("N4QU", "23")];

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public DepartureQueueWarningTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void AStalledQueue_OpensOneAnomaly_NamingTheFrontAndThoseBehindIt()
    {
        if (_zoa is null)
        {
            return;
        }

        var run = QueueRun.CabWorkedByTheAi(_zoa, Departures);
        AircraftState front = run.FormQueue();
        run.Run(WithheldSeconds);

        AiAnomalyEvent opened = Assert.Single(run.Opened);
        Assert.Equal((AiAnomalyKind.DepartureQueueStalled, "30"), (opened.Kind, opened.SubjectKey));
        Assert.Equal($"runway 30, front {front.Callsign}, 3 behind, not moving for {StuckAircraftRule.StuckAfterSeconds:F0}s", opened.Detail);
        Assert.Null(AiAnomalyReport.Of(opened).Callsign);
    }

    [Fact]
    public void AStalledQueue_WithAPersonOnTower_OpensNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        var run = QueueRun.TowerWorkedByAPerson(_zoa, Departures);
        run.FormQueue();
        run.Run(WithheldSeconds);

        Assert.Empty(run.Opened);
    }

    [Fact]
    public void AStalledQueue_WhoseFrontIsHeldForRelease_OpensNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        var run = QueueRun.CabWorkedByTheAi(_zoa, Departures);
        AircraftState front = run.FormQueue();
        front.Ground.HeldForRelease = true;
        run.Run(WithheldSeconds);

        Assert.Empty(run.Opened);
    }

    [Fact]
    public void AnAircraftStuckElsewhere_BesideAStalledQueue_OpensItsOwn()
    {
        if (_zoa is null)
        {
            return;
        }

        var run = QueueRun.CabWorkedByTheAi(_zoa, [.. Departures, (StuckCallsign, "SIG1")]);
        run.BlockTheTaxiOf(StuckCallsign);
        run.FormQueue();
        run.Run(WithheldSeconds);

        Assert.Equal(
            [(AiAnomalyKind.StuckAircraft, StuckCallsign), (AiAnomalyKind.DepartureQueueStalled, "30")],
            run.Opened.Select(e => (e.Kind, e.SubjectKey)).Order()
        );
    }

    [Fact]
    public void AStalledQueue_WhoseFrontDeparts_AndWhoseNextStops_OpensAtMostOneMore()
    {
        if (_zoa is null)
        {
            return;
        }

        var run = QueueRun.CabWorkedByTheAi(_zoa, Departures);
        AircraftState front = run.FormQueue();
        run.Run(WithheldSeconds);
        Assert.Single(run.Opened);

        Assert.True(run.Engine.SendCommand(front.Callsign, "CTO").Success);
        run.RunUntil(() => run.AtTheBar().Any(ac => ac.Callsign != front.Callsign), 300);
        run.Run(200);

        Assert.InRange(run.Opened.Count, 1, 2);
        Assert.All(run.Opened, e => Assert.Equal((AiAnomalyKind.DepartureQueueStalled, "30"), (e.Kind, e.SubjectKey)));
    }

    [Theory]
    [InlineData("SFO", "28R")]
    [InlineData("OAK", "10L")]
    public void ALoneAircraft_BesideAnotherQueue_OpensNothing(string airport, string runway)
    {
        if (_zoa is null)
        {
            return;
        }

        var cab = HandBuiltCab.Over(_zoa, TestAiPositions.OakGround(_zoa));
        cab.Holding("N1QU", "OAK", "28R", StuckAircraftRule.StuckAfterSeconds);
        cab.Holding("N2QU", airport, runway, 10);
        cab.Queued("N3QU", airport, runway, "N2QU");
        cab.Queued("N4QU", airport, runway, "N3QU");

        Assert.Empty(cab.Evaluate(StuckAircraftRule.StuckAfterSeconds));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AFrontJustReleased_IsTimedFromItsRelease(int releases)
    {
        if (_zoa is null)
        {
            return;
        }

        var run = QueueRun.CabWorkedByTheAiWithIfrDepartures(_zoa, Departures);
        AircraftState front = run.FormQueue();
        Assert.False(run.Engine.Scenario!.SoloTrainingMode);

        for (int release = 1; release <= releases; release++)
        {
            Assert.True(run.Engine.SendCommand(front.Callsign, "HFR OAK").Success);
            run.Run(1);
            run.Opened.Clear();
            run.Run(WithheldSeconds);
            Assert.True(front.Ground.HeldForRelease);
            Assert.Empty(run.Opened);

            Assert.True(run.Engine.SendCommand(front.Callsign, $"REL {front.Callsign}").Success);
            run.Run((int)StuckAircraftRule.StuckAfterSeconds - 1);
            Assert.False(front.Ground.ReleasedForDeparture);
            Assert.Empty(run.Opened);
        }

        run.Run(2);
        AiAnomalyEvent opened = Assert.Single(run.Opened);
        Assert.Equal((AiAnomalyKind.DepartureQueueStalled, "30"), (opened.Kind, opened.SubjectKey));
    }

    [Fact]
    public void AFrontGivenAnotherRunway_AtItsBar_StaysOneEpisode()
    {
        if (_zoa is null)
        {
            return;
        }

        var cab = HandBuiltCab.Over(_zoa, TestAiPositions.SfoGround(_zoa));
        AircraftState front = cab.Holding("N1QU", "SFO", "1L", StuckAircraftRule.StuckAfterSeconds);
        cab.Queued("N2QU", "SFO", "1L", "N1QU");
        AiAnomalyEvent opened = Assert.Single(cab.Evaluate(StuckAircraftRule.StuckAfterSeconds));
        Assert.Equal("1L", opened.SubjectKey);
        Assert.StartsWith("runway 1L,", opened.Detail, StringComparison.Ordinal);

        front.Phases!.AssignedRunway = Runway("SFO", "28R");

        Assert.Empty(cab.Evaluate(StuckAircraftRule.StuckAfterSeconds + 1));
    }

    private static RunwayInfo Runway(string airport, string runway) =>
        NavigationDatabase.Instance.GetRunway(airport, runway) ?? throw new InvalidOperationException($"{airport} has no runway {runway}");

    /// <summary>Aircraft placed by hand at bars and behind them, and the stall rule evaluated over them for one cab position.</summary>
    private sealed class HandBuiltCab(SimulationEngine engine, AiPositionConfig position)
    {
        private readonly RuleProbe _probe = new(engine, position);
        private readonly StuckAircraftRule _rule = new();
        private readonly List<AircraftState> _aircraft = [];

        public static HandBuiltCab Over(ArtccConfigRoot zoa, AiPositionConfig position) =>
            new(AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, [position]), position);

        public AircraftState Holding(string callsign, string airport, string runway, double stoodSeconds)
        {
            var bar = new HoldShortPoint
            {
                NodeId = 1,
                Reason = HoldShortReason.DestinationRunway,
                TargetName = runway,
            };
            return Add(callsign, airport, runway, new HoldingShortPhase(bar, HoldShortArrival.HeldShort) { ElapsedSeconds = stoodSeconds });
        }

        public void Queued(string callsign, string airport, string runway, string behind) =>
            Add(callsign, airport, runway, new TaxiingPhase()).Ground.AutoYieldTarget = behind;

        /// <summary>The departure-queue events of one evaluation.</summary>
        public List<AiAnomalyEvent> Evaluate(double now)
        {
            _rule.Evaluate(_probe.Scope(_aircraft, now));
            return [.. engine.Scenario!.AiAnomalies.Drain().Where(e => e.Kind == AiAnomalyKind.DepartureQueueStalled)];
        }

        private AircraftState Add(string callsign, string airport, string runway, Phase phase)
        {
            var aircraft = new AircraftState
            {
                Callsign = callsign,
                AircraftType = "B738",
                Position = GroundRuleHarness.OakLayout().Nodes.Values.First().Position,
                IsOnGround = true,
                AirportId = airport,
                Phases = new PhaseList { AssignedRunway = Runway(airport, runway) },
            };
            aircraft.Phases.Add(phase);
            _aircraft.Add(aircraft);
            return aircraft;
        }
    }

    /// <summary>One run of the queue: the engine, and every stall anomaly the AI positions opened so far.</summary>
    private sealed class QueueRun
    {
        private QueueRun(
            ArtccConfigRoot zoa,
            IReadOnlyList<(string Callsign, string Stand)> aircraft,
            IReadOnlyList<AiPositionConfig> positions,
            string flightRules
        )
        {
            Engine = AiTestFixture.LoadWith(
                ParkedAt(aircraft, flightRules),
                zoa,
                7,
                positions,
                "30",
                p => (p.Role == ControlRole.Local) ? new LocalBrain(p) : new GroundBrain(p)
            );
        }

        public SimulationEngine Engine { get; }

        /// <summary>The queue and stuck-aircraft anomalies opened so far, in order.</summary>
        public List<AiAnomalyEvent> Opened { get; } = [];

        public static QueueRun CabWorkedByTheAi(ArtccConfigRoot zoa, IReadOnlyList<(string Callsign, string Stand)> aircraft) =>
            new(zoa, aircraft, [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)], "VFR");

        /// <summary>The same cab over IFR departures, the only ones a hold for release holds.</summary>
        public static QueueRun CabWorkedByTheAiWithIfrDepartures(ArtccConfigRoot zoa, IReadOnlyList<(string Callsign, string Stand)> aircraft) =>
            new(zoa, aircraft, [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)], "IFR");

        public static QueueRun TowerWorkedByAPerson(ArtccConfigRoot zoa, IReadOnlyList<(string Callsign, string Stand)> aircraft)
        {
            var run = new QueueRun(zoa, aircraft, [TestAiPositions.OakGround(zoa)], "VFR");
            TowerWorkedStaffing.Install(run.Engine, personWorksTower: true);
            return run;
        }

        /// <summary>Runs until one departure holds at the bar of 30 and the other three wait behind it; returns the front.</summary>
        public AircraftState FormQueue()
        {
            RunUntil(() => (AtTheBar().Count == 1) && (Behind() == Departures.Length - 1), QueueBudgetSeconds);
            return Assert.Single(AtTheBar());
        }

        public void Run(int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                AiTestFixture.Tick(Engine, 1);
                Opened.AddRange(
                    Engine
                        .Scenario!.AiAnomalies.Drain()
                        .Where(e => e.Event == AiAnomalyEventKind.Opened)
                        .Where(e => e.Kind is AiAnomalyKind.DepartureQueueStalled or AiAnomalyKind.StuckAircraft)
                );
            }
        }

        public void RunUntil(Func<bool> until, int budgetSeconds)
        {
            for (int i = 0; (i < budgetSeconds) && !until(); i++)
            {
                Run(1);
            }

            Assert.True(until(), $"not reached in {budgetSeconds}s: {Describe()}");
        }

        public List<AircraftState> AtTheBar() => [.. Engine.World.GetSnapshot().Where(GroundWaitChain.IsAtOwnDepartureBar)];

        /// <summary>Taxis the aircraft toward 28R and stands another in its way once it rolls.</summary>
        public void BlockTheTaxiOf(string callsign)
        {
            Assert.True(Engine.SendCommand(callsign, "TAXIAUTO 28R").Success);
            AircraftState taxier = AiTestFixture.TickUntil(Engine, callsign, ac => ac.GroundSpeed > 5, 60);
            AirportGroundLayout layout = GroundRuleHarness.OakLayout();
            GroundNode ahead = taxier
                .Ground.AssignedTaxiRoute!.Segments.Select(s => layout.Nodes[s.ToNodeId])
                .First(n => GeoMath.DistanceNm(taxier.Position, n.Position) * GeoMath.FeetPerNm > 500);
            GroundRuleHarness.HoldingOnTheTaxiway(Engine, layout, "N6BLK", ahead.Position, taxier.Position);
        }

        private int Behind()
        {
            var byCallsign = Engine.World.GetSnapshot().ToDictionary(ac => ac.Callsign, StringComparer.OrdinalIgnoreCase);
            return byCallsign.Values.Count(ac => GroundWaitChain.IsQueuedForDeparture(ac, byCallsign));
        }

        private string Describe() =>
            string.Join(
                " | ",
                Engine
                    .World.GetSnapshot()
                    .Select(ac => $"{ac.Callsign} {ac.Phases?.CurrentPhase?.Name} gs={ac.GroundSpeed:F0} yield={ac.Ground.AutoYieldTarget}")
            );

        private static string ParkedAt(IReadOnlyList<(string Callsign, string Stand)> aircraft, string flightRules)
        {
            JsonObject root = JsonNode.Parse(AiTestFixture.ParkedAtOak)!.AsObject();
            string template = root["aircraft"]![0]!.ToJsonString();
            var parked = new JsonArray();
            foreach ((string callsign, string stand) in aircraft)
            {
                JsonObject one = JsonNode.Parse(template)!.AsObject();
                one["id"] = callsign;
                one["aircraftId"] = callsign;
                one["startingConditions"]!["parking"] = stand;
                one["flightplan"]!["rules"] = flightRules;
                parked.Add(one);
            }

            root["aircraft"] = parked;
            return root.ToJsonString();
        }
    }
}
