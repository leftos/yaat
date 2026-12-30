namespace Yaat.Sim.Data.Airport.Pathfinding;

/// <summary>
/// A stretch of pavement a route pays <paramref name="CostNm"/> extra for each time it enters it, however much of it it drives.
/// </summary>
/// <param name="Moves">The directed moves <c>(fromId, toId)</c> of the stretch.</param>
/// <param name="CostNm">The cost of one entry, in nm; above 0, so a search's distance heuristic stays admissible.</param>
public sealed record CostedStretch(IReadOnlySet<(int From, int To)> Moves, double CostNm);
