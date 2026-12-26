using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>What the Settings window's Apply did with the Scope files an import staged.</summary>
/// <param name="Written">The relative paths written, in the order staged.</param>
/// <param name="Failures">Each refused write, naming its file and the reason.</param>
public sealed record ScopeImportApplied(IReadOnlyList<string> Written, IReadOnlyList<string> Failures);

/// <summary>
/// The Scope's files as the Settings window would leave them: an import opened from Settings writes here, and each write
/// is staged in the window like a favorites import (<see cref="SettingsViewModel.StageFavoritesWrite"/>), so Apply or OK
/// writes it to the Scope's own files and Cancel drops it. Reads see the staged bytes over the Scope's own, so a second
/// import and an export from the window see the first import. A write Apply cannot make is logged and reported to the
/// window (<see cref="SettingsViewModel.TakeAppliedScopeImport"/>); the others still land.
/// </summary>
/// <param name="live">The Scope's own files, which Apply writes.</param>
/// <param name="settings">The open Settings window, which stages each write until Apply.</param>
public sealed class StagedScopeFiles(IScopeSettingsFiles live, SettingsViewModel settings) : IScopeSettingsFiles
{
    private static readonly ILogger Log = AppLog.CreateLogger<StagedScopeFiles>();

    private readonly Dictionary<string, byte[]> _staged = new(StringComparer.OrdinalIgnoreCase);

    public int FileVersion => live.FileVersion;

    public IReadOnlyList<string> ListFiles()
    {
        var paths = new SortedSet<string>(live.ListFiles(), StringComparer.Ordinal);
        paths.UnionWith(_staged.Keys);
        return [.. paths];
    }

    public byte[]? ReadFile(string relativePath) => _staged.TryGetValue(relativePath, out byte[]? staged) ? staged : live.ReadFile(relativePath);

    public void WriteFile(string relativePath, byte[] content)
    {
        if (!live.AcceptsPath(relativePath))
        {
            throw new ArgumentException($"'{relativePath}' is not a file the Scope keeps.", nameof(relativePath));
        }

        if (!ScopeBundleFiles.IsJsonObject(content))
        {
            throw new InvalidDataException($"'{relativePath}' is not a Scope file: it is not a JSON object.");
        }

        byte[] copy = [.. content];
        _staged[relativePath] = copy;
        settings.StageFavoritesWrite(_ => WriteLive(relativePath, copy));
    }

    public bool AcceptsPath(string relativePath) => live.AcceptsPath(relativePath);

    public bool TryNormalizeSetName(string? name, [NotNullWhen(true)] out string? normalized) => live.TryNormalizeSetName(name, out normalized);

    private void WriteLive(string relativePath, byte[] content)
    {
        try
        {
            live.WriteFile(relativePath, content);
            settings.NoteScopeImportApplied(relativePath, failure: null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.ApplyingTheImportedScopeFileFrom(ex, relativePath);
            settings.NoteScopeImportApplied(relativePath, $"'{relativePath}' could not be written: {ex.Message}");
        }
    }
}

internal static partial class StagedScopeFilesLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Applying the imported Scope file {Path} from Settings failed")]
    internal static partial void ApplyingTheImportedScopeFileFrom(this ILogger logger, Exception ex, string path);
}
