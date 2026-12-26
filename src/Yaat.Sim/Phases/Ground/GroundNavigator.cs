using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Fillet;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// Result of a single <see cref="GroundNavigator.Tick"/> call. Phases use this to decide when to advance
/// the route segment index, terminate the phase, etc.
/// </summary>
public enum NavigatorResult
{
    /// <summary>Still moving toward the current target node.</summary>
    Navigating,

    /// <summary>Target node reached; the phase should advance to the next segment.</summary>
    ArrivedAtNode,
}

/// <summary>
/// Per-tick diagnostic snapshot produced by <see cref="GroundNavigator"/>. Consumed by
/// <c>TickRecorder</c> for CSV traces and by <c>Yaat.LayoutInspector --tick-table</c> for post-hoc analysis.
/// </summary>
public record NavTickDiag(
    int TargetNodeId,
    double DistToTargetNm,
    double BearingToTargetDeg,
    double AngleDiffDeg,
    double TargetSpeedKts,
    double BrakingLimitKts,
    double ArcSpeedLimitKts,
    bool OnArc,
    double NodeRequiredSpeedKts,
    double PathDeviationFt,
    double SegFromLat,
    double SegFromLon
);

/// <summary>
/// The ground navigator: the per-tick ground-steering contract the taxi / runway-exit / runway-crossing
/// phases drive. Drives an aircraft
/// along a resolved <see cref="TaxiRoute"/> over the filleted ground graph via closed-form playback over
/// <see cref="PathPrimitive"/>s (invariant I2 — during a curve, position and heading are both functions of
/// one scalar, so they cannot drift apart). Straight segments use pure-pursuit steering; fillet arcs play the
/// actual cubic Bézier by arc-length (<see cref="PathPrimitiveBezier"/>, ending exactly on the corner node);
/// synthesised slow-turns advance a closed-form circular integrator. Curve playback writes lat/lon/heading
/// directly from playback state. An aircraft that begins a curve <em>off</em> it — a residual cross-track at
/// a fillet entry, a snapshot restored mid-curve — keeps that displacement as one constant captured when the
/// primitive becomes current, added to every position the playback writes and faded out over a blend
/// distance sized from that offset (<see cref="ArcEntryBlendFt"/>, <see cref="MaxBlendTrackDeg"/>), so the
/// aircraft is driven back onto the painted line at a taxi-plausible sideways rate instead of being written
/// onto it in a single sub-tick; an offset past <see cref="MaxArcEntryOffsetFt"/> is refused outright. I2
/// still holds: position remains a pure function of the one progress scalar plus that constant. Any write
/// further than the integrator advanced is a teleport (<see cref="CheckNoTeleport"/>) — a throw in tests, a
/// logged error in the app. Speed comes from corner-speed limits — angle-based plus a turn-rate-feasibility
/// cap that slows the aircraft into bends too tight to track at the angle-only speed (see
/// <see cref="CornerSpeed"/>) — backward-propagated by kinematic braking, and capped by the lateral-accel
/// arc speed model.
///
/// <para>
/// The fillet generator emits a single arc per real taxiway corner, so the navigator follows clean arcs
/// with no chord-chain compensations. But corners <em>tighter</em> than the main-gear turn radius — ramp/apron
/// bends the fillet generator cannot widen, which stay sharp vertices between short straight segments —
/// still cannot be tracked by pure-pursuit at any allowed speed (the orbit radius v/ω exceeds the segment
/// scale). Those are rounded by the entry-alignment slow-turn, which fires for <em>any</em> corner past
/// <see cref="EntryAlignmentThresholdDeg"/> — a misaligned parking-out start or a tight mid-route ramp bend
/// — tracing a main-gear-turn-radius arc at walking pace. This is geometric corner-rounding.
/// </para>
///
/// <para>
/// Curved ramp taxiways (e.g. SFO CG) arrive as chains of ~15 ft straight chords with shallow bends. An
/// aircraft carrying taxi speed into such a chain overshoots a chord's to-node and pure-pursuit then
/// circles it. Two guards prevent that: <see cref="TickStraight"/> advances to
/// the next segment as soon as the aircraft's along-track projection passes the to-node (so an off-line
/// overshoot advances instead of circling), and <see cref="Tick"/> enforces a hard orbit invariant —
/// a single segment can never net <see cref="OrbitTurnLimitDeg"/> of turn (throws in tests; logs and
/// force-advances in the app).
/// </para>
///
/// <para>
/// Responsibilities: steer along each route segment; publish the speed the segment calls for; detect
/// per-segment arrival. The navigator never integrates speed itself — it writes
/// <see cref="ControlTargets.TargetSpeed"/> (and <see cref="ControlTargets.DesiredDecelRate"/> when it wants
/// a braking rate other than the category default) and <see cref="FlightPhysics"/> closes the gap at the
/// ground rates, so the braking curve planned here and the rate actually flown are the same number. Not
/// responsible for: route building, hold-short insertion, phase handoff, runway assignment.
/// </para>
/// </summary>
public sealed partial class GroundNavigator
{
    private static readonly ILogger SharedLog = SimLog.CreateLogger("GroundNavigator");

    /// <summary>The navigator's log: silent on a thread inside a dry run (<see cref="InDryRun"/>).</summary>
    private static ILogger Log => InDryRun ? NullLogger.Instance : SharedLog;

    /// <summary>Standard arrival threshold in nautical miles (~91 ft).</summary>
    public const double NodeArrivalThresholdNm = 0.015;

    /// <summary>Tight arrival threshold used on the last segment and before arcs (~1.8 ft).</summary>
    public const double FinalNodeArrivalThresholdNm = 0.0003;

    /// <summary>Distance at which the overshoot watchdog arms (~182 ft).</summary>
    private const double OvershootDetectionNm = 0.03;

    /// <summary>Speed floor below which the arc integrator refuses to advance (I7: no pivot-in-place).</summary>
    private const double ArcSpeedFloorKts = 0.1;

    /// <summary>
    /// Floor (ft) on the distance of travel over which an arc-entry offset is bled off — about twice a jet's
    /// main-gear turn radius, short enough that a small residual cross-track is gone well before a fillet's
    /// tight part. A larger offset stretches the blend past this floor instead of bleeding off faster, so the
    /// sideways rate stays taxi-plausible whatever the offset is (see <see cref="MaxBlendTrackDeg"/>).
    /// </summary>
    private const double ArcEntryBlendFt = 50.0;

    /// <summary>
    /// Largest angle (degrees) between the track the entry blend actually flies and the heading the playback
    /// writes. The blend moves the aircraft offset/blend sideways per foot driven, a track divergence of
    /// atan(offset/blend); a flat blend therefore implies 11° of sideslip at a 10 ft offset, which no ground
    /// vehicle flies, and trips <see cref="CheckNoTeleport"/> at an offset that depends on speed rather than
    /// on anything the geometry says. Stretching the blend to offset/tan(5°) holds the divergence at 5°, so
    /// the lateral step is at most tan 5°·ds ≈ 0.09·ds — always inside <see cref="TeleportToleranceFt"/>.
    ///
    /// <para>
    /// On an arc with less travel left than that, the cap yields: the blend is clamped to the distance
    /// remaining on the primitive so the offset is gone when playback reaches the to-node, which is the
    /// guarantee the Bézier playback exists for — the next segment starts on its centerline (a 12 ft offset
    /// over the 87.5 ft OAK 763→762 fillet implies 7.8°, not 5°). An offset large enough for that to matter
    /// is refused upstream by <see cref="MaxArcEntryOffsetFt"/>.
    /// </para>
    /// </summary>
    private const double MaxBlendTrackDeg = 5.0;

    /// <summary>
    /// Largest arc-entry offset (ft) the playback will blend off. Beyond it the aircraft is not merely off
    /// the painted line: the route started a curve it is not on (a primitive built from the wrong pose, a
    /// route picked up at the wrong segment), and no blend rate makes that drive legitimate. The capture
    /// refuses it — a throw under <see cref="ThrowOnTeleport"/>, an error log otherwise — and then blends
    /// anyway, because a live training session is never worth crashing.
    /// </summary>
    public const double MaxArcEntryOffsetFt = 100.0;

