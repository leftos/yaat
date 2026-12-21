using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.VStrips;
using Yaat.Sim.Simulation.Strips;
using StripKind = Yaat.Client.Services.StripItemType;

namespace Yaat.Client.UI.Render.Tests.Views;

/// <summary>
/// The strip ink layer's pixels: a decoded red stroke over a layer the size of a strip leaves the rest of the strip
/// clear, and the same stroke over a <see cref="FlightStripControl"/> draws from its view model's Annotations, which
/// proves the layer is hosted in the strip.
/// </summary>
public sealed class StripInkLayerRenderTests
{
    private const double StripWidth = 535;
    private const double StripHeight = 74;
    private const int StrokeFromX = 50;
    private const int StrokeToX = 300;
    private const int StrokeY = 37;
    private const int LiveStrokeY = 12;

    [AvaloniaFact]
    public void TheLayer_DrawsTheRedStroke_AndLeavesTheRestOfTheStripClear()
    {
        var layer = new StripInkLayer { Ink = RedInk() };

        Render(
            layer,
            StripWidth,
            StripHeight,
            (_, bitmap) =>
            {
                AssertRed(Pixel(bitmap, 175, StrokeY), "the stroke's middle");
                AssertNotRed(Pixel(bitmap, 175, 10), "above the stroke");
                AssertNotRed(Pixel(bitmap, 450, StrokeY), "past the stroke's end");
            }
        );
    }

    // A stroke awaiting its echo stays drawn while the next one is written: the layer draws its sent strokes as well as
    // the live one.
    [AvaloniaFact]
    public void ASentStroke_StaysDrawnWhileTheNextStrokeIsLive()
    {
        var layer = new StripInkLayer { LiveStroke = RedStrokeAt(LiveStrokeY) };
        layer.AddSentStroke(RedStroke());

        Render(
            layer,
            StripWidth,
            StripHeight,
            (_, bitmap) =>
            {
                AssertRed(Pixel(bitmap, 175, StrokeY), "the sent stroke's middle");
                AssertRed(Pixel(bitmap, 175, LiveStrokeY), "the live stroke's middle");
            }
        );
    }

    [AvaloniaFact]
    public void AFlightStripControl_DrawsTheStrokeItsAnnotationsHold()
    {
        var item = new StripItemViewModel(
            new StripItemDto("S1", "UAL100", false, StripKind.DepartureStrip, false, new string[21]) with
            {
                Annotations = EncodedRedStroke(),
            }
        );
        var strip = new FlightStripControl { DataContext = item };

        // The window is wider than the strip, as a rack is: the ink must still land on the strip's columns.
        Render(
            strip,
            560,
            90,
            (window, bitmap) =>
            {
                StripInkLayer layer = window.GetVisualDescendants().OfType<StripInkLayer>().Single();
                Point origin = AssertOnTheStripGrid(layer, strip.FindControl<Grid>("FullStripGrid")!, window, compareY: true);
                AssertRed(Pixel(bitmap, (int)origin.X + 175, (int)origin.Y + StrokeY), "the hosted layer's stroke");
            }
        );
    }

    [AvaloniaFact]
    public void ARightHalfStrip_DrawsTheStoredHalfStripStrokeInItsCreamColumn()
    {
        var item = new StripItemViewModel(
            new StripItemDto("H1", null, false, StripKind.HalfStripRight, false, new string[6]) with
            {
                Annotations = EncodedHalfStroke(),
            }
        );
        var strip = new FlightStripControl { DataContext = item };

        // The window is wider than the strip, as a rack is: the ink must still land on the strip's columns.
        Render(
            strip,
            560,
            90,
            (window, bitmap) =>
            {
                StripInkLayer layer = window.GetVisualDescendants().OfType<StripInkLayer>().Single();
                Assert.True(layer.HalfStripRight);
                Point origin = AssertOnTheStripGrid(layer, strip.FindControl<Grid>("HalfStripGrid")!, window, compareY: false);
                // Stored x 50 to 250 strip px draws at 50 * 535 / 540 = 49.5 control px plus the 267.5 offset.
                AssertRed(Pixel(bitmap, (int)origin.X + 400, (int)origin.Y + StrokeY), "the right half's stroke, in the cream column");
                AssertNotRed(Pixel(bitmap, (int)origin.X + 15, (int)origin.Y + StrokeY), "the grey left column");
            }
        );
    }

