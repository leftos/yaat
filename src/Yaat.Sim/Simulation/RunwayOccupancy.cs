using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Simulation;

/// <summary>
/// How an aircraft is using a runway, in priority order: when more than one kind fits, the earlier one wins
/// (a rolling departure is <see cref="Departing"/>, never also <see cref="OnSurface"/>).
/// </summary>
public enum RunwayUseKind
{
    /// <summary>On the pavement, aligned with the runway axis, and rolling (takeoff roll has started — 7110.65 §3-9-6).</summary>
    Departing,

    /// <summary>Airborne over the pavement below threshold-crossing height (P/CG THRESHOLD CROSSING HEIGHT).</summary>
    Landing,

    /// <summary>On the pavement and aligned with the runway axis: lined up, holding in position, rolling out, back-taxiing.</summary>
    OnSurface,

    /// <summary>Airborne inside two miles of the landing threshold on the final approach course (7110.65 §3-7-6).</summary>
    ShortFinal,

    /// <summary>
    /// Airborne on the final approach course inside the 6 nm traffic-advisory ring (<see cref="RunwayOccupancy.IsOnFinal"/>).
    /// Never produced by <see cref="RunwayOccupancy.ClassifyByGeometry"/>; consumers that need the wider ring (the solo evaluator)
    /// synthesize it.
    /// </summary>
    OnFinal,

    /// <summary>On the pavement but not aligned with it — taxiing across, or leaving via an exit.</summary>
    Crossing,

    /// <summary>
    /// On the ground off the pavement with part of it past the runway's holding position marking (AIM 2-3-5.a.1): approaching
    /// the runway to hold short with a part more than <see cref="RunwayOccupancy.HoldLineFoulToleranceFt"/> past the marking, or
    /// stopped or restricted short of the marking with a part that far past it — leaving the runway, or cleared past the marking
    /// to cross it or line up. A leaving aircraft's tail over the runway's strict paved half-width counts as past the marking
    /// whatever the nearest bar (AIM 4-3-21.b). Moving unrestricted, a leaver or a cleared aircraft is not a fouler. Only a
    /// phase-driven aircraft with a ground layout is classified so (<see cref="RunwayOccupancy.Classify"/>); the controller-side
    /// consumers opt in through <see cref="RunwayOccupancy.FoulsRunway"/>, and <see cref="RunwayOccupancy.OccupiesSurface"/> stays false for it.
    /// </summary>
    Fouling,
}

/// <summary>One aircraft's use of one runway.</summary>
public sealed record RunwayUse(string Callsign, RunwayInfo Runway, RunwayUseKind Kind);

/// <summary>
/// Classifies an aircraft against a runway independently of its phases, so runway consumers (occupancy advisories,
/// ground-conflict priority, the occupied-runway go-around) can see aircraft the phase machinery does not drive.
///
/// Phase evidence takes precedence over geometry: an aircraft in <see cref="LinedUpAndWaitingPhase"/> is
/// <see cref="RunwayUseKind.OnSurface"/> whether or not its position passes the pavement test (it may be holding at a
/// far-side taxiway node), and a phase-driven aircraft whose phase says nothing about the runway is never an occupant: a
/// <see cref="RunwayUseKind.Crossing"/> on its pavement, a <see cref="RunwayUseKind.Fouling"/> off it past its holding position
/// marking, else nothing — so phase-driven traffic keeps the occupant answers the consumers gave before this classifier existed.
/// Geometry alone decides only for aircraft with no phases at all.
///
/// Datums follow the 7110.65: the <em>pavement</em> rectangle for surface kinds (the pavement behind a displaced
/// threshold is usable for takeoff and rollout, AIM 2-3-3.h.2) and the <em>landing</em> threshold
/// (<see cref="LandingThreshold"/>) for <see cref="RunwayUseKind.ShortFinal"/> and the distance/time helpers (§3-10-3 is
/// written from the landing threshold). AGL is measured from the aligned runway end's elevation, not the field's.
/// </summary>
public static class RunwayOccupancy
{
    /// <summary>
    /// Lateral slack (feet) beyond the runway half-width for the pavement test — covers graph-node vs centerline
    /// placement jitter without reaching a parallel taxiway. Parallel runways are at least 300 ft apart (§3-8-3), so
    /// the slack can never bleed into one.
    /// </summary>
    public const double LateralSlackFt = 30.0;

    /// <summary>
    /// How far (ft) a part of an aircraft must be past a runway's holding position marking — nearer the centreline than the
    /// line of the nearest bar on its side, within <see cref="HoldLineFootprint.MarkedBarReachFt"/> of that bar along the
    /// runway — to count as past it (<see cref="RunwayUseKind.Fouling"/>). Clears the nose of a correct hold, which stops
    /// within <see cref="GroundNavigator.SetBackStopMarginFt"/> of the marking.
    /// </summary>
    public const double HoldLineFoulToleranceFt = 5.0;

    /// <summary>
    /// Ground speed (kts) at or below which an aircraft counts as stopped: a leaving aircraft stopped with part of it still inside
    /// a hold line fouls the runway, and a stopped occupant is never projected clear of it by the occupied-runway go-around.
    /// </summary>
    public const double StoppedGroundSpeedKts = 1.0;

    /// <summary>
    /// Heading tolerance (degrees, modulo 180) of the runway axis within which an aircraft past a hold line is neither approaching
    /// nor leaving the runway — on a parallel taxiway, or turning about — and fouls it only when stopped or restricted. Keeps a
    /// few degrees of drift from flipping the direction. Past a runway end, where the distance is measured to the end, the same
    /// angle off the line of constant distance makes a taxiway passing the end neither approaching nor leaving.
    /// </summary>
    public const double DirectionlessAxisToleranceDeg = 30.0;

    /// <summary>
    /// Axis tolerance (degrees, modulo 180) separating an aircraft using the runway from one crossing or leaving it.
    /// Tight enough that a standard 30° high-speed exit reads as <see cref="RunwayUseKind.Crossing"/>; modulo 180 so a
    /// back-taxi (P/CG BACK-TAXI, §3-1-3.d) is <see cref="RunwayUseKind.OnSurface"/>.
    /// </summary>
    public const double SurfaceAxisToleranceDeg = 20.0;

    /// <summary>
    /// Track tolerance (degrees) for "on the final approach course". §5-9-2 TBL 5-9-1 permits intercepts up to 30°
    /// for fixed-wing and 45° for helicopters; one number for both, shared with the approach handler's on-final test.
    /// </summary>
    public const double FinalTrackToleranceDeg = 45.0;

    /// <summary>§3-7-6: the runway environment protected while an arrival is inside two miles of the threshold.</summary>
    public const double ShortFinalDistanceNm = 2.0;

    /// <summary>Cross-track cap for <see cref="RunwayUseKind.ShortFinal"/>, so a parallel-runway arrival never matches.</summary>
    public const double ShortFinalCrossTrackNm = 0.3;

    /// <summary>AGL ceiling for <see cref="RunwayUseKind.ShortFinal"/> — turbine traffic-pattern altitude (AIM 4-3-3).</summary>
    public const double ShortFinalAglCeilingFt = 1500.0;

    /// <summary>Track tolerance for <see cref="IsOnFinal"/> — an engineering tolerance for sampled tracks joining the final, not a rule.</summary>
    public const double OnFinalTrackToleranceDeg = 30.0;

    /// <summary>
    /// Cross-track cap for <see cref="IsOnFinal"/>: a 10° wedge from the threshold, floored at 0.3 nm and capped at 1 nm. Parallel
    /// runways are closer than that (OAK 28L/28R ≈ 0.4 nm), so callers pick the runway with <see cref="ClosestFinal"/>.
    /// </summary>
    public const double OnFinalCrossTrackNm = 1.0;
    public const double OnFinalCrossTrackFloorNm = 0.3;
    public const double OnFinalWedgeDeg = 10.0;

    /// <summary>Threshold-crossing height; below it an airborne aircraft over the pavement is landing.</summary>
    public const double LandingAglCeilingFt = 50.0;

    /// <summary>
    /// Air-taxi ceiling (P/CG AIR TAXI, §3-11-1.c, AIM 4-3-17.b.3: "normally not above 100 feet AGL"). A rotorcraft over
    /// the pavement below it is a surface movement (§3-11-3 NOTE: air-taxiing helicopters "are considered to be taxiing
    /// aircraft"; AIM 4-3-17.b: taxi, hover taxi and air taxi "are considered to be ground movements"), not an aircraft
    /// in flight. Hover taxi is a subset of air taxi, so the ceiling is not the 25 ft hover-taxi request height.
    /// </summary>
    public const double RotorcraftAirTaxiCeilingFt = 100.0;

    /// <summary>
    /// Hover-taxi speed (§3-11-1.b, P/CG HOVER TAXI: "below 20 knots"). Below it a rotorcraft is stationary over a point
    /// and its heading says nothing about whether it is vacating the runway (§3-11-5 point operations, §3-11-6.a diverse
    /// directions) — a hover check or a crosswind spot landing is still on the runway.
    /// </summary>
    public const double RotorcraftHoverTaxiMaxGroundSpeedKts = 20.0;

    /// <summary>
    /// Ground speed (knots) above which an aligned aircraft on the pavement is unambiguously on its takeoff roll: above
    /// every taxi and back-taxi speed (crews back-taxi at 20–30 kt, §3-7-2.j "without delay"). A jet reaches it 5–7 s
    /// after brake release, a light single ~12 s — the fallback once <see cref="RollStartAccelerationKtPerSec"/> can no
    /// longer be measured, and the only test when there is no sample history.
    /// </summary>
    public const double DepartingMinGroundSpeedKts = 35.0;

