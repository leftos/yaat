using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>One condition row of the Search and replace filter: a field, a comparison, the text and whether it is a regex.</summary>
/// <param name="remove">Removes the row from its filter.</param>
public sealed partial class ScenarioSearchConditionViewModel(Action<ScenarioSearchConditionViewModel> remove) : ObservableObject
{
    private readonly Action<ScenarioSearchConditionViewModel> _remove = remove ?? throw new ArgumentNullException(nameof(remove));

    [ObservableProperty]
    private ScenarioSearchFieldOption _field = ScenarioSearchFieldOption.Of(ScenarioSearchField.FlightPlanRoute);

    [ObservableProperty]
    private ScenarioSearchOperatorOption _operator = ScenarioSearchOperatorOption.Of(ScenarioSearchOperator.Contains);

    [ObservableProperty]
    private string _value = "";

    [ObservableProperty]
    private bool _isRegex;

    /// <summary>Gets the engine's condition for the row as it stands.</summary>
    /// <returns>The condition.</returns>
    public ScenarioSearchCondition ToCondition() => new(Field.Field, Operator.Operator, Value, IsRegex);

    [RelayCommand]
    private void Remove() => _remove(this);
}
