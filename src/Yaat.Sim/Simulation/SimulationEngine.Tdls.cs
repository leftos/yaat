using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation.Spine;
using Yaat.Sim.Simulation.Tdls;

namespace Yaat.Sim.Simulation;

// The vTDLS spine steps — the auto-queue sweep, the auto-WILCO scheduler, the TTL expiry and the track removal — plus
// the spawn hook that queues a departure's PDC, the ops-configuration verb and the strip/TDLS initialisation a scenario
// load runs. They decide from engine state alone (the session clock, the ARTCC's TDLS configuration, the world), so
// every run kind builds the same DCL and PDC lists; what the mutations touched is drained to the host from
// <see cref="DrainStateChangesInto"/>.
public sealed partial class SimulationEngine
{
    /// <summary>
    /// Auto-queues a Pending TDLS item for every aircraft whose filed departure airport is
    /// served by a TDLS-configured facility, that is still awaiting its clearance (on the ground,
    /// never airborne, untracked, no departure message) and that doesn't already have an active item,
    /// a Dumped lockout or an item that expired by TTL (<see cref="TdlsState.Expired"/>).
    /// Idempotent — re-running the tick produces no duplicates. Skips when no
    /// TDLS facilities are loaded (typical for ARTCCs whose data-api payload didn't include any
    /// tdlsConfiguration blocks).
    /// </summary>
    public void TickAutoTdlsQueue()
    {
        if (Tdls.Configs.Count == 0 || Scenario is not { } scenario)
        {
            return;
        }

        DateTime nowUtc = scenario.SimTimeUtc;
        foreach (AircraftState ac in World.GetSnapshot())
        {
            TryQueueAutoTdlsForAircraft(Tdls, ac, nowUtc);
        }
    }

    /// <summary>
    /// Per-aircraft auto-queue check, factored out of <see cref="TickAutoTdlsQueue"/> so the
    /// scenario-load + spawn path (<see cref="AfterAircraftSpawned"/>) can fire it inline
    /// without waiting for the next tick. Returns the new record if one was queued, null
    /// otherwise (no TDLS config, no filed flight plan, not awaiting its clearance (<see cref="IsAwaitingClearance"/>),
    /// dumped lockout, an item that expired by TTL (<see cref="TdlsState.Expired"/>), or duplicate).
    /// <paramref name="nowUtc"/> is the caller's session clock (<see cref="SimScenarioState.SimTimeUtc"/>),
    /// which stamps the item's creation and expiry.
    /// </summary>
    internal static TdlsItemRecord? TryQueueAutoTdlsForAircraft(TdlsState tdls, AircraftState ac, DateTime nowUtc)
    {
        // A live-traffic shadow is a real departure someone else already cleared; auto-queuing it would flood
        // the PDC queue with every real flight at a TDLS airport. Manual TDLS on a shadow stays possible.
        if (tdls.Configs.Count == 0 || ac.IsShadow)
        {
            return null;
        }

        string? dep = ac.FlightPlan?.Departure;
        if (string.IsNullOrEmpty(dep))
        {
            return null;
        }

        string? facility = TdlsMutations.ResolveFacilityForAirport(tdls, dep);
        if ((facility is null) || !IsAwaitingClearance(ac))
        {
            return null;
        }

        return QueueUnlessLockedOutOrActive(tdls, facility, ac.Callsign, nowUtc);
    }

    /// <summary>
    /// The locked half of <see cref="TryQueueAutoTdlsForAircraft"/>: queues a Pending item at <paramref name="facility"/>
    /// unless the (facility, callsign) is dumped, its item expired by TTL, or an item for it already stands.
    /// </summary>
    private static TdlsItemRecord? QueueUnlessLockedOutOrActive(TdlsState tdls, string facility, string callsign, DateTime nowUtc)
    {
        lock (tdls.Gate)
        {
            var key = new DumpedKey(facility, callsign);
            if (tdls.Dumped.Contains(key) || tdls.Expired.Contains(key))
            {
                return null;
            }

            if (TdlsMutations.FindActiveItem(tdls, facility, callsign) is not null)
            {
                return null;
            }

            return TdlsMutations.QueuePending(tdls, facility, callsign, null, nowUtc);
        }
    }

