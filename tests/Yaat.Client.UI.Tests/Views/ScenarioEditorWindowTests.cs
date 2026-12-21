using System.ComponentModel;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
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
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Tools › Scenario Editor…: the item needs no scenario and no connection, a click opens one window and a second click
/// brings it forward; the window lists a store's working copies on its Local tab and its server mirror on its Server
/// tab, offers the same commands on its toolbar and its context menu, and shows the ARTCC as a label for one ARTCC and
/// a selector for several. A double-click on a row, or Enter on the selected row, opens it in the General tab, whose
/// fields and pickers show the copy and record one undo step per edit; Save (its button and Ctrl+S) writes it, Undo and
/// Redo follow the session, and Ctrl+S and closing take a field still being typed in. Closing asks about unsaved edits,
/// except on an application or OS shutdown, which never waits on the question. The store is a real one under the test
/// process's app-data folder; the download never finishes, so no test reaches the network.
/// </summary>
public class ScenarioEditorWindowTests
{
    private const string Zoa = "ZOA";
    private const string Zny = "ZNY";
    private const string MirrorId = "01HB2KQ4XG8T3W5Y9RZ0MNPC1D";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GB";
    private const string UnexportedId = "01HJ3M8Q2W6R9T4Y7B5N1C0XDZ";
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";
    private const string OakName = "S2-OAK-5 (2) | Practical Exam Preparation/Advanced Concepts";

    [AvaloniaFact]
    public void MenuItem_IsEnabledWithoutAScenarioOrConnection_AndOpensOneWindow()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        ScenarioEditorWindow? opened = null;

        // No Settings ARTCC, so the production wiring finds no ARTCC and starts no download.
        string savedArtcc = vm.Preferences.ArtccId;
        vm.Preferences.SetArtccId("");
        try
        {
            MenuItem item = main.FindControl<MenuItem>("ScenarioEditorMenuItem")!;
            Assert.True(item.IsEnabled);

            Click(item);
            opened = Assert.Single(OpenWindows.All.OfType<ScenarioEditorWindow>());
            Assert.False(opened.Browser.HasArtcc);

            Click(item);

            Assert.Same(opened, Assert.Single(OpenWindows.All.OfType<ScenarioEditorWindow>()));
        }
        finally
        {
            opened?.Close();
            vm.Preferences.SetArtccId(savedArtcc);
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact]
    public void RefusedClose_KeepsTheWindow_AndTheNextClickActivatesIt()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        ScenarioEditorWindow? opened = null;
        string savedArtcc = vm.Preferences.ArtccId;
        vm.Preferences.SetArtccId("");
        try
        {
            MenuItem item = main.FindControl<MenuItem>("ScenarioEditorMenuItem")!;
            Click(item);
            opened = Assert.Single(OpenWindows.All.OfType<ScenarioEditorWindow>());
            opened.CanCloseNow = () => Task.FromResult(false);

            opened.Close();
            MainWindowHost.Pump();
            Click(item);

            Assert.Same(opened, Assert.Single(OpenWindows.All.OfType<ScenarioEditorWindow>()));
        }
        finally
        {
            if (opened is not null)
            {
                opened.CanCloseNow = () => Task.FromResult(true);
                opened.Close();
            }

            vm.Preferences.SetArtccId(savedArtcc);
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact]
    public async Task Closing_CancelsARunningResync()
    {
        var token = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource<DownloadReport>();
        ScenarioEditorWindow window = NewWindow(
            SeededStore(),
            async (_, _, ct) =>
            {
                token.TrySetResult(ct);
                return await never.Task.WaitAsync(ct);
            },
            Zoa
        );
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await ShowAsync(window);
            CancellationToken ct = await token.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            using CancellationTokenRegistration registration = ct.Register(() => cancelled.TrySetResult());
            Assert.False(ct.IsCancellationRequested);

            window.Close();
            MainWindowHost.Pump();

            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.True(ct.IsCancellationRequested);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_WithAPendingGuard_WaitsForItsAnswer(bool allowed)
    {
        ScenarioEditorWindow window = NewWindow(SeededStore(), NeverFinishes, Zoa);
        var answer = new TaskCompletionSource<bool>();
        int asked = 0;
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            window.CanCloseNow = () =>
            {
                asked++;
                return answer.Task;
            };

            window.Close();
            MainWindowHost.Pump();
            Assert.False(closed);

            answer.SetResult(allowed);
            MainWindowHost.Pump();

            Assert.Equal(allowed, closed);
            Assert.Equal(1, asked);
        }
        finally
        {
            window.CanCloseNow = () => Task.FromResult(true);
            window.Close();
        }
    }

