using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Fillet;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Pilot;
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
public sealed class GroundNavigator
{
    private static readonly ILogger Log = SimLog.CreateLogger("GroundNavigator");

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

    /// <summary>
    /// Drop the offset line the held straight is on and lay it on <paramref name="centreline"/> (the edge's own bearing)
    /// through <paramref name="stop"/>, from abeam the offset line's start; the offset is dropped whether or not the stop is
    /// ahead on that line.
    /// </summary>
    private void ReLayHeldStraightSquareToStop(PhaseContext ctx, LatLon stop, TrueHeading centreline)
    {
        double offsetFt = _turnAboutRollOutOffsetFt;
        _turnAboutRollOutOffsetFt = 0.0;
        if (LayStraightSquareToStop(stop, new LatLon(_segmentFromLat, _segmentFromLon), centreline))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: stop at node {Node} on the offset line held {Offset:F1} ft inside the turn; re-laid the straight on "
                        + "the centreline through it on {Bearing:F1}°",
                    ctx.Aircraft.Callsign,
                    TargetNodeId,
                    offsetFt,
                    centreline.Degrees
                );
            }
            return;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: stop at node {Node} on the offset line held {Offset:F1} ft inside the turn is not ahead on the "
                    + "centreline {Bearing:F1}°; the offset is dropped and the straight left on its line",
                ctx.Aircraft.Callsign,
                TargetNodeId,
                offsetFt,
                centreline.Degrees
            );
        }
    }

    /// <summary>
    /// Lay the straight to <paramref name="stop"/> on the line through it on <paramref name="bearing"/> (the taxiway edge's
    /// own bearing, off whose centreline the aircraft rolled out of a turn about), from abeam <paramref name="from"/>, so
    /// the aircraft re-acquires the centreline and stops on it square to the bar rather than on the chord from where it
    /// stands. Returns false, leaving the line as it is, when the stop is not ahead of <paramref name="from"/> on that
    /// bearing.
    /// </summary>
    private bool LayStraightSquareToStop(LatLon stop, LatLon from, TrueHeading bearing)
    {
        double lineLengthNm = GeoMath.AlongTrackDistanceNm(stop, from, bearing);
        if (lineLengthNm <= 0.0)
        {
            return false;
        }

        LatLon lineFrom = GeoMath.ProjectPoint(stop, new TrueHeading(bearing.Degrees + 180.0), lineLengthNm);
        _segmentFromLat = lineFrom.Lat;
        _segmentFromLon = lineFrom.Lon;
        _turnAboutSquareStopLine = true;
        return true;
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
    /// A navigator restored from <paramref name="dto"/> (<see cref="FromSnapshot"/>), the owning phase's own navigator captured for a
    /// re-plan of the route it plays (a crossing that is made to end at rest, <see cref="CrossingRunwayPhase.EndAtRest"/>): it resumes
    /// the saved primitive where the re-planned route still has its segment, and drops it quietly where it does not.
    /// </summary>
    public static GroundNavigator ForReplan(GroundNavigatorDto dto)
    {
        GroundNavigator navigator = FromSnapshot(dto);
        navigator._restoredForReplan = true;
        return navigator;
    }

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

    public void SetupSegment(TaxiRoute route, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        TaxiRouteSegment? seg = route.CurrentSegment;
        if (seg is null)
        {
            return;
        }

        _segmentFromNodeId = seg.FromNodeId;
        if (TryResumeRestoredPlayback(route, seg, ctx, isHoldShortCleared))
        {
            return;
        }

        if (TryRebuildAimedLine(route, seg, ctx, isHoldShortCleared))
        {
            return;
        }

        PathPrimitive segmentPrimitive = PathPrimitiveBuilder.FromSegment(seg);

        // The line the straight just ended was held on, read before the set-up re-anchors it: a node turn laid from a turn
        // about's offset line measures where the node lies along it. Null when the straight was not held off the centreline.
        double offsetLineFt = _turnAboutRollOutOffsetFt;
        TrueHeading? heldLine = HeldOffsetLineBearing();
        GroundNode from = seg.Edge.FromNode;
        GroundNode to = seg.Edge.ToNode;
        TargetNodeId = seg.ToNodeId;
        TargetLat = to.Position.Lat;
        TargetLon = to.Position.Lon;
        _segmentFromLat = from.Position.Lat;
        _segmentFromLon = from.Position.Lon;
        _segmentFromIsVirtual = (route.CurrentSegmentIndex == 0) && (seg.FromNodeId < 0) && VirtualNode.IsVirtualEdge(seg.Edge.Edge);
        PrevDistToTarget = double.MaxValue;
        _cumulativeTurnSinceAdvanceDeg = 0.0;
        ResetAimAndTurnAboutState();

        // Corner rounding: when the aircraft heading is significantly off the segment's first tangent,
        // build a slow-turn from its current pose to the segment's start direction and stash the real
        // segment primitive for swap-in when the slow-turn completes. The aircraft taxis forward through
        // the arc at the turn-rate-limited speed for the main-gear turn radius (TurnRateLimitedSpeedKts —
        // v = ω·r, 3.10 kt for a jet's 25 ft radius at 12 °/s), rounding the corner at the main-gear turn radius instead of snapping to
        // the tangent.
        //
        // Fires for any corner sharper than EntryAlignmentThresholdDeg regardless of segment length. A bend
        // tighter than the main-gear turn radius — common in ramp clusters the fillet generator cannot widen —
        // cannot be tracked by pure-pursuit at any allowed speed: the orbit radius v/ω exceeds the
        // short-segment scale even at the SlowTurnSpeedKts floor, so the aircraft would circle the corner
        // node forever. It MUST be rounded. The speed planner (see CornerSpeed / BuildSpeedConstraints) has
        // already slowed the aircraft to the corner speed before it arrives, so the rounding begins from a
        // near-crawl and any overshoot of a very short segment is small and recovered by the normal
        // arrival/overshoot advance on the (near-collinear) segments that follow.
        double segDepartureBearing = seg.Edge.DepartureBearing;
        double entryBearing = MidCurveEntryBearing(segmentPrimitive, ctx.Aircraft.Position) ?? segDepartureBearing;
        double headingDelta = new TrueHeading(entryBearing).AbsAngleTo(ctx.Aircraft.TrueHeading);
        bool roundedByLoneBend = FlownLoneBend(ctx, LoneBendArc.At(route, route.CurrentSegmentIndex - 1), ahead: false) is not null;
        if (headingDelta > EntryAlignmentGateDeg(route, segDepartureBearing, roundedByLoneBend))
        {
            _turnAboutRollOutOffsetFt = offsetLineFt;
            if (BuildEntryAlignmentArc(route, seg, ctx, headingDelta, heldLine) is { } alignment)
            {
                _pendingSegmentPrimitive = segmentPrimitive;
                _currentPrimitive = alignment.Arc;
                BeginPrimitive(alignment.Arc);
                LogEntryAlignment(route, seg, ctx, alignment.Arc, alignment.Aim, alignment.ReversalFlip);
            }
            else
            {
                // No room to turn about (rolling, or at rest with a part that would pass a runway's hold line): the segment's
                // own primitive stays current, unplayed, behind the stop the aircraft holds at (_turnAboutHold), so a snapshot
                // has a primitive to carry the stop on. No offset line is held behind the stop.
                _turnAboutRollOutOffsetFt = 0.0;
                _pendingSegmentPrimitive = null;
                _currentPrimitive = segmentPrimitive;
                BeginPrimitive(segmentPrimitive);
            }
        }
        else
        {
            _pendingSegmentPrimitive = null;
            _currentPrimitive = segmentPrimitive;
            ReleaseHeadingHold(ctx, segmentPrimitive);
            ReanchorFreeSpaceLine(ctx);
            BeginPrimitive(segmentPrimitive);
        }

        _reacquireArmed = ReacquireGateArms(route, ctx);
        BuildSpeedConstraints(route, ctx, isHoldShortCleared);
        LogSegmentSetup(route, seg, ctx);
    }

    /// <summary>
    /// The bearing of the offset line the current straight is held on after a turn about (<see cref="_turnAboutRollOutOffsetFt"/>),
    /// from the line's start to abeam the node; null when the straight is not held off the centreline.
    /// </summary>
    private TrueHeading? HeldOffsetLineBearing() =>
        (_turnAboutRollOutOffsetFt > 0.0)
            ? new TrueHeading(GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon)))
            : null;

    /// <summary>
    /// Clear the aim and turn-about bookkeeping a primitive carried, before a new segment or an aimed line over a fillet is
    /// laid: no arc aim, no pending turn-about arc, no reversal flags, no offset or square-stop line, not on an aimed line.
    /// </summary>
    private void ResetAimAndTurnAboutState()
    {
        _alignmentRoute = null;
        _aimedPastThroughSegmentIndex = -1;
        _nodeAimSegmentIndex = -1;
        _entryArcAimedAtNodeOffRealLeg = false;
        _pendingTurnAboutArc = null;
        _turnAboutReversalPlaying = false;
        _turnAboutRollsOutAlongEdge = false;
        _turnAboutReversalOnEdgeBearing = false;
        _turnAboutSquareStopLine = false;
        _turnAboutRollOutOffsetFt = 0.0;
        _turnAboutBrake = null;
        _turnAboutHold = null;
        _onAimedLineOverFillet = false;
        _aimedLineFilletFromNodeId = null;
    }

    /// <summary>
    /// Where a segment that starts partway round a curve enters it: the curve's tangent at the aircraft's closest point on
    /// it, when the segment is a fillet Bézier and the aircraft is off its start point. The start-point test
    /// (<see cref="FromCurveStartFt"/> above <see cref="AirportGroundLayout.AtNodeToleranceFt"/>) is the one
    /// <see cref="ResumeBezierFromPosition"/> uses to start playback at that closest point, and the braking distance counts
    /// the arc length left from it (<see cref="BezierRemainingNm"/>), so the entry-alignment check reads the heading against
    /// that tangent rather than the curve's start. Two filters are this check's own: the closest point lies strictly
    /// between the curve's ends, and the aircraft is within <see cref="TaxiEdgeLocator.OnTaxiwayMaxOffsetFt"/> of it
    /// (playback refuses an offset only beyond its own limit). Null for every other segment start, which keeps the
    /// departure bearing.
    /// </summary>
    private static double? MidCurveEntryBearing(PathPrimitive primitive, LatLon position)
    {
        if (primitive is not PathPrimitiveBezier bezier)
        {
            return null;
        }

        if (FromCurveStartFt(bezier, position) <= AirportGroundLayout.AtNodeToleranceFt)
        {
            return null;
        }

        if (TaxiEdgeLocator.InsideClosestPoint(bezier.Curve, position) is not { } closest)
        {
            return null;
        }

        return (closest.OffFt <= TaxiEdgeLocator.OnTaxiwayMaxOffsetFt) ? bezier.Curve.TangentBearing(closest.T) : null;
    }

    /// <summary>How far <paramref name="position"/> is from the start point of <paramref name="bezier"/>'s curve, in feet.</summary>
    private static double FromCurveStartFt(PathPrimitiveBezier bezier, LatLon position) =>
        GeoMath.DistanceNm(position, new LatLon(bezier.Curve.P0Lat, bezier.Curve.P0Lon)) * GeoMath.FeetPerNm;

    /// <summary>
    /// The heading difference (deg) from the segment's first tangent above which <see cref="SetupSegment"/> rounds the
    /// corner with an entry-alignment slow turn. Unfilleted-kink rounding: a sharp angle between this segment and a
    /// STRAIGHT incoming segment is a dogleg the fillet generator left unsmoothed (a GeoJSON shape-point or a non-arcable
    /// junction). Pure-pursuit orbits such a kink at the low corner speed, so the gate is lowered to round it with a
    /// closed-form slow-turn. A filleted corner has a Bézier (arc) incoming segment and a chord-chain bend stays far below
    /// the geometry threshold, so neither lowers the gate. (Issue #213.) Nor does a lone bend whose arc is flown
    /// (<paramref name="roundedByLoneBend"/>, <see cref="LoneBendArc"/>): the aircraft arrives mid-arc, about half the turn
    /// off the segment, and the arc rounds the rest.
    /// </summary>
    private static double EntryAlignmentGateDeg(TaxiRoute route, double segDepartureBearing, bool roundedByLoneBend)
    {
        int index = route.CurrentSegmentIndex;
        double incomingKinkDeg =
            (!roundedByLoneBend && (index > 0) && (route.Segments[index - 1].Edge.Edge is not GroundArc))
                ? GeoMath.AbsBearingDifference(route.Segments[index - 1].Edge.ArrivalBearing, segDepartureBearing)
                : 0.0;
        return (incomingKinkDeg > UnfilletedKinkGeometryThresholdDeg) ? UnfilletedKinkAlignmentThresholdDeg : EntryAlignmentThresholdDeg;
    }

    /// <summary>
    /// Resume the primitive a snapshot was taken in the middle of, when <paramref name="seg"/> is the segment it was playing:
    /// the primitive itself, its playback progress and arc-entry blend, the line anchor and the entry-alignment bookkeeping,
    /// all as the snapshot held them, so the restored aircraft goes on along the same curve as the run that was never
    /// interrupted. Rebuilding instead would start a different curve: an entry-alignment turn is solved from the pose the
    /// aircraft had when it began, which it no longer has. The speed plan is rebuilt from the route, as for any set-up.
    /// Returns false, leaving the ordinary set-up to run, when no playback was restored or the segment is not the one it
    /// was saved on (its to-node is not the saved target, or its from-node is not the saved one).
    /// </summary>
    private bool TryResumeRestoredPlayback(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        if (_restoredPlayback is not { } saved)
        {
            return false;
        }

        bool forReplan = _restoredForReplan;
        _restoredPlayback = null;
        _restoredForReplan = false;
        if (!WasPlaybackSavedOnSegment(seg, saved))
        {
            if (Log.IsEnabled(forReplan ? LogLevel.Debug : LogLevel.Warning))
            {
                Log.Log(
                    forReplan ? LogLevel.Debug : LogLevel.Warning,
                    "[Nav] {Callsign}: restored playback dropped after a {Cause} — saved on segment {SavedFrom}→{SavedTo}, set-up is for {From}→{To}",
                    ctx.Aircraft.Callsign,
                    forReplan ? "re-plan" : "restore",
                    saved.FromNodeId,
                    TargetNodeId,
                    seg.FromNodeId,
                    seg.ToNodeId
                );
            }
            return false;
        }

        _currentPrimitive = FromPrimitiveDto(saved.Primitive);
        _pendingSegmentPrimitive = saved.HasPendingSegmentPrimitive ? PathPrimitiveBuilder.FromSegment(seg) : null;
        _segmentFromIsVirtual = (route.CurrentSegmentIndex == 0) && (seg.FromNodeId < 0) && VirtualNode.IsVirtualEdge(seg.Edge.Edge);
        _alignmentRoute = saved.AimedAtRouteNode ? route : null;
        _nodeAimSegmentIndex = saved.NodeAimSegmentIndex;
        _aimedPastThroughSegmentIndex = saved.AimedPastThroughSegmentIndex;
        _entryArcAimedAtNodeOffRealLeg = saved.EntryArcAimedAtNodeOffRealLeg;
        _pendingTurnAboutArc = saved.PendingTurnAboutArc is { } pendingTurnAbout ? FromSlowTurnDto(pendingTurnAbout) : null;
        _turnAboutReversalPlaying = saved.TurnAboutReversalPlaying == true;
        _turnAboutRollsOutAlongEdge = saved.TurnAboutRollsOutAlongEdge == true;
        _turnAboutReversalOnEdgeBearing = saved.TurnAboutReversalOnEdgeBearing == true;
        _turnAboutSquareStopLine = saved.TurnAboutSquareStopLine == true;
        _turnAboutRollOutOffsetFt = saved.TurnAboutRollOutOffsetFt ?? 0.0;
        RestoreTurnAboutStops(saved);
        RestorePlaybackProgress(saved);
        BuildSpeedConstraints(route, ctx, isHoldShortCleared);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] seg={SegIdx}/{Total}: resumed the restored {Kind} toward node {NodeId} (pendingSeg={Pending})",
                route.CurrentSegmentIndex,
                route.Segments.Count,
                _currentPrimitive.Kind,
                TargetNodeId,
                _pendingSegmentPrimitive is not null
            );
        }
        return true;
    }

    /// <summary>
    /// The brake leg ahead of a rolling turn about (<see cref="_turnAboutBrake"/>) and the stop a rolling aircraft with no room
    /// to turn about holds at (<see cref="_turnAboutHold"/>), as <paramref name="saved"/> held them.
    /// </summary>
    private void RestoreTurnAboutStops(GroundNavigatorPlaybackDto saved)
    {
        _turnAboutBrake = saved.TurnAboutBrake is { } brake
            ? new TurnAboutBrakeLeg(new LatLon(brake.EndLat, brake.EndLon), brake.BearingDeg, brake.PivotKts, brake.DecelRateKts)
            : null;
        _turnAboutHold = saved.TurnAboutHold is { } hold
            ? new TurnAboutHold(
                new LatLon(hold.StopLat, hold.StopLon),
                hold.BearingDeg,
                hold.DecelRateKts,
                hold.Taxiway,
                hold.Runway,
                hold.UnableSaid
            )
            : null;
    }

    /// <summary>
    /// Rebuild the line an aimed alignment arc rolled out on when <paramref name="seg"/> is the fillet being flown as it
    /// (a snapshot restored mid-way along it, or the owning phase re-running setup on the same segment), from the line's
    /// own anchor. The fillet is recognised by both its ends — the to-node the line runs to and the from-node recorded
    /// when it was laid — so a different fillet into the same node is never rebuilt as this one's line. Its Bézier would
    /// write the aircraft onto a curve it is not standing on. Returns false, leaving the ordinary setup to run, otherwise.
    /// </summary>
    private bool TryRebuildAimedLine(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        if (
            !_onAimedLineOverFillet
            || (seg.Edge.Edge is not GroundArc)
            || (seg.ToNodeId != TargetNodeId)
            || (seg.FromNodeId != _aimedLineFilletFromNodeId)
        )
        {
            return false;
        }

        GroundNode filletEnd = seg.Edge.ToNode;
        TargetLat = filletEnd.Position.Lat;
        TargetLon = filletEnd.Position.Lon;
        InstallAimedLineOverFillet(route, seg, ctx, isHoldShortCleared, new LatLon(_segmentFromLat, _segmentFromLon));
        return true;
    }

    /// <summary>
    /// Trace the entry-alignment slow-turn just installed for <paramref name="seg"/>: the heading it starts
    /// from, the tangent it aligns to, the arc solved to get there, the sense it sweeps, and whether the
    /// reversal tie-break (<see cref="ShouldReverseAgainstShortWay"/>) turned it against its short way.
    /// Recomputes the heading delta from the same two headings the caller gated on, so the line reports what
    /// was actually installed.
    /// </summary>
    private static void LogEntryAlignment(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        PathPrimitiveSlowTurn alignmentArc,
        string aim,
        bool reversalFlip
    )
    {
        double segDepartureBearing = seg.Edge.DepartureBearing;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] SetupSegment seg={SegIdx}/{Total}: entry-align slow-turn "
                    + "(hdgFrom={From:F0} -> hdgTo={To:F0}, delta={Delta:F0}, r={R:F0}ft, sweep={Sweep:F0}, "
                    + "sense={Sense}, reversalFlip={Flip}, aim={Aim})",
                route.CurrentSegmentIndex,
                route.Segments.Count,
                ctx.Aircraft.TrueHeading.Degrees,
                segDepartureBearing,
                new TrueHeading(segDepartureBearing).AbsAngleTo(ctx.Aircraft.TrueHeading),
                alignmentArc.RadiusFt,
                alignmentArc.SweepDeg,
                alignmentArc.RightTurn ? "right" : "left",
                reversalFlip,
                aim
            );
        }
    }

    /// <summary>
    /// Trace the segment now current: its endpoints, the primitive playing it, and whether an entry-alignment
    /// arc is holding the real primitive back. The one line a taxi trace is read from, so it carries both
    /// node positions verbatim.
    /// </summary>
    private void LogSegmentSetup(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        GroundNode from = seg.Edge.FromNode;
        GroundNode to = seg.Edge.ToNode;
        double segDepartureBearing = seg.Edge.DepartureBearing;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] SetupSegment seg={SegIdx}/{Total} target={NodeId} kind={Kind} dist={Dist:F4}nm "
                    + "fromNode={FromId}@({FromLat:F6},{FromLon:F6}) toNode={ToId}@({ToLat:F6},{ToLon:F6}) "
                    + "twy={Twy} segBrg={SegBrg:F1} acHdg={Hdg:F1} hdgDelta={HdgDelta:F1} entryAlign={EntryAlign} pendingSeg={Pending}",
                route.CurrentSegmentIndex,
                route.Segments.Count,
                TargetNodeId,
                _currentPrimitive?.Kind,
                seg.Edge.DistanceNm,
                seg.FromNodeId,
                from.Position.Lat,
                from.Position.Lon,
                seg.ToNodeId,
                to.Position.Lat,
                to.Position.Lon,
                seg.TaxiwayName,
                segDepartureBearing,
                ctx.Aircraft.TrueHeading.Degrees,
                new TrueHeading(segDepartureBearing).AbsAngleTo(ctx.Aircraft.TrueHeading),
                _pendingSegmentPrimitive is not null,
                _pendingSegmentPrimitive?.Kind.ToString() ?? "none"
            );
        }
    }

    /// <summary>
    /// The most nodes <see cref="AimPastAStraightTheArcCannotFly"/> walks past today's aim. Every leg the walk cuts across is
    /// retired without a node arrival, so the AT-ground and AT-taxiway triggers on its nodes never fire; the cap keeps that
    /// to the short opening legs the walk exists for.
    /// </summary>
    private const int MaxAimWalkCandidates = 2;

    /// <summary>
    /// The free-space entry arc's aim, moved past a painted straight the arc rolls out more than
    /// <see cref="EntryAlignmentThresholdDeg"/> across. <see cref="FindAimNode"/> picks its node by distance alone, so a
    /// just-pushed aircraft nearly reversed from its route aims at the far end of a short first straight: once the arc has
    /// retired the legs before it (<see cref="TryRetireLegsTheArcAimedPast"/>), the straight's own setup turns again onto
    /// its bearing, arrives tens of feet abeam its end node and starts the next fillet that far off its curve (OAK stand 4:
    /// the 62 ft RAMP straight 907→906 before the 15 ft <c>TC - RAMP</c> fillet). The walk moves on to the next node
    /// <see cref="FindAimNode"/> would pick after it, until the aimed segment is a fillet (flown as the aimed line by
    /// <see cref="InstallAimedLineOverFillet"/>) or a straight the arc rolls out along.
    ///
    /// <para>
    /// It keeps <see cref="FindAimNode"/>'s stops: never past a bar, never inside the turning diameter, never an arc
    /// sweeping past <see cref="PathPrimitiveBuilder.MaxAimSweepDeg"/>. A bar is kept as the aim only when the arc rolls out
    /// along the straight ending at it. It walks at most <see cref="MaxAimWalkCandidates"/> nodes, since every leg it cuts
    /// across is retired without a node arrival. When a stop, the cap or the route's end ends it before a node qualifies,
    /// <paramref name="aim"/> and <paramref name="arc"/> are returned unchanged. An aim on the current free-space leg itself
    /// is never walked: it hands over through the ordinary swap.
    /// </para>
    /// </summary>
    private static ((int SegmentIndex, double Lat, double Lon) Aim, PathPrimitiveSlowTurn Arc) AimPastAStraightTheArcCannotFly(
        TaxiRoute route,
        PhaseContext ctx,
        (int SegmentIndex, double Lat, double Lon) aim,
        PathPrimitiveSlowTurn arc,
        double radiusFt
    )
    {
        (int SegmentIndex, double Lat, double Lon) candidate = aim;
        PathPrimitiveSlowTurn candidateArc = arc;
        int walked = 0;
        while (ExitOffAimedStraightDeg(candidate.SegmentIndex, candidateArc) > EntryAlignmentThresholdDeg)
        {
            // A bar is never walked past, and an off-angle straight ending at one is no aim to keep: today's aim stands.
            if (
                IsBarNode(route, ctx, route.Segments[candidate.SegmentIndex].ToNodeId)
                || (walked >= MaxAimWalkCandidates)
                || (FindAimNode(route, ctx, candidate.SegmentIndex + 1, ctx.Aircraft.Position, 2.0 * radiusFt) is not { } next)
                || (
                    PathPrimitiveBuilder.SlowTurnToPoint(
                        fromLat: ctx.Aircraft.Position.Lat,
                        fromLon: ctx.Aircraft.Position.Lon,
                        fromHdgDeg: ctx.Aircraft.TrueHeading.Degrees,
                        radiusFt: radiusFt,
                        targetLat: next.Lat,
                        targetLon: next.Lon,
                        maxSpeedKts: arc.MaxSpeedKts,
                        toNodeId: arc.ToNodeId
                    )
                    is not { } nextArc
                )
            )
            {
                return (aim, arc);
            }

            candidate = next;
            candidateArc = nextArc;
            walked++;
        }

        if (candidate.SegmentIndex != aim.SegmentIndex)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: entry arc aim moved past a straight it cannot fly, {OldNode} → {NewNode} ({Delta:F0}° off it)",
                    ctx.Aircraft.Callsign,
                    route.Segments[aim.SegmentIndex].ToNodeId,
                    route.Segments[candidate.SegmentIndex].ToNodeId,
                    ExitOffAimedStraightDeg(aim.SegmentIndex, arc)
                );
            }
        }

        return (candidate, candidateArc);

        // How far the arc's exit is off the aimed segment's straight; zero for the current leg and for a fillet.
        double ExitOffAimedStraightDeg(int segmentIndex, PathPrimitiveSlowTurn solved)
        {
            TaxiRouteSegment aimed = route.Segments[segmentIndex];
            bool walkable = (segmentIndex > route.CurrentSegmentIndex) && (aimed.Edge.Edge is not GroundArc);
            return walkable ? new TrueHeading(solved.ExitTangentBearingDeg).AbsAngleTo(new TrueHeading(aimed.Edge.DepartureBearing)) : 0.0;
        }
    }

    /// <summary>
    /// The entry-alignment slow-turn for a segment the aircraft begins <paramref name="headingDelta"/>° off its
    /// first tangent, which aim built it ("node", "node-ahead", "node-reversal" or "bearing"), and whether the
    /// reversal tie-break turned it against its short way.
    ///
    /// <para>
    /// A segment starting at a virtual node is a free-space leg: no painted centerline runs out of its
    /// from-node, so an arc that merely ends on the leg's BEARING rolls out up to a diameter abeam the line to
    /// the leg's node and leaves pure pursuit to re-acquire from there. That arc is solved instead to exit on
    /// the line through the node (<see cref="PathPrimitiveBuilder.SlowTurnToPoint"/>) at the comfortable
    /// main-gear turn radius — there is no shorter outgoing leg for the adaptive fit to protect. When no such
    /// tangent exists (the point sits inside the turning circle, or reaching it needs more than
    /// <see cref="PathPrimitiveBuilder.MaxAimSweepDeg"/>),
    /// the bearing aim below is the fallback.
    /// </para>
    ///
    /// <para>
    /// A REVERSAL onto a painted leg (<see cref="ReversalEntryThresholdDeg"/>) is aimed at a node for the same
    /// reason, in the direction the tie-break has already chosen
    /// (<see cref="PathPrimitiveBuilder.SlowTurnToPointDirected"/>). A half turn ends exactly one diameter abeam
    /// the outgoing centerline — a semicircle finishes on a line PARALLEL to the one it aimed at, never on it —
    /// and pure pursuit then steers tens of degrees off the tangent to re-acquire, which is rotation on top of
    /// the reversal the operator sees as part of the same loop. A sub-threshold entry is an ordinary corner: it
    /// keeps the bearing aim, whose exit the adaptive rounding radius already fits to the outgoing leg.
    /// </para>
    ///
    /// <para>
    /// A reversal on a taxiway — free-space leg or painted edge alike — is built ahead of both as a turn about centred on
    /// the centreline (<see cref="BuildTaxiwayTurnAbout"/>), at the tight-turn radius and its own pivot speed; a same-edge
    /// reversal on a ramp taxilane is turned about at the reversal node when the room allows
    /// (<see cref="RampLaneTurnAboutSite"/>); the comfortable-radius arcs above stay for other reversals on ramps, aprons and
    /// stand lead-ins, and for a ramp-lane reversal the turn about cannot be solved for.
    /// </para>
    ///
    /// <para>
    /// <paramref name="heldLine"/> is the bearing of the line the straight before this segment was held on off the
    /// centreline, which a node turn laid from a turn about's offset line measures the node's distance along
    /// (<see cref="OffsetLineNodeTurnRadiusFt"/>); null when that straight was not held off the centreline.
    /// </para>
    ///
    /// <para>
    /// Null when a rolling aircraft has no room to turn about on its taxiway: it stops and holds instead, and says unable
    /// (<see cref="HoldUnableToTurnAbout"/>). A rolling turn about on a taxiway never falls back to the arcs below. Null too when an
    /// aircraft at rest would carry a part past a runway's hold line on its turn about or on the arc built here: it holds where
    /// it stands and says unable (<see cref="HoldUnableFromRest"/>).
    /// </para>
    /// </summary>
    private (PathPrimitiveSlowTurn Arc, string Aim, bool ReversalFlip)? BuildEntryAlignmentArc(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        double headingDelta,
        TrueHeading? heldLine
    )
    {
        if (headingDelta >= ReversalEntryThresholdDeg)
        {
            (PathPrimitiveSlowTurn Arc, string Aim, bool ReversalFlip)? turnAbout = BuildTaxiwayTurnAbout(route, seg, ctx);
            if ((turnAbout is not null) || (_turnAboutHold is not null))
            {
                return turnAbout;
            }
        }

        if (_segmentFromIsVirtual)
        {
            double freeSpaceRadiusFt = MainGearRadiusFt(ctx);
            if (FindAimNode(route, ctx, route.CurrentSegmentIndex, ctx.Aircraft.Position, 2.0 * freeSpaceRadiusFt) is { } firstAim)
            {
                PathPrimitiveSlowTurn? aimed = PathPrimitiveBuilder.SlowTurnToPoint(
                    fromLat: ctx.Aircraft.Position.Lat,
                    fromLon: ctx.Aircraft.Position.Lon,
                    fromHdgDeg: ctx.Aircraft.TrueHeading.Degrees,
                    radiusFt: freeSpaceRadiusFt,
                    targetLat: firstAim.Lat,
                    targetLon: firstAim.Lon,
                    maxSpeedKts: CategoryPerformance.ArcSpeedForRadiusKts(ctx.Category, freeSpaceRadiusFt),
                    toNodeId: seg.FromNodeId
                );

                if (aimed is not null)
                {
                    ((int SegmentIndex, double Lat, double Lon) aimNode, aimed) = AimPastAStraightTheArcCannotFly(
                        route,
                        ctx,
                        firstAim,
                        aimed,
                        freeSpaceRadiusFt
                    );
                    if (HeldAtAHoldLine(route, ctx, aimed, headingDelta))
                    {
                        return null;
                    }

                    bool aimedPast = aimNode.SegmentIndex > route.CurrentSegmentIndex;
                    _alignmentRoute = route;
                    _nodeAimSegmentIndex = aimNode.SegmentIndex;
                    _aimedPastThroughSegmentIndex = aimedPast ? aimNode.SegmentIndex : -1;
                    return (aimed, aimedPast ? "node-ahead" : "node", false);
                }
            }
        }

        // Adaptive rounding radius: tighten toward the tight-turn floor when the incoming leg (the
        // segment the aircraft is turning off) or the outgoing leg (this segment) is shorter than the
        // comfortable main-gear tangent length, so the arc still exits on this segment's centerline
        // rather than finishing wide and forcing a pure-pursuit re-acquisition (the SfoM2 M2→A spin:
        // B and A crossings only ~22 ft apart). Computed from the route here (restore-safe).
        double incomingRunFt =
            route.CurrentSegmentIndex > 0 ? route.Segments[route.CurrentSegmentIndex - 1].Edge.DistanceNm * GeoMath.FeetPerNm : double.MaxValue;
        double outgoingRunFt = seg.Edge.DistanceNm * GeoMath.FeetPerNm;
        double roundingRadiusFt = AdaptiveCornerRadiusFt(ctx.Category, ctx.Aircraft.AircraftType, headingDelta, incomingRunFt, outgoingRunFt);
        if (heldLine is { } line)
        {
            roundingRadiusFt = OffsetLineNodeTurnRadiusFt(ctx, seg, headingDelta, roundingRadiusFt, line);
        }
        else if (RollInLineTurnRadiusFt(route, seg, ctx, headingDelta, roundingRadiusFt) is { } rollInRadiusFt)
        {
            roundingRadiusFt = rollInRadiusFt;
        }

        // Which way round to turn. The short way is right for anything that is really a corner; a reversal
        // whose short way runs into the route's own next turn is taken the other way instead, so the two
        // sweeps cancel rather than compounding into one loop round the compass.
        double dthetaDeg = GeoMath.SignedBearingDifference(ctx.Aircraft.TrueHeading.Degrees, seg.Edge.DepartureBearing);
        bool rightTurn = ReversalTurnsRight(route, seg, ctx, CurrentPose(ctx), roundingRadiusFt);
        bool reversalFlip = rightTurn != (dthetaDeg > 0);

        // A reversal is aimed at a node, in that chosen direction: its half turn cannot end ON the outgoing
        // centerline, only parallel to it a diameter away.
        if (
            Math.Abs(dthetaDeg) >= ReversalEntryThresholdDeg
            && FindAimNode(route, ctx, route.CurrentSegmentIndex, ctx.Aircraft.Position, 2.0 * roundingRadiusFt) is { } reversalAim
        )
        {
            PathPrimitiveSlowTurn? aimedReversal = PathPrimitiveBuilder.SlowTurnToPointDirected(
                fromLat: ctx.Aircraft.Position.Lat,
                fromLon: ctx.Aircraft.Position.Lon,
                fromHdgDeg: ctx.Aircraft.TrueHeading.Degrees,
                radiusFt: roundingRadiusFt,
                targetLat: reversalAim.Lat,
                targetLon: reversalAim.Lon,
                maxSpeedKts: CategoryPerformance.ArcSpeedForRadiusKts(ctx.Category, roundingRadiusFt),
                toNodeId: seg.FromNodeId,
                rightTurn: rightTurn
            );

            if (aimedReversal is not null)
            {
                if (HeldAtAHoldLine(route, ctx, aimedReversal, headingDelta))
                {
                    return null;
                }

                bool reversalAimedPast = reversalAim.SegmentIndex > route.CurrentSegmentIndex;
                _alignmentRoute = route;
                _nodeAimSegmentIndex = reversalAim.SegmentIndex;
                _aimedPastThroughSegmentIndex = reversalAimedPast ? reversalAim.SegmentIndex : -1;
                _entryArcAimedAtNodeOffRealLeg = true;
                return (aimedReversal, reversalAimedPast ? "node-reversal-ahead" : "node-reversal", reversalFlip);
            }
        }

        PathPrimitiveSlowTurn arc = PathPrimitiveBuilder.SlowTurnDirected(
            fromLat: ctx.Aircraft.Position.Lat,
            fromLon: ctx.Aircraft.Position.Lon,
            fromHdgDeg: ctx.Aircraft.TrueHeading.Degrees,
            toHdgDeg: seg.Edge.DepartureBearing,
            radiusFt: roundingRadiusFt,
            // Round at the fastest speed the gear-limited turn rate can track this radius (v = ω·r),
            // not a flat 3 kt creep — a jet rounds a sharp corner at its 25 ft main-gear radius at
            // 3.10 kt (12 °/s × 25 ft; aviation-reviewed). Not floored at SlowTurnSpeedKts: an adapted or fitted radius tighter than the one
            // the gear can track at 3 kt runs at its own, slower ω·r, so the nose stays on the arc.
            maxSpeedKts: CategoryPerformance.ArcSpeedForRadiusKts(ctx.Category, roundingRadiusFt),
            toNodeId: seg.FromNodeId,
            rightTurn: rightTurn
        );

        return HeldAtAHoldLine(route, ctx, arc, headingDelta) ? null : (arc, "bearing", reversalFlip);
    }

    /// <summary>
    /// Whether an aircraft at rest (<see cref="IsAtPivotSpeed"/>) refuses <paramref name="arc"/>, an entry arc generated off the
    /// centreline (BuildEntryAlignmentArc's aims) for a reversal, an entry whose <paramref name="headingDelta"/> is at least
    /// <see cref="ReversalEntryThresholdDeg"/>: some part of it would pass a runway's hold line on the arc
    /// (<see cref="ArcCrossing"/>). It then holds where it stands and says unable (<see cref="HoldUnableFromRest"/>). An
    /// ordinary corner is never refused here (the route's own hold-short stop governs it), nor is a rolling aircraft's arc.
    /// </summary>
    private bool HeldAtAHoldLine(TaxiRoute route, PhaseContext ctx, PathPrimitiveSlowTurn arc, double headingDelta)
    {
        if (
            (headingDelta < ReversalEntryThresholdDeg)
            || !IsAtPivotSpeed(ctx)
            || (FootprintFrom(route, ctx) is not { } footprint)
            || (ArcCrossing(footprint, arc) is not { } crossing)
        )
        {
            return false;
        }

        HoldUnableFromRest(ctx, footprint, crossing);
        return true;
    }

    /// <summary>
    /// For the stand roll-in — the route's last segment, a virtual edge into a parking or helipad node — the radius that
    /// makes the entry arc tangent to the roll-in line from the aircraft's live pose: T′ = |cross-track| / |sin(heading −
    /// line)|, r = T′ / tan(δ/2), clamped between the category's tight-turn floor and the planned radius. Null for any
    /// other segment, a reversal, or an aircraft not closing on the line.
    /// </summary>
    private static double? RollInLineTurnRadiusFt(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        double deflectionDeg,
        double plannedRadiusFt
    )
    {
        bool isRollIn = (route.CurrentSegmentIndex == route.Segments.Count - 1) && IsRollInEdge(seg);
        if (!isRollIn || (deflectionDeg >= ReversalEntryThresholdDeg))
        {
            return null;
        }

        return RollInFitRadiusFt(
            ctx.Aircraft.Position,
            ctx.Aircraft.TrueHeading.Degrees,
            new RollInLine(seg.Edge.FromNode.Position, seg.Edge.DepartureBearing),
            deflectionDeg,
            (CategoryPerformance.TightTurnFloorRadiusFt(ctx.Category), plannedRadiusFt)
        );
    }

    /// <summary>Whether <paramref name="seg"/> is a stand roll-in: a virtual edge into a parking or helipad node.</summary>
    private static bool IsRollInEdge(TaxiRouteSegment seg) =>
        VirtualNode.IsVirtualEdge(seg.Edge.Edge) && (seg.Edge.ToNode.Type is GroundNodeType.Parking or GroundNodeType.Helipad);

    /// <summary>A stand roll-in line: the point it starts from and its bearing (degrees true).</summary>
    internal readonly record struct RollInLine(LatLon From, double BearingDeg);

    /// <summary>
    /// The tangent length (ft) T′ = |cross-track| / |sin(heading − line)| from <paramref name="position"/>, heading
    /// <paramref name="headingDeg"/>, to where that heading meets <paramref name="line"/>. Null when the aircraft is not closing
    /// on the line.
    /// </summary>
    private static double? RollInTangentFt(LatLon position, double headingDeg, RollInLine line)
    {
        double offFt = GeoMath.SignedCrossTrackDistanceNm(position, line.From, new TrueHeading(line.BearingDeg)) * GeoMath.FeetPerNm;
        double closingSin = Math.Sin(GeoMath.SignedBearingDifference(line.BearingDeg, headingDeg) * Math.PI / 180.0);
        return ((offFt * closingSin) >= 0.0) ? null : Math.Abs(offFt / closingSin);
    }

    /// <summary>
    /// The radius (ft) that makes an arc turning <paramref name="deflectionDeg"/> (δ) from <paramref name="position"/>, heading
    /// <paramref name="headingDeg"/>, tangent to the roll-in <paramref name="line"/>: r = T′ / tan(δ/2)
    /// (<see cref="RollInTangentFt"/>), clamped to <paramref name="bounds"/> (the category's tight-turn floor and the planned
    /// radius). Null when the aircraft is not closing on the line. Pure — extracted for unit testing.
    /// </summary>
    internal static double? RollInFitRadiusFt(
        LatLon position,
        double headingDeg,
        RollInLine line,
        double deflectionDeg,
        (double FloorFt, double PlannedFt) bounds
    )
    {
        if (RollInTangentFt(position, headingDeg, line) is not { } tangentFt)
        {
            return null;
        }

        double fitFt = tangentFt / Math.Tan(deflectionDeg * 0.5 * Math.PI / 180.0);
        return Math.Clamp(fitFt, bounds.FloorFt, bounds.PlannedFt);
    }

    /// <summary>
    /// The radius (ft) of the node turn laid onto <paramref name="seg"/> from the offset line a turn about held
    /// (<see cref="_turnAboutRollOutOffsetFt"/>, d), turning <paramref name="deflectionDeg"/> (δ): the arc tangent to the
    /// outgoing centreline from where the aircraft actually stands. <see cref="OffsetLineArrivalThresholdNm"/> ends the
    /// straight at the tangent point for <paramref name="plannedRadiusFt"/>, but a sub-tick of travel at taxi speed overruns
    /// that point by up to several feet, and an arc of the planned radius begun late crosses the centreline by the overrun
    /// times sin δ (N152SP: 5 ft off H). From the actual start the tangent length is T' = d·cot δ + a, a being how far the
    /// node is still ahead along the line (its foot on the line is the abeam point, beyond which the offset line meets the
    /// outgoing centreline d·cot δ on), so the arc tangent to both lines has radius T' / tan(δ/2): never wider than planned,
    /// never tighter than <see cref="CategoryPerformance.TightTurnFloorRadiusFt"/>. a is measured along
    /// <paramref name="heldLine"/>, the bearing of the offset line itself, not the aircraft's heading, which the straight's
    /// steering may have left a little off it.
    /// </summary>
    private double OffsetLineNodeTurnRadiusFt(
        PhaseContext ctx,
        TaxiRouteSegment seg,
        double deflectionDeg,
        double plannedRadiusFt,
        TrueHeading heldLine
    )
    {
        double deltaRad = deflectionDeg * Math.PI / 180.0;
        double aheadFt = GeoMath.AlongTrackDistanceNm(seg.Edge.FromNode.Position, ctx.Aircraft.Position, heldLine) * GeoMath.FeetPerNm;
        double tangentFt = (_turnAboutRollOutOffsetFt / Math.Tan(deltaRad)) + aheadFt;
        double fitFt = tangentFt / Math.Tan(deltaRad / 2.0);
        double radiusFt = Math.Clamp(fitFt, CategoryPerformance.TightTurnFloorRadiusFt(ctx.Category), plannedRadiusFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: node turn from the offset line: node {Node} {Ahead:F1} ft ahead, {Offset:F1} ft inside; "
                    + "tangent {Tangent:F1} ft, r={R:F1}ft (planned {Planned:F0}ft)",
                ctx.Aircraft.Callsign,
                seg.FromNodeId,
                aheadFt,
                _turnAboutRollOutOffsetFt,
                tangentFt,
                radiusFt,
                plannedRadiusFt
            );
        }
        return radiusFt;
    }

    /// <summary>
    /// A reversal on a taxiway (<see cref="TurnAboutTaxiwayEdge"/>), built as a turn about that stays inside the taxiway
    /// (<see cref="SolveTaxiwayTurnAbout"/>), with the aim bookkeeping committed and the reversal parked in
    /// <see cref="_pendingTurnAboutArc"/> while the jog plays. Returns the primitive to play first — the jog, or the
    /// reversal alone when no jog is needed — or null, leaving the comfortable-radius aims to run.
    ///
    /// <para>
    /// An aircraft still rolling faster than its pivot speed (plus <see cref="TurnSpeedOvershootKts"/>) brakes first, its
    /// heading held straight along the edge, and the turn about is solved from the pose where that braking ends
    /// (<see cref="PlanRollingTurnAbout"/>); the brake leg plays ahead of the returned primitive (<see cref="_turnAboutBrake"/>).
    /// When it has no room for a turn about anywhere, it stops, holds and says unable instead (<see cref="HoldUnableToTurnAbout"/>),
    /// and this returns null with <see cref="_turnAboutHold"/> set.
    /// </para>
    /// </summary>
    private (PathPrimitiveSlowTurn Arc, string Aim, bool ReversalFlip)? BuildTaxiwayTurnAbout(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        if (SolveTurnAboutForEntry(route, seg, ctx) is not { } chosen)
        {
            return null;
        }

        TaxiwayTurnAboutPlan plan = chosen.Plan;
        _turnAboutBrake = chosen.Brake;
        bool reAimed = plan.AimSegmentIndex >= 0;
        _alignmentRoute = reAimed ? route : null;
        _nodeAimSegmentIndex = plan.AimSegmentIndex;
        _aimedPastThroughSegmentIndex = reAimed ? plan.AimSegmentIndex : -1;
        _entryArcAimedAtNodeOffRealLeg = reAimed && !_segmentFromIsVirtual;
        _pendingTurnAboutArc = plan.Jog is null ? null : plan.Reversal;
        _turnAboutReversalPlaying = plan.Jog is null;
        _turnAboutRollsOutAlongEdge = plan.RollsOutAlongEdge;
        _turnAboutReversalOnEdgeBearing = !reAimed;
        LogTaxiwayTurnAbout(ctx, plan, reAimed);
        return (plan.Jog ?? plan.Reversal, reAimed ? "turn-about-reaimed" : "turn-about", plan.ReversalFlip);
    }

    /// <summary>
    /// The turn about <see cref="BuildTaxiwayTurnAbout"/> commits, and its brake leg when the aircraft is rolling: solved where
    /// it stands when it is at or under its pivot speed (plus <see cref="TurnSpeedOvershootKts"/>), else planned from where its
    /// braking ends (<see cref="PlanRollingTurnAbout"/>), with the stop it holds at set instead when it has no room
    /// (<see cref="HoldUnableToTurnAbout"/>). An aircraft at its pivot speed whose turn about would carry a part past a runway's
    /// hold line holds where it stands instead (<see cref="HoldUnableFromRest"/>). Null then, when nothing solves, or when the
    /// segment arrives off a runway leg.
    /// </summary>
    private (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? SolveTurnAboutForEntry(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        // A corner arriving straight off a runway leg — an exit onto an acute crossing taxiway (its virtual approach edge
        // down the runway, or a real runway centreline edge) — is rounded, never turned about: the aircraft is still on the
        // runway centreline there, a few feet off the crossing taxiway, and ReversalTaxiwayEdge's occupied-edge band would
        // read it as standing inside that taxiway and plan the turn about on the runway. BuildEntryAlignmentArc's
        // comfortable-radius reversal aim rounds the corner instead.
        if ((route.CurrentSegmentIndex > 0) && route.Segments[route.CurrentSegmentIndex - 1].Edge.Edge.IsRunwayCenterline)
        {
            return null;
        }

        if (RampLaneTurnAboutSite(route, seg, ctx) is { } ramp)
        {
            return (SolveTurnAboutAt(route, seg, ctx, ramp.Site) is { } onRamp) ? (onRamp, ramp.Brake) : null;
        }

        if (IsAtPivotSpeed(ctx))
        {
            return (SolveTurnAboutFromRest(route, seg, ctx) is { } fromRest) ? (fromRest, null) : null;
        }

        if (RollingTurnAboutEdge(route, seg, ctx) is not { } edge)
        {
            return null;
        }

        var rolling = new RollingTurnAbout(edge, PivotKts(ctx), FootprintFrom(route, ctx));
        (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? solved = PlanRollingTurnAbout(route, seg, ctx, rolling);
        if (solved is null)
        {
            HoldUnableToTurnAbout(route, seg, ctx, rolling);
        }

        return solved;
    }

    /// <summary>
    /// The turn about an aircraft at rest (<see cref="IsAtPivotSpeed"/>) makes from where it stands
    /// (<see cref="SolveTaxiwayTurnAbout"/>). When that turn about would carry a part past a runway's hold line
    /// (<see cref="PlanCrossing"/>), the same turn about mirrored, turning the other way, is taken instead when it keeps every
    /// part short of every line; when it does not either, the aircraft holds where it stands and says unable, naming the first
    /// direction's crossing (<see cref="HoldUnableFromRest"/>). Null then, or when nothing solves.
    /// </summary>
    private TaxiwayTurnAboutPlan? SolveTurnAboutFromRest(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        if (SolveTaxiwayTurnAbout(route, seg, ctx, CurrentPose(ctx), mirror: false) is not { } plan)
        {
            return null;
        }

        if ((FootprintFrom(route, ctx) is not { } footprint) || (PlanCrossing(footprint, seg, plan, null) is not { } crossing))
        {
            return plan;
        }

        TaxiwayTurnAboutPlan? mirrored = SolveTaxiwayTurnAbout(route, seg, ctx, CurrentPose(ctx), mirror: true);
        HoldLineCrossing? mirroredCrossing = (mirrored is { } other) ? PlanCrossing(footprint, seg, other, null) : null;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: from rest, {Part} would pass runway {Runway} hold line turning about {Sense}; the other way {Other}",
                ctx.Aircraft.Callsign,
                AircraftBody.Describe(crossing.Part),
                crossing.Runway.Id,
                plan.Reversal.RightTurn ? "right" : "left",
                (mirrored, mirroredCrossing) switch
                {
                    (null, _) => "does not solve",
                    (_, { } c) => $"its {AircraftBody.Describe(c.Part)} would pass runway {c.Runway.Id} hold line",
                    _ => "clears every line; turns about that way",
                }
            );
        }
        if ((mirrored is { } clear) && (mirroredCrossing is null))
        {
            return clear;
        }

        HoldUnableFromRest(ctx, footprint, crossing);
        return null;
    }

    /// <summary>The aircraft's turn-about pivot speed (kts) on its turn-about radius (<see cref="CategoryPerformance.TurnAboutSpeedKts"/>).</summary>
    internal static double PivotKts(PhaseContext ctx) => CategoryPerformance.TurnAboutSpeedKts(ctx.Category, TurnAboutFitOf(ctx).RadiusFt);

    /// <summary>
    /// Whether the aircraft is at or under its pivot speed (plus <see cref="TurnSpeedOvershootKts"/>): it turns about from where
    /// it stands, with no brake leg first.
    /// </summary>
    private static bool IsAtPivotSpeed(PhaseContext ctx) => ctx.Aircraft.IndicatedAirspeed <= (PivotKts(ctx) + TurnSpeedOvershootKts);

    /// <summary>
    /// A rolling aircraft's turn about being planned (<see cref="PlanRollingTurnAbout"/>): the edge it turns about on, its pivot
    /// speed, and the hold-line footprint check each candidate must pass (<see cref="Clears"/>), with the first crossing that
    /// refused one. A null footprint (no layout) checks nothing.
    /// </summary>
    private sealed class RollingTurnAbout(GroundEdge edge, double pivotKts, HoldLineFootprint? footprint)
    {
        /// <summary>The taxiway edge the aircraft turns about on (<see cref="RollingTurnAboutEdge"/>).</summary>
        public GroundEdge Edge => edge;

        /// <summary>The turn about's pivot speed (kts).</summary>
        public double PivotKts => pivotKts;

        /// <summary>The first crossing of a runway's hold line that refused a candidate; null while none has.</summary>
        public HoldLineCrossing? FirstCrossing { get; private set; }

        /// <summary>
        /// Whether <paramref name="plan"/> after <paramref name="brake"/> keeps every part of the aircraft short of every runway's
        /// hold line (<see cref="PlanCrossing"/>); its crossing is kept as <see cref="FirstCrossing"/> when it is the first.
        /// </summary>
        public bool Clears(TaxiRouteSegment seg, TaxiwayTurnAboutPlan plan, TurnAboutBrakeLeg brake)
        {
            if ((footprint is null) || (PlanCrossing(footprint, seg, plan, brake) is not { } crossing))
            {
                return true;
            }

            FirstCrossing ??= crossing;
            return false;
        }

        /// <summary>The hold-line footprint check of a manoeuvre begun where the aircraft stands; null with no layout.</summary>
        public HoldLineFootprint? Footprint => footprint;

        /// <summary>
        /// The first part of the aircraft past a runway's hold line over <paramref name="plan"/>, begun at rest; null when none is.
        /// </summary>
        public HoldLineCrossing? TurnAboutCrossing(TaxiRouteSegment seg, TaxiwayTurnAboutPlan plan) =>
            (footprint is null) ? null : PlanCrossing(footprint, seg, plan, null);
    }

    /// <summary>
    /// The hold-line footprint check of a manoeuvre the aircraft begins where it stands (<see cref="HoldLineFootprint"/>): its
    /// body (<see cref="AircraftBody.Of"/>), every runway of the layout but those <paramref name="route"/> is cleared onto or
    /// across (<see cref="RouteClearsRunway"/>) and the one its phase is cleared to line up on or take off from
    /// (<see cref="PhaseClearedRunway"/>). Null with no ground layout.
    /// </summary>
    private static HoldLineFootprint? FootprintFrom(TaxiRoute route, PhaseContext ctx)
    {
        if (ctx.GroundLayout is not { } layout)
        {
            return null;
        }

        RunwayInfo? phaseRunway = PhaseClearedRunway(ctx);
        return new HoldLineFootprint(
            layout,
            AircraftBody.Of(ctx.Aircraft.AircraftType),
            (ctx.Aircraft.Position, ctx.Aircraft.TrueHeading.Degrees),
            runway => RouteClearsRunway(route, runway) || ((phaseRunway is not null) && phaseRunway.Id.Overlaps(runway.Id))
        );
    }

    /// <summary>
    /// The runway the aircraft's phase holds a line-up or takeoff clearance onto: its departure runway (else the phase's runway)
    /// while it lines up (<see cref="Tower.LineUpPhase"/>), whose graph route carries no hold short of it; null otherwise.
    /// </summary>
    private static RunwayInfo? PhaseClearedRunway(PhaseContext ctx) =>
        (ctx.Aircraft.Phases is { CurrentPhase: Tower.LineUpPhase } phases) ? (phases.DepartureRunway ?? ctx.Runway) : null;

    /// <summary>Whether <paramref name="route"/> holds a cleared crossing of, or entry onto, <paramref name="runway"/>.</summary>
    private static bool RouteClearsRunway(TaxiRoute route, RunwayInfo runway) =>
        route.HoldShortPoints.Any(hs =>
            hs.IsCleared
            && (hs.Reason is HoldShortReason.RunwayCrossing or HoldShortReason.DestinationRunway)
            && (hs.TargetName is { } target)
            && RunwayIdentifier.Parse(target).Overlaps(runway.Id)
        );

    /// <summary>
    /// The first part of the aircraft past a runway's hold line over a turn about (<see cref="HoldLineFootprint"/>), sampled in
    /// flying order: where its brake leg ends (nose and wingtips; the tail trails), when it has one; the jog and the reversal
    /// (<see cref="ArcCrossing"/>); then the straight it holds on the reversal's bearing to abeam the segment's to-node, when it
    /// holds one (<see cref="StraightCrossing"/>). Every part counts on the arcs and the straight. Null when none passes.
    /// </summary>
    private static HoldLineCrossing? PlanCrossing(
        HoldLineFootprint footprint,
        TaxiRouteSegment seg,
        TaxiwayTurnAboutPlan plan,
        TurnAboutBrakeLeg? brake
    )
    {
        if ((brake is not null) && (footprint.FirstCrossing(brake.EndPoint, brake.BearingDeg, AircraftBody.LeadingParts) is { } braking))
        {
            return braking;
        }

        if ((plan.Jog is { } jog) && (ArcCrossing(footprint, jog) is { } jogging))
        {
            return jogging;
        }

        if (ArcCrossing(footprint, plan.Reversal) is { } reversing)
        {
            return reversing;
        }

        if (!plan.RollsOutAlongEdge)
        {
            return null;
        }

        (LatLon exit, double exitDeg) = PathPrimitiveBuilder.ExitPose(plan.Reversal);
        double rollOutFt = GeoMath.AlongTrackDistanceNm(seg.Edge.ToNode.Position, exit, new TrueHeading(exitDeg)) * GeoMath.FeetPerNm;
        return StraightCrossing(footprint, (exit, exitDeg), rollOutFt);
    }

    /// <summary>
    /// The first part of the aircraft past a runway's hold line on <paramref name="arc"/>: every part at poses no more than
    /// <see cref="FootprintSampleDeg"/> of turn apart, both ends included. Null when none passes.
    /// </summary>
    private static HoldLineCrossing? ArcCrossing(HoldLineFootprint footprint, PathPrimitiveSlowTurn arc)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(arc.SweepDeg / FootprintSampleDeg));
        for (int step = 0; step <= steps; step++)
        {
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(arc, arc.SweepDeg * step / steps);
            if (footprint.FirstCrossing(position, headingDeg, AircraftBody.AllParts) is { } crossing)
            {
                return crossing;
            }
        }

        return null;
    }

    /// <summary>
    /// The first part of the aircraft past a runway's hold line on the straight <paramref name="lengthFt"/> on from
    /// <paramref name="start"/> along its heading: every part at poses no more than <see cref="FootprintSampleFt"/> apart, both
    /// ends included. Null when none passes, or the straight has no length.
    /// </summary>
    private static HoldLineCrossing? StraightCrossing(HoldLineFootprint footprint, (LatLon Position, double HeadingDeg) start, double lengthFt)
    {
        if (lengthFt <= 0.0)
        {
            return null;
        }

        var bearing = new TrueHeading(start.HeadingDeg);
        int steps = Math.Max(1, (int)Math.Ceiling(lengthFt / FootprintSampleFt));
        for (int step = 0; step <= steps; step++)
        {
            LatLon position = GeoMath.ProjectPoint(start.Position, bearing, lengthFt * step / steps / GeoMath.FeetPerNm);
            if (footprint.FirstCrossing(position, start.HeadingDeg, AircraftBody.AllParts) is { } crossing)
            {
                return crossing;
            }
        }

        return null;
    }

    private static void LogTaxiwayTurnAbout(PhaseContext ctx, TaxiwayTurnAboutPlan plan, bool reAimed)
    {
        double jogDeg = plan.Jog?.SweepDeg ?? 0.0;
        string sense = plan.Reversal.RightTurn ? "right" : "left";
        string aim = reAimed ? "re-aimed past the bend" : "rolled out on the edge's bearing";
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: turn about on {Taxiway} edge {A}-{B}: r={R:F0}ft at {Speed:F2}kt, jog {Jog:F0}° then reversal {Sweep:F0}° {Sense} "
                    + "({Aim}, aimed at segment {AimSegment}'s node, holding the edge's bearing after it: {AlongEdge})",
                ctx.Aircraft.Callsign,
                plan.Edge.TaxiwayName,
                plan.Edge.Nodes[0].Id,
                plan.Edge.Nodes[1].Id,
                plan.Reversal.RadiusFt,
                plan.Reversal.MaxSpeedKts,
                jogDeg,
                plan.Reversal.SweepDeg,
                sense,
                aim,
                plan.AimSegmentIndex,
                plan.RollsOutAlongEdge
            );
        }
    }

    /// <summary>
    /// The arcs of a turn about on a taxiway (<see cref="SolveTaxiwayTurnAbout"/>) and what they were solved against.
    /// </summary>
    private readonly record struct TaxiwayTurnAboutPlan
    {
        /// <summary>The taxiway edge the turn about is made on.</summary>
        public required GroundEdge Edge { get; init; }

        /// <summary>The jog played before the reversal, or null for none.</summary>
        public required PathPrimitiveSlowTurn? Jog { get; init; }

        /// <summary>The reversal arc itself, played after the jog.</summary>
        public required PathPrimitiveSlowTurn Reversal { get; init; }

        /// <summary>The segment whose to-node a re-aimed reversal is aimed at, or -1 for one rolled out on the edge's own bearing.</summary>
        public required int AimSegmentIndex { get; init; }

        /// <summary>Whether the tie-break swept the reversal against its short way.</summary>
        public required bool ReversalFlip { get; init; }

        /// <summary>The plan's <see cref="_turnAboutRollsOutAlongEdge"/>.</summary>
        public required bool RollsOutAlongEdge { get; init; }
    }

    /// <summary>A pose a turn about is solved from: the aircraft's own, or the one a rolling aircraft's brake leg ends at.</summary>
    private readonly record struct TurnAboutPose(LatLon Position, double HeadingDeg);

    /// <summary>The aircraft's own pose.</summary>
    private static TurnAboutPose CurrentPose(PhaseContext ctx) => new(ctx.Aircraft.Position, ctx.Aircraft.TrueHeading.Degrees);

    /// <summary>Where and on what a turn about is solved (<see cref="SolveTurnAboutAt"/>).</summary>
    private readonly record struct TurnAboutSite
    {
        /// <summary>The taxiway edge whose centreline the jog is measured against and whose bearing the reversal rolls out on.</summary>
        public required GroundEdge Edge { get; init; }

        /// <summary>The end node of <see cref="Edge"/> the reversal rolls out facing.</summary>
        public required int ReturnNodeId { get; init; }

        /// <summary>The pose the turn about starts from.</summary>
        public required TurnAboutPose Pose { get; init; }

        /// <summary>
        /// The centrelines and corner fillets a turn about at a junction node must keep its jog and reversal near
        /// (<see cref="JunctionPavement"/>, <see cref="ArcsStayOnPavement"/>); null inside an edge, where the edge-end clearance
        /// has already placed the turn on the edge.
        /// </summary>
        public required List<(LatLon A, LatLon B)>? Pavement { get; init; }

        /// <summary>Whether the reversal may be re-aimed past the bend (<see cref="ReAimPastTheBend"/>): only inside the occupied edge.</summary>
        public required bool MayReAim { get; init; }

        /// <summary>
        /// Whether the turn about turns the other way from the one the tie-break chose (<see cref="ShouldReverseAgainstShortWay"/>):
        /// an aircraft at rest whose own way would pass a runway's hold line (<see cref="SolveTurnAboutFromRest"/>).
        /// </summary>
        public required bool Mirror { get; init; }
    }

    /// <summary>Where a turn about's reversal starts and how it turns.</summary>
    private readonly record struct TurnAboutStart
    {
        /// <summary>The taxiway edge the turn about is made on.</summary>
        public required GroundEdge Edge { get; init; }

        /// <summary>The end node of <see cref="Edge"/> the reversal rolls out facing.</summary>
        public required int ReturnNodeId { get; init; }

        /// <summary>The jog played before the reversal, or null for none.</summary>
        public required PathPrimitiveSlowTurn? Jog { get; init; }

        /// <summary>Where the reversal starts.</summary>
        public required LatLon From { get; init; }

        /// <summary>The heading (deg true) the reversal starts on.</summary>
        public required double FromHdgDeg { get; init; }

        /// <summary>The reversal's turning radius (ft), the tight-turn floor for the category.</summary>
        public required double RadiusFt { get; init; }

        /// <summary>Whether the reversal turns right.</summary>
        public required bool RightTurn { get; init; }

        /// <summary>Whether the tie-break swept the reversal against its short way.</summary>
        public required bool ReversalFlip { get; init; }
    }

    /// <summary>
    /// Solve a reversal on a taxiway as a turn about that stays inside the taxiway: both arcs at the type's turn-about radius
    /// (<see cref="TurnAboutFit"/>) and played at <see cref="CategoryPerformance.TurnAboutSpeedKts"/> on it,
    /// a jog against the reversal's sense (<see cref="PathPrimitiveBuilder.TurnAboutJogDeg"/>) that puts the reversal's
    /// turning circle on the centreline, then the reversal itself, in the direction the tie-break chose
    /// (<see cref="ShouldReverseAgainstShortWay"/>), rolled out on the edge's own bearing back toward the node the route
    /// reverses to (<see cref="BuildRolledOutTurnAbout"/>). A half turn begun on the centreline ends a whole diameter off it —
    /// at the comfortable radius a C172 swung 30 ft off a 25 ft-wide taxiway — where this one spans about one radius either
    /// side of it and ends a radius off it, parallel. A helicopter takes no jog: the reversal arc alone, which ends a
    /// diameter off.
    ///
    /// <para>
    /// When the route bends at the first node a turning diameter from the jog's exit (<see cref="FindAimNode"/>) against the
    /// reversal's sense, and cutting straight onto the leg out of that bend keeps the main gear on the taxiways' pavement,
    /// the reversal is aimed past the bend instead, with no jog (<see cref="ReAimPastTheBend"/>).
    /// </para>
    ///
    /// <para>
    /// Null when the aircraft is not standing inside a taxiway edge it reverses over, no route node lies a turning diameter
    /// from the jog's exit, or the reversal from the jog's exit has no tangent through that node
    /// (<see cref="ReversalReachesAimNode"/>). Reads navigator state; changes none.
    /// </para>
    ///
    /// <para>
    /// Everything is judged at <paramref name="pose"/>: the aircraft's own, or the pose a rolling aircraft's brake leg ends at
    /// (<see cref="PlanRollingTurnAbout"/>) — the edge it stands inside and its clearance from the edge's ends, the jog, and
    /// the aim node a turning diameter from the jog's exit.
    /// </para>
    /// </summary>
    private TaxiwayTurnAboutPlan? SolveTaxiwayTurnAbout(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, TurnAboutPose pose, bool mirror)
    {
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        if (TurnAboutTaxiwayEdge(seg, ctx, radiusFt, pose.Position) is not { } edge)
        {
            return null;
        }

        var site = new TurnAboutSite
        {
            Edge = edge,
            ReturnNodeId = seg.ToNodeId,
            Pose = pose,
            Pavement = null,
            MayReAim = true,
            Mirror = mirror,
        };
        return SolveTurnAboutAt(route, seg, ctx, site);
    }

    /// <summary>
    /// The turn about of <see cref="SolveTaxiwayTurnAbout"/> solved at <paramref name="site"/>: the jog against the
    /// reversal's sense from the site's pose, measured against the site edge's centreline, then the reversal rolled out on
    /// that edge's bearing toward the site's return node, or re-aimed past the bend where the site allows it. Null when no
    /// route node lies a turning diameter from the jog's exit, the reversal has no tangent through it, or, at a junction, the
    /// jog or the reversal leaves the junction's pavement.
    /// </summary>
    private static TaxiwayTurnAboutPlan? SolveTurnAboutAt(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, TurnAboutSite site)
    {
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        GroundEdge edge = site.Edge;
        TurnAboutPose pose = site.Pose;
        double dthetaDeg = GeoMath.SignedBearingDifference(pose.HeadingDeg, seg.Edge.DepartureBearing);
        double nextTurnDeg = SignedTurnAfterEntry(route, seg);
        bool rightTurn = ReversalTurnsRight(route, seg, ctx, pose, radiusFt) != site.Mirror;
        bool reversalFlip = rightTurn != (dthetaDeg > 0);

        PathPrimitiveSlowTurn? jog =
            (ctx.Category == AircraftCategory.Helicopter) ? null : BuildTurnAboutJog(edge, ctx, pose, seg.FromNodeId, rightTurn);
        (LatLon reversalFrom, double reversalFromHdgDeg) = jog is null ? (pose.Position, pose.HeadingDeg) : PathPrimitiveBuilder.ExitPose(jog);
        var start = new TurnAboutStart
        {
            Edge = edge,
            ReturnNodeId = site.ReturnNodeId,
            Jog = jog,
            From = reversalFrom,
            FromHdgDeg = reversalFromHdgDeg,
            RadiusFt = radiusFt,
            RightTurn = rightTurn,
            ReversalFlip = reversalFlip,
        };
        if (
            (FindAimNode(route, ctx, route.CurrentSegmentIndex, reversalFrom, 2.0 * radiusFt) is not { } aimNode)
            || !ReversalReachesAimNode(ctx, start, seg.FromNodeId, new LatLon(aimNode.Lat, aimNode.Lon))
        )
        {
            return null;
        }

        if (site.MayReAim && (ReAimPastTheBend(route, ctx, edge, (aimNode.SegmentIndex, rightTurn), pose) is { } reAimed))
        {
            return new TaxiwayTurnAboutPlan
            {
                Edge = edge,
                Jog = null,
                Reversal = reAimed.Arc,
                AimSegmentIndex = reAimed.SegmentIndex,
                ReversalFlip = reversalFlip,
                RollsOutAlongEdge = false,
            };
        }

        TaxiwayTurnAboutPlan plan = BuildRolledOutTurnAbout(route, seg, ctx, start, nextTurnDeg);
        return ((site.Pavement is { } centrelines) && !ArcsStayOnPavement(ctx, plan, centrelines)) ? null : plan;
    }

    /// <summary>
    /// The taxiway edge a rolling aircraft turns about on (<see cref="PlanRollingTurnAbout"/>). On the route's first segment, a
    /// clearance issued while rolling, the edge the route reverses over whatever the aircraft's distance from its ends
    /// (<see cref="ReversalTaxiwayEdge"/>), so an aircraft within a turning radius of the edge's end still brakes first and
    /// its edge-end clearance is judged where the braking ends. Mid-route, that edge only when the aircraft stands more than
    /// a turning radius from both its ends (<see cref="TurnAboutTaxiwayEdge"/>). Null, leaving the comfortable-radius aims to
    /// run, otherwise: no turn-about taxiway edge reversed over, or a mid-route reversal at a junction, rounded at its corner
    /// speed.
    /// </summary>
    private GroundEdge? RollingTurnAboutEdge(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx) =>
        (route.CurrentSegmentIndex == 0)
            ? ReversalTaxiwayEdge(seg, ctx, ctx.Aircraft.Position)
            : TurnAboutTaxiwayEdge(seg, ctx, TurnAboutFitOf(ctx).RadiusFt, ctx.Aircraft.Position);

    /// <summary>
    /// The turn about of a rolling aircraft on <paramref name="edge"/> (<see cref="RollingTurnAboutEdge"/>) and the brake leg
    /// ahead of it: braking along the edge, heading held straight, at each of <see cref="RollingTurnAboutBrakeRates"/> in turn
    /// to the pivot speed, with the turn about solved from the pose where that braking ends (<see cref="SolveTaxiwayTurnAbout"/>).
    /// When no rate leaves room before the node ahead, the aircraft turns about at that node or past it
    /// (<see cref="PlanTurnAboutAtNodeAhead"/>).
    ///
    /// <para>
    /// A rolling turn about never carries any part of the aircraft past a runway's hold line: each candidate, its brake leg's
    /// end and its jog, reversal and roll-out, must pass the hold-line footprint check (<see cref="RollingTurnAbout.Clears"/>).
    /// Once one has failed it, the firm rate is tried whatever the category (<see cref="ShortOfBarBrakeRates"/>), and neither
    /// the node ahead nor anything past it is tried.
    /// </para>
    ///
    /// <para>Null, leaving the aircraft to stop, hold and say unable (<see cref="HoldUnableToTurnAbout"/>), when no turn about solves.</para>
    /// </summary>
    private (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? PlanRollingTurnAbout(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        RollingTurnAbout rolling
    )
    {
        double forwardDeg = ForwardBearingDeg(rolling.Edge, ctx.Aircraft.TrueHeading.Degrees);
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        foreach (double rate in ShortOfBarBrakeRates(ctx.Category))
        {
            if (!MayBrakeAt(ctx, rolling, rate))
            {
                continue;
            }

            double brakeFt = BrakeToPivotFt(speedKts, rolling.PivotKts, rate);
            LatLon end = GeoMath.ProjectPoint(ctx.Aircraft.Position, new TrueHeading(forwardDeg), brakeFt / GeoMath.FeetPerNm);
            var brake = new TurnAboutBrakeLeg(end, forwardDeg, rolling.PivotKts, rate);
            if (
                (SolveTaxiwayTurnAbout(route, seg, ctx, new TurnAboutPose(end, forwardDeg), mirror: false) is { } plan)
                && rolling.Clears(seg, plan, brake)
            )
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.LogDebug(
                        "[Nav] {Callsign}: rolling at {Speed:F1} kt into a turn about on {Taxiway}; "
                            + "brakes {Brake:F0} ft at {Rate:F1} kt/s to {Pivot:F2} kt first",
                        ctx.Aircraft.Callsign,
                        speedKts,
                        rolling.Edge.TaxiwayName,
                        brakeFt,
                        rate,
                        rolling.PivotKts
                    );
                }
                return (plan, brake);
            }
        }

        if (rolling.FirstCrossing is { } crossing)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: rolling at {Speed:F1} kt: no room to brake to {Pivot:F2} kt and turn about with its {Part} short of "
                        + "runway {Runway} hold line",
                    ctx.Aircraft.Callsign,
                    speedKts,
                    rolling.PivotKts,
                    AircraftBody.Describe(crossing.Part),
                    crossing.Runway.Id
                );
            }
            return null;
        }

        return PlanTurnAboutAtNodeAhead(route, seg, ctx, rolling);
    }

    /// <summary>
    /// The brake rates (kts/s) a rolling turn about may try, gentlest first: the taxi rate, then the firm rate
    /// (<see cref="CategoryPerformance.ExpediteExitDecelRate"/>). Every category but a jet tries both
    /// (<see cref="RollingTurnAboutBrakeRates"/>); a jet brakes firmly for a turn about only to keep every part short of a
    /// runway's hold line (<see cref="MayBrakeAt"/>).
    /// </summary>
    private static double[] ShortOfBarBrakeRates(AircraftCategory category) =>
        [CategoryPerformance.TaxiDecelRate(category), CategoryPerformance.ExpediteExitDecelRate(category)];

    /// <summary>
    /// Whether a rolling turn about may brake at <paramref name="rate"/>: one of <see cref="RollingTurnAboutBrakeRates"/>, or
    /// any rate once a gentler candidate has passed a runway's hold line (<see cref="RollingTurnAbout.FirstCrossing"/>).
    /// </summary>
    private static bool MayBrakeAt(PhaseContext ctx, RollingTurnAbout rolling, double rate)
    {
        bool isFirm = rate > CategoryPerformance.TaxiDecelRate(ctx.Category);
        // More than one routine rate means the category may brake firmly for any turn about (every category but a jet).
        bool firmAllowed = (rolling.FirstCrossing is not null) || (RollingTurnAboutBrakeRates(ctx.Category).Length > 1);
        return !isFirm || firmAllowed;
    }

    /// <summary>How far (ft) <paramref name="node"/> lies ahead of the aircraft along <paramref name="forwardDeg"/>.</summary>
    private static double ToNodeAheadFt(PhaseContext ctx, GroundNode node, double forwardDeg) =>
        GeoMath.AlongTrackDistanceNm(node.Position, ctx.Aircraft.Position, new TrueHeading(forwardDeg)) * GeoMath.FeetPerNm;

    /// <summary>
    /// The brake rates (kts/s) a rolling turn about tries, gentlest first: the taxi rate
    /// (<see cref="CategoryPerformance.TaxiDecelRate"/>), then, for every category but a jet, the firm rate
    /// (<see cref="CategoryPerformance.ExpediteExitDecelRate"/>). A jet never brakes firmly for a routine turn about.
    /// </summary>
    private static double[] RollingTurnAboutBrakeRates(AircraftCategory category) =>
        (category == AircraftCategory.Jet)
            ? [CategoryPerformance.TaxiDecelRate(category)]
            : [CategoryPerformance.TaxiDecelRate(category), CategoryPerformance.ExpediteExitDecelRate(category)];

    /// <summary>
    /// The turn about of a rolling aircraft with no room to brake to its pivot speed and turn about before the node ahead at
    /// any of <see cref="RollingTurnAboutBrakeRates"/>: it rolls on along the occupied edge, braking to arrive at that node at
    /// its pivot speed (at the gentlest rate that does), and turns about at the node on its own tight radius, its jog and
    /// reversal on the junction's pavement (<see cref="ArcsStayOnPavement"/>), back through the node onto the reversed route.
    /// Every turn about tried here must keep every part short of every runway's hold line too (<see cref="RollingTurnAbout.Clears"/>).
    ///
    /// <para>
    /// When no rate reaches the pivot speed by the node, it rolls on past the node onto the edge's straight continuation and
    /// turns about inside that (<see cref="PlanTurnAboutOnContinuation"/>), and with no room there it has none: it never turns
    /// about at a node it has overrun, which would slide it back to the node. When the turn about at the node leaves the
    /// junction's pavement, its corner fillets counted (<see cref="JunctionPavement"/>), it tries the continuation too, and
    /// with no room there it has none: it never turns about off the pavement. Null when none of these solves.
    /// </para>
    /// </summary>
    private static (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? PlanTurnAboutAtNodeAhead(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        RollingTurnAbout rolling
    )
    {
        GroundEdge edge = rolling.Edge;
        double pivotKts = rolling.PivotKts;
        double forwardDeg = ForwardBearingDeg(edge, ctx.Aircraft.TrueHeading.Degrees);
        GroundNode nodeAhead = NodeAhead(edge, forwardDeg);
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double toNodeFt = ToNodeAheadFt(ctx, nodeAhead, forwardDeg);
        double[] stopsByTheNode = [.. RollingTurnAboutBrakeRates(ctx.Category).Where(r => BrakeToPivotFt(speedKts, pivotKts, r) <= toNodeFt)];
        if (stopsByTheNode.Length == 0)
        {
            return PlanTurnAboutOnContinuation(route, seg, ctx, (edge, nodeAhead), rolling);
        }

        double rate = stopsByTheNode[0];
        var atNode = new TurnAboutSite
        {
            Edge = edge,
            ReturnNodeId = seg.ToNodeId,
            Pose = new TurnAboutPose(nodeAhead.Position, forwardDeg),
            Pavement = JunctionPavement(nodeAhead),
            MayReAim = false,
            Mirror = false,
        };
        var brake = new TurnAboutBrakeLeg(nodeAhead.Position, forwardDeg, pivotKts, rate);
        if ((SolveTurnAboutAt(route, seg, ctx, atNode) is { } plan) && rolling.Clears(seg, plan, brake))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: rolling at {Speed:F1} kt, {ToNode:F0} ft short of node {Node}: no room to turn about before it; "
                        + "rolls on to it at {Rate:F1} kt/s and turns about there",
                    ctx.Aircraft.Callsign,
                    speedKts,
                    toNodeFt,
                    nodeAhead.Id,
                    rate
                );
            }
            return (plan, brake);
        }

        if (PlanTurnAboutOnContinuation(route, seg, ctx, (edge, nodeAhead), rolling) is { } onContinuation)
        {
            return onContinuation;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: no room to turn about before node {Node} on {Taxiway}, at it on its pavement, or on a straight edge beyond it",
                ctx.Aircraft.Callsign,
                nodeAhead.Id,
                edge.TaxiwayName
            );
        }
        return null;
    }

    /// <summary>
    /// The turn about of a rolling aircraft that cannot reach its pivot speed by the node ahead, or whose node pose there
    /// leaves the junction's pavement (<see cref="PlanTurnAboutAtNodeAhead"/>): it rolls on past the node onto the straight
    /// edge continuing the occupied one (a turn-about taxiway within <see cref="ContinuationMaxBendDeg"/> of its bearing),
    /// braking at the gentlest of <see cref="RollingTurnAboutBrakeRates"/> whose braking still ends inside that edge (its
    /// chord on the pavement, below), and
    /// turns about inside it two turning radii past the node, or where its braking ends when that is further, rolling out
    /// facing back through the node. The brake leg's chord, from the aircraft to where its braking ends, must stay on the
    /// junction's pavement as a turn about at the node must (<see cref="ChordStaysOnPavement"/>), checked for each rate in
    /// turn: the gentlest rate whose braking ends inside the edge with its chord on the pavement wins. When that turn about
    /// would carry a part past a runway's hold line (<see cref="RollingTurnAbout.Clears"/>), the next rate is tried, the firm
    /// rate whatever the category (<see cref="MayBrakeAt"/>). Null when no such edge continues the occupied one, no rate's
    /// braking ends inside it with its chord on the pavement, the turn about does not solve there, or none keeps every part
    /// short of the hold lines.
    /// </summary>
    private static (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? PlanTurnAboutOnContinuation(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        (GroundEdge Occupied, GroundNode NodeAhead) junction,
        RollingTurnAbout rolling
    )
    {
        (GroundEdge occupied, GroundNode nodeAhead) = junction;
        double forwardDeg = ForwardBearingDeg(occupied, ctx.Aircraft.TrueHeading.Degrees);
        if (TurnAboutContinuation(ctx, junction, forwardDeg) is not { } next)
        {
            return null;
        }

        double nextDeg = GeoMath.BearingTo(nodeAhead.Position, next.OtherNode(nodeAhead).Position);
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        double toNodeFt = ToNodeAheadFt(ctx, nodeAhead, forwardDeg);
        double nextFt = next.DistanceNm * GeoMath.FeetPerNm;
        double PastNodeFt(double rate) => Math.Max(2.0 * radiusFt, BrakeToPivotFt(ctx.Aircraft.IndicatedAirspeed, rolling.PivotKts, rate) - toNodeFt);
        LatLon EndOf(double rate) => GeoMath.ProjectPoint(nodeAhead.Position, new TrueHeading(nextDeg), PastNodeFt(rate) / GeoMath.FeetPerNm);
        foreach (double rate in ShortOfBarBrakeRates(ctx.Category))
        {
            if (!MayBrakeAt(ctx, rolling, rate) || ((PastNodeFt(rate) + radiusFt) >= nextFt) || !ChordStaysOnPavement(ctx, nodeAhead, EndOf(rate)))
            {
                continue;
            }

            LatLon end = EndOf(rate);
            double chordDeg = GeoMath.BearingTo(ctx.Aircraft.Position, end);
            var site = new TurnAboutSite
            {
                Edge = next,
                ReturnNodeId = nodeAhead.Id,
                Pose = new TurnAboutPose(end, chordDeg),
                Pavement = null,
                MayReAim = false,
                Mirror = false,
            };
            if (SolveTurnAboutAt(route, seg, ctx, site) is not { } plan)
            {
                continue;
            }

            var brake = new TurnAboutBrakeLeg(end, chordDeg, rolling.PivotKts, rate);
            if (!rolling.Clears(seg, plan, brake))
            {
                continue;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: no turn about at node {Node}; rolls on {Past:F0} ft past it onto {Taxiway} edge {A}-{B} "
                        + "at {Rate:F1} kt/s and turns about there",
                    ctx.Aircraft.Callsign,
                    nodeAhead.Id,
                    PastNodeFt(rate),
                    next.TaxiwayName,
                    next.Nodes[0].Id,
                    next.Nodes[1].Id,
                    rate
                );
            }
            return (plan, brake);
        }

        return null;
    }

    /// <summary>
    /// The straight edge continuing <paramref name="junction"/>'s occupied edge past its node ahead that a rolling turn about
    /// may roll on to (<see cref="PlanTurnAboutOnContinuation"/>): the turn-about taxiway (<see cref="IsTurnAboutTaxiway"/>) at
    /// that node, other than the occupied edge, nearest <paramref name="forwardDeg"/>, when it lies within
    /// <see cref="ContinuationMaxBendDeg"/> of it; null otherwise.
    /// </summary>
    private static GroundEdge? TurnAboutContinuation(PhaseContext ctx, (GroundEdge Occupied, GroundNode NodeAhead) junction, double forwardDeg)
    {
        (GroundEdge occupied, GroundNode nodeAhead) = junction;
        if (ctx.GroundLayout is not { } layout)
        {
            return null;
        }

        GroundEdge? next = nodeAhead
            .Edges.OfType<GroundEdge>()
            .Where(e => !ReferenceEquals(e, occupied) && IsTurnAboutTaxiway(e, layout))
            .MinBy(e => BendDeg(nodeAhead, e, forwardDeg));
        return ((next is not null) && (BendDeg(nodeAhead, next, forwardDeg) <= ContinuationMaxBendDeg)) ? next : null;
    }

    /// <summary>
    /// Whether the brake leg's chord from the aircraft to <paramref name="end"/>, on the straight edge beyond
    /// <paramref name="nodeAhead"/>, stays on that junction's pavement (<see cref="ChordStaysOnJunctionPavement"/>) within
    /// <see cref="JunctionPavementBoundFt"/>, the samples at a node with no fillet judged from one turn-about radius past the
    /// aircraft; logged when it does not.
    /// </summary>
    private static bool ChordStaysOnPavement(PhaseContext ctx, GroundNode nodeAhead, LatLon end)
    {
        double boundFt = JunctionPavementBoundFt(ctx);
        if (ChordStaysOnJunctionPavement(nodeAhead, ctx.Aircraft.Position, end, boundFt, TurnAboutFitOf(ctx).RadiusFt))
        {
            return true;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: no turn about past node {Node}: the brake leg's chord onto the edge beyond leaves its pavement ({Bound:F1} ft), "
                    + "from {Offset:F1} ft off it",
                ctx.Aircraft.Callsign,
                nodeAhead.Id,
                boundFt,
                JunctionPavement(nodeAhead).Min(l => GeoMath.DistanceToSegmentFt(ctx.Aircraft.Position, l.A, l.B))
            );
        }
        return false;
    }

    /// <summary>
    /// A rolling aircraft with no room to turn about on <paramref name="edge"/> (<see cref="PlanRollingTurnAbout"/> found none):
    /// it brakes to a stop straight ahead along the edge and holds there (<see cref="_turnAboutHold"/>), and says the turn-about
    /// refusal once (<see cref="SayUnableToTurnAbout"/>). It brakes at the taxi rate when that stops it short of the node ahead
    /// with its nose and wingtips short of every runway's hold line (<see cref="ProjectTurnAboutStop"/>; the tail
    /// trails). Otherwise it brakes at the firm rate, except a jet whose taxi-rate stop past the node, its nose and wingtips
    /// short of the hold lines, ends on the straight edge beyond, on its pavement (<see cref="TaxiRateStopStaysOnTheContinuation"/>),
    /// which keeps its taxi rate and stops past the node: a jet brakes firmly only to stop short of a hold line or where its
    /// stop straight ahead would not end on that edge. A firm stop that still carries a part past a hold line is logged as an
    /// overrun. The unable names a runway only when that runway's hold line governs the stop: the taxi-rate stop would carry a
    /// part past it, or a turn about from where the stop ends would (<see cref="HoldingShortOf"/>); never after an overrun.
    /// Logged as a warning.
    /// </summary>
    private void HoldUnableToTurnAbout(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, RollingTurnAbout rolling)
    {
        GroundEdge edge = rolling.Edge;
        double forwardDeg = ForwardBearingDeg(edge, ctx.Aircraft.TrueHeading.Degrees);
        GroundNode nodeAhead = NodeAhead(edge, forwardDeg);
        double roomFt = ToNodeAheadFt(ctx, nodeAhead, forwardDeg);
        bool TaxiStopFits(double taxiStopFt) =>
            ((ctx.Category == AircraftCategory.Jet) && TaxiRateStopStaysOnTheContinuation(ctx, (edge, nodeAhead), forwardDeg, taxiStopFt))
            || (taxiStopFt <= roomFt);
        TurnAboutStop stop = ProjectTurnAboutStop(ctx, rolling.Footprint, forwardDeg, TaxiStopFits);
        HoldLineCrossing? governing =
            (stop.Overrun is null) ? HoldingShortOf(route, seg, ctx, rolling, (stop.Point, forwardDeg), stop.TaxiStopCrossing) : null;
        string? runway = (governing is { } bar) ? RunwayNamed(ctx, bar.Runway) : null;
        _turnAboutHold = new TurnAboutHold(stop.Point, forwardDeg, stop.Rate, edge.TaxiwayName, runway, UnableSaid: false);
        Log.LogWarning(
            "[Nav] {Callsign}: no room to turn about on {Taxiway} rolling at {Speed:F1} kt; stops in {Stop:F0} ft at {Rate:F1} kt/s "
                + "with {Room:F0} ft of room to node {Node} (runway hold line: {Runway}), holds and says unable",
            ctx.Aircraft.Callsign,
            edge.TaxiwayName,
            ctx.Aircraft.IndicatedAirspeed,
            stop.DistanceFt,
            stop.Rate,
            roomFt,
            nodeAhead.Id,
            runway ?? "none"
        );
        LogOverrun(ctx, stop);
    }

    /// <summary>
    /// The stop an aircraft with no room to turn about makes straight ahead on <see cref="TurnAboutStop.Point"/>'s bearing
    /// (<see cref="ProjectTurnAboutStop"/>).
    /// </summary>
    /// <param name="Point">Where it comes to rest.</param>
    /// <param name="DistanceFt">How far (ft) ahead of where it stands that is.</param>
    /// <param name="Rate">The brake rate (kts/s): the taxi rate, or the firm rate when the taxi-rate stop does not do.</param>
    /// <param name="TaxiStopCrossing">The first leading part past a runway's hold line where the taxi-rate stop ends; null when none.</param>
    /// <param name="Overrun">
    /// The first leading part past a runway's hold line where a firm stop still ends; null when none, or at the taxi rate.
    /// </param>
    private readonly record struct TurnAboutStop(
        LatLon Point,
        double DistanceFt,
        double Rate,
        HoldLineCrossing? TaxiStopCrossing,
        HoldLineCrossing? Overrun
    );

    /// <summary>
    /// Where an aircraft with no room to turn about stops, braking straight ahead on <paramref name="forwardDeg"/> from its
    /// speed to rest (<see cref="BrakeToPivotFt"/>), shared by the rolling stop (<see cref="HoldUnableToTurnAbout"/>) and the
    /// one from rest (<see cref="HoldUnableFromRest"/>): at the taxi rate when that stop keeps its nose and wingtips short of
    /// every runway's hold line in <paramref name="footprint"/> (the tail trails) and <paramref name="taxiStopFits"/> its
    /// distance, else at the firm rate (<see cref="CategoryPerformance.ExpediteExitDecelRate"/>), whose stop is an overrun
    /// when a leading part still ends past a hold line.
    /// </summary>
    private static TurnAboutStop ProjectTurnAboutStop(
        PhaseContext ctx,
        HoldLineFootprint? footprint,
        double forwardDeg,
        Func<double, bool> taxiStopFits
    )
    {
        LatLon from = ctx.Aircraft.Position;
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double taxiRate = CategoryPerformance.TaxiDecelRate(ctx.Category);
        double taxiStopFt = BrakeToPivotFt(speedKts, 0.0, taxiRate);
        HoldLineCrossing? taxiStopCrossing = LeadingPartsCrossing(footprint, from, forwardDeg, taxiStopFt);
        bool fits = taxiStopFits(taxiStopFt);
        bool taxiRateStops = (taxiStopCrossing is null) && fits;
        double rate = taxiRateStops ? taxiRate : CategoryPerformance.ExpediteExitDecelRate(ctx.Category);
        double stopFt = BrakeToPivotFt(speedKts, 0.0, rate);
        LatLon stopPoint = GeoMath.ProjectPoint(from, new TrueHeading(forwardDeg), stopFt / GeoMath.FeetPerNm);
        HoldLineCrossing? overrun = taxiRateStops ? null : LeadingPartsCrossing(footprint, from, forwardDeg, stopFt);
        return new TurnAboutStop(stopPoint, stopFt, rate, taxiStopCrossing, overrun);
    }

    /// <summary>
    /// The first part of the aircraft past a runway's hold line in <paramref name="footprint"/> when it stops
    /// <paramref name="stopFt"/> straight ahead of <paramref name="from"/> on <paramref name="bearingDeg"/>, its nose and
    /// wingtips judged where it stops (the tail trails); null when none is, or with no footprint.
    /// </summary>
    private static HoldLineCrossing? LeadingPartsCrossing(HoldLineFootprint? footprint, LatLon from, double bearingDeg, double stopFt)
    {
        LatLon stop = GeoMath.ProjectPoint(from, new TrueHeading(bearingDeg), stopFt / GeoMath.FeetPerNm);
        return footprint?.FirstCrossing(stop, bearingDeg, AircraftBody.LeadingParts);
    }

    /// <summary>Logs <paramref name="stop"/>'s overrun, when it has one, as a warning.</summary>
    private static void LogOverrun(PhaseContext ctx, TurnAboutStop stop)
    {
        if (stop.Overrun is { } past)
        {
            Log.LogWarning(
                "[Nav] {Callsign}: overrun: even at the firm rate its {Part} stops past runway {Runway} hold line",
                ctx.Aircraft.Callsign,
                AircraftBody.Describe(past.Part),
                past.Runway.Id
            );
        }
    }

    /// <summary>
    /// The runway hold line a rolling aircraft's stop with no room to turn about holds short of (<see cref="HoldUnableToTurnAbout"/>):
    /// the one its taxi-rate stop would carry a part past (<paramref name="taxiStopCrossing"/>), else the one a turn about solved
    /// from where it stops (<paramref name="stop"/>) would; null when neither line governs the stop, so a line that refused
    /// only a candidate further on is not named.
    /// </summary>
    private HoldLineCrossing? HoldingShortOf(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        RollingTurnAbout rolling,
        (LatLon Point, double BearingDeg) stop,
        HoldLineCrossing? taxiStopCrossing
    )
    {
        if (taxiStopCrossing is not null)
        {
            return taxiStopCrossing;
        }

        return (SolveTaxiwayTurnAbout(route, seg, ctx, new TurnAboutPose(stop.Point, stop.BearingDeg), mirror: false) is { } plan)
            ? rolling.TurnAboutCrossing(seg, plan)
            : null;
    }

    /// <summary>
    /// An aircraft at rest, or still creeping at up to its pivot speed (<see cref="IsAtPivotSpeed"/>), whose turn about, or
    /// entry arc, would carry <paramref name="crossing"/>'s part past a runway's hold line: it brakes to a stop straight ahead
    /// on its own heading and holds there (<see cref="_turnAboutHold"/>), and says the turn-about refusal once
    /// (<see cref="SayUnableToTurnAbout"/>), naming the taxiway it stands on (<see cref="TaxiwayStoodOn"/>), if any. The stop
    /// is judged where it ends, as the rolling one is (<see cref="ProjectTurnAboutStop"/>): at the taxi rate when its nose and
    /// wingtips end short of every hold line in <paramref name="footprint"/>, else at the firm rate. The unable names the
    /// runway whose line the taxi-rate stop would pass, else <paramref name="crossing"/>'s; none after an overrun, which holds
    /// short of no runway. Logged as a warning.
    /// </summary>
    private void HoldUnableFromRest(PhaseContext ctx, HoldLineFootprint footprint, HoldLineCrossing crossing)
    {
        string? taxiway = TaxiwayStoodOn(ctx);
        double headingDeg = ctx.Aircraft.TrueHeading.Degrees;
        TurnAboutStop stop = ProjectTurnAboutStop(ctx, footprint, headingDeg, static _ => true);
        RunwayInfo? governing = (stop.Overrun is null) ? (stop.TaxiStopCrossing ?? crossing).Runway : null;
        string? runway = (governing is not null) ? RunwayNamed(ctx, governing) : null;
        _turnAboutHold = new TurnAboutHold(stop.Point, headingDeg, stop.Rate, taxiway, runway, UnableSaid: false);
        Log.LogWarning(
            "[Nav] {Callsign}: from rest, {Part} would pass runway {Runway} hold line turning about on {Taxiway}; stops in {Stop:F1} ft "
                + "at {Rate:F1} kt/s (runway hold line: {Named}), holds and says unable",
            ctx.Aircraft.Callsign,
            AircraftBody.Describe(crossing.Part),
            RunwayNamed(ctx, crossing.Runway),
            taxiway ?? "no taxiway",
            stop.DistanceFt,
            stop.Rate,
            runway ?? "none"
        );
        LogOverrun(ctx, stop);
    }

    /// <summary>
    /// The taxiway an aircraft at rest stands on, as its unable names it: that of the straight taxi edge it is on
    /// (<see cref="AirportGroundLayout.FindOccupiedTaxiEdge"/>); standing on a node, where no edge's perpendicular falls
    /// strictly inside it, that of the straight taxi edge adjoining the nearest node, within
    /// <see cref="AirportGroundLayout.OnTaxiEdgeMaxOffsetFt"/>, that lies most nearly along its heading either way. Null when
    /// there is neither, or the edge has no name.
    /// </summary>
    private static string? TaxiwayStoodOn(PhaseContext ctx)
    {
        if (ctx.GroundLayout is not { } layout)
        {
            return null;
        }

        LatLon position = ctx.Aircraft.Position;
        GroundEdge? edge = layout.FindOccupiedTaxiEdge(position) ?? AdjoiningTaxiEdgeAlong(layout, position, ctx.Aircraft.TrueHeading.Degrees);
        return (edge?.TaxiwayName is { Length: > 0 } name) ? name : null;
    }

    /// <summary>
    /// The straight taxi edge (no runway centreline, no ramp connector) adjoining the node nearest <paramref name="position"/>,
    /// when that node lies within <see cref="AirportGroundLayout.OnTaxiEdgeMaxOffsetFt"/>, whose bearing from the node lies
    /// nearest <paramref name="headingDeg"/> or its reciprocal; null when there is none.
    /// </summary>
    private static GroundEdge? AdjoiningTaxiEdgeAlong(AirportGroundLayout layout, LatLon position, double headingDeg)
    {
        if (
            (layout.FindNearestNode(position) is not { } node)
            || ((GeoMath.DistanceNm(position, node.Position) * GeoMath.FeetPerNm) > AirportGroundLayout.OnTaxiEdgeMaxOffsetFt)
        )
        {
            return null;
        }

        double AxisOffDeg(GroundEdge edge)
        {
            double offDeg = GeoMath.AbsBearingDifference(GeoMath.BearingTo(node.Position, edge.OtherNode(node).Position), headingDeg);
            return Math.Min(offDeg, 180.0 - offDeg);
        }

        return node.Edges.OfType<GroundEdge>().Where(e => !e.IsRunwayCenterline && !e.IsRamp).MinBy(AxisOffDeg);
    }

    /// <summary>
    /// The runway an unable names for <paramref name="runway"/>, as a runway-crossing hold short's report names it: the end a pilot
    /// names it by (<see cref="RunwayCrossingEnd.Spoken"/>: the active end, else the nearest).
    /// </summary>
    private static string RunwayNamed(PhaseContext ctx, RunwayInfo runway) =>
        RunwayCrossingEnd.Spoken(ctx.Aircraft, runway.Id.ToString(), ctx.GroundLayout, ctx.ActiveRunways);

    /// <summary>
    /// The unable an aircraft with no room to turn about says (<see cref="_turnAboutHold"/>), routed as a pilot's unsolicited call
    /// is (<see cref="PilotResponder.RouteByTunedPosition"/>): with a runway, the refusal that holds short of it
    /// (<see cref="PilotResponder.BuildUnableNoRoomToTurnAroundAtRunway"/>), else the one that asks for a route ahead
    /// (<see cref="PilotResponder.BuildUnableNoRoomToTurnAround"/>), each naming <paramref name="hold"/>'s taxiway when it
    /// stands on one. Said from the first tick of the stop, whose context carries the session's solo mode and student
    /// position; the stop is planned when the clearance is dispatched, whose context does not.
    /// </summary>
    private static void SayUnableToTurnAbout(PhaseContext ctx, TurnAboutHold hold)
    {
        PilotSpeechText unable = (hold.Runway, hold.Taxiway) switch
        {
            ({ } runway, var taxiway) => PilotResponder.BuildUnableNoRoomToTurnAroundAtRunway(ctx.Aircraft, taxiway, runway),
            (null, var taxiway) => PilotResponder.BuildUnableNoRoomToTurnAround(ctx.Aircraft, taxiway),
        };
        PilotResponder.RouteByTunedPosition(ctx.Aircraft, PilotReportRouting.From(ctx), unable);
    }

    /// <summary>
    /// Whether a rolling jet's taxi-rate stop straight ahead, <paramref name="taxiStopFt"/> on from where it stands, ends on the
    /// straight edge continuing <paramref name="junction"/>'s occupied edge past its node ahead (<see cref="TurnAboutContinuation"/>)
    /// (<see cref="HoldUnableToTurnAbout"/>): that edge is longer than the stop's overrun past the node (a runway's hold line
    /// beyond is the caller's footprint check, <see cref="LeadingPartsCrossing"/>), and the stop, its chord from the
    /// aircraft with it, stays on the junction's pavement (<see cref="StopStaysOnJunctionPavement"/>). Logged when it does not.
    /// </summary>
    private static bool TaxiRateStopStaysOnTheContinuation(
        PhaseContext ctx,
        (GroundEdge Occupied, GroundNode NodeAhead) junction,
        double forwardDeg,
        double taxiStopFt
    )
    {
        GroundNode nodeAhead = junction.NodeAhead;
        if (TurnAboutContinuation(ctx, junction, forwardDeg) is not { } next)
        {
            return false;
        }

        GroundNode farNode = next.OtherNode(nodeAhead);
        double overrunFt = taxiStopFt - ToNodeAheadFt(ctx, nodeAhead, forwardDeg);
        double continuationFt = next.DistanceNm * GeoMath.FeetPerNm;
        LatLon stopPoint = GeoMath.ProjectPoint(ctx.Aircraft.Position, new TrueHeading(forwardDeg), taxiStopFt / GeoMath.FeetPerNm);
        double boundFt = JunctionPavementBoundFt(ctx);
        bool stays =
            (overrunFt < continuationFt)
            && StopStaysOnJunctionPavement(nodeAhead, ctx.Aircraft.Position, stopPoint, boundFt, TurnAboutFitOf(ctx).RadiusFt);
        if (!stays)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: a taxi-rate stop {Overrun:F0} ft past node {Node} does not end on {Taxiway} edge {A}-{B} beyond it "
                        + "({Length:F0} ft) or on the junction's pavement",
                    ctx.Aircraft.Callsign,
                    overrunFt,
                    nodeAhead.Id,
                    next.TaxiwayName,
                    nodeAhead.Id,
                    farNode.Id,
                    continuationFt
                );
            }
        }

        return stays;
    }

    /// <summary>How far (deg) <paramref name="edge"/>, leaving <paramref name="node"/>, bends off <paramref name="forwardDeg"/>.</summary>
    private static double BendDeg(GroundNode node, GroundEdge edge, double forwardDeg) =>
        GeoMath.AbsBearingDifference(GeoMath.BearingTo(node.Position, edge.OtherNode(node).Position), forwardDeg);

    /// <summary>
    /// How far (ft) an aircraft rolls braking from <paramref name="speedKts"/> to <paramref name="pivotKts"/> at
    /// <paramref name="rateKtsPerSec"/>.
    /// </summary>
    private static double BrakeToPivotFt(double speedKts, double pivotKts, double rateKtsPerSec) =>
        Math.Max(0.0, (speedKts * speedKts) - (pivotKts * pivotKts)) / (2.0 * rateKtsPerSec) * GroundStopBraking.FeetPerSecondPerKt;

    /// <summary>The bearing (deg true) along <paramref name="edge"/> nearer <paramref name="headingDeg"/>: the way an aircraft on it rolls.</summary>
    private static double ForwardBearingDeg(GroundEdge edge, double headingDeg)
    {
        double edgeBearingDeg = GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[1].Position);
        return (GeoMath.AbsBearingDifference(edgeBearingDeg, headingDeg) <= 90.0) ? edgeBearingDeg : (edgeBearingDeg + 180.0) % 360.0;
    }

    /// <summary>The end node of <paramref name="edge"/> that <paramref name="forwardDeg"/> runs toward.</summary>
    private static GroundNode NodeAhead(GroundEdge edge, double forwardDeg) =>
        (GeoMath.AbsBearingDifference(GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[1].Position), forwardDeg) <= 90.0)
            ? edge.Nodes[1]
            : edge.Nodes[0];

    /// <summary>
    /// The pavement a turn about at <paramref name="node"/>, or a brake leg's chord through it, may use, as centreline pieces:
    /// the straight edges meeting at the node, and the junction's own corner fillets (<see cref="JunctionFillets"/>), each
    /// fillet as <see cref="FilletPavementPieces"/> chords along its curve.
    /// </summary>
    private static List<(LatLon A, LatLon B)> JunctionPavement(GroundNode node) =>
        [
            .. node.Edges.OfType<GroundEdge>().Select(e => (e.Nodes[0].Position, e.Nodes[1].Position)),
            .. JunctionFillets(node).SelectMany(FilletCentreline),
        ];

    /// <summary>
    /// The junction's own corner fillets at <paramref name="node"/> (<see cref="JunctionPavement"/>): the <see cref="GroundArc"/>s
    /// at the node or at the far end of one of the straight edges meeting there whose tangent nodes all lie within
    /// <see cref="JunctionFilletReachFt"/> of the node, never a neighbouring junction's.
    /// </summary>
    private static GroundArc[] JunctionFillets(GroundNode node) =>
        [
            .. node
                .Edges.OfType<GroundEdge>()
                .Select(e => e.OtherNode(node))
                .Prepend(node)
                .SelectMany(n => n.Edges.OfType<GroundArc>())
                .Distinct()
                .Where(a => a.Nodes.All(n => FeetBetween(node.Position, n.Position) <= JunctionFilletReachFt)),
        ];

    /// <summary>
    /// How far (ft) from a junction's node its own corner fillets' tangent nodes may lie (<see cref="JunctionFillets"/>): the
    /// fillet generator's tangent-distance cap (<see cref="FilletConstants.MaxTangentDistFt"/>), measured along the arm, plus a
    /// foot of slack for a tangent node placed at the cap whose straight-line distance rounds just past it.
    /// </summary>
    private const double JunctionFilletReachFt = FilletConstants.MaxTangentDistFt + 1.0;

    /// <summary>How many straight pieces a corner fillet's curve is laid as in <see cref="JunctionPavement"/>.</summary>
    private const int FilletPavementPieces = 16;

    /// <summary><paramref name="fillet"/>'s curve as <see cref="FilletPavementPieces"/> chords, evenly spaced in the curve parameter.</summary>
    private static IEnumerable<(LatLon A, LatLon B)> FilletCentreline(GroundArc fillet)
    {
        CubicBezier curve = fillet.ToBezier();
        LatLon previous = fillet.Nodes[0].Position;
        for (int i = 1; i <= FilletPavementPieces; i++)
        {
            (double lat, double lon) = curve.Evaluate((double)i / FilletPavementPieces);
            var point = new LatLon(lat, lon);
            yield return (previous, point);
            previous = point;
        }
    }

    /// <summary>
    /// How far (ft) the centre of a <paramref name="aircraftType"/> may stray from a junction's centrelines and corner fillets
    /// (<see cref="StaysOnJunctionPavement"/>) with its main gear still on the pavement: its taxiway half-width
    /// (<see cref="TurnAboutFitResult.HalfWidthFt"/>), less half its main-gear width where the FAA record gives one.
    /// </summary>
    internal static double JunctionPavementBoundFt(string aircraftType, AircraftCategory category) =>
        TurnAboutFit.Evaluate(aircraftType, category).HalfWidthFt - ((MainGearWidthFt(aircraftType) ?? 0.0) / 2.0);

    /// <summary>
    /// <see cref="JunctionPavementBoundFt(string, AircraftCategory)"/> for the aircraft of <paramref name="ctx"/>: a junction's
    /// pavement is bounded by the type's taxiway half-width wherever the aircraft stands, a runway node's taxiway stubs
    /// included. Only the turn about on a runway centreline edge itself is judged against the runway's half-width
    /// (<see cref="TurnAboutFitOf"/>).
    /// </summary>
    public static double JunctionPavementBoundFt(PhaseContext ctx) => JunctionPavementBoundFt(ctx.Aircraft.AircraftType, ctx.Category);

    /// <summary>
    /// Whether every one of <paramref name="samples"/> lies within <paramref name="boundFt"/> of the pavement at
    /// <paramref name="node"/> (<see cref="JunctionPavement"/>): the straight edges meeting there and its corner fillets.
    /// </summary>
    public static bool StaysOnJunctionPavement(GroundNode node, IEnumerable<LatLon> samples, double boundFt) =>
        SamplesStayOnPavement(samples, JunctionPavement(node), boundFt);

    /// <summary>
    /// Whether the straight chord from <paramref name="from"/> (the aircraft) to <paramref name="to"/>, sampled every
    /// <see cref="ChordSampleSpacingFt"/>, stays on the pavement at <paramref name="node"/> (<see cref="StaysOnJunctionPavement"/>)
    /// inside the junction: the brake leg a rolling turn about flies onto the straight edge beyond the node. The aircraft's own
    /// position is on pavement whatever its offset, so only the stretch inside the junction is held to it: the samples no
    /// farther from the node than its farthest fillet tangent point (<see cref="JunctionFillets"/>), or, at a node with no
    /// fillet, those at least <paramref name="clearOfStartFt"/> past <paramref name="from"/>.
    /// </summary>
    public static bool ChordStaysOnJunctionPavement(GroundNode node, LatLon from, LatLon to, double boundFt, double clearOfStartFt)
    {
        double lengthFt = GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;
        int pieces = Math.Max(1, (int)Math.Ceiling(lengthFt / ChordSampleSpacingFt));
        var bearing = new TrueHeading(GeoMath.BearingTo(from, to));
        GroundArc[] fillets = JunctionFillets(node);
        double junctionReachFt = fillets.SelectMany(a => a.Nodes).Select(n => FeetBetween(node.Position, n.Position)).DefaultIfEmpty(0.0).Max();
        bool InsideJunction(LatLon p) =>
            (fillets.Length > 0) ? (FeetBetween(node.Position, p) <= junctionReachFt) : (FeetBetween(from, p) >= clearOfStartFt);
        IEnumerable<LatLon> samples = Enumerable
            .Range(0, pieces + 1)
            .Select(i => GeoMath.ProjectPoint(from, bearing, lengthFt * i / pieces / GeoMath.FeetPerNm))
            .Where(InsideJunction);
        return StaysOnJunctionPavement(node, samples, boundFt);
    }

    /// <summary>
    /// Whether a stop straight ahead from <paramref name="from"/> (the aircraft) to <paramref name="stop"/>, past
    /// <paramref name="node"/>, stays on that junction's pavement: its chord inside the junction
    /// (<see cref="ChordStaysOnJunctionPavement"/>), and the stop point itself wherever it lies (<see cref="StaysOnJunctionPavement"/>).
    /// </summary>
    public static bool StopStaysOnJunctionPavement(GroundNode node, LatLon from, LatLon stop, double boundFt, double clearOfStartFt) =>
        ChordStaysOnJunctionPavement(node, from, stop, boundFt, clearOfStartFt) && StaysOnJunctionPavement(node, [stop], boundFt);

    /// <summary>How far apart (ft) <paramref name="a"/> and <paramref name="b"/> are.</summary>
    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>How far apart (ft) the samples of a brake leg's chord are (<see cref="ChordStaysOnJunctionPavement"/>).</summary>
    private const double ChordSampleSpacingFt = 2.0;

    /// <summary>
    /// Whether every one of <paramref name="samples"/> lies within <paramref name="boundFt"/> of one of <paramref name="pavement"/>.
    /// </summary>
    private static bool SamplesStayOnPavement(IEnumerable<LatLon> samples, List<(LatLon A, LatLon B)> pavement, double boundFt) =>
        samples.All(p => pavement.Any(l => GeoMath.DistanceToSegmentFt(p, l.A, l.B) <= boundFt));

    /// <summary>
    /// Whether every sample of <paramref name="plan"/>'s jog and reversal lies on <paramref name="pavement"/>, the junction's
    /// pavement a turn about at a node may use (<see cref="JunctionPavement"/>), within <see cref="JunctionPavementBoundFt"/>.
    /// </summary>
    private static bool ArcsStayOnPavement(PhaseContext ctx, TaxiwayTurnAboutPlan plan, List<(LatLon A, LatLon B)> pavement)
    {
        double boundFt = JunctionPavementBoundFt(ctx);
        IEnumerable<LatLon> samples = (plan.Jog is { } jog ? ArcSamples(jog) : []).Concat(ArcSamples(plan.Reversal));
        bool stays = SamplesStayOnPavement(samples, pavement, boundFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: turn about at a junction {Stays} within {Bound:F1} ft of its centrelines and corner fillets",
                ctx.Aircraft.Callsign,
                stays ? "stays" : "does not stay",
                boundFt
            );
        }
        return stays;
    }

    /// <summary>
    /// Whether the reversal from <paramref name="start"/>'s pose has a tangent through <paramref name="aimNode"/>, the node
    /// a turning diameter away it would have been aimed at. Without one there is no turn about at all and the alignment
    /// falls back to the comfortable-radius aims, whatever the re-aim or the roll-out would make of it.
    /// </summary>
    private static bool ReversalReachesAimNode(PhaseContext ctx, TurnAboutStart start, int toNodeId, LatLon aimNode)
    {
        PathPrimitiveSlowTurn? reversalToAimNode = PathPrimitiveBuilder.SlowTurnToPointDirected(
            fromLat: start.From.Lat,
            fromLon: start.From.Lon,
            fromHdgDeg: start.FromHdgDeg,
            radiusFt: start.RadiusFt,
            targetLat: aimNode.Lat,
            targetLon: aimNode.Lon,
            maxSpeedKts: CategoryPerformance.TurnAboutSpeedKts(ctx.Category, start.RadiusFt),
            toNodeId: toNodeId,
            rightTurn: start.RightTurn
        );
        if (reversalToAimNode is not null)
        {
            return true;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: no turn about on {Taxiway} at r={R:F0}ft (jog {Jog:F0}°): the reversal has no tangent to its aim node",
                ctx.Aircraft.Callsign,
                start.Edge.TaxiwayName,
                start.RadiusFt,
                start.Jog?.SweepDeg ?? 0.0
            );
        }
        return false;
    }

    /// <summary>
    /// The turn about's plan when its reversal is not re-aimed: the jog, then the reversal rolled out on the edge's own
    /// bearing back toward <paramref name="seg"/>'s to-node, with whether the straight after it holds that bearing to
    /// abeam the node (<see cref="HoldsRollOutBearing"/>).
    /// </summary>
    private static TaxiwayTurnAboutPlan BuildRolledOutTurnAbout(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        TurnAboutStart start,
        double nextTurnDeg
    )
    {
        PathPrimitiveSlowTurn reversal = PathPrimitiveBuilder.SlowTurnDirected(
            fromLat: start.From.Lat,
            fromLon: start.From.Lon,
            fromHdgDeg: start.FromHdgDeg,
            toHdgDeg: ReversedEdgeBearingDeg(start.Edge, start.ReturnNodeId),
            radiusFt: start.RadiusFt,
            maxSpeedKts: CategoryPerformance.TurnAboutSpeedKts(ctx.Category, start.RadiusFt),
            toNodeId: seg.FromNodeId,
            rightTurn: start.RightTurn
        );
        return new TaxiwayTurnAboutPlan
        {
            Edge = start.Edge,
            Jog = start.Jog,
            Reversal = reversal,
            AimSegmentIndex = -1,
            ReversalFlip = start.ReversalFlip,
            RollsOutAlongEdge = HoldsRollOutBearing(route, seg, ctx, reversal, nextTurnDeg),
        };
    }

    /// <summary>
    /// Whether the straight after a rolled-out <paramref name="reversal"/> holds its bearing to abeam <paramref name="seg"/>'s
    /// to-node (<see cref="_turnAboutRollsOutAlongEdge"/>) rather than re-centring on the node. The reversal ends off the
    /// centreline on the side opposite its own sense (a radius off after the jog, a diameter after a helicopter's lone
    /// arc), so this is only when the route then turns more than <see cref="EntryAlignmentThresholdDeg"/> to that side
    /// onto a straight edge, the aircraft already on the inside of the turn; when the main gear at that offset stays
    /// within the type's taxiway half-width (<see cref="TurnAboutFitResult.HalfWidthFt"/>) of the centreline; and when the straight is no longer than
    /// <see cref="RollOutHoldMaxRadii"/> turning radii. An aircraft type with no FAA main-gear width never holds it.
    /// </summary>
    private static bool HoldsRollOutBearing(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        PathPrimitiveSlowTurn reversal,
        double nextTurnDeg
    )
    {
        int nextIndex = route.CurrentSegmentIndex + 1;
        bool straightNext = (nextIndex < route.Segments.Count) && (route.Segments[nextIndex].Edge.Edge is GroundEdge);
        bool insideNextTurn = (Math.Abs(nextTurnDeg) > EntryAlignmentThresholdDeg) && ((nextTurnDeg > 0.0) != reversal.RightTurn);
        if (!straightNext || !insideNextTurn)
        {
            return false;
        }

        if (IsBarNode(route, ctx, seg.ToNodeId))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: turn about ends at the bar at node {Node}; it re-centres after its reversal to stop on the centreline",
                    ctx.Aircraft.Callsign,
                    seg.ToNodeId
                );
            }
            return false;
        }

        if (MainGearWidthFt(ctx.Aircraft.AircraftType) is not { } gearWidthFt)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: no FAA main-gear width for {Type}; the turn about re-centres after its reversal",
                    ctx.Aircraft.Callsign,
                    ctx.Aircraft.AircraftType
                );
            }
            return false;
        }

        return RollOutHoldFits(ctx, seg, nextTurnDeg, reversal, gearWidthFt);
    }

    /// <summary>
    /// Whether the main gear of a <paramref name="gearWidthFt"/>-wide type stays within its taxiway half-width
    /// (<see cref="TurnAboutFitResult.HalfWidthFt"/>) of the centreline at the offset a rolled-out <paramref name="reversal"/>
    /// ends at, and the straight from its end to abeam the segment's to-node is no longer than <see cref="RollOutHoldMaxFt"/>
    /// for the route's next turn.
    /// </summary>
    private static bool RollOutHoldFits(
        PhaseContext ctx,
        TaxiRouteSegment seg,
        double nextTurnDeg,
        PathPrimitiveSlowTurn reversal,
        double gearWidthFt
    )
    {
        double offsetFt = (ctx.Category == AircraftCategory.Helicopter) ? 2.0 * reversal.RadiusFt : reversal.RadiusFt;
        var bearing = new TrueHeading(reversal.ExitTangentBearingDeg);
        double straightFt =
            GeoMath.AlongTrackDistanceNm(seg.Edge.ToNode.Position, PathPrimitiveBuilder.ExitPose(reversal).Position, bearing) * GeoMath.FeetPerNm;
        bool gearFits = (offsetFt + (gearWidthFt / 2.0)) <= TurnAboutFitOf(ctx).HalfWidthFt;
        double maxFt = RollOutHoldMaxFt(reversal.RadiusFt, offsetFt, MainGearRadiusFt(ctx), nextTurnDeg);
        bool shortEnough = straightFt <= maxFt;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: turn about ends {Offset:F0} ft inside the turn at node {Node}, {Straight:F0} ft short of it: "
                    + "gear fits {GearFits}, short enough {Short} (hold up to {Max:F0} ft)",
                ctx.Aircraft.Callsign,
                offsetFt,
                seg.ToNodeId,
                straightFt,
                gearFits,
                shortEnough,
                maxFt
            );
        }
        return gearFits && shortEnough;
    }

    /// <summary>
    /// The longest straight (ft) a turn about holds its roll-out bearing over to abeam the node, rolled out
    /// <paramref name="offsetFt"/> (d) off the centreline on a turn-about radius of <paramref name="radiusFt"/> (R), with the
    /// route then turning <paramref name="nextTurnDeg"/> (δ) at the node: max(<see cref="RollOutHoldMaxRadii"/>·R,
    /// S + ρ·tan(|δ|/2) + R), ρ the comfortable main-gear radius <paramref name="mainGearRadiusFt"/>
    /// (<see cref="CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory, string?)"/>) and S = 2ρ·sin φ,
    /// cos φ = 1 − d/(2ρ), the run an S-turn at ρ takes to bring the offset back to the centreline. Over a longer straight the pilot re-centres first (AIM 2-3-4.b.1):
    /// one no longer than that S-turn, the node turn's tangent length and a turning radius has no room to.
    /// </summary>
    private static double RollOutHoldMaxFt(double radiusFt, double offsetFt, double mainGearRadiusFt, double nextTurnDeg)
    {
        double cosPhi = Math.Clamp(1.0 - (offsetFt / (2.0 * mainGearRadiusFt)), -1.0, 1.0);
        double sTurnFt = 2.0 * mainGearRadiusFt * Math.Sin(Math.Acos(cosPhi));
        double halfTurnRad = Math.Abs(nextTurnDeg) * Math.PI / 360.0;
        return Math.Max(RollOutHoldMaxRadii * radiusFt, sTurnFt + (mainGearRadiusFt * Math.Tan(halfTurnRad)) + radiusFt);
    }

    /// <summary>
    /// The floor (in turning radii, three turning diameters) of the longest straight a turn about holds its roll-out bearing
    /// over to abeam the node (<see cref="RollOutHoldMaxFt"/>).
    /// </summary>
    private const double RollOutHoldMaxRadii = 6.0;

    /// <summary>
    /// The bearing (deg true) along <paramref name="edge"/> toward its end node <paramref name="toNodeId"/>: the way a turn
    /// about on it faces once reversed.
    /// </summary>
    private static double ReversedEdgeBearingDeg(GroundEdge edge, int toNodeId)
    {
        GroundNode to = (edge.Nodes[0].Id == toNodeId) ? edge.Nodes[0] : edge.Nodes[1];
        return GeoMath.BearingTo(edge.OtherNode(to).Position, to.Position);
    }

    /// <summary>
    /// A turn-about reversal aimed past the bend at the to-node of segment <paramref name="bendSegmentIndex"/>, from the
    /// aircraft's own pose with no jog, at the first node on the leg out of the bend a turning diameter from the aircraft
    /// (<see cref="FindAimNode"/>, which still stops at a bar), with the index of the segment that node ends.
    ///
    /// <para>
    /// Only when the bend qualifies (<see cref="ReAimBoundFt"/>) and the arc and the straight from it to that node stay, at
    /// every sample, within that bound of the turn-about edge's centreline or the outgoing leg's
    /// (<see cref="CutStaysOnPavement"/>). A cut that leaves those strips crosses the unpaved wedge between the two
    /// taxiways. Null otherwise.
    /// </para>
    /// </summary>
    private static (PathPrimitiveSlowTurn Arc, int SegmentIndex)? ReAimPastTheBend(
        TaxiRoute route,
        PhaseContext ctx,
        GroundEdge edge,
        (int BendSegmentIndex, bool RightTurn) bend,
        TurnAboutPose pose
    )
    {
        (int bendSegmentIndex, bool rightTurn) = bend;
        if (ReAimBoundFt(route, ctx, bendSegmentIndex, rightTurn) is not { } boundFt)
        {
            return null;
        }

        int outgoingIndex = bendSegmentIndex + 1;
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        if (FindAimNode(route, ctx, outgoingIndex, pose.Position, 2.0 * radiusFt) is not { } aim)
        {
            return null;
        }

        if (PavedCentrelines(edge, route, outgoingIndex, aim.SegmentIndex) is not { } centrelines)
        {
            return null;
        }

        var aimNode = new LatLon(aim.Lat, aim.Lon);
        PathPrimitiveSlowTurn? arc = PathPrimitiveBuilder.SlowTurnToPointDirected(
            fromLat: pose.Position.Lat,
            fromLon: pose.Position.Lon,
            fromHdgDeg: pose.HeadingDeg,
            radiusFt: radiusFt,
            targetLat: aimNode.Lat,
            targetLon: aimNode.Lon,
            maxSpeedKts: CategoryPerformance.TurnAboutSpeedKts(ctx.Category, radiusFt),
            toNodeId: route.Segments[route.CurrentSegmentIndex].FromNodeId,
            rightTurn: rightTurn
        );
        if (arc is null)
        {
            return null;
        }

        bool fits = CutStaysOnPavement(arc, aimNode, centrelines, boundFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: bend at segment {Seg}'s node against the reversal; cut to segment {Aim}'s node {Fits} within {Bound:F1} ft",
                ctx.Aircraft.Callsign,
                bendSegmentIndex,
                aim.SegmentIndex,
                fits ? "stays" : "does not stay",
                boundFt
            );
        }
        return fits ? (arc, aim.SegmentIndex) : null;
    }

    /// <summary>
    /// The bound (ft) a cut past the bend at segment <paramref name="bendSegmentIndex"/>'s to-node must stay within of a
    /// centreline (<see cref="ReAimCutBoundFt"/>): the type's taxiway half-width less the further of its main and nose gear's
    /// reach outside the path. Null, and no re-aim, when no leg follows the bend, the bend node is a bar (a cut past it
    /// would drive through the hold-short without arriving at it), the bend does not run against the reversal's sense
    /// (<paramref name="rightTurn"/>) or is no sharper than <see cref="ReAimMinBendDeg"/> — the route would otherwise turn
    /// about to the node only to turn most of the way back — the type has no FAA main-gear width or wheelbase, or its gear
    /// reaches past the taxiway's half-width.
    /// </summary>
    private static double? ReAimBoundFt(TaxiRoute route, PhaseContext ctx, int bendSegmentIndex, bool rightTurn)
    {
        int outgoingIndex = bendSegmentIndex + 1;
        int bendNodeId = route.Segments[bendSegmentIndex].ToNodeId;
        if ((outgoingIndex >= route.Segments.Count) || IsBarNode(route, ctx, bendNodeId))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: no re-aim past node {Node}: the route ends there or holds short of it",
                    ctx.Aircraft.Callsign,
                    bendNodeId
                );
            }
            return null;
        }

        double bendDeg = GeoMath.SignedBearingDifference(
            route.Segments[bendSegmentIndex].Edge.ArrivalBearing,
            route.Segments[outgoingIndex].Edge.DepartureBearing
        );
        if (((bendDeg > 0.0) == rightTurn) || (Math.Abs(bendDeg) <= ReAimMinBendDeg))
        {
            return null;
        }

        if (MainGearWidthFt(ctx.Aircraft.AircraftType) is not { } gearWidthFt)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("[Nav] {Callsign}: no re-aim: no FAA main-gear width for {Type}", ctx.Aircraft.Callsign, ctx.Aircraft.AircraftType);
            }
            return null;
        }

        if (FaaAircraftDatabase.Get(ctx.Aircraft.AircraftType)?.WheelbaseFt is not { } wheelbaseFt)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("[Nav] {Callsign}: no re-aim: no FAA wheelbase for {Type}", ctx.Aircraft.Callsign, ctx.Aircraft.AircraftType);
            }
            return null;
        }

        double boundFt = ReAimCutBoundFt(TurnAboutFitOf(ctx), gearWidthFt, wheelbaseFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: bend {Bend:F0}° at node {Node} against the reversal; cut bound {Bound:F1} ft",
                ctx.Aircraft.Callsign,
                bendDeg,
                bendNodeId,
                boundFt
            );
        }
        if (boundFt <= 0.0)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("[Nav] {Callsign}: no re-aim: gear reaches past the type's taxiway half-width", ctx.Aircraft.Callsign);
            }
            return null;
        }

        return boundFt;
    }

    /// <summary>
    /// How far (ft) the path of the main-gear midpoint on a re-aimed cut may stray from a centreline for a type with
    /// <paramref name="fit"/>, a main gear <paramref name="gearWidthFt"/> wide and <paramref name="wheelbaseFt"/> of
    /// wheelbase: its taxiway half-width less how far its gear reaches outside that path — half the main-gear width, or,
    /// when it is further, the nose gear's reach outside a turn of the type's radius R, √(R² + WB²) − R.
    /// </summary>
    public static double ReAimCutBoundFt(TurnAboutFitResult fit, double gearWidthFt, double wheelbaseFt)
    {
        double noseOutsideFt = Math.Sqrt((fit.RadiusFt * fit.RadiusFt) + (wheelbaseFt * wheelbaseFt)) - fit.RadiusFt;
        return fit.HalfWidthFt - Math.Max(gearWidthFt / 2.0, noseOutsideFt);
    }

    /// <summary>
    /// The main-gear width (ft) of <paramref name="aircraftType"/> from its FAA aircraft characteristics record, or null
    /// for a type with no record or a record without the figure: the pavement checks then fail closed.
    /// </summary>
    private static double? MainGearWidthFt(string aircraftType) => FaaAircraftDatabase.Get(aircraftType)?.MainGearWidthFt;

    /// <summary>
    /// The centrelines a re-aimed cut may stay near: <paramref name="edge"/>'s and those of route segments
    /// <paramref name="firstOutgoing"/> through <paramref name="lastOutgoing"/>. Null when one of those segments is a
    /// curve: a leg that bends is not checked, and the reversal is not re-aimed onto it.
    /// </summary>
    private static List<(LatLon A, LatLon B)>? PavedCentrelines(GroundEdge edge, TaxiRoute route, int firstOutgoing, int lastOutgoing)
    {
        List<(LatLon A, LatLon B)> centrelines = [(edge.Nodes[0].Position, edge.Nodes[1].Position)];
        for (int i = firstOutgoing; i <= lastOutgoing; i++)
        {
            TaxiRouteSegment outgoing = route.Segments[i];
            if (outgoing.Edge.Edge is not GroundEdge)
            {
                return null;
            }

            centrelines.Add((outgoing.Edge.FromNode.Position, outgoing.Edge.ToNode.Position));
        }

        return centrelines;
    }

    /// <summary>
    /// Whether every sample of <paramref name="arc"/> and of the straight from its exit to <paramref name="aimNode"/> lies
    /// within <paramref name="boundFt"/> of one of <paramref name="centrelines"/>. The samples are the aircraft's reference
    /// point, and the bound already takes off the further of the main gear's and the nose gear's reach outside that path
    /// (<see cref="ReAimCutBoundFt"/>).
    /// </summary>
    private static bool CutStaysOnPavement(PathPrimitiveSlowTurn arc, LatLon aimNode, List<(LatLon A, LatLon B)> centrelines, double boundFt) =>
        CutSamples(arc, aimNode).All(p => centrelines.Any(l => GeoMath.DistanceToSegmentFt(p, l.A, l.B) <= boundFt));

    /// <summary>
    /// Points every <see cref="CutSampleSpacingFt"/> along <paramref name="arc"/> and the straight from its exit to
    /// <paramref name="aimNode"/>.
    /// </summary>
    private static IEnumerable<LatLon> CutSamples(PathPrimitiveSlowTurn arc, LatLon aimNode)
    {
        foreach (LatLon onArc in ArcSamples(arc))
        {
            yield return onArc;
        }

        LatLon exit = PathPrimitiveBuilder.ExitPose(arc).Position;
        double straightFt = GeoMath.DistanceNm(exit, aimNode) * GeoMath.FeetPerNm;
        int straightSteps = Math.Max(1, (int)Math.Ceiling(straightFt / CutSampleSpacingFt));
        for (int i = 1; i <= straightSteps; i++)
        {
            double fraction = (double)i / straightSteps;
            yield return new LatLon(exit.Lat + ((aimNode.Lat - exit.Lat) * fraction), exit.Lon + ((aimNode.Lon - exit.Lon) * fraction));
        }
    }

    /// <summary>Points every <see cref="CutSampleSpacingFt"/> along <paramref name="arc"/>, both ends included.</summary>
    private static IEnumerable<LatLon> ArcSamples(PathPrimitiveSlowTurn arc)
    {
        var centre = new LatLon(arc.CenterLat, arc.CenterLon);
        double arcFt = arc.RadiusFt * arc.SweepDeg * Math.PI / 180.0;
        int arcSteps = Math.Max(1, (int)Math.Ceiling(arcFt / CutSampleSpacingFt));
        for (int i = 0; i <= arcSteps; i++)
        {
            double sweptDeg = arc.SweepDeg * i / arcSteps;
            double fromCentreDeg = arc.StartBearingFromCenterDeg + (arc.RightTurn ? sweptDeg : -sweptDeg);
            yield return GeoMath.ProjectPoint(centre, new TrueHeading(fromCentreDeg), arc.RadiusNm);
        }
    }

    /// <summary>
    /// The turn-about fit of the aircraft's type (<see cref="TurnAboutFit"/>): the radius its turn about is drawn on and the
    /// half-width its pavement checks use, the same geometry the taxi gate decided on.
    /// </summary>
    private static TurnAboutFitResult TurnAboutFitOf(PhaseContext ctx) =>
        TurnAboutFit.EvaluateAt(
            ctx.Aircraft.AircraftType,
            ctx.Category,
            ctx.GroundLayout,
            ctx.Aircraft.Position,
            ctx.Aircraft.Phases?.AssignedRunway?.Designator
        );

    /// <summary>A bend (deg) at the turn about's aim node sharper than this, against the reversal's sense, may be cut instead.</summary>
    private const double ReAimMinBendDeg = 90.0;

    /// <summary>Spacing (ft) of the samples a re-aimed cut is checked on.</summary>
    private const double CutSampleSpacingFt = 1.0;

    /// <summary>
    /// The jog that centres a turn about on <paramref name="edge"/>'s centreline (<see cref="PathPrimitiveBuilder.TurnAboutJogDeg"/>),
    /// measured in the frame of the aircraft's forward direction along the edge, turned against the reversal's sense
    /// (<paramref name="rightTurn"/>) at the turn about's pivot speed, from <paramref name="pose"/>. Null when that pose
    /// already stands where the reversal alone is centred.
    /// </summary>
    private static PathPrimitiveSlowTurn? BuildTurnAboutJog(GroundEdge edge, PhaseContext ctx, TurnAboutPose pose, int toNodeId, bool rightTurn)
    {
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        double headingDeg = pose.HeadingDeg;
        double forwardDeg = ForwardBearingDeg(edge, headingDeg);
        double offsetRightFt =
            GeoMath.SignedCrossTrackDistanceNm(pose.Position, edge.Nodes[0].Position, new TrueHeading(forwardDeg)) * GeoMath.FeetPerNm;
        double headingOffDeg = GeoMath.SignedBearingDifference(forwardDeg, headingDeg);
        double jogDeg = PathPrimitiveBuilder.TurnAboutJogDeg(offsetRightFt, headingOffDeg, radiusFt, rightTurn);
        if (jogDeg < MinTurnAboutJogDeg)
        {
            return null;
        }

        return PathPrimitiveBuilder.SlowTurnDirected(
            fromLat: pose.Position.Lat,
            fromLon: pose.Position.Lon,
            fromHdgDeg: headingDeg,
            toHdgDeg: headingDeg + (rightTurn ? -jogDeg : jogDeg),
            radiusFt: radiusFt,
            maxSpeedKts: CategoryPerformance.TurnAboutSpeedKts(ctx.Category, radiusFt),
            toNodeId: toNodeId,
            rightTurn: !rightTurn
        );
    }

    /// <summary>A turn-about jog smaller than this (deg) is not flown: the reversal alone is already centred.</summary>
    private const double MinTurnAboutJogDeg = 1.0;

    /// <summary>
    /// The taxiway edge a reversal turns about on: the straight edge the aircraft stands inside
    /// (<see cref="AirportGroundLayout.FindOccupiedTaxiEdge"/>: within <see cref="AirportGroundLayout.OnTaxiEdgeMaxOffsetFt"/>
    /// of its centreline, its foot strictly inside the edge) and more than <paramref name="radiusFt"/> from both its end
    /// nodes, when the route reverses back over that same edge — a free-space leg running to one of its end nodes, or the
    /// painted segment being the edge itself — and the edge is a turn-about taxiway (<see cref="IsTurnAboutTaxiway"/>).
    ///
    /// <para>
    /// Null otherwise, and the comfortable-radius aims run: a mid-route reversal at a junction (the aircraft arrives at the
    /// node, at a tangent point on the edge it is leaving, not inside the edge it reverses over, or inside that edge but
    /// within <paramref name="radiusFt"/> of one of its end nodes, where the turn about would not fit before the node) keeps
    /// rounding over the fillet at its corner speed, as do reversals on ramps, aprons, stand lead-ins and runways.
    /// </para>
    /// </summary>
    private GroundEdge? TurnAboutTaxiwayEdge(TaxiRouteSegment seg, PhaseContext ctx, double radiusFt, LatLon position)
    {
        if (ReversalTaxiwayEdge(seg, ctx, position) is not { } edge)
        {
            return null;
        }

        bool clearOfEnds = edge.Nodes.All(n => (GeoMath.DistanceNm(position, n.Position) * GeoMath.FeetPerNm) > radiusFt);
        return clearOfEnds ? edge : null;
    }

    /// <summary>
    /// The turn-about taxiway edge (<see cref="IsTurnAboutTaxiway"/>) <paramref name="position"/> stands inside
    /// (<see cref="AirportGroundLayout.FindOccupiedTaxiEdge"/>) when the route reverses back over it — a free-space leg running
    /// to one of its end nodes, or the painted segment being the edge itself — whatever its distance from the edge's ends;
    /// null otherwise.
    /// </summary>
    private GroundEdge? ReversalTaxiwayEdge(TaxiRouteSegment seg, PhaseContext ctx, LatLon position)
    {
        if ((ctx.GroundLayout is not { } layout) || (layout.FindOccupiedTaxiEdge(position) is not { } edge))
        {
            return null;
        }

        bool reversesOverIt = _segmentFromIsVirtual ? edge.Nodes.Any(n => n.Id == seg.ToNodeId) : ReferenceEquals(seg.Edge.Edge, edge);
        return (reversesOverIt && IsTurnAboutTaxiway(edge, layout)) ? edge : null;
    }

    /// <summary>
    /// Whether a turn about on <paramref name="edge"/> must stay inside its width: a named movement-area taxiway
    /// (<see cref="MovementAreaClassification.IsMovementArea"/>: not apron, not a ramp taxilane), no ramp connector or runway
    /// centreline, touching no parking or helipad node (no stand lead-in).
    /// </summary>
    public static bool IsTurnAboutTaxiway(GroundEdge edge, AirportGroundLayout layout) =>
        !edge.IsRamp
        && !edge.IsRunwayCenterline
        && (edge.TaxiwayName.Length > 0)
        && edge.Nodes.All(n => n.Type is not (GroundNodeType.Parking or GroundNodeType.Helipad))
        && MovementAreaClassification.For(layout).IsMovementArea(edge.TaxiwayName);

    /// <summary>
    /// The route node a free-space alignment arc aims at: walking forward from the to-node of segment
    /// <paramref name="fromSegmentIndex"/> (the current segment, or the leg out of a bend a turn about is re-aimed past), the
    /// first one at least <paramref name="minDistanceFt"/> — the turning circle's diameter — from the aircraft, with the
    /// index of the segment it ends.
    ///
    /// <para>
    /// A node inside the turning circle has no tangent at all (<see cref="PathPrimitiveBuilder.SlowTurnToPoint"/>
    /// returns null for it), and a node just outside one is reached by an arc longer than the leg that runs to
    /// it: the arc rolls out past the node and pure pursuit then re-acquires a line the aircraft has already
    /// left. Aiming at the first node the arc cannot overshoot covers both — the turn rolls out pointing down a
    /// leg the aircraft still has to drive. Null when the route has no such node, leaving the bearing aim.
    /// </para>
    ///
    /// <para>
    /// The walk stops at a BAR whatever the distance: the legs an aimed arc rolls out past are retired by
    /// <see cref="TryRetireLegsTheArcAimedPast"/>, which advances the route's own segment index without running
    /// <c>TaxiingPhase.ArriveAtNode</c> — the AT-ground / AT-taxiway triggers, hold-short insertion and the
    /// pre-cleared-crossing handoff all live there. A hold-short or a runway hold-short node inside the span
    /// would be driven past with none of that having fired, so the walk aims AT the bar instead of past it,
    /// where the arrival still happens normally.
    /// </para>
    /// </summary>
    private static (int SegmentIndex, double Lat, double Lon)? FindAimNode(
        TaxiRoute route,
        PhaseContext ctx,
        int fromSegmentIndex,
        LatLon from,
        double minDistanceFt
    )
    {
        for (int i = fromSegmentIndex; i < route.Segments.Count; i++)
        {
            TaxiRouteSegment segment = route.Segments[i];
            GroundNode to = segment.Edge.ToNode;
            double distFt = GeoMath.DistanceNm(from, to.Position) * GeoMath.FeetPerNm;
            if ((distFt >= minDistanceFt) || IsBarNode(route, ctx, segment.ToNodeId))
            {
                return (i, to.Position.Lat, to.Position.Lon);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="nodeId"/> is a bar an aimed alignment arc may never be solved past: a node the
    /// route carries a <see cref="HoldShortPoint"/> at (cleared or not — a cleared runway crossing still hands
    /// off to <c>CrossingRunwayPhase</c> on arrival), or a runway hold-short node of the layout, which is the
    /// boundary of a runway crossing whether or not the route annotated it.
    /// </summary>
    private static bool IsBarNode(TaxiRoute route, PhaseContext ctx, int nodeId) =>
        (route.GetHoldShortAt(nodeId) is not null) || IsRunwayHoldShortNode(ctx, nodeId);

    /// <summary>
    /// Whether <paramref name="nodeId"/> is a runway holding position of the layout (<see cref="GroundNodeType.RunwayHoldShort"/>).
    /// </summary>
    private static bool IsRunwayHoldShortNode(PhaseContext ctx, int nodeId) =>
        (ctx.GroundLayout is { } layout) && layout.Nodes.TryGetValue(nodeId, out GroundNode? node) && (node.Type == GroundNodeType.RunwayHoldShort);

    /// <summary>
    /// The signed turn (deg, right positive) the route makes immediately after the aircraft has aligned with
    /// <paramref name="seg"/>'s first tangent: the segment's own sweep when it is a fillet arc, otherwise the
    /// bend from its arrival bearing onto the next segment's departure bearing. Zero at the end of the route,
    /// where nothing follows the entry to compound with it. Pure.
    /// </summary>
    private static double SignedTurnAfterEntry(TaxiRoute route, TaxiRouteSegment seg)
    {
        if (seg.Edge.Edge is GroundArc)
        {
            return GeoMath.SignedBearingDifference(seg.Edge.DepartureBearing, seg.Edge.ArrivalBearing);
        }

        int nextIndex = route.CurrentSegmentIndex + 1;
        return nextIndex < route.Segments.Count
            ? GeoMath.SignedBearingDifference(seg.Edge.ArrivalBearing, route.Segments[nextIndex].Edge.DepartureBearing)
            : 0.0;
    }

    /// <summary>
    /// Whether an entry turn of <paramref name="dthetaDeg"/> (signed, right positive) should be swept against
    /// its short way because the route's next turn (<paramref name="nextTurnDeg"/>, signed) runs the same way.
    ///
    /// <para>
    /// Three conditions. The entry must be a reversal (<see cref="ReversalEntryThresholdDeg"/>) — only then is
    /// the direction free to choose. The next turn must run the same sense, or there is nothing to compound
    /// with. And the two sweeps taken the short way — <c>|dtheta| + |next|</c> — must exceed what the other way
    /// round costs: turning against the short way sweeps <c>360 - |dtheta|</c> and then unwinds by the next
    /// turn, so the comparison rearranges to <c>2·|dtheta| + |next| &gt; 360</c>. UAL58 off SFO spot 9 scores
    /// 2·180 + 90 = 450 and flips; an ordinary 60° entry into a 90° corner scores 120 + 90 = 210 and does not.
    /// </para>
    /// </summary>
    private static bool ShouldReverseAgainstShortWay(double dthetaDeg, double nextTurnDeg) =>
        (Math.Abs(dthetaDeg) >= ReversalEntryThresholdDeg)
        && (nextTurnDeg != 0.0)
        && (Math.Sign(nextTurnDeg) == Math.Sign(dthetaDeg))
        && (((2.0 * Math.Abs(dthetaDeg)) + Math.Abs(nextTurnDeg)) > 360.0);

    /// <summary>
    /// Which way a reversal from <paramref name="pose"/> onto <paramref name="seg"/> turns, true for right: the way the
    /// anti-loop guard sweeps it (<see cref="ShouldReverseAgainstShortWay"/>) whenever that fires; else, for a reversal back
    /// over the ramp-lane edge it arrived on, toward the side with clearly more room (<see cref="RampLaneReversalTurnsRight"/>);
    /// else the short way.
    /// </summary>
    private static bool ReversalTurnsRight(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, TurnAboutPose pose, double radiusFt)
    {
        double dthetaDeg = GeoMath.SignedBearingDifference(pose.HeadingDeg, seg.Edge.DepartureBearing);
        bool againstShortWay = ShouldReverseAgainstShortWay(dthetaDeg, SignedTurnAfterEntry(route, seg));
        bool? byRoom = againstShortWay ? null : RampLaneReversalTurnsRight(route, seg, ctx, pose, radiusFt);
        return byRoom ?? ((dthetaDeg > 0) != againstShortWay);
    }

    /// <summary>
    /// Which way a reversal back over the ramp-taxilane edge it arrived on (<see cref="RampLaneReversalEdge"/>) turns: toward
    /// the side with more room, the side whose point one turning radius (<paramref name="radiusFt"/>) out from
    /// <paramref name="pose"/> lies further from the nearest centreline of any other taxiway or taxilane
    /// (<see cref="RampLaneReposition.NearestOtherCentrelineFt"/>) — a turn about between two parallel ramp lanes swings away
    /// from the neighbouring lane, not into it (SFO T7A beyond spot 7A, with T7 to the east). Null — the short way
    /// decides — when the entry is not such a reversal, or the two sides' room differs by no more than the aircraft's
    /// half-span.
    /// </summary>
    /// <returns>True to turn right, false to turn left, or null.</returns>
    private static bool? RampLaneReversalTurnsRight(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, TurnAboutPose pose, double radiusFt)
    {
        double dthetaDeg = GeoMath.SignedBearingDifference(pose.HeadingDeg, seg.Edge.DepartureBearing);
        if ((Math.Abs(dthetaDeg) < ReversalEntryThresholdDeg) || (RampLaneReversalEdge(route, seg, ctx) is not { } reversal))
        {
            return null;
        }

        AirportGroundLayout layout = reversal.Layout;
        double rightRoomFt = SideRoomFt(layout, pose.Position, pose.HeadingDeg + 90.0, radiusFt, seg.TaxiwayName);
        double leftRoomFt = SideRoomFt(layout, pose.Position, pose.HeadingDeg + 270.0, radiusFt, seg.TaxiwayName);
        double halfSpanFt = AircraftFootprint.ResolveWingspanFt(ctx.Aircraft.AircraftType) / 2.0;
        bool decides = Math.Abs(rightRoomFt - leftRoomFt) > halfSpanFt;
        bool right = rightRoomFt > leftRoomFt;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign} reversal back over ramp lane {Lane}: {RightRoom:F0} ft to the nearest other centreline on the right, "
                    + "{LeftRoom:F0} ft on the left, a {Radius:F0} ft turning radius out; {Verdict}",
                ctx.Aircraft.Callsign,
                seg.TaxiwayName,
                rightRoomFt,
                leftRoomFt,
                radiusFt,
                decides ? $"turns {(right ? "right" : "left")}, the side with more room" : $"within the {halfSpanFt:F0} ft half-span: the short way"
            );
        }
        return decides ? right : null;
    }

    /// <summary>
    /// The ramp-taxilane edge a reversal at <paramref name="seg"/>'s start runs back over, and its layout: the route's
    /// previous segment arrived along that same straight edge (its ends swapped), and the edge is a ramp taxilane. Null for
    /// anything else — a corner onto a ramp lane from another edge, a route's first segment, an arc.
    /// </summary>
    private static (GroundEdge Edge, AirportGroundLayout Layout, TaxiRouteSegment Arrived)? RampLaneReversalEdge(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx
    )
    {
        if ((route.CurrentSegmentIndex == 0) || (seg.Edge.Edge is not GroundEdge edge) || (ctx.GroundLayout is not { } layout))
        {
            return null;
        }

        TaxiRouteSegment arrived = route.Segments[route.CurrentSegmentIndex - 1];
        bool backOverIt = (arrived.FromNodeId == seg.ToNodeId) && (arrived.ToNodeId == seg.FromNodeId) && (arrived.Edge.Edge is GroundEdge);
        return (backOverIt && RampLaneReposition.IsRampTaxilane(layout, edge.TaxiwayName)) ? (edge, layout, arrived) : null;
    }

    /// <summary>
    /// Where a mid-route reversal back over a ramp-taxilane edge (<see cref="RampLaneReversalEdge"/>) turns about with the
    /// turn-about solver (<see cref="SolveTurnAboutAt"/>) rather than the comfortable-radius arc, and the brake leg that
    /// carries the aircraft there: the aircraft stands on that edge (within <see cref="AirportGroundLayout.OnTaxiEdgeMaxOffsetFt"/>
    /// of it), and the type's wingtip circle — its turn-about radius (<see cref="TurnAboutFitOf"/>) plus its half-span —
    /// centred on the reversal node clears the nearest centreline of any other taxiway or taxilane
    /// (<see cref="RampLaneReposition.NearestOtherCentrelineFt"/>). A ramp is apron, so the type's design-group half-width
    /// does not bound the turn; the room does. The turn about is solved at the reversal node, facing on along the edge it
    /// arrived on — where a spot line-up from past the spot measured the run back from — and the aircraft brakes
    /// along the edge to its pivot speed by that node first (<see cref="TryRampLaneBrakeLeg"/>). Null — today's arc — otherwise.
    /// </summary>
    private static (TurnAboutSite Site, TurnAboutBrakeLeg? Brake)? RampLaneTurnAboutSite(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        if (RampLaneReversalEdge(route, seg, ctx) is not { } reversal)
        {
            return null;
        }

        (GroundEdge edge, AirportGroundLayout layout, TaxiRouteSegment arrived) = reversal;
        LatLon position = ctx.Aircraft.Position;
        GroundNode node = seg.Edge.FromNode;
        double reachFt = TurnAboutFitOf(ctx).RadiusFt + (AircraftFootprint.ResolveWingspanFt(ctx.Aircraft.AircraftType) / 2.0);
        double roomFt = RampLaneReposition.NearestOtherCentrelineFt(layout, node.Position, edge.TaxiwayName);
        bool onEdge =
            GeoMath.DistanceToSegmentFt(position, edge.Nodes[0].Position, edge.Nodes[1].Position) <= AirportGroundLayout.OnTaxiEdgeMaxOffsetFt;
        bool fits = onEdge && (roomFt >= reachFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign} reversal at ramp-lane node {Node} on {Lane}: {Room:F0} ft to the nearest other centreline, wingtip circle "
                    + "{Reach:F1} ft, {ToNode:F0} ft from the node, {Where} the edge: {Verdict}",
                ctx.Aircraft.Callsign,
                seg.FromNodeId,
                edge.TaxiwayName,
                roomFt,
                reachFt,
                GeoMath.DistanceNm(position, node.Position) * GeoMath.FeetPerNm,
                onEdge ? "on" : "off",
                fits ? "ramp-lane turn about at the node" : "comfortable-radius arc"
            );
        }
        if (!fits || !TryRampLaneBrakeLeg(ctx, node, arrived.Edge.ArrivalBearing, out TurnAboutBrakeLeg? brake))
        {
            return null;
        }

        var site = new TurnAboutSite
        {
            Edge = edge,
            ReturnNodeId = seg.ToNodeId,
            Pose = new TurnAboutPose(node.Position, arrived.Edge.ArrivalBearing),
            Pavement = null,
            MayReAim = false,
            Mirror = false,
        };
        return (site, brake);
    }

    /// <summary>
    /// The brake leg that carries an aircraft on along a ramp lane to the reversal node <paramref name="node"/> at its pivot
    /// speed (<see cref="PivotKts"/>), braking at the gentlest of <see cref="RollingTurnAboutBrakeRates"/> that reaches it by the
    /// node, as a rolling turn about at the node ahead does (<see cref="PlanTurnAboutAtNodeAhead"/>): a null leg when the
    /// aircraft is at the node (within <see cref="BrakeEndToleranceFt"/>, not past it) at its pivot speed. False, logged, when
    /// it has overrun the node, is at the node above its pivot speed, or no rate reaches the pivot speed by the node.
    /// </summary>
    internal static bool TryRampLaneBrakeLeg(PhaseContext ctx, GroundNode node, double forwardDeg, out TurnAboutBrakeLeg? leg)
    {
        leg = null;
        double toNodeFt = ToNodeAheadFt(ctx, node, forwardDeg);
        double pivotKts = PivotKts(ctx);
        if (toNodeFt <= BrakeEndToleranceFt)
        {
            if ((toNodeFt >= -BrakeEndToleranceFt) && IsAtPivotSpeed(ctx))
            {
                return true;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: {ToNode:F1} ft from ramp-lane node {Node} at {Speed:F1} kt, pivot {Pivot:F2} kt: "
                        + "overrun or above pivot speed at the ramp-lane node: comfortable-radius arc",
                    ctx.Aircraft.Callsign,
                    toNodeFt,
                    node.Id,
                    ctx.Aircraft.IndicatedAirspeed,
                    pivotKts
                );
            }
            return false;
        }

        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double[] byTheNode = [.. RollingTurnAboutBrakeRates(ctx.Category).Where(r => BrakeToPivotFt(speedKts, pivotKts, r) <= toNodeFt)];
        if (byTheNode.Length == 0)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: at {Speed:F1} kt, {ToNode:F0} ft short of ramp-lane node {Node}, no brake rate reaches {Pivot:F2} kt by it",
                    ctx.Aircraft.Callsign,
                    speedKts,
                    toNodeFt,
                    node.Id,
                    pivotKts
                );
            }
            return false;
        }

        leg = new TurnAboutBrakeLeg(node.Position, forwardDeg, pivotKts, byTheNode[0]);
        return true;
    }

    /// <summary>
    /// How far the point <paramref name="radiusFt"/> out from <paramref name="position"/> on <paramref name="sideDeg"/>
    /// lies from the nearest centreline other than <paramref name="lane"/>, feet.
    /// </summary>
    private static double SideRoomFt(AirportGroundLayout layout, LatLon position, double sideDeg, double radiusFt, string lane) =>
        RampLaneReposition.NearestOtherCentrelineFt(
            layout,
            GeoMath.ProjectPoint(position, new TrueHeading(sideDeg % 360.0), radiusFt / GeoMath.FeetPerNm),
            lane
        );

    /// <summary>
    /// Anchor a free-space leg's line on the aircraft's own position. The leg runs from a virtual node fixed
    /// where the aircraft stood when the route was built, not from a painted node the layout holds: by the time
    /// the straight takes over the aircraft is at the alignment arc's exit, and after a snapshot restore it is
    /// wherever it now stands while <see cref="TaxiRoute.FromSnapshot"/> has rebuilt the virtual node at its
    /// ORIGINAL position. Steering to the line through that stale origin chases a line the aircraft left;
    /// anchored here, the line runs from the aircraft straight onto the leg's node.
    ///
    /// <para>
    /// A painted leg entered off a node-aimed REVERSAL (<see cref="_entryArcAimedAtNodeOffRealLeg"/>) is
    /// anchored the same way and for the same reason: the arc has turned the aircraft around a turning circle
    /// clear of the leg's from-node and rolled out pointing at its to-node, so the leg's own line now runs
    /// BEHIND the aircraft and pure pursuit would swing back toward it.
    /// </para>
    /// </summary>
    private void ReanchorFreeSpaceLine(PhaseContext ctx)
    {
        if (!_segmentFromIsVirtual && !_entryArcAimedAtNodeOffRealLeg)
        {
            return;
        }

        _segmentFromLat = ctx.Aircraft.Position.Lat;
        _segmentFromLon = ctx.Aircraft.Position.Lon;
    }

    /// <summary>
    /// A fillet or slow-turn primitive mirrors its tangent into <see cref="ControlTargets.TargetTrueHeading"/> so
    /// physics does not fight the closed-form playback; a straight is steered by pure pursuit writing the heading
    /// directly. The target is persistent on the aircraft, so it must be released when a straight takes over:
    /// otherwise physics turns the nose back toward the stale tangent every substep, the navigator nudges it out
    /// again, the aircraft drifts off a straight that leaves the fillet a fraction of a degree off its exit
    /// tangent, and the orbit guard (which sees only the navigator's half of the tug-of-war) declares a full
    /// circle on an aircraft that never turned.
    /// </summary>
    /// <remarks>
    /// Where physics steers the straight (<see cref="RampSteers"/>), the target is not cleared, which would drop the yaw rate
    /// for a tick. A steer the arrival published this tick (<see cref="_nudgedThisTick"/>: a nudge toward the next segment's
    /// bearing, or a lone bend's arc steer) is left for physics to turn toward; any other target is set to the heading the
    /// aircraft has, so physics leaves the nose where it is and bleeds the yaw rate it carries by one rate step. The straight's
    /// own steer replaces the target on its first tick.
    /// </remarks>
    private void ReleaseHeadingHold(PhaseContext ctx, PathPrimitive primitive)
    {
        if (primitive is not PathPrimitiveStraight)
        {
            return;
        }

        if (!RampSteers(ctx))
        {
            ctx.Targets.TargetTrueHeading = null;
            return;
        }

        if (!_nudgedThisTick)
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(ctx.Aircraft.TrueHeading.Degrees);
        }
    }

    /// <summary>
    /// An end-of-segment nudge toward the next segment's bearing (<see cref="SteerToward"/>); where physics steers it marks the
    /// published target as this tick's (<see cref="_nudgedThisTick"/>), so the next straight's set-up keeps it.
    /// </summary>
    private void Nudge(PhaseContext ctx, double nextBrg, double maxTurnDeg)
    {
        SteerToward(ctx, nextBrg, maxTurnDeg);
        _nudgedThisTick = RampSteers(ctx);
    }

    /// <summary>
    /// Whether physics turns the nose on the navigator's free steering: under <see cref="TurnModel.Ramp"/>, for every
    /// category but a helicopter (which pedal-turns on its wheels). There the navigator publishes its steer as the target
    /// heading and physics ramps the yaw rate toward it; otherwise the navigator writes the heading itself at the instant
    /// v/R rate.
    /// </summary>
    private static bool RampSteers(PhaseContext ctx) => (ctx.TurnModel == TurnModel.Ramp) && (ctx.Category != AircraftCategory.Helicopter);

    /// <summary>
    /// Steer toward <paramref name="bearingDeg"/>: publish it as the target heading where physics turns the nose
    /// (<see cref="RampSteers"/>), clearing any preferred turn direction left over (a ground steer never goes the long way
    /// round), otherwise turn the heading toward it by at most <paramref name="maxTurnDeg"/>.
    /// </summary>
    private static void SteerToward(PhaseContext ctx, double bearingDeg, double maxTurnDeg)
    {
        if (RampSteers(ctx))
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(bearingDeg);
            ctx.Targets.PreferredTurnDirection = null;
            return;
        }

        ctx.Aircraft.TrueHeading = GeoMath.TurnHeadingToward(ctx.Aircraft.TrueHeading, bearingDeg, maxTurnDeg);
    }

    /// <summary>
    /// The end-of-arc nudge of a slow turn toward <paramref name="nextBrg"/>. A completing turn-about reversal writes the
    /// heading at the yaw its own tight radius gives (ω·r on that radius) under every turn model, since the comfortable-radius
    /// ceiling physics steers at is far below it; where physics steers, the written heading is then its target, so the creep
    /// turn does not pull the nose back toward the reversal's tangent. Every other slow turn nudges (<see cref="Nudge"/>) at
    /// the comfortable main-gear rate.
    /// </summary>
    private void NudgeAtSlowTurnEnd(PhaseContext ctx, PathPrimitiveSlowTurn prim, double nextBrg)
    {
        if (!_turnAboutReversalPlaying)
        {
            Nudge(ctx, nextBrg, GroundYawRateNow(ctx) * ctx.DeltaSeconds);
            return;
        }

        double reversalYaw = CategoryPerformance.GroundYawRateOnRadius(ctx.Category, ctx.Aircraft.GroundSpeed, prim.RadiusFt);
        ctx.Aircraft.TrueHeading = GeoMath.TurnHeadingToward(ctx.Aircraft.TrueHeading, nextBrg, reversalYaw * ctx.DeltaSeconds);
        if (RampSteers(ctx))
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(ctx.Aircraft.TrueHeading.Degrees);
        }
    }

    /// <summary>
    /// Where physics steers (<see cref="RampSteers"/>), record the yaw rate a closed-form pose write turned the nose at this
    /// tick, so the straight after the arc starts from it rather than from a standstill nose-wheel. Not on the primitive's
    /// entry tick (<paramref name="entryTick"/>), whose pose write also takes up the heading the aircraft brought in; and
    /// never above the ground steer ceiling (<see cref="CategoryPerformance.GroundSteerRateCeilingDegPerSec"/>).
    /// The rate is also held to what the nose-wheel can still unwind to zero before the arc ends, α ·
    /// <paramref name="remainingArcSeconds"/> with α the category's yaw acceleration (<see cref="CategoryPerformance.GroundTurnRate"/>
    /// over <see cref="CategoryPerformance.GroundSteerRampSeconds"/>), so the nose-wheel is centred as the closed-form arc ends
    /// on the line and the straight after it does not carry the arc's rate past it. Mid-arc the arc's real rate passes; an arc
    /// left part-way hands its recorded rate, capped only when it is left within rate / α seconds of its end.
    /// </summary>
    private static void RecordClosedFormYawRate(PhaseContext ctx, double headingBeforeDeg, bool entryTick, double remainingArcSeconds)
    {
        if (entryTick || !RampSteers(ctx) || (ctx.DeltaSeconds <= 0))
        {
            return;
        }

        double ceiling = CategoryPerformance.GroundSteerRateCeilingDegPerSec(
            ctx.Category,
            ctx.Aircraft.AircraftType,
            ctx.Aircraft.GroundSpeed,
            ctx.Targets.TurnRateOverride
        );
        double rate = GeoMath.SignedBearingDifference(headingBeforeDeg, ctx.Aircraft.TrueHeading.Degrees) / ctx.DeltaSeconds;
        double alpha = CategoryPerformance.GroundTurnRate(ctx.Category) / CategoryPerformance.GroundSteerRampSeconds(ctx.Category);
        double unwindCap = alpha * remainingArcSeconds;
        rate = Math.Clamp(rate, -unwindCap, unwindCap);
        ctx.Aircraft.AppliedTurnRateDegPerSec = Math.Clamp(rate, -ceiling, ceiling);
    }

    /// <summary>
    /// The straight steer's pure-pursuit look-ahead (ft) for a wanted <paramref name="reachFt"/>: <see cref="LookAheadFt"/>,
    /// and where physics steers (<see cref="RampSteers"/>) at least <see cref="RampLagFt"/>. That is the same as clamping the
    /// reach raised to the lag between the floor and the cap raised to the lag.
    /// </summary>
    private static double StraightLookAheadFt(PhaseContext ctx, double reachFt, double speedFtPerSec)
    {
        double lookAheadFt = LookAheadFt(ctx.Category, ctx.Aircraft.AircraftType, reachFt);
        return RampSteers(ctx) ? Math.Max(lookAheadFt, RampLagFt(ctx.Category, speedFtPerSec)) : lookAheadFt;
    }

    /// <summary>
    /// The distance (ft) the aircraft travels at <paramref name="speedFtPerSec"/> while the nose-wheel ramps to its full yaw
    /// rate (<see cref="CategoryPerformance.GroundSteerRampSeconds"/>). The look-ahead must cover it: aimed at a nearer
    /// point, pure pursuit commands each correction after the nose can follow it, and limit-cycles across the line.
    /// </summary>
    private static double RampLagFt(AircraftCategory category, double speedFtPerSec) =>
        speedFtPerSec * CategoryPerformance.GroundSteerRampSeconds(category);

    /// <summary>
    /// The steer in a straight's last look-ahead window, where the look-ahead point is clamped onto the target node. Where
    /// physics steers (<see cref="RampSteers"/>), a stop target holds the segment bearing, so the nose is not swung onto the
    /// node in the last few feet, and a pass-through node with a walk whose first corner is within
    /// <see cref="EntryAlignmentThresholdDeg"/> of the line flown (<paramref name="segBearingDeg"/>) is steered past
    /// (<see cref="PastNodeSteerDeg"/>), <paramref name="leftoverNm"/> being the look-ahead's reach beyond the node;
    /// otherwise the steer is the bearing to the node.
    /// </summary>
    private double FinalWindowSteerDeg(
        PhaseContext ctx,
        bool isStopTarget,
        double segBearingDeg,
        double leftoverNm,
        Func<int, bool> isHoldShortCleared
    )
    {
        LatLon node = new(TargetLat, TargetLon);
        if (!RampSteers(ctx))
        {
            return GeoMath.BearingTo(ctx.Aircraft.Position, node);
        }

        if (isStopTarget)
        {
            return segBearingDeg;
        }

        return PastNodeSteerDeg(ctx, segBearingDeg, leftoverNm, isHoldShortCleared) ?? GeoMath.BearingTo(ctx.Aircraft.Position, node);
    }

    /// <summary>
    /// The steer past a pass-through node: the bearing to the point <paramref name="leftoverNm"/> (the look-ahead's reach
    /// beyond the target node) walked along the route past it (<see cref="_routeWalkLegs"/>, <see cref="PointAlongRoute"/>):
    /// round its bends and fillets, never past an uncleared bar's painted stop or the route end. So the look-ahead keeps its
    /// full length across the node instead of shrinking onto it: aimed at the node itself, the steer of an aircraft off the
    /// line swings toward 90 deg off it as the node comes abeam, which the ramped nose cannot take back in time, and it
    /// crosses the line. Null when there is no walk (a stop target, the route end) or when the walk's first leg leaves more
    /// than <see cref="EntryAlignmentThresholdDeg"/> off <paramref name="segBearingDeg"/>, the line flown this tick (an aimed
    /// line over a fillet, a virtual first segment re-anchored after its alignment arc): there entry alignment and the
    /// sharp-corner arrival keep the bearing to the node.
    /// </summary>
    internal double? PastNodeSteerDeg(PhaseContext ctx, double segBearingDeg, double leftoverNm, Func<int, bool> isHoldShortCleared) =>
        (_routeWalkLegs is { Count: > 0 } legs) && (GeoMath.AbsBearingDifference(segBearingDeg, legs[0].BearingDeg) <= EntryAlignmentThresholdDeg)
            ? GeoMath.BearingTo(ctx.Aircraft.Position, PointAlongRoute(legs, leftoverNm * GeoMath.FeetPerNm, isHoldShortCleared))
            : null;

    /// <summary>
    /// The point <paramref name="leftoverFt"/> along <paramref name="legs"/> from the first leg's start: a straight leg along its
    /// bearing, a fillet along its curve (<see cref="GroundArc.PointAtFt"/>). The walk stops at the painted stop of the first leg
    /// end whose bar is not cleared (<paramref name="isHoldShortCleared"/>, read each tick), at the walk's start when that stop
    /// lies behind it, and at the last leg's end.
    /// </summary>
    internal static LatLon PointAlongRoute(IReadOnlyList<RouteWalkLeg> legs, double leftoverFt, Func<int, bool> isHoldShortCleared)
    {
        double reachFt = Math.Clamp(leftoverFt, 0.0, ClearedWalkFt(legs, isHoldShortCleared));
        foreach (RouteWalkLeg leg in legs)
        {
            if (reachFt < leg.LengthFt)
            {
                return leg.Arc is { } arc
                    ? arc.PointAtFt(leg.From, reachFt)
                    : GeoMath.ProjectPointRaw(leg.From.Position, leg.BearingDeg, reachFt / GeoMath.FeetPerNm);
            }

            reachFt -= leg.LengthFt;
        }

        return legs[^1].To.Position;
    }

    /// <summary>
    /// How far (ft) along <paramref name="legs"/> the walk may go: to the painted stop of the first leg end whose bar is not
    /// cleared (never below zero), else to the last leg's end.
    /// </summary>
    private static double ClearedWalkFt(IReadOnlyList<RouteWalkLeg> legs, Func<int, bool> isHoldShortCleared)
    {
        double nodeFt = 0.0;
        foreach (RouteWalkLeg leg in legs)
        {
            nodeFt += leg.LengthFt;
            if (!isHoldShortCleared(leg.To.Id))
            {
                return Math.Max(0.0, nodeFt - leg.StopBeforeToNodeFt);
            }
        }

        return nodeFt;
    }

    /// <summary>
    /// The walk legs past the current segment's far node (<see cref="_routeWalkLegs"/>): one per later segment, up to
    /// <see cref="RouteWalkMaxFt"/>, ending at the route end or before the first corner sharper than
    /// <see cref="EntryAlignmentThresholdDeg"/> between two route segments beyond the target (the slow-turn corner, which keeps
    /// the bearing to its node). It reads the route alone, so every rebuild (set-up, restore, refresh) gives the same legs; the
    /// corner at the target itself is judged each tick against the line flown (<see cref="PastNodeSteerDeg"/>). Null when
    /// there is none.
    /// </summary>
    private static List<RouteWalkLeg>? BuildRouteWalkLegs(TaxiRoute route)
    {
        List<RouteWalkLeg>? legs = null;
        double walkedFt = 0.0;
        for (int i = route.CurrentSegmentIndex + 1; (i < route.Segments.Count) && (walkedFt < RouteWalkMaxFt); i++)
        {
            DirectionalEdge edge = route.Segments[i].Edge;
            bool laterCorner = i > route.CurrentSegmentIndex + 1;
            if (
                laterCorner
                && (GeoMath.AbsBearingDifference(route.Segments[i - 1].Edge.ArrivalBearing, edge.DepartureBearing) > EntryAlignmentThresholdDeg)
            )
            {
                break;
            }

            double lengthFt =
                (edge.Edge is GroundArc ? edge.DistanceNm : GeoMath.DistanceNm(edge.FromNode.Position, edge.ToNode.Position)) * GeoMath.FeetPerNm;
            double stopBeforeFt = route.GetHoldShortAt(edge.ToNodeId) is { } bar ? StopDistanceBeforeNodeNm(route, i, bar) * GeoMath.FeetPerNm : 0.0;
            (legs ??= []).Add(
                new RouteWalkLeg
                {
                    From = edge.FromNode,
                    To = edge.ToNode,
                    Arc = edge.Edge as GroundArc,
                    BearingDeg = edge.DepartureBearing,
                    LengthFt = lengthFt,
                    StopBeforeToNodeFt = stopBeforeFt,
                }
            );
            walkedFt += lengthFt;
        }

        return legs;
    }

    /// <summary>
    /// One segment of the route the look-ahead walks past the target node (<see cref="_routeWalkLegs"/>): its ends, its fillet
    /// (null for a straight, which runs along <see cref="BearingDeg"/>), its length, and how far before its far node the
    /// painted stop of a bar there lies (0 without one).
    /// </summary>
    internal sealed record RouteWalkLeg
    {
        public required GroundNode From { get; init; }
        public required GroundNode To { get; init; }
        public GroundArc? Arc { get; init; }
        public required double BearingDeg { get; init; }
        public required double LengthFt { get; init; }
        public required double StopBeforeToNodeFt { get; init; }
    }

    /// <summary>
    /// Start playing <paramref name="primitive"/>: reset the playback state it advances and arm the
    /// entry capture, which happens on the primitive's first tick (<see cref="_arcEntryPending"/>) rather
    /// than here. Called wherever a primitive becomes current — both <see cref="SetupSegment"/> branches and
    /// the entry-alignment swap in <see cref="Tick"/>.
    /// </summary>
    private void BeginPrimitive(PathPrimitive primitive)
    {
        _arcEntryTravelledFt = 0.0;
        _arcEntryOffsetLatDeg = 0.0;
        _arcEntryOffsetLonDeg = 0.0;
        _arcEntryBlendFt = ArcEntryBlendFt;
        _bezierLeadInRemainingFt = 0.0;

        switch (primitive)
        {
            case PathPrimitiveSlowTurn slowTurn:
                _arcBearingFromCenterDeg = slowTurn.StartBearingFromCenterDeg;
                _arcRemainingSweepDeg = slowTurn.SweepDeg;
                _arcEntryPending = true;
                break;

            case PathPrimitiveBezier:
                _bezierT = 0.0;
                _bezierTraveledFt = 0.0;
                _arcEntryPending = true;
                break;

            default:
                _arcRemainingSweepDeg = 0.0;
                _arcEntryPending = false;
                break;
        }
    }

    /// <summary>
    /// Capture a slow-turn's entry offset on its first tick: the arc was solved from the aircraft's pose, so
    /// its progress needs no re-projection — only the displacement accumulated since the solve (the physics
    /// step between the install and this tick) is carried, and bled off over the entry blend.
    /// </summary>
    private void CaptureSlowTurnEntry(PhaseContext ctx, PathPrimitiveSlowTurn prim)
    {
        LatLon entry = GeoMath.ProjectPoint(new LatLon(prim.CenterLat, prim.CenterLon), new TrueHeading(_arcBearingFromCenterDeg), prim.RadiusNm);
        _arcEntryTravelledFt = 0.0;
        CaptureArcEntryOffset(ctx, entry.Lat, entry.Lon, prim.Kind, prim.LengthFt);
    }

    /// <summary>
    /// Set a Bézier primitive's playback progress from where the aircraft actually stands, on the primitive's
    /// first tick. A curve whose playback restarted at <c>t = 0</c> wrote the aircraft back onto its start
    /// point on that tick — a rewind of the whole distance already covered whenever the primitive is rebuilt
    /// mid-curve (a snapshot written before the navigator carried its playback state, so
    /// <c>TaxiingPhase</c> rebuilds the primitive from the route's segment index). Standing within
    /// <see cref="AirportGroundLayout.AtNodeToleranceFt"/> of the curve's start point is the normal entry,
    /// which starts at <c>t = 0</c> with the residual cross-track as the entry offset.
    ///
    /// <para>
    /// An aircraft still <em>short of</em> the start point along the entry tangent is the third case: the
    /// projection lands on (or beside) <c>t = 0</c> and the shortfall is distance it has yet to drive, not a
    /// displacement to bleed off. That part becomes the lead-in (<see cref="_bezierLeadInRemainingFt"/>) and
    /// only the cross-track remainder is captured as the entry offset.
    /// </para>
    /// </summary>
    private void ResumeBezierFromPosition(PhaseContext ctx, PathPrimitiveBezier bezier)
    {
        double fromStartFt = FromCurveStartFt(bezier, ctx.Aircraft.Position);

        if (fromStartFt > AirportGroundLayout.AtNodeToleranceFt)
        {
            _bezierT = bezier.Curve.ClosestT(ctx.Aircraft.Position, BezierResumeIterations);
            _bezierTraveledFt = bezier.Curve.ArcLengthToNm(_bezierT, BezierResumeArcLengthSteps) * GeoMath.FeetPerNm;
        }
        else
        {
            _bezierT = 0.0;
            _bezierTraveledFt = 0.0;
        }

        _arcEntryTravelledFt = 0.0;
        _bezierLeadInRemainingFt = LeadInShortfallFt(ctx.Aircraft.Position, bezier);
        (double lat, double lon, double _) = BezierPlaybackPose(bezier);
        double remainingArcLengthFt = _bezierLeadInRemainingFt + Math.Max(0.0, bezier.LengthFt - _bezierTraveledFt);
        CaptureArcEntryOffset(ctx, lat, lon, bezier.Kind, remainingArcLengthFt);

        if ((fromStartFt > AirportGroundLayout.AtNodeToleranceFt) || (_bezierLeadInRemainingFt > 0.0))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] Bezier entry: cs={Callsign} t={T:F3} traveled={Trav:F1}ft leadIn={LeadIn:F1}ft "
                        + "(aircraft {Dist:F1}ft from the curve start)",
                    ctx.Aircraft.Callsign,
                    _bezierT,
                    _bezierTraveledFt,
                    _bezierLeadInRemainingFt,
                    fromStartFt
                );
            }
        }
    }

    /// <summary>
    /// How far short of the curve's start point the aircraft is along the entry tangent, in feet — 0 unless
    /// the playback is starting at (or beside) that start point and the aircraft is still measurably behind
    /// it. Anything at or below <see cref="TeleportToleranceFt"/> is rounding, not a drive.
    /// </summary>
    private double LeadInShortfallFt(LatLon position, PathPrimitiveBezier bezier)
    {
        (double Lat, double Lon) playbackStart = bezier.Curve.Evaluate(_bezierT);
        var curveStart = new LatLon(bezier.Curve.P0Lat, bezier.Curve.P0Lon);
        double fromPlaybackStartFt = GeoMath.DistanceNm(new LatLon(playbackStart.Lat, playbackStart.Lon), curveStart) * GeoMath.FeetPerNm;
        if (fromPlaybackStartFt > AirportGroundLayout.AtNodeToleranceFt)
        {
            return 0.0;
        }

        double entryTangentDeg = bezier.Curve.TangentBearing(0.0);
        double distFt = FromCurveStartFt(bezier, position);
        double deltaDeg = GeoMath.SignedBearingDifference(GeoMath.BearingTo(position, curveStart), entryTangentDeg);
        double alongFt = distFt * Math.Cos(deltaDeg * (Math.PI / 180.0));

        return alongFt > TeleportToleranceFt ? alongFt : 0.0;
    }

    /// <summary>
    /// Record how far the aircraft stands from the point an arc primitive is about to play from, as a
    /// constant lat/lon offset the playback adds to every position it writes until the blend distance
    /// (<see cref="_arcEntryBlendFt"/>, sized here from the offset) has bled it off. The blend never outlasts
    /// <paramref name="remainingArcLengthFt"/>, the travel the primitive has left, so playback still reaches
    /// the to-node on the painted line. An offset past <see cref="MaxArcEntryOffsetFt"/> is refused with its
    /// own message before the blend is set up: at that distance the route handed the playback a curve the
    /// aircraft is not on, which no blend rate repairs.
    /// </summary>
    private void CaptureArcEntryOffset(PhaseContext ctx, double curveLat, double curveLon, PathPrimitiveKind kind, double remainingArcLengthFt)
    {
        _arcEntryOffsetLatDeg = ctx.Aircraft.Position.Lat - curveLat;
        _arcEntryOffsetLonDeg = ctx.Aircraft.Position.Lon - curveLon;

        double offsetFt = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(curveLat, curveLon)) * GeoMath.FeetPerNm;
        double rateCappedFt = Math.Max(ArcEntryBlendFt, offsetFt / Math.Tan(MaxBlendTrackDeg * (Math.PI / 180.0)));
        _arcEntryBlendFt = remainingArcLengthFt > 0.0 ? Math.Min(rateCappedFt, remainingArcLengthFt) : rateCappedFt;

        if (offsetFt <= MaxArcEntryOffsetFt)
        {
            return;
        }

        string message =
            $"[Nav] arc entry: {ctx.Aircraft.Callsign} is {offsetFt:F1} ft from the {kind} it was told to play — "
            + "the route started a curve the aircraft is not on";

        if (ThrowOnTeleport)
        {
            throw new InvalidOperationException(message);
        }

        Log.LogError("{ArcEntryMessage}", message);
    }

    /// <summary>
    /// The fraction of the captured arc-entry offset still applied after <paramref name="traveledSinceEntryFt"/>
    /// of travel along the primitive: 1 at the entry, falling linearly to 0 over the blend distance sized at
    /// the entry (<see cref="_arcEntryBlendFt"/>). Position stays a pure function of playback progress plus
    /// one constant captured at the entry, so invariant I2 (position and heading cannot drift apart) holds.
    /// </summary>
    private double ArcEntryBlendFactor(double traveledSinceEntryFt) => Math.Max(0.0, 1.0 - (traveledSinceEntryFt / _arcEntryBlendFt));

    /// <summary>
    /// Assert that closed-form arc playback wrote the aircraft no further than it drove this sub-tick.
    /// <paramref name="dsFt"/> is the arc-length the integrator advanced; anything materially beyond it is a
    /// position the aircraft did not taxi to — an offset applied whole rather than bled off, a restore
    /// resuming at the wrong progress, or a primitive built from the wrong pose. Throws under
    /// <see cref="ThrowOnTeleport"/> (tests), logs an error otherwise (the shipping app).
    /// </summary>
    internal static void CheckNoTeleport(string callsign, LatLon before, LatLon after, double dsFt, PathPrimitiveKind kind)
    {
        double movedFt = GeoMath.DistanceNm(before, after) * GeoMath.FeetPerNm;
        if (movedFt <= dsFt + TeleportToleranceFt)
        {
            return;
        }

        string message =
            $"[Nav] teleport: {callsign} moved {movedFt:F1} ft in one sub-tick on a {kind} that advanced {dsFt:F1} ft — "
            + $"closed-form playback wrote the aircraft somewhere it did not drive to. "
            + $"from=({before.Lat:F6},{before.Lon:F6}) to=({after.Lat:F6},{after.Lon:F6}).";

        if (ThrowOnTeleport)
        {
            throw new InvalidOperationException(message);
        }

        Log.LogError("{TeleportMessage}", message);
    }

    public NavigatorResult Tick(PhaseContext ctx, bool isLastSegment, Func<int, bool> isHoldShortCleared)
    {
        _restoredPlayback = null;
        _restoredForReplan = false;
        double headingBeforeDeg = ctx.Aircraft.TrueHeading.Degrees;
        _stopCurveBinds = false;
        _nudgedThisTick = false;
        LastPreTurnBlendDeg = 0.0;
        LastChordChainSteer = null;

        NavigatorResult result =
            (_turnAboutHold is { } hold) ? TickTurnAboutHold(ctx, hold)
            : (_turnAboutBrake is { } brake) ? TickTurnAboutBrake(ctx, brake)
            : _currentPrimitive switch
            {
                PathPrimitiveStraight s => TickStraight(ctx, s, isLastSegment, isHoldShortCleared),
                PathPrimitiveBezier b => TickBezier(ctx, b, isHoldShortCleared),
                PathPrimitiveSlowTurn t => TickSlowTurn(ctx, t),
                _ => NavigatorResult.ArrivedAtNode,
            };

        if (OrbitLimitReached(ctx, headingBeforeDeg))
        {
            return NavigatorResult.ArrivedAtNode;
        }

        if ((result == NavigatorResult.ArrivedAtNode) && TryEngagePendingTurnAbout(ctx))
        {
            return NavigatorResult.Navigating;
        }

        // When the entry-alignment slow-turn finishes, swap in the deferred
        // segment primitive and continue navigating in the same tick. The
        // synthetic arrival is internal — the route's own segment counter
        // hasn't advanced yet.
        if (result == NavigatorResult.ArrivedAtNode && _pendingSegmentPrimitive is not null)
        {
            CompleteEntryAlignment(ctx, isHoldShortCleared);
            return NavigatorResult.Navigating;
        }

        return result;
    }

    /// <summary>
    /// A turn about's jog has finished: engage the reversal parked behind it (<see cref="_pendingTurnAboutArc"/>), which
    /// starts on the jog's exit tangent, and report the jog's arrival as internal, as the entry-alignment swap does. False,
    /// changing nothing, when no reversal is parked.
    /// </summary>
    private bool TryEngagePendingTurnAbout(PhaseContext ctx)
    {
        if (_pendingTurnAboutArc is not { } reversal)
        {
            return false;
        }

        _pendingTurnAboutArc = null;
        _turnAboutReversalPlaying = true;
        _currentPrimitive = reversal;
        BeginPrimitive(reversal);
        PrevDistToTarget = double.MaxValue;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[Nav] {Callsign}: turn-about jog complete; engaging the {Sweep:F0}° reversal", ctx.Aircraft.Callsign, reversal.SweepDeg);
        }
        return true;
    }

    /// <summary>
    /// One tick of a rolling aircraft's brake leg before its turn about (<see cref="_turnAboutBrake"/>): the heading held
    /// straight on the leg's bearing, the speed on the braking curve at the leg's rate that reaches the pivot speed at its end
    /// point, read where this tick's travel leaves the aircraft, never above the speed it has and never below the pivot speed.
    /// Once the aircraft is at its pivot speed (plus <see cref="TurnSpeedOvershootKts"/>) at the end point, or past it, the
    /// leg ends and the turn about already current plays from this same tick.
    /// </summary>
    private NavigatorResult TickTurnAboutBrake(PhaseContext ctx, TurnAboutBrakeLeg brake)
    {
        ResetDiagCaps();
        var bearing = new TrueHeading(brake.BearingDeg);
        double toEndFt = GeoMath.AlongTrackDistanceNm(brake.EndPoint, ctx.Aircraft.Position, bearing) * GeoMath.FeetPerNm;
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double thisTickFt = speedKts * GroundStopBraking.FeetPerSecondPerKt * ctx.DeltaSeconds;
        if ((speedKts <= (brake.PivotKts + TurnSpeedOvershootKts)) && (toEndFt <= Math.Max(BrakeEndToleranceFt, thisTickFt)))
        {
            _turnAboutBrake = null;
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: brake leg done at {Speed:F2} kt, {ToEnd:F1} ft from its end point; turning about",
                    ctx.Aircraft.Callsign,
                    speedKts,
                    toEndFt
                );
            }
            return _currentPrimitive is PathPrimitiveSlowTurn arc ? TickSlowTurn(ctx, arc) : NavigatorResult.Navigating;
        }

        double toCurveEndNm = Math.Max(0.0, toEndFt - thisTickFt) / GeoMath.FeetPerNm;
        double curveKts = Math.Sqrt((brake.PivotKts * brake.PivotKts) + (2.0 * brake.DecelRateKts * toCurveEndNm * 3600.0));
        double targetKts = Math.Max(brake.PivotKts, Math.Min(curveKts, speedKts));
        ctx.Targets.TargetTrueHeading = bearing;
        PublishSpeed(ctx, targetKts);
        ctx.Targets.DesiredDecelRate = brake.DecelRateKts;
        double distToNodeNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
        UpdateDiag(ctx, distToNodeNm, brake.BearingDeg, targetKts, onArc: false);
        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// Says the turn-about refusal of <see cref="_turnAboutHold"/> (<see cref="SayUnableToTurnAbout"/>) when it has not been
    /// said yet, and marks it said: the first tick of the stop says it, and so does a hold that takes the aircraft over before
    /// that tick (<see cref="TaxiingPhase"/>'s hold at the route's start node), which would otherwise drop it.
    /// </summary>
    internal void SayPendingTurnAboutUnable(PhaseContext ctx)
    {
        if (_turnAboutHold is not { UnableSaid: false } hold)
        {
            return;
        }

        SayUnableToTurnAbout(ctx, hold);
        _turnAboutHold = hold with { UnableSaid = true };
    }

    /// <summary>
    /// One tick of an aircraft's stop when it has no room to turn about, rolling or at rest (<see cref="_turnAboutHold"/>): the heading held
    /// straight on the stop's bearing, the speed on the braking curve at the stop's rate that reaches zero at its stop point,
    /// read where this tick's travel leaves the aircraft, never above the speed it has. Once stopped it stays stopped: the
    /// stop never ends, and no node is ever reported reached, until a new clearance replaces the route. The first tick says
    /// unable (<see cref="SayUnableToTurnAbout"/>), once.
    /// </summary>
    private NavigatorResult TickTurnAboutHold(PhaseContext ctx, TurnAboutHold hold)
    {
        ResetDiagCaps();
        SayPendingTurnAboutUnable(ctx);
        var bearing = new TrueHeading(hold.BearingDeg);
        double toStopFt = GeoMath.AlongTrackDistanceNm(hold.StopPoint, ctx.Aircraft.Position, bearing) * GeoMath.FeetPerNm;
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double thisTickFt = speedKts * GroundStopBraking.FeetPerSecondPerKt * ctx.DeltaSeconds;
        double toCurveEndNm = Math.Max(0.0, toStopFt - thisTickFt) / GeoMath.FeetPerNm;
        double targetKts = Math.Min(speedKts, Math.Sqrt(2.0 * hold.DecelRateKts * toCurveEndNm * 3600.0));
        ctx.Targets.TargetTrueHeading = bearing;
        PublishSpeed(ctx, targetKts);
        ctx.Targets.DesiredDecelRate = hold.DecelRateKts;
        UpdateDiag(ctx, Math.Max(0.0, toStopFt) / GeoMath.FeetPerNm, hold.BearingDeg, targetKts, onArc: false);
        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// Orbit invariant: accumulate net signed heading change within the current primitive and hard-fail
    /// if it reaches a full circle without advancing. No legitimate single-segment maneuver nets 360°
    /// (an arc sweeps &lt;180° by admissibility, a straight ~0°, and a slow-turn &lt;180° except a point-aimed
    /// alignment arc, which may sweep up to PathPrimitiveBuilder.MaxAimSweepDeg), so crossing it means
    /// the navigator is circling a node it cannot converge on — a pure-pursuit orbit that would otherwise
    /// crawl indefinitely at the slow-turn floor. Surfacing it as a throw makes every such case a hard
    /// test failure with an actionable message instead of a silent slow taxi. Returns true when the shipping
    /// app has logged the breach and the tick is to report an arrival past the node.
    /// </summary>
    private bool OrbitLimitReached(PhaseContext ctx, double headingBeforeDeg)
    {
        _cumulativeTurnSinceAdvanceDeg += GeoMath.SignedBearingDifference(ctx.Aircraft.TrueHeading.Degrees, headingBeforeDeg);
        AccumulatePhysicsTurn(ctx, headingBeforeDeg);
        if (Math.Abs(_cumulativeTurnSinceAdvanceDeg) < OrbitTurnLimitDeg)
        {
            return false;
        }

        string message =
            $"[Nav] pure-pursuit orbit: {ctx.Aircraft.Callsign} accumulated {_cumulativeTurnSinceAdvanceDeg:F0}° of net turn on "
            + $"segment→node {TargetNodeId} ({_currentPrimitive?.Kind}) without advancing — it is circling a node it cannot "
            + $"converge on. pos=({ctx.Aircraft.Position.Lat:F6},{ctx.Aircraft.Position.Lon:F6}) gs={ctx.Aircraft.GroundSpeed:F1}kt.";

        if (ThrowOnOrbit)
        {
            throw new InvalidOperationException(message);
        }

        // Shipping app: never crash a live session. Log the invariant breach and recover by
        // advancing past the node the navigator cannot converge on (the advance-on-pass guard in
        // TickStraight should already prevent reaching here; this is the belt-and-suspenders path).
        Log.LogError("{OrbitMessage}", message);
        _cumulativeTurnSinceAdvanceDeg = 0.0;
        return true;
    }

    /// <summary>
    /// Where physics steers (<see cref="RampSteers"/>), add to the net turn the turn physics made between the end of the
    /// previous navigator tick and the start of this one (<paramref name="headingBeforeDeg"/>), in the same sense as the
    /// navigator's own; then remember the heading this tick ends on. Elsewhere remember none, so a snapshot taken where the
    /// navigator writes the heading itself carries no remembered heading.
    /// </summary>
    private void AccumulatePhysicsTurn(PhaseContext ctx, double headingBeforeDeg)
    {
        if (!RampSteers(ctx))
        {
            _headingAfterLastTickDeg = null;
            return;
        }

        if (_headingAfterLastTickDeg is { } lastDeg)
        {
            _cumulativeTurnSinceAdvanceDeg += GeoMath.SignedBearingDifference(headingBeforeDeg, lastDeg);
        }

        _headingAfterLastTickDeg = ctx.Aircraft.TrueHeading.Degrees;
    }

    /// <summary>
    /// The entry-alignment slow-turn has finished: retire the legs it was aimed past, or hand a fillet it was aimed
    /// at the end of over on the aimed line, or else engage the deferred segment primitive. Whichever it does, the offset
    /// line a turn about held (<see cref="_turnAboutRollOutOffsetFt"/>) ends with the turn it was kept for, before any
    /// segment set-up the retirement runs could carry it on.
    /// </summary>
    private void CompleteEntryAlignment(PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        // The alignment arc's end-of-arc nudge aimed at the segment after the one set up here: drop it, so the straight
        // taking over starts from the heading the arc left rather than turning toward a segment it does not fly.
        _nudgedThisTick = false;
        _turnAboutRollOutOffsetFt = 0.0;
        if (TryRetireLegsTheArcAimedPast(ctx, isHoldShortCleared) || TryHandOverOnAimedLine(ctx, isHoldShortCleared))
        {
            return;
        }

        PathPrimitive? completed = _currentPrimitive;
        PathPrimitive seg = _pendingSegmentPrimitive!;
        _pendingSegmentPrimitive = null;
        _currentPrimitive = seg;
        ReleaseHeadingHold(ctx, seg);
        if (!TryLayTurnAboutRollOutLine(ctx, completed))
        {
            ReanchorFreeSpaceLine(ctx);
        }

        BeginPrimitive(seg);
        PrevDistToTarget = double.MaxValue;
        // A new primitive begins — give it its own full-circle budget so a legitimate
        // entry-alignment turn plus the segment's own turn don't sum across the swap.
        _cumulativeTurnSinceAdvanceDeg = 0.0;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[Nav] Entry alignment complete; engaging real segment primitive {Kind}", seg.Kind);
        }
    }

    /// <summary>
    /// Lay the straight after a turn-about reversal that rolled out on its edge's bearing
    /// (<see cref="_turnAboutReversalOnEdgeBearing"/>). When the straight ends in a stop, it is laid on the centreline
    /// through the stop, from abeam the aircraft (<see cref="LayStraightSquareToStop"/>), so the aircraft stops on the
    /// centreline square to the bar. Otherwise, when the plan holds the roll-out bearing
    /// (<see cref="_turnAboutRollsOutAlongEdge"/>), it is laid along that bearing from the aircraft to abeam the segment's
    /// to-node: the reversal ends off the centreline on the side the route turns to at the node
    /// (<see cref="HoldsRollOutBearing"/>), so the aircraft holds its heading into that turn. Returns false, changing
    /// nothing, when <paramref name="completed"/> was no such reversal; returns false with the flags cleared, leaving the
    /// line re-centred as after any other reversal, when the plan does not hold the bearing or the node or the stop is not
    /// ahead of the aircraft.
    /// </summary>
    private bool TryLayTurnAboutRollOutLine(PhaseContext ctx, PathPrimitive? completed)
    {
        if (!_turnAboutReversalOnEdgeBearing || (completed is not PathPrimitiveSlowTurn reversal))
        {
            return false;
        }

        bool holdsBearing = _turnAboutRollsOutAlongEdge;
        _turnAboutReversalOnEdgeBearing = false;
        _turnAboutRollsOutAlongEdge = false;
        LatLon from = ctx.Aircraft.Position;
        var bearing = new TrueHeading(reversal.ExitTangentBearingDeg);
        if (_currentNodeRequiredSpeed <= 0.0)
        {
            TrueHeading centreline = (_currentPrimitive is PathPrimitiveStraight edgeLine) ? new TrueHeading(edgeLine.BearingDeg) : bearing;
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: turn about rolled out toward a stop at node {Node}; re-centring on the centreline {Centreline:F1}° "
                        + "through it instead of holding {Bearing:F1}°",
                    ctx.Aircraft.Callsign,
                    TargetNodeId,
                    centreline.Degrees,
                    bearing.Degrees
                );
            }
            return LayStraightSquareToStop(new LatLon(TargetLat, TargetLon), from, centreline);
        }

        if (!holdsBearing)
        {
            return false;
        }

        double aheadNm = GeoMath.AlongTrackDistanceNm(new LatLon(TargetLat, TargetLon), from, bearing);
        if (aheadNm <= 0.0)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Nav] {Callsign}: turn about rolled out past abeam node {Node}; re-centring instead of holding {Bearing:F1}°",
                    ctx.Aircraft.Callsign,
                    TargetNodeId,
                    bearing.Degrees
                );
            }
            return false;
        }

        LatLon abeam = GeoMath.ProjectPoint(from, bearing, aheadNm);
        _turnAboutRollOutOffsetFt = GeoMath.DistanceNm(abeam, new LatLon(TargetLat, TargetLon)) * GeoMath.FeetPerNm;
        _segmentFromLat = from.Lat;
        _segmentFromLon = from.Lon;
        TargetLat = abeam.Lat;
        TargetLon = abeam.Lon;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign}: turn about rolled out on {Bearing:F1}°; holding it {Ahead:F0} ft to abeam node {Node}, "
                    + "{Offset:F1} ft inside the turn there",
                ctx.Aircraft.Callsign,
                bearing.Degrees,
                aheadNm * GeoMath.FeetPerNm,
                TargetNodeId,
                _turnAboutRollOutOffsetFt
            );
        }
        return true;
    }

    /// <summary>
    /// Hand an alignment arc aimed at the current segment's OWN to-node over on the line it rolled out on, when that
    /// segment is a fillet: the arc's exit tangent passes through the fillet's far end, not along its curve, so the
    /// fillet is flown as that line (<see cref="InstallAimedLineOverFillet"/>). The counterpart of
    /// <see cref="TryRetireLegsTheArcAimedPast"/> for an arc aimed at its own segment's end. Returns false (leaving the
    /// ordinary swap to run) when the arc was aimed at a bearing, past the current segment, or onto a segment that is
    /// not a fillet.
    /// </summary>
    private bool TryHandOverOnAimedLine(PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        if (
            (_pendingSegmentPrimitive is not PathPrimitiveBezier)
            || (_alignmentRoute is not { } aimedRoute)
            || (_nodeAimSegmentIndex != aimedRoute.CurrentSegmentIndex)
            || (aimedRoute.CurrentSegment is not { Edge.Edge: GroundArc } aimedFillet)
        )
        {
            return false;
        }

        InstallAimedLineOverFillet(aimedRoute, aimedFillet, ctx, isHoldShortCleared, ctx.Aircraft.Position);
        return true;
    }

    /// <summary>
    /// Retire the legs an aimed entry-alignment arc rolled out past, when one has just completed. The arc is
    /// aimed at the first route node it cannot overshoot (<see cref="FindAimNode"/>), so any leg between the
    /// segment being aligned onto and that node is behind the aircraft by the time the arc ends. Leaving one of
    /// them current would send the straight that follows back to a node the aircraft has already driven past —
    /// at SFO gate G10 that is a 21 ft ramp leg the 169° arc ends 50 ft beyond, and chasing it cost another 84°
    /// of turn away from the route. Setting up the aimed segment instead leaves the aircraft already pointing
    /// down the leg it has to drive. Returns false (leaving the ordinary swap to run) when the active arc was
    /// aimed at its own segment's to-node or at a bearing.
    /// </summary>
    private bool TryRetireLegsTheArcAimedPast(PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        if (_alignmentRoute is not { } route || _aimedPastThroughSegmentIndex <= route.CurrentSegmentIndex)
        {
            return false;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] Entry alignment complete; retiring segments {From}..{To} the aimed arc rolled out past",
                route.CurrentSegmentIndex,
                _aimedPastThroughSegmentIndex - 1
            );
        }

        _pendingSegmentPrimitive = null;
        route.CurrentSegmentIndex = _aimedPastThroughSegmentIndex;

        if (route.CurrentSegment is { Edge.Edge: GroundArc } aimedFillet)
        {
            GroundNode filletEnd = aimedFillet.Edge.ToNode;
            TargetNodeId = aimedFillet.ToNodeId;
            TargetLat = filletEnd.Position.Lat;
            TargetLon = filletEnd.Position.Lon;
            InstallAimedLineOverFillet(route, aimedFillet, ctx, isHoldShortCleared, ctx.Aircraft.Position);
            return true;
        }

        // SetupSegment clears the aim bookkeeping before it builds anything, so this retirement cannot cascade:
        // the arc has rolled out on the line to the aimed segment's own to-node, and whatever that segment
        // installs is a fresh aim solved from where the aircraft now stands.
        SetupSegment(route, ctx, isHoldShortCleared);
        return true;
    }

    /// <summary>
    /// Hand a node-aimed alignment arc over to the fillet segment <paramref name="fillet"/> it was aimed at the far end
    /// of, on the straight line it rolled out on rather than on the fillet's curve. The arc's exit tangent passes
    /// through the fillet's to-node, so the aircraft now points straight at it from somewhere off the curve — at SFO
    /// gate E2 ~50 ft from the fillet's start and ~27 ft abeam it. Played as its Bézier from the nearest curve point,
    /// that offset would be bled off over the few feet of arc left, far faster than the aircraft drives (invariant
    /// I8). The straight runs from the live position onto the to-node, which is where the route's next segment starts,
    /// and arrives there through the ordinary straight arrival, so the owning phase's node arrival still fires.
    ///
    /// <para>
    /// <paramref name="lineFrom"/> anchors the line: the live position when an alignment arc hands over, the line's
    /// original anchor when a snapshot restored mid-way along it rebuilds it. The target node is the caller's.
    /// </para>
    /// </summary>
    private void InstallAimedLineOverFillet(
        TaxiRoute route,
        TaxiRouteSegment fillet,
        PhaseContext ctx,
        Func<int, bool> isHoldShortCleared,
        LatLon lineFrom
    )
    {
        GroundNode filletEnd = fillet.Edge.ToNode;
        var straight = new PathPrimitiveStraight
        {
            Kind = PathPrimitiveKind.Straight,
            LengthFt = GeoMath.DistanceNm(lineFrom, filletEnd.Position) * GeoMath.FeetPerNm,
            ToNodeId = fillet.ToNodeId,
            FromLat = lineFrom.Lat,
            FromLon = lineFrom.Lon,
            ToLat = filletEnd.Position.Lat,
            ToLon = filletEnd.Position.Lon,
            BearingDeg = GeoMath.BearingTo(lineFrom, filletEnd.Position),
        };

        _pendingSegmentPrimitive = null;
        _currentPrimitive = straight;
        _segmentFromLat = lineFrom.Lat;
        _segmentFromLon = lineFrom.Lon;
        _segmentFromIsVirtual = false;
        ResetAimAndTurnAboutState();
        _onAimedLineOverFillet = true;
        _aimedLineFilletFromNodeId = fillet.FromNodeId;
        _segmentFromNodeId = fillet.FromNodeId;
        PrevDistToTarget = double.MaxValue;
        _cumulativeTurnSinceAdvanceDeg = 0.0;
        ReleaseHeadingHold(ctx, straight);
        BeginPrimitive(straight);
        BuildSpeedConstraints(route, ctx, isHoldShortCleared);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] seg={SegIdx}/{Total}: fillet {FromId}->{ToId} flown as the aimed line ({LengthFt:F0} ft from ({Lat:F6},{Lon:F6}))",
                route.CurrentSegmentIndex,
                route.Segments.Count,
                fillet.FromNodeId,
                fillet.ToNodeId,
                straight.LengthFt,
                lineFrom.Lat,
                lineFrom.Lon
            );
        }
    }

    /// <summary>
    /// Corner-rounding radius (ft) for a turn of <paramref name="deflectionDeg"/> whose approach and
    /// departure legs are <paramref name="incomingRunFt"/> / <paramref name="outgoingRunFt"/> long.
    /// Tightens from the comfortable main-gear turn radius of <paramref name="aircraftType"/>
    /// (<see cref="CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory, string?)"/>) toward the category's tight-turn
    /// floor when the shorter leg can't contain the comfortable tangent length (the radius whose tangent T = r·tan(δ/2) fits
    /// the shorter leg), so the rounding arc exits on the outgoing centerline rather than finishing wide.
    /// Returns the comfortable radius for a near-straight turn. Pure.
    /// </summary>
    internal static double AdaptiveCornerRadiusFt(
        AircraftCategory category,
        string? aircraftType,
        double deflectionDeg,
        double incomingRunFt,
        double outgoingRunFt
    )
    {
        double comfortable = CategoryPerformance.MainGearTurnRadiusFt(category, aircraftType);
        double halfTan = Math.Tan(deflectionDeg * 0.5 * Math.PI / 180.0);
        if (halfTan <= 1e-6)
        {
            return comfortable;
        }

        double fit = Math.Min(incomingRunFt, outgoingRunFt) / halfTan;
        return Math.Clamp(fit, CategoryPerformance.TightTurnFloorRadiusFt(category), comfortable);
    }

    /// <summary>
    /// The tangent length (nm) of a corner rounded at <paramref name="radiusFt"/> through <paramref name="turnDeg"/>: the arc
    /// starts r·tan(δ/2) short of the node. Zero for a corner that is not turned (δ ≤ 0) or one that cannot be rounded tangent
    /// to both legs (δ ≥ 180°). Pure — extracted for unit testing.
    /// </summary>
    internal static double RoundedCornerTangentNm(double radiusFt, double turnDeg)
    {
        if ((turnDeg <= 0.0) || (turnDeg >= 180.0))
        {
            return 0.0;
        }

        return radiusFt * Math.Tan(turnDeg * 0.5 * Math.PI / 180.0) / GeoMath.FeetPerNm;
    }

    /// <summary>
    /// Arrival threshold (nm) for a straight segment. When a sharp turn onto the next straight leg is
    /// coming up, applies tangent corner-rounding — arrive at the tangent point T = r·tan(δ/2)
    /// (r = <paramref name="roundingRadiusFt"/>, δ = corner deflection) and report
    /// <paramref name="roundingActive"/> true. Normally T is capped at 0.45·leg so rounding can't start
    /// before the midpoint; on a leg shorter than the COMFORTABLE tangent length (the tangent of
    /// <paramref name="comfortableRadiusFt"/>, the aircraft type's main-gear radius; two close junctions —
    /// e.g. SFO M2 between the B and A crossings) the cap is relaxed to the whole leg so the tightened
    /// arc can begin at the leg start and still exit on the outgoing centerline. Floored at the
    /// final-node threshold; on a leg with no room it falls back to the standard threshold and reports
    /// <paramref name="roundingActive"/> false (never an inverted [min, max] clamp, which would throw).
    /// A target carrying a hold-short (<paramref name="targetHasHoldShort"/>, cleared or not) is arrived at
    /// exactly, as a stop target is: no rounding, final-node threshold.
    /// Pure — extracted for unit testing.
    /// </summary>
    internal static double StraightArrivalThresholdNm(
        double cornerTurnDeg,
        double edgeLengthNm,
        double comfortableRadiusFt,
        double roundingRadiusFt,
        bool isLastSegment,
        bool isStopTarget,
        bool targetHasHoldShort,
        bool shortEdge,
        bool nextSegmentIsArc,
        bool nextSegmentIsShort,
        out bool roundingActive
    )
    {
        double halfTan = Math.Tan(cornerTurnDeg * 0.5 * Math.PI / 180.0);
        double comfortableTangentNm = comfortableRadiusFt * halfTan / GeoMath.FeetPerNm;
        bool tightLeg = edgeLengthNm < comfortableTangentNm;
        double maxRoundingNm = tightLeg ? edgeLengthNm : 0.45 * edgeLengthNm;
        roundingActive =
            !isLastSegment
            && !isStopTarget
            && !targetHasHoldShort
            && (cornerTurnDeg > EntryAlignmentThresholdDeg)
            && (maxRoundingNm > FinalNodeArrivalThresholdNm);

        if (roundingActive)
        {
            double tFt = roundingRadiusFt * halfTan;
            return Math.Clamp(tFt / GeoMath.FeetPerNm, FinalNodeArrivalThresholdNm, maxRoundingNm);
        }

        return (isLastSegment || shortEdge || isStopTarget || targetHasHoldShort || nextSegmentIsArc || nextSegmentIsShort)
            ? FinalNodeArrivalThresholdNm
            : NodeArrivalThresholdNm;
    }

    /// <summary>
    /// Arrival threshold (nm) for the straight a turn about holds on its roll-out bearing <paramref name="offsetFt"/> (d)
    /// inside the coming turn of <paramref name="cornerTurnDeg"/> (δ) onto a straight leg: the tangent length that lays the
    /// node turn of radius <paramref name="roundingRadiusFt"/> (R) tangent to both the offset line and the outgoing
    /// centreline, so the arc exits on that centreline with no offset left for pure pursuit to steer out.
    ///
    /// <para>
    /// Derivation. Put the node at the origin, the incoming centreline along +x and the outgoing centreline leaving the
    /// node at δ toward the inside, where the offset line runs at y = d. An arc of radius R tangent to both lines has its
    /// centre R from each: at y = d + R, and R inside the outgoing line, so x_c·sin δ = (d + R)·cos δ − R. The arc leaves
    /// the offset line at x = x_c = −R·tan(δ/2) + d·cot δ, which is R·tan(δ/2) − d·cot δ short of abeam the node: the
    /// plain tangent length R·tan(δ/2) when d = 0, shorter for a bend under 90° (the inside line meets the outgoing one
    /// sooner) and longer for one over 90°. It joins the outgoing centreline R·tan(δ/2) + d / sin δ beyond the node and
    /// sweeps δ. With the plain tangent length instead, the arc ends d·cos δ off the outgoing centreline, inside it for a
    /// bend under 90° and across it for one over 90° (N152SP at KOAK: 8 ft inside a 104° bend, 2 ft across H's line, then
    /// steered 15° past H's bearing to get back). Clamped to the final-node floor and to <paramref name="edgeLengthNm"/>,
    /// the held line itself, which begins where the aircraft rolled out.
    /// </para>
    /// </summary>
    internal static double OffsetLineArrivalThresholdNm(double cornerTurnDeg, double edgeLengthNm, double roundingRadiusFt, double offsetFt)
    {
        double deltaRad = cornerTurnDeg * Math.PI / 180.0;
        double tangentFt = (roundingRadiusFt * Math.Tan(deltaRad / 2.0)) - (offsetFt / Math.Tan(deltaRad));
        return Math.Clamp(tangentFt / GeoMath.FeetPerNm, FinalNodeArrivalThresholdNm, Math.Max(FinalNodeArrivalThresholdNm, edgeLengthNm));
    }

    /// <summary>
    /// The arrival of the straight held on a turn about's offset line (<see cref="OffsetLineArrivalThresholdNm"/>): its
    /// threshold (nm) and the tangent length (nm) the braking curve aims the corner's speed at. The node turn begins where
    /// the straight arrives, so the corner's speed is aimed at the threshold itself, where the turn's fit equals
    /// <paramref name="radiusFt"/>. Pure — extracted for unit testing.
    /// </summary>
    internal static (double ThresholdNm, double TangentNm) OffsetLineArrival(
        double cornerTurnDeg,
        double edgeLengthNm,
        double radiusFt,
        double offsetFt
    )
    {
        double thresholdNm = OffsetLineArrivalThresholdNm(cornerTurnDeg, edgeLengthNm, radiusFt, offsetFt);
        return (thresholdNm, thresholdNm);
    }

    /// <summary>
    /// Perpendicular distance (ft) from <paramref name="position"/> to the infinite line through the current segment's
    /// from-point and target, read by the establish-straight gate. Zero for a zero-length segment, which has no line.
    /// </summary>
    private double OffsetFromSegmentLineFt(LatLon position, double edgeLengthNm)
    {
        if (edgeLengthNm < 1e-9)
        {
            return 0.0;
        }

        var segmentFrom = new LatLon(_segmentFromLat, _segmentFromLon);
        var segmentHeading = new TrueHeading(GeoMath.BearingTo(segmentFrom, new LatLon(TargetLat, TargetLon)));
        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, segmentFrom, segmentHeading)) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// The arrival threshold (nm) of a stop planned on the sub-ticked curve (<see cref="PlansStopsOnSubTicks"/>): half a
    /// sub-tick's braking distance, a·dt²/2. On that curve the stop is a·dt² away when the aircraft starts the sub-tick
    /// that brings it there at one sub-tick of braking, so <see cref="FinalNodeArrivalThresholdNm"/> (1.8 ft, more than
    /// a·dt² for every category) would take the hold a sub-tick early, from twice the speed the curve arrives at.
    /// </summary>
    private double SubTickStopArrivalThresholdNm(PhaseContext ctx)
    {
        double decelRate = DecelRateKts ?? CategoryPerformance.TaxiDecelRate(ctx.Category);
        return decelRate * ctx.DeltaSeconds * ctx.DeltaSeconds / 2.0 / 3600.0;
    }

    private NavigatorResult TickStraight(PhaseContext ctx, PathPrimitiveStraight prim, bool isLastSegment, Func<int, bool> isHoldShortCleared)
    {
        ResetDiagCaps();
        double distNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
        double edgeLengthNm = GeoMath.DistanceNm(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));

        // Foot-of-perpendicular along the segment line: along-track progress (alongNm) and cross-track
        // offset (crossTrackOffsetFt). Computed once here for both the segment-advance test below and the
        // pure-pursuit steering further down. A zero-length segment has nothing to project onto.
        double alongNm = 0.0;
        double crossTrackOffsetFt = 0.0;
        if (edgeLengthNm >= 1e-9)
        {
            (LatLon foot, double along, bool _) = GeoMath.FootOfPerpendicular(
                ctx.Aircraft.Position,
                new LatLon(_segmentFromLat, _segmentFromLon),
                new LatLon(TargetLat, TargetLon)
            );
            alongNm = along;
            crossTrackOffsetFt = GeoMath.DistanceNm(ctx.Aircraft.Position, foot) * GeoMath.FeetPerNm;
        }

        StraightArrival arrival = ResolveStraightArrival(ctx, prim, edgeLengthNm, isLastSegment);
        bool isStopTarget = _currentNodeRequiredSpeed <= 0.0;
        double arrivalThresholdNm = arrival.ThresholdNm;
        bool overshot = distNm > PrevDistToTarget && PrevDistToTarget < OvershootDetectionNm;
        bool stalledAtThreshold = ctx.Aircraft.GroundSpeed < 0.5 && distNm < arrivalThresholdNm + 0.001;
        bool straightArrived = distNm <= arrivalThresholdNm;

        // Advance-on-pass: the aircraft's along-track projection has reached/passed the to-node. On the
        // centerline this coincides with normal arrival; off the centerline (a pure-pursuit overshoot of a
        // short segment) it advances instead of circling the node it can no longer converge on — the
        // orbit the invariant in Tick() backstops. Excluded for stop targets and the last segment, where
        // the aircraft must arrive precisely at the node rather than pass it.
        bool passedAlongTrack = (edgeLengthNm >= 1e-9) && (alongNm >= edgeLengthNm) && !isStopTarget && !isLastSegment;

        // A stop target the aircraft has already passed along-track cannot be reached without
        // reversing ~180°. Arrive in place (stop here) instead of steering backward onto it. This
        // fires only once the aircraft is past the stop — a normal approach (alongNm < edgeLengthNm)
        // still arrives precisely at the hold-short line via straightArrived. (Issue #172.)
        bool stopTargetBehind = isStopTarget && (edgeLengthNm >= 1e-9) && (alongNm >= edgeLengthNm);

        if (straightArrived || overshot || stalledAtThreshold || passedAlongTrack || stopTargetBehind)
        {
            SteerOnArrival(ctx, arrival);
            PrevDistToTarget = double.MaxValue;
            return NavigatorResult.ArrivedAtNode;
        }

        // Pure-pursuit steering on straight segments: steer toward a look-ahead
        // point on the segment line, not toward the target node directly.
        //
        // Why: if the aircraft is off-segment (e.g. spawned at Coordinates
        // slightly off a taxiway, or nudged by a prior corner), bearing-to-
        // target cuts diagonally across terrain rather than re-acquiring the
        // segment line. The look-ahead projects the aircraft's foot-of-
        // perpendicular forward along the segment, so the steering target
        // sits on the segment — convergence onto the line is first-class
        // instead of implicit-on-arrival.
        //
        // Fallback: a zero-length segment means we have nothing to project
        // onto. Steer at the target directly (matches pre-change behaviour).
        double bearingToSteerDeg =
            edgeLengthNm < 1e-9
                ? GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon))
                : PurePursuitSteerDeg(ctx, new StraightFoot(alongNm, crossTrackOffsetFt, edgeLengthNm), isStopTarget, isHoldShortCleared);

        bearingToSteerDeg = PreTurnBlendSteerDeg(ctx, bearingToSteerDeg, distNm, isStopTarget, isHoldShortCleared);
        bearingToSteerDeg = LoneBendSteerDeg(ctx, bearingToSteerDeg);
        double maxTurnDeg = GroundYawRateNow(ctx) * ctx.DeltaSeconds;
        SteerToward(ctx, bearingToSteerDeg, maxTurnDeg);

        double lineOffsetFt = OffsetFromSegmentLineFt(ctx.Aircraft.Position, edgeLengthNm);
        _reacquireArmed &= (lineOffsetFt > ReacquireOffsetFt);
        double targetSpeed = Math.Min(
            StraightTargetSpeed(ctx, new StraightApproach(distNm, arrival.TangentNm, lineOffsetFt), isLastSegment, isHoldShortCleared),
            LoneBendSpeedCapKts(ctx)
        );
        PublishSpeed(ctx, targetSpeed);

        PrevDistToTarget = distNm;
        UpdateDiag(ctx, distNm, bearingToSteerDeg, targetSpeed, onArc: false);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            double hdgErr = GeoMath.SignedBearingDifference(ctx.Aircraft.TrueHeading.Degrees, bearingToSteerDeg);
            double segBearingDeg = GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
            Log.LogDebug(
                "[Nav] TickStraight cs={Callsign} seg→{Target} pos=({Lat:F6},{Lon:F6}) hdg={Hdg:F1} steer={Steer:F1} hdgErr={HdgErr:F1} "
                    + "distFt={DistFt:F1} edgeFt={EdgeFt:F1} segBrg={SegBrg:F1} ias={Ias:F1} tgt={Tgt:F1} xTrkFt={XTrk:F1} lineOffFt={LineOff:F1} "
                    + "extLimit={ExtLimit} "
                    + "thrArrNm={ThrArr:F4} preTurnBlendDeg={Preturn:F2} stalledThr={Stalled} nextBrg={NextBrg}",
                ctx.Aircraft.Callsign,
                TargetNodeId,
                ctx.Aircraft.Position.Lat,
                ctx.Aircraft.Position.Lon,
                ctx.Aircraft.TrueHeading.Degrees,
                bearingToSteerDeg,
                hdgErr,
                distNm * GeoMath.FeetPerNm,
                edgeLengthNm * GeoMath.FeetPerNm,
                segBearingDeg,
                ctx.Aircraft.IndicatedAirspeed,
                targetSpeed,
                crossTrackOffsetFt,
                lineOffsetFt,
                ctx.Aircraft.Ground.SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "(none)",
                arrivalThresholdNm,
                LastPreTurnBlendDeg,
                stalledAtThreshold,
                _nextSegmentBearing?.ToString("F1", CultureInfo.InvariantCulture) ?? "(none)"
            );
        }

        return NavigatorResult.Navigating;
    }

    /// <summary>The longest pre-turn blend window (nm, ~50 ft; <see cref="PreTurnBlendSteerDeg"/>).</summary>
    private const double PreTurnBlendMaxNm = 0.008;

    /// <summary>
    /// How far ahead in time (s) the pre-turn blend starts at the current ground speed (<see cref="PreTurnBlendSteerDeg"/>). Tuned,
    /// not derived: on KSFO's B1 S-bend at 8, 12 and 16 kt 2.0 s holds every cell within 5 ft, while 1.8 s and 2.2 s each fail one
    /// (YAAT-3468).
    /// </summary>
    private const double PreTurnBlendSeconds = 2.0;

    /// <summary>
    /// The pre-turn blend: <paramref name="bearingToSteerDeg"/> blended toward the out-bearing of the corner ahead
    /// (<see cref="PreTurnCorner"/>), weighted by how close the corner is (<paramref name="distNm"/> is the distance to the target
    /// node). On a chord chain (<see cref="OnChordChain"/>) the corner is the first real one past collinear splits (none past an
    /// uncleared hold-short bar, where the walk stops and the blend stands down) and the window
    /// the shorter of <see cref="PreTurnBlendMaxNm"/> and <see cref="PreTurnBlendSeconds"/> at the current ground speed; elsewhere
    /// the corner is the target node and the window <see cref="PreTurnBlendMaxNm"/>. Scaled by turn angle: full at 30 deg or less,
    /// none by 90 deg, so sharp turns (synthesis or entry alignment owns them) get little or none and the tail isn't yanked early.
    /// On a chain it stands down at a stop target (<paramref name="isStopTarget"/>), as the chain lead does (<see cref="ChainAimFt"/>):
    /// the taxi never turns the corner past a node it stops at. Recomputed from the route each tick.
    /// </summary>
    private double PreTurnBlendSteerDeg(
        PhaseContext ctx,
        double bearingToSteerDeg,
        double distNm,
        bool isStopTarget,
        Func<int, bool> isHoldShortCleared
    )
    {
        double segBearingDeg = GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
        bool onChain = OnChordChain(ctx, segBearingDeg);
        if (onChain && isStopTarget)
        {
            return bearingToSteerDeg;
        }

        if (PreTurnCorner(segBearingDeg, distNm, onChain, isHoldShortCleared) is not { } corner)
        {
            return bearingToSteerDeg;
        }

        double windowNm = onChain
            ? Math.Min(PreTurnBlendMaxNm, Math.Max(0.0, ctx.Aircraft.GroundSpeed) * PreTurnBlendSeconds / 3600.0)
            : PreTurnBlendMaxNm;
        double turnAngle = GeoMath.AbsBearingDifference(bearingToSteerDeg, corner.OutBearingDeg);
        double angleScale = Math.Clamp(1.0 - ((turnAngle - 30.0) / 60.0), 0.0, 1.0);
        if ((corner.DistNm >= windowNm) || (angleScale <= 0.01))
        {
            return bearingToSteerDeg;
        }

        double blend = (1.0 - (corner.DistNm / windowNm)) * angleScale;
        double blendedDeg = GeoMath.BlendBearings(bearingToSteerDeg, corner.OutBearingDeg, blend);
        LastPreTurnBlendDeg = GeoMath.SignedBearingDifference(bearingToSteerDeg, blendedDeg);
        return blendedDeg;
    }

    /// <summary>
    /// The corner ahead for the pre-turn blend, with its out-bearing and its distance (nm) from the aircraft: the target node
    /// (<paramref name="distNm"/> away), or with <paramref name="pastSplits"/>, past collinear splits there (each turning at most
    /// <see cref="NearCollinearAngleDeg"/> from the straight before it, starting from <paramref name="segBearingDeg"/>, and straight
    /// on both sides) the first node beyond that turns more, or the last walked leg's start where the walk ends first,
    /// <paramref name="distNm"/> plus the straights walked. The walk stops before an uncleared hold-short bar
    /// (<paramref name="isHoldShortCleared"/>, read as <see cref="ClearedWalkFt"/> reads it): null, as the aircraft stops there and
    /// never turns the corner. Null with no next segment.
    /// </summary>
    private (double OutBearingDeg, double DistNm)? PreTurnCorner(
        double segBearingDeg,
        double distNm,
        bool pastSplits,
        Func<int, bool> isHoldShortCleared
    )
    {
        if (_nextSegmentBearing is not { } nextBearingDeg)
        {
            return null;
        }

        if ((_routeWalkLegs is not { Count: > 0 } legs) || (pastSplits is false))
        {
            return (nextBearingDeg, distNm);
        }

        double inBearingDeg = segBearingDeg;
        double cornerNm = distNm;
        int k = 0;
        while ((k + 1 < legs.Count) && IsCollinearSplitLeg(legs[k], inBearingDeg))
        {
            if (!isHoldShortCleared(legs[k].To.Id))
            {
                return null;
            }

            cornerNm += legs[k].LengthFt / GeoMath.FeetPerNm;
            inBearingDeg = legs[k].BearingDeg;
            k++;
        }

        return (legs[k].BearingDeg, cornerNm);
    }

    /// <summary>
    /// Whether <paramref name="leg"/> is a straight turning at most <see cref="NearCollinearAngleDeg"/> from
    /// <paramref name="inBearingDeg"/>.
    /// </summary>
    private static bool IsCollinearSplitLeg(RouteWalkLeg leg, double inBearingDeg) =>
        (leg.Arc is null) && (GeoMath.AbsBearingDifference(inBearingDeg, leg.BearingDeg) <= NearCollinearAngleDeg);

    /// <summary>
    /// The pure-pursuit steer (deg) on a straight of non-zero length: toward a look-ahead point on the segment line from the
    /// aircraft's foot (<paramref name="foot"/>), the last look-ahead window's steer (<see cref="FinalWindowSteerDeg"/>), and the
    /// chord chain's lead taken off it (<see cref="ChordChainSteerDeg"/>).
    /// </summary>
    private double PurePursuitSteerDeg(PhaseContext ctx, StraightFoot foot, bool isStopTarget, Func<int, bool> isHoldShortCleared)
    {
        double alongNm = foot.AlongNm;
        double crossTrackOffsetFt = foot.CrossTrackOffsetFt;
        double edgeLengthNm = foot.EdgeLengthNm;
        double bearingToSteerDeg;
        // Look-ahead scales with speed AND with the current cross-track
        // offset: re-acquiring a large offset (e.g. the from-rest spot-exit
        // pivot, which finishes ~30 ft off the line) with the short
        // speed-only floor steers too hard at the near point and overshoots
        // the line. Reaching toward a point ~1.5× the offset ahead bounds
        // the re-acquisition steer angle (atan(offset / lookAhead)) and
        // converges asymptotically. No effect once on-line (offset ≈ 0).
        // The clamped-foot offset is kept here, not the line offset: short of
        // the segment's start it only stretches the look-ahead along the same
        // line, and LookAheadCapFt (50 ft) bounds that. Under the ramp the look-ahead
        // rises to at least the ramp lag (RampLagFt), the cap with it.
        double speedFtPerSec = ctx.Aircraft.IndicatedAirspeed * GeoMath.FeetPerNm / 3600.0;
        double lookAheadFt = StraightLookAheadFt(ctx, Math.Max(2.0 * speedFtPerSec * ctx.DeltaSeconds, 1.5 * crossTrackOffsetFt), speedFtPerSec);
        double lookAheadNm = lookAheadFt / GeoMath.FeetPerNm;
        double lookAheadAlongNm = Math.Min(edgeLengthNm, alongNm + lookAheadNm);

        // Look-ahead point = segment start projected forward by
        // lookAheadAlongNm along the segment bearing. Clamping to the
        // target when we'd run past preserves arrival detection semantics;
        // the last look-ahead window's steer is FinalWindowSteerDeg's (the
        // bearing to the target unless physics steers).
        double segBearingDeg = GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
        if (_turnAboutSquareStopLine && isStopTarget && (lookAheadAlongNm >= edgeLengthNm - 1e-9))
        {
            (double pastLat, double pastLon) = GeoMath.ProjectPointRaw(
                new LatLon(_segmentFromLat, _segmentFromLon),
                segBearingDeg,
                alongNm + lookAheadNm
            );
            bearingToSteerDeg = GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(pastLat, pastLon));
        }
        else if (lookAheadAlongNm >= edgeLengthNm - 1e-9)
        {
            bearingToSteerDeg = FinalWindowSteerDeg(ctx, isStopTarget, segBearingDeg, alongNm + lookAheadNm - edgeLengthNm, isHoldShortCleared);
        }
        else
        {
            (double lookLat, double lookLon) = GeoMath.ProjectPointRaw(new LatLon(_segmentFromLat, _segmentFromLon), segBearingDeg, lookAheadAlongNm);
            bearingToSteerDeg = GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(lookLat, lookLon));
        }

        double chainAimFt = ChainAimFt(lookAheadFt, (edgeLengthNm - alongNm) * GeoMath.FeetPerNm, isStopTarget, isHoldShortCleared);
        bearingToSteerDeg = ChordChainSteerDeg(ctx, bearingToSteerDeg, segBearingDeg, alongNm * GeoMath.FeetPerNm, chainAimFt);

        return bearingToSteerDeg;
    }

    /// <summary>
    /// The aircraft's foot on the current straight: <see cref="AlongNm"/> along it, <see cref="CrossTrackOffsetFt"/> off it to the
    /// clamped foot, and the straight's <see cref="EdgeLengthNm"/>.
    /// </summary>
    private readonly record struct StraightFoot(double AlongNm, double CrossTrackOffsetFt, double EdgeLengthNm);

    /// <summary>
    /// Where a straight ends: its arrival threshold (nm), whether a sharp corner is rounded at its tangent point, the tangent
    /// length (nm) the braking curve aims the corner's speed at (zero where the node itself is the aim; on the offset line a
    /// turn about holds, the arrival threshold, where the node turn begins), and whether the straight ends on a lone bend's
    /// arc (<see cref="LoneBendArc"/>), whose entry tangent point the braking curve then aims the bend's speed at.
    /// </summary>
    private readonly record struct StraightArrival(double ThresholdNm, bool SharpCornerAhead, double TangentNm, bool OnLoneBend);

    /// <summary>
    /// The straight's own approach to its to-node: <see cref="DistNm"/> to the node, the corner's <see cref="TangentNm"/> short
    /// of it where the arc begins, and the aircraft's <see cref="LineOffsetFt"/> off the segment line.
    /// </summary>
    private readonly record struct StraightApproach(double DistNm, double TangentNm, double LineOffsetFt);

    /// <summary>
    /// The distances a braking limit is measured over: <see cref="ToEndpointNm"/> to the current node, the rounded corner's
    /// <see cref="TangentNm"/> short of it (zero where the node itself is the aim), and <see cref="LookaheadNm"/>, this tick's
    /// travel. An arc's entry speed (a rounded slow-turn corner, a future slow-turn corner, a painted fillet's profile sample)
    /// is planned from where the aircraft will be after this tick, so it is still on its braking curve when the arc begins;
    /// every other term (a gentle corner's speed, the route-end hand-off, a bar, a connector, a stop) keeps its exact distance.
    /// </summary>
    private readonly record struct BrakingDistances(double ToEndpointNm, double TangentNm, double LookaheadNm)
    {
        /// <summary>
        /// The distance to the current node's speed: to a rounded corner's tangent point, one tick ahead; the node itself
        /// otherwise.
        /// </summary>
        public double NodeNm(double reqSpeed) =>
            ((TangentNm > 0.0) && (reqSpeed > 0.0)) ? Math.Max(0.0, ToEndpointNm - TangentNm - LookaheadNm) : ToEndpointNm;

        /// <summary>The distance to a future constraint <paramref name="pathDist"/> past the node, one tick ahead for an arc's entry speed.</summary>
        public double FutureNm(double pathDist, double reqSpeed, bool isArcEntry) =>
            Math.Max(0.0, ToEndpointNm + pathDist - ((isArcEntry && (reqSpeed > 0.0)) ? LookaheadNm : 0.0));
    }

    /// <summary>The distance (nm) the aircraft covers in one tick at its current ground speed.</summary>
    private static double OneTickTravelNm(PhaseContext ctx) => Math.Max(0.0, ctx.Aircraft.GroundSpeed) / 3600.0 * ctx.DeltaSeconds;

    /// <summary>
    /// The arrival of the straight <paramref name="prim"/>. Tight arrival threshold when any of:
    /// <list type="bullet">
    /// <item>last segment of the route (always stop precisely);</item>
    /// <item>the current target is a stop (<see cref="_currentNodeRequiredSpeed"/> &lt;= 0);</item>
    /// <item>the current target carries a hold-short, cleared or not (a cleared crossing hands off to CrossingRunwayPhase at
    /// the bar, not short of it);</item>
    /// <item>the next segment is an arc — TickBezier writes position directly from curve state at engagement (invariant I2),
    /// so the loose 91 ft threshold would teleport the aircraft up to 91 ft to the arc entry node on the first TickBezier
    /// call; the tight threshold bounds the teleport to &lt;2 ft (imperceptible);</item>
    /// <item>the effective edge (segment start to current TargetLat/Lon) is shorter than 1.5× the loose threshold. This
    /// handles the hold-short override — TaxiingPhase moves the target from the graph to-node to a virtual HS position closer
    /// to the aircraft, which makes the effective edge short even when the underlying segment is long. Without this check,
    /// the loose 91 ft arrival threshold can fire 10-80 ft short of a hold-short stop, leaving the aircraft parked well behind
    /// the painted line.</item>
    /// </list>
    /// <para>
    /// Tangent corner-rounding: when a SHARP turn onto the next (straight) segment is coming up, arrive at the tangent point
    /// T = r·tan(δ/2) before the vertex (r = main-gear radius, δ = corner deflection) instead of at the vertex. The next
    /// segment's entry-alignment slow-turn then anchors at that tangent point, so its main-gear-turn-radius arc is tangent to
    /// BOTH legs and exits ON the outgoing centerline (aligned, no lateral offset) — eliminating the pure-pursuit
    /// re-acquisition that otherwise overshoots ~40° per corner. This is judgmental oversteer / corner-cutting
    /// (aviation-reviewed: T is the tangent length of a simple circular curve, AC 150/5300-13). Skipped when the next segment
    /// is itself an arc (the arc rounds the corner) or the target is a stop / route end / a node carrying a hold-short
    /// (cleared or not), which the aircraft arrives at exactly. T is clamped into the current leg so the arc start can't
    /// precede the segment. The braking curve aims the corner's speed at that tangent point.
    /// </para>
    /// </summary>
    private StraightArrival ResolveStraightArrival(PhaseContext ctx, PathPrimitiveStraight prim, double edgeLengthNm, bool isLastSegment)
    {
        bool shortEdge = edgeLengthNm < NodeArrivalThresholdNm * 1.5;
        bool isStopTarget = _currentNodeRequiredSpeed <= 0.0;
        if (FlownLoneBend(ctx, _loneBendAhead, ahead: true) is { } bend)
        {
            return new StraightArrival(FinalNodeArrivalThresholdNm, SharpCornerAhead: false, bend.TangentFt / GeoMath.FeetPerNm, OnLoneBend: true);
        }

        double cornerTurnDeg = (!_nextSegmentIsArc && _nextSegmentBearing is { } nb) ? GeoMath.AbsBearingDifference(prim.BearingDeg, nb) : 0.0;
        double thresholdNm = StraightArrivalThresholdNm(
            cornerTurnDeg,
            edgeLengthNm,
            MainGearRadiusFt(ctx),
            _cornerRoundingRadiusFt,
            isLastSegment,
            isStopTarget,
            _targetHasHoldShort,
            shortEdge,
            _nextSegmentIsArc,
            _nextSegmentIsShort,
            out bool sharpCornerAhead
        );
        if (sharpCornerAhead && (_turnAboutRollOutOffsetFt > 0.0))
        {
            (double offsetThresholdNm, double offsetTangentNm) = OffsetLineArrival(
                cornerTurnDeg,
                edgeLengthNm,
                _cornerRoundingRadiusFt,
                _turnAboutRollOutOffsetFt
            );
            return new StraightArrival(offsetThresholdNm, SharpCornerAhead: true, TangentNm: offsetTangentNm, OnLoneBend: false);
        }

        if (isStopTarget && PlansStopsOnSubTicks)
        {
            thresholdNm = SubTickStopArrivalThresholdNm(ctx);
        }

        double tangentNm = sharpCornerAhead ? Math.Min(RoundedCornerTangentNm(_cornerRoundingRadiusFt, cornerTurnDeg), thresholdNm) : 0.0;
        return new StraightArrival(thresholdNm, sharpCornerAhead, tangentNm, OnLoneBend: false);
    }

    /// <summary>
    /// The target speed (kts) on a straight <see cref="StraightApproach.DistNm"/> short of its to-node: the braking-curve target
    /// (<see cref="ComputeTargetSpeed"/>, the corner's speed aimed at its tangent point), held to <see cref="ReacquireSpeedKts"/>
    /// while the establish-straight gate is armed (<see cref="_reacquireArmed"/>) and <see cref="StraightApproach.LineOffsetFt"/>
    /// puts the aircraft more than <see cref="ReacquireOffsetFt"/> off the segment line (within it the gate disarms), and
    /// capped so one step covers no more than 80 % of the remaining distance where the aircraft must arrive at the node
    /// precisely.
    /// </summary>
    private double StraightTargetSpeed(PhaseContext ctx, StraightApproach approach, bool isLastSegment, Func<int, bool> isHoldShortCleared)
    {
        double distNm = approach.DistNm;
        double lineOffsetFt = approach.LineOffsetFt;
        double targetSpeed = ComputeTargetSpeed(ctx, distNm, approach.TangentNm, isHoldShortCleared);

        // Establish-straight gate (Boeing FCTM "roll straight, then add thrust"):
        // armed only after a pivot, a sharp corner
        // or a start from rest (ReacquireGateArms); while displaced off the segment
        // centerline, hold a slow re-acquire speed instead of accelerating. The
        // from-rest spot-exit pivot has no incoming leg to round tangent and so
        // finishes off the outgoing centerline. A straight entered at speed through
        // a gentle node (a chord-chain curve, an early arrival at a gentle bend)
        // or off a rollout is steered back at taxi speed (AC 150/5300-13B ch.1;
        // AIM 4-3-21). The offset is measured from the segment's unclamped line,
        // not the clamped foot. Back within ReacquireOffsetFt the gate disarms (TickStraight).
        if (_reacquireArmed)
        {
            targetSpeed = Math.Min(targetSpeed, ReacquireSpeedKts);
        }

        bool isStopTarget = _currentNodeRequiredSpeed <= 0.0;

        // Safety backstop: cap target speed so the aircraft cannot cover more
        // than ~80% of the remaining distance in a single tick. It applies only
        // where the aircraft must arrive at the node PRECISELY rather than merely
        // pass it:
        //   - a stop target (the hold-short bar it has to come to rest on),
        //   - the last segment of the route (same),
        //   - an arc entry — TickBezier writes position from curve state at
        //     engagement (invariant I2), so arriving late here teleports the
        //     aircraft up to the arrival threshold onto the arc's start point.
        // A pass-through node on a straight polyline needs none of that:
        // TickStraight's advance-on-pass rule retires the segment as soon as the
        // along-track projection passes the node, and the overshoot watchdog
        // backstops the rest. Applying it there instead ratchets the speed down
        // a chord chain — every chord of the SFO 28R taxiway-T exit is short
        // enough to arrive on the tight 1.8 ft threshold, so the cap (~1.9 kt per
        // remaining foot at Δt = 0.25 s) slashed the target over the last ~16 ft
        // of each one, and physics could not recover the loss at the 1.0 kt/s
        // taxi accel rate before the next node (SKW3398: 37 kt down to 17, 39 s
        // of runway occupancy over 1,242 ft).
        if (ctx.DeltaSeconds > 0 && distNm > 0 && (isStopTarget || isLastSegment || _nextSegmentIsArc))
        {
            double maxSpeedForDist = distNm * 0.8 / ctx.DeltaSeconds * 3600.0;
            targetSpeed = Math.Min(targetSpeed, maxSpeedForDist);
        }

        return targetSpeed;
    }

    /// <summary>
    /// Play a fillet's true cubic Bézier by arc-length. Each tick advances the curve parameter by
    /// Δt = ds / |B'(t)| (ds = v·dt) and writes position + tangent heading directly from the curve
    /// (invariant I2). Because the curve's endpoints are the segment's graph nodes, playback ends
    /// exactly on the to-node — there is no circle-approximation undershoot, so the next segment
    /// starts on-centerline rather than tripping the re-acquire speed gate.
    /// </summary>
    private NavigatorResult TickBezier(PhaseContext ctx, PathPrimitiveBezier prim, Func<int, bool> isHoldShortCleared)
    {
        ResetDiagCaps();
        LatLon positionBefore = ctx.Aircraft.Position;

        // First tick of this primitive: resolve where along the curve the aircraft stands and capture the
        // entry offset from its live position — after the physics step the install could not see.
        bool entryTick = _arcEntryPending;
        if (_arcEntryPending)
        {
            ResumeBezierFromPosition(ctx, prim);
            _arcEntryPending = false;
        }

        // Speed floor (I7: no pivot-in-place). If effectively stopped, hold the current tangent
        // and target speed and bail — physics re-accelerates before the curve can advance.
        double vKts = ctx.Aircraft.IndicatedAirspeed;
        if (vKts < ArcSpeedFloorKts)
        {
            double tang = prim.Curve.TangentBearing(_bezierT);
            ctx.Targets.TargetTrueHeading = new TrueHeading(tang);
            PublishSpeed(ctx, ComputeTargetSpeed(ctx, BezierRemainingNm(prim), 0.0, isHoldShortCleared));
            return NavigatorResult.Navigating;
        }

        // Advance arc-length ds = v·dt: down the lead-in first (a shortfall the aircraft has still to drive),
        // then along the curve, stepping the parameter by ds / |B'(t)|.
        double vFtPerSec = vKts * GeoMath.FeetPerNm / 3600.0;
        double dsFt = vFtPerSec * ctx.DeltaSeconds;
        AdvanceBezier(prim, dsFt);
        _arcEntryTravelledFt += dsFt;

        // Write position + heading directly from the playback state (invariant I2), plus what is left of the
        // entry offset — the aircraft converges onto the painted curve over ArcEntryBlendFt of travel
        // instead of being written onto it in one sub-tick.
        (double lat, double lon, double tangentDeg) = BezierPlaybackPose(prim);
        double entryBlend = ArcEntryBlendFactor(_arcEntryTravelledFt);
        ctx.Aircraft.Position = new LatLon(lat + (_arcEntryOffsetLatDeg * entryBlend), lon + (_arcEntryOffsetLonDeg * entryBlend));
        double headingBeforeDeg = ctx.Aircraft.TrueHeading.Degrees;
        ctx.Aircraft.TrueHeading = new TrueHeading(tangentDeg);
        double remainingNm = BezierRemainingNm(prim);
        double remainingArcSeconds = (_bezierT >= 1.0 - 1e-9) ? 0.0 : (remainingNm * GeoMath.FeetPerNm / vFtPerSec);
        RecordClosedFormYawRate(ctx, headingBeforeDeg, entryTick, remainingArcSeconds);
        CheckNoTeleport(ctx.Aircraft.Callsign, positionBefore, ctx.Aircraft.Position, dsFt, prim.Kind);

        // Mirror into targets so physics does not fight the closed-form state.
        ctx.Targets.TargetTrueHeading = new TrueHeading(tangentDeg);
        double targetSpeed = ComputeTargetSpeed(ctx, remainingNm, 0.0, isHoldShortCleared);
        PublishSpeed(ctx, targetSpeed);

        double distToNode = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
        PrevDistToTarget = distToNode;
        UpdateDiag(ctx, distToNode, tangentDeg, targetSpeed, onArc: true);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] TickBezier cs={Callsign} seg→{Target} pos=({Lat:F6},{Lon:F6}) tan={Tan:F1} t={T:F3} "
                    + "ds={Ds:F2}ft v={V:F1}kt traveledFt={Trav:F1} distFt={Dist:F1}",
                ctx.Aircraft.Callsign,
                TargetNodeId,
                ctx.Aircraft.Position.Lat,
                ctx.Aircraft.Position.Lon,
                tangentDeg,
                _bezierT,
                dsFt,
                vKts,
                _bezierTraveledFt,
                distToNode * GeoMath.FeetPerNm
            );
        }

        if (_bezierT >= 1.0 - 1e-9)
        {
            if (_nextSegmentBearing is { } nextBrg)
            {
                double maxTurnArc = GroundYawRateNow(ctx) * ctx.DeltaSeconds;
                Nudge(ctx, nextBrg, maxTurnArc);
            }
            PrevDistToTarget = double.MaxValue;
            return NavigatorResult.ArrivedAtNode;
        }

        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// Spend one sub-tick's <paramref name="dsFt"/> of travel on the primitive: the lead-in comes first (the
    /// aircraft is still rolling up to the curve's start point), and whatever is left of the step advances the
    /// curve parameter, so no distance is created or lost at the hand-over.
    /// </summary>
    private void AdvanceBezier(PathPrimitiveBezier prim, double dsFt)
    {
        double remainingFt = dsFt;
        if (_bezierLeadInRemainingFt > 0.0)
        {
            double consumedFt = Math.Min(remainingFt, _bezierLeadInRemainingFt);
            _bezierLeadInRemainingFt -= consumedFt;
            remainingFt -= consumedFt;
            if (_bezierLeadInRemainingFt > 0.0)
            {
                return;
            }

            _bezierLeadInRemainingFt = 0.0;
        }

        double paramSpeedFt = prim.Curve.DerivativeMagnitudeFt(_bezierT);
        _bezierT = paramSpeedFt > 1e-6 ? Math.Min(1.0, _bezierT + (remainingFt / paramSpeedFt)) : 1.0;
        _bezierTraveledFt += remainingFt;
    }

    /// <summary>
    /// Where the Bézier playback currently sits, before the entry offset is added: on the lead-in, back along
    /// the entry tangent from the curve's start point; otherwise on the curve itself.
    /// </summary>
    private (double Lat, double Lon, double TangentDeg) BezierPlaybackPose(PathPrimitiveBezier prim)
    {
        if (_bezierLeadInRemainingFt <= 0.0)
        {
            (double curveLat, double curveLon) = prim.Curve.Evaluate(_bezierT);
            return (curveLat, curveLon, prim.Curve.TangentBearing(_bezierT));
        }

        double entryTangentDeg = prim.Curve.TangentBearing(0.0);
        LatLon lead = GeoMath.ProjectPoint(
            new LatLon(prim.Curve.P0Lat, prim.Curve.P0Lon),
            new TrueHeading((entryTangentDeg + 180.0) % 360.0),
            _bezierLeadInRemainingFt / GeoMath.FeetPerNm
        );
        return (lead.Lat, lead.Lon, entryTangentDeg);
    }

    /// <summary>
    /// Remaining distance (nm) to the end of the current Bézier, for the braking-curve distance-to-endpoint:
    /// the lead-in still to be driven plus the arc length still to be played.
    /// </summary>
    private double BezierRemainingNm(PathPrimitiveBezier prim) =>
        (Math.Max(0.0, prim.LengthFt - _bezierTraveledFt) + _bezierLeadInRemainingFt) / GeoMath.FeetPerNm;

    private double CurrentSlowTurnTangentDeg(PathPrimitiveSlowTurn prim)
    {
        double tangent = prim.RightTurn ? _arcBearingFromCenterDeg + 90.0 : _arcBearingFromCenterDeg - 90.0;
        return ((tangent % 360.0) + 360.0) % 360.0;
    }

    private NavigatorResult TickSlowTurn(PhaseContext ctx, PathPrimitiveSlowTurn prim)
    {
        ResetDiagCaps();
        LatLon positionBefore = ctx.Aircraft.Position;

        // First tick of this primitive: capture the entry offset from the live position (see TickBezier).
        bool entryTick = _arcEntryPending;
        if (_arcEntryPending)
        {
            CaptureSlowTurnEntry(ctx, prim);
            _arcEntryPending = false;
        }

        // I7 speed floor — aircraft must be moving forward before the arc can advance.
        // Target speed is held at the primitive's cap so physics re-accelerates us.
        double vKts = ctx.Aircraft.IndicatedAirspeed;
        double cappedTarget = ClampBySpeedLimit(ctx, prim.MaxSpeedKts);
        if (vKts < ArcSpeedFloorKts)
        {
            double currentTangent = CurrentSlowTurnTangentDeg(prim);
            ctx.Targets.TargetTrueHeading = new TrueHeading(currentTangent);
            PublishSpeed(ctx, prim.MaxSpeedKts);
            return NavigatorResult.Navigating;
        }

        // Advance the arc by ds = v·dt, clamped to remaining sweep.
        double vFtPerSec = vKts * GeoMath.FeetPerNm / 3600.0;
        double dsFt = vFtPerSec * ctx.DeltaSeconds;
        double dAngleRad = dsFt / prim.RadiusFt;
        double dAngleDeg = dAngleRad * (180.0 / Math.PI);
        dAngleDeg = Math.Min(dAngleDeg, _arcRemainingSweepDeg);

        double signed = prim.RightTurn ? +dAngleDeg : -dAngleDeg;
        _arcBearingFromCenterDeg = (((_arcBearingFromCenterDeg + signed) % 360.0) + 360.0) % 360.0;
        _arcRemainingSweepDeg = Math.Max(0.0, _arcRemainingSweepDeg - dAngleDeg);

        // Write position + heading directly from playback state (invariant I2), plus what is left of the
        // entry offset (zero for an arc built from the aircraft's own pose, which is the common case).
        (double lat, double lon) = GeoMath.ProjectPoint(
            new LatLon(prim.CenterLat, prim.CenterLon),
            new TrueHeading(_arcBearingFromCenterDeg),
            prim.RadiusNm
        );
        _arcEntryTravelledFt += dAngleDeg * (Math.PI / 180.0) * prim.RadiusFt;
        double entryBlend = ArcEntryBlendFactor(_arcEntryTravelledFt);
        double tangentDeg = CurrentSlowTurnTangentDeg(prim);
        ctx.Aircraft.Position = new LatLon(lat + (_arcEntryOffsetLatDeg * entryBlend), lon + (_arcEntryOffsetLonDeg * entryBlend));
        double headingBeforeDeg = ctx.Aircraft.TrueHeading.Degrees;
        ctx.Aircraft.TrueHeading = new TrueHeading(tangentDeg);
        double remainingArcSeconds = _arcRemainingSweepDeg * (Math.PI / 180.0) * prim.RadiusFt / vFtPerSec;
        RecordClosedFormYawRate(ctx, headingBeforeDeg, entryTick, remainingArcSeconds);
        CheckNoTeleport(ctx.Aircraft.Callsign, positionBefore, ctx.Aircraft.Position, dsFt, prim.Kind);

        // Speed policy: cap to the primitive's own MaxSpeedKts — no
        // ComputeTargetSpeed braking-curve logic because SlowTurn primitives
        // don't participate in the multi-segment speed constraint system.
        ctx.Targets.TargetTrueHeading = new TrueHeading(tangentDeg);
        PublishSpeed(ctx, prim.MaxSpeedKts);

        double distToNode = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
        PrevDistToTarget = distToNode;
        UpdateDiag(ctx, distToNode, tangentDeg, cappedTarget, onArc: true);

        if (_arcRemainingSweepDeg <= 0.01)
        {
            // A turn-about jog hands straight on to its reversal, which starts on the jog's own exit tangent, so no nudge
            // plays between them. A completing turn-about reversal re-acquires the next bearing at the yaw its own tight
            // radius gives (ω·r on that radius); every other slow turn keeps the comfortable main-gear rate. A reversal whose
            // straight holds its roll-out bearing to abeam the node takes no nudge: that bearing is the one it keeps. Nor does
            // the node turn laid from that offset line: it exits on the outgoing centreline, which the nudge would turn it off.
            if (TakesEndOfArcNudge() && (_nextSegmentBearing is { } nextBrg))
            {
                NudgeAtSlowTurnEnd(ctx, prim, nextBrg);
            }
            _turnAboutReversalPlaying = false;
            PrevDistToTarget = double.MaxValue;
            return NavigatorResult.ArrivedAtNode;
        }

        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// Whether a completing slow turn takes the end-of-arc nudge toward the next segment's bearing: not a turn-about jog
    /// handing on to its reversal, not a reversal whose straight holds its roll-out bearing, not the node turn laid from
    /// that offset line.
    /// </summary>
    private bool TakesEndOfArcNudge() => (_pendingTurnAboutArc is null) && !_turnAboutRollsOutAlongEdge && (_turnAboutRollOutOffsetFt <= 0.0);

    /// <summary>
    /// Publishes the speed plan of the segment just set up, without steering or moving: the braking-curve target to the current
    /// straight's to-node or along the current arc's remaining length. A phase that sets up the next segment on an arrival calls
    /// it so physics flies that sub-tick on the new segment's plan rather than on the plan the arrival sub-tick left behind.
    /// A straight publishes what <see cref="TickStraight"/> would (<see cref="StraightTargetSpeed"/>), a slow turn its own
    /// <see cref="PathPrimitiveSlowTurn.MaxSpeedKts"/> as <see cref="TickSlowTurn"/> does. Does nothing while a turn-about
    /// hold or brake is playing, which publishes its own speed.
    /// </summary>
    public void PublishSegmentSpeed(PhaseContext ctx, bool isLastSegment, Func<int, bool> isHoldShortCleared)
    {
        if ((_turnAboutHold is not null) || (_turnAboutBrake is not null))
        {
            return;
        }

        switch (_currentPrimitive)
        {
            case PathPrimitiveBezier bezier:
                PublishSpeed(ctx, ComputeTargetSpeed(ctx, BezierRemainingNm(bezier), 0.0, isHoldShortCleared));
                break;
            case PathPrimitiveStraight straight:
                double distNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
                double edgeLengthNm = GeoMath.DistanceNm(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
                double lineOffsetFt = OffsetFromSegmentLineFt(ctx.Aircraft.Position, edgeLengthNm);
                double tangentNm = ResolveStraightArrival(ctx, straight, edgeLengthNm, isLastSegment).TangentNm;
                PublishSpeed(ctx, StraightTargetSpeed(ctx, new StraightApproach(distNm, tangentNm, lineOffsetFt), isLastSegment, isHoldShortCleared));
                break;
            case PathPrimitiveSlowTurn slowTurn:
                PublishSpeed(ctx, slowTurn.MaxSpeedKts);
                break;
        }
    }

    /// <summary>
    /// The target speed (kts) <paramref name="distToEndpointNm"/> short of the current endpoint, the corner's speed aimed
    /// <paramref name="tangentNm"/> short of it (zero where the node itself is the aim), every braking limit planned one tick
    /// ahead (<see cref="BrakingDistances"/>).
    /// </summary>
    private double ComputeTargetSpeed(PhaseContext ctx, double distToEndpointNm, double tangentNm, Func<int, bool> isHoldShortCleared)
    {
        double decelRate = DecelRateKts ?? CategoryPerformance.TaxiDecelRate(ctx.Category);
        bool stopCurveBinds = false;
        var distances = new BrakingDistances(distToEndpointNm, tangentNm, OneTickTravelNm(ctx));
        double brakingLimit = SlowdownDecelRateKts is { } slowdownRate
            ? SplitRateBrakingLimit(
                distances,
                isHoldShortCleared,
                (decelRate, slowdownRate),
                PlansStopsOnSubTicks ? ctx.DeltaSeconds : null,
                out stopCurveBinds
            )
            : SingleRateBrakingLimit(distances, isHoldShortCleared, decelRate, PlansStopsOnSubTicks ? ctx.DeltaSeconds : null);
        decelRate = SlowdownDecelRateKts ?? decelRate;

        // Quadratic scaling by heading error so the aircraft slows during
        // large re-alignments. On a Bézier this is ~1 (we write the exact
        // tangent heading each tick) so it is a no-op.
        double bearingDeg = HeadingScaleBearingDeg(ctx);
        double angleDiff = ctx.Aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearingDeg));
        double speedFraction = HeadingSpeedFraction(angleDiff);

        double headingCap = MaxSpeedKts * speedFraction;
        double target = Math.Min(headingCap, brakingLimit);

        // Short-connector transit: hold a steady low speed across a short straight bracketed by two fillet
        // corner arcs (a lane change like SFO A→F1→B) instead of accelerating up to the braking-curve ceiling
        // on the connector and slamming back down for the next turn — a real crew flows through as one
        // continuous low-speed maneuver (issue #236; aviation-reviewed).
        double connectorCap = _onShortConnector ? _connectorFlowSpeedKts : double.MaxValue;
        target = Math.Min(target, connectorCap);

        // Cap on the current corner arc: the local cornering speed ahead along the curve on the braking curve.
        double arcCap = BezierArcCapKts(decelRate);
        target = Math.Min(target, arcCap);

        // The stop rate is published only while the stop's curve is what sets the target.
        _stopCurveBinds = stopCurveBinds && (brakingLimit <= target);

        _diagBrakingLimitKts = brakingLimit;
        _diagArcCapKts = arcCap;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            LogSpeedCaps(ctx, distToEndpointNm, target, headingCap, angleDiff, speedFraction, brakingLimit, connectorCap, arcCap);
        }

        return target;
    }

    /// <summary>
    /// The bearing (deg) the heading-error speed scaling measures the nose against: a Bézier's tangent, a flown lone bend's
    /// path tangent at the aircraft's foot (<see cref="LoneBendTangentDeg"/>), otherwise the bearing to the target node.
    /// </summary>
    private double HeadingScaleBearingDeg(PhaseContext ctx)
    {
        if (_currentPrimitive is PathPrimitiveBezier bezPrim)
        {
            return bezPrim.Curve.TangentBearing(_bezierT);
        }

        return LoneBendTangentDeg(ctx) ?? GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
    }

    /// <summary>
    /// The path tangent (deg) at the aircraft's foot on a lone bend whose arc is flown this tick and whose arc the foot has
    /// reached and not passed (<see cref="LoneBendArc.TangentDegAt"/>); null otherwise. The bend behind comes first, until the
    /// foot passes its exit tangent point, then the bend ahead (the order <see cref="LoneBendSteerDeg"/> steers in). On the arc
    /// the target node swings abeam, so the bearing to it is no measure of the nose's error.
    /// </summary>
    private double? LoneBendTangentDeg(PhaseContext ctx)
    {
        if (_currentPrimitive is not PathPrimitiveStraight)
        {
            return null;
        }

        LatLon position = ctx.Aircraft.Position;
        return ArcTangentDegAt(FlownLoneBend(ctx, _loneBendBehind, ahead: false), position)
            ?? ArcTangentDegAt(FlownLoneBend(ctx, _loneBendAhead, ahead: true), position);
    }

    /// <summary>The path tangent (deg) of <paramref name="bend"/> at the foot of <paramref name="position"/> while that foot is on its arc.</summary>
    private static double? ArcTangentDegAt(LoneBendArc? bend, LatLon position) =>
        (bend is { } arc) && (arc.FootFt(position) is var footFt and >= 0.0) && (footFt <= arc.ArcFt) ? arc.TangentDegAt(footFt) : null;

    /// <summary>
    /// The fraction of <see cref="MaxSpeedKts"/> the heading-error speed scaling allows with the nose
    /// <paramref name="headingErrorDeg"/> off the bearing it measures against: 1 - (error / 90)², never below 3 %.
    /// </summary>
    internal static double HeadingSpeedFraction(double headingErrorDeg)
    {
        double normalized = Math.Clamp(headingErrorDeg / 90.0, 0.0, 1.0);
        return Math.Max(0.03, 1.0 - (normalized * normalized));
    }

    /// <summary>
    /// The braking-curve ceiling (kts) at <paramref name="decelRate"/> to the current node's required speed and every future
    /// constraint, which <see cref="BuildSpeedConstraints"/> back-propagated at the same rate. With
    /// <paramref name="subTickSeconds"/> set, each stop's curve is the sub-ticked one (<see cref="PlansStopsOnSubTicks"/>).
    /// </summary>
    private double SingleRateBrakingLimit(BrakingDistances distances, Func<int, bool> isHoldShortCleared, double decelRate, double? subTickSeconds)
    {
        double brakingLimit = CurveKts(_currentNodeRequiredSpeed, distances.NodeNm(_currentNodeRequiredSpeed), decelRate, subTickSeconds);

        foreach ((double pathDist, double reqSpeed, int nodeId, bool isBarStop, bool isArcEntry) in _speedConstraints)
        {
            if (isBarStop && isHoldShortCleared(nodeId))
            {
                continue;
            }
            double totalDist = distances.FutureNm(pathDist, reqSpeed, isArcEntry);
            double limit = CurveKts(reqSpeed, totalDist, decelRate, subTickSeconds);
            brakingLimit = Math.Min(brakingLimit, limit);
        }

        return brakingLimit;
    }

    /// <summary>
    /// The braking-curve speed (kts) <paramref name="distNm"/> before a point to be reached at <paramref name="reqSpeed"/>, at
    /// <paramref name="decelRate"/>: the continuous √(v² + 2ad), or, for a stop with <paramref name="subTickSeconds"/> set,
    /// the speed whose sub-ticked stop v²/2a + v·dt/2 is <paramref name="distNm"/> (<see cref="PlansStopsOnSubTicks"/>).
    /// </summary>
    internal static double CurveKts(double reqSpeed, double distNm, double decelRate, double? subTickSeconds)
    {
        if ((reqSpeed > 0.0) || (subTickSeconds is not { } dt))
        {
            return Math.Sqrt(reqSpeed * reqSpeed + 2.0 * decelRate * distNm * 3600.0);
        }

        double distKtSec = Math.Max(0.0, distNm) * 3600.0;
        double brakePerSubTick = decelRate * dt;
        return (-brakePerSubTick + Math.Sqrt((brakePerSubTick * brakePerSubTick) + (8.0 * decelRate * distKtSec))) / 2.0;
    }

    /// <summary>
    /// The braking-curve ceiling (kts) with <see cref="SlowdownDecelRateKts"/> set: each stop (a zero required speed) on its own
    /// curve at <paramref name="rates"/>' stop rate and each slowdown on its own curve at its slowdown rate.
    /// <see cref="BuildSpeedConstraints"/> skips its back-propagation in this mode, so every constraint keeps its own speed and
    /// the minimum over the individual curves is the plan. With <paramref name="subTickSeconds"/> set, each stop's curve is the
    /// sub-ticked one (<see cref="PlansStopsOnSubTicks"/>); the slowdowns keep the continuous curve.
    /// <paramref name="stopBinds"/> says whether a stop's curve set it.
    /// </summary>
    private double SplitRateBrakingLimit(
        BrakingDistances distances,
        Func<int, bool> isHoldShortCleared,
        (double Stop, double Slowdown) rates,
        double? subTickSeconds,
        out bool stopBinds
    )
    {
        double ConstraintCurveKts(double reqSpeed, double distNm) =>
            reqSpeed == 0
                ? CurveKts(0.0, Math.Max(0.0, distNm), rates.Stop, subTickSeconds)
                : CurveKts(reqSpeed, Math.Max(0.0, distNm), rates.Slowdown, null);

        double brakingLimit = ConstraintCurveKts(_currentNodeRequiredSpeed, distances.NodeNm(_currentNodeRequiredSpeed));
        stopBinds = _currentNodeRequiredSpeed <= 0.0;

        foreach ((double pathDist, double reqSpeed, int nodeId, bool isBarStop, bool isArcEntry) in _speedConstraints)
        {
            if (isBarStop && isHoldShortCleared(nodeId))
            {
                continue;
            }

            double limit = ConstraintCurveKts(reqSpeed, distances.FutureNm(pathDist, reqSpeed, isArcEntry));
            if (limit < brakingLimit)
            {
                brakingLimit = limit;
                stopBinds = reqSpeed == 0;
            }
        }

        return brakingLimit;
    }

    /// <summary>
    /// Per-tick speed-cap attribution: the target the navigator published and each of the four ceilings that
    /// could have produced it — the heading-error scaling of <see cref="MaxSpeedKts"/>, the back-propagated
    /// braking curve, the short-connector flow speed, and the current fillet arc's profile. <c>bind</c> names
    /// the one that won. Note that <see cref="TickStraight"/> clamps this target again afterwards (the
    /// re-acquire speed and the one-tick overshoot backstop), so its own <c>tgt</c> is the number that reaches
    /// <see cref="FlightPhysics"/>.
    /// </summary>
    private void LogSpeedCaps(
        PhaseContext ctx,
        double distToEndpointNm,
        double target,
        double headingCap,
        double angleDiff,
        double speedFraction,
        double brakingLimit,
        double connectorCap,
        double arcCap
    )
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] {Callsign} t={Elapsed:F2}: node={Node} dist={DistFt:F0}ft target={Target:F1} bind={Bind} "
                    + "heading={HeadingCap:F1} (max={Max:F1} err={AngleDiff:F0}deg frac={Frac:F2}) "
                    + "braking={Braking:F1} (nodeReq={NodeReq:F1}) connector={Connector} arc={Arc}",
                ctx.Aircraft.Callsign,
                ctx.ScenarioElapsedSeconds,
                TargetNodeId,
                distToEndpointNm * GeoMath.FeetPerNm,
                target,
                BindingCapName(headingCap, brakingLimit, connectorCap, arcCap),
                headingCap,
                MaxSpeedKts,
                angleDiff,
                speedFraction,
                brakingLimit,
                _currentNodeRequiredSpeed,
                CapText(connectorCap),
                CapText(arcCap)
            );
        }
    }

    /// <summary>A speed ceiling for the per-tick diagnostic, or <c>none</c> when that ceiling is not in play this tick.</summary>
    private static string CapText(double kts) => kts >= 1e6 ? "none" : kts.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Which of the four per-tick speed ceilings produced the target this tick — the heading-error scaling of
    /// <see cref="MaxSpeedKts"/>, the back-propagated braking curve, the short-connector flow speed, or the
    /// current fillet arc's profile. Diagnostic only; ties resolve in that order.
    /// </summary>
    private static string BindingCapName(double headingCap, double brakingLimit, double connectorCap, double arcCap)
    {
        double min = Math.Min(Math.Min(headingCap, brakingLimit), Math.Min(connectorCap, arcCap));
        return min >= headingCap ? "heading"
            : min >= brakingLimit ? "braking"
            : min >= connectorCap ? "connector"
            : "arc";
    }

    /// <summary>
    /// The tightest of the braking curves onto the arc's remaining samples: each sample's local cornering
    /// speed, reachable from the aircraft's arc-length position at <paramref name="decelRateKtsPerSec"/>.
    /// The sample just behind the aircraft is included so the cap between two samples is the local one.
    /// </summary>
    private static double ArcProfileLimitKts(IReadOnlyList<GroundArc.SpeedSample> profile, double traveledFt, double decelRateKtsPerSec)
    {
        int first = 0;
        while (first + 1 < profile.Count && profile[first + 1].LengthFt <= traveledFt)
        {
            first++;
        }

        double limit = double.MaxValue;
        for (int i = first; i < profile.Count; i++)
        {
            double aheadNm = Math.Max(0.0, profile[i].LengthFt - traveledFt) / GeoMath.FeetPerNm;
            double reachKts = Math.Sqrt((profile[i].SpeedKts * profile[i].SpeedKts) + (2.0 * decelRateKtsPerSec * aheadNm * 3600.0));
            limit = Math.Min(limit, reachKts);
        }

        return limit;
    }

    /// <summary>
    /// The arc's <see cref="GroundArc.SpeedProfile"/> measured from the segment's from-node: the stored
    /// profile runs from <c>Nodes[0]</c>, so a reversed traversal mirrors it.
    /// </summary>
    private static IReadOnlyList<GroundArc.SpeedSample> OrientedProfile(GroundArc arc, DirectionalEdge edge, AircraftCategory category)
    {
        IReadOnlyList<GroundArc.SpeedSample> stored = arc.SpeedProfile(category);
        if (edge.FromNodeId == arc.Nodes[0].Id)
        {
            return stored;
        }

        double totalFt = stored[^1].LengthFt;
        var reversed = new GroundArc.SpeedSample[stored.Count];
        for (int i = 0; i < stored.Count; i++)
        {
            GroundArc.SpeedSample mirror = stored[stored.Count - 1 - i];
            reversed[i] = new GroundArc.SpeedSample(totalFt - mirror.LengthFt, mirror.SpeedKts);
        }

        return reversed;
    }

    /// <summary>
    /// Detect a <em>short connector</em>: the current straight segment sits in a straight run bracketed on
    /// both ends by a turn (a fillet <see cref="GroundArc"/> or a &gt; <see cref="ConnectorCornerThresholdDeg"/>
    /// heading change between straights) whose total length is at most <see cref="ShortConnectorMaxLenFt"/> —
    /// a lane change across parallel taxiways via a short cross taxiway (SFO A→F1→B). Sets
    /// <see cref="_onShortConnector"/> and <see cref="_connectorFlowSpeedKts"/> (the higher of the two
    /// bracketing corners' comfortable speeds) so the aircraft flows through at a steady low speed rather than
    /// accelerating on the short straight and braking back down for the next turn (issue #236).
    ///
    /// <para>
    /// Only straight segments qualify — an arc already self-caps via its own max-safe-speed. The cap is
    /// self-limiting: a gentle bracketing turn yields a high (no-op) flow speed, so the length window alone
    /// never slows a run; only genuinely sharp corners (the ~90° lane-change turns) pull the cap down. Both
    /// ends must be a turn, so a single corner or a from-rest spot-exit pivot (one turn, then a long straight)
    /// is unaffected. Direction-agnostic — an S-turn (lane change) and a compounding turn both benefit.
    /// Recomputed each call, so it round-trips through a snapshot for free.
    /// </para>
    /// </summary>
    private void DetectShortConnector(TaxiRoute route, PhaseContext ctx, TaxiRouteSegment seg)
    {
        _onShortConnector = false;
        _connectorFlowSpeedKts = double.MaxValue;

        if (seg.Edge.Edge is GroundArc)
        {
            return;
        }

        double runFt = seg.Edge.DistanceNm * GeoMath.FeetPerNm;

        double? behindSpeed = FindBracketingCornerSpeed(route, ctx, route.CurrentSegmentIndex, dir: -1, ref runFt);
        if (behindSpeed is null)
        {
            return;
        }

        double? aheadSpeed = FindBracketingCornerSpeed(route, ctx, route.CurrentSegmentIndex, dir: +1, ref runFt);
        if (aheadSpeed is null)
        {
            return;
        }

        _onShortConnector = true;
        _connectorFlowSpeedKts = Math.Max(behindSpeed.Value, aheadSpeed.Value);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[Nav] short-connector transit seg={SegIdx}/{Total} runFt={Run:F0} flowKts={Flow:F1}",
                route.CurrentSegmentIndex,
                route.Segments.Count,
                runFt,
                _connectorFlowSpeedKts
            );
        }
    }

    /// <summary>
    /// Walk from <paramref name="idx"/> in direction <paramref name="dir"/> (-1 behind, +1 ahead) over
    /// straight continuation segments, adding their length to <paramref name="runFt"/>, until the bracketing
    /// turn: a <see cref="GroundArc"/> neighbor (→ its <see cref="GroundArc.MaxSafeSpeedKts"/>) or a
    /// &gt; <see cref="ConnectorCornerThresholdDeg"/> heading change at the intervening node
    /// (→ <see cref="CategoryPerformance.CornerSpeedForAngle"/>). Returns that corner's comfortable speed, or
    /// null when the run runs off the route (no bracketing turn) or exceeds <see cref="ShortConnectorMaxLenFt"/>.
    /// </summary>
    private static double? FindBracketingCornerSpeed(TaxiRoute route, PhaseContext ctx, int idx, int dir, ref double runFt)
    {
        int i = idx;
        while (true)
        {
            // The run is already longer than a connector, so whatever brackets it no longer matters: a genuine straight
            // segment exists and the normal accelerate-then-brake profile is correct. This has to be tested BEFORE the
            // bracket lookups below, each of which returns a corner speed directly — testing only after extending the
            // run let a single long segment bracketed by two corners escape the window entirely, pinning the whole leg
            // at cornering speed.
            if (runFt > ShortConnectorMaxLenFt)
            {
                return null;
            }

            int next = i + dir;
            if (next < 0 || next >= route.Segments.Count)
            {
                return null;
            }

            TaxiRouteSegment neighbor = route.Segments[next];
            if (neighbor.Edge.Edge is GroundArc arc)
            {
                return arc.MaxSafeSpeedKts(ctx.Category);
            }

            // Turn angle at the node between segment i and its neighbor. SingleCornerTurnAngle(route, k) reads
            // the turn at the node ending segment k, so index by the lower of the two segments.
            double turn = SingleCornerTurnAngle(route, dir < 0 ? next : i);
            if (turn > ConnectorCornerThresholdDeg)
            {
                // A sharp corner (over the entry-alignment threshold) is rounded by a main-gear-turn-radius
                // slow-turn at ~TurnRateLimitedSpeedKts (3.10 kt for a jet's 25 ft radius), well below the angle-only comfort
                // cap; a gentler one is taken at the angle comfort speed. Use the actual traversal speed so
                // the whole connector holds one steady low speed rather than surging between the turns.
                return turn > EntryAlignmentThresholdDeg
                    ? CategoryPerformance.TurnRateLimitedSpeedKts(ctx.Category, MainGearRadiusFt(ctx))
                    : CategoryPerformance.CornerSpeedForAngle(ctx.Category, turn);
            }

            // Straight continuation — extend the run and keep walking outward. The loop head re-tests the length.
            runFt += neighbor.Edge.DistanceNm * GeoMath.FeetPerNm;
            i = next;
        }
    }

    /// <summary>
    /// Re-plan the speed profile for the segment already in progress, after the owning phase changed an input to
    /// it — a takeoff clearance that arrives mid-segment clears the bar the route ends at, and the stop planned
    /// for it has to go now rather than at the next node. Deliberately narrower than <see cref="SetupSegment"/>,
    /// which would rebuild the path primitive and rewind arc playback to the segment start.
    /// </summary>
    internal void RefreshSpeedConstraints(TaxiRoute route, PhaseContext ctx, Func<int, bool> isHoldShortCleared) =>
        BuildSpeedConstraints(route, ctx, isHoldShortCleared);

    /// <summary>
    /// How far short (ft) of a set-back bar's stop the braking curve reaches zero, so the aircraft comes to rest with its
    /// nose at or behind the marking (AIM 2-3-5.c: "no part of the aircraft extends beyond"); the owning phase takes the
    /// hold inside this margin plus a foot.
    /// </summary>
    internal const double SetBackStopMarginFt = 2.0;

    /// <summary>
    /// The current target's own bar. The owning phase aims the target at a stop that lies on this segment; one set back
    /// past the segment's start is not aimed at, so brake for it here, at its (negative) distance before the node.
    /// </summary>
    private void AddSetBackStopAtTarget(TaxiRoute route, TaxiRouteSegment seg)
    {
        if (
            (seg.ToNodeId == TargetNodeId)
            && (route.GetHoldShortAt(TargetNodeId) is { } bar)
            && !route.StopLiesOnSegment(route.CurrentSegmentIndex, bar)
        )
        {
            _speedConstraints.Add((-StopDistanceBeforeNodeNm(route, route.CurrentSegmentIndex, bar), 0, TargetNodeId, true, false));
        }
    }

    /// <summary>
    /// The zero for the first uncleared bar ahead, the far node of segment <paramref name="barSegmentIndex"/> at
    /// <paramref name="nodeDistNm"/>. The stop is the bar's painted position, which can sit several segments back from the
    /// junction it protects, so it may land before constraints already collected — or before the current segment's end,
    /// at a negative distance — and the list is re-sorted for the backward propagation.
    /// </summary>
    private void AddStopAtFutureBar(TaxiRoute route, int barSegmentIndex, double nodeDistNm)
    {
        int nodeId = route.Segments[barSegmentIndex].ToNodeId;
        double beforeNodeNm = route.GetHoldShortAt(nodeId) is { } bar ? StopDistanceBeforeNodeNm(route, barSegmentIndex, bar) : 0.0;
        _speedConstraints.Add((nodeDistNm - beforeNodeNm, 0, nodeId, true, false));
        _speedConstraints.Sort((a, b) => a.PathDistNm.CompareTo(b.PathDistNm));
    }

    /// <summary>
    /// Where the braking curve for <paramref name="bar"/> reaches zero, in nm before its node: the stop itself when it lies
    /// on the bar's own segment (the phase aims there and takes the hold on arrival), else the stop less
    /// <see cref="SetBackStopMarginFt"/>.
    /// </summary>
    private static double StopDistanceBeforeNodeNm(TaxiRoute route, int barSegmentIndex, HoldShortPoint bar)
    {
        double setbackNm = route.HoldShortSetbackNm(barSegmentIndex, bar);
        return route.StopLiesOnSegment(barSegmentIndex, bar) ? setbackNm : setbackNm + (SetBackStopMarginFt / GeoMath.FeetPerNm);
    }

    /// <summary>
    /// Whether the establish-straight gate arms for the segment being set up: the aircraft reached it through a pivot or a
    /// sharp corner (the turn at its from-node at or above <see cref="EntryAlignmentThresholdDeg"/>, or an entry-alignment
    /// turn built onto it), or it starts the straight at or below <see cref="ReacquireSpeedKts"/>, which a start from rest is.
    /// A rollout exit at speed onto its first segment and a gentle node taken at speed never arm it.
    /// </summary>
    private bool ReacquireGateArms(TaxiRoute route, PhaseContext ctx)
    {
        int index = route.CurrentSegmentIndex;
        bool pivotedIn = (index > 0) && (SingleCornerTurnAngle(route, index - 1) >= EntryAlignmentThresholdDeg);
        return pivotedIn || (_pendingSegmentPrimitive is not null) || (ctx.Aircraft.GroundSpeed <= ReacquireSpeedKts);
    }

    /// <summary>
    /// The chord chain around the current straight, where its lead applies: the previous segment where it is straight and the
    /// current segment's from-node, the node joining them, leads (<see cref="ChordChainPursuit.LeadNodes"/>), the current
    /// straight, then <paramref name="walk"/>'s straight legs through leading nodes and collinear splits
    /// (<see cref="AppendChainWalk"/>). Null, with index zero, when the current segment is an arc, its to-node is a bar not
    /// cleared, or the first node past it that is not a collinear split does not lead: an isolated bend, a reversal or a
    /// tightening tail is flown by plain pure pursuit.
    /// </summary>
    private static (List<ChordChainPursuit.Chord>? Chain, int Current) BuildChordChain(
        TaxiRoute route,
        IReadOnlyList<RouteWalkLeg>? walk,
        Func<int, bool> isHoldShortCleared
    )
    {
        int index = route.CurrentSegmentIndex;
        if ((route.Segments[index].Edge is not { Edge: not GroundArc } current) || !isHoldShortCleared(current.ToNodeId))
        {
            return (null, 0);
        }

        bool[] leads = ChordChainPursuit.LeadNodes(route);
        if (!LeadsAhead(route, leads, index))
        {
            return (null, 0);
        }

        List<ChordChainPursuit.Chord> chain = [];
        if ((index > 0) && leads[index - 1] && (route.Segments[index - 1].Edge is { Edge: not GroundArc } previous))
        {
            chain.Add(ChordOf(previous.FromNode.Position, previous.ToNode.Position));
        }

        int currentIndex = chain.Count;
        chain.Add(ChordOf(current.FromNode.Position, current.ToNode.Position));
        AppendChainWalk(chain, walk, (route, leads, index), isHoldShortCleared);
        return (chain, currentIndex);
    }

    /// <summary>
    /// Whether the first node at or past the end of segment <paramref name="index"/> that is not a collinear split
    /// (<see cref="NearCollinearAngleDeg"/>), short of an arc, leads (<paramref name="leads"/>).
    /// </summary>
    private static bool LeadsAhead(TaxiRoute route, bool[] leads, int index)
    {
        int k = index;
        while (
            (k < leads.Length)
            && !leads[k]
            && (route.Segments[k + 1].Edge.Edge is not GroundArc)
            && (SingleCornerTurnAngle(route, k) <= NearCollinearAngleDeg)
        )
        {
            k++;
        }

        return (k < leads.Length) && leads[k];
    }

    /// <summary>
    /// Appends <paramref name="walk"/>'s straight legs to <paramref name="chain"/> through nodes that lead or are collinear splits
    /// (<paramref name="at"/>: the route, its lead nodes and the current segment's index; walk leg m starts at the node where
    /// segment index + m ends), up to the first fillet, the first other node, or the first leg whose far node carries a bar not
    /// cleared (<paramref name="isHoldShortCleared"/>, read as <see cref="ClearedWalkFt"/> reads it), which stays out of the chain.
    /// </summary>
    private static void AppendChainWalk(
        List<ChordChainPursuit.Chord> chain,
        IReadOnlyList<RouteWalkLeg>? walk,
        (TaxiRoute Route, bool[] Leads, int Index) at,
        Func<int, bool> isHoldShortCleared
    )
    {
        if (walk is null)
        {
            return;
        }

        for (int m = 0; m < walk.Count; m++)
        {
            RouteWalkLeg leg = walk[m];
            int node = at.Index + m;
            bool joins = at.Leads[node] || (SingleCornerTurnAngle(at.Route, node) <= NearCollinearAngleDeg);
            if ((leg.Arc is not null) || !joins || !isHoldShortCleared(leg.To.Id))
            {
                break;
            }

            chain.Add(new ChordChainPursuit.Chord(leg.BearingDeg, leg.LengthFt));
        }
    }

    /// <summary>The summed length (ft) of <paramref name="chain"/>'s chords before index <paramref name="current"/>; zero off a chain.</summary>
    private static double ChainStartFt(List<ChordChainPursuit.Chord>? chain, int current)
    {
        double startFt = 0.0;
        for (int i = 0; (chain is not null) && (i < current); i++)
        {
            startFt += chain[i].LengthFt;
        }

        return startFt;
    }

    private static ChordChainPursuit.Chord ChordOf(LatLon from, LatLon to) =>
        new(GeoMath.BearingTo(from, to), GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm);

    /// <summary>
    /// How far (ft) ahead of the aircraft's foot the chord chain's lead is measured: <paramref name="lookAheadFt"/>, held to the live
    /// cleared walk, the rest of the current straight (<paramref name="remainingFt"/>) and the walk past its node up to the first
    /// uncleared bar's painted stop or the route end (<see cref="ClearedWalkFt"/>), so the lead and the aim refer to the same point.
    /// Zero, so no lead, in a stop target's final window (the look-ahead reaching the target, <see cref="FinalWindowSteerDeg"/>),
    /// where the steer holds the segment bearing.
    /// </summary>
    private double ChainAimFt(double lookAheadFt, double remainingFt, bool isStopTarget, Func<int, bool> isHoldShortCleared)
    {
        if (isStopTarget && (lookAheadFt >= remainingFt))
        {
            return 0.0;
        }

        double walkFt = (_routeWalkLegs is { Count: > 0 } legs) ? ClearedWalkFt(legs, isHoldShortCleared) : 0.0;
        return Math.Min(lookAheadFt, Math.Max(0.0, remainingFt) + walkFt);
    }

    /// <summary>
    /// The straight steer on a chord chain: <paramref name="bearingToAimDeg"/> less the chain's lead between the aircraft's foot
    /// (<paramref name="footFt"/> along the current chord) and the point <paramref name="aimFt"/> beyond it (<see cref="ChainAimFt"/>,
    /// <see cref="ChordChainPursuit.LeadDeg"/>), so on a curve the nose follows the chain's tangent instead of chasing a point
    /// inside it; none in a stop target's final window, where <see cref="ChainAimFt"/> is zero. Only where physics steers
    /// (<see cref="RampSteers"/>), on the route's own chord, off any turn-about line, and never while lining up onto a runway
    /// (<see cref="Tower.LineUpPhase"/>, the taxi and exit behaviour stops at the hold-short); unchanged off a chain
    /// (<see cref="BuildChordChain"/>).
    /// </summary>
    private double ChordChainSteerDeg(PhaseContext ctx, double bearingToAimDeg, double segBearingDeg, double footFt, double aimFt)
    {
        if ((OnChordChain(ctx, segBearingDeg) is false) || (_chordChain is not { } chain))
        {
            LastChordChainSteer = null;
            return bearingToAimDeg;
        }

        double startFt = _chordChainCurrentStartFt + footFt;
        double leadDeg = ChordChainPursuit.LeadDeg(chain, startFt, startFt + aimFt);
        LastChordChainSteer = new ChordChainPursuit.ChainSteer(startFt, aimFt, leadDeg);
        double steerDeg = (bearingToAimDeg - leadDeg) % 360.0;
        return steerDeg < 0.0 ? steerDeg + 360.0 : steerDeg;
    }

    /// <summary>
    /// Whether the aircraft is on a chord chain this tick: a chain is built for the current straight (<see cref="BuildChordChain"/>)
    /// and its lead applies (<see cref="LeadApplies"/>), for the line <paramref name="segBearingDeg"/>. Judges both the chain's lead
    /// (<see cref="ChordChainSteerDeg"/>) and the chain's pre-turn blend (<see cref="PreTurnBlendSteerDeg"/>).
    /// </summary>
    private bool OnChordChain(PhaseContext ctx, double segBearingDeg) =>
        (_chordChain is { Count: > 1 } chain) && LeadApplies(ctx, segBearingDeg, chain);

    /// <summary>
    /// Whether the chain's lead applies this tick (<see cref="ChordChainSteerDeg"/>): physics steers, no line-up, no turn-about
    /// line, and the line flown within <see cref="ChordChainLineToleranceDeg"/> of the current chord.
    /// </summary>
    private bool LeadApplies(PhaseContext ctx, double segBearingDeg, List<ChordChainPursuit.Chord> chain) =>
        RampSteers(ctx)
        && (ctx.Aircraft.Phases is not { CurrentPhase: Tower.LineUpPhase })
        && !_turnAboutSquareStopLine
        && (_turnAboutRollOutOffsetFt <= 0.0)
        && (GeoMath.AbsBearingDifference(segBearingDeg, chain[_chordChainCurrent].BearingDeg) <= ChordChainLineToleranceDeg);

    /// <summary>
    /// The steering geometry the current straight's set-up derives from <paramref name="route"/>: the chord chain
    /// (<see cref="BuildChordChain"/>) and the lone bends at either end (<see cref="_loneBendAhead"/>, none where the to-node
    /// <paramref name="endsAtTarget"/>, a stop or the route end; <see cref="_loneBendBehind"/>).
    /// </summary>
    private void BuildSteeringGeometry(TaxiRoute route, Func<int, bool> isHoldShortCleared, bool endsAtTarget)
    {
        (_chordChain, _chordChainCurrent) = BuildChordChain(route, _routeWalkLegs, isHoldShortCleared);
        _chordChainCurrentStartFt = ChainStartFt(_chordChain, _chordChainCurrent);
        _loneBendAhead = endsAtTarget ? null : LoneBendArc.At(route, route.CurrentSegmentIndex);
        _loneBendBehind = LoneBendArc.At(route, route.CurrentSegmentIndex - 1);
        if (Log.IsEnabled(LogLevel.Debug) && ((_loneBendAhead is not null) || (_loneBendBehind is not null)))
        {
            Log.LogDebug(
                "[Nav] seg={SegIdx}: lone bend ahead R={AheadR} ft, behind R={BehindR} ft",
                route.CurrentSegmentIndex,
                _loneBendAhead?.RadiusFt.ToString("F0", CultureInfo.InvariantCulture) ?? "(none)",
                _loneBendBehind?.RadiusFt.ToString("F0", CultureInfo.InvariantCulture) ?? "(none)"
            );
        }
    }

    /// <summary>
    /// <paramref name="bend"/> where its arc is flown this tick: physics steers, no line-up, no turn-about line, and the line flown
    /// within <see cref="ChordChainLineToleranceDeg"/> of the bend's in-leg (<paramref name="ahead"/>, the bend at the straight's
    /// to-node) or out-leg (the bend at its from-node). Null otherwise.
    /// </summary>
    private LoneBendArc? FlownLoneBend(PhaseContext ctx, LoneBendArc? bend, bool ahead)
    {
        if ((bend is not { } arc) || !RampSteers(ctx) || (ctx.Aircraft.Phases is { CurrentPhase: Tower.LineUpPhase }))
        {
            return null;
        }

        double segBearingDeg = GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
        double legBearingDeg = ahead ? arc.InBearingDeg : arc.OutBearingDeg;
        bool onLeg = GeoMath.AbsBearingDifference(segBearingDeg, legBearingDeg) <= ChordChainLineToleranceDeg;
        return (onLeg && !_turnAboutSquareStopLine && (_turnAboutRollOutOffsetFt <= 0.0)) ? arc : null;
    }

    /// <summary>
    /// The steer on the tick a straight is arrived at: a corrective nudge toward the next segment's bearing, bounded by the
    /// turn rate; none for a sharp upcoming corner, whose entry-alignment slow-turn must start at the incoming heading to round
    /// tangent; and on a lone bend's arc (<see cref="StraightArrival.OnLoneBend"/>) the arc's own steer, so the nose keeps the
    /// yaw rate it is turning at across the node instead of bleeding it off for a tick.
    /// </summary>
    private void SteerOnArrival(PhaseContext ctx, StraightArrival arrival)
    {
        double maxTurn = GroundYawRateNow(ctx) * ctx.DeltaSeconds;
        if (arrival.OnLoneBend)
        {
            SteerToward(ctx, LoneBendSteerDeg(ctx, ctx.Aircraft.TrueHeading.Degrees), maxTurn);
            _nudgedThisTick = RampSteers(ctx);
        }
        else if (!arrival.SharpCornerAhead && _nextSegmentBearing is { } nextBrg)
        {
            Nudge(ctx, nextBrg, maxTurn);
        }
    }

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

    /// <summary>
    /// The straight steer on a lone bend's arc (<see cref="LoneBendArc.SteerDeg"/>), at the straight's pure-pursuit look-ahead
    /// for this speed (<see cref="StraightLookAheadFt"/>) and led by a share of the nose wheel's lag
    /// (<see cref="LoneBendEntryLeadShare"/>, <see cref="LoneBendExitLeadShare"/>): along the bend behind until the foot passes its
    /// exit tangent point, then toward the bend ahead once the look-ahead or the lead reaches its entry tangent point;
    /// <paramref name="bearingDeg"/> otherwise.
    /// </summary>
    private double LoneBendSteerDeg(PhaseContext ctx, double bearingDeg)
    {
        double speedFtPerSec = ctx.Aircraft.IndicatedAirspeed * GeoMath.FeetPerNm / 3600.0;
        double lookAheadFt = StraightLookAheadFt(ctx, 2.0 * speedFtPerSec * ctx.DeltaSeconds, speedFtPerSec);
        LatLon position = ctx.Aircraft.Position;
        if ((FlownLoneBend(ctx, _loneBendBehind, ahead: false) is { } behind) && (behind.FootFt(position) < behind.ArcFt))
        {
            return behind.SteerDeg(position, lookAheadFt, LoneBendExitLeadShare * behind.LagFt(ctx.Category, speedFtPerSec));
        }

        if (FlownLoneBend(ctx, _loneBendAhead, ahead: true) is { } ahead)
        {
            double leadFt = LoneBendEntryLeadShare * ahead.LagFt(ctx.Category, speedFtPerSec);
            return (ahead.FootFt(position) + Math.Max(lookAheadFt, leadFt) > 0.0) ? ahead.SteerDeg(position, lookAheadFt, leadFt) : bearingDeg;
        }

        return bearingDeg;
    }

    /// <summary>
    /// The lone bend behind's curve speed (<see cref="LoneBendArc.CapKts"/>) while the foot is still on its arc, so the arc's
    /// second half is flown at the speed its first half was entered at; unbounded otherwise.
    /// </summary>
    private double LoneBendSpeedCapKts(PhaseContext ctx) =>
        (FlownLoneBend(ctx, _loneBendBehind, ahead: false) is { } behind) && (behind.FootFt(ctx.Aircraft.Position) < behind.ArcFt)
            ? behind.CapKts(ctx.Category)
            : double.MaxValue;

    /// <summary>
    /// The curve speed cap (kts) at the node where segment <paramref name="turnNodeSegIdx"/> ends, between two straight
    /// segments: a lone bend's arc speed (<see cref="LoneBendArc.CapKts"/>) at a lone bend, else the 3-node curve cap
    /// (<see cref="ChordChainPursuit.NodeCapKts"/>); unbounded at the route end, beside an arc, or at a node that is not gentle.
    /// </summary>
    private static double GentleNodeCapKts(TaxiRoute route, int turnNodeSegIdx, AircraftCategory category)
    {
        if (turnNodeSegIdx + 1 >= route.Segments.Count)
        {
            return double.MaxValue;
        }

        if (LoneBendArc.At(route, turnNodeSegIdx) is { } bend)
        {
            return bend.CapKts(category);
        }

        DirectionalEdge into = route.Segments[turnNodeSegIdx].Edge;
        DirectionalEdge outOf = route.Segments[turnNodeSegIdx + 1].Edge;
        return (into.Edge is GroundArc) || (outOf.Edge is GroundArc)
            ? double.MaxValue
            : ChordChainPursuit.NodeCapKts(
                into.FromNode.Position,
                into.ToNode.Position,
                outOf.ToNode.Position,
                SingleCornerTurnAngle(route, turnNodeSegIdx)
            );
    }

    private void BuildSpeedConstraints(TaxiRoute route, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        _speedConstraints.Clear();
        _targetHasHoldShort = route.GetHoldShortAt(TargetNodeId) is not null;

        TaxiRouteSegment? seg = route.CurrentSegment;
        if (seg is null)
        {
            return;
        }

        bool isLastSegment = route.CurrentSegmentIndex + 1 >= route.Segments.Count;

        _cornerRoundingRadiusFt = MainGearRadiusFt(ctx);

        // A corner arc must never be flown faster than its local cornering speed anywhere along it — the
        // braking curve only treats it as a future approach limit, so hold the current arc to its own profile.
        _currentArcProfile = seg.Edge.Edge is GroundArc currentArc ? OrientedProfile(currentArc, seg.Edge, ctx.Category) : null;

        DetectShortConnector(route, ctx, seg);

        bool stopsAtTarget = !isHoldShortCleared(TargetNodeId);
        if (stopsAtTarget)
        {
            _currentNodeRequiredSpeed = 0;
            _nextSegmentBearing = null;
            _routeWalkLegs = null;
            _nextSegmentIsArc = false;
            _nextSegmentIsShort = false;
            AddSetBackStopAtTarget(route, seg);
        }
        else if (!isLastSegment)
        {
            int nextIdx = route.CurrentSegmentIndex + 1;
            TaxiRouteSegment nextSeg = route.Segments[nextIdx];
            double turnAngle = SingleCornerTurnAngle(route, route.CurrentSegmentIndex);
            (double intoNm, double outNm) = CornerLegsNm(route, route.CurrentSegmentIndex, turnAngle);
            _nextSegmentBearing = nextSeg.Edge.DepartureBearing;
            _routeWalkLegs = BuildRouteWalkLegs(route);
            _nextSegmentIsArc = nextSeg.Edge.Edge is GroundArc;
            _nextSegmentIsShort = nextSeg.Edge.DistanceNm < NodeArrivalThresholdNm;

            // Adaptive rounding radius for the corner at this segment's end (matches the entry-alignment
            // radius the next segment's setup will use): tighten when the approach/departure legs are
            // shorter than the comfortable tangent so the rounding arc exits on the outgoing centerline.
            if (!_nextSegmentIsArc)
            {
                double deflectionDeg = GeoMath.AbsBearingDifference(seg.Edge.DepartureBearing, nextSeg.Edge.DepartureBearing);
                _cornerRoundingRadiusFt = AdaptiveCornerRadiusFt(
                    ctx.Category,
                    ctx.Aircraft.AircraftType,
                    deflectionDeg,
                    seg.Edge.DistanceNm * GeoMath.FeetPerNm,
                    nextSeg.Edge.DistanceNm * GeoMath.FeetPerNm
                );
            }

            _currentNodeRequiredSpeed = Math.Min(
                CurrentCornerSpeedKts(ctx.Category, turnAngle, intoNm, outNm),
                GentleNodeCapKts(route, route.CurrentSegmentIndex, ctx.Category)
            );
        }
        else
        {
            _currentNodeRequiredSpeed = RouteEndSpeedKts;
            _nextSegmentBearing = null;
            _routeWalkLegs = null;
            _nextSegmentIsArc = false;
            _nextSegmentIsShort = false;
        }

        BuildSteeringGeometry(route, isHoldShortCleared, stopsAtTarget || isLastSegment);

        // Forward walk: collect future speed constraints. Nothing past a target the aircraft must stop at is planned: the
        // owning phase aims the target at the bar's painted stop, which sits back from the node, so a later stop measured
        // from the node lands behind it and brakes the aircraft short of the bar it must hold at. Skipping it is safe:
        // every constraint at or past a zero at the target is dominated by that zero, so only the frame-mismatched stops
        // this guards against could ever bind.
        if (stopsAtTarget)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("[Nav] {Callsign}: target node {Node} is a stop; no constraint past it is planned", ctx.Aircraft.Callsign, TargetNodeId);
            }
        }
        else
        {
            AddForwardConstraints(route, ctx, isHoldShortCleared);
        }

        // With a separate slowdown rate each constraint keeps its own speed: SplitRateBrakingLimit plans every one on its own
        // curve at its own rate, which is what back-propagating at one rate would otherwise compute.
        if (SlowdownDecelRateKts is not null)
        {
            return;
        }

        BackPropagateConstraints(DecelRateKts ?? CategoryPerformance.TaxiDecelRate(ctx.Category));
    }

    /// <summary>
    /// The speed (kts) of the corner at the current segment's end, turning <paramref name="turnAngleDeg"/> between legs
    /// <paramref name="intoNm"/> and <paramref name="outNm"/> long. A slow-turn corner (<see cref="IsSlowTurnCorner"/>) is
    /// entered at its arc's own turn-rate-limited speed for the radius it will be rounded on
    /// (<see cref="_cornerRoundingRadiusFt"/>), which the straight's braking curve aims at the tangent point where the arc
    /// begins; any other corner keeps <see cref="CornerSpeed"/>. A reversal keeps the corner speed here: on a taxiway it is
    /// flown as a turn about at its own pivot speed, and on a ramp, apron or stand lead-in it is rounded (its entry speed is
    /// booked separately).
    /// </summary>
    private double CurrentCornerSpeedKts(AircraftCategory category, double turnAngleDeg, double intoNm, double outNm) =>
        IsSlowTurnCorner(turnAngleDeg, _nextSegmentIsArc)
            ? CategoryPerformance.ArcSpeedForRadiusKts(category, _cornerRoundingRadiusFt)
            : CornerSpeed(category, turnAngleDeg, intoNm, outNm);

    /// <summary>
    /// Whether a corner turning <paramref name="turnAngleDeg"/> is a slow-turn corner, entered at its arc's turn-rate-limited
    /// speed: over <see cref="EntryAlignmentThresholdDeg"/>, under <see cref="ReversalEntryThresholdDeg"/>, and onto a
    /// straight rather than an arc (<paramref name="nextIsArc"/>).
    /// </summary>
    private static bool IsSlowTurnCorner(double turnAngleDeg, bool nextIsArc) =>
        (turnAngleDeg > EntryAlignmentThresholdDeg) && (turnAngleDeg < ReversalEntryThresholdDeg) && !nextIsArc;

    /// <summary>
    /// The backward propagation of <see cref="BuildSpeedConstraints"/>: a kinematic decel curve between adjacent constraints,
    /// then the first future constraint folded back into the current node's required speed.
    /// </summary>
    private void BackPropagateConstraints(double decelRate)
    {
        for (int i = _speedConstraints.Count - 2; i >= 0; i--)
        {
            (double dist, double speed, int nodeId, bool isBarStop, bool isArcEntry) = _speedConstraints[i];
            (double nextDist, double nextSpeed, int _, bool _, bool _) = _speedConstraints[i + 1];
            double legDist = nextDist - dist;
            double backProp = Math.Sqrt(nextSpeed * nextSpeed + 2.0 * decelRate * legDist * 3600.0);
            if (backProp < speed)
            {
                _speedConstraints[i] = (dist, backProp, nodeId, isBarStop, isArcEntry);
            }
        }

        if (_speedConstraints.Count > 0)
        {
            (double firstDist, double firstSpeed, int _, bool _, bool _) = _speedConstraints[0];
            double backProp = Math.Sqrt(firstSpeed * firstSpeed + 2.0 * decelRate * Math.Max(0.0, firstDist) * 3600.0);
            if (backProp < _currentNodeRequiredSpeed)
            {
                _currentNodeRequiredSpeed = backProp;
            }
        }
    }

    /// <summary>
    /// The forward walk of <see cref="BuildSpeedConstraints"/>: one constraint per profile sample of each future arc, one per
    /// future node's corner speed, and 0 at the first uncleared hold-short's painted stop (then the walk ends). Only run when
    /// the target itself is not a stop (see <see cref="BuildSpeedConstraints"/>).
    /// </summary>
    private void AddForwardConstraints(TaxiRoute route, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        double cumulativeDistNm = 0;
        for (int i = route.CurrentSegmentIndex + 1; i < route.Segments.Count; i++)
        {
            TaxiRouteSegment futureSeg = route.Segments[i];
            cumulativeDistNm += futureSeg.Edge.DistanceNm;

            if (futureSeg.Edge.Edge is GroundArc futureArc)
            {
                // One constraint per profile sample, so the braking curve targets the arc's local cornering
                // speed where the curve is actually tight rather than its tightest point at the entry.
                double arcStartDist = cumulativeDistNm - futureSeg.Edge.DistanceNm;
                foreach (GroundArc.SpeedSample sample in OrientedProfile(futureArc, futureSeg.Edge, ctx.Category))
                {
                    if (sample.SpeedKts < MaxSpeedKts)
                    {
                        _speedConstraints.Add(
                            (arcStartDist + (sample.LengthFt / GeoMath.FeetPerNm), sample.SpeedKts, futureSeg.Edge.FromNodeId, false, true)
                        );
                    }
                }
            }

            if (!isHoldShortCleared(futureSeg.ToNodeId))
            {
                AddStopAtFutureBar(route, i, cumulativeDistNm);
                break;
            }

            (double reqSpeed, double atNm, bool isArcEntry) =
                (i + 1 < route.Segments.Count)
                    ? FutureCornerConstraint(route, ctx, i, cumulativeDistNm)
                    : (RouteEndSpeedKts, cumulativeDistNm, false);
            if (reqSpeed < MaxSpeedKts)
            {
                _speedConstraints.Add((atNm, reqSpeed, futureSeg.ToNodeId, false, isArcEntry));
            }
        }
    }

    /// <summary>
    /// The speed (kts) of the future corner where segment <paramref name="segIdx"/> ends, <paramref name="nodeDistNm"/> along
    /// the route, and the distance it applies at. A slow-turn corner (over <see cref="EntryAlignmentThresholdDeg"/> and under
    /// <see cref="ReversalEntryThresholdDeg"/>, onto a straight) is entered at its arc's turn-rate-limited speed for the planned
    /// adaptive radius, at the tangent point short of the node where that arc begins when a straight leads into it; any other
    /// corner keeps <see cref="CornerSpeed"/> at the node. A reversal keeps the corner speed here: on a taxiway it is flown as
    /// a turn about at its own pivot speed, and on a ramp, apron or stand lead-in it is rounded (its entry speed is booked
    /// separately). <c>IsArcEntry</c> says it is the slow-turn arc's entry speed, which the braking curve plans one tick ahead.
    /// </summary>
    private static (double SpeedKts, double AtNm, bool IsArcEntry) FutureCornerConstraint(
        TaxiRoute route,
        PhaseContext ctx,
        int segIdx,
        double nodeDistNm
    )
    {
        TaxiRouteSegment seg = route.Segments[segIdx];
        TaxiRouteSegment next = route.Segments[segIdx + 1];
        double turnAngle = SingleCornerTurnAngle(route, segIdx);
        if (!IsSlowTurnCorner(turnAngle, next.Edge.Edge is GroundArc))
        {
            (double intoNm, double outNm) = CornerLegsNm(route, segIdx, turnAngle);
            double loneBendTangentNm = (LoneBendArc.At(route, segIdx)?.TangentFt ?? 0.0) / GeoMath.FeetPerNm;
            return (
                Math.Min(CornerSpeed(ctx.Category, turnAngle, intoNm, outNm), GentleNodeCapKts(route, segIdx, ctx.Category)),
                nodeDistNm - loneBendTangentNm,
                false
            );
        }

        double deflectionDeg = GeoMath.AbsBearingDifference(seg.Edge.DepartureBearing, next.Edge.DepartureBearing);
        double radiusFt = AdaptiveCornerRadiusFt(
            ctx.Category,
            ctx.Aircraft.AircraftType,
            deflectionDeg,
            seg.Edge.DistanceNm * GeoMath.FeetPerNm,
            next.Edge.DistanceNm * GeoMath.FeetPerNm
        );
        bool roundedFromAStraight = (seg.Edge.Edge is not GroundArc) && (route.GetHoldShortAt(seg.ToNodeId) is null);
        double tangentNm = roundedFromAStraight ? Math.Min(RoundedCornerTangentNm(radiusFt, deflectionDeg), seg.Edge.DistanceNm) : 0.0;
        return (CategoryPerformance.ArcSpeedForRadiusKts(ctx.Category, radiusFt), nodeDistNm - tangentNm, true);
    }

    /// <summary>
    /// Apply the <see cref="MinSpeedKts"/> floor then clamp by the conflict/airport
    /// <see cref="AircraftState.GroundSpeedLimit"/> ceiling. The ceiling always wins (a conflict-imposed
    /// stop overrides the crossing floor); the floor only lifts the requested speed when no ceiling binds.
    ///
    /// <para>The floor is itself capped by <see cref="CurrentCurveCapKts"/>: a runway crossing's 15 kt no-stop
    /// floor is not licence to corner, and the tail-clearance extension past the exit bar routinely takes a whole
    /// fillet. Driving a 22-72 ft corner at 15 kt is several times the lateral-acceleration budget
    /// <see cref="GroundArc.SafeSpeedForRadiusKts"/> allows, so on a curve the floor never exceeds what the curve
    /// itself permits.</para>
    /// </summary>
    private double ClampBySpeedLimit(PhaseContext ctx, double requested)
    {
        double floored = Math.Max(requested, Math.Min(MinSpeedKts, CurrentCurveCapKts(ctx)));
        return ctx.Aircraft.Ground.SpeedLimit is { } limit ? Math.Min(floored, limit) : floored;
    }

    /// <summary>
    /// The cornering cap (kts) of the primitive being played right now: the active Bézier's arc-speed profile
    /// limit at the distance travelled along it (the same limit <see cref="ComputeTargetSpeed"/> applies), a
    /// slow turn's own <see cref="PathPrimitiveSlowTurn.MaxSpeedKts"/>, and <see cref="double.MaxValue"/> on a
    /// straight, which has no curvature to cap anything.
    /// </summary>
    private double CurrentCurveCapKts(PhaseContext ctx)
    {
        if (_currentPrimitive is PathPrimitiveBezier)
        {
            return BezierArcCapKts(SlowdownDecelRateKts ?? DecelRateKts ?? CategoryPerformance.TaxiDecelRate(ctx.Category));
        }

        return _currentPrimitive is PathPrimitiveSlowTurn slowTurn ? slowTurn.MaxSpeedKts : double.MaxValue;
    }

    /// <summary>
    /// The arc-speed profile limit (kts) of the Bézier being played, at the distance travelled along it; <see cref="double.MaxValue"/>
    /// when the current primitive is not a Bézier or its segment carries no profile. The profile belongs to the curve:
    /// a fillet flown as the straight an aimed alignment arc rolled out on (<see cref="InstallAimedLineOverFillet"/>)
    /// corners nowhere, so its profile caps nothing.
    /// </summary>
    private double BezierArcCapKts(double decelRateKtsPerSec) =>
        (_currentPrimitive is PathPrimitiveBezier) && (_currentArcProfile is { } arcProfile)
            ? ArcProfileLimitKts(arcProfile, _bezierTraveledFt, decelRateKtsPerSec)
            : double.MaxValue;

    /// <summary>
    /// The navigator's only speed-publishing site: physics owns ground speed, and it needs the braking
    /// rate alongside the target or it closes the gap at the category default. Routing every tick path
    /// through here is what stops a future site from publishing a target without its rate. Clamping is
    /// idempotent, so a caller that already capped by the speed limit may pass the capped value.
    /// </summary>
    private void PublishSpeed(PhaseContext ctx, double targetKts)
    {
        RequestedSpeedKts = targetKts;
        ctx.Targets.TargetSpeed = ClampBySpeedLimit(ctx, targetKts);
        ctx.Targets.DesiredDecelRate = ((SlowdownDecelRateKts is { } slowdownRate) && !_stopCurveBinds) ? slowdownRate : DecelRateKts;
    }

    /// <summary>
    /// Comfortable taxi speed (kts) through a single corner of <paramref name="turnAngleDeg"/> between legs
    /// of <paramref name="intoNm"/> and <paramref name="outNm"/>. The lower of an angle-based comfort cap
    /// (<see cref="CategoryPerformance.CornerSpeedForAngle"/>) and a turn-rate-feasibility cap: rotating
    /// <c>θ</c>° across distance <c>L</c> at the gear-limited ground turn rate <c>ω</c> needs
    /// <c>θ·v/L ≤ ω</c>, i.e. <c>v ≤ ω·L/θ</c>; the <c>½·L</c> centres the rounding on the vertex.
    ///
    /// <para>
    /// The feasibility cap is what gives a chord-chain ramp curve (a polyline of shallow per-bend kinks the
    /// fillet generator could not widen into one arc) a realistic aggregate speed: each kink's short leg
    /// drives the cap down even though its angle is gentle, so the chain self-limits to the curve's true
    /// safe speed. It MUST therefore apply across the whole shallow-angle range, not just sharp corners —
    /// a 50 ft-radius / 90° apron curve subdivided into ~10° chords is comfortable at ~9 kt
    /// (0.13 g lateral-accel), not the 30 kt the angle cap alone would allow. On a real arc-derived chain the
    /// cap reduces to <c>v = ω·r</c> (chord length <c>L ≈ R·θ</c> cancels <c>θ</c>), so it is invariant to
    /// chord count and converges on the same physical limit a genuine arc carries via
    /// <see cref="GroundArc.MaxSafeSpeedKts"/>. On an isolated gentle kink over a long leg the cap is a no-op
    /// (<c>ω·½L/θ</c> ≫ taxi speed, so the <c>min</c> keeps taxi speed).
    /// </para>
    /// </summary>
    public static double CornerSpeed(AircraftCategory cat, double turnAngleDeg, double intoNm, double outNm)
    {
        double angleCap = CategoryPerformance.CornerSpeedForAngle(cat, turnAngleDeg);

        // Near-collinear chords (arc tessellation, dead-straight legs): no meaningful turn, and dividing by
        // a near-zero angle would blow up. Everything above this gets the feasibility cap — including the
        // shallow (sub-30°) bends a chord-chain ramp curve is built from.
        if (turnAngleDeg <= NearCollinearAngleDeg)
        {
            return angleCap;
        }

        double lFt = Math.Min(intoNm, outNm) * GeoMath.FeetPerNm;
        double feasibleFtPerSec = CategoryPerformance.GroundTurnRate(cat) * (0.5 * lFt) / turnAngleDeg;
        double feasibleKts = feasibleFtPerSec * 3600.0 / GeoMath.FeetPerNm;
        return Math.Max(Math.Min(angleCap, feasibleKts), CategoryPerformance.SlowTurnSpeedKts);
    }

    /// <summary>
    /// Turn angle (deg) at the node where <paramref name="turnNodeSegIdx"/> ends — the single corner
    /// between this segment's arrival bearing and the next segment's departure bearing. The fillet generator
    /// emits proper arcs for real corners, so there is no fillet chord-chain to aggregate: the corner the
    /// aircraft actually turns is the one between the two adjacent segments.
    /// </summary>
    private static double SingleCornerTurnAngle(TaxiRoute route, int turnNodeSegIdx)
    {
        int nextIdx = turnNodeSegIdx + 1;
        if (nextIdx >= route.Segments.Count)
        {
            return 0;
        }

        TaxiRouteSegment thisSeg = route.Segments[turnNodeSegIdx];
        TaxiRouteSegment nextSeg = route.Segments[nextIdx];
        return GeoMath.AbsBearingDifference(thisSeg.Edge.ArrivalBearing, nextSeg.Edge.DepartureBearing);
    }

    /// <summary>
    /// The legs a gentle bend's turn-rate cap is sized from: the straight run either side of the bend, so a
    /// split node (a fillet tangent cut) a few feet off the bend does not read as the bend's whole room. A bend
    /// at or above the fillet collinearity threshold, or one whose adjacent segment is an arc, keeps its raw legs.
    /// </summary>
    private static (double IntoNm, double OutNm) CornerLegsNm(TaxiRoute route, int turnNodeSegIdx, double turnAngleDeg)
    {
        int nextIdx = turnNodeSegIdx + 1;
        double intoNm = route.Segments[turnNodeSegIdx].Edge.DistanceNm;
        if (nextIdx >= route.Segments.Count)
        {
            return (intoNm, 0);
        }

        double outNm = route.Segments[nextIdx].Edge.DistanceNm;
        if (turnAngleDeg >= FilletConstants.CollinearThresholdDeg)
        {
            return (intoNm, outNm);
        }

        if ((route.Segments[turnNodeSegIdx].Edge.Edge is GroundArc) || (route.Segments[nextIdx].Edge.Edge is GroundArc))
        {
            return (intoNm, outNm);
        }

        return (intoNm + CollinearRunNm(route, turnNodeSegIdx - 1, -1), outNm + CollinearRunNm(route, nextIdx + 1, 1));
    }

    /// <summary>
    /// Straight run (nm) from segment <paramref name="startIdx"/>, walking by <paramref name="step"/> (+1 forward
    /// along the route, −1 backward): it sums each straight segment until the node it crosses turns more than
    /// <see cref="NearCollinearAngleDeg"/>, the segment is an arc, or the route ends.
    /// </summary>
    private static double CollinearRunNm(TaxiRoute route, int startIdx, int step)
    {
        double nm = 0;
        for (int j = startIdx; (j >= 0) && (j < route.Segments.Count); j += step)
        {
            int nodeIdx = step < 0 ? j : j - 1;
            if (route.Segments[j].Edge.Edge is GroundArc)
            {
                break;
            }

            if (SingleCornerTurnAngle(route, nodeIdx) > NearCollinearAngleDeg)
            {
                break;
            }

            nm += route.Segments[j].Edge.DistanceNm;
        }

        return nm;
    }

    /// <summary>
    /// Clears the per-tick speed-cap diagnostics, so a tick whose path computes no ceiling reports it unset
    /// (<see cref="double.MaxValue"/>) rather than the value the previous tick left. Called at the start of every
    /// tick path that publishes a <see cref="NavTickDiag"/>.
    /// </summary>
    private void ResetDiagCaps()
    {
        _diagBrakingLimitKts = double.MaxValue;
        _diagArcCapKts = double.MaxValue;
    }

    private void UpdateDiag(PhaseContext ctx, double distNm, double bearingDeg, double targetSpeed, bool onArc)
    {
        double angleDiff = ctx.Aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearingDeg));
        var diag = new NavTickDiag(
            TargetNodeId: TargetNodeId,
            DistToTargetNm: distNm,
            BearingToTargetDeg: bearingDeg,
            AngleDiffDeg: angleDiff,
            TargetSpeedKts: targetSpeed,
            BrakingLimitKts: _diagBrakingLimitKts,
            ArcSpeedLimitKts: _diagArcCapKts,
            OnArc: onArc,
            NodeRequiredSpeedKts: _currentNodeRequiredSpeed,
            PathDeviationFt: 0.0,
            SegFromLat: _segmentFromLat,
            SegFromLon: _segmentFromLon
        );
        LastTickDiag = diag;
        ctx.Aircraft.Ground.LastNavDiag = diag;
    }

    // ---- Snapshot ----
    // The snapshot carries the active primitive and its playback state (GroundNavigatorDto.Playback). FromSnapshot holds it
    // back, and the owning phase's first SetupSegment after the restore resumes it (TryResumeRestoredPlayback) instead of
    // building a new primitive from the aircraft's pose, so a restore mid-curve goes on along the same curve. The speed plan
    // and the chord chain are rebuilt from the route by that set-up, as for any other; the establish-straight gate is not
    // re-decided there: its decision (ReacquireGateArmed) is carried and restored as it stood.

    public GroundNavigatorDto ToSnapshot() =>
        new()
        {
            TargetNodeId = TargetNodeId,
            TargetLat = TargetLat,
            TargetLon = TargetLon,
            SegmentFromLat = _segmentFromLat,
            SegmentFromLon = _segmentFromLon,
            PrevDistToTarget = PrevDistToTarget,
            CurrentNodeRequiredSpeed = _currentNodeRequiredSpeed,
            MaxSpeedKts = MaxSpeedKts,
            DecelRateKts = DecelRateKts,
            NextSegmentBearing = _nextSegmentBearing,
            OnAimedLineOverFillet = _onAimedLineOverFillet,
            AimedLineFilletFromNodeId = _aimedLineFilletFromNodeId,
            // A restored navigator not yet set up still holds the playback it was restored with.
            Playback = _currentPrimitive is { } primitive ? CapturePlayback(primitive) : _restoredPlayback,
            ReacquireGateArmed = _reacquireArmed,
        };

    public static GroundNavigator FromSnapshot(GroundNavigatorDto dto) =>
        new()
        {
            TargetNodeId = dto.TargetNodeId,
            TargetLat = dto.TargetLat,
            TargetLon = dto.TargetLon,
            _segmentFromLat = dto.SegmentFromLat,
            _segmentFromLon = dto.SegmentFromLon,
            PrevDistToTarget = dto.PrevDistToTarget,
            _currentNodeRequiredSpeed = dto.CurrentNodeRequiredSpeed,
            MaxSpeedKts = dto.MaxSpeedKts,
            DecelRateKts = dto.DecelRateKts,
            _nextSegmentBearing = dto.NextSegmentBearing,
            _onAimedLineOverFillet = dto.OnAimedLineOverFillet,
            _aimedLineFilletFromNodeId = dto.AimedLineFilletFromNodeId,
            _restoredPlayback = dto.Playback,
            _reacquireArmed = dto.ReacquireGateArmed,
        };

    /// <summary>
    /// Whether <paramref name="seg"/> is the segment <paramref name="saved"/> was captured on: its to-node is the saved
    /// target, and its from-node is the saved one. A virtual from-node (negative id) is not compared: its id is a hash of its
    /// position (<c>VirtualNode.IdFor</c>), but it sits at the aircraft's pose when the route is built (the approach
    /// leg <see cref="RunwayExitPhase"/> builds from where the aircraft stands), so a rebuild puts it elsewhere.
    /// </summary>
    private bool WasPlaybackSavedOnSegment(TaxiRouteSegment seg, GroundNavigatorPlaybackDto saved) =>
        (seg.ToNodeId == TargetNodeId) && ((saved.FromNodeId < 0) || (seg.FromNodeId < 0) || (seg.FromNodeId == saved.FromNodeId));

    private GroundNavigatorPlaybackDto CapturePlayback(PathPrimitive primitive) =>
        new()
        {
            Primitive = ToPrimitiveDto(primitive),
            FromNodeId = _segmentFromNodeId,
            HasPendingSegmentPrimitive = _pendingSegmentPrimitive is not null,
            ArcBearingFromCenterDeg = _arcBearingFromCenterDeg,
            ArcRemainingSweepDeg = _arcRemainingSweepDeg,
            BezierT = _bezierT,
            BezierTraveledFt = _bezierTraveledFt,
            BezierLeadInRemainingFt = _bezierLeadInRemainingFt,
            ArcEntryOffsetLatDeg = _arcEntryOffsetLatDeg,
            ArcEntryOffsetLonDeg = _arcEntryOffsetLonDeg,
            ArcEntryTravelledFt = _arcEntryTravelledFt,
            ArcEntryBlendFt = _arcEntryBlendFt,
            ArcEntryPending = _arcEntryPending,
            CumulativeTurnSinceAdvanceDeg = _cumulativeTurnSinceAdvanceDeg,
            HeadingAfterLastTickDeg = _headingAfterLastTickDeg,
            AimedAtRouteNode = _alignmentRoute is not null,
            NodeAimSegmentIndex = _nodeAimSegmentIndex,
            AimedPastThroughSegmentIndex = _aimedPastThroughSegmentIndex,
            EntryArcAimedAtNodeOffRealLeg = _entryArcAimedAtNodeOffRealLeg,
            PendingTurnAboutArc = _pendingTurnAboutArc is null ? null : ToSlowTurnDto(_pendingTurnAboutArc),
            TurnAboutReversalPlaying = _turnAboutReversalPlaying ? true : null,
            TurnAboutRollsOutAlongEdge = _turnAboutRollsOutAlongEdge ? true : null,
            TurnAboutRollOutOffsetFt = (_turnAboutRollOutOffsetFt > 0.0) ? _turnAboutRollOutOffsetFt : null,
            TurnAboutReversalOnEdgeBearing = _turnAboutReversalOnEdgeBearing ? true : null,
            TurnAboutSquareStopLine = _turnAboutSquareStopLine ? true : null,
            TurnAboutBrake = _turnAboutBrake is { } brake
                ? new TurnAboutBrakeDto
                {
                    EndLat = brake.EndPoint.Lat,
                    EndLon = brake.EndPoint.Lon,
                    BearingDeg = brake.BearingDeg,
                    PivotKts = brake.PivotKts,
                    DecelRateKts = brake.DecelRateKts,
                }
                : null,
            TurnAboutHold = _turnAboutHold is { } hold
                ? new TurnAboutHoldDto
                {
                    StopLat = hold.StopPoint.Lat,
                    StopLon = hold.StopPoint.Lon,
                    BearingDeg = hold.BearingDeg,
                    DecelRateKts = hold.DecelRateKts,
                    Taxiway = hold.Taxiway,
                    Runway = hold.Runway,
                    UnableSaid = hold.UnableSaid,
                }
                : null,
        };

    private void RestorePlaybackProgress(GroundNavigatorPlaybackDto saved)
    {
        _arcBearingFromCenterDeg = saved.ArcBearingFromCenterDeg;
        _arcRemainingSweepDeg = saved.ArcRemainingSweepDeg;
        _bezierT = saved.BezierT;
        _bezierTraveledFt = saved.BezierTraveledFt;
        _bezierLeadInRemainingFt = saved.BezierLeadInRemainingFt;
        _arcEntryOffsetLatDeg = saved.ArcEntryOffsetLatDeg;
        _arcEntryOffsetLonDeg = saved.ArcEntryOffsetLonDeg;
        _arcEntryTravelledFt = saved.ArcEntryTravelledFt;
        _arcEntryBlendFt = saved.ArcEntryBlendFt;
        _arcEntryPending = saved.ArcEntryPending;
        _cumulativeTurnSinceAdvanceDeg = saved.CumulativeTurnSinceAdvanceDeg;
        _headingAfterLastTickDeg = saved.HeadingAfterLastTickDeg;
    }

    private static PathPrimitiveDto ToPrimitiveDto(PathPrimitive primitive) =>
        primitive switch
        {
            PathPrimitiveStraight s => new StraightPrimitiveDto
            {
                LengthFt = s.LengthFt,
                ToNodeId = s.ToNodeId,
                FromLat = s.FromLat,
                FromLon = s.FromLon,
                ToLat = s.ToLat,
                ToLon = s.ToLon,
                BearingDeg = s.BearingDeg,
            },
            PathPrimitiveBezier b => new BezierPrimitiveDto
            {
                LengthFt = b.LengthFt,
                ToNodeId = b.ToNodeId,
                P0Lat = b.Curve.P0Lat,
                P0Lon = b.Curve.P0Lon,
                P1Lat = b.Curve.P1Lat,
                P1Lon = b.Curve.P1Lon,
                P2Lat = b.Curve.P2Lat,
                P2Lon = b.Curve.P2Lon,
                P3Lat = b.Curve.P3Lat,
                P3Lon = b.Curve.P3Lon,
                EntryTangentBearingDeg = b.EntryTangentBearingDeg,
                ExitTangentBearingDeg = b.ExitTangentBearingDeg,
            },
            PathPrimitiveSlowTurn t => ToSlowTurnDto(t),
            _ => throw new InvalidOperationException($"[Nav] snapshot: no DTO for path primitive {primitive.GetType().Name}"),
        };

    private static SlowTurnPrimitiveDto ToSlowTurnDto(PathPrimitiveSlowTurn t) =>
        new()
        {
            LengthFt = t.LengthFt,
            ToNodeId = t.ToNodeId,
            CenterLat = t.CenterLat,
            CenterLon = t.CenterLon,
            RadiusFt = t.RadiusFt,
            StartBearingFromCenterDeg = t.StartBearingFromCenterDeg,
            SweepDeg = t.SweepDeg,
            RightTurn = t.RightTurn,
            EntryTangentBearingDeg = t.EntryTangentBearingDeg,
            ExitTangentBearingDeg = t.ExitTangentBearingDeg,
            MaxSpeedKts = t.MaxSpeedKts,
        };

    private static PathPrimitiveSlowTurn FromSlowTurnDto(SlowTurnPrimitiveDto t) =>
        new()
        {
            Kind = PathPrimitiveKind.SlowTurn,
            LengthFt = t.LengthFt,
            ToNodeId = t.ToNodeId,
            CenterLat = t.CenterLat,
            CenterLon = t.CenterLon,
            RadiusFt = t.RadiusFt,
            StartBearingFromCenterDeg = t.StartBearingFromCenterDeg,
            SweepDeg = t.SweepDeg,
            RightTurn = t.RightTurn,
            EntryTangentBearingDeg = t.EntryTangentBearingDeg,
            ExitTangentBearingDeg = t.ExitTangentBearingDeg,
            MaxSpeedKts = t.MaxSpeedKts,
        };

    private static PathPrimitive FromPrimitiveDto(PathPrimitiveDto dto) =>
        dto switch
        {
            StraightPrimitiveDto s => new PathPrimitiveStraight
            {
                Kind = PathPrimitiveKind.Straight,
                LengthFt = s.LengthFt,
                ToNodeId = s.ToNodeId,
                FromLat = s.FromLat,
                FromLon = s.FromLon,
                ToLat = s.ToLat,
                ToLon = s.ToLon,
                BearingDeg = s.BearingDeg,
            },
            BezierPrimitiveDto b => new PathPrimitiveBezier
            {
                Kind = PathPrimitiveKind.Bezier,
                LengthFt = b.LengthFt,
                ToNodeId = b.ToNodeId,
                Curve = new CubicBezier(b.P0Lat, b.P0Lon, b.P1Lat, b.P1Lon, b.P2Lat, b.P2Lon, b.P3Lat, b.P3Lon),
                EntryTangentBearingDeg = b.EntryTangentBearingDeg,
                ExitTangentBearingDeg = b.ExitTangentBearingDeg,
            },
            SlowTurnPrimitiveDto t => FromSlowTurnDto(t),
            _ => throw new InvalidOperationException($"[Nav] snapshot restore: unknown path primitive DTO {dto.GetType().Name}"),
        };
}
