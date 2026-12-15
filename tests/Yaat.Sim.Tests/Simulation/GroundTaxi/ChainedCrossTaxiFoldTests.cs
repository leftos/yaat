using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A <c>CROSS</c> of runways chained directly behind a <c>TAXI</c> (<c>TAXI B W 30; CROSS 28R</c>) is the inline form
/// (<c>TAXI B W 30 CROSS 28R</c>): the crossing is cleared as the taxi is, so the aircraft never stops at its bar. Driven on the
/// real KOAK layout with auto-cross off.
/// </summary>
public class ChainedCrossTaxiFoldTests(ITestOutputHelper output)
{
    private const string Callsign = "N346G";
    private const string AirportId = "OAK";
    private const string TrafficCallsign = "N77TA";
    private const int CrossingBudgetSeconds = 1800;
    private const int ReleaseBudgetSeconds = 300;
    private const double TrafficDistanceFt = 600.0;

    /// <summary>Above this the taxi is under way; the ramp turn off the stand or the spawn point runs at about 3 kt.</summary>
    private const double RollingKts = 2.0;

    /// <summary>Below this, once under way, the taxi has braked to a stop at the bar.</summary>
    private const double StoppedKts = 1.0;

    private enum Start
    {
        ShortOf28ROnB,
        ParkedAtNew7,
    }

    [Fact]
    public void FromBShortOf28R_ChainedCross_CrossesWithoutStopping()
    {
        if (Stage(Start.ShortOf28ROnB) is not { } stage)
        {
            return;
        }

        Send(stage, "TAXI B W 30; CROSS 28R");

        AssertCrosses28RWithoutStopping(stage);
    }

    [Fact]
    public void FromParking_ChainedCross_QueuesNothingAndCrossesWithoutStopping()
    {
        if (Stage(Start.ParkedAtNew7) is not { } stage)
        {
            return;
        }

        Send(stage, "TAXI D C B W 30; CROSS 28R");

        Assert.Empty(stage.Aircraft.Queue.Blocks);
        AssertCrosses28RWithoutStopping(stage);
    }

    /// <summary>The blocks left and the first TAXI's crossings after the fold of typed text.</summary>
    [Theory]
    [InlineData("TAXI B W 30; CROSS 28R", 1, "28R")]
    [InlineData("TAXI B W 30; CROSS 28R; CROSS 28L", 1, "28R 28L")]
    [InlineData("TAXI B W 30; CROSS 28R 28L", 1, "28R 28L")]
    [InlineData("TAXI B W 30 CROSS 28R; CROSS 28L", 1, "28R 28L")]
    [InlineData("TAXI D; CROSS 28L", 1, "28L")]
    [InlineData("AT SUNOL TAXI B W 30; CROSS 28R", 1, "28R")]
    [InlineData("PUSH; TAXI D C B W 30; CROSS 28R", 2, "28R")]
    [InlineData("TAXI B W 30; CROSS 28R; CTO 30", 2, "28R")]
    [InlineData("TAXI B W 30; CROSS 28R; HOLD; CROSS 28L", 3, "28R")]
    public void ChainedCrossDirectlyBehindATaxi_Folds(string text, int blocks, string crossings) => AssertFold(text, blocks, crossings);

    /// <summary>The chains that stay as typed: the block count and the first TAXI's crossings are unchanged.</summary>
    [Theory]
    [InlineData("TAXI B W 30; CROSS 28R EXP; CROSS 28L", 3, "")]
    [InlineData("TAXI B W 30; CROSS 28R HS W", 2, "")]
    [InlineData("TAXI B W 30; CROSS C", 2, "")]
    [InlineData("TAXI B W 30; CROSS 28R C", 2, "")]
    [InlineData("TAXI B W 30; AT SUNOL CROSS 28R", 2, "")]
    [InlineData("TAXI B W 30; CROSS 28R, SQ 1234", 2, "")]
    [InlineData("TAXI D J HS J; CROSS 28R", 2, "")]
    [InlineData("TAXI B W 30; HS B; CROSS 28R", 3, "")]
    [InlineData("TAXI D C B W 30; CROSS 30", 2, "")]
    [InlineData("TAXI D C B W 30; CROSS 12", 2, "")]
    [InlineData("TAXI D C B W 30; CROSS 28R 30", 2, "")]
    [InlineData("TAXI D C B W 30; CROSS 30; CROSS 28R", 3, "")]
    [InlineData("TAXI B C, CROSS 28R; CROSS 28L", 2, "")]
    [InlineData("CROSS 28R; TAXI B W 30", 2, "")]
    [InlineData("TAXIAUTO 30; CROSS 28R", 2, "")]
    [InlineData("RTAXI B; CROSS 28R", 2, "")]
    [InlineData("FOLLOWG N123AB; CROSS 28R", 2, "")]
    public void OtherChains_StayAsTyped(string text, int blocks, string crossings) => AssertFold(text, blocks, crossings);

