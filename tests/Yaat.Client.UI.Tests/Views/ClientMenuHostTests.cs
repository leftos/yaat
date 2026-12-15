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
using Yaat.Client.Views.Scope;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Situation;

namespace Yaat.Client.UI.Tests.Views;

// The one menu host every view builds per right-click.
public class ClientMenuHostTests
{
    /// <summary>Before the navigation data loads a fix box is offered nothing, where the command bar's suggester would throw.</summary>
    [AvaloniaFact]
    public void SuggestFixes_WithoutNavigationData_OffersNone()
    {
        var aircraft = new AircraftModel { Callsign = "N123AB", Route = "SUNOL V25 ECA" };

        Assert.Empty(ClientMenuHost.SuggestFixes("SUN", aircraft, null));
    }

    /// <summary>The Scratchpad box's limit is the one the server sent with the student's display config.</summary>
    [AvaloniaFact]
    public void ScratchpadMaxLength_ReadsTheLimitTheServerSent()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "4U", null, 4));

        Assert.Equal(4, new ClientMenuHost(main, null, new Border()).ScratchpadMaxLength);
    }

    /// <summary>
    /// No limit from the server (0 from an older checkpoint, or no display config at all) reads as the server's default of 3.
    /// </summary>
    [AvaloniaFact]
    public void ScratchpadMaxLength_NoLimitFromTheServer_ReadsThree()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var host = new ClientMenuHost(main, null, new Border());

        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "4U", null, 0));
        Assert.Equal(3, host.ScratchpadMaxLength);

        main.SetActivePositionFromServer(null);
        Assert.Equal(3, host.ScratchpadMaxLength);
    }

    /// <summary>A point is named from the Scope's map source.</summary>
    [AvaloniaFact]
    public async Task DescribePoint_ReadsTheSourcesFixes()
    {
        (MainViewModel main, GatedStartupLoads loads) = GatedStartupLoads.Create();
        loads.Gate.SetResult();
        await main.NavDataInitialization;
        string? expected = main.ScopeMaps.DescribePoint(37.80, -122.30);
        Assert.NotNull(expected);

        var host = new ClientMenuHost(main, null, new Border());

        Assert.Equal(expected, host.DescribePoint(new LatLon(37.80, -122.30)));
    }

    [AvaloniaFact]
    public async Task FailedSend_IsShownInTheStatusLine()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        await main.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        var host = new ClientMenuHost(main, null, new Border());

        // Not connected to a server, so the send throws; the host shows it rather than letting it escape the click.
        await host.SendAsync("AAL123", "FH 270", "AB");

        Assert.StartsWith("Command error:", main.StatusText);
    }

    [AvaloniaFact]
    public void GetAirborneTraffic_NearestFirst_EveryOne_ExcludesSelfDelayedAndShadows()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var at = new LatLon(37.5, -122.0);
        AircraftModel self = Airborne("N302AB", at, 3000);
        main.Aircraft.Add(self);
        // Added farthest first, so the order must come from the distance, not the list.
        foreach (int i in Enumerable.Range(1, 7).Reverse())
        {
            main.Aircraft.Add(Airborne($"AAL{i}", new LatLon(at.Lat + (i * 0.01), at.Lon), 3000 + (i * 100)));
        }

        AircraftModel delayed = Airborne("DLY1", new LatLon(at.Lat + 0.001, at.Lon), 3000);
        delayed.Status = "Delayed (5:00)";
        AircraftModel shadow = Airborne("SHD1", new LatLon(at.Lat + 0.002, at.Lon), 3000);
        shadow.IsLiveTraffic = true;
        AircraftModel onGround = Airborne("GND1", new LatLon(at.Lat + 0.003, at.Lon), 0);
        onGround.IsOnGround = true;
        main.Aircraft.Add(delayed);
        main.Aircraft.Add(shadow);
        main.Aircraft.Add(onGround);
        var host = new ClientMenuHost(main, self, new Border());

        IReadOnlyList<MenuAirborneTrafficRow> rows = host.GetAirborneTraffic("N302AB");

        Assert.Equal(["AAL1", "AAL2", "AAL3", "AAL4", "AAL5", "AAL6", "AAL7"], rows.Select(row => row.Callsign));
        Assert.Equal(new MenuTrafficRow("AAL1", "B738", rows[0].Traffic.DistanceNm, 12, 100), rows[0].Traffic);
        Assert.Equal(1, RelativeGeometry.WholeNm(rows[0].Traffic.DistanceNm));
        Assert.Empty(host.GetAirborneTraffic("NOPE"));
    }

    /// <summary>The direction of flight comes from the target's true track and its leg from the sim's pattern position.</summary>
    [AvaloniaFact]
    public void GetAirborneTraffic_DirectionFromTrueTrack_LegFromPatternPosition()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var at = new LatLon(37.5, -122.0);
        AircraftModel self = Airborne("N302AB", at, 3000);
        AircraftModel pattern = Airborne("N738SP", new LatLon(at.Lat + 0.01, at.Lon), 1000);
        pattern.TrueTrack = 95;
        pattern.AssignedRunway = "28L";
        pattern.PatternPosition = new PatternPosition(PatternEntryLeg.Downwind, PatternDirection.Left, 1.2);
        AircraftModel cruising = Airborne("N22RX", new LatLon(at.Lat + 0.02, at.Lon), 3500);
        cruising.TrueTrack = 268;
        main.Aircraft.Add(self);
        main.Aircraft.Add(pattern);
        main.Aircraft.Add(cruising);
        var host = new ClientMenuHost(main, self, new Border());

        IReadOnlyList<MenuAirborneTrafficRow> rows = host.GetAirborneTraffic("N302AB");

        Assert.Equal(("eastbound", "left downwind 28L"), (rows[0].Direction, rows[0].Leg));
        Assert.Equal(("westbound", (string?)null), (rows[1].Direction, rows[1].Leg));
    }

    [AvaloniaFact]
    public void GetAirborneTraffic_TypeDropsTheEquipmentSuffix()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var at = new LatLon(37.5, -122.0);
        AircraftModel self = Airborne("N302AB", at, 3000);
        AircraftModel heavy = Airborne("AFR84", new LatLon(at.Lat + 0.01, at.Lon), 4000);
        heavy.FiledAircraftType = "B77W/L";
        main.Aircraft.Add(self);
        main.Aircraft.Add(heavy);
        var host = new ClientMenuHost(main, self, new Border());

        Assert.Equal("B77W", Assert.Single(host.GetAirborneTraffic("N302AB")).Traffic.AircraftType);
    }

    private static AircraftModel Airborne(string callsign, LatLon position, double altitude) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            IsOnGround = false,
            Position = position,
            Heading = new TrueHeading(0),
            Altitude = altitude,
        };

    /// <summary>
    /// The flight-plan editor opens on the named aircraft, found in the main view model's list when it is not the menu's
    /// own; a callsign no longer in the list opens nothing.
    /// </summary>
    [AvaloniaFact]
    public void OpenFlightPlanEditor_OpensOnTheCallsignsAircraft()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Aircraft.Add(new AircraftModel { Callsign = "DAL2" });
        var host = new ClientMenuHost(main, new AircraftModel { Callsign = "UAL1" }, new Border());
        try
        {
            host.OpenFlightPlanEditor("DAL2");
            Assert.Equal("DAL2 - Flight Plan", FlightPlanEditorManager.OpenEditor?.Title);

            host.OpenFlightPlanEditor("GONE1");
            Assert.Equal("DAL2 - Flight Plan", FlightPlanEditorManager.OpenEditor?.Title);
        }
        finally
        {
            FlightPlanEditorManager.Close();
        }
    }

    /// <summary>
    /// The Report when flyout's nearby points near KOAK: at most six, nearest first, every name one REPORT takes, and the
    /// runway 30 numbers landmark among them.
    /// </summary>
    [AvaloniaFact]
    public void GetReportingPointsNearby_NearOakland_ListsTheNearestReportablePoints()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        var host = new ClientMenuHost(new MainViewModel(new FakeFilePickerService()), null, new Border());

        IReadOnlyList<NearbyReportingPoint> points = host.GetReportingPointsNearby(new LatLon(37.7213, -122.2207));

        Assert.InRange(points.Count, 1, NearbyReportingPoint.ReportWhenMaxNearbyPoints);
        Assert.Equal([.. points.OrderBy(point => point.DistanceNm)], points);
        Assert.All(points, point => Assert.True(CommandParser.IsReportFixName(point.Name), $"{point.Name} is no REPORT fix name"));
        NearbyReportingPoint numbers = Assert.Single(points, point => point.Name == "OAK30NUM");
        Assert.True(numbers.DistanceNm < NearbyReportingPoint.ReportWhenNearbyRadiusNm);
        Assert.DoesNotContain(points, point => point.Name is "KOAK" or "OAK163001");
    }

    /// <summary>Fifty miles offshore no reporting point lies within the radius.</summary>
    [AvaloniaFact]
    public void GetReportingPointsNearby_Offshore_ListsNone()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        var host = new ClientMenuHost(new MainViewModel(new FakeFilePickerService()), null, new Border());

        Assert.Empty(host.GetReportingPointsNearby(new LatLon(37.0, -124.0)));
    }

    [AvaloniaFact]
    public void EnterDrawRoute_ShowsTheGroundViewThenStartsTheDraw()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        var main = new MainViewModel(new FakeFilePickerService());
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        AircraftModel ac = MenuGoldenFixtures.For(MenuView.Scope).Single(f => f.Name == "taxiing").Aircraft;
        main.Aircraft.Add(ac);
        main.SelectedTabIndex = 0;
        Assert.False(main.IsGroundViewPoppedOut);
        Assert.Null(main.GroundShownAirportId);

        new ClientMenuHost(main, ac, new Border()).EnterDrawRoute(ac.Callsign);

        Assert.NotNull(main.GroundShownAirportId);
        Assert.True(main.Ground.IsDrawingRoute, "The draw should start on the primary ground view.");
    }

    // Picks Draw heading… from an open aircraft menu on the control, as a click does: the item's click, then the menu closing.
    private static void PickDrawHeading(MainViewModel vm, AircraftModel ac, Control anchor)
    {
        var host = new ClientMenuHost(vm, ac, anchor);
        var context = new MenuContext(new MenuClick(ac.Callsign, null, null, []), host.Session);
        var menu = new ContextMenu();
        MenuItem item = Assert.IsType<MenuItem>(MenuCatalog.Get(MenuIds.HeadingDraw).Build(ac, context, host));
        menu.Items.Add(item);
        menu.Open(anchor);
        MainWindowHost.Pump();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        MainWindowHost.Pump();
    }

    /// <summary>
    /// Draw heading… picked in the Aircraft List (tab 0) or the Ground view (tab 1) selects the docked Radar's tab and starts
    /// the heading there, with the keyboard, so Esc cancels it.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    public void EnterDrawHeading_FromAnotherTab_ShowsTheDockedRadarAndStartsThere(int fromTab)
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            vm.IsScopePoppedOut = false;
            vm.SelectedTabIndex = fromTab;
            MainWindowHost.Pump();
            AircraftModel ac = ScopeTestFixture.AddAircraft(vm, "UAL1", 5000);

            PickDrawHeading(vm, ac, main);

            Assert.Equal(MainWindow.ScopeTabIndex, vm.SelectedTabIndex);
            ScopeView view = main.FindControl<ScopeHost>("DockedScopeHost")!.ScopeView;
            Assert.True(view.Canvas.IsHeadingVectorActive);
            Assert.True(view.IsKeyFocusInside());

            main.DispatchKey(Key.Escape);

            Assert.False(view.Canvas.IsHeadingVectorActive);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    /// <summary>With the Radar popped out its window comes forward and takes the heading; the main window's tab stays.</summary>
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    public void EnterDrawHeading_FromAnotherTab_BringsThePoppedOutRadarForwardAndStartsThere(int fromTab)
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            vm.IsScopePoppedOut = true;
            vm.SelectedTabIndex = fromTab;
            MainWindowHost.Pump();
            ScopeWindow window = main.ScopeWindow!;
            window.WindowState = WindowState.Minimized;
            MainWindowHost.Pump();
            int activations = 0;
            window.Activated += (_, _) => activations++;
            AircraftModel ac = ScopeTestFixture.AddAircraft(vm, "UAL1", 5000);

            PickDrawHeading(vm, ac, main);

            Assert.Equal(fromTab, vm.SelectedTabIndex);
            Assert.Equal(WindowState.Normal, window.WindowState);
            Assert.True(activations > 0, "The popped-out Radar's window was not brought forward.");
            Assert.True(window.ScopeHost.ScopeView.Canvas.IsHeadingVectorActive);
            Assert.False(main.FindControl<ScopeHost>("DockedScopeHost")!.ScopeView.Canvas.IsHeadingVectorActive);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    /// <summary>
    /// A Radar's own menu starts the heading on that Radar whichever is active; a menu elsewhere starts it on the active one.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnterDrawHeading_WithTwoRadars_StartsOnTheMenusOwn_ElseOnTheActive(bool fromRadarMenu)
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        ScopeViewInstance? extra = null;
        try
        {
            vm.IsScopePoppedOut = false;
            vm.SelectedTabIndex = 0;
            extra = vm.OpenExtraScopeView();
            MainWindowHost.Pump();
            ScopeView second = main.ExtraScopeWindows[extra].ScopeHost.ScopeView;
            vm.ActiveScope = fromRadarMenu ? vm.PrimaryScope : extra.Vm;
            AircraftModel ac = ScopeTestFixture.AddAircraft(vm, "UAL1", 5000);

            PickDrawHeading(vm, ac, fromRadarMenu ? second.Canvas : main);

            Assert.True(second.Canvas.IsHeadingVectorActive);
            Assert.Equal(0, vm.SelectedTabIndex);
        }
        finally
        {
            if (extra is not null)
            {
                vm.CloseExtraScopeView(extra);
            }

            MainWindowHost.CloseAll(main);
        }
    }

    /// <summary>
    /// A custom quick command carries text the controller typed, so its click goes through the VFR gate as a favorite's
    /// does: a VFR-only command offered under Both is refused for an IFR aircraft when VFR commands for IFR are off, and
    /// passes the gate for a VFR aircraft (whose send then fails only because no server is connected).
    /// </summary>
    [AvaloniaTheory]
    [InlineData("IFR", true)]
    [InlineData("VFR", false)]
    public async Task CustomQuickCommand_Click_GoesThroughTheVfrGate(string flightRules, bool rejected)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        await main.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        VfrCommandsForIfr savedMode = main.Preferences.VfrCommandsForIfr;
        main.Preferences.SetVfrCommandsForIfr(VfrCommandsForIfr.None);
        try
        {
            var ac = new AircraftModel
            {
                Callsign = "N123AB",
                CurrentPhase = "",
                IsOnGround = false,
                FlightRules = flightRules,
                Situation = AircraftSituation.IfrEnroute,
            };
            main.Aircraft.Add(ac);
            var host = new ClientMenuHost(main, ac, new Border());
            var context = new MenuContext(new MenuClick(ac.Callsign, null, null, []), host.Session);
            List<QuickCommandEntry> entries = [new CustomQuickCommandEntry("Left traffic", "MLT", null, MenuFlightRules.Both)];
            MenuCatalogEntry entry = Assert.Single(QuickCommandResolver.Resolve(entries, ac, context, _ => true).Text);
            MenuItem item = Assert.IsType<MenuItem>(entry.Build(ac, context, host));

            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            HeadlessWindowExtensions.PumpDispatcher();

            string? rejection = VfrCommandGate.Evaluate(ac, "MLT", VfrCommandsForIfr.None).RejectionMessage;
            if (rejected)
            {
                Assert.NotNull(rejection);
                Assert.Equal(rejection, main.StatusText);
            }
            else
            {
                Assert.Null(rejection);
                Assert.StartsWith("Command error:", main.StatusText);
            }
        }
        finally
        {
            main.Preferences.SetVfrCommandsForIfr(savedMode);
        }
    }

    /// <summary>A custom quick command is sent as typed input is: a macro it names goes out as its expansion.</summary>
    [AvaloniaFact]
    public void CustomQuickCommand_WithMacro_SendsTheExpansion()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Preferences.SetMacros([new MacroDefinition { Name = "WD", Expansion = "FH 270" }]);

        Assert.Equal("FH 270", CustomQuickCommandSend(main, "!WD"));
    }

    /// <summary>A custom quick command is sent as typed input is: a verb typed under a renamed alias goes out canonical.</summary>
    [AvaloniaFact]
    public void CustomQuickCommand_WithRenamedAlias_SendsCanonical()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var scheme = CommandScheme.Default();
        scheme.Patterns[CanonicalCommandType.FlyHeading].Aliases = ["TURNTO"];
        main.Preferences.SetCommandScheme(scheme);

        Assert.Equal("FH 270", CustomQuickCommandSend(main, "TURNTO 270"));
    }

    /// <summary>A custom quick command naming a macro that does not exist goes out as typed, so the server's rejection names it.</summary>
    [AvaloniaFact]
    public void CustomQuickCommand_WithUnknownMacro_SendsTheTextAsTyped()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Preferences.SetMacros([]);

        Assert.Equal("!GONE", CustomQuickCommandSend(main, "!GONE"));
    }

    /// <summary>Each menu reads the macros as they are when it opens, so an edit between two menus reaches the second.</summary>
    [AvaloniaFact]
    public void CustomQuickCommand_MacroEditedBetweenMenus_SendsTheNewExpansion()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Preferences.SetMacros([new MacroDefinition { Name = "WD", Expansion = "FH 270" }]);
        AircraftModel ac = AddCustomQuickCommand(main, "!WD");
        Assert.Equal("FH 270", MenuSend(main, ac));

        main.Preferences.SetMacros([new MacroDefinition { Name = "WD", Expansion = "FH 090" }]);

        Assert.Equal("FH 090", MenuSend(main, ac));
    }

    // The command the client host's menu sends for a custom quick command holding text, as its menu item records it.
    private static string? CustomQuickCommandSend(MainViewModel main, string text) => MenuSend(main, AddCustomQuickCommand(main, text));

    // Stores a custom quick command holding text as the IFR-enroute list, and adds an aircraft in that situation.
    private static AircraftModel AddCustomQuickCommand(MainViewModel main, string text)
    {
        main.Preferences.SetQuickCommandList(AircraftSituation.IfrEnroute, [new CustomQuickCommandEntry("Custom", text, null, MenuFlightRules.Both)]);
        var ac = new AircraftModel
        {
            Callsign = "N123AB",
            CurrentPhase = "",
            IsOnGround = false,
            FlightRules = "IFR",
            Situation = AircraftSituation.IfrEnroute,
        };
        main.Aircraft.Add(ac);
        return ac;
    }

    // Opens a fresh client-host menu on the aircraft and returns what its single quick command sends.
    private static string? MenuSend(MainViewModel main, AircraftModel ac)
    {
        var host = new ClientMenuHost(main, ac, new Border());
        var context = new MenuContext(new MenuClick(ac.Callsign, null, null, []), host.Session);
        MenuCatalogEntry entry = Assert.Single(QuickCommandResolver.Resolve(ac, context, _ => true).Text);
        return MenuCommandText.GetCommand(Assert.IsType<MenuItem>(entry.Build(ac, context, host)));
    }
}
