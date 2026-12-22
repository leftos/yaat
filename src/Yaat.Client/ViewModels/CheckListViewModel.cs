using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.ViewModels;

/// <summary>
/// ERAM's Check List view (CHECK LISTS &gt; POS CHECK or EMERG CHECK, <c>.view check pos|emerg</c>): the items of the list the Scope
/// shows (<see cref="ScopeViewModel.CheckList"/>), from the facility data (<see cref="ScopeMapSource.EramPositionReliefChecklist"/>,
/// <see cref="ScopeMapSource.EramEmergencyChecklist"/>), in their order, each padded to the longest, under the title POS CHECK
/// or EMERG CHECK. A press on an item toggles its highlight. As CRC's, the highlights survive closing and reopening the same
/// list and are cleared when the view shows another list; they are also cleared when the lists load again or are cleared, and
/// never saved. An empty list, or no facility data, leaves the view its header alone.
/// </summary>
public sealed partial class CheckListViewModel(ScopeViewModel scope)
    : ScopeDockViewModel(scope, ScopeToolbarButtons.ViewCheckName, TitleOf(EramCheckList.Pos))
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    private IReadOnlyList<CheckListRow> _rows = [];

    /// <summary>What <see cref="Rows"/> were built from; rows built from the same list of the same load keep their highlights.</summary>
    private BuiltFrom? _built;

    /// <summary>Whether the list has any item; the card shows its body only then.</summary>
    public bool HasRows => Rows.Count > 0;

    private ScopeMapSource Maps => Scope.Main.ScopeMaps;

    /// <summary>The view's title while it shows <paramref name="list"/>, as CRC's.</summary>
    public static string TitleOf(EramCheckList list) => (list == EramCheckList.Emerg) ? "EMERG CHECK" : "POS CHECK";

    internal override void StartReading()
    {
        Maps.Loaded += OnListsReloaded;
        Maps.Cleared += OnListsReloaded;
        Scope.PropertyChanged += OnScopePropertyChanged;
        Rebuild();
    }

    // The rows and their highlights stay, so the same list reopens as it was left.
    internal override void StopReading()
    {
        Maps.Loaded -= OnListsReloaded;
        Maps.Cleared -= OnListsReloaded;
        Scope.PropertyChanged -= OnScopePropertyChanged;
    }

    private void OnListsReloaded(object? sender, EventArgs e)
    {
        _built = null;
        Rebuild();
    }

    private void OnScopePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScopeViewModel.CheckList))
        {
            Rebuild();
        }
    }

    /// <summary>Titles the view for the Scope's list and builds its rows, unhighlighted, unless they were built from it already.</summary>
    private void Rebuild()
    {
        EramCheckList list = Scope.CheckList;
        IReadOnlyList<string> items = (list == EramCheckList.Emerg) ? Maps.EramEmergencyChecklist : Maps.EramPositionReliefChecklist;
        Title = TitleOf(list);
        BuiltFrom from = new(list, Maps.Generation, items);
        if (from == _built)
        {
            return;
        }

        _built = from;
        int width = (items.Count == 0) ? 0 : items.Max(item => item.Length);
        Rows = [.. items.Select(item => new CheckListRow(item.PadRight(width)))];
    }

    /// <summary>A list the rows were built from: which list, the map source's load generation, and the item list itself.</summary>
    private sealed record BuiltFrom(EramCheckList List, int Generation, IReadOnlyList<string> Items);
}

/// <summary>One item of the Check List view: its text, padded to the list's longest, and whether it is highlighted.</summary>
public sealed partial class CheckListRow(string text) : ObservableObject
{
    /// <summary>The item's text, padded with spaces to the list's longest item.</summary>
    public string Text { get; } = text;

    /// <summary>Whether the item is highlighted (gray), as a press toggles it.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Toggles the highlight, as a left or middle press on the item does.</summary>
    public void Toggle() => IsSelected = !IsSelected;
}
