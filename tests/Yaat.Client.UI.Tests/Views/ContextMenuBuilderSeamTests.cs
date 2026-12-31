using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Scope;
using Yaat.Sim;
using Yaat.Sim.Commands;

namespace Yaat.Client.UI.Tests.Views;

// The whole-menu builders behind the three right-click handlers. Each handler resolves the aircraft, calls its
// builder and then shows or assigns the result, so these tests pin the exact top-level sequence a right-click
// produces without opening a popup or touching a canvas. Picker items are headers whose values live in a popup,
// so their MenuPickerDescriptor carries the values for inspection.
public class ContextMenuBuilderSeamTests
{
    /// <summary>The Scope's last root item, after a separator: the view's own, which the ground and the list do not add.</summary>
    private const string ViewSettingsHeader = "Settings for this view…";

    /// <summary>Each top-level item as its header text, with a separator written as <c>---</c>.</summary>
    private static List<string> Sequence(ContextMenu menu) => Sequence(menu.Items);

    /// <summary>The All Commands submenu's items as header text, with a separator written as <c>---</c>.</summary>
    private static List<string> AllCommandsSequence(ContextMenu menu) => Sequence(AllCommands(menu).Items);

    private static MenuItem AllCommands(ContextMenu menu) =>
        menu.Items.OfType<MenuItem>().Single(m => MenuItemText.Of(m) == AircraftMenuBuilder.AllCommandsHeader);

    private static List<string> Sequence(ItemCollection menuItems)
    {
        var items = new List<string>(menuItems.Count);
        foreach (object? item in menuItems)
        {
            items.Add(
                item switch
                {
                    Separator => "---",
                    MenuItem { Header: MenuDisabledReasonRow disabled } => disabled.ToString(),
                    MenuItem menuItem => MenuItemText.Of(menuItem) ?? "(unnamed)",
                    _ => "(unnamed)",
                }
            );
        }

        return items;
    }

    /// <summary>The whole top-level sequence, plus the disabled bold aircraft header every menu starts with.</summary>
    private static void AssertSequence(ContextMenu menu, params string[] expected)
    {
        // Compared as text so a mismatch prints both whole sequences.
        Assert.Equal(string.Join("\n", expected), string.Join("\n", Sequence(menu)));
        Assert.False(Assert.IsType<MenuItem>(menu.Items[0]).IsEnabled);
    }