    /// <summary>
    /// Whether the aircraft is still waiting for its clearance at its departure airport. On the ground, never airborne and
    /// with no departure message is the server's Proposed rule (<c>DtoConverter.ToFlightPlanStatus</c>); tracked by no
    /// controller is added on top, since a tracked aircraft has left the clearance-delivery workflow. Only such an
    /// aircraft belongs on a vTDLS list; the auto-queue skips the rest, so an airborne arrival, a departed flight or a
    /// tracked one never gets an item.
    /// </summary>
    private static bool IsAwaitingClearance(AircraftState ac) =>
        ac.IsOnGround && !ac.HasBeenAirborne && (ac.Track.Owner is null) && (ac.FlightPlan.DepartureMessage is null);

    /// <summary>
    /// Drains any TDLS items whose scheduled auto-WILCO time has elapsed and marks them Wilco.
    /// No-op without a loaded scenario (the clock is the scenario's).
    /// </summary>
    public void TickTdlsAutoWilco()
    {
        if (Scenario is not { } scenario)
        {
            return;
        }

        TdlsState tdls = Tdls;
        DateTime now = scenario.SimTimeUtc;

        lock (tdls.Gate)
        {
            if (tdls.ScheduledWilcoAt.Count == 0)
            {
                return;
            }

            var due = tdls.ScheduledWilcoAt.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList();
            if (due.Count == 0)
            {
                return;
            }

            foreach (string? itemId in due)
            {
                tdls.ScheduledWilcoAt.Remove(itemId);
                TdlsMutations.MarkWilco(tdls, itemId, now);
            }
        }
    }

    /// <summary>
    /// Removes TDLS items whose two-hour TTL in sim time has elapsed — the session clock is what the
    /// items were stamped from, so the TTL is two hours of the scenario, not of the wall clock. Items
    /// leave Items entirely and the schedule is purged. No Dumped lockout — TTL expiry isn't a
    /// controller-initiated removal — but the (facility, callsign) goes into <see cref="TdlsState.Expired"/>, so the
    /// auto-queue does not list the aircraft again; a manual <c>TDLSQ</c> still can. No-op without a loaded scenario
    /// (the clock is the scenario's).
    /// </summary>
    public void TickTdlsExpiry()
    {
        if (Scenario is not { } scenario)
        {
            return;
        }

        TdlsState tdls = Tdls;
        DateTime now = scenario.SimTimeUtc;

        lock (tdls.Gate)
        {
            List<TdlsItemRecord>? expired = null;
            foreach (TdlsItemRecord item in tdls.Items.Values)
            {
                if (item.ExpiresUtc <= now)
                {
                    expired ??= [];
                    expired.Add(item);
                }
            }

            if (expired is null)
            {
                return;
            }

            foreach (TdlsItemRecord item in expired)
            {
                TdlsMutations.Expire(tdls, item.Id);
                tdls.ScheduledWilcoAt.Remove(item.Id);
                tdls.Expired.Add(new DumpedKey(item.FacilityId, item.AircraftId));
            }
        }
    }

    /// <summary>
    /// Removes any TDLS item (Pending DCL or Sent/Wilco PDC) whose aircraft has
    /// been tracked on STARS by any controller — a non-null <c>Track.Owner</c>.
    /// Once a departure is tracked it has left the clearance-delivery workflow,
    /// so the strip clears from every vTDLS client. No Dumped lockout: this is
    /// an automatic lifecycle removal, not a controller dump. Reads live
    /// <c>Track.Owner</c> each tick so it catches every ownership source
    /// (explicit TRACK, handoff accept, auto-track).
    /// </summary>
    public void TickTdlsTrackRemoval()
    {
        TdlsState tdls = Tdls;

        lock (tdls.Gate)
        {
            List<TdlsItemRecord>? tracked = null;
            foreach (TdlsItemRecord item in tdls.Items.Values)
            {
                if (World.FindAircraft(item.AircraftId)?.Track.Owner is not null)
                {
                    tracked ??= [];
                    tracked.Add(item);
                }
            }

            if (tracked is null)
            {
                return;
            }

            foreach (TdlsItemRecord item in tracked)
            {
                TdlsMutations.Expire(tdls, item.Id);
                tdls.ScheduledWilcoAt.Remove(item.Id);
            }
        }
    }

