using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Yaat.Client.Input;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.Services.Imagery;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Authoring.Imagery;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Airport Editor's map: draws the open map's features through an <see cref="AirportEditorRenderer"/>, pans on a
/// middle drag or a left drag with Space held (the right button is kept for its context menus), pans with the wheel and
/// zooms with Ctrl+wheel, and fits itself to the map. In
/// Select mode a left press selects the feature under it (or a vertex of the selected line), Esc clears the selection,
/// the feature under the pointer is highlighted, and a right click selects as a left press does and opens its menu. A
/// left press on a vertex of the selected line, or on a point, that moves past the platform's tap size drags it, snapped,
/// with a live preview; the release hands one move to <see cref="EditTarget"/>, as the menu's edit items do. In a draw
/// or place mode (<see cref="Mode"/>) a left press adds a snapped vertex to the drawing in progress or places a point
/// instead, and never selects or drags. The canvas never changes the map itself.
/// </summary>
public sealed partial class AirportEditorCanvas : MapCanvasBase, IDisposable
{
    /// <summary>The Select mode's HUD text.</summary>
    public const string ModeText = "Select";

    // A right press and release farther apart than this is a drag, which opens no menu.
    private const double ClickSlop = 4;

    // How far one unit of wheel or two-finger scroll travel pans the map: one wheel notch is one unit.
    private const double WheelPanPixels = 40;

    private static readonly ILogger Log = AppLog.CreateLogger("AirportEditorCanvas");

    private readonly AirportEditorRenderer _renderer = new();

    // The render thread holds the lock for the whole draw, so Dispose cannot free the renderer's Skia objects under it.
    private readonly Lock _renderLock = new();

    private AirportMapDocument? _document;
    private AirportEditorScene _scene = AirportEditorScene.Empty;
    private AirportEditorHit? _selection;
    private AirportEditorHit? _hover;
    private Point? _rightPressAt;
    private VertexDrag? _drag;
    private TowerCabImage? _image;
    private bool _showImagery = true;
    private int _imageryBrightness = 50;
    private UsgsImageryTileCache? _tileCache;
    private bool _tilesActive;
    private string? _imageryProgressText;
    private IReadOnlyDictionary<string, MovementAreaMark> _taxiwayMarks = AirportEditorRenderSnapshot.NoMarks;
    private IReadOnlyDictionary<string, int> _areaStands = AirportEditorRenderSnapshot.NoAreaStands;
    private IReadOnlyList<AirportEditorAreaLegendRow> _areaLegend = AirportEditorRenderSnapshot.NoAreaLegend;
    private AirportEditorGraphOverlay? _graphOverlay;
    private AirportEditorProbeOverlay? _probeOverlay;

    // Where the pointer last moved over the canvas, or null once it has left.
    private Point? _pointerAt;

    // Space held over the focused canvas: a left press while it is held pans instead of drawing, dragging or selecting.
    private bool _spaceHeld;

    // The left button's press started a pan, which lasts until the button is released even if Space is released first.
    private bool _leftPanArmed;

    // Tells a lost left-button release from a touch-display Mac finger pan, whose moves carry no left-button flag.
    private HeldButtonLatch _leftPanLatch;

    // The latch's verdict from the latest move, which IsPanHeld reads: true once a move reported the left button released unseen.
    private bool _leftPanReleased;

    // A press whose release has not arrived: a capture loss seen while it is set came without its release.
    private bool _pressInProgress;
    private ContextMenu? _activeContextMenu;
    private Func<string, Task>? _clipboardWriter;
    private bool _fitPending;
    private bool _disposed;

    /// <summary>Raised on the UI thread when a click, a right click or Esc changes <see cref="Selection"/>.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>
    /// Raised on the UI thread by a Ctrl+click (Cmd on macOS) on a parking point while <see cref="ShownArea"/> is set: the
    /// feature's index in the map, for the window to add the stand to the shown area or take it out.
    /// </summary>
    public event Action<int>? StandToggleRequested;

    /// <summary>
    /// Raised on the UI thread by a left click in Probe mode on a node of <see cref="ProbeLayout"/>: the node's id, for the
    /// window to pick it as a probe end. A click away from every node raises nothing.
    /// </summary>
    public event Action<int>? ProbeNodePicked;

    /// <summary>Gets or sets the map drawn; set on the UI thread. A plain property, read into each frame's snapshot.</summary>
    public AirportMapDocument? Document
    {
        get => _document;
        set
        {
            if (ReferenceEquals(_document, value))
            {
                return;
            }

            // A drag in progress and an open menu hold the old map's indices, so neither outlives it.
            CloseContextMenu();
            if (_drag is not null)
            {
                CancelDrag();
            }

            _document = value;
            _scene = AirportEditorScene.Build(value);
            _hover = null;
            MarkDirty();
        }
    }

    /// <summary>
    /// Gets or sets the selected feature and, for a line, its selected vertex, or null when nothing is selected; set on
    /// the UI thread. Setting it raises no <see cref="SelectionChanged"/>: that is for the user's own clicks.
    /// </summary>
    public AirportEditorHit? Selection
    {
        get => _selection;
        set
        {
            if (_selection == value)
            {
                return;
            }

            _selection = value;
            MarkDirty();
        }
    }

