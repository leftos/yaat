using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The scope's current ERAM GeoMap: the first of the map source's GeoMaps until one is chosen by id (an unknown id falls
/// back to the first), drawn in its video-map order while the profile is ERAM; the STARS and Mixed profiles, and an ERAM
/// profile with no GeoMaps, draw the on toggles as before.
/// </summary>
public class ScopeViewModelEramGeoMapTests
{
    private static readonly JsonSerializerOptions CaseInsensitiveJson = new() { PropertyNameCaseInsensitive = true };

    // ZOA's "TDM MAP" (TDM-only), the first map of ZOAHI.
    private const string TdmMapId = "01HA7QZJ0G6TG3Y03JYAQ6RSF9";

    internal static readonly ArtccConfigRoot Zoa = JsonSerializer.Deserialize<ArtccConfigRoot>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "zoa.json")),
        CaseInsensitiveJson
    )!;

    internal static List<EramGeoMapConfig> GeoMaps => Zoa.Facility.EramConfiguration!.GeoMaps;

    internal static EramGeoMapConfig GeoMap(string name) => GeoMaps.Single(g => g.Name == name);

    // ZOAHI's and ZOALOW's maps, each once.
    private static IEnumerable<string> GeoMapMapIds => GeoMap("ZOAHI").VideoMapIds.Union(GeoMap("ZOALOW").VideoMapIds);

    private static VideoMapInfoDto MapInfo(int starsId) => new($"m{starsId}", $"Map {starsId}", $"MAP{starsId}", [], "A", starsId, false, false);

    internal static VideoMapInfoDto ZoaInfo(string id)
    {
        VideoMapConfig map = Zoa.VideoMaps.Single(m => m.Id == id);
        return new(map.Id, map.Name, map.ShortName, [], map.StarsBrightnessCategory, map.StarsId, false, map.TdmOnly);
    }

    /// <summary>A FAT-like facility with STARS maps 2 and 10, carrying ZOA's GeoMaps when <paramref name="withGeoMaps"/> is set.</summary>
    private static FacilityVideoMapsDto Facility(bool withGeoMaps) =>
        new FacilityVideoMapsDto("ZOA", "FAT", [new StarsAreaDto("A", "Area A", 36.776, -119.718, 60, [])], [MapInfo(2), MapInfo(10)], []) with
        {
            EramGeoMaps = withGeoMaps ? GeoMaps : [],
            EramGeoMapVideoMaps = withGeoMaps ? [.. GeoMapMapIds.Select(ZoaInfo)] : [],
        };

    /// <summary>A scope over the facility with every map cached and STARS maps 2 and 10 on.</summary>
    internal static ScopeViewModel OpenScope(bool withGeoMaps)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        foreach (string id in GeoMapMapIds.Append("m2").Append("m10"))
        {
            main.CacheVideoMapForTesting(new VideoMapData { MapId = id, Lines = [] });
        }

        main.ScopeMaps.ApplyVideoMapsDtoForTesting(Facility(withGeoMaps), null, null);
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        scope.SetMapOn(2, true);
        scope.SetMapOn(10, true);
        return scope;
    }

    private static List<string> Drawn(ScopeViewModel scope) => [.. scope.VideoMaps.Select(m => m.MapId)];

    [AvaloniaFact]
    public void EramProfile_DrawsTheFirstGeoMap_InItsVideoMapOrder()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);

        scope.ProfileKind = ScopeProfileKind.Eram;

        Assert.Equal("ZOAHI", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(GeoMap("ZOAHI").VideoMapIds, Drawn(scope));
        Assert.Contains(TdmMapId, scope.TdmOnlyMapIds);
    }

    [AvaloniaFact]
    public void SetEramGeoMap_DrawsThatGeoMap_AndAnUnknownIdFallsBackToTheFirst()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;
        var changed = new List<string?>();
        scope.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        scope.SetEramGeoMap(GeoMap("ZOALOW").Id);

        Assert.Equal("ZOALOW", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(GeoMap("ZOALOW").VideoMapIds, Drawn(scope));
        Assert.Contains(nameof(ScopeViewModel.CurrentEramGeoMap), changed);

        scope.SetEramGeoMap("nope");

        Assert.Equal("ZOAHI", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(GeoMap("ZOAHI").VideoMapIds, Drawn(scope));
    }

    [AvaloniaFact]
    public void StarsProfile_DrawsTheOnToggles_AsWithoutGeoMaps_AndEramRedrawsTheGeoMap()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        using ScopeViewModel plain = OpenScope(withGeoMaps: false);

        Assert.Equal(ScopeProfileKind.Stars, scope.ProfileKind);
        Assert.Equal(["m2", "m10"], Drawn(plain));
        Assert.Equal(Drawn(plain), Drawn(scope));

        scope.ProfileKind = ScopeProfileKind.Eram;
        Assert.Equal(GeoMap("ZOAHI").VideoMapIds, Drawn(scope));

        scope.ProfileKind = ScopeProfileKind.Stars;
        Assert.Equal(Drawn(plain), Drawn(scope));

        scope.ProfileKind = ScopeProfileKind.Eram;
        Assert.Equal(GeoMap("ZOAHI").VideoMapIds, Drawn(scope));
    }

    [AvaloniaFact]
    public void EramProfile_WithNoGeoMaps_DrawsTheOnToggles()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: false);

        scope.ProfileKind = ScopeProfileKind.Eram;

        Assert.Null(scope.CurrentEramGeoMap);
        Assert.Equal(["m2", "m10"], Drawn(scope));
    }

    [AvaloniaFact]
    public void CapturedSet_CarriesTheChosenGeoMapId_AndRoundTripsThroughTheStoreJson()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.SetEramGeoMap(GeoMap("ZOALOW").Id);

        ScopePrefSet set = scope.CapturePrefSet("ENROUTE");
        ScopePrefSet loaded = JsonSerializer.Deserialize<ScopePrefSet>(
            JsonSerializer.Serialize(set, ScopePrefSet.JsonOptions),
            ScopePrefSet.JsonOptions
        )!;

        Assert.Equal(GeoMap("ZOALOW").Id, set.EramGeoMap);
        Assert.Equal(GeoMap("ZOALOW").Id, loaded.EramGeoMap);
    }

    [AvaloniaFact]
    public void AppliedSet_ChoosesItsGeoMap_AndOneWithoutAGeoMapReturnsToTheFirst()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;
        ScopePrefSet set = scope.CapturePrefSet("ENROUTE");

        scope.ApplyPrefSet(set with { EramGeoMap = GeoMap("ZOALOW").Id });
        Assert.Equal("ZOALOW", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(GeoMap("ZOALOW").VideoMapIds, Drawn(scope));

        scope.ApplyPrefSet(set with { EramGeoMap = null });
        Assert.Equal("ZOAHI", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(GeoMap("ZOAHI").VideoMapIds, Drawn(scope));
    }

    [AvaloniaFact]
    public void CapturedSet_WhileASetIsHeldForTheSeed_CarriesTheHeldSetsGeoMap()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        Assert.True(scope.IsWaitingForMapSource);

        scope.ApplyPrefSet(scope.CapturePrefSet("ENROUTE") with { EramGeoMap = GeoMap("ZOALOW").Id });

        Assert.Equal(GeoMap("ZOALOW").Id, scope.CapturePrefSet("ENROUTE").EramGeoMap);
    }

    [AvaloniaFact]
    public void ClearedMapSource_DropsTheCurrentGeoMap_AndItsDrawnMaps()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;
        var changed = new List<string?>();
        scope.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        scope.Main.ScopeMaps.Clear();
        Dispatcher.UIThread.RunJobs();

        Assert.Null(scope.CurrentEramGeoMap);
        Assert.Contains(nameof(ScopeViewModel.CurrentEramGeoMap), changed);
        Assert.Empty(scope.VideoMaps);
    }

    [AvaloniaFact]
    public void ReloadAfterAClear_ResolvesTheChosenGeoMapAgain()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;
        scope.SetEramGeoMap(GeoMap("ZOALOW").Id);
        scope.Main.ScopeMaps.Clear();
        Dispatcher.UIThread.RunJobs();

        // Clear empties the video-map cache; a real reload downloads the maps into it again.
        foreach (string id in GeoMapMapIds)
        {
            scope.Main.CacheVideoMapForTesting(new VideoMapData { MapId = id, Lines = [] });
        }

        scope.Main.ScopeMaps.ApplyVideoMapsDtoForTesting(Facility(withGeoMaps: true), null, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("ZOALOW", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(GeoMap("ZOALOW").VideoMapIds, Drawn(scope));
    }

    [AvaloniaFact]
    public void MixedProfile_WithGeoMaps_DrawsTheOnToggles()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);

        scope.ProfileKind = ScopeProfileKind.Mixed;

        Assert.Equal(["m2", "m10"], Drawn(scope));
    }

    [AvaloniaFact]
    public void ToggleEramFilter_TwiceLeavesItOff()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;

        scope.ToggleEramFilter(3);
        Assert.Equal(1UL << 3, scope.EramActiveFilters);
        Assert.True(scope.IsEramFilterOn(3));

        scope.ToggleEramFilter(3);
        Assert.Equal(0UL, scope.EramActiveFilters);
        Assert.False(scope.IsEramFilterOn(3));
    }

    [AvaloniaFact]
    public void ToggleEramFilter_OutsideOneToForty_Throws()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);

        Assert.Throws<ArgumentOutOfRangeException>(() => scope.ToggleEramFilter(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.ToggleEramFilter(41));
    }

    [AvaloniaFact]
    public void EramDrawFilters_IsNullUnderStarsAndMixed_AndTheActiveFiltersUnderEramWithAGeoMap()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ToggleEramFilter(2);
        var changed = new List<string?>();
        scope.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Null(scope.EramDrawFilters);

        scope.ProfileKind = ScopeProfileKind.Mixed;
        Assert.Null(scope.EramDrawFilters);

        scope.ProfileKind = ScopeProfileKind.Eram;
        Assert.Equal(scope.EramActiveFilters, scope.EramDrawFilters);
        Assert.Equal(1UL << 2, scope.EramDrawFilters);
        Assert.Contains(nameof(ScopeViewModel.EramDrawFilters), changed);

        changed.Clear();
        scope.ToggleEramFilter(5);
        Assert.Equal((1UL << 2) | (1UL << 5), scope.EramDrawFilters);
        Assert.Contains(nameof(ScopeViewModel.EramDrawFilters), changed);
    }

    [AvaloniaFact]
    public void EramBcgBrightness_IsTwelveForEveryBcg_OnAFreshScope()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);

        Assert.Equal(Enumerable.Repeat(12, 40), scope.EramBcgBrightness);
        Assert.Equal(12, scope.EramBcgBrightnessOf(40));
    }

    [AvaloniaFact]
    public void SetEramBcgBrightness_OutsideItsRanges_Throws()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);

        Assert.Throws<ArgumentOutOfRangeException>(() => scope.SetEramBcgBrightness(0, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.SetEramBcgBrightness(41, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.SetEramBcgBrightness(1, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.SetEramBcgBrightness(1, 101));
    }

    [AvaloniaFact]
    public void EramDrawBcgBrightness_IsNullUnderStarsAndMixed_AndTheBcgValuesUnderEramWithAGeoMap()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.SetEramBcgBrightness(3, 40);
        var changed = new List<string?>();
        scope.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Null(scope.EramDrawBcgBrightness);

        scope.ProfileKind = ScopeProfileKind.Mixed;
        Assert.Null(scope.EramDrawBcgBrightness);

        scope.ProfileKind = ScopeProfileKind.Eram;
        Assert.Equal(scope.EramBcgBrightness, scope.EramDrawBcgBrightness);
        Assert.Equal(40, scope.EramDrawBcgBrightness![2]);
        Assert.Contains(nameof(ScopeViewModel.EramDrawBcgBrightness), changed);

        changed.Clear();
        scope.SetEramBcgBrightness(5, 0);
        Assert.Equal(0, scope.EramDrawBcgBrightness![4]);
        Assert.Contains(nameof(ScopeViewModel.EramBcgBrightness), changed);
        Assert.Contains(nameof(ScopeViewModel.EramDrawBcgBrightness), changed);
    }

    [AvaloniaFact]
    public void CapturedSet_WritesTheOnFiltersAscending_AndLeavesTheKeyOutWithNoneOn()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;

        string none = JsonSerializer.Serialize(scope.CapturePrefSet("ENROUTE"), ScopePrefSet.JsonOptions);
        scope.ToggleEramFilter(21);
        scope.ToggleEramFilter(2);
        ScopePrefSet set = scope.CapturePrefSet("ENROUTE");
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(set, ScopePrefSet.JsonOptions));

        Assert.Equal([2, 21], set.EramMapFilters);
        Assert.Equal([2, 21], json.RootElement.GetProperty("eramMapFilters").EnumerateArray().Select(e => e.GetInt32()));
        Assert.False(JsonDocument.Parse(none).RootElement.TryGetProperty("eramMapFilters", out _));
    }

    [AvaloniaFact]
    public void AppliedSet_TurnsOnExactlyItsFilters_AndOneWithoutThemTurnsAllOff()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;
        ScopePrefSet set = scope.CapturePrefSet("ENROUTE");
        scope.ToggleEramFilter(7);

        scope.ApplyPrefSet(set with { EramMapFilters = [2, 21] });
        Assert.Equal((1UL << 2) | (1UL << 21), scope.EramActiveFilters);

        scope.ApplyPrefSet(set with { EramMapFilters = null });
        Assert.Equal(0UL, scope.EramActiveFilters);
    }

    [AvaloniaFact]
    public void CapturedSet_LeavesTheBcgBrightnessOutWhileEveryBcgIsTwelve_AndRoundTripsItOtherwise()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;

        ScopePrefSet none = scope.CapturePrefSet("ENROUTE");
        scope.SetEramBcgBrightness(1, 50);
        scope.SetEramBcgBrightness(40, 0);
        ScopePrefSet set = scope.CapturePrefSet("ENROUTE");
        IReadOnlyList<int> saved = scope.EramBcgBrightness;
        scope.ResetEramBcgBrightness();

        scope.ApplyPrefSet(set);

        Assert.Null(none.EramBcgBrightness);
        Assert.Equal(saved, set.EramBcgBrightness);
        Assert.Equal(saved, scope.EramBcgBrightness);
    }

    [AvaloniaFact]
    public void AppliedSet_ClampsTheBcgValues_PadsMissingOnesWithTwelve_AndIgnoresEntriesPastForty()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        ScopePrefSet set = scope.CapturePrefSet("ENROUTE");

        scope.ApplyPrefSet(set with { EramBcgBrightness = [50, 200, -3] });
        Assert.Equal([50, 100, 0, .. Enumerable.Repeat(12, 37)], scope.EramBcgBrightness);

        scope.ApplyPrefSet(set with { EramBcgBrightness = [.. Enumerable.Repeat(30, 40), 90, 90, 90, 90, 90] });
        Assert.Equal(Enumerable.Repeat(30, 40), scope.EramBcgBrightness);

        scope.ApplyPrefSet(set with { EramBcgBrightness = null });
        Assert.Equal(Enumerable.Repeat(12, 40), scope.EramBcgBrightness);
    }

    [AvaloniaFact]
    public void AppliedSet_WithBcgValuesOutsideZeroToHundred_ClampsThem()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);

        scope.ApplyPrefSet(scope.CapturePrefSet("ENROUTE") with { EramBcgBrightness = [500, -7] });

        Assert.Equal([100, 0, .. Enumerable.Repeat(12, 38)], scope.EramBcgBrightness);
    }

    [AvaloniaFact]
    public void ResetToDefaults_ClearsTheFilters()
    {
        using ScopeViewModel scope = OpenScope(withGeoMaps: true);
        scope.ProfileKind = ScopeProfileKind.Eram;
        scope.ToggleEramFilter(4);

        scope.SetSettingsKey(null);

        Assert.Equal(0UL, scope.EramActiveFilters);
    }

    [AvaloniaFact]
    public void CapturedSet_WhileASetIsHeldForTheSeed_CarriesTheHeldSetsFilters()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        Assert.True(scope.IsWaitingForMapSource);

        scope.ApplyPrefSet(scope.CapturePrefSet("ENROUTE") with { EramMapFilters = [3] });

        Assert.Equal([3], scope.CapturePrefSet("ENROUTE").EramMapFilters);
    }

    [AvaloniaFact]
    public void CapturedSet_WhileASetIsHeldForTheSeed_CarriesTheLiveFilters()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        Assert.True(scope.IsWaitingForMapSource);

        scope.ApplyPrefSet(scope.CapturePrefSet("ENROUTE") with { EramMapFilters = [2] });
        scope.ToggleEramFilter(5);

        Assert.Equal([2, 5], scope.CapturePrefSet("ENROUTE").EramMapFilters);
    }
}
