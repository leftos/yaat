namespace Yaat.ControllerAi.Picture;

/// <summary>What a tower-cab position works; one position may work both.</summary>
[Flags]
public enum CabRoles
{
    None = 0,
    Ground = 1,
    Local = 2,
}

/// <summary>Who works a position now.</summary>
public enum StaffedBy
{
    Nobody,
    Ai,
    Human,
}

/// <summary>A tower-cab position.</summary>
/// <param name="Id">Its stable id.</param>
/// <param name="Roles">What it works.</param>
/// <param name="By">Who works it.</param>
/// <param name="FieldIds">The fields it answers for, as normalised by the host.</param>
public sealed record PositionPicture(string Id, CabRoles Roles, StaffedBy By, IReadOnlyList<string> FieldIds);