    /// <summary>
    /// Earlier roll-start test for feed-driven aircraft: at or above this speed (where a taxi has finished accelerating —
    /// numerically the §3-11-1.b hover-taxi figure) <em>and</em> still accelerating at
    /// <see cref="RollStartAccelerationKtPerSec"/> over <see cref="RollStartWindowSeconds"/>. 2.5 kt/s (≈ 0.12 g) is
    /// below the slowest real takeoff (a C172 at ~3 kt/s) and above any taxi-up. The 4 s window is the surveillance
    /// noise floor, not a preference; the result is "roll start + ~4 s ± 1 s", always late, never early, and halves the
    /// category spread the fixed gate has (jet 6 s vs light single 12 s) that the §3-9-6 / §3-10-3 clocks inherit.
    /// </summary>
    public const double RollStartMinGroundSpeedKts = 20.0;
    public const double RollStartAccelerationKtPerSec = 2.5;
    public const double RollStartWindowSeconds = 4.0;

    /// <summary>
    /// Vertical-speed cap (fpm) for "not climbing" on short final. Level at MDA and a level low approach are legal
    /// (P/CG FINAL APPROACH POINT, §3-10-10), so only a climbing aircraft is excluded.
    /// </summary>
    public const double NotClimbingMaxFpm = 100.0;

    /// <summary>
    /// Classifies <paramref name="ac"/> against <paramref name="runway"/>. Phase evidence first
    /// (<see cref="ClassifyByPhase"/>); geometry (<see cref="ClassifyByGeometry"/>) only for aircraft with no phases;
    /// a phase-driven aircraft on the pavement in any other phase is a <see cref="RunwayUseKind.Crossing"/>, and off it past the
    /// runway's holding position marking a <see cref="RunwayUseKind.Fouling"/> (<see cref="FoulsHoldLine"/>) — a leaving
    /// aircraft whose tail is still over the strict paved half-width counts as past the marking, however far from a bar.
    /// <paramref name="layout"/> supplies the landing-threshold displacement and the hold-short bars, and may be null (pavement
    /// threshold, and no aircraft is fouling).
    /// </summary>
    public static RunwayUse? Classify(AircraftState ac, RunwayInfo runway, AirportGroundLayout? layout)
    {
        RunwayUseKind? kind =
            ClassifyByPhase(ac, runway) ?? (ac.Phases is null ? ClassifyByGeometry(ac, runway, layout) : ClassifyByPosition(ac, runway, layout));
        if (kind == RunwayUseKind.Departing && ac.LiveTraffic is { LandedOnRunway: true })
        {
            // The runway-use observer saw this shadow land: its rollout is not a takeoff roll (geometry cannot tell).
            kind = RunwayUseKind.OnSurface;
        }

        return kind is { } k ? new RunwayUse(ac.Callsign, runway, k) : null;
    }

    /// <summary>
    /// A phase-driven aircraft whose phase says nothing about <paramref name="runway"/>: <see cref="RunwayUseKind.Crossing"/> on
    /// its pavement, <see cref="RunwayUseKind.Fouling"/> past its hold line (<see cref="FoulsHoldLine"/>), else nothing.
    /// </summary>
    private static RunwayUseKind? ClassifyByPosition(AircraftState ac, RunwayInfo runway, AirportGroundLayout? layout)
    {
        if (IsOnPavement(ac, runway))
        {
            return RunwayUseKind.Crossing;
        }

        return ((layout is not null) && IsLayoutOf(layout, runway) && FoulsHoldLine(ac, runway, layout)) ? RunwayUseKind.Fouling : null;
    }

    /// <summary>
    /// Whether <paramref name="layout"/> is the ground layout of <paramref name="runway"/>'s airport. Designators repeat across
    /// airports, and the bars of another airport's runway of the same name say nothing about this one.
    /// </summary>
    internal static bool IsLayoutOf(AirportGroundLayout layout, RunwayInfo runway) => SameAirport(runway.AirportId, layout.AirportId);

    /// <summary>
    /// Whether an aircraft on the ground off <paramref name="runway"/>'s pavement fouls it: a judged part of its body
    /// (<see cref="PartsJudged"/>) more than <see cref="HoldLineFoulToleranceFt"/> past the holding position marking
    /// (<see cref="DepthPastMarkingFt"/>) or over the strict paved half-width whatever the bars (<see cref="AnyPartPastTheMarking"/>:
    /// a leaving aircraft's tail over the pavement is past the marking; on the far side of a crossing, the tail against the far bar
    /// it crosses to, <see cref="TailInsideTheMarking"/>), and either stopped or restricted short of the marking
    /// (<see cref="IsStoppedOrRestricted"/>) or approaching the runway to hold short of it (<see cref="IsApproachingToHoldShort"/>).
    /// A moving aircraft with nothing stopping it is not a fouler when it is leaving the runway (clear of it) or cleared past this
    /// marking (a crossing or line-up under way, which becomes a runway use once on the pavement).
    /// </summary>
    private static bool FoulsHoldLine(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout)
    {
        if (!ac.IsOnGround)
        {
            return false;
        }

        var body = AircraftBody.Of(ac.AircraftType);
        (LatLon, double) pose = (ac.Position, ac.TrueHeading.Degrees);
        (GroundNode? bar, bool farSide) = FoulingBar(ac, runway, layout);
        bool pastTheMarking = farSide
            ? TailInsideTheMarking(layout, runway, body, pose, bar)
            : AnyPartPastTheMarking(layout, runway, body, PartsJudged(ac, runway, layout, body), pose, bar);
        return pastTheMarking && (IsStoppedOrRestricted(ac, runway, layout, body) || IsApproachingToHoldShort(ac, runway, layout, body));
    }

    /// <summary>
    /// The bar an aircraft off <paramref name="runway"/>'s pavement is judged <see cref="RunwayUseKind.Fouling"/> against
    /// (<see cref="FoulsHoldLine"/>): on the far side of a crossing of this runway, the crossing's far bar
    /// (<see cref="CrossingFarBarOf"/>); otherwise the nearest of the runway's bars on its main gear's side
    /// (<see cref="RunwayHoldBars.NearestSameSideBar"/>). Null when that side has no bar.
    /// </summary>
    /// <param name="ac">The aircraft.</param>
    /// <param name="runway">The runway.</param>
    /// <param name="layout">The ground layout of the runway's airport.</param>
    /// <returns>The judged bar, or null.</returns>
    internal static GroundNode? FoulingBarOf(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout) => FoulingBar(ac, runway, layout).Bar;

    /// <summary>The bar of <see cref="FoulingBarOf"/>, and whether it is a crossing's far bar.</summary>
    private static (GroundNode? Bar, bool FarSide) FoulingBar(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout) =>
        CrossingFarBarOf(ac, runway, layout, ac.Position) is { } farBar
            ? (farBar, true)
            : (RunwayHoldBars.NearestSameSideBar(layout, runway, ac.Position), false);

    /// <summary>
    /// Whether an aircraft on the ground has a judged part (<see cref="PartsJudged"/>) past <paramref name="runway"/>'s holding
    /// position marking (<see cref="AnyPartPastTheMarking"/>), moving or stopped: the past-the-marking half of
    /// <see cref="FoulsHoldLine"/> without its stop condition, for an aircraft "taxiing to LUAW" (7110.65 3-9-4.c.1(a)).
    /// </summary>
    /// <param name="ac">The aircraft.</param>
    /// <param name="runway">The runway.</param>
    /// <param name="layout">The ground layout of the runway's airport.</param>
    /// <returns>True when a judged part is past the marking.</returns>
    internal static bool AnyPartPastTheHoldLine(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout)
    {
        if (!ac.IsOnGround)
        {
            return false;
        }

        var body = AircraftBody.Of(ac.AircraftType);
        (LatLon, double) pose = (ac.Position, ac.TrueHeading.Degrees);
        return AnyPartPastTheMarking(
            layout,
            runway,
            body,
            PartsJudged(ac, runway, layout, body),
            pose,
            RunwayHoldBars.NearestSameSideBar(layout, runway, ac.Position)
        );
    }

    /// <summary>
    /// The pilot rule for ground-conflict priority (AIM 2-3-5.a.1, 4-3-21.b): an aircraft on the ground leaving
    /// <paramref name="runway"/> (<see cref="IsLeavingForPriority"/>) whose tail is still over its strict paved half-width or more
    /// than <see cref="HoldLineFoulToleranceFt"/> inside the holding position marking that applies to it
    /// (<see cref="TailInsideTheMarking"/>, against the bar <see cref="LeavingBarOf"/> picks) has not finished vacating it. Moving or stopped,
    /// restricted or not: unlike the controller definition, a leaver keeps vacating until its tail is out. Only for
    /// <paramref name="layout"/>'s own runways (<see cref="IsLayoutOf"/>).
    /// </summary>
    /// <param name="ac">The aircraft.</param>
    /// <param name="body">
    /// The aircraft's body (<see cref="AircraftBody.Of"/> of its type), resolved once by a caller that asks about many runways.
    /// </param>
    /// <param name="runway">The runway.</param>
    /// <param name="layout">The ground layout of the runway's airport.</param>
    /// <returns>True while the aircraft is vacating the runway.</returns>
    public static bool IsVacating(AircraftState ac, AircraftBody body, RunwayInfo runway, AirportGroundLayout layout)
    {
        if (!ac.IsOnGround || !IsLayoutOf(layout, runway) || !TailCanBeInside(layout, runway, body, ac.Position))
        {
            return false;
        }

        (LatLon, double) pose = (ac.Position, ac.TrueHeading.Degrees);
        return IsLeavingForPriority(ac, runway, layout, body)
            && TailInsideTheMarking(layout, runway, body, pose, LeavingBarOf(ac, runway, layout, ac.Position));
    }