    /// <summary>
    /// Slack (ft) on the per-sub-tick displacement check: how much further than the arc integrator advanced
    /// the aircraft may be written before <see cref="CheckNoTeleport"/> calls it a teleport. Covers the
    /// entry-offset blend's own lateral contribution at normal taxi speeds and the great-circle-vs-curve
    /// rounding, without hiding a jump.
    /// </summary>
    private const double TeleportToleranceFt = 2.0;

    /// <summary>Refinement iterations for resolving a resumed Bézier's parameter from the live position.</summary>
    private const int BezierResumeIterations = 24;

    /// <summary>Polyline steps used to measure a resumed Bézier's travelled arc length.</summary>
    private const int BezierResumeArcLengthSteps = 32;

    /// <summary>
    /// Pure-pursuit look-ahead distance floor in feet on straight segments: the aircraft type's main-gear
    /// turn radius (<see cref="MainGearRadiusFt"/>). Pure pursuit commands the
    /// curvature 2·sin α / L toward the look-ahead point; a look-ahead shorter than the gear's own
    /// minimum radius asks for more curvature than the nose wheel can deliver, so a few feet of offset
    /// left by a corner became a ~20° steer and the nose hunted across the line (S2-OAK-2, SWA2600 off
    /// the OAK U/W corner). The floor also keeps the look-ahead point from collapsing onto the
    /// aircraft's foot-of-perpendicular when nearly stationary, which would leave steering undefined.
    /// </summary>
    private static double LookAheadFloorFt(AircraftCategory category, string? aircraftType) =>
        CategoryPerformance.MainGearTurnRadiusFt(category, aircraftType);

    /// <summary>
    /// Pure-pursuit look-ahead distance (ft) on a straight segment for a wanted <paramref name="reachFt"/>: clamped between
    /// the type's look-ahead floor (<see cref="LookAheadFloorFt"/>) and <see cref="LookAheadCapFt"/>. The floor wins: a type
    /// whose main-gear radius exceeds the cap (an A346, wheelbase ~108 ft) looks ahead its own radius, never shorter.
    /// </summary>
    internal static double LookAheadFt(AircraftCategory category, string? aircraftType, double reachFt)
    {
        double floorFt = LookAheadFloorFt(category, aircraftType);
        return Math.Clamp(reachFt, floorFt, Math.Max(floorFt, LookAheadCapFt));
    }

    /// <summary>
    /// The comfortable main-gear turn radius (ft) of the aircraft <paramref name="ctx"/> drives: its category's, raised to
    /// its type's wheelbase steering limit (<see cref="CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory, string?)"/>).
    /// </summary>
    private static double MainGearRadiusFt(PhaseContext ctx) => CategoryPerformance.MainGearTurnRadiusFt(ctx.Category, ctx.Aircraft.AircraftType);

    /// <summary>
    /// The ground yaw rate (deg/sec) the aircraft <paramref name="ctx"/> drives can hold at its current groundspeed, on its
    /// own radius.
    /// </summary>
    private static double GroundYawRateNow(PhaseContext ctx) =>
        CategoryPerformance.GroundYawRateAtSpeed(ctx.Category, ctx.Aircraft.AircraftType, ctx.Aircraft.GroundSpeed);

    /// <summary>
    /// Pure-pursuit look-ahead distance cap in feet on straight segments.
    /// Keeps the look-ahead from anticipating the next turn too aggressively
    /// on long straights; a type whose look-ahead floor exceeds it keeps the floor (<see cref="LookAheadFt"/>).
    /// Public because the fillet generator sizes its
    /// minimum navigable straight (<see cref="Data.Airport.Fillet.FilletConstants.MinSharedArmClearGapFt"/>)
    /// from it: a straight shorter than the look-ahead is an orbit trap.
    /// Under <see cref="TurnModel.Ramp"/> (not a helicopter) the straight steer's look-ahead rises to at least the ramp
    /// lag, the distance travelled while the nose-wheel ramps to full rate, and the cap with it (<see cref="StraightLookAheadFt"/>).
    /// </summary>
    public const double LookAheadCapFt = 50.0;

    /// <summary>
    /// Cross-track offset (feet) above which an aircraft whose establish-straight gate is armed (a pivot, a sharp corner or a
    /// start from rest, <see cref="ReacquireGateArms"/>) is "not established" on the segment centerline and re-acquires it at
    /// <see cref="ReacquireSpeedKts"/> before accelerating; back within it, the gate disarms. See
    /// <see cref="StraightTargetSpeed"/>.
    /// </summary>
    public const double ReacquireOffsetFt = 4.0;

    /// <summary>
    /// Speed cap (knots) while re-acquiring the centerline from a cross-track offset &gt; <see cref="ReacquireOffsetFt"/>
    /// with the gate armed. Holds a slow taxi so pure-pursuit converges onto the line without the over-speed overshoot
    /// (Boeing FCTM "roll straight, then add thrust"). It governs the from-rest spot-exit pivot, which has no incoming leg to
    /// round tangent; a straight entered at speed through a gentle node or off a rollout never arms it, so a few feet of
    /// offset on a gentle curve or after an early arrival at a gentle bend is steered out at taxi speed.
    /// </summary>
    public const double ReacquireSpeedKts = 5.0;

    /// <summary>
    /// Maximum total straight-run length (feet) between two bracketing turns for that run to count as a
    /// <em>short connector</em> — a lane change across parallel taxiways via a short cross taxiway (e.g. SFO
    /// A→F1→B, ~228 ft of straight F1 between the A/F1 and F1/B ~90° corners). At or below this a real crew
    /// flows through as one continuous low-speed maneuver rather than settling wings-level on the connector
    /// centerline and accelerating between the two turns (AC 120-74B; aviation-reviewed, ~connector
    /// center-to-center ≲ 250 ft for narrowbodies). The navigator holds <see cref="_connectorFlowSpeedKts"/>
    /// across such a run instead of surging up to the braking-curve ceiling and braking back down (issue
    /// #236). Above this a genuine straight segment exists and the normal accelerate-then-brake profile is
    /// correct.
    /// </summary>
    private const double ShortConnectorMaxLenFt = 250.0;

    /// <summary>
    /// Heading change (degrees) between two consecutive straight segments (or a fillet <see cref="GroundArc"/>
    /// segment) that marks a <em>turn</em> bracketing a short connector. Well above a chord-chain tessellation
    /// bend and below the ~90° lane-change corners. The connector's flow-speed cap is derived from the turn
    /// angle, so a gentle bracketing turn yields a high (no-op) cap and only genuinely sharp corners slow the
    /// transit — the length window alone never forces a slowdown.
    /// </summary>
    private const double ConnectorCornerThresholdDeg = 30.0;

    public int TargetNodeId { get; private set; }
    public double TargetLat { get; private set; }
    public double TargetLon { get; private set; }
    public double PrevDistToTarget { get; private set; } = double.MaxValue;

    public NavTickDiag? LastTickDiag { get; private set; }

    /// <summary>Maximum forward speed (kts) the navigator may command on straights; the owning phase sets it per category / expedite state.</summary>
    public double MaxSpeedKts { get; set; }

    /// <summary>
    /// The speed (kts) the navigator last asked for, before the conflict/airport <see cref="AircraftGroundOps.SpeedLimit"/>
    /// clamp: its straight, braking-curve and corner caps (a corner's speed in a corner). Null until it first publishes a
    /// speed — a fresh navigator, or one restored from a snapshot, which does not carry it.
    /// <para>
    /// Display-only: <see cref="GroundConflictDetector"/> reads it to tell a limit that is holding the aircraft below what it
    /// asks for (its yield label) from one it would not reach anyway. It feeds no speed, physics or command decision.
    /// </para>
    /// </summary>
    public double? RequestedSpeedKts { get; private set; }

    /// <summary>
    /// Minimum forward speed (kts) the navigator commands while following — a speed floor that overrides the
    /// internal braking curve, corner-speed caps, and re-acquire gate (but never the conflict/airport
    /// <see cref="AircraftState.GroundSpeedLimit"/> ceiling, which always wins for safety). Default 0 (no
    /// floor). <see cref="CrossingRunwayPhase"/> sets it to the runway-crossing speed so a cleared crossing
    /// is taken "without delay" (7110.65 §3-7-2) and never brakes toward a stop on the runway; it lowers the floor
    /// onto the taxi-rate curve to a binding stop within braking distance of the far-side slice end, and the crossing's
    /// own end where the crossing ends the route.
    /// </summary>
    public double MinSpeedKts { get; set; }

