using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Asdex;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Coast;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Simulation;

public sealed class SimScenarioState
{
    public required string ScenarioId { get; init; }
    public required string ScenarioName { get; init; }
    public required int RngSeed { get; init; }
    public required string OriginalScenarioJson { get; init; }
    public string? PrimaryAirportId { get; set; }
    public double ElapsedSeconds { get; set; }

    /// <summary>
    /// The UTC day this process started, unclamped: the session start where no clock is available (a bare Sim engine, a
    /// headless run, an archive written before the start was captured). The WMM's own <see cref="MagneticDeclination.EvaluationDateUtc"/>
    /// is clamped into the bundled model range and is only for display-side declination.
    /// </summary>
    public static DateTime ProcessDayUtc { get; } = DateTime.UtcNow.Date;

    /// <summary>
    /// The instant the session clock is anchored to — t=0 of <see cref="ElapsedSeconds"/>. The room's clock at load for
    /// a live session, the recorded instant for a replay; carried in every snapshot and manifest. Everything that needs a
    /// time of day in the session — the magnetic-model day, the METAR observation clock, PDC timestamps, strip PDT/ETA
    /// text — derives from it, so a reconstruction shows the clock the live session showed. Set at load; the only writer
    /// afterwards is the snapshot restore.
    /// </summary>
    public DateTime SessionStartUtc { get; set; } = ProcessDayUtc;

    /// <summary>The session clock now: <see cref="SessionStartUtc"/> plus <see cref="ElapsedSeconds"/>.</summary>
    public DateTime SimTimeUtc => SessionStartUtc.AddSeconds(ElapsedSeconds);

    /// <summary>
    /// The UTC day the World Magnetic Model is evaluated at for everything that feeds simulation state (aircraft
    /// declination, magnetic→true conversions at load and spawn): the day the session started, so a recording replays
    /// a year later with the same declinations instead of drifting with the model's secular variation.
    /// </summary>
    public DateTime MagneticModelDateUtc => SessionStartUtc.Date;

    private static readonly ILogger Log = SimLog.CreateLogger("SimScenarioState");

    private IReadOnlyList<ControllerAi.AiPositionConfig> _aiStaffedPositions = [];
    private Pilot.PilotContactRoster? _pilotContacts;
    private (
        bool Solo,
        TrackOwner? Student,
        string? StudentType,
        Pilot.AtcPositionLevel? Lowest,
        List<ResolvedAtcPosition> AtcPositions,
        int AtcPositionCount,
        int StaffingVersion,
        Data.Vnas.ArtccConfigRoot? Config
    )? _pilotContactsKey;

    /// <summary>
    /// The AI-staffed positions currently answering pilots, sorted by position id. Kept current by the host that
    /// runs the controller AI (empty when it is off). Never snapshotted — the host re-publishes it every tick.
    /// </summary>
    public IReadOnlyList<ControllerAi.AiPositionConfig> AiStaffedPositions => _aiStaffedPositions;

    /// <summary>
    /// Bumps whenever any staffed position's configuration changes — membership, role, identity, radio name, or airports
    /// (<see cref="ControllerAi.AiPositionConfig"/> value equality); the pilot-contact roster memo keys on it.
    /// </summary>
    public int AiStaffingVersion { get; private set; }

    public void SetAiStaffedPositions(IReadOnlyList<ControllerAi.AiPositionConfig> positions)
    {
        var sorted = positions.OrderBy(p => p.PositionId, StringComparer.Ordinal).ToList();
        if (sorted.SequenceEqual(_aiStaffedPositions))
        {
            return;
        }

        _aiStaffedPositions = sorted;
        AiStaffingVersion++;
    }

    /// <summary>The towers AI Ground can send departures to; published with the staffing, never snapshotted.</summary>
    public ControllerAi.TowersForGround TowersForGround { get; private set; } = Sim.ControllerAi.TowersForGround.None;

    /// <summary>Publishes who the AI staffs, and the towers that follow from it.</summary>
    public void PublishAiStaffing(ControllerAi.IAiStaffing staffing)
    {
        SetAiStaffedPositions(staffing.ActivePositions);
        TowersForGround = Sim.ControllerAi.TowersForGround.From(this, staffing);
    }

    /// <summary>True when the track owner is one of the AI-staffed positions.</summary>
    public bool IsAiStaffed(TrackOwner? owner) => owner is not null && _aiStaffedPositions.Any(p => p.Identity.MatchesPosition(owner));

    /// <summary>The controller AI's configuration when it is on for this session (snapshotted); null when off.</summary>
    public ControllerAi.ControllerAiConfig? ControllerAi { get; set; }

    /// <summary>The controller AI's anomaly ledger. Never snapshotted — cleared on load and restore, re-derived by the rules.</summary>
    public ControllerAi.AiAnomalyLog AiAnomalies { get; } = new();

    /// <summary>What became of delayed AI commands since the last AI tick, which takes them. Never snapshotted — cleared on restore.</summary>
    public List<Yaat.ControllerAi.InstructionReport> AiCommandFates { get; } = [];

    /// <summary>
    /// Who answers pilot calls this session — see <see cref="Pilot.PilotContactRoster"/>. Memoized on its inputs (solo
    /// mode, student position and type, the lowest worked level, the ATC roster, the AI staffing version, the ARTCC
    /// config instance) so it is correct at every read without a rebuild hook at each writer, and cheaper than the
    /// per-sub-tick radio-name lookup it replaced.
    /// </summary>
    public Pilot.PilotContactRoster PilotContacts
    {
        get
        {
            // AtcPositions is replaced whole on restore and only appended to at runtime (.AUTOTRACK), so the list
            // reference plus its count catches every change to the online positions the worked range reads.
            (
                bool SoloTrainingMode,
                TrackOwner? StudentPosition,
                string? StudentPositionType,
                Pilot.AtcPositionLevel? StudentLowestWorkedLevel,
                List<ResolvedAtcPosition> AtcPositions,
                int AtcPositionCount,
                int AiStaffingVersion,
                ArtccConfigRoot? ArtccConfig
            ) key = (
                SoloTrainingMode,
                StudentPosition,
                StudentPositionType,
                StudentLowestWorkedLevel,
                AtcPositions,
                AtcPositions.Count,
                AiStaffingVersion,
                ArtccConfig
            );
            if (_pilotContacts is null || _pilotContactsKey != key)
            {
                _pilotContacts = Pilot.PilotContactRoster.Build(
                    SoloTrainingMode,
                    StudentPosition,
                    StudentPositionType,
                    BuildStudentWorkedRange(),
                    _aiStaffedPositions,
                    ArtccConfig
                );
                _pilotContactsKey = key;
            }

            return _pilotContacts;
        }
    }

