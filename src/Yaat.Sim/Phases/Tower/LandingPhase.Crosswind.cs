namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The steering along the runway centerline: crabbed into the wind in the air, along the runway on the ground
/// (Airplane Flying Handbook ch. 9, "Crosswind Final Approach" and "Crosswind Touchdown").
/// </summary>
public sealed partial class LandingPhase
{
    /// <summary>
    /// The steering target on the wheels: the runway heading plus a bounded correction proportional to the cross-track
    /// error, with no crab, since the wheels resist the wind.
    /// </summary>
    private static TrueHeading GroundCenterlineSteeringTarget(PhaseContext ctx, LandingPlan plan) =>
        new(plan.RunwayHeading.Degrees - CenterlineCorrectionDeg(ctx, plan));

    /// <summary>
    /// The steering target in the air: <see cref="GroundCenterlineSteeringTarget"/> plus the crab that keeps the track on the
    /// runway heading in the wind of the last seconds. The bound of the correction holds for the cross-track part alone.
    /// <see cref="FinalApproachPhase"/> flies the same sum, so the heading does not jump, and the bank does not trip the
    /// stabilization gate, where this phase takes over.
    /// </summary>
    private static TrueHeading AirborneCenterlineSteeringTarget(PhaseContext ctx, LandingPlan plan)
    {
        TrueHeading crabbed = RunwayTrackingHeading(ctx, plan);
        return new TrueHeading(crabbed.Degrees - CenterlineCorrectionDeg(ctx, plan));
    }

    /// <summary>The heading that tracks the runway in the wind of the last seconds.</summary>
    private static TrueHeading RunwayTrackingHeading(PhaseContext ctx, LandingPlan plan) =>
        FlightPhysics.CrabbedHeading(ctx.Aircraft, ctx.Weather, plan.RunwayHeading.Degrees, ctx.ScenarioElapsedSeconds);

    private static double CenterlineCorrectionDeg(PhaseContext ctx, LandingPlan plan)
    {
        double signedXte = GeoMath.SignedCrossTrackDistanceNm(
            ctx.Aircraft.Position,
            new LatLon(plan.ThresholdLat, plan.ThresholdLon),
            plan.RunwayHeading
        );
        return Math.Clamp(signedXte * CenterlineGainDegPerNm, -MaxCenterlineCorrectionDeg, MaxCenterlineCorrectionDeg);
    }
}