    /// <summary>
    /// Gets or sets the tower-cab image drawn under the map, or null for none; set on the UI thread. The canvas never
    /// disposes it: a frame on the render thread may still be drawing it.
    /// </summary>
    public TowerCabImage? Image
    {
        get => _image;
        set
        {
            if (!ReferenceEquals(_image, value))
            {
                _image = value;
                MarkDirty();
            }
        }
    }

    /// <summary>Gets or sets a value indicating whether <see cref="Image"/> is drawn; set on the UI thread.</summary>
    public bool ShowImagery
    {
        get => _showImagery;
        set
        {
            if (_showImagery != value)
            {
                _showImagery = value;
                MarkDirty();
            }
        }
    }

    /// <summary>Gets or sets the image's opacity, 0 to 100; set on the UI thread.</summary>
    public int ImageryBrightness
    {
        get => _imageryBrightness;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (_imageryBrightness != clamped)
            {
                _imageryBrightness = clamped;
                MarkDirty();
            }
        }
    }

    /// <summary>
    /// Gets or sets the USGS tile cache the frames ask for tiles, or null for none; set on the UI thread. The window owns
    /// it and disposes it after the canvas.
    /// </summary>
    public UsgsImageryTileCache? TileCache
    {
        get => _tileCache;
        set
        {
            if (!ReferenceEquals(_tileCache, value))
            {
                _tileCache = value;
                MarkDirty();
            }
        }
    }

    /// <summary>Gets or sets a value indicating whether the USGS tiles are drawn (the view model's TilesActive); UI thread.</summary>
    public bool TilesActive
    {
        get => _tilesActive;
        set
        {
            if (_tilesActive != value)
            {
                _tilesActive = value;
                MarkDirty();
            }
        }
    }

    /// <summary>Gets or sets the marked taxiways by name, tinted by their mark on the map; set on the UI thread.</summary>
    public IReadOnlyDictionary<string, MovementAreaMark> TaxiwayMarks
    {
        get => _taxiwayMarks;
        set
        {
            if (!ReferenceEquals(_taxiwayMarks, value))
            {
                _taxiwayMarks = value;
                MarkDirty();
            }
        }
    }

    /// <summary>Gets or sets the stands the gate areas cover and their colours' places in the palette; set on the UI thread.</summary>
    public IReadOnlyDictionary<string, int> AreaStands
    {
        get => _areaStands;
        set
        {
            if (!ReferenceEquals(_areaStands, value))
            {
                _areaStands = value;
                MarkDirty();
            }
        }
    }

    /// <summary>Gets or sets the map's area legend, drawn under the movement-area legend; set on the UI thread.</summary>
    public IReadOnlyList<AirportEditorAreaLegendRow> AreaLegend
    {
        get => _areaLegend;
        set
        {
            if (!ReferenceEquals(_areaLegend, value))
            {
                _areaLegend = value;
                MarkDirty();
            }
        }
    }

    /// <summary>
    /// Gets or sets the ground graph drawn over the map, or null while the Graph toggle is off; set on the UI thread.
    /// </summary>
    internal AirportEditorGraphOverlay? GraphOverlay
    {
        get => _graphOverlay;
        set
        {
            if (!ReferenceEquals(_graphOverlay, value))
            {
                _graphOverlay = value;
                MarkDirty();
            }
        }
    }

    /// <summary>
    /// Gets or sets the published layout whose nodes a Probe-mode click picks, whatever the Graph toggle says, or null before
    /// the first validation or for a map that did not parse; set on the UI thread.
    /// </summary>
    internal AirportGroundLayout? ProbeLayout { get; set; }

    /// <summary>Gets or sets what the taxi probe draws over the map, or null with nothing picked; set on the UI thread.</summary>
    internal AirportEditorProbeOverlay? ProbeOverlay
    {
        get => _probeOverlay;
        set
        {
            if (!ReferenceEquals(_probeOverlay, value))
            {
                _probeOverlay = value;
                MarkDirty();
            }
        }
    }

    /// <summary>
    /// Gets or sets the area the Gate area section shows, or null when it shows none: a Ctrl+click on a stand toggles it in
    /// that area only while one is shown, and otherwise selects as a plain click. Set on the UI thread.
    /// </summary>
    public string? ShownArea { get; set; }

    /// <summary>Gets or sets the vNAS download's progress line, or null while nothing downloads; set on the UI thread.</summary>
    public string? ImageryProgressText
    {
        get => _imageryProgressText;
        set
        {
            if (_imageryProgressText != value)
            {
                _imageryProgressText = value;
                MarkDirty();
            }
        }
    }

    /// <summary>
    /// Gets or sets what the canvas's drags and edit menu items ask to change the map, or null for none (a drag then
    /// previews and applies nothing); set on the UI thread.
    /// </summary>
    public IAirportEditorEditTarget? EditTarget { get; set; }

    /// <summary>
    /// Gets or sets what a drag or a drawing snaps to and how close a target must be; the window sets it from the user's
    /// preferences. Set on the UI thread.
    /// </summary>
    public SnapOptions SnapOptions { get; set; } = SnapOptions.Default;

    /// <summary>Gets what the pointer is over, or null when nothing is. Test seam.</summary>
    internal AirportEditorHit? Hover => _hover;

    /// <summary>Gets a value indicating whether the canvas has been disposed. Test seam.</summary>
    internal bool IsDisposed
    {
        get
        {
            lock (_renderLock)
            {
                return _disposed;
            }
        }
    }

    /// <summary>Gets the context menu open now, or null when none is. Test seam.</summary>
    internal ContextMenu? ActiveContextMenu => _activeContextMenu;

    /// <summary>
    /// Gets or sets the writer Copy coordinates hands its text to: the TopLevel clipboard's, until a test replaces it.
    /// Test seam.
    /// </summary>
    internal Func<string, Task> ClipboardWriter
    {
        get => _clipboardWriter ??= WriteClipboardAsync;
        set => _clipboardWriter = value;
    }

    /// <inheritdoc />
    protected override MouseButton PanButton => MouseButton.Middle;

    /// <inheritdoc />
    protected override bool IsPanPress(PointerPointProperties props) =>
        props.PointerUpdateKind.GetMouseButton() switch
        {
            MouseButton.Middle => true,
            MouseButton.Left => _spaceHeld,
            _ => false,
        };

    /// <inheritdoc />
    protected override bool IsPanHeld(PointerPointProperties props) => props.IsMiddleButtonPressed || (_leftPanArmed && !_leftPanReleased);

    /// <summary>
    /// Fits the view to the box around every feature of the open map, with the viewport's own margin; a canvas not yet
    /// laid out fits once it has a size. Does nothing when no feature has a position.
    /// </summary>
    public void FitToFeatures()
    {
        if (_scene.Bounds is not { } bounds)
        {
            return;
        }

        if ((Viewport.PixelWidth <= 0) || (Viewport.PixelHeight <= 0))
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        Viewport.FitBounds(bounds.MinLat, bounds.MaxLat, bounds.MinLon, bounds.MaxLon);
        OnViewportChanged();
        MarkDirty();
    }

    /// <summary>
    /// Centres the view on the box around a drawn feature's positions; a line is also zoomed so the box fills the view
    /// with the margin <see cref="FitToFeatures"/> keeps, a point keeps the zoom. Does nothing for a feature not drawn.
    /// </summary>
    /// <param name="featureIndex">The feature's index in the map.</param>
    public void ZoomToFeature(int featureIndex)
    {
        AirportEditorShape? shape = _scene.Shapes.FirstOrDefault(s => s.FeatureIndex == featureIndex);
        if ((shape is null) || (AirportEditorBounds.Of(shape.Positions) is not { } box))
        {
            return;
        }

        if (AirportEditorHitTest.IsLine(shape.Kind))
        {
            Viewport.FitBounds(box.MinLat, box.MaxLat, box.MinLon, box.MaxLon);
        }
        else
        {
            Viewport.CenterLat = (box.MinLat + box.MaxLat) / 2;
            Viewport.CenterLon = (box.MinLon + box.MaxLon) / 2;
        }

        OnViewportChanged();
        MarkDirty();
    }

    /// <summary>Centres the view on a position, keeping the zoom, as <see cref="ZoomToFeature"/> does for a point.</summary>
    /// <param name="at">The position.</param>
    public void CenterOn(LatLon at)
    {
        Viewport.CenterLat = at.Lat;
        Viewport.CenterLon = at.Lon;
        OnViewportChanged();
        MarkDirty();
    }

    /// <summary>Frees the renderer's Skia objects; the canvas draws nothing afterwards.</summary>
    public void Dispose()
    {
        lock (_renderLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _renderer.Dispose();
        }
    }

    /// <summary>Draws the current frame into a bitmap the canvas's size. Test seam.</summary>
    /// <returns>The frame; the caller disposes it.</returns>
    internal SKBitmap RenderForTesting()
    {
        var bitmap = new SKBitmap(Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height));
        using var canvas = new SKCanvas(bitmap);
        Draw(canvas, Viewport.Clone(), CreateRenderSnapshot());
        canvas.Flush();
        return bitmap;
    }

    /// <inheritdoc />
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_fitPending)
        {
            FitToFeatures();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        MouseButton button = e.GetCurrentPoint(this).Properties.PointerUpdateKind.GetMouseButton();
        if (button == MouseButton.Left)
        {
            _leftPanArmed = _spaceHeld;
            _leftPanLatch.Reset();
            _leftPanReleased = false;
        }

        base.OnPointerPressed(e);
        _pressInProgress = true;
        if (button == MouseButton.Left)
        {
            CloseContextMenu();
            Focus();
            if (_spaceHeld)
            {
                // The base starts the pan: this press never draws, drags or selects.
                e.Handled = true;
                return;
            }

            LeftPressAt(e, e.GetPosition(this));
            e.Handled = true;
        }
        else if (button == MouseButton.Right)
        {
            Focus();
            _rightPressAt = e.GetPosition(this);
            e.Handled = true;
        }
        else
        {
            // The base pans on the middle button, and the focused canvas is what hears Space.
            Focus();
        }
    }

    // A left press without Space: Select selects or drags, Probe picks the nearest layout node, Fillet the nearest corner,
    // the rest draw or place.
    private void LeftPressAt(PointerPressedEventArgs e, Point at)
    {
        if (_mode == AirportEditorMode.Select)
        {
            if (!ToggleStandAt(e, at))
            {
                SelectAt(at);
                StartDrag(e, at);
            }
        }
        else if (_mode == AirportEditorMode.Probe)
        {
            if (AirportEditorNodePick.Nearest(ProbeLayout, Viewport, at, TapSize(e.Pointer.Type)) is { } nodeId)
            {
                ProbeNodePicked?.Invoke(nodeId);
            }
        }
        else if (_mode == AirportEditorMode.Fillet)
        {
            FilletPressAt(e, at);
        }
        else
        {
            DrawAt(at, e.ClickCount);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _pressInProgress = false;
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left)
        {
            _leftPanArmed = false;
            _leftPanLatch.Reset();
            _leftPanReleased = false;
            if (!EndTangentDrag(e))
            {
                EndDrag(e);
            }

            return;
        }

        if ((e.InitialPressMouseButton != MouseButton.Right) || (_rightPressAt is not { } pressedAt))
        {
            return;
        }

        _rightPressAt = null;
        Vector moved = e.GetPosition(this) - pressedAt;
        if ((Math.Abs(moved.X) <= ClickSlop) && (Math.Abs(moved.Y) <= ClickSlop))
        {
            ShowContextMenu(BuildContextMenu(pressedAt));
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_leftPanArmed)
        {
            _leftPanReleased = _leftPanLatch.ReleasedElsewhere(e.GetCurrentPoint(this).Properties);
        }

        base.OnPointerMoved(e);
        Point at = e.GetPosition(this);
        _pointerAt = at;
        if (e.Handled)
        {
            // A pan step moved the map under the pointer.
            FollowPointer(at);
            return;
        }

        if (_drag is { } drag)
        {
            UpdateDrag(drag, at);
            e.Handled = true;
            return;
        }

        if (_tangentDrag is { } tangentDrag)
        {
            UpdateTangentDrag(tangentDrag, at);
            e.Handled = true;
            return;
        }

        FollowPointer(at);
        SetHover(AirportEditorHitTest.Find(_scene, Viewport, (float)at.X, (float)at.Y, _selection?.FeatureIndex));
    }

    // The draw cursor follows the pointer in a draw or place mode; Probe and Fillet make nothing, so they have no snapped
    // cursor.
    private void FollowPointer(Point at)
    {
        if (_mode is not (AirportEditorMode.Probe or AirportEditorMode.Fillet))
        {
            UpdateDrawCursor(at);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);

        // Every release echoes a capture loss, so Space and the armed pan survive it; a capture that goes without its
        // release (another window took the pointer) ends both.
        if (_pressInProgress)
        {
            _spaceHeld = false;
            _leftPanArmed = false;
            _leftPanLatch.Reset();
            _leftPanReleased = false;
            _pressInProgress = false;
        }

        // A drag whose capture went without its release (another window took the pointer) is dropped, unapplied.
        if (_drag is not null)
        {
            CancelDrag();
        }

        CancelTangentDrag();
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointerAt = null;
        ClearDrawCursor();
        SetHover(null);
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Space)
        {
            _spaceHeld = true;
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space)
        {
            _spaceHeld = false;
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);

        // Space goes to whatever now has focus, so this canvas no longer sees it held.
        _spaceHeld = false;
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (!IsPanZoomEnabled)
        {
            return;
        }

        // Ctrl+wheel is the base's zoom; a plain wheel is a two-finger scroll, which pans.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        PanByPixels(new Vector(e.Delta.X * WheelPanPixels, e.Delta.Y * WheelPanPixels));
        if (_pointerAt is { } at)
        {
            // The map moved under a still pointer, so the crosshair and the hover follow it to the new position there.
            FollowPointer(at);
            SetHover(AirportEditorHitTest.Find(_scene, Viewport, (float)at.X, (float)at.Y, _selection?.FeatureIndex));
        }

        e.Handled = true;
    }

    /// <summary>Builds the frame the next render would draw, asking the tile cache as a render does. Test seam.</summary>
    /// <returns>The frame, or null once the canvas is disposed.</returns>
    internal AirportEditorRenderSnapshot? SnapshotForTesting() => CreateRenderSnapshot() as AirportEditorRenderSnapshot;

    /// <inheritdoc />
    protected override object? CreateRenderSnapshot()
    {
        if (_disposed)
        {
            return null;
        }

        (ImmutableArray<ImageryTile> tiles, string? status) = BuildImagery();
        VertexDrag? drag = _drag is { Moving: true } ? _drag : null;
        return new AirportEditorRenderSnapshot(
            PreviewScene(drag),
            AirportEditorModes.Text(_mode),
            _selection?.FeatureIndex,
            _selection?.VertexIndex,
            _hover
        )
        {
            SnapAt = drag?.SnapAt ?? DrawSnapAt,
            Ghost = BuildGhost(),
            Image = _image,
            ShowImagery = _showImagery,
            ImageryBrightness = _imageryBrightness,
            Tiles = tiles,
            ShowCredit = !tiles.IsEmpty,
            StatusLine = status,
            TaxiwayMarks = _taxiwayMarks,
            AreaStands = _areaStands,
            AreaLegend = _areaLegend,
            GraphOverlay = _graphOverlay,
            ProbeOverlay = _probeOverlay,
            FilletOverlay = FilletOverlayForFrame(),
        };
    }

    /// <inheritdoc />
    protected override void RenderFromSnapshot(SKCanvas canvas, MapViewport viewport, object? snapshot) => Draw(canvas, viewport, snapshot);

    private static MenuItem CreateMenuItem(string header, Func<Task> action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await action();
        return item;
    }

    // The drag's vertex where the pointer has it, in a copy of the scene; the scene itself without a drag.
    private AirportEditorScene PreviewScene(VertexDrag? drag)
    {
        int shapeIndex = drag is null ? -1 : ShapeIndexOf(drag.FeatureIndex);
        if ((drag is null) || (shapeIndex < 0))
        {
            return _scene;
        }

        AirportEditorShape shape = _scene.Shapes[shapeIndex];
        AirportEditorShape moved = shape with { Positions = shape.Positions.SetItem(drag.VertexIndex, drag.To) };
        return _scene with { Shapes = _scene.Shapes.SetItem(shapeIndex, moved) };
    }

    private int ShapeIndexOf(int featureIndex)
    {
        for (int i = 0; i < _scene.Shapes.Length; i++)
        {
            if (_scene.Shapes[i].FeatureIndex == featureIndex)
            {
                return i;
            }
        }

        return -1;
    }

    // A press on the selected line's vertex, or on a point (vertex 0), may become a drag: the pointer is captured so the
    // release reaches the canvas wherever it lands.
    private void StartDrag(PointerPressedEventArgs e, Point at)
    {
        _drag = null;
        if ((_selection is not { } hit) || (_scene.Shapes.FirstOrDefault(s => s.FeatureIndex == hit.FeatureIndex) is not { } shape))
        {
            return;
        }

        bool isPoint = !AirportEditorHitTest.IsLine(shape.Kind);
        if ((!isPoint) && (hit.VertexIndex is null))
        {
            return;
        }

        int vertex = hit.VertexIndex ?? 0;
        _drag = new VertexDrag(hit.FeatureIndex, vertex, isPoint, at, TapSize(e.Pointer.Type), shape.Positions[vertex]);
        e.Pointer.Capture(this);
    }

    // Past the tap size the drag moves: the vertex follows the pointer, snapped to the nearest target but itself.
    private void UpdateDrag(VertexDrag drag, Point at)
    {
        Vector travel = at - drag.PressedAt;
        bool past = (Math.Abs(travel.X) > drag.TapSize.Width / 2) || (Math.Abs(travel.Y) > drag.TapSize.Height / 2);
        if (((!drag.Moving) && (!past)) || (_document is not { } document))
        {
            return;
        }

        drag.Moving = true;
        (double lat, double lon) = Viewport.ScreenToLatLon((float)at.X, (float)at.Y);
        var cursor = new MapPosition(lon, lat);
        SnapResult? snap = SnapEngine.Find(document, cursor, SnapOptions, new SnapExclusion(drag.FeatureIndex, drag.VertexIndex), null);
        drag.SnapAt = snap?.Position;
        drag.To = snap?.Position ?? cursor;
        MarkDirty();
    }

    // The release ends the drag: one move where it moved, nothing where it stayed within the tap size.
    private void EndDrag(PointerReleasedEventArgs e)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        UpdateDrag(drag, e.GetPosition(this));
        _drag = null;
        e.Pointer.Capture(null);
        MarkDirty();
        e.Handled = true;
        if (!drag.Moving)
        {
            return;
        }

        if (drag.IsPoint)
        {
            EditTarget?.MoveFeature(drag.FeatureIndex, drag.To);
        }
        else
        {
            EditTarget?.MoveVertex(drag.FeatureIndex, drag.VertexIndex, drag.To);
        }
    }

    // Drops a drag unapplied; its release then does nothing.
    private void CancelDrag()
    {
        _drag = null;
        MarkDirty();
    }

    // The platform's tap size for the pointer, 4 px square without platform settings.
    private static Size TapSize(PointerType type) => Application.Current?.PlatformSettings?.GetTapSize(type) ?? new Size(ClickSlop, ClickSlop);

    // A Ctrl+click (Cmd on macOS) on a named parking point while an area is shown asks to toggle the stand in that area
    // instead of selecting it; a point with no name, and anything else, selects as a plain click.
    private bool ToggleStandAt(PointerPressedEventArgs e, Point at)
    {
        if ((ShownArea is null) || (!CommandModifierHeld(e.KeyModifiers)))
        {
            return false;
        }

        AirportEditorHit? hit = AirportEditorHitTest.Find(_scene, Viewport, (float)at.X, (float)at.Y, _selection?.FeatureIndex);
        if ((hit is null) || (!IsNamedStand(hit.FeatureIndex)))
        {
            return false;
        }

        StandToggleRequested?.Invoke(hit.FeatureIndex);
        return true;
    }

    // Whether the feature is a parking point the stand rules can name.
    private bool IsNamedStand(int featureIndex) =>
        _scene.Shapes.FirstOrDefault(s => s.FeatureIndex == featureIndex) is { Kind: AirportEditorFeatureKind.Parking, Label: not null };

    // The platform's command modifier: Ctrl, or Cmd on macOS.
    private static bool CommandModifierHeld(KeyModifiers modifiers)
    {
        KeyModifiers command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        return (modifiers & command) == command;
    }

    // The feature under the point, with the current selection's vertices first; a miss clears the selection.
    private void SelectAt(Point at) =>
        SetSelectionFromUser(AirportEditorHitTest.Find(_scene, Viewport, (float)at.X, (float)at.Y, _selection?.FeatureIndex));

    private void SetSelectionFromUser(AirportEditorHit? selection)
    {
        if (_selection == selection)
        {
            return;
        }

        Selection = selection;
        SelectionChanged?.Invoke(this, EventArgs.Empty);

        // The hover depends on the selection (a selected line's vertices are hit first), so it is found again where the
        // pointer last was rather than waiting for it to move.
        if (_pointerAt is { } at)
        {
            SetHover(AirportEditorHitTest.Find(_scene, Viewport, (float)at.X, (float)at.Y, _selection?.FeatureIndex));
        }
    }

    private void SetHover(AirportEditorHit? hover)
    {
        if (_hover == hover)
        {
            return;
        }

        _hover = hover;
        MarkDirty();
    }

    // Selects as a left press at the point does, then offers the read-only items for what is there.
    private ContextMenu BuildContextMenu(Point at)
    {
        SelectAt(at);
        (double lat, double lon) = Viewport.ScreenToLatLon((float)at.X, (float)at.Y);
        string coordinates = string.Create(CultureInfo.InvariantCulture, $"{lat:F6}, {lon:F6}");
        var menu = new ContextMenu();
        if (_selection is { } hit)
        {
            menu.Items.Add(
                CreateMenuItem(
                    "Zoom to feature",
                    () =>
                    {
                        ZoomToFeature(hit.FeatureIndex);
                        return Task.CompletedTask;
                    }
                )
            );
        }

        menu.Items.Add(CreateMenuItem("Copy coordinates", () => CopyCoordinatesAsync(coordinates)));
        menu.Items.Add(new Separator());
        menu.Items.Add(
            CreateMenuItem(
                "Fit to airport",
                () =>
                {
                    FitToFeatures();
                    return Task.CompletedTask;
                }
            )
        );
        if (_selection is { } selected)
        {
            AddEditItems(menu, selected, at);
        }
        else
        {
            AddPlaceItems(menu, at);
        }

        return menu;
    }

    private static MenuItem EditItem(string header, bool enabled, Action action)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    // After a separator, the edits for what the click is on, in this order: Insert vertex here, Delete vertex, Split
    // taxiway here (each only where it applies), then Delete feature. None without an edit target.
    private void AddEditItems(ContextMenu menu, AirportEditorHit hit, Point at)
    {
        int shapeIndex = ShapeIndexOf(hit.FeatureIndex);
        if ((EditTarget is not { } target) || (shapeIndex < 0))
        {
            return;
        }

        menu.Items.Add(new Separator());
        AirportEditorShape shape = _scene.Shapes[shapeIndex];
        if (AirportEditorHitTest.IsLine(shape.Kind))
        {
            AddLineItems(menu, target, shape, hit, at);
        }

        menu.Items.Add(EditItem("Delete feature", true, () => target.DeleteFeature(hit.FeatureIndex)));
    }

    // On a vertex: Delete vertex, and on a taxiway Split taxiway here there. On a segment: Insert vertex here, and on a
    // taxiway Split taxiway here, both at the click projected onto the segment.
    private void AddLineItems(ContextMenu menu, IAirportEditorEditTarget target, AirportEditorShape shape, AirportEditorHit hit, Point at)
    {
        bool taxiway = shape.Kind == AirportEditorFeatureKind.Taxiway;
        int feature = hit.FeatureIndex;
        if ((hit.VertexIndex ?? VertexOfLineAt(feature, at)) is int vertex)
        {
            menu.Items.Add(EditItem("Delete vertex", target.CanDeleteVertex(feature, vertex), () => target.DeleteVertex(feature, vertex)));
            if (taxiway)
            {
                menu.Items.Add(EditItem("Split taxiway here", target.CanSplitTaxiway(feature, vertex), () => target.SplitTaxiway(feature, vertex)));
            }

            return;
        }

        if (AirportEditorHitTest.NearestSegment(_scene, Viewport, (float)at.X, (float)at.Y, feature) is not { } segment)
        {
            return;
        }

        (double lat, double lon) = Viewport.ScreenToLatLon((float)segment.X, (float)segment.Y);
        var onSegment = new MapPosition(lon, lat);
        int index = segment.SegmentIndex;
        menu.Items.Add(
            EditItem("Insert vertex here", target.CanInsertVertex(feature, index, onSegment), () => target.InsertVertex(feature, index, onSegment))
        );
        if (taxiway)
        {
            menu.Items.Add(
                EditItem(
                    "Split taxiway here",
                    target.CanSplitTaxiwayAt(feature, index, onSegment),
                    () => target.SplitTaxiwayAt(feature, index, onSegment)
                )
            );
        }
    }

    // A line the click hit as a segment (it was not selected, so its vertices were not tried first) may still have a vertex
    // within vertex range of the click: that vertex, looked up as if the line were selected.
    private int? VertexOfLineAt(int feature, Point at) =>
        AirportEditorHitTest.Find(_scene, Viewport, (float)at.X, (float)at.Y, feature) is { VertexIndex: int vertex } found
        && (found.FeatureIndex == feature)
            ? vertex
            : null;

    private void ShowContextMenu(ContextMenu menu)
    {
        CloseContextMenu();
        _activeContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (_activeContextMenu == menu)
            {
                _activeContextMenu = null;
            }
        };
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.Pointer;
        menu.Open(this);
    }

    private void CloseContextMenu()
    {
        _activeContextMenu?.Close();
        _activeContextMenu = null;
    }

    private Task WriteClipboardAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            Log.CopyCoordinatesFailedTheCanvasHas();

            return Task.CompletedTask;
        }

        return clipboard.SetTextAsync(text);
    }

    // The clipboard can fail (lost, locked, or a platform that refuses it); the item's async click handler lets nothing escape.
    private async Task CopyCoordinatesAsync(string coordinates)
    {
        try
        {
            await ClipboardWriter(coordinates);
        }
        catch (Exception ex)
        {
            Log.CopyCoordinatesFailed(ex);
        }
    }

    // On the UI thread: the tiles the view wants at its zoom, from the cache (which starts fetching the missing ones), and
    // the status line. No tile is asked while imagery is off, the tiles are inactive or a tower-cab image is shown.
    private (ImmutableArray<ImageryTile> Tiles, string? Status) BuildImagery()
    {
        if (!_showImagery)
        {
            return ([], null);
        }

        bool active = (_tilesActive) && (_tileCache is not null) && (_image is null);
        double lat = Viewport.CenterLat;
        int? zoom = active ? ImageryZoom.Choose(lat, Viewport.Zoom) : null;
        bool covered = (active) && UsgsCoverage.Contains(lat, Viewport.CenterLon);
        if ((zoom is not int z) || (!covered) || (_tileCache is not { } cache))
        {
            return ([], AirportEditorImageryStatus.Line(_imageryProgressText, active, zoom, covered, ImageryTileState.AllShown));
        }

        IReadOnlyList<TileKey> wanted = WantedTiles(z);
        ImmutableArray<ImageryTile> tiles = [.. cache.GetVisible(wanted)];
        return (tiles, AirportEditorImageryStatus.Line(_imageryProgressText, active, zoom, covered, cache.State(wanted)));
    }

    // The tiles covering the box around the view's four corners (a rotated view's box holds all of it).
    private IReadOnlyList<TileKey> WantedTiles(int z)
    {
        float w = Viewport.PixelWidth;
        float h = Viewport.PixelHeight;
        (double Lat, double Lon)[] corners =
        [
            Viewport.ScreenToLatLon(0, 0),
            Viewport.ScreenToLatLon(w, 0),
            Viewport.ScreenToLatLon(0, h),
            Viewport.ScreenToLatLon(w, h),
        ];
        return WebMercatorTile.TilesCovering(corners.Min(c => c.Lat), corners.Min(c => c.Lon), corners.Max(c => c.Lat), corners.Max(c => c.Lon), z);
    }

    private void Draw(SKCanvas canvas, MapViewport viewport, object? snapshot)
    {
        if (snapshot is not AirportEditorRenderSnapshot frame)
        {
            return;
        }

        lock (_renderLock)
        {
            if (!_disposed)
            {
                _renderer.Render(canvas, viewport, frame);
            }
        }
    }

    // A left press on a draggable vertex, on the UI thread: where it was pressed, and once it moves past the tap size,
    // where the vertex is now and the snap target it is on.
    private sealed class VertexDrag(int featureIndex, int vertexIndex, bool isPoint, Point pressedAt, Size tapSize, MapPosition from)
    {
        public int FeatureIndex { get; } = featureIndex;

        public int VertexIndex { get; } = vertexIndex;

        public bool IsPoint { get; } = isPoint;

        public Point PressedAt { get; } = pressedAt;

        public Size TapSize { get; } = tapSize;

        public bool Moving { get; set; }

        public MapPosition To { get; set; } = from;

        public MapPosition? SnapAt { get; set; }
    }
}

