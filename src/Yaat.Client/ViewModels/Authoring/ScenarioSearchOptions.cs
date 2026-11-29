using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>A field Search and replace offers in its pickers, with the label it shows.</summary>
/// <param name="Field">The field.</param>
/// <param name="Label">The label the pickers and the preview list show.</param>
public sealed record ScenarioSearchFieldOption(ScenarioSearchField Field, string Label)
{
    /// <summary>Gets every searchable field, in the pickers' order.</summary>
    public static IReadOnlyList<ScenarioSearchFieldOption> All { get; } =
    [
        new(ScenarioSearchField.Callsign, "Callsign"),
        new(ScenarioSearchField.AircraftType, "Aircraft type"),
        new(ScenarioSearchField.Transponder, "Transponder"),
        new(ScenarioSearchField.Difficulty, "Difficulty"),
        new(ScenarioSearchField.Airport, "Airport"),
        new(ScenarioSearchField.StartKind, "Start kind"),
        new(ScenarioSearchField.StartDetail, "Start detail"),
        new(ScenarioSearchField.NavigationPath, "Nav path"),
        new(ScenarioSearchField.FlightPlanDeparture, "Departure"),
        new(ScenarioSearchField.FlightPlanDestination, "Destination"),
        new(ScenarioSearchField.FlightPlanAircraftType, "FP aircraft type"),
        new(ScenarioSearchField.FlightPlanRoute, "Route"),
        new(ScenarioSearchField.FlightPlanRules, "Rules"),
        new(ScenarioSearchField.PresetCommands, "Preset commands"),
        new(ScenarioSearchField.AutoTrackPosition, "Auto-track position"),
        new(ScenarioSearchField.AutoTrackScratchPad, "Auto-track scratchpad"),
        new(ScenarioSearchField.SpawnTime, "Spawn time"),
        new(ScenarioSearchField.ScenarioName, "Scenario name"),
    ];

    /// <summary>Gets every field a replacement can write: all but the scenario name.</summary>
    public static IReadOnlyList<ScenarioSearchFieldOption> Replaceable { get; } = [.. All.Where(o => o.Field != ScenarioSearchField.ScenarioName)];

    /// <summary>Gets the option of a field.</summary>
    /// <param name="field">The field.</param>
    /// <returns>Its option.</returns>
    public static ScenarioSearchFieldOption Of(ScenarioSearchField field) => All.First(o => o.Field == field);

    /// <inheritdoc/>
    public override string ToString() => Label;
}

/// <summary>A comparison Search and replace offers in a condition's picker, with the label it shows.</summary>
/// <param name="Operator">The comparison.</param>
/// <param name="Label">The label the picker shows.</param>
public sealed record ScenarioSearchOperatorOption(ScenarioSearchOperator Operator, string Label)
{
    /// <summary>Gets every comparison, in the picker's order.</summary>
    public static IReadOnlyList<ScenarioSearchOperatorOption> All { get; } =
    [
        new(ScenarioSearchOperator.Contains, "Contains"),
        new(ScenarioSearchOperator.Equals, "Equals"),
        new(ScenarioSearchOperator.StartsWith, "Starts with"),
        new(ScenarioSearchOperator.EndsWith, "Ends with"),
        new(ScenarioSearchOperator.NotContains, "Does not contain"),
        new(ScenarioSearchOperator.NotEquals, "Does not equal"),
        new(ScenarioSearchOperator.IsEmpty, "Is empty"),
        new(ScenarioSearchOperator.IsNotEmpty, "Is not empty"),
    ];

    /// <summary>Gets the option of a comparison.</summary>
    /// <param name="op">The comparison.</param>
    /// <returns>Its option.</returns>
    public static ScenarioSearchOperatorOption Of(ScenarioSearchOperator op) => All.First(o => o.Operator == op);

    /// <inheritdoc/>
    public override string ToString() => Label;
}
