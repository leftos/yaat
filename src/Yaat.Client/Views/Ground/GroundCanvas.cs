using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SkiaSharp;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

// ReSharper disable MemberCanBePrivate.Global — Avalonia styled properties must be public

namespace Yaat.Client.Views.Ground;

/// <summary>
/// SkiaSharp canvas that renders airport ground layout with aircraft positions.
/// </summary>
public sealed partial class GroundCanvas : MapCanvasBase, IDisposable
{
    public static readonly StyledProperty<GroundLayoutDto?> LayoutProperty = AvaloniaProperty.Register<GroundCanvas, GroundLayoutDto?>(
        nameof(Layout)
    );

    public static readonly StyledProperty<IReadOnlyList<AircraftModel>?> AircraftProperty = AvaloniaProperty.Register<
        GroundCanvas,
        IReadOnlyList<AircraftModel>?
    >(nameof(Aircraft));

    public static readonly StyledProperty<AircraftModel?> SelectedAircraftProperty = AvaloniaProperty.Register<GroundCanvas, AircraftModel?>(
        nameof(SelectedAircraft)
    );

    public static readonly StyledProperty<TaxiRoute?> HoverTaxiRouteProperty = AvaloniaProperty.Register<GroundCanvas, TaxiRoute?>(
        nameof(HoverTaxiRoute)
    );

    public static readonly StyledProperty<TaxiRoute?> PreviewRouteProperty = AvaloniaProperty.Register<GroundCanvas, TaxiRoute?>(
        nameof(PreviewRoute)
    );

    public static readonly StyledProperty<ScopePreview?> ScopePreviewProperty = AvaloniaProperty.Register<GroundCanvas, ScopePreview?>(
        nameof(ScopePreview)
    );

    public static readonly StyledProperty<double> AirportCenterLatProperty = AvaloniaProperty.Register<GroundCanvas, double>(
        nameof(AirportCenterLat)
    );
    public static readonly StyledProperty<double> AirportCenterLonProperty = AvaloniaProperty.Register<GroundCanvas, double>(
        nameof(AirportCenterLon)
    );
    public static readonly StyledProperty<double> AirportElevationProperty = AvaloniaProperty.Register<GroundCanvas, double>(
        nameof(AirportElevation)
    );

    public static readonly StyledProperty<TaxiRoute?> DrawnRoutePreviewProperty = AvaloniaProperty.Register<GroundCanvas, TaxiRoute?>(
        nameof(DrawnRoutePreview)
    );

    public static readonly StyledProperty<bool> IsDrawingRouteProperty = AvaloniaProperty.Register<GroundCanvas, bool>(nameof(IsDrawingRoute));

    public static readonly StyledProperty<bool> IsMeasuringProperty = AvaloniaProperty.Register<GroundCanvas, bool>(nameof(IsMeasuring));

    public static readonly StyledProperty<IReadOnlyList<RangeBearingLine>?> RangeBearingLinesProperty = AvaloniaProperty.Register<
        GroundCanvas,
        IReadOnlyList<RangeBearingLine>?
    >(nameof(RangeBearingLines));

    public static readonly StyledProperty<RblPendingAnchor?> MeasureAnchorProperty = AvaloniaProperty.Register<GroundCanvas, RblPendingAnchor?>(
        nameof(MeasureAnchor)
    );

    public static readonly StyledProperty<IReadOnlyList<int>?> DrawWaypointsProperty = AvaloniaProperty.Register<GroundCanvas, IReadOnlyList<int>?>(
        nameof(DrawWaypoints)
    );

    public static readonly StyledProperty<TaxiRoute?> DrawHoverPreviewProperty = AvaloniaProperty.Register<GroundCanvas, TaxiRoute?>(
        nameof(DrawHoverPreview)
    );

    public static readonly StyledProperty<TugPlan?> PushRoutePreviewProperty = AvaloniaProperty.Register<GroundCanvas, TugPlan?>(
        nameof(PushRoutePreview)
    );

    public static readonly StyledProperty<IReadOnlyList<PushWaypointMark>?> PushWaypointMarksProperty = AvaloniaProperty.Register<
        GroundCanvas,
        IReadOnlyList<PushWaypointMark>?
    >(nameof(PushWaypointMarks));

    public static readonly StyledProperty<IReadOnlyList<ShownTaxiRouteEntry>?> ShownTaxiRoutesProperty = AvaloniaProperty.Register<
        GroundCanvas,
        IReadOnlyList<ShownTaxiRouteEntry>?
    >(nameof(ShownTaxiRoutes));

    public static readonly StyledProperty<bool> ShowDebugInfoProperty = AvaloniaProperty.Register<GroundCanvas, bool>(nameof(ShowDebugInfo));

    public static readonly StyledProperty<WeatherDisplayInfo?> WeatherInfoProperty = AvaloniaProperty.Register<GroundCanvas, WeatherDisplayInfo?>(
        nameof(WeatherInfo)
    );

    public static readonly StyledProperty<string?> WeatherNoteProperty = AvaloniaProperty.Register<GroundCanvas, string?>(nameof(WeatherNote));

    public static readonly StyledProperty<bool> HasScenarioProperty = AvaloniaProperty.Register<GroundCanvas, bool>(nameof(HasScenario));

    public static readonly StyledProperty<double> SimElapsedSecondsProperty = AvaloniaProperty.Register<GroundCanvas, double>(
        nameof(SimElapsedSeconds)
    );

    public static readonly StyledProperty<bool> ShowRunwayLabelsProperty = AvaloniaProperty.Register<GroundCanvas, bool>(
        nameof(ShowRunwayLabels),
        defaultValue: true
    );

    public static readonly StyledProperty<bool> ShowTaxiwayLabelsProperty = AvaloniaProperty.Register<GroundCanvas, bool>(
        nameof(ShowTaxiwayLabels),
        defaultValue: true
    );

    public static readonly StyledProperty<GroundFilterMode> ShowHoldShortProperty = AvaloniaProperty.Register<GroundCanvas, GroundFilterMode>(
        nameof(ShowHoldShort),
        defaultValue: GroundFilterMode.LabelsAndIcons
    );

    public static readonly StyledProperty<GroundFilterMode> ShowParkingProperty = AvaloniaProperty.Register<GroundCanvas, GroundFilterMode>(
        nameof(ShowParking),
        defaultValue: GroundFilterMode.LabelsAndIcons
    );

    public static readonly StyledProperty<GroundFilterMode> ShowSpotProperty = AvaloniaProperty.Register<GroundCanvas, GroundFilterMode>(
        nameof(ShowSpot),
        defaultValue: GroundFilterMode.LabelsAndIcons
    );

    public static readonly StyledProperty<GroundColorScheme> ColorSchemeProperty = AvaloniaProperty.Register<GroundCanvas, GroundColorScheme>(
        nameof(ColorScheme),
        defaultValue: GroundColorScheme.Default
    );

    public static readonly StyledProperty<bool> IsPanZoomLockedProperty = AvaloniaProperty.Register<GroundCanvas, bool>(nameof(IsPanZoomLocked));

    public static readonly StyledProperty<TowerCabImage?> BackgroundImageProperty = AvaloniaProperty.Register<GroundCanvas, TowerCabImage?>(
        nameof(BackgroundImage)
    );

    public static readonly StyledProperty<TowerCabMapData?> TowerCabMapProperty = AvaloniaProperty.Register<GroundCanvas, TowerCabMapData?>(
        nameof(TowerCabMap)
    );

    public static readonly StyledProperty<bool> ShowSatelliteImageProperty = AvaloniaProperty.Register<GroundCanvas, bool>(
        nameof(ShowSatelliteImage)
    );

    public static readonly StyledProperty<int> SatelliteImageBrightnessProperty = AvaloniaProperty.Register<GroundCanvas, int>(
        nameof(SatelliteImageBrightness),
        defaultValue: 50
    );

    public static readonly StyledProperty<bool> ShowVideoMapOverlayProperty = AvaloniaProperty.Register<GroundCanvas, bool>(
        nameof(ShowVideoMapOverlay)
    );

    public static readonly StyledProperty<int> VideoMapOverlayBrightnessProperty = AvaloniaProperty.Register<GroundCanvas, int>(
        nameof(VideoMapOverlayBrightness),
        defaultValue: 70
    );

    public static readonly StyledProperty<bool> ShowYaatLayoutProperty = AvaloniaProperty.Register<GroundCanvas, bool>(
        nameof(ShowYaatLayout),
        defaultValue: true
    );

    public static readonly StyledProperty<int> YaatLayoutBrightnessProperty = AvaloniaProperty.Register<GroundCanvas, int>(
        nameof(YaatLayoutBrightness),
        defaultValue: 100
    );

    public static readonly StyledProperty<bool> ShowAdwMarkingsProperty = AvaloniaProperty.Register<GroundCanvas, bool>(
        nameof(ShowAdwMarkings),
        defaultValue: true
    );

    public static readonly StyledProperty<double> ViewCenterLatProperty = AvaloniaProperty.Register<GroundCanvas, double>(nameof(ViewCenterLat));
    public static readonly StyledProperty<double> ViewCenterLonProperty = AvaloniaProperty.Register<GroundCanvas, double>(nameof(ViewCenterLon));
    public static readonly StyledProperty<double> ViewZoomProperty = AvaloniaProperty.Register<GroundCanvas, double>(
        nameof(ViewZoom),
        defaultValue: 1.0
    );
    public static readonly StyledProperty<double> ViewRotationProperty = AvaloniaProperty.Register<GroundCanvas, double>(nameof(ViewRotation));

    public static readonly StyledProperty<bool> HasSavedViewProperty = AvaloniaProperty.Register<GroundCanvas, bool>(nameof(HasSavedView));

    public static readonly StyledProperty<DatablockDeconflictMode> DeconflictModeProperty = AvaloniaProperty.Register<
        GroundCanvas,
        DatablockDeconflictMode
    >(nameof(DeconflictMode));

    public static readonly StyledProperty<GroundDataBlockViewState?> DataBlockStateProperty = AvaloniaProperty.Register<
        GroundCanvas,
        GroundDataBlockViewState?
    >(nameof(DataBlockState));

    private static readonly IReadOnlyDictionary<string, SKPoint> EmptyOffsets = new Dictionary<string, SKPoint>();

    private readonly GroundRenderer _renderer = new();

    // Unbound fallback (bare-canvas tests, detached windows). The bound view-model state is the
    // session-persistent store; the binding may churn to null on tab detach, so reads always go
    // through State and nothing is ever cleared from a property change.
    private readonly GroundDataBlockViewState _localDataBlockState = new();
    private GroundDataBlockViewState State => DataBlockState ?? _localDataBlockState;

    // Per-frame deconfliction result (callsign -> effective text-origin offset). Written on the UI
    // thread at snapshot build; read by the snapshot copy (draw) and by hit-testing; persists across
    // frames to seed the next pass for stability.
    private readonly Dictionary<string, SKPoint> _resolvedDeconflictOffsets = [];
    private readonly Dictionary<string, SKPoint> _deconflictScratch = [];

    // Nudges the measurement readouts gave auto-placed datablocks this frame (callsign -> delta added to the
    // block's offset), and each readout's spot (slot -> spot). Written once per snapshot build; the draw reads
    // the nudges through the snapshot's merged offsets, the hit-test through DeconflictOffsetFor. Kept apart
    // from _resolvedDeconflictOffsets, which seeds the next deconfliction pass, so a nudge never feeds back.
    private readonly Dictionary<string, RblNudge> _rblNudgeOffsets = [];
    private readonly Dictionary<int, RblReadoutSpot> _rblReadoutSpots = [];
    private readonly SKFont _rblMeasureFont = PlatformHelper.MonospaceFont(RangeBearingRenderer.LabelFontSize);
    private static readonly IReadOnlyDictionary<int, SKRect> NoReadoutRects = new Dictionary<int, SKRect>();
    private readonly SKPaint _hitTestPaint = new();
    private readonly SKFont _hitTestFont = PlatformHelper.MonospaceFontBold(12);

    /// <summary>
    /// Measuring pair for the hit-test path. Must stay metric-identical to the renderer's ground
    /// datablock style, or clicks miss the block.
    /// </summary>
    internal TextStyle HitTestStyle => new(_hitTestFont, _hitTestPaint);

    public float DatablockTextSize
    {
        get => _renderer.DatablockTextSize;
        set
        {
            _renderer.DatablockTextSize = value;
            // Keep the hit-test font in step with the draw font, or datablock clicks/drags miss
            // whenever the user picks a non-default ground datablock size.
            _hitTestFont.Size = value;
            MarkDirty();
        }
    }

    public float LabelTextSize
    {
        get => _renderer.LabelTextSize;
        set
        {
            _renderer.LabelTextSize = value;
            MarkDirty();
        }
    }

    public bool ShowSpeechBubbles
    {
        get => _renderer.ShowSpeechBubbles;
        set
        {
            _renderer.ShowSpeechBubbles = value;
            MarkDirty();
        }
    }

    public IReadOnlyDictionary<string, SKRect> LastBubbleRects => _renderer.LastBubbleRects;

    private ReplayCommandBubbles? _replayBubbles;

    /// <summary>
    /// The Timeline Bar replay's command bubbles, from the view; null draws none. The canvas repaints whenever one comes or goes.
    /// Replay bubbles take no clicks.
    /// </summary>
    public ReplayCommandBubbles? ReplayBubbles
    {
        get => _replayBubbles;
        set
        {
            if (ReferenceEquals(_replayBubbles, value))
            {
                return;
            }

            _replayBubbles?.Changed -= MarkDirty;
            _replayBubbles = value;
            _replayBubbles?.Changed += MarkDirty;
            MarkDirty();
        }
    }

    /// <summary>The replay command bubbles the next frame draws, placed as the next frame places them. Test seam.</summary>
    internal IReadOnlyList<ScopeReplayBubble> CurrentReplayBubbles
    {
        get
        {
            IReadOnlyList<AircraftModel> aircraft = SortByZOrder(VisibleAircraft(), State.DataBlockZOrder);
            return PlaceReplayBubbles(aircraft, HiddenDataBlocks(State, aircraft));
        }
    }

    public AircraftModel? FindBubbleAircraftAtPoint(Point screenPos)
    {
        if (Aircraft is null || LastBubbleRects.Count == 0)
        {
            return null;
        }

        foreach (AircraftModel ac in Aircraft)
        {
            if (LastBubbleRects.TryGetValue(ac.Callsign, out SKRect rect) && rect.Contains((float)screenPos.X, (float)screenPos.Y))
            {
                return ac;
            }
        }

        return null;
    }

