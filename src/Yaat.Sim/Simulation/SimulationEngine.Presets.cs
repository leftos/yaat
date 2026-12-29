using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Simulation;

// Scenario-authored timing: the release queue, timers, timed presets and global commands.
public sealed partial class SimulationEngine
{
    private void ProcessReleaseQueue()
    {
        SimScenarioState scenario = Scenario!;
        if (scenario.ReleaseQueue.Count == 0)
        {
            return;
        }

        var due = scenario.ReleaseQueue.Where(r => scenario.ElapsedSeconds >= r.FireAtSeconds).OrderBy(r => r.FireAtSeconds).ToList();
        if (due.Count == 0)
        {
            return;
        }

        scenario.ReleaseQueue.RemoveAll(r => scenario.ElapsedSeconds >= r.FireAtSeconds);

        foreach (ScheduledRelease? r in due)
        {
            HeldReleaseResult result = HeldReleaseService.Release(scenario, World, World.Rng, r.Callsign ?? r.Airport, null);
            if (result.Success)
            {
                EmitTerminal("System", r.Callsign ?? "", $"[HFR] {result.Message}");
            }
        }
    }

    /// <summary>
    /// Fires due TIMER countdowns (set via the TIMER command). Mirrors <see cref="ProcessReleaseQueue"/>:
    /// timers are gated on <see cref="SimScenarioState.ElapsedSeconds"/> so they count in sim time
    /// (paused with the sim, scaled by sim rate). On expiry each emits a green SAY-style terminal
    /// entry — the free-text message, or "timer expired" when none was given. Per-aircraft timers
    /// whose aircraft has been deleted are dropped silently so they never attribute a SAY to a gone
    /// aircraft. A timer reminder is not a radio call, so it never goes on the frequency meter.
    /// </summary>
    private void ProcessTimers()
    {
        SimScenarioState scenario = Scenario!;
        if (scenario.ActiveTimers.Count == 0)
        {
            return;
        }

        scenario.ActiveTimers.RemoveAll(t => t.Callsign is not null && World.FindAircraft(t.Callsign) is null);

        var due = scenario.ActiveTimers.Where(t => scenario.ElapsedSeconds >= t.FireAtSeconds).OrderBy(t => t.FireAtSeconds).ToList();
        if (due.Count == 0)
        {
            return;
        }

        scenario.ActiveTimers.RemoveAll(t => scenario.ElapsedSeconds >= t.FireAtSeconds);

        foreach (ActiveTimer? t in due)
        {
            string message = string.IsNullOrWhiteSpace(t.Message) ? "timer expired" : t.Message;
            AddEntryWithoutMetering(new TerminalEntry("Say", t.Callsign ?? ActiveTimer.GlobalCallsign, message));
        }
    }

    /// <summary>
    /// Auto-issues a takeoff clearance to released hold-for-release ground departures once they are
    /// holding short of their departure runway, after a short deterministic tower-readback jitter. Solo rooms only: in an
    /// RPO room a released departure is released and nothing more, and leaves on the RPO's takeoff clearance or its preset.
    /// </summary>
    internal void ProcessReleasedGroundDepartures()
    {
        SimScenarioState scenario = Scenario!;
        foreach (AircraftState ac in World.GetSnapshot())
        {
            if (!ac.Ground.ReleasedForDeparture)
            {
                continue;
            }

            if (!scenario.SoloTrainingMode)
            {
                ac.Ground.ReleasedForDeparture = false;
                LogReleasedInRpoRoom(ac.Callsign);
                continue;
            }

            // A takeoff clearance it already has (a held preset CTO that fired on the release) launched it: the release
            // has nothing left to clear.
            if ((ac.Phases?.DepartureClearance is not null) || !ac.IsOnGround)
            {
                ac.Ground.ReleasedForDeparture = false;
                continue;
            }

            // Only once it has reached the hold-short line of its departure runway, or is lined up on it as a runway spawn
            // that asked the radar student for its release. Any other released departure the controller lines up waits
            // for the controller's own takeoff clearance.
            if (!IsAtItsDepartureRunway(ac))
            {
                continue;
            }

            if (scenario.ElapsedSeconds - ac.Ground.ReleasedAtSeconds < ReleaseAutoCtoJitterSeconds(ac.Callsign))
            {
                continue;
            }

            ac.Ground.ReleasedForDeparture = false;
            AutoIssueTakeoffClearance(ac, "[HFR] Released — cleared for takeoff");
        }
    }

    /// <summary>Logs at Debug that <paramref name="callsign"/> was released in an RPO room, with no automatic takeoff clearance.</summary>
    private void LogReleasedInRpoRoom(string callsign) => _logger.ReleasedInAnRPORoomNo(callsign);

    /// <summary>Per aircraft, the last reason the simulated tower logged for keeping its departure waiting; logging only, never sim state.</summary>
    private readonly Dictionary<string, string> _simulatedTowerWaitReasons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The silent simulated tower's departures: in a solo room where the tower at the aircraft's airport is simulated
    /// (<see cref="PilotContactRoster.TowerIsSimulatedAt"/>), a ground departure the student transferred
    /// (<see cref="AircraftGroundOps.LeftStudentFrequencyAtSeconds"/>) is cleared for takeoff once it is at its departure
    /// runway, <see cref="SimulatedTowerCtoDelaySeconds"/> after the transfer, and the runway is clear
    /// (<see cref="SimulatedTowerRunwayGuard"/>); while it is not, the departure waits and is checked again next second. A
    /// departure that was not transferred holds; one held for release or released is left to the hold-for-release path.
    /// Reads only snapshotted state and the memoized roster, records nothing and draws no RNG, so every run kind re-derives
    /// the clearance.
    /// </summary>
    private void ProcessSimulatedTowerDepartures()
    {
        SimScenarioState scenario = Scenario!;
        if (!scenario.SoloTrainingMode)
        {
            return;
        }

        List<AircraftState> traffic = World.GetSnapshot();
        foreach (AircraftState ac in traffic)
        {
            if (!IsDueForSimulatedTowerTakeoff(ac, scenario))
            {
                continue;
            }

            if (RunwaySpawnCall.RunwayOf(ac) is not { } runway)
            {
                LogSimulatedTowerWait(ac.Callsign, "no departure runway");
                continue;
            }

            AirportGroundLayout? layout = ac.Ground.Layout ?? ResolveGroundLayout(ac);
            if (
                SimulatedTowerRunwayGuard.ReasonToWait(
                    new TowerTakeoff(ac, runway, IntendedTakeoffOf(ac)),
                    traffic,
                    layout,
                    scenario.ElapsedSeconds
                ) is
                { } reason
            )
            {
                LogSimulatedTowerWait(ac.Callsign, reason);
                continue;
            }

            _simulatedTowerWaitReasons.Remove(ac.Callsign);
            AutoIssueTakeoffClearance(ac, $"[Sim tower] Cleared for takeoff, runway {runway.Designator}");
        }
    }

