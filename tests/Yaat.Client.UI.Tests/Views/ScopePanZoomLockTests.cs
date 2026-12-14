using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// DISPLAY's LOCK: while locked the wheel does not zoom and a right drag does not pan, but the RANGE spinner and
/// <c>.scope range</c> still change the range; LOCK and the MVA tint are kept in a pref set.
/// </summary>
public class ScopePanZoomLockTests
{
    [AvaloniaFact]
    public void Locked_TheWheelDoesNotZoom()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            var centre = new Point(400, 300);
            main.RunScopeCommand(".scope lock on");
            double zoom = view.Canvas.Viewport.Zoom;

            window.MouseWheel(centre, new Vector(0, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(zoom, view.Canvas.Viewport.Zoom);

            main.RunScopeCommand(".scope lock off");
            window.MouseWheel(centre, new Vector(0, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(zoom, view.Canvas.Viewport.Zoom);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Locked_ARightDragDoesNotPan()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            main.RunScopeCommand(".scope lock on");
            double centerLon = view.Canvas.Viewport.CenterLon;

            RightDrag(window, new Point(400, 300), new Vector(60, 40));
            Assert.Equal(centerLon, view.Canvas.Viewport.CenterLon);

            main.RunScopeCommand(".scope lock off");
            RightDrag(window, new Point(400, 300), new Vector(60, 40));
            Assert.NotEqual(centerLon, view.Canvas.Viewport.CenterLon);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Zooming in below 1 NM from a range of 1 syncs the range in eighths, and the RANGE readout shows it.</summary>
    [AvaloniaFact]
    public void ZoomingBelowOneNm_FromARangeOfOne_SyncsTheRangeAndTheReadout()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            var scope = (ScopeViewModel)view.DataContext!;
            main.RunScopeCommand(".scope range 1");
            Dispatcher.UIThread.RunJobs();

            // One wheel step zooms in by its own factor; the zoom is set first so that the step lands on 4 times the
            // range-1 zoom, a view of 0.25 NM.
            var centre = new Point(400, 300);
            double rangeOneZoom = view.Canvas.Viewport.Zoom;
            window.MouseWheel(centre, new Vector(0, 1));
            Dispatcher.UIThread.RunJobs();
            double stepFactor = view.Canvas.Viewport.Zoom / rangeOneZoom;
            view.Canvas.Viewport.Zoom = rangeOneZoom * 4 / stepFactor;
            window.MouseWheel(centre, new Vector(0, 1));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0.25, scope.RangeNm);
            Assert.Equal("0.25", scope.SpinnerValue(ScopeToolbarButtons.Find(ScopeButtonId.Range)!));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// A wheel zoom-out stops where the view shows 256 NM, the greatest range CRC STARS shows, stores that range, and at that
    /// floor a further tick moves neither the zoom nor the stored centre.
    /// </summary>
    [AvaloniaFact]
    public void WheelingOutPast256Nm_StopsAt256()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            var scope = (ScopeViewModel)view.DataContext!;
            main.RunScopeCommand(".scope range 200");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(200, scope.RangeNm);

            // Off the canvas centre, where a zoom about the wheel point moves the stored centre.
            var wheelPoint = new Point(700, 150);
            WheelOutToTheFloor(view, window, wheelPoint);

            float maxPixels = Math.Max(view.Canvas.Viewport.PixelWidth, view.Canvas.Viewport.PixelHeight);
            Assert.Equal(256, scope.RangeNm);
            Assert.Equal(256, maxPixels * 60.0 / (5000.0 * view.Canvas.Viewport.Zoom), 0.5);

            double centerLat = scope.CenterLat;
            double centerLon = scope.CenterLon;
            for (int i = 0; i < 3; i++)
            {
                window.MouseWheel(wheelPoint, new Vector(0, -1));
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal(centerLat, scope.CenterLat, 6);
            Assert.Equal(centerLon, scope.CenterLon, 6);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>From the 256 NM floor one wheel-in tick zooms in again.</summary>
    [AvaloniaFact]
    public void WheelingInFrom256Nm_ZoomsIn()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            var scope = (ScopeViewModel)view.DataContext!;
            main.RunScopeCommand(".scope range 200");
            Dispatcher.UIThread.RunJobs();
            WheelOutToTheFloor(view, window, new Point(700, 150));
            Assert.Equal(256, scope.RangeNm);

            window.MouseWheel(new Point(700, 150), new Vector(0, 1));
            Dispatcher.UIThread.RunJobs();

            Assert.True(scope.RangeNm < 256);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Locked_TheRangeSpinnerAndScopeRange_StillChangeTheRange()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            var scope = (ScopeViewModel)view.DataContext!;
            main.RunScopeCommand(".scope lock on");
            double zoom = view.Canvas.Viewport.Zoom;

            scope.StepSpinner(ScopeButtonId.Range, 5);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ScopeViewModel.DefaultRangeNm - 5, scope.RangeNm);
            Assert.NotEqual(zoom, view.Canvas.Viewport.Zoom);

            main.RunScopeCommand(".scope range 20");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(20, scope.RangeNm);
            Assert.Equal(20, view.Canvas.RangeNm);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void LockAndTheMvaTint_AreKeptInAPrefSet()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        ScopeMapToolsCommandTests.LoadSource(main);
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        scope.IsPanZoomLocked = true;
        scope.ShowMvaHints = true;

        ScopePrefSet set = scope.CapturePrefSet("MINE");
        Assert.Equal(new ScopePrefMapTools(Mva: true, Lock: true, RangeRing: null, Weather: null, FixesAndMarkers: null), set.MapTools);

        scope.IsPanZoomLocked = false;
        scope.ShowMvaHints = false;
        scope.ApplyPrefSet(set);

        Assert.True(scope.IsPanZoomLocked);
        Assert.True(scope.ShowMvaHints);
    }

    [AvaloniaFact]
    public void ASetsLockAndMva_AreApplied()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        ScopeMapToolsCommandTests.LoadSource(main);
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        ScopePrefSet set = scope.CapturePrefSet("MINE") with
        {
            MapTools = new ScopePrefMapTools(Mva: true, Lock: false, RangeRing: null, Weather: null, FixesAndMarkers: null),
        };
        scope.IsPanZoomLocked = true;
        scope.ShowMvaHints = false;

        scope.ApplyPrefSet(set);

        Assert.False(scope.IsPanZoomLocked);
        Assert.True(scope.ShowMvaHints);
    }

    /// <summary>Wheels out at <paramref name="point"/> until the zoom stops changing.</summary>
    private static void WheelOutToTheFloor(ScopeView view, Window window, Point point)
    {
        double lastZoom = view.Canvas.Viewport.Zoom;
        for (int i = 0; i < 50; i++)
        {
            window.MouseWheel(point, new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();
            double zoom = view.Canvas.Viewport.Zoom;
            if (zoom == lastZoom)
            {
                return;
            }

            lastZoom = zoom;
        }
    }

    [AvaloniaFact]
    public void Locked_ARightPressOnATrack_ThatMoves_StillOpensTheAircraftMenu()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            main.RunScopeCommand(".scope lock on");
            var at = new Point(400, 300);
            (double lat, double lon) = view.Canvas.Viewport.ScreenToLatLon((float)at.X, (float)at.Y);
            main.Aircraft.Add(
                new Models.AircraftModel
                {
                    Callsign = "UAL238",
                    AircraftType = "B738",
                    FiledAircraftType = "B738",
                    FlightRules = "IFR",
                    TransponderMode = "C",
                    Altitude = 5000,
                    GroundSpeed = 250,
                    Position = new Sim.LatLon(lat, lon),
                }
            );
            Dispatcher.UIThread.RunJobs();
            Point start = view.Canvas.TranslatePoint(at, window) ?? at;

            RightDrag(window, start, new Vector(6, 0));

            Assert.NotNull(view.ActiveContextMenu);
            view.ActiveContextMenu?.Close();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void RightDrag(Window window, Point from, Vector by)
    {
        window.MouseDown(from, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        window.MouseMove(from + by, RawInputModifiers.RightMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.MouseUp(from + by, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
    }

    private static (MainViewModel Main, ScopeView View, Window Window) ShowScope()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot)
        {
            CenterLat = 37.62,
            CenterLon = -122.38,
        };
        main.OpenScope = scope;
        var view = new ScopeView { DataContext = scope };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = view,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return (main, view, window);
    }
}
