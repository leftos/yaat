using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim;

public sealed class SimulationWorld
{
    private static readonly ILogger Log = SimLog.CreateLogger("SimulationWorld");

    private readonly Lock _lock = new();
    private readonly List<AircraftState> _aircraft = [];
    private readonly List<CompletedAircraftRecord> _completedAircraft = [];

    /// <summary>
    /// FIFO cap on <see cref="_completedAircraft"/>. Long training sessions (hundreds of
    /// arrivals/departures) would otherwise grow this list unbounded — it rides every
    /// <c>GetSessionReport</c> response (server-side 2 s and 5 s poll cadences) and the
    /// Aircraft tab DataGrid would grow monotonically. 500 entries covers a busy
    /// multi-hour session while keeping the per-poll DTO size sane.
    /// </summary>
    internal const int CompletedAircraftCapacity = 500;

    private int _completedExits;

    public SerializableRandom Rng { get; set; } = new SerializableRandom(0);

    /// <summary>
    /// Dedicated RNG for sampling per-command pilot-reaction delays (the command-run delay). Kept
    /// separate from <see cref="Rng"/> so reaction sampling never perturbs the shared RNG stream that
    /// drives replay-critical emergent events (spontaneous go-arounds, generator spawn timing).
    /// Live-only: replays reproduce the exact delay baked into the recorded command rather than
    /// re-sampling, so this RNG is never consumed during replay and is intentionally not snapshotted.
    /// </summary>
    public SerializableRandom ReactionDelayRng { get; set; } = new SerializableRandom(0);

    /// <summary>
    /// Dedicated RNG for sampling the immediate-release airborne spawn jitter (the <c>REL</c> command's
    /// spawn delay). Kept separate from <see cref="Rng"/> so command-time release sampling — which
    /// arrives async relative to the tick loop — never perturbs the shared RNG stream that drives
    /// replay-critical emergent events (generator spawn timing, go-around rolls). Live-only: replays
    /// reproduce the exact jitter baked into the recorded <c>REL</c> command rather than re-sampling, so
    /// this RNG is never consumed during replay and is intentionally not snapshotted.
    /// </summary>
    public SerializableRandom ReleaseJitterRng { get; set; } = new SerializableRandom(0);

    public WeatherProfile? Weather { get; set; }
    public AirportGroundLayout? GroundLayout { get; set; }

    /// <summary>
    /// The frequency key of the student's side and of a room's single frequency: an aircraft with no
    /// <see cref="AircraftState.TunedPosition"/> drains onto it (<see cref="FrequencyKeyFor"/>).
    /// </summary>
    public const string DefaultFrequencyKey = "";

    private readonly SortedDictionary<string, FrequencyState> _frequencies = new(StringComparer.OrdinalIgnoreCase)
    {
        [DefaultFrequencyKey] = new FrequencyState(),
    };

    /// <summary>
    /// One <see cref="FrequencyState"/> per position, keyed by <see cref="FrequencyKeyFor"/> and enumerated in key order, so
    /// every pass over the frequencies that feeds the sim runs in the same order on every host and replay.
    /// </summary>
    public IReadOnlyDictionary<string, FrequencyState> Frequencies => _frequencies;

    /// <summary>The frequency of <see cref="DefaultFrequencyKey"/>: the student's side, and the one frequency of a solo or RPO room.</summary>
    public FrequencyState DefaultFrequency => _frequencies[DefaultFrequencyKey];

    /// <summary>
    /// Student TCP. Handoff accepts to this position do not trigger ONHO conditions.
    /// Set from the scenario's <c>studentPositionId</c> → resolved <see cref="Tcp"/>.
    /// </summary>
    public Tcp? StudentTcp { get; set; }

    /// <summary>
    /// Cached scenario flag — set by <c>SimulationEngine</c> before each tick. Read by
    /// <see cref="FlightPhysics.Update(AircraftState, double, Func{string, AircraftState?}?, WeatherProfile?, bool, bool)"/>
    /// to route sim-initiated pilot transmissions.
    /// </summary>
    public bool SoloTrainingMode { get; set; }

    /// <summary>
    /// Cached scenario magnetic-model day (<see cref="Simulation.SimScenarioState.MagneticModelDateUtc"/>) — set by
    /// <c>SimulationEngine</c> before each tick; read by <see cref="FlightPhysics"/> for the per-aircraft declination refresh.
    /// </summary>
    public DateTime MagneticModelDateUtc { get; set; } = MagneticDeclination.EvaluationDateUtc;

    /// <summary>
    /// Cached scenario turn model (<see cref="Simulation.SimScenarioState.TurnModel"/>) — set by <c>SimulationEngine</c>
    /// before each tick; read by <see cref="FlightPhysics"/> for the heading integration.
    /// </summary>
    public TurnModel TurnModel { get; set; }

