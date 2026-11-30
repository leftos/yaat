using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The Scope keeps its view per student position: a scenario load restores the student position's saved state, else the
/// facility's last state, else the map source's seed at the primary airport; the outgoing view is saved under the student
/// position it showed. A scenario's old per-scenario state is adopted by its student position when that has none, then
/// deleted. A scenario or recording with no student position keeps its view under its own scenario id, as before the
/// view moved to the position, and nothing of it is adopted or deleted; a rewind keeps the key it had.
/// </summary>
public class ScopeScenarioStateTests
{
    // KOAK in the committed navigation data (about 37.7213, -122.2208); the centre checks allow 0.01°.
    private const double OakLat = 37.7213;
    private const double OakLon = -122.2208;

    private static readonly ActivePositionDto Nct = new(
        Callsign: "NCT_44_APP",
        Name: "Sector 44",
        RadioName: null,
        Frequency: "135.100",
        FacilityId: "NCT",
        FacilityName: "NorCal TRACON",
        PositionType: "Artcc",
        HandoffCode: "C44",
        EramSectorId: "44"
    );

    // The scenarios' student positions: the key of the saved view, apart from the acting position the Scope draws.
    private const string SjcApp = "SJC_APP";
    private const string OakGnd = "OAK_GND";

    private static readonly ActivePositionDto Zoa = Nct with { Callsign = "OAK_44_CTR", FacilityId = "ZOA", FacilityName = "Oakland Center" };

    [AvaloniaFact]
    public async Task ScenarioReload_RestoresItsStudentPositionsView()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            Assert.Equal("NCT", vm.PrimaryScope.Viewer.EramFacilityId);
            vm.PrimaryScope.RangeNm = 25;
            vm.PrimaryScope.CenterLat = 37.1;
            vm.PrimaryScope.CenterLon = -121.9;

            Load(vm, "SB", Nct, OakGnd);
            vm.PrimaryScope.RangeNm = 60;

            Load(vm, "SA", Nct, SjcApp);

            ScopePrefSet shown = vm.PrimaryScope.CapturePrefSet(null);
            Assert.Equal(25, shown.RangeNm);
            Assert.Equal(37.1, shown.CenterLat);
            Assert.Equal(-121.9, shown.CenterLon);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NewScenarioOnAKnownFacility_UsesTheFacilitysLastView()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SaveFacilityState(vm, root, "NCT", 30);

            Load(vm, "SNEW", Nct, SjcApp);