    private void DismissSpeechBubble(string callsign)
    {
        if (Aircraft is null)
        {
            return;
        }
        foreach (AircraftModel ac in Aircraft)
        {
            if (ac.Callsign == callsign && ac.SpeechBubble is not null)
            {
                ac.SpeechBubble = null;
                MarkDirty();
                return;
            }
        }
    }

    private int? _hoveredNodeId;
    private string? _hoveredRunwayEnd;
    private string? _hoveredAircraftCallsign;
    private bool _initialFitDone;
    private bool _suppressViewSync;
    private bool _isDraggingDataBlock;
    private string? _dragCallsign;
    private SKPoint _dragStartOffset;
    private Point _dragStartMousePos;
    private bool _dragThresholdMet;

    // Click-to-dismiss state for opt-in speech bubbles.
    private string? _bubblePressCallsign;
    private Point _bubblePressPos;
    private const double BubbleClickMaxMovementSq = 25.0;

    // Alt+left-drag distance measuring: the anchor picked on press, and where the press landed so a
    // release can tell a drag from a click.
    private RblEndpoint? _measureDragAnchor;
    private Point _measureDragStart;

    /// <summary>
    /// How far, squared in pixels, a press must travel before its release is a drag rather than a click: the Alt+drag
    /// measure and the Shift+drag marked-point facing both use it.
    /// </summary>
    private const double ClickDragThresholdSq = 25.0;

    // Shift+click or Shift+drag while drawing a push route: where the press landed (the marked point) and the button
    // that started it (the right button also finishes the route). Null when no such gesture is in progress. The cursor is
    // where the pointer is now; past the click threshold the pending point is drawn with a facing arrow toward it.
    private Point? _freePointPress;
    private MouseButton _freePointButton;
    private Point _freePointCursor;

    // A left-drag on a push-route target's marker: the target's index (null when no such drag is in progress), where the
    // press landed, and where the pointer is now. Past the click threshold the marker is drawn at the cursor.
    private int? _markerDragIndex;
    private Point _markerDragStart;
    private Point _markerDragCursor;

    /// <summary>How close to a push-route marker's centre, in pixels, a click or a drag's press lands on that marker.</summary>
    private const float PushMarkerHitRadiusPx = 10f;

    /// <summary>How close to a ground node, in pixels, a click lands on that node.</summary>
    private const float NodeHitRadiusPx = 20f;

    /// <summary>The last pointer position over the canvas, updated on every move.</summary>
    private Point _pointerPos;

    // Ctrl+hover marks and labels the nearest ground node within this radius of the cursor.
    private bool _ctrlHeldAtPointer;
    private const float CtrlHoverNodeRadiusPx = 40f;

    // Right-button click-vs-drag tracking. A right press starts a pan immediately and only opens a
    // context menu on release if the pointer never moved past the threshold, so both gestures share
    // the button.
    private readonly RightClickGesture _rightClick = new();

    // The menu a right-click on two or more targets opens to choose between them.
    private readonly RightClickPicker _rightClickPicker = new();

    // Pixel radius within which a click lands on an aircraft symbol.
    private const float AircraftHitRadiusPx = 28f;

    // Pixel radius within which a right-click with an aircraft selected lands on a parking, spot or helipad marker. Tighter
    // than the general node radius so a stand only joins the picker when the click is really on its marker.
    private const float StandHitRadiusPx = 10f;

    // Pixel radius for deciding a right-click is pointing at an already-drawn measurement.
    private const float MeasurePickRadiusPx = 8f;

    // The stands of Layout, rebuilt when it changes; draw (through the render snapshot) and hit-test both size the gate line from it.
    private GateStands? _gateStands;

    /// <summary>The displayed layout's stands, the set every datablock layout of this canvas is computed with.</summary>
    internal GateStands? GateStands => _gateStands;

    public GroundLayoutDto? Layout
    {
        get => GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    public IReadOnlyList<AircraftModel>? Aircraft
    {
        get => GetValue(AircraftProperty);
        set => SetValue(AircraftProperty, value);
    }

    public AircraftModel? SelectedAircraft
    {
        get => GetValue(SelectedAircraftProperty);
        set => SetValue(SelectedAircraftProperty, value);
    }

    public TaxiRoute? HoverTaxiRoute
    {
        get => GetValue(HoverTaxiRouteProperty);
        set => SetValue(HoverTaxiRouteProperty, value);
    }

    public TaxiRoute? PreviewRoute
    {
        get => GetValue(PreviewRouteProperty);
        set => SetValue(PreviewRouteProperty, value);
    }

    /// <summary>The scope preview a pointed or focused menu row shows (<see cref="GroundViewModel.ScopePreview"/>); null for none.</summary>
    public ScopePreview? ScopePreview
    {
        get => GetValue(ScopePreviewProperty);
        set => SetValue(ScopePreviewProperty, value);
    }

    public double AirportCenterLat
    {
        get => GetValue(AirportCenterLatProperty);
        set => SetValue(AirportCenterLatProperty, value);
    }

    public double AirportCenterLon
    {
        get => GetValue(AirportCenterLonProperty);
        set => SetValue(AirportCenterLonProperty, value);
    }

    public double AirportElevation
    {
        get => GetValue(AirportElevationProperty);
        set => SetValue(AirportElevationProperty, value);
    }

    public bool ShowDebugInfo
    {
        get => GetValue(ShowDebugInfoProperty);
        set => SetValue(ShowDebugInfoProperty, value);
    }

    public WeatherDisplayInfo? WeatherInfo
    {
        get => GetValue(WeatherInfoProperty);
        set => SetValue(WeatherInfoProperty, value);
    }

    public string? WeatherNote
    {
        get => GetValue(WeatherNoteProperty);
        set => SetValue(WeatherNoteProperty, value);
    }

    /// <summary>Whether a scenario is loaded, so the clock line shows the sim clock after the UTC time.</summary>
    public bool HasScenario
    {
        get => GetValue(HasScenarioProperty);
        set => SetValue(HasScenarioProperty, value);
    }

    /// <summary>The sim's elapsed seconds since its first unpause, held while paused; the clock line's sim clock.</summary>
    public double SimElapsedSeconds
    {
        get => GetValue(SimElapsedSecondsProperty);
        set => SetValue(SimElapsedSecondsProperty, value);
    }

    /// <summary>
    /// The clock line the next frame draws at the top left: the real-world UTC time (<see cref="MainViewModel.WallClock"/>),
    /// then the sim clock while <see cref="HasScenario"/>.
    /// </summary>
    internal string CurrentClockLine() => ClockLine.Build(MainViewModel.WallClock.GetUtcNow().UtcDateTime, HasScenario ? SimElapsedSeconds : null);

    public bool ShowRunwayLabels
    {
        get => GetValue(ShowRunwayLabelsProperty);
        set => SetValue(ShowRunwayLabelsProperty, value);
    }

    public bool ShowTaxiwayLabels
    {
        get => GetValue(ShowTaxiwayLabelsProperty);
        set => SetValue(ShowTaxiwayLabelsProperty, value);
    }

    /// <summary>Opt-in datablock deconfliction mode for this ground view. Bound from GroundViewModel.</summary>
    public DatablockDeconflictMode DeconflictMode
    {
        get => GetValue(DeconflictModeProperty);
        set => SetValue(DeconflictModeProperty, value);
    }

    /// <summary>Session-persistent datablock state shared with the owning view-model (see <see cref="GroundDataBlockViewState"/>).</summary>
    public GroundDataBlockViewState? DataBlockState
    {
        get => GetValue(DataBlockStateProperty);
        set => SetValue(DataBlockStateProperty, value);
    }

    public GroundFilterMode ShowHoldShort
    {
        get => GetValue(ShowHoldShortProperty);
        set => SetValue(ShowHoldShortProperty, value);
    }

    public GroundFilterMode ShowParking
    {
        get => GetValue(ShowParkingProperty);
        set => SetValue(ShowParkingProperty, value);
    }

    public GroundFilterMode ShowSpot
    {
        get => GetValue(ShowSpotProperty);
        set => SetValue(ShowSpotProperty, value);
    }

    public GroundColorScheme ColorScheme
    {
        get => GetValue(ColorSchemeProperty);
        set => SetValue(ColorSchemeProperty, value);
    }

    public TowerCabImage? BackgroundImage
    {
        get => GetValue(BackgroundImageProperty);
        set => SetValue(BackgroundImageProperty, value);
    }

    public TowerCabMapData? TowerCabMap
    {
        get => GetValue(TowerCabMapProperty);
        set => SetValue(TowerCabMapProperty, value);
    }

    public bool ShowSatelliteImage
    {
        get => GetValue(ShowSatelliteImageProperty);
        set => SetValue(ShowSatelliteImageProperty, value);
    }

    public int SatelliteImageBrightness
    {
        get => GetValue(SatelliteImageBrightnessProperty);
        set => SetValue(SatelliteImageBrightnessProperty, value);
    }

    public bool ShowVideoMapOverlay
    {
        get => GetValue(ShowVideoMapOverlayProperty);
        set => SetValue(ShowVideoMapOverlayProperty, value);
    }

    public int VideoMapOverlayBrightness
    {
        get => GetValue(VideoMapOverlayBrightnessProperty);
        set => SetValue(VideoMapOverlayBrightnessProperty, value);
    }

    public bool ShowYaatLayout
    {
        get => GetValue(ShowYaatLayoutProperty);
        set => SetValue(ShowYaatLayoutProperty, value);
    }

    /// <summary>
    /// Whether this canvas draws <paramref name="route"/>'s preview under one of <paramref name="screenAreas"/>, rectangles in
    /// screen pixels: a stroke that touches one counts, a stretch off the canvas does not. False while the canvas is hidden or
    /// its layout layer, which draws the preview, is off.
    /// </summary>
    public bool IsRouteUnder(TaxiRoute route, IReadOnlyList<PixelRect> screenAreas)
    {
        if ((Layout is not { } layout) || (!ShowYaatLayout) || (!IsEffectivelyVisible) || (TopLevel.GetTopLevel(this) is null))
        {
            return false;
        }

        var shown = new Rect(Bounds.Size);
        List<Rect> areas =
        [
            .. screenAreas
                .Select(area => new Rect(this.PointToClient(area.TopLeft), this.PointToClient(area.BottomRight)).Intersect(shown))
                .Where(area => (area.Width > 0) && (area.Height > 0))
                .Select(area => area.Inflate(GroundRenderer.PreviewRouteWidthPx / 2)),
        ];
        return (areas.Count > 0)
            && GroundRenderer.RoutePolylines(Viewport, layout, route).Any(line => areas.Any(area => GroundRenderer.RunsThrough(line, area)));
    }

    public int YaatLayoutBrightness
    {
        get => GetValue(YaatLayoutBrightnessProperty);
        set => SetValue(YaatLayoutBrightnessProperty, value);
    }

    /// <summary>Whether the airport's Arrival/Departure Window reference marks are drawn.</summary>
    public bool ShowAdwMarkings
    {
        get => GetValue(ShowAdwMarkingsProperty);
        set => SetValue(ShowAdwMarkingsProperty, value);
    }

    public bool IsPanZoomLocked
    {
        get => GetValue(IsPanZoomLockedProperty);
        set => SetValue(IsPanZoomLockedProperty, value);
    }

    public double ViewCenterLat
    {
        get => GetValue(ViewCenterLatProperty);
        set => SetValue(ViewCenterLatProperty, value);
    }

    public double ViewCenterLon
    {
        get => GetValue(ViewCenterLonProperty);
        set => SetValue(ViewCenterLonProperty, value);
    }

    public double ViewZoom
    {
        get => GetValue(ViewZoomProperty);
        set => SetValue(ViewZoomProperty, value);
    }

    public double ViewRotation
    {
        get => GetValue(ViewRotationProperty);
        set => SetValue(ViewRotationProperty, value);
    }

    public bool HasSavedView
    {
        get => GetValue(HasSavedViewProperty);
        set => SetValue(HasSavedViewProperty, value);
    }

    public TaxiRoute? DrawnRoutePreview
    {
        get => GetValue(DrawnRoutePreviewProperty);
        set => SetValue(DrawnRoutePreviewProperty, value);
    }

    public bool IsDrawingRoute
    {
        get => GetValue(IsDrawingRouteProperty);
        set => SetValue(IsDrawingRouteProperty, value);
    }

    /// <summary>True while the distance measuring tool is intercepting clicks to pick endpoints.</summary>
    public bool IsMeasuring
    {
        get => GetValue(IsMeasuringProperty);
        set => SetValue(IsMeasuringProperty, value);
    }

    /// <summary>All placed measurements; only those created in the ground view render here.</summary>
    public IReadOnlyList<RangeBearingLine>? RangeBearingLines
    {
        get => GetValue(RangeBearingLinesProperty);
        set => SetValue(RangeBearingLinesProperty, value);
    }

    /// <summary>
    /// First endpoint of a half-placed measurement, for the rubber-band preview. Only shown here when it
    /// was picked in the ground view.
    /// </summary>
    public RblPendingAnchor? MeasureAnchor
    {
        get => GetValue(MeasureAnchorProperty);
        set => SetValue(MeasureAnchorProperty, value);
    }

    public IReadOnlyList<int>? DrawWaypoints
    {
        get => GetValue(DrawWaypointsProperty);
        set => SetValue(DrawWaypointsProperty, value);
    }

    public TaxiRoute? DrawHoverPreview
    {
        get => GetValue(DrawHoverPreviewProperty);
        set => SetValue(DrawHoverPreviewProperty, value);
    }

    /// <summary>The planned tug move being drawn, each move with the path it flies, or null when none is.</summary>
    public TugPlan? PushRoutePreview
    {
        get => GetValue(PushRoutePreviewProperty);
        set => SetValue(PushRoutePreviewProperty, value);
    }

    /// <summary>
    /// The push route's point markers, aligned with <see cref="DrawWaypoints"/> (positions, marked-point facings, forced
    /// kinds), or null when no push route is being drawn — which is also how the canvas tells push-draw from taxi-draw.
    /// </summary>
    public IReadOnlyList<PushWaypointMark>? PushWaypointMarks
    {
        get => GetValue(PushWaypointMarksProperty);
        set => SetValue(PushWaypointMarksProperty, value);
    }

    public IReadOnlyList<ShownTaxiRouteEntry>? ShownTaxiRoutes
    {
        get => GetValue(ShownTaxiRoutesProperty);
        set => SetValue(ShownTaxiRoutesProperty, value);
    }

    public int? HoveredNodeId => _hoveredNodeId;

    /// <summary>
    /// The pending Shift+drag marked point the last frame drew, with the cursor its facing arrow points toward; null when
    /// that frame drew none (no Shift gesture, or one still within the click threshold of its press).
    /// </summary>
    public PendingPushPoint? DrawnPendingPushPoint { get; private set; }

    /// <summary>
    /// The push-route markers the last frame drew: <see cref="PushWaypointMarks"/> itself, or a copy with a marker being
    /// dragged past the click threshold drawn at the cursor. Null when that frame drew none.
    /// </summary>
    public IReadOnlyList<PushWaypointMark>? DrawnPushWaypointMarks { get; private set; }

    /// <summary>Surfaces the datablock for the given callsign to the top of the Z-order.</summary>
    public void SurfaceDataBlock(string callsign)
    {
        State.SurfaceDataBlock(callsign);
        MarkDirty();
    }

    /// <summary>Returns true if the datablock for the given callsign is currently hidden.</summary>
    public bool IsDataBlockHidden(string callsign) => State.IsDataBlockHidden(callsign);

    /// <summary>Toggles the hidden state of the datablock for the given callsign.</summary>
    public void ToggleHiddenDataBlock(string callsign)
    {
        State.ToggleHiddenDataBlock(callsign);
        MarkDirty();
    }

    /// <summary>True when this view hides the datablock of any aircraft it is showing.</summary>
    public bool AnyDataBlockHidden => State.AnyDataBlockHidden(ShownCallsigns());

    /// <summary>
    /// Shows the datablock of every aircraft this view is showing, as unhiding each does. Backs the background menu's
    /// "Show all datablocks".
    /// </summary>
    public void ShowAllDataBlocks()
    {
        State.ShowAllDataBlocks(ShownCallsigns());
        MarkDirty();
    }

    private IEnumerable<string> ShownCallsigns() => (Aircraft ?? []).Select(ac => ac.Callsign);

    /// <summary>Sets whether all datablocks start hidden (inverts the hide/show logic).</summary>
    public void SetStartWithAllHidden(bool hidden)
    {
        if (State.SetStartWithAllHidden(hidden))
        {
            MarkDirty();
        }
    }

    /// <summary>Fired when a node is right-clicked. Args: nodeId, screen position.</summary>
    public event Action<int, Point>? NodeRightClicked;

    /// <summary>Fired when an aircraft is right-clicked. Args: callsign, screen position.</summary>
    public event Action<string, Point>? AircraftRightClicked;

    /// <summary>A right-click on a runways-only layout that hit no aircraft: the view opens the map-level menu there.</summary>
    public event Action<Point>? MapRightClicked;

    /// <summary>Fired when an aircraft is left-clicked. Args: callsign.</summary>
    public event Action<string>? AircraftLeftClicked;

    /// <summary>Fired when an aircraft is Ctrl+left-clicked. Args: callsign.</summary>
    public event Action<string>? AircraftCtrlClicked;

    /// <summary>Fired when empty space is left-clicked (deselect).</summary>
    public event Action? EmptySpaceClicked;

    /// <summary>
    /// Fired when a runway-threshold marker is left-clicked while an aircraft is selected.
    /// Args: runway-end designator (e.g. <c>"28L"</c>), screen position of the click.
    /// </summary>
    public event Action<string, Point>? RunwayThresholdClicked;

    /// <summary>
    /// Fired when a runway-threshold marker is right-clicked while an aircraft is selected.
    /// Args: runway-end designator (e.g. <c>"28L"</c>), screen position of the click.
    /// </summary>
    public event Action<string, Point>? RunwayThresholdRightClicked;

    /// <summary>
    /// Fired when a runway's surface is right-clicked away from its hold-short nodes and threshold markers while the
    /// selected aircraft can be given a taxi route. Args: every runway under the click (e.g. <c>"28R/10L"</c>), nearest
    /// centerline first (<see cref="FindRunwaysAtPoint"/>), and the screen position of the click.
    /// </summary>
    public event Action<IReadOnlyList<string>, Point>? RunwaySurfaceRightClicked;

    /// <summary>Fired when a node is left-clicked during draw mode.</summary>
    public event Action<int>? DrawNodeClicked;

    /// <summary>Fired when a node is right-clicked or double-clicked during draw mode (finish).</summary>
    public event Action<int, Point>? DrawNodeFinished;

    /// <summary>Fired when the hovered node changes during draw mode. Args: nodeId (null if no node).</summary>
    public event Action<int?>? DrawNodeHovered;

    /// <summary>
    /// Fired on a right-click while a push route is being drawn. Args: the indices of every point marker under the
    /// pointer, and the node under it (null if none).
    /// </summary>
    public event Action<IReadOnlyList<int>, int?>? PushRouteRightClicked;

    /// <summary>
    /// Fired when a Shift+click or Shift+drag places a marked point while a push route is being drawn. Args: the point
    /// (where the press landed, never snapped to a node), where a drag was released (null for a click, whose point
    /// has no facing), and whether it was the right button, which also finishes the route.
    /// </summary>
    public event Action<LatLon, LatLon?, bool>? DrawFreePointPlaced;

    /// <summary>
    /// Fired when a left-drag on a push-route target's marker is released past the click threshold. Args: the target's
    /// index in <see cref="DrawWaypoints"/> (never 0, the start), and where the drag was released.
    /// </summary>
    public event Action<int, LatLon>? PushMarkerDragged;

    /// <summary>Fired when the measuring tool picks an endpoint — first click anchors, second completes.</summary>
    public event Action<RblEndpoint>? MeasurePointPicked;

    /// <summary>Fired when an Alt-drag measurement is released, supplying both endpoints at once.</summary>
    public event Action<RblEndpoint, RblEndpoint>? MeasureDragCompleted;

    /// <summary>Fired when the user cancels a half-placed measurement (Escape or right-click).</summary>
    public event Action? MeasureCancelled;

    /// <summary>
    /// Fired when the aircraft under the cursor changes (null when none). Drives the transient
    /// hover taxi-route preview. Not raised while drawing a route.
    /// </summary>
    public event Action<string?>? HoveredAircraftChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == LayoutProperty)
        {
            // Per-callsign datablock state deliberately survives this: the Layout binding re-fires
            // on tab detach/reattach, and the view-model owns the real lifecycle clears.
            _initialFitDone = false;
            _gateStands = GateStands.From(Layout);
            TryInitialView();
            InvalidateVisual();
        }
        else if (change.Property == PushWaypointMarksProperty)
        {
            // Republished markers (a target added or undone) may no longer carry the dragged index, so the drag ends here.
            _markerDragIndex = null;
            MarkDirty();
        }
        else if (
            change.Property == DataBlockStateProperty
            || change.Property == AircraftProperty
            || change.Property == SelectedAircraftProperty
            || change.Property == HoverTaxiRouteProperty
            || change.Property == PreviewRouteProperty
            || change.Property == ScopePreviewProperty
            || change.Property == DrawnRoutePreviewProperty
            || change.Property == DrawHoverPreviewProperty
            || change.Property == DrawWaypointsProperty
            || change.Property == PushRoutePreviewProperty
            || change.Property == ShownTaxiRoutesProperty
            || change.Property == ShowDebugInfoProperty
            || change.Property == ShowRunwayLabelsProperty
            || change.Property == ShowTaxiwayLabelsProperty
            || change.Property == ShowHoldShortProperty
            || change.Property == ShowParkingProperty
            || change.Property == ShowSpotProperty
            || change.Property == DeconflictModeProperty
            || change.Property == BackgroundImageProperty
            || change.Property == TowerCabMapProperty
            || change.Property == ShowSatelliteImageProperty
            || change.Property == SatelliteImageBrightnessProperty
            || change.Property == ShowVideoMapOverlayProperty
            || change.Property == VideoMapOverlayBrightnessProperty
            || change.Property == ShowYaatLayoutProperty
            || change.Property == YaatLayoutBrightnessProperty
            || change.Property == ShowAdwMarkingsProperty
        )
        {
            MarkDirty();
        }
        else if (change.Property == ColorSchemeProperty)
        {
            _renderer.SetColors(ColorScheme);
            MarkDirty();
        }
        else if (change.Property == IsPanZoomLockedProperty)
        {
            IsPanZoomEnabled = !IsPanZoomLocked;
        }
        else if (
            !_suppressViewSync
            && _initialFitDone
            && (
                change.Property == ViewCenterLatProperty
                || change.Property == ViewCenterLonProperty
                || change.Property == ViewZoomProperty
                || change.Property == ViewRotationProperty
            )
        )
        {
            ApplyViewToViewport();
        }
        else if (change.Property == IsDrawingRouteProperty)
        {
            Cursor = IsDrawingRoute ? new Cursor(StandardCursorType.Cross) : Cursor.Default;
            if (!IsDrawingRoute)
            {
                _freePointPress = null;
                _markerDragIndex = null;
            }

            MarkDirty();
        }

