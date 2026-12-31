using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views;

/// <summary>
/// Two-pane manager for favorite sets. The left pane lists every container as a peer — Global,
/// each airport, each scenario, each named set (with a Loaded checkbox) — plus a "Not in any set"
/// view of orphaned favorites. The right pane lists the selected container's favorites with
/// multi-select. A favorite is one entity that can belong to any number of sets: Link to… adds a
/// membership (the same favorite in both), Duplicate to… copies the selection into another set as
/// new independent favorites, Move to… transfers it, Remove takes it out of the selected set only,
/// and Delete destroys it everywhere. Duplicate set… copies a whole set into a new named set, which
/// starts unloaded. All mutations commit straight to <see cref="FavoriteStore"/>; the live
/// bar/panel follow via the store's Changed event.
/// </summary>
public partial class FavoritesEditorWindow : Window
{
    /// <summary>Sentinel container id for the "Not in any set" view; real set ids are 8-hex.</summary>
    private const string OrphansContainerId = "*orphans*";

    private readonly UserPreferences _preferences;
    private readonly FavoriteStore _store;
    private readonly WindowGeometryHelper _geometryHelper;

    private string _selectedContainerId;

    // Parameterless ctor required for Avalonia designer / XamlLoader. Should not be used at runtime.
    public FavoritesEditorWindow()
        : this(new UserPreferences(), new FavoriteStore(FavoriteStore.DefaultRootDir)) { }

    public FavoritesEditorWindow(UserPreferences preferences, FavoriteStore store)
    {
        InitializeComponent();
        _preferences = preferences;
        _store = store;
        _selectedContainerId = store.GlobalSet.Id;
        _geometryHelper = new WindowGeometryHelper(this, preferences, "FavoritesEditor", 760, 480);
        _geometryHelper.Restore();

        WireButton("NewSetButton", OnNewSetClick);
        WireButton("RenameSetButton", OnRenameSetClick);
        WireButton("DeleteSetButton", OnDeleteSetClick);
        WireButton("DuplicateSetButton", OnDuplicateSetClick);
        WireButton("MoveUpButton", OnMoveUpClick);
        WireButton("MoveDownButton", OnMoveDownClick);
        WireButton("LinkToButton", (s, e) => ShowTransferFlyout(s, FavoriteTransferMode.Link));
        WireButton("MoveToButton", (s, e) => ShowTransferFlyout(s, FavoriteTransferMode.Move));
        WireButton("DuplicateToButton", (s, e) => ShowTransferFlyout(s, FavoriteTransferMode.Duplicate));
        WireButton("RemoveFromSetButton", OnRemoveFromSetClick);
        WireButton("DeleteFavoritesButton", OnDeleteFavoritesClick);
        WireButton("CloseButton", (_, _) => Close());

        ListBox? containers = this.FindControl<ListBox>("ContainersList");
        containers?.SelectionChanged += OnContainerSelectionChanged;

        PopulateContainers();
        PopulateFavorites();
    }

    private void WireButton(string name, EventHandler<RoutedEventArgs> handler)
    {
        Button? btn = this.FindControl<Button>(name);
        btn?.Click += handler;
    }

    private void PopulateContainers()
    {
        ListBox? list = this.FindControl<ListBox>("ContainersList");
        if (list is null)
        {
            return;
        }

        var items = new List<ListBoxItem>();
        foreach (FavoriteSet set in _store.OrderedSets)
        {
            items.Add(set.Kind == FavoriteSetKind.Named ? CreateNamedSetRow(set) : CreatePlainRow(set.DisplayName, set.Id));
        }

        items.Add(CreatePlainRow($"Not in any set ({_store.GetOrphanFavorites().Count})", OrphansContainerId));

        list.SelectionChanged -= OnContainerSelectionChanged;
        list.ItemsSource = items;
        ListBoxItem selected =
            items.FirstOrDefault(i => string.Equals(i.Tag as string, _selectedContainerId, StringComparison.OrdinalIgnoreCase)) ?? items[0];
        list.SelectedItem = selected;
        _selectedContainerId = (string)selected.Tag!;
        list.SelectionChanged += OnContainerSelectionChanged;
    }

    private static ListBoxItem CreatePlainRow(string text, string containerId)
    {
        return new ListBoxItem
        {
            Content = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
            Tag = containerId,
        };
    }

