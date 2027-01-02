using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The builder's hold-short, follow, pushback and taxi-route items over a <see cref="RecordingMenuHost"/>: they build
/// each submenu and the flat face items only from the host's answers, send the host's finished commands or
/// <c>FOLLOWG</c> / <c>GW</c> with the host's callsigns in the host's order, preview only the choices that carry a
/// route, and hand push route and taxi-route drawing to the host.
/// </summary>
public class GroundSubmenuGroupTests
{
    private const string Callsign = "SWA104";
    private const string Initials = "AB";

    /// <summary>The whole aircraft menu for <paramref name="ac"/> over <paramref name="host"/>, with no view section.</summary>
    private static ContextMenu BuildMenu(RecordingMenuHost host, AircraftModel ac) =>
        AircraftMenuBuilder.Build(ac, new MenuClick(Callsign, null, null, []), host, _ => []);

    /// <summary>The top-level headers of <paramref name="menu"/> that <paramref name="keep"/> picks, in order.</summary>
    private static List<string> HeadersWhere(ContextMenu menu, Func<string, bool> keep) => [.. Headers(CommandTree(menu)).Where(keep)];

    private static bool IsTaxiGroup(string header) => header is "Hold short of…" or "Follow…" or "Give way to…";

    private static bool IsPushItem(string header) => header.StartsWith("Push", StringComparison.Ordinal);

    private static bool IsTaxiRouteItem(string header) => header is "Preset taxi route" or "Draw taxi route…";

