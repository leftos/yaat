using SkiaSharp;
using Xunit;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Sim.Data;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Pins how <see cref="ScopeRenderer"/> draws the room's NEXRAD picture under the ERAM look, as CRC's ViewNexrad does: level 1
/// draws extreme cells solid cyan, 2 adds heavy cells as a 4 px cyan and black checker, 3 adds moderate cells solid blue, 0
/// draws none; the colours follow the NEXRAD BCG, the cells sit at their lat/lon in a rotated view, video map lines draw over
/// them, and nothing draws under STARS.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeNexradRenderTests
{
    private const int Width = 1000;
    private const int Height = 800;

    // CRC's NEXRAD cyan (0,188,174) and blue (0,0,188) at the NEXRAD BCG's default 50, duplicated rather than exposed.
    private static readonly SKColor Cyan = new(0, 94, 87);
    private static readonly SKColor Blue = new(0, 0, 94);

    // One row of four cells, west to east: extreme, heavy, moderate, light; each 0.02 deg wide and 0.04 deg tall.
    private static readonly NexradBounds Bounds = new(North: 37.02, South: 36.98, West: -122.04, East: -121.96);
    private static readonly double[] CellLons = [-122.03, -122.01, -121.99, -121.97];
    private const int ExtremeCell = 0;
    private const int HeavyCell = 1;
    private const int ModerateCell = 2;
    private const int LightCell = 3;

    /// <summary>One render: the NEXRAD levels, whether the picture is in, the frame's template, the ERAM brightness, the view and maps.</summary>
    private sealed record Case
    {
        public int Levels { get; init; } = NexradPicture.DefaultLevels;
        public bool WithPicture { get; init; } = true;
        public string TemplateId { get; init; } = ScopeTemplates.EramId;
        public EramBrightness Eram { get; init; } = EramBrightness.Default;
        public MapViewport View { get; init; } = Viewport();
        public IReadOnlyList<VideoMapData> Maps { get; init; } = [];
    }

    private static readonly NexradPicture Picture = NexradPicture.FromPng(
        NexradTestImages.Png(4, [0xFF8800FFu, 0xEAC303FFu, 0x139816FFu, 0xC8CBB4FFu]),
        Bounds
    )!;

    [Fact]
    public void Levels3_DrawExtremeCyan_HeavyChecker_ModerateBlue_AndLightNothing()
    {
        using SKBitmap bitmap = Render(new Case { Levels = 3 });

        Assert.Equal(Cyan, CellPixel(bitmap, ExtremeCell, Viewport()));
        AssertChecker(bitmap, HeavyCell, Cyan);
        Assert.Equal(Blue, CellPixel(bitmap, ModerateCell, Viewport()));
        Assert.Equal(SKColors.Black, CellPixel(bitmap, LightCell, Viewport()));
    }

    [Fact]
    public void Levels2_DropModerate()
    {
        using SKBitmap bitmap = Render(new Case { Levels = 2 });

        Assert.Equal(Cyan, CellPixel(bitmap, ExtremeCell, Viewport()));
        AssertChecker(bitmap, HeavyCell, Cyan);
        Assert.Equal(SKColors.Black, CellPixel(bitmap, ModerateCell, Viewport()));
    }

    [Fact]
    public void Levels1_DrawExtremeOnly()
    {
        using SKBitmap bitmap = Render(new Case { Levels = 1 });

        Assert.Equal(Cyan, CellPixel(bitmap, ExtremeCell, Viewport()));
        AssertAllBlack(bitmap, HeavyCell);
        Assert.Equal(SKColors.Black, CellPixel(bitmap, ModerateCell, Viewport()));
    }

    [Fact]
    public void Levels0_DrawNothing()
    {
        using SKBitmap bitmap = Render(new Case { Levels = 0 });

        Assert.All([ExtremeCell, ModerateCell, LightCell], cell => Assert.Equal(SKColors.Black, CellPixel(bitmap, cell, Viewport())));
        AssertAllBlack(bitmap, HeavyCell);
    }

    [Fact]
    public void NoPicture_DrawsNothing()
    {
        using SKBitmap bitmap = Render(new Case { WithPicture = false });

        Assert.Equal(SKColors.Black, CellPixel(bitmap, ExtremeCell, Viewport()));
        Assert.Equal(SKColors.Black, CellPixel(bitmap, ModerateCell, Viewport()));
    }

    [Fact]
    public void UnderStars_NothingDraws()
    {
        using SKBitmap bitmap = Render(new Case { TemplateId = ScopeTemplates.StarsId });

        Assert.Equal(SKColors.Black, CellPixel(bitmap, ExtremeCell, Viewport()));
        AssertAllBlack(bitmap, HeavyCell);
        Assert.Equal(SKColors.Black, CellPixel(bitmap, ModerateCell, Viewport()));
    }

    [Fact]
    public void NexradBcg100_DrawsCrcsFullColours()
    {
        EramBrightness bright = EramBrightness.Default.With(EramBcg.Nexrad, 100);

        using SKBitmap bitmap = Render(new Case { Eram = bright });

        Assert.Equal(new SKColor(0, 188, 174), CellPixel(bitmap, ExtremeCell, Viewport()));
        Assert.Equal(new SKColor(0, 0, 188), CellPixel(bitmap, ModerateCell, Viewport()));
    }

    [Fact]
    public void RotatedView_StillLandsEachCellOnItsLatLon()
    {
        MapViewport rotated = Viewport();
        rotated.RotationDeg = 30;

        using SKBitmap bitmap = Render(new Case { View = rotated });

        Assert.NotEqual(Viewport().LatLonToScreen(37.0, CellLons[ExtremeCell]), rotated.LatLonToScreen(37.0, CellLons[ExtremeCell]));
        Assert.Equal(Cyan, CellPixel(bitmap, ExtremeCell, rotated));
        Assert.Equal(Blue, CellPixel(bitmap, ModerateCell, rotated));
        Assert.Equal(SKColors.Black, CellPixel(bitmap, LightCell, rotated));
    }

    [Fact]
    public void AVideoMapLine_DrawsOverTheCells()
    {
        var map = new VideoMapData { MapId = "m1", Lines = [new VideoMapLine { Points = [(37.0, -122.04), (37.0, -121.96)] }] };

        using SKBitmap bitmap = Render(new Case { Maps = [map] });

        (float x, float y) = Viewport().LatLonToScreen(37.0, CellLons[ExtremeCell]);
        var onLine = new List<SKColor>();
        for (int dy = -2; dy <= 2; dy++)
        {
            onLine.Add(bitmap.GetPixel((int)x, (int)y + dy));
        }

        Assert.Contains(onLine, c => c.Red > 0);
    }

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = Width,
            PixelHeight = Height,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    private static SKBitmap Render(Case c)
    {
        var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new ScopeRenderer();
        var snapshot = new ScopeRenderSnapshot(
            new ScopeFrame(c.TemplateId, []) { SymbolTemplateId = c.TemplateId },
            c.Maps,
            new Dictionary<string, string>(),
            ScopeBrightness.Default,
            12f,
            new ScopePalette(null, null, SKColors.White, null),
            [],
            null,
            new Dictionary<int, SKRect>(),
            null,
            null
        )
        {
            EramBrightness = c.Eram,
            Nexrad = c.WithPicture ? Picture : null,
            NexradLevels = c.Levels,
        };
        renderer.Render(canvas, c.View, snapshot);
        canvas.Flush();
        return bitmap;
    }

    private static SKColor CellPixel(SKBitmap bitmap, int cell, MapViewport vp)
    {
        (float x, float y) = vp.LatLonToScreen(37.0, CellLons[cell]);
        return bitmap.GetPixel((int)x, (int)y);
    }

    // A heavy cell's 4 px checker: two pixels 4 px apart on one row land on opposite squares, one cyan and one black.
    private static void AssertChecker(SKBitmap bitmap, int cell, SKColor cyan)
    {
        (float x, float y) = Viewport().LatLonToScreen(37.0, CellLons[cell]);
        SKColor[] pair = [bitmap.GetPixel((int)x, (int)y), bitmap.GetPixel((int)x + 4, (int)y)];

        Assert.Contains(cyan, pair);
        Assert.Contains(SKColors.Black, pair);
    }

    private static void AssertAllBlack(SKBitmap bitmap, int cell)
    {
        (float x, float y) = Viewport().LatLonToScreen(37.0, CellLons[cell]);
        Assert.Equal(SKColors.Black, bitmap.GetPixel((int)x, (int)y));
        Assert.Equal(SKColors.Black, bitmap.GetPixel((int)x + 4, (int)y));
    }
}
