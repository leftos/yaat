using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Authoring;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A push that no path takes 25 ft clear of an aircraft parked at its stand may pass that aircraft as close as 10 ft: the plan
/// names it, the tow flies past it without stopping, and every other aircraft is still held for at the usual floor. Real
/// scenarios, with every aircraft that starts at a stand parked there at once.
/// </summary>
public class PushPastParkedAircraftTightTests(ITestOutputHelper output)
{
    private const string SfoScenario = "TestData/sfo-gc-scenario.json";
    private const string TightNeighbour = "FFT1581";
    private const int PushBudgetSeconds = 400;
    private const int MidTowSecond = 20;

    /// <summary>How far a plan's closest pass may lie from the measured figure, feet.</summary>
    private const double FigureToleranceFt = 0.5;

    private const double TightFloorFt = TugMovePlanner.TightPassBufferFt - GroundOutlineSweep.OutlineClearanceSlackFt;

    /// <summary>How the accepted push compares with the one planned were no other aircraft about.</summary>
    public enum PathTaken
    {
        Usual,
        LongerStraight,
        DeadEndStop,
    }

    [Theory]
    [InlineData("A15", "A20N", "M2", null, PathTaken.Usual, "FFT1581", 11.5)]
    [InlineData("E6", "B738", "T7B", 217.0, PathTaken.LongerStraight, "UAL432", 10.2)]
    [InlineData("E6", "B738", "T7B", 37.0, PathTaken.DeadEndStop, "UAL432", 13.1)]
    [InlineData("E8", "B39M", "T7B", null, PathTaken.Usual, "UAL2248", 16.9)]
    public void Plan_WithNoPathAtTheUsualMargin_PassesTheParkedAircraftTight(
        string stand,
        string type,
        string taxiway,
        double? facingTrueDeg,
        PathTaken taken,
        string neighbour,
        double closestFt
    )
    {
        if (Park("SFO", File.ReadAllText(SfoScenario)) is not { } airport)
        {
            return;
        }

        TugRequest request = RequestOff(airport, stand, type, taxiway, facingTrueDeg);
        TugPlan? plan = TugMovePlanner.Plan(airport.Layout, request, out string refusal);
        Assert.True(plan is not null, refusal);

        TugParkedNeighbour passed = request.ParkedNeighbours.Concat(request.DistantNeighbours).Single(n => n.Callsign == neighbour);
        double passedFt = TugNeighbourSweep.ClosestFt(plan.Moves, passed, request.Start.Position, request.Footprint);
        output.WriteLine(
            $"{stand} {taxiway} {facingTrueDeg}: {passedFt:F1} ft from {passed.Describe()}, tight past {string.Join(",", plan.TightPasses)}"
        );
        Assert.InRange(passedFt, closestFt - FigureToleranceFt, closestFt + FigureToleranceFt);
        Assert.Equal([neighbour], plan.TightPasses);

        TugPlan? usual = TugMovePlanner.Plan(airport.Layout, request with { ParkedNeighbours = [], DistantNeighbours = [] }, out _);
        Assert.NotNull(usual);
        List<TugMove> moves = [.. plan.Moves.Select(m => m.Move)];
        List<TugMove> usualMoves = [.. usual.Moves.Select(m => m.Move)];
        switch (taken)
        {
            case PathTaken.Usual:
                Assert.Equal(usualMoves, moves);
                break;
            case PathTaken.LongerStraight:
                Assert.Equal(usualMoves.Count + 1, moves.Count);
                Assert.Equal((PushbackLegKind.Push, TugMoveShape.Straight), (moves[1].Kind, moves[1].Shape));
                break;
            case PathTaken.DeadEndStop:
                Assert.Equal(usual.End.Position, plan.End.Position);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(taken), taken, "Unknown path");
        }
    }

    /// <summary>OAK 7's widest way past FFT2196 on 9 is 3.9 ft: refused, as at the usual margin.</summary>
    [Fact]
    public void Plan_WithNoPathEvenAtTheSmallerMargin_IsRefusedNamingTheAircraft()
    {
        if (Park("OAK", TrainingFixtures.Read(TrainingFixtures.IdA)) is not { } airport)
        {
            return;
        }

        TugPlan? plan = TugMovePlanner.Plan(airport.Layout, RequestOff(airport, "7", "A333", "S", null), out string refusal);
        output.WriteLine(refusal);
        Assert.Null(plan);
        Assert.Contains("would swing into FFT2196 at 9", refusal);
    }

    /// <summary>The pushes above and OAK 7's, planned with every path flown each time it comes up, are the same pushes.</summary>
    [Theory]
    [InlineData("SFO", "A15", "A20N", "M2", null)]
    [InlineData("SFO", "E6", "B738", "T7B", 217.0)]
    [InlineData("SFO", "E6", "B738", "T7B", 37.0)]
    [InlineData("SFO", "E8", "B39M", "T7B", null)]
    [InlineData("SFO", "E8", "B39M", "T7B", 217.0)]
    [InlineData("OAK", "7", "A333", "S", null)]
    public void KeepingThePathsFlown_ChangesNoPlan(string airport, string stand, string type, string taxiway, double? facingTrueDeg)
    {
        string scenario = airport == "SFO" ? File.ReadAllText(SfoScenario) : TrainingFixtures.Read(TrainingFixtures.IdA);
        if (Park(airport, scenario) is { } parked)
        {
            KeptPathsAssert.ChangeNothing(parked.Layout, RequestOff(parked, stand, type, taxiway, facingTrueDeg));
        }
    }

    [Theory]
    [InlineData("A15", "PUSH M2", "FFT1581")]
    [InlineData("E6", "PUSH T7B FACE SW", "UAL432")]
    public void Tow_AcceptedTight_CompletesWithoutStoppingForTheAircraftItPasses(string stand, string command, string neighbour)
    {
        if (Push(stand, command) is not { } pushed)
        {
            return;
        }

        AircraftState passed = Aircraft(pushed.Airport.Engine, neighbour);
        Assert.True(pushed.Pusher.Ground.TowTightPasses.Contains(neighbour), $"no tight pass for {neighbour}");
        bool stoppedFor = false;
        double closestFt = double.MaxValue;
        AircraftState? done = FlyTow(
            pushed,
            a =>
            {
                closestFt = Math.Min(closestFt, ClearanceFt(a, passed));
                stoppedFor |= a.Ground.AutoYieldTarget == neighbour;
            }
        );
        output.WriteLine($"{stand} {command}: {pushed.Pusher.Phases?.CurrentPhase?.Name}, closest {closestFt:F1} ft to {neighbour}");
        Assert.True(done is not null, $"never completed: waiting for {pushed.Pusher.Ground.AutoYieldTarget ?? "nobody"}");
        Assert.False(stoppedFor, $"the tow stopped for {neighbour}");
        Assert.InRange(closestFt, TightFloorFt, GroundOutlineSweep.WingtipBufferFt - 1.0);
    }

    /// <summary>The margin is one aircraft's: another that parks across the accepted path is held for at the usual floor.</summary>
    [Fact]
    public void Tow_AcceptedTight_HoldsForAnotherParkedAircraftAtTheUsualFloor()
    {
        if (Push("A15", "PUSH M2") is not { } pushed)
        {
            return;
        }

        LatLon end = pushed.Pusher.Phases!.Phases.OfType<PushbackPhase>().Last().PlannedEnd;
        AircraftState other = ParkAt(pushed.Airport, "LATE1", (end, pushed.Pusher.TrueHeading.Degrees + 90.0));
        AssertHeldAtTheUsualFloor(pushed, other);
    }

    /// <summary>The margin ends when the aircraft is no longer parked: holding after its own push, it is held for at the usual floor.</summary>
    [Theory]
    [InlineData("E6", "PUSH T7B FACE SW", "UAL432")]
    [InlineData("E6", "PUSH T7B FACE NE", "UAL432")]
    [InlineData("E8", "PUSH T7B", "UAL2248")]
    public void Tow_AcceptedTight_HoldsForTheAircraftOnceItIsNoLongerParked(string stand, string command, string tightNeighbour)
    {
        if (Push(stand, command) is not { } pushed)
        {
            return;
        }

        AircraftState neighbour = Aircraft(pushed.Airport.Engine, tightNeighbour);
        neighbour.Phases = new PhaseList();
        neighbour.Phases.Add(new HoldingAfterPushbackPhase());
        neighbour.Phases.Start(CommandDispatcher.BuildMinimalContext(neighbour, ActiveRunways.Empty, pushed.Airport.Layout));
        AssertHeldAtTheUsualFloor(pushed, neighbour);
    }

    [Fact]
    public void TightPasses_AreClearedWhenTheTowEnds()
    {
        if (Push("A15", "PUSH M2") is not { } pushed)
        {
            return;
        }

        Assert.Equal([TightNeighbour], pushed.Pusher.Ground.TowTightPasses);
        Assert.True(pushed.Pusher.Ground.TowTightPasses.Contains("fft1581"), "the set reads case");
        Assert.NotNull(FlyTow(pushed, _ => { }));
        Assert.Empty(pushed.Pusher.Ground.TowTightPasses);
    }

    [Fact]
    public void TightPasses_AreEmptyForAForcedTow()
    {
        if (Push("A15", "PUSHF M2") is not { } pushed)
        {
            return;
        }

        Assert.True(pushed.Pusher.Ground.ForcedTowIgnoresParked);
        Assert.Empty(pushed.Pusher.Ground.TowTightPasses);
    }

    /// <summary>A facing change mid-push installs another plan, and the tow carries that plan's tight passes, not the first one's.</summary>
    [Theory]
    [InlineData("PUSH T7B FACE SW", "PUSHF FACE NE", new[] { "UAL2248" }, new string[0])]
    [InlineData("PUSHF T7B FACE SW", "PUSH FACE NE", new string[0], new[] { "UAL2248" })]
    public void TightPasses_FollowTheFacingChangedMidPush(string command, string amendment, string[] first, string[] amended)
    {
        if (Push("E8", command) is not { } pushed)
        {
            return;
        }

        Assert.Equal(first, pushed.Pusher.Ground.TowTightPasses);
        pushed.Airport.Engine.TickOneSecond();
        CommandResult answer = pushed.Airport.Engine.SendCommand(pushed.Pusher.Callsign, amendment);
        output.WriteLine($"{amendment}: {answer.Success} \"{answer.Message}\"");
        Assert.True(answer.Success, answer.Message);
        Assert.Equal(amended, pushed.Pusher.Ground.TowTightPasses);
    }

    [Fact]
    public void Tow_RestoredFromASnapshotMidTow_FinishesAsTheLiveRunDoes()
    {
        if ((Push("A15", "PUSH M2") is not { } live) || (Push("A15", "PUSH M2") is not { } interrupted))
        {
            return;
        }

        int liveSeconds = SecondsToEnd(live.Airport.Engine, live.Pusher.Callsign);
        SimulationEngine engine = interrupted.Airport.Engine;
        for (int t = 0; t < MidTowSecond; t++)
        {
            engine.TickOneSecond();
        }

        IReadOnlyDictionary<string, string?> judged = Assert.IsType<IReadOnlyDictionary<string, string?>>(
            interrupted.Pusher.Ground.TowJudgedNeighbours,
            exactMatch: false
        );
        Assert.Contains(TightNeighbour, judged);
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        engine.RestoreFromSnapshot(Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)));
        AircraftState restored = Aircraft(engine, interrupted.Pusher.Callsign);
        Assert.NotSame(interrupted.Pusher, restored);
        Assert.Equal([TightNeighbour], restored.Ground.TowTightPasses);
        Assert.True(restored.Ground.TowTightPasses.Contains("fft1581"), "the restored set reads case");
        Assert.Equal(
            judged.OrderBy(n => n.Key, StringComparer.Ordinal),
            Assert
                .IsType<IReadOnlyDictionary<string, string?>>(restored.Ground.TowJudgedNeighbours, exactMatch: false)
                .OrderBy(n => n.Key, StringComparer.Ordinal)
        );

        // One aircraft judged off a stand and one at a stand: each comes back with its own stand, the callsign read ignoring case.
        var ops = new AircraftGroundOps();
        ops.SetTowJudgedNeighbours([new TugJudgedNeighbour("SKW1", StandName: null), new TugJudgedNeighbour("ual2", "D1")]);
        string opsJson = JsonSerializer.Serialize(ops.ToSnapshot(), RecordingJsonOptions.Default);
        AircraftGroundOpsDto opsDto = Assert.IsType<AircraftGroundOpsDto>(
            JsonSerializer.Deserialize<AircraftGroundOpsDto>(opsJson, RecordingJsonOptions.Default)
        );
        IReadOnlyDictionary<string, string?> stands = Assert.IsType<IReadOnlyDictionary<string, string?>>(
            AircraftGroundOps.FromSnapshot(opsDto, layout: null).TowJudgedNeighbours,
            exactMatch: false
        );
        Assert.Equal(2, stands.Count);
        Assert.Null(Assert.Contains("SKW1", stands));
        Assert.Equal("D1", Assert.Contains("UAL2", stands));

        Assert.Equal(liveSeconds, MidTowSecond + SecondsToEnd(engine, restored.Callsign));
        double apartFt = GeoMath.DistanceNm(live.Pusher.Position, restored.Position) * GeoMath.FeetPerNm;
        Assert.True(apartFt <= 0.1, $"the restored push ended {apartFt:F2} ft from where the live one did");
    }

    [Fact]
    public void Snapshot_WithoutTightPasses_RestoresNone()
    {
        string json = JsonSerializer.Serialize(new AircraftGroundOps().ToSnapshot(), RecordingJsonOptions.Default);
        Assert.DoesNotContain("TightPasses", json, StringComparison.OrdinalIgnoreCase);
        AircraftGroundOpsDto old = Assert.IsType<AircraftGroundOpsDto>(
            JsonSerializer.Deserialize<AircraftGroundOpsDto>(json, RecordingJsonOptions.Default)
        );
        Assert.Empty(AircraftGroundOps.FromSnapshot(old, layout: null).TowTightPasses);
        Assert.Null(AircraftGroundOps.FromSnapshot(old, layout: null).TowJudgedNeighbours);
    }

    [Fact]
    public void Answer_NamesTheAircraftPassedClose_ThePilotSaysNothingOfIt()
    {
        if (Push("A15", "PUSH M2") is not { } pushed)
        {
            return;
        }

        Assert.Contains("(passes close to FFT1581 at A14T)", pushed.Answer.Message);
        Assert.DoesNotContain("holds short", pushed.Answer.Message);
        HandlerReadback spoken = Assert.IsType<HandlerReadback>(pushed.Answer.PilotReadback);
        Assert.DoesNotContain("(", spoken.Speech.Terminal);
        Assert.DoesNotContain("close", spoken.Speech.Terminal, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("close", spoken.Speech.Tts, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ParkedAirport(SimulationEngine Engine, AirportGroundLayout Layout);

    private sealed record PushedTow(ParkedAirport Airport, AircraftState Pusher, CommandResult Answer);

    /// <summary>
    /// The airport with every aircraft the scenario starts at a stand parked there, the earlier spawn keeping a stand two share,
    /// and nothing else: no preset command or delayed spawn runs while a push is flown.
    /// </summary>
    private ParkedAirport? Park(string airport, string scenarioJson)
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout(airport) is not { } layout)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = $"push-past-parked-{airport}",
                ScenarioName = "Push past parked aircraft",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airport,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<JsonNode> spawns = JsonNode.Parse(scenarioJson)!["aircraft"]!.AsArray().OfType<JsonNode>();
        foreach (JsonNode spawn in spawns.OrderBy(a => a["spawnDelay"]?.GetValue<double>() ?? 0.0))
        {
            string? stand = spawn["startingConditions"]?["parking"]?.GetValue<string>();
            if ((stand is null) || (layout.FindParkingByName(stand) is null) || !taken.Add(stand))
            {
                continue;
            }

            string callsign = spawn["aircraftId"]!.GetValue<string>();
            string type = spawn["aircraftType"]!.GetValue<string>();
            Issue222PushbackParkedNeighborTests.SpawnParked(engine, layout, callsign, type, stand).Ground.ParkingSpot = stand;
        }

        return new ParkedAirport(engine, layout);
    }

    private static AircraftState OnStand(ParkedAirport airport, string stand) =>
        airport.Engine.World.GetSnapshot().Single(a => a.Ground.ParkingSpot == stand);

    private static AircraftState Aircraft(SimulationEngine engine, string callsign) => Assert.IsType<AircraftState>(engine.FindAircraft(callsign));

    /// <summary>The request a plain push onto <paramref name="taxiway"/> plans, bare or lined up on the facing.</summary>
    private static TugRequest RequestOff(ParkedAirport airport, string stand, string type, string taxiway, double? facingTrueDeg)
    {
        AircraftState pusher = OnStand(airport, stand);
        Assert.Contains(type, pusher.AircraftType);
        GroundNode exit = Assert.IsType<GroundNode>(airport.Layout.FindExitByTaxiway(pusher.Position, taxiway));
        TugGoal goal = facingTrueDeg is { } facingDeg ? TugGoal.TaxiwayLine(exit, taxiway, facingDeg) : TugGoal.StraightBackTo(exit, taxiway);
        var subject = NeighbourCandidate.From(pusher);
        List<NeighbourCandidate> others = [.. airport.Engine.World.GetSnapshot().Select(NeighbourCandidate.From)];
        return PushTargetPlanner.RequestFor(
            new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees),
            AircraftFootprint.FromType(pusher.AircraftType),
            MovementAreaClassification.For(airport.Layout),
            goal,
            startsAtStand: true
        ) with
        {
            StandName = stand,
            ParkedNeighbours = TugParkedNeighbours.Build(subject, others),
            DistantNeighbours = TugParkedNeighbours.BuildDistant(subject, others),
        };
    }

    /// <summary>KSFO with the push given and accepted; null when the layout is missing.</summary>
    private PushedTow? Push(string stand, string command)
    {
        if (Park("SFO", File.ReadAllText(SfoScenario)) is not { } airport)
        {
            return null;
        }

        AircraftState pusher = OnStand(airport, stand);
        CommandResult answer = airport.Engine.SendCommand(pusher.Callsign, command);
        output.WriteLine($"{stand} {command}: {answer.Success} \"{answer.Message}\"");
        Assert.True(answer.Success, answer.Message);
        return new PushedTow(airport, pusher, answer);
    }

    private static AircraftState? FlyTow(PushedTow pushed, Action<AircraftState> eachSubTick) =>
        SubTickDriver.TickSubTicksUntil(
            pushed.Airport.Engine,
            pushed.Pusher.Callsign,
            a => a.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            PushBudgetSeconds,
            eachSubTick
        );

    private static int SecondsToEnd(SimulationEngine engine, string callsign)
    {
        int seconds = 0;
        while ((seconds < PushBudgetSeconds) && (Aircraft(engine, callsign).Phases?.CurrentPhase is not HoldingAfterPushbackPhase))
        {
            engine.TickOneSecond();
            seconds++;
        }

        Assert.True(seconds < PushBudgetSeconds, $"{callsign} never finished its push");
        return seconds;
    }

    private static double ClearanceFt(AircraftState pusher, AircraftState other) =>
        GroundOutline.ClearanceBetween(pusher, pusher.Phases?.CurrentPhase is PushbackPhase { Move.Kind: PushbackLegKind.Pull }, other);

    /// <summary>The tow stops for <paramref name="other"/> and waits, no closer than the floor every push is held to.</summary>
    private void AssertHeldAtTheUsualFloor(PushedTow pushed, AircraftState other)
    {
        double floorFt = GroundOutlineSweep.TowStartFloorFt(
            Assert.NotNull(pushed.Pusher.Ground.TowRowAnchor),
            AircraftFootprint.FromType(pushed.Pusher.AircraftType),
            new PushbackPose(other.Position, other.TrueHeading.Degrees),
            AircraftFootprint.FromType(other.AircraftType)
        );
        double closestFt = double.MaxValue;
        AircraftState? done = FlyTow(pushed, a => closestFt = Math.Min(closestFt, ClearanceFt(a, other)));
        output.WriteLine($"closest {closestFt:F1} ft to {other.Callsign}, floor {floorFt:F1} ft, waits for {pushed.Pusher.Ground.AutoYieldTarget}");
        Assert.Null(done);
        Assert.Equal(other.Callsign, pushed.Pusher.Ground.AutoYieldTarget);
        Assert.True(floorFt > TightFloorFt + 1.0, $"test setup: the usual floor is {floorFt:F1} ft");
        Assert.True(closestFt >= floorFt - GroundOutlineSweep.OutlineClearanceSlackFt, $"came {closestFt:F1} ft from {other.Callsign}");
    }

    private static AircraftState ParkAt(ParkedAirport airport, string callsign, (LatLon Position, double NoseTrueDeg) pose)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = pose.Position,
            TrueHeading = new TrueHeading(pose.NoseTrueDeg),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, airport.Layout));
        aircraft.Ground.Layout = airport.Layout;
        airport.Engine.World.AddAircraft(aircraft);
        return aircraft;
    }
}
