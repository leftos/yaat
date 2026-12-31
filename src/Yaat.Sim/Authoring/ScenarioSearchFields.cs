using System.Globalization;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>Reads and writes the <see cref="ScenarioSearchField"/> values of a scenario aircraft.</summary>
public static class ScenarioSearchFields
{
    /// <summary>The skip reason of a flight-plan field on an aircraft that files none.</summary>
    public const string NoFlightPlanText = "The aircraft has no flight plan.";

    /// <summary>The skip reason of an auto-track field on an aircraft that has no auto-track conditions.</summary>
    public const string NoAutoTrackText = "The aircraft has no auto-track conditions.";

    private static readonly Dictionary<ScenarioSearchField, Action<ScenarioAircraft, string>> Setters = new()
    {
        [ScenarioSearchField.Callsign] = (a, v) => a.AircraftId = v,
        [ScenarioSearchField.AircraftType] = (a, v) => a.AircraftType = v,
        [ScenarioSearchField.Transponder] = (a, v) => a.TransponderMode = v,
        [ScenarioSearchField.Difficulty] = (a, v) => a.Difficulty = NullIfEmpty(v),
        [ScenarioSearchField.Airport] = (a, v) => a.AirportId = NullIfEmpty(v),
        [ScenarioSearchField.StartKind] = (a, v) => a.StartingConditions = StartingConditionKinds.Switch(a.StartingConditions, v),
        [ScenarioSearchField.StartDetail] = SetDetail,
        [ScenarioSearchField.NavigationPath] = (a, v) => a.StartingConditions.NavigationPath = NullIfEmpty(v),
        [ScenarioSearchField.FlightPlanDeparture] = (a, v) => a.FlightPlan!.Departure = v,
        [ScenarioSearchField.FlightPlanDestination] = (a, v) => a.FlightPlan!.Destination = v,
        [ScenarioSearchField.FlightPlanAircraftType] = (a, v) => a.FlightPlan!.AircraftType = v,
        [ScenarioSearchField.FlightPlanRoute] = (a, v) => a.FlightPlan!.Route = v,
        [ScenarioSearchField.FlightPlanRules] = (a, v) => a.FlightPlan!.Rules = NullIfEmpty(v),
        [ScenarioSearchField.AutoTrackPosition] = (a, v) => a.AutoTrackConditions!.PositionId = v,
        [ScenarioSearchField.AutoTrackScratchPad] = (a, v) => a.AutoTrackConditions!.ScratchPad = NullIfEmpty(v),
        [ScenarioSearchField.SpawnTime] = (a, v) =>
            a.SpawnDelay = ScenarioTime.Parse(v) ?? throw new ArgumentException($"{v} is not a time.", "value"),
    };

    /// <summary>Reads one field of an aircraft as text.</summary>
    /// <param name="scenario">The aircraft's scenario, read for <see cref="ScenarioSearchField.ScenarioName"/>.</param>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="field">The field.</param>
    /// <returns>The value; null when the aircraft has no such value (no flight plan, no auto-track, a start with no detail).</returns>
    public static string? Get(Scenario scenario, ScenarioAircraft aircraft, ScenarioSearchField field) =>
        field switch
        {
            ScenarioSearchField.Callsign => aircraft.AircraftId,
            ScenarioSearchField.AircraftType => aircraft.AircraftType,
            ScenarioSearchField.Transponder => aircraft.TransponderMode,
            ScenarioSearchField.Difficulty => aircraft.Difficulty,
            ScenarioSearchField.Airport => aircraft.AirportId,
            ScenarioSearchField.StartKind => aircraft.StartingConditions.Type,
            ScenarioSearchField.StartDetail => DetailOf(aircraft.StartingConditions),
            ScenarioSearchField.NavigationPath => aircraft.StartingConditions.NavigationPath,
            ScenarioSearchField.FlightPlanDeparture => aircraft.FlightPlan?.Departure,
            ScenarioSearchField.FlightPlanDestination => aircraft.FlightPlan?.Destination,
            ScenarioSearchField.FlightPlanAircraftType => aircraft.FlightPlan?.AircraftType,
            ScenarioSearchField.FlightPlanRoute => aircraft.FlightPlan?.Route,
            ScenarioSearchField.FlightPlanRules => aircraft.FlightPlan?.Rules,
            ScenarioSearchField.PresetCommands => string.Join('\n', aircraft.PresetCommands.Select(p => p.Command)),
            ScenarioSearchField.AutoTrackPosition => aircraft.AutoTrackConditions?.PositionId,
            ScenarioSearchField.AutoTrackScratchPad => aircraft.AutoTrackConditions?.ScratchPad,
            ScenarioSearchField.SpawnTime => SpawnTimeOf(aircraft.SpawnDelay),
            ScenarioSearchField.ScenarioName => scenario.Name,
            _ => null,
        };

