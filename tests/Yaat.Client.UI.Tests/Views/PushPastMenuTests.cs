using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Situation;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The two push-back-past items: Push back past here on the point menu and the Push back past… submenu on the aircraft menu, over
/// the real client host on SFO's taxiway B, where B turns behind the aircraft, and over a <see cref="RecordingMenuHost"/> for an
/// answer that is late or has no point.
/// </summary>
public class PushPastMenuTests
{
    private const string Callsign = "SWA1204";
    private const string PushBackPast = "Push back past…";
    private const string PushBackPastHere = "Push back past here";

    [AvaloniaTheory]
    [InlineData("Taxiing")]
    [InlineData("Holding In Position")]
    [InlineData("Holding Short B5")]
    [InlineData("Holding After Pushback")]
    public void StoppedTaxier_NodeBehind_OffersPushBackPastHere(string phase)
    {
        AircraftModel aircraft = OnB(phase);

        List<Control> items = [.. PointMenu(aircraft, B5).Items.OfType<Control>()];

        int custom = items.FindIndex(item => Header(item) == "Custom taxi…");
        Assert.Equal(PushBackPastHere, Header(items[custom + 1]));
        Assert.Equal("PUSHP B B5 SW", MenuCommandText.GetCommand(items[custom + 1]));
        Assert.IsType<Separator>(items[custom + 2]);
        Assert.Equal("Warp here", Header(items[custom + 3]));
        Assert.DoesNotContain(PointMenu(aircraft, Ahead).Items.OfType<MenuItem>(), item => Header(item) == PushBackPastHere);
    }

    /// <summary>The header names the facing the aircraft keeps, and each row its point, its tow, its command and what the stop is like.</summary>
    [AvaloniaFact]
    public async Task StoppedTaxier_AircraftMenu_ListsThePointsWithTheFacingInTheHeader()
    {
        MenuItem submenu = Entry(AircraftMenu(OnB("Holding In Position")))!;
        Assert.Equal([PushPastSubmenu.FindingText], Texts(submenu));

        submenu.IsSubMenuOpen = true;
        await HangGuard.UntilAsync(() => submenu.Items.Count > 1, "the list of points");

        Assert.Equal(
            [
                "Push back past · stays facing southwest",
                "B5 · ends facing south · stops in taxiway B4's clearance · 300 ft tow — PUSHP B B5 SW",
                "spot 11 · ends facing south · stops in taxiway B4's clearance · 580 ft tow — PUSHP B $11 SW",
                "B4 · ends facing south · 700 ft tow — PUSHP B B4 SW",
                "T9 · ends facing south · stops in taxiway B3's clearance · 930 ft tow — PUSHP B T9 SW",
                "B3 · ends facing south · 1,120 ft tow, long — PUSHP B B3 SW",
                "B2 · stops in taxiway B1's clearance · 1,720 ft tow, long — PUSHP B B2 SW",
            ],
            Texts(submenu)
        );
        Assert.Equal([false, true, true, true, true, true, true], submenu.Items.OfType<MenuItem>().Select(item => item.IsEnabled));
    }

    [AvaloniaFact]
    public void RollingTaxier_ShowsTheGrayedItem_AndNoPointItem()
    {
        AircraftModel aircraft = OnB("Taxiing");
        aircraft.GroundSpeed = 4;

        MenuItem entry = Entry(AircraftMenu(aircraft))!;

        Assert.Equal("Push back past… · hold the aircraft first", Header(entry));
        Assert.False(entry.IsEnabled);
        Assert.Empty(entry.Items);
        Assert.DoesNotContain(PointMenu(aircraft, B5).Items.OfType<MenuItem>(), item => Header(item) == PushBackPastHere);
    }

