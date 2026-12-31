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
        Option(ScenarioSearchField.Callsign),
        Option(ScenarioSearchField.AircraftType),
        Option(ScenarioSearchField.Transponder),
        Option(ScenarioSearchField.Difficulty),
        Option(ScenarioSearchField.Airport),
        Option(ScenarioSearchField.StartKind),
        Option(ScenarioSearchField.StartDetail),
        Option(ScenarioSearchField.NavigationPath),
        Option(ScenarioSearchField.FlightPlanDeparture),
        Option(ScenarioSearchField.FlightPlanDestination),
        Option(ScenarioSearchField.FlightPlanAircraftType),
        Option(ScenarioSearchField.FlightPlanRoute),
        Option(ScenarioSearchField.FlightPlanRules),
        Option(ScenarioSearchField.PresetCommands),
        Option(ScenarioSearchField.AutoTrackPosition),
        Option(ScenarioSearchField.AutoTrackScratchPad),
        Option(ScenarioSearchField.SpawnTime),
        Option(ScenarioSearchField.ScenarioName),
    ];

    private static ScenarioSearchFieldOption Option(ScenarioSearchField field) => new(field, ScenarioSearchFields.LabelOf(field));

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
