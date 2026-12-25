using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Eram;
using Yaat.Sim.Data;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The <c>.scope pref</c> verbs: a Scope captures its display state as a pref set and applies one back, and save, saveas,
/// load, rename and delete work per facility through the pref-set store, each echoing once.
/// </summary>
public sealed class ScopePrefCommandTests : IDisposable
{
    private const string BadName = "Bad pref set name: x/y (1-16 of A-Z 0-9 - _)";

    private const string BarUsage = "Usage: .scope bar <hide|show>";

    private const string SaveUsage = "No pref set is active: use .scope pref saveas <name>";

    private const string PrefUsage =
        "Usage: .scope pref save | .scope pref saveas <name> | .scope pref load <name>"
        + " | .scope pref rename <old> <new> | .scope pref delete <name>";

    private static readonly ActivePositionDto Sector44 = new(
        Callsign: "OAK_44_CTR",
        Name: "Sector 44",
        RadioName: null,
        Frequency: "135.100",
        FacilityId: "ZOA",
        FacilityName: "Oakland Center",
        PositionType: "Artcc",
        HandoffCode: "C44",
        EramSectorId: "44"
    );

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-prefcmd-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ADecimalRange_RoundTripsThroughAPrefSet()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope range 0.5");
            main.RunScopeCommand(".scope pref saveas DEC");
            main.RunScopeCommand(".scope range 100");

            main.RunScopeCommand(".scope pref load dec");