    /// <summary>
    /// Cached 14 CFR 91.117(b) cylinders of the scenario's Class C and towered airports — set by <c>SimulationEngine</c>
    /// before each tick; read by <see cref="FlightPhysics"/> for the regulatory speed cap.
    /// </summary>
    public TerminalSpeedCylinders SpeedCylinders { get; set; } = TerminalSpeedCylinders.Empty;

    /// <summary>
    /// Cached scenario flag — set by <c>SimulationEngine</c> before each tick. When true (and
    /// <see cref="SoloTrainingMode"/> is false), sim-initiated pilot transmissions are routed
    /// to <c>PendingPilotSpeech</c> instead of <c>PendingWarnings</c>.
    /// </summary>
    public bool RpoShowPilotSpeech { get; set; }

    /// <summary>A world whose push plans are kept in <paramref name="pushPlans"/>.</summary>
    /// <param name="pushPlans">The push-plan store: a server room's own, shared by every engine the room builds; else a fresh one.</param>
    public SimulationWorld(PushPlanStore pushPlans)
    {
        ArgumentNullException.ThrowIfNull(pushPlans);
        PushPlans = pushPlans;
    }

    /// <summary>
    /// The push plans of the push-back stands the world's jets and turboprops are parked on, made off the sim tick and
    /// read by the AI's push rule. A derived cache keyed on the layout and never snapshotted. It lives as long as its
    /// owner: a server room's store outlives every engine the room builds (a restart, rewind, recording load or
    /// checkpoint restore reads the plans the load made); a world built without a room has its own.
    /// </summary>
    public PushPlanStore PushPlans { get; }

