using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// YAAT-3814: the Radar's keys CRC binds that YAAT lacked. On STARS Ctrl+F4 (LLL), Ctrl+F9 (RR), Ctrl+F11 (WX) and Ins (PREF)
/// make CRC's command pending with its prompt: RR sets the range ring spacing (2, 5, 10 or 20), WX A and C turn the weather on
/// and off, PREF loads a pref set by name, and what YAAT has no function for answers NOT SUPPORTED. Home and Ctrl+F6 type
/// <c>.CONTACTME </c> and <c>.FP </c> on STARS and ERAM: .CONTACTME answers NOT SUPPORTED, .FP opens the flight plan editor.
/// ERAM's Shift+F2 and Shift+F7 type QD and WR: QD runs CRC's altitude limits or altimeter request (YAAT-4058), WR runs
/// CRC's weather request (YAAT-4056), and Ctrl+PgUp and Ctrl+PgDn move the caret to the previous and next field.
/// </summary>
public sealed class Yaat3814ScopeKeyParityTests : IDisposable
{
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

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-3814-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static async Task<(MainViewModel Main, ScopeViewModel Scope)> ScopeAsync(ScopeProfileKind profile)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = profile;
        scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;
        scope.EramEntrySender = _ => throw new InvalidOperationException("no ERAM entry is sent");
        return (main, scope);
    }

    private static async Task EnterAsync(ScopeViewModel scope)
    {
        Assert.True(scope.ExecuteEntry());
        await scope.LastEntryRun;
    }

    private static void AssertError(ScopeViewModel scope, string message, string echo)
    {
        Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
        Assert.Equal(message, scope.EntryResponse?.Message);
        Assert.Equal(echo, scope.EntryResponse?.Echo);
    }

    /// <summary>Ctrl+F9 and Ins, CRC's RR and PREF keys, draw their prompt on a STARS Scope, the entry then empty.</summary>
    [AvaloniaTheory]
    [InlineData(Key.F9, KeyModifiers.Control, "RR")]
    [InlineData(Key.Insert, KeyModifiers.None, "PREF")]
    public async Task ADcbPromptKey_DrawsCrcsPrompt(Key key, KeyModifiers modifiers, string prompt)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            Assert.True(scope.TypeEntryText("AB"));

            Assert.True(scope.RunKeyAction(key, modifiers));

            Assert.Equal("", scope.EntryText);
            Assert.Equal([prompt, "_"], scope.EntryPreviewLines);
            Assert.False(scope.IsBarSpinnerLatched);
        }
    }

    /// <summary>LLL has no YAAT function: whatever is typed after it, Enter answers NOT SUPPORTED.</summary>
    [AvaloniaTheory]
    [InlineData("3")]
    [InlineData("")]
    public async Task Lll_AnswersNotSupported(string typed)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.F4, KeyModifiers.Control));
            scope.TypeEntryText(typed);

            await EnterAsync(scope);

            AssertError(scope, StarsErrorText.NotSupported, $"LLL {typed}".TrimEnd());
        }
    }

    /// <summary>RR with 2, 5, 10 or 20 sets the range ring spacing, as .scope rr size does.</summary>
    [AvaloniaTheory]
    [InlineData("5", 5)]
    [InlineData("20", 20)]
    public async Task Rr_WithASpacingCrcTakes_SetsIt(string typed, int spacingNm)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            scope.RangeRingSizeNm = 10;
            Assert.True(scope.RunKeyAction(Key.F9, KeyModifiers.Control));
            Assert.True(scope.TypeEntryText(typed));

            await EnterAsync(scope);

            Assert.Equal(spacingNm, scope.RangeRingSizeNm);
            Assert.Null(scope.EntryResponse);
            Assert.Null(scope.EntryKey);
        }
    }

    /// <summary>RR refuses 15 (which YAAT's RR spinner offers but CRC does not) and anything else as FORMAT.</summary>
    [AvaloniaTheory]
    [InlineData("15")]
    [InlineData("3")]
    [InlineData("")]
    public async Task Rr_WithAnyOtherSpacing_AnswersFormat(string typed)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            scope.RangeRingSizeNm = 10;
            Assert.True(scope.RunKeyAction(Key.F9, KeyModifiers.Control));
            scope.TypeEntryText(typed);

            await EnterAsync(scope);

            AssertError(scope, StarsErrorText.Format, $"RR {typed}".TrimEnd());
            Assert.Equal(10, scope.RangeRingSizeNm);
        }
    }

    /// <summary>WX A turns the weather on and WX C turns it off.</summary>
    [AvaloniaTheory]
    [InlineData("A", true)]
    [InlineData("C", false)]
    public async Task Wx_AllOrClear_TurnsTheWeatherOnOrOff(string typed, bool on)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            scope.ShowWeather = !on;
            Assert.True(scope.StartKeyEntry(Key.F11, KeyModifiers.Control));
            Assert.True(scope.TypeEntryText(typed));

            await EnterAsync(scope);

            Assert.Equal(on, scope.ShowWeather);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>A WX level (1-6, with E or I) has no YAAT function; anything else is FORMAT.</summary>
    [AvaloniaTheory]
    [InlineData("3", StarsErrorText.NotSupported)]
    [InlineData("6I", StarsErrorText.NotSupported)]
    [InlineData("7", StarsErrorText.Format)]
    [InlineData("", StarsErrorText.Format)]
    public async Task Wx_ALevelOrOtherText_IsRefused(string typed, string answer)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            scope.ShowWeather = false;
            Assert.True(scope.StartKeyEntry(Key.F11, KeyModifiers.Control));
            scope.TypeEntryText(typed);

            await EnterAsync(scope);

            AssertError(scope, answer, $"WX {typed}".TrimEnd());
            Assert.False(scope.ShowWeather);
        }
    }

    // A STARS Scope with a pref-set store and an active position, holding the pref sets WEST and EAST, EAST the active one.
    private async Task<(MainViewModel Main, ScopeViewModel Scope)> PrefScopeAsync()
    {
        MainViewModel main = await MainAsync();
        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "C44", Sector44, 3, NoStarsDisplay: true));
        var scope = new ScopeViewModel(
            main,
            new ScopePrefSetStore(_root, AppLog.CreateLogger<ScopePrefSetStore>()),
            null,
            ScopePrefSetStore.PrimarySlot
        );
        main.OpenScope = scope;
        scope.ProfileKind = ScopeProfileKind.Stars;
        scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;
        main.RunScopeCommand(".scope pref saveas WEST");
        main.RunScopeCommand(".scope pref saveas EAST");
        Assert.Equal("EAST", scope.ActivePrefSet);
        return (main, scope);
    }

    /// <summary>PREF with a set's name loads that set, as .scope pref load does.</summary>
    [AvaloniaFact]
    public async Task Pref_WithASetsName_LoadsIt()
    {
        (_, ScopeViewModel scope) = await PrefScopeAsync();
        using (scope)
        {
            Assert.True(scope.RunKeyAction(Key.Insert, KeyModifiers.None));
            Assert.True(scope.TypeEntryText("west"));

            await EnterAsync(scope);

            Assert.Equal("WEST", scope.ActivePrefSet);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>PREF by number has no YAAT function, and a name no set has is ILL PREFSET; the active set stays.</summary>
    [AvaloniaTheory]
    [InlineData("2", StarsErrorText.NotSupported)]
    [InlineData("NORTH", StarsErrorText.IllegalPrefSet)]
    public async Task Pref_ByNumberOrAnUnknownName_IsRefused(string typed, string answer)
    {
        (_, ScopeViewModel scope) = await PrefScopeAsync();
        using (scope)
        {
            Assert.True(scope.RunKeyAction(Key.Insert, KeyModifiers.None));
            Assert.True(scope.TypeEntryText(typed));

            await EnterAsync(scope);

            AssertError(scope, answer, $"PREF {typed}");
            Assert.Equal("EAST", scope.ActivePrefSet);
        }
    }

    /// <summary>
    /// Home types .CONTACTME as text, on STARS and ERAM alike; YAAT has no contact-me message, so Enter answers NOT SUPPORTED
    /// on STARS and CRC's NOT ADAPTED on ERAM.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Stars, StarsErrorText.NotSupported)]
    [InlineData(ScopeProfileKind.Eram, "NOT ADAPTED")]
    public async Task Home_TypesContactMe_AndEnterAnswersEachLayoutsRefusal(ScopeProfileKind profile, string answer)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(profile);
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.Home, KeyModifiers.None));

            Assert.Equal(".CONTACTME ", scope.EntryText);
            Assert.Null(scope.EntryKey);

            await EnterAsync(scope);

            AssertError(scope, answer, ".CONTACTME");
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>Ctrl+F6 types .FP as text, on STARS and ERAM alike.</summary>
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Stars)]
    [InlineData(ScopeProfileKind.Eram)]
    public async Task CtrlF6_TypesFp(ScopeProfileKind profile)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(profile);
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.F6, KeyModifiers.Control));

            Assert.Equal(".FP ", scope.EntryText);
            Assert.Null(scope.EntryKey);
        }
    }

    /// <summary>.FP with a callsign opens that aircraft's flight plan editor, as Ctrl+click on its track does.</summary>
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Stars)]
    [InlineData(ScopeProfileKind.Eram)]
    public async Task Fp_WithACallsign_OpensTheFlightPlanEditor(ScopeProfileKind profile)
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(profile);
        using (scope)
        {
            try
            {
                AddAircraft(main, "UAL1", 5000);
                Assert.True(scope.StartKeyEntry(Key.F6, KeyModifiers.Control));
                Assert.True(scope.TypeEntryText("UAL1"));

                await EnterAsync(scope);

                Assert.Equal("UAL1 - Flight Plan", FlightPlanEditorManager.OpenEditor?.Title);
                Assert.Null(scope.LastSentEntryText);
            }
            finally
            {
                FlightPlanEditorManager.Close();
            }
        }
    }

    /// <summary>.FP with no callsign opens the selected aircraft's flight plan.</summary>
    [AvaloniaFact]
    public async Task Fp_Bare_OpensTheSelectedAircraftsFlightPlan()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            try
            {
                AircraftModel ac = AddAircraft(main, "DAL2", 5000);
                main.SelectedAircraft = ac;
                Assert.True(scope.StartKeyEntry(Key.F6, KeyModifiers.Control));

                await EnterAsync(scope);

                Assert.Equal("DAL2 - Flight Plan", FlightPlanEditorManager.OpenEditor?.Title);
            }
            finally
            {
                FlightPlanEditorManager.Close();
            }
        }
    }

    /// <summary>.FP with a callsign no aircraft has answers NO FLIGHT on STARS, FLID NOT STORED on ERAM, and opens nothing.</summary>
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Stars, StarsErrorText.NoFlight)]
    [InlineData(ScopeProfileKind.Eram, "FLID NOT STORED")]
    public async Task Fp_WithAnUnknownCallsign_AnswersNoFlight(ScopeProfileKind profile, string answer)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(profile);
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.F6, KeyModifiers.Control));
            Assert.True(scope.TypeEntryText("NOPE1"));

            await EnterAsync(scope);

            AssertError(scope, answer, ".FP NOPE1");
            Assert.Null(FlightPlanEditorManager.OpenEditor);
        }
    }

    /// <summary>
    /// ERAM's Shift+F2 types QD, which Enter runs on the Scope (YAAT-4058): altitude limits set both blocks, and a station-shaped
    /// argument such as UAL1 is CRC's altimeter request.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("100B230", "MODIFIED ALT LIMITS")]
    [InlineData("UAL1", "ALTIMETER REQ")]
    public async Task OnEram_ShiftF2_TypesQd_AndEnterRunsIt(string typed, string detail)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Eram);
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.Shift));
            Assert.Equal("QD ", scope.EntryText);
            Assert.True(scope.TypeEntryText(typed));

            await EnterAsync(scope);

            Assert.Equal(ScopeResponseKind.Accept, scope.EntryResponse?.Kind);
            Assert.Equal([detail], scope.EntryResponse!.Detail);
        }
    }

    /// <summary>ERAM's Shift+F7 types WR, which Enter runs as CRC's weather request on the Scope (YAAT-4056), sending nothing.</summary>
    [AvaloniaFact]
    public async Task OnEram_ShiftF7_TypesWr_AndEnterRequestsTheStation()
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Eram);
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.F7, KeyModifiers.Shift));
            Assert.Equal("WR ", scope.EntryText);
            Assert.True(scope.TypeEntryText("OAK"));

            await EnterAsync(scope);

            Assert.Equal(ScopeResponseKind.Accept, scope.EntryResponse?.Kind);
            Assert.Equal(["WEATHER STAT REQ"], scope.EntryResponse!.Detail);
            Assert.Equal(["KOAK"], scope.EramWeatherReports);
        }
    }

    /// <summary>On STARS, QD and WR read no STARS entry: Enter keeps the Scope's FormatMessage and sends nothing.</summary>
    [AvaloniaTheory]
    [InlineData("QD UAL1")]
    [InlineData("WR UAL1")]
    public async Task OnStars_QdAndWr_ReadNoEntry_AndKeepFormatMessage(string typed)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            Assert.True(scope.TypeEntryText(typed));

            await EnterAsync(scope);

            AssertError(scope, ScopeViewModel.FormatMessage, typed);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>.FP with the wrong word count keeps STARS's FORMAT and answers CRC's ".FP FORMAT" on the ERAM path.</summary>
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Stars, ".FP UAL1 EXTRA", "FORMAT")]
    [InlineData(ScopeProfileKind.Stars, ".FP", "FORMAT")]
    [InlineData(ScopeProfileKind.Eram, ".FP UAL1 EXTRA", ".FP FORMAT")]
    [InlineData(ScopeProfileKind.Eram, ".FP", ".FP FORMAT")]
    public async Task Fp_WithTheWrongWordCount_AnswersEachPathsFormat(ScopeProfileKind profile, string typed, string answer)
    {
        (_, ScopeViewModel scope) = await ScopeAsync(profile);
        using (scope)
        {
            Assert.True(scope.TypeEntryText(typed));

            await EnterAsync(scope);

            AssertError(scope, answer, typed);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>With an active position whose facility id can name no pref-set folder, PREF answers ILL PREFSET.</summary>
    [AvaloniaFact]
    public async Task Pref_WithAnUnsafeFacility_AnswersIllPrefSet()
    {
        MainViewModel main = await MainAsync();
        ActivePositionDto unsafeFacility = Sector44 with { FacilityId = "Z/OA" };
        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "C44", unsafeFacility, 3, NoStarsDisplay: true));
        var store = new ScopePrefSetStore(_root, AppLog.CreateLogger<ScopePrefSetStore>());
        var scope = new ScopeViewModel(main, store, null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;
            Assert.Equal("Z/OA", scope.Viewer.EramFacilityId);
            Assert.True(scope.RunKeyAction(Key.Insert, KeyModifiers.None));
            Assert.True(scope.TypeEntryText("WEST"));

            await EnterAsync(scope);

            AssertError(scope, StarsErrorText.IllegalPrefSet, "PREF WEST");
        }
    }
}
