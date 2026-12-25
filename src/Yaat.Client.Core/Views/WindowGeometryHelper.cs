using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.Views;

/// <summary>
/// Saves and restores window position, size, and maximized
/// state via <see cref="UserPreferences"/>.
/// </summary>
public sealed class WindowGeometryHelper
{
    private static readonly ILogger Log = AppLog.CreateLogger("WindowGeometry");

    private const string TopmostTitlePrefix = "📌 ";

    // Process-wide registry of live helpers. Lets external callers (e.g. the
    // Velopack update flow) flush every tracked window's geometry before a
    // process restart that bypasses the Avalonia window-closing pipeline.
    private static readonly Lock RegistryLock = new();
    private static readonly List<WindowGeometryHelper> ActiveHelpers = [];

    private readonly Window _window;
    private readonly UserPreferences _preferences;
    private readonly string _windowName;
    private readonly double _defaultWidth;
    private readonly double _defaultHeight;
    private readonly WindowSystemMenuHelper _systemMenuHelper;
    private readonly WindowNativeMenuHelper _nativeMenuHelper;

    private NormalWindowGeometry _lastNormalGeometry;
    private NormalWindowGeometry? _previousNormalGeometry;

    // Bumped only by the synchronous stores (StoreNormalGeometry), so a posted change-handler update can tell that a
    // profile apply or restore has superseded the frame it captured; posted updates never bump it, so updates posted
    // in the same turn do not cancel each other.
    private int _normalGeometryVersion;

    private SavedWindowGeometry? _startupGeometry;
    private DateTime _openedAtUtc = DateTime.MaxValue;
    private bool _wasMaximizedBeforeMinimize;
    private string _baseTitle = string.Empty;
    private bool _applyingTitle;
    private bool _isRegistered;

    // The pin the saved geometry or the user asked for; equals Window.Topmost except in automation
    // mode, where Topmost is never applied but the preference must still round-trip unchanged.
    private bool _requestedTopmost;

    // The maximized state the last applied geometry asked for, which automation mode does not apply.
    private bool _requestedMaximized;

    // Set once the window has lost its platform surface. Avalonia's Window.Position getter falls
    // back to PixelPoint.Origin when there is no surface left to ask, while Width/Height keep the
    // values they had — so a capture past this point yields (0,0) at the right size and silently
    // overwrites a good saved position with the screen's top-left corner (#408).
    private bool _isClosed;

    // True between the startup restore and the post-open verify. The geometry the restore applied
    // is authoritative for that span: the debounced auto-save is armed before the window is shown
    // and runs at the dispatcher's Normal priority, ahead of the Background-priority verify, so
    // without this a startup drift can be persisted before anything gets the chance to correct it.
    private bool _startupVerifyPending;

    // Debounced auto-save so position/size/state changes are persisted while the window is
    // still alive, not only at close time. Closes the gap where a process kill (Ctrl+C in
    // a script that uses Stop-Process -Force, OS power loss, crash, Velopack restart) would
    // otherwise leave the saved geometry stale.
    private static readonly TimeSpan AutoSaveDebounce = TimeSpan.FromSeconds(1.5);
    private readonly DispatcherTimer _autoSaveTimer;

    public WindowGeometryHelper(Window window, UserPreferences preferences, string windowName, double defaultWidth, double defaultHeight)
    {
        _window = window;
        AutomationGate.ApplyShowActivated(window);
        _preferences = preferences;
        _windowName = windowName;
        _defaultWidth = defaultWidth;
        _defaultHeight = defaultHeight;
        _systemMenuHelper = new WindowSystemMenuHelper(window, this, preferences, windowName);
        _nativeMenuHelper = new WindowNativeMenuHelper(window, this, preferences, windowName);
        _autoSaveTimer = new DispatcherTimer { Interval = AutoSaveDebounce };
        _autoSaveTimer.Tick += OnAutoSaveTick;
    }

    /// <summary>
    /// Identifier passed to <see cref="UserPreferences.GetWindowGeometry"/> when restoring this window
    /// and used as the key under which a window-layout profile records / matches this window's geometry.
    /// </summary>
    public string WindowName => _windowName;

    /// <summary>
    /// Snapshot of all currently-live helpers. Returned as an array so callers
    /// can iterate without holding the registry lock or risking a concurrent
    /// add/remove during enumeration.
    /// </summary>
    public static IReadOnlyList<WindowGeometryHelper> GetActiveHelpers()
    {
        lock (RegistryLock)
        {
            return [.. ActiveHelpers];
        }
    }

