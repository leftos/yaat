using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SkiaSharp;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Services.Imagery;
using Yaat.Client.UI.Tests;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Render.Tests.Views;

/// <summary>
/// The Airport Editor's ground graph overlay drawn with real pixels over the committed KOAK map: with Graph on and one
/// stand cut off the taxiways the frame holds the layout and rings the stand; with Graph off there is no overlay; after a
/// parse failure the overlay draws no graph. With YAAT_SAVE_RENDERS=1 each test saves its PNG under the checkout's
/// .tmp/render-3216 for a look.
/// </summary>
public sealed class AirportEditorGraphOverlayRenderTests
{
    private const string SaveRendersVariable = "YAAT_SAVE_RENDERS";

    // How far a pixel may be from a colour in each channel and still count: tight, so the runways' light blue is not the
    // overlay's cyan.
    private const int ColourTolerance = 8;

    private static readonly string OakPath = Path.Combine(ModuleInit.FindRepoRoot(), "tests", "Yaat.Sim.Tests", "TestData", "oak.geojson");

    [AvaloniaFact]
    public async Task GraphOn_WithAStandCutOff_DrawsTheGraph_AndTheOverlayHoldsTheStand()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorViewModel viewModel = window.ViewModel;
            viewModel.ShowGraph = true;
            int stand = viewModel.Document!.Features.Select((f, i) => (f, i)).First(x => x.f.FeatureType == "parking").i;
            MapPosition cutOff = JustOutside(viewModel.Document);

            viewModel.MoveFeature(stand, cutOff);
            await viewModel.ValidationLoad;
            AirportEditorCanvas canvas = Settle(window);
            canvas.FitToFeatures();
            Settle(window);

            AirportEditorGraphOverlay overlay = Assert.IsType<AirportEditorGraphOverlay>(canvas.SnapshotForTesting()!.GraphOverlay);
            Assert.NotNull(overlay.Layout);
            Assert.Contains(
                overlay.DisconnectedStands,
                node =>
                    (node.Type == GroundNodeType.Parking)
                    && (Math.Abs(node.Position.Lat - cutOff.Lat) < 1e-6)
                    && (Math.Abs(node.Position.Lon - cutOff.Lon) < 1e-6)
            );
            Assert.Contains(overlay.Markers, marker => marker.IsError);
            using SKBitmap frame = canvas.RenderForTesting();
            Save(frame, "graph-on.png");
            int edgePixels = CountNear(frame, AirportEditorRenderer.GraphEdgeColour);
            Assert.True(edgePixels >= 200, $"{edgePixels} graph-edge pixels drawn");
            // The legend draws a ring and a triangle in the same paints, so each is counted only around the cut-off stand: the
            // ring within 10 px of it, the error triangle in the band 9-20 px above it (clear of the orphan ring's red).
            (float standX, float standY) = canvas.Viewport.LatLonToScreen(cutOff.Lat, cutOff.Lon);
            var ringBox = SKRectI.Create((int)standX - 10, (int)standY - 10, 21, 21);
            int ringPixels = CountNear(frame, AirportEditorRenderer.DisconnectedStandColour, ringBox);
            Assert.True(ringPixels >= 10, $"{ringPixels} ring-colour pixels around the cut-off stand at ({standX}, {standY})");
            var markerBox = SKRectI.Create((int)standX - 8, (int)standY - 20, 17, 12);
            int markerPixels = CountNear(frame, AirportEditorRenderer.GraphErrorColour, markerBox);
            Assert.True(markerPixels >= 10, $"{markerPixels} error-colour pixels above the cut-off stand at ({standX}, {standY})");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GraphOff_TheFrameHasNoOverlay()
    {
        AirportEditorWindow window = NewWindow(work: null);
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorCanvas canvas = Settle(window);

            Assert.False(window.ViewModel.ShowGraph);
            Assert.Null(canvas.SnapshotForTesting()!.GraphOverlay);
            using SKBitmap frame = canvas.RenderForTesting();
            Save(frame, "graph-off.png");
            int edgePixels = CountNear(frame, AirportEditorRenderer.GraphEdgeColour);
            Assert.True(edgePixels < 20, $"{edgePixels} graph-edge pixels drawn with Graph off");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AfterAParseFailure_TheOverlayDrawsNoGraph()
    {
        var failure = new AirportMapValidationResult(null, [new AirportMapIssue("parse-failure", "the airport map could not be parsed: boom", null)]);
        AirportEditorWindow window = NewWindow((_, _) => Task.FromResult(new AirportEditorValidationOutcome(failure, null)));
        try
        {
            await ShowAndOpenOakAsync(window);
            window.ViewModel.ShowGraph = true;
            AirportEditorCanvas canvas = Settle(window);

            AirportEditorGraphOverlay overlay = Assert.IsType<AirportEditorGraphOverlay>(canvas.SnapshotForTesting()!.GraphOverlay);
            Assert.Null(overlay.Layout);
            Assert.Empty(overlay.Markers);
            Assert.Empty(overlay.DisconnectedStands);
            Assert.True(window.ViewModel.ParseFailed);
            using SKBitmap frame = canvas.RenderForTesting();
            Save(frame, "parse-failed.png");
            int edgePixels = CountNear(frame, AirportEditorRenderer.GraphEdgeColour);
            Assert.True(edgePixels < 20, $"{edgePixels} graph-edge pixels drawn after a parse failure");
        }
        finally
        {
            window.Close();
        }
    }

    // A place just past the map's south-east corner: on screen once the view is fitted (clear of the legend, top-right),
    // and clear of every taxiway.
    private static MapPosition JustOutside(AirportMapDocument document)
    {
        MapPosition[] all = [.. document.Features.SelectMany(f => f.Coordinates)];
        return new MapPosition(all.Max(p => p.Lon) + 0.003, all.Min(p => p.Lat) - 0.003);
    }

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
                action => Dispatcher.UIThread.Post(action),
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
        Settle(window);
        await window.ViewModel.OpenFilePathAsync(OakPath);
        Settle(window);
    }

    private static AirportEditorCanvas Settle(AirportEditorWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return window.FindControl<AirportEditorCanvas>("MapCanvas")!;
    }

    private static int CountNear(SKBitmap frame, SKColor colour) => CountNear(frame, colour, SKRectI.Create(0, 0, frame.Width, frame.Height));

    // The pixels near a colour inside a box, clipped to the frame.
    private static int CountNear(SKBitmap frame, SKColor colour, SKRectI box)
    {
        int count = 0;
        for (int y = Math.Max(0, box.Top); y < Math.Min(frame.Height, box.Bottom); y++)
        {
            for (int x = Math.Max(0, box.Left); x < Math.Min(frame.Width, box.Right); x++)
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

    private static void Save(SKBitmap frame, string png)
    {
        if (Environment.GetEnvironmentVariable(SaveRendersVariable) != "1")
        {
            return;
        }

        string dir = Path.Combine(ModuleInit.FindRepoRoot(), ".tmp", "render-3216");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, png);
        using SKData data = frame.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        Assert.True(File.Exists(path));
    }

    // USGS answers nothing: imagery is off for these frames.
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
