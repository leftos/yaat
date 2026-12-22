using SkiaSharp;
using Xunit;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The map tools' drawing geometry: the range ring's circles, one per step out to the viewport's farthest corner, none that
/// never reach it and none under a four-pixel step, the weather lines, the last one lowest above the bottom inset, and the
/// pinned markers as CRC draws its .FF markers: each symbol's exact pixels, the label's box at (x + 7, y - 4), in the profile's
/// colour and brightness groups.
/// </summary>
public class ScopeMapToolsRendererTests
{
    [Fact]
    public void RingRadii_CentreInView_StepOutToTheFarthestCorner()
    {
        // The farthest corner, (400, 300), lies 360.6 px from the centre.
        float[] radii = [.. ScopeMapToolsRenderer.RingRadii(new SKPoint(100, 100), 50, 400, 300)];

        Assert.Equal([50f, 100f, 150f, 200f, 250f, 300f, 350f], radii);
    }

    [Fact]
    public void RingRadii_CentreOffView_SkipTheRingsThatNeverReachIt()
    {
        // The view's nearest point lies 1000 px away, its farthest 1408 px.
        float[] radii = [.. ScopeMapToolsRenderer.RingRadii(new SKPoint(-1000, 150), 100, 400, 300)];

        Assert.Equal([1000f, 1100f, 1200f, 1300f, 1400f], radii);
    }

    [Fact]
    public void RingRadii_AStepUnderAPixel_DrawsNone() => Assert.Empty(ScopeMapToolsRenderer.RingRadii(new SKPoint(100, 100), 0.5f, 400, 300));

    [Fact]
    public void RingRadii_AStepUnder4Px_DrawsNone() => Assert.Empty(ScopeMapToolsRenderer.RingRadii(new SKPoint(100, 100), 3.9f, 400, 300));

    [Fact]
    public void RingRadii_AStepOf4Px_DrawsTheRingsToTheFarthestCorner()
    {
        // The farthest corner, (400, 300), lies 360.6 px from the centre: 90 circles fit inside it.
        float[] radii = [.. ScopeMapToolsRenderer.RingRadii(new SKPoint(100, 100), 4f, 400, 300)];

        Assert.Equal(90, radii.Length);
        Assert.Equal(4f, radii[0]);
        Assert.Equal(360f, radii[^1]);
    }

    [Fact]
    public void WeatherBaselines_GrowUpward_TheLastLineLowest_18PxApart()
    {
        float[] baselines = ScopeMapToolsRenderer.WeatherBaselines(3, 600, 10);

        Assert.Equal(3, baselines.Length);
        Assert.Equal(baselines[2] - 18, baselines[1]);
        Assert.Equal(baselines[1] - 18, baselines[0]);
        Assert.True(baselines[2] <= 590, $"the last line sits above the inset ({baselines[2]})");
        Assert.True(baselines[2] >= 580, $"the last line sits on the inset ({baselines[2]})");
    }

    [Fact]
    public void WeatherText_WithAClock_DrawsItAsTheTopLine_TheWeatherLinesStayPut()
    {
        var weather = new ScopeWeatherText(["SFO A", "OAK B"], 10, "1523/41");

        Assert.Equal(["1523/41", "SFO A", "OAK B"], weather.DrawnLines);
        float[] withClock = ScopeMapToolsRenderer.WeatherBaselines(weather.DrawnLines.Count, 600, 10);
        float[] withoutClock = ScopeMapToolsRenderer.WeatherBaselines(weather.Lines.Count, 600, 10);
        Assert.Equal(withoutClock, withClock[1..]);
        Assert.Equal(withClock[1] - 18, withClock[0]);
    }

    [Fact]
    public void WeatherText_ClockAlone_SitsWhereTheLowestLineWould()
    {
        var weather = new ScopeWeatherText([], 10, "1523/41");

        Assert.Equal(["1523/41"], weather.DrawnLines);
        Assert.Equal(ScopeMapToolsRenderer.WeatherBaselines(2, 600, 10)[1], ScopeMapToolsRenderer.WeatherBaselines(1, 600, 10)[0]);
        Assert.Empty(new ScopeWeatherText([], 10, Clock: null).DrawnLines);
    }