    public void Restore()
    {
        // Captured before the geometry is applied: applying a pinned geometry re-titles the window
        // with the 📌 prefix, which must not end up in the base title.
        _baseTitle = _window.Title ?? string.Empty;
        SavedWindowGeometry? geo = _preferences.GetWindowGeometry(_windowName);

        if (geo is not null && geo.Width > 0 && geo.Height > 0)
        {
            ApplyGeometryToWindow(geo, isStartupRestore: true);
            _startupGeometry = geo;
            _startupVerifyPending = true;
        }
        else
        {
            _window.Width = _defaultWidth;
            _window.Height = _defaultHeight;
            _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            StoreNormalGeometry(CaptureCurrentGeometry());
        }

        ApplyTitle();

        _window.Opened += OnWindowOpened;
        _window.PropertyChanged += OnWindowPropertyChanged;
        _window.PositionChanged += OnPositionChanged;
        _window.SizeChanged += OnWindowSizeChanged;
        _window.Closing += OnClosing;
        _window.Closed += OnWindowClosed;
        _preferences.WindowTopmostChanged += OnPreferencesWindowTopmostChanged;
        _systemMenuHelper.Attach();
        _nativeMenuHelper.Attach();
        WindowGroupRaiser.Attach(_window, _preferences);

        Register();
    }

    /// <summary>
    /// Persists the current window geometry to <see cref="UserPreferences"/>
    /// without detaching event handlers. Call this when the process is about
    /// to terminate via a path that bypasses the window-closing pipeline
    /// (e.g. Velopack's <c>ApplyUpdatesAndRestart</c>).
    /// </summary>
    public void FlushSavedGeometry() => SaveCurrentGeometry("flush");

    /// <summary>
    /// Pushes a previously-saved geometry onto the live window (used when
    /// applying a window-layout profile). Differs from <see cref="Restore"/>
    /// in that it operates on a window that is already showing, so it must
    /// also un-minimize / un-maximize / re-maximize and reposition relative
    /// to the current screen layout, then bring the window to the front —
    /// setting <see cref="Window.WindowState"/> alone un-minimizes but does
    /// not raise the window (#360/#365). A geometry saved with
    /// <see cref="SavedWindowGeometry.IsMinimized"/> instead re-minimizes the
    /// window without activating it. The given geometry is clamped to a real
    /// screen so a profile captured on a multi-monitor box still lands
    /// on-screen when applied on a single-monitor box. In automation mode
    /// (<see cref="AutomationGate"/>) the window state is left as it is and
    /// only the saved normal bounds apply, since every state change but
    /// minimizing activates the window.
    /// </summary>
    public void ApplyGeometry(SavedWindowGeometry geometry)
    {
        if (geometry.Width <= 0 || geometry.Height <= 0)
        {
            return;
        }
        ApplyGeometryToWindow(geometry, isStartupRestore: false);
        // An explicitly applied geometry supersedes the one the startup restore put down, so the
        // pending post-open verify no longer has anything to protect.
        _startupVerifyPending = false;
    }

    /// <summary>
    /// A screen's working area in device pixels plus its DPI scale factor,
    /// decoupled from Avalonia's <see cref="Screen"/> so geometry resolution
    /// is testable without a windowing platform.
    /// </summary>
    public readonly record struct ScreenInfo(PixelRect WorkingArea, double Scaling);

    /// <summary>
    /// Result of <see cref="ResolveGeometry"/>: position in device pixels,
    /// size in device-independent pixels (what <see cref="Window.Width"/> expects).
    /// </summary>
    public readonly record struct ResolvedGeometry(int X, int Y, double Width, double Height);

    // Minimum on-screen overlap (device px) for a saved position to be restored verbatim —
    // roughly enough visible title bar to grab the window with the mouse.
    private const int MinVisibleWidthPx = 50;
    private const int MinVisibleHeightPx = 30;

