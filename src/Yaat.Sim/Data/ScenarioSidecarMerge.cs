using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;

namespace Yaat.Sim.Data;

/// <summary>
/// Applies a scenario sidecar's scenario parts to its scenario JSON, once, at load: a sidecar generator list replaces the
/// JSON's list of the same kind, and the sidecar's <c>liveSession</c>, each IFR generator enabled flag and each aircraft's
/// YAAT-only field win over the JSON's. The merge works on the JSON itself, so every field it does not set survives.
/// </summary>
public static class ScenarioSidecarMerge
{
    internal const string VfrArrivalGeneratorsKey = "vfrArrivalGenerators";
    internal const string OverflightGeneratorsKey = "overflightGenerators";
    internal const string LiveSessionKey = "liveSession";
    internal const string AircraftGeneratorsKey = "aircraftGenerators";
    internal const string AircraftGeneratorsEnabledKey = "aircraftGeneratorsEnabled";
    internal const string AircraftKey = "aircraft";
    internal const string IdKey = "id";
    internal const string EnabledKey = "enabled";

    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioSidecarMerge");

    private static readonly JsonDocumentOptions ParseOptions = new() { CommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// The scenario JSON with the sidecar's scenario parts applied.
    /// </summary>
    /// <param name="scenarioJson">The scenario JSON as authored.</param>
    /// <param name="sidecar">The scenario's sidecar, or null when it has none.</param>
    /// <param name="warnings">Receives one entry per sidecar part the merge skipped: an enabled flag or an aircraft entry
    /// naming an id the scenario lacks, or a scenario JSON that is not an object or does not parse. Each names the sidecar's
    /// <see cref="ScenarioSidecar.SourcePath"/> first when it has one.</param>
    /// <returns>
    /// The merged scenario JSON; <paramref name="scenarioJson"/> itself, unchanged, when there is no sidecar, the sidecar
    /// carries no scenario part, or the JSON cannot take one.
    /// </returns>
    public static string Merge(string scenarioJson, ScenarioSidecar? sidecar, ICollection<string> warnings)
    {
        if ((sidecar is null) || !sidecar.HasScenarioParts)
        {
            return scenarioJson;
        }

        string source = sidecar.SourcePath is { } path ? $"{path}: " : "";
        if (ParseObject(scenarioJson, out string problem) is not { } root)
        {
            Warn(warnings, $"{source}the scenario JSON {problem}; the sidecar's scenario parts were not applied");
            return scenarioJson;
        }

        if (sidecar.VfrArrivalGenerators is { } vfr)
        {
            SetProperty(root, VfrArrivalGeneratorsKey, JsonSerializer.SerializeToNode(vfr));
        }

        if (sidecar.OverflightGenerators is { } overflights)
        {
            SetProperty(root, OverflightGeneratorsKey, JsonSerializer.SerializeToNode(overflights));
        }

        if (sidecar.LiveSession is { } liveSession)
        {
            SetProperty(root, LiveSessionKey, JsonValue.Create(liveSession));
        }

        ApplyEnabledOverlay(root, sidecar.AircraftGeneratorsEnabled, source, warnings);
        ApplyAircraftFields(root, sidecar.Aircraft, source, warnings);
        return root.ToJsonString();
    }

    // The JSON's root object, read as the scenario loader reads it (comments skipped); null with the problem otherwise.
    internal static JsonObject? ParseObject(string json, out string problem)
    {
        problem = "is not an object";
        try
        {
            return JsonNode.Parse(json, documentOptions: ParseOptions) as JsonObject;
        }
        catch (JsonException ex)
        {
            problem = $"could not be parsed ({ex.Message})";
            return null;
        }
    }

    private static void ApplyEnabledOverlay(JsonObject root, IReadOnlyDictionary<string, bool>? overlay, string source, ICollection<string> warnings)
    {
        if (overlay is null)
        {
            return;
        }

        Dictionary<string, JsonObject> generators = IndexById(root, AircraftGeneratorsKey);
        foreach ((string id, bool enabled) in overlay)
        {
            if (generators.TryGetValue(id, out JsonObject? generator))
            {
                SetProperty(generator, EnabledKey, JsonValue.Create(enabled));
            }
            else
            {
                Warn(
                    warnings,
                    $"{source}{AircraftGeneratorsEnabledKey} names generator '{id}', which the scenario does not have; kept in the sidecar"
                );
            }
        }
    }

    private static void ApplyAircraftFields(
        JsonObject root,
        IReadOnlyDictionary<string, ScenarioSidecarAircraft>? fields,
        string source,
        ICollection<string> warnings
    )
    {
        if (fields is null)
        {
            return;
        }

        Dictionary<string, JsonObject> aircraft = IndexById(root, AircraftKey);
        foreach ((string id, ScenarioSidecarAircraft entry) in fields)
        {
            if (!aircraft.TryGetValue(id, out JsonObject? one))
            {
                Warn(warnings, $"{source}aircraft '{id}' is not an aircraft of the scenario; kept in the sidecar");
                continue;
            }

            if (entry.YaatTaxiSeconds is { } seconds)
            {
                SetProperty(one, WorkingCopyExporter.AircraftTaxiSecondsKey, JsonValue.Create(seconds));
            }

            if (entry.YaatRpoNote is { } note)
            {
                SetProperty(one, WorkingCopyExporter.AircraftRpoNoteKey, JsonValue.Create(note));
            }
        }
    }

    // The objects of root's array named key, by their string id; the first of a repeated id wins.
    internal static Dictionary<string, JsonObject> IndexById(JsonObject root, string key)
    {
        var byId = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if ((FindPropertyName(root, key) is not { } name) || (root[name] is not JsonArray items))
        {
            return byId;
        }

        foreach (JsonObject item in items.OfType<JsonObject>())
        {
            if ((FindPropertyName(item, IdKey) is { } idName) && (item[idName] is JsonValue idValue) && idValue.TryGetValue(out string? id))
            {
                byId.TryAdd(id, item);
            }
        }

        return byId;
    }

    // Sets key on target, replacing a property whose name differs from key only by case, as the loader reads names.
    private static void SetProperty(JsonObject target, string key, JsonNode? value)
    {
        if (FindPropertyName(target, key) is { } existing)
        {
            target.Remove(existing);
        }

        target[key] = value;
    }

    internal static string? FindPropertyName(JsonObject target, string key)
    {
        foreach (KeyValuePair<string, JsonNode?> property in target)
        {
            if (string.Equals(property.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return property.Key;
            }
        }

        return null;
    }

    private static void Warn(ICollection<string> warnings, string message)
    {
        warnings.Add(message);
        Log.ScenarioSidecarMerge(message);
    }
}

internal static partial class ScenarioSidecarMergeLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario sidecar merge: {Warning}")]
    internal static partial void ScenarioSidecarMerge(this ILogger logger, string warning);
}
