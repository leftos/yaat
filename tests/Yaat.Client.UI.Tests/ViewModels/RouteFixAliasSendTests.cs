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

        Assert.StartsWith("Chat error:", vm.StatusText, StringComparison.Ordinal);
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