    private ListBoxItem CreateNamedSetRow(FavoriteSet set)
    {
        string setId = set.Id;
        var loadedBox = new CheckBox
        {
            IsChecked = _preferences.LoadedFavoriteSetIds.Any(id => string.Equals(id, setId, StringComparison.OrdinalIgnoreCase)),
            Margin = new Avalonia.Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(loadedBox, "Loaded: show this set's favorites in the bar and panel");
        loadedBox.IsCheckedChanged += (_, _) => _preferences.SetFavoriteSetLoaded(setId, loadedBox.IsChecked == true);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(loadedBox);
        row.Children.Add(new TextBlock { Text = set.Name, VerticalAlignment = VerticalAlignment.Center });
        return new ListBoxItem { Content = row, Tag = setId };
    }

    private void OnContainerSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ListBox? list = this.FindControl<ListBox>("ContainersList");
        if (list?.SelectedItem is not ListBoxItem { Tag: string containerId })
        {
            return;
        }

        _selectedContainerId = containerId;
        SetStatus(null);
        PopulateFavorites();
    }

    private bool IsOrphansViewSelected => string.Equals(_selectedContainerId, OrphansContainerId, StringComparison.Ordinal);

    private FavoriteSet? SelectedSet => IsOrphansViewSelected ? null : _store.GetSet(_selectedContainerId);

    private void PopulateFavorites()
    {
        ListBox? list = this.FindControl<ListBox>("FavoritesList");
        if (list is null)
        {
            return;
        }

        list.ItemsSource = GetSelectedContainerFavorites().Select(CreateFavoriteRow).ToList();
    }

    private ListBoxItem CreateFavoriteRow(FavoriteCommand favorite)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (!favorite.IsSpacer)
        {
            row.Children.Add(CreateBarCheckBox(favorite));
        }