/// <summary>
/// What the Airport Editor canvas's drags and context-menu edit items ask to change the map; each change is one undo
/// step, and an ask the map cannot take does nothing.
/// </summary>
public interface IAirportEditorEditTarget
{
    /// <summary>Moves a line's vertex.</summary>
    /// <param name="featureIndex">The line's index in the map's features.</param>
    /// <param name="vertexIndex">The vertex's index in the line's positions.</param>
    /// <param name="to">The vertex's new position.</param>
    void MoveVertex(int featureIndex, int vertexIndex, MapPosition to);

    /// <summary>Moves a point feature.</summary>
    /// <param name="featureIndex">The point's index in the map's features.</param>
    /// <param name="to">The point's new position.</param>
    void MoveFeature(int featureIndex, MapPosition to);

    /// <summary>Inserts a vertex on a line's segment, as the segment's second vertex's new predecessor.</summary>
    /// <param name="featureIndex">The line's index in the map's features.</param>
    /// <param name="segmentIndex">The segment's index, its first vertex's index.</param>
    /// <param name="at">The new vertex's position.</param>
    void InsertVertex(int featureIndex, int segmentIndex, MapPosition at);

    /// <summary>Whether a vertex can be inserted on a line's segment at a position.</summary>
    /// <param name="featureIndex">The line's index in the map's features.</param>
    /// <param name="segmentIndex">The segment's index, its first vertex's index.</param>
    /// <param name="at">The new vertex's position.</param>
    /// <returns>True for a segment of a line and a position on neither of its ends.</returns>
    bool CanInsertVertex(int featureIndex, int segmentIndex, MapPosition at);

