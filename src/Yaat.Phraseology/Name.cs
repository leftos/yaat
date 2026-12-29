namespace Yaat.Phraseology;

/// <summary>A name no rule spells (an airport, a radio name, an airline), so the host gives both forms.</summary>
/// <param name="Written">As it is written.</param>
/// <param name="Spoken">As it is spoken.</param>
public sealed record Name(string Written, string Spoken);
