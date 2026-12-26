using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>One file of a Scope entry: its path relative to the Scope's folder, and its bytes.</summary>
/// <param name="Path">The relative path, e.g. <c>prefsets/ZOA.json</c>.</param>
/// <param name="Content">The file's bytes.</param>
public sealed record ScopeBundleFile(string Path, byte[] Content);

/// <summary>A Scope entry file an import leaves out, with the reason in words.</summary>
/// <param name="Path">The path as the entry names it.</param>
/// <param name="Reason">Why it is left out, e.g. "it climbs out of the Scope folder with '..'".</param>
public sealed record SkippedScopeFile(string Path, string Reason);

/// <summary>
/// The Scope entry of a bundle, read against the Scope's files: the saved-state files replace the file at the same path
/// (files the entry does not carry are left alone), and each facility's pref sets merge into the local file by set name
/// under Merge, a clash resolved by Skip, Overwrite or Rename, while a facility file absent locally is copied whole. Under
/// Replace every carried file replaces its local one. Every write goes through <see cref="IScopeSettingsFiles.WriteFile"/>.
/// </summary>
public sealed class ScopeBundleImport
{
    private static readonly ILogger Log = AppLog.CreateLogger<ScopeBundleImport>();

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private ScopeBundleImport(IScopeSettingsFiles store, List<ScopeBundleFile> files, List<SkippedScopeFile> skipped)
    {
        Store = store;
        Files = files;
        Skipped = skipped;
    }

    /// <summary>The files the import writes, in entry order.</summary>
    public IReadOnlyList<ScopeBundleFile> Files { get; }

    /// <summary>The entry's files it leaves out, each with its reason.</summary>
    public IReadOnlyList<SkippedScopeFile> Skipped { get; }

    /// <summary>The Scope's files the import reads clashes from and writes to.</summary>
    internal IScopeSettingsFiles Store { get; }

