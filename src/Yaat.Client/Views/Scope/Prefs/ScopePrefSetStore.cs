using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;
using Yaat.Sim;

namespace Yaat.Client.Views.Scope.Prefs;

/// <summary>
/// Per-facility, per-position and per-scenario store for the YAAT Scope pref sets and the Scope's saved current state: the
/// named sets in <c>&lt;root&gt;/prefsets/&lt;facility&gt;.json</c>, each student position's current state in
/// <c>&lt;root&gt;/current-position/&lt;CALLSIGN&gt;.json</c>, and each scenario with no student position's own in
/// <c>&lt;root&gt;/current-scenario/&lt;scenario&gt;.json</c>. Each file is an envelope carrying a <c>version</c> beside its
/// <c>sets</c> or <c>state</c>; a file with no version, or version 0, is read as the current version, and a newer or
/// unrecognised version is read for the fields this build knows, with one warning and no rewrite. Every entry is read on
/// its own, so one malformed set is dropped with a warning while the rest load. Whatever a read drops or rewrites, the next
/// write first copies the file to <c>.bak</c>: a file that is not valid JSON at read time, and a lossy read's file before the
/// write that would lose it, and never over a backup already kept. A failed copy refuses the write, and a sets file whose
/// contents a save cannot read is never written over, so no read or write can lose data silently.
/// </summary>
/// <param name="rootDir">
/// The folder holding the <c>prefsets</c>, <c>current-position</c> and <c>current-scenario</c> directories, created on write.
/// </param>
/// <param name="log">The logger unreadable and unwritable files are reported to.</param>
public sealed partial class ScopePrefSetStore(string rootDir, ILogger log) : IScopeSettingsFiles
{
    /// <summary>The file format version this build writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>The current-state slot of the primary Scope; an extra Scope window #n keeps its state in slot n.</summary>
    public const int PrimarySlot = 1;

    // The longest facility id or set name; a position id may run to MaxPositionIdLength, a scenario id to MaxScenarioIdLength.
    private const int MaxTokenLength = 16;

    private const int MaxScenarioIdLength = 64;

    private const int MaxPositionIdLength = 64;

    private const string ScenarioCurrentDir = "current-scenario";

    private const string PositionCurrentDir = "current-position";

    // Serializes file IO across instances (parallel tests share processes).
    private static readonly Lock FileLock = new();

