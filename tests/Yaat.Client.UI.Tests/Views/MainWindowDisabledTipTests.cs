using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>A grayed item of the Scenario menu, and the locked sim rate, show what they need while they are grayed.</summary>
public sealed class MainWindowDisabledTipTests
{
    [AvaloniaFact]
    public void GrayedScenarioMenuItems_ShowTheirTooltip()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            MenuItem[] items =
            [
                Named(main, "LoadScenarioMenuItem"),
                Named(main, "RecentScenariosMenuItem"),
                Named(main, "ExportRoomAsScenarioMenuItem"),
                Named(main, "StartLiveSessionMenuItem"),
                Running(main, vm.RestartScenarioCommand),
                Running(main, vm.UnloadScenarioCommand),
            ];

            Assert.All(items, item => Assert.False(item.IsEffectivelyEnabled));
            Assert.All(items, AssertShowsItsTipWhileGrayed);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact]
    public void TheSimRateLockedByLiveTraffic_ShowsItsTooltip()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            vm.SessionLiveTrafficEnabled = true;
            Dispatcher.UIThread.RunJobs();

            ComboBox rate = Assert.Single(
                main.GetLogicalDescendants().OfType<ComboBox>(),
                box => ReferenceEquals(box.ItemsSource, MainViewModel.SimRateOptions)
            );

            Assert.False(rate.IsEffectivelyEnabled);
            AssertShowsItsTipWhileGrayed(rate);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    private static MenuItem Named(MainWindow main, string name) => main.FindControl<MenuItem>(name) ?? throw new InvalidOperationException(name);

    private static MenuItem Running(MainWindow main, ICommand command) =>
        Assert.Single(main.GetLogicalDescendants().OfType<MenuItem>(), item => ReferenceEquals(item.Command, command));

    private static void AssertShowsItsTipWhileGrayed(Control control)
    {
        Assert.True(ToolTip.GetShowOnDisabled(control));
        Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(control) as string));
    }
}
