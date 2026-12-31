using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MsBox.Avalonia.Windows;
using Xunit;
using Yaat.Client.Automation;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Smoke coverage for the Favorites Editor window: the container pane lists every set as a peer
/// (Global first, plus the "Not in any set" view), selecting a set shows its favorites, the
/// Loaded checkbox drives the loaded-set id list, and loading a set feeds its favorites into
/// DisplayFavorites.
/// </summary>
public class FavoritesEditorWindowTests
{
    private static FavoriteStore NewStore() => new(Path.Combine(Path.GetTempPath(), "yaat-editor-tests", Guid.NewGuid().ToString("N")));

    private static List<ListBoxItem> FavoriteRows(FavoritesEditorWindow editor)
    {
        ListBox? favorites = editor.FindControl<ListBox>("FavoritesList");
        Assert.NotNull(favorites);
        return [.. Assert.IsType<IEnumerable<ListBoxItem>>(favorites.ItemsSource, exactMatch: false)];
    }

    private static string RowText(ListBoxItem row) => string.Join(" ", ((StackPanel)row.Content!).Children.OfType<TextBlock>().Select(t => t.Text));

    private static CheckBox? RowBarCheckBox(ListBoxItem row) => ((StackPanel)row.Content!).Children.OfType<CheckBox>().SingleOrDefault();

    private static bool BarShowsFavorite(FavoritesBarView bar, string label) =>
        bar.GetVisualDescendants().OfType<Button>().Any(b => (b.Tag is FavoriteDisplayEntry entry) && (entry.Favorite.Label == label));

    [AvaloniaFact]
    public void Editor_ListsContainers_AndShowsSelectedSetFavorites()
    {
        var prefs = new UserPreferences();
        FavoriteStore store = NewStore();
        FavoriteSet set = store.CreateNamedSet("FSE-Smoke")!;
        var favorite = new FavoriteCommand { Label = "SmokeFav", CommandText = "FH 090" };
        store.SaveFavorite(favorite);
        store.AddToSet(set.Id, favorite.Id);

        var editor = new FavoritesEditorWindow(prefs, store);
        editor.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            ListBox? containers = editor.FindControl<ListBox>("ContainersList");
            Assert.NotNull(containers);
            var items = Assert.IsType<IEnumerable<ListBoxItem>>(containers.ItemsSource, exactMatch: false).ToList();

            // Global is always the first container; the named set and the orphans view are present.
            Assert.Equal(store.GlobalSet.Id, items[0].Tag as string);
            ListBoxItem setRow = items.Single(i => string.Equals(i.Tag as string, set.Id, StringComparison.Ordinal));
            Assert.Contains(items, i => (i.Tag as string) == "*orphans*");

            containers.SelectedItem = setRow;
            Dispatcher.UIThread.RunJobs();

            ListBox? favorites = editor.FindControl<ListBox>("FavoritesList");
            Assert.NotNull(favorites);
            ListBoxItem row = Assert.Single(FavoriteRows(editor));
            Assert.Contains("SmokeFav", RowText(row));
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Editor_LoadedCheckbox_TogglesLoadedSetIdList()
    {
        var prefs = new UserPreferences();
        FavoriteStore store = NewStore();
        FavoriteSet set = store.CreateNamedSet("FSE-Toggle")!;

        var editor = new FavoritesEditorWindow(prefs, store);
        editor.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            ListBox? containers = editor.FindControl<ListBox>("ContainersList");
            Assert.NotNull(containers);
            var items = Assert.IsType<IEnumerable<ListBoxItem>>(containers.ItemsSource, exactMatch: false).ToList();
            ListBoxItem setRow = items.Single(i => string.Equals(i.Tag as string, set.Id, StringComparison.Ordinal));
            CheckBox checkbox = ((StackPanel)setRow.Content!).Children.OfType<CheckBox>().Single();

            checkbox.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(set.Id, prefs.LoadedFavoriteSetIds);

            checkbox.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(set.Id, prefs.LoadedFavoriteSetIds);
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
            prefs.SetFavoriteSetLoaded(set.Id, false);
        }
    }

    [AvaloniaFact]
    public void LoadingSet_FeedsDisplayFavorites_AndUnloadingRemovesThem()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        FavoriteSet set = vm.FavoriteStore.CreateNamedSet("FSE-Display")!;
        var favorite = new FavoriteCommand { Label = "FromSet", CommandText = "FH 180" };
        vm.FavoriteStore.SaveFavorite(favorite);
        vm.FavoriteStore.AddToSet(set.Id, favorite.Id);