    /// <summary>
    /// Resolves where a saved geometry should land given the current screen layout.
    /// Saved positions are device pixels; saved sizes are DIPs. A position whose window
    /// still shows a usable sliver on any screen is restored verbatim — a window snapped
    /// to a screen edge legitimately has its frame origin slightly outside the working
    /// area (Windows' invisible resize borders), and clamping it inward makes it overlap
    /// its neighbors. Clamping into the target screen's working area is only a rescue
    /// for geometry that would be substantially off-screen (monitor unplugged,
    /// resolution shrank, or a poisoned iconic position).
    /// </summary>
    public static ResolvedGeometry ResolveGeometry(SavedWindowGeometry geo, IReadOnlyList<ScreenInfo> screens)
    {
        ScreenInfo target = ResolveTargetScreen(screens, geo);
        PixelRect workArea = target.WorkingArea;
        double scaling = SafeScaling(target.Scaling);

        int widthPx = (int)Math.Round(Math.Min(geo.Width * scaling, workArea.Width));
        int heightPx = (int)Math.Round(Math.Min(geo.Height * scaling, workArea.Height));
        double width = geo.Width * scaling > workArea.Width ? workArea.Width / scaling : geo.Width;
        double height = geo.Height * scaling > workArea.Height ? workArea.Height / scaling : geo.Height;

        if (IsSufficientlyVisible(new PixelRect(geo.X, geo.Y, widthPx, heightPx), screens))
        {
            return new ResolvedGeometry(geo.X, geo.Y, width, height);
        }

        int x = Clamp(geo.X, workArea.X, workArea.Right - widthPx);
        int y = Clamp(geo.Y, workArea.Y, workArea.Bottom - heightPx);

        return new ResolvedGeometry(x, y, width, height);
    }

    private static bool IsSufficientlyVisible(PixelRect windowRect, IReadOnlyList<ScreenInfo> screens)
    {
        foreach (ScreenInfo screen in screens)
        {
            PixelRect workArea = screen.WorkingArea;
            int overlapWidth = Math.Min(windowRect.Right, workArea.Right) - Math.Max(windowRect.X, workArea.X);
            int overlapHeight = Math.Min(windowRect.Bottom, workArea.Bottom) - Math.Max(windowRect.Y, workArea.Y);
            if ((overlapWidth >= MinVisibleWidthPx) && (overlapHeight >= MinVisibleHeightPx))
            {
                return true;
            }
        }

        return false;
    }

    private static ScreenInfo ResolveTargetScreen(IReadOnlyList<ScreenInfo> screens, SavedWindowGeometry geo)
    {
        // Prefer the saved screen index if it still exists
        if (geo.ScreenIndex >= 0 && geo.ScreenIndex < screens.Count)
        {
            return screens[geo.ScreenIndex];
        }

        // Fall back to whichever screen contains the saved center point
        foreach (ScreenInfo screen in screens)
        {
            double scaling = SafeScaling(screen.Scaling);
            var center = new PixelPoint(geo.X + (int)(geo.Width * scaling / 2), geo.Y + (int)(geo.Height * scaling / 2));
            if (screen.WorkingArea.Contains(center))
            {
                return screen;
            }
        }

        // No screen contains the saved position — use primary
        return screens[0];
    }

    private static double SafeScaling(double scaling) => scaling > 0 ? scaling : 1.0;

    private void ApplyGeometryToWindow(SavedWindowGeometry geo, bool isStartupRestore)
    {
        ScreenInfo[] screenInfos = GetScreenSnapshot();
        if (screenInfos.Length > 0)
        {
            ResolvedGeometry resolved = ResolveGeometry(geo, screenInfos);

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ApplySavedResolvedScreens(
                    _windowName,
                    isStartupRestore ? "startup" : "profile",
                    Describe(geo),
                    resolved,
                    DescribeScreens(screenInfos)
                );
            }

            if (isStartupRestore)
            {
                _window.WindowStartupLocation = WindowStartupLocation.Manual;
            }
            else
            {
                LeaveMinimizedOrMaximizedFrame();
            }

            _window.Width = resolved.Width;
            _window.Height = resolved.Height;
            _window.Position = new PixelPoint(resolved.X, resolved.Y);

            ApplySavedWindowState(geo, isStartupRestore);

            // The geometry we just asked for is the window's normal geometry, whatever frame the
            // platform reports afterwards. Reading it back instead loses it whenever the window is
            // maximized or minimized across the write — both change handlers skip those states, so
            // a profile applied to an already-maximized window would keep persisting the geometry
            // it replaced (#408).
            StoreNormalGeometry(new NormalWindowGeometry(new PixelPoint(resolved.X, resolved.Y), resolved.Width, resolved.Height));
        }
        else
        {
            Log.ApplyNoScreensReportedSettingSize(_windowName, Describe(geo));
            _window.Width = geo.Width;
            _window.Height = geo.Height;
            StoreNormalGeometry(new NormalWindowGeometry(new PixelPoint(geo.X, geo.Y), geo.Width, geo.Height));
        }

