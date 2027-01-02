using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Ground;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Situation;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// A menu that covers the taxi route a pointed row previews fades to 15 %, the row staying solid: first whether a route runs
/// under a screen rectangle, asked of the real client host over ground views showing the real KOAK layout, then the fade
/// itself on every menu that previews a route, with a settable answer.
/// </summary>
public sealed class RoutePreviewFadeTests : IDisposable
{
    private readonly IDisposable _navData = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
    private readonly List<Window> _windows = [];
    private readonly List<ContextMenu> _menus = [];

    public void Dispose()
    {
        foreach (ContextMenu menu in _menus)
        {
            // A window closed under a menu with nested submenus open throws in Avalonia's own teardown.
            menu.Close();
        }

        foreach (Window window in _windows)
        {
            window.Close();
        }

        Dispatcher.UIThread.RunJobs();
        _navData.Dispose();
    }

    // --- Where a ground view draws a route ---------------------------------------------------

    [AvaloniaFact]
    public void RouteUnderTheArea_IsUnder()
    {
        OakView oak = ShowOak();

        Assert.True(oak.IsUnder(oak.OnStraight(), 10));
    }

    [AvaloniaFact]
    public void RouteBesideTheArea_IsNotUnder()
    {
        OakView oak = ShowOak();

        Assert.False(oak.IsUnder(oak.Beside(), 10));
    }

    /// <summary>An area over the bow of a turn, clear of the straight line between the turn's ends.</summary>
    [AvaloniaFact]
    public void OnlyAnArcUnderTheArea_IsUnder()
    {
        OakView oak = ShowOak();
        (GroundArc arc, LatLon from, LatLon to) = oak.WidestArc();
        oak.Fit(from, to);
        (double lat, double lon) = arc.ToBezier().Evaluate(0.5);
        Point bow = oak.At(new LatLon(lat, lon));
        double toChord = Distance(bow, oak.At(from), oak.At(to));
        Assert.True(toChord > 20, $"The turn bows {toChord:F1} px off its chord.");

        Assert.True(oak.IsUnder(bow, 3));
    }

    [AvaloniaFact]
    public void RouteOutsideTheCanvas_IsNotUnder()
    {
        OakView oak = ShowOak();
        LatLon end = oak.PositionOnStraight();
        // The canvas's west edge moves east of the point, so the route's stretch there is off the map.
        oak.Canvas.Viewport.CenterLon = end.Lon + (oak.Canvas.Viewport.CenterLon - oak.LonAt(-60));
        Point outside = oak.At(end);
        Assert.True(outside.X < -20, $"The stretch is at {outside}.");

        Assert.False(oak.IsUnder(outside, 10));
    }

    [AvaloniaFact]
    public void MapRotatedAndZoomed_TheAreaFollowsTheRoute()
    {
        OakView oak = ShowOak();
        Point before = oak.OnStraight();
        oak.Canvas.Viewport.RotationDeg = 73;
        oak.Canvas.Viewport.Zoom *= 1.4;

        Assert.NotEqual(before, oak.OnStraight());
        Assert.True(oak.IsUnder(oak.OnStraight(), 10));
        Assert.False(oak.IsUnder(oak.Beside(), 10));
    }

    /// <summary>Only the second ground view is on show, and the host asks it as well.</summary>
    [AvaloniaFact]
    public void SecondGroundViewShowsTheRoute_IsUnder()
    {
        MainViewModel main = OakMain(out AircraftModel aircraft);
        GroundViewModel second = main.OpenExtraGroundView("OAK").Vm;
        second.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        OakView oak = Show(main, second, aircraft);

        Assert.True(oak.IsUnder(oak.OnStraight(), 10));
        Assert.False(oak.IsUnder(oak.Beside(), 10));
    }

    [AvaloniaFact]
    public void HiddenView_OrLayoutLayerOff_OrClosedView_IsNotUnder()
    {
        OakView oak = ShowOak();
        Point at = oak.OnStraight();
        oak.View.IsVisible = false;
        Assert.False(oak.IsUnder(at, 10));
        oak.View.IsVisible = true;
        Assert.True(oak.IsUnder(at, 10));

        oak.Model.ShowYaatLayout = false;
        Assert.False(oak.IsUnder(at, 10));
        oak.Model.ShowYaatLayout = true;
        Assert.True(oak.IsUnder(at, 10));

        IReadOnlyList<PixelRect> area = oak.Area(at, 10);
        oak.Window.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.False(oak.Host.IsRouteUnder(oak.Route, area));
    }

    // --- The fade ----------------------------------------------------------------------------

    /// <summary>By the strip icon: the menu and the flyout fade while the row pointed at previews a route under them.</summary>
    [AvaloniaFact]
    public void PointedRowsRouteUnderTheMenu_MenuAndFlyoutFade_TheRowStaysSolid()
    {
        OpenedMenu open = OpenTaxiHere(out TaxiRoute covered, out _);

        open.PointAt(Rows(open)[0]);

        open.AssertFadedAround(Rows(open)[0]);
        (TaxiRoute asked, IReadOnlyList<PixelRect> areas) = open.Host.CoverQuestions[^1];
        Assert.Same(covered, asked);
        Assert.Equivalent(open.Popups.Select(ScreenArea), areas, strict: true);
    }

