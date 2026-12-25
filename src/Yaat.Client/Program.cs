using System.Runtime.InteropServices;
using Avalonia;
using LMKit.Global;
using Microsoft.Extensions.Logging;
using Velopack;
using Yaat.Client.Automation;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Services.Speech;
using Yaat.Client.Services.Speech.Bench;
using Yaat.Client.Views;
using Yaat.Sim;

namespace Yaat.Client;

public static class Program
{
    // Resolved from UserPreferences in Main before the Avalonia app is built, and consumed by
    // BuildAvaloniaApp to select the macOS rendering backend. Defaults to Auto so the Avalonia
    // designer (which calls BuildAvaloniaApp without running Main) gets the platform default.
    private static RendererMode _rendererMode = RendererMode.Auto;

    /// <summary>How long process teardown may run after the main loop exits before <see cref="StartExitWatchdog"/> terminates the process.</summary>
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The exit code of a client started with <c>YAAT_CLOAK=1</c> but without <c>YAAT_AUTOMATION=1</c>.</summary>
    private const int CloakWithoutAutomationExitCode = 2;

    [STAThread]
    public static int Main(string[] args)
    {
        var builder = VelopackApp.Build();
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            builder.OnAfterInstallFastCallback(v => CrcInstallPrompt.Show());
        }

        builder.Run();

        YaatPaths.Initialize("yaat");

        // A benchmark child measures one row in its own process and log, and never starts the app.
        if (SttBenchChild.TryParseArgs(args, out string benchJobPath))
        {
            return SttBenchChild.Run(benchJobPath);
        }

        AppLog.Initialize("yaat-client.log");
        ILogger log = AppLog.CreateLogger("Program");
        if (log.IsEnabled(LogLevel.Information))
        {
            log.StartupBuildSummary(BuildInfo.LogSummary);
            log.LogFile(AppLog.LogPath);
        }

        // Read before CUDA or LM-Kit start: a refused YAAT_CLOAK exits here, ahead of the native teardown that hung an exit in GitHub #347.
        AutomationMode.IsEnabled = AutomationMode.ReadFromEnvironment();
        ApplyCloakSwitch(log);

        // Read the rendering-backend preference before Avalonia is built — RenderingMode must be set
        // at AppBuilder time. On macOS this lets us default to Metal (avoiding the CPU-heavy
        // OpenGL-over-Metal emulation on Apple Silicon) while letting users fall back if it misbehaves.
        try
        {
            _rendererMode = new UserPreferences().RendererMode;
        }
        catch (Exception ex)
        {
            log.FailedToReadRendererPreferenceUsing(ex);
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            log.UnhandledExceptionAppDomain(e.ExceptionObject as Exception);
            AppLog.Flush();
        };

