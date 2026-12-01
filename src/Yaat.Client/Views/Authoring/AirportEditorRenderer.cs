using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkiaSharp;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Services.Imagery;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Authoring.Imagery;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Views.Authoring;

/// <summary>The kinds of airport-map feature the Airport Editor draws; any other feature is not drawn.</summary>
public enum AirportEditorFeatureKind
{
    /// <summary>A <c>runway</c> line.</summary>
    Runway,

    /// <summary>A <c>taxiway</c> line.</summary>
    Taxiway,

    /// <summary>A <c>parking</c> point.</summary>
    Parking,

    /// <summary>A <c>spot</c> point.</summary>
    Spot,

    /// <summary>A <c>helipad</c> point.</summary>
    Helipad,
}

/// <summary>One feature as the Airport Editor draws it: its index in the map, its kind, its positions and its label.</summary>
/// <param name="FeatureIndex">
/// The feature's index in <see cref="AirportMapDocument.Features"/>; a scene keeps only the features it draws, so this
/// is not the shape's own index in the scene.
/// </param>
/// <param name="Kind">What the feature is.</param>
/// <param name="Positions">The feature's positions in source order: one for a point, two or more for a line.</param>
/// <param name="Label">The feature's <c>name</c>, or null when it has none.</param>
public sealed record AirportEditorShape(int FeatureIndex, AirportEditorFeatureKind Kind, ImmutableArray<MapPosition> Positions, string? Label);

/// <summary>
/// The drawable part of an <see cref="AirportMapDocument"/>, built once per document on the UI thread and never changed,
/// so the render thread reads nothing the UI thread can change under it.
/// </summary>
/// <param name="Shapes">The features drawn, in source order.</param>
/// <param name="Bounds">The box around every feature's positions (drawn or not), or null when no feature has a position.</param>
public sealed record AirportEditorScene(ImmutableArray<AirportEditorShape> Shapes, AirportEditorBounds? Bounds)
{
    /// <summary>Gets the scene of no map.</summary>
    public static AirportEditorScene Empty { get; } = new([], null);

    /// <summary>Builds the scene of a map.</summary>
    /// <param name="document">The map, or null for none.</param>
    /// <returns>The map's scene.</returns>
    public static AirportEditorScene Build(AirportMapDocument? document)
    {
        if (document is null)
        {
            return Empty;
        }

        ImmutableArray<AirportEditorShape>.Builder shapes = ImmutableArray.CreateBuilder<AirportEditorShape>();
        for (int i = 0; i < document.Features.Count; i++)
        {
            MapFeature feature = document.Features[i];
            if (KindOf(feature) is { } kind)
            {
                shapes.Add(new AirportEditorShape(i, kind, feature.Coordinates, NameOf(feature)));
            }
        }

        return new AirportEditorScene(shapes.ToImmutable(), AirportEditorBounds.Of(document.Features.SelectMany(f => f.Coordinates)));
    }

    // A known type, matched exactly as GeoJsonParser matches it, on the geometry it needs (a line of two or more
    // positions, or a point); anything else is not drawn.
    private static AirportEditorFeatureKind? KindOf(MapFeature feature)
    {
        AirportEditorFeatureKind? kind = feature.FeatureType switch
        {
            "runway" => AirportEditorFeatureKind.Runway,
            "taxiway" => AirportEditorFeatureKind.Taxiway,
            "parking" => AirportEditorFeatureKind.Parking,
            "spot" => AirportEditorFeatureKind.Spot,
            "helipad" => AirportEditorFeatureKind.Helipad,
            _ => null,
        };
        bool isLine = kind is AirportEditorFeatureKind.Runway or AirportEditorFeatureKind.Taxiway;
        bool fits = isLine
            ? (feature.GeometryType == "LineString") && (feature.Coordinates.Length >= 2)
            : (feature.GeometryType == "Point") && (feature.Coordinates.Length >= 1);
        return fits ? kind : null;
    }

