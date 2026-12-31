using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests;
using Yaat.Client.UI.Tests.Views;
using Yaat.Sim;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Render.Tests.Views;

/// <summary>
/// The point menu with its hold flyout open, drawn with real pixels: every text shows and none is cut off, and the three racetrack icons differ. With
/// YAAT_SAVE_RENDERS=1 each case also saves its PNGs under the checkout's .tmp/routed/render-hold for a look.
/// </summary>
public sealed class PointHoldFlyoutRenderTests
{
    private const string SaveRendersVariable = "YAAT_SAVE_RENDERS";
    private const string Callsign = "UAL238";

    [AvaloniaTheory]
    [InlineData("SUNOL", 268, HoldLeg.OneMinute, HoldTurns.Right, 1.0)]
    [InlineData("SUNOL", 268, HoldLeg.OneMinute, HoldTurns.Right, 2.0)]
    [InlineData("OAK106035", 45, HoldLeg.OneAndHalfMinutes, HoldTurns.Left, 1.0)]
    [InlineData("OAK106035", 170, HoldLeg.TenMiles, HoldTurns.Left, 2.0)]
    public void MenuAndFlyout_CutNothingOff_AndTheRoundIconsDiffer(string point, int course, HoldLeg leg, HoldTurns turns, double scale)
    {
        TestVnasData.EnsureInitialized();
        var window = new Window { Width = 1100, Height = 900 };
        window.Show();
        window.SetRenderScaling(scale);
        ContextMenu menu = Menu(point);
        try
        {
            menu.Open(window);
            Settle();
            Button[] buttons = [.. QuickCommandStrip.Buttons(menu.Items.OfType<MenuItem>().Single(QuickCommandStrip.IsStrip))];
            Button hold = buttons.Single(button => MenuIds.PointHoldPattern.Equals(button.Tag));
            QuickCommandStrip.OpenSubmenu(hold);
            Settle();
            MenuFlyout flyout = Assert.IsType<MenuFlyout>(FlyoutBase.GetAttachedFlyout(hold));
            Control popup = Assert.IsType<Control>(flyout.Popup.Child, exactMatch: false);
            PointHoldFlyoutPanel panel = popup.GetVisualDescendants().OfType<PointHoldFlyoutPanel>().Single();
            Fill(panel, course, leg, turns);

            string name = $"{point}-{course}-{scale:0}x";
            using SKBitmap menuPixels = Draw(menu, scale, $"{name}-menu.png");
            using SKBitmap _ = Draw(popup, scale, $"{name}-flyout.png");
            AssertNothingCut(menu);
            AssertNothingCut(popup);
            string[] round = [MenuIds.PointHoldPattern, MenuIds.PointHoldLeft, MenuIds.PointHoldRight];
            string[] icons = [.. round.Select(id => Pixels(menuPixels, menu, buttons.Single(button => id.Equals(button.Tag)), scale))];
            Assert.Equal(round.Length, icons.Distinct().Count());
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    private static ContextMenu Menu(string point)
    {
        var aircraft = new AircraftModel
        {
            Callsign = Callsign,
            AircraftType = "A320",
            FlightRules = "IFR",
            CurrentPhase = "",
            Position = new LatLon(37.56, -121.6),
            Heading = new TrueHeading(262),
            Altitude = 11000,
            IndicatedAirspeed = 280,
            NavigatingTo = "CEDES",
        };
        var click = new MenuClick(Callsign, null, new MenuPoint(new LatLon(37.6, -121.88), null, null, [], null), []);
        return AircraftMenuBuilder.Build(aircraft, click, new RecordingMenuHost("") { PointDescription = point }, _ => []);
    }

    private static void Fill(PointHoldFlyoutPanel panel, int course, HoldLeg leg, HoldTurns turns)
    {
        panel.CourseBox.Text = HoldFlyout.Three(course);
        panel.LegChip(leg).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        panel.TurnsToggle(turns).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle();
    }

    private static void AssertNothingCut(Control root)
    {
        TextBlock[] texts = [.. root.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && (text.Text?.Length > 0))];
        Assert.NotEmpty(texts);
        foreach (TextBlock text in texts)
        {
            Assert.True(text.Foreground is ISolidColorBrush { Color.A: > 0 }, $"\"{text.Text}\" is transparent");
            Rect at = new Rect(text.Bounds.Size).TransformToAABB(text.TransformToVisual(root)!.Value);
            Assert.True(new Rect(root.Bounds.Size).Inflate(0.5).Contains(at), $"\"{text.Text}\" at {at} leaves {root.Bounds.Size}");
            Assert.True(text.TextLayout.Height <= text.Bounds.Height + 0.5, $"\"{text.Text}\" is cut at the bottom");
            Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5, $"\"{text.Text}\" is cut at the side");
            Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed);
        }
    }

    /// <summary>The pixels of <paramref name="button"/> in the menu's picture, as one comparable text.</summary>
    private static string Pixels(SKBitmap picture, Control menu, Button button, double scale)
    {
        Point corner = button.TranslatePoint(default, menu)!.Value;
        (double width, double height) = (button.Bounds.Width * scale, button.Bounds.Height * scale);
        var area = SKRectI.Create((int)(corner.X * scale), (int)(corner.Y * scale), (int)width, (int)height);
        using var cut = new SKBitmap();
        Assert.True(picture.ExtractSubset(cut, area));
        SKColor[] pixels = cut.Pixels;
        Assert.True(pixels.Distinct().Count() > 1, $"{button.Tag} drew nothing");
        return string.Join(' ', pixels);
    }

    private static SKBitmap Draw(Control control, double scale, string png)
    {
        var size = new PixelSize((int)Math.Ceiling(control.Bounds.Width * scale), (int)Math.Ceiling(control.Bounds.Height * scale));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(control);
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        if (Environment.GetEnvironmentVariable(SaveRendersVariable) == "1")
        {
            string dir = Path.Combine(ModuleInit.FindRepoRoot(), ".tmp", "routed", "render-hold");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, png), stream.ToArray());
        }

        return SKBitmap.Decode(stream.ToArray());
    }

    private static void Settle()
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
}
