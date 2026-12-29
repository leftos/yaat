using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data;

/// <summary>
/// Writes a file of the cache that several processes share. The content goes to a temporary file of the call's own beside
/// the target, which then replaces the target, so a reader sees the old content or the new one, never half a file, and two
/// writers never hold the same file open.
/// </summary>
internal static class CacheFile
{
    private const int MaxMoveAttempts = 8;

    // A held target is often free within a few milliseconds; the steps (25, 50, ... ms) add up to about 0.7 s.
    private static readonly TimeSpan MoveRetryStep = TimeSpan.FromMilliseconds(25);

    private static int _temporaryFileCount;

    /// <summary>Writes <paramref name="text"/> over <paramref name="path"/> as UTF-8 without a byte order mark.</summary>
    /// <param name="path">The file to create or replace; its folder must exist.</param>
    /// <param name="text">The whole new content.</param>
    /// <param name="log">Logs each retry of a refused move.</param>
    /// <param name="cancellationToken">Cancels the write and the waits between tries.</param>
    /// <returns>False when the target stayed held open through every try; the old content is then kept.</returns>
    /// <exception cref="IOException">The temporary file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder cannot be written.</exception>
    internal static Task<bool> WriteTextAsync(string path, string text, ILogger log, CancellationToken cancellationToken) =>
        WriteTextAsync(path, text, Task.Delay, log, cancellationToken);

    /// <summary>
    /// As the overload without <paramref name="pause"/>, with the wait between two tries given: it receives the time to wait.
    /// </summary>
    internal static Task<bool> WriteTextAsync(
        string path,
        string text,
        Func<TimeSpan, CancellationToken, Task> pause,
        ILogger log,
        CancellationToken cancellationToken
    ) => WriteAsync(path, temporaryPath => File.WriteAllTextAsync(temporaryPath, text, cancellationToken), pause, log, cancellationToken);

    /// <summary>Writes <paramref name="bytes"/> over <paramref name="path"/>; otherwise as the text write.</summary>
    internal static Task<bool> WriteBytesAsync(string path, byte[] bytes, ILogger log, CancellationToken cancellationToken) =>
        WriteAsync(path, temporaryPath => File.WriteAllBytesAsync(temporaryPath, bytes, cancellationToken), Task.Delay, log, cancellationToken);

    /// <summary>The error a caller reports or throws when a write returned false.</summary>
    internal static IOException HeldOpen(string path) => new($"Could not replace {path}: it stayed held open through every try.");

    private static async Task<bool> WriteAsync(
        string path,
        Func<string, Task> writeTemporaryFile,
        Func<TimeSpan, CancellationToken, Task> pause,
        ILogger log,
        CancellationToken cancellationToken
    )
    {
        string temporaryPath = $"{path}.{Environment.ProcessId}.{Interlocked.Increment(ref _temporaryFileCount)}.tmp";
        try
        {
            await writeTemporaryFile(temporaryPath).ConfigureAwait(false);
            return await TryReplaceAsync(temporaryPath, path, pause, log, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DeleteTemporaryFile(temporaryPath, log);
        }
    }

    private static async Task<bool> TryReplaceAsync(
        string temporaryPath,
        string path,
        Func<TimeSpan, CancellationToken, Task> pause,
        ILogger log,
        CancellationToken cancellationToken
    )
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporaryPath, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (attempt >= MaxMoveAttempts)
                {
                    log.GaveUpReplacingTheCacheFile(ex, path, attempt);
                    return false;
                }

                log.ReplacingFailedOnAttemptRetrying(ex, path, attempt);
                await pause(MoveRetryStep * attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // A temporary file left behind is logged, never thrown: it must not replace the outcome of the write.
    private static void DeleteTemporaryFile(string temporaryPath, ILogger log)
    {
        try
        {
            File.Delete(temporaryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.CouldNotDeleteTheCacheTemporaryFile(ex, temporaryPath);
        }
    }
}

internal static partial class CacheFileLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Replacing {Path} failed on attempt {Attempt}; retrying")]
    internal static partial void ReplacingFailedOnAttemptRetrying(this ILogger logger, Exception ex, string path, int attempt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Replacing {Path} failed on attempt {Attempt}; giving up")]
    internal static partial void GaveUpReplacingTheCacheFile(this ILogger logger, Exception ex, string path, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the temporary file {Path}")]
    internal static partial void CouldNotDeleteTheCacheTemporaryFile(this ILogger logger, Exception ex, string path);
}
