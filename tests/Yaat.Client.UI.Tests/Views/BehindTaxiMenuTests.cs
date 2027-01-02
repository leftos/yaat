using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// "Behind {traffic}, then taxi…": the For row arms the selected aircraft behind the right-clicked one on the Ground view
/// it opened on, and the next point menu, titled "Behind {traffic}", offers Taxi here, Taxi to runway and Draw taxi route…
/// alone, every command it sends being <c>BEHIND {traffic} </c> before today's command, after which the arming ends.
/// </summary>
public class BehindTaxiMenuTests
{
    private const string Callsign = "AAL202";
    private const string Traffic = "UAL881";
    private const string Separator = "-";

    // --- The armed point menu ----------------------------------------------------------------

    [AvaloniaFact]
    public void ArmedPointMenu_IsTitledBehindTheTraffic_AndOffersOnlyTheTaxiItems()
    {
        var host = new RecordingMenuHost("") { TugReaches = true };
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via B", "TAXI B", null, []));

        ContextMenu menu = OpenMenu(host, NamedSpotPoint(), Traffic);

        List<string> labels = Labels(menu.Items);
        Assert.Equal($"Behind {Traffic}", labels[0]);
        Assert.Equal([MenuIds.PointTaxiHere], StripTags(menu));
        Assert.Contains("Taxi via B", labels);
        Assert.DoesNotContain(labels, label => label.StartsWith("Push to", StringComparison.Ordinal));
        Assert.DoesNotContain("Custom taxi…", labels);
        Assert.DoesNotContain("Warp here", labels);
        menu.Close();
    }

    [AvaloniaFact]
    public void ArmedTaxiHere_OneRoute_SendsTheBehindPrefixAndDisarms()
    {
        var host = new RecordingMenuHost("");
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via B", "TAXI B", null, []));
        ContextMenu menu = OpenMenu(host, NodePoint(), Traffic);

        StripButton(menu, MenuIds.PointTaxiHere).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([(Callsign, $"BEHIND {Traffic} TAXI B", "AB")], host.Sent);
        Assert.Equal(1, host.BehindDisarms);
    }

