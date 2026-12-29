namespace Yaat.ControllerAi.Picture;

/// <summary>
/// Another aircraft that uses the runway in the judged arrival's direction, or may do so before it. One that has landed to a full stop, or
/// is on the runway for another reason, is a <see cref="SurfaceUse"/> instead.
/// </summary>
public abstract record LandingLeader
{
    private LandingLeader() { }

    /// <summary>The aircraft.</summary>
    public abstract string AircraftId { get; }

    /// <summary>
    /// A departure cleared for takeoff from the hold short that has not waited in position and has not begun to roll: at its bar, taxiing to
    /// it, or lining up from it without stopping. One that lined up to wait is an <see cref="InPosition"/>, cleared for takeoff or not.
    /// </summary>
    /// <param name="Departure">The departure.</param>
    /// <param name="SecondsSinceCleared">Seconds since its takeoff clearance.</param>
    public sealed record ClearedDeparture(DepartureRow Departure, double SecondsSinceCleared) : LandingLeader
    {
        /// <inheritdoc/>
        public override string AircraftId => Departure.AircraftId;
    }

    /// <summary>
    /// A departure on its takeoff roll, or lifted off and still along the runway. An arrival that goes around, or is on a low approach, a
    /// touch-and-go or the option, is one too once it is past the landing threshold or has touched down (7110.65 3-8-2).
    /// </summary>
    /// <param name="AircraftId">The departure.</param>
    /// <param name="SeparationSeconds">
    /// Seconds from now until the judged arrival has its separation from it, measured from the landing threshold (7110.65 3-10-3.a.2); 0
    /// when it has. Null when that is not known.
    /// </param>
    public sealed record RollingDeparture(string AircraftId, double? SeparationSeconds) : LandingLeader
    {
        /// <inheritdoc/>
        public override string AircraftId { get; } = AircraftId;
    }

    /// <summary>
    /// Another airborne arrival to the same runway end, ahead of the judged one or not. An arrival that goes around, or is on a low
    /// approach, a touch-and-go or the option, stays one until it is past the landing threshold or has touched down, and is a
    /// <see cref="RollingDeparture"/> from then on (7110.65 3-8-2).
    /// </summary>
    /// <param name="AircraftId">The arrival.</param>
    /// <param name="DistanceNm">The path it has left to the landing threshold; null when it could not be measured.</param>
    /// <param name="SecondsToThreshold">Seconds to the landing threshold at its present ground speed; null when not known.</param>
    /// <param name="LatestSeconds">The most time it needs to the landing threshold; null when not known.</param>
    /// <param name="LandingIntervalSeconds">What its landing takes, from the threshold until it is clear of the runway.</param>
    /// <param name="ClearedToLand">It holds a landing clearance.</param>
    /// <param name="WillNotLandFullStop">
    /// It is going around, or means to do something else than land to a full stop, and is not yet past the landing threshold or down.
    /// </param>
    public sealed record ArrivalAhead(
        string AircraftId,
        double? DistanceNm,
        double? SecondsToThreshold,
        double? LatestSeconds,
        double LandingIntervalSeconds,
        bool ClearedToLand,
        bool WillNotLandFullStop
    ) : LandingLeader
    {
        /// <inheritdoc/>
        public override string AircraftId { get; } = AircraftId;
    }

    /// <summary>
    /// An aircraft that lined up to wait, or is entering the runway to do so, and has not begun its takeoff roll, whether or not it has since
    /// been cleared for takeoff (7110.65 3-10-5.e.1). One cleared for takeoff from the hold short that never waited in position is a
    /// <see cref="ClearedDeparture"/>.
    /// </summary>
    /// <param name="AircraftId">The aircraft.</param>
    public sealed record InPosition(string AircraftId) : LandingLeader
    {
        /// <inheritdoc/>
        public override string AircraftId { get; } = AircraftId;
    }
}
