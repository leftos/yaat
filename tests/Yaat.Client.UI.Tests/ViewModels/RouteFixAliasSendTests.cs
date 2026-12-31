using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim.Situation;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The route-fix aliases (<c>&amp;rte</c>, <c>&amp;nav</c>) on the command line, in macros, in favorites and in the two Settings boxes
/// that check a command: what reaches the server, and that a refused alias sends nothing and keeps the line.
/// </summary>
public class RouteFixAliasSendTests
{
    private static AircraftModel Aircraft(string callsign, params string[] flown) =>
        new()
        {
            Callsign = callsign,
            FlightRules = "IFR",
            Departure = "KOAK",
            Destination = "KSAC",
            Route = "OAK V6 SAC",
            NavigationRoute = [.. flown],
        };

    // A view model with UAL123 (flying SUNOL, ECA) selected and N456 (flying SAC) beside it; sends land in the list.
    private static async Task<(MainViewModel Vm, List<string> Sent)> NewVmAsync()
    {
        var sent = new List<string>();
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            CommandSubmitter = (callsign, canonical) =>
            {
                sent.Add($"{callsign} {canonical}");
                return Task.FromResult(new CommandResultDto(true, null));
            },
        };
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        await vm.CrcAliasLoad;
        vm.Aircraft.Add(Aircraft("UAL123", "SUNOL", "ECA"));
        vm.Aircraft.Add(Aircraft("N456", "SAC"));
        vm.SelectedAircraft = vm.Aircraft[0];
        return (vm, sent);
    }

    private static async Task SendAsync(MainViewModel vm, string text)
    {
        vm.CommandText = text;
        await vm.SendCommandCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertRefused(MainViewModel vm, List<string> sent, string text, string refusal)
    {
        Assert.Equal(refusal, vm.StatusText);
        Assert.Equal(text, vm.CommandText);
        Assert.Empty(sent);
        Assert.Empty(vm.CommandHistory);
    }

    [AvaloniaTheory]
    [InlineData("DCT &nav1", "UAL123 DCT SUNOL")]
    [InlineData("DCT &rte1", "UAL123 DCT OAK")]
    [InlineData("DCT &nav1 &rte3", "UAL123 DCT SUNOL COLLI")]
    [InlineData("N456 DCT &nav1", "N456 DCT SAC")]
    public async Task TypedAlias_ReachesTheServerAsTheAddressedAircraftsFix(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
        Assert.Equal("", vm.CommandText);
        Assert.Single(vm.CommandHistory);
    }

    [AvaloniaFact]
    public async Task OneGoodAndOneRefusedAlias_SendsNothing_AndKeepsTheLine()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();

        await SendAsync(vm, "DCT &nav1, DCT &nav9");

        AssertRefused(vm, sent, "DCT &nav1, DCT &nav9", "&nav9: UAL123 has 2 fixes left to fly");
    }

    [AvaloniaFact]
    public async Task NoAircraft_RefusesTheLine()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SelectedAircraft = null;

        await SendAsync(vm, "DCT &rte1");

        AssertRefused(vm, sent, "DCT &rte1", "&rte1: no aircraft selected");
    }

    [AvaloniaTheory]
    [InlineData("WAIT 60 DCT &nav2", "UAL123 WAIT 60; DCT &NAV2")]
    [InlineData("WAIT 60 DCT &nav2 SPD 210", "UAL123 WAIT 60; DCT &NAV2, SPD 210")]
    [InlineData("N456 WAIT 60 DCT &nav2 SPD 210", "N456 WAIT 60; DCT &NAV2, SPD 210")]
    [InlineData("DCT &nav1; DCT &nav9", "UAL123 DCT SUNOL; DCT &NAV9")]
    [InlineData("AT &nav2 SPD 180", "UAL123 AT ECA SPD 180")]
    [InlineData("AT SUNOL DCT &nav1", "UAL123 AT SUNOL DCT &NAV1")]
    [InlineData("WAIT 60 DCT &rte1", "UAL123 WAIT 60; DCT OAK")]
    [InlineData("!LATER", "UAL123 WAIT 60; DCT &NAV2")]
    public async Task WaitingPart_KeepsTheAlias(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.Preferences.SetMacros([new MacroDefinition { Name = "LATER", Expansion = "WAIT 60 DCT &nav2" }]);

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
        Assert.Equal("", vm.CommandText);
        Assert.Single(vm.CommandHistory);
    }

    // CFBMS is a terminal waypoint of KBCT alone, so the line splits only when it is read with the arrival's airports.
    [AvaloniaTheory]
    [InlineData("SP1 ABC; CFIX CFBMS 1400; AT CFBMS DCT &nav1", "UAL123 SP1 ABC; CFIX CFBMS 1400; AT CFBMS DCT &NAV1")]
    public async Task WaitingPart_AtATerminalWaypointOfTheArrival_KeepsTheAlias(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.Aircraft[0].Departure = "KBWI";
        vm.Aircraft[0].Destination = "KBCT";

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
    }

    [AvaloniaTheory]
    [InlineData("CTO DCT &nav2", "UAL123 CTO DCT FESIK")]
    [InlineData("CTO, DCT &nav2", "UAL123 CTO, DCT FESIK")]
    public async Task TakeoffClearance_NamesTheFiledRoutesFix(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
    }

    [AvaloniaTheory]
    [InlineData("CTO DCT &nav9", "&nav9: UAL123's filed route has 8 fixes")]
    [InlineData("WAIT 60 DCT &nav0", "&nav0: fixes count from 1")]
    [InlineData("AT &nav9 DCT &nav1", "&nav9: UAL123 has 2 fixes left to fly")]
    public async Task AliasPickedOnSending_WithNothingToName_RefusesTheLine(string text, string refusal)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();

        await SendAsync(vm, text);

        AssertRefused(vm, sent, text, refusal);
    }

    [AvaloniaTheory]
    [InlineData("WAIT 60 DCT &nav2", "&nav2: no aircraft selected")]
    [InlineData("AT SUNOL DCT &nav1", "&nav1: no aircraft selected")]
    [InlineData("CTO DCT &nav2", "&nav2: no aircraft selected")]
    public async Task WaitingPart_WithNoAircraft_Refuses(string text, string refusal)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SelectedAircraft = null;

        await SendAsync(vm, text);

        AssertRefused(vm, sent, text, refusal);
    }

    // The client's own chain check reads the line with its alias standing, so it answers as it does for a typed fix.
    [AvaloniaFact]
    public async Task WaitingPart_BesideAClearanceThatCannotBeChained_IsRefusedAsWithATypedFix()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.Aircraft[0].FlightRules = "VFR";
        await SendAsync(vm, "WAIT 60 DCT SUNOL; CTO, R270");
        string typedFix = vm.StatusText;
        Assert.Contains("MR270", typedFix, StringComparison.Ordinal);
        vm.StatusText = "";

        await SendAsync(vm, "WAIT 60 DCT &nav1; CTO, R270");

        Assert.Equal(typedFix, vm.StatusText);
        Assert.Empty(sent);
    }

    [AvaloniaFact]
    public async Task OrdinarySlotName_IsSentAsTyped()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();

        await SendAsync(vm, "DCT &rte1x");

        Assert.Equal(["UAL123 DCT &RTE1X"], sent);
    }

    [AvaloniaTheory]
    [InlineData("ADD I L J @&rte1 5000", " ADD I L J @OAK 5000")]
    [InlineData("TIMER 60 &nav", " TIMER 60 SUNOL ECA")]
    [InlineData("ADD I L J @SUNOL 5000", " ADD I L J @SUNOL 5000")]
    public async Task GlobalVerb_ReadsTheSelectedAircraft(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
        Assert.Equal("", vm.CommandText);
    }

    [AvaloniaTheory]
    [InlineData(false, "ADD I L J @&rte1 5000", "&rte1: no aircraft selected")]
    [InlineData(true, "ADD I L J @&nav9 5000", "&nav9: UAL123 has 2 fixes left to fly")]
    public async Task GlobalVerb_WithNothingToName_IsRefused_AndKeepsTheLine(bool selected, string text, string refusal)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SelectedAircraft = selected ? vm.Aircraft[0] : null;

        await SendAsync(vm, text);

        AssertRefused(vm, sent, text, refusal);
    }

    [AvaloniaTheory]
    [InlineData("UAL123 proceed direct &nav1", "UAL123 DCT SUNOL")]
    [InlineData("november four five six proceed direct &nav1", "N456 DCT SAC")]
    public async Task SoloPlainLanguageLine_IsMappedWithTheFixOfTheAircraftItAddresses(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
    }

    [AvaloniaFact]
    public async Task SoloPlainLanguageLine_ThatStartsWithACondition_KeepsTheAlias()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;

        await SendAsync(vm, "at SUNOL proceed direct &nav1");

        Assert.Equal(["UAL123 AT SUNOL DCT &NAV1"], sent);
    }

    // The canonical text decides where an alias waits, whatever words, callsign or separators led to it.
    [AvaloniaTheory]
    [InlineData("runway 28R cleared for takeoff, then proceed direct &nav2", "UAL123 CTO 28R, DCT FESIK")]
    [InlineData("united one two three at SUNOL proceed direct &nav1", "UAL123 AT SUNOL DCT &NAV1")]
    [InlineData("at SUNOL proceed direct &rte2", "UAL123 AT SUNOL DCT FESIK")]
    public async Task SoloPlainLanguageLine_IsPickedOnItsMappedCommand(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
    }

    [AvaloniaFact]
    public async Task SoloPlainLanguageLine_KeepsTheClauseBehindTheAlias()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;
        vm.Aircraft[0].FlightRules = "VFR";

        await SendAsync(vm, "proceed direct &nav1, runway 28R cleared touch and go");

        Assert.Equal(["UAL123 DCT SUNOL, TG"], sent);
    }

    // SUNSS, the arrival's last fix, is two edits from SUNOL, the first name an alias is mapped with; so is SUNSE, SUNSS mistyped.
    [AvaloniaTheory]
    [InlineData("descend and maintain 5000, then proceed direct &nav2", "SWA8 DM 5000, DCT BAYBI")]
    [InlineData("at HOTTT proceed direct &nav2", "SWA8 AT HOTTT DCT &NAV2")]
    [InlineData("proceed direct SUNSE, then proceed direct &nav2", "SWA8 DCT SUNSS, DCT BAYBI")]
    public async Task SoloPlainLanguageLine_IsNotMappedToAProgrammedFixNearItsPlaceholder(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;
        vm.Aircraft.Add(
            new AircraftModel
            {
                Callsign = "SWA8",
                FlightRules = "IFR",
                Departure = "KTUS",
                Destination = "KCHD",
                Route = "TUS SUNSS8",
                NavigationRoute = ["HOTTT", "BAYBI", "SQUEZ", "SUNSS"],
            }
        );
        vm.SelectedAircraft = vm.Aircraft[^1];

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
    }

    // SUNOX is SUNOL mistyped, and SUNOL is also the first name an alias is mapped with.
    [AvaloniaFact]
    public async Task SoloPlainLanguageLine_WithAMistypedFixNearAPlaceholder_SendsBothDirects()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;
        vm.Aircraft[0].Route = "OAK SUNOL ECA SAC";

        await SendAsync(vm, "proceed direct SUNOX, then proceed direct &nav2");

        Assert.Equal(["UAL123 DCT SUNOL, DCT ECA"], sent);
    }

    [AvaloniaFact]
    public async Task SoloPlainLanguageLine_WithEveryPlaceholderProgrammed_NeverSendsAPlaceholder()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;
        string[] placeholders = RouteFixAliases.WithPlaceholders(string.Join(' ', Enumerable.Range(1, 24).Select(n => $"&rte{n}"))).Split(' ');
        Assert.Equal(24, placeholders.Distinct().Count());
        vm.Aircraft[0].Route = $"OAK {string.Join(' ', placeholders)} SAC";
        vm.Aircraft[0].NavigationRoute = ["SAC", "ECA"];
        Assert.Superset(placeholders.ToHashSet(), vm.BuildSpeechContext(includeRoom: false, vm.Aircraft[0]).ProgrammedFixes.ToHashSet());

        await SendAsync(vm, "proceed direct &nav1, then proceed direct &nav2");
        Assert.Equal(["UAL123 DCT SAC, DCT ECA"], sent);

        await SendAsync(vm, "proceed direct SUNOX, then proceed direct &nav2");
        Assert.All(sent, command => Assert.DoesNotContain(placeholders, fix => command.Contains(fix, StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task SoloPlainLanguageLine_ThatLosesAnAlias_IsRefused()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;
        const string text = "proceed direct SUNOL, wibble &nav1";

        await SendAsync(vm, text);

        AssertRefused(vm, sent, text, "&nav1: not understood in this line");
    }

    [AvaloniaFact]
    public async Task SoloPlainLanguageLine_WhoseCallsignMatchesTwoAircraft_IsRefused()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;
        vm.Aircraft.Add(Aircraft("N457", "SAC"));
        (AircraftModel? _, CallsignMatcher.Outcome outcome, IReadOnlyList<AircraftModel> both) = CallsignMatcher.Match("N45", vm.Aircraft);
        Assert.Equal(CallsignMatcher.Outcome.Ambiguous, outcome);
        const string text = "november four five proceed direct &nav1";

        await SendAsync(vm, text);

        AssertRefused(vm, sent, text, CallsignMatcher.FormatAmbiguityMessage("N45", both));
    }

    // What each aircraft flies in a solo case: UAL123 a route or a heading, N456 a route or a heading.
    private const string Able = "able";
    private const string OnHeading = "on a heading";

    [AvaloniaTheory]
    [InlineData(null, Able, "november four five six proceed direct &nav1", "N456 DCT SAC")]
    [InlineData(OnHeading, Able, "november four five six proceed direct &nav1", "N456 DCT SAC")]
    [InlineData(Able, Able, "november four five six proceed direct &nav1", "N456 DCT SAC")]
    [InlineData(Able, OnHeading, "proceed direct &nav1", "UAL123 DCT SUNOL")]
    [InlineData(Able, OnHeading, "united one two three proceed direct &nav1", "UAL123 DCT SUNOL")]
    public async Task SoloPlainLanguageLine_IsSentOnce_ForTheAircraftItNames(string? selected, string other, string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewSoloVmAsync(selected, other);

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
        Assert.Equal("", vm.CommandText);
        Assert.Single(vm.CommandHistory);
    }

    [AvaloniaTheory]
    [InlineData(null, OnHeading, "november four five six proceed direct &nav1", "&nav1: N456 is not flying a route")]
    [InlineData(OnHeading, OnHeading, "november four five six proceed direct &nav1", "&nav1: N456 is not flying a route")]
    [InlineData(Able, OnHeading, "november four five six proceed direct &nav1", "&nav1: N456 is not flying a route")]
    [InlineData(OnHeading, Able, "united one two three proceed direct &nav1", "&nav1: UAL123 is not flying a route")]
    [InlineData(OnHeading, Able, "proceed direct &nav1", "&nav1: UAL123 is not flying a route")]
    [InlineData(null, Able, "proceed direct &nav1", "&nav1: no aircraft selected")]
    [InlineData(null, Able, "DCT &nav1", "&nav1: no aircraft selected")]
    [InlineData(OnHeading, Able, "DCT &nav1", "&nav1: UAL123 is not flying a route")]
    [InlineData(null, Able, "wibble &nav1", "&nav1: no aircraft selected")]
    public async Task SoloLine_WithNothingToName_IsRefusedOnce_AndKeepsTheLine(string? selected, string other, string text, string refusal)
    {
        (MainViewModel vm, List<string> sent) = await NewSoloVmAsync(selected, other);
        var statuses = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.StatusText))
            {
                statuses.Add(vm.StatusText);
            }
        };

        await SendAsync(vm, text);

        AssertRefused(vm, sent, text, refusal);
        Assert.Equal([refusal], statuses);
    }

    [AvaloniaFact]
    public async Task PlainLanguageLine_OutsideSolo_IsRefusedOnTheSelectedAircraft()
    {
        (MainViewModel vm, List<string> sent) = await NewSoloVmAsync(OnHeading, Able);
        vm.SessionSoloTrainingMode = false;
        const string text = "november four five six proceed direct &nav1";

        await SendAsync(vm, text);

        AssertRefused(vm, sent, text, "&nav1: UAL123 is not flying a route");
    }

    // A solo session: UAL123 selected and flying as named, or nothing selected for null; N456 flying as named.
    private static async Task<(MainViewModel Vm, List<string> Sent)> NewSoloVmAsync(string? selected, string other)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SessionSoloTrainingMode = true;
        if (selected is null)
        {
            vm.SelectedAircraft = null;
        }
        else if (selected == OnHeading)
        {
            vm.Aircraft[0].NavigationRoute = [];
        }

        if (other == OnHeading)
        {
            vm.Aircraft[1].NavigationRoute = [];
        }

        return (vm, sent);
    }

    [AvaloniaFact]
    public async Task ChatLine_NeverReadsAnAlias()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.SelectedAircraft = null;

        await SendAsync(vm, "'&rte1");

        Assert.EndsWith(NotSent.Cause, vm.StatusText, StringComparison.Ordinal);
        Assert.NotEqual(NotSent.Command, vm.StatusText);
        Assert.Empty(sent);
    }

    [AvaloniaTheory]
    [InlineData("!GO", "UAL123 DCT OAK")]
    [InlineData("N456 !NEXT", "N456 DCT SAC")]
    [InlineData("!TO SUNOL", "UAL123 DCT SUNOL")]
    public async Task MacroHoldingAnAlias_IsExpandedFirst_AndADeclaredParameterWins(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        vm.Preferences.SetMacros([
            new MacroDefinition { Name = "GO", Expansion = "DCT &rte1" },
            new MacroDefinition { Name = "NEXT", Expansion = "DCT &nav1" },
            new MacroDefinition { Name = "TO &rte", Expansion = "DCT &rte" },
        ]);

        await SendAsync(vm, text);

        Assert.Equal([expected], sent);
    }

    [AvaloniaTheory]
    [InlineData("DCT &nav1", "UAL123 DCT SUNOL")]
    [InlineData("ADD I L J @&rte1 5000", " ADD I L J @OAK 5000")]
    public async Task FavoriteWithOnlyAnAlias_ClickedOnTheBar_IsSent(string text, string expected)
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        FavoriteCommand favorite = AddFavorite(vm, text);
        var view = new FavoritesBarView { IsPaletteMode = true };
        var window = new Window
        {
            Width = 600,
            Height = 450,
            Content = view,
            DataContext = vm,
        };
        window.ShowAndRunLayout();
        try
        {
            Button button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is FavoriteDisplayEntry { Favorite.Label: "AliasFav" });
            Point? center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
            Assert.NotNull(center);
            window.MouseDown(center.Value, MouseButton.Left);
            window.MouseUp(center.Value, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal([expected], sent);
            Assert.Equal("", vm.CommandText);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            vm.DeleteFavorite(favorite.Id);
        }
    }

    [AvaloniaFact]
    public async Task FavoriteMixingAFieldAndAnAlias_Loads_WithOnlyTheFieldToFill()
    {
        (MainViewModel vm, List<string> sent) = await NewVmAsync();
        FavoriteCommand favorite = AddFavorite(vm, "DCT &rte1, CM &1");
        var selections = new List<(int Start, int Length)>();
        vm.RequestCommandInputSelection += (start, length) => selections.Add((start, length));
        try
        {
            await vm.ExecuteFavoriteAsync(favorite);

            Assert.Empty(sent);
            Assert.Equal("DCT &rte1, CM &1", vm.CommandText);
            Assert.Equal([("DCT &rte1, CM ".Length, "&1".Length)], selections);

            vm.CommandText = "DCT &rte1, CM 050";
            Assert.False(vm.TryLeaveFavoriteField(vm.CommandText.Length, out int _, out int _));
            Assert.False(vm.HasUnfilledFavoriteField);
            await vm.SendCommandCommand.ExecuteAsync(null);

            Assert.Equal("UAL123 DCT OAK, CM 050", Assert.Single(sent));
        }
        finally
        {
            vm.DeleteFavorite(favorite.Id);
        }
    }

    private static FavoriteCommand AddFavorite(MainViewModel vm, string text)
    {
        var favorite = new FavoriteCommand
        {
            Label = "AliasFav",
            CommandText = text,
            Category = FavoriteCommandCategory.Air,
        };
        vm.AddFavorite(favorite, [vm.FavoriteStore.GlobalSet.Id]);
        return favorite;
    }

    [AvaloniaTheory(Timeout = 60_000)]
    [InlineData("DCT &rte1")]
    [InlineData("DCT &nav")]
    [InlineData("WAIT 60 DCT &nav2")]
    [InlineData("!GO")]
    public void QuickCommandsEditor_AcceptsAliasText(string text)
    {
        new UserPreferences().SetMacros([new MacroDefinition { Name = "GO", Expansion = "DCT &rte1" }]);
        var vm = new SettingsViewModel();
        vm.SelectedQuickCommandSituation = vm.QuickCommandSituations.Single(r => r.Situation == AircraftSituation.IfrEnroute);
        vm.AddQuickCommandCustomEntry();
        QuickCommandEntryRow row = vm.QuickCommandEntries[^1];
        row.Label = "Alias";

        row.CommandText = text;

        Assert.Null(row.ValidationMessage);
        Assert.True(vm.CanApply);
    }

    [AvaloniaTheory(Timeout = 60_000)]
    [InlineData("DCT &rte1", "→ DCT &rte1")]
    [InlineData("DCT &rte1 CM 050", "→ DCT &rte1, CM 050")]
    [InlineData("!GO", "→ DCT &rte1")]
    [InlineData("DCT &rte1 SUNOL", "→ DCT &rte1 SUNOL")]
    [InlineData("DCT &rte1 &nav1 &rte1", "→ DCT &rte1 &nav1 &rte1")]
    [InlineData("WAIT 60 DCT &nav2", "→ WAIT 60; DCT &nav2")]
    public void MacroTestBox_AcceptsAliasText_AndShowsTheAlias(string text, string expected)
    {
        new UserPreferences().SetMacros([new MacroDefinition { Name = "GO", Expansion = "DCT &rte1" }]);

        var vm = new SettingsViewModel { TestCommandInput = text };

        Assert.False(vm.TestCommandIsError, vm.TestCommandResult);
        Assert.StartsWith(expected, vm.TestCommandResult, StringComparison.Ordinal);
    }

    // The block after a crossing restriction is sent with the crossing's fix repeated, so the alias comes back in both.
    [AvaloniaFact(Timeout = 60_000)]
    public void MacroTestBox_AliasRepeatedInTheResult_ShowsNoPlaceholder()
    {
        const string text = "CFIX &rte1 050; CM 100";
        string placeholder = RouteFixAliases.WithPlaceholders(text).Split(' ')[1];

        var vm = new SettingsViewModel { TestCommandInput = text };

        Assert.False(vm.TestCommandIsError, vm.TestCommandResult);
        string[] blocks = vm.TestCommandResult.Split(';');
        Assert.Equal(2, blocks.Length);
        Assert.Contains("&rte1", blocks[0], StringComparison.Ordinal);
        Assert.DoesNotContain(placeholder, vm.TestCommandResult, StringComparison.Ordinal);
    }
}
