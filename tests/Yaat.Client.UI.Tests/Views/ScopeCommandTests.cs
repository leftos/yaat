using System.Globalization;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The <c>.scope</c> dot commands: <c>.scope range</c> and <c>.scope profile</c> act on the open YAAT Scope and echo
/// themselves in the status line; the toolbar runs the same commands.
/// </summary>
public class ScopeCommandTests
{
    private const string Usage =
        "Usage: .scope range <0.125-256> | .scope brite <group> <value>"
        + " | .scope map <id> <on|off> | .scope db <item> <value>"
        + " | .scope pref <save|saveas|load|rename|delete> | .scope profile <stars|eram|mixed> | .scope datablock <default|euroscope>"
        + " | .scope others <full|partial> | .scope auto | .scope vector <0|0.5|1|1.5|2|2.5|3|4|8|own|all|auto> | .scope hist <0-10|auto>"
        + " | .scope rings <jring|cone> <size> <callsign> | .scope rings <dri5|dri3> <callsign> | .scope rings clear [callsign]"
        + " | .scope tdm <on|off> | .scope ptl <callsign> | .scope ptl clear [callsign]"
        + " | .scope lens <on|off> | .scope lens path <on|off|callsign> | .scope lens <queue|checkin> <on|off>"
        + " | .scope mva <on|off> | .scope lock <on|off> | .scope center"
        + " | .scope rr <on|off|place|center> | .scope rr size <2|5|10|15|20> | .scope wx <on|off> | .scope fix <on|off>"
        + " | .scope dcnf <off|snap|free> | .scope bar <hide|show> | .scope rdb <45|90|135|180|225|270|315> | .scope declutter <0-3>";

    private const string RdbUsage = "Usage: .scope rdb <45|90|135|180|225|270|315>";

    private const string DeclutterUsage = "Usage: .scope declutter <0-3>";

    private const string VectorUsage = "Usage: .scope vector <0|0.5|1|1.5|2|2.5|3|4|8|auto> | .scope vector <own|all>";

    private const string BriteUsage =
        "Usage: .scope brite <group> <value>: mapa, mapb, targets, fdb, alerts, hist, vector, rings, lens, lst, text 0-100;"
        + " bcg1-bcg40 0-100; line4 -20-0; dwell 0-20 | .scope brite default";

    [AvaloniaFact]
    public async Task Profile_SwitchesTheProfileAndItsTemplate_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope profile eram");

