using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yaat.Client.Services;

/// <summary>
/// The YAAT Scope's files as a settings bundle carries them: the pref sets (<c>prefsets/&lt;facility&gt;.json</c>) and every
/// saved state, per student position (<c>current-position/&lt;CALLSIGN&gt;.json</c>, extra window n as
/// <c>&lt;CALLSIGN&gt;#n.json</c>) and per scenario (<c>current-scenario/&lt;id&gt;.json</c>). Paths are relative to the Scope's
/// folder with <c>/</c> between the folder and the file name. The Scope's store implements it, so every write goes through
/// the store's own backup and refusal rules.
/// </summary>
public interface IScopeSettingsFiles
{
    /// <summary>Every file the bundle carries, as relative paths in ordinal order; never a <c>.bak</c> backup.</summary>
    IReadOnlyList<string> ListFiles();

    /// <summary>The file's bytes, or null when it does not exist.</summary>
    /// <param name="relativePath">A path <see cref="AcceptsPath"/> takes.</param>
    /// <exception cref="ArgumentException">The store does not take the path.</exception>
    byte[]? ReadFile(string relativePath);

    /// <summary>Replaces the file's bytes with <paramref name="content"/>, creating it when missing.</summary>
    /// <param name="relativePath">A path <see cref="AcceptsPath"/> takes.</param>
    /// <param name="content">The file's new bytes: a JSON object.</param>
    /// <exception cref="ArgumentException">The store does not take the path.</exception>
    /// <exception cref="InvalidDataException">The content is not a JSON object.</exception>
    /// <exception cref="IOException">The file cannot be written, or writing it would lose what the store cannot back up.</exception>
    void WriteFile(string relativePath, byte[] content);

    /// <summary>Whether the store keeps a file under the path: a name it reads, in one of the three folders.</summary>
    /// <param name="relativePath">The path to check.</param>
    bool AcceptsPath(string relativePath);

    /// <summary>True with the stored (uppercase) form when <paramref name="name"/> can name a pref set; false with null otherwise.</summary>
    /// <param name="name">The name to check.</param>
    /// <param name="normalized">The name as the store keeps it, or null when refused.</param>
    bool TryNormalizeSetName(string? name, [NotNullWhen(true)] out string? normalized);

    /// <summary>The file format version this build writes; a pref-sets file of a newer one is not merged.</summary>
    int FileVersion { get; }
}

/// <summary>Packs the Scope's files into the bundle's Scope entry, and says which entry paths an import may write.</summary>
public static class ScopeBundleFiles
{
    /// <summary>The folder of the per-facility pref sets.</summary>
    public const string PrefSetsFolder = "prefsets";

    /// <summary>The folder of the saved state per student position.</summary>
    public const string PositionFolder = "current-position";

    /// <summary>The folder of the saved state per scenario.</summary>
    public const string ScenarioFolder = "current-scenario";

    /// <summary>The Scope entry's file name inside a bundle.</summary>
    public const string EntryFileName = "scope.zip";

    /// <summary>The three folders a Scope entry may hold files in.</summary>
    public static IReadOnlyList<string> Folders { get; } = [PrefSetsFolder, PositionFolder, ScenarioFolder];

    /// <summary>Whether <paramref name="files"/> holds at least one file a bundle would carry.</summary>
    /// <param name="files">The Scope's files, or null where the host has none.</param>
    public static bool HasFiles(IScopeSettingsFiles? files) => (files is not null) && (files.ListFiles().Count > 0);

    /// <summary>Whether <paramref name="content"/> parses as one JSON object with no duplicate name, as every Scope file must.</summary>
    /// <param name="content">The file's bytes.</param>
    public static bool IsJsonObject(byte[] content) => TryParseObject(content) is not null;

    /// <summary>
    /// The bytes as one JSON object; null when they are not valid JSON, not an object, or name a property twice.
    /// </summary>
    /// <param name="content">The file's bytes.</param>
    public static JsonObject? TryParseObject(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content);
            if (JsonNode.Parse(stream) is not JsonObject root)
            {
                return null;
            }

            // The object builds its property map lazily, and a duplicate name throws only then, so it is built here.
            _ = root.Count;
            return root;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether the path is a facility's pref-sets file rather than a saved state.</summary>
    /// <param name="relativePath">A path <see cref="PathProblem"/> accepts.</param>
    public static bool IsPrefSetsPath(string relativePath) => relativePath.StartsWith(PrefSetsFolder + "/", StringComparison.Ordinal);

    /// <summary>
    /// Every file the Scope holds, each under its relative path, as a nested zip; a path that fails <see cref="PathProblem"/>
    /// is left out.
    /// </summary>
    /// <param name="files">The Scope's files.</param>
    public static SettingsBundleEntry Pack(IScopeSettingsFiles files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string path in files.ListFiles().Where(p => PathProblem(p) is null))
            {
                if (files.ReadFile(path) is not { } content)
                {
                    continue;
                }

                using Stream stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
                stream.Write(content);
            }
        }

        return new SettingsBundleEntry(SettingsItemType.Scope, SettingsBundleFormats.ScopeFilesZip, EntryFileName, buffer.ToArray());
    }

    /// <summary>
    /// Why an import may not write an entry at <paramref name="path"/>, in words; null when the path is a <c>.json</c> file
    /// directly under one of the three folders. An absolute path, a <c>..</c> segment, a deeper or other folder, and any other
    /// extension (a <c>.bak</c> backup among them) are refused.
    /// </summary>
    /// <param name="path">The entry's path inside the Scope entry.</param>
    public static string? PathProblem(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "it has no name";
        }

        if (IsAbsolute(path))
        {
            return "it is an absolute path";
        }

        string[] segments = path.Split('/', '\\');
        if (segments.Contains("..", StringComparer.Ordinal))
        {
            return "it climbs out of the Scope folder with '..'";
        }

        if (!IsDirectlyUnderAFolder(path, segments))
        {
            return "it is not directly under prefsets/, current-position/ or current-scenario/";
        }

        return segments[1].EndsWith(".json", StringComparison.Ordinal) ? null : "it is not a .json file";
    }

    private static bool IsAbsolute(string path) =>
        path.StartsWith('/') || path.StartsWith('\\') || path.Contains(':', StringComparison.Ordinal) || Path.IsPathRooted(path);

    private static bool IsDirectlyUnderAFolder(string path, string[] segments) =>
        (segments.Length == 2) && !path.Contains('\\', StringComparison.Ordinal) && Folders.Contains(segments[0], StringComparer.Ordinal);
}
