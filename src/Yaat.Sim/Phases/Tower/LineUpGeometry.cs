using Microsoft.Extensions.Logging;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Classification of the lineup maneuver chosen by <see cref="LineUpGeometry.Compute"/>.
/// </summary>
public enum LineUpPathKind
{
    /// <summary>Geometry is unusable; the phase should fault and leave the aircraft stopped.</summary>
    Fault,

    /// <summary>
    /// Standard closed-form aligned lineup: straight nose-out (optional) →
    /// fillet arc onto centerline → rollout straight. Used when the aircraft
    /// can reach centerline from its current heading without consuming an
    /// unreasonable fraction of the remaining runway.
    /// </summary>
    Aligned,

    /// <summary>
    /// Pivot fallback: slow turn to perpendicular-toward-centerline → straight
    /// across until on centerline (minus turn radius) → slow turn to runway
    /// heading → rollout. Used when the aircraft's heading is too shallow
    /// relative to the runway for a straight path to fit (e.g. UAL859 at SFO
    /// 01R in issue #142, where straight would waste ~1860 ft of runway).
    /// </summary>
    Pivot,
}

/// <summary>
/// Immutable plan for a lineup maneuver. Produced by
/// <see cref="LineUpGeometry.Compute"/> from the aircraft pose and runway,
/// consumed by <see cref="LineUpPhase"/> as a state-machine driver. Each
/// path kind (<see cref="LineUpPathKind.Aligned"/>, <see cref="LineUpPathKind.Pivot"/>)
/// populates its own subset of fields; the unused fields carry default
/// values.
/// </summary>
public sealed record LineUpPathPlan
{
    public required LineUpPathKind Kind { get; init; }
    public string? FaultReason { get; init; }

    public required AircraftCategory Category { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double TurnAngleDeg { get; init; }

    /// <summary>
    /// Target speed through the arc of the Aligned path, and nothing else: it is the turn-rate-limited
    /// speed the closed-form arc integrator needs (see <see cref="LineUpGeometry.ComputeArcSpeedKts"/>),
    /// far below taxi pace. The nose-out straight ahead of it cruises at
    /// <see cref="CategoryPerformance.TaxiSpeed"/> and brakes onto this speed by the arc entry. The Pivot
    /// path uses <see cref="PathPrimitiveSlowTurn.MaxSpeedKts"/> for its turns and
    /// <see cref="CategoryPerformance.TaxiCornerSpeed"/> for its perpendicular straight.
    /// </summary>
    public required double ArcSpeedKts { get; init; }

    /// <summary>True if the aircraft is already aligned with the runway heading (short-circuit path).</summary>
    public bool IsAlreadyAligned { get; init; }

    // ---- Aligned path: straight nose-out ----

    public double NoseOutFromLat { get; init; }
    public double NoseOutFromLon { get; init; }
    public double NoseOutToLat { get; init; }
    public double NoseOutToLon { get; init; }
    public double NoseOutLengthFt { get; init; }
    public double NoseOutBearingDeg { get; init; }

    // ---- Aligned path: arc ----

    public LineUpArcPlayback? InitialArcState { get; init; }
    public double ArcExitLat { get; init; }
    public double ArcExitLon { get; init; }

    // ---- Pivot path ----

    /// <summary>First pivot turn: rotates from aircraft heading to perpendicular-toward-centerline.</summary>
    public PathPrimitiveSlowTurn? PivotTurn1 { get; init; }

    /// <summary>Start of the perpendicular straight (= PivotTurn1 exit position).</summary>
    public double PivotStraightFromLat { get; init; }
    public double PivotStraightFromLon { get; init; }
    public double PivotStraightToLat { get; init; }
    public double PivotStraightToLon { get; init; }

    /// <summary>Length of the perpendicular straight in feet. Non-negative in a valid pivot plan.</summary>
    public double PivotStraightLengthFt { get; init; }
    public double PivotStraightBearingDeg { get; init; }

    /// <summary>Second pivot turn: rotates from perpendicular to runway heading, ending on centerline.</summary>
    public PathPrimitiveSlowTurn? PivotTurn2 { get; init; }

    // ---- Rollout (both paths) ----

    public double RolloutFromLat { get; init; }
    public double RolloutFromLon { get; init; }
    public double RolloutToLat { get; init; }
    public double RolloutToLon { get; init; }
    public double RolloutLengthFt { get; init; }

    public string Provenance { get; init; } = "";
}

/// <summary>
/// Pure geometry for lineup-onto-runway planning. Decides between a
/// closed-form aligned arc and a pivot-perpendicular-then-rotate fallback
/// based on how much along-runway distance a straight path would waste vs
/// the remaining runway length.
///
/// <para>
/// The module is a pure function of (runway, aircraft pose, category) — no
/// airport ground layout required. Fault conditions are returned as a plan
/// with <see cref="LineUpPathKind.Fault"/>; the caller is responsible for
/// stopping the aircraft and logging the reason.
/// </para>
/// </summary>
public static class LineUpGeometry
{
    private static readonly ILogger Log = SimLog.CreateLogger("LineUpGeometry");

