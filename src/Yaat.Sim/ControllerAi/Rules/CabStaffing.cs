using Yaat.Sim.Data;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Whether a Local position is worked at an airport — by an active AI position, by a human on a catalog Local position, or by
/// somebody in a room whose host says a person works an unstaffed tower (<see cref="IAiStaffing.PersonWorksUnstaffedTower"/>).
/// When nobody works it the cab is combined: Ground works the runway itself and there is no tower to transfer to.
/// </summary>
public static class CabStaffing
{
    public static bool LocalIsStaffed(AiRuleScope scope, string? airport)
    {
        if (string.IsNullOrWhiteSpace(airport))
        {
            return false;
        }

        if (ActivePosition(scope, ControlRole.Local, airport) is not null)
        {
            return true;
        }

        IReadOnlyList<AiPositionConfig> catalog = LocalCatalog(scope, airport);
        return (scope.Tick.Staffing.PersonWorksUnstaffedTower && (catalog.Count > 0)) || catalog.Any(p => scope.Tick.Staffing.IsHumanHeld(p));
    }

    /// <summary>
    /// Whether a person works the airport's tower: its Local is staffed (<see cref="LocalIsStaffed"/>) and no AI Local position covers it.
    /// </summary>
    public static bool PersonWorksTower(AiRuleScope scope, string? airport) =>
        !string.IsNullOrWhiteSpace(airport) && ActivePosition(scope, ControlRole.Local, airport) is null && LocalIsStaffed(scope, airport);

    /// <summary>
    /// Whether the scope's position is the one AI position that watches the airport's departure queues: its AI Local, else, with none,
    /// its AI Ground.
    /// </summary>
    public static bool WatchesDepartureQueues(AiRuleScope scope, string? airport) =>
        !string.IsNullOrWhiteSpace(airport)
        && (ActivePosition(scope, ControlRole.Local, airport) ?? ActivePosition(scope, ControlRole.Ground, airport)) is { } watcher
        && string.Equals(watcher.PositionId, scope.Position.PositionId, StringComparison.Ordinal);

    /// <summary>
    /// The Local position a pilot at the airport is told to contact, by callsign: the catalog's first, while somebody works one.
    /// Null while nobody does (a combined cab, §2-1-17.a) and at a field with no tower cab.
    /// </summary>
    public static string? TowerCallsign(AiRuleScope scope, string airport)
    {
        bool towered = (scope.Tick.Scenario.ArtccConfig is { } config) && AiPositionResolver.IsTowered(config, airport);
        return (towered && LocalIsStaffed(scope, airport) && (LocalCatalog(scope, airport) is [var local, ..])) ? local.Callsign : null;
    }

    /// <summary>The catalog's Local positions covering the airport, in the resolver's order; empty without an ARTCC config.</summary>
    public static IReadOnlyList<AiPositionConfig> LocalCatalog(AiRuleScope scope, string airport)
    {
        if (scope.Tick.Scenario.ArtccConfig is not { } config)
        {
            return [];
        }

        IReadOnlyDictionary<string, ControlRole> overrides =
            scope.Tick.Scenario.ControllerAi?.RoleOverrides ?? new Dictionary<string, ControlRole>(StringComparer.Ordinal);
        return [.. AiPositionResolver.Catalog(config, airport, overrides).Where(p => (p.Role == ControlRole.Local) && Covers(p, airport))];
    }

    private static AiPositionConfig? ActivePosition(AiRuleScope scope, ControlRole role, string airport) =>
        scope.Tick.Staffing.ActivePositions.FirstOrDefault(p => (p.Role == role) && Covers(p, airport));

    private static bool Covers(AiPositionConfig position, string airport) =>
        position.AirportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, airport));
}
