using System.ComponentModel;
using Avalonia.Data;
using Avalonia.Interactivity;
using Yaat.Client.Services.Registry;
using Yaat.Client.ViewModels.Authoring;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Tools menu's satellite windows — the spawn planner, the Scenario Metrics, the route composer and the N-number finder:
/// each opens once, modeless and owned by the editor, a second click brings it forward, and it closes when the open copy
/// closes or changes and when the editor closes. Apply Route, from the Tools menu or the aircraft detail's button, opens
/// modal over the editor for the selected aircraft. Export RPO sheet is over the shown ARTCC, not the open copy: enabled
/// whenever an ARTCC is shown, it stays open when the copy closes or changes, and closes when the shown ARTCC switches and
/// when the editor closes. Search and replace is ARTCC-scoped the same way, always enabled (with no ARTCC shown a click
/// opens nothing): one modeless window that a second click brings forward, staying open when the copy closes or changes.
/// Procedure fixup is ARTCC-scoped the same way as Search and replace.
/// </summary>
public partial class ScenarioEditorWindow
{
    private SpawnPlannerWindow? _spawnPlannerWindow;

    private ScenarioMetricsWindow? _metricsWindow;

    private RouteComposerWindow? _routeComposerWindow;

    private RpoSheetWindow? _rpoSheetWindow;

    private ScenarioSearchWindow? _searchWindow;

    private ProcedureFixupWindow? _fixupWindow;

    private NNumberFinderWindow? _nNumberFinderWindow;

    private FlightStripEditorWindow? _flightStripEditorWindow;

    private NNumberStoreCache? _nNumberCache;

    // Set while Apply Route is open, so a second request does nothing.
    private bool _applyRouteOpen;

    /// <summary>Gets or sets the registry store cache the N-number finder reads and builds; the app's shared one by default.</summary>
    internal NNumberStoreCache NNumberCache
    {
        get => _nNumberCache ??= NNumberServices.Shared.Value;
        set => _nNumberCache = value;
    }

    private void WireSatellites()
    {
        SpawnPlannerMenuItem.Click += OnSpawnPlannerClick;
        MetricsMenuItem.Click += OnMetricsClick;
        RouteComposerMenuItem.Click += OnRouteComposerClick;
        ApplyRouteMenuItem.Click += OnApplyRouteClick;
        RpoSheetMenuItem.Click += OnRpoSheetClick;
        NNumberFinderMenuItem.Click += OnNNumberFinderClick;
        SearchReplaceMenuItem.Click += OnSearchReplaceClick;
        ProcedureFixupMenuItem.Click += OnProcedureFixupClick;
        Browser.PropertyChanged += OnRpoSheetBrowserChanged;
        Browser.PropertyChanged += OnSearchBrowserChanged;
        Browser.PropertyChanged += OnFixupBrowserChanged;
        RpoSheetMenuItem.Bind(IsEnabledProperty, CompiledBinding.Create<ScenarioBrowserViewModel, bool>(vm => vm.HasArtcc, source: Browser));
        AircraftView.ApplyRouteRequested += OnApplyRouteRequested;
        AircraftView.FlightStripEditorRequested += OnFlightStripEditorRequested;
        Editor.SatellitesClosing += OnSatellitesClosing;
    }

    private void UnwireSatellites()
    {
        SpawnPlannerMenuItem.Click -= OnSpawnPlannerClick;
        MetricsMenuItem.Click -= OnMetricsClick;
        RouteComposerMenuItem.Click -= OnRouteComposerClick;
        ApplyRouteMenuItem.Click -= OnApplyRouteClick;
        RpoSheetMenuItem.Click -= OnRpoSheetClick;
        NNumberFinderMenuItem.Click -= OnNNumberFinderClick;
        SearchReplaceMenuItem.Click -= OnSearchReplaceClick;
        ProcedureFixupMenuItem.Click -= OnProcedureFixupClick;
        Browser.PropertyChanged -= OnRpoSheetBrowserChanged;
        Browser.PropertyChanged -= OnSearchBrowserChanged;
        Browser.PropertyChanged -= OnFixupBrowserChanged;
        AircraftView.ApplyRouteRequested -= OnApplyRouteRequested;
        AircraftView.FlightStripEditorRequested -= OnFlightStripEditorRequested;
        Editor.SatellitesClosing -= OnSatellitesClosing;
        CloseSatellites();
        // ARTCC-scoped, so not among the satellites the open copy closes; they close with the editor only.
        _rpoSheetWindow?.Close();
        _searchWindow?.Close();
        _fixupWindow?.Close();
    }

