using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The Ground and Local brains together through the real engine: a departure from OAK's SIG1 to runway 30 is asked across, approved
/// across and sent across the parallels; and a replay with the AI off ends where the live run did.
/// </summary>
public partial class CrossingCoordinationE2ETests
{
    private const string ZoaSnapshotPath = "TestData/artcc-zoa-snapshot.json";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public CrossingCoordinationE2ETests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Departure_CrossesARunwayInUse_OnLocalsApproval_WithNoTimeout()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadBothBrains(_zoa);
        engine.Scenario!.ActiveRunways = ActiveRunways.Empty.With(
            "OAK",
            [new ActiveRunway("30", ActiveRunwayUse.Both), new ActiveRunway("28R", ActiveRunwayUse.Both)]
        );
        var said = new List<string>();
        engine.WarningEmitted += (_, warning) => said.Add(warning);
        var anomalies = new List<AiAnomalyEvent>();
        RunToTheTransfer(engine, anomalies);

        Assert.Contains(said, line => line.StartsWith("[AI-COORD] OAK_GND requests cross runway 28R at ", StringComparison.Ordinal));
        Assert.Contains(said, line => line.StartsWith("[AI-COORD] OAK_TWR approves crossing runway 28R at ", StringComparison.Ordinal));
        Assert.Contains(
            engine.Scenario.ActionLog.OfType<RecordedCommand>(),
            action =>
                (action.ConnectionId == AiConnectionId.Format(TestAiPositions.OakGround(_zoa).PositionId))
                && action.Command.StartsWith("CROSS 28R", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(anomalies, e => e.Kind is AiAnomalyKind.CoordinationTimeout or AiAnomalyKind.CommandRejected);
    }

    [Fact]
    public void TwoDepartures_EachClearedOffTheRunwayTheOtherMustCross_BothGetAcross()
    {
        if (_zoa is null)
        {
            return;
        }

        const string northbound = "N2NB";
        SimulationEngine engine = AiTestFixture.LoadWith(
            WithASecondDeparture(northbound, "29"),
            _zoa,
            7,
            [TestAiPositions.OakGround(_zoa), TestAiPositions.OakTower(_zoa)],
            null,
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new GroundBrain(p)
        );
        ClearToTaxiAndTakeOff(engine, AiTestFixture.Callsign, departure: "28L", crossing: "28R");
        ClearToTaxiAndTakeOff(engine, northbound, departure: "28R", crossing: "28L");

        SimScenarioState scenario = engine.Scenario!;
        bool Crossed(string callsign, string runway) =>
            scenario
                .ActionLog.OfType<RecordedCommand>()
                .Any(a => (a.Callsign == callsign) && a.Command.StartsWith($"CROSS {runway}", StringComparison.Ordinal));
        bool BothCrossed() => Crossed(AiTestFixture.Callsign, "28R") && Crossed(northbound, "28L");
        for (int t = 0; (t < 1200) && !BothCrossed(); t++)
        {
            AiTestFixture.Tick(engine, 1);
            AssertNeitherCrossesWhileTheOtherMayRoll(engine, engine.FindAircraft(AiTestFixture.Callsign), engine.FindAircraft(northbound));
        }

        Assert.True(Crossed(AiTestFixture.Callsign, "28R"), "the 28L departure never crossed 28R");
        Assert.True(Crossed(northbound, "28L"), "the 28R departure never crossed 28L");
    }

    [Fact]
    public void TwoDepartures_HeldAtEachOthersRunway_WithTheirTakeoffsInTheirPhases_BothGetAcross()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak.Replace("\"OAK\"", "\"SFO\"").Replace("SIG1", "B12"),
            _zoa,
            7,
            [TestAiPositions.SfoGround(_zoa), TestAiPositions.TowerCab(_zoa, "SFO_TWR", ControlRole.Local, "SFO")],
            null,
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new GroundBrain(p)
        );
        AiControllerService brains = engine.ControllerAi!;
        engine.ControllerAi = null;
        AircraftState for28R = HeldWithItsTakeoffInItsPhases(engine, "N1RR", ("28L", "E"), "28R");
        AircraftState for28L = HeldWithItsTakeoffInItsPhases(engine, "N2LL", ("28R", "C"), "28L");
        engine.ControllerAi = brains;
        engine.Scenario!.ActiveRunways = ActiveRunways.Empty.With(
            "SFO",
            [new ActiveRunway("28L", ActiveRunwayUse.Both), new ActiveRunway("28R", ActiveRunwayUse.Both)]
        );
        engine.Scenario.CommandRunDelayMinSeconds = 40;
        engine.Scenario.CommandRunDelayMaxSeconds = 40;