    [AvaloniaFact]
    public void PointedRowsRouteBesideTheMenu_AllSolid()
    {
        OpenedMenu open = OpenTaxiHere(out _, out _);

        open.PointAt(Rows(open)[1]);
        open.AssertSolid();

        open.PointAt(Rows(open)[0]);
        open.AssertFadedAround(Rows(open)[0]);
        open.PointAt(Rows(open)[1]);
        open.AssertSolid();
    }

    /// <summary>From one covering row to the next nothing turns solid on the way; off the rows everything does.</summary>
    [AvaloniaFact]
    public void MovingToTheNextRow_NeverPassesThroughSolid_LeavingTheRowsRestores()
    {
        OpenedMenu open = OpenTaxiHere(out _, out TaxiRoute beside);
        open.Host.CoveredRoutes.Add(beside);
        (Button first, Button second) = (Rows(open)[0], Rows(open)[1]);
        open.PointAt(first);
        List<string> changes = [];
        first.PointerExited += (_, _) => changes.Add("first left");
        second.PointerEntered += (_, _) => changes.Add("second entered");
        first.PropertyChanged += (_, e) => AddOpacity(changes, "first", e);
        second.PropertyChanged += (_, e) => AddOpacity(changes, "second", e);
        // The two rows' own parts change with the pointer; of everything else, nothing about its look may.
        foreach (Visual other in open.Drawn().Where(part => !IsPartOf(part, first) && !IsPartOf(part, second)))
        {
            other.PropertyChanged += (_, e) => AddLook(changes, "another part", e);
        }

        open.PointAt(second);

        // The exit comes before the enter, and neither row nor anything else changes in between.
        Assert.Equal(["first left", "first 0.15", "second 1", "second entered"], changes);
        open.AssertFadedAround(second);

        open.PointAway();
        open.AssertSolid();
    }

    /// <summary>The first row takes the focus and previews its route, and Down the next one's, over a solid menu.</summary>
    [AvaloniaFact]
    public void KeyboardFocus_PreviewsButNeverFades()
    {
        OpenedMenu open = OpenTaxiHere(out TaxiRoute covered, out _);

        Assert.True(Rows(open)[0].IsKeyboardFocusWithin);
        Assert.Same(covered, open.Host.RoutePreviews[^1]);
        Assert.Empty(open.Host.CoverQuestions);
        open.AssertSolid();

        open.Press(Key.Down);
        open.Press(Key.Up);
        Assert.Same(covered, open.Host.RoutePreviews[^1]);
        open.AssertSolid();
    }

    /// <summary>The focused row's ring is drawn over the popup, not in it, and fades with the rest unless it rings the pointed row.</summary>
    [AvaloniaFact]
    public void FocusRing_FadesUnlessItIsThePointedRows()
    {
        OpenedMenu open = OpenTaxiHere(out _, out TaxiRoute beside);
        open.Host.CoveredRoutes.Add(beside);
        (Button first, Button second) = (Rows(open)[0], Rows(open)[1]);
        Assert.Equal(1, RingOf(first).Opacity);

        open.PointAt(second);
        Assert.Equal(RoutePreviewFade.FadedOpacity, RingOf(first).Opacity);
        open.Press(Key.Down);
        Assert.Equal(1, RingOf(second).Opacity);
        open.Press(Key.Up);
        Assert.Equal(RoutePreviewFade.FadedOpacity, RingOf(first).Opacity);

        open.PointAway();
        Assert.Equal(1, RingOf(first).Opacity);
        open.AssertSolid();
    }

    private static Control RingOf(Control row) =>
        Assert.Single(AdornerLayer.GetAdornerLayer(row)!.Children, adorner => AdornerLayer.GetAdornedElement(adorner) == row);

    [AvaloniaFact]
    public void Escape_Restores_AndTheFlyoutOpensSolidAgain()
    {
        OpenedMenu open = OpenTaxiHere(out _, out _);
        open.PointAt(Rows(open)[0]);

        open.Press(Key.Escape);

        Assert.False(open.Flyout!.IsOpen);
        Assert.True(open.Menu.IsOpen);
        open.AssertSolid();
        open.PointAway();
        QuickCommandStrip.OpenSubmenu(StripButton(open.Menu, MenuIds.PointTaxiHere));
        open.Settle();
        Assert.True(open.Flyout.IsOpen);
        open.AssertSolid();
        open.PointAt(Rows(open)[0]);
        open.AssertFadedAround(Rows(open)[0]);
    }

