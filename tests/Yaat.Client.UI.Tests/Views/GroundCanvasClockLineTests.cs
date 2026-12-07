using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The clock line the ground canvas reads for each frame: the real-world UTC time (MainViewModel.WallClock), then the sim clock
/// while a scenario is loaded; a paused sim holds the sim clock while the UTC time runs on.
/// </summary>
public class GroundCanvasClockLineTests
{
    private static readonly DateTimeOffset Wall = new(2026, 11, 16, 15, 23, 41, TimeSpan.Zero);

    [AvaloniaFact]
    public void WithoutAScenario_ShowsTheZuluTimeAlone() =>
        RunWithWallClock(_ =>
        {
            var canvas = new GroundCanvas { HasScenario = false, SimElapsedSeconds = 2537 };

            Assert.Equal("1523/41", canvas.CurrentClockLine());
        });

    [AvaloniaFact]
    public void WithAPausedScenario_TheZuluTimeAdvances_TheSimClockHolds() =>
        RunWithWallClock(clock =>
        {
            var canvas = new GroundCanvas { HasScenario = true, SimElapsedSeconds = 2537 };
            Assert.Equal("1523/41  +00:42:17", canvas.CurrentClockLine());

            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal("1523/46  +00:42:17", canvas.CurrentClockLine());
        });

    [AvaloniaFact]
    public void InAGroundView_APausedRoomsSimClockReachesTheCanvas() =>
        RunWithWallClock(clock =>
        {
            var main = new MainViewModel(new FakeFilePickerService());
            var view = new GroundView { DataContext = main.Ground };
            var window = new Window
            {
                Width = 800,
                Height = 600,
                DataContext = main,
                Content = view,
            };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                GroundCanvas canvas = view.FindControl<GroundCanvas>("Canvas") ?? throw new InvalidOperationException("no ground canvas");
                Assert.Equal("1523/41", canvas.CurrentClockLine());

                main.ApplyRoomState(PausedRoom(elapsedSeconds: 2537));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("1523/41  +00:42:17", canvas.CurrentClockLine());

                clock.Advance(TimeSpan.FromSeconds(5));
                Assert.Equal("1523/46  +00:42:17", canvas.CurrentClockLine());
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    private static RoomStateDto PausedRoom(double elapsedSeconds) =>
        new(
            RoomId: "ROOM-A",
            CreatorInitials: "CX",
            CreatorArtccId: "ZOA",
            Members: [],
            ScenarioName: "OAK Ground",
            ScenarioId: "scenario-1",
            IsPaused: true,
            SimRate: 1.0,
            PrimaryAirportId: null,
            AllAircraft: [],
            AircraftGenerators: [],
            VfrArrivalGenerators: [],
            OverflightGenerators: [],
            Positions: [],
            ActiveRunways: [],
            ToweredAirports: [],
            SessionStartUtc: new DateTime(2026, 11, 16, 14, 0, 0, DateTimeKind.Utc),
            EramCrrGroups: null,
            ElapsedSeconds: elapsedSeconds
        );

    private static void RunWithWallClock(Action<FakeTimeProvider> body)
    {
        TimeProvider saved = MainViewModel.WallClock;
        var clock = new FakeTimeProvider(Wall);
        MainViewModel.WallClock = clock;
        try
        {
            body(clock);
        }
        finally
        {
            MainViewModel.WallClock = saved;
        }
    }
}
