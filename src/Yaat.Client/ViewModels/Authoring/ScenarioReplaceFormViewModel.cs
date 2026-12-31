using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Search and replace window's replace block: Find → Replace with pairs, applied in order, and the fields every pair
/// replaces in. It is the one seam the preview reads its replacements from: each pair over each ticked field, pair by
/// pair, so a later pair works on what the earlier ones left (A→B then B→C replaces A with C).
/// </summary>
public sealed partial class ScenarioReplaceFormViewModel : ObservableObject
{
    /// <summary>The fields ticked when the window opens: Route and Navigation path.</summary>
    public static readonly IReadOnlyList<ScenarioSearchField> DefaultFields =
    [
        ScenarioSearchField.FlightPlanRoute,
        ScenarioSearchField.NavigationPath,
    ];

    /// <summary>Creates the block with one empty pair and the default fields ticked.</summary>
    public ScenarioReplaceFormViewModel()
    {
        Fields = [.. ScenarioSearchFieldOption.Replaceable.Select(o => new ScenarioReplaceFieldChoice(o, DefaultFields.Contains(o.Field)))];
        foreach (ScenarioReplaceFieldChoice choice in Fields)
        {
            choice.PropertyChanged += (_, _) => OnPropertyChanged(nameof(FieldsText));
        }

        AddPair();
    }

    /// <summary>Gets the Find → Replace with pairs, in the order they apply.</summary>
    public ObservableCollection<ScenarioReplacePairViewModel> Pairs { get; } = [];

    /// <summary>Gets one tick per field a replacement can write.</summary>
    public IReadOnlyList<ScenarioReplaceFieldChoice> Fields { get; }

    /// <summary>Gets the Fields box's text: the ticked fields' labels, or "None" with none ticked.</summary>
    public string FieldsText
    {
        get
        {
            string[] ticked = [.. Fields.Where(f => f.IsChecked).Select(f => f.Option.Label)];
            return (ticked.Length == 0) ? "None" : string.Join(", ", ticked);
        }
    }

    /// <summary>Ticks exactly the given fields.</summary>
    /// <param name="fields">The fields to tick.</param>
    public void SelectFields(params ScenarioSearchField[] fields)
    {
        foreach (ScenarioReplaceFieldChoice choice in Fields)
        {
            choice.IsChecked = fields.Contains(choice.Option.Field);
        }
    }

    /// <summary>
    /// Gets the replacements in the order they apply: for each pair with something to find, a partial, plain-text replace
    /// of its find text in each ticked field.
    /// </summary>
    /// <returns>The replacements; empty when no pair has a find text or no field is ticked.</returns>
    public IReadOnlyList<ScenarioReplaceSpec> Specs() =>
        [
            .. Pairs
                .Where(p => p.Find.Length > 0)
                .SelectMany(p =>
                    Fields
                        .Where(f => f.IsChecked)
                        .Select(f => new ScenarioReplaceSpec(f.Option.Field, ScenarioReplaceMode.Replace, p.ReplaceWith, p.Find, true, false))
                ),
        ];

    [RelayCommand]
    private void AddPair() => Pairs.Add(new ScenarioReplacePairViewModel(p => Pairs.Remove(p)));
}

/// <summary>One Find → Replace with pair of the replace block.</summary>
/// <param name="remove">Removes the pair from its block.</param>
public sealed partial class ScenarioReplacePairViewModel(Action<ScenarioReplacePairViewModel> remove) : ObservableObject
{
    private readonly Action<ScenarioReplacePairViewModel> _remove = remove ?? throw new ArgumentNullException(nameof(remove));

    [ObservableProperty]
    private string _find = "";

    [ObservableProperty]
    private string _replaceWith = "";

    [RelayCommand]
    private void Remove() => _remove(this);
}

/// <summary>One field's tick in the replace block's Fields box.</summary>
/// <param name="option">The field.</param>
/// <param name="isChecked">Whether it starts ticked.</param>
public sealed partial class ScenarioReplaceFieldChoice(ScenarioSearchFieldOption option, bool isChecked) : ObservableObject
{
    [ObservableProperty]
    private bool _isChecked = isChecked;

    /// <summary>Gets the field.</summary>
    public ScenarioSearchFieldOption Option { get; } = option;
}
