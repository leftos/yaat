using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// Pins the party-line collision (YAAT-4258): with <see cref="SimScenarioState.RadioCollisions"/> on, two pilot calls
/// waiting when the frequency goes quiet may key together on a seeded draw; both go out garbled, arm nothing, and come
/// back as re-calls of the same words after each pilot's own seeded wait. With the switch off nothing changes.
/// </summary>
public sealed class PartyLineCollisionTests
{
    private const string FirstCaller = "N100AA";
    private const string SecondCaller = "N200BB";
    private const string FrequencyKey = "OAK_TWR";
    private const int ButtInSeed = 42;
    private const string ScenarioPath = "TestData/issue153-s2-oak-5-2-scenario.json";

    /// <summary>Fourteen words at 0.25 s each: 3.5 s of airtime.</summary>
    private const string ShortCall = "tower, november one zero zero alpha alpha ten mile final runway two eight right.";

    /// <summary>Twenty words at 0.25 s each: 5 s of airtime, the longer of the pair.</summary>
    private const string LongCall =
        "tower november two zero zero bravo bravo with you at three thousand five hundred descending for visual two eight right";

    /// <summary>Three words: a one-second read-back nobody awaits, which never collides.</summary>
    private const string ShortReadback = "cleared to land";

    private static readonly RadioCollisionSettings On = new(true, FrequencyKey);

    [Theory]
    [InlineData(1, 0.0)]
    [InlineData(2, 0.05)]
    [InlineData(3, 0.142625)]
    [InlineData(4, 0.25)]
    [InlineData(10, 0.25)]
    public void CollisionProbability_IsFivePercentPerPair_CappedAtAQuarter(int waitingCalls, double expected) =>
        Assert.Equal(expected, SpokenFormDraws.CollisionProbability(waitingCalls), 9);

    [Fact]
    public void TwoWaitingCalls_Collide_BothGarbled_NoGateArmed_BusyForTheLongerAirtime()
    {
        int seed = FindCollisionSeed(FrequencyKey);
        FrequencyState frequency = TwoWaitingCalls();

        IReadOnlyList<PilotTransmission> garbled = frequency.DequeueReady(0, seed, On);

        Assert.Equal([FirstCaller, SecondCaller], garbled.Select(t => t.Callsign));
        Assert.All(garbled, t => Assert.True(t.IsGarbled));
        Assert.Null(frequency.AwaitingControllerResponseTo);
        // A line nobody awaits, queued behind the two re-calls: it keys once the longer garbled airtime (5 s) is over.
        frequency.Enqueue(Line("N300CC", PilotTransmissionKind.Readback, ShortReadback));
        Assert.Empty(frequency.DequeueReady(4.9, seed, On));
        Assert.Equal("N300CC", Assert.Single(frequency.DequeueReady(5.0, seed, On)).Callsign);
    }