        if ((change.Property == DataBlockStateProperty) && (_watchedDataBlockState is not null))
        {
            WatchDataBlockState(State);
        }
    }

    /// <summary>The datablock state whose highlight changes repaint this canvas while it is in the visual tree.</summary>
    private GroundDataBlockViewState? _watchedDataBlockState;

    /// <summary>The datablock state whose highlight changes repaint this canvas now, or null while detached. Test seam.</summary>
    internal GroundDataBlockViewState? WatchedDataBlockState => _watchedDataBlockState;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WatchDataBlockState(State);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        WatchDataBlockState(null);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// Repaints on <paramref name="state"/>'s highlight changes (a context-menu traffic row hovered) instead of the previous
    /// state's.
    /// </summary>
    private void WatchDataBlockState(GroundDataBlockViewState? state)
    {
        _watchedDataBlockState?.HighlightsChanged -= MarkDirty;
        _watchedDataBlockState = state;
        _watchedDataBlockState?.HighlightsChanged += MarkDirty;
    }

    private sealed record RenderSnapshot(
        GroundLayoutDto? Layout,
        IReadOnlyList<AircraftModel> Aircraft,
        AircraftModel? SelectedAircraft,
        int? HoveredNodeId,
        string? HoveredRunwayEnd,
        TaxiRoute? HoverTaxiRoute,
        TaxiRoute? PreviewRoute,
        ScopePreview? ScopePreview,
        TaxiRoute? DrawnRoutePreview,
        TaxiRoute? DrawHoverPreview,
        IReadOnlyList<int>? DrawWaypoints,
        IReadOnlyList<PushWaypointMark>? PushWaypointMarks,
        TugPlan? PushRoutePreview,
        bool IsDrawingRoute,
        IReadOnlyDictionary<string, SKPoint> DataBlockOffsets,
        IReadOnlyDictionary<string, SKPoint> DeconflictOffsets,
        bool ShowDebugInfo,
        IReadOnlyList<string> CornerLines,
        bool ShowRunwayLabels,
        bool ShowTaxiwayLabels,
        GroundFilterMode ShowHoldShort,
        GroundFilterMode ShowParking,
        GroundFilterMode ShowSpot,
        IReadOnlyList<ShownTaxiRouteEntry>? ShownTaxiRoutes,
        IReadOnlySet<string> HighlightedCallsigns,
        IReadOnlySet<string> HiddenDataBlockCallsigns,
        TowerCabImage? BackgroundImage,
        TowerCabMapData? TowerCabMap,
        bool ShowSatelliteImage,
        int SatelliteImageBrightness,
        bool ShowVideoMapOverlay,
        int VideoMapOverlayBrightness,
        bool ShowYaatLayout,
        int YaatLayoutBrightness,
        bool ShowAdwMarkings,
        IReadOnlyList<ResolvedRbl>? RangeBearingLines,
        ResolvedRbl? PendingRangeBearingLine,
        IReadOnlyDictionary<int, SKRect> RblReadoutRects,
        (string Label, SKPoint NodePos)? CtrlNodeHover,
        PendingPushPoint? PendingPushPoint,
        GateStands? GateStands,
        IReadOnlyList<ScopeReplayBubble> ReplayBubbles
    );

    protected override object? CreateRenderSnapshot()
    {
        GroundDataBlockViewState state = State;
        IReadOnlyList<AircraftModel> aircraft = SortByZOrder(VisibleAircraft(), state.DataBlockZOrder);
        IReadOnlyDictionary<string, SKPoint> deconflictOffsets = RunDeconfliction(aircraft);
        HashSet<string> hiddenDbs = HiddenDataBlocks(state, aircraft);

        (List<ResolvedRbl>? measurements, ResolvedRbl? pendingMeasurement) = ResolveMeasurements();
        (IReadOnlyDictionary<int, SKRect> readoutRects, IReadOnlyDictionary<string, SKPoint> shippedOffsets) = PlaceRblReadouts(
            aircraft,
            hiddenDbs,
            measurements,
            pendingMeasurement,
            deconflictOffsets
        );

        (string Label, SKPoint NodePos)? ctrlNodeHover = ResolveCtrlNodeHover();
        DrawnPendingPushPoint = ResolvePendingPushPoint();
        DrawnPushWaypointMarks = PushWaypointMarksToDraw();

        return new RenderSnapshot(
            Layout,
            aircraft,
            SelectedAircraft,
            _hoveredNodeId,
            _hoveredRunwayEnd,
            HoverTaxiRoute,
            PreviewRoute,
            ScopePreview,
            DrawnRoutePreview,
            DrawHoverPreview,
            DrawWaypoints,
            DrawnPushWaypointMarks,
            PushRoutePreview,
            IsDrawingRoute,
            new Dictionary<string, SKPoint>(state.ManualOffsets),
            shippedOffsets,
            ShowDebugInfo,
            GroundRenderer.CornerLines(CurrentClockLine(), WeatherInfo?.ToDisplayString() ?? WeatherNote),
            ShowRunwayLabels,
            ShowTaxiwayLabels,
            ShowHoldShort,
            ShowParking,
            ShowSpot,
            ShownTaxiRoutes,
            new HashSet<string>(state.HighlightedCallsigns),
            hiddenDbs,
            BackgroundImage,
            TowerCabMap,
            ShowSatelliteImage,
            SatelliteImageBrightness,
            ShowVideoMapOverlay,
            VideoMapOverlayBrightness,
            ShowYaatLayout,
            YaatLayoutBrightness,
            ShowAdwMarkings,
            measurements,
            pendingMeasurement,
            readoutRects,
            ctrlNodeHover,
            DrawnPendingPushPoint,
            _gateStands,
            PlaceReplayBubbles(aircraft, hiddenDbs)
        );
    }

    /// <summary>The callsigns whose datablock is hidden this frame: all but the shown ones under start-hidden, else the hidden ones.</summary>
    private static HashSet<string> HiddenDataBlocks(GroundDataBlockViewState state, IReadOnlyList<AircraftModel> aircraft)
    {
        var hiddenDbs = new HashSet<string>();
        if (state.StartWithAllHidden)
        {
            foreach (AircraftModel ac in aircraft)
            {
                if (!state.ShownDataBlockCallsigns.Contains(ac.Callsign))
                {
                    hiddenDbs.Add(ac.Callsign);
                }
            }
        }
        else
        {
            foreach (string cs in state.HiddenDataBlockCallsigns)
            {
                hiddenDbs.Add(cs);
            }
        }

        return hiddenDbs;
    }

    /// <summary>
    /// The replay command bubbles a frame draws: for each aircraft whose ground datablock draws (a layout is shown, and the block
    /// is not hidden unless the aircraft is selected, as GroundRenderer.DrawOneDataBlock decides), its stack above-right of the
    /// block's rect, measured in the datablock's bold face at the datablock size the bubble font shares. On the UI thread.
    /// </summary>
    private List<ScopeReplayBubble> PlaceReplayBubbles(IReadOnlyList<AircraftModel> aircraft, HashSet<string> hiddenDataBlocks)
    {
        if ((Layout is null) || (_replayBubbles is not { HasAny: true } bubbles))
        {
            return [];
        }

        var placed = new List<ScopeReplayBubble>();
        foreach (AircraftModel ac in aircraft)
        {
            IReadOnlyList<ReplayCommandBubble> stack = bubbles.For(ac.Callsign);
            if ((stack.Count == 0) || (hiddenDataBlocks.Contains(ac.Callsign) && !ReferenceEquals(ac, SelectedAircraft)))
            {
                continue;
            }

            ScopeReplayBubbles.PlaceAt(ac.Callsign, DataBlockRect(ac, includeNudge: true), stack, _hitTestFont, placed);
        }

        return placed;
    }

    /// <summary>Resolves the placed measurements and the half-placed one (picked in this view) for this frame.</summary>
    private (List<ResolvedRbl>? Lines, ResolvedRbl? Pending) ResolveMeasurements()
    {
        IReadOnlyList<RangeBearingLine>? placedMeasurements = RangeBearingLines;
        // A half-placed anchor picked in the other view previews there, not here.
        RblEndpoint? measureAnchor =
            _measureDragAnchor ?? (MeasureAnchor is { View: RblView.Ground } pending ? pending.Endpoint : (RblEndpoint?)null);
        if ((placedMeasurements is not { Count: > 0 }) && (measureAnchor is null))
        {
            return (null, null);
        }

        RblTrackLookup lookup = BuildMeasureLookup();
        List<ResolvedRbl>? measurements = placedMeasurements is { Count: > 0 }
            ? RangeBearingLineResolver.Resolve(placedMeasurements, lookup, GroundViewModel.MeasureUnits, GroundViewModel.MeasureView, null)
            : null;
        ResolvedRbl? pendingMeasurement = null;
        if (measureAnchor is not null)
        {
            (double Lat, double Lon) cursor = Viewport.ScreenToLatLon((float)_pointerPos.X, (float)_pointerPos.Y);
            pendingMeasurement = RangeBearingLineResolver.ResolvePending(
                measureAnchor,
                new LatLon(cursor.Lat, cursor.Lon),
                lookup,
                GroundViewModel.MeasureUnits
            );
        }

        return (measurements, pendingMeasurement);
    }

    /// <summary>
    /// Places this frame's measurement readouts clear of datablocks and symbols (<see cref="RblReadoutPlacement"/>),
    /// rewriting <see cref="_rblNudgeOffsets"/> and <see cref="_rblReadoutSpots"/>. Returns each readout's rect by slot
    /// and the datablock offsets to ship to the draw: <paramref name="deconflictOffsets"/> with every nudge folded in.
    /// </summary>
    private (IReadOnlyDictionary<int, SKRect> ReadoutRects, IReadOnlyDictionary<string, SKPoint> Offsets) PlaceRblReadouts(
        IReadOnlyList<AircraftModel> aircraft,
        IReadOnlySet<string> hiddenDataBlocks,
        IReadOnlyList<ResolvedRbl>? lines,
        ResolvedRbl? pending,
        IReadOnlyDictionary<string, SKPoint> deconflictOffsets
    )
    {
        if ((lines is not { Count: > 0 }) && (pending is null))
        {
            return ClearRblPlacement(deconflictOffsets);
        }

        List<RblReadout> readouts = RangeBearingRenderer.BuildReadouts(lines, pending, Viewport, _rblMeasureFont);
        if (readouts.Count == 0)
        {
            return ClearRblPlacement(deconflictOffsets);
        }

        RblObstacles obstacles = BuildRblObstacles(aircraft, hiddenDataBlocks);
        Dictionary<int, SKRect> rects = RblReadoutPlacement.PlaceAll(readouts, obstacles, _rblReadoutSpots, _rblNudgeOffsets);
        if (_rblNudgeOffsets.Count == 0)
        {
            return (rects, deconflictOffsets);
        }

        var merged = new Dictionary<string, SKPoint>(deconflictOffsets);
        foreach (string callsign in _rblNudgeOffsets.Keys)
        {
            if (DeconflictOffsetFor(callsign) is { } nudged)
            {
                merged[callsign] = nudged;
            }
        }

        return (rects, merged);
    }

    /// <summary>
    /// What the readouts avoid: every drawn datablock with no nudge applied — movable at its default or
    /// auto-deconflicted placement, fixed with a manual drag offset — and every symbol. A hidden block is not drawn,
    /// so it is neither.
    /// </summary>
    private RblObstacles BuildRblObstacles(IReadOnlyList<AircraftModel> aircraft, IReadOnlySet<string> hiddenDataBlocks)
    {
        var fixedBlocks = new List<SKRect>();
        var movable = new List<RblMovableBlock>();
        var symbols = new List<SKPoint>(aircraft.Count);
        foreach (AircraftModel ac in aircraft)
        {
            (float sx, float sy) = Viewport.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);
            symbols.Add(new SKPoint(sx, sy));
            if (hiddenDataBlocks.Contains(ac.Callsign) && !ReferenceEquals(ac, SelectedAircraft))
            {
                continue;
            }

            SKRect rect = DataBlockRect(ac, includeNudge: false);
            if (State.ManualOffsets.ContainsKey(ac.Callsign))
            {
                fixedBlocks.Add(rect);
            }
            else
            {
                movable.Add(new RblMovableBlock(ac.Callsign, new SKPoint(sx, sy), rect));
            }
        }

        var bounds = new SKRect(0, 0, Viewport.PixelWidth, Viewport.PixelHeight);
        float maxLeader = DatablockDeconfliction.MaxLeaderLength(DatablockDeconfliction.Options.Default(bounds));
        return new RblObstacles
        {
            FixedBlocks = fixedBlocks,
            PlacedThisFrame = [],
            MovableBlocks = movable,
            SymbolCentres = symbols,
            SymbolHalfSide = AircraftHitRadiusPx,
            MaxLeaderLength = maxLeader,
            ViewSize = new SKSize(Viewport.PixelWidth, Viewport.PixelHeight),
        };
    }

    /// <summary>No readouts this frame: every nudge returns and no spot is remembered.</summary>
    private (IReadOnlyDictionary<int, SKRect> ReadoutRects, IReadOnlyDictionary<string, SKPoint> Offsets) ClearRblPlacement(
        IReadOnlyDictionary<string, SKPoint> deconflictOffsets
    )
    {
        _rblNudgeOffsets.Clear();
        _rblReadoutSpots.Clear();
        return (NoReadoutRects, deconflictOffsets);
    }

    /// <summary>
    /// Builds one render snapshot, as a frame does, and returns the datablock offsets and readout rects it ships to the
    /// draw — the parity tests compare them with the hit-test placement.
    /// </summary>
    internal (IReadOnlyDictionary<string, SKPoint> DeconflictOffsets, IReadOnlyDictionary<int, SKRect> ReadoutRects) CaptureSnapshotPlacement()
    {
        var snapshot = (RenderSnapshot)CreateRenderSnapshot()!;
        return (snapshot.DeconflictOffsets, snapshot.RblReadoutRects);
    }

    /// <summary>
    /// The marked point a Shift gesture is placing, once the pointer has moved past the click threshold from the press
    /// (the same threshold that gives the placed point its facing on release); null otherwise.
    /// </summary>
    private PendingPushPoint? ResolvePendingPushPoint()
    {
        if ((_freePointPress is not { } press) || !IsDrawingPushRoute || !IsPastClickThreshold(press, _freePointCursor))
        {
            return null;
        }

        (double lat, double lon) = Viewport.ScreenToLatLon((float)press.X, (float)press.Y);
        (double cursorLat, double cursorLon) = Viewport.ScreenToLatLon((float)_freePointCursor.X, (float)_freePointCursor.Y);
        int number = (PushWaypointMarks?.Count ?? 0) + 1;
        return new PendingPushPoint(new LatLon(lat, lon), new LatLon(cursorLat, cursorLon), number);
    }

    /// <summary>
    /// The push-route markers as the next frame draws them: the published ones, with a marker being dragged past the click
    /// threshold drawn at the cursor instead.
    /// </summary>
    private IReadOnlyList<PushWaypointMark>? PushWaypointMarksToDraw()
    {
        IReadOnlyList<PushWaypointMark>? marks = PushWaypointMarks;
        if (
            (marks is null)
            || (_markerDragIndex is not { } index)
            || (index >= marks.Count)
            || !IsPastClickThreshold(_markerDragStart, _markerDragCursor)
        )
        {
            return marks;
        }

        (double lat, double lon) = Viewport.ScreenToLatLon((float)_markerDragCursor.X, (float)_markerDragCursor.Y);
        List<PushWaypointMark> dragged = [.. marks];
        dragged[index] = marks[index] with { Position = new LatLon(lat, lon) };
        return dragged;
    }

    /// <summary>True when <paramref name="to"/> is farther than the click threshold from <paramref name="from"/>: a drag, not a click.</summary>
    private static bool IsPastClickThreshold(Point from, Point to)
    {
        double dx = to.X - from.X;
        double dy = to.Y - from.Y;
        return ((dx * dx) + (dy * dy)) > ClickDragThresholdSq;
    }

    protected override void RenderFromSnapshot(SKCanvas canvas, MapViewport viewport, object? snapshot)
    {
        if (snapshot is not RenderSnapshot s)
        {
            return;
        }

        // The render thread takes the stands from the snapshot, never from the UI thread's field.
        _renderer.GateStands = s.GateStands;
        _renderer.Render(
            canvas,
            viewport,
            s.Layout,
            s.Aircraft,
            s.SelectedAircraft,
            s.HoveredNodeId,
            s.HoveredRunwayEnd,
            s.HoverTaxiRoute,
            s.PreviewRoute,
            s.ScopePreview,
            s.DrawnRoutePreview,
            s.DrawHoverPreview,
            s.DrawWaypoints,
            s.PushWaypointMarks,
            s.PushRoutePreview,
            s.DataBlockOffsets,
            s.DeconflictOffsets,
            s.ShowDebugInfo,
            s.CornerLines,
            s.ShowRunwayLabels,
            s.ShowTaxiwayLabels,
            s.ShowHoldShort,
            s.ShowParking,
            s.ShowSpot,
            s.ShownTaxiRoutes,
            s.HighlightedCallsigns,
            s.HiddenDataBlockCallsigns,
            s.BackgroundImage,
            s.TowerCabMap,
            s.ShowSatelliteImage,
            s.SatelliteImageBrightness,
            s.ShowVideoMapOverlay,
            s.VideoMapOverlayBrightness,
            s.ShowYaatLayout,
            s.YaatLayoutBrightness,
            s.ShowAdwMarkings,
            s.CtrlNodeHover
        );

        // Above every datablock, below the push point and the measurements.
        _renderer.DrawReplayBubbles(canvas, s.ReplayBubbles);
        _renderer.DrawPendingPushPoint(canvas, viewport, s.PendingPushPoint);

        // Drawn last so a measurement stays readable over aircraft symbols, datablocks, and the surface.
        _renderer.DrawRangeBearingLines(canvas, viewport, s.RangeBearingLines, s.PendingRangeBearingLine, s.RblReadoutRects);
    }

    private static IReadOnlyList<AircraftModel> SortByZOrder(IReadOnlyList<AircraftModel> aircraft, Dictionary<string, int> zOrder)
    {
        if (zOrder.Count == 0)
        {
            return aircraft;
        }

        var sorted = new List<AircraftModel>(aircraft);
        sorted.Sort(
            (a, b) =>
            {
                zOrder.TryGetValue(a.Callsign, out int za);
                zOrder.TryGetValue(b.Callsign, out int zb);
                return za.CompareTo(zb);
            }
        );
        return sorted;
    }

    /// <summary>
    /// The aircraft the Tower Cab view currently shows — the membership filter applied with this
    /// canvas's airport geometry and weather (cloud ceiling) — shared by render and both hit-testers.
    /// </summary>
    private List<AircraftModel> VisibleAircraft() =>
        FilterActiveAircraft(Aircraft, AirportCenterLat, AirportCenterLon, AirportElevation, GroundRenderer.ResolveAirborneMaxAglFt(WeatherInfo));

    /// <summary>
    /// Aircraft eligible for the Ground (Tower Cab) display, the single chokepoint for both render and
    /// the hit-testers. The view is an out-the-window picture: it shows real aircraft on the surface
    /// and within visual range of the field — within 10 nm laterally and the cloud ceiling / 6,000 ft
    /// AGL vertically (<see cref="GroundRenderer.IsAirborneVisible"/>). On-ground aircraft are always
    /// kept; an airborne aircraft is kept only while inside that bound. The only membership exclusion is
    /// a pure phantom — a CRC <c>DA</c>/<c>VP</c> data block typed for a callsign with no real aircraft
    /// body (<c>IsUnsupported &amp;&amp; !IsGhostOverlay</c>) — because there is no aircraft in space to
    /// see. A ghost overlay (<c>IsGhostOverlay</c>) is attached to a real scenario aircraft, so it is
    /// treated like any other aircraft (which also means it never flickers off the view at rotation).
    /// Delayed-spawn aircraft are hidden until they appear.
    /// </summary>
    private static List<AircraftModel> FilterActiveAircraft(
        IReadOnlyList<AircraftModel>? aircraft,
        double airportCenterLat,
        double airportCenterLon,
        double airportElevation,
        double airborneMaxAglFt
    )
    {
        if (aircraft is null || aircraft.Count == 0)
        {
            return [];
        }

        var result = new List<AircraftModel>(aircraft.Count);
        foreach (AircraftModel ac in aircraft)
        {
            if (ac.IsDelayed)
            {
                continue;
            }

            if (ac.IsUnsupported && !ac.IsGhostOverlay)
            {
                continue;
            }

            if (!ac.IsOnGround && !GroundRenderer.IsAirborneVisible(ac, airportCenterLat, airportCenterLon, airportElevation, airborneMaxAglFt))
            {
                continue;
            }

            result.Add(ac);
        }
        return result;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_isDraggingDataBlock)
        {
            Point pos = e.GetPosition(this);
            float dx = (float)(pos.X - _dragStartMousePos.X);
            float dy = (float)(pos.Y - _dragStartMousePos.Y);

            if (!_dragThresholdMet && dx * dx + dy * dy > 16)
            {
                _dragThresholdMet = true;
            }

            if (_dragThresholdMet && _dragCallsign is not null)
            {
                State.ManualOffsets[_dragCallsign] = new SKPoint(_dragStartOffset.X + dx, _dragStartOffset.Y + dy);
                MarkDirty();
            }

            e.Handled = true;
            return;
        }

        base.OnPointerMoved(e);
        Point hoverPos = e.GetPosition(this);
        _pointerPos = hoverPos;
        UpdateHoveredNode(hoverPos);
        UpdateHoveredAircraft(hoverPos);

        // Past the threshold this right-button press is a pan, not a click — suppress the menu on release.
        _rightClick.Move(hoverPos);

        // Keep the half-placed measurement's rubber band glued to the cursor.
        if (MeasureAnchor is not null || _measureDragAnchor is not null)
        {
            MarkDirty();
        }

        TrackPushDrawDrags(hoverPos);

        // Ctrl+hover marks the nearest node. Repaint while held (so the marker follows the cursor)
        // and on the frame Ctrl is released (so the marker clears).
        bool ctrlHeld = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (ctrlHeld || _ctrlHeldAtPointer)
        {
            MarkDirty();
        }
        _ctrlHeldAtPointer = ctrlHeld;
    }

    /// <summary>
    /// Keeps a Shift+drag's pending point and facing arrow, or a dragged push marker, on the cursor, and clears them when
    /// the pointer comes back within the click threshold of the press.
    /// </summary>
    private void TrackPushDrawDrags(Point pointerPos)
    {
        if (_freePointPress is { } freePointPress)
        {
            TrackDragCursor(freePointPress, ref _freePointCursor, pointerPos);
        }

        if (_markerDragIndex is not null)
        {
            TrackDragCursor(_markerDragStart, ref _markerDragCursor, pointerPos);
        }
    }

    /// <summary>Moves a drag's cursor, repainting while the drag is past the click threshold and on the move that brings it back within.</summary>
    private void TrackDragCursor(Point start, ref Point cursor, Point pointerPos)
    {
        bool wasShown = IsPastClickThreshold(start, cursor);
        cursor = pointerPos;
        if (wasShown || IsPastClickThreshold(start, pointerPos))
        {
            MarkDirty();
        }
    }

    // Pressing or releasing Ctrl without moving the pointer shows or clears the node marker at once.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            SetCtrlHeldAtPointer(true);
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            SetCtrlHeldAtPointer(false);
        }
    }

    // Key events go to the focused element, so a Ctrl release after focus moves away never arrives here.
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        SetCtrlHeldAtPointer(false);
    }

    private void SetCtrlHeldAtPointer(bool held)
    {
        if (held == _ctrlHeldAtPointer)
        {
            return;
        }

        _ctrlHeldAtPointer = held;
        MarkDirty();
    }

    /// <summary>
    /// Resolves measurement endpoints against the aircraft this canvas is showing, so a latched endpoint
    /// tracks its aircraft. Built on the UI thread; the resolved list is immutable.
    /// </summary>
    private RblTrackLookup BuildMeasureLookup()
    {
        IReadOnlyList<AircraftModel>? aircraft = Aircraft;
        return callsign =>
        {
            if (aircraft is null)
            {
                return null;
            }

            foreach (AircraftModel ac in aircraft)
            {
                if (string.Equals(ac.Callsign, callsign, StringComparison.Ordinal))
                {
                    return new RblTrack(ac.Position, ac.GroundSpeed);
                }
            }

            return null;
        };
    }

    /// <summary>
    /// Turns a clicked point into a measurement endpoint: an aircraft under the cursor becomes a latched
    /// endpoint that travels with it, anything else becomes a fixed point on the surface.
    /// </summary>
    /// <remarks>
    /// Unlike the taxi-route tools, this deliberately does not snap to the ground graph — measuring the
    /// gap between a wingtip and a hold bar means picking the exact spot the cursor is over.
    /// </remarks>
    public RblEndpoint MeasureEndpointAt(Point pos)
    {
        AircraftModel? aircraft = FindAircraftAtPoint(pos) ?? FindDataBlockAtPoint(pos);
        if (aircraft is not null)
        {
            return RblEndpoint.OnAircraft(aircraft.Callsign);
        }

        (double lat, double lon) = Viewport.ScreenToLatLon((float)pos.X, (float)pos.Y);
        return RblEndpoint.AtPoint(new LatLon(lat, lon), "");
    }

    /// <summary>
    /// Slot number of the measurement drawn nearest <paramref name="pos" />, or null when none is within
    /// picking distance. Used to offer "remove" on the right-click menu.
    /// </summary>
    public int? MeasurementSlotAt(Point pos)
    {
        if (RangeBearingLines is not { Count: > 0 } lines)
        {
            return null;
        }

        List<ResolvedRbl> resolved = RangeBearingLineResolver.Resolve(
            lines,
            BuildMeasureLookup(),
            GroundViewModel.MeasureUnits,
            GroundViewModel.MeasureView,
            null
        );
        return RangeBearingHitTest.NearestSlot(resolved, Viewport, (float)pos.X, (float)pos.Y, MeasurePickRadiusPx);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHoveredAircraftCallsign(null);
    }

    /// <summary>
    /// Hit-tests the aircraft under the cursor (datablock first, then position symbol) and raises
    /// <see cref="HoveredAircraftChanged"/> when it changes. Suppressed while drawing a route.
    /// </summary>
    private void UpdateHoveredAircraft(Point screenPos)
    {
        AircraftModel? ac = IsDrawingRoute ? null : (FindDataBlockAtPoint(screenPos) ?? FindAircraftAtPoint(screenPos));
        SetHoveredAircraftCallsign(ac?.Callsign);
    }

    private void SetHoveredAircraftCallsign(string? callsign)
    {
        if (string.Equals(_hoveredAircraftCallsign, callsign, StringComparison.Ordinal))
        {
            return;
        }

        _hoveredAircraftCallsign = callsign;
        HoveredAircraftChanged?.Invoke(callsign);
        MarkDirty();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Point pos = e.GetPosition(this);
        PointerPointProperties props = e.GetCurrentPoint(this).Properties;

        // Distance measuring. Alt+left-drag measures without arming the tool first; once armed (toolbar
        // button, hotkey, context menu, or .rbl) plain left-clicks pick the endpoints. Both are exclusive
        // modes, so they sit above the datablock, route-drawing, and aircraft rungs.
        if (props.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            _measureDragAnchor = MeasureEndpointAt(pos);
            _measureDragStart = pos;
            e.Handled = true;
            return;
        }

        if (IsMeasuring && props.IsLeftButtonPressed)
        {
            MeasurePointPicked?.Invoke(MeasureEndpointAt(pos));
            e.Handled = true;
            return;
        }

        if (TryBeginPushDrawGesture(e, pos, props))
        {
            return;
        }

        if (TryToggleHiddenOnShiftClick(e, pos, props))
        {
            return;
        }

        // Right button: record the press and let panning start, but decide nothing yet. Which of the two
        // gestures this is — a click that opens a menu, or a drag that pans — is only known on release,
        // once we can see whether the pointer moved. Firing a menu here would mean a right-drag that
        // happens to start on a datablock, aircraft, or node never pans.
        if (props.IsRightButtonPressed)
        {
            _rightClick.Press(pos);

            if (IsPanZoomEnabled)
            {
                base.OnPointerPressed(e);
            }

            return;
        }

        if (props.IsMiddleButtonPressed)
        {
            AircraftModel? hitAc = FindDataBlockAtPoint(pos) ?? FindAircraftAtPoint(pos);
            if (hitAc is not null)
            {
                State.ToggleHighlight(hitAc.Callsign);

                if (IsDataBlockHidden(hitAc.Callsign))
                {
                    ToggleHiddenDataBlock(hitAc.Callsign);
                }

                MarkDirty();
                e.Handled = true;
            }

            return;
        }

        AircraftModel? dataBlockAc = FindDataBlockAtPoint(pos);
        if (dataBlockAc is not null)
        {
            SurfaceDataBlock(dataBlockAc.Callsign);

            if (props.IsLeftButtonPressed)
            {
                if (PlatformHelper.HasActionModifier(e.KeyModifiers))
                {
                    AircraftCtrlClicked?.Invoke(dataBlockAc.Callsign);
                }
                else
                {
                    AircraftLeftClicked?.Invoke(dataBlockAc.Callsign);
                }

                _isDraggingDataBlock = true;
                _dragCallsign = dataBlockAc.Callsign;
                _dragStartOffset = ResolvedDataBlockOffset(dataBlockAc.Callsign);
                _dragStartMousePos = pos;
                _dragThresholdMet = false;
                e.Handled = true;
                return;
            }
        }

        if (IsDrawingRoute)
        {
            if (props.IsLeftButtonPressed)
            {
                GroundNodeDto? node = FindNodeAtPoint(pos);
                if (node is not null)
                {
                    DrawNodeClicked?.Invoke(node.Id);
                    e.Handled = true;
                    return;
                }
            }

            base.OnPointerPressed(e);
            return;
        }

        if (props.IsLeftButtonPressed)
        {
            AircraftModel? ac = FindAircraftAtPoint(pos);
            if (ac is not null)
            {
                SurfaceDataBlock(ac.Callsign);
                if (PlatformHelper.HasActionModifier(e.KeyModifiers))
                {
                    AircraftCtrlClicked?.Invoke(ac.Callsign);
                }
                else
                {
                    AircraftLeftClicked?.Invoke(ac.Callsign);
                }
                e.Handled = true;
                return;
            }

            if (SelectedAircraft is not null)
            {
                (string RunwayEnd, LatLon Position)? threshold = FindRunwayThresholdAtPoint(pos);
                if (threshold is { } hit)
                {
                    RunwayThresholdClicked?.Invoke(hit.RunwayEnd, pos);
                    e.Handled = true;
                    return;
                }
            }

            // Speech-bubble click-to-dismiss: record the press but let pan still initiate.
            // Release-side checks pointer movement and only dismisses on a genuine click.
            AircraftModel? bubbleAc = FindBubbleAircraftAtPoint(pos);
            if (bubbleAc is not null)
            {
                _bubblePressCallsign = bubbleAc.Callsign;
                _bubblePressPos = pos;
            }
            else
            {
                EmptySpaceClicked?.Invoke();
            }
        }

        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (TryEndPushDrawGesture(e))
        {
            return;
        }

        // A right press that never became a drag is a click; a drag was a pan and owes no menu.
        if (e.InitialPressMouseButton == MouseButton.Right && _rightClick.Release() is { } rightClickPos)
        {
            HandleRightClick(rightClickPos);
        }

        if (_measureDragAnchor is { } measureAnchor && e.InitialPressMouseButton == MouseButton.Left)
        {
            Point measureReleasePos = e.GetPosition(this);
            _measureDragAnchor = null;

            double mdx = measureReleasePos.X - _measureDragStart.X;
            double mdy = measureReleasePos.Y - _measureDragStart.Y;
            if ((mdx * mdx) + (mdy * mdy) > ClickDragThresholdSq)
            {
                MeasureDragCompleted?.Invoke(measureAnchor, MeasureEndpointAt(measureReleasePos));
            }
            else
            {
                // Alt+click without dragging anchors the measurement and leaves the tool armed, so the
                // second endpoint can be picked with an ordinary click.
                MeasurePointPicked?.Invoke(measureAnchor);
            }

            e.Handled = true;
            return;
        }

        if (_isDraggingDataBlock)
        {
            _isDraggingDataBlock = false;
            _dragCallsign = null;
            e.Handled = true;
            return;
        }

        if (_bubblePressCallsign is not null && e.InitialPressMouseButton == MouseButton.Left)
        {
            Point releasePos = e.GetPosition(this);
            double dx = releasePos.X - _bubblePressPos.X;
            double dy = releasePos.Y - _bubblePressPos.Y;
            if (dx * dx + dy * dy <= BubbleClickMaxMovementSq)
            {
                DismissSpeechBubble(_bubblePressCallsign);
                e.Handled = true;
            }
            _bubblePressCallsign = null;
        }

        base.OnPointerReleased(e);
    }

    /// <summary>Returns true if a context menu target was hit.</summary>
    /// <summary>
    /// Resolves a right-click — one that stayed put rather than becoming a pan — to whatever it landed on.
    /// The single place every ground right-click menu is decided; called from
    /// <see cref="OnPointerReleased" />, never on press.
    /// </summary>
    private bool HandleRightClick(Point screenPos)
    {
        // The armed tool is the Ground view's to cancel only with no anchor or the anchor picked on Ground; with an anchor a
        // Scope window holds, the right-click is not the tool's and opens the menu.
        if (IsMeasuring && ((MeasureAnchor is not { } anchor) || anchor.BelongsTo(RblView.Ground, null)))
        {
            MeasureCancelled?.Invoke();
            return true;
        }

        if (IsDrawingRoute)
        {
            return HandleDrawRouteRightClick(screenPos);
        }

        // Two or more things under the pointer (a parked aircraft over its stand, overlapping aircraft) are offered in a
        // picker; one target or none falls through to the single-target chain below.
        IReadOnlyList<RightClickTarget> targets = FindRightClickTargets(screenPos);
        if (targets.Count >= 2)
        {
            _rightClickPicker.Open(this, screenPos, targets, target => RaiseRightClickTarget(target, screenPos));
            return true;
        }

        return TryRaiseHitRightClick(screenPos) || TryRaiseNearestNodeRightClick(screenPos) || TryRaiseMapRightClick(screenPos);
    }

    /// <summary>
    /// Raises <see cref="MapRightClicked"/> for a right-click on a runways-only layout that hit no aircraft: with no taxi
    /// graph there is no nearest node to fall back to, so the view answers with the map-level items alone. False otherwise.
    /// </summary>
    private bool TryRaiseMapRightClick(Point screenPos)
    {
        if (Layout is not { IsRunwaysOnly: true })
        {
            return false;
        }

        MapRightClicked?.Invoke(screenPos);
        return true;
    }

    /// <summary>A right-click while a route is being drawn: it reports push-route markers, or finishes the route at a node.</summary>
    private bool HandleDrawRouteRightClick(Point screenPos)
    {
        // A push route decides in the view model whether the click finishes the route or opens an earlier
        // point's push/pull menu, so it gets the markers under the pointer as well as the node.
        if (PushWaypointMarks is { } marks)
        {
            PushRouteRightClicked?.Invoke(PushMarkersAt(marks, screenPos), FindNodeAtPoint(screenPos)?.Id);
            return true;
        }

        // Right-click finishes the drawn route at the clicked node; anywhere else it does nothing,
        // so the gesture stays free for panning while the route is being laid out.
        GroundNodeDto? drawNode = FindNodeAtPoint(screenPos);
        if (drawNode is not null)
        {
            DrawNodeFinished?.Invoke(drawNode.Id, screenPos);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Raises the menu of the single datablock, aircraft, runway threshold, runway surface or node under the pointer;
    /// false when nothing is hit.
    /// </summary>
    private bool TryRaiseHitRightClick(Point screenPos)
    {
        AircraftModel? dataBlockAc = FindDataBlockAtPoint(screenPos);
        if (dataBlockAc is not null)
        {
            SurfaceDataBlock(dataBlockAc.Callsign);
            AircraftRightClicked?.Invoke(dataBlockAc.Callsign, screenPos);
            return true;
        }

        AircraftModel? ac = FindAircraftAtPoint(screenPos);
        if (ac is not null)
        {
            AircraftRightClicked?.Invoke(ac.Callsign, screenPos);
            return true;
        }

        if (TryRaiseThresholdRightClick(screenPos))
        {
            return true;
        }

        if (TryRaiseRunwaySurfaceClick(screenPos))
        {
            return true;
        }

        GroundNodeDto? node = FindNodeAtPoint(screenPos);
        if (node is not null)
        {
            NodeRightClicked?.Invoke(node.Id, screenPos);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Raises the menu of the runway threshold marker under the pointer — the one its "RWY 28L" hover label names — ahead
    /// of any taxi node or hold short of that runway within the node hit radius, so the click opens what the label says.
    /// It yields to a hold short of another runway (<see cref="YieldsToOtherRunwayHoldShort"/>) when the click is off the
    /// marker's runway, so that bar keeps its own menu. Mirrors the left-click menu, so the user gets the same Taxi/Takeoff
    /// options with either button. Needs a selection: the items it offers are taxi/takeoff clearances for the selected
    /// aircraft. Returns whether it raised the event.
    /// </summary>
    private bool TryRaiseThresholdRightClick(Point screenPos)
    {
        if (
            (SelectedAircraft is null)
            || (FindRunwayThresholdAtPoint(screenPos) is not { } hit)
            || YieldsToOtherRunwayHoldShort(screenPos, hit.RunwayEnd)
        )
        {
            return false;
        }

        RunwayThresholdRightClicked?.Invoke(hit.RunwayEnd, screenPos);
        return true;
    }

    /// <summary>
    /// Whether the <paramref name="runwayEnd"/> threshold click gives way to the <c>RunwayHoldShort</c> node within the node
    /// hit radius: that bar belongs to another runway (or names none) and the click is not on the threshold's own runway.
    /// </summary>
    private bool YieldsToOtherRunwayHoldShort(Point screenPos, string runwayEnd)
    {
        if (FindHoldShortNodeAtPoint(screenPos) is not { } holdShort)
        {
            return false;
        }

        if ((holdShort.RunwayId is { } holdShortRunway) && RunwayIdentifier.Parse(holdShortRunway).Contains(runwayEnd))
        {
            return false;
        }

        GroundRunwayDto? thresholdRunway = (Layout?.Runways ?? []).Find(r => RunwayIdentifier.Parse(r.Name).Contains(runwayEnd));
        return (thresholdRunway is null) || !FindRunwaysAtPoint(screenPos).Contains(thresholdRunway.Name);
    }

    /// <summary>Raises the menu of the nearest ground node; false with no layout.</summary>
    private bool TryRaiseNearestNodeRightClick(Point screenPos)
    {
        // Fallback: snap a right-click anywhere to the nearest ground node so the node menu is always
        // reachable, not only within the node hit radius. With an aircraft selected that menu carries the
        // taxi-route and "Warp here" items, letting the controller drop a stuck aircraft onto an open
        // stretch of runway/taxiway that has no graph node under the cursor; with nothing selected it
        // still carries the measuring-tool items. Safe to run unconditionally now that a right *drag*
        // pans instead of opening a menu.
        GroundNodeDto? nearest = FindNearestNode(screenPos);
        if (nearest is not null)
        {
            NodeRightClicked?.Invoke(nearest.Id, screenPos);
            return true;
        }

        return false;
    }

    /// <summary>True while a push route is being drawn: its markers are only published in push-draw mode.</summary>
    private bool IsDrawingPushRoute => IsDrawingRoute && (PushWaypointMarks is not null);

    /// <summary>
    /// Starts a drag of the push-route target marker under the pointer. The start (index 0) is not a target, and of
    /// several markers under the pointer the topmost — the highest index, drawn last — is the one dragged.
    /// </summary>
    /// <returns>True when a marker drag started.</returns>
    private bool TryBeginPushMarkerDrag(Point pos)
    {
        if (PushWaypointMarks is not { } marks)
        {
            return false;
        }

        int top = PushMarkersAt(marks, pos).DefaultIfEmpty(0).Max();
        if (top < 1)
        {
            return false;
        }

        _markerDragIndex = top;
        _markerDragStart = pos;
        _markerDragCursor = pos;
        return true;
    }

    /// <summary>
    /// Ends a Shift gesture or a push marker drag on the release of the button that started it: the gesture places its
    /// marked point, and a drag released past the click threshold moves its target there (a click on a marker changes
    /// nothing).
    /// </summary>
    /// <returns>True when the release ended one and is handled.</returns>
    private bool TryEndPushDrawGesture(PointerReleasedEventArgs e)
    {
        Point release = e.GetPosition(this);
        if ((_freePointPress is { } freePointPress) && (e.InitialPressMouseButton == _freePointButton))
        {
            _freePointPress = null;
            MarkDirty();
            PlaceFreePoint(freePointPress, release);
        }
        else if ((_markerDragIndex is { } index) && (e.InitialPressMouseButton == MouseButton.Left))
        {
            _markerDragIndex = null;
            MarkDirty();
            if (IsPastClickThreshold(_markerDragStart, release))
            {
                (double lat, double lon) = Viewport.ScreenToLatLon((float)release.X, (float)release.Y);
                PushMarkerDragged?.Invoke(index, new LatLon(lat, lon));
            }
        }
        else
        {
            return false;
        }

        e.Handled = true;
        return true;
    }

    /// <summary>
    /// Ends a Shift gesture: the marked point is where the press landed; a release past the click threshold also gives
    /// it a facing toward the release.
    /// </summary>
    private void PlaceFreePoint(Point press, Point release)
    {
        (double lat, double lon) = Viewport.ScreenToLatLon((float)press.X, (float)press.Y);
        LatLon? dragTo = null;
        if (IsPastClickThreshold(press, release))
        {
            (double toLat, double toLon) = Viewport.ScreenToLatLon((float)release.X, (float)release.Y);
            dragTo = new LatLon(toLat, toLon);
        }

        DrawFreePointPlaced?.Invoke(new LatLon(lat, lon), dragTo, _freePointButton == MouseButton.Right);
    }

    /// <summary>
    /// Shift+left on an aircraft's datablock or symbol toggles its datablock hidden or shown, as the Display menu's item
    /// does, and neither selects the aircraft nor drags the block. A hidden block's area still catches the press. Sits
    /// below the measure and push-route rungs, so push-route drawing keeps Shift+left for its marked points. With the
    /// action modifier also held (Ctrl, Cmd on macOS) the press is left to open the flight-plan editor.
    /// </summary>
    /// <returns>True when the press toggled a datablock and is handled.</returns>
    private bool TryToggleHiddenOnShiftClick(PointerPressedEventArgs e, Point pos, PointerPointProperties props)
    {
        bool shiftOnly = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && (!PlatformHelper.HasActionModifier(e.KeyModifiers));
        if ((!props.IsLeftButtonPressed) || (!shiftOnly))
        {
            return false;
        }

        if ((FindDataBlockAtPoint(pos) ?? FindAircraftAtPoint(pos)) is not { } ac)
        {
            return false;
        }

        ToggleHiddenDataBlock(ac.Callsign);
        e.Handled = true;
        return true;
    }

    /// <summary>
    /// The press gestures of push-route drawing, which win over whatever lies under the pointer, datablocks included, and
    /// never pan: Shift places a marked point, and a left press on a target's marker drags that marker. Not while
    /// measuring, where a right-click cancels the measurement.
    /// </summary>
    /// <returns>True when the press started a gesture and is handled.</returns>
    private bool TryBeginPushDrawGesture(PointerPressedEventArgs e, Point pos, PointerPointProperties props)
    {
        if (!IsDrawingPushRoute || IsMeasuring || !HasGroundGraph)
        {
            return false;
        }

        bool started = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            ? TryBeginFreePointGesture(pos, props)
            : (props.IsLeftButtonPressed && TryBeginPushMarkerDrag(pos));
        if (started)
        {
            e.Handled = true;
        }

        return started;
    }

    /// <summary>
    /// Shift+left or Shift+right places a marked point where the press lands, even over a node or a datablock: the
    /// release decides whether it was a click (no facing) or a drag (the facing).
    /// </summary>
    /// <returns>True when the press started the gesture.</returns>
    private bool TryBeginFreePointGesture(Point pos, PointerPointProperties props)
    {
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed)
        {
            return false;
        }

        _freePointPress = pos;
        _freePointCursor = pos;
        _freePointButton = props.IsRightButtonPressed ? MouseButton.Right : MouseButton.Left;
        return true;
    }

    /// <summary>
    /// A lost capture ends a Shift gesture or a push marker drag without placing or moving anything, so a later release
    /// cannot finish a stale one.
    /// </summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if ((_freePointPress is not null) || (_markerDragIndex is not null))
        {
            _freePointPress = null;
            _markerDragIndex = null;
            MarkDirty();
        }

        base.OnPointerCaptureLost(e);
    }

    /// <summary>The indices of every push-route marker within <see cref="PushMarkerHitRadiusPx"/> of the pointer, in order.</summary>
    private List<int> PushMarkersAt(IReadOnlyList<PushWaypointMark> marks, Point screenPos)
    {
        var hits = new List<int>();
        for (int i = 0; i < marks.Count; i++)
        {
            (float x, float y) = Viewport.LatLonToScreen(marks[i].Position.Lat, marks[i].Position.Lon);
            double dx = x - screenPos.X;
            double dy = y - screenPos.Y;
            if (((dx * dx) + (dy * dy)) <= (PushMarkerHitRadiusPx * PushMarkerHitRadiusPx))
            {
                hits.Add(i);
            }
        }

        return hits;
    }

    public GroundNodeDto? FindNodeAtPoint(Point screenPos)
    {
        GroundNodeDto? nearest = FindNearestNode(screenPos, out float dist);
        return dist <= NodeHitRadiusPx ? nearest : null;
    }

    /// <summary>The ground node closest to <paramref name="screenPos"/> regardless of distance, or null if no layout is loaded.</summary>
    public GroundNodeDto? FindNearestNode(Point screenPos) => FindNearestNode(screenPos, out _);

    /// <summary>
    /// The ground node of any type closest to <paramref name="screenPos"/> within <see cref="CtrlHoverNodeRadiusPx"/>,
    /// or null when none is that close or no layout is loaded. Backs the Ctrl+hover node marker.
    /// </summary>
    public GroundNodeDto? FindCtrlHoverNode(Point screenPos)
    {
        GroundNodeDto? nearest = FindNearestNode(screenPos, out float dist);
        return dist <= CtrlHoverNodeRadiusPx ? nearest : null;
    }

    /// <summary>
    /// The Ctrl+hover node marker the next frame draws, as its label and the node's screen position; null when Ctrl is not
    /// held over the canvas, the YAAT layout is hidden, or no node is within <see cref="CtrlHoverNodeRadiusPx"/> of the pointer.
    /// </summary>
    public (string Label, SKPoint NodePos)? ResolveCtrlNodeHover()
    {
        if (!_ctrlHeldAtPointer || !IsPointerOver || !ShowYaatLayout || FindCtrlHoverNode(_pointerPos) is not { } node)
        {
            return null;
        }

        (float nx, float ny) = Viewport.LatLonToScreen(node.Latitude, node.Longitude);
        return (FormatCtrlNodeLabel(node), new SKPoint(nx, ny));
    }

    /// <summary>
    /// The Ctrl+hover label for <paramref name="node"/>: <c>#&lt;id&gt; · &lt;Type&gt;</c>, plus <c> &lt;Name&gt;</c> when the node
    /// is named. The leading <c>#&lt;id&gt;</c> is the node-reference token a TAXI clearance accepts.
    /// </summary>
    public static string FormatCtrlNodeLabel(GroundNodeDto node) =>
        string.IsNullOrEmpty(node.Name) ? $"#{node.Id} · {node.Type}" : $"#{node.Id} · {node.Type} {node.Name}";

    /// <summary>
    /// True when the layout carries a taxi graph to interact with: loaded and not runways-only. A runways-only layout
    /// (<see cref="GroundLayoutDto.IsRunwaysOnly"/>) is display only, so every node, threshold and runway-surface hit and
    /// every route or push gesture is off while it is shown; aircraft hits and measuring stay.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Layout))]
    public bool HasGroundGraph => (Layout is not null) && !Layout.IsRunwaysOnly;

    private GroundNodeDto? FindNearestNode(Point screenPos, out float distance)
    {
        distance = float.MaxValue;
        if (!HasGroundGraph)
        {
            return null;
        }

        GroundNodeDto? closest = null;
        foreach (GroundNodeDto node in Layout.Nodes)
        {
            (float sx, float sy) = Viewport.LatLonToScreen(node.Latitude, node.Longitude);
            float dx = (float)screenPos.X - sx;
            float dy = (float)screenPos.Y - sy;
            float dist = MathF.Sqrt(dx * dx + dy * dy);

            if (dist < distance)
            {
                distance = dist;
                closest = node;
            }
        }

        return closest;
    }

    /// <summary>
    /// Hit-tests the runway-threshold markers (one per runway end). Returns the
    /// closest threshold within hit radius, with its end designator
    /// (e.g. <c>"28L"</c>) and the lat/lon of the threshold point.
    /// The radius is slightly tighter than <see cref="FindNodeAtPoint"/>'s; a right-click
    /// that hits a marker still outranks nodes within the node radius, except another
    /// runway's hold short off the marker's runway (<see cref="TryRaiseThresholdRightClick"/>).
    /// The markers draw only while the YAAT layout is shown (<see cref="ShowYaatLayout"/>), so with it hidden this always
    /// returns null: no click or hover cursor ever targets a marker that is not on screen. Every caller still checks the
    /// selected aircraft, which the markers also need.
    /// </summary>
    public (string RunwayEnd, LatLon Position)? FindRunwayThresholdAtPoint(Point screenPos)
    {
        if ((!ShowYaatLayout) || (!HasGroundGraph) || (Layout.Runways is not { } runways))
        {
            return null;
        }

        const float hitRadius = 18f;
        (string RunwayEnd, LatLon Position)? best = null;
        float bestDist = hitRadius;

        foreach (GroundRunwayDto rwy in runways)
        {
            if (rwy.Coordinates.Count < 2)
            {
                continue;
            }

            var ids = RunwayIdentifier.Parse(rwy.Name);
            (string End, double Lat, double Lon)[] thresholds =
            [
                (ids.End1, rwy.Coordinates[0][0], rwy.Coordinates[0][1]),
                (ids.End2, rwy.Coordinates[^1][0], rwy.Coordinates[^1][1]),
            ];

            foreach ((string? end, double lat, double lon) in thresholds)
            {
                (float sx, float sy) = Viewport.LatLonToScreen(lat, lon);
                float dx = (float)screenPos.X - sx;
                float dy = (float)screenPos.Y - sy;
                float dist = MathF.Sqrt(dx * dx + dy * dy);

                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = (end, new LatLon(lat, lon));
                }
            }
        }

        return best;
    }

    /// <summary>
    /// Resolves a right-click on a runway surface while the selected aircraft can be given a taxi route: a
    /// <c>RunwayHoldShort</c> node within the node hit radius opens that node's menu, even over a nearer node; anywhere
    /// else on the surface raises
    /// <see cref="RunwaySurfaceRightClicked"/>. A runway-centerline node counts as a surface click even off the painted
    /// rectangle — zoomed out the runway is narrower than the node hit radius, so <see cref="RunwaysAtCenterlineNode"/>
    /// stands in for <see cref="FindRunwaysAtPoint"/> there, while the runways are drawn at all. Returns whether it
    /// raised an event.
    /// </summary>
    private bool TryRaiseRunwaySurfaceClick(Point screenPos)
    {
        if (!AircraftCommandApplicability.CanDrawTaxiRoute(SelectedAircraft))
        {
            return false;
        }

        IReadOnlyList<string> runways = FindRunwaysAtPoint(screenPos);
        if ((runways.Count == 0) && (ShowYaatLayout || ShowVideoMapOverlay) && (FindNodeAtPoint(screenPos) is { } node))
        {
            runways = RunwaysAtCenterlineNode(node);
        }

        if (runways.Count == 0)
        {
            return false;
        }

        if (FindHoldShortNodeAtPoint(screenPos) is { } holdShort)
        {
            NodeRightClicked?.Invoke(holdShort.Id, screenPos);
            return true;
        }

        RunwaySurfaceRightClicked?.Invoke(runways, screenPos);
        return true;
    }

    /// <summary>
    /// The runways whose centerline passes through <paramref name="node"/>: each of the layout's
    /// <see cref="GroundEdgeDto.IsRunwayCenterline"/> edges at the node, mapped to the runway that name designates.
    /// Distinct, in edge order; an edge whose runway has no <see cref="GroundRunwayDto"/> is skipped.
    /// </summary>
    private List<string> RunwaysAtCenterlineNode(GroundNodeDto node)
    {
        var runways = new List<string>();
        if (Layout is not { } layout)
        {
            return runways;
        }

        foreach (GroundEdgeDto edge in layout.Edges)
        {
            bool atNode = (edge.FromNodeId == node.Id) || (edge.ToNodeId == node.Id);
            if (!atNode || !edge.IsRunwayCenterline)
            {
                continue;
            }

            var edgeRunway = RunwayIdentifier.Parse(edge.TaxiwayName[3..]);
            GroundRunwayDto? runway = (layout.Runways ?? []).Find(r => RunwayIdentifier.Parse(r.Name) == edgeRunway);
            if ((runway is not null) && !runways.Contains(runway.Name))
            {
                runways.Add(runway.Name);
            }
        }

        return runways;
    }

    /// <summary>The <c>RunwayHoldShort</c> node nearest <paramref name="screenPos"/> within the node hit radius, or null.</summary>
    private GroundNodeDto? FindHoldShortNodeAtPoint(Point screenPos)
    {
        if (!HasGroundGraph)
        {
            return null;
        }

        GroundNodeDto? nearest = null;
        float nearestDist = NodeHitRadiusPx;
        foreach (GroundNodeDto node in Layout.Nodes)
        {
            if (node.Type != "RunwayHoldShort")
            {
                continue;
            }

            (float sx, float sy) = Viewport.LatLonToScreen(node.Latitude, node.Longitude);
            float dx = (float)screenPos.X - sx;
            float dy = (float)screenPos.Y - sy;
            float dist = MathF.Sqrt((dx * dx) + (dy * dy));
            if (dist <= nearestDist)
            {
                nearestDist = dist;
                nearest = node;
            }
        }

        return nearest;
    }

    /// <summary>
    /// The runways whose painted rectangle — the centerline between the two thresholds, half the runway's width either
    /// side, as <see cref="GroundRenderer"/> draws it — contains <paramref name="screenPos"/>, nearest centerline first.
    /// Empty when no layout or runway is loaded, runways are not drawn (neither the YAAT layout nor the video map is
    /// shown), or the point is on none.
    /// </summary>
    public IReadOnlyList<string> FindRunwaysAtPoint(Point screenPos)
    {
        if ((!HasGroundGraph) || (Layout.Runways is not { } runways) || (!ShowYaatLayout && !ShowVideoMapOverlay))
        {
            return [];
        }

        var hits = new List<(string Name, double CenterlineDistancePx)>();
        foreach (GroundRunwayDto rwy in runways)
        {
            if ((RunwayScreenCorners(rwy) is { } corners) && IsInsideConvexQuad(corners, screenPos))
            {
                Point firstEnd = Midpoint(corners[0], corners[1]);
                Point lastEnd = Midpoint(corners[2], corners[3]);
                hits.Add((rwy.Name, DistanceToSegment(screenPos, firstEnd, lastEnd)));
            }
        }

        return [.. hits.OrderBy(h => h.CenterlineDistancePx).Select(h => h.Name)];
    }

    /// <summary><see cref="RunwayRectangle.ScreenCorners"/> under this canvas's viewport, as Avalonia points.</summary>
    private Point[]? RunwayScreenCorners(GroundRunwayDto rwy) =>
        RunwayRectangle.ScreenCorners(rwy, Viewport) is { } corners ? [.. corners.Select(c => new Point(c.X, c.Y))] : null;

    /// <summary>Whether <paramref name="p"/> lies inside or on the convex quadrilateral <paramref name="corners"/> (either winding).</summary>
    private static bool IsInsideConvexQuad(Point[] corners, Point p)
    {
        bool anyPositive = false;
        bool anyNegative = false;
        for (int i = 0; i < corners.Length; i++)
        {
            Point a = corners[i];
            Point b = corners[(i + 1) % corners.Length];
            double cross = ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));
            anyPositive |= cross > 0;
            anyNegative |= cross < 0;
        }

        return !(anyPositive && anyNegative);
    }

    private static Point Midpoint(Point a, Point b) => new((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);

    /// <summary>The distance in pixels from <paramref name="p"/> to the segment <paramref name="a"/>–<paramref name="b"/>.</summary>
    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lengthSq = (dx * dx) + (dy * dy);
        double t = (lengthSq > 0) ? Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lengthSq, 0, 1) : 0;
        double fx = a.X + (t * dx) - p.X;
        double fy = a.Y + (t * dy) - p.Y;
        return Math.Sqrt((fx * fx) + (fy * fy));
    }

    /// <summary>The aircraft whose datablock is drawn on top at <paramref name="screenPos"/>, or null when none contains it.</summary>
    public AircraftModel? FindDataBlockAtPoint(Point screenPos)
    {
        if (Aircraft is null)
        {
            return null;
        }

        // The z-order list is drawn first to last, so the last hit is the block on top.
        AircraftModel? best = null;
        foreach (AircraftModel ac in SortByZOrder(VisibleAircraft(), State.DataBlockZOrder))
        {
            if (DataBlockContains(ac, screenPos))
            {
                best = ac;
            }
        }

        return best;
    }

    /// <summary>Every aircraft whose datablock contains <paramref name="screenPos"/>, topmost (last-drawn) first.</summary>
    private List<AircraftModel> DataBlocksAtPoint(Point screenPos)
    {
        var hits = new List<AircraftModel>();
        if (Aircraft is null)
        {
            return hits;
        }

        foreach (AircraftModel ac in SortByZOrder(VisibleAircraft(), State.DataBlockZOrder))
        {
            if (DataBlockContains(ac, screenPos))
            {
                hits.Add(ac);
            }
        }

        hits.Reverse();
        return hits;
    }

    private bool DataBlockContains(AircraftModel ac, Point screenPos) =>
        DataBlockRect(ac, includeNudge: true).Contains((float)screenPos.X, (float)screenPos.Y);

    /// <summary>The datablock's hit-test rect where it is drawn, measurement-readout nudge included.</summary>
    internal SKRect DataBlockRect(AircraftModel ac) => DataBlockRect(ac, includeNudge: true);

    private SKRect DataBlockRect(AircraftModel ac, bool includeNudge)
    {
        (float sx, float sy) = Viewport.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);
        SKPoint offset = ResolvedDataBlockOffset(ac.Callsign, includeNudge);

        // Match the draw path's airborne flag (GroundRenderer.DrawOneDataBlock) so an airborne
        // aircraft's altitude line is included in the hit rect — otherwise its block is one line
        // shorter than drawn and clicks near the bottom miss.
        return DataBlockLayout.Compute(ac, sx, sy, offset, HitTestStyle, isAirborne: !ac.IsOnGround, _gateStands).Rect;
    }

    /// <summary>
    /// The offset the callsign's datablock is currently drawn at: manual drag > deconfliction (plus any
    /// measurement-readout nudge) > default. Shared by hit-testing and the drag-start seed so grabbing a
    /// deconflicted block never jumps it back to the default slot on the first move.
    /// </summary>
    public SKPoint ResolvedDataBlockOffset(string callsign) => ResolvedDataBlockOffset(callsign, includeNudge: true);

    private SKPoint ResolvedDataBlockOffset(string callsign, bool includeNudge)
    {
        if (State.ManualOffsets.TryGetValue(callsign, out SKPoint manual))
        {
            return manual;
        }

        SKPoint? deconflict = includeNudge ? DeconflictOffsetFor(callsign) : BaseDeconflictOffsetFor(callsign);
        return deconflict ?? DataBlockLayout.DefaultOffset;
    }

    /// <summary>The deconfliction-resolved offset for a callsign, or null when deconfliction is off or absent.</summary>
    private SKPoint? BaseDeconflictOffsetFor(string callsign) =>
        DeconflictMode != DatablockDeconflictMode.Off && _resolvedDeconflictOffsets.TryGetValue(callsign, out SKPoint off) ? off : null;

    /// <summary>
    /// The offset the deconfliction layer gives a block, plus its measurement-readout nudge when it has one: with a
    /// nudge and no deconfliction offset (mode Off), the default offset plus the nudge. Null when neither applies.
    /// A manual offset still wins over this in <see cref="ResolvedDataBlockOffset"/>; manual blocks are never nudged.
    /// </summary>
    private SKPoint? DeconflictOffsetFor(string callsign)
    {
        SKPoint? deconflict = BaseDeconflictOffsetFor(callsign);
        if (!_rblNudgeOffsets.TryGetValue(callsign, out RblNudge nudge))
        {
            return deconflict;
        }

        SKPoint from = deconflict ?? DataBlockLayout.DefaultOffset;
        return new SKPoint(from.X + nudge.Delta.X, from.Y + nudge.Delta.Y);
    }

    /// <summary>
    /// Runs the deconfliction pass for the current frame and returns an immutable copy for the snapshot.
    /// Updates <see cref="_resolvedDeconflictOffsets"/> in place so the next frame and the UI-thread
    /// hit-test path read the same result. A no-op (empty) when the mode is Off.
    /// </summary>
    private IReadOnlyDictionary<string, SKPoint> RunDeconfliction(IReadOnlyList<AircraftModel> sorted)
    {
        if (DeconflictMode == DatablockDeconflictMode.Off || Viewport.PixelWidth < 1 || Viewport.PixelHeight < 1)
        {
            _resolvedDeconflictOffsets.Clear();
            return EmptyOffsets;
        }

        List<DatablockDeconfliction.Item> items = BuildDeconflictItems(sorted);
        var bounds = new SKRect(0, 0, Viewport.PixelWidth, Viewport.PixelHeight);
        DatablockDeconfliction.Resolve(
            DeconflictMode,
            items,
            DatablockDeconfliction.Options.Default(bounds),
            _resolvedDeconflictOffsets,
            _deconflictScratch
        );

        _resolvedDeconflictOffsets.Clear();
        foreach (KeyValuePair<string, SKPoint> kvp in _deconflictScratch)
        {
            _resolvedDeconflictOffsets[kvp.Key] = kvp.Value;
        }

        return new Dictionary<string, SKPoint>(_resolvedDeconflictOffsets);
    }

    private List<DatablockDeconfliction.Item> BuildDeconflictItems(IReadOnlyList<AircraftModel> sorted)
    {
        var items = new List<DatablockDeconfliction.Item>(sorted.Count);
        foreach (AircraftModel ac in sorted)
        {
            (float sx, float sy) = Viewport.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);
            bool hasManual = State.ManualOffsets.TryGetValue(ac.Callsign, out SKPoint manualOffset);
            SKRect rectAtOrigin = DataBlockLayout.Compute(ac, 0, 0, SKPoint.Empty, HitTestStyle, isAirborne: !ac.IsOnGround, _gateStands).Rect;
            items.Add(
                new DatablockDeconfliction.Item
                {
                    Callsign = ac.Callsign,
                    Anchor = new SKPoint(sx, sy),
                    RectAtOrigin = rectAtOrigin,
                    PreferredOffset = hasManual ? manualOffset : DataBlockLayout.DefaultOffset,
                    IsPinned = hasManual,
                    IsPriority = ReferenceEquals(ac, SelectedAircraft),
                    SymbolPad = DatablockDeconfliction.DefaultSymbolPad,
                }
            );
        }

        return items;
    }

    /// <summary>
    /// Clears any manual drag offset for the callsign so its datablock returns to the default placement
    /// (or rejoins automatic deconfliction when a mode is active). Backs the ground "Reset datablock
    /// position" context-menu item.
    /// </summary>
    public void ResetDataBlockOffset(string callsign)
    {
        if (State.ManualOffsets.Remove(callsign))
        {
            MarkDirty();
        }
    }

    /// <summary>Returns true if the callsign's datablock has been manually dragged to a custom position.</summary>
    public bool HasManualDataBlockOffset(string callsign) => State.ManualOffsets.ContainsKey(callsign);

    /// <summary>The aircraft whose symbol is nearest <paramref name="screenPos"/> within <see cref="AircraftHitRadiusPx"/>, or null.</summary>
    public AircraftModel? FindAircraftAtPoint(Point screenPos)
    {
        if (Aircraft is null)
        {
            return null;
        }

        AircraftModel? closest = null;
        float closestDist = AircraftHitRadiusPx;
        foreach (AircraftModel ac in VisibleAircraft())
        {
            float dist = ScreenDistance(screenPos, ac.Position.Lat, ac.Position.Lon);
            if (dist < closestDist)
            {
                closestDist = dist;
                closest = ac;
            }
        }

        return closest;
    }

    /// <summary>Every aircraft whose symbol is within <see cref="AircraftHitRadiusPx"/> of <paramref name="screenPos"/>, nearest first.</summary>
    private List<AircraftModel> AircraftNearPoint(Point screenPos)
    {
        if (Aircraft is null)
        {
            return [];
        }

        var hits = new List<(AircraftModel Aircraft, float Distance)>();
        foreach (AircraftModel ac in VisibleAircraft())
        {
            float dist = ScreenDistance(screenPos, ac.Position.Lat, ac.Position.Lon);
            if (dist < AircraftHitRadiusPx)
            {
                hits.Add((ac, dist));
            }
        }

        // OrderBy is stable, so of two equally near aircraft the earlier in the list stays first.
        return [.. hits.OrderBy(h => h.Distance).Select(h => h.Aircraft)];
    }

    /// <summary>
    /// Every parking, spot and helipad node within <see cref="StandHitRadiusPx"/> of <paramref name="screenPos"/>, nearest
    /// first, except the stand <paramref name="selected"/> occupies (one within <see cref="AircraftHitRadiusPx"/> of its
    /// symbol): right-clicking the selected aircraft at its own gate opens its menu, not a picker.
    /// </summary>
    private List<GroundNodeDto> StandsNearPoint(Point screenPos, AircraftModel selected)
    {
        if (!HasGroundGraph)
        {
            return [];
        }

        var hits = new List<(GroundNodeDto Node, float Distance)>();
        foreach (GroundNodeDto node in Layout.Nodes)
        {
            if (node.Type is not ("Parking" or "Spot" or "Helipad"))
            {
                continue;
            }

            float dist = ScreenDistance(screenPos, node.Latitude, node.Longitude);
            if ((dist <= StandHitRadiusPx) && !IsSelectedOwnStand(selected, node))
            {
                hits.Add((node, dist));
            }
        }

        return [.. hits.OrderBy(h => h.Distance).Select(h => h.Node)];
    }

    /// <summary>
    /// Whether <paramref name="node"/> is the stand <paramref name="selected"/> occupies: within <see cref="AircraftHitRadiusPx"/>
    /// of its symbol.
    /// </summary>
    private bool IsSelectedOwnStand(AircraftModel selected, GroundNodeDto node)
    {
        (float selX, float selY) = Viewport.LatLonToScreen(selected.Position.Lat, selected.Position.Lon);
        return ScreenDistance(new Point(selX, selY), node.Latitude, node.Longitude) < AircraftHitRadiusPx;
    }

    private float ScreenDistance(Point screenPos, double lat, double lon)
    {
        (float sx, float sy) = Viewport.LatLonToScreen(lat, lon);
        float dx = (float)screenPos.X - sx;
        float dy = (float)screenPos.Y - sy;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    /// <summary>
    /// Every target a right-click at <paramref name="screenPos"/> lands on, in the order the picker lists them: aircraft
    /// whose datablock contains the point (topmost first), then aircraft whose symbol is within <see cref="AircraftHitRadiusPx"/>
    /// (nearest first), then — only with an aircraft selected, the only time a stand's menu offers more than measuring —
    /// parking, spot and helipad nodes within <see cref="StandHitRadiusPx"/> (nearest first). An aircraft hit both ways is
    /// listed once, as its datablock hit. The target the hover label names (<see cref="HoveredRightClickTarget"/>) is then
    /// made option 1, inserted when it is a stand beyond <see cref="StandHitRadiusPx"/> and something else was hit; the
    /// others keep their order.
    /// </summary>
    public IReadOnlyList<RightClickTarget> FindRightClickTargets(Point screenPos)
    {
        var targets = new List<RightClickTarget>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftModel ac in DataBlocksAtPoint(screenPos))
        {
            if (listed.Add(ac.Callsign))
            {
                targets.Add(RightClickTarget.ForAircraft(ac.Callsign, ac.AircraftType, viaDataBlock: true));
            }
        }

        foreach (AircraftModel ac in AircraftNearPoint(screenPos))
        {
            if (listed.Add(ac.Callsign))
            {
                targets.Add(RightClickTarget.ForAircraft(ac.Callsign, ac.AircraftType, viaDataBlock: false));
            }
        }

        if (SelectedAircraft is { } selected)
        {
            targets.AddRange(StandsNearPoint(screenPos, selected).Select(RightClickTarget.ForNode));
        }

        // Alone, a hovered stand beyond the stand radius is no picker entry: with no picker the click goes to the
        // single-target chain, which opens the menu of whatever it resolves there.
        return (targets.Count == 0) ? targets : RightClickTargetOrder.HoveredFirst(targets, HoveredRightClickTarget(screenPos));
    }

    /// <summary>
    /// The target the hover label names at <paramref name="screenPos"/>, computed at that point: the aircraft whose
    /// datablock is under it; else, with an aircraft selected, the stand (parking, spot or helipad) that
    /// <see cref="FindNodeAtPoint"/> returns, unless it is the stand the selected aircraft occupies. Null otherwise.
    /// </summary>
    private RightClickTarget? HoveredRightClickTarget(Point screenPos)
    {
        if (FindDataBlockAtPoint(screenPos) is { } dataBlockAc)
        {
            return RightClickTarget.ForAircraft(dataBlockAc.Callsign, dataBlockAc.AircraftType, viaDataBlock: true);
        }

        if ((SelectedAircraft is not { } selected) || (FindNodeAtPoint(screenPos) is not { Type: "Parking" or "Spot" or "Helipad" } stand))
        {
            return null;
        }

        return IsSelectedOwnStand(selected, stand) ? null : RightClickTarget.ForNode(stand);
    }

    /// <summary>The right-click target picker while it is open, or null.</summary>
    public ContextMenu? ActiveRightClickPicker => _rightClickPicker.Menu;

    /// <summary>Raises the right-click event of a target chosen in the picker, at the original click position.</summary>
    private void RaiseRightClickTarget(RightClickTarget target, Point screenPos)
    {
        if (target.Callsign is { } callsign)
        {
            if (target.ViaDataBlock)
            {
                SurfaceDataBlock(callsign);
            }

            AircraftRightClicked?.Invoke(callsign, screenPos);
        }
        else if (target.NodeId is { } nodeId)
        {
            NodeRightClicked?.Invoke(nodeId, screenPos);
        }
    }

    private void UpdateHoveredNode(Point screenPos)
    {
        GroundNodeDto? node = FindNodeAtPoint(screenPos);
        int? newId = node?.Id;
        if (newId != _hoveredNodeId)
        {
            _hoveredNodeId = newId;
            MarkDirty();

            if (IsDrawingRoute)
            {
                DrawNodeHovered?.Invoke(newId);
            }
        }

        // Runway thresholds and runway hold-shorts are clickable destinations
        // when an aircraft is selected — surface a Hand cursor so the user
        // sees they're click targets without needing to read the menu first.
        string? runwayEnd = SelectedAircraft is not null ? FindRunwayThresholdAtPoint(screenPos)?.RunwayEnd : null;
        if (runwayEnd != _hoveredRunwayEnd)
        {
            _hoveredRunwayEnd = runwayEnd;
            MarkDirty();
        }

        UpdateCursor(node);
    }

    private void UpdateCursor(GroundNodeDto? hoveredNode)
    {
        if (IsDrawingRoute)
        {
            return;
        }

        bool isClickableTaxiTarget =
            SelectedAircraft is not null
            && (
                _hoveredRunwayEnd is not null
                || (hoveredNode is not null && hoveredNode.Type is "RunwayHoldShort" or "Parking" or "Helipad" or "Spot")
            );

        Cursor desired = isClickableTaxiTarget ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        if (Cursor != desired)
        {
            Cursor = desired;
        }
    }

    private void ApplyViewToViewport()
    {
        Viewport.CenterLat = ViewCenterLat;
        Viewport.CenterLon = ViewCenterLon;
        Viewport.Zoom = ViewZoom;
        Viewport.RotationDeg = ViewRotation;
        _initialFitDone = true;
        InvalidateVisual();
    }

    public void ResetView()
    {
        _initialFitDone = false;
        FitToLayout();
    }

    public void ResetViewIncludingRotation()
    {
        _initialFitDone = false;
        Viewport.RotationDeg = 0;
        FitToLayout();
    }

    private void TryInitialView()
    {
        if (_initialFitDone)
        {
            return;
        }

        if (!HasFitPoints)
        {
            return;
        }

        if (Viewport.PixelWidth < 1 || Viewport.PixelHeight < 1)
        {
            return;
        }

        if (HasSavedView)
        {
            ApplyViewToViewport();
        }
        else
        {
            FitToLayout();
        }
    }

    /// <summary>Whether the layout has anything to fit the view to (<see cref="FitPoints"/>).</summary>
    private bool HasFitPoints =>
        (Layout is not null) && (Layout.IsRunwaysOnly ? ((Layout.Runways?.Any(r => r.Coordinates.Count > 0)) == true) : (Layout.Nodes.Count > 0));

    /// <summary>The points the view fits: a runways-only layout's runway coordinates, otherwise the layout's nodes.</summary>
    private IEnumerable<(double Lat, double Lon)> FitPoints()
    {
        if (Layout is null)
        {
            return [];
        }

        return Layout.IsRunwaysOnly
            ? (Layout.Runways ?? []).SelectMany(r => r.Coordinates).Select(c => (c[0], c[1]))
            : Layout.Nodes.Select(n => (n.Latitude, n.Longitude));
    }

    private void FitToLayout()
    {
        if (_initialFitDone || !HasFitPoints)
        {
            return;
        }

        if (Viewport.PixelWidth < 1 || Viewport.PixelHeight < 1)
        {
            return;
        }

        double minLat = double.MaxValue,
            maxLat = double.MinValue;
        double minLon = double.MaxValue,
            maxLon = double.MinValue;

        foreach ((double lat, double lon) in FitPoints())
        {
            minLat = Math.Min(minLat, lat);
            maxLat = Math.Max(maxLat, lat);
            minLon = Math.Min(minLon, lon);
            maxLon = Math.Max(maxLon, lon);
        }

        double savedRotation = Viewport.RotationDeg;
        Viewport.FitBounds(minLat, maxLat, minLon, maxLon);
        Viewport.RotationDeg = savedRotation;
        _initialFitDone = true;
        OnViewportChanged();
    }

    protected override void OnViewportChanged()
    {
        // Before the viewport has been initialised (by FitToLayout or ApplyViewToViewport),
        // its CenterLat/Lon/Zoom are still defaults (0,0,1.0). Syncing those back to the
        // bound styled properties would clobber the saved-view values that the viewmodel
        // already pushed in but the canvas hasn't applied yet.
        if (!_initialFitDone)
        {
            return;
        }

        _suppressViewSync = true;
        ViewCenterLat = Viewport.CenterLat;
        ViewCenterLon = Viewport.CenterLon;
        ViewZoom = Viewport.Zoom;
        ViewRotation = Viewport.RotationDeg;
        _suppressViewSync = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (IsPanZoomEnabled && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            double delta = (e.Delta.Y > 0 ? 1.0 : -1.0) * ScrollSensitivity;
            Viewport.RotationDeg = (Viewport.RotationDeg + delta) % 360.0;
            OnViewportChanged();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        base.OnPointerWheelChanged(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_initialFitDone)
        {
            TryInitialView();
        }
    }

    public void Dispose()
    {
        _rightClickPicker.Close();
        _replayBubbles?.Changed -= MarkDirty;
        _replayBubbles = null;
        _renderer.Dispose();
        _hitTestPaint.Dispose();
        _hitTestFont.Dispose();
        _rblMeasureFont.Dispose();
    }
}