    /// <summary>Whether a line's vertex can be deleted.</summary>
    /// <param name="featureIndex">The line's index in the map's features.</param>
    /// <param name="vertexIndex">The vertex's index in the line's positions.</param>
    /// <returns>True when the line keeps its minimum once the vertex has gone.</returns>
    bool CanDeleteVertex(int featureIndex, int vertexIndex);

    /// <summary>Deletes a line's vertex.</summary>
    /// <param name="featureIndex">The line's index in the map's features.</param>
    /// <param name="vertexIndex">The vertex's index in the line's positions.</param>
    void DeleteVertex(int featureIndex, int vertexIndex);

    /// <summary>Whether a taxiway can be split at a vertex.</summary>
    /// <param name="featureIndex">The taxiway's index in the map's features.</param>
    /// <param name="vertexIndex">The vertex's index in the taxiway's positions.</param>
    /// <returns>True for an interior vertex of a taxiway.</returns>
    bool CanSplitTaxiway(int featureIndex, int vertexIndex);

    /// <summary>Splits a taxiway at an interior vertex.</summary>
    /// <param name="featureIndex">The taxiway's index in the map's features.</param>
    /// <param name="vertexIndex">The interior vertex.</param>
    void SplitTaxiway(int featureIndex, int vertexIndex);

