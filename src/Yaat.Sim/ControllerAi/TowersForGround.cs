using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi;

/// <summary>The tower AI Ground sends its departures to at one airport.</summary>
/// <param name="AirportId">The airport.</param>
/// <param name="Callsign">The tower position a pilot is told to contact.</param>
/// <param name="IsPlayedByAi">Whether the AI plays it, rather than a person.</param>
public sealed record TowerForGround(string AirportId, string Callsign, bool IsPlayedByAi);

/// <summary>
/// The towers the AI-staffed Ground positions can send departures to, as
/// <see cref="CabStaffing.TowerCallsign(SimScenarioState, IAiStaffing, string)"/> names them. Worked out from the staffing alone each
/// time it is published (<see cref="SimScenarioState.PublishAiStaffing"/>), so a run without brains knows them too; never snapshotted.
/// </summary>
public sealed class TowersForGround
{
    private readonly IReadOnlyList<TowerForGround> _towers;

    private TowersForGround(IReadOnlyList<TowerForGround> towers) => _towers = towers;

    /// <summary>Nobody works a tower, or no Ground position is AI-staffed.</summary>
    public static TowersForGround None { get; } = new([]);

    /// <summary>The towers of the airports an active AI Ground position works.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="staffing">Who is staffed, refreshed.</param>
    /// <returns>The towers; airports nobody works a tower at are left out.</returns>
    public static TowersForGround From(SimScenarioState scenario, IAiStaffing staffing)
    {
        var towers = new List<TowerForGround>();
        IEnumerable<string> airports = staffing
            .ActivePositions.Where(position => position.Role == ControlRole.Ground)
            .SelectMany(position => position.AirportIds)
            .Where(id => !string.IsNullOrWhiteSpace(id));
        foreach (string airport in airports.Distinct(StringComparer.Ordinal))
        {
            if (CabStaffing.TowerCallsign(scenario, staffing, airport) is { } callsign)
            {
                towers.Add(new TowerForGround(airport, callsign, CabStaffing.LocalIsPlayed(staffing, airport)));
            }
        }

        return new TowersForGround(towers);
    }

    /// <summary>The tower AI Ground sends a departure at the airport to.</summary>
    /// <param name="airport">The airport, given as FAA or ICAO id; null for none known.</param>
    /// <returns>Null where nobody works one or no AI Ground works the airport.</returns>
    public TowerForGround? At(string? airport) =>
        string.IsNullOrWhiteSpace(airport) ? null : _towers.FirstOrDefault(tower => NavigationDatabase.AirportIdsMatch(tower.AirportId, airport));
}
