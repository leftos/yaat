using System.Collections.Concurrent;
using System.Text.Json;

namespace Yaat.Sim.Tests.Helpers;

/// <summary>
/// The aircraft types really seen at each stand of an airport, from the committed AeroAPI stand-types tables under
/// <c>TestData/StandTypes/</c>. Push tests stage neighbouring stands with the type that really parks there.
/// </summary>
internal static class RealStandTypes
{
    private const string StandTypesDir = "TestData/StandTypes";

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<(string Type, int Count)>>> Cache = new(
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>The table's types for <paramref name="stand"/>, most common first, or empty when unknown.</summary>
    internal static IReadOnlyList<(string Type, int Count)> For(string airport, string stand)
    {
        IReadOnlyDictionary<string, IReadOnlyList<(string Type, int Count)>> table = Load(airport);
        return table.TryGetValue(stand, out IReadOnlyList<(string Type, int Count)>? types) ? types : [];
    }

    /// <summary>The most common type for <paramref name="stand"/>, or null when the table has none.</summary>
    internal static string? MostCommon(string airport, string stand)
    {
        IReadOnlyList<(string Type, int Count)> types = For(airport, stand);
        return types.Count > 0 ? types[0].Type : null;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<(string Type, int Count)>> Load(string airport) => Cache.GetOrAdd(airport, ReadTable);

    private static IReadOnlyDictionary<string, IReadOnlyList<(string Type, int Count)>> ReadTable(string airport)
    {
        string path = Path.Combine(StandTypesDir, $"{airport.ToUpperInvariant()}.json");
        if (!File.Exists(path))
        {
            string message =
                $"No stand-types table at {path}. Refresh it with 'pwsh tools/run-aeroapi-stand-types.ps1 pull ...' "
                + "then 'pwsh tools/run-aeroapi-stand-types.ps1 table ...'.";
            throw new FileNotFoundException(message, path);
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Dictionary<string, IReadOnlyList<(string Type, int Count)>> table = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty gate in document.RootElement.GetProperty("gates").EnumerateObject())
        {
            List<(string Type, int Count)> types = [.. gate.Value.EnumerateObject().Select(p => (p.Name, p.Value.GetInt32()))];
            table[gate.Name] = types;
        }

        return table;
    }
}