    /// <summary>Below this turn-angle magnitude (deg) the aircraft is already aligned.</summary>
    public const double AlignedMaxTurnDeg = 5.0;

    /// <summary>
    /// Above this net turn-angle magnitude (deg) the aligned single-arc path is
    /// rejected in favour of the pivot fallback (which reaches the centerline via
    /// two slow turns and has no such cap). Not a global reject — a large-turn or
    /// reversed pose still lines up via the pivot.
    ///
    /// <para>
    /// Capped at 90° because the aligned path's straight nose-out runs along the
    /// aircraft's current heading: a net turn &gt; 90° means that heading points
    /// backward along the runway (<c>cos(dHdg) &lt; 0</c>), so the nose-out would
    /// back the aircraft toward the runway-start corner before the arc corrects.
    /// Such hold-short poses — e.g. taxiway B onto OAK 28R in issue #203, a ~106°
    /// turn — must cross toward the centerline first via the pivot.
    /// </para>
    /// </summary>
    public const double MaxTurnDeg = 90.0;

    /// <summary>Rollout length past the arc exit / pivot-turn-2 exit, in feet.</summary>
    public const double RolloutLengthFt = 80.0;

    /// <summary>Safety factor for arc rotation-rate headroom (matches legacy LineUpPlanBuilder).</summary>
    public const double HeadroomSafetyFactor = 0.85;

    /// <summary>
    /// Threshold for straight-path waste as a fraction of remaining runway.
    /// Above this, the aligned path is rejected in favour of the pivot
    /// fallback. Per issue #142 analysis: UAL859 at SFO 01R wastes ~22.7%
    /// of remaining runway on a shallow-angle straight; a normal 90° hold-
    /// short approach wastes ~2% or less. 20% is the midpoint.
    /// </summary>
    public const double WasteFractionThreshold = 0.20;

