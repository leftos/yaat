using Microsoft.Extensions.Logging;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Pilot;

public sealed class FrequencyState
{
    private const double MinimumAirtimeSeconds = 1.0;
    private const double SecondsPerWord = 0.25;

    /// <summary>
    /// Maximum seconds either exchange holds back other transmissions. Real readbacks land in 1-2 seconds; controllers
    /// typically respond in a few seconds. This is generous to absorb dispatch latency and a backlog of higher-priority
    /// transmissions, but bounded so a missing readback / unresponsive controller (e.g. aircraft deleted, scenario quirk)
    /// can never silence every other pilot indefinitely. After the timeout the gate degrades to normal FIFO order — the
    /// held transmission can still emerge first if it's already at the head, just without veto power over the rest of the
    /// queue.
    /// </summary>
    private const double AwaitedTimeoutSeconds = 8.0;

    /// <summary>
    /// How long after the end of a check-in's airtime a second pilot's own check-in may butt in while the controller has
    /// not answered the first. Inside the window the second pilot draws <see cref="SpokenFormDraws.CheckInButtInPercent"/>;
    /// outside it the call keeps the ordinary hold, up to <see cref="AwaitedTimeoutSeconds"/>.
    /// </summary>
    private const double CheckInButtInDelaySeconds = 3.0;

    private static readonly ILogger Log = SimLog.CreateLogger("FrequencyState");

    private readonly Queue<PilotTransmission> _pending = [];
    private readonly List<ExchangeState> _exchanges = [];
    private double _nextAvailableAtSeconds;

    public FrequencyActivityMeter ActivityMeter { get; } = new();
    public int PendingCount => _pending.Count;

    public string? AwaitingReadbackFrom
    {
        get
        {
            int index = FirstReadbackIndex();
            return (index >= 0) ? _exchanges[index].HeldByCallsign : null;
        }
    }

    public string? AwaitingControllerResponseTo
    {
        get
        {
            ExchangeState? response = ResponseExchange();
            return response?.HeldByCallsign;
        }
    }

    /// <summary>The frequency's load band at <paramref name="elapsedSeconds"/>, trimming the meter's window first.</summary>
    public FrequencyLoadBand GetLoadBand(double elapsedSeconds)
    {
        ActivityMeter.Trim(elapsedSeconds);
        return ActivityMeter.PeekLoadBand(elapsedSeconds);
    }

    /// <summary>The frequency's load band at <paramref name="elapsedSeconds"/>, read without trimming the meter.</summary>
    public FrequencyLoadBand PeekLoadBand(double elapsedSeconds) => ActivityMeter.PeekLoadBand(elapsedSeconds);

    /// <summary>
    /// Records that the controller's instructions whose applied read-backs are <paramref name="readbacks"/> await those
    /// exact transmissions. They keep their arrival order and are matched by reference: the first awaited read-back is
    /// given airtime priority over every other transmission, so a second instruction in the same tick (or before the first
    /// read-back speaks) cannot displace it, a pilot's own earlier read-back — even to the same callsign — neither
    /// satisfies nor clears the entry armed for the instruction's read-back, and a second read-back to the same aircraft
    /// keeps its own entry.
    /// </summary>
    public void ExpectReadback(IEnumerable<PilotTransmission> readbacks, double elapsedSeconds)
    {
        foreach (PilotTransmission readback in readbacks)
        {
            _exchanges.Add(ExchangeState.Readback(readback, elapsedSeconds));
        }
    }

