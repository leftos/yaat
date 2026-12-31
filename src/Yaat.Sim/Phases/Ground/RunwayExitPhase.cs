using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// After landing rollout completes, rolls the aircraft forward along runway
/// centerline edges until a hold-short exit is found, then follows the exit
/// path using <see cref="GroundNavigator"/> with exit-appropriate speed.
///
/// States:
///   RollingOnCenterline — following RWY edges forward, checking for exits
///   FollowingExitPath — navigator follows exit taxiway edges to hold-short
/// </summary>
public sealed class RunwayExitPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("RunwayExitPhase");

    private const double LogIntervalSeconds = 3.0;

    /// <summary>
    /// Lead time (seconds) the aircraft must still have before the branch point for a late
    /// <c>EL</c>/<c>ER</c>/<c>EXIT</c> to be honored. Inside it the pilot is committed to the turn-off.
    ///
    /// <para>
    /// This is purely a <em>reaction</em> budget, aviation-reviewed at 4.0 s: receive/comprehend + readback +
    /// re-plan (AIM 4-4-10.d has the pilot act on acknowledgement, and a refusal is itself a transmission
    /// per 7110.65 §2-1-18.c). It is well under the 5-10 s used for airborne clearances because an exit
    /// instruction during rollout is high-expectancy — AIM 4-3-21.a already has the pilot hunting for a
    /// turnoff. Whether the aircraft can physically <em>make</em> a candidate exit is a separate, explicit
    /// check in <see cref="RunRetargetSearch"/>; do not fold the two back together.
    /// </para>
    /// </summary>
    private const double RetargetLeadSeconds = 4.0;

    /// <summary>
    /// Floor for the retarget lead distance (ft), so a slow-rolling aircraft still needs real room —
    /// roughly one fuselage length, a physical minimum for a nose-wheel steering setup. Binds below ~15 kt,
    /// where it yields well over <see cref="RetargetLeadSeconds"/> of warning anyway.
    /// </summary>
    private const double MinRetargetLeadFt = 100.0;

    /// <summary>
    /// Heading divergence (degrees) from the rollout datum — the heading captured at
    /// <see cref="OnStart"/>, which is what <see cref="TickRolling"/> holds — that counts as the turn-off
    /// having started, even while the navigator is still nominally on the virtual approach segment:
    /// <c>GroundNavigator</c>'s pre-turn blend starts swinging the nose inside the last ~50 ft of a straight.
    /// The datum is held flat with no cross-track correction, and a taxiing aircraft has no crab, so there is
    /// no heading noise for this to trip on.
    /// </summary>
    private const double RetargetMaxHeadingDeviationDeg = 10.0;

    /// <summary>
    /// Length (nm) of the runway-centerline approach leg synthesised as segment 0 when the exit route is rebuilt
    /// for an aircraft that has already passed the branch node. The live route's segment 0 ran from wherever
    /// <c>LandingPhase</c> handed off, down the centerline to the branch; a restore cannot know where that was, so
    /// it reconstructs a leg of this length on the runway heading. Only the leg's <em>bearing</em> shapes the
    /// resumed turn — <c>GroundNavigator</c> reads it as the corner's incoming tangent — but the length has to stay
    /// well clear of the short-connector scale so the runway is not mistaken for one.
    /// </summary>
    private const double RestoredApproachSegmentNm = 0.25;

    /// <summary>
    /// Last exit-route segment of the turn-off: segment 0 is the virtual approach leg to the branch node and segment 1
    /// the first exit edge from it, where the turn arc is flown.
    /// </summary>
    private const int TurnOffLastSegmentIndex = 1;

    /// <summary>
    /// Ground speed (kts) at or below which an aircraft with no exit ahead counts as stopped and the backstop
    /// (<see cref="TryCommitExitBehind"/>) looks for an exit behind it.
    /// </summary>
    private const double BackstopStoppedSpeedKts = 1.0;

    /// <summary>The most unreachable picks <see cref="RunSearchWithLookahead"/> excludes before it gives up; a runway has far fewer exits.</summary>
    private const int MaxUnreachablePicks = 64;

    /// <summary>
    /// Sentinel node ID for the virtual approach segment. The segment from the
    /// aircraft's current position to the exit branch point uses this as FromNodeId.
    /// It never needs to be looked up in the layout — the navigator only resolves
    /// ToNodeId for target coordinates.
    /// </summary>
    public enum ExitState
    {
        RollingOnCenterline,
        FollowingExitPath,
    }

    private ExitState _state = ExitState.RollingOnCenterline;
    private string? _runwayId;
    private TrueHeading _runwayHeading;
    private ExitPreference? _lastResolvedPreference;
    private ExitSide? _inferredSide;
    private double _coastSpeed;
    private double _timeSinceLastLog;

    // Exit target (set when a hold-short is found)
    private GroundNode? _holdShortNode;
    private string? _exitTaxiway;

    // Full exit path including branch point: [branchNode, wp1, wp2, ..., holdShort]
    private List<GroundNode>? _exitPath;

    // Exit path navigation (FollowingExitPath state)
    private TaxiRoute? _exitRoute;

    /// <summary>The other runway's bar the exit's stop holds the nose short of; null when the stop was not cut back. Set with the route.</summary>
    private GroundNode? _stopHeldShortOfBar;

    /// <summary>The cut-back stop leaves the tail inside the landing runway's marking. Set with the route.</summary>
    private bool _stopTailInsideLine;

    // Latched the first tick the whole aircraft is past the landing runway's holding position marking — see Vacated.
    private bool _vacated;
    private GroundNavigator? _navigator;

    // Latched once the turn-off is physically under way — see TurnStarted.
    private bool _turnStarted;

    /// <summary>
    /// The exit route reaches the taxi route stored behind it, so its end is rolled through, not stopped at (set when the route is built).
    /// </summary>
    private bool _rollsIntoStoredRoute;

    /// <summary>
    /// The speed (kts) the exit route's end leads on to a pull-up to the parallel runway's hold-short at — see
    /// <see cref="PullUpReachKts"/>; null when its end is a stop. Planned when the route is first built and snapshotted, so the
    /// route rebuild after a restore keeps it rather than planning it again; dropped for good when the hand-off fails or the
    /// scenario setting is turned off (<see cref="DropPullUpWhenSettingOff"/>).
    /// </summary>
    private double? _pullUpReachKts;

    /// <summary>
    /// Braking rate (kts/s) a pull-up handed off at speed plans its stop at the parallel runway's bar with, the category taxi rate
    /// when lower. No FAA document gives taxi braking rates; this is a modelling judgement.
    /// </summary>
    private const double PullUpBrakeRateKtsPerSec = 3.0;

    /// <summary>Room (ft) the pull-up's braking curve leaves short of the parallel runway's bar stop. A modelling judgement.</summary>
    private const double PullUpStopBufferFt = 10.0;

    // The braking rate the committed exit was chosen with — see TurnOffDecelRate.
    private double? _turnOffDecelRate;

    // The committed exit is behind the aircraft (the forced rollout's backstop): the rollout datum flips to the
    // reciprocal heading once the route to it is built, and stays put if the build fails.
    private bool _backtrackPending;

    // Latched when a backtrack's route is built and the rollout datum flips (see BacktrackCommitted); snapshotted as
    // RunwayExitPhaseDto.BacktrackStarted.
    private bool _backtrackStarted;

    // A back-taxi exit committed behind the stop, latched from the commit until the exit is cleared: the aircraft uses the
    // runway as surface, not as a crossing. Snapshotted so a restored back-taxi keeps that classification.
    private bool _backtracking;

    // The last exit's turn-entry point (ft along from the landing threshold) the no-exit stop plans against, walked on the stop's
    // first tick (NoExitStopPlan.LastExitTurnEntryAlongFt). Derived from the layout and the runway, so it stays out of the snapshot.
    private double? _noExitLastTurnEntryAlongFt;
    private bool _noExitLastExitResolved;

    // The no-exit stop has logged that it engaged, and that it is running off the pavement; phase-local, so a restore may log again.
    private bool _noExitStopLogged;
    private bool _excursionLogged;

    // The crossing runway of a LAHSO clearance voided by the overrun call (snapshotted).
    private string? _voidedLahsoCrossingRunwayId;

    // Segment the exit route was on when the snapshot was taken. The route itself is built from the live ground
    // layout and is not serialized, so the first tick after a restore rebuilds it — and without this the rebuild
    // would restart at segment 0, the virtual approach leg to the branch node, which points backward once the
    // aircraft is past the branch. Zero for a phase that was never restored.
    private int _restoreSegmentIndex;

    // The navigator's snapshot, held by FromSnapshot until the first tick's route rebuild restores the navigator from it,
    // so the rebuilt exit route resumes the primitive the navigator was playing. Null for a phase that was never restored.
    private GroundNavigatorDto? _restoredNavigator;

    // Why FromSnapshot rejected the stored exit path — a node id the current layout lacks, or a consecutive pair with no
    // connecting edge. Held for the first tick's rebuild, which takes the centreline fallback and logs the reason with the
    // callsign, which the restore itself does not have. Null for a phase whose path restored cleanly.
    private string? _restorePathRejectedReason;

    // The aircraft's RequestedExit as it stood when the route was handed to the navigator. A late exit
    // change is "the controller issued something new since we committed", which is identity against this —
    // not against _lastResolvedPreference, which OnStart may have replaced with an inferred-side variant
    // that never matches what the aircraft is carrying. Re-captured by StartExitNavigation, including the
    // route rebuild after a snapshot restore, so it needs no DTO field.
    private ExitPreference? _committedPreference;

    /// <summary>
    /// The hold-short node this aircraft is taxiing to (or null if still searching). Reaching it is what "clear of
    /// the runway" means for <see cref="Simulation.SameRunwayArrivalProtection.TryBuildRollout"/>, which measures the remaining
    /// vacate from here.
    /// </summary>
    public GroundNode? TargetHoldShortNode => _holdShortNode;

    /// <summary>
    /// The exit's stop was cut back to keep the nose at another runway's holding position marking and leaves the tail inside the
    /// landing runway's (<see cref="RunwayTailClearance.Stop.TailInsideLine"/>): the aircraft will not clear the landing runway.
    /// False until the exit route is built.
    /// </summary>
    public bool StopsTailInsideRunwayLine => _stopTailInsideLine;

    /// <summary>
    /// The aircraft has vacated the landing runway: latched the first tick its tail is past the runway's holding position marking
    /// (AIM 4-3-21.b), by the test <see cref="Simulation.RunwayOccupancy.IsVacating"/> makes, whatever its speed. Never set for an
    /// exit that stops inside the runway's holding distance or with its tail inside the runway's line
    /// (<see cref="StopsTailInsideRunwayLine"/>).
    /// </summary>
    public bool Vacated => _vacated;

    /// <summary>
    /// The bearing of the exit path's last edge, from the node before the hold-short to the hold-short
    /// (<see cref="TargetHoldShortNode"/>): the direction the aircraft crosses the cleared runway's holding position marking in.
    /// Null while no exit is committed or the path has no edge.
    /// </summary>
    public TrueHeading? HoldShortApproachHeading =>
        (_exitPath is { Count: >= 2 } path) ? new TrueHeading(GeoMath.BearingTo(path[^2].Position, path[^1].Position)) : null;

    /// <summary>
    /// The hold-short node ID this aircraft is targeting (or null if still searching).
    /// Used by <see cref="SimulationEngine"/> to mark the exit as occupied so other
    /// aircraft don't select the same exit.
    /// </summary>
    public int? TargetHoldShortNodeId => _holdShortNode?.Id;

    /// <summary>The taxiway of the exit this aircraft is committed to, or null while it is still searching.</summary>
    public string? ExitTaxiway => _exitTaxiway;

    /// <summary>
    /// True once a stopped forced rollout has committed to an exit behind it (<see cref="TryCommitExitBehind"/>), through the
    /// backtrack to it: pending until the route is built, latched once the rollout datum has flipped. Both halves survive a
    /// snapshot round trip.
    /// </summary>
    public bool BacktrackCommitted => _backtrackPending || _backtrackStarted;

    /// <summary>
    /// True while the aircraft is rolling along the runway centerline searching for an exit. False once it has committed to an
    /// exit and is following the taxiway path. <see cref="Simulation.RunwayOccupancy"/> classifies a rollout on the centerline as on the
    /// runway's surface, and <see cref="ControllerAi.PositionJurisdiction"/> gives it to local control until it leaves the
    /// centerline, then to ground.
    /// </summary>
    public bool IsOnCenterline => _state == ExitState.RollingOnCenterline;

    /// <summary>
    /// True from the commit to an exit behind the stop (a forced rollout's back-taxi, <see cref="TryCommitExitBehind"/>) until
    /// that exit is cleared: the aircraft uses the runway as surface, not as a crossing (P/CG BACK-TAXI, 7110.65 §3-1-3.d).
    /// <see cref="Simulation.RunwayOccupancy"/> classifies it as on the runway's surface while it has not vacated.
    /// </summary>
    public bool IsBacktracking => _backtrackPending || _backtracking;

    /// <summary>
    /// True once the turn-off is physically under way and a late exit change can no longer be honored:
    /// the navigator has left the virtual approach segment, or the nose has already swung off the runway
    /// heading. Latched — a momentary re-alignment must not reopen the window.
    /// </summary>
    public bool TurnStarted => _turnStarted;

    /// <summary>
    /// True while the navigator flies the turn-off: the virtual approach leg down the runway to the branch node and the
    /// first exit edge from it, where the turn arc is flown. From the following segment on the aircraft is taxiing to the bar.
    /// </summary>
    public bool IsOnTurnOff => (_state == ExitState.FollowingExitPath) && (_exitRoute is { } route) && IsTurnOffSegment(route.CurrentSegmentIndex);

    /// <summary>
    /// True while the navigator flies the approach leg down the runway to the branch node (segment 0), before the turn itself.
    /// </summary>
    public bool IsOnApproachLeg => (_state == ExitState.FollowingExitPath) && (_exitRoute is { CurrentSegmentIndex: 0 });

    /// <summary>
    /// The braking rate (kts/s) the turn-off flies at: the rate <see cref="Tower.LandingPhase"/> chose the committed exit with
    /// (<see cref="ResolvedExitInfo.SelectionDecelRate"/>), or a late <c>EL</c>/<c>ER</c>/<c>EXIT</c> re-target's firm (or
    /// expedite) limit. Null — the category taxi rate — for an exit this phase found on its own, one the rollout committed
    /// without a rate, and one dropped for occupancy at the hand-off.
    /// </summary>
    public double? TurnOffDecelRate => _turnOffDecelRate;

    /// <summary>
    /// True once the phase has ended stopped short of a LAHSO hold-short point with no exit before it to take (the no-exit stop bound
    /// by the LAHSO point, <see cref="NoExitStopPlan.StopStep.AtLahsoPoint"/>): <see cref="PhaseRunner"/> then holds the aircraft
    /// there in <see cref="Tower.RunwayHoldingPhase"/>, as after a landing's own LAHSO stop. Set on the tick the phase completes and
    /// read by the runner on the same tick, so it is not snapshotted.
    /// </summary>
    public bool StoppedForLahso { get; private set; }

    /// <summary>
    /// The crossing runway of a LAHSO clearance the overrun call voided (<see cref="Tower.LandingPhase.CallLahsoOverrun"/>), made in this
    /// phase or carried from the landing at the hand-off: the no-exit stop never brings the aircraft to rest with its nose or tail
    /// between that runway's pavement edges (AIM 4-3-21.b). Null otherwise. Snapshotted.
    /// </summary>
    public string? VoidedLahsoCrossingRunwayId
    {
        get => _voidedLahsoCrossingRunwayId;
        internal set => _voidedLahsoCrossingRunwayId = value;
    }

    /// <summary>
    /// The runway being exited. Captured in <see cref="OnStart"/> from the
    /// aircraft's assigned runway. Used by the client info text to render
    /// "Exiting runway {id} via {taxiway}".
    /// </summary>
    public string? RunwayId => _runwayId;

    public override string Name => "Runway Exit";

    public override void OnStart(PhaseContext ctx)
    {
        ctx.Aircraft.IsOnGround = true;
        _runwayId = ctx.Aircraft.Phases?.AssignedRunway?.Designator;
        // The runway's own heading: the nose may still be crabbed off it, and steering along the nose would leave the runway.
        _runwayHeading = ctx.Aircraft.Phases?.AssignedRunway?.TrueHeading ?? ctx.Aircraft.TrueHeading;
        _lastResolvedPreference = ExitPreference.AsExitInstruction(ctx.Aircraft.Phases?.RequestedExit);
        _coastSpeed = CategoryPerformance.RolloutCoastSpeed(ctx.Category);

        // Infer a side toward where the arrival parks, else from the runway layout (the same side LandingPhase infers). For
        // default (no preference), merge directly. For taxiway-only (EXIT K), store separately — TryFindExitAhead uses it
        // as a soft tiebreaker so taxiways that only exist on one side still work.
        if (
            (_lastResolvedPreference?.Side is null)
            && (ctx.GroundLayout is { HasTaxiGraph: true })
            && (ctx.Aircraft.Phases?.AssignedRunway is not null)
        )
        {
            _inferredSide = InferredSearchSide(ctx.Aircraft, ctx.GroundLayout, _runwayHeading);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ExitInferredExitSideFor(ctx.Aircraft.Callsign, _runwayId, _inferredSide?.ToString() ?? "none");
            }
            _lastResolvedPreference = WithInferredSide(ctx.Aircraft, _lastResolvedPreference, _inferredSide);
        }

        if (ctx.GroundLayout is not { HasTaxiGraph: true })
        {
            Log.ExitNoTaxiGraphRollingOut(ctx.Aircraft.Callsign);
            return;
        }

        TryUseCommittedExit(ctx);

        // A taxi route stored behind the exit is joined from the exit that reaches it, before the general search.
        TryFindJoiningExitForStoredRoute(ctx);

        if (_holdShortNode is null)
        {
            // Search for exits ahead immediately.
            TryFindExitAhead(ctx);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitRwyHdgHoldShort(
                ctx.Aircraft.Callsign,
                _runwayId ?? "?",
                _runwayHeading.Degrees,
                _holdShortNode?.Id.ToString(CultureInfo.InvariantCulture) ?? "searching"
            );
        }
    }

    /// <summary>
    /// If LandingPhase committed a resolved exit, honors it — but only if the hold-short isn't currently occupied. LandingPhase plans
    /// without regard to occupancy so the pilot continues to brake for the commanded exit, only deciding to skip at the last moment.
    /// RunwayExitPhase is that last moment: if another aircraft is now claiming the committed hold-short, or the exit turns off past
    /// the LAHSO stop limit, the commit is dropped and <see cref="OnStart"/> falls through to a fresh analog search that excludes
    /// occupied nodes.
    /// </summary>
    private void TryUseCommittedExit(PhaseContext ctx)
    {
        ResolvedExitInfo? committed = ctx.Aircraft.Phases?.ResolvedExit;
        if (committed is null)
        {
            return;
        }

        ctx.Aircraft.Phases!.ResolvedExit = null;

        bool occupied = ctx.OccupiedHoldShortNodes?.Contains(committed.HoldShortNode.Id) ?? false;
        bool pastLahsoLimit = !occupied && !CommittedExitFitsLahsoLimit(ctx, committed);
        if (pastLahsoLimit)
        {
            Log.ExitCommittedExitTurnsOffPast(ctx.Aircraft.Callsign, committed.TaxiwayName);
        }
        else if (!occupied)
        {
            _holdShortNode = committed.HoldShortNode;
            _exitTaxiway = committed.TaxiwayName;
            _exitPath = committed.Path;
            _turnOffDecelRate = RolloutBraking.CaptureTurnOffRate(committed.SelectionDecelRate, ctx.Category);
            ctx.JoinExitSegmentOccupants?.Invoke();

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ExitUsingCommittedExitPath(ctx.Aircraft.Callsign, _exitTaxiway, string.Join("→", _exitPath.Select(n => n.Id)));
            }
        }
        else
        {
            Log.ExitCommittedExitIsNowOccupied(ctx.Aircraft.Callsign, committed.TaxiwayName);
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        DropPullUpWhenSettingOff(ctx);

        // Judged on the pose the tick starts from, the one RunwayOccupancy sees between ticks, and while held too: a held aircraft
        // rolling past the bar vacates the runway all the same.
        if (_state == ExitState.FollowingExitPath)
        {
            TryLatchVacated(ctx);
        }

        if (HoldsImmobile(ctx))
        {
            SteerWhileHeld(ctx);
            return false;
        }

        if (ctx.GroundLayout is not { HasTaxiGraph: true })
        {
            return TickStopWithoutTaxiGraph(ctx);
        }

        WarnIfRestorePathRejected(ctx);

        if (_state == ExitState.FollowingExitPath)
        {
            if ((_exitRoute is null) && !RebuildExitRouteAfterRestore(ctx))
            {
                return TickRolling(ctx);
            }

            // A late EL/ER/EXIT that arrived while the aircraft is committed but still tracking the
            // centerline re-points it at a different exit. On success the new exit is already loaded, so
            // fall through to the commit block below and hand the fresh route to a new navigator.
            if (!TryRetargetCommittedExit(ctx))
            {
                return TickFollowingExitPath(ctx);
            }
        }

        return TickSeekingExit(ctx);
    }

    /// <summary>
    /// A held exit still rolling keeps steering along its path, as the taxiing and following phases do: the navigator ticks (so
    /// the closed-form curve playback keeps up with the aircraft physics still rolls, and the nose follows the exit's curve rather
    /// than freezing where the HOLD found it), then the hold pins the target speed to zero at the taxi decel rate again
    /// (<see cref="HoldsImmobile"/>). A node short of the route's end is passed as on any tick; the route's end is never
    /// completed while held (no hand-off, no pull-up while the controller has said hold): once the navigator reports it reached
    /// (early, inside its arrival threshold, or passed), the nose keeps the last segment's bearing while the hold brakes the residual
    /// speed away at the taxi rate, and the completion is left to the first un-held tick. At rest, or off the exit path, the hold only
    /// pins the speed.
    /// </summary>
    private void SteerWhileHeld(PhaseContext ctx)
    {
        bool rollingOnExitPath =
            (_state == ExitState.FollowingExitPath)
            && (ctx.Aircraft.GroundSpeed >= FlightPhysics.StationaryGroundSpeedKts)
            && (ctx.GroundLayout is { HasTaxiGraph: true });
        if (!rollingOnExitPath || (_exitRoute is not { } exitRoute) || (_navigator is not { } navigator))
        {
            return;
        }

        if (exitRoute.CurrentSegmentIndex + 1 < exitRoute.Segments.Count)
        {
            TickFollowingExitPath(ctx);
        }
        else if (navigator.Tick(ctx, IsExitStopSegment(ctx), _ => true) == NavigatorResult.ArrivedAtNode)
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(exitRoute.Segments[^1].Edge.ArrivalBearing);
        }

        HoldsImmobile(ctx);
    }

    /// <summary>
    /// Holds the aircraft where it is under a HOLD (or a give-way not on the runway it is leaving, which waits for the taxi instead):
    /// true when held.
    /// </summary>
    private static bool HoldsImmobile(PhaseContext ctx)
    {
        if (!ctx.Aircraft.Ground.IsImmobile || ctx.Aircraft.HasGiveWayPendingOnLandingRunway)
        {
            return false;
        }

        ctx.Targets.TargetSpeed = 0;
        ctx.Targets.DesiredDecelRate = CategoryPerformance.TaxiDecelRate(ctx.Category);
        return true;
    }

    /// <summary>
    /// A snapshot restore brings back the state, the waypoint nodes and the navigator, but the exit route is built from the live
    /// ground layout and is not serialized — so it comes back null. TickFollowingExitPath reads a null route as "exit complete",
    /// which would end the phase without CompleteExit's cleanup. Rebuild it here, mirroring the sibling navigator-owning phases
    /// that defer their route build to the first tick after restore. The rebuild resumes on the segment the route was on, so an
    /// aircraft already past the branch node keeps following the exit instead of turning back onto the runway. False when the
    /// rebuild failed and the phase fell back to the centreline.
    /// </summary>
    private bool RebuildExitRouteAfterRestore(PhaseContext ctx)
    {
        int resumeIndex = ResumeSegmentIndexAfterRestore(ctx);
        _restoreSegmentIndex = 0;
        if (StartExitNavigation(ctx, resumeIndex, restored: true))
        {
            return true;
        }

        // Rebuild failed (layout gone, or an edge on the stored path no longer exists). Fall back to the centerline search rather
        // than silently declaring the exit complete — same recovery the build-time failure path takes. A rejected restored path
        // was already logged and cleared at the top of this tick; only the navigator the phase came back with is left to drop, so
        // a later exit build starts a fresh one and a later snapshot does not carry it on.
        if (_restoredNavigator is { } staleNavigator)
        {
            Log.ExitExitRouteCouldNotBe(
                ctx.Aircraft.Callsign,
                string.Join("→", _exitPath?.Select(node => node.Id) ?? []),
                staleNavigator.TargetNodeId
            );
        }

        // Back on the centreline the aircraft occupies the runway again; its next exit latches afresh.
        _restoredNavigator = null;
        _vacated = false;
        _state = ExitState.RollingOnCenterline;
        ClearCommittedExit();
        return false;
    }

    /// <summary>Rolling on the centreline: looks for an exit ahead, and once one is found hands its route to the navigator.</summary>
    private bool TickSeekingExit(PhaseContext ctx)
    {
        // Re-check preference if changed mid-phase
        var currentPref = ExitPreference.AsExitInstruction(ctx.Aircraft.Phases?.RequestedExit);
        if (currentPref != _lastResolvedPreference && _holdShortNode is null)
        {
            _lastResolvedPreference = currentPref;
            TryFindExitAhead(ctx);
        }

        // Exit found — build route with virtual approach segment and hand to navigator
        if (_holdShortNode is not null && _state == ExitState.RollingOnCenterline)
        {
            if (StartExitNavigation(ctx, resumeSegmentIndex: 0, restored: false))
            {
                return TickFollowingExitPath(ctx);
            }

            // Route construction failed. Clear and keep searching — on the rollout heading, since a backtrack that
            // never got its route never turned the aircraft around.
            ClearCommittedExit();
        }

        return TickRolling(ctx);
    }

    private void ClearCommittedExit()
    {
        _holdShortNode = null;
        _exitTaxiway = null;
        _exitPath = null;
        _backtrackPending = false;
        _backtracking = false;
        _restorePathRejectedReason = null;
        _turnOffDecelRate = null;
    }

    /// <summary>
    /// Emit the restore-rejection warning once, on the first tick after a restore, whatever state the phase came back
    /// in: a rejected stored path also lands a <c>RollingOnCenterline</c> phase that carries a restored hold-short, and
    /// that state never enters the <c>FollowingExitPath</c> rebuild. Clears the reason so it is logged exactly once.
    /// </summary>
    private void WarnIfRestorePathRejected(PhaseContext ctx)
    {
        if (_restorePathRejectedReason is not { } reason)
        {
            return;
        }

        Log.ExitRestoredExitPathRejectedFalling(ctx.Aircraft.Callsign, reason);
        _restorePathRejectedReason = null;
    }

    /// <summary>
    /// Rollout at an airport with no taxi graph (no layout at all, or a runway-only one). There is no exit
    /// graph to search, so there is no exit to find and nowhere to taxi: the aircraft rolls out to a stop on
    /// the runway, holding the rollout heading, and the phase completes there. Completing is the point — it
    /// starts the queued <see cref="HoldingAfterExitPhase"/>, which is what the engine's no-taxi-graph
    /// auto-delete keys on to remove an aircraft that can never leave the pavement. Writes the same control
    /// targets as <see cref="TickRolling"/> except for the speed, and lets FlightPhysics brake the aircraft.
    /// </summary>
    private bool TickStopWithoutTaxiGraph(PhaseContext ctx)
    {
        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.TargetSpeed = 0;
        ctx.Targets.DesiredDecelRate = CategoryPerformance.TaxiDecelRate(ctx.Category);
        ctx.Targets.TurnRateOverride = CategoryPerformance.GroundTurnRate(ctx.Category);

        return ctx.Aircraft.GroundSpeed < FlightPhysics.StationaryGroundSpeedKts;
    }

    /// <summary>
    /// Analog centerline rolling: steer along the runway heading (no node walking) and continuously search for exits ahead. Writes
    /// ControlTargets and lets FlightPhysics integrate — no direct pose or IAS writes. With no exit committed the aircraft is
    /// stopping on the remaining runway (<see cref="ApplyNoExitStop"/>, the rollout's own law), so it reaches the 0.1 kt
    /// StationaryGroundSpeedKts floor only at the end of that stop, where it holds the heading it stopped on.
    /// </summary>
    private bool TickRolling(PhaseContext ctx)
    {
        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.TargetSpeed = _coastSpeed;
        // Use ground rollout decel (category-specific, 5 kt/s jet, 2 kt/s
        // piston) rather than the airborne default from AircraftPerformance.DecelRate.
        ctx.Targets.DesiredDecelRate = CategoryPerformance.TaxiDecelRate(ctx.Category);
        // Use ground turn rate (12 deg/s jet, 20 deg/s piston) rather than the
        // airborne turn rate (~2.5 deg/s). On the ground FlightPhysics uses this
        // override via TurnRateOverride.
        ctx.Targets.TurnRateOverride = CategoryPerformance.GroundTurnRate(ctx.Category);

        // Continuously search for exits ahead
        if (_holdShortNode is null)
        {
            TryFindExitAhead(ctx);
        }

        // Stopped with no free exit ahead (the no-exit stop below, or a forced landing that stopped short of its end). Stopped at a
        // LAHSO hold-short point with none before it, the phase ends and PhaseRunner holds the aircraft there (AIM 4-3-11.b.6).
        if ((_holdShortNode is null) && !IsRolling(ctx.Aircraft))
        {
            if (IsStoppedShortOfLahsoPoint(ctx))
            {
                StoppedForLahso = true;
                Log.ExitStoppedShortOfTheLAHSO(ctx.Aircraft.Callsign);
                return true;
            }

            return TickStoppedWithoutExit(ctx);
        }

        if (_holdShortNode is null)
        {
            ApplyNoExitStop(ctx);
        }

        _timeSinceLastLog += ctx.DeltaSeconds;
        if (_timeSinceLastLog >= LogIntervalSeconds)
        {
            _timeSinceLastLog = 0;
            if (Log.IsEnabled(LogLevel.Trace))
            {
                Log.ExitRollingGsKtsHdg(ctx.Aircraft.Callsign, ctx.Aircraft.GroundSpeed, ctx.Aircraft.TrueHeading.Degrees);
            }
        }

        return false;
    }

    /// <summary>
    /// The sides each taxiway is searched on for an exit that reaches the stored route, in the order they are tried.
    /// </summary>
    private static readonly ExitSide[] JoinSearchSides = [ExitSide.Left, ExitSide.Right];

    /// <summary>An exit whose end the stored route joins: the exit, the preference it was searched under, and its distance ahead
    /// along the runway from the aircraft.</summary>
    private readonly record struct JoiningExit(AirportGroundLayout.CenterlineExitResult Found, ExitPreference Preference, double AlongNm);

    /// <summary>
    /// The exit that reaches a taxi route stored behind it (<see cref="PhaseList.TaxiRoute"/>, a TAXI given on the rollout), when its
    /// turn-off is the one that TAXI implied (<see cref="PhaseList.TaxiImpliedExit"/> standing as
    /// <see cref="PhaseList.RequestedExit"/>), whatever side that implied exit carries — one picked from the rollout's makeable exits
    /// names it, and <see cref="WalkForExit"/> then refuses candidates off it: the implied taxiway on each side first, then every exit
    /// taxiway the runway lists ahead from the aircraft, on each side, the nearest exit whose end the stored route joins
    /// (<see cref="Commands.GroundCommandHandler.JoinStoredRoute"/>) committed as any search's pick, one too short for the aircraft
    /// taken only when no other joins. An exit the controller named, or one already committed, is never re-chosen; when no exit
    /// joins, <see cref="TryFindExitAhead"/> runs unchanged.
    /// </summary>
    private void TryFindJoiningExitForStoredRoute(PhaseContext ctx)
    {
        if (
            (_holdShortNode is not null)
            || (ctx.GroundLayout is not { } layout)
            || (ctx.Aircraft.Phases is not { TaxiRoute: { } stored } phases)
            || (phases.RequestedExit is not { Taxiway: { } implied } requested)
            || !ReferenceEquals(requested, phases.TaxiImpliedExit)
            || (_runwayId is null)
            || (PhaseSearch(ctx) is not { } search)
        )
        {
            return;
        }

        var refusedOffSide = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (TryCommitJoiningExit(ctx, stored, search, implied, refusedOffSide))
        {
            return;
        }

        List<JoiningExit> fitting = [];
        List<JoiningExit> tooShort = [];
        foreach (JoiningExit hit in JoiningExitsAhead(ctx, stored, search, implied, refusedOffSide))
        {
            (RunwayTailClearance.IsTooShortForAutomaticExit(hit.Found, ctx.Aircraft) ? tooShort : fitting).Add(hit);
        }

        List<JoiningExit> candidates = (fitting.Count > 0) ? fitting : tooShort;
        if (candidates.Count == 0)
        {
            return;
        }

        JoiningExit nearest = candidates.MinBy(static hit => hit.AlongNm);
        CommitFoundExit(ctx, nearest.Found.HoldShort, nearest.Found.Taxiway, nearest.Found.Path, nearest.Found.ExitAngle, nearest.Preference);
    }

    /// <summary>
    /// The exits ahead of the aircraft on a taxiway other than the implied one whose end the stored route joins: each exit taxiway the
    /// runway lists ahead of it, on both sides, searched with the taxiway and side named. Naming both leaves out the automatic search's
    /// own backward-exit and too-short checks (<see cref="WalkForExit"/>), so the caller takes the nearest ahead and prefers one the
    /// aircraft fits over one too short for it: the join to the stored route is what admits the exit, whatever angle the layout gives
    /// it (E north of SFO 28R measures 111° and is the exit both the E and C routes are joined from).
    /// </summary>
    private IEnumerable<JoiningExit> JoiningExitsAhead(
        PhaseContext ctx,
        TaxiRoute stored,
        ExitAheadSearch search,
        string implied,
        HashSet<string> refusedOffSide
    )
    {
        if ((ctx.GroundLayout is not { } layout) || (_runwayId is null))
        {
            yield break;
        }

        HashSet<string> seededAhead = layout.TaxiwaysSeededAhead(
            ctx.Aircraft.Position.Lat,
            ctx.Aircraft.Position.Lon,
            _runwayHeading,
            _runwayId,
            excludeBranchPoints: null
        );
        foreach (string taxiway in layout.ExitListTaxiways(_runwayId))
        {
            if (!seededAhead.Contains(taxiway) || string.Equals(taxiway, implied, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (ExitSide side in JoinSearchSides)
            {
                var preference = new ExitPreference { Taxiway = taxiway, Side = side };
                if (FindJoiningExit(ctx, stored, search, preference, refusedOffSide) is not { } found)
                {
                    continue;
                }

                double alongNm = GeoMath.AlongTrackDistanceNm(found.Path[0].Position, ctx.Aircraft.Position, search.RunwayHeading);
                if (alongNm > 0)
                {
                    yield return new JoiningExit(found, preference, alongNm);
                }
            }
        }
    }

    /// <summary>
    /// <paramref name="taxiway"/> searched on each side (<see cref="RunSearchWithLookahead"/> with the side named explicitly, as an
    /// exit instruction names one), the first exit whose end the stored route joins committed (<see cref="CommitFoundExit"/>); true
    /// when one was, false when neither side is an exit or neither reaches the route.
    /// </summary>
    private bool TryCommitJoiningExit(PhaseContext ctx, TaxiRoute stored, ExitAheadSearch search, string taxiway, HashSet<string> refusedOffSide)
    {
        foreach (ExitSide side in JoinSearchSides)
        {
            var preference = new ExitPreference { Taxiway = taxiway, Side = side };
            if (FindJoiningExit(ctx, stored, search, preference, refusedOffSide) is not { } found)
            {
                continue;
            }

            CommitFoundExit(ctx, found.HoldShort, found.Taxiway, found.Path, found.ExitAngle, preference);
            return true;
        }

        return false;
    }

    /// <summary>
    /// The exit <paramref name="preference"/> is searched for whose end the stored route joins (<see cref="ReachesStoredRoute"/>),
    /// the search's pass that passes by an exit too short for the aircraft first and the one that takes it when nothing else fits.
    /// </summary>
    private AirportGroundLayout.CenterlineExitResult? FindJoiningExit(
        PhaseContext ctx,
        TaxiRoute stored,
        ExitAheadSearch search,
        ExitPreference preference,
        HashSet<string> refusedOffSide
    )
    {
        AirportGroundLayout.CenterlineExitResult? found =
            RunSearchWithLookahead(ctx, search, new SearchPass(preference, SkipTooShort: true), ctx.OccupiedHoldShortNodes, refusedOffSide)
            ?? RunSearchWithLookahead(ctx, search, new SearchPass(preference, SkipTooShort: false), ctx.OccupiedHoldShortNodes, refusedOffSide);
        return ((found is { } exit) && ReachesStoredRoute(stored, exit)) ? found : null;
    }

    /// <summary>
    /// True when the stored route can be joined from the end of <paramref name="found"/>: its hold-short node, the node it came
    /// from and its taxiway, the runway left (<see cref="Commands.GroundCommandHandler.JoinStoredRoute"/> is not null).
    /// </summary>
    private bool ReachesStoredRoute(TaxiRoute stored, AirportGroundLayout.CenterlineExitResult found) =>
        (found.Path.Count >= 2)
        && (
            // Probed with the taxiway the search found where the join at the exit's end uses <see cref="HoldTaxiway"/> (the last
            // exit-route segment's name, which a corner arc can rename, <see cref="ContinuationTaxiwayName"/>); the landing's own
            // JoinAt probe names the exit's taxiway the same way.
            Commands.GroundCommandHandler.JoinStoredRoute(
                stored,
                new Commands.GroundCommandHandler.StoredRouteJoin(found.HoldShort, found.Path[^2], found.Taxiway, _runwayId)
            )
            is not null
        );

    /// <summary>
    /// Search for the nearest exit ahead of the aircraft using the runway
    /// centerline graph. If the preferred taxiway isn't found ahead, relaxes
    /// the preference (taxiway → side → any) until an exit is found.
    /// Sets _holdShortNode/_exitTaxiway/_exitPath if found.
    ///
    /// Lookahead rule (mirrors <see cref="AirportGroundLayout.FindOnSidePreferredExit"/>):
    /// when there is a side preference (explicit or inferred) and the BFS at a
    /// given centerline returns an off-side hold-short (because the on-side was
    /// occupied or doesn't exist there), defer that candidate and continue
    /// walking forward for an on-side option. Only commit the deferred off-side
    /// fallback when the walk exhausts.
    /// </summary>
    private void TryFindExitAhead(PhaseContext ctx)
    {
        // Occupied hold-short nodes are excluded at the BFS level so the finder
        // returns the next-best unoccupied exit at each centerline node, rather
        // than returning an occupied exit that we'd have to skip post-hoc (which
        // would miss other exits from the same centerline node).
        var refusedOffSide = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (SearchExitAhead(ctx, ctx.OccupiedHoldShortNodes, refusedOffSide) is not { } hit)
        {
            return;
        }

        CommitFoundExit(ctx, hit.Found.HoldShort, hit.Found.Taxiway, hit.Found.Path, hit.Found.ExitAngle, hit.Preference);
        if (!hit.FromTiebreaker)
        {
            ReportNamedExitOnlyOffSide(ctx, refusedOffSide);
        }
    }

    /// <summary>
    /// The exit <see cref="TryFindExitAhead"/> would take ahead of the aircraft with <paramref name="occupied"/> excluded,
    /// this phase's search (<see cref="PhaseSearch"/>) fed to the shared entry
    /// (<see cref="FindExitAhead(PhaseContext, ExitAheadSearch, HashSet{int}?, HashSet{string})"/>).
    /// </summary>
    private (AirportGroundLayout.CenterlineExitResult Found, ExitPreference? Preference, bool FromTiebreaker)? SearchExitAhead(
        PhaseContext ctx,
        HashSet<int>? occupied,
        HashSet<string> refusedOffSide
    ) => PhaseSearch(ctx) is { } search ? FindExitAhead(ctx, search, occupied, refusedOffSide) : null;

    /// <summary>
    /// This phase's search ahead: its runway, heading and preference, judging reach while the no-exit stop has engaged on this
    /// landing (<see cref="PhaseList.NoExitReachTestActive"/>); null before the runway is known.
    /// </summary>
    private ExitAheadSearch? PhaseSearch(PhaseContext ctx) =>
        _runwayId is null
            ? null
            : new ExitAheadSearch(_runwayId, _runwayHeading, _lastResolvedPreference, _inferredSide, JudgesReach(ctx.Aircraft))
            {
                LahsoStopLimitNm = LahsoStopLimitNmFor(ctx.Aircraft),
            };

    /// <summary>
    /// The LAHSO stop limit <paramref name="aircraft"/>'s exits are judged against while its clearance stands
    /// (<see cref="PhaseList.LahsoHoldShort"/>, kept until it is clear of the runway): the landing's own limit
    /// (<see cref="Tower.LandingPhase.LahsoStopLimitNm(double, string)"/>), so both phases judge an exit by one rule; null without LAHSO.
    /// </summary>
    private static double? LahsoStopLimitNmFor(AircraftState aircraft) =>
        aircraft.Phases?.LahsoHoldShort is { } lahso ? Tower.LandingPhase.LahsoStopLimitNm(lahso.DistFromThresholdNm, aircraft.AircraftType) : null;

    /// <summary>
    /// True when an exit branching at <paramref name="branchNode"/> at <paramref name="exitAngleDeg"/> leaves the assigned runway by
    /// <paramref name="stopLimitNm"/> from its landing threshold: the landing's own judge (<see cref="Tower.LandingPhase.TurnOffFitsBefore"/>,
    /// the branch point plus the turn-off arc's run-on). True without an assigned runway, which has nothing to measure from.
    /// </summary>
    private static bool TurnOffFitsLahsoLimit(AircraftState aircraft, AirportGroundLayout layout, LahsoExitGeometry exit, double stopLimitNm)
    {
        if (aircraft.Phases?.AssignedRunway is not { } runway)
        {
            return true;
        }

        // Measured against the runway's true heading, never the aircraft's: the landing measures the same exit from its plan's
        // runway heading, and a degree or two of crab must not turn one phase's verdict into the other's.
        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        GroundNode branchNode = exit.Path[0];
        double exitAngleDeg = layout.MeasureExitAngle(exit.Path, exit.HoldShort, exit.Taxiway, runway.TrueHeading);
        double branchFromThresholdNm = GeoMath.AlongTrackDistanceNm(branchNode.Position, threshold, runway.TrueHeading);
        return Tower.LandingPhase.TurnOffFitsBefore(branchFromThresholdNm, exitAngleDeg, runway.WidthFt, stopLimitNm);
    }

    /// <summary>The exit a LAHSO judgement measures: its path from the branch point, its hold-short bar and its taxiway.</summary>
    private readonly record struct LahsoExitGeometry(IReadOnlyList<GroundNode> Path, GroundNode HoldShort, string Taxiway);

    /// <summary>
    /// <see cref="TurnOffFitsLahsoLimit"/> for a candidate of a centreline walk, its angle measured against the runway's true heading
    /// whatever heading the walk ran on; true without LAHSO and for the exit onto the LAHSO crossing runway itself
    /// (<see cref="Tower.LandingPhase.IsLahsoCrossingRunwayExit"/>). The runway exit's judge of an exit against the LAHSO limit, the same rule
    /// the landing applies (<see cref="Tower.LandingPhase.TurnOffFitsBefore"/>).
    /// </summary>
    internal static bool FitsLahsoLimit(
        AircraftState aircraft,
        AirportGroundLayout layout,
        AirportGroundLayout.CenterlineExitResult candidate,
        double? stopLimitNm
    ) =>
        (stopLimitNm is not { } limit)
        || Tower.LandingPhase.IsLahsoCrossingRunwayExit(aircraft, candidate.Taxiway)
        || TurnOffFitsLahsoLimit(aircraft, layout, new LahsoExitGeometry(candidate.Path, candidate.HoldShort, candidate.Taxiway), limit);

    /// <summary>
    /// True when the exit the landing committed (<paramref name="committed"/>) turns off within the LAHSO stop limit, or there is no
    /// limit, or it is the exit onto the LAHSO crossing runway itself. The landing only hands off such an exit; this is the runway
    /// exit's own check of the same rule.
    /// </summary>
    private static bool CommittedExitFitsLahsoLimit(PhaseContext ctx, ResolvedExitInfo committed)
    {
        if (
            (LahsoStopLimitNmFor(ctx.Aircraft) is not { } limit)
            || (ctx.GroundLayout is not { } layout)
            || (committed.Path.Count == 0)
            || Tower.LandingPhase.IsLahsoCrossingRunwayExit(ctx.Aircraft, committed.TaxiwayName)
        )
        {
            return true;
        }

        return TurnOffFitsLahsoLimit(
            ctx.Aircraft,
            layout,
            new LahsoExitGeometry(committed.Path, committed.HoldShortNode, committed.TaxiwayName),
            limit
        );
    }

    /// <summary>Whether <paramref name="aircraft"/>'s exit searches judge reach: once the no-exit stop has engaged on this landing.</summary>
    private static bool JudgesReach(AircraftState aircraft) => aircraft.Phases?.NoExitReachTestActive == true;

    /// <summary>
    /// What the runway exit's search ahead runs on: the runway rolled on (<paramref name="RunwayId"/>, along
    /// <paramref name="RunwayHeading"/>), the exit preference it searches under (the instruction, with the inferred side merged in
    /// when the instruction names none), the side inferred toward where the arrival parks, and whether the walk's pick is judged by
    /// the reach test (<paramref name="JudgeReach"/>: only once the no-exit stop has engaged on this landing,
    /// <see cref="PhaseList.NoExitReachTestActive"/>; otherwise the walk's pick is taken).
    /// </summary>
    public readonly record struct ExitAheadSearch(
        string RunwayId,
        TrueHeading RunwayHeading,
        ExitPreference? Preference,
        ExitSide? InferredSide,
        bool JudgeReach
    )
    {
        /// <summary>
        /// The LAHSO stop limit (nm from the landing threshold, <see cref="LahsoStopLimitNmFor"/>) every exit the search takes must
        /// turn off by, in every stage of the relaxation — a hard limit, never relaxed; null without LAHSO.
        /// </summary>
        public required double? LahsoStopLimitNm { get; init; }
    }

    /// <summary>One pass of the search's relaxation: the preference it walks under, and whether it passes by an exit too short.</summary>
    private readonly record struct SearchPass(ExitPreference? Preference, bool SkipTooShort);

    /// <summary>
    /// The search the runway exit would run for <paramref name="aircraft"/> if it started now rolling along
    /// <paramref name="heading"/>, built as <see cref="OnStart"/> builds it from <paramref name="arrivalSide"/> (the side toward
    /// where the arrival parks, <see cref="ArrivalSide"/>), judging reach once the no-exit stop has engaged on this landing; null
    /// without an assigned runway or a taxi graph. <see cref="Tower.LandingPhase"/> asks it whether an exit is still available
    /// before it plans a stop on the runway, and while that stop is engaged.
    /// </summary>
    public static ExitAheadSearch? ExitAheadSearchFor(AircraftState aircraft, AirportGroundLayout? layout, TrueHeading heading, ExitSide? arrivalSide)
    {
        if ((aircraft.Phases?.AssignedRunway is not { } runway) || (layout is not { HasTaxiGraph: true }))
        {
            return null;
        }

        ExitPreference? preference = aircraft.Phases.RequestedExit;
        ExitSide? inferred = preference?.Side is null ? arrivalSide : null;
        return new ExitAheadSearch(runway.Designator, heading, WithInferredSide(aircraft, preference, inferred), inferred, JudgesReach(aircraft))
        {
            LahsoStopLimitNm = LahsoStopLimitNmFor(aircraft),
        };
    }

    /// <summary>
    /// The side toward where <paramref name="aircraft"/> parks, else from its assigned runway's layout, inferred along
    /// <paramref name="heading"/> (<see cref="ArrivalExitSide.Resolve(AircraftState, RunwayInfo, AirportGroundLayout, TrueHeading)"/>);
    /// null without an assigned runway. The input <see cref="ExitAheadSearchFor"/> takes, resolved once by its caller.
    /// </summary>
    public static ExitSide? ArrivalSide(AircraftState aircraft, AirportGroundLayout layout, TrueHeading heading) =>
        aircraft.Phases?.AssignedRunway is { } runway ? ArrivalExitSide.Resolve(aircraft, runway, layout, heading) : null;

    /// <summary>
    /// The side toward where the arrival parks, else from the runway layout (the side the landing infers); asked only when the
    /// preference names no side.
    /// </summary>
    private static ExitSide? InferredSearchSide(AircraftState aircraft, AirportGroundLayout layout, TrueHeading heading) =>
        ArrivalSide(aircraft, layout, heading);

    /// <summary>
    /// <paramref name="preference"/> with <paramref name="inferred"/> as its side, its taxiway kept; unchanged without one, and for an exit
    /// onto another runway, whose side is a hard one (<see cref="AirportGroundLayout.FindRunwayExitFrom"/>).
    /// </summary>
    private static ExitPreference? WithInferredSide(AircraftState aircraft, ExitPreference? preference, ExitSide? inferred) =>
        (inferred is { } side) && !Pilot.PilotResponder.IsRunwayExit(aircraft, preference?.Taxiway)
            ? new ExitPreference
            {
                Side = side,
                Taxiway = preference?.Taxiway,
                HoldShortRunway = preference?.HoldShortRunway,
            }
            : preference;

    /// <summary>
    /// The runway exit's search for an exit ahead, the one entry both it and <see cref="Tower.LandingPhase"/> call: the exit it
    /// would take with <paramref name="occupied"/> excluded, with the preference it was found under and whether it came from the
    /// inferred-side tiebreaker; null when the relaxation (taxiway → side → any) finds nothing it can reach. An exit the aircraft
    /// fits comes first under every preference of the relaxation; only when none fits under any does the relaxation run again
    /// taking the best one anyway (it stops short of the other runway, not clear), so a too-short exit on the preferred side never
    /// wins over one that fits under a relaxed preference.
    /// </summary>
    public static (AirportGroundLayout.CenterlineExitResult Found, ExitPreference? Preference, bool FromTiebreaker)? FindExitAhead(
        PhaseContext ctx,
        ExitAheadSearch search,
        HashSet<int>? occupied,
        HashSet<string> refusedOffSide
    ) =>
        FindExitAhead(ctx, search, occupied, refusedOffSide, skipTooShort: true)
        ?? FindExitAhead(ctx, search, occupied, refusedOffSide, skipTooShort: false);

    /// <summary>
    /// The exit the controller's instruction (<c>EL</c>/<c>ER</c>/<c>EXIT</c>, <see cref="PhaseList.RequestedExit"/>) names, still
    /// ahead and reachable, occupied or not and with no relaxation of the instruction; null without an instruction or when no such
    /// exit is ahead. Runs the same search as <see cref="FindExitAhead(PhaseContext, ExitAheadSearch, HashSet{int}?, HashSet{string})"/>.
    /// </summary>
    public static AirportGroundLayout.CenterlineExitResult? FindInstructedExitAhead(PhaseContext ctx, ExitAheadSearch search)
    {
        if (ExitPreference.AsExitInstruction(ctx.Aircraft.Phases?.RequestedExit) is not { } instructed)
        {
            return null;
        }

        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return RunSearchWithLookahead(ctx, search, new SearchPass(instructed, SkipTooShort: true), occupied: null, refused)
            ?? RunSearchWithLookahead(ctx, search, new SearchPass(instructed, SkipTooShort: false), occupied: null, refused);
    }

    /// <summary>
    /// The one judge of "the exits ahead are occupied" for the instructor line: true when <paramref name="search"/>, with no hold-short
    /// counted occupied and reach not judged, finds an exit ahead (a given-up taxiway left out while rolling, as every search of this
    /// phase does) — so the aircraft has no exit only because those ahead are taken.
    /// </summary>
    public static bool ExitAheadOccupied(PhaseContext ctx, ExitAheadSearch search) =>
        FindExitAhead(ctx, search with { JudgeReach = false }, occupied: [], new HashSet<string>(StringComparer.OrdinalIgnoreCase)) is not null;

    /// <summary>
    /// One pass of <see cref="FindExitAhead(PhaseContext, ExitAheadSearch, HashSet{int}?, HashSet{string})"/>'s relaxation: with
    /// <paramref name="skipTooShort"/> every search passes by an exit too short for the aircraft
    /// (<see cref="RunwayTailClearance.IsTooShortForAutomaticExit"/>) that the controller did not name.
    /// </summary>
    private static (AirportGroundLayout.CenterlineExitResult Found, ExitPreference? Preference, bool FromTiebreaker)? FindExitAhead(
        PhaseContext ctx,
        ExitAheadSearch search,
        HashSet<int>? occupied,
        HashSet<string> refusedOffSide,
        bool skipTooShort
    )
    {
        if (ctx.GroundLayout is null)
        {
            return null;
        }

        // Soft tiebreaker: when the preference has a taxiway but no side, try
        // with the inferred side first. If nothing found, fall through to the
        // normal relaxation loop with the original preference.
        if ((search.Preference is { Taxiway: not null, Side: null }) && (search.InferredSide is not null))
        {
            var tiebreakerPref = new ExitPreference
            {
                Taxiway = search.Preference.Taxiway,
                Side = search.InferredSide.Value,
                HoldShortRunway = search.Preference.HoldShortRunway,
            };
            if (RunSearchWithLookahead(ctx, search, new SearchPass(tiebreakerPref, skipTooShort), occupied, refusedOffSide) is { } tiebreak)
            {
                return (tiebreak, tiebreakerPref, true);
            }
        }

        // Try with current preference, then relax until we find something.
        ExitPreference? preference = search.Preference;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (RunSearchWithLookahead(ctx, search, new SearchPass(preference, skipTooShort), occupied, refusedOffSide) is { } found)
            {
                return (found, preference, false);
            }

            // Relax preference: taxiway → side → any
            if (preference?.Taxiway is not null)
            {
                preference = new ExitPreference { Side = preference.Side };
            }
            else if (preference?.Side is not null)
            {
                preference = null;
            }
            else
            {
                break; // Already at "any", nothing more to relax
            }
        }

        return null;
    }

    /// <summary>
    /// Stopped on the runway with no free exit ahead. A forced (CLANDF) rollout backtracks to the nearest exit behind it
    /// on its own (<see cref="TryCommitExitBehind"/>). Any other aircraft stays stopped — reversing on the runway needs
    /// ATC approval (AIM 4-3-21.a) — and re-searches every tick, taking an exit ahead that clears. Unless the rollout already
    /// made it, the pilot makes its one call that it cannot exit (nor, for a forced rollout, find one behind), whether the exits
    /// ahead are occupied or there are none, and waits for an instructor TAXI or EXIT. A taxiway the crew gave up on the rollout counts
    /// as an exit ahead here: the give-up was about speed, and a stopped aircraft may taxi forward to it (<see cref="IsGivenUp"/>).
    /// </summary>
    private bool TickStoppedWithoutExit(PhaseContext ctx)
    {
        ctx.Targets.TargetSpeed = 0;
        if ((ctx.Aircraft.Phases?.ForcedRollout == true) && TryCommitExitBehind(ctx))
        {
            return false;
        }

        if (ctx.Aircraft.Phases is { ReportedNoExitAhead: false })
        {
            ReportNoExitAhead(ctx, _runwayId, _runwayHeading, PhaseExitAheadOccupied(ctx), stopped: true);
        }

        return false;
    }

    /// <summary>This phase's question to the one occupancy judge (<see cref="ExitAheadOccupied(PhaseContext, ExitAheadSearch)"/>).</summary>
    private bool PhaseExitAheadOccupied(PhaseContext ctx) => (PhaseSearch(ctx) is { } search) && ExitAheadOccupied(ctx, search);

    /// <summary>
    /// No exit ahead the aircraft can take while rolling, so it brakes to a stop on the remaining runway by the rollout's own law
    /// (<see cref="NoExitStopPlan"/>, the routine rollout rate in place of the taxi rate), measured from the landing threshold of
    /// the assigned runway. The crew makes its one "unable to exit" call as the final stop begins. Without an assigned runway the
    /// aircraft keeps the coast speed <see cref="TickRolling"/> set.
    /// </summary>
    private void ApplyNoExitStop(PhaseContext ctx)
    {
        if (ComputeNoExitStop(ctx) is not { } plan)
        {
            return;
        }

        if (ReplanAfterLahsoOverrun(ctx, plan) is not { } binding)
        {
            return;
        }

        (NoExitStopPlan.StopStep stop, double alongFt, PhaseList phases) = binding;
        phases.NoExitReachTestActive = true;
        ctx.Targets.TargetSpeed = stop.TargetSpeedKts;
        ctx.Targets.DesiredDecelRate = stop.DecelRateKtsPerSec;
        LogNoExitStop(ctx, stop, alongFt);

        // The call follows the binding stop: at the LAHSO point the clearance is the approval to stop there, and the hold that
        // follows makes the "holding short" call (Tower.RunwayHoldingPhase); only the plan's own stop asks for a back-taxi.
        if (stop.FinalStop && !stop.AtLahsoPoint && !phases.ReportedNoExitAhead)
        {
            ReportNoExitAhead(ctx, _runwayId, _runwayHeading, PhaseExitAheadOccupied(ctx), stopped: false);
        }
    }

    /// <summary>
    /// The no-exit stop to fly this tick: <paramref name="plan"/> itself, unless it is bound by the LAHSO point with even max effort
    /// unable to stop the nose by it — the predicted overrun (AIM 4-3-11.b.6), handled by the landing's one shared call; the clearance
    /// is void and the stop is planned again without it, off the crossing runway. Null when that replanning has no runway or layout.
    /// </summary>
    private (NoExitStopPlan.StopStep Stop, double AlongFt, PhaseList Phases)? ReplanAfterLahsoOverrun(
        PhaseContext ctx,
        (NoExitStopPlan.StopStep Stop, double AlongFt, PhaseList Phases) plan
    )
    {
        if (!plan.Stop.AtLahsoPoint || !plan.Stop.Excursion || (plan.Phases.LahsoHoldShort is not { } lahso))
        {
            return plan;
        }

        Tower.LandingPhase.CallLahsoOverrun(ctx, lahso, "Exit");
        _voidedLahsoCrossingRunwayId = lahso.CrossingRunwayId;
        _noExitLastExitResolved = false;
        return ComputeNoExitStop(ctx);
    }

    /// <summary>
    /// One tick of the no-exit stop (<see cref="NoExitStopPlan.Compute"/>) from where the aircraft is: the step, the centroid's
    /// distance along from the landing threshold (ft) and the phase list; null without an assigned runway or a layout. Under a LAHSO
    /// clearance the hold-short point is a datum too: the last exit is the last one that turns off before it, the stop point is the
    /// nearer of the plan's and the LAHSO stop point, and the nose limit is the nearer of the runway end's and the point's.
    /// </summary>
    private (NoExitStopPlan.StopStep Stop, double AlongFt, PhaseList Phases)? ComputeNoExitStop(PhaseContext ctx)
    {
        if ((ctx.Aircraft.Phases is not { AssignedRunway: { } runway } phases) || (ctx.GroundLayout is not { } layout))
        {
            return null;
        }

        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        double alongFt = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, threshold, runway.TrueHeading) * GeoMath.FeetPerNm;
        double? lahsoLimitNm = LahsoStopLimitNmFor(ctx.Aircraft);
        if (!_noExitLastExitResolved)
        {
            _noExitLastTurnEntryAlongFt = NoExitStopPlan.LastExitTurnEntryAlongFt(
                new NoExitStopPlan.LastExitQuery(layout, runway, threshold, ctx.Aircraft.Position, ctx.Category),
                lahsoLimitNm is null ? null : candidate => FitsLahsoLimit(ctx.Aircraft, layout, candidate, lahsoLimitNm)
            );
            _noExitLastExitResolved = true;
        }

        double landingDistanceFt = Tower.ForcedLandingProfile.LandingDistanceFt(runway, layout);
        double noseOffsetFt = AircraftLength.ResolveFt(ctx.Aircraft.AircraftType) / 2.0;
        double noseLimitAlongFt = landingDistanceFt - noseOffsetFt;
        if (phases.LahsoHoldShort is { } lahso)
        {
            noseLimitAlongFt = Math.Min(noseLimitAlongFt, (lahso.DistFromThresholdNm * GeoMath.FeetPerNm) - noseOffsetFt);
        }

        NoExitStopPlan.StopStep stop = NoExitStopPlan.Compute(
            ctx.Category,
            ctx.Aircraft.GroundSpeed,
            alongFt,
            new NoExitStopPlan.StopDatums(
                landingDistanceFt,
                noseLimitAlongFt,
                _noExitLastTurnEntryAlongFt,
                lahsoLimitNm * GeoMath.FeetPerNm,
                VoidedLahsoKeepOutAlongFt(runway, threshold, noseOffsetFt)
            )
        );
        return (stop, alongFt, phases);
    }

    /// <summary>
    /// The stretch along the runway (ft from the landing threshold) the centroid must not rest in after a voided LAHSO clearance:
    /// the voided crossing runway's pavement (<see cref="Tower.LandingPhase.CrossingKeepOutAlongFt"/>); null without one.
    /// </summary>
    private (double StartFt, double EndFt)? VoidedLahsoKeepOutAlongFt(RunwayInfo runway, LatLon threshold, double noseOffsetFt) =>
        _voidedLahsoCrossingRunwayId is { } crossing ? Tower.LandingPhase.CrossingKeepOutAlongFt(runway, threshold, crossing, noseOffsetFt) : null;

    /// <summary>
    /// True when the aircraft, stopped with no exit, rests short of a standing LAHSO hold-short point and the no-exit stop is bound by
    /// that point: the hold that follows (<see cref="PhaseRunner"/>) is then the LAHSO hold. Judged by the landing's own rule
    /// (<see cref="Tower.LandingPhase.IsNoseShortOfLahsoPoint"/>): a nose past the point never enters it.
    /// </summary>
    private bool IsStoppedShortOfLahsoPoint(PhaseContext ctx)
    {
        if ((ctx.Aircraft.Phases?.LahsoHoldShort is not { } lahso) || (ComputeNoExitStop(ctx) is not { Stop.AtLahsoPoint: true } plan))
        {
            return false;
        }

        double noseAlongFt = plan.AlongFt + (AircraftLength.ResolveFt(ctx.Aircraft.AircraftType) / 2.0);
        return Tower.LandingPhase.IsNoseShortOfLahsoPoint(lahso.DistFromThresholdNm - (noseAlongFt / GeoMath.FeetPerNm));
    }

    /// <summary>Logs once that the no-exit stop engaged, and once that even max-effort braking cannot keep it on the pavement.</summary>
    private void LogNoExitStop(PhaseContext ctx, NoExitStopPlan.StopStep stop, double alongFt)
    {
        if (!_noExitStopLogged)
        {
            _noExitStopLogged = true;
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.ExitNoExitAvailablePlanningA(
                    ctx.Aircraft.Callsign,
                    stop.StopAlongFt,
                    stop.AtLahsoPoint ? "short of the LAHSO hold-short point"
                        : stop.AtLastExit ? "short of the last exit"
                        : "runway end less margin",
                    stop.StopAlongFt - alongFt,
                    ctx.Aircraft.GroundSpeed
                );
            }
        }

        if (stop.Excursion && !_excursionLogged)
        {
            _excursionLogged = true;
            Log.ExitRunwayExcursionMaxEffortBraking(ctx.Aircraft.Callsign, alongFt, ctx.Aircraft.GroundSpeed);
        }
    }

    /// <summary>
    /// The pilot's one call that it cannot exit (AIM 4-3-21.a: approval before stopping on the runway), made as the final stop on
    /// the runway begins or once stopped there, asking for a back-taxi to the nearest free exit behind it when there is one, plus an
    /// instructor terminal line saying the aircraft is waiting — "exits ahead occupied" when <paramref name="exitsAheadOccupied"/>,
    /// else "with no exit ahead". Latched on <see cref="PhaseList.ReportedNoExitAhead"/>, shared with the landing, so the call is
    /// made once across both phases. <paramref name="runwayId"/> and <paramref name="runwayHeading"/> are the runway rolled on and
    /// the direction of the roll. The caller picks the line's verb: "stopped on RWY" when <paramref name="stopped"/> (the aircraft
    /// is already stopped), "stopping on RWY" when the call goes out as the final stop begins.
    /// </summary>
    public static void ReportNoExitAhead(PhaseContext ctx, string? runwayId, TrueHeading runwayHeading, bool exitsAheadOccupied, bool stopped)
    {
        if (ctx.Aircraft.Phases is not { } phaseList)
        {
            return;
        }

        phaseList.ReportedNoExitAhead = true;

        // A taxi route stored behind the exit (a TAXI on the rollout) never starts from an exit that cannot be made: dropped, so a
        // CROSS no longer amends it and the TAXI or EXIT the aircraft now waits for is the plan.
        if (phaseList.TaxiRoute is not null)
        {
            Log.ExitNoExitAheadTheStored(ctx.Aircraft.Callsign);
            phaseList.ClearStoredTaxiRoute();
        }

        string? exitBehind = FindExitBehind(ctx, runwayId, runwayHeading)?.Taxiway;
        string runway = RunwayIdentifier.ToDisplayDesignator(runwayId ?? "?");
        string verb = stopped ? "stopped" : "stopping";
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.ExitOnRunwayWithRequestingBack(
                ctx.Aircraft.Callsign,
                verb,
                runway,
                exitsAheadOccupied ? "every exit ahead occupied" : "no exit ahead",
                exitBehind ?? "(no exit behind)"
            );
        }

        Pilot.PilotResponder.RouteByTunedPosition(
            ctx.Aircraft,
            Pilot.PilotReportRouting.From(ctx),
            Pilot.PilotResponder.BuildUnableToExitRequestBackTaxi(ctx.Aircraft, exitBehind)
        );
        ctx.Aircraft.PendingWarnings.Add(
            exitsAheadOccupied
                ? $"{ctx.Aircraft.Callsign} {verb} on RWY {runway}, exits ahead occupied, awaiting TAXI or EXIT"
                : $"{ctx.Aircraft.Callsign} {verb} on RWY {runway} with no exit ahead, awaiting TAXI or EXIT"
        );
    }

    /// <summary>
    /// The runway-exit backstop for a forced rollout: the aircraft is stopped with no exit ahead, so it backtracks on the
    /// runway to the nearest exit behind it (<see cref="FindExitBehind"/>). The rollout datum flips to the reciprocal
    /// heading once the route to the exit is built (<see cref="StartExitNavigation"/>), so the exit route, the
    /// turn-started latch and a snapshot restore all read the backtrack as the direction of travel. Returns true when an
    /// exit was committed.
    /// </summary>
    private bool TryCommitExitBehind(PhaseContext ctx)
    {
        if (FindExitBehind(ctx, _runwayId, _runwayHeading) is { } behind)
        {
            Log.ExitStoppedOnRunwayWithNo(ctx.Aircraft.Callsign, _runwayId, behind.Taxiway);
            CommitFoundExit(ctx, behind.HoldShort, behind.Taxiway, behind.Path, behind.ExitAngle, _lastResolvedPreference);
            _backtrackPending = true;
            _backtracking = true;
            return true;
        }

        if (_timeSinceLastLog >= LogIntervalSeconds)
        {
            Log.ExitStoppedOnRunwayWithNo2(ctx.Aircraft.Callsign, _runwayId);
        }

        return false;
    }

    /// <summary>
    /// The nearest free exit behind the aircraft — the end-of-runway turnoff included — using the same centerline walk as
    /// <see cref="TryFindExitAhead"/>, run on the reciprocal heading. The walk is tried under the reciprocal end's
    /// designator first (the direction the aircraft would roll, so that end's no-turnoff list applies), then this end's
    /// (<paramref name="runwayId"/>, rolled on along <paramref name="runwayHeading"/>).
    /// </summary>
    private static AirportGroundLayout.CenterlineExitResult? FindExitBehind(PhaseContext ctx, string? runwayId, TrueHeading runwayHeading)
    {
        if ((ctx.GroundLayout is null) || (runwayId is null))
        {
            return null;
        }

        TrueHeading backtrackHeading = runwayHeading.ToReciprocal();
        List<string> designators = [];
        if (ctx.Aircraft.Phases?.AssignedRunway is { } runway)
        {
            designators.Add(string.Equals(runway.Id.End1, runway.Designator, StringComparison.OrdinalIgnoreCase) ? runway.Id.End2 : runway.Id.End1);
        }
        designators.Add(runwayId);

        // An exit the aircraft fits comes first; when none does, the best one anyway (it stops short of the other runway, not clear).
        foreach (bool skipTooShort in (bool[])[true, false])
        {
            foreach (string designator in designators)
            {
                AirportGroundLayout.CenterlineExitResult? found = ctx.GroundLayout.FindOnSidePreferredExit(
                    ctx.Aircraft.Position.Lat,
                    ctx.Aircraft.Position.Lon,
                    backtrackHeading,
                    designator,
                    preference: null,
                    sidePref: null,
                    excludeBranchPoints: null,
                    excludeHoldShortNodes: ctx.OccupiedHoldShortNodes,
                    filter: candidate =>
                        (skipTooShort && RunwayTailClearance.IsTooShortForAutomaticExit(candidate, ctx.Aircraft))
                            ? AirportGroundLayout.CandidateVerdict.Skip
                            : AirportGroundLayout.CandidateVerdict.Accept,
                    maxIterations: AirportGroundLayout.DefaultMaxIterations
                );
                if (found is { } exit)
                {
                    return exit;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The controller named an exit taxiway and a side (<c>ER P</c>), the named taxiway was found only on the other side,
    /// and the aircraft committed to another exit instead: the pilot says it cannot make the named one.
    /// </summary>
    private void ReportNamedExitOnlyOffSide(PhaseContext ctx, HashSet<string> refusedOffSide)
    {
        if (
            (ctx.Aircraft.Phases?.RequestedExit is not { Taxiway: { } named, Side: not null })
            || !refusedOffSide.Contains(named)
            || string.Equals(_exitTaxiway, named, StringComparison.OrdinalIgnoreCase)
        )
        {
            return;
        }

        Log.ExitIsOnlyOffTheInstructed(ctx.Aircraft.Callsign, named, _exitTaxiway);
        Pilot.PilotResponder.RouteByTunedPosition(
            ctx.Aircraft,
            Pilot.PilotReportRouting.From(ctx),
            Pilot.PilotResponder.BuildUnableToExit(ctx.Aircraft, named)
        );
    }

    /// <summary>
    /// Walk centerlines forward looking for an exit that satisfies the side
    /// preference. Defers off-side candidates while searching for an on-side
    /// option, falling back to the deferred off-side if none is found — unless
    /// the controller instructed the side, when an off-side candidate is never
    /// taken and its taxiway is added to <paramref name="refusedOffSide"/>.
    /// The side preferred is <paramref name="pass"/>'s preference's, else the inferred one. With <see cref="SearchPass.SkipTooShort"/>
    /// an exit too short for the aircraft is passed by unless the controller named its taxiway.
    /// With <see cref="ExitAheadSearch.JudgeReach"/> the walk's pick is then judged by <see cref="CanReachExit"/>: one the aircraft
    /// cannot slow for is excluded and the walk runs again, until it picks one it can reach or none. Returns the exit found, or null.
    /// </summary>
    private static AirportGroundLayout.CenterlineExitResult? RunSearchWithLookahead(
        PhaseContext ctx,
        ExitAheadSearch search,
        SearchPass pass,
        HashSet<int>? occupied,
        HashSet<string> refusedOffSide
    )
    {
        if (!search.JudgeReach)
        {
            return WalkForExit(ctx, search, pass, occupied, refusedOffSide);
        }

        HashSet<int>? unreachable = null;
        for (int attempt = 0; attempt < MaxUnreachablePicks; attempt++)
        {
            if (WalkForExit(ctx, search, pass, unreachable ?? occupied, refusedOffSide) is not { } pick)
            {
                return null;
            }

            if (CanReachExit(ctx, pick, search.RunwayHeading))
            {
                return pick;
            }

            unreachable ??= [.. occupied ?? []];
            if (!unreachable.Add(pick.HoldShort.Id))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>One centerline walk of <see cref="RunSearchWithLookahead"/>, with <paramref name="excluded"/> hold-shorts left out.</summary>
    private static AirportGroundLayout.CenterlineExitResult? WalkForExit(
        PhaseContext ctx,
        ExitAheadSearch search,
        SearchPass pass,
        HashSet<int>? excluded,
        HashSet<string> refusedOffSide
    )
    {
        if (ctx.GroundLayout is not { } layout)
        {
            return null;
        }

        ExitPreference? preference = pass.Preference;
        bool skipTooShort = pass.SkipTooShort;
        bool isExplicit = (preference?.Taxiway is not null) || (preference?.Side is not null);
        ExitSide? instructedSide = ctx.Aircraft.Phases?.RequestedExit?.Side;
        return layout.FindOnSidePreferredExit(
            ctx.Aircraft.Position.Lat,
            ctx.Aircraft.Position.Lon,
            search.RunwayHeading,
            search.RunwayId,
            preference,
            preference?.Side ?? search.InferredSide,
            excludeBranchPoints: null,
            excludeHoldShortNodes: excluded,
            filter: candidate =>
            {
                if (
                    IsGivenUp(ctx.Aircraft, candidate.Taxiway)
                    || (
                        skipTooShort
                        && !string.Equals(preference?.Taxiway, candidate.Taxiway, StringComparison.OrdinalIgnoreCase)
                        && RunwayTailClearance.IsTooShortForAutomaticExit(candidate, ctx.Aircraft)
                    )
                )
                {
                    return AirportGroundLayout.CandidateVerdict.Skip;
                }

                // Under a LAHSO clearance an exit turning off past the hold-short point can never be taken (AIM 4-3-11.b.6),
                // whatever the preference or the stage of the relaxation.
                if (!FitsLahsoLimit(ctx.Aircraft, layout, candidate, search.LahsoStopLimitNm))
                {
                    return AirportGroundLayout.CandidateVerdict.Skip;
                }

                // Skip backward exits when no explicit preference
                if ((candidate.ExitAngle > 100) && !isExplicit)
                {
                    return AirportGroundLayout.CandidateVerdict.Skip;
                }

                // The controller chose the side: the off side is never a fallback.
                if ((instructedSide is { } side) && (candidate.Side != side))
                {
                    refusedOffSide.Add(candidate.Taxiway);
                    return AirportGroundLayout.CandidateVerdict.Skip;
                }

                return AirportGroundLayout.CandidateVerdict.Accept;
            },
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );
    }

    /// <summary>
    /// True when <paramref name="taxiway"/> is one the crew has given up on this landing
    /// (<see cref="PhaseList.GivenUpExitTaxiways"/>, written by <see cref="Tower.LandingPhase"/> with its "unable" call) and the
    /// aircraft is still rolling. Every search of this phase skips such a taxiway while rolling, so the runway exit never turns off
    /// at an exit the crew told the controller it could not make. Only a fresh <c>EXIT</c> naming the taxiway revives it
    /// (<see cref="Commands.GroundCommandHandler.TryExitCommand"/> takes it out of the set once accepted); <see cref="RunRetargetSearch"/>
    /// probes that instruction before the revival is written, so it alone treats the taxiway the instruction names as eligible.
    /// The "unable" was about rollout speed: once stopped on the runway — where it may not reverse without ATC approval
    /// (AIM 4-3-21.a) — the crew may taxi forward to a given-up taxiway ahead like any other exit, so a search run from a stop
    /// treats it as eligible; so does the forced rollout's search behind it (<see cref="FindExitBehind"/>, which only ever runs
    /// stopped and so applies no given-up filter). The stop does not clear the set; a search run once the aircraft is rolling
    /// again skips it again.
    /// </summary>
    private static bool IsGivenUp(AircraftState aircraft, string taxiway) =>
        IsRolling(aircraft) && (aircraft.Phases?.GivenUpExitTaxiways.Contains(taxiway) is true);

    /// <summary>
    /// True while the aircraft is moving on the runway, by the speed at or below which the stopped-without-exit backstop counts it
    /// as stopped (<see cref="BackstopStoppedSpeedKts"/>).
    /// </summary>
    private static bool IsRolling(AircraftState aircraft) => aircraft.GroundSpeed > BackstopStoppedSpeedKts;

    /// <summary>
    /// True when the aircraft can take <paramref name="candidate"/> from where it is: already within its turn-off speed (plus
    /// <see cref="RolloutBraking.TurnOffSpeedToleranceKts"/>), or able to slow to it by the exit's turn-entry point
    /// (<see cref="RolloutBraking.TurnEntryLeadNm"/> short of the branch) at <see cref="RolloutBraking.NamedExitBrakingLimit"/> — the
    /// firm rate, max effort under <c>EXP</c>. An exit that frees too close to make is passed by, never braked for at a rate the
    /// crew would not use, the reach test the rollout judges an exit by. An exit whose branch is behind the aircraft is never
    /// reachable, however slow it is rolling. Distances run along <paramref name="runwayHeading"/>.
    /// </summary>
    private static bool CanReachExit(PhaseContext ctx, AirportGroundLayout.CenterlineExitResult candidate, TrueHeading runwayHeading)
    {
        double turnOff = candidate.TurnOffSpeed(ctx.Category);
        double distToBranchNm = GeoMath.AlongTrackDistanceNm(candidate.Path[0].Position, ctx.Aircraft.Position, runwayHeading);
        if (distToBranchNm <= 0)
        {
            return false;
        }

        if (ctx.Aircraft.IndicatedAirspeed <= turnOff + RolloutBraking.TurnOffSpeedToleranceKts)
        {
            return true;
        }

        double distToTurnEntryNm = distToBranchNm - RolloutBraking.TurnEntryLeadNm(ctx.Category, turnOff, candidate.ExitAngle);
        double limit = RolloutBraking.NamedExitBrakingLimit(ctx.Category, ctx.Aircraft.Ground.IsExpeditingExit);
        return (distToTurnEntryNm > 0)
            && (RolloutBraking.RequiredDecelKtsPerSec(ctx.Aircraft.GroundSpeed, turnOff, distToTurnEntryNm, ctx.Category) <= limit);
    }

    private void CommitFoundExit(
        PhaseContext ctx,
        GroundNode holdShort,
        string taxiway,
        List<GroundNode> path,
        double exitAngle,
        ExitPreference? preference
    )
    {
        if ((preference != _lastResolvedPreference) && (_lastResolvedPreference?.Taxiway is not null))
        {
            Log.ExitPreferredExitNotAheadRelaxed(ctx.Aircraft.Callsign, _lastResolvedPreference.Taxiway, taxiway);
        }

        _holdShortNode = holdShort;
        _exitTaxiway = taxiway;
        _exitPath = path;
        _turnOffDecelRate = null;
        ctx.JoinExitSegmentOccupants?.Invoke();

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitFoundExitAnglePath(ctx.Aircraft.Callsign, _exitTaxiway, exitAngle, string.Join("→", _exitPath.Select(n => n.Id)));
        }
    }

    /// <summary>
    /// Whether a late <c>EL</c>/<c>ER</c>/<c>EXIT</c> can still be honored, and if not, what the pilot says.
    /// Committing a route to the navigator is not the same thing as turning: the route's first segment is a
    /// virtual straight down the runway centerline, so the aircraft can be committed and still have the whole
    /// runway to run. This is the shared verdict — <see cref="Commands.GroundCommandHandler"/> asks it at
    /// command time so the controller gets immediate feedback, and <see cref="TryRetargetCommittedExit"/>
    /// re-asks it at tick time from the aircraft's updated position. <paramref name="expedite"/> is whether the
    /// instruction will run without delay (<c>EXP</c> on it, or standing for the same taxiway), so the exit is judged
    /// at the limit it will brake at: the handler passes what it is about to write, the tick reads what it wrote.
    /// </summary>
    public ExitInstructionVerdict EvaluateRetarget(AircraftState aircraft, ExitPreference newPreference, bool expedite)
    {
        // Under a LAHSO clearance a taxiway that leaves the runway only past the hold-short point is refused whatever the state,
        // rather than accepted and then silently passed over by the limited search (AIM 4-3-11.b.6).
        if (RefuseBeyondLahsoPoint(aircraft.Ground.Layout, aircraft, newPreference) is { } beyond)
        {
            return beyond;
        }

        if (_state != ExitState.FollowingExitPath)
        {
            // Still tracking the centerline with no route handed over — OnTick's own preference re-check
            // picks the change up, no gate needed.
            return new ExitInstructionVerdict(true, null);
        }

        if (CommittedExitVerdict(aircraft) is { } verdict)
        {
            return verdict;
        }

        if (aircraft.Ground.Layout is not { } layout)
        {
            // No layout to reason about. Never refuse because of missing data.
            return new ExitInstructionVerdict(true, null);
        }

        // No occupancy set outside the tick loop; this probe only answers "is that exit still reachable",
        // and the tick-time search re-runs it with live occupancy before anything is torn down.
        return RunRetargetSearch(layout, aircraft, newPreference, occupied: null, expedite) is not null
            ? new ExitInstructionVerdict(true, null)
            : RefuseRetarget(layout, aircraft, newPreference);
    }

    /// <summary>
    /// The verdict for a re-target while a resolved exit is being followed, or null when the retarget may proceed: nothing resolved
    /// behind the path (a restore whose stored nodes no longer exist) has no turn to protect, and an aircraft already turning off
    /// refuses in the name of the taxiway it will take.
    /// </summary>
    private ExitInstructionVerdict? CommittedExitVerdict(AircraftState aircraft)
    {
        if ((_exitTaxiway is null) || (_exitPath is not { Count: > 0 }))
        {
            // FollowingExitPath with nothing resolved behind it — a restore whose stored nodes no longer
            // exist. There is no turn to protect, and refusing here would assert one that isn't happening.
            return new ExitInstructionVerdict(true, null);
        }

        if (_turnStarted || IsInsideTurnLead(aircraft))
        {
            // Names the exit the aircraft will actually take: the controller's next crossing decision
            // depends on knowing where this arrival turns off (7110.65 §3-7-2.g.2(c)).
            return new ExitInstructionVerdict(false, $"Unable, already turning off at {_exitTaxiway}");
        }

        return null;
    }

    /// <summary>
    /// The refusal for a re-target whose search found nothing: the crew's plain "unable {twy}" when a connection of the named
    /// taxiway is ahead but the crew cannot use it (past the braking limit, or inside the turn lead), "no {twy} ahead" when no
    /// connection of it lies ahead at all — and rather than "{twy} is behind us": the search returns nothing both when the taxiway
    /// was passed and when it isn't on this runway, and only the first would justify "behind". An exit onto another runway is
    /// told apart by the layout (<see cref="Pilot.PilotResponder.BuildUnableRunwayExitNotAhead"/>): behind when the runway meets this
    /// one at all, else does not cross. A side-only instruction has no exit on that side ahead.
    /// </summary>
    private ExitInstructionVerdict RefuseRetarget(AirportGroundLayout layout, AircraftState aircraft, ExitPreference newPreference)
    {
        if (newPreference.Taxiway is { } taxiway)
        {
            if (IsAnyConnectionAhead(layout, aircraft, newPreference, lahsoStopLimitNm: null))
            {
                PilotSpeechText unable = Pilot.PilotResponder.BuildUnableToExit(aircraft, taxiway);
                return new ExitInstructionVerdict(false, unable.Terminal) { PilotUnable = unable };
            }

            if (Pilot.PilotResponder.BuildUnableRunwayExitNotAhead(aircraft, taxiway) is { } runwayNotAhead)
            {
                return new ExitInstructionVerdict(false, runwayNotAhead.Terminal) { PilotUnable = runwayNotAhead };
            }

            PilotSpeechText noExit = Pilot.PilotResponder.BuildUnableNoExitAhead(aircraft, taxiway);
            return new ExitInstructionVerdict(false, $"Unable, no {taxiway} ahead") { PilotUnable = noExit };
        }

        string what = (newPreference.Side == ExitSide.Left) ? "no left exit ahead" : "no right exit ahead";
        return new ExitInstructionVerdict(false, $"Unable, {what}");
    }

    /// <summary>
    /// The refusal of an instruction naming a taxiway that, under a LAHSO clearance, leaves the runway only past the hold-short point:
    /// "unable, beyond the hold short point", the crew saying why rather than an "unable {twy}" that would read as a braking limit.
    /// <see cref="IsAnyConnectionAhead"/> without the limit finds the taxiway there, with it finds none. Null when the instruction
    /// names no taxiway, names the LAHSO crossing runway itself (the one exit the limit does not bind), there is no limit or layout,
    /// or a connection fits.
    /// </summary>
    private ExitInstructionVerdict? RefuseBeyondLahsoPoint(AirportGroundLayout? layout, AircraftState aircraft, ExitPreference preference)
    {
        if (
            (preference.Taxiway is null)
            || (layout is null)
            || (LahsoStopLimitNmFor(aircraft) is not { } lahsoLimit)
            || Tower.LandingPhase.IsLahsoCrossingRunwayExit(aircraft, preference.Taxiway)
        )
        {
            return null;
        }

        bool beyond =
            IsAnyConnectionAhead(layout, aircraft, preference, lahsoStopLimitNm: null)
            && !IsAnyConnectionAhead(layout, aircraft, preference, lahsoLimit);
        return beyond ? new ExitInstructionVerdict(false, "Unable, beyond the hold short point") : null;
    }

    /// <summary>
    /// True when the aircraft is close enough to the branch point that the turn-off is effectively begun:
    /// less than <see cref="RetargetLeadSeconds"/> of travel away, floored at <see cref="MinRetargetLeadFt"/>,
    /// plus the corner-rounding radius (the navigator starts its arc a tangent length <em>before</em> the
    /// branch vertex).
    /// </summary>
    private bool IsInsideTurnLead(AircraftState aircraft)
    {
        if (_exitPath is not { Count: > 0 })
        {
            return true;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        return (GeoMath.AlongTrackDistanceNm(_exitPath[0].Position, aircraft.Position, _runwayHeading) * GeoMath.FeetPerNm)
            <= TurnLeadDistanceFt(aircraft, category);
    }

    private static double TurnLeadDistanceFt(AircraftState aircraft, AircraftCategory category)
    {
        double groundSpeedFtPerSec = aircraft.GroundSpeed * GeoMath.FeetPerNm / 3600.0;
        return Math.Max(RetargetLeadSeconds * groundSpeedFtPerSec, MinRetargetLeadFt)
            + CategoryPerformance.MainGearTurnRadiusFt(category, aircraft.AircraftType);
    }

    /// <summary>
    /// Resolve the exit a re-target would land on: the preference is honored exactly, with no relaxation —
    /// tearing down a perfectly good committed exit for a taxiway that isn't ahead is worse than refusing —
    /// and only candidates the aircraft could still turn off at are eligible. Returns null when the new
    /// preference cannot be satisfied ahead.
    /// </summary>
    private AirportGroundLayout.CenterlineExitResult? RunRetargetSearch(
        AirportGroundLayout layout,
        AircraftState aircraft,
        ExitPreference preference,
        HashSet<int>? occupied,
        bool expedite
    )
    {
        if (_runwayId is null)
        {
            return null;
        }

        ExitPreference searchPref = RetargetSearchPreference(aircraft, preference);
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double leadFt = TurnLeadDistanceFt(aircraft, category);

        double brakingLimit = RetargetBrakingLimit(category, expedite);
        double? lahsoLimit = LahsoStopLimitNmFor(aircraft);

        return layout.FindOnSidePreferredExit(
            aircraft.Position.Lat,
            aircraft.Position.Lon,
            _runwayHeading,
            _runwayId,
            searchPref,
            searchPref.Side ?? _inferredSide,
            excludeBranchPoints: null,
            excludeHoldShortNodes: occupied,
            filter: candidate =>
            {
                bool namedByThisInstruction = string.Equals(preference.Taxiway, candidate.Taxiway, StringComparison.OrdinalIgnoreCase);
                if ((!namedByThisInstruction && IsGivenUp(aircraft, candidate.Taxiway)) || !FitsLahsoLimit(aircraft, layout, candidate, lahsoLimit))
                {
                    return AirportGroundLayout.CandidateVerdict.Skip;
                }

                double distToBranchNm = GeoMath.AlongTrackDistanceNm(candidate.Path[0].Position, aircraft.Position, _runwayHeading);

                // Far enough ahead that the pilot has time to take the instruction...
                if ((distToBranchNm * GeoMath.FeetPerNm) <= leadFt)
                {
                    return AirportGroundLayout.CandidateVerdict.Skip;
                }

                // ...and close enough to the aircraft's energy state to actually make. Without this the lead
                // above would be silently doubling as the braking floor, and re-targeting a jet still at
                // coast speed could send it to an exit it can only arrive at hot.
                // The braking is measured to the exit's turn-entry point, where a standard exit's turn begins.
                double turnOffSpeed = candidate.TurnOffSpeed(category);
                double distToTurnEntryNm = distToBranchNm - RolloutBraking.TurnEntryLeadNm(category, turnOffSpeed, candidate.ExitAngle);
                bool alreadySlowEnough = aircraft.GroundSpeed <= turnOffSpeed + RolloutBraking.TurnOffSpeedToleranceKts;
                if (
                    !alreadySlowEnough
                    && (RolloutBraking.RequiredDecelKtsPerSec(aircraft.GroundSpeed, turnOffSpeed, distToTurnEntryNm, category) > brakingLimit)
                )
                {
                    return AirportGroundLayout.CandidateVerdict.Skip;
                }

                return AirportGroundLayout.CandidateVerdict.Accept;
            },
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );
    }

    /// <summary>
    /// Most a re-target brakes to make its new exit: a re-target is always an explicit instruction, so it is the limit every
    /// named exit is judged by (<see cref="RolloutBraking.NamedExitBrakingLimit"/>), at the max-effort rate when the
    /// instruction runs without delay (<paramref name="expedite"/>) and the firm rate otherwise.
    /// </summary>
    private static double RetargetBrakingLimit(AircraftCategory category, bool expedite) => RolloutBraking.NamedExitBrakingLimit(category, expedite);

    /// <summary>
    /// The preference a re-target searches with: the instruction as given, with the inferred side as a soft tiebreaker when it
    /// names no side, so a taxiway found on both sides resolves to the one a default rollout would take. An exit onto another runway
    /// keeps no side: a side given to it is a hard one (<see cref="AirportGroundLayout.FindRunwayExitFrom"/>), and a runway meeting this
    /// one on the other side only would otherwise read as no exit.
    /// </summary>
    private ExitPreference RetargetSearchPreference(AircraftState aircraft, ExitPreference preference) =>
        (preference.Side is null) && (_inferredSide is not null) && !Pilot.PilotResponder.IsRunwayExit(aircraft, preference.Taxiway)
            ? new ExitPreference
            {
                Taxiway = preference.Taxiway,
                Side = _inferredSide.Value,
                HoldShortRunway = preference.HoldShortRunway,
            }
            : preference;

    /// <summary>
    /// True when any connection of the taxiway <paramref name="preference"/> names lies ahead of the aircraft on this runway,
    /// whatever its energy state and however close: the line between the crew's "unable {twy}" (it is there, they cannot use
    /// it) and "unable, no {twy} ahead". The taxiway name is a hard constraint of the search, so only its connections count.
    /// With <paramref name="lahsoStopLimitNm"/> only a connection turning off within that LAHSO limit counts; null ignores the limit
    /// (as the landing's refusal probe does), so a connection past the point reads as there.
    /// </summary>
    private bool IsAnyConnectionAhead(AirportGroundLayout layout, AircraftState aircraft, ExitPreference preference, double? lahsoStopLimitNm)
    {
        if (_runwayId is null)
        {
            return false;
        }

        ExitPreference searchPref = RetargetSearchPreference(aircraft, preference);
        return layout.FindOnSidePreferredExit(
            aircraft.Position.Lat,
            aircraft.Position.Lon,
            _runwayHeading,
            _runwayId,
            searchPref,
            searchPref.Side ?? _inferredSide,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: lahsoStopLimitNm is null
                ? null
                : candidate =>
                    FitsLahsoLimit(aircraft, layout, candidate, lahsoStopLimitNm)
                        ? AirportGroundLayout.CandidateVerdict.Accept
                        : AirportGroundLayout.CandidateVerdict.Skip,
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        )
            is not null;
    }

    /// <summary>
    /// The occupancy set for a re-target search, minus this aircraft's own claim.
    /// <c>SimulationEngine.BuildOccupiedHoldShortNodes</c> adds every <see cref="TargetHoldShortNodeId"/>,
    /// including ours, so without subtracting it a re-search could never re-select the exit we already hold —
    /// an <c>EL</c> on an aircraft already exiting left would needlessly skip to the next taxiway.
    /// </summary>
    private HashSet<int>? RetargetOccupancyExcludingSelf(PhaseContext ctx)
    {
        if (ctx.OccupiedHoldShortNodes is not { Count: > 0 } occupied)
        {
            return null;
        }

        var filtered = new HashSet<int>(occupied);
        if (_holdShortNode is not null)
        {
            filtered.Remove(_holdShortNode.Id);
        }

        return filtered;
    }

    /// <summary>
    /// Honor an exit change that arrived after the route was handed to the navigator but before the turn-off
    /// began. Returns true when the phase has been re-pointed at a different exit and the caller should
    /// re-commit; false to carry on to the exit already being followed.
    /// </summary>
    private bool TryRetargetCommittedExit(PhaseContext ctx)
    {
        // A preference that carries only an HS hold-short runway is no exit instruction: the committed exit stands.
        var newPreference = ExitPreference.AsExitInstruction(ctx.Aircraft.Phases?.RequestedExit);
        if (ReferenceEquals(newPreference, _committedPreference) || (newPreference is null))
        {
            return false;
        }

        // Considered — whatever the outcome, don't re-evaluate this same instruction every tick. The handler wrote the
        // expedite the accepted instruction runs under before this tick, so the flag is the limit it was judged at.
        _committedPreference = newPreference;
        bool expedite = ctx.Aircraft.Ground.IsExpeditingExit;

        ExitInstructionVerdict verdict = EvaluateRetarget(ctx.Aircraft, newPreference, expedite);
        if (!verdict.Allowed)
        {
            // The command handler already refused this, so reaching here means the aircraft crossed into the
            // turn between dispatch and this tick. Keep the committed exit and the resolution behind it.
            Log.ExitLateExitChangeNotHonored(ctx.Aircraft.Callsign, verdict.UnableReason);
            return false;
        }

        // The instruction stands even when it resolves to the exit already being taken, so a later fallback
        // search uses the controller's current intent rather than the superseded one.
        _lastResolvedPreference = newPreference;

        if (ctx.GroundLayout is not { } layout)
        {
            return false;
        }

        AirportGroundLayout.CenterlineExitResult? found = RunRetargetSearch(
            layout,
            ctx.Aircraft,
            newPreference,
            RetargetOccupancyExcludingSelf(ctx),
            expedite
        );
        if ((found is null) || (found.Value.HoldShort.Id == _holdShortNode?.Id))
        {
            return false;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitReTargetingFromToBefore(ctx.Aircraft.Callsign, _exitTaxiway, found.Value.Taxiway);
        }

        // Drop the navigator and its route, then load the new exit. The aircraft is still on the runway
        // centerline at runway heading, so the commit block re-runs StartExitNavigation from here exactly
        // as it would for a first commit.
        _navigator = null;
        _exitRoute = null;
        _turnStarted = false;
        _state = ExitState.RollingOnCenterline;
        _holdShortNode = found.Value.HoldShort;
        _exitTaxiway = found.Value.Taxiway;
        _exitPath = found.Value.Path;
        _turnOffDecelRate = RolloutBraking.CaptureTurnOffRate(RetargetBrakingLimit(ctx.Category, expedite), ctx.Category);
        ctx.JoinExitSegmentOccupants?.Invoke();
        return true;
    }

    /// <summary>
    /// Segment the exit route rebuilt after a snapshot restore should resume on: the segment the live route was
    /// on, floored at 1 whenever the aircraft has already rolled past the branch node.
    ///
    /// <para>
    /// The floor covers a snapshot that landed on the tick before <c>GroundNavigator</c> signalled arrival at the
    /// branch. Past the branch the aircraft is on the exit taxiway by definition, so segment 0 — the virtual
    /// approach leg down the runway — is behind it either way, and resuming there would aim the navigator back at
    /// a node it has already crossed.
    /// </para>
    /// </summary>
    private int ResumeSegmentIndexAfterRestore(PhaseContext ctx)
    {
        if (_exitPath is null || _exitPath.Count == 0)
        {
            return _restoreSegmentIndex;
        }

        bool pastBranch = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, _exitPath[0].Position, _runwayHeading) > 0;
        return Math.Max(_restoreSegmentIndex, pastBranch ? 1 : 0);
    }

    /// <summary>
    /// Build a TaxiRoute from the exit path with a virtual approach segment
    /// from the aircraft's current position to the branch node, and start the
    /// GroundNavigator. The virtual segment gives the navigator inbound bearing
    /// context so it can anticipate the turn at the branch node.
    /// </summary>
    /// <param name="ctx">Phase context.</param>
    /// <param name="resumeSegmentIndex">
    /// Route segment to resume on. Zero for a first commit or a re-target, both of which start the aircraft on the
    /// virtual approach leg down the runway. Non-zero only on the tick that rebuilds the route after a snapshot
    /// restore, where it is the segment the live route was on.
    /// </param>
    /// <param name="restored">The rebuild after a snapshot restore: the pull-up plan is the snapshot's, not planned again.</param>
    private bool StartExitNavigation(PhaseContext ctx, int resumeSegmentIndex, bool restored)
    {
        if (_exitPath is null || _exitPath.Count < 2 || _exitTaxiway is null || ctx.GroundLayout is null)
        {
            Log.ExitCannotBuildExitRoute(ctx.Aircraft.Callsign);
            return false;
        }

        var segments = new List<TaxiRouteSegment> { ApproachSegment(ctx, _exitPath[0], _exitTaxiway, resumeSegmentIndex) };

        // Past the branch taxiway's own bar, or where the path leaves the branch taxiway at its end, the path continues onto
        // the joining taxiway; those segments carry their own taxiway so the aircraft reads as on it.
        bool pastBranchBar = false;
        for (int i = 0; i < _exitPath.Count - 1; i++)
        {
            GroundNode fromNode = _exitPath[i];
            GroundNode toNode = _exitPath[i + 1];
            IGroundEdge? edge = FindEdgeBetween(fromNode, toNode.Id);
            if (edge is null)
            {
                Log.ExitNoEdgeBetweenNodesAnd(ctx.Aircraft.Callsign, fromNode.Id, toNode.Id);
                return false;
            }

            pastBranchBar |= !edge.MatchesTaxiway(_exitTaxiway);
            string label = pastBranchBar ? ContinuationTaxiwayName(edge, _exitTaxiway) : _exitTaxiway;
            segments.Add(new TaxiRouteSegment { TaxiwayName = label, Edge = edge.Directed(fromNode, toNode) });
            pastBranchBar |= toNode.Type == GroundNodeType.RunwayHoldShort;
        }

        // Append a virtual segment past the hold-short node so the aircraft's tail clears the hold-short line by
        // RunwayTailClearance.MarginFt, cut back so the nose stays short of any other runway's line ahead. The virtual node is
        // offset along the graph edge.
        GroundNode holdShortNode = _exitPath[^1];
        double lengthFt = AircraftLength.ResolveFt(ctx.Aircraft.AircraftType);
        RunwayTailClearance.Stop stop = RunwayTailClearance.StopPastBar(ctx.GroundLayout, holdShortNode, _exitPath[^2], lengthFt);
        _stopHeldShortOfBar = stop.HeldShortOfBar;
        _stopTailInsideLine = stop.TailInsideLine;

        segments.Add(VirtualNode.CreateSegment(holdShortNode, stop.Target, segments[^1].TaxiwayName));

        // Never resume onto the past-the-end index: that reads as "route complete" and would end the phase without
        // CompleteExit's cleanup. An aircraft that really is at the last node completes on the coming tick anyway.
        _exitRoute = new TaxiRoute
        {
            Segments = segments,
            HoldShortPoints = [],
            CurrentSegmentIndex = Math.Min(resumeSegmentIndex, segments.Count - 1),
        };

        StartNavigatorOnExitRoute(ctx, _exitRoute, _exitPath, _exitTaxiway, restored);
        return true;
    }

    /// <summary>
    /// The exit route's virtual approach segment, [aircraft position → branch node]. Always added — gives the navigator inbound
    /// bearing context for turn anticipation at the branch node, whether the aircraft is far away (analog search) or right at the
    /// branch (committed exit from LandingPhase).
    ///
    /// <para>Resuming past it, the aircraft's position is no longer a valid anchor: the leg would run backward, and GroundNavigator
    /// reads its arrival bearing as the corner's incoming tangent, which is what turned a restored aircraft around and taxied it
    /// back onto the runway. Anchor it on the centerline behind the branch instead, reproducing the geometry the live route
    /// had.</para>
    /// </summary>
    private TaxiRouteSegment ApproachSegment(PhaseContext ctx, GroundNode branchNode, string exitTaxiway, int resumeSegmentIndex)
    {
        LatLon approachFrom =
            resumeSegmentIndex > 0
                ? GeoMath.ProjectPoint(branchNode.Position, _runwayHeading.ToReciprocal(), RestoredApproachSegmentNm)
                : ctx.Aircraft.Position;
        GroundNode virtualFromNode = VirtualNode.Create(approachFrom.Lat, approachFrom.Lon);
        double distToBranch = GeoMath.DistanceNm(approachFrom, branchNode.Position);
        var approachEdge = new GroundEdge
        {
            Nodes = [virtualFromNode, branchNode],
            TaxiwayName = $"RWY{_runwayId}",
            DistanceNm = Math.Max(distToBranch, 0.001),
        };
        return new TaxiRouteSegment { TaxiwayName = exitTaxiway, Edge = approachEdge.Directed(virtualFromNode, branchNode) };
    }

    /// <summary>
    /// Hands the built exit route to the navigator (the snapshot's, after a restore) and enters <see cref="ExitState.FollowingExitPath"/>.
    /// What the route's end leads to is derived here, before the navigator plans it: a pull-up to the parallel runway
    /// (<see cref="PullUpReachKts"/>, planned on a fresh build and kept from the snapshot on a <paramref name="restored"/> one) or a
    /// stored taxi route the exit rolls on into.
    /// </summary>
    private void StartNavigatorOnExitRoute(PhaseContext ctx, TaxiRoute exitRoute, List<GroundNode> exitPath, string exitTaxiway, bool restored)
    {
        if (!restored)
        {
            _pullUpReachKts = PullUpReachKts(ctx);
        }

        // The route rebuild after a restore takes the navigator from the snapshot, so the set-up below resumes the primitive
        // it was playing at the progress it had reached (GroundNavigator.TryResumeRestoredPlayback).
        _navigator = _restoredNavigator is { } savedNavigator ? GroundNavigator.FromSnapshot(savedNavigator) : new GroundNavigator();
        _restoredNavigator = null;
        ApplyExitDecelRate(ctx);

        _navigator.SetupSegment(exitRoute, ctx, _ => true);

        // The route to a backtrack exit is built: from here the aircraft travels on the reciprocal heading.
        if (_backtrackPending)
        {
            _runwayHeading = _runwayHeading.ToReciprocal();
            _backtrackPending = false;
            _backtrackStarted = true;
        }

        // TickRolling holds the runway heading through the persistent ControlTargets
        // (TargetTrueHeading + TurnRateOverride). From here the navigator owns steering and
        // writes TrueHeading directly — drop the heading hold, or FlightPhysics keeps turning
        // the aircraft back toward the runway heading every substep, fighting the navigator's
        // exit turn to a standstill (a pure-pursuit "orbit" at full ground-turn rate).
        ctx.Targets.TargetTrueHeading = null;
        ctx.Targets.TurnRateOverride = null;

        _state = ExitState.FollowingExitPath;
        _committedPreference = ctx.Aircraft.Phases?.RequestedExit;
        ctx.Aircraft.Ground.CurrentTaxiway = exitTaxiway;
        _rollsIntoStoredRoute =
            (ctx.GroundLayout is not null)
            && (ctx.Aircraft.Phases?.TaxiRoute is { } stored)
            && (StoredRouteJoin() is { } join)
            && (Commands.GroundCommandHandler.JoinStoredRoute(stored, join) is not null);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitFollowingExitPathSegmentsOn(
                ctx.Aircraft.Callsign,
                exitRoute.Segments.Count,
                exitTaxiway,
                CeilingKts(ctx.Aircraft),
                _pullUpReachKts,
                string.Join("→", exitPath.Select(n => n.Id))
            );
        }
    }

    private bool TickFollowingExitPath(PhaseContext ctx)
    {
        if (_exitRoute is null || _navigator is null)
        {
            return true;
        }

        // Once the runway is vacated, an exit whose end leads on to a pull-up hands straight to the taxi at its current speed.
        if (_vacated && (PullUpHandOffKts(ctx) is not null) && !ctx.Aircraft.Ground.IsImmobile && StartPullUpAtSpeed(ctx))
        {
            return true;
        }

        // Segment 0 is the virtual approach leg down the runway centerline to the branch node; leaving it
        // means the aircraft is at the turn. The heading test catches the navigator's pre-turn blend, which
        // starts rotating the nose inside the last ~50 ft while still nominally on segment 0.
        if ((_exitRoute.CurrentSegmentIndex > 0) || (_runwayHeading.AbsAngleTo(ctx.Aircraft.TrueHeading) > RetargetMaxHeadingDeviationDeg))
        {
            _turnStarted = true;
        }

        // A stored taxi route the exit joins: the route end is not a stop, the aircraft rolls on into the route at taxi speed.
        bool isLastSegment = IsExitStopSegment(ctx);
        ApplyExitDecelRate(ctx);
        NavigatorResult result = _navigator.Tick(ctx, isLastSegment, _ => true);

        if (result == NavigatorResult.ArrivedAtNode)
        {
            if (_exitRoute.CurrentSegment is { } seg)
            {
                ctx.Aircraft.Ground.CurrentTaxiway = seg.TaxiwayName;
            }

            _exitRoute.CurrentSegmentIndex += 1;
            if (_exitRoute.CurrentSegmentIndex > _exitRoute.Segments.Count)
            {
                _exitRoute.CurrentSegmentIndex = _exitRoute.Segments.Count;
            }

            if (_exitRoute.IsComplete)
            {
                return CompleteExit(ctx);
            }

            ApplyExitDecelRate(ctx);
            _navigator.SetupSegment(_exitRoute, ctx, _ => true);

            // The arrival sub-tick published nothing: fly it on the new segment's plan, or the sub-tick's braking is lost, and
            // a stop planned at the full brake rate never makes it up.
            _navigator.PublishSegmentSpeed(ctx, IsExitStopSegment(ctx), _ => true);
        }

        return false;
    }

    /// <summary>
    /// The navigator's braking rates for the exit route's current segment. Under <c>EXP</c>, the max-effort rate for the whole
    /// route: the corner-speed caps still govern the turn, so a high-speed exit keeps its speed, and the aircraft brakes at max
    /// effort to the route-end stop. Otherwise the in-route slowdowns (<see cref="GroundNavigator.SlowdownDecelRateKts"/>) continue
    /// the rollout's braking: the approach leg down the runway at the rate the exit was chosen with
    /// (<see cref="TurnOffDecelRate"/>), the first exit edge, where the turn arc is flown, at that rate but no more than the
    /// category taxi rate, and the rest of the route at the taxi rate. The route end — the tail-clear point past the bar, not the
    /// bar itself — is braked for at <see cref="ExitEndBrakeRate"/> (the taxi rate unless expedited): to rest on the braking curve
    /// the sub-ticked physics flies (<see cref="GroundNavigator.PlansStopsOnSubTicks"/>) when it is a stop, to the speed that puts
    /// the planned hand-off speed at the latch when it leads on to a pull-up (<see cref="RouteEndSpeedForHandOffKts"/>), and not
    /// at all when the exit rolls on into a stored taxi route. The speed ceiling is <see cref="CeilingKts"/>, re-read every
    /// tick so an <c>EXP</c> raises it at once.
    /// </summary>
    private void ApplyExitDecelRate(PhaseContext ctx)
    {
        if ((_navigator is null) || (_exitRoute is null))
        {
            return;
        }

        bool expediting = ctx.Aircraft.Ground.IsExpeditingExit;
        double? handOffKts = PullUpHandOffKts(ctx);
        _navigator.PlansStopsOnSubTicks = !RollsOnIntoStoredRoute(ctx) && (handOffKts is null);
        _navigator.RouteEndSpeedKts = (handOffKts is { } plannedKts) ? RouteEndSpeedForHandOffKts(plannedKts, ctx.Category, expediting) : 0.0;
        _navigator.MaxSpeedKts = CeilingKts(ctx.Aircraft);

        if (expediting)
        {
            _navigator.DecelRateKts = ExitEndBrakeRate(ctx.Category, expediting);
            _navigator.SlowdownDecelRateKts = null;
            return;
        }

        _navigator.DecelRateKts = null;
        _navigator.SlowdownDecelRateKts = TurnOffSlowdownRate(_exitRoute.CurrentSegmentIndex, ctx.Category);
    }

    /// <summary>
    /// The slowdown rate for exit-route segment <paramref name="segmentIndex"/>: <see cref="TurnOffDecelRate"/> on the approach
    /// leg (segment 0), that rate capped at the category taxi rate on the rest of the turn-off, and null (the taxi rate) after it.
    /// </summary>
    private double? TurnOffSlowdownRate(int segmentIndex, AircraftCategory category)
    {
        if ((_turnOffDecelRate is not { } rate) || !IsTurnOffSegment(segmentIndex))
        {
            return null;
        }

        return (segmentIndex == 0) ? rate : Math.Min(rate, CategoryPerformance.TaxiDecelRate(category));
    }

    private static bool IsTurnOffSegment(int segmentIndex) => segmentIndex <= TurnOffLastSegmentIndex;

    /// <summary>
    /// Whether the exit rolls on into a stored taxi route the exit joins rather than stopping at its route end. With no layout
    /// the route cannot start (<c>TryStartStoredTaxiRoute</c>), so the exit brakes to its end as usual.
    /// </summary>
    private bool RollsOnIntoStoredRoute(PhaseContext ctx) =>
        _rollsIntoStoredRoute && (ctx.Aircraft.Phases?.TaxiRoute is not null) && (ctx.GroundLayout is not null);

    /// <summary>
    /// Whether the exit route's current segment ends in the route-end stop: it is the last segment, and the exit does not roll
    /// on into a stored taxi route (<see cref="RollsOnIntoStoredRoute"/>).
    /// </summary>
    private bool IsExitStopSegment(PhaseContext ctx) =>
        (_exitRoute is { } route)
        && (route.CurrentSegmentIndex + 1 >= route.Segments.Count)
        && !RollsOnIntoStoredRoute(ctx)
        && (PullUpHandOffKts(ctx) is null);

    /// <summary>
    /// The speed (kts) the exit hands straight off to a pull-up to the parallel runway's hold-short at: <see cref="PlannedHandOffKts"/>,
    /// the same judge the vacate predictor uses, and null while the exit does not pull up (<see cref="PullsUp"/>).
    /// </summary>
    private double? PullUpHandOffKts(PhaseContext ctx) => PullsUp(ctx) ? PlannedHandOffKts(ctx.Aircraft) : null;

    /// <summary>
    /// Whether the exit pulls up to a runway its taxiway crosses: under the <c>AutoPullUpToParallel</c> scenario setting, when a
    /// crossing is pre-cleared (<see cref="PhaseList.PreClearedCrossing"/>), the controller's own instruction to go on across, or
    /// when an <c>HS {runway}</c> names the runway to hold at (<see cref="ExitPreference.HoldShortRunway"/>).
    /// </summary>
    private static bool PullsUp(PhaseContext ctx) =>
        ctx.AutoPullUpToParallel || (ctx.Aircraft.Phases?.PreClearedCrossing is not null) || (ExitHoldShortRunwayOf(ctx) is not null);

    /// <summary>
    /// Whether the exit pulls up to <paramref name="crossingRunwayId"/>, the first parallel its taxiway reaches, with no
    /// <c>HS {runway}</c> on the way (that case is <see cref="CrossingsToPullUpTo"/>'s): under the scenario setting, or when that is
    /// the runway the pre-cleared crossing names, never to a nearer runway's bar on the way to a farther one.
    /// </summary>
    private static bool PullsUpTo(PhaseContext ctx, string crossingRunwayId) =>
        ctx.AutoPullUpToParallel
        || ((ctx.Aircraft.Phases?.PreClearedCrossing is { } cleared) && RunwayIdentifier.Parse(crossingRunwayId).Contains(cleared));

    /// <summary>Whether <paramref name="crossingRunwayId"/> is the runway an <c>HS {runway}</c> (<paramref name="holdShortRunway"/>) names.</summary>
    private static bool HoldsShortOf(string crossingRunwayId, string holdShortRunway) =>
        HoldShortAnnotator.TargetMatches(crossingRunwayId, holdShortRunway) || RunwayIdentifier.Parse(crossingRunwayId).Contains(holdShortRunway);

    /// <summary>The runway an <c>HS {runway}</c> given during the rollout or exit holds the exit short of, or null.</summary>
    private static string? ExitHoldShortRunwayOf(PhaseContext ctx) => ctx.Aircraft.Phases?.RequestedExit?.HoldShortRunway;

    /// <summary>
    /// Drops the pull-up plan for good the first tick the exit no longer pulls up (<see cref="PullsUp"/>: the scenario setting
    /// can change mid-exit), held or not: the exit plans its stop at once and the vacate predictor, which reads the plan, sees the
    /// stop too.
    /// </summary>
    private void DropPullUpWhenSettingOff(PhaseContext ctx)
    {
        if (PullsUp(ctx) || (_pullUpReachKts is null))
        {
            return;
        }

        Log.ExitAutomaticPullUpTurnedOff(ctx.Aircraft.Callsign);
        _pullUpReachKts = null;
    }

    /// <summary>
    /// The speed (kts) this exit brakes to at its hand-off to a pull-up to the parallel runway's hold-short, the vacate passing the
    /// bar at it rather than stopping: the pull-up's reach speed held to the exit's ceiling. Null when the exit's end is a stop: no
    /// pull-up was planned when the route was built (the scenario setting off, or no reachable parallel crossing), or a stored taxi
    /// route waits behind the exit (it wins). The one judge of the hand-off: the exit flies it and
    /// <see cref="Simulation.SameRunwayArrivalProtection.TryBuildRollout"/> predicts the vacate from it.
    /// </summary>
    /// <param name="aircraft">The aircraft flying this exit.</param>
    public double? PlannedHandOffKts(AircraftState aircraft) =>
        ((_pullUpReachKts is { } reachKts) && (aircraft.Phases?.TaxiRoute is null)) ? Math.Min(CeilingKts(aircraft), reachKts) : null;

    /// <summary>
    /// The exit's speed ceiling (kts) for <paramref name="aircraft"/>, which <see cref="PlannedHandOffKts"/> holds the hand-off to:
    /// the exit's taxi ceiling (<see cref="ExitTaxiCeilingKts"/>), never above the rollout's coast speed. It is also the exit
    /// maneuver's navigator speed cap: once the aircraft turns off onto the exit taxiway it is taxiing, so it should not
    /// accelerate past taxi speed toward coast on the straight to the hold-short and then brake hard (the slow-turn-then-surge
    /// profile). The turn itself is governed by the junction arc's cornering speed (a rapid exit is taken at its design speed).
    /// </summary>
    /// <param name="aircraft">The aircraft flying this exit.</param>
    public double CeilingKts(AircraftState aircraft) =>
        Math.Min(
            _coastSpeed,
            ExitTaxiCeilingKts(AircraftCategorization.Categorize(aircraft.AircraftType), aircraft.AircraftType, aircraft.Ground.IsExpeditingExit)
        );

    /// <summary>
    /// The highest speed (kts) from which the aircraft, at the exit route's end, still stops at the parallel runway's bar on one
    /// braking curve: v = √(2·a·d), a the lower of <see cref="PullUpBrakeRateKtsPerSec"/> and the category taxi rate, d the
    /// along-route distance from the exit's stop point to the bar's stop (nose at the bar) less <see cref="PullUpStopBufferFt"/>.
    /// Null when the exit's end leads on to no pull-up: it does not clear the landing runway, no parallel crossing is reachable
    /// from it, or there is no room (d ≤ 0), which keeps the stop at the exit's end.
    /// </summary>
    private double? PullUpReachKts(PhaseContext ctx)
    {
        if (
            _stopTailInsideLine
            || IsStoppedInsideHoldingDistance(ctx)
            || (_exitRoute is not { } exitRoute)
            || (PlanParallelCrossing(ctx) is not { } plan)
        )
        {
            return null;
        }

        double exitStopFt = exitRoute.Segments[^1].Edge.DistanceNm * GeoMath.FeetPerNm;
        double roomFt = BarStopAlongFt(plan, ctx.Aircraft.AircraftType) - exitStopFt - PullUpStopBufferFt;
        if (roomFt <= 0.0)
        {
            Log.ExitNoRoomToPullUp(ctx.Aircraft.Callsign, plan.ParallelRunwayId, roomFt);
            return null;
        }

        return Math.Sqrt(2.0 * PullUpBrakeRate(ctx.Category) * roomFt * 3600.0 / GeoMath.FeetPerNm);
    }

    /// <summary>
    /// The braking rate (kts/s) a pull-up handed off at speed is planned at: <see cref="PullUpBrakeRateKtsPerSec"/>, or the category
    /// taxi rate when lower. The one rate of the pull-up's braking curve: the exit plans the hand-off speed with it and the taxi it
    /// hands off to brakes for the parallel runway's bar at it while its pull-up cap is live.
    /// </summary>
    /// <param name="category">The aircraft's category.</param>
    public static double PullUpBrakeRate(AircraftCategory category) =>
        Math.Min(PullUpBrakeRateKtsPerSec, CategoryPerformance.TaxiDecelRate(category));

    /// <summary>
    /// The speed (kts) the exit route's end is planned at so the braking curve reaches <paramref name="handOffKts"/> where the
    /// hand-off happens, the latch, not at the route end: the latch fires with the tail
    /// <see cref="Simulation.RunwayOccupancy.HoldLineFoulToleranceFt"/> inside the marking, the route ends with it
    /// <see cref="RunwayTailClearance.MarginFt"/> past, and the navigator's curve to the route end runs between the two at the rate
    /// it brakes for the route end with, <see cref="ExitEndBrakeRate"/>.
    /// </summary>
    private static double RouteEndSpeedForHandOffKts(double handOffKts, AircraftCategory category, bool expediting)
    {
        double latchToEndFt = RunwayTailClearance.MarginFt + Simulation.RunwayOccupancy.HoldLineFoulToleranceFt;
        double squared = (handOffKts * handOffKts) - (2.0 * ExitEndBrakeRate(category, expediting) * latchToEndFt * 3600.0 / GeoMath.FeetPerNm);
        return Math.Sqrt(Math.Max(0.0, squared));
    }

    /// <summary>
    /// The braking rate (kts/s) the exit's navigator brakes for its route end with — to rest, or to the hand-off speed of a pull-up —
    /// and the rate <see cref="Simulation.SameRunwayArrivalProtection.TryBuildRollout"/> models that leg at: the category taxi rate,
    /// or <see cref="CategoryPerformance.ExpediteExitDecelRate"/> on an expedited exit.
    /// </summary>
    /// <param name="category">The aircraft's category.</param>
    /// <param name="expediting">The exit is expedited (<c>EXP</c>).</param>
    public static double ExitEndBrakeRate(AircraftCategory category, bool expediting) =>
        expediting ? CategoryPerformance.ExpediteExitDecelRate(category) : CategoryPerformance.TaxiDecelRate(category);

    /// <summary>
    /// How far (ft) along the pull-up route from its start, the landing runway's bar, the parallel runway's bar stop lies: the
    /// near bar's node less half the aircraft's length, where <see cref="HoldShortAnnotator.ComputeHoldShortPositions"/> puts a
    /// runway bar's stop (nose at the bar).
    /// </summary>
    private static double BarStopAlongFt(ParallelCrossingPlan plan, string aircraftType)
    {
        double alongNm = 0.0;
        foreach (TaxiRouteSegment segment in plan.Segments)
        {
            alongNm += segment.Edge.DistanceNm;
            if (segment.ToNodeId == plan.NearHoldShort.Id)
            {
                break;
            }
        }

        return (alongNm * GeoMath.FeetPerNm) - (AircraftLength.ResolveFt(aircraftType) / 2.0);
    }

    /// <summary>
    /// Hands the exit straight to the pull-up's taxi at its current speed: no stop, no hold after the exit. On failure the pull-up
    /// is dropped and the exit falls back to its stop (<see cref="CompleteExit"/>).
    /// </summary>
    private bool StartPullUpAtSpeed(PhaseContext ctx)
    {
        if (TryStartParallelCrossing(ctx, handsOffAtSpeed: true))
        {
            ctx.Aircraft.Ground.IsExpeditingExit = false;
            return true;
        }

        Log.ExitPullUpToTheParallel(ctx.Aircraft.Callsign);
        _pullUpReachKts = null;
        return false;
    }

    /// <summary>
    /// Latches <see cref="Vacated"/> the first tick the whole aircraft is past the landing runway's holding position marking — the
    /// moment the runway counts as vacated (AIM 4-3-21.b), whatever the speed — and runs the vacate side effects then
    /// (<see cref="RunVacateSideEffects"/>), not at the stop. The test is <see cref="Simulation.RunwayOccupancy.IsVacating"/>, tolerance
    /// included, so "vacated" here and "still vacating" there never disagree. An exit that stops inside the runway's holding
    /// distance or with its tail inside the runway's line never latches: it does not clear the runway, and its stop
    /// (<see cref="CompleteExit"/>) behaves as before.
    /// </summary>
    private void TryLatchVacated(PhaseContext ctx)
    {
        if (_vacated || !ctx.Aircraft.IsOnGround || IsStoppedInsideHoldingDistance(ctx))
        {
            return;
        }

        if (
            (ctx.GroundLayout is not { } layout)
            || (LatchRunway(ctx) is not { } runway)
            || Simulation.RunwayOccupancy.IsVacating(ctx.Aircraft, AircraftBody.Of(ctx.Aircraft.AircraftType), runway, layout)
        )
        {
            return;
        }

        _vacated = true;
        RunVacateSideEffects(ctx);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitTailPastSHoldingPosition(
                ctx.Aircraft.Callsign,
                _runwayId,
                ctx.Aircraft.Ground.CurrentTaxiway ?? _exitTaxiway,
                ctx.Aircraft.GroundSpeed
            );
        }
    }

    /// <summary>
    /// The landing runway the vacate latch judges: the aircraft's assigned runway, when it runs on it and it belongs to the
    /// ground layout. Null when there is no layout or no such runway.
    /// </summary>
    private static RunwayInfo? LatchRunway(PhaseContext ctx)
    {
        if (
            (ctx.GroundLayout is not { } layout)
            || (ctx.Aircraft.Phases is not { AssignedRunway: { } runway } phases)
            || !phases.RunsOn(runway)
            || !Simulation.RunwayOccupancy.IsLayoutOf(layout, runway)
        )
        {
            return null;
        }

        return runway;
    }

    /// <summary>
    /// What vacating the landing runway ends: the landing's given-up exits, its "unable to exit" call and no-exit reach test, and its
    /// LAHSO clearance are cleared; the taxi-in call is armed (made once clear of the landing runway, AIM 4-3-21.c); and the exit's
    /// hold-short is marked occupied so same-tick aircraft see it. Called only by the latch; <see cref="CompleteExit"/> runs the
    /// same pieces inline when the latch never fired.
    /// </summary>
    private void RunVacateSideEffects(PhaseContext ctx)
    {
        ClearLandingRunwayState(ctx);
        ctx.Aircraft.Ground.AwaitingTaxiInCall = true;
        MarkHoldShortOccupied(ctx);
    }

    /// <summary>
    /// The landing state that ends with clearing its runway: the given-up exits (a later runway exit starts with none), the "unable to
    /// exit" call and the no-exit reach test (a later landing calls afresh and searches as on the normal path), and the LAHSO
    /// clearance, kept through the exit and now complied with (AIM 4-3-11.b.6).
    /// </summary>
    private static void ClearLandingRunwayState(PhaseContext ctx)
    {
        if (ctx.Aircraft.Phases is not { } phases)
        {
            return;
        }

        phases.GivenUpExitTaxiways.Clear();
        phases.ReportedNoExitAhead = false;
        phases.NoExitReachTestActive = false;
        phases.LahsoHoldShort = null;
    }

    /// <summary>Marks the exit's hold-short occupied so same-tick aircraft see it.</summary>
    private void MarkHoldShortOccupied(PhaseContext ctx)
    {
        if (_holdShortNode is not null)
        {
            ctx.MarkHoldShortNodeOccupied?.Invoke(_holdShortNode.Id);
        }
    }

    private bool CompleteExit(PhaseContext ctx)
    {
        // The runway exit is done — drop the expedite flag so it doesn't bleed
        // into a subsequent taxi (which has its own EXP).
        ctx.Aircraft.Ground.IsExpeditingExit = false;

        // An exit that latched Vacated has run the vacate side effects already; one that did not runs them here, as the stop is
        // reached, in the order they always ran.
        if (!_vacated)
        {
            ClearLandingRunwayState(ctx);
        }

        // A taxi route stored behind the exit (a TAXI on the rollout) starts here, the aircraft rolling on into it; one the exit
        // does not reach is dropped with the crew's "unable" and the aircraft holds clear below.
        if ((ctx.Aircraft.Phases?.TaxiRoute is not null) && Commands.GroundCommandHandler.TryStartStoredTaxiRoute(ctx, StoredRouteJoin()))
        {
            Log.ExitExitCompleteOnRollingOn(ctx.Aircraft.Callsign, _exitTaxiway);

            return true;
        }

        if (TryHandOffMovingAtRouteEnd(ctx))
        {
            return true;
        }

        ctx.Aircraft.IndicatedAirspeed = 0;
        ctx.Targets.TargetSpeed = 0;
        return StopAtExit(ctx);
    }

    /// <summary>
    /// An exit that reaches its route end still moving with a pull-up planned — a give-way kept it rolling while it could not hand
    /// off, or the route end came within the tick before the latch — hands off at speed there, before any speed snap. The taxi-in
    /// call is armed as at the stop when the latch never fired.
    /// </summary>
    private bool TryHandOffMovingAtRouteEnd(PhaseContext ctx)
    {
        if (
            (PullUpHandOffKts(ctx) is null)
            || (ctx.Aircraft.GroundSpeed < FlightPhysics.StationaryGroundSpeedKts)
            || IsStoppedInsideHoldingDistance(ctx)
            || !StartPullUpAtSpeed(ctx)
        )
        {
            return false;
        }

        if (!_vacated)
        {
            ctx.Aircraft.Ground.AwaitingTaxiInCall = true;
        }

        return true;
    }

    /// <summary>
    /// The exit's stop: the taxi-in call armed if the latch never fired, the pull-up to a parallel runway started from rest when
    /// one is reachable, else the exit's bar marked occupied and the hold after the exit inserted.
    /// </summary>
    private bool StopAtExit(PhaseContext ctx)
    {
        // The taxi-in call is made once clear of the landing runway (AIM 4-3-21.c); an aircraft stopped short of clearing it owes none.
        bool stoppedNotClear = IsStoppedInsideHoldingDistance(ctx);
        if (!stoppedNotClear && !_vacated)
        {
            ctx.Aircraft.Ground.AwaitingTaxiInCall = true;
        }

        // No position snap — the GroundNavigator already brakes to 0 at the
        // final node (FinalNodeArrivalThresholdNm ≈ 1.8ft). The aircraft is
        // close enough; teleporting to exact node coords causes overlap when
        // another aircraft is already there.

        // Vacated between two parallels with a clear shot to the parallel runway's hold-short:
        // auto-pull-up there (and hold short pending an explicit CROSS) instead of stopping at
        // the landing runway's exit hold-short. An aircraft stopped at a bar inside the landing
        // runway's holding distance has not vacated it, so it holds there instead.
        if ((!stoppedNotClear && TryStartParallelCrossing(ctx, handsOffAtSpeed: false)) || TryCrossPreClearedFromStop(ctx))
        {
            return true;
        }

        if (ctx.Aircraft.Phases is { PreClearedCrossing: { } dropped } phases)
        {
            phases.PreClearedCrossing = null;
            DropPreClearedCrossing(ctx, dropped);
        }

        if (!_vacated)
        {
            MarkHoldShortOccupied(ctx);
        }

        InsertHoldingAfterExit(ctx);
        return true;
    }

    private void InsertHoldingAfterExit(PhaseContext ctx)
    {
        // Insert HoldingAfterExitPhase; a stop with the nose at another runway's line and the tail still inside this one's holds
        // short of that runway, not clear of this one.
        string? heldShortOfRunway =
            (_stopTailInsideLine && (_stopHeldShortOfBar is { } otherBar) && (ctx.GroundLayout is { } stopLayout))
                ? RunwayTailClearance.HeldShortRunwayEnd(stopLayout, otherBar, ctx.Aircraft.Phases?.AssignedRunway, ctx.Aircraft, ctx.ActiveRunways)
                : null;
        ctx.Aircraft.Phases?.InsertAfterCurrent(new HoldingAfterExitPhase(_runwayId, _exitTaxiway, _holdShortNode?.Id, heldShortOfRunway));

        Log.ExitExitCompleteOnHoldingAt(
            ctx.Aircraft.Callsign,
            _exitTaxiway,
            ctx.Aircraft.Position.Lat,
            ctx.Aircraft.Position.Lon,
            ctx.Aircraft.TrueHeading.Degrees
        );
    }

    /// <summary>Where this exit ends, for joining a stored taxi route from it; null before the exit path is known.</summary>
    private Commands.GroundCommandHandler.StoredRouteJoin? StoredRouteJoin()
    {
        if ((_exitPath is not { Count: >= 2 } path) || (HoldTaxiway is not { } holdTaxiway))
        {
            return null;
        }

        return new Commands.GroundCommandHandler.StoredRouteJoin(_holdShortNode ?? path[^1], path[^2], holdTaxiway, _runwayId);
    }

    /// <summary>
    /// The exit ends without clearing the landing runway: at a bar inside its holding distance (a named exit whose bar is short
    /// of it), or with the nose at another runway's holding position marking and the tail still inside the landing runway's
    /// (<see cref="StopsTailInsideRunwayLine"/>).
    /// </summary>
    private bool IsStoppedInsideHoldingDistance(PhaseContext ctx) =>
        _stopTailInsideLine
        || (
            (ctx.GroundLayout is { } layout)
            && (_holdShortNode is not null)
            && (_runwayId is not null)
            && !layout.IsAtRunwayHoldingDistance(_holdShortNode, _runwayId)
        );

    /// <summary>
    /// When the aircraft vacated between two parallel runways and the parallel runway's hold-short
    /// is reachable on the same exit taxiway with no intervening taxiway intersection, build a taxi route that pulls up to and holds
    /// short of the parallel, across it once a CROSS clears the bar (never auto-cross), then hand off to a <see cref="TaxiingPhase"/>.
    /// Returns true when the auto-pull-up was started; false to fall through to the normal
    /// hold-after-exit behavior. Gated on the <c>AutoPullUpToParallel</c> scenario setting.
    /// </summary>
    private bool TryStartParallelCrossing(PhaseContext ctx, bool handsOffAtSpeed)
    {
        if ((ctx.GroundLayout is not { } layout) || (_runwayId is null) || (_exitTaxiway is null) || (PlanParallelCrossing(ctx) is not { } plan))
        {
            return false;
        }

        List<TaxiRouteSegment> segments = plan.Segments;
        string holdTaxiway = plan.HoldTaxiway;
        var holdShorts = new List<HoldShortPoint>();
        HoldShortAnnotator.AddImplicitRunwayHoldShorts(layout, segments, holdShorts, StartPose.Of(ctx.Aircraft));
        holdShorts.ForEach(static bar => bar.AwaitsTaxiClearance = true);

        var route = new TaxiRoute { Segments = segments, HoldShortPoints = holdShorts };
        double lengthFt = AircraftLength.ResolveFt(ctx.Aircraft.AircraftType);
        HoldShortAnnotator.ComputeHoldShortPositions(
            layout,
            route,
            lengthFt,
            ctx.Aircraft.Position,
            RunwayCrossingEnd.TailOverNamer(ctx.Aircraft.Position, layout, ctx.ActiveRunways, ctx.Aircraft.Phases?.AssignedRunway)
        );
        ApplyPreClearedCrossing(ctx, route, plan.NearBars);

        ctx.Aircraft.Ground.AssignedTaxiRoute = route;
        ctx.Aircraft.Ground.CurrentTaxiway = holdTaxiway;

        // Pilot reports clear of the landing runway as it pulls up toward the parallel.
        PilotSpeechText clearText = Pilot.PilotResponder.BuildClearOfRunwayText(ctx.Aircraft, _runwayId, _exitTaxiway);
        Pilot.PilotResponder.RouteByTunedPosition(ctx.Aircraft, Pilot.PilotReportRouting.From(ctx), clearText);

        // Handed off at speed, the taxi never exceeds the hand-off speed until the parallel bar: the speed it has, or the planned one
        // when it has less (released from a HOLD past the bar, or slowed for a give-way), so it still reaches the bar.
        TaxiingPhase taxi = handsOffAtSpeed
            ? new TaxiingPhase(Math.Max(ctx.Aircraft.GroundSpeed, PlannedHandOffKts(ctx.Aircraft) ?? 0.0), plan.NearHoldShort.Id)
            : new TaxiingPhase();
        ctx.Aircraft.Phases?.InsertAfterCurrent(taxi);

        // Taxiing in from its landing, the aircraft is on no stand: a gate it left by a way that kept the name (FOLLOWG, CTOPP) goes.
        ctx.Aircraft.Ground.ParkingSpot = null;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitAutoPullUpBetweenParallels(
                ctx.Aircraft.Callsign,
                _runwayId,
                plan.ParallelRunwayId,
                _exitTaxiway,
                ctx.Aircraft.GroundSpeed,
                string.Join("→", plan.FullPath.Select(n => n.Id))
            );
        }

        return true;
    }

    /// <summary>The runways the pull-up leads across from the exit's bar, nearest first, and the pull-up route to and across them.</summary>
    /// <param name="NearHoldShort">The runway bar the pull-up stops at: the nearest one no pre-cleared crossing clears.</param>
    /// <param name="ParallelRunwayId">The last runway the pull-up leads across.</param>
    /// <param name="HoldTaxiway">The taxiway the pull-up walks forward on.</param>
    /// <param name="FullPath">The node path: pull-up (landing bar → near bar), then the crossing (near → far bar), per runway.</param>
    /// <param name="Segments">The route segments along <paramref name="FullPath"/>.</param>
    /// <param name="NearBars">The near bar of each runway the pull-up leads across, nearest first.</param>
    private sealed record ParallelCrossingPlan(
        GroundNode NearHoldShort,
        string ParallelRunwayId,
        string HoldTaxiway,
        List<GroundNode> FullPath,
        List<TaxiRouteSegment> Segments,
        List<GroundNode> NearBars
    );

    /// <summary>
    /// The pull-up from the exit's bar to a parallel runway's hold-short reachable on the same taxiway with no intervening
    /// taxiway intersection (issue #175), a pure layout query; null when the scenario setting is off, the exit is not yet known,
    /// no such crossing exists, or its route cannot be built. Fresh segments on every call.
    /// </summary>
    private ParallelCrossingPlan? PlanParallelCrossing(PhaseContext ctx)
    {
        if (!PullsUp(ctx) || (ctx.GroundLayout is null) || (HoldTaxiway is not { } holdTaxiway))
        {
            return null;
        }

        if (CrossingsToPullUpTo(ctx, holdTaxiway) is not { Count: > 0 } chain)
        {
            return null;
        }

        List<GroundNode> fullPath = ChainPath(chain);
        if (BuildRouteSegments(fullPath, holdTaxiway) is not { } segments)
        {
            Log.ExitCouldNotBuildParallelCrossing(ctx.Aircraft.Callsign);
            return null;
        }

        List<GroundNode> nearBars = [.. chain.Select(static xing => xing.NearHoldShort)];
        return new ParallelCrossingPlan(StopBar(ctx, nearBars), chain[^1].RunwayId, holdTaxiway, fullPath, segments, nearBars);
    }

    /// <summary>
    /// The runways the pull-up leads across, nearest first, up to the one it ends at: with an <c>HS {runway}</c> the exit's taxiway
    /// crosses, every runway up to that one (<see cref="FindCrossingsFromExit"/>); else the first parallel, when the scenario
    /// setting or a pre-cleared crossing pulls up to it (<see cref="PullsUpTo"/>). Null when none applies.
    /// </summary>
    private List<AirportGroundLayout.RunwayCrossingWalk>? CrossingsToPullUpTo(PhaseContext ctx, string holdTaxiway)
    {
        if ((ExitHoldShortRunwayOf(ctx) is { } held) && (CrossingsUpToHeld(holdTaxiway, held) is { } upToHeld))
        {
            return upToHeld;
        }

        if ((FindParallelCrossingFromExit(holdTaxiway) is not { } parallel) || !PullsUpTo(ctx, parallel.ParallelRunwayId))
        {
            return null;
        }

        return [new(parallel.NearHoldShort, parallel.FarHoldShort, parallel.ParallelRunwayId, parallel.PullUpPath, parallel.CrossingPath)];
    }

    /// <summary>
    /// The runways the exit's taxiway leads across (<see cref="FindCrossingsFromExit"/>), nearest first, up to and including the one
    /// an <c>HS {runway}</c> holds short of; null when the taxiway does not lead across that runway.
    /// </summary>
    private List<AirportGroundLayout.RunwayCrossingWalk>? CrossingsUpToHeld(string holdTaxiway, string holdShortRunway)
    {
        List<AirportGroundLayout.RunwayCrossingWalk> all = FindCrossingsFromExit(holdTaxiway);
        int index = all.FindIndex(xing => HoldsShortOf(xing.RunwayId, holdShortRunway));
        return (index >= 0) ? all.GetRange(0, index + 1) : null;
    }

    /// <summary>The node path along <paramref name="chain"/>: from the exit's bar to and across each runway in turn.</summary>
    private static List<GroundNode> ChainPath(List<AirportGroundLayout.RunwayCrossingWalk> chain)
    {
        var path = new List<GroundNode> { chain[0].PullUpPath[0] };
        foreach (AirportGroundLayout.RunwayCrossingWalk xing in chain)
        {
            path.AddRange(xing.PullUpPath.Skip(1));
            path.AddRange(xing.CrossingPath.Skip(1));
        }

        return path;
    }

    /// <summary>The first of <paramref name="nearBars"/> the pull-up stops at: the nearest one no pre-cleared crossing clears.</summary>
    private static GroundNode StopBar(PhaseContext ctx, List<GroundNode> nearBars)
    {
        string? cleared = ctx.Aircraft.Phases?.PreClearedCrossing;
        return nearBars.FirstOrDefault(bar => (cleared is null) || (bar.RunwayId is not { } runway) || !runway.Contains(cleared)) ?? nearBars[^1];
    }

    /// <summary>
    /// The taxiway the aircraft holds on after the exit: the exit taxiway, or the joining taxiway when the exit continued past a
    /// short bar. The pull-up to a parallel runway walks forward on it. Null before the exit is chosen.
    /// </summary>
    internal string? HoldTaxiway => (_exitTaxiway is null) ? null : (_exitRoute?.Segments[^1].TaxiwayName ?? _exitTaxiway);

    /// <summary>
    /// The runways a <c>CROSS</c> during the exit may pre-clear, nearest first: with an <c>HS {runway}</c> the chosen exit's taxiway
    /// leads across, every runway on its path up to and including that one, of any kind (<see cref="CrossingsUpToHeld"/>); else the
    /// parallel runway the exit leads across (<see cref="ParallelRunwayAhead"/>). Empty before the exit is chosen or when it leads to
    /// none.
    /// </summary>
    /// <param name="holdShortRunway">The runway an <c>HS {runway}</c> holds the exit short of (<see cref="ExitPreference.HoldShortRunway"/>).</param>
    internal List<RunwayIdentifier> RunwaysCrossableAhead(string? holdShortRunway)
    {
        if ((holdShortRunway is not null) && (HoldTaxiway is { } holdTaxiway) && (CrossingsUpToHeld(holdTaxiway, holdShortRunway) is { } upToHeld))
        {
            return [.. upToHeld.Select(static xing => RunwayIdentifier.Parse(xing.RunwayId))];
        }

        return (ParallelRunwayAhead() is { } parallel) ? [parallel] : [];
    }

    /// <summary>
    /// The parallel runway the chosen exit leads across: the one its taxiway reaches with no taxiway between (the pull-up's), or the
    /// one whose bar a too-short crossover stops the nose at. Null before the exit is chosen or when it leads to none.
    /// </summary>
    private RunwayIdentifier? ParallelRunwayAhead()
    {
        if ((HoldTaxiway is { } holdTaxiway) && (FindParallelCrossingFromExit(holdTaxiway) is { } xing))
        {
            return RunwayIdentifier.Parse(xing.ParallelRunwayId);
        }

        return _stopHeldShortOfBar?.RunwayId;
    }

    /// <summary>
    /// Moves a pre-cleared crossing (<see cref="PhaseList.PreClearedCrossing"/>) onto <paramref name="route"/>'s bar among
    /// <paramref name="nearBars"/> of the runway it names; when the route leads across no such runway, drops it with the instructor's
    /// warning. Either way the phase list no longer holds it.
    /// </summary>
    private void ApplyPreClearedCrossing(PhaseContext ctx, TaxiRoute route, IReadOnlyList<GroundNode> nearBars)
    {
        if (ctx.Aircraft.Phases is not { PreClearedCrossing: { } cleared } phases)
        {
            return;
        }

        phases.PreClearedCrossing = null;
        if (nearBars.FirstOrDefault(bar => (bar.RunwayId is { } runway) && runway.Contains(cleared)) is not { } nearBar)
        {
            DropPreClearedCrossing(ctx, cleared);
            return;
        }

        Commands.GroundCommandHandler.ClearCrossingAt(route, nearBar.Id);
        Log.ExitPreClearedToCrossBar(ctx.Aircraft.Callsign, cleared, nearBar.Id);
    }

    /// <summary>The instructor's warning that the pre-cleared crossing of <paramref name="cleared"/> is dropped: the exit leads elsewhere.</summary>
    private void DropPreClearedCrossing(PhaseContext ctx, string cleared)
    {
        string display = RunwayIdentifier.ToDisplayDesignator(cleared);
        ctx.Aircraft.PendingWarnings.Add($"CROSS {display} dropped: exit {HoldTaxiway ?? "?"} does not lead to runway {display}");
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitPreClearedCrossingOfDropped(ctx.Aircraft.Callsign, cleared, HoldTaxiway);
        }
    }

    /// <summary>
    /// A stop with the nose at a parallel runway's bar (<see cref="_stopHeldShortOfBar"/>, a crossover too short for the aircraft)
    /// under a pre-cleared crossing of that runway: the aircraft goes on across along the exit taxiway and holds past the far bar,
    /// as from the hold after the exit (<see cref="Commands.GroundCommandHandler.BuildCrossingFromBar"/>). False when none applies.
    /// </summary>
    private bool TryCrossPreClearedFromStop(PhaseContext ctx)
    {
        if (
            (ctx.Aircraft.Phases is not { PreClearedCrossing: { } cleared } phases)
            || (_stopHeldShortOfBar is not { RunwayId: { } runway } bar)
            || !runway.Contains(cleared)
            || (ctx.GroundLayout is not { } layout)
            || (HoldTaxiway is not { } taxiway)
        )
        {
            return false;
        }

        var crossing = new Commands.GroundCommandHandler.CrossingFromBar(layout, bar, taxiway);
        if (Commands.GroundCommandHandler.BuildCrossingFromBar(crossing, ctx.Aircraft, ctx.ActiveRunways) is not { } route)
        {
            return false;
        }

        phases.PreClearedCrossing = null;
        route.CurrentSegmentIndex = route.Segments.Count;
        ctx.Aircraft.Ground.AssignedTaxiRoute = route;
        ctx.Aircraft.Ground.CurrentTaxiway = taxiway;
        ctx.Aircraft.Ground.AwaitingTaxiInCall = true;
        phases.InsertAfterCurrent(Commands.GroundCommandHandler.CrossingPhasesFrom(route, bar));
        Log.ExitNoseAtSBarOn(ctx.Aircraft.Callsign, cleared, bar.Id, taxiway);
        return true;
    }

    /// <summary>
    /// The parallel runway crossing reachable from the exit's bar on <paramref name="holdTaxiway"/>; null before the exit is known.
    /// </summary>
    private (
        GroundNode NearHoldShort,
        GroundNode FarHoldShort,
        string ParallelRunwayId,
        List<GroundNode> PullUpPath,
        List<GroundNode> CrossingPath
    )? FindParallelCrossingFromExit(string holdTaxiway) =>
        (_holdShortNode is { } bar) && (_runwayId is { } runwayId) && (_exitPath is { Count: >= 2 } exitPath)
            ? AirportGroundLayout.FindParallelRunwayCrossing(bar, exitPath[^2], holdTaxiway, runwayId)
            : null;

    /// <summary>
    /// Every runway the exit's bar leads across along <paramref name="holdTaxiway"/>, nearest first
    /// (<see cref="AirportGroundLayout.FindRunwayCrossings"/>); empty before the exit is chosen or when it crosses none.
    /// </summary>
    private List<AirportGroundLayout.RunwayCrossingWalk> FindCrossingsFromExit(string holdTaxiway) =>
        (_holdShortNode is { } bar) && (_runwayId is { } runwayId) && (_exitPath is { Count: >= 2 } exitPath)
            ? AirportGroundLayout.FindRunwayCrossings(bar, exitPath[^2], holdTaxiway, runwayId)
            : [];

    /// <summary>
    /// The taxiway the exit's route continues on from its hold-short bar: its own instruction name while its edges carry it,
    /// else the last edge's name (<see cref="ContinuationTaxiwayName"/>, a runway centreline for an exit onto a runway).
    /// </summary>
    /// <param name="path">The exit path, the bar last.</param>
    /// <param name="exitTaxiway">The exit instruction's token.</param>
    internal static string HoldTaxiwayForPath(IReadOnlyList<GroundNode> path, string exitTaxiway)
    {
        IGroundEdge? edge = path[^2].Edges.FirstOrDefault(e => e.OtherNodeId(path[^2].Id) == path[^1].Id);
        return (edge is null) || edge.MatchesTaxiway(exitTaxiway) ? exitTaxiway : ContinuationTaxiwayName(edge, exitTaxiway);
    }

    /// <summary>
    /// The committed exit path for validating an <c>HS {runway}</c>: its bar, node path and taxiway instruction; null before one is
    /// committed.
    /// </summary>
    internal (GroundNode Bar, List<GroundNode> Path, string Taxiway)? ExitPathForHoldShort =>
        (_holdShortNode is { } bar) && (_exitPath is { Count: >= 2 } path) && (_exitTaxiway is { } taxiway) ? (bar, path, taxiway) : null;

    /// <summary>
    /// The taxiway a continuation segment past the branch bar is on: a corner arc joining the exit taxiway to another is
    /// named for the other one.
    /// </summary>
    private static string ContinuationTaxiwayName(IGroundEdge edge, string exitTaxiway)
    {
        if (edge is GroundArc { TaxiwayNames.Length: > 1 } arc)
        {
            return arc.TaxiwayNames.FirstOrDefault(name => !string.Equals(name, exitTaxiway, StringComparison.OrdinalIgnoreCase)) ?? edge.TaxiwayName;
        }

        return edge.TaxiwayName;
    }

    /// <summary>
    /// Build directional taxi-route segments along the exit taxiway for a node path of real,
    /// adjacency-connected graph nodes. Returns null if any consecutive pair lacks a connecting edge.
    /// </summary>
    internal static List<TaxiRouteSegment>? BuildRouteSegments(List<GroundNode> path, string taxiwayName)
    {
        var segments = new List<TaxiRouteSegment>(path.Count - 1);
        for (int i = 0; i < path.Count - 1; i++)
        {
            IGroundEdge? edge = FindEdgeBetween(path[i], path[i + 1].Id);
            if (edge is null)
            {
                return null;
            }

            segments.Add(new TaxiRouteSegment { TaxiwayName = taxiwayName, Edge = edge.Directed(path[i], path[i + 1]) });
        }

        return segments;
    }

    private static IGroundEdge? FindEdgeBetween(GroundNode fromNode, int toNodeId)
    {
        foreach (IGroundEdge edge in fromNode.Edges)
        {
            if (edge.OtherNodeId(fromNode.Id) == toNodeId)
            {
                return edge;
            }
        }
        return null;
    }

    /// <summary>The aircraft has left the runway (or a command cleared the exit), so a forced rollout is over.</summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        ctx.Aircraft.Phases?.ForcedRollout = false;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitOnEndTaxiway(ctx.Aircraft.Callsign, endStatus, _exitTaxiway ?? "none");
        }
    }

    /// <summary>
    /// The exit's straight-segment taxi ceiling (kts): <see cref="CategoryPerformance.TaxiSpeed"/>, raised on an expedited exit by
    /// <see cref="CategoryPerformance.GroundExpediteMultiplier"/> as TaxiingPhase raises its own, so an EXP exit still taxis briskly to
    /// the hold-short; a Super/Heavy gets no increase (<see cref="CategoryPerformance.IsSuperOrHeavy"/>).
    /// </summary>
    public static double ExitTaxiCeilingKts(AircraftCategory category, string aircraftType, bool expediting) =>
        CategoryPerformance.TaxiSpeed(category)
        * (expediting ? CategoryPerformance.GroundExpediteMultiplier(CategoryPerformance.IsSuperOrHeavy(aircraftType, category)) : 1.0);

    /// <summary>The refusal of a command this phase does not take.</summary>
    internal const string CommandRefusal = "aircraft is rolling out / exiting the runway; only EL/ER/EXIT, runway HS, CROSS or a new TAXI apply";

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        return cmd switch
        {
            CanonicalCommandType.ExitLeft => CommandAcceptance.Allowed,
            CanonicalCommandType.ExitRight => CommandAcceptance.Allowed,
            CanonicalCommandType.ExitTaxiway => CommandAcceptance.Allowed,
            CanonicalCommandType.HoldShort => CommandAcceptance.Allowed,
            CanonicalCommandType.Taxi or CanonicalCommandType.TaxiAuto or CanonicalCommandType.ReRouteTaxi => CommandAcceptance.ClearsPhase,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.Rejected(CommandRefusal),
        };
    }

    public override PhaseDto ToSnapshot() =>
        new RunwayExitPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = SnapshotRequirements(),
            ExitNodeId = _holdShortNode?.Id,
            ReachedExitNode = _state == ExitState.FollowingExitPath,
            ExitTaxiway = _exitTaxiway,
            RunwayId = _runwayId,
            LastResolvedPreference = (int?)_lastResolvedPreference?.Side,
            LastResolvedPreferenceTaxiway = _lastResolvedPreference?.Taxiway,
            InferredSideValue = (int?)_inferredSide,
            ExitWaypointNodeIds = _exitPath?.Select(n => n.Id).ToList(),
            // Falls back to the restored index, not 0: a snapshot round-tripped before the first tick after a
            // restore has no route yet, and writing 0 there would lose the resume point all over again.
            ExitWaypointIndex = _exitRoute?.CurrentSegmentIndex ?? _restoreSegmentIndex,
            ExitSpeed = _coastSpeed,
            TimeSinceLastLog = _timeSinceLastLog,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            ExitStateValue = (int)_state,
            TurnStarted = _turnStarted,
            TurnOffDecelRate = _turnOffDecelRate,
            BacktrackPending = _backtrackPending,
            BacktrackStarted = _backtrackStarted ? true : null,
            Backtracking = _backtracking,
            VoidedLahsoCrossingRunwayId = _voidedLahsoCrossingRunwayId,
            Vacated = _vacated,
            PullUpReachKts = _pullUpReachKts,
            StopTailInsideLine = _stopTailInsideLine,
            StopHeldShortOfBarNodeId = _stopHeldShortOfBar?.Id,
            Navigator = _navigator?.ToSnapshot() ?? _restoredNavigator,
        };

    /// <summary>
    /// Rebuild a restored exit path from <paramref name="nodeIds"/>, requiring every id to resolve on
    /// <paramref name="layout"/> and every consecutive pair to share an edge. Returns false with a human-readable
    /// <paramref name="failure"/> when the stored chain is no longer drivable on this layout.
    /// </summary>
    private static bool TryRestoreExitPath(List<int> nodeIds, AirportGroundLayout layout, out List<GroundNode> path, out string? failure)
    {
        path = new List<GroundNode>(nodeIds.Count);
        foreach (int id in nodeIds)
        {
            if (!layout.Nodes.TryGetValue(id, out GroundNode? node))
            {
                failure = $"node {id} is not on the current layout";
                return false;
            }

            if ((path.Count > 0) && (FindEdgeBetween(path[^1], id) is null))
            {
                failure = $"nodes {path[^1].Id} and {id} are not joined by an edge";
                return false;
            }

            path.Add(node);
        }

        failure = null;
        return true;
    }

    public static RunwayExitPhase FromSnapshot(RunwayExitPhaseDto dto, AirportGroundLayout? groundLayout)
    {
        var phase = new RunwayExitPhase
        {
            _exitTaxiway = dto.ExitTaxiway,
            _runwayId = dto.RunwayId,
            _runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg),
            _state = (ExitState)dto.ExitStateValue,
            _lastResolvedPreference = dto.LastResolvedPreference.HasValue
                ? new ExitPreference { Side = (ExitSide)dto.LastResolvedPreference.Value, Taxiway = dto.LastResolvedPreferenceTaxiway }
                : null,
            _inferredSide = (ExitSide?)dto.InferredSideValue,
            _coastSpeed = dto.ExitSpeed,
            _timeSinceLastLog = dto.TimeSinceLastLog,
            _turnStarted = dto.TurnStarted,
            _turnOffDecelRate = dto.TurnOffDecelRate,
            _backtrackPending = dto.BacktrackPending,
            _backtrackStarted = dto.BacktrackStarted ?? false,
            _backtracking = dto.Backtracking,
            _voidedLahsoCrossingRunwayId = dto.VoidedLahsoCrossingRunwayId,
            _vacated = dto.Vacated,
            _pullUpReachKts = dto.PullUpReachKts,
            _stopTailInsideLine = dto.StopTailInsideLine ?? false,
            _restoreSegmentIndex = Math.Max(dto.ExitWaypointIndex, 0),
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);

        if (groundLayout is not null)
        {
            if (dto.ExitNodeId.HasValue)
            {
                phase._holdShortNode = groundLayout.Nodes.GetValueOrDefault(dto.ExitNodeId.Value);
            }
            if (dto.StopHeldShortOfBarNodeId is { } heldShortOfBarId)
            {
                phase._stopHeldShortOfBar = groundLayout.Nodes.GetValueOrDefault(heldShortOfBarId);
            }
            if (dto.ExitWaypointNodeIds is not null)
            {
                if (TryRestoreExitPath(dto.ExitWaypointNodeIds, groundLayout, out List<GroundNode> path, out string? failure))
                {
                    if (path.Count > 0)
                    {
                        phase._exitPath = path;
                    }
                }
                else
                {
                    // Node ids are assigned when the layout is built, so a snapshot taken against an older build can name
                    // nodes that have moved or vanished, or nodes no longer joined by an edge. A path is only usable when
                    // every id resolves and every consecutive pair shares an edge; otherwise leave it unset so the first
                    // tick's rebuild fails and takes the centerline fallback, rather than following a truncated or broken
                    // chain that the old drop-missing-and-keep-the-rest rebuild would have accepted.
                    phase._restorePathRejectedReason = failure;
                }
            }
            // Held for the first tick's route rebuild (StartExitNavigation), which needs the live layout and pose.
            phase._restoredNavigator = dto.Navigator;
        }

        return phase;
    }
}

