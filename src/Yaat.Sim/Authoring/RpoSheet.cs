using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>
/// One Excel RPO sheet's rows, built from a scenario without any spreadsheet type: the summary row, and the arrival and
/// departure rows the export writes side by side.
///
/// <para>A departure (a parking or on-runway start) is timed by its taxi seconds when it has a whole, positive one, else by
/// its spawn delay; every other aircraft is timed by its spawn delay alone. Both sides are ordered by that time, ties by
/// callsign. A row's time is HHMMSS, hours zero-padded to at least two digits, no separators. A sheet's name is the
/// scenario's with Excel's forbidden characters replaced, cut to 31 characters, and made unique across the workbook,
/// "Summary" reserved.</para>
/// </summary>
public static class RpoSheet
{
    /// <summary>The workbook's summary sheet, whose name a scenario sheet may not take.</summary>
    public const string SummarySheetName = "Summary";

    /// <summary>The most characters an Excel sheet name holds.</summary>
    public const int MaximumSheetNameLength = 31;

    private const string UnnamedScenarioFallback = "Scenario";

    private const int SecondsPerHour = 3600;

    private static readonly char[] ForbiddenSheetNameCharacters = ['\\', '/', '?', '*', '[', ']', ':'];

    private static readonly ILogger Log = SimLog.CreateLogger("RpoSheet");

    /// <summary>Builds one scenario's sheet; only <see cref="SummarySheetName"/> is reserved against its name.</summary>
    /// <param name="scenario">The scenario to lay out; left unchanged.</param>
    /// <returns>The sheet's name, approach, arrival and departure rows and summary row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scenario"/> is null.</exception>
    public static RpoSheetModel Build(Scenario scenario) => BuildAll([scenario])[0];

    /// <summary>Builds one sheet per scenario, in the given order, the names made unique across the workbook.</summary>
    /// <param name="scenarios">The chosen scenarios, in the order the workbook lists them; left unchanged.</param>
    /// <returns>One sheet per scenario, in the same order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scenarios"/> or one of its scenarios is null.</exception>
    public static IReadOnlyList<RpoSheetModel> BuildAll(IReadOnlyList<Scenario> scenarios)
    {
        ArgumentNullException.ThrowIfNull(scenarios);
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase) { SummarySheetName };
        List<RpoSheetModel> sheets = [];
        foreach (Scenario scenario in scenarios)
        {
            ArgumentNullException.ThrowIfNull(scenario);
            sheets.Add(BuildSheet(scenario, UniqueSheetName(scenario.Name, used)));
        }

