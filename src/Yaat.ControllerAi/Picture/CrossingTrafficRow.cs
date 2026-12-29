namespace Yaat.ControllerAi.Picture;

/// <summary>
/// Another aircraft that uses a runway whose pavement or flight path crosses the judged departure's. It holds up the departure by at most
/// one of <paramref name="Ahead"/> and <paramref name="Arrival"/>, and by its wake turbulence beside that. One with none of the three may
/// still be traffic the departure is told about (<see cref="IsThere"/>).
/// </summary>
/// <param name="AircraftId">The aircraft.</param>
/// <param name="Ahead">
/// It must be out of the way before the departure rolls: a departure, a low approach or go-around past its threshold included, or a lander
/// on the ground. It stays for the 5 s after the aircraft is out of the way, with a negative <see cref="CrossingPreceding.ReleasedInSeconds"/>,
/// since a departure in position is cleared only then. Null when the aircraft is neither ahead nor was within the last 5 s.
/// </param>
/// <param name="Arrival">It is still to arrive on the crossing runway; null when it is not.</param>
/// <param name="Wake">
/// The wake it leaves, or will leave, where the flight paths cross; null when it leaves none there, while its takeoff has not begun, since two
/// departures would then wait for each other, and while it is only an arrival, which the departure goes before.
/// An arrival that left wake on an earlier pass, by a go-around or a touch-and-go, still has it, with the time its
/// clock started; beside an <paramref name="Arrival"/> with no <paramref name="Ahead"/> a wake without that time is not read.
/// </param>
public sealed record CrossingTrafficRow(string AircraftId, CrossingPreceding? Ahead, CrossingArrival? Arrival, CrossingWake? Wake)
{
    /// <summary>
    /// It is on the crossing runway and stays where it is or short of the departure's: lined up with no takeoff clearance, short of the
    /// crossing or on it, or landed and sure to stay short of it. It holds nothing up, but each of the two is told about the other
    /// (7110.65 3-9-8.a, 3-9-4.j).
    /// </summary>
    public bool IsThere { get; init; }
}

/// <summary>What an aircraft ahead on a crossing runway does there.</summary>
public enum CrossingPrecedingKind
{
    /// <summary>It departs, or flies over the runway without landing.</summary>
    Departure,

    /// <summary>It has landed.</summary>
    Lander,
}

/// <summary>An aircraft ahead on a crossing runway that is in the departure's way, or was until just now (7110.65 3-9-8.b.1 and .b.2).</summary>
/// <param name="Kind">What it does there.</param>
/// <param name="ReleasedInSeconds">
/// Seconds from now until it no longer keeps the departure from rolling: airborne and past the crossing or turned away from it; or, for a
/// lander, past it, clear of its runway or sure to stay short. Negative when that was before now; null when nothing says when.
/// </param>
public sealed record CrossingPreceding(CrossingPrecedingKind Kind, double? ReleasedInSeconds);

/// <summary>An arrival to a crossing runway. A null time or distance is not known, and closes the gate; a null cut-off is none.</summary>
/// <param name="EarliestSeconds">The least time it needs to its landing threshold or to the departure's flight path, whichever is first.</param>
/// <param name="ThresholdSeconds">The time it needs to its landing threshold.</param>
/// <param name="ThresholdDistanceNm">The path it has left to its landing threshold.</param>
/// <param name="PassAfterRollSeconds">
/// Seconds of its takeoff roll after which the departure is past the crossing runway or its flight path; null when it never is.
/// </param>
/// <param name="CutoffNm">
/// How far from its landing threshold it must still be when the takeoff clearance is issued, where the airport has such a local rule. It depends
/// on the airport, on where the departure stands (one still lining up counts as at the hold short) and on the arrival: the distances are for
/// jet finals, so an arrival of <see cref="RunwayCategory.I"/> or <see cref="RunwayCategory.II"/> has none and goes by time alone. Null where
/// there is none.
/// </param>
public sealed record CrossingArrival(
    double? EarliestSeconds,
    double? ThresholdSeconds,
    double? ThresholdDistanceNm,
    double? PassAfterRollSeconds,
    double? CutoffNm
);

/// <summary>What the wake turbulence interval behind an aircraft on a crossing runway is read from (7110.65 3-9-8.b.4).</summary>
/// <param name="Category">The aircraft's wake turbulence category.</param>
/// <param name="DepartureCategory">The judged departure's.</param>
/// <param name="ClockStartedAtSeconds">
/// When the interval began, on the host's clock: at the start of its takeoff roll, or, for one that made none, when it crossed the threshold
/// or went around. Null when that is not known.
/// </param>
/// <param name="OnGroundAtCrossing">It was or will be on the ground where the paths cross; false when its liftoff cannot be placed.</param>
public sealed record CrossingWake(WakeCategory Category, WakeCategory DepartureCategory, double? ClockStartedAtSeconds, bool OnGroundAtCrossing);
