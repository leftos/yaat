using System.Formats.Tar;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using SharpCompress.Compressors.BZip2;
using Yaat.Client.Logging;
using Yaat.Sim;
using SharpCompressionMode = SharpCompress.Compressors.CompressionMode;

namespace Yaat.Client.Services;

/// <summary>
/// Downloads and installs the Piper LibriTTS-R voice pack used by solo-training pilot TTS.
/// The archive is kept outside the app install directory so Velopack upgrades do not remove it.
/// Observable state mirrors the speech model and CUDA installer flows in Settings.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Reliability",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "A download may outlive the window that started it; disposing the lock on close would break a running install."
)]
public sealed partial class PiperVoiceInstaller : ObservableObject
{
    private static readonly ILogger Log = AppLog.CreateLogger<PiperVoiceInstaller>();

    public const string VoiceName = "Piper LibriTTS-R medium";
    public const long ApproxDownloadBytes = 75L * 1024 * 1024;
    public const long ApproxDiskBytes = 340L * 1024 * 1024;

    private const string ArchiveFileName = "vits-piper-en_US-libritts_r-medium.tar.bz2";
    private const string DownloadUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/vits-piper-en_US-libritts_r-medium.tar.bz2";
    private const string PartialDirName = ".partial-piper-voice";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public PiperVoiceInstaller(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        _isInstalled = IsInstalledOnDisk();
        _statusMessage = _isInstalled
            ? "Ready"
            : $"Not downloaded (~{ApproxDownloadBytes / (1024 * 1024)} MB download, ~{ApproxDiskBytes / (1024 * 1024)} MB on disk)";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    [NotifyPropertyChangedFor(nameof(CanUninstall))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    [NotifyPropertyChangedFor(nameof(CanUninstall))]
    private bool _isBusy;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _statusMessage = "";

    public bool CanInstall => !IsInstalled && !IsBusy;

    public bool CanUninstall => IsInstalled && !IsBusy;

    public static bool IsInstalledOnDisk() => PilotVoicePack.IsComplete(PilotVoicePack.InstallRoot);

    public async Task InstallAsync(CancellationToken ct)
    {
        if (!_lock.Wait(0, CancellationToken.None))
        {
            throw new InvalidOperationException("Voice pack install already in progress.");
        }

        try
        {
            IsBusy = true;
            Progress = 0;
            StatusMessage = "Preparing...";
            await RunInstallAsync(ct).ConfigureAwait(false);
            IsInstalled = IsInstalledOnDisk();
            StatusMessage = IsInstalled ? "Ready" : "Could not install the voice pack: it is incomplete. Download it again.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Cancelled.";
            SafeDeletePartial();
            throw;
        }
        catch (Exception ex)
        {
            Log.PiperVoicePackInstallFailed(ex);
            StatusMessage = $"Could not install the voice pack: {ex.Message.TrimEnd('.')}.";
            SafeDeletePartial();
            throw;
        }
        finally
        {
            IsBusy = false;
            _lock.Release();
        }
    }

    public void Uninstall()
    {
        if (!_lock.Wait(0, CancellationToken.None))
        {
            throw new InvalidOperationException("Install in progress; cannot uninstall.");
        }

        try
        {
            if (Directory.Exists(PilotVoicePack.InstallRoot))
            {
                Directory.Delete(PilotVoicePack.InstallRoot, recursive: true);
                if (Log.IsEnabled(LogLevel.Information))
                {
                    Log.RemovedPiperVoicePackAt(PilotVoicePack.InstallRoot);
                }
            }

            IsInstalled = false;
            Progress = 0;
            StatusMessage = "Removed.";
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task RunInstallAsync(CancellationToken ct)
    {
        SafeDeletePartial();
        string partialRoot = Path.Combine(YaatPaths.Combine("voices"), PartialDirName);
        string archivePath = Path.Combine(partialRoot, ArchiveFileName);
        Directory.CreateDirectory(partialRoot);

        StatusMessage = "Downloading Piper voice pack…";
        await DownloadArchiveAsync(archivePath, ct).ConfigureAwait(false);

        StatusMessage = "Extracting Piper voice pack…";
        SetProgress(0.82);
        await Task.Run(() => ExtractArchive(archivePath, partialRoot, ct), ct).ConfigureAwait(false);
        SetProgress(0.95);

        string extractedVoiceDir =
            Directory.EnumerateDirectories(partialRoot, PilotVoicePack.DirectoryName, SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new DirectoryNotFoundException($"{PilotVoicePack.DirectoryName} missing from downloaded archive.");
        if (!PilotVoicePack.IsComplete(extractedVoiceDir))
        {
            throw new InvalidDataException("Downloaded voice pack is missing required Piper files.");
        }

        MaterializeFromPartial(extractedVoiceDir);
        SafeDeletePartial();
        SetProgress(1.00);
    }

    private async Task DownloadArchiveAsync(string archivePath, CancellationToken ct)
    {
        Log.DownloadingPiperVoicePackFrom(DownloadUrl);
        using HttpResponseMessage response = await _http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? total = response.Content.Headers.ContentLength;
        using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using FileStream file = File.Create(archivePath);

        long bytesRead = 0;
        byte[] buffer = new byte[128 * 1024];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            bytesRead += read;
            if (total.HasValue && total.Value > 0)
            {
                double fraction = (double)bytesRead / total.Value;
                SetProgress(0.80 * fraction);
                StatusMessage = $"Downloading {fraction * 100:F0}% ({bytesRead / (1024 * 1024)} / {total.Value / (1024 * 1024)} MB)";
            }
            else
            {
                StatusMessage = $"Downloading {bytesRead / (1024 * 1024)} MB";
            }
        }
    }

    private static void ExtractArchive(string archivePath, string destRoot, CancellationToken ct)
    {
        using FileStream file = File.OpenRead(archivePath);
        using var bzip = BZip2Stream.Create(file, SharpCompressionMode.Decompress, decompressConcatenated: false, leaveOpen: false);
        TarFile.ExtractToDirectory(bzip, destRoot, overwriteFiles: true);
        ct.ThrowIfCancellationRequested();
    }

    private static void MaterializeFromPartial(string extractedVoiceDir)
    {
        if (Directory.Exists(PilotVoicePack.InstallRoot))
        {
            Directory.Delete(PilotVoicePack.InstallRoot, recursive: true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(PilotVoicePack.InstallRoot)!);
        Directory.Move(extractedVoiceDir, PilotVoicePack.InstallRoot);
    }

    private static void SafeDeletePartial()
    {
        string partialRoot = Path.Combine(YaatPaths.Combine("voices"), PartialDirName);
        if (!Directory.Exists(partialRoot))
        {
            return;
        }

        try
        {
            Directory.Delete(partialRoot, recursive: true);
        }
        catch (Exception ex)
        {
            Log.FailedToCleanPartialPiperVoice(ex, partialRoot);
        }
    }

    private void SetProgress(double value) => Progress = Math.Round(Math.Clamp(value, 0.0, 1.0), 3);
}

internal static partial class PiperVoiceInstallerLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Piper voice pack install failed")]
    internal static partial void PiperVoicePackInstallFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed Piper voice pack at {Root}")]
    internal static partial void RemovedPiperVoicePackAt(this ILogger logger, string root);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading Piper voice pack from {Url}")]
    internal static partial void DownloadingPiperVoicePackFrom(this ILogger logger, string url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to clean partial Piper voice install dir at {Path}")]
    internal static partial void FailedToCleanPartialPiperVoice(this ILogger logger, Exception ex, string path);
}
