using SkiaSharp;
using Xunit;
using Yaat.Client.UI.Tests;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Render.Tests.Views;

/// <summary>
/// The selected fillet corner's tangent handles and pin-range guides, and how a tangent drag draws: the dragged handle
/// amber and larger, the mirrored one a hollow ring; no handles without a selection or without tangent points.
/// </summary>
public sealed class AirportEditorTangentHandleRenderTests
{
    private const int ColourTolerance = 40;

    private const double TangentFt = 400;

    // About 1.4 px a foot: a few feet off the arm's path is a few pixels.
    private const double BendZoom = 100;

    private static readonly LatLon Apex = new(37.7, -122.2);

    private static readonly FilletPinRange Range = new(50, 600);

    [Fact]
    public void SelectedCorner_DrawsTwoHandlesAndTwoDottedGuides()
    {
        AirportEditorFilletCorner corner = Corner();

        using SKBitmap frame = Render(Selected(corner));

        Assert.True(CountAround(frame, Screen(corner.TangentA!.Value), 4, SKColors.White) >= 10, "no handle on arm A");
        Assert.True(CountAround(frame, Screen(corner.TangentB!.Value), 4, SKColors.White) >= 10, "no handle on arm B");
        Assert.True(CountLight(frame, Screen(OnArm(90, 250)), 9) >= 3, "no guide beside arm A");
        Assert.True(CountLight(frame, Screen(OnArm(0, 250)), 9) >= 3, "no guide beside arm B");
    }

    [Fact]
    public void TangentDrag_DrawsTheDraggedHandleAmber_AndTheMirroredOneHollow()
    {
        AirportEditorFilletCorner corner = Corner();
        AirportEditorFilletOverlay overlay = Selected(corner) with { Drag = new AirportEditorTangentDrag(ArmA: true, 300, 300) };

        using SKBitmap frame = Render(overlay);

        SKPoint dragged = Screen(OnArm(90, 300));
        Assert.True(CountAround(frame, dragged, 6, AirportEditorRenderer.FilletDragColour) >= 40, "no amber handle");
        SKPoint mirrored = Screen(OnArm(0, 300));
        Assert.True(CountAround(frame, mirrored, 6, SKColors.White) >= 8, "no ring");
        Assert.Equal(0, CountAround(frame, mirrored, 1, SKColors.White));
    }

    [Fact]
    public void TangentDrag_PastABend_DrawsTheDraggedHandleOnTheArmsPath()
    {
        FilletReport report = OakReport();
        (FilletCornerReport row, double pinFt) = BentArmPin(report);
        TestContext.Current.TestOutputHelper?.WriteLine($"bent arm: OAK node {row.JunctionNodeId} {row.TaxiwayA}/{row.TaxiwayB}, {pinFt} ft");
        AirportEditorCornerKey key = AirportEditorCornerKey.Of(row)!;
        AirportEditorFilletCorner corner = AirportEditorFilletOverlay.Of(report, key, null)!.Corners.Single(c => c.Key == key);
        var overlay = new AirportEditorFilletOverlay([corner], []) { Selected = key, Drag = new AirportEditorTangentDrag(ArmA: true, pinFt, null) };
        MapViewport view = View(FilletArmPath.PointAt(row.ArmPathA!, pinFt), BendZoom);

        using SKBitmap frame = Render(overlay, view);

        var expected = new SKPoint(view.PixelWidth / 2, view.PixelHeight / 2);
        SKPoint drawn = CentreOf(frame, expected, 9, AirportEditorRenderer.FilletDragColour);
        Assert.InRange(SKPoint.Distance(drawn, expected), 0f, 1f);
    }

    [Fact]
    public void NoSelectedCorner_DrawsNoHandles()
    {
        AirportEditorFilletCorner corner = Corner();

        using SKBitmap frame = Render(new AirportEditorFilletOverlay([corner], []));

        Assert.Equal(0, CountAround(frame, Screen(corner.TangentA!.Value), 3, SKColors.White));
        Assert.Equal(0, CountAround(frame, Screen(corner.TangentB!.Value), 3, SKColors.White));
    }