    /// <summary>
    /// The student's worked range, or null when none applies. A lowest level above the student's own position (a bad
    /// recorded value) is logged and treated as no range, so it never stops a tick.
    /// </summary>
    private Pilot.StudentWorkedRange? BuildStudentWorkedRange()
    {
        try
        {
            return Pilot.StudentWorkedRange.For(StudentPosition, StudentLowestWorkedLevel, AtcPositions);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            Log.IgnoringTheStudentSLowestWorked(ex, StudentLowestWorkedLevel, ex.Message);
            return null;
        }
    }

    // Queues
    public List<DelayedSpawn> DelayedQueue { get; } = [];
    public List<ScheduledTrigger> TriggerQueue { get; } = [];
    public List<ScheduledPreset> PresetQueue { get; } = [];
    public List<GeneratorState> Generators { get; } = [];
    public List<VfrArrivalGeneratorState> VfrArrivalGenerators { get; } = [];
    public List<OverflightGeneratorState> OverflightGenerators { get; } = [];

    /// <summary>
    /// Airports armed for hold-for-release (uppercased as stored on <c>FlightPlan.Departure</c>).
    /// Single source of truth for "airport X is holding IFR departures for release." Mutated only by
    /// the HFR/HFROFF handlers via <see cref="HeldReleaseService"/>.
    /// </summary>
    public HashSet<string> HeldDepartureAirports { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Live-traffic callsigns the instructor hid with <c>DEL</c>: the live-traffic sync spawns and refreshes no shadow
    /// for them. Written by the <c>DEL</c> arm and by a replayed <see cref="RecordedLiveTrafficRemoval"/> the <c>DEL</c>
    /// wrote; cleared by the sync on every second live traffic is off, so turning it off and on forgets every hidden
    /// callsign. Snapshotted, so a rewind or a session restore lands on the set the live run held.
    /// </summary>
    public HashSet<string> SuppressedLiveTraffic { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Pending auto-spaced releases (one entry per departure when a field's whole held queue is
    /// released with an interval). Fired by <c>ProcessReleaseQueue</c> against <see cref="ElapsedSeconds"/>.
    /// </summary>
    public List<ScheduledRelease> ReleaseQueue { get; } = [];

    /// <summary>
    /// Active countdown timers set via the TIMER command. Fired by <c>ProcessTimers</c> against
    /// <see cref="ElapsedSeconds"/>; each emits a green SAY-style terminal entry on expiry.
    /// </summary>
    public List<ActiveTimer> ActiveTimers { get; } = [];

    /// <summary>Monotonic id source for <see cref="ActiveTimers"/> (deterministic, replay-safe).</summary>
    public int NextTimerId { get; set; }

    /// <summary>
    /// User-authored timeline bookmarks, shared across every RPO connected to the room. Deliberately
    /// NOT captured in <c>ScenarioSnapshotDto</c>: bookmarks are timeline-global metadata, so rewinding
    /// the room to an earlier time must never drop a bookmark placed later. Persisted to recordings via
    /// the archive's separate <c>bookmarks.json</c> entry, and seeded from it on recording load.
    /// </summary>
    public List<TimelineBookmark> Bookmarks { get; } = [];

    /// <summary>Monotonic id source for <see cref="Bookmarks"/>. Not snapshotted (bookmarks aren't part
    /// of deterministic replay), so ids are opaque handles rather than replay-stable.</summary>
    public int NextBookmarkId { get; set; }

    // Settings affecting command dispatch
    public bool AutoClearedToLand { get; set; }

    /// <summary>
    /// Whether <paramref name="aircraft"/> lands as if cleared to land: the room's <see cref="AutoClearedToLand"/> toggle, or a
    /// silently simulated tower at its assigned runway's airport (<see cref="IsSimulatedTowerArrival"/>).
    /// </summary>
    public bool IsAutoClearedToLandFor(AircraftState aircraft) => AutoClearedToLand || IsSimulatedTowerArrival(aircraft);

    /// <summary>
    /// Whether <paramref name="aircraft"/>'s assigned runway is at an airport whose tower is simulated silently
    /// (<see cref="Pilot.PilotContactRoster.TowerIsSimulatedAt"/>): that tower clears it to land.
    /// </summary>
    public bool IsSimulatedTowerArrival(AircraftState aircraft) =>
        (aircraft.Phases?.AssignedRunway is { } runway) && PilotContacts.TowerIsSimulatedAt(runway.AirportId);

    public AutoCrossRunwayMode AutoCrossRunwayMode { get; set; }

    /// <summary>
    /// When true, an aircraft that vacates a runway between two parallels auto-advances to hold
    /// short of the parallel runway when it is reachable on the same exit taxiway with no
    /// intervening taxiway intersection (issue #175). When false, the aircraft stops at the landing
    /// runway's exit hold-short. Independent of <see cref="AutoCrossRunwayMode"/> — the aircraft still
    /// requires an explicit CROSS to cross the parallel.
    ///
    /// Defaults to false here so pre-feature recordings replay faithfully; the user-facing default
    /// is opt-out (on), set from the client preference and pushed to the server at scenario load.
    /// </summary>
    public bool AutoPullUpToParallel { get; set; }

    /// <summary>
    /// The automatic go-arounds simulated pilots fly on their own, by reason (<see cref="AutoGoAroundReasons"/>); a simulated
    /// tower obeys it too. Defaults to <see cref="AutoGoAroundReasonsExtensions.SimDefault"/> here so pre-feature recordings
    /// replay faithfully; the user-facing default is every reason, pushed from the client preference at scenario load.
    /// </summary>
    public AutoGoAroundReasons AutoGoArounds { get; set; } = AutoGoAroundReasonsExtensions.SimDefault;

    /// <summary>
    /// When true, a simulated departure on its takeoff roll rejects the takeoff by itself when a
    /// blocking occupant is on the runway ahead (<see cref="Phases.Tower.RejectedTakeoff"/>).
    /// Defaults to false here so pre-feature recordings replay faithfully; the user-facing default
    /// is on, pushed from the client preference at scenario load.
    /// </summary>
    public bool AutoRejectTakeoffOnOccupiedRunway { get; set; }

    /// <summary>
    /// When true, the simulated approach controller — and inside 10 nm the simulated tower — slows a scenario
    /// arrival whose leader will still be on the runway when it reaches the threshold
    /// (<c>SimulationEngine.ApplySameRunwayArrivalProtection</c>). Defaults to false here so pre-feature
    /// recordings replay faithfully; the user-facing default is on, pushed from the client preference at scenario
    /// load.
    /// </summary>
    public bool AutoArrivalSpacingOnOccupiedRunway { get; set; }

    /// <summary>
    /// When true, a scenario preset's STRIP / HSM move between bays runs as scripted. When false, the strip-dispatch step
    /// skips those moves so the instructor pushes strips by hand; strip printing and annotations still run. Defaults to true
    /// so recordings and snapshots that predate the setting keep moving strips.
    /// </summary>
    public bool RunScenarioStripMoves { get; set; } = true;

    /// <summary>
    /// When true, the room mirrors real aircraft from the server's live-traffic feed as shadow aircraft
    /// (see <c>docs/live-traffic.md</c>). Defaults to false; recordings replay the samples they carry
    /// regardless of the flag. Mutually exclusive with a sim rate above 1 — real traffic cannot be warped.
    /// </summary>
    public bool LiveTrafficEnabled { get; set; }

    /// <summary>
    /// MSL ceiling (feet) above which live traffic is not mirrored into the room; 0 means automatic
    /// (the room facility's tower-cab visibility ceiling, unlimited for center rooms).
    /// </summary>
    public int LiveTrafficCeilingFt { get; set; }

    /// <summary>
    /// Which live traffic the room shadows, in <see cref="LiveTraffic.LiveTrafficFilter"/>'s canonical string form;
    /// empty means everything in scope.
    /// </summary>
    public string LiveTrafficFilter { get; set; } = "";

    public bool ValidateDctFixes { get; set; } = true;

    // When true, every successful command dispatch produces a deterministic pilot-readback
    // line into AircraftState.PendingNotifications and AtParkingPhase emits a spawn check-in
    // once per parked IFR aircraft. Default false — instructor topology gets zero behavior
    // change.
    public bool SoloTrainingMode { get; set; }

    /// <summary>
    /// Development flag: when true, solo training accepts the RPO-only commands (FOLLOWF, CVAF, RFISF, RTISF, CLANDF)
    /// it otherwise refuses. Set only by a recorded setting change (the headless soak runner's switch), never from the
    /// environment, so a replay restores it from the archive. Default false.
    /// </summary>
    public bool SoloRpoCommandsAllowed { get; set; }

    public int SoloParkingInitialCallupRatePercent { get; set; } = 100;

    public int SoloArrivalGeneratorRatePercent { get; set; } = 100;

    /// <summary>
    /// Per-approach chance (0–100) that an AI aircraft in solo training will spontaneously
    /// go around when entering <c>FinalApproachPhase</c>. 0 = never (default, preserves
    /// existing behavior); 100 = every approach. Single roll on phase entry.
    /// </summary>
    public int SoloGoAroundProbabilityPercent { get; set; }

    /// <summary>
    /// When true, arriving aircraft slow to final approach speed at a per-aircraft distance
    /// (right-skewed 2.0-5.0 NM, deterministic per callsign) instead of the uniform tight floor,
    /// reproducing the live-network spread. Defaults false here so pre-feature recordings replay
    /// faithfully; the server turns it on for every live session (and its rewinds), and it is
    /// captured in the recording's snapshots so replays reproduce the same variety.
    /// </summary>
    public bool FinalApproachSpeedVarietyEnabled { get; set; }

    /// <summary>
    /// When true, two pilot calls waiting on a frequency that goes quiet may key together and garble, and each pilot calls
    /// again after a seeded wait (<see cref="Pilot.FrequencyState.DequeueReady"/>). Defaults false here, so tests and
    /// recordings made without it replay with no collision; the server turns it on for a fresh live load, a restart, rewind,
    /// recording load or checkpoint restore keeps the recorded value, and the snapshots and recordings carry it.
    /// </summary>
    public bool RadioCollisions { get; set; }

    /// <summary>
    /// How the session gives out beacon codes. Defaults to <see cref="Data.Vnas.BeaconAllocation.Sequential"/> here so recordings
    /// and checkpoints made before the switch keep their codes; the server sets Banked for a fresh live load, every rebuild of a
    /// session keeps the session's own value, and the snapshots and recordings carry it.
    /// </summary>
    public BeaconAllocation BeaconAllocation { get; set; }

    /// <summary>
    /// How airborne aircraft roll into and out of turns (<see cref="Sim.TurnModel"/>). Defaults to
    /// <see cref="TurnModel.Instant"/> here so recordings and checkpoints made before the ramp replay faithfully; the server
    /// sets <see cref="TurnModel.Ramp"/> for a fresh live load, every rebuild of a session keeps the session's own value, and
    /// it is captured in the recording's snapshots so a replay flies the model the session flew.
    /// </summary>
    public TurnModel TurnModel { get; set; }

    public bool HasSoloParkingInitialCallupSource { get; set; }

    public bool HasSoloArrivalGeneratorSource { get; set; }

    public double NextSoloParkingInitialCallupSlotSeconds { get; set; }

    // When true (and SoloTrainingMode is false), sim-initiated pilot transmissions
    // (RTIS/RFIS resolution, midfield/short-final-no-clearance reminders, holding-short and
    // clear-of-runway position reports, going-around, lost-sight, follow-cancel, etc.) are
    // routed into AircraftState.PendingPilotSpeech and broadcast as TerminalEntryKind.PilotSpeech
    // (green) with the written form built by PilotResponder (PilotSpeechText.TerminalForRpo). When false (default), those events
    // continue to land in PendingWarnings (orange) — current behavior preserved.
    public bool RpoShowPilotSpeech { get; set; }

    // Whether pilots in an RPO room say when they need to start down (PilotProactive.TickRpoDescentPrompt). False here, so a
    // recording made without the setting replays with no such line; the server turns it on for a live room.
    public bool PilotsSayWhenToDescend { get; set; }

    // Weather timeline (v2 time-based weather evolution)
    public WeatherTimeline? WeatherTimeline { get; set; }

    // Discrete reported-METAR issuance (routine at :53, SPECI on significant change).
    // Null during replay/playback and whenever no dynamic re-issuance is active; the server tick
    // loop rebuilds it from MetarReissuanceEnabled when returning to live.
    public MetarIssuer? MetarIssuer { get; set; }

    // Whether dynamic METAR re-issuance is intended for the current weather (true for file/API
    // weather, false for live-fetched weather). Persisted so it survives snapshot restore, replay,
    // and recording load — MetarIssuer itself is runtime-only and torn down on every replay.
    public bool MetarReissuanceEnabled { get; set; }

    // The last-applied weather JSON (timeline or static profile). Persisted so RestoreFromSnapshot
    // can rebuild WeatherTimeline (which is otherwise lost on a snapshot-based rewind).
    public string? WeatherSourceJson { get; set; }

    // Scenario metadata
    public string? InitialWeatherJson { get; set; }
    public List<RecordedAction> ActionLog { get; } = [];

    // The room's broadcast terminal stream (commands, responses, SAY, warnings, chat, …) with each
    // entry's scenario-elapsed time. Persisted into the recording so a loaded recording repopulates
    // the full terminal faithfully and every line is a replay-scrub target. Appended only while live
    // (not during playback/reconstruction) so it captures the original session exactly once.
    public List<RecordedTerminalEntry> TerminalLog { get; } = [];
    public bool IsPlaybackMode { get; set; }

    /// <summary>
    /// The scenario was synthesized for a live-traffic session (<see cref="Scenarios.Scenario.LiveSession"/>): playback
    /// of the room's own tape runs back into live traffic instead of pausing at the tape end.
    /// </summary>
    public bool IsLiveSession { get; set; }
    public int PlaybackCursor { get; set; }
    public double PlaybackEndSeconds { get; set; }
    public string? ArtccId { get; set; }
    public string? ScenarioAutoDeleteMode { get; set; }
    public string? ClientAutoDeleteOverride { get; set; }

    /// <summary>
    /// Session setting: an airborne departure from the primary airport farther than this many nm from it is
    /// auto-deleted, whatever <see cref="EffectiveAutoDeleteMode"/> says; a local flight filed back to the primary airport
    /// (closed traffic, practice approaches) is kept. Null (the default) keeps departures.
    /// </summary>
    public double? DepartureAutoDeleteDistanceNm { get; set; }

    /// <summary>The scenario keeps spawning traffic (timed spawns or generators) — see <see cref="Scenarios.ScenarioLoadResult.HasOngoingTrafficSource"/>.</summary>
    public bool HasOngoingTrafficSource { get; set; }

    /// <summary>
    /// The auto-delete mode in force: the client's override, else the scenario's, else — when the author left it unset
    /// (ATCTrainer's <c>None</c> default) on a scenario that keeps spawning traffic — <c>Parked</c>, so arrivals leave at
    /// their gate instead of piling up on the field. A static scenario keeps its parked arrivals (they turn around as
    /// the departures); the client's <c>Never</c> keeps them everywhere.
    /// </summary>
    public string? EffectiveAutoDeleteMode =>
        ClientAutoDeleteOverride ?? (IsUnsetAutoDeleteMode(ScenarioAutoDeleteMode) && HasOngoingTrafficSource ? "Parked" : ScenarioAutoDeleteMode);

    private static bool IsUnsetAutoDeleteMode(string? mode) => string.IsNullOrEmpty(mode) || mode.Equals("None", StringComparison.OrdinalIgnoreCase);

    // Volatile, and replaced whole rather than edited in place, so a reader on another thread takes one instance.
    private volatile ActiveRunways _activeRunways = ActiveRunways.Empty;

    /// <summary>
    /// The room's active runways: an ordered list of runway ends and their use per airport, from the instructor's
    /// runway list. Empty until something sets them; captured in snapshots (no field while empty) and read back on
    /// restore.
    /// </summary>
    public ActiveRunways ActiveRunways
    {
        get => _activeRunways;
        set => _activeRunways = value;
    }

    private volatile ActiveRunways _activeRunwaysWithoutTriggers = ActiveRunways.Empty;

    /// <summary>
    /// What <see cref="ActiveRunways"/> would be had no timed <c>ARWY</c> trigger run: the starting runways and every typed
    /// <c>ARWY</c> since. A restart starts on it, so the scenario plays its triggers out again. Whatever sets
    /// <see cref="ActiveRunways"/> sets this too, but for a trigger; snapshots carry it only while the two differ.
    /// </summary>
    public ActiveRunways ActiveRunwaysWithoutTriggers
    {
        get => _activeRunwaysWithoutTriggers;
        set => _activeRunwaysWithoutTriggers = value;
    }

    /// <summary>
    /// The active runways the scenario's load started the room on (a carried answer, the sidecar or the implied guess),
    /// kept for the session like <see cref="RngSeed"/>: every reload but a restart starts from it instead of working the
    /// value out again from the weather or the sidecar on disk. Recordings and checkpoints carry it in their manifests;
    /// snapshots do not, since the reload that precedes every snapshot restore sets it.
    /// </summary>
    public ActiveRunways InitialActiveRunways { get; set; } = ActiveRunways.Empty;

    // Simulation control
    public bool IsPaused { get; set; } = true;
    public double SimRate { get; set; } = 1.0;

    // State snapshots loaded from a v2 recording (null for live sessions and v1 recordings)
    public List<TimedSnapshot>? LoadedSnapshots { get; set; }

    /// <summary>
    /// The room's own compressed checkpoints of this run, ascending by second, that a rewind or seek may start from. Kept
    /// apart from <see cref="LoadedSnapshots"/> (a recording's own snapshots); never exported. A new scenario starts with
    /// none, so a restart, load or unload drops them; a rewind carries them to its reloaded scenario.
    /// </summary>
    public List<LiveCheckpoint> LiveCheckpoints { get; set; } = [];

    // On-demand snapshot provider backed by a v3 RecordingArchive (null for v1/v2 or live sessions).
    // When set, LoadedSnapshots is null — snapshots are loaded one at a time via this provider.
    public Func<int, TimedSnapshot>? SnapshotProvider { get; set; }

    // Number of snapshots available via SnapshotProvider (0 when SnapshotProvider is null)
    public int SnapshotCount { get; set; }

    // Keeps the v3 archive open for on-demand snapshot reads; disposed on scenario unload
    public RecordingArchive? SnapshotArchive { get; set; }

    /// <summary>
    /// This scenario's pins on the GFS grids its weather may name, so none is evicted while it runs. Set through
    /// <see cref="ReplaceWindGridPins"/>; released when the engine loads the next scenario, and by a host that unloads it.
    /// </summary>
    public IDisposable? WindGridPins { get; private set; }

    /// <summary>Releases the held grid pins and holds <paramref name="pins"/> instead (null to hold none).</summary>
    public void ReplaceWindGridPins(IDisposable? pins)
    {
        IDisposable? previous = WindGridPins;
        WindGridPins = pins;
        if (!ReferenceEquals(previous, pins))
        {
            previous?.Dispose();
        }
    }

    // Handoff tracking
    public List<DelayedHandoff> DelayedHandoffQueue { get; } = [];

    // ATC positions
    public TrackOwner? StudentPosition { get; set; }
    public Tcp? StudentTcp { get; set; }
    public string? StudentPositionType { get; set; }

    /// <summary>
    /// The lowest position type the solo student works (<see cref="Pilot.StudentWorkedRange"/>). Null means no range: the
    /// student answers every call type as before. RPO rooms and recordings that predate the setting keep null.
    /// </summary>
    public Pilot.AtcPositionLevel? StudentLowestWorkedLevel { get; set; }

    public List<ResolvedAtcPosition> AtcPositions { get; set; } = [];

    // The current ATIS information letter for the primary field ("A".."Z"), the single source for
    // the "with information X" clause pilots append on initial contact. Static for the session
    // (defaults to "A"); not snapshotted because there is no runtime setter and restore mutates the
    // existing scenario object, leaving this untouched — like ArtccConfig, which drives whether the
    // clause is spoken at all (suppressed when the primary field has no ATIS position).
    public string AtisLetter { get; set; } = "A";

    // ARTCC config — populated by the server's ArtccConfigService at scenario load time, or
    // by SimulationEngine.Replay when the recording bundle includes a config snapshot.
    // Used by TrackResolver as a fallback when a TCP code isn't in StudentTcp/AtcPositions.
    // Not snapshotted — set by the loader / replay entry point and preserved across snapshot
    // restores (RestoreFromSnapshot leaves this field untouched).
    public ArtccConfigRoot? ArtccConfig { get; set; }

    // The airports the room's loaded configs (own, roster and geographic-neighbour ARTCCs) give a tower: built by the
    // server at scenario load, by replay from the recording's towered-airports.json.br (else rebuilt from its one
    // config). Not snapshotted, preserved across snapshot restores like ArtccConfig.
    public ToweredAirports ToweredAirports { get; set; } = ToweredAirports.Empty;

    // ARTCC-specific SOP exceptions for initial pilot contact transfer. Runtime data loaded
    // alongside navigation/custom data; not snapshotted.
    public InitialContactTransferCatalog InitialContactTransfers { get; set; } = InitialContactTransferCatalog.Empty;

    // ARTCC-specific static wake scoring directives and waivers. Runtime data loaded
    // alongside navigation/custom data; not snapshotted.
    public WakeDirectiveCatalog WakeDirectives { get; set; } = WakeDirectiveCatalog.Empty;

    // Scenario-authored departure-strip pre-placement, keyed by callsign (resolved from the
    // scenario's flightStripConfigurations at load). Directs the spawn auto-print hook to drop
    // the aircraft's strip into a specific bay/rack instead of the printer queue. Set by the
    // loader and preserved across snapshot restores (RestoreFromSnapshot leaves it untouched),
    // same as ArtccConfig — the mapping is scenario-static, not runtime-mutated.
    public Dictionary<string, ScenarioStripBayAssignment> InitialStripBayByCallsign { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Pilot-reaction "command run delay" range. When <see cref="CommandRunDelayMaxSeconds"/> &gt; 0,
    /// each pilot-actionable command takes effect a sampled [min, max] seconds after the controller
    /// issues it, simulating the time a pilot needs to set up the FMC / autopilot panel. 0/0 disables
    /// (the default — opt-in teaching tool). Equal min and max produce a fixed delay. The user-facing
    /// default lives in client UserPreferences (also 0) and is pushed to the server at scenario load.
    /// </summary>
    public int CommandRunDelayMinSeconds { get; set; }

    public int CommandRunDelayMaxSeconds { get; set; }

    // Timing and settings

    // The shortest wait before a handoff nobody has to answer auto-accepts: a handoff between two
    // positions neither of which the student works accepts on this floor whatever the room's delay
    // says, and in solo student mode it floors the room's own delay for the positions the student
    // sends to. 5 s is the training value: the student sees each handoff they initiate sit pending
    // before the receiving position takes it.
    public const double MinimumAutoAcceptSeconds = 5;

    /// <summary>How long an acknowledged release stands before it voids itself.</summary>
    public const double CoordinationAckExpirySeconds = 180;

    /// <summary>
    /// Seconds of life left — not elapsed — at which an acknowledged release starts showing the departure-expiration
    /// warning on the coordination list. STARS words the state as "the acknowledgement is about to expire", so it is a
    /// short caution at the end of the <see cref="CoordinationAckExpirySeconds"/> window rather than most of it: 30 s,
    /// long enough for the RPO to act by hand.
    /// </summary>
    public const double CoordinationExpiryWarningSeconds = 30;

    /// <summary>How long a recalled message lingers on the list before the timers step removes it.</summary>
    public const double CoordinationRecallLingerSeconds = 10;

    public TimeSpan AutoAcceptDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The auto-accept delay the room actually applies: in solo mode the configured <see cref="AutoAcceptDelay"/> raised to
    /// <see cref="MinimumAutoAcceptSeconds"/> (also when the operator disabled auto-accept), otherwise the configured
    /// delay verbatim. Snapshots and recorded setting changes store the configured delay, never this one.
    /// </summary>
    public double EffectiveAutoAcceptDelaySeconds =>
        SoloTrainingMode ? Math.Max(AutoAcceptDelay.TotalSeconds, MinimumAutoAcceptSeconds) : AutoAcceptDelay.TotalSeconds;

    public bool IsStudentTowerPosition { get; set; }

    /// <summary>
    /// True when the student holds a ground-control position — GND, GC and DEL all classify to <c>"GND"</c> in
    /// <see cref="AtcPositionTypeClassifier"/>. False when the student holds no position at all
    /// (<see cref="StudentPositionType"/> null).
    /// </summary>
    public bool IsStudentGroundPosition => StudentPositionType == "GND";

    /// <summary>
    /// True when the simulated approach controller exists: the student works a position below it (GND, TWR) or the
    /// room has no student position at all (<see cref="StudentPositionType"/> null — an RPO-only room). A student on
    /// APP or CTR <em>is</em> the approach controller, so the same-runway arrival protection does not run.
    /// </summary>
    public bool HasSimulatedApproachController => StudentPositionType is not ("APP" or "CTR");

    public Dictionary<string, CoordinationChannel> CoordinationChannels { get; set; } = [];

    private volatile ImmutableSortedDictionary<string, AsdexSafetyLogicConfig> _asdexSafetyLogicConfigs = AsdexSafetyLogicSeed.Empty;

    /// <summary>
    /// The ASDE-X Safety Logic configuration of every ASDE-X facility, keyed by facility id (ordinal); empty, never
    /// null. A load seeds it from the ARTCC config and navdata (<see cref="AsdexSafetyLogicSeed"/>), a
    /// <see cref="RecordedAsdexSafetyLogicChange"/> replaces the pushing facility's entry, and a snapshot restore
    /// replaces the whole map. Read by the surface-alert detector, one facility at a time. Same gate invariant as
    /// <see cref="ActiveAsdexAlerts"/>: written only on the tick thread (or at load, before the first tick), every write
    /// replaces the whole collection, and a reader on another thread takes the reference once.
    /// </summary>
    public ImmutableSortedDictionary<string, AsdexSafetyLogicConfig> AsdexSafetyLogicConfigs
    {
        get => _asdexSafetyLogicConfigs;
        set => _asdexSafetyLogicConfigs = value;
    }

    /// <summary>No standing alerts at a facility: what a facility without an entry in <see cref="ActiveAsdexAlerts"/> reads as.</summary>
    public static ImmutableSortedDictionary<string, AsdexSafetyAlert> NoAsdexAlerts { get; } =
        ImmutableSortedDictionary.Create<string, AsdexSafetyAlert>(StringComparer.Ordinal);

    private volatile ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, AsdexSafetyAlert>> _activeAsdexAlerts =
        ImmutableSortedDictionary.Create<string, ImmutableSortedDictionary<string, AsdexSafetyAlert>>(StringComparer.Ordinal);

    /// <summary>
    /// The ASDE-X Safety Logic alerts standing right now, keyed by facility id then alert id, so two facilities' alerts
    /// on runways of the same name never collide; a facility with no standing alert has no entry. Maintained by
    /// <see cref="SimulationEngine.TickAsdexAlerts"/>, which diffs each facility's detector findings against its set and
    /// hands the host only what appeared and what went away. Ordinal-sorted so every iteration that can reach a
    /// snapshot, a broadcast or a recording is in the same order on every run.
    ///
    /// <para>
    /// <b>Gate invariant.</b> The set is written only on the tick thread — the detector pass, the clear when a facility
    /// has no runways configured, and the snapshot restore — and every write replaces the whole collection rather than
    /// editing one in place. Readers run on any thread: the initial-data build for a newly subscribing CRC client
    /// (<c>CrcBroadcastService.BuildAsdexAlertsData</c>) enumerates this from a connection's thread. They take the
    /// reference once and read an immutable set, which a concurrent tick cannot disturb; reading the property twice in
    /// one body can straddle a tick and see two different sets.
    /// </para>
    /// </summary>
    public ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, AsdexSafetyAlert>> ActiveAsdexAlerts
    {
        get => _activeAsdexAlerts;
        set => _activeAsdexAlerts = value;
    }

    private volatile ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, AsdexOppDirRaise?>> _asdexOppDirPairs =
        ImmutableSortedDictionary.Create<string, ImmutableSortedDictionary<string, AsdexOppDirRaise?>>(StringComparer.Ordinal);

    /// <summary>
    /// The ASDE-X opposite-direction pair memory, keyed by facility id: the pairs that have had an opposite-direction alert
    /// and are still on the runway together, which raise no RWY OCCUPIED, each with the kind and order it was last raised
    /// with (<see cref="AsdexDetection.OppDirPairs"/>). A facility that remembers no pair has no entry. Never broadcast:
    /// only the detector reads it. Maintained and guarded as <see cref="ActiveAsdexAlerts"/> is (tick-thread writes,
    /// whole-collection replace), and snapshotted, so a rewind or a replay landing mid-turn-off withholds the RWY OCCUPIED the
    /// live run withheld.
    /// </summary>
    public ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, AsdexOppDirRaise?>> AsdexOppDirPairs
    {
        get => _asdexOppDirPairs;
        set => _asdexOppDirPairs = value;
    }

    /// <summary>Sim seconds an ERAM track coasts after its aircraft leaves the world (~2 missed ARSR-4 sweeps at ~12 s).</summary>
    public const double EramDisconnectCoastSeconds = 24;

    /// <summary>Sim seconds an ASDE-X or SAAB SAID track coasts after its aircraft leaves the world.</summary>
    public const double SurfaceDisconnectCoastSeconds = 45;

    private volatile ImmutableSortedDictionary<string, AircraftDisconnectCoast> _disconnectCoasts = ImmutableSortedDictionary.Create<
        string,
        AircraftDisconnectCoast
    >(StringComparer.Ordinal);

    /// <summary>
    /// The tracks still coasting after their aircraft left the world, keyed by callsign. Registered by every Sim
    /// removal body (<see cref="SimulationEngine.RegisterDisconnectCoast"/>), retired facet by facet on sim time by
    /// <see cref="SimulationEngine.TickDisconnectCoastExpiry"/>, and cleared when a spawn reuses the callsign.
    /// Ordinal-sorted so every iteration is in the same order on every run. Same gate invariant as
    /// <see cref="ActiveAsdexAlerts"/>: written only on the tick thread, every write replaces the whole collection, and
    /// a reader on another thread takes the reference once.
    /// </summary>
    public ImmutableSortedDictionary<string, AircraftDisconnectCoast> DisconnectCoasts
    {
        get => _disconnectCoasts;
        set => _disconnectCoasts = value;
    }

    public ScenarioSnapshotDto ToSnapshot() =>
        new()
        {
            ScenarioId = ScenarioId,
            ScenarioName = ScenarioName,
            RngSeed = RngSeed,
            SessionStartUtc = SessionStartUtc,
            ControllerAi = ControllerAi?.ToSnapshot(),
            PrimaryAirportId = PrimaryAirportId,
            ElapsedSeconds = ElapsedSeconds,
            AutoClearedToLand = AutoClearedToLand,
            AutoCrossRunwayMode = AutoCrossRunwayMode,
            AutoPullUpToParallel = AutoPullUpToParallel,
            AutoGoArounds = AutoGoArounds,
            AutoRejectTakeoffOnOccupiedRunway = AutoRejectTakeoffOnOccupiedRunway,
            AutoArrivalSpacingOnOccupiedRunway = AutoArrivalSpacingOnOccupiedRunway,
            RunScenarioStripMoves = RunScenarioStripMoves,
            LiveTrafficEnabled = LiveTrafficEnabled,
            LiveTrafficCeilingFt = LiveTrafficCeilingFt,
            LiveTrafficFilter = LiveTrafficFilter,
            ValidateDctFixes = ValidateDctFixes,
            SoloTrainingMode = SoloTrainingMode,
            SoloRpoCommandsAllowed = SoloRpoCommandsAllowed,
            SoloParkingInitialCallupRatePercent = SoloParkingInitialCallupRatePercent,
            SoloArrivalGeneratorRatePercent = SoloArrivalGeneratorRatePercent,
            SoloGoAroundProbabilityPercent = SoloGoAroundProbabilityPercent,
            FinalApproachSpeedVarietyEnabled = FinalApproachSpeedVarietyEnabled,
            RadioCollisions = RadioCollisions,
            BeaconAllocation = BeaconAllocation,
            TurnModel = TurnModel,
            HasSoloParkingInitialCallupSource = HasSoloParkingInitialCallupSource,
            HasSoloArrivalGeneratorSource = HasSoloArrivalGeneratorSource,
            NextSoloParkingInitialCallupSlotSeconds = NextSoloParkingInitialCallupSlotSeconds,
            RpoShowPilotSpeech = RpoShowPilotSpeech,
            PilotsSayWhenToDescend = PilotsSayWhenToDescend,
            MetarReissuanceEnabled = MetarReissuanceEnabled,
            WeatherSourceJson = WeatherSourceJson,
            IsPaused = IsPaused,
            SimRate = SimRate,
            CommandRunDelayMinSeconds = CommandRunDelayMinSeconds,
            CommandRunDelayMaxSeconds = CommandRunDelayMaxSeconds,
            AutoAcceptDelaySeconds = AutoAcceptDelay.TotalSeconds,
            IsStudentTowerPosition = IsStudentTowerPosition,
            ScenarioAutoDeleteMode = ScenarioAutoDeleteMode,
            ClientAutoDeleteOverride = ClientAutoDeleteOverride,
            DepartureAutoDeleteDistanceNm = DepartureAutoDeleteDistanceNm,
            HasOngoingTrafficSource = HasOngoingTrafficSource,
            ArtccId = ArtccId,
            StudentPosition = StudentPosition?.ToSnapshot(),
            StudentTcp = StudentTcp?.ToSnapshot(),
            StudentPositionType = StudentPositionType,
            StudentLowestWorkedLevel = StudentLowestWorkedLevel,
            AtcPositions = [.. AtcPositions.Select(p => p.ToSnapshot())],
            DelayedQueue =
                DelayedQueue.Count > 0
                    ?
                    [
                        .. DelayedQueue.Select(d => new DelayedSpawnDto
                        {
                            Aircraft = d.Aircraft.State.ToSnapshot(),
                            SpawnDelaySeconds = d.Aircraft.SpawnDelaySeconds,
                            DeferralReason = d.Aircraft.DeferralReason,
                            // Aliased, not copied: nothing writes a PresetCommand or AutoTrackConditions after load.
                            PresetCommands = d.Aircraft.PresetCommands.Count > 0 ? [.. d.Aircraft.PresetCommands] : null,
                            AutoTrackConditions = d.Aircraft.AutoTrackConditions,
                            AutoTrackMessages = d.Aircraft.AutoTrackMessages.Count > 0 ? [.. d.Aircraft.AutoTrackMessages] : null,
                            SpawnAtSeconds = d.SpawnAtSeconds,
                            HeldForRelease = d.HeldForRelease,
                        }),
                    ]
                    : null,
            TriggerQueue =
                TriggerQueue.Count > 0
                    ? [.. TriggerQueue.Select(t => new ScheduledTriggerDto { Command = t.Command, FireAtSeconds = t.FireAtSeconds })]
                    : null,
            PresetQueue =
                PresetQueue.Count > 0
                    ?
                    [
                        .. PresetQueue.Select(p => new ScheduledPresetDto
                        {
                            Callsign = p.Callsign,
                            Command = p.Command,
                            FireAtSeconds = p.FireAtSeconds,
                        }),
                    ]
                    : null,
            Generators =
                Generators.Count > 0
                    ?
                    [
                        .. Generators.Select(g => new GeneratorStateDto
                        {
                            ConfigJson = JsonSerializer.Serialize(g.Config),
                            Runway = g.Runway.ToSnapshot(),
                            NextSpawnSeconds = g.NextSpawnSeconds,
                            WasActive = g.WasActive,
                        }),
                    ]
                    : null,
            VfrArrivalGenerators =
                VfrArrivalGenerators.Count > 0
                    ?
                    [
                        .. VfrArrivalGenerators.Select(g => new VfrArrivalGeneratorStateDto
                        {
                            ConfigJson = JsonSerializer.Serialize(g.Config),
                            NextSpawnSeconds = g.NextSpawnSeconds,
                            WasActive = g.WasActive,
                        }),
                    ]
                    : null,
            OverflightGenerators =
                OverflightGenerators.Count > 0
                    ?
                    [
                        .. OverflightGenerators.Select(g => new OverflightGeneratorStateDto
                        {
                            ConfigJson = JsonSerializer.Serialize(g.Config),
                            NextSpawnSeconds = g.NextSpawnSeconds,
                            WasActive = g.WasActive,
                        }),
                    ]
                    : null,
            DelayedHandoffQueue =
                DelayedHandoffQueue.Count > 0
                    ?
                    [
                        .. DelayedHandoffQueue.Select(h => new DelayedHandoffDto
                        {
                            Callsign = h.Callsign,
                            Target = h.Target.ToSnapshot(),
                            FireAtSeconds = h.FireAtSeconds,
                        }),
                    ]
                    : null,
            CoordinationChannels = CoordinationChannelSnapshotMapper.ToSnapshotDictionary(CoordinationChannels),
            HeldDepartureAirports = HeldDepartureAirports.Count > 0 ? [.. HeldDepartureAirports] : null,
            ReleaseQueue =
                ReleaseQueue.Count > 0
                    ?
                    [
                        .. ReleaseQueue.Select(r => new ScheduledReleaseDto
                        {
                            Airport = r.Airport,
                            Callsign = r.Callsign,
                            FireAtSeconds = r.FireAtSeconds,
                        }),
                    ]
                    : null,
            ActiveTimers =
                ActiveTimers.Count > 0
                    ?
                    [
                        .. ActiveTimers.Select(t => new ActiveTimerDto
                        {
                            Id = t.Id,
                            Callsign = t.Callsign,
                            Message = t.Message,
                            FireAtSeconds = t.FireAtSeconds,
                            TotalSeconds = t.TotalSeconds,
                        }),
                    ]
                    : null,
            NextTimerId = NextTimerId,
            AsdexSafetyLogicConfigs = SnapshotAsdexSafetyLogicConfigs(),
            ActiveAsdexAlerts = SnapshotAsdexAlerts(),
            AsdexOppDirPairs = SnapshotAsdexOppDirPairs(),
            SuppressedLiveTraffic = SuppressedLiveTraffic.Count > 0 ? [.. SuppressedLiveTraffic.Order(StringComparer.Ordinal)] : null,
            ActiveRunways = SnapshotRunways(),
            ActiveRunwaysWithoutTriggers = SnapshotRunwaysWithoutTriggers(),
            DisconnectCoasts = SnapshotDisconnectCoasts(),
        };

    /// <summary>The per-facility configurations in ordinal facility order, or null when no facility has one.</summary>
    private Dictionary<string, AsdexSafetyLogicConfigDto>? SnapshotAsdexSafetyLogicConfigs()
    {
        ImmutableSortedDictionary<string, AsdexSafetyLogicConfig> configs = AsdexSafetyLogicConfigs;
        return configs.Count > 0 ? configs.ToDictionary(entry => entry.Key, entry => entry.Value.ToSnapshot(), StringComparer.Ordinal) : null;
    }

    /// <summary>The standing alerts, facility by facility then by id, or null when none stands.</summary>
    private List<AsdexSafetyAlertDto>? SnapshotAsdexAlerts()
    {
        ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, AsdexSafetyAlert>> standing = ActiveAsdexAlerts;
        List<AsdexSafetyAlertDto> dtos =
        [
            .. standing.SelectMany(facility =>
                facility.Value.Values.Select(a => new AsdexSafetyAlertDto
                {
                    FacilityId = facility.Key,
                    Id = a.Id,
                    Kind = a.Kind,
                    RunwayIds = [.. a.RunwayIds],
                    Callsigns = [.. a.Callsigns],
                    MessageLines = [.. a.MessageLines],
                    PlayAuralAlert = a.PlayAuralAlert,
                    GoAround = a.GoAround,
                    RunwayEnds = a.RunwayEnds is { } ends ? [.. ends] : null,
                })
            ),
        ];
        return dtos.Count > 0 ? dtos : null;
    }

    /// <summary>The opposite-direction pair memory, facility by facility then by key, or null when no pair is remembered.</summary>
    private List<AsdexOppDirPairDto>? SnapshotAsdexOppDirPairs()
    {
        ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, AsdexOppDirRaise?>> remembered = AsdexOppDirPairs;
        List<AsdexOppDirPairDto> dtos =
        [
            .. remembered.SelectMany(facility =>
                facility.Value.Select(pair => new AsdexOppDirPairDto
                {
                    FacilityId = facility.Key,
                    PairKey = pair.Key,
                    Kind = pair.Value?.Kind,
                    FirstCallsign = pair.Value?.FirstCallsign,
                    OrdinalFirstIsUser = pair.Value?.OrdinalFirstIsUser,
                    OrdinalSecondIsUser = pair.Value?.OrdinalSecondIsUser,
                })
            ),
        ];
        return dtos.Count > 0 ? dtos : null;
    }

    /// <summary>
    /// The coast set as snapshot DTOs, or null when nothing is coasting. The volatile property is read into a local
    /// once, so a tick landing between the emptiness check and the enumeration cannot straddle two sets.
    /// </summary>
    private List<DisconnectCoastDto>? SnapshotDisconnectCoasts()
    {
        ImmutableSortedDictionary<string, AircraftDisconnectCoast> coasts = DisconnectCoasts;
        if (coasts.Count == 0)
        {
            return null;
        }

        return
        [
            .. coasts.Select(c => new DisconnectCoastDto
            {
                Callsign = c.Key,
                Anchor = c.Value.Anchor,
                AnchorTrackDeg = c.Value.AnchorTrackDeg,
                AnchorGroundSpeed = c.Value.AnchorGroundSpeed,
                CoastStartSimSeconds = c.Value.CoastStartSimSeconds,
                Facets =
                [
                    .. c.Value.Facets.Select(f => new DisconnectCoastFacetDto
                    {
                        Scope = f.Scope,
                        FacilityId = f.FacilityId,
                        IsDrop = f.IsDrop,
                        DeadlineSimSeconds = f.DeadlineSimSeconds,
                        EramAnchor = f.EramAnchor?.ToSnapshot(),
                    }),
                ],
            }),
        ];
    }

    /// <summary>
    /// <see cref="ActiveRunways"/> as airport → token list, or null when it names none. Tokens come from
    /// <see cref="ActiveRunway.ToToken"/>, so a snapshot and the scenario sidecar share one spelling.
    /// </summary>
    private Dictionary<string, List<string>?>? SnapshotRunways()
    {
        Dictionary<string, List<string>?> byAirport = ActiveRunwayListParser.ToTokenLists(ActiveRunways);
        return byAirport.Count > 0 ? byAirport : null;
    }

    /// <summary>
    /// <see cref="ActiveRunwaysWithoutTriggers"/> as airport → token list, or null when it is the same as
    /// <see cref="ActiveRunways"/>. When they differ and it names no airport, the dictionary is empty.
    /// </summary>
    private Dictionary<string, List<string>?>? SnapshotRunwaysWithoutTriggers()
    {
        ActiveRunways withoutTriggers = ActiveRunwaysWithoutTriggers;
        return withoutTriggers.Equals(ActiveRunways) ? null : ActiveRunwayListParser.ToTokenLists(withoutTriggers);
    }
}

internal static partial class SimScenarioStateLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignoring the student's lowest worked level {Level}: {Reason}")]
    internal static partial void IgnoringTheStudentSLowestWorked(this ILogger logger, Exception ex, Pilot.AtcPositionLevel? level, string reason);
}
