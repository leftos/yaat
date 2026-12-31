using System.Collections.Frozen;
using Avalonia;
using SkiaSharp;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Data.Faa;

namespace Yaat.Client.Views.Ground;

/// <summary>
/// The stands of the layout the Ground View shows: its parking and helipad node names (case-insensitive) and its airport. A bare
/// <c>/V/ C3</c> remark shows a gate line only for an arrival to <see cref="AirportId"/> when <see cref="Names"/> has C3.
/// </summary>
internal sealed record GateStands(IReadOnlySet<string> Names, string AirportId)
{
    /// <summary>The stands of <paramref name="layout"/>, or null with no layout.</summary>
    public static GateStands? From(GroundLayoutDto? layout)
    {
        if (layout is null)
        {
            return null;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GroundNodeDto node in layout.Nodes)
        {
            if ((node.Type is "Parking" or "Helipad") && (node.Name is { Length: > 0 } name))
            {
                names.Add(name);
            }
        }

        return new GateStands(names, layout.AirportId);
    }
}

/// <summary>
/// Computed datablock geometry. Shared by renderer (draw) and canvas (hit-test).
/// </summary>
internal readonly struct DataBlockLayout
{
    private const float Pad = 3f;

    public readonly SKRect Rect;
    public readonly float TextX;
    public readonly float TextY;
    public readonly float LineHeight;
    public readonly string Line1;
    public readonly string Line2;

    /// <summary>
    /// Flight-plan gate line <c>"GATE {stand}"</c> from the remarks, drawn directly after line 2 and before the
    /// altitude line. Empty when the remarks name no stand or the aircraft is parked at it.
    /// </summary>
    public readonly string GateLine;

    public readonly string Line3;

    /// <summary>
    /// Beacon-code mismatch line <c>"{reported} {assigned}"</c>, drawn right under the altitude line
    /// (or line 2 on the ground) and before the hold/SqStby status line — the same indication the radar
    /// datablock gives. Empty when no mismatch applies.
    /// </summary>
    public readonly string SquawkLine;
    public readonly string Line4;

    /// <summary>Instructor note line (amber), drawn at the bottom of the block. Empty when no note.</summary>
    public readonly string Line5;

    /// <summary>Total drawn lines, including the squawk-mismatch and note lines.</summary>
    public readonly int LineCount;

    private DataBlockLayout(
        SKRect rect,
        float textX,
        float textY,
        float lineHeight,
        string line1,
        string line2,
        string gateLine,
        string line3,
        string squawkLine,
        string line4,
        string line5,
        int lineCount
    )
    {
        Rect = rect;
        TextX = textX;
        TextY = textY;
        LineHeight = lineHeight;
        Line1 = line1;
        Line2 = line2;
        GateLine = gateLine;
        Line3 = line3;
        SquawkLine = squawkLine;
        Line4 = line4;
        Line5 = line5;
        LineCount = lineCount;
    }

    /// <summary>
    /// The block's geometry and lines. <paramref name="gateStands"/> are the displayed layout's stands, which decide whether a bare
    /// <c>/V/ C3</c> remark shows a gate line (<see cref="AircraftModel.GateLineFor"/>); every caller passes the same set, so draw
    /// and hit-test size the block alike.
    /// </summary>
    public static DataBlockLayout Compute(
        AircraftModel ac,
        float screenX,
        float screenY,
        SKPoint offset,
        TextStyle style,
        bool isAirborne,
        GateStands? gateStands
    )
    {
        float blockX = screenX + offset.X;
        float blockY = screenY + offset.Y;

        // Suffix '*' marks aircraft pre-armed for auto-delete on hold-short (ONHS DEL).
        string line1 = ac.AutoDeletePending ? $"{ac.Callsign}*" : ac.Callsign;
        // Departure-queue ordinal: "28R #2" behind the callsign shows which runway a departure is waiting
        // on and its place in line, so a clump stacked at a hold short is legible when zoomed out. An
        // intersection departure names its entry taxiway too ("28R@E #2"); a full-length one does not.
        // 0 = not in a countable line (not near a runway), so no suffix. The runway is blank only defensively.
        if (ac.RunwayQueuePosition > 0)
        {
            string runway = string.IsNullOrEmpty(ac.RunwayQueueIntersection)
                ? ac.RunwayQueueRunway
                : $"{ac.RunwayQueueRunway}@{ac.RunwayQueueIntersection}";
            line1 = string.IsNullOrEmpty(runway) ? $"{line1} #{ac.RunwayQueuePosition}" : $"{line1} {runway} #{ac.RunwayQueuePosition}";
        }
        // ASDE-style surface fix (exit fix or destination per the airport's facility config), resolved
        // server-side and already normalized — used verbatim, no K-strip. Falls back to the destination
        // when no rule/config applies, so it is blank only for a VFR cold-call with no destination.
        string fix = ac.AsdexFix;
        // CWT category prepended to the physical type as "cwt/type" (e.g. "E/B738"), mirroring the
        // radar STARS datablock. Ground stays on the physical AircraftType (tower-cab "out the window"
        // surface), unlike the radar surfaces which use DisplayAircraftType.
        string cwt = !string.IsNullOrEmpty(ac.CwtCode) ? ac.CwtCode : "";
        string cwtType = DatablockText.FormatCwtType(cwt, ac.AircraftType);
        string line2 = string.IsNullOrEmpty(fix) ? cwtType : (cwtType.Length > 0 ? $"{cwtType} {fix}" : fix);
        // Flight-plan gate from the remarks, its own line directly under the type/fix line.
        string gateLine = ac.GateLineFor(gateStands?.Names, gateStands?.AirportId);
        string line3 = isAirborne ? $"{(int)(ac.Altitude / 100):D3}" : "";
        // Beacon-code mismatch: reported code + assigned code on their own line, sharing the Scope's
        // gate (discrete code assigned, codes differ, Mode C, no emergency code, no SQVFR latch) so a
        // departure still on 1200 after being assigned a code is visible before it ever hits the radar.
        // The renderer dim-pulses the assigned code; the condition itself does not flash, so the
        // reserved width/height stay stable while active. Mutually exclusive with SqStby by construction
        // (the gate returns false on Standby); it coexists with a hold/yield status on line4.
        string squawkLine = AircraftCommandApplicability.TryGetSquawkMismatch(ac, out string reportedCode, out string assignedCode)
            ? $"{reportedCode} {assignedCode}"
            : "";
        // Ground hold / auto-yield takes precedence on line4 over the SqStby transponder hint —
        // a HOLDPOSITION, GIVEWAY, or auto-detected yield is operationally more important than a
        // stale transponder indication. HoldStatusDisplay is non-empty exactly when one applies;
        // otherwise line4 reverts to SqStby.
        string line4 = !string.IsNullOrEmpty(ac.HoldStatusDisplay) ? ac.HoldStatusDisplay : (ac.TransponderMode == "Standby" ? "SqStby" : "");
        // Instructor note — always-on amber line at the bottom of the block when set.
        string line5 = ac.HasNote ? ac.Note : "";

        (float textW, int lineCount) = MeasureBlock(style, line1, line2, [gateLine, line3, squawkLine, line4, line5]);
        float lineH = style.LineHeight;

        var rect = new SKRect(blockX - Pad, blockY - style.Size - Pad, blockX + textW + Pad, blockY + (lineCount - 1) * lineH + Pad);

        return new DataBlockLayout(rect, blockX, blockY, lineH, line1, line2, gateLine, line3, squawkLine, line4, line5, lineCount);
    }

    /// <summary>Widest drawn line's width and the number of drawn lines: lines 1-2 always, plus each non-empty optional line.</summary>
    private static (float TextW, int LineCount) MeasureBlock(TextStyle style, string line1, string line2, ReadOnlySpan<string> optionalLines)
    {
        float textW = MathF.Max(style.Measure(line1), style.Measure(line2));
        int lineCount = 2;
        foreach (string line in optionalLines)
        {
            if (line.Length == 0)
            {
                continue;
            }
            textW = MathF.Max(textW, style.Measure(line));
            lineCount++;
        }
        return (textW, lineCount);
    }

    public static readonly SKPoint DefaultOffset = new(30, -25);
}

/// <summary>
/// A push-route marked point a Shift+drag is placing, before its release: the point where the press landed, the cursor
/// its facing points toward, and the number its marker will carry.
/// </summary>
/// <param name="Point">Where the press landed, which is where the marked point goes.</param>
/// <param name="Cursor">Where the pointer is now; the release there gives the point its facing toward it.</param>
/// <param name="Number">The marker's number, one past the last point already drawn.</param>
public readonly record struct PendingPushPoint(LatLon Point, LatLon Cursor, int Number);

/// <summary>
/// Stateless SkiaSharp renderer for the airport ground layout.
/// All SKPaint objects are pre-allocated and reused.
/// Labels are collected during geometry passes and drawn last with overlap culling.
/// </summary>
public sealed class GroundRenderer : IDisposable
{
    // Customizable colors — updated via SetColors()
    private SKColor _backgroundColor = SKColor.Parse(GroundColorScheme.DefaultBackground);
    private SKColor _runwayFillColor = SKColor.Parse(GroundColorScheme.DefaultRunwayFill);
    private SKColor _runwayOutlineColor = SKColor.Parse(GroundColorScheme.DefaultRunwayOutline);
    private SKColor _runwayColor = new(120, 120, 120);
    private SKColor _taxiwayColor = SKColor.Parse(GroundColorScheme.DefaultTaxiway);
    private SKColor _taxiLabelColor = SKColor.Parse(GroundColorScheme.DefaultTaxiLabel).WithAlpha(200);
    private SKColor _rampEdgeColor = SKColor.Parse(GroundColorScheme.DefaultRampEdge);
    private SKColor _holdShortColor = SKColor.Parse(GroundColorScheme.DefaultHoldShort).WithAlpha(180);
    private SKColor _aircraftColor = SKColor.Parse(GroundColorScheme.DefaultAircraft);
    private SKColor _datablockTextColor = SKColor.Parse(GroundColorScheme.DefaultDatablockText);

    // Non-customizable colors
    private static readonly SKColor NodeIntersection = new(80, 120, 200, 100);
    private static readonly SKColor NodeParking = new(60, 180, 80, 140);
    private static readonly SKColor NodeHelipad = new(180, 60, 220, 140);
    private static readonly SKColor NodeSpot = new(220, 160, 40, 140);
    private static readonly SKColor HoverRouteColor = new(255, 255, 255);
    private static readonly SKColor PreviewRouteColor = new(80, 180, 255, 180);

    // A menu row's scope preview: the commanded aircraft's route solid in the preview blue, the other aircraft's route
    // dashed in the lighter highlight blue, which also rings that aircraft and boxes a bar, and the meet point in amber.
    private static readonly SKColor ScopeOwnRouteColor = new(80, 180, 255, 179);
    private static readonly SKColor ScopeHighlightColor = new(143, 193, 255);
    private static readonly SKColor ScopeMeetColor = new(255, 192, 98);

    /// <summary>The smallest radius of the inner ring around the aircraft a scope preview names, in px.</summary>
    public const float ScopeRingMinRadiusPx = 17f;

    /// <summary>How far the inner ring around the aircraft a scope preview names stands clear of its drawn symbol, in px.</summary>
    public const float ScopeRingMarginPx = 6f;

    /// <summary>How far the outer, half-strength ring stands beyond the inner one, in px.</summary>
    public const float ScopeOuterRingGapPx = 7f;

    /// <summary>The radius of the amber ring at the point where a scope preview's two routes meet, in px.</summary>
    public const float ScopeMeetRingRadiusPx = 8f;

    private const float ScopeBarBoxWidthPx = 44f;
    private const float ScopeBarBoxHeightPx = 28f;
    private static readonly SKColor DrawnRouteColor = new(0, 200, 255);
    private static readonly SKColor DrawHoverPreviewColor = new(255, 180, 50);
    private static readonly SKColor WaypointMarkerColor = new(255, 200, 0);

    // Tug-move legs. Magenta and spring green are the two strong hues the ground overlay palette does not
    // already use (white hover, blue command preview, cyan drawn route, amber draw-hover and waypoints), so
    // a push reads as a push against every layer underneath it.
    private static readonly SKColor PushLegColor = new(255, 80, 210);
    private static readonly SKColor PullLegColor = new(110, 255, 130);
    private static readonly SKColor HoverRingColor = new(255, 255, 255, 160);

    // Instructor-note line color — amber/gold, matches the radar note line and stays distinct
    // from the white/cyan datablock text and green/blue ground markings.
    private static readonly SKColor NoteColor = new(255, 200, 60);

    // Visual cutoff for keeping a departing/arriving aircraft on the surface display: it stays
    // visible until it climbs through the reported cloud ceiling or this height AGL, whichever is
    // lower (emulating tower out-the-window contact). Clear / scattered-only skies (no ceiling) use
    // the 6,000 ft cap.
    private const double AirborneMaxAglFt = 6000;
    private const double AirborneMaxRangeNm = 10;

    private enum LabelPriority
    {
        Hovered,
        Runway,
        HoldShort,
        Taxiway,
        ParkingSpot,
    }

    private record struct LabelCandidate(
        string[] Lines,
        float X,
        float Y,
        LabelPriority Priority,
        TextStyle Style,
        SKTextAlign Align,
        SKColor? ColorOverride
    );

    private readonly RangeBearingRenderer _rangeBearingRenderer = new();

