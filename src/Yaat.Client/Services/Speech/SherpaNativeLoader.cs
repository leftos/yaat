using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Models;

namespace Yaat.Client.Services.Speech;

/// <summary>Which sherpa-onnx native libraries the process runs on.</summary>
public enum SherpaNativeSet
{
    /// <summary>The CPU set shipped beside the app.</summary>
    Cpu,

    /// <summary>The CUDA set <see cref="SherpaCudaInstaller"/> installs.</summary>
    Cuda,
}

/// <summary>The native set startup picked, and why it kept the CPU when the user asked for the GPU.</summary>
/// <param name="Set">The set to load.</param>
/// <param name="CpuReason">Why the CPU was kept instead of the GPU set; null when the user asked for the CPU or the GPU set is usable.</param>
/// <param name="Downloads">The archives the installed CUDA set was checked against; non-null exactly when <paramref name="Set"/> is CUDA.</param>
public sealed record SherpaStartupChoice(SherpaNativeSet Set, string? CpuReason, IReadOnlyList<SherpaCudaDownload>? Downloads);

/// <summary>Registers one <see cref="DllImportResolver"/> per assembly, remembering which assemblies it already did.</summary>
public interface IDllImportResolverRegistrar
{
    /// <summary>Whether this registrar already set <paramref name="assembly"/>'s resolver.</summary>
    /// <param name="assembly">The assembly whose resolver is asked about.</param>
    bool IsRegistered(Assembly assembly);

    /// <summary>Sets <paramref name="assembly"/>'s resolver to <paramref name="resolver"/>, and records it once that returns.</summary>
    /// <param name="assembly">The assembly whose imports the resolver takes over.</param>
    /// <param name="resolver">The resolver.</param>
    void Register(Assembly assembly, DllImportResolver resolver);
}

/// <summary>The process-wide registrar: one <see cref="NativeLibrary.SetDllImportResolver"/> call per assembly.</summary>
public sealed class NativeDllImportResolverRegistrar : IDllImportResolverRegistrar
{
    private readonly Lock _gate = new();
    private readonly HashSet<Assembly> _registered = [];

    /// <summary>The registrar for this process.</summary>
    public static NativeDllImportResolverRegistrar Instance { get; } = new();

    private NativeDllImportResolverRegistrar() { }

    /// <inheritdoc />
    public bool IsRegistered(Assembly assembly)
    {
        lock (_gate)
        {
            return _registered.Contains(assembly);
        }
    }

    /// <inheritdoc />
    public void Register(Assembly assembly, DllImportResolver resolver)
    {
        lock (_gate)
        {
            NativeLibrary.SetDllImportResolver(assembly, resolver);
            _registered.Add(assembly);
        }
    }
}

/// <summary>
/// Points sherpa-onnx at its native set before anything touches it. The CPU set needs nothing: default probing finds
/// it beside the app. The CUDA set is preloaded by absolute path, dependencies first, so a missing cuBLAS or cuDNN fails
/// here where the caller falls back to the CPU set. The provider's file is checked at this load, but the provider itself
/// is loaded by ONNX Runtime when the recognizer is created, since its DllMain needs ONNX Runtime's provider host; its
/// import closure (cuBLAS, cuBLASLt) and cuDNN are preloaded here and bind to the installed copies by base name (Windows)
/// or soname (glibc). The sherpa-onnx imports of both managed assemblies resolve to the CUDA set, and no process-wide
/// search path is changed.
///
/// Both assemblies' resolvers are registered before the set loads and return nothing until it has loaded, so a failed
/// load leaves the CPU set in place for default probing. Every failure is logged, and a GPU pick that ends on the CPU
/// records why in <see cref="CpuFallbackReason"/>.
/// </summary>
public static class SherpaNativeLoader
{
    private const string CApiLibraryName = "sherpa-onnx-c-api";

    private static readonly ILogger Log = AppLog.CreateLogger("SherpaNativeLoader");