    /// <summary>Whether a taxiway can be split on a segment at a position.</summary>
    /// <param name="featureIndex">The taxiway's index in the map's features.</param>
    /// <param name="segmentIndex">The segment's index, its first vertex's index.</param>
    /// <param name="at">The shared vertex's position.</param>
    /// <returns>True for a segment of a taxiway and a position on neither of its ends.</returns>
    bool CanSplitTaxiwayAt(int featureIndex, int segmentIndex, MapPosition at);

    /// <summary>Inserts a vertex on a taxiway's segment and splits the taxiway there.</summary>
    /// <param name="featureIndex">The taxiway's index in the map's features.</param>
    /// <param name="segmentIndex">The segment's index, its first vertex's index.</param>
    /// <param name="at">The shared vertex's position.</param>
    void SplitTaxiwayAt(int featureIndex, int segmentIndex, MapPosition at);

    /// <summary>Deletes a feature.</summary>
    /// <param name="featureIndex">The feature's index in the map's features.</param>
    void DeleteFeature(int featureIndex);

    /// <summary>Adds a new feature at the end of the map, auto-named, and selects it.</summary>
    /// <param name="featureType">The feature's type: taxiway, runway, parking, spot or helipad.</param>
    /// <param name="positions">Its positions: at least two for a taxiway or a runway, one for a point.</param>
    void AddFeature(string featureType, ImmutableArray<MapPosition> positions);
}

