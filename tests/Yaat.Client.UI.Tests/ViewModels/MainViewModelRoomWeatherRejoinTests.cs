using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Views;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Weather is room-local: leaving a room drops the client's copy of the room's weather, and joining or rejoining shows the
/// room's weather on the Scope narrowed to the student position's airports, exactly as a first load does, whichever of the
/// join's two messages (the server's WeatherChanged push and the JoinRoom result) the UI thread runs first.
/// </summary>
public class MainViewModelRoomWeatherRejoinTests
{
    private const string SfoMetar = "METAR KSFO 230236Z 29012KT 10SM FEW008 16/12 A2998";
    private const string AunMetar = "METAR KAUN 230235Z AUTO 00000KT 10SM CLR 17/08 A3002";

    // The room's live weather as the server echoes it to every member and to a joiner: its METARs and the load's own JSON.
    private static readonly WeatherChangedDto RoomWeather = new(
        "Live Weather",
        null,
        null,
        [SfoMetar, AunMetar],
        "{\"name\":\"Live Weather\"}",
        null,
        null
    );

    private static readonly ActivePositionDto Nct = new(
        Callsign: "NCT_A_APP",
        Name: "Area A",
        RadioName: null,
        Frequency: "135.100",
        FacilityId: "NCT",
        FacilityName: "NorCal TRACON",
        PositionType: "Tracon",
        HandoffCode: "1A"
    );

    // A room running a scenario whose student position's STARS area has SFO under it.
    private static RoomStateDto Room() =>
        new(
            RoomId: "room-1",
            CreatorInitials: "AB",
            CreatorArtccId: "ZOA",
            Members: [],
            ScenarioName: "SFO Arrivals",
            ScenarioId: "scenario-1",
            IsPaused: true,
            SimRate: 1.0,
            PrimaryAirportId: "SFO",
            AllAircraft: [],
            AircraftGenerators: [],
            VfrArrivalGenerators: [],
            OverflightGenerators: [],
            Positions: [],
            ActiveRunways: [],
            ToweredAirports: [],
            ArtccId: "ZOA",
            SessionStartUtc: null,
            EramCrrGroups: null,
            PositionDisplayConfig: new PositionDisplayConfigDto([], [], ["SFO"], "1A", Nct, 3)
        );

    [AvaloniaFact]
    public void FirstLoad_InTheRoom_NarrowsTheScopeWeatherToThePosition()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            main.ApplyRoomState(Room());
            main.ApplyWeatherChanged(RoomWeather);
            Settle(window);

            Assert.StartsWith("SFO ", Assert.Single(view.Canvas.Weather!.Lines), StringComparison.Ordinal);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void Rejoin_WeatherPushRunFirst_NarrowsTheScopeWeatherToThePosition()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            main.ApplyRoomState(Room());
            main.ApplyWeatherChanged(RoomWeather);
            main.ClearRoomState();

            // The server pushes WeatherChanged to the joiner before JoinRoom returns; the push's dispatcher post runs first.
            main.ApplyWeatherChanged(RoomWeather);
            main.ApplyRoomState(Room());
            Settle(window);

            Assert.Equal(["SFO"], main.ScopeMaps.WeatherAirports);
            Assert.StartsWith("SFO ", Assert.Single(view.Canvas.Weather!.Lines), StringComparison.Ordinal);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void Rejoin_RoomStateRunFirst_NarrowsTheScopeWeatherToThePosition()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            main.ApplyRoomState(Room());
            main.ApplyWeatherChanged(RoomWeather);
            main.ClearRoomState();

            main.ApplyRoomState(Room());
            main.ApplyWeatherChanged(RoomWeather);
            Settle(window);

            Assert.StartsWith("SFO ", Assert.Single(view.Canvas.Weather!.Lines), StringComparison.Ordinal);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void FreshJoin_WeatherPushRunFirst_NarrowsTheScopeWeatherToThePosition()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        try
        {
            main.ApplyWeatherChanged(RoomWeather);
            main.ApplyRoomState(Room());
            Settle(window);

            Assert.StartsWith("SFO ", Assert.Single(view.Canvas.Weather!.Lines), StringComparison.Ordinal);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void ScenarioBootstrap_WithWeatherAlreadyLoaded_TellsTheScopeToRedrawItsWeather()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        main.ApplyWeatherChanged(RoomWeather);
        var changed = new List<string?>();
        scope.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        main.ApplyRoomState(Room());

        Assert.Contains(nameof(ScopeViewModel.WeatherLines), changed);
    }

    [AvaloniaFact]
    public void LeaveRoom_DropsTheRoomsWeather()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        main.ApplyRoomState(Room());
        main.ApplyWeatherChanged(RoomWeather);
        Assert.True(main.HasActiveWeather);

        main.ClearRoomState();

        Assert.Equal(
            (false, (string?)null, (string?)null, 0, false, 0),
            (
                main.HasActiveWeather,
                main.ActiveWeatherName,
                main.WindsAloftLine,
                main.Metars.Count,
                main.GroundWeatherFor("SFO") is not null,
                scope.WeatherLines.Count
            )
        );
    }

    private static (MainViewModel Main, ScopeView View, Window Window) ShowScope()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        ScopeMapToolsCommandTests.LoadSource(main);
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
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return (main, view, window);
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void Close(Window window)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