    /// <summary>
    /// The bar a leaving aircraft's tail is judged against: a crossing's far bar (<see cref="CrossingFarBarOf"/>), else the target
    /// hold-short of an aircraft exiting <paramref name="runway"/> (<see cref="RunwayExitPhase.TargetHoldShortNode"/>) when it is one
    /// of this runway's bars on <paramref name="position"/>'s side of the centreline: the runway is vacated when the tail passes the
    /// bar the exit holds at (AIM 4-3-21.b), however far along the runway from where it left the pavement. Null otherwise, which
    /// leaves the nearest bar on that side.
    /// </summary>
    private static GroundNode? LeavingBarOf(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout, LatLon position)
    {
        if (CrossingFarBarOf(ac, runway, layout, position) is { } farBar)
        {
            return farBar;
        }

        if ((ac.Phases?.CurrentPhase is not RunwayExitPhase { TargetHoldShortNode: { } exitBar }) || !IsBarOf(layout, exitBar.Id, runway))
        {
            return null;
        }

        return (RunwayHoldBars.IsRightOfCentreline(runway, exitBar.Position) == RunwayHoldBars.IsRightOfCentreline(runway, position))
            ? exitBar
            : null;
    }

    /// <summary>
    /// Whether the tail of an aircraft leaving <paramref name="runway"/> is still over its strict paved half-width or more than
    /// <see cref="HoldLineFoulToleranceFt"/> inside the holding position marking that applies to it: the leaving bar
    /// (<see cref="LeavingBarOf"/>) when there is one, judged wherever the tail lies along the runway. On the far side of a
    /// crossing of this runway whose target is one of its bars, that is the target, the far bar it crosses to: a straight-over leg
    /// runs along the far taxiway's line to its bar, more than <see cref="HoldLineFootprint.MarkedBarReachFt"/> along the runway
    /// from where it left the pavement. For an aircraft exiting the runway it is the exit's own bar, the one the exit holds at,
    /// however far along the runway from where it left the pavement. Otherwise the nearest bar on its side
    /// (<see cref="AnyPartPastTheMarking"/>).
    /// </summary>
    /// <param name="leavingBar">
    /// The bar the leaver's tail is judged against: <see cref="LeavingBarOf"/> at the pose's position (a crossing's far bar, or an
    /// exiting aircraft's own exit bar) for <see cref="IsVacating"/>, a crossing's far bar for the fouling test
    /// (<see cref="FoulsHoldLine"/>); null when it has none.
    /// </param>
    private static bool TailInsideTheMarking(
        AirportGroundLayout layout,
        RunwayInfo runway,
        AircraftBody body,
        (LatLon Position, double HeadingDeg) pose,
        GroundNode? leavingBar
    )
    {
        if (leavingBar is null)
        {
            return AnyPartPastTheMarking(layout, runway, body, TailOnly, pose, RunwayHoldBars.NearestSameSideBar(layout, runway, pose.Position));
        }

        LatLon tail = body.PointOf(AircraftBodyPart.Tail, pose.Position, pose.HeadingDeg);
        return IsOverStrictPavement(tail, runway)
            || (RunwayHoldBars.DepthPastMarkingFt(layout, runway, leavingBar, tail, pose.Position) > HoldLineFoulToleranceFt);
    }

    /// <summary>
    /// The far bar of the aircraft's crossing of <paramref name="runway"/>: the crossing's target (<see cref="CrossingTargetOf"/>)
    /// when it is one of this runway's bars on <paramref name="position"/>'s side of the centreline. Null for any other phase, a
    /// target that is not a bar, or a main gear still on the near side.
    /// </summary>
    private static GroundNode? CrossingFarBarOf(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout, LatLon position)
    {
        if (
            (ac.Phases?.CurrentPhase is not CrossingRunwayPhase crossing)
            || (CrossingTargetOf(layout, crossing, runway) is not { } target)
            || !IsBarOf(layout, target.Id, runway)
        )
        {
            return null;
        }

        return (RunwayHoldBars.IsRightOfCentreline(runway, target.Position) == RunwayHoldBars.IsRightOfCentreline(runway, position)) ? target : null;
    }

    /// <summary>
    /// The prefilter of <see cref="IsVacating"/>: the tail lies half the body's length from the main gear at
    /// <paramref name="position"/>, so it can be over <paramref name="runway"/>'s strict pavement or inside one of its bars' line
    /// only when the main gear lies within half that length of the farther of the paved half-width and the outer end of the
    /// runway's farthest bar's marking (<see cref="RunwayReach.InsideFt"/>). Judged on a flat plane
    /// (<see cref="RunwayReach.FlatCentrelineFt"/>) with a margin far wider than the plane's error over an airport, so it never
    /// rules out a runway the exact geometry would keep. False rules the runway out; true decides nothing.
    /// </summary>
    private static bool TailCanBeInside(AirportGroundLayout layout, RunwayInfo runway, AircraftBody body, LatLon position)
    {
        RunwayReach reach = ReachOf(layout, runway);
        double reachFt = reach.InsideFt + (body.LengthFt / 2.0);
        return reach.FlatCentrelineFt(position) <= ((reachFt * FlatReachMargin) + FlatReachPadFt);
    }

    /// <summary>Feet per degree of latitude.</summary>
    private const double FeetPerDegreeLat = 60.0 * GeoMath.FeetPerNm;

    /// <summary>Factor on <see cref="TailCanBeInside"/>'s reach covering the flat plane's error.</summary>
    private const double FlatReachMargin = 1.05;

    /// <summary>Feet added to <see cref="TailCanBeInside"/>'s reach covering the flat plane's error close to the centreline.</summary>
    private const double FlatReachPadFt = 10.0;

    /// <summary>
    /// How far a runway's inside reaches from its centreline, and its centreline on a flat plane about its first end, for
    /// <see cref="TailCanBeInside"/>.
    /// </summary>
    /// <param name="InsideFt">
    /// The farther of the strict paved half-width and the runway's farthest bar from the centreline plus half the taxiway width
    /// (<see cref="HoldShortStandoff.TaxiwayWidthProxyFt"/>), the farthest its marking can reach (ft).
    /// </param>
    /// <param name="End1">The centreline's first end, the plane's origin.</param>
    /// <param name="FeetPerDegreeLon">Feet per degree of longitude at the runway's mid latitude.</param>
    /// <param name="AxisX">East component of the unit vector from the first end to the second.</param>
    /// <param name="AxisY">North component of that unit vector.</param>
    /// <param name="LengthFt">The centreline's length on the plane (ft).</param>
    private sealed record RunwayReach(double InsideFt, LatLon End1, double FeetPerDegreeLon, double AxisX, double AxisY, double LengthFt)
    {
        /// <summary>How far (ft) <paramref name="position"/> lies from the centreline segment on the flat plane.</summary>
        public double FlatCentrelineFt(LatLon position)
        {
            double x = (position.Lon - End1.Lon) * FeetPerDegreeLon;
            double y = (position.Lat - End1.Lat) * FeetPerDegreeLat;
            double alongFt = Math.Clamp((x * AxisX) + (y * AxisY), 0.0, LengthFt);
            double dx = x - (alongFt * AxisX);
            double dy = y - (alongFt * AxisY);
            return Math.Sqrt((dx * dx) + (dy * dy));
        }

        /// <summary>The reach of <paramref name="runway"/> with the bars of <paramref name="layout"/>.</summary>
        public static RunwayReach Of(AirportGroundLayout layout, RunwayInfo runway)
        {
            double farthestBarFt = RunwayHoldBars
                .RunwayBars(layout, runway)
                .Select(bar => RunwayHoldBars.CentrelineFt(runway, bar.Position))
                .DefaultIfEmpty(0.0)
                .Max();
            double feetPerDegreeLon = FeetPerDegreeLat * Math.Cos(((runway.Lat1 + runway.Lat2) / 2.0) * Math.PI / 180.0);
            double eastFt = (runway.Lon2 - runway.Lon1) * feetPerDegreeLon;
            double northFt = (runway.Lat2 - runway.Lat1) * FeetPerDegreeLat;
            double lengthFt = Math.Sqrt((eastFt * eastFt) + (northFt * northFt));
            (double axisX, double axisY) = (lengthFt > 0.0) ? (eastFt / lengthFt, northFt / lengthFt) : (0.0, 0.0);
            return new RunwayReach(
                Math.Max(runway.WidthFt / 2.0, farthestBarFt + (HoldShortStandoff.TaxiwayWidthProxyFt(runway.WidthFt) / 2.0)),
                new LatLon(runway.Lat1, runway.Lon1),
                feetPerDegreeLon,
                axisX,
                axisY,
                lengthFt
            );
        }
    }

    /// <summary>
    /// Each layout's <see cref="RunwayReach"/> of each runway, by the runway's airport and identifier, computed on first use and
    /// held with the layout like <see cref="RunwayHoldBars"/>' own bar index.
    /// </summary>
    private static readonly ConditionalWeakTable<
        AirportGroundLayout,
        ConcurrentDictionary<(string AirportId, RunwayIdentifier Id), RunwayReach>
    > Reaches = [];

