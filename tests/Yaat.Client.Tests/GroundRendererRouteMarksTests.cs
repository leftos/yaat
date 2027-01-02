using SkiaSharp;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Tests.TestHelpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Map;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Tests;

/// <summary>
/// Renders ground view frames (<see cref="GroundRenderer.Render"/>) of KOAK's hold-short bars with route marks at B's 28R bar, and
/// probes the bars, their tags and the Hold short filter's own labels.
/// </summary>
public class GroundRendererRouteMarksTests
{
    private const int SurfacePx = 600;
    private const double FeetPerDegLat = 364_567.2;
    private const float PxPerFt = 0.5f;

    /// <summary>The bar's half length, and how far beyond its end a tag starts.</summary>
    private const float HalfBarPx = 13f;
    private const float TagGapPx = 6f;

    private static readonly SKColor OtherRoute = SKColor.Parse("#FFE66D");

    private readonly RouteMark _stop;

    public GroundRendererRouteMarksTests()
    {
        AircraftModel ac = new OakMarkedTaxi("TAXI D C B RWY 28L").Sent();
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => ac);
        vm.SetTaxiRouteMode(OakMarkedTaxi.Callsign, TaxiRouteDisplayMode.AlwaysShow);
        _stop = Assert.Single(vm.ShownRouteMarks!).Marks[0];
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70)]
    public void EachBar_IsDrawnInItsColor_SquareToTheRoute(double rotationDeg)
    {
        MapViewport vp = Viewport(rotationDeg);
        foreach ((RouteMark mark, SKColor color) in new[] { (_stop, GroundRenderer.RouteStopColor), (Approved(), GroundRenderer.RouteApprovedColor) })
        {
            using SKBitmap bitmap = Render(vp, GroundFilterMode.Off, Pointed(mark));

            foreach (float across in new[] { -10f, 0f, 10f })
            {
                Assert.Equal(color, PixelAt(bitmap, OnTheBar(vp, mark, across, 0)));
            }

            Assert.NotEqual(color, PixelAt(bitmap, OnTheBar(vp, mark, 0, 10)));
        }
    }

    [Fact]
    public void AStop_HasAnOrangeTagOnBlack_AndAnApprovedCrossingNone()
    {
        MapViewport vp = Viewport(0);
        using SKBitmap stop = Render(vp, GroundFilterMode.Off, Pointed(_stop));
        using SKBitmap approved = Render(vp, GroundFilterMode.Off, Pointed(Approved()));

        List<SKColor> tag = RightOf(vp, stop, _stop);
        Assert.Contains(GroundRenderer.RouteStopColor, tag);
        Assert.Contains(SKColors.Black, tag);
        SKColor background = approved.GetPixel(1, 1);
        Assert.All(RightOf(vp, approved, _stop), pixel => Assert.Equal(background, pixel));
    }

    [Fact]
    public void ALineUpTag_IsWhiteOnDark_AndATakeoffTagDarkOnGreen()
    {
        MapViewport vp = Viewport(0);
        using SKBitmap lineUp = Render(vp, GroundFilterMode.Off, Pointed(_stop with { Kind = RouteMarkKind.LineUp, Text = "LUAW 28R" }));
        using SKBitmap takeoff = Render(vp, GroundFilterMode.Off, Pointed(_stop with { Kind = RouteMarkKind.Takeoff, Text = "CTO 28R" }));

        List<SKColor> lineUpTag = RightOf(vp, lineUp, _stop);
        Assert.Contains(lineUpTag, IsNearlyWhite);
        Assert.True(Share(lineUpTag, GroundRenderer.RouteApprovedColor) < 0.3, "the LUAW tag should only be edged in green");
        List<SKColor> takeoffTag = RightOf(vp, takeoff, _stop);
        Assert.DoesNotContain(takeoffTag, IsNearlyWhite);
        Assert.True(Share(takeoffTag, GroundRenderer.RouteApprovedColor) > 0.3, "the CTO tag should be solid green");
    }

    [Fact]
    public void WithNoMarks_NeitherColorIsDrawn()
    {
        using SKBitmap bitmap = Render(Viewport(0), GroundFilterMode.LabelsAndIcons);

        Assert.DoesNotContain(GroundRenderer.RouteStopColor, bitmap.Pixels);
        Assert.DoesNotContain(GroundRenderer.RouteApprovedColor, bitmap.Pixels);
    }

    /// <summary>The pointed route's bar keeps its place, the other stands off up the route; each has a dot in its route's color.</summary>
    [Fact]
    public void TwoRoutesAtOneBar_BothShow_KeyedByTheirRoutes()
    {
        MapViewport vp = Viewport(0);
        RouteMark takeoff = _stop with { Kind = RouteMarkKind.Takeoff, Text = "CTO 28R" };

        using SKBitmap bitmap = Render(vp, GroundFilterMode.Off, Pointed(_stop), new MarkedRoute(OtherRoute, IsPointedAt: false, [takeoff]));

        Assert.Equal(GroundRenderer.RouteStopColor, PixelAt(bitmap, OnTheBar(vp, _stop, 0, 0)));
        Assert.Equal(GroundRenderer.RouteApprovedColor, PixelAt(bitmap, OnTheBar(vp, _stop, 0, -9)));
        float dot = (OnTheBar(vp, _stop, HalfBarPx, 0).X < OnTheBar(vp, _stop, -HalfBarPx, 0).X) ? HalfBarPx + 3.5f : -HalfBarPx - 3.5f;
        Assert.Equal(SKColors.White, PixelAt(bitmap, OnTheBar(vp, _stop, dot, 0)));
        Assert.Equal(OtherRoute, PixelAt(bitmap, OnTheBar(vp, _stop, dot, -9)));
        List<SKColor> tags = Beside(vp, bitmap, _stop, 1, 30);
        Assert.Contains(GroundRenderer.RouteStopColor, tags);
        Assert.Contains(GroundRenderer.RouteApprovedColor, tags);
        Assert.Contains(OtherRoute, tags);

        using SKBitmap alone = Render(vp, GroundFilterMode.Off, Pointed(_stop));
        Assert.NotEqual(SKColors.White, PixelAt(alone, OnTheBar(vp, _stop, dot, 0)));
    }

    [Fact]
    public void AMarkedBar_LosesTheFiltersLabel_AndAnUnmarkedOneKeepsIt()
    {
        MapViewport vp = Viewport(0);

        Assert.False(FilterLabels(vp, Pointed(Approved())));
        Assert.True(FilterLabels(vp, Pointed(Approved() with { NodeId = -1 })));
    }

    /// <summary>Two bars so close that the second's tag has no room on its right: it goes to the left, and not when it is alone.</summary>
    [Fact]
    public void ATagWithItsRightTaken_GoesToTheLeft()
    {
        MapViewport vp = Viewport(0);
        RouteMark second = _stop with { NodeId = -1, Kind = RouteMarkKind.Takeoff, Text = "CTO 28R" };

        using SKBitmap both = Render(vp, GroundFilterMode.Off, Pointed(_stop, second));
        using SKBitmap alone = Render(vp, GroundFilterMode.Off, Pointed(second));

        Assert.True(Share(LeftOf(vp, both, second), GroundRenderer.RouteApprovedColor) > 0.3, "the second tag should stand left of its bar");
        Assert.DoesNotContain(GroundRenderer.RouteApprovedColor, LeftOf(vp, alone, second));
    }

    private RouteMark Approved() => _stop with { Kind = RouteMarkKind.Approved, Text = null };

    private static MarkedRoute Pointed(params RouteMark[] marks) => new(SKColors.White, IsPointedAt: true, marks);

    /// <summary>Whether the Hold short filter's label changes the frame beside the bar, against the same frame with its icons alone.</summary>
    private bool FilterLabels(MapViewport vp, MarkedRoute route)
    {
        using SKBitmap labels = Render(vp, GroundFilterMode.LabelsAndIcons, route);
        using SKBitmap icons = Render(vp, GroundFilterMode.IconsOnly, route);
        (float x, float y) = vp.LatLonToScreen(_stop.Place.Lat, _stop.Place.Lon);
        var label = new SKRectI((int)x + 5, (int)y - 14, (int)x + 30, (int)y - 2);
        return !Box(labels, label).SequenceEqual(Box(icons, label));
    }

    private MapViewport Viewport(double rotationDeg) =>
        new()
        {
            CenterLat = _stop.Place.Lat,
            CenterLon = _stop.Place.Lon,
            Zoom = PxPerFt * FeetPerDegLat / 5000.0,
            PixelWidth = SurfacePx,
            PixelHeight = SurfacePx,
            RotationDeg = rotationDeg,
        };

    /// <summary>
    /// A screen point <paramref name="across"/> px along the bar from its middle and <paramref name="ahead"/> px on along the route.
    /// </summary>
    private static (float X, float Y) OnTheBar(MapViewport vp, RouteMark mark, float across, float ahead)
    {
        (float x, float y) = vp.LatLonToScreen(mark.Place.Lat, mark.Place.Lon);
        (float sin, float cos) = MathF.SinCos((float)((mark.RouteBearingDeg - vp.RotationDeg) * Math.PI / 180.0));
        return (x + (across * cos) + (ahead * sin), y + (across * sin) - (ahead * cos));
    }

    /// <summary>The pixels where a tag right of the bar stands.</summary>
    private static List<SKColor> RightOf(MapViewport vp, SKBitmap bitmap, RouteMark mark) => Beside(vp, bitmap, mark, 1, 9);

    private static List<SKColor> LeftOf(MapViewport vp, SKBitmap bitmap, RouteMark mark) => Beside(vp, bitmap, mark, -1, 9);

    private static List<SKColor> Beside(MapViewport vp, SKBitmap bitmap, RouteMark mark, int side, int halfHeight)
    {
        (float X, float Y) a = OnTheBar(vp, mark, -HalfBarPx, 0);
        (float X, float Y) b = OnTheBar(vp, mark, HalfBarPx, 0);
        (float X, float Y) end = ((a.X > b.X) == (side > 0)) ? a : b;
        float from = end.X + (side * (TagGapPx - 3));
        float to = end.X + (side * (TagGapPx + 45));
        return Box(bitmap, new SKRectI((int)Math.Min(from, to), (int)end.Y - halfHeight, (int)Math.Max(from, to), (int)end.Y + halfHeight));
    }

    private static List<SKColor> Box(SKBitmap bitmap, SKRectI box) =>
        [.. from y in Enumerable.Range(box.Top, box.Height) from x in Enumerable.Range(box.Left, box.Width) select bitmap.GetPixel(x, y)];

    private static double Share(List<SKColor> pixels, SKColor color) => pixels.Count(pixel => pixel == color) / (double)pixels.Count;

    private static bool IsNearlyWhite(SKColor pixel) => (pixel.Red > 230) && (pixel.Green > 230) && (pixel.Blue > 230);

    private static SKColor PixelAt(SKBitmap bitmap, (float X, float Y) at) => bitmap.GetPixel((int)MathF.Round(at.X), (int)MathF.Round(at.Y));

    private static GroundLayoutDto Bars() =>
        new(
            "OAK",
            [
                .. OakMarkedTaxi
                    .Layout.Nodes.Values.Where(node => node.Type == GroundNodeType.RunwayHoldShort)
                    .Select(node => new GroundNodeDto(
                        node.Id,
                        node.Position.Lat,
                        node.Position.Lon,
                        node.Type.ToString(),
                        null,
                        null,
                        node.RunwayId?.ToString(),
                        null
                    )),
            ],
            [],
            null,
            null,
            null,
            IsRunwaysOnly: false
        );

    private static SKBitmap Render(MapViewport vp, GroundFilterMode showHoldShort, params MarkedRoute[] routes)
    {
        var bitmap = new SKBitmap(SurfacePx, SurfacePx);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new GroundRenderer();
        renderer.ShownRouteMarks = routes.Length == 0 ? null : routes;
        renderer.Render(
            canvas,
            vp,
            Bars(),
            [],
            selectedAircraft: null,
            hoveredNodeId: null,
            hoveredRunwayEnd: null,
            hoverRoute: null,
            previewRoute: null,
            scopePreview: null,
            drawnRoutePreview: null,
            drawHoverPreview: null,
            drawWaypoints: null,
            pushWaypointMarks: null,
            pushPlan: null,
            towPreview: null,
            dataBlockOffsets: null,
            deconflictOffsets: null,
            showDebugInfo: false,
            cornerLines: [],
            showRunwayLabels: false,
            showTaxiwayLabels: false,
            showHoldShort: showHoldShort,
            showParking: GroundFilterMode.Off,
            showSpot: GroundFilterMode.Off,
            shownTaxiRoutes: null,
            highlightedCallsigns: null,
            hiddenDataBlockCallsigns: null,
            backgroundImage: null,
            towerCabMap: null,
            showSatelliteImage: false,
            satelliteImageBrightness: 100,
            showVideoMapOverlay: false,
            videoMapOverlayBrightness: 100,
            showYaatLayout: true,
            yaatLayoutBrightness: 100,
            showAdwMarkings: false,
            ctrlNodeHover: null
        );
        return bitmap;
    }
}