    /// <summary>
    /// Compute the lineup plan for an aircraft given its pose and the
    /// assigned runway. The returned plan is either <see cref="LineUpPathKind.Aligned"/>,
    /// <see cref="LineUpPathKind.Pivot"/>, or <see cref="LineUpPathKind.Fault"/>
    /// (with a populated <see cref="LineUpPathPlan.FaultReason"/>). The pivot fallback turns on
    /// <paramref name="aircraftType"/>'s own main-gear radius
    /// (<see cref="CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory, string?)"/>).
    /// </summary>
    public static LineUpPathPlan Compute(RunwayInfo runway, LatLon position, TrueHeading acHeading, AircraftCategory category, string? aircraftType)
    {
        double acLat = position.Lat;
        double acLon = position.Lon;
        double rwyHdgDeg = runway.TrueHeading.Degrees;
        double acHdgDeg = acHeading.Degrees;

        // Signed turn: runway heading - aircraft heading, normalised to (-180°, 180°].
        // Positive = right turn, negative = left turn.
        double dthetaDeg = (((rwyHdgDeg - acHdgDeg) + 540.0) % 360.0) - 180.0;
        double turnMagnitudeDeg = Math.Abs(dthetaDeg);

        double lineUpRadiusFt = CategoryPerformance.LineUpTurnRadiusFt(category);
        double arcSpeedKts = ComputeArcSpeedKts(category, lineUpRadiusFt);

        // Already-aligned short-circuit: straight rollout only.
        if (turnMagnitudeDeg < AlignedMaxTurnDeg)
        {
            return BuildAlignedAlreadyAlignedPlan(runway, acLat, acLon, acHeading, category, dthetaDeg, arcSpeedKts, RolloutLengthFt);
        }

        double signedCrossNm = GeoMath.SignedCrossTrackDistanceNm(
            acLat,
            acLon,
            runway.ThresholdLatitude,
            runway.ThresholdLongitude,
            runway.TrueHeading
        );
        double crossFt = Math.Abs(signedCrossNm) * GeoMath.FeetPerNm;

        // Convergence (gates the aligned path only, below): the aligned single-arc
        // path flies straight along the current heading to intercept the
        // centerline, so it is valid only when the aircraft is closing on the
        // centerline — rate of change of signed cross-track = v · sin(dHdg), with
        // dHdg = acHdg - rwyHdg, requires signedCross and sin(dHdg) to have
        // opposite signs. A non-converging pose is handled by the pivot instead.
        double dHdgDeg = acHdgDeg - rwyHdgDeg;
        double sinDHdg = Math.Sin(dHdgDeg * Math.PI / 180.0);

        double mainGearRadiusFt = CategoryPerformance.MainGearTurnRadiusFt(category, aircraftType);

        // Minimum cross-track for either path to fit: the pivot needs at
        // least one radius of cross-track so PivotTurn2 can end ON the
        // centerline. Less than that and the geometry collapses regardless
        // of which path we pick.
        if (crossFt < mainGearRadiusFt)
        {
            return Fault(
                category,
                rwyHdgDeg,
                dthetaDeg,
                arcSpeedKts,
                $"|crossTrack|={crossFt:F1}ft < main-gear turn radius {mainGearRadiusFt:F1}ft (pivot geometry collapses)"
            );
        }

        double wasteStraightFt = ComputeWasteStraightFt(crossFt, dHdgDeg);
        double alongFromThreshFt =
            GeoMath.AlongTrackDistanceNm(acLat, acLon, runway.ThresholdLatitude, runway.ThresholdLongitude, runway.TrueHeading) * GeoMath.FeetPerNm;
        // Pavement, not the landing distance available: the pavement behind a displaced threshold is
        // usable for takeoff in either direction (AIM 2-3-3.h.2), so a departure lining up there has
        // more runway ahead of it than an arrival would have had.
        double pavementFt = runway.PavementLengthFt;
        double remainingRunwayFt = pavementFt - alongFromThreshFt;
        if (remainingRunwayFt <= 0)
        {
            return Fault(
                category,
                rwyHdgDeg,
                dthetaDeg,
                arcSpeedKts,
                $"aircraft past runway end (along={alongFromThreshFt:F1}ft, pavement={pavementFt:F1}ft)"
            );
        }

        // Decide between the aligned single-arc path and the pivot fallback. The
        // aligned path is viable only when the net turn is at most 90°
        // (<= MaxTurnDeg, so the straight nose-out moves toward the runway rather
        // than backing toward the runway-start corner — issue #203), the aircraft
        // is converging on the centerline, the arc radius fits, and a straight
        // intercept does not waste too much runway. Everything else — steep/
        // reversed turns and parallel-taxiway / diverging poses (issue #193) —
        // falls through to the pivot, which reaches the centerline via two slow
        // turns regardless of the current heading.
        bool alignedTurnOk = turnMagnitudeDeg <= MaxTurnDeg;
        bool alignedConverges = signedCrossNm * sinDHdg < -1e-12;
        bool mustPivotByRadius = crossFt < lineUpRadiusFt;
        bool mustPivotByWaste = wasteStraightFt > WasteFractionThreshold * remainingRunwayFt;
        bool useAligned = alignedTurnOk && alignedConverges && !mustPivotByRadius && !mustPivotByWaste;

        var trace = new LineUpChoiceTrace(
            CrossFt: crossFt,
            DHdgDeg: dHdgDeg,
            TurnMagnitudeDeg: turnMagnitudeDeg,
            WasteStraightFt: wasteStraightFt,
            RemainingRunwayFt: remainingRunwayFt,
            AlignedTurnOk: alignedTurnOk,
            AlignedConverges: alignedConverges,
            MustPivotByRadius: mustPivotByRadius,
            MustPivotByWaste: mustPivotByWaste
        );

        if (!useAligned)
        {
            LogPivotChosen(trace);
            return BuildPivotPlan(runway, acLat, acLon, acHeading, category, dthetaDeg, arcSpeedKts, signedCrossNm, mainGearRadiusFt);
        }

        LogAlignedChosen(trace);
        return BuildAlignedPlan(runway, acLat, acLon, acHeading, category, dthetaDeg, arcSpeedKts, signedCrossNm, lineUpRadiusFt);
    }

    /// <summary>The pose measurements and path tests <see cref="Compute"/> logs when it chooses a path.</summary>
    private readonly record struct LineUpChoiceTrace(
        double CrossFt,
        double DHdgDeg,
        double TurnMagnitudeDeg,
        double WasteStraightFt,
        double RemainingRunwayFt,
        bool AlignedTurnOk,
        bool AlignedConverges,
        bool MustPivotByRadius,
        bool MustPivotByWaste
    );

