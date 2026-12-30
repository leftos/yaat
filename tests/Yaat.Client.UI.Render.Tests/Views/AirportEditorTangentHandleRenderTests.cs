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
    public void PinGuide_OnABentArm_KeepsItsOffsetFromEachLeg()
    {
        FilletReport report = OakReport();
        FilletCornerReport row = report.Corners.Single(c =>
            (c.JunctionNodeId == 136)
            && NamesPair(c, "U", "TE")
            && (c.ArmPathA is not null)
            && (c.ArmPathB is not null)
            && (c.PinRangeA is not null)
            && (c.PinRangeB is not null)
        );
        bool armA = (row.TaxiwayA == "TE");
        IReadOnlyList<FilletArmPoint> path = (armA ? row.ArmPathA : row.ArmPathB)!;
        FilletPinRange range = (armA ? row.PinRangeA : row.PinRangeB)!;
        AirportEditorFilletCorner corner = CornerOf(report, row);
        MapViewport view = View(new LatLon(row.ApexLat, row.ApexLon), BendZoom);
        AirportEditorCornerGeometry geometry = AirportEditorCornerPick.GeometryOf(corner, view);
        SKPoint side = AirportEditorRenderer.GuideSide(geometry, armA);

        SKPoint[] onPath = [.. AirportEditorRenderer.GuideFeet(path, range).Select(ft => AirportEditorRenderer.GuidePoint(view, corner, armA, ft))];
        (SKPoint[] guide, _, _) = AirportEditorPinGuide.Offset(
            onPath,
            side,
            AirportEditorRenderer.GuideHandedness(geometry, armA),
            AirportEditorRenderer.FilletGuideOffset
        );

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"OAK node {row.JunctionNodeId} {row.TaxiwayA}/{row.TaxiwayB}, arm {(armA ? "A" : "B")}, {onPath.Length} points, "
                + $"bend {CumulativeBendDeg(onPath):0.0} deg"
        );
        Assert.Equal(onPath.Length, guide.Length);
        Assert.True(CumulativeBendDeg(onPath) > 60.0, "the arm does not bend 60 degrees or more inside its pin range");
        AssertGuideKeepsItsOffset(onPath, guide, side);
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
        var inputs = new LayoutInputs([], null, [], CornerFilletOverrides.None, Helipads: []);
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

    private static bool NamesPair(FilletCornerReport row, string one, string other) =>
        ((row.TaxiwayA == one) && (row.TaxiwayB == other)) || ((row.TaxiwayA == other) && (row.TaxiwayB == one));

    // The corner the overlay builds from a report row, as the renderer is handed it.
    private static AirportEditorFilletCorner CornerOf(FilletReport report, FilletCornerReport row)
    {
        AirportEditorCornerKey key = AirportEditorCornerKey.Of(row)!;
        return AirportEditorFilletOverlay.Of(report, key, null)!.Corners.Single(c => c.Key == key);
    }

    // The widest angle between a path's first leg and any leg after it, degrees: how far the guide must follow the arm.
    private static double CumulativeBendDeg(SKPoint[] onPath)
    {
        SKPoint first = NearestLeg(onPath, 0, 1);
        return Enumerable.Range(1, Math.Max(0, onPath.Length - 2)).Select(i => AngleDeg(first, NearestLeg(onPath, i, 1))).DefaultIfEmpty(0.0).Max();
    }

    // The turn between the nearest legs of any length on either side of an interior vertex, degrees.
    private static double TurnDeg(SKPoint[] onPath, int vertex) => AngleDeg(NearestLeg(onPath, vertex - 1, -1), NearestLeg(onPath, vertex, 1));

    // The nearest leg of any screen length from an index onward in a direction, skipping the legs of no length; a zero vector
    // when there is none.
    private static SKPoint NearestLeg(SKPoint[] onPath, int from, int step)
    {
        for (int i = from; (i >= 0) && (i < (onPath.Length - 1)); i += step)
        {
            SKPoint leg = Leg(onPath, i);
            if (Length(leg) > 0.0)
            {
                return leg;
            }
        }

        return new SKPoint(0f, 0f);
    }

    private static double AngleDeg(SKPoint a, SKPoint b)
    {
        double lengths = Length(a) * Length(b);
        return (lengths == 0.0) ? 0.0 : (Math.Acos(Math.Clamp((((double)a.X * b.X) + ((double)a.Y * b.Y)) / lengths, -1.0, 1.0)) * 180.0 / Math.PI);
    }

    // Every guide point sits one FilletGuideOffset from each leg it touches - the ends always, a vertex while its turn is
    // under 120 degrees - and on the same side of that leg as the first point sits of the first leg; the guide starts on the
    // corner's side.
    private static void AssertGuideKeepsItsOffset(SKPoint[] onPath, SKPoint[] guide, SKPoint side)
    {
        double start = ((guide[0].X - onPath[0].X) * side.X) + ((guide[0].Y - onPath[0].Y) * side.Y);
        Assert.True(start > 0.0, "the guide starts on the far side of the corner");
        double firstSide = Cross(NearestLeg(onPath, 0, 1), guide[0] - onPath[0]);
        float gap = AirportEditorRenderer.FilletGuideOffset;
        for (int i = 0; i < guide.Length; i++)
        {
            bool miterCapped = (i > 0) && (i < (guide.Length - 1)) && (TurnDeg(onPath, i) >= 120.0);
            for (int leg = Math.Max(0, i - 1); leg <= Math.Min(i, onPath.Length - 2); leg++)
            {
                SKPoint direction = Leg(onPath, leg);
                double length = Length(direction);
                if (length == 0.0)
                {
                    continue;
                }

                double offSide = Cross(direction, guide[i] - onPath[leg]);
                Assert.True(Math.Sign(offSide) == Math.Sign(firstSide), $"guide point {i} is on the other side of leg {leg}");
                if (!miterCapped)
                {
                    Assert.InRange(Math.Abs(offSide) / length, gap - 0.01, gap + 0.01);
                }
            }
        }
    }

    private static SKPoint Leg(SKPoint[] onPath, int leg) => new(onPath[leg + 1].X - onPath[leg].X, onPath[leg + 1].Y - onPath[leg].Y);

    private static double Length(SKPoint v) => Math.Sqrt(((double)v.X * v.X) + ((double)v.Y * v.Y));

    private static double Cross(SKPoint a, SKPoint b) => ((double)a.X * b.Y) - ((double)a.Y * b.X);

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
