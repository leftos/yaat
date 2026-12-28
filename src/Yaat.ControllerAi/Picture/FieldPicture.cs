namespace Yaat.ControllerAi.Picture;

/// <summary>A field with an aircraft on its surface.</summary>
/// <param name="Id">Its id, as normalised by the host.</param>
/// <param name="TowerPosition">
/// The tower by the name a pilot is told, while an AI or a human works it; null while nobody does.
/// </param>
public sealed record FieldPicture(string Id, string? TowerPosition);