        SetTopmost(geo.IsTopmost);

        // Profile apply brings every saved foreground window to the front; startup
        // restore runs while the window is being shown, which raises it anyway.
        // Automation mode never brings a window forward.
        if (!AutomationGate.SuppressActivation && !isStartupRestore && (_window.WindowState != WindowState.Minimized))
        {
            _window.Activate();
        }
    }

    // Cannot resize/reposition while minimized or maximized — the geometry must land on the
    // restored frame, not the iconic one, so drop to Normal first, whether or not the geometry
    // asks for a maximized frame: a saved-maximized geometry re-maximizes afterwards, on the
    // screen the restored frame was moved to (YAAT-2404). Automation mode never changes the state
    // of a visible window (see ApplySavedWindowState), so the geometry lands as it is.
    private void LeaveMinimizedOrMaximizedFrame()
    {
        if (AutomationGate.SuppressActivation)
        {
            return;
        }

        if ((_window.WindowState == WindowState.Minimized) || (_window.WindowState == WindowState.Maximized))
        {
            _window.WindowState = WindowState.Normal;
        }
    }

    // Maximize before minimizing so a minimized geometry still restores to the maximized frame
    // when the user later un-minimizes it. Automation mode keeps every window Normal: Avalonia's
    // Win32 backend activates a visible window on any WindowState change other than to Minimized,
    // and shows a window that is Maximized before its first show with SW_SHOWMAXIMIZED, which
    // activates it too. The saved normal bounds still apply, and the requested maximized state
    // is kept for persistence so an automation session does not overwrite it.
    private void ApplySavedWindowState(SavedWindowGeometry geo, bool isStartupRestore)
    {
        if (AutomationGate.SuppressActivation)
        {
            KeepWindowStateForAutomation(geo);
            return;
        }

        _window.WindowState = geo.IsMaximized ? WindowState.Maximized : WindowState.Normal;
        if (geo.IsMinimized && !isStartupRestore)
        {
            _window.WindowState = WindowState.Minimized;
        }
    }

    private void KeepWindowStateForAutomation(SavedWindowGeometry geo)
    {
        _requestedMaximized = geo.IsMaximized;
        if ((geo.IsMaximized || geo.IsMinimized || (_window.WindowState != WindowState.Normal)) && Log.IsEnabled(LogLevel.Information))
        {
            Log.AutomationModeApplyingWithTheWindow(_windowName, Describe(geo), _window.WindowState);
        }
    }

    // Position drift tolerated between where a startup restore placed the window and where
    // it actually ended up once shown, before the post-open verify re-applies the geometry.
    // Covers sub-pixel rounding; anything larger means the OS or toolkit moved the window.
    private const int StartupDriftTolerancePx = 2;
    private const double StartupDriftToleranceDip = 2.0;

    /// <summary>
    /// Whether a shown window sits where <see cref="ResolveGeometry"/> placed it, within
    /// rounding tolerance. Position compares in device pixels, size in DIPs.
    /// </summary>
    public static bool IsAtResolvedGeometry(ResolvedGeometry resolved, PixelPoint actualPosition, double actualWidth, double actualHeight) =>
        (Math.Abs(actualPosition.X - resolved.X) <= StartupDriftTolerancePx)
        && (Math.Abs(actualPosition.Y - resolved.Y) <= StartupDriftTolerancePx)
        && (Math.Abs(actualWidth - resolved.Width) <= StartupDriftToleranceDip)
        && (Math.Abs(actualHeight - resolved.Height) <= StartupDriftToleranceDip);

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        _window.Opened -= OnWindowOpened;
        _openedAtUtc = DateTime.UtcNow;
        // Post at Background so the verify runs after the show-time position/size events
        // the windowing system queues while the frame is realized.
        Dispatcher.UIThread.Post(VerifyStartupGeometry, DispatcherPriority.Background);
    }

    /// <summary>
    /// One-shot check after the window first shows: if the OS or toolkit moved the window
    /// away from where the startup restore placed it (GitHub #408 — main window landing
    /// offset past the left screen edge on the first launch of the day), re-resolve the
    /// saved geometry against the current screens and re-apply it once. Re-applying the
    /// same geometry is exactly the reporter's manual workaround (loading a profile with
    /// identical coordinates), automated.
    /// </summary>
    private void VerifyStartupGeometry()
    {
        // Whatever the outcome, the restore's geometry stops being authoritative once this has
        // run: from here on the window's live position is the truth, and the debounced auto-save
        // may capture it again.
        try
        {
            RunStartupGeometryVerify();
        }
        finally
        {
            _startupVerifyPending = false;
        }
    }

    private void RunStartupGeometryVerify()
    {
        if (_startupGeometry is not { } saved)
        {
            return;
        }

        // Automation mode opens a saved-maximized window Normal, so its drift is corrected like any other.
        if ((saved.IsMaximized && !AutomationGate.SuppressActivation) || (_window.WindowState != WindowState.Normal))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.PostOpenVerifySkippedState(_windowName, _window.WindowState);
            }

            return;
        }

        ScreenInfo[] screens = GetScreenSnapshot();
        if (screens.Length == 0)
        {
            Log.PostOpenVerifySkippedNoScreens(_windowName);
            return;
        }

        ResolvedGeometry resolved = ResolveGeometry(saved, screens);
        PixelPoint actualPosition = _window.Position;
        double actualWidth = _window.Width;
        double actualHeight = _window.Height;

        if (IsAtResolvedGeometry(resolved, actualPosition, actualWidth, actualHeight))
        {
            LogVerifyOk(actualPosition, actualWidth, actualHeight);
            return;
        }

        Log.LandedAtXInsteadOfSaved(_windowName, actualPosition, actualWidth, actualHeight, resolved, Describe(saved), DescribeScreens(screens));

        _window.Width = resolved.Width;
        _window.Height = resolved.Height;
        _window.Position = new PixelPoint(resolved.X, resolved.Y);
    }

    /// <summary>Logs at Debug that the post-open verify found the window where its geometry was resolved to.</summary>
    private void LogVerifyOk(PixelPoint actualPosition, double actualWidth, double actualHeight) =>
        Log.PostOpenVerifyOKAtX(_windowName, actualPosition, actualWidth, actualHeight);

    private ScreenInfo[] GetScreenSnapshot()
    {
        IReadOnlyList<Screen> screens = _window.Screens.All;
        var screenInfos = new ScreenInfo[screens.Count];
        for (int i = 0; i < screens.Count; i++)
        {
            screenInfos[i] = new ScreenInfo(screens[i].WorkingArea, screens[i].Scaling);
        }

        return screenInfos;
    }

    private static string Describe(SavedWindowGeometry geo) =>
        $"({geo.X},{geo.Y}) {geo.Width}x{geo.Height} screen={geo.ScreenIndex}" + (geo.IsMaximized ? " max" : "") + (geo.IsMinimized ? " min" : "");

    private static string DescribeScreens(IReadOnlyList<ScreenInfo> screens) =>
        string.Join("; ", screens.Select(s => $"{s.WorkingArea} @{s.Scaling:0.##}x"));

    /// <summary>
    /// Calls <see cref="FlushSavedGeometry"/> on every registered helper.
    /// Use before a process restart that won't trigger window-close events.
    /// </summary>
    public static void FlushAllSavedGeometries()
    {
        WindowGeometryHelper[] snapshot;
        lock (RegistryLock)
        {
            snapshot = [.. ActiveHelpers];
        }

        foreach (WindowGeometryHelper helper in snapshot)
        {
            helper.FlushSavedGeometry();
        }
    }

    private void Register()
    {
        lock (RegistryLock)
        {
            if (_isRegistered)
            {
                return;
            }
            ActiveHelpers.Add(this);
            _isRegistered = true;
        }
    }

    private void Unregister()
    {
        lock (RegistryLock)
        {
            if (!_isRegistered)
            {
                return;
            }
            ActiveHelpers.Remove(this);
            _isRegistered = false;
        }
    }

    private void OnPreferencesWindowTopmostChanged(string windowName, bool isTopmost)
    {
        if (windowName != _windowName)
        {
            return;
        }

        if (IsPinned != isTopmost)
        {
            SetTopmost(isTopmost);
        }
    }

    /// <summary>
    /// Whether the window is pinned on top as far as the user's preference is concerned. In
    /// automation mode the pin is recorded but never applied to the window, so the recorded value
    /// is what gets saved, toggled and shown (📌 title prefix, Always-on-Top menu checks).
    /// </summary>
    public bool IsPinned => AutomationGate.SuppressActivation ? _requestedTopmost : _window.Topmost;

    /// <summary>Fired with the new value whenever <see cref="IsPinned"/> changes through this helper.</summary>
    public event Action<bool>? PinnedChanged;

    /// <summary>
    /// Pins or unpins the window on top. Automation mode records the pin without applying
    /// <see cref="Window.Topmost"/>, so a driven client never floats above the user's windows.
    /// </summary>
    public void SetPinned(bool isPinned) => SetTopmost(isPinned);

    private void SetTopmost(bool isTopmost)
    {
        bool changed = IsPinned != isTopmost;
        _requestedTopmost = isTopmost;
        if (!AutomationGate.SuppressActivation)
        {
            _window.Topmost = isTopmost;
        }

        if (changed)
        {
            ApplyTitle();
            PinnedChanged?.Invoke(isTopmost);
        }
    }

    public void SetBaseTitle(string title)
    {
        _baseTitle = title ?? string.Empty;
        ApplyTitle();
    }

    private void ApplyTitle()
    {
        if (_applyingTitle)
        {
            return;
        }

        _applyingTitle = true;
        try
        {
            _window.Title = IsPinned ? TopmostTitlePrefix + _baseTitle : _baseTitle;
        }
        finally
        {
            _applyingTitle = false;
        }
    }

    private static int Clamp(int value, int min, int max)
    {
        if (min > max)
        {
            return min;
        }

        return Math.Max(min, Math.Min(value, max));
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.TopmostProperty)
        {
            // A group-raise pulses Topmost true→false without changing the
            // window's real pinned state — reacting would flash the 📌 title
            // prefix and schedule a pointless save.
            if (WindowGroupRaiser.IsRaising)
            {
                return;
            }
            ApplyTitle();
            ScheduleAutoSave();
        }
        else if (e.Property == Window.WindowStateProperty)
        {
            // Remember whether a minimize came from a maximized frame so the saved
            // geometry keeps IsMaximized while the window sits minimized (#365).
            if (e.GetNewValue<WindowState>() == WindowState.Minimized)
            {
                _wasMaximizedBeforeMinimize = e.GetOldValue<WindowState>() == WindowState.Maximized;
            }
            ScheduleAutoSave();
        }
    }

    // How long after first show a position change is still logged as suspect — moves this
    // early are the OS/toolkit settling (monitor wake, DPI change, off-screen rescue), not
    // the user dragging the window. Diagnostic breadcrumb for GitHub #408.
    private static readonly TimeSpan EarlyMoveLogWindow = TimeSpan.FromSeconds(10);

    private void OnPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        TimeSpan sinceOpened = DateTime.UtcNow - _openedAtUtc;
        if ((sinceOpened >= TimeSpan.Zero) && (sinceOpened < EarlyMoveLogWindow))
        {
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.MovedToWithinSOfOpening(_windowName, e.Point, EarlyMoveLogWindow.TotalSeconds);
            }
        }

        // A minimize can report its iconic position before WindowState flips to
        // Minimized — never let that sentinel replace the last normal geometry.
        NormalWindowGeometry captured = CaptureCurrentGeometry();
        int versionAtPost = _normalGeometryVersion;
        bool verifyPendingAtPost = _startupVerifyPending;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (IsPostedGeometrySuperseded(verifyPendingAtPost, versionAtPost) || (_window.WindowState != WindowState.Normal))
                {
                    return;
                }

                if (IsIconicOrigin(captured))
                {
                    return;
                }

                _previousNormalGeometry = _lastNormalGeometry;
                _lastNormalGeometry = captured;
            },
            DispatcherPriority.Background
        );
        ScheduleAutoSave();
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        NormalWindowGeometry captured = CaptureCurrentGeometry();
        int versionAtPost = _normalGeometryVersion;
        bool verifyPendingAtPost = _startupVerifyPending;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (!IsPostedGeometrySuperseded(verifyPendingAtPost, versionAtPost) && (_window.WindowState == WindowState.Normal))
                {
                    _lastNormalGeometry = captured;
                }
            },
            DispatcherPriority.Background
        );
        ScheduleAutoSave();
    }

    // Win32 raises PositionChanged and Resized for a maximize before Window.WindowState flips, so the
    // state read inside the change handler still says Normal while the frame is already the maximized
    // one. Read the frame in the handler and decide on it once the dispatcher has drained the state
    // change (YAAT-2404). Only a synchronous store (a profile apply, a startup restore) bumps the
    // version, so an update posted before one is cancelled by it while every update posted in the same
    // turn shares one version and the last event of the turn wins. The startup verify is still
    // authoritative for its span: an event that fired while it was pending is never stored.
    private bool IsPostedGeometrySuperseded(bool verifyPendingAtPost, int versionAtPost) =>
        verifyPendingAtPost || _isClosed || _startupVerifyPending || (_normalGeometryVersion != versionAtPost);

    // The synchronous stores: a frame the caller asked for, which posted updates must never overwrite.
    private void StoreNormalGeometry(NormalWindowGeometry geometry)
    {
        _lastNormalGeometry = geometry;
        _normalGeometryVersion++;
    }

    private void ScheduleAutoSave()
    {
        if (_isClosed)
        {
            return;
        }
        _autoSaveTimer.Stop();
        _autoSaveTimer.Start();
    }

    private void OnAutoSaveTick(object? sender, System.EventArgs e)
    {
        _autoSaveTimer.Stop();
        SaveCurrentGeometry("debounce");
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        _autoSaveTimer.Stop();
        _window.Opened -= OnWindowOpened;
        _preferences.WindowTopmostChanged -= OnPreferencesWindowTopmostChanged;
        SaveCurrentGeometry("closing");
        Unregister();
    }

    /// <summary>
    /// The window has lost its platform surface. Avalonia closes owned windows through
    /// <c>Window.CloseInternal()</c>, which disposes them directly, so a child window under
    /// <see cref="WindowClosingBehavior.OwnerWindowOnly"/> never raises <c>Closing</c> and never
    /// reaches <see cref="OnClosing"/> — leaving this helper in the process-wide registry with a
    /// live auto-save timer pointed at a dead window. Every save from here on would read
    /// <c>Position</c> as the platform's (0,0) fallback and overwrite good geometry (#408).
    /// </summary>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _window.Closed -= OnWindowClosed;
        _autoSaveTimer.Stop();
        _startupVerifyPending = false;
        _isClosed = true;
        _preferences.WindowTopmostChanged -= OnPreferencesWindowTopmostChanged;
        Unregister();
    }

    private void SaveCurrentGeometry(string trigger)
    {
        if (_isClosed)
        {
            Log.SaveSkippedWindowIsClosedAnd(_windowName, trigger);
            return;
        }

        SavedWindowGeometry geo = CreateSavedGeometry();
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.SaveStateWasTrigger(
                _windowName,
                Describe(geo),
                _window.WindowState,
                _preferences.GetWindowGeometry(_windowName) is { } previous ? Describe(previous) : "none",
                trigger
            );
        }
        _preferences.SetWindowGeometry(_windowName, geo);
    }

    public void ToggleTopmost()
    {
        SetTopmost(!IsPinned);
        SaveCurrentGeometry("topmost-toggle");
    }

    private SavedWindowGeometry CreateSavedGeometry()
    {
        WindowState state = _window.WindowState;
        bool isMinimized = state == WindowState.Minimized;
        NormalWindowGeometry geometry = GetNormalGeometryForPersistence(isNotNormal: state != WindowState.Normal);
        return new SavedWindowGeometry
        {
            X = geometry.Position.X,
            Y = geometry.Position.Y,
            Width = geometry.Width,
            Height = geometry.Height,
            IsMaximized = AutomationGate.SuppressActivation
                ? _requestedMaximized
                : ((state == WindowState.Maximized) || (isMinimized && _wasMaximizedBeforeMinimize)),
            IsMinimized = isMinimized,
            ScreenIndex = GetCurrentScreenIndex(geometry),
            IsTopmost = IsPinned,
        };
    }

    private NormalWindowGeometry GetNormalGeometryForPersistence(bool isNotNormal)
    {
        if (!isNotNormal && !_startupVerifyPending)
        {
            return CaptureCurrentGeometry();
        }

        if (IsIconicOrigin(_lastNormalGeometry) && _previousNormalGeometry is { } previousGeometry)
        {
            return previousGeometry;
        }

        return _lastNormalGeometry;
    }

    /// <summary>
    /// Reads the window's live frame. Avalonia's <see cref="Window.Position"/> getter answers
    /// <c>PixelPoint.Origin</c> once the platform surface is gone, while <c>Width</c>/<c>Height</c>
    /// keep their last values — a shape indistinguishable from a window genuinely sitting at the
    /// screen's top-left corner. Fall back to the last known normal geometry rather than let that
    /// (0,0) reach preferences (#408).
    /// </summary>
    private NormalWindowGeometry CaptureCurrentGeometry()
    {
        if (_window.PlatformImpl is null)
        {
            Log.NoPlatformSurfaceKeepingLastGeometry(_windowName, _lastNormalGeometry.ToString());
            return _lastNormalGeometry;
        }

        return new NormalWindowGeometry(_window.Position, _window.Width, _window.Height);
    }

    // (0,0) is the headless/macOS iconic report; (-32000,-32000) is the Win32 sentinel
    // for a minimized window's position.
    private static bool IsIconicOrigin(NormalWindowGeometry geometry) => geometry.Position is { X: 0, Y: 0 } or { X: <= -32000, Y: <= -32000 };

    private int GetCurrentScreenIndex(NormalWindowGeometry geometry)
    {
        IReadOnlyList<Screen> screens = _window.Screens.All;

        for (int i = 0; i < screens.Count; i++)
        {
            double scaling = SafeScaling(screens[i].Scaling);
            var center = new PixelPoint(
                geometry.Position.X + (int)(geometry.Width * scaling / 2),
                geometry.Position.Y + (int)(geometry.Height * scaling / 2)
            );
            if (screens[i].WorkingArea.Contains(center))
            {
                return i;
            }
        }

        return 0;
    }

    private readonly record struct NormalWindowGeometry(PixelPoint Position, double Width, double Height);
}

