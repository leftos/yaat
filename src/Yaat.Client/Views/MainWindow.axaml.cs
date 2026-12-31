using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging;
using MsBox.Avalonia.Enums;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Services.Discord;
using Yaat.Client.Services.Speech;
using Yaat.Client.Services.Speech.Bench;
using Yaat.Client.Tdls.ViewModels;
using Yaat.Client.Tdls.Views.VTdls;
using Yaat.Client.ViewModels;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.VStrips;
using Yaat.Client.Views.VTdls;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Views;

public sealed partial class MainWindow : Window, IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger("MainWindow");

    private readonly WindowGeometryHelper _geometryHelper;
    private readonly LayoutService _layoutService;
    private TerminalWindow? _terminalWindow;
    private DataGridWindow? _dataGridWindow;
    private GroundViewWindow? _groundViewWindow;
    private ControllersWindow? _controllersWindow;
    private MetarWindow? _metarWindow;
    private WeatherTimelineEditorWindow? _weatherEditorWindow;
    private ArrivalGeneratorsEditorWindow? _arrivalGeneratorsEditorWindow;
    private ActiveRunwaysWindow? _activeRunwaysWindow;
    private ScenarioEditorWindow? _scenarioEditorWindow;
    private AirportEditorWindow? _airportEditorWindow;

    // Test hooks — read-only views of the subordinate windows the MainWindow creates
    // in response to IsDataGridPoppedOut / IsGroundViewPoppedOut / IsScopePoppedOut
    // flipping. Not used in production; present so headless lifecycle tests can assert
    // a pop-out actually spawned a window.
    internal DataGridWindow? DataGridWindow => _dataGridWindow;
    internal GroundViewWindow? GroundViewWindow => _groundViewWindow;
    internal ControllersWindow? ControllersWindow => _controllersWindow;
    internal MetarWindow? MetarWindow => _metarWindow;
    internal TerminalWindow? TerminalWindow => _terminalWindow;
    private bool _restoringGrid;
    private bool _isConfirmedClose;
    private bool _isMainWindowClosing;

    // The speech downloads live as long as the app; OnClosing can run twice on the confirmed-exit path, so dispose once.
    private bool _sttDownloadsDisposed;
    private string? _sortColumnKey;
    private ListSortDirection? _sortDirection;
    private CancellationTokenSource? _autoConnectCts;
    private readonly Avalonia.Threading.DispatcherTimer? _timelineMarkerTimer;

    /// <summary>
    /// Keeps vTDLS in step with the app theme: every open tab, and every tab opened later, takes the saved vTDLS theme,
    /// the app's dark or light mode under Follow app theme.
    /// </summary>
    private static void SyncTdlsWithAppTheme(MainViewModel vm) =>
        vm.ApplyAppTheme(Application.Current?.ActualThemeVariant != Avalonia.Styling.ThemeVariant.Light);

    public MainWindow()
    {
        InitializeComponent();
        var vm = new MainViewModel(FilePickerFactory.Create(this));
        DataContext = vm;

        // Apply the saved Interface font size into the app-level dynamic resources
        // so tabs/buttons/lists/panels render at the user's preferred size from launch.
        App.ApplyInterfaceFontSize(vm.Preferences.InterfaceFontSize);
        App.ApplyTheme(vm.Preferences.AppTheme);
        SyncTdlsWithAppTheme(vm);
        void syncTdls(object? _1, EventArgs _2) => SyncTdlsWithAppTheme(vm);
        Application app =
            Application.Current ?? throw new InvalidOperationException("MainWindow needs the Avalonia application to follow theme changes.");
        app.ActualThemeVariantChanged += syncTdls;
        Closed += (_, _) => Application.Current?.ActualThemeVariantChanged -= syncTdls;

        _geometryHelper = new WindowGeometryHelper(this, vm.Preferences, "Main", 1200, 700);
        _geometryHelper.Restore();
        _geometryHelper.SetBaseTitle(vm.WindowTitle);
        vm.PropertyChanged += OnMainWindowTitleChanged;

        _timelineMarkerTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timelineMarkerTimer.Tick += async (_, _) => await vm.RefreshTimelineMarkersAsync();
        _timelineMarkerTimer.Start();
        Closed += (_, _) => _timelineMarkerTimer?.Stop();

        ItemsControl? markerOverlay = this.FindControl<ItemsControl>("TimelineMarkerOverlay");
        // Bubble (not Tunnel): the marker template's Border is the deepest visual; we
        // want its DataContext-bearing element to be the first thing we look at. With
        // Tunnel, any future addition inside the overlay subtree (context menus, tooltip
        // surfaces) would also trip this handler before reaching its target.
        markerOverlay?.AddHandler(PointerPressedEvent, OnTimelineMarkerPressed, RoutingStrategies.Bubble);

        ItemsControl? bookmarkOverlay = this.FindControl<ItemsControl>("BookmarkMarkerOverlay");
        // Left-click seeks to the bookmark; right-click is handled by the tick's
        // ContextMenu (Rename/Delete), so OnTimelineBookmarkPressed gates on left button.
        bookmarkOverlay?.AddHandler(PointerPressedEvent, OnTimelineBookmarkPressed, RoutingStrategies.Bubble);

        vm.BookmarkNamePromptRequested += OnBookmarkNamePromptRequested;
        vm.TakeControlConfirmation = () =>
            ConfirmTakeControlAsync(
                "Taking control stops the replay and discards the playback timeline, switching to live control. This can't be undone."
            );
        vm.Connection.TakeControlConfirmation = () =>
            ConfirmTakeControlAsync(
                "Issuing a command stops the replay and discards the rest of the playback timeline, switching to live control. This can't be undone."
            );
        vm.PilotVoiceWarningPrompt = ShowPilotVoiceWarningAsync;
        vm.SettingsRequested += OnSettingsRequested;
        vm.SpeechTelemetryPrompt = ShowSpeechTelemetryOptInAsync;
        vm.BugReportPrompt = ShowFileBugReportDialogAsync;
        vm.ClipboardWriter = WriteClipboardTextAsync;

        // A user who already had speech-to-text on before the offer existed gets it once when the window
        // opens. Posted rather than raised from the Opened handler itself, so the modal appears over a
        // laid-out window instead of during the show.
        Opened += (_, _) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => _ = vm.OfferSpeechTelemetryIfDueAsync(),
                Avalonia.Threading.DispatcherPriority.Background
            );

        _layoutService = new LayoutService(vm.Preferences);

        MenuItem? settingsItem = this.FindControl<MenuItem>("SettingsMenuItem");
        settingsItem?.Click += OnSettingsClick;

        MenuItem? importExportItem = this.FindControl<MenuItem>("ImportExportMenuItem");
        importExportItem?.Click += OnImportExportClick;
        vm.SettingsImported += OnSettingsImported;

        MenuItem? connectItem = this.FindControl<MenuItem>("ConnectMenuItem");
        connectItem?.Click += OnConnectClick;

        MenuItem? disconnectItem = this.FindControl<MenuItem>("DisconnectMenuItem");
        disconnectItem?.Click += OnDisconnectClick;

        MenuItem? loadItem = this.FindControl<MenuItem>("LoadScenarioMenuItem");
        loadItem?.Click += OnLoadScenarioClick;

        MenuItem? exportItem = this.FindControl<MenuItem>("ExportRoomAsScenarioMenuItem");
        exportItem?.Click += OnExportRoomAsScenarioClick;

        MenuItem? startLiveItem = this.FindControl<MenuItem>("StartLiveSessionMenuItem");
        startLiveItem?.Click += OnStartLiveSessionClick;

        WireLiveSessionBadge();

        MenuItem? loadWeatherItem = this.FindControl<MenuItem>("LoadWeatherMenuItem");
        loadWeatherItem?.Click += OnLoadWeatherClick;

        MenuItem? sessionReportItem = this.FindControl<MenuItem>("SessionReportMenuItem");
        sessionReportItem?.Click += OnSessionReportClick;

        MenuItem? newWeatherItem = this.FindControl<MenuItem>("NewWeatherMenuItem");
        newWeatherItem?.Click += OnNewWeatherClick;

        MenuItem? editWeatherItem = this.FindControl<MenuItem>("EditWeatherMenuItem");
        if (editWeatherItem is not null)
        {
            editWeatherItem.Click += OnEditWeatherClick;
            editWeatherItem.IsEnabled = vm.HasActiveWeather;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.HasActiveWeather))
                {
                    editWeatherItem.IsEnabled = vm.HasActiveWeather;
                }
            };
        }

        MenuItem? editArrivalGeneratorsItem = this.FindControl<MenuItem>("EditArrivalGeneratorsMenuItem");
        if (editArrivalGeneratorsItem is not null)
        {
            editArrivalGeneratorsItem.Click += OnEditArrivalGeneratorsClick;
            editArrivalGeneratorsItem.IsEnabled = vm.HasScenario;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.HasScenario))
                {
                    editArrivalGeneratorsItem.IsEnabled = vm.HasScenario;
                }
            };
        }

        // The item's IsEnabled is bound to HasScenario in the XAML, as the weather items are.
        this.FindControl<MenuItem>("ActiveRunwaysMenuItem")?.Click += OnActiveRunwaysClick;

        // No IsEnabled binding: the Scenario Editor needs no connection and no scenario.
        this.FindControl<MenuItem>("ScenarioEditorMenuItem")?.Click += OnScenarioEditorClick;
        this.FindControl<MenuItem>("AirportEditorMenuItem")?.Click += OnAirportEditorClick;

        MenuItem? recentItem = this.FindControl<MenuItem>("RecentScenariosMenuItem");
        if (recentItem is not null)
        {
            recentItem.IsEnabled = vm.IsInRoom && vm.Preferences.RecentScenarios.Count > 0;
            PopulateRecentScenarios(recentItem, vm);
            recentItem.SubmenuOpened += OnRecentScenariosSubmenuOpened;
        }

        MenuItem? recentWeatherItem = this.FindControl<MenuItem>("RecentWeatherMenuItem");
        if (recentWeatherItem is not null)
        {
            recentWeatherItem.IsEnabled = vm.IsInRoom && vm.Preferences.RecentWeatherFiles.Count > 0;
            PopulateRecentWeather(recentWeatherItem, vm);
            recentWeatherItem.SubmenuOpened += OnRecentWeatherSubmenuOpened;
        }

        MenuItem? newGroundWindowItem = this.FindControl<MenuItem>("NewGroundWindowMenuItem");
        newGroundWindowItem?.Click += OnNewGroundWindowClick;

        MenuItem? newScopeWindowItem = this.FindControl<MenuItem>("NewScopeWindowMenuItem");
        newScopeWindowItem?.Click += OnNewScopeWindowClick;

        MenuItem? layoutItem = this.FindControl<MenuItem>("LayoutMenuItem");
        if (layoutItem is not null)
        {
            PopulateLayoutMenu(layoutItem, vm);
            // Posted, not run inline: the named save raises LayoutsChanged inside its own click, and clearing the items
            // there would leave the clicked item parentless, so the menu could not close behind it.
            vm.Preferences.LayoutsChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => PopulateLayoutMenu(layoutItem, vm));
        }

        MenuItem? favoritesPanelItem = this.FindControl<MenuItem>("FavoritesPanelMenuItem");
        favoritesPanelItem?.Click += OnFavoritesPanelClick;

        // Never disabled: the notes open, and keep their text, with no scenario loaded.
        this.FindControl<MenuItem>("NotesMenuItem")?.Click += OnNotesClick;
        this.FindControl<MenuItem>("RundownsMenuItem")?.Click += OnRundownsClick;

        MenuItem? crcItem = this.FindControl<MenuItem>("ConfigureCrcMenuItem");
        crcItem?.Click += OnConfigureCrcClick;

        MenuItem? aboutItem = this.FindControl<MenuItem>("AboutMenuItem");
        aboutItem?.Click += OnAboutClick;

        MenuItem? cheatsheetItem = this.FindControl<MenuItem>("HelpCheatsheetMenuItem");
        cheatsheetItem?.Click += OnCommandCheatsheetClick;

        MenuItem? checkUpdatesItem = this.FindControl<MenuItem>("HelpCheckUpdatesMenuItem");
        checkUpdatesItem?.Click += OnCheckForUpdatesClick;

        WireUrlMenuItem("HelpGettingStartedMenuItem", DocLinks.GettingStarted);
        WireUrlMenuItem("HelpUserGuideMenuItem", DocLinks.UserGuide);
        WireUrlMenuItem("HelpCommandsMenuItem", DocLinks.Commands);
        WireUrlMenuItem("HelpChangelogMenuItem", DocLinks.Changelog);
        WireUrlMenuItem("HelpReportBugMenuItem", DocLinks.Issues);
        WireUrlMenuItem("HelpOpenRepoMenuItem", DocLinks.Repo);

        DataGridView? embeddedView = this.FindControl<DataGridView>("EmbeddedDataGridView");
        DataGrid? dataGrid = embeddedView?.GetDataGrid();
        if (dataGrid is not null)
        {
            SetupDataGrid(dataGrid, vm);
            vm.GridLayoutReset += () => ResetLiveGrid(dataGrid);
        }

        // Focus the command input box on request — after a speech transcription (opt-in) or when
        // the focus-input hotkey fires from any YAAT window. Routes to whichever CommandInputView
        // is actually visible: the embedded one when docked, the popped-out TerminalWindow's
        // otherwise. Mirrors the GridLayoutReset → ResetLiveGrid wiring pattern (viewmodel raises a
        // parameterless event, view forwards to the relevant control).
        vm.RequestCommandInputFocus += FocusActiveCommandInput;
        vm.RequestCommandInputSelection += SelectActiveCommandInput;

        // A menu on another view starting a draw on the popped-out primary ground view brings its window forward.
        vm.RequestPrimaryGroundViewActivation += () => _groundViewWindow?.RestoreAndActivate();

        vm.PropertyChanged += OnViewModelPropertyChanged;

        if (vm.IsDataGridPoppedOut)
        {
            OpenDataGridWindow(vm);
        }

        if (vm.IsGroundViewPoppedOut)
        {
            OpenGroundViewWindow(vm);
        }

        if (vm.IsScopePoppedOut)
        {
            OpenScopeWindow(vm);
        }

        if (vm.IsControllersPoppedOut)
        {
            OpenControllersWindow(vm);
        }

        if (vm.IsMetarPoppedOut)
        {
            OpenMetarWindow(vm);
        }

        if (vm.IsTerminalPoppedOut)
        {
            _terminalWindow = new TerminalWindow(vm.Preferences) { DataContext = vm };
            _terminalWindow.Closing += OnTerminalWindowClosing;
            _terminalWindow.Show();
        }

        if (vm.Preferences.IsFavoritesPanelOpen)
        {
            FavoritesPanelWindow.ShowOrActivate(vm);
        }

        if (vm.Preferences.IsRundownsWindowOpen)
        {
            RundownsWindow.ShowOrActivate(vm);
        }

        WireStripsEntryWindows(vm);
        WireTdlsEntryWindows(vm);
        WireViewInstanceWindows(vm);
        WireScopeInstanceWindows(vm);

        // Sync the content grid's row heights to the initial pop-out state
        // since the partial methods fired before we subscribed above. Without
        // this, a session that restored with all tabs popped out would still
        // hold Row 0 at 3* (an empty 75 % stripe above the terminal), and the
        // remembered terminal size would not be applied.
        UpdateContentGridLayout(vm);

        // Re-validate SelectedTabIndex now that every dynamic TabItem (Strips
        // and TDLS) is materialized — see EnsureSelectedTabVisible's comment.
        vm.EnsureSelectedTabVisible();

        // Force the TabControl's actual SelectedIndex to match the VM.
        // Avalonia's two-way SelectedIndex binding doesn't propagate VM->
        // TabControl when the VM's value was set BEFORE the TabControl
        // materialized: the TabControl initializes to SelectedIndex=0 (its
        // own default), the binding tries to set SelectedIndex=N where N is
        // out of range for the 3 static TabItems, the TabControl silently
        // keeps 0, and never writes back. After the dynamic tabs are added
        // here, the indices are in range — but adding items doesn't
        // re-trigger the binding, so we have to push the value explicitly.
        // Symptom without this: Aircraft List content rendered in the docked
        // tab area even though the DataGrid tab is popped out and the only
        // docked tabs are Strips/TDLS.
        TabControl? tabControl = this.FindControl<TabControl>("MainTabControl");
        if (tabControl is not null && tabControl.SelectedIndex != vm.SelectedTabIndex)
        {
            tabControl.SelectedIndex = vm.SelectedTabIndex;
        }

        Slider? slider = this.FindControl<Slider>("TimelineSlider");
        if (slider is not null)
        {
            SetupTimelineSlider(slider, vm);
        }

        ApplyKeybinds(vm.Preferences);

        // Start the process-wide keyboard hook so PTT works while the user has another app
        // focused (CRC, a browser, a PDF, etc.). Dispose handled in OnClosing. Only the desktop
        // entry point enables it; headless test hosts must not install a native OS-wide hook.
        if (App.GlobalKeyHookEnabled)
        {
            _globalKeyHook = new GlobalKeyHookService();
            _globalKeyHook.KeyDown += OnGlobalKeyDown;
            _globalKeyHook.KeyUp += OnGlobalKeyUp;
            _globalKeyHook.Start();
        }

        // Discord rich presence, same deal: only the desktop entry point enables it, so a headless
        // test host never opens an IPC connection to the developer's own Discord client. The service
        // itself does nothing until a scenario is published to it. Disposed in OnClosing.
        if (App.DiscordRichPresenceAvailable)
        {
            _richPresence = new DiscordRichPresenceService(DiscordApplicationId);
            vm.RichPresence = _richPresence;
        }

        // Wire the "Show speech recognition debugging..." items on both mic-status menus (one for
        // the active indicator, one for the "mic: off" stub). Both open the same SpeechDebugWindow.
        foreach (string? debugItemName in new[] { "MicMenuDebugItem", "MicOffMenuDebugItem" })
        {
            MenuItem? item = this.FindControl<MenuItem>(debugItemName);
            item?.Click += OnShowSpeechDebugClick;
        }

        // "Speech settings…" on both mic-status menus opens Settings at Speech.
        foreach (string speechSettingsItemName in new[] { "MicMenuSpeechSettingsItem", "MicOffMenuSpeechSettingsItem" })
        {
            MenuItem? item = this.FindControl<MenuItem>(speechSettingsItemName);
            item?.Click += (_, _) => vm.RequestSettings(SettingsSectionId.Speech);
        }

        // The status bar's "Download the speech model in Settings > Speech" link opens the section that downloads it.
        this.FindControl<Button>("SpeechModelMissingLink")?.Click += (_, _) => vm.RequestSettings(SettingsSectionId.Speech);

        LiveTrafficSessionMenuItem.Click += OnLiveTrafficSessionClick;

        if (App.AutoConnectTarget is { } target)
        {
            _autoConnectCts = new CancellationTokenSource();
            _ = AutoConnectAsync(vm, target, _autoConnectCts.Token);
        }
    }

    private SpeechDebugWindow? _speechDebugWindow;
    private SpeechBenchmarkWindow? _speechBenchmarkWindow;

    /// <summary>The Speech Debug window while it is open, or null.</summary>
    public SpeechDebugWindow? OpenSpeechDebugWindow => _speechDebugWindow;

    // The Settings window while it is open; a second request goes to it instead of opening another.
    private SettingsWindow? _settingsDialog;
    private SessionReportWindow? _sessionReportWindow;

    // One notes view model for the app's life, made on the first open: a reopened window shows the same text and pending save.
    private NotesViewModel? _notesViewModel;

    private void OnFavoritesPanelClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            FavoritesPanelWindow.ShowOrActivate(vm);
        }
    }

    private void OnRundownsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            RundownsWindow.ShowOrActivate(vm);
        }
    }

    private void OnNotesClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (_notesViewModel is null)
        {
            var notes = new NotesViewModel(
                new NotesStore(NotesStore.DefaultPath, AppLog.CreateLogger<NotesStore>()),
                TimeProvider.System,
                () => vm.HasScenario ? vm.ElapsedTimeDisplay : null,
                () => vm.SelectedAircraft?.Callsign
            );
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(MainViewModel.ActiveScenarioId) or nameof(MainViewModel.HasScenario))
                {
                    notes.RefreshCanStamp();
                }
            };
            _notesViewModel = notes;
        }

        NotesWindow.ShowOrActivate(vm.Preferences, _notesViewModel);
    }

    private void OnShowSpeechDebugClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        // Reuse the existing window if the user opens it twice — bring it to the front instead of
        // creating a duplicate. Nulled out on Closed so the next request opens a fresh one.
        if (_speechDebugWindow is { } existing)
        {
            existing.RestoreAndActivate();
            return;
        }

        _speechDebugWindow = new SpeechDebugWindow(vm.SpeechService, vm.SpeechSampleStore, vm.Preferences);
        _speechDebugWindow.SettingsRequested += () => vm.RequestSettings(SettingsSectionId.Speech);
        _speechDebugWindow.Closed += (_, _) => _speechDebugWindow = null;
        _speechDebugWindow.Show();
    }

    private static void SetupTimelineSlider(Slider slider, MainViewModel vm)
    {
        bool isInteracting = false;

        // Sync VM → slider when user is not interacting
        slider.Value = vm.ScenarioElapsedSeconds;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ScenarioElapsedSeconds) && !isInteracting)
            {
                slider.Value = vm.ScenarioElapsedSeconds;
            }
        };

        // Tunnel to catch pointer before the slider/thumb handles it
        slider.AddHandler(
            InputElement.PointerPressedEvent,
            (_, _) =>
            {
                isInteracting = true;
            },
            Avalonia.Interactivity.RoutingStrategies.Tunnel
        );

        slider.AddHandler(
            InputElement.PointerReleasedEvent,
            (_, _) =>
            {
                if (isInteracting)
                {
                    double target = slider.Value;
                    isInteracting = false;
                    _ = vm.RewindToSeconds(target);
                }
            },
            Avalonia.Interactivity.RoutingStrategies.Tunnel
        );

        // Fallback: if pointer leaves the slider while pressed, capture is lost
        slider.AddHandler(
            InputElement.PointerCaptureLostEvent,
            (_, _) =>
            {
                if (isInteracting)
                {
                    double target = slider.Value;
                    isInteracting = false;
                    _ = vm.RewindToSeconds(target);
                }
            },
            Avalonia.Interactivity.RoutingStrategies.Tunnel
        );
    }

    private static async Task AutoConnectAsync(MainViewModel vm, string target, CancellationToken ct)
    {
        ILogger log = AppLog.CreateLogger("AutoConnect");

        string url;
        SavedServer? match = vm.Preferences.SavedServers.FirstOrDefault(s => s.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            url = match.Url;
        }
        else if (Uri.TryCreate(target, UriKind.Absolute, out _))
        {
            url = target;
        }
        else
        {
            vm.StatusText = $"--autoconnect: '{target}' is not a saved server name or valid URL";
            return;
        }

        const int maxAttempts = 30;
        const int delayMs = 2000;
        bool connected = false;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            ConnectAttempt outcome = await vm.AttemptConnectAsync(url, ct);

            // User opened the Connect dialog (or otherwise took over) while we
            // were retrying — bail silently so we don't clobber their status
            // text or fight their manual connection on the next iteration.
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (outcome.Error is null)
            {
                connected = true;
                break;
            }

            if (!outcome.CanRetry)
            {
                vm.StatusText = outcome.Error;
                return;
            }

            if (attempt < maxAttempts)
            {
                vm.StatusText = $"--autoconnect: waiting for server... ({attempt}/{maxAttempts})";
                try
                {
                    await Task.Delay(delayMs, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        if (!connected)
        {
            return;
        }

        if (App.AutoLoadScenarioId is not { } scenarioId)
        {
            return;
        }

        await AutoCreateRoomAndLoadScenario(vm, scenarioId, log);
    }

    private static async Task AutoCreateRoomAndLoadScenario(MainViewModel vm, string scenarioId, ILogger log)
    {
        try
        {
            log.AutoCreatingRoomForScenario(scenarioId);
            vm.StatusText = "Creating room…";
            await vm.CreateRoomCommand.ExecuteAsync(null);

            if (!vm.IsInRoom)
            {
                log.AutoCreateRoomFailedCannotLoad();
                return;
            }

            log.FetchingScenarioFromVNASAPI(scenarioId);
            vm.StatusText = $"Fetching scenario {scenarioId}…";
            VnasFetchResult<string> fetched;
            using (var training = new VnasTrainingClient())
            {
                fetched = await training.GetScenarioJsonAsync(scenarioId, CancellationToken.None);
            }

            if (!fetched.Succeeded)
            {
                log.FailedToFetchScenario(scenarioId, fetched.Failure);

                vm.StatusText = $"--scenario: failed to fetch scenario '{scenarioId}'";
                return;
            }

            log.AutoLoadingScenario(scenarioId);
            await vm.AutoLoadScenarioFromJsonAsync(fetched.Value, scenarioId, scenarioId);
        }
        catch (Exception ex)
        {
            log.AutoLoadScenarioFailed(ex);
            vm.StatusText = $"--scenario: {ex.Message}";
        }
    }

    private void SetupDataGrid(DataGrid dataGrid, MainViewModel vm)
    {
        foreach (DataGridColumn? col in dataGrid.Columns)
        {
            IComparer inner = GetColumnSortComparer(col);
            col.CustomSortComparer = new GroupStableSortComparer(inner);
        }

        RestoreGridLayout(dataGrid, vm.Preferences);

        WireColumnHeaderRightClick(dataGrid, vm);

        dataGrid.ColumnReordered += (_, _) => SaveGridLayout(dataGrid, vm.Preferences);
        dataGrid.Sorting += (_, e) =>
        {
            if (_restoringGrid)
            {
                return;
            }

            string clickedKey = GetColumnKey(e.Column);
            if (clickedKey == _sortColumnKey)
            {
                _sortDirection = _sortDirection switch
                {
                    ListSortDirection.Ascending => ListSortDirection.Descending,
                    _ => null,
                };
                if (_sortDirection is null)
                {
                    _sortColumnKey = null;
                }
            }
            else
            {
                _sortColumnKey = clickedKey;
                _sortDirection = ListSortDirection.Ascending;
            }

            SaveGridLayout(dataGrid, vm.Preferences);
        };

        dataGrid.PointerCaptureLost += (_, _) =>
        {
            if (!_restoringGrid)
            {
                SaveGridLayout(dataGrid, vm.Preferences);
            }
        };

        WireDistanceFlyout(vm, dataGrid);
    }

    private static string GetColumnKey(DataGridColumn column)
    {
        if (column.Header is string headerText)
        {
            return headerText;
        }

        if (!string.IsNullOrEmpty(column.SortMemberPath))
        {
            return column.SortMemberPath;
        }

        return column.DisplayIndex.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The comparer a column sorts by because of its header alone (Status, Age), null for any other column.</summary>
    private static IComparer? HeaderSortComparer(object? header) =>
        header switch
        {
            "Status" => StatusSortComparer.Instance,
            "Age" => LiveTrafficAgeSortComparer.Instance,
            _ => null,
        };

    internal static IComparer GetColumnSortComparer(DataGridColumn column)
    {
        if (HeaderSortComparer(column.Header) is { } byHeader)
        {
            return byHeader;
        }

        // Resolve the property to sort by. SortMemberPath wins; otherwise pull the path out of the
        // column's binding. Avalonia 12 compiles the DataGridTextColumn bindings (they carry
        // x:DataType), so at runtime bound.Binding is a CompiledBinding, not a reflection Binding —
        // the old "is Binding" check alone missed every text column and the sort fell through to
        // Comparer<object>.Default, which throws "At least one object must implement IComparable" on
        // the raw AircraftModel rows and corrupts the view mid-rebuild.
        string? propertyName = column.SortMemberPath;
        if (string.IsNullOrEmpty(propertyName) && column is DataGridBoundColumn bound)
        {
            propertyName = bound.Binding switch
            {
                Binding reflection => reflection.Path,
                CompiledBinding compiled => compiled.Path?.ToString()?.TrimStart('.'),
                _ => null,
            };
        }

        if (!string.IsNullOrEmpty(propertyName))
        {
            return new PropertySortComparer(propertyName);
        }

        // No resolvable property: leave order unchanged. Never Comparer<object>.Default here.
        return NoOpSortComparer.Instance;
    }

    private void RestoreGridLayout(DataGrid dataGrid, UserPreferences prefs)
    {
        SavedGridLayout? layout = prefs.GridLayout;
        if (layout is null)
        {
            return;
        }

        _restoringGrid = true;
        try
        {
            if (layout.ColumnOrder is { Count: > 0 })
            {
                var keyToColumn = new Dictionary<string, DataGridColumn>();
                foreach (DataGridColumn? col in dataGrid.Columns)
                {
                    keyToColumn[GetColumnKey(col)] = col;
                }

                int displayIndex = 0;
                foreach (string key in GridColumnOrder.Merge(layout.ColumnOrder, [.. dataGrid.Columns.Select(GetColumnKey)]))
                {
                    if (keyToColumn.Remove(key, out DataGridColumn? col))
                    {
                        col.DisplayIndex = displayIndex;
                        displayIndex++;
                    }
                }
            }

            if (layout.SortColumn is not null && layout.SortDirection is not null)
            {
                foreach (DataGridColumn? col in dataGrid.Columns)
                {
                    if (GetColumnKey(col) == layout.SortColumn)
                    {
                        col.Sort(layout.SortDirection.Value);
                        _sortColumnKey = layout.SortColumn;
                        _sortDirection = layout.SortDirection;
                        break;
                    }
                }
            }

            if (layout.ColumnWidths is { Count: > 0 })
            {
                foreach (DataGridColumn? col in dataGrid.Columns)
                {
                    if (layout.ColumnWidths.TryGetValue(GetColumnKey(col), out double width))
                    {
                        col.Width = new DataGridLength(width);
                    }
                }
            }

            if (layout.HiddenColumns is { Count: > 0 })
            {
                var hidden = new HashSet<string>(layout.HiddenColumns);
                foreach (DataGridColumn? col in dataGrid.Columns)
                {
                    if (hidden.Contains(GetColumnKey(col)))
                    {
                        col.IsVisible = false;
                    }
                }
            }
        }
        finally
        {
            _restoringGrid = false;
        }
    }

    private void SaveGridLayout(DataGrid dataGrid, UserPreferences prefs)
    {
        if (_restoringGrid)
        {
            return;
        }

        var columnOrder = dataGrid.Columns.OrderBy(c => c.DisplayIndex).Select(GetColumnKey).ToList();

        Dictionary<string, double>? columnWidths = null;
        List<string>? hiddenColumns = null;
        foreach (DataGridColumn? col in dataGrid.Columns)
        {
            if (!col.Width.IsAuto)
            {
                columnWidths ??= [];
                columnWidths[GetColumnKey(col)] = col.ActualWidth;
            }
            if (!col.IsVisible)
            {
                hiddenColumns ??= [];
                hiddenColumns.Add(GetColumnKey(col));
            }
        }

        prefs.SetGridLayout(
            new SavedGridLayout
            {
                ColumnOrder = columnOrder,
                SortColumn = _sortColumnKey,
                SortDirection = _sortDirection,
                ColumnWidths = columnWidths,
                HiddenColumns = hiddenColumns,
            }
        );
    }

    private void ResetLiveGrid(DataGrid dataGrid)
    {
        _restoringGrid = true;
        try
        {
            _sortColumnKey = null;
            _sortDirection = null;

            for (int i = 0; i < dataGrid.Columns.Count; i++)
            {
                DataGridColumn col = dataGrid.Columns[i];
                col.DisplayIndex = i;
                col.Width = DataGridLength.Auto;
                col.IsVisible = true;
                col.ClearSort();
            }
        }
        finally
        {
            _restoringGrid = false;
        }
    }

    private void WireColumnHeaderRightClick(DataGrid dataGrid, MainViewModel vm)
    {
        dataGrid.Loaded += (_, _) =>
        {
            // Find the column headers presenter and attach right-click
            DataGridColumnHeadersPresenter? headersPresenter = dataGrid
                .GetVisualDescendants()
                .OfType<DataGridColumnHeadersPresenter>()
                .FirstOrDefault();
            if (headersPresenter is null)
            {
                return;
            }

            headersPresenter.PointerPressed += async (_, e) =>
            {
                if (!e.GetCurrentPoint(headersPresenter).Properties.IsRightButtonPressed)
                {
                    return;
                }

                e.Handled = true;
                await ShowColumnChooserAsync(dataGrid, vm);
            };
        };
    }

    /// <summary>
    /// Opens the column chooser over <paramref name="dataGrid"/>'s window and, on OK, applies its columns (and any column
    /// layout imported into it) to the grid and saves them. Items the chooser's Import / Export applied straight to the
    /// preferences reach the live views whether it closes with OK or Cancel.
    /// </summary>
    public async Task ShowColumnChooserAsync(DataGrid dataGrid, MainViewModel vm)
    {
        var chooser = new ColumnChooserWindow(BuildChooserState(dataGrid, vm), vm.Preferences, vm.FavoriteStore);
        Window ownerWindow = TopLevel.GetTopLevel(dataGrid) as Window ?? this;
        await DialogPresenter.ShowModalAsync(chooser, ownerWindow);
        vm.NotifySettingsImported(chooser.LiveImported);

        if (!chooser.Confirmed)
        {
            return;
        }

        ApplyChooserColumns(dataGrid, chooser.Entries);
        if (chooser.ImportedLayout is { } imported)
        {
            ApplyImportedWidthsAndSort(dataGrid, imported);
        }

        vm.ShowOnlyActiveAircraft = chooser.ShowOnlyActive;
        vm.DataGridAlternatingRowColor = chooser.AlternatingRowColor;
        SaveGridLayout(dataGrid, vm.Preferences);
    }

    // The grid's columns in display order with their visibility, the widths of the columns not auto-sized, and its sort.
    private ColumnChooserState BuildChooserState(DataGrid dataGrid, MainViewModel vm)
    {
        List<ColumnEntry> entries =
        [
            .. dataGrid
                .Columns.OrderBy(col => col.DisplayIndex)
                .Select(col => new ColumnEntry
                {
                    Key = GetColumnKey(col),
                    Name = GetColumnKey(col),
                    IsVisible = col.IsVisible,
                }),
        ];

        Dictionary<string, double>? currentWidths = null;
        foreach (DataGridColumn col in dataGrid.Columns.Where(col => !col.Width.IsAuto))
        {
            currentWidths ??= [];
            currentWidths[GetColumnKey(col)] = col.ActualWidth;
        }

        return new ColumnChooserState
        {
            Columns = entries,
            ShowOnlyActive = vm.ShowOnlyActiveAircraft,
            AlternatingRowColor = vm.DataGridAlternatingRowColor,
            ColumnWidths = currentWidths,
            SortColumn = _sortColumnKey,
            SortDirection = _sortDirection,
            DefaultOrder = [.. dataGrid.Columns.Select(GetColumnKey)],
        };
    }

    // Shows and orders the grid's columns as the chooser's rows list them.
    private void ApplyChooserColumns(DataGrid dataGrid, IEnumerable<ColumnEntry> entries)
    {
        _restoringGrid = true;
        try
        {
            int displayIndex = 0;
            var keyToColumn = new Dictionary<string, DataGridColumn>();
            foreach (DataGridColumn? col in dataGrid.Columns)
            {
                keyToColumn[GetColumnKey(col)] = col;
            }

            foreach (ColumnEntry entry in entries)
            {
                if (keyToColumn.TryGetValue(entry.Key, out DataGridColumn? col))
                {
                    col.IsVisible = entry.IsVisible;
                    col.DisplayIndex = displayIndex;
                    displayIndex++;
                }
            }
        }
        finally
        {
            _restoringGrid = false;
        }
    }

    // Gives each column the layout has a width for that width, and sorts the grid by the layout's sort when it names a column.
    private void ApplyImportedWidthsAndSort(DataGrid dataGrid, SavedGridLayout imported)
    {
        if (imported.ColumnWidths is { Count: > 0 } widths)
        {
            foreach (DataGridColumn? col in dataGrid.Columns)
            {
                if (widths.TryGetValue(GetColumnKey(col), out double width))
                {
                    col.Width = new DataGridLength(width);
                }
            }
        }

        if (imported is not { SortColumn: { } sortColumn, SortDirection: { } sortDirection })
        {
            return;
        }

        if (dataGrid.Columns.FirstOrDefault(col => GetColumnKey(col) == sortColumn) is { } sorted)
        {
            sorted.Sort(sortDirection);
            _sortColumnKey = sortColumn;
            _sortDirection = sortDirection;
        }
    }

    private static void WireDistanceFlyout(MainViewModel vm, DataGrid dataGrid)
    {
        dataGrid.Loaded += (_, _) =>
        {
            TextBlock? header = null;
            foreach (DataGridColumn? col in dataGrid.Columns)
            {
                if (col.SortMemberPath == "DistanceFromFix" && col.Header is TextBlock tb)
                {
                    header = tb;
                    break;
                }
            }

            if (header is null)
            {
                return;
            }

            var input = new TextBox { PlaceholderText = "Fix or FRD…" };
            var listBox = new ListBox
            {
                MaxHeight = 160,
                IsVisible = false,
                Padding = new Avalonia.Thickness(2),
                BorderThickness = new Avalonia.Thickness(1),
            };
            Theming.ThemeBrush.SetBackgroundKey(listBox, Theming.ThemeKeys.SurfaceRaised);
            Theming.ThemeBrush.SetBorderBrushKey(listBox, Theming.ThemeKeys.Border);

            var panel = new StackPanel
            {
                Width = 220,
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Reference fix",
                        FontWeight = Avalonia.Media.FontWeight.Bold,
                        Margin = new Avalonia.Thickness(0, 0, 0, 4),
                    },
                    input,
                    listBox,
                },
            };

            var flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };

            // Open on middle-click or Ctrl/Cmd+click on the Distance column header
            Control columnHeader = header.GetVisualAncestors().OfType<DataGridColumnHeader>().FirstOrDefault() ?? (Control)header;
            columnHeader.PointerPressed += (_, e) =>
            {
                PointerPointProperties props = e.GetCurrentPoint(columnHeader).Properties;
                if (props.IsMiddleButtonPressed || (props.IsLeftButtonPressed && PlatformHelper.HasActionModifier(e.KeyModifiers)))
                {
                    e.Handled = true;
                    flyout.ShowAt(columnHeader);
                }
            };

            flyout.Opened += (_, _) =>
            {
                input.Text = "";
                listBox.Items.Clear();
                listBox.IsVisible = false;
                input.Focus();
            };

            input.TextChanged += (_, _) =>
            {
                UpdateDistFixSuggestions(vm, input, listBox);
            };

            input.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    ApplyDistanceFix(vm, input.Text, flyout);
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    flyout.Hide();
                    e.Handled = true;
                }
                else if (e.Key == Key.Down && listBox.IsVisible && listBox.ItemCount > 0)
                {
                    listBox.SelectedIndex = 0;
                    listBox.Focus();
                    e.Handled = true;
                }
            };

            listBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && listBox.SelectedItem is string sel)
                {
                    ApplyDistanceFix(vm, sel, flyout);
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    flyout.Hide();
                    e.Handled = true;
                }
            };

            listBox.DoubleTapped += (_, _) =>
            {
                if (listBox.SelectedItem is string sel)
                {
                    ApplyDistanceFix(vm, sel, flyout);
                }
            };
        };
    }

    private static void UpdateDistFixSuggestions(MainViewModel vm, TextBox input, ListBox listBox)
    {
        string text = input.Text?.Trim().ToUpperInvariant() ?? "";
        listBox.Items.Clear();

        if (!vm.CommandInput.NavDbReady || text.Length == 0)
        {
            listBox.IsVisible = false;
            return;
        }

        string[] allNames = NavigationDatabase.Instance.AllFixNames;
        int lo = 0,
            hi = allNames.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (string.Compare(allNames[mid], 0, text, 0, text.Length, StringComparison.OrdinalIgnoreCase) < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        int count = 0;
        for (int i = lo; i < allNames.Length && count < 10; i++)
        {
            if (!allNames[i].StartsWith(text, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            listBox.Items.Add(allNames[i]);
            count++;
        }

        listBox.IsVisible = count > 0;
    }

    private static void ApplyDistanceFix(MainViewModel vm, string? text, Flyout flyout)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        vm.SetDistanceReference(text.Trim());
        flyout.Hide();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsTerminalPoppedOut):
                HandleTerminalPopOut(vm);
                break;
            case nameof(MainViewModel.IsAnyTabVisible):
            case nameof(MainViewModel.TerminalSplitRatio):
                UpdateContentGridLayout(vm);
                break;
            case nameof(MainViewModel.IsDataGridPoppedOut):
                HandleDataGridPopOut(vm);
                break;
            case nameof(MainViewModel.IsGroundViewPoppedOut):
                HandleGroundViewPopOut(vm);
                break;
            case nameof(MainViewModel.IsScopePoppedOut):
                HandleScopePopOut(vm);
                break;
            case nameof(MainViewModel.IsControllersPoppedOut):
                HandleControllersPopOut(vm);
                break;
            case nameof(MainViewModel.IsMetarPoppedOut):
                HandleMetarPopOut(vm);
                break;
            case nameof(MainViewModel.ActiveScenarioId):
                RefreshRecentScenariosEnabled(vm);
                break;
            case nameof(MainViewModel.ActiveRoomId):
                RefreshRecentMenusEnabled(vm);
                break;
        }
    }

    private void HandleTerminalPopOut(MainViewModel vm)
    {
        UpdateContentGridLayout(vm);

        if (vm.IsTerminalPoppedOut)
        {
            _terminalWindow = new TerminalWindow(vm.Preferences) { DataContext = vm };
            _terminalWindow.Closing += OnTerminalWindowClosing;
            _terminalWindow.Show();
        }
        else
        {
            if (_terminalWindow is not null)
            {
                _terminalWindow.Closing -= OnTerminalWindowClosing;
                _terminalWindow.Close();
                _terminalWindow = null;
            }
        }
    }

    /// <summary>
    /// Resizes the central content grid's rows to match the current
    /// pop-out state. Row 0 (TabControl) collapses when every tab is
    /// popped out; row 2 (Terminal) collapses when the terminal is
    /// popped out. With both popped out the entire grid is hidden via
    /// the <c>IsContentGridVisible</c> binding so only the menu bar
    /// remains. Bindings handle <c>IsVisible</c>; this call only fixes
    /// row heights so docked content fills the freed space instead of
    /// leaving the popped-out region holding empty grid. With both docked
    /// the rows split by the remembered <see cref="MainViewModel.TerminalSplitRatio"/>,
    /// so a splitter drag survives every pop-out toggle and relaunch.
    /// </summary>
    private void UpdateContentGridLayout(MainViewModel vm)
    {
        Grid? grid = this.FindControl<Grid>("ContentGrid");
        if (grid is not { RowDefinitions.Count: >= 3 })
        {
            return;
        }

        double terminalShare = vm.TerminalSplitRatio;
        grid.RowDefinitions[0].Height = vm.IsAnyTabVisible ? new GridLength(1 - terminalShare, GridUnitType.Star) : new GridLength(0);
        grid.RowDefinitions[2].Height = vm.IsTerminalPoppedOut ? GridLength.Auto : new GridLength(terminalShare, GridUnitType.Star);
    }

    /// <summary>Remembers the docked terminal's share of the tabs + terminal height once the user lets go of the splitter.</summary>
    private void OnTerminalSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        Grid? grid = this.FindControl<Grid>("ContentGrid");
        if ((DataContext is not MainViewModel vm) || (grid is not { RowDefinitions.Count: >= 3 }))
        {
            return;
        }

        double tabsHeight = grid.RowDefinitions[0].ActualHeight;
        double terminalHeight = grid.RowDefinitions[2].ActualHeight;
        if ((tabsHeight + terminalHeight) <= 0)
        {
            return;
        }

        vm.TerminalSplitRatio = terminalHeight / (tabsHeight + terminalHeight);
        // Lay the rows out again even when the clamped share did not change: a drag past the bound leaves the
        // splitter's rows where the user dropped them while the stored share stays clamped, so the release snaps back.
        UpdateContentGridLayout(vm);
    }

    private void HandleDataGridPopOut(MainViewModel vm)
    {
        if (vm.IsDataGridPoppedOut)
        {
            OpenDataGridWindow(vm);
        }
        else
        {
            CloseDataGridWindow();
        }
    }

    private void HandleGroundViewPopOut(MainViewModel vm)
    {
        if (vm.IsGroundViewPoppedOut)
        {
            OpenGroundViewWindow(vm);
        }
        else
        {
            CloseGroundViewWindow();
        }
    }

    private void HandleControllersPopOut(MainViewModel vm)
    {
        if (vm.IsControllersPoppedOut)
        {
            OpenControllersWindow(vm);
        }
        else
        {
            CloseControllersWindow();
        }
    }

    private void HandleMetarPopOut(MainViewModel vm)
    {
        if (vm.IsMetarPoppedOut)
        {
            OpenMetarWindow(vm);
        }
        else
        {
            CloseMetarWindow();
        }
    }

    // ── Strips entries: tabs, pop-out windows, View menu ──────

    // Per-entry materializations managed in response to StripsEntries changes.
    // TabItem is the docked representation; VStripsViewWindow is the popped-out
    // representation; exactly one is shown at a time, flipped by entry.IsPoppedOut.
    private readonly Dictionary<VStripsDockEntryViewModel, TabItem> _stripsTabItems = [];
    private readonly Dictionary<VStripsDockEntryViewModel, VStripsViewWindow> _stripsWindows = [];

    // Test hook — see note on DataGridWindow/GroundViewWindow above.
    internal IReadOnlyDictionary<VStripsDockEntryViewModel, VStripsViewWindow> StripsWindows => _stripsWindows;

    private void WireStripsEntryWindows(MainViewModel vm)
    {
        foreach (VStripsDockEntryViewModel entry in vm.StripsEntries)
        {
            AttachStripsEntry(vm, entry);
        }
        vm.StripsEntries.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
            {
                foreach (VStripsDockEntryViewModel added in e.NewItems)
                {
                    AttachStripsEntry(vm, added);
                }
            }
            if (e.OldItems is not null)
            {
                foreach (VStripsDockEntryViewModel removed in e.OldItems)
                {
                    DetachStripsEntry(removed);
                }
            }
            RebuildStripsSubmenu(vm);
        };
        RebuildStripsSubmenu(vm);
    }

    private void AttachStripsEntry(MainViewModel vm, VStripsDockEntryViewModel entry)
    {
        // Create the docked TabItem and add it as a sibling of the other main
        // tabs. The content is a split host that renders one or two full
        // strips views per the entry's SplitMode. The header context flyout
        // carries the split actions (the TabItem visual is only the header —
        // the content area is presented by the TabControl, so the flyout
        // can't shadow strip right-click menus).
        TabControl? tabControl = this.FindControl<TabControl>("MainTabControl");
        if (tabControl is not null)
        {
            var tab = new TabItem
            {
                Header = entry.TabTitle,
                Content = new VStripsSplitHost { DataContext = entry },
                IsVisible = !entry.IsPoppedOut,
            };
            var headerFlyout = new MenuFlyout();
            headerFlyout.Opening += (_, _) =>
            {
                headerFlyout.Items.Clear();
                foreach (MenuItem item in BuildStripsSplitMenuItems(vm, entry))
                {
                    headerFlyout.Items.Add(item);
                }
            };
            tab.ContextFlyout = headerFlyout;
            _stripsTabItems[entry] = tab;
            // Keep every strips tab ahead of every vTDLS tab. The view-model's tab-index
            // arithmetic (MainViewModel.IsTabVisible / FindNextVisibleTabIndex) models the
            // dynamic tabs as one contiguous Strips block followed by one contiguous vTDLS
            // block, so a strips tab opened after the student vTDLS tab already exists must be
            // inserted before it, not appended after it — otherwise the VM's index→entry map
            // diverges from the physical order and a pop-out moves the selection off the
            // wrong tab.
            int insertAt = tabControl.Items.Count;
            foreach (TabItem tdlsTab in _tdlsTabItems.Values)
            {
                int tdlsIndex = tabControl.Items.IndexOf(tdlsTab);
                if (tdlsIndex >= 0 && tdlsIndex < insertAt)
                {
                    insertAt = tdlsIndex;
                }
            }
            tabControl.Items.Insert(insertAt, tab);
        }

        entry.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(VStripsDockEntryViewModel.IsPoppedOut):
                    if (entry.IsPoppedOut)
                    {
                        OpenStripsEntryWindow(vm, entry);
                    }
                    else
                    {
                        CloseStripsEntryWindow(entry);
                    }
                    if (_stripsTabItems.TryGetValue(entry, out TabItem? t))
                    {
                        t.IsVisible = !entry.IsPoppedOut;
                    }
                    RebuildStripsSubmenu(vm);
                    break;
                case nameof(VStripsDockEntryViewModel.TabTitle):
                    if (_stripsTabItems.TryGetValue(entry, out TabItem? titleTab))
                    {
                        titleTab.Header = entry.TabTitle;
                    }
                    if (_stripsWindows.TryGetValue(entry, out VStripsViewWindow? titleWindow))
                    {
                        titleWindow.SetWindowTitle(entry.TabTitle);
                    }
                    RebuildStripsSubmenu(vm);
                    break;
                case nameof(VStripsDockEntryViewModel.SplitMode):
                    RebuildStripsSubmenu(vm);
                    break;
            }
        };

        if (entry.IsPoppedOut)
        {
            OpenStripsEntryWindow(vm, entry);
        }
    }

    private void DetachStripsEntry(VStripsDockEntryViewModel entry)
    {
        CloseStripsEntryWindow(entry);
        if (_stripsTabItems.Remove(entry, out TabItem? tab))
        {
            TabControl? tabControl = this.FindControl<TabControl>("MainTabControl");
            tabControl?.Items.Remove(tab);
        }
    }

    private void OpenStripsEntryWindow(MainViewModel vm, VStripsDockEntryViewModel entry)
    {
        if (_stripsWindows.ContainsKey(entry))
        {
            return;
        }
        var window = new VStripsViewWindow(vm.Preferences, entry.Vm.FacilityId, entry.TabTitle)
        {
            Content = new VStripsSplitHost { DataContext = entry },
        };
        _stripsWindows[entry] = window;
        window.Closing += (_, _) =>
        {
            // Remove BEFORE flipping the flag — the setter synchronously re-enters
            // CloseStripsEntryWindow, which must miss the dictionary and no-op instead of
            // re-Closing the window currently inside its own Closing event.
            _stripsWindows.Remove(entry);
            if (!IsClosingFromShutdown(_isMainWindowClosing))
            {
                entry.IsPoppedOut = false;
            }
        };
        window.Show();
    }

    private void CloseStripsEntryWindow(VStripsDockEntryViewModel entry)
    {
        if (_stripsWindows.TryGetValue(entry, out VStripsViewWindow? window))
        {
            _stripsWindows.Remove(entry);
            window.Close();
        }
    }

    /// <summary>
    /// Rebuilds the View → Strips submenu from current
    /// <see cref="MainViewModel.StripsEntries"/>. Each entry becomes a
    /// checkable 'Pop out …' item; non-student entries also get a
    /// 'Close …' action. A trailing 'New strips tab…' item opens a
    /// facility picker. Called whenever the collection or any entry's
    /// pop-out state / facility name changes.
    /// </summary>
    private void RebuildStripsSubmenu(MainViewModel vm)
    {
        MenuItem? submenu = this.FindControl<MenuItem>("StripsSubmenu");
        if (submenu is null)
        {
            return;
        }

        var items = new List<object>();
        foreach (VStripsDockEntryViewModel entry in vm.StripsEntries)
        {
            var popOut = new MenuItem
            {
                Header = $"Pop out {entry.TabTitle}",
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = entry.IsPoppedOut,
                Tag = entry,
            };
            popOut.Click += (_, _) =>
            {
                if (popOut.Tag is VStripsDockEntryViewModel e)
                {
                    e.IsPoppedOut = !e.IsPoppedOut;
                }
            };
            items.Add(popOut);

            var split = new MenuItem { Header = $"Split {entry.TabTitle}" };
            foreach (MenuItem splitItem in BuildStripsSplitMenuItems(vm, entry))
            {
                split.Items.Add(splitItem);
            }
            items.Add(split);

            if (!entry.IsStudentEntry)
            {
                var close = new MenuItem { Header = $"Close {entry.TabTitle}", Tag = entry };
                close.Click += (_, _) =>
                {
                    if (close.Tag is VStripsDockEntryViewModel e)
                    {
                        vm.CloseStripsEntryCommand.Execute(e);
                    }
                };
                items.Add(close);
            }
        }
        items.Add(new Separator());
        // Build "New Strips Tab..." as a real parent submenu (not a leaf with
        // Click). Showing a MenuFlyout from a leaf MenuItem inside an open
        // menu chain doesn't work in Avalonia — the parent menu loses focus
        // and dismisses, taking the flyout's anchor with it. The submenu
        // pattern (also used by RecentScenariosMenuItem) populates dynamically on SubmenuOpened.
        var newTabItem = new MenuItem { Header = "_New vStrips tab…" };
        // Pre-seed with one placeholder so Avalonia recognises this as a real
        // parent and shows the expand arrow before the user opens it.
        newTabItem.Items.Add(new MenuItem { Header = "(Loading...)", IsEnabled = false });
        newTabItem.SubmenuOpened += OnNewStripsTabSubmenuOpened;
        items.Add(newTabItem);

        submenu.ItemsSource = items;
    }

    /// <summary>
    /// The three split actions for a strips entry — used both by the View →
    /// Strips submenu ("Split Strips (X)" per entry) and by each strips tab
    /// header's context flyout. Freshly built per open (menu items can't be
    /// shared between two parents), with checkmarks reflecting the current
    /// <see cref="VStripsDockEntryViewModel.SplitMode"/>.
    /// </summary>
    private static List<MenuItem> BuildStripsSplitMenuItems(MainViewModel vm, VStripsDockEntryViewModel entry)
    {
        var sideBySide = new MenuItem
        {
            Header = "Split: Side by Side",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = entry.SplitMode == StripsSplitMode.SideBySide,
        };
        sideBySide.Click += async (_, _) => await vm.SplitStripsEntryAsync(entry, StripsSplitMode.SideBySide);

        var stacked = new MenuItem
        {
            Header = "Split: Stacked",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = entry.SplitMode == StripsSplitMode.Stacked,
        };
        stacked.Click += async (_, _) => await vm.SplitStripsEntryAsync(entry, StripsSplitMode.Stacked);

        var unsplit = new MenuItem { Header = "Unsplit", IsEnabled = entry.SplitMode != StripsSplitMode.None };
        unsplit.Click += (_, _) => vm.UnsplitStripsEntry(entry);

        return [sideBySide, stacked, unsplit];
    }

    /// <summary>
    /// Menu label for a facility entry: the position's own facility is marked
    /// "(own)", and a consolidated vTDLS parent is marked so the merged page is
    /// distinguishable from the child facilities listed alongside it.
    /// </summary>
    private static string FacilityMenuHeader(Services.AccessibleFacilityDto facility) =>
        facility switch
        {
            { IsStudentFacility: true } => $"{facility.FacilityName} (own)",
            { IsConsolidated: true } => $"{facility.FacilityName} (consolidated)",
            _ => facility.FacilityName,
        };

    private void OnNewStripsTabSubmenuOpened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem submenu || DataContext is not MainViewModel vm)
        {
            return;
        }
        submenu.Items.Clear();

        VStripsViewModel? studentVm = vm.StripsEntries.FirstOrDefault()?.Vm;
        if (studentVm is null || studentVm.AccessibleFacilities.Count == 0)
        {
            submenu.Items.Add(new MenuItem { Header = "(No accessible facilities)", IsEnabled = false });
            return;
        }

        // Facilities that already have a tab stay in the list: picking one
        // opens a second independent view of that facility (each view keeps
        // its own selected bay), matching the browser client's ability to
        // open the same facility in two windows.
        foreach (AccessibleFacilityDto facility in studentVm.AccessibleFacilities)
        {
            var item = new MenuItem { Header = FacilityMenuHeader(facility), Tag = facility };
            item.Click += async (_, _) =>
            {
                if (item.Tag is Services.AccessibleFacilityDto f)
                {
                    await vm.OpenStripsEntryForFacilityAsync(f.FacilityId);
                }
            };
            submenu.Items.Add(item);
        }
    }

    // ── vTDLS entries: tabs, pop-out windows, View menu ───────
    //
    // One-for-one mirror of the Strips block above. Kept in lockstep so a
    // refactor to one applies the same shape to the other.

    private readonly Dictionary<VTdlsDockEntryViewModel, TabItem> _tdlsTabItems = [];
    private readonly Dictionary<VTdlsDockEntryViewModel, VTdlsViewWindow> _tdlsWindows = [];

    internal IReadOnlyDictionary<VTdlsDockEntryViewModel, VTdlsViewWindow> TdlsWindows => _tdlsWindows;

    private void WireTdlsEntryWindows(MainViewModel vm)
    {
        foreach (VTdlsDockEntryViewModel entry in vm.TdlsEntries)
        {
            AttachTdlsEntry(vm, entry);
        }
        vm.TdlsEntries.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
            {
                foreach (VTdlsDockEntryViewModel added in e.NewItems)
                {
                    AttachTdlsEntry(vm, added);
                }
            }
            if (e.OldItems is not null)
            {
                foreach (VTdlsDockEntryViewModel removed in e.OldItems)
                {
                    DetachTdlsEntry(removed);
                }
            }
            RebuildTdlsSubmenu(vm);
        };
        RebuildTdlsSubmenu(vm);
    }

    private void AttachTdlsEntry(MainViewModel vm, VTdlsDockEntryViewModel entry)
    {
        TabControl? tabControl = this.FindControl<TabControl>("MainTabControl");
        if (tabControl is not null)
        {
            var tab = new TabItem
            {
                Header = entry.TabTitle,
                Content = new VTdlsView { DataContext = entry.Vm },
                IsVisible = !entry.IsPoppedOut,
            };
            _tdlsTabItems[entry] = tab;
            tabControl.Items.Add(tab);
        }

        entry.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(VTdlsDockEntryViewModel.IsPoppedOut):
                    if (entry.IsPoppedOut)
                    {
                        OpenTdlsEntryWindow(vm, entry);
                    }
                    else
                    {
                        CloseTdlsEntryWindow(entry);
                    }
                    if (_tdlsTabItems.TryGetValue(entry, out TabItem? t))
                    {
                        t.IsVisible = !entry.IsPoppedOut;
                    }
                    RebuildTdlsSubmenu(vm);
                    break;
                case nameof(VTdlsDockEntryViewModel.TabTitle):
                    if (_tdlsTabItems.TryGetValue(entry, out TabItem? titleTab))
                    {
                        titleTab.Header = entry.TabTitle;
                    }
                    if (_tdlsWindows.TryGetValue(entry, out VTdlsViewWindow? titleWindow))
                    {
                        titleWindow.SetWindowTitle(entry.TabTitle);
                    }
                    RebuildTdlsSubmenu(vm);
                    break;
            }
        };

        if (entry.IsPoppedOut)
        {
            OpenTdlsEntryWindow(vm, entry);
        }
    }

    private void DetachTdlsEntry(VTdlsDockEntryViewModel entry)
    {
        CloseTdlsEntryWindow(entry);
        if (_tdlsTabItems.Remove(entry, out TabItem? tab))
        {
            TabControl? tabControl = this.FindControl<TabControl>("MainTabControl");
            tabControl?.Items.Remove(tab);
        }
    }

    private void OpenTdlsEntryWindow(MainViewModel vm, VTdlsDockEntryViewModel entry)
    {
        if (_tdlsWindows.ContainsKey(entry))
        {
            return;
        }
        var window = new VTdlsViewWindow(vm.Preferences, entry.Vm.FacilityId, entry.TabTitle) { DataContext = entry.Vm };
        _tdlsWindows[entry] = window;
        window.Closing += (_, _) =>
        {
            // Remove BEFORE flipping the flag — the setter synchronously re-enters
            // CloseTdlsEntryWindow, which must miss the dictionary and no-op instead of
            // re-Closing the window currently inside its own Closing event.
            _tdlsWindows.Remove(entry);
            if (!IsClosingFromShutdown(_isMainWindowClosing))
            {
                entry.IsPoppedOut = false;
            }
        };
        window.Show();
    }

    private void CloseTdlsEntryWindow(VTdlsDockEntryViewModel entry)
    {
        if (_tdlsWindows.TryGetValue(entry, out VTdlsViewWindow? window))
        {
            _tdlsWindows.Remove(entry);
            window.Close();
        }
    }

    private void RebuildTdlsSubmenu(MainViewModel vm)
    {
        MenuItem? submenu = this.FindControl<MenuItem>("TdlsSubmenu");
        if (submenu is null)
        {
            return;
        }

        var items = new List<object>();
        foreach (VTdlsDockEntryViewModel entry in vm.TdlsEntries)
        {
            var popOut = new MenuItem
            {
                Header = $"Pop out {entry.TabTitle}",
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = entry.IsPoppedOut,
                Tag = entry,
            };
            popOut.Click += (_, _) =>
            {
                if (popOut.Tag is VTdlsDockEntryViewModel e)
                {
                    e.IsPoppedOut = !e.IsPoppedOut;
                }
            };
            items.Add(popOut);

            if (!entry.IsStudentEntry)
            {
                var close = new MenuItem { Header = $"Close {entry.TabTitle}", Tag = entry };
                close.Click += (_, _) =>
                {
                    if (close.Tag is VTdlsDockEntryViewModel e)
                    {
                        vm.CloseTdlsEntryCommand.Execute(e);
                    }
                };
                items.Add(close);
            }
        }
        items.Add(new Separator());
        var newTabItem = new MenuItem { Header = "_New vTDLS tab…" };
        newTabItem.Items.Add(new MenuItem { Header = "(Loading...)", IsEnabled = false });
        newTabItem.SubmenuOpened += OnNewTdlsTabSubmenuOpened;
        items.Add(newTabItem);

        submenu.ItemsSource = items;
    }

    private void OnNewTdlsTabSubmenuOpened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem submenu || DataContext is not MainViewModel vm)
        {
            return;
        }
        submenu.Items.Clear();

        VTdlsViewModel? studentVm = vm.TdlsEntries.FirstOrDefault()?.Vm;
        if (studentVm is null || studentVm.AccessibleFacilities.Count == 0)
        {
            submenu.Items.Add(new MenuItem { Header = "(No vTDLS facilities this position can open)", IsEnabled = false });
            return;
        }

        var existingIds = vm.TdlsEntries.Select(x => x.Vm.FacilityId).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(System.StringComparer.Ordinal);
        int added = 0;
        foreach (AccessibleFacilityDto facility in studentVm.AccessibleFacilities)
        {
            if (existingIds.Contains(facility.FacilityId))
            {
                continue;
            }
            var item = new MenuItem { Header = FacilityMenuHeader(facility), Tag = facility };
            item.Click += async (_, _) =>
            {
                if (item.Tag is Services.AccessibleFacilityDto f)
                {
                    await vm.OpenTdlsEntryForFacilityAsync(f.FacilityId);
                }
            };
            submenu.Items.Add(item);
            added++;
        }

        if (added == 0)
        {
            submenu.Items.Add(new MenuItem { Header = "(All accessible facilities already open)", IsEnabled = false });
        }
    }

    private void OpenDataGridWindow(MainViewModel vm)
    {
        _dataGridWindow = new DataGridWindow(vm.Preferences) { DataContext = vm };
        _dataGridWindow.Closing += OnDataGridWindowClosing;
        _dataGridWindow.Show();

        DataGridView? popOutView = _dataGridWindow.FindControl<DataGridView>("PopOutDataGridView");
        DataGrid? popOutGrid = popOutView?.GetDataGrid();
        if (popOutGrid is not null)
        {
            SetupDataGrid(popOutGrid, vm);
        }
    }

    private void CloseDataGridWindow()
    {
        if (_dataGridWindow is not null)
        {
            _dataGridWindow.Closing -= OnDataGridWindowClosing;
            _dataGridWindow.Close();
            _dataGridWindow = null;
        }
    }

    private void OpenGroundViewWindow(MainViewModel vm)
    {
        _groundViewWindow = new GroundViewWindow(vm.Preferences, "GroundView", "Ground View") { DataContext = vm };
        _groundViewWindow.SetViewModel(vm.Ground);
        _groundViewWindow.Closing += OnGroundViewWindowClosing;
        _groundViewWindow.Show();
    }

    private void CloseGroundViewWindow()
    {
        if (_groundViewWindow is not null)
        {
            _groundViewWindow.Closing -= OnGroundViewWindowClosing;
            _groundViewWindow.Close();
            _groundViewWindow = null;
        }
    }

    // One window per extra Ground View instance (#2, #3, …). The docked view and its pop-out are
    // instance #1 and stay in _groundViewWindow. Keyed by the instance record so the
    // collection-changed handler can find the window a removed instance owned.
    private readonly Dictionary<GroundViewInstance, GroundViewWindow> _extraGroundWindows = [];

    // Each window's Closing handler, kept so the programmatic close path can unsubscribe before calling
    // Close() — the handler would otherwise report a close the view-model itself just ordered.
    private readonly Dictionary<GroundViewInstance, EventHandler<WindowClosingEventArgs>> _extraGroundClosingHandlers = [];

    // Test hooks — same rationale as StripsWindows above.
    internal IReadOnlyDictionary<GroundViewInstance, GroundViewWindow> ExtraGroundWindows => _extraGroundWindows;

    /// <summary>
    /// Materializes a window for every extra view instance the view-model already holds (the startup
    /// restore from preferences runs in the MainViewModel constructor, before this window exists) and
    /// keeps window set and instance collection in step from then on.
    /// </summary>
    private void WireViewInstanceWindows(MainViewModel vm)
    {
        foreach (GroundViewInstance instance in vm.ExtraGroundViews)
        {
            OpenExtraGroundWindow(vm, instance);
        }

        vm.ExtraGroundViews.CollectionChanged += (_, e) => OnExtraGroundViewsChanged(vm, e);
    }

    private void OnExtraGroundViewsChanged(MainViewModel vm, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (GroundViewInstance? instance in _extraGroundWindows.Keys.ToList())
            {
                CloseExtraGroundWindow(instance);
            }

            return;
        }

        if (e.OldItems is not null)
        {
            foreach (GroundViewInstance removed in e.OldItems)
            {
                CloseExtraGroundWindow(removed);
            }
        }

        if (e.NewItems is not null)
        {
            foreach (GroundViewInstance added in e.NewItems)
            {
                OpenExtraGroundWindow(vm, added);
            }
        }
    }

    private void OpenExtraGroundWindow(MainViewModel vm, GroundViewInstance instance)
    {
        if (_extraGroundWindows.ContainsKey(instance))
        {
            return;
        }

        var window = new GroundViewWindow(vm.Preferences, instance.GeometryKey, instance.Title) { DataContext = vm };
        window.SetViewModel(instance.Vm);
        void onClosing(object? _1, WindowClosingEventArgs _2)
        {
            // Remove first, then notify: the view-model's removal reaches CloseExtraGroundWindow, which then finds no window
            // left to close a second time.
            _extraGroundWindows.Remove(instance);
            _extraGroundClosingHandlers.Remove(instance);
            if (!IsClosingFromShutdown(_isMainWindowClosing))
            {
                vm.CloseExtraGroundView(instance);
            }
        }
        _extraGroundWindows[instance] = window;
        _extraGroundClosingHandlers[instance] = onClosing;
        window.Closing += onClosing;
        window.Show();
    }

    private void CloseExtraGroundWindow(GroundViewInstance instance)
    {
        if (!_extraGroundWindows.Remove(instance, out GroundViewWindow? window))
        {
            return;
        }

        if (_extraGroundClosingHandlers.Remove(instance, out EventHandler<WindowClosingEventArgs>? handler))
        {
            window.Closing -= handler;
        }

        window.Close();
    }

    private void OpenControllersWindow(MainViewModel vm)
    {
        _controllersWindow = new ControllersWindow(vm.Preferences) { DataContext = vm };
        _controllersWindow.Closing += OnControllersWindowClosing;
        _controllersWindow.Show();
        _ = vm.RefreshOnlineControllersCommand.ExecuteAsync(null);
    }

    private void CloseControllersWindow()
    {
        if (_controllersWindow is not null)
        {
            _controllersWindow.Closing -= OnControllersWindowClosing;
            _controllersWindow.Close();
            _controllersWindow = null;
        }
    }

    private void OpenMetarWindow(MainViewModel vm)
    {
        _metarWindow = new MetarWindow(vm.Preferences) { DataContext = vm };
        _metarWindow.Closing += OnMetarWindowClosing;
        _metarWindow.Show();
    }

    private void CloseMetarWindow()
    {
        if (_metarWindow is not null)
        {
            _metarWindow.Closing -= OnMetarWindowClosing;
            _metarWindow.Close();
            _metarWindow = null;
        }
    }

    // Pop-out close handlers revert the dock flag only when the user closed *this* window
    // manually. During app shutdown (X-button on MainWindow, File > Exit, Velopack restart,
    // CancelKeyPress) the pop-outs are closed by the framework and the persisted "popped
    // out" flag must survive so the next launch restores the same layout. The local
    // _isMainWindowClosing flag covers X-button-on-MainWindow; AppLifetime.IsShuttingDown
    // covers every other shutdown path that may close pop-outs before MainWindow.OnClosing
    // has a chance to fire.
    private static bool IsClosingFromShutdown(bool isMainWindowClosing) => isMainWindowClosing || AppLifetime.IsShuttingDown;

    // Each handler clears its window field BEFORE flipping the VM pop-out flag: the flag setter
    // raises PropertyChanged synchronously on this same call stack, which re-enters
    // HandleXxxPopOut → CloseXxxWindow. With the field already null that re-entry no-ops; with it
    // still set it would call Close() on the very window currently inside its own Closing event.

    private void OnTerminalWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _terminalWindow = null;
        if (!IsClosingFromShutdown(_isMainWindowClosing) && DataContext is MainViewModel vm)
        {
            vm.IsTerminalPoppedOut = false;
        }
    }

    private void OnDataGridWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _dataGridWindow = null;
        if (!IsClosingFromShutdown(_isMainWindowClosing) && DataContext is MainViewModel vm)
        {
            vm.IsDataGridPoppedOut = false;
        }
    }

    private void OnGroundViewWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _groundViewWindow = null;
        if (!IsClosingFromShutdown(_isMainWindowClosing) && DataContext is MainViewModel vm)
        {
            vm.IsGroundViewPoppedOut = false;
        }
    }

    private void OnControllersWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _controllersWindow = null;
        if (!IsClosingFromShutdown(_isMainWindowClosing) && DataContext is MainViewModel vm)
        {
            vm.IsControllersPoppedOut = false;
        }
    }

    private void OnMetarWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _metarWindow = null;
        if (!IsClosingFromShutdown(_isMainWindowClosing) && DataContext is MainViewModel vm)
        {
            vm.IsMetarPoppedOut = false;
        }
    }

    private void RefreshRecentScenariosEnabled(MainViewModel vm)
    {
        MenuItem? recentItem = this.FindControl<MenuItem>("RecentScenariosMenuItem");
        recentItem?.IsEnabled = vm.IsInRoom && vm.Preferences.RecentScenarios.Count > 0;
    }

    private void RefreshRecentMenusEnabled(MainViewModel vm)
    {
        MenuItem? recentScenarios = this.FindControl<MenuItem>("RecentScenariosMenuItem");
        recentScenarios?.IsEnabled = vm.IsInRoom && vm.Preferences.RecentScenarios.Count > 0;

        MenuItem? recentWeather = this.FindControl<MenuItem>("RecentWeatherMenuItem");
        recentWeather?.IsEnabled = vm.IsInRoom && vm.Preferences.RecentWeatherFiles.Count > 0;
    }

    private async void OnLoadScenarioClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var window = new LoadScenarioWindow(vm.Preferences, FilePickerFactory.Create, ArtccTabSources.For(vm.Connection, [.. vm.PermittedArtccs]));
        ScenarioLoadResult? result = await DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, this);
        // A Remove in the dialog can empty the list even when the user then cancels, so refresh unconditionally.
        RefreshRecentScenariosEnabled(vm);
        if (result is null)
        {
            return;
        }

        // The window's layout overrides apply to this load only; every other entry point passes none.
        if (result.FilePath is not null)
        {
            await vm.LoadScenarioFileAsync(result.FilePath, result.LayoutOverrides);
        }
        else if (result.ApiScenarioId is not null)
        {
            await LoadScenarioFromApiAsync(vm, result.ApiScenarioId, result.ApiScenarioName, result.LayoutOverrides);
        }
    }

    private void WireLiveSessionBadge()
    {
        Border? badge = this.FindControl<Border>("LiveSessionBadge");
        if (badge is null)
        {
            return;
        }

        badge.PointerPressed += async (_, _) =>
        {
            if (DataContext is not MainViewModel vm || !vm.IsLiveSession)
            {
                return;
            }

            await vm.RefreshLiveTrafficWindowAsync();
            var flyout = new LiveTrafficDvrFlyout(vm);
            flyout.ShowAt(badge);
        };
    }

    private async void OnStartLiveSessionClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var window = new LiveSessionWindow(vm.Preferences, LiveSessionSources.For(vm.Connection, [.. vm.PermittedArtccs]));
        LiveSessionChoice? choice = await DialogPresenter.ShowModalAsync<LiveSessionChoice?>(window, this);
        if (choice is null)
        {
            return;
        }

        await vm.StartLiveSessionAsync(choice);
    }

    private void OnRecentScenariosSubmenuOpened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || DataContext is not MainViewModel vm)
        {
            return;
        }

        PopulateRecentScenarios(menu, vm);
    }

    /// <summary>
    /// Fills the View → Layout submenu: one item per saved layout (click applies it), then the fixed items to save the
    /// current arrangement, apply rows from another scenario's views or a saved layout, manage layouts and reset the
    /// aircraft-list columns. Re-run on <see cref="UserPreferences.LayoutsChanged"/>.
    /// </summary>
    private void PopulateLayoutMenu(MenuItem menu, MainViewModel vm)
    {
        menu.Items.Clear();

        IReadOnlyList<SavedLayout> layouts = vm.Preferences.Layouts;
        if (layouts.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(No saved layouts)", IsEnabled = false });
        }

        foreach (SavedLayout layout in layouts)
        {
            var item = new MenuItem { Header = layout.Name, Tag = layout.Name };
            item.Click += async (_, e) =>
            {
                if (e.Source is MenuItem clicked && clicked.Tag is string name)
                {
                    await ApplyLayoutByNameAsync(vm, name);
                }
            };
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());

        string? loaded = vm.Preferences.LoadedLayoutName;
        var quickSaveItem = new MenuItem { Header = loaded is null ? "Save layout" : $"Save layout \"{loaded}\"", IsEnabled = loaded is not null };
        quickSaveItem.Click += (_, _) =>
        {
            if (vm.Preferences.LoadedLayoutName is { } name)
            {
                SaveCurrentOverLayout(vm, name, null);
            }
        };
        menu.Items.Add(quickSaveItem);

        var saveItem = new MenuItem { Header = "Save current as layout…" };
        saveItem.Click += async (_, _) => await OnSaveCurrentLayoutAsync(vm);
        menu.Items.Add(saveItem);

        var fromScenarioItem = new MenuItem { Header = "From this scenario's views…" };
        fromScenarioItem[!IsEnabledProperty] = new Avalonia.Data.Binding(nameof(MainViewModel.HasScenario));
        fromScenarioItem.Click += async (_, _) => await OnApplyFromScenarioViewsAsync(vm);
        menu.Items.Add(fromScenarioItem);

        var manageItem = new MenuItem { Header = "Manage layouts…" };
        manageItem.Click += async (_, _) => await OnManageLayoutsAsync(vm);
        menu.Items.Add(manageItem);

        menu.Items.Add(new MenuItem { Header = "Reset aircraft list columns", Command = vm.ResetGridLayoutCommand });
    }

    private async System.Threading.Tasks.Task OnSaveCurrentLayoutAsync(MainViewModel vm)
    {
        IEnumerable<string> existing = vm.Preferences.Layouts.Select(p => p.Name);
        var dlg = new SaveLayoutDialog(existing, null, false);
        await DialogPresenter.ShowModalAsync(dlg, this);

        if (string.IsNullOrWhiteSpace(dlg.LayoutName))
        {
            return;
        }

        SaveCurrentOverLayout(vm, dlg.LayoutName, null);
    }

    /// <summary>
    /// Captures the current arrangement over the saved layout with this name, makes it the loaded layout and shows the
    /// status text, by default <c>Saved layout "&lt;name&gt;"</c> with the saved (trimmed) name. Used by the View &gt; Layout
    /// named save, Save current as layout… and Manage layouts' Update from current.
    /// </summary>
    private void SaveCurrentOverLayout(MainViewModel vm, string name, string? statusText)
    {
        SavedLayout layout = _layoutService.CaptureCurrent(name, vm);
        vm.Preferences.SaveLayout(layout);
        vm.Preferences.SetLoadedLayout(layout.Name);
        vm.StatusText = statusText ?? $"Saved layout \"{layout.Name}\"";
    }

    private async System.Threading.Tasks.Task OnManageLayoutsAsync(MainViewModel vm)
    {
        var dlg = new ManageLayoutsDialog(vm.Preferences);
        await DialogPresenter.ShowModalAsync(dlg, this);

        switch (dlg.Action)
        {
            case ManageLayoutsAction.Apply when dlg.SelectedLayoutName is { } name:
                await ApplyLayoutByNameAsync(vm, name);
                break;
            case ManageLayoutsAction.UpdateFromCurrent when dlg.SelectedLayoutName is { } name:
                SaveCurrentOverLayout(vm, name, $"Updated layout \"{name}\" from current arrangement");
                break;
        }
    }

    private async System.Threading.Tasks.Task ApplyLayoutByNameAsync(MainViewModel vm, string name)
    {
        SavedLayout? layout = vm.Preferences.GetLayout(name);
        if (layout is null)
        {
            vm.StatusText = $"Layout \"{name}\" not found";
            return;
        }

        string notes = await ApplyLayoutAsync(vm, layout, ViewSettingsCopyCatalog.AllLayoutKeys(layout));
        vm.Preferences.SetLoadedLayout(layout.Name);
        vm.StatusText = $"Applied layout \"{name}\"{notes}";
    }

    /// <summary>
    /// Applies the selected rows of a layout — every row for a whole-layout apply, the checked ones from the apply
    /// dialog. Row keys are <see cref="ViewSettingsCopyCatalog"/>'s; an unselected row leaves its state as it is.
    /// </summary>
    /// <returns>Status-line notes on the parts that could not take effect (deleted favorite sets, unavailable tabs), or empty.</returns>
    public async System.Threading.Tasks.Task<string> ApplyLayoutAsync(MainViewModel vm, SavedLayout layout, IReadOnlySet<string> selected)
    {
        string prefix = ViewSettingsCopyCatalog.LayoutGeometryKeyPrefix;
        var geometryKeys = new HashSet<string>(selected.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Select(k => k[prefix.Length..]));
        bool includeGrid = selected.Contains(ViewSettingsCopyCatalog.LayoutColumnsKey);

        // Pre-stamp the per-window geometry and grid preferences, so any pop-out the apply opens reads them on construction.
        _layoutService.StagePreferences(layout, geometryKeys, includeGrid);

        string notes = selected.Contains(ViewSettingsCopyCatalog.LayoutFavoriteSetsKey) ? ApplyFavoriteSets(vm, layout) : "";

        // Layout apply activates windows in a deliberate order — a concurrent
        // group-raise (triggered by any of these activations) would scramble it.
        WindowGroupRaiser.IsSuspended = true;
        try
        {
            // Flip the pop-out toggles. The OnIs*PoppedOutChanged handlers on
            // MainViewModel + OnViewModelPropertyChanged here will create or
            // destroy the corresponding pop-out windows. New windows read the
            // freshly-staged geometry preferences on construction.
            ApplyPopoutFlags(vm, layout, selected);
            ApplyTerminalSplitRatio(vm, layout, selected);
            ApplyFavoritesLayoutState(vm, layout, selected);
            ApplyRundownsLayoutState(vm, layout, selected);
            // Open/close the extra Scope/Ground windows the layout captured before the geometry push
            // below, so each new window's helper is already in the ActiveHelpers registry by then.
            ApplyExtraViews(vm, layout, selected);
            if (selected.Contains(ViewSettingsCopyCatalog.LayoutOpenTabsKey))
            {
                IReadOnlyList<string> skippedTabs = await LayoutService.ApplyOpenTabsAsync(layout, vm);
                if (skippedTabs.Count > 0)
                {
                    notes += $" (tabs no longer available: {string.Join(", ", skippedTabs)})";
                }
            }

            // Defer geometry push and grid-layout apply so any windows that were
            // just opened by the toggle flips above have actually entered the
            // ActiveHelpers registry. Without the Post, the helpers list still
            // reflects pre-flip state.
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (WindowGeometryHelper helper in WindowGeometryHelper.GetActiveHelpers())
                {
                    if (
                        geometryKeys.Contains(helper.WindowName)
                        && layout.WindowGeometries.TryGetValue(helper.WindowName, out SavedWindowGeometry? geo)
                    )
                    {
                        helper.ApplyGeometry(geo);
                    }
                }

                if (includeGrid && layout.DataGridLayout is not null)
                {
                    ApplyGridLayoutToLiveGrids(vm);
                }

                ReclaimFocusAfterLayoutApply();
            });
        }
        finally
        {
            WindowGroupRaiser.IsSuspended = false;
        }

        return notes;
    }

    /// <summary>
    /// Loads exactly the favorite sets the layout captured and restores its bar order and whether Global shows
    /// (<see cref="SavedLayout.ShowGlobalFavoriteSet"/>), each only when the layout saved it: a layout saved before favorite
    /// sets (or their order, or the Global switch) existed (null) leaves that part untouched. Loaded ids
    /// whose set has since been deleted are skipped at compose time; the returned note surfaces those so the user knows
    /// why part of the layout did not take effect. The order's entries are never counted, being normalized on read.
    /// </summary>
    public static string ApplyFavoriteSets(MainViewModel vm, SavedLayout layout)
    {
        if ((layout.LoadedFavoriteSetIds is null) && (layout.FavoriteSetOrder is null) && (layout.ShowGlobalFavoriteSet is null))
        {
            return "";
        }

        if (layout.FavoriteSetOrder is { } order)
        {
            vm.Preferences.SetFavoriteSetOrder([.. order]);
        }

        if (layout.ShowGlobalFavoriteSet is { } showGlobal)
        {
            vm.Preferences.SetShowGlobalFavoriteSet(showGlobal);
        }

        int missingCount = 0;
        if (layout.LoadedFavoriteSetIds is { } setIds)
        {
            vm.Preferences.SetLoadedFavoriteSets([.. setIds]);
            missingCount = setIds.Count(id => vm.FavoriteStore.GetSet(id) is null);
        }

        vm.RefreshDisplayFavorites();
        return missingCount > 0 ? $" (favorite sets that no longer exist: {missingCount})" : "";
    }

    /// <summary>
    /// Applies the docked terminal's size the layout saved, with its Terminal row, once the pop-out flags are set: only
    /// when the terminal ends up docked, since a popped-out terminal keeps its own window geometry. A layout saved before
    /// the size was captured (null) leaves the current split as it is.
    /// </summary>
    private static void ApplyTerminalSplitRatio(MainViewModel vm, SavedLayout layout, IReadOnlySet<string> selected)
    {
        if (selected.Contains(ViewSettingsCopyCatalog.LayoutTerminalKey) && !vm.IsTerminalPoppedOut && (layout.TerminalSplitRatio is { } ratio))
        {
            vm.TerminalSplitRatio = ratio;
        }
    }

    /// <summary>
    /// Applies a layout's favorites-bar visibility and Favorites Panel open state when selected. Null on either
    /// field means the layout predates that state being captured, so the current state is kept.
    /// </summary>
    private static void ApplyFavoritesLayoutState(MainViewModel vm, SavedLayout layout, IReadOnlySet<string> selected)
    {
        if (selected.Contains(ViewSettingsCopyCatalog.LayoutFavoritesBarKey) && (layout.ShowFavoritesBar is { } showBar))
        {
            vm.ShowFavoritesBar = showBar;
        }

        if (!selected.Contains(ViewSettingsCopyCatalog.LayoutFavoritesPanelKey) || (layout.IsFavoritesPanelOpen is not { } panelOpen))
        {
            return;
        }

        if (panelOpen)
        {
            FavoritesPanelWindow.ShowOrActivate(vm);
        }
        else
        {
            FavoritesPanelWindow.Close(vm);
        }
    }

    /// <summary>
    /// Applies a layout's Rundowns window open state when selected. Null means the layout predates that state being
    /// captured, so the current state is kept.
    /// </summary>
    private static void ApplyRundownsLayoutState(MainViewModel vm, SavedLayout layout, IReadOnlySet<string> selected)
    {
        if (!selected.Contains(ViewSettingsCopyCatalog.LayoutRundownsWindowKey) || (layout.IsRundownsWindowOpen is not { } open))
        {
            return;
        }

        if (open)
        {
            RundownsWindow.ShowOrActivate(vm);
        }
        else
        {
            RundownsWindow.Close(vm);
        }
    }

    /// <summary>
    /// Flips the selected ones of the pop-out view toggles a layout captures, the Scope's among them. The MainViewModel
    /// property-changed handlers create or destroy the matching pop-out windows, so every apply path must route
    /// through here or a layout silently leaves some of them open or closed.
    /// </summary>
    private static void ApplyPopoutFlags(MainViewModel vm, SavedLayout layout, IReadOnlySet<string> selected)
    {
        if (selected.Contains(ViewSettingsCopyCatalog.LayoutTerminalKey))
        {
            vm.IsTerminalPoppedOut = layout.IsTerminalPoppedOut;
        }

        if (selected.Contains(ViewSettingsCopyCatalog.LayoutAircraftListKey))
        {
            vm.IsDataGridPoppedOut = layout.IsDataGridPoppedOut;
        }

        if (selected.Contains(ViewSettingsCopyCatalog.LayoutGroundKey))
        {
            vm.IsGroundViewPoppedOut = layout.IsGroundViewPoppedOut;
        }

        ApplyScopePopOut(vm, layout, selected);

        if (selected.Contains(ViewSettingsCopyCatalog.LayoutControllersKey))
        {
            vm.IsControllersPoppedOut = layout.IsControllersPoppedOut;
        }

        if (selected.Contains(ViewSettingsCopyCatalog.LayoutMetarKey))
        {
            vm.IsMetarPoppedOut = layout.IsMetarPoppedOut;
        }
    }

    // A layout saved before the Scope was a layout part has no Scope pop-out state and leaves the Scope as it is.
    private static void ApplyScopePopOut(MainViewModel vm, SavedLayout layout, IReadOnlySet<string> selected)
    {
        if (selected.Contains(ViewSettingsCopyCatalog.LayoutScopeKey) && (layout.IsScopePoppedOut is { } scopePoppedOut))
        {
            vm.IsScopePoppedOut = scopePoppedOut;
        }
    }

    /// <summary>
    /// Opens and closes the extra Scope and Ground windows to match the layout, for each kind selected. A kind not
    /// selected is left as it stands, and a layout saved before the Scope was a layout part leaves the Scope windows alone.
    /// </summary>
    private static void ApplyExtraViews(MainViewModel vm, SavedLayout layout, IReadOnlySet<string> selected)
    {
        if (selected.Contains(ViewSettingsCopyCatalog.LayoutExtraScopeKey) && (layout.ExtraScopeViews is { } scopes))
        {
            vm.ReconcileExtraScopeViews(scopes);
        }

        if (!selected.Contains(ViewSettingsCopyCatalog.LayoutExtraGroundKey))
        {
            return;
        }

        vm.ReconcileExtraViews(layout.ExtraGroundViews);
    }

    /// <summary>
    /// Returns keyboard focus to the main window after a layout-apply sweep has
    /// activated each pop-out in turn, so focus ends where the user triggered the
    /// apply while the pop-outs stay raised. Skipped when the layout itself put
    /// the main window in a minimized state, and in automation mode, which never activates a window.
    /// </summary>
    private void ReclaimFocusAfterLayoutApply()
    {
        if (!AutomationGate.SuppressActivation && (WindowState != WindowState.Minimized))
        {
            Activate();
        }
    }

    /// <summary>
    /// Re-runs the column-restore path on whichever DataGrid instances are
    /// currently materialized. Both the embedded grid (always present) and
    /// the popped-out grid (present when DataGridWindow is open) share their
    /// column-key set; resetting then re-restoring keeps both consistent so a
    /// later pop-out toggle doesn't flash the previous layout.
    /// </summary>
    private void ApplyGridLayoutToLiveGrids(MainViewModel vm)
    {
        DataGrid? embedded = this.FindControl<DataGridView>("EmbeddedDataGridView")?.GetDataGrid();
        if (embedded is not null)
        {
            ResetGridVisibility(embedded);
            RestoreGridLayout(embedded, vm.Preferences);
        }

        DataGrid? popOut = _dataGridWindow?.FindControl<DataGridView>("PopOutDataGridView")?.GetDataGrid();
        if (popOut is not null)
        {
            ResetGridVisibility(popOut);
            RestoreGridLayout(popOut, vm.Preferences);
        }
    }

    private void ResetGridVisibility(DataGrid grid)
    {
        _restoringGrid = true;
        try
        {
            foreach (DataGridColumn? col in grid.Columns)
            {
                col.IsVisible = true;
                col.Width = DataGridLength.Auto;
            }
        }
        finally
        {
            _restoringGrid = false;
        }
    }

    private void PopulateRecentScenarios(MenuItem menu, MainViewModel vm)
    {
        menu.Items.Clear();
        IReadOnlyList<RecentScenario> recent = vm.Preferences.RecentScenarios;
        if (recent.Count == 0 || !vm.IsInRoom)
        {
            menu.IsEnabled = false;
            menu.Items.Add(new MenuItem { Header = recent.Count == 0 ? "(No recent scenarios)" : "(Join a room first)", IsEnabled = false });
            return;
        }

        menu.IsEnabled = true;
        foreach (RecentScenario entry in recent)
        {
            string header = entry.IsApi ? entry.Name : $"(Local) {entry.Name}";
            var item = new MenuItem { Header = header, Tag = entry };
            item.Click += OnRecentScenarioClick;
            ToolTip.SetTip(item, entry.IsApi ? $"API: {entry.ApiId}" : entry.FilePath);
            menu.Items.Add(item);
        }
    }

    private async void OnNewGroundWindowClick(object? sender, RoutedEventArgs e) =>
        await OpenExtraViewAsync("New Ground Window", (vm, airportId) => vm.OpenExtraGroundView(airportId));

    /// <summary>
    /// Asks which airport the new Ground window is based on, then opens it. A second view has no
    /// scenario-inferred target, so the picker offers the ARTCC's airports with the scenario's primary
    /// preselected and accepts any airport the navigation database knows.
    /// </summary>
    private async System.Threading.Tasks.Task OpenExtraViewAsync(string title, Action<MainViewModel, string> open)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        try
        {
            IReadOnlyList<string> airports = await vm.GetArtccAirportIdsAsync();
            var dialog = new ExtraViewAirportDialog(title, airports, vm.DefaultExtraViewAirportId, vm.IsKnownAirport);
            await DialogPresenter.ShowModalAsync(dialog, this);
            if (dialog.AirportId is { } airportId)
            {
                open(vm, airportId);
            }
        }
        catch (Exception ex)
        {
            Log.Failed(ex, title);
            vm.StatusText = $"{title} failed: {ex.Message}";
        }
    }

    private async System.Threading.Tasks.Task OnApplyFromScenarioViewsAsync(MainViewModel vm)
    {
        if (vm.ActiveScenarioId is null)
        {
            return;
        }

        var context = new ApplyLayoutContext
        {
            Preferences = vm.Preferences,
            CurrentScenarioId = vm.ActiveScenarioId,
            CurrentScenarioName = vm.ActiveScenarioName ?? vm.ActiveScenarioId,
            CurrentAirport = vm.ActiveScenarioPrimaryAirportId,
            CurrentGround = vm.Ground.CaptureSettings(),
            CurrentLayout = _layoutService.CaptureCurrent("(current)", vm),
        };

        var dlg = new ApplyLayoutDialog(context);
        await DialogPresenter.ShowModalAsync(dlg, this);
        if (!dlg.Confirmed || dlg.SourceId is null)
        {
            return;
        }

        if (dlg.SourceKind == LayoutSourceKind.Scenario)
        {
            ApplyScenarioViewCopy(vm, dlg.SourceId, dlg.SelectedKeys);
            return;
        }

        SavedLayout? layout = vm.Preferences.GetLayout(dlg.SourceId);
        if (layout is null)
        {
            vm.StatusText = $"Layout \"{dlg.SourceId}\" not found";
            return;
        }

        string notes = await ApplyLayoutAsync(vm, layout, new HashSet<string>(dlg.SelectedKeys));
        vm.StatusText = $"Applied layout \"{layout.Name}\" in part ({dlg.SelectedKeys.Count} of its items){notes}";
    }

    private static void ApplyScenarioViewCopy(MainViewModel vm, string sourceScenarioId, IReadOnlyList<string> selectedKeys)
    {
        var selected = new HashSet<string>(selectedKeys);
        UserPreferences prefs = vm.Preferences;

        SavedGroundSettings? sourceGround = prefs.GetGroundSettings(sourceScenarioId);
        if (sourceGround is not null && ViewSettingsCopyCatalog.GroundGroups.Any(g => selected.Contains(g.Key)))
        {
            SavedGroundSettings merged = vm.Ground.CaptureSettings();
            foreach (GroundCopyGroup group in ViewSettingsCopyCatalog.GroundGroups)
            {
                if (selected.Contains(group.Key))
                {
                    group.Copy(sourceGround, merged);
                }
            }

            vm.Ground.ApplyCopiedSettings(merged);
        }

        vm.StatusText = $"Copied view settings from the selected scenario (groups: {selected.Count})";
    }

    private async void OnRecentScenarioClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: RecentScenario entry } || DataContext is not MainViewModel vm)
        {
            return;
        }

        if (entry.IsApi)
        {
            // A Recent Scenarios load applies no layout override, whatever the Load Scenario window last picked.
            await LoadScenarioFromApiAsync(vm, entry.ApiId!, entry.Name, []);
        }
        else
        {
            if (!File.Exists(entry.FilePath))
            {
                vm.StatusText = $"File not found: {entry.FilePath}";
                return;
            }

            // A Recent Scenarios load applies no layout override, whatever the Load Scenario window last picked.
            await vm.LoadScenarioFileAsync(entry.FilePath, []);
        }
    }

    private static async Task LoadScenarioFromApiAsync(
        MainViewModel vm,
        string apiScenarioId,
        string? displayName,
        IReadOnlyList<LayoutOverrideFile> layoutOverrides
    )
    {
        vm.StatusText = "Loading scenario…";
        await vm.LoadScenarioFromIdAsync(apiScenarioId, displayName, layoutOverrides);
    }

    private static async Task LoadWeatherFromApiAsync(MainViewModel vm, string apiWeatherId, string? displayName = null)
    {
        vm.StatusText = "Fetching weather…";
        string? json = await TrainingDataService.GetWeatherJsonAsync(apiWeatherId);
        if (json is not null)
        {
            await vm.LoadWeatherFromJsonAsync(json, displayName ?? apiWeatherId, apiWeatherId);
        }
        else
        {
            vm.StatusText = "Could not load that weather: vNAS sent nothing for it. Try again, or load a weather file.";
        }
    }

    private void OnRecentWeatherSubmenuOpened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || DataContext is not MainViewModel vm)
        {
            return;
        }

        PopulateRecentWeather(menu, vm);
    }

    private void PopulateRecentWeather(MenuItem menu, MainViewModel vm)
    {
        menu.Items.Clear();
        IReadOnlyList<RecentWeather> recent = vm.Preferences.RecentWeatherFiles;
        if (recent.Count == 0 || !vm.IsInRoom)
        {
            menu.IsEnabled = false;
            menu.Items.Add(new MenuItem { Header = recent.Count == 0 ? "(No recent weather)" : "(Join a room first)", IsEnabled = false });
            return;
        }

        menu.IsEnabled = true;
        foreach (RecentWeather entry in recent)
        {
            var item = new MenuItem { Header = entry.Name, Tag = entry };
            item.Click += OnRecentWeatherClick;
            ToolTip.SetTip(item, entry.IsApi ? $"API: {entry.ApiId}" : entry.FilePath);
            menu.Items.Add(item);
        }
    }

    private async void OnRecentWeatherClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: RecentWeather entry } || DataContext is not MainViewModel vm)
        {
            return;
        }

        if (entry.IsApi)
        {
            await LoadWeatherFromApiAsync(vm, entry.ApiId!, entry.Name);
            return;
        }

        if (!File.Exists(entry.FilePath))
        {
            vm.StatusText = $"File not found: {entry.FilePath}";
            return;
        }

        await vm.LoadWeatherCommand.ExecuteAsync(entry.FilePath);
    }

    private async void OnLoadWeatherClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var window = new LoadWeatherWindow(vm.Preferences, vm.ActiveArtccId);
        WeatherLoadResult? result = await DialogPresenter.ShowModalAsync<WeatherLoadResult?>(window, this);
        if (result is null)
        {
            return;
        }

        if (result.FilePath is not null)
        {
            await vm.LoadWeatherCommand.ExecuteAsync(result.FilePath);
        }
        else if (result.ApiWeatherId is not null)
        {
            await LoadWeatherFromApiAsync(vm, result.ApiWeatherId, result.ApiWeatherName);
        }
    }

    private async void OnTimelineMarkerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Only act when the pressed visual sits inside a marker template (DataContext =
        // TimelineMarkerVm). Anything else routed up to the overlay — empty marker-rail
        // background, future context-menu surfaces, etc. — gets ignored without setting
        // e.Handled so the event continues to bubble.
        if (e.Source is not Visual visual)
        {
            return;
        }

        Control? control = visual as Control ?? visual.GetVisualAncestors().OfType<Control>().FirstOrDefault();
        while (control is not null)
        {
            if (control.DataContext is TimelineMarkerVm marker)
            {
                if (DataContext is MainViewModel vm)
                {
                    e.Handled = true;
                    await vm.RewindToSeconds(marker.TimeSeconds);
                }
                return;
            }
            control = control.GetVisualParent() as Control;
        }
    }

    private BookmarkNamePrompt? _bookmarkPrompt;

    private async void OnTimelineBookmarkPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual visual)
        {
            return;
        }

        // Right-click opens the tick's ContextMenu (Rename/Delete); only seek on left-click.
        if (!e.GetCurrentPoint(visual).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Control? control = visual as Control ?? visual.GetVisualAncestors().OfType<Control>().FirstOrDefault();
        while (control is not null)
        {
            if (control.DataContext is TimelineBookmarkVm bookmark)
            {
                if (DataContext is MainViewModel vm)
                {
                    e.Handled = true;
                    await vm.RewindToSeconds(bookmark.TimeSeconds);
                }
                return;
            }
            control = control.GetVisualParent() as Control;
        }
    }

    private void OnBookmarkNamePromptRequested(BookmarkNamePrompt prompt)
    {
        _bookmarkPrompt = prompt;
        Popup? popup = this.FindControl<Popup>("BookmarkNamePopup");
        TextBox? textBox = this.FindControl<TextBox>("BookmarkNameText");
        if (popup is null || textBox is null)
        {
            return;
        }

        textBox.Text = prompt.InitialName ?? string.Empty;
        popup.IsOpen = true;
        textBox.Focus();
        textBox.SelectAll();
    }

    private void OnBookmarkNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitBookmarkName();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelBookmarkName();
            e.Handled = true;
        }
    }

    private void OnBookmarkNameSubmit(object? sender, RoutedEventArgs e) => CommitBookmarkName();

    private void OnBookmarkNameCancel(object? sender, RoutedEventArgs e) => CancelBookmarkName();

    // Light-dismiss (clicking away) closes the popup without Save/Cancel; treat it as a cancel so an
    // Add prompt still drops the (unnamed) bookmark, matching the pre-sync "Add always creates" behavior.
    private void OnBookmarkNamePopupClosed(object? sender, EventArgs e)
    {
        BookmarkNamePrompt? prompt = _bookmarkPrompt;
        _bookmarkPrompt = null;
        prompt?.OnCancel();
    }

    private void CommitBookmarkName()
    {
        BookmarkNamePrompt? prompt = _bookmarkPrompt;
        _bookmarkPrompt = null;
        TextBox? textBox = this.FindControl<TextBox>("BookmarkNameText");
        HideBookmarkNamePopup();
        if (prompt is not null)
        {
            string? text = textBox?.Text?.Trim();
            prompt.OnSave(string.IsNullOrEmpty(text) ? null : text);
        }
    }

    private void CancelBookmarkName()
    {
        BookmarkNamePrompt? prompt = _bookmarkPrompt;
        _bookmarkPrompt = null;
        HideBookmarkNamePopup();
        prompt?.OnCancel();
    }

    private void HideBookmarkNamePopup()
    {
        Popup? popup = this.FindControl<Popup>("BookmarkNamePopup");
        popup?.IsOpen = false;
    }

    private async void OnSessionReportClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.IsConnected)
        {
            return;
        }

        if (_sessionReportWindow is { } existing)
        {
            existing.RestoreAndActivate();
            return;
        }

        SessionReportWindow? window = null;
        try
        {
            SessionReportDto? report = await vm.Connection.GetSessionReportAsync();
            if (report is null)
            {
                vm.StatusText = "No session report available";
                return;
            }

            window = new SessionReportWindow(vm.Connection.GetSessionReportAsync, vm.ShowAircraftOnTimelineAsync);
            window.Closed += (_, _) => _sessionReportWindow = null;
            _sessionReportWindow = window;
            new WindowGeometryHelper(window, vm.Preferences, "SessionReport", 1000, 700).Restore();
            await window.StartAsync();
            window.Show();
        }
        catch (Exception ex)
        {
            // Opening the session report failed: log it, and drop the half-built window so a second
            // click retries instead of re-activating a window that never showed.
            Log.FailedToOpenTheSessionReport(ex);
            if (ReferenceEquals(_sessionReportWindow, window))
            {
                _sessionReportWindow = null;
            }

            vm.StatusText = FailureText.CouldNot("open the session report", ex);
        }
    }

    private async void OnExportRoomAsScenarioClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        try
        {
            IReadOnlyList<ScenarioExportFlagDto> flags = await vm.ExportRoomAsScenarioAsync();
            if (flags.Count == 0)
            {
                return;
            }

            var window = new ScenarioExportReviewWindow(flags);
            new WindowGeometryHelper(window, vm.Preferences, "ScenarioExportReview", 480, 360).Restore();
            window.Show(this);
        }
        catch (Exception ex)
        {
            Log.ExportRoomAsScenarioFailed(ex);
            vm.StatusText = FailureText.CouldNot("export the room", ex);
        }
    }

    private void OnDisconnectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        // The bound DisconnectCommand handles the actual disconnect; this
        // handler just stops any in-flight autoconnect retry loop so it
        // doesn't immediately reconnect us.
        _autoConnectCts?.Cancel();

    private async void OnConnectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        // User is taking over connection management — stop any autoconnect
        // retry loop so it can't disconnect the manual connection by racing
        // ServerConnection.ConnectAsync against it.
        _autoConnectCts?.Cancel();

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        ConnectWindow? connectWindow = null;
        var connectVm = new ConnectViewModel(
            vm.Preferences.SavedServers,
            vm.Preferences.LastUsedServerUrl,
            vm.Preferences.UserInitials,
            connectAction: async (url, ct) => (await vm.AttemptConnectAsync(url, ct)).Error,
            saveAction: (servers, lastUrl) => vm.Preferences.SetSavedServers(servers, lastUrl),
            identitySaveAction: initials => vm.Preferences.SetUserInitials(initials),
            closeAction: () => connectWindow?.Close()
        );
        connectWindow = new ConnectWindow(connectVm, vm.Preferences);
        await DialogPresenter.ShowModalAsync(connectWindow, this);
    }

    private async void OnConfigureCrcClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!CrcConfigService.IsCrcInstalled())
        {
            await ShowMessageAsync("CRC is not installed on this computer.");
            return;
        }

        if (CrcConfigService.AreYaatEntriesPresent())
        {
            await ShowMessageAsync("CRC already has YAAT server environments configured.");
            return;
        }

        CrcConfigService.Configure();
        await ShowMessageAsync("YAAT server environments added to CRC. Restart CRC to pick up changes.");
    }

    private async void OnAboutClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var about = new AboutWindow();
        await DialogPresenter.ShowModalAsync(about, this);
    }

    /// <summary>
    /// Help → Check for Updates. Unlike the silent startup check, every outcome gets an answer:
    /// the update offer, an up-to-date confirmation, a pointer to the releases page for builds
    /// Velopack can't update, or the failure reason.
    /// </summary>
    private async void OnCheckForUpdatesClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        UpdateCheckResult result = await vm.RunUpdateCheckAsync();
        switch (result.Outcome)
        {
            case UpdateCheckOutcome.UpdateAvailable:
                await OfferUpdateAsync(vm);
                break;

            case UpdateCheckOutcome.UpToDate:
                await ShowMessageAsync($"You're running the latest version ({BuildInfo.Version}).");
                break;

            case UpdateCheckOutcome.NotInstalled:
                await OfferReleasesPageAsync();
                break;

            case UpdateCheckOutcome.Failed:
                await ShowMessageAsync($"Couldn't check for updates: {result.ErrorMessage}");
                break;
        }
    }

    private async Task OfferUpdateAsync(MainViewModel vm)
    {
        bool accepted = await AskYesNoAsync($"YAAT {vm.UpdateVersion} is available. Download and install it now?");
        if (accepted)
        {
            await vm.UpdateNowCommand.ExecuteAsync(null);
        }
    }

    private async Task OfferReleasesPageAsync()
    {
        bool accepted = await AskYesNoAsync(
            "This build doesn't update itself — it's portable or running from source. Open the releases page to download the latest version?"
        );
        if (accepted)
        {
            UrlLauncher.OpenInBrowser(DocLinks.Releases);
        }
    }

    private async Task<bool> AskYesNoAsync(string message) =>
        await MessageBoxPresenter.ShowStandardAsync(this, "YAAT", message, ButtonEnum.YesNo) == ButtonResult.Yes;

    private void OnCommandCheatsheetClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        string local = Path.Combine(AppContext.BaseDirectory, "command-cheatsheet.html");
        UrlLauncher.OpenInBrowser(File.Exists(local) ? local : DocLinks.CommandCheatsheet);
    }

    private void WireUrlMenuItem(string name, string url)
    {
        MenuItem? item = this.FindControl<MenuItem>(name);
        item?.Click += (_, _) => UrlLauncher.OpenInBrowser(url);
    }

    private async Task ShowMessageAsync(string message) => await MessageBoxPresenter.ShowStandardAsync(this, "YAAT", message, ButtonEnum.Ok);

    private void OnSettingsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.RequestSettings(SettingsSectionId.General);
        }
    }

    private async void OnSettingsRequested(SettingsSectionId? section) => await ShowSettingsDialogAsync(section);

    private async void OnImportExportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        try
        {
            await ImportExportWindow.ShowLiveAsync(this, vm, new HashSet<SettingsItemType>(), ImportExportTab.Export);
        }
        catch (Exception ex)
        {
            Log.ToolsImportExportFailed(ex);
        }
    }

    // An import that applied straight to the preferences reaches the live views as Settings' Apply does, and an imported
    // column layout reaches the open Aircraft List grids.
    private void OnSettingsImported(IReadOnlySet<SettingsItemType> itemTypes)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        ApplyCommittedSettings(vm);
        if (itemTypes.Contains(SettingsItemType.GridLayout))
        {
            ApplyGridLayoutToLiveGrids(vm);
        }
    }

    // The live-traffic status menu's "Live traffic…" opens the session flyout on whichever command input is showing: the
    // docked one, or the popped-out terminal's.
    private void OnLiveTrafficSessionClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        CommandInputView? commandInput;
        if (vm.IsTerminalPoppedOut)
        {
            // The terminal is behind the main window because the user just clicked the main window's status bar.
            _terminalWindow?.RestoreAndActivate();
            commandInput = _terminalWindow?.FindControl<CommandInputView>("CommandInputView");
        }
        else
        {
            commandInput = this.FindControl<CommandInputView>("CommandInputView");
        }

        if (commandInput is null)
        {
            Log.LiveTrafficFoundNoCommandInput();
            return;
        }

        commandInput.OpenSessionFlyout();
    }

    // The element with keyboard focus in the active window (a pop-out when the request came from one), else in this one.
    private IInputElement? FocusedElementOfActiveWindow()
    {
        Window active = OpenWindows.All.FirstOrDefault(window => window.IsActive) ?? this;
        return active.FocusManager?.GetFocusedElement();
    }

    // Puts keyboard focus back where it was before Settings opened, or on the command input when that element is gone or
    // was a menu (Tools › Settings… leaves focus on the menu item that opened it; an element in a popup has no Window
    // as its top level).
    private void RestoreFocusAfterSettings(IInputElement? focused)
    {
        if (
            (focused is Control control)
            && (TopLevel.GetTopLevel(control) is Window { IsVisible: true } window)
            && control.IsEffectivelyVisible
            && control.IsEffectivelyEnabled
            && !IsInMenu(control)
        )
        {
            window.RestoreAndActivate();
            if (control.Focus())
            {
                return;
            }
        }

        Log.TheElementFocusedBeforeSettingsOpened();
        FocusActiveCommandInput();
    }

    private static bool IsInMenu(Control control) =>
        (control.FindLogicalAncestorOfType<MenuBase>(includeSelf: true) is not null)
        || (control.FindLogicalAncestorOfType<MenuItem>(includeSelf: true) is not null);

    private async Task ShowSettingsDialogAsync(SettingsSectionId? section)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        // Settings blocks every other window's input while it is open, but a request can still reach the view model from
        // code. A second window would take its own preview snapshot and undo the first one's on close: move the
        // open window to the requested section instead.
        if (_settingsDialog is { } open)
        {
            // A request with no section of its own leaves the window where the user is and only brings it forward.
            if (section is { } requested)
            {
                open.SelectSection(requested);
            }

            open.RestoreAndActivate();
            return;
        }

        // The state the live preview rolls back to when the window closes: as of opening, then as of each Apply.
        var snapshot = SettingsPreviewSnapshot.Take(vm);

        // Suppress the strips on-panel zoom-persist path while the dialog is open so
        // transient preview values aren't written to preferences (the committed value is
        // persisted by the dialog's Apply or OK).
        vm.IsSettingsPreviewActive = true;

        // Where keyboard focus goes back to when the window closes: the element focused in the window active now.
        IInputElement? focusedBeforeSettings = FocusedElementOfActiveWindow();

        var services = new SettingsWindowServices(vm.AudioCapture, vm.SpeechSampleStore, vm.FavoriteStore, vm.SttDownloads, vm.SttBench);
        var dialog = new SettingsWindow(vm.Preferences, services);
        dialog.SelectSection(section ?? SettingsSectionId.General);

        SettingsViewModel settingsVm = dialog.ViewModel;
        settingsVm.ScopeFiles = vm.ScopeSettingsFiles;
        settingsVm.VisualSettingsChanged += OnPreview;
        settingsVm.Applied += OnApplied;
        dialog.BenchmarkRequested += ShowSpeechBenchmark;

        _settingsDialog = dialog;
        try
        {
            await DialogPresenter.ShowModalAsync(dialog, this);
        }
        finally
        {
            _settingsDialog = null;
            RestoreFocusAfterSettings(focusedBeforeSettings);
        }

        settingsVm.VisualSettingsChanged -= OnPreview;
        settingsVm.Applied -= OnApplied;
        dialog.BenchmarkRequested -= ShowSpeechBenchmark;

        // Closing (OK, Cancel or the title bar) drops any preview not yet applied.
        RestoreSettingsPreview(vm, snapshot);
        vm.IsSettingsPreviewActive = false;

        // Pilot voice may have been switched on or its voice pack installed.
        vm.RefreshPilotVoiceWarning();
        vm.WarmPilotVoiceIfDue();

        return;

        void OnApplied()
        {
            ApplyCommittedSettings(vm);
            if (settingsVm.LastApplyCommittedGridLayout)
            {
                ApplyGridLayoutToLiveGrids(vm);
            }
            ScopeImportApplied scopeImport = settingsVm.TakeAppliedScopeImport();
            if (scopeImport.Written.Count > 0)
            {
                vm.ReapplyScopesAfterImport(scopeImport.Written);
            }
            if (scopeImport.Failures.Count > 0)
            {
                vm.StatusText = "Radar import: " + string.Join("; ", scopeImport.Failures);
            }
            if (settingsVm.LastApplyChangedSttEngineOrMode)
            {
                // Fire-and-forget: the swap loads a model for seconds while the mic shows Warming.
                _ = vm.SwapSttEngineAsync()
                    .ContinueWith(
                        t => Log.SwappingInTheSpeechRecognitionEngine(t.Exception),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted,
                        TaskScheduler.Default
                    );
            }
            else if (settingsVm.LastApplyChangedSpeechModels)
            {
                // Fire-and-forget: the warm loads a model for seconds while the mic shows Warming.
                _ = vm.WarmSpeechModelsAsync()
                    .ContinueWith(
                        t => Log.WarmingTheSpeechModelsSettingsApplied(t.Exception),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted,
                        TaskScheduler.Default
                    );
            }

            _speechBenchmarkWindow?.ViewModel.RefreshCurrent();
            snapshot = SettingsPreviewSnapshot.Take(vm);
        }

        void OnPreview()
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                foreach (GroundViewModel ground in vm.AllGroundViews)
                {
                    ground.ColorScheme = settingsVm.GetCurrentGroundColors();
                    ground.SatelliteImageBrightness = settingsVm.GroundSatelliteImageBrightness;
                    ground.VideoMapOverlayBrightness = settingsVm.GroundVideoMapOverlayBrightness;
                    ground.YaatLayoutBrightness = settingsVm.GroundYaatLayoutBrightness;
                }

                vm.DataGridScale = settingsVm.DataGridFontSize / 12.0;
                vm.TerminalFontSize = settingsVm.TerminalFontSize;
                App.ApplyInterfaceFontSize(settingsVm.InterfaceFontSize);
                App.ApplyTheme((AppThemeMode)settingsVm.SelectedAppThemeIndex);
                if (settingsVm.TdlsThemeChangedInDialog)
                {
                    vm.ApplyTdlsTheme((TdlsThemeMode)settingsVm.SelectedTdlsThemeIndex);
                }
                vm.ApplyStripsZoomPercent(settingsVm.StripsZoomPercent);
                vm.ApplyTdlsZoomPercent(settingsVm.TdlsZoomPercent);
                vm.Preferences.SetAssignmentTint(settingsVm.AssignmentTintEnabled, settingsVm.AssignmentTintColor);
                vm.Preferences.SetUnassignedTint(settingsVm.UnassignedTintEnabled, settingsVm.UnassignedTintColor);
                vm.Preferences.SetOtherRpoTint(settingsVm.OtherRpoTintEnabled, settingsVm.OtherRpoTintColor);
                vm.Preferences.SetSelectedColor(settingsVm.SelectedColor);
                vm.Preferences.SetScopeBarScales(settingsVm.BarScales);
                SyncAllGroundViewSpeechBubbles();
            });
        }
    }

    // Brings every live view to the preferences the Settings window just committed (non-visual settings like
    // keybinds and the command scheme, and the visual ones the preview already showed).
    private void ApplyCommittedSettings(MainViewModel vm)
    {
        vm.RefreshCommandScheme();
        vm.DataGridScale = vm.Preferences.DataGridFontSize / 12.0;
        vm.TerminalFontSize = vm.Preferences.TerminalFontSize;
        App.ApplyInterfaceFontSize(vm.Preferences.InterfaceFontSize);
        App.ApplyTheme(vm.Preferences.AppTheme);
        vm.ApplyTdlsTheme(vm.Preferences.TdlsTheme);
        vm.ApplyStripsZoomPercent(vm.Preferences.StripsZoomPercent);
        vm.ApplyTdlsZoomPercent(vm.Preferences.TdlsZoomPercent);
        vm.RefreshIsSpeechEnabledFromPrefs();
        vm.RefreshRichPresence();
        vm.RefreshWindowTitleFromPrefs();
        vm.ReloadCrcAliases();
        ApplyKeybinds(vm.Preferences);
        SyncAllGroundViewSpeechBubbles();
        foreach (GroundViewModel ground in vm.AllGroundViews)
        {
            ground.ColorScheme = vm.Preferences.GroundColors;
            ground.SatelliteImageBrightness = vm.Preferences.GroundSatelliteImageBrightness;
            ground.VideoMapOverlayBrightness = vm.Preferences.GroundVideoMapOverlayBrightness;
            ground.YaatLayoutBrightness = vm.Preferences.GroundYaatLayoutBrightness;
            ground.ShowTaxiRouteOnHover = vm.Preferences.GroundShowTaxiRouteOnHover;
            ground.ShowAllTaxiRoutes = vm.Preferences.GroundShowAllTaxiRoutes;
        }

        // Pilot voice may have been switched on or its voice pack installed.
        vm.RefreshPilotVoiceWarning();
        vm.WarmPilotVoiceIfDue();
    }

    private void RestoreSettingsPreview(MainViewModel vm, SettingsPreviewSnapshot snapshot)
    {
        foreach (GroundViewModel ground in vm.AllGroundViews)
        {
            ground.ColorScheme = snapshot.GroundColors;
            ground.SatelliteImageBrightness = snapshot.SatelliteBrightness;
            ground.VideoMapOverlayBrightness = snapshot.VideoMapBrightness;
            ground.YaatLayoutBrightness = snapshot.YaatLayoutBrightness;
        }

        vm.DataGridScale = snapshot.DataGridScale;
        vm.TerminalFontSize = snapshot.TerminalFontSize;
        App.ApplyInterfaceFontSize(snapshot.InterfaceFontSize);
        App.ApplyTheme(snapshot.Theme);
        vm.ApplyTdlsTheme(vm.Preferences.TdlsTheme);
        vm.ApplyStripsZoomPercent(snapshot.StripsZoomPercent);
        vm.ApplyTdlsZoomPercent(snapshot.TdlsZoomPercent);
        vm.Preferences.SetAssignmentTint(snapshot.AssignmentTintEnabled, snapshot.AssignmentTintColor);
        vm.Preferences.SetUnassignedTint(snapshot.UnassignedTintEnabled, snapshot.UnassignedTintColor);
        vm.Preferences.SetOtherRpoTint(snapshot.OtherRpoTintEnabled, snapshot.OtherRpoTintColor);
        vm.Preferences.SetSelectedColor(snapshot.SelectedColor);
        vm.Preferences.SetScopeBarScales(snapshot.BarScales);
        SyncAllGroundViewSpeechBubbles();
    }

    /// <summary>The live-previewed display state, taken when Settings opens and again after each Apply.</summary>
    private sealed record SettingsPreviewSnapshot(
        GroundColorScheme GroundColors,
        int SatelliteBrightness,
        int VideoMapBrightness,
        int YaatLayoutBrightness,
        double DataGridScale,
        bool AssignmentTintEnabled,
        string AssignmentTintColor,
        bool UnassignedTintEnabled,
        string UnassignedTintColor,
        bool OtherRpoTintEnabled,
        string OtherRpoTintColor,
        string SelectedColor,
        double TerminalFontSize,
        int InterfaceFontSize,
        AppThemeMode Theme,
        int StripsZoomPercent,
        int TdlsZoomPercent,
        ScopeBarScales BarScales
    )
    {
        public static SettingsPreviewSnapshot Take(MainViewModel vm) =>
            new(
                vm.Ground.ColorScheme,
                vm.Ground.SatelliteImageBrightness,
                vm.Ground.VideoMapOverlayBrightness,
                vm.Ground.YaatLayoutBrightness,
                vm.DataGridScale,
                vm.Preferences.AssignmentTintEnabled,
                vm.Preferences.AssignmentTintColor,
                vm.Preferences.UnassignedTintEnabled,
                vm.Preferences.UnassignedTintColor,
                vm.Preferences.OtherRpoTintEnabled,
                vm.Preferences.OtherRpoTintColor,
                vm.Preferences.SelectedColor,
                vm.TerminalFontSize,
                vm.Preferences.InterfaceFontSize,
                vm.Preferences.AppTheme,
                vm.Preferences.StripsZoomPercent,
                vm.Preferences.TdlsZoomPercent,
                vm.Preferences.BarScales
            );
    }

    private void OnNewWeatherClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        OpenWeatherEditor(WeatherTimelineEditorViewModel.CreateEmpty(vm.ActiveArtccId), vm);
    }

    private void OnEditWeatherClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.ActiveWeatherJson is null)
        {
            return;
        }

        OpenWeatherEditor(WeatherTimelineEditorViewModel.FromJson(vm.ActiveWeatherJson), vm);
    }

    private void OpenWeatherEditor(WeatherTimelineEditorViewModel editorVm, MainViewModel vm)
    {
        if (_weatherEditorWindow is not null)
        {
            _weatherEditorWindow.RestoreAndActivate();
            return;
        }

        _weatherEditorWindow = new WeatherTimelineEditorWindow(
            editorVm,
            vm.Preferences,
            async (json, name) =>
            {
                await vm.LoadWeatherFromJsonAsync(json, name);
            }
        );
        _weatherEditorWindow.Closing += (_, _) => _weatherEditorWindow = null;
        _weatherEditorWindow.Show();
    }

    private void OnEditArrivalGeneratorsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.HasScenario)
        {
            return;
        }

        if (_arrivalGeneratorsEditorWindow is not null)
        {
            _arrivalGeneratorsEditorWindow.RestoreAndActivate();
            return;
        }

        var editorVm = new ArrivalGeneratorsEditorViewModel(
            vm.LatestArrivalGenerators,
            vm.LatestVfrArrivalGenerators,
            vm.LatestOverflightGenerators,
            vm.LatestPositions,
            vm.LatestRunwayIds
        );

        _arrivalGeneratorsEditorWindow = new ArrivalGeneratorsEditorWindow(
            editorVm,
            vm.Preferences,
            async json => await vm.Connection.LoadArrivalGeneratorsAsync(json),
            new ArrivalGeneratorsSaveAsContext(
                expectedScenarioId => vm.Connection.GetLoadedScenarioJsonAsync(expectedScenarioId),
                vm.ActiveScenarioId,
                () => vm.ActiveScenarioId,
                CanSaveAs: !vm.IsNonMentor
            )
        );
        _arrivalGeneratorsEditorWindow.Closing += (_, _) => _arrivalGeneratorsEditorWindow = null;
        _arrivalGeneratorsEditorWindow.Show();
    }

    // One Scenario Editor window: a second click brings the open one forward. The ARTCCs it lists are the ones the signed-in
    // user may edit, asked of the server while connected, else the list cached with the session or the Settings ARTCC.
    private void OnScenarioEditorClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (_scenarioEditorWindow is not null)
        {
            _scenarioEditorWindow.RestoreAndActivate();
            return;
        }

        var access = new ArtccEditAccessSource(
            new ArtccEditAccess(vm.Auth, () => vm.Preferences.ArtccId),
            () => vm.Connection.IsConnected,
            () => vm.Connection.IsConnected ? vm.ConnectedServerUrl : vm.Preferences.LastUsedServerUrl,
            vm.Connection.GetMyEditableArtccsAsync
        );
        var editor = new ScenarioEditorWindow(
            vm.Preferences,
            prompts => ScenarioBrowserServices.ForApp(vm.Preferences, prompts, access).WithRoom(vm),
            FilePickerFactory.Create,
            ScenarioMapSources.App,
            vm.NavDataInitialization
        );

        // Test in Room follows the room while the window is open, and the ARTCC list follows the connection.
        IDisposable roomLink = ScenarioBrowserRoomLink.Follow(vm, editor.Browser);
        var accessLink = new ScenarioBrowserAccessLink(vm.Connection, editor.Browser);
        editor.Closed += (_, _) =>
        {
            roomLink.Dispose();
            accessLink.Dispose();
            _scenarioEditorWindow = null;
        };
        _scenarioEditorWindow = editor;
        editor.Show();
    }

    // One Airport Editor window: a second click brings the open one forward.
    private void OnAirportEditorClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (_airportEditorWindow is not null)
        {
            _airportEditorWindow.RestoreAndActivate();
            return;
        }

        _airportEditorWindow = new AirportEditorWindow(vm.Preferences, vm.AirportEditorImagery);
        _airportEditorWindow.Closed += (_, _) => _airportEditorWindow = null;
        _airportEditorWindow.Show();
    }

    private void OnActiveRunwaysClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((DataContext is not MainViewModel vm) || (!vm.HasScenario))
        {
            return;
        }

        if (_activeRunwaysWindow is not null)
        {
            _activeRunwaysWindow.RestoreAndActivate();
            return;
        }

        _activeRunwaysWindow = new ActiveRunwaysWindow(
            new ActiveRunwaysWindowViewModel(vm),
            vm.Preferences,
            command => vm.Connection.SendCommandAsync("", command, vm.Preferences.UserInitials)
        );
        _activeRunwaysWindow.Closing += (_, _) => _activeRunwaysWindow = null;
        _activeRunwaysWindow.Show();
    }

    // One window at a time, with no owner: Settings, modal over the windows open before it, leaves a window opened later usable.
    private void ShowSpeechBenchmark()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (_speechBenchmarkWindow is not null)
        {
            _speechBenchmarkWindow.RestoreAndActivate();
            return;
        }

        var benchmark = new SpeechBenchmarkViewModel(
            vm.SttBench,
            () => SttBenchPlan.FromDownloadsAsync(vm.SttDownloads),
            e => (e.ManifestModelId() is { } id) && (vm.SttDownloads.ModelInstaller(id)?.IsInstalled == true),
            LoadSttReference(),
            () => (vm.Preferences.SttEngine, vm.Preferences.SttMode, vm.Preferences.SttDevice),
            (engine, mode, device) => ApplyBenchmarkRow(vm, engine, mode, device),
            () => (SherpaNativeLoader.LoadedSet == SherpaNativeSet.Cuda) ? SttDevice.Gpu : SttDevice.Cpu,
            TimeZoneInfo.Local
        );
        _speechBenchmarkWindow = new SpeechBenchmarkWindow(benchmark, vm.Preferences);
        _speechBenchmarkWindow.Closed += (_, _) => _speechBenchmarkWindow = null;
        _speechBenchmarkWindow.Show();
    }

    private static SttReference? LoadSttReference()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Speech", "stt-reference.json");
        try
        {
            return SttReference.Load(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Log.ReadingTheSpeechBenchmarkReferenceFailed(ex, path);
            return null;
        }
    }

    // The benchmark window's Apply: saves the row's model, mode and device, shows them in an open Settings window so its OK
    // or Apply writes them back rather than the old ones, and swaps the engine when the model or mode changed.
    private Task ApplyBenchmarkRow(MainViewModel vm, SttEngine engine, SttMode mode, SttDevice device)
    {
        UserPreferences p = vm.Preferences;
        bool engineOrModeChanged = (engine != p.SttEngine) || (mode != p.SttMode);
        p.SetSpeechSettings(p.SpeechEnabled, p.WhisperModelSize, p.LlmModelPath, p.LlmGpuLayers, p.AutoFocusInputAfterSpeech, engine, mode, device);
        _settingsDialog?.ViewModel.ShowSavedSttChoice(engine, mode, device);
        if (engineOrModeChanged)
        {
            // Fire-and-forget: the swap loads a model for seconds while the mic shows Warming.
            _ = vm.SwapSttEngineAsync()
                .ContinueWith(
                    t => Log.SwappingInTheSpeechRecognitionEngine2(t.Exception),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default
                );
        }
        return Task.CompletedTask;
    }

    private Key _pttKey = Key.RightCtrl;
    private KeyModifiers _pttModifiers = KeyModifiers.None;

    private void OnMainWindowTitleChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.WindowTitle) && sender is MainViewModel vm)
        {
            _geometryHelper.SetBaseTitle(vm.WindowTitle);
        }
    }

    // Global keyboard hook — lets PTT trigger while another application has focus. Started from
    // the constructor and disposed on window close. The in-window OnKeyDown/OnKeyUp handlers stay
    // as a backup path (when the hook fails to start or the user doesn't grant accessibility
    // permissions on macOS).
    private GlobalKeyHookService? _globalKeyHook;

    /// <summary>The Discord application this client publishes its rich presence under.</summary>
    private const string DiscordApplicationId = "1551088521731772439";

    private DiscordRichPresenceService? _richPresence;

    // Edge-triggered PTT flag. The global hook delivers auto-repeat key presses as separate
    // events even though the physical key is held, and we want StartPtt to fire exactly once
    // per hold-down. Flipped back to false in the KeyUp handler.
    private bool _globalPttActive;

    private void SyncAllGroundViewSpeechBubbles()
    {
        // Embedded GroundView
        foreach (GroundView gv in this.GetVisualDescendants().OfType<GroundView>())
        {
            gv.SyncSpeechBubblePreferences();
        }

        // Pop-out GroundView
        if (_groundViewWindow is not null)
        {
            GroundView? poppedGround = _groundViewWindow.GetVisualDescendants().OfType<GroundView>().FirstOrDefault();
            poppedGround?.SyncSpeechBubblePreferences();
        }

        // Extra Ground View windows (#2, #3, …) — same preferences, own canvases.
        foreach (GroundViewWindow extra in _extraGroundWindows.Values)
        {
            GroundView? extraGround = extra.GetVisualDescendants().OfType<GroundView>().FirstOrDefault();
            extraGround?.SyncSpeechBubblePreferences();
        }
    }

    private void ApplyKeybinds(UserPreferences prefs)
    {
        CommandInputView? cmdView = this.FindControl<CommandInputView>("CommandInputView");
        if (cmdView is not null && SettingsViewModel.ParseKeybind(prefs.AircraftSelectKey, out Key selKey, out KeyModifiers selMods))
        {
            cmdView.SetAircraftSelectKeybind(selKey, selMods);
        }

        if (SettingsViewModel.ParseKeybind(prefs.PttKey, out Key pttKey, out KeyModifiers pttMods))
        {
            _pttKey = pttKey;
            _pttModifiers = pttMods;
        }

        ShowMenuHotkeys(prefs);
    }

    // The View menu's pop-out and bar items and Tools › Settings show the key WindowHotkeys answers to; the gesture is text only.
    private void ShowMenuHotkeys(UserPreferences prefs)
    {
        SettingsMenuItem.InputGesture = ToGesture(prefs.OpenSettingsKey);
        PopOutAircraftListMenuItem.InputGesture = ToGesture(prefs.PopOutAircraftListKey);
        PopOutGroundViewMenuItem.InputGesture = ToGesture(prefs.PopOutGroundViewKey);
        PopOutScopeMenuItem.InputGesture = ToGesture(prefs.PopOutRadarViewKey);
        PopOutTerminalMenuItem.InputGesture = ToGesture(prefs.PopOutTerminalKey);
        PopOutControllersMenuItem.InputGesture = ToGesture(prefs.PopOutControllersKey);
        PopOutMetarMenuItem.InputGesture = ToGesture(prefs.PopOutMetarKey);
        FavoritesBarMenuItem.InputGesture = ToGesture(prefs.FavoritesBarKey);
    }

    private static KeyGesture? ToGesture(string keybind) =>
        KeybindHelper.ParseKeybind(keybind, out Key key, out KeyModifiers modifiers) ? new KeyGesture(key, modifiers) : null;

    /// <summary>
    /// Returns true if the pressed key matches the configured PTT keybind. Modifier-only keybinds
    /// (e.g. RightCtrl) are matched by key alone because when Ctrl is pressed, <c>e.KeyModifiers</c>
    /// also includes the Control flag — comparing modifiers strictly would never match.
    /// </summary>
    private bool IsPttKeyEvent(KeyEventArgs e) => KeybindHelper.MatchesKeybind(e.Key, e.KeyModifiers, _pttKey, _pttModifiers);

    /// <summary>
    /// Confirms the destructive, playback-ending Take Control, with <paramref name="message"/> as the body text — the
    /// Take Control button and a typed command reach it for different reasons and say so. Wired into
    /// <see cref="MainViewModel.TakeControlConfirmation"/> and <see cref="ServerConnection.TakeControlConfirmation"/> so
    /// both gate on it. Returns true when the user clicks "Take control", false on Cancel/Esc.
    /// </summary>
    private async Task<bool> ConfirmTakeControlAsync(string message)
    {
        var dialog = new Window
        {
            Title = "End playback and take control?",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false,
        };
        AutomationGate.ApplyShowActivated(dialog);

        var confirmButton = new Button
        {
            Content = "Take control",
            Width = 110,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
        var cancelButton = new Button
        {
            Content = "Cancel",
            Width = 80,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            IsCancel = true,
        };

        bool confirmed = false;
        confirmButton.Click += (_, _) =>
        {
            confirmed = true;
            dialog.Close();
        };
        cancelButton.Click += (_, _) => dialog.Close();

        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { confirmButton, cancelButton },
                },
            },
        };

        await DialogPresenter.ShowModalAsync(dialog, this);
        return confirmed;
    }

    /// <summary>
    /// Asks a solo-training student whose pilot voice is off whether to resume anyway. Wired into
    /// <see cref="MainViewModel.PilotVoiceWarningPrompt"/>. Closing the window or Esc counts as Cancel.
    /// </summary>
    private const string PilotVoiceOffMessage =
        "Pilots in solo training talk only through text-to-speech, and pilot voice is not set up. You will not hear readbacks or requests.";

    private async Task<PilotVoiceWarningChoice> ShowPilotVoiceWarningAsync()
    {
        var dialog = new Window
        {
            Title = "Pilot voice is off",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false,
        };
        AutomationGate.ApplyShowActivated(dialog);

        var settingsButton = new Button { Content = "Voice settings", HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        var startButton = new Button { Content = "Start anyway", HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        var cancelButton = new Button
        {
            Content = "Cancel",
            Width = 80,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            IsCancel = true,
        };

        PilotVoiceWarningChoice choice = PilotVoiceWarningChoice.Cancel;
        settingsButton.Click += (_, _) =>
        {
            choice = PilotVoiceWarningChoice.OpenVoiceSettings;
            dialog.Close();
        };
        startButton.Click += (_, _) =>
        {
            choice = PilotVoiceWarningChoice.StartAnyway;
            dialog.Close();
        };
        cancelButton.Click += (_, _) => dialog.Close();

        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = PilotVoiceOffMessage, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { settingsButton, startButton, cancelButton },
                },
            },
        };

        await DialogPresenter.ShowModalAsync(dialog, this);
        return choice;
    }

    /// <summary>
    /// Offers the one-time speech-telemetry opt-in. Wired into <see cref="MainViewModel.SpeechTelemetryPrompt"/>;
    /// closing the window or Esc counts as "No thanks".
    /// </summary>
    private async Task<bool> ShowSpeechTelemetryOptInAsync()
    {
        var dialog = new SpeechTelemetryOptInDialog();
        await DialogPresenter.ShowModalAsync(dialog, this);
        return dialog.Accepted;
    }

    /// <summary>
    /// Puts text on this window's clipboard. Wired into <see cref="MainViewModel.ClipboardWriter"/>; a window with no
    /// clipboard throws, so the caller reports the failure instead of a copy that never happened.
    /// </summary>
    private async Task WriteClipboardTextAsync(string text)
    {
        IClipboard clipboard = Clipboard ?? throw new InvalidOperationException("The main window has no clipboard to copy to.");
        await clipboard.SetTextAsync(text);
    }

    /// <summary>
    /// Collects the bug report's title, description, expectation and callsigns. Wired into
    /// <see cref="MainViewModel.BugReportPrompt"/>; <paramref name="attachesRecording"/> is the
    /// view-model's in-room state, which decides what the dialog's note promises.
    /// </summary>
    private async Task<BugReportForm?> ShowFileBugReportDialogAsync(bool attachesRecording)
    {
        var dialog = new FileBugReportDialog(attachesRecording);
        await DialogPresenter.ShowModalAsync(dialog, this);
        return dialog.Result;
    }

    /// <summary>
    /// Whether closing the main window should first show the confirm-exit dialog. A user-initiated
    /// close with an active scenario session asks: title-bar X and File &gt; Exit (both reach here
    /// as <see cref="WindowCloseReason.WindowClosing"/> via <see cref="Window.Close()"/>), a
    /// platform that reports no reason, and a user-initiated app quit (macOS Cmd+Q — reason
    /// <see cref="WindowCloseReason.ApplicationShutdown"/> with <c>isProgrammatic</c> false, a
    /// non-forced shutdown whose cancel is honored). A <em>programmatic</em> application shutdown
    /// must proceed straight to teardown instead — Avalonia's forced <c>Shutdown()</c> ignores
    /// <c>e.Cancel</c>, so a dialog there would be bypassed AND skip the close-proceeding hook
    /// teardown (the GitHub #347 exit freeze). OS shutdown is never blocked by a dialog.
    /// </summary>
    internal static bool ShouldConfirmExit(WindowCloseReason reason, bool isProgrammatic, bool isConfirmedClose, bool hasActiveScenario)
    {
        if (isConfirmedClose || (!hasActiveScenario))
        {
            return false;
        }

        return reason switch
        {
            WindowCloseReason.WindowClosing or WindowCloseReason.Undefined => true,
            WindowCloseReason.ApplicationShutdown => !isProgrammatic,
            _ => false,
        };
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        // Shutdown breadcrumb (GitHub #347): the freeze reports need to show how far the close
        // path got, so every decision on this path logs.
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.MainWindowClosingReasonProgrammaticConfirmed(e.CloseReason, e.IsProgrammatic, _isConfirmedClose);
        }

        bool hasActiveScenario = DataContext is MainViewModel vm && vm.IsConnected && vm.IsInRoom && vm.HasScenario;
        if (ShouldConfirmExit(e.CloseReason, e.IsProgrammatic, _isConfirmedClose, hasActiveScenario))
        {
            e.Cancel = true;

            var dialog = new Window
            {
                Title = "Exit YAAT?",
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                CanResize = false,
                ShowInTaskbar = false,
            };
            AutomationGate.ApplyShowActivated(dialog);

            var yesButton = new Button
            {
                Content = "Exit",
                Width = 80,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            };
            var noButton = new Button
            {
                Content = "Cancel",
                Width = 80,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            };

            bool confirmed = false;
            yesButton.Click += (_, _) =>
            {
                confirmed = true;
                dialog.Close();
            };
            noButton.Click += (_, _) => dialog.Close();

            dialog.Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = "A scenario is loaded.", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { yesButton, noButton },
                    },
                },
            };

            await DialogPresenter.ShowModalAsync(dialog, this);

            if (confirmed)
            {
                _isConfirmedClose = true;
                Close();
            }
        }

        // Sticky: only ever set to true, never reset to false. OnClosing is async void and
        // re-enters itself when the confirm-exit dialog is shown — Entry #1 cancels the close
        // (e.Cancel=true), Entry #2 fires from the inner Close() with a fresh args object and
        // correctly sets the flag. Without this guard, Entry #1 resumes after the await and
        // overwrites the flag back to false using its stale e1.Cancel=true, which makes the
        // child pop-out windows treat the shutdown as a manual close and clobber their
        // popped-out state in preferences.
        if (!e.Cancel)
        {
            _isMainWindowClosing = true;
            // Mirror to the app-wide flag so pop-out windows' Closing handlers see the same
            // signal whether the shutdown originated here (X button) or from File > Exit.
            AppLifetime.MarkShuttingDown();
        }

        if (_isMainWindowClosing)
        {
            Dispose();
        }

        if (_isMainWindowClosing && !_sttDownloadsDisposed && DataContext is MainViewModel downloadsVm)
        {
            _sttDownloadsDisposed = true;
            downloadsVm.SttBench.Cancel();
            downloadsVm.SttDownloads.Dispose();
        }

        if (_isMainWindowClosing)
        {
            DisposeScopesAtExit();
            Log.MainWindowClosingTeardownCompleteCloseProceeding();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Disposes the global key hook, the Discord presence and the auto-connect cancellation; <see cref="OnClosing"/> calls it
    /// once the main window is really closing. Each part is nulled as it goes, so a second call does nothing.
    /// </summary>
    public void Dispose()
    {
        if (_globalKeyHook is { } hook)
        {
            Log.MainWindowClosingDisposingGlobalKeyHook();
            hook.KeyDown -= OnGlobalKeyDown;
            hook.KeyUp -= OnGlobalKeyUp;
            hook.Dispose();
            _globalKeyHook = null;
            Log.MainWindowClosingGlobalKeyHookDisposed();
        }

        if (_richPresence is { } richPresence)
        {
            // Bounded internally the same way the key hook's teardown is: closing the IPC connection
            // must not be able to hold up shutdown on the UI thread.
            richPresence.Dispose();
            _richPresence = null;
            if (DataContext is MainViewModel presenceVm)
            {
                presenceVm.RichPresence = null;
            }
        }

        if (_autoConnectCts is { } cts)
        {
            cts.Cancel();
            cts.Dispose();
            _autoConnectCts = null;
        }
    }

    /// <summary>
    /// Handles a global-hook PTT key press (fires regardless of which window has focus). Marshals
    /// to the UI thread because <see cref="GlobalKeyHookService"/> raises events on a background
    /// thread. Edge-triggered via <see cref="_globalPttActive"/> so auto-repeat key presses only
    /// trigger <c>StartPtt</c> once per hold.
    /// </summary>
    private void OnGlobalKeyDown(Key key, KeyModifiers modifiers)
    {
        if (!MatchesPttBinding(key, modifiers))
        {
            return;
        }

        if (_globalPttActive)
        {
            return;
        }

        _globalPttActive = true;

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.SpeechService.StartPtt();
            }
        });
    }

    private void OnGlobalKeyUp(Key key, KeyModifiers modifiers)
    {
        // Match on key alone for the release path — modifiers may have already been released
        // before the main key, which would cause MatchesPttBinding (which compares modifiers for
        // non-modifier-only keys) to reject the event and leave PTT stuck on.
        if (key != _pttKey)
        {
            return;
        }

        if (!_globalPttActive)
        {
            return;
        }

        _globalPttActive = false;

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is MainViewModel vm && vm.SpeechService.Status is SpeechStatus.Recording)
            {
                vm.SpeechService.StopPtt();
            }
        });
    }

    private bool MatchesPttBinding(Key key, KeyModifiers modifiers) => KeybindHelper.MatchesKeybind(key, modifiers, _pttKey, _pttModifiers);

    /// <summary>
    /// Focuses whichever command input is currently visible: the embedded one in MainWindow when
    /// the terminal is docked, or the popped-out <see cref="TerminalWindow"/>'s when it isn't.
    /// Activating the owning window brings it forward so the focused box is on the active surface;
    /// automation mode skips the activation and only moves focus inside the window.
    /// Wired to <see cref="MainViewModel.RequestCommandInputFocus"/>.
    /// </summary>
    private void FocusActiveCommandInput()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (!vm.IsTerminalPoppedOut)
        {
            if (!AutomationGate.SuppressActivation)
            {
                Activate();
            }
            this.FindControl<CommandInputView>("CommandInputView")?.FocusCommandInput();
        }
        else
        {
            _terminalWindow?.FocusCommandInput();
        }
    }

    /// <summary>
    /// Selects a favorite field in whichever command input is currently visible, routing like
    /// <see cref="FocusActiveCommandInput"/>: the embedded view when the terminal is docked, the popped-out
    /// <see cref="TerminalWindow"/>'s otherwise. Wired to <see cref="MainViewModel.RequestCommandInputSelection"/>.
    /// </summary>
    private void SelectActiveCommandInput(int start, int length)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (!vm.IsTerminalPoppedOut)
        {
            FocusActiveCommandInput();
            this.FindControl<CommandInputView>("CommandInputView")?.SelectCommandInput(start, length);
        }
        else
        {
            _terminalWindow?.SelectCommandInput(start, length);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // PTT start. Windows auto-repeats held keys, so StartPtt is a no-op after the first press
        // and SpeechRecognitionService only actually records once. Works even when the command
        // input has focus because this handler runs at the Window level.
        if (IsPttKeyEvent(e) && DataContext is MainViewModel pttVm)
        {
            if (pttVm.SpeechService.StartPtt())
            {
                e.Handled = true;
                return;
            }
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (IsPttKeyEvent(e) && DataContext is MainViewModel pttVm)
        {
            if (pttVm.SpeechService.Status is SpeechStatus.Recording)
            {
                pttVm.SpeechService.StopPtt();
                e.Handled = true;
                return;
            }
        }

        base.OnKeyUp(e);
    }
}