    /// <summary>Logs at Debug that the pivot path was chosen, with the tests that ruled the aligned path out.</summary>
    private static void LogPivotChosen(LineUpChoiceTrace trace)
    {
        Log.LineUpGeometryPivotChosenCrossFtDHdg(
            trace.CrossFt,
            trace.DHdgDeg,
            trace.TurnMagnitudeDeg,
            trace.WasteStraightFt,
            trace.RemainingRunwayFt,
            trace.AlignedTurnOk,
            trace.AlignedConverges,
            trace.MustPivotByRadius,
            trace.MustPivotByWaste
        );
    }

    /// <summary>Logs at Debug that the aligned single-arc path was chosen.</summary>
    private static void LogAlignedChosen(LineUpChoiceTrace trace)
    {
        Log.LineUpGeometryAlignedChosenCrossFtDHdg(
            trace.CrossFt,
            trace.DHdgDeg,
            trace.TurnMagnitudeDeg,
            trace.WasteStraightFt,
            trace.RemainingRunwayFt
        );
    }

    // ---- Pure math helpers (public for unit testing) ----

    /// <summary>
    /// Along-runway distance (feet) that a straight-line lineup would consume
    /// before intercepting the runway centerline. Derived from the geometry
    /// of a constant-heading approach: with cross-track distance
    /// <paramref name="crossTrackFt"/> and heading delta
    /// <paramref name="dHdgDeg"/> relative to the runway, the along-runway
    /// component of the aircraft's path to centerline is
    /// <c>|crossTrack| / tan(|dHdg|)</c>.
    /// </summary>
    public static double ComputeWasteStraightFt(double crossTrackFt, double dHdgDeg)
    {
        double mag = Math.Abs(dHdgDeg);
        if (mag < 1e-9)
        {
            return double.PositiveInfinity;
        }
        // Obtuse heading delta: the constant-heading path's centerline intercept
        // lies behind the aircraft (tan goes negative), i.e. there is no forward
        // intercept — driving straight backs the aircraft along the runway rather
        // than crossing onto it. Treat as infinite waste so the pivot is chosen.
        // (At exactly 90° the path is perpendicular: zero along-runway waste.)
        if (mag > 90.0)
        {
            return double.PositiveInfinity;
        }
        return Math.Abs(crossTrackFt) / Math.Tan(mag * Math.PI / 180.0);
    }

    /// <summary>
    /// Conservative upper bound on along-runway distance consumed by the
    /// pivot path. A 90° pivot of radius r contributes ≤ r along-runway
    /// (sin 90° = 1 in the worst orientation); two pivots of radius r
    /// bound the pivot path at ≤ 2r. The perpendicular straight contributes
    /// zero along-runway by construction.
    /// </summary>
    public static double ComputeWastePivotFt(double mainGearRadiusFt) => 2.0 * mainGearRadiusFt;

    /// <summary>
    /// Target speed through the aligned-path arc — the arc alone — chosen so that the
    /// tangent rotation rate <c>v/r</c> stays at <see cref="HeadroomSafetyFactor"/>
    /// of the category's <see cref="CategoryPerformance.GroundTurnRate"/>. Capped
    /// at <see cref="CategoryPerformance.TaxiCornerSpeed"/>. The straights either side of the arc are
    /// not turn-rate limited and are flown at taxi speed; applying this speed to them taxied a piston
    /// at 4.4 kt down a 282 ft nose-out.
    /// </summary>
    public static double ComputeArcSpeedKts(AircraftCategory cat, double radiusFt)
    {
        double turnRateRadPerSec = CategoryPerformance.GroundTurnRate(cat) * Math.PI / 180.0;
        double authoritySpeedKts = turnRateRadPerSec * HeadroomSafetyFactor * radiusFt * 3600.0 / GeoMath.FeetPerNm;
        double cornerCapKts = CategoryPerformance.TaxiCornerSpeed(cat);
        return Math.Min(authoritySpeedKts, cornerCapKts);
    }

    /// <summary>
    /// The straight-rollout plan for a pose that is already on the runway: <paramref name="rolloutLengthFt"/> feet
    /// along the runway heading from where the aircraft stands, with no arc to fly. <see cref="Compute"/> reaches
    /// the same plan through its already-aligned short-circuit and asks for the standard
    /// <see cref="RolloutLengthFt"/>; <see cref="LineUpPhase.RebuildAfterRestore"/> asks for it directly with a
    /// length sized by <see cref="ResumedSwingRolloutLengthFt"/>, because a restore the geometry can no longer plan
    /// a turn from (the pivot collapses near the centerline) still has a rollout it can fly — the nose comes round
    /// while the aircraft rolls, which is what the interrupted turn was doing.
    /// </summary>
    public static LineUpPathPlan AlreadyAlignedRolloutPlan(
        RunwayInfo runway,
        double acLat,
        double acLon,
        TrueHeading acHeading,
        AircraftCategory category,
        double rolloutLengthFt
    )
    {
        double dthetaDeg = (((runway.TrueHeading.Degrees - acHeading.Degrees) + 540.0) % 360.0) - 180.0;
        double arcSpeedKts = ComputeArcSpeedKts(category, CategoryPerformance.LineUpTurnRadiusFt(category));
        return BuildAlignedAlreadyAlignedPlan(runway, acLat, acLon, acHeading, category, dthetaDeg, arcSpeedKts, rolloutLengthFt);
    }