    private void OnSpawnPlannerClick(object? sender, RoutedEventArgs e) => OpenSpawnPlanner();

    private void OpenSpawnPlanner()
    {
        if (_spawnPlannerWindow is { } open)
        {
            open.RestoreAndActivate();
            return;
        }

        if (Editor.CreateSpawnPlanner() is not { } planner)
        {
            return;
        }

        var window = SpawnPlannerWindow.Create(planner, _preferences, OpenCopyName());
        window.Closed += OnSpawnPlannerClosed;
        _spawnPlannerWindow = window;
        window.Show(this);
    }

    private void OnMetricsClick(object? sender, RoutedEventArgs e) => OpenMetrics();

    private void OpenMetrics()
    {
        if (_metricsWindow is { } open)
        {
            open.RestoreAndActivate();
            return;
        }

        if (Editor.CreateMetrics() is not { } metrics)
        {
            return;
        }

        var window = ScenarioMetricsWindow.Create(metrics, _preferences, OpenCopyName());
        window.Closed += OnMetricsClosed;
        _metricsWindow = window;
        window.Show(this);
    }

    // The window disposed its metrics; the editor stops refreshing them.
    private void OnMetricsClosed(object? sender, EventArgs e)
    {
        if (sender is not ScenarioMetricsWindow window)
        {
            return;
        }

        window.Closed -= OnMetricsClosed;
        if (window.DataContext is ScenarioMetricsViewModel metrics)
        {
            Editor.ReleaseMetrics(metrics);
        }

        if (ReferenceEquals(window, _metricsWindow))
        {
            _metricsWindow = null;
        }
    }

    private void OnNNumberFinderClick(object? sender, RoutedEventArgs e) => OpenNNumberFinder();

    private void OpenNNumberFinder()
    {
        if (_nNumberFinderWindow is { } open)
        {
            open.RestoreAndActivate();
            return;
        }

        if (Editor.CreateNNumberFinder(NNumberCache) is not { } finder)
        {
            return;
        }

        var window = NNumberFinderWindow.Create(finder, _preferences, OpenCopyName());
        window.Closed += OnNNumberFinderClosed;
        _nNumberFinderWindow = window;
        window.Show(this);
    }

    // The window disposed its finder; the editor stops refreshing it.
    private void OnNNumberFinderClosed(object? sender, EventArgs e)
    {
        if (sender is not NNumberFinderWindow window)
        {
            return;
        }

        window.Closed -= OnNNumberFinderClosed;
        if (window.DataContext is NNumberFinderViewModel finder)
        {
            Editor.ReleaseNNumberFinder(finder);
        }

        if (ReferenceEquals(window, _nNumberFinderWindow))
        {
            _nNumberFinderWindow = null;
        }
    }

    private void OnRouteComposerClick(object? sender, RoutedEventArgs e) => OpenRouteComposer();

    private void OpenRouteComposer()
    {
        if (_routeComposerWindow is { } open)
        {
            open.RestoreAndActivate();
            return;
        }

        if (Editor.CreateRouteComposerContext() is not { } context)
        {
            return;
        }

        var window = RouteComposerWindow.Create(context, Editor.Routes, _preferences);
        window.Closed += OnRouteComposerClosed;
        _routeComposerWindow = window;
        window.Show(this);
    }

    private void OnFlightStripEditorRequested(object? sender, EventArgs e) => OpenFlightStripEditor();