internal static partial class MainWindowLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Auto-creating room for scenario {ScenarioId}")]
    internal static partial void AutoCreatingRoomForScenario(this ILogger logger, string scenarioId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Auto-create room failed — cannot load scenario")]
    internal static partial void AutoCreateRoomFailedCannotLoad(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fetching scenario {ScenarioId} from vNAS API")]
    internal static partial void FetchingScenarioFromVNASAPI(this ILogger logger, string scenarioId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch scenario {ScenarioId}: {Reason}")]
    internal static partial void FailedToFetchScenario(this ILogger logger, string scenarioId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Auto-loading scenario {ScenarioId}")]
    internal static partial void AutoLoadingScenario(this ILogger logger, string scenarioId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Auto-load scenario failed")]
    internal static partial void AutoLoadScenarioFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Title} failed")]
    internal static partial void Failed(this ILogger logger, Exception ex, string title);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to open the session report")]
    internal static partial void FailedToOpenTheSessionReport(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Export room as scenario failed")]
    internal static partial void ExportRoomAsScenarioFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Tools › Import / Export failed")]
    internal static partial void ToolsImportExportFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live traffic… found no command input to open the session flyout on")]
    internal static partial void LiveTrafficFoundNoCommandInput(this ILogger logger);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "The element focused before Settings opened cannot take focus again; focusing the command input"
    )]
    internal static partial void TheElementFocusedBeforeSettingsOpened(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Swapping in the speech-recognition engine Settings applied failed")]
    internal static partial void SwappingInTheSpeechRecognitionEngine(this ILogger logger, Exception? ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Warming the speech models Settings applied failed")]
    internal static partial void WarmingTheSpeechModelsSettingsApplied(this ILogger logger, Exception? ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Reading the speech benchmark reference {Path} failed; the window shows no reference figures")]
    internal static partial void ReadingTheSpeechBenchmarkReferenceFailed(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Swapping in the speech-recognition engine the speech benchmark applied failed")]
    internal static partial void SwappingInTheSpeechRecognitionEngine2(this ILogger logger, Exception? ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "MainWindow closing: reason={Reason} programmatic={Programmatic} confirmed={Confirmed}")]
    internal static partial void MainWindowClosingReasonProgrammaticConfirmed(
        this ILogger logger,
        WindowCloseReason reason,
        bool programmatic,
        bool confirmed
    );

    [LoggerMessage(Level = LogLevel.Information, Message = "MainWindow closing: disposing global key hook")]
    internal static partial void MainWindowClosingDisposingGlobalKeyHook(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "MainWindow closing: global key hook disposed")]
    internal static partial void MainWindowClosingGlobalKeyHookDisposed(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "MainWindow closing: teardown complete, close proceeding")]
    internal static partial void MainWindowClosingTeardownCompleteCloseProceeding(this ILogger logger);
}