    [Fact]
    public void SelectedCornerWithoutTangents_DrawsNoHandles()
    {
        AirportEditorFilletCorner corner = Corner() with { Shape = AirportEditorCornerShape.SkipDot, TangentA = null, TangentB = null };

        using SKBitmap frame = Render(Selected(corner));

        Assert.Equal(0, CountAround(frame, Screen(OnArm(90, TangentFt)), 3, SKColors.White));
        Assert.Equal(0, CountAround(frame, Screen(OnArm(0, TangentFt)), 3, SKColors.White));
    }

    private static MapViewport View() => View(Apex, 20);

    private static MapViewport View(LatLon centre, double zoom) =>
        new()
        {
            PixelWidth = 1000,
            PixelHeight = 800,
            Zoom = zoom,
            CenterLat = centre.Lat,
            CenterLon = centre.Lon,
        };

    // The Standard pass's fillet report on the committed OAK layout.
    private static FilletReport OakReport()
    {
        string path = Path.Combine(ModuleInit.FindRepoRoot(), "tests", "Yaat.Sim.Tests", "TestData", "oak.geojson");
        var inputs = new LayoutInputs([], null, [], CornerFilletOverrides.None);
        AirportGroundLayout layout = GeoJsonParser.Parse("oak", File.ReadAllText(path), null, inputs, FilletMode.None);
        return new FilletArcGenerator().Apply(layout, CornerFilletOverrides.None).Report;
    }

    // The built corner whose arm A bends where a distance along the arm's first bearing falls farthest short of its path, and
    // a whole-foot distance halfway along the leg past the bend, inside arm A's pin range.
    private static (FilletCornerReport Row, double PinFt) BentArmPin(FilletReport report)
    {
        (FilletCornerReport Row, double PinFt, double ShortFt) best = report
            .Corners.Where(c => (c.Outcome == FilletCornerOutcome.Built) && (c.TangentA is not null) && (AirportEditorCornerKey.Of(c) is not null))
            .Select(c => (Row: c, PinFt: PastBendFt(c)))
            .Where(x => x.PinFt is not null)
            .Select(x => (x.Row, PinFt: x.PinFt!.Value, ShortFt: StraightShortfallFt(x.Row, x.PinFt!.Value)))
            .MaxBy(x => x.ShortFt);
        Assert.True(best.ShortFt > 3.0, $"no bent arm A where a straight distance falls 3 ft short (best {best.ShortFt} ft)");
        return (best.Row, best.PinFt);
    }

    // Halfway along the leg past arm A's first bend, whole feet, when that is 3 ft or more past the bend and inside the range.
    private static double? PastBendFt(FilletCornerReport c)
    {
        if ((c.ArmPathA is not { Count: >= 3 } path) || (c.PinRangeA is not { } range))
        {
            return null;
        }

        double pin = Math.Round((path[1].DistanceFt + Math.Min(path[2].DistanceFt, range.MaxFt)) / 2.0);
        return ((pin >= (path[1].DistanceFt + 3.0)) && (pin >= range.MinFt) && (pin <= range.MaxFt)) ? pin : null;
    }

    // How far short of a distance along arm A's path the point there lies along arm A's first bearing, feet.
    private static double StraightShortfallFt(FilletCornerReport c, double feet)
    {
        var apex = new LatLon(c.ApexLat, c.ApexLon);
        LatLon at = FilletArmPath.PointAt(c.ArmPathA!, feet);
        double offRad = (GeoMath.BearingTo(apex, at) - c.BearingA!.Value) * Math.PI / 180.0;
        return feet - (GeoMath.DistanceNm(apex, at) * GeoMath.FeetPerNm * Math.Cos(offRad));
    }

    // The centre of the pixels near a colour within the given half-size of a point, each pixel taken at its middle.
    private static SKPoint CentreOf(SKBitmap frame, SKPoint at, int half, SKColor colour)
    {
        float sumX = 0;
        float sumY = 0;
        int count = 0;
        for (int y = Math.Max(0, (int)at.Y - half); y <= Math.Min(frame.Height - 1, (int)at.Y + half); y++)
        {
            for (int x = Math.Max(0, (int)at.X - half); x <= Math.Min(frame.Width - 1, (int)at.X + half); x++)
            {
                if (IsNear(frame.GetPixel(x, y), colour))
                {
                    sumX += x + 0.5f;
                    sumY += y + 0.5f;
                    count++;
                }
            }
        }

        Assert.True(count > 0, "no pixel of the colour near the point");
        return new SKPoint(sumX / count, sumY / count);
    }