        try
        {
            Assert.DoesNotContain(vm.DisplayFavorites, e => e.Favorite.Label == "FromSet");

            vm.SetFavoriteSetLoaded(set.Id, true);
            Assert.Contains(vm.DisplayFavorites, e => e.Favorite.Label == "FromSet");

            vm.SetFavoriteSetLoaded(set.Id, false);
            Assert.DoesNotContain(vm.DisplayFavorites, e => e.Favorite.Label == "FromSet");
        }
        finally
        {
            vm.FavoriteStore.DeleteFavorite(favorite.Id);
            vm.FavoriteStore.DeleteSet(set.Id);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTheory]
    [InlineData("Delete set", false)]
    [InlineData("Cancel", true)]
    public void DeleteSet_Asks_AndOnlyTheDeleteVerbDeletes(string answer, bool setKept)
    {
        FavoriteStore store = NewStore();
        FavoriteSet set = store.CreateNamedSet("FSE-Ask")!;
        var editor = new FavoritesEditorWindow(new UserPreferences(), store);
        editor.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            ListBox containers = editor.FindControl<ListBox>("ContainersList")!;
            containers.SelectedItem = containers.ItemsSource!.Cast<ListBoxItem>().Single(i => (i.Tag as string) == set.Id);
            Dispatcher.UIThread.RunJobs();

            Answer(editor, "DeleteSetButton", answer);

            Assert.Equal(setKept, store.GetSet(set.Id) is not null);
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTheory]
    [InlineData("Delete favorites", false)]
    [InlineData("Cancel", true)]
    public void DeleteFavorites_Asks_InTheSingular_AndOnlyTheDeleteVerbDeletes(string answer, bool kept)
    {
        FavoriteStore store = NewStore();
        var favorite = new FavoriteCommand { Label = "Doomed", CommandText = "FH 090" };
        store.SaveFavorite(favorite);
        store.AddToSet(store.GlobalSet.Id, favorite.Id);
        var editor = new FavoritesEditorWindow(new UserPreferences(), store);
        editor.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            ListBox favorites = editor.FindControl<ListBox>("FavoritesList")!;
            favorites.SelectedItems!.Add(FavoriteRows(editor).Single());
            Dispatcher.UIThread.RunJobs();

            Answer(editor, "DeleteFavoritesButton", answer);

            Assert.Equal(kept, store.GetFavorite(favorite.Id) is not null);
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // Clicks the editor's button, then the answer with that name in the box it opens.
    private static void Answer(Window editor, string buttonName, string answer)
    {
        AutomationMode.IsEnabled = true;
        try
        {
            editor.FindControl<Button>(buttonName)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            MsBoxWindow box = Assert.IsType<MsBoxWindow>(Assert.Single(editor.OwnedWindows));
            box.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Button button = box.GetVisualDescendants()
                .OfType<Button>()
                .Single(b => b.IsEffectivelyVisible && string.Equals(b.Content as string, answer, StringComparison.Ordinal));
            Point center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), box)!.Value;
            box.MouseDown(center, MouseButton.Left);
            box.MouseUp(center, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            AutomationMode.IsEnabled = false;
        }
    }

