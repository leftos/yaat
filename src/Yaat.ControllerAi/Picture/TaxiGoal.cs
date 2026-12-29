namespace Yaat.ControllerAi.Picture;

/// <summary>Where a taxi goes: a runway end or a stand, exactly one of them. A search asked for neither or both refuses it.</summary>
/// <param name="RunwayEnd">The runway end, as normalised by the host; null for a stand.</param>
/// <param name="Stand">The stand's name; null for a runway end.</param>
public readonly record struct TaxiGoal(string? RunwayEnd, string? Stand);