internal static partial class WindowGeometryHelperLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Window} has no platform surface; keeping last known geometry {Geometry}")]
    internal static partial void NoPlatformSurfaceKeepingLastGeometry(this ILogger logger, string window, string geometry);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Window} apply ({Mode}): saved={Saved} resolved={Resolved} screens=[{Screens}]")]
    internal static partial void ApplySavedResolvedScreens(
        this ILogger logger,
        string window,
        string mode,
        string saved,
        WindowGeometryHelper.ResolvedGeometry resolved,
        string screens
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Window} apply: no screens reported; setting size only (saved={Saved})")]
    internal static partial void ApplyNoScreensReportedSettingSize(this ILogger logger, string window, string saved);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "{Window} automation mode: applying {Saved} with the window state left at {State}, since changing it would activate the window"
    )]
    internal static partial void AutomationModeApplyingWithTheWindow(this ILogger logger, string window, string saved, WindowState state);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Window} post-open verify skipped: state={State}")]
    internal static partial void PostOpenVerifySkippedState(this ILogger logger, string window, WindowState state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Window} post-open verify skipped: no screens reported")]
    internal static partial void PostOpenVerifySkippedNoScreens(this ILogger logger, string window);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Window} landed at {Position} {Width}x{Height} instead of {Resolved} (saved={Saved}, screens=[{Screens}]); re-applying"
    )]
    internal static partial void LandedAtXInsteadOfSaved(
        this ILogger logger,
        string window,
        PixelPoint position,
        double width,
        double height,
        WindowGeometryHelper.ResolvedGeometry resolved,
        string saved,
        string screens
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Window} post-open verify OK at {Position} {Width}x{Height}")]
    internal static partial void PostOpenVerifyOKAtX(this ILogger logger, string window, PixelPoint position, double width, double height);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Window} moved to {Position} within {Seconds:0}s of opening")]
    internal static partial void MovedToWithinSOfOpening(this ILogger logger, string window, PixelPoint position, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Window} save skipped ({Trigger}): window is closed and can no longer report its position")]
    internal static partial void SaveSkippedWindowIsClosedAnd(this ILogger logger, string window, string trigger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Window} save: {Saved} (state={State}, was={Previous}, trigger={Trigger})")]
    internal static partial void SaveStateWasTrigger(
        this ILogger logger,
        string window,
        string saved,
        WindowState state,
        string previous,
        string trigger
    );
}
