namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// One taxiway stretch one position has asked its owner for, for one aircraft, with the approval once given. An aircraft has one per hold.
/// </summary>
public sealed record StretchRequest
{
    /// <summary>The aircraft that would taxi through.</summary>
    public required string AircraftId { get; init; }

    /// <summary>The node of the hold short of the stretch.</summary>
    public required int HoldNode { get; init; }

    /// <summary>The field the stretch is at, as normalised by the host.</summary>
    public required string FieldId { get; init; }

    /// <summary>The stretch's name, unique at its field.</summary>
    public required string Stretch { get; init; }

    /// <summary>The position that asked.</summary>
    public required string RequestedBy { get; init; }

    /// <summary>When it first asked, which is the request's place in line.</summary>
    public required double RequestedAtSeconds { get; init; }

    /// <summary>When it last asked, which the wait for an answer runs from.</summary>
    public required double LastAskedAtSeconds { get; init; }

    /// <summary>
    /// When the aircraft was last seen unable to go (<see cref="IStretchChecks.IsFreeToGo"/>); null when it never was. The owner thinks the
    /// request over anew from then.
    /// </summary>
    public double? KeptAtSeconds { get; init; }

    /// <summary>The position whose approval stands; null while there is none.</summary>
    public string? ApprovedBy { get; init; }

    /// <summary>When the approval was given; null while there is none.</summary>
    public double? ApprovedAtSeconds { get; init; }

    /// <summary>The aircraft has been told to resume taxi, and that does not show on its hold yet.</summary>
    public bool IsReleased { get; init; }

    /// <summary>An approval stands, used or not.</summary>
    public bool IsApproved => ApprovedBy is not null;
}