    /// <summary>
    /// Speed (knots) a resumed rollout is flown at — the same turn-rate-limited speed
    /// <see cref="AlreadyAlignedRolloutPlan"/> puts in the plan and <c>LineUpPhase.TickRollout</c> commands. Public
    /// so the phase can size the swing's yaw rate
    /// (<see cref="CategoryPerformance.GroundYawRateAtSpeed(AircraftCategory, string?, double)"/>) from the same number the length arithmetic uses.
    /// </summary>
    public static double ResumedRolloutSpeedKts(AircraftCategory category) =>
        ComputeArcSpeedKts(category, CategoryPerformance.LineUpTurnRadiusFt(category));

    /// <summary>
    /// Rollout length (feet) for a line-up resumed mid-swing: long enough for the nose to come round the remaining
    /// <paramref name="headingOffDeg"/> before the rollout ends, plus <see cref="RolloutLengthFt"/> to settle.
    ///
    /// <para>
    /// The arithmetic: the rollout is flown at <see cref="ResumedRolloutSpeedKts"/> and the nose swings toward the
    /// runway heading at <paramref name="swingRateDegPerSec"/> — the nose-wheel steering rate the phase publishes as
    /// <c>ControlTargets.TurnRateOverride</c> for the rollout, i.e.
    /// <see cref="CategoryPerformance.GroundYawRateAtSpeed(AircraftCategory, string?, double)"/> at that speed. The swing therefore takes
    /// <c>headingOff / rate</c> seconds and covers <c>speed × time</c> feet; a rollout shorter than that stops the
    /// aircraft with the nose still off the centerline, which is what the fixed <see cref="RolloutLengthFt"/> did.
    /// The settle margin on top is the same straight a normally-planned line-up flies after its arc: it covers the
    /// brake curve at the end of the rollout, where the speed — and with it the yaw rate — decays. Judgement call,
    /// not an FAA figure: nothing in 7110.65 or the AIM says how far an aircraft rolls to line up, only that it
    /// ends aligned on the centerline.
    /// </para>
    ///
    /// <para>
    /// Under <see cref="TurnModel.Ramp"/> a non-helicopter's nose does not swing at the full rate from the start: the yaw
    /// rate builds at α = <see cref="CategoryPerformance.GroundTurnRate"/> / <see cref="CategoryPerformance.GroundSteerRampSeconds"/>
    /// and eases out the same way, up to the ceiling physics steers at
    /// (<see cref="CategoryPerformance.GroundSteerRateCeilingDegPerSec"/> with the swing rate as the override). The swing then
    /// takes <c>θ/ω + ω/α</c> seconds when θ ≥ ω²/α (the full rate is reached), otherwise <c>2√(θ/α)</c>. A helicopter
    /// pedal-turns instantly on its wheels, so its swing stays <c>θ/ω</c>.
    /// </para>
    /// </summary>
    public static double ResumedSwingRolloutLengthFt(AircraftCategory category, double headingOffDeg, double swingRateDegPerSec, TurnModel turnModel)
    {
        if (swingRateDegPerSec <= 0.0)
        {
            return RolloutLengthFt;
        }

        double speedKts = ResumedRolloutSpeedKts(category);
        double thetaDeg = Math.Abs(headingOffDeg);
        bool ramped = (turnModel == TurnModel.Ramp) && (category != AircraftCategory.Helicopter);
        double swingSeconds = ramped
            ? RampedSwingSeconds(
                category,
                thetaDeg,
                CategoryPerformance.GroundSteerRateCeilingDegPerSec(category, aircraftType: null, speedKts, swingRateDegPerSec)
            )
            : thetaDeg / swingRateDegPerSec;
        double swingFt = swingSeconds * speedKts * GeoMath.FeetPerNm / 3600.0;
        return RolloutLengthFt + swingFt;
    }