    [Fact]
    public void DrawOverlay_ClockWithNoWeather_DrawsItGreenAtTheBottomLeft()
    {
        using SKBitmap clock = DrawWeatherOverlay(new ScopeWeatherText([], 10, "1523/41"));
        using SKBitmap none = DrawWeatherOverlay(new ScopeWeatherText([], 10, Clock: null));

        // The line's baseline sits 14 px above the 300 px bottom edge: 10 px inset and 4 px descent.
        var line = new SKRectI(10, 270, 90, 288);
        Assert.True(AnyLit(clock, line), "the clock line draws");
        Assert.All(Pixels(clock, line), c => Assert.True((c.Green >= c.Red) && (c.Green >= c.Blue), $"green text ({c})"));
        Assert.False(AnyLit(none, line), "nothing draws without the clock or weather");
    }

    [Fact]
    public void AnAirportMarker_DrawsTheHollow5x5Square_InLimeGreenAtLst()
    {
        using SKBitmap bitmap = DrawMarkerAtTheCentre(ScopeMarkerSymbol.Airport, "KSJC");

        // CRC's square: columns 4-8 and rows 5-9 of the 13 x 15 cell centred on (200, 150).
        AssertPixels(bitmap, Lime, [(198, 148), (202, 148), (198, 152), (202, 152), (200, 148), (198, 150)]);
        AssertPixels(bitmap, SKColors.Black, [(200, 150), (199, 149), (197, 150), (203, 150), (200, 147), (200, 153)]);
        AssertLabelBox(bitmap, Lime);
    }

    [Fact]
    public void AVorMarker_DrawsThe7x11Ring_InLimeGreenAtLst()
    {
        using SKBitmap bitmap = DrawMarkerAtTheCentre(ScopeMarkerSymbol.Vor, "SJC");

        // CRC's ring: top and bottom pixels at rows 2 and 12, sides at columns 3 and 9.
        AssertPixels(bitmap, Lime, [(200, 145), (200, 155), (197, 150), (203, 150), (198, 146), (202, 146)]);
        AssertPixels(bitmap, SKColors.Black, [(200, 150), (200, 144), (200, 156), (196, 150), (204, 150), (200, 146)]);
        AssertLabelBox(bitmap, Lime);
    }

    [Fact]
    public void AnAirwayIntersectionMarker_DrawsThe7x6Triangle_InLimeGreenAtLst()
    {
        using SKBitmap bitmap = DrawMarkerAtTheCentre(ScopeMarkerSymbol.AirwayIntersection, "SUNOL");

        // CRC's triangle: the apex at row 4, the sides through rows 5-8, the base along row 9 from column 3 to 9.
        AssertPixels(bitmap, Lime, [(200, 147), (199, 148), (201, 148), (198, 150), (202, 150), (197, 152), (200, 152), (203, 152)]);
        AssertPixels(bitmap, SKColors.Black, [(200, 150), (200, 146), (200, 148), (196, 152), (204, 152), (200, 153)]);
        AssertLabelBox(bitmap, Lime);
    }

    [Fact]
    public void AnNdbMarker_DrawsTheRingAndItsSlash_InLimeGreenAtLst()
    {
        using SKBitmap bitmap = DrawMarkerAtTheCentre(ScopeMarkerSymbol.Ndb, "SB");

        // CRC's NDB: the slash leaves the cell's top right (column 10, row 0) and its bottom left (column 2, row 14), crossing
        // the point; the ring's sides at columns 3 and 9.
        AssertPixels(bitmap, Lime, [(204, 143), (204, 144), (196, 157), (200, 150), (197, 150), (203, 150)]);
        AssertPixels(bitmap, SKColors.Black, [(205, 143), (195, 157), (200, 143), (199, 150), (201, 150)]);
        AssertLabelBox(bitmap, Lime);
    }

    [Fact]
    public void AStarsMarker_AtTheDefaultLst_DimsTheSymbolAndLabelToLst()
    {
        using SKBitmap bitmap = DrawMarkerAtTheCentre(ScopeMarkerSymbol.Airport, "KSJC", ScopeBrightness.Default, eramLook: false);

        // LST's 75% of LimeGreen on both the symbol and the label, even though TARGETS opens at 100.
        var dimmed = new SKColor(37, 153, 37);
        AssertPixel(bitmap, (198, 148), dimmed);
        AssertLabelBox(bitmap, dimmed);
    }

