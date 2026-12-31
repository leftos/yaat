using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Authoring;

/// <summary>How a field differs from the left scenario to the right one.</summary>
public enum DiffKind
{
    /// <summary>Both sides hold the field, with different values.</summary>
    Changed,

    /// <summary>Only the right side holds the field or list item.</summary>
    Added,

    /// <summary>Only the left side holds the field or list item.</summary>
    Removed,
}

/// <summary>One field or list item that differs between two scenarios.</summary>
/// <param name="Path">
/// The JSON Pointer of the field. A list matched by id numbers its items left first, then the items only the right holds;
/// the order of the ids both sides hold is one entry at <c>&lt;list path&gt;#order</c>.
/// </param>
/// <param name="Section">The editor tab the field sits on (<c>General</c>, <c>Aircraft</c>) or its General-tab list section.</param>
/// <param name="Label">The editor's label for the field; a field the editor does not show is labelled by its JSON name.</param>
/// <param name="ItemKey">The top-level list item's id, or <c>#&lt;index&gt;</c> when it has none; null outside a list.</param>
/// <param name="Kind">How it differs.</param>
public sealed record ScenarioDiffEntry(string Path, string Section, string Label, string? ItemKey, DiffKind Kind);

/// <summary>
/// Compares two scenario JSON texts field by field on the raw JSON, so fields the model does not know are compared too. List
/// items match by id where every item on both sides carries one, else by position; a list of plain values is one field. A
/// list matched by id whose items both sides hold in a different order is one entry at the list's <c>#order</c> path.
/// </summary>
public static class ScenarioDiff
{
    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioDiff");

    /// <summary>
    /// Lists every field and list item that differs from <paramref name="leftJson"/> to <paramref name="rightJson"/>; a pure
    /// reorder of a list matched by id is one <see cref="DiffKind.Changed"/> entry at its <c>#order</c> path.
    /// </summary>
    /// <param name="leftJson">The older scenario JSON.</param>
    /// <param name="rightJson">The newer scenario JSON.</param>
    /// <returns>The differences in document order, the left side's order first.</returns>
    /// <exception cref="System.Text.Json.JsonException">Either text is malformed or not a JSON object.</exception>
    public static IReadOnlyList<ScenarioDiffEntry> Compare(string leftJson, string rightJson)
    {
        ArgumentNullException.ThrowIfNull(leftJson);
        ArgumentNullException.ThrowIfNull(rightJson);
        var tree = new MergeTree(null, MergeTree.ParseRoot(leftJson), MergeTree.ParseRoot(rightJson));
        List<ScenarioDiffEntry> entries = [.. tree.Rows.Select(Entry)];
        Log.ScenarioDiffDifferences(entries.Count);

        return entries;
    }

    private static ScenarioDiffEntry Entry(PlannedRow planned)
    {
        DiffKind kind =
            !planned.Mine.Present ? DiffKind.Added
            : !planned.Theirs.Present ? DiffKind.Removed
            : DiffKind.Changed;
        MergeRow row = planned.Row;
        return new ScenarioDiffEntry(row.Path, row.Section, row.Label, row.ItemKey, kind);
    }
}

/// <summary>The editor's tab or section for each top-level scenario key, and its label for each field.</summary>
internal static class ScenarioFieldLabels
{
    public const string General = ScenarioSections.General;

    private static readonly Dictionary<string, (string Section, string Noun)> Lists = ScenarioSections
        .Entries.Where(entry => entry.Key is not null)
        .ToDictionary(entry => entry.Key!, entry => (entry.Section, entry.Noun!), StringComparer.Ordinal);

    private static readonly Dictionary<string, Dictionary<string, string>> Fields = new(StringComparer.Ordinal)
    {
        [General] = GeneralFields(),
        ["Aircraft"] = AircraftFields(),
        ["ATC positions"] = Map(
            ("artccId", "Position's ARTCC"),
            ("facilityId", "Position's facility"),
            ("positionId", "Position"),
            ("autoConnect", "Auto-connect"),
            ("autoTrackAirportIds", "Auto-track airports")
        ),
        ["Initialization triggers"] = Map(("timeOffset", "Time"), ("command", "Command")),
        [ScenarioSections.ArrivalGenerators] = GeneratorFields(("intervalDistance", "Spacing (nm)"), ("randomizeWeightCategory", "Randomize weight")),
        [ScenarioSections.VfrArrivalGenerators] = GeneratorFields(
            ("bearingFrom", "Bearing from (°M)"),
            ("bearingTo", "Bearing to (°M)"),
            ("directTo", "Direct to"),
            ("initialVsFpm", "Initial VS (fpm)"),
            ("descendToAltitude", "Descend to (ft)")
        ),
        [ScenarioSections.OverflightGenerators] = GeneratorFields(
            ("fromBearingFrom", "Entry bearing from (°M)"),
            ("fromBearingTo", "Entry bearing to (°M)"),
            ("toBearingFrom", "Exit bearing from (°M)"),
            ("toBearingTo", "Exit bearing to (°M)"),
            ("snapHemisphericAltitude", "Snap to hemispheric altitude"),
            ("exitDistance", "Exit distance (nm)")
        ),
        ["Strip bays"] = Map(("facilityId", "Facility"), ("bayId", "Bay"), ("rack", "Rack"), ("aircraftIds", "Aircraft")),
    };

    /// <summary>The tab or General-tab section a top-level key's value sits on.</summary>
    public static string SectionOf(string rootKey) => ScenarioSections.SectionOf(rootKey);