    private readonly SKPaint _runwayFillPaint = new()
    {
        Color = SKColor.Parse(GroundColorScheme.DefaultRunwayFill),
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private readonly SKPaint _runwayOutlinePaint = new()
    {
        Color = SKColor.Parse(GroundColorScheme.DefaultRunwayOutline),
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _runwayLabelPaint = new() { Color = new SKColor(180, 180, 180), IsAntialias = true };

    private readonly SKFont _runwayLabelFont = PlatformHelper.MonospaceFont(15);

    /// <summary>How far beyond its threshold, along the runway, a runways-only layout labels each runway end, in pixels.</summary>
    internal const float RunwayEndLabelOffsetPx = 16f;

    /// <summary>The corner note of a runways-only layout: the airport has no ground map, so only its runways are drawn.</summary>
    internal const string RunwaysOnlyNote = "No ground map — runways only";

    /// <summary>How far the runways-only note's right edge sits in from the view's right edge, in pixels.</summary>
    private const float RunwaysOnlyNoteRightInsetPx = 14f;

    /// <summary>How far the runways-only note's baseline sits up from the view's bottom edge, in pixels.</summary>
    private const float RunwaysOnlyNoteBaselineInsetPx = 12f;

    /// <summary>The runways-only note box's padding either side of the text, in pixels.</summary>
    private const float RunwaysOnlyNoteBoxPaddingPx = 5f;

    /// <summary>How far the runways-only note box's top sits above the text's baseline, in pixels.</summary>
    private const float RunwaysOnlyNoteBoxAboveBaselinePx = 13f;

    /// <summary>The runways-only note box's height, in pixels.</summary>
    private const float RunwaysOnlyNoteBoxHeightPx = 18f;

    private readonly SKPaint _runwayEndLabelPaint = new() { Color = new SKColor(170, 170, 170, 230), IsAntialias = true };

    private readonly SKFont _runwayEndLabelFont = PlatformHelper.MonospaceFont(13);

    private readonly SKPaint _runwaysOnlyNotePaint = new() { Color = new SKColor(176, 176, 184, 217), IsAntialias = true };

    private readonly SKPaint _runwaysOnlyNoteBgPaint = new() { Color = new SKColor(0, 0, 0, 140), Style = SKPaintStyle.Fill };

    private readonly SKFont _runwaysOnlyNoteFont = PlatformHelper.MonospaceFont(12);

    private readonly SKPaint _runwayPaint = new()
    {
        Color = new SKColor(120, 120, 120),
        StrokeWidth = 6,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _runwayThresholdMarkerPaint = new()
    {
        Color = new SKColor(255, 200, 80),
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private readonly SKPaint _runwayThresholdMarkerOutlinePaint = new()
    {
        Color = new SKColor(0, 0, 0, 200),
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1.5f,
        IsAntialias = true,
    };

    /// <summary>
    /// Arrival/Departure Window marks. Flat yellow, matching how the ASDE-X surface display depicts them,
    /// so they read as a published reference rather than as YAAT layout geometry.
    /// </summary>
    private readonly SKPaint _adwMarkPaint = new()
    {
        Color = new SKColor(220, 220, 0),
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Butt,
    };

    private readonly SKPaint _taxiwayPaint = new()
    {
        Color = SKColor.Parse(GroundColorScheme.DefaultTaxiway),
        StrokeWidth = 2,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _rampEdgePaint = new()
    {
        Color = SKColor.Parse(GroundColorScheme.DefaultRampEdge),
        StrokeWidth = 2,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _taxiLabelPaint = new() { Color = SKColor.Parse(GroundColorScheme.DefaultTaxiLabel).WithAlpha(200), IsAntialias = true };

    private readonly SKFont _taxiLabelFont = PlatformHelper.MonospaceFont(13);

    private readonly SKPaint _hoverRoutePaint = new()
    {
        Color = HoverRouteColor,
        StrokeWidth = 5,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    /// <summary>The width a previewed route is drawn at, in canvas units.</summary>
    internal const float PreviewRouteWidthPx = 5;

    private readonly SKPaint _previewRoutePaint = new()
    {
        Color = PreviewRouteColor,
        StrokeWidth = PreviewRouteWidthPx,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
        PathEffect = SKPathEffect.CreateDash([10f, 6f], 0),
    };

    private readonly SKPaint _scopeOwnRoutePaint = new()
    {
        Color = ScopeOwnRouteColor,
        StrokeWidth = 5,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _scopeTargetRoutePaint = new()
    {
        Color = ScopeHighlightColor,
        StrokeWidth = 4.5f,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
        PathEffect = SKPathEffect.CreateDash([10f, 6f], 0),
    };

    private readonly SKPaint _scopeMarkPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true };

    private readonly SKPaint _nodePaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

    private readonly SKPaint _holdShortBarPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 2f,
        IsAntialias = true,
    };

    private readonly SKPaint _nodeLabelPaint = new() { Color = new SKColor(200, 200, 200), IsAntialias = true };

    private readonly SKFont _nodeLabelFont = PlatformHelper.MonospaceFont(12);

    private readonly SKPaint _aircraftPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

    // Live-traffic shadows are drawn as an outline: the silhouette is real surveillance, not a sim body.
    private readonly SKPaint _shadowAircraftPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1.5f,
        IsAntialias = true,
    };

    private readonly SKPaint _dataBlockLeaderPaint = new()
    {
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _dataBlockTextPaint = new() { IsAntialias = true };

    private readonly SKFont _dataBlockTextFont = PlatformHelper.MonospaceFontBold(12);

    /// <summary>Font + paint pair for ground datablock text. Mirrored by GroundCanvas's hit-test pair.</summary>
    private TextStyle DataBlockStyle => new(_dataBlockTextFont, _dataBlockTextPaint);

    // Bubble pill paints — mirror the Scope's palette so SAY overlays read the same on both views.
    private static readonly SKColor SpeechBubbleFillColor = new(20, 60, 50, 220);
    private static readonly SKColor SpeechBubbleBorderColor = new(80, 220, 140);

    // Amber variant for opt-in WARN-channel bubbles, matching the terminal Warning colour.
    private static readonly SKColor WarningBubbleFillColor = new(70, 50, 10, 220);
    private static readonly SKColor WarningBubbleBorderColor = new(230, 170, 40);

    private readonly SKPaint _bubbleFillPaint = new()
    {
        Color = SpeechBubbleFillColor,
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private readonly SKPaint _bubbleBorderPaint = new()
    {
        Color = SpeechBubbleBorderColor,
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _bubbleFillPaintWarning = new()
    {
        Color = WarningBubbleFillColor,
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private readonly SKPaint _bubbleBorderPaintWarning = new()
    {
        Color = WarningBubbleBorderColor,
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _bubbleTextPaint = new() { Color = SKColors.White, IsAntialias = true };

    private readonly SKFont _bubbleTextFont = PlatformHelper.MonospaceFontBold(12);

    private readonly ScopeReplayBubbleRenderer _replayBubbleRenderer = new();

    /// <summary>
    /// Draws the Timeline Bar replay's command bubbles, placed by the canvas above-right of each drawn ground datablock, at the
    /// ground datablock's bubble font size.
    /// </summary>
    internal void DrawReplayBubbles(SKCanvas canvas, IReadOnlyList<ScopeReplayBubble> bubbles) =>
        _replayBubbleRenderer.Draw(canvas, bubbles, _bubbleTextFont.Size);

    /// <summary>
    /// Datablock text size in pixels. Updated from UserPreferences.GroundDatablockFontSize.
    /// </summary>
    public float DatablockTextSize
    {
        get => _dataBlockTextFont.Size;
        set
        {
            _dataBlockTextFont.Size = value;
            _bubbleTextFont.Size = value;
        }
    }

    /// <summary>
    /// When true, aircraft with an active <see cref="AircraftModel.SpeechBubble"/> have their
    /// datablock re-rendered on top of neighboring datablocks, plus a transient bubble pill
    /// painted below it. Driven by the <c>ShowSpeechBubbles</c> user preference.
    /// </summary>
    public bool ShowSpeechBubbles { get; set; }

    /// <summary>The displayed layout's stands, set from each frame's render snapshot; passed to every datablock layout.</summary>
    internal GateStands? GateStands { get; set; }

    /// <summary>
    /// Per-aircraft bubble rect captured during the last DrawDataBlocks pass. Populated only
    /// when <see cref="ShowSpeechBubbles"/> is on and the aircraft has an active bubble.
    /// Consumed by GroundCanvas hit-testing for the click-to-dismiss behavior.
    /// </summary>
    public IReadOnlyDictionary<string, SKRect> LastBubbleRects => _lastBubbleRects;

    private readonly Dictionary<string, SKRect> _lastBubbleRects = [];

    /// <summary>
    /// Base label text size in pixels (taxi-label baseline). Runway labels render at base+2,
    /// node labels at base-1, debug labels at base+1. Updated from UserPreferences.GroundLabelFontSize.
    /// </summary>
    public float LabelTextSize
    {
        get => _taxiLabelFont.Size;
        set
        {
            _taxiLabelFont.Size = value;
            _runwayLabelFont.Size = value + 2;
            _nodeLabelFont.Size = value - 1;
            _debugLabelFont.Size = value + 1;
            _debugEdgeLabelFont.Size = value;
        }
    }

    private readonly SKPaint _dataBlockBgPaint = new() { Color = new SKColor(0, 0, 0, 160), Style = SKPaintStyle.Fill };
    private readonly SKPaint _labelBgPaint = new() { Color = new SKColor(0, 0, 0, 220), Style = SKPaintStyle.Fill };

    private readonly SKPaint _drawnRoutePaint = new()
    {
        Color = DrawnRouteColor,
        StrokeWidth = 5,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _drawHoverPreviewPaint = new()
    {
        Color = DrawHoverPreviewColor,
        StrokeWidth = 5,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _pushLegPaint = new()
    {
        Color = PushLegColor,
        StrokeWidth = 4,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _pullLegPaint = new()
    {
        Color = PullLegColor,
        StrokeWidth = 4,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    // The colour is the move's own (push or pull), set before each dot is drawn.
    private readonly SKPaint _reversalDotPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

    private readonly SKPaint _waypointMarkerPaint = new()
    {
        Color = WaypointMarkerColor,
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private readonly SKPaint _waypointTextPaint = new() { Color = SKColors.Black, IsAntialias = true };

    // The colour is the forced motion's leg colour (push or pull), set before each label is drawn.
    private readonly SKPaint _forcedLegLabelPaint = new() { IsAntialias = true };

    private readonly SKPaint _facingTickPaint = new()
    {
        Color = WaypointMarkerColor,
        StrokeWidth = 3,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKFont _waypointTextFont = PlatformHelper.MonospaceFontBold(10);

    private readonly SKPaint _hoverPaint = new()
    {
        Color = HoverRingColor,
        StrokeWidth = 2,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _ctrlNodeRingPaint = new()
    {
        Color = new SKColor(0, 255, 255),
        StrokeWidth = 2,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _ctrlNodeLabelBgPaint = new() { Color = new SKColor(0, 0, 0, 200), IsAntialias = true };

    private readonly SKPaint _ctrlNodeLabelTextPaint = new() { Color = SKColors.White, IsAntialias = true };

    private readonly SKPaint _bgPaint = new() { Color = SKColor.Parse(GroundColorScheme.DefaultBackground), Style = SKPaintStyle.Fill };

    private readonly SKPaint _debugLabelPaint = new() { Color = new SKColor(255, 100, 255, 200), IsAntialias = true };

    private readonly SKFont _debugLabelFont = PlatformHelper.MonospaceFont(14);

    private readonly SKPaint _debugEdgeLabelPaint = new() { Color = new SKColor(100, 255, 100, 180), IsAntialias = true };

    private readonly SKFont _debugEdgeLabelFont = PlatformHelper.MonospaceFont(13);

    private readonly SKPaint[] _shownTaxiRoutePaints;

    private readonly List<LabelCandidate> _labelCandidates = new(256);

    /// <summary>
    /// Paints whose alpha should scale with the brightness slider.
    /// Maps each paint to its base (full-brightness) alpha value.
    /// </summary>
    private readonly FrozenDictionary<SKPaint, byte> _infrastructurePaints;

    public GroundRenderer()
    {
        _shownTaxiRoutePaints = new SKPaint[TaxiRouteColorValues.Length];
        for (int i = 0; i < TaxiRouteColorValues.Length; i++)
        {
            _shownTaxiRoutePaints[i] = new SKPaint
            {
                Color = TaxiRouteColorValues[i],
                StrokeWidth = 3,
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
                StrokeCap = SKStrokeCap.Round,
            };
        }

        _infrastructurePaints = new Dictionary<SKPaint, byte>
        {
            [_taxiwayPaint] = _taxiwayPaint.Color.Alpha,
            [_rampEdgePaint] = _rampEdgePaint.Color.Alpha,
            [_taxiLabelPaint] = _taxiLabelPaint.Color.Alpha,
            [_runwayFillPaint] = _runwayFillPaint.Color.Alpha,
            [_runwayOutlinePaint] = _runwayOutlinePaint.Color.Alpha,
            [_runwayPaint] = _runwayPaint.Color.Alpha,
            [_runwayLabelPaint] = _runwayLabelPaint.Color.Alpha,
            [_nodePaint] = _nodePaint.Color.Alpha,
            [_holdShortBarPaint] = _holdShortBarPaint.Color.Alpha,
            [_nodeLabelPaint] = _nodeLabelPaint.Color.Alpha,
            [_adwMarkPaint] = _adwMarkPaint.Color.Alpha,
        }.ToFrozenDictionary();
    }

    /// <summary>
    /// Applies a user-defined color scheme to all customizable paints.
    /// </summary>
    public void SetColors(GroundColorScheme scheme)
    {
        _backgroundColor = SKColor.Parse(scheme.Background);
        _runwayFillColor = SKColor.Parse(scheme.RunwayFill);
        _runwayOutlineColor = SKColor.Parse(scheme.RunwayOutline);
        _runwayColor = _runwayOutlineColor;
        _taxiwayColor = SKColor.Parse(scheme.Taxiway);
        _taxiLabelColor = SKColor.Parse(scheme.TaxiLabel).WithAlpha(200);
        _rampEdgeColor = SKColor.Parse(scheme.RampEdge);
        _holdShortColor = SKColor.Parse(scheme.HoldShort).WithAlpha(180);
        _aircraftColor = SKColor.Parse(scheme.Aircraft);
        _datablockTextColor = SKColor.Parse(scheme.DatablockText);

        _bgPaint.Color = _backgroundColor;
        _runwayFillPaint.Color = _runwayFillColor;
        _runwayOutlinePaint.Color = _runwayOutlineColor;
        _runwayPaint.Color = _runwayColor;
        _taxiwayPaint.Color = _taxiwayColor;
        _taxiLabelPaint.Color = _taxiLabelColor;
        _rampEdgePaint.Color = _rampEdgeColor;

        SetBrightness(scheme.Brightness / 100f);
    }

    /// <summary>
    /// Scales alpha on infrastructure paints (taxiways, runways, nodes, labels).
    /// Aircraft, datablocks, and route overlays are unaffected.
    /// </summary>
    public void SetBrightness(float brightness)
    {
        brightness = Math.Clamp(brightness, 0.1f, 1f);
        foreach ((SKPaint? paint, byte baseAlpha) in _infrastructurePaints)
        {
            paint.Color = paint.Color.WithAlpha((byte)(baseAlpha * brightness));
        }
    }

    private static readonly SKColor[] TaxiRouteColorValues =
    [
        SKColor.Parse("#FF6B6B"),
        SKColor.Parse("#4ECDC4"),
        SKColor.Parse("#FFE66D"),
        SKColor.Parse("#A8E6CF"),
        SKColor.Parse("#FF8B94"),
        SKColor.Parse("#B088F9"),
        SKColor.Parse("#F8B500"),
        SKColor.Parse("#45B7D1"),
    ];

    public void Render(
        SKCanvas canvas,
        MapViewport vp,
        GroundLayoutDto? layout,
        IReadOnlyList<AircraftModel> aircraft,
        AircraftModel? selectedAircraft,
        int? hoveredNodeId,
        string? hoveredRunwayEnd,
        TaxiRoute? hoverRoute,
        TaxiRoute? previewRoute,
        ScopePreview? scopePreview,
        TaxiRoute? drawnRoutePreview,
        TaxiRoute? drawHoverPreview,
        IReadOnlyList<int>? drawWaypoints,
        IReadOnlyList<PushWaypointMark>? pushWaypointMarks,
        TugPlan? pushPlan,
        IReadOnlyDictionary<string, SKPoint>? dataBlockOffsets,
        IReadOnlyDictionary<string, SKPoint>? deconflictOffsets,
        bool showDebugInfo,
        IReadOnlyList<string> cornerLines,
        bool showRunwayLabels,
        bool showTaxiwayLabels,
        GroundFilterMode showHoldShort,
        GroundFilterMode showParking,
        GroundFilterMode showSpot,
        IReadOnlyList<ShownTaxiRouteEntry>? shownTaxiRoutes,
        IReadOnlySet<string>? highlightedCallsigns,
        IReadOnlySet<string>? hiddenDataBlockCallsigns,
        TowerCabImage? backgroundImage,
        TowerCabMapData? towerCabMap,
        bool showSatelliteImage,
        int satelliteImageBrightness,
        bool showVideoMapOverlay,
        int videoMapOverlayBrightness,
        bool showYaatLayout,
        int yaatLayoutBrightness,
        bool showAdwMarkings,
        (string Label, SKPoint NodePos)? ctrlNodeHover
    )
    {
        canvas.Clear(_backgroundColor);

        // Layer 1: Satellite background image
        if (showSatelliteImage && backgroundImage is not null)
        {
            GeoImageDrawing.Draw(canvas, vp, backgroundImage, satelliteImageBrightness);
        }

        // Layer 2: Tower cab video map overlay
        if (showVideoMapOverlay && towerCabMap is not null)
        {
            DrawVideoMapOverlay(canvas, vp, towerCabMap, videoMapOverlayBrightness);
        }

        if (layout is null)
        {
            return;
        }

        _labelCandidates.Clear();

        // Runways render when GND or MAP is on (video map overlays may not include them)
        if (showYaatLayout || showVideoMapOverlay)
        {
            DrawRunways(
                canvas,
                vp,
                layout,
                showRunwayLabels && showYaatLayout,
                drawThresholdMarkers: showYaatLayout && selectedAircraft is not null,
                hoveredRunwayEnd
            );

            if (showAdwMarkings)
            {
                DrawAdwMarks(canvas, vp, layout);
            }
        }

        // Layer 3: YAAT ground layout (conditionally rendered with brightness)
        if (showYaatLayout)
        {
            if (yaatLayoutBrightness < 100)
            {
                SetBrightness(yaatLayoutBrightness / 100f);
            }

            DrawEdges(canvas, vp, layout, showDebugInfo, showTaxiwayLabels, showParking);
            DrawPreviewRoute(canvas, vp, layout, previewRoute);
            DrawScopePreviewRoutes(canvas, vp, layout, scopePreview);
            DrawShownTaxiRoutes(canvas, vp, layout, shownTaxiRoutes);
            DrawHoverRoute(canvas, vp, layout, hoverRoute);
            DrawDrawnRoute(canvas, vp, layout, drawnRoutePreview, drawWaypoints, pushWaypointMarks);
            DrawDrawHoverPreview(canvas, vp, layout, drawHoverPreview);
            DrawPushLegs(canvas, vp, pushPlan, _pushLegPaint, _pullLegPaint, _reversalDotPaint);
            DrawNodes(canvas, vp, layout, hoveredNodeId, showDebugInfo, showHoldShort, showParking, showSpot);
            DrawLabels(canvas, hoveredOnly: false);

            if (yaatLayoutBrightness < 100)
            {
                SetBrightness(1f);
            }
        }

        // Visibility (delayed/phantom membership + the 10 nm / ceiling-or-6,000 ft AGL bound) is applied
        // once in GroundCanvas.FilterActiveAircraft, the shared draw + hit-test chokepoint, so `aircraft`
        // is already the exact set to paint.
        DrawAircraft(canvas, vp, aircraft, selectedAircraft);
        if (showYaatLayout)
        {
            // Above the aircraft symbols, so a ring or a box never hides under the aircraft it marks.
            DrawScopePreviewMarks(canvas, vp, aircraft, selectedAircraft, scopePreview);
        }

        DrawDataBlocks(canvas, vp, aircraft, selectedAircraft, dataBlockOffsets, deconflictOffsets, highlightedCallsigns, hiddenDataBlockCallsigns);

        if (showYaatLayout)
        {
            DrawLabels(canvas, hoveredOnly: true);
        }

        if (showDebugInfo)
        {
            DrawDebugOverlay(canvas, vp, layout);
        }

        // The top-left lines (CornerLines): the clock line, then the weather readout or the missing-METAR note in its place.
        DrawCornerOverlays(canvas, vp, layout, cornerLines, ctrlNodeHover);
    }

    /// <summary>
    /// The text drawn over everything else: the top-left lines (<see cref="CornerLines"/>), the runways-only note of a layout
    /// with no ground map, and the Ctrl+hover node label.
    /// </summary>
    private void DrawCornerOverlays(
        SKCanvas canvas,
        MapViewport vp,
        GroundLayoutDto layout,
        IReadOnlyList<string> cornerLines,
        (string Label, SKPoint NodePos)? ctrlNodeHover
    )
    {
        if (cornerLines.Count > 0)
        {
            DrawWeatherLines(canvas, cornerLines);
        }

        if (layout.IsRunwaysOnly)
        {
            DrawRunwaysOnlyNote(canvas, vp);
        }

        if (ctrlNodeHover is { } hover)
        {
            DrawCtrlNodeHover(canvas, hover.Label, hover.NodePos, vp.PixelWidth);
        }
    }

    /// <summary>
    /// <see cref="RunwaysOnlyNote"/> in the bottom-right corner: monospace 12, its right edge 14 px in from the view's right
    /// and its baseline 12 px up from the bottom, on a translucent black box 5 px wider each side.
    /// </summary>
    private void DrawRunwaysOnlyNote(SKCanvas canvas, MapViewport vp)
    {
        float width = _runwaysOnlyNoteFont.MeasureText(RunwaysOnlyNote);
        float x = vp.PixelWidth - width - RunwaysOnlyNoteRightInsetPx;
        float y = vp.PixelHeight - RunwaysOnlyNoteBaselineInsetPx;
        canvas.DrawRect(
            x - RunwaysOnlyNoteBoxPaddingPx,
            y - RunwaysOnlyNoteBoxAboveBaselinePx,
            width + (2 * RunwaysOnlyNoteBoxPaddingPx),
            RunwaysOnlyNoteBoxHeightPx,
            _runwaysOnlyNoteBgPaint
        );
        canvas.DrawText(RunwaysOnlyNote, x, y, SKTextAlign.Left, _runwaysOnlyNoteFont, _runwaysOnlyNotePaint);
    }

    /// <summary>
    /// The Ctrl+hover node marker: a ring at the node and its label on a dark rounded background to the right, or to the left
    /// when the label would run past the right edge of the view (<paramref name="viewWidth"/>, in the same pixels as the node).
    /// </summary>
    private void DrawCtrlNodeHover(SKCanvas canvas, string label, SKPoint nodePos, float viewWidth)
    {
        const float ringRadius = 6f;
        const float padX = 5f;
        const float padY = 3f;
        const float gap = 12f;

        canvas.DrawCircle(nodePos.X, nodePos.Y, ringRadius, _ctrlNodeRingPaint);

        float textSize = _nodeLabelFont.Size;
        float width = _nodeLabelFont.MeasureText(label);
        float x = nodePos.X + gap;
        if (x + width + padX > viewWidth)
        {
            x = nodePos.X - gap - width;
        }

        float baseline = nodePos.Y + (textSize / 2f) - 1f;
        var background = new SKRect(x - padX, baseline - textSize - padY, x + width + padX, baseline + padY);
        canvas.DrawRoundRect(background, 3, 3, _ctrlNodeLabelBgPaint);
        canvas.DrawText(label, x, baseline, SKTextAlign.Left, _nodeLabelFont, _ctrlNodeLabelTextPaint);
    }

    private static void DrawVideoMapOverlay(SKCanvas canvas, MapViewport vp, TowerCabMapData mapData, int brightness)
    {
        byte alpha = (byte)Math.Clamp(brightness * 255 / 100, 0, 255);

        // Draw filled polygons
        foreach (TowerCabPolygon poly in mapData.Polygons)
        {
            if (poly.Points.Count < 3)
            {
                continue;
            }

            using var path = new SKPath();
            (float firstX, float firstY) = vp.LatLonToScreen(poly.Points[0].Lat, poly.Points[0].Lon);
            path.MoveTo(firstX, firstY);

            for (int i = 1; i < poly.Points.Count; i++)
            {
                (float px, float py) = vp.LatLonToScreen(poly.Points[i].Lat, poly.Points[i].Lon);
                path.LineTo(px, py);
            }

            path.Close();

            using var paint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                Color = poly.Color.WithAlpha(alpha),
                IsAntialias = true,
            };
            canvas.DrawPath(path, paint);
        }

        // Draw lines
        foreach (TowerCabLine line in mapData.Lines)
        {
            if (line.Points.Count < 2)
            {
                continue;
            }

            using var path = new SKPath();
            (float firstX, float firstY) = vp.LatLonToScreen(line.Points[0].Lat, line.Points[0].Lon);
            path.MoveTo(firstX, firstY);

            for (int i = 1; i < line.Points.Count; i++)
            {
                (float px, float py) = vp.LatLonToScreen(line.Points[i].Lat, line.Points[i].Lon);
                path.LineTo(px, py);
            }

            using var paint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                Color = line.Color.WithAlpha(alpha),
                StrokeWidth = line.Thickness,
                IsAntialias = true,
            };
            canvas.DrawPath(path, paint);
        }
    }

    /// <summary>
    /// The top-left lines, top to bottom: the clock line, then the weather line (the readout, or the note standing in for it);
    /// either is left out when null.
    /// </summary>
    internal static IReadOnlyList<string> CornerLines(string? clockLine, string? weatherLine)
    {
        var lines = new List<string>(2);
        if (clockLine is not null)
        {
            lines.Add(clockLine);
        }

        if (weatherLine is not null)
        {
            lines.Add(weatherLine);
        }

        return lines;
    }

    /// <summary>The top-left lines: light gray, monospace 14, the first at (10, 20), each next one 18 px lower.</summary>
    private static void DrawWeatherLines(SKCanvas canvas, IEnumerable<string> lines)
    {
        using var paint = new SKPaint { Color = new SKColor(0xCC, 0xCC, 0xCC), IsAntialias = true }; // light gray
        using SKFont font = PlatformHelper.MonospaceFont(14);

        float y = 20;
        const float lineHeight = 18;
        foreach (string line in lines)
        {
            canvas.DrawText(line, 10, y, SKTextAlign.Left, font, paint);
            y += lineHeight;
        }
    }

    private void DrawDebugOverlay(SKCanvas canvas, MapViewport vp, GroundLayoutDto layout)
    {
        var nodeScreenPos = new Dictionary<int, (float X, float Y)>(layout.Nodes.Count);
        foreach (GroundNodeDto node in layout.Nodes)
        {
            nodeScreenPos[node.Id] = vp.LatLonToScreen(node.Latitude, node.Longitude);
        }

        foreach (GroundEdgeDto edge in layout.Edges)
        {
            if (
                !nodeScreenPos.TryGetValue(edge.FromNodeId, out (float X, float Y) from)
                || !nodeScreenPos.TryGetValue(edge.ToNodeId, out (float X, float Y) to)
            )
            {
                continue;
            }

            float mx = (from.X + to.X) / 2f;
            float my = (from.Y + to.Y) / 2f;
            string debugLabel = $"{edge.TaxiwayName} {edge.FromNodeId}-{edge.ToNodeId}";
            canvas.DrawText(debugLabel, mx + 2, my + 4, SKTextAlign.Left, _debugEdgeLabelFont, _debugEdgeLabelPaint);
        }

        if (layout.Arcs is not null)
        {
            foreach (GroundArcDto arc in layout.Arcs)
            {
                if (
                    !nodeScreenPos.TryGetValue(arc.FromNodeId, out (float X, float Y) from)
                    || !nodeScreenPos.TryGetValue(arc.ToNodeId, out (float X, float Y) to)
                )
                {
                    continue;
                }

                float mx = (from.X + to.X) / 2f;
                float my = (from.Y + to.Y) / 2f;
                string arcName = arc.TaxiwayNames.Length == 1 ? arc.TaxiwayNames[0] : string.Join(" · ", arc.TaxiwayNames);
                string debugLabel = $"⌒{arcName} {arc.FromNodeId}-{arc.ToNodeId}";
                canvas.DrawText(debugLabel, mx + 2, my + 4, SKTextAlign.Left, _debugEdgeLabelFont, _debugEdgeLabelPaint);
            }
        }

        foreach (GroundNodeDto node in layout.Nodes)
        {
            (float sx, float sy) = nodeScreenPos[node.Id];
            string debugLabel = node.Name is not null ? $"{node.Id} {node.Name} ({node.Type})" : $"{node.Id} ({node.Type})";
            canvas.DrawText(debugLabel, sx + 5, sy - 3, SKTextAlign.Left, _debugLabelFont, _debugLabelPaint);
        }
    }

    private void DrawRunways(
        SKCanvas canvas,
        MapViewport vp,
        GroundLayoutDto layout,
        bool showLabels,
        bool drawThresholdMarkers,
        string? hoveredRunwayEnd
    )
    {
        if (layout.Runways is null)
        {
            return;
        }

        foreach (GroundRunwayDto rwy in layout.Runways)
        {
            if ((rwy.Coordinates.Count < 2) || (RunwayRectangle.ScreenCorners(rwy, vp) is not { } corners))
            {
                continue;
            }

            DrawRunwaySurface(canvas, vp, rwy, corners);

            // A runways-only layout labels each end instead of the middle, and offers no threshold to click.
            if (showLabels && !layout.IsRunwaysOnly)
            {
                AddRunwayMidLabel(vp, rwy);
            }

            if (drawThresholdMarkers && !layout.IsRunwaysOnly)
            {
                DrawThresholdMarkers(canvas, vp, rwy, hoveredRunwayEnd);
            }
        }

        // The end labels go on in a second pass, once every surface is down, so a later runway never paints over one.
        if (showLabels && layout.IsRunwaysOnly)
        {
            DrawAllRunwayEndLabels(canvas, vp, layout.Runways);
        }
    }

    /// <summary>The end labels (<see cref="DrawRunwayEndLabels"/>) of every runway with both thresholds.</summary>
    private void DrawAllRunwayEndLabels(SKCanvas canvas, MapViewport vp, List<GroundRunwayDto> runways)
    {
        foreach (GroundRunwayDto rwy in runways.Where(r => r.Coordinates.Count >= 2))
        {
            DrawRunwayEndLabels(canvas, vp, rwy);
        }
    }

    /// <summary>The runway's rectangle, filled and outlined, and its dashed centreline from threshold to threshold.</summary>
    private void DrawRunwaySurface(SKCanvas canvas, MapViewport vp, GroundRunwayDto rwy, SKPoint[] corners)
    {
        using var path = new SKPath();
        path.MoveTo(corners[0]);
        path.LineTo(corners[1]);
        path.LineTo(corners[2]);
        path.LineTo(corners[3]);
        path.Close();

        canvas.DrawPath(path, _runwayFillPaint);
        canvas.DrawPath(path, _runwayOutlinePaint);

        (float cx1, float cy1) = vp.LatLonToScreen(rwy.Coordinates[0][0], rwy.Coordinates[0][1]);
        (float cx2, float cy2) = vp.LatLonToScreen(rwy.Coordinates[^1][0], rwy.Coordinates[^1][1]);
        canvas.DrawLine(cx1, cy1, cx2, cy2, _runwayPaint);
    }

    /// <summary>The runway's name (e.g. "28R/10L") as a label candidate at its midpoint.</summary>
    private void AddRunwayMidLabel(MapViewport vp, GroundRunwayDto rwy)
    {
        double[] first = rwy.Coordinates[0];
        double[] last = rwy.Coordinates[^1];
        (float mx, float my) = vp.LatLonToScreen((first[0] + last[0]) / 2.0, (first[1] + last[1]) / 2.0);
        string label = RunwayIdentifier.ToDisplayDesignator(rwy.Name.Replace(" - ", "/"));
        _labelCandidates.Add(
            new LabelCandidate(
                [label],
                mx,
                my + 4,
                LabelPriority.Runway,
                new TextStyle(_runwayLabelFont, _runwayLabelPaint),
                SKTextAlign.Center,
                null
            )
        );
    }

    /// <summary>
    /// Each end's designator from <see cref="RunwayEndLabels"/>, centred on its point in monospace 13, light gray, with no
    /// background box.
    /// </summary>
    private void DrawRunwayEndLabels(SKCanvas canvas, MapViewport vp, GroundRunwayDto rwy)
    {
        SKFontMetrics metrics = _runwayEndLabelFont.Metrics;
        float toMiddle = -(metrics.Ascent + metrics.Descent) / 2f;
        foreach ((string text, SKPoint at) in RunwayEndLabels(rwy, vp))
        {
            canvas.DrawText(text, at.X, at.Y + toMiddle, SKTextAlign.Center, _runwayEndLabelFont, _runwayEndLabelPaint);
        }
    }

    /// <summary>
    /// The end labels of a runways-only runway: each end's designator (end 1 at the first coordinate, end 2 at the last),
    /// placed <see cref="RunwayEndLabelOffsetPx"/> beyond its threshold along the runway's axis. Empty when the two
    /// thresholds fall on the same pixel.
    /// </summary>
    internal static IReadOnlyList<(string Text, SKPoint At)> RunwayEndLabels(GroundRunwayDto rwy, MapViewport vp)
    {
        (float x1, float y1) = vp.LatLonToScreen(rwy.Coordinates[0][0], rwy.Coordinates[0][1]);
        (float x2, float y2) = vp.LatLonToScreen(rwy.Coordinates[^1][0], rwy.Coordinates[^1][1]);
        float length = MathF.Sqrt(((x2 - x1) * (x2 - x1)) + ((y2 - y1) * (y2 - y1)));
        if (length < 1f)
        {
            return [];
        }

        float ux = (x2 - x1) / length * RunwayEndLabelOffsetPx;
        float uy = (y2 - y1) / length * RunwayEndLabelOffsetPx;
        var ids = RunwayIdentifier.Parse(rwy.Name);
        return
        [
            (RunwayIdentifier.ToDisplayDesignator(ids.End1), new SKPoint(x1 - ux, y1 - uy)),
            (RunwayIdentifier.ToDisplayDesignator(ids.End2), new SKPoint(x2 + ux, y2 + uy)),
        ];
    }

    /// <summary>
    /// A marker at each threshold, and — while the user hovers one — a "RWY {end}" label next to it, so they know what
    /// they'll be clearing the aircraft into. Mirrors the hold-short hover label rendered in DrawNodes.
    /// </summary>
    private void DrawThresholdMarkers(SKCanvas canvas, MapViewport vp, GroundRunwayDto rwy, string? hoveredRunwayEnd)
    {
        const float markerRadius = 5f;
        (float cx1, float cy1) = vp.LatLonToScreen(rwy.Coordinates[0][0], rwy.Coordinates[0][1]);
        (float cx2, float cy2) = vp.LatLonToScreen(rwy.Coordinates[^1][0], rwy.Coordinates[^1][1]);
        canvas.DrawCircle(cx1, cy1, markerRadius, _runwayThresholdMarkerPaint);
        canvas.DrawCircle(cx1, cy1, markerRadius, _runwayThresholdMarkerOutlinePaint);
        canvas.DrawCircle(cx2, cy2, markerRadius, _runwayThresholdMarkerPaint);
        canvas.DrawCircle(cx2, cy2, markerRadius, _runwayThresholdMarkerOutlinePaint);

        if (hoveredRunwayEnd is null)
        {
            return;
        }

        var ids = RunwayIdentifier.Parse(rwy.Name);
        if (string.Equals(ids.End1, hoveredRunwayEnd, StringComparison.OrdinalIgnoreCase))
        {
            AddThresholdHoverLabel(ids.End1, cx1, cy1);
        }
        else if (string.Equals(ids.End2, hoveredRunwayEnd, StringComparison.OrdinalIgnoreCase))
        {
            AddThresholdHoverLabel(ids.End2, cx2, cy2);
        }
    }

    /// <summary>The "RWY {end}" hover label of the threshold marker at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private void AddThresholdHoverLabel(string runwayEnd, float x, float y) =>
        _labelCandidates.Add(
            new LabelCandidate(
                [$"RWY {RunwayIdentifier.ToDisplayDesignator(runwayEnd)}"],
                x + 10,
                y - 12,
                LabelPriority.Hovered,
                new TextStyle(_nodeLabelFont, _nodeLabelPaint),
                SKTextAlign.Left,
                new SKColor(255, 255, 255)
            )
        );

    /// <summary>Stroke width of an ADW mark in feet — heavy enough to read against the runway fill.</summary>
    private const float AdwMarkStrokeWidthFt = 8f;

    /// <summary>Floor on the ADW stroke so the marks stay visible when the whole field is on screen.</summary>
    private const float MinAdwMarkStrokePx = 1.5f;

    /// <summary>
    /// Draws the airport's Arrival/Departure Window marks. Endpoints arrive resolved from the server, so
    /// this only projects and strokes them. The outer marks sit a few miles out on final and are off the
    /// airport diagram at normal zoom — the viewport has no geographic bounds, so they simply come into
    /// view when the user zooms out.
    /// </summary>
    private void DrawAdwMarks(SKCanvas canvas, MapViewport vp, GroundLayoutDto layout)
    {
        if (layout.AdwMarks is null || layout.AdwMarks.Count == 0)
        {
            return;
        }

        float pxPerFt = (float)(vp.Zoom * 5000.0 / FeetPerDegLat);
        _adwMarkPaint.StrokeWidth = MathF.Max(AdwMarkStrokeWidthFt * pxPerFt, MinAdwMarkStrokePx);

        foreach (GroundAdwMarkDto mark in layout.AdwMarks)
        {
            (float x1, float y1) = vp.LatLonToScreen(mark.Lat1, mark.Lon1);
            (float x2, float y2) = vp.LatLonToScreen(mark.Lat2, mark.Lon2);
            canvas.DrawLine(x1, y1, x2, y2, _adwMarkPaint);
        }
    }

    private void DrawEdges(
        SKCanvas canvas,
        MapViewport vp,
        GroundLayoutDto layout,
        bool showDebugInfo,
        bool showTaxiwayLabels,
        GroundFilterMode showParking
    )
    {
        var nodeScreenPos = new Dictionary<int, (float X, float Y)>(layout.Nodes.Count);
        var nodeLatLon = new Dictionary<int, LatLon>(layout.Nodes.Count);
        foreach (GroundNodeDto node in layout.Nodes)
        {
            nodeScreenPos[node.Id] = vp.LatLonToScreen(node.Latitude, node.Longitude);
            nodeLatLon[node.Id] = new LatLon(node.Latitude, node.Longitude);
        }

        // Track placed taxiway label positions for deduplication
        var taxiLabelPositions = new Dictionary<string, List<(float X, float Y)>>(StringComparer.OrdinalIgnoreCase);

        foreach (GroundEdgeDto edge in layout.Edges)
        {
            if (
                !nodeScreenPos.TryGetValue(edge.FromNodeId, out (float X, float Y) from)
                || !nodeScreenPos.TryGetValue(edge.ToNodeId, out (float X, float Y) to)
            )
            {
                continue;
            }

            bool isRunway = edge.IsRunway;
            bool isRamp = edge.IsRamp;

            // RAMP edges follow the parking filter
            if (isRamp && showParking == GroundFilterMode.Off)
            {
                continue;
            }

            SKPaint paint;
            if (isRunway)
            {
                paint = _runwayPaint;
            }
            else if (isRamp)
            {
                _rampEdgePaint.Color =
                    showParking == GroundFilterMode.IconsOnly ? _rampEdgeColor.WithAlpha((byte)(_rampEdgeColor.Alpha / 2)) : _rampEdgeColor;
                paint = _rampEdgePaint;
            }
            else
            {
                paint = _taxiwayPaint;
            }

            if (edge.IntermediatePoints is { Count: > 0 })
            {
                using var path = new SKPath();
                path.MoveTo(from.X, from.Y);
                foreach (double[] pt in edge.IntermediatePoints)
                {
                    if (pt.Length >= 2)
                    {
                        (float sx, float sy) = vp.LatLonToScreen(pt[0], pt[1]);
                        path.LineTo(sx, sy);
                    }
                }

                path.LineTo(to.X, to.Y);
                canvas.DrawPath(path, paint);
            }
            else
            {
                canvas.DrawLine(from.X, from.Y, to.X, to.Y, paint);
            }

            if (!showDebugInfo && !isRunway && !isRamp && showTaxiwayLabels)
            {
                float mx = (from.X + to.X) / 2f;
                float my = (from.Y + to.Y) / 2f;

                // Skip if too close to an existing label for the same taxiway
                if (IsTaxiLabelTooClose(taxiLabelPositions, edge.TaxiwayName, mx, my))
                {
                    continue;
                }

                if (!taxiLabelPositions.TryGetValue(edge.TaxiwayName, out List<(float X, float Y)>? positions))
                {
                    positions = [];
                    taxiLabelPositions[edge.TaxiwayName] = positions;
                }

                positions.Add((mx, my));
                _labelCandidates.Add(
                    new LabelCandidate(
                        [edge.TaxiwayName],
                        mx + 3,
                        my - 3,
                        LabelPriority.Taxiway,
                        new TextStyle(_taxiLabelFont, _taxiLabelPaint),
                        SKTextAlign.Left,
                        null
                    )
                );
            }
        }

        // Draw arcs (bezier curves from fillet generation)
        if (layout.Arcs is not null)
        {
            foreach (GroundArcDto arcDto in layout.Arcs)
            {
                if (
                    !nodeScreenPos.TryGetValue(arcDto.FromNodeId, out (float X, float Y) from)
                    || !nodeScreenPos.TryGetValue(arcDto.ToNodeId, out (float X, float Y) to)
                    || !nodeLatLon.TryGetValue(arcDto.FromNodeId, out LatLon fromLL)
                    || !nodeLatLon.TryGetValue(arcDto.ToNodeId, out LatLon toLL)
                )
                {
                    continue;
                }

                // Hairpin fillets no fixed-wing aircraft can taxi (turn exceeds the most permissive
                // fixed-wing heading-change limit) are never routed by the pathfinder; drawing them
                // clutters the view with taxi lines aircraft never use.
                if (arcDto.TurnAngleDeg > CategoryLimits.MaxHeadingChangeDeg(AircraftCategory.Piston))
                {
                    continue;
                }

                // Corner arcs a blocked turn suppresses are never routed and have no painted line at the
                // apex (the controller uses the connector instead) — omit them from the view.
                if (arcDto.HiddenInGroundView)
                {
                    continue;
                }

                var bezier = new CubicBezier(fromLL.Lat, fromLL.Lon, arcDto.P1Lat, arcDto.P1Lon, arcDto.P2Lat, arcDto.P2Lon, toLL.Lat, toLL.Lon);

                const int steps = 16;
                using var path = new SKPath();
                path.MoveTo(from.X, from.Y);
                for (int s = 1; s < steps; s++)
                {
                    double t = (double)s / steps;
                    (double lat, double lon) = bezier.Evaluate(t);
                    (float sx, float sy) = vp.LatLonToScreen(lat, lon);
                    path.LineTo(sx, sy);
                }

                path.LineTo(to.X, to.Y);
                canvas.DrawPath(path, _taxiwayPaint);
            }
        }
    }

    private static bool IsTaxiLabelTooClose(Dictionary<string, List<(float X, float Y)>> positions, string name, float x, float y)
    {
        const float minDistSq = 100f * 100f;

        if (!positions.TryGetValue(name, out List<(float X, float Y)>? existing))
        {
            return false;
        }

        foreach ((float ex, float ey) in existing)
        {
            float dx = x - ex;
            float dy = y - ey;
            if (dx * dx + dy * dy < minDistSq)
            {
                return true;
            }
        }

        return false;
    }

    private void DrawHoverRoute(SKCanvas canvas, MapViewport vp, GroundLayoutDto layout, TaxiRoute? route) =>
        DrawRoute(canvas, vp, layout, route, _hoverRoutePaint);

    /// <summary>
    /// The scope preview's routes: the commanded aircraft's solid in the preview blue, the other aircraft's dashed in the
    /// highlight blue.
    /// </summary>
    private void DrawScopePreviewRoutes(SKCanvas canvas, MapViewport vp, GroundLayoutDto layout, ScopePreview? preview)
    {
        if (preview is null)
        {
            return;
        }

        DrawRoute(canvas, vp, layout, preview.OwnRoute, _scopeOwnRoutePaint);
        DrawRoute(canvas, vp, layout, preview.TargetRoute, _scopeTargetRoutePaint);
    }

    /// <summary>
    /// The scope preview's marks, each drawn only when the preview names it: two rings in the highlight blue around the
    /// aircraft it names, clear of its drawn symbol (<see cref="ScopeRingRadius"/>; the inner solid, the outer at half
    /// strength; none when that aircraft is not among <paramref name="aircraft"/>), a rounded box in the same blue around
    /// the bar, and an amber ring at the meet point.
    /// </summary>
    private void DrawScopePreviewMarks(
        SKCanvas canvas,
        MapViewport vp,
        IReadOnlyList<AircraftModel> aircraft,
        AircraftModel? selectedAircraft,
        ScopePreview? preview
    )
    {
        if (preview is null)
        {
            return;
        }

        if ((preview.RingCallsign is { } callsign) && (aircraft.FirstOrDefault(ac => ac.Callsign == callsign) is { } ringed))
        {
            (float x, float y) = vp.LatLonToScreen(ringed.Position.Lat, ringed.Position.Lon);
            float pxPerFt = (float)(vp.Zoom * 5000.0 / FeetPerDegLat);
            float radius = ScopeRingRadius(ringed, pxPerFt, ringed == selectedAircraft);
            StrokeCircle(canvas, x, y, radius, 3.2f, ScopeHighlightColor);
            StrokeCircle(canvas, x, y, radius + ScopeOuterRingGapPx, 1.6f, ScopeHighlightColor.WithAlpha(128));
        }

        if (preview.BarPoint is { } bar)
        {
            (float x, float y) = vp.LatLonToScreen(bar.Lat, bar.Lon);
            _scopeMarkPaint.Color = ScopeHighlightColor;
            _scopeMarkPaint.StrokeWidth = 3.2f;
            var box = SKRect.Create(x - (ScopeBarBoxWidthPx / 2), y - (ScopeBarBoxHeightPx / 2), ScopeBarBoxWidthPx, ScopeBarBoxHeightPx);
            canvas.DrawRoundRect(box, 6, 6, _scopeMarkPaint);
        }

        if (preview.MeetPoint is { } meet)
        {
            (float x, float y) = vp.LatLonToScreen(meet.Lat, meet.Lon);
            StrokeCircle(canvas, x, y, ScopeMeetRingRadiusPx, 3.2f, ScopeMeetColor);
        }
    }

    /// <summary>
    /// The radius of the inner ring around <paramref name="ac"/>: <see cref="ScopeRingMarginPx"/> beyond the larger of the
    /// half length and half wingspan its symbol is drawn at (<see cref="DrawAircraft"/>, scaled up when selected), and never
    /// under <see cref="ScopeRingMinRadiusPx"/>.
    /// </summary>
    private static float ScopeRingRadius(AircraftModel ac, float pxPerFt, bool isSelected)
    {
        (float halfLengthPx, float halfWidthPx) = ComputeAircraftPixelSize(FaaAircraftDatabase.Get(ac.AircraftType), pxPerFt);
        float scale = isSelected ? SelectedScaleFactor : 1f;
        return MathF.Max(ScopeRingMinRadiusPx, (MathF.Max(halfLengthPx, halfWidthPx) * scale) + ScopeRingMarginPx);
    }

    private void StrokeCircle(SKCanvas canvas, float x, float y, float radius, float strokeWidth, SKColor color)
    {
        _scopeMarkPaint.Color = color;
        _scopeMarkPaint.StrokeWidth = strokeWidth;
        canvas.DrawCircle(x, y, radius, _scopeMarkPaint);
    }

    private void DrawPreviewRoute(SKCanvas canvas, MapViewport vp, GroundLayoutDto layout, TaxiRoute? route) =>
        DrawRoute(canvas, vp, layout, route, _previewRoutePaint);

    private void DrawShownTaxiRoutes(SKCanvas canvas, MapViewport vp, GroundLayoutDto layout, IReadOnlyList<ShownTaxiRouteEntry>? entries)
    {
        if (entries is null)
        {
            return;
        }

        foreach (ShownTaxiRouteEntry entry in entries)
        {
            int colorIdx = Array.IndexOf(TaxiRouteColorValues, entry.Color);
            if (colorIdx < 0)
            {
                colorIdx = 0;
            }

            DrawRoute(canvas, vp, layout, entry.Route, _shownTaxiRoutePaints[colorIdx]);
        }
    }

    private void DrawDrawHoverPreview(SKCanvas canvas, MapViewport vp, GroundLayoutDto layout, TaxiRoute? hoverRoute) =>
        DrawRoute(canvas, vp, layout, hoverRoute, _drawHoverPreviewPaint);

    private void DrawDrawnRoute(
        SKCanvas canvas,
        MapViewport vp,
        GroundLayoutDto layout,
        TaxiRoute? drawnRoute,
        IReadOnlyList<int>? waypoints,
        IReadOnlyList<PushWaypointMark>? pushMarks
    )
    {
        DrawRoute(canvas, vp, layout, drawnRoute, _drawnRoutePaint);

        if (pushMarks is not null)
        {
            DrawPushWaypointMarkers(canvas, vp, pushMarks);
            return;
        }

        if (waypoints is null || waypoints.Count == 0 || layout.Nodes.Count == 0)
        {
            return;
        }

        var nodePositions = new Dictionary<int, (float X, float Y)>();
        foreach (GroundNodeDto node in layout.Nodes)
        {
            nodePositions[node.Id] = vp.LatLonToScreen(node.Latitude, node.Longitude);
        }

        for (int i = 0; i < waypoints.Count; i++)
        {
            if (!nodePositions.TryGetValue(waypoints[i], out (float X, float Y) pos))
            {
                continue;
            }

            canvas.DrawCircle(pos.X, pos.Y, 8f, _waypointMarkerPaint);
            canvas.DrawText($"{i + 1}", pos.X, pos.Y + _waypointTextFont.Size / 3f, SKTextAlign.Center, _waypointTextFont, _waypointTextPaint);
        }
    }

    /// <summary>
    /// Draws a push route's numbered point markers where the points lie — a marked point is not a graph node, so the
    /// marker's own position is used, never a node lookup. A marked point with a facing carries a short tick pointing
    /// the way the nose will end up; a point whose leg is forced carries a <c>PUSH</c> or <c>PULL</c> label beside it
    /// in that motion's leg colour. Unforced points carry no label.
    /// </summary>
    private void DrawPushWaypointMarkers(SKCanvas canvas, MapViewport vp, IReadOnlyList<PushWaypointMark> marks)
    {
        const float facingTickPx = 12f;
        const float labelGapPx = 4f;
        const float labelPadPx = 2f;

        for (int i = 0; i < marks.Count; i++)
        {
            PushWaypointMark mark = marks[i];
            (float x, float y) = vp.LatLonToScreen(mark.Position.Lat, mark.Position.Lon);

            if (mark.FacingTrueDeg is { } facingDeg && ScreenDirection(vp, mark.Position, facingDeg, (x, y)) is { } dir)
            {
                canvas.DrawLine(
                    x + (dir.X * PushMarkerRadiusPx),
                    y + (dir.Y * PushMarkerRadiusPx),
                    x + (dir.X * (PushMarkerRadiusPx + facingTickPx)),
                    y + (dir.Y * (PushMarkerRadiusPx + facingTickPx)),
                    _facingTickPaint
                );
            }

            float baseline = DrawPushMarker(canvas, x, y, i + 1);

            if (mark.ForcedKind is { } kind)
            {
                string label = kind == PushbackLegKind.Push ? "PUSH" : "PULL";
                float left = x + PushMarkerRadiusPx + labelGapPx;
                float width = _waypointTextFont.MeasureText(label);
                float top = y - (_waypointTextFont.Size / 2f) - labelPadPx;
                float bottom = y + (_waypointTextFont.Size / 2f) + labelPadPx;
                canvas.DrawRect(SKRect.Create(left - labelPadPx, top, width + (2f * labelPadPx), bottom - top), _labelBgPaint);
                _forcedLegLabelPaint.Color = kind == PushbackLegKind.Push ? PushLegColor : PullLegColor;
                canvas.DrawText(label, left, baseline, SKTextAlign.Left, _waypointTextFont, _forcedLegLabelPaint);
            }
        }
    }

    /// <summary>The radius, in pixels, of a push-route point's numbered marker.</summary>
    private const float PushMarkerRadiusPx = 8f;

    /// <summary>Draws one push-route point's numbered marker centred on the screen point.</summary>
    /// <returns>The baseline its number was drawn on, for a label drawn beside it.</returns>
    private float DrawPushMarker(SKCanvas canvas, float x, float y, int number)
    {
        canvas.DrawCircle(x, y, PushMarkerRadiusPx, _waypointMarkerPaint);
        float baseline = y + (_waypointTextFont.Size / 3f);
        canvas.DrawText($"{number}", x, baseline, SKTextAlign.Center, _waypointTextFont, _waypointTextPaint);
        return baseline;
    }

    /// <summary>
    /// Draws the marked point a Shift+drag is placing, before its release: the numbered marker where the press landed,
    /// as a placed marked point's, and a facing arrow from the marker to the cursor — the facing the release will give it.
    /// </summary>
    public void DrawPendingPushPoint(SKCanvas canvas, MapViewport vp, PendingPushPoint? pending)
    {
        if (pending is not { } p)
        {
            return;
        }

        (float x, float y) = vp.LatLonToScreen(p.Point.Lat, p.Point.Lon);
        (float cx, float cy) = vp.LatLonToScreen(p.Cursor.Lat, p.Cursor.Lon);
        float dx = cx - x;
        float dy = cy - y;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        if (length > PushMarkerRadiusPx)
        {
            (float X, float Y) from = (x + (dx / length * PushMarkerRadiusPx), y + (dy / length * PushMarkerRadiusPx));
            canvas.DrawLine(from.X, from.Y, cx, cy, _facingTickPaint);
            DrawLegArrowHead(canvas, from, (cx, cy), _facingTickPaint);
        }

        DrawPushMarker(canvas, x, y, p.Number);
    }

    /// <summary>
    /// The unit screen direction of a true bearing at a point, found by projecting a short way along it, so the
    /// viewport's own rotation and scale apply. Null when the projection lands on the same pixel.
    /// </summary>
    private static (float X, float Y)? ScreenDirection(MapViewport vp, LatLon from, double trueDeg, (float X, float Y) fromScreen)
    {
        const double probeNm = 0.01;

        LatLon ahead = GeoMath.ProjectPoint(from, new TrueHeading(trueDeg), probeNm);
        (float ax, float ay) = vp.LatLonToScreen(ahead.Lat, ahead.Lon);
        float dx = ax - fromScreen.X;
        float dy = ay - fromScreen.Y;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        return length < 1e-3f ? null : (dx / length, dy / length);
    }

    /// <summary>
    /// Draws a planned tug move: each move's flown path, as the planner sampled it, with an arrowhead where the
    /// move ends and a filled dot where the tug stops and reverses. These are free-space paths
    /// (docs/ground/pushback.md), so they never touch the ground graph the taxi overlays walk. The colour says
    /// whether the tug reverses the aircraft tail-first (push) or tows it nose-first (pull).
    /// </summary>
    private static void DrawPushLegs(SKCanvas canvas, MapViewport vp, TugPlan? plan, SKPaint pushPaint, SKPaint pullPaint, SKPaint dotPaint)
    {
        const float reversalDotRadiusPx = 5f;

        if (plan is null)
        {
            return;
        }

        foreach (TugMoveTrace trace in plan.Moves)
        {
            if (trace.Samples.Count == 0)
            {
                continue;
            }

            var screen = new List<(float X, float Y)>(trace.Samples.Count);
            foreach (PushbackPose sample in trace.Samples)
            {
                screen.Add(vp.LatLonToScreen(sample.Position.Lat, sample.Position.Lon));
            }

            SKPaint paint = trace.Move.Kind == PushbackLegKind.Push ? pushPaint : pullPaint;
            using var path = new SKPath();
            path.MoveTo(screen[0].X, screen[0].Y);
            for (int i = 1; i < screen.Count; i++)
            {
                path.LineTo(screen[i].X, screen[i].Y);
            }

            canvas.DrawPath(path, paint);
            DrawLegArrowHead(canvas, ArrowAnchor(screen), screen[^1], paint);

            // A dwell before the move is a stop-and-reverse: the tug changes direction here.
            if (trace.Move.DwellBefore)
            {
                dotPaint.Color = paint.Color;
                canvas.DrawCircle(screen[0].X, screen[0].Y, reversalDotRadiusPx, dotPaint);
            }
        }
    }

    /// <summary>
    /// The point the arrowhead at the end of a sampled path takes its direction from: the last sample far enough
    /// back for the head to have a direction at all. The samples are about 5 ft apart, so the neighbouring one is
    /// a pixel or two away at most ground-view zooms and would leave the arrowhead pointing at noise.
    /// </summary>
    private static (float X, float Y) ArrowAnchor(List<(float X, float Y)> screen)
    {
        const float minAnchorPx = 12f;

        (float X, float Y) end = screen[^1];
        for (int i = screen.Count - 2; i >= 0; i--)
        {
            float dx = end.X - screen[i].X;
            float dy = end.Y - screen[i].Y;
            if (((dx * dx) + (dy * dy)) >= (minAnchorPx * minAnchorPx))
            {
                return screen[i];
            }
        }

        return screen[0];
    }

    /// <summary>Two strokes back off the target end of a leg, forming an arrowhead in the leg's direction.</summary>
    private static void DrawLegArrowHead(SKCanvas canvas, (float X, float Y) from, (float X, float Y) to, SKPaint paint)
    {
        const float headLengthPx = 12f;
        const float headHalfAngleRad = 0.45f;

        float dx = to.X - from.X;
        float dy = to.Y - from.Y;
        if (((dx * dx) + (dy * dy)) < (headLengthPx * headLengthPx))
        {
            return;
        }

        float back = MathF.Atan2(dy, dx) + MathF.PI;
        for (int side = -1; side <= 1; side += 2)
        {
            float angle = back + (side * headHalfAngleRad);
            canvas.DrawLine(to.X, to.Y, to.X + (headLengthPx * MathF.Cos(angle)), to.Y + (headLengthPx * MathF.Sin(angle)), paint);
        }
    }

    private static void DrawRoute(SKCanvas canvas, MapViewport vp, GroundLayoutDto layout, TaxiRoute? route, SKPaint paint)
    {
        if (route is null)
        {
            return;
        }

        foreach (SKPoint[] line in RoutePolylines(vp, layout, route))
        {
            if (line.Length == 2)
            {
                canvas.DrawLine(line[0], line[1], paint);
                continue;
            }

            using var path = new SKPath();
            path.AddPoly(line, close: false);
            canvas.DrawPath(path, paint);
        }
    }

    /// <summary>
    /// The lines <paramref name="route"/> is drawn as, in canvas units, one per segment: its two ends, with a bent edge's
    /// points or a turn's curve between them. What asks where a route runs reads the same lines the drawing does.
    /// </summary>
    internal static List<SKPoint[]> RoutePolylines(MapViewport vp, GroundLayoutDto layout, TaxiRoute route)
    {
        var nodeScreenPos = new Dictionary<int, (float X, float Y)>();
        foreach (GroundNodeDto node in layout.Nodes)
        {
            nodeScreenPos[node.Id] = vp.LatLonToScreen(node.Latitude, node.Longitude);
        }

        List<SKPoint[]> lines = [];
        foreach (TaxiRouteSegment seg in route.Segments)
        {
            (float X, float Y) from = RouteSegmentEndpoint(vp, nodeScreenPos, seg.FromNodeId, seg.Edge.FromNode);
            (float X, float Y) to = RouteSegmentEndpoint(vp, nodeScreenPos, seg.ToNodeId, seg.Edge.ToNode);
            IEnumerable<(float X, float Y)> between = PointsBetween(seg.Edge.Edge).Select(p => vp.LatLonToScreen(p.Lat, p.Lon));
            lines.Add([new SKPoint(from.X, from.Y), .. between.Select(p => new SKPoint(p.X, p.Y)), new SKPoint(to.X, to.Y)]);
        }

        return lines;
    }

    /// <summary>The points an edge is drawn through between its ends: a turn's curve in steps, a bent edge's own points.</summary>
    private static IEnumerable<(double Lat, double Lon)> PointsBetween(IGroundEdge edge)
    {
        const int steps = 16;
        if (edge is GroundArc arc)
        {
            CubicBezier bezier = arc.ToBezier();
            return Enumerable.Range(1, steps - 1).Select(step => bezier.Evaluate((double)step / steps));
        }

        return (edge is GroundEdge straight) ? straight.IntermediatePoints : [];
    }

    /// <summary>Whether <paramref name="line"/> runs through <paramref name="area"/>, touching its border included.</summary>
    internal static bool RunsThrough(SKPoint[] line, Rect area)
    {
        for (int index = 1; index < line.Length; index++)
        {
            SKPoint from = line[index - 1];
            SKPoint along = line[index] - from;
            // The stretch of the segment, 0 to 1 along it, inside the area's columns and inside its rows.
            (double Enter, double Exit) x = Inside(from.X, along.X, area.Left, area.Right);
            (double Enter, double Exit) y = Inside(from.Y, along.Y, area.Top, area.Bottom);
            if (Math.Max(x.Enter, y.Enter) <= Math.Min(x.Exit, y.Exit))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The part of the way from <paramref name="from"/> by <paramref name="delta"/>, as fractions of it from 0 to 1, that lies
    /// between <paramref name="low"/> and <paramref name="high"/>; an entry after the exit when none does.
    /// </summary>
    private static (double Enter, double Exit) Inside(double from, double delta, double low, double high)
    {
        if (delta == 0)
        {
            return ((from >= low) && (from <= high)) ? (0, 1) : (1, 0);
        }

        double toLow = (low - from) / delta;
        double toHigh = (high - from) / delta;
        return (Math.Max(0, Math.Min(toLow, toHigh)), Math.Min(1, Math.Max(toLow, toHigh)));
    }

    /// <summary>
    /// Screen position of one route-segment endpoint. An id the layout holds is projected from its node
    /// table; a <see cref="VirtualNode"/> endpoint — the approach leg from the aircraft to its route's
    /// first node, or a ramp-lane cut — is not in that table, so the segment's own node reference supplies
    /// the position. Resolving from the table alone drops those legs and the overlay skips the free-space
    /// drive the aircraft is actually making.
    /// </summary>
    internal static (float X, float Y) RouteSegmentEndpoint(
        MapViewport vp,
        IReadOnlyDictionary<int, (float X, float Y)> nodeScreenPos,
        int nodeId,
        GroundNode node
    ) => nodeScreenPos.TryGetValue(nodeId, out (float X, float Y) pos) ? pos : vp.LatLonToScreen(node.Position.Lat, node.Position.Lon);

    private void DrawNodes(
        SKCanvas canvas,
        MapViewport vp,
        GroundLayoutDto layout,
        int? hoveredNodeId,
        bool showDebugInfo,
        GroundFilterMode showHoldShort,
        GroundFilterMode showParking,
        GroundFilterMode showSpot
    )
    {
        // Pre-build node→taxiway screen angle map for hold short bar rendering
        var holdShortAngles = new Dictionary<int, float>();
        if (showHoldShort != GroundFilterMode.Off)
        {
            foreach (GroundEdgeDto edge in layout.Edges)
            {
                ComputeHoldShortAngle(holdShortAngles, vp, layout, edge, edge.FromNodeId);
                ComputeHoldShortAngle(holdShortAngles, vp, layout, edge, edge.ToNodeId);
            }

            // A runway-edge bar has no taxiway edge, only the centreline of the runway it is painted on: its bar lies across
            // that runway. Every bar with a taxiway edge already has its angle, so only those bars take one here.
            foreach (GroundEdgeDto edge in layout.Edges.Where(e => e.IsRunway))
            {
                StoreHoldShortAngle(holdShortAngles, vp, layout, edge, edge.FromNodeId);
                StoreHoldShortAngle(holdShortAngles, vp, layout, edge, edge.ToNodeId);
            }
        }

        // Pre-build node→connected taxiway names for hover tooltips
        var nodeEdgeNames = new Dictionary<int, List<string>>();
        foreach (GroundEdgeDto edge in layout.Edges)
        {
            if (edge.IsRunway || edge.IsRamp)
            {
                continue;
            }

            AddEdgeName(nodeEdgeNames, edge.FromNodeId, edge.TaxiwayName);
            AddEdgeName(nodeEdgeNames, edge.ToNodeId, edge.TaxiwayName);
        }

        if (layout.Arcs is not null)
        {
            foreach (GroundArcDto arc in layout.Arcs)
            {
                foreach (string name in arc.TaxiwayNames)
                {
                    if (name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    AddEdgeName(nodeEdgeNames, arc.FromNodeId, name);
                    AddEdgeName(nodeEdgeNames, arc.ToNodeId, name);
                }
            }
        }

        float pxPerFt = (float)(vp.Zoom * 5000.0 / FeetPerDegLat);

        foreach (GroundNodeDto node in layout.Nodes)
        {
            (float sx, float sy) = vp.LatLonToScreen(node.Latitude, node.Longitude);
            bool isHovered = hoveredNodeId == node.Id;

            if (node.Type == "RunwayHoldShort")
            {
                bool drawIcon = showHoldShort != GroundFilterMode.Off || isHovered;
                if (drawIcon)
                {
                    DrawHoldShortBar(canvas, sx, sy, holdShortAngles.GetValueOrDefault(node.Id, 0f), pxPerFt);
                }

                if (node.RunwayId is not null)
                {
                    if (isHovered)
                    {
                        List<string> twyNames = ResolveNearbyTaxiwayNames(node.Id, layout, nodeEdgeNames);
                        string hsLabel = $"HS {RunwayIdentifier.ToDisplayDesignator(node.RunwayId)}";
                        string[] lines = twyNames.Count > 0 ? [hsLabel, string.Join("/", twyNames)] : [hsLabel];
                        _labelCandidates.Add(
                            new LabelCandidate(
                                lines,
                                sx + 12,
                                sy - 14,
                                LabelPriority.Hovered,
                                new TextStyle(_nodeLabelFont, _nodeLabelPaint),
                                SKTextAlign.Left,
                                new SKColor(255, 255, 255)
                            )
                        );
                    }
                    else if (showHoldShort == GroundFilterMode.LabelsAndIcons)
                    {
                        _labelCandidates.Add(
                            new LabelCandidate(
                                [$"HS {RunwayIdentifier.ToDisplayDesignator(node.RunwayId)}"],
                                sx + 5,
                                sy - 3,
                                LabelPriority.HoldShort,
                                new TextStyle(_nodeLabelFont, _nodeLabelPaint),
                                SKTextAlign.Left,
                                null
                            )
                        );
                    }
                }
            }
            else if (node.Type is "Parking" or "Helipad" or "Spot")
            {
                GroundFilterMode mode = node.Type == "Spot" ? showSpot : showParking;
                bool drawIcon = mode != GroundFilterMode.Off || isHovered;

                if (drawIcon)
                {
                    _nodePaint.Color = node.Type switch
                    {
                        "Parking" => NodeParking,
                        "Helipad" => NodeHelipad,
                        _ => NodeSpot,
                    };

                    float radius = node.Type switch
                    {
                        "Parking" => 4f,
                        "Helipad" => 5f,
                        _ => 2.5f,
                    };

                    canvas.DrawCircle(sx, sy, radius, _nodePaint);

                    if (node.Type == "Helipad")
                    {
                        _nodeLabelPaint.Color = NodeHelipad;
                        canvas.DrawText("H", sx - 3, sy + 3, SKTextAlign.Left, _nodeLabelFont, _nodeLabelPaint);
                    }
                }

                if (!showDebugInfo && node.Name is not null)
                {
                    if (isHovered)
                    {
                        // Lead the hover tooltip with the token that references this node in a command —
                        // $spot / @parking (the prefixes TAXI/PUSH/WARPG accept) — so a controller can
                        // read straight off the map how to route or warp to it.
                        string[] lines = BuildHoverLines(CommandTokenFor(node.Type, node.Name), node.Id, nodeEdgeNames);
                        _labelCandidates.Add(
                            new LabelCandidate(
                                lines,
                                sx + 12,
                                sy - 14,
                                LabelPriority.Hovered,
                                new TextStyle(_nodeLabelFont, _nodeLabelPaint),
                                SKTextAlign.Left,
                                new SKColor(255, 255, 255)
                            )
                        );
                    }
                    else if (mode == GroundFilterMode.LabelsAndIcons)
                    {
                        _labelCandidates.Add(
                            new LabelCandidate(
                                [node.Name],
                                sx + 5,
                                sy - 3,
                                LabelPriority.ParkingSpot,
                                new TextStyle(_nodeLabelFont, _nodeLabelPaint),
                                SKTextAlign.Left,
                                null
                            )
                        );
                    }
                }
            }
            else
            {
                // Intersection nodes — always drawn
                _nodePaint.Color = NodeIntersection;
                canvas.DrawCircle(sx, sy, 2.5f, _nodePaint);

                if (isHovered && nodeEdgeNames.TryGetValue(node.Id, out List<string>? twyNames) && twyNames.Count > 0)
                {
                    _labelCandidates.Add(
                        new LabelCandidate(
                            [string.Join("/", twyNames)],
                            sx + 12,
                            sy - 14,
                            LabelPriority.Hovered,
                            new TextStyle(_nodeLabelFont, _nodeLabelPaint),
                            SKTextAlign.Left,
                            new SKColor(255, 255, 255)
                        )
                    );
                }
            }

            if (isHovered)
            {
                canvas.DrawCircle(sx, sy, 8f, _hoverPaint);
            }
        }
    }

    private static void AddEdgeName(Dictionary<int, List<string>> map, int nodeId, string name)
    {
        if (!map.TryGetValue(nodeId, out List<string>? list))
        {
            list = [];
            map[nodeId] = list;
        }

        if (!list.Contains(name))
        {
            list.Add(name);
        }
    }

    /// <summary>
    /// For hold-short nodes, finds taxiway names by looking at direct edges first,
    /// then one hop through RAMP edges to reach named taxiways.
    /// </summary>
    private static List<string> ResolveNearbyTaxiwayNames(int nodeId, GroundLayoutDto layout, Dictionary<int, List<string>> nodeEdgeNames)
    {
        // Direct taxiway edges on this node
        if (nodeEdgeNames.TryGetValue(nodeId, out List<string>? direct) && direct.Count > 0)
        {
            return direct;
        }

        // One hop: find neighbors via any edge or arc, then check their taxiway names
        var result = new List<string>();
        foreach (GroundEdgeDto edge in layout.Edges)
        {
            int neighborId;
            if (edge.FromNodeId == nodeId)
            {
                neighborId = edge.ToNodeId;
            }
            else if (edge.ToNodeId == nodeId)
            {
                neighborId = edge.FromNodeId;
            }
            else
            {
                continue;
            }

            AddNeighborNames(result, neighborId, nodeEdgeNames);
        }

        if (layout.Arcs is not null)
        {
            foreach (GroundArcDto arc in layout.Arcs)
            {
                int neighborId;
                if (arc.FromNodeId == nodeId)
                {
                    neighborId = arc.ToNodeId;
                }
                else if (arc.ToNodeId == nodeId)
                {
                    neighborId = arc.FromNodeId;
                }
                else
                {
                    continue;
                }

                AddNeighborNames(result, neighborId, nodeEdgeNames);
            }
        }

        return result;
    }

    private static void AddNeighborNames(List<string> result, int neighborId, Dictionary<int, List<string>> nodeEdgeNames)
    {
        if (nodeEdgeNames.TryGetValue(neighborId, out List<string>? neighborNames))
        {
            foreach (string name in neighborNames)
            {
                if (!result.Contains(name))
                {
                    result.Add(name);
                }
            }
        }
    }

    private static string[] BuildHoverLines(string primaryLabel, int nodeId, Dictionary<int, List<string>> nodeEdgeNames)
    {
        if (!nodeEdgeNames.TryGetValue(nodeId, out List<string>? twyNames) || twyNames.Count == 0)
        {
            return [primaryLabel];
        }

        return [primaryLabel, string.Join("/", twyNames)];
    }

    /// <summary>
    /// The command token that references a ground node by name: <c>$name</c> for a taxi spot,
    /// <c>@name</c> for parking or a helipad — the <c>$</c>/<c>@</c> prefixes TAXI/PUSH/WARPG accept
    /// (a helipad resolves through the same <c>@</c> path as parking).
    /// </summary>
    internal static string CommandTokenFor(string nodeType, string name) => (nodeType == "Spot" ? "$" : "@") + name;

    /// <summary>
    /// Computes the screen-space angle (radians) of the taxiway edge at a hold-short node.
    /// Uses screen coordinates so rotation is handled correctly.
    /// </summary>
    private static void ComputeHoldShortAngle(Dictionary<int, float> angles, MapViewport vp, GroundLayoutDto layout, GroundEdgeDto edge, int nodeId)
    {
        if (angles.ContainsKey(nodeId))
        {
            return;
        }

        // Only use non-runway edges so the bar is perpendicular to the taxiway, not the runway
        if (edge.IsRunway)
        {
            return;
        }

        StoreHoldShortAngle(angles, vp, layout, edge, nodeId);
    }

    /// <summary>
    /// Stores the screen-space angle (radians) of <paramref name="edge"/> at the hold-short node <paramref name="nodeId"/>,
    /// unless the node already has one or is not a hold short.
    /// </summary>
    private static void StoreHoldShortAngle(Dictionary<int, float> angles, MapViewport vp, GroundLayoutDto layout, GroundEdgeDto edge, int nodeId)
    {
        if (angles.ContainsKey(nodeId))
        {
            return;
        }

        GroundNodeDto? node = layout.Nodes.Find(n => n.Id == nodeId);
        if (node is null || node.Type != "RunwayHoldShort")
        {
            return;
        }

        int otherId = edge.FromNodeId == nodeId ? edge.ToNodeId : edge.FromNodeId;
        GroundNodeDto? other = layout.Nodes.Find(n => n.Id == otherId);
        if (other is null)
        {
            return;
        }

        (float nx, float ny) = vp.LatLonToScreen(node.Latitude, node.Longitude);
        (float ox, float oy) = vp.LatLonToScreen(other.Latitude, other.Longitude);
        float angle = MathF.Atan2(oy - ny, ox - nx);
        angles[nodeId] = angle;
    }

    /// <summary>Real-world half-width of the hold short bar in feet (~60 ft total, typical taxiway width).</summary>
    private const float HoldShortHalfWidthFt = 30f;

    /// <summary>Minimum half-length in pixels so bars remain visible when zoomed out.</summary>
    private const float MinHoldShortHalfPx = 5f;

    /// <summary>Minimum stroke width in pixels for hold short bars.</summary>
    private const float MinHoldShortStrokePx = 1.5f;

    /// <summary>Hold short bar stroke width in feet (≈1 ft painted line).</summary>
    private const float HoldShortStrokeWidthFt = 1.5f;

    private void DrawHoldShortBar(SKCanvas canvas, float sx, float sy, float taxiwayAngleRad, float pxPerFt)
    {
        float halfLen = MathF.Max(HoldShortHalfWidthFt * pxPerFt, MinHoldShortHalfPx);
        // Perpendicular to the taxiway direction
        float perpAngle = taxiwayAngleRad + MathF.PI / 2f;
        float dx = halfLen * MathF.Cos(perpAngle);
        float dy = halfLen * MathF.Sin(perpAngle);

        _holdShortBarPaint.Color = _holdShortColor;
        _holdShortBarPaint.StrokeWidth = MathF.Max(HoldShortStrokeWidthFt * pxPerFt, MinHoldShortStrokePx);
        canvas.DrawLine(sx - dx, sy - dy, sx + dx, sy + dy, _holdShortBarPaint);
    }

    /// <summary>Minimum triangle half-length in pixels (ensures visibility when zoomed out).</summary>
    private const float MinAircraftPx = 8f;

    /// <summary>
    /// The user-selected aircraft can have a slight scale-up for visual emphasis.
    /// Disabled for now.
    /// </summary>
    private const float SelectedScaleFactor = 1.0f;

    /// <summary>Fallback dimensions when FAA ACD data is unavailable (small GA aircraft).</summary>
    private const float FallbackLengthFt = 60f;
    private const float FallbackWingspanFt = 50f;

    /// <summary>Feet per degree of latitude (constant).</summary>
    private const double FeetPerDegLat = 364_567.2;

    /// <summary>
    /// Draws every aircraft symbol: a helicopter or fixed-wing silhouette scaled to the type's FAA ACD
    /// dimensions. A fixed-wing aircraft on the ground with a towbar heading also gets its tug drawn —
    /// towbar and tug body out from the nose gear (<see cref="DrawTug"/>).
    /// </summary>
    public void DrawAircraft(SKCanvas canvas, MapViewport vp, IReadOnlyList<AircraftModel> aircraft, AircraftModel? selectedAircraft)
    {
        // Pixels per foot at current zoom (latitude direction, no cosine correction needed for small areas)
        float pxPerFt = (float)(vp.Zoom * 5000.0 / FeetPerDegLat);

        foreach (AircraftModel ac in aircraft)
        {
            (float sx, float sy) = vp.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);
            bool isSelected = ac == selectedAircraft;
            bool isAirborne = !ac.IsOnGround;

            SKPaint paint = ac.IsLiveTraffic ? _shadowAircraftPaint : _aircraftPaint;
            paint.Color = ac.LiveTrafficStale ? _aircraftColor.WithAlpha(TargetColors.StaleAlpha) : _aircraftColor;

            // One FAA lookup per aircraft: the silhouette, the rotor and the tug all read the same record.
            FaaAircraftRecord? record = FaaAircraftDatabase.Get(ac.AircraftType);
            (float lengthPx, float widthPx) = ComputeAircraftPixelSize(record, pxPerFt);
            if (isSelected)
            {
                lengthPx *= SelectedScaleFactor;
                widthPx *= SelectedScaleFactor;
            }

            bool isHeli = AircraftCategorization.Categorize(ac.AircraftType) == AircraftCategory.Helicopter;
            float headingDeg = (float)(ac.Heading.Degrees - vp.RotationDeg);

            if (isHeli)
            {
                float rotorPx = ComputeRotorPixelRadius(record, pxPerFt);
                DrawHelicopterSilhouette(canvas, sx, sy, headingDeg, lengthPx, widthPx, rotorPx, paint);
            }
            else
            {
                DrawFixedWingSilhouette(canvas, sx, sy, headingDeg, lengthPx, widthPx, paint);

                if ((!isAirborne) && (ac.TowbarHeading is { } towbar) && ((TugLengthFt * pxPerFt) >= MinTugPx))
                {
                    var pose = new TugDrawPose(
                        new SKPoint(sx, sy),
                        AircraftLengthFt(record),
                        headingDeg,
                        (float)(towbar.Degrees - vp.RotationDeg),
                        pxPerFt
                    );
                    DrawTug(canvas, in pose, paint);
                }
            }
        }
    }

    /// <summary>
    /// Nose-to-tail length in feet from the type's FAA ACD record, falling back to
    /// <see cref="FallbackLengthFt"/> when the type is unknown or carries no length.
    /// </summary>
    public static float AircraftLengthFt(FaaAircraftRecord? record) => record?.LengthFt is { } len ? (float)len : FallbackLengthFt;

    /// <summary>
    /// Returns (halfLengthPx, halfWidthPx) for the aircraft silhouette.
    /// Uses FAA ACD dimensions when available, otherwise category fallbacks.
    /// Clamps to <see cref="MinAircraftPx"/> so aircraft remain visible when zoomed out.
    /// </summary>
    private static (float HalfLengthPx, float HalfWidthPx) ComputeAircraftPixelSize(FaaAircraftRecord? record, float pxPerFt)
    {
        float lengthFt = AircraftLengthFt(record);
        float wingspanFt = FallbackWingspanFt;

        if (record?.WingspanFt is { } ws)
        {
            wingspanFt = (float)ws;
        }

        float halfLenPx = MathF.Max(lengthFt * 0.5f * pxPerFt, MinAircraftPx);
        float halfWsPx = MathF.Max(wingspanFt * 0.5f * pxPerFt, MinAircraftPx * (wingspanFt / lengthFt));
        return (halfLenPx, halfWsPx);
    }

    /// <summary>Fallback rotor diameter when FAA ACD data is unavailable (medium helicopter).</summary>
    private const float FallbackRotorDiameterFt = 40f;

    private static float ComputeRotorPixelRadius(FaaAircraftRecord? record, float pxPerFt)
    {
        float diameterFt = FallbackRotorDiameterFt;
        if (record?.RotorDiameterFt is { } rd)
        {
            diameterFt = (float)rd;
        }

        return MathF.Max(diameterFt * 0.5f * pxPerFt, MinAircraftPx);
    }

    /// <summary>
    /// Draws a top-down fixed-wing aircraft silhouette centered at (cx, cy).
    /// The silhouette spans exactly nose-to-tail = 2 * halfLength and wingtip-to-wingtip = 2 * halfWidth.
    /// Fuselage, swept wings, and horizontal stabilizer are drawn as a single filled path.
    /// </summary>
    private static void DrawFixedWingSilhouette(
        SKCanvas canvas,
        float cx,
        float cy,
        float headingDeg,
        float halfLength,
        float halfWidth,
        SKPaint paint
    )
    {
        // All coordinates in normalized space: X = along heading (-1 = tail, +1 = nose), Y = lateral (-1 = left, +1 = right).
        // Scaled by halfLength (X) and halfWidth (Y), then rotated and translated.

        // Fuselage width as fraction of wingspan
        float fuseW = 0.08f;

        // --- Build the silhouette path in normalized coords ---
        // We trace clockwise starting from the nose.
        // Nose tip
        SKPoint[] pts =
        [
            // Nose cone
            new(1.0f, 0f),
            // Fuselage widens
            new(0.7f, fuseW),
            // Wing leading edge root
            new(0.25f, fuseW),
            // Wing tip leading edge (swept back)
            new(0.05f, 1.0f),
            // Wing tip trailing edge
            new(-0.15f, 0.85f),
            // Wing trailing edge root
            new(-0.15f, fuseW),
            // Fuselage continues aft
            new(-0.6f, fuseW),
            // Horizontal stabilizer tip leading edge
            new(-0.7f, 0.4f),
            // Horizontal stabilizer tip trailing edge
            new(-0.9f, 0.35f),
            // Tail tip
            new(-0.95f, fuseW),
            // Tail end center
            new(-1.0f, 0f),
            // Mirror: tail tip (left side)
            new(-0.95f, -fuseW),
            // Horizontal stabilizer tip trailing edge (left)
            new(-0.9f, -0.35f),
            // Horizontal stabilizer tip leading edge (left)
            new(-0.7f, -0.4f),
            // Fuselage continues aft (left)
            new(-0.6f, -fuseW),
            // Wing trailing edge root (left)
            new(-0.15f, -fuseW),
            // Wing tip trailing edge (left)
            new(-0.15f, -0.85f),
            // Wing tip leading edge (left)
            new(0.05f, -1.0f),
            // Wing leading edge root (left)
            new(0.25f, -fuseW),
            // Fuselage narrows toward nose (left)
            new(0.7f, -fuseW),
        ];

        DrawRotatedSilhouette(canvas, cx, cy, headingDeg, halfLength, halfWidth, pts, paint);
    }

    /// <summary>
    /// How far aft of the nose tip the nose gear sits, as a fraction of the aircraft's length. A judgement
    /// call: a B738's nose gear is roughly 15 ft behind the nose tip on a 129 ft airframe.
    /// </summary>
    public const float NoseGearSetbackFraction = 0.12f;

    /// <summary>Towbar length from the nose gear to the tug's hitch, feet. A judgement call.</summary>
    public const float TowbarLengthFt = 18f;

    /// <summary>Tug body length from the hitch aft, feet. A judgement call.</summary>
    public const float TugLengthFt = 15f;

    /// <summary>Tug body width, feet. A judgement call.</summary>
    public const float TugWidthFt = 8f;

    /// <summary>
    /// Below this on-screen tug length the tug is not drawn at all, so a zoomed-out field is not speckled
    /// with sub-pixel rigs. A judgement call.
    /// </summary>
    public const float MinTugPx = 4f;

    /// <summary>Width of the cab block as a fraction of the tug body width. A judgement call.</summary>
    private const float TugCabWidthFraction = 0.6f;

    /// <summary>Length of the cab block at the hitch end, as a fraction of the tug body length. A judgement call.</summary>
    private const float TugCabLengthFraction = 0.4f;

    /// <summary>Towbar stroke width in feet, and the floor it is clamped to in pixels. Judgement calls.</summary>
    private const float TowbarStrokeWidthFt = 1f;
    private const float MinTowbarStrokePx = 1.5f;

    /// <summary>
    /// Everything <see cref="DrawTug"/> needs to place a tug: the aircraft's screen reference point, the
    /// length that puts the nose gear ahead of it, the view-rotated aircraft and towbar headings, and the
    /// current zoom scale.
    /// </summary>
    private readonly record struct TugDrawPose(
        SKPoint ReferencePoint,
        float AircraftLengthFt,
        float AircraftHeadingDeg,
        float TowbarHeadingDeg,
        float PxPerFt
    );

    /// <summary>
    /// Draws the towbar and tug for an aircraft under tow: the towbar runs from the nose gear out along the
    /// towbar heading, and the tug body sits beyond it, cab end (driver facing the aircraft) at the hitch.
    /// Geometry is built in feet and scaled by the zoom, so the rig grows and shrinks with the airframe.
    /// </summary>
    private static void DrawTug(SKCanvas canvas, in TugDrawPose pose, SKPaint paint)
    {
        float noseGearPx = ((pose.AircraftLengthFt * 0.5f) - (pose.AircraftLengthFt * NoseGearSetbackFraction)) * pose.PxPerFt;
        float noseRad = (pose.AircraftHeadingDeg - 90f) * MathF.PI / 180f;
        float noseX = pose.ReferencePoint.X + (MathF.Cos(noseRad) * noseGearPx);
        float noseY = pose.ReferencePoint.Y + (MathF.Sin(noseRad) * noseGearPx);

        // Local tug frame: X out along the towbar (hitch at 0), Y lateral.
        float towbarRad = (pose.TowbarHeadingDeg - 90f) * MathF.PI / 180f;
        float cosT = MathF.Cos(towbarRad);
        float sinT = MathF.Sin(towbarRad);
        float cosP = MathF.Cos(towbarRad + (MathF.PI / 2f));
        float sinP = MathF.Sin(towbarRad + (MathF.PI / 2f));

        float hitchX = noseX + (cosT * TowbarLengthFt * pose.PxPerFt);
        float hitchY = noseY + (sinT * TowbarLengthFt * pose.PxPerFt);

        using SKPaint towbarPaint = paint.Clone();
        towbarPaint.Style = SKPaintStyle.Stroke;
        towbarPaint.StrokeWidth = MathF.Max(MinTowbarStrokePx, TowbarStrokeWidthFt * pose.PxPerFt);
        canvas.DrawLine(noseX, noseY, hitchX, hitchY, towbarPaint);

        float halfWidthPx = TugWidthFt * 0.5f * pose.PxPerFt;
        float cabHalfWidthPx = halfWidthPx * TugCabWidthFraction;
        float cabEndPx = TugLengthFt * TugCabLengthFraction * pose.PxPerFt;
        float tailPx = TugLengthFt * pose.PxPerFt;

        SKPoint[] bodyPts =
        [
            // Cab face at the hitch, then down the near side to the full-width body and around the tail.
            new(0f, -cabHalfWidthPx),
            new(0f, cabHalfWidthPx),
            new(cabEndPx, cabHalfWidthPx),
            new(cabEndPx, halfWidthPx),
            new(tailPx, halfWidthPx),
            new(tailPx, -halfWidthPx),
            new(cabEndPx, -halfWidthPx),
            new(cabEndPx, -cabHalfWidthPx),
        ];

        using var path = new SKPath();
        for (int i = 0; i < bodyPts.Length; i++)
        {
            float screenX = hitchX + (cosT * bodyPts[i].X) + (cosP * bodyPts[i].Y);
            float screenY = hitchY + (sinT * bodyPts[i].X) + (sinP * bodyPts[i].Y);

            if (i == 0)
            {
                path.MoveTo(screenX, screenY);
            }
            else
            {
                path.LineTo(screenX, screenY);
            }
        }

        path.Close();
        canvas.DrawPath(path, paint);
    }

    /// <summary>
    /// Draws a top-down helicopter silhouette centered at (cx, cy).
    /// Shows fuselage (oval body), tail boom, tail rotor disc, and main rotor disc.
    /// HalfLength/halfWidth define the fuselage; rotorRadius defines the main rotor disc.
    /// </summary>
    private static void DrawHelicopterSilhouette(
        SKCanvas canvas,
        float cx,
        float cy,
        float headingDeg,
        float halfLength,
        float halfWidth,
        float rotorRadius,
        SKPaint paint
    )
    {
        float rad = (headingDeg - 90) * MathF.PI / 180f;
        float cosH = MathF.Cos(rad);
        float sinH = MathF.Sin(rad);
        float cosP = MathF.Cos(rad + MathF.PI / 2f);
        float sinP = MathF.Sin(rad + MathF.PI / 2f);

        // --- Fuselage body (teardrop shape) ---
        // Wider at front, tapers to tail boom
        float fuseW = 0.25f;
        SKPoint[] bodyPts =
        [
            new(0.5f, 0f),
            new(0.3f, fuseW),
            new(-0.1f, fuseW),
            new(-0.3f, 0.08f),
            // Tail boom
            new(-0.9f, 0.03f),
            new(-1.0f, 0f),
            new(-0.9f, -0.03f),
            // Back to body
            new(-0.3f, -0.08f),
            new(-0.1f, -fuseW),
            new(0.3f, -fuseW),
        ];

        DrawRotatedSilhouette(canvas, cx, cy, headingDeg, halfLength, halfWidth, bodyPts, paint);

        // --- Main rotor disc (circle centered slightly forward of body center) ---
        float rotorCenterOffset = halfLength * 0.1f;
        float rotorCx = cx + cosH * rotorCenterOffset;
        float rotorCy = cy + sinH * rotorCenterOffset;
        float effectiveRotorR = MathF.Max(rotorRadius, MinAircraftPx);

        using SKPaint rotorPaint = paint.Clone();
        rotorPaint.Style = SKPaintStyle.Stroke;
        rotorPaint.StrokeWidth = MathF.Max(1f, halfLength * 0.03f);
        canvas.DrawCircle(rotorCx, rotorCy, effectiveRotorR, rotorPaint);

        // Rotor cross lines
        canvas.DrawLine(
            rotorCx + cosH * effectiveRotorR,
            rotorCy + sinH * effectiveRotorR,
            rotorCx - cosH * effectiveRotorR,
            rotorCy - sinH * effectiveRotorR,
            rotorPaint
        );
        canvas.DrawLine(
            rotorCx + cosP * effectiveRotorR,
            rotorCy + sinP * effectiveRotorR,
            rotorCx - cosP * effectiveRotorR,
            rotorCy - sinP * effectiveRotorR,
            rotorPaint
        );

        // --- Tail rotor disc (small circle at tail boom end) ---
        float tailRotorOffset = halfLength * 0.95f;
        float tailRotorCx = cx - cosH * tailRotorOffset;
        float tailRotorCy = cy - sinH * tailRotorOffset;
        float tailRotorR = MathF.Max(halfLength * 0.12f, 2f);
        canvas.DrawCircle(tailRotorCx, tailRotorCy, tailRotorR, rotorPaint);
    }

    /// <summary>
    /// Transforms normalized silhouette points (X along heading, Y lateral) to screen space
    /// and draws them as a filled polygon.
    /// </summary>
    private static void DrawRotatedSilhouette(
        SKCanvas canvas,
        float cx,
        float cy,
        float headingDeg,
        float halfLength,
        float halfWidth,
        SKPoint[] normalizedPts,
        SKPaint paint
    )
    {
        float rad = (headingDeg - 90) * MathF.PI / 180f;
        float cosH = MathF.Cos(rad);
        float sinH = MathF.Sin(rad);
        float cosP = MathF.Cos(rad + MathF.PI / 2f);
        float sinP = MathF.Sin(rad + MathF.PI / 2f);

        using var path = new SKPath();
        for (int i = 0; i < normalizedPts.Length; i++)
        {
            float ax = normalizedPts[i].X * halfLength;
            float ay = normalizedPts[i].Y * halfWidth;
            float screenX = cx + cosH * ax + cosP * ay;
            float screenY = cy + sinH * ax + sinP * ay;

            if (i == 0)
            {
                path.MoveTo(screenX, screenY);
            }
            else
            {
                path.LineTo(screenX, screenY);
            }
        }

        path.Close();
        canvas.DrawPath(path, paint);
    }

    private void DrawDataBlocks(
        SKCanvas canvas,
        MapViewport vp,
        IReadOnlyList<AircraftModel> aircraft,
        AircraftModel? selectedAircraft,
        IReadOnlyDictionary<string, SKPoint>? dataBlockOffsets,
        IReadOnlyDictionary<string, SKPoint>? deconflictOffsets,
        IReadOnlySet<string>? highlightedCallsigns,
        IReadOnlySet<string>? hiddenDataBlockCallsigns
    )
    {
        // Two-pass render so bubbled aircraft's datablock + bubble paint above neighbors.
        // List allocated only when bubbles are enabled.
        _lastBubbleRects.Clear();
        List<AircraftModel>? deferred = null;
        DateTime now = ShowSpeechBubbles ? DateTime.UtcNow : default;

        foreach (AircraftModel ac in aircraft)
        {
            if (ShowSpeechBubbles && IsBubbleActive(ac.SpeechBubble, now))
            {
                deferred ??= [];
                deferred.Add(ac);
                continue;
            }
            DrawOneDataBlock(
                canvas,
                vp,
                ac,
                selectedAircraft,
                dataBlockOffsets,
                deconflictOffsets,
                highlightedCallsigns,
                hiddenDataBlockCallsigns,
                drawBubble: false
            );
        }

        if (deferred is not null)
        {
            foreach (AircraftModel ac in deferred)
            {
                DrawOneDataBlock(
                    canvas,
                    vp,
                    ac,
                    selectedAircraft,
                    dataBlockOffsets,
                    deconflictOffsets,
                    highlightedCallsigns,
                    hiddenDataBlockCallsigns,
                    drawBubble: true
                );
            }
        }
    }

    private static bool IsBubbleActive(AircraftSpeechBubble? bubble, DateTime now) => bubble is not null && bubble.ExpiresAt > now;

    private void DrawOneDataBlock(
        SKCanvas canvas,
        MapViewport vp,
        AircraftModel ac,
        AircraftModel? selectedAircraft,
        IReadOnlyDictionary<string, SKPoint>? dataBlockOffsets,
        IReadOnlyDictionary<string, SKPoint>? deconflictOffsets,
        IReadOnlySet<string>? highlightedCallsigns,
        IReadOnlySet<string>? hiddenDataBlockCallsigns,
        bool drawBubble
    )
    {
        bool isAirborne = !ac.IsOnGround;
        bool isSelected = ac == selectedAircraft;
        bool isHidden = hiddenDataBlockCallsigns is not null && hiddenDataBlockCallsigns.Contains(ac.Callsign);
        if (isHidden && !isSelected)
        {
            return;
        }

        (float sx, float sy) = vp.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);

        // Manual drag wins; otherwise the deconfliction result, if any; otherwise the default offset.
        SKPoint offset = DataBlockLayout.DefaultOffset;
        if (dataBlockOffsets is not null && dataBlockOffsets.TryGetValue(ac.Callsign, out SKPoint customOffset))
        {
            offset = customOffset;
        }
        else if (deconflictOffsets is not null && deconflictOffsets.TryGetValue(ac.Callsign, out SKPoint resolvedOffset))
        {
            offset = resolvedOffset;
        }

        var layout = DataBlockLayout.Compute(ac, sx, sy, offset, DataBlockStyle, isAirborne, GateStands);

        bool isHighlighted = highlightedCallsigns is not null && highlightedCallsigns.Contains(ac.Callsign);
        SKColor dbColor =
            isHighlighted ? SKColors.Cyan
            : isSelected ? _aircraftColor
            : _datablockTextColor;

        _dataBlockTextPaint.Color = dbColor;
        canvas.DrawRect(layout.Rect, _dataBlockBgPaint);

        if (isSelected)
        {
            _dataBlockLeaderPaint.Color = _aircraftColor;
            canvas.DrawRect(layout.Rect, _dataBlockLeaderPaint);
        }

        SKPoint leaderEnd = ClampToBlockEdge(sx, sy, layout.Rect);
        _dataBlockLeaderPaint.Color = dbColor;
        canvas.DrawLine(sx, sy, leaderEnd.X, leaderEnd.Y, _dataBlockLeaderPaint);

        canvas.DrawText(layout.Line1, layout.TextX, layout.TextY, SKTextAlign.Left, _dataBlockTextFont, _dataBlockTextPaint);
        canvas.DrawText(layout.Line2, layout.TextX, layout.TextY + layout.LineHeight, SKTextAlign.Left, _dataBlockTextFont, _dataBlockTextPaint);
        int row = 2;
        // Flight-plan gate, directly under the type/fix line: the stand this arrival is going to.
        if (layout.GateLine.Length > 0)
        {
            canvas.DrawText(
                layout.GateLine,
                layout.TextX,
                layout.TextY + layout.LineHeight * row,
                SKTextAlign.Left,
                _dataBlockTextFont,
                _dataBlockTextPaint
            );
            row++;
        }

        if (layout.Line3.Length > 0)
        {
            canvas.DrawText(
                layout.Line3,
                layout.TextX,
                layout.TextY + layout.LineHeight * row,
                SKTextAlign.Left,
                _dataBlockTextFont,
                _dataBlockTextPaint
            );
            row++;
        }

        // Beacon-code mismatch: reported code solid, assigned code dim-pulsing, as the Scope draws it,
        // so both views pulse in the same cadence and color treatment.
        if (layout.SquawkLine.Length > 0)
        {
            TargetColors.DrawSquawkMismatchLine(
                canvas,
                new SquawkLineDraw(layout.SquawkLine, layout.TextX, layout.TextY + layout.LineHeight * row, dbColor),
                _dataBlockTextFont,
                _dataBlockTextPaint
            );
            row++;
        }

        if (layout.Line4.Length > 0)
        {
            canvas.DrawText(
                layout.Line4,
                layout.TextX,
                layout.TextY + layout.LineHeight * row,
                SKTextAlign.Left,
                _dataBlockTextFont,
                _dataBlockTextPaint
            );
        }

        // Instructor note: always the bottom line of the block, drawn in amber.
        if (layout.Line5.Length > 0)
        {
            _dataBlockTextPaint.Color = NoteColor;
            canvas.DrawText(
                layout.Line5,
                layout.TextX,
                layout.TextY + layout.LineHeight * (layout.LineCount - 1),
                SKTextAlign.Left,
                _dataBlockTextFont,
                _dataBlockTextPaint
            );
            _dataBlockTextPaint.Color = dbColor;
        }

        if (drawBubble && ac.SpeechBubble is { } bubble)
        {
            SKRect? bubbleRect = DrawSpeechBubble(canvas, layout.Rect, bubble.Text, bubble.Severity);
            if (bubbleRect is { } r)
            {
                _lastBubbleRects[ac.Callsign] = r;
            }
        }
    }

    private const int SpeechBubbleMaxLineChars = 36;
    private const int SpeechBubbleMaxLines = 3;

    private SKRect? DrawSpeechBubble(SKCanvas canvas, SKRect anchor, string text, SpeechBubbleSeverity severity)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        List<string> lines = WrapBubbleText(text);
        if (lines.Count == 0)
        {
            return null;
        }

        float lineH = _bubbleTextFont.Size + 2;
        float maxLineWidth = 0;
        foreach (string line in lines)
        {
            float w = _bubbleTextFont.MeasureText(line);
            if (w > maxLineWidth)
            {
                maxLineWidth = w;
            }
        }

        const float pad = 4f;
        const float gap = 4f;
        float left = anchor.Left;
        float top = anchor.Bottom + gap;
        float right = left + maxLineWidth + 2 * pad;
        float bottom = top + lines.Count * lineH + 2 * pad - 2;
        var rect = new SKRect(left, top, right, bottom);

        SKPaint fillPaint = severity == SpeechBubbleSeverity.Warning ? _bubbleFillPaintWarning : _bubbleFillPaint;
        SKPaint borderPaint = severity == SpeechBubbleSeverity.Warning ? _bubbleBorderPaintWarning : _bubbleBorderPaint;
        canvas.DrawRoundRect(rect, 3f, 3f, fillPaint);
        canvas.DrawRoundRect(rect, 3f, 3f, borderPaint);

        float textX = left + pad;
        float baseline = top + pad + _bubbleTextFont.Size;
        for (int i = 0; i < lines.Count; i++)
        {
            canvas.DrawText(lines[i], textX, baseline + i * lineH, SKTextAlign.Left, _bubbleTextFont, _bubbleTextPaint);
        }

        return rect;
    }

    private static List<string> WrapBubbleText(string text)
    {
        var lines = new List<string>();
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = new System.Text.StringBuilder();
        foreach (string word in words)
        {
            if (word.Length >= SpeechBubbleMaxLineChars)
            {
                if (current.Length > 0)
                {
                    lines.Add(current.ToString());
                    current.Clear();
                    if (lines.Count >= SpeechBubbleMaxLines)
                    {
                        break;
                    }
                }
                lines.Add(word[..Math.Min(SpeechBubbleMaxLineChars, word.Length)]);
                if (lines.Count >= SpeechBubbleMaxLines)
                {
                    break;
                }
                continue;
            }

            int prospective = current.Length + (current.Length > 0 ? 1 : 0) + word.Length;
            if (prospective > SpeechBubbleMaxLineChars)
            {
                lines.Add(current.ToString());
                current.Clear();
                if (lines.Count >= SpeechBubbleMaxLines)
                {
                    break;
                }
            }
            if (current.Length > 0)
            {
                current.Append(' ');
            }
            current.Append(word);
        }
        if (current.Length > 0 && lines.Count < SpeechBubbleMaxLines)
        {
            lines.Add(current.ToString());
        }

        if (lines.Count == SpeechBubbleMaxLines)
        {
            int totalUsed = lines.Sum(l => l.Length) + (lines.Count - 1);
            if (totalUsed < text.Length)
            {
                string last = lines[^1];
                if (last.Length >= SpeechBubbleMaxLineChars - 1)
                {
                    last = last[..(SpeechBubbleMaxLineChars - 1)];
                }
                lines[^1] = last + "…";
            }
        }

        return lines;
    }

    /// <summary>
    /// Whether an airborne aircraft is close and low enough to remain on the surface display:
    /// within <see cref="AirborneMaxRangeNm"/> of the airport and at or below
    /// <paramref name="maxAglFt"/> (the ceiling/6,000 ft cutoff from <see cref="ResolveAirborneMaxAglFt"/>).
    /// </summary>
    public static bool IsAirborneVisible(AircraftModel ac, double airportCenterLat, double airportCenterLon, double airportElevation, double maxAglFt)
    {
        double agl = ac.Altitude - airportElevation;
        if (agl > maxAglFt)
        {
            return false;
        }

        double dist = GeoMath.DistanceNm(ac.Position, new LatLon(airportCenterLat, airportCenterLon));
        return dist <= AirborneMaxRangeNm;
    }

    /// <summary>
    /// Height AGL at which an airborne aircraft leaves the surface display: the lower of the reported
    /// cloud ceiling and <see cref="AirborneMaxAglFt"/>. Null/absent ceiling (clear, scattered-only)
    /// uses the cap alone.
    /// </summary>
    public static double ResolveAirborneMaxAglFt(WeatherDisplayInfo? weatherInfo)
    {
        int? ceiling = weatherInfo?.CeilingFeetAgl;
        return ceiling.HasValue ? Math.Min(ceiling.Value, AirborneMaxAglFt) : AirborneMaxAglFt;
    }

    private static SKPoint ClampToBlockEdge(float pointX, float pointY, SKRect rect)
    {
        if (rect.Contains(pointX, pointY))
        {
            return new SKPoint(pointX, pointY);
        }

        return new SKPoint(Math.Clamp(pointX, rect.Left, rect.Right), Math.Clamp(pointY, rect.Top, rect.Bottom));
    }

    private void DrawLabels(SKCanvas canvas, bool hoveredOnly)
    {
        _labelCandidates.Sort((a, b) => a.Priority.CompareTo(b.Priority));

        var placedRects = new List<SKRect>(_labelCandidates.Count);

        foreach (LabelCandidate label in _labelCandidates)
        {
            bool isHovered = label.Priority == LabelPriority.Hovered;
            if (hoveredOnly != isHovered)
            {
                continue;
            }

            TextStyle style = label.Style;
            float textHeight = style.Size;
            float lineSpacing = style.LineHeight;
            int lineCount = label.Lines.Length;

            float maxWidth = 0;
            foreach (string line in label.Lines)
            {
                float w = style.Measure(line);
                if (w > maxWidth)
                {
                    maxWidth = w;
                }
            }

            float left = label.Align == SKTextAlign.Center ? label.X - maxWidth / 2f - 2 : label.X - 2;
            float totalHeight = textHeight + (lineCount - 1) * lineSpacing;
            var rect = new SKRect(left, label.Y - textHeight - 1, left + maxWidth + 4, label.Y + (totalHeight - textHeight) + 1);

            bool overlaps = false;
            foreach (SKRect placed in placedRects)
            {
                if (rect.IntersectsWith(placed))
                {
                    overlaps = true;
                    break;
                }
            }

            if (overlaps)
            {
                continue;
            }

            placedRects.Add(rect);

            canvas.DrawRect(rect, _labelBgPaint);

            if (label.ColorOverride is { } color)
            {
                style.Paint.Color = color;
            }

            float y = label.Y;
            foreach (string line in label.Lines)
            {
                canvas.DrawText(line, label.X, y, label.Align, style.Font, style.Paint);
                y += lineSpacing;
            }
        }
    }

    /// <summary>
    /// Draws the distance measuring tool's range/bearing lines. Called after <see cref="Render" /> so
    /// measurements stay legible over aircraft symbols, datablocks, and the surface layers.
    /// </summary>
    public void DrawRangeBearingLines(
        SKCanvas canvas,
        MapViewport vp,
        IReadOnlyList<ResolvedRbl>? lines,
        ResolvedRbl? pending,
        IReadOnlyDictionary<int, SKRect> readoutRects
    ) => _rangeBearingRenderer.Draw(canvas, vp, lines, pending, readoutRects);

    public void Dispose()
    {
        _rangeBearingRenderer.Dispose();

        foreach (SKPaint paint in _shownTaxiRoutePaints)
        {
            paint.Dispose();
        }

        _runwayFillPaint.Dispose();
        _runwayOutlinePaint.Dispose();
        _runwayLabelPaint.Dispose();
        _runwayLabelFont.Dispose();
        _runwayEndLabelPaint.Dispose();
        _runwayEndLabelFont.Dispose();
        _runwaysOnlyNotePaint.Dispose();
        _runwaysOnlyNoteBgPaint.Dispose();
        _runwaysOnlyNoteFont.Dispose();
        _runwayPaint.Dispose();
        _taxiwayPaint.Dispose();
        _rampEdgePaint.Dispose();
        _taxiLabelPaint.Dispose();
        _taxiLabelFont.Dispose();
        _hoverRoutePaint.Dispose();
        _previewRoutePaint.Dispose();
        _scopeOwnRoutePaint.Dispose();
        _scopeTargetRoutePaint.Dispose();
        _scopeMarkPaint.Dispose();
        _drawnRoutePaint.Dispose();
        _drawHoverPreviewPaint.Dispose();
        _pushLegPaint.Dispose();
        _pullLegPaint.Dispose();
        _reversalDotPaint.Dispose();
        _waypointMarkerPaint.Dispose();
        _waypointTextPaint.Dispose();
        _forcedLegLabelPaint.Dispose();
        _facingTickPaint.Dispose();
        _waypointTextFont.Dispose();
        _nodePaint.Dispose();
        _holdShortBarPaint.Dispose();
        _adwMarkPaint.Dispose();
        _nodeLabelPaint.Dispose();
        _nodeLabelFont.Dispose();
        _aircraftPaint.Dispose();
        _shadowAircraftPaint.Dispose();
        _hoverPaint.Dispose();
        _ctrlNodeRingPaint.Dispose();
        _ctrlNodeLabelBgPaint.Dispose();
        _ctrlNodeLabelTextPaint.Dispose();
        _dataBlockLeaderPaint.Dispose();
        _dataBlockTextPaint.Dispose();
        _dataBlockTextFont.Dispose();
        _dataBlockBgPaint.Dispose();
        _labelBgPaint.Dispose();
        _bgPaint.Dispose();
        _debugLabelPaint.Dispose();
        _debugLabelFont.Dispose();
        _debugEdgeLabelPaint.Dispose();
        _debugEdgeLabelFont.Dispose();
        _bubbleFillPaint.Dispose();
        _bubbleBorderPaint.Dispose();
        _bubbleFillPaintWarning.Dispose();
        _bubbleBorderPaintWarning.Dispose();
        _bubbleTextPaint.Dispose();
        _bubbleTextFont.Dispose();
        _replayBubbleRenderer.Dispose();
    }
}