    /// <summary>
    /// Expires every item of the call sign held at a facility other than the one its filed departure now resolves to
    /// (all of them when no TDLS facility serves the new departure), whatever their status: a clearance built at one
    /// airport is no clearance for another. The removal carries the old facility id, so a client showing that facility
    /// drops the row; no dump lockout and no expiry memory, so the next sweep queues a fresh Pending item at the new
    /// facility. Run by <see cref="AmendFlightPlan"/> after every amendment; with the departure unchanged it finds nothing.
    /// </summary>
    private void ExpireItemsAtOtherFacilities(string callsign)
    {
        string? departure = FindAircraft(callsign)?.FlightPlan.Departure;
        TdlsState tdls = Tdls;

        lock (tdls.Gate)
        {
            string? facility = string.IsNullOrEmpty(departure) ? null : TdlsMutations.ResolveFacilityForAirport(tdls, departure);
            var stale = tdls
                .Items.Values.Where(item =>
                    string.Equals(item.AircraftId, callsign, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(item.FacilityId, facility, StringComparison.OrdinalIgnoreCase)
                )
                .ToList();

            foreach (TdlsItemRecord item in stale)
            {
                TdlsMutations.Expire(tdls, item.Id);
                tdls.ScheduledWilcoAt.Remove(item.Id);
            }
        }
    }

    /// <summary>
    /// Expires every vTDLS item of the call sign the world just lost — any facility, any status — and its scheduled
    /// auto-WILCO: a PDC is no clearance for an aircraft that is no longer there. Run by <see cref="RemoveFromWorld"/>
    /// after the aircraft is gone, so every removal route that funnels through it takes the item's list entry with it.
    /// No dump lockout and no expiry memory, so a later spawn under the same callsign is listed again; it touches no
    /// strips and leaves a captured sent-PDC altitude (<see cref="AircraftProcedure.SentPdcAltitudeKind"/>) alone.
    /// </summary>
    private void RemoveTdlsItemsOf(string callsign)
    {
        TdlsState tdls = Tdls;

        lock (tdls.Gate)
        {
            var removed = tdls.Items.Values.Where(item => string.Equals(item.AircraftId, callsign, StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (TdlsItemRecord item in removed)
            {
                TdlsMutations.Expire(tdls, item.Id);
                tdls.ScheduledWilcoAt.Remove(item.Id);
            }
        }
    }

    /// <summary>
    /// Clears the altitude captured from a sent PDC (<see cref="AircraftProcedure.SentPdcAltitudeKind"/>) when an amendment
    /// moves <paramref name="aircraft"/>'s departure to <paramref name="newDeparture"/>, an airport served by a different TDLS
    /// facility or by none: a clearance built at one airport is no clearance for another, so the departure flies the new
    /// airport's default until a PDC is sent from there. Whether any item of the call sign still stands does not matter.
    /// Run by <see cref="AmendFlightPlan"/> before the amendment is applied; a null <paramref name="newDeparture"/> (departure
    /// not amended) or one served by the same facility leaves it.
    /// </summary>
    private void ClearSentPdcAltitudeOnFacilityChange(AircraftState aircraft, string? newDeparture)
    {
        if (newDeparture is null)
        {
            return;
        }

        TdlsState tdls = Tdls;
        string oldDeparture = aircraft.FlightPlan.Departure;
        bool sameFacility;
        lock (tdls.Gate)
        {
            string? oldFacility = string.IsNullOrEmpty(oldDeparture) ? null : TdlsMutations.ResolveFacilityForAirport(tdls, oldDeparture);
            string? newFacility = TdlsMutations.ResolveFacilityForAirport(tdls, newDeparture);
            sameFacility = (oldFacility is not null) && string.Equals(oldFacility, newFacility, StringComparison.OrdinalIgnoreCase);
        }

        if (!sameFacility)
        {
            aircraft.Procedure.SentPdcAltitudeKind = TdlsDepartureAltitudeKind.None;
            aircraft.Procedure.SentPdcAltitudeFt = null;
        }
    }

    /// <summary>
    /// <c>TDLSOPS</c>: selects a facility's active DCL operational configuration — by id first so the vTDLS UI is
    /// unambiguous, then by name. The mutation only; <see cref="ApplyTdlsOpConfig"/> is what flags the full state.
    /// </summary>
    internal CommandResult SetTdlsOpConfig(TdlsOpsConfigCommand cmd)
    {
        if (!Tdls.Configs.TryGetValue(cmd.FacilityId, out TdlsConfig? config) || !config.DclOpConfigsEnabled)
        {
            return new CommandResult(false, $"{cmd.FacilityId} does not use operational configurations");
        }

        TdlsOpConfig? target =
            config.OpConfigs.FirstOrDefault(c => string.Equals(c.Id, cmd.Config, StringComparison.Ordinal))
            ?? config.OpConfigs.FirstOrDefault(c => string.Equals(c.Name, cmd.Config, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            string known = string.Join(", ", config.OpConfigs.Select(c => c.Name));
            return new CommandResult(false, $"Unknown operational configuration '{cmd.Config}' at {cmd.FacilityId} (have: {known})");
        }

        Tdls.ActiveOpConfigIds[cmd.FacilityId] = target.Id;
        return new CommandResult(true, target.Name);
    }

    /// <summary>
    /// <c>TDLSOPS</c> as the router's arm runs it: <see cref="SetTdlsOpConfig"/> plus the full-state flag, since no
    /// per-item message describes an ops-configuration change. Facility-scoped rather than aircraft-scoped, so it rides
    /// the global-command path alongside TIMER/PAUSE; going through a command (not an RPC) is what gets it into the
    /// action log, so a replay rebuilds clearances from the configuration that was actually active.
    /// </summary>
    internal CommandResult ApplyTdlsOpConfig(TdlsOpsConfigCommand cmd)
    {
        CommandResult result = SetTdlsOpConfig(cmd);
        if (!result.Success)
        {
            return result;
        }

        lock (Tdls.Gate)
        {
            Tdls.Changes.MarkFullState();
        }

        return new CommandResult(true, $"{cmd.FacilityId} ops config set to {result.Message}");
    }

    /// <summary>
    /// The hooks every spawn runs, whatever put the aircraft in the world. First, for any spawn, the callsign's
    /// disconnect coast is cleared (a spawn under a coasting callsign re-associates it; the host is told on the next
    /// drain, <see cref="IStateChangeConsumer.OnDisconnectCoastsCleared"/>). While AI Ground is active
    /// (<see cref="IsAiGroundActive"/>), a jet or turboprop on a push-back stand has its stand's push plan made unless it
    /// is stored (<see cref="PushPlanStore.PlanSpawned"/>); with AI Ground off nothing is planned, and the push rule
    /// plans the stand on the tick if AI Ground is switched on later. Then, for a departure filed at the scenario's
    /// primary airport: the TDLS auto-queue first, then the strip auto-print — the order the live room ran them in.
    /// Public so a caller that adds an aircraft to the world itself (a host, a test) runs the same hooks.
    /// Fired inline at spawn time so the DCL and strip lists populate immediately rather than on the next tick;
    /// <see cref="TickAutoTdlsQueue"/> stays as the catch-up path for flight plans edited after spawn. The broadcasts
    /// are the later drain's, so a client learns the callsign before the PDC and the strip for it arrive.
    /// </summary>
    public void AfterAircraftSpawned(AircraftState ac) => RunSpawnHooks(ac, planPushStand: IsAiGroundActive());

    /// <summary>
    /// <see cref="AfterAircraftSpawned"/> for an aircraft a scenario load put in the world: the server's placement of a
    /// load's or reload's aircraft, and a replay's load-time aircraft, which the replay runs the hooks for before it enters
    /// its replay profile. Never plans a push stand: the load's prepare and reload already plan these aircraft through
    /// <c>LoadSeeded</c>, so placement never plans, and AI brains never run in a replay.
    /// </summary>
    public void AfterLoadedAircraftPlaced(AircraftState ac) => RunSpawnHooks(ac, planPushStand: false);

    /// <summary>
    /// Whether AI Ground is active on this run: the run kind runs the controller AI (never a replay), the scenario
    /// configures it, an AI service is hosted, and its staffing holds a <see cref="ControlRole.Ground"/> position active.
    /// </summary>
    private bool IsAiGroundActive() =>
        RunProfile.RunsControllerAi
        && (Scenario is { ControllerAi: not null })
        && (ControllerAi is { } ai)
        && ai.Staffing.ActivePositions.Any(position => position.Role == ControlRole.Ground);

    private void RunSpawnHooks(AircraftState ac, bool planPushStand)
    {
        if (Scenario is not { } scenario)
        {
            return;
        }

        ClearDisconnectCoast(scenario, ac.Callsign);
        EvaluateSurfaceMembership(ac);

        if (planPushStand)
        {
            World.PushPlans.PlanSpawned(ac, ResolveGroundLayout(ac));
        }

        if (!StripSpawnDefault.IsDepartureStripAircraft(ac, scenario.PrimaryAirportId))
        {
            return;
        }

        QueueSpawnTdlsPdc(ac, scenario);
        PrintSpawnStrip(ac, scenario);
    }

    private void QueueSpawnTdlsPdc(AircraftState ac, SimScenarioState scenario)
    {
        TdlsItemRecord? queued = TryQueueAutoTdlsForAircraft(Tdls, ac, scenario.SimTimeUtc);
        if (queued is null)
        {
            return;
        }

        _logger.AutoQueuedPDCForAtFacility(queued.AircraftId, queued.FacilityId);
    }

    /// <summary>
    /// Everything a loaded ARTCC configuration puts on the engine before any verb or step runs: the scenario's
    /// coordination channels, the tower list airports, the empty rack slots of every strip bay the student's position
    /// can see, and a <see cref="TdlsConfig"/> for every facility in the tree that has one — so the mutations and the
    /// proximity step can assume all four exist. Run by every path that resolves a scenario's ARTCC configuration:
    /// the server's scenario load and the replay driver once it has restored the config and the student position. A
    /// no-op without either.
    /// <para>
    /// The tower lists follow the coordination channels because they are the other half of the same wire topic and
    /// neither reads the other; both precede the strip bays, which are the only part of this that needs the student
    /// position resolved as well as the configuration.
    /// </para>
    /// </summary>
    public void InitializeFromArtcc()
    {
        if (Scenario is not { ArtccConfig: { } config })
        {
            return;
        }

        InitializeCoordinationChannelsFromArtcc();
        InitializeTowerListsFromArtcc();

        string positionCallsign = Scenario.StudentPosition?.Callsign ?? "";
        if (!string.IsNullOrEmpty(positionCallsign))
        {
            IReadOnlyList<AccessibleBay> accessible = config.GetAllAccessibleStripBays(positionCallsign);
            if (accessible.Count > 0)
            {
                Strips.InitializeFromArtcc(accessible.Select(entry => entry.Bay));
            }
        }

        if (config.Facility is not null)
        {
            Tdls.InitializeFromArtcc(config.Facility);
        }
    }

    /// <summary>
    /// Hands the host what the engine's bodies have touched since the last drain — the strip change set first, so an
    /// item the same drain's TDLS half references is already there, then the TDLS one, then the coordination flag,
    /// then the bookmark one, then the clock's, then the ERAM CRR groups', then the ASDE-X facilities whose safety-logic
    /// configuration changed, then the callsigns whose disconnect coast a spawn cleared. Called by the action router after every
    /// routed action and by the post-physics spine step for what the tick steps produced; a host that broadcasts turns
    /// it into messages, a bare or replaying one drops it.
    /// </summary>
    internal void DrainStateChangesInto(IStateChangeConsumer host)
    {
        if (Strips.Changes.HasAny)
        {
            host.OnStripsChanged(Strips.Changes.Drain());
        }

        if (Tdls.Changes.HasAny)
        {
            host.OnTdlsChanged(Tdls.Changes.Drain());
        }

        if (CoordinationChanged)
        {
            CoordinationChanged = false;
            host.OnCoordinationChanged();
        }

        if (BookmarksChanged)
        {
            BookmarksChanged = false;
            host.OnBookmarksChanged();
        }

        if (SimStateChanged)
        {
            SimStateChanged = false;
            host.OnSimStateChanged();
        }

        if (EramCrrGroupsChanged)
        {
            EramCrrGroupsChanged = false;
            host.OnEramCrrGroupsChanged();
        }

        if (EramConflictSettingsChanged)
        {
            EramConflictSettingsChanged = false;
            host.OnEramConflictSettingsChanged();
        }

        DrainAsdexSafetyLogicConfigChangesInto(host);
        DrainDisconnectCoastClearsInto(host);
    }
}

internal static partial class SimulationEngineTdlsLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Auto-queued PDC for {Callsign} at facility {FacilityId}")]
    internal static partial void AutoQueuedPDCForAtFacility(this ILogger logger, string callsign, string facilityId);
}
