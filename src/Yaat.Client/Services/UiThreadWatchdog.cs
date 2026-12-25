using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>
/// Detects and logs UI-thread stalls (freezes). A dedicated background thread posts a heartbeat
/// to the Avalonia dispatcher on a fixed cadence and measures how long each one takes to run. When
/// the UI thread cannot service a heartbeat for longer than <see cref="StallWarnThresholdMs"/>, the
/// watchdog logs a <c>[warn]</c> with a runtime snapshot (working set, managed heap, .NET memory-load
/// pressure, last GC pause, thread count); when the thread frees up it logs the total stall duration
/// and the GC collections that occurred during the freeze.
///
/// This exists because a UI-thread freeze leaves no other trace in <c>yaat-client.log</c> — the sim,
/// SignalR, and rendering all appear healthy because the stall is on the dispatcher itself. The
/// captured snapshot discriminates the likely causes: a jump in gen2 collections points at a GC
/// pause, while a high memory-load percentage points at OS memory pressure (the classic macOS
/// compressed-memory / swap thrash pattern). On Windows, a hard freeze additionally appends every
/// thread's managed call stack to the log via <see cref="ManagedStackCapture"/> (GitHub #347 was
/// undiagnosable without one); off Windows the OS hang report
/// (<c>~/Library/Logs/DiagnosticReports/*.hang</c> on macOS) covers that.
///
/// The heartbeat is posted at the dispatcher's default priority, so it measures responsiveness to
/// ordinary work rather than to high-priority render/input frames. Only genuine multi-second stalls
/// trip it; normal per-frame rendering never does.
/// </summary>
public sealed partial class UiThreadWatchdog : IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<UiThreadWatchdog>();

    private const int PollIntervalMs = 500;
    private const int StallWarnThresholdMs = 2000;

    /// <summary>
    /// How long the UI thread must be wedged before we tell the user. Set far above
    /// <see cref="StallWarnThresholdMs"/> so ordinary heavy work — scenario loads, model downloads —
    /// never trips it; at this duration the app is almost certainly deadlocked rather than busy.
    /// </summary>
    private const int HardFreezeNotifyThresholdMs = 15_000;

    private const long OneMb = 1024 * 1024;

    private const uint MbOk = 0x00000000;
    private const uint MbIconWarning = 0x00000030;
    private const uint MbSetForeground = 0x00010000;
    private const uint MbTopMost = 0x00040000;

    private readonly Lock _gate = new();
    private Thread? _thread;
    private volatile bool _running;

    // Guarded by _gate. A single heartbeat is outstanding at a time: the watchdog thread posts one
    // and marks it pending; the UI thread clears the flag when the callback finally runs.
    private bool _heartbeatPending;
    private long _pendingSinceMs;
    private bool _stallReported;

    // Latched for the life of the process: a freeze notice is shown at most once so a flapping UI
    // cannot nag. Unlike _stallReported this is never cleared on recovery.
    private bool _freezeNotified;

    // Managed id of the dispatcher thread, learned from the first heartbeat that runs on it.
    // -1 until then (a freeze during the very first heartbeat leaves the UI thread unmarked in
    // the stack capture, which still lists every thread).
    private volatile int _uiManagedThreadId = -1;
    private int _gen0AtStall;
    private int _gen1AtStall;
    private int _gen2AtStall;

    /// <summary>Launches the watchdog background thread. Idempotent.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_running)
            {
                return;
            }

            _running = true;
            _thread = new Thread(Loop)
            {
                IsBackground = true,
                Name = "UiThreadWatchdog",
                Priority = ThreadPriority.AboveNormal,
            };
            _thread.Start();
        }

        Log.UIThreadWatchdogStartedPollMs(PollIntervalMs, StallWarnThresholdMs);
    }

    private void Loop()
    {
        while (_running)
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                Log.UIThreadWatchdogTickFailed(ex);
            }

            Thread.Sleep(PollIntervalMs);
        }
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        bool postHeartbeat = false;
        bool reportStall = false;
        bool notifyFreeze = false;
        long stallMs = 0;
        long freezeMs = 0;

        lock (_gate)
        {
            if (!_heartbeatPending)
            {
                _heartbeatPending = true;
                _pendingSinceMs = now;
                postHeartbeat = true;
            }
            else
            {
                long pendingForMs = now - _pendingSinceMs;
                if (!_stallReported && (pendingForMs >= StallWarnThresholdMs))
                {
                    _stallReported = true;
                    _gen0AtStall = GC.CollectionCount(0);
                    _gen1AtStall = GC.CollectionCount(1);
                    _gen2AtStall = GC.CollectionCount(2);
                    reportStall = true;
                    stallMs = pendingForMs;
                }

                if (!_freezeNotified && (pendingForMs >= HardFreezeNotifyThresholdMs))
                {
                    _freezeNotified = true;
                    notifyFreeze = true;
                    freezeMs = pendingForMs;
                }
            }
        }

        if (reportStall)
        {
            LogStall(stallMs);
        }

        if (notifyFreeze)
        {
            NotifyUserOfFreeze(freezeMs);
        }

        if (postHeartbeat)
        {
            Dispatcher.UIThread.Post(OnHeartbeat);
        }
    }

    private void OnHeartbeat()
    {
        _uiManagedThreadId = Environment.CurrentManagedThreadId;
        long now = Environment.TickCount64;
        bool recovered = false;
        long durationMs = 0;
        int gen0 = 0;
        int gen1 = 0;
        int gen2 = 0;

        lock (_gate)
        {
            _heartbeatPending = false;
            if (_stallReported)
            {
                recovered = true;
                durationMs = now - _pendingSinceMs;
                gen0 = GC.CollectionCount(0) - _gen0AtStall;
                gen1 = GC.CollectionCount(1) - _gen1AtStall;
                gen2 = GC.CollectionCount(2) - _gen2AtStall;
                _stallReported = false;
            }
        }

        if (recovered)
        {
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.UIThreadResponsiveAgainAfterMs(durationMs, durationMs / 1000.0, gen0, gen1, gen2);
            }
        }
    }

    private static void LogStall(long stallMs)
    {
        try
        {
            GCMemoryInfo gc = GC.GetGCMemoryInfo();
            long availableBytes = gc.TotalAvailableMemoryBytes;
            double memLoadPct = availableBytes > 0 ? (100.0 * gc.MemoryLoadBytes / availableBytes) : 0;
            long lastPauseMs = gc.PauseDurations.Length > 0 ? (long)gc.PauseDurations[^1].TotalMilliseconds : -1;
            long managedMb = GC.GetTotalMemory(false) / OneMb;

            long workingSetMb;
            int threadCount;
            using (var self = Process.GetCurrentProcess())
            {
                workingSetMb = self.WorkingSet64 / OneMb;
                threadCount = self.Threads.Count;
            }

            Log.UIThreadSTALLEDUnresponsiveMsWorkingSet(
                stallMs,
                workingSetMb,
                managedMb,
                memLoadPct,
                gc.MemoryLoadBytes / OneMb,
                availableBytes / OneMb,
                gc.HighMemoryLoadThresholdBytes / OneMb,
                lastPauseMs,
                threadCount
            );
        }
        catch (Exception ex)
        {
            Log.UIThreadSTALLEDUnresponsiveMsDiagnostics(ex, stallMs);
        }
    }

    /// <summary>
    /// Tells the user the app is wedged rather than merely busy, and points at the log to attach to a
    /// bug report. Deliberately a native message box: a frozen UI thread cannot draw an Avalonia
    /// dialog, which is exactly the case this covers. Windows-only — the other desktop platforms have
    /// no equivalent one-call dialog, so there the log line is the whole story. On Windows the freeze
    /// also triggers a one-time all-thread managed stack capture into the log, UI thread first —
    /// without it a permanent freeze is undiagnosable from a bug report (GitHub #347).
    /// </summary>
    private void NotifyUserOfFreeze(long stallMs)
    {
        Log.UIThreadFROZENForMsNotifying(stallMs, AppLog.LogPath);

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Minidump first: it carries the complete native stacks (the managed capture below stops
        // at native transitions — the GitHub #347 recurrence was invisible without them), and it
        // takes well under a second so it barely delays the user notice.
        string? dumpPath = Path.GetDirectoryName(AppLog.LogPath) is { } logDir ? FreezeDumpWriter.TryWrite(logDir) : null;
        if (dumpPath is not null)
        {
            Log.FreezeMinidumpWrittenToAttachIt(dumpPath);
        }

        // The message box runs on its own thread (below), so the capture never delays the user
        // notice; it only occupies the watchdog thread, whose 500 ms cadence has nothing left to
        // measure during a hard freeze anyway.
        ShowFreezeMessageBox(stallMs, dumpPath);

        string? stacks = ManagedStackCapture.TryCaptureAllThreads(_uiManagedThreadId);
        if (stacks is not null)
        {
            Log.ManagedStacksAtFreezeUIThread(stacks);
        }
    }

    private static void ShowFreezeMessageBox(long stallMs, string? dumpPath)
    {
        string attachments = dumpPath is null
            ? $"\n\nPlease attach this log file to a bug report:\n{AppLog.LogPath}"
            : $"\n\nPlease attach these files to a bug report:\n{AppLog.LogPath}\n{dumpPath}";
        string message =
            $"YAAT has stopped responding (frozen for about {stallMs / 1000} seconds)."
            + "\n\nIt may recover on its own. If it does not, close YAAT and reopen it."
            + attachments;

        // Runs on its own short-lived thread so the watchdog keeps measuring while the box is up, and
        // is unparented (hWnd zero) on purpose — parenting it to the frozen window would inherit the
        // freeze and leave the user with a dialog they cannot dismiss.
        var notifier = new Thread(() =>
        {
            try
            {
                MessageBoxW(IntPtr.Zero, message, "YAAT is not responding", MbOk | MbIconWarning | MbSetForeground | MbTopMost);
            }
            catch (Exception ex)
            {
                Log.FailedToShowTheUIFreeze(ex);
            }
        })
        {
            IsBackground = true,
            Name = "UiFreezeNotice",
        };
        notifier.Start();
    }

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public void Dispose() => _running = false;
}