    public void AddAircraft(AircraftState aircraft)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(aircraft.Cid))
            {
                aircraft.Cid = GenerateUniqueCid();
            }

            // Replacement-safe: drop any pre-existing entry with the same callsign before
            // appending. A user-typed VP/DA creates an unsupported-ghost AircraftState; if a
            // scenario delayed-spawn / generator / ADD-spawn later arrives with the same
            // callsign, the appended duplicate makes the 1Hz broadcast pump two DTOs per tick
            // and the client AircraftList flickers between them. Replace policy: spawning
            // aircraft wins, ghost (and any user-typed FP/scratchpads/track ownership) is
            // discarded. Warn so unintentional collisions surface in logs.
            foreach (AircraftState existing in _aircraft)
            {
                if (string.Equals(existing.Callsign, aircraft.Callsign, StringComparison.OrdinalIgnoreCase))
                {
                    CountCompletedExit(existing);
                }
            }

            int removed = _aircraft.RemoveAll(a => string.Equals(a.Callsign, aircraft.Callsign, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                Log.AddAircraftReplacedPreExistingEntryEntries(aircraft.Callsign, removed);
                // The replaced entry's exchanges can never complete either; release them instead of holding a frequency.
                ReleaseDepartedAircraft(aircraft.Callsign);
            }

            // Same-callsign respawn after a removal: drop any stale completed record so the
            // M12.4 Aircraft tab shows only the live aircraft. The aggregator dedupe
            // (live wins) handles this while the new aircraft is in-world, but when this
            // run later completes and gets removed, both records would resurface without
            // this purge. Mirror policy: live spawn wins over a stale completion record.
            _completedAircraft.RemoveAll(r => string.Equals(r.Callsign, aircraft.Callsign, StringComparison.OrdinalIgnoreCase));

            _aircraft.Add(aircraft);
        }
    }

    public void RemoveAircraft(string callsign)
    {
        lock (_lock)
        {
            for (int i = _aircraft.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(_aircraft[i].Callsign, callsign, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AircraftState ac = _aircraft[i];
                CountCompletedExit(ac);
                // Canonical "is this completed?" check matches the rest of the codebase
                // (StampHandoffCompletion, TickTouchdown). CompletedAtSeconds is set
                // alongside CompletionReason today; keying off the reason guards against
                // a future write path that sets one without the other.
                if (ac.CompletionReason != CompletionReason.Active)
                {
                    _completedAircraft.Add(
                        new CompletedAircraftRecord(
                            ac.Callsign,
                            ac.AircraftType,
                            ac.Cid,
                            string.IsNullOrEmpty(ac.FlightPlan.Departure) ? null : ac.FlightPlan.Departure,
                            string.IsNullOrEmpty(ac.FlightPlan.Destination) ? null : ac.FlightPlan.Destination,
                            ac.SpawnedAtSeconds,
                            ac.CompletedAtSeconds ?? 0,
                            ac.CompletionReason,
                            ac.CompletionDetail
                        )
                    );
                    if (_completedAircraft.Count > CompletedAircraftCapacity)
                    {
                        _completedAircraft.RemoveRange(0, _completedAircraft.Count - CompletedAircraftCapacity);
                    }
                }

                _aircraft.RemoveAt(i);
                // Its exchanges can never complete now; release them instead of holding a frequency for them.
                ReleaseDepartedAircraft(ac.Callsign);
            }
        }
    }

    /// <summary>Aircraft that left the world with a completion other than Dropped, since the last Clear.</summary>
    /// <remarks>
    /// Counted as each aircraft leaves (a removal, or a same-callsign replacement in <see cref="AddAircraft"/>), so,
    /// unlike <see cref="GetCompletedAircraft"/>, it has no cap and no same-callsign purge. Not snapshotted.
    /// </remarks>
    public int CompletedExitCount
    {
        get
        {
            lock (_lock)
            {
                return _completedExits;
            }
        }
    }

    /// <summary>Must be called under _lock.</summary>
    private void CountCompletedExit(AircraftState ac)
    {
        if (ac.CompletionReason is not (CompletionReason.Active or CompletionReason.Dropped))
        {
            _completedExits++;
        }
    }

    /// <summary>
    /// Snapshot of aircraft that have left the active set with a recorded completion stamp.
    /// Used by <c>SoloTrainingEvaluator</c> to keep the M12.4 debrief tab populated after
    /// landings, handoffs, or deletes drop the aircraft from <c>SimulationWorld</c>.
    /// </summary>
    public IReadOnlyList<CompletedAircraftRecord> GetCompletedAircraft()
    {
        lock (_lock)
        {
            return [.. _completedAircraft];
        }
    }

    /// <summary>
    /// Re-evaluates implicit RunwayCrossing hold-shorts on every aircraft's active
    /// taxi route, and on a route a TAXI on the landing rollout stored behind the exit
    /// (<see cref="PhaseList.TaxiRoute"/>), against the supplied auto-cross mode and the active runways of the airport
    /// whose layout each aircraft is on. Called by the server when the controller changes the mode mid-session, by the
    /// engine's replay applier when a recorded change is replayed, and by <c>ARWY</c> under
    /// <see cref="AutoCrossRunwayMode.InactiveOnly"/>. Under that mode an aircraft whose airport is unknown (no layout and no
    /// stored <see cref="AircraftGroundOps.LayoutAirportId"/>) keeps its routes as they are. An aircraft already holding in
    /// <see cref="Yaat.Sim.Phases.Ground.HoldingShortPhase"/> at a crossing bar the mode clears crosses; a follower's does so itself.
    /// </summary>
    public void ApplyAutoCrossToActiveTaxiRoutes(AutoCrossRunwayMode mode, ActiveRunways activeRunways)
    {
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                string? airportId = ac.Ground.LayoutAirportId;
                if ((airportId is null) && (mode == AutoCrossRunwayMode.InactiveOnly))
                {
                    // Which runways are active here is unknown, so no crossing on this aircraft's routes can be told inactive.
                    continue;
                }

                IReadOnlyList<ActiveRunway> activeAtAirport = (airportId is null) ? [] : activeRunways.For(airportId);
                if (ac.Ground.AssignedTaxiRoute is { } route)
                {
                    TaxiRouteAutoCross.Apply(route, mode, activeAtAirport);
                    (ac.Phases?.CurrentPhase as Phases.Ground.HoldingShortPhase)?.ReleaseIfAutoCrossed(ac, route, activeRunways);
                }

                if (ac.Phases?.TaxiRoute is { } stored)
                {
                    TaxiRouteAutoCross.Apply(stored, mode, activeAtAirport);
                }
            }
        }
    }

    public List<AircraftState> GetSnapshot()
    {
        lock (_lock)
        {
            return [.. _aircraft];
        }
    }

    /// <summary>
    /// Look up an aircraft by callsign (case-insensitive). Used by phases that
    /// need to resolve a follow target — e.g. <see cref="Phases.Pattern.VfrFollowPhase"/>
    /// and <see cref="Phases.AirborneFollowHelper"/>. The lock is reentrant, so
    /// this is safe to call from inside <see cref="Tick(double, Action{AircraftState, double}?)"/>.
    /// </summary>
    public AircraftState? FindAircraft(string callsign)
    {
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                if (string.Equals(ac.Callsign, callsign, StringComparison.OrdinalIgnoreCase))
                {
                    return ac;
                }
            }
            return null;
        }
    }

    public void Tick(double deltaSeconds, double simTimeSeconds) => Tick(deltaSeconds, simTimeSeconds, preTick: null, timingCallback: null);

    public void Tick(double deltaSeconds, double simTimeSeconds, Action<AircraftState, double>? preTick) =>
        Tick(deltaSeconds, simTimeSeconds, preTick, timingCallback: null);

    /// <summary>
    /// Tick with optional timing instrumentation. <paramref name="timingCallback"/>
    /// is invoked with (bucketName, elapsedMs) for each timed section. Used by
    /// <see cref="Yaat.Sim.Simulation.SimulationEngine"/> test diagnostics to
    /// break down per-tick cost. Overhead is ~1µs per bucket when the callback
    /// is null-checked (the Stopwatch allocations are skipped in that path).
    /// </summary>
    public void Tick(double deltaSeconds, double simTimeSeconds, Action<AircraftState, double>? preTick, Action<string, double>? timingCallback)
    {
        lock (_lock)
        {
            AircraftState? Lookup(string callsign)
            {
                foreach (AircraftState a in _aircraft)
                {
                    if (string.Equals(a.Callsign, callsign, StringComparison.OrdinalIgnoreCase))
                    {
                        return a;
                    }
                }

                return null;
            }

            Stopwatch? sw = timingCallback is not null ? new Stopwatch() : null;

            sw?.Restart();
            GroundConflictDetector.ApplySpeedLimits(_aircraft, GroundLayout, deltaSeconds);
            if (sw is not null)
            {
                sw.Stop();
                timingCallback!("World.GroundConflict", sw.Elapsed.TotalMilliseconds);
            }

            WeatherProfile? weather = Weather;
            Tcp? studentTcp = StudentTcp;
            var physicsOptions = new PhysicsTickOptions(SoloTrainingMode, RpoShowPilotSpeech, MagneticModelDateUtc, TurnModel, SpeedCylinders);
            foreach (AircraftState ac in _aircraft)
            {
                // Student TCP accepts don't trigger ONHO conditions
                if (ac.Track.HandoffAccepted && studentTcp is not null && ac.Track.Owner?.IsTcp(studentTcp) == true)
                {
                    ac.Track.HandoffAccepted = false;
                }

                if (ac.IsShadow)
                {
                    LiveTraffic.LiveTrafficKinematics.Advance(ac, deltaSeconds, weather, simTimeSeconds, MagneticModelDateUtc);
                    LatchAirborne(ac);
                    continue;
                }

                preTick?.Invoke(ac, deltaSeconds);

                if (timingCallback is not null)
                {
                    var acSw = Stopwatch.StartNew();
                    bool onGround = ac.IsOnGround;
                    FlightPhysics.Update(ac, deltaSeconds, Lookup, weather, simTimeSeconds, physicsOptions);
                    acSw.Stop();
                    timingCallback(onGround ? "World.Physics.Ground" : "World.Physics.Air", acSw.Elapsed.TotalMilliseconds);
                }
                else
                {
                    FlightPhysics.Update(ac, deltaSeconds, Lookup, weather, simTimeSeconds, physicsOptions);
                }

                LatchAirborne(ac);
            }
        }
    }

    /// <summary>
    /// The airborne latch decides <c>FlightPlanStatus.Proposed</c> vs <c>Active</c> in the CRC projection,
    /// so it runs for shadows too — otherwise a live overflight would sit in the TAB list as a proposed plan.
    /// </summary>
    private static void LatchAirborne(AircraftState ac)
    {
        if (!ac.IsOnGround)
        {
            ac.HasBeenAirborne = true;
        }
    }

    public List<(string Callsign, string Warning)> DrainAllWarnings()
    {
        var result = new List<(string, string)>();
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                if (ac.PendingWarnings.Count > 0)
                {
                    foreach (string w in ac.PendingWarnings)
                    {
                        result.Add((ac.Callsign, w));
                    }

                    ac.PendingWarnings.Clear();
                }
            }
        }

        return result;
    }

    public List<(string Callsign, string Notification)> DrainAllNotifications()
    {
        var result = new List<(string, string)>();
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                if (ac.PendingNotifications.Count > 0)
                {
                    foreach (string n in ac.PendingNotifications)
                    {
                        result.Add((ac.Callsign, n));
                    }

                    ac.PendingNotifications.Clear();
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Drains every aircraft's <see cref="AircraftState.PendingStripDispatches"/> — the strip commands
    /// preset/deferred/triggered dispatch queued so they apply after the aviation dispatch rather than inside it.
    /// The engine's <c>TickStripDispatches</c> step is the one caller: it applies each through
    /// <see cref="Simulation.Strips.StripCommandHandler"/>, on every run kind. Mirrors <see cref="DrainAllWarnings"/>.
    /// </summary>
    public List<(string Callsign, PendingStripDispatch Dispatch)> DrainAllStripDispatches()
    {
        var result = new List<(string, PendingStripDispatch)>();
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                if (ac.PendingStripDispatches.Count > 0)
                {
                    foreach (PendingStripDispatch dispatch in ac.PendingStripDispatches)
                    {
                        result.Add((ac.Callsign, dispatch));
                    }

                    ac.PendingStripDispatches.Clear();
                }
            }
        }

        return result;
    }

    public List<(string Callsign, PilotSpeechText PilotSpeech)> DrainAllPilotSpeech()
    {
        var result = new List<(string, PilotSpeechText)>();
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                if (ac.PendingPilotSpeech.Count > 0)
                {
                    foreach (PilotSpeechText s in ac.PendingPilotSpeech)
                    {
                        result.Add((ac.Callsign, s));
                    }

                    ac.PendingPilotSpeech.Clear();
                }
            }
        }

        return result;
    }

    public List<(string Callsign, string Readback)> DrainAllPilotReadbacks()
    {
        var result = new List<(string, string)>();
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                if (ac.PendingPilotReadbacks.Count > 0)
                {
                    foreach (string s in ac.PendingPilotReadbacks)
                    {
                        result.Add((ac.Callsign, s));
                    }

                    ac.PendingPilotReadbacks.Clear();
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Arms the read-back gate on the frequency of <paramref name="frequencyKey"/> — the one the instruction was spoken on,
    /// which the read-back is spoken on too, even when the instruction retuned the pilot — for the exact transmissions
    /// <paramref name="readbacks"/> the sim just queued as a controller instruction's read-back, in order. Each is matched
    /// by reference, so a pilot's own earlier read-back (even to the same callsign) neither satisfies nor clears the gate
    /// armed for the instruction's read-back. A read-back some frequency already awaits is skipped, so the first arm wins: a
    /// queued block fired inside another command's dispatch keeps its own frequency, and the surrounding dispatch's later arm
    /// adds nothing, even on another frequency key.
    /// </summary>
    public void ExpectPilotReadback(string frequencyKey, IEnumerable<PilotTransmission> readbacks, double elapsedSeconds) =>
        Frequency(frequencyKey).ExpectReadback(readbacks.Where(readback => FrequencyAwaiting(readback) is null), elapsedSeconds);

    /// <summary>
    /// Clears the awaiting-controller-response gate when the controller dispatches a
    /// command to <paramref name="callsign"/> in solo-training mode. If the command also
    /// produces a readback the readback gate independently takes over for ordering;
    /// either way other pilots' proactive transmissions are no longer held by the
    /// controller-response gate for this callsign, on whichever frequency holds it.
    /// </summary>
    public void AcknowledgeControllerResponse(string callsign)
    {
        foreach (FrequencyState frequency in _frequencies.Values)
        {
            frequency.AcknowledgeControllerResponse(callsign);
        }
    }

    /// <summary>
    /// Records one controller transmission on the frequency of <paramref name="frequencyKey"/>, <paramref name="durationSeconds"/> long and ending at
    /// <paramref name="elapsedSeconds"/>, the second it was dispatched: one per successful command dispatch, however many
    /// commands it chained.
    /// </summary>
    public void RecordControllerTransmission(string frequencyKey, double elapsedSeconds, double durationSeconds)
    {
        FrequencyState frequency = Frequency(frequencyKey);
        frequency.ActivityMeter.Record(elapsedSeconds - durationSeconds, durationSeconds);
        // The controller spoke: the pilots holding off after a garble no longer wait for the blocked ones' re-calls.
        frequency.ReleaseGarbleHold();
    }

    /// <summary>
    /// The frequency key of a pilot tuned to <paramref name="tunedPosition"/>: the position's callsign, its own key for
    /// <see cref="TrackOwner.Elsewhere"/>, and <see cref="DefaultFrequencyKey"/> for none (the student's side).
    /// </summary>
    public static string FrequencyKeyFor(TrackOwner? tunedPosition) =>
        (tunedPosition?.Callsign is { Length: > 0 } callsign) ? callsign : DefaultFrequencyKey;

    /// <summary>
    /// The key of the frequency that awaits the read-back of an instruction carried out after it was given (a fired deferral or
    /// queued block): the student's for a human's, the one the pilot was tuned to before it fired
    /// (<paramref name="tunedBefore"/>) for an AI controller's, and null for a scenario preset's, which no controller spoke.
    /// </summary>
    public static string? AwaitedReadbackKey(bool isScenarioScripted, bool isControllerAi, TrackOwner? tunedBefore)
    {
        if (isControllerAi)
        {
            return FrequencyKeyFor(tunedBefore);
        }

        return isScenarioScripted ? null : DefaultFrequencyKey;
    }

    /// <summary>The frequency of <paramref name="key"/>, created quiet the first time a key is used.</summary>
    public FrequencyState Frequency(string key)
    {
        if (!_frequencies.TryGetValue(key, out FrequencyState? frequency))
        {
            frequency = new FrequencyState();
            _frequencies[key] = frequency;
        }

        return frequency;
    }

    /// <summary>The frequency <paramref name="aircraft"/> is tuned to (<see cref="FrequencyKeyFor"/>).</summary>
    public FrequencyState FrequencyFor(AircraftState aircraft) => Frequency(FrequencyKeyFor(aircraft.TunedPosition));

    /// <summary>Empties every frequency: the default one is cleared in place, every other key is dropped.</summary>
    public void ClearFrequencies()
    {
        foreach (string key in _frequencies.Keys.Where(k => k != DefaultFrequencyKey).ToList())
        {
            _frequencies.Remove(key);
        }

        DefaultFrequency.Clear();
    }

    /// <summary>
    /// The one path that releases an aircraft that left the world from every frequency: its awaited read-backs are dropped
    /// and the controller-response gate it holds is released, since neither can ever complete.
    /// </summary>
    private void ReleaseDepartedAircraft(string callsign)
    {
        foreach (FrequencyState frequency in _frequencies.Values)
        {
            frequency.ForgetAircraft(callsign);
            frequency.ReleaseControllerResponseFrom(callsign);
        }
    }

    /// <summary>
    /// Releases the controller-response gate each frequency holds for an aircraft now tuned to another key: a transfer
    /// moved it, so the controller here will not answer it. A read-back it owes on the old frequency stays awaited there,
    /// queued, since the pilot reads back the instruction on the frequency it was given on. Runs in key order.
    /// </summary>
    private void ReleaseRetunedAircraft()
    {
        foreach (KeyValuePair<string, FrequencyState> entry in _frequencies)
        {
            if (
                (entry.Value.AwaitingControllerResponseTo is { } holder)
                && (FindAircraft(holder) is { } aircraft)
                && !string.Equals(FrequencyKeyFor(aircraft.TunedPosition), entry.Key, StringComparison.OrdinalIgnoreCase)
            )
            {
                entry.Value.ReleaseControllerResponseFrom(holder);
            }
        }
    }

    /// <summary>
    /// Moves every aircraft's pending pilot transmissions onto a frequency: an awaited read-back onto the frequency that
    /// awaits it, else a line that names its frequency (<see cref="PilotTransmission.FrequencyKey"/>, a transfer's read-back or a SAY answer)
    /// onto that one, every other line onto the frequency the aircraft is tuned to.
    /// </summary>
    private void EnqueuePendingPilotTransmissions()
    {
        foreach (AircraftState ac in _aircraft)
        {
            if (ac.PendingPilotTransmissions.Count == 0)
            {
                continue;
            }

            FrequencyState tuned = FrequencyFor(ac);
            foreach (PilotTransmission transmission in ac.PendingPilotTransmissions)
            {
                (FrequencyAwaiting(transmission) ?? FrequencyNamedBy(transmission) ?? tuned).Enqueue(transmission);
            }

            ac.PendingPilotTransmissions.Clear();
        }
    }

    /// <summary>
    /// The frequency <paramref name="transmission"/> names (<see cref="PilotTransmission.FrequencyKey"/>), or null when it names none.
    /// </summary>
    private FrequencyState? FrequencyNamedBy(PilotTransmission transmission) => (transmission.FrequencyKey is { } key) ? Frequency(key) : null;

    /// <summary>The first frequency, in key order, that awaits <paramref name="transmission"/> as a read-back, or null.</summary>
    private FrequencyState? FrequencyAwaiting(PilotTransmission transmission) =>
        _frequencies.Values.FirstOrDefault(frequency => frequency.AwaitsReadback(transmission));

    /// <summary>
    /// Drains every aircraft's pending pilot transmissions into the frequency queues, releases the gates of aircraft a
    /// transfer moved, then dequeues, frequency by frequency in key order, whatever may speak at
    /// <paramref name="elapsedSeconds"/>. <paramref name="rngSeed"/> is the scenario seed the frequency feeds a held
    /// check-in's butt-in draw, so a replay keys the same pilot at the same second. <paramref name="studentPosition"/> is
    /// the student's position, against which a pilot's tuned position says whether a pending say again is dropped.
    /// </summary>
    public List<PilotTransmission> DrainReadyPilotTransmissions(double elapsedSeconds, int rngSeed, TrackOwner? studentPosition) =>
        DrainReadyPilotTransmissions(elapsedSeconds, rngSeed, studentPosition, radioCollisions: false);

    /// <summary>
    /// The drain of <see cref="DrainReadyPilotTransmissions(double, int, TrackOwner?)"/>, where
    /// <paramref name="radioCollisions"/> (<see cref="Simulation.SimScenarioState.RadioCollisions"/>) lets two waiting
    /// pilots key together on a frequency that goes quiet. A garbled line is handed back with the rest but recorded as no
    /// aircraft's last transmission, and a re-call whose pilot has left its frequency or the world is dropped first.
    /// </summary>
    public List<PilotTransmission> DrainReadyPilotTransmissions(double elapsedSeconds, int rngSeed, TrackOwner? studentPosition, bool radioCollisions)
    {
        var result = new List<PilotTransmission>();
        lock (_lock)
        {
            EnqueuePendingPilotTransmissions();
            ReleaseRetunedAircraft();
            DropStrandedRecalls();
            MaterializePendingRepeats(studentPosition);

            foreach (KeyValuePair<string, FrequencyState> entry in _frequencies)
            {
                var collisions = new RadioCollisionSettings(radioCollisions, entry.Key);
                while (entry.Value.DequeueReady(elapsedSeconds, rngSeed, collisions) is { Count: > 0 } lines)
                {
                    foreach (PilotTransmission transmission in lines)
                    {
                        RecordLastPilotTransmission(transmission, elapsedSeconds);
                        MarkRequestHeard(transmission);
                        result.Add(transmission with { FrequencyKey = entry.Key });
                    }
                }
            }

            SyncQueuedRecallLatches();
        }

        return result;
    }

    /// <summary>
    /// Drops every re-call whose pilot left the world or is now tuned to another key: it would call again on a frequency it
    /// no longer listens to. Runs in key order.
    /// </summary>
    private void DropStrandedRecalls()
    {
        foreach (KeyValuePair<string, FrequencyState> entry in _frequencies)
        {
            if (!entry.Value.HasRecalls)
            {
                continue;
            }

            string key = entry.Key;
            entry.Value.RemoveRecallsWhere(recall =>
                (FindAircraft(recall.Callsign) is not { } aircraft)
                || !string.Equals(FrequencyKeyFor(aircraft.TunedPosition), key, StringComparison.OrdinalIgnoreCase)
            );
        }
    }

    /// <summary>
    /// Drops the re-calls a controller command to <paramref name="aircraft"/> answered: a blocked initial contact (any
    /// transmission to the pilot answers it), and the re-call voicing <paramref name="answeredRequestLine"/>, the request
    /// the command closed or put on standby. Every other re-call, a report's or one whose request the command left open,
    /// keys after the pilot's read-back: the controller has not heard it.
    /// </summary>
    public void CancelPilotRecalls(AircraftState aircraft, string? answeredRequestLine)
    {
        foreach (FrequencyState frequency in _frequencies.Values)
        {
            IReadOnlyList<PilotTransmission> dropped = frequency.RemoveRecallsWhere(recall =>
                string.Equals(recall.Callsign, aircraft.Callsign, StringComparison.OrdinalIgnoreCase)
                && (
                    recall.IsInitialContact
                    || ((answeredRequestLine is not null) && string.Equals(recall.Text, answeredRequestLine, StringComparison.Ordinal))
                )
            );
            foreach (PilotTransmission recall in dropped)
            {
                MarkAnsweredRequestHeard(aircraft, recall, answeredRequestLine);
            }
        }

        SyncQueuedRecallLatches();
    }

    /// <summary>
    /// The controller's command answered the very request <paramref name="droppedRecall"/> voiced: its words were heard in
    /// effect, so the request stops waiting to be heard. A re-call dropped for any other reason (an unrelated command
    /// answering a check-in, a pilot retuned away) leaves the request unheard until the pilot's re-ask airs clean.
    /// </summary>
    private static void MarkAnsweredRequestHeard(AircraftState aircraft, PilotTransmission droppedRecall, string? answeredRequestLine)
    {
        if (
            (answeredRequestLine is not null)
            && string.Equals(droppedRecall.Text, answeredRequestLine, StringComparison.Ordinal)
            && (aircraft.PendingPilotRequest is { Unheard: true } request)
            && string.Equals(droppedRecall.Text, request.LastPilotLine, StringComparison.Ordinal)
        )
        {
            request.Unheard = false;
        }
    }

    /// <summary>
    /// Sets each aircraft's <see cref="AircraftState.HasQueuedRecall"/> from the queues: true exactly while a re-call of
    /// its own waits on the frequency it is tuned to. Runs after every step that queues, airs or drops a re-call (the
    /// drain's collisions, clean airings and stranded drops, and a controller command's cancel), so it changes on the
    /// same second in a replay. Reads no queue while none holds a re-call.
    /// </summary>
    private void SyncQueuedRecallLatches()
    {
        bool anyRecall = _frequencies.Values.Any(frequency => frequency.HasRecalls);
        foreach (AircraftState ac in _aircraft)
        {
            ac.HasQueuedRecall = anyRecall && HasRecallOnItsFrequency(ac);
        }
    }

    private bool HasRecallOnItsFrequency(AircraftState ac) =>
        _frequencies.TryGetValue(FrequencyKeyFor(ac.TunedPosition), out FrequencyState? frequency)
        && frequency.RecallCallsigns.Contains(ac.Callsign, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Turns each pending say again into one queued line, behind the pilot's own: an aircraft with a line of its own
    /// still on the frequency waits, and one whose repeat is already queued is skipped, so the flag yields exactly one copy.
    /// An aircraft that has left the student's frequency drops the request. Runs on every host as part of the drain, so a
    /// flag restored by a rewind re-materialises on the next drain.
    /// </summary>
    private void MaterializePendingRepeats(TrackOwner? studentPosition)
    {
        foreach (AircraftState ac in _aircraft)
        {
            if (!ac.PendingRepeat && !ac.PendingRepeatCallsignOnly)
            {
                continue;
            }

            if (ac.IsTunedAwayFrom(studentPosition))
            {
                // A copy already waiting for airtime, on whichever frequency, goes with the request.
                foreach (FrequencyState frequency in _frequencies.Values)
                {
                    frequency.RemoveRepeatsFrom(ac.Callsign);
                }

                ac.PendingRepeat = false;
                ac.PendingRepeatCallsignOnly = false;
                continue;
            }

            if (_frequencies.Values.Any(frequency => frequency.HasPendingFrom(ac.Callsign)))
            {
                continue;
            }

            FrequencyFor(ac).Enqueue(PilotRepeat.BuildPendingRepeat(ac));
        }
    }

    /// <summary>
    /// Marks the speaking aircraft's pending request unheard when the line that voices it went out garbled, and heard again
    /// when it goes out clean (its re-call, or a later re-ask of the same words), so a controller AI answers only what it
    /// heard.
    /// </summary>
    private void MarkRequestHeard(PilotTransmission transmission)
    {
        if (
            (FindAircraft(transmission.Callsign)?.PendingPilotRequest is { } request)
            && string.Equals(transmission.Text, request.LastPilotLine, StringComparison.Ordinal)
        )
        {
            request.Unheard = transmission.IsGarbled;
        }
    }

    /// <summary>
    /// Records a dequeued line as the speaking aircraft's last transmission, or clears its pending repeat when the line
    /// is that repeat itself. A line whose aircraft is gone, or that went out garbled, is broadcast but recorded nowhere:
    /// a garbled line was never heard, so a say again cannot repeat it.
    /// </summary>
    private void RecordLastPilotTransmission(PilotTransmission transmission, double elapsedSeconds)
    {
        AircraftState? aircraft = FindAircraft(transmission.Callsign);
        if ((aircraft is null) || transmission.IsGarbled)
        {
            return;
        }

        if (transmission.IsRepeat)
        {
            aircraft.PendingRepeat = false;
            aircraft.PendingRepeatCallsignOnly = false;
            return;
        }

        aircraft.LastPilotTransmission = new AircraftLastPilotTransmission
        {
            Text = transmission.Text,
            SpeechText = transmission.SpeechText,
            Kind = transmission.Kind,
            SourceKind = transmission.SourceKind,
            CanonicalAirtimeSeconds = transmission.CanonicalAirtimeSeconds,
            AtSeconds = elapsedSeconds,
        };
    }

    public void DiscardAllPilotTransmissions()
    {
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                ac.PendingPilotTransmissions.Clear();
                ac.PendingRepeat = false;
                ac.PendingRepeatCallsignOnly = false;

                // Nothing will re-air a garbled call now, so its request stops waiting to be heard.
                if (ac.PendingPilotRequest is { } request)
                {
                    request.Unheard = false;
                }
            }

            ClearFrequencies();
            SyncQueuedRecallLatches();
        }
    }

    public List<ApproachScore> DrainAllApproachScores()
    {
        var result = new List<ApproachScore>();
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft)
            {
                if (ac.PendingApproachScores.Count > 0)
                {
                    result.AddRange(ac.PendingApproachScores);
                    ac.PendingApproachScores.Clear();
                }
            }
        }

        return result;
    }

    public int Clear()
    {
        lock (_lock)
        {
            int count = _aircraft.Count;
            _aircraft.Clear();
            _completedAircraft.Clear();
            _completedExits = 0;
            GroundLayout = null;
            return count;
        }
    }

    public uint GenerateBeaconCode() => GenerateBeaconCode(Rng);

    public static uint GenerateBeaconCode(Random rng)
    {
        for (int attempt = 0; attempt < 64; attempt++)
        {
            uint code = 0;
            for (int i = 0; i < 4; i++)
            {
                code = (code * 10) + (uint)rng.Next(0, 8);
            }

            // Skip reserved / non-discrete codes (7500/7600/7700 SPCs, 7777, and every xy00 block
            // code) so a spawned or RANDSQ'd aircraft never squawks a code it could never be assigned.
            if (BeaconCodePool.IsAssignableCode(code))
            {
                return code;
            }
        }

        return 0001; // unreachable in practice; safe discrete fallback
    }

    /// <summary>
    /// Must be called under _lock.
    /// </summary>
    private string GenerateUniqueCid()
    {
        var usedCids = new HashSet<string>();
        foreach (AircraftState ac in _aircraft)
        {
            if (!string.IsNullOrEmpty(ac.Cid))
            {
                usedCids.Add(ac.Cid);
            }
        }

        SerializableRandom rng = Rng;
        for (int attempt = 0; attempt < 1000; attempt++)
        {
            string cid = rng.Next(100, 1000).ToString(CultureInfo.InvariantCulture);
            if (!usedCids.Contains(cid))
            {
                return cid;
            }
        }

        for (int i = 100; i < 1000; i++)
        {
            string cid = i.ToString(CultureInfo.InvariantCulture);
            if (!usedCids.Contains(cid))
            {
                return cid;
            }
        }

        return "000";
    }
}

internal static partial class SimulationWorldLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "AddAircraft({Callsign}): replaced {Count} pre-existing entry/entries with the same callsign "
            + "(likely a user-typed FP ghost colliding with a scenario or runtime spawn)."
    )]
    internal static partial void AddAircraftReplacedPreExistingEntryEntries(this ILogger logger, string callsign, int count);
}