    [Fact]
    public void ChainedCrossOfARunwayOffTheRoute_TaxisWithTheInlineWarning()
    {
        if ((Stage(Start.ShortOf28ROnB) is not { } chained) || (Stage(Start.ShortOf28ROnB) is not { } inline))
        {
            return;
        }

        CommandResult chainedResult = Send(chained, "TAXI B W 30; CROSS 19");
        CommandResult inlineResult = Send(inline, "TAXI B W 30 CROSS 19");

        Assert.Contains("CROSS 19 not applied — the route crosses no runway 19", chainedResult.Message);
        Assert.Equal(inlineResult.Message, chainedResult.Message);
        Assert.Empty(chained.Aircraft.Queue.Blocks);
        Assert.NotNull(chained.Aircraft.Ground.AssignedTaxiRoute);
    }

    /// <summary>The queued TAXI carries the crossing, and its block restored from a snapshot holds the same commands.</summary>
    [Fact]
    public void PushThenTaxiThenCross_FoldsIntoTheQueuedTaxi_AndRestoresEqual()
    {
        if (Stage(Start.ParkedAtNew7) is not { } stage)
        {
            return;
        }

        Send(stage, "PUSH; TAXI D C B W 30; CROSS 28R");

        CommandBlock live = Assert.Single(stage.Aircraft.Queue.Blocks);
        TaxiCommand liveTaxi = QueuedTaxi(live);
        Assert.Equal(["28R"], liveTaxi.CrossRunways);

        string json = JsonSerializer.Serialize(live.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = CommandBlock.FromSnapshot(JsonSerializer.Deserialize<CommandBlockDto>(json, RecordingJsonOptions.Default)!);
        Assert.True(CommandDispatcher.RehydrateRestoredBlock(restored, stage.Aircraft, TestDispatch.Context(new SerializableRandom(42))));

        TaxiCommand restoredTaxi = QueuedTaxi(restored);
        Assert.Equal(liveTaxi.Path, restoredTaxi.Path);
        Assert.Equal(liveTaxi.DestinationRunway, restoredTaxi.DestinationRunway);
        Assert.Equal(liveTaxi.CrossRunways, restoredTaxi.CrossRunways);
        Assert.Equal(json, JsonSerializer.Serialize(restored.ToSnapshot(), RecordingJsonOptions.Default));
    }

    /// <summary>A takeoff clearance behind the chained CROSS carries its crossing; behind the inline one it carries none.</summary>
    [Theory]
    [InlineData("TAXI D C B W 30; CROSS 28R; CTO 30", "28R")]
    [InlineData("TAXI D C B W 30 CROSS 28R; CTO 30", "")]
    public void TakeoffClearanceBehindTheTaxi_CarriesOnlyAChainedCrossing(string text, string carried)
    {
        if (Stage(Start.ParkedAtNew7) is not { } stage)
        {
            return;
        }

        Send(stage, text);

        CommandBlock takeoff = Assert.Single(stage.Aircraft.Queue.Blocks, b => b.ParsedCommands?[0] is ClearedForTakeoffCommand);
        Assert.Equal(carried, string.Join(" ", takeoff.CrossingsClearedInTransmission ?? []));
    }

    [Fact]
    public void ChainedCross_ReadsBackAndIsAcceptedAsTheInlineForm()
    {
        if ((Stage(Start.ShortOf28ROnB) is not { } chained) || (Stage(Start.ShortOf28ROnB) is not { } inline))
        {
            return;
        }

        (CommandResult chainedResult, PilotSpeechText chainedSpeech) = SendAndReadBack(chained, "TAXI B W 30; CROSS 28R");
        (CommandResult inlineResult, PilotSpeechText inlineSpeech) = SendAndReadBack(inline, "TAXI B W 30 CROSS 28R");

        Assert.Equal(inlineResult.Message, chainedResult.Message);
        Assert.Equal(inlineSpeech.Terminal, chainedSpeech.Terminal);
        Assert.Equal(inlineSpeech.Tts, chainedSpeech.Tts);
    }

    /// <summary>
    /// Giving way to traffic joining B from A, <c>TAXI B; CROSS 28L</c> waits on the route it fires with, which runs along B past A
    /// and 28L, as the inline form does. Judged as typed, <c>TAXI B</c> alone builds no route from here and the geometry releases it early.
    /// </summary>
    [Fact]
    public void BehindTrafficOnA_ChainedCross_IsReleasedAtTheSecondTheInlineFormIs()
    {
        if ((Stage(Start.ShortOf28ROnB) is not { } chained) || (Stage(Start.ShortOf28ROnB) is not { } inline))
        {
            return;
        }

        int chainedSecond = SecondReleasedBehindTrafficOnA(chained, "TAXI B; CROSS 28L");
        int inlineSecond = SecondReleasedBehindTrafficOnA(inline, "TAXI B CROSS 28L");

        Assert.True(inlineSecond > 1, "test setup: the traffic should hold the inline form");
        Assert.Equal(inlineSecond, chainedSecond);
    }

    /// <summary>A waiting chained CROSS is shown as the one taxi it fires as: in the pending list and in the line that announces it.</summary>
    [Fact]
    public void WaitThenTaxiThenCross_IsListedAndAnnouncedAsTheInlineForm()
    {
        if ((Stage(Start.ShortOf28ROnB) is not { } chained) || (Stage(Start.ShortOf28ROnB) is not { } inline))
        {
            return;
        }

        (string chainedPending, string chainedAnnounced) = PendingThenAnnounced(chained, "WAIT 30 TAXI B W 30; CROSS 28R");
        (string inlinePending, string inlineAnnounced) = PendingThenAnnounced(inline, "WAIT 30 TAXI B W 30 CROSS 28R");

        Assert.Contains("28R", inlinePending);
        Assert.Equal(inlinePending, chainedPending);
        Assert.Equal(inlineAnnounced, chainedAnnounced);
    }

    /// <summary>
    /// A queue saved before the fold holds the TAXI and its CROSS as two blocks of one source text. The folded parse matches neither,
    /// so each restores from the typed one with the command it was saved with.
    /// </summary>
    [Fact]
    public void QueueSavedWithTheCrossAsItsOwnBlock_RestoresBothBlocksAsSaved()
    {
        if (Stage(Start.ParkedAtNew7) is not { } stage)
        {
            return;
        }

        const string Transmission = "PUSH; TAXI D C B W 30; CROSS 28R";
        Send(stage, Transmission);
        CommandBlockDto folded = Assert.Single(stage.Aircraft.Queue.Blocks).ToSnapshot();
        List<ParsedBlock> typed = Parse(Transmission).Blocks;

        CommandBlock taxiBlock = RestoredAs(stage, folded, typed[1]);
        CommandBlock crossBlock = RestoredAs(stage, folded, typed[2]);

        Assert.Null(QueuedTaxi(taxiBlock).CrossRunways);
        CrossRunwayCommand cross = Assert.IsType<CrossRunwayCommand>(Assert.Single(crossBlock.ParsedCommands ?? []));
        Assert.Equal(["28R"], cross.RunwayIds);
        Assert.NotNull(taxiBlock.ApplyAction);
        Assert.NotNull(crossBlock.ApplyAction);
    }

    private sealed record StagedAircraft(SimulationEngine Engine, AircraftState Aircraft);

    private static TaxiCommand QueuedTaxi(CommandBlock block) => Assert.IsType<TaxiCommand>(Assert.Single(block.ParsedCommands ?? []));

    private static CompoundCommand Parse(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        return parsed.Value!;
    }

    private static void AssertFold(string text, int blocks, string crossings)
    {
        TestVnasData.EnsureInitialized();

        CompoundCommand folded = CommandDispatcher.FoldCrossingsIntoTaxi(Parse(text));

        Assert.Equal(blocks, folded.Blocks.Count);
        TaxiCommand? taxi = folded.Blocks.SelectMany(b => b.Commands).OfType<TaxiCommand>().FirstOrDefault();
        Assert.Equal(crossings, string.Join(" ", taxi?.CrossRunways ?? []));
    }

    /// <summary>
    /// The block <paramref name="saved"/> as an older build saved it for the typed <paramref name="block"/> of the same transmission,
    /// restored.
    /// </summary>
    private static CommandBlock RestoredAs(StagedAircraft stage, CommandBlockDto saved, ParsedBlock block)
    {
        JsonObject json = JsonSerializer.SerializeToNode(saved, RecordingJsonOptions.Default)!.AsObject();
        json["Description"] = CommandDescriber.DescribeCommand(Assert.Single(block.Commands));
        var restored = CommandBlock.FromSnapshot(json.Deserialize<CommandBlockDto>(RecordingJsonOptions.Default)!);
        bool rehydrated = CommandDispatcher.RehydrateRestoredBlock(restored, stage.Aircraft, TestDispatch.Context(new SerializableRandom(42)));
        Assert.True(rehydrated, $"'{restored.Description}' did not restore from '{restored.SourceCommandText}'");
        return restored;
    }

    /// <summary>The second a <c>BEHIND</c> of traffic taxiing along A, then B across 28L, lets <paramref name="taxi"/> go.</summary>
    private int SecondReleasedBehindTrafficOnA(StagedAircraft stage, string taxi)
    {
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(stage.Aircraft.Ground.Layout);
        (GroundNode start, GroundNode junction) = TrafficStartOnA(layout);
        var heading = new TrueHeading(GeoMath.BearingTo(start.Position, junction.Position));
        AircraftState traffic = Spawn(start, heading, layout, new HoldingInPositionPhase());
        traffic.Callsign = TrafficCallsign;
        stage.Engine.World.AddAircraft(traffic);
        CommandResult moving = stage.Engine.SendCommand(TrafficCallsign, "TAXI A B W 30 CROSS 28L");
        Assert.True(moving.Success, moving.Message);
        Send(stage, $"BEHIND {TrafficCallsign} {taxi}");
        Assert.Single(stage.Aircraft.DeferredDispatches);

        for (int second = 1; second <= ReleaseBudgetSeconds; second++)
        {
            stage.Engine.TickOneSecond();
            if (stage.Aircraft.DeferredDispatches.Count == 0)
            {
                output.WriteLine($"[{taxi}] released at t={second}s, {TrafficCallsign} in {traffic.Phases?.CurrentPhase?.Name}");
                return second;
            }
        }

        Assert.Fail($"[{taxi}] still held after {ReleaseBudgetSeconds} s, {TrafficCallsign} in {traffic.Phases?.CurrentPhase?.Name}");
        return -1;
    }

    /// <summary>A node on A about 600 ft short of where A meets B between the two runways, and that junction.</summary>
    private static (GroundNode Start, GroundNode Junction) TrafficStartOnA(AirportGroundLayout layout)
    {
        GroundNode junction = layout.Nodes.Values.First(n => IsOn(n, "A") && IsOn(n, "B"));
        GroundNode start = layout
            .Nodes.Values.Where(n => IsOn(n, "A") && (n.Position.Lon > junction.Position.Lon))
            .MinBy(n => Math.Abs((GeoMath.DistanceNm(n.Position, junction.Position) * GeoMath.FeetPerNm) - TrafficDistanceFt))!;
        return (start, junction);
    }

    private static bool IsOn(GroundNode node, string taxiway) =>
        node.Edges.Exists(e => string.Equals(e.TaxiwayName, taxiway, StringComparison.OrdinalIgnoreCase));

    /// <summary>The pending list's line for a WAIT-led <paramref name="text"/>, and the line that announces it once the WAIT runs out.</summary>
    private (string Pending, string Announced) PendingThenAnnounced(StagedAircraft stage, string text)
    {
        List<string> announced = [];
        stage.Engine.TerminalEntryEmitted += entry =>
        {
            if (entry.Message.StartsWith("[Deferred]", StringComparison.Ordinal))
            {
                announced.Add(entry.Message);
            }
        };
        Send(stage, text);
        string pending = Assert.Single(ConditionalList.ToLines(stage.Aircraft, stage.Engine.Scenario!.ElapsedSeconds));
        for (int second = 1; (second <= ReleaseBudgetSeconds) && (announced.Count == 0); second++)
        {
            stage.Engine.TickOneSecond();
        }

        output.WriteLine($"pending: {pending}");
        output.WriteLine($"announced: {string.Join(" / ", announced)}");
        return (pending, Assert.Single(announced));
    }

    private CommandResult Send(StagedAircraft stage, string text)
    {
        CommandResult result = stage.Engine.SendCommand(Callsign, text);
        output.WriteLine($"[{text}] success={result.Success} message={result.Message}");
        Assert.True(result.Success, result.Message);
        return result;
    }

    private (CommandResult Result, PilotSpeechText Speech) SendAndReadBack(StagedAircraft stage, string text)
    {
        CommandResult result = Send(stage, text);
        PilotSpeechText? speech = PilotResponder.BuildReadbackAsApplied(
            Parse(text),
            result,
            stage.Aircraft,
            PilotSpeechContext.Canonical,
            ActiveRunways.Empty
        );
        Assert.NotNull(speech);
        output.WriteLine($"terminal: {speech.Terminal}");
        output.WriteLine($"spoken: {speech.Tts}");
        return (result, speech);
    }

    /// <summary>
    /// Ticks the taxi until it is crossing 28R, failing if, once rolling, it holds short or comes to a stop on the way there.
    /// </summary>
    private void AssertCrosses28RWithoutStopping(StagedAircraft stage)
    {
        bool rolling = false;
        for (int second = 1; second <= CrossingBudgetSeconds; second++)
        {
            stage.Engine.TickOneSecond();
            Phase? phase = stage.Aircraft.Phases?.CurrentPhase;
            double speed = stage.Aircraft.IndicatedAirspeed;
            rolling |= speed > RollingKts;
            Assert.False(phase is HoldingShortPhase, $"t={second}s: holding, {phase?.Name}");
            Assert.False(rolling && (speed < StoppedKts), $"t={second}s: stopped short of 28R at {speed:F1} kt in {phase?.Name}");
            if (phase is CrossingRunwayPhase)
            {
                output.WriteLine($"t={second}s: {phase.Name} at {speed:F1} kt");
                Assert.True(
                    stage.Aircraft.Ground.AssignedTaxiRoute?.HoldShortPoints.Exists(hs => hs.IsCleared && (hs.TargetName?.Contains("28R") == true)),
                    "the crossing is not 28R's"
                );
                return;
            }
        }

        Assert.Fail($"never crossed 28R in {CrossingBudgetSeconds} s: {stage.Aircraft.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>The aircraft at <paramref name="start"/> in an engine of its own; null when navdata or the layout is unavailable.</summary>
    private StagedAircraft? Stage(Start start)
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout(AirportId) is not { } layout))
        {
            output.WriteLine("SKIP: navdata or KOAK layout unavailable");
            return null;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-oak-chained-cross",
                ScenarioName = "OAK chained crossing behind a taxi",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = AirportId,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
                TurnModel = TurnModel.Ramp,
            },
        };
        AircraftState aircraft = (start == Start.ParkedAtNew7) ? SpawnParked(layout) : SpawnOnB(layout);
        engine.World.AddAircraft(aircraft);
        return new StagedAircraft(engine, aircraft);
    }

    private static AircraftState SpawnParked(AirportGroundLayout layout)
    {
        GroundNode parking = Assert.IsType<GroundNode>(layout.FindParkingByName("NEW7"));
        return Spawn(parking, parking.TrueHeading ?? new TrueHeading(280), layout, new AtParkingPhase());
    }

    /// <summary>Standing on B two nodes short of the 28R bar, square across the taxiway.</summary>
    private static AircraftState SpawnOnB(AirportGroundLayout layout)
    {
        GroundNode bar28L = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28L", "B")[0];
        GroundNode nearBar28R = TestLayoutNodes
            .RunwayHoldShortsOnTaxiway(layout, "28R", "B")
            .OrderByDescending(node => GeoMath.DistanceNm(node.Position, bar28L.Position))
            .First();
        GroundNode start = FartherBNeighbour(FartherBNeighbour(nearBar28R, bar28L), bar28L);
        var heading = new TrueHeading(GeoMath.BearingTo(start.Position, nearBar28R.Position) + 90.0);
        return Spawn(start, heading, layout, new HoldingInPositionPhase());
    }

    private static GroundNode FartherBNeighbour(GroundNode node, GroundNode away) =>
        node
            .Edges.Where(edge => string.Equals(edge.TaxiwayName, "B", StringComparison.OrdinalIgnoreCase))
            .Select(edge => edge.OtherNode(node))
            .OrderByDescending(other => GeoMath.DistanceNm(other.Position, away.Position))
            .First();

    private static AircraftState Spawn(GroundNode node, TrueHeading heading, AirportGroundLayout layout, Phase phase)
    {
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C560",
            Position = node.Position,
            TrueHeading = heading,
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = AirportId,
                Destination = AirportId,
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(1500),
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        aircraft.Ground.Layout = layout;
        return aircraft;
    }
}