    /// <summary>The faded rows still take the mouse: one is hit through the fade, and its click sends and leaves all solid.</summary>
    [AvaloniaFact]
    public void FadedRow_TakesTheClick_WhichRestores()
    {
        OpenedMenu open = OpenTaxiHere(out _, out TaxiRoute beside);
        open.Host.CoveredRoutes.Add(beside);
        open.PointAt(Rows(open)[0]);
        Button faded = Rows(open)[1];
        Assert.Equal(RoutePreviewFade.FadedOpacity, EffectiveOpacity(faded), 6);
        Point at = open.CentreOf(faded);
        HitTest.RenderUntilHit(open.Window, at, faded);
        Assert.Equal(RoutePreviewFade.FadedOpacity, EffectiveOpacity(faded), 6);

        open.Window.MouseDown(at, MouseButton.Left);
        open.Window.MouseUp(at, MouseButton.Left);
        open.Settle();

        Assert.Equal(["TAXI B #7"], open.Host.Sent.Select(sent => sent.Command));
        Assert.False(open.Menu.IsOpen);
        open.AssertSolid();
    }

    /// <summary>Menu, All Commands, its group and the entry's submenu: four popups, all but the pointed row faded.</summary>
    [AvaloniaFact]
    public void ByTheTextRow_EveryOpenSubmenuFades()
    {
        OpenedMenu open = OpenAircraftMenu(PresetHost("Near", "Mid"));
        MenuItem entry = open.OpenAllCommands(MenuIds.GroundTaxiPreset);
        Assert.True(open.Popups.Count >= 3, $"{open.Popups.Count} popups are open.");
        MenuItem row = PresetRow(entry.Items, "TAXI Near");

        open.PointAt(row);
        open.AssertFadedAround(row);

        open.PointAt(PresetRow(entry.Items, "TAXI Mid"));
        open.AssertSolid();

        open.PointAt(row);
        entry.IsSubMenuOpen = false;
        open.Settle();
        open.AssertSolid();
    }

    /// <summary>A preset that went keeps its row, dimmed by a refill under the fade, and is dimmed again after it.</summary>
    [AvaloniaFact]
    public void PresetFlyout_ARowDimmedWhileFaded_IsDimmedAfterwards()
    {
        OpenedMenu open = OpenAircraftMenu(PresetHost("Near", "Mid", "Far"));
        MenuFlyout flyout = open.OpenStrip(MenuIds.GroundTaxiPreset);
        MenuItem gone = PresetRow(flyout.Items, "TAXI Far");
        open.PointAt(PresetRow(flyout.Items, "TAXI Near"));

        open.Host.PresetTaxiChoices.RemoveAll(preset => preset.Name == "Far");
        open.Tick();
        Assert.Equal(RoutePreviewFade.FadedOpacity, gone.Opacity);
        open.AssertFadedAround(PresetRow(flyout.Items, "TAXI Near"));

        open.PointAt(PresetRow(flyout.Items, "TAXI Mid"));
        Assert.Equal(MenuGlyphRowTemplate.DimmedOpacity, gone.Opacity);
        Assert.Equal(1, open.Menu.Opacity);
    }

    /// <summary>A refill that answers another route for the pointed preset asks again, both ways; one that drops it restores.</summary>
    [AvaloniaFact]
    public void PresetFlyout_ARefillWithANewRoute_AsksAgain()
    {
        OpenedMenu open = OpenAircraftMenu(PresetHost("Near", "Mid"));
        MenuFlyout flyout = open.OpenStrip(MenuIds.GroundTaxiPreset);
        MenuItem row = PresetRow(flyout.Items, "TAXI Near");
        open.PointAt(row);
        open.AssertFadedAround(row);
        TaxiRouteRow covering = open.Host.PresetTaxiChoices[0];

        open.Host.PresetTaxiChoices[0] = covering with { Preview = NewRoute() };
        open.Tick();
        Assert.Same(open.Host.PresetTaxiChoices[0].Preview, open.Host.CoverQuestions[^1].Route);
        open.AssertSolid();

        open.Host.PresetTaxiChoices[0] = covering;
        open.Tick();
        open.AssertFadedAround(row);

        open.Host.PresetTaxiChoices.RemoveAt(0);
        open.Tick();
        Assert.Equal(1, open.Menu.Opacity);
    }

    [AvaloniaFact]
    public void TaxiToRunwayFlyout_Fades_AndATabChangeRestores()
    {
        OpenedMenu open = OpenAircraftMenu(RunwayHost());
        MenuFlyout flyout = open.OpenStrip(MenuIds.GroundTaxiToRunway);
        Button row = Rows(open)[0];
        open.PointAt(row);
        open.AssertFadedAround(row);

        open.Press(Key.Right);

        TaxiToRunwayPanel panel = Assert.IsType<TaxiToRunwayPanel>(Assert.Single(flyout.Items.OfType<MenuItem>()).Header);
        Assert.Equal(1, panel.Strip.SelectedIndex);
        Assert.DoesNotContain(row, panel.Rows);
        open.AssertSolid();
        Assert.Equal(1, row.Opacity);
    }

