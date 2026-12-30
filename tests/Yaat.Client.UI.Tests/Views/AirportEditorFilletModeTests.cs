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
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Airport Editor's Fillet mode on the committed OAK map: the Fillet toggle and the F key enter it, the fillet layer
/// is drawn only in it and only with corners to draw, a click on a corner selects it and shows the "Fillet corner"
/// section, a click away from every corner clears it, and the section hides outside the mode or once its corner is gone.
/// </summary>
public class AirportEditorFilletModeTests
{
    private static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    [AvaloniaFact]
    public async Task FilletToggle_EntersFilletMode()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            await ShowAndOpenOakAsync(window);
            ToggleButton fillet = window.FindControl<ToggleButton>("FilletModeButton")!;
            Assert.Equal("Fillet", fillet.Content);

            fillet.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            MainWindowHost.Pump();

            Assert.Equal(AirportEditorMode.Fillet, window.ViewModel.Mode);
            Assert.True(fillet.IsChecked);
            Assert.Equal("Fillet", MapCanvasOf(window).SnapshotForTesting()!.ModeText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FKey_EntersFilletMode()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            await ShowAndOpenOakAsync(window);
            MapCanvasOf(window).Focus();

            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.None);
            MainWindowHost.Pump();

            Assert.Equal(AirportEditorMode.Fillet, window.ViewModel.Mode);
            Assert.True(window.FindControl<ToggleButton>("FilletModeButton")!.IsChecked);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FilletCornerSection_ShowsOnlyInFilletModeWithASelection()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            await ShowAndOpenOakAsync(window);
            Control section = window.FindControl<Control>("FilletCornerSection")!;
            EnterFilletMode(window);
            Assert.False(section.IsVisible);

            AirportEditorCornerKey picked = ClickACorner(window);

            Assert.Equal(picked, window.ViewModel.SelectedCorner);
            Assert.True(section.IsVisible);

            window.ViewModel.PickMode(AirportEditorMode.Select);
            MainWindowHost.Pump();