    /// <summary>
    /// Seconds a ramped ground steer takes to turn <paramref name="thetaDeg"/> with a full rate of
    /// <paramref name="rateDegPerSec"/>: <c>θ/ω + ω/α</c> when the full rate is reached (θ ≥ ω²/α), otherwise
    /// <c>2√(θ/α)</c>, with α the category's ground steering acceleration.
    /// </summary>
    private static double RampedSwingSeconds(AircraftCategory category, double thetaDeg, double rateDegPerSec)
    {
        double alpha = CategoryPerformance.GroundTurnRate(category) / CategoryPerformance.GroundSteerRampSeconds(category);
        return thetaDeg >= (rateDegPerSec * rateDegPerSec / alpha)
            ? (thetaDeg / rateDegPerSec) + (rateDegPerSec / alpha)
            : 2.0 * Math.Sqrt(thetaDeg / alpha);
    }

    // ---- Plan builders ----

    private static LineUpPathPlan BuildAlignedAlreadyAlignedPlan(
        RunwayInfo runway,
        double acLat,
        double acLon,
        TrueHeading acHeading,
        AircraftCategory category,
        double dthetaDeg,
        double arcSpeedKts,
        double rolloutLengthFt
    )
    {
        (double stopLat, double stopLon) = GeoMath.ProjectPoint(acLat, acLon, runway.TrueHeading, rolloutLengthFt / GeoMath.FeetPerNm);
        return new LineUpPathPlan
        {
            Kind = LineUpPathKind.Aligned,
            Category = category,
            RunwayHeadingDeg = runway.TrueHeading.Degrees,
            TurnAngleDeg = dthetaDeg,
            ArcSpeedKts = arcSpeedKts,
            IsAlreadyAligned = true,
            NoseOutFromLat = acLat,
            NoseOutFromLon = acLon,
            NoseOutToLat = acLat,
            NoseOutToLon = acLon,
            NoseOutLengthFt = 0.0,
            NoseOutBearingDeg = acHeading.Degrees,
            InitialArcState = null,
            ArcExitLat = acLat,
            ArcExitLon = acLon,
            RolloutFromLat = acLat,
            RolloutFromLon = acLon,
            RolloutToLat = stopLat,
            RolloutToLon = stopLon,
            RolloutLengthFt = rolloutLengthFt,
            Provenance = "aligned-already",
        };
    }

    private static LineUpPathPlan BuildAlignedPlan(
        RunwayInfo runway,
        double acLat,
        double acLon,
        TrueHeading acHeading,
        AircraftCategory category,
        double dthetaDeg,
        double arcSpeedKts,
        double signedCrossNm,
        double radiusFt
    )
    {
        double rwyHdgDeg = runway.TrueHeading.Degrees;
        double acHdgDeg = acHeading.Degrees;
        double turnMagnitudeDeg = Math.Abs(dthetaDeg);
        bool rightTurn = dthetaDeg > 0;

        // Distance along aircraft heading to reach centerline intercept.
        double dHdgRad = (acHdgDeg - rwyHdgDeg) * Math.PI / 180.0;
        double sinDHdg = Math.Sin(dHdgRad);
        double distToCornerNm = -signedCrossNm / sinDHdg;

        // Tangent offset from the corner for a radius-r arc between the two
        // tangent lines meeting at angle turnMagnitudeDeg.
        double halfTurnRad = (turnMagnitudeDeg / 2.0) * Math.PI / 180.0;
        double tangentDistFt = radiusFt * Math.Tan(halfTurnRad);
        double tangentDistNm = tangentDistFt / GeoMath.FeetPerNm;

        double noseOutNm = distToCornerNm - tangentDistNm;
        if (noseOutNm < -1e-9)
        {
            return Fault(
                category,
                rwyHdgDeg,
                dthetaDeg,
                arcSpeedKts,
                $"aircraft past arc entry (distToCorner={distToCornerNm * GeoMath.FeetPerNm:F1}ft < tangent={tangentDistFt:F1}ft)"
            );
        }
        double noseOutNmClamped = Math.Max(0.0, noseOutNm);

        (double cornerLat, double cornerLon) = GeoMath.ProjectPoint(acLat, acLon, acHeading, distToCornerNm);
        (double entryLat, double entryLon) = GeoMath.ProjectPoint(acLat, acLon, acHeading, noseOutNmClamped);
        (double exitLat, double exitLon) = GeoMath.ProjectPoint(cornerLat, cornerLon, runway.TrueHeading, tangentDistNm);

        double perpHdgDeg = ((acHdgDeg + (rightTurn ? 90.0 : -90.0)) + 360.0) % 360.0;
        (double centerLat, double centerLon) = GeoMath.ProjectPoint(entryLat, entryLon, new TrueHeading(perpHdgDeg), radiusFt / GeoMath.FeetPerNm);
        double initialBearingFromCenterDeg = ((perpHdgDeg + 180.0) % 360.0 + 360.0) % 360.0;

        var arcState = new LineUpArcPlayback
        {
            CenterLat = centerLat,
            CenterLon = centerLon,
            RadiusFt = radiusFt,
            CurrentBearingFromCenterDeg = initialBearingFromCenterDeg,
            RemainingSweepDeg = turnMagnitudeDeg,
            RightTurn = rightTurn,
        };

        (double stopLat, double stopLon) = GeoMath.ProjectPoint(exitLat, exitLon, runway.TrueHeading, RolloutLengthFt / GeoMath.FeetPerNm);

        return new LineUpPathPlan
        {
            Kind = LineUpPathKind.Aligned,
            Category = category,
            RunwayHeadingDeg = rwyHdgDeg,
            TurnAngleDeg = dthetaDeg,
            ArcSpeedKts = arcSpeedKts,
            IsAlreadyAligned = false,
            NoseOutFromLat = acLat,
            NoseOutFromLon = acLon,
            NoseOutToLat = entryLat,
            NoseOutToLon = entryLon,
            NoseOutLengthFt = noseOutNmClamped * GeoMath.FeetPerNm,
            NoseOutBearingDeg = acHdgDeg,
            InitialArcState = arcState,
            ArcExitLat = exitLat,
            ArcExitLon = exitLon,
            RolloutFromLat = exitLat,
            RolloutFromLon = exitLon,
            RolloutToLat = stopLat,
            RolloutToLon = stopLon,
            RolloutLengthFt = RolloutLengthFt,
            Provenance = "aligned",
        };
    }

