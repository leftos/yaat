using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The pattern entries' runway flyout: one row per runway end at the destination (else the room's primary airport, else the
/// departure airport, each then named in the header and sent as the destination with <c>APT</c>), the room's
/// arrival and both-way active ends first, a separator, then the rest; within each group the ends the type can land on
/// first and the short ones last, dimmed with a "short" note and still clickable. Each row's glyph is the entry's
/// lands-west glyph rotated by the end's true course less 270°, and Make straight-in's is mirrored onto the right-traffic
/// side when that is the end's default pattern side. The strip shows the assigned runway's rotated glyph.
/// </summary>
public class PatternEntryFlyoutTests
{
    private const string Callsign = "N123AB";
    private const string Initials = "AB";
    private const string Oak = "KOAK";

    private static MenuContext Context() => TestMenuContext.Create(Callsign, Initials, null, false, VfrCommandsForIfr.All);

    private static AircraftModel Arrival(string type, string assignedRunway) =>
        new()
        {
            Callsign = Callsign,
            IsOnGround = false,
            CurrentPhase = "",
            FlightRules = "VFR",
            AircraftType = type,
            FiledAircraftType = type,
            Destination = Oak,
            AssignedRunway = assignedRunway,
        };

    private static RecordingMenuHost Host(params string[] oakTokens) =>
        new("") { RoomActiveRunways = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["OAK"] = oakTokens } };

    private static MenuItem Flyout(string entryId, AircraftModel aircraft, RecordingMenuHost host)
    {
        TestVnasData.EnsureInitialized();
        MenuItem? item = MenuCatalog.Get(entryId).Build(aircraft, Context(), host);
        Assert.NotNull(item);
        Assert.NotEmpty(item.Items);
        return item;
    }

    private static MenuGlyphRow Row(MenuItem flyout, string runway) =>
        flyout.Items.OfType<MenuItem>().Select(item => Assert.IsType<MenuGlyphRow>(item.Header)).Single(row => row.Label == $"Runway {runway}");

    private static MenuItem RowItem(MenuItem flyout, string runway) =>
        flyout.Items.OfType<MenuItem>().Single(item => (item.Header as MenuGlyphRow)?.Label == $"Runway {runway}");

    /// <summary>Each item as a short line: "---" for the separator, else the runway and "short" when it is one.</summary>
    private static List<string> Outline(MenuItem flyout) =>
        [
            .. flyout.Items.Select(item =>
                item switch
                {
                    Separator => "---",
                    MenuItem { Header: MenuGlyphRow row } => (row.Note is { } note) ? $"{row.Label} {note}" : row.Label,
                    _ => item?.GetType().Name ?? "null",
                }
            ),
        ];

    private static double TrueCourse(string runway) =>
        (NavigationDatabase.Instance.GetRunway(Oak, runway) ?? throw new InvalidOperationException($"No KOAK {runway}")).TrueHeading.Degrees;

    [AvaloniaFact]
    public void Flyout_ActiveArrivalEndsFirst_ThenASeparator_ThenTheRest_LandableBeforeShortInEachGroup()
    {
        AircraftModel b738 = Arrival("B738", "");
        RecordingMenuHost host = Host("A28R", "30");

        MenuItem flyout = Flyout(MenuIds.PatternEnterLeftDownwind, b738, host);
        List<string> lines = Outline(flyout);

        Assert.Equal("Enter left downwind", flyout.Header as string);
        Assert.Null(flyout.Tag);
        // A B738 needs 6,036 ft. Active: 30 lands, 28R (5,457 ft declared) is short and comes last. Inactive, each part in
        // runway order: 10R, 12 and 28L land; 10L (5,336 ft) and 15/33 (3,376 ft) are short.
        Assert.Equal(
            [
                "Runway 30",
                "Runway 28R short",
                "---",
                "Runway 10R",
                "Runway 12",
                "Runway 28L",
                "Runway 10L short",
                "Runway 15 short",
                "Runway 33 short",
            ],
            lines
        );

        MenuGlyphRow short28R = Row(flyout, "28R");
        Assert.True(short28R.IsDimmed);
        Assert.Equal("ELD 28R", short28R.Command);
        Assert.True(MenuGlyphRowTemplate.Instance.Build(short28R)!.Opacity < 1);
        Assert.False(Row(flyout, "30").IsDimmed);
        Assert.Equal(1, MenuGlyphRowTemplate.Instance.Build(Row(flyout, "30"))!.Opacity);

        RowItem(flyout, "28R").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([(Callsign, "ELD 28R", Initials)], host.Sent);
    }

    /// <summary>
    /// An A388 filed as a B744: the sim lands the A388, so the flyout judges the physical type. The A388 has no profile and
    /// so no landing distance, which finds every KOAK end landable; judged as the filed B744 (6,988 ft, needing 8,036 ft)
    /// most of them would be short.
    /// </summary>
    [AvaloniaFact]
    public void Flyout_JudgesThePhysicalType_NotTheFiledOne()
    {
        AircraftModel a388FiledAsB744 = Arrival("B744", "");
        a388FiledAsB744.AircraftType = "A388";

        MenuItem flyout = Flyout(MenuIds.PatternEnterLeftDownwind, a388FiledAsB744, Host());

        Assert.Equal(["Runway 10L", "Runway 10R", "Runway 12", "Runway 15", "Runway 28L", "Runway 28R", "Runway 30", "Runway 33"], Outline(flyout));
    }

    /// <summary>
    /// A C172 filed as a B744: the C172 needs 603 ft and lands on every KOAK end, where the filed B744 (needing 8,036 ft)
    /// would mark 10L, 28R, 15 and 33 short among others. The flyout judges the C172, so no row is short.
    /// </summary>
    [AvaloniaFact]
    public void Flyout_C172FiledAsB744_IsJudgedAsTheC172()
    {
        AircraftModel c172FiledAsB744 = Arrival("B744", "");
        c172FiledAsB744.AircraftType = "C172";

        MenuItem flyout = Flyout(MenuIds.PatternEnterLeftDownwind, c172FiledAsB744, Host());

        Assert.Equal(["Runway 10L", "Runway 10R", "Runway 12", "Runway 15", "Runway 28L", "Runway 28R", "Runway 30", "Runway 33"], Outline(flyout));
    }

    [AvaloniaFact]
    public void Flyout_WithAnAssignedRunway_IsTheSameFlyout()
    {
        RecordingMenuHost host = Host("A28R", "30");
        MenuItem flyout = Flyout(MenuIds.PatternEnterLeftBase, Arrival("B738", ""), host);

        MenuItem assigned = Flyout(MenuIds.PatternEnterLeftBase, Arrival("B738", "30"), host);

        Assert.Equal("Enter left base", assigned.Header as string);
        Assert.Equal(Outline(flyout), Outline(assigned));
        Assert.Equal(Row(flyout, "28R"), Row(assigned, "28R"));
    }

    [AvaloniaFact]
    public void Flyout_RowGlyph_IsTheEntryGlyphRotatedByTheEndsTrueCourseLess270()
    {
        MenuItem flyout = Flyout(MenuIds.PatternEnterLeftDownwind, Arrival("C172", ""), Host());
        QuickCommandGlyph landsWest = QuickCommandGlyphs.For(MenuIds.PatternEnterLeftDownwind)!;

        MenuGlyphRow row = Row(flyout, "28R");

        Assert.Equal(TrueCourse("28R") - 270, row.Glyph.RotationDegrees, 6);
        Assert.Equal(landsWest.PathData, row.Glyph.PathData);
        Assert.False(row.Glyph.MirroredTopToBottom);
        Assert.Equal(0, landsWest.RotationDegrees);

        Canvas canvas = Assert.IsType<Canvas>(QuickCommandStrip.GlyphIcon(row.Glyph).Child);
        Assert.Equal(RelativePoint.TopLeft, canvas.RenderTransformOrigin);
        RotateTransform rotation = Assert.IsType<RotateTransform>(canvas.RenderTransform);
        Assert.Equal(row.Glyph.RotationDegrees, rotation.Angle, 6);
        Assert.Equal(new Point(12, 12), rotation.Value.Transform(new Point(12, 12)));
    }

    /// <summary>
    /// KOAK 28R's default pattern side is right (28L is its parallel, so its pattern goes outboard): Make straight-in draws
    /// the right-traffic frame there, the left one mirrored top to bottom about the glyph's centre line, which puts the
    /// left-traffic final arrow's tip (19.1, 9) where the mock draws the right-traffic one (19.1, 15). 28L and 30 keep left.
    /// </summary>
    [AvaloniaFact]
    public void MakeStraightIn_RightTrafficDefaultSide_IsMirrored()
    {
        MenuItem flyout = Flyout(MenuIds.PatternEnterFinal, Arrival("C172", ""), Host());

        MenuGlyphRow r28R = Row(flyout, "28R");

        Assert.True(r28R.Glyph.MirroredTopToBottom);
        Assert.False(Row(flyout, "28L").Glyph.MirroredTopToBottom);
        Assert.False(Row(flyout, "30").Glyph.MirroredTopToBottom);
        Assert.Equal(TrueCourse("28R") - 270, r28R.Glyph.RotationDegrees, 6);

        Canvas canvas = Assert.IsType<Canvas>(QuickCommandStrip.GlyphIcon(r28R.Glyph with { RotationDegrees = 0 }).Child);
        Matrix transform = Assert.IsType<TransformGroup>(canvas.RenderTransform).Value;
        Assert.Equal(new Point(19.1, 15), transform.Transform(new Point(19.1, 9)));
        Assert.Equal(new Point(11, 16.6), transform.Transform(new Point(11, 7.4)));

        // Mirrored first, then rotated: at 90° the mirrored tip (19.1, 15) turns clockwise about the centre to (9, 19.1).
        Canvas turned = Assert.IsType<Canvas>(QuickCommandStrip.GlyphIcon(r28R.Glyph with { RotationDegrees = 90 }).Child);
        Point tip = Assert.IsType<TransformGroup>(turned.RenderTransform).Value.Transform(new Point(19.1, 9));
        Assert.Equal(9, tip.X, 6);
        Assert.Equal(19.1, tip.Y, 6);
    }

    [AvaloniaFact]
    public void StripGlyph_IsTheAssignedRunwaysRotatedGlyph_AndTheDefaultWithoutOne()
    {
        TestVnasData.EnsureInitialized();
        QuickCommandEntry[] entries = [new CatalogQuickCommandEntry(MenuIds.PatternEnterLeftDownwind, null)];
        QuickCommandGlyph landsWest = QuickCommandGlyphs.For(MenuIds.PatternEnterLeftDownwind)!;

        QuickCommandGlyph assigned = Assert.Single(QuickCommandResolver.Resolve(entries, Arrival("C172", "28R"), Context(), _ => true).Strip).Glyph;
        QuickCommandGlyph none = Assert.Single(QuickCommandResolver.Resolve(entries, Arrival("C172", ""), Context(), _ => true).Strip).Glyph;
        QuickCommandGlyph unknown = Assert.Single(QuickCommandResolver.Resolve(entries, Arrival("C172", "99"), Context(), _ => true).Strip).Glyph;

        Assert.Equal(landsWest with { RotationDegrees = TrueCourse("28R") - 270 }, assigned);
        Assert.Equal(landsWest, none);
        Assert.Equal(landsWest, unknown);
    }

    /// <summary>
    /// The pattern entry's runway flyout opens on the aircraft's assigned runway row, so Enter sends that row the way the
    /// one-click strip button used to, with no mark on the row for it (ruling 3). 30 is the room's second active end, so a
    /// flyout that focused its first row would focus 28R instead.
    /// </summary>
    [AvaloniaFact]
    public void Flyout_WithAnAssignedRunway_OpensOnItsRow_AndEnterSendsIt()
    {
        TestVnasData.EnsureInitialized();
        RecordingMenuHost host = Host("A28R", "30");
        MenuItem flyout = Flyout(MenuIds.PatternEnterLeftDownwind, Arrival("C172", "30"), host);
        var window = new Window { Width = 600, Height = 900 };
        window.Show();
        var menu = new ContextMenu { Items = { flyout } };
        menu.Open(window);
        Dispatcher.UIThread.RunJobs();
        flyout.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Runway 30", FocusedRow(window));
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([(Callsign, "ELD 30", Initials)], host.Sent);
    }

    /// <summary>
    /// A pattern entry opened from the quick-command strip, whose flyout never raises <c>SubmenuOpened</c>, focuses the
    /// assigned runway's row too, so Enter sends that row: the strip button used to send it in one click (ruling 3).
    /// </summary>
    [AvaloniaFact]
    public void StripFlyout_WithAnAssignedRunway_OpensOnItsRow_AndEnterSendsIt()
    {
        TestVnasData.EnsureInitialized();
        RecordingMenuHost host = Host("A28R", "30");
        MenuCatalogEntry catalog = MenuCatalog.Get(MenuIds.PatternEnterLeftDownwind);
        MenuItem built = catalog.Build(Arrival("C172", "30"), Context(), host) ?? throw new InvalidOperationException("no Enter left downwind entry");
        var menu = new ContextMenu();
        MenuItem strip = Assert.IsType<MenuItem>(
            QuickCommandStrip.FromBuilt(menu, [(new QuickCommandStripItem(catalog, QuickCommandGlyphs.For(catalog.Id)!), built)])
        );
        menu.Items.Add(strip);
        var window = new Window { Width = 600, Height = 900 };
        window.Show();
        menu.Open(window);
        Dispatcher.UIThread.RunJobs();
        menu.UpdateLayout();
        Button button = Assert.Single(QuickCommandStrip.Buttons(strip));
        QuickCommandStrip.OpenSubmenu(button);
        Dispatcher.UIThread.RunJobs();
        MenuFlyout flyout = Assert.IsType<MenuFlyout>(FlyoutBase.GetAttachedFlyout(button));
        Assert.IsType<Control>(flyout.Popup.Child, exactMatch: false).UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Runway 30", FocusedRow(window));
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([(Callsign, "ELD 30", Initials)], host.Sent);
    }

    /// <summary>The row's label the menu row holding keyboard focus stands for, or "none".</summary>
    private static string FocusedRow(Window window) =>
        (window.FocusManager?.GetFocusedElement() is Visual focused)
        && (focused.GetSelfAndVisualAncestors().OfType<MenuItem>().FirstOrDefault()?.Header is MenuGlyphRow row)
            ? row.Label
            : "none";

    private static MenuContext ContextAt(string? primaryAirport)
    {
        MenuContext context = Context();
        return context with { Session = context.Session with { PrimaryAirportId = primaryAirport } };
    }

    /// <summary>A C172 with no destination and no phase that departed <paramref name="departure"/>, "" for none.</summary>
    private static AircraftModel NoDestination(string departure, string assignedRunway)
    {
        AircraftModel aircraft = Arrival("C172", assignedRunway);
        aircraft.Destination = "";
        aircraft.Departure = departure;
        return aircraft;
    }

    /// <summary>A C172 with no destination holding VFR, assigned <paramref name="assignedRunway"/>.</summary>
    private static AircraftModel HoldingWithRunway(string assignedRunway)
    {
        AircraftModel aircraft = NoDestination("", assignedRunway);
        aircraft.CurrentPhase = "HoldingPattern";
        return aircraft;
    }

    /// <summary>
    /// With no destination the rows are the primary airport's, also for an aircraft that departed another field, and the
    /// header and the command sent name it.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("KHWD")]
    public void NoDestination_OffersThePrimaryAirportsRunways_AndSendsItAsTheDestination(string departure)
    {
        TestVnasData.EnsureInitialized();
        RecordingMenuHost host = Host();

        MenuItem flyout = MenuCatalog.Get(MenuIds.PatternEnterRightDownwind).Build(NoDestination(departure, ""), ContextAt(Oak), host)!;

        Assert.Equal(["Runway 10L", "Runway 10R", "Runway 12", "Runway 15", "Runway 28L", "Runway 28R", "Runway 30", "Runway 33"], Outline(flyout));
        Assert.EndsWith(Oak, flyout.Header as string, StringComparison.Ordinal);
        Assert.Equal("APT KOAK, ERD 28R", Row(flyout, "28R").Command);
        RowItem(flyout, "28R").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([(Callsign, "APT KOAK, ERD 28R", Initials)], host.Sent);
    }

    /// <summary>A destination wins over the primary airport, and neither the header nor the command names it.</summary>
    [AvaloniaFact]
    public void WithADestination_ThePrimaryAirportIsNotUsed()
    {
        TestVnasData.EnsureInitialized();
        RecordingMenuHost host = Host();

        MenuItem flyout = MenuCatalog.Get(MenuIds.PatternEnterRightDownwind).Build(Arrival("C172", ""), ContextAt("KSFO"), host)!;
        RowItem(flyout, "28R").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.DoesNotContain(Oak, flyout.Header as string, StringComparison.Ordinal);
        Assert.Equal([(Callsign, "ERD 28R", Initials)], host.Sent);
    }

    /// <summary>At an airport without runway data the entry is the assigned runway's leaf, which names the airport too.</summary>
    [AvaloniaFact]
    public void NoDestination_AssignedRunwayLeaf_SendsThePrimaryAirportToo()
    {
        TestVnasData.EnsureInitialized();
        RecordingMenuHost host = Host();

        MenuItem leaf = MenuCatalog.Get(MenuIds.PatternEnterFinal).Build(HoldingWithRunway("09L"), ContextAt("ZZZZ"), host)!;
        leaf.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.Empty(leaf.Items);
        Assert.Equal([(Callsign, "APT ZZZZ, EF 09L", Initials)], host.Sent);
    }

    /// <summary>With no destination the strip's glyph is turned to the assigned runway at the primary airport.</summary>
    [AvaloniaFact]
    public void StripGlyph_NoDestination_IsTheAssignedRunwaysAtThePrimaryAirport()
    {
        TestVnasData.EnsureInitialized();
        QuickCommandEntry[] entries = [new CatalogQuickCommandEntry(MenuIds.PatternEnterLeftDownwind, null)];

        QuickCommandResolution resolution = QuickCommandResolver.Resolve(entries, HoldingWithRunway("28R"), ContextAt(Oak), _ => true);

        Assert.Equal(TrueCourse("28R") - 270, Assert.Single(resolution.Strip).Glyph.RotationDegrees, 6);
    }

    /// <summary>
    /// An aircraft that has finished its departure still shows the runway it took off from, here KHWD 28R: the strip keeps the
    /// entry's own glyph, the flyout at KOAK opens on no row, and without runway data there is no row for it.
    /// </summary>
    [AvaloniaFact]
    public void NoDestination_TheRunwayLeftFromTheDeparture_IsNotTakenAsAssigned()
    {
        TestVnasData.EnsureInitialized();
        AircraftModel departed = NoDestination("KHWD", "28R");
        QuickCommandEntry[] entries = [new CatalogQuickCommandEntry(MenuIds.PatternEnterLeftDownwind, null)];

        QuickCommandResolution resolution = QuickCommandResolver.Resolve(entries, departed, ContextAt(Oak), _ => true);
        MenuItem noRunwayData = MenuCatalog.Get(MenuIds.PatternEnterFinal).Build(departed, ContextAt("ZZZZ"), Host())!;
        MenuItem flyout = MenuCatalog.Get(MenuIds.PatternEnterLeftDownwind).Build(departed, ContextAt(Oak), Host())!;
        var window = new Window { Width = 600, Height = 900 };
        window.Show();
        var menu = new ContextMenu { Items = { flyout } };
        menu.Open(window);
        Dispatcher.UIThread.RunJobs();
        flyout.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(QuickCommandGlyphs.For(MenuIds.PatternEnterLeftDownwind), Assert.Single(resolution.Strip).Glyph);
        Assert.False(noRunwayData.IsEnabled);
        Assert.NotEqual("Runway 28R", FocusedRow(window));
    }

    [AvaloniaFact]
    public void DepartureOnlyActiveRunway_IsGroupedWithTheInactive()
    {
        MenuItem flyout = Flyout(MenuIds.PatternEnterLeftDownwind, Arrival("C172", ""), Host("D28L"));

        List<string> lines = Outline(flyout);

        Assert.DoesNotContain("---", lines);
        Assert.Equal(["Runway 10L", "Runway 10R", "Runway 12", "Runway 15", "Runway 28L", "Runway 28R", "Runway 30", "Runway 33"], lines);
    }

    /// <summary>
    /// The room names KSFO's 1L zero-padded (<c>A01L</c>) where the row names it as the controller says it ("Runway 1L"):
    /// the two still match, so 1L is grouped as active.
    /// </summary>
    [AvaloniaFact]
    public void ZeroPaddedActiveRunway_IsGroupedAsActive()
    {
        AircraftModel c172 = Arrival("C172", "");
        c172.Destination = "KSFO";
        var host = new RecordingMenuHost("")
        {
            RoomActiveRunways = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["SFO"] = ["A01L"] },
        };

        MenuItem flyout = Flyout(MenuIds.PatternEnterLeftDownwind, c172, host);

        Assert.Equal(
            ["Runway 1L", "---", "Runway 1R", "Runway 10L", "Runway 10R", "Runway 19L", "Runway 19R", "Runway 28L", "Runway 28R"],
            Outline(flyout)
        );
    }
}
