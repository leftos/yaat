using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim.Data;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The Scope's own map and display source (<see cref="ScopeMapSource"/>): the facility's video-map catalogue, centre, position
/// display config, fixes and field elevation, fed by <see cref="MainViewModel"/>.
/// </summary>
public class ScopeMapSourceTests
{
    // KOAK in the committed navigation data (about 37.7213, -122.2208); the centre checks allow 0.01°.
    private const double OakLat = 37.7213;
    private const double OakLon = -122.2208;

    // The ARTCC area's centre, far east of OAK: where the source centres when the airport position is not known yet.
    private const double AreaLat = 38.07458;
    private const double AreaLon = -121.00386;

    // The ERAM display's centre, the average of the ARTCC's visibility centres: north and east of the area's centre.
    private const double EramLat = 37.9;
    private const double EramLon = -120.7;

    private static ScenarioBootstrap OakBootstrap(PositionDisplayConfigDto? config = null) =>
        new()
        {
            ScenarioId = "scenario-oak",
            ScenarioName = "OAK scenario",
            PrimaryAirportId = "OAK",
            PositionDisplayConfig = config,
            StudentPositionCallsign = null,
            FlightStripsConfig = null,
            Aircraft = [],
            ElapsedSeconds = 0,
            SessionStartUtc = null,
        };

    // A scenario whose primary airport id the navigation data cannot place, so its load takes its first STARS area's centre.
    private static ScenarioBootstrap UnplaceableAirportBootstrap() =>
        new()
        {
            ScenarioId = "scenario-zzzz",
            ScenarioName = "ZZZZ scenario",
            PrimaryAirportId = "ZZZZ",
            PositionDisplayConfig = null,
            StudentPositionCallsign = null,
            FlightStripsConfig = null,
            Aircraft = [],
            ElapsedSeconds = 0,
            SessionStartUtc = null,
        };

    private static VideoMapInfoDto Map(string id, string shortName, string brightness, int starsId, bool tdmOnly = false) =>
        new(id, $"{shortName} full name", shortName, [], brightness, starsId, false, tdmOnly);

    private static FacilityVideoMapsDto NctDto(string artccId = "ZOA", List<MapGroupDto>? groups = null) =>
        new(
            artccId,
            "NCT",
            [new StarsAreaDto("A", "Area A", AreaLat, AreaLon, 60, [])],
            [Map("map-c", "CCC", "B", 30), Map("map-a", "AAA", "A", 10, tdmOnly: true), Map("map-b", "BBB", "B", 20)],
            groups ?? [new MapGroupDto([10, 20, null], [])]
        );

    private static PositionDisplayConfigDto PositionConfig(List<int?> mapIds, List<string> airports) => new(mapIds, [], airports, "2B", null, 7);

    private static async Task<MainViewModel> MainWithNavDataAsync()
    {
        (MainViewModel vm, GatedStartupLoads loads) = GatedStartupLoads.Create();
        loads.Gate.SetResult();
        await vm.NavDataInitialization;
        return vm;
    }

