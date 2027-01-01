using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Simulation.Replay;

/// <summary>
/// Drives a recording forward over a <see cref="SimulationEngine"/> — a whole range, one second, or one physics
/// sub-tick — by running the spine under a <see cref="ReplayHost"/>. It owns the <see cref="RecordedActionPump"/> its
/// stepping entry points advance through the action log; a range replay walks a caller-supplied list with a pump of
/// its own, so the two traversals never interfere.
///
/// That cursor state is the whole reason this is a separate object. It is meaningful only while a recording is
/// being replayed, whereas the <see cref="RunProfile"/> stays on the engine because members outside replay read it to
/// decide whether they may record an action, spawn generated traffic or run an AI brain — that describes the run the
/// engine is in, not this driver's bookkeeping. Each stepping call here runs under
/// <see cref="SimulationEngine.EnterReplay"/> and hands the previous profile back after.
///
/// The engine exposes every driver method as its own, so no caller names this type.
/// </summary>
internal sealed class ReplayDriver(SimulationEngine engine)
{
    private readonly SimulationEngine _engine = engine;

    private ReplayHost? _host;

    /// <summary>Whether a recording has been loaded and the pump positioned — replay stepping is a no-op until then.</summary>
    private bool IsArmed => _host is not null;

    /// <summary>
    /// Re-points the pump at the engine's current time after a snapshot restore. Without it a subsequent
    /// <see cref="OneSecond"/> would treat actions from t=0 onward as still pending and re-apply them on top of the
    /// restored state. This is what makes the hybrid pattern work: replay to load the scenario, restore to jump to a
    /// saved state, then step forward from there.
    /// </summary>
    public void ReseekAfterRestore(int restoredSeconds) => _host?.Pump.SeekTo(restoredSeconds);

    /// <summary>Arms the driver with an action log and positions the pump at <paramref name="seconds"/>.</summary>
    public void Arm(List<RecordedAction> actions, int seconds)
    {
        var pump = new RecordedActionPump(actions);
        pump.SeekTo(seconds);
        _host = new ReplayHost(_engine, pump, applier: null);
    }

    public void FromStartTo(int targetSeconds, List<RecordedAction> actions, Action<RecordedAction>? actionApplier) =>
        Range(0, targetSeconds, actions, actionApplier);

    public void FastForwardTo(int targetSeconds, List<RecordedAction> actions, Action<RecordedAction>? actionApplier)
    {
        SimScenarioState scenario = _engine.Scenario ?? throw new InvalidOperationException("FastForwardTo requires a loaded scenario");
        int currentSeconds = (int)scenario.ElapsedSeconds;
        if (targetSeconds <= currentSeconds)
        {
            throw new ArgumentException(
                $"FastForwardTo cannot rewind: current={currentSeconds}s target={targetSeconds}s. "
                    + "Use ReplayFromStartTo or restore from a snapshot to go backward.",
                nameof(targetSeconds)
            );
        }
        Range(currentSeconds, targetSeconds, actions, actionApplier);
        Arm(actions, targetSeconds);
    }

    public void Range(int startSeconds, int targetSeconds, List<RecordedAction> actions, Action<RecordedAction>? actionApplier)
    {
        if (startSeconds == 0)
        {
            _engine.PositionSelections.Clear();
            _engine.Attendance.Clear();
            _engine.Strips.ClearSession();
            _engine.Tdls.ClearSession();
            _engine.TowerListTracker.ClearSession();
            _engine.CrrGroups.Clear();
            // A clear is a change: the host's next drain re-sends the (now empty) list to clients that still hold the run's.
            _engine.MarkEramCrrGroupsChanged();
            _engine.EramRoomSettings.Clear();
            _engine.EramSectorMessages.Clear();
            _engine.EramWeatherReports.Clear();

            // The coordination channels need no clear: the load's before-presets callback runs InitializeFromArtcc, which replaces every
            // channel whole — items, NextSequence and receivers — from the ARTCC, and a recording that carries no
            // ARTCC has no channels for a verb to have minted into. The tower lists above need the clear even though
            // that same init rebuilds their airports, because the dwell entries are session state the proximity step
            // owns rather than anything the ARTCC decides. The CRR groups are the same shape: nothing but a recorded
            // LF makes one, so a run replayed from zero has to start with none, and the conflict-alert settings — nothing but a
            // recorded CA entry changes them — start at the defaults.

            // The scenario load put its immediate aircraft in the world without the spawn hooks, and the clear above
            // has just emptied what an earlier pass queued. Running them here — in the world's insertion order, at
            // elapsed 0 — is what stamps a load-time departure's PDC at the second and under the id the live run gave
            // it, rather than one second late from the next tick's catch-up sweep. A no-op when the run carries no
            // TDLS configuration. A shadow already in the world gets no hooks, as it got none when it spawned. These run
            // before the replay profile is entered, through AfterLoadedAircraftPlaced, which never plans a push stand.
            foreach (AircraftState aircraft in _engine.World.GetSnapshot())
            {
                if (!aircraft.IsShadow)
                {
                    _engine.AfterLoadedAircraftPlaced(aircraft);
                }
            }
        }

        using (_engine.EnterReplay())
        {
            // A range replay walks the caller's list with its own pump, leaving the driver's stepping pump
            // untouched — the two are independent traversals of the log.
            var host = new ReplayHost(_engine, new RecordedActionPump(actions), actionApplier);
            if (startSeconds == 0)
            {
                // Actions at t=0 land before the first second: spawns first, then settings and immediate commands.
                host.ApplyPreTickRecordedActions(0);
                host.ApplyRecordedActionsThrough(0);
                _engine.PublishAiStaffing();
            }
            else
            {
                host.Pump.SeekTo(startSeconds);
            }

            // The range starts where the caller says it does, whatever the engine's clock read before.
            SimScenarioState scenario = _engine.Scenario!;
            scenario.ElapsedSeconds = startSeconds;

            for (int t = startSeconds + 1; t <= targetSeconds; t++)
            {
                _engine.RunSecond(host);
            }
        }
    }