    // The layer takes the strip grid's own box, not the host's: the same 535 x 74 size and origin, so ink lands on the
    // strip's columns however wide the rack is.
    private static Point AssertOnTheStripGrid(StripInkLayer layer, Control grid, Window window, bool compareY)
    {
        Assert.Equal(535, layer.Bounds.Width);
        Assert.Equal(74, layer.Bounds.Height);
        Point layerOrigin = layer.TranslatePoint(default, window) ?? throw new InvalidOperationException("The ink layer is not in the window.");
        Point gridOrigin = grid.TranslatePoint(default, window) ?? throw new InvalidOperationException("The strip grid is not in the window.");
        Assert.Equal(gridOrigin.X, layerOrigin.X);
        if (compareY)
        {
            Assert.Equal(gridOrigin.Y, layerOrigin.Y);
        }

        return layerOrigin;
    }

    private static void Render(Control content, double width, double height, Action<Window, RenderTargetBitmap> check)
    {
        var window = new Window
        {
            Content = content,
            Width = width,
            Height = height,
        };
        window.Show();
        try
        {
            Settle();
            Assert.Equal(width, window.ClientSize.Width);
            var size = new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height);
            using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
            bitmap.Render(window);
            check(window, bitmap);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    // The layer draws the palette's red (#D90000) as rgb(217, 0, 0); antialiasing can only lighten it.
    private static void AssertRed((byte Red, byte Green, byte Blue) pixel, string where) =>
        Assert.True(
            (pixel.Red >= 150) && (pixel.Green <= 120) && (pixel.Blue <= 120),
            $"{where} reads rgb({pixel.Red}, {pixel.Green}, {pixel.Blue}), not the red ink"
        );

    private static void AssertNotRed((byte Red, byte Green, byte Blue) pixel, string where) =>
        Assert.False(
            (pixel.Red >= 150) && (pixel.Green <= 120) && (pixel.Blue <= 120),
            $"{where} reads rgb({pixel.Red}, {pixel.Green}, {pixel.Blue}), which is the red ink"
        );

    private static (byte Red, byte Green, byte Blue) Pixel(RenderTargetBitmap source, int x, int y)
    {
        using var copy = new WriteableBitmap(source.PixelSize, source.Dpi, PixelFormats.Bgra8888, AlphaFormat.Unpremul);
        using (ILockedFramebuffer target = copy.Lock())
        {
            source.CopyPixels(target);
        }

        using ILockedFramebuffer frame = copy.Lock();
        int value = Marshal.ReadInt32(frame.Address + (y * frame.RowBytes) + (x * 4));
        return ((byte)((value >> 16) & 0xFF), (byte)((value >> 8) & 0xFF), (byte)(value & 0xFF));
    }

    // The stroke a control-space line from (50, 37) to (300, 37) stores: red, a constant 2 px, on the codec's 1/8 grid.
    private static StripInk RedInk() => new([RedStroke()]);

    private static byte[] EncodedRedStroke() => StripInkCodec.Encode(RedInk());

    private static StripInkStroke RedStroke() => RedStrokeAt(StrokeY);

    // The same red line at control-space height controlY.
    private static StripInkStroke RedStrokeAt(int controlY)
    {
        int fromX = RoundToGrid(StrokeFromX * (540.0 / 535));
        int toX = RoundToGrid(StrokeToX * (540.0 / 535));
        int y = RoundToGrid(controlY * (66.0 / 74));
        return new StripInkStroke(1, 20, false, [new StripInkPoint(fromX, y), new StripInkPoint(toX, y)], []);
    }

    // A stroke in the half strip's own 270 x 66 space, from 50 to 250 strip px: drawn 267.5 control px further right.
    private static byte[] EncodedHalfStroke()
    {
        int y = RoundToGrid(StrokeY * (66.0 / 74));
        return StripInkCodec.Encode(
            new StripInk([new StripInkStroke(1, 20, false, [new StripInkPoint(50 * 8, y), new StripInkPoint(250 * 8, y)], [])])
        );
    }

    private static int RoundToGrid(double stripPixels) => (int)Math.Round(stripPixels * 8, MidpointRounding.AwayFromZero);
}