            Assert.Equal(30, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NoSavedState_SeedsThePrimaryAirport()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(
                new FacilityVideoMapsDto("ZOA", "NCT", [new StarsAreaDto("A", "Area A", 38.07, -121.0, 60, [])], [], []),
                null,
                null
            );

            Assert.Equal(ScopeViewModel.DefaultRangeNm, vm.PrimaryScope.RangeNm);
            Assert.Equal(OakLat, vm.PrimaryScope.CenterLat, 0.01);
            Assert.Equal(OakLon, vm.PrimaryScope.CenterLon, 0.01);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task OldPerScenarioSettings_MigrateIntoThePositionEvenWhenTheFacilityHasState()
    {
        File.WriteAllText(
            UserPreferences.FilePath,
            new JsonObject
            {
                ["preferencesVersion"] = 1,
                ["radarSettings"] = new JsonObject { ["SA"] = new JsonObject { ["rangeNm"] = 20 } },
            }.ToJsonString()
        );
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SaveFacilityState(vm, root, "NCT", 30);

            Load(vm, "SA", Nct, SjcApp);

            Assert.Equal(20, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            JsonObject? radar = JsonNode.Parse(File.ReadAllText(UserPreferences.FilePath))!.AsObject()["radarSettings"]?.AsObject();
            Assert.Null(radar?["SA"]);
            Assert.Equal(20, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(ScenarioState(root, "SA"));
            Assert.Equal(30, ScopeStoreFixture.Store(root).LoadCurrent("NCT", ScopePrefSetStore.PrimarySlot)!.RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ScenarioSwitch_SavesTheOutgoingViewUnderItsStudentPosition()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.PrimaryScope.RangeNm = 25;

            Load(vm, "SB", Zoa, OakGnd);

            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(PositionState(root, OakGnd));
            Assert.Equal(25, ScopeStoreFixture.Store(root).LoadCurrent("NCT", ScopePrefSetStore.PrimarySlot)!.RangeNm);
            Assert.Null(ScopeStoreFixture.Store(root).LoadCurrent("ZOA", ScopePrefSetStore.PrimarySlot));

            vm.PrimaryScope.RangeNm = 60;
            vm.PrimaryScope.SaveState();

            Assert.Equal(60, PositionState(root, OakGnd)!.RangeNm);
            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(ScenarioState(root, "SB"));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NoOrUnsafeStudentPosition_KeepsTheScenariosOwnView_AndAdoptsNothing()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SaveScenarioState(vm, root, "SA", ScopePrefSetStore.PrimarySlot, 15);

            LoadWithNoStudentPosition(vm, "SA");

            Assert.Null(vm.ActiveStudentPositionKey);
            Assert.Equal(15, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            // The restored view is held until the maps seed the scope; a zoom comes after that.
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 45;
            vm.PrimaryScope.SaveState();
            Assert.Equal(45, ScenarioState(root, "SA")!.RangeNm);

            // A callsign the store refuses is no student position: the scenario keys the view.
            Load(vm, "SB", Nct, "BAD/ID");
            vm.PrimaryScope.RangeNm = 55;
            vm.PrimaryScope.SaveState();

            Assert.Equal(55, ScenarioState(root, "SB")!.RangeNm);
            Assert.Equal(45, ScenarioState(root, "SA")!.RangeNm);
            Assert.False(Directory.Exists(Path.Combine(root, "current-position")));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task Unload_SavesTheView_AndTheClearedViewWritesNoKey()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            ScopeMapToggle toggle = vm.PrimaryScope.MapToggles.First(t => t.StarsId == 102);
            toggle.IsOn = !toggle.IsOn;
            vm.PrimaryScope.RangeNm = 25;
            vm.PrimaryScope.CenterLat = 37.1;
            vm.PrimaryScope.CenterLon = -121.9;
            ScopePrefSet before = vm.PrimaryScope.CapturePrefSet(null);

            vm.ClearScenarioState();
            Assert.Null(vm.ActiveStudentPositionKey);
            vm.PrimaryScope.RangeNm = 70;
            Load(vm, "SB", Nct, OakGnd);

            ScopePrefSet facility = ScopeStoreFixture.Store(root).LoadCurrent("NCT", ScopePrefSetStore.PrimarySlot)!;
            Assert.Equal(25, facility.RangeNm);
            Assert.Equal<int>([.. before.Maps.Order()], [.. facility.Maps.Order()]);
            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(PositionState(root, OakGnd));

            Load(vm, "SA", Nct, SjcApp);

            ScopePrefSet shown = vm.PrimaryScope.CapturePrefSet(null);
            Assert.Equal(25, shown.RangeNm);
            Assert.Equal(37.1, shown.CenterLat);
            Assert.Equal(-121.9, shown.CenterLon);
            Assert.Equal<int>([.. before.Maps.Order()], [.. shown.Maps.Order()]);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NewScenarioAtTheSameFacility_KeepsTheFacilitysLastViewThroughTheSeed()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            ScopeMapToggle toggle = vm.PrimaryScope.MapToggles.First(t => t.StarsId == 102);
            toggle.IsOn = !toggle.IsOn;
            vm.PrimaryScope.RangeNm = 30;
            ScopePrefSet before = vm.PrimaryScope.CapturePrefSet(null);

            int token = vm.ScopeMaps.BeginLoadForTesting();
            Load(vm, "SB", Nct, OakGnd);
            vm.ScopeMaps.FinishLoadForTesting(token, MapsDto(), null);

            ScopePrefSet shown = vm.PrimaryScope.CapturePrefSet(null);
            Assert.Equal(30, vm.PrimaryScope.RangeNm);
            Assert.Equal<int>([.. before.Maps.Order()], [.. shown.Maps.Order()]);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task RecordingLoad_RestoresItsStudentPositionsView_AndLeavesThePreviousPositionsState()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.PrimaryScope.RangeNm = 25;
            SavePositionState(vm, root, OakGnd, ScopePrefSetStore.PrimarySlot, 15);

            vm.ApplyRecordingResult(new RewindResultDto(true, null, [], [], null, [], "SR", "Recorded", "OAK", StudentPositionCallsign: "oak_gnd"));

            Assert.Equal(OakGnd, vm.ActiveStudentPositionKey);
            Assert.Equal(15, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);

            // The restored view is held for the seed: the maps arriving keep the position's range, not the seed's.
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            Assert.Equal(15, vm.PrimaryScope.RangeNm);
            vm.PrimaryScope.RangeNm = 80;
            vm.PrimaryScope.SaveState();

            Assert.Equal(80, PositionState(root, OakGnd)!.RangeNm);
            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(ScenarioState(root, "SR"));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ExtraScope_OpenedDuringAScenario_RestoresItsSlotsPositionState_AndSavesUnderItOnClose()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            ScopeStoreFixture.Store(root).SaveCurrent("NCT", 2, vm.PrimaryScope.CapturePrefSet(null) with { RangeNm = 50 });
            SavePositionState(vm, root, SjcApp, 2, 33);
            Load(vm, "SA", Nct, SjcApp);

            ScopeViewInstance extra = vm.OpenExtraScopeView();

            Assert.Equal(2, extra.Ordinal);
            Assert.Equal(33, extra.Vm.CapturePrefSet(null).RangeNm);

            // The restored range is held until the maps seed the scope; a zoom comes after that.
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            extra.Vm.RangeNm = 44;
            vm.CloseExtraScopeView(extra);

            Assert.Equal(44, ScopeStoreFixture.Store(root).LoadPositionCurrent(SjcApp, 2)!.RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ReloadOnAnotherFacility_ThePositionsOwnViewWins()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.PrimaryScope.RangeNm = 25;
            SaveFacilityState(vm, root, "ZOA", 50);

            Load(vm, "SA", Zoa, SjcApp);

            Assert.Equal("ZOA", vm.PrimaryScope.Viewer.EramFacilityId);
            Assert.Equal(25, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task OldPerScenarioSettings_WithAnUnsafeFacility_MigrateIntoThePositionState()
    {
        File.WriteAllText(
            UserPreferences.FilePath,
            new JsonObject
            {
                ["preferencesVersion"] = 1,
                ["radarSettings"] = new JsonObject { ["SA"] = new JsonObject { ["rangeNm"] = 20 } },
            }.ToJsonString()
        );
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();

            Load(vm, "SA", Nct with { FacilityId = "BAD/ID" }, SjcApp);

            Assert.Equal(20, PositionState(root, SjcApp)!.RangeNm);
            JsonObject? radar = JsonNode.Parse(File.ReadAllText(UserPreferences.FilePath))!.AsObject()["radarSettings"]?.AsObject();
            Assert.Null(radar?["SA"]);
            Assert.False(Directory.Exists(Path.Combine(root, "current")));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ScenarioState_PositionWithNone_IsAdopted_AndTheScenarioFilesAreDeleted()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SaveScenarioState(vm, root, "SA", ScopePrefSetStore.PrimarySlot, 15);
            SaveScenarioState(vm, root, "SA", 2, 22);
            SaveScenarioState(vm, root, "SA2", ScopePrefSetStore.PrimarySlot, 99);

            Load(vm, "SA", Nct, SjcApp);

            Assert.Equal(15, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            Assert.Equal(15, PositionState(root, SjcApp)!.RangeNm);
            Assert.Equal(22, ScopeStoreFixture.Store(root).LoadPositionCurrent(SjcApp, 2)!.RangeNm);
            Assert.Null(ScenarioState(root, "SA"));
            Assert.Empty(ScopeStoreFixture.Store(root).ScenarioCurrentSlots("SA"));
            Assert.Equal(99, ScenarioState(root, "SA2")!.RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ScenarioState_PositionWithState_IsDeleted_AndThePositionsStateIsUsed()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SavePositionState(vm, root, SjcApp, ScopePrefSetStore.PrimarySlot, 40);
            SaveScenarioState(vm, root, "SA", ScopePrefSetStore.PrimarySlot, 15);

            Load(vm, "SA", Nct, SjcApp);

            Assert.Equal(40, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            Assert.Equal(40, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(ScenarioState(root, "SA"));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task TwoScenariosOfOneStudentPosition_ShareTheView()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.PrimaryScope.RangeNm = 25;

            Load(vm, "SB", Nct, "sjc_app");

            Assert.Equal(25, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            // The restored view is held until the maps seed the scope; a zoom comes after that.
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 35;
            vm.PrimaryScope.SaveState();
            Assert.Equal(35, PositionState(root, SjcApp)!.RangeNm);

            Load(vm, "SA", Nct, SjcApp);

            Assert.Equal(35, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task LiveSession_WithAStudentPosition_UsesThePositionState_AndAdoptsNothing()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SavePositionState(vm, root, SjcApp, ScopePrefSetStore.PrimarySlot, 40);

            Load(vm, "live:ZOA:01GEAMCGAZ418Q26GEPYNXWZ4A:OAK", Nct, SjcApp);

            Assert.Equal(40, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            // The restored view is held until the maps seed the scope; a zoom comes after that.
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 48;
            vm.PrimaryScope.SaveState();
            Assert.Equal(48, PositionState(root, SjcApp)!.RangeNm);
            Assert.False(Directory.Exists(Path.Combine(root, "current-scenario")));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task RecordingWithNoStudentPosition_RestoresItsScenariosView_AndSavesUnderIt()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.PrimaryScope.RangeNm = 25;
            SaveScenarioState(vm, root, "SR", ScopePrefSetStore.PrimarySlot, 15);

            vm.ApplyRecordingResult(new RewindResultDto(true, null, [], [], null, [], "SR", "Recorded", "OAK"));

            Assert.Null(vm.ActiveStudentPositionKey);
            Assert.Equal(15, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            // The restored view is held until the maps seed the scope; a zoom comes after that.
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 80;
            vm.PrimaryScope.SaveState();

            Assert.Equal(80, ScenarioState(root, "SR")!.RangeNm);
            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task Rewind_KeepsTheStudentPositionsKey()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 25;

            // A rewind's result carries no student position callsign; the scenario and its key stay.
            vm.ApplyRewindResult(new RewindResultDto(true, null, [], [], SessionStartUtc: null), 30, "Rewound to 00:30");
            vm.PrimaryScope.SaveState();

            Assert.Equal(SjcApp, vm.ActiveStudentPositionKey);
            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(ScenarioState(root, "SA"));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task AdoptionThatCannotWrite_KeepsTheScenariosFiles_LogsTheError_AndTheLoadCompletes()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SaveScenarioState(vm, root, "SA", ScopePrefSetStore.PrimarySlot, 15);
            // A directory where the position's state file goes: reading it finds no state, and writing it fails.
            Directory.CreateDirectory(Path.Combine(root, "current-position", SjcApp + ".json"));
            long before = AppLog.RecentErrors.LastSequence;

            Load(vm, "SA", Nct, SjcApp);

            Assert.Equal(15, ScenarioState(root, "SA")!.RangeNm);
            Assert.Contains(
                AppLog.RecentErrors.Since(before, 50),
                entry => entry.Message.Contains(Path.Combine("current-position", SjcApp + ".json"), StringComparison.OrdinalIgnoreCase)
            );
            // The load ran to its end: its last step shows the default METARs for the scenario's airports.
            Assert.Equal(SjcApp, vm.ActiveStudentPositionKey);
            Assert.NotEmpty(vm.Metars);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    private static FacilityVideoMapsDto MapsDto() =>
        new(
            "ZOA",
            "NCT",
            [new StarsAreaDto("A", "Area A", 38.07, -121.0, 60, [])],
            [MapInfo("map-a", "AAA", "A", 101), MapInfo("map-b", "BBB", "B", 102)],
            [new MapGroupDto([101, 102], [])]
        );

    private static VideoMapInfoDto MapInfo(string id, string shortName, string brightness, int starsId) =>
        new(id, $"{shortName} full name", shortName, [], brightness, starsId, false, false);

    private static void SaveScenarioState(MainViewModel vm, string root, string scenarioId, int slot, double rangeNm) =>
        ScopeStoreFixture.Store(root).SaveScenarioCurrent(scenarioId, slot, vm.PrimaryScope.CapturePrefSet(null) with { RangeNm = rangeNm });

    private static void SavePositionState(MainViewModel vm, string root, string position, int slot, double rangeNm) =>
        ScopeStoreFixture.Store(root).SavePositionCurrent(position, slot, vm.PrimaryScope.CapturePrefSet(null) with { RangeNm = rangeNm });

    private static void Load(MainViewModel vm, string scenarioId, ActivePositionDto position, string? studentPosition) =>
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = scenarioId,
                ScenarioName = null,
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = new PositionDisplayConfigDto([], [], [], "C44", position, 3, NoStarsDisplay: true),
                StudentPositionCallsign = studentPosition,
                FlightStripsConfig = null,
                Aircraft = [],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );

    // As the server sends a scenario with no student position: no position display config and no callsign.
    private static void LoadWithNoStudentPosition(MainViewModel vm, string scenarioId) =>
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = scenarioId,
                ScenarioName = null,
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = null,
                StudentPositionCallsign = null,
                FlightStripsConfig = null,
                Aircraft = [],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );

    private static void SaveFacilityState(MainViewModel vm, string root, string facility, double rangeNm) =>
        ScopeStoreFixture
            .Store(root)
            .SaveCurrent(facility, ScopePrefSetStore.PrimarySlot, vm.PrimaryScope.CapturePrefSet(null) with { RangeNm = rangeNm });

    private static ScopePrefSet? PositionState(string root, string position) =>
        ScopeStoreFixture.Store(root).LoadPositionCurrent(position, ScopePrefSetStore.PrimarySlot);

    private static ScopePrefSet? ScenarioState(string root, string scenarioId) =>
        ScopeStoreFixture.Store(root).LoadScenarioCurrent(scenarioId, ScopePrefSetStore.PrimarySlot);
}
