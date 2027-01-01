using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Map;

namespace Yaat.Client.Tests;

/// <summary>
/// The ground view's clock line: the first line at the top left (x 10, baseline y 20), light gray, with the weather line, or
/// the note standing in for it, one line below; drawn also when there is no weather.
/// </summary>
public class GroundRendererClockLineTests
{
    private const int SurfacePx = 400;

    [Fact]
    public void CornerLines_TheClockFirst_ThenTheWeather()
    {
        Assert.Equal(["1523/41  +00:42:17", "KSFO 29012KT"], GroundRenderer.CornerLines("1523/41  +00:42:17", "KSFO 29012KT"));
        Assert.Equal(["1523/41"], GroundRenderer.CornerLines("1523/41", null));
        Assert.Equal(["KSFO 29012KT"], GroundRenderer.CornerLines(null, "KSFO 29012KT"));
        Assert.Empty(GroundRenderer.CornerLines(null, null));
    }

    [Fact]
    public void Render_ClockWithNoWeather_DrawsTheClockAtTheTopLeft()
    {
        using SKBitmap clock = Render("1523/41");
        using SKBitmap none = Render(null);

        // The first line's baseline is y 20: the digits span about y 10 to 20 from x 10.
        var line = new SKRectI(10, 8, 70, 21);
        SKColor background = none.GetPixel(1, 1);
        Assert.All(Pixels(none, line), c => Assert.Equal(background, c));
        Assert.Contains(Pixels(clock, line), c => (c.Red > 120) && (c.Green > 120) && (c.Blue > 120));
    }

    private static IEnumerable<SKColor> Pixels(SKBitmap bitmap, SKRectI rect)
    {
        for (int x = rect.Left; x < rect.Right; x++)
        {
            for (int y = rect.Top; y < rect.Bottom; y++)
            {
                yield return bitmap.GetPixel(x, y);
            }
        }
    }

    private static SKBitmap Render(string? clockLine)
    {
        var bitmap = new SKBitmap(SurfacePx, SurfacePx);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new GroundRenderer();
        var vp = new MapViewport
        {
            CenterLat = 38.7,
            CenterLon = -121.6,
            Zoom = 1.0,
            PixelWidth = SurfacePx,
            PixelHeight = SurfacePx,
        };
        renderer.Render(
            canvas,
            vp,
            new GroundLayoutDto("SMF", [], [], null, [], null, IsRunwaysOnly: false),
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
            cornerLines: GroundRenderer.CornerLines(clockLine, null),
            showRunwayLabels: false,
            showTaxiwayLabels: false,
            showHoldShort: GroundFilterMode.Off,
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