    // A Flight Strip Editor locked row's link: the Aircraft tab comes forward with the preset's row in view, once laid out.
    private void OnPresetRevealRequested(object? sender, ScenarioPresetRowViewModel row)
    {
        AircraftTab.IsSelected = true;
        this.RestoreAndActivate();
        AircraftView.RevealPreset(row);
    }

    // The Flight Strip Editor over the selected aircraft, once a field still being typed in is committed; one window, a
    // second request brings it forward.
    private void OpenFlightStripEditor()
    {
        if (_flightStripEditorWindow is { } open)
        {
            open.RestoreAndActivate();
            return;
        }

        GeneralView.CommitFocusedField();
        AircraftView.CommitFocusedField();
        if (Editor.CreateFlightStripEditor() is not { } strips)
        {
            return;
        }

        var window = FlightStripEditorWindow.Create(strips, _preferences);
        window.Closed += OnFlightStripEditorClosed;
        _flightStripEditorWindow = window;
        window.Show(this);
    }

    // The window disposed its editor; the editor stops refreshing it.
    private void OnFlightStripEditorClosed(object? sender, EventArgs e)
    {
        if (sender is not FlightStripEditorWindow window)
        {
            return;
        }

        window.Closed -= OnFlightStripEditorClosed;
        if (window.DataContext is FlightStripEditorViewModel strips)
        {
            Editor.ReleaseFlightStripEditor(strips);
        }

        if (ReferenceEquals(window, _flightStripEditorWindow))
        {
            _flightStripEditorWindow = null;
        }
    }

    private async void OnApplyRouteClick(object? sender, RoutedEventArgs e) => await OpenApplyRouteAsync();

    private async void OnApplyRouteRequested(object? sender, EventArgs e) => await OpenApplyRouteAsync();

    // Apply Route for the selected aircraft, modal over the editor, once a field still being typed in is committed, so the
    // stamp starts from the aircraft as shown; nothing with no aircraft selected or one already open.
    private async Task OpenApplyRouteAsync()
    {
        if (_applyRouteOpen)
        {
            return;
        }

        GeneralView.CommitFocusedField();
        AircraftView.CommitFocusedField();
        if ((Editor.Aircraft is not { } aircraft) || (Editor.CreateApplyRoute() is not { } applyRoute))
        {
            return;
        }

        _applyRouteOpen = true;
        using IDisposable flow = Editor.BeginQuestionFlow();
        try
        {
            var window = ApplyRouteWindow.Create(applyRoute, aircraft, _preferences, () => Editor.CreateApplyRouteFinder(applyRoute));
            await window.ShowAsync(this);
        }
        finally
        {
            _applyRouteOpen = false;
        }
    }

    private void OnRpoSheetClick(object? sender, RoutedEventArgs e) => OpenRpoSheet();

    private void OpenRpoSheet()
    {
        if (_rpoSheetWindow is { } open)
        {
            open.RestoreAndActivate();
            return;
        }

        // The save prompt shows over the window, which exists by the time Export can be pressed.
        RpoSheetWindow? window = null;
        if (Editor.CreateRpoSheet(name => window?.PickSavePathAsync(name) ?? Task.FromResult<string?>(null)) is not { } sheet)
        {
            return;
        }

        window = RpoSheetWindow.Create(sheet, _preferences);
        window.Closed += OnRpoSheetClosed;
        _rpoSheetWindow = window;
        window.Show(this);
    }