    /// <summary>
    /// In each situation an aircraft stands on a taxiway in, the quick commands hold the item as a text row under the icon strip, and
    /// its submenu fills as the one under All commands does.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("Taxiing", AircraftSituation.Taxiing)]
    [InlineData("Holding In Position", AircraftSituation.HoldingOnGround)]
    [InlineData("Holding After Pushback", AircraftSituation.HoldingOnGround)]
    [InlineData("Holding Short B5", AircraftSituation.HoldingShort)]
    public async Task StoppedTaxier_QuickCommands_HoldTheItemWithItsSubmenu(string phase, AircraftSituation situation)
    {
        AircraftModel aircraft = OnB(phase);
        aircraft.Situation = situation;
        ContextMenu menu = AircraftMenu(aircraft);
        MenuItem quick = Assert.IsType<MenuItem>(QuickEntry(menu));
        MenuItem underAllCommands = Entry(menu)!;

        quick.IsSubMenuOpen = true;
        underAllCommands.IsSubMenuOpen = true;
        await HangGuard.UntilAsync(() => (quick.Items.Count > 1) && (underAllCommands.Items.Count > 1), "both lists of points");

        Assert.Equal("Push back past · stays facing southwest", Texts(quick)[0]);
        Assert.Equal(Texts(underAllCommands), Texts(quick));
        List<MenuItem> root = [.. menu.Items.OfType<MenuItem>()];
        Assert.InRange(root.IndexOf(quick), root.FindIndex(QuickCommandStrip.IsStrip) + 1, root.IndexOf(AllCommandsPath.AllCommands(menu)) - 1);
    }

    [AvaloniaFact]
    public void RollingTaxier_QuickCommands_ShowTheGrayedItem()
    {
        AircraftModel aircraft = OnB("Taxiing");
        aircraft.GroundSpeed = 4;

        MenuItem quick = Assert.IsType<MenuItem>(QuickEntry(AircraftMenu(aircraft)));

        Assert.Equal("Push back past… · hold the aircraft first", Header(quick));
        Assert.False(quick.IsEnabled);
        Assert.Empty(quick.Items);
    }

    /// <summary>For a helicopter the quick commands leave the item out wherever the host would take it.</summary>
    [AvaloniaFact]
    public void ForAHelicopter_QuickCommandsHaveNoItem()
    {
        AircraftModel aircraft = OnB("Holding In Position");
        aircraft.AircraftType = "R44";
        aircraft.Situation = AircraftSituation.HoldingOnGround;

        ContextMenu menu = AircraftMenu(aircraft, new RecordingMenuHost("") { OnPushTaxiway = true });

        Assert.Contains(menu.Items.OfType<MenuItem>(), QuickCommandStrip.IsStrip);
        Assert.Null(QuickEntry(menu));
    }

