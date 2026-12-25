using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Authoring;

/// <summary>What <see cref="YaatCheckout.Validate"/> found in a folder.</summary>
/// <param name="IsCheckout">Whether the folder is a YAAT source checkout.</param>
/// <param name="ArtccsFolder">The checkout's <c>src/Yaat.Sim/Data/ARTCCs</c> folder, or null when it is not a checkout.</param>
/// <param name="Problem">Why the folder is not a checkout, or null when it is one.</param>
public sealed record YaatCheckoutCheck(bool IsCheckout, string? ArtccsFolder, string? Problem);

/// <summary>
/// Tells a YAAT source checkout (a clone or a worktree of the yaat repository) from any other folder, for the editors that
/// write the ARTCC data files a pull request carries. A checkout holds <c>yaat.slnx</c> at its root and the ARTCC data
/// folder <c>src/Yaat.Sim/Data/ARTCCs</c> with at least one ARTCC folder in it. No <c>.git</c> is required: a worktree's
/// <c>.git</c> is a file, and an exported tree has none.
/// </summary>
public static class YaatCheckout
{
    /// <summary>The solution file a checkout's root holds.</summary>
    public const string SolutionFileName = "yaat.slnx";

    /// <summary>The ARTCC data folder, relative to the checkout's root, with forward slashes.</summary>
    public const string ArtccsRelativePath = "src/Yaat.Sim/Data/ARTCCs";

    private static readonly ILogger Log = SimLog.CreateLogger("YaatCheckout");

    /// <summary>Checks whether <paramref name="folder"/> is a YAAT source checkout.</summary>
    /// <param name="folder">The folder to check, or null or blank for none.</param>
    /// <returns>The verdict, with the ARTCC data folder of a checkout or the problem with anything else.</returns>
    public static YaatCheckoutCheck Validate(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return NotACheckout("No folder is chosen.");
        }

        string root = folder.Trim();
        if (!Directory.Exists(root))
        {
            return NotACheckout($"The folder {root} does not exist.");
        }

        if (!File.Exists(Path.Combine(root, SolutionFileName)))
        {
            return NotACheckout($"{root} holds no {SolutionFileName}: it is not a YAAT source checkout.");
        }

        string artccs = Path.GetFullPath(Path.Combine(root, ArtccsRelativePath));
        try
        {
            if ((!Directory.Exists(artccs)) || (!Directory.EnumerateDirectories(artccs).Any()))
            {
                return NotACheckout($"{root} has no ARTCC folders under {ArtccsRelativePath}: it is not a YAAT source checkout.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.ReadingTheCheckoutFolderFailed(ex, root);

            return NotACheckout($"Reading {root} failed: {ex.Message}");
        }

        return new YaatCheckoutCheck(true, artccs, null);
    }

    private static YaatCheckoutCheck NotACheckout(string problem) => new(false, null, problem);
}

internal static partial class YaatCheckoutLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the checkout folder {Folder} failed")]
    internal static partial void ReadingTheCheckoutFolderFailed(this ILogger logger, Exception ex, string folder);
}