    /// <summary>
    /// A ground departure with no takeoff clearance, outside the hold-for-release path, transferred by the student at least
    /// <see cref="SimulatedTowerCtoDelaySeconds"/> ago, at its departure runway, where the tower is simulated.
    /// </summary>
    private static bool IsDueForSimulatedTowerTakeoff(AircraftState ac, SimScenarioState scenario) =>
        ac.IsOnGround
        && !HasTakeoffClearance(ac)
        && !ac.Ground.HeldForRelease
        && !ac.Ground.ReleasedForDeparture
        && (ac.Ground.LeftStudentFrequencyAtSeconds is { } stamp)
        && (scenario.ElapsedSeconds >= stamp + SimulatedTowerCtoDelaySeconds(ac.Callsign))
        && IsAtItsDepartureRunway(ac)
        && scenario.PilotContacts.TowerIsSimulatedAt(PilotContactRoster.SurfaceAirportOf(ac));

    /// <summary>
    /// A takeoff clearance stored for the taxi, or one given at the bar or lined up that the phase has not acted on yet: a
    /// clearance issued earlier this second (the hold-for-release path's, or the controller's between ticks) satisfies the
    /// current phase's requirement, and the phase moves on only in the physics step.
    /// </summary>
    private static bool HasTakeoffClearance(AircraftState ac) =>
        (ac.Phases?.DepartureClearance is not null) || (ac.Phases?.CurrentPhase?.Requirements.Any(r => r.IsSatisfied) ?? false);

    /// <summary>Logs why the simulated tower keeps a departure waiting, once per aircraft each time the reason changes.</summary>
    private void LogSimulatedTowerWait(string callsign, string reason)
    {
        if (_simulatedTowerWaitReasons.TryGetValue(callsign, out string? last) && (last == reason))
        {
            return;
        }

        _simulatedTowerWaitReasons[callsign] = reason;
        _logger.SimTowerWaitsForItsTakeoff(callsign, reason);
    }

    private static bool IsAtItsDepartureRunway(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase hs => hs.HoldShort.Reason == HoldShortReason.DestinationRunway,
            LinedUpAndWaitingPhase => HasItsRelease(aircraft),
            _ => false,
        };

    /// <summary>
    /// A runway spawn that asked the radar student for its release (<see cref="RunwaySpawnCall.TryRequestRelease"/>) and had
    /// its <see cref="PilotPendingRequestKind.Release"/> request answered by <c>REL</c> or <c>HFROFF</c>, or one released
    /// through the hold-for-release spawn gate (<see cref="AircraftGroundOps.ReleasedAtSpawnGate"/>), which departs the same way.
    /// </summary>
    private static bool HasItsRelease(AircraftState aircraft) =>
        (aircraft.Ground.InitialCallup == InitialCallupPlan.RunwayNoPreset)
        && (
            aircraft.Ground.ReleasedAtSpawnGate
            || (aircraft.PendingPilotRequest is { Kind: PilotPendingRequestKind.Release, ResponseState: PilotPendingRequestResponseState.Satisfied })
        );

    /// <summary>
    /// Clears a runway spawn with no preset for takeoff at its lined-up call point when the student does not work the tower
    /// there (<see cref="PilotContactRoster.StudentWorksTowerAt"/>) and either its field has a tower or it flies VFR
    /// (<see cref="RunwaySpawnCall"/>), in a solo room only: the simulated tower sends it off, or a VFR pilot at an
    /// untowered field departs on its own, scripted, so the existing airborne check-in calls the student. Flying IFR at an
    /// untowered field it asks a radar student (APP or CTR) for its release, and under any other student it waits, lined
    /// up, for a takeoff clearance (<c>CTO</c>) from whoever works the overlying approach or center (the student, or the
    /// RPO in an RPO room). An IFR spawn at an untowered field released through the hold-for-release spawn gate needs no release
    /// request: lined up in a solo room, it starts the released departure's clock (<see cref="ProcessReleasedGroundDepartures"/>)
    /// at once (<see cref="StartSpawnGateRelease"/>). Closes the call-up decision of every such spawn that has left its
    /// lined-up position or whose student works the tower there, so <see cref="IsRunwaySpawnFieldTowered"/> stops
    /// evaluating it.
    /// </summary>
    internal void ProcessRunwaySpawnAutoTakeoffs()
    {
        SimScenarioState scenario = Scenario!;
        foreach (AircraftState ac in World.GetSnapshot())
        {
            if ((ac.Ground.InitialCallup != InitialCallupPlan.RunwayNoPreset) || ac.Ground.InitialCallupDecisionProcessed)
            {
                continue;
            }

            // A runway spawn held for release (lined up where its runway has no bar) gets no takeoff clearance while held: its
            // decision stays open until the release, which lets it depart as one released through the spawn gate.
            if (ac.Ground.HeldForRelease)
            {
                continue;
            }

            if (ShouldCloseDecision(ac, StudentWorksTowerAtRunwayOf(ac, scenario)))
            {
                ac.Ground.InitialCallupDecisionProcessed = true;
                continue;
            }

            if (IsUntoweredIfrReleasedAtSpawnGate(ac))
            {
                StartSpawnGateRelease(ac, scenario);
                continue;
            }

            TryAutoTakeoffAtCallPoint(ac, scenario);
        }
    }

