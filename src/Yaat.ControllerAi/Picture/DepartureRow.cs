namespace Yaat.ControllerAi.Picture;

/// <summary>One departure, at the hold short, on its way there or in position.</summary>
public sealed record DepartureRow
{
    /// <summary>The departure.</summary>
    public required string AircraftId { get; init; }

    /// <summary>It is held for release.</summary>
    public required bool HeldForRelease { get; init; }

    /// <summary>It is a super or a heavy and moves on the ground, not on its takeoff roll.</summary>
    public required bool SuperOrHeavyInMotion { get; init; }

    /// <summary>It has a runway crossing left to make before it can depart, cleared or not.</summary>
    public required bool CrossingLeft { get; init; }

    /// <summary>It is on the runway, lined up or lining up.</summary>
    public required bool InPosition { get; init; }

    /// <summary>It is on the runway and still lining up.</summary>
    public required bool LiningUp { get; init; }

    /// <summary>
    /// Seconds of taxi left to the holding position it enters the runway from; 0 there and in position. Null when its way to the runway is
    /// not known.
    /// </summary>
    public required double? SecondsToBar { get; init; }

    /// <summary>When in its takeoff roll an arrival behind it has its separation.</summary>
    public required SeparationAfterRoll SeparationAfterRoll { get; init; }
}

/// <summary>
/// The seconds of a departure's takeoff roll after which an arrival behind it on the same runway has its separation (7110.65 3-10-3.a.2),
/// by the arrival's category. Null when it has none within the time the host looks ahead.
/// </summary>
/// <param name="CategoryI">For an arrival of category I.</param>
/// <param name="CategoryII">For an arrival of category II.</param>
/// <param name="CategoryIII">For an arrival of category III.</param>
public sealed record SeparationAfterRoll(double? CategoryI, double? CategoryII, double? CategoryIII)
{
    /// <summary>The seconds for an arrival of <paramref name="category"/>.</summary>
    /// <param name="category">The arrival's category.</param>
    /// <returns>The seconds, or null.</returns>
    public double? For(RunwayCategory category) =>
        category switch
        {
            RunwayCategory.I => CategoryI,
            RunwayCategory.II => CategoryII,
            RunwayCategory.III => CategoryIII,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Not a defined RunwayCategory value"),
        };
}
