using System.Collections.Immutable;

namespace Yaat.Sim.Simulation.Spine;

/// <summary>
/// The single ordered definition of the simulation-affecting steps in a sim-second (ADR 0001). Every run kind —
/// live, soak, test, replay, reconstruction — iterates these lists through <see cref="SimulationEngine.RunSecond"/>
/// or its segment entry points; none keeps a list of its own. The order is the live server's, which ADR 0002 makes
/// the adjudication record for ordering disagreements, so this file <em>is</em> that record.
///
/// <para>
/// Three of the five segments are lists. The clock increment (<see cref="SimulationEngine.BeginSecond"/>) and the
/// physics sub-tick (<see cref="SimulationEngine.RunPhysicsSubTick"/>) are fixed code, and the trace-reset plus
/// pre-tick recorded actions form <see cref="SimulationEngine.OpenSecond"/>.
/// </para>
///
/// <para>
/// A host step here is a body the server owns today. While one of them mutates snapshot state the host decides
/// whether a simulation-affecting step runs at all — the residue ADR 0001 forbids; ADR 0003 (tick step 4) moves
/// those bodies into the engine one at a time, and each move turns a <see cref="SpineStep.Host"/> entry into a
/// <see cref="SpineStep.Sim"/> entry without touching the order. The snapshot oracle, not the step trace, is what
/// sees a host slot left empty.
/// </para>
/// </summary>
public static class SpineOrder
{
    public static readonly ImmutableArray<SpineStep> PrePhysics =
    [
        SpineStep.Sim(StepId.TickPrePhysics, static (engine, host) => host.OnPrePhysics(engine.TickPrePhysics())),
        SpineStep.Sim(StepId.TerminalEntries, static (engine, host) => host.OnTerminalEntries(engine.DrainTerminalEntries())),
        SpineStep.Sim(StepId.DelayedHandoffs, static (engine, _) => engine.TickDelayedHandoffs()),
        // Last in pre-physics so a sample placed at this second is recorded at this second and replays pre-tick;
        // the sync is the pre-physics mutator of the aircraft set.
        SpineStep.Sim(StepId.LiveTrafficSync, static (engine, host) => engine.TickLiveTrafficSync(host.LiveTrafficFeed, host)),
    ];