    /// <summary>
    /// Speed (kts) the navigator plans to arrive at the route's FINAL node with, instead of a stop. Default 0 —
    /// brake to a stop — which is what every caller but a cleared-for-takeoff taxi wants: <c>RunwayExitPhase</c>,
    /// <see cref="CrossingRunwayPhase"/>, <see cref="PushbackPhase"/> and a taxi to a gate or spot all end at
    /// rest. <see cref="TaxiingPhase"/> raises it to the category taxi-corner speed when a stored takeoff
    /// clearance has already cleared the destination-runway bar the route ends at, so the aircraft flows into
    /// the line-up at the speed that phase takes over at rather than braking to the bar and re-accelerating.
    /// Unlike <see cref="MinSpeedKts"/> this is not a floor: it only replaces the route-end stop in the speed
    /// plan, and every uncleared hold-short on the way still plans a stop.
    /// </summary>
    public double RouteEndSpeedKts { get; set; }

    /// <summary>
    /// Deceleration rate (kts/s) for the whole route: the braking curve to every corner, arc and stop, and the rate published
    /// to physics. Null = the category taxi decel rate (normal taxi/exit). <see cref="RunwayExitPhase"/> sets it to
    /// <see cref="CategoryPerformance.ExpediteExitDecelRate"/> for an expedited (<c>EXP</c>) exit, so the aircraft brakes at
    /// max effort through the turn-off and to the hold-short stop, and leaves it null otherwise.
    /// <see cref="TaxiingPhase"/> also sets it, to the same <see cref="CategoryPerformance.ExpediteExitDecelRate"/>, while
    /// the first uncleared bar ahead of its route has been flagged unable and the taxi rate cannot make its stop: that
    /// bar's stop has been moved forward to the point the aircraft can reach at the firm rate, and the whole curve onto it
    /// has to be planned at it. The rate then also governs every corner slowdown between the aircraft and that bar, which
    /// is harmless: the moved stop lies within one firm stopping distance, so any such slowdown is braked for at the firm
    /// rate anyway.
    /// </summary>
    public double? DecelRateKts { get; set; }

    /// <summary>
    /// Deceleration rate (kts/s) for the route's in-route slowdowns — corner and arc speeds — when set; null leaves them at
    /// <see cref="DecelRateKts"/>'s rate. Stops — the route end, and every bar ahead not cleared — are planned each on its own
    /// braking curve at <see cref="DecelRateKts"/>'s rate (the category taxi rate when null), and that rate is published
    /// whenever a stop's curve sets the target, so a softer or firmer slowdown rate never moves a stop. A bar's stop is dropped
    /// once the bar is cleared; the route-end stop never is. <see cref="RunwayExitPhase"/> sets it on the turn-off to the rate the
    /// rollout chose the exit with. Not serialized: the owning phase re-applies it before every tick and segment set-up.
    /// </summary>
    public double? SlowdownDecelRateKts { get; set; }

    /// <summary>
    /// True while every stop is planned on the braking curve the sub-ticked physics actually flies rather than the continuous
    /// v = √(2ad). Physics brakes before it moves, so each sub-tick of length dt covers its <em>end</em> speed times dt, and an
    /// aircraft whose speed this sub-tick is v and which brakes at a every sub-tick after comes to rest v²/2a + v·dt/2 from
    /// where the sub-tick began; the target is that distance's inverse, v = (−a·dt + √(a²dt² + 8ad)) / 2. The continuous
    /// curve read at the sub-tick's start asks a little more than a·dt of every sub-tick, which a plan at the hardest rate
    /// the aircraft has cannot give, so it falls further behind the curve each sub-tick and reaches the stop at speed.
    /// <see cref="TaxiingPhase"/> sets it while an unable bar's moved stop is flown at the firm rate, and
    /// <see cref="RunwayExitPhase"/> for the whole exit route (unless it rolls on into a stored taxi route, whose route-end
    /// stop at the tail-clear point is otherwise reached at speed). With <see cref="SlowdownDecelRateKts"/> set it applies to the
    /// stops of the split-rate plan; the slowdown curves stay continuous. Not serialized: the phase re-applies it before every
    /// tick.
    /// </summary>
    public bool PlansStopsOnSubTicks { get; set; }

    // Set by ComputeTargetSpeed when a stop's braking curve set the target while SlowdownDecelRateKts applies, so
    // PublishSpeed publishes the stop rate rather than the slowdown rate. Reset at the start of every tick.
    private bool _stopCurveBinds;

    public void SetTargetNodeId(int nodeId) => TargetNodeId = nodeId;

    /// <summary>
    /// Override the target position to the painted hold-short bar offset (the owning phase calls this
    /// after <see cref="SetupSegment"/> when stopping short of an uncleared hold-short). The arrival
    /// threshold depends on this position, so it is an explicit seam rather than a free setter. A stop is approached on
    /// the centreline, square to the bar, so when the current primitive is the straight a turn about holds on its offset
    /// line (<see cref="_turnAboutRollOutOffsetFt"/>), it drops the offset and re-lays the straight on the edge's centreline
    /// through the stop (<see cref="LayStraightSquareToStop"/>): a hold short issued while that line is held would otherwise
    /// aim at the bar from the offset line's start and stop skewed. The node turn laid from the offset line keeps the
    /// offset: the bar it aims at lies on a straight that does not follow a turn about.
    /// </summary>
    public void OverrideTargetPosition(PhaseContext ctx, double lat, double lon)
    {
        if ((_turnAboutRollOutOffsetFt > 0.0) && (_pendingSegmentPrimitive is null) && (_currentPrimitive is PathPrimitiveStraight held))
        {
            ReLayHeldStraightSquareToStop(ctx, new LatLon(lat, lon), new TrueHeading(held.BearingDeg));
        }

        // The overshoot check compares this sub-tick's distance to the target with the last one; across a move of the target
        // that is a distance to another point, and a stop moved further on (an unable bar's) would read as overshot and be
        // arrived at on the spot, from speed.
        if ((lat != TargetLat) || (lon != TargetLon))
        {
            PrevDistToTarget = double.MaxValue;
        }

        TargetLat = lat;
        TargetLon = lon;
    }

    // --- Internal state ---

    /// <summary>The compiled primitive for the current segment. Null until first <see cref="SetupSegment"/>.</summary>
    private PathPrimitive? _currentPrimitive;

    /// <summary>Test-only accessor for the currently-executing primitive.</summary>
    internal PathPrimitive? CurrentPrimitive => _currentPrimitive;

    /// <summary>
    /// Working arc-playback state: the aircraft's current compass bearing
    /// from the centre of <c>_currentPrimitive</c> when that primitive is a
    /// <see cref="PathPrimitiveSlowTurn"/>. Advanced each tick by <c>speed·dt/r</c>
    /// (signed by <see cref="PathPrimitiveSlowTurn.RightTurn"/>).
    /// </summary>
    private double _arcBearingFromCenterDeg;

    /// <summary>Remaining sweep in degrees; decreases monotonically to 0 as the arc completes.</summary>
    private double _arcRemainingSweepDeg;

    /// <summary>
    /// Bézier-playback parameter for the current <see cref="PathPrimitiveBezier"/>: 0 at the
    /// segment's from-node, 1 at its to-node. Advanced each tick by Δt = v·dt / |B'(t)|.
    /// </summary>
    private double _bezierT;

    /// <summary>Arc-length (ft) covered along the current Bézier so far, for the braking-curve remaining-distance estimate.</summary>
    private double _bezierTraveledFt;

    /// <summary>
    /// Travel (ft) physics has already driven the aircraft that arc playback has not yet played: a pass whose speed limit holds
    /// the aircraft (below <see cref="ArcSpeedFloorKts"/>) plays no step, but the step physics moved it on the sub-tick before is
    /// still owed, so the next pass that plays adds it to its own step instead of writing the aircraft back onto the point the
    /// playback lagged at. Zero once a step has played it, and at the start of every primitive (<see cref="BeginPrimitive"/>).
    /// </summary>
    private double _arcUnplayedFt;

