using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SkiaSharp;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>The marks of a previewed taxi route reach the picture the real ground view paints.</summary>
public class GroundViewRouteMarksTests
{
    /// <summary>A bar the route crosses is painted as a stop, and as approved once the session crosses runways automatically.</summary>
    [AvaloniaFact]
    public void APreviewedRoutesBar_IsPainted_AndFollowsTheSessionsAutoCross()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        AirportGroundLayout layout = MenuGoldenFixtures.OakLayoutForSim;
        TaxiRoute route = Assert.IsType<TaxiRoute>(
            TaxiPathfinder.FindRoute(
                layout,
                layout.FindParkingByName("GA7")!.Id,
                layout.FindParkingByName("25")!.Id,
                AircraftCategory.Piston,
                WakeTurbulenceData.WakeClass.Small
            )
        );
        HoldShortPoint crossing = route.HoldShortPoints.First(hold => hold.Reason == HoldShortReason.RunwayCrossing);
        var main = new MainViewModel(new FakeFilePickerService());
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        var view = new GroundView { DataContext = main.Ground };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            DataContext = main,
            Content = view,
        };
        window.ShowAndRunLayout();
        GroundCanvas canvas = Assert.IsType<GroundCanvas>(view.FindControl<GroundCanvas>("Canvas"));
        LatLon bar = layout.Nodes[crossing.NodeId].Position;
        const double halfSpanDeg = 0.002;
        canvas.Viewport.FitBounds(bar.Lat - halfSpanDeg, bar.Lat + halfSpanDeg, bar.Lon - halfSpanDeg, bar.Lon + halfSpanDeg);

        main.Ground.RoutePreview = new RoutePreview(route, [], []);
        Assert.Equal(GroundRenderer.RouteStopColor, PaintedAt(canvas, bar));

        main.SessionAutoCrossRunwayMode = AutoCrossRunwayMode.All;
        Assert.Equal(GroundRenderer.RouteApprovedColor, PaintedAt(canvas, bar));

        window.Close();
    }

    private static SKColor PaintedAt(GroundCanvas canvas, LatLon at)
    {
        Dispatcher.UIThread.RunJobs();
        using var bitmap = new SKBitmap((int)canvas.Bounds.Width, (int)canvas.Bounds.Height);
        using var surface = new SKCanvas(bitmap);
        canvas.PaintFrame(surface);
        (float x, float y) = canvas.Viewport.LatLonToScreen(at.Lat, at.Lon);
        return bitmap.GetPixel((int)MathF.Round(x), (int)MathF.Round(y));
    }
}
