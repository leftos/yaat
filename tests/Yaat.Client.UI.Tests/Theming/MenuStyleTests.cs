using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Theming;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>The global menu styles in <c>Theming/Menus.axaml</c> and the type-ramp resources <c>ApplyInterfaceFontSize</c> sets.</summary>
public class MenuStyleTests
{
    private static double Res(string key) => (double)Application.Current!.Resources[key]!;

    private static (Window Window, ContextMenu Menu, MenuItem Item, MenuItem Sub) Open(bool radar)
    {
        var sub = new MenuItem { Header = "Nested" };
        var item = new MenuItem { Header = "Item", ItemsSource = new[] { sub } };
        var menu = new ContextMenu { ItemsSource = new[] { item } };
        if (radar)
        {
            menu.Classes.Add(ThemeKeys.RadarMenuClass);
        }
        var host = new Button { Content = "x", ContextMenu = menu };
        var window = new Window { Content = host };
        window.Show();
        menu.Open(host);
        Dispatcher.UIThread.RunJobs();
        item.Open();
        Dispatcher.UIThread.RunJobs();
        return (window, menu, item, sub);
    }

    private static readonly Color? DarkSurface = Color.Parse("#252629");

    private static Color? ColorOf(IBrush? brush) => (brush as ISolidColorBrush)?.Color;

    private static IBrush? SubmenuPopupBackground(MenuItem item) =>
        item.GetVisualDescendants().OfType<Popup>().Single().Child is Border border ? border.Background : null;

    private static void CloseAll(Window window, ContextMenu menu, MenuItem item)
    {
        item.Close();
        menu.Close();
        Dispatcher.UIThread.RunJobs();
        window.Close();
    }

    [AvaloniaFact]
    public void ThemedMenuItem_FollowsInterfaceFontSize()
    {
        App.ApplyInterfaceFontSize(16);
        (Window window, ContextMenu menu, MenuItem item, MenuItem sub) = Open(radar: false);
        try
        {
            Assert.Equal(16, item.FontSize);
            Assert.Equal(35, item.MinHeight);
            Assert.Equal(16, sub.FontSize);
            Assert.Equal(35, sub.MinHeight);
            Assert.Equal(new Thickness(8, 0), item.Padding);
            Assert.Equal(new Thickness(4, 0), item.Margin);
            Assert.Equal(new CornerRadius(8), menu.CornerRadius);
            Assert.Equal(DarkSurface, ColorOf(menu.Background));
            Assert.Equal(DarkSurface, ColorOf(SubmenuPopupBackground(item)));
        }
        finally
        {
            App.ApplyInterfaceFontSize(12);
            CloseAll(window, menu, item);
        }
    }

    [AvaloniaFact]
    public void RadarMenu_IgnoresThemedStyle()
    {
        App.ApplyInterfaceFontSize(16);
        (Window window, ContextMenu menu, MenuItem item, MenuItem sub) = Open(radar: true);
        try
        {
            Assert.NotEqual(16, item.FontSize);
            Assert.NotEqual(35, item.MinHeight);
            Assert.NotEqual(new Thickness(4, 0), item.Margin);
            Assert.NotEqual(16, sub.FontSize);
            Assert.NotEqual(35, sub.MinHeight);
            Assert.NotEqual(new Thickness(4, 0), sub.Margin);
            Assert.NotEqual(new CornerRadius(8), menu.CornerRadius);
            Assert.NotEqual(DarkSurface, ColorOf(menu.Background));
            Assert.NotEqual(DarkSurface, ColorOf(SubmenuPopupBackground(item)));
        }
        finally
        {
            App.ApplyInterfaceFontSize(12);
            CloseAll(window, menu, item);
        }
    }

    [AvaloniaTheory]
    [InlineData(8, 8, 8, 10, 17)]
    [InlineData(12, 12, 11, 14, 26)]
    [InlineData(24, 24, 23, 26, 52)]
    public void TypeRamp_AtExtremes(int size, double body, double small, double header, double row)
    {
        try
        {
            App.ApplyInterfaceFontSize(size);
            Assert.Equal(body, Res("UiFontSize"));
            Assert.Equal(small, Res("UiFontSizeSmall"));
            Assert.Equal(small, Res("UiFontSizeSubtle"));
            Assert.Equal(header, Res("UiFontSizeMenuHeader"));
            Assert.Equal(row, Res("UiMenuRowHeight"));
        }
        finally
        {
            App.ApplyInterfaceFontSize(12);
        }
    }

    private static Color? HoverColorOf(bool radar, string pseudoClass)
    {
        var item = new MenuItem { Header = "Item" };
        var menu = new ContextMenu { ItemsSource = new[] { item } };
        if (radar)
        {
            menu.Classes.Add(ThemeKeys.RadarMenuClass);
        }
        var host = new Button { Content = "x", ContextMenu = menu };
        var window = new Window { Content = host };
        try
        {
            window.Show();
            menu.Open(host);
            Dispatcher.UIThread.RunJobs();
            ((IPseudoClasses)item.Classes).Set(pseudoClass, true);
            Dispatcher.UIThread.RunJobs();
            Border part = item.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_LayoutRoot");
            return ColorOf(part.Background);
        }
        finally
        {
            menu.Close();
            Dispatcher.UIThread.RunJobs();
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(":pointerover")]
    [InlineData(":selected")]
    public void ThemedMenuItem_HoverAndSelectedUseHoverBrush(string pseudoClass) =>
        Assert.Equal(Color.Parse("#2F4A6E"), HoverColorOf(radar: false, pseudoClass));

    [AvaloniaTheory]
    [InlineData(":pointerover")]
    [InlineData(":selected")]
    public void RadarMenuItem_HoverDoesNotUseHoverBrush(string pseudoClass) =>
        Assert.NotEqual(Color.Parse("#2F4A6E"), HoverColorOf(radar: true, pseudoClass));
}