    /// <summary>
    /// The feature's name as GeoJsonParser.TryReadNameText reads it (private to Yaat.Sim, so mirrored): the key matched
    /// exactly, else case-insensitively; a string as written, a number as its JSON text, anything else none.
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The name, or null when it has none or a blank one.</returns>
    internal static string? NameOf(MapFeature feature)
    {
        if (feature.CloneProperties() is not { } properties)
        {
            return null;
        }

        JsonNode? node = properties.TryGetPropertyValue("name", out JsonNode? exact)
            ? exact
            : properties.FirstOrDefault(p => string.Equals(p.Key, "name", StringComparison.OrdinalIgnoreCase)).Value;
        string? name = (node as JsonValue)?.GetValueKind() switch
        {
            JsonValueKind.String => node!.GetValue<string>(),
            JsonValueKind.Number => node!.ToJsonString(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}

/// <summary>A latitude/longitude box.</summary>
/// <param name="MinLat">The southern edge.</param>
/// <param name="MaxLat">The northern edge.</param>
/// <param name="MinLon">The western edge.</param>
/// <param name="MaxLon">The eastern edge.</param>
public sealed record AirportEditorBounds(double MinLat, double MaxLat, double MinLon, double MaxLon)
{
    /// <summary>The box around some positions.</summary>
    /// <param name="positions">The positions.</param>
    /// <returns>The box, or null when there are none.</returns>
    public static AirportEditorBounds? Of(IEnumerable<MapPosition> positions)
    {
        AirportEditorBounds? bounds = null;
        foreach (MapPosition p in positions)
        {
            bounds = bounds is null
                ? new AirportEditorBounds(p.Lat, p.Lat, p.Lon, p.Lon)
                : new AirportEditorBounds(
                    Math.Min(bounds.MinLat, p.Lat),
                    Math.Max(bounds.MaxLat, p.Lat),
                    Math.Min(bounds.MinLon, p.Lon),
                    Math.Max(bounds.MaxLon, p.Lon)
                );
        }

        return bounds;
    }
}

/// <summary>One row of the map's area legend.</summary>
/// <param name="Label">The area's label ("{area}" or "{area} (in {file})"), or "and {n} more".</param>
/// <param name="ColourIndex">
/// The area's place in <see cref="AirportEditorRenderer.AreaColours"/>, cycling past its length; null on the overflow row,
/// which has no area and so no swatch.
/// </param>
public sealed record AirportEditorAreaLegendRow(string Label, int? ColourIndex)
{
    /// <summary>Gets the file holding the area when it is another of the airport's files, or null for the written file's.</summary>
    public string? File { get; init; }
}

/// <summary>
/// What the render thread draws one Airport Editor frame from: the scene, the mode shown in the HUD, the selection,
/// what the pointer is over, and the tower-cab image drawn under it all.
/// </summary>
/// <param name="Scene">The open map's scene.</param>
/// <param name="ModeText">The canvas's mode, shown bottom-left.</param>
/// <param name="SelectedFeatureIndex">The selected feature's index in the map, or null when nothing is selected.</param>
/// <param name="SelectedVertexIndex">The selected vertex of the selected line, or null when none is.</param>
/// <param name="Hover">What the pointer is over, or null when nothing is.</param>
public sealed record AirportEditorRenderSnapshot(
    AirportEditorScene Scene,
    string ModeText,
    int? SelectedFeatureIndex,
    int? SelectedVertexIndex,
    AirportEditorHit? Hover
)
{
    /// <summary>Gets the open airport's tower-cab image, or null for none. Never disposed while a frame may draw it.</summary>
    public required TowerCabImage? Image { get; init; }

    /// <summary>Gets a value indicating whether the image is drawn.</summary>
    public required bool ShowImagery { get; init; }

    /// <summary>Gets the image's opacity, 0 to 100, as the Ground View applies its satellite image's.</summary>
    public required int ImageryBrightness { get; init; }

    /// <summary>Gets the USGS tiles drawn when the frame has no tower-cab image; never disposed while a frame may draw one.</summary>
    public ImmutableArray<ImageryTile> Tiles { get; init; } = [];

    /// <summary>Gets a value indicating whether the USGS credit line is drawn (a tile is drawn).</summary>
    public bool ShowCredit { get; init; }

    /// <summary>Gets the imagery status line drawn above the mode label, or null for none.</summary>
    public string? StatusLine { get; init; }

    /// <summary>
    /// Gets the snap target a drag in progress, or the cursor in a draw or place mode, snaps to, drawn as a crosshair, or
    /// null when it snaps to none.
    /// </summary>
    public MapPosition? SnapAt { get; init; }

    /// <summary>Gets the drawing in progress, drawn with a dashed ghost line to the cursor, or null when there is none.</summary>
    public AirportEditorDrawGhost? Ghost { get; init; }

    /// <summary>
    /// Gets the marked taxiways by name: each is drawn rose (movement area) or violet (non-movement) over its amber line,
    /// with a legend top-right while any is marked.
    /// </summary>
    public IReadOnlyDictionary<string, MovementAreaMark> TaxiwayMarks { get; init; } = NoMarks;

    /// <summary>No marked taxiways.</summary>
    internal static IReadOnlyDictionary<string, MovementAreaMark> NoMarks { get; } = new Dictionary<string, MovementAreaMark>();

    /// <summary>
    /// Gets the stands the gate areas cover, each with the place of its area's colour in the palette; a stand in no area is
    /// drawn as the plain parking dot.
    /// </summary>
    public IReadOnlyDictionary<string, int> AreaStands { get; init; } = NoAreaStands;

    /// <summary>Gets the area legend, drawn under the movement-area legend; empty when the airport has no area.</summary>
    public IReadOnlyList<AirportEditorAreaLegendRow> AreaLegend { get; init; } = NoAreaLegend;

    /// <summary>No stand in an area.</summary>
    internal static IReadOnlyDictionary<string, int> NoAreaStands { get; } = new Dictionary<string, int>();

    /// <summary>No area to list.</summary>
    internal static IReadOnlyList<AirportEditorAreaLegendRow> NoAreaLegend { get; } = [];

    /// <summary>
    /// Gets the ground graph drawn over the map, between the taxiways and the points, with its legend; null while the
    /// Graph toggle is off.
    /// </summary>
    internal AirportEditorGraphOverlay? GraphOverlay { get; init; }

    /// <summary>Gets what the taxi probe draws over the graph: its end rings and its route; null with nothing picked.</summary>
    internal AirportEditorProbeOverlay? ProbeOverlay { get; init; }

    /// <summary>Gets the Fillet mode's corners, orphaned overrides and selection, with their legend; null outside the mode.</summary>
    internal AirportEditorFilletOverlay? FilletOverlay { get; init; }
}

/// <summary>One issue's marker on the graph overlay.</summary>
/// <param name="Position">Where the issue is.</param>
/// <param name="IsError">Whether the issue is an error (red) rather than a warning (amber).</param>
internal readonly record struct AirportEditorIssueMarker(LatLon Position, bool IsError);

/// <summary>What the graph overlay draws: the parsed layout, the issue markers and the stands no taxiway reaches.</summary>
/// <param name="Layout">The parsed layout, or null when the map did not parse (then nothing of a graph is drawn).</param>
/// <param name="Markers">The issues that name a place on the map.</param>
/// <param name="DisconnectedStands">The stands no taxiway reaches, each ringed.</param>
internal sealed record AirportEditorGraphOverlay(
    AirportGroundLayout? Layout,
    IReadOnlyList<AirportEditorIssueMarker> Markers,
    IReadOnlyList<GroundNode> DisconnectedStands
)
{
    /// <summary>Gets the overlay of a map that did not parse: no graph, no markers, no stands.</summary>
    public static AirportEditorGraphOverlay NoGraph { get; } = new(null, [], []);
}

/// <summary>What the taxi probe draws: a ring at each picked end and the route between them, node to node.</summary>
/// <param name="From">Where the probe starts, or null before the first pick.</param>
/// <param name="To">Where the probe ends, or null before the second pick.</param>
/// <param name="Route">The route's node positions in taxi order; empty while there is no route.</param>
/// <param name="NotFound">Whether the pathfinder found no route between the ends (the end ring is red).</param>
internal sealed record AirportEditorProbeOverlay(LatLon? From, LatLon? To, IReadOnlyList<LatLon> Route, bool NotFound);

/// <summary>A taxiway or runway drawing in progress, as one frame draws it.</summary>
/// <param name="Vertices">The drawing's unsaved vertices, in click order; never empty.</param>
/// <param name="Cursor">The snapped cursor the ghost line runs to from the last vertex, or null once the pointer has left.</param>
public sealed record AirportEditorDrawGhost(ImmutableArray<MapPosition> Vertices, MapPosition? Cursor);

/// <summary>
/// Draws the Airport Editor's map on its dark background, over the tower-cab image when the frame has one or else its USGS
/// tiles (with the USGS credit bottom-right): runways,
/// taxiways, parking, spots and helipads, then the hovered feature's and the selection's highlights and the selected
/// line's vertex handles, the drawing in progress with its dashed ghost line, and the snap crosshair, then the taxiway and
/// runway labels, then the HUD.
/// Owns its paints and fonts; dispose it once the canvas is done with it.
/// </summary>
public sealed partial class AirportEditorRenderer : IDisposable
{
    internal const float PointRadius = 2.6f;

    // A stand in a gate area is drawn one pixel larger than the plain parking dot.
    internal const float AreaPointRadius = PointRadius + 1f;

    internal const float HudInset = 8f;
    private const float HudLineGap = 4f;
    private const float SelectedLineExtraWidth = 3f;
    private const float SelectedRingExtraRadius = 4f;
    private const float HoverExtraWidth = 2f;
    private const float HandleRadius = 4f;
    private const float ActiveHandleRadius = 6f;

    private const float CrosshairArm = 10f;
    private const float CrosshairRadius = 5f;

    internal const float LegendWidth = 204f;
    private const float LegendHeight = 62f;
    internal const float LegendRowStep = 16f;

    // The area legend's gap under the marks' legend, and the room its box keeps below its last row.
    private const float AreaLegendGap = 6f;
    private const float AreaLegendPad = 14f;

    // Where a legend row's swatch and text sit inside the box, and the room the text keeps from the box's right edge.
    private const float LegendSwatchLeft = 22f;
    private const float LegendTextLeft = 42f;
    private const float LegendTextPad = 6f;

    // The graph overlay: its node dot, rings and issue marker sizes, and the arc's sample count.
    private const float GraphNodeRadius = 1.8f;
    private const float OrphanRingRadius = 5f;
    private const float OrphanDotRadius = 2.2f;
    private const float StandRingRadius = 7f;

    // The taxi probe's end rings, as the mock draws them.
    private const float ProbeRingRadius = 8f;
    private const float IssueMarkerSize = 12f;
    private const float IssueMarkerLift = 12f;
    private const int ArcSteps = 16;

    /// <summary>How wide a legend row's label may be before it is shortened.</summary>
    internal const float LegendLabelWidth = LegendWidth - LegendTextLeft - LegendTextPad;

    // What a shortened legend label ends in, and what a shortened path starts with.
    private const string Ellipsis = "…";

    /// <summary>The snap crosshair's colour, magenta.</summary>
    internal static readonly SKColor SnapColour = SKColor.Parse("#FF00FF");

    private static readonly SKColor Amber = SKColor.Parse("#FFC107");

    /// <summary>A taxiway marked movement area: rose.</summary>
    internal static readonly SKColor MovementMarkColour = SKColor.Parse("#ff5f87");

    /// <summary>A taxiway marked non-movement: violet.</summary>
    internal static readonly SKColor NonMovementMarkColour = SKColor.Parse("#b48cff");

    /// <summary>The graph overlay's edges and nodes: cyan.</summary>
    internal static readonly SKColor GraphEdgeColour = SKColor.Parse("#39c5e0");

    /// <summary>The graph overlay's fillet arcs: lilac.</summary>
    internal static readonly SKColor GraphArcColour = SKColor.Parse("#c792ea");

    /// <summary>An orphan node's ring and an error marker: red.</summary>
    internal static readonly SKColor GraphErrorColour = SKColor.Parse("#ff5b5b");

    /// <summary>A disconnected stand's ring: orange.</summary>
    internal static readonly SKColor DisconnectedStandColour = SKColor.Parse("#ff9f43");

    /// <summary>A warning marker: amber.</summary>
    internal static readonly SKColor GraphWarningColour = SKColor.Parse("#ffb020");

    // The graph legend's rows, top to bottom; the box is sized from them.
    private static readonly string[] GraphLegendLabels =
    [
        "Node",
        "Edge",
        "Fillet arc",
        "Ramp edge",
        "Orphan node",
        "Disconnected stand",
        "Issue (warning / error)",
    ];

    /// <summary>The dot of a parking stand in no gate area.</summary>
    internal static readonly SKColor ParkingDotColour = new(60, 180, 80);

    /// <summary>The taxi probe's route colour.</summary>
    internal static readonly SKColor ProbeRouteColour = SKColor.Parse("#b6ff3b");

    /// <summary>The colour of the taxi probe's end ring and its dotted line when no route is found.</summary>
    internal static readonly SKColor ProbeNotFoundColour = SKColor.Parse("#ff5b5b");

    /// <summary>
    /// The gate areas' colours in area order, cycling past the last: cornflower, teal, khaki, white, orange, lilac.
    /// </summary>
    internal static readonly SKColor[] AreaColours =
    [
        SKColor.Parse("#6f9dff"),
        SKColor.Parse("#2ed3c0"),
        SKColor.Parse("#e3d37a"),
        SKColor.Parse("#e8e8e8"),
        SKColor.Parse("#f0a050"),
        SKColor.Parse("#c8a0f0"),
    ];

    private readonly SKPaint _movementMarkPaint = LinePaint(MovementMarkColour, 1.4f);
    private readonly SKPaint _nonMovementMarkPaint = LinePaint(NonMovementMarkColour, 1.4f);
    private readonly SKPaint _legendMovementPaint = LinePaint(MovementMarkColour, 3f);
    private readonly SKPaint _legendNonMovementPaint = LinePaint(NonMovementMarkColour, 3f);
    private readonly SKPaint _legendInferredPaint = LinePaint(SKColor.Parse("#ffc83c"), 3f);
    private readonly SKPaint _legendFillPaint = FillPaint(new SKColor(14, 14, 26, 209));
    private readonly SKPaint _legendEdgePaint = LinePaint(SKColor.Parse("#3D3D3D"), 1f);
    private readonly SKPaint _graphEdgePaint = LinePaint(GraphEdgeColour, 1f);
    private readonly SKPaint _graphRampPaint = DashedPaint(GraphEdgeColour, 1f, 3f, 2f);
    private readonly SKPaint _graphArcPaint = LinePaint(GraphArcColour, 1.2f);
    private readonly SKPaint _graphNodePaint = FillPaint(GraphEdgeColour);
    private readonly SKPaint _graphOrphanRingPaint = LinePaint(GraphErrorColour, 1.4f);
    private readonly SKPaint _graphOrphanDotPaint = FillPaint(GraphErrorColour);
    private readonly SKPaint _graphStandRingPaint = LinePaint(DisconnectedStandColour, 1.6f);
    private readonly SKPaint _graphWarningPaint = FillPaint(GraphWarningColour);
    private readonly SKPaint _graphErrorPaint = FillPaint(GraphErrorColour);
    private readonly SKPaint _graphMarkerEdgePaint = LinePaint(SKColor.Parse("#1b1d21"), 1f);
    private readonly SKPaint _graphMarkerInkPaint = FillPaint(SKColor.Parse("#1b1d21"));
    private readonly SKPaint _probeRoutePaint = LinePaint(ProbeRouteColour, 3f);
    private readonly SKPaint _probeRingPaint = LinePaint(SKColors.White, 2f);
    private readonly SKPaint _probeNotFoundRingPaint = LinePaint(ProbeNotFoundColour, 2f);
    private readonly SKPaint _probeNotFoundLinePaint = DashedPaint(ProbeNotFoundColour.WithAlpha(179), 1f, 2f, 4f);
    private readonly SKFont _legendFont = PlatformHelper.MonospaceFontBold(10);

    private readonly SKPaint _selectedLinePaint = LinePaint(Amber, 0f);
    private readonly SKPaint _selectedRingPaint = LinePaint(Amber, 2f);
    private readonly SKPaint _hoverLinePaint = LinePaint(SKColors.White.WithAlpha(102), 0f);
    private readonly SKPaint _hoverFillPaint = FillPaint(SKColors.White.WithAlpha(102));
    private readonly SKPaint _handlePaint = FillPaint(SKColors.White);
    private readonly SKPaint _selectedHandlePaint = FillPaint(Amber);
    private readonly SKPaint _handleOutlinePaint = LinePaint(SKColor.Parse("#1F1F1F"), 1f);
    private readonly SKPaint _snapPaint = LinePaint(SnapColour, 2f);
    private readonly SKPaint _ghostLinePaint = LinePaint(SKColors.White, 1.4f);
    private readonly SKPaint _ghostDashPaint = DashedPaint(SKColors.White, 1.4f);

    private readonly SKColor _background = SKColor.Parse(GroundColorScheme.DefaultBackground);

    private readonly SKPaint _runwayPaint = LinePaint(SKColor.Parse("#5fd0ff"), 2f);
    private readonly SKPaint _taxiwayPaint = LinePaint(SKColor.Parse("#ffc83c"), 1.4f);
    private readonly SKPaint _parkingPaint = FillPaint(ParkingDotColour);

    // Recoloured before each gate-area dot or legend swatch it draws.
    private readonly SKPaint _areaPaint = FillPaint(AreaColours[0]);
    private readonly SKPaint _spotPaint = FillPaint(new SKColor(220, 160, 40));
    private readonly SKPaint _taxiwayLabelPaint = FillPaint(SKColors.White);
    private readonly SKPaint _runwayLabelPaint = FillPaint(SKColor.Parse("#9fe4ff"));
    private readonly SKPaint _hudPaint = FillPaint(new SKColor(220, 220, 220));

    private readonly SKPaint _labelHaloPaint = new()
    {
        Color = SKColors.Black,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 3f,
        StrokeJoin = SKStrokeJoin.Round,
        IsAntialias = true,
    };

    private readonly SKFont _taxiwayLabelFont = PlatformHelper.MonospaceFontBold(10);
    private readonly SKFont _runwayLabelFont = PlatformHelper.MonospaceFontBold(11);
    private readonly SKFont _hudFont = PlatformHelper.MonospaceFontBold(11);
    private readonly SKFont _creditFont = PlatformHelper.MonospaceFont(9);

    /// <summary>Draws one frame.</summary>
    /// <param name="canvas">The canvas to draw on.</param>
    /// <param name="viewport">The view, copied for this frame.</param>
    /// <param name="snapshot">What to draw.</param>
    public void Render(SKCanvas canvas, MapViewport viewport, AirportEditorRenderSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentNullException.ThrowIfNull(snapshot);
        canvas.Clear(_background);
        DrawImagery(canvas, viewport, snapshot);
        ImmutableArray<AirportEditorShape> shapes = snapshot.Scene.Shapes;
        DrawLines(canvas, viewport, shapes, AirportEditorFeatureKind.Runway, _runwayPaint);
        DrawLines(canvas, viewport, shapes, AirportEditorFeatureKind.Taxiway, _taxiwayPaint);
        DrawMarkedTaxiways(canvas, viewport, shapes, snapshot.TaxiwayMarks);
        DrawGraphOverlay(canvas, viewport, snapshot.GraphOverlay);
        DrawProbe(canvas, viewport, snapshot.ProbeOverlay);
        DrawFilletOverlay(canvas, viewport, snapshot.FilletOverlay);
        foreach (AirportEditorShape shape in shapes)
        {
            if (AirportEditorHitTest.IsLine(shape.Kind))
            {
                continue;
            }

            (float x, float y) = viewport.LatLonToScreen(shape.Positions[0].Lat, shape.Positions[0].Lon);
            if (AreaColourOf(snapshot, shape) is { } colour)
            {
                _areaPaint.Color = colour;
                canvas.DrawCircle(x, y, AreaPointRadius, _areaPaint);
            }
            else
            {
                canvas.DrawCircle(x, y, PointRadius, NormalPaint(shape.Kind));
            }
        }

        DrawHover(canvas, viewport, snapshot);
        DrawSelection(canvas, viewport, snapshot);
        DrawGhost(canvas, viewport, snapshot.Ghost);
        DrawSnapCrosshair(canvas, viewport, snapshot.SnapAt);
        DrawLineLabels(canvas, viewport, shapes);
        DrawHud(canvas, viewport, snapshot);
    }

    // The tower-cab image when the frame has one, else the USGS tiles, at the imagery brightness.
    private static void DrawImagery(SKCanvas canvas, MapViewport viewport, AirportEditorRenderSnapshot snapshot)
    {
        if (!snapshot.ShowImagery)
        {
            return;
        }

        if (snapshot.Image is { } image)
        {
            GeoImageDrawing.Draw(canvas, viewport, image, snapshot.ImageryBrightness);
            return;
        }

        foreach (ImageryTile tile in snapshot.Tiles)
        {
            GeoImageDrawing.Draw(
                canvas,
                viewport,
                tile.Image,
                new TileBounds(tile.South, tile.West, tile.North, tile.East),
                snapshot.ImageryBrightness
            );
        }
    }

    // Bottom-left the imagery status line over the mode label; bottom-right the USGS credit while tiles show.
    private void DrawHud(SKCanvas canvas, MapViewport viewport, AirportEditorRenderSnapshot snapshot)
    {
        float baseline = viewport.PixelHeight - HudInset;
        DrawHaloText(canvas, snapshot.ModeText, new SKPoint(HudInset, baseline), SKTextAlign.Left, _hudFont, _hudPaint);
        if (snapshot.StatusLine is { } status)
        {
            DrawHaloText(canvas, status, new SKPoint(HudInset, baseline - _hudFont.Size - HudLineGap), SKTextAlign.Left, _hudFont, _hudPaint);
        }

        if (snapshot.ShowCredit)
        {
            var at = new SKPoint(viewport.PixelWidth - HudInset, baseline);
            DrawHaloText(canvas, UsgsImageryTileCache.Credit, at, SKTextAlign.Right, _creditFont, _hudPaint);
        }

        float belowMarks = DrawMarkLegend(canvas, viewport, snapshot.TaxiwayMarks);
        float belowAreas = DrawAreaLegend(canvas, viewport, snapshot.AreaLegend, belowMarks);
        float legendLeft = viewport.PixelWidth - HudInset - LegendWidth;
        float belowGraph = belowAreas;
        if (snapshot.GraphOverlay?.Layout is not null)
        {
            belowGraph = DrawGraphLegend(canvas, legendLeft, belowAreas);
        }

        if (snapshot.FilletOverlay is not null)
        {
            DrawFilletLegend(canvas, legendLeft, belowGraph);
        }
    }

    // The graph overlay's legend: one row per thing the overlay draws, each with its swatch. Returns where the next legend
    // starts, under it.
    private float DrawGraphLegend(SKCanvas canvas, float left, float top)
    {
        var box = SKRect.Create(left, top, LegendWidth, (GraphLegendLabels.Length * LegendRowStep) + AreaLegendPad);
        canvas.DrawRoundRect(box, 3f, 3f, _legendFillPaint);
        canvas.DrawRoundRect(box, 3f, 3f, _legendEdgePaint);
        float x = left + LegendSwatchLeft;
        float Row(int row) => top + ((row + 1) * LegendRowStep);
        canvas.DrawCircle(x, Row(0), GraphNodeRadius + 0.6f, _graphNodePaint);
        canvas.DrawLine(left + 10f, Row(1), left + 34f, Row(1), _graphEdgePaint);
        DrawLegendArc(canvas, x, Row(2), _graphArcPaint);
        canvas.DrawLine(left + 10f, Row(3), left + 34f, Row(3), _graphRampPaint);
        DrawOrphanNode(canvas, x, Row(4));
        canvas.DrawCircle(x, Row(5), StandRingRadius, _graphStandRingPaint);
        DrawIssueMarker(canvas, x - 6f, Row(6), isError: false);
        DrawIssueMarker(canvas, x + 6f, Row(6), isError: true);
        for (int i = 0; i < GraphLegendLabels.Length; i++)
        {
            canvas.DrawText(GraphLegendLabels[i], left + LegendTextLeft, Row(i) + 3.5f, SKTextAlign.Left, _legendFont, _hudPaint);
        }

        return box.Bottom + AreaLegendGap;
    }

    // Between the taxiways and the points: the layout's edges, arcs and nodes, then the disconnected stands' rings and the
    // issue markers, which are drawn at each issue's own position even while a newer run is pending.
    private void DrawGraphOverlay(SKCanvas canvas, MapViewport viewport, AirportEditorGraphOverlay? overlay)
    {
        if (overlay?.Layout is not { } layout)
        {
            return;
        }

        DrawGraphEdges(canvas, viewport, layout);
        foreach (GroundNode node in layout.Nodes.Values)
        {
            (float x, float y) = viewport.LatLonToScreen(node.Position.Lat, node.Position.Lon);
            if (node.Edges.Count == 0)
            {
                DrawOrphanNode(canvas, x, y);
            }
            else
            {
                canvas.DrawCircle(x, y, GraphNodeRadius, _graphNodePaint);
            }
        }

        foreach (GroundNode stand in overlay.DisconnectedStands)
        {
            (float x, float y) = viewport.LatLonToScreen(stand.Position.Lat, stand.Position.Lon);
            canvas.DrawCircle(x, y, StandRingRadius, _graphStandRingPaint);
        }

        foreach (AirportEditorIssueMarker marker in overlay.Markers)
        {
            (float x, float y) = viewport.LatLonToScreen(marker.Position.Lat, marker.Position.Lon);
            DrawIssueMarker(canvas, x, y - IssueMarkerLift, marker.IsError);
        }
    }

    // Over the graph: the route as a lime polyline, or a faint red dotted line between the ends when none is found, then a
    // white ring at each end (the end ring red when none is found).
    private void DrawProbe(SKCanvas canvas, MapViewport viewport, AirportEditorProbeOverlay? probe)
    {
        if (probe is null)
        {
            return;
        }

        DrawProbeLine(canvas, viewport, probe);
        if (probe.From is { } from)
        {
            DrawProbeRing(canvas, viewport, from, _probeRingPaint);
        }

        if (probe.To is { } to)
        {
            DrawProbeRing(canvas, viewport, to, probe.NotFound ? _probeNotFoundRingPaint : _probeRingPaint);
        }
    }

    private void DrawProbeLine(SKCanvas canvas, MapViewport viewport, AirportEditorProbeOverlay probe)
    {
        if (probe.NotFound && (probe.From is { } from) && (probe.To is { } to))
        {
            (float x0, float y0) = viewport.LatLonToScreen(from.Lat, from.Lon);
            (float x1, float y1) = viewport.LatLonToScreen(to.Lat, to.Lon);
            canvas.DrawLine(x0, y0, x1, y1, _probeNotFoundLinePaint);
            return;
        }

        if (probe.Route.Count < 2)
        {
            return;
        }

        using var path = new SKPath();
        for (int i = 0; i < probe.Route.Count; i++)
        {
            (float x, float y) = viewport.LatLonToScreen(probe.Route[i].Lat, probe.Route[i].Lon);
            if (i == 0)
            {
                path.MoveTo(x, y);
            }
            else
            {
                path.LineTo(x, y);
            }
        }

        canvas.DrawPath(path, _probeRoutePaint);
    }

    private static void DrawProbeRing(SKCanvas canvas, MapViewport viewport, LatLon at, SKPaint paint)
    {
        (float x, float y) = viewport.LatLonToScreen(at.Lat, at.Lon);
        canvas.DrawCircle(x, y, ProbeRingRadius, paint);
    }

    // Straight edges solid, ramp edges dashed, fillet arcs along their bezier.
    private void DrawGraphEdges(SKCanvas canvas, MapViewport viewport, AirportGroundLayout layout)
    {
        using var straight = new SKPath();
        using var ramp = new SKPath();
        foreach (GroundEdge edge in layout.Edges)
        {
            AddGraphEdge(edge.IsRamp ? ramp : straight, viewport, edge);
        }

        using var arcs = new SKPath();
        foreach (GroundArc arc in layout.Arcs)
        {
            AddGraphArc(arcs, viewport, arc);
        }

        canvas.DrawPath(straight, _graphEdgePaint);
        canvas.DrawPath(ramp, _graphRampPaint);
        canvas.DrawPath(arcs, _graphArcPaint);
    }

    private static void AddGraphEdge(SKPath path, MapViewport viewport, GroundEdge edge)
    {
        (float x0, float y0) = viewport.LatLonToScreen(edge.Nodes[0].Position.Lat, edge.Nodes[0].Position.Lon);
        path.MoveTo(x0, y0);
        foreach ((double lat, double lon) in edge.IntermediatePoints)
        {
            (float x, float y) = viewport.LatLonToScreen(lat, lon);
            path.LineTo(x, y);
        }

        (float x1, float y1) = viewport.LatLonToScreen(edge.Nodes[1].Position.Lat, edge.Nodes[1].Position.Lon);
        path.LineTo(x1, y1);
    }

    private static void AddGraphArc(SKPath path, MapViewport viewport, GroundArc arc)
    {
        CubicBezier bezier = arc.ToBezier();
        for (int step = 0; step <= ArcSteps; step++)
        {
            (double lat, double lon) = bezier.Evaluate((double)step / ArcSteps);
            (float x, float y) = viewport.LatLonToScreen(lat, lon);
            if (step == 0)
            {
                path.MoveTo(x, y);
            }
            else
            {
                path.LineTo(x, y);
            }
        }
    }

    private static void DrawLegendArc(SKCanvas canvas, float x, float y, SKPaint paint)
    {
        using var arc = new SKPath();
        arc.MoveTo(x - 7f, y - 5f);
        arc.QuadTo(x + 6f, y - 5f, x + 6f, y + 6f);
        canvas.DrawPath(arc, paint);
    }

    private void DrawOrphanNode(SKCanvas canvas, float x, float y)
    {
        canvas.DrawCircle(x, y, OrphanRingRadius, _graphOrphanRingPaint);
        canvas.DrawCircle(x, y, OrphanDotRadius, _graphOrphanDotPaint);
    }

    // A warning (amber) or error (red) triangle with an exclamation mark, centred on the point.
    private void DrawIssueMarker(SKCanvas canvas, float x, float y, bool isError)
    {
        const float size = IssueMarkerSize;
        const float height = size * 0.88f;
        using var path = new SKPath();
        path.MoveTo(x, y - (height / 2));
        path.LineTo(x + (size / 2), y + (height / 2));
        path.LineTo(x - (size / 2), y + (height / 2));
        path.Close();
        canvas.DrawPath(path, isError ? _graphErrorPaint : _graphWarningPaint);
        canvas.DrawPath(path, _graphMarkerEdgePaint);
        canvas.DrawRect(x - 0.7f, y - (height / 2) + 3.2f, 1.4f, height * 0.42f, _graphMarkerInkPaint);
        canvas.DrawRect(x - 0.7f, y + (height / 2) - 2.6f, 1.4f, 1.4f, _graphMarkerInkPaint);
    }

    // From the top the legends above it leave (under the marks' legend, or at the top when none is drawn): a dot in each
    // area's colour and the area's label, then the count of the areas the rows leave out. Returns where the next legend
    // starts: under this one, or the top it was given when it draws nothing.
    private float DrawAreaLegend(SKCanvas canvas, MapViewport viewport, IReadOnlyList<AirportEditorAreaLegendRow> rows, float top)
    {
        if (rows.Count == 0)
        {
            return top;
        }

        float left = viewport.PixelWidth - HudInset - LegendWidth;
        var box = SKRect.Create(left, top, LegendWidth, (rows.Count * LegendRowStep) + AreaLegendPad);
        canvas.DrawRoundRect(box, 3f, 3f, _legendFillPaint);
        canvas.DrawRoundRect(box, 3f, 3f, _legendEdgePaint);
        for (int i = 0; i < rows.Count; i++)
        {
            var swatch = new SKPoint(left + LegendSwatchLeft, top + ((i + 1) * LegendRowStep));
            if (rows[i].ColourIndex is int index)
            {
                _areaPaint.Color = AreaColours[index % AreaColours.Length];
                canvas.DrawCircle(swatch.X, swatch.Y, AreaPointRadius, _areaPaint);
            }

            string label = LegendLabel(rows[i], _legendFont, LegendLabelWidth);
            canvas.DrawText(label, left + LegendTextLeft, swatch.Y + 3.5f, SKTextAlign.Left, _legendFont, _hudPaint);
        }

        return box.Bottom + AreaLegendGap;
    }

    /// <summary>The centre of the area legend's swatch dot on a row; the tests read it to probe the frame.</summary>
    /// <param name="left">The legend box's left edge.</param>
    /// <param name="row">The row's place, from zero.</param>
    /// <param name="belowMarks">Whether the legend sits under the marks' legend.</param>
    /// <returns>The dot's centre.</returns>
    internal static SKPoint AreaLegendSwatch(float left, int row, bool belowMarks)
    {
        float top = HudInset + (belowMarks ? LegendHeight + AreaLegendGap : 0f);
        return new SKPoint(left + LegendSwatchLeft, top + ((row + 1) * LegendRowStep));
    }

    // A row's label as it fits the box: its path shortened to its last two segments first, then an ending ellipsis.
    internal static string LegendLabel(AirportEditorAreaLegendRow row, SKFont font, float available)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (font.MeasureText(row.Label) <= available)
        {
            return row.Label;
        }

        string label = row.File is { } file ? row.Label.Replace(file, ShortPath(file), StringComparison.Ordinal) : row.Label;
        return (font.MeasureText(label) <= available) ? label : Ellipsized(label, font, available);
    }

    // A repo-relative path as the legend shows it: an ellipsis and its last two segments.
    private static string ShortPath(string file)
    {
        string[] segments = file.Split('/');
        return segments.Length > 1 ? $"{Ellipsis}/{segments[^2]}/{segments[^1]}" : $"{Ellipsis}/{segments[^1]}";
    }

    // The text cut at the width the font measures, ending in an ellipsis.
    private static string Ellipsized(string text, SKFont font, float available)
    {
        int keep = text.Length - 1;
        while ((keep > 0) && (font.MeasureText(text[..keep] + Ellipsis) > available))
        {
            keep--;
        }

        return text[..keep] + Ellipsis;
    }

    // The colour of the gate area whose stand this is, or null for a stand in no area (and for a spot or a helipad).
    private static SKColor? AreaColourOf(AirportEditorRenderSnapshot snapshot, AirportEditorShape shape)
    {
        if ((shape.Kind != AirportEditorFeatureKind.Parking) || (shape.Label is not { } label))
        {
            return null;
        }

        return snapshot.AreaStands.TryGetValue(label.Trim(), out int index) ? AreaColours[index % AreaColours.Length] : null;
    }

    // Each marked taxiway again over its amber line, in its mark's colour.
    private void DrawMarkedTaxiways(
        SKCanvas canvas,
        MapViewport viewport,
        ImmutableArray<AirportEditorShape> shapes,
        IReadOnlyDictionary<string, MovementAreaMark> marks
    )
    {
        if (marks.Count == 0)
        {
            return;
        }

        using var movement = new SKPath();
        using var nonMovement = new SKPath();
        foreach (AirportEditorShape shape in shapes)
        {
            if (
                (shape.Kind == AirportEditorFeatureKind.Taxiway)
                && (shape.Label is { } name)
                && marks.TryGetValue(name.Trim(), out MovementAreaMark mark)
            )
            {
                AddLine(mark == MovementAreaMark.MovementArea ? movement : nonMovement, viewport, shape);
            }
        }

        canvas.DrawPath(movement, _movementMarkPaint);
        canvas.DrawPath(nonMovement, _nonMovementMarkPaint);
    }

    // Top-right while any taxiway is marked: the two mark colours and the unmarked amber.
    // Top-right while any taxiway is marked; returns where the next legend starts, under it or at the top.
    private float DrawMarkLegend(SKCanvas canvas, MapViewport viewport, IReadOnlyDictionary<string, MovementAreaMark> marks)
    {
        if (marks.Count == 0)
        {
            return HudInset;
        }

        float left = viewport.PixelWidth - HudInset - LegendWidth;
        var box = SKRect.Create(left, HudInset, LegendWidth, LegendHeight);
        canvas.DrawRoundRect(box, 3f, 3f, _legendFillPaint);
        canvas.DrawRoundRect(box, 3f, 3f, _legendEdgePaint);
        DrawLegendRow(canvas, left, HudInset + LegendRowStep, _legendMovementPaint, "Movement area (marked)");
        DrawLegendRow(canvas, left, HudInset + (2 * LegendRowStep), _legendNonMovementPaint, "Non-movement (marked)");
        DrawLegendRow(canvas, left, HudInset + (3 * LegendRowStep), _legendInferredPaint, "Inferred (no mark)");
        return box.Bottom + AreaLegendGap;
    }

    private void DrawLegendRow(SKCanvas canvas, float left, float y, SKPaint line, string text)
    {
        canvas.DrawLine(left + 10f, y, left + 34f, y, line);
        canvas.DrawText(text, left + LegendTextLeft, y + 3.5f, SKTextAlign.Left, _legendFont, _hudPaint);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _runwayPaint.Dispose();
        _taxiwayPaint.Dispose();
        _parkingPaint.Dispose();
        _areaPaint.Dispose();
        _spotPaint.Dispose();
        _taxiwayLabelPaint.Dispose();
        _runwayLabelPaint.Dispose();
        _hudPaint.Dispose();
        _selectedLinePaint.Dispose();
        _selectedRingPaint.Dispose();
        _hoverLinePaint.Dispose();
        _hoverFillPaint.Dispose();
        _handlePaint.Dispose();
        _selectedHandlePaint.Dispose();
        _handleOutlinePaint.Dispose();
        _snapPaint.Dispose();
        _ghostLinePaint.Dispose();
        _ghostDashPaint.PathEffect?.Dispose();
        _ghostDashPaint.Dispose();
        _labelHaloPaint.Dispose();
        _taxiwayLabelFont.Dispose();
        _runwayLabelFont.Dispose();
        _hudFont.Dispose();
        _creditFont.Dispose();
        _movementMarkPaint.Dispose();
        _nonMovementMarkPaint.Dispose();
        _legendMovementPaint.Dispose();
        _legendNonMovementPaint.Dispose();
        _legendInferredPaint.Dispose();
        _legendFillPaint.Dispose();
        _legendEdgePaint.Dispose();
        _legendFont.Dispose();
        _graphEdgePaint.Dispose();
        _graphRampPaint.PathEffect?.Dispose();
        _graphRampPaint.Dispose();
        _graphArcPaint.Dispose();
        _graphNodePaint.Dispose();
        _graphOrphanRingPaint.Dispose();
        _graphOrphanDotPaint.Dispose();
        _graphStandRingPaint.Dispose();
        _graphWarningPaint.Dispose();
        _graphErrorPaint.Dispose();
        _graphMarkerEdgePaint.Dispose();
        _graphMarkerInkPaint.Dispose();
        _probeRoutePaint.Dispose();
        _probeRingPaint.Dispose();
        _probeNotFoundRingPaint.Dispose();
        _probeNotFoundLinePaint.PathEffect?.Dispose();
        _probeNotFoundLinePaint.Dispose();
        DisposeFillet();
    }

    private static SKPaint LinePaint(SKColor color, float width) =>
        new()
        {
            Color = color,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true,
        };

    private static SKPaint DashedPaint(SKColor color, float width) => DashedPaint(color, width, 6f, 4f);

    private static SKPaint DashedPaint(SKColor color, float width, float on, float off)
    {
        SKPaint paint = LinePaint(color, width);
        paint.PathEffect = SKPathEffect.CreateDash([on, off], 0f);
        return paint;
    }

    private static SKPaint FillPaint(SKColor color) =>
        new()
        {
            Color = color,
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

    private static void DrawLines(
        SKCanvas canvas,
        MapViewport viewport,
        ImmutableArray<AirportEditorShape> shapes,
        AirportEditorFeatureKind kind,
        SKPaint paint
    )
    {
        using var path = new SKPath();
        foreach (AirportEditorShape shape in shapes)
        {
            if (shape.Kind == kind)
            {
                AddLine(path, viewport, shape);
            }
        }

        canvas.DrawPath(path, paint);
    }

    private static void AddLine(SKPath path, MapViewport viewport, AirportEditorShape shape)
    {
        for (int i = 0; i < shape.Positions.Length; i++)
        {
            (float x, float y) = viewport.LatLonToScreen(shape.Positions[i].Lat, shape.Positions[i].Lon);
            if (i == 0)
            {
                path.MoveTo(x, y);
            }
            else
            {
                path.LineTo(x, y);
            }
        }
    }

    private static void DrawLine(SKCanvas canvas, MapViewport viewport, AirportEditorShape shape, SKPaint paint)
    {
        using var path = new SKPath();
        AddLine(path, viewport, shape);
        canvas.DrawPath(path, paint);
    }

    private static AirportEditorShape? ShapeOf(AirportEditorScene scene, int? featureIndex) =>
        featureIndex is int index ? scene.Shapes.FirstOrDefault(s => s.FeatureIndex == index) : null;

    private SKPaint NormalPaint(AirportEditorFeatureKind kind) =>
        kind switch
        {
            AirportEditorFeatureKind.Runway => _runwayPaint,
            AirportEditorFeatureKind.Taxiway => _taxiwayPaint,
            AirportEditorFeatureKind.Spot => _spotPaint,
            _ => _parkingPaint,
        };

    // The feature under the pointer, when it is not the selected one: the same shape in translucent white, 2 px wider.
    private void DrawHover(SKCanvas canvas, MapViewport viewport, AirportEditorRenderSnapshot snapshot)
    {
        if (
            (snapshot.Hover is not { } hover)
            || (hover.FeatureIndex == snapshot.SelectedFeatureIndex)
            || (ShapeOf(snapshot.Scene, hover.FeatureIndex) is not { } shape)
        )
        {
            return;
        }

        if (AirportEditorHitTest.IsLine(shape.Kind))
        {
            _hoverLinePaint.StrokeWidth = NormalPaint(shape.Kind).StrokeWidth + HoverExtraWidth;
            DrawLine(canvas, viewport, shape, _hoverLinePaint);
            return;
        }

        (float x, float y) = viewport.LatLonToScreen(shape.Positions[0].Lat, shape.Positions[0].Lon);
        canvas.DrawCircle(x, y, PointRadius + (HoverExtraWidth / 2), _hoverFillPaint);
    }

    // The selected line: an amber stroke 3 px wider under its own stroke, then its vertex handles. The selected point:
    // an amber ring 4 px outside it.
    private void DrawSelection(SKCanvas canvas, MapViewport viewport, AirportEditorRenderSnapshot snapshot)
    {
        if (ShapeOf(snapshot.Scene, snapshot.SelectedFeatureIndex) is not { } shape)
        {
            return;
        }

        if (!AirportEditorHitTest.IsLine(shape.Kind))
        {
            (float x, float y) = viewport.LatLonToScreen(shape.Positions[0].Lat, shape.Positions[0].Lon);
            canvas.DrawCircle(x, y, PointRadius + SelectedRingExtraRadius, _selectedRingPaint);
            return;
        }

        SKPaint normal = NormalPaint(shape.Kind);
        _selectedLinePaint.StrokeWidth = normal.StrokeWidth + SelectedLineExtraWidth;
        DrawLine(canvas, viewport, shape, _selectedLinePaint);
        DrawLine(canvas, viewport, shape, normal);
        int? hovered = (snapshot.Hover is { } hover) && (hover.FeatureIndex == shape.FeatureIndex) ? hover.VertexIndex : null;
        DrawHandles(canvas, viewport, shape, snapshot.SelectedVertexIndex, hovered);
    }

    // White handles on every vertex; the selected one larger and amber, a hovered one larger.
    private void DrawHandles(SKCanvas canvas, MapViewport viewport, AirportEditorShape shape, int? selected, int? hovered)
    {
        for (int i = 0; i < shape.Positions.Length; i++)
        {
            (float x, float y) = viewport.LatLonToScreen(shape.Positions[i].Lat, shape.Positions[i].Lon);
            bool isSelected = i == selected;
            float radius = (isSelected || (i == hovered)) ? ActiveHandleRadius : HandleRadius;
            canvas.DrawCircle(x, y, radius, isSelected ? _selectedHandlePaint : _handlePaint);
            canvas.DrawCircle(x, y, radius, _handleOutlinePaint);
        }
    }

    // The drawing's unsaved vertices joined in white with their handles, and a dashed white line from the last one to the
    // cursor.
    private void DrawGhost(SKCanvas canvas, MapViewport viewport, AirportEditorDrawGhost? ghost)
    {
        if ((ghost is null) || (ghost.Vertices.IsEmpty))
        {
            return;
        }

        using var path = new SKPath();
        foreach (MapPosition vertex in ghost.Vertices)
        {
            (float x, float y) = viewport.LatLonToScreen(vertex.Lat, vertex.Lon);
            if (path.IsEmpty)
            {
                path.MoveTo(x, y);
            }
            else
            {
                path.LineTo(x, y);
            }
        }

        canvas.DrawPath(path, _ghostLinePaint);
        if (ghost.Cursor is { } cursor)
        {
            (float fromX, float fromY) = viewport.LatLonToScreen(ghost.Vertices[^1].Lat, ghost.Vertices[^1].Lon);
            (float toX, float toY) = viewport.LatLonToScreen(cursor.Lat, cursor.Lon);
            canvas.DrawLine(fromX, fromY, toX, toY, _ghostDashPaint);
        }

        foreach (MapPosition vertex in ghost.Vertices)
        {
            (float x, float y) = viewport.LatLonToScreen(vertex.Lat, vertex.Lon);
            canvas.DrawCircle(x, y, HandleRadius, _handlePaint);
            canvas.DrawCircle(x, y, HandleRadius, _handleOutlinePaint);
        }
    }

    // A magenta cross and ring on the snap target.
    private void DrawSnapCrosshair(SKCanvas canvas, MapViewport viewport, MapPosition? snapAt)
    {
        if (snapAt is not { } at)
        {
            return;
        }

        (float x, float y) = viewport.LatLonToScreen(at.Lat, at.Lon);
        canvas.DrawLine(x - CrosshairArm, y, x + CrosshairArm, y, _snapPaint);
        canvas.DrawLine(x, y - CrosshairArm, x, y + CrosshairArm, _snapPaint);
        canvas.DrawCircle(x, y, CrosshairRadius, _snapPaint);
    }

    // Each taxiway's and runway's name at the middle of its middle segment.
    private void DrawLineLabels(SKCanvas canvas, MapViewport viewport, ImmutableArray<AirportEditorShape> shapes)
    {
        foreach (AirportEditorShape shape in shapes)
        {
            (SKFont font, SKPaint paint)? style = shape.Kind switch
            {
                AirportEditorFeatureKind.Taxiway => (_taxiwayLabelFont, _taxiwayLabelPaint),
                AirportEditorFeatureKind.Runway => (_runwayLabelFont, _runwayLabelPaint),
                _ => null,
            };
            if ((style is not { } s) || (shape.Label is null))
            {
                continue;
            }

            int after = shape.Positions.Length / 2;
            MapPosition a = shape.Positions[after - 1];
            MapPosition b = shape.Positions[after];
            (float x, float y) = viewport.LatLonToScreen((a.Lat + b.Lat) / 2, (a.Lon + b.Lon) / 2);
            DrawHaloText(canvas, shape.Label, new SKPoint(x, y + (s.font.Size / 2) - 1), SKTextAlign.Center, s.font, s.paint);
        }
    }

    private void DrawHaloText(SKCanvas canvas, string text, SKPoint at, SKTextAlign align, SKFont font, SKPaint paint)
    {
        canvas.DrawText(text, at.X, at.Y, align, font, _labelHaloPaint);
        canvas.DrawText(text, at.X, at.Y, align, font, paint);
    }
}