    [Fact]
    public void Collision_InTheDrain_RecordsNoLastPilotTransmission()
    {
        int seed = FindCollisionSeed(SimulationWorld.DefaultFrequencyKey);
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState first = NewAircraft(FirstCaller);
        AircraftState second = NewAircraft(SecondCaller);
        world.AddAircraft(first);
        world.AddAircraft(second);
        first.PendingPilotTransmissions.Add(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall));
        second.PendingPilotTransmissions.Add(Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall));

        List<PilotTransmission> drained = world.DrainReadyPilotTransmissions(0, seed, studentPosition: null, radioCollisions: true);

        Assert.Equal(2, drained.Count);
        Assert.All(drained, t => Assert.True(t.IsGarbled));
        Assert.Null(first.LastPilotTransmission);
        Assert.Null(second.LastPilotTransmission);
        Assert.Null(world.DefaultFrequency.AwaitingControllerResponseTo);
    }

    [Fact]
    public void SameSeed_SameResult()
    {
        int seed = FindCollisionSeed(FrequencyKey);
        Assert.Equal(Probe(seed), Probe(seed));
    }

    [Fact]
    public void CollisionsOff_NeverCollide()
    {
        for (int seed = 0; seed <= 999; seed++)
        {
            FrequencyState frequency = TwoWaitingCalls();
            PilotTransmission line = Assert.Single(frequency.DequeueReady(0, seed, RadioCollisionSettings.Off));
            Assert.False(line.IsGarbled);
            Assert.Equal(FirstCaller, line.Callsign);
        }
    }

    [Theory]
    [InlineData(FirstCaller, SecondCaller, ShortCall)]
    [InlineData(SecondCaller, FirstCaller, LongCall)]
    public void Recall_KeysTheSameWords_AtItsOwnDrawnSecond(string caller, string other, string words)
    {
        int seed = FindCollisionSeed(FrequencyKey);
        FrequencyState frequency = CollidedAtZero(seed);
        frequency.RemoveRecallsWhere(t => t.Callsign == other);
        double recallAt = 5.0 + SpokenFormDraws.DrawRecallDelaySeconds(caller, 0, seed);
        Assert.InRange(recallAt, 8.0, 13.0);

        Assert.Empty(frequency.DequeueReady(recallAt - 0.05, seed, On));
        PilotTransmission recall = Assert.Single(frequency.DequeueReady(recallAt, seed, On));

        Assert.Equal(caller, recall.Callsign);
        Assert.Equal(words, recall.Text);
        Assert.False(recall.IsGarbled);
    }

    [Fact]
    public void RecallDueOnABusyFrequency_WaitsForQuiet()
    {
        int seed = FindCollisionSeed(FrequencyKey);
        FrequencyState frequency = CollidedAtZero(seed);
        frequency.RemoveRecallsWhere(t => t.Callsign == SecondCaller);
        double recallAt = 5.0 + SpokenFormDraws.DrawRecallDelaySeconds(FirstCaller, 0, seed);
        // Half a second before the re-call is due, another pilot's five-second line takes the frequency.
        frequency.Enqueue(Line("N300CC", PilotTransmissionKind.Readback, LongCall));
        Assert.Equal("N300CC", Assert.Single(frequency.DequeueReady(recallAt - 0.5, seed, On)).Callsign);

        Assert.Empty(frequency.DequeueReady(recallAt, seed, On));
        Assert.Empty(frequency.DequeueReady(recallAt + 4.4, seed, On));
        Assert.Equal(FirstCaller, Assert.Single(frequency.DequeueReady(recallAt + 4.5, seed, On)).Callsign);
    }

    [Fact]
    public void AwaitedReadback_SayAgainRepeat_AndSayReadback_NeverCollide()
    {
        for (int seed = 0; seed <= 999; seed++)
        {
            FrequencyState awaited = new();
            PilotTransmission readback = Line(FirstCaller, PilotTransmissionKind.Readback, ShortCall);
            awaited.ExpectReadback([readback], 0);
            awaited.Enqueue(readback);
            awaited.Enqueue(Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall));
            AssertCleanSingle(awaited.DequeueReady(0, seed, On), FirstCaller);

            AssertNeverCollidesEitherOrder(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall) with { IsRepeat = true }, seed);
            AssertNeverCollidesEitherOrder(Line(FirstCaller, PilotTransmissionKind.SayReadback, ShortCall), seed);
        }
    }

    [Fact]
    public void TwoCheckIns_WinningTheButtInDrawTogether_Collide()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Line("N569SX", PilotTransmissionKind.Proactive, ShortCall) with { IsInitialContact = true });
        Assert.NotNull(frequency.TryDequeueReady(0, ButtInSeed));
        double since = FrequencyState.EstimateAirtimeSeconds(ShortCall);
        string[] winners = ButtInWinners((int)Math.Floor(since));
        foreach (string winner in winners)
        {
            frequency.Enqueue(Line(winner, PilotTransmissionKind.Proactive, ShortCall) with { IsInitialContact = true });
        }

        Assert.Empty(frequency.DequeueReady(since + 2.9, ButtInSeed, On));
        IReadOnlyList<PilotTransmission> garbled = frequency.DequeueReady(since + 3.0, ButtInSeed, On);

        Assert.Equal(winners, garbled.Select(t => t.Callsign));
        Assert.All(garbled, t => Assert.True(t.IsGarbled));
        // Neither butt-in took the gate: it still waits on the first check-in.
        Assert.Equal("N569SX", frequency.AwaitingControllerResponseTo);
    }

    [Fact]
    public void Snapshot_CarriesTheSwitchAndTheRecallSecond_AndRestoresThem()
    {
        int seed = FindCollisionSeed(FrequencyKey);
        SimulationEngine engine = LoadedEngine();
        engine.Scenario!.RadioCollisions = true;
        FrequencyState frequency = engine.World.Frequency(FrequencyKey);
        frequency.Enqueue(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall));
        frequency.Enqueue(Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall));
        Assert.Equal(2, frequency.DequeueReady(0, seed, On).Count);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine fresh = LoadedEngine();
        fresh.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        string restored = JsonSerializer.Serialize(fresh.CaptureSnapshot(), RecordingJsonOptions.Default);

        JsonNode root = JsonNode.Parse(json)!;
        Assert.True(root[nameof(StateSnapshotDto.Scenario)]![nameof(ScenarioSnapshotDto.RadioCollisions)]!.GetValue<bool>());
        Assert.Contains(
            nameof(PilotTransmissionDto.EarliestKeySeconds),
            root[nameof(StateSnapshotDto.Frequencies)]!.ToJsonString(),
            StringComparison.Ordinal
        );
        Assert.Contains(
            nameof(FrequencyStateDto.GarbleHoldUntilSeconds),
            root[nameof(StateSnapshotDto.Frequencies)]!.ToJsonString(),
            StringComparison.Ordinal
        );
        Assert.True(fresh.Scenario!.RadioCollisions);
        Assert.Equal([FirstCaller, SecondCaller], fresh.World.Frequency(FrequencyKey).RecallCallsigns);
        Assert.Equal(
            root[nameof(StateSnapshotDto.Frequencies)]!.ToJsonString(),
            JsonNode.Parse(restored)![nameof(StateSnapshotDto.Frequencies)]!.ToJsonString()
        );
    }

    [Fact]
    public void Snapshot_WithoutCollisions_WritesNeitherField()
    {
        SimulationEngine engine = LoadedEngine();
        engine.World.Frequency(FrequencyKey).Enqueue(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall));

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);

        Assert.DoesNotContain(nameof(ScenarioSnapshotDto.RadioCollisions), json, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(PilotTransmissionDto.EarliestKeySeconds), json, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(FrequencyStateDto.GarbleHoldUntilSeconds), json, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapshot_WithoutTheSwitch_RestoresCollisionsOff()
    {
        SimulationEngine engine = LoadedEngine();
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine fresh = LoadedEngine();
        fresh.Scenario!.RadioCollisions = true;

        fresh.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);

        Assert.False(fresh.Scenario!.RadioCollisions);
    }

    private static void AssertNeverCollidesEitherOrder(PilotTransmission ineligible, int seed)
    {
        PilotTransmission call = Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall);
        FrequencyState ineligibleFirst = new();
        ineligibleFirst.Enqueue(ineligible);
        ineligibleFirst.Enqueue(call);
        AssertCleanSingle(ineligibleFirst.DequeueReady(0, seed, On), FirstCaller);

        FrequencyState callFirst = new();
        callFirst.Enqueue(call);
        callFirst.Enqueue(ineligible);
        AssertCleanSingle(callFirst.DequeueReady(0, seed, On), SecondCaller);
    }

    private static void AssertCleanSingle(IReadOnlyList<PilotTransmission> lines, string callsign)
    {
        PilotTransmission line = Assert.Single(lines);
        Assert.Equal(callsign, line.Callsign);
        Assert.False(line.IsGarbled);
    }

    /// <summary>Every tenth of a second over the first fifteen, the callsigns the frequency hands back and whether garbled.</summary>
    private static List<string> Probe(int seed)
    {
        FrequencyState frequency = TwoWaitingCalls();
        var results = new List<string>();
        for (int tenth = 0; tenth <= 150; tenth++)
        {
            results.AddRange(frequency.DequeueReady(tenth / 10.0, seed, On).Select(t => $"{tenth}:{t.Callsign}:{t.IsGarbled}"));
        }

        return results;
    }

    /// <summary>The first seed from 0 to 999 under which the two waiting calls collide at t=0 on <paramref name="frequencyKey"/>.</summary>
    private static int FindCollisionSeed(string frequencyKey)
    {
        var collisions = new RadioCollisionSettings(true, frequencyKey);
        for (int seed = 0; seed <= 999; seed++)
        {
            if (TwoWaitingCalls().DequeueReady(0, seed, collisions).Count == 2)
            {
                return seed;
            }
        }

        throw new InvalidOperationException("No seed from 0 to 999 makes the two waiting calls collide.");
    }

    private static FrequencyState CollidedAtZero(int seed)
    {
        FrequencyState frequency = TwoWaitingCalls();
        Assert.Equal(2, frequency.DequeueReady(0, seed, On).Count);
        return frequency;
    }

    private static FrequencyState TwoWaitingCalls()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall));
        frequency.Enqueue(Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall));
        return frequency;
    }

    /// <summary>The first two callsigns whose check-in butt-in draw wins at <paramref name="firstCallEndSecond"/>.</summary>
    private static string[] ButtInWinners(int firstCallEndSecond)
    {
        string[] winners =
        [
            .. Enumerable.Range(1, 400).Select(i => $"N{i}").Where(c => SpokenFormDraws.DrawCheckInButtIn(c, firstCallEndSecond, ButtInSeed)).Take(2),
        ];
        Assert.Equal(2, winners.Length);
        return winners;
    }

    private static SimulationEngine LoadedEngine()
    {
        Assert.True(File.Exists(ScenarioPath), $"{ScenarioPath} is missing");
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(File.ReadAllText(ScenarioPath), rngSeed: 1, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        return engine;
    }

    private static AircraftState NewAircraft(string callsign) => new() { Callsign = callsign, AircraftType = "C172" };

    private static PilotTransmission Line(string callsign, PilotTransmissionKind kind, string text) =>
        new(callsign, text, text, PilotResponder.SourceResponse, kind, FrequencyState.EstimateAirtimeSeconds(text));

    private const string ThirdCaller = "N300CC";

    [Fact]
    public void Garble_HoldsTheOtherPilotsCalls_UntilTheFirstRecallIsDue()
    {
        int seed = FindSeed(s => ThreeWaitingCalls().DequeueReady(0, s, On).Count == 2);
        FrequencyState frequency = ThreeWaitingCalls();
        Assert.Equal(2, frequency.DequeueReady(0, seed, On).Count);
        double firstRecall = 5.0 + Math.Min(Delay(FirstCaller, seed), Delay(SecondCaller, seed));

        // Both blocked pilots listen before calling again (AIM 4-2-2.a); the third pilot, who heard the squeal, waits too.
        List<string> aired = AiredBetween(frequency, seed, 5.0, firstRecall - 0.05);

        Assert.Empty(aired);
    }

    [Fact]
    public void Garble_ControllerTransmission_ReleasesTheHold()
    {
        int seed = FindSeed(s => ThreeWaitingCalls().DequeueReady(0, s, On).Count == 2);
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        FrequencyState frequency = ThreeWaitingCallsOn(world.Frequency(FrequencyKey));
        Assert.Equal(2, frequency.DequeueReady(0, seed, On).Count);

        world.RecordControllerTransmission(FrequencyKey, 5.0, 2.0);

        Assert.Equal(ThirdCaller, Assert.Single(frequency.DequeueReady(5.0, seed, On)).Callsign);
    }

    [Fact]
    public void ControllerCommand_ToABlockedCheckIn_RemovesItsRecall()
    {
        (SimulationEngine engine, int seed) = BlockedPairThroughTheEngine();

        Assert.True(engine.SendCommand(FirstCaller, "FH 270").Success);

        List<PilotTransmission> aired = DrainEngine(engine, seed, 10.1, 30);
        Assert.DoesNotContain(aired, t => (t.Callsign == FirstCaller) && (t.Text == ShortCall));
        Assert.Contains(aired, t => (t.Callsign == SecondCaller) && (t.Text == LongCall));
    }

    [Fact]
    public void ControllerCommand_ToABlockedRequest_KeepsItsRecall_WhichAirsAfterTheReadback()
    {
        (SimulationEngine engine, int seed) = BlockedPairThroughTheEngine();

        Assert.True(engine.SendCommand(SecondCaller, "FH 270").Success);

        // The other pilot's re-called check-in may take the frequency and its answer gate first, so the window runs a minute.
        List<PilotTransmission> fromSecond = [.. DrainEngine(engine, seed, 10.1, 70).Where(t => t.Callsign == SecondCaller)];
        int readback = fromSecond.FindIndex(t => t.Kind == PilotTransmissionKind.Readback);
        int recall = fromSecond.FindIndex(t => t.Text == LongCall);
        Assert.True(readback >= 0, "the pilot read back the heading");
        Assert.True(recall > readback, $"the blocked request re-called after its read-back (read-back {readback}, re-call {recall})");
    }

    [Fact]
    public void SayAgainOnly_RemovesNoRecall()
    {
        (SimulationEngine engine, int seed) = BlockedPairThroughTheEngine();

        Assert.True(engine.SendCommand(FirstCaller, "AGAIN").Success);

        Assert.Contains(DrainEngine(engine, seed, 10.1, 30), t => (t.Callsign == FirstCaller) && (t.Text == ShortCall) && !t.IsGarbled);
    }

    [Fact]
    public void PilotsLaterLine_WaitsBehindItsOwnRecall()
    {
        int seed = FindSeed(s => (TwoWaitingCalls().DequeueReady(0, s, On).Count == 2) && (Delay(SecondCaller, s) < Delay(FirstCaller, s)));
        FrequencyState frequency = CollidedAtZero(seed);
        frequency.RemoveRecallsWhere(t => t.Callsign == SecondCaller);
        frequency.Enqueue(Line(FirstCaller, PilotTransmissionKind.Report, "tower, november one zero zero alpha alpha, five mile final."));

        PilotTransmission first = Assert.Single(AiredLines(frequency, seed, 5.0, 14.0).Take(1));

        Assert.Equal(ShortCall, first.Text);
    }

    [Fact]
    public void GarbledRequests_OnAnAiGroundFrequency_GetNoAnswerBeforeTheRecallsAir()
    {
        if (BlockTheTaxiRequestAtOak() is not { } blocked)
        {
            return;
        }

        (SimulationEngine engine, AiPositionConfig ground, AircraftState asking, int seed, double now) = blocked;
        var probe = new RuleProbe(engine, ground);
        var rule = new AnswerTaxiOutRule();

        rule.Evaluate(probe.Scope([asking], now));
        rule.Evaluate(probe.Scope([asking], now + AiPacing.ThinkMaxSeconds));
        Assert.Empty(probe.Sink.Issued);

        double recallAired = now;
        for (double t = now + 0.5; t <= now + 20; t += 0.5)
        {
            if (
                engine
                    .World.DrainReadyPilotTransmissions(t, seed, studentPosition: null, radioCollisions: true)
                    .Exists(l => l.Callsign == asking.Callsign)
            )
            {
                recallAired = t;
                break;
            }
        }

        Assert.True(recallAired > now, "the request re-called");
        rule.Evaluate(probe.Scope([asking], recallAired + 1));
        rule.Evaluate(probe.Scope([asking], recallAired + 1 + AiPacing.ThinkMaxSeconds));
        Assert.NotEmpty(probe.Sink.Issued);
    }

    [Fact]
    public void RetunedBeforeItsRecall_TheRecallNeverAirs()
    {
        (SimulationWorld world, AircraftState first, _, int seed) = BlockedPairInTheWorld();
        // Only the retuned pilot's re-call is left, so no answer gate the other's re-call arms can hold it past the window.
        world.DefaultFrequency.RemoveRecallsWhere(t => t.Callsign == SecondCaller);

        first.TunedPosition = TrackOwner.CreateNonNas("OAK_GND");

        Assert.DoesNotContain(DrainWorld(world, seed, 5.0, 20.0), t => t.Callsign == FirstCaller);
    }

    [Fact]
    public void DeletedBeforeItsRecall_TheRecallNeverAirs()
    {
        (SimulationWorld world, _, _, int seed) = BlockedPairInTheWorld();

        world.RemoveAircraft(SecondCaller);

        Assert.DoesNotContain(DrainWorld(world, seed, 5.0, 20.0), t => t.Callsign == SecondCaller);
    }

    [Fact]
    public void TwoButtInWinners_WithCollisionsOff_DoNotGarble()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Line("N569SX", PilotTransmissionKind.Proactive, ShortCall) with { IsInitialContact = true });
        Assert.NotNull(frequency.TryDequeueReady(0, ButtInSeed));
        double since = FrequencyState.EstimateAirtimeSeconds(ShortCall);
        string[] winners = ButtInWinners((int)Math.Floor(since));
        foreach (string winner in winners)
        {
            frequency.Enqueue(Line(winner, PilotTransmissionKind.Proactive, ShortCall) with { IsInitialContact = true });
        }

        PilotTransmission buttIn = Assert.Single(frequency.DequeueReady(since + 3.0, ButtInSeed, RadioCollisionSettings.Off));

        Assert.Equal(winners[0], buttIn.Callsign);
        Assert.False(buttIn.IsGarbled);
    }

    [Fact]
    public void UnawaitedReadback_NeverCollides()
    {
        for (int seed = 0; seed <= 999; seed++)
        {
            AssertNeverCollidesEitherOrder(Line(FirstCaller, PilotTransmissionKind.Readback, ShortCall), seed);
        }
    }

    [Fact]
    public void LongerCallFirst_KeepsTheFrequencyBusyForIt()
    {
        int seed = FindSeed(s => LongFirst().DequeueReady(0, s, On).Count == 2);
        FrequencyState frequency = LongFirst();
        Assert.Equal(2, frequency.DequeueReady(0, seed, On).Count);
        frequency.Enqueue(Line(ThirdCaller, PilotTransmissionKind.Readback, ShortReadback));

        Assert.Empty(frequency.DequeueReady(4.9, seed, On));
        Assert.Equal(ThirdCaller, Assert.Single(frequency.DequeueReady(5.0, seed, On)).Callsign);
    }

    [Fact]
    public void EachPilot_DrawsItsOwnRecallSecond()
    {
        int seed = FindSeed(s => (TwoWaitingCalls().DequeueReady(0, s, On).Count == 2) && (Delay(FirstCaller, s) != Delay(SecondCaller, s)));
        FrequencyState frequency = CollidedAtZero(seed);

        List<double?> recallSeconds = [.. frequency.ToSnapshot()!.Pending.Select(p => p.EarliestKeySeconds)];

        Assert.Equal([5.0 + Delay(FirstCaller, seed), 5.0 + Delay(SecondCaller, seed)], recallSeconds);
        Assert.NotEqual(recallSeconds[0], recallSeconds[1]);
    }

    private static double Delay(string callsign, int seed) => SpokenFormDraws.DrawRecallDelaySeconds(callsign, 0, seed);

    private static int FindSeed(Func<int, bool> wanted)
    {
        for (int seed = 0; seed <= 999; seed++)
        {
            if (wanted(seed))
            {
                return seed;
            }
        }

        throw new InvalidOperationException("No seed from 0 to 999 gives the wanted collision.");
    }

    private static FrequencyState ThreeWaitingCalls() => ThreeWaitingCallsOn(new FrequencyState());

    private static FrequencyState ThreeWaitingCallsOn(FrequencyState frequency)
    {
        frequency.Enqueue(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall));
        frequency.Enqueue(Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall));
        frequency.Enqueue(Line(ThirdCaller, PilotTransmissionKind.Proactive, ShortCall));
        return frequency;
    }

    private static FrequencyState LongFirst()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall));
        frequency.Enqueue(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall));
        return frequency;
    }

    private static List<PilotTransmission> AiredLines(FrequencyState frequency, int seed, double from, double to)
    {
        var aired = new List<PilotTransmission>();
        for (int tenth = (int)Math.Round(from * 10); tenth / 10.0 <= to; tenth++)
        {
            aired.AddRange(frequency.DequeueReady(tenth / 10.0, seed, On));
        }

        return aired;
    }

    private static List<string> AiredBetween(FrequencyState frequency, int seed, double from, double to) =>
        [.. AiredLines(frequency, seed, from, to).Select(t => t.Callsign)];

    /// <summary>
    /// A solo engine at t=10 with an airborne check-in (the first caller) and a request (the second) blocked together on
    /// the student's frequency; the seed is the first under which they collide.
    /// </summary>
    private static (SimulationEngine Engine, int Seed) BlockedPairThroughTheEngine(PilotTransmission checkIn)
    {
        PilotTransmission requestLine = Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall);
        var student = new RadioCollisionSettings(true, SimulationWorld.DefaultFrequencyKey);
        int seed = FindSeed(s =>
        {
            var replica = new FrequencyState();
            replica.Enqueue(checkIn);
            replica.Enqueue(requestLine);
            return replica.DequeueReady(10, s, student).Count == 2;
        });
        SimulationEngine engine = SayAgainTests.NewEngine(soloTrainingMode: true);
        AircraftState first = SayAgainTests.AddAirborne(engine, FirstCaller);
        AircraftState second = SayAgainTests.AddAirborne(engine, SecondCaller);
        first.PendingPilotTransmissions.Add(checkIn);
        second.PendingPilotTransmissions.Add(requestLine);
        Assert.Equal(2, engine.World.DrainReadyPilotTransmissions(10, seed, engine.Scenario?.StudentPosition, radioCollisions: true).Count);
        return (engine, seed);
    }

    private static List<PilotTransmission> DrainEngine(SimulationEngine engine, int seed, double from, double to)
    {
        var aired = new List<PilotTransmission>();
        for (int tenth = (int)Math.Round(from * 10); tenth / 10.0 <= to; tenth++)
        {
            aired.AddRange(engine.World.DrainReadyPilotTransmissions(tenth / 10.0, seed, engine.Scenario?.StudentPosition, radioCollisions: true));
        }

        return aired;
    }

    private static (SimulationWorld World, AircraftState First, AircraftState Second, int Seed) BlockedPairInTheWorld()
    {
        int seed = FindCollisionSeed(SimulationWorld.DefaultFrequencyKey);
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState first = NewAircraft(FirstCaller);
        AircraftState second = NewAircraft(SecondCaller);
        world.AddAircraft(first);
        world.AddAircraft(second);
        first.PendingPilotTransmissions.Add(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall));
        second.PendingPilotTransmissions.Add(Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall));
        Assert.Equal(2, world.DrainReadyPilotTransmissions(0, seed, studentPosition: null, radioCollisions: true).Count);
        return (world, first, second, seed);
    }

    private static List<PilotTransmission> DrainWorld(SimulationWorld world, int seed, double from, double to)
    {
        var aired = new List<PilotTransmission>();
        for (int tenth = (int)Math.Round(from * 10); tenth / 10.0 <= to; tenth++)
        {
            aired.AddRange(world.DrainReadyPilotTransmissions(tenth / 10.0, seed, studentPosition: null, radioCollisions: true));
        }

        return aired;
    }

    /// <summary>Everything one rule needs to run alone: a recording sink, one pacing, one memo table, and scopes at chosen times.</summary>
    private sealed class RuleProbe(SimulationEngine engine, params AiPositionConfig[] staffed)
    {
        public RecordingAiCommandSink Sink { get; } = new();

        public Dictionary<string, AiAircraftMemo> Memos { get; } = new(StringComparer.Ordinal);

        private readonly AiPacing _pacing = new();

        public AiRuleScope Scope(IReadOnlyList<AircraftState> aircraft, double now)
        {
            _pacing.BeginTick();
            AiTickContext context = AiTestFixture.Context(engine, aircraft, staffed, now, [], Sink);
            return new AiRuleScope
            {
                Tick = context,
                Position = staffed[0],
                Jurisdiction = context.View.Jurisdiction(staffed[0]),
                Memos = Memos,
                Pacing = _pacing,
            };
        }
    }

    [Theory]
    [InlineData("TAXIAUTO 28R")]
    [InlineData("STBY")]
    public void ControllerAnswer_ToABlockedRequest_RemovesItsRecall(string command)
    {
        if (BlockTheTaxiRequestAtOak() is not { } blocked)
        {
            return;
        }

        (SimulationEngine engine, _, AircraftState asking, int seed, double now) = blocked;
        string requestLine = asking.PendingPilotRequest!.LastPilotLine;

        Assert.True(engine.SendCommand(asking.Callsign, command).Success);

        Assert.DoesNotContain(DrainEngine(engine, seed, now + 0.1, now + 60), t => (t.Callsign == asking.Callsign) && (t.Text == requestLine));
    }

    [Fact]
    public void UnrelatedCommand_AfterAStaleAnsweredCheckIn_KeepsTheBlockedReportsRecall()
    {
        (SimulationEngine engine, int seed) = BlockedPairThroughTheEngine(Line(FirstCaller, PilotTransmissionKind.Report, FinalReport));
        engine.FindAircraft(FirstCaller)!.PendingPilotRequest = new PilotPendingRequest
        {
            Kind = PilotPendingRequestKind.InitialContact,
            ResponseState = PilotPendingRequestResponseState.Satisfied,
            FirstRequestedAtSeconds = 0,
            LastPilotLine = "approach, november one zero zero alpha alpha, three thousand five hundred.",
            LastPilotLineTts = "approach, november one zero zero alpha alpha, three thousand five hundred.",
        };

        Assert.True(engine.SendCommand(FirstCaller, "FH 270").Success);

        Assert.Contains(DrainEngine(engine, seed, 10.1, 70), t => (t.Callsign == FirstCaller) && (t.Text == FinalReport) && !t.IsGarbled);
    }

    [Fact]
    public void Snapshot_CarriesAnUnheardRequest_AndLeavesTheFlagOutWhileHeard()
    {
        SimulationEngine engine = LoadedEngine();
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.World.GetSnapshot().FirstOrDefault());
        aircraft.PendingPilotRequest = new PilotPendingRequest
        {
            Kind = PilotPendingRequestKind.Taxi,
            FirstRequestedAtSeconds = 0,
            LastPilotLine = LongCall,
            LastPilotLineTts = LongCall,
        };
        string heard = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        aircraft.PendingPilotRequest.Unheard = true;

        string unheard = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine fresh = LoadedEngine();
        fresh.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(unheard, RecordingJsonOptions.Default)!);

        Assert.DoesNotContain($"\"{nameof(PilotPendingRequestDto.Unheard)}\"", heard, StringComparison.Ordinal);
        Assert.Contains($"\"{nameof(PilotPendingRequestDto.Unheard)}\":true", unheard, StringComparison.Ordinal);
        Assert.True(fresh.FindAircraft(aircraft.Callsign)!.PendingPilotRequest!.Unheard);
    }

    private const string FinalReport = "tower, november one zero zero alpha alpha, five mile final.";

    private static (SimulationEngine Engine, int Seed) BlockedPairThroughTheEngine() =>
        BlockedPairThroughTheEngine(Line(FirstCaller, PilotTransmissionKind.Proactive, ShortCall) with { IsInitialContact = true });

    /// <summary>
    /// The AI-ground fixture's taxi request, re-voiced and blocked by another pilot's call on its frequency (whose own
    /// re-call is removed), with the seed that blocked it and the second it was blocked; null without the ZOA config.
    /// </summary>
    private static BlockedTaxiRequest? BlockTheTaxiRequestAtOak()
    {
        ArtccConfigRoot? zoa = TestArtccConfig.LoadZoa();
        if (zoa is null)
        {
            return null;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AircraftState asking = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => (ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi }) && (ac.LastPilotTransmission is not null),
            30
        );
        AircraftLastPilotTransmission spoken = asking.LastPilotTransmission!;
        double now = Math.Ceiling(spoken.AtSeconds + FrequencyState.EstimateAirtimeSeconds(spoken.SpeechText)) + 1;
        string key = SimulationWorld.FrequencyKeyFor(asking.TunedPosition);
        engine.World.AcknowledgeControllerResponse(asking.Callsign);
        AircraftState other = new()
        {
            Callsign = SecondCaller,
            AircraftType = "C172",
            TunedPosition = asking.TunedPosition,
            PendingPilotRequest = new PilotPendingRequest
            {
                Kind = PilotPendingRequestKind.Taxi,
                FirstRequestedAtSeconds = now,
                LastPilotLine = LongCall,
                LastPilotLineTts = LongCall,
            },
        };
        engine.World.AddAircraft(other);
        PilotPendingRequest request = asking.PendingPilotRequest!;
        PilotTransmission askingLine = new(
            asking.Callsign,
            request.LastPilotLine,
            request.LastPilotLineTts,
            PilotResponder.SourceResponse,
            PilotTransmissionKind.Proactive,
            FrequencyState.EstimateAirtimeSeconds(request.LastPilotLineTts)
        );
        PilotTransmission otherLine = Line(SecondCaller, PilotTransmissionKind.Proactive, LongCall);
        var collisions = new RadioCollisionSettings(true, key);
        int seed = FindSeed(s =>
        {
            var replica = new FrequencyState();
            replica.Enqueue(Line(asking.Callsign, PilotTransmissionKind.Readback, spoken.SpeechText));
            Assert.NotNull(replica.TryDequeueReady(spoken.AtSeconds, s));
            replica.Enqueue(askingLine);
            replica.Enqueue(otherLine);
            return replica.DequeueReady(now, s, collisions).Count == 2;
        });
        asking.PendingPilotTransmissions.Add(askingLine);
        other.PendingPilotTransmissions.Add(otherLine);
        Assert.Equal(2, engine.World.DrainReadyPilotTransmissions(now, seed, studentPosition: null, radioCollisions: true).Count(t => t.IsGarbled));
        engine.World.Frequency(key).RemoveRecallsWhere(t => t.Callsign == SecondCaller);
        return new BlockedTaxiRequest(engine, ground, asking, seed, now);
    }

    private sealed record BlockedTaxiRequest(SimulationEngine Engine, AiPositionConfig Ground, AircraftState Asking, int Seed, double Now);
}