    private static LineUpPathPlan BuildPivotPlan(
        RunwayInfo runway,
        double acLat,
        double acLon,
        TrueHeading acHeading,
        AircraftCategory category,
        double dthetaDeg,
        double arcSpeedKts,
        double signedCrossNm,
        double mainGearRadiusFt
    )
    {
        double rwyHdgDeg = runway.TrueHeading.Degrees;
        double acHdgDeg = acHeading.Degrees;

        // Perpendicular-toward-centerline bearing:
        //   signedCross > 0 (aircraft right of runway) → perp = rwyHdg - 90°
        //   signedCross < 0 (aircraft left of runway)  → perp = rwyHdg + 90°
        bool aircraftOnLeft = signedCrossNm < 0;
        double perpTowardDeg = ((rwyHdgDeg + (aircraftOnLeft ? 90.0 : -90.0)) + 360.0) % 360.0;

        // Pivot turns run at the gear-limited speed for the main-gear turn radius
        // (≈5 kt for a jet) — a realistic sharp-turn taxi speed — not the bare
        // SlowTurnSpeedKts creep floor (which TurnRateLimitedSpeedKts clamps to
        // for tighter-geared categories anyway).
        double pivotTurnSpeedKts = CategoryPerformance.TurnRateLimitedSpeedKts(category, mainGearRadiusFt);

        // First turn: aircraft heading → perpendicular-toward-centerline.
        PathPrimitiveSlowTurn pivotTurn1 = PathPrimitiveBuilder.SlowTurn(
            fromLat: acLat,
            fromLon: acLon,
            fromHdgDeg: acHdgDeg,
            toHdgDeg: perpTowardDeg,
            radiusFt: mainGearRadiusFt,
            maxSpeedKts: pivotTurnSpeedKts,
            toNodeId: -1
        );

        // Compute end position of PivotTurn1.
        (double turn1ExitLat, double turn1ExitLon) = SlowTurnExitPosition(pivotTurn1);

        // Cross-track of PivotTurn1 exit.
        double exit1SignedCrossNm = GeoMath.SignedCrossTrackDistanceNm(
            turn1ExitLat,
            turn1ExitLon,
            runway.ThresholdLatitude,
            runway.ThresholdLongitude,
            runway.TrueHeading
        );

        // PivotTurn2 entry must be mainGearRadius ft off-centerline on the
        // same side as the aircraft, so its 90° arc ends ON centerline.
        double entry2SignedCrossFtTarget = aircraftOnLeft ? -mainGearRadiusFt : +mainGearRadiusFt;
        double exit1SignedCrossFt = exit1SignedCrossNm * GeoMath.FeetPerNm;

        // Straight segment goes from Turn1 exit along perpToward until the
        // aircraft's cross-track equals the Turn2-entry target.
        double straightLengthFt = aircraftOnLeft ? entry2SignedCrossFtTarget - exit1SignedCrossFt : exit1SignedCrossFt - entry2SignedCrossFtTarget;
        if (straightLengthFt < -1e-6)
        {
            return Fault(
                category,
                rwyHdgDeg,
                dthetaDeg,
                arcSpeedKts,
                $"pivot straight length would be negative ({straightLengthFt:F1}ft) — PivotTurn1 already overshoots Turn2 entry"
            );
        }
        double straightLengthFtClamped = Math.Max(0.0, straightLengthFt);

        (double turn2EntryLat, double turn2EntryLon) = GeoMath.ProjectPoint(
            turn1ExitLat,
            turn1ExitLon,
            new TrueHeading(perpTowardDeg),
            straightLengthFtClamped / GeoMath.FeetPerNm
        );

        // Second turn: perpendicular → runway heading, ending on centerline.
        PathPrimitiveSlowTurn pivotTurn2 = PathPrimitiveBuilder.SlowTurn(
            fromLat: turn2EntryLat,
            fromLon: turn2EntryLon,
            fromHdgDeg: perpTowardDeg,
            toHdgDeg: rwyHdgDeg,
            radiusFt: mainGearRadiusFt,
            maxSpeedKts: pivotTurnSpeedKts,
            toNodeId: -2
        );

        (double turn2ExitLat, double turn2ExitLon) = SlowTurnExitPosition(pivotTurn2);

        (double stopLat, double stopLon) = GeoMath.ProjectPoint(turn2ExitLat, turn2ExitLon, runway.TrueHeading, RolloutLengthFt / GeoMath.FeetPerNm);

        return new LineUpPathPlan
        {
            Kind = LineUpPathKind.Pivot,
            Category = category,
            RunwayHeadingDeg = rwyHdgDeg,
            TurnAngleDeg = dthetaDeg,
            ArcSpeedKts = arcSpeedKts,
            IsAlreadyAligned = false,
            PivotTurn1 = pivotTurn1,
            PivotStraightFromLat = turn1ExitLat,
            PivotStraightFromLon = turn1ExitLon,
            PivotStraightToLat = turn2EntryLat,
            PivotStraightToLon = turn2EntryLon,
            PivotStraightLengthFt = straightLengthFtClamped,
            PivotStraightBearingDeg = perpTowardDeg,
            PivotTurn2 = pivotTurn2,
            RolloutFromLat = turn2ExitLat,
            RolloutFromLon = turn2ExitLon,
            RolloutToLat = stopLat,
            RolloutToLon = stopLon,
            RolloutLengthFt = RolloutLengthFt,
            Provenance = "pivot",
        };
    }

