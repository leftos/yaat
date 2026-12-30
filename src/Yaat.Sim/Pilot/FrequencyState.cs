using Microsoft.Extensions.Logging;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Pilot;

public sealed partial class FrequencyState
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

    /// <summary>
    /// After a garble, the second the first re-call comes due: until then, or until a controller transmission, every other
    /// pilot's own call waits too, having heard the squeal (AIM 4-2-2.a, listen before calling). Null with no garble held.
    /// </summary>
    private double? _garbleHoldUntilSeconds;

    /// <summary>
    /// Whether the controller has answered a garble (a say again or a stand by to the blocked pilots): every other pilot's
    /// own call then waits until no re-call is left on the frequency, however far the answer moved the re-calls, and then
    /// for the normal gap (AIM 4-2-2.a, d). A later controller transmission does not end it; a new garble keeps it.
    /// </summary>
    private bool _holdUntilRecallsAired;

    /// <summary>
    /// The pilot the controller told to stand by, unaddressed, with nothing blocked, and the second until which that pilot's
    /// own calls wait; null with none held. Only one pilot is held at a time: a new stand by replaces it.
    /// </summary>
    private CallerStandBy? _callerStandBy;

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
    public void RemoveRepeatsFrom(string callsign) => RemoveWhere(t => t.IsRepeat && IsFrom(t, callsign));

    /// <summary>
    /// Drops the re-calls (<see cref="PilotTransmission.IsRecall"/>) <paramref name="drop"/> matches: the controller spoke
    /// to a blocked check-in, or the pilot left the frequency or the world, before it called again. Returns the dropped
    /// re-calls in queue order; <paramref name="drop"/> runs once per waiting re-call. Allocates nothing while no re-call is
    /// waiting.
    /// </summary>
    public IReadOnlyList<PilotTransmission> RemoveRecallsWhere(Func<PilotTransmission, bool> drop)
    {
        if (!HasRecalls)
        {
            return [];
        }

        PilotTransmission[] removed = [.. _pending.Where(t => t.IsRecall && drop(t))];
        if (removed.Length > 0)
        {
            RemoveWhere(t => removed.Any(r => ReferenceEquals(r, t)));
        }

        return removed;
    }

    /// <summary>Whether any re-call (<see cref="PilotTransmission.IsRecall"/>) is waiting on this frequency.</summary>
    public bool HasRecalls
    {
        get
        {
            foreach (PilotTransmission transmission in _pending)
            {
                if (transmission.IsRecall)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The callsigns with a re-call waiting on this frequency, in queue order.</summary>
    internal IEnumerable<string> RecallCallsigns => _pending.Where(t => t.IsRecall).Select(t => t.Callsign);

    /// <summary>
    /// Ends the hold a garble put on the other pilots' calls: the controller has spoken on this frequency, so the pilots
    /// no longer wait for the blocked ones to call again.
    /// </summary>
    public void ReleaseGarbleHold() => _garbleHoldUntilSeconds = null;

    /// <summary>
    /// Moves the waiting re-calls the controller has just answered: <paramref name="callsign"/>'s alone, or every one when
    /// it is null. A say again lets each pilot call again 1-4 s after <paramref name="elapsedSeconds"/>, a stand by holds
    /// it 20-30 s, each on its own seeded draw (<see cref="SpokenFormDraws"/>), replacing whatever second it had. When any
    /// re-call moved, the other pilots' own calls wait until every re-call has aired. The queue keeps its order, and every
    /// line that is not a moved re-call stays the very object it was, so awaited read-backs still match by reference.
    /// </summary>
    /// <param name="callsign">The blocked pilot answered, or null for every blocked pilot.</param>
    /// <param name="answer">The controller's answer.</param>
    /// <param name="elapsedSeconds">The second the controller's answer ended.</param>
    /// <param name="rngSeed">The scenario seed.</param>
    /// <returns>The callsigns whose re-call moved, in queue order.</returns>
    public IReadOnlyList<string> AnswerRecalls(string? callsign, BlockedCallAnswer answer, double elapsedSeconds, int rngSeed)
    {
        List<string> moved = [];
        if (!HasRecalls)
        {
            return moved;
        }

        int answerSecond = (int)Math.Floor(elapsedSeconds);
        PilotTransmission[] lines = [.. _pending];
        _pending.Clear();
        foreach (PilotTransmission line in lines)
        {
            if (!line.IsRecall || ((callsign is not null) && !IsFrom(line, callsign)))
            {
                _pending.Enqueue(line);
                continue;
            }

            double recallAt = elapsedSeconds + AnswerDelay(line.Callsign, answer, answerSecond, rngSeed);
            _pending.Enqueue(line with { EarliestKeySeconds = recallAt });
            moved.Add(line.Callsign);
            Log.RecallAnswered(line.Callsign, answer, recallAt);
        }

        _holdUntilRecallsAired |= moved.Count > 0;
        return moved;
    }

    /// <summary>
    /// Holds <paramref name="callsign"/>'s own calls (call-ups, requests, reports; never a read-back, a repeat or a
    /// re-call) for a seeded 20-30 s after <paramref name="elapsedSeconds"/>: the controller told that pilot, unaddressed,
    /// to stand by. Every other pilot may still call.
    /// </summary>
    /// <param name="callsign">The pilot told to stand by.</param>
    /// <param name="elapsedSeconds">The second the controller's stand by ended.</param>
    /// <param name="rngSeed">The scenario seed.</param>
    public void StandByCaller(string callsign, double elapsedSeconds, int rngSeed)
    {
        double untilSeconds = elapsedSeconds + SpokenFormDraws.DrawStandByHoldSeconds(callsign, (int)Math.Floor(elapsedSeconds), rngSeed);
        _callerStandBy = new CallerStandBy(callsign, untilSeconds);
        Log.CallerStandingBy(callsign, untilSeconds);
    }

    /// <summary>The seeded wait <paramref name="answer"/> puts on <paramref name="callsign"/>'s re-call.</summary>
    private static double AnswerDelay(string callsign, BlockedCallAnswer answer, int answerSecond, int rngSeed) =>
        answer switch
        {
            BlockedCallAnswer.SayAgain => SpokenFormDraws.DrawRecallReleaseSeconds(callsign, answerSecond, rngSeed),
            BlockedCallAnswer.StandBy => SpokenFormDraws.DrawStandByHoldSeconds(callsign, answerSecond, rngSeed),
            _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, "Unknown answer to a blocked call."),
        };

    private static bool IsFrom(PilotTransmission transmission, string callsign) =>
        string.Equals(transmission.Callsign, callsign, StringComparison.OrdinalIgnoreCase);

    /// <summary>Drops every queued line <paramref name="drop"/> matches, keeping the rest in order.</summary>
    private void RemoveWhere(Func<PilotTransmission, bool> drop)
    {
        if (!_pending.Any(drop))
        {
            return;
        }

        PilotTransmission[] keep = [.. _pending.Where(t => !drop(t))];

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
        IReadOnlyList<PilotTransmission> lines = DequeueReady(elapsedSeconds, rngSeed, RadioCollisionSettings.Off);
        return (lines.Count == 0) ? null : lines[0];
    }

    /// <summary>
    /// The lines that go on the air at <paramref name="elapsedSeconds"/>: none while the frequency is busy or every
    /// waiting line is held, one line keyed cleanly, or, with <paramref name="collisions"/> on, two lines that keyed
    /// together and garbled (<see cref="PilotTransmission.IsGarbled"/>). A garbled pair arms no gate, holds the frequency
    /// for the longer airtime, and goes back on the queue as two re-calls, each keying no earlier than its own seeded
    /// second (<see cref="PilotTransmission.EarliestKeySeconds"/>).
    /// </summary>
    public IReadOnlyList<PilotTransmission> DequeueReady(double elapsedSeconds, int rngSeed, RadioCollisionSettings collisions)
    {
        ActivityMeter.Trim(elapsedSeconds);
        ExpireHolds(elapsedSeconds);

        if ((_pending.Count == 0) || (elapsedSeconds < _nextAvailableAtSeconds))
        {
            return [];
        }

        ReadySelection selection = SelectReady(elapsedSeconds, rngSeed, collisions);
        if (selection.First < 0)
        {
            return [];
        }

        if (selection.Second >= 0)
        {
            return Garble(selection, elapsedSeconds, rngSeed, collisions.FrequencyKey);
        }

        return [AirClean(selection.First, elapsedSeconds)];
    }

    /// <summary>
    /// Ends the garble hold once its second has come, and the answered-garble hold once no re-call is left to air.
    /// </summary>
    private void ExpireHolds(double elapsedSeconds)
    {
        if ((_garbleHoldUntilSeconds is { } holdUntil) && (elapsedSeconds >= holdUntil))
        {
            _garbleHoldUntilSeconds = null;
        }

        if (_holdUntilRecallsAired && !HasRecalls)
        {
            _holdUntilRecallsAired = false;
        }

        if ((_callerStandBy is { } standBy) && (elapsedSeconds >= standBy.UntilSeconds))
        {
            _callerStandBy = null;
        }
    }

    /// <summary>Dequeues the line at <paramref name="index"/> and keys it cleanly: it satisfies or arms its gate.</summary>
    private PilotTransmission AirClean(int index, double elapsedSeconds)
    {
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

    /// <summary>
    /// Keys the selected pair together: both leave the queue garbled, neither consumes or arms a gate, the frequency is
    /// busy for the longer airtime (one interval on the meter), and each is re-queued at the head, in queue order, as a
    /// re-call that keys no earlier than the end of that airtime plus its pilot's seeded wait.
    /// </summary>
    private IReadOnlyList<PilotTransmission> Garble(ReadySelection selection, double elapsedSeconds, int rngSeed, string frequencyKey)
    {
        PilotTransmission second = DequeueAt(selection.Second);
        PilotTransmission first = DequeueAt(selection.First);
        double busySeconds = Math.Max(EstimateAirtimeSeconds(first.SpeechText), EstimateAirtimeSeconds(second.SpeechText));
        _nextAvailableAtSeconds = elapsedSeconds + busySeconds;
        ActivityMeter.Record(elapsedSeconds, Math.Max(first.CanonicalAirtimeSeconds, second.CanonicalAirtimeSeconds));
        FrequencyLoadBand band = ActivityMeter.PeekLoadBand(elapsedSeconds);

        int garbleSecond = (int)Math.Floor(elapsedSeconds);
        (PilotTransmission firstRecall, double firstRecallAt) = Recall(first, garbleSecond, rngSeed);
        (PilotTransmission secondRecall, double secondRecallAt) = Recall(second, garbleSecond, rngSeed);
        RequeueAtHead(firstRecall, secondRecall);
        _garbleHoldUntilSeconds = Math.Min(firstRecallAt, secondRecallAt);
        Log.CallBlocked(first.Callsign, first.Kind, second.Callsign, frequencyKey, firstRecallAt);
        Log.CallBlocked(second.Callsign, second.Kind, first.Callsign, frequencyKey, secondRecallAt);

        return [first with { LoadBand = band, IsGarbled = true }, second with { LoadBand = band, IsGarbled = true }];
    }

    /// <summary>
    /// The same words, re-queued to key no earlier than the garbled airtime's end plus the pilot's seeded wait, and that
    /// second.
    /// </summary>
    private (PilotTransmission Recall, double At) Recall(PilotTransmission garbled, int garbleSecond, int rngSeed)
    {
        double at = _nextAvailableAtSeconds + SpokenFormDraws.DrawRecallDelaySeconds(garbled.Callsign, garbleSecond, rngSeed);
        return (garbled with { EarliestKeySeconds = at }, at);
    }

    /// <summary>Puts <paramref name="first"/> then <paramref name="second"/> ahead of every line still queued.</summary>
    private void RequeueAtHead(PilotTransmission first, PilotTransmission second)
    {
        PilotTransmission[] rest = [.. _pending];
        _pending.Clear();
        _pending.Enqueue(first);
        _pending.Enqueue(second);
        foreach (PilotTransmission transmission in rest)
        {
            _pending.Enqueue(transmission);
        }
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
        _garbleHoldUntilSeconds = null;
        _holdUntilRecallsAired = false;
        _callerStandBy = null;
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
            GarbleHoldUntilSeconds = _garbleHoldUntilSeconds,
            HoldUntilRecallsAired = _holdUntilRecallsAired,
            StandByCallsign = _callerStandBy?.Callsign,
            StandByUntilSeconds = _callerStandBy?.UntilSeconds,
        };
    }

    /// <summary>Whether a garble hold or an answered-garble hold keeps the other pilots' calls back.</summary>
    private bool HasHold => (_garbleHoldUntilSeconds is not null) || _holdUntilRecallsAired;

    /// <summary>Whether any hold, the garble holds or a stood-by pilot's, is worth writing.</summary>
    private bool HasHeldState => HasHold || (_callerStandBy is not null);

    /// <summary>Whether no queue line, queued awaited read-back, next-free second or exchange field is worth writing.</summary>
    private bool HasNoPersistedState(int awaitedCount)
    {
        if ((_pending.Count > 0) || (awaitedCount > 0) || (_nextAvailableAtSeconds != 0) || HasHeldState)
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
        _garbleHoldUntilSeconds = null;
        _holdUntilRecallsAired = false;
        _callerStandBy = null;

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
        _garbleHoldUntilSeconds = dto.GarbleHoldUntilSeconds;
        _holdUntilRecallsAired = dto.HoldUntilRecallsAired;
        _callerStandBy = RestoredStandBy(dto);
        AddRestoredControllerResponse(dto);
    }

    /// <summary>The stood-by pilot a snapshot carries, or null when it carries none.</summary>
    private static CallerStandBy? RestoredStandBy(FrequencyStateDto dto) =>
        ((dto.StandByCallsign is { } callsign) && (dto.StandByUntilSeconds is { } untilSeconds)) ? new CallerStandBy(callsign, untilSeconds) : null;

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

    private ReadySelection SelectReady(double elapsedSeconds, int rngSeed, RadioCollisionSettings collisions)
    {
        if (AwaitedReadbackIndex(elapsedSeconds) is int awaitedIndex)
        {
            return ReadySelection.Single(awaitedIndex);
        }

        int responseIndex = ResponseIndex();
        if ((responseIndex >= 0) && (_exchanges[responseIndex].HeldByCallsign is { Length: > 0 } awaitingCallsign))
        {
            return ControllerResponseGateSelection(responseIndex, awaitingCallsign, elapsedSeconds, rngSeed, collisions);
        }

        return FreeFrequencySelection(elapsedSeconds, rngSeed, collisions);
    }

    /// <summary>
    /// The selection on a frequency no exchange holds: the first line due to key, or, with collisions on and that line an
    /// eligible call, it and the next eligible due call from another pilot when the seeded draw says both keyed.
    /// </summary>
    private ReadySelection FreeFrequencySelection(double elapsedSeconds, int rngSeed, RadioCollisionSettings collisions)
    {
        int first = FirstDueIndex(elapsedSeconds);
        if ((first < 0) || !collisions.Enabled)
        {
            return ReadySelection.Single(first);
        }

        PilotTransmission head = _pending.ElementAt(first);
        if (!IsCollisionEligible(head))
        {
            return ReadySelection.Single(first);
        }

        (int second, int waitingCalls) = SecondEligibleCaller(head, first, elapsedSeconds);
        if (second < 0)
        {
            return ReadySelection.Single(first);
        }

        PilotTransmission other = _pending.ElementAt(second);
        int freeSecond = (int)Math.Floor(_nextAvailableAtSeconds);
        string pairKey = $"{collisions.FrequencyKey}|{head.Callsign}|{other.Callsign}";
        bool collide = SpokenFormDraws.DrawCollision(pairKey, freeSecond, rngSeed, waitingCalls);
        return collide ? new ReadySelection(first, second) : ReadySelection.Single(first);
    }

    /// <summary>
    /// The queue index of the first eligible due call after <paramref name="firstIndex"/> from a pilot other than
    /// <paramref name="head"/>'s, or -1, and the number of eligible due calls on the frequency, one per pilot.
    /// </summary>
    private (int Index, int WaitingCalls) SecondEligibleCaller(PilotTransmission head, int firstIndex, double elapsedSeconds)
    {
        HashSet<string> callers = new(StringComparer.OrdinalIgnoreCase) { head.Callsign };
        int second = -1;
        int index = 0;
        foreach (PilotTransmission transmission in _pending)
        {
            if (
                (index > firstIndex)
                && IsCollisionEligible(transmission)
                && CanKey(transmission, elapsedSeconds)
                && callers.Add(transmission.Callsign)
            )
            {
                second = (second < 0) ? index : second;
            }

            index++;
        }

        return (second, callers.Count);
    }

    /// <summary>
    /// Whether <paramref name="transmission"/> is a pilot's own call that can collide: a call-up, check-in, request,
    /// report or ready call. A read-back, a say-again repeat and a SAY read-back never do.
    /// </summary>
    private static bool IsCollisionEligible(PilotTransmission transmission) =>
        (transmission.Kind is PilotTransmissionKind.Proactive or PilotTransmissionKind.Report) && !transmission.IsRepeat;

    /// <summary>
    /// Whether <paramref name="transmission"/> may key at <paramref name="elapsedSeconds"/>: it is due, no garble hold
    /// keeps it back, and its pilot has no earlier re-call still waiting.
    /// </summary>
    private bool CanKey(PilotTransmission transmission, double elapsedSeconds) =>
        IsDue(transmission, elapsedSeconds)
        && !IsHeldByGarble(transmission)
        && !IsHeldByStandBy(transmission)
        && !IsBehindOwnRecall(transmission, elapsedSeconds);

    /// <summary>
    /// Whether an unaddressed stand by keeps <paramref name="transmission"/> back: the stood-by pilot's own call, not a
    /// re-call or a repeat.
    /// </summary>
    private bool IsHeldByStandBy(PilotTransmission transmission) =>
        (_callerStandBy is { } standBy)
        && IsFrom(transmission, standBy.Callsign)
        && !transmission.IsRecall
        && !transmission.IsRepeat
        && (transmission.Kind is PilotTransmissionKind.Proactive or PilotTransmissionKind.Report);

    /// <summary>
    /// Whether a garble hold, or the hold of a garble the controller answered, keeps <paramref name="transmission"/> back: a
    /// pilot's own call (call-up, request, report) that is not a re-call. A read-back answers the controller and a re-call
    /// keys on its own second.
    /// </summary>
    private bool IsHeldByGarble(PilotTransmission transmission) =>
        HasHold && !transmission.IsRecall && (transmission.Kind is PilotTransmissionKind.Proactive or PilotTransmissionKind.Report);

    /// <summary>
    /// Whether <paramref name="transmission"/>'s pilot has a re-call still waiting for its second: the pilot's newer call
    /// waits behind it. A read-back is exempt: it answers the controller, who spoke to the pilot meanwhile.
    /// </summary>
    private bool IsBehindOwnRecall(PilotTransmission transmission, double elapsedSeconds)
    {
        if (transmission.IsRecall || (transmission.Kind is PilotTransmissionKind.Readback or PilotTransmissionKind.SayReadback))
        {
            return false;
        }

        foreach (PilotTransmission pending in _pending)
        {
            if (pending.IsRecall && IsFrom(pending, transmission.Callsign) && !IsDue(pending, elapsedSeconds))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="transmission"/> has reached its earliest key second; a line with none is always due.</summary>
    private static bool IsDue(PilotTransmission transmission, double elapsedSeconds) =>
        (transmission.EarliestKeySeconds is not { } earliest) || (elapsedSeconds >= earliest);

    /// <summary>The queue index of the first line due to key, or -1 while every line is a re-call still waiting.</summary>
    private int FirstDueIndex(double elapsedSeconds)
    {
        int index = 0;
        foreach (PilotTransmission transmission in _pending)
        {
            if (CanKey(transmission, elapsedSeconds))
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    /// <summary>
    /// The queue index the controller-response gate allows at <paramref name="elapsedSeconds"/>. Anything that is not
    /// another pilot's proactive/report call passes at once: the awaiting pilot can keep talking (follow-ups, additional
    /// requests), and read-backs are responses to controller-issued commands, not new requests. Only other-pilot
    /// proactive/report transmissions are held back, until the controller answers, a check-in butts in, or
    /// <see cref="AwaitedTimeoutSeconds"/> of silence fall through to FIFO.
    /// </summary>
    private ReadySelection ControllerResponseGateSelection(
        int responseIndex,
        string awaitingCallsign,
        double elapsedSeconds,
        int rngSeed,
        RadioCollisionSettings collisions
    )
    {
        int index = 0;
        foreach (PilotTransmission transmission in _pending)
        {
            if (CanKey(transmission, elapsedSeconds) && !IsOtherPilotCall(transmission, awaitingCallsign))
            {
                return ReadySelection.Single(index);
            }

            index++;
        }

        ExchangeState response = _exchanges[responseIndex];
        double waitedSeconds = elapsedSeconds - response.SinceSeconds;
        if (waitedSeconds >= AwaitedTimeoutSeconds)
        {
            Log.AwaitedControllerResponseToTimedOut(awaitingCallsign, waitedSeconds);
            _exchanges[responseIndex] = ExchangeState.Response(null, response.SinceSeconds, false);
            return FreeFrequencySelection(elapsedSeconds, rngSeed, collisions);
        }

        ReadySelection buttIn = ButtInSelection(response, awaitingCallsign, elapsedSeconds, rngSeed, collisions.Enabled);
        if (buttIn.First >= 0)
        {
            return buttIn;
        }

        Log.HoldingFrequencyForControllerResponseTo(awaitingCallsign, waitedSeconds, _pending.Count);
        return ReadySelection.Single(-1);
    }

    /// <summary>Whether <paramref name="transmission"/> is another pilot's new request, the kind the gate holds back.</summary>
    private static bool IsOtherPilotCall(PilotTransmission transmission, string awaitingCallsign) =>
        transmission.Kind is PilotTransmissionKind.Proactive or PilotTransmissionKind.Report
        && !string.Equals(transmission.Callsign, awaitingCallsign, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The queue index of the first other-pilot initial-contact check-in whose seeded draw allows it to butt in behind the
    /// awaited check-in, or <c>-1</c> while the butt-in window is shut. The draws are made in queue order and keyed on the
    /// first call's end second, not the current tick, so a held call gets one answer that repeats until it speaks or the
    /// gate clears. With collisions on, a second winner from another pilot in the same window keys with the first, and
    /// the pair is selected to garble.
    /// </summary>
    private ReadySelection ButtInSelection(ExchangeState response, string awaitingCallsign, double elapsedSeconds, int rngSeed, bool collisions)
    {
        if (!ButtInWindowOpen(response, elapsedSeconds))
        {
            return ReadySelection.Single(-1);
        }

        int firstCallEndSecond = (int)Math.Floor(response.SinceSeconds);
        int first = ButtInWinnerIndex(firstCallEndSecond, elapsedSeconds, rngSeed, after: -1);
        if (first < 0)
        {
            return ReadySelection.Single(-1);
        }

        int second = collisions ? ButtInWinnerIndex(firstCallEndSecond, elapsedSeconds, rngSeed, after: first) : -1;
        if (second >= 0)
        {
            return new ReadySelection(first, second);
        }

        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.ButtsInSAfterSUnanswered(_pending.ElementAt(first).Callsign, elapsedSeconds - LastTransmissionEndSeconds(response), awaitingCallsign);
        }

        return ReadySelection.Single(first);
    }

    /// <summary>
    /// The queue index of the first due check-in after <paramref name="after"/> whose butt-in draw wins, from a pilot other
    /// than the one at <paramref name="after"/>, or -1.
    /// </summary>
    private int ButtInWinnerIndex(int firstCallEndSecond, double elapsedSeconds, int rngSeed, int after)
    {
        string? afterCallsign = (after >= 0) ? _pending.ElementAt(after).Callsign : null;
        int index = 0;
        foreach (PilotTransmission transmission in _pending)
        {
            if (
                (index > after)
                && CanKey(transmission, elapsedSeconds)
                && !((afterCallsign is not null) && IsFrom(transmission, afterCallsign))
                && IsButtingIn(transmission, firstCallEndSecond, rngSeed)
            )
            {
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

/// <summary>
/// What a dequeue selected: <see cref="First"/> alone, or with <see cref="Second"/> (non-negative) the pair that keyed together.
/// A negative <see cref="First"/> selects nothing.
/// </summary>
internal readonly record struct ReadySelection(int First, int Second)
{
    public static ReadySelection Single(int index) => new(index, -1);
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

/// <summary>The pilot an unaddressed stand by holds, and the second its hold ends.</summary>
internal readonly record struct CallerStandBy(string Callsign, double UntilSeconds);

/// <summary>The controller's answer to a blocked call (<see cref="FrequencyState.AnswerRecalls"/>).</summary>
public enum BlockedCallAnswer
{
    /// <summary>"Say again" (or "blocked"): the blocked pilot calls again 1-4 s later.</summary>
    SayAgain,

    /// <summary>"Stand by": the blocked pilot waits 20-30 s before calling again.</summary>
    StandBy,
}

internal static partial class FrequencyStateLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Controller answered {Callsign}'s blocked call ({Answer}); re-call no earlier than t={RecallAt:F1}s"
    )]
    internal static partial void RecallAnswered(this ILogger logger, string callsign, BlockedCallAnswer answer, double recallAt);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Controller told {Callsign} to stand by (unaddressed); its own calls wait until t={UntilSeconds:F1}s"
    )]
    internal static partial void CallerStandingBy(this ILogger logger, string callsign, double untilSeconds);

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

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "BLOCKED: {Callsign}'s {Kind} keyed with {Other}'s on frequency '{FrequencyKey}'; neither received, "
            + "re-calls no earlier than t={RecallAt:F1}s"
    )]
    internal static partial void CallBlocked(
        this ILogger logger,
        string callsign,
        PilotTransmissionKind kind,
        string other,
        string frequencyKey,
        double recallAt
    );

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
