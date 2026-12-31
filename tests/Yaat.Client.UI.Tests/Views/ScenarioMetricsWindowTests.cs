using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views;
using Yaat.Client.Views.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Scenario Metrics window from the Scenario Editor's Tools menu: the item needs an open copy, opens one modeless
/// window owned by the editor that a second click brings forward, shows the summary and the eleven cards, follows an
/// aircraft edit, its Categories dialog hides a card even after an edit, it releases the metrics as it closes and is
/// disposed, it closes with the copy and the editor, and the Settings window leaves the interval and hidden cards alone.
/// </summary>
public class ScenarioMetricsWindowTests
{
    private const string Zoa = "ZOA";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GB";
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";

    [AvaloniaFact]
    public async Task MenuItem_DisabledWithNoCopy()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            MenuItem item = window.FindControl<MenuItem>("MetricsMenuItem")!;
            Assert.Equal("Scenario metrics…", item.Header);
            Assert.False(item.IsEnabled);

            await OpenOakAsync(window);

            Assert.True(item.IsEnabled);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task OpensOnce_SecondClickActivatesTheSameWindow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            MenuItem item = window.FindControl<MenuItem>("MetricsMenuItem")!;

            Click(item);
            ScenarioMetricsWindow metrics = Assert.Single(MetricsOf(window));
            Assert.True(metrics.IsVisible);

            Click(item);