    // The names Windows gives a device whatever the folder, so no file can be called these.
    private static readonly HashSet<string> DeviceNames = new(
        [
            "CON",
            "PRN",
            "AUX",
            "NUL",
            "COM1",
            "COM2",
            "COM3",
            "COM4",
            "COM5",
            "COM6",
            "COM7",
            "COM8",
            "COM9",
            "LPT1",
            "LPT2",
            "LPT3",
            "LPT4",
            "LPT5",
            "LPT6",
            "LPT7",
            "LPT8",
            "LPT9",
        ],
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>The production root: <c>%LOCALAPPDATA%/yaat/scope</c>.</summary>
    public static string DefaultRootDir => YaatPaths.Combine("scope");

    /// <summary>
    /// True when <paramref name="facility"/> can name a facility's files: 1 to 16 letters, digits, <c>_</c> or <c>-</c>,
    /// and not a device name.
    /// </summary>
    /// <param name="facility">The facility id to check.</param>
    public static bool IsSafeFacility([NotNullWhen(true)] string? facility) => IsSafeToken(facility, MaxTokenLength);

    /// <summary>
    /// True when <paramref name="scenarioId"/> can name a scenario's current-state files: 1 to 64 letters, digits,
    /// <c>_</c> or <c>-</c>, and not a device name. A scenario id is a 26-character ULID, past the 16 a facility may use; a
    /// live session's id (<c>live:{artcc}:{position}:{airport}</c>) is not safe.
    /// </summary>
    /// <param name="scenarioId">The scenario id to check.</param>
    public static bool IsSafeScenarioId([NotNullWhen(true)] string? scenarioId) => IsSafeToken(scenarioId, MaxScenarioIdLength);

    /// <summary>
    /// True with <paramref name="normalized"/> set to the uppercase form when <paramref name="positionId"/> can name a student
    /// position's current-state files: 1 to 64 letters, digits, <c>_</c> or <c>-</c>, and not a device name; false with null
    /// otherwise. The uppercase form is the key, so <c>sjc_app</c> and <c>SJC_APP</c> share one file.
    /// </summary>
    /// <param name="positionId">The student position's callsign to check.</param>
    /// <param name="normalized">The uppercase invariant form, or null when the id is refused.</param>
    public static bool TryNormalizePositionId(string? positionId, [NotNullWhen(true)] out string? normalized)
    {
        if (!IsSafeToken(positionId, MaxPositionIdLength))
        {
            normalized = null;
            return false;
        }

        normalized = positionId.ToUpperInvariant();
        return true;
    }

    /// <summary>
    /// True with <paramref name="normalized"/> set to the uppercase form when <paramref name="name"/> is 1 to 16 letters,
    /// digits, <c>_</c> or <c>-</c> and not a device name; false with null otherwise.
    /// </summary>
    /// <param name="name">The name to normalize.</param>
    /// <param name="normalized">The uppercase invariant form, or null when the name is refused.</param>
    public static bool TryNormalizeName(string? name, [NotNullWhen(true)] out string? normalized)
    {
        if (!IsSafeToken(name, MaxTokenLength))
        {
            normalized = null;
            return false;
        }

        normalized = name.ToUpperInvariant();
        return true;
    }

    /// <summary>The facility's pref sets, in file order; empty when the file is missing or cannot be read.</summary>
    /// <param name="facility">The facility whose sets to load.</param>
    /// <exception cref="ArgumentException"><paramref name="facility"/> is not a safe facility id.</exception>
    public IReadOnlyList<ScopePrefSet> LoadSets(string facility)
    {
        EnsureSafeFacility(facility);
        string path = SetsPath(facility);
        lock (FileLock)
        {
            RootRead read = ReadRoot(path);
            JsonObject? root = read.Root;
            if ((read.Outcome != ReadOutcome.Ok) || (root is null))
            {
                return [];
            }

            return ReadSets(path, root, read);
        }
    }

    /// <summary>The facility's set with <paramref name="name"/>, compared without case, or null when it has none.</summary>
    /// <param name="facility">The facility whose sets to search.</param>
    /// <param name="name">The set name to find.</param>
    /// <exception cref="ArgumentException"><paramref name="facility"/> is not a safe facility id.</exception>
    public ScopePrefSet? FindSet(string facility, string name) => LoadSets(facility).FirstOrDefault(set => NameEquals(set.Name, name));

    /// <summary>
    /// Saves <paramref name="set"/> under its name in its uppercase form, replacing the set of the same name (compared
    /// without case) in place or appending it.
    /// </summary>
    /// <param name="facility">The facility to save the set for.</param>
    /// <param name="set">The set to save; its <see cref="ScopePrefSet.Name"/> must be a usable name.</param>
    /// <exception cref="ArgumentException"><paramref name="facility"/> is not a safe facility id, or the set has no usable name.</exception>
    /// <exception cref="IOException">The file cannot be read or backed up, or its version is unknown, so writing would lose its contents.</exception>
    public void SaveSet(string facility, ScopePrefSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        EnsureSafeFacility(facility);
        if (!TryNormalizeName(set.Name, out string? normalized))
        {
            throw new ArgumentException($"'{set.Name}' is not a usable pref-set name: 1 to 16 letters, digits, '_' or '-'.", nameof(set));
        }

        ScopePrefSet stored = (set.Name == normalized) ? set : (set with { Name = normalized });
        string path = SetsPath(facility);
        lock (FileLock)
        {
            (RootRead read, JsonObject root, int writeVersion) = ReadForWrite(path);
            List<ScopePrefSet> sets = ReadSets(path, root, read);
            int index = sets.FindIndex(existing => NameEquals(existing.Name, normalized));
            if (index < 0)
            {
                sets.Add(stored);
            }
            else
            {
                sets[index] = stored;
            }

            if (read.Lossy)
            {
                BackUpOnce(path);
            }

            WriteLogged(
                path,
                new SetsFile
                {
                    Version = writeVersion,
                    Sets = sets,
                    Extra = ReadExtra(root, "sets"),
                }
            );
        }
    }

    /// <summary>
    /// Renames the set <paramref name="oldName"/> to <paramref name="newName"/> (stored in its uppercase form) keeping its
    /// position; false, changing nothing, when there is no such set or another set already holds the new name.
    /// </summary>
    /// <param name="facility">The facility whose set to rename.</param>
    /// <param name="oldName">The set's current name, compared without case.</param>
    /// <param name="newName">The name to give it; an unusable name is refused.</param>
    /// <exception cref="ArgumentException"><paramref name="facility"/> is not a safe facility id.</exception>
    /// <exception cref="IOException">The file cannot be read or backed up, or its version is unknown, so writing would lose its contents.</exception>
    public bool RenameSet(string facility, string oldName, string newName)
    {
        EnsureSafeFacility(facility);
        if (!TryNormalizeName(newName, out string? normalized))
        {
            return false;
        }

        string path = SetsPath(facility);
        lock (FileLock)
        {
            (RootRead read, JsonObject root, int writeVersion) = ReadForWrite(path);
            List<ScopePrefSet> sets = ReadSets(path, root, read);
            int index = sets.FindIndex(set => NameEquals(set.Name, oldName));
            if (index < 0)
            {
                return false;
            }

            int taken = sets.FindIndex(set => NameEquals(set.Name, normalized));
            if ((taken >= 0) && (taken != index))
            {
                return false;
            }

            sets[index] = sets[index] with { Name = normalized };
            if (read.Lossy)
            {
                BackUpOnce(path);
            }

            WriteLogged(
                path,
                new SetsFile
                {
                    Version = writeVersion,
                    Sets = sets,
                    Extra = ReadExtra(root, "sets"),
                }
            );
            return true;
        }
    }

    /// <summary>Deletes the facility's set <paramref name="name"/>; false when it holds no such set.</summary>
    /// <param name="facility">The facility whose set to delete.</param>
    /// <param name="name">The set name, compared without case.</param>
    /// <exception cref="ArgumentException"><paramref name="facility"/> is not a safe facility id.</exception>
    /// <exception cref="IOException">The file cannot be read or backed up, or its version is unknown, so writing would lose its contents.</exception>
    public bool DeleteSet(string facility, string name)
    {
        EnsureSafeFacility(facility);
        string path = SetsPath(facility);
        lock (FileLock)
        {
            (RootRead read, JsonObject root, int writeVersion) = ReadForWrite(path);
            List<ScopePrefSet> sets = ReadSets(path, root, read);
            int index = sets.FindIndex(set => NameEquals(set.Name, name));
            if (index < 0)
            {
                return false;
            }

            sets.RemoveAt(index);
            if (read.Lossy)
            {
                BackUpOnce(path);
            }

            WriteLogged(
                path,
                new SetsFile
                {
                    Version = writeVersion,
                    Sets = sets,
                    Extra = ReadExtra(root, "sets"),
                }
            );
            return true;
        }
    }

    private ScopePrefSet? LoadCurrentAt(string path)
    {
        lock (FileLock)
        {
            RootRead read = ReadRoot(path);
            JsonObject? root = read.Root;
            if ((read.Outcome != ReadOutcome.Ok) || (root is null))
            {
                return null;
            }

            return ReadCurrent(root, path, read);
        }
    }

    /// <summary>The current state saved in the scenario's <paramref name="slot"/>, or null when it has none or it cannot be read.</summary>
    /// <param name="scenarioId">The scenario whose current state to load.</param>
    /// <param name="slot">The Scope window's slot: <see cref="PrimarySlot"/> for the primary Scope, n for extra window #n.</param>
    /// <exception cref="ArgumentException"><paramref name="scenarioId"/> is not a safe scenario id.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is below <see cref="PrimarySlot"/>.</exception>
    public ScopePrefSet? LoadScenarioCurrent(string scenarioId, int slot)
    {
        EnsureSafeScenarioId(scenarioId);
        return LoadCurrentAt(CurrentPath(ScenarioCurrentDir, scenarioId, slot));
    }

    /// <summary>Saves <paramref name="state"/> as the current state in the scenario's <paramref name="slot"/>, text and name as given.</summary>
    /// <param name="scenarioId">The scenario to save the state for.</param>
    /// <param name="slot">The Scope window's slot: <see cref="PrimarySlot"/> for the primary Scope, n for extra window #n.</param>
    /// <param name="state">The Scope's state; its name is the active set's, or null.</param>
    /// <exception cref="ArgumentException"><paramref name="scenarioId"/> is not a safe scenario id.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is below <see cref="PrimarySlot"/>.</exception>
    /// <exception cref="IOException">Corrupt or lossy with no backup possible, or an unknown version; a write would lose its contents.</exception>
    public void SaveScenarioCurrent(string scenarioId, int slot, ScopePrefSet state)
    {
        ArgumentNullException.ThrowIfNull(state);
        EnsureSafeScenarioId(scenarioId);
        SaveCurrentAt(CurrentPath(ScenarioCurrentDir, scenarioId, slot), state);
    }

    /// <summary>
    /// The current state saved in the student position's <paramref name="slot"/>, or null when it has none or it cannot be
    /// read. The id is compared in its uppercase form.
    /// </summary>
    /// <param name="positionId">The student position's callsign.</param>
    /// <param name="slot">The Scope window's slot: <see cref="PrimarySlot"/> for the primary Scope, n for extra window #n.</param>
    /// <exception cref="ArgumentException"><paramref name="positionId"/> is not a safe position id.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is below <see cref="PrimarySlot"/>.</exception>
    public ScopePrefSet? LoadPositionCurrent(string positionId, int slot) =>
        LoadCurrentAt(CurrentPath(PositionCurrentDir, NormalizePositionId(positionId), slot));

    /// <summary>Saves <paramref name="state"/> as the current state in the student position's <paramref name="slot"/>.</summary>
    /// <param name="positionId">The student position's callsign, stored in its uppercase form.</param>
    /// <param name="slot">The Scope window's slot: <see cref="PrimarySlot"/> for the primary Scope, n for extra window #n.</param>
    /// <param name="state">The Scope's state; its name is the active set's, or null.</param>
    /// <exception cref="ArgumentException"><paramref name="positionId"/> is not a safe position id.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is below <see cref="PrimarySlot"/>.</exception>
    /// <exception cref="IOException">Corrupt or lossy with no backup possible, or an unknown version; a write would lose its contents.</exception>
    public void SavePositionCurrent(string positionId, int slot, ScopePrefSet state)
    {
        ArgumentNullException.ThrowIfNull(state);
        SaveCurrentAt(CurrentPath(PositionCurrentDir, NormalizePositionId(positionId), slot), state);
    }

    private static string NormalizePositionId(string positionId)
    {
        if (!TryNormalizePositionId(positionId, out string? normalized))
        {
            throw new ArgumentException(
                $"'{positionId}' is not a safe position id: 1 to {MaxPositionIdLength} letters, digits, '_' or '-'.",
                nameof(positionId)
            );
        }

        return normalized;
    }

    private void SaveCurrentAt(string path, ScopePrefSet state)
    {
        lock (FileLock)
        {
            RootRead read = ReadRoot(path);
            if (read.Outcome == ReadOutcome.CorruptUnbacked)
            {
                throw RefuseWrite(path, "it is not valid JSON and its backup could not be written");
            }

            // The version is computed first: an unknown one refuses the write before any backup is made for it.
            int version = CurrentWriteVersion(read, path);

            // The state is read as a load reads it, so a state this build cannot keep is known before the rewrite drops it.
            if (read.Root is { } root)
            {
                _ = ReadCurrent(root, path, read);
            }

            if (IsLossyCurrentWrite(read))
            {
                BackUpOnce(path);
            }

            WriteLogged(
                path,
                new CurrentFile
                {
                    Version = version,
                    State = state,
                    Extra = null,
                }
            );
        }
    }

    /// <summary>
    /// Whether rewriting a current-state file would lose what its read dropped or rewrote: a lossy read (a version 0 or
    /// unreadable file, or an entry or state it dropped), or envelope fields this build does not write.
    /// </summary>
    private static bool IsLossyCurrentWrite(RootRead read) => read.Lossy || ((read.Root is { } root) && (ReadExtra(root, "state") is not null));

    private static bool IsSafeToken([NotNullWhen(true)] string? token, int maxLength) =>
        (token is not null)
        && (token.Length >= 1)
        && (token.Length <= maxLength)
        && token.All(c => char.IsAsciiLetterOrDigit(c) || (c == '_') || (c == '-'))
        && !DeviceNames.Contains(token);

    private static bool NameEquals(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static void EnsureSafeFacility(string facility)
    {
        if (!IsSafeFacility(facility))
        {
            throw new ArgumentException($"'{facility}' is not a safe facility id: 1 to 16 letters, digits, '_' or '-'.", nameof(facility));
        }
    }

    private static void EnsureSafeScenarioId(string scenarioId)
    {
        if (!IsSafeScenarioId(scenarioId))
        {
            throw new ArgumentException(
                $"'{scenarioId}' is not a safe scenario id: 1 to {MaxScenarioIdLength} letters, digits, '_' or '-'.",
                nameof(scenarioId)
            );
        }
    }

    private string SetsPath(string facility) => Path.Combine(rootDir, "prefsets", $"{facility}.json");

    // The root folder, for the other parts of the class.
    private string RootDir => rootDir;

    // The primary Scope's slot keeps the file name it always had; extra window #n's is "{key}#n.json".
    private string CurrentPath(string dir, string key, int slot)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(slot, PrimarySlot);
        string name = (slot == PrimarySlot) ? key : $"{key}#{slot.ToString(CultureInfo.InvariantCulture)}";
        return Path.Combine(rootDir, dir, $"{name}.json");
    }

    /// <summary>
    /// The root a mutating call rewrites, the read that produced it, and the version number it writes: a fresh object for a
    /// missing or backed-up file, and the file's own version when that is newer.
    /// </summary>
    private (RootRead Read, JsonObject Root, int WriteVersion) ReadForWrite(string path)
    {
        RootRead read = ReadRoot(path);
        switch (read.Outcome)
        {
            case ReadOutcome.Missing:
            case ReadOutcome.Corrupt:
                return (read, new JsonObject(), CurrentVersion);
            case ReadOutcome.Unreadable:
                throw RefuseWrite(path, "it could not be read");
            case ReadOutcome.CorruptUnbacked:
                throw RefuseWrite(path, "it is not valid JSON and its backup could not be written");
            default:
                break;
        }

        JsonObject root = read.Root ?? throw RefuseWrite(path, "it could not be read");
        int writeVersion = read.Version switch
        {
            VersionRead.Current => CurrentVersion,
            VersionRead.Newer => read.VersionNumber,
            _ => throw RefuseWrite(path, "its version is not one this build knows"),
        };
        return (read, root, writeVersion);
    }

    /// <summary>
    /// The version a current-state save writes: the file's own when it is newer, and a refusal when it is not one this
    /// build knows.
    /// </summary>
    private int CurrentWriteVersion(RootRead read, string path)
    {
        if (read.Outcome != ReadOutcome.Ok)
        {
            return CurrentVersion;
        }

        return read.Version switch
        {
            VersionRead.Newer => read.VersionNumber,
            VersionRead.Unknown => throw RefuseWrite(path, "its version is not one this build knows"),
            _ => CurrentVersion,
        };
    }

    /// <summary>
    /// The file's root object, its version, what reading it produced, and whether a write would lose what the read dropped
    /// or rewrote.
    /// </summary>
    private RootRead ReadRoot(string path)
    {
        string json;
        try
        {
            if (!File.Exists(path))
            {
                return NoFile(ReadOutcome.Missing);
            }

            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.CouldNotReadScopePrefFile(ex, path);
            return new RootRead(ReadOutcome.Unreadable, null, VersionRead.Current, CurrentVersion) { Lossy = true };
        }

        JsonObject? root;
        int? version;
        try
        {
            root = JsonNode.Parse(json) as JsonObject;

            // The object builds its property map lazily, and a duplicate name throws only then, so it is built here.
            _ = root?.Count;
            version = (root is null) ? null : ReadVersion(root);
        }
        catch (ArgumentException ex)
        {
            return NoFile(MarkCorrupt(path, ex.Message));
        }
        catch (JsonException ex)
        {
            return NoFile(MarkCorrupt(path, ex.Message));
        }

        if (root is null)
        {
            return NoFile(MarkCorrupt(path, "its root is not a JSON object"));
        }

        return new RootRead(ReadOutcome.Ok, root, ReadAtVersion(version, path), version ?? CurrentVersion) { Lossy = version is 0 };
    }

    private static RootRead NoFile(ReadOutcome outcome) => new(outcome, null, VersionRead.Current, CurrentVersion);

    /// <summary>
    /// How this build reads a file of <paramref name="version"/>: a file with no version, or version 0, is read as the
    /// current version, and an unrecognised version is read for the fields this build knows.
    /// </summary>
    private VersionRead ReadAtVersion(int? version, string path)
    {
        switch (version)
        {
            case 0:
            case CurrentVersion:
                return VersionRead.Current;
            case null:
                log.ScopePrefFileHasNoVersion(path);
                return VersionRead.Unknown;
            default:
                log.ScopePrefFileIsVersionNewer(path, version, CurrentVersion);
                return VersionRead.Newer;
        }
    }

    /// <summary>The file's version: 0 when it has none, and null when the value is not a version this build can name.</summary>
    private static int? ReadVersion(JsonObject root)
    {
        if (!root.TryGetPropertyValue("version", out JsonNode? node))
        {
            return 0;
        }

        if ((node is JsonValue value) && value.TryGetValue(out int version))
        {
            return (version >= 0) ? version : null;
        }

        return null;
    }

    private List<ScopePrefSet> ReadSets(string path, JsonObject root, RootRead read)
    {
        List<ScopePrefSet> sets = [];
        if (!root.TryGetPropertyValue("sets", out JsonNode? node))
        {
            return sets;
        }

        if (node is not JsonArray array)
        {
            log.TheSetsOfScopePrefFile(path);
            read.Lossy = true;
            return sets;
        }

        foreach (JsonNode? entry in array)
        {
            ScopePrefSet? set = ReadSet(path, entry, read);
            if (set is not null)
            {
                sets.Add(set);
            }
        }

        return sets;
    }

    private ScopePrefSet? ReadCurrent(JsonObject root, string path, RootRead read) =>
        root.TryGetPropertyValue("state", out JsonNode? node) ? ReadSet(path, node, read) : null;

    private ScopePrefSet? ReadSet(string path, JsonNode? node, RootRead read)
    {
        if (node is null)
        {
            log.SkippingAnEmptyEntryInScope(path);
            read.Lossy = true;
            return null;
        }

        ScopePrefSet? set;
        try
        {
            set = node.Deserialize<ScopePrefSet>(ScopePrefSet.JsonOptions);
        }
        catch (JsonException ex)
        {
            log.SkippingAnUnreadableEntryInScope(ex, path);
            read.Lossy = true;
            return null;
        }

        if (set is null)
        {
            log.SkippingAnUnreadableEntryInScope2(path);
            read.Lossy = true;
        }

        return set;
    }

    /// <summary>The envelope fields this build does not know, so a resave keeps them.</summary>
    private static Dictionary<string, JsonElement>? ReadExtra(JsonObject root, string contentKey)
    {
        Dictionary<string, JsonElement> extra = [];
        foreach ((string key, JsonNode? node) in root)
        {
            if ((key != "version") && (key != contentKey) && (node is not null))
            {
                extra[key] = JsonSerializer.SerializeToElement(node, ScopePrefSet.JsonOptions);
            }
        }

        return (extra.Count > 0) ? extra : null;
    }

    /// <summary>The file's bytes are replaced by <paramref name="envelope"/>; a failed write is logged as an error and rethrown.</summary>
    private void WriteLogged<T>(string path, T envelope) => WriteTextLogged(path, JsonSerializer.Serialize(envelope, ScopePrefSet.JsonOptions));

    /// <summary>The file's bytes are replaced by <paramref name="text"/>; a failed write is logged as an error and rethrown.</summary>
    private void WriteTextLogged(string path, string text)
    {
        try
        {
            WriteCore(path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.CouldNotWriteScopePrefFile(ex, path);
            throw;
        }
    }

    private static void WriteCore(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException($"'{path}' names no folder"));
        AtomicFile.WriteAllText(path, text);
    }

    /// <summary>
    /// Backs up a corrupt file to <c>.bak</c> once, unless an earlier backup is already kept, and says what reading it
    /// produced.
    /// </summary>
    private ReadOutcome MarkCorrupt(string path, string reason)
    {
        log.ScopePrefFileIsNotValid(path, reason);
        string backup = path + ".bak";
        if (File.Exists(backup))
        {
            log.KeptTheEarlierBackupOfScope(path, backup);
            return ReadOutcome.Corrupt;
        }

        try
        {
            File.Copy(path, backup, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.CouldNotBackUpCorruptScope(ex, path);
            return ReadOutcome.CorruptUnbacked;
        }

        log.KeptTheCorruptScopePrefFile(path, backup);
        return ReadOutcome.Corrupt;
    }

    /// <summary>
    /// Copies <paramref name="path"/> to <c>{path}.bak</c> unless a backup is already kept, so the write that follows loses
    /// nothing the read dropped or rewrote; a failed copy refuses the write.
    /// </summary>
    /// <param name="path">The file about to be rewritten.</param>
    /// <exception cref="IOException">The backup could not be written.</exception>
    private void BackUpOnce(string path)
    {
        string backup = path + ".bak";
        if (File.Exists(backup))
        {
            log.KeptTheEarlierBackupOfScope2(path, backup);
            return;
        }

        try
        {
            File.Copy(path, backup, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.CouldNotBackUpScopePref(ex, path);
            throw RefuseWrite(path, "its contents could not be backed up before the write");
        }

        log.KeptScopePrefFileAtBefore(path, backup);
    }

    private IOException RefuseWrite(string path, string why)
    {
        log.RefusingToWriteScopePrefFile(path, why);
        return new IOException($"Refusing to write scope pref file {path}: {why}; its contents would be lost.");
    }

    /// <summary>What reading one file produced.</summary>
    private enum ReadOutcome
    {
        /// <summary>There is no file.</summary>
        Missing,

        /// <summary>The root object parsed.</summary>
        Ok,

        /// <summary>The file exists but could not be read, so its contents are unknown.</summary>
        Unreadable,

        /// <summary>The file is not valid JSON and its bytes are copied to <c>.bak</c>.</summary>
        Corrupt,

        /// <summary>The file is not valid JSON and the <c>.bak</c> copy failed, so its bytes exist only in the file.</summary>
        CorruptUnbacked,
    }

    /// <summary>How this build reads the version a file carries.</summary>
    private enum VersionRead
    {
        /// <summary>The version this build writes.</summary>
        Current,

        /// <summary>A newer version: read for the fields this build knows, never rewritten on load, and kept when it is written.</summary>
        Newer,

        /// <summary>Not a version this build can name: read for the fields it knows, and refused when written.</summary>
        Unknown,
    }

    /// <summary>One file read: what it produced, its root, the version it carries, and whether a write would lose what it dropped.</summary>
    private sealed record RootRead(ReadOutcome Outcome, JsonObject? Root, VersionRead Version, int VersionNumber)
    {
        /// <summary>Whether reading the file dropped or rewrote anything, so a write must keep its bytes at <c>.bak</c> first.</summary>
        public bool Lossy { get; set; }
    }

    /// <summary>The pref-sets file: a version and the named sets in file order.</summary>
    private sealed record SetsFile
    {
        public int Version { get; init; } = CurrentVersion;

        public IReadOnlyList<ScopePrefSet> Sets { get; init; } = [];

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }
    }

    /// <summary>The current-state file: a version and the Scope's saved state.</summary>
    private sealed record CurrentFile
    {
        public int Version { get; init; } = CurrentVersion;

        public ScopePrefSet? State { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }
    }
}

internal static partial class ScopePrefSetStoreLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read scope pref file {Path}")]
    internal static partial void CouldNotReadScopePrefFile(this ILogger logger, Exception ex, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Scope pref file {Path} has no version this build reads; reading only the fields this build knows"
    )]
    internal static partial void ScopePrefFileHasNoVersion(this ILogger logger, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Scope pref file {Path} is version {Version}, newer than this build's {CurrentVersion}; "
            + "reading only the fields this build knows"
    )]
    internal static partial void ScopePrefFileIsVersionNewer(this ILogger logger, string path, int? version, int currentVersion);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sets of scope pref file {Path} are not a JSON array; reading none")]
    internal static partial void TheSetsOfScopePrefFile(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping an empty entry in scope pref file {Path}")]
    internal static partial void SkippingAnEmptyEntryInScope(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping an unreadable entry in scope pref file {Path}")]
    internal static partial void SkippingAnUnreadableEntryInScope(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping an unreadable entry in scope pref file {Path}")]
    internal static partial void SkippingAnUnreadableEntryInScope2(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not write scope pref file {Path}")]
    internal static partial void CouldNotWriteScopePrefFile(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scope pref file {Path} is not valid JSON ({Reason}); starting empty")]
    internal static partial void ScopePrefFileIsNotValid(this ILogger logger, string path, string reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Kept the earlier backup of scope pref file {Path} at {Backup}; the corrupt content is not backed up"
    )]
    internal static partial void KeptTheEarlierBackupOfScope(this ILogger logger, string path, string backup);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not back up corrupt scope pref file {Path}; refusing to write over the only copy")]
    internal static partial void CouldNotBackUpCorruptScope(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kept the corrupt scope pref file {Path} at {Backup}")]
    internal static partial void KeptTheCorruptScopePrefFile(this ILogger logger, string path, string backup);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Kept the earlier backup of scope pref file {Path} at {Backup}; this write's dropped content is not backed up"
    )]
    internal static partial void KeptTheEarlierBackupOfScope2(this ILogger logger, string path, string backup);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Could not back up scope pref file {Path} before a write that would lose what reading it dropped"
    )]
    internal static partial void CouldNotBackUpScopePref(this ILogger logger, Exception ex, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Kept scope pref file {Path} at {Backup} before a write that would lose what reading it dropped"
    )]
    internal static partial void KeptScopePrefFileAtBefore(this ILogger logger, string path, string backup);

    [LoggerMessage(Level = LogLevel.Error, Message = "Refusing to write scope pref file {Path}: {Why}")]
    internal static partial void RefusingToWriteScopePrefFile(this ILogger logger, string path, string why);
}