    /// <summary>
    /// The aircraft's position minus the curve point the current arc primitive starts playing from, in
    /// degrees of latitude/longitude, captured once when that primitive becomes current
    /// (<see cref="BeginPrimitive"/>). Arc playback adds it to every position it writes, faded out linearly
    /// over <see cref="ArcEntryBlendFt"/> of travel, so an aircraft that enters an arc off the painted line
    /// — a residual cross-track at a fillet entry, a snapshot restored mid-curve — is steered back onto the
    /// curve as it drives rather than being written onto it in one sub-tick. Zero on straights and on a
    /// slow-turn built from the aircraft's own pose.
    /// </summary>
    private double _arcEntryOffsetLatDeg;
    private double _arcEntryOffsetLonDeg;

    /// <summary>
    /// Distance (ft) the aircraft has travelled on the current arc primitive since
    /// <see cref="_arcEntryOffsetLatDeg"/> was captured — lead-in and curve alike. The blend fades over
    /// <see cref="ArcEntryBlendFt"/> of it. Kept separate from <see cref="_bezierTraveledFt"/>, which measures
    /// curve arc-length from the from-node and keys the arc's speed profile (<see cref="ArcProfileLimitKts"/>).
    /// </summary>
    private double _arcEntryTravelledFt;

    /// <summary>
    /// Distance (ft) of travel over which the current arc primitive's entry offset is faded out, computed
    /// once from that offset when it is captured: <see cref="ArcEntryBlendFt"/> for a small one, stretched to
    /// offset/tan(<see cref="MaxBlendTrackDeg"/>) for a larger one so the implied track stays within
    /// <see cref="MaxBlendTrackDeg"/> of the heading the playback writes, then clamped to the travel the
    /// primitive has left so the offset is always gone by its to-node.
    /// </summary>
    private double _arcEntryBlendFt = ArcEntryBlendFt;

    /// <summary>
    /// Distance (ft) still to be driven up the current Bézier's entry tangent before its curve starts. A
    /// segment can become current while the aircraft is still short of the curve's start point along that
    /// tangent (a straight that handed off early, a route picked up behind its first node); that shortfall is
    /// distance the aircraft has not driven yet, so playback drives it — rolling straight up the tangent at
    /// the sub-tick's own <c>v·dt</c> — instead of blending it away, which would hand the aircraft ground
    /// speed it never had. Zero whenever the playback is on the curve itself.
    /// </summary>
    private double _bezierLeadInRemainingFt;

    /// <summary>
    /// True from the moment an arc primitive becomes current until its first tick, which is where the entry
    /// state is actually captured. Phases run <em>before</em> physics, so the position at that first tick
    /// already carries the previous sub-tick's physics step along the old heading; capturing at install time
    /// instead would freeze the pre-step position into the offset and the first write would undo that step —
    /// an apparent jump of up to 2·v·dt at every straight→arc transition.
    /// </summary>
    private bool _arcEntryPending;

    /// <summary>
    /// Anchor of the current segment's line: pure-pursuit steering, along-track advance and cross-track all
    /// project onto it. Re-anchored on the aircraft for a free-space leg (see
    /// <see cref="ReanchorFreeSpaceLine"/>).
    /// </summary>
    private double _segmentFromLat;
    private double _segmentFromLon;

    /// <summary>
    /// Required ground speed at the current target node. 0 for stop targets
    /// (uncleared hold-shorts, last segment of route). For transit nodes,
    /// computed from the turn angle to the next segment via
    /// <see cref="CategoryPerformance.CornerSpeedForAngle"/>.
    /// </summary>
    private double _currentNodeRequiredSpeed;

    /// <summary>
    /// Outbound bearing of the next segment, for the pre-turn blend on
    /// straight approaches. Null when there is no next segment or when the
    /// current target is a stop.
    /// </summary>
    private double? _nextSegmentBearing;

    /// <summary>
    /// The route beyond the target node, as far as the ramped straight steer's look-ahead walks past it
    /// (<see cref="PastNodeSteerDeg"/>): the segments after the current one, up to <see cref="RouteWalkMaxFt"/>, ending at the
    /// route end or before the first corner beyond the target sharper than <see cref="EntryAlignmentThresholdDeg"/>, from the
    /// route alone. Set by <see cref="BuildSpeedConstraints"/> alongside <see cref="_nextSegmentBearing"/> under every turn
    /// model, so every rebuild (set-up, restore, refresh) lands on the same legs; only the ramped steer reads it, judging the
    /// corner at the target against the line flown each tick. Null at a stop target and on the last segment.
    /// </summary>
    private List<RouteWalkLeg>? _routeWalkLegs;

    /// <summary>
    /// The route the look-ahead walks past the target node (<see cref="_routeWalkLegs"/>); a test clears it to fly the steer
    /// past the node without the walk.
    /// </summary>
    internal IReadOnlyList<RouteWalkLeg>? RouteWalkLegs
    {
        get => _routeWalkLegs;
        set => _routeWalkLegs = value?.ToList();
    }

    /// <summary>
    /// True when the immediately-following route segment is a
    /// <see cref="GroundArc"/> (fillet, junction, etc.). Used by
    /// <see cref="TickStraight"/> to switch to the tight arrival threshold —
    /// the loose 91 ft threshold would fire with the aircraft still a
    /// visible distance from the arc's entry node, and the next
    /// <see cref="TickBezier"/> would then write position directly from curve
    /// state (invariant I2), producing a visible teleport. Set by
    /// <see cref="BuildSpeedConstraints"/> alongside <see cref="_nextSegmentBearing"/>.
    /// </summary>
    private bool _nextSegmentIsArc;

    /// <summary>
    /// True when the immediately-following route segment is shorter than the loose arrival threshold
    /// (typically a virtual tail-clear stub past a hold-short, or a short fillet sub-segment). Used by
    /// <see cref="TickStraight"/> to switch to the tight arrival threshold: arriving loosely (~91 ft early)
    /// onto a segment that is itself only ~10-20 ft long places the aircraft most of the loose threshold
    /// <em>off</em> that segment's centerline, which trips the establish-straight re-acquire gate into a
    /// needless crawl to the stop. Arriving tight keeps the aircraft on the short segment's line so it
    /// brakes straight to the node. Set by <see cref="BuildSpeedConstraints"/>.
    /// </summary>
    private bool _nextSegmentIsShort;

    /// <summary>
    /// True when the current straight segment is part of a <em>short connector</em> — a straight run
    /// bracketed by two fillet corner arcs within <see cref="ShortConnectorMaxLenFt"/> (a lane change across
    /// parallel taxiways, e.g. SFO A→F1→B). While set, <see cref="ComputeTargetSpeed"/> caps the target to
    /// <see cref="_connectorFlowSpeedKts"/> so the aircraft flows through at a steady low speed instead of
    /// accelerating on the short straight and braking back down for the next turn (issue #236). Recomputed
    /// each <see cref="BuildSpeedConstraints"/> from the route, so it round-trips through a snapshot for free.
    /// </summary>
    private bool _onShortConnector;

    /// <summary>
    /// Speed cap (knots) held across a <see cref="_onShortConnector"/> run: the higher of the two bracketing
    /// corner arcs' <see cref="GroundArc.MaxSafeSpeedKts"/> — the aircraft flows through at the gentler
    /// corner's speed rather than surging. <see cref="double.MaxValue"/> (no cap) when not on a short connector.
    /// </summary>
    private double _connectorFlowSpeedKts = double.MaxValue;

