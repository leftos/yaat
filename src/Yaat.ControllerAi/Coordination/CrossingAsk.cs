namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// One aircraft whose next stop is an uncleared runway crossing, as Ground weighs whether to clear it or to ask the tower. Whether the
/// crossing is safe is asked apart (<see cref="ICrossingChecks"/>), and only when it matters.
/// </summary>
public sealed record CrossingAsk
{
    /// <summary>The aircraft.</summary>
    public required string AircraftId { get; init; }

    /// <summary>The field it is at, as normalised by the host; null when that is not known.</summary>
    public required string? FieldId { get; init; }

    /// <summary>The node of the crossing's bar.</summary>
    public required int BarNode { get; init; }

    /// <summary>The id of the runway end the crossing is named by, as normalised by the host.</summary>
    public required string RunwayEndId { get; init; }

    /// <summary>That end as it is said; it is wording, and nothing is decided by it.</summary>
    public required string RunwayEnd { get; init; }

    /// <summary>Somebody, a controller of this kind or a human, works the tower at the field.</summary>
    public required bool LocalStaffed { get; init; }

    /// <summary>The field's active runways are listed. Without a list nothing is known to be inactive.</summary>
    public required bool ActiveListKnown { get; init; }

    /// <summary>That list names an end of the runway.</summary>
    public required bool ActiveListNamesIt { get; init; }

    /// <summary>An aircraft other than this one has a takeoff or a landing on the runway still ahead of it.</summary>
    public required bool UsedAheadByAnother { get; init; }

    /// <summary>The taxiway the route comes to the bar on; null when that is not known.</summary>
    public required string? TaxiwayAtBar { get; init; }

    /// <summary>The taxiway the aircraft is on; null when that is not known.</summary>
    public required string? CurrentTaxiway { get; init; }
}
