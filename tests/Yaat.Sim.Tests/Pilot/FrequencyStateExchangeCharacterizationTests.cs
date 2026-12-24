using System.Text.Json;
using Xunit;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// Characterization of the frequency's two gates as the base code holds them, before the exchange-state fold: both gates
/// armed at once, several queued read-backs, a despawn that drops only read-backs, and a snapshot round trip in the
/// both-gates-armed state. Every assertion pins today's behaviour; the fold must keep them green untouched.
/// </summary>
public sealed class FrequencyStateExchangeCharacterizationTests
{
    private const int Seed = 1;

    /// <summary>Ten words at 0.25 s each: a 2.5 s call, so its response gate engages at t+2.5 and times out at t+10.5.</summary>
    private const string ProactiveText = "tower, november two zero zero bravo bravo ready to taxi.";

    /// <summary>Eleven words at 0.25 s each: a 2.75 s read-back.</summary>
    private const string ReadbackText = "descend and maintain five thousand, november one zero zero alpha alpha.";

    /// <summary>Forty words at 0.25 s each: one transmission of airtime long enough to outlast the 8 s window.</summary>
    private const string FortyWordTransmission =
        "november nine zero zero zulu zulu descend and maintain five thousand one hundred twenty two thousand feet and say your altitude and heading "
        + "and speed when able and confirm you have information alpha bravo charlie delta echo fox trot yankee";

    public FrequencyStateExchangeCharacterizationTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void BothGatesArmed_ReadsAwaitedReadbackFirst_ThenResponseGateTimesOutFromEndOfAirtime()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Transmission("N200BB", ProactiveText, PilotTransmissionKind.Proactive));
        Assert.Equal("N200BB", frequency.TryDequeueReady(0, Seed)?.Callsign);
        Assert.Equal(2.5, FrequencyState.EstimateAirtimeSeconds(ProactiveText));
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);

        // Controller instructs A at t=6: read-back anchor max(6, 2.5) = 6, so its window ends at 14.
        PilotTransmission readback = Transmission("N100AA", ReadbackText, PilotTransmissionKind.Readback);
        frequency.ExpectReadback([readback], elapsedSeconds: 6);
        frequency.Enqueue(Transmission("N300CC", ProactiveText, PilotTransmissionKind.Proactive));
        frequency.Enqueue(readback);
        Assert.Equal("N100AA", frequency.AwaitingReadbackFrom);
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);

        // At t=7 the read-back gate passes the awaited read-back — and only it — ahead of the earlier-queued call.
        PilotTransmission? first = frequency.TryDequeueReady(7, Seed);
        Assert.Equal("N100AA", first?.Callsign);
        Assert.Equal(PilotTransmissionKind.Readback, first?.Kind);
        Assert.Null(frequency.AwaitingReadbackFrom);
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);

        // Read-back airtime 2.75 s frees the frequency at 9.75; B's response gate holds C until 2.5 + 8 = 10.5.
        Assert.Null(frequency.TryDequeueReady(9.75, Seed));
        Assert.Null(frequency.TryDequeueReady(10.4, Seed));
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);

        PilotTransmission? released = frequency.TryDequeueReady(10.5, Seed);
        Assert.Equal("N300CC", released?.Callsign);
        Assert.Equal(PilotTransmissionKind.Proactive, released?.Kind);
        // C's own proactive call arms the response gate in turn.
        Assert.Equal("N300CC", frequency.AwaitingControllerResponseTo);
    }

    [Fact]
    public void BothGatesArmed_ReadbackNeverQueues_HoldsUntilEightSecondsFromItsOwnAnchor()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Transmission("N200BB", ProactiveText, PilotTransmissionKind.Proactive));
        Assert.Equal("N200BB", frequency.TryDequeueReady(0, Seed)?.Callsign);
        PilotTransmission readback = Transmission("N100AA", ReadbackText, PilotTransmissionKind.Readback);
        frequency.ExpectReadback([readback], elapsedSeconds: 6);
        frequency.Enqueue(Transmission("N300CC", ProactiveText, PilotTransmissionKind.Proactive));

        // The read-back never arrives: its own anchor (6) holds the frequency until 14, past B's response timeout at 10.5.
        Assert.Null(frequency.TryDequeueReady(10.5, Seed));
        Assert.Null(frequency.TryDequeueReady(13.9, Seed));
        Assert.Equal("N100AA", frequency.AwaitingReadbackFrom);
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);

        PilotTransmission? released = frequency.TryDequeueReady(14, Seed);
        Assert.Equal("N300CC", released?.Callsign);
        Assert.Null(frequency.AwaitingReadbackFrom);
        Assert.Equal("N300CC", frequency.AwaitingControllerResponseTo);
    }

    [Fact]
    public void BothGatesArmed_ReadbackAnchorIsTheLaterOfInstructionAndNextFreeSecond()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Transmission("N900ZZ", FortyWordTransmission, PilotTransmissionKind.Proactive));
        Assert.Equal("N900ZZ", frequency.TryDequeueReady(0, Seed)?.Callsign);
        Assert.Equal(10.0, FrequencyState.EstimateAirtimeSeconds(FortyWordTransmission));
        // The proactive call's airtime ends at t=10 and arms the response gate for N900ZZ from that second (expires 18).
        Assert.Null(frequency.AwaitingReadbackFrom);
        Assert.Equal("N900ZZ", frequency.AwaitingControllerResponseTo);

        // Instruction at t=1 but the frequency is busy until t=10: read-back anchor max(1, 10) = 10 (expires 18).
        PilotTransmission readback = Transmission("N100AA", "fly heading 270", PilotTransmissionKind.Readback);
        frequency.ExpectReadback([readback], elapsedSeconds: 1);
        frequency.Enqueue(Transmission("N300CC", ProactiveText, PilotTransmissionKind.Proactive));
        Assert.Equal("N100AA", frequency.AwaitingReadbackFrom);
        Assert.Equal("N900ZZ", frequency.AwaitingControllerResponseTo);

        // At 10.5 (past 8 s from the instruction and from the call's start) both gates still hold N300CC.
        Assert.Null(frequency.TryDequeueReady(10.5, Seed));
        Assert.Equal("N100AA", frequency.AwaitingReadbackFrom);
        Assert.Equal("N900ZZ", frequency.AwaitingControllerResponseTo);
        Assert.Equal(1, frequency.PendingCount);
        Assert.Null(frequency.TryDequeueReady(17.9, Seed));
        Assert.Equal("N100AA", frequency.AwaitingReadbackFrom);
        Assert.Equal("N900ZZ", frequency.AwaitingControllerResponseTo);
        Assert.Equal(1, frequency.PendingCount);

        // At 18 the read-back's anchor (10) plus 8 s expires, and the response gate — 8 s from end of airtime (10) — releases C.
        PilotTransmission? released = frequency.TryDequeueReady(18, Seed);
        Assert.Equal("N300CC", released?.Callsign);
        Assert.Null(frequency.AwaitingReadbackFrom);
        // C's own proactive call arms the response gate in turn, from its own end of airtime (18 + 2.5).
        Assert.Equal("N300CC", frequency.AwaitingControllerResponseTo);
        FrequencyStateDto? snapshot = frequency.ToSnapshot();
        Assert.NotNull(snapshot);
        Assert.Equal(20.5, snapshot.AwaitingControllerResponseSinceSeconds);
    }

    [Fact]
    public void ResponseGate_Timeout_ReleasesOtherProactiveAtEndOfAirtimePlusEightSecondsAndArmsForIt()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Transmission("N200BB", ProactiveText, PilotTransmissionKind.Proactive));
        Assert.Equal("N200BB", frequency.TryDequeueReady(0, Seed)?.Callsign);
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);
        frequency.Enqueue(Transmission("N300CC", ProactiveText, PilotTransmissionKind.Proactive));

        // N200BB's airtime ends at 2.5, so the response gate holds N300CC until 10.5.
        Assert.Null(frequency.TryDequeueReady(10.4, Seed));
        Assert.Equal(1, frequency.PendingCount);
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);

        PilotTransmission? released = frequency.TryDequeueReady(10.5, Seed);
        Assert.Equal("N300CC", released?.Callsign);
        Assert.Equal(PilotTransmissionKind.Proactive, released?.Kind);
        // The released call arms the new gate from its own end of airtime, 10.5 + 2.5.
        Assert.Equal("N300CC", frequency.AwaitingControllerResponseTo);
        FrequencyStateDto? snapshot = frequency.ToSnapshot();
        Assert.NotNull(snapshot);
        Assert.Equal("N300CC", snapshot.AwaitingControllerResponseTo);
        Assert.Equal(13.0, snapshot.AwaitingControllerResponseSinceSeconds);
        Assert.False(snapshot.AwaitingControllerResponseIsCheckIn);
    }

    [Fact]
    public void ThreeReadbacksQueued_ReleaseInOrder()
    {
        var frequency = new FrequencyState();
        PilotTransmission readbackA = Transmission("N100AA", "fly heading 270", PilotTransmissionKind.Readback);
        PilotTransmission readbackB = Transmission("N200BB", "descend and maintain 5000", PilotTransmissionKind.Readback);
        PilotTransmission readbackC = Transmission("N300CC", "roger", PilotTransmissionKind.Readback);
        frequency.ExpectReadback([readbackA, readbackB, readbackC], elapsedSeconds: 1);
        frequency.Enqueue(readbackA);
        frequency.Enqueue(readbackB);
        frequency.Enqueue(readbackC);
        Assert.Equal(1.0, readbackA.CanonicalAirtimeSeconds);
        Assert.Equal(1.0, readbackB.CanonicalAirtimeSeconds);
        Assert.Equal(1.0, readbackC.CanonicalAirtimeSeconds);

        Assert.Equal("N100AA", frequency.AwaitingReadbackFrom);
        Assert.Equal("N100AA", frequency.TryDequeueReady(1, Seed)?.Callsign);
        Assert.Equal("N200BB", frequency.AwaitingReadbackFrom);
        Assert.Null(frequency.TryDequeueReady(1.9, Seed));

        Assert.Equal("N200BB", frequency.TryDequeueReady(2, Seed)?.Callsign);
        Assert.Equal("N300CC", frequency.AwaitingReadbackFrom);
        Assert.Null(frequency.TryDequeueReady(2.9, Seed));

        Assert.Equal("N300CC", frequency.TryDequeueReady(3, Seed)?.Callsign);
        Assert.Null(frequency.AwaitingReadbackFrom);
        Assert.Null(frequency.TryDequeueReady(4, Seed));
    }

    [Fact]
    public void ForgetAircraft_DropsTheReadback_LeavesTheResponseGateToTimeOut()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Transmission("N100AA", ProactiveText, PilotTransmissionKind.Proactive));
        Assert.Equal("N100AA", frequency.TryDequeueReady(0, Seed)?.Callsign);
        PilotTransmission readback = Transmission("N100AA", ReadbackText, PilotTransmissionKind.Readback);
        frequency.ExpectReadback([readback], elapsedSeconds: 6);
        frequency.Enqueue(Transmission("N200BB", ProactiveText, PilotTransmissionKind.Proactive));
        Assert.Equal("N100AA", frequency.AwaitingReadbackFrom);
        Assert.Equal("N100AA", frequency.AwaitingControllerResponseTo);

        frequency.ForgetAircraft("N100AA");

        Assert.Null(frequency.AwaitingReadbackFrom);
        Assert.Equal("N100AA", frequency.AwaitingControllerResponseTo);
        // B is still held by A's response gate until the end of A's airtime plus 8 s, t=10.5.
        Assert.Null(frequency.TryDequeueReady(10.4, Seed));
        Assert.Equal("N100AA", frequency.AwaitingControllerResponseTo);
        PilotTransmission? released = frequency.TryDequeueReady(10.5, Seed);
        Assert.Equal("N200BB", released?.Callsign);
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);
    }

    [Fact]
    public void ReleasedResponseGate_Acknowledge_LeavesHolderlessEntryKeepingSinceTime()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Transmission("N200BB", ProactiveText, PilotTransmissionKind.Proactive));
        Assert.Equal("N200BB", frequency.TryDequeueReady(0, Seed)?.Callsign);
        Assert.Equal(2.5, FrequencyState.EstimateAirtimeSeconds(ProactiveText));

        frequency.AcknowledgeControllerResponse("N200BB");

        Assert.Null(frequency.AwaitingControllerResponseTo);
        FrequencyStateDto? snapshot = frequency.ToSnapshot();
        Assert.NotNull(snapshot);
        Assert.Null(snapshot.AwaitingControllerResponseTo);
        Assert.Equal(2.5, snapshot.AwaitingControllerResponseSinceSeconds);
        Assert.False(snapshot.AwaitingControllerResponseIsCheckIn);
    }

    [Fact]
    public void Restore_HolderlessResponseGate_KeepsJsonAndHoldsNothing()
    {
        var olderShape = new FrequencyStateDto
        {
            Pending = [],
            AwaitingReadbacks = [],
            NextAvailableAtSeconds = 0,
            AwaitingControllerResponseTo = null,
            AwaitingControllerResponseIsCheckIn = false,
            AwaitingControllerResponseSinceSeconds = 10,
        };
        string inputJson = JsonSerializer.Serialize(olderShape, RecordingJsonOptions.Default);

        var frequency = new FrequencyState();
        frequency.Restore(olderShape);

        Assert.Null(frequency.AwaitingControllerResponseTo);
        Assert.Equal(inputJson, JsonSerializer.Serialize(frequency.ToSnapshot(), RecordingJsonOptions.Default));

        frequency.Enqueue(Transmission("N200BB", ProactiveText, PilotTransmissionKind.Proactive));
        PilotTransmission? ready = frequency.TryDequeueReady(10.1, Seed);
        Assert.NotNull(ready);
        Assert.Equal("N200BB", ready.Callsign);
    }

    [Fact]
    public void SnapshotRoundTrip_InBothGatesArmedState_IsByteIdenticalAndBehavesTheSame()
    {
        var frequency = new FrequencyState();
        frequency.Enqueue(Transmission("N200BB", ProactiveText, PilotTransmissionKind.Proactive));
        Assert.Equal("N200BB", frequency.TryDequeueReady(0, Seed)?.Callsign);
        PilotTransmission readback = Transmission("N100AA", ReadbackText, PilotTransmissionKind.Readback);
        frequency.ExpectReadback([readback], elapsedSeconds: 6);
        frequency.Enqueue(Transmission("N300CC", ProactiveText, PilotTransmissionKind.Proactive));
        frequency.Enqueue(readback);
        Assert.Equal("N100AA", frequency.AwaitingReadbackFrom);
        Assert.Equal("N200BB", frequency.AwaitingControllerResponseTo);

        string beforeJson = JsonSerializer.Serialize(frequency.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.Contains("\"AwaitingReadbacks\"", beforeJson, StringComparison.Ordinal);
        FrequencyStateDto? dto = JsonSerializer.Deserialize<FrequencyStateDto>(beforeJson, RecordingJsonOptions.Default);
        Assert.NotNull(dto);

        var restored = new FrequencyState();
        restored.Restore(dto);

        Assert.Equal(2, restored.PendingCount);
        Assert.Equal("N100AA", restored.AwaitingReadbackFrom);
        Assert.Equal("N200BB", restored.AwaitingControllerResponseTo);
        string afterJson = JsonSerializer.Serialize(restored.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.Equal(beforeJson, afterJson);

        double[] probes = [7, 9.75, 10.4, 10.5];
        List<string> before = [.. probes.Select(second => Describe(frequency.TryDequeueReady(second, Seed)))];
        List<string> after = [.. probes.Select(second => Describe(restored.TryDequeueReady(second, Seed)))];
        Assert.Equal(before, after);
        Assert.Equal(["N100AA:Readback", "none", "none", "N300CC:Proactive"], after);
    }

    private static string Describe(PilotTransmission? transmission) => transmission is null ? "none" : $"{transmission.Callsign}:{transmission.Kind}";

    private static PilotTransmission Transmission(string callsign, string text, PilotTransmissionKind kind) =>
        new(callsign, text, text, PilotResponder.SourceResponse, kind, FrequencyState.EstimateAirtimeSeconds(text));
}
