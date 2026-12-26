using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Automation;
using Yaat.Client.Automation.Tools;
using Yaat.Client.ContextMenus;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client;

public class App : Application
{
    public static string? AutoConnectTarget { get; set; }
    public static string? AutoLoadScenarioId { get; set; }

    /// <summary>
    /// Whether <see cref="Views.MainWindow"/> installs the process-wide SharpHook keyboard hook for
    /// PTT. Only the desktop entry point (<c>Program.Main</c>) turns this on: headless UI test hosts
    /// must never install an OS-wide native hook, and on a display-less Linux runner libuiohook's
    /// X11 teardown kills the test host with exit code 1 after every test has passed.
    /// </summary>
    public static bool GlobalKeyHookEnabled { get; set; }

    /// <summary>
    /// Whether <see cref="Views.MainWindow"/> constructs the Discord rich-presence service. Only the
    /// desktop entry point (<c>Program.Main</c>) turns this on: a headless test host must not open an
    /// IPC connection to the developer's own Discord client and publish a status from a test run.
    /// Separate from the user's <c>DiscordRichPresenceEnabled</c> preference, which decides whether
    /// the constructed service is given anything to show.
    /// </summary>
    public static bool DiscordRichPresenceAvailable { get; set; }

    private static UiThreadWatchdog? _uiWatchdog;

    public override void Initialize()
    {
        OpenWindows.Register();
        AvaloniaXamlLoader.Load(this);
        PopupTopmost.Register();

        // Fluent caps every menu at FlyoutThemeMaxWidth (456), narrower than the route rows and the designed flyouts lay
        // themselves out against, so the cap is theirs.
        Resources["FlyoutThemeMaxWidth"] = MenuCommandRow.RowMaxWidth;
    }

    /// <summary>
    /// Pushes the user's Interface font size into the application-level dynamic
    /// resources the global control styles bind to. Updates propagate live to every
    /// window plus the embedded Strips/TDLS panels (one shared Application). The
    /// subtle-text size tracks one point below the base, floored at 8.
    /// </summary>
    public static void ApplyInterfaceFontSize(int size)
    {
        if (Current is null)
        {
            return;
        }

        int clamped = Math.Clamp(size, 8, 24);
        Current.Resources["UiFontSize"] = (double)clamped;
        Current.Resources["UiFontSizeSubtle"] = (double)Math.Max(8, clamped - 1);
        Current.Resources["UiFontSizeHeader"] = (double)(clamped + 1);
        Current.Resources["UiFontSizeSmall"] = (double)Math.Max(8, clamped - 1);
        Current.Resources["UiFontSizeMenuHeader"] = (double)(clamped + 2);
        Current.Resources["UiMenuRowHeight"] = Math.Round(22.0 * clamped / 12, MidpointRounding.AwayFromZero);
    }

    /// <summary>Applies the interface theme app-wide; <see cref="AppThemeMode.System"/> follows the OS.</summary>
    public static void ApplyTheme(AppThemeMode mode)
    {
        if (Current is null)
        {
            return;
        }

        Current.RequestedThemeVariant = mode switch
        {
            AppThemeMode.Light => ThemeVariant.Light,
            AppThemeMode.System => ThemeVariant.Default,
            _ => ThemeVariant.Dark,
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Register app-wide window hotkeys (focus command input, the pop-out and panel keys) so they work from any
        // YAAT window, not just MainWindow. Idempotent; sits outside the desktop-lifetime block so it
        // also runs under the headless test host.
        Yaat.Client.Views.WindowHotkeys.EnsureRegistered();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // A single unhandled exception on the UI dispatcher otherwise tears down the whole
            // client (GitHub #237). Log it and keep the message loop alive so a transient fault
            // degrades gracefully instead of crashing. Wired only for the real desktop app — the
            // headless test host never enters this block, so tests still observe UI-thread faults.
            ILogger dispatcherLog = AppLog.CreateLogger("Dispatcher");
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                dispatcherLog.UnhandledUIThreadExceptionRecovered(e.Exception);
                e.Handled = true;
            };

            // Watchdog for UI-thread freezes: a background thread that logs a warning with a
            // runtime/memory snapshot whenever the dispatcher stalls for more than a couple of
            // seconds, then logs the total duration on recovery. A freeze otherwise leaves no trace
            // in the log because the sim and SignalR keep running on their own threads.
            _uiWatchdog = new UiThreadWatchdog();
            _uiWatchdog.Start();

            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow();

            // Automation mode (YAAT_AUTOMATION=1): the in-process pipe an agent drives the client through. Windows only,
            // like the client-driver MCP and the overlay popups Program turns on there (list_windows lists no popup windows).
            AutomationHost? automationHost = AutomationHostFactory.StartIfEnabled(
                OperatingSystem.IsWindows() && AutomationMode.IsEnabled,
                AutomationHostFactory.PipeName(Environment.ProcessId),
                AutomationHostFactory.DiscoveryDirectory,
                () => desktop.Windows,
                () => (desktop.MainWindow?.DataContext is MainViewModel viewModel) ? new MainViewModelAutomationState(viewModel) : null,
                () =>
                    (desktop.MainWindow?.DataContext is MainViewModel viewModel)
                        ? new AutomationTools(viewModel, new MainViewModelAutomationState(viewModel))
                        : null
            );
            if (automationHost is not null)
            {
                desktop.Exit += (_, _) => automationHost.Dispose();
            }

            // Graceful Ctrl+C: when the launch script is configured to send a real CTRL_C
            // signal (rather than TerminateProcess via Stop-Process -Force), flush any
            // in-memory window geometry and signal app shutdown before letting the runtime
            // tear down. Stop-Process -Force in start.ps1 bypasses this entirely — that path
            // is covered by the throttled save in WindowGeometryHelper.
            System.Console.CancelKeyPress += (_, args) =>
            {
                AppLifetime.MarkShuttingDown();
                _uiWatchdog?.Dispose();
                automationHost?.Dispose();
                Yaat.Client.Views.WindowGeometryHelper.FlushAllSavedGeometries();
                args.Cancel = false;
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}

internal static partial class ClientAppLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled UI-thread exception (recovered)")]
    internal static partial void UnhandledUIThreadExceptionRecovered(this ILogger logger, Exception ex);
}