    [AvaloniaFact]
    public void ArmedTaxiHere_SeveralRoutes_TheFlyoutRowSendsTheBehindPrefixAndDisarms()
    {
        var host = new RecordingMenuHost("");
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via A", "TAXI A #7", null, []));
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via B", "TAXI B #7", null, []));
        MenuFlyout flyout = OpenStripFlyout(host, NodePoint(), MenuIds.PointTaxiHere);

        Panel(flyout).Rows[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([(Callsign, $"BEHIND {Traffic} TAXI B #7", "AB")], host.Sent);
        Assert.Equal(1, host.BehindDisarms);
    }

    // The whole of today's command follows the prefix, a crossing after a comma included.
    [AvaloniaFact]
    public void ArmedTaxiToRunway_TheRowSendsTheBehindPrefixBeforeTheWholeCommandAndDisarms()
    {
        var host = new RecordingMenuHost("");
        host.TaxiChoices.Add(
            new MenuCommandChoice(
                "Taxi via B",
                null,
                NewRoute(),
                [
                    new MenuCommandChoice("For Departure", "TAXI B RWY", NewRoute(), []),
                    MenuCommandChoice.Separator,
                    new MenuCommandChoice("Hold short", "TAXI B HS 28R, CROSS 28L", NewRoute(), []),
                ]
            )
        );
        host.RunwayHoldShortTargets["28R"] = [new RunwayHoldShortTarget(TaxiNode, "At B", ["nearest"])];
        host.RunwayHoldShortTargets["10L"] = [new RunwayHoldShortTarget(TaxiNode, "At B", ["nearest"])];
        MenuFlyout flyout = OpenStripFlyout(host, SurfacePoint(), MenuIds.PointTaxiToRunway);

        Panel(flyout).Rows[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([(Callsign, $"BEHIND {Traffic} TAXI B HS 28R, CROSS 28L", "AB")], host.Sent);
        Assert.Equal(1, host.BehindDisarms);
    }

    // --- The Ground view ---------------------------------------------------------------------

    [AvaloniaFact]
    public void GroundView_TheForRow_ArmsTheGroundViewItOpenedOn()
    {
        (GroundView view, MainViewModel main) = GroundHarness(null);
        AircraftModel selected = Taxiing("SWA602");
        AircraftModel clicked = Taxiing("SWA104");
        main.Aircraft.Add(selected);
        main.Aircraft.Add(clicked);
        main.Ground.SelectedAircraft = selected;

        ContextMenu menu = view.BuildAircraftContextMenu(main.Ground, clicked, selected, clicked.Callsign);
        Click(Item(menu.Items, "Behind SWA104, then taxi…"));

        Assert.Equal(new BehindArming("SWA602", "SWA104"), main.Ground.ArmedBehind);
    }

    [AvaloniaFact]
    public void GroundView_ArmedNodeMenu_IsTitledBehindTheTraffic_AndKeepsDrawTaxiRouteAlone()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        GroundNodeDto start = OakNode("Spot", "I30");
        AircraftModel ac = GroundAircraft(new LatLon(start.Latitude, start.Longitude));
        (GroundView view, MainViewModel main) = GroundHarness(ac);
        Show(Parent(view));
        main.Ground.ArmBehind(Callsign, Traffic);

        ContextMenu? menu = view.BuildNodePointMenu(main.Ground, OakNode("Spot", "1").Id, default);

        Assert.NotNull(menu);
        List<string> labels = Labels(menu.Items);
        Assert.Equal($"Behind {Traffic}", labels[0]);
        Assert.Contains("Draw taxi route…", labels);
        Assert.DoesNotContain("Push route…", labels);
        Assert.DoesNotContain("Custom taxi…", labels);
        Assert.DoesNotContain("Warp here", labels);
        Assert.DoesNotContain(labels, label => label.StartsWith("Measure", StringComparison.Ordinal));

        Click(Item(menu.Items, "Draw taxi route…"));

        Assert.True(main.Ground.IsDrawingRoute);
        Assert.Equal(new BehindArming(Callsign, Traffic), main.Ground.ArmedBehind);

        // Taxi here through the real client host: the command goes out behind the traffic, and the arming ends.
        main.Ground.CancelDrawRoute();
        ContextMenu? again = view.BuildNodePointMenu(main.Ground, OakNode("Spot", "1").Id, default);
        Assert.NotNull(again);
        again.Open(view);
        Dispatcher.UIThread.RunJobs();
        MenuItem taxiHere = again
            .Items.OfType<MenuItem>()
            .First(m => !QuickCommandStrip.IsStrip(m) && (MenuItemText.Of(m)?.StartsWith("Taxi", StringComparison.Ordinal) == true));

        string sent = Assert.Single(SentDuring(() => ChooseFirstRoute(taxiHere)));

        Assert.StartsWith($"BEHIND {Traffic} ", sent);
        Assert.Null(main.Ground.ArmedBehind);
        again.Close();
    }

    // A For section on the radar or the list has no Ground view of its own: the row arms the primary Ground view.
    [AvaloniaFact]
    public void ForRow_FromAnAnchorWithNoGroundView_ArmsThePrimaryGround()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Aircraft.Clear();
        AircraftModel selected = Taxiing("SWA602");
        AircraftModel clicked = Taxiing("SWA104");
        main.Aircraft.Add(selected);
        main.Aircraft.Add(clicked);
        var anchor = new Border();
        var window = new Window { Content = anchor };
        window.ShowAndRunLayout();
        var host = new ClientMenuHost(main, clicked, anchor);

        ContextMenu menu = AircraftMenuBuilder.Build(clicked, new MenuClick(clicked.Callsign, selected, null, []), host, _ => []);
        Click(Item(menu.Items, "Behind SWA104, then taxi…"));

        Assert.Equal(new BehindArming("SWA602", "SWA104"), main.Ground.ArmedBehind);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DrawnRoute_WhileArmed_SendsTheBehindPrefixAndDisarms()
    {
        List<(string Callsign, string Command, string Initials)> sent = [];
        GroundViewModel vm = CapturingGround(sent);
        vm.ArmBehind(Callsign, Traffic);

        Assert.Equal($"BEHIND {Traffic} TAXI #1 #2", vm.WithBehind(Callsign, "TAXI #1 #2"));
        await vm.SendDrawnRouteAsync(Callsign, "AB", "TAXI #1 #2");

        Assert.Equal([(Callsign, $"BEHIND {Traffic} TAXI #1 #2", "AB")], sent);
        Assert.Null(vm.ArmedBehind);
    }

    [AvaloniaFact]
    public async Task DrawnRoute_UnarmedOrForAnotherAircraft_SendsTodaysCommand()
    {
        List<(string Callsign, string Command, string Initials)> sent = [];
        GroundViewModel vm = CapturingGround(sent);

        await vm.SendDrawnRouteAsync(Callsign, "AB", "TAXI #1 #2");
        vm.ArmBehind("SWA602", Traffic);
        await vm.SendDrawnRouteAsync(Callsign, "AB", "TAXI #3");

        Assert.Equal([(Callsign, "TAXI #1 #2", "AB"), (Callsign, "TAXI #3", "AB")], sent);
        Assert.Equal(new BehindArming("SWA602", Traffic), vm.ArmedBehind);
    }

    // --- Helpers ----------------------------------------------------------------------------

    /// <summary>The prefix the main view model logs a send under when there is no server, which a test has none of.</summary>
    private const string SendFailure = "View command failed: ";

    /// <summary>Runs <paramref name="action"/> and returns the command texts that went out through the real client host.</summary>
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

    /// <summary>Sends Taxi here's lone route, or opens its flyout and sends its first row.</summary>
    private static void ChooseFirstRoute(MenuItem taxiHere)
    {
        if (taxiHere.Items.Count == 0)
        {
            Click(taxiHere);
            return;
        }

        taxiHere.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        TaxiToRunwayPanel panel = Assert.IsType<TaxiToRunwayPanel>(Assert.Single(taxiHere.Items.OfType<MenuItem>()).Header);
        panel.Rows[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static GroundNodeDto TaxiNode { get; } = new(7, 37.7210, -122.2200, "TaxiwayIntersection", null, null, null, null);

    private static GroundNodeDto NamedSpot { get; } = new(8, 37.7215, -122.2205, "Spot", "1", null, null, null);

    private static MenuPoint NodePoint() => new(new LatLon(TaxiNode.Latitude, TaxiNode.Longitude), TaxiNode, null, [], null);

    private static MenuPoint NamedSpotPoint() => new(new LatLon(NamedSpot.Latitude, NamedSpot.Longitude), NamedSpot, null, [], null);

    private static MenuPoint SurfacePoint() => new(new LatLon(37.7250, -122.2000), null, null, ["28R/10L"], null);

    private static TaxiRoute NewRoute() => new() { Segments = [], HoldShortPoints = [] };

    private static AircraftModel GroundAircraft() => GroundAircraft(new LatLon(37.72, -122.22));

    private static AircraftModel GroundAircraft(LatLon position) =>
        new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            FlightRules = "IFR",
            IsOnGround = true,
            CurrentPhase = "At Parking",
            Position = position,
        };

    private static AircraftModel Taxiing(string callsign) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            FlightRules = "IFR",
            IsOnGround = true,
            CurrentPhase = "Taxiing",
        };

    private static GroundViewModel CapturingGround(List<(string Callsign, string Command, string Initials)> sent) =>
        new(
            new ServerConnection(),
            sendCommand: (callsign, command, initials) =>
            {
                sent.Add((callsign, command, initials));
                return Task.CompletedTask;
            },
            onSelectionChanged: null,
            preferences: null
        )
        {
            RoomActiveRunways = () => new Dictionary<string, IReadOnlyList<string>>(),
            SessionAutoCrossRunwayMode = () => AutoCrossRunwayMode.Off,
        };

    private static ContextMenu OpenMenu(IMenuHost host, MenuPoint point, string behind)
    {
        AircraftModel ac = GroundAircraft();
        var window = new Window { Width = 900, Height = 900 };
        window.Show();
        ContextMenu menu = AircraftMenuBuilder.Build(ac, new MenuClick(ac.Callsign, null, point, []) { Behind = behind }, host, _ => []);
        menu.Open(window);
        Dispatcher.UIThread.RunJobs();
        menu.UpdateLayout();
        return menu;
    }

    private static MenuFlyout OpenStripFlyout(IMenuHost host, MenuPoint point, string id)
    {
        ContextMenu menu = OpenMenu(host, point, Traffic);
        Button button = StripButton(menu, id);
        QuickCommandStrip.OpenSubmenu(button);
        Dispatcher.UIThread.RunJobs();
        MenuFlyout flyout = Assert.IsType<MenuFlyout>(FlyoutBase.GetAttachedFlyout(button));
        Assert.True(flyout.IsOpen);
        return flyout;
    }

    private static List<string> StripTags(ContextMenu menu) =>
        menu.Items.OfType<MenuItem>().FirstOrDefault(QuickCommandStrip.IsStrip) is { } strip
            ? [.. QuickCommandStrip.Buttons(strip).Select(b => (string)b.Tag!)]
            : [];

    private static Button StripButton(ContextMenu menu, string id) =>
        QuickCommandStrip.Buttons(Assert.Single(menu.Items.OfType<MenuItem>(), QuickCommandStrip.IsStrip)).Single(b => (string)b.Tag! == id);

    private static TaxiToRunwayPanel Panel(MenuFlyout flyout) =>
        Assert.IsType<TaxiToRunwayPanel>(Assert.Single(flyout.Items.OfType<MenuItem>()).Header);

    private static (GroundView View, MainViewModel Main) GroundHarness(AircraftModel? selected)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        main.Aircraft.Clear();
        if (selected is not null)
        {
            main.Aircraft.Add(selected);
            main.Ground.SelectedAircraft = selected;
        }

        var view = new GroundView { DataContext = main.Ground };
        var host = new Grid { DataContext = main };
        host.Children.Add(view);
        return (view, main);
    }

    private static Control Parent(Control view) => (Control)view.Parent!;

    private static void Show(Control content) => new Window { Content = content }.ShowAndRunLayout();

    private static GroundNodeDto OakNode(string type, string name) =>
        MenuGoldenFixtures.OakLayoutForClient.Nodes.First(n => (n.Type == type) && (n.Name == name));

    private static List<string> Labels(IEnumerable<object?> items) =>
        [
            .. items.Select(i =>
                i switch
                {
                    Avalonia.Controls.Separator => Separator,
                    MenuItem m => MenuItemText.Of(m) ?? "",
                    _ => i?.GetType().Name ?? "null",
                }
            ),
        ];

    private static MenuItem Item(ItemCollection items, string header)
    {
        MenuItem? item = items.OfType<MenuItem>().FirstOrDefault(m => MenuItemText.Of(m) == header);
        Assert.NotNull(item);
        return item;
    }

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
}
