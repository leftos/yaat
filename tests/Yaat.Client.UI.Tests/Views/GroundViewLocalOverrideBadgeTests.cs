using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;
using Yaat.Sim.Data;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Ground View marks a room's local airport layout override (<see cref="GroundLayoutDto.IsLocalOverride"/>) with a badge
/// over the map; the airport's vNAS map shows none.
/// </summary>
public class GroundViewLocalOverrideBadgeTests
{
    [AvaloniaFact]
    public void Badge_IsShownOnlyForALocalLayoutOverride()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        var main = new MainViewModel(new FakeFilePickerService());
        var view = new GroundView { DataContext = main.Ground };
        var window = new Window { DataContext = main, Content = view };
        window.Show();
        try
        {
            main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
            Dispatcher.UIThread.RunJobs();
            Control badge = view.FindControl<Control>("LocalOverrideBadge")!;
            Assert.False(main.Ground.IsLocalOverride);
            Assert.False(badge.IsEffectivelyVisible);

            main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient with { IsLocalOverride = true });
            Dispatcher.UIThread.RunJobs();

            Assert.True(main.Ground.IsLocalOverride);
            Assert.True(badge.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