    // A loss found while the close question is open is held; the answer lets the window close and its disposal judges
    // the loss as nothing to do, so no lost-ARTCC question is ever asked.
    [AvaloniaFact]
    public async Task Close_AllowedWithALossDeferred_ClosesWithoutAskingIt()
    {
        var access = new MutableAccess(Zoa, Zny);
        var prompts = new CountingPrompts();
        var answer = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        prompts.PendingUnexported = answer.Task;
        ScenarioEditorWindow window = NewWindow(UnexportedStore(), access, prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);

            window.Close();
            DateTime hangGuard = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (prompts.UnexportedAsked == 0)
            {
                Assert.True(DateTime.UtcNow < hangGuard, "hung: the close question was never asked");
                MainWindowHost.Pump();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            access.Artccs = [Zny];
            Task reload = window.Browser.ReloadArtccsAsync();
            DateTime reloadGuard = DateTime.UtcNow + HangGuard.Bound;
            while (!reload.IsCompleted && (prompts.UnexportedAsked <= 1))
            {
                Assert.True(DateTime.UtcNow < reloadGuard, "hung: the reload never finished");
                MainWindowHost.Pump();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.Equal(1, prompts.UnexportedAsked);
            await reload;
            MainWindowHost.Pump();

            Assert.Equal(Zoa, window.Browser.SelectedArtcc);
            Assert.False(closed);

            answer.SetResult(UnexportedChangesChoice.Leave);
            DateTime closeGuard = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (!closed)
            {
                Assert.True(DateTime.UtcNow < closeGuard, "hung: the window never closed");
                MainWindowHost.Pump();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.Equal(1, prompts.UnexportedAsked);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task AFailedOpen_IsShownInTheStatus()
    {
        var preferences = new UserPreferences();
        var window = new ScenarioEditorWindow(
            preferences,
            prompts =>
                ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess([Zoa])) with
                {
                    Store = SeededStore(),
                    Download = NeverFinishes,
                    Post = _ => throw new InvalidOperationException("no UI thread"),
                },
            _ => new FakeFilePickerService(),
            NoMaps(),
            Task.CompletedTask
        );
        try
        {
            await ShowAsync(window);

            Assert.Equal("Couldn't open the scenario list: no UI thread", window.Browser.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Tabs_ListTheStoresWorkingCopiesAndServerMirror()
    {
        LocalScenarioStore store = SeededStore();
        ScenarioEditorWindow window = NewWindow(store, Zoa);
        try
        {
            await ShowAsync(window);
            ScenarioBrowserView view = window.FindControl<ScenarioBrowserView>("BrowserView")!;

            ListBox local = view.FindControl<ListBox>("LocalList")!;
            ListBox server = view.FindControl<ListBox>("ServerList")!;
            Assert.Equal(["SMF_APP - Sacramento Arrivals"], local.Items.Cast<ScenarioBrowserRowViewModel>().Select(r => r.Name));
            Assert.Equal(["SFO_TWR - SFO Tower Rush"], server.Items.Cast<ScenarioBrowserRowViewModel>().Select(r => r.Name));
            TabControl tabs = view.FindControl<TabControl>("BrowserTabs")!;
            Assert.Equal(2, tabs.ItemCount);
            Assert.Equal("Local 1", HeaderText(view.FindControl<TabItem>("LocalTab")!));
            Assert.Equal("Server 1", HeaderText(view.FindControl<TabItem>("ServerTab")!));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CompareWith_PreselectsAWorkingCopyRowOnMine_AndAServerOnlyRowOnTheirs()
    {
        var prompts = new CountingPrompts();
        ScenarioEditorWindow window = NewEditorWindow(SeededStore(), prompts);
        try
        {
            await ShowAsync(window);
            ScenarioBrowserViewModel vm = window.Browser;
            ScenarioBrowserView view = window.FindControl<ScenarioBrowserView>("BrowserView")!;
            TabControl tabs = view.FindControl<TabControl>("BrowserTabs")!;
            tabs.ContextMenu!.Open(tabs);
            MainWindowHost.Pump();
            MenuItem compare = view.FindControl<MenuItem>("CompareMenuItem")!;
            Assert.Same(vm.CompareCommand, compare.Command);
            Assert.Equal("Compare with…", compare.Header);
            tabs.ContextMenu.Close();

            vm.SelectedTab = ScenarioBrowserTab.Local;
            vm.SelectedLocalRow = vm.LocalRows.Single(r => r.Id == CopyId);
            await vm.CompareCommand.ExecuteAsync(null);
            vm.SelectedTab = ScenarioBrowserTab.Server;
            vm.SelectedServerRow = vm.ServerRows.Single(r => r.Id == MirrorId);
            await vm.CompareCommand.ExecuteAsync(null);
            MainWindowHost.Pump();

            Assert.Equal(2, prompts.ComparePickers.Count);
            ScenarioComparePickerViewModel fromCopy = prompts.ComparePickers[0];
            Assert.Equal(ScenarioCompareSideKind.WorkingCopy, fromCopy.SelectedMine?.Kind);
            Assert.Equal(CopyId, fromCopy.SelectedMine?.Id);
            Assert.Null(fromCopy.SelectedTheirs);
            ScenarioComparePickerViewModel fromServer = prompts.ComparePickers[1];
            Assert.Equal(ScenarioCompareSideKind.Server, fromServer.SelectedTheirs?.Kind);
            Assert.Equal(MirrorId, fromServer.SelectedTheirs?.Id);
            Assert.Equal(ScenarioCompareSideKind.WorkingCopy, fromServer.SelectedMine?.Kind);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ToolbarMenuBarAndContextMenu_OfferTheSameCommands()
    {
        ScenarioEditorWindow window = NewWindow(SeededStore(), Zoa);
        try
        {
            await ShowAsync(window);
            ScenarioBrowserViewModel vm = window.Browser;
            ScenarioBrowserView view = window.FindControl<ScenarioBrowserView>("BrowserView")!;

            // The right-click menu, opened over the lists as a right-click opens it.
            TabControl tabs = view.FindControl<TabControl>("BrowserTabs")!;
            tabs.ContextMenu!.Open(tabs);
            MainWindowHost.Pump();
            (string Name, ICommand Command)[] commands =
            [
                ("New", vm.NewCommand),
                ("Duplicate", vm.DuplicateCommand),
                ("Delete", vm.DeleteCommand),
                ("Import", vm.ImportCommand),
                ("SaveCopy", vm.SaveCopyCommand),
                ("Refresh", vm.RefreshCommand),
                ("ExportJson", vm.ExportJsonCommand),
                ("ExportCleanJson", vm.ExportCleanJsonCommand),
                ("ExportAllUnexported", vm.ExportAllUnexportedCommand),
                ("TestInRoom", vm.TestInRoomCommand),
            ];

            string[] onTheToolbar = ["New", "Duplicate", "Refresh", "TestInRoom"];
            foreach ((string name, ICommand command) in commands)
            {
                Assert.Same(command, view.FindControl<MenuItem>(name + "MenuItem")!.Command);
                if (onTheToolbar.Contains(name))
                {
                    Assert.Same(command, window.FindControl<Button>(name + "Button")!.Command);
                }
                else
                {
                    Assert.Same(command, window.FindControl<MenuItem>(name + "MenuBarItem")!.Command);
                }
            }

            // Merge server changes is a menu command only: it has no toolbar button.
            Assert.Same(vm.ResolveServerChangesCommand, view.FindControl<MenuItem>("ResolveServerChangesMenuItem")!.Command);
            tabs.ContextMenu.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FileMenu_ListsTheScenarioFileCommands_InTheContextMenusOrderAndLabels()
    {
        ScenarioEditorWindow window = NewWindow(SeededStore(), Zoa);
        try
        {
            await ShowAsync(window);
            ScenarioBrowserViewModel vm = window.Browser;
            (string Name, string Header, ICommand Command)[] expected =
            [
                ("NewMenuBarItem", "New scenario", vm.NewCommand),
                ("DuplicateMenuBarItem", "Duplicate", vm.DuplicateCommand),
                ("DeleteMenuBarItem", "Delete…", vm.DeleteCommand),
                ("ImportMenuBarItem", "Import…", vm.ImportCommand),
                ("SaveCopyMenuBarItem", "Save a copy…", vm.SaveCopyCommand),
                ("ExportJsonMenuBarItem", "Export JSON…", vm.ExportJsonCommand),
                ("ExportCleanJsonMenuBarItem", "Export ATCTrainer-compatible JSON…", vm.ExportCleanJsonCommand),
                ("ExportAllUnexportedMenuBarItem", "Export all unexported…", vm.ExportAllUnexportedCommand),
            ];

            MenuItem file = window.FindControl<MenuItem>("FileMenu")!;
            MenuItem[] items = [.. file.Items.OfType<MenuItem>()];

            Assert.Equal("File", file.Header);
            Assert.Equal(expected.Select(e => e.Name), items.Select(i => i.Name));
            Assert.Equal(expected.Select(e => e.Header), items.Select(i => i.Header as string));
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Same(expected[i].Command, items[i].Command);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Toolbar_LosesTheFileCommands_AndKeepsTheRest()
    {
        ScenarioEditorWindow window = NewWindow(SeededStore(), Zoa);
        try
        {
            await ShowAsync(window);

            foreach (string gone in new[] { "Delete", "Import", "SaveCopy", "ExportJson", "ExportCleanJson", "ExportAllUnexported" })
            {
                Assert.Null(window.FindControl<Button>(gone + "Button"));
            }

            foreach (string kept in new[] { "New", "Duplicate", "TestInRoom", "Refresh", "Undo", "Redo", "Save" })
            {
                Assert.NotNull(window.FindControl<Button>(kept + "Button"));
            }

            Assert.NotNull(window.FindControl<ComboBox>("ArtccSelector"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SpawnPlannerItem_IsDisabledWithNoCopyOpen_AndEnabledWithOne()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            MenuItem tools = window.FindControl<MenuItem>("ToolsMenu")!;
            MenuItem item = window.FindControl<MenuItem>("SpawnPlannerMenuItem")!;
            Assert.Equal("Tools", tools.Header);
            Assert.Equal("Spawn planner…", item.Header);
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
    public async Task SpawnPlannerItem_OpensOneModelessPlannerOwnedByTheEditor()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            MenuItem item = window.FindControl<MenuItem>("SpawnPlannerMenuItem")!;

            Click(item);
            SpawnPlannerWindow planner = Assert.Single(PlannersOf(window));
            Assert.True(planner.IsVisible);
            Assert.False(ShownAsDialog(planner));

            Click(item);

            Assert.Same(planner, Assert.Single(PlannersOf(window)));
        }
        finally
        {
            ClosePlanners(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task SpawnPlanner_ApplyChangesTheGridsSpawnDelaysInOneUndoStep_AndAnAircraftEditRefreshesItsCount()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioEditSession session = window.Editor.Session!;
            string documentBefore = session.Document.Write();
            Click(window.FindControl<MenuItem>("SpawnPlannerMenuItem")!);
            SpawnPlannerWindow plannerWindow = Assert.Single(PlannersOf(window));
            SpawnPlannerViewModel planner = Assert.IsType<SpawnPlannerViewModel>(plannerWindow.DataContext);
            planner.Bands.Clear();
            planner.Bands.Add(new SpawnBandRowViewModel("0", "120", "0:45", "0", "0"));
            int[] delaysBefore = [.. window.Editor.Aircraft!.Rows.Select(r => r.SpawnDelaySeconds)];

            Button apply = plannerWindow.FindControl<Button>("ApplyButton")!;
            apply.Command!.Execute(apply.CommandParameter);
            MainWindowHost.Pump();

            int[] delaysAfter = [.. window.Editor.Aircraft!.Rows.Select(r => r.SpawnDelaySeconds)];
            var documentDelays = session.Document.Scenario.Aircraft.ToDictionary(a => a.Id, a => a.SpawnDelay);
            Assert.NotEqual(delaysBefore, delaysAfter);
            Assert.All(window.Editor.Aircraft.Rows, r => Assert.Equal(documentDelays[r.Id], r.SpawnDelaySeconds));
            Assert.Equal(SpawnPlannerViewModel.ApplyDescription, window.Editor.UndoDescription);
            Assert.True(window.Editor.IsDirty);
            Assert.True(window.FindControl<Button>("SaveButton")!.IsEffectivelyEnabled);
            Assert.True(window.Editor.UndoCommand.CanExecute(null));
            window.Editor.UndoCommand.Execute(null);
            MainWindowHost.Pump();
            Assert.False(session.CanUndo);
            Assert.Equal(documentBefore, session.Document.Write());

            int matched = planner.MatchedCount;
            window.Editor.Aircraft!.AddAircraftCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.Equal(matched + 1, planner.MatchedCount);
        }
        finally
        {
            ClosePlanners(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task SpawnPlannerClosedByItself_OpensANewOneOnTheNextClick_AndTheOldOneIsNoLongerRefreshed()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            MenuItem item = window.FindControl<MenuItem>("SpawnPlannerMenuItem")!;
            Click(item);
            SpawnPlannerWindow first = Assert.Single(PlannersOf(window));
            SpawnPlannerViewModel oldPlanner = Assert.IsType<SpawnPlannerViewModel>(first.DataContext);

            first.Close();
            MainWindowHost.Pump();
            Click(item);

            SpawnPlannerWindow second = Assert.Single(PlannersOf(window));
            Assert.NotSame(first, second);
            int oldMatched = oldPlanner.MatchedCount;
            window.Editor.Aircraft!.AddAircraftCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.Equal(oldMatched, oldPlanner.MatchedCount);
        }
        finally
        {
            ClosePlanners(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task SpawnPlanner_ApplyAfterAnotherCopyOpened_WritesNothingToTheNewCopy()
    {
        LocalScenarioStore store = OakStore();
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        SpawnPlannerViewModel? planner = null;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            planner = window.Editor.CreateSpawnPlanner()!;
            planner.Bands.Clear();
            planner.Bands.Add(new SpawnBandRowViewModel("0", "120", "0:45", "0", "0"));

            ScenarioBrowserViewModel browser = window.Browser;
            browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == CopyId);
            await browser.OpenCommand.ExecuteAsync(null);
            await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();
            ScenarioEditSession newSession = window.Editor.Session!;
            Assert.Equal(CopyId, newSession.ScenarioId);
            string documentBefore = newSession.Document.Write();

            planner.Apply();
            MainWindowHost.Pump();

            Assert.False(newSession.CanUndo);
            Assert.Equal(documentBefore, newSession.Document.Write());
        }
        finally
        {
            planner?.Dispose();
            CloseNow(window);
        }
    }

    // Whether the window was shown with ShowDialog: Avalonia keeps it in a private field (Window._showingAsDialog) only.
    private static bool ShownAsDialog(Window window) =>
        (bool)typeof(Window).GetField("_showingAsDialog", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    [AvaloniaFact]
    public async Task OpeningAnotherCopy_ClosesTheSpawnPlanner()
    {
        LocalScenarioStore store = OakStore();
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("SpawnPlannerMenuItem")!);
            Assert.Single(PlannersOf(window));

            ScenarioBrowserViewModel browser = window.Browser;
            browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == CopyId);
            await browser.OpenCommand.ExecuteAsync(null);
            await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();

            Assert.Equal(CopyId, window.Editor.Session!.ScenarioId);
            Assert.Empty(PlannersOf(window));
        }
        finally
        {
            ClosePlanners(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheEditor_ClosesTheSpawnPlanner()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        bool closed = false;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("SpawnPlannerMenuItem")!);
            SpawnPlannerWindow planner = Assert.Single(PlannersOf(window));

            CloseNow(window);
            closed = true;
            MainWindowHost.Pump();

            Assert.DoesNotContain(planner, OpenWindows.All);
        }
        finally
        {
            if (!closed)
            {
                ClosePlanners(window);
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task RouteComposerItem_IsDisabledWithNoCopyOpen_AndEnabledWithOne()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            MenuItem item = window.FindControl<MenuItem>("RouteComposerMenuItem")!;
            Assert.Equal("Route composer…", item.Header);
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
    public async Task RouteComposerItem_OpensOneModelessComposerOwnedByTheEditor()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            MenuItem item = window.FindControl<MenuItem>("RouteComposerMenuItem")!;

            Click(item);
            RouteComposerWindow composer = Assert.Single(ComposersOf(window));
            Assert.True(composer.IsVisible);
            Assert.False(ShownAsDialog(composer));

            Click(item);

            Assert.Same(composer, Assert.Single(ComposersOf(window)));
        }
        finally
        {
            CloseComposers(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheEditor_ClosesTheRouteComposer()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        bool closed = false;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("RouteComposerMenuItem")!);
            RouteComposerWindow composer = Assert.Single(ComposersOf(window));

            CloseNow(window);
            closed = true;
            MainWindowHost.Pump();

            Assert.DoesNotContain(composer, OpenWindows.All);
        }
        finally
        {
            if (!closed)
            {
                CloseComposers(window);
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task OpeningAnotherCopy_ClosesTheRouteComposer()
    {
        LocalScenarioStore store = OakStore();
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("RouteComposerMenuItem")!);
            Assert.Single(ComposersOf(window));

            ScenarioBrowserViewModel browser = window.Browser;
            browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == CopyId);
            await browser.OpenCommand.ExecuteAsync(null);
            await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();

            Assert.Equal(CopyId, window.Editor.Session!.ScenarioId);
            Assert.Empty(ComposersOf(window));
        }
        finally
        {
            CloseComposers(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task RouteComposerClosedByItself_OpensANewOneOnTheNextClick()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            MenuItem item = window.FindControl<MenuItem>("RouteComposerMenuItem")!;
            Click(item);
            RouteComposerWindow first = Assert.Single(ComposersOf(window));

            first.Close();
            MainWindowHost.Pump();
            Click(item);

            RouteComposerWindow second = Assert.Single(ComposersOf(window));
            Assert.NotSame(first, second);
        }
        finally
        {
            CloseComposers(window);
            CloseNow(window);
        }
    }

    // The spawn planner windows the editor owns that are open now.
    private static SpawnPlannerWindow[] PlannersOf(ScenarioEditorWindow window) =>
        [.. OpenWindows.All.OfType<SpawnPlannerWindow>().Where(w => ReferenceEquals(w.Owner, window))];

    private static void ClosePlanners(ScenarioEditorWindow window)
    {
        foreach (SpawnPlannerWindow planner in PlannersOf(window))
        {
            planner.Close();
        }
    }

    // The route composer windows the editor owns that are open now.
    private static RouteComposerWindow[] ComposersOf(ScenarioEditorWindow window) =>
        [.. OpenWindows.All.OfType<RouteComposerWindow>().Where(w => ReferenceEquals(w.Owner, window))];

    private static void CloseComposers(ScenarioEditorWindow window)
    {
        foreach (RouteComposerWindow composer in ComposersOf(window))
        {
            composer.Close();
        }
    }

    [AvaloniaFact]
    public async Task OneArtcc_ShowsALabel()
    {
        ScenarioEditorWindow window = NewWindow(SeededStore(), Zoa);
        try
        {
            await ShowAsync(window);

            TextBlock label = window.FindControl<TextBlock>("ArtccLabel")!;
            Assert.True(label.IsVisible);
            Assert.Equal(Zoa, label.Text);
            Assert.False(window.FindControl<ComboBox>("ArtccSelector")!.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TwoArtccs_ShowASelector()
    {
        ScenarioEditorWindow window = NewWindow(SeededStore(), Zoa, Zny);
        try
        {
            await ShowAsync(window);

            ComboBox selector = window.FindControl<ComboBox>("ArtccSelector")!;
            Assert.True(selector.IsVisible);
            Assert.Equal([Zoa, Zny], selector.Items.Cast<string>());
            Assert.False(window.FindControl<TextBlock>("ArtccLabel")!.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    // A re-read that drops the shown ARTCC writes null back into the selector; a newer read that lists it again must
    // select it again, or the header shows a blank selector while an ARTCC is shown.
    [AvaloniaFact]
    public async Task ArtccSelector_ADroppedThenRelistedArtcc_IsSelectedAgain()
    {
        var access = new MutableAccess(Zoa, Zny);
        var prompts = new CountingPrompts();
        var answer = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        prompts.PendingUnexported = answer.Task;
        ScenarioEditorWindow window = NewWindow(UnexportedStore(), access, prompts);
        try
        {
            await ShowAsync(window);
            Assert.Equal(Zoa, window.Browser.SelectedArtcc);
            Assert.True(window.Browser.IsArtccSelectorVisible);

            access.Artccs = [Zny];
            Task dropped = window.Browser.ReloadArtccsAsync();
            DateTime hangGuard = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (prompts.UnexportedAsked == 0)
            {
                Assert.True(DateTime.UtcNow < hangGuard, "hung: the ARTCC guard was never asked");
                MainWindowHost.Pump();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            access.Artccs = [Zoa, Zny];
            await window.Browser.ReloadArtccsAsync();
            MainWindowHost.Pump();
            Assert.Equal(Zoa, window.Browser.SelectedArtcc);

            answer.SetResult(UnexportedChangesChoice.Leave);
            await dropped.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();

            ComboBox selector = window.FindControl<ComboBox>("ArtccSelector")!;
            Assert.Equal(Zoa, selector.SelectedItem);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task OpeningACopy_ShowsTheGeneralView_WithItsName()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            Assert.False(window.FindControl<TabControl>("EditorTabs")!.IsVisible);
            Assert.True(window.FindControl<Panel>("PlaceholderPanel")!.IsVisible);

            await OpenOakAsync(window);

            Assert.False(window.Editor.IsDirty);
            Assert.False(window.Editor.Session!.CanUndo);
            Assert.True(window.FindControl<TabControl>("EditorTabs")!.IsVisible && general.IsEffectivelyVisible);
            Assert.False(window.FindControl<Panel>("PlaceholderPanel")!.IsVisible);
            Assert.Equal(OakName, general.FindControl<TextBox>("NameBox")!.Text);
            ComboBox studentPosition = general.FindControl<ComboBox>("StudentPositionPicker")!;
            Assert.Equal(window.Editor.Session!.Document.Scenario.StudentPositionId, (studentPosition.SelectedItem as ScenarioPickOption)?.Value);

            // The pickers whose option lists the ARTCC catalog filled after the open show the document's values too.
            global::Yaat.Sim.Scenarios.Scenario scenario = window.Editor.Session.Document.Scenario;
            ScenarioGeneralViewModel vm = window.Editor.General!;
            Assert.Equal(scenario.Atc[0].PositionId, ShownValue(RowPicker(general, "AtcList", 0, vm.AtcPositions[0].PositionOptions)));
            Assert.Equal(
                scenario.AircraftGenerators[0].AutoTrackConfiguration!.PositionId,
                ShownValue(RowPicker(general, "ArrivalGeneratorList", 0, vm.ArrivalGenerators[0].AutoTrackPositionOptions))
            );
            Control arrivalRow = general.FindControl<ItemsControl>("ArrivalGeneratorList")!.ContainerFromIndex(0)!;
            Button remove = arrivalRow.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("remove"));
            Assert.Same(vm.RemoveArrivalGeneratorCommand, remove.Command);
            global::Yaat.Sim.Scenarios.FlightStripConfiguration strip = scenario.FlightStripConfigurations[0];
            Assert.Equal(
                StripPlacementRowViewModel.BayValueOf(strip.FacilityId, strip.BayId),
                ShownValue(RowPicker(general, "StripList", 0, vm.StripPlacements[0].BayOptions))
            );
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task PickingAnOptionInARowsPicker_RecordsOneUndoStep()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            ScenarioAtcRowViewModel row = window.Editor.General!.AtcPositions[0];
            ComboBox picker = RowPicker(general, "AtcList", 0, row.PositionOptions);
            ScenarioPickOption other = row.PositionOptions.First(o => (o.Value.Length > 0) && (o.Value != row.PositionId));

            picker.SelectedItem = other;
            MainWindowHost.Pump();

            ScenarioEditSession session = window.Editor.Session!;
            Assert.Equal(other.Value, session.Document.Scenario.Atc[0].PositionId);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task SingleClickingARow_OnlySelectsIt()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            ListBoxItem row = OakRowContainer(window);
            Point at = row.TranslatePoint(new Point(20, 10), window)!.Value;

            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            MainWindowHost.Pump();

            Assert.False(window.Editor.IsOpen);
            Assert.Equal(OakId, window.Browser.SelectedLocalRow?.Id);
        }
        finally
        {
            CloseNow(window);
        }
    }

    // The double-tap is raised on the row itself: two timed presses would depend on the wall clock's double-tap window.
    [AvaloniaFact]
    public async Task DoubleClickingARow_OpensItInTheGeneralTab()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            ListBoxItem row = OakRowContainer(window);

            // The browser view's double-tap handler reads only the event's Source, so the event carries no pointer event.
            row.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
            await AwaitOpenedAsync(window);

            Assert.True(window.Editor.IsOpen);
            Assert.Equal(OakName, window.FindControl<ScenarioGeneralView>("GeneralView")!.FindControl<TextBox>("NameBox")!.Text);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task EnterOnASelectedRow_OpensIt()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            window.Browser.SelectedTab = ScenarioBrowserTab.Local;
            window.Browser.SelectedLocalRow = window.Browser.LocalRows.Single(r => r.Id == OakId);
            MainWindowHost.Pump();
            Assert.False(window.Editor.IsOpen);

            OakRowContainer(window).Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await AwaitOpenedAsync(window);

            Assert.True(window.Editor.IsOpen);
            Assert.Equal(OakName, window.FindControl<ScenarioGeneralView>("GeneralView")!.FindControl<TextBox>("NameBox")!.Text);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task SaveButton_IsDisabledUntilAnEdit_AndCtrlS_SavesIt()
    {
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Button save = window.FindControl<Button>("SaveButton")!;
            Assert.False(save.IsEffectivelyEnabled);

            EditName(window, "OAK renamed");
            Assert.True(save.IsEffectivelyEnabled);

            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            MainWindowHost.Pump();
            await (window.Editor.SaveCommand.ExecutionTask ?? Task.CompletedTask).WaitAsync(
                TimeSpan.FromSeconds(30),
                TestContext.Current.CancellationToken
            );
            MainWindowHost.Pump();

            JsonNode saved = JsonNode.Parse(File.ReadAllText(store.GetWorkingCopyPath(Zoa, OakId)))!;
            Assert.Equal("OAK renamed", (string?)saved["name"]);
            Assert.False(save.IsEffectivelyEnabled);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task CtrlS_SavesAFieldStillBeingTypedIn()
    {
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);

            TypeName(window, "OAK typed");
            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            await AwaitSaveAsync(window);

            JsonNode saved = JsonNode.Parse(File.ReadAllText(store.GetWorkingCopyPath(Zoa, OakId)))!;
            Assert.Equal("OAK typed", (string?)saved["name"]);
            Assert.False(window.Editor.IsDirty);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task CtrlS_SavesACallsignStillBeingTypedInTheAircraftDetailPanel()
    {
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[0];
            MainWindowHost.Pump();

            TextBox callsign = view.FindControl<TextBox>("CallsignBox")!;
            callsign.Focus();
            callsign.Text = "N123AB";
            MainWindowHost.Pump();
            Assert.False(window.Editor.IsDirty);
            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            await AwaitSaveAsync(window);

            JsonNode saved = JsonNode.Parse(File.ReadAllText(store.GetWorkingCopyPath(Zoa, OakId)))!;
            Assert.Equal("N123AB", (string?)saved["aircraft"]![0]!["aircraftId"]);
            Assert.False(window.Editor.IsDirty);
            Assert.Equal("Edit callsign", window.Editor.Session!.UndoDescription);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task CtrlS_SavesAPresetCommandStillBeingTypedIn()
    {
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[0];
            MainWindowHost.Pump();
            Assert.True(window.Editor.Aircraft.AddPresetCommand.CanExecute(null));
            window.Editor.Aircraft.AddPresetCommand.Execute(null);
            MainWindowHost.Pump();

            ItemsControl presetList = view.FindControl<ItemsControl>("PresetList")!;
            TextBox command = presetList.GetVisualDescendants().OfType<CommandSuggestBox>().Last(b => b.Name == "PresetCommandBox").Box;
            command.Focus();
            command.Text = "SQ 1200";
            MainWindowHost.Pump();
            Assert.Equal("Add preset", window.Editor.Session!.UndoDescription);
            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            await AwaitSaveAsync(window);

            JsonNode saved = JsonNode.Parse(File.ReadAllText(store.GetWorkingCopyPath(Zoa, OakId)))!;
            JsonNode savedPreset = saved["aircraft"]![0]!["presetCommands"]!.AsArray()[^1]!;
            Assert.Equal("SQ 1200", (string?)savedPreset["command"]);
            Assert.False(window.Editor.IsDirty);
            Assert.Equal("Edit preset command", window.Editor.Session!.UndoDescription);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task PresetCommandBox_FollowsAnEditedRoute()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            CommandSuggestBox box = await ShowAPresetBoxAsync(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            EditRoute(aircraft, "SUNOL");
            EditRoute(aircraft, "EBAYE");

            Assert.Equal("EBAYE", box.SuggestionAircraft?.Route);
            box.Box.Focus();
            MainWindowHost.Pump();
            window.KeyTextInput("DCT EB");
            MainWindowHost.Pump();
            Assert.Contains(box.Controller.Suggestions, s => (s.Kind == SuggestionKind.RouteFix) && (s.Text == "EBAYE"));

            // A route still being typed (not committed, so the rows are not rebuilt) reaches the box too.
            aircraft.FlightPlanRoute = "SUNOL";
            MainWindowHost.Pump();
            Assert.Equal("SUNOL", box.SuggestionAircraft?.Route);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task PresetCommandBox_FollowsAnEditedPrimaryAirport()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            CommandSuggestBox box = await ShowAPresetBoxAsync(window);

            window.Editor.Aircraft!.PrimaryAirportId = "SJC";
            MainWindowHost.Pump();

            Assert.Equal("SJC", box.PrimaryAirportId);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task AircraftDetailPanel_ShowsOnlyWithASelection()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            ScrollViewer panel = view.FindControl<ScrollViewer>("DetailPanel")!;
            Assert.Null(window.Editor.Aircraft!.Selected);
            Assert.False(panel.IsVisible);

            window.Editor.Aircraft.Selected = window.Editor.Aircraft.Rows[0];
            MainWindowHost.Pump();
            Assert.True(panel.IsEffectivelyVisible);
            Assert.Equal(window.Editor.Aircraft.Rows[0].Callsign, view.FindControl<TextBox>("CallsignBox")!.Text);

            window.Editor.Aircraft.Selected = null;
            MainWindowHost.Pump();
            Assert.False(panel.IsVisible);
        }
        finally
        {
            CloseNow(window);
        }
    }

    // YAATEdit's layout: the list across the top keeps the selected aircraft's row in view, and the fields panel below it
    // spans the tab's width.
    [AvaloniaFact]
    public async Task SelectingTheLastOfManyAircraft_ScrollsTheListToItsRow_AndTheFieldsPanelSpansTheTab()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            Assert.True(aircraft.Rows.Count > 13, "The scenario has too few aircraft to scroll the list.");
            aircraft.Selected = aircraft.Rows[0];
            MainWindowHost.Pump();

            ScenarioAircraftRowViewModel last = aircraft.Rows[^1];
            aircraft.Selected = last;
            MainWindowHost.Pump();

            DataGrid grid = view.FindControl<DataGrid>("AircraftGrid")!;
            DataGridRow row = GridRow(view, last);
            Assert.True(row.IsEffectivelyVisible);
            DataGridRowsPresenter rowsArea = RowsArea(view);
            Assert.InRange(row.TranslatePoint(default, rowsArea)!.Value.Y, 0, rowsArea.Bounds.Height - row.Bounds.Height);
            ScrollViewer panel = view.FindControl<ScrollViewer>("DetailPanel")!;
            Assert.True(panel.IsEffectivelyVisible);
            Assert.Equal(view.Bounds.Width, panel.Bounds.Width, 1.0);
            Point gridBottom = grid.TranslatePoint(new Point(0, grid.Bounds.Height), view)!.Value;
            Assert.True(panel.TranslatePoint(default, view)!.Value.Y >= gridBottom.Y, "The fields panel is not below the list.");
        }
        finally
        {
            CloseNow(window);
        }
    }

    // A selection made in code (not a pointer's) of a row clipped at the list's bottom edge scrolls it fully into view.
    [AvaloniaFact]
    public async Task SelectingAClippedRowInCode_ScrollsItFullyIntoTheRowsArea()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            double areaHeight = RowsArea(view).Bounds.Height;
            ScenarioAircraftRowViewModel clipped = Assert.Single(ShownRows(view), r => (r.Top < areaHeight) && ((r.Top + r.Height) > areaHeight)).Row;

            aircraft.Selected = clipped;
            MainWindowHost.Pump();

            DataGridRow row = GridRow(view, clipped);
            DataGridRowsPresenter rowsArea = RowsArea(view);
            Assert.InRange(row.TranslatePoint(default, rowsArea)!.Value.Y, 0, rowsArea.Bounds.Height - row.Bounds.Height);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClickingAnotherAircraftRow_WhileAPanelFieldHasFocus_SelectsThatRowAndShowsItsValues()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            aircraft.Selected = aircraft.Rows[0];
            MainWindowHost.Pump();
            TextBox callsign = view.FindControl<TextBox>("CallsignBox")!;
            callsign.Focus();
            MainWindowHost.Pump();
            ScenarioAircraftRowViewModel target = aircraft.Rows[1];

            ClickRow(window, view, target);

            Assert.Equal(target.Id, aircraft.Selected?.Id);
            Assert.Equal(target.Callsign, callsign.Text);
            Assert.False(window.Editor.Session!.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ChangingAPanelField_ThenClickingAnotherRow_SelectsTheClickedRow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            DataGrid grid = view.FindControl<DataGrid>("AircraftGrid")!;
            grid.Columns.First(c => Equals(c.Header, "Callsign")).Sort(ListSortDirection.Ascending);
            MainWindowHost.Pump();
            // Sorted by callsign, the last row in view is edited to a callsign that sorts first, and the first row in view is
            // clicked: a rebuild would re-sort the rows under the click. The list is shorter than its rows, so a row only partly
            // inside the rows' area (under the headers or past the bottom edge) is not in view.
            double areaHeight = RowsArea(view).Bounds.Height;
            ScenarioAircraftRowViewModel[] shown =
            [
                .. ShownRows(view).Where(r => (r.Top >= 0) && ((r.Top + r.Height) <= areaHeight)).Select(r => r.Row),
            ];
            ScenarioAircraftRowViewModel edited = shown[^1];
            ScenarioAircraftRowViewModel target = shown[0];
            aircraft.Selected = edited;
            MainWindowHost.Pump();
            TextBox callsign = view.FindControl<TextBox>("CallsignBox")!;
            callsign.Focus();
            callsign.Text = "AAA1";
            MainWindowHost.Pump();

            ClickRow(window, view, target);

            Assert.Equal(target.Id, aircraft.Selected?.Id);
            Assert.Equal("Edit callsign", window.Editor.Session!.UndoDescription);
            Assert.Equal(target.Callsign, callsign.Text);
            ScenarioAircraftRowViewModel editedNow = aircraft.Rows.Single(r => r.Id == edited.Id);
            Assert.Equal("AAA1", editedNow.Callsign);
            Assert.Contains(GridRow(view, editedNow).GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "AAA1");
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task PickingAnAirportFromTheList_CommitsIt_AsOneStep()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            aircraft.Selected = aircraft.Rows[0];
            MainWindowHost.Pump();
            ScenarioEditSession session = window.Editor.Session!;
            string current = session.Document.Scenario.Aircraft[0].AirportId ?? "";
            string picked = aircraft.AirportOptions.First(o => !string.Equals(o, current, StringComparison.Ordinal));
            ComboBox airport = view.FindControl<ComboBox>("AirportBox")!;
            airport.IsDropDownOpen = true;
            MainWindowHost.Pump();
            ComboBoxItem item = airport.GetRealizedContainers().OfType<ComboBoxItem>().First(i => Equals(i.Content, picked));

            ClickInItsTopLevel(item);

            Assert.Equal(picked, session.Document.Scenario.Aircraft[0].AirportId);
            Assert.Equal("Edit airport", session.UndoDescription);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task PickingATypeSuggestion_CommitsIt_AsOneStep()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            aircraft.Selected = aircraft.Rows[0];
            MainWindowHost.Pump();
            ScenarioEditSession session = window.Editor.Session!;
            string current = session.Document.Scenario.Aircraft[0].AircraftType;
            AutoCompleteBox type = view.FindControl<AutoCompleteBox>("TypeBox")!;
            TextBox typed = type.GetVisualDescendants().OfType<TextBox>().First();
            typed.Focus();
            typed.Text = "B73";
            MainWindowHost.Pump();
            Assert.True(type.IsDropDownOpen);
            ListBoxItem item = type.GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.Popup>()
                .Single()
                .Child!.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .First(i => !Equals(i.Content, current) && !Equals(i.DataContext, current));
            string picked = (string)item.DataContext!;

            ClickInItsTopLevel(item);

            Assert.Equal(picked, session.Document.Scenario.Aircraft[0].AircraftType);
            Assert.Equal("Edit type", session.UndoDescription);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task TypingIntoTheTypeBox_ThenFocusingTheSuggestions_ThenClickingAway_CommitsTheTypedText()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);
            AutoCompleteBox type = view.FindControl<AutoCompleteBox>("TypeBox")!;
            TextBox typed = type.GetVisualDescendants().OfType<TextBox>().First();
            typed.Focus();
            typed.Text = "B73";
            MainWindowHost.Pump();
            Assert.True(type.IsDropDownOpen);
            ListBoxItem item = type.GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.Popup>()
                .Single()
                .Child!.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .First();
            item.Focus();
            MainWindowHost.Pump();
            Assert.False(session.CanUndo);

            TextBox callsign = view.FindControl<TextBox>("CallsignBox")!;
            ClickInItsTopLevel(callsign);

            Assert.Same(callsign, window.FocusManager?.GetFocusedElement());
            Assert.Equal("B73", session.Document.Scenario.Aircraft[0].AircraftType);
            Assert.Equal("Edit type", session.UndoDescription);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    // A click on another field while the type suggestions are open reaches that field: it takes the focus and the
    // list closes, so one click moves the user there.
    [AvaloniaFact]
    public async Task ClickingAFieldWhileTheTypeSuggestionsAreOpen_ReachesIt_WithoutASecondClick()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);
            AutoCompleteBox type = view.FindControl<AutoCompleteBox>("TypeBox")!;
            TextBox typed = type.GetVisualDescendants().OfType<TextBox>().First();
            typed.Focus();
            typed.Text = "B73";
            MainWindowHost.Pump();
            Assert.True(type.IsDropDownOpen);
            Assert.True(DropDownPopup(type).OverlayDismissEventPassThrough);

            TextBox callsign = view.FindControl<TextBox>("CallsignBox")!;
            ClickInItsTopLevel(callsign);

            Assert.False(type.IsDropDownOpen);
            Assert.Same(callsign, window.FocusManager?.GetFocusedElement());
            Assert.Equal("B73", session.Document.Scenario.Aircraft[0].AircraftType);
        }
        finally
        {
            CloseNow(window);
        }
    }

    // The same for the airport box's list: a click on a field outside it reaches that field and closes the list. The
    // ComboBox then gives the focus back to its own text box, as it does whenever its list closes.
    [AvaloniaFact]
    public async Task ClickingAFieldWhileTheAirportListIsOpen_ReachesIt_AndClosesTheList()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);

            // The list is 504 tall and covers the panel in the default window; a taller window drops it below its box.
            window.Height = 1600;
            MainWindowHost.Pump();
            ComboBox airport = view.FindControl<ComboBox>("AirportBox")!;
            airport.GetVisualDescendants().OfType<TextBox>().First().Focus();
            airport.IsDropDownOpen = true;
            MainWindowHost.Pump();
            Assert.True(airport.IsDropDownOpen);
            Assert.True(DropDownPopup(airport).OverlayDismissEventPassThrough);

            TextBox callsign = view.FindControl<TextBox>("CallsignBox")!;
            int reached = 0;
            callsign.GotFocus += (_, _) => reached++;
            ClickInItsTopLevel(callsign);

            Assert.True(reached > 0);
            Assert.False(airport.IsDropDownOpen);
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    // The focus returns from the type suggestions to the box's own text box while the list stays open, as Shift+Tab
    // does (the headless window routes no Tab key from the list to the text box, so the move is made directly); when
    // the list then closes itself, the typed text is not committed: it still commits when the focus leaves the box.
    [AvaloniaFact]
    public async Task ReturningFromTheTypeSuggestionsToTheirTextBox_ThenTheirClose_CommitsNothingUntilLeaving()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);
            string current = session.Document.Scenario.Aircraft[0].AircraftType;
            AutoCompleteBox type = view.FindControl<AutoCompleteBox>("TypeBox")!;
            TextBox typed = type.GetVisualDescendants().OfType<TextBox>().First();
            typed.Focus();
            typed.Text = "B73";
            MainWindowHost.Pump();
            Assert.True(type.IsDropDownOpen);
            ListBoxItem item = DropDownPopup(type).Child!.GetVisualDescendants().OfType<ListBoxItem>().First();
            item.Focus();
            MainWindowHost.Pump();
            Assert.False(session.CanUndo);

            typed.Focus();
            MainWindowHost.Pump();
            Assert.True(type.IsDropDownOpen);
            type.IsDropDownOpen = false;
            MainWindowHost.Pump();

            Assert.Equal(current, session.Document.Scenario.Aircraft[0].AircraftType);
            Assert.False(session.CanUndo);

            ClickInItsTopLevel(view.FindControl<TextBox>("TransponderBox")!);

            Assert.Equal("B73", session.Document.Scenario.Aircraft[0].AircraftType);
            Assert.Equal("Edit type", session.UndoDescription);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task CtrlS_WhileTheTypeSuggestionsHaveTheFocus_SavesTheTypedText_AsOneStep()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);
            AutoCompleteBox type = view.FindControl<AutoCompleteBox>("TypeBox")!;
            TextBox typed = type.GetVisualDescendants().OfType<TextBox>().First();
            typed.Focus();
            typed.Text = "B73";
            MainWindowHost.Pump();
            Assert.True(type.IsDropDownOpen);
            type.GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.Popup>()
                .Single()
                .Child!.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .First()
                .Focus();
            MainWindowHost.Pump();
            Assert.False(session.CanUndo);

            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            await AwaitSaveAsync(window);

            JsonNode saved = JsonNode.Parse(File.ReadAllText(store.GetWorkingCopyPath(Zoa, OakId)))!;
            Assert.Equal("B73", (string?)saved["aircraft"]![0]!["aircraftType"]);
            Assert.Equal("Edit type", session.UndoDescription);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheWindow_WhileTheTypeSuggestionsAreOpen_RecordsNoStepAfterTheClose()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        bool closed = false;
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);
            AutoCompleteBox type = view.FindControl<AutoCompleteBox>("TypeBox")!;
            TextBox typed = type.GetVisualDescendants().OfType<TextBox>().First();
            typed.Focus();
            typed.Text = "B73";
            MainWindowHost.Pump();
            Assert.True(type.IsDropDownOpen);

            CloseNow(window);
            closed = true;
            string atClose = session.Document.Write();
            string? stepAtClose = session.UndoDescription;
            MainWindowHost.Pump();

            Assert.Equal(atClose, session.Document.Write());
            Assert.Equal(stepAtClose, session.UndoDescription);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    // The selection and the close a pick raises are made here in both orders, from the drop-down's focused item.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PickingAnAirport_RecordsOneStep_WhicheverOfTheSelectionAndTheCloseComesFirst(bool selectionFirst)
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);
            string current = session.Document.Scenario.Aircraft[0].AirportId ?? "";
            string picked = window.Editor.Aircraft!.AirportOptions.First(o => !string.Equals(o, current, StringComparison.Ordinal));
            ComboBox airport = view.FindControl<ComboBox>("AirportBox")!;
            airport.GetVisualDescendants().OfType<TextBox>().First().Focus();
            airport.IsDropDownOpen = true;
            MainWindowHost.Pump();
            airport.GetRealizedContainers().OfType<ComboBoxItem>().First().Focus();
            MainWindowHost.Pump();
            Assert.False(session.CanUndo);

            if (selectionFirst)
            {
                airport.SelectedItem = picked;
                airport.IsDropDownOpen = false;
            }
            else
            {
                airport.IsDropDownOpen = false;
                airport.SelectedItem = picked;
            }

            MainWindowHost.Pump();

            Assert.Equal(picked, session.Document.Scenario.Aircraft[0].AirportId);
            Assert.Equal("Edit airport", session.UndoDescription);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task TypingAnExactAirportMatch_WithTheListClosed_CommitsOnlyOnLeaving()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);
            string current = session.Document.Scenario.Aircraft[0].AirportId ?? "";
            string match = window.Editor.Aircraft!.AirportOptions.First(o => !string.Equals(o, current, StringComparison.Ordinal));
            ComboBox airport = view.FindControl<ComboBox>("AirportBox")!;
            TextBox typed = airport.GetVisualDescendants().OfType<TextBox>().First();
            typed.Focus();
            typed.Text = match;
            MainWindowHost.Pump();
            Assert.False(airport.IsDropDownOpen);
            Assert.False(session.CanUndo);

            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            MainWindowHost.Pump();

            Assert.Equal(match, session.Document.Scenario.Aircraft[0].AirportId);
            Assert.Equal("Edit airport", session.UndoDescription);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task PressingEnterInTheAirportBox_CommitsTheTypedText_AsOneStep()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            (ScenarioAircraftView view, ScenarioEditSession session) = await OpenFirstAircraftAsync(window);
            TextBox typed = view.FindControl<ComboBox>("AirportBox")!.GetVisualDescendants().OfType<TextBox>().First();
            typed.Focus();
            typed.Text = "KZZZ";
            MainWindowHost.Pump();
            Assert.False(session.CanUndo);

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            MainWindowHost.Pump();

            Assert.Equal("KZZZ", session.Document.Scenario.Aircraft[0].AirportId);
            Assert.Equal("Edit airport", session.UndoDescription);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task CtrlS_WithNothingEdited_WritesNothing()
    {
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            string path = store.GetWorkingCopyPath(Zoa, OakId);
            string before = File.ReadAllText(path);
            DateTime written = File.GetLastWriteTimeUtc(path);

            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            await AwaitSaveAsync(window);

            Assert.Equal(before, File.ReadAllText(path));
            Assert.Equal(written, File.GetLastWriteTimeUtc(path));
            Assert.Null(window.Editor.SaveCommand.ExecutionTask);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_AsksAboutUnsavedEdits_OnlyWhenThereAreSome_IncludingAFieldStillBeingTypedIn(bool typed)
    {
        var prompts = new CountingPrompts();
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            if (typed)
            {
                TypeName(window, "OAK typed");
            }

            window.Close();
            MainWindowHost.Pump();

            Assert.Equal(typed ? 1 : 0, prompts.CombinedAsked);
            Assert.Equal(0, prompts.UnsavedAsked);
            Assert.True(closed);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OSShutdown)]
    public async Task Shutdown_WithUnsavedEdits_ClosesWithoutAsking(WindowCloseReason reason)
    {
        var prompts = new CountingPrompts();
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            EditName(window, "OAK renamed");
            Assert.True(window.Editor.IsDirty);

            CloseFor(window, reason);
            MainWindowHost.Pump();

            Assert.Equal(0, prompts.UnsavedAsked);
            Assert.True(closed);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task UndoAndRedoButtons_FollowTheSession()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Button undo = window.FindControl<Button>("UndoButton")!;
            Button redo = window.FindControl<Button>("RedoButton")!;
            TextBox name = window.FindControl<ScenarioGeneralView>("GeneralView")!.FindControl<TextBox>("NameBox")!;
            Assert.False(undo.IsEffectivelyEnabled);
            Assert.False(redo.IsEffectivelyEnabled);

            EditName(window, "OAK renamed");
            Assert.True(undo.IsEffectivelyEnabled);
            Assert.Equal("Edit name", ToolTip.GetTip(undo));
            Assert.False(redo.IsEffectivelyEnabled);

            Click(undo);
            Assert.False(undo.IsEffectivelyEnabled);
            Assert.True(redo.IsEffectivelyEnabled);
            Assert.Equal("Edit name", ToolTip.GetTip(redo));
            Assert.Equal(OakName, name.Text);

            Click(redo);
            Assert.True(undo.IsEffectivelyEnabled);
            Assert.Equal("Edit name", ToolTip.GetTip(undo));
            Assert.False(redo.IsEffectivelyEnabled);
            Assert.Equal("OAK renamed", name.Text);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task AircraftTab_FollowsGeneral_OneRowPerAircraft_SortingLeavesTheSessionClean_ButtonsBound()
    {
        SavedGridLayout? savedLayout = new UserPreferences().ScenarioEditorAircraftGrid;
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            TabControl tabs = window.FindControl<TabControl>("EditorTabs")!;
            Assert.Equal(["General", "Aircraft"], tabs.Items.OfType<TabItem>().Select(t => t.Header as string));

            tabs.SelectedIndex = 1;
            MainWindowHost.Pump();
            ScenarioAircraftView view = window.FindControl<ScenarioAircraftView>("AircraftView")!;
            ScenarioAircraftViewModel vm = window.Editor.Aircraft!;
            Assert.True(view.IsEffectivelyVisible);
            Assert.Same(vm, view.DataContext);
            DataGrid grid = view.FindControl<DataGrid>("AircraftGrid")!;
            ScenarioEditSession session = window.Editor.Session!;
            Assert.Equal(session.Document.Scenario.Aircraft.Count, grid.ItemsSource!.Cast<object>().Count());
            Assert.Equal(
                ["Callsign", "Type", "Transponder", "Spawn delay", "Airport", "Start", "Route", "Presets", "Auto-track"],
                grid.Columns.Select(c => c.Header as string)
            );

            string documentBefore = session.Document.Write();
            string[] rowsBefore = [.. vm.Rows.Select(r => r.Id)];
            grid.Columns.Single(c => (c.Header as string) == "Callsign").Sort(System.ComponentModel.ListSortDirection.Descending);
            MainWindowHost.Pump();
            grid.Columns.Single(c => (c.Header as string) == "Spawn delay").Sort(System.ComponentModel.ListSortDirection.Ascending);
            MainWindowHost.Pump();

            Assert.False(window.Editor.IsDirty);
            Assert.False(session.CanUndo);
            Assert.Equal(documentBefore, session.Document.Write());
            Assert.Equal(rowsBefore, vm.Rows.Select(r => r.Id));

            Assert.Same(vm.AddAircraftCommand, view.FindControl<Button>("AddAircraftButton")!.Command);
            Assert.Same(vm.DuplicateAircraftCommand, view.FindControl<Button>("DuplicateAircraftButton")!.Command);
            Assert.Same(vm.RemoveAircraftCommand, view.FindControl<Button>("RemoveAircraftButton")!.Command);
        }
        finally
        {
            CloseNow(window);
            new UserPreferences().SetScenarioEditorAircraftGrid(savedLayout);
        }
    }

    [AvaloniaFact]
    public async Task AircraftGrid_AppliesTheSavedSortWhenShown_AndSavesTheSortTheGridHolds()
    {
        var preferences = new UserPreferences();
        SavedGridLayout? savedLayout = preferences.ScenarioEditorAircraftGrid;
        preferences.SetScenarioEditorAircraftGrid(new SavedGridLayout { SortColumn = "Callsign", SortDirection = ListSortDirection.Descending });
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            DataGrid grid = ShowAircraftTab(window);

            string[] shown = ShownCallsigns(grid);
            Assert.Equal(window.Editor.Aircraft!.Rows.Count, shown.Length);
            Assert.Equal(shown.OrderByDescending(c => c, StringComparer.Ordinal), shown);
            Assert.NotEqual(window.Editor.Aircraft.Rows.Select(r => r.Callsign), shown);
            Assert.Equal(("Callsign", ListSortDirection.Descending), StoredSort());

            // The header cell's own sort, as a click on the Callsign header runs it.
            grid.Columns.Single(c => (c.Header as string) == "Callsign").Sort();
            MainWindowHost.Pump();

            shown = ShownCallsigns(grid);
            Assert.Equal(shown.Order(StringComparer.Ordinal), shown);
            Assert.Equal(("Callsign", ListSortDirection.Ascending), StoredSort());
            Assert.False(window.Editor.IsDirty);
        }
        finally
        {
            CloseNow(window);
            preferences.SetScenarioEditorAircraftGrid(savedLayout);
        }
    }

    [AvaloniaFact]
    public async Task AircraftGrid_AClickOnACellAfterAnOpen_RewritesNoPreferences()
    {
        var preferences = new UserPreferences();
        SavedGridLayout? savedLayout = preferences.ScenarioEditorAircraftGrid;
        preferences.SetScenarioEditorAircraftGrid(null);
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            DataGrid grid = ShowAircraftTab(window);
            // Show arms the window's debounced geometry save; settle it so the baseline holds it and the click's pump
            // has nothing of the open's left to run.
            window.Geometry.FlushSavedGeometry();
            byte[] before = File.ReadAllBytes(UserPreferences.FilePath);
            DataGridCell cell = grid.GetVisualDescendants().OfType<DataGridCell>().First(c => c.IsEffectivelyVisible);
            Point at = cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), window)!.Value;

            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            MainWindowHost.Pump();

            Assert.NotNull(window.Editor.Aircraft!.Selected);
            Assert.Equal(before, File.ReadAllBytes(UserPreferences.FilePath));
        }
        finally
        {
            CloseNow(window);
            preferences.SetScenarioEditorAircraftGrid(savedLayout);
        }
    }

    [AvaloniaFact]
    public async Task AnAddOnTheAircraftTab_DirtiesTheEditor_AndNamesTheUndo()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Assert.False(window.Editor.IsDirty);

            window.Editor.Aircraft!.AddAircraftCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.True(window.Editor.IsDirty);
            Assert.Equal("Add aircraft", window.Editor.UndoDescription);
            Assert.True(window.FindControl<Button>("UndoButton")!.IsEffectivelyEnabled);
        }
        finally
        {
            CloseNow(window);
        }
    }

    // Selects the Aircraft tab, lets it show, and returns its grid.
    private static DataGrid ShowAircraftTab(ScenarioEditorWindow window)
    {
        window.FindControl<TabControl>("EditorTabs")!.SelectedIndex = 1;
        MainWindowHost.Pump();
        return window.FindControl<ScenarioAircraftView>("AircraftView")!.FindControl<DataGrid>("AircraftGrid")!;
    }

    // The callsigns in the order the grid's view shows them.
    private static string[] ShownCallsigns(DataGrid grid) => [.. grid.CollectionView!.Cast<ScenarioAircraftRowViewModel>().Select(r => r.Callsign)];

    // The aircraft grid's sort as the preferences file holds it.
    private static (string? Column, ListSortDirection? Direction) StoredSort()
    {
        SavedGridLayout? layout = new UserPreferences().ScenarioEditorAircraftGrid;
        return (layout?.SortColumn, layout?.SortDirection);
    }

    [AvaloniaFact]
    public async Task ApplicationShutdown_WithAPendingGuard_ClosesTheWindow()
    {
        ScenarioEditorWindow window = NewWindow(SeededStore(), NeverFinishes, Zoa);
        var never = new TaskCompletionSource<bool>();
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            window.CanCloseNow = () => never.Task;

            CloseFor(window, WindowCloseReason.ApplicationShutdown);
            MainWindowHost.Pump();

            Assert.True(closed);
        }
        finally
        {
            if (!closed)
            {
                window.CanCloseNow = () => Task.FromResult(true);
                window.Close();
            }
        }
    }

    [AvaloniaFact]
    public async Task Close_WithAnUnexportedCopy_AsksAndStaysOpenOnCancel()
    {
        var prompts = new CountingPrompts { UnexportedAnswer = UnexportedChangesChoice.Cancel };
        ScenarioEditorWindow window = NewEditorWindow(UnexportedStore(), prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);

            window.Close();
            MainWindowHost.Pump();

            Assert.False(closed);
            Assert.Equal(1, prompts.UnexportedAsked);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task Close_UnsavedAndUnexported_AsksOneCombinedQuestion_CancelKeepsTheWindowOpen()
    {
        var prompts = new CountingPrompts { CombinedAnswer = UnsavedAndUnexportedChoice.Cancel };
        LocalScenarioStore store = OakStore();
        string before = store.ReadWorkingCopyText(Zoa, OakId);
        ScenarioEditorWindow window = NewEditorWindow(store, prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            EditName(window, "OAK renamed");
            Assert.True(window.Editor.IsDirty);

            window.Close();
            MainWindowHost.Pump();

            Assert.False(closed);
            Assert.Equal(1, prompts.CombinedAsked);
            Assert.Equal(0, prompts.UnsavedAsked);
            Assert.Equal(0, prompts.UnexportedAsked);
            Assert.True(window.Editor.IsDirty);
            Assert.Equal(before, store.ReadWorkingCopyText(Zoa, OakId));
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task Close_AgainWhileTheCombinedAnswerIsPending_AsksNothing_ThenClosesOnce()
    {
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>();
        var prompts = new CountingPrompts { PendingCombined = answer.Task };
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), prompts);
        int closes = 0;
        window.Closed += (_, _) => closes++;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            EditName(window, "OAK renamed");

            window.Close();
            MainWindowHost.Pump();
            window.Close();
            MainWindowHost.Pump();
            Assert.Equal(1, prompts.CombinedAsked);
            Assert.Equal(0, closes);

            answer.SetResult(UnsavedAndUnexportedChoice.DiscardAndLeave);
            MainWindowHost.Pump();

            Assert.Equal(1, closes);
            Assert.Equal(1, prompts.CombinedAsked);
        }
        finally
        {
            if (closes == 0)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task Close_APendingSaveAndLeave_ThroughTheBrowsersGuard_SavesThenClosesOnce()
    {
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>();
        var prompts = new CountingPrompts { PendingCombined = answer.Task };
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, prompts);
        int closes = 0;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) =>
        {
            closes++;
            closed.TrySetResult();
        };
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            EditName(window, "OAK renamed");

            window.Close();
            MainWindowHost.Pump();
            Assert.Equal(0, closes);

            answer.SetResult(UnsavedAndUnexportedChoice.SaveAndLeave);
            DateTime hangGuard = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (!closed.Task.IsCompleted)
            {
                Assert.True(DateTime.UtcNow < hangGuard, "hung: the window never closed");
                MainWindowHost.Pump();
                await Task.WhenAny(closed.Task, Task.Delay(20, TestContext.Current.CancellationToken));
            }

            MainWindowHost.Pump();
            Assert.Equal(1, closes);
            Assert.Equal(1, prompts.CombinedAsked);
            Assert.Contains("OAK renamed", store.ReadWorkingCopyText(Zoa, OakId), StringComparison.Ordinal);
        }
        finally
        {
            if (closes == 0)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(UnsavedAndUnexportedChoice.Cancel)]
    [InlineData(UnsavedAndUnexportedChoice.SaveAndLeave)]
    public async Task Close_EditDuringSaveAndLeaveWrite_AsksAgainAndKeepsTheEdit(UnsavedAndUnexportedChoice again)
    {
        var prompts = new CountingPrompts();
        prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.SaveAndLeave);
        prompts.CombinedAnswers.Enqueue(again);
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            using var write = new HeldWrites(window.Editor);
            EditName(window, "OAK saved");

            window.Close();
            MainWindowHost.Pump();
            await write.Entered.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            EditName(window, "OAK edited");
            write.Release();
            await PumpUntilAsync(() => closed || ((again == UnsavedAndUnexportedChoice.Cancel) && (prompts.CombinedAsked == 2)));

            Assert.Equal(2, prompts.CombinedAsked);
            string saved = store.ReadWorkingCopyText(Zoa, OakId);
            if (again == UnsavedAndUnexportedChoice.SaveAndLeave)
            {
                Assert.True(closed);
                Assert.Equal(2, write.Calls);
                Assert.Contains("OAK edited", saved, StringComparison.Ordinal);
                return;
            }

            Assert.False(closed);
            Assert.True(window.Editor.IsDirty);
            Assert.Equal("OAK edited", window.Editor.General?.Name);
            Assert.Contains("OAK saved", saved, StringComparison.Ordinal);
            Assert.DoesNotContain("OAK edited", saved, StringComparison.Ordinal);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task Close_CopyEditedAfterTheGuardAnswered_AsksAgainInsteadOfClosing()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new CountingPrompts());
        var answer = new TaskCompletionSource<bool>();
        int asked = 0;
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            window.CanCloseNow = () => ((++asked) == 1) ? answer.Task : Task.FromResult(false);

            window.Close();
            MainWindowHost.Pump();
            EditName(window, "OAK edited");
            answer.SetResult(true);
            MainWindowHost.Pump();

            Assert.False(closed);
            Assert.Equal(2, asked);
            Assert.True(window.Editor.IsDirty);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task Close_EditDuringSaveAndExportAll_AsksAgain()
    {
        string folder = YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N"), "export");
        Directory.CreateDirectory(folder);
        var prompts = new CountingPrompts { ExportFolder = folder };
        prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.SaveAndExportAll);
        prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.Cancel);
        LocalScenarioStore store = OakStore();
        ScenarioEditorWindow window = NewEditorWindow(store, prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            EditName(window, "OAK saved");
            EditAfterTheExportGuard(window, "OAK edited");

            window.Close();
            await PumpUntilAsync(() => closed || (prompts.CombinedAsked == 2));

            Assert.False(closed);
            Assert.Equal(2, prompts.CombinedAsked);
            Assert.True(window.Editor.IsDirty);
            Assert.Equal("OAK edited", window.Editor.General?.Name);
            string exported = File.ReadAllText(Assert.Single(Directory.GetFiles(folder)));
            Assert.Contains("OAK saved", exported, StringComparison.Ordinal);
            Assert.DoesNotContain("OAK edited", exported, StringComparison.Ordinal);
            Assert.Contains("OAK saved", store.ReadWorkingCopyText(Zoa, OakId), StringComparison.Ordinal);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    // An import reloads the open copy while the close question is open: the answer's Discard finds a clean copy, so the
    // close is judged again and goes on.
    [AvaloniaFact]
    public async Task Close_CopyReloadedUnderTheQuestion_ClosesAfterTheAnswer()
    {
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>();
        var prompts = new CountingPrompts
        {
            PendingCombined = answer.Task,
            ConfirmReplace = true,
            ImportAnswer = new ImportConflictAnswer(ImportIdChoice.KeepId, ApplyToRemaining: false, Compare: false),
        };
        LocalScenarioStore store = OakStore();
        JsonNode imported = JsonNode.Parse(store.ReadWorkingCopyText(Zoa, OakId))!;
        imported["name"] = "OAK imported";
        string folder = YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N"), "import");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "oak.json");
        File.WriteAllText(file, imported.ToJsonString());
        prompts.ImportFiles = [file];
        ScenarioEditorWindow window = NewEditorWindow(store, prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            EditName(window, "OAK renamed");
            Func<Task<bool>> canClose = window.CanCloseNow;
            Task<bool> guard = Task.FromResult(false);
            window.CanCloseNow = () => guard = canClose();

            window.Close();
            MainWindowHost.Pump();
            Assert.Equal(1, prompts.CombinedAsked);
            await HangGuard.AwaitOrHangAsync(window.Browser.ImportCommand.ExecuteAsync(null), "the import");
            MainWindowHost.Pump();
            Assert.Equal("OAK imported", window.Editor.General?.Name);
            Assert.False(window.Editor.IsDirty);
            Assert.False(closed);

            answer.SetResult(UnsavedAndUnexportedChoice.DiscardAndLeave);
            await HangGuard.AwaitOrHangAsync(guard, "the close question");
            MainWindowHost.Pump();

            Assert.True(await guard);
            Assert.True(closed);
            Assert.Equal(1, prompts.CombinedAsked);
            Assert.Contains("OAK imported", store.ReadWorkingCopyText(Zoa, OakId), StringComparison.Ordinal);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task Close_WithNothingUnexported_ClosesAtOnce()
    {
        var prompts = new CountingPrompts { UnexportedAnswer = UnexportedChangesChoice.Cancel };
        ScenarioEditorWindow window = NewEditorWindow(SeededStore(), prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);

            window.Close();

            Assert.True(closed);
            Assert.Equal(0, prompts.UnexportedAsked);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task ApplicationShutdown_WithAnUnexportedCopy_ClosesWithoutAsking()
    {
        var prompts = new CountingPrompts { UnexportedAnswer = UnexportedChangesChoice.Cancel };
        ScenarioEditorWindow window = NewEditorWindow(UnexportedStore(), prompts);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAsync(window);

            CloseFor(window, WindowCloseReason.ApplicationShutdown);
            MainWindowHost.Pump();

            Assert.True(closed);
            Assert.Equal(0, prompts.UnexportedAsked);
        }
        finally
        {
            if (!closed)
            {
                CloseNow(window);
            }
        }
    }

    // A store under this process's app-data folder with one ZOA server scenario and one local-only working copy.
    private static LocalScenarioStore SeededStore()
    {
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        store.ApplyServerBody(Zoa, MirrorId, $$"""{"id":"{{MirrorId}}","name":"SFO_TWR - SFO Tower Rush","artccId":"ZOA"}""");
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        store.RecordExport(Zoa, CopyId, DateTimeOffset.UtcNow, store.ReadExportSource(Zoa, CopyId));
        return store;
    }

    // The seeded store plus a local-only working copy that was never exported, so it has unexported changes.
    private static LocalScenarioStore UnexportedStore()
    {
        LocalScenarioStore store = SeededStore();
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{UnexportedId}}","name":"OAK_TWR - Oakland Tower","artccId":"ZOA"}""", UnexportedId);
        return store;
    }

    private static ScenarioEditorWindow NewWindow(LocalScenarioStore store, params string[] artccs) => NewWindow(store, NeverFinishes, artccs);

    // A window over the store whose ARTCC list the test replaces between reads.
    private static ScenarioEditorWindow NewWindow(LocalScenarioStore store, IArtccAccessSource access, IScenarioBrowserPrompts prompts)
    {
        var preferences = new UserPreferences();
        var window = new ScenarioEditorWindow(
            preferences,
            _ => ScenarioBrowserServices.ForApp(preferences, prompts, access) with { Store = store, Download = NeverFinishes },
            _ => new FakeFilePickerService(),
            NoMaps(),
            Task.CompletedTask
        );
        return window;
    }

    private static ScenarioEditorWindow NewWindow(
        LocalScenarioStore store,
        Func<string, IProgress<DownloadProgress>, CancellationToken, Task<DownloadReport>> download,
        params string[] artccs
    )
    {
        var preferences = new UserPreferences();
        var window = new ScenarioEditorWindow(
            preferences,
            prompts => ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess(artccs)) with { Store = store, Download = download },
            _ => new FakeFilePickerService(),
            NoMaps(),
            Task.CompletedTask
        );
        return window;
    }

    // The editor's layout source: no map for any airport, so no test reaches the network for one.
    private static Task<AirportGroundLayout?> NoLayouts(string airportId, CancellationToken ct) => Task.FromResult<AirportGroundLayout?>(null);

    private static Task<HttpCacheResult?> NoGeoJson(string airportId, CancellationToken ct) => Task.FromResult<HttpCacheResult?>(null);

    private static ScenarioMapSources NoMaps() => new(NoLayouts, NoGeoJson);

    // A tab header's texts, in order, joined by spaces: its label and its count.
    private static string HeaderText(TabItem tab) =>
        string.Join(" ", ((Control)tab.Header!).GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static async Task<DownloadReport> NeverFinishes(string artccId, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException(ct);
    }

    // Opens OAK, selects its first aircraft and adds a preset: the new preset row's command box.
    private static async Task<CommandSuggestBox> ShowAPresetBoxAsync(ScenarioEditorWindow window)
    {
        await ShowAsync(window);
        await OpenOakAsync(window);
        ScenarioAircraftView view = ShowAircraftView(window);
        window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[0];
        MainWindowHost.Pump();
        window.Editor.Aircraft.AddPresetCommand.Execute(null);
        MainWindowHost.Pump();
        ItemsControl presetList = view.FindControl<ItemsControl>("PresetList")!;
        return presetList.GetVisualDescendants().OfType<CommandSuggestBox>().Last(b => b.Name == "PresetCommandBox");
    }

    // Types a route into the detail panel's route field and commits it, as its focus loss would.
    private static void EditRoute(ScenarioAircraftViewModel aircraft, string route)
    {
        aircraft.FlightPlanRoute = route;
        if (aircraft.CommitFlightPlanRouteCommand.CanExecute(null))
        {
            aircraft.CommitFlightPlanRouteCommand.Execute(null);
        }

        MainWindowHost.Pump();
    }

    private static async Task ShowAsync(ScenarioEditorWindow window)
    {
        window.Show();
        MainWindowHost.Pump();
        await window.BrowserReady.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        MainWindowHost.Pump();
    }

    // A raised Click event runs no command (Button runs it from its own OnClick), so the bound command runs here.
    private static void Click(Button button)
    {
        button.Command!.Execute(button.CommandParameter);
        MainWindowHost.Pump();
    }

    // Closes without the unsaved-changes question, which would show a real dialog and hold the window open.
    private static void CloseNow(ScenarioEditorWindow window)
    {
        window.CanCloseNow = () => Task.FromResult(true);
        window.Close();
    }

    // A store holding the committed OAK scenario of the Sim tests' test data as a local working copy.
    private static LocalScenarioStore OakStore()
    {
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        store.CreateLocalScenario(Zoa, File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json")), OakId);
        return store;
    }

    // A window over the store whose data-api answers ZOA's config from the committed snapshot and nothing else; the
    // prompts replace the window's dialogs, so no test shows a real one.
    private static ScenarioEditorWindow NewEditorWindow(LocalScenarioStore store, IScenarioBrowserPrompts prompts)
    {
        var preferences = new UserPreferences();
        string snapshot = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        var configs = new ArtccConfigSource(
            new HttpClient(new ZoaOnlyHandler(snapshot)),
            YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N"), "artcc"),
            () => DateTime.UtcNow
        );
        var window = new ScenarioEditorWindow(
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
            NoMaps(),
            Task.CompletedTask
        );
        return window;
    }

    // Opens the OAK copy through the browser's Open, as a double-click does, and waits for its pickers.
    private static async Task OpenOakAsync(ScenarioEditorWindow window)
    {
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == OakId);
        await browser.OpenCommand.ExecuteAsync(null);
        await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await window.Editor.General!.PickersLoaded.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    // The picker in a General-view list's row whose options are the given list.
    private static ComboBox RowPicker(ScenarioGeneralView general, string list, int index, object options)
    {
        Control row = general.FindControl<ItemsControl>(list)!.ContainerFromIndex(index)!;
        return row.GetVisualDescendants().OfType<ComboBox>().Single(c => ReferenceEquals(c.ItemsSource, options));
    }

    // The value of the option a picker shows selected; null when it shows none.
    private static string? ShownValue(ComboBox picker) => (picker.SelectedItem as ScenarioPickOption)?.Value;

    // The OAK copy's row on the Local tab.
    private static ListBoxItem OakRowContainer(ScenarioEditorWindow window)
    {
        ListBox local = window.FindControl<ScenarioBrowserView>("BrowserView")!.FindControl<ListBox>("LocalList")!;
        int index = window.Browser.LocalRows.ToList().FindIndex(r => r.Id == OakId);
        return Assert.IsType<ListBoxItem>(local.ContainerFromIndex(index));
    }

    // Waits for the browser's Open the view ran, the editor's open and its pickers.
    private static async Task AwaitOpenedAsync(ScenarioEditorWindow window)
    {
        MainWindowHost.Pump();
        await (window.Browser.OpenCommand.ExecutionTask ?? Task.CompletedTask).WaitAsync(
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken
        );
        await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        if (window.Editor.General is { } general)
        {
            await general.PickersLoaded.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        MainWindowHost.Pump();
    }

    // Types a name into the General view's name field and commits it with Enter.
    private static void EditName(ScenarioEditorWindow window, string text)
    {
        TextBox name = window.FindControl<ScenarioGeneralView>("GeneralView")!.FindControl<TextBox>("NameBox")!;
        name.Focus();
        name.Text = text;
        MainWindowHost.Pump();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        MainWindowHost.Pump();
    }

    // Types a name into the General view's name field and leaves it focused, not committed.
    private static void TypeName(ScenarioEditorWindow window, string text)
    {
        TextBox name = window.FindControl<ScenarioGeneralView>("GeneralView")!.FindControl<TextBox>("NameBox")!;
        name.Focus();
        name.Text = text;
        MainWindowHost.Pump();
        Assert.False(window.Editor.IsDirty);
    }

    [AvaloniaFact]
    public async Task LiveValidation_ShowsADuplicateCallsignBesideTheCallsignField()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        store.CreateLocalScenario(Zoa, DuplicateCallsignScenario, OakId);
        ScenarioEditorWindow window = NewEditorWindow(store, new CountingPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftView view = ShowAircraftView(window);
            window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[0];
            await window.Editor.Validation!.Recomputed.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();

            TextBlock issue = view.FindControl<TextBlock>("CallsignIssueText")!;
            Assert.True(issue.IsEffectivelyVisible);
            Assert.Equal("2 aircraft have the callsign AAL1", issue.Text);
            Assert.False(view.FindControl<TextBlock>("ParkingIssueText")!.IsVisible);
        }
        finally
        {
            CloseNow(window);
        }
    }

    // Two airborne aircraft whose callsigns differ only in case.
    private const string DuplicateCallsignScenario =
        "{\"id\": \""
        + OakId
        + "\", \"name\": \"Duplicates\", \"artccId\": \"ZOA\", \"aircraft\": ["
        + "{\"id\": \"01KAAL1\", \"aircraftId\": \"AAL1\", \"aircraftType\": \"B738\", "
        + "\"startingConditions\": {\"type\": \"FixOrFrd\", \"fix\": \"OAK\", \"altitude\": 5000}, \"presetCommands\": []}, "
        + "{\"id\": \"01KAAL1B\", \"aircraftId\": \"aal1\", \"aircraftType\": \"B738\", "
        + "\"startingConditions\": {\"type\": \"FixOrFrd\", \"fix\": \"OAK\", \"altitude\": 6000}, \"presetCommands\": []}"
        + "]}";

    // Selects the Aircraft tab, lets it show, and returns its view.
    private static ScenarioAircraftView ShowAircraftView(ScenarioEditorWindow window)
    {
        window.FindControl<TabItem>("AircraftTab")!.IsSelected = true;
        MainWindowHost.Pump();
        return window.FindControl<ScenarioAircraftView>("AircraftView")!;
    }

    // Opens the OAK copy, shows the Aircraft tab with its first aircraft selected, and returns the view and the session.
    private static async Task<(ScenarioAircraftView View, ScenarioEditSession Session)> OpenFirstAircraftAsync(ScenarioEditorWindow window)
    {
        await ShowAsync(window);
        await OpenOakAsync(window);
        ScenarioAircraftView view = ShowAircraftView(window);
        window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[0];
        MainWindowHost.Pump();
        return (view, window.Editor.Session!);
    }

    // The aircraft grid's row showing the row view model.
    private static DataGridRow GridRow(ScenarioAircraftView view, ScenarioAircraftRowViewModel target) =>
        view.FindControl<DataGrid>("AircraftGrid")!.GetVisualDescendants().OfType<DataGridRow>().Single(r => ReferenceEquals(r.DataContext, target));

    // The aircraft grid's rows area, under its column headers.
    private static DataGridRowsPresenter RowsArea(ScenarioAircraftView view) =>
        view.FindControl<DataGrid>("AircraftGrid")!.GetVisualDescendants().OfType<DataGridRowsPresenter>().Single();

    // Each shown row of the aircraft grid with its top in the rows area, measured once per row, top first.
    private static (ScenarioAircraftRowViewModel Row, double Top, double Height)[] ShownRows(ScenarioAircraftView view)
    {
        DataGridRowsPresenter area = RowsArea(view);
        return
        [
            .. view.FindControl<DataGrid>("AircraftGrid")!
                .GetVisualDescendants()
                .OfType<DataGridRow>()
                .Where(r => r.IsVisible && (r.DataContext is ScenarioAircraftRowViewModel))
                .Select(r => ((ScenarioAircraftRowViewModel)r.DataContext!, r.TranslatePoint(default, area)!.Value.Y, r.Bounds.Height))
                .OrderBy(r => r.Y),
        ];
    }

    // Clicks a row of the aircraft grid near its left edge, as a mouse does.
    private static void ClickRow(ScenarioEditorWindow window, ScenarioAircraftView view, ScenarioAircraftRowViewModel target)
    {
        DataGridRow row = GridRow(view, target);
        Point at = row.TranslatePoint(new Point(20, row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        MainWindowHost.Pump();
    }

    // Clicks the middle of a control in the top level it shows in (a popup's own, for a drop-down's item).
    private static void ClickInItsTopLevel(Control control)
    {
        TopLevel top = TopLevel.GetTopLevel(control)!;
        Point at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(at, MouseButton.Left);
        top.MouseUp(at, MouseButton.Left);
        MainWindowHost.Pump();
    }

    // The drop-down popup a type or airport box's control template holds.
    private static Avalonia.Controls.Primitives.Popup DropDownPopup(Control box) =>
        box.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single();

    // Waits for the save a key press started, if any.
    private static async Task AwaitSaveAsync(ScenarioEditorWindow window)
    {
        MainWindowHost.Pump();
        await (window.Editor.SaveCommand.ExecutionTask ?? Task.CompletedTask).WaitAsync(
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken
        );
        MainWindowHost.Pump();
    }

    // Avalonia raises ApplicationShutdown only from the desktop lifetime's shutdown, which would end the test process;
    // that shutdown closes each window through Window.CloseCore, called here the same way.
    private static void CloseFor(Window window, WindowCloseReason reason) =>
        typeof(Window).GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [reason, true, false]);

    // Pumps the UI thread until the condition holds; fails on a hang.
    private static async Task PumpUntilAsync(Func<bool> done)
    {
        DateTime hangGuard = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < hangGuard, "hung: the close never settled");
            MainWindowHost.Pump();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        MainWindowHost.Pump();
    }

    // Renames the open copy once, right after the browser's export guard lets it be exported: an edit made while Save and
    // export all runs, after the copy was saved and judged.
    private static void EditAfterTheExportGuard(ScenarioEditorWindow window, string name)
    {
        Func<string, string, Task<bool>> guard = window.Browser.ExportGuard;
        window.Browser.ExportGuard = async (artcc, id) =>
        {
            bool allowed = await guard(artcc, id);
            window.Browser.ExportGuard = guard;
            ScenarioGeneralViewModel general = window.Editor.General ?? throw new InvalidOperationException("nothing is open");
            general.Name = name;
            general.CommitNameCommand.Execute(null);
            return allowed;
        };
    }

    // A file of the Sim tests' committed test data, found from the test's output folder up.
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

        throw new FileNotFoundException($"{name} is not in tests/Yaat.Sim.Tests/TestData above {AppContext.BaseDirectory}");
    }

    // The changed-on-disk box names the files that changed, then says what each answer does, and offers Overwrite, Reload
    // from disk and Cancel in that order, Cancel being the default and the Escape answer. The parameters are checked
    // without opening the box: a newline in a box's message spins the headless test host.
    [Theory]
    [InlineData(ChangedOnDiskFiles.ScenarioFile, "The scenario file for \"Lima\" changed on disk since it was opened.")]
    [InlineData(ChangedOnDiskFiles.Sidecar, "The scenario sidecar for \"Lima\" changed on disk since it was opened.")]
    [InlineData(
        ChangedOnDiskFiles.ScenarioFile | ChangedOnDiskFiles.Sidecar,
        "The scenario file and its sidecar for \"Lima\" changed on disk since they were opened."
    )]
    public void ChangedOnDiskBox_NamesTheFiles_AndOffersThreeButtonsInOrder_CancelOnEscape(ChangedOnDiskFiles files, string firstLine)
    {
        MsBox.Avalonia.Dto.MessageBoxCustomParams box = ScenarioBrowserPrompts.ChangedOnDiskParams("Lima", files);

        Assert.Equal("Changed on disk", box.ContentTitle);
        Assert.Equal(
            firstLine
                + "\n\nOverwrite replaces the change on disk with your edits. Reload from disk drops your edits and opens the files as they are now.",
            box.ContentMessage
        );
        Assert.Equal(["Overwrite", "Reload from disk", "Cancel"], box.ButtonDefinitions!.Select(d => d.Name));
        Assert.All(box.ButtonDefinitions!.Take(2), d => Assert.False(d.IsDefault || d.IsCancel));
        MsBox.Avalonia.Models.ButtonDefinition cancel = box.ButtonDefinitions!.Last();
        Assert.True(cancel.IsDefault);
        Assert.True(cancel.IsCancel);
    }

    // A save that already wrote the sidecar says so in the first line, and that Reload keeps what the sidecar holds.
    [Fact]
    public void ChangedOnDiskBox_AfterAPartialSave_SaysTheSidecarWasSaved()
    {
        MsBox.Avalonia.Dto.MessageBoxCustomParams box = ScenarioBrowserPrompts.ChangedOnDiskParams(
            "Lima",
            ChangedOnDiskFiles.ScenarioFile | ChangedOnDiskFiles.SidecarSaved
        );

        Assert.Equal(
            "The scenario file for \"Lima\" changed on disk since it was opened. "
                + "Your YAAT-only settings were already saved to the sidecar."
                + "\n\nOverwrite replaces the change on disk with your edits. Reload from disk drops your edits to the scenario file, "
                + "keeps what was already saved to the sidecar, and opens the files as they are now.",
            box.ContentMessage
        );
    }

    private sealed class StubAccess(string[] artccs) : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(artccs);
    }

    // An access source whose list the test replaces between reads.
    private sealed class MutableAccess(params string[] artccs) : IArtccAccessSource
    {
        public IReadOnlyList<string> Artccs { get; set; } = artccs;

        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult(Artccs);
    }

    // Holds every save's write of an editor until the test releases it, counting them; the write then goes through the
    // session.
    private sealed class HeldWrites : IDisposable
    {
        private readonly ManualResetEventSlim _release = new(false);
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public HeldWrites(ScenarioEditorViewModel editor) =>
            editor.WriteSession = (session, ticket) =>
            {
                Interlocked.Increment(ref _calls);
                _entered.TrySetResult();
                Assert.True(_release.Wait(TimeSpan.FromMinutes(5)), "Hung: the held write was never released.");
                session.WriteSave(ticket);
            };

        public Task Entered => _entered.Task;

        public int Calls => Volatile.Read(ref _calls);

        public void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _release.Dispose();
        }
    }

    // The window's dialogs, counting the unsaved-changes question and answering it Discard, the unexported-changes question
    // answering it UnexportedAnswer (Leave unless set) and the combined question answering it from CombinedAnswers, then
    // CombinedAnswer (DiscardAndLeave unless set); the export-all folder picker answers ExportFolder (null, cancelled,
    // unless set); nothing else is asked.
    private sealed class CountingPrompts : IScenarioBrowserPrompts
    {
        public int UnsavedAsked { get; private set; }

        public int UnexportedAsked { get; private set; }

        public UnexportedChangesChoice UnexportedAnswer { get; set; } = UnexportedChangesChoice.Leave;

        public int CombinedAsked { get; private set; }

        public UnsavedAndUnexportedChoice CombinedAnswer { get; set; } = UnsavedAndUnexportedChoice.DiscardAndLeave;

        // The combined question's answers, in order, before CombinedAnswer.
        public Queue<UnsavedAndUnexportedChoice> CombinedAnswers { get; } = new();

        public string? ExportFolder { get; set; }

        // When set, the combined question answers with this task (one the test completes later) instead of CombinedAnswer.
        public Task<UnsavedAndUnexportedChoice>? PendingCombined { get; set; }

        // The files the import picker answers, and the answer to each id clash they raise; with none, no test imports.
        public IReadOnlyList<string> ImportFiles { get; set; } = [];

        public ImportConflictAnswer? ImportAnswer { get; set; }

        public bool ConfirmReplace { get; set; }

        public Task<bool> ConfirmDeleteAsync(ScenarioBrowserRowViewModel row) => Task.FromResult(false);

        public Task<bool> ConfirmRemoveAircraftAsync(int count) => Task.FromResult(true);

        public Task<IReadOnlyList<string>> PickImportFilesAsync() => Task.FromResult(ImportFiles);

        public Task<string?> PickCompareFileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickNotesSheetAsync() => Task.FromResult<string?>(null);

        public Task ShowNotesImportReportAsync(string report) => Task.CompletedTask;

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<ImportConflictAnswer> AskImportConflictAsync(ImportConflictQuestion question) =>
            (ImportAnswer is { } answer)
                ? Task.FromResult(answer)
                : Task.FromException<ImportConflictAnswer>(new NotSupportedException("no import in these tests"));

        public Task<string?> PickExportPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<string?> PickExportZipPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<string?> PickExportFolderAsync() => Task.FromResult(ExportFolder);

        public Task<UnsavedChangesChoice> AskUnsavedChangesAsync(string scenarioName, UnsavedChangesContext context)
        {
            UnsavedAsked++;
            return Task.FromResult(UnsavedChangesChoice.Discard);
        }

        public Task<bool> ConfirmReplaceOpenCopyAsync(string scenarioName) => Task.FromResult(ConfirmReplace);

        public Task<bool> ConfirmReplaceRunningScenarioAsync(string scenarioName) => Task.FromResult(false);

        // When set, the unexported question answers with this task (one the test completes later) instead of UnexportedAnswer.
        public Task<UnexportedChangesChoice>? PendingUnexported { get; set; }

        public Task<UnexportedChangesChoice> AskUnexportedChangesAsync(IReadOnlyList<string> names, UnexportedChangesContext context)
        {
            UnexportedAsked++;
            return PendingUnexported ?? Task.FromResult(UnexportedAnswer);
        }

        public Task<UnsavedAndUnexportedChoice> AskUnsavedAndUnexportedAsync(
            string openName,
            IReadOnlyList<string> names,
            UnexportedChangesContext context
        )
        {
            CombinedAsked++;
            return PendingCombined ?? Task.FromResult((CombinedAnswers.Count > 0) ? CombinedAnswers.Dequeue() : CombinedAnswer);
        }

        public Queue<ScenarioMergeResult?> MergeAnswers { get; } = new();

        public List<ScenarioMergeRequest> MergeRequests { get; } = [];

        public Task<ScenarioMergeResult?> ShowMergeAsync(ScenarioMergeRequest request)
        {
            MergeRequests.Add(request);
            return Task.FromResult(MergeAnswers.Count > 0 ? MergeAnswers.Dequeue() : null);
        }

        public List<ScenarioComparePickerViewModel> ComparePickers { get; } = [];

        public Task<ScenarioComparePick?> PickCompareAsync(ScenarioComparePickerViewModel picker)
        {
            ComparePickers.Add(picker);
            return Task.FromResult<ScenarioComparePick?>(null);
        }
    }

    // data-api answers ZOA with the snapshot and every other ARTCC (a neighbour) as the network being down.
    private sealed class ZoaOnlyHandler(string zoa) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            (request.RequestUri?.AbsolutePath.EndsWith("/" + Zoa, StringComparison.Ordinal) == true)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(zoa, Encoding.UTF8, "application/json") })
                : Task.FromException<HttpResponseMessage>(new HttpRequestException("the network is down"));
    }
}