            Assert.Equal(ScopeProfileKind.Eram, main.ScopeProfile);
            Assert.Equal(ScopeProfileKind.Eram, scope.ProfileKind);
            Assert.Equal("eram", scope.TemplateId);
            Assert.Equal("Radar profile ERAM", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Others_PinsTheLevel_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope others FULL");

            Assert.Equal(ScopeProfile.OthersFull, scope.Pins.OthersLevel);
            Assert.Equal(ScopeProfile.OthersFull, scope.EffectiveBand.OthersLevel);
            Assert.Equal("Radar others FULL (pinned)", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Auto_ClearsThePins_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope others full");

            main.RunScopeCommand(".scope auto");

            Assert.Equal(ScopeBandPins.None, scope.Pins);
            Assert.Equal("Radar AUTO", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Auto_WithExtraWords_SaysTheUsage_AndClearsNothing()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope others full");

            main.RunScopeCommand(".scope auto now");

            Assert.Equal("Usage: .scope auto", main.StatusText);
            Assert.Equal(ScopeBandPins.None with { OthersLevel = ScopeProfile.OthersFull }, scope.Pins);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope others half")]
    [InlineData(".scope others")]
    [InlineData(".scope others full now")]
    public async Task Others_BadWordOrArity_SaysTheUsage_AndPinsNothing(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(command);

            Assert.Equal("Usage: .scope others <full|partial>", main.StatusText);
            Assert.Equal(ScopeBandPins.None, scope.Pins);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(0.5)]
    [InlineData(2.5)]
    public async Task Vector_PinsTheHalfMinuteLengths_AndEchoes(double minutes)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand($".scope vector {minutes.ToString(CultureInfo.InvariantCulture)}");

            Assert.Equal(minutes, scope.Pins.VectorMin);
            Assert.Equal(minutes, scope.EffectiveBand.VectorMin);
            Assert.Equal($"Radar vector {minutes.ToString(CultureInfo.InvariantCulture)} MIN (pinned)", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData("5")]
    [InlineData("0,5")]
    [InlineData("-1")]
    [InlineData("1e0")]
    [InlineData("+1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public async Task Vector_OffTheGrid_IsRefusedWithTheAllowedValues(string minutes)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            scope.PinVectorMin(1);
            main.StatusText = "";

            main.RunScopeCommand($".scope vector {minutes}");

            Assert.Equal(VectorUsage, main.StatusText);
            Assert.Equal(1, scope.Pins.VectorMin);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope profile wx", "Unknown Radar profile 'wx'")]
    [InlineData(".scope profile", "Usage: .scope profile <stars|eram|mixed>")]
    public async Task Profile_BadIdOrArity_SaysSo_AndKeepsTheProfile(string command, string expected)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(command);

            Assert.Equal(expected, main.StatusText);
            Assert.Null(main.ScopeProfile);
            Assert.Equal(ScopeProfileKind.Stars, scope.ProfileKind);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Range_SetsTheRange_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope range 25");

            Assert.Equal(25, scope.RangeNm);
            Assert.Equal(".scope range 25", main.StatusText);

            main.RunScopeCommand(".SCOPE RANGE 30");
            Assert.Equal(30, scope.RangeNm);
            Assert.Equal(".scope range 30", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Range_AcceptsItsBounds()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope range 1");
            Assert.Equal(1, scope.RangeNm);
            main.RunScopeCommand(".scope range 256");
            Assert.Equal(256, scope.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    /// <summary>A decimal range sets as typed, and the RANGE readout shows it with no trailing zeros.</summary>
    [AvaloniaTheory]
    [InlineData("12.5", 12.5, "12.5")]
    [InlineData("0.5", 0.5, "0.5")]
    [InlineData("40", 40, "40")]
    public async Task Range_TakesADecimal_AndTheReadoutShowsItAsStored(string value, double rangeNm, string readout)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand($".scope range {value}");

            Assert.Equal(rangeNm, scope.RangeNm);
            Assert.Equal(readout, scope.SpinnerValue(ScopeToolbarButtons.Find(ScopeButtonId.Range)!));
        }
        finally
        {
            scope.Dispose();
        }
    }

    /// <summary>A RANGE step keeps a decimal range's fraction: 12.5 steps to 13.5.</summary>
    [AvaloniaFact]
    public async Task StepRange_KeepsADecimalRange()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope range 12.5");

            scope.StepRange(1);

            Assert.Equal(13.5, scope.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData("0")]
    [InlineData("0.1")]
    [InlineData("257")]
    [InlineData("abc")]
    [InlineData("nan")]
    [InlineData("NaN")]
    public async Task Range_OutOfBoundsOrNotANumber_GivesTheUsage_AndLeavesTheRange(string value)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            double before = scope.RangeNm;

            main.RunScopeCommand($".scope range {value}");

            Assert.Equal("Usage: .scope range <0.125-256>", main.StatusText);
            Assert.Equal(before, scope.RangeNm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope template eram")]
    [InlineData(".scope template")]
    [InlineData(".scope template mixed extra")]
    public async Task Template_IsRetired_AndChangesNothing(string typed)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            string before = scope.TemplateId;
            ScopeProfileKind kind = scope.ProfileKind;
            ScopeProfileKind? room = main.ScopeProfile;

            main.RunScopeCommand(typed);

            Assert.Equal("retired: use .scope profile", main.StatusText);
            Assert.Equal(before, scope.TemplateId);
            Assert.Equal(kind, scope.ProfileKind);
            Assert.Equal(room, main.ScopeProfile);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Brite_SetsTheGroup_AndEchoesInLowercase()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope brite fdb 85");
            Assert.Equal(85, scope.Brightness.Fdb);
            Assert.Equal(".scope brite fdb 85", main.StatusText);

            main.RunScopeCommand(".SCOPE BRITE DWELL 0");
            Assert.Equal(0, scope.Brightness.Dwell);
            Assert.Equal(".scope brite dwell 0", main.StatusText);

            main.RunScopeCommand(".scope brite line4 -20");
            Assert.Equal(-20, scope.Brightness.Line4);
            Assert.Equal(".scope brite line4 -20", main.StatusText);

            main.RunScopeCommand(".scope brite lst 40");
            Assert.Equal(40, scope.Brightness.Lst);
            Assert.Equal(".scope brite lst 40", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Rdb_SetsTheOffset_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            Assert.Equal(ScopeRdbOffset.D180, scope.RdbOffset);

            main.RunScopeCommand(".scope rdb 90");

            Assert.Equal(ScopeRdbOffset.D90, scope.RdbOffset);
            Assert.Equal(".scope rdb 90", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope rdb")]
    [InlineData(".scope rdb 0")]
    [InlineData(".scope rdb 100")]
    [InlineData(".scope rdb 360")]
    [InlineData(".scope rdb d90")]
    [InlineData(".scope rdb 90 135")]
    public async Task Rdb_AnythingButAnOffset_GivesTheUsage_AndLeavesTheOffset(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(command);

            Assert.Equal(RdbUsage, main.StatusText);
            Assert.Equal(ScopeRdbOffset.D180, scope.RdbOffset);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Declutter_SetsTheLevel_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            Assert.Equal(0, scope.DeclutterLevel);

            main.RunScopeCommand(".scope declutter 2");

            Assert.Equal(2, scope.DeclutterLevel);
            Assert.Equal("DECLUTTER 2", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope declutter")]
    [InlineData(".scope declutter 4")]
    [InlineData(".scope declutter -1")]
    [InlineData(".scope declutter x")]
    [InlineData(".scope declutter 1 2")]
    public async Task Declutter_AnythingButALevel_GivesTheUsage_AndLeavesTheLevel(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(command);

            Assert.Equal(DeclutterUsage, main.StatusText);
            Assert.Equal(0, scope.DeclutterLevel);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope brite default")]
    [InlineData(".SCOPE BRITE DEFAULT")]
    public async Task BriteDefault_ResetsEveryGroupToItsDefault_AndEchoes(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            foreach (ScopeBrightnessGroup group in ScopeBrightness.Groups)
            {
                scope.SetBrightness(group.Name, group.Min);
            }

            Assert.NotEqual(ScopeBrightness.Default, scope.Brightness);

            main.RunScopeCommand(command);

            Assert.Equal(ScopeBrightness.Default, scope.Brightness);
            Assert.Equal(".scope brite default", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope brite fdb 101")]
    [InlineData(".scope brite line4 1")]
    [InlineData(".scope brite dwell 21")]
    [InlineData(".scope brite mapa -5")]
    [InlineData(".scope brite wx 50")]
    [InlineData(".scope brite fdb")]
    [InlineData(".scope brite")]
    [InlineData(".scope brite fdb 8.5")]
    [InlineData(".scope brite fdb 50 60")]
    [InlineData(".scope brite default 50")]
    public async Task Brite_OutOfRangeUnknownOrMalformed_GivesTheBriteUsage_AndLeavesTheState(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            ScopeBrightness before = scope.Brightness;

            main.RunScopeCommand(command);

            Assert.Equal(BriteUsage, main.StatusText);
            Assert.Equal(before, scope.Brightness);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task BriteBcg_SetsThatBcg_AndEchoesInLowercase()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope brite bcg23 40");
            Assert.Equal(40, scope.EramBcgBrightnessOf(23));
            Assert.Equal(".scope brite bcg23 40", main.StatusText);

            main.RunScopeCommand(".SCOPE BRITE BCG1 0");
            Assert.Equal(0, scope.EramBcgBrightnessOf(1));
            Assert.Equal(".scope brite bcg1 0", main.StatusText);
            Assert.Equal(ScopeViewModel.DefaultEramBcgBrightness, scope.EramBcgBrightnessOf(2));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope brite bcg0 40")]
    [InlineData(".scope brite bcg41 40")]
    [InlineData(".scope brite bcg1 101")]
    [InlineData(".scope brite bcg1 -1")]
    [InlineData(".scope brite bcg 40")]
    [InlineData(".scope brite bcg1")]
    public async Task BriteBcg_OutOfRangeOrMalformed_GivesTheBriteUsage_AndLeavesTheBcgs(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            IReadOnlyList<int> before = scope.EramBcgBrightness;

            main.RunScopeCommand(command);

            Assert.Equal(BriteUsage, main.StatusText);
            Assert.Equal(before, scope.EramBcgBrightness);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task BriteDefault_ResetsTheEramDisplayBrightnessToCrcsDefaults()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            scope.StepEramBrightness(EramBcg.PairedTarget, -3);
            scope.StepEramBrightness(EramBcg.Portal, 2);
            Assert.NotEqual(EramBrightness.Default, scope.EramBrightness);

            main.RunScopeCommand(".scope brite default");

            Assert.Equal(EramBrightness.Default, scope.EramBrightness);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task BriteDefault_ResetsEveryBcgToTwelve()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            scope.SetEramBcgBrightness(5, 50);
            scope.SetEramBcgBrightness(40, 0);

            main.RunScopeCommand(".scope brite default");

            Assert.Equal(Enumerable.Repeat(ScopeViewModel.DefaultEramBcgBrightness, ScopeViewModel.MaxEramBcg), scope.EramBcgBrightness);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task WithNoOtherScope_RangeActsOnThePrimaryScope()
    {
        MainViewModel main = await MainAsync();

        main.RunScopeCommand(".scope range 25");

        Assert.Equal(25, main.PrimaryScope.RangeNm);
        Assert.Equal(".scope range 25", main.StatusText);
    }

    [AvaloniaFact]
    public async Task ScopeAlone_OrAnotherVerb_GivesTheUsage()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope");
            Assert.Equal(Usage, main.StatusText);

            main.StatusText = "";
            main.RunScopeCommand(".scope zoom 5");
            Assert.Equal(Usage, main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    private const string MapUsage = "Usage: .scope map <id> <on|off> | .scope map clear";

    private const string DbUsage = "Usage: .scope db <4thline|dwell|atpa|alertcones|monitorcones|caring|satcomm> <on|off> | .scope db char <8-24>";

    /// <summary>A Scope seeded from a loaded map source with maps 2 and 10, every map off.</summary>
    private static async Task<(MainViewModel Main, ScopeViewModel Scope)> OpenScopeWithMapsAsync()
    {
        MainViewModel main = await MainAsync();
        main.ScopeMaps.ApplyVideoMapsDtoForTesting(
            new FacilityVideoMapsDto("ZOA", "NCT", [new StarsAreaDto("A", "Area A", 37.62, -122.38, 60, [])], [MapInfo(2), MapInfo(10)], []),
            null,
            null
        );
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        return (main, scope);
    }

    private static VideoMapInfoDto MapInfo(int starsId) =>
        new($"m{starsId}", $"Map {starsId}", $"MAP{starsId}", [], "A", starsId, AlwaysVisible: false, TdmOnly: false);

    [AvaloniaFact]
    public async Task Map_OnAndOff_SetsTheToggle_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeWithMapsAsync();
        try
        {
            main.RunScopeCommand(".scope map 10 on");
            Assert.Equal(".scope map 10 on", main.StatusText);
            Assert.Equal([false, true], scope.MapToggles.Select(t => t.IsOn));

            main.RunScopeCommand(".SCOPE MAP 10 OFF");
            Assert.Equal(".scope map 10 off", main.StatusText);
            Assert.All(scope.MapToggles, t => Assert.False(t.IsOn));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Map_UnknownId_SaysSo()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeWithMapsAsync();
        try
        {
            main.RunScopeCommand(".scope map 99 on");

            Assert.Equal("Unknown video map: 99", main.StatusText);
            Assert.All(scope.MapToggles, t => Assert.False(t.IsOn));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Map_Clear_TurnsEveryToggleOff_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeWithMapsAsync();
        try
        {
            main.RunScopeCommand(".scope map 2 on");
            main.RunScopeCommand(".scope map 10 on");

            main.RunScopeCommand(".scope map clear");

            Assert.Equal(".scope map clear", main.StatusText);
            Assert.All(scope.MapToggles, t => Assert.False(t.IsOn));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope map 10")]
    [InlineData(".scope map 10 maybe")]
    [InlineData(".scope map")]
    [InlineData(".scope map 10 on off")]
    public async Task Map_WithoutAStateWordOrMalformed_GivesTheMapUsage(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeWithMapsAsync();
        try
        {
            main.RunScopeCommand(command);

            Assert.Equal(MapUsage, main.StatusText);
            Assert.All(scope.MapToggles, t => Assert.False(t.IsOn));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope db atpa off", "atpa")]
    [InlineData(".scope db alertcones off", "alertcones")]
    [InlineData(".scope db monitorcones off", "monitorcones")]
    [InlineData(".scope db caring off", "caring")]
    [InlineData(".scope db satcomm off", "satcomm")]
    [InlineData(".scope db 4thline off", "4thline")]
    [InlineData(".SCOPE DB DWELL OFF", "dwell")]
    public async Task Db_ToggleOff_SetsItsSetting_AndEchoesInLowercase(string command, string item)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            ScopeDbSettings before = scope.DbSettings with
            {
                Atpa = true,
                AtpaAlertCones = true,
                AtpaMonitorCones = true,
                EramCaRing = true,
                SatComm = true,
            };
            scope.DbSettings = before;

            main.RunScopeCommand(command);

            Assert.Equal($".scope db {item} off", main.StatusText);
            ScopeDbSettings expected = item switch
            {
                "atpa" => before with { Atpa = false },
                "alertcones" => before with { AtpaAlertCones = false },
                "monitorcones" => before with { AtpaMonitorCones = false },
                "caring" => before with { EramCaRing = false },
                "satcomm" => before with { SatComm = false },
                "4thline" => before with { Line4 = false },
                _ => before with { HoverDwell = false },
            };
            Assert.Equal(expected, scope.DbSettings);

            main.RunScopeCommand($".scope db {item} on");
            Assert.Equal($".scope db {item} on", main.StatusText);
            Assert.Equal(before, scope.DbSettings);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Db_SatComm_SurvivesAPrefSetCaptureAndApply()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope db satcomm on");
            ScopePrefSet saved = scope.CapturePrefSet("SAT");
            main.RunScopeCommand(".scope db satcomm off");

            scope.ApplyPrefSet(saved);

            Assert.True(saved.Db.SatComm);
            Assert.True(scope.DbSettings.SatComm);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Db_Char_SetsTheSize_AndEchoes()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunScopeCommand(".scope db char 16");

            Assert.Equal(".scope db char 16", main.StatusText);
            Assert.Equal(16, scope.DbSettings.CharSize);

            main.RunScopeCommand(".scope db char 8");
            Assert.Equal(8, scope.DbSettings.CharSize);
            main.RunScopeCommand(".scope db char 24");
            Assert.Equal(24, scope.DbSettings.CharSize);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope db char 7")]
    [InlineData(".scope db char 25")]
    [InlineData(".scope db char x")]
    [InlineData(".scope db char")]
    [InlineData(".scope db atpa maybe")]
    [InlineData(".scope db atpa")]
    [InlineData(".scope db")]
    public async Task Db_BadValueOrArity_GivesTheDbUsage_AndLeavesTheSettings(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            ScopeDbSettings before = scope.DbSettings;

            main.RunScopeCommand(command);

            Assert.Equal(DbUsage, main.StatusText);
            Assert.Equal(before, scope.DbSettings);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope db ldr 2", "ldr")]
    [InlineData(".scope db ldrdir 9", "ldrdir")]
    [InlineData(".scope db cwt on", "cwt")]
    [InlineData(".scope db reqalt on", "reqalt")]
    [InlineData(".scope db portal on", "portal")]
    [InlineData(".scope db wx on", "wx")]
    public async Task Db_UnbuiltOrUnknownItem_SaysSo(string command, string item)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            ScopeDbSettings before = scope.DbSettings;

            main.RunScopeCommand(command);

            Assert.Equal($"Unknown Radar DB item: {item}", main.StatusText);
            Assert.Equal(before, scope.DbSettings);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".scope map clear")]
    [InlineData(".scope db char 16")]
    public async Task WithNoOtherScope_MapAndDbActOnThePrimaryScope(string command)
    {
        MainViewModel main = await MainAsync();

        main.RunScopeCommand(command);

        Assert.Same(main.PrimaryScope, main.OpenScope);
        Assert.Equal(command, main.StatusText);
    }

    [AvaloniaFact]
    public async Task Tearoff_IsNoVerb_AndGivesTheUsage()
    {
        MainViewModel main = await MainAsync();

        main.RunScopeCommand(".scope tearoff range tl 10 10");

        Assert.Equal(Usage, main.StatusText);
    }

    /// <summary>A usage line typed into the Scope entry is the preview's error, as CRC shows what it refused.</summary>
    [AvaloniaFact]
    public async Task AnEntryUsageError_ShowsInTheErrorKind()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            scope.ProfileKind = ScopeProfileKind.Eram;

            Assert.True(scope.TypeEntryText(".scope nosuchverb"));
            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            ScopeEntryResponse? response = scope.EntryResponse;
            Assert.NotNull(response);
            Assert.Equal(ScopeResponseKind.Error, response.Kind);
            Assert.StartsWith("Usage: .scope", response.Message, StringComparison.Ordinal);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task TypedRange_ThroughTheCommandLine_ChangesTheRange()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.CommandText = ".scope range 30";
            await main.SendCommandCommand.ExecuteAsync(null);

            Assert.Equal(30, scope.RangeNm);
            Assert.Equal(".scope range 30", main.StatusText);

            // ".scopes" is no .scope command: it leaves the range alone and falls through to the unknown-command line.
            main.CommandText = ".scopes range 5";
            await main.SendCommandCommand.ExecuteAsync(null);
            Assert.Equal(30, scope.RangeNm);
            Assert.Equal("Unknown command or alias: .scopes", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }
}