    /// <summary>
    /// What the live room has in place before its t=0 presets dispatch, in the server's order (roster, then the ARTCC
    /// state, then the aircraft): the student position, the resolved ATC roster and what
    /// <see cref="SimulationEngine.InitializeFromArtcc"/> builds. A preset reads them as the live room did, so an
    /// <c>AS {tcp}</c> preset resolves its TCP and finds its coordination lists.
    /// </summary>
    private void RestorePositionsAndArtccState(SessionRecording recording, SimScenarioState scenario)
    {
        // The scenario JSON does not carry the resolved runtime student position (the server sets it
        // at load via InitializeTrackPositions). Restore it from the recording so CanInitiateWithStudent,
        // proactive check-ins, and Class B/C boundary holds replay as they did live.
        if (recording.StudentPositionState is { } studentPosition)
        {
            scenario.StudentPosition = studentPosition.Position;
            scenario.StudentTcp = studentPosition.Tcp;
            _engine.World.StudentTcp = studentPosition.Tcp;
            scenario.StudentPositionType = studentPosition.PositionType;
            scenario.IsStudentTowerPosition = studentPosition.IsTowerPosition;
        }

        // Same reason for the resolved ATC roster: the scenario's atc entries are unresolved, so without this the
        // deferred autotrack pass has nothing to match a departure's airport against. Fresh objects on every replay —
        // the client scrubs by calling Replay on one SessionRecording many times.
        if (recording.InitialAtcPositions is { } roster)
        {
            scenario.AtcPositions = [.. roster.Select(ResolvedAtcPosition.FromSnapshot)];
        }

        // The controller-AI configuration the live session ran with: the replay never runs the brains, but publishes the positions
        // they staffed (SimulationEngine.TickControllerAi), so pilots call the positions they called live.
        if (recording.InitialControllerAi is { } controllerAi)
        {
            scenario.ControllerAi = ControllerAiConfig.FromSnapshot(controllerAi);
        }

        // The strip bays, TDLS facility configurations, coordination channels and tower list airports the presets, the
        // mutations and the tick steps assume exist: the server's load builds them from the ARTCC, and the config and the
        // student position it needs are restored above. They survive the ClearSession the replay's range runs at t=0
        // because that clears the session only — TdlsState spares Configs, FlightStripState spares Bays and
        // TowerListTracker spares its airports.
        _engine.InitializeFromArtcc();
    }

