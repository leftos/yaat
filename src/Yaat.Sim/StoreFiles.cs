using System.Diagnostics.CodeAnalysis;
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
    /// Whether <paramref name="id"/> is a valid scenario or profile id: letters, digits, '_' and '-' only, and not a
    /// Windows reserved device name (CON, PRN, AUX, NUL, COM1-9, LPT1-9, any case). An ARTCC folder id is stricter; see
    /// <see cref="IsValidArtccId"/>.
    /// </summary>
    /// <param name="id">The id to check.</param>
    /// <returns>True when the id can name a file of the store.</returns>
    internal static bool IsValidId([NotNullWhen(true)] string? id) =>
        (id is not null) && IdPattern().IsMatch(id) && !ReservedNamePattern().IsMatch(id);

    /// <summary>
    /// Whether <paramref name="id"/> is a valid ARTCC id: a valid id that does not start with '_', because the store keeps
    /// its own folders, such as <c>_backups</c>, beside the ARTCC folders.
    /// </summary>
    /// <param name="id">The id to check.</param>
    /// <returns>True when the id can name an ARTCC folder of the store.</returns>
    internal static bool IsValidArtccId(string? id) => (IsValidId(id)) && (id[0] != '_');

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
        WriteBytesAtomically(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="path"/> as they are: first to <c>{path}.{guid}.tmp</c> beside it,
    /// then moved over the target, so no reader sees a half-written file.
    /// </summary>
    /// <remarks>As the text overload: the move is retried while the target is held, and the temp file is always deleted.</remarks>
    /// <param name="path">The file to create or replace; its folder is created when it is missing.</param>
    /// <param name="bytes">The whole new content.</param>
    /// <exception cref="IOException">The target stayed locked through every attempt, or the temp file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The target or its folder cannot be written.</exception>
    internal static void WriteBytesAtomically(string path, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(bytes);
        string? folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        string tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tmpPath, bytes);
            ReplaceWithRetry(tmpPath, path);
        }
        finally
        {
            DeleteTemp(tmpPath);
        }
    }

    /// <summary>
    /// Creates <paramref name="path"/> holding <paramref name="text"/> as UTF-8 without a byte order mark, only when no file
    /// is there: first to <c>{path}.{guid}.tmp</c> beside it, then moved to the target without replacing, so no reader sees
    /// a half-written file and a file that appeared meanwhile is never overwritten.
    /// </summary>
    /// <remarks>The move is tried once; the temp file is deleted whatever happens.</remarks>
    /// <param name="path">The file to create; its folder is created when it is missing.</param>
    /// <param name="text">The whole content.</param>
    /// <returns>True when the file was created; false when a file was already there, which is left untouched.</returns>
    /// <exception cref="IOException">The temp file could not be written, or the move failed for another reason.</exception>
    /// <exception cref="UnauthorizedAccessException">The target's folder cannot be written.</exception>
    internal static bool TryCreateAtomically(string path, string text)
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
            File.Move(tmpPath, path, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
        finally
        {
            DeleteTemp(tmpPath);
        }
    }

    /// <summary>
    /// Copies <paramref name="source"/> over <paramref name="path"/> byte for byte: first to <c>{path}.{guid}.tmp</c>
    /// beside it, then moved over the target, so no reader sees a half-written file.
    /// </summary>
    /// <remarks>
    /// A reader sees the old file or the new one. The replacing move is retried with a growing wait (about 0.7 s in all)
    /// while a scan or another process holds the target open, and the temp file is deleted whatever happens.
    /// </remarks>
    /// <param name="source">The file to copy; it is never modified.</param>
    /// <param name="path">The file to create or replace; its folder is created when it is missing.</param>
    /// <exception cref="IOException">The target stayed locked through every attempt, or the copy could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The target or its folder cannot be written.</exception>
    internal static void CopyAtomically(string source, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(path);
        string? folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        string tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(source, tmpPath, overwrite: false);
            File.SetAttributes(tmpPath, FileAttributes.Normal);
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
                Log.ReplacingFailedOnAttemptRetrying(ex, path, attempt);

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
            Log.CouldNotDeleteTheTemporaryFile(ex, tmpPath);
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]+\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedNamePattern();
}

internal static partial class StoreFilesLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Replacing {Path} failed on attempt {Attempt}; retrying")]
    internal static partial void ReplacingFailedOnAttemptRetrying(this ILogger logger, Exception ex, string path, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the temporary file {Path}")]
    internal static partial void CouldNotDeleteTheTemporaryFile(this ILogger logger, Exception ex, string path);
}
