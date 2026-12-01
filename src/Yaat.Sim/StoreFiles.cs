using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim;

/// <summary>
/// File primitives shared by every writer of the library — the scenario store, the ARTCC list, the downloader, the airport
/// map and the sidecars: an atomic whole-file write and the id rule every file and folder name of the store follows. They
/// live in the root namespace so every layer of the library shares them without depending on one another.
/// </summary>
internal static partial class StoreFiles
{
    private const int MaxMoveAttempts = 8;

    // A just-written target is often held for a few milliseconds by a scan; the steps (25, 50, ... ms) add up to about 0.7 s.
    private const int MoveRetryStepMs = 25;

    private static readonly ILogger Log = SimLog.CreateLogger("StoreFiles");

    /// <summary>
    /// Whether <paramref name="id"/> is a valid scenario or ARTCC id: letters, digits, '_' and '-' only, and not a
    /// Windows reserved device name (CON, PRN, AUX, NUL, COM1-9, LPT1-9, any case).
    /// </summary>
    /// <param name="id">The id to check.</param>
    /// <returns>True when the id can name a file or folder of the store.</returns>
    internal static bool IsValidId(string? id) => (id is not null) && IdPattern().IsMatch(id) && !ReservedNamePattern().IsMatch(id);

    /// <summary>
    /// Writes <paramref name="text"/> to <paramref name="path"/> as UTF-8 without a byte order mark: first to
    /// <c>{path}.{guid}.tmp</c> beside it, then moved over the target, so no reader sees a half-written file.
    /// </summary>
    /// <remarks>
    /// A reader sees the old file or the new one. The replacing move is retried with a growing wait (about 0.7 s in all)
    /// while a scan or another process holds the target open, and the temp file is deleted whatever happens. A bare file
    /// name is taken relative to the current directory.
    /// </remarks>
    /// <param name="path">The file to create or replace; its folder is created when it is missing.</param>
    /// <param name="text">The whole new content.</param>
    /// <exception cref="IOException">The target stayed locked through every attempt, or the temp file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The target or its folder cannot be written.</exception>
    internal static void WriteAtomically(string path, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(text);
        string? folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        string tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmpPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            ReplaceWithRetry(tmpPath, path);
        }
        finally
        {
            DeleteTemp(tmpPath);
        }
    }

    private static void ReplaceWithRetry(string tmpPath, string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tmpPath, path, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException) && (attempt < MaxMoveAttempts))
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.LogDebug(ex, "Replacing {Path} failed on attempt {Attempt}; retrying", path, attempt);
                }

                Thread.Sleep(MoveRetryStepMs * attempt);
            }
        }
    }

    // A temp file left behind is logged, never thrown: it must not replace the error that left it.
    private static void DeleteTemp(string tmpPath)
    {
        try
        {
            if (File.Exists(tmpPath))
            {
                File.Delete(tmpPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Could not delete the temporary file {Path}", tmpPath);
            }
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]+\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedNamePattern();
}