    private static bool IsNear(SKColor pixel, SKColor colour) =>
        (Math.Abs(pixel.Red - colour.Red) <= ColourTolerance)
        && (Math.Abs(pixel.Green - colour.Green) <= ColourTolerance)
        && (Math.Abs(pixel.Blue - colour.Blue) <= ColourTolerance);

    private static LatLon OnArm(double bearing, double feet) => AirportEditorCornerPick.AlongArm(Apex, bearing, feet);

    // A built right-angle corner at the view's centre, arm A east and arm B north, tangent points 400 ft out on each, both
    // arms taking pins from 50 to 600 ft.
    private static AirportEditorFilletCorner Corner()
    {
        var key = new AirportEditorCornerKey(Apex.Lat, Apex.Lon, "A", "B", 90, 0);
        return new AirportEditorFilletCorner(key, AirportEditorCornerShape.Arc)
        {
            TangentA = OnArm(90, TangentFt),
            TangentB = OnArm(0, TangentFt),
            PinRangeA = Range,
            PinRangeB = Range,
        };
    }

    private static AirportEditorFilletOverlay Selected(AirportEditorFilletCorner corner) => new([corner], []) { Selected = corner.Key };

    private static SKPoint Screen(LatLon at)
    {
        (float x, float y) = View().LatLonToScreen(at.Lat, at.Lon);
        return new SKPoint(x, y);
    }

    private static SKBitmap Render(AirportEditorFilletOverlay overlay) => Render(overlay, View());

    private static SKBitmap Render(AirportEditorFilletOverlay overlay, MapViewport view)
    {
        using var renderer = new AirportEditorRenderer();
        var frame = new SKBitmap(1000, 800);
        using var canvas = new SKCanvas(frame);
        var snapshot = new AirportEditorRenderSnapshot(AirportEditorScene.Empty, "Fillet", null, null, null)
        {
            Image = null,
            ShowImagery = false,
            ImageryBrightness = 0,
            FilletOverlay = overlay,
        };
        renderer.Render(canvas, view, snapshot);
        return frame;
    }

    // The light grey to white pixels within the given half-size of a point: a thin dotted guide is drawn part-covered.
    private static int CountLight(SKBitmap frame, SKPoint at, int half)
    {
        int count = 0;
        for (int y = Math.Max(0, (int)at.Y - half); y <= Math.Min(frame.Height - 1, (int)at.Y + half); y++)
        {
            for (int x = Math.Max(0, (int)at.X - half); x <= Math.Min(frame.Width - 1, (int)at.X + half); x++)
            {
                SKColor pixel = frame.GetPixel(x, y);
                bool neutral = (Math.Abs(pixel.Red - pixel.Green) <= 20) && (Math.Abs(pixel.Green - pixel.Blue) <= 20);
                if ((neutral) && (pixel.Green >= 90))
                {
                    count++;
                }
            }
        }

        return count;
    }

    // The pixels within the given half-size of a point that are near a colour.
    private static int CountAround(SKBitmap frame, SKPoint at, int half, SKColor colour)
    {
        int count = 0;
        for (int y = Math.Max(0, (int)at.Y - half); y <= Math.Min(frame.Height - 1, (int)at.Y + half); y++)
        {
            for (int x = Math.Max(0, (int)at.X - half); x <= Math.Min(frame.Width - 1, (int)at.X + half); x++)
            {
                SKColor pixel = frame.GetPixel(x, y);
                if (
                    (Math.Abs(pixel.Red - colour.Red) <= ColourTolerance)
                    && (Math.Abs(pixel.Green - colour.Green) <= ColourTolerance)
                    && (Math.Abs(pixel.Blue - colour.Blue) <= ColourTolerance)
                )
                {
                    count++;
                }
            }
        }

        return count;
    }
}