        bool Crossed(AircraftState aircraft, string runway) =>
            engine
                .Scenario.ActionLog.OfType<RecordedCommand>()
                .Any(a => (a.Callsign == aircraft.Callsign) && a.Command.StartsWith($"CROSS {runway}", StringComparison.Ordinal));
        for (int t = 0; (t < 1200) && !(Crossed(for28R, "28L") && Crossed(for28L, "28R")); t++)
        {
            AiTestFixture.Tick(engine, 1);
            AssertNeitherCrossesWhileTheOtherMayRoll(engine, for28R, for28L);
        }

        Assert.True(Crossed(for28R, "28L"), "the 28R departure never crossed 28L");
        Assert.True(Crossed(for28L, "28R"), "the 28L departure never crossed 28R");
    }

    [Fact]
    public void GroundAlone_ClearsACrossingOnce_WhileThePilotIsStillReacting()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak,
            _zoa,
            7,
            [TestAiPositions.OakGround(_zoa)],
            "30",
            p => new GroundBrain(p)
        );
        engine.Scenario!.CommandRunDelayMinSeconds = 10;
        engine.Scenario.CommandRunDelayMaxSeconds = 10;

        bool wasCrossing = false;
        bool across = false;
        for (int t = 0; (t < 1200) && !across; t++)
        {
            AiTestFixture.Tick(engine, 1);
            AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
            bool crossing = aircraft.Phases?.CurrentPhase is CrossingRunwayPhase;
            wasCrossing |= crossing;
            across = wasCrossing && !crossing && !CrossingBarsLeft(aircraft).Any(bar => !bar.IsCleared);
        }

        Assert.True(across, "the departure never got across");
        string[] crossings =
        [
            .. engine
                .Scenario.ActionLog.OfType<RecordedCommand>()
                .Select(action => action.Command)
                .Where(command => command.StartsWith("CROSS ", StringComparison.Ordinal)),
        ];
        Assert.NotEmpty(crossings);
        Assert.Equal(crossings.Distinct(), crossings);
    }

    [Fact]
    public void AnUnusedApproval_IsWithdrawn_OnATakeoffClearanceItsHolderCanUse_AndGroundIssuesNoCross()
    {
        if (_zoa is null)
        {
            return;
        }

        const string holder = "N2DP";
        SimulationEngine engine = AiTestFixture.LoadWith(
            WithASecondDeparture(holder, "SIG2"),
            _zoa,
            7,
            [TestAiPositions.OakGround(_zoa), TestAiPositions.OakTower(_zoa)],
            "30",
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new GroundBrain(p)
        );
        var said = new List<string>();
        engine.WarningEmitted += (_, warning) => said.Add(warning);
        CommandResult taxi = engine.SendCommand(holder, "TAXIAUTO 28R");
        Assert.True(taxi.Success, taxi.Message);
        AiCoordinationBus bus = engine.ControllerAi!.Coordination;
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => bus.Approvals("OAK").Any(c => c.Callsign == ac.Callsign), 900);
        Assert.False(bus.Approvals("OAK")[0].IsUsed);

        engine.Scenario!.CommandRunDelayMinSeconds = 10;
        engine.Scenario.CommandRunDelayMaxSeconds = 10;
        AircraftState departure = engine.FindAircraft(holder)!;
        Assert.DoesNotContain(
            departure.Ground.AssignedTaxiRoute!.HoldShortPoints,
            bar => (bar.Reason == HoldShortReason.RunwayCrossing) && !bar.IsCleared
        );
        CommandResult cleared = engine.SendCommand(holder, "CTO");
        Assert.True(cleared.Success, cleared.Message);
        AiTestFixture.Tick(engine, 1);
        Assert.Empty(bus.Approvals("OAK"));

        AiTestFixture.Tick(engine, 14);
        Assert.Empty(bus.Approvals("OAK"));
        Assert.Contains(said, line => line.StartsWith("[AI-COORD] OAK_TWR withdraws the crossing of runway 28R at ", StringComparison.Ordinal));
        Assert.DoesNotContain(
            engine.Scenario.ActionLog.OfType<RecordedCommand>(),
            action => (action.Callsign == AiTestFixture.Callsign) && action.Command.StartsWith("CROSS ", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// A departure for the parallel runway held at the crossed runway's bar between the two at SFO, where its route ends beyond the
    /// crossing: its line-up and takeoff follow the hold at once.
    /// </summary>
    private static AircraftState HeldWithItsTakeoffInItsPhases(
        SimulationEngine engine,
        string callsign,
        (string Runway, string Taxiway) crossing,
        string departure
    )
    {
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO")!;
        List<GroundNode> parallelBars = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, departure, crossing.Taxiway);
        GroundNode bar = TestLayoutNodes
            .RunwayHoldShortsOnTaxiway(layout, crossing.Runway, crossing.Taxiway)
            .MinBy(node => parallelBars.Min(other => GeoMath.DistanceNm(node.Position, other.Position)))!;
        GroundNode start = layout.FindNearestCenterlineNode(bar.Position.Lat, bar.Position.Lon, new TrueHeading(298), crossing.Runway)!;
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            new SfoGround(engine, layout),
            callsign,
            "B738",
            (start, new TrueHeading(GeoMath.BearingTo(start.Position, bar.Position))),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = engine.SendCommand(callsign, $"TAXIAUTO {departure}");
        Assert.True(taxi.Success, taxi.Message);
        CommandResult takeoff = engine.SendCommand(callsign, "CTO");
        Assert.True(takeoff.Success, takeoff.Message);
        AiTestFixture.TickUntil(engine, callsign, ac => ac.Phases?.CurrentPhase is HoldingShortPhase, 90);
        Assert.Equal(bar.Id, ((HoldingShortPhase)aircraft.Phases!.CurrentPhase!).HoldShort.NodeId);
        Assert.Contains(aircraft.Phases.Phases, phase => (phase is TakeoffPhase) && (phase.Status == PhaseStatus.Pending));
        return aircraft;
    }

    private static void AssertNeitherCrossesWhileTheOtherMayRoll(SimulationEngine engine, AircraftState? one, AircraftState? other)
    {
        if ((one is null) || (other is null))
        {
            return;
        }

        AiCoordinationBus bus = engine.ControllerAi!.Coordination;
        string at = $"at {engine.Scenario!.ElapsedSeconds:F0}s ({one.Phases?.CurrentPhase?.Name}; {other.Phases?.CurrentPhase?.Name})";
        Assert.False(MayRoll(one) && IsClearedAcross(other, bus), $"{other.Callsign} may cross while {one.Callsign} may roll {at}");
        Assert.False(MayRoll(other) && IsClearedAcross(one, bus), $"{one.Callsign} may cross while {other.Callsign} may roll {at}");
    }

    /// <summary>On the ground with its takeoff clearance, not rolling yet, and no crossing left on its way that it has not been given.</summary>
    private static bool MayRoll(AircraftState aircraft) =>
        aircraft.IsOnGround
        && (aircraft.Phases is { CurrentPhase: not TakeoffPhase } phases)
        && (
            (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff })
            || phases.Phases.Exists(phase => (phase is TakeoffPhase) && (phase.Status == PhaseStatus.Pending))
        )
        && (IsCrossingGiven(aircraft) || !CrossingBarsLeft(aircraft).Any(bar => !bar.IsCleared));

    /// <summary>Approved to cross, or sent across and not across yet.</summary>
    private static bool IsClearedAcross(AircraftState aircraft, AiCoordinationBus bus) =>
        aircraft.IsOnGround
        && (
            bus.Approvals(aircraft.Ground.LayoutAirportId ?? aircraft.AirportId).Any(crossing => crossing.Callsign == aircraft.Callsign)
            || (aircraft.Phases?.CurrentPhase is CrossingRunwayPhase)
            || IsCrossingGiven(aircraft)
            || CrossingBarsLeft(aircraft).Any(bar => bar.IsCleared)
        );

    private static bool IsCrossingGiven(AircraftState aircraft) =>
        aircraft.DeferredDispatches.Exists(d => d.Payload.Blocks.Exists(b => b.Commands.Exists(c => c is CrossRunwayCommand)))
        || ((aircraft.Phases?.CurrentPhase is HoldingShortPhase hold) && hold.Requirements.Any(requirement => requirement.IsSatisfied));

    private static IEnumerable<HoldShortPoint> CrossingBarsLeft(AircraftState aircraft)
    {
        HoldShortPoint? held = (aircraft.Phases?.CurrentPhase as HoldingShortPhase)?.HoldShort;
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        IEnumerable<HoldShortPoint> ahead = route?.HoldShortPoints.Where(bar => route.SegmentIndexAhead(bar.NodeId) != int.MaxValue) ?? [];
        return ahead.Concat(held is null ? [] : [held]).Where(bar => bar.Reason == HoldShortReason.RunwayCrossing);
    }

    /// <summary>
    /// Taxis the aircraft to <paramref name="departure"/> with its takeoff clearance stored and its crossing of the other runway
    /// uncleared.
    /// </summary>
    private static void ClearToTaxiAndTakeOff(SimulationEngine engine, string callsign, string departure, string crossing)
    {
        CommandResult taxi = engine.SendCommand(callsign, $"TAXIAUTO {departure}");
        Assert.True(taxi.Success, taxi.Message);
        CommandResult takeoff = engine.SendCommand(callsign, "CTO");
        Assert.True(takeoff.Success, takeoff.Message);
        AircraftState aircraft = engine.FindAircraft(callsign)!;
        Assert.Equal(ClearanceType.ClearedForTakeoff, aircraft.Phases?.DepartureClearance?.Type);
        Assert.Contains(
            aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints,
            bar => (bar.Reason == HoldShortReason.RunwayCrossing) && !bar.IsCleared && RunwayIdentifier.Parse(bar.TargetName!).Contains(crossing)
        );
    }

    private static string WithASecondDeparture(string callsign, string parking)
    {
        JsonNode root = JsonNode.Parse(AiTestFixture.ParkedAtOak)!;
        JsonArray aircraft = root["aircraft"]!.AsArray();
        JsonNode second = aircraft[0]!.DeepClone();
        second["id"] = "a2";
        second["aircraftId"] = callsign;
        second["startingConditions"]!["parking"] = parking;
        aircraft.Add(second);
        return root.ToJsonString();
    }

    [Fact]
    public void ReplayWithTheAiOff_EndsInTheLiveRunsSnapshot()
    {
        if (_zoa is null || !File.Exists(ZoaSnapshotPath))
        {
            return;
        }

        SimulationEngine live = LiveSession(_zoa);
        SimScenarioState scenario = live.Scenario!;
        RunToTheTransfer(live, []);
        Assert.Contains(scenario.ActionLog.OfType<RecordedCommand>(), action => action.Command.StartsWith("CROSS ", StringComparison.Ordinal));
        var recording = new SessionRecording
        {
            Version = 2,
            ScenarioJson = AiTestFixture.ParkedAtOak,
            RngSeed = 7,
            SessionStartUtc = scenario.SessionStartUtc,
            ArtccConfigJson = File.ReadAllText(ZoaSnapshotPath),
            ToweredAirportIds = scenario.ToweredAirports.Ids,
            Actions = [.. scenario.ActionLog],
            TotalElapsedSeconds = scenario.ElapsedSeconds,
            InitialControllerAi = scenario.ControllerAi!.ToSnapshot(),
        };

        var replay = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replay.Replay(recording, 0);
        while (replay.Scenario!.ElapsedSeconds < scenario.ElapsedSeconds)
        {
            replay.ReplayOneSecond();
        }

        Assert.Equal(SnapshotOf(live), SnapshotOf(replay));
    }

    /// <summary>
    /// The same session loaded as a room loads it, with the ARTCC config in place before the presets and everything it seeds
    /// (coordination channels, tower lists, ASDE-X), so its snapshot can be held against a replay's.
    /// </summary>
    private static SimulationEngine LiveSession(ArtccConfigRoot zoa)
    {
        SimulationEngine live = LoadBothBrains(zoa);
        ControllerAiConfig config = live.Scenario!.ControllerAi!;
        live.LoadScenario(AiTestFixture.ParkedAtOak, 7, MagneticDeclination.EvaluationDateUtc, scenario => scenario.ArtccConfig = zoa);
        live.InitializeFromArtcc();
        live.Scenario!.ControllerAi = config;
        AiPositionConfig[] positions = [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)];
        live.ControllerAi = new AiControllerService(
            [new GroundBrain(positions[0]), new LocalBrain(positions[1])],
            new HeadlessAiStaffing(positions, live.Scenario),
            new EngineAiCommandSink(live),
            config
        );
        return live;
    }

    private static SimulationEngine LoadBothBrains(ArtccConfigRoot zoa) =>
        AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak,
            zoa,
            7,
            [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)],
            "30",
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new GroundBrain(p)
        );

    /// <summary>Runs until Ground sends the departure to the tower, which it does only with every crossing behind it.</summary>
    private static void RunToTheTransfer(SimulationEngine engine, List<AiAnomalyEvent> anomalies)
    {
        SimScenarioState scenario = engine.Scenario!;
        bool Transferred() => scenario.ActionLog.OfType<RecordedCommand>().Any(a => a.Command == "CT OAK_TWR");
        for (int t = 0; (t < 1200) && !Transferred(); t++)
        {
            AiTestFixture.Tick(engine, 1);
            anomalies.AddRange(scenario.AiAnomalies.Drain());
        }

        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.True(Transferred(), $"never sent to the tower: {aircraft.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>
    /// The snapshot with two labels masked that are not the AI's doing: the process-wide virtual node ids, and the times a TDLS
    /// item was queued at and expires at, which a replay (at the load) and a bare engine (at its first tick) put one second apart.
    /// </summary>
    internal static string SnapshotOf(SimulationEngine engine)
    {
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        json = TdlsTimesRegex().Replace(json, "$1");
        string scalar = NodeIdNumberRegex().Replace(json, "$1-V");
        return NodeIdListRegex().Replace(scalar, m => m.Groups[1].Value + NegativeIdSuffixRegex().Replace(m.Groups[2].Value, "-V"));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(""[A-Za-z]*NodeId"":)-\d+")]
    private static partial System.Text.RegularExpressions.Regex NodeIdNumberRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"(""[A-Za-z]*NodeIds"":\[)([^\]]*)")]
    private static partial System.Text.RegularExpressions.Regex NodeIdListRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"(""(?:CreatedUtc|ExpiresUtc)"":"")[^""]+")]
    private static partial System.Text.RegularExpressions.Regex TdlsTimesRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"-\d+")]
    private static partial System.Text.RegularExpressions.Regex NegativeIdSuffixRegex();
}
