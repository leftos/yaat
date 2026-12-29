using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>
/// The same-runway separation distances by category (7110.65 3-9-6.a, 3-10-3.a), and whether two aircraft have them. They are not symmetric
/// in the two categories: only a category III on either side raises them for both, and else the succeeding aircraft's category decides.
/// </summary>
public static class SameRunwayMinima
{
    /// <summary>
    /// 3-9-6.a: how far ahead a departure that is airborne and has not crossed the runway end must be. A category I behind a category II keeps
    /// a.1's 3,000 ft (a.2), and a.3's 4,500 ft are for "when either the succeeding or both are Category II".
    /// </summary>
    /// <param name="preceding">The category of the departure ahead.</param>
    /// <param name="succeeding">The category of the departure behind it.</param>
    /// <returns>The distance in feet.</returns>
    public static double DepartureBehindDepartureFt(RunwayCategory preceding, RunwayCategory succeeding) =>
        LandingBehindLandingExceptionFt(preceding, succeeding) ?? 6000;

    /// <summary>3-10-3.a.2: how far from the landing threshold an airborne departure must be when an arrival crosses it.</summary>
    /// <param name="preceding">The departure's category.</param>
    /// <param name="succeeding">The arrival's category.</param>
    /// <returns>The distance in feet.</returns>
    public static double ArrivalBehindDepartureFt(RunwayCategory preceding, RunwayCategory succeeding) =>
        LandingBehindLandingExceptionFt(preceding, succeeding) ?? 6000;

    /// <summary>3-10-3.a.1: how far from the landing threshold a landed aircraft still on the runway must be when an arrival crosses it.</summary>
    /// <param name="preceding">The landed aircraft's category.</param>
    /// <param name="succeeding">The arrival's category.</param>
    /// <returns>The distance in feet; null when there is no exception, a category III on either side, and the runway must be clear.</returns>
    public static double? LandingBehindLandingExceptionFt(RunwayCategory preceding, RunwayCategory succeeding)
    {
        if ((preceding == RunwayCategory.III) || (succeeding == RunwayCategory.III))
        {
            return null;
        }

        return succeeding == RunwayCategory.II ? 4500 : 3000;
    }

    /// <summary>Whether a departure has 3-9-6.a from the departure ahead of it.</summary>
    /// <param name="precedingCrossedRunwayEnd">The one ahead has crossed the runway end.</param>
    /// <param name="precedingAirborne">It is airborne.</param>
    /// <param name="spacingFt">How far it is ahead.</param>
    /// <param name="preceding">Its category.</param>
    /// <param name="succeeding">The category of the departure behind it.</param>
    /// <returns>Whether the separation exists.</returns>
    public static bool DepartureBehindDepartureSatisfied(
        bool precedingCrossedRunwayEnd,
        bool precedingAirborne,
        double spacingFt,
        RunwayCategory preceding,
        RunwayCategory succeeding
    ) => precedingCrossedRunwayEnd || (precedingAirborne && (spacingFt >= DepartureBehindDepartureFt(preceding, succeeding)));

    /// <summary>
    /// Whether an arrival has 3-10-3.a.2 from a departure. The runway end is the pavement's and the distance counts from the landing
    /// threshold: what the exception protects is the arrival crossing that threshold.
    /// </summary>
    /// <param name="departureCrossedRunwayEnd">The departure has crossed the runway end.</param>
    /// <param name="departureAirborne">It is airborne.</param>
    /// <param name="departureAlongLandingThresholdFt">How far it is past the landing threshold.</param>
    /// <param name="preceding">Its category.</param>
    /// <param name="succeeding">The arrival's category.</param>
    /// <returns>Whether the separation exists.</returns>
    public static bool ArrivalBehindDepartureSatisfied(
        bool departureCrossedRunwayEnd,
        bool departureAirborne,
        double departureAlongLandingThresholdFt,
        RunwayCategory preceding,
        RunwayCategory succeeding
    ) => departureCrossedRunwayEnd || (departureAirborne && (departureAlongLandingThresholdFt >= ArrivalBehindDepartureFt(preceding, succeeding)));

    /// <summary>
    /// Whether an arrival has 3-10-3.a.1 from a landed aircraft. The distance counts from the landing threshold: a lander never used the
    /// pavement before a displaced one, so it is not credited with it.
    /// </summary>
    /// <param name="landerClearOfRunway">The lander is clear of the runway.</param>
    /// <param name="landerOnGround">It is on the ground.</param>
    /// <param name="landerAlongLandingThresholdFt">How far it is past the landing threshold.</param>
    /// <param name="preceding">Its category.</param>
    /// <param name="succeeding">The arrival's category.</param>
    /// <returns>Whether the separation exists.</returns>
    public static bool ArrivalBehindLandingSatisfied(
        bool landerClearOfRunway,
        bool landerOnGround,
        double landerAlongLandingThresholdFt,
        RunwayCategory preceding,
        RunwayCategory succeeding
    ) => landerClearOfRunway || (landerOnGround && (landerAlongLandingThresholdFt >= LandingBehindLandingExceptionFt(preceding, succeeding)));
}