    /// <summary>
    /// Cornering-speed profile of the <em>current</em> segment when it is a corner <see cref="GroundArc"/>,
    /// measured from the segment's from-node (<see cref="OrientedProfile"/>). The braking-curve planner only
    /// treats an arc's speed as a <em>future</em> braking target (an approach limit at its entry), so once the
    /// aircraft is on a long arc — entered slow, next corner far ahead — nothing else holds it to the arc's
    /// cornering speed and it accelerates toward taxi max mid-arc (the issue #236 surge, relocated onto the arc
    /// once the pathfinder routes over it). <see cref="ComputeTargetSpeed"/> therefore caps the target by the
    /// local cornering speed ahead along the curve, each sample reached on the braking curve — never faster
    /// than the painted radius allows where the aircraft is, slowing in time for a tighter stretch further on,
    /// and not held at the tightest point's speed over a gentle sweep. The visible consequence: the aircraft
    /// may accelerate along a fillet whose entry is gentle, bounded by the arc's whole-turn angle-comfort
    /// ceiling (see <see cref="GroundArc.SafeSpeedForRadiusKts"/>) and by how much curve is left to do it
    /// in. Null when the current segment is not an arc. Recomputed each <see cref="BuildSpeedConstraints"/>,
    /// so it round-trips through a snapshot for free.
    /// </summary>
    private IReadOnlyList<GroundArc.SpeedSample>? _currentArcProfile;

    /// <summary>
    /// The braking-curve ceiling (kts) the last <see cref="ComputeTargetSpeed"/> of this tick computed, carried into
    /// the tick's <see cref="NavTickDiag"/>; <see cref="double.MaxValue"/> (unset) when this tick computed none, since
    /// every tick path clears it first (<see cref="ResetDiagCaps"/>). Diagnostic only: no speed is derived from it.
    /// </summary>
    private double _diagBrakingLimitKts = double.MaxValue;

    /// <summary>
    /// The current fillet arc's cornering-speed cap (kts) the last <see cref="ComputeTargetSpeed"/> of this tick
    /// computed, carried into the tick's <see cref="NavTickDiag"/>; <see cref="double.MaxValue"/> (unset) off an arc
    /// or when this tick computed none. Diagnostic only: no speed is derived from it.
    /// </summary>
    private double _diagArcCapKts = double.MaxValue;

    /// <summary>
    /// Net signed heading change (degrees) accumulated since the current segment was set up. Reset to 0
    /// whenever a primitive begins (<see cref="SetupSegment"/> or the entry-alignment→real-segment swap)
    /// and incremented each tick by the signed heading delta. Backstops the orbit invariant
    /// (<see cref="OrbitTurnLimitDeg"/>): a single segment's playback can never net a full circle —
    /// an arc sweeps &lt;180° (admissibility), a slow-turn &lt;180°, a straight ~0° — so reaching ±360°
    /// without advancing means the navigator is circling a node it cannot converge on (a pure-pursuit
    /// orbit). See the throw in <see cref="Tick"/>.
    /// </summary>
    private double _cumulativeTurnSinceAdvanceDeg;

    /// <summary>
    /// The heading at the end of the previous navigator tick, kept only where physics steers (<see cref="RampSteers"/>): there
    /// physics turns the nose between navigator ticks, and <see cref="OrbitLimitReached"/> counts that turn from here. Null
    /// after construction and wherever physics does not steer; a snapshot saves it with the playback, so a restore resumes
    /// counting where the live run would.
    /// </summary>
    private double? _headingAfterLastTickDeg;

    /// <summary>
    /// Whether a nudge published the next segment's bearing as the target this tick (<see cref="Nudge"/>); cleared at the
    /// start of each <see cref="Tick"/>. <see cref="ReleaseHeadingHold"/> leaves such a target for physics.
    /// </summary>
    private bool _nudgedThisTick;

    /// <summary>
    /// Hard ceiling on net turn within a single segment before the navigator is declared to be orbiting.
    /// A full circle (360°) is unreachable by any legitimate single-segment maneuver, so crossing it is a
    /// definitive pure-pursuit orbit — surfaced as a hard failure rather than an indefinite crawl.
    /// </summary>
    private const double OrbitTurnLimitDeg = 360.0;

    /// <summary>
    /// When true, a detected orbit (<see cref="OrbitTurnLimitDeg"/>) throws so the failure is impossible to
    /// miss. The test assembly's module initializer sets this so every test that drives an aircraft into a
    /// pure-pursuit orbit fails hard with an actionable message. In the shipping app it stays false: an
    /// orbit is logged as an error and recovered by force-advancing past the unconvergeable node, never
    /// crashing a live training session.
    /// </summary>
    public static bool ThrowOnOrbit { get; set; }

    /// <summary>
    /// When true, an arc primitive writing the aircraft further than it drove in one sub-tick
    /// (<see cref="CheckNoTeleport"/>) throws so the failure is impossible to miss. The test assembly's
    /// module initializer sets this so every test that snaps an aircraft across the ground fails hard with
    /// an actionable message. In the shipping app it stays false: the jump is logged as an error and the
    /// aircraft carries on, never crashing a live training session.
    /// </summary>
    public static bool ThrowOnTeleport { get; set; }

