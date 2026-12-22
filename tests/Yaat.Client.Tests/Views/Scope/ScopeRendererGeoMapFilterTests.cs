using SkiaSharp;
using Xunit;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Sim.Data;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Pins how <see cref="ScopeRenderer"/> draws video-map lines by the snapshot's ERAM GeoMap filters: no filters draws every
/// line, otherwise a line draws when it is in filter 0 or in a filter that is on.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeRendererGeoMapFilterTests
{
    private const float FontSize = 12f;
    private const int Width = 1000;
    private const int Height = 800;

    // The latitudes of the two horizontal test lines: one in filter 1, one in filter 0.
    private const double Filter1Lat = 37.01;
    private const double Filter0Lat = 36.99;

    private static readonly ScopePalette NoTints = new(null, null, SKColors.White, null);

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = Width,
            PixelHeight = Height,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    private static VideoMapLine HorizontalLine(double lat, ulong filterMask) =>
        new() { Points = [(lat, -122.01), (lat, -121.99)], FilterMask = filterMask };

    private static SKBitmap Render(ulong? drawFilters)
    {
        VideoMapData map = new() { MapId = "geo", Lines = [HorizontalLine(Filter1Lat, 1UL << 1), HorizontalLine(Filter0Lat, 1UL)] };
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
                MapDrawFilters = drawFilters,
            }
        );
        canvas.Flush();
        return bitmap;
    }

    // Whether any pixel around the screen midpoint of the horizontal line at lat is lit.
    private static bool LineLit(SKBitmap bitmap, double lat)
    {
        (float x, float y) = Viewport().LatLonToScreen(lat, -122.0);
        for (int px = (int)x - 2; px <= (int)x + 2; px++)
        {
            for (int py = (int)y - 2; py <= (int)y + 2; py++)
            {
                SKColor c = bitmap.GetPixel(px, py);
                if ((c.Red + c.Green + c.Blue) > 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    [Fact]
    public void NoFilters_DrawsEveryLine()
    {
        using SKBitmap bitmap = Render(null);

        Assert.True(LineLit(bitmap, Filter1Lat));
        Assert.True(LineLit(bitmap, Filter0Lat));
    }

    [Fact]
    public void NoFilterOn_DrawsOnlyFilterZero()
    {
        using SKBitmap bitmap = Render(0);

        Assert.False(LineLit(bitmap, Filter1Lat));
        Assert.True(LineLit(bitmap, Filter0Lat));
    }

    [Fact]
    public void FilterOneOn_DrawsItsLine()
    {
        using SKBitmap bitmap = Render(1UL << 1);

        Assert.True(LineLit(bitmap, Filter1Lat));
        Assert.True(LineLit(bitmap, Filter0Lat));
    }
}