    private static readonly Lock Gate = new();
    private static IntPtr _cApi;
    private static bool _cudaSetUsed;
    private static string? _cudaNativeDir;

    /// <summary>The set this process loaded; <see cref="SherpaNativeSet.Cpu"/> until <see cref="UseCudaSet"/> runs.</summary>
    public static SherpaNativeSet LoadedSet { get; private set; } = SherpaNativeSet.Cpu;

    private static volatile string? _cpuFallbackReason;

    /// <summary>
    /// Why a GPU pick runs on the CPU, for the Settings and Speech Debug surfaces: the startup reason, or the reason the
    /// last sherpa-onnx CUDA load fell back to the CPU; null while nothing fell back.
    /// </summary>
    public static string? CpuFallbackReason => _cpuFallbackReason;

    /// <summary>Raised on the thread that changed <see cref="CpuFallbackReason"/>; a UI reader marshals to its own thread.</summary>
    public static event EventHandler? CpuFallbackReasonChanged;

    /// <summary>Why Accurate mode is off while the Whisper card is selected: Whisper gives one hypothesis only.</summary>
    public const string WhisperAccurateReason = "Whisper gives one hypothesis only; running Fast";

    internal const string NbestReason = "This install has no Accurate mode; running Fast";
    private const string FallbackMarkerName = "sherpa-native-FALLBACK.txt";

    /// <summary>
    /// Whether the sherpa-onnx native this process loads can run Accurate mode, read without a model: the build copies
    /// <c>sherpa-native-FALLBACK.txt</c> beside the C API library when it kept NuGet's stock native, which has no n-best.
    /// The CUDA set is always our own build.
    /// </summary>
    public static (bool Available, string? Reason) NbestAvailability()
    {
        string? dir = CApiDirectory();
        if (dir is null)
        {
            Log.NoSherpaOnnxCAPILibrary();
            return (false, NbestReason);
        }
        return NbestAvailability(dir);
    }

    /// <summary>Whether the sherpa-onnx native in <paramref name="nativeDir"/> can run Accurate mode.</summary>
    /// <param name="nativeDir">The folder holding the C API library.</param>
    public static (bool Available, string? Reason) NbestAvailability(string nativeDir)
    {
        if (!Directory.Exists(nativeDir))
        {
            Log.TheSherpaOnnxNativeFolderDoes(nativeDir);
            return (false, NbestReason);
        }
        if (File.Exists(Path.Combine(nativeDir, FallbackMarkerName)))
        {
            Log.HoldsTheStockSherpaOnnxNative(nativeDir);

            return (false, NbestReason);
        }
        return (true, null);
    }

    /// <summary>
    /// The folder the C API library loads from: the CUDA set's folder once it loaded, else the first of the app folder and
    /// <c>runtimes/&lt;rid&gt;/native</c> that holds the library, as default probing finds it; null when neither does.
    /// </summary>
    public static string? CApiDirectory()
    {
        string? cudaDir = Volatile.Read(ref _cudaNativeDir);
        if (cudaDir is not null)
        {
            return cudaDir;
        }
        string fileName =
            OperatingSystem.IsWindows() ? $"{CApiLibraryName}.dll"
            : OperatingSystem.IsMacOS() ? $"lib{CApiLibraryName}.dylib"
            : $"lib{CApiLibraryName}.so";
        string[] candidates =
        [
            AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native"),
        ];
        return candidates.FirstOrDefault(dir => File.Exists(Path.Combine(dir, fileName)));
    }

