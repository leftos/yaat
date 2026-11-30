using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The METAR window lists stations alphabetically, with stations favorited for the active
/// scenario's student position surfaced to the top (alphabetical among themselves). Favorites persist per student
/// position in UserPreferences, and per scenario, as before they moved to the position, for a scenario or recording with no
/// student position.
/// </summary>
public class MainViewModelMetarSortingTests
{
    private const string SfoMetar = "METAR KSFO 081956Z 31019KT 10SM FEW008 18/13 A2997";
    private const string OakMetar = "METAR KOAK 082018Z 28011KT 10SM SCT010 18/13 A2998";
    private const string NuqMetar = "METAR KNUQ 082015Z AUTO 35011KT 10SM CLR 21/15 A2996";
    private const string HafMetar = "METAR KHAF 082015Z AUTO 32006KT 7SM SCT008 16/15 A3001";

    [AvaloniaFact]
    public void PopulateMetars_NoFavorites_SortsAlphabetically()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.PopulateMetars([SfoMetar, OakMetar, NuqMetar, HafMetar]);

        Assert.Equal(["HAF", "NUQ", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));
    }

    [AvaloniaFact]
    public void PopulateMetars_FavoritesSurfaceToTop_AlphabeticalWithinGroups()
    {
        const string position = "TEST-METAR-FAV-SORT-POSITION";
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            ActiveStudentPositionKey = position,
            ActiveScenarioId = "TEST-metar-fav-sort-scenario",
        };
        vm.Preferences.SetFavoriteMetarStation(FavoriteMetarScope.Position, position, "SFO", true);
        vm.Preferences.SetFavoriteMetarStation(FavoriteMetarScope.Position, position, "NUQ", true);

        vm.PopulateMetars([SfoMetar, OakMetar, NuqMetar, HafMetar]);

        Assert.Equal(["NUQ", "SFO", "HAF", "OAK"], vm.Metars.Select(m => m.StationId));
        Assert.Equal([true, true, false, false], vm.Metars.Select(m => m.IsFavorite));
    }

    [AvaloniaFact]
    public void ToggleMetarFavorite_ReordersAndPersists()
    {
        const string position = "TEST-METAR-FAV-TOGGLE-POSITION";
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            ActiveStudentPositionKey = position,
            ActiveScenarioId = "TEST-metar-fav-toggle-scenario",
        };
        vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);
        Assert.Equal(["HAF", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));

        MetarEntry sfo = vm.Metars.Single(m => m.StationId == "SFO");
        vm.ToggleMetarFavoriteCommand.Execute(sfo);

        Assert.Equal(["SFO", "HAF", "OAK"], vm.Metars.Select(m => m.StationId));
        Assert.True(vm.Preferences.IsFavoriteMetarStation(FavoriteMetarScope.Position, position, "SFO"));

        // Toggling again unfavorites and restores plain alphabetical order.
        vm.ToggleMetarFavoriteCommand.Execute(vm.Metars.Single(m => m.StationId == "SFO"));
        Assert.Equal(["HAF", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));
        Assert.False(vm.Preferences.IsFavoriteMetarStation(FavoriteMetarScope.Position, position, "SFO"));
    }

    [AvaloniaFact]
    public void PopulateMetars_UnparseableMetar_SortsLastAndCannotBeFavorited()
    {
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            ActiveStudentPositionKey = "TEST-METAR-FAV-UNPARSEABLE-POSITION",
            ActiveScenarioId = "TEST-metar-fav-unparseable-scenario",
        };

        vm.PopulateMetars(["bad metar line x", SfoMetar, OakMetar]);

        Assert.Equal(["OAK", "SFO", null], vm.Metars.Select(m => m.StationId));
        Assert.False(vm.Metars[^1].CanFavorite);
        Assert.True(vm.Metars[0].CanFavorite);
    }

    [AvaloniaFact]
    public void PopulateMetars_NoActiveScenario_NothingCanBeFavorited()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.PopulateMetars([SfoMetar, OakMetar]);

        Assert.All(vm.Metars, m => Assert.False(m.CanFavorite));
    }

    [AvaloniaFact]
    public void ActiveScenarioChange_ReordersForTheNewStudentPositionsFavorites()
    {
        const string positionB = "TEST-METAR-FAV-SWITCH-B";
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.Preferences.SetFavoriteMetarStation(FavoriteMetarScope.Position, positionB, "SFO", true);

        vm.ActiveStudentPositionKey = "TEST-METAR-FAV-SWITCH-A";
        vm.ActiveScenarioId = "TEST-metar-fav-switch-A";
        vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);
        Assert.Equal(["HAF", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));

        vm.ActiveStudentPositionKey = positionB;
        vm.ActiveScenarioId = "TEST-metar-fav-switch-B";

        Assert.Equal(["SFO", "HAF", "OAK"], vm.Metars.Select(m => m.StationId));
    }

    [AvaloniaFact]
    public async Task FavoriteUnderOneScenario_ShowsUnderAnotherWithTheSameStudentPosition()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Config("NCT"), "sjc_app");
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);
            vm.ToggleMetarFavoriteCommand.Execute(vm.Metars.Single(m => m.StationId == "SFO"));

            Load(vm, "SB", Config("NCT"), "SJC_APP");
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);

            Assert.Equal("SJC_APP", vm.ActiveStudentPositionKey);
            Assert.Equal(["SFO", "HAF", "OAK"], vm.Metars.Select(m => m.StationId));
            Assert.True(vm.Preferences.IsFavoriteMetarStation(FavoriteMetarScope.Position, "SJC_APP", "SFO"));

            Load(vm, "SC", Config("NCT"), "OAK_GND");
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);
            Assert.Equal(["HAF", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task WithNoStudentPosition_FavoritesAreKeptPerScenario()
    {
        const string scenarioA = "TEST-METAR-NOPOS-A";
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            // As the server sends a scenario with no student position: no position display config and no callsign.
            Load(vm, scenarioA, config: null, studentPosition: null);
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);
            vm.ToggleMetarFavoriteCommand.Execute(vm.Metars.Single(m => m.StationId == "SFO"));

            Assert.Null(vm.ActiveStudentPositionKey);
            Assert.Equal(["SFO", "HAF", "OAK"], vm.Metars.Select(m => m.StationId));
            Assert.Equal(["SFO"], OldFavoritesFile.Saved("favoriteMetarStationsByScenario", scenarioA));

            Load(vm, "TEST-METAR-NOPOS-B", config: null, studentPosition: null);
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);
            Assert.Equal(["HAF", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));

            Load(vm, scenarioA, config: null, studentPosition: null);
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);
            Assert.Equal(["SFO", "HAF", "OAK"], vm.Metars.Select(m => m.StationId));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task OldPerScenarioFavorites_WithNoStudentPosition_StayUnderTheScenario()
    {
        OldFavoritesFile.Write(metars: new JsonObject { ["SC"] = new JsonArray("HAF") }, maps: new JsonObject { ["SC"] = new JsonArray("map-1") });
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();

            Load(vm, "SC", config: null, studentPosition: null);
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);

            Assert.Equal(["HAF", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));
            Assert.True(vm.Metars[0].IsFavorite);
            Assert.Equal(["HAF"], OldFavoritesFile.Saved("favoriteMetarStationsByScenario", "SC"));
            Assert.Equal(["map-1"], OldFavoritesFile.Saved("favoriteVideoMapsByScenario", "SC"));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task RecordingWithNoStudentPosition_FavoritesAreItsScenarios()
    {
        OldFavoritesFile.Write(metars: new JsonObject { ["SR"] = new JsonArray("HAF") }, maps: []);
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();
            Load(vm, "SA", Config("NCT"), "SJC_APP");

            vm.ApplyRecordingResult(new RewindResultDto(true, null, [], [], null, [], "SR", "Recorded", "OAK"));
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);

            Assert.Null(vm.ActiveStudentPositionKey);
            Assert.Equal(["HAF", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));
            Assert.True(vm.Metars[0].IsFavorite);
            Assert.Equal(["HAF"], OldFavoritesFile.Saved("favoriteMetarStationsByScenario", "SR"));
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task OldPerScenarioFavorites_AreAdoptedByTheStudentPosition_ThenDropped()
    {
        OldFavoritesFile.Write(metars: new JsonObject { ["SA"] = new JsonArray("HAF") }, maps: []);
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable store = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel vm = await ScopeTestFixture.MainAsync();

            Load(vm, "SA", Config("NCT"), "SJC_APP");
            vm.PopulateMetars([SfoMetar, OakMetar, HafMetar]);

            Assert.Equal(["HAF", "OAK", "SFO"], vm.Metars.Select(m => m.StationId));
            Assert.True(vm.Metars[0].IsFavorite);
            Assert.True(vm.Preferences.IsFavoriteMetarStation(FavoriteMetarScope.Position, "SJC_APP", "HAF"));
            JsonObject saved = JsonNode.Parse(File.ReadAllText(UserPreferences.FilePath))!.AsObject();
            Assert.Null(saved["favoriteMetarStationsByScenario"]?["SA"]);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    private static PositionDisplayConfigDto Config(string facilityId) =>
        new(
            [],
            [],
            [],
            "C44",
            new ActivePositionDto(
                Callsign: facilityId + "_44_APP",
                Name: "Sector 44",
                RadioName: null,
                Frequency: "135.100",
                FacilityId: facilityId,
                FacilityName: facilityId,
                PositionType: "Artcc",
                HandoffCode: "C44",
                EramSectorId: "44"
            ),
            3,
            NoStarsDisplay: true
        );

    private static void Load(MainViewModel vm, string scenarioId, PositionDisplayConfigDto? config, string? studentPosition) =>
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = scenarioId,
                ScenarioName = null,
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = config,
                StudentPositionCallsign = studentPosition,
                FlightStripsConfig = null,
                Aircraft = [],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
}