    /// <summary>
    /// Whether an open runway-spawn call-up decision closes with nothing to do: the student works the tower there, or the
    /// spawn is no longer lined up.
    /// </summary>
    private static bool ShouldCloseDecision(AircraftState aircraft, bool studentWorksTower) =>
        studentWorksTower || (aircraft.Phases?.CurrentPhase is not LinedUpAndWaitingPhase);

    /// <summary>Whether the student works the tower at the airport of the runway the aircraft is on (<see cref="RunwaySpawnCall.RunwayOf"/>).</summary>
    private static bool StudentWorksTowerAtRunwayOf(AircraftState aircraft, SimScenarioState scenario) =>
        scenario.PilotContacts.StudentWorksTowerAt(RunwaySpawnCall.RunwayOf(aircraft)?.AirportId);

    private bool IsUntoweredIfrReleasedAtSpawnGate(AircraftState aircraft) =>
        aircraft.Ground.ReleasedAtSpawnGate && !aircraft.FlightPlan.IsVfr && !IsRunwaySpawnFieldTowered(aircraft);

    /// <summary>
    /// At its lined-up call point, a runway spawn at a towered field, or a VFR one at an untowered field, closes its
    /// call-up decision and, in a solo room, is cleared for takeoff by the simulated tower or departs on its own.
    /// </summary>
    private void TryAutoTakeoffAtCallPoint(AircraftState aircraft, SimScenarioState scenario)
    {
        if (!RunwaySpawnCall.IsAtAutoTakeoffPoint(aircraft, StudentWorksTowerAtRunwayOf(aircraft, scenario)))
        {
            return;
        }

        // At an untowered field an IFR spawn asks a radar student for its release; under any other student it waits, lined
        // up, for a takeoff clearance from whoever works the overlying approach or center.
        bool towered = IsRunwaySpawnFieldTowered(aircraft);
        if (!towered && !aircraft.FlightPlan.IsVfr)
        {
            return;
        }

        // The takeoff clearance takes the lined-up call's place: the phase must not make it this tick. In an RPO room
        // nothing departs on its own (the simulated tower and the VFR self-departure are solo-room stand-ins), so the
        // decision closes with no call and no clearance, and the spawn waits lined up for the RPO's takeoff clearance.
        aircraft.Ground.InitialCallupDecisionProcessed = true;
        aircraft.HasAnnouncedLinedUpReady = true;
        if (!scenario.SoloTrainingMode)
        {
            _logger.LinedUpInAnRPORoom(aircraft.Callsign);
            return;
        }

        AutoIssueTakeoffClearance(
            aircraft,
            towered ? "[Auto] Towered field — cleared for takeoff by the simulated tower" : "[Auto] Untowered field — VFR departure on its own"
        );
    }

    /// <summary>
    /// Whether a <see cref="InitialCallupPlan.RunwayNoPreset"/> runway spawn whose call is still open, lined up under a
    /// student who does not work the tower there, sits at a towered field (<see cref="AiPositionResolver.IsTowered"/>); false
    /// for every other aircraft, so the config is read only for them.
    /// </summary>
    private bool IsRunwaySpawnFieldTowered(AircraftState aircraft) =>
        (aircraft.Ground.InitialCallup == InitialCallupPlan.RunwayNoPreset)
        && !aircraft.Ground.InitialCallupDecisionProcessed
        && (aircraft.Phases?.CurrentPhase is LinedUpAndWaitingPhase)
        && (Scenario is { ArtccConfig: { } config } scenario)
        && (RunwaySpawnCall.RunwayOf(aircraft) is { } runway)
        && !scenario.PilotContacts.StudentWorksTowerAt(runway.AirportId)
        && AiPositionResolver.IsTowered(config, runway.AirportId);

    /// <summary>
    /// A lined-up IFR runway spawn at an untowered field released through the hold-for-release spawn gate makes no release
    /// request and no lined-up call. In a solo room it departs as one that asked and got <c>REL</c> now would, on the
    /// line-up-and-wait auto-clearance after the released departure's tower jitter; in an RPO room nothing departs on its
    /// own, so it waits lined up for the RPO's takeoff clearance.
    /// </summary>
    private void StartSpawnGateRelease(AircraftState aircraft, SimScenarioState scenario)
    {
        aircraft.Ground.InitialCallupDecisionProcessed = true;
        aircraft.HasAnnouncedLinedUpReady = true;
        if (!scenario.SoloTrainingMode)
        {
            _logger.ReleasedAtTheSpawnGateIn(aircraft.Callsign);
            return;
        }

        aircraft.Ground.ReleasedForDeparture = true;
        aircraft.Ground.ReleasedAtSeconds = scenario.ElapsedSeconds;
        _logger.ReleasedAtTheSpawnGateThe(aircraft.Callsign);
    }

    /// <summary>
    /// Deterministic 5–20 s tower-readback jitter from the callsign (<see cref="DeterministicHash"/> with no salt;
    /// replay-safe, no RNG state).
    /// </summary>
    internal static double ReleaseAutoCtoJitterSeconds(string callsign) =>
        HeldReleaseService.MinGroundReleaseAutoCtoJitterSeconds
        + (DeterministicHash.Fnv1a("", callsign) % HeldReleaseService.GroundReleaseAutoCtoJitterRangeSeconds);

    /// <summary>The shortest pause between the student's transfer and the simulated tower's takeoff clearance, seconds.</summary>
    internal const int MinSimulatedTowerCtoDelaySeconds = 5;