        // Shutdown breadcrumb (GitHub #347): registered before LM-Kit (or anything else) can add
        // its own ProcessExit handler — multicast handlers run in subscription order, so this line
        // in the log proves CLR shutdown reached ProcessExit; a freeze after it points at a
        // later-registered handler or native teardown.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            log.ProcessExitHandlersRunning();
            AppLog.Flush();
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.UnobservedTaskException(e.Exception);
            e.SetObserved();
        };

        // If the user opted into CUDA acceleration via Settings → Speech, CudaBackendInstaller
        // has dropped ~700 MB of CUDA 13 DLLs under %LOCALAPPDATA%/yaat/backends/cuda13/.
        // BackendDirectory must be set before Runtime.Initialize() runs — which happens lazily
        // on first LM-Kit touch, including LmKitLicense.Initialize() below on some paths — so
        // wire it here. Without a CUDA install, we leave BackendDirectory unset and LM-Kit
        // auto-selects Vulkan (included in the base package) or CPU.
        if (CudaBackendInstaller.IsInstalledOnDisk())
        {
            Runtime.BackendDirectory = CudaBackendInstaller.InstallRoot;
            if (log.IsEnabled(LogLevel.Information))
            {
                log.CUDABackendDirectorySetTo(CudaBackendInstaller.InstallRoot);
            }
        }

        // Before anything touches sherpa-onnx: its statically linked C runtime binds stderr when the DLL loads.
        NativeStderrCapture.Install();
        ConfigureAppSherpaNatives(log);

        // LM-Kit licensing must run before any LM construction so the licensing layer is
        // initialized. The helper resolves the key from LMKIT_LICENSE_KEY or the solution-root
        // .env file, falling back to empty string (Community Edition). LM-Kit picks the backend
        // (CUDA / Vulkan / CPU) at model load time based on the NuGet packages present plus the
        // BackendDirectory override set above.
        LmKitLicenseInitResult licenseResult = LmKitLicense.Initialize();
        if (licenseResult.Error is { } licenseError)
        {
            log.LMKitLicenseSetupFailedNon(licenseError);
        }
        else
        {
            log.LMKitInitializedFrom(licenseResult.Tier, licenseResult.Source);
        }

        int autoIdx = Array.FindIndex(args, a => a.Equals("--autoconnect", StringComparison.OrdinalIgnoreCase));
        if (autoIdx >= 0 && autoIdx + 1 < args.Length)
        {
            App.AutoConnectTarget = args[autoIdx + 1];
        }

        int scenarioIdx = Array.FindIndex(args, a => a.Equals("--scenario", StringComparison.OrdinalIgnoreCase));
        if (scenarioIdx >= 0 && scenarioIdx + 1 < args.Length)
        {
            App.AutoLoadScenarioId = args[scenarioIdx + 1];
            // --scenario implies --autoconnect to localhost if not already set
            App.AutoConnectTarget ??= "http://localhost:5000";
        }

        // Automation mode keeps the client off the user's input and presence: no OS-wide key hook,
        // no Discord status, and windows that never take activation.
        App.GlobalKeyHookEnabled = !AutomationMode.IsEnabled;
        App.DiscordRichPresenceAvailable = !AutomationMode.IsEnabled;

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            log.FatalExceptionInMain(ex);
            AppLog.Flush();
            throw;
        }

        // The dispatcher loop has exited: everything user-visible (preferences, window geometry)
        // is already saved. What remains is CLR + native teardown (ProcessExit handlers, LM-Kit
        // runtime, SharpHook) — which is exactly where the GitHub #347 exit freeze lived, wedging
        // the process forever after the windows were gone.
        log.MainLoopExitedRunningProcessTeardown();

        // The dispatcher this synchronization context posts to is shut down, but the context is
        // still installed on this thread — leaving it would route every blocking wait in the
        // teardown below (locks, joins, finalizer waits) through AvaloniaSynchronizationContext.
        SynchronizationContext.SetSynchronizationContext(null);
        AppLog.Flush();
        StartExitWatchdog(log);
        return 0;
    }

    /// <summary>
    /// Picks the app's sherpa-onnx native set for the device the user saved. A removal of the CUDA set scheduled in
    /// Settings runs first, so a scheduled removal starts on the CPU, and so does one that could not run yet (it is retried
    /// on the next start). An old set a swap left orphaned is then put back, so the first start after a crash mid-install
    /// still loads the GPU set; otherwise <see cref="ConfigureSherpaNatives"/> picks the set. Any failure is logged and
    /// leaves speech recognition on the CPU.
    /// </summary>
    private static void ConfigureAppSherpaNatives(ILogger log)
    {
        SttDevice device = SttDevice.Cpu;
        try
        {
            bool removalPending = !SherpaCudaInstaller.ProcessPendingRemoval(SherpaCudaInstaller.InstallRootDefault);
            device = new UserPreferences().SttDevice;
            if (removalPending)
            {
                if (device == SttDevice.Gpu)
                {
                    SherpaNativeLoader.RecordCpuFallback("The GPU runtime is scheduled for removal; running on CPU until it is removed.");
                }
                SherpaNativeLoader.LogCpuSet();
                return;
            }
            SherpaCudaInstaller.RecoverOrphanedSet(SherpaCudaInstaller.InstallRootDefault);
        }
        catch (Exception ex)
        {
            RecordSetupFailure(log, device, ex);
            return;
        }
        ConfigureSherpaNatives(log, device);
    }

    /// <summary>
    /// Picks sherpa-onnx's native set for <paramref name="device"/> before anything touches sherpa: the installed CUDA set
    /// for the GPU, the CPU set beside the app otherwise. One set per process: call it once, before any sherpa-onnx code
    /// runs. A GPU pick that ends on the CPU says why in the log and in <see cref="SherpaNativeLoader.CpuFallbackReason"/>;
    /// any failure is logged and leaves speech recognition on the CPU.
    /// </summary>
    /// <param name="log">Where a failure is logged.</param>
    /// <param name="device">The device to load the set for: the saved preference for the app, the job's for a benchmark child.</param>
    internal static void ConfigureSherpaNatives(ILogger log, SttDevice device)
    {
        try
        {
            SherpaStartupChoice choice = SherpaNativeLoader.ChooseAtStartup(
                device,
                Path.Combine(AppContext.BaseDirectory, "Speech", "stt-downloads.json"),
                SherpaCudaInstaller.InstallRootDefault
            );
            if (choice.Set == SherpaNativeSet.Cuda)
            {
                LoadCudaSet(log, choice);
            }
            else
            {
                RecordCpuChoice(choice);
            }
        }
        catch (Exception ex)
        {
            RecordSetupFailure(log, device, ex);
        }
    }

    private static void RecordSetupFailure(ILogger log, SttDevice device, Exception ex)
    {
        log.FailedToSetUpTheSherpa(ex);
        if (device == SttDevice.Gpu)
        {
            SherpaNativeLoader.RecordCpuFallback($"Setting up the GPU runtime failed: {ex.Message}");
            SherpaNativeLoader.LogCpuSet();
        }
    }

    private static void RecordCpuChoice(SherpaStartupChoice choice)
    {
        if (choice.CpuReason is not null)
        {
            SherpaNativeLoader.RecordCpuFallback(choice.CpuReason);
        }
        SherpaNativeLoader.LogCpuSet();
    }

    /// <summary>
    /// Loads the CUDA set while holding the install root's writer lock, so an install or removal cannot pull the files out
    /// from under the load. A lock held elsewhere, a set removed before the lock was taken, or a failed load keeps speech
    /// recognition on the CPU and says why.
    /// </summary>
    private static void LoadCudaSet(ILogger log, SherpaStartupChoice choice)
    {
        IReadOnlyList<SherpaCudaDownload> downloads =
            choice.Downloads ?? throw new InvalidOperationException("A CUDA startup choice carries no downloads.");
        using FileStream? rootLock = SherpaCudaInstaller.TryLockRoot(SherpaCudaInstaller.InstallRootDefault);
        if (rootLock is null)
        {
            SherpaNativeLoader.RecordCpuFallback("The GPU runtime is being installed or removed by another YAAT.");
            SherpaNativeLoader.LogCpuSet();
            return;
        }

        if (!SherpaCudaInstaller.IsInstalledOnDisk(SherpaCudaInstaller.InstallRootDefault, downloads))
        {
            SherpaNativeLoader.RecordCpuFallback("The GPU runtime is not installed; install it in Settings > Speech.");
            SherpaNativeLoader.LogCpuSet();
            return;
        }

        try
        {
            SherpaNativeLoader.UseCudaSet(Path.Combine(SherpaCudaInstaller.InstallRootDefault, SherpaCudaInstaller.NativeDirName));
        }
        catch (Exception ex)
        {
            log.LoadingTheSherpaOnnxCUDANative(ex);
            SherpaNativeLoader.RecordCpuFallback($"Loading the GPU runtime failed: {ex.Message}");
            SherpaNativeLoader.LogCpuSet();
        }
    }

    /// <summary>
    /// Turns window cloaking on when <c>YAAT_CLOAK=1</c>. Cloaking is an automation-mode switch: asked for without
    /// <c>YAAT_AUTOMATION=1</c>, the client logs the error and exits with <see cref="CloakWithoutAutomationExitCode"/> before
    /// Avalonia starts, so no window is ever shown.
    /// </summary>
    private static void ApplyCloakSwitch(ILogger log)
    {
        if (!AutomationMode.ReadCloakFromEnvironment())
        {
            return;
        }

        if (!AutomationMode.IsEnabled)
        {
            log.YAATCLOAKNeedsYAATAUTOMATION1();
            AppLog.Flush();
            Environment.Exit(CloakWithoutAutomationExitCode);
        }

        log.WindowCloakingOn1EveryWindow(AutomationMode.CloakEnvironmentVariable);
        AutomationGate.CloakWindows = true;
    }

    /// <summary>
    /// Bounds process teardown after the main loop exits. Everything the user cares about is saved
    /// before this starts, so a teardown that takes longer than <see cref="ExitTimeout"/> is wedged
    /// (a stuck native teardown held the process alive forever in GitHub #347) — log it and
    /// terminate. Deliberately <see cref="Process.Kill()"/> rather than <see cref="Environment.Exit(int)"/>:
    /// Exit joins the already-running (and possibly wedged) CLR shutdown, Kill is TerminateProcess.
    /// The thread is a background thread, so a teardown that finishes in time just exits the
    /// process out from under it.
    /// </summary>
    private static void StartExitWatchdog(ILogger log)
    {
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(ExitTimeout);
            log.ProcessTeardownDidNotFinishWithin(ExitTimeout.TotalSeconds);
            AppLog.Flush();
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            self.Kill();
        })
        {
            IsBackground = true,
            Name = "ExitWatchdog",
        };
        watchdog.Start();
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>().UsePlatformDetect();

        // macOS is the only backend where the renderer choice matters: the default OpenGL path is
        // emulated over Metal and saturates a CPU core on Apple Silicon. Windows and Linux keep
        // Avalonia's auto-detected backend.
        if (OperatingSystem.IsMacOS())
        {
            builder = builder.With(new AvaloniaNativePlatformOptions { RenderingMode = ResolveMacRenderingModes(_rendererMode) });
        }

        // Automation mode draws popups inside their window rather than as separate native windows,
        // so they never take activation and a capture of the window includes them. Main sets the
        // flag before building the app; the designer never runs Main, so it stays off there.
        if (OperatingSystem.IsWindows() && AutomationMode.IsEnabled)
        {
            builder = builder.With(new Win32PlatformOptions { OverlayPopups = true });
        }

        return builder.WithYaatFonts().LogToTrace();
    }

    private static IReadOnlyList<AvaloniaNativeRenderingMode> ResolveMacRenderingModes(RendererMode mode) =>
        mode switch
        {
            RendererMode.OpenGl => [AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software],
            RendererMode.Software => [AvaloniaNativeRenderingMode.Software],
            // Auto and Metal both prefer Metal, falling back to OpenGL then software if it fails to init.
            _ => [AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software],
        };
}

