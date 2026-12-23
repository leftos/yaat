using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Data;

/// <summary>The scenario parts a scenario sidecar can carry, which <see cref="ScenarioSidecarSplit"/> moves out of a scenario.</summary>
[Flags]
public enum ScenarioSidecarKinds
{
    /// <summary>No part.</summary>
    None = 0,

    /// <summary>The root <c>vfrArrivalGenerators</c> list.</summary>
    VfrArrivalGenerators = 1,

    /// <summary>The root <c>overflightGenerators</c> list.</summary>
    OverflightGenerators = 2,

    /// <summary>The root <c>liveSession</c> flag.</summary>
    LiveSession = 4,

    /// <summary>The <c>enabled</c> flag of each IFR generator in <c>aircraftGenerators</c>.</summary>
    AircraftGeneratorsEnabled = 8,

    /// <summary>The YAAT-only fields of each scenario aircraft.</summary>
    Aircraft = 16,

    /// <summary>Every part.</summary>
    All = VfrArrivalGenerators | OverflightGenerators | LiveSession | AircraftGeneratorsEnabled | Aircraft,
}

/// <summary>A merged scenario split in two: the working copy without the moved parts, and a sidecar holding them.</summary>
/// <param name="CopyJson">The scenario JSON with the moved parts removed.</param>
/// <param name="Parts">The moved parts; a part not requested, or whose key the scenario lacks, is null.</param>
public sealed record ScenarioSidecarSplitResult(string CopyJson, ScenarioSidecar Parts);

/// <summary>
/// The exact reverse of <see cref="ScenarioSidecarMerge"/> (the generator lists in the typed view the loader reads): moves the requested scenario parts out of a merged scenario JSON into a
/// <see cref="ScenarioSidecar"/>, so that merging the two gives the merged scenario back. A part the merge could not have set
/// (an item that is not an object, has no non-empty string id or shares its id, or a value of the wrong JSON type) stays in the
/// working copy.
/// </summary>
public static class ScenarioSidecarSplit
{
    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioSidecarSplit");

    /// <summary>
    /// Splits a merged scenario JSON into its working copy and the sidecar parts of the requested kinds.
    /// </summary>
    /// <remarks>
    /// The two generator lists round-trip in the typed view, not key for key: each moves as the typed generator configs the
    /// scenario loader reads, so merging the parts back writes every member of each generator, defaults included. The loader
    /// reads the same values either way. Every other part round-trips exactly.
    /// </remarks>
    /// <param name="mergedJson">The scenario JSON as the merge leaves it, sidecar parts included.</param>
    /// <param name="kinds">The kinds of part to move; every other part stays in the working copy untouched.</param>
    /// <param name="warnings">Receives one entry per part left in the working copy because its value has the wrong JSON type
    /// or its key appears under more than one letter case, or because an aircraft field's name is not in the merge's exact
    /// spelling, naming the key and the item's id; and one when the JSON is not an object or does not parse.</param>
    /// <returns>
    /// The working copy and the moved parts. A requested list or flag whose key is absent stays null; a requested enabled-flag
    /// or aircraft part is empty when its array is present but nothing in it moves. The copy is
    /// <paramref name="mergedJson"/> itself when nothing moves.
    /// </returns>
    public static ScenarioSidecarSplitResult Split(string mergedJson, ScenarioSidecarKinds kinds, ICollection<string> warnings)
    {
        if (kinds == ScenarioSidecarKinds.None)
        {
            return new ScenarioSidecarSplitResult(mergedJson, new ScenarioSidecar());
        }

        if (ScenarioSidecarMerge.ParseObject(mergedJson, out string problem) is not { } root)
        {
            Warn(warnings, $"the scenario JSON {problem}; no sidecar part was split out");
            return new ScenarioSidecarSplitResult(mergedJson, new ScenarioSidecar());
        }

        ScenarioSidecar parts = TakeParts(root, kinds, warnings);

        return new ScenarioSidecarSplitResult(MovedAny(parts) ? root.ToJsonString() : mergedJson, parts);
    }

