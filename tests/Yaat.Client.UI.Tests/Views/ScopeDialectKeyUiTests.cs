using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Radar dialect key through the canvas: with the Radar focused it types what a backtick types (the STARS delta, which is
/// the backtick itself, or the ERAM clear-weather marker), is taken, and leaves the focus on the canvas. At the defaults it is
/// Ctrl+backtick, so a bare backtick still focuses the command input; with the focus key moved off the backtick the bare
/// backtick is the dialect key. Shift+backtick on ERAM still types the overcast marker, and with the focus in the command box
/// the dialect key leaves the entry alone.
/// </summary>
public class ScopeDialectKeyUiTests
{
    private sealed record Scope(MainViewModel Main, ScopeViewModel Vm, ScopeView View, Window Window, TextBox Other);

    // The main view model as the window's DataContext puts the window in the window hot keys' scope, so the focus-input key
    // runs in it as in the main window.
    private static async Task<Scope> ShowScopeAsync(ScopeProfileKind profile, string focusInputKey = "OemTilde")
    {
        WindowHotkeys.EnsureRegistered();
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        main.Preferences.SetFocusInputKey(focusInputKey);
        main.Preferences.SetDialectKey("");
        scope.ProfileKind = profile;
        scope.CenterLat = 37.7;
        scope.CenterLon = -122.2;
        var view = new ScopeView { DataContext = scope };
        var other = new TextBox();
        var panel = new DockPanel();
        DockPanel.SetDock(other, Dock.Top);
        panel.Children.Add(other);
        panel.Children.Add(view);
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = panel,
            DataContext = main,
        };
        window.Closed += (_, _) =>
        {
            scope.Dispose();
            main.Preferences.SetFocusInputKey("OemTilde");
        };
        window.Show();
        Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return new Scope(main, scope, view, window, other);
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void FocusCanvas(Scope s)
    {
        Point? inWindow = s.View.Canvas.TranslatePoint(new Point(4, s.View.Canvas.Bounds.Height - 4), s.Window);
        Assert.NotNull(inWindow);
        s.Window.MouseDown(inWindow.Value, MouseButton.Left);
        s.Window.MouseUp(inWindow.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(s.View.Canvas.IsFocused);
    }

    private static List<bool> WatchHandled(ScopeView view)
    {
        var handled = new List<bool>();
        view.AddHandler(InputElement.KeyDownEvent, (_, e) => handled.Add(e.Handled), RoutingStrategies.Bubble, handledEventsToo: true);
        return handled;
    }

    private static Func<bool> WatchFocusRequests(MainViewModel main)
    {
        bool raised = false;
        main.RequestCommandInputFocus += () => raised = true;
        return () => raised;
    }

    [AvaloniaFact]
    public async Task OnStars_CtrlBacktick_TypesTheBacktick_AndKeepsTheFocusOnTheCanvas()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(s);
            List<bool> handled = WatchHandled(s.View);
            Func<bool> focusRequested = WatchFocusRequests(s.Main);

            s.Window.DispatchKey(Key.OemTilde, RawInputModifiers.Control);

            Assert.Equal([true], handled);
            Assert.Equal("`", s.Vm.EntryText);
            Assert.True(s.View.Canvas.IsFocused);
            Assert.False(focusRequested());
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnEram_CtrlBacktick_TypesTheClearWeatherMarker()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(s);
            List<bool> handled = WatchHandled(s.View);

            s.Window.DispatchKey(Key.OemTilde, RawInputModifiers.Control);

            Assert.Equal([true], handled);
            Assert.Equal(ScopeEramKeys.ClearWeather.ToString(), ScopeEramKeys.MapTyped(s.Vm.EntryText));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnEram_ShiftBacktick_StillTypesTheOvercastMarker()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(s);
            List<bool> handled = WatchHandled(s.View);

            s.Window.DispatchKey(Key.OemTilde, RawInputModifiers.Shift);
            s.Window.KeyTextInput("~");
            Settle(s.Window);

            Assert.Equal([false], handled);
            Assert.Equal(ScopeEramKeys.OvercastWeather.ToString(), ScopeEramKeys.MapTyped(s.Vm.EntryText));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AtTheDefaults_ABareBacktick_StillFocusesTheCommandInput()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(s);
            Func<bool> focusRequested = WatchFocusRequests(s.Main);

            s.Window.DispatchKey(Key.OemTilde);

            Assert.True(focusRequested());
            Assert.Equal("", s.Vm.EntryText);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WithTheFocusKeyMovedOffTheBacktick_ABareBacktickOnStars_TypesTheBacktick()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Stars, focusInputKey: "Ctrl+K");
        try
        {
            FocusCanvas(s);
            List<bool> handled = WatchHandled(s.View);
            Func<bool> focusRequested = WatchFocusRequests(s.Main);

            s.Window.DispatchKey(Key.OemTilde);

            Assert.Equal([true], handled);
            Assert.Equal("`", s.Vm.EntryText);
            Assert.False(focusRequested());
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WithTheFocusInTheCommandBox_CtrlBacktick_LeavesTheEntry()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(s);
            Assert.True(s.Other.Focus());
            Dispatcher.UIThread.RunJobs();

            s.Window.DispatchKey(Key.OemTilde, RawInputModifiers.Control);

            Assert.Equal("", s.Vm.EntryText);
        }
        finally
        {
            s.Window.Close();
        }
    }
}
