using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Ground;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Situation;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The route-fix aliases in the menus' sends of typed and authored text (a favorite, a custom quick command, the takeoff rows,
/// the taxi boxes): each reads the aircraft the menu opened on, at the click. The test view model has no server, so a send that goes out is
/// logged as a failed view command holding its text.
/// </summary>
public class RouteFixAliasMenuTests
{
    private const string SendFailure = "View command failed: ";

    private static async Task<MainViewModel> NewVmAsync()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        vm.Aircraft.Add(Enroute("UAL123", "SUNOL"));
        vm.Aircraft.Add(Enroute("N456", "ECA"));
        vm.SelectedAircraft = vm.Aircraft[0];
        return vm;
    }

    private static AircraftModel Enroute(string callsign, string nextFix) =>
        new()
        {
            Callsign = callsign,
            CurrentPhase = "",
            IsOnGround = false,
            FlightRules = "IFR",
            Situation = AircraftSituation.IfrEnroute,
            NavigationRoute = [nextFix],
        };

    private static List<string> Click(MenuItem item) => SentDuring(() => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));

    // Runs the action and returns the command texts that went out.
    private static List<string> SentDuring(Action action)
    {
        long before = AppLog.RecentErrors.LastSequence;
        action();
        HeadlessWindowExtensions.PumpDispatcher();
        return
        [
            .. AppLog
                .RecentErrors.Since(before, RecentErrorLog.Capacity)
                .Where(entry => entry.Message.StartsWith(SendFailure, StringComparison.Ordinal))
                .Select(entry => entry.Message[SendFailure.Length..]),
        ];
    }

    private static MenuItem FavoriteItem(MainViewModel vm, AircraftModel aircraft, string label) =>
        FavoritesContextMenu.Build(vm, aircraft, aircraft.Callsign, "AB").Items.OfType<MenuItem>().Single(i => (i.Header as string) == label);

    private static MenuItem QuickCommandItem(MainViewModel vm, AircraftModel aircraft, string text)
    {
        vm.Preferences.SetQuickCommandList(AircraftSituation.IfrEnroute, [new CustomQuickCommandEntry("Custom", text, null, MenuFlightRules.Both)]);
        var host = new ClientMenuHost(vm, aircraft, new Border());
        var context = new MenuContext(new MenuClick(aircraft.Callsign, null, null, []), host.Session);
        MenuCatalogEntry entry = Assert.Single(QuickCommandResolver.Resolve(aircraft, context, _ => true).Text);
        return Assert.IsType<MenuItem>(entry.Build(aircraft, context, host));
    }

    [AvaloniaFact]
    public async Task Favorite_FromAnUnselectedAircraftsMenu_SendsThatAircraftsFix()
    {
        MainViewModel vm = await NewVmAsync();
        var favorite = new FavoriteCommand
        {
            Label = "AliasMenuFav",
            CommandText = "DCT &nav1",
            Category = FavoriteCommandCategory.Air,
        };
        vm.AddFavorite(favorite, [vm.FavoriteStore.GlobalSet.Id]);
        try
        {
            AircraftModel clicked = vm.Aircraft[1];

            Assert.Equal(["DCT ECA"], Click(FavoriteItem(vm, clicked, "AliasMenuFav")));
            Assert.Equal("", vm.CommandText);
            Assert.Equal("UAL123", vm.SelectedAircraft?.Callsign);

            clicked.NavigationRoute = [];
            Assert.Empty(Click(FavoriteItem(vm, clicked, "AliasMenuFav")));
            Assert.Equal("&nav1: N456 is not flying a route", vm.StatusText);
        }
        finally
        {
            vm.DeleteFavorite(favorite.Id);
        }
    }

    [AvaloniaTheory]
    [InlineData("DCT &nav1", "DCT ECA", null)]
    [InlineData("DCT &nav2", null, "&nav2: N456 has 1 fix left to fly")]
    [InlineData("WAIT 60 DCT &nav2", "WAIT 60 DCT &nav2", null)]
    [InlineData("** AT SUNOL DCT &nav2", "** AT SUNOL DCT &nav2", null)]
    [InlineData("CTO DCT &nav1", null, "&nav1: N456 has no filed route")]
    public async Task CommandPopup_ReadsTheMenusAircraft(string text, string? expected, string? refusal)
    {
        MainViewModel vm = await NewVmAsync();
        var anchor = new Border();
        var window = new Window { Content = anchor };
        window.ShowAndRunLayout();
        try
        {
            new ClientMenuHost(vm, vm.Aircraft[1], anchor).ShowCommandFlyout("N456", "AB");
            HeadlessWindowExtensions.PumpDispatcher();
            Popup popup = Assert.Single(OverlayLayer.GetOverlayLayer(anchor)!.Children.OfType<Popup>());
            TextBox box = Assert.Single(popup.Child!.GetSelfAndLogicalDescendants().OfType<TextBox>());
            box.Text = text;

            List<string> sent = SentDuring(() => box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter }));

            Assert.Equal((expected is null) ? [] : [expected], sent);
            if (refusal is not null)
            {
                Assert.Equal(refusal, vm.StatusText);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static AircraftModel VfrDeparture() =>
        new()
        {
            Callsign = "N789",
            IsOnGround = true,
            FlightRules = "VFR",
            Departure = "KOAK",
            Destination = "KSAC",
            Route = "OAK V6 SAC",
        };

    private static (MenuItem Item, TakeoffFlyoutRow Row) TakeoffRow(IEnumerable<Control> items, string label)
    {
        MenuItem item = items.OfType<MenuItem>().Single(i => (i.Header is TakeoffFlyoutRow row) && (row.Label == label));
        return (item, (TakeoffFlyoutRow)item.Header!);
    }

    [AvaloniaTheory]
    [InlineData("Turn left direct", "&rte1", "CTO TLDCT OAK")]
    [InlineData(TakeoffFlyout.CustomLabel, "DCT &rte1", "CTO DCT OAK")]
    [InlineData("Turn left direct", "SUNOL", "CTO TLDCT SUNOL")]
    public async Task TakeoffRow_ReadsTheMenusAircraft(string label, string text, string expected)
    {
        MainViewModel vm = await NewVmAsync();
        AircraftModel aircraft = VfrDeparture();
        vm.Aircraft.Add(aircraft);
        var host = new ClientMenuHost(vm, aircraft, new Border());
        var context = new MenuContext(new MenuClick(aircraft.Callsign, null, null, []), host.Session);
        (MenuItem item, TakeoffFlyoutRow row) = TakeoffRow(
            [.. TakeoffFlyout.Items(aircraft, context, host), TakeoffFlyout.CustomItem(context, host)],
            label
        );
        row.InputText = text;

        Assert.Equal([expected], Click(item));
    }

    [AvaloniaFact]
    public async Task MenuSend_WithNothingToName_SendsAndStagesNothing_AndSaysWhy()
    {
        MainViewModel vm = await NewVmAsync();
        var staged = new List<string>();
        var host = new ClientMenuHost(vm, vm.Aircraft[1], new Border())
        {
            Stage = (_, command) =>
            {
                staged.Add(command);
                return true;
            },
        };

        Assert.Empty(SentDuring(() => _ = host.SendAsync("N456", "DCT &nav2", "AB")));
        Assert.Empty(staged);
        Assert.Equal("&nav2: N456 has 1 fix left to fly", vm.StatusText);

        Assert.Empty(SentDuring(() => _ = host.SendAsync("N456", "DCT &nav1", "AB")));
        Assert.Equal(["DCT ECA"], staged);
    }

    // The ground view over the OAK layout in a shown window, with a parked aircraft selected that flies SUNOL next, or no route.
    private static async Task<(MainViewModel Vm, GroundView View, Window Window)> NewGroundViewAsync(bool flyingARoute)
    {
        MainViewModel vm = await NewVmAsync();
        vm.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        AircraftModel parked = PointMenuViewTests.ParkedAtStand25();
        parked.NavigationRoute = flyingARoute ? ["SUNOL"] : [];
        vm.Aircraft.Add(parked);
        vm.Ground.SelectedAircraft = parked;
        var view = new GroundView { DataContext = vm.Ground };
        var window = new Window { DataContext = vm, Content = view };
        window.ShowAndRunLayout();
        return (vm, view, window);
    }

    private static List<string> Enter(TextBox box, string text)
    {
        box.Text = text;
        return SentDuring(() => box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter }));
    }

    // The direct waits behind the taxi, so its alias goes out standing whether or not the aircraft flies a route yet.
    private static void AssertTaxiSend(List<string> sent) => Assert.Equal(["TAXI B; DCT &nav1"], sent);

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CustomTaxi_ReadsTheMenusAircraft(bool flyingARoute)
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        (MainViewModel vm, GroundView view, Window window) = await NewGroundViewAsync(flyingARoute);
        try
        {
            GroundNodeDto spot = MenuGoldenFixtures.OakLayoutForClient.Nodes.First(n =>
                (n.Type == "Spot") && (n.Name == PointMenuViewTests.ReachableSpot)
            );
            ContextMenu? menu = view.BuildNodePointMenu(vm.Ground, spot.Id, default);
            Assert.NotNull(menu);
            MenuItem item = menu.Items.OfType<MenuItem>().Single(i => MenuItemText.Of(i) == "Custom taxi…");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            HeadlessWindowExtensions.PumpDispatcher();
            Popup popup = OverlayLayer.GetOverlayLayer(view)!.Children.OfType<Popup>().Last();
            TextBox box = Assert.Single(popup.Child!.GetSelfAndLogicalDescendants().OfType<TextBox>());

            AssertTaxiSend(Enter(box, "TAXI B; DCT &nav1"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GroundTaxiBox_ReadsTheAircraftItWasOpenedFor(bool flyingARoute)
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        (MainViewModel vm, GroundView view, Window window) = await NewGroundViewAsync(flyingARoute);
        try
        {
            view.ShowTaxiInput(vm.Ground.SelectedAircraft!.Callsign, "AB", "", 0);
            TextBox? box = view.FindControl<TextBox>("TaxiInputBox");
            Assert.NotNull(box);

            AssertTaxiSend(Enter(box, "TAXI B; DCT &nav1"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("DCT &nav1")]
    [InlineData("!NEXT")]
    public async Task CustomQuickCommand_ReadsTheRouteOfTheClick(string text)
    {
        MainViewModel vm = await NewVmAsync();
        vm.Preferences.SetMacros([new MacroDefinition { Name = "NEXT", Expansion = "DCT &nav1" }]);
        AircraftModel clicked = vm.Aircraft[1];
        MenuItem item = QuickCommandItem(vm, clicked, text);

        clicked.NavigationRoute = ["SAC"];

        Assert.Equal(["DCT SAC"], Click(item));
    }

    [AvaloniaTheory]
    [InlineData("WAIT 60 DCT &nav2", "WAIT 60; DCT &NAV2")]
    [InlineData("!LATER", "WAIT 60; DCT &NAV2")]
    [InlineData("HOLDON 60; GOTO &nav2", "WAIT 60; DCT &NAV2")]
    public async Task CustomQuickCommand_ThatWaits_SendsTheAlias_InCanonicalVerbs(string text, string expected)
    {
        MainViewModel vm = await NewVmAsync();
        vm.Preferences.SetMacros([new MacroDefinition { Name = "LATER", Expansion = "WAIT 60 DCT &nav2" }]);
        var scheme = CommandScheme.Default();
        scheme.Patterns[CanonicalCommandType.Wait] = new CommandPattern { Aliases = ["WAIT", "HOLDON"] };
        scheme.Patterns[CanonicalCommandType.DirectTo] = new CommandPattern { Aliases = ["DCT", "GOTO"] };
        vm.Preferences.SetCommandScheme(scheme);

        Assert.Equal([expected], Click(QuickCommandItem(vm, vm.Aircraft[1], text)));
    }

    [AvaloniaFact]
    public async Task MenuSend_ThatWaits_WithNoAircraft_IsRefused()
    {
        MainViewModel vm = await NewVmAsync();
        var host = new ClientMenuHost(vm, null, new Border());

        Assert.Empty(SentDuring(() => _ = host.SendAsync("GONE1", "WAIT 60 DCT &nav2", "AB")));
        Assert.Equal("&nav2: no aircraft selected", vm.StatusText);
    }

    [AvaloniaFact]
    public async Task CustomQuickCommand_WithNothingToName_SendsNothing_AndSaysWhy()
    {
        MainViewModel vm = await NewVmAsync();
        MenuItem item = QuickCommandItem(vm, vm.Aircraft[1], "DCT &nav2");

        Assert.Empty(Click(item));
        Assert.Equal("&nav2: N456 has 1 fix left to fly", vm.StatusText);
    }
}