    // The window lists one ARTCC's copies; once another ARTCC is shown it closes, and the next click opens one for it.
    private void OnRpoSheetBrowserChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (
            (e.PropertyName == nameof(ScenarioBrowserViewModel.SelectedArtcc))
            && (_rpoSheetWindow is { DataContext: RpoSheetViewModel sheet } window)
            && !string.Equals(sheet.ArtccId, Browser.SelectedArtcc, StringComparison.Ordinal)
        )
        {
            window.Close();
        }
    }

    private void OnRpoSheetClosed(object? sender, EventArgs e)
    {
        if (sender is not RpoSheetWindow window)
        {
            return;
        }

        window.Closed -= OnRpoSheetClosed;
        if (ReferenceEquals(window, _rpoSheetWindow))
        {
            _rpoSheetWindow = null;
        }
    }

    private void OnSearchReplaceClick(object? sender, RoutedEventArgs e) => OpenSearchReplace();

    private void OpenSearchReplace()
    {
        if (_searchWindow is { } open)
        {
            open.RestoreAndActivate();
            return;
        }

        if (Editor.CreateSearchReplace() is not { } search)
        {
            return;
        }

        var window = ScenarioSearchWindow.Create(search, _preferences);
        window.Closed += OnSearchClosed;
        _searchWindow = window;
        window.Show(this);
    }

    // The window searches one ARTCC; once another ARTCC is shown it closes, and the next click opens one for it.
    private void OnSearchBrowserChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (
            (e.PropertyName == nameof(ScenarioBrowserViewModel.SelectedArtcc))
            && (_searchWindow is { DataContext: ScenarioSearchViewModel search } window)
            && !string.Equals(search.ArtccId, Browser.SelectedArtcc, StringComparison.Ordinal)
        )
        {
            window.Close();
        }
    }

    private void OnSearchClosed(object? sender, EventArgs e)
    {
        if (sender is not ScenarioSearchWindow window)
        {
            return;
        }

        window.Closed -= OnSearchClosed;
        if (ReferenceEquals(window, _searchWindow))
        {
            _searchWindow = null;
        }
    }

    private void OnProcedureFixupClick(object? sender, RoutedEventArgs e) => OpenProcedureFixup();

    private void OpenProcedureFixup()
    {
        if (_fixupWindow is { } open)
        {
            open.RestoreAndActivate();
            return;
        }

        if (Editor.CreateProcedureFixup() is not { } fixup)
        {
            return;
        }

        var window = ProcedureFixupWindow.Create(fixup, _preferences, fixup.Title);
        window.Closed += OnFixupClosed;
        _fixupWindow = window;
        window.Show(this);
    }

    // The window fixes one ARTCC; once another ARTCC is shown it closes, and the next click opens one for it.
    private void OnFixupBrowserChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (
            (e.PropertyName == nameof(ScenarioBrowserViewModel.SelectedArtcc))
            && (_fixupWindow is { DataContext: ProcedureFixupViewModel fixup } window)
            && !string.Equals(fixup.ArtccId, Browser.SelectedArtcc, StringComparison.Ordinal)
        )
        {
            window.Close();
        }
    }

    private void OnFixupClosed(object? sender, EventArgs e)
    {
        if (sender is not ProcedureFixupWindow window)
        {
            return;
        }

        window.Closed -= OnFixupClosed;
        if (ReferenceEquals(window, _fixupWindow))
        {
            _fixupWindow = null;
        }
    }

    // The open copy's name for a satellite's title; its id when the name is empty.
    private string OpenCopyName() => (Editor.General is { Name: { Length: > 0 } name }) ? name : (Editor.Session?.ScenarioId ?? "");

    // The window disposed its planner; the editor stops refreshing it.
    private void OnSpawnPlannerClosed(object? sender, EventArgs e)
    {
        if (sender is not SpawnPlannerWindow window)
        {
            return;
        }

        window.Closed -= OnSpawnPlannerClosed;
        if (window.DataContext is SpawnPlannerViewModel planner)
        {
            Editor.ReleaseSpawnPlanner(planner);
        }

        if (ReferenceEquals(window, _spawnPlannerWindow))
        {
            _spawnPlannerWindow = null;
        }
    }

    private void OnRouteComposerClosed(object? sender, EventArgs e)
    {
        if (sender is not RouteComposerWindow window)
        {
            return;
        }

        window.Closed -= OnRouteComposerClosed;
        if (ReferenceEquals(window, _routeComposerWindow))
        {
            _routeComposerWindow = null;
        }
    }

    private void OnSatellitesClosing(object? sender, EventArgs e) => CloseSatellites();

    private void CloseSatellites()
    {
        _spawnPlannerWindow?.Close();
        _metricsWindow?.Close();
        _routeComposerWindow?.Close();
        _nNumberFinderWindow?.Close();
        _flightStripEditorWindow?.Close();
    }
}