internal static partial class UiThreadWatchdogLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "UI-thread watchdog started (poll {PollMs} ms, stall threshold {ThresholdMs} ms)")]
    internal static partial void UIThreadWatchdogStartedPollMs(this ILogger logger, int pollMs, int thresholdMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "UI-thread watchdog tick failed")]
    internal static partial void UIThreadWatchdogTickFailed(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "UI thread responsive again after {DurationMs} ms ({DurationSec:F1}s). GC during stall: gen0+{Gen0} gen1+{Gen1} gen2+{Gen2}."
    )]
    internal static partial void UIThreadResponsiveAgainAfterMs(
        this ILogger logger,
        long durationMs,
        double durationSec,
        int gen0,
        int gen1,
        int gen2
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "UI thread STALLED: unresponsive ~{StallMs} ms. workingSet={WorkingSetMB}MB managedHeap={ManagedMB}MB "
            + "memLoad={MemLoadPct:F0}% ({LoadMB}/{AvailMB}MB, highThreshold={HighMB}MB) lastGCPause={LastPauseMs}ms threads={Threads}"
    )]
    internal static partial void UIThreadSTALLEDUnresponsiveMsWorkingSet(
        this ILogger logger,
        long stallMs,
        long workingSetMB,
        long managedMB,
        double memLoadPct,
        long loadMB,
        long availMB,
        long highMB,
        long lastPauseMs,
        int threads
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "UI thread STALLED: unresponsive ~{StallMs} ms (diagnostics capture failed)")]
    internal static partial void UIThreadSTALLEDUnresponsiveMsDiagnostics(this ILogger logger, Exception ex, long stallMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "UI thread FROZEN for ~{StallMs} ms — notifying the user. Attach {LogPath} to a bug report.")]
    internal static partial void UIThreadFROZENForMsNotifying(this ILogger logger, long stallMs, string logPath);

    [LoggerMessage(Level = LogLevel.Error, Message = "Freeze minidump written to {DumpPath} — attach it to the bug report alongside the log.")]
    internal static partial void FreezeMinidumpWrittenToAttachIt(this ILogger logger, string dumpPath);

    [LoggerMessage(Level = LogLevel.Error, Message = "Managed stacks at freeze (UI thread first):\n{Stacks}")]
    internal static partial void ManagedStacksAtFreezeUIThread(this ILogger logger, string stacks);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to show the UI-freeze notification")]
    internal static partial void FailedToShowTheUIFreeze(this ILogger logger, Exception ex);
}
