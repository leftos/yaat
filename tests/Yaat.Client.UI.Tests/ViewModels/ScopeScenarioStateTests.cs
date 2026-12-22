using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The Scope keeps its view per student position callsign: a scenario load restores the callsign's saved state, else resets
/// to the defaults (no maps on, the default range, the map source's centre) whatever the last scenario showed; the outgoing
/// view is saved under the callsign it showed. A scenario or recording with no student position keeps its own view under
/// its scenario id when the id is file-safe, and none otherwise; no file is read or written under the old facility folder.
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

    private const string SfoTwr = "SFO_TWR";
    private const string OakTwr = "OAK_TWR";

    private static readonly string[] OldDirs = ["current", "current-scenario"];

    private static readonly string[] OldFileNames =
    [
        "current/NCT.json",
        "current/ZOA.json",
        "current/NCT#2.json",
        "current-scenario/SA.json",
        "current-scenario/SB.json",
    ];

    // The SFO_TWR view a later first load must not inherit: map 102 on, a zoom and a pan.
    private static void ShapeView(MainViewModel vm)
    {
        vm.PrimaryScope.MapToggles.First(t => t.StarsId == 102).IsOn = true;
        vm.PrimaryScope.RangeNm = 25;
        vm.PrimaryScope.CenterLat = 37.1;
        vm.PrimaryScope.CenterLon = -121.9;
    }

    private static void AssertDefaults(MainViewModel vm, double rangeNm)
    {
        ScopePrefSet shown = vm.PrimaryScope.CapturePrefSet(null);
        Assert.Empty(shown.Maps);
        Assert.Equal(rangeNm, shown.RangeNm);
        Assert.Equal(vm.ScopeMaps.CenterLat, shown.CenterLat);
        Assert.Equal(vm.ScopeMaps.CenterLon, shown.CenterLon);
    }

    // Writes a range-30 state, as an earlier build saved it, as NCT's and ZOA's facility state and scenario SA's and SB's.
    private static void PlantOldFiles(MainViewModel vm, string root)
    {
        SavePositionState(vm, root, "PLANT", ScopePrefSetStore.PrimarySlot, 30);
        string planted = Path.Combine(root, "current-position", "PLANT.json");
        foreach (string target in OldFileNames)
        {
            string path = Path.Combine(root, target);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(planted, path);
        }

        File.Delete(planted);
    }

    private static Dictionary<string, (string Text, DateTime Written)> OldFiles(string root) =>
        OldDirs
            .SelectMany(dir => Directory.GetFiles(Path.Combine(root, dir)))
            .ToDictionary(path => path, path => (File.ReadAllText(path), File.GetLastWriteTimeUtc(path)));

    [AvaloniaFact]
    public async Task ScenarioReload_RestoresItsStudentPositionsView()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp, "OAK");
            Assert.Equal("NCT", vm.PrimaryScope.Viewer.EramFacilityId);
            vm.PrimaryScope.RangeNm = 25;
            vm.PrimaryScope.CenterLat = 37.1;
            vm.PrimaryScope.CenterLon = -121.9;

            Load(vm, "SB", Nct, OakGnd, "OAK");
            vm.PrimaryScope.RangeNm = 60;

            Load(vm, "SA", Nct, SjcApp, "OAK");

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
    public async Task NoSavedState_SeedsThePrimaryAirport()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp, "OAK");
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(
                new FacilityVideoMapsDto("ZOA", "NCT", [new StarsAreaDto("A", "Area A", 38.07, -121.0, 60, [])], [], []),
                null,
                null
            );

            Assert.Equal(ScopeViewModel.EramDefaultRangeNm, vm.PrimaryScope.RangeNm);
            Assert.Equal(OakLat, vm.PrimaryScope.CenterLat, 0.01);
            Assert.Equal(OakLon, vm.PrimaryScope.CenterLon, 0.01);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NewCallsignAtTheSameFacility_FirstLoad_TakesNoneOfTheLastCallsignsMapsRangeOrCentre()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "S2-SFO", Nct, SfoTwr, "SFO");
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            ShapeView(vm);

            Load(vm, "S2-OAK", Nct, OakTwr, "OAK");

            AssertDefaults(vm, ScopeViewModel.EramDefaultRangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NewCallsignAtTheSameFacility_FirstLoadWithAMapLoad_TakesNoneOfTheLastCallsignsMapsRangeOrCentreThroughTheSeed()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "S2-SFO", Nct, SfoTwr, "SFO");
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            ShapeView(vm);

            int token = vm.ScopeMaps.BeginLoadForTesting();
            Load(vm, "S2-OAK", Nct, OakTwr, "OAK");
            vm.ScopeMaps.FinishLoadForTesting(token, MapsDto(), null);

            AssertDefaults(vm, ScopeViewModel.EramDefaultRangeNm);
            Assert.Equal(OakLat, vm.PrimaryScope.CenterLat, 0.01);
            Assert.Equal(OakLon, vm.PrimaryScope.CenterLon, 0.01);
            Assert.Equal(25, PositionState(root, SfoTwr)!.RangeNm);
            Assert.Null(PositionState(root, OakTwr));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task OldFacilityAndScenarioFiles_AreNeverReadOrWritten_ForAScenarioWithAStudentPosition()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            PlantOldFiles(vm, root);
            Dictionary<string, (string Text, DateTime Written)> before = OldFiles(root);

            Load(vm, "SA", Nct, SjcApp, "OAK");
            Assert.NotEqual(30, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 45;
            vm.PrimaryScope.SaveState();
            ScopeViewInstance extra = vm.OpenExtraScopeView();
            Assert.NotEqual(30, extra.Vm.CapturePrefSet(null).RangeNm);
            vm.CloseExtraScopeView(extra);

            // A load on another facility changes the viewer.
            Load(vm, "SB", Zoa, OakGnd, "OAK");
            Assert.NotEqual(30, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            vm.ClearScenarioState();
            vm.PrimaryScope.Dispose();

            Assert.Equal(before, OldFiles(root));
            Assert.Equal(45, PositionState(root, SjcApp)!.RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NoStudentPosition_KeepsItsViewUnderTheScenarioId()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp, "OAK");
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            ShapeView(vm);

            LoadWithNoStudentPosition(vm, "SB");

            Assert.Null(vm.ActiveStudentPositionKey);
            AssertDefaults(vm, ScopeViewModel.DefaultRangeNm);
            vm.PrimaryScope.RangeNm = 45;
            vm.PrimaryScope.SaveState();
            vm.ClearScenarioState();
            LoadWithNoStudentPosition(vm, "SB");

            Assert.Equal(45, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            Assert.Equal([SjcApp + ".json"], Directory.GetFiles(Path.Combine(root, "current-position")).Select(Path.GetFileName));
            Assert.Equal(["SB.json"], Directory.GetFiles(Path.Combine(root, "current-scenario")).Select(Path.GetFileName));
            Assert.False(Directory.Exists(Path.Combine(root, "current")));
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
            Load(vm, "SA", Nct, SjcApp, "OAK");
            vm.PrimaryScope.RangeNm = 25;

            Load(vm, "SB", Zoa, OakGnd, "OAK");

            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(PositionState(root, OakGnd));

            vm.PrimaryScope.RangeNm = 60;
            vm.PrimaryScope.SaveState();

            Assert.Equal(60, PositionState(root, OakGnd)!.RangeNm);
            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.False(Directory.Exists(Path.Combine(root, "current")));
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
            Load(vm, "SA", Nct, SjcApp, "OAK");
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
            Load(vm, "SB", Nct, OakGnd, "OAK");

            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.Null(PositionState(root, OakGnd));

            Load(vm, "SA", Nct, SjcApp, "OAK");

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
    public async Task ExtraScope_OpenedDuringAScenario_RestoresItsSlotsPositionState_AndSavesUnderItOnClose()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SavePositionState(vm, root, SjcApp, 2, 33);
            Load(vm, "SA", Nct, SjcApp, "OAK");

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
            Load(vm, "SA", Nct, SjcApp, "OAK");
            vm.PrimaryScope.RangeNm = 25;

            Load(vm, "SA", Zoa, SjcApp, "OAK");

            Assert.Equal("ZOA", vm.PrimaryScope.Viewer.EramFacilityId);
            Assert.Equal(25, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task RecordingWithNoStudentPosition_KeepsItsViewUnderItsScenarioId()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp, "OAK");
            vm.PrimaryScope.RangeNm = 25;

            vm.ApplyRecordingResult(new RewindResultDto(true, null, [], [], null, [], "SR", "Recorded", "OAK"));

            Assert.Null(vm.ActiveStudentPositionKey);
            Assert.Equal(ScopeViewModel.EramDefaultRangeNm, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 80;
            vm.PrimaryScope.SaveState();

            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.Equal([SjcApp + ".json"], Directory.GetFiles(Path.Combine(root, "current-position")).Select(Path.GetFileName));
            Assert.Equal(["SR.json"], Directory.GetFiles(Path.Combine(root, "current-scenario")).Select(Path.GetFileName));

            Load(vm, "SA", Nct, SjcApp, "OAK");
            Assert.Equal(25, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            vm.ApplyRecordingResult(new RewindResultDto(true, null, [], [], null, [], "SR", "Recorded", "OAK"));
            Assert.Equal(80, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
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
            Load(vm, "SA", Nct, SjcApp, "OAK");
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
            Assert.False(Directory.Exists(Path.Combine(root, "current-scenario")));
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
            Load(vm, "SA", Nct, SjcApp, "OAK");
            vm.PrimaryScope.RangeNm = 25;

            Load(vm, "SB", Nct, "sjc_app", "OAK");

            Assert.Equal(25, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            // The restored view is held until the maps seed the scope; a zoom comes after that.
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 35;
            vm.PrimaryScope.SaveState();
            Assert.Equal(35, PositionState(root, SjcApp)!.RangeNm);

            Load(vm, "SA", Nct, SjcApp, "OAK");

            Assert.Equal(35, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task LiveSession_WithAStudentPosition_SavesAndLoadsUnderTheCallsign()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SavePositionState(vm, root, SjcApp, ScopePrefSetStore.PrimarySlot, 40);

            Load(vm, "live:ZOA:01GEAMCGAZ418Q26GEPYNXWZ4A:OAK", Nct, SjcApp, "OAK");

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
    public async Task Rewind_KeepsTheStudentPositionsKey()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Nct, SjcApp, "OAK");
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 25;

            // A rewind's result carries no student position callsign; the scenario and its key stay.
            vm.ApplyRewindResult(new RewindResultDto(true, null, [], [], SessionStartUtc: null), 30, "Rewound to 00:30");
            vm.PrimaryScope.SaveState();

            Assert.Equal(SjcApp, vm.ActiveStudentPositionKey);
            Assert.Equal(25, PositionState(root, SjcApp)!.RangeNm);
            Assert.False(Directory.Exists(Path.Combine(root, "current-scenario")));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NoStudentPosition_ExtraScope_KeepsItsSlotUnderTheScenarioId()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            LoadWithNoStudentPosition(vm, "SB");
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            ScopeViewInstance extra = vm.OpenExtraScopeView();
            Assert.Equal(2, extra.Ordinal);
            extra.Vm.RangeNm = 44;
            vm.CloseExtraScopeView(extra);

            Assert.True(File.Exists(Path.Combine(root, "current-scenario", "SB#2.json")));

            Load(vm, "SA", Nct, SjcApp, "OAK");
            LoadWithNoStudentPosition(vm, "SB");
            ScopeViewInstance reopened = vm.OpenExtraScopeView();

            Assert.Equal(44, reopened.Vm.CapturePrefSet(null).RangeNm);
            vm.CloseExtraScopeView(reopened);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task TwoScenariosWithNoStudentPosition_DoNotShareTheView()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            LoadWithNoStudentPosition(vm, "SX");
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 25;

            LoadWithNoStudentPosition(vm, "SY");
            Assert.Equal(ScopeViewModel.DefaultRangeNm, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 60;

            LoadWithNoStudentPosition(vm, "SX");
            Assert.Equal(25, vm.PrimaryScope.CapturePrefSet(null).RangeNm);

            LoadWithNoStudentPosition(vm, "SY");
            Assert.Equal(60, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task NoStudentPosition_WithAnUnsafeScenarioId_KeepsNothing()
    {
        const string liveId = "live:ZOA:OAK_TWR:KOAK";
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            LoadWithNoStudentPosition(vm, liveId);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);

            Assert.Null(vm.ActiveRadarSettingsKey);
            vm.PrimaryScope.RangeNm = 45;
            vm.PrimaryScope.SaveState();
            vm.ClearScenarioState();
            LoadWithNoStudentPosition(vm, liveId);

            Assert.Equal(ScopeViewModel.DefaultRangeNm, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            Assert.False(Directory.Exists(Path.Combine(root, "current-scenario")));
            Assert.False(Directory.Exists(Path.Combine(root, "current-position")));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ACallsignTheStoreRefuses_WithASafeScenarioId_KeepsTheViewUnderTheScenarioId()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SD", Nct, "BAD/CALL", "OAK");
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 45;
            vm.PrimaryScope.SaveState();

            Assert.Null(vm.ActiveStudentPositionKey);
            Assert.Equal(["SD.json"], Directory.GetFiles(Path.Combine(root, "current-scenario")).Select(Path.GetFileName));
            Assert.False(Directory.Exists(Path.Combine(root, "current-position")));

            Load(vm, "SA", Nct, SjcApp, "OAK");
            Load(vm, "SD", Nct, "BAD/CALL", "OAK");

            Assert.Equal(45, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task AScenarioWithAStudentPosition_NeverReadsOrWritesItsScenarioFile()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            SavePositionState(vm, root, "PLANT", ScopePrefSetStore.PrimarySlot, 30);
            string scenarioFile = Path.Combine(root, "current-scenario", "SA.json");
            Directory.CreateDirectory(Path.GetDirectoryName(scenarioFile)!);
            File.Move(Path.Combine(root, "current-position", "PLANT.json"), scenarioFile);
            string before = File.ReadAllText(scenarioFile);

            Load(vm, "SA", Nct, SjcApp, "OAK");
            Assert.NotEqual(30, vm.PrimaryScope.CapturePrefSet(null).RangeNm);
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(), null, null);
            vm.PrimaryScope.RangeNm = 45;
            vm.PrimaryScope.SaveState();

            Assert.Equal(before, File.ReadAllText(scenarioFile));
            Assert.Equal(["SA.json"], Directory.GetFiles(Path.Combine(root, "current-scenario")).Select(Path.GetFileName));
            Assert.Equal(45, PositionState(root, SjcApp)!.RangeNm);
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

    private static void SavePositionState(MainViewModel vm, string root, string position, int slot, double rangeNm) =>
        ScopeStoreFixture.Store(root).SavePositionCurrent(position, slot, vm.PrimaryScope.CapturePrefSet(null) with { RangeNm = rangeNm });

    private static void Load(MainViewModel vm, string scenarioId, ActivePositionDto position, string? studentPosition, string airport) =>
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = scenarioId,
                ScenarioName = null,
                PrimaryAirportId = airport,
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

    private static ScopePrefSet? PositionState(string root, string position) =>
        ScopeStoreFixture.Store(root).LoadPositionCurrent(position, ScopePrefSetStore.PrimarySlot);
}
