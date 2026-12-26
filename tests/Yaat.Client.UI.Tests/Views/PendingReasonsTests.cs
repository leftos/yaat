using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim.Commands;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// What a queued command waits on, wherever queued commands are listed: the text comes from the DTO's pending items and the
/// client's scenario clock, so a countdown runs with no aircraft update.
/// </summary>
public class PendingReasonsTests
{
    private static readonly PendingCommandItem Running = new(0, "active", "Fly heading 270", null);
    private static readonly PendingCommandItem Timed = new(1, "", "Climb and maintain 5,000", 52);
    private static readonly PendingCommandItem AtFix = new(2, "at PANES", "Reduce speed to 210", null);

    private static AircraftDto MakeAircraft(params PendingCommandItem[] items) =>
        new()
        {
            Callsign = "UAL1549",
            AircraftType = "B738",
            Latitude = 37.7,
            Longitude = -122.2,
            Heading = 90,
            Altitude = 9000,
            GroundSpeed = 250,
            BeaconCode = 1200,
            TransponderMode = "C",
            Departure = "OAK",
            Destination = "SFO",
            FlightRules = "IFR",
            Status = "Active",
            PendingItems = items,
        };

    private static MainViewModel Bootstrap(params PendingCommandItem[] items)
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "scenario-pending",
                ScenarioName = "Pending",
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = null,
                StudentPositionCallsign = null,
                FlightStripsConfig = null,
                Aircraft = [MakeAircraft(items)],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
        vm.ScenarioElapsedSeconds = 10;
        return vm;
    }

    [AvaloniaFact]
    public void TheClock_CountsThePendingTextDown_AndBackUp_WithNoAircraftUpdate()
    {
        MainViewModel vm = Bootstrap(Running, Timed, AtFix);
        AircraftModel ac = Assert.Single(vm.Aircraft);

        Assert.Equal("[Active] Fly heading 270\n[1] in 0:42: Climb and maintain 5,000\n[2] at PANES: Reduce speed to 210", ac.PendingCommands);
        Assert.Equal(
            [
                new PendingCommandRow("", "active", "Fly heading 270"),
                new PendingCommandRow("[1]", "in 0:42", "Climb and maintain 5,000"),
                new PendingCommandRow("[2]", "at PANES", "Reduce speed to 210"),
            ],
            ac.PendingRows
        );

        vm.ScenarioElapsedSeconds = 11;
        Assert.Contains("[1] in 0:41: ", ac.PendingCommands);
        Assert.Equal("in 0:41", ac.PendingRows[1].Reason);

        vm.ScenarioElapsedSeconds = 5;
        Assert.Contains("[1] in 0:47: ", ac.PendingCommands);
        Assert.Equal("in 0:47", ac.PendingRows[1].Reason);
    }

    [AvaloniaFact]
    public void AnAircraftUpdate_ReplacesThePendingText()
    {
        MainViewModel vm = Bootstrap(Timed);
        AircraftModel ac = Assert.Single(vm.Aircraft);
        Assert.True(ac.HasPendingTimer);

        vm.OnAircraftUpdated(MakeAircraft(AtFix));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("[2] at PANES: Reduce speed to 210", ac.PendingCommands);
        Assert.False(ac.HasPendingTimer);

        vm.OnAircraftUpdated(MakeAircraft());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", ac.PendingCommands);
        Assert.Empty(ac.PendingRows);
    }

    [AvaloniaFact]
    public void RefreshPendingText_WithTheSameText_ReportsNoChange_AndKeepsTheRows()
    {
        var ac = AircraftModel.FromDto(MakeAircraft(Timed));

        Assert.True(ac.RefreshPendingText(10));
        IReadOnlyList<PendingCommandRow> rows = ac.PendingRows;

        Assert.False(ac.RefreshPendingText(10));
        Assert.Same(rows, ac.PendingRows);
    }

    [AvaloniaFact]
    public async Task TheOpenRpoQueueCard_FollowsTheClock()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeTestFixture.OpenScopeAsync();
        main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
        var window = new ScopeWindow(main.Preferences, scope);
        window.Show();
        try
        {
            main.ScenarioElapsedSeconds = 10;
            main.OnAircraftUpdated(MakeAircraft(Running, Timed));
            main.RunViewCommand(".view rpoq on");
            Settle(window);
            Assert.Contains("UAL1549 in 0:42: Climb and maintain 5,000 wait", ScopeDockTests.Texts(window));

            main.ScenarioElapsedSeconds = 11;
            Settle(window);
            Assert.Contains("UAL1549 in 0:41: Climb and maintain 5,000 wait", ScopeDockTests.Texts(window));

            main.ScenarioElapsedSeconds = 10;
            Settle(window);
            Assert.Contains("UAL1549 in 0:42: Climb and maintain 5,000 wait", ScopeDockTests.Texts(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheExpandedRow_ShowsTheReasonInItsOwnAmberColumn()
    {
        MainViewModel vm = Bootstrap(Running, Timed);
        var view = new DataGridView { DataContext = vm };
        var window = new Window
        {
            Width = 700,
            Height = 600,
            Content = view,
        };
        window.ShowAndRunLayout();
        try
        {
            view.GetDataGrid()!.SelectedItem = Assert.Single(vm.Aircraft);
            Settle(window);

            TextBlock reason = Assert.Single(VisibleTexts(view), t => t.Text == "in 0:42");
            Assert.True(view.TryFindResource("YaatWarningBrush", view.ActualThemeVariant, out object? amber));
            Assert.Equal(
                Assert.IsType<ISolidColorBrush>(amber, exactMatch: false).Color,
                Assert.IsType<ISolidColorBrush>(reason.Foreground, exactMatch: false).Color
            );

            TextBlock active = Assert.Single(VisibleTexts(view), t => t.Text == "active");
            TextBlock command = Assert.Single(VisibleTexts(view), t => t.Text == "Climb and maintain 5,000");
            Assert.Equal(LeftOf(active, view), LeftOf(reason, view));
            Assert.True(LeftOf(command, view) > LeftOf(reason, view) + reason.Bounds.Width);

            vm.ScenarioElapsedSeconds = 11;
            Settle(window);
            Assert.Single(VisibleTexts(view), t => t.Text == "in 0:41");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheExpandedRow_KeepsTheCommandStill_AndItsLinesTwentyPixelsApart()
    {
        MainViewModel vm = Bootstrap(Running, Timed);
        var view = new DataGridView { DataContext = vm };
        var window = new Window
        {
            Width = 700,
            Height = 600,
            Content = view,
        };
        window.ShowAndRunLayout();
        try
        {
            view.GetDataGrid()!.SelectedItem = Assert.Single(vm.Aircraft);
            Settle(window);

            TextBlock reason = Assert.Single(VisibleTexts(view), t => t.Text == "in 0:42");
            TextBlock activeCommand = Assert.Single(VisibleTexts(view), t => t.Text == "Fly heading 270");
            TextBlock timedCommand = Assert.Single(VisibleTexts(view), t => t.Text == "Climb and maintain 5,000");
            double commandLeft = LeftOf(timedCommand, view);
            Assert.Equal(190, commandLeft - LeftOf(reason, view), 0.5);
            Assert.Equal(20, TopOf(timedCommand, view) - TopOf(activeCommand, view), 0.5);

            vm.ScenarioElapsedSeconds = 11;
            Settle(window);

            Assert.Single(VisibleTexts(view), t => t.Text == "in 0:41");
            TextBlock movedCommand = Assert.Single(VisibleTexts(view), t => t.Text == "Climb and maintain 5,000");
            Assert.Equal(commandLeft, LeftOf(movedCommand, view), 0.5);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static IEnumerable<TextBlock> VisibleTexts(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible);

    private static double LeftOf(Visual visual, Visual root) => visual.TranslatePoint(new Point(0, 0), root)!.Value.X;

    private static double TopOf(Visual visual, Visual root) => visual.TranslatePoint(new Point(0, 0), root)!.Value.Y;
}