/// <summary>The Airport Editor's imagery status line: one line saying why imagery is missing, or what is downloading.</summary>
internal static class AirportEditorImageryStatus
{
    /// <summary>The line while the view is zoomed out past the tiles' lowest zoom.</summary>
    public const string ZoomIn = "Zoom in to see imagery";

    /// <summary>The line while the view's centre is outside the USGS coverage.</summary>
    public const string OutsideUs = "No imagery outside the US";

    /// <summary>The line while a wanted tile failed for a network reason and has no disk copy.</summary>
    public const string Offline = "Imagery offline: showing cached tiles only";

    /// <summary>The first line that applies: the vNAS download, then, with tiles active, zoomed out, outside the US, offline.</summary>
    /// <param name="progress">The vNAS download's progress line, or null.</param>
    /// <param name="tilesActive">Whether the USGS tiles are active.</param>
    /// <param name="zoom">The tile zoom for the view, or null when it is zoomed out too far.</param>
    /// <param name="covered">Whether the view's centre is inside the USGS coverage.</param>
    /// <param name="state">The wanted tiles' state.</param>
    /// <returns>The line, or null for none.</returns>
    public static string? Line(string? progress, bool tilesActive, int? zoom, bool covered, ImageryTileState state)
    {
        if (progress is not null)
        {
            return progress;
        }

        if (!tilesActive)
        {
            return null;
        }

        if (zoom is null)
        {
            return ZoomIn;
        }

        if (!covered)
        {
            return OutsideUs;
        }

        return state == ImageryTileState.Offline ? Offline : null;
    }
}

internal static partial class AirportEditorCanvasLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Copy coordinates failed: the canvas has no clipboard")]
    internal static partial void CopyCoordinatesFailedTheCanvasHas(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Copy coordinates failed")]
    internal static partial void CopyCoordinatesFailed(this ILogger logger, Exception ex);
}
