using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Services.Imagery;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Airport Editor's Probe mode on the committed OAK map: the Probe toggle fits the toolbar, two left clicks on stands
/// route the probe with the Graph toggle off, Space-held and middle drags pan and pick nothing, a click away from every node
/// picks nothing, Esc first clears the probe and then leaves the mode, the Properties panel shows the "Taxi probe" readout
/// only in Probe mode, an unreachable stand shows the not-found text and a red end ring, and the route is drawn in lime.
/// </summary>
public class AirportEditorProbeTests
{
    private static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    private static readonly SKColor RouteLime = SKColor.Parse("#b6ff3b");

    private static readonly Point PanStep = new(80, 60);

    [AvaloniaFact]
    public void ProbeModeButton_FitsTheToolbarAtTheDefaultWidth()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            window.Show();
            MainWindowHost.Pump();
            ToggleButton probe = window.FindControl<ToggleButton>("ProbeModeButton")!;
            Assert.Equal("Probe", probe.Content);

            Point rightEdge = probe.TranslatePoint(new Point(probe.Bounds.Width, 0), window)!.Value;

            Assert.True(
                rightEdge.X <= window.ClientSize.Width,
                $"The Probe button's right edge is at {rightEdge.X} px; the window is {window.ClientSize.Width} px wide"
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FileMenu_HoldsTheOpenExportAndSidecarItems()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            Button file = window.FindControl<Button>("FileMenuButton")!;
            Assert.Equal("File", file.Content);

            MenuFlyout flyout = OpenFileMenu(window);

            AirportEditorViewModel viewModel = window.ViewModel;
            List<MenuItem> items = [.. flyout.Items.OfType<MenuItem>()];
            string?[] headers = ["Open from vNAS cache…", "Open file…", "Open folder…", "Export GeoJSON…", "Write sidecar"];
            Assert.Equal(headers, items.Select(item => item.Header as string));
            object?[] commands =
            [
                viewModel.OpenFromCacheCommand,
                viewModel.OpenFileCommand,
                viewModel.OpenFolderCommand,
                viewModel.ExportMapCommand,
                viewModel.WriteSidecarCommand,
            ];
            Assert.Equal(commands, items.Select(item => (object?)item.Command));
            Assert.Equal(new KeyGesture(Key.S, KeyModifiers.Control), items[3].InputGesture);
            Assert.Equal("Export the map as a GeoJSON file for vNAS data-admin (Ctrl+S)", (string?)ToolTip.GetTip(items[3]));
            Assert.Equal(
                "Write the movement-area marks, gate areas, corner fillet overrides and helipad flags into the airport's sidecar "
                    + "in the checkout set in Settings > "
                    + "Ground > Sidecar checkout folder",
                (string?)ToolTip.GetTip(items[4])
            );
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Opens the toolbar's File menu with a click on its button. Shared with the Airport Editor window tests.</summary>
    /// <param name="window">The Airport Editor window, shown.</param>
    /// <returns>The open menu.</returns>
    internal static MenuFlyout OpenFileMenu(Window window)
    {
        Button file = window.FindControl<Button>("FileMenuButton")!;
        Point centre = file.TranslatePoint(new Point(file.Bounds.Width / 2, file.Bounds.Height / 2), window)!.Value;
        window.MouseMove(centre);
        MainWindowHost.Pump();
        window.MouseDown(centre, MouseButton.Left);
        MainWindowHost.Pump();
        window.MouseUp(centre, MouseButton.Left);
        MainWindowHost.Pump();
        MenuFlyout flyout = Assert.IsType<MenuFlyout>(file.Flyout);
        Assert.True(flyout.IsOpen);
        return flyout;
    }

    /// <summary>Clicks one of the File menu's items, opening the menu first. Shared with the Airport Editor window tests.</summary>
    /// <param name="window">The Airport Editor window, shown.</param>
    /// <param name="name">The item's name.</param>
    /// <returns>The clicked item.</returns>
    internal static MenuItem ClickFileMenuItem(Window window, string name)
    {
        MenuFlyout flyout = OpenFileMenu(window);
        MenuItem item = Assert.Single(flyout.Items.OfType<MenuItem>(), item => item.Name == name);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        MainWindowHost.Pump();
        return item;
    }

    [AvaloniaFact]
    public async Task ProbeMode_TwoLeftClicksOnStands_RouteTheProbe()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            Assert.False(window.ViewModel.ShowGraph);
            EnterProbeMode(window);

            AirportMapTaxiProbeRoute route = await ProbeAsync(window, canvas, "GA1", "A");

            AirportEditorProbeOverlay overlay = Assert.IsType<AirportEditorProbeOverlay>(canvas.SnapshotForTesting()!.ProbeOverlay);
            AirportGroundLayout layout = canvas.ProbeLayout!;
            Assert.Equal(route.NodeIds.Count, overlay.Route.Count);
            Assert.Equal(Parking(layout, "GA1").Position, overlay.From);
            Assert.Equal(Parking(layout, "A").Position, overlay.To);
            Assert.False(overlay.NotFound);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProbeMode_ClickNearANode_PicksIt()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            EnterProbeMode(window);
            AirportGroundLayout layout = canvas.ProbeLayout!;
            GroundNode ga1 = Parking(layout, "GA1");
            ZoomOnNode(window, canvas, ga1);
            Point near = OffNode(canvas, layout, ga1, 10);

            Click(window, canvas.TranslatePoint(near, window)!.Value, MouseButton.Left);

            Assert.Equal(ga1.Id, window.ViewModel.ProbeFrom);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Nearest_PicksWithinThePointRange_AndNothingJustOutsideIt()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            AirportGroundLayout layout = canvas.ProbeLayout!;
            GroundNode ga1 = Parking(layout, "GA1");
            ZoomOnNode(window, canvas, ga1);
            var mouseTap = new Size(4, 4);

            Point inside = OffNode(canvas, layout, ga1, AirportEditorHitTest.PointRange - 0.5);
            Point outside = OffNode(canvas, layout, ga1, AirportEditorHitTest.PointRange + 0.5);

            Assert.Equal(ga1.Id, AirportEditorNodePick.Nearest(layout, canvas.Viewport, inside, mouseTap));
            Assert.Null(AirportEditorNodePick.Nearest(layout, canvas.Viewport, outside, mouseTap));
        }
        finally
        {
            window.Close();
        }
    }

    // A point the given pixels off the node, in the first of eight directions where every other node is at least twice the
    // point range away from it.
    private static Point OffNode(AirportEditorCanvas canvas, AirportGroundLayout layout, GroundNode node, double pixels)
    {
        (float cx, float cy) = canvas.Viewport.LatLonToScreen(node.Position.Lat, node.Position.Lon);
        for (int i = 0; i < 8; i++)
        {
            double angle = i * Math.PI / 4;
            var at = new Point(cx + (pixels * Math.Cos(angle)), cy + (pixels * Math.Sin(angle)));
            bool clear = layout
                .Nodes.Values.Where(other => other.Id != node.Id)
                .All(other => ScreenDistance(canvas, other, at) >= 2 * AirportEditorHitTest.PointRange);
            if (clear)
            {
                return at;
            }
        }

        throw new InvalidOperationException($"Every direction off node {node.Id} has another node within reach");
    }

    private static double ScreenDistance(AirportEditorCanvas canvas, GroundNode node, Point at)
    {
        (float x, float y) = canvas.Viewport.LatLonToScreen(node.Position.Lat, node.Position.Lon);
        return Math.Sqrt(((x - at.X) * (x - at.X)) + ((y - at.Y) * (y - at.Y)));
    }

    [AvaloniaFact]
    public async Task ProbeMode_SpaceHeldLeftDrag_PansAndPicksNothing()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            EnterProbeMode(window);
            Point at = ZoomOnNode(window, canvas, Parking(canvas.ProbeLayout!, "GA1"));
            double centerLon = canvas.Viewport.CenterLon;
            canvas.Focus();
            MainWindowHost.Pump();

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Drag(window, at, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            MainWindowHost.Pump();

            Assert.NotEqual(centerLon, canvas.Viewport.CenterLon);
            Assert.Null(window.ViewModel.ProbeFrom);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProbeMode_MiddleButton_PicksNothing()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            EnterProbeMode(window);
            Point at = ZoomOnNode(window, canvas, Parking(canvas.ProbeLayout!, "GA1"));

            Click(window, at, MouseButton.Middle);

            Assert.Null(window.ViewModel.ProbeFrom);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProbeMode_ClickAwayFromAnyNode_PicksNothing()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            EnterProbeMode(window);
            var corner = new Point(3, 3);
            Assert.Null(AirportEditorNodePick.Nearest(canvas.ProbeLayout, canvas.Viewport, corner, new Size(40, 40)));

            Click(window, canvas.TranslatePoint(corner, window)!.Value, MouseButton.Left);

            Assert.Null(window.ViewModel.ProbeFrom);
            Assert.Null(canvas.SnapshotForTesting()!.ProbeOverlay);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Escape_InProbeMode_FirstClearsThenLeavesTheMode()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            EnterProbeMode(window);
            Click(window, ZoomOnNode(window, canvas, Parking(canvas.ProbeLayout!, "GA1")), MouseButton.Left);
            Assert.NotNull(window.ViewModel.ProbeFrom);

            PressKey(window, PhysicalKey.Escape);

            Assert.Null(window.ViewModel.ProbeFrom);
            Assert.Equal(AirportEditorMode.Probe, window.ViewModel.Mode);
            Assert.Null(canvas.SnapshotForTesting()!.ProbeOverlay);

            PressKey(window, PhysicalKey.Escape);

            Assert.Equal(AirportEditorMode.Select, window.ViewModel.Mode);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProbePanel_ShowsInProbeModeOnly_WithTheReadoutTexts()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            Control section = window.FindControl<Control>("ProbeSection")!;
            TextBlock noSelection = window.FindControl<TextBlock>("NoSelectionText")!;
            Assert.False(section.IsVisible);
            Assert.True(noSelection.IsVisible);
            EnterProbeMode(window);

            await ProbeAsync(window, canvas, "GA1", "A");

            Assert.True(section.IsVisible);
            Assert.False(noSelection.IsVisible);
            List<string> texts = ShownTexts(section);
            Assert.Contains("Taxi probe", texts);
            Assert.Contains("Stand GA1", texts);
            Assert.Contains("Stand A", texts);
            Assert.Contains("Large jet", texts);
            Assert.Contains("Shipped ARTCC config (unsaved sidecar edits not used)", texts);
            Assert.Contains("Click a node to start, another to end. Esc clears.", texts);
            Assert.Contains(window.ViewModel.ProbeTaxiwaysText!, texts);
            Assert.Contains(window.ViewModel.ProbeLengthText!, texts);
            Assert.False(window.FindControl<TextBlock>("ProbeNotFoundText")!.IsVisible);

            window.ViewModel.PickMode(AirportEditorMode.Select);
            MainWindowHost.Pump();

            Assert.False(section.IsVisible);
            Assert.True(noSelection.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProbeUnreachable_ShowsTheNotFoundText_AndARedEndRing()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            AirportEditorViewModel viewModel = window.ViewModel;
            int ga1 = ParkingFeature(viewModel.Document!, "GA1");
            MapPosition stand = viewModel.Document!.Features[ga1].Coordinates[0];
            viewModel.MoveFeature(ga1, new MapPosition(stand.Lon, stand.Lat + (0.2 / 60.0)));
            await viewModel.ValidationLoad;
            MainWindowHost.Pump();
            Assert.Empty(Parking(canvas.ProbeLayout!, "GA1").Edges);
            EnterProbeMode(window);

            Click(window, ZoomOnNode(window, canvas, Parking(canvas.ProbeLayout!, "GA1")), MouseButton.Left);
            Click(window, ZoomOnNode(window, canvas, Parking(canvas.ProbeLayout!, "A")), MouseButton.Left);
            await viewModel.ProbeLoad;
            MainWindowHost.Pump();

            Assert.Null(viewModel.ProbeRoute);
            TextBlock notFound = window.FindControl<TextBlock>("ProbeNotFoundText")!;
            Assert.True(notFound.IsVisible);
            Assert.Equal("No route from Stand GA1 to Stand A: no taxiway reaches it with the shipped config", notFound.Text);
            AirportEditorProbeOverlay overlay = Assert.IsType<AirportEditorProbeOverlay>(canvas.SnapshotForTesting()!.ProbeOverlay);
            Assert.True(overlay.NotFound);
            Assert.Empty(overlay.Route);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProbeRender_DrawsTheRoute()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            EnterProbeMode(window);
            await ProbeAsync(window, canvas, "GA1", "A");
            AirportEditorProbeOverlay overlay = canvas.SnapshotForTesting()!.ProbeOverlay!;
            LatLon first = overlay.Route[0];
            LatLon second = overlay.Route[1];
            FrameSegment(canvas, first, second);

            using SKBitmap frame = canvas.RenderForTesting();

            (float x0, float y0) = canvas.Viewport.LatLonToScreen(first.Lat, first.Lon);
            (float x1, float y1) = canvas.Viewport.LatLonToScreen(second.Lat, second.Lon);
            int lime = 0;
            for (int step = 30; step <= 70; step++)
            {
                double t = step / 100.0;
                int x = (int)Math.Round(x0 + ((x1 - x0) * t));
                int y = (int)Math.Round(y0 + ((y1 - y0) * t));
                if ((x >= 0) && (y >= 0) && (x < frame.Width) && (y < frame.Height) && IsNear(frame.GetPixel(x, y), RouteLime))
                {
                    lime++;
                }
            }

            Assert.True(lime > 0, $"No route lime between ({x0}, {y0}) and ({x1}, {y1})");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProbeMode_PointerMove_ShowsNoSnapMarker()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            EnterProbeMode(window);
            MapPosition vertex = window.ViewModel.Document!.Features.First(f => f.FeatureType == "taxiway").Coordinates[0];
            canvas.Viewport.Zoom = 200;
            canvas.Viewport.CenterLat = vertex.Lat;
            canvas.Viewport.CenterLon = vertex.Lon;
            MainWindowHost.Pump();
            (float x, float y) = canvas.Viewport.LatLonToScreen(vertex.Lat, vertex.Lon);

            window.MouseMove(canvas.TranslatePoint(new Point(x + 2, y + 2), window)!.Value);
            MainWindowHost.Pump();

            AirportEditorRenderSnapshot frame = canvas.SnapshotForTesting()!;
            Assert.Null(frame.SnapAt);
            Assert.Null(frame.Ghost);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EnteringProbeMode_ClearsTheSelection()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            window.ViewModel.SelectedFeatureIndex = 0;
            MainWindowHost.Pump();
            Assert.NotNull(canvas.Selection);

            EnterProbeMode(window);

            Assert.Null(window.ViewModel.SelectedFeatureIndex);
            Assert.Null(canvas.Selection);
        }
        finally
        {
            window.Close();
        }
    }

    // Centres the map on the segment and zooms until it spans 60 to 400 px, so the end rings cover only its ends.
    private static void FrameSegment(AirportEditorCanvas canvas, LatLon first, LatLon second)
    {
        canvas.Viewport.CenterLat = (first.Lat + second.Lat) / 2;
        canvas.Viewport.CenterLon = (first.Lon + second.Lon) / 2;
        for (int i = 0; i < 30; i++)
        {
            double length = ScreenLength(canvas, first, second);
            if (length < 60)
            {
                canvas.Viewport.Zoom *= 1.5;
            }
            else if (length > 400)
            {
                canvas.Viewport.Zoom /= 1.5;
            }
            else
            {
                return;
            }
        }
    }

    private static double ScreenLength(AirportEditorCanvas canvas, LatLon first, LatLon second)
    {
        (float x0, float y0) = canvas.Viewport.LatLonToScreen(first.Lat, first.Lon);
        (float x1, float y1) = canvas.Viewport.LatLonToScreen(second.Lat, second.Lon);
        return Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0)));
    }

    private static async Task<AirportMapTaxiProbeRoute> ProbeAsync(AirportEditorWindow window, AirportEditorCanvas canvas, string from, string to)
    {
        Click(window, ZoomOnNode(window, canvas, Parking(canvas.ProbeLayout!, from)), MouseButton.Left);
        Click(window, ZoomOnNode(window, canvas, Parking(canvas.ProbeLayout!, to)), MouseButton.Left);
        await window.ViewModel.ProbeLoad;
        MainWindowHost.Pump();
        return Assert.IsType<AirportMapTaxiProbeRoute>(window.ViewModel.ProbeRoute);
    }

    private static List<string> ShownTexts(Control section) =>
        [
            .. section
                .GetVisualDescendants()
                .OfType<Control>()
                .Where(control => control.IsEffectivelyVisible)
                .Select(control =>
                    control switch
                    {
                        TextBox box => box.Text,
                        TextBlock block => block.Text,
                        _ => null,
                    }
                )
                .OfType<string>(),
        ];

    // Centres the map on the node, zoomed in, and gives the window point it is drawn at.
    private static Point ZoomOnNode(AirportEditorWindow window, AirportEditorCanvas canvas, GroundNode node)
    {
        canvas.Viewport.Zoom = 200;
        canvas.Viewport.CenterLat = node.Position.Lat;
        canvas.Viewport.CenterLon = node.Position.Lon;
        canvas.MarkDirty();
        MainWindowHost.Pump();
        (float x, float y) = canvas.Viewport.LatLonToScreen(node.Position.Lat, node.Position.Lon);
        return canvas.TranslatePoint(new Point(x, y), window)!.Value;
    }

    private static void EnterProbeMode(AirportEditorWindow window)
    {
        ToggleButton probe = window.FindControl<ToggleButton>("ProbeModeButton")!;
        probe.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MainWindowHost.Pump();
        Assert.Equal(AirportEditorMode.Probe, window.ViewModel.Mode);
        Assert.True(probe.IsChecked);
    }

    private static void Click(Window window, Point at, MouseButton button)
    {
        window.MouseMove(at);
        MainWindowHost.Pump();
        window.MouseDown(at, button);
        MainWindowHost.Pump();
        window.MouseUp(at, button);
        MainWindowHost.Pump();
    }

    private static void Drag(Window window, Point from, MouseButton button, RawInputModifiers held)
    {
        window.MouseDown(from, button);
        MainWindowHost.Pump();
        window.MouseMove(from + PanStep, held);
        MainWindowHost.Pump();
        window.MouseUp(from + PanStep, button);
        MainWindowHost.Pump();
    }

    private static void PressKey(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        MainWindowHost.Pump();
    }

    private static bool IsNear(SKColor actual, SKColor colour) =>
        (Math.Abs(actual.Red - colour.Red) <= 40) && (Math.Abs(actual.Green - colour.Green) <= 40) && (Math.Abs(actual.Blue - colour.Blue) <= 40);

    private static GroundNode Parking(AirportGroundLayout layout, string name)
    {
        GroundNode? node = layout.FindParkingByName(name);
        Assert.NotNull(node);
        return node;
    }

    private static int ParkingFeature(AirportMapDocument document, string name)
    {
        for (int index = 0; index < document.Features.Count; index++)
        {
            MapFeature feature = document.Features[index];
            if ((feature.FeatureType == "parking") && string.Equals(NameOf(feature), name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        throw new InvalidOperationException($"No parking {name} in the OAK map");
    }

    private static string? NameOf(MapFeature feature) => feature.CloneProperties()?["name"]?.GetValue<string>();

    private static AirportEditorCanvas MapCanvasOf(AirportEditorWindow window) => window.FindControl<AirportEditorCanvas>("MapCanvas")!;

    // The window at its default 1100 x 700 whatever the preferences hold, over the KOAK map and a USGS stub that holds
    // every tile request until it is cancelled.
    private static AirportEditorWindow NewWindow(AirportLayoutDownloader downloader)
    {
        var window = new AirportEditorWindow(
            new UserPreferences(),
            _ => new AirportEditorViewModel(new AirportMapSourceLoader(downloader), new OakPrompts(), NoAirportImagery.Instance, null),
            onTileArrived => new UsgsImageryTileCache(
                new HeldTiles(),
                Path.Combine(Path.GetTempPath(), "yaat-tiles-" + Guid.NewGuid().ToString("N")),
                TimeProvider.System,
                action => Avalonia.Threading.Dispatcher.UIThread.Post(action),
                onTileArrived
            )
        )
        {
            Width = 1100,
            Height = 700,
        };
        return window;
    }

    private static async Task ShowAndOpenOakAsync(AirportEditorWindow window)
    {
        window.Show();
        MainWindowHost.Pump();
        await window.ViewModel.OpenFileCommand.ExecuteAsync(null);
        MainWindowHost.Pump();
        await window.ViewModel.ValidationLoad;
        MainWindowHost.Pump();
        Assert.NotNull(MapCanvasOf(window).ProbeLayout);
    }

    // USGS for the tests: every tile request waits until it is cancelled.
    private sealed class HeldTiles : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    // Answers the file picker with the committed KOAK map and cancels every other prompt.
    private sealed class OakPrompts : IAirportEditorPrompts
    {
        public Task<string?> PickExportFileAsync(string suggestedPath) => Task.FromResult<string?>(null);

        public Task<MapOverwriteChoice> AskOverwriteCommentsAsync(string fileName, MapCommentLines comments) =>
            Task.FromResult(MapOverwriteChoice.Cancel);

        public Task<UnsavedMapChoice> AskUnsavedMapChangesAsync(string mapName, string? openingName) => Task.FromResult(UnsavedMapChoice.Discard);

        public Task<string?> AskAirportIdAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickMapFileAsync() => Task.FromResult<string?>(OakPath);

        public Task<string?> PickMapFolderAsync() => Task.FromResult<string?>(null);

        public Task<UnsavedSidecarChoice> AskUnsavedSidecarAsync(string airportName, bool closing) => Task.FromResult(UnsavedSidecarChoice.Discard);
    }
}
