using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Dcb;
using Yaat.Client.Views.Scope.Toolbar.Eram;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Scope bar scales (Settings › Radar › Toolbar Scale) on the host: the bar of the shown kind, its row, its menus and its
/// hidden-bar SHOW tile all grow by that kind's scale, a change applies to the open host, and a click at a scaled tile's
/// centre reaches that tile. Each test runs on its own empty preferences file, so every scale starts at 100 %.
/// </summary>
public class ScopeHostBarScaleTests
{
    private const double Width = 1200;

    [AvaloniaTheory]
    [InlineData("stars", 45.0)]
    [InlineData("eram", EramMasterLayout.BarHeight)]
    [InlineData("mixed", 45.0)]
    public async Task AtTwoHundredPercent_TheBarAndItsRowAreTwiceTheirHeight_WithoutReopening(string profile, double barHeight)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync(profile, Width);
        try
        {
            Control bar = Bar(host);
            Assert.Equal(barHeight, BarRow(host).Height.Value);
            double drawnHeight = RenderedSize(bar, host).Height;

            main.Preferences.SetScopeBarScales(ScalesWith(profile, 200, 100));
            Settle(window);

            Assert.Same(bar, Bar(host));
            Assert.Equal(2 * barHeight, BarRow(host).Height.Value, 3);
            Assert.Equal(2 * drawnHeight, RenderedSize(bar, host).Height, 3);
            Assert.Equal(2 * barHeight, host.ScopeView.TranslatePoint(default, host)!.Value.Y, 3);

            // The other kinds' scales leave this bar as it is.
            main.Preferences.SetScopeBarScales(ScalesWith(profile, 200, 300));
            Settle(window);
            Assert.Equal(2 * barHeight, BarRow(host).Height.Value, 3);

            main.Preferences.SetScopeBarScales(ScalesWith(profile, 100, 300));
            Settle(window);
            Assert.Equal(barHeight, BarRow(host).Height.Value, 3);
            Assert.Equal(drawnHeight, RenderedSize(bar, host).Height, 3);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaTheory]
    [InlineData("stars")]
    [InlineData("eram")]
    [InlineData("mixed")]
    public async Task AtTwoHundredPercent_ATileIsDrawnTwiceItsSize_AndAClickAtItsCentreHitsIt(string profile)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync(profile, Width);
        try
        {
            main.Preferences.SetScopeBarScales(ScalesWith(profile, 200, 100));
            Settle(window);

            Control tile = MidBarTile(host, window, profile);
            Size drawn = RenderedSize(tile, window);
            Assert.Equal(2 * tile.Bounds.Width, drawn.Width, 3);
            Assert.Equal(2 * tile.Bounds.Height, drawn.Height, 3);

            Visual hit = Assert.IsType<Visual>(window.InputHitTest(Centre(tile, window)), exactMatch: false);
            Assert.True((hit == tile) || hit.GetVisualAncestors().Contains(tile), $"the click hit {hit.GetType().Name}, not the tile");
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task AtTwoHundredPercent_ADcbSubmenuOpensScaled()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("stars", Width);
        try
        {
            main.Preferences.SetScopeBarScales(new ScopeBarScales(200, 100, 100));
            Settle(window);
            StarsDcbBar bar = Assert.IsType<StarsDcbBar>(Bar(host));
            int maps = bar.Entries.ToList().FindIndex(e => e.Opens == StarsDcbPage.Maps);

            Press(window, bar.Tiles[maps]);

            Assert.Equal(StarsDcbPage.Maps, bar.Page);
            DcbTile first = bar.Tiles[0];
            Assert.Equal(2 * first.Bounds.Height, RenderedSize(first, host).Height, 3);
            Assert.Equal(2 * first.Bounds.Width, RenderedSize(first, host).Width, 3);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task AtTwoHundredPercent_AnEramExpansionOpensScaled()
    {
        // Twice the ERAM bar tests' wide host, so the bar at 200 % lays out as theirs does.
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("eram", 4800);
        try
        {
            main.Preferences.SetScopeBarScales(new ScopeBarScales(100, 200, 100));
            Settle(window);
            EramMasterToolbar toolbar = Assert.IsType<EramBar>(Bar(host)).Toolbar;

            Press(window, toolbar.Find(EramButtonType.BrightnessMenu)!);

            Assert.Equal(EramButtonType.BrightnessMenu, toolbar.OpenMenu);
            EramToolbarButton item = Assert.IsType<EramToolbarButton>(toolbar.MenuButtons[0], exactMatch: false);
            Assert.True(item.IsEffectivelyVisible);
            Assert.Equal(2 * item.Bounds.Height, RenderedSize(item, host).Height, 3);
            Assert.Equal(2 * item.Bounds.Width, RenderedSize(item, host).Width, 3);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task AtTwoHundredPercent_TheClassicTrayOpensScaled_AndNeverResizesTheScope()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("mixed", Width);
        try
        {
            main.Preferences.SetScopeBarScales(new ScopeBarScales(100, 100, 200));
            Settle(window);
            Rect view = host.ScopeView.Bounds;
            ScopeButtonControl profile = host.GetVisualDescendants().OfType<ScopeButtonControl>().First(b => b.Model.Id == ScopeButtonId.Profile);

            Press(window, profile.Button);

            Border tray = host.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Tray");
            Assert.True(tray.IsEffectivelyVisible);
            Assert.True(tray.Bounds.Height > 0);
            Assert.Equal(2 * tray.Bounds.Height, RenderedSize(tray, host).Height, 3);
            Assert.Equal(view, host.ScopeView.Bounds);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaTheory]
    [InlineData("stars", 45.0)]
    [InlineData("eram", EramMasterLayout.BarHeight)]
    [InlineData("mixed", 45.0)]
    public async Task WhileHidden_TheShowTileScalesLive_AndShowBringsTheBarBackScaled(string profile, double barHeight)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync(profile, Width);
        try
        {
            main.RunScopeCommand(".scope bar hide");
            Settle(window);
            Control tile = Assert.IsType<Control>(host.FindControl<ContentControl>("ShowSlot")!.Content, exactMatch: false);
            Size atFull = RenderedSize(tile, host);

            main.Preferences.SetScopeBarScales(ScalesWith(profile, 200, 100));
            Settle(window);

            Assert.Equal(0, BarRow(host).Height.Value);
            Assert.Equal(2 * atFull.Width, RenderedSize(tile, host).Width, 3);
            Assert.Equal(2 * atFull.Height, RenderedSize(tile, host).Height, 3);
            Assert.Equal(new Point(0, 0), tile.TranslatePoint(default, host)!.Value);

            Press(window, tile);

            Assert.False(scope.IsBarHidden);
            Assert.Equal(2 * barHeight, BarRow(host).Height.Value, 3);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task DetachedFromItsWindow_TheHostIgnoresAScaleChange_AndCatchesUpOnReattach()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("stars", Width);
        try
        {
            double row = BarRow(host).Height.Value;
            window.Content = null;
            Settle(window);

            main.Preferences.SetScopeBarScales(new ScopeBarScales(200, 100, 100));
            Settle(window);

            Assert.Equal(row, BarRow(host).Height.Value);

            window.Content = host;
            Settle(window);

            Assert.Equal(2 * row, BarRow(host).Height.Value, 3);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task ADataContextSetBeforeAttach_AppliesItsScaleOnceAttached()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeTestFixture.OpenScopeAsync();
        main.RunScopeCommand(".scope profile stars");
        main.Preferences.SetScopeBarScales(new ScopeBarScales(200, 100, 100));
        var host = new ScopeHost { DataContext = scope };
        var window = new Window
        {
            Width = Width,
            Height = 800,
            Content = host,
        };
        try
        {
            window.Show();
            Settle(window);
            Assert.Equal(90, BarRow(host).Height.Value, 3);

            main.Preferences.SetScopeBarScales(new ScopeBarScales(150, 100, 100));
            Settle(window);

            Assert.Equal(67.5, BarRow(host).Height.Value, 3);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task AtTwoHundredPercent_AnEramExpansionItemPress_OpensItsOwnSubmenu()
    {
        // The same wide host as the test above, so the expansion's items are all laid out.
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("eram", 4800);
        try
        {
            main.Preferences.SetScopeBarScales(new ScopeBarScales(100, 200, 100));
            Settle(window);
            EramMasterToolbar toolbar = Assert.IsType<EramBar>(Bar(host)).Toolbar;
            Press(window, toolbar.Find(EramButtonType.BrightnessMenu)!);
            Assert.Equal(EramButtonType.MapBrightnessMenu, toolbar.MenuButtons[0].Type);

            Press(window, toolbar.MenuButtons[0]);

            Assert.Equal(EramButtonType.MapBrightnessMenu, toolbar.OpenSubmenu);
            Assert.NotNull(toolbar.SubmenuExpansion);
            // The submenu's two MAP A and MAP B buttons follow the menu's own in the open menus' buttons.
            Assert.Equal([EramButtonType.MapBcg1, EramButtonType.MapBcg2], toolbar.MenuButtons.TakeLast(2).Select(button => button.Type));
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task AtTwoHundredPercent_AMapsPageTilePress_RunsItsCommand()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("stars", Width);
        try
        {
            main.Preferences.SetScopeBarScales(new ScopeBarScales(200, 100, 100));
            Settle(window);
            StarsDcbBar bar = Assert.IsType<StarsDcbBar>(Bar(host));
            OpenMapsPage(window, bar);
            int clear = bar.Entries.ToList().FindIndex(e => e.Label.Split('\n')[0] == "CLR ALL");
            Assert.True(clear >= 0);
            DcbTile tile = bar.Tiles[clear];
            // CLR ALL sits past the scaled bar's viewport, so the bar scrolls to it first, as its own path would.
            host.GetVisualDescendants().OfType<DcbBar>().Single().ScrollIntoView(tile);
            Settle(window);

            Press(window, tile);

            Assert.Equal(".scope map clear", main.StatusText);
            Assert.Equal(StarsDcbPage.Maps, bar.Page);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaFact]
    public async Task AtTwoHundredPercent_AClassicTrayButtonPress_RunsItsCommand()
    {
        // Wide enough that MAPS, after PROFILE and DATABLOCK, is on screen at twice the size.
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("mixed", Width * 1.5);
        try
        {
            main.Preferences.SetScopeBarScales(new ScopeBarScales(100, 100, 200));
            Settle(window);
            ScopeButtonControl maps = host.GetVisualDescendants().OfType<ScopeButtonControl>().First(b => b.Model.Id == ScopeButtonId.Maps);

            Press(window, maps.Button);

            ScopeButtonControl clear = host.GetVisualDescendants().OfType<ScopeButtonControl>().First(b => b.Model.Id == ScopeButtonId.MapClear);
            Assert.True(clear.IsEffectivelyVisible);
            Press(window, clear.Button);

            Assert.Equal(".scope map clear", main.StatusText);
            Assert.Null(scope.OpenMenu);
        }
        finally
        {
            Close(window, scope);
        }
    }

    [AvaloniaTheory]
    [InlineData("stars")]
    [InlineData("mixed")]
    public async Task AtThreeHundredPercent_ANarrowWindow_ScrollsTheBarSideways(string profile)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync(profile, 700);
        try
        {
            main.Preferences.SetScopeBarScales(ScalesWith(profile, 300, 100));
            Settle(window);
            ScrollViewer scroller = SidewaysScroller(host, (profile == "stars") ? "Scroller" : "MainScroll");
            Assert.True(scroller.Extent.Width > scroller.Viewport.Width, $"the bar's {scroller.Extent.Width} fits its {scroller.Viewport.Width}");

            if (profile == "stars")
            {
                Control bar = Bar(host);
                window.MouseWheel(bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window)!.Value, new Vector(0, -1));
                Settle(window);
            }
            else
            {
                Press(window, host.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ScrollRight"));
            }

            Assert.True(scroller.Offset.X > 0, "the bar did not scroll");
        }
        finally
        {
            Close(window, scope);
        }
    }

    /// <summary>
    /// The scales with <paramref name="percent"/> for the bar <paramref name="profile"/> shows and
    /// <paramref name="others"/> for the rest.
    /// </summary>
    private static ScopeBarScales ScalesWith(string profile, int percent, int others) =>
        profile switch
        {
            "stars" => new ScopeBarScales(percent, others, others),
            "eram" => new ScopeBarScales(others, percent, others),
            _ => new ScopeBarScales(others, others, percent),
        };

    /// <summary>A shown tile that takes the pointer, whose centre is in the middle half of the window.</summary>
    private static Control MidBarTile(ScopeHost host, Window window, string profile)
    {
        IEnumerable<Control> tiles = profile switch
        {
            "stars" => Assert.IsType<StarsDcbBar>(Bar(host)).Tiles,
            "eram" => Assert.IsType<EramBar>(Bar(host)).Toolbar.Buttons,
            _ => host.GetVisualDescendants().OfType<ScopeButtonControl>(),
        };
        return tiles.First(t =>
            t.IsHitTestVisible
            && (t.IsEffectivelyVisible)
            && (Centre(t, window).X > window.Bounds.Width / 4)
            && (Centre(t, window).X < window.Bounds.Width * 3 / 4)
        );
    }

    /// <summary>Presses the Main page tile that opens the Maps page.</summary>
    private static void OpenMapsPage(Window window, StarsDcbBar bar)
    {
        int maps = bar.Entries.ToList().FindIndex(e => e.Opens == StarsDcbPage.Maps);
        Assert.True(maps >= 0);
        Press(window, bar.Tiles[maps]);
        Assert.Equal(StarsDcbPage.Maps, bar.Page);
    }

    /// <summary>The scroll viewer named <paramref name="name"/> in the bar, which scrolls the bar sideways.</summary>
    private static ScrollViewer SidewaysScroller(ScopeHost host, string name) =>
        host.GetVisualDescendants().OfType<ScrollViewer>().First(scroller => scroller.Name == name);

    /// <summary>A Scope host in a window <paramref name="width"/> wide, under the profile named <paramref name="profile"/>.</summary>
    private static async Task<(MainViewModel Main, ScopeViewModel Scope, ScopeHost Host, Window Window)> ShowHostAsync(string profile, double width)
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeTestFixture.OpenScopeAsync();
        main.RunScopeCommand($".scope profile {profile}");
        var host = new ScopeHost { DataContext = scope };
        var window = new Window
        {
            Width = width,
            Height = 800,
            Content = host,
        };
        window.Show();
        Settle(window);
        return (main, scope, host, window);
    }

    private static Control Bar(ScopeHost host) => Assert.IsType<Control>(host.FindControl<ContentControl>("BarSlot")!.Content, exactMatch: false);

    private static RowDefinition BarRow(ScopeHost host) => host.FindControl<Grid>("HostGrid")!.RowDefinitions[0];

    /// <summary>The size <paramref name="control"/> is drawn at in <paramref name="relativeTo"/>'s coordinates, its transforms applied.</summary>
    private static Size RenderedSize(Control control, Visual relativeTo)
    {
        Point topLeft = control.TranslatePoint(default, relativeTo)!.Value;
        Point bottomRight = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), relativeTo)!.Value;
        return new Size(bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y);
    }

    private static Point Centre(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Press(Window window, Control control)
    {
        Point at = Centre(control, window);
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Settle(window);
    }

    /// <summary>Lays out the window, then renders until the compositor has processed the laid-out scene.</summary>
    private static void Settle(Window window)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        HitTest.RenderUntilProcessed(window);
    }

    private static void Close(Window window, ScopeViewModel scope)
    {
        window.Close();
        scope.Dispose();
        Dispatcher.UIThread.RunJobs();
    }
}
