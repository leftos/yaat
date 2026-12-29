namespace Yaat.ControllerAi.Coordination;

/// <summary>A runway that crossings may claim.</summary>
/// <param name="FieldId">The field it is at, as normalised by the host.</param>
/// <param name="End1Id">The id of one end, as normalised by the host.</param>
/// <param name="End2Id">The id of the other end, as normalised by the host.</param>
public sealed record ClaimRunway(string FieldId, string End1Id, string End2Id);

/// <summary>How an aircraft is cleared across a runway by what it does now.</summary>
public enum AcrossBy
{
    /// <summary>By nothing it does now; a bar on its route may still be cleared.</summary>
    None,

    /// <summary>It is crossing.</summary>
    Crossing,

    /// <summary>It holds at a crossing bar of the runway and has been released.</summary>
    ReleasedAtItsBar,

    /// <summary>It follows another aircraft and is cleared across.</summary>
    Follow,
}

/// <summary>What one aircraft is to a runway that its crossing may claim.</summary>
/// <param name="AircraftId">The aircraft.</param>
/// <param name="OnGroundAtField">It is on the ground at the runway's field. Only then does what it does itself claim the runway.</param>
/// <param name="AcrossBy">How it is cleared across by what it does now.</param>
/// <param name="ClearedBarFt">
/// How far along its route it has to go to the nearest cleared crossing bar of the runway; null when none is ahead. Read for
/// <see cref="AcrossBy.None"/>.
/// </param>
/// <param name="CrossBeingIssued">It has been told to cross the runway, and its pilot has not acted on that yet.</param>
/// <param name="HeldAtCrossingBar">It holds at a crossing bar of the runway.</param>
/// <param name="NextBarFt">
/// How far along its route it has to go to the next holding position of the runway, on either side of it; null when none is ahead or
/// it drives no route.
/// </param>
public sealed record ClaimRow(
    string AircraftId,
    bool OnGroundAtField,
    AcrossBy AcrossBy,
    double? ClearedBarFt,
    bool CrossBeingIssued,
    bool HeldAtCrossingBar,
    double? NextBarFt
);