    public static readonly ImmutableArray<SpineStep> PostPhysics =
    [
        // First after physics, so every later step this second reads the trail with the edge physics just moved the
        // aircraft onto. It reads and writes only the trail, which nothing else in the tick writes.
        SpineStep.Sim(StepId.TaxiEdgeTrail, static (engine, _) => engine.TickTaxiEdgeTrails()),
        SpineStep.Sim(StepId.LiveTrafficRunwayUse, static (engine, _) => engine.TickLiveTrafficRunwayUse()),
        SpineStep.Sim(StepId.Transponders, static (engine, _) => engine.TickTransponders()),
        // After physics has moved the aircraft this second, so the ERAM altitude a fix-qualified plan shows follows the
        // position the broadcast carries.
        SpineStep.Sim(StepId.AltitudeFixPassage, static (engine, _) => engine.TickAltitudeFixPassage()),
        // Before auto-accept, which withholds a handoff while the track is coverage-coasting or below coverage.
        SpineStep.Sim(StepId.EramCoverageCoast, static (engine, _) => engine.TickEramCoverageCoast()),
        // After the coverage coast, which takes the ERAM sweep the vertical-conformance latch is judged on, and after the fix
        // passage, so an after-fix altitude taking over resets the latch the same second.
        SpineStep.Sim(StepId.EramVerticalConformance, static (engine, _) => engine.TickEramVerticalConformance()),
        SpineStep.Sim(StepId.AutoAccept, static (engine, _) => engine.TickAutoAccept()),
        SpineStep.Sim(StepId.SoloPointoutApproval, static (engine, _) => engine.TickSoloPointoutApproval()),
        // FP-creator autotrack runs before the airport-based deferred autotrack so a controller who explicitly
        // types VP/DA wins over scenario AutoTrackAirportIds for the aircraft they just created the FP for.
        SpineStep.Sim(StepId.FlightPlanCreatorAutoTrack, static (engine, _) => engine.TickFlightPlanCreatorAutoTrack()),
        SpineStep.Sim(StepId.DeferredAutoTrack, static (engine, _) => engine.TickDeferredAutoTrack()),
        // The track-automation steps above emit their lines in post-physics, and the pre-physics drain has already
        // run; this second drain hands them to the room the same second, in the position the live server broadcast
        // them inline from.
        SpineStep.Sim(StepId.PostPhysicsTerminalEntries, static (engine, host) => host.OnTerminalEntries(engine.DrainTerminalEntries())),
        SpineStep.Sim(StepId.CoordinationTimers, static (engine, _) => engine.TickCoordinationTimers()),
        SpineStep.Sim(StepId.TowerLists, static (engine, _) => engine.TickTowerLists()),
        SpineStep.Sim(StepId.VisualDetection, static (engine, _) => engine.TickVisualDetection()),
        // The detectors run on every path so a conflict set a snapshot restore repopulated is re-examined rather
        // than pinned; only a broadcasting host does anything with the returned diff.
        SpineStep.Sim(StepId.ConflictAlerts, static (engine, host) => host.OnConflictAlerts(engine.TickConflictAlerts())),
        SpineStep.Sim(StepId.EramConflictAlerts, static (engine, host) => host.OnEramConflictAlerts(engine.TickEramConflictAlerts())),
        // Which ASDE-X / SAID surface displays each track shows on. Runs on every path because the hysteresis makes
        // the membership depend on the previous second's, so a replay that skipped it would disagree with the live room.
        SpineStep.Sim(StepId.SurfaceMembership, static (engine, _) => engine.TickSurfaceMembership()),
        // The detector runs on every path, like the other two: an alert set a snapshot restore repopulated is
        // re-examined rather than pinned, and only a broadcasting host does anything with the returned diff.
        SpineStep.Sim(StepId.AsdexAlerts, static (engine, host) => engine.TickAsdexAlerts(host)),
        // The hold bars follow the alerts as their own step, traced and timed apart: both are the safety-logic picture of this
        // second's world, and on every path for the same reason.
        SpineStep.Sim(StepId.AsdexHoldBars, static (engine, host) => engine.TickAsdexHoldBars(host)),
        // Runs on every path (ADR 0002 membership: live wins): an empty list outside solo mode, and the evaluator's
        // own record of what it has scored is engine state a replay must rebuild like any other.
        SpineStep.Sim(StepId.SoloTrainingEvaluation, static (engine, host) => host.OnSoloTrainingEvents(engine.TickSoloTrainingEvaluation())),
        // After the detectors, so a proactive rule that reads what visual detection or conflict alerting writes
        // sees the same picture on every path; before the drains, so an airborne check-in emits the tick it is
        // produced.
        SpineStep.Sim(StepId.PilotProactive, static (engine, _) => engine.TickPilotProactive()),
        // After the pilot-proactive step, so the stored situation sees this second's phase changes; on every path,
        // because the hysteresis makes this second's situation depend on last second's.
        SpineStep.Sim(StepId.Situation, static (engine, _) => engine.TickSituation()),
        SpineStep.Sim(StepId.Warnings, static (engine, host) => host.OnWarnings(engine.World.DrainAllWarnings())),
        SpineStep.Sim(StepId.Notifications, static (engine, host) => host.OnNotifications(engine.World.DrainAllNotifications())),
        // Speech before readbacks: two independent buffers feeding one terminal stream, so the only thing their
        // order decides is how a tick's lines read back.
        SpineStep.Sim(StepId.PilotSpeech, static (engine, host) => host.OnPilotSpeech(engine.World.DrainAllPilotSpeech())),
        SpineStep.Sim(StepId.PilotReadbacks, static (engine, host) => host.OnPilotReadbacks(engine.World.DrainAllPilotReadbacks())),
        SpineStep.Sim(StepId.PilotTransmissions, static (engine, host) => engine.DrainPilotTransmissionsInto(host)),
        SpineStep.Sim(StepId.ApproachScores, static (engine, host) => host.OnApproachScores(engine.World.DrainAllApproachScores())),
        SpineStep.Sim(StepId.AutoArrivalStrips, static (engine, _) => engine.TickAutoArrivalStrips()),
        SpineStep.Sim(StepId.AutoApproachDepartureStrips, static (engine, _) => engine.TickAutoApproachDepartureStrips()),
        SpineStep.Sim(StepId.AutoTdlsQueue, static (engine, _) => engine.TickAutoTdlsQueue()),
        SpineStep.Sim(StepId.TdlsAutoWilco, static (engine, _) => engine.TickTdlsAutoWilco()),
        SpineStep.Sim(StepId.TdlsExpiry, static (engine, _) => engine.TickTdlsExpiry()),
        SpineStep.Sim(StepId.TdlsTrackRemoval, static (engine, _) => engine.TickTdlsTrackRemoval()),
        // Immediately before AutoDelete, the only post-physics mutator that removes aircraft, so a strip command's
        // callsign still resolves on the tick it fires.
        SpineStep.Sim(StepId.StripDispatches, static (engine, _) => engine.TickStripDispatches()),
        // What this second's steps touched, handed over before AutoDelete so an item's aircraft still resolves for the
        // DTO the host builds.
        SpineStep.Sim(StepId.StateChanges, static (engine, host) => engine.DrainStateChangesInto(host)),
        // The only step that removes aircraft, on every path (ADR 0002 membership: live wins) — a replay that kept
        // an aircraft the live session auto-deleted drifted until the next snapshot restore snapped it back.
        SpineStep.Sim(StepId.AutoDelete, static (engine, host) => host.OnAutoDeleted(engine.TickAutoDelete())),
        // After AutoDelete, so a track removed this second has its coast registered; a facet whose deadline this second
        // reaches expires here on every run kind, since the coasts are scenario state.
        SpineStep.Sim(StepId.DisconnectCoastExpiry, static (engine, host) => engine.TickDisconnectCoastExpiry(host)),
        SpineStep.Host(StepId.RundownBroadcast, static host => host.RundownBroadcast()),
        SpineStep.Host(StepId.LiveTrafficStatusBroadcast, static host => host.LiveTrafficStatusBroadcast()),
        SpineStep.Host(StepId.PerSecondBroadcasts, static host => host.PerSecondBroadcasts()),
    ];

    public static readonly ImmutableArray<SpineStep> EndOfSecond =
    [
        SpineStep.Sim(StepId.PositionHistory, static (engine, _) => engine.SamplePositionHistory()),
        SpineStep.Sim(
            StepId.WeatherAdvance,
            static (engine, host) =>
            {
                if (engine.AdvanceWeatherTimeline() is { } profile)
                {
                    host.OnWeatherAdvanced(profile);
                }
            }
        ),
        SpineStep.Host(StepId.MetarIssuance, static host => host.IssueMetars()),
        SpineStep.Host(StepId.RecordedActions, static host => host.ApplyRecordedActions()),
        // The controller AI observes the completed second. Gated by RunProfile.RunsControllerAi inside.
        SpineStep.Sim(StepId.ControllerAi, static (engine, _) => engine.TickControllerAi()),
    ];
}