    [AvaloniaFact]
    public void Editor_SetAndSelectionButtons_ReadLinkDuplicateAndMove()
    {
        var prefs = new UserPreferences();
        FavoriteStore store = NewStore();
        var editor = new FavoritesEditorWindow(prefs, store);
        editor.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            Assert.EndsWith("…", editor.FindControl<Button>("LinkToButton")!.Content as string);
            Assert.EndsWith("…", editor.FindControl<Button>("DuplicateToButton")!.Content as string);
            Assert.EndsWith("…", editor.FindControl<Button>("MoveToButton")!.Content as string);
            Assert.EndsWith("…", editor.FindControl<Button>("DuplicateSetButton")!.Content as string);
            Assert.Null(editor.FindControl<Button>("AddToButton"));
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTheory]
    [InlineData(FavoriteTransferMode.Duplicate)]
    [InlineData(FavoriteTransferMode.Link)]
    public void TransferSelection_IntoGlobalWhileItIsOff_TurnsGlobalOn(FavoriteTransferMode mode)
    {
        var prefs = new UserPreferences();
        FavoriteStore store = NewStore();
        FavoriteSet setA = store.CreateNamedSet("A")!;
        FavoriteSet setB = store.CreateNamedSet("B")!;
        FavoriteCommand favorite = new() { Label = "One", CommandText = "FH 090" };
        store.SaveFavorite(favorite);
        store.AddToSet(setA.Id, favorite.Id);
        prefs.SetShowGlobalFavoriteSet(false);

        var editor = new FavoritesEditorWindow(prefs, store);
        editor.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            SelectContainer(editor, setA.Id);
            editor.FindControl<ListBox>("FavoritesList")!.SelectAll();
            Dispatcher.UIThread.RunJobs();

            editor.TransferSelection(setB.Id, mode);
            Assert.False(prefs.ShowGlobalFavoriteSet);

            // A transfer rebuilds the lists, so select the favorite again before the next one.
            SelectContainer(editor, setA.Id);
            editor.FindControl<ListBox>("FavoritesList")!.SelectAll();
            Dispatcher.UIThread.RunJobs();
            editor.TransferSelection(store.GlobalSet.Id, mode);
            Assert.True(prefs.ShowGlobalFavoriteSet);
            Assert.Single(store.GetSetFavorites(store.GlobalSet.Id));
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void TransferSelection_Duplicate_AddsIndependentCopiesToTheTarget()
    {
        var prefs = new UserPreferences();
        FavoriteStore store = NewStore();
        FavoriteSet setA = store.CreateNamedSet("A")!;
        FavoriteSet setB = store.CreateNamedSet("B")!;
        FavoriteCommand f1 = new() { Label = "One", CommandText = "FH 090" };
        FavoriteCommand f2 = new() { Label = "Two", CommandText = "FH 180" };
        foreach (FavoriteCommand favorite in new[] { f1, f2 })
        {
            store.SaveFavorite(favorite);
            store.AddToSet(setA.Id, favorite.Id);
        }

        var editor = new FavoritesEditorWindow(prefs, store);
        editor.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            SelectContainer(editor, setA.Id);
            editor.FindControl<ListBox>("FavoritesList")!.SelectAll();
            Dispatcher.UIThread.RunJobs();

            editor.TransferSelection(setB.Id, FavoriteTransferMode.Duplicate);

            Assert.Equal(["One", "Two"], store.GetSetFavorites(setB.Id).Select(f => f.Label));
            Assert.DoesNotContain(store.GetSet(setB.Id)!.FavoriteIds, id => (id == f1.Id) || (id == f2.Id));
            Assert.Equal([f1.Id, f2.Id], store.GetSet(setA.Id)!.FavoriteIds);
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void TransferSelection_Link_SharesTheSameFavorite()
    {
        var prefs = new UserPreferences();
        FavoriteStore store = NewStore();
        FavoriteSet setA = store.CreateNamedSet("A")!;
        FavoriteSet setB = store.CreateNamedSet("B")!;
        FavoriteCommand f1 = new() { Label = "One", CommandText = "FH 090" };
        FavoriteCommand f2 = new() { Label = "Two", CommandText = "FH 180" };
        foreach (FavoriteCommand favorite in new[] { f1, f2 })
        {
            store.SaveFavorite(favorite);
            store.AddToSet(setA.Id, favorite.Id);
        }

        var editor = new FavoritesEditorWindow(prefs, store);
        editor.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            SelectContainer(editor, setA.Id);
            editor.FindControl<ListBox>("FavoritesList")!.SelectAll();
            Dispatcher.UIThread.RunJobs();

            editor.TransferSelection(setB.Id, FavoriteTransferMode.Link);

            Assert.Equal([f1.Id, f2.Id], store.GetSet(setB.Id)!.FavoriteIds);
            Assert.Equal([f1.Id, f2.Id], store.GetSet(setA.Id)!.FavoriteIds);
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void SelectContainer(FavoritesEditorWindow editor, string containerId)
    {
        ListBox containers = editor.FindControl<ListBox>("ContainersList")!;
        var items = Assert.IsType<IEnumerable<ListBoxItem>>(containers.ItemsSource, exactMatch: false).ToList();
        containers.SelectedItem = items.Single(i => string.Equals(i.Tag as string, containerId, StringComparison.Ordinal));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Editor_BarCheckbox_ShowsFlag_TogglesItAndTheBarUpdates()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        string globalId = vm.FavoriteStore.GlobalSet.Id;
        var favorite = new FavoriteCommand
        {
            Label = "FSE-BarToggle",
            CommandText = "FH 090",
            ShowOnBar = false,
        };
        vm.AddFavorite(favorite, [globalId]);
        var bar = new FavoritesBarView();
        var window = new Window
        {
            Width = 800,
            Height = 300,
            Content = bar,
            DataContext = vm,
        };
        var editor = new FavoritesEditorWindow(vm.Preferences, vm.FavoriteStore);
        window.ShowAndRunLayout();
        editor.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.False(BarShowsFavorite(bar, "FSE-BarToggle"));
            ListBoxItem row = Assert.Single(FavoriteRows(editor));
            CheckBox barBox = Assert.IsType<CheckBox>(RowBarCheckBox(row));
            Assert.Equal("Bar", barBox.Content as string);
            Assert.False(barBox.IsChecked);

            barBox.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.True(vm.FavoriteStore.GetFavorite(favorite.Id)!.ShowOnBar);
            Assert.NotSame(favorite, vm.FavoriteStore.GetFavorite(favorite.Id));
            Assert.True(BarShowsFavorite(bar, "FSE-BarToggle"));

            barBox.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.False(vm.FavoriteStore.GetFavorite(favorite.Id)!.ShowOnBar);
            Assert.False(BarShowsFavorite(bar, "FSE-BarToggle"));
        }
        finally
        {
            editor.Close();
            window.Close();
            Dispatcher.UIThread.RunJobs();
            vm.DeleteFavorite(favorite.Id);
        }
    }
}
