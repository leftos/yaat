using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// YAAT-3813: only a key starts a STARS key command. A key (End for MIN, F7 MULTIFUNC, F3 INIT, F2 RP, ...) makes its command
/// pending, as CRC's StartCommand does: the preview draws the command's prompt (CRC's PromptLines word) and the entry holds only
/// the parameters typed after it, so Backspace never deletes the prompt and Esc cancels the command. Typed, the same word is
/// plain text (CRC's implied entry): a click on a track never becomes the command's track pick.
/// </summary>
public class Yaat3813ScopeKeyStartedEntryTests
{
    private static async Task<(MainViewModel Main, ScopeViewModel Scope)> StarsScopeAsync()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = ScopeProfileKind.Stars;
        scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;
        return (main, scope);
    }

    // UAL1 and DAL2, 10 NM apart on reciprocal tracks: a converging pair MIN can project.
    private static void AddConvergingPair(MainViewModel main)
    {
        AircraftModel west = AddAircraft(main, "UAL1", 5000);
        west.Position = new LatLon(37.7, -122.3);
        west.TrueTrack = 90;
        AircraftModel east = AddAircraft(main, "DAL2", 6000);
        east.Position = new LatLon(37.7, -122.3 + (10.0 / (60.0 * Math.Cos(37.7 * Math.PI / 180.0))));
        east.TrueTrack = 270;
    }

    /// <summary>Typed MIN is text: a click on a track is not MIN's first track, so a second click makes no pair.</summary>
    [AvaloniaFact]
    public async Task TypedMin_ThenTwoClicks_MakesNoPair()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddConvergingPair(main);
            Assert.True(scope.TypeEntryText("MIN"));

            scope.LeftClickTrack("UAL1");

            Assert.Null(scope.EntryKey);
            Assert.False(scope.CompletesMinSep("DAL2"));
            scope.LeftClickTrack("DAL2");
            await scope.LastEntryRun;
            Assert.Null(scope.MinSep);
        }
    }

    /// <summary>End starts MIN: the first click is its first track, and the second click runs it.</summary>
    [AvaloniaFact]
    public async Task End_ThenTwoClicks_ShowsThePair()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddConvergingPair(main);
            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));

            scope.LeftClickTrack("UAL1");

            Assert.True(scope.CompletesMinSep("DAL2"));
            scope.LeftClickTrack("DAL2");
            await scope.LastEntryRun;
            Assert.Equal(("UAL1", "DAL2"), (scope.MinSep?.CallsignA, scope.MinSep?.CallsignB));
        }
    }

    /// <summary>After End starts MIN, typed "*T" is MIN's parameter text: a click on a track anchors no *T line.</summary>
    [AvaloniaFact]
    public async Task MinPending_TypedStarT_ClickOnATrack_AnchorsNoRangeBearingLine()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddAircraft(main, "UAL1", 5000);
            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            Assert.True(scope.TypeEntryText("*T"));

            scope.LeftClickTrack("UAL1");
            await scope.LastEntryRun;

            Assert.Null(main.Measure.Anchor);
            Assert.Empty(main.Measure.Lines);
        }
    }

    /// <summary>Typed "MF L3" is text, so a click fills it and sends nothing; F7 then L3 runs on the clicked track.</summary>
    [AvaloniaFact]
    public async Task MultiFunc_RunsOnAClick_OnlyFromF7()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddAircraft(main, "UAL1", 5000);
            Assert.True(scope.TypeEntryText("MF L3"));
            scope.LeftClickTrack("UAL1");
            await scope.LastEntryRun;
            Assert.Null(scope.LastSentEntryText);
            Assert.Equal("MF L3 UAL1", scope.EntryText);

            Assert.True(scope.StartKeyEntry(Key.F7, KeyModifiers.None));
            Assert.True(scope.TypeEntryText("L3"));
            scope.LeftClickTrack("UAL1");
            await scope.LastEntryRun;
            Assert.Equal("UAL1 LDR 3", scope.LastSentEntryText);
        }
    }

    /// <summary>Typed "INIT" is text, so a click fills it and sends nothing; F3 then a click initiates control of the track.</summary>
    [AvaloniaFact]
    public async Task InitiateControl_RunsOnAClick_OnlyFromF3()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddAircraft(main, "UAL1", 5000);
            Assert.True(scope.TypeEntryText("INIT"));
            scope.LeftClickTrack("UAL1");
            await scope.LastEntryRun;
            Assert.Null(scope.LastSentEntryText);
            Assert.Equal("INIT UAL1", scope.EntryText);

            Assert.True(scope.StartKeyEntry(Key.F3, KeyModifiers.None));
            scope.LeftClickTrack("UAL1");
            await scope.LastEntryRun;
            Assert.Equal("UAL1 TRACK", scope.LastSentEntryText);
        }
    }

    /// <summary>
    /// Typed "RP" is text: a click fills it and a map click is only a point. F2 then a click is RP's first track, and the map
    /// click sends the reposition.
    /// </summary>
    [AvaloniaFact]
    public async Task Reposition_TakesItsFirstTrack_OnlyFromF2()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddAircraft(main, "UAL1", 5000);
            var stars = new List<ScopeStarsEntryDto>();
            scope.StarsEntrySender = dto =>
            {
                stars.Add(dto);
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };
            var point = new LatLon(37.8, -122.2);
            Assert.True(scope.TypeEntryText("RP"));
            scope.LeftClickTrack("UAL1");
            Assert.False(scope.FillPoint(point, null));
            Assert.Empty(stars);

            Assert.True(scope.ClearEntry());
            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            scope.LeftClickTrack("UAL1");
            Assert.True(scope.FillPoint(point, null));
            await scope.LastEntryRun;

            ScopeStarsEntryDto sent = Assert.Single(stars);
            Assert.Equal((StarsEntryParser.TrackRepositionType, "UAL1"), (sent.Type, sent.Track1));
        }
    }

    /// <summary>Text typed after End is MIN's parameters: the command stays pending, its prompt drawn before them.</summary>
    [AvaloniaFact]
    public async Task TextTypedAfterEnd_KeepsMinPending()
    {
        (_, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            Assert.True(scope.TypeEntryText("UAL1"));

            Assert.Equal("MIN", scope.EntryKey?.Command);
            Assert.Equal("UAL1", scope.EntryText);
            Assert.Equal(["MIN", "UAL1_"], scope.EntryPreviewLines);
        }
    }

    /// <summary>Backspace on empty parameters leaves the pending command and its prompt; Esc cancels it.</summary>
    [AvaloniaFact]
    public async Task BackspaceOnEmptyParameters_KeepsTheCommand_AndEscClearsIt()
    {
        (_, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            Assert.True(scope.TypeEntryText("U"));
            Assert.True(scope.BackspaceEntry());
            Assert.False(scope.BackspaceEntry());

            Assert.Equal("MIN", scope.EntryKey?.Command);
            Assert.Equal("MIN", scope.EntryPreviewLines[0]);

            Assert.True(scope.ClearEntry());
            Assert.Null(scope.EntryKey);
            Assert.Empty(scope.EntryPreviewLines);
        }
    }

    /// <summary>Each STARS key draws CRC's prompt for its command (StarsCommandTypeExtensions.PromptLines).</summary>
    [AvaloniaTheory]
    [InlineData(Key.F2, KeyModifiers.None, "RP")]
    [InlineData(Key.F3, KeyModifiers.None, "IC")]
    [InlineData(Key.F4, KeyModifiers.None, "TC")]
    [InlineData(Key.F5, KeyModifiers.None, "HD")]
    [InlineData(Key.F6, KeyModifiers.None, "DA")]
    [InlineData(Key.F9, KeyModifiers.None, "VP")]
    [InlineData(Key.F11, KeyModifiers.None, "CA")]
    [InlineData(Key.F13, KeyModifiers.None, "RD")]
    [InlineData(Key.F3, KeyModifiers.Shift, "RD")]
    [InlineData(Key.End, KeyModifiers.None, "MIN")]
    [InlineData(Key.F10, KeyModifiers.Control, "RANGE")]
    [InlineData(Key.F4, KeyModifiers.Control, "LLL")]
    [InlineData(Key.F11, KeyModifiers.Control, "WX")]
    public async Task EachKey_DrawsCrcsPrompt(Key key, KeyModifiers modifiers, string prompt)
    {
        (_, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(key, modifiers));

            Assert.Equal("", scope.EntryText);
            Assert.Equal([prompt, "_"], scope.EntryPreviewLines);
        }
    }

    /// <summary>MULTIFUNC's prompt F is drawn with the first parameter character on its line, as CRC's preview area draws it.</summary>
    [AvaloniaFact]
    public async Task F7_DrawsFWithTheFirstParameterCharacter()
    {
        (_, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.F7, KeyModifiers.None));
            Assert.Equal(["F_"], scope.EntryPreviewLines);

            Assert.True(scope.TypeEntryText("P"));
            Assert.Equal("P", scope.EntryText);
            Assert.Equal(["FP", "_"], scope.EntryPreviewLines);
        }
    }

    /// <summary>Ctrl+F2 (MAPS) draws CRC's MAP prompt.</summary>
    [AvaloniaFact]
    public async Task CtrlF2_DrawsTheMapPrompt()
    {
        (_, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            Assert.True(scope.RunKeyAction(Key.F2, KeyModifiers.Control));

            Assert.Equal("MAPS", scope.EntryKey?.Command);
            Assert.Equal(["MAP", "_"], scope.EntryPreviewLines);
        }
    }

    /// <summary>
    /// A typed entry that spells a key command is plain text on Enter: none of MIN, INIT, MF or RP has a plain-text meaning, so
    /// each answers the Scope's format error; a typed F is CRC's quicklook shape, which YAAT does not support.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("MIN UAL1 DAL2", ScopeViewModel.FormatMessage)]
    [InlineData("INIT UAL1", ScopeViewModel.FormatMessage)]
    [InlineData("MF P", ScopeViewModel.FormatMessage)]
    [InlineData("RP", ScopeViewModel.FormatMessage)]
    [InlineData("F", StarsErrorText.NotSupported)]
    public async Task ATypedKeyWord_OnEnter_IsPlainText(string typed, string answer)
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddConvergingPair(main);
            Assert.True(scope.TypeEntryText(typed));

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(answer, scope.EntryResponse?.Message);
        }
    }

    /// <summary>The parser reads a key word as a command only with its key: typed, "MIN UAL1" is no STARS entry.</summary>
    [AvaloniaFact]
    public void TheParser_ReadsTheCommand_FromTheKeyOnly()
    {
        ScopeKeyBinding minKey = Assert.IsType<ScopeKeyBinding>(ScopeKeyTable.Find(Key.End, KeyModifiers.None, ScopeProfileKind.Stars));

        Assert.Null(StarsEntryParser.TryRead("MIN UAL1", null));
        Assert.Equal(StarsEntryNeed.MinimumSeparation, StarsEntryParser.TryRead("UAL1", minKey)?.Need);
    }

    /// <summary>Up recalls a key-started MIN with its key: Enter reads it as MIN again, which answers its own FORMAT for the typed tracks.</summary>
    [AvaloniaFact]
    public async Task ARecalledMin_RunsAsMinAgain()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddConvergingPair(main);
            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            scope.LeftClickTrack("UAL1");
            scope.LeftClickTrack("DAL2");
            await scope.LastEntryRun;
            Assert.NotNull(scope.MinSep);

            Assert.True(scope.WalkEntryHistory(true));
            Assert.Equal(("MIN", "UAL1 DAL2"), (scope.EntryKey?.Command, scope.EntryText));
            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal(StarsErrorText.Format, scope.EntryResponse?.Message);
        }
    }

    /// <summary>Up recalls a key-started INIT with its key: Enter initiates control of the same track again.</summary>
    [AvaloniaFact]
    public async Task ARecalledInitiateControl_RunsAgain()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddAircraft(main, "UAL1", 5000);
            List<string> sent = [];
            scope.YaatEntrySender = (text, _, _) =>
            {
                sent.Add(text);
                return Task.CompletedTask;
            };
            Assert.True(scope.StartKeyEntry(Key.F3, KeyModifiers.None));
            scope.LeftClickTrack("UAL1");
            await scope.LastEntryRun;

            Assert.True(scope.WalkEntryHistory(true));
            Assert.Equal(("INIT", "UAL1"), (scope.EntryKey?.Command, scope.EntryText));
            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal(["UAL1 TRACK", "UAL1 TRACK"], sent);
        }
    }

    /// <summary>Down past the newest history line puts back the half-typed entry with its pending key command.</summary>
    [AvaloniaFact]
    public async Task DownPastTheNewestLine_RestoresThePendingCommand()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddAircraft(main, "UAL1", 5000);
            Assert.True(scope.StartKeyEntry(Key.F3, KeyModifiers.None));
            scope.LeftClickTrack("UAL1");
            await scope.LastEntryRun;
            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            Assert.True(scope.TypeEntryText("AB"));

            Assert.True(scope.WalkEntryHistory(true));
            Assert.Equal("INIT", scope.EntryKey?.Command);
            Assert.True(scope.WalkEntryHistory(false));

            Assert.Equal(("MIN", "AB"), (scope.EntryKey?.Command, scope.EntryText));
        }
    }

    /// <summary>Staging an entry, a block click's ERAM entry or a quick flight replaces a pending key command.</summary>
    [AvaloniaFact]
    public async Task StagingOrAQuickFlight_DropsThePendingCommand()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            AddAircraft(main, "UAL1", 5000);
            scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));

            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            scope.StageEntry("UAL1", "FH 270");
            Assert.Null(scope.EntryKey);

            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            scope.StageEramText("UAL1", "QQ 250");
            Assert.Null(scope.EntryKey);

            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            scope.RunQuickFlight("UAL1");
            await scope.LastEntryRun;
            Assert.Null(scope.EntryKey);
        }
    }

    /// <summary>On Mixed, Ctrl+R recalls a typed last entry as typed text, dropping a pending key command.</summary>
    [AvaloniaFact]
    public async Task CtrlR_OnMixed_RecallsATypedEntry_AndDropsThePendingCommand()
    {
        (MainViewModel main, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Mixed;
            AddAircraft(main, "UAL1", 5000);
            scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
            Assert.True(scope.TypeEntryText("QQ 250 UAL1"));
            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            Assert.Equal("MIN", scope.EntryKey?.Command);
            Assert.True(scope.RecallLastEntry());

            Assert.Equal(((string?)null, "QQ 250 UAL1"), (scope.EntryKey?.Command, scope.EntryText));
        }
    }

    /// <summary>On Mixed with nothing selected, a pending STARS key reads in its key's dialect: Ctrl+F2 and a map number run MAPS.</summary>
    [AvaloniaFact]
    public async Task OnMixed_WithNothingSelected_CtrlF2AndAMapNumber_RunsMaps()
    {
        (_, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Mixed;
            Assert.True(scope.RunKeyAction(Key.F2, KeyModifiers.Control));
            Assert.True(scope.TypeEntryText("5"));
            Assert.Equal(ScopeEntryKind.Stars, scope.EntryReading.Kind);

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Contains(scope.EntryResponse?.Message, new[] { StarsErrorText.IllegalMap, ScopeViewModel.AcceptMessage });
        }
    }

    /// <summary>On Mixed with nothing selected, F11 starts CA, which reads as STARS.</summary>
    [AvaloniaFact]
    public async Task OnMixed_WithNothingSelected_F11_ReadsAsStars()
    {
        (_, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Mixed;
            Assert.True(scope.StartKeyEntry(Key.F11, KeyModifiers.None));
            Assert.True(scope.TypeEntryText("K"));

            Assert.Equal(ScopeEntryKind.Stars, scope.EntryReading.Kind);
        }
    }

    /// <summary>With MIN pending and the measure prompt shown, Esc's measure-prompt step passes, so the first Esc clears the entry.</summary>
    [AvaloniaFact]
    public async Task MeasureArmed_WhileMinIsPending_TheFirstEscClearsTheEntry()
    {
        (_, ScopeViewModel scope) = await StarsScopeAsync();
        using (scope)
        {
            Assert.True(scope.StartKeyEntry(Key.End, KeyModifiers.None));
            scope.ArmMeasure();
            Assert.NotNull(scope.EntryResponse);

            Assert.False(scope.TakeMeasurePrompt());
            Assert.True(scope.ClearEntry());
            Assert.Null(scope.EntryKey);
        }
    }
}
