using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>AI Ground's choice among the push targets of an OAK stand, driven through the push rule.</summary>
public class PushServiceTests
{
    /// <summary>A stand with three push targets, <c>S1</c>, <c>S</c> and <c>W</c>.</summary>
    private const string ThreeWayStand = "9";

    private const string SecondCallsign = "N352SP";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public PushServiceTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void PusherOnTheFirstClearTargetsLane_TheNextClearTargetIsPushedTo()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt(ThreeWayStand), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        IReadOnlyList<PrecomputedPushTarget> targets = TargetsOf(engine, aircraft);
        AiCommandRequest unhindered = FirstAnswer(engine, ground, [aircraft]);
        Assert.Equal(targets[0].Command, unhindered.Canonical);

        AircraftState pusher = FarPusher(layout, [targets[0].Name]);
        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, pusher]);

        Assert.Equal(targets[1].Command, issued.Canonical);
    }

    [Fact]
    public void EveryClearTargetsLaneBusy_TheFirstClearTargetIsPushedTo()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt(ThreeWayStand), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        IReadOnlyList<PrecomputedPushTarget> targets = TargetsOf(engine, aircraft);

        AircraftState pusher = FarPusher(layout, [.. targets.Select(target => target.Name)]);
        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, pusher]);

        Assert.Equal(targets[0].Command, issued.Canonical);
    }

    /// <summary>
    /// The jet turned off its stand's heading cannot fly the plan onto <c>S</c>; a jet parked with no request at the first target's
    /// end blocks the other two, so the wait is hopeless and flagged at the first standby.
    /// </summary>
    [Fact]
    public void HopelessStandby_AnomalyListsEveryTargetInPlanOrder_TheUnflyableOneIncluded()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt(ThreeWayStand), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        IReadOnlyList<PrecomputedPushTarget> targets = TargetsOf(engine, aircraft);
        aircraft.TrueHeading = new TrueHeading(aircraft.TrueHeading.Degrees + 90);
        AircraftState atFirst = ParkedAtTargetEnd(layout, aircraft, targets[0], "N1BLK");

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, atFirst]);

        Assert.True(IsStandby(issued.Canonical), issued.Canonical);
        AiAnomalyEvent opened = Assert.Single(engine.Scenario!.AiAnomalies.Drain(), e => e.Kind == AiAnomalyKind.PushbackHeld);
        string expected = $"{targets[0].Command} blocked by N1BLK, {targets[1].Command} unflyable, {targets[2].Command} blocked by N1BLK";
        Assert.Equal($"pushback from stand 9 held, nothing it waits for can clear: no push target clear ({expected})", opened.Detail);
    }

    /// <summary>
    /// The jet on stand 9, moved behind stand 25, blocks every target of the jet there and is blocked by it on some of its own,
    /// with another clear: it can push out of the way, so the second jet's wait is not hopeless and no anomaly opens.
    /// </summary>
    [Fact]
    public void TwoAskersBlockingEachOther_TheBlockerWithAClearTarget_TheStandbyIsNotFlagged()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt(ThreeWayStand, "25"), _zoa, 7, [ground]);
        AircraftState blocker = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState waiter = PushbackRequested(engine, SecondCallsign, 180);
        AirportGroundLayout layout = engine.ResolveGroundLayout(blocker)!;
        GroundNode stand = layout.FindParkingByName("25")!;
        TrueHeading nose = stand.TrueHeading!.Value;
        LatLon behind = GeoMath.ProjectPoint(stand.Position, new TrueHeading(nose.Degrees + 180), 210 / GeoMath.FeetPerNm);
        blocker.Position = GeoMath.ProjectPoint(behind, new TrueHeading(nose.Degrees + 90), -100 / GeoMath.FeetPerNm);
        blocker.TrueHeading = new TrueHeading(nose.Degrees + 180);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([blocker, waiter], now));
        for (double t = 0; (t <= 60) && !probe.Sink.Issued.Any(issued => issued.Callsign == SecondCallsign); t += 1)
        {
            rule.Evaluate(probe.Scope([blocker, waiter], now + AiPacing.ThinkMaxSeconds + t));
        }

        AiCommandRequest push = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == AiTestFixture.Callsign);
        Assert.StartsWith("PUSH ", push.Canonical, StringComparison.Ordinal);
        AiCommandRequest standby = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == SecondCallsign);
        Assert.Contains($"blocked by {AiTestFixture.Callsign}", standby.Intent.Rationale, StringComparison.Ordinal);
        Assert.False(engine.Scenario!.AiAnomalies.IsOpen(AiAnomalyKind.PushbackHeld, ground.PositionId, SecondCallsign));
    }

    private static AiCommandRequest FirstAnswer(SimulationEngine engine, AiPositionConfig ground, List<AircraftState> world)
    {
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;
        rule.Evaluate(probe.Scope(world, now));
        rule.Evaluate(probe.Scope(world, now + AiPacing.ThinkMaxSeconds));
        return Assert.Single(probe.Sink.Issued);
    }

    private static IReadOnlyList<PrecomputedPushTarget> TargetsOf(SimulationEngine engine, AircraftState aircraft)
    {
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        AirplaneDesignGroup group = AirplaneDesignGroups.GroupForType(aircraft.AircraftType);
        IReadOnlyList<PrecomputedPushTarget> targets = engine.World.PushPlans.PlanStand(layout, aircraft.Ground.ParkingSpot!, group)!.Targets;
        Assert.Equal(3, targets.Count);
        Assert.Equal(3, targets.Select(target => target.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        return targets;
    }

    /// <summary>A tug far from the asking stand's ramp area (off RON9), whose queued moves end on <paramref name="lanes"/>.</summary>
    private static AircraftState FarPusher(AirportGroundLayout layout, IReadOnlyList<string> lanes)
    {
        LatLon at = layout.FindParkingByName("RON9")!.Position;
        LatLon legEnd = GeoMath.ProjectPoint(at, new TrueHeading(180), 300.0 / GeoMath.FeetPerNm);
        var pusher = new AircraftState
        {
            Callsign = "N8PSH",
            AircraftType = "B738",
            Position = at,
            TrueHeading = new TrueHeading(0),
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        foreach (string _ in lanes)
        {
            pusher.Phases.Add(
                new PushbackPhase
                {
                    Move = TugMove.ToPoint(PushbackLegKind.Push, legEnd),
                    PlannedEnd = legEnd,
                    StartsAtStand = true,
                    ContinuesIntoNextMove = false,
                    ContinuesStandPushOff = false,
                }
            );
        }

        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty, layout));
        foreach ((PushbackPhase move, string lane) in pusher.Phases.Phases.OfType<PushbackPhase>().Zip(lanes))
        {
            move.EndTaxiway = lane;
        }

        pusher.Ground.PushedBackFrom = "RON9";
        return pusher;
    }

    /// <summary>A B738 parked with no request where <paramref name="target"/> ends.</summary>
    private static AircraftState ParkedAtTargetEnd(AirportGroundLayout layout, AircraftState subject, PrecomputedPushTarget target, string callsign)
    {
        PushMoveEntry last = target.Moves[^1];
        var parked = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = new LatLon(last.PlannedEndLatitude, last.PlannedEndLongitude),
            TrueHeading = subject.TrueHeading,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        parked.Phases.Add(new AtParkingPhase());
        parked.Phases.Start(CommandDispatcher.BuildMinimalContext(parked, ActiveRunways.Empty, layout));
        return parked;
    }

    private static AircraftState PushbackRequested(SimulationEngine engine, string callsign, int budgetSeconds) =>
        AiTestFixture.TickUntil(
            engine,
            callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Pushback },
            budgetSeconds
        );

    private static string JetAt(string stand) =>
        AiTestFixture
            .ParkedAtOak.Replace("\"C172\"", "\"B738\"", StringComparison.Ordinal)
            .Replace("\"cruiseSpeed\": 100", "\"cruiseSpeed\": 430", StringComparison.Ordinal)
            .Replace("\"parking\": \"SIG1\"", $"\"parking\": \"{stand}\"", StringComparison.Ordinal);

    private static string TwoJetsAt(string firstStand, string secondStand)
    {
        string scenario = JetAt(firstStand);
        int start = scenario.IndexOf("    {", scenario.IndexOf("\"aircraft\"", StringComparison.Ordinal), StringComparison.Ordinal);
        int end = scenario.IndexOf("\n  ]", start, StringComparison.Ordinal);
        string second = scenario[start..end]
            .TrimEnd()
            .Replace("\"id\": \"a1\"", "\"id\": \"a2\"", StringComparison.Ordinal)
            .Replace(AiTestFixture.Callsign, SecondCallsign, StringComparison.Ordinal)
            .Replace($"\"parking\": \"{firstStand}\"", $"\"parking\": \"{secondStand}\"", StringComparison.Ordinal);
        return scenario.Insert(end, ",\n" + second);
    }
}