    [AvaloniaFact]
    public void AppliedDto_ListsItsMapsInDtoOrder_WithBrightnessAndMvaFacility()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        Assert.Equal(["map-c", "map-a", "map-b"], vm.ScopeMaps.Maps.Select(m => m.MapId));
        ScopeMapInfo a = vm.ScopeMaps.Maps[1];
        Assert.Equal("AAA", a.ShortName);
        Assert.Equal("AAA full name", a.Name);
        Assert.Equal("A", a.BrightnessCategory);
        Assert.Equal(10, a.StarsId);
        Assert.True(a.TdmOnly);
        Assert.Equal("B", vm.ScopeMaps.BrightnessLookup["map-c"]);
        Assert.Equal("A", vm.ScopeMaps.BrightnessLookup["map-a"]);
        Assert.Equal("NCT", vm.ScopeMaps.MvaFacilityId);
        Assert.Equal([10, 20, null], vm.ScopeMaps.MapGroupMapIds);
    }

    [AvaloniaFact]
    public async Task AppliedDto_CentresOnThePrimaryAirport_WhenItsPositionIsKnown()
    {
        MainViewModel vm = await MainWithNavDataAsync();
        vm.ApplyScenarioBootstrap(OakBootstrap());

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        Assert.Equal(OakLat, vm.ScopeMaps.CenterLat, 0.01);
        Assert.Equal(OakLon, vm.ScopeMaps.CenterLon, 0.01);
    }

    [AvaloniaFact]
    public void AppliedDto_CentresOnTheFirstArea_WhenNoPrimaryPosition()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.ApplyScenarioBootstrap(OakBootstrap());

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        Assert.Equal(AreaLat, vm.ScopeMaps.CenterLat);
        Assert.Equal(AreaLon, vm.ScopeMaps.CenterLon);
    }

    // CRC's ERAM display opens at 300 NM (EramDisplaySettings.Range) and centres on the ERAM display's centre (EramDisplayContext).
    [AvaloniaFact]
    public void EramProfile_WithAnEramCentre_StartsAt300Nm_CentredThere()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.PickScopeProfileByHand(ScopeProfileKind.Eram);
        vm.ScopeMaps.SetPrimaryAirportPosition(OakLat, OakLon);

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto() with { EramCenterLat = EramLat, EramCenterLon = EramLon }, null, null);

        ScopeViewModel scope = vm.PrimaryScope;
        Assert.Equal(300, scope.RangeNm);
        Assert.Equal(EramLat, scope.CenterLat);
        Assert.Equal(EramLon, scope.CenterLon);
    }

    [AvaloniaFact]
    public void EramProfile_WithoutAnEramCentre_StartsAt300Nm_OnTodaysFallbackCentre()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.PickScopeProfileByHand(ScopeProfileKind.Eram);

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        ScopeViewModel scope = vm.PrimaryScope;
        Assert.Equal(300, scope.RangeNm);
        Assert.Equal(AreaLat, scope.CenterLat);
        Assert.Equal(AreaLon, scope.CenterLon);
    }

    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Stars)]
    [InlineData(ScopeProfileKind.Mixed)]
    public void StarsAndMixedProfiles_StartAt40Nm_OnTodaysCentre_IgnoringAnEramCentre(ScopeProfileKind kind)
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.PickScopeProfileByHand(kind);

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto() with { EramCenterLat = EramLat, EramCenterLon = EramLon }, null, null);

        ScopeViewModel scope = vm.PrimaryScope;
        Assert.Equal(ScopeViewModel.DefaultRangeNm, scope.RangeNm);
        Assert.Equal(AreaLat, scope.CenterLat);
        Assert.Equal(AreaLon, scope.CenterLon);
    }

    // CRC's ERAM range limits are 0.25 to 1300 NM (DisplayTypeExtensions.MinRange/MaxRange for DisplayType.Eram).
    [AvaloniaFact]
    public void EramProfile_RangeClamp_StopsAtCrcsLimits()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.PickScopeProfileByHand(ScopeProfileKind.Eram);
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);
        ScopeViewModel scope = vm.PrimaryScope;

        scope.RangeNm = 1300;
        scope.StepRange(1);
        Assert.Equal(1300, scope.RangeNm);
        scope.StepRange(-1);
        Assert.Equal(1299, scope.RangeNm);

        scope.RangeNm = 0.25;
        scope.StepRange(-1);
        Assert.Equal(0.25, scope.RangeNm);
        scope.StepRange(1);
        Assert.Equal(1.25, scope.RangeNm);
    }

    [AvaloniaFact]
    public void EramProfile_ScopeRange_AcceptsCrcsLimits_AndRefusesOutsideThem()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.PickScopeProfileByHand(ScopeProfileKind.Eram);
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);
        ScopeViewModel scope = vm.PrimaryScope;

        vm.RunScopeCommand(".scope range 1300");
        Assert.Equal(1300, scope.RangeNm);
        Assert.Equal(".scope range 1300", vm.StatusText);

        vm.RunScopeCommand(".scope range 0.25");
        Assert.Equal(0.25, scope.RangeNm);
        Assert.Equal(".scope range 0.25", vm.StatusText);

        vm.RunScopeCommand(".scope range 1300.5");
        Assert.Equal(0.25, scope.RangeNm);
        Assert.Equal("Usage: .scope range <0.25-1300>", vm.StatusText);

        vm.RunScopeCommand(".scope range 0.2");
        Assert.Equal(0.25, scope.RangeNm);
        Assert.Equal("Usage: .scope range <0.25-1300>", vm.StatusText);
    }

    [AvaloniaFact]
    public void SwitchingFromEramToStars_ClampsTheRangeToTheStarsLimit()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.PickScopeProfileByHand(ScopeProfileKind.Eram);
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto() with { EramCenterLat = EramLat, EramCenterLon = EramLon }, null, null);
        ScopeViewModel scope = vm.PrimaryScope;
        Assert.Equal(300, scope.RangeNm);

        vm.RunScopeCommand(".scope profile stars");

        Assert.Equal(256, scope.RangeNm);
        scope.StepRange(-1);
        Assert.Equal(255, scope.RangeNm);
    }

    [AvaloniaFact]
    public void EramProfile_WithAnEramCentre_IsNotOffCentre()
    {
        (_, ScopeViewModel scope) = EramScopeWithCentre();

        Assert.False(scope.IsOffCenter);
    }

    [AvaloniaFact]
    public void EramProfile_ScopeCenter_AfterAPan_ReturnsToTheEramCentre()
    {
        (MainViewModel vm, ScopeViewModel scope) = EramScopeWithCentre();
        scope.CenterLat = OakLat;
        scope.CenterLon = OakLon;
        Assert.True(scope.IsOffCenter);

        vm.RunScopeCommand(".scope center");

        Assert.Equal(EramLat, scope.CenterLat);
        Assert.Equal(EramLon, scope.CenterLon);
        Assert.False(scope.IsOffCenter);
        Assert.Equal("Radar centred", vm.StatusText);
    }

    [AvaloniaFact]
    public void StarsProfile_ScopeCenter_AfterAPan_ReturnsToTheMapSourceCentre_NotTheEramCentre()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.PickScopeProfileByHand(ScopeProfileKind.Stars);
        vm.ScopeMaps.SetPrimaryAirportPosition(OakLat, OakLon);
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto() with { EramCenterLat = EramLat, EramCenterLon = EramLon }, null, null);
        ScopeViewModel scope = vm.PrimaryScope;
        scope.CenterLat = AreaLat;
        scope.CenterLon = AreaLon;
        Assert.True(scope.IsOffCenter);

        vm.RunScopeCommand(".scope center");

        Assert.Equal(OakLat, scope.CenterLat);
        Assert.Equal(OakLon, scope.CenterLon);
        Assert.False(scope.IsOffCenter);
    }

    [AvaloniaFact]
    public void EramProfile_AfterAReset_FollowsALatePrimaryAirportRecentre()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        try
        {
            using IDisposable store = ScopeStoreFixture.UseStore(root);
            (MainViewModel vm, _) = GatedStartupLoads.Create();
            vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);
            vm.PickScopeProfileByHand(ScopeProfileKind.Eram);
            ScopeViewModel scope = vm.PrimaryScope;

            scope.SetSettingsKey(new RadarSettingsKey(true, "OAK_TWR"));

            Assert.Equal(300, scope.RangeNm);
            Assert.Equal(AreaLat, scope.CenterLat);
            Assert.Equal(AreaLon, scope.CenterLon);

            vm.ScopeMaps.RecenterOnPrimaryAirport(OakLat, OakLon);

            Assert.Equal(OakLat, scope.CenterLat, 0.01);
            Assert.Equal(OakLon, scope.CenterLon, 0.01);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    private static (MainViewModel Vm, ScopeViewModel Scope) EramScopeWithCentre()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.PickScopeProfileByHand(ScopeProfileKind.Eram);
        vm.ScopeMaps.SetPrimaryAirportPosition(OakLat, OakLon);
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto() with { EramCenterLat = EramLat, EramCenterLon = EramLon }, null, null);
        return (vm, vm.PrimaryScope);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecenterOnPrimaryAirport_MovesTheCentre_OnlyWhileOnTheAreaFallback(bool movedSinceFallback)
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);
        if (movedSinceFallback)
        {
            // A first recentre leaves the area fallback, so the centre is no longer the one a load put there.
            vm.ScopeMaps.RecenterOnPrimaryAirport(38.5, -121.5);
        }

        vm.ScopeMaps.RecenterOnPrimaryAirport(OakLat, OakLon);

        Assert.Equal(movedSinceFallback ? 38.5 : OakLat, vm.ScopeMaps.CenterLat);
        Assert.Equal(movedSinceFallback ? -121.5 : OakLon, vm.ScopeMaps.CenterLon);
    }

    [AvaloniaFact]
    public void Loaded_RaisedOncePerAppliedDto_AndIsReadyTrue()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        int loaded = 0;
        bool readyWhenRaised = false;
        vm.ScopeMaps.Loaded += (_, _) =>
        {
            loaded++;
            readyWhenRaised = vm.ScopeMaps.IsReady;
        };

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        Assert.Equal(1, loaded);
        Assert.True(readyWhenRaised);
        Assert.True(vm.ScopeMaps.IsReady);

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        Assert.Equal(2, loaded);
    }

    [AvaloniaFact]
    public void Load_SupersededByANewerLoad_RaisesNoLoaded()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        ScopeMapSource source = vm.ScopeMaps;
        int loaded = 0;
        source.Loaded += (_, _) => loaded++;
        int first = source.BeginLoadForTesting();
        int second = source.BeginLoadForTesting();

        source.FinishLoadForTesting(first, NctDto(), null);

        Assert.Equal(0, loaded);
        Assert.Empty(source.Maps);
        Assert.False(source.HasCatalogue);
        Assert.True(source.IsLoading);

        source.FinishLoadForTesting(second, NctDto(), null);

        Assert.Equal(1, loaded);
        Assert.Equal(3, source.Maps.Count);
        Assert.False(source.IsLoading);
    }

    [AvaloniaFact]
    public void Clear_MidLoad_RaisesNoLoaded()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        ScopeMapSource source = vm.ScopeMaps;
        int loaded = 0;
        source.Loaded += (_, _) => loaded++;
        int load = source.BeginLoadForTesting();

        source.Clear();
        Assert.False(source.IsLoading);
        source.FinishLoadForTesting(load, NctDto(), null);

        Assert.Equal(0, loaded);
        Assert.Empty(source.Maps);
        Assert.False(source.HasCatalogue);
        Assert.False(source.IsReady);
        Assert.False(source.IsLoading);
    }

    [AvaloniaFact]
    public void DownloadFailure_AfterTheDtoApplied_StillRaisesLoaded()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        ScopeMapSource source = vm.ScopeMaps;
        int loaded = 0;
        bool loadingWhenRaised = false;
        source.Loaded += (_, _) =>
        {
            loaded++;
            loadingWhenRaised = source.IsLoading;
        };
        int load = source.BeginLoadForTesting();

        source.FinishLoadForTesting(load, NctDto(), new HttpRequestException("download failed"));

        Assert.Equal(1, loaded);
        Assert.True(loadingWhenRaised);
        Assert.Equal(3, source.Maps.Count);
        Assert.True(source.HasCatalogue);
        Assert.True(source.IsReady);
        Assert.False(source.IsLoading);
    }

    [AvaloniaFact]
    public void Load_WithNoMaps_RaisesNoLoaded_AndEnds()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        ScopeMapSource source = vm.ScopeMaps;
        int loaded = 0;
        source.Loaded += (_, _) => loaded++;
        int load = source.BeginLoadForTesting();

        source.FinishLoadForTesting(load, null, null);

        Assert.Equal(0, loaded);
        Assert.False(source.HasCatalogue);
        Assert.True(source.IsReady);
        Assert.False(source.IsLoading);
    }

    [AvaloniaFact]
    public void Clear_EmptiesTheCatalogue_ResetsTheDefaults_AndRaisesCleared()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        ScopeMapSource source = vm.ScopeMaps;
        source.ApplyVideoMapsDtoForTesting(NctDto(), null, null);
        source.ApplyPositionDisplayConfig(PositionConfig([30], ["OAK"]));
        source.SetPrimaryAirportId("OAK");
        source.ShowMvaHintsDefault = true;
        int cleared = 0;
        source.Cleared += (_, _) => cleared++;
        int generation = source.Generation;

        source.Clear();

        Assert.Empty(source.Maps);
        Assert.Empty(source.BrightnessLookup);
        Assert.Empty(source.MapGroupMapIds);
        Assert.Empty(source.WeatherAirports);
        Assert.Null(source.MvaFacilityId);
        Assert.Null(source.PrimaryAirportId);
        Assert.False(source.ShowMvaHintsDefault);
        Assert.False(source.IsReady);
        Assert.True(source.Generation > generation);
        Assert.Equal(1, cleared);
    }

    [AvaloniaFact]
    public void Clear_ThenALoad_CentresOnTheNewFirstArea_NotThePreviousScenariosAirport()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        ScopeMapSource source = vm.ScopeMaps;
        source.SetPrimaryAirportPosition(OakLat, OakLon);
        source.ApplyVideoMapsDtoForTesting(NctDto(), null, null);
        Assert.Equal(OakLat, source.CenterLat, 0.01);

        // The next scenario's primary airport has no position of its own, so it centres on its first area.
        source.Clear();
        source.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        Assert.Equal(AreaLat, source.CenterLat);
        Assert.Equal(AreaLon, source.CenterLon);
    }

    [AvaloniaFact]
    public async Task ScenarioBootstrap_OverAnother_WithNoClear_CentresOnTheNewFacilitysFirstArea()
    {
        MainViewModel vm = await MainWithNavDataAsync();
        vm.ApplyScenarioBootstrap(OakBootstrap());
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);
        Assert.Equal(OakLat, vm.ScopeMaps.CenterLat, 0.01);

        // Loaded straight over the first, with no Clear: the airport id that resolves to nothing leaves no position.
        vm.ApplyScenarioBootstrap(UnplaceableAirportBootstrap());
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        Assert.Equal(AreaLat, vm.ScopeMaps.CenterLat);
        Assert.Equal(AreaLon, vm.ScopeMaps.CenterLon);
    }

    [AvaloniaFact]
    public void PositionDisplayConfig_GroupWinsOverTheDtoGroup()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();

        vm.ScopeMaps.ApplyPositionDisplayConfig(PositionConfig([30, null, 10], ["OAK"]));
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(), null, null);

        Assert.Equal([30, null, 10], vm.ScopeMaps.MapGroupMapIds);
    }

    [AvaloniaFact]
    public void PositionDisplayConfig_SetsWeatherAirports()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();

        vm.ScopeMaps.ApplyPositionDisplayConfig(PositionConfig([10], ["OAK", "SFO"]));

        Assert.Equal(["OAK", "SFO"], vm.ScopeMaps.WeatherAirports);
    }

    [AvaloniaFact]
    public void ScenarioBootstrap_ThroughMainViewModel_ReachesTheSource()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();

        vm.ApplyScenarioBootstrap(OakBootstrap(PositionConfig([20], ["OAK", "SJC"])));

        Assert.Equal("OAK", vm.ScopeMaps.PrimaryAirportId);
        Assert.Equal(["OAK", "SJC"], vm.ScopeMaps.WeatherAirports);
        Assert.Equal([20], vm.ScopeMaps.MapGroupMapIds);
    }

    [AvaloniaFact]
    public async Task NavDbReady_ThroughMainViewModel_GivesTheSourceItsFixes_AndDescribePointNamesAnFrd()
    {
        (MainViewModel vm, GatedStartupLoads loads) = GatedStartupLoads.Create();
        Assert.Null(vm.ScopeMaps.DescribePoint(37.80, -122.30));

        loads.Gate.SetResult();
        await vm.NavDataInitialization;

        Assert.NotNull(vm.ScopeMaps.Fixes);
        Assert.NotEmpty(vm.ScopeMaps.Fixes);
        Assert.Equal("VPBDR014001", vm.ScopeMaps.DescribePoint(37.80, -122.30));
    }

    [AvaloniaFact]
    public async Task GetFieldElevation_FallsBackFromDestinationToPrimaryToZero()
    {
        MainViewModel vm = await MainWithNavDataAsync();
        double? sfo = NavigationDatabase.Instance.GetAirportElevation("SFO");
        double? oak = NavigationDatabase.Instance.GetAirportElevation("OAK");
        Assert.NotNull(sfo);
        Assert.NotNull(oak);

        Assert.Equal(0, vm.ScopeMaps.GetFieldElevation(null));
        Assert.Equal(0, vm.ScopeMaps.GetFieldElevation("ZZZZ"));
        vm.ScopeMaps.SetPrimaryAirportId("OAK");

        Assert.Equal(sfo.Value, vm.ScopeMaps.GetFieldElevation("SFO"));
        Assert.Equal(oak.Value, vm.ScopeMaps.GetFieldElevation("ZZZZ"));
        Assert.Equal(oak.Value, vm.ScopeMaps.GetFieldElevation(null));
    }

    [AvaloniaFact]
    public void AppliedDto_MarksTheMapsFavouritedForItsArtcc()
    {
        const string artcc = "TESTSCOPEMAPSFAV";
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.Preferences.SetFavoriteVideoMap(FavoriteMapScope.Artcc, artcc, "map-b", true);

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(NctDto(artcc), null, null);

        Assert.Equal(artcc, vm.ScopeMaps.ActiveArtccId);
        Assert.Equal(["map-b"], vm.ScopeMaps.Maps.Where(m => m.IsFavoriteArtcc).Select(m => m.MapId));
        Assert.DoesNotContain(vm.ScopeMaps.Maps, m => m.IsFavoriteAirport || m.IsFavoritePosition);
    }

    [AvaloniaFact]
    public void ScenarioAndRecordingLoads_ReadTheMapFavouritesUnderTheStudentPosition()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.Preferences.SetArtccId("ZOA");
        vm.Preferences.SetFavoriteVideoMap(FavoriteMapScope.Position, "TEST_MAPFAV_POS", "map-b", true);
        vm.Preferences.SetFavoriteVideoMap(FavoriteMapScope.Position, "TEST_MAPFAV_REC", "map-a", true);

        // The load asks the server for the maps; the test answers for it under the keys the load was started with.
        vm.ApplyScenarioBootstrap(OakBootstrap() with { StudentPositionCallsign = "test_mapfav_pos" });
        vm.ScopeMaps.FinishLoadForTesting(vm.ScopeMaps.Generation, NctDto(), null);

        Assert.Equal(["map-b"], vm.ScopeMaps.Maps.Where(m => m.IsFavoritePosition).Select(m => m.MapId));

        vm.ApplyRecordingResult(
            new RewindResultDto(
                true,
                null,
                [],
                [],
                null,
                [],
                "scenario-rec",
                "Recorded",
                "OAK",
                ArtccId: "ZOA",
                StudentPositionCallsign: "TEST_MAPFAV_REC"
            )
        );
        vm.ScopeMaps.FinishLoadForTesting(vm.ScopeMaps.Generation, NctDto(), null);

        Assert.Equal(["map-a"], vm.ScopeMaps.Maps.Where(m => m.IsFavoritePosition).Select(m => m.MapId));
    }

    [AvaloniaFact]
    public void ScenarioAndRecordingLoadsWithNoStudentPosition_ReadTheMapFavouritesUnderTheScenarioId()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.Preferences.SetArtccId("ZOA");
        vm.Preferences.SetFavoriteVideoMap(FavoriteMapScope.Position, "scenario-oak", "map-a", true);
        vm.Preferences.SetFavoriteVideoMap(FavoriteMapScope.Scenario, "scenario-oak", "map-b", true);
        vm.Preferences.SetFavoriteVideoMap(FavoriteMapScope.Scenario, "scenario-rec-nopos", "map-a", true);

        vm.ApplyScenarioBootstrap(OakBootstrap());
        vm.ScopeMaps.FinishLoadForTesting(vm.ScopeMaps.Generation, NctDto(), null);

        Assert.Equal(new RadarSettingsKey(false, "scenario-oak"), vm.ScopeMaps.ActiveSettingsKey);
        Assert.Equal(["map-b"], vm.ScopeMaps.Maps.Where(m => m.IsFavoritePosition).Select(m => m.MapId));

        vm.ApplyRecordingResult(new RewindResultDto(true, null, [], [], null, [], "scenario-rec-nopos", "Recorded", "OAK", ArtccId: "ZOA"));
        vm.ScopeMaps.FinishLoadForTesting(vm.ScopeMaps.Generation, NctDto(), null);

        Assert.Equal(new RadarSettingsKey(false, "scenario-rec-nopos"), vm.ScopeMaps.ActiveSettingsKey);
        Assert.Equal(["map-a"], vm.ScopeMaps.Maps.Where(m => m.IsFavoritePosition).Select(m => m.MapId));
    }

    [AvaloniaFact]
    public void ScenarioWithNoStudentPosition_AndAnUnsafeScenarioId_KeepsNoMapFavourites()
    {
        const string liveId = "live:ZOA:OAK_TWR:KOAK";
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.Preferences.SetArtccId("ZOA");
        vm.Preferences.SetFavoriteVideoMap(FavoriteMapScope.Scenario, liveId, "map-b", true);

        vm.ApplyScenarioBootstrap(OakBootstrap() with { ScenarioId = liveId });
        vm.ScopeMaps.FinishLoadForTesting(vm.ScopeMaps.Generation, NctDto(), null);

        Assert.Null(vm.ScopeMaps.ActiveSettingsKey);
        Assert.DoesNotContain(vm.ScopeMaps.Maps, m => m.IsFavoritePosition);
    }
}