    /// <summary>The runway-surface flyout has its own tabs over the same rows as Taxi here.</summary>
    [AvaloniaFact]
    public void PointTaxiToRunwayFlyout_Fades_AndATabChangeRestores()
    {
        var host = new RecordingMenuHost("");
        TaxiRoute route = NewRoute();
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via B", "TAXI B RWY", route, []));
        host.RunwayHoldShortTargets["28R"] = [new RunwayHoldShortTarget(TaxiNode, "At B", ["nearest"])];
        host.RunwayHoldShortTargets["10L"] = [new RunwayHoldShortTarget(TaxiNode, "At B", ["nearest"])];
        host.CoveredRoutes.Add(route);
        OpenedMenu open = OpenPointMenu(host, new MenuPoint(new LatLon(37.7250, -122.2000), null, null, ["28R/10L"], null));
        open.OpenStrip(MenuIds.PointTaxiToRunway);
        Button row = Rows(open)[0];
        open.PointAt(row);
        open.AssertFadedAround(row);
        host.CoveredRoutes.Clear();

        open.Press(Key.Right);

        Assert.DoesNotContain(row, Rows(open));
        open.AssertSolid();
    }

    /// <summary>A lone route is a row of the menu itself, which fades around it; closing the menu restores.</summary>
    [AvaloniaFact]
    public void LoneRouteItem_TheMenuFadesAroundIt()
    {
        var host = new RecordingMenuHost("");
        TaxiRoute route = NewRoute();
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via B", "TAXI B", route, []));
        host.CoveredRoutes.Add(route);
        OpenedMenu open = OpenPointMenu(host, NodePoint());
        MenuItem row = Assert.Single(open.Menu.Items.OfType<MenuItem>(), item => (item.Header as string) == "Taxi via B");

        open.PointAt(row);
        open.AssertFadedAround(row);

        open.PointAway();
        open.AssertSolid();

        open.PointAt(row);
        open.AssertFadedAround(row);
        open.Menu.Close();
        open.Settle();
        open.AssertSolid();
    }

    /// <summary>The menu a drawn route ends in opens over the route's end on the real map, and asks its own view.</summary>
    [AvaloniaFact]
    public void DrawnRouteMenu_FadesOverItsRoute()
    {
        MainViewModel main = OakMain(out AircraftModel aircraft);
        OakView oak = Show(main, main.Ground, aircraft);
        main.Ground.SelectedAircraft = aircraft;
        main.Ground.StartDrawRoute(aircraft);
        GroundNodeDto end = main.Ground.GetNode(19)!;
        Point at = oak.Canvas.TranslatePoint(oak.At(new LatLon(end.Latitude, end.Longitude)), oak.Window)!.Value;
        HitTest.RenderUntilHit(oak.Window, at, oak.Canvas);
        oak.Window.MouseDown(at, MouseButton.Right);
        oak.Window.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        ContextMenu menu = Assert.Single(oak.Window.GetVisualDescendants().OfType<ContextMenu>());
        var open = new OpenedMenu(oak.Window, new RecordingMenuHost(""), menu);
        MenuItem row = menu.Items.OfType<MenuItem>().First(item => item.IsEnabled);

        open.PointAt(row);
        Assert.NotNull(main.Ground.PreviewRoute);
        open.AssertFadedAround(row);

        open.PointAway();
        open.AssertSolid();
        oak.Canvas.Viewport.CenterLon += 1;
        open.PointAt(row);
        open.AssertSolid();
        menu.Close();
    }

    /// <summary>
    /// A submenu that opens or closes while the mouse rests on a row moves what covers the route, so the fade is asked again:
    /// here the route runs under the submenu alone.
    /// </summary>
    [AvaloniaFact]
    public void ASubmenuOpeningOrClosingUnderAPointedRow_AsksAgain()
    {
        (OpenedMenu open, MenuItem row, MenuItem other, PixelRect over) = OpenLoneRouteBesideASubmenu();
        var fade = new RoutePreviewFade((_, areas) => areas.Contains(over));
        TaxiRoute route = NewRoute();
        fade.Follow(row, () => route);

        open.OpenSubmenu(other);
        open.PointAt(row);
        open.AssertFadedAround(row);

        other.IsSubMenuOpen = false;
        open.Settle();
        open.AssertSolid();

        open.OpenSubmenu(other);
        open.AssertFadedAround(row);
    }

    /// <summary>A closed menu watches nothing, so no popup asks a question for it afterwards.</summary>
    [AvaloniaFact]
    public void AfterTheMenuClosed_AnotherMenusPopups_AskNothing()
    {
        (OpenedMenu open, MenuItem row, MenuItem other, _) = OpenLoneRouteBesideASubmenu();
        int asked = 0;
        var fade = new RoutePreviewFade(
            (_, _) =>
            {
                asked++;
                return true;
            }
        );
        TaxiRoute route = NewRoute();
        fade.Follow(row, () => route);
        open.PointAt(row);
        open.Menu.Close();
        open.Settle();
        int before = asked;

        (OpenedMenu next, _, MenuItem nextOther, _) = OpenLoneRouteBesideASubmenu();
        next.OpenSubmenu(nextOther);
        nextOther.IsSubMenuOpen = false;
        other.IsSubMenuOpen = true;
        next.Settle();

        Assert.Equal(before, asked);
    }