    private static RunwayReach ReachOf(AirportGroundLayout layout, RunwayInfo runway) =>
        Reaches
            .GetValue(layout, static _ => new ConcurrentDictionary<(string AirportId, RunwayIdentifier Id), RunwayReach>())
            .GetOrAdd((runway.AirportId, runway.Id), static (_, arg) => RunwayReach.Of(arg.Layout, arg.Runway), (Layout: layout, Runway: runway));

    /// <summary>
    /// Whether the aircraft is leaving <paramref name="runway"/> for <see cref="IsVacating"/>, the phase first: an exit from this
    /// runway or a hold after it, a pull-forward off this runway (<see cref="ClearRunwayPhase.RunwayNodeId"/> one of its nodes), or a
    /// hold-short with its tail over this runway is leaving; a crossing of this runway (<see cref="CrossingTargetOf"/>) is leaving
    /// once its main gear is over the strict pavement or across the centreline from its approach node (the near bar it held at),
    /// and not before; a hold-short at one of this
    /// runway's bars is approaching. With no phase evidence the pose decides:
    /// facing away from the centreline (<see cref="FacingOf"/>), and neither way within
    /// <see cref="DirectionlessAxisToleranceDeg"/> of the axis.
    /// </summary>
    private static bool IsLeavingForPriority(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout, AircraftBody body)
    {
        Phase? phase = ac.Phases?.CurrentPhase;
        if (IsLeavingByPhase(ac, runway) || ((phase is ClearRunwayPhase clearing) && IsNodeOfRunway(layout, clearing.RunwayNodeId, runway)))
        {
            return true;
        }

        if (
            (phase is CrossingRunwayPhase crossing)
            && (CrossingTargetOf(layout, crossing, runway) is not null)
            && layout.Nodes.TryGetValue(crossing.ApproachNodeId, out GroundNode? approach)
        )
        {
            bool farSide = RunwayHoldBars.IsRightOfCentreline(runway, ac.Position) != RunwayHoldBars.IsRightOfCentreline(runway, approach.Position);
            return farSide || IsOverStrictPavement(ac.Position, runway);
        }

        if (phase is HoldingShortPhase holding)
        {
            if ((holding.HoldShort.TailOverRunwayNodeId is { } tailNodeId) && IsNodeOfRunway(layout, tailNodeId, runway))
            {
                return true;
            }

            if (IsBarOf(layout, holding.HoldShort.NodeId, runway))
            {
                return false;
            }
        }

        return FacingOf(body, (ac.Position, ac.TrueHeading.Degrees), runway) == Facing.Away;
    }

    /// <summary>Whether node <paramref name="nodeId"/> names a runway that is the same pavement as <paramref name="runway"/>.</summary>
    private static bool IsNodeOfRunway(AirportGroundLayout layout, int nodeId, RunwayInfo runway) =>
        layout.Nodes.TryGetValue(nodeId, out GroundNode? node) && (node.RunwayId is { } nodeRunway) && nodeRunway.Overlaps(runway.Id);

    /// <summary>Which way a pose points relative to a runway's centreline (<see cref="FacingOf"/>).</summary>
    private enum Facing
    {
        /// <summary>Neither toward nor away: along the runway, turning about, or passing a runway end.</summary>
        Neither,

        /// <summary>Toward the centreline: approaching the runway.</summary>
        Toward,

        /// <summary>Away from the centreline: leaving the runway.</summary>
        Away,
    }

    /// <summary>The nose alone: the part an aircraft approaching a runway leads with.</summary>
    private static readonly AircraftBodyPart[] NoseOnly = [AircraftBodyPart.Nose];

    /// <summary>The tail alone: the last part of an aircraft leaving a runway to clear its marking.</summary>
    private static readonly AircraftBodyPart[] TailOnly = [AircraftBodyPart.Tail];

    /// <summary>
    /// The parts of the aircraft judged against <paramref name="runway"/>'s holding position marking — the nose when approaching
    /// the runway, the tail when leaving it: the nose holding short at one of this runway's bars, the tail on an exit from this
    /// runway or a hold after it, else as its pose says (<see cref="PartsJudgedAt"/>). A correct hold on a stub angled to the
    /// runway leaves the wingtip on the runway side nearer the centreline than the bar; it is not judged.
    /// </summary>
    private static AircraftBodyPart[] PartsJudged(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout, AircraftBody body)
    {
        if ((ac.Phases?.CurrentPhase is HoldingShortPhase holding) && IsBarOf(layout, holding.HoldShort.NodeId, runway))
        {
            return NoseOnly;
        }

        return IsLeavingByPhase(ac, runway) ? TailOnly : PartsJudgedAt(body, (ac.Position, ac.TrueHeading.Degrees), runway);
    }

    /// <summary>
    /// The parts judged for a pose with no phase evidence of its direction (<see cref="FacingOf"/>): the nose facing toward the
    /// centreline, the tail facing away from it, and every part when it faces neither way (so a wingtip may lead).
    /// </summary>
    private static AircraftBodyPart[] PartsJudgedAt(AircraftBody body, (LatLon Position, double HeadingDeg) pose, RunwayInfo runway) =>
        FacingOf(body, pose, runway) switch
        {
            Facing.Toward => NoseOnly,
            Facing.Away => TailOnly,
            _ => AircraftBody.AllParts,
        };

    /// <summary>
    /// Which way <paramref name="body"/> at <paramref name="pose"/> (main-gear position, heading deg true) points relative to
    /// <paramref name="runway"/>'s centreline: <see cref="Facing.Neither"/> when the heading is within
    /// <see cref="DirectionlessAxisToleranceDeg"/> of the runway axis or its nose is no more than the sine of that angle times its
    /// length nearer or farther from the centreline than its tail — abeam the runway the same test, and past a runway end, where
    /// the distance is measured to the end, a taxiway passing the end; else toward or away as the nose lies nearer or farther.
    /// </summary>
    private static Facing FacingOf(AircraftBody body, (LatLon Position, double HeadingDeg) pose, RunwayInfo runway)
    {
        if (AxisDeviationDeg(pose.HeadingDeg, runway) <= DirectionlessAxisToleranceDeg)
        {
            return Facing.Neither;
        }

        double noseFt = RunwayHoldBars.CentrelineFt(runway, body.PointOf(AircraftBodyPart.Nose, pose.Position, pose.HeadingDeg));
        double tailFt = RunwayHoldBars.CentrelineFt(runway, body.PointOf(AircraftBodyPart.Tail, pose.Position, pose.HeadingDeg));
        double closingFt = tailFt - noseFt;
        if (Math.Abs(closingFt) <= (body.LengthFt * Math.Sin(DirectionlessAxisToleranceDeg * Math.PI / 180.0)))
        {
            return Facing.Neither;
        }

        return (closingFt > 0.0) ? Facing.Toward : Facing.Away;
    }

    /// <summary>
    /// Approaching <paramref name="runway"/> with no clearance past its holding position marking: its phase is not about leaving
    /// or crossing this runway, no cleared hold-short of this runway's bar beside it is on its route
    /// (<see cref="IsClearedPastTheMarking"/>), and it faces toward the centreline (<see cref="FacingOf"/>).
    /// </summary>
    private static bool IsApproachingToHoldShort(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout, AircraftBody body)
    {
        if (IsLeavingOrCrossingByPhase(ac, runway, layout) || IsClearedPastTheMarking(ac, runway, layout))
        {
            return false;
        }

        return FacingOf(body, (ac.Position, ac.TrueHeading.Degrees), runway) == Facing.Toward;
    }

    /// <summary>
    /// Whether any of <paramref name="parts"/> of <paramref name="body"/> at <paramref name="pose"/> (main-gear position, heading
    /// deg true) lies over <paramref name="runway"/>'s strict paved half-width (<see cref="IsOverStrictPavement"/>), whatever the
    /// bars, or more than <see cref="HoldLineFoulToleranceFt"/> past its holding position marking (<see cref="DepthPastMarkingFt"/>),
    /// against <paramref name="bar"/>, the nearest of the runway's bars on the pose's side
    /// (<see cref="RunwayHoldBars.NearestSameSideBar"/>, found once for the pose by the caller). Off the pavement, false when that
    /// side has no bar.
    /// </summary>
    private static bool AnyPartPastTheMarking(
        AirportGroundLayout layout,
        RunwayInfo runway,
        AircraftBody body,
        AircraftBodyPart[] parts,
        (LatLon Position, double HeadingDeg) pose,
        GroundNode? bar
    )
    {
        if (AnyPartOverStrictPavement(body, parts, pose, runway))
        {
            return true;
        }

        if (bar is null)
        {
            return false;
        }

        return parts.Any(part =>
            DepthPastMarkingFt(layout, runway, bar, body.PointOf(part, pose.Position, pose.HeadingDeg), pose.Position) > HoldLineFoulToleranceFt
        );
    }

    /// <summary>
    /// Whether <paramref name="point"/> — a body part (<see cref="AircraftBody"/>) or a main-gear position — lies within
    /// <paramref name="runway"/>'s strict paved half-width of its centreline: past the runway edge is AIM 4-3-21.b's "clear of the
    /// runway". Strict, without <see cref="LateralSlackFt"/>: a point computed from the type's dimensions is not snapped to a graph
    /// node, so there is no placement jitter to cover.
    /// </summary>
    public static bool IsOverStrictPavement(LatLon point, RunwayInfo runway) =>
        RunwayHoldBars.CentrelineFt(runway, point) <= StrictHalfWidthFt(runway);

