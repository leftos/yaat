namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The level hold over the runway: an aircraft that reaches the runway with its turn onto final unfinished stays level
/// until the turn is done, then resumes a normal descent.
/// </summary>
public sealed partial class LandingPhase
{
    // A tight turn onto final (a short approach, say) can still be unfinished when LandingPhase takes over, and its bank
    // would trip the stabilization gate. AIM 4-3-3 lets the pilot vary the size of the pattern, and the runway is long
    // enough to finish the turn level above it and land further down, so the descent and the gate wait for the turn. A nose
    // turned into a crosswind, whether for the crab or to work back to the centreline, is no unfinished turn: the heading
    // is judged against the one that tracks the runway in the wind, and the limit leaves room for the correction back.
    // The last degrees of a tight turn are still flown at a bank past the gate's limit for longer than its grace, so a hold
    // once begun also waits for the bank; bank alone never begins one.
    // MaxFloatDistanceNm bounds the hold, so a misaligned approach still meets the gate.
    private const double RolloutHeadingErrorDeg = 5.0;
    private const double MaxFloatDistanceNm = 0.5; // ~3000 ft — more than half a typical GA runway

    /// <summary>
    /// A hold is under way. Snapshotted: in its last degrees the bank alone keeps it going, which a restored phase could not tell
    /// from a hold that never began.
    /// </summary>
    private bool _floatingForRollout;

    /// <summary>
    /// Whether the aircraft is still turning onto final: airborne, no further than <see cref="MaxFloatDistanceNm"/> past the
    /// threshold, and its nose more than <see cref="RolloutHeadingErrorDeg"/> off the heading that tracks the runway in the
    /// wind of the last seconds (<see cref="FlightPhysics.SmoothedWindCorrectionAngleDeg"/>) or, once the hold has begun, its
    /// bank still past the stabilization gate's limit (<see cref="StabilizedBankDeg"/>).
    /// </summary>
    private bool IsRollingOutOverRunway(PhaseContext ctx, LandingPlan plan)
    {
        // The wind samples cost the most, so the cheap answers come first.
        if (ctx.Aircraft.IsOnGround || IsPastLevelHoldLimit(ctx, plan))
        {
            return false;
        }

        bool stillBanked = _floatingForRollout && (Math.Abs(ctx.Aircraft.BankAngle) > StabilizedBankDeg);
        return stillBanked || (RunwayTrackingHeading(ctx, plan).AbsAngleTo(ctx.Aircraft.TrueHeading) > RolloutHeadingErrorDeg);
    }

    /// <summary>
    /// Whether the aircraft is more than <see cref="MaxFloatDistanceNm"/> past the threshold, so that a misaligned approach
    /// does not fly level down the whole runway.
    /// </summary>
    private static bool IsPastLevelHoldLimit(PhaseContext ctx, LandingPlan plan)
    {
        var threshold = new LatLon(plan.ThresholdLat, plan.ThresholdLon);
        double offRunwayHeadingDeg = NormalizeAngle180(GeoMath.BearingTo(threshold, ctx.Aircraft.Position) - plan.RunwayHeading.Degrees);
        bool pastThreshold = Math.Abs(offRunwayHeadingDeg) <= 90.0;
        return pastThreshold && (GeoMath.DistanceNm(ctx.Aircraft.Position, threshold) > MaxFloatDistanceNm);
    }

    /// <summary>
    /// Holds level flight while the aircraft completes its turn: no descent and no flare until the hold ends.
    /// </summary>
    private static void HoldLevelDuringRollout(PhaseContext ctx)
    {
        ctx.Targets.TargetAltitude = ctx.Aircraft.Altitude;
        ctx.Targets.DesiredVerticalRate = 0;
    }

    /// <summary>
    /// Resumes the descent to the field at the glidepath's rate for the ground speed. With no rate commanded, the physics
    /// would descend at the type's own rate, steep enough for some jets to trip the stabilization gate.
    /// </summary>
    private static void ResumeDescentAfterHold(PhaseContext ctx, LandingPlan plan)
    {
        ctx.Targets.TargetAltitude = plan.FieldElevation;
        ctx.Targets.DesiredVerticalRate = -GlideSlopeGeometry.RequiredDescentRate(
            ctx.Aircraft.GroundSpeed,
            GlideSlopeGeometry.AngleForCategory(ctx.Category)
        );
    }
}