    /// <summary>
    /// The label of a field: <paramref name="labelPath"/> is its member names below the section's list item (below the root on
    /// the General tab), each list level marked <c>[]</c>; empty is the section's list itself, <c>[]</c> one of its items.
    /// </summary>
    public static string Label(string section, string labelPath)
    {
        if (labelPath.Length == 0)
        {
            return section;
        }

        if (labelPath == "[]")
        {
            return Lists.Values.First(list => list.Section == section).Noun;
        }

        if (Fields.TryGetValue(section, out Dictionary<string, string>? fields) && fields.TryGetValue(labelPath, out string? label))
        {
            return label;
        }

        string last = labelPath[(labelPath.LastIndexOf('/') + 1)..];
        return last.EndsWith("[]", StringComparison.Ordinal) ? last[..^2] : last;
    }

    /// <summary>The label of a field the table lists.</summary>
    /// <exception cref="KeyNotFoundException">The table has no such section, or no such field on it.</exception>
    public static string KnownLabel(string section, string labelPath) =>
        (Fields.TryGetValue(section, out Dictionary<string, string>? fields) && fields.TryGetValue(labelPath, out string? label))
            ? label
            : throw new KeyNotFoundException($"The scenario editor has no label for the field '{labelPath}' of the section '{section}'.");

    private static Dictionary<string, string> Map(params (string Path, string Label)[] entries) =>
        entries.ToDictionary(e => e.Path, e => e.Label, StringComparer.Ordinal);

    private static Dictionary<string, string> GeneralFields() =>
        Map(
            ("id", "Id"),
            ("name", "Name"),
            ("artccId", "ARTCC"),
            ("minimumRating", "Minimum rating"),
            ("studentPositionId", "Student position"),
            ("autoDeleteMode", "Auto-delete"),
            ("primaryAirportId", "Primary airport"),
            ("primaryApproach", "Primary approach")
        );

    private static Dictionary<string, string> AircraftFields() =>
        Map(
            ("aircraftId", "Callsign"),
            ("aircraftType", "Type"),
            ("transponderMode", "Transponder"),
            ("spawnDelay", "Spawn delay"),
            (WorkingCopyExporter.AircraftTaxiSecondsKey, "Taxi time (seconds)"),
            ("airportId", "Airport"),
            ("expectedApproach", "Approach"),
            ("difficulty", "Difficulty"),
            ("onAltitudeProfile", "On altitude profile"),
            (WorkingCopyExporter.AircraftRpoNoteKey, "RPO note"),
            ("startingConditions", "Starting conditions"),
            ("startingConditions/type", "Start kind"),
            ("startingConditions/parking", "Parking"),
            ("startingConditions/runway", "Runway"),
            ("startingConditions/fix", "Fix or FRD"),
            ("startingConditions/coordinates", "Coordinates"),
            ("startingConditions/coordinates/lat", "Latitude"),
            ("startingConditions/coordinates/lon", "Longitude"),
            ("startingConditions/altitude", "Altitude (ft)"),
            ("startingConditions/speed", "Speed (kt)"),
            ("startingConditions/heading", "Heading (deg)"),
            ("startingConditions/navigationPath", "Navigation path"),
            ("startingConditions/distanceFromRunway", "Distance from runway (nm)"),
            ("flightplan", "Flight plan"),
            ("flightplan/rules", "Flight rules"),
            ("flightplan/departure", "Departure"),
            ("flightplan/destination", "Destination"),
            ("flightplan/cruiseAltitude", "Cruise altitude (ft)"),
            ("flightplan/cruiseSpeed", "Cruise speed (kt)"),
            ("flightplan/route", "Route"),
            ("flightplan/remarks", "Remarks"),
            ("flightplan/aircraftType", "Filed type"),
            ("presetCommands", "Preset commands"),
            ("presetCommands[]", "Preset command"),
            ("presetCommands[]/command", "Preset command"),
            ("presetCommands[]/timeOffset", "Preset time"),
            ("autoTrackConditions", "Auto-track"),
            ("autoTrackConditions/positionId", "Position"),
            ("autoTrackConditions/handoffDelay", "Handoff delay (seconds)"),
            ("autoTrackConditions/scratchPad", "Scratchpad"),
            ("autoTrackConditions/interimAltitude", "Interim altitude"),
            ("autoTrackConditions/clearedAltitude", "Cleared altitude")
        );

    // The columns every generator row shares, then the kind's own fields.
    private static Dictionary<string, string> GeneratorFields(params (string Path, string Label)[] own)
    {
        (string, string)[] shared =
        [
            ("runway", "Runway"),
            ("engineType", "Engine"),
            ("weightCategory", "Weight"),
            ("initialDistance", "Initial distance (nm)"),
            ("maxDistance", "Max distance (nm)"),
            ("altitudeMin", "Min altitude (ft)"),
            ("altitudeMax", "Max altitude (ft)"),
            ("startTimeOffset", "Start"),
            ("intervalTime", "Every"),
            ("randomizeInterval", "Randomize interval"),
            ("maxTime", "Stop"),
            ("enabled", "Enabled"),
            ("autoTrackConfiguration", "Auto-track"),
            ("autoTrackConfiguration/positionId", "Auto-track position"),
            ("autoTrackConfiguration/handoffDelay", "Auto-track handoff delay (seconds)"),
            ("autoTrackConfiguration/scratchPad", "Auto-track scratchpad"),
            ("autoTrackConfiguration/interimAltitude", "Auto-track interim altitude"),
            ("autoTrackConfiguration/clearedAltitude", "Auto-track cleared altitude"),
        ];
        return Map([.. shared, .. own]);
    }
}

internal static partial class ScenarioDiffLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Scenario diff: {Entries} differences")]
    internal static partial void ScenarioDiffDifferences(this ILogger logger, int entries);
}
