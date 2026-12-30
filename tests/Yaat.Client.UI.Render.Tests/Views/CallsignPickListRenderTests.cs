using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim;

namespace Yaat.Client.UI.Render.Tests.Views;

/// <summary>
/// The command line's callsign pick list drawn with real pixels: each column starts at the same place in every row and nothing
/// is cut off. With YAAT_SAVE_RENDERS=1 each case also saves its PNG under the checkout's .tmp/routed/render-pick for a look.
/// </summary>
public sealed class CallsignPickListRenderTests
{
    private const string SaveRendersVariable = "YAAT_SAVE_RENDERS";

    [AvaloniaTheory]
    [InlineData(2)]
    [InlineData(5)]
    public async Task Rows_AlignTheirColumns_AndCutNothingOff(int matches)
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        vm.IsConnected = true;
        vm.ActiveRoomId = "room-1";
        foreach (AircraftModel aircraft in Aircraft().Take(matches))
        {
            vm.Aircraft.Add(aircraft);
        }

        var view = new CommandInputView { DataContext = vm };
        var window = new Window
        {
            Width = 760,
            Height = 320,
            Content = new Border { Padding = new Thickness(8, 260, 8, 0), Child = view },
        };
        window.Show();
        try
        {
            Settle();
            view.FindControl<TextBox>("CommandInput")!.Focus();
            window.KeyTextInput("1225 fh 270");
            Settle();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Settle();

            Save(window, $"pick-{matches}.png");
            AssertRows(view.FindControl<ListBox>("SuggestionList")!, matches);
        }
        finally
        {
            window.Close();
        }
    }

    private static AircraftModel[] Aircraft() =>
        [
            Airborne("ASA1225", "B739", "KSEA", "KSFO", 8000, 130),
            Airborne("SWA1225", "B738", "KLAS", "KOAK", 6000, 310),
            Airborne("UAL1225", "A320", "KDEN", "KSFO", 19000, 250),
            new()
            {
                Callsign = "FFT1225",
                FiledAircraftType = "A20N",
                Departure = "KOAK",
                Destination = "KDEN",
                IsOnGround = true,
                SmartStatus = "At parking 9",
            },
            Airborne("N1225X", "C172", "KOAK", "KLVK", 1500, 280),
        ];

    private static AircraftModel Airborne(string callsign, string type, string departure, string destination, double altitude, double heading) =>
        new()
        {
            Callsign = callsign,
            FiledAircraftType = type,
            Departure = departure,
            Destination = destination,
            Altitude = altitude,
            Heading = new TrueHeading(heading),
        };

    private static void AssertRows(ListBox list, int matches)
    {
        TextBlock[][] rows =
        [
            .. Enumerable
                .Range(0, matches)
                .Select(i => list.ContainerFromIndex(i)!.GetVisualDescendants().OfType<TextBlock>().OrderBy(Grid.GetColumn).ToArray()),
        ];

        for (int column = 0; column < 4; column++)
        {
            Assert.Single(rows.Select(r => r[column].TranslatePoint(default, list)!.Value.X).Distinct());
        }

        foreach (TextBlock cell in rows.SelectMany(r => r).Where(c => c.IsVisible))
        {
            Assert.DoesNotContain(cell.TextLayout.TextLines, l => l.HasCollapsed);
            Assert.True(cell.TranslatePoint(new Point(cell.Bounds.Width, 0), list)!.Value.X <= list.Bounds.Width, $"\"{cell.Text}\" is cut off");
        }

        Assert.Equal([true, .. Enumerable.Repeat(false, matches - 1)], rows.Select(r => r[4].IsVisible));
    }

    private static void Settle()
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void Save(Window window, string png)
    {
        if (Environment.GetEnvironmentVariable(SaveRendersVariable) != "1")
        {
            return;
        }

        string dir = Path.Combine(ModuleInit.FindRepoRoot(), ".tmp", "routed", "render-pick");
        Directory.CreateDirectory(dir);
        var size = new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height);
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(dir, png), PngBitmapEncoderOptions.Default);
    }
}