    // The requested parts, each taken out of root.
    private static ScenarioSidecar TakeParts(JsonObject root, ScenarioSidecarKinds kinds, ICollection<string> warnings) =>
        new()
        {
            VfrArrivalGenerators = kinds.HasFlag(ScenarioSidecarKinds.VfrArrivalGenerators)
                ? TakeList<VfrArrivalGeneratorConfig>(root, ScenarioSidecarMerge.VfrArrivalGeneratorsKey, warnings)
                : null,
            OverflightGenerators = kinds.HasFlag(ScenarioSidecarKinds.OverflightGenerators)
                ? TakeList<OverflightGeneratorConfig>(root, ScenarioSidecarMerge.OverflightGeneratorsKey, warnings)
                : null,
            LiveSession = kinds.HasFlag(ScenarioSidecarKinds.LiveSession) ? TakeLiveSession(root, warnings) : null,
            AircraftGeneratorsEnabled = kinds.HasFlag(ScenarioSidecarKinds.AircraftGeneratorsEnabled) ? TakeEnabledFlags(root, warnings) : null,
            Aircraft = kinds.HasFlag(ScenarioSidecarKinds.Aircraft) ? TakeAircraftFields(root, warnings) : null,
        };

    private static bool MovedAny(ScenarioSidecar parts) =>
        (parts.VfrArrivalGenerators is not null)
        || (parts.OverflightGenerators is not null)
        || (parts.LiveSession is not null)
        || (parts.AircraftGeneratorsEnabled is { Count: > 0 })
        || (parts.Aircraft is { Count: > 0 });

    // The root list named key, typed, removed from root; null when absent, or left with a warning when an entry does not read.
    private static List<T>? TakeList<T>(JsonObject root, string key, ICollection<string> warnings)
        where T : class
    {
        if (SingleName(root, key, key, warnings) is not { } name)
        {
            return null;
        }

        if (root[name] is not JsonArray items)
        {
            Warn(warnings, $"{key} is not a list; left in the scenario");
            return null;
        }

        var generators = new List<T>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            if (ReadGenerator<T>(items[i], out string? problem) is not { } generator)
            {
                Warn(warnings, $"{key} entry #{i + 1} could not be read as a generator ({problem}); the list was left in the scenario");
                return null;
            }

            generators.Add(generator);
        }