    private static AircraftModel Taxiing() =>
        new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            FlightRules = "IFR",
            IsOnGround = true,
            CurrentPhase = "Taxiing",
            HasActiveTaxiRoute = true,
        };

    private static ContextMenu BuildTaxiGroups(RecordingMenuHost host) => BuildMenu(host, Taxiing());

    /// <summary>
    /// With no other aircraft on the ground, All Commands' Follow… and Give way to… are disabled and say why: the label,
    /// then the reason faint beside it, the same reason the faded strip button names.
    /// </summary>
    [AvaloniaFact]
    public void EmptyHostAnswers_BuildNoHoldShortSubmenu_AndDisableFollowAndGiveWayWithTheReasonBesideTheLabel()
    {
        var host = new RecordingMenuHost("");

        ContextMenu menu = BuildTaxiGroups(host);

        Assert.Empty(HeadersWhere(menu, IsTaxiGroup));
        List<MenuItem> entries = [.. CommandTree(menu).OfType<MenuItem>().Where(item => item.Header is MenuDisabledReasonRow)];
        Assert.Equal(["Follow…", "Give way to…"], entries.Select(entry => ((MenuDisabledReasonRow)entry.Header!).Label));
        foreach (MenuItem entry in entries)
        {
            string label = ((MenuDisabledReasonRow)entry.Header!).Label;
            Assert.False(entry.IsEnabled, $"{label} is enabled with no other aircraft on the ground");
            Assert.Empty(entry.Items);
            Assert.Equal($"{label} · no other aircraft on the ground", entry.Header!.ToString());
            Assert.Equal($"{label} · no other aircraft on the ground", AutomationProperties.GetName(entry));

            Control view = RowView(entry);
            Assert.Equal(label, TextBlocks(view)[0].Text);
            TextBlock reason = TextWithContent(view, " · no other aircraft on the ground");
            Assert.Equal(12, reason.FontSize);
            Assert.True(reason.Opacity < 1, "the reason is not drawn fainter than the label");
        }
    }

    [AvaloniaFact]
    public void HoldShort_TitleOverTheRouteLineThenOneStopPerBar_EachShowsItsBarPreviewsItAndSendsItsCommand()
    {
        var toS1 = new TaxiRoute { Segments = [], HoldShortPoints = [] };
        var toRunway = new TaxiRoute { Segments = [], HoldShortPoints = [] };
        var s1Bar = new LatLon(37.7152, -122.2176);
        var runwayBar = new LatLon(37.7101, -122.2101);
        var host = new RecordingMenuHost("") { HoldShortRouteLine = "route S T V W4 · RWY 30" };
        host.HoldShortChoices.Add(
            new HoldShortChoice(new HoldShortRowLabel(HoldShortChoice.TaxiwayBadge, "S1", "crossing on S", 1500), "HS S1@S", toS1, s1Bar)
        );
        host.HoldShortChoices.Add(
            new HoldShortChoice(new HoldShortRowLabel(HoldShortChoice.RunwayBadge, "30", "at W4, end of route", 5300), "HS 30", toRunway, runwayBar)
        );

        ContextMenu menu = BuildTaxiGroups(host);
        MenuItem holdShort = Item(CommandTree(menu), "Hold short of…");

        MenuItem title = Assert.IsType<MenuItem>(holdShort.Items[0]);
        Assert.Equal(new GroundTrafficFlyoutTitle(HoldShortLadder.Title, "route S T V W4 · RWY 30"), title.Header);
        Assert.False(title.IsEnabled);
        List<MenuItem> rows = HoldShortRows(holdShort);
        Assert.Equal(
            ["TW S1 · crossing on S · ~1,500 ft — HS S1@S", "RW 30 · at W4, end of route · ~5,300 ft — HS 30"],
            rows.Select(AutomationProperties.GetName)
        );
        Assert.Equal(["TW", "S1", "· crossing on S", "~1,500 ft", "HS S1@S"], RowTexts(rows[0]));
        Assert.Equal(["RW", "30", "· at W4, end of route", "~5,300 ft", "HS 30"], RowTexts(rows[1]));

        RaisePointerEntered(rows[1]);
        Assert.Equal(new ScopePreview(null, Callsign, null, null, runwayBar, null), host.ScopePreviews[^1]);
        RaisePointerEntered(rows[0]);
        Assert.Equal(new ScopePreview(null, Callsign, null, null, s1Bar, null), host.ScopePreviews[^1]);
        Assert.Empty(host.RoutePreviews);

        Click(rows[0]);
        Click(rows[1]);
        Assert.Equal([(Callsign, "HS S1@S", Initials), (Callsign, "HS 30", Initials)], host.Sent);
    }

    [AvaloniaFact]
    public void HoldShort_NoRouteLine_TitleThenTheStops()
    {
        var host = new RecordingMenuHost("");
        host.HoldShortChoices.Add(
            new HoldShortChoice(
                new HoldShortRowLabel(HoldShortChoice.TaxiwayBadge, "B", "crossing on T", 300),
                "HS B",
                new TaxiRoute { Segments = [], HoldShortPoints = [] },
                new LatLon(37.72, -122.22)
            )
        );

        MenuItem holdShort = Item(CommandTree(BuildTaxiGroups(host)), "Hold short of…");

        Assert.Equal(2, holdShort.Items.Count);
        Assert.Equal(new GroundTrafficFlyoutTitle(HoldShortLadder.Title, ""), Assert.IsType<MenuItem>(holdShort.Items[0]).Header);
        MenuItem row = Assert.Single(HoldShortRows(holdShort));
        Assert.Equal("TW B · crossing on T · ~300 ft — HS B", AutomationProperties.GetName(row));
    }

    /// <summary>The Hold short of… ladder's stops.</summary>
    private static List<MenuItem> HoldShortRows(MenuItem holdShort) =>
        [.. holdShort.Items.OfType<MenuItem>().Where(m => m.Header is HoldShortLadderStop)];

    /// <summary>The texts <paramref name="row"/>'s header template shows, in layout order.</summary>
    private static List<string> RowTexts(MenuItem row) => [.. TextBlocks(RowView(row)).Select(block => block.Text ?? "")];

    [AvaloniaFact]
    public void RowTemplates_HoldShortWhereBesideTheName_TrafficStateUnderTheCallsign_LedByAMarkOrTheFollowGlyph()
    {
        var host = new RecordingMenuHost("");
        host.HoldShortChoices.Add(
            new HoldShortChoice(
                new HoldShortRowLabel(HoldShortChoice.TaxiwayBadge, "S1", "crossing on S", 1500),
                "HS S1@S",
                new TaxiRoute { Segments = [], HoldShortPoints = [] },
                new LatLon(37.72, -122.22)
            )
        );
        host.GroundTraffic.Add(RecordingMenuHost.ParkedRow("SWA200"));
        host.GroundTraffic.Add(
            new MenuGroundTrafficRow("SWA300", "B738", 300, "taxiing on W")
            {
                IsMoving = true,
                IsSurfaceShadow = false,
                MeetPoint = null,
            }
        );
        ItemCollection tree = CommandTree(BuildTaxiGroups(host));

        Control holdShortView = RowView(HoldShortRows(Item(tree, "Hold short of…"))[0]);
        TextBlock where = TextWithContent(holdShortView, "· crossing on S");
        Assert.Equal(12, where.FontSize);
        holdShortView.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        holdShortView.Arrange(new Rect(holdShortView.DesiredSize));
        Panel holdShortName = Assert.IsType<Panel>(where.Parent, exactMatch: false);
        // The badge leads the name panel, the name follows it.
        TextBlock holdShortBar = Assert.IsType<TextBlock>(holdShortName.Children[1]);
        Assert.True(
            where.Bounds.X >= holdShortBar.Bounds.Right,
            $"The detail's x={where.Bounds.X:F1} should be past the name's {holdShortBar.Bounds.Right:F1}."
        );
        Assert.True(Math.Abs(where.Bounds.Center.Y - holdShortBar.Bounds.Center.Y) <= 2, "The detail should share the name's row.");
        Assert.Equal("S1", holdShortBar.Text);
        Assert.Equal(FontWeight.SemiBold, holdShortBar.FontWeight);
        Assert.NotEmpty(holdShortView.GetVisualDescendants().OfType<Border>());

        // A traffic row (here Give way to's, whose rows are menu items) stacks the state under the callsign line at 11 px;
        // the callsign is semibold with the type beside it, and there is no badge.
        Control groundView = RowView(TrafficRow(Item(tree, "Give way to…"), "SWA200"));
        TextBlock state = TextWithContent(groundView, "at parking · gate 1");
        Assert.Equal(11, state.FontSize);
        StackPanel groundName = Assert.IsType<StackPanel>(state.Parent);
        Assert.Equal(Orientation.Vertical, groundName.Orientation);
        StackPanel callsignLine = Assert.IsType<StackPanel>(groundName.Children[0]);
        Assert.Equal(Orientation.Horizontal, callsignLine.Orientation);
        TextBlock groundCallsign = Assert.IsType<TextBlock>(callsignLine.Children[0]);
        Assert.Equal("SWA200", groundCallsign.Text);
        Assert.Equal(FontWeight.SemiBold, groundCallsign.FontWeight);
        Assert.Equal("B738", Assert.IsType<TextBlock>(callsignLine.Children[1]).Text);
        Assert.Empty(groundView.GetVisualDescendants().OfType<Border>());

        // Give way to's rows lead with a mark: ■ in grey for a parked aircraft, ▶ in the ground teal for a moving one.
        TextBlock parkedMark = Assert.IsType<TextBlock>(Assert.IsType<Grid>(groundView).Children[0]);
        Assert.Equal("■", parkedMark.Text);
        Assert.Equal(PaletteColor.Of(GroundTrafficLook.ParkedKey), Assert.IsType<ISolidColorBrush>(parkedMark.Foreground, exactMatch: false).Color);
        Control movingView = RowView(TrafficRow(Item(tree, "Give way to…"), "SWA300"));
        TextBlock movingMark = Assert.IsType<TextBlock>(Assert.IsType<Grid>(movingView).Children[0]);
        Assert.Equal("▶", movingMark.Text);
        Assert.Equal(
            PaletteColor.Of(QuickCommandStrip.FamilyKey(QuickCommandGlyphFamily.Ground)),
            Assert.IsType<ISolidColorBrush>(movingMark.Foreground, exactMatch: false).Color
        );

        // Follow's rows lead with the Follow glyph instead, no mark, and stack the state the same way.
        Button followRow = FollowListItems.Row(Item(tree, "Follow…"), "SWA200");
        Grid followView = Assert.IsType<Grid>(followRow.ContentTemplate!.Build(followRow.Content)!);
        Assert.IsType<Viewbox>(followView.Children[0]);
        Assert.DoesNotContain(TextBlocks(followView), block => block.Text is "■" or "▶");
        Assert.Equal(Orientation.Vertical, Assert.IsType<StackPanel>(TextWithContent(followView, "at parking · gate 1").Parent).Orientation);
    }

    /// <summary>The view <paramref name="row"/>'s header template builds from its header.</summary>
    private static Control RowView(MenuItem row) => row.HeaderTemplate!.Build(row.Header)!;

    /// <summary>The one text block in <paramref name="view"/> that shows <paramref name="text"/>.</summary>
    private static TextBlock TextWithContent(Control view, string text) => Assert.Single(TextBlocks(view), block => block.Text == text);

    /// <summary>Every text block in <paramref name="view"/>, in layout order.</summary>
    private static List<TextBlock> TextBlocks(Control view)
    {
        List<TextBlock> blocks = [];
        CollectTextBlocks(view, blocks);
        return blocks;
    }

    private static void CollectTextBlocks(Control control, List<TextBlock> blocks)
    {
        switch (control)
        {
            case TextBlock text:
                blocks.Add(text);
                break;
            case Border { Child: { } child }:
                CollectTextBlocks(child, blocks);
                break;
            case Panel panel:
                foreach (Control child in panel.Children)
                {
                    CollectTextBlocks(child, blocks);
                }

                break;
        }
    }

    [AvaloniaFact]
    public void FollowAndGiveWay_ListTheHostTrafficInOrder_AndSendFOLLOWGAndGW()
    {
        string[] traffic = ["SWA200", "AAL1", "DAL300"];
        var host = new RecordingMenuHost("");
        host.GroundTraffic.AddRange(traffic.Select(RecordingMenuHost.ParkedRow));

        ContextMenu menu = BuildTaxiGroups(host);
        Assert.Equal(["Follow…", "Give way to…"], HeadersWhere(menu, IsTaxiGroup));

        MenuItem follow = Item(CommandTree(menu), "Follow…");
        MenuItem giveWay = Item(CommandTree(menu), "Give way to…");
        Assert.Equal(
            ["Parked or holding", .. traffic.Select(cs => $"{cs} · B738 · at parking · gate 1 · ~600 ft — FOLLOWG {cs}")],
            FollowListItems.Entries(follow)
        );
        Assert.Equal(
            [
                $"{GroundTrafficFlyout.GiveWayTitle} · {GroundTrafficFlyout.GiveWayLegend}",
                .. traffic.Select(cs => $"{cs} · B738 · at parking · gate 1 · ~600 ft — GW {cs}"),
            ],
            giveWay.Items.OfType<MenuItem>().Select(item => item.Header?.ToString())
        );

        RaisePointerEntered(FollowListItems.Row(follow, traffic[0]));
        Assert.Equal(["SWA200"], host.Highlights);

        foreach (string other in traffic)
        {
            FollowListItems.Click(FollowListItems.Row(follow, other));
        }

        foreach (string other in traffic)
        {
            Click(
                giveWay.Items.OfType<MenuItem>().First(item => item.Header?.ToString()?.StartsWith($"{other} ·", StringComparison.Ordinal) == true)
            );
        }

        Assert.Equal(
            [.. traffic.Select(t => (Callsign, $"FOLLOWG {t}", Initials)), .. traffic.Select(t => (Callsign, $"GW {t}", Initials))],
            host.Sent
        );
    }

    // --- The pushback and taxi-route blocks --------------------------------------------------

    private static AircraftModel Parked() =>
        new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            FlightRules = "IFR",
            IsOnGround = true,
            CurrentPhase = "At Parking",
        };

    private static ContextMenu BuildPushbackGroup(RecordingMenuHost host) => BuildMenu(host, Parked());

    [AvaloniaFact]
    public void Pushback_FaceItemsFollowPushBack_AndSendTheHostsCommands()
    {
        var host = new RecordingMenuHost("");
        host.PushbackFaceChoices.Add(new MenuCommandChoice("Push back, face W1", "PUSH FACE N", null, []));
        host.PushbackFaceChoices.Add(new MenuCommandChoice("Push back, face W2", "PUSH FACE SE", null, []));

        ContextMenu menu = BuildPushbackGroup(host);
        Assert.Equal(["Push back", "Push back, face W1", "Push back, face W2", "Push route…"], HeadersWhere(menu, IsPushItem));

        Click(Item(CommandTree(menu), "Push back, face W1"));
        Click(Item(CommandTree(menu), "Push back, face W2"));
        Assert.Equal([(Callsign, "PUSH FACE N", Initials), (Callsign, "PUSH FACE SE", Initials)], host.Sent);
    }

    [AvaloniaFact]
    public void Pushback_PushBackToListsTheHostTargetsBySection_AndSendsTheirCommands()
    {
        var host = new RecordingMenuHost("")
        {
            PushbackTargets = PushTargetList.Ready([
                new MenuPushTarget(MenuPushTargetKind.Spot, "1", null, 300, "PUSH $1", [], null, null),
                new MenuPushTarget(MenuPushTargetKind.Taxilane, "TE", "alongside", 140, "PUSH TE", [], null, null),
            ]),
        };

        ContextMenu menu = BuildPushbackGroup(host);
        Assert.Equal(["Push back", "Push back to…", "Push route…"], HeadersWhere(menu, IsPushItem));

        MenuItem pushTo = Item(CommandTree(menu), "Push back to…");
        Assert.Equal(
            [PushbackToMenu.TaxiwaysHeader, "PUSH TE", "-", PushbackToMenu.SpotsHeader, "PUSH $1"],
            pushTo.Items.Select(i => i is MenuItem { Header: string header } ? header : (i is MenuItem m ? MenuCommandText.GetCommand(m) : "-"))
        );

        MenuItem[] rows = [.. pushTo.Items.OfType<MenuItem>().Where(m => m.Header is not string)];
        Click(rows[1]);
        Click(rows[0]);
        Assert.Equal([(Callsign, "PUSH $1", Initials), (Callsign, "PUSH TE", Initials)], host.Sent);
    }

    [AvaloniaFact]
    public void Pushback_PushRouteEntersPushRouteDrawing_AndSendsNothing()
    {
        var host = new RecordingMenuHost("");

        Click(Item(CommandTree(BuildPushbackGroup(host)), "Push route…"));

        Assert.Equal([Callsign], host.PushRouteCallsigns);
        Assert.Empty(host.Sent);
    }

    [AvaloniaFact]
    public void Pushback_EmptyHostAnswers_BuildNoFaceItemsOrPushBackToSubmenu()
    {
        var host = new RecordingMenuHost("");

        Assert.Equal(["Push back", "Push route…"], HeadersWhere(BuildPushbackGroup(host), IsPushItem));
    }

    [AvaloniaFact]
    public void Pushback_NotOfferedWhileTaxiing()
    {
        var host = new RecordingMenuHost("");
        host.PushbackFaceChoices.Add(new MenuCommandChoice("Push back, face W1", "PUSH FACE N", null, []));
        host.PushbackTargets = PushTargetList.Ready([new MenuPushTarget(MenuPushTargetKind.Spot, "1", null, 300, "PUSH $1", [], null, null)]);

        Assert.Empty(HeadersWhere(BuildMenu(host, Taxiing()), IsPushItem));
    }

    [AvaloniaFact]
    public void TaxiRoutes_PresetsSendTheHostsCommands_AndDrawTaxiRouteEntersDrawing()
    {
        var host = new RecordingMenuHost("");
        host.PresetTaxiChoices.Add(RecordingMenuHost.PresetRow("TERMINAL to 30", "TAXI T U W RWY 30"));
        host.PresetTaxiChoices.Add(RecordingMenuHost.PresetRow("TERMINAL to 28R", "TAXI B C RWY 28R"));

        ContextMenu menu = BuildMenu(host, Taxiing());
        Assert.Equal(["Preset taxi route", "Draw taxi route…"], HeadersWhere(menu, IsTaxiRouteItem));

        MenuItem presets = Item(CommandTree(menu), "Preset taxi route");
        List<MenuItem> presetRows = [.. presets.Items.OfType<MenuItem>()];
        Assert.Equal(["TERMINAL to 30", "TERMINAL to 28R"], presetRows.Select(row => Assert.IsType<MenuCommandRow>(row.Header).Name));
        Click(presetRows.Single(row => ((MenuCommandRow)row.Header!).Name == "TERMINAL to 28R"));
        Assert.Equal([(Callsign, "TAXI B C RWY 28R", Initials)], host.Sent);

        Click(Item(CommandTree(menu), "Draw taxi route…"));
        Assert.Equal([Callsign], host.DrawRouteCallsigns);
    }

    [AvaloniaFact]
    public void TaxiRoutes_NoPresets_BuildsOnlyDrawTaxiRoute()
    {
        var host = new RecordingMenuHost("");

        ContextMenu menu = BuildMenu(host, Taxiing());

        Assert.Equal(["Draw taxi route…"], HeadersWhere(menu, IsTaxiRouteItem));
    }

    [AvaloniaFact]
    public void TaxiRoutes_NotOfferedAirborne()
    {
        var host = new RecordingMenuHost("");
        host.PresetTaxiChoices.Add(RecordingMenuHost.PresetRow("TERMINAL to 30", "TAXI T U W RWY 30"));
        AircraftModel airborne = Taxiing();
        airborne.IsOnGround = false;
        airborne.CurrentPhase = "ApproachNav";

        Assert.Empty(HeadersWhere(BuildMenu(host, airborne), IsTaxiRouteItem));
    }

    private static List<string> Headers(ItemCollection items) =>
        [.. items.OfType<MenuItem>().Where(m => m.Header is string).Select(m => (string)m.Header!)];

    /// <summary>The items of the menu's All Commands submenu, where the ground block lives.</summary>
    private static ItemCollection CommandTree(ContextMenu menu) =>
        (AllCommandsPath.FindGroup(menu, MenuCategory.Taxi) ?? AllCommandsPath.AllCommands(menu)).Items;

    private static MenuItem Item(ItemCollection items, string header)
    {
        MenuItem? item = items.OfType<MenuItem>().FirstOrDefault(m => m.Header is string s && s == header);
        Assert.NotNull(item);
        return item;
    }

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    /// <summary>The traffic row in <paramref name="menu"/> whose one-line header starts with <paramref name="callsign"/>.</summary>
    private static MenuItem TrafficRow(MenuItem menu, string callsign) =>
        menu.Items.OfType<MenuItem>().First(item => item.Header?.ToString()?.StartsWith($"{callsign} ·", StringComparison.Ordinal) == true);

    /// <summary>
    /// Raises a pointer enter on <paramref name="item"/> with a real <see cref="PointerEventArgs"/>, which the typed
    /// <see cref="InputElement.PointerEntered"/> handler requires (see <c>GroundSubmenuCharacterizationTests.RaisePointer</c>).
    /// </summary>
    private static void RaisePointerEntered(Control item) =>
        item.RaiseEvent(
            new PointerEventArgs(
                InputElement.PointerEnteredEvent,
                item,
                new Pointer(0, PointerType.Mouse, isPrimary: true),
                rootVisual: null,
                rootVisualPosition: default,
                timestamp: 0,
                properties: default,
                modifiers: KeyModifiers.None
            )
        );
}