    /// <summary>Unpacks the entry, leaving out each file whose path the Scope does not keep, with the reason logged.</summary>
    /// <exception cref="InvalidDataException">The entry is not a zip, or a pref-sets file is not a JSON object with a sets array.</exception>
    internal static ScopeBundleImport Read(SettingsBundleEntry entry, IScopeSettingsFiles store)
    {
        var files = new List<ScopeBundleFile>();
        var skipped = new List<SkippedScopeFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, byte[] content) in Unzip(entry))
        {
            string? problem = FileProblem(path, content, store, seen);
            if (problem is null)
            {
                files.Add(new ScopeBundleFile(path, content));
                continue;
            }

            Log.SkippingScopeFileIn(path, entry.FileName, problem);
            skipped.Add(new SkippedScopeFile(path, problem));
        }

        return new ScopeBundleImport(store, files, skipped);
    }

    // Why the entry's file at the path is left out; null when the import writes it.
    private static string? FileProblem(string path, byte[] content, IScopeSettingsFiles store, HashSet<string> seen)
    {
        if (ScopeBundleFiles.PathProblem(path) is { } problem)
        {
            return problem;
        }

        if (!store.AcceptsPath(path))
        {
            return "the Scope keeps no file of that name";
        }

        if (!seen.Add(path))
        {
            return "the entry holds it twice; the first is imported";
        }

        return ContentProblem(path, content, store.FileVersion);
    }

    // Why the file's bytes cannot be written: not a JSON object, or a pref-sets file this build cannot merge.
    private static string? ContentProblem(string path, byte[] content, int fileVersion)
    {
        if (ParseObject(content) is not { } root)
        {
            return "it is not a JSON object";
        }

        if (!ScopeBundleFiles.IsPrefSetsPath(path))
        {
            return null;
        }

        if ((root["version"] is JsonValue value) && value.TryGetValue(out int version) && (version > fileVersion))
        {
            return $"it was written by a newer YAAT (version {version.ToString(CultureInfo.InvariantCulture)})";
        }

        return (root["sets"] is null or JsonArray) ? null : "its sets are not a JSON array";
    }

    /// <summary>
    /// Lists, for each pref-sets file the Scope already has, the incoming sets whose name a local set holds, keyed by the
    /// file, with a suggested rename the store takes; the taken names are every local name and every non-clashing one.
    /// </summary>
    internal void PlanClashes(SettingsImportPlan plan)
    {
        var clashes = new List<ImportClash>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ScopeBundleFile file in Files.Where(f => ScopeBundleFiles.IsPrefSetsPath(f.Path)))
        {
            PlanFileClashes(plan.Entry, file, clashes, taken);
        }

        plan.Clashes = clashes;
        plan.TakenNames = taken;
    }

    /// <summary>The key a rename is checked under: the file's path and the name as the store keeps it.</summary>
    internal string RenameKey(ImportClash clash, string name) => $"{clash.Group}/{SetKey(name)}";

    /// <summary>Writes every file as the plan says and counts what changed.</summary>
    /// <remarks>
    /// A write the store refuses stops the import there: the files before it stay written and are listed on the result,
    /// with the refusal as its <see cref="SettingsImportResult.Error"/>.
    /// </remarks>
    internal SettingsImportResult Apply(SettingsImportPlan plan)
    {
        var tally = new ScopeTally();
        foreach (ScopeBundleFile file in Files)
        {
            try
            {
                WriteOne(plan, file, tally);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Log.ImportingScopeFileFailedTheFile(ex, file.Path, tally.Paths.Count);
                tally.Error = $"'{file.Path}' could not be written: {ex.Message}";
                break;
            }
        }

        return Tally(plan.Mode, tally);
    }

    private void WriteOne(SettingsImportPlan plan, ScopeBundleFile file, ScopeTally tally)
    {
        if (TryMerge(plan, file) is { } result)
        {
            tally.Merged.Add(result);
        }
        else
        {
            tally.Whole.Add(WriteWhole(file));
        }

        tally.Paths.Add(file.Path);
    }

    // Under Merge, a facility's sets merge into a local sets file this build can read; null for every other file.
    private SettingsImportResult? TryMerge(SettingsImportPlan plan, ScopeBundleFile file)
    {
        if ((plan.Mode != SettingsImportMode.Merge) || !ScopeBundleFiles.IsPrefSetsPath(file.Path))
        {
            return null;
        }

        return ((Store.ReadFile(file.Path) is { } local) && (LocalSets(local) is { } localFile))
            ? MergeSets(plan, file, localFile.Root, localFile.Sets)
            : null;
    }

    // Writes the file in place of the local one; true when there was none.
    private bool WriteWhole(ScopeBundleFile file)
    {
        bool isNew = Store.ReadFile(file.Path) is null;
        Store.WriteFile(file.Path, file.Content);
        return isNew;
    }

    // Whole files count as added or overwritten (all as the replacement under Replace), merged files by their sets.
    private SettingsImportResult Tally(SettingsImportMode mode, ScopeTally tally)
    {
        List<SettingsImportResult> merged = tally.Merged;
        int added = tally.Whole.Count(isNew => isNew);
        int overwritten = tally.Whole.Count - added;
        bool replace = mode == SettingsImportMode.Replace;
        return new SettingsImportResult
        {
            ItemType = SettingsItemType.Scope,
            Added = (replace ? overwritten : 0) + added + merged.Sum(r => r.Added),
            Overwritten = (replace ? 0 : overwritten) + merged.Sum(r => r.Overwritten),
            Renamed = merged.Sum(r => r.Renamed),
            Skipped = Skipped.Count + merged.Sum(r => r.Skipped),
            ScopeFilesWritten = tally.Paths,
            Error = tally.Error,
        };
    }

    private void PlanFileClashes(SettingsBundleEntry entry, ScopeBundleFile file, List<ImportClash> clashes, HashSet<string> taken)
    {
        Dictionary<string, string> existing = LocalNames(file.Path);
        List<string?> incoming = [.. IncomingSets(entry, file).Select(NameOf)];
        string facility = Path.GetFileNameWithoutExtension(file.Path);
        var avoid = new HashSet<string>(existing.Keys.Concat(incoming.Select(SetKey)), StringComparer.OrdinalIgnoreCase);
        foreach (string key in existing.Keys)
        {
            taken.Add($"{file.Path}/{key}");
        }

        for (int i = 0; i < incoming.Count; i++)
        {
            string key = SetKey(incoming[i]);
            if (!existing.TryGetValue(key, out string? existingName))
            {
                taken.Add($"{file.Path}/{key}");
                continue;
            }

            string suggestion = Suggest(key, avoid);
            avoid.Add(suggestion);
            clashes.Add(new ImportClash($"{incoming[i]} ({facility})", existingName, suggestion, i, file.Path));
        }
    }

    // The local file's set names by key; none when it is missing or cannot be read as a sets file.
    private Dictionary<string, string> LocalNames(string path)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if ((Store.ReadFile(path) is { } local) && (LocalSets(local) is { } localFile))
        {
            foreach (string name in localFile.Sets.Select(NameOf).OfType<string>())
            {
                names.TryAdd(SetKey(name), name);
            }
        }

        return names;
    }

    // NAME_2, NAME_3, …, the name cut short so the store takes it, avoiding every name in the file and the suggestions so far.
    private string Suggest(string key, HashSet<string> avoid)
    {
        for (int i = 2; i < 1000; i++)
        {
            string suffix = "_" + i.ToString(CultureInfo.InvariantCulture);
            for (int length = key.Length; length > 0; length--)
            {
                string candidate = key[..length] + suffix;
                if (Store.TryNormalizeSetName(candidate, out string? normalized))
                {
                    if (!avoid.Contains(normalized))
                    {
                        return normalized;
                    }

                    break;
                }
            }
        }

        return "IMPORTED";
    }

    private SettingsImportResult MergeSets(SettingsImportPlan plan, ScopeBundleFile file, JsonObject localRoot, List<JsonNode?> localSets)
    {
        var merge = new SettingsImportPlanner.NamedMerge<JsonNode?>(localSets, node => SetKey(NameOf(node)));
        List<JsonNode?> incoming = [.. IncomingSets(plan.Entry, file).Select(node => node?.DeepClone())];
        merge.Run(incoming, [.. plan.Clashes.Where(c => c.Group == file.Path)], Rename);
        localRoot["sets"] = new JsonArray([.. merge.Items]);
        Store.WriteFile(file.Path, Encoding.UTF8.GetBytes(localRoot.ToJsonString(WriteOptions)));
        return merge.Result(SettingsItemType.Scope);
    }

    private JsonNode? Rename(JsonNode? node, string newName)
    {
        if (node is JsonObject set)
        {
            set["name"] = SetKey(newName);
        }

        return node;
    }

    // The name as the store keeps it; the trimmed uppercase form for a name the store refuses, empty for none.
    private string SetKey(string? name) =>
        Store.TryNormalizeSetName(name?.Trim(), out string? normalized) ? normalized : (name?.Trim().ToUpperInvariant() ?? "");

    private static string? NameOf(JsonNode? set) =>
        (((set as JsonObject)?["name"] is JsonValue value) && value.TryGetValue(out string? name)) ? name : null;

    // The local file's root and a detached copy of its sets; null when it is not a JSON object whose sets are an array.
    private static (JsonObject Root, List<JsonNode?> Sets)? LocalSets(byte[] content)
    {
        if (ParseObject(content) is not { } root)
        {
            return null;
        }

        if (!root.TryGetPropertyValue("sets", out JsonNode? node) || (node is null))
        {
            return (root, []);
        }

        return (node is JsonArray array) ? (root, [.. array.Select(set => set?.DeepClone())]) : null;
    }

    private static JsonArray IncomingSets(SettingsBundleEntry entry, ScopeBundleFile file)
    {
        JsonObject root = ParseObject(file.Content) ?? throw SettingsBundleItems.Unreadable(entry, $"'{file.Path}' is not a JSON object", null);
        if (!root.TryGetPropertyValue("sets", out JsonNode? node) || (node is null))
        {
            return [];
        }

        return node as JsonArray ?? throw SettingsBundleItems.Unreadable(entry, $"the sets of '{file.Path}' are not a JSON array", null);
    }

    private static JsonObject? ParseObject(byte[] content) => ScopeBundleFiles.TryParseObject(content);

    private static List<(string Path, byte[] Content)> Unzip(SettingsBundleEntry entry)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(entry.Content), ZipArchiveMode.Read);
            var reader = new BoundedZipReader(entry.FileName);
            return [.. zip.Entries.Where(e => e.Name.Length > 0).Select(e => (e.FullName, reader.Read(e)))];
        }
        catch (InvalidDataException ex)
        {
            throw SettingsBundleItems.Unreadable(entry, ex.Message, ex);
        }
    }

    // What an import wrote so far: each whole file (true when it was new), each merged file's counts, every path written,
    // and the refusal that stopped it.
    private sealed class ScopeTally
    {
        public List<bool> Whole { get; } = [];

        public List<SettingsImportResult> Merged { get; } = [];

        public List<string> Paths { get; } = [];

        public string? Error { get; set; }
    }
}

internal static partial class ScopeBundleImportLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping Scope file {Path} in {Entry}: {Reason}")]
    internal static partial void SkippingScopeFileIn(this ILogger logger, string path, string entry, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Importing Scope file {Path} failed; the {Count} file(s) before it are written")]
    internal static partial void ImportingScopeFileFailedTheFile(this ILogger logger, Exception ex, string path, int count);
}