        root.Remove(name);
        return generators;
    }

    private static T? ReadGenerator<T>(JsonNode? item, out string? problem)
        where T : class
    {
        problem = "not an object";
        if (item is not JsonObject entry)
        {
            return null;
        }

        try
        {
            problem = null;
            return entry.Deserialize<T>(ScenarioLoader.JsonOptions);
        }
        catch (JsonException ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    private static bool? TakeLiveSession(JsonObject root, ICollection<string> warnings)
    {
        string key = ScenarioSidecarMerge.LiveSessionKey;
        if (SingleName(root, key, key, warnings) is not { } name)
        {
            return null;
        }

        if (ReadBool(root[name]) is { } liveSession)
        {
            root.Remove(name);
            return liveSession;
        }

        Warn(warnings, $"{key} is not true or false; left in the scenario");
        return null;
    }

    private static Dictionary<string, bool>? TakeEnabledFlags(JsonObject root, ICollection<string> warnings)
    {
        if (AddressableItems(root, ScenarioSidecarMerge.AircraftGeneratorsKey) is not { } generators)
        {
            return null;
        }

        string key = ScenarioSidecarMerge.EnabledKey;
        var flags = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach ((string id, JsonObject generator) in generators)
        {
            string where = $"{ScenarioSidecarMerge.AircraftGeneratorsKey} '{id}' {key}";
            if (SingleName(generator, key, where, warnings) is not { } name)
            {
                continue;
            }

            if (ReadBool(generator[name]) is { } enabled)
            {
                flags[id] = enabled;
                generator.Remove(name);
            }
            else
            {
                Warn(warnings, $"{where} is not true or false; left in the scenario");
            }
        }

        return flags;
    }

    private static Dictionary<string, ScenarioSidecarAircraft>? TakeAircraftFields(JsonObject root, ICollection<string> warnings)
    {
        if (AddressableItems(root, ScenarioSidecarMerge.AircraftKey) is not { } aircraft)
        {
            return null;
        }

        var fields = new Dictionary<string, ScenarioSidecarAircraft>(StringComparer.Ordinal);
        foreach ((string id, JsonObject one) in aircraft)
        {
            string where = $"{ScenarioSidecarMerge.AircraftKey} '{id}'";
            int? seconds = TakeField(one, WorkingCopyExporter.AircraftTaxiSecondsKey, where, ReadWholeNumber, warnings);
            string? note = TakeField(one, WorkingCopyExporter.AircraftRpoNoteKey, where, ReadString, warnings);
            if ((seconds is not null) || (note is not null))
            {
                fields[id] = new ScenarioSidecarAircraft { YaatTaxiSeconds = seconds, YaatRpoNote = note };
            }
        }

        return fields;
    }

    // The aircraft field named key, read and removed; null when absent. Left with a warning when it does not read, or when
    // its name differs from key in letter case, since the readers of these fields match the name exactly.
    private static T? TakeField<T>(JsonObject target, string key, string where, Func<JsonNode?, T?> read, ICollection<string> warnings)
    {
        if (SingleName(target, key, $"{where} {key}", warnings) is not { } name)
        {
            return default;
        }

        if (!string.Equals(name, key, StringComparison.Ordinal))
        {
            Warn(warnings, $"{where} {name} is not spelled {key}; left in the scenario");
            return default;
        }

        if (read(target[name]) is { } value)
        {
            target.Remove(name);
            return value;
        }

        Warn(warnings, $"{where} {key} has the wrong type; left in the scenario");
        return default;
    }

    // The objects of root's array named key that the merge addresses by a non-empty string id no other item shares; null
    // when root has no such array.
    private static List<KeyValuePair<string, JsonObject>>? AddressableItems(JsonObject root, string key)
    {
        if ((ScenarioSidecarMerge.FindPropertyName(root, key) is not { } name) || (root[name] is not JsonArray items))
        {
            return null;
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonObject item in items.OfType<JsonObject>())
        {
            if (IdOf(item) is { } id)
            {
                counts[id] = counts.GetValueOrDefault(id) + 1;
            }
        }

        return [.. ScenarioSidecarMerge.IndexById(root, key).Where(entry => (entry.Key.Length > 0) && (counts[entry.Key] == 1))];
    }

    private static string? IdOf(JsonObject item) =>
        (ScenarioSidecarMerge.FindPropertyName(item, ScenarioSidecarMerge.IdKey) is { } idName)
        && (item[idName] is JsonValue idValue)
        && idValue.TryGetValue(out string? id)
            ? id
            : null;

    // The one property name matching key in any letter case; null when there is none, or when there are several, which the
    // merge could not have produced, with a warning.
    private static string? SingleName(JsonObject target, string key, string where, ICollection<string> warnings)
    {
        string[] names = [.. target.Select(property => property.Key).Where(name => string.Equals(name, key, StringComparison.OrdinalIgnoreCase))];
        if (names.Length > 1)
        {
            Warn(warnings, $"{where} appears under more than one letter case; left in the scenario");
            return null;
        }

        return names.Length == 1 ? names[0] : null;
    }

    private static bool? ReadBool(JsonNode? node) =>
        (node is JsonValue value) && (value.GetValueKind() is JsonValueKind.True or JsonValueKind.False) ? value.GetValue<bool>() : null;

    private static int? ReadWholeNumber(JsonNode? node) =>
        (node is JsonValue value) && (value.GetValueKind() == JsonValueKind.Number) && value.TryGetValue(out int number) ? number : null;

    private static string? ReadString(JsonNode? node) =>
        (node is JsonValue value) && (value.GetValueKind() == JsonValueKind.String) ? value.GetValue<string>() : null;

    private static void Warn(ICollection<string> warnings, string message)
    {
        warnings.Add(message);
        Log.ScenarioSidecarSplit(message);
    }
}

internal static partial class ScenarioSidecarSplitLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario sidecar split: {Warning}")]
    internal static partial void ScenarioSidecarSplit(this ILogger logger, string warning);
}
