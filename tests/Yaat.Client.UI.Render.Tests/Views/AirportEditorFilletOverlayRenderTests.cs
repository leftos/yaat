using SkiaSharp;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Client.Views.Map;
using Yaat.Sim;

namespace Yaat.Client.UI.Render.Tests.Views;

/// <summary>
/// The Airport Editor's Fillet-mode layer drawn with real pixels, one corner a frame at the view's centre: a built arc in
/// lilac with no badge, a chord in amber, a skipped corner's hollow dot in amber when Force could build it and grey when
/// not, an overridden arc in mint with its letter badge, a rejected override's amber outlined badge, and an orphaned
/// override's red ring at its saved apex.
/// </summary>
public sealed class AirportEditorFilletOverlayRenderTests
{
    // Antialiased strokes blend into the dark background, so a pixel counts within this much of the colour per channel.
    private const int ColourTolerance = 40;

    private const double TangentFt = 400;

    private static readonly LatLon Apex = new(37.7, -122.2);

    private static readonly SKColor Grey = SKColor.Parse("#8a8f98");

    [Fact]
    public void BuiltCorner_DrawsItsArc_AndNoBadge()
    {
        AirportEditorFilletCorner corner = Corner(AirportEditorCornerShape.Arc);

        using SKBitmap frame = Render(Overlay(corner));

        Assert.True(CountAround(frame, ArcMid(corner), 3, AirportEditorRenderer.GraphArcColour) >= 2, "no lilac arc");
        SKPoint apex = Screen(Apex);
        Assert.Equal(0, CountAround(frame, apex, 60, AirportEditorRenderer.FilletOverrideColour));
    }

    [Fact]
    public void ChordDegradedCorner_DrawsAnAmberChord()
    {
        AirportEditorFilletCorner corner = Corner(AirportEditorCornerShape.Chord);
        SKPoint a = Screen(corner.TangentA!.Value);
        SKPoint b = Screen(corner.TangentB!.Value);

        using SKBitmap frame = Render(Overlay(corner));

        var mid = new SKPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        Assert.True(CountAround(frame, mid, 3, AirportEditorRenderer.GraphWarningColour) >= 2, "no amber chord");
    }

    [Fact]
    public void SkippedForceableCorner_DrawsAnAmberDot()
    {
        AirportEditorFilletCorner corner = Corner(AirportEditorCornerShape.SkipDot) with { TangentA = null, TangentB = null, Forceable = true };

        using SKBitmap frame = Render(Overlay(corner));

        SKPoint dot = Along(corner, AirportEditorCornerPick.SkipDotOffset);
        Assert.True(CountAround(frame, dot, 5, AirportEditorRenderer.GraphWarningColour) >= 4, "no amber dot");
        Assert.Equal(0, CountAround(frame, dot, 5, Grey));
    }

    [Fact]
    public void SkippedUnforceableCorner_DrawsAGreyDot()
    {
        AirportEditorFilletCorner corner = Corner(AirportEditorCornerShape.SkipDot) with { TangentA = null, TangentB = null };

        using SKBitmap frame = Render(Overlay(corner));

        SKPoint dot = Along(corner, AirportEditorCornerPick.SkipDotOffset);
        Assert.True(CountAround(frame, dot, 5, Grey) >= 4, "no grey dot");
        Assert.Equal(0, CountAround(frame, dot, 5, AirportEditorRenderer.GraphWarningColour));
    }

    [Fact]
    public void OverriddenCorner_DrawsAMintArc_AndItsBadge()
    {
        AirportEditorFilletCorner corner = Corner(AirportEditorCornerShape.Arc) with { Overridden = true, Badge = 'R' };

        using SKBitmap frame = Render(Overlay(corner));

        Assert.True(CountAround(frame, ArcMid(corner), 3, AirportEditorRenderer.FilletOverrideColour) >= 2, "no mint arc");
        SKPoint badge = Along(corner, AirportEditorCornerPick.BadgeOffset);
        Assert.True(CountAround(frame, badge, 5, AirportEditorRenderer.FilletOverrideColour) >= 20, "no mint badge");
    }

    [Fact]
    public void RejectedOverride_DrawsAnAmberOutlinedBadge_BesideTheSkipDot()
    {
        AirportEditorFilletCorner corner = Corner(AirportEditorCornerShape.SkipDot) with
        {
            TangentA = null,
            TangentB = null,
            Forceable = true,
            Badge = 'F',
            BadgeRejected = true,
        };

        using SKBitmap frame = Render(Overlay(corner));

        SKPoint badge = Along(corner, AirportEditorCornerPick.DotBadgeOffset);
        Assert.True(CountAround(frame, badge, 7, AirportEditorRenderer.GraphWarningColour) >= 20, "no amber outlined badge");
        Assert.Equal(0, CountAround(frame, badge, 7, AirportEditorRenderer.FilletOverrideColour));
        SKPoint dot = Along(corner, AirportEditorCornerPick.SkipDotOffset);
        Assert.True(CountAround(frame, dot, 5, AirportEditorRenderer.GraphWarningColour) >= 4, "no amber dot");
    }

    [Fact]
    public void OrphanedOverride_DrawsARedRingAtItsSavedApex()
    {
        var overlay = new AirportEditorFilletOverlay([], [new AirportEditorFilletOrphan(Apex, Ambiguous: false)]);

        using SKBitmap frame = Render(overlay);

        Assert.True(CountAround(frame, Screen(Apex), 9, AirportEditorRenderer.GraphErrorColour) >= 10, "no red ring");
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

    // A right-angle corner at the view's centre, arm A east and arm B north, tangent points 400 ft out on each.
    private static AirportEditorFilletCorner Corner(AirportEditorCornerShape shape)
    {
        var key = new AirportEditorCornerKey(Apex.Lat, Apex.Lon, "A", "B", 90, 0);
        return new AirportEditorFilletCorner(key, shape)
        {
            TangentA = GeoMath.ProjectPoint(Apex, new TrueHeading(90), TangentFt / GeoMath.FeetPerNm),
            TangentB = GeoMath.ProjectPoint(Apex, new TrueHeading(0), TangentFt / GeoMath.FeetPerNm),
        };
    }

    private static AirportEditorFilletOverlay Overlay(AirportEditorFilletCorner corner) => new([corner], []);

    private static SKPoint Screen(LatLon at)
    {
        (float x, float y) = View().LatLonToScreen(at.Lat, at.Lon);
        return new SKPoint(x, y);
    }

    private static SKPoint ArcMid(AirportEditorFilletCorner corner) => AirportEditorCornerPick.MarkAt(corner, View());

    private static SKPoint Along(AirportEditorFilletCorner corner, float pixels) => AirportEditorCornerPick.GeometryOf(corner, View()).Along(pixels);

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
