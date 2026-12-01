using SkiaSharp;
using Xunit;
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

    private static MapViewport View() =>
        new()
        {
            PixelWidth = 1000,
            PixelHeight = 800,
            Zoom = 20,
            CenterLat = Apex.Lat,
            CenterLon = Apex.Lon,
        };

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

    private static SKBitmap Render(AirportEditorFilletOverlay overlay)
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
        renderer.Render(canvas, View(), snapshot);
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