    /// <summary>
    /// Drops the awaited read-backs of an aircraft that left the world: they can never arrive, so holding the frequency
    /// for one would silence every other pilot for a transmission that no longer exists. A controller-response exchange it
    /// holds stays, to time out on its own.
    /// </summary>
    public void ForgetAircraft(string callsign)
    {
        _exchanges.RemoveAll(exchange =>
            (exchange.Phase == ExchangePhase.AwaitingReadback) && string.Equals(exchange.HeldByCallsign, callsign, StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>
    /// Clears the awaiting-controller-response gate when the callsign matches. Called from
    /// <see cref="SimulationWorld.AcknowledgeControllerResponse"/> after a successful
    /// solo-mode controller dispatch, so other pilots can resume mic'ing up.
    /// </summary>
    public void AcknowledgeControllerResponse(string callsign)
    {
        if (ReleaseResponseHeldBy(callsign))
        {
            Log.ControllerAcknowledgedReleasingAwaitingControllerResponse(callsign);
        }
    }

    /// <summary>
    /// Releases the awaiting-controller-response gate <paramref name="callsign"/> holds because its aircraft left this
    /// frequency, by a transfer to another position or by leaving the world: the controller here will never answer it, so
    /// holding other pilots for the timeout would only silence them.
    /// </summary>
    public void ReleaseControllerResponseFrom(string callsign)
    {
        if (ReleaseResponseHeldBy(callsign))
        {
            Log.AircraftLeftReleasingAwaitingControllerResponse(callsign);
        }
    }

    /// <summary>Whether this frequency holds an awaited read-back for <paramref name="transmission"/> itself, matched by reference.</summary>
    public bool AwaitsReadback(PilotTransmission transmission) =>
        _exchanges.Exists(exchange =>
            (exchange.Phase == ExchangePhase.AwaitingReadback) && ReferenceEquals(exchange.ReadbackTransmission, transmission)
        );

    /// <summary>Releases the response exchange when <paramref name="callsign"/> holds it, keeping its since-time.</summary>
    private bool ReleaseResponseHeldBy(string callsign)
    {
        int index = ResponseIndex();
        if (index < 0)
        {
            return false;
        }

        ExchangeState response = _exchanges[index];
        if (string.IsNullOrWhiteSpace(callsign) || !string.Equals(response.HeldByCallsign, callsign, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _exchanges[index] = ExchangeState.Response(null, response.SinceSeconds, false);
        return true;
    }

    public void Enqueue(PilotTransmission transmission) => _pending.Enqueue(transmission);

    /// <summary>
    /// Drops the say-again repeats (<see cref="PilotTransmission.IsRepeat"/>) <paramref name="callsign"/> still has waiting
    /// on the frequency, leaving every other line queued in order: an aircraft that has left the frequency no longer owes them.
    /// </summary>
    public void RemoveRepeatsFrom(string callsign)
    {
        PilotTransmission[] keep = [.. _pending.Where(t => !(t.IsRepeat && string.Equals(t.Callsign, callsign, StringComparison.OrdinalIgnoreCase)))];
        if (keep.Length == _pending.Count)
        {
            return;
        }

        _pending.Clear();
        foreach (PilotTransmission transmission in keep)
        {
            _pending.Enqueue(transmission);
        }
    }

    /// <summary>Whether a line from <paramref name="callsign"/> is still waiting on the frequency to be spoken.</summary>
    public bool HasPendingFrom(string callsign) => _pending.Any(t => string.Equals(t.Callsign, callsign, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The next transmission allowed on the air at <paramref name="elapsedSeconds"/>, or null while none is.
    /// <paramref name="rngSeed"/> is the scenario seed of every seeded draw a held call makes, so a replay reproduces the
    /// same check-in butt-in.
    /// </summary>
    public PilotTransmission? TryDequeueReady(double elapsedSeconds, int rngSeed)
    {
        ActivityMeter.Trim(elapsedSeconds);
        if ((_pending.Count == 0) || (elapsedSeconds < _nextAvailableAtSeconds))
        {
            return null;
        }

        int index = SelectReadyIndex(elapsedSeconds, rngSeed);
        if (index < 0)
        {
            return null;
        }

        PilotTransmission transmission = DequeueAt(index);
        ConsumeAwaitedReadback(transmission);

        double airtime = EstimateAirtimeSeconds(transmission.SpeechText);
        _nextAvailableAtSeconds = elapsedSeconds + airtime;

        MaybeArmControllerResponse(transmission, airtime);

        // The meter takes the canonical text's airtime, not the spoken one: a busy pilot's terser read-back must not make
        // the frequency read quieter. Keyed at this second, it adds nothing yet to the band read here: the band is the
        // minute's airtime up to the second the transmission goes on air.
        ActivityMeter.Record(elapsedSeconds, transmission.CanonicalAirtimeSeconds);
        return transmission with { LoadBand = ActivityMeter.PeekLoadBand(elapsedSeconds) };
    }

    /// <summary>Drops the awaited read-back the dequeued line satisfied, matched by reference.</summary>
    private void ConsumeAwaitedReadback(PilotTransmission transmission)
    {
        if (transmission.Kind != PilotTransmissionKind.Readback)
        {
            return;
        }

        int index = FirstReadbackIndex();
        if (index < 0)
        {
            return;
        }

        if (ReferenceEquals(_exchanges[index].ReadbackTransmission, transmission))
        {
            _exchanges.RemoveAt(index);
        }
    }

    /// <summary>
    /// A pilot-initiated call (Proactive/Report) is implicitly addressed to the controller and expects a response. Holds
    /// other pilots' proactive calls until the controller dispatches to this callsign (gate cleared by
    /// SimulationEngine.SendCommand → SimulationWorld.AcknowledgeControllerResponse) or until the AwaitedTimeoutSeconds
    /// ceiling falls through to FIFO.
    ///
    /// Starts the timer at end-of-transmission, not start, so the airtime doesn't eat into the controller's response
    /// window — the timeout means "N seconds of silence after the pilot stops speaking", which is what radio etiquette
    /// models.
    /// </summary>
    private void MaybeArmControllerResponse(PilotTransmission transmission, double airtime)
    {
        if (transmission.Kind is not (PilotTransmissionKind.Proactive or PilotTransmissionKind.Report))
        {
            return;
        }

        var response = ExchangeState.Response(transmission.Callsign, _nextAvailableAtSeconds, transmission.IsInitialContact);
        int index = ResponseIndex();
        if (index >= 0)
        {
            _exchanges[index] = response;
        }
        else
        {
            _exchanges.Add(response);
        }

        LogAwaitingControllerResponse(transmission, _nextAvailableAtSeconds, airtime);
    }

    /// <summary>Logs at Information that the frequency now awaits the controller's response to <paramref name="transmission"/>.</summary>
    private static void LogAwaitingControllerResponse(PilotTransmission transmission, double endSeconds, double airtime) =>
        Log.AwaitingControllerResponseFromEndsAt(transmission.Callsign, transmission.Kind, endSeconds, airtime, AwaitedTimeoutSeconds);

    public void Clear()
    {
        _pending.Clear();
        _exchanges.Clear();
        _nextAvailableAtSeconds = 0;
        ActivityMeter.Restore([]);
    }

    /// <summary>
    /// The frequency's queue and exchanges, or null when it is quiet — nothing queued, no read-back awaited that is still
    /// queued, no exchange held and next free now — so a quiet frequency writes no field and a snapshot written before
    /// they were captured restores an empty one. Each awaited read-back records the index of its transmission in the
    /// pending queue, so <see cref="Restore"/> can hand it back the very object its reference match needs; one whose
    /// transmission is no longer queued could never match a restored object, so it is not written.
    /// </summary>
    public FrequencyStateDto? ToSnapshot()
    {
        List<AwaitedReadbackDto> awaited = [];
        foreach (ExchangeState exchange in _exchanges)
        {
            if (exchange.Phase != ExchangePhase.AwaitingReadback)
            {
                continue;
            }

            int index = PendingIndexOf(exchange.ReadbackTransmission);
            if (index >= 0)
            {
                awaited.Add(new AwaitedReadbackDto { PendingIndex = index, SinceSeconds = exchange.SinceSeconds });
            }
        }

        if (HasNoPersistedState(awaited.Count))
        {
            return null;
        }

        ExchangeState? response = ResponseExchange();
        string? awaitingTo = null;
        bool awaitingIsCheckIn = false;
        double awaitingSince = 0;
        if (response is not null)
        {
            awaitingTo = response.HeldByCallsign;
            awaitingIsCheckIn = response.IsCheckIn;
            awaitingSince = response.SinceSeconds;
        }

        return new FrequencyStateDto
        {
            Pending = [.. _pending.Select(PilotTransmissionDto.From)],
            AwaitingReadbacks = awaited,
            NextAvailableAtSeconds = _nextAvailableAtSeconds,
            AwaitingControllerResponseTo = awaitingTo,
            AwaitingControllerResponseIsCheckIn = awaitingIsCheckIn,
            AwaitingControllerResponseSinceSeconds = awaitingSince,
        };
    }

    /// <summary>Whether no queue line, queued awaited read-back, next-free second or exchange field is worth writing.</summary>
    private bool HasNoPersistedState(int awaitedCount)
    {
        if ((_pending.Count > 0) || (awaitedCount > 0) || (_nextAvailableAtSeconds != 0))
        {
            return false;
        }

        ExchangeState? response = ResponseExchange();
        if (response is null)
        {
            return true;
        }

        return (response.HeldByCallsign is null) && (!response.IsCheckIn) && (response.SinceSeconds == 0);
    }

    /// <summary>
    /// Replaces the queue and exchanges with a snapshot's, or empties them when it holds none. The <see cref="ActivityMeter"/>
    /// is left alone: it keeps its own restore. An awaited read-back points at its queued entry, so the reference match
    /// keeps holding the frequency for it; an index the restored queue has no line for is dropped with a warning rather
    /// than turned into an object that can never match and would hold the frequency for the timeout.
    /// </summary>
    public void Restore(FrequencyStateDto? dto)
    {
        _pending.Clear();
        _exchanges.Clear();
        _nextAvailableAtSeconds = 0;

        if (dto is null)
        {
            return;
        }

        List<PilotTransmission> pending = [.. dto.Pending.Select(t => t.ToTransmission())];
        foreach (PilotTransmission transmission in pending)
        {
            _pending.Enqueue(transmission);
        }

        foreach (AwaitedReadbackDto awaited in dto.AwaitingReadbacks)
        {
            if ((awaited.PendingIndex < 0) || (awaited.PendingIndex >= pending.Count))
            {
                Log.SnapshotAwaitedReadBackIndexIs(awaited.PendingIndex, pending.Count);
                continue;
            }

            _exchanges.Add(ExchangeState.Readback(pending[awaited.PendingIndex], awaited.SinceSeconds));
        }

        _nextAvailableAtSeconds = dto.NextAvailableAtSeconds;
        AddRestoredControllerResponse(dto);
    }

    /// <summary>Restores a response exchange when any field the flat DTO carries is non-default.</summary>
    private void AddRestoredControllerResponse(FrequencyStateDto dto)
    {
        if (
            (dto.AwaitingControllerResponseTo is null)
            && (!dto.AwaitingControllerResponseIsCheckIn)
            && (dto.AwaitingControllerResponseSinceSeconds == 0)
        )
        {
            return;
        }

        _exchanges.Add(
            ExchangeState.Response(
                dto.AwaitingControllerResponseTo,
                dto.AwaitingControllerResponseSinceSeconds,
                dto.AwaitingControllerResponseIsCheckIn
            )
        );
    }

    private int SelectReadyIndex(double elapsedSeconds, int rngSeed)
    {
        if (AwaitedReadbackIndex(elapsedSeconds) is int awaitedIndex)
        {
            return awaitedIndex;
        }

        int responseIndex = ResponseIndex();
        if ((responseIndex >= 0) && (_exchanges[responseIndex].HeldByCallsign is { Length: > 0 } awaitingCallsign))
        {
            return ControllerResponseGateIndex(responseIndex, awaitingCallsign, elapsedSeconds, rngSeed);
        }

        return 0;
    }

    /// <summary>
    /// The queue index the controller-response gate allows at <paramref name="elapsedSeconds"/>. Anything that is not
    /// another pilot's proactive/report call passes at once: the awaiting pilot can keep talking (follow-ups, additional
    /// requests), and read-backs are responses to controller-issued commands, not new requests. Only other-pilot
    /// proactive/report transmissions are held back, until the controller answers, a check-in butts in, or
    /// <see cref="AwaitedTimeoutSeconds"/> of silence fall through to FIFO.
    /// </summary>
    private int ControllerResponseGateIndex(int responseIndex, string awaitingCallsign, double elapsedSeconds, int rngSeed)
    {
        int index = 0;
        foreach (PilotTransmission transmission in _pending)
        {
            if (!IsOtherPilotCall(transmission, awaitingCallsign))
            {
                return index;
            }

            index++;
        }

        ExchangeState response = _exchanges[responseIndex];
        double waitedSeconds = elapsedSeconds - response.SinceSeconds;
        if (waitedSeconds >= AwaitedTimeoutSeconds)
        {
            Log.AwaitedControllerResponseToTimedOut(awaitingCallsign, waitedSeconds);
            _exchanges[responseIndex] = ExchangeState.Response(null, response.SinceSeconds, false);
            return 0;
        }

        int buttInIndex = ButtInIndex(response, awaitingCallsign, elapsedSeconds, rngSeed);
        if (buttInIndex >= 0)
        {
            return buttInIndex;
        }

        Log.HoldingFrequencyForControllerResponseTo(awaitingCallsign, waitedSeconds, _pending.Count);
        return -1;
    }

    /// <summary>Whether <paramref name="transmission"/> is another pilot's new request, the kind the gate holds back.</summary>
    private static bool IsOtherPilotCall(PilotTransmission transmission, string awaitingCallsign) =>
        transmission.Kind is PilotTransmissionKind.Proactive or PilotTransmissionKind.Report
        && !string.Equals(transmission.Callsign, awaitingCallsign, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The queue index of the first other-pilot initial-contact check-in whose seeded draw allows it to butt in behind the
    /// awaited check-in, or <c>-1</c> while the butt-in window is shut. The draws are made in queue order and keyed on the
    /// first call's end second, not the current tick, so a held call gets one answer that repeats until it speaks or the
    /// gate clears.
    /// </summary>
    private int ButtInIndex(ExchangeState response, string awaitingCallsign, double elapsedSeconds, int rngSeed)
    {
        if (!ButtInWindowOpen(response, elapsedSeconds))
        {
            return -1;
        }

        int firstCallEndSecond = (int)Math.Floor(response.SinceSeconds);
        int index = 0;
        foreach (PilotTransmission transmission in _pending)
        {
            if (IsButtingIn(transmission, firstCallEndSecond, rngSeed))
            {
                if (Log.IsEnabled(LogLevel.Information))
                {
                    Log.ButtsInSAfterSUnanswered(transmission.Callsign, elapsedSeconds - LastTransmissionEndSeconds(response), awaitingCallsign);
                }

                return index;
            }

            index++;
        }

        return -1;
    }

    /// <summary>
    /// Whether a second pilot's check-in may butt in now: the gate is waiting on a check-in, the moment is inside
    /// <see cref="AwaitedTimeoutSeconds"/>, and <see cref="CheckInButtInDelaySeconds"/> of silence have passed since the
    /// frequency last carried a transmission. A pilot listens and pauses after every transmission (AIM 4-2-2.a), so a
    /// winner held back by a third call keys three seconds after that call ends, not the instant it ends.
    /// </summary>
    private bool ButtInWindowOpen(ExchangeState response, double elapsedSeconds)
    {
        if (!response.IsCheckIn)
        {
            return false;
        }

        if (elapsedSeconds - response.SinceSeconds >= AwaitedTimeoutSeconds)
        {
            return false;
        }

        return elapsedSeconds - LastTransmissionEndSeconds(response) >= CheckInButtInDelaySeconds;
    }

    /// <summary>The second the frequency last carried a transmission, never earlier than the awaited check-in's end.</summary>
    private double LastTransmissionEndSeconds(ExchangeState response) => Math.Max(response.SinceSeconds, _nextAvailableAtSeconds);

    private static bool IsButtingIn(PilotTransmission transmission, int firstCallEndSecond, int rngSeed) =>
        (transmission.Kind == PilotTransmissionKind.Proactive)
        && transmission.IsInitialContact
        && SpokenFormDraws.DrawCheckInButtIn(transmission.Callsign, firstCallEndSecond, rngSeed);

    /// <summary>
    /// The queue index of the read-back the frequency is holding for, <c>-1</c> while it is still held, or <c>null</c>
    /// when no awaited read-back is left and the caller goes on to the controller-response gate and FIFO.
    ///
    /// A read-back that is merely waiting on airtime behind a long transmission keeps its slot: the window counts from
    /// when the awaited pilot could first speak — the later of the instruction and the frequency's next free second — so
    /// waiting for airtime cannot burn it. Past the window <see cref="AwaitedTimeoutSeconds"/> the entry is dropped, so a
    /// read-back that never arrives (deleted aircraft, future bug) cannot freeze the frequency; one that shows up later
    /// dequeues normally, without veto power over the rest.
    /// </summary>
    private int? AwaitedReadbackIndex(double elapsedSeconds)
    {
        int index = 0;
        while (index < _exchanges.Count)
        {
            ExchangeState exchange = _exchanges[index];
            if (exchange.Phase != ExchangePhase.AwaitingReadback)
            {
                index++;
                continue;
            }

            PilotTransmission transmission = exchange.ReadbackTransmission;
            int pendingIndex = PendingIndexOf(transmission);
            if (pendingIndex >= 0)
            {
                return pendingIndex;
            }

            double waitedSeconds = elapsedSeconds - Math.Max(exchange.SinceSeconds, _nextAvailableAtSeconds);
            if (waitedSeconds < AwaitedTimeoutSeconds)
            {
                Log.HoldingFrequencyForReadbackSWaited(transmission.Callsign, waitedSeconds, _pending.Count);
                return -1;
            }

            Log.AwaitedReadbackFromTimedOutAfter(transmission.Callsign, waitedSeconds);
            _exchanges.RemoveAt(index);
        }

        return null;
    }

    /// <summary>The index of the first awaited read-back exchange, or -1 when none is left.</summary>
    private int FirstReadbackIndex()
    {
        for (int index = 0; index < _exchanges.Count; index++)
        {
            if (_exchanges[index].Phase == ExchangePhase.AwaitingReadback)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>The index of the controller-response exchange, or -1 when none was ever armed or restored.</summary>
    private int ResponseIndex()
    {
        for (int index = 0; index < _exchanges.Count; index++)
        {
            if (_exchanges[index].Phase == ExchangePhase.AwaitingResponse)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>The controller-response exchange, held or released, or null when there is none.</summary>
    private ExchangeState? ResponseExchange()
    {
        int index = ResponseIndex();
        return (index >= 0) ? _exchanges[index] : null;
    }

    /// <summary>The queue index of <paramref name="transmission"/> itself and not a value-equal copy, or -1.</summary>
    private int PendingIndexOf(PilotTransmission transmission)
    {
        int index = 0;
        foreach (PilotTransmission pending in _pending)
        {
            if (ReferenceEquals(pending, transmission))
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    private PilotTransmission DequeueAt(int targetIndex)
    {
        PilotTransmission? result = null;
        int originalCount = _pending.Count;
        for (int i = 0; i < originalCount; i++)
        {
            PilotTransmission item = _pending.Dequeue();
            if (i == targetIndex)
            {
                result = item;
            }
            else
            {
                _pending.Enqueue(item);
            }
        }

        return result ?? throw new InvalidOperationException("Frequency queue index was invalid");
    }

    /// <summary>
    /// The estimated airtime of a spoken (TTS-form) text: a quarter second per word, at least one second. The one
    /// estimate behind the airtime gate and the duration of every transmission recorded on the <see cref="ActivityMeter"/>; a
    /// transmission migrated from a V38 snapshot carries <see cref="Simulation.Snapshots.SnapshotSchemaMigrator.LegacyTransmissionSeconds"/> instead.
    /// </summary>
    public static double EstimateAirtimeSeconds(string text)
    {
        int words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
        return Math.Max(MinimumAirtimeSeconds, words * SecondsPerWord);
    }
}

/// <summary>Which gate an exchange holds: a controller instruction's awaited read-back, or the controller's answer to a call.</summary>
internal enum ExchangePhase
{
    AwaitingReadback,
    AwaitingResponse,
}

/// <summary>
/// One exchange on the frequency: its gate, who holds it, the second its timeout counts from, and what the gate needs —
/// the awaited read-back's transmission, or whether the pilot's call was an initial check-in. A response exchange released
/// by acknowledgement or timeout keeps its entry with no callsign, so its since-time stays snapshotted as it was.
/// </summary>
internal sealed record ExchangeState
{
    private ExchangeState(ExchangePhase phase, string? heldByCallsign, double sinceSeconds, PilotTransmission? transmission, bool isCheckIn)
    {
        Phase = phase;
        HeldByCallsign = heldByCallsign;
        SinceSeconds = sinceSeconds;
        AwaitedTransmission = transmission;
        IsCheckIn = isCheckIn;
    }

    public ExchangePhase Phase { get; }
    public string? HeldByCallsign { get; }
    public double SinceSeconds { get; }
    public bool IsCheckIn { get; }
    private PilotTransmission? AwaitedTransmission { get; }

    /// <summary>The awaited read-back's transmission; every <see cref="ExchangePhase.AwaitingReadback"/> exchange carries one.</summary>
    public PilotTransmission ReadbackTransmission =>
        AwaitedTransmission ?? throw new InvalidOperationException("Only an awaited-read-back exchange carries a transmission");

    /// <summary>The only way to build an awaited-read-back exchange, so it always carries its transmission.</summary>
    public static ExchangeState Readback(PilotTransmission transmission, double sinceSeconds) =>
        new(ExchangePhase.AwaitingReadback, transmission.Callsign, sinceSeconds, transmission, isCheckIn: false);

    /// <summary>Builds an awaiting-response exchange, held while <paramref name="callsign"/> is non-null.</summary>
    public static ExchangeState Response(string? callsign, double sinceSeconds, bool isCheckIn) =>
        new(ExchangePhase.AwaitingResponse, callsign, sinceSeconds, transmission: null, isCheckIn);
}

internal static partial class FrequencyStateLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Controller acknowledged {Callsign}; releasing awaiting-controller-response gate")]
    internal static partial void ControllerAcknowledgedReleasingAwaitingControllerResponse(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Callsign} left the frequency; releasing awaiting-controller-response gate")]
    internal static partial void AircraftLeftReleasingAwaitingControllerResponse(this ILogger logger, string callsign);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Awaiting controller response from {Callsign} ({Kind} ends at t={EndSeconds:F1}s, airtime={Airtime:F1}s); "
            + "other-pilot proactive/report transmissions held until response or {Timeout}s of silence"
    )]
    internal static partial void AwaitingControllerResponseFromEndsAt(
        this ILogger logger,
        string callsign,
        PilotTransmissionKind kind,
        double endSeconds,
        double airtime,
        double timeout
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Snapshot awaited read-back index {Index} is outside the restored queue ({Count} lines); dropping it"
    )]
    internal static partial void SnapshotAwaitedReadBackIndexIs(this ILogger logger, int index, int count);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Awaited controller response to {Callsign} timed out after {Waited:F1}s; releasing frequency to FIFO"
    )]
    internal static partial void AwaitedControllerResponseToTimedOut(this ILogger logger, string callsign, double waited);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Holding frequency for controller response to {Callsign} ({Waited:F1}s waited); {Count} other-pilot transmissions queued"
    )]
    internal static partial void HoldingFrequencyForControllerResponseTo(this ILogger logger, string callsign, double waited, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "{ButtIn} butts in {Waited:F1}s after {Callsign}'s unanswered check-in")]
    internal static partial void ButtsInSAfterSUnanswered(this ILogger logger, string buttIn, double waited, string? callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Holding frequency for {Callsign} readback ({Waited:F1}s waited); {Count} other transmissions queued"
    )]
    internal static partial void HoldingFrequencyForReadbackSWaited(this ILogger logger, string callsign, double waited, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Awaited readback from {Callsign} timed out after {Waited:F1}s; releasing frequency to FIFO")]
    internal static partial void AwaitedReadbackFromTimedOutAfter(this ILogger logger, string callsign, double waited);
}
