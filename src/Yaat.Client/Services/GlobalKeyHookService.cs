using Avalonia.Input;
using Microsoft.Extensions.Logging;
using SharpHook;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>
/// Process-wide keyboard hook backed by SharpHook / libuiohook. Converts the raw SharpHook
/// events into Avalonia <see cref="Key"/> + <see cref="KeyModifiers"/> so consumers don't need
/// to know about SharpHook's native key code vocabulary. Runs in passthrough mode: the hook
/// observes events but never suppresses them, so the focused application still sees the key.
///
/// The primary consumer is PTT — <see cref="MainWindow"/> subscribes to <see cref="KeyDown"/>
/// / <see cref="KeyUp"/> so holding the configured PTT key works even when another application
/// has focus (CRC, a browser, a PDF viewer, etc.). The in-window <c>OnKeyDown</c>/<c>OnKeyUp</c>
/// handlers remain as a backup path for platforms where libuiohook fails to load.
/// </summary>
public sealed class GlobalKeyHookService : IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<GlobalKeyHookService>();

    private readonly IGlobalHook _hook;
    private Task? _hookTask;
    private bool _disposed;

    // Modifier state tracked manually — SharpHook's event data doesn't carry an aggregated
    // modifier bitmask, so we watch for left/right Ctrl/Shift/Alt press/release events and
    // maintain the current state to synthesize an Avalonia KeyModifiers value on each event.
    private bool _leftCtrl;
    private bool _rightCtrl;
    private bool _leftShift;
    private bool _rightShift;
    private bool _leftAlt;
    private bool _rightAlt;

    /// <summary>Raised on every keyboard press system-wide, on a background thread.</summary>
    public event Action<Key, KeyModifiers>? KeyDown;

    /// <summary>Raised on every keyboard release system-wide, on a background thread.</summary>
    public event Action<Key, KeyModifiers>? KeyUp;

    /// <summary>
    /// Whether the native libuiohook hook is actually running. This is <c>false</c> until
    /// libuiohook fires <c>HookEnabled</c>, even if <see cref="Start"/> returned successfully —
    /// <c>RunAsync</c> only guarantees the thread launched, not that the native hook installed.
    /// </summary>
    public bool IsRunning => _hook.IsRunning;

    /// <remarks>
    /// The hook thread is marked background so it never keeps the process alive on its own: shutdown
    /// disposes the hook explicitly, and anything that outlives that (a wedged native teardown, a test
    /// host that never closes the window) must not block process exit.
    /// </remarks>
    public GlobalKeyHookService()
        : this(new SimpleGlobalHook(runAsyncOnBackgroundThread: true)) { }

    /// <summary>Test seam: lets tests substitute a fake hook (e.g. one whose native teardown hangs).</summary>
    internal GlobalKeyHookService(IGlobalHook hook)
    {
        _hook = hook;
        _hook.KeyPressed += OnKeyPressed;
        _hook.KeyReleased += OnKeyReleased;
        _hook.HookEnabled += OnHookEnabled;
        _hook.HookDisabled += OnHookDisabled;
    }

    /// <summary>
    /// Starts the hook on a background thread. Safe to call once; subsequent calls are no-ops.
    /// Failures (missing native lib, permission denial) are logged and swallowed — the service
    /// degrades to a no-op so the in-window capture path still works. Note that a successful
    /// return only means the background thread launched; the authoritative "hook is installed"
    /// signal is <c>HookEnabled</c>, logged separately in <see cref="OnHookEnabled"/>.
    /// </summary>
    public void Start()
    {
        if (_hookTask is not null)
        {
            return;
        }

        try
        {
            _hookTask = _hook.RunAsync();
            Log.GlobalKeyboardHookThreadLaunchedAwaiting();

            // RunAsync only throws synchronously if the thread fails to start. If libuiohook
            // fails to install the native hook on the spawned thread, the exception lands on
            // the returned Task — observe it here so silent failures surface in the log.
            _ = _hookTask.ContinueWith(
                t => Log.GlobalKeyboardHookTaskFaulted(t.Exception?.Flatten()),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
        }
        catch (Exception ex)
        {
            Log.FailedToStartGlobalKeyboardHook(ex);
        }
    }

    private void OnHookEnabled(object? sender, HookEventArgs e) => Log.GlobalKeyboardHookEnabledLibuiohookIs();

    private void OnHookDisabled(object? sender, HookEventArgs e) => Log.GlobalKeyboardHookDisabled();

    private void OnKeyPressed(object? sender, KeyboardHookEventArgs e)
    {
        // Use the rawCode-aware overload so libuiohook's Windows-side modifier mislabeling
        // (both Ctrls reported as VcLeftControl, etc.) gets corrected before we track state
        // or dispatch the event.
        Key avaloniaKey = SharpHookKeyMap.ToAvaloniaKey(e.Data.KeyCode, e.Data.RawCode);
        UpdateModifierState(avaloniaKey, pressed: true);
        if (avaloniaKey == Key.None)
        {
            return;
        }

        KeyDown?.Invoke(avaloniaKey, CurrentModifiers());
    }

    private void OnKeyReleased(object? sender, KeyboardHookEventArgs e)
    {
        Key avaloniaKey = SharpHookKeyMap.ToAvaloniaKey(e.Data.KeyCode, e.Data.RawCode);

        // Compute modifiers BEFORE updating state, so a Ctrl-release event still reports
        // modifiers as they were at the moment of release — important if a consumer wants to
        // match "Ctrl+F12" on the release of F12 but Ctrl was already let go first.
        KeyModifiers modifiers = CurrentModifiers();
        UpdateModifierState(avaloniaKey, pressed: false);

        if (avaloniaKey == Key.None)
        {
            return;
        }

        KeyUp?.Invoke(avaloniaKey, modifiers);
    }

    private void UpdateModifierState(Key key, bool pressed)
    {
        // Driven by the post-raw-code-correction Avalonia Key so Left/Right tracking stays
        // accurate on Windows despite libuiohook's KeyCode mislabeling.
        switch (key)
        {
            case Key.LeftCtrl:
                _leftCtrl = pressed;
                break;
            case Key.RightCtrl:
                _rightCtrl = pressed;
                break;
            case Key.LeftShift:
                _leftShift = pressed;
                break;
            case Key.RightShift:
                _rightShift = pressed;
                break;
            case Key.LeftAlt:
                _leftAlt = pressed;
                break;
            case Key.RightAlt:
                _rightAlt = pressed;
                break;
            default:
                break;
        }
    }

    private KeyModifiers CurrentModifiers()
    {
        KeyModifiers mods = KeyModifiers.None;
        if (_leftCtrl || _rightCtrl)
        {
            mods |= KeyModifiers.Control;
        }

        if (_leftShift || _rightShift)
        {
            mods |= KeyModifiers.Shift;
        }

        if (_leftAlt || _rightAlt)
        {
            mods |= KeyModifiers.Alt;
        }

        return mods;
    }

    /// <summary>
    /// How long <see cref="Dispose"/> waits for the native hook teardown before abandoning it.
    /// Normal teardown completes in milliseconds; the bound exists because a wedged teardown must
    /// not block the caller (it froze the UI thread mid-shutdown in GitHub #347).
    /// </summary>
    private static readonly TimeSpan TeardownTimeout = TimeSpan.FromSeconds(2);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _hook.KeyPressed -= OnKeyPressed;
        _hook.KeyReleased -= OnKeyReleased;
        _hook.HookEnabled -= OnHookEnabled;
        _hook.HookDisabled -= OnHookDisabled;

        // SharpHook's Dispose is a blocking P/Invoke into libuiohook's hook_stop() with no
        // timeout, and this Dispose runs on the UI thread during MainWindow.OnClosing. Run the
        // native teardown on its own background thread with a bounded wait: if hook_stop() wedges,
        // shutdown proceeds and process exit reaps the abandoned background threads.
        var teardown = new Thread(() =>
        {
            try
            {
                _hook.Dispose();
            }
            catch (Exception ex)
            {
                Log.ErrorDisposingGlobalKeyboardHook(ex);
            }
        })
        {
            IsBackground = true,
            Name = "GlobalKeyHookTeardown",
        };
        teardown.Start();

        if (!teardown.Join(TeardownTimeout))
        {
            Log.GlobalKeyboardHookTeardownDidNot(TeardownTimeout.TotalSeconds);
        }
    }
}

internal static partial class GlobalKeyHookServiceLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Global keyboard hook thread launched (awaiting HookEnabled)")]
    internal static partial void GlobalKeyboardHookThreadLaunchedAwaiting(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Global keyboard hook task faulted")]
    internal static partial void GlobalKeyboardHookTaskFaulted(this ILogger logger, Exception? ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to start global keyboard hook; falling back to in-window PTT capture")]
    internal static partial void FailedToStartGlobalKeyboardHook(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Global keyboard hook enabled (libuiohook is receiving events system-wide)")]
    internal static partial void GlobalKeyboardHookEnabledLibuiohookIs(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Global keyboard hook disabled")]
    internal static partial void GlobalKeyboardHookDisabled(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Error disposing global keyboard hook")]
    internal static partial void ErrorDisposingGlobalKeyboardHook(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Global keyboard hook teardown did not finish within {TimeoutSec}s; abandoning it so shutdown can continue"
    )]
    internal static partial void GlobalKeyboardHookTeardownDidNot(this ILogger logger, double timeoutSec);
}
