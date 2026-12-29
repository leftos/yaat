namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// One runway crossing one position has asked another for (7110.65 §3-1-3.a), and its approval once given. An aircraft has one per
/// crossing bar.
/// </summary>
public sealed record CrossingRequest
{
    /// <summary>The aircraft that would cross.</summary>
    public required string AircraftId { get; init; }

    /// <summary>The node of the crossing's bar.</summary>
    public required int BarNode { get; init; }

    /// <summary>The field the crossing is at, as normalised by the host.</summary>
    public required string FieldId { get; init; }

    /// <summary>The id of the runway end the request names, as normalised by the host.</summary>
    public required string RunwayEndId { get; init; }

    /// <summary>That end as the request says it; it is wording, and nothing is decided by it.</summary>
    public required string RunwayEnd { get; init; }

    /// <summary>The point of crossing the request names: a taxiway.</summary>
    public required string At { get; init; }

    /// <summary>The position that asked.</summary>
    public required string RequestedBy { get; init; }

    /// <summary>When it first asked.</summary>
    public required double RequestedAtSeconds { get; init; }

    /// <summary>The position whose approval stands; null while the request is open.</summary>
    public string? ApprovedBy { get; init; }

    /// <summary>When the approval was given; null while the request is open.</summary>
    public double? ApprovedAtSeconds { get; init; }

    /// <summary>
    /// Since when, while still open, it has had a newer request to hold back (7110.65 §2-1-4), the seconds in which either crossing was
    /// unsafe included; null while it has none, and from the approval of one it let past until it holds another back.
    /// </summary>
    public double? HoldingBackSinceSeconds { get; init; }

    /// <summary>The approval has been used: the crossing clearance is issued and not yet seen on the bar.</summary>
    public bool IsUsed { get; init; }

    /// <summary>An approval stands, used or not.</summary>
    public bool IsApproved => ApprovedBy is not null;
}
