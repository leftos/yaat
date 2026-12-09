using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yaat.Client.Services;

namespace Yaat.Client.Views.Scope.Prefs;

/// <summary>
/// The settings bundle's side of the store: every file it keeps listed, read and written as raw bytes by its path under the
/// root (<see cref="IScopeSettingsFiles"/>). A raw write keeps the store's rules: it takes only a JSON object, refuses a file
/// it cannot read or back up, and copies a file whose read dropped or rewrote anything, or whose version is not this
/// build's, to <c>.bak</c> once before replacing it.
/// </summary>
public sealed partial class ScopePrefSetStore
{
    /// <inheritdoc/>
    public IReadOnlyList<string> ListFiles()
    {
        var paths = new List<string>();
        lock (FileLock)
        {
            foreach (string folder in ScopeBundleFiles.Folders)
            {
                string dir = Path.Combine(RootDir, folder);
                if (Directory.Exists(dir))
                {
                    paths.AddRange(Directory.EnumerateFiles(dir, "*.json").Select(file => $"{folder}/{Path.GetFileName(file)}").Where(AcceptsPath));
                }
            }
        }

        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    /// <inheritdoc/>
    public byte[]? ReadFile(string relativePath)
    {
        string path = BundledPath(relativePath);
        lock (FileLock)
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
    }

    /// <inheritdoc/>
    public void WriteFile(string relativePath, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        string path = BundledPath(relativePath);
        string text = JsonObjectText(relativePath, content);
        lock (FileLock)
        {
            RootRead read = ReadRoot(path);
            switch (read.Outcome)
            {
                case ReadOutcome.Unreadable:
                    throw RefuseWrite(path, "it could not be read");
                case ReadOutcome.CorruptUnbacked:
                    throw RefuseWrite(path, "it is not valid JSON and its backup could not be written");
                default:
                    break;
            }

            if (IsLossyRawWrite(relativePath, path, read))
            {
                BackUpOnce(path);
            }

            WriteTextLogged(path, text);
        }
    }

    /// <inheritdoc/>
    public bool AcceptsPath(string relativePath)
    {
        if (ScopeBundleFiles.PathProblem(relativePath) is not null)
        {
            return false;
        }

        string folder = relativePath[..relativePath.IndexOf('/', StringComparison.Ordinal)];
        string stem = Path.GetFileNameWithoutExtension(relativePath);
        return (folder == ScopeBundleFiles.PrefSetsFolder)
            ? IsSafeFacility(stem)
            : IsCurrentFileStem(stem, folder == ScopeBundleFiles.PositionFolder);
    }

    /// <inheritdoc/>
    int IScopeSettingsFiles.FileVersion => CurrentVersion;

    /// <inheritdoc/>
    bool IScopeSettingsFiles.TryNormalizeSetName(string? name, [NotNullWhen(true)] out string? normalized) => TryNormalizeName(name, out normalized);

    // A current-state file's name as a save writes it: a position key in its stored (uppercase) form or a scenario id, then
    // "#n" for extra window n (n of 2 or more, never "#02").
    private static bool IsCurrentFileStem(string stem, bool isPosition)
    {
        int hash = stem.IndexOf('#', StringComparison.Ordinal);
        string key = (hash < 0) ? stem : stem[..hash];
        if ((!IsSafeToken(key, MaxScenarioIdLength)) || (isPosition && !string.Equals(key, key.ToUpperInvariant(), StringComparison.Ordinal)))
        {
            return false;
        }

        return (hash < 0) || IsCanonicalSlot(stem[(hash + 1)..]);
    }

    private static bool IsCanonicalSlot(string slot) =>
        int.TryParse(slot, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
        && (number > PrimarySlot)
        && string.Equals(slot, number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private string BundledPath(string relativePath)
    {
        if (!AcceptsPath(relativePath))
        {
            throw new ArgumentException($"'{relativePath}' is not a file the Scope keeps.", nameof(relativePath));
        }

        return Path.Combine(RootDir, Path.Combine(relativePath.Split('/')));
    }

    // The bytes as text, once they are known to hold one JSON object; a byte-order mark is kept, so the file is byte-equal.
    private static string JsonObjectText(string relativePath, byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content);
            if (JsonNode.Parse(stream) is not JsonObject root)
            {
                throw new InvalidDataException($"'{relativePath}' is not a Scope file: its root is not a JSON object.");
            }

            _ = root.Count;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"'{relativePath}' is not a Scope file: {ex.Message}", ex);
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(content);
    }

    // Whether replacing the file loses what its read dropped or rewrote, or a version this build does not write.
    private bool IsLossyRawWrite(string relativePath, string path, RootRead read)
    {
        if (read.Root is not { } root)
        {
            return false;
        }

        if (ScopeBundleFiles.IsPrefSetsPath(relativePath))
        {
            _ = ReadSets(path, root, read);
        }
        else
        {
            _ = ReadCurrent(root, path, read);
        }

        return read.Lossy || (read.Version != VersionRead.Current);
    }
}