    /// <summary>
    /// A menu with one route row and a submenu, the submenu opened once (so its looks are remembered solid) and closed, with
    /// the screen area it took. The menu's own host finds no route under anything.
    /// </summary>
    private (OpenedMenu Open, MenuItem Row, MenuItem Submenu, PixelRect Over) OpenLoneRouteBesideASubmenu()
    {
        var host = new RecordingMenuHost("");
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via B", "TAXI B", NewRoute(), []));
        OpenedMenu open = OpenPointMenu(host, NodePoint());
        MenuItem row = Assert.Single(open.Menu.Items.OfType<MenuItem>(), item => (item.Header as string) == "Taxi via B");
        // The point menu has no submenu of its own.
        var submenu = new MenuItem { Header = "More", ItemsSource = new[] { new MenuItem { Header = "Held" } } };
        open.Menu.Items.Add(submenu);
        open.Settle();
        PixelRect over = ScreenArea(open.OpenSubmenu(submenu));
        submenu.IsSubMenuOpen = false;
        open.Settle();
        return (open, row, submenu, over);
    }

    private static readonly GroundNodeDto TaxiNode = new(7, 37.7210, -122.2200, "TaxiwayIntersection", null, null, null, null);

    private static MenuPoint NodePoint() => new(new LatLon(TaxiNode.Latitude, TaxiNode.Longitude), TaxiNode, null, [], null);

    private static TaxiRoute NewRoute() => new() { Segments = [], HoldShortPoints = [] };

    private static AircraftModel GroundAircraft(string phase) =>
        new()
        {
            Callsign = "AAL202",
            AircraftType = "B738",
            FlightRules = "IFR",
            IsOnGround = true,
            CurrentPhase = phase,
            Situation = (phase == "Taxiing") ? AircraftSituation.Taxiing : AircraftSituation.AtParking,
            HasActiveTaxiRoute = phase == "Taxiing",
            Position = new LatLon(37.72, -122.22),
        };

    /// <summary>The Taxi here flyout by its strip icon over two routes, the first of them under the menu.</summary>
    private OpenedMenu OpenTaxiHere(out TaxiRoute covered, out TaxiRoute beside)
    {
        (covered, beside) = (NewRoute(), NewRoute());
        var host = new RecordingMenuHost("");
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via A", "TAXI A #7", covered, []));
        host.TaxiChoices.Add(new MenuCommandChoice("Taxi via B", "TAXI B #7", beside, []));
        host.CoveredRoutes.Add(covered);
        OpenedMenu open = OpenPointMenu(host, NodePoint());
        open.OpenStrip(MenuIds.PointTaxiHere);
        return open;
    }

    private OpenedMenu OpenPointMenu(RecordingMenuHost host, MenuPoint point) => Open(host, GroundAircraft("At Parking"), point);

    private OpenedMenu OpenAircraftMenu(RecordingMenuHost host) => Open(host, GroundAircraft("Taxiing"), null);

    private OpenedMenu Open(RecordingMenuHost host, AircraftModel aircraft, MenuPoint? point)
    {
        var window = new Window { Width = 1600, Height = 1000 };
        _windows.Add(window);
        window.Show();
        ContextMenu menu = AircraftMenuBuilder.Build(aircraft, new MenuClick(aircraft.Callsign, null, point, []), host, _ => []);
        _menus.Add(menu);
        menu.Open(window);
        var open = new OpenedMenu(window, host, menu);
        open.Settle();
        return open;
    }

    private static RecordingMenuHost HostWithIcon(string id) =>
        new("")
        {
            Session = new(
                "AB",
                false,
                VfrCommandsForIfr.None,
                _ => [new CatalogQuickCommandEntry(id, null)],
                SoloAdvisoryPrefill.TrueValues,
                false,
                CommandScheme.Default(),
                ShowQuickCommandIcons: true,
                ActiveTcp: null,
                ActivePositionCallsign: null,
                ActiveTrackFacilityId: null,
                PrimaryAirportId: null,
                Student: null
            ),
        };

    /// <summary>A host answering these presets, nearest first, the first one's route under the menu.</summary>
    private static RecordingMenuHost PresetHost(params string[] names)
    {
        RecordingMenuHost host = HostWithIcon(MenuIds.GroundTaxiPreset);
        host.PresetTaxiChoices.AddRange(names.Select((name, index) => Preset(name, 1000 * (index + 1))));
        host.CoveredRoutes.Add(host.PresetTaxiChoices[0].Preview);
        return host;
    }

    private static TaxiRouteRow Preset(string name, double feet) =>
        new(TaxiRouteRow.PresetBadge, name, null, null, false, "via T U", feet, $"TAXI {name}", NewRoute(), []);

    /// <summary>A host answering two searched runway ends of one preset each, the first end's route under the menu.</summary>
    private static RecordingMenuHost RunwayHost()
    {
        RecordingMenuHost host = HostWithIcon(MenuIds.GroundTaxiToRunway);
        var runway = new RunwayIdentifier("12", "30");
        List<TaxiToRunwayEnd> ends =
        [
            new("30", runway, TaxiToRunwayEndRole.Assigned, TaxiToRunwayEndState.Ready, [Preset("Near", 1000)]),
            new("12", runway, TaxiToRunwayEndRole.Other, TaxiToRunwayEndState.Ready, [Preset("Far", 2000)]),
        ];
        host.CoveredRoutes.Add(ends[0].Rows[0].Preview);
        host.TaxiToRunway = new TaxiToRunwayMenu(
            new TaxiToRunwayEndList(ends, _ => throw new InvalidOperationException("Both ends are searched already."))
        );
        return host;
    }