    /// <summary>Off every taxiway there is nothing to push back along, stopped or rolling.</summary>
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(4)]
    public void OffAnyTaxiway_HasNoItem(double groundSpeed)
    {
        AircraftModel aircraft = OnB("Taxiing");
        Assert.NotNull(Entry(AircraftMenu(aircraft)));

        aircraft.Position = new LatLon(37.70, -122.30);
        aircraft.GroundSpeed = groundSpeed;

        Assert.Null(Entry(AircraftMenu(aircraft)));
    }

    /// <summary>On a taxiway, but a helicopter, waiting on its stand or in a phase with no push: no item.</summary>
    [AvaloniaTheory]
    [InlineData("R44", "Holding In Position", "")]
    [InlineData("B738", "Taxiing", "B12")]
    [InlineData("B738", "At Parking", "B12")]
    public void AnAircraftNoTugPushesBackAlongATaxiway_HasNoItem(string type, string phase, string stand)
    {
        AircraftModel aircraft = OnB(phase);
        aircraft.AircraftType = type;
        aircraft.ParkingSpot = stand;

        Assert.Null(Entry(AircraftMenu(aircraft, new RecordingMenuHost("") { OnPushTaxiway = true })));
    }

    /// <summary>
    /// The host is asked when the submenu opens. One closed before the answer keeps the finding row, where one still open shows the
    /// points; opened again it shows them too, without asking again, and a click sends the row's command.
    /// </summary>
    [AvaloniaFact]
    public async Task AClosedSubmenuDropsALateAnswer()
    {
        var late = new TaskCompletionSource<PushPastMenu>();
        var host = new RecordingMenuHost("") { OnPushTaxiway = true, PendingPushPast = late };
        MenuItem closed = Entry(AircraftMenu(OnB("Taxiing"), host))!;
        MenuItem open = Entry(AircraftMenu(OnB("Taxiing"), host))!;
        Assert.Empty(host.PushPastRequests);
        closed.IsSubMenuOpen = true;
        open.IsSubMenuOpen = true;
        closed.IsSubMenuOpen = false;

        // The closed one asked first, so its answer has been dropped by the time the open one shows it.
        late.SetResult(new PushPastMenu("B", "southwest", [Point("B5")]));
        await HangGuard.UntilAsync(() => open.Items.Count > 1, "the open submenu's answer");

        Assert.Equal([PushPastSubmenu.FindingText], Texts(closed));
        closed.IsSubMenuOpen = true;
        Assert.Equal(Texts(open), Texts(closed));
        Assert.Equal(2, host.PushPastRequests.Count);
        ((MenuItem)closed.Items[1]!).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([(Callsign, "PUSHP B B5 SW", "AB")], host.Sent);
    }

    [AvaloniaFact]
    public void NoPointBehind_TheSubmenuSaysSo()
    {
        MenuItem submenu = Entry(AircraftMenu(OnB("Taxiing"), new RecordingMenuHost("") { OnPushTaxiway = true }))!;

        submenu.IsSubMenuOpen = true;

        Assert.Equal([PushPastSubmenu.NoPointText], Texts(submenu));
        Assert.False(((MenuItem)submenu.Items[0]!).IsEnabled);
    }

    /// <summary>A pointed or focused row draws its tow, and leaving it takes the tow away, unless another row has taken over.</summary>
    [AvaloniaFact]
    public void PointingAtARow_DrawsItsTow_UntilItIsLeftWithNoOtherRowTakingOver()
    {
        (RecordingMenuHost host, MenuItem submenu, PushPastRow[] points) = OpenedOnTwoPoints();
        (MenuItem first, MenuItem second) = ((MenuItem)submenu.Items[1]!, (MenuItem)submenu.Items[2]!);

        Raise(first, InputElement.PointerEnteredEvent);
        first.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent));
        Assert.Equal([(Callsign, points[0])], host.TowPreviews);

        Raise(first, InputElement.PointerExitedEvent);
        Assert.Equal([(Callsign, points[0]), (Callsign, null)], host.TowPreviews);

        host.TowPreviews.Clear();
        Raise(first, InputElement.PointerEnteredEvent);
        second.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent));
        Raise(first, InputElement.PointerExitedEvent);
        Assert.Equal([(Callsign, points[0]), (Callsign, points[1])], host.TowPreviews);

        second.RaiseEvent(new FocusChangedEventArgs(InputElement.LostFocusEvent));
        Assert.Equal((Callsign, null), host.TowPreviews[^1]);
    }

    [AvaloniaFact]
    public void ClosingTheSubmenu_TakesTheTowAway()
    {
        (RecordingMenuHost host, MenuItem submenu, PushPastRow[] points) = OpenedOnTwoPoints();
        ((MenuItem)submenu.Items[2]!).RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent));

        submenu.IsSubMenuOpen = false;

        Assert.Equal([(Callsign, points[1]), (Callsign, null)], host.TowPreviews);
    }

    private static (RecordingMenuHost Host, MenuItem Submenu, PushPastRow[] Points) OpenedOnTwoPoints()
    {
        PushPastRow[] points = [Point("B5"), Point("B4")];
        var host = new RecordingMenuHost("") { OnPushTaxiway = true, PushPast = new PushPastMenu("B", "southwest", points) };
        MenuItem submenu = Entry(AircraftMenu(OnB("Taxiing"), host))!;
        submenu.IsSubMenuOpen = true;
        Assert.Equal(3, submenu.Items.Count);
        return (host, submenu, points);
    }

    private static void Raise(Control target, RoutedEvent routedEvent) =>
        target.RaiseEvent(
            new PointerEventArgs(
                routedEvent,
                target,
                new Pointer(0, PointerType.Mouse, isPrimary: true),
                rootVisual: null,
                rootVisualPosition: default,
                timestamp: 0,
                properties: default,
                modifiers: KeyModifiers.None
            )
        );

    private static PushPastRow Point(string name) =>
        new(name, 300, $"PUSHP B {name} SW", TugGoal.TaxiwayLine(SfoLayout.Value.Nodes[B5], "B", 0), null, []);

    private static readonly Lazy<AirportGroundLayout> SfoLayout = new(() =>
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.SfoLayoutForClient);
        return main.Ground.DomainLayout ?? throw new InvalidOperationException("the client has no SFO layout");
    });

    /// <summary>Where B5 meets B behind the aircraft.</summary>
    private const int B5 = 117;

    /// <summary>The node of B the aircraft's nose points at.</summary>
    private const int Ahead = 116;

    /// <summary>A stopped B738 on SFO's taxiway B, nose southwest, with B5, spot 11, B4, T9, B3 and B2 behind it.</summary>
    private static AircraftModel OnB(string phase)
    {
        (LatLon behind, LatLon ahead) = (SfoLayout.Value.Nodes[B5].Position, SfoLayout.Value.Nodes[Ahead].Position);
        var heading = new TrueHeading(GeoMath.BearingTo(behind, ahead));
        return new AircraftModel
        {
            Callsign = Callsign,
            AircraftType = "B738",
            FlightRules = "IFR",
            IsOnGround = true,
            CurrentPhase = phase,
            Situation = AircraftSituation.Taxiing,
            Position = GeoMath.ProjectPoint(behind, heading, GeoMath.DistanceNm(behind, ahead) / 2.0),
            Heading = heading,
        };
    }

    private static ContextMenu AircraftMenu(AircraftModel aircraft) => AircraftMenu(aircraft, ClientHost(aircraft));

    private static ContextMenu AircraftMenu(AircraftModel aircraft, IMenuHost host) =>
        AircraftMenuBuilder.Build(aircraft, new MenuClick(Callsign, null, null, []), host, _ => []);

    private static ContextMenu PointMenu(AircraftModel aircraft, int nodeId)
    {
        GroundNodeDto node = MenuGoldenFixtures.SfoLayoutForClient.Nodes.Single(n => n.Id == nodeId);
        var point = new MenuPoint(new LatLon(node.Latitude, node.Longitude), node, null, [], null);
        return AircraftMenuBuilder.Build(aircraft, new MenuClick(Callsign, null, point, []), ClientHost(aircraft), _ => []);
    }

    private static ClientMenuHost ClientHost(AircraftModel aircraft)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Aircraft.Clear();
        main.Aircraft.Add(aircraft);
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.SfoLayoutForClient);
        return new ClientMenuHost(main, aircraft, new Border());
    }

    /// <summary>Push back past… under All commands › Taxi; null when the menu leaves it out.</summary>
    private static MenuItem? Entry(ContextMenu menu) =>
        AllCommandsPath.FindGroup(menu, MenuCategory.Taxi)?.Items.OfType<MenuItem>().SingleOrDefault(IsPushBackPast);

    /// <summary>Push back past… among the quick commands, at the menu's top level; null when the menu leaves it out.</summary>
    private static MenuItem? QuickEntry(ContextMenu menu) => menu.Items.OfType<MenuItem>().SingleOrDefault(IsPushBackPast);

    private static bool IsPushBackPast(MenuItem item) => Header(item)?.StartsWith(PushBackPast, StringComparison.Ordinal) == true;

    private static string? Header(Control item) => (item as MenuItem)?.Header?.ToString();

    private static List<string?> Texts(MenuItem submenu) => [.. submenu.Items.OfType<MenuItem>().Select(Header)];
}
