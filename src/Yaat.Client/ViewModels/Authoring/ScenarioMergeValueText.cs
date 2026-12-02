using System.Text.Json.Nodes;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// How a merge pane shows one side's value: absent, JSON null, a time, a position by name, an ATC position or an
/// initialization trigger as the editor lists it, or the value itself.
/// </summary>
public static class ScenarioMergeValueText
{
    /// <summary>The text of a value the side does not hold.</summary>
    public const string NotSet = "(not set)";

    /// <summary>The text of a JSON null.</summary>
    public const string None = "(none)";

    internal const string AtcSection = "ATC positions";

    private const string TriggerSection = "Initialization triggers";

    private static readonly HashSet<(string Section, string FieldKey)> TimeFields =
    [
        (TriggerSection, "timeOffset"),
        ("Aircraft", "spawnDelay"),
        ("Aircraft", "presetCommands[]/timeOffset"),
        .. GeneratorTimes("Generators"),
        .. GeneratorTimes("VFR arrival generators"),
        .. GeneratorTimes("Overflight generators"),
    ];

    /// <summary>The text one side's value reads as.</summary>
    /// <param name="section">The row's section.</param>
    /// <param name="fieldKey">The row's label path.</param>
    /// <param name="present">Whether the side holds a value at the row's path.</param>
    /// <param name="value">The side's value; null for JSON null or an absent value.</param>
    /// <param name="names">Names the positions.</param>
    /// <returns>The text shown.</returns>
    public static string Format(string section, string fieldKey, bool present, JsonNode? value, ScenarioMergePositionNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (!present)
        {
            return NotSet;
        }

        if (value is null)
        {
            return None;
        }

        if (IsTime(section, fieldKey) && (value is JsonValue time) && time.TryGetValue(out int seconds))
        {
            return ScenarioFieldText.FormatTime(seconds);
        }

        return Named(section, fieldKey, value, names) ?? Plain(value);
    }

    /// <summary>
    /// A list item as the editor lists it: an initialization trigger as its time and command, an ATC position by its name;
    /// null for an item of another list.
    /// </summary>
    /// <param name="section">The item's section.</param>
    /// <param name="item">The item.</param>
    /// <param name="names">Names the positions.</param>
    /// <returns>The text, or null.</returns>
    public static string? ItemText(string section, JsonObject item, ScenarioMergePositionNames names)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(names);
        if (section == TriggerSection)
        {
            int seconds = ((item["timeOffset"] is JsonValue time) && time.TryGetValue(out int offset)) ? offset : 0;
            return $"{ScenarioFieldText.FormatTime(seconds)} {TextOf(item, "command")}".TrimEnd();
        }

        return (section == AtcSection) ? names.Name(TextOf(item, "positionId") ?? "") : null;
    }

    /// <summary>Whether a field holds a time in seconds.</summary>
    /// <param name="section">The row's section.</param>
    /// <param name="fieldKey">The row's label path.</param>
    /// <returns>True for a time field.</returns>
    public static bool IsTime(string section, string fieldKey) => TimeFields.Contains((section, fieldKey));

    // A position field by its name, or a whole trigger or ATC item as the editor lists it; null for anything else.
    private static string? Named(string section, string fieldKey, JsonNode value, ScenarioMergePositionNames names)
    {
        if (fieldKey == "[]")
        {
            return (value is JsonObject item) ? ItemText(section, item, names) : null;
        }

        bool isPosition =
            ScenarioMergeFieldEditors.For(section, fieldKey).Choices
            is ScenarioMergeChoiceSource.Positions
                or ScenarioMergeChoiceSource.OptionalPositions;
        return (isPosition && (value is JsonValue text) && text.TryGetValue(out string? id)) ? names.Name(id) : null;
    }

    private static string Plain(JsonNode value) => ((value is JsonValue text) && text.TryGetValue(out string? words)) ? words : value.ToJsonString();

    private static string? TextOf(JsonObject item, string key) =>
        ((item[key] is JsonValue value) && value.TryGetValue(out string? text)) ? text : null;

    private static (string, string)[] GeneratorTimes(string section) =>
        [(section, "startTimeOffset"), (section, "intervalTime"), (section, "maxTime")];
}

/// <summary>
/// The names the merge window shows for position ids, as the Scenario Editor's pickers label them, from the ARTCC config
/// the window loads: an id the config lacks reads as "{id} (not in the ARTCC config)"; before the config is read, or when
/// it cannot be, every id reads as its bare id; no id reads as "None", as the student position picker shows it.
/// </summary>
public sealed class ScenarioMergePositionNames
{
    private bool _catalogLoaded;

    private Dictionary<string, string> _labels = new(StringComparer.Ordinal);

    /// <summary>The name of a position id.</summary>
    /// <param name="id">The position id.</param>
    /// <returns>Its label, the bare id before the catalog loads, or the id marked as not in the ARTCC config.</returns>
    public string Name(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (id.Length == 0)
        {
            return "None";
        }

        if (!_catalogLoaded)
        {
            return id;
        }

        return _labels.TryGetValue(id, out string? label) ? label : $"{id} (not in the ARTCC config)";
    }

    // Takes the loaded catalog's positions; null (free text) names none, and every id then reads as its bare id.
    internal void Set(IReadOnlyList<ScenarioPickOption>? positions)
    {
        _labels = (positions ?? []).DistinctBy(p => p.Value, StringComparer.Ordinal).ToDictionary(p => p.Value, p => p.Label, StringComparer.Ordinal);
        _catalogLoaded = positions is not null;
    }
}