            Assert.Same(metrics, Assert.Single(MetricsOf(window)));
        }
        finally
        {
            CloseMetrics(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ShowsTheCards_AndUpdatesOnAnAircraftEdit()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("MetricsMenuItem")!);
            ScenarioMetricsWindow metrics = Assert.Single(MetricsOf(window));
            ScenarioMetricsViewModel viewModel = Assert.IsType<ScenarioMetricsViewModel>(metrics.DataContext);
            ItemsControl cards = metrics.FindControl<ItemsControl>("CardList")!;
            int total = viewModel.Result.Summary.Total;
            Assert.Equal(11, cards.ItemCount);
            Assert.StartsWith($"Total: {total} ", metrics.FindControl<TextBlock>("SummaryText")!.Text, StringComparison.Ordinal);

            window.Editor.Aircraft!.AddAircraftCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.Equal(total + 1, viewModel.Result.Summary.Total);
            Assert.StartsWith($"Total: {total + 1} ", metrics.FindControl<TextBlock>("SummaryText")!.Text, StringComparison.Ordinal);
        }
        finally
        {
            CloseMetrics(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task CategoriesDialog_HidesACard()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("MetricsMenuItem")!);
            ScenarioMetricsWindow metrics = Assert.Single(MetricsOf(window));
            ScenarioMetricsViewModel viewModel = Assert.IsType<ScenarioMetricsViewModel>(metrics.DataContext);
            ItemsControl cards = metrics.FindControl<ItemsControl>("CardList")!;
            int before = cards.ItemCount;

            Click(metrics.FindControl<Button>("CategoriesButton")!);
            Window dialog = metrics.OwnedWindows.Single(w => w.Title == "Metric categories");
            CheckBox shown = dialog.GetVisualDescendants().OfType<CheckBox>().Single(box => (box.Content as string) == "Aircraft type");
            Assert.True(shown.IsChecked);
            shown.IsChecked = false;
            MainWindowHost.Pump();
            Click(dialog.GetVisualDescendants().OfType<Button>().Single(button => (button.Content as string) == "Close"));

            Assert.Equal(before - 1, cards.ItemCount);
            Assert.DoesNotContain(viewModel.VisibleCards, card => card.Title == "Aircraft type");
        }
        finally
        {
            CloseMetrics(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task CategoriesDialog_StillHidesACard_AfterAnEdit()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("MetricsMenuItem")!);
            ScenarioMetricsWindow metrics = Assert.Single(MetricsOf(window));
            ScenarioMetricsViewModel viewModel = Assert.IsType<ScenarioMetricsViewModel>(metrics.DataContext);
            Click(metrics.FindControl<Button>("CategoriesButton")!);
            Window dialog = metrics.OwnedWindows.Single(w => w.Title == "Metric categories");
            CheckBox shown = dialog.GetVisualDescendants().OfType<CheckBox>().Single(box => (box.Content as string) == "Aircraft type");

            window.Editor.Aircraft!.AddAircraftCommand.Execute(null);
            MainWindowHost.Pump();
            shown.IsChecked = false;
            MainWindowHost.Pump();
            Click(dialog.GetVisualDescendants().OfType<Button>().Single(button => (button.Content as string) == "Close"));

            Assert.DoesNotContain(viewModel.VisibleCards, card => card.Title == "Aircraft type");
            Assert.Equal(10, metrics.FindControl<ItemsControl>("CardList")!.ItemCount);
        }
        finally
        {
            CloseMetrics(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheMetricsWindow_DisposesItsVm()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Assert.True(window.Editor.Session!.Edit("Retype an aircraft", scenario => scenario.Aircraft[0].AircraftType = "ZZZZ"));
            Click(window.FindControl<MenuItem>("MetricsMenuItem")!);
            ScenarioMetricsWindow metrics = Assert.Single(MetricsOf(window));
            ScenarioMetricsViewModel viewModel = Assert.IsType<ScenarioMetricsViewModel>(metrics.DataContext);
            Assert.Equal(1, CountOf(viewModel, "Aircraft type", "ZZZZ"));

            metrics.Close();
            MainWindowHost.Pump();
            Assert.True(window.Editor.Session!.Undo());

            Assert.Equal(1, CountOf(viewModel, "Aircraft type", "ZZZZ"));
        }
        finally
        {
            CloseMetrics(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheCopy_ReleasesTheMetrics()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("MetricsMenuItem")!);
            ScenarioMetricsWindow metrics = Assert.Single(MetricsOf(window));
            ScenarioMetricsViewModel released = Assert.IsType<ScenarioMetricsViewModel>(metrics.DataContext);

            metrics.Close();
            MainWindowHost.Pump();
            int total = released.Result.Summary.Total;
            window.Editor.Aircraft!.AddAircraftCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.Equal(total, released.Result.Summary.Total);

            Click(window.FindControl<MenuItem>("MetricsMenuItem")!);
            ScenarioMetricsWindow reopened = Assert.Single(MetricsOf(window));
            ScenarioMetricsViewModel current = Assert.IsType<ScenarioMetricsViewModel>(reopened.DataContext);
            Assert.NotSame(released, current);
            Assert.Equal(total + 1, current.Result.Summary.Total);
        }
        finally
        {
            CloseMetrics(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosesWithTheCopy()
    {
        LocalScenarioStore store = OakStore();
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("MetricsMenuItem")!);
            Assert.Single(MetricsOf(window));

            ScenarioBrowserViewModel browser = window.Browser;
            browser.SelectedLocalRow = browser.LocalRows.Single(row => row.Id == CopyId);
            await browser.OpenCommand.ExecuteAsync(null);
            await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();

            Assert.Empty(MetricsOf(window));
        }
        finally
        {
            CloseMetrics(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheEditor_ClosesTheMetricsWindow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        bool closed = false;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("MetricsMenuItem")!);
            ScenarioMetricsWindow metrics = Assert.Single(MetricsOf(window));

            CloseNow(window);
            closed = true;
            MainWindowHost.Pump();

            Assert.DoesNotContain(metrics, OpenWindows.All);
        }
        finally
        {
            if (!closed)
            {
                CloseMetrics(window);
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Settings_DoesNotRevertAnIntervalTheWindowChanged()
    {
        // One instance, as the app shares: the metrics window writes the preference the Settings window opened over.
        var preferences = new UserPreferences();
        preferences.SetScenarioMetricsIntervalMinutes(5);
        var settings = new SettingsViewModel(preferences);
        Assert.Equal(5, settings.ScenarioMetricsIntervalMinutes);

        preferences.SetScenarioMetricsIntervalMinutes(10);
        settings.ApplyCommand.Execute(null);

        Assert.Equal(10, preferences.ScenarioMetricsIntervalMinutes);
        Assert.Equal(10, new UserPreferences().ScenarioMetricsIntervalMinutes);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ResetHiddenCards_AppliesOnApply_NotOnCancel()
    {
        new UserPreferences().SetScenarioMetricsHiddenCards(["Aircraft Type"]);
        var settings = new SettingsViewModel();

        settings.ResetHiddenMetricCardsCommand.Execute(null);

        Assert.Contains("Aircraft Type", new UserPreferences().ScenarioMetricsHiddenCards);

        settings.ApplyCommand.Execute(null);

        Assert.Empty(new UserPreferences().ScenarioMetricsHiddenCards);
    }

    private static int CountOf(ScenarioMetricsViewModel viewModel, string title, string label) =>
        viewModel.Result.CountCards.Single(card => card.Title == title).Entries.SingleOrDefault(entry => entry.Label == label)?.Count ?? 0;

    private static ScenarioMetricsWindow[] MetricsOf(ScenarioEditorWindow window) =>
        [.. OpenWindows.All.OfType<ScenarioMetricsWindow>().Where(w => ReferenceEquals(w.Owner, window))];

    private static void CloseMetrics(ScenarioEditorWindow window)
    {
        foreach (ScenarioMetricsWindow metrics in MetricsOf(window))
        {
            metrics.Close();
        }

        MainWindowHost.Pump();
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        MainWindowHost.Pump();
    }

    // A code-built button's Click handler runs from the raised event, which is how the dialog's own buttons are wired.
    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MainWindowHost.Pump();
    }

    private static async Task ShowAsync(ScenarioEditorWindow window)
    {
        window.Show();
        MainWindowHost.Pump();
        await window.BrowserReady.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    private static async Task OpenOakAsync(ScenarioEditorWindow window)
    {
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(row => row.Id == OakId);
        await browser.OpenCommand.ExecuteAsync(null);
        await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await window.Editor.General!.PickersLoaded.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    // Closes without the unsaved-changes question, which would show a real dialog and hold the window open.
    private static void CloseNow(ScenarioEditorWindow window)
    {
        window.CanCloseNow = () => Task.FromResult(true);
        window.Close();
    }

    private static LocalScenarioStore OakStore()
    {
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        store.CreateLocalScenario(Zoa, File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json")), OakId);
        return store;
    }

    private static ScenarioEditorWindow NewEditorWindow(LocalScenarioStore store, IScenarioBrowserPrompts prompts)
    {
        var preferences = new UserPreferences();
        string snapshot = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        var configs = new ArtccConfigSource(
            new HttpClient(new ZoaOnlyHandler(snapshot)),
            YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N"), "artcc"),
            () => DateTime.UtcNow
        );
        return new ScenarioEditorWindow(
            preferences,
            _ =>
                ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess([Zoa])) with
                {
                    Store = store,
                    Download = NeverFinishes,
                    Configs = configs,
                    DownloadVideoMaps = (_, _, _) => Task.FromResult<VideoMapData?>(null),
                },
            _ => new FakeFilePickerService(),
            new ScenarioMapSources(NoLayouts, NoGeoJson),
            Task.CompletedTask
        );
    }

    private static Task<AirportGroundLayout?> NoLayouts(string airportId, CancellationToken ct) => Task.FromResult<AirportGroundLayout?>(null);

    private static Task<HttpCacheResult?> NoGeoJson(string airportId, CancellationToken ct) => Task.FromResult<HttpCacheResult?>(null);

    private static async Task<DownloadReport> NeverFinishes(string artccId, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException(ct);
    }

    private static string SimTestData(string name)
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "tests", "Yaat.Sim.Tests", "TestData", name);
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new InvalidOperationException($"Cannot find tests/Yaat.Sim.Tests/TestData/{name}.");
    }

    private sealed class StubAccess(string[] artccs) : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(artccs);
    }

    // The window's dialogs: the unsaved question answers Discard and no other question is asked.
    private sealed class QuietPrompts : IScenarioBrowserPrompts
    {
        public Task<bool> ConfirmDeleteAsync(ScenarioBrowserRowViewModel row) => Task.FromResult(false);

        public Task<bool> ConfirmRemoveAircraftAsync(int count) => Task.FromResult(true);

        public Task<IReadOnlyList<string>> PickImportFilesAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickCompareFileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickNotesSheetAsync() => Task.FromResult<string?>(null);

        public Task ShowNotesImportReportAsync(string report) => Task.FromException(new NotSupportedException("no import in these tests"));

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<ImportConflictAnswer> AskImportConflictAsync(ImportConflictQuestion question) =>
            Task.FromException<ImportConflictAnswer>(new NotSupportedException("no import in these tests"));

        public Task<string?> PickExportPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<string?> PickExportZipPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<string?> PickExportFolderAsync() => Task.FromResult<string?>(null);

        public Task<UnsavedChangesChoice> AskUnsavedChangesAsync(string scenarioName, UnsavedChangesContext context) =>
            Task.FromResult(UnsavedChangesChoice.Discard);

        public Task<bool> ConfirmReplaceOpenCopyAsync(string scenarioName) => Task.FromResult(false);

        public Task<bool> ConfirmReplaceRunningScenarioAsync(string scenarioName) => Task.FromResult(false);

        public Task<UnexportedChangesChoice> AskUnexportedChangesAsync(IReadOnlyList<string> names, UnexportedChangesContext context) =>
            Task.FromResult(UnexportedChangesChoice.Leave);

        public Task<UnsavedAndUnexportedChoice> AskUnsavedAndUnexportedAsync(
            string openName,
            IReadOnlyList<string> names,
            UnexportedChangesContext context
        ) => Task.FromResult(UnsavedAndUnexportedChoice.DiscardAndLeave);

        public Task<ScenarioMergeResult?> ShowMergeAsync(ScenarioMergeRequest request) => Task.FromResult<ScenarioMergeResult?>(null);

        public Task<ScenarioComparePick?> PickCompareAsync(ScenarioComparePickerViewModel picker) => Task.FromResult<ScenarioComparePick?>(null);
    }

    // data-api answers ZOA with the snapshot and every other ARTCC as the network being down.
    private sealed class ZoaOnlyHandler(string zoa) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            (request.RequestUri?.AbsolutePath.EndsWith("/" + Zoa, StringComparison.Ordinal) == true)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(zoa, Encoding.UTF8, "application/json") })
                : Task.FromException<HttpResponseMessage>(new HttpRequestException("the network is down"));
    }
}