    /// <summary>
    /// Compute the exit lat/lon of a <see cref="PathPrimitiveSlowTurn"/> by
    /// projecting from the arc centre along the final bearing-from-centre.
    /// </summary>
    private static (double Lat, double Lon) SlowTurnExitPosition(PathPrimitiveSlowTurn turn)
    {
        double signedSweep = turn.RightTurn ? turn.SweepDeg : -turn.SweepDeg;
        double finalBearingDeg = ((turn.StartBearingFromCenterDeg + signedSweep) % 360.0 + 360.0) % 360.0;
        return GeoMath.ProjectPoint(turn.CenterLat, turn.CenterLon, new TrueHeading(finalBearingDeg), turn.RadiusNm);
    }

    private static LineUpPathPlan Fault(AircraftCategory category, double rwyHdgDeg, double turnAngleDeg, double arcSpeedKts, string reason) =>
        new()
        {
            Kind = LineUpPathKind.Fault,
            FaultReason = reason,
            Category = category,
            RunwayHeadingDeg = rwyHdgDeg,
            TurnAngleDeg = turnAngleDeg,
            ArcSpeedKts = arcSpeedKts,
            Provenance = "fault",
        };
}

internal static partial class LineUpGeometryLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUpGeometry] pivot chosen: cross={Cross:F0}ft dHdg={DHdg:F1}° turn={Turn:F0}° wasteStraight={Waste:F0}ft "
            + "remaining={Remain:F0}ft (turn-ok={TurnOk}, converging={Conv}, radius-fail={RadFail}, waste-fail={WasteFail})"
    )]
    internal static partial void LineUpGeometryPivotChosenCrossFtDHdg(
        this ILogger logger,
        double cross,
        double dHdg,
        double turn,
        double waste,
        double remain,
        bool turnOk,
        bool conv,
        bool radFail,
        bool wasteFail
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUpGeometry] aligned chosen: cross={Cross:F0}ft dHdg={DHdg:F1}° turn={Turn:F0}° wasteStraight={Waste:F0}ft "
            + "remaining={Remain:F0}ft"
    )]
    internal static partial void LineUpGeometryAlignedChosenCrossFtDHdg(
        this ILogger logger,
        double cross,
        double dHdg,
        double turn,
        double waste,
        double remain
    );
}
