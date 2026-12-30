using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Line-up-and-wait phase. Drives the aircraft from its current hold-short
/// or taxiway pose onto the runway centerline, aligned with runway heading,
/// ready for takeoff roll. Two maneuver shapes are supported:
///
/// <list type="bullet">
///   <item><b>Aligned</b>: optional straight nose-out → closed-form fillet
///         arc → rollout straight. Used for normal hold-short geometries
///         (perpendicular or near-perpendicular hold-shorts) where a
///         standard-radius arc fits the available cross-track distance and
///         doesn't consume excessive along-runway length.</item>
///   <item><b>Pivot</b>: slow tight turn to perpendicular-toward-centerline
///         → perpendicular straight → slow tight turn to runway heading →
///         rollout. Used when the aircraft arrives at the runway boundary
///         with a shallow heading relative to the runway (issue #142:
///         UAL859 at SFO 01R with heading 22° right of runway heading and
///         324 ft left of centerline would have wasted 1861 ft of runway
///         on a straight path).</item>
/// </list>
///
/// <para>
/// The decision between aligned and pivot is made once at <see cref="OnStart"/>
/// via <see cref="LineUpGeometry.Compute"/> and drives the state machine
/// thereafter. A pose with aircraft past the arc entry, heading diverging
/// from centerline, or runway already behind produces a
/// <see cref="LineUpPathKind.Fault"/> plan; the phase enters <see cref="State.Faulted"/>
/// and remains stopped (<c>TickFaulted</c> returns false) until user
/// intervention via TAXI or CANCEL CLEARANCE.
/// </para>
///
/// <para>
/// During arc playback (both the aligned arc and pivot tight turns) the
/// phase writes position and heading directly from the arc integrator —
/// invariant I2 of the Design D lineup spec: the aircraft's pose cannot
/// drift off the circle and the tangent cannot drift from the radial by
/// construction, eliminating any risk of a "bearing-to-stop-node"
/// feedback-saturation failure during off-axis entries.
/// </para>
/// </summary>
public sealed partial class LineUpPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("LineUpPhase");

    /// <summary>
    /// Observable state of the lineup state machine. Public so tests can
    /// assert the exact sequence of transitions without inspecting internals.
    /// </summary>
    public enum State
    {
        /// <summary>Before <see cref="OnStart"/> has built a plan.</summary>
        Setup,

        /// <summary>
        /// Graph path: follow the real taxiway edges to the runway edge and curve
        /// onto the centerline via the baked junction fillet arc, played back by a
        /// <see cref="GroundNavigator"/>. Preferred over the synthetic pivot when a
        /// departure-aligned onto-runway arc route resolves (issue #239).
        /// </summary>
        GraphTaxi,

        /// <summary>Aligned path: straight roll toward the arc entry tangent point.</summary>
        NoseOut,

        /// <summary>Aligned path: closed-form fillet-arc playback onto centerline.</summary>
        Arc,

        /// <summary>Pivot path: slow tight turn from aircraft heading to perpendicular-toward-centerline.</summary>
        PivotTurn1,

        /// <summary>Pivot path: straight roll perpendicular to runway until on centerline minus turn radius.</summary>
        PivotStraight,

        /// <summary>Pivot path: slow tight turn from perpendicular to runway heading, ending on centerline.</summary>
        PivotTurn2,

        /// <summary>Straight roll along runway heading to the stop point (shared by both paths).</summary>
        Rollout,

        /// <summary>Braking to zero at the stop point (LUAW only).</summary>
        Stop,

        /// <summary>Terminal: geometry could not be resolved; aircraft remains stopped.</summary>
        Faulted,
    }

    /// <summary>Ground-speed threshold (kts) at which arc playback is allowed to advance. I7: no pivot-in-place.</summary>
    private const double ArcSpeedFloorKts = 0.1;

    /// <summary>
    /// Along-track-remaining threshold (ft) at which a straight segment transitions to its
    /// successor. Compared against the signed distance to the target along the segment bearing
    /// so a single-step overshoot (negative remaining) still triggers the transition.
    /// </summary>
    private const double StraightArrivalFt = 3.0;

    /// <summary>Distance-to-stop threshold (ft) at which Rollout transitions to Stop.</summary>
    private const double RolloutArrivalFt = 2.0;

    /// <summary>Ground-speed threshold (kts) below which Stop declares the phase complete.</summary>
    private const double StopSpeedFloorKts = 0.5;

    /// <summary>
    /// Minimum indicated airspeed (kts) at which a mid-phase upgrade to rolling
    /// mode is accepted via <see cref="TryUpgradeToRolling"/>. Below this speed
    /// a real pilot is ~2 seconds from a full stop at normal taxi decel and
    /// has already committed to the stop; forcing a re-acceleration would feel
    /// jerky and unrealistic. Let the stop complete naturally instead.
    /// </summary>
    internal const double RollingUpgradeMinSpeedKts = 5.0;

    /// <summary>
    /// Fraction of the rollout length past which a mid-phase upgrade is
    /// rejected even if the aircraft is above the speed threshold.
    /// </summary>
    private const double RollingUpgradeMaxRolloutFraction = 0.7;

    /// <summary>Current state machine position. Public-get for observability.</summary>
    public State CurrentState { get; private set; } = State.Setup;

    /// <summary>
    /// The plan computed at <see cref="OnStart"/>. Null until then and for
    /// <see cref="State.Faulted"/> where the plan could not be built.
    /// </summary>
    public LineUpPathPlan? PathPlan { get; private set; }

    /// <summary>
    /// Forward-speed cap of the active lineup maneuver (kts): the graph-taxi
    /// navigator's max speed for a graph route (<see cref="State.GraphTaxi"/>), or
    /// the plan arc speed for the synthetic aligned/pivot paths. Used to bound the
    /// rolling-takeoff handoff speed. 0 before <see cref="OnStart"/>.
    /// </summary>
    public double ManeuverSpeedKts => _navigator?.MaxSpeedKts ?? PathPlan?.ArcSpeedKts ?? 0.0;

    /// <summary>
    /// True when the graph-taxi navigator's last tick played a curve primitive (the junction fillet arc onto the
    /// centerline) rather than a straight. Read from <see cref="GroundNavigator.LastTickDiag"/>; false in the
    /// synthetic aligned/pivot states, which have no navigator.
    /// </summary>
    internal bool IsNavigatorOnCurve => _navigator?.LastTickDiag?.OnArc == true;

    /// <summary>
    /// Rolling takeoff mode. When true, <see cref="State.Rollout"/> holds
    /// speed at the plan's cruise speed instead of braking to zero, and the
    /// phase completes at the stop point for handoff to <see cref="TakeoffPhase"/>.
    /// Derived at <see cref="OnStart"/> from the phase list shape (next pending
    /// phase is TakeoffPhase ⇒ rolling) and mutable mid-phase via
    /// <see cref="TryUpgradeToRolling"/> (upgrade) or
    /// <see cref="DepartureClearanceHandler.TryCancelTakeoff"/> (revert via CTOC).
    /// </summary>
    public bool RollingMode { get; internal set; }

    /// <summary>
    /// Hold-in-position freeze. Set either by <see cref="DepartureClearanceHandler.TryCancelTakeoff"/>
    /// (CTOC, per 7110.65 §3-9-11 — cancelling a takeoff clearance means hold position) or by a
    /// HOLD command issued mid-line-up (<see cref="GroundCommandHandler.TryHoldPosition"/>). When
    /// true the aircraft stops at its current position and holds — it does not continue onto the
    /// runway centerline and does not complete the phase. Cleared when a fresh takeoff clearance
    /// re-clears the aircraft (<see cref="DepartureClearanceHandler.SatisfyUpcomingTakeoffClearance"/>)
    /// or a re-issued LUAW lifts the hold. RES does not clear it.
    /// </summary>
    public bool HoldPosition { get; internal set; }

    /// <summary>Working copy of the arc/slow-turn playback state. Valid during Arc, PivotTurn1, PivotTurn2.</summary>
    private LineUpArcPlayback _arcState;

    /// <summary>Graph-taxi (ArcFollow) route + navigator. Non-null only in <see cref="State.GraphTaxi"/>.</summary>
    private TaxiRoute? _lineUpRoute;
    private GroundNavigator? _navigator;

    /// <summary>
    /// The graph route's rolling speed floor (<see cref="LineUpArcFollowPlan.FlowSpeedKts"/>), kept so a
    /// mid-phase upgrade to rolling raises the navigator's floor to the same speed the plan would have
    /// started it at. 0 until a graph route is planned.
    /// </summary>
    private double _graphFlowSpeedKts;

    /// <summary>Departure runway heading captured at <see cref="OnStart"/> for the graph-taxi completion.</summary>
    private double _runwayHeadingDeg;

    /// <summary>Target forward-speed cap for the active arc. Varies by state (aligned arc vs slow turn).</summary>
    private double _arcTargetSpeedKts;

    /// <summary>True once the Faulted state has logged its warning — prevents log spam.</summary>
    private bool _faultLogged;

    /// <summary>
    /// Set by <see cref="FromSnapshot"/> on an instance that came back mid-maneuver, cleared by the first
    /// <see cref="OnTick"/> once <see cref="RebuildAfterRestore"/> has rebuilt it. The plan, the graph route and the
    /// navigator are live objects, and <see cref="PhaseRunner"/> only calls <see cref="OnStart"/> on a Pending phase,
    /// so a restored Active phase has to rebuild itself on its own first tick, the way
    /// <see cref="CrossingRunwayPhase"/> rebuilds its route slice from the restored taxi route.
    /// </summary>
    private bool _needsRestoreRebuild;

    /// <summary>
    /// The pose the current maneuver was planned from (<see cref="TryPlanFromCurrentPose"/>). Planning is a function of
    /// this pose, the runway, the category and the layout, so a restore plans the same maneuver again from it. Null
    /// before a plan and for the rollout <see cref="ResumeOnAlignedRollout"/> builds, which is not planned from a pose.
    /// </summary>
    private (LatLon Position, TrueHeading Heading)? _planStartPose;

    /// <summary>
    /// The maneuver a restored instance came back with, held until <see cref="RebuildAfterRestore"/> resumes it on the first
    /// tick (held or not), and written back by a snapshot taken before then.
    /// </summary>
    private SavedManeuver? _restoredManeuver;

    /// <summary>
    /// What a snapshot carries of the maneuver under way: the state, the pose it was planned from, and the arc playback
    /// (arc states) or the graph-taxi navigator and route segment (<see cref="State.GraphTaxi"/>).
    /// </summary>
    private sealed record SavedManeuver(
        State State,
        LatLon StartPosition,
        TrueHeading StartHeading,
        LineUpArcPlaybackDto? Arc,
        double? ArcTargetSpeedKts,
        GroundNavigatorDto? Navigator,
        int? RouteSegmentIndex
    );

    public override string Name => "LiningUp";
    public override bool ManagesSpeed => true;

    public override void OnStart(PhaseContext ctx)
    {
        // Derive rolling-takeoff mode from the phase list shape. Next pending
        // phase is TakeoffPhase/HelicopterTakeoffPhase ⇒ rolling (CTO was
        // in hand at insertion time and the LUAW phase was omitted).
        RollingMode = DetectRollingModeFromPhaseList(ctx);
        _needsRestoreRebuild = false;
        ctx.Aircraft.IsOnGround = true;
        NoteTheBarItLeaves(ctx.Aircraft);

        if (TryResolveRunway(ctx, out RunwayInfo? rwy))
        {
            PlanFromCurrentPose(ctx, rwy);
        }
    }

    /// <summary>
    /// Notes the hold line the line-up starts from (<see cref="AircraftGroundOps.RunwayEntryBarNodeId"/>): the one held at, or, for a taxi or a
    /// crossing that goes on without a stop, the one its stored clearance applied at. A line-up from the runway itself follows neither.
    /// </summary>
    private static void NoteTheBarItLeaves(AircraftState aircraft)
    {
        int? bar = (aircraft.Phases is { CurrentIndex: > 0 } phases ? phases.Phases[phases.CurrentIndex - 1] : null) switch
        {
            HoldingShortPhase hold => hold.HoldShort.NodeId,
            TaxiingPhase or CrossingRunwayPhase => aircraft.Ground.AssignedTaxiRoute is { } route
                ? DepartureClearanceHandler.DepartureHoldShort(route)?.NodeId
                : null,
            _ => null,
        };
        aircraft.Ground.RunwayEntryBarNodeId = bar ?? aircraft.Ground.RunwayEntryBarNodeId;
    }

    /// <summary>
    /// The runway this phase lines up on, plus the layout its maneuver needs. For cross-runway closed traffic
    /// that is the DEPARTURE runway, not the pattern runway carried in AssignedRunway/ctx.Runway. Faults with the
    /// reason and returns false when either is missing — the only "null layout" case supported is an aircraft
    /// spawned directly on a runway or in the air, which never reaches this phase through the ground pipeline.
    /// </summary>
    private bool TryResolveRunway(PhaseContext ctx, [NotNullWhen(true)] out RunwayInfo? rwy)
    {
        rwy = ctx.Aircraft.Phases?.DepartureRunway ?? ctx.Runway;

        if (rwy is null)
        {
            Fault(ctx, "ctx.Runway is null");
            return false;
        }

        if (ctx.GroundLayout is null)
        {
            Fault(ctx, "ctx.GroundLayout is null (LineUpPhase requires an airport ground layout)");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Build the maneuver for the aircraft's current pose and fault when the geometry declines it — what a phase
    /// starting normally wants, since a pose with no flyable line-up is a bad pose.
    /// </summary>
    private void PlanFromCurrentPose(PhaseContext ctx, RunwayInfo rwy)
    {
        if (!TryPlanFromCurrentPose(ctx, rwy, out string declineReason))
        {
            Fault(ctx, declineReason);
        }
    }

    /// <summary>
    /// Build the maneuver for the aircraft's current pose: the taxiway-graph route when one resolves, else the
    /// synthetic aligned/pivot plan from <see cref="LineUpGeometry.Compute"/>. Returns false with
    /// <paramref name="declineReason"/> set when the geometry has no maneuver for the pose, leaving the caller to
    /// decide what that means — a fault when the phase is starting, a rollout when it is resuming after a restore.
    /// Deliberately leaves <see cref="RollingMode"/> alone: the two callers source it differently (phase list vs
    /// snapshot).
    /// </summary>
    private bool TryPlanFromCurrentPose(PhaseContext ctx, RunwayInfo rwy, out string declineReason)
    {
        declineReason = "";
        _runwayHeadingDeg = rwy.TrueHeading.Degrees;
        _planStartPose = (ctx.Aircraft.Position, ctx.Aircraft.TrueHeading);

        // Preferred path: follow the real taxiway to the runway edge and curve onto
        // the centerline via the baked junction fillet arc (issue #239). Falls
        // through to the synthetic pivot below when no departure-aligned onto-runway
        // arc route resolves (parallel-taxiway / shallow-angle poses, or a missing
        // junction arc).
        LineUpPathChoice choice = LineUpPath.Choose(
            new LineUpPathInputs(ctx.GroundLayout!, ctx.Aircraft.Position, ctx.Aircraft.TrueHeading, rwy, ctx.Category, ctx.Aircraft.AircraftType)
        );
        LogPlanChosen(rwy, choice);
        if (choice.Graph is { } graph)
        {
            StartGraphTaxi(ctx, rwy, graph);
            return true;
        }

        LineUpPathPlan plan = choice.Synthetic!;
        PathPlan = plan;

        if (plan.Kind == LineUpPathKind.Fault)
        {
            declineReason = plan.FaultReason ?? "unknown";
            return false;
        }

        // Seed initial targets. The per-state tick methods overwrite these
        // each tick; the values here apply only until the first OnTick.
        ctx.Targets.TargetTrueHeading = new TrueHeading(plan.RunwayHeadingDeg);
        ctx.Targets.TargetSpeed = plan.ArcSpeedKts;

        if (plan.Kind == LineUpPathKind.Aligned)
        {
            if (plan.IsAlreadyAligned)
            {
                CurrentState = State.Rollout;
                LogAlreadyAligned(ctx);
            }
            else if (plan.NoseOutLengthFt < StraightArrivalFt)
            {
                EnterAlignedArc(plan);
                LogZeroNoseOut(ctx);
            }
            else
            {
                CurrentState = State.NoseOut;
                ctx.Targets.TargetTrueHeading = new TrueHeading(plan.NoseOutBearingDeg);
                LogAlignedNoseOut(ctx, plan);
            }
        }
        else // Pivot
        {
            EnterPivotTurn1(plan);
            LogPivotTurn1(ctx, plan);
        }

        return true;
    }

    /// <summary>Logs at Debug that the aircraft is already aligned and enters the rollout directly.</summary>
    private static void LogAlreadyAligned(PhaseContext ctx) => Log.LineUpAlreadyAlignedEnteringRolloutDirectly(ctx.Aircraft.Callsign);

    /// <summary>Logs at Debug that the aligned path has no nose-out and enters the arc directly.</summary>
    private static void LogZeroNoseOut(PhaseContext ctx) => Log.LineUpZeroNoseOutEnteringArc(ctx.Aircraft.Callsign);

    /// <summary>Logs at Debug that the aligned path starts with its nose-out straight.</summary>
    private static void LogAlignedNoseOut(PhaseContext ctx, LineUpPathPlan plan) =>
        Log.LineUpAlignedPathNoseOutLenFt(ctx.Aircraft.Callsign, plan.NoseOutLengthFt, plan.ArcSpeedKts, plan.TurnAngleDeg);

    /// <summary>Logs at Debug that the pivot path starts with its first turn.</summary>
    private static void LogPivotTurn1(PhaseContext ctx, LineUpPathPlan plan) =>
        Log.LineUpPivotPathPivotTurn1TurnStraight(ctx.Aircraft.Callsign, plan.TurnAngleDeg, plan.PivotStraightLengthFt);

    /// <summary>
    /// Line up along <paramref name="plan"/>, the real taxiway onto the runway (taxiway edges → junction fillet arc → centerline node), driven
    /// through a <see cref="GroundNavigator"/> in <see cref="State.GraphTaxi"/>.
    /// </summary>
    private void StartGraphTaxi(PhaseContext ctx, RunwayInfo rwy, LineUpArcFollowPlan plan)
    {
        double maxSpeed = ctx.Aircraft.Ground.IsExpeditingLineup ? plan.MaxSpeedKts * LineUpExpediteMultiplier(ctx) : plan.MaxSpeedKts;
        StartGraphRoute(ctx, plan, segmentIndex: 0, new GroundNavigator(), maxSpeed);
        ctx.Targets.TargetSpeed = maxSpeed;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LineUpGraphTaxiLineupOntoSegments(
                ctx.Aircraft.Callsign,
                rwy.Designator,
                plan.Route.Segments.Count,
                plan.CenterlineNode.Id,
                maxSpeed,
                RollingMode
            );
        }
    }

    /// <summary>
    /// Fly <paramref name="plan"/>'s graph route with <paramref name="navigator"/>, from route segment
    /// <paramref name="segmentIndex"/>, in <see cref="State.GraphTaxi"/>, capped at <paramref name="maxSpeedKts"/>. A
    /// navigator restored from a snapshot resumes the primitive it was playing when its segment is set up here.
    /// </summary>
    private void StartGraphRoute(PhaseContext ctx, LineUpArcFollowPlan plan, int segmentIndex, GroundNavigator navigator, double maxSpeedKts)
    {
        _lineUpRoute = plan.Route;
        _lineUpRoute.CurrentSegmentIndex = segmentIndex;

        _navigator = navigator;
        _navigator.MaxSpeedKts = maxSpeedKts;
        _graphFlowSpeedKts = plan.FlowSpeedKts;

        // Rolling takeoff (CTO in hand): keep a speed floor so the aircraft flows
        // through the lineup onto the centerline without braking to a stop, then
        // hands off to TakeoffPhase at taxi speed — matching the synthetic rolling
        // rollout. The floor is the plan's flow speed, not its cap: the cap governs
        // the straight taxiway run, while the floor is the speed the taxi handed the
        // aircraft over at and the fillet arc is comfortably flown at. LUAW leaves
        // the floor at 0 so the navigator brakes to a stop on the centerline rollout
        // straight.
        if (RollingMode)
        {
            _navigator.MinSpeedKts = plan.FlowSpeedKts;
        }

        _navigator.SetupSegment(_lineUpRoute, ctx, _ => true);

        CurrentState = State.GraphTaxi;
    }

    private bool TickGraphTaxi(PhaseContext ctx)
    {
        if (_lineUpRoute is null || _navigator is null)
        {
            Fault(ctx, "graph-taxi state with no route/navigator");
            return false;
        }

        // Not "isLastSegment" braking-wise until the final rollout straight — the
        // fillet arc must complete carrying speed rather than braking to a stop
        // mid-arc.
        bool isLastSegment = _lineUpRoute.CurrentSegmentIndex + 1 >= _lineUpRoute.Segments.Count;
        NavigatorResult result = _navigator.Tick(ctx, isLastSegment, _ => true);

        if (result == NavigatorResult.ArrivedAtNode)
        {
            if (HoldPosition)
            {
                // Held at the node: leave the segment index alone. Advancing it would set up the next
                // primitive and the next held tick would re-tick this one at t = 1 and advance again. The
                // aircraft is at the node and already braking, so clean up the residual and leave the
                // arrival to the first un-held tick, where the primitive reports it again and the normal
                // advance runs. A held line-up can never complete into TakeoffPhase this way.
                ctx.Aircraft.IndicatedAirspeed = 0;
                return false;
            }

            _lineUpRoute.CurrentSegmentIndex += 1;

            // Rolling clearance: hand off at the fillet exit, where the aircraft has just arrived on the
            // centerline node aligned with the runway and still rolling. In a real rolling takeoff the
            // throttle comes up as the aircraft straightens out of the turn, so the virtual rollout
            // straight past the arc exit IS the first stretch of the takeoff roll, not taxi to be flown
            // before it. The route still carries that segment, and always will: a CTOC arriving mid-phase
            // reverts RollingMode, and the brake-to-stop it then owes needs a straight to make it on —
            // braking to a stop on the fillet arc itself would deadlock the closed-form arc playback,
            // which cannot advance below the arc speed floor.
            if (RollingMode && (_lineUpRoute.CurrentSegmentIndex == _lineUpRoute.Segments.Count - 1))
            {
                ctx.Targets.TargetTrueHeading = new TrueHeading(_runwayHeadingDeg);
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.LineUpGraphTaxiLineupCompleteAt(ctx.Aircraft.Callsign, ctx.Aircraft.GroundSpeed);
                }
                return true;
            }

            if (_lineUpRoute.IsComplete)
            {
                // On the centerline, aligned with the runway heading. LUAW arrives
                // stopped; rolling arrives at taxi speed for TakeoffPhase to pick up.
                ctx.Targets.TargetTrueHeading = new TrueHeading(_runwayHeadingDeg);
                if (!RollingMode)
                {
                    ctx.Aircraft.IndicatedAirspeed = 0;
                    ctx.Targets.TargetSpeed = 0;
                }
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.LineUpGraphTaxiLineupCompleteRolling(ctx.Aircraft.Callsign, RollingMode, ctx.Aircraft.GroundSpeed);
                }
                return true;
            }

            _navigator.SetupSegment(_lineUpRoute, ctx, _ => true);
        }

        return false;
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Restored mid-maneuver: rebuild before the state machine runs.
        if (_needsRestoreRebuild && TryRebuildEndsTick(ctx, out bool rebuiltComplete))
        {
            return rebuiltComplete;
        }

        bool complete = TickCurrentState(ctx);

        // CTOC/HOLD mid-line-up: hold position where we are, and stay in the phase until a fresh takeoff
        // clearance or a re-issued LUAW clears HoldPosition. The state machine still ran: closed-form playback
        // (the graph navigator's fillet, the synthetic arc integrator) writes the pose from a progress scalar,
        // so a steering tick skipped while physics keeps rolling the aircraft leaves that scalar behind the
        // aircraft and the first un-held tick writes it backwards. Pinning the published speed is what stops
        // the aircraft; suppressing the completion is what keeps it in the phase — the terminal states are
        // re-entrant, so the completion they report here fires again on the first un-held tick.
        if (HoldPosition)
        {
            ctx.Targets.TargetSpeed = 0;
            return false;
        }

        return complete;
    }

    /// <summary>
    /// The first tick of a restored instance: rebuild the maneuver, and return true when that ends the tick, with
    /// <paramref name="complete"/> as the tick's result; false lets the state machine run on the rebuilt maneuver.
    ///
    /// <para>
    /// A saved maneuver is resumed even while the phase is held: the original kept running its steering tick while it
    /// braked (closed-form playback writes the pose from a progress scalar, see <see cref="OnTick"/>), so the restored
    /// instance has to as well, or physics rolls it straight while held and the release resumes the saved progress from
    /// behind the aircraft. Without a saved maneuver the rebuild plans from the aircraft's pose, which is still moving
    /// while it brakes, so it waits for the release and holding is all the tick does. A rebuild that would complete the
    /// phase while held waits for the release the same way: a held line-up never completes.
    /// </para>
    /// </summary>
    private bool TryRebuildEndsTick(PhaseContext ctx, out bool complete)
    {
        complete = false;
        if (HoldPosition && (_restoredManeuver is null))
        {
            ctx.Targets.TargetSpeed = 0;
            return true;
        }

        if (!RebuildAfterRestore(ctx))
        {
            return false;
        }

        if (HoldPosition)
        {
            _needsRestoreRebuild = true;
            ctx.Targets.TargetSpeed = 0;
            return true;
        }

        complete = true;
        return true;
    }

    /// <summary>
    /// Run the state machine for the state the phase is in. Speed pinning and completion suppression while
    /// <see cref="HoldPosition"/> is set belong to <see cref="OnTick"/>, which wraps this.
    /// </summary>
    private bool TickCurrentState(PhaseContext ctx)
    {
        if (CurrentState == State.GraphTaxi)
        {
            return TickGraphTaxi(ctx);
        }

        if (PathPlan is null)
        {
            return TickFaulted(ctx);
        }

        return CurrentState switch
        {
            State.NoseOut => TickStraight(
                ctx,
                PathPlan,
                PathPlan.NoseOutBearingDeg,
                PathPlan.NoseOutToLat,
                PathPlan.NoseOutToLon,
                CategoryPerformance.TaxiSpeed(PathPlan.Category),
                brakeToSpeedKts: PathPlan.ArcSpeedKts,
                onArrive: PathPlan.InitialArcState is null ? State.Rollout : State.Arc
            ),
            State.Arc => TickArcPlayback(ctx, onComplete: State.Rollout),
            State.PivotTurn1 => TickArcPlayback(ctx, onComplete: State.PivotStraight),
            State.PivotStraight => TickStraight(
                ctx,
                PathPlan,
                PathPlan.PivotStraightBearingDeg,
                PathPlan.PivotStraightToLat,
                PathPlan.PivotStraightToLon,
                CategoryPerformance.TaxiCornerSpeed(PathPlan.Category),
                brakeToSpeedKts: null,
                onArrive: State.PivotTurn2
            ),
            State.PivotTurn2 => TickArcPlayback(ctx, onComplete: State.Rollout),
            State.Rollout => TickRollout(ctx, PathPlan),
            State.Stop => TickStop(ctx, PathPlan),
            State.Faulted => TickFaulted(ctx),
            _ => TickFaulted(ctx),
        };
    }

    private void EnterAlignedArc(LineUpPathPlan plan)
    {
        _arcState = plan.InitialArcState!.Value;
        _arcTargetSpeedKts = plan.ArcSpeedKts;
        CurrentState = State.Arc;
    }

    private void EnterPivotTurn1(LineUpPathPlan plan)
    {
        _arcState = LineUpArcPlayback.Of(plan.PivotTurn1!);
        _arcTargetSpeedKts = plan.PivotTurn1!.MaxSpeedKts;
        CurrentState = State.PivotTurn1;
    }

    private void EnterPivotTurn2(LineUpPathPlan plan)
    {
        _arcState = LineUpArcPlayback.Of(plan.PivotTurn2!);
        _arcTargetSpeedKts = plan.PivotTurn2!.MaxSpeedKts;
        CurrentState = State.PivotTurn2;
    }

    /// <summary>
    /// Fly one straight segment of the synthetic plan at <paramref name="targetSpeedKts"/>. When
    /// <paramref name="brakeToSpeedKts"/> is given, the straight is also held under the kinematic brake curve
    /// that arrives at that speed at the far end, so the segment cruises at taxi pace and only slows for what
    /// follows it; pass null for a segment whose target speed is already the speed its end must be flown at.
    /// </summary>
    private bool TickStraight(
        PhaseContext ctx,
        LineUpPathPlan plan,
        double bearingDeg,
        double toLat,
        double toLon,
        double targetSpeedKts,
        double? brakeToSpeedKts,
        State onArrive
    )
    {
        ctx.Targets.TargetTrueHeading = new TrueHeading(bearingDeg);

        // Along-track distance remaining to the target, measured along the segment
        // bearing. Positive = target still ahead; negative = aircraft has driven
        // past it. We arrive when this drops to/below the tolerance — which catches
        // an *overshoot* (negative remaining) as well as a clean arrival. A pure
        // straight-line distance check cannot: a corner-speed segment steps
        // ~6 ft per 0.25 s sub-tick, wider than the ±3 ft window, so the target
        // can fall in the blind gap between two samples and the aircraft drives
        // off the runway forever (OAK 30 LUAW/CTO drove into the bay).
        double alongRemainingFt =
            GeoMath.AlongTrackDistanceNm(toLat, toLon, ctx.Aircraft.Position.Lat, ctx.Aircraft.Position.Lon, new TrueHeading(bearingDeg))
            * GeoMath.FeetPerNm;

        // Kinematic brake curve v = sqrt(v_end² + 2·a·d), the same one the LUAW rollout uses: the fastest
        // profile that still crosses the far end of the segment at the speed the next segment needs. Evaluated
        // before the arrival test so the tick that arrives still publishes the hand-off speed rather than the
        // cruise target.
        double requestedKts = targetSpeedKts;
        if (brakeToSpeedKts is { } endSpeedKts)
        {
            double decelKtPerSec = CategoryPerformance.TaxiDecelRate(plan.Category);
            double remainingKtSeconds = Math.Max(alongRemainingFt, 0.0) * 3600.0 / GeoMath.FeetPerNm;
            requestedKts = Math.Min(requestedKts, Math.Sqrt((endSpeedKts * endSpeedKts) + (2.0 * decelKtPerSec * remainingKtSeconds)));
        }

        ctx.Targets.TargetSpeed = ExpediteStraightSpeed(ctx, requestedKts);

        if (alongRemainingFt <= StraightArrivalFt)
        {
            Log.LineUpAlongRemFt(ctx.Aircraft.Callsign, CurrentState, onArrive, alongRemainingFt);
            switch (onArrive)
            {
                case State.Arc:
                    EnterAlignedArc(plan);
                    break;
                case State.PivotTurn2:
                    EnterPivotTurn2(plan);
                    break;
                default:
                    CurrentState = onArrive;
                    break;
            }
        }

        return false;
    }

    private bool TickArcPlayback(PhaseContext ctx, State onComplete)
    {
        // I7 speed floor — arc refuses to advance when aircraft is stopped.
        // Physics is still driven by target speed so it re-accelerates us.
        double vKts = ctx.Aircraft.IndicatedAirspeed;
        if (vKts < ArcSpeedFloorKts)
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(_arcState.TangentHeadingDeg);
            ctx.Targets.TargetSpeed = ClampBySpeedLimit(ctx, _arcTargetSpeedKts);
            return false;
        }

        // Advance the arc by ds = v·dt, clamped to remaining sweep.
        double vFtPerSec = vKts * GeoMath.FeetPerNm / 3600.0;
        double dsFt = vFtPerSec * ctx.DeltaSeconds;
        double dAngleDeg = (dsFt / _arcState.RadiusFt) * (180.0 / Math.PI);
        _arcState.Advance(dAngleDeg);

        // Write pose directly from the closed-form state (invariant I2).
        (double lat, double lon) = _arcState.CurrentPosition();
        ctx.Aircraft.Position = new LatLon(lat, lon);
        ctx.Aircraft.TrueHeading = new TrueHeading(_arcState.TangentHeadingDeg);

        ctx.Targets.TargetTrueHeading = new TrueHeading(_arcState.TangentHeadingDeg);
        ctx.Targets.TargetSpeed = ClampBySpeedLimit(ctx, _arcTargetSpeedKts);

        if (_arcState.IsComplete)
        {
            Log.LineUpArcComplete(ctx.Aircraft.Callsign, CurrentState, onComplete);
            CurrentState = onComplete switch
            {
                State.PivotStraight => State.PivotStraight,
                State.Rollout => State.Rollout,
                _ => onComplete,
            };
        }

        return false;
    }

    private bool TickRollout(PhaseContext ctx, LineUpPathPlan plan)
    {
        // Rollout steers unconditionally on runway heading — no feedback loop.
        ctx.Targets.TargetTrueHeading = new TrueHeading(plan.RunwayHeadingDeg);

        double distToStopNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(plan.RolloutToLat, plan.RolloutToLon));
        double distToStopFt = distToStopNm * GeoMath.FeetPerNm;

        // Per-sub-tick trace of the inputs a stalled rollout is judged on: the speed physics is integrating,
        // the target as of tick entry (this tick's is published below), and the distance still to run.
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LineUpRolloutTickRollingIasKt(
                ctx.Aircraft.Callsign,
                RollingMode,
                ctx.Aircraft.IndicatedAirspeed,
                ctx.Targets.TargetSpeed?.ToString(CultureInfo.InvariantCulture) ?? "(null)",
                distToStopFt,
                plan.RolloutLengthFt,
                ctx.Aircraft.Ground.SpeedLimit?.ToString(CultureInfo.InvariantCulture) ?? "(null)"
            );
        }

        if (RollingMode)
        {
            // Hold cruise speed through the rollout; hand off to TakeoffPhase
            // at the stop point. Completion uses distance-from-start because
            // distance-to-stop increases past the stop point under rolling.
            // The aircraft is straight on the centerline with the takeoff roll next, so the hand-off speed is
            // the corner speed the graph route hands off at, not the arc's turn-rate limit.
            ctx.Targets.TargetSpeed = ExpediteStraightSpeed(ctx, CategoryPerformance.TaxiCornerSpeed(plan.Category));
            double distFromStartFt =
                GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(plan.RolloutFromLat, plan.RolloutFromLon)) * GeoMath.FeetPerNm;
            if (distFromStartFt >= plan.RolloutLengthFt - RolloutArrivalFt)
            {
                Log.LineUpRolloutCompleteRollingDistFromStartFt(ctx.Aircraft.Callsign, distFromStartFt, ctx.Aircraft.IndicatedAirspeed);
                return true;
            }
            return false;
        }

        // LUAW: kinematic brake curve v = sqrt(2·a·d). "Without delay" raises the cruise cap
        // for a brisk roll up to the centerline; the brake curve still decelerates to the stop.
        double decelKtPerSec = CategoryPerformance.TaxiDecelRate(plan.Category);
        double brakeSpeedKts = Math.Sqrt(2.0 * decelKtPerSec * distToStopNm * 3600.0);
        double targetSpeed = Math.Min(ExpediteStraightSpeed(ctx, plan.ArcSpeedKts), brakeSpeedKts);
        ctx.Targets.TargetSpeed = targetSpeed;

        // Distance covered as well as distance remaining: a rollout resumed mid-swing (a restore inside the turn)
        // curves onto the runway heading and can pass the stop point to one side without ever coming within
        // RolloutArrivalFt of it, and the unsigned distance-to-stop grows again once past. The two tests fire on
        // the same tick for the straight rollout every un-restored line-up flies.
        double distCoveredFt = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(plan.RolloutFromLat, plan.RolloutFromLon)) * GeoMath.FeetPerNm;
        if ((distToStopFt < RolloutArrivalFt) || (distCoveredFt >= plan.RolloutLengthFt - RolloutArrivalFt))
        {
            CurrentState = State.Stop;
            Log.LineUpRolloutStopDistToStopFtDistCovered(ctx.Aircraft.Callsign, distToStopFt, distCoveredFt, ctx.Aircraft.IndicatedAirspeed);
        }

        return false;
    }

    private static bool TickStop(PhaseContext ctx, LineUpPathPlan plan)
    {
        ctx.Targets.TargetTrueHeading = new TrueHeading(plan.RunwayHeadingDeg);
        ctx.Targets.TargetSpeed = 0;

        if (ctx.Aircraft.IndicatedAirspeed < StopSpeedFloorKts)
        {
            ctx.Aircraft.IndicatedAirspeed = 0;
            Log.LineUpStopCompletePhaseDone(ctx.Aircraft.Callsign);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Tick while faulted. Holds the aircraft stopped indefinitely and
    /// returns false so the phase never auto-completes with a bad pose.
    /// Recovery is the user's responsibility (TAXI, CANCEL CLEARANCE).
    /// This replaces the earlier behaviour of returning true and advancing to
    /// TakeoffPhase with a bad pose — that was worse than staying parked.
    /// </summary>
    private bool TickFaulted(PhaseContext ctx)
    {
        if (!_faultLogged)
        {
            Log.LineUpFaultedTickWithoutPriorFault(ctx.Aircraft.Callsign);
            _faultLogged = true;
        }

        ctx.Targets.TargetSpeed = 0;
        return false;
    }

    private void Fault(PhaseContext ctx, string reason)
    {
        if (!_faultLogged)
        {
            Log.LineUpFault(ctx.Aircraft.Callsign, reason);
            _faultLogged = true;
        }
        CurrentState = State.Faulted;
        ctx.Targets.TargetSpeed = 0;
    }

    /// <summary>
    /// Return <paramref name="requested"/> clamped by any
    /// <see cref="AircraftState.GroundSpeedLimit"/> currently in effect.
    /// </summary>
    private static double ClampBySpeedLimit(PhaseContext ctx, double requested) =>
        ctx.Aircraft.Ground.SpeedLimit is { } limit ? Math.Min(requested, limit) : requested;

    /// <summary>
    /// Resolve the target speed for a straight lineup segment (nose-out, pivot straight, rollout):
    /// when an "immediate"/"without delay" lineup has been requested
    /// (<see cref="AircraftGroundOps.IsExpeditingLineup"/>), scale by
    /// <see cref="CategoryPerformance.GroundExpediteMultiplier"/> (none for a Super/Heavy) for a brisk taxi onto the runway,
    /// then clamp by any active ground/conflict speed limit. The arc and pivot turn segments keep
    /// their turn-rate-limited speed.
    /// </summary>
    private static double ExpediteStraightSpeed(PhaseContext ctx, double requested)
    {
        double speed = ctx.Aircraft.Ground.IsExpeditingLineup ? requested * LineUpExpediteMultiplier(ctx) : requested;
        return ClampBySpeedLimit(ctx, speed);
    }

    /// <summary>The line-up expedite multiplier: none for a Super/Heavy (<see cref="CategoryPerformance.GroundExpediteMultiplier"/>).</summary>
    private static double LineUpExpediteMultiplier(PhaseContext ctx) =>
        CategoryPerformance.GroundExpediteMultiplier(CategoryPerformance.IsSuperOrHeavy(ctx.Aircraft.AircraftType, ctx.Category));

    /// <summary>
    /// Walk the aircraft's phase list and return true iff the next pending
    /// phase after this one is a <see cref="TakeoffPhase"/> or
    /// <see cref="HelicopterTakeoffPhase"/>. Signals that CTO was in hand at
    /// phase insertion time and LUAW was therefore omitted — the aircraft
    /// should roll through the stop point instead of braking to zero.
    /// </summary>
    private bool DetectRollingModeFromPhaseList(PhaseContext ctx)
    {
        List<Phase>? phases = ctx.Aircraft.Phases?.Phases;
        if (phases is null)
        {
            return false;
        }
        int selfIdx = phases.IndexOf(this);
        if (selfIdx < 0 || selfIdx + 1 >= phases.Count)
        {
            return false;
        }
        Phase next = phases[selfIdx + 1];
        return next is TakeoffPhase or HelicopterTakeoffPhase;
    }

    /// <summary>
    /// Return true iff the given aircraft type is eligible for a rolling
    /// takeoff per FAA 7110.65 §3-9-6c. Super and Heavy aircraft are
    /// prohibited from rolling takeoffs (except during volcanic-ash ops,
    /// which YAAT does not model) because the controller wake-turbulence
    /// separation timers key off the moment full takeoff power is applied
    /// from a standing start. YAAT's <see cref="AircraftProfile.IsHeavy"/>
    /// flag covers both the Heavy and Super weight classes.
    /// A static-start type (<see cref="AircraftProfile.StaticRunUpSeconds"/>, the
    /// afterburning fighters) is not eligible either, for a reason of pilot
    /// technique rather than 3-9-6: it stops on the centreline to run its
    /// engines up against the brakes before it releases them.
    /// </summary>
    public static bool IsAircraftEligibleForRollingTakeoff(string aircraftType)
    {
        AircraftProfile? profile = AircraftProfileDatabase.Get(aircraftType);
        return (profile is null) || ((!profile.IsHeavy) && (profile.StaticRunUpSeconds is null));
    }

    /// <summary>
    /// Attempt to upgrade this in-progress lineup from LUAW (brake-to-stop)
    /// mode to rolling mode. Called when CTO arrives while the phase is
    /// already active. Rejected when:
    /// <list type="bullet">
    ///   <item>the phase has not yet been started (<see cref="State.Setup"/>) — except on a restored instance,
    ///         whose state machine reads <see cref="State.Setup"/> only until its first tick rebuilds it,</item>
    ///   <item>the phase is in <see cref="State.Stop"/> or <see cref="State.Faulted"/>,</item>
    ///   <item>the aircraft's indicated airspeed is below <see cref="RollingUpgradeMinSpeedKts"/>,</item>
    ///   <item>the aircraft is in <see cref="State.Rollout"/> and has covered more
    ///         than <see cref="RollingUpgradeMaxRolloutFraction"/> of the rollout length,</item>
    ///   <item>the aircraft type is not eligible for rolling takeoff per 7110.65 §3-9-6c.</item>
    /// </list>
    /// </summary>
    public bool TryUpgradeToRolling(PhaseContext ctx)
    {
        if (RollingMode)
        {
            return true;
        }
        if ((CurrentState is State.Setup && !_needsRestoreRebuild) || CurrentState is State.Stop or State.Faulted)
        {
            return false;
        }
        if (ctx.Aircraft.IndicatedAirspeed < RollingUpgradeMinSpeedKts)
        {
            return false;
        }
        if (!IsAircraftEligibleForRollingTakeoff(ctx.Aircraft.AircraftType))
        {
            Log.LineUpRollingUpgradeRejectedTypeIs(ctx.Aircraft.Callsign, ctx.Aircraft.AircraftType);
            return false;
        }
        if (CurrentState == State.Rollout && PathPlan is { } plan)
        {
            double distFromStartFt =
                GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(plan.RolloutFromLat, plan.RolloutFromLon)) * GeoMath.FeetPerNm;
            if (distFromStartFt > RollingUpgradeMaxRolloutFraction * plan.RolloutLengthFt)
            {
                Log.LineUpRollingUpgradeRejectedPastRollout(ctx.Aircraft.Callsign, distFromStartFt, plan.RolloutLengthFt);
                return false;
            }
        }

        RollingMode = true;

        // Graph-taxi: raise the navigator's speed floor so it flows through the
        // rest of the lineup onto the centerline instead of braking to a stop — the
        // aircraft was cleared for takeoff while still taxiing in and never stopped.
        // The floor is the plan's flow speed, the same one a lineup that started
        // rolling uses; the navigator's cap is the straight-segment taxi speed and
        // would be a floor no fillet arc could carry.
        if (CurrentState == State.GraphTaxi && _navigator is not null)
        {
            _navigator.MinSpeedKts = _graphFlowSpeedKts;
        }

        Log.LineUpUpgradedToRollingModeMid(ctx.Aircraft.Callsign, CurrentState, ctx.Aircraft.IndicatedAirspeed);
        return true;
    }

    /// <summary>
    /// Drop the graph-taxi navigator's speed floor back to zero: the mirror of the raise in
    /// <see cref="TryUpgradeToRolling"/> and <see cref="StartGraphTaxi"/>. Called when a takeoff clearance is
    /// cancelled mid-line-up (CTOC) and <see cref="RollingMode"/> goes false. Left raised, a line-up then
    /// released by LUAW rather than a fresh CTO would flow the graph route at the rolling floor all the way to
    /// the end of the rollout and hard-snap to zero there, instead of braking onto the centerline.
    /// </summary>
    internal void ClearRollingSpeedFloor() => _navigator?.MinSpeedKts = 0;

    /// <summary>
    /// The graph navigator's current speed floor (kts): the rolling floor <see cref="TryUpgradeToRolling"/> and a
    /// rolling <see cref="StartGraphRoute"/> raise, and <see cref="ClearRollingSpeedFloor"/> drops. 0 in the
    /// synthetic states and before a graph route is planned.
    /// </summary>
    internal double NavigatorSpeedFloorKts => _navigator?.MinSpeedKts ?? 0.0;

    /// <summary>
    /// First tick after a snapshot restore, keeping the <see cref="RollingMode"/> the snapshot carried (a mid-phase CTO
    /// upgrade or a CTOC revert may have moved it away from what the phase list alone implies).
    ///
    /// <para>
    /// A snapshot that carries the maneuver (<see cref="SavedManeuver"/>) has it planned again from the pose it was
    /// planned from and resumed in the state, arc playback or navigator playback it stood in
    /// (<see cref="TryResumeSavedManeuver"/>), so the restored line-up flies on exactly as the original, the rollout and
    /// the stop included. A saved maneuver that cannot be planned again is dropped with a warning.
    /// </para>
    ///
    /// <para>
    /// Without one (an older snapshot, or a dropped maneuver) the line-up is rebuilt from the aircraft's current pose.
    /// Three poses, and none of them may fault — a fault parks the aircraft on the runway indefinitely, which is what a
    /// restored line-up used to do:
    /// </para>
    ///
    /// <list type="bullet">
    ///   <item>inside a main-gear turn radius of the centerline and aligned within
    ///         <see cref="LineUpGeometry.AlignedMaxTurnDeg"/>: the line-up is flown — complete, handing the
    ///         aircraft to <see cref="TakeoffPhase"/> under a rolling clearance or to the
    ///         <see cref="LinedUpAndWaitingPhase"/> that follows a LUAW;</item>
    ///   <item>inside that radius but still swinging: the interrupted turn cannot be re-planned (the pivot
    ///         geometry collapses within one radius of the centerline), so fly the already-aligned rollout
    ///         instead — <see cref="TickRollout"/> steers the runway heading, so the nose comes round over the
    ///         rollout and the phase completes normally;</item>
    ///   <item>farther out: re-plan the whole maneuver as <see cref="OnStart"/> would, and if the geometry
    ///         declines that pose too (a half-flown pivot overshoots its own turn-2 entry well outside one
    ///         radius), fall back to the same rollout rather than faulting. The "inside a radius" gate is the
    ///         category's main-gear radius while the pivot geometry collapses inside the type's own, so a heavy restored
    ///         inside its type radius but outside the category gate is re-planned, declined, and ends on that same
    ///         planning-declined rollout.</item>
    /// </list>
    /// </summary>
    private bool RebuildAfterRestore(PhaseContext ctx)
    {
        _needsRestoreRebuild = false;
        ctx.Aircraft.IsOnGround = true;
        SavedManeuver? saved = _restoredManeuver;
        _restoredManeuver = null;

        if (!TryResolveRunway(ctx, out RunwayInfo? rwy))
        {
            return false;
        }

        if (TryResumeAfterRestore(ctx, rwy, saved))
        {
            return false;
        }

        double crossFt =
            Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading)
            ) * GeoMath.FeetPerNm;
        double headingOffDeg = Math.Abs(rwy.TrueHeading.SignedAngleTo(ctx.Aircraft.TrueHeading));

        if (crossFt <= CategoryPerformance.MainGearTurnRadiusFt(ctx.Category))
        {
            if (headingOffDeg < LineUpGeometry.AlignedMaxTurnDeg)
            {
                LogRestoredAlreadyLinedUp(ctx, rwy, crossFt);
                return true;
            }

            ResumeOnAlignedRollout(ctx, rwy, crossFt, headingOffDeg, "inside the main-gear turn radius");
            return false;
        }

        if (!TryPlanFromCurrentPose(ctx, rwy, out string declineReason))
        {
            ResumeOnAlignedRollout(ctx, rwy, crossFt, headingOffDeg, declineReason);
        }

        return false;
    }

    /// <summary>Logs at Debug that the restored aircraft is already lined up and the phase completes.</summary>
    private void LogRestoredAlreadyLinedUp(PhaseContext ctx, RunwayInfo rwy, double crossFt)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LineUpRestoredAlreadyLinedUpOn(ctx.Aircraft.Callsign, rwy.Designator, crossFt, RollingMode);
        }
    }

    /// <summary>
    /// Resume the maneuver a restored snapshot carried, in whatever state it stood, the rollout and the stop included.
    /// Returns false when there is none, and false with a warning when the saved maneuver cannot be planned again.
    /// </summary>
    private bool TryResumeAfterRestore(PhaseContext ctx, RunwayInfo rwy, SavedManeuver? saved)
    {
        if (saved is null)
        {
            return false;
        }

        if (TryResumeSavedManeuver(ctx, rwy, saved, out string dropReason))
        {
            return true;
        }

        Log.LineUpSavedManeuverDroppedAfterA(ctx.Aircraft.Callsign, saved.State, dropReason);
        return false;
    }

    /// <summary>
    /// Plan <paramref name="saved"/>'s maneuver again from the pose it was planned from and put the state machine back where
    /// it stood: the graph route with the saved navigator on the saved segment (whose set-up resumes the primitive it was
    /// playing), or the synthetic plan in the saved state with the saved arc playback. Returns false with
    /// <paramref name="dropReason"/> when the plan no longer comes out as the one the snapshot was taken on.
    /// </summary>
    private bool TryResumeSavedManeuver(PhaseContext ctx, RunwayInfo rwy, SavedManeuver saved, out string dropReason)
    {
        _runwayHeadingDeg = rwy.TrueHeading.Degrees;
        bool resumed =
            saved.State == State.GraphTaxi
                ? TryResumeGraphTaxi(ctx, rwy, saved, out dropReason)
                : TryResumeSyntheticPlan(ctx, rwy, saved, out dropReason);
        if (!resumed)
        {
            return false;
        }

        _planStartPose = (saved.StartPosition, saved.StartHeading);
        Log.LineUpRestoredManeuverResumedInPlanned(ctx.Aircraft.Callsign, CurrentState, saved.StartPosition, saved.StartHeading.Degrees);
        return true;
    }

    private bool TryResumeGraphTaxi(PhaseContext ctx, RunwayInfo rwy, SavedManeuver saved, out string dropReason)
    {
        LineUpArcFollowPlan? plan = ctx.GroundLayout is { } layout
            ? LineUpGraphRoute.TryPlan(layout, saved.StartPosition, saved.StartHeading, rwy, ctx.Category)
            : null;
        if (plan is null)
        {
            dropReason = "no graph route from the start pose";
            return false;
        }

        LogPlanChosen(rwy, new LineUpPathChoice(plan, null));

        if (
            (saved.Navigator is not { } navigator)
            || (saved.RouteSegmentIndex is not { } segmentIndex)
            || (segmentIndex < 0)
            || (segmentIndex >= plan.Route.Segments.Count)
        )
        {
            dropReason = $"no navigator for segment {saved.RouteSegmentIndex} of a {plan.Route.Segments.Count}-segment route";
            return false;
        }

        // The saved cap, not one recomputed from the expedite flag: an immediate CTO or a CTOC moves that flag mid-phase
        // and leaves the running navigator's cap alone.
        dropReason = "";
        StartGraphRoute(ctx, plan, segmentIndex, GroundNavigator.FromSnapshot(navigator), navigator.MaxSpeedKts);
        return true;
    }

    private bool TryResumeSyntheticPlan(PhaseContext ctx, RunwayInfo rwy, SavedManeuver saved, out string dropReason)
    {
        LineUpPathPlan plan = LineUpGeometry.Compute(rwy, saved.StartPosition, saved.StartHeading, ctx.Category, ctx.Aircraft.AircraftType);
        LogPlanChosen(rwy, new LineUpPathChoice(null, plan));
        if (!PlanFitsState(plan, saved.State))
        {
            dropReason = $"the start pose now plans a {plan.Kind} maneuver";
            return false;
        }

        bool inArc = saved.State is State.Arc or State.PivotTurn1 or State.PivotTurn2;
        if (inArc)
        {
            if (saved is not { Arc: { } arc, ArcTargetSpeedKts: { } arcSpeedKts })
            {
                dropReason = "no arc playback";
                return false;
            }

            _arcState = ArcPlaybackFromDto(arc);
            _arcTargetSpeedKts = arcSpeedKts;
        }

        dropReason = "";
        PathPlan = plan;
        CurrentState = saved.State;
        return true;
    }

    /// <summary>Whether <paramref name="plan"/> is a plan the state machine can be in <paramref name="state"/> on.</summary>
    private static bool PlanFitsState(LineUpPathPlan plan, State state) =>
        state switch
        {
            State.NoseOut or State.Arc => plan.Kind == LineUpPathKind.Aligned,
            State.PivotTurn1 or State.PivotStraight or State.PivotTurn2 => plan.Kind == LineUpPathKind.Pivot,
            State.Rollout or State.Stop => plan.Kind != LineUpPathKind.Fault,
            _ => false,
        };

    /// <summary>
    /// Finish an interrupted line-up on the straight rollout: <see cref="TickRollout"/> steers the runway heading
    /// the whole way, so the nose comes round while the aircraft rolls and the phase then completes the way it
    /// always does — stopped on the centerline under LUAW, at taxi speed under a rolling clearance. This is the
    /// restore-only answer to a pose the geometry will not plan a turn from; a phase starting normally still faults
    /// there, because such a pose means something is wrong with the aircraft's position rather than with the
    /// phase's memory of it.
    ///
    /// <para>
    /// The swing is nose-wheel steering, not an airborne turn: the rollout publishes
    /// <see cref="ControlTargets.TurnRateOverride"/> alongside the heading, at
    /// <see cref="CategoryPerformance.GroundYawRateAtSpeed(AircraftCategory, string?, double)"/> for the rollout speed, the same pairing
    /// <see cref="Ground.RunwayExitPhase"/> uses to hold a runway heading on the ground. Without it
    /// <c>FlightPhysics.UpdateHeading</c> falls back to the airborne <see cref="AircraftPerformance.TurnRate"/>
    /// (2.5-3 °/s), which swings a taxiing aircraft's nose so slowly that it arcs tens of feet off the centerline
    /// before coming round. <see cref="OnEnd"/> drops the override again so the takeoff roll or the hold that
    /// follows turns at its own rate.
    /// </para>
    ///
    /// <para>
    /// The rollout is long enough to finish the swing rather than the fixed <see cref="LineUpGeometry.RolloutLengthFt"/>:
    /// <see cref="LineUpGeometry.ResumedSwingRolloutLengthFt"/> converts the remaining <paramref name="headingOffDeg"/>
    /// into the distance the aircraft covers while the nose comes round at that rate, and adds the standard rollout
    /// as the settle margin. The length is then capped at the pavement left ahead of the aircraft
    /// (<see cref="RunwayInfo.PavementLengthFt"/> less the along-track distance it has already used), so a restore
    /// deep into the runway rolls to the end and stops rather than off it.
    /// </para>
    /// </summary>
    private void ResumeOnAlignedRollout(PhaseContext ctx, RunwayInfo rwy, double crossFt, double headingOffDeg, string reason)
    {
        double rolloutSpeedKts = LineUpGeometry.ResumedRolloutSpeedKts(ctx.Category);
        double swingRateDegPerSec = CategoryPerformance.GroundYawRateAtSpeed(ctx.Category, ctx.Aircraft.AircraftType, rolloutSpeedKts);
        double swingLengthFt = LineUpGeometry.ResumedSwingRolloutLengthFt(ctx.Category, headingOffDeg, swingRateDegPerSec, ctx.TurnModel);
        double usedFt =
            GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading)
            * GeoMath.FeetPerNm;
        double pavementAheadFt = Math.Max(0.0, rwy.PavementLengthFt - usedFt);
        double rolloutLengthFt = Math.Min(swingLengthFt, pavementAheadFt);

        PathPlan = LineUpGeometry.AlreadyAlignedRolloutPlan(
            rwy,
            ctx.Aircraft.Position.Lat,
            ctx.Aircraft.Position.Lon,
            ctx.Aircraft.TrueHeading,
            ctx.Category,
            rolloutLengthFt
        );
        _runwayHeadingDeg = rwy.TrueHeading.Degrees;
        CurrentState = State.Rollout;
        _planStartPose = null;
        _faultLogged = false;
        ctx.Targets.TargetTrueHeading = new TrueHeading(PathPlan.RunwayHeadingDeg);
        ctx.Targets.TurnRateOverride = swingRateDegPerSec;
        ctx.Targets.TargetSpeed = PathPlan.ArcSpeedKts;

        Log.LineUpRestoredMidTurnRollingOut(
            ctx.Aircraft.Callsign,
            crossFt,
            headingOffDeg,
            rolloutLengthFt,
            swingLengthFt,
            swingRateDegPerSec,
            RollingMode,
            reason
        );
    }

    /// <summary>
    /// Drop the ground-steering turn-rate override the resumed rollout publishes
    /// (<see cref="ResumeOnAlignedRollout"/>). Nothing downstream clears it — <see cref="TakeoffPhase.OnStart"/> and
    /// <see cref="LinedUpAndWaitingPhase.OnStart"/> both write <see cref="ControlTargets.TargetTrueHeading"/> and
    /// leave the rate alone — so an override left set would let the departure turn at the taxi yaw rate. Clearing on
    /// every end status is deliberate: a line-up cancelled or skipped mid-rollout hands the aircraft to a taxi phase,
    /// whose navigator writes the heading itself and wants no rate ceiling from us.
    /// </summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus) => ctx.Targets.TurnRateOverride = null;

    // ---- Snapshot ----
    // The snapshot carries the phase's mode and progress (RollingMode, HoldPosition, the runway heading, the
    // clearance requirements) and the maneuver under way as a SavedManeuver: its state, the pose it was planned from,
    // and the arc playback or the graph-taxi navigator. The plan and the graph route are not carried; planning is a
    // function of the start pose, so a restored Active instance plans them again from it on its first tick
    // (RebuildAfterRestore) and resumes where the snapshot stood — PhaseRunner only calls OnStart on a Pending phase,
    // so nothing else would ever rebuild it. A snapshot without the maneuver rebuilds from the aircraft's current pose.

    public override PhaseDto ToSnapshot()
    {
        // A restored instance not yet rebuilt still holds the maneuver it came back with.
        SavedManeuver? maneuver = _needsRestoreRebuild ? _restoredManeuver : CaptureManeuver();
        return new LineUpPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            RunwayHeadingDeg = PathPlan?.RunwayHeadingDeg ?? _runwayHeadingDeg,
            RollingMode = RollingMode,
            HoldPosition = HoldPosition,
            ManeuverState = (int?)maneuver?.State,
            PlanStartLat = maneuver?.StartPosition.Lat,
            PlanStartLon = maneuver?.StartPosition.Lon,
            PlanStartHeadingDeg = maneuver?.StartHeading.Degrees,
            Arc = maneuver?.Arc,
            ArcTargetSpeedKts = maneuver?.ArcTargetSpeedKts,
            Navigator = maneuver?.Navigator,
            RouteSegmentIndex = maneuver?.RouteSegmentIndex,
        };
    }

    /// <summary>The maneuver under way, or null when there is none to resume (not yet planned, faulted, or a resumed rollout).</summary>
    private SavedManeuver? CaptureManeuver()
    {
        if ((_planStartPose is not { } startPose) || (CurrentState is State.Setup or State.Faulted))
        {
            return null;
        }

        bool inArc = CurrentState is State.Arc or State.PivotTurn1 or State.PivotTurn2;
        bool onGraph = CurrentState == State.GraphTaxi;
        return new SavedManeuver(
            CurrentState,
            startPose.Position,
            startPose.Heading,
            inArc ? ArcPlaybackToDto(_arcState) : null,
            inArc ? _arcTargetSpeedKts : null,
            onGraph ? _navigator?.ToSnapshot() : null,
            onGraph ? _lineUpRoute?.CurrentSegmentIndex : null
        );
    }

    /// <summary>The maneuver <paramref name="dto"/> carries, or null when it carries none (an older snapshot among them).</summary>
    private static SavedManeuver? SavedManeuverFrom(LineUpPhaseDto dto)
    {
        if ((dto.ManeuverState is not { } state) || (dto.PlanStartLat is not { } lat) || (dto.PlanStartLon is not { } lon))
        {
            return null;
        }

        if ((dto.PlanStartHeadingDeg is not { } headingDeg) || !Enum.IsDefined((State)state))
        {
            return null;
        }

        return new SavedManeuver(
            (State)state,
            new LatLon(lat, lon),
            TrueHeading.FromSnapshot(headingDeg),
            dto.Arc,
            dto.ArcTargetSpeedKts,
            dto.Navigator,
            dto.RouteSegmentIndex
        );
    }

    private static LineUpArcPlaybackDto ArcPlaybackToDto(LineUpArcPlayback arc) =>
        new()
        {
            CenterLat = arc.CenterLat,
            CenterLon = arc.CenterLon,
            RadiusFt = arc.RadiusFt,
            CurrentBearingFromCenterDeg = arc.CurrentBearingFromCenterDeg,
            RemainingSweepDeg = arc.RemainingSweepDeg,
            RightTurn = arc.RightTurn,
        };

    private static LineUpArcPlayback ArcPlaybackFromDto(LineUpArcPlaybackDto dto) =>
        new()
        {
            CenterLat = dto.CenterLat,
            CenterLon = dto.CenterLon,
            RadiusFt = dto.RadiusFt,
            CurrentBearingFromCenterDeg = dto.CurrentBearingFromCenterDeg,
            RemainingSweepDeg = dto.RemainingSweepDeg,
            RightTurn = dto.RightTurn,
        };

    public static LineUpPhase FromSnapshot(LineUpPhaseDto dto)
    {
        var phase = new LineUpPhase
        {
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            HoldPosition = dto.HoldPosition,
            RollingMode = dto.RollingMode,
            _runwayHeadingDeg = dto.RunwayHeadingDeg,

            // Only a phase that was already running needs the rebuild; one snapshotted before it started
            // still gets its OnStart from the phase runner.
            _needsRestoreRebuild = (PhaseStatus)dto.Status == PhaseStatus.Active,
            _restoredManeuver = SavedManeuverFrom(dto),
        };
        phase.RestoreRequirements(dto.Requirements);
        return phase;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        return cmd switch
        {
            CanonicalCommandType.ClimbMaintain => CommandAcceptance.Allowed,
            CanonicalCommandType.DescendMaintain => CommandAcceptance.Allowed,
            CanonicalCommandType.PresentAltitude => CommandAcceptance.Rejected(TakeoffPhase.PresentAltitudeOnRunwayRefusal),
            CanonicalCommandType.CancelTakeoffClearance => CommandAcceptance.Allowed,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.Rejected(
                "aircraft is taxiing into position on the runway; only CM/DM, CTOC, or DEL apply until line-up completes"
            ),
        };
    }
}