            Assert.Null(window.ViewModel.SelectedCorner);
            Assert.False(section.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AClickAwayFromEveryCorner_ClearsTheSelection()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            await ShowAndOpenOakAsync(window);
            EnterFilletMode(window);
            ClickACorner(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);

            Click(window, canvas.TranslatePoint(new Point(4, canvas.Bounds.Height - 4), window)!.Value);

            Assert.Null(window.ViewModel.SelectedCorner);
            Assert.False(window.FindControl<Control>("FilletCornerSection")!.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FilletModeOff_DrawsNoFilletLayer()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = MapCanvasOf(window);

            Assert.Null(canvas.SnapshotForTesting()!.FilletOverlay);
            EnterFilletMode(window);
            Assert.NotEmpty(Assert.IsType<AirportEditorFilletOverlay>(canvas.SnapshotForTesting()!.FilletOverlay).Corners);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void NoAirportOpen_DrawsNoFilletLayer_AndTheFilletModeStaysOff()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            window.Show();
            MainWindowHost.Pump();

            window.FindControl<ToggleButton>("FilletModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            MainWindowHost.Pump();

            Assert.Equal(AirportEditorMode.Select, window.ViewModel.Mode);
            Assert.Null(MapCanvasOf(window).SnapshotForTesting()!.FilletOverlay);
            Assert.False(window.FindControl<Control>("FilletCornerSection")!.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AReportWithNoCorners_DrawsNoFilletLayer()
    {
        var empty = new AirportMapValidationResult(null, []);
        AirportEditorWindow window = NewWindow((_, _) => Task.FromResult(new AirportEditorValidationOutcome(empty, null)));
        try
        {
            window.Show();
            MainWindowHost.Pump();
            await window.ViewModel.OpenFilePathAsync(OakPath);
            await window.ViewModel.ValidationLoad;
            MainWindowHost.Pump();

            EnterFilletMode(window);

            Assert.Empty(window.ViewModel.FilletReport.Corners);
            Assert.Null(MapCanvasOf(window).SnapshotForTesting()!.FilletOverlay);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ASelectionWhoseCornerIsGone_HidesTheInspector()
    {
        bool gone = false;
        var empty = new AirportMapValidationResult(null, []);
        AirportEditorWindow window = NewWindow(
            (target, _) =>
                Task.FromResult(
                    new AirportEditorValidationOutcome(
                        gone
                            ? empty
                            : AirportMapValidation.Run(
                                target.Document,
                                target.LayoutId,
                                target.Airport,
                                new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: target.CornerFillets, Helipads: [])
                            ),
                        null
                    )
                )
        );
        try
        {
            await ShowAndOpenOakAsync(window);
            EnterFilletMode(window);
            ClickACorner(window);
            Control section = window.FindControl<Control>("FilletCornerSection")!;
            Assert.True(section.IsVisible);

            gone = true;
            window.ViewModel.ReplaceFilletDraft(new CornerFilletOverrides([]));
            await window.ViewModel.ValidationLoad;
            MainWindowHost.Pump();

            Assert.Null(window.ViewModel.SelectedCorner);
            Assert.False(section.IsVisible);
            Assert.Null(MapCanvasOf(window).SnapshotForTesting()!.FilletOverlay);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OrphanCentreOn_CentresTheMapOnTheSavedApex()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport built = window.ViewModel.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
            var moved = new CornerFilletOverride(
                built.ApexLat + 0.001,
                built.ApexLon,
                built.TaxiwayA!.Trim().ToUpperInvariant(),
                built.TaxiwayB!.Trim().ToUpperInvariant(),
                built.BearingA!.Value,
                built.BearingB!.Value,
                Suppress: true,
                RadiusFt: null,
                Force: false,
                TangentAFt: null,
                TangentBFt: null
            );
            window.ViewModel.ReplaceFilletDraft(new CornerFilletOverrides([moved]));
            await window.ViewModel.ValidationLoad;
            MainWindowHost.Pump();
            EnterFilletMode(window);
            Button centre = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "OrphanCentreButton");
            Point at = centre.TranslatePoint(new Point(centre.Bounds.Width / 2, centre.Bounds.Height / 2), window)!.Value;

            Click(window, at);

            AirportEditorCanvas canvas = MapCanvasOf(window);
            Assert.Equal(moved.ApexLat, canvas.Viewport.CenterLat, 9);
            Assert.Equal(moved.ApexLon, canvas.Viewport.CenterLon, 9);
        }
        finally
        {
            window.Close();
        }
    }

    // Clicks the first corner the fillet layer draws, at its mark, and returns the corner's key.
    private static AirportEditorCornerKey ClickACorner(AirportEditorWindow window)
    {
        AirportEditorCanvas canvas = MapCanvasOf(window);
        AirportEditorFilletOverlay overlay = Assert.IsType<AirportEditorFilletOverlay>(canvas.FilletOverlay);
        AirportEditorFilletCorner corner = overlay.Corners[0];
        canvas.CenterOn(corner.Key.Apex);
        MainWindowHost.Pump();
        SKPoint mark = AirportEditorCornerPick.MarkAt(corner, canvas.Viewport);
        Point at = canvas.TranslatePoint(new Point(mark.X, mark.Y), window)!.Value;
        AirportEditorCornerKey? expected = AirportEditorCornerPick.Nearest(overlay, canvas.Viewport, new Point(mark.X, mark.Y), new Size(4, 4));

        Click(window, at);

        Assert.NotNull(expected);
        return expected;
    }

    private static void EnterFilletMode(AirportEditorWindow window)
    {
        ToggleButton fillet = window.FindControl<ToggleButton>("FilletModeButton")!;
        fillet.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MainWindowHost.Pump();
        Assert.Equal(AirportEditorMode.Fillet, window.ViewModel.Mode);
    }

    private static void Click(Window window, Point at)
    {
        window.MouseMove(at);
        MainWindowHost.Pump();
        window.MouseDown(at, MouseButton.Left);
        MainWindowHost.Pump();
        window.MouseUp(at, MouseButton.Left);
        MainWindowHost.Pump();
    }

    private static AirportEditorCanvas MapCanvasOf(AirportEditorWindow window) => window.FindControl<AirportEditorCanvas>("MapCanvas")!;

    private static AirportEditorWindow NewWindow(Func<AirportEditorValidationTarget, CancellationToken, Task<AirportEditorValidationOutcome>>? work)
    {
        var downloader = new AirportLayoutDownloader();
        var window = new AirportEditorWindow(
            new UserPreferences(),
            _ => new AirportEditorViewModel(new AirportMapSourceLoader(downloader), new OakPrompts(), NoAirportImagery.Instance, null)
            {
                ValidationWork = work,
            },
            onTileArrived => new UsgsImageryTileCache(
                new NoTiles(),
                Path.Combine(Path.GetTempPath(), "yaat-tiles-" + Guid.NewGuid().ToString("N")),
                TimeProvider.System,
                action => Avalonia.Threading.Dispatcher.UIThread.Post(action),
                onTileArrived
            )
        );
        window.Closed += (_, _) => downloader.Dispose();
        window.Width = 1100;
        window.Height = 700;
        return window;
    }

    private static async Task ShowAndOpenOakAsync(AirportEditorWindow window)
    {
        window.Show();
        window.ViewModel.ShowImagery = false;
        MainWindowHost.Pump();
        await window.ViewModel.OpenFilePathAsync(OakPath);
        MainWindowHost.Pump();
        await window.ViewModel.ValidationLoad;
        MainWindowHost.Pump();
        Assert.NotEmpty(window.ViewModel.FilletReport.Corners);
    }

    // USGS answers nothing: imagery is off for these windows.
    private sealed class NoTiles : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    // Every prompt is cancelled: the tests open the map by path.
    private sealed class OakPrompts : IAirportEditorPrompts
    {
        public Task<string?> PickExportFileAsync(string suggestedPath) => Task.FromResult<string?>(null);

        public Task<MapOverwriteChoice> AskOverwriteCommentsAsync(string fileName, MapCommentLines comments) =>
            Task.FromResult(MapOverwriteChoice.Cancel);

        public Task<UnsavedMapChoice> AskUnsavedMapChangesAsync(string mapName, string? openingName) => Task.FromResult(UnsavedMapChoice.Discard);

        public Task<string?> AskAirportIdAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickMapFileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickMapFolderAsync() => Task.FromResult<string?>(null);

        public Task<UnsavedSidecarChoice> AskUnsavedSidecarAsync(string airportName, bool closing) => Task.FromResult(UnsavedSidecarChoice.Discard);
    }
}