    /// <summary>How many whole seconds past <see cref="MinSimulatedTowerCtoDelaySeconds"/> the pause can run (5 to 20 s inclusive).</summary>
    internal const uint SimulatedTowerCtoDelayRangeSeconds = 16;

    /// <summary>Salt for the simulated-tower delay draw, so it is not correlated with the other per-callsign draws.</summary>
    private const string SimulatedTowerCtoSalt = "simulated-tower-cto:";

    /// <summary>
    /// The pause between the student's transfer and the simulated tower's takeoff clearance: a fixed 5 to 20 s per aircraft
    /// from its callsign (<see cref="DeterministicHash"/>; replay-safe, no RNG state).
    /// </summary>
    internal static int SimulatedTowerCtoDelaySeconds(string callsign) =>
        MinSimulatedTowerCtoDelaySeconds + (int)(DeterministicHash.Fnv1a(SimulatedTowerCtoSalt, callsign) % SimulatedTowerCtoDelayRangeSeconds);

    private static ParseResult<CompoundCommand> ParseAutoTakeoffClearance(AircraftState aircraft) =>
        CommandParser.ParseCompound("CTO", aircraft.FlightPlan.Route, ctx: FixResolutionContext.From(aircraft.FlightPlan));

    /// <summary>What <see cref="AutoIssueTakeoffClearance"/> would instruct <paramref name="aircraft"/>, with the route it resolves.</summary>
    private static IntendedDeparture? IntendedTakeoffOf(AircraftState aircraft)
    {
        ClearedForTakeoffCommand? cto = ParseAutoTakeoffClearance(aircraft)
            .Value?.Blocks.SelectMany(block => block.Commands)
            .OfType<ClearedForTakeoffCommand>()
            .FirstOrDefault();
        return cto is null
            ? null
            : new IntendedDeparture(cto.Departure, DepartureClearanceHandler.ResolveDepartureRoute(cto.Departure, aircraft, cto.AssignedAltitude));
    }

