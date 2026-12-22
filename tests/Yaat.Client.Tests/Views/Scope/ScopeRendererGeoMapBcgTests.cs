using SkiaSharp;
using Xunit;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Sim.Data;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Pins how <see cref="ScopeRenderer"/> colours video-map lines by the snapshot's ERAM BCG brightness: each line in white
/// scaled by its BCG's value, none at 0, a BCG outside 1 to 40 clamped into it, and brighter groups drawn over dimmer ones;
/// with no BCG brightness the maps keep their MAP A and MAP B colours.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeRendererGeoMapBcgTests
{
    private const float FontSize = 12f;
    private const int Width = 1000;
    private const int Height = 800;

    private const double UpperLat = 37.01;
    private const double LowerLat = 36.99;
    private const double CrossLon = -122.0;

    private static readonly ScopePalette NoTints = new(null, null, SKColors.White, null);

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = Width,
            PixelHeight = Height,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    private static VideoMapLine Horizontal(double lat, int bcg) =>
        new()
        {
            Points = [(lat, -122.02), (lat, -121.98)],
            FilterMask = 1UL,
            Bcg = bcg,
        };

    private static VideoMapLine Vertical(double lon, int bcg) =>
        new()
        {
            Points = [(36.98, lon), (37.02, lon)],
            FilterMask = 1UL,
            Bcg = bcg,
        };

    // Every BCG at 12 but the ones given.
    private static int[] Bcgs(params (int Bcg, int Value)[] values)
    {
        int[] all = [.. Enumerable.Repeat(12, 40)];
        foreach ((int bcg, int value) in values)
        {
            all[bcg - 1] = value;
        }

        return all;
    }

    private static SKColor Grey(int percent) => ScopeBrightness.Apply(new SKColor(243, 243, 243), percent);

    private static SKBitmap Render(IReadOnlyList<VideoMapLine> lines, IReadOnlyList<int>? bcgBrightness)
    {
        VideoMapData map = new() { MapId = "geo", Lines = [.. lines] };
        var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new ScopeRenderer();
        renderer.Render(
            canvas,
            Viewport(),
            new ScopeRenderSnapshot(
                new ScopeFrame(ScopeTemplates.StarsId, []) { SymbolTemplateId = ScopeTemplates.StarsId },
                [map],
                new Dictionary<string, string>(),
                ScopeBrightness.Default,
                FontSize,
                NoTints,
                [],
                null,
                new Dictionary<int, SKRect>(),
                null,
                null
            )
            {
                MapDrawFilters = (bcgBrightness is null) ? null : 0UL,
                MapBcgBrightness = bcgBrightness,
            }
        );
        canvas.Flush();
        return bitmap;
    }

    // The distinct lit colours around the screen point of lat, lon.
    private static List<SKColor> LitColors(SKBitmap bitmap, double lat, double lon)
    {
        (float x, float y) = Viewport().LatLonToScreen(lat, lon);
        var colors = new List<SKColor>();
        for (int px = (int)x - 2; px <= (int)x + 2; px++)
        {
            for (int py = (int)y - 2; py <= (int)y + 2; py++)
            {
                SKColor c = bitmap.GetPixel(px, py);
                if (((c.Red + c.Green + c.Blue) > 0) && !colors.Contains(c))
                {
                    colors.Add(c);
                }
            }
        }

        return colors;
    }

    // The first lit row in the column of lon, scanning from the top.
    private static int FirstLitRow(SKBitmap bitmap, double lon)
    {
        int column = (int)Viewport().LatLonToScreen(37.0, lon).X;
        return Enumerable.Range(0, Height).First(row => bitmap.GetPixel(column, row) != SKColors.Black);
    }

    // The first lit column in the row of lat, scanning from the left.
    private static int FirstLitColumn(SKBitmap bitmap, double lat)
    {
        int row = (int)Viewport().LatLonToScreen(lat, -122.0).Y;
        return Enumerable.Range(0, Width).First(column => bitmap.GetPixel(column, row) != SKColors.Black);
    }

    [Fact]
    public void ALineAtTheDefaultTwelve_DrawsInWhiteScaledToTwelvePercent()
    {
        using SKBitmap bitmap = Render([Horizontal(UpperLat, 3)], Bcgs());

        Assert.Equal(new SKColor(29, 29, 29), Grey(12));
        Assert.Equal([new SKColor(29, 29, 29)], LitColors(bitmap, UpperLat, -122.0));
    }

    [Fact]
    public void ALineWhoseBcgIsAtZero_DrawsNothing()
    {
        using SKBitmap bitmap = Render([Horizontal(UpperLat, 3)], Bcgs((3, 0)));

        Assert.Empty(LitColors(bitmap, UpperLat, -122.0));
    }

    [Fact]
    public void LinesWithBcgsOutsideOneToForty_TakeBcgOnesAndBcgFortysValues()
    {
        using SKBitmap bitmap = Render([Horizontal(UpperLat, 0), Horizontal(LowerLat, 57)], Bcgs((1, 40), (40, 80)));

        Assert.Equal([Grey(40)], LitColors(bitmap, UpperLat, -122.0));
        Assert.Equal([Grey(80)], LitColors(bitmap, LowerLat, -122.0));
    }

    [Fact]
    public void WhereTwoBcgsCross_TheBrighterOneIsOnTop()
    {
        // The brighter line comes first in the map, so map order alone would put the dimmer one on top.
        using SKBitmap bitmap = Render([Vertical(CrossLon, 5), Horizontal(37.0, 6)], Bcgs((5, 80), (6, 20)));
        int row = FirstLitRow(bitmap, -122.015);
        int column = FirstLitColumn(bitmap, 37.015);

        Assert.Equal(Grey(20), bitmap.GetPixel((int)Viewport().LatLonToScreen(37.0, -122.015).X, row));
        Assert.Equal(Grey(80), bitmap.GetPixel(column, (int)Viewport().LatLonToScreen(37.015, -122.0).Y));
        Assert.Equal(Grey(80), bitmap.GetPixel(column, row));
    }

    [Fact]
    public void NoBcgBrightness_DrawsTheLineInMapAsColour()
    {
        using SKBitmap bitmap = Render([Horizontal(UpperLat, 3)], null);

        Assert.Equal([new SKColor(160, 160, 160)], LitColors(bitmap, UpperLat, -122.0));
    }
}