    [Fact]
    public void AnEramMarker_DrawsItsSymbolAtPrTgt_AndItsLabelAtText_InEramGreen()
    {
        // PR TGT at half its default dims the symbol alone; STARS TARGETS no longer reaches it, and TEXT at 100 keeps the
        // label at full ERAM green.
        ScopeBrightness halfTargets = ScopeBrightness.Default with
        {
            Targets = 50,
            Text = 100,
        };
        EramBrightness halfPairedTarget = EramBrightness.Default.With(EramBcg.PairedTarget, 46);
        using (
            SKBitmap bitmap = DrawMarkerAtTheCentre(ScopeMarkerSymbol.Airport, "KSJC", ScopeBrightness.Default with { Text = 100 }, halfPairedTarget)
        )
        {
            AssertPixel(bitmap, (198, 148), new SKColor(0, 121, 0));
            AssertLabelBox(bitmap, EramGreen);
        }

        using (SKBitmap starsTargets = DrawMarkerAtTheCentre(ScopeMarkerSymbol.Airport, "KSJC", halfTargets, EramBrightness.Default))
        {
            AssertPixel(starsTargets, (198, 148), EramGreen);
        }

        // TEXT steps the label alone; the symbol keeps PR TGT's value.
        using SKBitmap dimmed = DrawMarkerAtTheCentre(ScopeMarkerSymbol.Airport, "KSJC", halfTargets with { Text = 50 }, halfPairedTarget);
        AssertPixel(dimmed, (198, 148), new SKColor(0, 121, 0));
        AssertLabelBox(dimmed, new SKColor(0, 121, 0));
    }

    [Fact]
    public void AnEramProfilesMarker_WithTheEuroScopeDatablock_KeepsTheEramLook()
    {
        ScopeBrightness halfTargets = ScopeBrightness.Default with { Targets = 50, Text = 100 };
        MapViewport vp = Viewport();
        (double lat, double lon) = vp.ScreenToLatLon(200, 150);
        var marker = new ScopeMarker("KSJC", new LatLon(lat, lon), ScopeMarkerSymbol.Airport);

        using SKBitmap bitmap = RenderFrame(vp, ProfileFrame(vp, ScopeTemplates.EuroScopeId, ScopeTemplates.EramId), marker, halfTargets);

        // The ERAM look draws the symbol at PR TGT, here at its default, so STARS TARGETS at half leaves it full ERAM green.
        AssertPixel(bitmap, (198, 148), EramGreen);
        AssertLabelBox(bitmap, EramGreen);
    }

    [Fact]
    public void ThroughTheRenderer_PrTgtDimsAnEramProfilesMarker_AndLeavesAMixedProfilesAlone()
    {
        MapViewport vp = Viewport();
        (double lat, double lon) = vp.ScreenToLatLon(200, 150);
        var marker = new ScopeMarker("KSJC", new LatLon(lat, lon), ScopeMarkerSymbol.Airport);
        EramBrightness halfPairedTarget = EramBrightness.Default.With(EramBcg.PairedTarget, 46);
        ScopeFrame eram = ProfileFrame(vp, ScopeTemplates.EramId, ScopeTemplates.EramId);
        ScopeFrame mixed = ProfileFrame(vp, ScopeTemplates.MixedId, ScopeTemplates.MixedId);

        using SKBitmap eramDimmed = RenderFrame(vp, eram, marker, ScopeBrightness.Default, halfPairedTarget);
        using SKBitmap mixedDefault = RenderFrame(vp, mixed, marker, ScopeBrightness.Default, EramBrightness.Default);
        using SKBitmap mixedDimmed = RenderFrame(vp, mixed, marker, ScopeBrightness.Default, halfPairedTarget);

        // ERAM green (0, 243, 0) at PR TGT 46 of its default 92.
        AssertPixel(eramDimmed, (198, 148), new SKColor(0, 121, 0));
        Assert.Equal(mixedDefault.Bytes, mixedDimmed.Bytes);
    }