    /// <summary>
    /// A Scope view over the main view model's primary Scope, parented to a host carrying the MainViewModel, as the
    /// running client hosts it.
    /// </summary>
    private static (ScopeView View, MainViewModel Main) ScopeHarness()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var view = new ScopeView { DataContext = main.PrimaryScope };
        var host = new Grid { DataContext = main };
        host.Children.Add(view);
        return (view, main);
    }

    /// <summary>A ground view over the main view model's primary ground view model, parented the same way.</summary>
    private static (GroundView View, GroundViewModel Ground, MainViewModel Main) GroundHarness()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var view = new GroundView { DataContext = main.Ground };
        var host = new Grid { DataContext = main };
        host.Children.Add(view);
        return (view, main.Ground, main);
    }

    private static AircraftModel AirborneIfr(string callsign, string phase) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            IsOnGround = false,
            FlightRules = "IFR",
            CurrentPhase = phase,
        };

    [AvaloniaFact]
    public void ScopeBuildAircraftMenu_ReturnsTopLevelItems()
    {
        (ScopeView view, MainViewModel main) = ScopeHarness();
        AircraftModel ac = AirborneIfr("AAL123", "InitialClimb");
        main.Aircraft.Add(ac);

        ContextMenu menu = view.BuildAircraftMenu(main.PrimaryScope, ac, prevSelected: null, ac.Callsign);

        AssertSequence(
            menu,
            "AAL123 · B738",
            "Departure",
            "---",
            "COMMANDS",
            "Command…",
            "Note…",
            "Flag…",
            "All commands",
            "Favorite commands",
            "---",
            "Delete",
            "---",
            ViewSettingsHeader
        );
        Assert.Equal(
            ["Vectors", "Approach", "Pilot reports", "Track and coordination", "---", "Warp…", "---", "Display", "Draw route…"],
            AllCommandsSequence(menu)
        );
    }

    [AvaloniaFact]
    public void ScopeBuildAircraftMenu_SurfaceShadow_ReadOnlyItems()
    {
        (ScopeView view, MainViewModel main) = ScopeHarness();
        AircraftModel ac = AirborneIfr("SWA9", "InitialClimb");
        ac.IsLiveTraffic = true;
        ac.IsOnGround = true;
        main.Aircraft.Add(ac);

        ContextMenu menu = view.BuildAircraftMenu(main.PrimaryScope, ac, prevSelected: null, ac.Callsign);

        AssertSequence(
            menu,
            "SWA9 · B738",
            "Departure",
            "---",
            "Command…",
            "Note…",
            "Flag…",
            "---",
            "Favorite commands",
            "All commands",
            "---",
            "Delete",
            "---",
            ViewSettingsHeader
        );
        Assert.Equal(["Track and coordination", "---", "Display"], AllCommandsSequence(menu));
        // A surface shadow is not assumable, so it gets neither the assume items nor any relative-traffic block.
        Assert.DoesNotContain(Sequence(menu), item => item.EndsWith(" (selected)", StringComparison.Ordinal));
    }

    /// <summary>A surface live-traffic shadow: on the ground, so it is never assumable and its menu stays read-only.</summary>
    private static AircraftModel SurfaceShadow(string callsign)
    {
        AircraftModel ac = AirborneIfr(callsign, "");
        ac.IsLiveTraffic = true;
        ac.IsOnGround = true;
        return ac;
    }

    /// <summary>A surface shadow's Scope menu, through the Scope view's whole-menu builder.</summary>
    private static ContextMenu ScopeSurfaceShadowMenu(AircraftModel shadow)
    {
        (ScopeView view, MainViewModel main) = ScopeHarness();
        main.Aircraft.Add(shadow);
        return view.BuildAircraftMenu(main.PrimaryScope, shadow, prevSelected: null, shadow.Callsign);
    }

    /// <summary>A surface shadow's ground menu, through the ground view's whole-menu builder.</summary>
    private static ContextMenu GroundSurfaceShadowMenu(AircraftModel shadow)
    {
        (GroundView view, GroundViewModel ground, MainViewModel main) = GroundHarness();
        main.Aircraft.Add(shadow);
        return view.BuildAircraftContextMenu(ground, shadow, prevSelected: null, shadow.Callsign);
    }

    /// <summary>A surface shadow's list menu, through the list's whole-menu builder.</summary>
    private static ContextMenu ListSurfaceShadowMenu(AircraftModel shadow)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Aircraft.Add(shadow);
        return DataGridView.BuildAircraftMenu(main, new DataGrid(), shadow, null, [shadow]);
    }

    /// <summary>The top-level items after the header (Command…, Note…, Flag… and their separator).</summary>
    private static List<string> AfterHeader(ContextMenu menu)
    {
        List<string> sequence = Sequence(menu);
        return sequence[(sequence.IndexOf("Flag…") + 2)..];
    }

    /// <summary>The Display submenu, last in All Commands, of a menu that offers one.</summary>
    private static MenuItem DisplayOf(ContextMenu menu) => AllCommands(menu).Items.OfType<MenuItem>().Single(i => MenuItemText.Of(i) == "Display");

    /// <summary>A canvas click on the shadow <c>SWA9</c>, the way a view builds it.</summary>
    private static MenuContext Context() => TestMenuContext.Create("SWA9", "AB", null, false, VfrCommandsForIfr.None);

    /// <summary>The Display submenu's item headers, in order.</summary>
    private static List<string> DisplayHeaders(ContextMenu menu) =>
        [.. DisplayOf(menu).Items.OfType<MenuItem>().Select(i => MenuItemText.Of(i) ?? "")];

    // The ground canvas's Display is the view's own: it builds from its own canvas state, with no menu host at all.
    [AvaloniaFact]
    public void GroundDisplay_BuildsFromItsOwnCanvasState()
    {
        (GroundView groundView, GroundViewModel ground, _) = GroundHarness();

        MenuItem display = groundView.BuildCanvasDisplay(ground, Context());

        Assert.NotEmpty(display.Items);
        Assert.False(display.Items[0] is Separator);
    }

    // Every view gives a surface shadow the same read-only tree: Favorites, All Commands holding Track and coordination
    // then the view's section (Display on the canvases, nothing on the list), then the foot.
    [AvaloniaFact]
    public void SurfaceShadow_OffersTheSameGroupsOnEveryView()
    {
        AircraftModel shadow = SurfaceShadow("SWA9");

        string[] root = ["Favorite commands", "All commands", "---", "Delete"];
        Assert.Equal([.. root, "---", ViewSettingsHeader], AfterHeader(ScopeSurfaceShadowMenu(shadow)));
        Assert.Equal(root, AfterHeader(GroundSurfaceShadowMenu(shadow)));
        Assert.Equal(root, AfterHeader(ListSurfaceShadowMenu(shadow)));
        Assert.Equal(["Track and coordination", "---", "Display"], AllCommandsSequence(ScopeSurfaceShadowMenu(shadow)));
        Assert.Equal(["Track and coordination", "---", "Display"], AllCommandsSequence(GroundSurfaceShadowMenu(shadow)));
        Assert.Equal(["Track and coordination"], AllCommandsSequence(ListSurfaceShadowMenu(shadow)));
    }

    // Only the ground's shadow offers Taxi route; both offer Hide datablock.
    [AvaloniaFact]
    public void GroundSurfaceShadow_DisplayHasTaxiRouteAndHideDatablock()
    {
        List<string> groundHeaders = DisplayHeaders(GroundSurfaceShadowMenu(SurfaceShadow("SWA9")));
        Assert.Contains("Taxi route", groundHeaders);
        Assert.Contains("Hide datablock", groundHeaders);
        Assert.DoesNotContain("Leader direction", groundHeaders);

        Assert.DoesNotContain("Taxi route", DisplayHeaders(ScopeSurfaceShadowMenu(SurfaceShadow("SWA9"))));
        Assert.Contains("Hide datablock", DisplayHeaders(ScopeSurfaceShadowMenu(SurfaceShadow("SWA9"))));
    }

    [AvaloniaFact]
    public void GroundBuildAircraftContextMenu_ReturnsTopLevelItems()
    {
        (GroundView view, GroundViewModel ground, MainViewModel main) = GroundHarness();
        var ac = new AircraftModel
        {
            Callsign = "UAL100",
            AircraftType = "B738",
            IsOnGround = true,
            FlightRules = "IFR",
            CurrentPhase = "At Parking",
            Position = new LatLon(37.620, -122.380),
        };
        main.Aircraft.Add(ac);

        ContextMenu menu = view.BuildAircraftContextMenu(ground, ac, prevSelected: null, ac.Callsign);

        AssertSequence(
            menu,
            "UAL100 · B738",
            "At parking",
            "---",
            "COMMANDS",
            "Command…",
            "Note…",
            "Flag…",
            "All commands",
            "Favorite commands",
            "---",
            "Delete"
        );
        Assert.Equal(["Taxi", "Pilot reports", "Track and coordination", "---", "Display"], AllCommandsSequence(menu));
        Assert.Equal(
            [
                "Push back",
                "Push route…",
                "Taxi to runway",
                // No other aircraft is on the ground: the entry stays, disabled with the reason, rather than leaving the list.
                "Follow… · no other aircraft on the ground",
                "Draw taxi route…",
            ],
            Sequence(AllCommandsPath.Group(menu, MenuCategory.Taxi).Items)
        );
    }

    [AvaloniaFact]
    public void ListBuildAircraftMenu_ReturnsTopLevelItems()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var ac = new AircraftModel
        {
            Callsign = "UAL100",
            AircraftType = "B738",
            IsOnGround = true,
            FlightRules = "IFR",
            CurrentPhase = "LinedUpAndWaiting",
            AssignedRunway = "30",
        };

        ContextMenu menu = DataGridView.BuildAircraftMenu(main, new DataGrid(), ac, null, [ac]);

        AssertSequence(
            menu,
            "UAL100 · B738",
            "Line up and wait",
            "---",
            "COMMANDS",
            "Command…",
            "Note…",
            "Flag…",
            "All commands",
            "Favorite commands",
            "---",
            "Delete"
        );
        Assert.Equal(["Runway", "Pilot reports", "Track and coordination"], AllCommandsSequence(menu));
    }

    [AvaloniaFact]
    public void ListBuildAircraftMenu_TwoSelectedShadows_AddsMultiSelectionItems()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        AircraftModel first = AirborneIfr("SWA1", "InitialClimb");
        first.IsLiveTraffic = true;
        AircraftModel second = AirborneIfr("SWA2", "InitialClimb");
        second.IsLiveTraffic = true;

        ContextMenu menu = DataGridView.BuildAircraftMenu(main, new DataGrid(), first, null, [first, second]);

        List<string> sequence = Sequence(menu);
        // The right-clicked shadow is assumable, so its command tree leads with the assume items...
        Assert.Contains("Assume control", AllCommandsSequence(menu));
        Assert.Contains("Assume and track", AllCommandsSequence(menu));
        // ...and the two selected shadows add the multi-selection item after the Delete, not the release item.
        Assert.Equal("---", sequence[^2]);
        Assert.Equal("Assume selected live traffic (2)", sequence[^1]);
        Assert.DoesNotContain("Release to live feed", sequence);
    }

    [AvaloniaFact]
    public void ListBuildAircraftMenu_DelayedAircraft_ShowsDelayedSpawnItems()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        AircraftModel ac = AirborneIfr("UAL9", "InitialClimb");
        ac.Status = "Delayed";

        ContextMenu menu = DataGridView.BuildAircraftMenu(main, new DataGrid(), ac, null, [ac]);

        AssertSequence(
            menu,
            "UAL9 · B738",
            "Departure",
            "---",
            "Command…",
            "Note…",
            "Flag…",
            "---",
            "Favorite commands",
            "---",
            "Spawn now",
            "Change spawn delay",
            "Delete"
        );
    }

    [AvaloniaFact]
    public void ScopePicker_CarriesDescriptorWithItsValues()
    {
        (ScopeView view, MainViewModel main) = ScopeHarness();
        AircraftModel ac = AirborneIfr("AAL123", "InitialClimb");
        main.Aircraft.Add(ac);

        ContextMenu menu = view.BuildAircraftMenu(main.PrimaryScope, ac, prevSelected: null, ac.Callsign);

        // "Fly heading" opens the heading flyout, a submenu holding its panel, and carries no popup descriptor.
        MenuItem vectors = AllCommandsPath.Group(menu, MenuCategory.Vectors);
        MenuItem flyHeading = vectors.Items.OfType<MenuItem>().Single(m => MenuItemText.Of(m) == "Fly heading");
        Assert.Null(flyHeading.Tag);
        Assert.IsType<HeadingFlyoutHost>(Assert.Single(flyHeading.Items.OfType<MenuItem>()).Header);

        // "Speed…" opens the speed flyout, a submenu holding its panel, and carries no popup descriptor.
        MenuItem speedInput = vectors.Items.OfType<MenuItem>().Single(m => MenuItemText.Of(m) == "Speed…");
        Assert.Null(speedInput.Tag);
        Assert.IsType<SpeedFlyoutHost>(Assert.Single(speedInput.Items.OfType<MenuItem>()).Header);
    }

    [AvaloniaFact]
    public void ScopeMenu_GroundPair_OffersGiveWayAndFollowG()
    {
        (ScopeView view, MainViewModel main) = ScopeHarness();
        AircraftModel clicked = AirborneIfr("SWA104", "Taxiing");
        clicked.IsOnGround = true;
        AircraftModel selected = AirborneIfr("SWA602", "Taxiing");
        selected.IsOnGround = true;
        main.Aircraft.Add(clicked);
        main.Aircraft.Add(selected);

        ContextMenu menu = view.BuildAircraftMenu(main.PrimaryScope, clicked, selected, clicked.Callsign);

        List<string> sequence = Sequence(menu);
        Assert.Contains("FOR SWA602 (SELECTED)", sequence);
        Assert.Contains("Give way to SWA104", sequence);
        Assert.Contains("Follow SWA104", sequence);
        Assert.DoesNotContain("Report in sight", sequence);
        AssertForSectionIcons(menu, "Give way to SWA104", "Follow SWA104");
    }

    [AvaloniaFact]
    public void GroundMenu_AirbornePair_OffersReportInSightAndFollow()
    {
        (GroundView view, GroundViewModel ground, MainViewModel main) = GroundHarness();
        AircraftModel clicked = AirborneIfr("AAL601", "ApproachNav");
        AircraftModel selected = AirborneIfr("AAL602", "ApproachNav");
        selected.LastReportedTrafficCallsign = clicked.Callsign;
        main.Aircraft.Add(clicked);
        main.Aircraft.Add(selected);

        ContextMenu menu = view.BuildAircraftContextMenu(ground, clicked, selected, clicked.Callsign);

        List<string> sequence = Sequence(menu);
        Assert.Contains("FOR AAL602 (SELECTED)", sequence);
        Assert.Contains("Report in sight", sequence);
        Assert.Contains("Follow", sequence);
        Assert.DoesNotContain(sequence, item => item.Contains("Give way to", StringComparison.Ordinal));
        AssertForSectionIcons(menu, "Report in sight", "Follow");
    }

    /// <summary>Asserts each named top-level item carries the quick-command glyph it was built with.</summary>
    private static void AssertForSectionIcons(ContextMenu menu, params string[] headers)
    {
        foreach (string header in headers)
        {
            MenuItem item = menu.Items.OfType<MenuItem>().Single(m => MenuItemText.Of(m) == header);
            Assert.NotNull(item.Icon);
        }
    }
}