internal static partial class RunwayExitPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: inferred exit side for {Rwy} = {Side}")]
    internal static partial void ExitInferredExitSideFor(this ILogger logger, string callsign, string? rwy, string side);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: no taxi graph, rolling out to a stop on the runway")]
    internal static partial void ExitNoTaxiGraphRollingOut(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: rwy {Rwy}, hdg={Hdg:F0}, holdShort={HS}")]
    internal static partial void ExitRwyHdgHoldShort(this ILogger logger, string callsign, string rwy, double hdg, string hS);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Exit] {Callsign}: committed exit {Twy} turns off past the LAHSO stop limit, falling back to the search"
    )]
    internal static partial void ExitCommittedExitTurnsOffPast(this ILogger logger, string callsign, string twy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: using committed exit {Twy}, path=[{Path}]")]
    internal static partial void ExitUsingCommittedExitPath(this ILogger logger, string callsign, string twy, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: committed exit {Twy} is now occupied, falling back to analog search")]
    internal static partial void ExitCommittedExitIsNowOccupied(this ILogger logger, string callsign, string twy);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Exit] {Callsign}: exit route could not be rebuilt after a restore (stored path {Path}); dropping the "
            + "restored navigator toward node {NodeId} and falling back to the centerline"
    )]
    internal static partial void ExitExitRouteCouldNotBe(this ILogger logger, string callsign, string path, int nodeId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Exit] {Callsign}: restored exit path rejected — {Reason}; falling back to the centerline")]
    internal static partial void ExitRestoredExitPathRejectedFalling(this ILogger logger, string callsign, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: stopped short of the LAHSO hold-short point with no exit before it")]
    internal static partial void ExitStoppedShortOfTheLAHSO(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Trace, Message = "[Exit] {Callsign}: rolling, gs={Gs:F1}kts, hdg={Hdg:F0}")]
    internal static partial void ExitRollingGsKtsHdg(this ILogger logger, string callsign, double gs, double hdg);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Exit] {Callsign}: no exit available, planning a stop at {StopFt:F0} ft along ({Datum}), {DistFt:F0} ft ahead at {Gs:F0} kts"
    )]
    internal static partial void ExitNoExitAvailablePlanningA(
        this ILogger logger,
        string callsign,
        double stopFt,
        string datum,
        double distFt,
        double gs
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Exit] {Callsign}: runway excursion: max-effort braking cannot stop on the pavement, {AlongFt:F0} ft along at {Gs:F0} kts"
    )]
    internal static partial void ExitRunwayExcursionMaxEffortBraking(this ILogger logger, string callsign, double alongFt, double gs);

    [LoggerMessage(Level = LogLevel.Information, Message = "[Exit] {Callsign}: no exit ahead; the stored taxi route is dropped")]
    internal static partial void ExitNoExitAheadTheStored(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Information, Message = "[Exit] {Callsign}: {Verb} on runway {Rwy} with {Reason}, requesting back-taxi to {Twy}")]
    internal static partial void ExitOnRunwayWithRequestingBack(
        this ILogger logger,
        string callsign,
        string verb,
        string rwy,
        string reason,
        string twy
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Exit] {Callsign}: stopped on runway {Rwy} with no exit ahead — backtracking to exit {Twy}"
    )]
    internal static partial void ExitStoppedOnRunwayWithNo(this ILogger logger, string callsign, string? rwy, string twy);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Exit] {Callsign}: stopped on runway {Rwy} with no exit ahead or behind")]
    internal static partial void ExitStoppedOnRunwayWithNo2(this ILogger logger, string callsign, string? rwy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: {Twy} is only off the instructed side, exiting at {Actual}")]
    internal static partial void ExitIsOnlyOffTheInstructed(this ILogger logger, string callsign, string twy, string? actual);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: preferred exit {Twy} not ahead, relaxed to {Actual}")]
    internal static partial void ExitPreferredExitNotAheadRelaxed(this ILogger logger, string callsign, string twy, string actual);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: found exit {Twy}, angle={Angle:F0}°, path=[{Path}]")]
    internal static partial void ExitFoundExitAnglePath(this ILogger logger, string callsign, string twy, double angle, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: late exit change not honored — {Reason}")]
    internal static partial void ExitLateExitChangeNotHonored(this ILogger logger, string callsign, string? reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: re-targeting from {Old} to {New} before the turn-off")]
    internal static partial void ExitReTargetingFromToBefore(this ILogger logger, string callsign, string? old, string @new);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Exit] {Callsign}: cannot build exit route")]
    internal static partial void ExitCannotBuildExitRoute(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Exit] {Callsign}: no edge between nodes {From} and {To}")]
    internal static partial void ExitNoEdgeBetweenNodesAnd(this ILogger logger, string callsign, int from, int to);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Exit] {Callsign}: following exit path, {SegCount} segments on {Twy}, maxSpeed={Speed:F0}kts, pull-up reach {Reach}, "
            + "path=[virtual→{Path}]"
    )]
    internal static partial void ExitFollowingExitPathSegmentsOn(
        this ILogger logger,
        string callsign,
        int segCount,
        string twy,
        double speed,
        double? reach,
        string path
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: automatic pull-up turned off mid-exit; stopping past the bar instead")]
    internal static partial void ExitAutomaticPullUpTurnedOff(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: no room to pull up to {Rwy} at speed ({Room:F0} ft); stopping first")]
    internal static partial void ExitNoRoomToPullUp(this ILogger logger, string callsign, string rwy, double room);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Exit] {Callsign}: pull-up to the parallel runway could not start at the hand-off; stopping at the exit instead"
    )]
    internal static partial void ExitPullUpToTheParallel(this ILogger logger, string callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Exit] {Callsign}: tail past {Rwy}'s holding position marking on {Twy} at {Gs:F1} kts, runway vacated"
    )]
    internal static partial void ExitTailPastSHoldingPosition(this ILogger logger, string callsign, string? rwy, string? twy, double gs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: exit complete on {Twy}, rolling on into the stored taxi route")]
    internal static partial void ExitExitCompleteOnRollingOn(this ILogger logger, string callsign, string? twy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: exit complete on {Twy}, holding at ({Lat:F6},{Lon:F6}), hdg={Hdg:F0}")]
    internal static partial void ExitExitCompleteOnHoldingAt(this ILogger logger, string callsign, string? twy, double lat, double lon, double hdg);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Exit] {Callsign}: auto pull-up between parallels — {Land} exit → hold short {Parallel} via {Twy} at {Gs:F1} kts, route=[{Path}]"
    )]
    internal static partial void ExitAutoPullUpBetweenParallels(
        this ILogger logger,
        string callsign,
        string land,
        string parallel,
        string twy,
        double gs,
        string path
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Exit] {Callsign}: could not build parallel-crossing route, holding after exit instead")]
    internal static partial void ExitCouldNotBuildParallelCrossing(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: pre-cleared to cross {Rwy}; bar #{Bar} cleared on the route")]
    internal static partial void ExitPreClearedToCrossBar(this ILogger logger, string callsign, string rwy, int bar);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: pre-cleared crossing of {Rwy} dropped, exit {Twy}")]
    internal static partial void ExitPreClearedCrossingOfDropped(this ILogger logger, string callsign, string rwy, string? twy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: nose at {Rwy}'s bar #{Bar} on {Twy}, pre-cleared: crossing")]
    internal static partial void ExitNoseAtSBarOn(this ILogger logger, string callsign, string rwy, int bar, string twy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Exit] {Callsign}: OnEnd ({Status}), taxiway={Twy}")]
    internal static partial void ExitOnEndTaxiway(this ILogger logger, string callsign, PhaseStatus status, string twy);
}