        return sheets;
    }

    private static RpoSheetModel BuildSheet(Scenario scenario, string sheetName)
    {
        List<ScenarioAircraft> aircraft = scenario.Aircraft ?? [];
        List<RpoAircraftRow> arrivals =
        [
            .. aircraft
                .Where(a => !ScenarioMetrics.IsDeparture(a))
                .OrderBy(a => a.SpawnDelay)
                .ThenBy(a => a.AircraftId, StringComparer.Ordinal)
                .Select(a => RowOf(a, departure: false)),
        ];
        List<RpoAircraftRow> departures =
        [
            .. aircraft
                .Where(ScenarioMetrics.IsDeparture)
                .OrderBy(ScenarioMetrics.DepartureTime)
                .ThenBy(a => a.AircraftId, StringComparer.Ordinal)
                .Select(a => RowOf(a, departure: true)),
        ];
        Log.BuiltRPOSheetArrivalsDepartures(sheetName, arrivals.Count, departures.Count);

        RpoSummaryRow summary = SummaryOf(scenario, arrivals.Count, departures.Count);
        return new RpoSheetModel(sheetName, arrivals, departures, summary);
    }

    private static RpoAircraftRow RowOf(ScenarioAircraft aircraft, bool departure) =>
        new(
            TimeText(departure ? ScenarioMetrics.DepartureTime(aircraft) : aircraft.SpawnDelay),
            aircraft.AircraftId,
            aircraft.AircraftType,
            departure ? DepartureParking(aircraft) : ArrivalParking(aircraft),
            departure ? DepartureRoute(aircraft) : ArrivalRoute(aircraft),
            RpoNoteOf(aircraft),
            aircraft.FlightPlan?.Rules ?? ""
        );

    private static RpoSummaryRow SummaryOf(Scenario scenario, int arrivals, int departures) =>
        new(
            scenario.Name,
            scenario.PrimaryAirportId ?? "",
            scenario.MinimumRating ?? "",
            scenario.AutoDeleteMode ?? "",
            scenario.PrimaryApproach ?? "",
            scenario.StudentPositionId ?? "",
            arrivals,
            departures
        );

    /// <summary>
    /// The HHMMSS text of a second count: hours zero-padded to at least two digits, minutes and seconds to two, with no
    /// separators.
    /// </summary>
    private static string TimeText(int seconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{seconds / SecondsPerHour:D2}{seconds % SecondsPerHour / 60:D2}{seconds % 60:D2}");

    private static string ArrivalParking(ScenarioAircraft aircraft)
    {
        StartingConditions? start = aircraft.StartingConditions;
        return start switch
        {
            { Type: StartingConditionKinds.OnFinal } => start.Runway ?? "",
            { Type: StartingConditionKinds.FixOrFrd } => start.Fix ?? "",
            { Type: StartingConditionKinds.Coordinates, Coordinates: { } coordinates } => CoordinatesText(coordinates),
            null => "",
            _ => start.Parking ?? "",
        };
    }

    private static string DepartureParking(ScenarioAircraft aircraft)
    {
        StartingConditions? start = aircraft.StartingConditions;
        return start switch
        {
            { Type: StartingConditionKinds.Parking } => start.Parking ?? "",
            { Type: StartingConditionKinds.OnRunway } => start.Runway ?? "",
            _ => "",
        };
    }

    private static string CoordinatesText(ScenarioCoordinates coordinates) =>
        string.Create(CultureInfo.InvariantCulture, $"{coordinates.Lat:F4},{coordinates.Lon:F4}");

    private static string ArrivalRoute(ScenarioAircraft aircraft)
    {
        if (aircraft.FlightPlan is not { } flightPlan)
        {
            return "";
        }

        string route = flightPlan.Route?.Trim() ?? "";
        string approach = aircraft.ExpectedApproach?.Trim() ?? "";
        if (approach.Length == 0)
        {
            return (route.Length == 0) ? "" : $"* {route}";
        }

        return (route.Length == 0) ? $"* {approach}" : $"* {route} {approach}";
    }

    private static string DepartureRoute(ScenarioAircraft aircraft)
    {
        string route = aircraft.FlightPlan?.Route?.Trim() ?? "";
        return (route.Length == 0) ? "" : $"{route} *";
    }

    /// <summary>The aircraft's RPO note from its YAAT-only extension data, or empty when it has none.</summary>
    internal static string RpoNoteOf(ScenarioAircraft aircraft) =>
        (aircraft.ExtensionData?.TryGetValue(WorkingCopyExporter.AircraftRpoNoteKey, out JsonElement value) == true)
        && (value.ValueKind == JsonValueKind.String)
            ? (value.GetString() ?? "")
            : "";

    private static string UniqueSheetName(string name, HashSet<string> used)
    {
        string baseName = TrimEdgeApostrophes(Truncate(SanitizeSheetName(name), MaximumSheetNameLength));
        if (used.Add(baseName))
        {
            return baseName;
        }

        for (int copy = 2; copy <= used.Count + 2; copy++)
        {
            string suffix = string.Create(CultureInfo.InvariantCulture, $" ({copy})");
            string candidate = Truncate(baseName, MaximumSheetNameLength - suffix.Length) + suffix;
            if (used.Add(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"No sheet name could be made unique for '{baseName}'.");
    }

    private static string SanitizeSheetName(string name)
    {
        string trimmed = name.Trim();
        return (trimmed.Length == 0)
            ? UnnamedScenarioFallback
            : string.Concat(trimmed.Select(c => ForbiddenSheetNameCharacters.Contains(c) ? '_' : c));
    }

    /// <summary>Replaces an apostrophe Excel refuses at either end of a sheet name, which the cut can create.</summary>
    private static string TrimEdgeApostrophes(string name)
    {
        if (name.Length == 0)
        {
            return name;
        }

        char[] characters = [.. name];
        if (characters[0] == '\'')
        {
            characters[0] = '_';
        }

        if (characters[^1] == '\'')
        {
            characters[^1] = '_';
        }

        return new string(characters);
    }

    private static string Truncate(string text, int length) => (text.Length > length) ? text[..length] : text;
}

/// <summary>One scenario's row on the workbook's summary sheet.</summary>
/// <param name="Scenario">The scenario's own name.</param>
/// <param name="Airport">The scenario's primary airport, or blank.</param>
/// <param name="MinimumRating">The minimum rating, or blank.</param>
/// <param name="AutoDelete">The auto-delete mode, or blank.</param>
/// <param name="PrimaryApproach">The primary approach, or blank.</param>
/// <param name="StudentPosition">The student position, or blank.</param>
/// <param name="ArrivalCount">The scenario sheet's arrival rows.</param>
/// <param name="DepartureCount">The scenario sheet's departure rows.</param>
public sealed record RpoSummaryRow(
    string Scenario,
    string Airport,
    string MinimumRating,
    string AutoDelete,
    string PrimaryApproach,
    string StudentPosition,
    int ArrivalCount,
    int DepartureCount
);

/// <summary>One aircraft row of a scenario's sheet.</summary>
/// <param name="Time">The time the row sorts by, as HHMMSS with hours zero-padded to at least two digits.</param>
/// <param name="Callsign">The aircraft's callsign.</param>
/// <param name="AircraftType">The aircraft's type code.</param>
/// <param name="Parking">The parking text the start kind gives, or blank.</param>
/// <param name="Route">The route pattern text, or blank.</param>
/// <param name="Notes">The aircraft's RPO note, or blank.</param>
/// <param name="FlightRules">The flight plan's rules, by which the callsign is coloured.</param>
public sealed record RpoAircraftRow(
    string Time,
    string Callsign,
    string AircraftType,
    string Parking,
    string Route,
    string Notes,
    string FlightRules
);

/// <summary>One scenario's sheet: its name among the workbook's sheets and its rows.</summary>
/// <param name="Name">The sheet's name, made unique and cut to Excel's limit.</param>
/// <param name="Arrivals">The arrival rows, by time then callsign.</param>
/// <param name="Departures">The departure rows, by time then callsign.</param>
/// <param name="Summary">The scenario's row on the summary sheet.</param>
public sealed record RpoSheetModel(
    string Name,
    IReadOnlyList<RpoAircraftRow> Arrivals,
    IReadOnlyList<RpoAircraftRow> Departures,
    RpoSummaryRow Summary
);

internal static partial class RpoSheetLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Built RPO sheet '{SheetName}': {Arrivals} arrivals, {Departures} departures")]
    internal static partial void BuiltRPOSheetArrivalsDepartures(this ILogger logger, string sheetName, int arrivals, int departures);
}
