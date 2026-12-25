using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.EuroScopeFlyouts;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The EuroScope tag's COPX list: its rows and look, a click sending the aircraft direct, the typed name, the rows following
/// the aircraft while the list is open, and the field click that opens it on the Scope.
/// </summary>
public class EuroScopeCopxFlyoutTests
{
    public EuroScopeCopxFlyoutTests() => TestVnasData.EnsureInitialized();

    private static AircraftModel Arrival(params string[] flown) => EuroScopeCopxListTests.Arrival(flown);

    private static void Fly(AircraftModel aircraft, params string[] flown)
    {
        aircraft.NavigatingTo = flown.FirstOrDefault() ?? "";
        aircraft.NavigationRoute = [.. flown];
    }

    private static List<Button> Buttons(Popup popup) =>
        [.. Assert.IsType<Control>(popup.Child, exactMatch: false).GetLogicalDescendants().OfType<Button>()];

    private static string TextOf(Button button) => button.GetLogicalDescendants().OfType<TextBlock>().First().Text ?? "";

    private static List<string> Rows(Popup popup) => [.. Buttons(popup).Select(TextOf)];

    private static Button Row(Popup popup, string text) => Assert.Single(Buttons(popup), button => TextOf(button) == text);

    private static bool IsLit(Button button) => button.Classes.Contains("copx-next");

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static List<string> Sent(RecordingMenuHost host) => [.. host.Sent.Select(s => $"{s.Callsign} {s.Command}")];

