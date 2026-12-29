namespace Yaat.ControllerAi.Picture;

/// <summary>
/// Another aircraft that is, was or will be a departure, or uses the runway in use from its other end, as the judged departure sees it.
/// </summary>
public sealed record LeaderRow
{
    /// <summary>The aircraft.</summary>
    public string AircraftId => Wake.AircraftId;

    /// <summary>What says how long the departure waits for its wake turbulence.</summary>
    public required LeaderWake Wake { get; init; }

    /// <summary>
    /// The runway it uses now from the end opposite to the departure's: on it, cleared to line up or take off from it (from the clearance
    /// on), departing over it, on final for it or cleared to land on it. How far out a final counts is the host's to say; Yaat.Sim takes 10 NM.
    /// </summary>
    public required OtherEndUse UsesFromOtherEnd { get; init; }

    /// <summary>
    /// Its spacing as a departure ahead on the same runway, in the same direction: rolling, or lifted off and still along the runway. Null when
    /// it is none. An aircraft on an option still on the ground counts as one.
    /// </summary>
    public required LeaderSpacing? Ahead { get; init; }
}

/// <summary>Which runway an aircraft uses from the end opposite to the departure's.</summary>
public enum OtherEndUse
{
    /// <summary>None.</summary>
    None,

    /// <summary>The departure's own runway.</summary>
    SameRunway,

    /// <summary>A parallel less than 2,500 ft away, and not the departure's own runway.</summary>
    CloseParallel,
}

/// <summary>How a departure ahead gets its same-runway distance (7110.65 3-9-6.a).</summary>
/// <param name="DistanceSeconds">
/// Seconds from now after which <see cref="Yaat.ControllerAi.Runways.SameRunwayMinima.DepartureBehindDepartureSatisfied"/> holds, with the
/// distance measured from the start of the judged departure's roll, or the departure ahead has turned away; negative when it did before now.
/// Null when that is not within the time the host looks ahead, or cannot be projected.
/// </param>
public sealed record LeaderSpacing(double? DistanceSeconds);

/// <summary>What the wake turbulence rules read of an aircraft and the departure judged behind it.</summary>
public sealed record LeaderWake
{
    /// <summary>The aircraft.</summary>
    public required string AircraftId { get; init; }

    /// <summary>Its wake turbulence category.</summary>
    public required WakeCategory Category { get; init; }

    /// <summary>The judged departure's wake turbulence category.</summary>
    public required WakeCategory DepartureCategory { get; init; }

    /// <summary>
    /// The judged departure's roll starts from an intersection: more than 500 ft from where a roll at its runway's full length starts.
    /// </summary>
    public required bool FromIntersection { get; init; }

    /// <summary>
    /// The parallel less than 2,500 ft away it is cleared to take off from in the departure's direction, its roll not begun; null when there
    /// is none. One cleared onto the departure's own runway is a <see cref="SurfaceUse"/> instead.
    /// </summary>
    public required LeaderRunway? Awaited { get; init; }

    /// <summary>
    /// The runway, the departure's own or a close parallel, it is cleared to take off from at the other end, its roll not begun; null when
    /// there is none. Only <see cref="Yaat.ControllerAi.Runways.WakeOwed"/> reads it: for the takeoff gate, give
    /// <see cref="LeaderRow.UsesFromOtherEnd"/> as well.
    /// </summary>
    public required LeaderRunway? AwaitedFromOtherEnd { get; init; }

    /// <summary>Its last departure, from the same runway or a parallel at any spacing; null when there is none.</summary>
    public required LeaderDeparture? Departed { get; init; }
}

/// <summary>How a runway and the start of a roll on it lie to the judged departure's.</summary>
/// <param name="SamePavement">It is the departure's own runway, either end; otherwise a parallel.</param>
/// <param name="CentrelineFt">Feet between the centrelines; read for a parallel.</param>
/// <param name="PathsCross">The flight paths cross, or may as far as the host can tell; read for a parallel.</param>
/// <param name="StartsApart">The two rolls start more than 500 ft apart along the runways; read for a roll in the departure's direction.</param>
/// <param name="ThresholdsOffset">
/// On a parallel, the full-length roll starts of the two runways lie more than 500 ft apart along them (7110.65 3-9-7.a.2(b) and a.3);
/// read for a roll in the departure's direction.
/// </param>
public sealed record LeaderRunway(bool SamePavement, double CentrelineFt, bool PathsCross, bool StartsApart, bool ThresholdsOffset);

/// <summary>A departure already made, a low approach, touch-and-go or go-around included. Times are on the host's clock.</summary>
/// <param name="Runway">Where it was.</param>
/// <param name="FromOtherEnd">It was in the direction opposite to the judged departure's.</param>
/// <param name="RollStartedAtSeconds">When its takeoff roll began; null when it made none, and when that is not known.</param>
/// <param name="AirborneAtSeconds">
/// When it lifted off, or crossed the landing threshold without landing; null when it has not yet, and when that is not known.
/// </param>
public sealed record LeaderDeparture(LeaderRunway Runway, bool FromOtherEnd, double? RollStartedAtSeconds, double? AirborneAtSeconds);
