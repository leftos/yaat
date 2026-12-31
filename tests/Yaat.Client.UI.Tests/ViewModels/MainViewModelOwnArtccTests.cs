using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The person's own ARTCC (the scenario list, the live-session picker, the scenario editor's default) never changes by
/// joining a room; what shows the loaded scenario follows its ARTCC, else the own one.
/// </summary>
public class MainViewModelOwnArtccTests
{
    private static RoomStateDto RoomState(string creatorArtccId, string? scenarioId, string? artccId) =>
        new(
            RoomId: "ROOM-A",
            CreatorInitials: "CX",
            CreatorArtccId: creatorArtccId,
            Members: [],
            ScenarioName: null,
            ScenarioId: scenarioId,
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
            SessionStartUtc: null,
            EramCrrGroups: null,
            ArtccId: artccId
        );

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("scenario-1")]
    public void JoiningAnotherArtccsRoom_LeavesTheOwnArtcc(string? scenarioId)
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.Preferences.SetArtccId("ZHN");

        vm.ApplyRoomState(RoomState("ZOA", scenarioId, "ZOA"));

        Assert.Equal("ZHN", vm.Preferences.ArtccId);
    }

    [AvaloniaFact]
    public async Task TheArtccInEffect_IsTheLoadedScenarios_ElseTheOwnOne()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.Preferences.SetArtccId("ZHN");

        vm.ApplyRoomState(RoomState("ZOA", scenarioId: null, artccId: "ZOA"));
        Assert.Equal("ZHN", vm.ActiveArtccId);

        Task aliasesBefore = vm.CrcAliasLoad;
        vm.ApplyRoomState(RoomState("ZOA", "scenario-1", "ZOA"));
        Assert.Equal("ZOA", vm.ActiveArtccId);
        Assert.NotSame(aliasesBefore, vm.CrcAliasLoad);
        await vm.CrcAliasLoad;

        vm.ClearRoomState();
        Assert.Equal("ZHN", vm.ActiveArtccId);
        Assert.Equal("ZHN", vm.Preferences.ArtccId);
    }

    [AvaloniaFact]
    public void AScenarioThatNamesNoArtcc_LeavesTheOwnOneInEffect()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.Preferences.SetArtccId("ZHN");

        vm.ApplyRoomState(RoomState("", "scenario-1", artccId: null));

        Assert.Equal("ZHN", vm.ActiveArtccId);
    }

    [AvaloniaFact]
    public void ARecording_PutsItsArtccInEffect_AndUnloadingItEndsThat()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.Preferences.SetArtccId("ZHN");

        vm.ApplyRecordingResult(new RewindResultDto(true, null, [], [], null) { ScenarioId = "recorded-1", ArtccId = "ZOA" });
        Assert.Equal("ZOA", vm.ActiveArtccId);

        vm.ApplyUnloadResult(new UnloadScenarioResultDto(false, 0, null, ArtccId: "ZOA"));
        Assert.Equal("ZHN", vm.ActiveArtccId);
        Assert.Equal("ZHN", vm.Preferences.ArtccId);
    }
}
