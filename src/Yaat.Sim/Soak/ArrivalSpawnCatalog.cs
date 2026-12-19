using System.Text.Json;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Soak;

/// <summary>How an arrival entered the scenario.</summary>
/// <param name="Kind">
/// The starting-condition type ("OnFinal", ...), with "+delay" when the aircraft spawns after a delay; "generator" for an
/// aircraft the scenario does not list when it has generators, else "unlisted".
/// </param>
/// <param name="SpawnDelaySeconds">The authored spawn delay, or null when the scenario does not list the aircraft.</param>
internal readonly record struct ArrivalSpawn(string Kind, int? SpawnDelaySeconds);

/// <summary>The scenario's authored aircraft by callsign, for labelling each arrival with how it spawned.</summary>
public sealed class ArrivalSpawnCatalog
{
    /// <summary>The kind of an aircraft the scenario does not list, when the scenario has generators.</summary>
    internal const string GeneratorKind = "generator";

    /// <summary>The kind of an aircraft the scenario does not list, when the scenario has no generators.</summary>
    internal const string UnlistedKind = "unlisted";

    private const string DelaySuffix = "+delay";

    private readonly Dictionary<string, ArrivalSpawn> _byCallsign;

    private ArrivalSpawnCatalog(Dictionary<string, ArrivalSpawn> byCallsign, bool hasGenerators)
    {
        _byCallsign = byCallsign;
        HasGenerators = hasGenerators;
    }

    /// <summary>Gets a value indicating whether the scenario has aircraft generators.</summary>
    private bool HasGenerators { get; }

    /// <summary>Reads the authored aircraft of an ATCTrainer scenario.</summary>
    /// <param name="scenarioJson">The scenario JSON.</param>
    /// <returns>The catalog; the first entry wins when two aircraft share a callsign.</returns>
    /// <exception cref="JsonException">The JSON is not a scenario.</exception>
    public static ArrivalSpawnCatalog FromScenarioJson(string scenarioJson)
    {
        Scenario scenario =
            JsonSerializer.Deserialize<Scenario>(scenarioJson, ScenarioLoader.JsonOptions) ?? throw new JsonException("The scenario JSON is null");
        var byCallsign = new Dictionary<string, ArrivalSpawn>(StringComparer.OrdinalIgnoreCase);
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            string kind = aircraft.SpawnDelay > 0 ? aircraft.StartingConditions.Type + DelaySuffix : aircraft.StartingConditions.Type;
            byCallsign.TryAdd(aircraft.AircraftId, new ArrivalSpawn(kind, aircraft.SpawnDelay));
        }

        return new ArrivalSpawnCatalog(byCallsign, scenario.AircraftGenerators.Count > 0);
    }

    /// <summary>How <paramref name="callsign"/> spawned.</summary>
    /// <param name="callsign">The aircraft's callsign.</param>
    /// <returns>The authored spawn, else a generator or unlisted spawn with no delay.</returns>
    internal ArrivalSpawn Lookup(string callsign) =>
        _byCallsign.TryGetValue(callsign, out ArrivalSpawn spawn) ? spawn : new ArrivalSpawn(HasGenerators ? GeneratorKind : UnlistedKind, null);
}