    /// <summary>
    /// <paramref name="runway"/>'s strict paved half-width (ft from the centreline), with no <see cref="LateralSlackFt"/>: the runway
    /// edge line of AIM 4-3-21.b's "past the runway edge".
    /// </summary>
    public static double StrictHalfWidthFt(RunwayInfo runway) => runway.WidthFt / 2.0;

    /// <summary>
    /// Whether any of <paramref name="parts"/> of <paramref name="body"/> at <paramref name="pose"/> (main-gear position, heading
    /// deg true) lies over <paramref name="runway"/>'s strict paved half-width (<see cref="IsOverStrictPavement"/>): an aircraft
    /// whose main gear is off the pavement still obstructs the runway with its nose, tail or a wingtip over it.
    /// </summary>
    /// <param name="body">The aircraft's body.</param>
    /// <param name="parts">The parts judged.</param>
    /// <param name="pose">Main-gear position and heading (deg true).</param>
    /// <param name="runway">The runway.</param>
    /// <returns>True when a judged part is over the strict pavement.</returns>
    public static bool AnyPartOverStrictPavement(
        AircraftBody body,
        IEnumerable<AircraftBodyPart> parts,
        (LatLon Position, double HeadingDeg) pose,
        RunwayInfo runway
    ) => parts.Any(part => IsOverStrictPavement(body.PointOf(part, pose.Position, pose.HeadingDeg), runway));

    /// <summary>
    /// How far (ft) <paramref name="point"/> lies past <paramref name="runway"/>'s holding position marking toward the centreline
    /// (negative short of it): the marking painted at <paramref name="bar"/> (<see cref="RunwayHoldBars.DepthPastMarkingFt"/>). Null
    /// when the bar is more than <see cref="HoldLineFootprint.MarkedBarReachFt"/> from the point along the runway — no marking is
    /// painted over the grass between taxiways.
    /// </summary>
    private static double? DepthPastMarkingFt(AirportGroundLayout layout, RunwayInfo runway, GroundNode bar, LatLon point, LatLon gearPosition)
    {
        if (AlongRunwayFt(runway, point, bar) > HoldLineFootprint.MarkedBarReachFt)
        {
            return null;
        }

        return RunwayHoldBars.DepthPastMarkingFt(layout, runway, bar, point, gearPosition);
    }

    /// <summary>
    /// The phase governs the aircraft's direction for <paramref name="runway"/>: an exit or a hold after it on this runway
    /// (leaving), or a crossing of this runway (cleared past its marking on the near side, leaving it on the far side).
    /// </summary>
    private static bool IsLeavingOrCrossingByPhase(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout) =>
        IsLeavingByPhase(ac, runway)
        || ((ac.Phases?.CurrentPhase is CrossingRunwayPhase crossing) && (CrossingTargetOf(layout, crossing, runway) is not null));

    /// <summary>
    /// The node <paramref name="crossing"/> crosses <paramref name="runway"/> to, when it is a crossing of this runway: its runway
    /// (<see cref="CrossingRunwayPhase.RunwayId"/>) is the same pavement, or, with no runway named, its target is one of this
    /// runway's bars. The target may be a plain taxiway node (a route with one annotated hold-short), so its type is not
    /// required. Null for a crossing of another runway or a target missing from the layout. It names the crossing only: the target
    /// can be the runway's centreline node, whose side of the centreline is survey noise, so the crossing's side is judged
    /// against its approach node (<see cref="CrossingRunwayPhase.ApproachNodeId"/>), the near bar.
    /// </summary>
    private static GroundNode? CrossingTargetOf(AirportGroundLayout layout, CrossingRunwayPhase crossing, RunwayInfo runway)
    {
        bool ofThisRunway =
            (crossing.RunwayId is { Length: > 0 } crossed)
                ? RunwayIdentifier.Parse(crossed).Overlaps(runway.Id)
                : IsBarOf(layout, crossing.TargetNodeId, runway);
        return (ofThisRunway && layout.Nodes.TryGetValue(crossing.TargetNodeId, out GroundNode? target)) ? target : null;
    }

    /// <summary>The phase is an exit from <paramref name="runway"/> or a hold after it: the aircraft is leaving this runway.</summary>
    private static bool IsLeavingByPhase(AircraftState ac, RunwayInfo runway) =>
        (ac.Phases is { CurrentPhase: RunwayExitPhase or HoldingAfterExitPhase } phases) && phases.RunsOn(runway);

    /// <summary>
    /// The phase keeps the tail inside its runway's holding position marking: an exit whose stop leaves it there
    /// (<see cref="RunwayExitPhase.StopsTailInsideRunwayLine"/>, moving or stopped), a hold after an exit stopped inside the
    /// holding distance or held short of another runway, or a <c>CLRWY</c> hold clamped short of another runway
    /// (<see cref="HoldingInPositionPhase.TailInsideRunway"/>). Which runway it is inside is the phase's own;
    /// <see cref="ClassifyByPhase"/> judges that.
    /// </summary>
    public static bool IsTailInsideRunwayState(AircraftState ac) =>
        ac.Phases?.CurrentPhase
            is RunwayExitPhase { StopsTailInsideRunwayLine: true }
                or HoldingAfterExitPhase { StoppedInsideHoldingDistance: true }
                or HoldingAfterExitPhase { HeldShortOfRunway: not null }
                or HoldingInPositionPhase { TailInsideRunway: not null };

    /// <summary>Whether node <paramref name="nodeId"/> is a hold-short bar protecting <paramref name="runway"/>.</summary>
    internal static bool IsBarOf(AirportGroundLayout layout, int nodeId, RunwayInfo runway) =>
        layout.Nodes.TryGetValue(nodeId, out GroundNode? node)
        && (node.Type == GroundNodeType.RunwayHoldShort)
        && (node.RunwayId is { } protectedRunway)
        && protectedRunway.Overlaps(runway.Id);

    /// <summary>
    /// A taxiing aircraft cleared past <paramref name="runway"/>'s holding position marking beside it: its route carries a cleared
    /// hold-short at any of this runway's bars on its side within <see cref="HoldLineFootprint.MarkedBarReachFt"/> of it along the
    /// runway — a crossing cleared before one bar of a wide junction, or a line-up or takeoff clearance that cleared the destination
    /// runway's hold-short — or one that does not hold it the next time it gets there, because it leaves the runway over it.
    /// </summary>
    internal static bool IsClearedPastTheMarking(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout)
    {
        if (ac.Ground.AssignedTaxiRoute is not { } route)
        {
            return false;
        }

        return RunwayHoldBars
            .SameSideBars(layout, runway, ac.Position)
            .Any(bar => (AlongRunwayFt(runway, ac.Position, bar) <= HoldLineFootprint.MarkedBarReachFt) && route.PassesHoldFreely(bar.Id));
    }

    /// <summary>How far (ft) apart <paramref name="point"/> and <paramref name="bar"/> lie measured along <paramref name="runway"/>.</summary>
    private static double AlongRunwayFt(RunwayInfo runway, LatLon point, GroundNode bar) =>
        Math.Abs(GeoMath.AlongTrackDistanceNm(point, bar.Position, runway.TrueHeading)) * GeoMath.FeetPerNm;

    /// <summary>
    /// Stopped (<see cref="StoppedGroundSpeedKts"/>) or restricted short of <paramref name="runway"/>'s holding position marking
    /// (<see cref="IsRestrictedShortOfTheMarking"/>).
    /// </summary>
    private static bool IsStoppedOrRestricted(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout, AircraftBody body) =>
        (ac.GroundSpeed <= StoppedGroundSpeedKts) || IsRestricted(ac, runway, layout, body);

    /// <summary>
    /// Restricted short of <paramref name="runway"/>'s holding position marking, whatever its speed: a hold in effect
    /// (<see cref="IsHoldInEffect"/>), holding short, yielding to traffic by the ground-conflict detector (a zero speed limit with a
    /// yield target — a path blocked by traffic), or with its taxi route stopping it before its body is clear of the marking.
    /// </summary>
    public static bool IsRestrictedShortOfTheMarking(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout) =>
        IsRestricted(ac, runway, layout, AircraftBody.Of(ac.AircraftType));

    private static bool IsRestricted(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout, AircraftBody body) =>
        IsHeldOrYielding(ac) || (ac.Phases?.CurrentPhase is HoldingShortPhase) || RouteStopsShortOfTheMarking(ac, runway, layout, body);

    /// <summary>
    /// A HOLD or GIVEWAY acting on the aircraft now (<see cref="IsHoldInEffect"/>), or a ground-conflict yield
    /// (<see cref="IsYielding"/>): the hold/yield half of <see cref="IsRestrictedShortOfTheMarking"/>, shared with
    /// <see cref="OccupiedRunwayGoAround"/>'s go-around reading.
    /// </summary>
    internal static bool IsHeldOrYielding(AircraftState ac) => IsHoldInEffect(ac) || IsYielding(ac);

    /// <summary>
    /// Yielding to traffic by the ground-conflict detector: a zero speed limit with a yield target (a path blocked by traffic).
    /// </summary>
    private static bool IsYielding(AircraftState ac) =>
        (ac.Ground.SpeedLimit is { } limitKts) && (limitKts <= 0.0) && (ac.Ground.AutoYieldTarget is not null);