            Assert.Equal(0.5, scope.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task RundownOrigin_RoundTripsThroughAPrefSet()
    {
        (_, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            Assert.Null(scope.CapturePrefSet(null).RundownOrigin);
            scope.RundownOrigin = new Point(300, 120);
            ScopePrefSet moved = scope.CapturePrefSet(null);
            scope.RundownOrigin = new Point(50, 60);

            scope.ApplyPrefSet(moved);

            Assert.Equal(new ScopePrefPoint(300, 120), moved.RundownOrigin);
            Assert.Equal(new Point(300, 120), scope.RundownOrigin);

            scope.ApplyPrefSet(moved with { RundownOrigin = null });

            Assert.Equal(new Point(8, 190), scope.RundownOrigin);

            scope.RundownOrigin = new Point(50, 60);
            scope.ApplyPrefSet(moved with { RundownOrigin = new ScopePrefPoint(double.NaN, 120) });

            Assert.Equal(new Point(8, 190), scope.RundownOrigin);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Bar_HideAndShow_SetTheFlagAndEcho_AnythingElseGivesTheUsage()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope bar hide");
            Assert.True(scope.IsBarHidden);
            Assert.Equal("Radar bar hidden", main.StatusText);

            main.RunScopeCommand(".scope bar show");
            Assert.False(scope.IsBarHidden);
            Assert.Equal("Radar bar shown", main.StatusText);

            main.RunScopeCommand(".scope bar");
            Assert.Equal(BarUsage, main.StatusText);

            main.RunScopeCommand(".scope bar up");
            Assert.Equal(BarUsage, main.StatusText);
            Assert.False(scope.IsBarHidden);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task SaveHidden_ThenShow_ThenLoad_HidesTheBarAgain()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope bar hide");
            main.RunScopeCommand(".scope pref saveas HIDDEN");
            main.RunScopeCommand(".scope bar show");

            main.RunScopeCommand(".scope pref load hidden");

            Assert.True(scope.IsBarHidden);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task ASetSavedHiddenUnderEram_LoadedUnderMixed_ShowsTheEramShowTile()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        var host = new ScopeHost { DataContext = scope };
        var window = new Window
        {
            Width = 1200,
            Height = 800,
            Content = host,
        };
        window.Show();
        try
        {
            main.RunScopeCommand(".scope profile eram");
            main.RunScopeCommand(".scope bar hide");
            main.RunScopeCommand(".scope pref saveas ERAMHID");
            main.RunScopeCommand(".scope profile mixed");

            main.RunScopeCommand(".scope pref load eramhid");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ScopeBarKind.Eram, scope.BarKind);
            Assert.True(scope.IsBarHidden);
            Assert.IsType<EramToolbarButton>(host.FindControl<ContentControl>("ShowSlot")!.Content);
            Assert.Equal(0, host.FindControl<Grid>("HostGrid")!.RowDefinitions[0].Height.Value);
        }
        finally
        {
            window.Close();
            scope.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task SaveAsThenLoad_RoundTripsEveryValue()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope range 25");
            main.RunScopeCommand(".scope brite fdb 80");
            main.RunScopeCommand(".scope db char 16");
            main.RunScopeCommand(".scope map 2 on");
            main.RunViewCommand(".view ca tear br 10 20");

            main.RunScopeCommand(".scope pref saveas SR-DAY");
            Assert.Equal(".scope pref saveas SR-DAY", main.StatusText);
            Assert.Equal("SR-DAY", scope.ActivePrefSet);

            main.RunScopeCommand(".scope range 100");
            main.RunScopeCommand(".scope brite fdb 30");
            main.RunScopeCommand(".scope db char 10");
            main.RunScopeCommand(".scope map 2 off");
            main.RunViewCommand(".view ca dock");

            main.RunScopeCommand(".scope pref load sr-day");

            Assert.Equal(".scope pref load SR-DAY", main.StatusText);
            Assert.Equal("SR-DAY", scope.ActivePrefSet);
            Assert.Equal(25, scope.RangeNm);
            Assert.Equal(80, scope.Brightness.Fdb);
            Assert.Equal(16, scope.DbSettings.CharSize);
            Assert.True(scope.MapToggles.Single(t => t.StarsId == 2).IsOn);
            Assert.Equal(new ScopePlacement(ScopeCorner.BottomRight, 10, 20), scope.FloatingViews.Single(v => v.Name == "ca").Place);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task RdbOffset_RoundTripsThroughAPrefSet_AndASetWithoutOneLoadsD180()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope rdb 90");
            main.RunScopeCommand(".scope pref saveas SR-DAY");
            main.RunScopeCommand(".scope rdb 315");

            main.RunScopeCommand(".scope pref load SR-DAY");
            Assert.Equal(ScopeRdbOffset.D90, scope.RdbOffset);

            ScopePrefSet old = Assert.IsType<ScopePrefSet>(
                JsonSerializer.Deserialize<ScopePrefSet>(
                    JsonSerializer.Serialize(scope.CapturePrefSet("OLD"), ScopePrefSet.JsonOptions).Replace("\"rdbOffset\": 90,", ""),
                    ScopePrefSet.JsonOptions
                )
            );
            Assert.Equal(180, old.RdbOffset);
            scope.ApplyPrefSet(old);
            Assert.Equal(ScopeRdbOffset.D180, scope.RdbOffset);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task SaveAs_WritesTheToolbarOrder_OnlyUnderMixed()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope profile stars");
            main.RunScopeCommand(".scope pref saveas STARS-SET");
            main.RunScopeCommand(".scope profile mixed");
            main.RunScopeCommand(".scope pref saveas MIXED-SET");

            ScopePrefSetStore store = Store();
            Assert.Empty(store.FindSet("ZOA", "STARS-SET")!.Toolbar);
            IReadOnlyList<string> mixedOrder = ScopeProfileStore.Shipped(ScopeProfileKind.Mixed).Toolbar;
            string[] everyName = [.. ScopeToolbarButtons.All.Select(ScopeToolbarButtons.NameOf)];
            Assert.Equal([.. mixedOrder, .. everyName.Except(mixedOrder)], store.FindSet("ZOA", "MIXED-SET")!.Toolbar);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_ClosesUnnamedViews()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas BASE");

            main.RunViewCommand(".view ca on");
            Assert.True(scope.IsViewOpen("ca"));

            main.RunScopeCommand(".scope pref load BASE");

            Assert.False(scope.IsViewOpen("ca"));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_SetNamingAMissingMap_LoadsTheRest_AndSaysHowMany()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas TWO");
            ScopePrefSetStore store = Store();
            store.SaveSet("ZOA", store.FindSet("ZOA", "TWO")! with { Maps = [2, 999] });
            main.RunScopeCommand(".scope map 2 off");

            main.RunScopeCommand(".scope pref load TWO");

            Assert.Equal(".scope pref load TWO (1 map not on this Radar)", main.StatusText);
            Assert.True(scope.MapToggles.Single(t => t.StarsId == 2).IsOn);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_WhileWaitingForSeed_HoldsTheMaps_AndTheyWinOverTheSeed()
    {
        (MainViewModel saver, ScopeViewModel saverScope) = await SeededScopeAsync();
        try
        {
            saver.RunScopeCommand(".scope range 25");
            saver.RunScopeCommand(".scope map 2 off");
            saver.RunScopeCommand(".scope map 31 on");
            saver.RunScopeCommand(".scope pref saveas HOLD");
        }
        finally
        {
            saverScope.Dispose();
        }

        MainViewModel main = await MainAsync();
        main.SetActivePositionFromServer(EramConfig());
        using var scope = new ScopeViewModel(main, Store(), profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        Assert.True(scope.IsWaitingForMapSource);

        main.RunScopeCommand(".scope pref load HOLD");

        Assert.Equal(".scope pref load HOLD (its maps apply once the Radar's maps load)", main.StatusText);

        SeedSource(main, 40.0, -100.0, "m2");

        Assert.False(scope.IsWaitingForMapSource);
        Assert.Equal(25, scope.RangeNm);
        Assert.Equal((37.62, -122.38), (scope.CenterLat, scope.CenterLon));
        Assert.True(scope.MapToggles.Single(t => t.StarsId == 31).IsOn);
        Assert.False(scope.MapToggles.Single(t => t.StarsId == 2).IsOn);
    }

    [AvaloniaFact]
    public async Task NoStore_SaysPrefSetsAreUnavailable()
    {
        MainViewModel main = await MainAsync();
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;

        main.RunScopeCommand(".scope pref saveas SR");

        Assert.Equal("Pref sets are not available", main.StatusText);
        Assert.Null(scope.ActivePrefSet);
    }

    [AvaloniaFact]
    public async Task NoFacility_SaysPrefSetsNeedAnActivePosition_AndLeavesTheState()
    {
        MainViewModel main = await MainAsync();
        using var scope = new ScopeViewModel(main, Store(), profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        Assert.Null(scope.Viewer.EramFacilityId);

        main.RunScopeCommand(".scope pref load SR");

        Assert.Equal("No facility: pref sets need an active position", main.StatusText);
        Assert.Null(scope.ActivePrefSet);
        Assert.Equal(ScopeViewModel.DefaultRangeNm, scope.RangeNm);
    }

    [AvaloniaFact]
    public async Task SaveAs_ATakenName_SaysItExists()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope range 25");
            main.RunScopeCommand(".scope pref saveas SR-DAY");
            main.RunScopeCommand(".scope range 100");
            main.RunScopeCommand(".scope pref saveas sr-day");

            Assert.Equal("Pref set exists: SR-DAY", main.StatusText);
            Assert.Equal(25, Store().FindSet("ZOA", "SR-DAY")!.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task SaveAs_WithTooManyParts_GivesTheUsage()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas a b c");

            Assert.Equal(PrefUsage, main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task SaveAs_WithABadName_SaysWhatANameIs()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas x/y");

            Assert.Equal(BadName, main.StatusText);
            Assert.Null(scope.ActivePrefSet);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_AnUnknownSet_SaysSo_AndKeepsTheState()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope range 25");

            main.RunScopeCommand(".scope pref load nosuch");

            Assert.Equal("Unknown pref set: nosuch", main.StatusText);
            Assert.Equal(25, scope.RangeNm);
            Assert.Null(scope.ActivePrefSet);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Rename_ToATakenName_SaysItExists()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas ONE");
            main.RunScopeCommand(".scope range 50");
            main.RunScopeCommand(".scope pref saveas TWO");

            main.RunScopeCommand(".scope pref rename ONE TWO");

            Assert.Equal("Pref set exists: TWO", main.StatusText);
            Assert.Equal("TWO", scope.ActivePrefSet);
            Assert.Equal(300, Store().FindSet("ZOA", "ONE")!.RangeNm);
            Assert.Equal(50, Store().FindSet("ZOA", "TWO")!.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Delete_AnUnknownSet_SaysSo()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref delete nosuch");

            Assert.Equal("Unknown pref set: nosuch", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Save_WithNoActiveSet_SaysHowToNameOne()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref save");

            Assert.Equal(SaveUsage, main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Rename_MovesTheActiveName()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas OLD");

            main.RunScopeCommand(".scope pref rename OLD NEW");

            Assert.Equal(".scope pref rename OLD NEW", main.StatusText);
            Assert.Equal("NEW", scope.ActivePrefSet);
            Assert.Null(Store().FindSet("ZOA", "OLD"));
            Assert.NotNull(Store().FindSet("ZOA", "NEW"));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Delete_ClearsTheActiveName()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas GONE");

            main.RunScopeCommand(".scope pref delete GONE");

            Assert.Equal(".scope pref delete GONE", main.StatusText);
            Assert.Null(scope.ActivePrefSet);
            Assert.Null(Store().FindSet("ZOA", "GONE"));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_NeverWritesThePreferences()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            UserPreferences prefs = main.Preferences;
            prefs.SetShowAtpa(true);
            int charSize = prefs.RadarDatablockFontSize == 16 ? 20 : 16;
            main.RunScopeCommand($".scope db atpa {(prefs.ShowAtpa ? "off" : "on")}");
            main.RunScopeCommand($".scope db char {charSize}");
            main.RunScopeCommand(".scope pref saveas EURO-SET");

            main.RunScopeCommand(".scope db atpa on");
            main.RunScopeCommand(".scope db char 10");
            bool showAtpa = prefs.ShowAtpa;
            int fontSize = prefs.RadarDatablockFontSize;
            byte[] before = File.ReadAllBytes(UserPreferences.FilePath);

            main.RunScopeCommand(".scope pref load EURO-SET");

            Assert.False(scope.DbSettings.Atpa);
            Assert.Equal(charSize, scope.DbSettings.CharSize);
            Assert.Equal(showAtpa, prefs.ShowAtpa);
            Assert.Equal(fontSize, prefs.RadarDatablockFontSize);
            Assert.Equal(before, File.ReadAllBytes(UserPreferences.FilePath));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_LeavesDwellLocksAlone_AndTheFileHoldsNone()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            scope.ToggleDwellLock("UAL238");
            main.RunScopeCommand(".scope pref saveas FIRST");
            main.RunScopeCommand(".scope pref saveas SECOND");

            main.RunScopeCommand(".scope pref load SECOND");

            Assert.Contains("UAL238", scope.DataBlockState.DwellLockedCallsigns);
            Assert.DoesNotContain("UAL238", File.ReadAllText(Path.Combine(_root, "prefsets", "ZOA.json")));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_ASetsTemplateId_IsIgnored()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { Extra = RetiredTemplateId("nope") });

            main.RunScopeCommand(".scope pref load BAD");

            // The seeded scope runs the ERAM profile (an ERAM sector), and the set was saved from it.
            Assert.Equal(ScopeProfileKind.Eram, scope.ProfileKind);
            Assert.Equal(ScopeTemplates.EramId, scope.TemplateId);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_OfAnOldSetWithTemplateEuroScope_SwitchesToStarsWithTheEuroScopeDatablock()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { Kind = "eram", Extra = RetiredTemplateId("euroscope") });

            main.RunScopeCommand(".scope pref load BAD");

            Assert.Equal(ScopeProfileKind.Stars, main.ScopeProfile);
            Assert.Equal(ScopeDatablockKind.EuroScope, main.ScopeDatablock);
            Assert.Equal(ScopeProfileKind.Stars, scope.ProfileKind);
            Assert.Equal(ScopeTemplates.EuroScopeId, scope.TemplateId);
            Assert.EndsWith("; Radar datablock EUROSCOPE", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task SaveAgain_DropsTheRetiredTemplateId()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { Extra = RetiredTemplateId("euroscope") });
            main.RunScopeCommand(".scope pref load BAD");

            main.RunScopeCommand(".scope pref save");

            Assert.Equal(".scope pref save", main.StatusText);
            Assert.Null(Store().FindSet("ZOA", "BAD")!.Extra?.GetValueOrDefault("templateId"));
            Assert.DoesNotContain("templateId", File.ReadAllText(Path.Combine(_root, "prefsets", "ZOA.json")), StringComparison.Ordinal);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_AnOutOfRangeCharSize_KeepsTheCurrentSize()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { Db = set.Db with { CharSize = 99 } });
            main.RunScopeCommand(".scope db char 16");

            main.RunScopeCommand(".scope pref load BAD");

            Assert.Equal(16, scope.DbSettings.CharSize);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_ARangeOfZero_KeepsTheCurrentRange()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { RangeNm = 0 });
            main.RunScopeCommand(".scope range 30");

            main.RunScopeCommand(".scope pref load BAD");

            Assert.Equal(30, scope.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_ARangeAboveTheMaximum_KeepsTheCurrentRange()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { RangeNm = 1301 });
            main.RunScopeCommand(".scope range 30");

            main.RunScopeCommand(".scope pref load BAD");

            Assert.Equal(30, scope.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_ANoCentreOfZeros_KeepsTheCurrentCentre()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { CenterLat = 0, CenterLon = 0 });

            main.RunScopeCommand(".scope pref load BAD");

            Assert.Equal((37.62, -122.38), (scope.CenterLat, scope.CenterLon));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_AnOutOfRangeBriteValue_KeepsTheCurrentValue()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { Brightness = new Dictionary<string, int> { ["fdb"] = 101 } });
            main.RunScopeCommand(".scope brite fdb 80");

            main.RunScopeCommand(".scope pref load BAD");

            Assert.Equal(80, scope.Brightness.Fdb);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_AnOlderSetWithoutLst_OpensLstAt75()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            // A set saved before LST existed carries no "lst" key.
            SaveBroken(main, set => set with { Brightness = new Dictionary<string, int> { ["fdb"] = 70 } });

            main.RunScopeCommand(".scope pref load BAD");

            Assert.Equal(70, scope.Brightness.Fdb);
            Assert.Equal(75, scope.Brightness.Lst);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_AnUnknownBriteGroup_LeavesTheBrightnessAlone()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            SaveBroken(main, set => set with { Brightness = new Dictionary<string, int> { ["nope"] = 50 } });
            ScopeBrightness before = scope.Brightness;

            main.RunScopeCommand(".scope pref load BAD");

            Assert.Equal(before, scope.Brightness);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_ASetHoldingANullViewPlace_AppliesTheRest()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas NULLS");
            ScopePrefSetStore store = Store();
            store.SaveSet("ZOA", store.FindSet("ZOA", "NULLS")! with { RangeNm = 25, ViewPlaces = [null!] });
            main.RunScopeCommand(".scope range 100");

            main.RunScopeCommand(".scope pref load NULLS");

            Assert.Equal(".scope pref load NULLS", main.StatusText);
            Assert.Equal(25, scope.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_ANegativeViewOffset_ClampsToZero()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas NEG");
            ScopePrefSetStore store = Store();
            store.SaveSet(
                "ZOA",
                store.FindSet("ZOA", "NEG")! with
                {
                    OpenViews = ["ssa", "ca"],
                    ViewPlaces = [new ScopePrefView("ssa", "tl", 8, 8), new ScopePrefView("ca", "br", -5, -5)],
                }
            );

            main.RunScopeCommand(".scope pref load NEG");

            Assert.Equal(new ScopePlacement(ScopeCorner.BottomRight, 0, 0), scope.FloatingViews.Single(v => v.Name == "ca").Place);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_SetNamingTwoMissingMaps_SaysMaps()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas TWO");
            ScopePrefSetStore store = Store();
            store.SaveSet("ZOA", store.FindSet("ZOA", "TWO")! with { Maps = [998, 999] });

            main.RunScopeCommand(".scope pref load TWO");

            Assert.Equal(".scope pref load TWO (2 maps not on this Radar)", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Load_WhileWaiting_WithASourceOfNoMaps_AppliesTheRangeAndLeavesTheMapsEmpty()
    {
        (MainViewModel saver, ScopeViewModel saverScope) = await SeededScopeAsync();
        try
        {
            saver.RunScopeCommand(".scope range 25");
            saver.RunScopeCommand(".scope pref saveas HOLD");
        }
        finally
        {
            saverScope.Dispose();
        }

        MainViewModel main = await MainAsync();
        main.SetActivePositionFromServer(EramConfig());
        using var scope = new ScopeViewModel(main, Store(), profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        main.RunScopeCommand(".scope pref load HOLD");
        Assert.Equal(".scope pref load HOLD (its maps apply once the Radar's maps load)", main.StatusText);

        main.ScopeMaps.ApplyVideoMapsDtoForTesting(
            new FacilityVideoMapsDto("ZOA", "NCT", [new StarsAreaDto("A", "Area A", 40.0, -100.0, 60, [])], [], []),
            null,
            null
        );

        Assert.False(scope.IsWaitingForMapSource);
        Assert.Empty(scope.MapToggles);
        Assert.Empty(scope.VideoMaps);
        Assert.Equal(25, scope.RangeNm);
    }

    [AvaloniaFact]
    public async Task SaveAs_WhenTheStoreCannotWrite_SaysWhy()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas FIRST");

            using (new FileStream(Path.Combine(_root, "prefsets", "ZOA.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                main.RunScopeCommand(".scope pref saveas SECOND");
            }

            Assert.StartsWith("Could not save pref sets: ", main.StatusText);
            Assert.Equal("FIRST", scope.ActivePrefSet);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task BarePrefAndAnUnknownSubverb_GiveTheUsage()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref");
            Assert.Equal(PrefUsage, main.StatusText);

            main.RunScopeCommand(".scope pref bogus");
            Assert.Equal(PrefUsage, main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Rename_OfAMissingOldName_SaysUnknown()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref rename NOSUCH NEW");

            Assert.Equal("Unknown pref set: NOSUCH", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Rename_ToABadNewName_SaysWhatANameIs()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        try
        {
            main.RunScopeCommand(".scope pref saveas OLD");

            main.RunScopeCommand(".scope pref rename OLD x/y");

            Assert.Equal(BadName, main.StatusText);
            Assert.Equal("OLD", scope.ActivePrefSet);
            Assert.NotNull(Store().FindSet("ZOA", "OLD"));
        }
        finally
        {
            scope.Dispose();
        }
    }

    /// <summary>Saves the scope's state as BAD, then replaces that set in the store with <paramref name="change"/>'s result.</summary>
    private void SaveBroken(MainViewModel main, Func<ScopePrefSet, ScopePrefSet> change)
    {
        main.RunScopeCommand(".scope pref saveas BAD");
        ScopePrefSetStore store = Store();
        store.SaveSet("ZOA", change(store.FindSet("ZOA", "BAD")!));
    }

    /// <summary>A set's unknown fields holding the retired <c>templateId</c> key with <paramref name="id"/>.</summary>
    private static Dictionary<string, JsonElement> RetiredTemplateId(string id) => new() { ["templateId"] = JsonSerializer.SerializeToElement(id) };

    private static PositionDisplayConfigDto EramConfig() => new([], [], [], "C44", Sector44, 3, NoStarsDisplay: true);

    private static VideoMapData Map(string id) => new() { MapId = id, Lines = [] };

    /// <summary>
    /// Loads the Scope's map source as a scenario load does: maps 31, 2 and 10 (in that list order), centred at
    /// <paramref name="lat"/>/<paramref name="lon"/>. <paramref name="cachedMaps"/> go in the video-map cache, so they draw
    /// once turned on; every map starts off.
    /// </summary>
    private static void SeedSource(MainViewModel main, double lat, double lon, params string[] cachedMaps)
    {
        foreach (string id in cachedMaps)
        {
            main.CacheVideoMapForTesting(Map(id));
        }

        main.ScopeMaps.ApplyVideoMapsDtoForTesting(Facility(lat, lon), null, null);
    }

    /// <summary>A facility with maps 31, 2 and 10 (in that list order) and one STARS area at <paramref name="lat"/>/<paramref name="lon"/>.</summary>
    private static FacilityVideoMapsDto Facility(double lat, double lon) =>
        new("ZOA", "NCT", [new StarsAreaDto("A", "Area A", lat, lon, 60, [])], [MapInfo(31), MapInfo(2), MapInfo(10)], []);

    private static VideoMapInfoDto MapInfo(int starsId) =>
        new($"m{starsId}", $"Map {starsId}", $"MAP{starsId}", [], "A", starsId, AlwaysVisible: false, TdmOnly: false);

    /// <summary>
    /// A seeded scope with set HOLD saved at 25 NM, 37.62/-122.38, with map 31 on, then moved off it (50 NM, 39/-110, map 2
    /// on), and a load of the map source begun; returns the load's token.
    /// </summary>
    private async Task<(MainViewModel Main, ScopeViewModel Scope, int Load)> MidLoadAfterLeavingHoldAsync()
    {
        (MainViewModel main, ScopeViewModel scope) = await SeededScopeAsync();
        main.RunScopeCommand(".scope range 25");
        main.RunScopeCommand(".scope map 2 off");
        main.RunScopeCommand(".scope map 31 on");
        main.RunScopeCommand(".scope pref saveas HOLD");
        main.RunScopeCommand(".scope range 50");
        main.RunScopeCommand(".scope map 31 off");
        main.RunScopeCommand(".scope map 2 on");
        scope.CenterLat = 39.0;
        scope.CenterLon = -110.0;
        return (main, scope, main.ScopeMaps.BeginLoadForTesting());
    }

    [AvaloniaFact]
    public async Task PrefSaveAs_MidLoad_SavesTheHeldMapsRangeAndCentre()
    {
        (MainViewModel main, ScopeViewModel scope, _) = await MidLoadAfterLeavingHoldAsync();
        try
        {
            main.RunScopeCommand(".scope pref load HOLD");
            Assert.Equal(50, scope.RangeNm);

            main.RunScopeCommand(".scope pref saveas X");

            ScopePrefSet saved = Store().FindSet("ZOA", "X")!;
            Assert.Equal(25, saved.RangeNm);
            Assert.Equal((37.62, -122.38), (saved.CenterLat, saved.CenterLon));
            Assert.Equal([31], saved.Maps);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task PrefLoad_MidLoad_AppliesAfterTheReseed()
    {
        (MainViewModel main, ScopeViewModel scope, int load) = await MidLoadAfterLeavingHoldAsync();
        try
        {
            main.RunScopeCommand(".scope pref load HOLD");
            Assert.Equal(".scope pref load HOLD (its maps apply once the Radar's maps load)", main.StatusText);
            Assert.Equal(50, scope.RangeNm);

            main.ScopeMaps.FinishLoadForTesting(load, Facility(38.0, -121.0), null);

            Assert.Equal(25, scope.RangeNm);
            Assert.Equal((37.62, -122.38), (scope.CenterLat, scope.CenterLon));
            Assert.Equal([31], scope.MapToggles.Where(t => t.IsOn).Select(t => t.StarsId));
            Assert.Equal("HOLD", scope.ActivePrefSet);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task PrefLoad_MidLoad_ThatEndsWithNoMaps_AppliesAgainstTheCurrentToggles()
    {
        (MainViewModel main, ScopeViewModel scope, int load) = await MidLoadAfterLeavingHoldAsync();
        try
        {
            main.RunScopeCommand(".scope pref load HOLD");
            Assert.Equal(50, scope.RangeNm);

            main.ScopeMaps.FinishLoadForTesting(load, null, null);

            Assert.False(scope.IsWaitingForMapSource);
            Assert.Equal(25, scope.RangeNm);
            Assert.Equal((37.62, -122.38), (scope.CenterLat, scope.CenterLon));
            Assert.Equal([31], scope.MapToggles.Where(t => t.IsOn).Select(t => t.StarsId));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task PrefLoad_MidLoad_ThenClear_KeepsTheSetForTheNextSeed()
    {
        (MainViewModel main, ScopeViewModel scope, int load) = await MidLoadAfterLeavingHoldAsync();
        try
        {
            main.RunScopeCommand(".scope pref load HOLD");

            main.ScopeMaps.Clear();
            main.ScopeMaps.FinishLoadForTesting(load, Facility(38.0, -121.0), null);

            Assert.Equal(50, scope.RangeNm);
            Assert.Empty(scope.MapToggles);

            SeedSource(main, 38.0, -121.0);

            Assert.Equal(25, scope.RangeNm);
            Assert.Equal((37.62, -122.38), (scope.CenterLat, scope.CenterLon));
            Assert.Equal([31], scope.MapToggles.Where(t => t.IsOn).Select(t => t.StarsId));
        }
        finally
        {
            scope.Dispose();
        }
    }

    /// <summary>A scope on the ERAM profile at ZOA with maps 31, 2 and 10, map 2 on, at 37.62/-122.38 and 300 NM.</summary>
    private async Task<(MainViewModel Main, ScopeViewModel Scope)> SeededScopeAsync()
    {
        MainViewModel main = await MainAsync();
        main.SetActivePositionFromServer(EramConfig());
        SeedSource(main, 37.62, -122.38, "m2");
        var scope = new ScopeViewModel(main, Store(), profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        scope.SetMapOn(2, true);
        return (main, scope);
    }

    private ScopePrefSetStore Store() => new(_root, AppLog.CreateLogger<ScopePrefSetStore>());
}