    private void AutoIssueTakeoffClearance(AircraftState aircraft, string systemNote)
    {
        ParseResult<CompoundCommand> parsed = ParseAutoTakeoffClearance(aircraft);
        if (!parsed.IsSuccess)
        {
            _logger.AutoCTOParseFailedForReleased(aircraft.Callsign);
            return;
        }

        AirportGroundLayout? groundLayout = aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft);
        var ctx = new DispatchContext
        {
            GroundLayout = groundLayout,
            Rng = World.Rng,
            Weather = World.Weather,
            FindAircraft = FindAircraft,
            ListAircraft = () => World.GetSnapshot(),
            ValidateDctFixes = Scenario!.ValidateDctFixes,
            AutoCrossRunwayMode = Scenario!.AutoCrossRunwayMode,
            SoloTrainingMode = Scenario!.SoloTrainingMode,
            SoloRpoCommandsAllowed = Scenario!.SoloRpoCommandsAllowed,
            RpoShowPilotSpeech = Scenario!.RpoShowPilotSpeech,
            TerminalEmitter = AddTerminalEntry,
            AwaitReadbacks = null,
            PilotRetuned = null,
            ArtccConfig = Scenario!.ArtccConfig,
            AsdexSafetyLogicConfigs = Scenario!.AsdexSafetyLogicConfigs,
            ToweredAirports = Scenario!.ToweredAirports,
            ActiveRunways = Scenario!.ActiveRunways,
            ScenarioElapsedSeconds = Scenario!.ElapsedSeconds,
            SessionStartUtc = Scenario!.SessionStartUtc,
            PreserveConditionals = false,
            // The takeoff clearance is issued by the automated tower, not by the student (who only
            // lifted the hold-for-release). It is not the student establishing two-way comms, so it
            // must not mark initial contact — the departure still checks in after takeoff.
            IsScenarioScripted = true,
            IsControllerAi = false,
            FacilityHint = Scenario?.StudentPosition?.FacilityId,
            StudentPosition = Scenario?.StudentPosition,
            LayoutForAirport = ResolveAirportLayout,
            SpeechContextFor = ac => PilotSpeechContextFor(ac, ac.HasControllerAcknowledgedInitialContact),
            ScriptedArm = ScriptedArmFor(null),
        };
        CommandDispatcher.DispatchCompound(parsed.Value!, aircraft, ctx);
        // The pilot's "ready for departure" call is answered even though the automated tower issued the
        // clearance — without this the request stays open and the pilot re-announces it every 120 s from
        // the air. No frequency-gate release / read-back / evaluator scoring: the student didn't speak.
        PilotRequestTracker.ApplyControllerResponse(aircraft, parsed.Value!, Scenario!.ElapsedSeconds);
        EmitTerminal("System", aircraft.Callsign, systemNote);
    }

    /// <summary>
    /// A due timed preset whose first block (what the dispatcher applies now) would clear a departure held for release onto
    /// its runway (<see cref="HeldReleaseService.IsRunwayEntryCommand"/>, the commands the hold-for-release gate refuses)
    /// stays queued while the hold lasts and fires once the departure is released (REL or HFROFF), rather than being refused
    /// and dropped. A later block waits for the release in the aircraft's command queue (<c>FlightPhysics.WaitsForRelease</c>),
    /// so a preset that taxis first dispatches on time.
    /// </summary>
    private static bool IsHeldUntilRelease(AircraftState aircraft, ParseResult<CompoundCommand> parsed) =>
        aircraft.Ground.HeldForRelease
        && (parsed is { IsSuccess: true, Value.Blocks: [ParsedBlock first, ..] })
        && first.Commands.Any(HeldReleaseService.IsRunwayEntryCommand);

    /// <summary>
    /// Where a timed preset fires among an aircraft's presets due in the same second: the later-listed first, the order
    /// the timed-preset walk has always used (<see cref="ProcessTimedPresets"/>). Lower fires first.
    /// </summary>
    /// <param name="listIndex">The preset's place in the list.</param>
    /// <returns>The rank.</returns>
    internal static int TimedPresetRank(int listIndex) => -listIndex;

    /// <summary>
    /// Where a preset fires among an aircraft's presets due in the same second: an offset-0 preset at spawn in list order
    /// (<see cref="DispatchImmediatePresets"/>), a timed one by <see cref="TimedPresetRank"/>. Lower fires first. The Flight
    /// Strip Editor orders one second's strip steps and DA presets by it, and writes its own steps so they fire in order.
    /// </summary>
    /// <param name="timeOffset">The preset's time offset, in seconds after spawn.</param>
    /// <param name="listIndex">The preset's place in the aircraft's preset list.</param>
    /// <returns>The rank.</returns>
    internal static int SameSecondPresetRank(int timeOffset, int listIndex) => (timeOffset > 0) ? TimedPresetRank(listIndex) : listIndex;

    /// <summary>
    /// The second, after spawn, a preset's bare <c>WAIT</c> payload fires. A preset dispatched in a tick's pre-physics (a
    /// timed one, or an offset-0 one of an aircraft with a spawn delay, dispatched at its spawn) fires before that second's
    /// physics, which already counts the wait down, so the payload fires in the wait's last counted second (offset + wait
    /// - 1); an offset-0 preset of an aircraft loaded with the scenario is dispatched before the first second, so its
    /// payload fires at the wait. A payload fires in physics, after every preset of its second.
    /// </summary>
    /// <param name="presetOffset">The preset's time offset.</param>
    /// <param name="waitSeconds">The wait, in whole seconds rounded up.</param>
    /// <param name="spawnsAtLoad">Whether the aircraft spawns at load (<see cref="SpawnsAtLoad"/>).</param>
    /// <returns>The firing second.</returns>
    internal static int WaitPayloadFiringSecond(int presetOffset, int waitSeconds, bool spawnsAtLoad) =>
        (waitSeconds <= 0) ? presetOffset
        : ((presetOffset > 0) || (!spawnsAtLoad)) ? presetOffset + waitSeconds - 1
        : waitSeconds;

    /// <summary>
    /// Whether an aircraft spawns at load: an aircraft the scenario loader does not queue for a delayed spawn;
    /// <see cref="ScenarioLoader"/> queues only <c>SpawnDelaySeconds &gt; 0</c>.
    /// </summary>
    /// <param name="aircraft">The scenario aircraft.</param>
    /// <returns>Whether the aircraft spawns at load.</returns>
    internal static bool SpawnsAtLoad(ScenarioAircraft aircraft) => aircraft.SpawnDelay <= 0;

    /// <summary>
    /// Dispatches every due timed preset in fire-time order; presets due at the same time keep the reverse queue order the
    /// timed-preset walk has always used (a later-listed preset first). Once an aircraft has a preset held until its release
    /// (<see cref="IsHeldUntilRelease"/>), every later-due preset for it is held too, so none jumps ahead; on the release
    /// they dispatch in that same order.
    /// </summary>
    private void ProcessTimedPresets()
    {
        SimScenarioState scenario = Scenario!;
        List<ScheduledPreset> due =
        [
            .. scenario
                .PresetQueue.Select((preset, index) => (Preset: preset, Index: index))
                .Where(entry => scenario.ElapsedSeconds >= entry.Preset.FireAtSeconds)
                .OrderBy(entry => entry.Preset.FireAtSeconds)
                .ThenBy(entry => TimedPresetRank(entry.Index))
                .Select(entry => entry.Preset),
        ];
        if (due.Count == 0)
        {
            return;
        }

        List<AircraftState> snapshot = World.GetSnapshot();
        var holding = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ScheduledPreset preset in due)
        {
            AircraftState? aircraft = snapshot.FirstOrDefault(a => a.Callsign.Equals(preset.Callsign, StringComparison.OrdinalIgnoreCase));
            if (aircraft is null)
            {
                scenario.PresetQueue.Remove(preset);
                continue;
            }

            if (holding.Contains(preset.Callsign))
            {
                continue;
            }

            (string? actingTcp, string timedCommand) = PresetActingAs.Split(preset.Command);
            ParseResult<CompoundCommand> timedResult = CommandParser.ParseCompound(
                timedCommand,
                aircraft.FlightPlan.Route,
                ctx: FixResolutionContext.From(aircraft.FlightPlan)
            );
            if (IsHeldUntilRelease(aircraft, timedResult))
            {
                holding.Add(preset.Callsign);
                continue;
            }

            scenario.PresetQueue.Remove(preset);
            DispatchTimedPreset(preset, aircraft, timedResult, actingTcp);
        }
    }

    /// <summary>
    /// Dispatches a timed preset that is due. <paramref name="actingTcp"/> is the TCP its leading <c>AS</c> named
    /// (<see cref="PresetActingAs.Split"/>), resolved now, when the preset fires, not when it was queued.
    /// </summary>
    private void DispatchTimedPreset(ScheduledPreset preset, AircraftState aircraft, ParseResult<CompoundCommand> timedResult, string? actingTcp)
    {
        if (!timedResult.IsSuccess)
        {
            _logger.TimedPresetParseFailedFor(preset.Callsign, preset.Command, timedResult.Reason);
            EmitTerminal("Warning", preset.Callsign, $"[Preset] Unparseable: {preset.Command}");
            return;
        }

        if (!TryResolvePresetIdentity(aircraft, preset.Command, actingTcp, out TrackOwner? identity))
        {
            return;
        }

        CompoundCommand compound = timedResult.Value!;

        if (TryDispatchRoutedPreset(compound, aircraft, identity, preset.Command))
        {
            return;
        }

        CommandResult timedOutcome = CommandDispatcher.DispatchCompound(compound, aircraft, BuildTimedPresetContext(aircraft, identity));
        // A scripted clearance still answers whatever the pilot last asked for, so the pending
        // request closes and stops following up. Scripted commands emit no read-back and are not
        // scored — the student didn't issue them.
        PilotRequestTracker.ApplyScriptedResponse(aircraft, compound, Scenario!.ElapsedSeconds);

        EmitTerminal("System", preset.Callsign, $"[Preset] {preset.Command}");
        ReportPresetOutcome(aircraft, preset.Command, timedOutcome);
    }

    private DispatchContext BuildTimedPresetContext(AircraftState aircraft, TrackOwner? actingAs)
    {
        SimScenarioState scenario = Scenario!;
        return new DispatchContext
        {
            GroundLayout = aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft),
            Rng = World.Rng,
            Weather = World.Weather,
            FindAircraft = FindAircraft,
            ListAircraft = () => World.GetSnapshot(),
            ValidateDctFixes = scenario.ValidateDctFixes,
            AutoCrossRunwayMode = scenario.AutoCrossRunwayMode,
            SoloTrainingMode = scenario.SoloTrainingMode,
            SoloRpoCommandsAllowed = scenario.SoloRpoCommandsAllowed,
            RpoShowPilotSpeech = scenario.RpoShowPilotSpeech,
            TerminalEmitter = AddTerminalEntry,
            AwaitReadbacks = null,
            PilotRetuned = null,
            ArtccConfig = scenario.ArtccConfig,
            AsdexSafetyLogicConfigs = scenario.AsdexSafetyLogicConfigs,
            ToweredAirports = scenario.ToweredAirports,
            ActiveRunways = scenario.ActiveRunways,
            ScenarioElapsedSeconds = scenario.ElapsedSeconds,
            SessionStartUtc = scenario.SessionStartUtc,
            PreserveConditionals = false,
            IsScenarioScripted = true,
            IsControllerAi = false,
            FacilityHint = scenario.StudentPosition?.FacilityId,
            StudentPosition = scenario.StudentPosition,
            ActingAs = actingAs,
            ScriptedArm = ScriptedArmFor(actingAs),
            LayoutForAirport = ResolveAirportLayout,
            SpeechContextFor = ac => PilotSpeechContextFor(ac, ac.HasControllerAcknowledgedInitialContact),
        };
    }

    private void ProcessTriggers()
    {
        SimScenarioState scenario = Scenario!;
        List<ScheduledTrigger> due = [.. scenario.TriggerQueue.Where(t => scenario.ElapsedSeconds >= t.FireAtSeconds).OrderBy(t => t.FireAtSeconds)];
        if (due.Count == 0)
        {
            return;
        }

        scenario.TriggerQueue.RemoveAll(t => scenario.ElapsedSeconds >= t.FireAtSeconds);
        foreach (ScheduledTrigger trigger in due)
        {
            ExecuteGlobalCommand(trigger.Command, trigger.FireAtSeconds);
        }
    }

    private void ExecuteGlobalCommand(string command, int fireAtSeconds)
    {
        ParseResult<ParsedCommand> globalResult = CommandParser.Parse(command);
        if (!globalResult.IsSuccess)
        {
            _logger.UnknownTriggerCommand(command, globalResult.Reason);
            return;
        }

        ParsedCommand parsed = globalResult.Value!;
        if (parsed is SquawkAllCommand or SquawkNormalAllCommand or SquawkStandbyAllCommand)
        {
            CommandResult result = SquawkAll(parsed);
            EmitTerminal("System", "", $"[Trigger] {result.Message}");
            return;
        }

        if (parsed is ActiveRunwaysCommand arwy)
        {
            if (fireAtSeconds > 0)
            {
                ExecuteTimedArwyTrigger(arwy);
            }

            return;
        }

        _logger.TriggerCommandHasNoHandler(command);
    }

    /// <summary>
    /// Runs a timed trigger's <c>ARWY</c> through its arm on the bare host, announced on the terminal like a typed one.
    /// The trigger fires again on replay, so the arm records nothing.
    /// </summary>
    private void ExecuteTimedArwyTrigger(ActiveRunwaysCommand command)
    {
        string text = CommandDescriber.DescribeCommand(command);
        ActionArm arm = ArmTable.For(RecordedCommandKind.ActiveRunways);
        var ctx = new ArmContext
        {
            Engine = this,
            Host = BareHost,
            Input = new ActionInput("", text, ConnectionId: "", Initials: "", Baked: null),
            Remainder = text,
            AsOverrideTcp = null,
            Parsed = command,
            Aircraft = null,
            Identity = null,
            IsScripted = true,
        };

        int recorded = Scenario?.ActionLog.Count ?? 0;
        CommandResult result = arm.Run(ctx);
        DropScriptedRecords(recorded, text);
        if (result.Success)
        {
            EmitTerminal("System", "", $"[Trigger] {result.Message}");
        }
        else
        {
            EmitTerminal("Warning", "", $"[Trigger] {text}: {result.Message}");
        }
    }

    /// <summary>
    /// <c>SQALL</c> / <c>SNALL</c> / <c>SSALL</c>: every aircraft squawks its assigned code, mode C, or standby. The one
    /// body for the router's arm, the live server and the scenario triggers.
    /// </summary>
    public CommandResult SquawkAll(ParsedCommand command)
    {
        int count = 0;
        foreach (AircraftState ac in World.GetSnapshot())
        {
            switch (command)
            {
                case SquawkAllCommand:
                    ac.Transponder.Code = ac.Transponder.AssignedCode;
                    break;
                case SquawkNormalAllCommand:
                    ac.Transponder.Mode = "C";
                    break;
                case SquawkStandbyAllCommand:
                    ac.Transponder.Mode = "Standby";
                    break;
            }

            count++;
        }

        string verb = command switch
        {
            SquawkAllCommand => "SQALL",
            SquawkNormalAllCommand => "SNALL",
            SquawkStandbyAllCommand => "SSALL",
            _ => "?",
        };

        return new CommandResult(true, $"{verb}: {count} aircraft updated");
    }

    /// <summary>
    /// Optional callback invoked per aircraft before its presets are dispatched.
    /// Tests can use this to replace, modify, or clear presets for specific aircraft.
    /// </summary>
    public Action<LoadedAircraft>? PresetOverride { get; set; }

    private void DispatchSinglePreset(string command, AircraftState aircraft)
    {
        (string? actingTcp, string presetCommand) = PresetActingAs.Split(command);
        ParseResult<CompoundCommand> presetResult = CommandParser.ParseCompound(
            presetCommand,
            aircraft.FlightPlan.Route,
            ctx: FixResolutionContext.From(aircraft.FlightPlan)
        );
        if (!presetResult.IsSuccess)
        {
            _logger.PresetParseFailedFor(aircraft.Callsign, command, presetResult.Reason);
            EmitTerminal("Warning", aircraft.Callsign, $"[Preset] Unparseable: {command}");
            return;
        }

        if (!TryResolvePresetIdentity(aircraft, command, actingTcp, out TrackOwner? identity))
        {
            return;
        }

        CompoundCommand compound = presetResult.Value!;

        if (TryDispatchRoutedPreset(compound, aircraft, identity, command))
        {
            return;
        }

        AirportGroundLayout? groundLayout = aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft);
        var singlePresetCtx = new DispatchContext
        {
            GroundLayout = groundLayout,
            Rng = World.Rng,
            Weather = World.Weather,
            FindAircraft = FindAircraft,
            ListAircraft = () => World.GetSnapshot(),
            ValidateDctFixes = Scenario!.ValidateDctFixes,
            AutoCrossRunwayMode = Scenario!.AutoCrossRunwayMode,
            SoloTrainingMode = Scenario!.SoloTrainingMode,
            SoloRpoCommandsAllowed = Scenario!.SoloRpoCommandsAllowed,
            RpoShowPilotSpeech = Scenario!.RpoShowPilotSpeech,
            TerminalEmitter = AddTerminalEntry,
            AwaitReadbacks = null,
            PilotRetuned = null,
            ArtccConfig = Scenario!.ArtccConfig,
            AsdexSafetyLogicConfigs = Scenario!.AsdexSafetyLogicConfigs,
            ToweredAirports = Scenario!.ToweredAirports,
            ActiveRunways = Scenario!.ActiveRunways,
            ScenarioElapsedSeconds = Scenario!.ElapsedSeconds,
            SessionStartUtc = Scenario!.SessionStartUtc,
            PreserveConditionals = false,
            IsScenarioScripted = true,
            IsControllerAi = false,
            FacilityHint = Scenario?.StudentPosition?.FacilityId,
            StudentPosition = Scenario?.StudentPosition,
            ActingAs = identity,
            ScriptedArm = ScriptedArmFor(identity),
            LayoutForAirport = ResolveAirportLayout,
            SpeechContextFor = ac => PilotSpeechContextFor(ac, ac.HasControllerAcknowledgedInitialContact),
        };
        CommandResult presetOutcome = CommandDispatcher.DispatchCompound(compound, aircraft, singlePresetCtx);

        EmitTerminal("System", aircraft.Callsign, $"[Preset] {command}");
        ReportPresetOutcome(aircraft, command, presetOutcome);
    }

    /// <summary>
    /// Resolves the TCP a preset's leading <c>AS</c> named to the position it acts as, with the student position's
    /// facility as the hint. No TCP leaves <paramref name="identity"/> null (no default identity: a scripted TRACK or RD
    /// is never credited to the student); an unknown one refuses the preset and returns false.
    /// </summary>
    private bool TryResolvePresetIdentity(AircraftState aircraft, string command, string? actingTcp, out TrackOwner? identity)
    {
        identity = null;
        if (actingTcp is null)
        {
            return true;
        }

        SimScenarioState scenario = Scenario!;
        identity = TrackResolver.ResolveTcpToOwner(scenario, actingTcp, scenario.StudentPosition?.FacilityId);
        if (identity is not null)
        {
            return true;
        }

        ReportPresetOutcome(aircraft, command, new CommandResult(false, $"Unknown position: {actingTcp}"));
        return false;
    }

    /// <summary>
    /// Sends a preset of flight-plan or global verbs to the scripted route (<see cref="TryApplyScriptedPreset"/>), or one of
    /// track or coordination verbs to the engine's own handlers, none of which the command dispatcher has an arm for,
    /// acting as <paramref name="identity"/>; false when the preset is none of these and belongs to the dispatcher.
    /// </summary>
    private bool TryDispatchRoutedPreset(CompoundCommand compound, AircraftState aircraft, TrackOwner? identity, string command)
    {
        if (TryApplyScriptedPreset(compound, aircraft, identity) is { } scripted)
        {
            EmitTerminal("System", aircraft.Callsign, $"[Preset] {command}");
            ReportPresetOutcome(aircraft, command, scripted);
            return true;
        }

        if (TryDispatchImmediateTrackPreset(compound, aircraft, identity))
        {
            EmitTerminal("System", aircraft.Callsign, $"[Preset] {command}");
            return true;
        }

        if (TryDispatchImmediateCoordinationPreset(compound, aircraft, identity) is not { } outcome)
        {
            return false;
        }

        EmitTerminal("System", aircraft.Callsign, $"[Preset] {command}");
        ReportPresetOutcome(aircraft, command, outcome);
        return true;
    }

    /// <summary>
    /// Tells the instructor what a scripted preset actually did. A preset that fails when it fires — a TAXI
    /// whose route cannot be resolved from the gate, a DVIA with no STAR — used to leave only a server-log
    /// line behind the optimistic "[Preset] …" echo, so the instructor saw an aircraft that never moved and
    /// no reason (issue #396). A TAXI's route advisories are not echoed here: a preset's result reaches no
    /// controller, so its handler puts them on the amber line (<see cref="AircraftState.PendingWarnings"/>).
    /// </summary>
    private void ReportPresetOutcome(AircraftState aircraft, string command, CommandResult outcome)
    {
        if (outcome.Success)
        {
            return;
        }

        _logger.PresetCouldNotApply(aircraft.Callsign, command, outcome.Message);
        EmitTerminal("Warning", aircraft.Callsign, $"[Preset] could not apply: {outcome.Message}");
    }

    public void DispatchPresetCommands(LoadedAircraft loaded)
    {
        SimScenarioState scenario = Scenario!;

        PresetOverride?.Invoke(loaded);

        // A preset is judged before the aircraft's first tick: its declination is the session's from the start, so a preset
        // judged by it (CTO ODP's climb prediction) replays the same on any day.
        FlightPhysics.RefreshDeclinationCache(loaded.State, scenario.MagneticModelDateUtc);

        // Backstop for filed flight plans missing a destination: fall back to the
        // scenario's primary airport so arrivals show up in STARS arrival lists.
        // Skipped for cold-call aircraft (HasFlightPlan == false) — those must
        // remain destination-less until a controller files via DA / VP.
        if (
            loaded.State.FlightPlan.HasFlightPlan
            && string.IsNullOrWhiteSpace(loaded.State.FlightPlan.Destination)
            && !string.IsNullOrWhiteSpace(scenario.PrimaryAirportId)
        )
        {
            loaded.State.FlightPlan.Destination = scenario.PrimaryAirportId;
        }

        // The pilot is cleared as filed, the backstop's destination included.
        loaded.State.ClearToFiledDestination();
        loaded.State.ClearToFiledAltitude();

        // Separate immediate presets from delayed ones.
        var immediatePresets = new List<string>();
        foreach (PresetCommand preset in loaded.PresetCommands)
        {
            if (preset.TimeOffset > 0)
            {
                scenario.PresetQueue.Add(
                    new ScheduledPreset
                    {
                        Callsign = loaded.State.Callsign,
                        Command = preset.Command,
                        FireAtSeconds = scenario.ElapsedSeconds + preset.TimeOffset,
                    }
                );
            }
            else
            {
                immediatePresets.Add(preset.Command);
            }
        }

        DispatchImmediatePresets(immediatePresets, loaded.State);
    }

    /// <summary>
    /// Dispatches an aircraft's immediate presets in list order. CFIX is additive — it stamps the named route fix in
    /// place — so multiple CFIX presets can be dispatched independently and all their crossing restrictions land at
    /// spawn. The presets compose into a single sequential compound only when a CFIX is followed by a non-CFIX command
    /// (e.g. "CFIX ...; CAPP"): that later command must wait until the crossing fix is reached, otherwise it would rebuild
    /// the route and lose the CFIX restrictions. A preset led by <c>AS {tcp}</c> never composes (inside the joined string
    /// its AS would no longer lead): it dispatches on its own, after the composed part.
    /// </summary>
    private void DispatchImmediatePresets(List<string> immediatePresets, AircraftState aircraft)
    {
        List<string> composable = immediatePresets.FindAll(p => PresetActingAs.Split(p).Tcp is null);
        if (!ComposesCfix(composable))
        {
            foreach (string cmd in immediatePresets)
            {
                DispatchSinglePreset(cmd, aircraft);
            }

            return;
        }

        DispatchSinglePreset(string.Join("; ", composable), aircraft);
        foreach (string cmd in immediatePresets.Where(p => PresetActingAs.Split(p).Tcp is not null))
        {
            DispatchSinglePreset(cmd, aircraft);
        }
    }

    /// <summary>Whether <paramref name="presets"/> lead with a CFIX that a non-CFIX command follows.</summary>
    internal static bool ComposesCfix(List<string> presets)
    {
        static bool IsCfix(string p) => p.TrimStart().StartsWith("CFIX ", StringComparison.OrdinalIgnoreCase);
        return (presets.Count >= 2) && IsCfix(presets[0]) && !presets.TrueForAll(IsCfix);
    }

    // --- Replay helpers ---
}