    /// <summary>
    /// A HOLD or GIVEWAY that is acting on the aircraft now. A GIVEWAY does not act on its landing runway
    /// (<see cref="AircraftState.HasGiveWayPendingOnLandingRunway"/>) nor during a runway crossing, which runs on until the tail is
    /// past the far marking (<see cref="CrossingRunwayPhase"/>); both apply it once taxiing beyond.
    /// </summary>
    private static bool IsHoldInEffect(AircraftState ac) =>
        ac.Ground.IsImmobile
        && (!ac.HasGiveWayPendingOnLandingRunway)
        && !((ac.Ground.Hold?.Kind == HoldKind.GiveWay) && (ac.Phases?.CurrentPhase is CrossingRunwayPhase));

    /// <summary>
    /// Whether the aircraft's taxi route stops it before its body is clear of <paramref name="runway"/>'s holding position marking:
    /// the first stop ahead — an uncleared hold-short, with the nose at it (<see cref="NoseAt"/>), else the route's end, with the
    /// main gear on its node — leaves a judged part (<see cref="PartsJudgedAt"/>) more than <see cref="HoldLineFoulToleranceFt"/>
    /// past the marking, with the aircraft at that stop facing along the segment ending there.
    /// A route that ends on one of this runway's own bars does not count: the navigator stops it there tail-clear, not centred on
    /// the bar node.
    /// </summary>
    private static bool RouteStopsShortOfTheMarking(AircraftState ac, RunwayInfo runway, AirportGroundLayout layout, AircraftBody body)
    {
        if (ac.Ground.AssignedTaxiRoute is not { } route)
        {
            return false;
        }

        for (int i = Math.Max(0, route.CurrentSegmentIndex); i < route.Segments.Count; i++)
        {
            TaxiRouteSegment segment = route.Segments[i];
            HoldShortPoint? holdShort = route.HoldAtSegmentEnd(i);
            bool isLast = i == (route.Segments.Count - 1);
            if ((holdShort is not { IsCleared: false }) && !isLast)
            {
                continue;
            }

            bool uncleared = holdShort is { IsCleared: false };
            if ((!uncleared) && IsBarOf(layout, segment.ToNodeId, runway))
            {
                return false;
            }

            LatLon stop =
                (holdShort is { IsCleared: false, Latitude: { } lat, Longitude: { } lon }) ? new LatLon(lat, lon) : segment.Edge.ToNode.Position;
            double headingDeg = GeoMath.BearingTo(segment.Edge.FromNode.Position, segment.Edge.ToNode.Position);
            LatLon position = uncleared ? NoseAt(stop, headingDeg, body) : stop;
            return AnyPartPastTheMarking(
                layout,
                runway,
                body,
                PartsJudgedAt(body, (position, headingDeg), runway),
                (position, headingDeg),
                RunwayHoldBars.NearestSameSideBar(layout, runway, position)
            );
        }

        return false;
    }

    /// <summary>
    /// The main-gear position of <paramref name="body"/> facing <paramref name="headingDeg"/> with its nose at <paramref name="stop"/>:
    /// where the navigator holds an aircraft short (AIM 2-3-5.a.1), half its length back from the stop.
    /// </summary>
    private static LatLon NoseAt(LatLon stop, double headingDeg, AircraftBody body) =>
        GeoMath.ProjectPoint(stop, new TrueHeading(headingDeg).ToReciprocal(), body.LengthFt / 2.0 / GeoMath.FeetPerNm);

    /// <summary>
    /// What the aircraft's current phase says about its runway use, or null when the phase is not a runway phase.
    /// When <paramref name="runway"/> is given the runway the current phase runs on must name the same
    /// pavement; with null the phase alone decides. An aircraft whose tail stays inside its runway's holding position marking
    /// (<see cref="IsTailInsideRunwayState"/>) is on that runway wherever its centre is (AIM 4-3-21.b; 7110.65 3-10-3.a.1: not
    /// clear of the runway). <see cref="HoldingInPositionPhase"/> otherwise, which YAAT also uses as
    /// a generic ground-idle hold, only counts when it is physically on the given runway's pavement, and
    /// <see cref="AirTaxiPhase"/>, a relocation with no runway of its own that is a surface movement (§3-11-3 NOTE) on
    /// whichever pavement it is over. A touch-and-go or stop-and-go is on the surface until it lifts off (its phase's own
    /// liftoff state) and departing thereafter. 7110.65 3-8-2 makes a touch-and-go a departure from touchdown and a
    /// stop-and-go one from its complete stop; YAAT classifies both at liftoff as a simplification. Its consumers judge a
    /// touch-and-go's ground interval by §3-10-3.a.2; a stop-and-go braking toward its stop is a landed aircraft under
    /// §3-10-3.a.1, and §3-10-3.a.2 applies from its complete stop. A low approach is a departure once it crosses the landing threshold of its
    /// assigned runway, until it climbs through 400 ft AGL (where a takeoff hands off); short of the threshold or above that
    /// height the phase says nothing. An aircraft exiting onto another runway of the airport
    /// (<see cref="AirportGroundLayout.TryGetExitRunwayCenterline"/>) is <see cref="RunwayUseKind.OnSurface"/> on that runway while
    /// its outline overlaps its pavement: counted on the exit runway from the moment its nose passes the edge line until its tail
    /// clears it, including while holding after the exit.
    /// </summary>
    public static RunwayUseKind? ClassifyByPhase(AircraftState ac, RunwayInfo? runway)
    {
        PhaseList? phases = ac.Phases;
        Phase? phase = phases?.CurrentPhase;
        if ((phases is null) || (phase is null))
        {
            return null;
        }

        if (phase is AirTaxiPhase)
        {
            return AirTaxiUse(ac, runway);
        }

        if ((runway is not null) && IsOnExitRunway(ac, phase, runway))
        {
            return RunwayUseKind.OnSurface;
        }

        if ((runway is not null) && !phases.RunsOn(runway))
        {
            return null;
        }

        return phase switch
        {
            TakeoffPhase => RunwayUseKind.Departing,
            LandingPhase or HelicopterLandingPhase => ac.IsOnGround ? RunwayUseKind.OnSurface : RunwayUseKind.Landing,
            StopAndGoPhase { HasLiftedOff: true } or TouchAndGoPhase { HasLiftedOff: true } => RunwayUseKind.Departing,
            StopAndGoPhase or TouchAndGoPhase => RunwayUseKind.OnSurface,
            LowApproachPhase => (IsPastAssignedLandingThreshold(ac, phases) && IsBelowDepartureHandOff(ac, phases)) ? RunwayUseKind.Departing : null,
            LineUpPhase or LinedUpAndWaitingPhase => RunwayUseKind.OnSurface,
            RejectedTakeoffPhase => RunwayUseKind.OnSurface,
            RunwayExitPhase { IsOnCenterline: true } => RunwayUseKind.OnSurface,
            RunwayExitPhase { StopsTailInsideRunwayLine: true } => RunwayUseKind.OnSurface,
            RunwayExitPhase { IsBacktracking: true, Vacated: false } => RunwayUseKind.OnSurface,
            HoldingAfterExitPhase { StoppedInsideHoldingDistance: true } => RunwayUseKind.OnSurface,
            HoldingInPositionPhase { TailInsideRunway: { } inside } when (runway is null) || RunwayIdentifier.Parse(inside).Overlaps(runway.Id) =>
                RunwayUseKind.OnSurface,
            HoldingInPositionPhase when (runway is not null) && IsOnPavement(ac, runway) => RunwayUseKind.OnSurface,
            _ => null,
        };
    }

    /// <summary>An air-taxiing aircraft on <paramref name="runway"/>: on the surface over or on its pavement, else nothing.</summary>
    private static RunwayUseKind? AirTaxiUse(AircraftState ac, RunwayInfo? runway) =>
        ((runway is not null) && IsOverOrOnPavement(ac, runway)) ? RunwayUseKind.OnSurface : null;

    /// <summary>
    /// Whether <paramref name="ac"/> is on <paramref name="runway"/> only because it exited off another runway onto it
    /// (<see cref="IsOnExitRunway(AircraftState, Phase, RunwayInfo)"/>), for a caller that tells that occupancy from a lander
    /// rolling out on the runway itself.
    /// </summary>
    internal static bool IsOnExitRunway(AircraftState ac, RunwayInfo runway) =>
        (ac.Phases?.CurrentPhase is { } phase) && IsOnExitRunway(ac, phase, runway);

    /// <summary>
    /// An aircraft in <paramref name="phase"/> (a runway exit or a hold after one) exited onto <paramref name="runway"/> and its
    /// outline still overlaps that runway's pavement, judged by the edge line as for <see cref="RunwayUseKind.Fouling"/>'s
    /// pavement test: counted on the exit runway from the moment its nose passes that line until its tail clears it. The exit's
    /// name is the phase's own (<see cref="RunwayExitPhase.ExitTaxiway"/>, <see cref="HoldingAfterExitPhase.ExitTaxiway"/>), not
    /// <see cref="PhaseList.RequestedExit"/>, which a later instruction can change; it names a runway of the airport other than
    /// the landing runway (<see cref="AirportGroundLayout.TryGetExitRunwayCenterline"/>).
    /// </summary>
    private static bool IsOnExitRunway(AircraftState ac, Phase phase, RunwayInfo runway)
    {
        (string? exitName, string? landingRunway) = ExitNameOf(phase);
        if (exitName is null)
        {
            return false;
        }

        if ((ac.Ground.Layout is not { } layout) || !IsLayoutOf(layout, runway))
        {
            return false;
        }

        string? landing = LandingRunwayDesignator(ac, landingRunway);
        if (
            !layout.TryGetExitRunwayCenterline(exitName, landing, out string? centerline)
            || !IGroundEdge.RunwayNameContainsDesignator(centerline, runway.Designator)
        )
        {
            return false;
        }

        var body = AircraftBody.Of(ac.AircraftType);
        return AnyPartOverStrictPavement(body, AircraftBody.AllParts, (ac.Position, ac.TrueHeading.Degrees), runway);
    }