    private static IReadOnlyList<Button> Rows(OpenedMenu open) =>
        Assert.IsType<TaxiToRunwayPanel>(Assert.Single(open.Flyout!.Items.OfType<MenuItem>()).Header).Rows;

    private static MenuItem PresetRow(ItemCollection items, string command) =>
        Assert.Single(items.OfType<MenuItem>(), item => (item.Header as MenuCommandRow)?.Command == command);

    private static Button StripButton(ContextMenu menu, string id) =>
        QuickCommandStrip.Buttons(Assert.Single(menu.Items.OfType<MenuItem>(), QuickCommandStrip.IsStrip)).Single(b => (string)b.Tag! == id);

    private static PixelRect ScreenArea(Control popup) =>
        new(popup.PointToScreen(default), popup.PointToScreen(new Point(popup.Bounds.Width, popup.Bounds.Height)));

    private static void AddOpacity(List<string> changes, string what, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.OpacityProperty)
        {
            changes.Add(FormattableString.Invariant($"{what} {e.NewValue}"));
        }
    }

    private static void AddLook(List<string> changes, string what, AvaloniaPropertyChangedEventArgs e)
    {
        if (
            (e.Property == Visual.OpacityProperty)
            || (e.Property == Border.BackgroundProperty)
            || (e.Property == Border.BorderBrushProperty)
            || (e.Property == Border.BoxShadowProperty)
        )
        {
            changes.Add(FormattableString.Invariant($"{what} {e.Property.Name} {e.NewValue}"));
        }
    }

    private static bool IsPartOf(Visual part, Visual row) => (part == row) || row.IsVisualAncestorOf(part);

    private static double EffectiveOpacity(Visual visual) => visual.GetSelfAndVisualAncestors().Aggregate(1.0, (sum, part) => sum * part.Opacity);

    /// <summary>
    /// An open menu, what its popups looked like when each was first settled (nothing faded), and the mouse over it, which is
    /// real: it moves in the window and hits what the last frame shows there.
    /// </summary>
    private sealed class OpenedMenu(Window window, RecordingMenuHost host, ContextMenu menu)
    {
        private readonly Dictionary<Visual, (double Opacity, IBrush? Background, IBrush? Border, BoxShadows Shadow)> _solid = [];

        public Window Window { get; } = window;

        public RecordingMenuHost Host { get; } = host;

        public ContextMenu Menu { get; } = menu;

        public MenuFlyout? Flyout { get; private set; }

        /// <summary>The content of each open popup, the menu first.</summary>
        public List<Control> Popups { get; } = [menu];

        public IEnumerable<Visual> Drawn() => Popups.SelectMany(popup => popup.GetSelfAndVisualDescendants());

        public MenuFlyout OpenStrip(string id)
        {
            Button button = StripButton(Menu, id);
            QuickCommandStrip.OpenSubmenu(button);
            Settle();
            Flyout = Assert.IsType<MenuFlyout>(FlyoutBase.GetAttachedFlyout(button));
            Assert.True(Flyout.IsOpen);
            Popups.Add((Control)Flyout.Popup.Child!);
            Settle();
            Remember();
            return Flyout;
        }

        /// <summary>Opens a submenu of the menu and returns its popup's content; the first time, its looks are remembered.</summary>
        public Control OpenSubmenu(MenuItem item)
        {
            item.IsSubMenuOpen = true;
            Settle();
            Control content = item.GetVisualDescendants().OfType<Popup>().First(popup => popup.IsOpen).Child!;
            if (!Popups.Contains(content))
            {
                Popups.Add(content);
                Settle();
                Remember();
            }

            return content;
        }

        /// <summary>Opens All Commands, the entry's group and the entry, each a submenu of the one before.</summary>
        public MenuItem OpenAllCommands(string id)
        {
            MenuItem entry = Flatten(AllCommandsPath.AllCommands(Menu).Items).Single(item => (item.Header as string) == MenuCatalog.Get(id).Label);
            foreach (MenuItem item in entry.GetSelfAndLogicalAncestors().OfType<MenuItem>().Reverse())
            {
                item.IsSubMenuOpen = true;
                Settle();
                Popups.Add(item.GetVisualDescendants().OfType<Popup>().First(popup => popup.IsOpen).Child!);
            }

            Settle();
            Remember();
            return entry;
        }

        private static IEnumerable<MenuItem> Flatten(ItemCollection items) =>
            items.OfType<MenuItem>().SelectMany(item => (IEnumerable<MenuItem>)[item, .. Flatten(item.Items)]);

        public void Settle()
        {
            HitTest.Render();
            foreach (Control popup in Popups)
            {
                popup.UpdateLayout();
            }

            HitTest.Render();
        }

        /// <summary>One second passes: the flyout's tick fires and the refill it posts runs.</summary>
        public void Tick()
        {
            Host.Clock.Advance(TimeSpan.FromSeconds(1));
            Settle();
        }

        public void Press(Key key)
        {
            Control focused = Assert.IsType<Control>(Window.FocusManager?.GetFocusedElement(), exactMatch: false);
            focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            Settle();
        }

        public Point CentreOf(Control row) => row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), Window)!.Value;

        public void PointAt(Control row)
        {
            if (_solid.Count == 0)
            {
                Remember();
            }

            Point at = CentreOf(row);
            HitTest.RenderUntilHit(Window, at, row);
            Window.MouseMove(at);
            Dispatcher.UIThread.RunJobs();
            Assert.True(row.IsPointerOver, "The mouse is on the row.");
        }

        /// <summary>Moves the mouse to the window's far corner, off every popup.</summary>
        public void PointAway()
        {
            Window.MouseMove(new Point(Window.Bounds.Width - 2, Window.Bounds.Height - 2));
            Dispatcher.UIThread.RunJobs();
        }

        private void Remember()
        {
            foreach (Visual part in Drawn())
            {
                _solid[part] = Look(part);
            }
        }

        private static (double Opacity, IBrush? Background, IBrush? Border, BoxShadows Shadow) Look(Visual part) =>
            (
                part.Opacity,
                part.GetValue(Border.BackgroundProperty),
                part.GetValue(Border.BorderBrushProperty),
                part.GetValue(Border.BoxShadowProperty)
            );

        /// <summary>The look the part has without a fade laid over it.</summary>
        private static (double Opacity, IBrush? Background, IBrush? Border, BoxShadows Shadow) OwnLook(Visual part) =>
            (
                Own(part, Visual.OpacityProperty),
                Own(part, Border.BackgroundProperty),
                Own(part, Border.BorderBrushProperty),
                Own(part, Border.BoxShadowProperty)
            );

        private static T Own<T>(Visual part, StyledProperty<T> property)
        {
            Optional<T> own = part.GetBaseValue(property);
            return own.HasValue ? own.Value : property.GetDefaultValue(part);
        }

        /// <summary>The border that draws a popup's surface.</summary>
        private static Border SurfaceOf(Control popup) =>
            popup.GetSelfAndVisualDescendants().OfType<Border>().First(border => border.Background is not null);

        /// <summary>
        /// Every part shown since the popups opened has its own opacity; each one still shown has no background, border or
        /// shadow laid over its own, which hover, selection and focus change; each popup's surface is as it opened.
        /// </summary>
        public void AssertSolid()
        {
            Assert.NotEmpty(_solid);
            Assert.All(_solid, part => Assert.Equal(part.Value.Opacity, part.Key.Opacity));
            // A closed popup has dropped its template, and with it what drew its surface.
            Assert.All(_solid.Keys.Where(part => TopLevel.GetTopLevel(part) is not null), part => Assert.Equal(OwnLook(part), Look(part)));
            Assert.All(
                Popups.Where(popup => TopLevel.GetTopLevel(popup) is not null).Select(SurfaceOf),
                surface => Assert.Equal(_solid[surface], Look(surface))
            );
        }

        /// <summary>The row is solid on an opaque fill, and all else in every popup, its surface included, is at 15 %.</summary>
        public void AssertFadedAround(Control row)
        {
            Assert.Equal(1, EffectiveOpacity(row));
            Visual backing = row.GetVisualDescendants().First(part => part is Border or ContentPresenter);
            ISolidColorBrush fill = Assert.IsType<ISolidColorBrush>(backing.GetValue(Border.BackgroundProperty), exactMatch: false);
            Assert.Equal((255, 1.0), (fill.Color.A, fill.Opacity));
            foreach (Control popup in Popups)
            {
                IEnumerable<TextBlock> others = popup.GetVisualDescendants().OfType<TextBlock>().Where(text => !row.IsVisualAncestorOf(text));
                Assert.All(others, text => Assert.InRange(EffectiveOpacity(text), 0, RoutePreviewFade.FadedOpacity));
                Border surface = SurfaceOf(popup);
                ISolidColorBrush solid = Assert.IsType<ISolidColorBrush>(_solid[surface].Background, exactMatch: false);
                ISolidColorBrush faded = Assert.IsType<ISolidColorBrush>(surface.Background, exactMatch: false);
                Assert.Equal(solid.Color, faded.Color);
                Assert.Equal(solid.Opacity * RoutePreviewFade.FadedOpacity, faded.Opacity * EffectiveOpacity(surface), 6);
            }
        }
    }

    private OakView ShowOak()
    {
        MainViewModel main = OakMain(out AircraftModel aircraft);
        return Show(main, main.Ground, aircraft);
    }

    private static MainViewModel OakMain(out AircraftModel aircraft)
    {
        aircraft = PointMenuViewTests.ParkedAtStand25();
        var main = new MainViewModel(new FakeFilePickerService());
        main.Aircraft.Clear();
        main.Aircraft.Add(aircraft);
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        return main;
    }

    /// <summary>A window with a ground view of <paramref name="model"/>, fitted to the first route from stand 25 to node 19.</summary>
    private OakView Show(MainViewModel main, GroundViewModel model, AircraftModel aircraft)
    {
        var view = new GroundView { DataContext = model };
        var window = new Window
        {
            Width = 900,
            Height = 800,
            DataContext = main,
            Content = view,
        };
        _windows.Add(window);
        window.ShowAndRunLayout();
        Dispatcher.UIThread.RunJobs();
        var host = new ClientMenuHost(main, aircraft, view);
        GroundNodeDto node = MenuGoldenFixtures.OakLayoutForClient.Nodes.First(n => n.Id == 19);
        TaxiRoute route = Assert.Single(host.GetTaxiChoices(aircraft.Callsign, node, null)).Children[0].Preview!;
        var oak = new OakView(window, view, model, host, route);
        oak.Fit([.. route.Segments.SelectMany(s => new[] { s.Edge.FromNode.Position, s.Edge.ToNode.Position })]);
        return oak;
    }

    /// <summary>The distance from <paramref name="p"/> to the segment from <paramref name="a"/> to <paramref name="b"/>.</summary>
    private static double Distance(Point p, Point a, Point b)
    {
        Vector along = b - a;
        double length = (along.X * along.X) + (along.Y * along.Y);
        double t = (length > 0) ? Math.Clamp((((p.X - a.X) * along.X) + ((p.Y - a.Y) * along.Y)) / length, 0, 1) : 0;
        return Point.Distance(p, a + (along * t));
    }

    /// <summary>A shown ground view and a route on it, its points in canvas units taken from the map's own projection.</summary>
    private sealed record OakView(Window Window, GroundView View, GroundViewModel Model, ClientMenuHost Host, TaxiRoute Route)
    {
        public GroundCanvas Canvas { get; } = View.GetVisualDescendants().OfType<GroundCanvas>().Single();

        public Point At(LatLon position)
        {
            (float x, float y) = Canvas.Viewport.LatLonToScreen(position.Lat, position.Lon);
            return new Point(x, y);
        }

        public double LonAt(double x) => Canvas.Viewport.ScreenToLatLon((float)x, (float)(Canvas.Bounds.Height / 2)).Lon;

        public void Fit(params LatLon[] positions) =>
            Canvas.Viewport.FitBounds(positions.Min(p => p.Lat), positions.Max(p => p.Lat), positions.Min(p => p.Lon), positions.Max(p => p.Lon));

        /// <summary>The middle of the route's longest straight segment.</summary>
        public LatLon PositionOnStraight()
        {
            TaxiRouteSegment longest = Route
                .Segments.Where(s => s.Edge.Edge is GroundEdge { IntermediatePoints.Count: 0 })
                .MaxBy(s => GeoMath.DistanceNm(s.Edge.FromNode.Position, s.Edge.ToNode.Position))!;
            LatLon from = longest.Edge.FromNode.Position;
            LatLon to = longest.Edge.ToNode.Position;
            return new LatLon((from.Lat + to.Lat) / 2, (from.Lon + to.Lon) / 2);
        }

        public Point OnStraight() => At(PositionOnStraight());

        /// <summary>The route's turn that bows farthest from the line between its ends.</summary>
        public (GroundArc Arc, LatLon From, LatLon To) WidestArc()
        {
            TaxiRouteSegment widest = Route
                .Segments.Where(s => s.Edge.Edge is GroundArc)
                .MaxBy(s =>
                {
                    (double lat, double lon) = ((GroundArc)s.Edge.Edge).ToBezier().Evaluate(0.5);
                    return Distance(At(new LatLon(lat, lon)), At(s.Edge.FromNode.Position), At(s.Edge.ToNode.Position));
                })!;
            return ((GroundArc)widest.Edge.Edge, widest.Edge.FromNode.Position, widest.Edge.ToNode.Position);
        }

        /// <summary>The canvas point farthest from every straight line between the route's nodes, on a 20 px grid.</summary>
        public Point Beside()
        {
            List<(Point From, Point To)> lines = [.. Route.Segments.Select(s => (At(s.Edge.FromNode.Position), At(s.Edge.ToNode.Position)))];
            IEnumerable<Point> grid =
                from x in Enumerable.Range(1, (int)(Canvas.Bounds.Width / 20) - 2)
                from y in Enumerable.Range(1, (int)(Canvas.Bounds.Height / 20) - 2)
                select new Point(x * 20, y * 20);
            Point beside = grid.MaxBy(p => lines.Min(line => Distance(p, line.From, line.To)));
            Assert.True(lines.Min(line => Distance(beside, line.From, line.To)) > 60, "The route leaves room beside it.");
            return beside;
        }

        /// <summary>The screen rectangle reaching <paramref name="reach"/> px each way from the canvas point <paramref name="at"/>.</summary>
        public IReadOnlyList<PixelRect> Area(Point at, double reach) =>
            [new PixelRect(Canvas.PointToScreen(at - new Point(reach, reach)), Canvas.PointToScreen(at + new Point(reach, reach)))];

        public bool IsUnder(Point at, double reach) => Host.IsRouteUnder(Route, Area(at, reach));
    }
}
