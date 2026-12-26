using Microsoft.Extensions.Logging;
using Velopack;
using Velopack.Sources;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>
/// How an update check ended. The startup check ignores everything but
/// <see cref="UpdateAvailable"/>; a user-invoked check reports each case.
/// </summary>
public enum UpdateCheckOutcome
{
    /// <summary>A newer release is ready to download.</summary>
    UpdateAvailable,

    /// <summary>This build is the newest release on its channel.</summary>
    UpToDate,

    /// <summary>Running portable or from source, so Velopack has no install to update.</summary>
    NotInstalled,

    /// <summary>The check threw — offline, GitHub unreachable, or unreadable release metadata.</summary>
    Failed,
}

/// <summary>
/// Result of an update check. <see cref="Update"/> is non-null only for
/// <see cref="UpdateCheckOutcome.UpdateAvailable"/>, <see cref="ErrorMessage"/> only for
/// <see cref="UpdateCheckOutcome.Failed"/>.
/// </summary>
public sealed record UpdateCheckResult(UpdateCheckOutcome Outcome, UpdateInfo? Update, string? ErrorMessage)
{
    public static UpdateCheckResult Available(UpdateInfo update) => new(UpdateCheckOutcome.UpdateAvailable, update, null);

    public static UpdateCheckResult UpToDate() => new(UpdateCheckOutcome.UpToDate, null, null);

    public static UpdateCheckResult NotInstalled() => new(UpdateCheckOutcome.NotInstalled, null, null);

    public static UpdateCheckResult Failed(string error) => new(UpdateCheckOutcome.Failed, null, error);
}

/// <summary>
/// Checks for app updates via GitHub Releases using Velopack.
/// </summary>
public sealed class UpdateService
{
    private static readonly ILogger Log = AppLog.CreateLogger("UpdateService");

    private readonly UpdateManager _updateManager;

    /// <summary>
    /// Constructs an updater that reads release metadata from leftos/yaat releases.
    /// Pass an explicit channel for apps packed with a non-default Velopack channel;
    /// pass null to use the platform default channel ("win"/"osx"/"linux").
    /// </summary>
    public UpdateService(string? channel)
    {
        var source = new GithubSource("https://github.com/leftos/yaat", accessToken: null, prerelease: true);
        UpdateOptions? options = channel is null ? null : new UpdateOptions { ExplicitChannel = channel };
        _updateManager = new UpdateManager(source, options);
    }

    public bool IsInstalled => _updateManager.IsInstalled;

    public string? CurrentVersion => _updateManager.IsInstalled ? _updateManager.CurrentVersion?.ToString() : null;

    public async Task<UpdateCheckResult> CheckForUpdateAsync()
    {
        if (!_updateManager.IsInstalled)
        {
            Log.AppIsNotInstalledViaVelopack();
            return UpdateCheckResult.NotInstalled();
        }

        try
        {
            UpdateInfo? update = await _updateManager.CheckForUpdatesAsync();
            if (update is null)
            {
                Log.NoUpdatesAvailable();
                return UpdateCheckResult.UpToDate();
            }

            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.UpdateAvailable(update.TargetFullRelease.Version);
            }
            return UpdateCheckResult.Available(update);
        }
        catch (Exception ex)
        {
            Log.FailedToCheckForUpdates(ex);
            return UpdateCheckResult.Failed(ex.Message);
        }
    }

    public async Task DownloadUpdateAsync(UpdateInfo info, Action<int> progress)
    {
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.DownloadingUpdate(info.TargetFullRelease.Version);
        }

        await _updateManager.DownloadUpdatesAsync(info, progress);
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.DownloadCompleteFor(info.TargetFullRelease.Version);
        }
    }

    public void ApplyUpdateAndRestart(UpdateInfo info)
    {
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.ApplyingUpdateAndRestarting(info.TargetFullRelease.Version);
        }

        _updateManager.ApplyUpdatesAndRestart(info);
    }
}

internal static partial class UpdateServiceLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "App is not installed via Velopack — skipping update check")]
    internal static partial void AppIsNotInstalledViaVelopack(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "No updates available")]
    internal static partial void NoUpdatesAvailable(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update available: {Version}")]
    internal static partial void UpdateAvailable(this ILogger logger, SemanticVersion version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to check for updates")]
    internal static partial void FailedToCheckForUpdates(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading update {Version}")]
    internal static partial void DownloadingUpdate(this ILogger logger, SemanticVersion version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Download complete for {Version}")]
    internal static partial void DownloadCompleteFor(this ILogger logger, SemanticVersion version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying update {Version} and restarting")]
    internal static partial void ApplyingUpdateAndRestarting(this ILogger logger, SemanticVersion version);
}