    /// <summary>
    /// The landing runway designator an exit left: the phase's own <see cref="RunwayExitPhase.RunwayId"/>, else the aircraft's
    /// assigned runway.
    /// </summary>
    private static string? LandingRunwayDesignator(AircraftState ac, string? phaseRunwayId) => phaseRunwayId ?? ac.Phases?.AssignedRunway?.Designator;

    /// <summary>The exit name and the runway exited, from the exit phase's own state; null for any other phase.</summary>
    private static (string? ExitName, string? LandingRunway) ExitNameOf(Phase phase) =>
        phase switch
        {
            RunwayExitPhase exit => (exit.ExitTaxiway, exit.RunwayId),
            HoldingAfterExitPhase hold => (hold.ExitTaxiway, hold.RunwayId),
            _ => (null, null),
        };

    /// <summary>
    /// Past the landing threshold of the aircraft's assigned runway along that runway's course
    /// (<see cref="DistanceToAssignedThresholdNm"/>, the displacement from the aircraft's own ground layout when it has one).
    /// </summary>
    private static bool IsPastAssignedLandingThreshold(AircraftState ac, PhaseList phases) =>
        (phases.AssignedRunway is { } assigned) && (DistanceToAssignedThresholdNm(ac, assigned, ac.Ground.Layout) < 0);

    /// <summary>
    /// Height above its assigned runway's elevation at which a departure stops being a runway user: where
    /// <see cref="TakeoffPhase"/>, <see cref="TouchAndGoPhase"/> and <see cref="StopAndGoPhase"/> complete and hand off.
    /// </summary>
    private const double DepartureHandOffAglFt = 400.0;

    /// <summary>
    /// Below <see cref="DepartureHandOffAglFt"/> over its assigned runway: a low approach past the threshold is a departure
    /// there, and above it, climbing out to its own completion, it no longer uses the runway.
    /// </summary>
    private static bool IsBelowDepartureHandOff(AircraftState ac, PhaseList phases) =>
        (phases.AssignedRunway is { } assigned) && ((ac.Altitude - assigned.ElevationFt) < DepartureHandOffAglFt);

