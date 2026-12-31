using Microsoft.Extensions.Logging;

namespace Yaat.Client.Services;

/// <summary>
/// Removes the <c>cuda13</c> backend folder an earlier YAAT downloaded for a library it no longer uses, so its
/// hundreds of megabytes do not stay on the user's disk.
/// </summary>
public static class RetiredBackendCleanup
{
    private const string RetiredFolderName = "cuda13";

    /// <summary>
    /// Deletes the retired folder under <paramref name="backendsRoot"/>. A folder that is a link loses only the link, so
    /// nothing outside the backends root is deleted. A failure is logged and left for the next call, never thrown.
    /// </summary>
    /// <param name="backendsRoot">The folder holding the downloaded backends; it need not exist.</param>
    /// <param name="log">Where the removal or its failure is recorded.</param>
    public static void Remove(string backendsRoot, ILogger log)
    {
        string path = Path.Combine(backendsRoot, RetiredFolderName);
        try
        {
            DirectoryInfo folder = new(path);
            if (!folder.Exists)
            {
                return;
            }

            bool isLink = folder.Attributes.HasFlag(FileAttributes.ReparsePoint);
            folder.Delete(recursive: !isLink);
            log.RemovedTheRetiredBackendFolder(path);
        }
        catch (Exception ex)
        {
            log.CouldNotRemoveTheRetiredBackendFolder(ex, path);
        }
    }
}

internal static partial class RetiredBackendCleanupLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the retired CUDA 13 backend folder {Path}")]
    internal static partial void RemovedTheRetiredBackendFolder(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not remove the retired CUDA 13 backend folder {Path}; the next start tries again")]
    internal static partial void CouldNotRemoveTheRetiredBackendFolder(this ILogger logger, Exception ex, string path);
}
