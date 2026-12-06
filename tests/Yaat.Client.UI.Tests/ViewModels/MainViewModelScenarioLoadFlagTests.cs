using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Another member's scenario load as this client sees it: the room's load flag stays up until the server lowers it with
/// <c>RoomLoadingChanged(null)</c>, and the loaded session's auto cleared-to-land setting wins over this client's preference.
/// </summary>
public class MainViewModelScenarioLoadFlagTests
{
    private static async Task<MainViewModel> MentorInRoomAsync()
    {
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            IsConnected = true,
            ActiveRoomId = "room-1",
            IsNonMentor = false,
            ActiveScenarioId = "scenario-1",
        };
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        return vm;
    }

    private static ScenarioLoadedDto Loaded(List<AircraftDto> aircraft, bool autoClearedToLand) =>
        new(
            "scenario-1",
            "OAK Ground",
            "OAK",
            true,
            1,
            aircraft,
            [],
            [],
            SessionStartUtc: null,
            StudentPositionType: "TWR",
            AutoClearedToLand: autoClearedToLand
        );

    /// <summary>
    /// The broadcast <c>ScenarioLoaded</c> arrives while the server still holds the load flag; the flag, and the commands
    /// it disables, clear only when <c>RoomLoadingChanged(null)</c> does.
    /// </summary>
    [AvaloniaFact]
    public async Task BroadcastLoad_FlagStaysUp_UntilRoomLoadingChangedNull()
    {
        MainViewModel vm = await MentorInRoomAsync();
        vm.OnRoomLoadingChanged("AB");
        vm.OnScenarioLoaded(Loaded([], autoClearedToLand: false));
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsRoomLoading);
        Assert.False(vm.RestartScenarioCommand.CanExecute(null));

        vm.OnRoomLoadingChanged(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsRoomLoading);
        Assert.True(vm.RestartScenarioCommand.CanExecute(null));
    }

    /// <summary>The loaded session's auto cleared-to-land setting, not this client's preference, marks every aircraft.</summary>
    [AvaloniaFact]
    public void BroadcastLoad_SessionAutoClearedToLandOn_PreferenceOff_EveryAircraftCleared()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        UserPreferences prefs = vm.Preferences;
        prefs.SetSimulationShortcuts(
            autoClearedToLandGnd: false,
            autoClearedToLandTwr: false,
            autoClearedToLandApp: false,
            autoClearedToLandCtr: false,
            autoCrossRunwayMode: prefs.AutoCrossRunwayMode,
            autoPullUpToParallel: prefs.AutoPullUpToParallel,
            autoGoAroundOnOccupiedRunway: prefs.AutoGoAroundOnOccupiedRunway,
            autoRejectTakeoffOnOccupiedRunway: prefs.AutoRejectTakeoffOnOccupiedRunway,
            autoArrivalSpacingOnOccupiedRunwayGnd: prefs.AutoArrivalSpacingOnOccupiedRunwayGnd,
            autoArrivalSpacingOnOccupiedRunwayTwr: prefs.AutoArrivalSpacingOnOccupiedRunwayTwr
        );

        vm.OnScenarioLoaded(Loaded([MakeAircraft("SWA101"), MakeAircraft("UAL202")], autoClearedToLand: true));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, vm.Aircraft.Count);
        Assert.All(vm.Aircraft, aircraft => Assert.True(aircraft.IsAutoClearedToLand));
    }

    private static AircraftDto MakeAircraft(string callsign) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Latitude = 37.62,
            Longitude = -122.22,
            Heading = 90,
            Altitude = 0,
            GroundSpeed = 0,
            BeaconCode = 1200,
            TransponderMode = "Standby",
            IsIdenting = false,
            VerticalSpeed = 0,
            AssignedHeading = null,
            AssignedAltitude = null,
            AssignedSpeed = null,
            Departure = "OAK",
            Destination = "LAX",
            Route = "",
            FlightRules = "IFR",
            Status = "Active",
        };
}
