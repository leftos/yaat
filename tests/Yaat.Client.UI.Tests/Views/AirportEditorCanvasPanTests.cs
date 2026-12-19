using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Sim.Authoring.AirportMap;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Airport Editor's canvas pans on a middle drag, on a left drag with Space held, and on a plain wheel, and not on a
/// right or a plain left drag, which it keeps for its menus and its selection; Ctrl+wheel still zooms. The Scope's
/// canvas still pans on a right drag.
/// </summary>
public class AirportEditorCanvasPanTests
{
    private static readonly Point Start = new(400, 300);

    private static readonly Vector Step = new(60, 40);

    private static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    [AvaloniaFact]
    public void AMiddleDrag_Pans_ARightOrALeftDragDoesNot()
    {
        var canvas = new AirportEditorCanvas();
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = canvas,
        };
        window.Show();
        Settle(window);
        try
        {
            canvas.Viewport.CenterLat = 37.72;
            canvas.Viewport.CenterLon = -122.22;
            double centerLon = canvas.Viewport.CenterLon;
            double centerLat = canvas.Viewport.CenterLat;

            Drag(window, MouseButton.Right, RawInputModifiers.RightMouseButton);
            Drag(window, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            Assert.Equal(centerLon, canvas.Viewport.CenterLon);
            Assert.Equal(centerLat, canvas.Viewport.CenterLat);

            Drag(window, MouseButton.Middle, RawInputModifiers.MiddleMouseButton);
            Assert.NotEqual(centerLon, canvas.Viewport.CenterLon);
            Assert.NotEqual(centerLat, canvas.Viewport.CenterLat);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void AScopeCanvas_StillPansOnARightDrag()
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
        Settle(window);
        try
        {
            double centerLon = view.Canvas.Viewport.CenterLon;

            Drag(window, MouseButton.Right, RawInputModifiers.RightMouseButton);

            Assert.NotEqual(centerLon, view.Canvas.Viewport.CenterLon);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ASpaceLeftDrag_Pans_AndDrawsNothing()
    {
        var canvas = new AirportEditorCanvas { Mode = AirportEditorMode.DrawRunway };
        Window window = Show(canvas);
        try
        {
            Assert.True(canvas.IsFocused);
            (double lat, double lon) grabbed = canvas.Viewport.ScreenToLatLon((float)Start.X, (float)Start.Y);

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Drag(window, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.False(canvas.IsDrawing);
            Assert.Null(canvas.Selection);

            // The map stuck to the pointer: the point under the press is under the release.
            (double lat, double lon) underPointer = canvas.Viewport.ScreenToLatLon((float)(Start.X + Step.X), (float)(Start.Y + Step.Y));
            Assert.Equal(grabbed.lat, underPointer.lat, 9);
            Assert.Equal(grabbed.lon, underPointer.lon, 9);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void AfterSpaceIsReleased_ALeftDragDrawsAgain_AndDoesNotPan()
    {
        var canvas = new AirportEditorCanvas { Mode = AirportEditorMode.DrawRunway };
        Window window = Show(canvas);
        try
        {
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Drag(window, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            double centerLat = canvas.Viewport.CenterLat;
            double centerLon = canvas.Viewport.CenterLon;

            // A press elsewhere: a second press at the same point would be a double-click, which finishes a runway.
            DragFrom(window, new Point(650, 450), MouseButton.Left, RawInputModifiers.LeftMouseButton);

            Assert.True(canvas.IsDrawing);
            Assert.Equal(centerLat, canvas.Viewport.CenterLat);
            Assert.Equal(centerLon, canvas.Viewport.CenterLon);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ASpaceLeftDrag_SelectsNothing()
    {
        var document = AirportMapDocument.Read(File.ReadAllText(OakPath));
        MapPosition parking = document.Features.First(f => f.FeatureType == "parking").Coordinates[0];
        var canvas = new AirportEditorCanvas { Document = document };
        Window window = Show(canvas);
        try
        {
            canvas.Viewport.CenterLat = parking.Lat;
            canvas.Viewport.CenterLon = parking.Lon;

            Drag(window, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            Assert.NotNull(canvas.Selection);
            canvas.Selection = null;

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Drag(window, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.Null(canvas.Selection);
            Assert.NotEqual(parking.Lon, canvas.Viewport.CenterLon);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void APlainWheelPans_AndCtrlWheelZooms()
    {
        var canvas = new AirportEditorCanvas();
        Window window = Show(canvas);
        try
        {
            double zoom = canvas.Viewport.Zoom;
            double centerLat = canvas.Viewport.CenterLat;
            double centerLon = canvas.Viewport.CenterLon;

            // A notch down moves the map up, as a drag of the same travel does.
            window.MouseWheel(Start, new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(zoom, canvas.Viewport.Zoom);
            Assert.True(canvas.Viewport.CenterLat < centerLat);
            Assert.Equal(centerLon, canvas.Viewport.CenterLon);

            // A scroll right (a negative X delta) moves the map left, and leaves the latitude alone.
            double pannedLat = canvas.Viewport.CenterLat;
            window.MouseWheel(Start, new Vector(-1, 0));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(pannedLat, canvas.Viewport.CenterLat);
            Assert.True(canvas.Viewport.CenterLon > centerLon);

            window.MouseWheel(Start, new Vector(0, -1), RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            Assert.NotEqual(zoom, canvas.Viewport.Zoom);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void AHeldSpace_PansOnEveryDrag_UntilItIsReleased()
    {
        var canvas = new AirportEditorCanvas { Mode = AirportEditorMode.DrawRunway };
        Window window = Show(canvas);
        try
        {
            double startLat = canvas.Viewport.CenterLat;
            double startLon = canvas.Viewport.CenterLon;

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Drag(window, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            Assert.NotEqual(startLat, canvas.Viewport.CenterLat);
            Assert.NotEqual(startLon, canvas.Viewport.CenterLon);

            // The first drag's release echoes a pointer capture loss; Space is still held, so this one pans too.
            double firstLat = canvas.Viewport.CenterLat;
            double firstLon = canvas.Viewport.CenterLon;
            DragFrom(window, new Point(650, 450), MouseButton.Left, RawInputModifiers.LeftMouseButton);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.NotEqual(firstLat, canvas.Viewport.CenterLat);
            Assert.NotEqual(firstLon, canvas.Viewport.CenterLon);
            Assert.False(canvas.IsDrawing);
            Assert.Null(canvas.Selection);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ACaptureLostWithoutItsRelease_DropsHeldSpace()
    {
        var canvas = new AirportEditorCanvas { Mode = AirportEditorMode.DrawRunway };
        Window window = Show(canvas);
        try
        {
            IPointer? pointer = null;
            canvas.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel, handledEventsToo: true);

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.MouseDown(Start, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            pointer!.Capture(null);
            Dispatcher.UIThread.RunJobs();
            window.MouseUp(Start, MouseButton.Left);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            double centerLat = canvas.Viewport.CenterLat;
            double centerLon = canvas.Viewport.CenterLon;

            DragFrom(window, new Point(650, 450), MouseButton.Left, RawInputModifiers.LeftMouseButton);

            Assert.True(canvas.IsDrawing);
            Assert.Equal(centerLat, canvas.Viewport.CenterLat);
            Assert.Equal(centerLon, canvas.Viewport.CenterLon);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void AWheelPan_UpdatesTheHoverUnderTheStillPointer()
    {
        var document = AirportMapDocument.Read(File.ReadAllText(OakPath));
        MapFeature parking = document.Features.First(f => f.FeatureType == "parking");
        int parkingIndex = document.Features.IndexOf(parking);
        var canvas = new AirportEditorCanvas { Document = document };
        Window window = Show(canvas);
        try
        {
            canvas.Viewport.Zoom = 200;
            canvas.Viewport.CenterLat = parking.Coordinates[0].Lat;
            canvas.Viewport.CenterLon = parking.Coordinates[0].Lon;

            window.MouseMove(Start);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(parkingIndex, canvas.Hover?.FeatureIndex);

            window.MouseWheel(Start, new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();

            AirportEditorHit? expected = AirportEditorHitTest.Find(
                AirportEditorScene.Build(document),
                canvas.Viewport,
                (float)Start.X,
                (float)Start.Y,
                null
            );
            Assert.NotEqual(parkingIndex, expected?.FeatureIndex);
            Assert.Equal(expected, canvas.Hover);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void AWheelPan_KeepsTheDrawCursorAtThePointer()
    {
        var canvas = new AirportEditorCanvas { Mode = AirportEditorMode.DrawTaxiway };
        Window window = Show(canvas);
        try
        {
            // One vertex starts the drawing, so the frame carries the ghost and its crosshair.
            window.MouseDown(Start, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.MouseUp(Start, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            var at = new Point(650, 450);
            window.MouseMove(at);
            Dispatcher.UIThread.RunJobs();
            window.MouseWheel(at, new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();

            (double lat, double lon) under = canvas.Viewport.ScreenToLatLon((float)at.X, (float)at.Y);
            MapPosition? cursor = canvas.SnapshotForTesting()!.Ghost?.Cursor;
            Assert.NotNull(cursor);
            Assert.Equal(under.lat, cursor.Value.Lat, 9);
            Assert.Equal(under.lon, cursor.Value.Lon, 9);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ASpaceLeftDrag_MovesWithoutLeftButtonFlag_StillPans()
    {
        var canvas = new AirportEditorCanvas { Mode = AirportEditorMode.DrawRunway };
        Window window = Show(canvas);
        try
        {
            (double lat, double lon) grabbed = canvas.Viewport.ScreenToLatLon((float)Start.X, (float)Start.Y);
            Point end = Start + Step;

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.MouseDown(Start, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            // RawInputModifiers.None: the move carries no held-button flag, as the touch-display Mac's emulated mouse delivers it.
            window.MouseMove(end, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.MouseUp(end, MouseButton.Left);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            (double lat, double lon) underPointer = canvas.Viewport.ScreenToLatLon((float)end.X, (float)end.Y);
            Assert.Equal(grabbed.lat, underPointer.lat, 9);
            Assert.Equal(grabbed.lon, underPointer.lon, 9);
            Assert.False(canvas.IsDrawing);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ASpaceLeftDrag_HeldFlagThenButtonlessMove_EndsThePan()
    {
        var canvas = new AirportEditorCanvas { Mode = AirportEditorMode.DrawRunway };
        Window window = Show(canvas);
        try
        {
            (double lat, double lon) grabbed = canvas.Viewport.ScreenToLatLon((float)Start.X, (float)Start.Y);
            Point first = Start + Step;
            Point end = new(Start.X + (Step.X * 3), Start.Y + (Step.Y * 3));

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.MouseDown(Start, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.MouseMove(first, RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            // A real mouse's release lost to another window: this move stops reporting the left button, so the pan ends.
            window.MouseMove(Start + (Step * 2), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            window.MouseUp(end, MouseButton.Left);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            (double lat, double lon) underFirst = canvas.Viewport.ScreenToLatLon((float)first.X, (float)first.Y);
            Assert.Equal(grabbed.lat, underFirst.lat, 9);
            Assert.Equal(grabbed.lon, underFirst.lon, 9);
            Assert.False(canvas.IsDrawing);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ASpaceLeftPan_AfterAReleaseLostToAnotherWindow_StillPansOnTheNextPan()
    {
        var canvas = new AirportEditorCanvas { Mode = AirportEditorMode.DrawRunway };
        Window window = Show(canvas);
        try
        {
            double startLat = canvas.Viewport.CenterLat;
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            // First pan: the release never arrives (another window took it), so the pan is left stale.
            window.MouseDown(Start, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.MouseMove(Start + Step, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(startLat, canvas.Viewport.CenterLat);

            Point secondStart = new(Start.X + 80, Start.Y + 60);
            Point secondEnd = secondStart + Step;
            (double lat, double lon) grabbed = canvas.Viewport.ScreenToLatLon((float)secondStart.X, (float)secondStart.Y);

            window.MouseDown(secondStart, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.MouseMove(secondEnd, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.MouseUp(secondEnd, MouseButton.Left);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            (double lat, double lon) underPointer = canvas.Viewport.ScreenToLatLon((float)secondEnd.X, (float)secondEnd.Y);
            Assert.Equal(grabbed.lat, underPointer.lat, 6);
            Assert.Equal(grabbed.lon, underPointer.lon, 6);
            Assert.False(canvas.IsDrawing);
        }
        finally
        {
            window.Close();
            canvas.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Window Show(AirportEditorCanvas canvas)
    {
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = canvas,
        };
        window.Show();
        Settle(window);
        canvas.Focus();
        Settle(window);
        return window;
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Drag(Window window, MouseButton button, RawInputModifiers held) => DragFrom(window, Start, button, held);

    private static void DragFrom(Window window, Point from, MouseButton button, RawInputModifiers held)
    {
        window.MouseDown(from, button);
        Dispatcher.UIThread.RunJobs();
        window.MouseMove(from + Step, held);
        Dispatcher.UIThread.RunJobs();
        window.MouseUp(from + Step, button);
        Dispatcher.UIThread.RunJobs();
    }
}
