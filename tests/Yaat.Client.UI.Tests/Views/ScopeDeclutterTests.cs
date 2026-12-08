using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Eram;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// ERAM's declutter levels on the Radar: 1 hides the toolbar and its SHOW tile, 2 also the CRR view wherever it shows, 3 also
/// the entry boxes and the clock line, the weather lines staying. The STARS layout never changes, and on Mixed the classic bar
/// stays while the CRR view, the entry boxes and the clock follow the level.
/// </summary>
public class ScopeDeclutterTests
{
    private static readonly ScopePlacement BottomRight = new(ScopeCorner.BottomRight, 10, 10);

    [AvaloniaFact]
    public async Task Level1_OnEram_CollapsesTheBarRow_WithNoShowTile_AndLevel0RestoresTheBar()
    {
        (ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("eram");
        try
        {
            SetLevel(scope, window, 1);

            Assert.Equal(0, BarRow(host).Height.Value);
            Assert.False(Slot(host, "BarSlot").IsVisible);
            Assert.Null(Slot(host, "ShowSlot").Content);
            Assert.False(Slot(host, "ShowSlot").IsVisible);
            Assert.False(scope.IsBarHidden);

            SetLevel(scope, window, 0);

            Assert.Equal(EramMasterLayout.BarHeight, BarRow(host).Height.Value);
            Assert.True(Slot(host, "BarSlot").IsVisible);
            Assert.Null(Slot(host, "ShowSlot").Content);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task WithTheBarHidden_Level0ShowsTheShowTile_AndLevel1HidesIt()
    {
        (ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("eram");
        try
        {
            scope.RunCommand(ScopeToolbarButtons.BarHideCommand);
            Settle(window);
            Assert.IsType<EramToolbarButton>(Slot(host, "ShowSlot").Content);

            SetLevel(scope, window, 1);
            Assert.Null(Slot(host, "ShowSlot").Content);
            Assert.False(Slot(host, "ShowSlot").IsVisible);
            Assert.Equal(0, BarRow(host).Height.Value);
            Assert.True(scope.IsBarHidden);

            SetLevel(scope, window, 0);
            Assert.IsType<EramToolbarButton>(Slot(host, "ShowSlot").Content);
            Assert.True(Slot(host, "ShowSlot").IsVisible);
            Assert.Equal(0, BarRow(host).Height.Value);
            Assert.True(scope.IsBarHidden);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task Level2_HidesTheCrrViewDockedOrFloating_KeepsTheOthers_AndKeepsItOpen()
    {
        (ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("eram");
        try
        {
            scope.SetViewPlace(ScopeToolbarButtons.ViewSsaName, null);
            scope.SetViewOpen(ScopeToolbarButtons.ViewCrrName, true);
            Settle(window);
            Assert.Equal([ScopeToolbarButtons.ViewSsaName, ScopeToolbarButtons.ViewCrrName], scope.DockViews.Select(v => v.Name));

            SetLevel(scope, window, 2);
            Assert.Equal([ScopeToolbarButtons.ViewSsaName], scope.DockViews.Select(v => v.Name));
            Assert.True(scope.IsViewOpen(ScopeToolbarButtons.ViewCrrName));
            Assert.Contains(ScopeToolbarButtons.ViewCrrName, scope.OpenViews);
            Assert.True(host.ScopeDock.IsVisible);

            SetLevel(scope, window, 0);
            Assert.Equal([ScopeToolbarButtons.ViewSsaName, ScopeToolbarButtons.ViewCrrName], scope.DockViews.Select(v => v.Name));

            scope.SetViewPlace(ScopeToolbarButtons.ViewCrrName, BottomRight);
            Assert.Contains(scope.FloatingViews, v => v.Name == ScopeToolbarButtons.ViewCrrName);
            SetLevel(scope, window, 3);
            Assert.DoesNotContain(scope.FloatingViews, v => v.Name == ScopeToolbarButtons.ViewCrrName);
            SetLevel(scope, window, 1);
            Assert.Contains(scope.FloatingViews, v => v.Name == ScopeToolbarButtons.ViewCrrName);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task Level2_WithOnlyTheCrrDocked_CollapsesTheDock_AndLevel0BringsItBack()
    {
        (ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("eram");
        try
        {
            scope.SetViewOpen(ScopeToolbarButtons.ViewCrrName, true);
            Settle(window);
            Assert.True(scope.HasDockedViews);
            Assert.True(host.ScopeDock.IsVisible);

            SetLevel(scope, window, 2);
            Assert.False(scope.HasDockedViews);
            Assert.False(host.ScopeDock.IsVisible);

            SetLevel(scope, window, 0);
            Assert.True(scope.HasDockedViews);
            Assert.True(host.ScopeDock.IsVisible);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task Level3_OnEram_HidesTheEntryBoxesAndTheClock_AndKeepsTheWeather()
    {
        (ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("eram");
        try
        {
            ScopeView view = host.ScopeView;
            Assert.True(view.EntryLayer.EramBoxes.IsVisible);
            Assert.Equal(WeatherLines(view).Count + 1, DrawnLines(view).Count);

            SetLevel(scope, window, 3);
            Assert.False(view.EntryLayer.EramBoxes.IsVisible);
            Assert.NotNull(view.Canvas.Weather);
            Assert.Equal(WeatherLines(view), DrawnLines(view));

            SetLevel(scope, window, 2);
            Assert.True(view.EntryLayer.EramBoxes.IsVisible);
            Assert.Equal(WeatherLines(view).Count + 1, DrawnLines(view).Count);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task OnStars_Level3_ChangesNoBarDockEntryAreaOrClock()
    {
        (ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("stars");
        try
        {
            scope.SetViewOpen(ScopeToolbarButtons.ViewCrrName, true);
            Settle(window);
            ScopeView view = host.ScopeView;
            double barRow = BarRow(host).Height.Value;
            bool starsArea = view.EntryLayer.StarsArea.IsVisible;

            SetLevel(scope, window, 3);

            Assert.Equal(3, scope.DeclutterLevel);
            Assert.Equal(barRow, BarRow(host).Height.Value);
            Assert.True(Slot(host, "BarSlot").IsVisible);
            Assert.Contains(scope.DockViews, v => v.Name == ScopeToolbarButtons.ViewCrrName);
            Assert.True(host.ScopeDock.IsVisible);
            Assert.Equal(starsArea, view.EntryLayer.StarsArea.IsVisible);
            Assert.False(view.EntryLayer.EramBoxes.IsVisible);
            Assert.Equal(WeatherLines(view).Count + 1, DrawnLines(view).Count);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_TheClassicBarStays_WhileTheCrrViewEntryBoxesAndClockFollowTheLevel()
    {
        (ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("mixed");
        try
        {
            scope.SetViewOpen(ScopeToolbarButtons.ViewCrrName, true);
            Settle(window);
            ScopeView view = host.ScopeView;
            double barRow = BarRow(host).Height.Value;

            SetLevel(scope, window, 3);

            Assert.Equal(barRow, BarRow(host).Height.Value);
            Assert.True(Slot(host, "BarSlot").IsVisible);
            Assert.DoesNotContain(scope.DockViews, v => v.Name == ScopeToolbarButtons.ViewCrrName);
            Assert.False(view.EntryLayer.EramBoxes.IsVisible);
            Assert.Equal(WeatherLines(view), DrawnLines(view));
        }
        finally
        {
            Close(window, scope);
        }
    }

    private static async Task<(ScopeViewModel Scope, ScopeHost Host, Window Window)> ShowHostAsync(string profile)
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeTestFixture.OpenScopeAsync();
        main.RunScopeCommand($".scope profile {profile}");
        var host = new ScopeHost { DataContext = scope };
        var window = new Window
        {
            Width = 1200,
            Height = 800,
            Content = host,
        };
        window.Show();
        Settle(window);
        return (scope, host, window);
    }

    private static void SetLevel(ScopeViewModel scope, Window window, int level)
    {
        scope.ApplyDeclutterLevel(level);
        Settle(window);
    }

    private static IReadOnlyList<string> WeatherLines(ScopeView view) =>
        view.Canvas.Weather?.Lines ?? throw new InvalidOperationException("no weather overlay");

    private static IReadOnlyList<string> DrawnLines(ScopeView view) =>
        view.Canvas.RenderSnapshotForTesting().Overlays?.Weather?.DrawnLines ?? throw new InvalidOperationException("no weather overlay");

    private static RowDefinition BarRow(ScopeHost host) => host.FindControl<Grid>("HostGrid")!.RowDefinitions[0];

    private static ContentControl Slot(ScopeHost host, string name) => host.FindControl<ContentControl>(name)!;

    private static void Settle(Window window)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Close(Window window, ScopeViewModel scope)
    {
        window.Close();
        scope.Dispose();
        Dispatcher.UIThread.RunJobs();
    }
}
