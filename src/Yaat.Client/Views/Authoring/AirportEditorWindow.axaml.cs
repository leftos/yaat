using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Models;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.Services.Imagery;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// Tools › Airport Editor: a non-modal window over an <see cref="AirportEditorViewModel"/> with the commands that open a
/// map from the vNAS cache, a file or a folder in a toolbar, the map on an <see cref="AirportEditorCanvas"/>, and the
/// status line along the bottom. It answers the view model's questions itself: the app's file and folder pickers and a
/// small prompt for the airport. The toolbar's Imagery toggle shows the airport's vNAS tower-cab image under the map, or
/// the USGS NAIPPlus tiles once vNAS has none. The mode buttons (and Esc, T, R, P, S, H and F) pick what a click on the
/// map does. Export GeoJSON… (and Ctrl+S) writes the map where the user picks, asking first before it overwrites a file that
/// holds comments. Closing it with unsaved edits asks first, as opening another map over them does (an app or OS shutdown
/// never asks); once closed it cancels an open, an image request and the tile fetches in flight.
/// </summary>
public partial class AirportEditorWindow : Window, IAirportEditorPrompts
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "AirportEditor";

    private const string BaseTitle = "Airport Editor";

    private const string OverwriteButton = "Overwrite";
    private const string SaveElsewhereButton = "Save elsewhere…";
    private const string ExportButtonName = "Export…";
    private const string DiscardButton = "Discard";
    private const string WriteAndCloseButton = "Write and close";
    private const string WriteAndOpenButton = "Write and open";
    private const string CancelButton = "Cancel";

    private static readonly KeyGesture FallbackUndo = new(Key.Z, KeyModifiers.Control);
    private static readonly KeyGesture CtrlY = new(Key.Y, KeyModifiers.Control);

    // One downloader for every Airport Editor the app opens, never disposed: its HttpClient lives as long as the process,
    // so closing a window cannot dispose it under an open still in flight.
    private static readonly Lazy<AirportLayoutDownloader> SharedDownloader = new(() => new AirportLayoutDownloader());

    private static readonly IReadOnlyList<FilePickerFilter> MapFilter = [new FilePickerFilter("Airport map", ["*.geojson", "*.json"])];

    private static readonly IReadOnlyList<FilePickerFilter> ExportFilter = [new FilePickerFilter("GeoJSON", ["*.geojson"])];

    private static readonly ILogger Log = AppLog.CreateLogger("AirportEditorWindow");

    // The folder the last export from any Airport Editor wrote into, for the app's run.
    private static string? _lastExportFolder;

    // The corner the Radius box's text is being typed for: the one selected when the box took focus.
    private AirportEditorCornerKey? _radiusCorner;

    private bool _closeAllowed;
    private Task<bool>? _pendingClose;

    private readonly WindowGeometryHelper _geometry;
    private readonly IFilePickerService _filePicker;
    private readonly UserPreferences _preferences;

    private readonly UsgsImageryTileCache _tiles;
    private readonly (ToggleButton Button, AirportEditorMode Mode)[] _modeButtons;

    // Parameterless ctor for the Avalonia designer / XamlLoader.
    public AirportEditorWindow()
        : this(
            new UserPreferences(),
            prompts => new AirportEditorViewModel(new AirportMapSourceLoader(SharedDownloader.Value), prompts, NoAirportImagery.Instance, null),
            UsgsImageryTileCache.CreateForApp
        ) { }

    /// <summary>Creates the window over the app's vNAS cache, drawing each airport's vNAS tower-cab image under its map.</summary>
    /// <param name="preferences">Keeps the window's position and size, the imagery toggle and its brightness.</param>
    /// <param name="towerCabImagery">
    /// The app's one tower-cab image source, shared by every editor window so a request in flight survives a close.
    /// </param>
    public AirportEditorWindow(UserPreferences preferences, TowerCabAirportImagerySource towerCabImagery)
        : this(
            preferences,
            prompts => new AirportEditorViewModel(new AirportMapSourceLoader(SharedDownloader.Value), prompts, towerCabImagery, preferences.ArtccId),
            UsgsImageryTileCache.CreateForApp
        ) { }

    /// <summary>Creates the window.</summary>
    /// <param name="preferences">Keeps the window's position and size, the imagery toggle and its brightness.</param>
    /// <param name="createViewModel">Builds the view model over the window's own prompts.</param>
    /// <param name="createTileCache">
    /// Builds the USGS tile cache over the callback that repaints the canvas when a tile arrives; the window owns the cache
    /// and disposes it on close.
    /// </param>
    public AirportEditorWindow(
        UserPreferences preferences,
        Func<IAirportEditorPrompts, AirportEditorViewModel> createViewModel,
        Func<Action, UsgsImageryTileCache> createTileCache
    )
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(createViewModel);
        ArgumentNullException.ThrowIfNull(createTileCache);
        InitializeComponent();
        _preferences = preferences;
        _filePicker = FilePickerFactory.Create(this);
        ViewModel = createViewModel(this);
        ViewModel.LastExportFolder ??= _lastExportFolder;
        CanCloseNow = ViewModel.CanCloseAsync;
        ViewModel.SidecarCheckoutFolder = () => preferences.SidecarCheckoutFolder;
        ViewModel.ShowImagery = preferences.AirportEditorShowImagery;
        DataContext = ViewModel;
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 1100, 700);
        _geometry.Restore();
        _tiles = createTileCache(MapCanvas.MarkDirty);
        MapCanvas.TileCache = _tiles;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnProbePropertyChanged;
        ViewModel.PropertyChanged += OnFilletPropertyChanged;
        ViewModel.FitRequested += OnFitRequested;
        MapCanvas.SelectionChanged += OnCanvasSelectionChanged;
        MapCanvas.StandToggleRequested += OnStandToggleRequested;
        MapCanvas.ProbeNodePicked += OnProbeNodePicked;
        MapCanvas.CornerPicked += OnCornerPicked;
        MapCanvas.TangentPinsRequested += OnTangentPinsRequested;
        MapCanvas.EditTarget = ViewModel;
        ViewModel.DrawingCancelRequested += OnDrawingCancelRequested;
        ViewModel.CenterOnRequested += OnCenterOnRequested;
        _modeButtons =
        [
            (SelectModeButton, AirportEditorMode.Select),
            (TaxiwayModeButton, AirportEditorMode.DrawTaxiway),
            (RunwayModeButton, AirportEditorMode.DrawRunway),
            (ParkingModeButton, AirportEditorMode.PlaceParking),
            (SpotModeButton, AirportEditorMode.PlaceSpot),
            (HelipadModeButton, AirportEditorMode.PlaceHelipad),
            (ProbeModeButton, AirportEditorMode.Probe),
            (FilletModeButton, AirportEditorMode.Fillet),
        ];
        foreach ((ToggleButton button, _) in _modeButtons)
        {
            button.Click += OnModeButtonClick;
        }

        ApplyMode();
        Activated += OnActivated;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        PropertyRows.AddHandler(LostFocusEvent, OnPropertyBoxLostFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        GateAreaHost.AddHandler(LostFocusEvent, OnGateAreaBoxLostFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        CornerRadiusBox.LostFocus += OnCornerRadiusBoxLostFocus;
        CornerRadiusBox.GotFocus += OnCornerRadiusBoxGotFocus;
        Closing += OnClosing;
        Closed += OnClosed;
        MapCanvas.ShowImagery = ViewModel.ShowImagery;
        MapCanvas.ImageryBrightness = preferences.AirportEditorImageryBrightness;
        MapCanvas.SnapOptions = preferences.AirportEditorSnapOptions;
        MapCanvas.Image = ViewModel.Image;
        MapCanvas.ImageryProgressText = ViewModel.ImageryProgressText;
        ApplyTilesActive();

        // A view model handed in with a map already open (createViewModel may open one) shows it, fitted once the canvas
        // has a size; a fresh one has none, so this does nothing.
        MapCanvas.Document = ViewModel.Document;
        MapCanvas.TaxiwayMarks = ViewModel.TaxiwayMarks;
        MapCanvas.AreaStands = ViewModel.AreaStands;
        MapCanvas.AreaLegend = ViewModel.AreaLegend;
        MapCanvas.ShownArea = ViewModel.ShownArea;
        MapCanvas.GraphOverlay = GraphOverlayOf(ViewModel);
        MapCanvas.ProbeLayout = ViewModel.Validation?.Layout;
        MapCanvas.ProbeOverlay = ProbeOverlayOf(ViewModel);
        MapCanvas.FilletOverlay = FilletOverlayOf(ViewModel);
        MapCanvas.FitToFeatures();
    }

    /// <summary>Gets the view model the window shows.</summary>
    internal AirportEditorViewModel ViewModel { get; }

    /// <summary>
    /// Gets or sets whether the window may close now: the view model's <see cref="AirportEditorViewModel.CanCloseAsync"/>;
    /// tests replace it.
    /// </summary>
    internal Func<Task<bool>> CanCloseNow { get; set; }

    /// <inheritdoc />
    public async Task<string?> AskAirportIdAsync()
    {
        var input = new TextBox { PlaceholderText = "FAA or ICAO id, e.g. OAK", MinWidth = 220 };
        var ok = new Button { Content = "Open", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var dialog = new Window
        {
            Title = "Open from vNAS cache",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(12),
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Airport" },
                    input,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 6,
                        Children = { ok, cancel },
                    },
                },
            },
        };
        ok.Click += (_, _) => DialogPresenter.Close(dialog, input.Text);
        cancel.Click += (_, _) => DialogPresenter.Close(dialog, null);
        dialog.Opened += (_, _) => input.Focus();
        string? answer = await DialogPresenter.ShowModalAsync<string?>(dialog, this);
        return string.IsNullOrWhiteSpace(answer) ? null : answer.Trim();
    }

    /// <inheritdoc />
    public Task<string?> PickMapFileAsync() => _filePicker.OpenFileAsync(new OpenFileOptions("Open airport map", MapFilter));

    /// <inheritdoc />
    public Task<string?> PickMapFolderAsync() => _filePicker.OpenFolderAsync(new OpenFolderOptions("Open airport map folder"));

    /// <inheritdoc />
    public Task<string?> PickExportFileAsync(string suggestedPath)
    {
        string? folder = Path.GetDirectoryName(suggestedPath);
        var options = new SaveFileOptions("Export GeoJSON", Path.GetFileName(suggestedPath), ExportFilter, DefaultExtension: "geojson")
        {
            StartFolder = string.IsNullOrEmpty(folder) ? null : folder,
        };
        return _filePicker.SaveFileAsync(options);
    }

    /// <inheritdoc />
    public async Task<MapOverwriteChoice> AskOverwriteCommentsAsync(string fileName, MapCommentLines comments)
    {
        var parameters = new MessageBoxCustomParams
        {
            ContentTitle = "Export GeoJSON",
            ContentMessage = AirportEditorPromptText.CommentLoss(fileName, comments),
            ButtonDefinitions =
            [
                new ButtonDefinition { Name = OverwriteButton },
                new ButtonDefinition { Name = SaveElsewhereButton },
                new ButtonDefinition { Name = CancelButton, IsCancel = true },
            ],
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        return await MessageBoxPresenter.ShowCustomAsync(this, parameters) switch
        {
            OverwriteButton => MapOverwriteChoice.Overwrite,
            SaveElsewhereButton => MapOverwriteChoice.SaveElsewhere,
            _ => MapOverwriteChoice.Cancel,
        };
    }

    /// <inheritdoc />
    public async Task<UnsavedMapChoice> AskUnsavedMapChangesAsync(string mapName, string? openingName)
    {
        var parameters = new MessageBoxCustomParams
        {
            ContentTitle = "Unsaved changes",
            ContentMessage = AirportEditorPromptText.UnsavedChanges(mapName, openingName),
            ButtonDefinitions =
            [
                new ButtonDefinition { Name = ExportButtonName, IsDefault = true },
                new ButtonDefinition { Name = DiscardButton },
                new ButtonDefinition { Name = CancelButton, IsCancel = true },
            ],
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        return await MessageBoxPresenter.ShowCustomAsync(this, parameters) switch
        {
            ExportButtonName => UnsavedMapChoice.Export,
            DiscardButton => UnsavedMapChoice.Discard,
            _ => UnsavedMapChoice.Cancel,
        };
    }

    /// <inheritdoc />
    public async Task<UnsavedSidecarChoice> AskUnsavedSidecarAsync(string airportName, bool closing)
    {
        string write = closing ? WriteAndCloseButton : WriteAndOpenButton;
        var parameters = new MessageBoxCustomParams
        {
            ContentTitle = "Unsaved changes",
            ContentMessage = AirportEditorPromptText.UnsavedSidecar(airportName, ViewModel.UnwrittenSidecarKinds),
            ButtonDefinitions =
            [
                new ButtonDefinition { Name = write, IsDefault = true },
                new ButtonDefinition { Name = DiscardButton },
                new ButtonDefinition { Name = CancelButton, IsCancel = true },
            ],
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        string? answer = await MessageBoxPresenter.ShowCustomAsync(this, parameters);
        if (answer == write)
        {
            return UnsavedSidecarChoice.Write;
        }

        return answer == DiscardButton ? UnsavedSidecarChoice.Discard : UnsavedSidecarChoice.Cancel;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AirportEditorViewModel.Document))
        {
            MapCanvas.Document = ViewModel.Document;
        }
        else if (e.PropertyName is nameof(AirportEditorViewModel.SelectedFeatureIndex) or nameof(AirportEditorViewModel.SelectedVertexIndex))
        {
            MapCanvas.Selection = ViewModel.SelectedFeatureIndex is int feature ? new AirportEditorHit(feature, ViewModel.SelectedVertexIndex) : null;
        }
        else if (e.PropertyName == nameof(AirportEditorViewModel.SourceLabel))
        {
            _geometry.SetBaseTitle(ViewModel.SourceLabel.Length > 0 ? $"{BaseTitle} — {ViewModel.SourceLabel}" : BaseTitle);
        }
        else if (e.PropertyName == nameof(AirportEditorViewModel.Mode))
        {
            ApplyMode();
        }
        else if (e.PropertyName == nameof(AirportEditorViewModel.LastExportFolder))
        {
            _lastExportFolder = ViewModel.LastExportFolder;
        }
        else
        {
            OnOtherPropertyChanged(e.PropertyName);
        }
    }

    private void OnOtherPropertyChanged(string? propertyName)
    {
        if (propertyName == nameof(AirportEditorViewModel.TaxiwayMarks))
        {
            MapCanvas.TaxiwayMarks = ViewModel.TaxiwayMarks;
        }
        else if (propertyName == nameof(AirportEditorViewModel.AreaStands))
        {
            MapCanvas.AreaStands = ViewModel.AreaStands;
        }
        else if (propertyName == nameof(AirportEditorViewModel.AreaLegend))
        {
            MapCanvas.AreaLegend = ViewModel.AreaLegend;
        }
        else if (propertyName == nameof(AirportEditorViewModel.ShownArea))
        {
            MapCanvas.ShownArea = ViewModel.ShownArea;
        }
        else if (propertyName is nameof(AirportEditorViewModel.ShowGraph) or nameof(AirportEditorViewModel.Validation))
        {
            OnGraphPropertyChanged();
        }
        else
        {
            OnImageryPropertyChanged(propertyName);
        }
    }

    private void OnImageryPropertyChanged(string? propertyName)
    {
        if (propertyName == nameof(AirportEditorViewModel.Image))
        {
            MapCanvas.Image = ViewModel.Image;
        }
        else if (propertyName == nameof(AirportEditorViewModel.ShowImagery))
        {
            MapCanvas.ShowImagery = ViewModel.ShowImagery;
            _preferences.SetAirportEditorShowImagery(ViewModel.ShowImagery);
        }
        else if (propertyName == nameof(AirportEditorViewModel.ImageryProgressText))
        {
            MapCanvas.ImageryProgressText = ViewModel.ImageryProgressText;
        }
        else if (propertyName == nameof(AirportEditorViewModel.TilesActive))
        {
            ApplyTilesActive();
        }
    }

    // The graph overlay and the probe's layout both come from the same validation, the probe's whatever the Graph toggle says.
    private void OnGraphPropertyChanged()
    {
        MapCanvas.GraphOverlay = GraphOverlayOf(ViewModel);
        MapCanvas.ProbeLayout = ViewModel.Validation?.Layout;
    }

    // A Probe-mode click on a layout node picks it as the probe's next end.
    private void OnProbeNodePicked(int nodeId) => ViewModel.PickProbeNode(nodeId);

    // The probe's picks or route changed: the canvas draws them anew.
    private void OnProbePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (
            e.PropertyName
            is nameof(AirportEditorViewModel.ProbeFrom)
                or nameof(AirportEditorViewModel.ProbeTo)
                or nameof(AirportEditorViewModel.ProbeRoute)
                or nameof(AirportEditorViewModel.ProbeNotFoundText)
        )
        {
            MapCanvas.ProbeOverlay = ProbeOverlayOf(ViewModel);
        }
    }

    // Nothing before the first pick; else the picked ends' positions, the route's node positions in taxi order (empty while
    // there is none) and whether the pathfinder found none, all on the published layout the picks belong to.
    private static AirportEditorProbeOverlay? ProbeOverlayOf(AirportEditorViewModel viewModel)
    {
        if ((viewModel.ProbeFrom is null) || (viewModel.Validation?.Layout is not { } layout))
        {
            return null;
        }

        IReadOnlyList<LatLon> route = viewModel.ProbeRoute is { } found
            ? [.. found.NodeIds.Where(layout.Nodes.ContainsKey).Select(id => layout.Nodes[id].Position)]
            : [];
        return new AirportEditorProbeOverlay(
            PositionOf(layout, viewModel.ProbeFrom),
            PositionOf(layout, viewModel.ProbeTo),
            route,
            viewModel.ProbeNotFoundText is not null
        );
    }

    // A Fillet-mode click on a corner selects it; one away from every corner clears the selection.
    private void OnCornerPicked(AirportEditorCornerKey? corner) => ViewModel.SelectCorner(corner);

    // The report, the mode, the selected corner or a force probe changed: the canvas draws the fillet layer anew.
    private void OnFilletPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (
            e.PropertyName
            is nameof(AirportEditorViewModel.FilletReport)
                or nameof(AirportEditorViewModel.IsFilletMode)
                or nameof(AirportEditorViewModel.SelectedCorner)
                or nameof(AirportEditorViewModel.ForceProbes)
                or nameof(AirportEditorViewModel.CornerPinA)
                or nameof(AirportEditorViewModel.CornerPinB)
        )
        {
            MapCanvas.FilletOverlay = FilletOverlayOf(ViewModel);
        }

        if (e.PropertyName == nameof(AirportEditorViewModel.SelectedCorner))
        {
            OnSelectedCornerChanged();
        }
    }

    // Nothing outside Fillet mode or with nothing to draw; else the report's corners and orphans, and the selected corner
    // with its draft pins.
    private static AirportEditorFilletOverlay? FilletOverlayOf(AirportEditorViewModel viewModel)
    {
        if (
            (!viewModel.IsFilletMode)
            || (AirportEditorFilletOverlay.Of(viewModel.FilletReport, viewModel.SelectedCorner, viewModel.ForceProbes) is not { } overlay)
        )
        {
            return null;
        }

        bool reversed = IsDrawnReversed(overlay, viewModel);
        return overlay with
        {
            SelectedPinA = reversed ? viewModel.CornerPinB : viewModel.CornerPinA,
            SelectedPinB = reversed ? viewModel.CornerPinA : viewModel.CornerPinB,
        };
    }

    // Whether the drawn selected corner names its arms the other way round from the view model's selection key.
    private static bool IsDrawnReversed(AirportEditorFilletOverlay overlay, AirportEditorViewModel viewModel) =>
        (overlay.Selected is { } drawn) && (viewModel.SelectedCorner is { } held) && (drawn != held);

    // A released tangent handle drag pins both arms of the selected corner as one edit.
    // The canvas gives the pins in the drawn corner's arm order.
    private void OnTangentPinsRequested(double aFt, double bFt)
    {
        if ((MapCanvas.FilletOverlay is { } overlay) && (IsDrawnReversed(overlay, ViewModel)))
        {
            ViewModel.SetCornerTangents(bFt, aFt);
            return;
        }

        ViewModel.SetCornerTangents(aFt, bFt);
    }

    // Leaving the Radius box commits what it holds, as Enter does.
    private void OnCornerRadiusBoxLostFocus(object? sender, FocusChangedEventArgs e) => CommitCornerRadius();

    // The Radius box's edits are for the corner selected when it took focus.
    private void OnCornerRadiusBoxGotFocus(object? sender, FocusChangedEventArgs e) => _radiusCorner = ViewModel.SelectedCorner;

    // The Radius box's value is taken for the corner it was typed for, or the box goes back to the draft's radius with the
    // message under it.
    private void CommitCornerRadius()
    {
        if ((_radiusCorner is { } corner) && (!ViewModel.CommitCornerRadius(corner, CornerRadiusBox.Text)))
        {
            CornerRadiusBox.Text = ViewModel.CornerRadiusText;
        }
    }

    // Another corner selected: text typed for the corner before is committed to it, and the box shows the new corner's
    // radius, its edits now for that corner while it keeps focus.
    private void OnSelectedCornerChanged()
    {
        CommitCornerRadius();
        CornerRadiusBox.Text = ViewModel.CornerRadiusText;
        _radiusCorner = CornerRadiusBox.IsFocused ? ViewModel.SelectedCorner : null;
    }

    private static LatLon? PositionOf(AirportGroundLayout layout, int? nodeId) =>
        (nodeId is { } id) && layout.Nodes.TryGetValue(id, out GroundNode? node) ? node.Position : null;

    // Nothing while the toggle is off or before the first result; no graph and no markers for a map that did not parse;
    // else the published layout, the markers of the issues that name a place, and the stands no taxiway reaches.
    private static AirportEditorGraphOverlay? GraphOverlayOf(AirportEditorViewModel viewModel)
    {
        if ((!viewModel.ShowGraph) || (viewModel.Validation is not { } validation))
        {
            return null;
        }

        if (validation.Layout is not { } layout)
        {
            return AirportEditorGraphOverlay.NoGraph;
        }

        var markers = new List<AirportEditorIssueMarker>();
        foreach (AirportEditorIssueRow row in viewModel.Issues)
        {
            if (row.Position is { } at)
            {
                markers.Add(new AirportEditorIssueMarker(at, row.IsError));
            }
        }

        return new AirportEditorGraphOverlay(layout, markers, validation.DisconnectedStands);
    }

    private void OnCenterOnRequested(object? sender, LatLon at) => MapCanvas.CenterOn(at);

    private void OnHelipadBoxClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.ToggleSelectedHelipad();
        // The box has toggled itself by now, and the binding does not push a value equal to its last one.
        HelipadSidecarBox.SetCurrentValue(ToggleButton.IsCheckedProperty, ViewModel.IsSelectedParkingHelipad);
    }

    // An issue row's click centres the map on the issue.
    private void OnIssueRowClick(object? sender, RoutedEventArgs e)
    {
        if ((sender is Button { DataContext: AirportEditorIssueRow row }) && (ViewModel.CenterOnIssueCommand.CanExecute(row)))
        {
            ViewModel.CenterOnIssueCommand.Execute(row);
        }
    }

    // The one place the tile cache is turned on or off: off cancels its fetches, so nothing is fetched while vNAS is
    // pending or has an image, or while imagery is off.
    private void ApplyTilesActive()
    {
        bool active = ViewModel.TilesActive;
        _tiles.SetActive(active);
        MapCanvas.TilesActive = active;
    }

    // The toggle, the brightness and the snap settings are Settings fields: read again whenever the window comes forward,
    // as it does after Settings closes.
    private void OnActivated(object? sender, EventArgs e)
    {
        ViewModel.ShowImagery = _preferences.AirportEditorShowImagery;
        MapCanvas.ImageryBrightness = _preferences.AirportEditorImageryBrightness;
        MapCanvas.SnapOptions = _preferences.AirportEditorSnapOptions;
    }

    private void OnFitRequested(object? sender, EventArgs e) => MapCanvas.FitToFeatures();

    private void OnDrawingCancelRequested(object? sender, EventArgs e) => MapCanvas.CancelDrawing();

    // The canvas follows the view model's mode, and exactly the mode's button is checked (a click on the checked one
    // would otherwise uncheck it).
    private void ApplyMode()
    {
        MapCanvas.Mode = ViewModel.Mode;
        if ((ViewModel.IsProbeMode) || (ViewModel.IsFilletMode))
        {
            // Probe and Fillet modes select no feature: a selection made before would hold the panel and the amber outline.
            MapCanvas.ClearSelectionFromUser();
        }

        foreach ((ToggleButton button, AirportEditorMode mode) in _modeButtons)
        {
            button.IsChecked = mode == ViewModel.Mode;
        }
    }

    private void OnModeButtonClick(object? sender, RoutedEventArgs e)
    {
        foreach ((ToggleButton button, AirportEditorMode mode) in _modeButtons)
        {
            if (ReferenceEquals(button, sender))
            {
                ViewModel.PickMode(mode);
            }
        }

        ApplyMode();
    }

    // The platform's undo and redo keys (Ctrl+Z and Ctrl+Y, Cmd+Z and Cmd+Shift+Z) and Del act on the map, also when a
    // read-only property row marked them handled; an editable text field keeps its own undo, Delete and letter keys, and
    // in a property's value box Enter commits and Esc restores the value.
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (HandleExportKey(e))
        {
            return;
        }

        if ((e.Source is TextBox { Name: "CornerRadiusBox" }) && (e.Key == Key.Enter) && (e.KeyModifiers == KeyModifiers.None))
        {
            CommitCornerRadius();
            e.Handled = true;
            return;
        }

        if (e.Source is TextBox { IsReadOnly: false } box)
        {
            HandlePropertyBoxKey(box, e);
            return;
        }

        if ((!e.Handled) && (HandleModeKey(e)))
        {
            e.Handled = true;
            return;
        }

        IRelayCommand? command = CommandFor(e);
        if (command is null)
        {
            return;
        }

        e.Handled = true;
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    // Ctrl+S (Cmd+S on macOS, the platform's command modifier) runs Export GeoJSON, taking the property value being typed
    // first, from a value box too.
    private bool HandleExportKey(KeyEventArgs e)
    {
        KeyModifiers command = Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if ((e.Key != Key.S) || (e.KeyModifiers != command))
        {
            return false;
        }

        e.Handled = true;
        CommitFocusedProperty();
        if (ViewModel.ExportMapCommand.CanExecute(null))
        {
            ViewModel.ExportMapCommand.Execute(null);
        }

        return true;
    }

    // The property value box with focus applies what it holds, as leaving it would.
    private void CommitFocusedProperty()
    {
        if (FocusManager?.GetFocusedElement() is TextBox { IsReadOnly: false, DataContext: AirportEditorPropertyRow { Editor: { } editor } })
        {
            editor.Commit();
        }
    }

    // The value being typed is taken first. An application or OS shutdown closes without asking; otherwise an answer
    // already known decides this close, and one that asks the user cancels it and closes again once allowed. A close
    // while that answer is pending is cancelled without asking again.
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeAllowed)
        {
            return;
        }

        CommitFocusedProperty();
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
            if ((guard.Exception is { } failure) && (Log.IsEnabled(LogLevel.Error)))
            {
                Log.AskingBeforeTheAirportEditorCloses(failure.GetBaseException());
            }

            e.Cancel = !(guard.IsCompletedSuccessfully && guard.Result);
            return;
        }

        e.Cancel = true;
        _pendingClose = guard;
        _ = CloseWhenAllowedAsync(guard);
    }

    // An application or OS shutdown is never held by the unsaved-changes question, nor asks it: the edits are dropped,
    // with a warning.
    private bool ClosesForShutdown(WindowCloseReason reason)
    {
        if (reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
        {
            return false;
        }

        if (((ViewModel.IsDirty) || (ViewModel.HasUnwrittenSidecarChanges)) && (Log.IsEnabled(LogLevel.Warning)))
        {
            Log.TheAppIsShuttingDownWith();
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
            Log.AskingBeforeTheAirportEditorCloses(ex);

            allowed = false;
        }

        _pendingClose = null;
        if (allowed)
        {
            _closeAllowed = true;
            Close();
        }
    }

    // In the Gate area's Name box Esc restores the name (Enter renames through the box's key binding).
    private static void HandlePropertyBoxKey(TextBox box, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if ((e.Key == Key.Escape) && (box is { Name: "GateAreaNameBox", DataContext: AirportEditorGateAreaPanel panel }))
        {
            panel.RestoreNameCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (box.DataContext is not AirportEditorPropertyRow { Editor: { } editor })
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            editor.Commit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            editor.Cancel();
            e.Handled = true;
        }
    }

    // Leaving a property's value box commits what it holds; a box whose row the commit rebuilt commits nothing.
    private static void OnPropertyBoxLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is TextBox { IsReadOnly: false, DataContext: AirportEditorPropertyRow { Editor: { } editor } })
        {
            editor.Commit();
        }
    }

    // Leaving the Gate area's Name box renames the area to what it holds, as leaving a property's value box commits it.
    private static void OnGateAreaBoxLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is TextBox { Name: "GateAreaNameBox", DataContext: AirportEditorGateAreaPanel panel })
        {
            panel.RenameCommand.Execute(null);
        }
    }

    // Esc, then with no modifier T, R, P, S, H and F pick a mode, and Enter finishes a taxiway drawing.
    private bool HandleModeKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Escape();
            return true;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return false;
        }

        if (e.Key == Key.Enter)
        {
            if (ViewModel.Mode != AirportEditorMode.DrawTaxiway)
            {
                return false;
            }

            MapCanvas.FinishDrawing();
            return true;
        }

        if (ModeOfKey(e.Key) is not { } mode)
        {
            return false;
        }

        ViewModel.PickMode(mode);
        return true;
    }

    private static AirportEditorMode? ModeOfKey(Key key) =>
        key switch
        {
            Key.T => AirportEditorMode.DrawTaxiway,
            Key.R => AirportEditorMode.DrawRunway,
            Key.P => AirportEditorMode.PlaceParking,
            Key.S => AirportEditorMode.PlaceSpot,
            Key.H => AirportEditorMode.PlaceHelipad,
            Key.F => AirportEditorMode.Fillet,
            _ => null,
        };

    // Esc in Probe mode first clears the probe's picks, and in Fillet mode the selected corner. Otherwise it drops a drag or
    // a drawing in progress; with neither, a draw, place, Probe or Fillet mode returns to Select, and Select clears the
    // selection.
    private void Escape()
    {
        if (MapCanvas.CancelTangentDrag())
        {
            return;
        }

        if (((ViewModel.IsProbeMode) && (ViewModel.ClearProbe())) || ((ViewModel.IsFilletMode) && (ViewModel.ClearSelectedCorner())))
        {
            return;
        }

        if ((!MapCanvas.CancelGesture()) && (!ViewModel.ReturnToSelect()))
        {
            MapCanvas.ClearSelectionFromUser();
        }
    }

    // The canvas's click selected something (or nothing): the view model holds the selection the panel shows.
    private void OnCanvasSelectionChanged(object? sender, EventArgs e)
    {
        AirportEditorHit? selection = MapCanvas.Selection;
        ViewModel.SelectedFeatureIndex = selection?.FeatureIndex;
        ViewModel.SelectedVertexIndex = selection?.VertexIndex;
    }

    // A Ctrl+click on a stand while an area is shown adds the stand to that area or takes it out; the selection stays.
    private void OnStandToggleRequested(int featureIndex) => ViewModel.ToggleStandInShownArea(featureIndex);

    // Ctrl+Y redoes off macOS whether or not the platform lists it; without platform settings Ctrl+Z undoes.
    private IRelayCommand? CommandFor(KeyEventArgs e)
    {
        PlatformHotkeyConfiguration? hotkeys = Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration;
        if ((hotkeys?.Undo ?? [FallbackUndo]).Exists(g => g.Matches(e)))
        {
            return ViewModel.UndoCommand;
        }

        if (((hotkeys?.Redo ?? []).Exists(g => g.Matches(e))) || ((!PlatformHelper.IsMacOS) && (CtrlY.Matches(e))))
        {
            return ViewModel.RedoCommand;
        }

        return ((e.Key == Key.Delete) && (e.KeyModifiers == KeyModifiers.None)) ? ViewModel.DeleteSelectedCommand : null;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Closing -= OnClosing;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged -= OnProbePropertyChanged;
        ViewModel.PropertyChanged -= OnFilletPropertyChanged;
        ViewModel.FitRequested -= OnFitRequested;
        MapCanvas.SelectionChanged -= OnCanvasSelectionChanged;
        MapCanvas.StandToggleRequested -= OnStandToggleRequested;
        MapCanvas.ProbeNodePicked -= OnProbeNodePicked;
        MapCanvas.CornerPicked -= OnCornerPicked;
        MapCanvas.TangentPinsRequested -= OnTangentPinsRequested;
        CornerRadiusBox.LostFocus -= OnCornerRadiusBoxLostFocus;
        CornerRadiusBox.GotFocus -= OnCornerRadiusBoxGotFocus;
        MapCanvas.EditTarget = null;
        ViewModel.DrawingCancelRequested -= OnDrawingCancelRequested;
        ViewModel.CenterOnRequested -= OnCenterOnRequested;
        foreach ((ToggleButton button, _) in _modeButtons)
        {
            button.Click -= OnModeButtonClick;
        }

        Activated -= OnActivated;
        RemoveHandler(KeyDownEvent, OnWindowKeyDown);
        PropertyRows.RemoveHandler(LostFocusEvent, OnPropertyBoxLostFocus);
        GateAreaHost.RemoveHandler(LostFocusEvent, OnGateAreaBoxLostFocus);

        // The canvas first: its Dispose waits out a frame in progress, so no frame draws once the view model and the
        // cache let go of their images (which are dropped, never disposed: a published SKImage stays valid).
        MapCanvas.Dispose();
        ViewModel.Dispose();
        _tiles.Dispose();
    }
}

internal static partial class AirportEditorWindowLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Asking before the Airport Editor closes failed")]
    internal static partial void AskingBeforeTheAirportEditorCloses(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The app is shutting down with unsaved edits or unwritten sidecar marks in the Airport Editor; they are dropped"
    )]
    internal static partial void TheAppIsShuttingDownWith(this ILogger logger);
}
