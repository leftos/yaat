using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Render.Tests.Views;

/// <summary>
/// The terminal's pixels with an AI controller's commands in it: what it says is drawn in blue and why in the subtle text color,
/// apart from the pilots' green. The picture goes to <c>.tmp/terminal-ai-lines.png</c> to be looked at.
/// </summary>
public sealed class TerminalAiLinesRenderTests
{
    private const int Width = 916;
    private const int Height = 260;

    /// <summary>Where the log starts, below the header's chips, which have colors of their own.</summary>
    private const int LogTop = 40;

    [AvaloniaFact]
    public async Task TheControllersWordsAndReasons_AreDrawnInTheirColors()
    {
        var vm = new MainViewModel(new FakeFilePickerService()) { TerminalFontSize = 14 };
        await vm.CrcAliasLoad.WaitAsync(TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        vm.TerminalEntries.Clear();
        var window = new Window
        {
            Content = new TerminalPanelView(),
            DataContext = vm,
            Width = Width,
            Height = Height,
        };
        window.Show();
        try
        {
            foreach (TerminalBroadcastDto line in MockLines())
            {
                vm.OnTerminalEntry(line);
            }

            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            using var bitmap = new RenderTargetBitmap(new PixelSize(Width, Height), new Vector(96, 96));
            bitmap.Render(window);
            string folder = Path.Combine(RepoRoot(), ".tmp");
            Directory.CreateDirectory(folder);
            bitmap.Save(Path.Combine(folder, "terminal-ai-lines.png"), PngBitmapEncoderOptions.Default);

            Assert.True(Shows(bitmap, 0x60A5FA), "the controller's words are not in blue");
            Assert.True(Shows(bitmap, 0x9DA3AD), "the reasons are not in the subtle text color");
            Assert.True(Shows(bitmap, 0x32CD32), "the pilots' lines are not in green");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The first ten lines of the chosen mock (docs/plans/canvases/yaat-4481-ai-reasons).</summary>
    private static TerminalBroadcastDto[] MockLines() =>
        [
            Line("10:31:02", "", "SayPilot", "SWA919", "Oakland ground, at gate 29, with information A, request pushback."),
            Line("10:31:09", "AI", "Command", "SWA919", "PUSH TE"),
            Line("10:31:09", "AI", "ControllerSay", "SWA919", "Southwest 919, Oakland Ground, pushback at pilot's discretion, call for taxi"),
            Line("10:31:09", "AI", "Why", "SWA919", "way out clear, onto TE"),
            Line("10:31:31", "", "SayPilot", "SWA2436", "Oakland ground, at gate 27, with information A, request pushback."),
            Line("10:31:38", "AI", "Command", "SWA2436", "STBY company B738 pushing off gate 29"),
            Line("10:31:38", "AI", "ControllerSay", "SWA2436", "Southwest 2436, Oakland Ground, stand by, company 737 pushing off gate 29"),
            Line("10:31:38", "AI", "Why", "SWA2436", "SWA919 is pushing in the same ramp area"),
            Line("10:32:10", "AB", "Command", "HAL47", "SQ 4271"),
            Line("10:34:12", "", "SayPilot", "SWA919", "Oakland ground, pushed back from gate 29, with information A, ready to taxi."),
        ];

    private static TerminalBroadcastDto Line(string at, string initials, string kind, string callsign, string message)
    {
        var local = new DateOnly(2026, 3, 21).ToDateTime(
            TimeOnly.ParseExact(at, "HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeKind.Local
        );
        return new(initials, kind, callsign, message, local.ToUniversalTime(), 1, PilotKind: null, Voiced: false, Frequency: null);
    }

    private static string RepoRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while ((folder is not null) && !File.Exists(Path.Combine(folder.FullName, "yaat.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("yaat.slnx is in no folder above the test's own.");
    }

    /// <summary>Whether some pixel is within a few steps of the color; antialiasing leaves few glyph pixels at exactly it.</summary>
    private static bool Shows(RenderTargetBitmap source, int color)
    {
        using var copy = new WriteableBitmap(source.PixelSize, source.Dpi, PixelFormats.Bgra8888, AlphaFormat.Unpremul);
        using (ILockedFramebuffer target = copy.Lock())
        {
            source.CopyPixels(target);
        }

        using ILockedFramebuffer frame = copy.Lock();
        for (int y = LogTop; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                if (IsNear(Marshal.ReadInt32(frame.Address + (y * frame.RowBytes) + (x * 4)), color))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsNear(int pixel, int color)
    {
        int furthest = 0;
        for (int shift = 0; shift <= 16; shift += 8)
        {
            furthest = Math.Max(furthest, Math.Abs(((pixel >> shift) & 0xFF) - ((color >> shift) & 0xFF)));
        }

        return furthest <= 16;
    }
}