    /// <summary>
    /// Rounding radius (ft) for the corner at the END of the current segment — adaptive: tightened from the
    /// comfortable main-gear turn radius toward the tight-turn floor when the approach/departure legs are shorter
    /// than the comfortable tangent length (two close junctions), so the corner-rounding arc still exits on
    /// the outgoing centerline instead of finishing wide and forcing a pure-pursuit re-acquisition. Set in
    /// <see cref="BuildSpeedConstraints"/>; read by <see cref="TickStraight"/>'s arrival threshold. The
    /// entry-alignment arc computes its own radius from the route directly (restore-safe), using the same
    /// <see cref="AdaptiveCornerRadiusFt"/> rule.
    /// </summary>
    private double _cornerRoundingRadiusFt = CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory.Jet);

    /// <summary>
    /// Speed constraints from future segments, each as a tuple of:
    /// (path distance from current target, required speed at that point, node id, whether it is the stop for a bar).
    /// Computed during <see cref="SetupSegment"/> via forward-walk + backward-
    /// propagation, mirroring V1's approach but populated directly from
    /// <see cref="TaxiRouteSegment"/> iteration. A bar stop is dropped once its bar is cleared; every other constraint,
    /// the route-end stop included, always applies.
    /// </summary>
    private readonly List<(double PathDistNm, double RequiredSpeedKts, int NodeId, bool IsBarStop, bool IsArcEntry)> _speedConstraints = [];

    /// <summary>
    /// Heading-misalignment threshold (deg) above which a new segment gets a
    /// pre-segment slow-turn from the aircraft's current pose to the segment's
    /// start tangent. Without this, an arc primitive's first <see cref="TickBezier"/>
    /// would write the arc tangent into <c>TrueHeading</c> directly, snapping
    /// a stationary aircraft (e.g. just after pushback) to the route start
    /// direction. The slow-turn lets the aircraft taxi forward at the
    /// turn-rate-limited speed for the main-gear turn radius
    /// (<see cref="CategoryPerformance.TurnRateLimitedSpeedKts"/>, 3.10 kt for a jet's 25 ft radius at 12 °/s) while
    /// gradually rotating through a real arc geometry — no in-place pivot, no snap.
    ///
    /// <para>
    /// The threshold catches the OAK GA3 case (TWY801 at hdg 290°, segBrg 209°,
    /// delta 80.9°) where the pure-pursuit lookahead loop diverges: at low
    /// speed the lookahead point shifts faster than the aircraft can turn to
    /// chase it, producing an orbit. The same divergence happens mid-route
    /// when the synthesised slow-turn at a sharp corner fails to engage —
    /// either because the post-corner segment is too short for the clamped
    /// main-gear-min radius (OAK GA15 corner #472: 95° turn, availIn 8.4 ft,
    /// availOut 55 ft), or because the aircraft drifted off the planned
    /// tangent line by more than the strict-geometry tolerance. Entry-
    /// alignment is the safety net: any segment with a starting heading
    /// delta above the threshold gets a slow-turn at the segment-start node
    /// regardless of route position, and any segment with a smaller delta
    /// proceeds directly to the real primitive. Normal corners are below this
    /// threshold by construction (fillet arcs split sharp turns into
    /// multiple sub-segments each well under it).
    /// </para>
    /// </summary>
    /// <remarks>
    /// Public because the pathfinder's Fastest cost prices a straight-to-straight bend the way this
    /// navigator flies it: sharper than this and the corner is a main-gear-turn-radius slow-turn.
    /// </remarks>
    public const double EntryAlignmentThresholdDeg = 45.0;

    /// <summary>
    /// An entry sharper than this (deg) is a reversal, not a corner. The pathfinder refuses any junction whose
    /// heading change exceeds <see cref="Data.Airport.Pathfinding.CategoryLimits.MaxHeadingChangeDeg"/>, which rises with
    /// the category's turn radius (135° for a jet, 145° turboprop, 155° piston), so no routed corner can start this far off
    /// the segment's tangent — only the first-edge exemption, which lets a route leave from wherever the aircraft happens
    /// to stand, and exit routes, which are built off the runway rather than from the pathfinder, produce one. The aircraft
    /// is turning around rather than rounding a corner, and which way round it turns is free to choose: both sides reach the
    /// same tangent, and at exactly 180° the short way is a coin flip. A corner arriving from a runway leg — a runway exit
    /// onto an acute crossing taxiway — is the one exception: it is rounded, never turned about
    /// (<see cref="BuildTaxiwayTurnAbout"/>).
    /// </summary>
    internal const double ReversalEntryThresholdDeg = 135.0;

    /// <summary>
    /// A straight→straight corner sharper than this (deg) is treated as an UNFILLETED kink: the fillet
    /// generator leaves GeoJSON shape-point doglegs and non-arcable junctions unsmoothed, so they arrive
    /// as two consecutive straight segments meeting at a sharp angle with no Bézier between them. At the
    /// low corner speed such a kink orbits under pure-pursuit (the turn-rate-limited heading can't track
    /// the offset before the look-ahead bearing swings away). Below it, a straight→straight bend is a gentle
    /// corner or a chord-chain tessellation (≪1° per bend) that pure-pursuit tracks fine. See issue #213
    /// (OAK taxiway G, node 360 — a 32° dogleg ~22 ft past the 28R exit fillet).
    /// </summary>
    private const double UnfilletedKinkGeometryThresholdDeg = 28.0;

    /// <summary>
    /// Reduced <see cref="EntryAlignmentThresholdDeg"/> applied at an unfilleted kink
    /// (<see cref="UnfilletedKinkGeometryThresholdDeg"/>): round the kink with the entry-alignment slow-turn
    /// whenever the aircraft still enters this far off the new segment's tangent, even though the heading
    /// delta is below the 45° gate (the pre-turn blend off the short incoming leg only takes out part of the
    /// turn). A near-aligned entry (below this) is left to pure-pursuit.
    /// </summary>
    private const double UnfilletedKinkAlignmentThresholdDeg = 20.0;

    /// <summary>
    /// Turn angles at or below this are treated as collinear chords (arc tessellation, dead-straight
    /// legs): no meaningful corner, and the turn-rate feasibility cap's <c>1/θ</c> term would blow up.
    /// Above it, <see cref="CornerSpeed"/> applies the feasibility cap — including the shallow (sub-30°)
    /// bends a chord-chain ramp curve is built from, which the angle cap alone would wave through at full
    /// taxi speed.
    /// </summary>
    internal const double NearCollinearAngleDeg = 1.0;

    /// <summary>
    /// When entry-alignment is active, this holds the segment's real primitive,
    /// to be swapped in once the alignment slow-turn completes. Null when no
    /// entry alignment is in progress.
    /// </summary>
    private PathPrimitive? _pendingSegmentPrimitive;

    /// <summary>
    /// True while an entry-alignment turn onto the current segment is pending or playing: the slow-turn rounds the
    /// aircraft onto the segment, and the segment's own primitive waits behind it.
    /// </summary>
    internal bool IsEntryAligning => _pendingSegmentPrimitive is not null;

    /// <summary>
    /// True while the current segment is the route's first and starts at a virtual node — a free-space leg (the approach
    /// leg <see cref="Data.Airport.TaxiApproachLeg"/> prepends, a ramp-lane cut) rather than a painted edge. Such a leg's
    /// line is anchored at the aircraft itself, not at a node the layout holds, so it is re-anchored on the live position
    /// when the straight takes over. A virtual node further along the route is an ordinary route point: its corner is
    /// rounded onto the segment's line and the line stays anchored at that node, unless a node-aimed reversal entered the
    /// leg, which re-anchors any leg (<see cref="_entryArcAimedAtNodeOffRealLeg"/>).
    /// </summary>
    private bool _segmentFromIsVirtual;

    /// <summary>
    /// The route the active node-aimed entry-alignment arc was built from, held so the legs the arc is aimed past
    /// can be retired, and a fillet it rolls out onto handed over on the aimed line, when it completes. Null when no
    /// entry alignment is in progress or the active one is aimed at a bearing.
    /// </summary>
    private TaxiRoute? _alignmentRoute;

    /// <summary>
    /// The segment whose to-node the active node-aimed alignment arc — free-space or reversal — is aimed at,
    /// whether that is the segment being aligned onto or one beyond it. -1 when the arc is aimed at a bearing.
    /// When that segment is a fillet, the arc rolls out on the straight line to the fillet's far end rather than
    /// on the curve, so it is handed over on that line (<see cref="InstallAimedLineOverFillet"/>).
    /// </summary>
    private int _nodeAimSegmentIndex = -1;

    /// <summary>
    /// True while the current primitive is the straight <see cref="InstallAimedLineOverFillet"/> laid over a fillet
    /// segment. Round-trips through the snapshot so a restore mid-way along it rebuilds the straight, not the curve
    /// the aircraft is not standing on.
    /// </summary>
    private bool _onAimedLineOverFillet;

    /// <summary>
    /// The from-node of the fillet <see cref="_onAimedLineOverFillet"/> is flying as the aimed line; null when no aimed
    /// line is being flown. Round-trips with it, so the restore rebuilds the line only on the fillet it was laid over.
    /// </summary>
    private int? _aimedLineFilletFromNodeId;

    /// <summary>
    /// The segment whose to-node the active node-aimed alignment arc — free-space or reversal — is aimed at,
    /// when that lies BEYOND the segment being aligned onto. The legs in between are shorter than the arc, so
    /// the aircraft rolls out past them: they retire when the arc completes rather than being steered back to.
    /// -1 when the arc is aimed at the current segment's own to-node or at a bearing.
    /// </summary>
    private int _aimedPastThroughSegmentIndex = -1;

    /// <summary>
    /// True while the active entry-alignment arc is a REVERSAL aimed at a route node off a painted leg. The arc
    /// rolls out on the line from where it ends to that node, which is not the leg's own line — the aircraft has
    /// swept a turning diameter clear of the from-node it started at — so the straight that follows is anchored
    /// on the live position like a free-space leg (<see cref="ReanchorFreeSpaceLine"/>). Steering onto the leg's
    /// own line instead sends pure pursuit back toward a from-node the aircraft has already turned its back on,
    /// adding rotation the reversal had just finished paying for.
    /// </summary>
    private bool _entryArcAimedAtNodeOffRealLeg;

    /// <summary>
    /// The reversal arc of a turn about on a taxiway (<see cref="BuildTaxiwayTurnAbout"/>), held while the jog that centres
    /// it on the centreline plays, and swapped in when the jog completes. Null when no jog is playing. Round-trips through
    /// the snapshot (<see cref="GroundNavigatorPlaybackDto.PendingTurnAboutArc"/>), so a restore mid-jog goes on into the
    /// same reversal.
    /// </summary>
    private PathPrimitiveSlowTurn? _pendingTurnAboutArc;

    /// <summary>
    /// The primitive now playing is the reversal of a turn about on a taxiway (<see cref="BuildTaxiwayTurnAbout"/>), so the
    /// yaw that re-acquires the next bearing as it completes is limited on its own tight radius
    /// (<see cref="CategoryPerformance.GroundYawRateOnRadius"/>) rather than the comfortable main-gear one. False while the
    /// jog that centres the reversal plays: the jog hands straight on to the reversal, which starts on the jog's own exit
    /// tangent, with no nudge between the two. Round-trips through the snapshot
    /// (<see cref="GroundNavigatorPlaybackDto.TurnAboutReversalPlaying"/>), so a restore that lands mid-reversal goes on to
    /// the same nudge the run that was never interrupted would take.
    /// </summary>
    private bool _turnAboutReversalPlaying;

    /// <summary>
    /// The turn-about reversal now playing rolls out on its taxiway edge's own bearing, off the centreline (a turning radius
    /// after the jog, a diameter for a helicopter), toward a node where the route then turns to that same side. When it
    /// completes, the straight to the node is laid along that bearing to abeam the node
    /// (<see cref="TryLayTurnAboutRollOutLine"/>) instead of re-anchored on the node itself: steering out to the
    /// centreline only to turn back in at the node is yaw the turn about has no use for. Round-trips through the snapshot
    /// (<see cref="GroundNavigatorPlaybackDto.TurnAboutRollsOutAlongEdge"/>).
    /// </summary>
    private bool _turnAboutRollsOutAlongEdge;

    /// <summary>
    /// The turn about now playing (its jog, then its reversal) rolls out on its taxiway edge's own bearing rather than
    /// re-aimed past the bend, so when the reversal completes and the straight after it ends in a stop, that straight is
    /// laid on the centreline through the stop (<see cref="TryLayTurnAboutRollOutLine"/>) instead of on the chord from the
    /// off-centre roll-out to the stop. Round-trips through the snapshot
    /// (<see cref="GroundNavigatorPlaybackDto.TurnAboutReversalOnEdgeBearing"/>).
    /// </summary>
    private bool _turnAboutReversalOnEdgeBearing;

    /// <summary>
    /// The straight now playing is laid on the centreline through a stop after a turn about
    /// (<see cref="LayStraightSquareToStop"/>): in its last look-ahead window it is steered along the line past the stop
    /// rather than at the stop itself, so a residual offset re-acquiring the centreline does not become the heading the
    /// aircraft stops on. Round-trips through the snapshot (<see cref="GroundNavigatorPlaybackDto.TurnAboutSquareStopLine"/>).
    /// </summary>
    private bool _turnAboutSquareStopLine;

    /// <summary>
    /// How far (ft) the straight a turn about holds on its roll-out bearing runs inside the coming turn, off the segment's
    /// centreline (<see cref="TryLayTurnAboutRollOutLine"/>), kept through the node turn that straight ends in. Zero on
    /// every other straight and turn. On the straight it moves the arrival point so the node turn is laid tangent to the
    /// outgoing centreline from the offset line (<see cref="OffsetLineArrivalThresholdNm"/>); through the node turn it
    /// stops the end-of-arc nudge toward the bearing after the outgoing segment, which would turn the aircraft off the
    /// centreline the arc has just put it on. Round-trips through the snapshot
    /// (<see cref="GroundNavigatorPlaybackDto.TurnAboutRollOutOffsetFt"/>).
    /// </summary>
    private double _turnAboutRollOutOffsetFt;

    /// <summary>
    /// The brake leg a rolling aircraft flies before its turn about on a taxiway (<see cref="PlanRollingTurnAbout"/>): the heading
    /// held straight on <see cref="TurnAboutBrakeLeg.BearingDeg"/>, braking at <see cref="TurnAboutBrakeLeg.DecelRateKts"/> to the
    /// pivot speed by <see cref="TurnAboutBrakeLeg.EndPoint"/>, the pose the turn about now current (its jog, or its reversal
    /// alone) was solved from. Null on every other primitive. Round-trips through the snapshot
    /// (<see cref="GroundNavigatorPlaybackDto.TurnAboutBrake"/>), so a restore mid-brake goes on braking to the same pose.
    /// </summary>
    private TurnAboutBrakeLeg? _turnAboutBrake;

    /// <summary>A rolling aircraft's brake leg before its turn about (<see cref="_turnAboutBrake"/>).</summary>
    /// <param name="EndPoint">Where the turn about was solved from: the aircraft reaches its pivot speed there.</param>
    /// <param name="BearingDeg">The heading (deg true) held straight while braking.</param>
    /// <param name="PivotKts">The turn about's pivot speed (<see cref="CategoryPerformance.TurnAboutSpeedKts"/>).</param>
    /// <param name="DecelRateKts">The brake rate (kts/s): the gentlest of <see cref="RollingTurnAboutBrakeRates"/> that leaves room.</param>
    internal sealed record TurnAboutBrakeLeg(LatLon EndPoint, double BearingDeg, double PivotKts, double DecelRateKts);

    /// <summary>
    /// How far above its pivot speed (kts) a rolling aircraft's turn about may begin: the physics overshoot within one
    /// sub-tick. The brake leg ends, and the turn about begins, once the speed is down to the pivot speed plus this.
    /// </summary>
    internal const double TurnSpeedOvershootKts = 0.2;

    /// <summary>How near (ft) the brake leg's end point the aircraft must be, at its pivot speed, for the turn about to begin.</summary>
    private const double BrakeEndToleranceFt = 1.0;

    /// <summary>
    /// The stop an aircraft makes, and holds at, when it has no room to turn about on its taxiway: a rolling one
    /// (<see cref="HoldUnableToTurnAbout"/>) with the heading held straight on <see cref="TurnAboutHold.BearingDeg"/>, braking at
    /// <see cref="TurnAboutHold.DecelRateKts"/> to a stop at <see cref="TurnAboutHold.StopPoint"/>; one at rest, or creeping at up
    /// to its pivot speed, whose turn about would carry a part past a runway's hold line (<see cref="HoldUnableFromRest"/>), the
    /// same way on its own heading. Held there until a new
    /// clearance replaces the route. Null otherwise. Round-trips through the snapshot
    /// (<see cref="GroundNavigatorPlaybackDto.TurnAboutHold"/>), so a restore neither re-plans the stop nor says unable again.
    /// </summary>
    private TurnAboutHold? _turnAboutHold;

    /// <summary>An aircraft's stop when it has no room to turn about (<see cref="_turnAboutHold"/>).</summary>
    /// <param name="StopPoint">Where the aircraft comes to rest.</param>
    /// <param name="BearingDeg">The heading (deg true) held straight while it stops.</param>
    /// <param name="DecelRateKts">The brake rate (kts/s): the taxi rate when that stops it short enough, else the firm rate.</param>
    /// <param name="Taxiway">The taxiway it has no room to turn about on, named in its unable; null when it stands on none.</param>
    /// <param name="Runway">
    /// The runway whose hold line a turn about would have carried a part past, as its unable names it ("28R"); null when the
    /// stop is not at a runway bar, or its overrun holds short of no runway.
    /// </param>
    /// <param name="UnableSaid">Whether it has said unable (<see cref="SayUnableToTurnAbout"/>), on the stop's first tick.</param>
    private sealed record TurnAboutHold(LatLon StopPoint, double BearingDeg, double DecelRateKts, string? Taxiway, string? Runway, bool UnableSaid);

    /// <summary>The most (deg) a turn-about arc turns between the poses its hold-line footprint is sampled at (<see cref="ArcCrossing"/>).</summary>
    private const double FootprintSampleDeg = 5.0;

    /// <summary>The furthest (ft) apart the poses a straight's hold-line footprint is sampled at lie (<see cref="StraightCrossing"/>).</summary>
    private const double FootprintSampleFt = 5.0;

    /// <summary>
    /// The sharpest bend (deg) from the occupied edge onto the edge beyond the node ahead that still counts as its straight
    /// continuation, which a rolling turn about with no room before that node or at it rolls on to.
    /// </summary>
    public const double ContinuationMaxBendDeg = 30.0;

    /// <summary>
    /// How far (ft) past the target node the route walk of the past-node steer reaches (<see cref="_routeWalkLegs"/>): well
    /// beyond the longest look-ahead, the ramp lag at the fastest taxi.
    /// </summary>
    private const double RouteWalkMaxFt = 300.0;

    /// <summary>
    /// The primitive and playback state a snapshot carried (<see cref="FromSnapshot"/>), waiting for the owning phase's first
    /// <see cref="SetupSegment"/> to resume it (<see cref="TryResumeRestoredPlayback"/>). Dropped by that set-up whether it
    /// resumes or not, and by the first <see cref="Tick"/>, so it never reaches a later segment.
    /// </summary>
    private GroundNavigatorPlaybackDto? _restoredPlayback;

    /// <summary>
    /// Whether <see cref="_restoredPlayback"/> came from the owning phase re-planning its own route (<see cref="ForReplan"/>) rather
    /// than from a snapshot restore. A re-plan may no longer have the segment the playback was saved on, so its drop is logged at
    /// Debug, where a restore's is a Warning.
    /// </summary>
    private bool _restoredForReplan;

    /// <summary>
    /// The from-node of the segment the current primitive plays (the segment last set up, or the fillet an aimed line is laid
    /// over), snapshotted with the playback so a resume can check both ends.
    /// </summary>
    private int _segmentFromNodeId;

    /// <summary>
    /// Whether the current target node carries a hold-short in the route, cleared or not: the aircraft arrives at it exactly
    /// (<see cref="StraightArrivalThresholdNm"/>), so a cleared crossing hands off at the bar, not up to the loose threshold
    /// short of it. Set by every <see cref="BuildSpeedConstraints"/>; unlike a stop target it leaves the required speed alone.
    /// </summary>
    private bool _targetHasHoldShort;

    /// <summary>
    /// Whether the establish-straight gate is armed on the current straight (<see cref="ReacquireGateArms"/>): decided once per
    /// straight, by a fresh <see cref="SetupSegment"/>, from how the aircraft reached it; a mid-segment re-plan
    /// (<see cref="RefreshSpeedConstraints"/>), the restore resume and the aimed-line rebuild keep the decision already made.
    /// Cleared once the aircraft is within <see cref="ReacquireOffsetFt"/> of the segment line.
    /// </summary>
    private bool _reacquireArmed;

    /// <summary>
    /// The chord chain around the current straight (<see cref="BuildChordChain"/>): the previous chord where the current
    /// segment's from-node leads (<see cref="ChordChainPursuit.LeadNodes"/>), the current one (at
    /// <see cref="_chordChainCurrent"/>), then the walk's straight legs through leading nodes and collinear splits. Rebuilt by
    /// every <see cref="BuildSpeedConstraints"/> from the route, so a restore rebuilds it. Null on an arc and where no lead
    /// applies (<see cref="BuildChordChain"/>).
    /// </summary>
    private List<ChordChainPursuit.Chord>? _chordChain;

    /// <summary>The index of the current straight in <see cref="_chordChain"/>.</summary>
    private int _chordChainCurrent;

    /// <summary>How far (ft) along <see cref="_chordChain"/> the current straight starts: the chords before it, summed at set-up.</summary>
    private double _chordChainCurrentStartFt;

    /// <summary>
    /// How far (deg) the line flown may differ from the current chord in <see cref="_chordChain"/> for the chain's lead to
    /// steer it: beyond it the straight is an aimed or re-anchored line, not the route's chord.
    /// </summary>
    private const double ChordChainLineToleranceDeg = 1.0;

    /// <summary>Whether the establish-straight gate is armed (<see cref="_reacquireArmed"/>).</summary>
    internal bool ReacquireArmed => _reacquireArmed;

    /// <summary>
    /// The lone bend (<see cref="LoneBendArc"/>) at the current straight's to-node, set up with the segment from the route; null
    /// where the to-node is no lone bend, a stop, or the route end. While its arc is flown the straight is arrived at its node,
    /// not early, and steered along the arc from its entry tangent point.
    /// </summary>
    private LoneBendArc? _loneBendAhead;

    /// <summary>
    /// The lone bend (<see cref="LoneBendArc"/>) at the current straight's from-node, set up with the segment from the route; null
    /// where there is none. Until its exit tangent point the straight is steered along its arc and held to its curve speed.
    /// </summary>
    private LoneBendArc? _loneBendBehind;

    /// <summary>The chord chain around the current straight (<see cref="_chordChain"/>); null where no lead applies.</summary>
    internal IReadOnlyList<ChordChainPursuit.Chord>? ChordChain => _chordChain;

    /// <summary>The index of the current straight in <see cref="ChordChain"/>.</summary>
    internal int ChordChainCurrent => _chordChainCurrent;

    /// <summary>
    /// The last lead the chord chain shaped (<see cref="ChordChainSteerDeg"/>): where along the chain it was measured, and the
    /// lead itself. Null when this tick was off a chain or off a straight (reset at the start of each <see cref="Tick"/>). A
    /// diagnostic, not snapshotted.
    /// </summary>
    internal ChordChainPursuit.ChainSteer? LastChordChainSteer { get; private set; }

    /// <summary>
    /// This tick's pre-turn blend effect on the steer (deg, signed; <see cref="PreTurnBlendSteerDeg"/>); zero off a straight or when
    /// it stood down. Reset at the start of each <see cref="Tick"/>. A diagnostic, not snapshotted.
    /// </summary>
    internal double LastPreTurnBlendDeg { get; private set; }

    /// <summary>
    /// The most nodes <see cref="AimPastAStraightTheArcCannotFly"/> walks past today's aim. Every leg the walk cuts across is
    /// retired without a node arrival, so the AT-ground and AT-taxiway triggers on its nodes never fire; the cap keeps that
    /// to the short opening legs the walk exists for.
    /// </summary>
    private const int MaxAimWalkCandidates = 2;

    /// <summary>
    /// How far (ft) from a junction's node its own corner fillets' tangent nodes may lie (<see cref="JunctionFillets"/>): the
    /// fillet generator's tangent-distance cap (<see cref="FilletConstants.MaxTangentDistFt"/>), measured along the arm, plus a
    /// foot of slack for a tangent node placed at the cap whose straight-line distance rounds just past it.
    /// </summary>
    private const double JunctionFilletReachFt = FilletConstants.MaxTangentDistFt + 1.0;

    /// <summary>How many straight pieces a corner fillet's curve is laid as in <see cref="JunctionPavement"/>.</summary>
    private const int FilletPavementPieces = 16;

    /// <summary>How far apart (ft) the samples of a brake leg's chord are (<see cref="ChordStaysOnJunctionPavement"/>).</summary>
    private const double ChordSampleSpacingFt = 2.0;

    /// <summary>
    /// The floor (in turning radii, three turning diameters) of the longest straight a turn about holds its roll-out bearing
    /// over to abeam the node (<see cref="RollOutHoldMaxFt"/>).
    /// </summary>
    private const double RollOutHoldMaxRadii = 6.0;

    /// <summary>A bend (deg) at the turn about's aim node sharper than this, against the reversal's sense, may be cut instead.</summary>
    private const double ReAimMinBendDeg = 90.0;

    /// <summary>Spacing (ft) of the samples a re-aimed cut is checked on.</summary>
    private const double CutSampleSpacingFt = 1.0;

    /// <summary>A turn-about jog smaller than this (deg) is not flown: the reversal alone is already centred.</summary>
    private const double MinTurnAboutJogDeg = 1.0;

    /// <summary>The longest pre-turn blend window (nm, ~50 ft; <see cref="PreTurnBlendSteerDeg"/>).</summary>
    private const double PreTurnBlendMaxNm = 0.008;

    /// <summary>
    /// How far ahead in time (s) the pre-turn blend starts at the current ground speed (<see cref="PreTurnBlendSteerDeg"/>). Tuned,
    /// not derived: on KSFO's B1 S-bend at 8, 12 and 16 kt 2.0 s holds every cell within 5 ft, while 1.8 s and 2.2 s each fail one
    /// (YAAT-3468).
    /// </summary>
    private const double PreTurnBlendSeconds = 2.0;

    /// <summary>
    /// How far short (ft) of a set-back bar's stop the braking curve reaches zero, so the aircraft comes to rest with its
    /// nose at or behind the marking (AIM 2-3-5.c: "no part of the aircraft extends beyond"); the owning phase takes the
    /// hold inside this margin plus a foot.
    /// </summary>
    internal const double SetBackStopMarginFt = 2.0;

    /// <summary>
    /// The share of the nose wheel's lag (<see cref="LoneBendArc.LagFt"/>) the steer leads the arc's tangent by into the bend,
    /// up to the node: under the whole lag the ramp-in starts early enough to swing the apex inside the arc.
    /// </summary>
    private const double LoneBendEntryLeadShare = 0.75;

    /// <summary>
    /// The share of the nose wheel's lag (<see cref="LoneBendArc.LagFt"/>) the steer leads the arc's tangent by out of the
    /// bend, past the node: the heading error the ramp carries at the exit tangent point eases out after it, so the
    /// roll-out is led by more than the whole lag or it overshoots the out-leg.
    /// </summary>
    private const double LoneBendExitLeadShare = 1.5;
}