    /// <summary>
    /// Geometry-only classification: pavement containment and axis alignment on the ground; threshold-crossing height
    /// and the final approach course in the air. Rotorcraft (<see cref="AircraftCategory.Helicopter"/> — an unmapped
    /// rotorcraft type falls to the fixed-wing rules, and powered-lift has no category yet) never take off by rolling
    /// (<see cref="RunwayUseKind.Departing"/>) and are never <see cref="RunwayUseKind.ShortFinal"/> — they do fly
    /// straight-in finals (§3-11-6.a), but the only consequence of that kind is a fixed-wing sequencing signal, and they
    /// arrive at runway points from any direction. Over the pavement below <see cref="RotorcraftAirTaxiCeilingFt"/> they
    /// are a surface movement: descending is <see cref="RunwayUseKind.Landing"/>; below hover-taxi speed
    /// <see cref="RunwayUseKind.OnSurface"/> regardless of heading; otherwise along the axis <see cref="RunwayUseKind.OnSurface"/>
    /// and across it <see cref="RunwayUseKind.Crossing"/>.
    /// </summary>
    public static RunwayUseKind? ClassifyByGeometry(AircraftState ac, RunwayInfo runway, AirportGroundLayout? layout)
    {
        if (ac.IsOnGround)
        {
            if (!IsOnPavement(ac, runway))
            {
                return null;
            }

            if (AxisDeviationDeg(ac.TrueHeading.Degrees, runway) > SurfaceAxisToleranceDeg)
            {
                return RunwayUseKind.Crossing;
            }

            return IsRolling(ac) ? RunwayUseKind.Departing : RunwayUseKind.OnSurface;
        }

        if (IsRotorcraft(ac))
        {
            return ClassifyAirborneRotorcraft(ac, runway);
        }

        RunwayInfo alignedEnd = AlignedEnd(ac.TrueTrack.Degrees, runway);
        if (GeoMath.AbsBearingDifference(ac.TrueTrack.Degrees, alignedEnd.TrueHeading.Degrees) > FinalTrackToleranceDeg)
        {
            return null;
        }

        double agl = ac.Altitude - alignedEnd.ElevationFt;
        if (IsOverPavement(ac, runway) && (agl < LandingAglCeilingFt))
        {
            return RunwayUseKind.Landing;
        }

        if ((ac.VerticalSpeed > NotClimbingMaxFpm) || (agl > ShortFinalAglCeilingFt))
        {
            return null;
        }

        LatLon landingThreshold = LandingThreshold.Resolve(alignedEnd, layout);
        double along = GeoMath.AlongTrackDistanceNm(ac.Position, landingThreshold, alignedEnd.TrueHeading);
        double cross = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, landingThreshold, alignedEnd.TrueHeading));
        bool onFinal = (along < 0) && (-along <= ShortFinalDistanceNm) && (cross <= ShortFinalCrossTrackNm);
        return onFinal ? RunwayUseKind.ShortFinal : null;
    }

    private static RunwayUseKind? ClassifyAirborneRotorcraft(AircraftState ac, RunwayInfo runway)
    {
        // Heading, not track: a hovering rotorcraft has no track, and the datum must not flip between the runway's ends.
        double agl = ac.Altitude - AlignedEnd(ac.TrueHeading.Degrees, runway).ElevationFt;
        if ((agl > RotorcraftAirTaxiCeilingFt) || !IsOverPavement(ac, runway))
        {
            return null;
        }

        if (ac.VerticalSpeed < -NotClimbingMaxFpm)
        {
            return RunwayUseKind.Landing;
        }

        if (ac.GroundSpeed < RotorcraftHoverTaxiMaxGroundSpeedKts)
        {
            return RunwayUseKind.OnSurface;
        }

        return AxisDeviationDeg(ac.TrueHeading.Degrees, runway) > SurfaceAxisToleranceDeg ? RunwayUseKind.Crossing : RunwayUseKind.OnSurface;
    }

    /// <summary>
    /// The takeoff roll has started: past <see cref="DepartingMinGroundSpeedKts"/>, or — for a feed-driven aircraft with
    /// enough history — past <see cref="RollStartMinGroundSpeedKts"/> and accelerating like a takeoff. Rotorcraft never
    /// roll. Does not latch: a rejected takeoff decelerating back through the gate stops being a departure.
    /// </summary>
    public static bool IsRolling(AircraftState ac)
    {
        if (IsRotorcraft(ac))
        {
            return false;
        }

        if (ac.GroundSpeed >= DepartingMinGroundSpeedKts)
        {
            return true;
        }

        return (ac.GroundSpeed >= RollStartMinGroundSpeedKts) && (GroundAccelerationKtPerSec(ac) >= RollStartAccelerationKtPerSec);
    }

    /// <summary>
    /// Measured ground acceleration (kt/s) from a shadow's sample history over <see cref="RollStartWindowSeconds"/>; null
    /// otherwise.
    /// </summary>
    public static double? GroundAccelerationKtPerSec(AircraftState ac) =>
        ac.LiveTraffic is { } lt ? LiveTrafficKinematics.GroundAcceleration(lt, RollStartWindowSeconds) : null;

    public static bool IsRotorcraft(AircraftState ac) => AircraftCategorization.Categorize(ac.AircraftType) == AircraftCategory.Helicopter;

    /// <summary>Pavement containment for an aircraft that may be on the ground or air-taxiing just above it.</summary>
    public static bool IsOverOrOnPavement(AircraftState ac, RunwayInfo runway) =>
        ac.IsOnGround ? IsOnPavement(ac, runway) : IsOverPavement(ac, runway);

    /// <summary>On the ground and within the runway half-width plus <see cref="LateralSlackFt"/> of the centerline segment.</summary>
    public static bool IsOnPavement(AircraftState ac, RunwayInfo runway) => ac.IsOnGround && IsWithinPavement(ac.Position, runway);

    /// <summary>
    /// On the pavement of one of <paramref name="runways"/>, its track (not its nose, which may be crabbed) within
    /// <see cref="SurfaceAxisToleranceDeg"/> of the axis: taxiing along it, back-taxiing, or holding on it — a use of the runway
    /// "for purposes other than crossing", which 7110.65 §3-1-3.a.4 gives to local control whatever the ground phase.
    /// </summary>
    public static bool IsAlongRunway(AircraftState ac, IReadOnlyList<RunwayInfo> runways) =>
        runways.Any(runway => IsOnPavement(ac, runway) && (AxisDeviationDeg(ac.TrueTrack.Degrees, runway) <= SurfaceAxisToleranceDeg));

    /// <summary>True for the kinds that make the aircraft a runway occupant for clearance and priority purposes.</summary>
    public static bool OccupiesSurface(RunwayUseKind? kind) => kind is RunwayUseKind.Departing or RunwayUseKind.Landing or RunwayUseKind.OnSurface;

    /// <summary>
    /// True for an aircraft past the runway's holding position marking off its pavement (<see cref="RunwayUseKind.Fouling"/>):
    /// the runway is not clear for the controller's clearances and separation, though the aircraft is not on it.
    /// </summary>
    public static bool FoulsRunway(RunwayUseKind? kind) => kind == RunwayUseKind.Fouling;

    /// <summary>
    /// Distance (nm) from the aircraft to <paramref name="runway"/>'s landing threshold along the final approach course
    /// of the runway end the aircraft is tracking toward. Negative once past the threshold.
    /// </summary>
    public static double DistanceToLandingThresholdNm(AircraftState ac, RunwayInfo runway, AirportGroundLayout? layout)
    {
        RunwayInfo alignedEnd = AlignedEnd(ac.TrueTrack.Degrees, runway);
        LatLon landingThreshold = LandingThreshold.Resolve(alignedEnd, layout);
        return -GeoMath.AlongTrackDistanceNm(ac.Position, landingThreshold, alignedEnd.TrueHeading);
    }

    /// <summary>
    /// Seconds until the aircraft reaches the landing threshold at its present ground speed — the tower's own unit for
    /// runway separation (§3-9-6, §3-9-7). Positive infinity when stopped, or negative once past the threshold.
    /// </summary>
    public static double SecondsToLandingThreshold(AircraftState ac, RunwayInfo runway, AirportGroundLayout? layout)
    {
        double groundSpeed = ac.GroundSpeed;
        if (groundSpeed <= 0)
        {
            return double.PositiveInfinity;
        }

        return DistanceToLandingThresholdNm(ac, runway, layout) / groundSpeed * 3600.0;
    }

    /// <summary>
    /// Distance (nm) from the aircraft to <paramref name="runway"/>'s landing threshold measured along
    /// <em>that runway's</em> final approach course — for a caller that already knows which runway the aircraft is
    /// landing on and must not have the datum move. Negative once past the threshold.
    ///
    /// <para>The difference from <see cref="DistanceToLandingThresholdNm"/> is which end is measured to.
    /// That helper derives the end from the aircraft's own track, which is what its short-final callers want (they
    /// ask which end an aircraft is <em>using</em>); here the end comes from the assignment. An arrival still on
    /// downwind or base for 28R tracks ~117° and aligns to the 10L end, so the track-derived figure measures to the
    /// reciprocal threshold and reports a negative distance; at 90° off axis it flips between the two ends on a 1°
    /// track wobble. An arrival-sequencing caller ordering a stream by it would put that aircraft at the front and
    /// flap the order tick to tick.</para>
    /// </summary>
    public static double DistanceToAssignedThresholdNm(AircraftState ac, RunwayInfo runway, AirportGroundLayout? layout) =>
        -GeoMath.AlongTrackDistanceNm(ac.Position, LandingThreshold.Resolve(runway, layout), runway.TrueHeading);

    /// <summary>
    /// Seconds until the aircraft reaches <paramref name="runway"/>'s landing threshold at its present ground speed,
    /// measured along that runway's own course (<see cref="DistanceToAssignedThresholdNm"/>) rather than the
    /// aircraft's track. Positive infinity when stopped, negative once past the threshold.
    /// </summary>
    public static double SecondsToAssignedThreshold(AircraftState ac, RunwayInfo runway, AirportGroundLayout? layout)
    {
        double groundSpeed = ac.GroundSpeed;
        if (groundSpeed <= 0)
        {
            return double.PositiveInfinity;
        }

        return DistanceToAssignedThresholdNm(ac, runway, layout) / groundSpeed * 3600.0;
    }

    /// <summary>A position within the runway half-width plus <see cref="LateralSlackFt"/> of the centerline segment.</summary>
    public static bool IsWithinPavement(LatLon position, RunwayInfo runway)
    {
        double distFt = GeoMath.DistanceToSegmentFt(position, new LatLon(runway.Lat1, runway.Lon1), new LatLon(runway.Lat2, runway.Lon2));
        return distFt <= (runway.WidthFt / 2.0) + LateralSlackFt;
    }

    /// <summary>Airborne counterpart of <see cref="IsOnPavement"/>: between the two ends and inside the pavement edge.</summary>
    private static bool IsOverPavement(AircraftState ac, RunwayInfo runway)
    {
        (LatLon _, double _, bool clamped) = GeoMath.FootOfPerpendicular(
            ac.Position,
            new LatLon(runway.Lat1, runway.Lon1),
            new LatLon(runway.Lat2, runway.Lon2)
        );
        return (!clamped) && IsWithinPavement(ac.Position, runway);
    }

    /// <summary>Angle (0–90°) between a heading and the runway axis, ignoring which end is ahead.</summary>
    private static double AxisDeviationDeg(double headingDeg, RunwayInfo runway)
    {
        double diff = GeoMath.AbsBearingDifference(headingDeg, runway.TrueHeading1.Degrees);
        return Math.Min(diff, 180.0 - diff);
    }

    /// <summary>
    /// Airborne, on the approach side of <paramref name="runway"/>'s landing threshold within <paramref name="maxNm"/>,
    /// within <see cref="OnFinalTrackToleranceDeg"/> of the final course and <see cref="OnFinalCrossTrackNm"/> of the
    /// extended centreline, and not climbing — the traffic §3-9-4.d / §3-10-5.f wants exchanged. Wider than
    /// <see cref="RunwayUseKind.ShortFinal"/>, which protects the runway itself.
    /// </summary>
    public static bool IsOnFinal(AircraftState ac, RunwayInfo runway, AirportGroundLayout? layout, double maxNm)
    {
        if (ac.IsOnGround || ac.VerticalSpeed > NotClimbingMaxFpm)
        {
            return false;
        }

        RunwayInfo end = AlignedEnd(ac.TrueTrack.Degrees, runway);
        if (GeoMath.AbsBearingDifference(ac.TrueTrack.Degrees, end.TrueHeading.Degrees) > OnFinalTrackToleranceDeg)
        {
            return false;
        }

        LatLon threshold = LandingThreshold.Resolve(end, layout);
        double distNm = -GeoMath.AlongTrackDistanceNm(ac.Position, threshold, end.TrueHeading);
        double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, threshold, end.TrueHeading));
        double wedgeNm = Math.Min(OnFinalCrossTrackNm, Math.Max(OnFinalCrossTrackFloorNm, distNm * Math.Tan(OnFinalWedgeDeg * Math.PI / 180.0)));
        return distNm > 0 && distNm <= maxNm && crossTrackNm <= wedgeNm;
    }

    /// <summary>
    /// Among <paramref name="runways"/> (pavements), the one whose final <paramref name="ac"/> is on (<see cref="IsOnFinal"/>) with the
    /// smallest cross-track — so an arrival between parallel finals is reported for one runway, not both. Null when on none.
    /// </summary>
    public static RunwayInfo? ClosestFinal(AircraftState ac, IReadOnlyList<RunwayInfo> runways, AirportGroundLayout? layout, double maxNm)
    {
        RunwayInfo? best = null;
        double bestXtk = double.MaxValue;
        foreach (RunwayInfo pavement in runways)
        {
            RunwayInfo end = AlignedEnd(ac.TrueTrack.Degrees, pavement);
            if (!IsOnFinal(ac, end, layout, maxNm))
            {
                continue;
            }

            double xtk = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, LandingThreshold.Resolve(end, layout), end.TrueHeading));
            if (xtk < bestXtk)
            {
                bestXtk = xtk;
                best = end;
            }
        }

        return best;
    }

    /// <summary>
    /// Runways of an airport given as FAA (OAK) or ICAO (KOAK) code — the nav DB keys on the FAA form. Empty when the
    /// nav DB is not initialized (best-effort callers such as the ground conflict detector).
    /// </summary>
    public static IReadOnlyList<RunwayInfo> AirportRunways(string? airport)
    {
        if (string.IsNullOrWhiteSpace(airport) || NavigationDatabase.InstanceOrNull is not { } navDb)
        {
            return [];
        }

        IReadOnlyList<RunwayInfo> runways = navDb.GetRunways(airport);
        if (runways.Count == 0 && airport.Length == 4 && airport.StartsWith('K'))
        {
            runways = navDb.GetRunways(airport[1..]);
        }

        return runways;
    }

    /// <summary>
    /// Best (highest-priority) runway use of <paramref name="ac"/> over <paramref name="runways"/> (pavements, oriented to
    /// the track-aligned end) — <see cref="RunwayUseKind.Crossing"/> included as the lowest priority (on the pavement is on the
    /// pavement); null when it uses none of them.
    /// </summary>
    public static RunwayUse? ClassifyBest(AircraftState ac, IReadOnlyList<RunwayInfo> runways, AirportGroundLayout? layout)
    {
        RunwayUse? best = null;
        foreach (RunwayInfo pavement in runways)
        {
            RunwayUse? use = Classify(ac, AlignedEnd(ac.TrueTrack.Degrees, pavement), layout);
            if (use is null || (best is not null && use.Kind >= best.Kind))
            {
                continue;
            }

            best = use;
        }

        return best;
    }

    /// <summary>The runway end whose heading is closest to <paramref name="trackDeg"/>, oriented for that end.</summary>
    public static RunwayInfo AlignedEnd(double trackDeg, RunwayInfo runway)
    {
        double toEnd1 = GeoMath.AbsBearingDifference(trackDeg, runway.TrueHeading1.Degrees);
        double toEnd2 = GeoMath.AbsBearingDifference(trackDeg, runway.TrueHeading2.Degrees);
        string end = toEnd1 <= toEnd2 ? runway.Id.End1 : runway.Id.End2;
        return runway.IsActiveEnd(end) ? runway : runway.ForApproach(end);
    }

    private static bool SameAirport(string a, string b) => NavigationDatabase.AirportIdsMatch(a, b);
}