        row.Children.Add(new TextBlock { Text = DescribeFavorite(favorite), VerticalAlignment = VerticalAlignment.Center });
        return new ListBoxItem { Content = row };
    }

    private CheckBox CreateBarCheckBox(FavoriteCommand favorite)
    {
        string favoriteId = favorite.Id;
        var barBox = new CheckBox
        {
            Content = "Bar",
            IsChecked = favorite.ShowOnBar,
            Margin = new Avalonia.Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(barBox, "Show this favorite on the favorites bar (the panel always shows it)");
        barBox.IsCheckedChanged += (_, _) => SetFavoriteShowOnBar(favoriteId, barBox.IsChecked == true);
        return barBox;
    }

    /// <summary>Saves a clone with the new flag: the bar redraws only for a new entity instance.</summary>
    private void SetFavoriteShowOnBar(string favoriteId, bool showOnBar)
    {
        if ((_store.GetFavorite(favoriteId) is not { } favorite) || (favorite.ShowOnBar == showOnBar))
        {
            return;
        }

        FavoriteCommand copy = favorite.Clone();
        copy.ShowOnBar = showOnBar;
        _store.SaveFavorite(copy);
    }

    private List<FavoriteCommand> GetSelectedContainerFavorites() =>
        IsOrphansViewSelected ? _store.GetOrphanFavorites() : _store.GetSetFavorites(_selectedContainerId);

    private string DescribeFavorite(FavoriteCommand favorite)
    {
        string description = favorite.IsSpacer
            ? $"(blank) — {MainViewModel.NormalizeFavoriteCategory(favorite.Category)}"
            : $"{favorite.Label} — {MainViewModel.NormalizeFavoriteCategory(favorite.Category)}";

        var others = _store
            .GetMembershipSetIds(favorite.Id)
            .Where(id => !string.Equals(id, _selectedContainerId, StringComparison.OrdinalIgnoreCase))
            .Select(id => _store.GetSet(id)?.DisplayName)
            .Where(name => name is not null)
            .ToList();
        return others.Count == 0 ? description : $"{description} — also in: {string.Join(", ", others)}";
    }

    private List<int> GetSelectedFavoriteIndices()
    {
        ListBox? list = this.FindControl<ListBox>("FavoritesList");
        return list is null ? [] : [.. list.Selection.SelectedIndexes];
    }

    private List<FavoriteCommand> GetSelectedFavorites()
    {
        List<FavoriteCommand> favorites = GetSelectedContainerFavorites();
        return [.. GetSelectedFavoriteIndices().Distinct().Order().Where(i => (i >= 0) && (i < favorites.Count)).Select(i => favorites[i])];
    }

    private void ReselectFavorites(IEnumerable<int> indices)
    {
        ListBox? list = this.FindControl<ListBox>("FavoritesList");
        if (list is null)
        {
            return;
        }

        list.Selection.Clear();
        foreach (int index in indices)
        {
            list.Selection.Select(index);
        }
    }

    private void SetStatus(string? message)
    {
        TextBlock? status = this.FindControl<TextBlock>("StatusText");
        if (status is null)
        {
            return;
        }
        if (string.IsNullOrEmpty(message))
        {
            status.IsVisible = false;
            return;
        }
        status.Text = message;
        status.IsVisible = true;
    }

    private IEnumerable<string> NamedSetNames => _store.OrderedSets.Where(s => s.Kind == FavoriteSetKind.Named).Select(s => s.Name);

    private async void OnNewSetClick(object? sender, RoutedEventArgs e)
    {
        var dlg = new FavoriteSetNameDialog(NamedSetNames, null) { Title = "New Favorite Set" };
        await DialogPresenter.ShowModalAsync(dlg, this);
        if (dlg.SetName is null)
        {
            return;
        }

        FavoriteSet? set = _store.CreateNamedSet(dlg.SetName);
        if (set is null)
        {
            SetStatus($"Could not create set \"{dlg.SetName}\": another set has that name.");
            return;
        }

        _selectedContainerId = set.Id;
        SetStatus(null);
        PopulateContainers();
        PopulateFavorites();
    }

    private async void OnDuplicateSetClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedSet is not { } set)
        {
            SetStatus("Select a set first.");
            return;
        }

        var dlg = new FavoriteSetNameDialog(NamedSetNames, $"Copy of {set.DisplayName}") { Title = "Duplicate Favorite Set" };
        await DialogPresenter.ShowModalAsync(dlg, this);
        if (dlg.SetName is null)
        {
            return;
        }

        FavoriteSet? copy = _store.DuplicateSet(set.Id, dlg.SetName);
        if (copy is null)
        {
            SetStatus($"Could not create set \"{dlg.SetName}\": another set has that name.");
            return;
        }

        _selectedContainerId = copy.Id;
        SetStatus(null);
        PopulateContainers();
        PopulateFavorites();
    }

    private async void OnRenameSetClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedSet is not { Kind: FavoriteSetKind.Named } set)
        {
            SetStatus("Select a named set first — only named sets can be renamed.");
            return;
        }

        IEnumerable<string> others = NamedSetNames.Where(n => !string.Equals(n, set.Name, StringComparison.OrdinalIgnoreCase));
        var dlg = new FavoriteSetNameDialog(others, set.Name) { Title = "Rename Favorite Set" };
        await DialogPresenter.ShowModalAsync(dlg, this);
        if (dlg.SetName is null || string.Equals(dlg.SetName, set.Name, StringComparison.Ordinal))
        {
            return;
        }

        if (!_store.RenameNamedSet(set.Id, dlg.SetName))
        {
            SetStatus($"Could not rename: another set is called \"{dlg.SetName}\".");
            return;
        }

        SetStatus(null);
        PopulateContainers();
    }

    private async void OnDeleteSetClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedSet is not { } set)
        {
            SetStatus("Select a set first.");
            return;
        }

        if (set.Kind == FavoriteSetKind.Global)
        {
            SetStatus("The Global set cannot be deleted.");
            return;
        }

        string answer = await MessageBoxPresenter.ShowCustomAsync(
            this,
            new MessageBoxCustomParams
            {
                ContentTitle = "Delete set?",
                ContentMessage = $"Delete \"{set.DisplayName}\"? Its favorites are kept — any not in another set move to \"Not in any set\".",
                ButtonDefinitions = [new ButtonDefinition { Name = "Delete set" }, new ButtonDefinition { Name = "Cancel", IsCancel = true }],
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
            }
        );
        if (answer != "Delete set")
        {
            return;
        }

        _store.DeleteSet(set.Id);
        _preferences.RemoveFavoriteSet(set.Id);
        _selectedContainerId = _store.GlobalSet.Id;
        SetStatus(null);
        PopulateContainers();
        PopulateFavorites();
    }

    private void OnMoveUpClick(object? sender, RoutedEventArgs e) =>
        ReorderSelection(static (list, indices) => FavoriteSetEditorModel.MoveUp(list, indices));

    private void OnMoveDownClick(object? sender, RoutedEventArgs e) =>
        ReorderSelection(static (list, indices) => FavoriteSetEditorModel.MoveDown(list, indices));

    private void ReorderSelection(Func<List<string>, IReadOnlyCollection<int>, List<int>> reorder)
    {
        if (SelectedSet is not { } set)
        {
            SetStatus("Favorites in \"Not in any set\" have no order — add them to a set first.");
            return;
        }

        List<int> indices = GetSelectedFavoriteIndices();
        if (indices.Count == 0)
        {
            SetStatus("Select one or more favorites first.");
            return;
        }

        var ids = set.FavoriteIds.ToList();
        List<int> moved = reorder(ids, indices);
        _store.ReplaceSetFavorites(set.Id, ids);
        SetStatus(null);
        PopulateFavorites();
        ReselectFavorites(moved);
    }

    private void ShowTransferFlyout(object? sender, FavoriteTransferMode mode)
    {
        if (sender is not Button btn)
        {
            return;
        }

        List<FavoriteCommand> selected = GetSelectedFavorites();
        if (selected.Count == 0)
        {
            SetStatus("Select one or more favorites first.");
            return;
        }

        var flyout = new MenuFlyout();
        foreach (FavoriteSet set in _store.OrderedSets)
        {
            if (string.Equals(set.Id, _selectedContainerId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string targetId = set.Id;
            var item = new MenuItem { Header = set.DisplayName };
            item.Click += (_, _) => TransferSelection(targetId, mode);
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new Separator());
        var newSetItem = new MenuItem { Header = "New set…" };
        newSetItem.Click += async (_, _) => await TransferToNewSetAsync(mode);
        flyout.Items.Add(newSetItem);

        flyout.ShowAt(btn);
    }

    private async Task TransferToNewSetAsync(FavoriteTransferMode mode)
    {
        var dlg = new FavoriteSetNameDialog(NamedSetNames, null) { Title = "New Favorite Set" };
        await DialogPresenter.ShowModalAsync(dlg, this);
        if (dlg.SetName is null)
        {
            return;
        }

        FavoriteSet? set = _store.CreateNamedSet(dlg.SetName);
        if (set is null)
        {
            SetStatus($"Could not create set \"{dlg.SetName}\": another set has that name.");
            return;
        }

        TransferSelection(set.Id, mode);
    }

    /// <summary>Applies the selected favorites to the target set — linked, moved, or copied as new entities.</summary>
    public void TransferSelection(string targetSetId, FavoriteTransferMode mode)
    {
        List<FavoriteCommand> selected = GetSelectedFavorites();
        if (selected.Count == 0)
        {
            return;
        }

        _preferences.ShowGlobalFavoriteSetIfAddedTo(_store.GlobalSet.Id, [targetSetId]);
        if (mode == FavoriteTransferMode.Duplicate)
        {
            _store.DuplicateIntoSet(targetSetId, [.. selected.Select(f => f.Id)]);
        }
        else
        {
            foreach (FavoriteCommand favorite in selected)
            {
                _store.AddToSet(targetSetId, favorite.Id);
                if ((mode == FavoriteTransferMode.Move) && (SelectedSet is { } source))
                {
                    _store.RemoveFromSet(source.Id, favorite.Id);
                }
            }
        }

        SetStatus(null);
        PopulateContainers();
        PopulateFavorites();
    }

    private void OnRemoveFromSetClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedSet is not { } set)
        {
            SetStatus("These favorites are in no set. Use Delete to get rid of them.");
            return;
        }

        List<FavoriteCommand> selected = GetSelectedFavorites();
        if (selected.Count == 0)
        {
            SetStatus("Select one or more favorites first.");
            return;
        }

        foreach (FavoriteCommand favorite in selected)
        {
            _store.RemoveFromSet(set.Id, favorite.Id);
        }

        SetStatus(null);
        PopulateContainers();
        PopulateFavorites();
    }

    private async void OnDeleteFavoritesClick(object? sender, RoutedEventArgs e)
    {
        List<FavoriteCommand> selected = GetSelectedFavorites();
        if (selected.Count == 0)
        {
            SetStatus("Select one or more favorites first.");
            return;
        }

        string answer = await MessageBoxPresenter.ShowCustomAsync(
            this,
            new MessageBoxCustomParams
            {
                ContentTitle = "Delete favorites?",
                ContentMessage = $"Delete {CountText.Of(selected.Count, "favorite", "favorites")} from every set?",
                ButtonDefinitions = [new ButtonDefinition { Name = "Delete favorites" }, new ButtonDefinition { Name = "Cancel", IsCancel = true }],
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
            }
        );
        if (answer != "Delete favorites")
        {
            return;
        }

        foreach (FavoriteCommand favorite in selected)
        {
            _store.DeleteFavorite(favorite.Id);
        }

        SetStatus(null);
        PopulateContainers();
        PopulateFavorites();
    }
}