    [Fact]
    public void AMarker_AtDoubleTheDisplayScale_KeepsItsGlyphsOneDevicePixelEach()
    {
        MapViewport vp = Viewport();
        (double lat, double lon) = vp.ScreenToLatLon(200, 150);
        var marker = new ScopeMarker("KSJC", new LatLon(lat, lon), ScopeMarkerSymbol.Airport);

        using var bitmap = new SKBitmap(800, 600);
        using (var canvas = new SKCanvas(bitmap))
        using (var renderer = new ScopeMapToolsRenderer())
        {
            canvas.Clear(SKColors.Black);
            canvas.Scale(2f);
            renderer.DrawUnder(canvas, new ScopeOverlays { Markers = [marker] }, vp, FullLst, eramLook: false);
            canvas.Flush();
        }

        // The logical point (200, 150) lands on device (400, 300), and the glyph stays one device pixel per lit cell there.
        AssertPixels(bitmap, Lime, [(398, 298), (402, 298), (400, 298), (398, 302), (402, 302)]);
        AssertPixels(bitmap, SKColors.Black, [(400, 300), (399, 299), (397, 300), (403, 300), (400, 297), (400, 303)]);

        // The label's line box likewise: its first character fills (x + 7, y - 4) on the device, nothing at or above its top.
        Assert.True(AnyOf(bitmap, new SKRectI(407, 296, 415, 304), Lime), "the label's first character fills its box at (x + 7, y - 4)");
        Assert.False(AnyLit(bitmap, new SKRectI(400, 288, 500, 296)), "nothing of the label sits above y - 4");
        Assert.False(AnyLit(bitmap, new SKRectI(405, 296, 407, 304)), "nothing of the label sits left of x + 7");
    }

    [Fact]
    public void AMarkerPastTheCullMargin_IsNotDrawn()
    {
        MapViewport vp = Viewport();
        (double lat, double lon) = vp.ScreenToLatLon(-60, 150);

        // The long label would reach into the view were the marker drawn.
        var marker = new ScopeMarker("SUNOLSUNOLSUNOL", new LatLon(lat, lon), ScopeMarkerSymbol.Vor);
        using SKBitmap bitmap = DrawMarker(vp, marker, FullLst, eramLook: false);

        Assert.False(AnyOf(bitmap, new SKRectI(0, 0, 400, 300), Lime), "nothing is drawn");
    }