    public void To(SessionRecording recording, double targetSeconds, Action<SimScenarioState> configureAfterLoad)
    {
        _engine.TickTimings?.Clear();

        // The replay holds its own pins on the recording's grids for as long as this scenario runs, so a grid a recorded
        // weather change names later is still registered when the change attaches it, whatever registers elsewhere meanwhile.
        // The pins are taken before the load, which releases the scenario's previous pins: taken after, an eviction between
        // the two steps could drop the grid the recording is about to re-pin.
        WindGridPins? pins = recording.WindGridPins?.Repin();

        // The bundled ARTCC config (TrackResolver's TCP/ERAM fallback for AS commands targeting positions outside the
        // scenario's StudentTcp/AtcPositions) and the towered set the live room built from every config it loaded — a
        // recording made before the entry existed rebuilds the set from the one config it bundles. Both are in place before
        // the scenario's presets dispatch, as they were live, with the active runways the session started on, so a preset
        // reads them as the live room did.
        ArtccConfigRoot? artccConfig = BundledArtccConfig(recording);
        ToweredAirports towered = recording.ToweredAirportIds is { } toweredIds
            ? ToweredAirports.FromIds(toweredIds)
            : ToweredAirports.From(artccConfig is { } config ? [config] : []);
        ActiveRunways initialActiveRunways =
            ActiveRunwayListParser.ReadStored(recording.InitialActiveRunways, "the recording's initial active runways", _engine.Logger)
            ?? ActiveRunways.Empty;
        try
        {
            _engine.LoadScenario(
                recording.ScenarioJson,
                recording.RngSeed,
                recording.SessionStartUtc ?? SimScenarioState.ProcessDayUtc,
                scenario =>
                {
                    scenario.ArtccConfig = artccConfig;
                    scenario.ToweredAirports = towered;
                    scenario.ActiveRunways = initialActiveRunways;
                    scenario.ActiveRunwaysWithoutTriggers = initialActiveRunways;
                    scenario.InitialActiveRunways = initialActiveRunways;
                    // The recording's own turn model, set before any preset dispatched during the load turns an aircraft.
                    scenario.TurnModel = recording.TurnModel;
                    // The recording's own collision switch, so a session recorded without it replays with no collision.
                    scenario.RadioCollisions = recording.RadioCollisions;
                    // The recording's own way of giving beacon codes, which the load reads to draw the spawn codes.
                    scenario.BeaconAllocation = recording.BeaconAllocation;
                    RestorePositionsAndArtccState(recording, scenario);
                }
            );
        }
        catch
        {
            pins?.Dispose();
            throw;
        }

        _engine.Scenario?.ReplaceWindGridPins(pins);

        if (_engine.Scenario is not null)
        {
            configureAfterLoad(_engine.Scenario);
        }

        // Apply weather if present
        if (recording.WeatherJson is not null)
        {
            _engine.ApplyWeatherJson(recording.WeatherJson);
            _engine.Scenario?.MetarReissuanceEnabled = recording.MetarReissuanceEnabled;
        }

        // FAS-reduction variety was captured from the recording's initial snapshot: on for
        // sessions recorded with the feature, off for pre-feature recordings so they re-simulate
        // with the original uniform slow-down.
        _engine.Scenario?.FinalApproachSpeedVarietyEnabled = recording.FinalApproachSpeedVarietyEnabled;

        FromStartTo((int)targetSeconds, recording.Actions, actionApplier: null);

        // Store the replay cursor so OneSecond() can continue from here.
        Arm(recording.Actions, (int)targetSeconds);
    }

    /// <summary>
    /// The recording's bundled ARTCC config; null for an older recording without the bundle (callers can set it manually) or
    /// one whose bundle does not deserialize, which is logged and leaves the replay to scenario-only resolution.
    /// </summary>
    private ArtccConfigRoot? BundledArtccConfig(SessionRecording recording)
    {
        if (recording.ArtccConfigJson is not { } artccJson)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ArtccConfigRoot>(artccJson, RecordingJsonOptions.Default);
        }
        catch (JsonException ex)
        {
            _engine.Logger.FailedToDeserializeBundledArtccConfigReplay(ex);
            return null;
        }
    }

    public void OneSecond()
    {
        if (_engine.Scenario is null || _host is not { } host)
        {
            return;
        }

        using (_engine.EnterReplay())
        {
            _engine.RunSecond(host);
        }
    }

    /// <summary>
    /// One physics sub-tick. The second opens on the first sub-tick and closes on the fourth, so four calls from an
    /// integer second run the same segments as <see cref="OneSecond"/>. Every segment runs with the clock at the
    /// integer second being simulated, the clock <see cref="SimulationEngine.RunSecond"/> gives them all, so a delayed
    /// spawn, a timed preset or a trigger due at that second fires in it on both paths. Between calls the clock reads
    /// the quarter second just reached, so a caller stepping by quarters sees it advance by a quarter each time.
    /// </summary>
    public void OneSubTick()
    {
        SimScenarioState? scenario = _engine.Scenario;
        if (scenario is null || _host is not { } host)
        {
            return;
        }

        const double eps = 1e-9;
        double prev = scenario.ElapsedSeconds;
        double subDelta = 1.0 / SimulationEngine.PhysicsSubTickRate;
        double next = prev + subDelta;

        // "We just started a new integer second" — the previous ElapsedSeconds
        // sat exactly on an integer, so this sub-tick is the first of four.
        bool atSecondStart = Math.Abs(prev - Math.Round(prev)) < eps;

        // "We just finished an integer second" — the new ElapsedSeconds lands
        // exactly on an integer, so this sub-tick is the last of four.
        bool atSecondEnd = Math.Abs(next - Math.Round(next)) < eps;

        // The integer second this sub-tick belongs to: the one it closes on.
        double second = Math.Floor(prev + eps) + 1;
        int subTick = (int)Math.Round((next - Math.Floor(prev + eps)) / subDelta) - 1;

        using (_engine.EnterReplay())
        {
            scenario.ElapsedSeconds = second;

            if (atSecondStart)
            {
                _engine.OpenSecond(host);
                _engine.RunPrePhysics(host);
            }

            _engine.RunPhysicsSubTick(subDelta, subTick);

            if (atSecondEnd)
            {
                _engine.RunPostPhysics(host);
                _engine.RunEndOfSecond(host);
            }
        }

        // The integer itself on the fourth sub-tick, which also snaps away any floating-point drift across the four.
        scenario.ElapsedSeconds = atSecondEnd ? second : next;
    }
}

internal static partial class ReplayDriverLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to deserialize bundled ArtccConfig; replay will fall back to scenario-only resolution"
    )]
    internal static partial void FailedToDeserializeBundledArtccConfigReplay(this ILogger logger, Exception ex);
}