    private static void Tick(RecordingMenuHost host)
    {
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The list for <paramref name="aircraft"/> opened over a window, which the caller closes.</summary>
    private static (Window Window, Popup Popup) Open(AircraftModel aircraft, RecordingMenuHost host)
    {
        var canvas = new Canvas();
        var window = new Window
        {
            Width = 800,
            Height = 700,
            Content = canvas,
        };
        window.Show();
        Popup popup = EuroScopeCopxFlyout.Build(canvas, aircraft, host, _ => { });
        canvas.Children.Add(popup);
        popup.IsOpen = true;
        Dispatcher.UIThread.RunJobs();
        return (window, popup);
    }

    private static void Close(Window window, Popup popup)
    {
        popup.Close();
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static (TopLevel Top, Point At) Middle(Control control)
    {
        TopLevel top = Assert.IsType<TopLevel>(TopLevel.GetTopLevel(control), exactMatch: false);
        Point? at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top);
        Assert.NotNull(at);
        return (top, at.Value);
    }

    private static void ClickInPopup(Control control, RawInputModifiers modifiers)
    {
        (TopLevel top, Point at) = Middle(control);
        top.MouseDown(at, MouseButton.Left, modifiers);
        top.MouseUp(at, MouseButton.Left, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Rows_AreTheFixesWithTheirProcedures_ThenEnterName_UnderTheTitle()
    {
        Popup popup = EuroScopeCopxFlyout.Build(new Border(), Arrival("BDEGA"), new RecordingMenuHost(""), _ => { });

        Assert.Equal(
            ["BDEGA - BDEGA4", "CORKK - BDEGA4", "BRIXX - BDEGA4", "CEPIN - I28R", "AXMUL - I28R", "KSFO  - direct", "Enter name"],
            Rows(popup)
        );
        Assert.Contains(
            Assert.IsType<Control>(popup.Child, exactMatch: false).GetLogicalDescendants().OfType<TextBlock>(),
            t => t.Text == "COPX point"
        );
    }

    [AvaloniaTheory]
    [InlineData("CORKK - BDEGA4", "DAL1342 DCTF CORKK")]
    [InlineData("KSFO  - direct", "DAL1342 DCTF KSFO")]
    public void RowClick_SendsDirectToItsFix_WithNoProgrammedFixCheck_AndCloses(string row, string expected)
    {
        var host = new RecordingMenuHost("");
        (Window window, Popup popup) = Open(Arrival("BDEGA"), host);
        try
        {
            ClickInPopup(Row(popup, row), RawInputModifiers.None);

            Assert.Equal([expected], Sent(host));
            Assert.False(popup.IsOpen);
            Assert.Equal(0, host.Clock.LiveTimerCount);
        }
        finally
        {
            Close(window, popup);
        }
    }

    [AvaloniaFact]
    public void NoRouteAndNoDestination_LeavesEnterNameAlone()
    {
        Popup popup = EuroScopeCopxFlyout.Build(new Border(), new AircraftModel { Callsign = "N1" }, new RecordingMenuHost(""), _ => { });

        Assert.Equal(["Enter name"], Rows(popup));
    }

    [AvaloniaTheory]
    [InlineData(" sunol ", new[] { "DAL1342 DCT sunol" })]
    [InlineData("  ", new string[0])]
    public void EnterName_OpensAnEmptyBox_WhichSendsDirectToWhatIsTyped(string typed, string[] expected)
    {
        var host = new RecordingMenuHost("");
        Popup? entry = null;
        Popup popup = EuroScopeCopxFlyout.Build(new Border(), Arrival("BDEGA"), host, opened => entry = opened);

        Click(Row(popup, "Enter name"));

        Assert.NotNull(entry);
        TextBox box = Assert.Single(Assert.IsType<Control>(entry.Child, exactMatch: false).GetLogicalDescendants().OfType<TextBox>());
        Assert.Equal("", box.Text);
        box.Text = typed;
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(expected, Sent(host));
    }

    [AvaloniaFact]
    public void CrossedFix_LeavesTheOpenList_AndTheOtherRowsKeepTheirPlace()
    {
        var host = new RecordingMenuHost("");
        AircraftModel aircraft = Arrival("LOZIT", "BDEGA");
        (Window window, Popup popup) = Open(aircraft, host);
        try
        {
            Button corkk = Row(popup, "CORKK - BDEGA4");
            (TopLevel top, Point before) = Middle(corkk);
            top.MouseMove(before);

            Fly(aircraft, "BDEGA");
            Tick(host);

            Assert.Equal("BDEGA - BDEGA4", Rows(popup)[0]);
            Assert.Same(corkk, Row(popup, "CORKK - BDEGA4"));
            Assert.Equal(before, Middle(corkk).At);
        }
        finally
        {
            Close(window, popup);
        }
    }

    /// <summary>At a font that overfills the list, the rows hold their place by scrolling back.</summary>
    [AvaloniaFact]
    public void CrossedFix_InAScrolledList_KeepsThePlaceOfTheOtherRows()
    {
        double font = FlyoutAppearance.FontSize;
        FlyoutAppearance.FontSize = 59;
        var host = new RecordingMenuHost("");
        AircraftModel aircraft = Arrival("LOZIT", "BDEGA");
        (Window window, Popup popup) = Open(aircraft, host);
        try
        {
            ScrollViewer scroll = Assert.IsType<Control>(popup.Child, exactMatch: false).GetLogicalDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, 90);
            Dispatcher.UIThread.RunJobs();
            Button corkk = Row(popup, "CORKK - BDEGA4");
            Point before = Middle(corkk).At;

            Fly(aircraft, "BDEGA");
            Tick(host);

            Assert.Equal(30, scroll.Offset.Y);
            Assert.Equal(before, Middle(corkk).At);
        }
        finally
        {
            Close(window, popup);
            FlyoutAppearance.FontSize = font;
        }
    }

    [AvaloniaFact]
    public void FixCrossedWhileItsRowIsHeldDown_StillSendsThatRow()
    {
        var host = new RecordingMenuHost("");
        AircraftModel aircraft = Arrival("LOZIT", "BDEGA");
        (Window window, Popup popup) = Open(aircraft, host);
        try
        {
            (TopLevel top, Point at) = Middle(Row(popup, "LOZIT - BDEGA4"));
            top.MouseDown(at, MouseButton.Left);
            Fly(aircraft, "BDEGA");
            Tick(host);
            top.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(["DAL1342 DCTF LOZIT"], Sent(host));
        }
        finally
        {
            Close(window, popup);
        }
    }

    [AvaloniaFact]
    public void RouteRunsOutOrIsLeftForAHeading_WhileOpen_BringsNoCrossedFixBack()
    {
        var host = new RecordingMenuHost("");
        AircraftModel aircraft = Arrival("BDEGA");
        (Window window, Popup popup) = Open(aircraft, host);
        try
        {
            Assert.True(IsLit(Buttons(popup)[0]));

            aircraft.AssignedHeading = new MagneticHeading(130);
            aircraft.Position = EuroScopeCopxListTests.Between("LOZIT", "BDEGA", 0.5);
            Fly(aircraft);
            Tick(host);
            Assert.Equal("BDEGA - BDEGA4", Rows(popup)[0]);
            Assert.DoesNotContain(Buttons(popup), IsLit);

            aircraft.AssignedHeading = null;
            Fly(aircraft, "BDEGA");
            Tick(host);
            aircraft.Position = EuroScopeCopxListTests.Between("LOZIT", "BDEGA", 1);
            Fly(aircraft);
            Tick(host);
            Assert.Equal(["CORKK - BDEGA4", "BRIXX - BDEGA4", "CEPIN - I28R", "AXMUL - I28R", "KSFO  - direct", "Enter name"], Rows(popup));
        }
        finally
        {
            Close(window, popup);
        }
    }

    [AvaloniaFact]
    public void LastFixCrossed_WithNoDestination_LeavesEnterNameAlone()
    {
        var host = new RecordingMenuHost("");
        var aircraft = new AircraftModel
        {
            Callsign = "N1",
            Route = "SUNOL",
            Position = EuroScopeCopxListTests.Between("SUNOL", "SUNOL", 0),
        };
        Fly(aircraft, "SUNOL");
        (Window window, Popup popup) = Open(aircraft, host);
        try
        {
            Assert.Equal(["SUNOL - direct", "Enter name"], Rows(popup));

            Fly(aircraft);
            Tick(host);

            Assert.Equal(["Enter name"], Rows(popup));
        }
        finally
        {
            Close(window, popup);
        }
    }

    [AvaloniaFact]
    public void LongRoute_OpensAtItsTop()
    {
        string[] flown = [.. (NavigationDatabase.Instance.GetAirwayFragments("V6") is [var first, ..] ? first : []).Distinct().Take(25)];
        Assert.Equal(25, flown.Length);
        AircraftModel aircraft = Arrival(flown);
        aircraft.Route = "";
        (Window window, Popup popup) = Open(aircraft, new RecordingMenuHost(""));
        try
        {
            ScrollViewer scroll = Assert.IsType<Control>(popup.Child, exactMatch: false).GetLogicalDescendants().OfType<ScrollViewer>().First();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.Equal(0, scroll.Offset.Y);
            Assert.StartsWith(flown[0], Rows(popup)[0], StringComparison.Ordinal);
        }
        finally
        {
            Close(window, popup);
        }
    }

    [AvaloniaFact]
    public void FixFiledTwice_OpensTheList()
    {
        AircraftModel aircraft = Arrival();
        aircraft.Route = "OAK V6 SAC V6 OAK";
        aircraft.Position = EuroScopeCopxListTests.Between("KSEA", "OAK", 0.9);
        aircraft.AssignedHeading = new MagneticHeading(130);

        (Window window, Popup popup) = Open(aircraft, new RecordingMenuHost(""));
        Close(window, popup);

        Assert.Single(Rows(popup), row => row.StartsWith("OAK ", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void ExpectedApproach_ChangedOrClearedWhileOpen_ChangesItsRows()
    {
        var host = new RecordingMenuHost("");
        AircraftModel aircraft = Arrival("BRIXX");
        (Window window, Popup popup) = Open(aircraft, host);
        try
        {
            aircraft.ExpectedApproach = "I28L";
            Tick(host);
            Assert.Equal(["BRIXX - BDEGA4", "HEMAN - I28L", "DUYET - I28L", "KSFO  - direct", "Enter name"], Rows(popup));

            aircraft.ExpectedApproach = null;
            Tick(host);
            Assert.DoesNotContain(Rows(popup), row => row.EndsWith("I28L", StringComparison.Ordinal));
        }
        finally
        {
            Close(window, popup);
        }
    }

    [AvaloniaFact]
    public void FlyingDirectToTheDestination_LightsTheDestinationRow()
    {
        Popup popup = EuroScopeCopxFlyout.Build(new Border(), Arrival("KSFO"), new RecordingMenuHost(""), _ => { });

        Assert.True(IsLit(Row(popup, "KSFO  - direct")));
        Assert.False(IsLit(Row(popup, "CEPIN - I28R")));
        Assert.False(IsLit(Row(popup, EuroScopeCopxFlyout.EnterName)));
    }

    [AvaloniaFact]
    public void DirectToDeparture_LightsNothing()
    {
        var aircraft = new AircraftModel
        {
            Callsign = "N1",
            Departure = "KOAK",
            Destination = "KLAX",
            NavigatingTo = "KOAK",
            NavigationRoute = ["KOAK"],
        };
        Popup popup = EuroScopeCopxFlyout.Build(new Border(), aircraft, new RecordingMenuHost(""), _ => { });

        Assert.DoesNotContain(Buttons(popup), IsLit);
    }

    [AvaloniaFact]
    public void OnAHeading_LightsNothing()
    {
        AircraftModel aircraft = Arrival();
        aircraft.AssignedHeading = new MagneticHeading(130);
        Popup popup = EuroScopeCopxFlyout.Build(new Border(), aircraft, new RecordingMenuHost(""), _ => { });

        Assert.DoesNotContain(Buttons(popup), IsLit);
    }

    [AvaloniaFact]
    public void FlyingToBdega_LightsItsRow()
    {
        Popup popup = EuroScopeCopxFlyout.Build(new Border(), Arrival("BDEGA"), new RecordingMenuHost(""), _ => { });

        Assert.True(IsLit(Row(popup, "BDEGA - BDEGA4")));
        Assert.Single(Buttons(popup), IsLit);
    }

    /// <summary>A EuroScope scope showing DAL1342 as <paramref name="setUp"/> leaves it, its COPX field clicked.</summary>
    private static async Task<(MainViewModel Main, ScopeViewModel Scope, ScopeView View, Window Window)> ClickFieldAsync(Action<AircraftModel> setUp)
    {
        MainViewModel main = await MainAsync();
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        PickLook(main, ScopeTemplates.EuroScopeId);
        main.OpenScope = scope;
        var view = new ScopeView { DataContext = scope };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = view,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AircraftModel aircraft = Arrival("LOZIT", "BDEGA");
        aircraft.FlightRules = "IFR";
        setUp(aircraft);
        main.Aircraft.Add(aircraft);
        view.OnFieldClicked(aircraft.Callsign, ScopeFieldAction.OpenCopxList, default, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        return (main, scope, view, window);
    }

    private static void CloseScope(Window window, ScopeView view)
    {
        view.ActiveContextMenu?.Close();
        view.ActiveEntryPopup?.Close();
        Dispatcher.UIThread.RunJobs();
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task FieldClick_OpensTheList_AndAShiftClickStagesTheDirect()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ClickFieldAsync(_ => { });
        try
        {
            string statusBefore = main.StatusText;
            Popup popup = Assert.IsType<Popup>(view.ActiveEntryPopup);

            ClickInPopup(Row(popup, "BDEGA - BDEGA4"), RawInputModifiers.Shift);

            Assert.Equal("$ DAL1342 DCTF BDEGA", scope.EntryText);
            Assert.Equal(statusBefore, main.StatusText);
            Assert.Null(view.ActiveEntryPopup);
        }
        finally
        {
            CloseScope(window, view);
        }
    }

    [AvaloniaFact]
    public async Task EnterName_PutsTheNameBoxInTheListsPlace()
    {
        (_, _, ScopeView view, Window window) = await ClickFieldAsync(_ => { });
        try
        {
            Popup list = Assert.IsType<Popup>(view.ActiveEntryPopup);

            ClickInPopup(Row(list, "Enter name"), RawInputModifiers.None);

            Popup entry = Assert.IsType<Popup>(view.ActiveEntryPopup);
            Assert.NotSame(list, entry);
            Assert.True(entry.IsOpen);
            Assert.False(list.IsOpen);
        }
        finally
        {
            CloseScope(window, view);
        }
    }

    [AvaloniaFact]
    public async Task EscapeClosesTheOpenList()
    {
        (_, _, ScopeView view, Window window) = await ClickFieldAsync(_ => { });
        try
        {
            Popup popup = Assert.IsType<Popup>(view.ActiveEntryPopup);
            TopLevel top = Assert.IsType<TopLevel>(TopLevel.GetTopLevel(popup.Child!), exactMatch: false);

            top.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.False(popup.IsOpen);
        }
        finally
        {
            CloseScope(window, view);
        }
    }

    /// <summary>The field follows the AHDG field: a VFR aircraft in flight opens it, one on the ground does not.</summary>
    [AvaloniaTheory]
    [InlineData("VFR", false, true)]
    [InlineData("IFR", true, false)]
    public async Task FieldClick_OpensTheListOnlyInFlight(string flightRules, bool onGround, bool opens)
    {
        (_, _, ScopeView view, Window window) = await ClickFieldAsync(aircraft =>
        {
            aircraft.FlightRules = flightRules;
            aircraft.IsOnGround = onGround;
        });
        try
        {
            Assert.Equal(opens, view.ActiveEntryPopup is not null);
            Assert.Null(view.ActiveContextMenu);
        }
        finally
        {
            CloseScope(window, view);
        }
    }
}