    /// <summary>Records why a GPU pick ended on the CPU and logs it.</summary>
    /// <param name="reason">The reason, shown to the user.</param>
    public static void RecordCpuFallback(string reason)
    {
        _cpuFallbackReason = reason;
        Log.SpeechRecognitionRunsOnTheCPU(reason);
        CpuFallbackReasonChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Records that a sherpa-onnx CUDA load reached the GPU, clearing an earlier load's fallback reason.</summary>
    public static void RecordGpuLoad()
    {
        if (Interlocked.Exchange(ref _cpuFallbackReason, null) is null)
        {
            return;
        }
        Log.SpeechRecognitionRunsOnTheGPU();
        CpuFallbackReasonChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Tests only: puts <see cref="CpuFallbackReason"/> back to <paramref name="reason"/> without raising the event.</summary>
    /// <param name="reason">The value to restore.</param>
    internal static void ResetCpuFallbackForTests(string? reason) => _cpuFallbackReason = reason;

    /// <summary>
    /// The set startup should load, with the reason the CPU was kept when the user asked for the GPU. A CPU choice reads
    /// no file; a GPU choice reads the download manifest and the install root's sentinel. Nothing is loaded.
    /// </summary>
    /// <param name="device">The user's speech-recognition device.</param>
    /// <param name="manifestPath">The <c>stt-downloads.json</c> that pins the CUDA native archives.</param>
    /// <param name="installRoot">The folder the CUDA set is installed into.</param>
    public static SherpaStartupChoice ChooseAtStartup(SttDevice device, string manifestPath, string installRoot)
    {
        if (device == SttDevice.Cpu)
        {
            return new SherpaStartupChoice(SherpaNativeSet.Cpu, null, null);
        }

        IReadOnlyList<SherpaCudaDownload>? downloads;
        try
        {
            downloads = SherpaCudaInstaller.ForCurrentPlatform(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new SherpaStartupChoice(SherpaNativeSet.Cpu, $"The download manifest {manifestPath} could not be read: {ex.Message}", null);
        }

        if (downloads is null)
        {
            return new SherpaStartupChoice(SherpaNativeSet.Cpu, "There is no GPU runtime for this platform.", null);
        }

        if (SherpaCudaInstaller.IsInstalledOnDisk(installRoot, downloads))
        {
            return new SherpaStartupChoice(SherpaNativeSet.Cuda, null, downloads);
        }

        string reason = File.Exists(SherpaCudaInstaller.SentinelPath(installRoot))
            ? "The installed GPU runtime is out of date; reinstall it in Settings › Speech."
            : "The GPU runtime is not installed; install it in Settings › Speech.";
        return new SherpaStartupChoice(SherpaNativeSet.Cpu, reason, null);
    }

    /// <summary>
    /// Loads the CUDA set from <paramref name="nativeDir"/> and routes sherpa-onnx's imports to it. Call before any
    /// sherpa-onnx code runs, at most once per process. A failed call frees what it loaded and leaves the loader as if it
    /// had never been called, so the CPU set stays usable.
    /// </summary>
    /// <param name="nativeDir">The installed set's <c>native</c> folder.</param>
    public static void UseCudaSet(string nativeDir) => UseCudaSet(nativeDir, NativeDllImportResolverRegistrar.Instance);

    /// <summary>
    /// Loads the CUDA set from <paramref name="nativeDir"/>, registering the set's resolver with <paramref name="registrar"/>
    /// before any library is mapped. A failed call leaves no library mapped and publishes nothing, so the CPU set stays
    /// usable and a retry fails the same way instead of reporting the set already loaded.
    /// </summary>
    /// <param name="nativeDir">The installed set's <c>native</c> folder.</param>
    /// <param name="registrar">Where the resolvers go; the tests pass a fake.</param>
    /// <exception cref="InvalidOperationException">The CUDA set was already loaded in this process.</exception>
    /// <exception cref="FileNotFoundException">A library the set needs is missing from <paramref name="nativeDir"/>.</exception>
    public static void UseCudaSet(string nativeDir, IDllImportResolverRegistrar registrar)
    {
        lock (Gate)
        {
            if (_cudaSetUsed)
            {
                throw new InvalidOperationException("The sherpa CUDA native set is already loaded in this process.");
            }

            RequiredPath(nativeDir, OperatingSystem.IsWindows() ? "onnxruntime_providers_cuda.dll" : "libonnxruntime_providers_cuda.so");
            RegisterResolvers(registrar);
            List<string> paths = PreloadOrder(nativeDir);
            IntPtr cApi = LoadAllOrNone(paths);

            Volatile.Write(ref _cApi, cApi);
            Volatile.Write(ref _cudaNativeDir, nativeDir);
            _cudaSetUsed = true;
            LoadedSet = SherpaNativeSet.Cuda;
        }

        LogManifestHead("CUDA", [Path.Combine(nativeDir, "MANIFEST.txt")]);
    }

    /// <summary>Registers the set's resolver for both sherpa-onnx assemblies, in load order, skipping any already done.</summary>
    private static void RegisterResolvers(IDllImportResolverRegistrar registrar)
    {
        RegisterResolver(registrar, typeof(SherpaSttEngine).Assembly);
        RegisterResolver(registrar, typeof(SherpaOnnx.OfflineTts).Assembly);
    }

    private static void RegisterResolver(IDllImportResolverRegistrar registrar, Assembly assembly)
    {
        if (registrar.IsRegistered(assembly))
        {
            return;
        }

        try
        {
            registrar.Register(assembly, Resolve);
        }
        catch (Exception ex)
        {
            Log.FailedToRegisterTheSherpaNative(ex, assembly.GetName().Name);
            throw;
        }
    }

    /// <summary>The set's resolver: the C API comes from the CUDA set once it has loaded, every other library from default probing.</summary>
    private static IntPtr Resolve(string libraryName, Assembly _1, DllImportSearchPath? _2) =>
        (libraryName == CApiLibraryName) ? Volatile.Read(ref _cApi) : IntPtr.Zero;

    /// <summary>
    /// Loads every library in order and returns the sherpa-onnx C API's handle. When a load throws, frees the libraries
    /// already loaded, last first, so no CUDA library is left for the CPU set to bind to by name, and rethrows.
    /// </summary>
    private static IntPtr LoadAllOrNone(List<string> paths)
    {
        List<(string Path, IntPtr Handle)> loaded = [];
        try
        {
            foreach (string path in paths)
            {
                loaded.Add((path, NativeLibrary.Load(path)));
            }
        }
        catch (Exception)
        {
            Log.LoadingTheSherpaCUDANativeSet(loaded.Count);
            FreeInReverse(loaded);
            throw;
        }

        return loaded.Last(l => Path.GetFileNameWithoutExtension(l.Path).EndsWith(CApiLibraryName, StringComparison.Ordinal)).Handle;
    }

    private static void FreeInReverse(List<(string Path, IntPtr Handle)> loaded)
    {
        for (int i = loaded.Count - 1; i >= 0; i--)
        {
            try
            {
                NativeLibrary.Free(loaded[i].Handle);
            }
            catch (Exception ex)
            {
                Log.FailedToFreeAfterAFailed(ex, loaded[i].Path);
            }
        }
    }

    /// <summary>Logs which CPU set the app ships, from its <c>sherpa-native-MANIFEST.txt</c>.</summary>
    public static void LogCpuSet()
    {
        const string ManifestName = "sherpa-native-MANIFEST.txt";
        LogManifestHead(
            "CPU",
            [
                Path.Combine(AppContext.BaseDirectory, ManifestName),
                Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", ManifestName),
            ]
        );
    }

    /// <summary>Every library of the CUDA set in load order, dependencies first.</summary>
    private static List<string> PreloadOrder(string nativeDir)
    {
        if (OperatingSystem.IsWindows())
        {
            return OrderedPaths(
                nativeDir,
                ["cublasLt64_13.dll", "cublas64_13.dll", "cudnn_graph64_9.dll", "cudnn_ops64_9.dll"],
                "cudnn_*64_9.dll",
                ["cudnn64_9.dll", "onnxruntime_providers_shared.dll", "onnxruntime.dll", "sherpa-onnx-c-api.dll"]
            );
        }

        return OrderedPaths(
            nativeDir,
            ["libcudart.so.13", "libcublasLt.so.13", "libcublas.so.13", "libcurand.so.10", "libcudnn_graph.so.9", "libcudnn_ops.so.9"],
            "libcudnn_*.so.9",
            ["libcudnn.so.9", "libonnxruntime_providers_shared.so", "libonnxruntime.so", "libsherpa-onnx-c-api.so"]
        );
    }

    /// <summary>The named libraries before, the globbed cuDNN sub-libraries not already named, then the named libraries after.</summary>
    private static List<string> OrderedPaths(string nativeDir, string[] before, string subLibraryPattern, string[] after)
    {
        List<string> paths = [.. before.Select(name => RequiredPath(nativeDir, name))];
        HashSet<string> named = new(before.Concat(after), StringComparer.OrdinalIgnoreCase);
        paths.AddRange(
            Directory
                .EnumerateFiles(nativeDir, subLibraryPattern)
                .Where(path => !named.Contains(Path.GetFileName(path)))
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
        );
        paths.AddRange(after.Select(name => RequiredPath(nativeDir, name)));
        return paths;
    }

    private static string RequiredPath(string nativeDir, string name)
    {
        string path = Path.Combine(nativeDir, name);
        return File.Exists(path) ? path : throw new FileNotFoundException($"The sherpa CUDA native set lacks {path}; reinstall it.", path);
    }

    /// <summary>Logs the <c>HEAD:</c> line of the first manifest in <paramref name="candidates"/> that exists; never throws.</summary>
    /// <param name="setName">The set's name in the log line.</param>
    /// <param name="candidates">The manifest paths to try, in order.</param>
    public static void LogManifestHead(string setName, string[] candidates)
    {
        foreach (string path in candidates)
        {
            if (!File.Exists(path))
            {
                continue;
            }
            string? head;
            try
            {
                head = File.ReadLines(path).FirstOrDefault(line => line.StartsWith("HEAD:", StringComparison.Ordinal));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.FailedToReadTheSherpaOnnx(ex, setName, path);
                return;
            }
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.SherpaOnnxNativeSetLoaded(setName, head ?? "no HEAD line", path);
            }

            return;
        }

        Log.SherpaOnnxNativeSetHasNo(setName, string.Join(" or ", candidates));
    }
}

internal static partial class SherpaNativeLoaderLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "No sherpa-onnx C API library was found beside the app; Accurate mode is unavailable")]
    internal static partial void NoSherpaOnnxCAPILibrary(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sherpa-onnx native folder {Dir} does not exist; Accurate mode is unavailable")]
    internal static partial void TheSherpaOnnxNativeFolderDoes(this ILogger logger, string dir);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Dir} holds the stock sherpa-onnx native, which has no n-best; Accurate mode runs Fast")]
    internal static partial void HoldsTheStockSherpaOnnxNative(this ILogger logger, string dir);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Speech recognition runs on the CPU: {Reason}")]
    internal static partial void SpeechRecognitionRunsOnTheCPU(this ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Speech recognition runs on the GPU again")]
    internal static partial void SpeechRecognitionRunsOnTheGPU(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to register the sherpa-native resolver for {Assembly}")]
    internal static partial void FailedToRegisterTheSherpaNative(this ILogger logger, Exception ex, string? assembly);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading the sherpa CUDA native set failed after {Count} libraries; freeing them")]
    internal static partial void LoadingTheSherpaCUDANativeSet(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to free {Path} after a failed sherpa CUDA load")]
    internal static partial void FailedToFreeAfterAFailed(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to read the sherpa-onnx {Set} native set's manifest at {Path}")]
    internal static partial void FailedToReadTheSherpaOnnx(this ILogger logger, Exception ex, string set, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "sherpa-onnx {Set} native set loaded: {Head} ({Path})")]
    internal static partial void SherpaOnnxNativeSetLoaded(this ILogger logger, string set, string head, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "sherpa-onnx {Set} native set has no manifest at {Paths}")]
    internal static partial void SherpaOnnxNativeSetHasNo(this ILogger logger, string set, string paths);
}
