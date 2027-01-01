using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Theming;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.UI.Tests.Views;
using Yaat.Client.UI.Tests.Views.Crc;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Authoring;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.EuroScopeFlyouts;
using Yaat.Client.Views.Scope.FieldMenus.Crc;
using Yaat.Client.Views.Scope.Prefs;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>
/// The radar scope, the ground view, the map canvases and the radar menus are single-theme: they stay dark whatever the app
/// theme, while a host window and a <see cref="ThemePin.FollowApp"/> element follow it.
/// </summary>
public class ThemePinTests
{
    [AvaloniaFact]
    public async Task ScopeAndGround_StayDarkInLightApp()
    {
        MainViewModel main = await MainAsync();
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        var scopeView = new ScopeView { DataContext = scope };
        var scopeHost = new ScopeHost { DataContext = scope };
        var groundView = new GroundView { DataContext = main.Ground };
        var panel = new Grid { Children = { scopeView, scopeHost, groundView } };
        var window = new Window { Content = panel };
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, scopeView.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, scopeView.Canvas.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, scopeHost.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, groundView.ActualThemeVariant);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
            scope.Dispose();
        }
    }

    /// <summary>
    /// A radar pin merges the radar shades: in a light app a pinned menu's item resolves the pre-theming literals (the greyed
    /// altitude, the toggle fill), its menu code line keeps the app's Dark subtle text, and an element under it that follows the
    /// app still reaches the light palette.
    /// </summary>
    [AvaloniaFact]
    public void RadarMenu_MergesTheRadarShades_AndLeavesMenuTextAndFollowAppAlone()
    {
        var host = new Window { Width = 400, Height = 300 };
        var code = new TextBlock { Text = "RWY" };
        code.Classes.Add("menu-code");
        var follower = new Border();
        ThemePin.FollowApp(follower);
        var menu = new ContextMenu
        {
            Items =
            {
                new MenuItem { Header = code },
                new MenuItem { Header = follower },
            },
        };
        ThemePin.RadarMenu(menu);
        ThemePin.RadarMenu(menu);
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            host.Show();
            menu.Open(host);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(menu.Resources.MergedDictionaries);
            Assert.Equal(Color.Parse("#7D838B"), Resolve(code, ThemeKeys.AltitudeGreyed));
            Assert.Equal(Color.Parse("#23272C"), Resolve(code, ThemeKeys.ChipFill));
            Assert.Equal(PaletteColor.Of(ThemeKeys.TextSubtle, ThemeVariant.Dark), PaletteColor.Of(code.Foreground));
            Assert.Equal(ThemeVariant.Light, follower.ActualThemeVariant);
            Assert.Equal(PaletteColor.Of(ThemeKeys.ChipFill, ThemeVariant.Light), Resolve(follower, ThemeKeys.ChipFill));
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            menu.Close();
            host.Close();
        }
    }

    private static Color Resolve(Control from, string key)
    {
        Assert.True(from.TryFindResource(key, from.ActualThemeVariant, out object? value), key + " does not resolve");
        return Assert.IsType<ISolidColorBrush>(value, exactMatch: false).Color;
    }

    [AvaloniaFact]
    public void CrcFdbMenu_StaysDarkInLightApp()
    {
        var menu = new CrcSpeedMenu("UAL123", new CrcSpeedValues("280", null, 350), CrcMenuMode.Pilot, false);
        Window window = CrcMenuHarness.Show(menu);
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Dark, menu.ActualThemeVariant);
            Assert.Contains(ThemeKeys.RadarMenuClass, menu.Classes);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EuroScopeFlyout_OpenedInLightApp_StaysDark()
    {
        var host = new Window { Width = 400, Height = 300 };
        ContextMenu menu = EuroScopeAltitudeFlyout.Build(new AircraftModel { Callsign = "UAL238" }, new RecordingMenuHost(""));
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            host.Show();
            Dispatcher.UIThread.RunJobs();
            menu.Open(host);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Light, host.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, menu.ActualThemeVariant);
            Assert.Contains(ThemeKeys.RadarMenuClass, menu.Classes);
            Control first = menu.GetVisualDescendants().OfType<MenuItem>().First();
            Assert.Equal(ThemeVariant.Dark, first.ActualThemeVariant);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            menu.Close();
            host.Close();
        }
    }

    [AvaloniaFact]
    public void EuroScopePopup_OpenedInLightApp_ContentStaysDark()
    {
        var host = new Window { Width = 400, Height = 300 };
        var anchor = new Border();
        host.Content = anchor;
        Popup popup = EuroScopeHandoffFlyout.Build(anchor, new AircraftModel { Callsign = "UAL238" }, new RecordingMenuHost(""));
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            host.Show();
            Dispatcher.UIThread.RunJobs();
            popup.IsOpen = true;
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(ThemeKeys.RadarMenuClass, popup.Classes);
            Assert.Equal(ThemeVariant.Dark, popup.Child!.ActualThemeVariant);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            popup.IsOpen = false;
            host.Close();
        }
    }

    [AvaloniaFact]
    public void GroundNodeMenu_OpenedInLightApp_StaysDark()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var view = new GroundView { DataContext = main.Ground };
        var window = new Window { DataContext = main, Content = view };
        try
        {
            main.Ground.SetLayoutForTesting(
                new GroundLayoutDto(
                    "SFO",
                    [new GroundNodeDto(1, 37.62, -122.39, "Taxiway", null, null, null, null)],
                    [],
                    null,
                    null,
                    null,
                    IsRunwaysOnly: false
                )
            );
            App.ApplyTheme(AppThemeMode.Light);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ContextMenu menu = Assert.IsType<ContextMenu>(view.BuildNodeContextMenu(1, new Point(10, 10)));
            menu.Open(view);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, menu.ActualThemeVariant);
            Assert.Contains(ThemeKeys.RadarMenuClass, menu.Classes);
            menu.Close();
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void GroundNodeMenu_WithAircraftSelected_IsNotPinned()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var view = new GroundView { DataContext = main.Ground };
        var window = new Window { DataContext = main, Content = view };
        try
        {
            main.Ground.SetLayoutForTesting(
                new GroundLayoutDto(
                    "SFO",
                    [new GroundNodeDto(1, 37.62, -122.39, "Taxiway", null, null, null, null)],
                    [],
                    null,
                    null,
                    null,
                    IsRunwaysOnly: false
                )
            );
            var ac = new AircraftModel { Callsign = "UAL238", IsOnGround = true };
            main.Aircraft.Add(ac);
            main.Ground.SelectedAircraft = ac;
            App.ApplyTheme(AppThemeMode.Light);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ContextMenu menu = Assert.IsType<ContextMenu>(view.BuildNodeContextMenu(1, new Point(10, 10)));
            menu.Open(view);
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(menu.Items.OfType<MenuItem>(), i => MenuItemText.Of(i)?.Contains("UAL238") == true);
            Assert.DoesNotContain(ThemeKeys.RadarMenuClass, menu.Classes);
            // The aircraft menu follows the app (light here), not the dark ground view it opened from.
            Assert.Equal(ThemeVariant.Light, menu.ActualThemeVariant);
            menu.Close();
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void RundownTextPrompt_OpenedInLightApp_ContentStaysDark()
    {
        var anchor = new Border();
        var window = new Window
        {
            Width = 400,
            Height = 300,
            Content = anchor,
        };
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            _ = RundownTextPrompt.AskAsync(anchor, new Point(10, 10), "Message", "hello");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            TextBox box = Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            Assert.Equal(ThemeVariant.Dark, box.ActualThemeVariant);
            FlyoutPresenter presenter = Assert.IsType<FlyoutPresenter>(box.GetVisualAncestors().OfType<FlyoutPresenter>().First());
            Assert.Equal(ThemeVariant.Dark, presenter.ActualThemeVariant);
            Assert.Contains(ThemeKeys.RadarMenuClass, presenter.Classes);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void WaypointConditionPopup_OpenedInLightApp_StaysDark()
    {
        var anchor = new Border();
        var window = new Window
        {
            Width = 400,
            Height = 300,
            Content = anchor,
        };
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var popup = new ScopeWaypointConditionPopup("ABC", "100", null, (_, _) => { });
            Assert.True(popup.Open(anchor, new Point(10, 10)));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Dark, popup.AltitudeBox.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, popup.CommandsBox.ActualThemeVariant);
            popup.Close();
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AuthoringCanvas_StaysDark_HostWindowFollows()
    {
        var canvas = new AirportEditorCanvas();
        var window = new Window { Content = canvas };
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, canvas.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, new RouteComposerCanvas().ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, new ParkingPickerCanvas().ActualThemeVariant);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FollowApp_TracksTheApp_AndStopsAfterDetach()
    {
        var panel = new Border();
        ThemePin.Dark(panel);
        var inner = new Border();
        panel.Child = inner;
        ThemePin.FollowApp(inner);
        var window = new Window { Content = panel };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ThemeVariant.Dark, panel.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, inner.ActualThemeVariant);

            App.ApplyTheme(AppThemeMode.Light);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ThemeVariant.Dark, panel.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Light, inner.ActualThemeVariant);

            panel.Child = null;
            App.ApplyTheme(AppThemeMode.Dark);
            Dispatcher.UIThread.RunJobs();
            // Detached: the element no longer follows, so it keeps the last variant it was given.
            Assert.Equal(ThemeVariant.Light, inner.ActualThemeVariant);

            panel.Child = inner;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ThemeVariant.Dark, inner.ActualThemeVariant);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }
}