internal static partial class SimulationEnginePresetsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} released in an RPO room: no automatic takeoff clearance")]
    internal static partial void ReleasedInAnRPORoomNo(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Sim tower] {Callsign} waits for its takeoff clearance: {Reason}")]
    internal static partial void SimTowerWaitsForItsTakeoff(this ILogger logger, string callsign, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} lined up in an RPO room: call-up closed, waiting for the RPO's takeoff clearance")]
    internal static partial void LinedUpInAnRPORoom(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} released at the spawn gate in an RPO room: waiting for the RPO's takeoff clearance")]
    internal static partial void ReleasedAtTheSpawnGateIn(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} released at the spawn gate: the released departure's takeoff clock starts")]
    internal static partial void ReleasedAtTheSpawnGateThe(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Auto-CTO parse failed for released departure {Callsign}")]
    internal static partial void AutoCTOParseFailedForReleased(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed preset parse failed for {Callsign}: \"{Command}\" — {Reason}")]
    internal static partial void TimedPresetParseFailedFor(this ILogger logger, string callsign, string command, string? reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unknown trigger command: {Cmd} — {Reason}")]
    internal static partial void UnknownTriggerCommand(this ILogger logger, string cmd, string? reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trigger command has no handler: {Cmd}")]
    internal static partial void TriggerCommandHasNoHandler(this ILogger logger, string cmd);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preset parse failed for {Callsign}: \"{Command}\" — {Reason}")]
    internal static partial void PresetParseFailedFor(this ILogger logger, string callsign, string command, string? reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Preset] {Callsign}: \"{Command}\" could not apply — {Message}")]
    internal static partial void PresetCouldNotApply(this ILogger logger, string callsign, string command, string? message);
}