    /// <summary>Why a value cannot be written to a field of this aircraft.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="field">The field written; never <see cref="ScenarioSearchField.PresetCommands"/> or the scenario name.</param>
    /// <param name="value">The value that would be written.</param>
    /// <returns>The reason, or null when the write can be made.</returns>
    public static string? SkipReason(ScenarioAircraft aircraft, ScenarioSearchField field, string value) =>
        field switch
        {
            _ when IsFlightPlanField(field) && (aircraft.FlightPlan is null) => NoFlightPlanText,
            ScenarioSearchField.AutoTrackPosition or ScenarioSearchField.AutoTrackScratchPad when aircraft.AutoTrackConditions is null =>
                NoAutoTrackText,
            ScenarioSearchField.StartDetail when !HasDetail(aircraft.StartingConditions.Type) =>
                $"Start kind {KindLabelOf(aircraft)} has no stand, runway or fix to replace.",
            ScenarioSearchField.SpawnTime when ScenarioTime.Parse(value) is null =>
                $"\"{value}\" is not a time. Enter one like 1:30, 1:02:30 or 130.",
            ScenarioSearchField.StartKind when !StartingConditionKinds.Kinds.Contains(value) =>
                $"\"{value}\" is not a start kind. Use one of {string.Join(", ", StartingConditionKinds.Kinds)}.",
            ScenarioSearchField.NavigationPath when !HasNavigationPath(aircraft.StartingConditions.Type) =>
                $"Start kind {KindLabelOf(aircraft)} has no navigation path.",
            _ => null,
        };

    /// <summary>The name a search field's picker shows.</summary>
    /// <param name="field">The field.</param>
    /// <returns>The label.</returns>
    public static string LabelOf(ScenarioSearchField field) =>
        field switch
        {
            ScenarioSearchField.Callsign => "Callsign",
            ScenarioSearchField.AircraftType => "Aircraft type",
            ScenarioSearchField.Transponder => "Transponder",
            ScenarioSearchField.Difficulty => "Difficulty",
            ScenarioSearchField.Airport => "Airport",
            ScenarioSearchField.StartKind => "Start kind",
            ScenarioSearchField.StartDetail => "Parking, runway or fix",
            ScenarioSearchField.NavigationPath => "Navigation path",
            ScenarioSearchField.FlightPlanDeparture => "Departure",
            ScenarioSearchField.FlightPlanDestination => "Destination",
            ScenarioSearchField.FlightPlanAircraftType => "Filed type",
            ScenarioSearchField.FlightPlanRoute => "Route",
            ScenarioSearchField.FlightPlanRules => "Flight rules",
            ScenarioSearchField.PresetCommands => "Preset commands",
            ScenarioSearchField.AutoTrackPosition => "Auto-track position",
            ScenarioSearchField.AutoTrackScratchPad => "Auto-track scratchpad",
            ScenarioSearchField.SpawnTime => "Spawn delay",
            ScenarioSearchField.ScenarioName => "Scenario name",
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Not a search field."),
        };

    private static string KindLabelOf(ScenarioAircraft aircraft) => StartingConditionKinds.LabelOf(aircraft.StartingConditions.Type);

    /// <summary>Writes a value to a field; the caller has checked <see cref="SkipReason"/> first. An empty value clears a nullable member.</summary>
    /// <param name="aircraft">The aircraft changed in place.</param>
    /// <param name="field">The field; never <see cref="ScenarioSearchField.PresetCommands"/> or the scenario name.</param>
    /// <param name="value">The new value.</param>
    internal static void Set(ScenarioAircraft aircraft, ScenarioSearchField field, string value) => Setters[field](aircraft, value);

    // Spawn times are compared as the seconds they parse to, so 130 and 1:30 are one value; every other field as exact text.
    internal static bool SameValue(ScenarioSearchField field, string old, string next) =>
        ((field == ScenarioSearchField.SpawnTime) && (ScenarioTime.Parse(old) is int seconds))
            ? (ScenarioTime.Parse(next) == seconds)
            : string.Equals(old, next, StringComparison.Ordinal);

    private static string? NullIfEmpty(string value) => (value.Length == 0) ? null : value;

    private static bool HasNavigationPath(string kind) =>
        StartingConditionKinds.Kinds.Contains(kind) && StartingConditionKinds.FieldsOf(kind).Contains("navigationPath");

    private static bool IsFlightPlanField(ScenarioSearchField field) =>
        field
            is ScenarioSearchField.FlightPlanDeparture
                or ScenarioSearchField.FlightPlanDestination
                or ScenarioSearchField.FlightPlanAircraftType
                or ScenarioSearchField.FlightPlanRoute
                or ScenarioSearchField.FlightPlanRules;

    private static bool HasDetail(string kind) =>
        kind
            is StartingConditionKinds.Parking
                or StartingConditionKinds.OnRunway
                or StartingConditionKinds.OnFinal
                or StartingConditionKinds.FixOrFrd;

    private static string? DetailOf(StartingConditions start) =>
        start.Type switch
        {
            StartingConditionKinds.Parking => start.Parking,
            StartingConditionKinds.OnRunway or StartingConditionKinds.OnFinal => start.Runway,
            StartingConditionKinds.FixOrFrd => start.Fix,
            _ => null,
        };

    private static void SetDetail(ScenarioAircraft aircraft, string value)
    {
        StartingConditions start = aircraft.StartingConditions;
        if (start.Type == StartingConditionKinds.Parking)
        {
            start.Parking = NullIfEmpty(value);
        }
        else if (start.Type == StartingConditionKinds.FixOrFrd)
        {
            start.Fix = NullIfEmpty(value);
        }
        else
        {
            start.Runway = NullIfEmpty(value);
        }
    }

    private static string SpawnTimeOf(int seconds) => (seconds >= 0) ? ScenarioTime.Format(seconds) : seconds.ToString(CultureInfo.InvariantCulture);
}