    /// <summary>
    /// With <c>YAAT_SAVE_RENDERS=1</c> and <c>YAAT_ZOA_VIDEOMAPS</c> naming a folder of ZOA's cached video maps, renders a STARS
    /// Radar at 150 NM over three NCT maps with KSJC, SJC and SUNOL marked, to <c>.tmp/scope-markers.png</c> under the repo root.
    /// </summary>
    [Fact]
    public void ZoaStarsRadar_SavesTheMarkersOverTheVideoMaps_OnlyOnRequest()
    {
        string? mapDir = Environment.GetEnvironmentVariable("YAAT_ZOA_VIDEOMAPS");
        Assert.SkipUnless(
            (Environment.GetEnvironmentVariable("YAAT_SAVE_RENDERS") == "1") && (mapDir is not null) && Directory.Exists(mapDir),
            "YAAT_SAVE_RENDERS=1 and YAAT_ZOA_VIDEOMAPS naming ZOA's cached video maps are not both set."
        );

        TestVnasData.EnsureInitialized();
        var vp = new MapViewport
        {
            PixelWidth = 1000,
            PixelHeight = 800,
            CenterLat = 37.45,
            CenterLon = -121.95,
            Zoom = 1000 * 60.0 / (5000.0 * 150),
        };
        VideoMapData[] maps = [.. NctMaps.Select(id => VideoMapParser.Parse(id, File.ReadAllText(Path.Combine(mapDir!, id + ".geojson"))))];
        ScopeMarker[] markers = [.. MarkedTokens.Select(t => Assert.NotNull(ScopeViewModel.PlaceMarker(t, NavigationDatabase.Instance)))];

        using var bitmap = new SKBitmap(1000, 800);
        using (var canvas = new SKCanvas(bitmap))
        using (var videoMaps = new VideoMapRenderer())
        using (var renderer = new ScopeMapToolsRenderer())
        {
            canvas.Clear(SKColors.Black);
            videoMaps.Render(canvas, vp, maps, maps.ToDictionary(m => m.MapId, _ => "A"), drawFilters: null);
            renderer.DrawUnder(canvas, new ScopeOverlays { Markers = markers }, vp, ScopeBrightness.Default, eramLook: false);
            canvas.Flush();
        }

        string path = Path.Combine(RepoRoot(), ".tmp", "scope-markers.png");
        string? dir = Path.GetDirectoryName(path);
        Assert.NotNull(dir);
        Directory.CreateDirectory(dir);
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, png.ToArray());
    }

    // RVMNCT901S, 902S and 903S.
    private static readonly string[] NctMaps = ["01GE9SE1H343T0ZZQ6DP787MKV", "01GE9SE1H1BMSTFHJ0G5WMS9PE", "01GE9SE1H79Z9R9W34RGMHKP1B"];

    private static readonly string[] MarkedTokens = ["KSJC", "SJC", "SUNOL"];

    private static readonly SKColor Lime = new(50, 205, 50);
    private static readonly SKColor EramGreen = new(0, 243, 0);
    private static readonly ScopeBrightness FullLst = ScopeBrightness.Default with { Lst = 100 };

    private static SKBitmap DrawMarkerAtTheCentre(ScopeMarkerSymbol symbol, string name) =>
        DrawMarkerAtTheCentre(symbol, name, FullLst, eramLook: false);

    private static SKBitmap DrawMarkerAtTheCentre(ScopeMarkerSymbol symbol, string name, ScopeBrightness brightness, EramBrightness eram)
    {
        MapViewport vp = Viewport();
        (double lat, double lon) = vp.ScreenToLatLon(200, 150);
        var bitmap = new SKBitmap(400, 300);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var renderer = new ScopeMapToolsRenderer { EramBrightness = eram };
        renderer.DrawUnder(
            canvas,
            new ScopeOverlays { Markers = [new ScopeMarker(name, new LatLon(lat, lon), symbol)] },
            vp,
            brightness,
            eramLook: true
        );
        canvas.Flush();
        return bitmap;
    }

    private static SKBitmap DrawMarkerAtTheCentre(ScopeMarkerSymbol symbol, string name, ScopeBrightness brightness, bool eramLook)
    {
        MapViewport vp = Viewport();
        (double lat, double lon) = vp.ScreenToLatLon(200, 150);
        return DrawMarker(vp, new ScopeMarker(name, new LatLon(lat, lon), symbol), brightness, eramLook);
    }

    // The label's first character sits in CRC's line box: from (x + 7, y - 4), 8 px wide and 8 tall, nothing above or below.
    private static void AssertLabelBox(SKBitmap bitmap, SKColor color)
    {
        Assert.True(AnyOf(bitmap, new SKRectI(207, 146, 215, 154), color), "the label's first character fills its box at (x + 7, y - 4)");
        Assert.Equal(207, LeftmostLitColumn(bitmap, new SKRectI(205, 146, 300, 154)));
        Assert.False(AnyLit(bitmap, new SKRectI(207, 138, 240, 146)), "nothing of the label sits above y - 4");
        Assert.False(AnyLit(bitmap, new SKRectI(207, 154, 240, 162)), "nothing of the label sits below y + 3");
        Assert.False(AnyLit(bitmap, new SKRectI(205, 146, 207, 154)), "nothing of the label sits left of x + 7");
    }

    // The leftmost lit column in the rows the label's capitals fill, right of the symbol's glyph.
    private static int LeftmostLitColumn(SKBitmap bitmap, SKRectI rect)
    {
        for (int x = rect.Left; x < rect.Right; x++)
        {
            for (int y = rect.Top; y < rect.Bottom; y++)
            {
                SKColor color = bitmap.GetPixel(x, y);
                if ((color.Red + color.Green + color.Blue) > 0)
                {
                    return x;
                }
            }
        }

        return -1;
    }

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = 400,
            PixelHeight = 300,
            CenterLat = 37.6,
            CenterLon = -121.9,
        };

    private static readonly ScopePalette NoTints = new(null, null, SKColors.White, null);

    // An empty frame whose blocks draw with templateId and whose symbols follow symbolTemplateId, as a profile under a datablock.
    // The frame's metrics measure with this font for as long as the frame is read, so it lives as long as the class.
    private static readonly SKFont FrameFont = new() { Size = 12f };

    private static readonly SKPaint FramePaint = new();

    private static ScopeFrame ProfileFrame(MapViewport vp, string templateId, string symbolTemplateId)
    {
        var input = new ScopeFrameInput(
            [],
            null,
            vp,
            templateId,
            ScopeTextMetrics.FromStyle(new TextStyle(FrameFont, FramePaint)),
            ScopeTestAircraft.AllAlerts,
            ScopeTestAircraft.AllDisplay,
            new Dictionary<string, SKPoint>(),
            new HashSet<string>(),
            MvaFacilityId: null,
            ScopeProfile.OthersFull,
            VectorMinutes: 0,
            VectorOwnership: ScopeVectorOwnership.Own,
            HistoryCount: 0,
            LocalRings: new Dictionary<string, ScopeTrackRings>(),
            IntentPaths: new ScopeIntentPathCache(),
            SymbolTemplateId: symbolTemplateId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return ScopeFrame.Build(input);
    }

    // Draws frame through the whole renderer, with marker as its one overlay.
    private static SKBitmap RenderFrame(MapViewport vp, ScopeFrame frame, ScopeMarker marker, ScopeBrightness brightness) =>
        RenderFrame(vp, frame, marker, brightness, EramBrightness.Default);

    // Draws frame through the whole renderer with the ERAM display brightness eram, with marker as its one overlay.
    private static SKBitmap RenderFrame(MapViewport vp, ScopeFrame frame, ScopeMarker marker, ScopeBrightness brightness, EramBrightness eram)
    {
        var bitmap = new SKBitmap(400, 300);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var renderer = new ScopeRenderer();
        var snapshot = new ScopeRenderSnapshot(
            frame,
            [],
            new Dictionary<string, string>(),
            brightness,
            12f,
            NoTints,
            [],
            null,
            new Dictionary<int, SKRect>(),
            null,
            new ScopeOverlays { Markers = [marker] }
        )
        {
            EramBrightness = eram,
        };
        renderer.Render(canvas, vp, snapshot);
        canvas.Flush();
        return bitmap;
    }

    private static SKBitmap DrawWeatherOverlay(ScopeWeatherText weather)
    {
        var bitmap = new SKBitmap(400, 300);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var renderer = new ScopeMapToolsRenderer();
        var vp = new MapViewport { PixelWidth = 400, PixelHeight = 300 };
        renderer.DrawOverlay(canvas, new ScopeOverlays { Weather = weather }, vp);
        canvas.Flush();
        return bitmap;
    }

    private static SKBitmap DrawMarker(MapViewport vp, ScopeMarker marker, ScopeBrightness brightness, bool eramLook)
    {
        var bitmap = new SKBitmap(400, 300);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var renderer = new ScopeMapToolsRenderer();
        renderer.DrawUnder(canvas, new ScopeOverlays { Markers = [marker] }, vp, brightness, eramLook);
        canvas.Flush();
        return bitmap;
    }

    private static void AssertPixels(SKBitmap bitmap, SKColor expected, IEnumerable<(int X, int Y)> points) =>
        Assert.All(points, p => AssertPixel(bitmap, p, expected));

    private static void AssertPixel(SKBitmap bitmap, (int X, int Y) p, SKColor expected) =>
        Assert.Equal((p, expected), (p, bitmap.GetPixel(p.X, p.Y)));

    private static bool AnyLit(SKBitmap bitmap, SKRectI rect) => Pixels(bitmap, rect).Any(c => (c.Red + c.Green + c.Blue) > 0);

    private static bool AnyOf(SKBitmap bitmap, SKRectI rect, SKColor color) => Pixels(bitmap, rect).Any(c => c == color);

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

    private static string RepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "yaat.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("no yaat.slnx above the test's base directory");
    }
}
