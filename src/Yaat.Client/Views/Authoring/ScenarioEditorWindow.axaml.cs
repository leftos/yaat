using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// Tools › Scenario Editor: a non-modal window over a <see cref="ScenarioBrowserViewModel"/> and the
/// <see cref="ScenarioEditorViewModel"/> that follows it, with a menu bar (File: the scenario-file commands; Tools: the
/// satellite windows over the open copy), the ARTCC, New, Duplicate, Test in Room, Refresh, Undo, Redo and Save (Ctrl+S)
/// in a toolbar, the browser beside the open copy's General tab (placeholder texts while nothing is open), and
/// the status line, save message and resync progress along the bottom. Opening it reads the ARTCCs and starts the
/// resync once; closing it asks about unsaved edits (an application or OS shutdown does not) and cancels a running resync.
/// Ctrl+S and closing first commit the text field still being typed in.
/// </summary>
public partial class ScenarioEditorWindow : Window
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "ScenarioEditor";

    private const string BaseTitle = "Scenario Editor";

    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioEditorWindow>();

    private readonly WindowGeometryHelper _geometry;
    private readonly UserPreferences _preferences;

    // Set once an asked close was allowed, so the close it starts again goes through.
    private bool _closeAllowed;

    // The close guard still waiting on the user's answer; a close while it is set is cancelled without asking again.
    private Task<bool>? _pendingClose;

    // Parameterless ctor for the Avalonia designer / XamlLoader: no ARTCC to edit, so it lists nothing.
    public ScenarioEditorWindow()
        : this(new UserPreferences()) { }

    /// <summary>Creates the window.</summary>
    /// <param name="preferences">Keeps the window's position and size.</param>
    /// <param name="services">Builds the browser's services over the window's dialogs and pickers.</param>
    /// <param name="filePickerFactory">Creates the file picker for the window (<see cref="FilePickerFactory.Create"/>).</param>
    /// <param name="maps">
    /// The airport ground layouts the live validation routes TAXI presets on and the vNAS ground maps it checks
    /// (<see cref="ScenarioMapSources.App"/>).
    /// </param>
    /// <param name="navDataReady">The startup navdata load, <c>MainViewModel.NavDataInitialization</c>.</param>
    public ScenarioEditorWindow(
        UserPreferences preferences,
        Func<IScenarioBrowserPrompts, ScenarioBrowserServices> services,
        Func<TopLevel, IFilePickerService> filePickerFactory,
        ScenarioMapSources maps,
        Task navDataReady
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(filePickerFactory);
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(navDataReady);
        InitializeComponent();
        _preferences = preferences;
        var prompts = new ScenarioBrowserPrompts(this, filePickerFactory(this), preferences);
        ScenarioBrowserServices built = services(prompts);
        prompts.MergeServices = new ScenarioMergedAircraftServices(built, maps, navDataReady);
        Browser = new ScenarioBrowserViewModel(built);
        Editor = new ScenarioEditorViewModel(Browser, built, maps, navDataReady);
        EditorCommands.DataContext = Editor;
        EditorPane.DataContext = Editor;
        SaveMessageText.DataContext = Editor;
        ValidationStatus.DataContext = Editor;
        ChecksStatus.DataContext = Editor;
        YaatOnlyStatus.DataContext = Editor;
        Editor.GoToFindingRequested += OnGoToFinding;
        Editor.GoToYaatOnlyPartRequested += OnGoToYaatOnlyPart;
        Editor.PresetRevealRequested += OnPresetRevealRequested;
        ToolsMenu.DataContext = Editor;
        DataContext = Browser;
        WireSatellites();
        PlaceholderPanel.Bind(IsVisibleProperty, CompiledBinding.Create<ScenarioEditorViewModel, bool>(vm => vm.ShowsPlaceholder, source: Editor));
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 1100, 700);
        _geometry.Restore();
        CanCloseNow = Browser.CanCloseAsync;
        Browser.PropertyChanged += OnBrowserPropertyChanged;
        KeyDown += OnWindowKeyDown;
        Opened += OnOpened;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    private ScenarioEditorWindow(UserPreferences preferences)
        : this(
            preferences,
            prompts => ScenarioBrowserServices.ForApp(preferences, prompts, new NoArtccs()),
            FilePickerFactory.Create,
            ScenarioMapSources.App,
            Task.CompletedTask
        ) { }

    /// <summary>The window's geometry saver; tests settle its debounced save before comparing preferences.</summary>
    public WindowGeometryHelper Geometry => _geometry;

    /// <summary>Gets the browser the window shows.</summary>
    internal ScenarioBrowserViewModel Browser { get; }

    /// <summary>Gets the editor over the browser: the open working copy, its General tab, and Save, Undo and Redo.</summary>
    internal ScenarioEditorViewModel Editor { get; }

    /// <summary>Gets the browser's first load: done once the ARTCCs are read and the first rows shown. Tests await it.</summary>
    internal Task BrowserReady { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets or sets whether the window may close now: the browser's <see cref="ScenarioBrowserViewModel.CanCloseAsync"/>; tests replace it.
    /// </summary>
    internal Func<Task<bool>> CanCloseNow { get; set; }

    // The first load is awaited here so a failure is logged and shown in the status line, never left unobserved.
    private async void OnOpened(object? sender, EventArgs e)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BrowserReady = ready.Task;
        try
        {
            await Browser.InitializeAsync();
        }
        catch (Exception ex)
        {
            Log.OpeningTheScenarioEditorSScenario(ex);

            Browser.StatusText = $"Could not open the scenario list: {ex.Message}";
        }
        finally
        {
            ready.SetResult();
        }
    }

    private void OnBrowserPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScenarioBrowserViewModel.ArtccLabelText))
        {
            _geometry.SetBaseTitle(Browser.HasArtcc ? $"{BaseTitle} — {Browser.ArtccLabelText}" : BaseTitle);
        }
        else if (e.PropertyName == nameof(ScenarioBrowserViewModel.Artccs))
        {
            // The selector drops a selection its new list lacks and writes null back; once the new items have been
            // applied, the shown ARTCC is selected again.
            Dispatcher.UIThread.Post(() => ArtccSelector.SelectedItem = Browser.SelectedArtcc, DispatcherPriority.Background);
        }
    }

    // A Checks row was clicked: the list closes, and the row's tab shows its field (the editor already selected an
    // aircraft finding's aircraft); a whole-scenario finding has no field to go to.
    private void OnGoToFinding(object? sender, ScenarioFindingRow row)
    {
        ChecksBadge.Flyout?.Hide();
        if ((row.AircraftId is not null) || (row.Field == ScenarioEditFields.Aircraft))
        {
            AircraftTab.IsSelected = true;
            return;
        }

        if (row.Field == ScenarioEditFields.Scenario)
        {
            return;
        }

        GeneralTab.IsSelected = true;
        GeneralView.FocusField(row.Field);
    }

    // A link of the YAAT-only list was clicked: the list closes, and the link's tab shows its field (the editor already
    // selected an aircraft field's aircraft).
    private void OnGoToYaatOnlyPart(object? sender, YaatOnlyTarget target)
    {
        YaatOnlyChip.Flyout?.Hide();
        if (target.AircraftId is not null)
        {
            AircraftTab.IsSelected = true;
            AircraftView.FocusField(target.Field);
            return;
        }

        GeneralTab.IsSelected = true;
        GeneralView.FocusYaatOnlyPart(target);
    }

    // Ctrl+S saves, taking the text field still being typed in first.
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.Key == Key.S) && (e.KeyModifiers == KeyModifiers.Control))
        {
            e.Handled = true;
            GeneralView.CommitFocusedField();
            AircraftView.CommitFocusedField();
            if (Editor.SaveCommand.CanExecute(null))
            {
                Editor.SaveCommand.Execute(null);
            }
        }
    }

    // The text field still being typed in is taken first. An application or OS shutdown closes without asking; otherwise
    // an answer already known decides this close, and one that asks the user cancels it and closes again once allowed. A
    // close while that answer is pending is cancelled without asking again.
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeAllowed)
        {
            return;
        }

        GeneralView.CommitFocusedField();
        AircraftView.CommitFocusedField();
        if (ClosesForShutdown(e.CloseReason))
        {
            return;
        }

        if (_pendingClose is not null)
        {
            e.Cancel = true;
            return;
        }

        Task<bool> guard = CanCloseNow();
        if (guard.IsCompleted)
        {
            if ((guard.Exception is { } failure) && Log.IsEnabled(LogLevel.Error))
            {
                Log.AskingBeforeTheScenarioEditorCloses(failure.GetBaseException());
            }

            e.Cancel = !(guard.IsCompletedSuccessfully && guard.Result);
            return;
        }

        e.Cancel = true;
        _pendingClose = guard;
        _ = CloseWhenAllowedAsync(guard);
    }

    // An application or OS shutdown is never held by the unsaved-changes question, nor asks it: the open copy's unsaved
    // edits are dropped, with a warning.
    private bool ClosesForShutdown(WindowCloseReason reason)
    {
        if (reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
        {
            return false;
        }

        if (Editor.IsDirty && Log.IsEnabled(LogLevel.Warning))
        {
            Log.TheAppIsShuttingDownWith2();
        }

        return true;
    }

    private async Task CloseWhenAllowedAsync(Task<bool> guard)
    {
        bool allowed;
        try
        {
            allowed = await guard;
        }
        catch (Exception ex)
        {
            Log.AskingBeforeTheScenarioEditorCloses(ex);

            allowed = false;
        }

        _pendingClose = null;
        if (!allowed)
        {
            return;
        }

        // The close's commit point: a copy edited (or a save started) after the guard answered closes only once OnClosing
        // has asked again, so the window closes over a clean, not-saving copy or one the user discarded.
        _closeAllowed = (!Editor.IsDirty) && (!Editor.IsSaving);
        Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Browser.PropertyChanged -= OnBrowserPropertyChanged;
        Editor.GoToFindingRequested -= OnGoToFinding;
        Editor.GoToYaatOnlyPartRequested -= OnGoToYaatOnlyPart;
        Editor.PresetRevealRequested -= OnPresetRevealRequested;
        UnwireSatellites();
        Editor.Dispose();
        Browser.Dispose();
    }

    // The designer's access: no ARTCC.
    private sealed class NoArtccs : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
    }
}

internal static partial class ScenarioEditorWindowLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Opening the Scenario Editor's scenario list failed")]
    internal static partial void OpeningTheScenarioEditorSScenario(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Asking before the Scenario Editor closes failed")]
    internal static partial void AskingBeforeTheScenarioEditorCloses(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The app is shutting down with unsaved edits in the Scenario Editor; the open copy's unsaved edits are dropped"
    )]
    internal static partial void TheAppIsShuttingDownWith2(this ILogger logger);
}
