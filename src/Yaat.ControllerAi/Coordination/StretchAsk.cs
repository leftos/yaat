namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// One aircraft whose next uncleared hold, ahead of it or under it, is short of a taxiway stretch another position owns, or owned until
/// now, as Ground weighs it. The host builds none for a stretch behind another uncleared hold: the release names no hold, so it would clear that one.
/// Whether the stretch is safe is asked apart (<see cref="IStretchChecks"/>), and only when it matters.
/// </summary>
public sealed record StretchAsk
{
    /// <summary>The aircraft.</summary>
    public required string AircraftId { get; init; }

    /// <summary>The field it is at, as normalised by the host.</summary>
    public required string FieldId { get; init; }

    /// <summary>The node of the hold.</summary>
    public required int HoldNode { get; init; }

    /// <summary>How far the hold is along the route, in feet; 0 once the aircraft stands at it.</summary>
    public required double DistanceFt { get; init; }

    /// <summary>The stretch's name, unique at its field.</summary>
    public required string Stretch { get; init; }

    /// <summary>
    /// The stretch belongs to another position now. When it does not any more, Ground releases the aircraft without asking, once it is
    /// safe; the host then builds the ask only for a hold of Ground's own making.
    /// </summary>
    public required bool IsBorrowed { get; init; }

    /// <summary>Somebody, a controller of this kind or a human, works the tower at the field.</summary>
    public required bool LocalStaffed { get; init; }
}
