namespace Yaat.Sim;

/// <summary>
/// Auto-release tuning for direct GIVEWAY holds, applied in
/// <see cref="FlightPhysics.UpdateGiveWayResume"/>. These govern the safety-net
/// release paths layered on top of the pure bearing/heading geometry in
/// <see cref="FlightPhysics.IsGiveWayMet"/>, which apply only where both taxi routes exist and do not meet across
/// each other: while they share such a node (<see cref="GroundConflictDetector.GiveWayJunctionOf"/>), neither the
/// safety timeout nor the stationary bypass releases the hold, which lasts until the target's tail has cleared the
/// node; and while either aircraft drives no route, neither they nor the geometry release it. On those two kinds of hold,
/// a target stopped for <see cref="TargetStationaryThresholdSeconds"/> draws the pilot's one "it appears stopped" call
/// instead (<see cref="FlightPhysics.IsHeldForStoppedTraffic"/>). They do not apply to a deferred GIVEWAY or a queued
/// GiveWay block, which have no safety net: the shared node decides, then a target running head-on along the route,
/// then the pure geometry.
/// </summary>
internal static class GiveWayConstants
{
    /// <summary>
    /// A GIVEWAY hold older than this auto-releases as a safety net — e.g. a
    /// typo'd-but-real distant target that will never satisfy the pass geometry.
    /// </summary>
    public const double SafetyTimeoutSeconds = 300.0;

    /// <summary>
    /// The yield target must be stopped at least this long before the
    /// stalemate-bypass fallback may release the held aircraft, or, where the bypass does not apply,
    /// before the pilot says it holds for traffic that appears stopped.
    /// </summary>
    public const double TargetStationaryThresholdSeconds = 30.0;

    /// <summary>Ground speed (kts) at or below which an aircraft counts as stationary for the idle timer.</summary>
    public const double StationarySpeedThresholdKts = 1.0;

    /// <summary>
    /// On safety timeout, the aircraft only force-releases if it has lateral room to pass the
    /// target OR the target is farther than this — so the timeout can't drive an aircraft into a
    /// merely-slow target sitting close and dead ahead. A phantom/typo'd distant target clears it.
    /// </summary>
    public const double SafetyTimeoutClearDistanceNm = 0.25;
}