internal static partial class ProgramLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{BuildSummary}")]
    internal static partial void StartupBuildSummary(this ILogger logger, string buildSummary);

    [LoggerMessage(Level = LogLevel.Information, Message = "Log file: {LogPath}")]
    internal static partial void LogFile(this ILogger logger, string logPath);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to read renderer preference; using platform default")]
    internal static partial void FailedToReadRendererPreferenceUsing(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception (AppDomain)")]
    internal static partial void UnhandledExceptionAppDomain(this ILogger logger, Exception? ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "ProcessExit handlers running")]
    internal static partial void ProcessExitHandlersRunning(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unobserved task exception")]
    internal static partial void UnobservedTaskException(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "CUDA backend directory set to {Path}")]
    internal static partial void CUDABackendDirectorySetTo(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "LM-Kit license setup failed (non-fatal; will run with defaults)")]
    internal static partial void LMKitLicenseSetupFailedNon(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "LM-Kit {Tier} initialized from {Source}")]
    internal static partial void LMKitInitializedFrom(this ILogger logger, LmKitLicenseTier tier, LmKitLicenseSource source);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Fatal exception in Main")]
    internal static partial void FatalExceptionInMain(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Main loop exited; running process teardown")]
    internal static partial void MainLoopExitedRunningProcessTeardown(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to set up the sherpa-onnx CUDA native set; speech recognition stays on the CPU")]
    internal static partial void FailedToSetUpTheSherpa(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Loading the sherpa-onnx CUDA native set failed; speech recognition stays on the CPU")]
    internal static partial void LoadingTheSherpaOnnxCUDANative(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "YAAT_CLOAK needs YAAT_AUTOMATION=1; cloaking is an automation-mode switch")]
    internal static partial void YAATCLOAKNeedsYAATAUTOMATION1(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Window cloaking on ({Variable}=1): every window is DWM-cloaked before its first show")]
    internal static partial void WindowCloakingOn1EveryWindow(this ILogger logger, string variable);

    [LoggerMessage(Level = LogLevel.Error, Message = "Process teardown did not finish within {TimeoutSec}s of the main loop exiting — terminating")]
    internal static partial void ProcessTeardownDidNotFinishWithin(this ILogger logger, double timeoutSec);
}