internal static partial class LineUpPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: already aligned, entering Rollout directly")]
    internal static partial void LineUpAlreadyAlignedEnteringRolloutDirectly(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: zero nose-out, entering Arc directly")]
    internal static partial void LineUpZeroNoseOutEnteringArc(this ILogger logger, string callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: aligned path NoseOut (len={Len:F1}ft, arcSpeed={Speed:F1}kt, turn={Turn:F1}°)"
    )]
    internal static partial void LineUpAlignedPathNoseOutLenFt(this ILogger logger, string callsign, double len, double speed, double turn);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: pivot path PivotTurn1 (turn={Turn:F1}°, straight={StraightLen:F1}ft)")]
    internal static partial void LineUpPivotPathPivotTurn1TurnStraight(this ILogger logger, string callsign, double turn, double straightLen);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: graph-taxi lineup onto {Rwy} — {Segs} segments, centerline node {Node}, maxSpeed={Speed:F1}kt "
            + "(rolling={Rolling})"
    )]
    internal static partial void LineUpGraphTaxiLineupOntoSegments(
        this ILogger logger,
        string callsign,
        string rwy,
        int segs,
        int node,
        double speed,
        bool rolling
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: graph-taxi lineup complete at the fillet exit (rolling, gs={Gs:F1}kt)")]
    internal static partial void LineUpGraphTaxiLineupCompleteAt(this ILogger logger, string callsign, double gs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: graph-taxi lineup complete (rolling={Rolling}, gs={Gs:F1}kt)")]
    internal static partial void LineUpGraphTaxiLineupCompleteRolling(this ILogger logger, string callsign, bool rolling, double gs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: {From} -> {To} (alongRem={D:F2}ft)")]
    internal static partial void LineUpAlongRemFt(this ILogger logger, string callsign, LineUpPhase.State from, LineUpPhase.State to, double d);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: {From} -> {To} (arc complete)")]
    internal static partial void LineUpArcComplete(this ILogger logger, string callsign, LineUpPhase.State from, LineUpPhase.State to);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: Rollout complete (rolling, distFromStart={D:F2}ft, gs={Gs:F2}kt)")]
    internal static partial void LineUpRolloutCompleteRollingDistFromStartFt(this ILogger logger, string callsign, double d, double gs);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: Rollout -> Stop (distToStop={D:F2}ft, distCovered={S:F2}ft, gs={Gs:F2}kt)"
    )]
    internal static partial void LineUpRolloutStopDistToStopFtDistCovered(this ILogger logger, string callsign, double d, double s, double gs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: Stop complete, phase done")]
    internal static partial void LineUpStopCompletePhaseDone(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[LineUp] {Callsign}: Faulted tick without prior Fault() call")]
    internal static partial void LineUpFaultedTickWithoutPriorFault(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[LineUp] {Callsign}: Fault — {Reason}")]
    internal static partial void LineUpFault(this ILogger logger, string callsign, string reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: rolling upgrade rejected — type {Type} is Super/Heavy (7110.65 §3-9-6c) or static-start"
    )]
    internal static partial void LineUpRollingUpgradeRejectedTypeIs(this ILogger logger, string callsign, string type);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: rolling upgrade rejected — past rollout fraction cap ({D:F1}ft / {L:F1}ft)"
    )]
    internal static partial void LineUpRollingUpgradeRejectedPastRollout(this ILogger logger, string callsign, double d, double l);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: upgraded to rolling mode mid-phase (state={State}, ias={Ias:F1}kt)")]
    internal static partial void LineUpUpgradedToRollingModeMid(this ILogger logger, string callsign, LineUpPhase.State state, double ias);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: restored already lined up on {Rwy} — completing (cross={Cross:F1}ft, rolling={Rolling})"
    )]
    internal static partial void LineUpRestoredAlreadyLinedUpOn(this ILogger logger, string callsign, string rwy, double cross, bool rolling);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[LineUp] {Callsign}: saved {State} maneuver dropped after a restore ({Reason}); rebuilding from the aircraft's pose"
    )]
    internal static partial void LineUpSavedManeuverDroppedAfterA(this ILogger logger, string callsign, LineUpPhase.State state, string reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: restored maneuver resumed in {State} (planned from {Position} hdg {Heading:F1})"
    )]
    internal static partial void LineUpRestoredManeuverResumedInPlanned(
        this ILogger logger,
        string callsign,
        LineUpPhase.State state,
        LatLon position,
        double heading
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: restored mid-turn — rolling out to finish the swing "
            + "(cross={Cross:F1}ft, hdgOff={Hdg:F1}°, rollout={Len:F1}ft of {Swing:F1}ft wanted, yaw={Yaw:F1}°/s, "
            + "rolling={Rolling}, reason={Reason})"
    )]
    internal static partial void LineUpRestoredMidTurnRollingOut(
        this ILogger logger,
        string callsign,
        double cross,
        double hdg,
        double len,
        double swing,
        double yaw,
        bool rolling,
        string reason
    );

    // Seven placeholders: the generator's own formatting struct prints null as "", so the maybe-null parts come pre-formatted.
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUp] {Callsign}: Rollout tick (rolling={Rolling}, ias={Ias:F2}kt, targetIn={TargetIn}, distToStop={D:F1}ft, len={Len:F1}ft, "
            + "limit={Limit})"
    )]
    internal static partial void LineUpRolloutTickRollingIasKt(
        this ILogger logger,
        string callsign,
        bool rolling,
        double ias,
        string targetIn,
        double d,
        double len,
        string limit
    );
}
