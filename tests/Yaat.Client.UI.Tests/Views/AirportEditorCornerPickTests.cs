using Avalonia;
using SkiaSharp;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Client.Views.Map;
using Yaat.Sim;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Fillet mode's corner pick: a click within the pick radius of a built arc's apex picks that corner, a click between
/// two corners picks the nearer, and a click away from every corner picks nothing.
/// </summary>
public class AirportEditorCornerPickTests
{
    private static readonly LatLon Apex = new(37.7, -122.2);

    private static readonly Size MouseTap = new(4, 4);

    private static readonly MapViewport View = new()
    {
        PixelWidth = 1000,
        PixelHeight = 800,
        Zoom = 20,
        CenterLat = Apex.Lat,
        CenterLon = Apex.Lon,
    };

    [Fact]
    public void AClickWithinThePickRadiusOfABuiltArcsApex_PicksThatCorner()
    {
        AirportEditorFilletCorner corner = Built(90, 0);
        var overlay = new AirportEditorFilletOverlay([corner], []);
        SKPoint mark = AirportEditorCornerPick.MarkAt(corner, View);

        var at = new Point(mark.X + AirportEditorHitTest.PointRange - 1, mark.Y);

        Assert.Equal(corner.Key, AirportEditorCornerPick.Nearest(overlay, View, at, MouseTap));
    }

    [Fact]
    public void AClickBetweenTwoCorners_PicksTheNearer()
    {
        AirportEditorFilletCorner northEast = Built(90, 0);
        AirportEditorFilletCorner northWest = Built(270, 0);
        var overlay = new AirportEditorFilletOverlay([northWest, northEast], []);
        SKPoint east = AirportEditorCornerPick.MarkAt(northEast, View);
        SKPoint west = AirportEditorCornerPick.MarkAt(northWest, View);

        var nearEast = new Point(east.X + (0.3 * (west.X - east.X)), east.Y + (0.3 * (west.Y - east.Y)));
        var nearWest = new Point(east.X + (0.7 * (west.X - east.X)), east.Y + (0.7 * (west.Y - east.Y)));

        Assert.Equal(northEast.Key, AirportEditorCornerPick.Nearest(overlay, View, nearEast, MouseTap));
        Assert.Equal(northWest.Key, AirportEditorCornerPick.Nearest(overlay, View, nearWest, MouseTap));
    }

    [Fact]
    public void AClickAwayFromEveryCorner_PicksNothing()
    {
        AirportEditorFilletCorner corner = Built(90, 0);
        var overlay = new AirportEditorFilletOverlay([corner], []);
        SKPoint mark = AirportEditorCornerPick.MarkAt(corner, View);

        var at = new Point(mark.X, mark.Y + AirportEditorHitTest.PointRange + 1);

        Assert.Null(AirportEditorCornerPick.Nearest(overlay, View, at, MouseTap));
        Assert.Null(AirportEditorCornerPick.Nearest(null, View, at, MouseTap));
    }

    // A built corner at the view's centre between the two bearings, its tangent points 60 ft out on each arm.
    private static AirportEditorFilletCorner Built(double bearingA, double bearingB) =>
        new(new AirportEditorCornerKey(Apex.Lat, Apex.Lon, "A", "B", bearingA, bearingB), AirportEditorCornerShape.Arc)
        {
            TangentA = GeoMath.ProjectPoint(Apex, new TrueHeading(bearingA), 60 / GeoMath.FeetPerNm),
            TangentB = GeoMath.ProjectPoint(Apex, new TrueHeading(bearingB), 60 / GeoMath.FeetPerNm),
        };
}
