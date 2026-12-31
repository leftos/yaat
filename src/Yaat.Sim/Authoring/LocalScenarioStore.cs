using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;

namespace Yaat.Sim.Authoring;

/// <summary>
/// The text a working copy's export is built from: the copy and its scenario sidecar, read together so that the file the
/// export writes, the sidecar a zip carries and the hash its record keeps are all one read.
/// </summary>
/// <param name="CopyText">The working copy's text.</param>
/// <param name="SidecarText">The scenario sidecar's raw text; null when the copy has none.</param>
public sealed record ScenarioExportSource(string CopyText, string? SidecarText);

/// <summary>
/// Keeps an ARTCC's training scenarios on disk under <c>{root}/{artccId}/</c>: the server mirror in
/// <c>server/{id}.json</c> (the exact text data-api sent), working copies in <c>local/{id}.json</c> each with its
/// <c>local/{id}.meta.json</c> sidecar (origin id, base version, last export) and, when it has one, its base text in
/// <c>local/{id}.base</c>, and <c>index.json</c>, a rebuildable cache of the mirror's names, versions and
/// gone-from-server flags. A refresh never deletes or overwrites a working copy; every corrupt or unreadable file is
/// reported by name, never skipped silently. The root is never under <c>cache/</c>.
/// </summary>
/// <remarks>
/// A mirror's version is the SHA-256 of its text. A refreshed server body replaces the mirror only when it differs from
/// it as JSON (key order and whitespace ignored), so a re-ordered body marks nothing. A working copy is modified when its
/// content differs from the content it started from, and server-changed when its base version is not the mirror's.
/// </remarks>
public sealed partial class LocalScenarioStore
{
    private const string IndexFileName = "index.json";
    private const string ServerFolder = "server";
    private const string LocalFolder = "local";
    private const string SidecarSuffix = ".meta.json";

    /// <summary>
    /// The name suffix of a working copy's scenario sidecar kept beside it, <c>{id}.sidecar.json</c>, which holds the
    /// copy's YAAT-only parts. Not the copy's <c>.meta.json</c> store record.
    /// </summary>
    public const string ScenarioSidecarSuffix = ".sidecar.json";
    private const string BaseSuffix = ".base";
    private const string BackupsFolder = "_backups";
    private const string BackupStampFormat = "yyyyMMdd-HHmmss-fff";
    private const string ScenarioSidecarBackupFolder = "sidecar";

    /// <summary>The backups kept per scenario when no count is set.</summary>
    public const int DefaultBackupsKept = 10;

    /// <summary>The most backups a store keeps per scenario.</summary>
    public const int MaxBackupsKept = 100;

    private static readonly ILogger Log = SimLog.CreateLogger<LocalScenarioStore>();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // One lock per root folder, shared by every store over it, because the index is a file they all read and rewrite.
    private static readonly ConcurrentDictionary<string, Lock> RootLocks = new(StringComparer.OrdinalIgnoreCase);

    private readonly Lock _gate;
    private readonly TimeProvider _time;
    private readonly Func<int>? _backupsKept;
    private readonly string? _bundledArtccsFolder;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalScenarioStore"/> class over <c>scenarios/</c> under the YAAT
    /// app-data folder.
    /// </summary>
    public LocalScenarioStore()
        : this(rootDir: null) { }

    /// <summary>Initializes a new instance of the <see cref="LocalScenarioStore"/> class with the system clock and the default backup count.</summary>
    /// <param name="rootDir">The store's root folder, or null for <c>scenarios/</c> under the YAAT app-data folder.</param>
    /// <exception cref="InvalidOperationException">The root is under the app-data <c>cache/</c> folder.</exception>
    public LocalScenarioStore(string? rootDir)
        : this(rootDir, TimeProvider.System, backupsKept: null, bundledArtccsFolder: null) { }

    /// <summary>Initializes a new instance of the <see cref="LocalScenarioStore"/> class.</summary>
    /// <remarks>
    /// Before a write replaces or deletes a working copy's text, the old text is kept in
    /// <c>{root}/_backups/{artccId}/{id}/{yyyyMMdd-HHmmss-fff}.json</c> (UTC), unless it is the newest backup's text; the
    /// newest <paramref name="backupsKept"/> of a scenario are kept. A backup that cannot be written stops the write.
    /// </remarks>
    /// <param name="rootDir">The store's root folder, or null for <c>scenarios/</c> under the YAAT app-data folder.</param>
    /// <param name="timeProvider">The clock a backup is named by.</param>
    /// <param name="backupsKept">
    /// How many backups to keep per scenario, read at each backup and clamped to 0 to 100 (0 keeps none and writes none);
    /// null for 10.
    /// </param>
    /// <param name="bundledArtccsFolder">
    /// The ARTCCs folder of the scenario sidecars YAAT ships (<c>{ARTCC}/Scenarios/{id}.json</c>), which a working copy made
    /// from the server version takes once as its local sidecar; null for none.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The root is under the app-data <c>cache/</c> folder.</exception>
    public LocalScenarioStore(string? rootDir, TimeProvider timeProvider, Func<int>? backupsKept, string? bundledArtccsFolder)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        string root = Path.GetFullPath(rootDir ?? YaatPaths.Combine("scenarios"));
        string cache = Path.GetFullPath(YaatPaths.Combine("cache"));
        if (IsUnder(root, cache))
        {
            throw new InvalidOperationException(
                $"The scenario store root {root} is under the cache folder {cache}; scenarios are user data and never live under cache."
            );
        }

        RootDirectory = root;
        _gate = RootLocks.GetOrAdd(Path.TrimEndingDirectorySeparator(root), _ => new Lock());
        _time = timeProvider;
        _backupsKept = backupsKept;
        _bundledArtccsFolder = bundledArtccsFolder;
    }

    /// <summary>Gets the store's root folder; each ARTCC has a folder under it.</summary>
    public string RootDirectory { get; }

    /// <summary>
    /// Whether <paramref name="id"/> is a valid scenario or profile id: letters, digits, '_' and '-' only, and not a
    /// Windows reserved device name (CON, PRN, AUX, NUL, COM1-9, LPT1-9, any case). An ARTCC folder id is a valid id
    /// that does not start with '_'.
    /// </summary>
    /// <param name="id">The id to check.</param>
    /// <returns>True when the id can name a file of the store.</returns>
    public static bool IsValidId(string? id) => StoreFiles.IsValidId(id);

    /// <summary>The full path of a scenario's server mirror file, whether or not it exists.</summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The scenario id.</param>
    /// <returns>The path of <c>{root}/{artccId}/server/{id}.json</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="artccId"/> or <paramref name="id"/> is not a valid id.</exception>
    public string GetMirrorPath(string artccId, string id)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        return MirrorPath(dir, id);
    }

    /// <summary>The version of a mirror text: the lower-case hex SHA-256 of its UTF-8 bytes.</summary>
    /// <param name="text">The mirror text.</param>
    /// <returns>The version.</returns>
    public static string ComputeVersion(string text) => ScenarioFileStamp.Of(text);

    /// <summary>
    /// Applies one server body for <paramref name="id"/>, the refresh step: a new id writes the mirror, a body equal to
    /// the mirror as JSON leaves it untouched, and a changed body replaces the mirror atomically with a new version.
    /// Working copies are never touched; one derived from <paramref name="id"/> is reported server-changed.
    /// </summary>
    /// <param name="artccId">The ARTCC the body was listed under; the folder it is kept in.</param>
    /// <param name="id">The scenario id the body was fetched for.</param>
    /// <param name="body">The body text data-api sent.</param>
    /// <returns>What the body did to the store, and any file problem found on the way.</returns>
    /// <exception cref="ArgumentException"><paramref name="artccId"/> is not a valid id.</exception>
    public ServerApplyResult ApplyServerBody(string artccId, string id, string body)
    {
        string dir = ArtccDirectory(artccId);
        ArgumentNullException.ThrowIfNull(body);
        if (!StoreFiles.IsValidId(id))
        {
            return Rejected(UnusableIdText);
        }

        string? reason = CheckScenario(body, out JsonObject? scenario);
        if (reason is not null)
        {
            return Rejected(reason);
        }

        string bodyId = TextOf(scenario!, "id");
        if (!string.Equals(bodyId, id, StringComparison.Ordinal))
        {
            return Rejected($"vNAS sent another scenario for this one (its id is {bodyId})");
        }

        LogArtccMismatch(artccId, id, scenario!);
        lock (_gate)
        {
            return ApplyLocked(dir, id, body, scenario!);
        }
    }

    /// <summary>
    /// Flags every mirror entry whose id is not in <paramref name="serverIds"/> as gone from the server, and clears the
    /// flag on the others. Nothing is deleted.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="serverIds">The ids the server lists now.</param>
    /// <returns>The ids gone from the server, and any file problem found on the way.</returns>
    public MarkGoneResult MarkGoneFromServer(string artccId, IReadOnlyCollection<string> serverIds)
    {
        string dir = ArtccDirectory(artccId);
        ArgumentNullException.ThrowIfNull(serverIds);
        var present = new HashSet<string>(serverIds, StringComparer.Ordinal);
        lock (_gate)
        {
            var problems = new List<StoreProblem>();
            StoreIndexFile index = LoadIndex(dir, problems, out _);
            var missing = new List<string>();
            bool changed = false;
            for (int i = 0; i < index.Mirrors.Count; i++)
            {
                MirrorEntry entry = index.Mirrors[i];
                bool gone = !present.Contains(entry.Id);
                if (gone)
                {
                    missing.Add(entry.Id);
                }

                if (entry.GoneFromServer != gone)
                {
                    index.Mirrors[i] = entry with { GoneFromServer = gone };
                    changed = true;
                }
            }

            if (changed)
            {
                SaveIndex(dir, index);
            }

            return new MarkGoneResult(missing, problems);
        }
    }

    /// <summary>
    /// Starts a working copy of a server scenario: the mirror's text as the copy's text and as its base text, the mirror's
    /// version as the copy's base version. The scenario sidecar YAAT ships for the id (in the store's bundled ARTCCs folder),
    /// when there is one, is copied once to the copy's local sidecar (<see cref="GetScenarioSidecarPath"/>) unless it already
    /// has one.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="serverId">The mirrored scenario's id; the copy takes the same id.</param>
    /// <exception cref="InvalidOperationException">There is no readable mirror of the scenario, or the copy exists.</exception>
    public void CreateWorkingCopy(string artccId, string serverId)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(serverId);
        lock (_gate)
        {
            string mirrorPath = MirrorPath(dir, serverId);
            if (!File.Exists(mirrorPath))
            {
                throw new InvalidOperationException($"There is no server copy of {serverId} at {mirrorPath}.");
            }

            string text = File.ReadAllText(mirrorPath);
            string? reason = CheckScenario(text, out JsonObject? scenario);
            if (reason is not null)
            {
                throw new InvalidOperationException($"The server copy is corrupt, {reason} ({mirrorPath}).");
            }

            string localPath = LocalPath(dir, serverId);
            if (File.Exists(localPath))
            {
                throw new InvalidOperationException($"A working copy already exists at {localPath}.");
            }

            // The sidecar goes first: a crash between the two leaves an orphan sidecar, reported and overwritten by the
            // next attempt, rather than a copy that has lost its origin.
            WriteSidecar(dir, serverId, new WorkingCopySidecar(serverId, ComputeVersion(text), ComputeContentHash(scenario!), null, null));

            // The base text goes before the copy: a crash between them leaves an unlisted .base file rather than a copy
            // that has silently lost its base and merges two-way.
            StoreFiles.WriteAtomically(BasePath(dir, serverId), text);
            StoreFiles.WriteAtomically(localPath, text);
            SeedScenarioSidecar(dir, artccId, serverId, serverId);
        }
    }

    // Copies the text of the scenario sidecar YAAT ships for a server scenario, unchanged, to a working copy's local sidecar,
    // once: nothing with no bundled folder, no bundled file for the id, or a local sidecar already there. A seed that fails
    // is logged and leaves the copy without one. The caller holds the store's lock.
    private void SeedScenarioSidecar(string dir, string artccId, string serverId, string id)
    {
        string target = ScenarioSidecarFilePath(dir, id);
        if ((_bundledArtccsFolder is null) || File.Exists(target))
        {
            return;
        }

        string? bundledSidecarPath = ScenarioSidecarFiles.FindBundled(_bundledArtccsFolder, artccId, serverId);
        if (bundledSidecarPath is null)
        {
            return;
        }

        try
        {
            _ = StoreFiles.TryCreateAtomically(target, File.ReadAllText(bundledSidecarPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.CopyingTheBundledScenarioSidecarTo(ex, bundledSidecarPath, id);
        }
    }

    /// <summary>
    /// Writes a working copy's text, keeping its sidecar; a copy with no sidecar gets a local-only one (no origin id). The
    /// copy's old text is backed up first.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="json">The scenario JSON to keep.</param>
    /// <exception cref="IOException">The backup of the old text could not be written; nothing was written.</exception>
    public void SaveWorkingCopy(string artccId, string id, string json) =>
        _ = SaveWorkingCopyCore(artccId, id, json, expectedStamp: null, forceBackup: false);

    /// <summary>
    /// Writes a working copy's text as <see cref="SaveWorkingCopy"/> does, but only when the copy on disk still has
    /// <paramref name="expectedStamp"/>; the check is made under the store's lock, before the backup and the first byte.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="json">The scenario JSON to keep.</param>
    /// <param name="expectedStamp">
    /// The copy's stamp when the caller last read or wrote it (<see cref="ScenarioFileStamp"/>), or
    /// <see cref="ScenarioFileStamp.Absent"/> when there was no copy.
    /// </param>
    /// <returns>
    /// <see cref="WorkingCopySaveStatus.Saved"/> with the stamp of <paramref name="json"/>, or
    /// <see cref="WorkingCopySaveStatus.ChangedOnDisk"/> with the copy's current stamp when nothing was written.
    /// </returns>
    /// <param name="forceBackup">
    /// Backs the old text up even when backups are set to 0, and that backup is not pruned by this save: for a save that
    /// moves parts out of the copy.
    /// </param>
    /// <exception cref="IOException">The backup of the old text could not be written; nothing was written.</exception>
    public WorkingCopySaveResult TrySaveWorkingCopy(string artccId, string id, string json, string expectedStamp, bool forceBackup)
    {
        ArgumentNullException.ThrowIfNull(expectedStamp);
        return SaveWorkingCopyCore(artccId, id, json, expectedStamp, forceBackup);
    }

    // The one save of a working copy's text; a null expected stamp writes whatever is on disk.
    private WorkingCopySaveResult SaveWorkingCopyCore(string artccId, string id, string json, string? expectedStamp, bool forceBackup)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        ArgumentNullException.ThrowIfNull(json);
        int kept = BackupsKept();
        lock (_gate)
        {
            string path = LocalPath(dir, id);
            if ((expectedStamp is not null) && (ScenarioFileStamp.OfFile(path) is var current) && (current != expectedStamp))
            {
                return new WorkingCopySaveResult(WorkingCopySaveStatus.ChangedOnDisk, current);
            }

            BackUpWorkingCopy(dir, id, kept, forceBackup);
            StoreFiles.WriteAtomically(path, json);
            if (!File.Exists(SidecarPath(dir, id)))
            {
                WriteSidecar(dir, id, LocalOnlySidecar);
            }
        }

        return new WorkingCopySaveResult(WorkingCopySaveStatus.Saved, ScenarioFileStamp.Of(json));
    }

    /// <summary>
    /// Reads the text a working copy's export is built from: the copy and, beside it, its scenario sidecar, read together
    /// under the store's lock.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>The copy's text and its scenario sidecar's text, null when it has none.</returns>
    /// <exception cref="InvalidOperationException">There is no working copy with that id.</exception>
    public ScenarioExportSource ReadExportSource(string artccId, string id)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        lock (_gate)
        {
            string path = LocalPath(dir, id);
            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"There is no working copy {id} at {path}.");
            }

            return new ScenarioExportSource(File.ReadAllText(path), ReadScenarioSidecarText(dir, id));
        }
    }

    /// <summary>
    /// Records that a working copy was exported as it was built: its sidecar keeps the time and the content hash of the
    /// copy text and scenario-sidecar text the export was built from, so the copy has unexported changes again once either
    /// differs. Its origin and base are left as they were; a copy with no sidecar gets a local-only one.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="at">When the export was written.</param>
    /// <param name="source">The copy and scenario-sidecar text the export was built from.</param>
    /// <exception cref="InvalidOperationException">
    /// The working copy is missing or not a readable scenario, or its sidecar is corrupt; nothing is written.
    /// </exception>
    public void RecordExport(string artccId, string id, DateTimeOffset at, ScenarioExportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        lock (_gate)
        {
            string path = LocalPath(dir, id);
            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"There is no working copy {id} at {path}.");
            }

            string? reason = CheckScenario(source.CopyText, out JsonObject? scenario);
            if (reason is not null)
            {
                throw new InvalidOperationException($"{ExportUnmarkedText}: the working copy is damaged, {reason} ({path}).");
            }

            WorkingCopySidecar sidecar = ReadSidecarForUpdate(dir, id, ExportUnmarkedText);
            string hash = ComputeExportHash(ComputeContentHash(scenario!), source.SidecarText);
            WriteSidecar(dir, id, sidecar with { LastExport = at, LastExportHash = hash });
            Log.RecordedAnExportOfWorkingCopy(id, artccId);
        }
    }

    /// <summary>
    /// Applies a merge to a working copy, but only when the copy on disk still has <paramref name="expectedStamp"/>, the
    /// stamp of mine as the merge read it: it takes <paramref name="mergedJson"/> as its text, and
    /// <paramref name="newBaseText"/> at its own mirror version as the server version it was merged onto, in its base text
    /// file and its sidecar, so the copy stops reading server-changed. The export record is left as it was, so a merged
    /// copy whose text is not what it exported reads as having unexported changes. The stamp is checked under the store's
    /// lock, after the refusals below and before the backups and the first byte.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="mergedJson">The merged scenario text, saved as the working copy.</param>
    /// <param name="newBaseText">The server text the merge started from, kept as the copy's base text.</param>
    /// <param name="expectedStamp">The copy's stamp (<see cref="ScenarioFileStamp"/>) when the merge read it.</param>
    /// <returns>
    /// <see cref="WorkingCopySaveStatus.Saved"/> with the stamp of the text written, which is
    /// <paramref name="mergedJson"/> repaired; or <see cref="WorkingCopySaveStatus.ChangedOnDisk"/> with the copy's current
    /// stamp when nothing was written and no backup taken.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The working copy is missing or not a readable scenario, either text is not a readable scenario, its sidecar is
    /// corrupt, or the copy has no server origin; nothing is written.
    /// </exception>
    /// <exception cref="IOException">The backup of the copy's old text could not be written; nothing was written.</exception>
    public WorkingCopySaveResult TryApplyMerge(string artccId, string id, string mergedJson, string newBaseText, string expectedStamp)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        ArgumentNullException.ThrowIfNull(mergedJson);
        ArgumentNullException.ThrowIfNull(newBaseText);
        ArgumentNullException.ThrowIfNull(expectedStamp);

        // The merge copies values out of the working copy, which an older YAATEdit import stored with empty numbers as null;
        // the editor and Load read what is stored here, so the merged text is repaired first.
        mergedJson = ScenarioNullNormalizer.Repair(mergedJson, out _);
        string baseContentHash = CheckMergeTexts(mergedJson, newBaseText);
        string newBaseVersion = ComputeVersion(newBaseText);
        int kept = BackupsKept();
        lock (_gate)
        {
            string path = LocalPath(dir, id);
            WorkingCopySidecar sidecar = MergeTargetSidecar(dir, id, path);
            string current = ScenarioFileStamp.OfFile(path);
            if (current != expectedStamp)
            {
                return new WorkingCopySaveResult(WorkingCopySaveStatus.ChangedOnDisk, current);
            }

            BackUpWorkingCopy(dir, id, kept, force: false);
            BackUpScenarioSidecar(dir, id, kept, force: false);
            StoreFiles.WriteAtomically(BasePath(dir, id), newBaseText);
            StoreFiles.WriteAtomically(path, mergedJson);
            WriteSidecar(dir, id, sidecar with { BaseVersion = newBaseVersion, BaseContentHash = baseContentHash });
            Log.AppliedAMergeToWorkingCopy(id, artccId);
        }

        return new WorkingCopySaveResult(WorkingCopySaveStatus.Saved, ScenarioFileStamp.Of(mergedJson));
    }

    // A merge's texts, checked before the lock: the merged text and the new base read as scenarios; returns the base's
    // content hash. Either that fails throws, nothing written.
    private static string CheckMergeTexts(string mergedJson, string newBaseText)
    {
        if (CheckScenario(mergedJson, out _) is { } mergedReason)
        {
            throw new InvalidOperationException($"The merged scenario is not readable ({mergedReason}); nothing was written.");
        }

        if (CheckScenario(newBaseText, out JsonObject? newBase) is { } baseReason)
        {
            throw new InvalidOperationException($"The new base text is not readable ({baseReason}); nothing was written.");
        }

        return ComputeContentHash(newBase!);
    }

    // The working copy a merge applies to, under the lock: its sidecar. A copy that is missing or corrupt, a corrupt
    // sidecar, or a copy with no server origin throws, nothing written.
    private static WorkingCopySidecar MergeTargetSidecar(string dir, string id, string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"There is no working copy {id} at {path}.");
        }

        string? reason = CheckScenario(File.ReadAllText(path), out _);
        if (reason is not null)
        {
            throw new InvalidOperationException($"Nothing was written: the working copy is damaged, {reason} ({path}).");
        }

        WorkingCopySidecar sidecar = ReadSidecarForUpdate(dir, id, "Nothing was written");
        if (sidecar.OriginId is null)
        {
            // A merge records a server base, so it needs a copy with a server origin; a local-only copy (or one whose
            // sidecar is missing) saves through SaveWorkingCopy instead.
            throw new InvalidOperationException($"Working copy {id} has no server origin, so there is no base to merge onto; nothing was written.");
        }

        return sidecar;
    }

    /// <summary>
    /// Lists an ARTCC's mirror and working copies with their state, rebuilding a missing or corrupt index (a corrupt one
    /// is kept as <c>index.json.corrupt-{UTC stamp}</c>). Each mirror file is checked against the index: a listed file
    /// that is missing, unreadable, not a scenario or holding another scenario's id is listed
    /// <see cref="MirrorListing.Corrupt"/>, an entry whose version is behind its file's text is corrected, and a readable
    /// file the index lacks is added to it; each problem is reported.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <returns>The listing, whether the index was rebuilt, and every file problem found.</returns>
    public ArtccStoreListing Load(string artccId)
    {
        string dir = ArtccDirectory(artccId);
        lock (_gate)
        {
            var problems = new List<StoreProblem>();
            StoreIndexFile index = LoadIndex(dir, problems, out bool rebuilt);
            List<MirrorListing> mirrors = rebuilt
                ? [.. index.Mirrors.Select(m => new MirrorListing(m, false))]
                : ReconcileMirrors(dir, index, problems);
            List<WorkingCopyEntry> copies = ListWorkingCopies(dir, index, problems);
            return new ArtccStoreListing(artccId, [.. mirrors.OrderBy(m => m.Mirror.Id, StringComparer.Ordinal)], copies, rebuilt, problems);
        }
    }

    // Checks every indexed mirror's file, correcting an entry whose version is behind the file's text, and adds the
    // readable mirror files the index lacks to it; the index is saved once when anything in it changed.
    private static List<MirrorListing> ReconcileMirrors(string dir, StoreIndexFile index, List<StoreProblem> problems)
    {
        var listed = new List<MirrorListing>();
        bool changed = false;
        for (int i = 0; i < index.Mirrors.Count; i++)
        {
            MirrorEntry entry = index.Mirrors[i];
            string? reason = CheckIndexedMirror(MirrorPath(dir, entry.Id), entry.Id, out string? version);
            if (reason is not null)
            {
                problems.Add(new StoreProblem($"{ServerFolder}/{entry.Id}.json", reason));
            }
            else if (!string.Equals(version, entry.Version, StringComparison.Ordinal))
            {
                LogVersionCorrected(entry.Id);
                entry = entry with { Version = version! };
                index.Mirrors[i] = entry;
                changed = true;
            }

            listed.Add(new MirrorListing(entry, reason is not null));
        }

        var known = new HashSet<string>(index.Mirrors.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        List<MirrorEntry> unlisted = ScanServerFolder(dir, known, problems, reportAdded: true);
        index.Mirrors.AddRange(unlisted);
        listed.AddRange(unlisted.Select(e => new MirrorListing(e, false)));
        if (changed || (unlisted.Count > 0))
        {
            SaveIndex(dir, index);
        }

        return listed;
    }

    // Why an indexed mirror cannot be listed, or null with the version of its text when it can.
    private static string? CheckIndexedMirror(string path, string id, out string? version)
    {
        version = null;
        if (!File.Exists(path))
        {
            return "the downloaded file is missing; press Refresh to download it again";
        }

        if (!TryReadMirror(path, id, out string? text, out _, out string? reason))
        {
            return reason;
        }

        version = ComputeVersion(text);
        return null;
    }

    // Whether the mirror file is a scenario whose own id is id: its text and scenario when it is, else why it cannot be
    // used, the one reason every reader of a mirror reports.
    private static bool TryReadMirror(
        string path,
        string id,
        [NotNullWhen(true)] out string? text,
        [NotNullWhen(true)] out JsonObject? scenario,
        [NotNullWhen(false)] out string? reason
    )
    {
        scenario = null;
        reason = null;
        text = TryReadText(path, out string? failure);
        if (text is null)
        {
            // TryReadText sets the failure whenever it returns null.
            reason = failure!;
            return false;
        }

        string? corrupt = CheckScenario(text, out JsonObject? parsed);
        if (corrupt is not null)
        {
            reason = corrupt;
            return false;
        }

        JsonObject mirror = parsed!;
        string bodyId = TextOf(mirror, "id");
        if (!string.Equals(bodyId, id, StringComparison.Ordinal))
        {
            reason = $"the file holds another scenario (its id is {bodyId})";
            return false;
        }

        scenario = mirror;
        return true;
    }

    // The file's text, or null with the reason when it is locked or access is denied.
    private static string? TryReadText(string path, out string? failure)
    {
        failure = null;
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.MirrorFileCouldNotBeRead(ex, path);

            failure = "unreadable: " + ex.Message;
            return null;
        }
    }

    private static void LogVersionCorrected(string id) => Log.TheIndexVersionOfMirrorWas(id);

    private static ServerApplyResult ApplyLocked(string dir, string id, string body, JsonObject scenario)
    {
        var problems = new List<StoreProblem>();
        StoreIndexFile index = LoadIndex(dir, problems, out _);
        string mirrorPath = MirrorPath(dir, id);
        (bool exists, string existingText, JsonObject? existing) = ReadMirror(mirrorPath, id, problems);
        var entry = new MirrorEntry(id, TextOf(scenario, "name"), ComputeVersion(body), false);
        if ((existing is not null) && JsonNode.DeepEquals(existing, scenario))
        {
            if (Upsert(index, entry with { Version = ComputeVersion(existingText) }))
            {
                SaveIndex(dir, index);
            }

            return new ServerApplyResult(ServerApplyOutcome.Unchanged, null, problems);
        }

        StoreFiles.WriteAtomically(mirrorPath, body);
        Upsert(index, entry);
        SaveIndex(dir, index);
        if (!exists)
        {
            return new ServerApplyResult(ServerApplyOutcome.Added, null, problems);
        }

        bool copyBehind = HasCopyBehind(dir, id, entry.Version, problems);
        return new ServerApplyResult(copyBehind ? ServerApplyOutcome.ServerChanged : ServerApplyOutcome.Updated, null, problems);
    }

    private static (bool Exists, string Text, JsonObject? Scenario) ReadMirror(string mirrorPath, string id, List<StoreProblem> problems)
    {
        if (!File.Exists(mirrorPath))
        {
            return (false, "", null);
        }

        string text = File.ReadAllText(mirrorPath);
        string? reason = CheckScenario(text, out JsonObject? scenario);
        if (reason is not null)
        {
            problems.Add(new StoreProblem($"{ServerFolder}/{id}.json", reason + "; downloaded again"));
        }

        return (true, text, scenario);
    }

    private static bool Upsert(StoreIndexFile index, MirrorEntry entry)
    {
        int at = index.Mirrors.FindIndex(m => string.Equals(m.Id, entry.Id, StringComparison.Ordinal));
        if (at < 0)
        {
            index.Mirrors.Add(entry);
            return true;
        }

        if (index.Mirrors[at] == entry)
        {
            return false;
        }

        index.Mirrors[at] = entry;
        return true;
    }

    // Whether a working copy started from serverId has a base version other than the new mirror version.
    private static bool HasCopyBehind(string dir, string serverId, string newVersion, List<StoreProblem> problems)
    {
        foreach (string id in SidecarIdsWithCopy(dir, problems))
        {
            WorkingCopySidecar sidecar = ReadSidecar(dir, id, problems);
            if (
                string.Equals(sidecar.OriginId, serverId, StringComparison.Ordinal)
                && !string.Equals(sidecar.BaseVersion, newVersion, StringComparison.Ordinal)
            )
            {
                return true;
            }
        }

        return false;
    }

    // The ids of the sidecars that sit beside their working copy; each sidecar without one is reported.
    private static List<string> SidecarIdsWithCopy(string dir, List<StoreProblem> problems)
    {
        string localDir = Path.Combine(dir, LocalFolder);
        if (!Directory.Exists(localDir))
        {
            return [];
        }

        var ids = new List<string>();
        foreach (string path in Directory.EnumerateFiles(localDir, "*" + SidecarSuffix).Order(StringComparer.Ordinal))
        {
            string id = Path.GetFileName(path)[..^SidecarSuffix.Length];
            if (File.Exists(LocalPath(dir, id)))
            {
                ids.Add(id);
            }
            else
            {
                problems.Add(new StoreProblem($"{LocalFolder}/{id}{SidecarSuffix}", "its working copy is missing, so YAAT ignores this file"));
            }
        }

        return ids;
    }

    private static List<WorkingCopyEntry> ListWorkingCopies(string dir, StoreIndexFile index, List<StoreProblem> problems)
    {
        string localDir = Path.Combine(dir, LocalFolder);
        if (!Directory.Exists(localDir))
        {
            return [];
        }

        // Reports each sidecar whose working copy is gone.
        _ = SidecarIdsWithCopy(dir, problems);

        var versions = index.Mirrors.ToDictionary(m => m.Id, m => m.Version, StringComparer.Ordinal);
        var copies = new List<WorkingCopyEntry>();
        foreach (string path in Directory.EnumerateFiles(localDir, "*.json").Order(StringComparer.Ordinal))
        {
            if (
                !path.EndsWith(SidecarSuffix, StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(ScenarioSidecarSuffix, StringComparison.OrdinalIgnoreCase)
            )
            {
                copies.Add(ReadWorkingCopy(dir, path, versions, problems));
            }
        }

        return copies;
    }

    private static WorkingCopyEntry ReadWorkingCopy(string dir, string path, Dictionary<string, string> versions, List<StoreProblem> problems)
    {
        string fileName = Path.GetFileName(path);
        string id = Path.GetFileNameWithoutExtension(path);
        WorkingCopySidecar sidecar = ReadSidecar(dir, id, problems);
        string? reason = CheckScenario(File.ReadAllText(path), out JsonObject? scenario);
        if (reason is not null)
        {
            problems.Add(new StoreProblem($"{LocalFolder}/{fileName}", reason));
        }

        string? hash = (scenario is null) ? null : ComputeContentHash(scenario);
        bool modified = (hash is not null) && (sidecar.BaseContentHash is not null) && (hash != sidecar.BaseContentHash);

        // Against the last export, which covers the copy and its scenario sidecar, else the content it started from, which
        // is the copy alone; a copy with neither exists nowhere on vNAS.
        string? exportHash = (hash is null) ? null : CurrentExportHash(hash, dir, id, sidecar);
        bool unexported = (exportHash is not null) && (exportHash != (sidecar.LastExportHash ?? sidecar.BaseContentHash));
        return new WorkingCopyEntry(
            id,
            sidecar.OriginId,
            sidecar.BaseVersion,
            modified,
            IsServerChanged(sidecar, versions),
            reason is not null,
            unexported,
            sidecar.LastExport
        );
    }

    private static bool IsServerChanged(WorkingCopySidecar sidecar, Dictionary<string, string> versions) =>
        (sidecar.OriginId is not null)
        && (sidecar.BaseVersion is not null)
        && versions.TryGetValue(sidecar.OriginId, out string? version)
        && !string.Equals(version, sidecar.BaseVersion, StringComparison.Ordinal);

    private static WorkingCopySidecar ReadSidecar(string dir, string id, List<StoreProblem> problems)
    {
        string path = SidecarPath(dir, id);
        string fileName = $"{LocalFolder}/{id}{SidecarSuffix}";
        if (!File.Exists(path))
        {
            problems.Add(new StoreProblem(fileName, "missing; the link to the server version is lost and the copy counts as local-only"));
            return LocalOnlySidecar;
        }

        try
        {
            return DeserializeSidecar(path);
        }
        catch (JsonException ex)
        {
            problems.Add(
                new StoreProblem(fileName, "damaged (" + ex.Message + "); the link to the server version is lost and the copy counts as local-only")
            );
            return LocalOnlySidecar;
        }
    }

    private static WorkingCopySidecar DeserializeSidecar(string path) =>
        JsonSerializer.Deserialize<WorkingCopySidecar>(File.ReadAllText(path), JsonOptions) ?? throw new JsonException("the sidecar is null");

    // The sidecar a change is written over: a missing one reads as local-only, a corrupt one is refused rather than
    // overwritten, so the file stays for the author to look at. A refusal leads with what was not done.
    private static WorkingCopySidecar ReadSidecarForUpdate(string dir, string id, string verdict)
    {
        string path = SidecarPath(dir, id);
        if (!File.Exists(path))
        {
            return LocalOnlySidecar;
        }

        try
        {
            return DeserializeSidecar(path);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{verdict}: the sidecar is corrupt, {ex.Message} ({LocalFolder}/{id}{SidecarSuffix}).", ex);
        }
    }

    private static void WriteSidecar(string dir, string id, WorkingCopySidecar sidecar) =>
        StoreFiles.WriteAtomically(SidecarPath(dir, id), JsonSerializer.Serialize(sidecar, JsonOptions));

    private static StoreIndexFile LoadIndex(string dir, List<StoreProblem> problems, out bool rebuilt)
    {
        string path = Path.Combine(dir, IndexFileName);
        rebuilt = false;
        if (!File.Exists(path))
        {
            StoreIndexFile fresh = Rebuild(dir, problems);
            if (HasAnyScenarioFile(dir))
            {
                rebuilt = true;
                problems.Add(new StoreProblem(IndexFileName, "missing; YAAT rebuilt the scenario list from the files on disk"));
                SaveIndex(dir, fresh);
            }

            return fresh;
        }

        string? reason = TryReadIndex(path, out StoreIndexFile? read);
        if (read is not null)
        {
            return read;
        }

        string kept = KeepCorruptIndex(dir, path);
        StoreIndexFile index = Rebuild(dir, problems);
        problems.Add(new StoreProblem(IndexFileName, $"damaged ({reason}); YAAT rebuilt the scenario list and kept the old file as {kept}"));
        SaveIndex(dir, index);
        rebuilt = true;
        return index;
    }

    private static string? TryReadIndex(string path, out StoreIndexFile? index)
    {
        index = null;
        try
        {
            StoreIndexFile? read = JsonSerializer.Deserialize<StoreIndexFile>(File.ReadAllText(path), JsonOptions);
            if (read?.Mirrors is null)
            {
                return "it lists no server versions";
            }

            if (!read.Mirrors.All(IsUsableEntry))
            {
                return "an entry has no valid id, name or version";
            }

            index = read;
            return null;
        }
        catch (JsonException ex)
        {
            return ex.Message;
        }
    }

    // An index entry may be null or lack fields: JSON deserialization does not enforce the record's non-null members.
    private static bool IsUsableEntry(MirrorEntry? m) =>
        (m is not null) && StoreFiles.IsValidId(m.Id) && (m.Name is not null) && (m.Version is not null);

    private static string KeepCorruptIndex(string dir, string path)
    {
        string kept = IndexFileName + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        File.Move(path, Path.Combine(dir, kept));
        Log.ScenarioIndexIsCorruptKeptAs(path, kept);

        return kept;
    }

    private static StoreIndexFile Rebuild(string dir, List<StoreProblem> problems) =>
        new() { Mirrors = ScanServerFolder(dir, known: [], problems, reportAdded: false) };

    // An entry for each readable mirror file whose id is not in known; each unreadable one is reported, not listed.
    private static List<MirrorEntry> ScanServerFolder(string dir, HashSet<string> known, List<StoreProblem> problems, bool reportAdded)
    {
        string serverDir = Path.Combine(dir, ServerFolder);
        if (!Directory.Exists(serverDir))
        {
            return [];
        }

        var found = new List<MirrorEntry>();
        foreach (string path in Directory.EnumerateFiles(serverDir, "*.json").Order(StringComparer.Ordinal))
        {
            if (!known.Contains(Path.GetFileNameWithoutExtension(path)) && (ReadMirrorFile(path, problems, reportAdded) is { } entry))
            {
                found.Add(entry);
            }
        }

        return found;
    }

    // The entry for one mirror file, or null (and a reported problem) when it is not a readable scenario.
    private static MirrorEntry? ReadMirrorFile(string path, List<StoreProblem> problems, bool reportAdded)
    {
        string fileName = $"{ServerFolder}/{Path.GetFileName(path)}";
        string id = Path.GetFileNameWithoutExtension(path);
        string note = reportAdded ? UnlistedNote : "";
        if (!StoreFiles.IsValidId(id))
        {
            problems.Add(new StoreProblem(fileName, note + "the file name is not a valid scenario id"));
            return null;
        }

        if (!TryReadMirror(path, id, out string? text, out JsonObject? scenario, out string? reason))
        {
            problems.Add(new StoreProblem(fileName, note + reason));
            return null;
        }

        if (reportAdded)
        {
            problems.Add(new StoreProblem(fileName, note + "added to it"));
        }

        return new MirrorEntry(id, TextOf(scenario, "name"), ComputeVersion(text), false);
    }

    // Under the root lock, before a write replaces or deletes a working copy: its text goes to the scenario's backup folder
    // unless there is no copy, backups are off, or the newest backup already holds that text; then the oldest past the
    // count (read by the caller before it took the lock) are removed. A forced backup is taken even with backups off, and
    // then nothing is pruned. A backup that cannot be written throws, so the caller writes nothing.
    private void BackUpWorkingCopy(string dir, string id, int kept, bool force)
    {
        string path = LocalPath(dir, id);
        if (((kept == 0) && !force) || !File.Exists(path))
        {
            return;
        }

        BackUpFile(path, Path.Combine(RootDirectory, BackupsFolder, Path.GetFileName(dir), id), id, kept);
    }

    // Beside each backup of a working copy: its local scenario sidecar goes to the backup folder's sidecar/ subfolder by
    // the same rules (skipped with backups off unless forced, with no local sidecar, or when the newest sidecar backup
    // holds its bytes; pruned to the same count in its own folder). The copy backups' top-folder listing never sees it.
    private void BackUpScenarioSidecar(string dir, string id, int kept, bool force)
    {
        string path = ScenarioSidecarFilePath(dir, id);
        if (((kept == 0) && !force) || !File.Exists(path))
        {
            return;
        }

        BackUpFile(path, Path.Combine(RootDirectory, BackupsFolder, Path.GetFileName(dir), id, ScenarioSidecarBackupFolder), id, kept);
    }

    // Copies a file to a backup folder unless the newest backup there holds its bytes, then prunes past the count (none
    // with a count of 0). A backup that cannot be written throws, so the caller writes nothing.
    private void BackUpFile(string path, string folder, string id, int kept)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            List<string> backups = ListBackups(folder);
            if ((backups.Count > 0) && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(backups[^1])))
            {
                return;
            }

            string backup = FreeBackupPath(folder, backups);
            StoreFiles.CopyAtomically(path, backup);
            backups.Add(backup);
            if (kept > 0)
            {
                PruneBackups(backups, kept);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Not written: the backup of {id} failed: {ex.Message}", ex);
        }
    }

    // A scenario's backups, oldest first: their names are UTC stamps, which sort in time order. A file in the folder that
    // is not a stamp is never listed, counted, compared as the newest, or pruned.
    private static List<string> ListBackups(string folder) =>
        Directory.Exists(folder)
            ? [.. Directory.EnumerateFiles(folder, "*.json").Where(p => StampOf(p) is not null).Order(StringComparer.Ordinal)]
            : [];

    // The count of backups to keep per scenario, read from the caller's setting before the root lock is taken, so no
    // foreign code runs under it.
    private int BackupsKept() => Math.Clamp(_backupsKept?.Invoke() ?? DefaultBackupsKept, 0, MaxBackupsKept);

    // The backup file for now, to the millisecond, or for a millisecond after the newest backup when the clock is behind
    // it, so a new backup always sorts newest; a name already taken moves to the next free millisecond.
    private string FreeBackupPath(string folder, List<string> backups)
    {
        DateTime stamp = _time.GetUtcNow().UtcDateTime;
        if ((backups.Count > 0) && (StampOf(backups[^1]) is { } newest) && (newest >= stamp))
        {
            stamp = newest.AddMilliseconds(1);
        }

        string path = Path.Combine(folder, stamp.ToString(BackupStampFormat, CultureInfo.InvariantCulture) + ".json");
        while (File.Exists(path))
        {
            stamp = stamp.AddMilliseconds(1);
            path = Path.Combine(folder, stamp.ToString(BackupStampFormat, CultureInfo.InvariantCulture) + ".json");
        }

        return path;
    }

    // The UTC time a backup's file name holds; null for a name that is not a stamp.
    private static DateTime? StampOf(string backup) =>
        DateTime.TryParseExact(
            Path.GetFileNameWithoutExtension(backup),
            BackupStampFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTime stamp
        )
            ? stamp
            : null;

    // Removes the oldest backups past the count; one that cannot be removed is logged and kept, since the backup the
    // write needed is already written.
    private static void PruneBackups(List<string> backups, int kept)
    {
        foreach (string old in backups.Take(backups.Count - kept))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.CouldNotRemoveTheOldScenario(ex, old);
            }
        }
    }

    private static bool HasAnyScenarioFile(string dir) =>
        Directory.Exists(dir)
        && Directory
            .EnumerateFiles(dir, "*.json", SearchOption.AllDirectories)
            .Any(p =>
                !Path.GetFileName(p).Equals(IndexFileName, StringComparison.Ordinal)
                && !p.EndsWith(ScenarioSidecarSuffix, StringComparison.OrdinalIgnoreCase)
            );

    private static void SaveIndex(string dir, StoreIndexFile index)
    {
        index.Mirrors.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        StoreFiles.WriteAtomically(Path.Combine(dir, IndexFileName), JsonSerializer.Serialize(index, JsonOptions));
    }

    /// <summary>
    /// The corrupt-file rule shared by bodies, mirrors and working copies: malformed JSON, a top-level value that is not
    /// an object, an object that names a key twice at the top level, or an object without a text <c>id</c> or <c>name</c>.
    /// Null when the text is a scenario.
    /// </summary>
    /// <param name="text">The scenario text.</param>
    /// <param name="scenario">The parsed scenario when the text is one; null otherwise.</param>
    /// <returns>Why the text is not a scenario; null when it is.</returns>
    public static string? CheckScenario(string text, out JsonObject? scenario)
    {
        scenario = null;
        JsonNode? node;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (RootRepeatedKey(document.RootElement) is { } key)
            {
                return $"not a scenario: the key \"{key}\" appears more than once at the top level";
            }

            node = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            return "not a scenario: malformed JSON (" + ex.Message + ")";
        }

        if (node is not JsonObject obj)
        {
            return "not a scenario: the top-level value is not an object";
        }

        if (!HasText(obj, "id") || !HasText(obj, "name"))
        {
            return "not a scenario: it has no id or no name";
        }

        scenario = obj;
        return null;
    }

    private static bool HasText(JsonObject obj, string key) =>
        (obj[key] is JsonValue value) && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text);

    private static string TextOf(JsonObject obj, string key) => obj[key]!.GetValue<string>();

    // The first key the root object of the document names twice, in document order, or null when it names each once; a root
    // that is not an object has no key. Keys compare by exact spelling, as JSON keys do.
    private static string? RootRepeatedKey(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                return property.Name;
            }
        }

        return null;
    }

    // The SHA-256 of the content with every object's keys sorted and every number in one form, so key order, whitespace
    // and number spelling (250.0, 250, 2.5e2) do not count.
    private static string ComputeContentHash(JsonNode node) => ComputeVersion(Canonical(node)!.ToJsonString());

    // The hash a copy's unexported changes are measured with: the one its last export recorded, which covers the copy and
    // its scenario sidecar, or, before it ever was exported, the copy alone: a sidecar exists nowhere on vNAS.
    private static string CurrentExportHash(string hash, string dir, string id, WorkingCopySidecar sidecar) =>
        (sidecar.LastExportHash is null) ? hash : ComputeExportHash(hash, ReadScenarioSidecarText(dir, id));

    // The hash the export record holds: the copy's own content hash, folded with the raw text of the scenario sidecar beside
    // it, so a copy whose sidecar alone changed has unexported changes again. A copy with no sidecar hashes as it always
    // did.
    private static string ComputeExportHash(string contentHash, string? sidecarText) =>
        (sidecarText is null) ? contentHash : ComputeVersion(contentHash + "\n" + sidecarText);

    // The raw text of the scenario sidecar beside a working copy, or null when it has none.
    private static string? ReadScenarioSidecarText(string dir, string id)
    {
        string path = ScenarioSidecarFilePath(dir, id);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static JsonNode? Canonical(JsonNode? node) =>
        node switch
        {
            JsonObject obj => new JsonObject(
                obj.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, Canonical(kv.Value)))
            ),
            JsonArray array => new JsonArray([.. array.Select(Canonical)]),
            JsonValue value when value.GetValueKind() == JsonValueKind.Number => CanonicalNumber(value),
            null => null,
            _ => node.DeepClone(),
        };

    // A number as its double value, which the serializer writes in its shortest round-trip form (an integer with no
    // fraction), with -0 as 0; a number a double cannot hold keeps its text.
    private static JsonNode CanonicalNumber(JsonValue value) =>
        (value.TryGetValue(out double number) && double.IsFinite(number)) ? JsonValue.Create((number == 0) ? 0d : number) : value.DeepClone();

    private static void LogArtccMismatch(string artccId, string id, JsonObject scenario)
    {
        if (NamesOtherArtcc(artccId, scenario) && Log.IsEnabled(LogLevel.Information))
        {
            Log.ScenarioNamesARTCCButWasListed(id, TextOf(scenario, "artccId"), artccId);
        }
    }

    // Whether the scenario's own artccId names an ARTCC other than artccId (letter case ignored); false when it has none.
    private static bool NamesOtherArtcc(string artccId, JsonObject scenario) =>
        HasText(scenario, "artccId") && !string.Equals(TextOf(scenario, "artccId"), artccId, StringComparison.OrdinalIgnoreCase);

    private static ServerApplyResult Rejected(string reason) => new(ServerApplyOutcome.Rejected, reason, []);

    private static void RequireValidId(string id)
    {
        if (!StoreFiles.IsValidId(id))
        {
            throw new ArgumentException($"'{id}' is not a valid scenario id (letters, digits, '_' and '-' only).", nameof(id));
        }
    }

    private string ArtccDirectory(string artccId)
    {
        if (!StoreFiles.IsValidArtccId(artccId))
        {
            throw new ArgumentException(
                $"'{artccId}' is not a valid ARTCC id (letters, digits, '_' and '-' only, and it may not start with '_').",
                nameof(artccId)
            );
        }

        return Path.Combine(RootDirectory, artccId);
    }

    private static string MirrorPath(string dir, string id) => Path.Combine(dir, ServerFolder, id + ".json");

    private static string LocalPath(string dir, string id) => Path.Combine(dir, LocalFolder, id + ".json");

    private static string SidecarPath(string dir, string id) => Path.Combine(dir, LocalFolder, id + SidecarSuffix);

    private static string ScenarioSidecarFilePath(string dir, string id) => Path.Combine(dir, LocalFolder, id + ScenarioSidecarSuffix);

    private static string BasePath(string dir, string id) => Path.Combine(dir, LocalFolder, id + BaseSuffix);

    private static bool IsUnder(string path, string folder)
    {
        string trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(trimmed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StoreIndexFile
    {
        public int Format { get; set; } = 1;

        public List<MirrorEntry> Mirrors { get; set; } = [];
    }

    // LastExport and LastExportHash are the export record: when the copy was last exported and its content hash then;
    // both null when it never was.
    private sealed record WorkingCopySidecar(
        string? OriginId,
        string? BaseVersion,
        string? BaseContentHash,
        DateTimeOffset? LastExport,
        string? LastExportHash
    );

    // A local-only copy's sidecar: no origin, no base, never exported.
    private static readonly WorkingCopySidecar LocalOnlySidecar = new(null, null, null, null, null);
}

/// <summary>What one server body did to the store.</summary>
public enum ServerApplyOutcome
{
    /// <summary>The id was new: the mirror was written and an index entry added.</summary>
    Added,

    /// <summary>The body changed the mirror, which was replaced with a new version; no working copy derives from it.</summary>
    Updated,

    /// <summary>The body changed the mirror, which was replaced; its working copies are left as they were and now server-changed.</summary>
    ServerChanged,

    /// <summary>The body equals the mirror as JSON; nothing was written.</summary>
    Unchanged,

    /// <summary>The body or its id was refused and nothing was written; the result says why.</summary>
    Rejected,
}

/// <summary>A file of the store that could not be read as expected.</summary>
/// <param name="FileName">The file, relative to the ARTCC folder with '/' separators, e.g. <c>server/{id}.json</c>.</param>
/// <param name="Reason">What is wrong with it and what the store did about it.</param>
public sealed record StoreProblem(string FileName, string Reason);

/// <summary>The outcome of <see cref="LocalScenarioStore.ApplyServerBody"/>.</summary>
/// <param name="Outcome">What the body did.</param>
/// <param name="Reason">Why the body was rejected; null otherwise.</param>
/// <param name="Problems">File problems found on the way.</param>
public sealed record ServerApplyResult(ServerApplyOutcome Outcome, string? Reason, IReadOnlyList<StoreProblem> Problems);

/// <summary>The outcome of <see cref="LocalScenarioStore.MarkGoneFromServer"/>.</summary>
/// <param name="Missing">The mirrored ids the server no longer lists.</param>
/// <param name="Problems">File problems found on the way.</param>
public sealed record MarkGoneResult(IReadOnlyList<string> Missing, IReadOnlyList<StoreProblem> Problems);

/// <summary>One mirrored server scenario, as the index keeps it.</summary>
/// <param name="Id">The scenario id.</param>
/// <param name="Name">The scenario name.</param>
/// <param name="Version">The mirror's version: the SHA-256 of its text.</param>
/// <param name="GoneFromServer">Whether the server no longer listed the scenario at the last refresh.</param>
public sealed record MirrorEntry(string Id, string Name, string Version, bool GoneFromServer);

/// <summary>One mirrored server scenario as <see cref="LocalScenarioStore.Load"/> lists it: the index record and what
/// the load found of its file. The state is the load's, never persisted in the index.</summary>
/// <param name="Mirror">The index record.</param>
/// <param name="Corrupt">Whether its file is missing, unreadable, not a scenario, or holds another scenario's id.</param>
public sealed record MirrorListing(MirrorEntry Mirror, bool Corrupt);

/// <summary>One working copy and its state.</summary>
/// <param name="Id">The working copy's id, its file name.</param>
/// <param name="OriginId">The server scenario it was started from; null for a local-only copy.</param>
/// <param name="BaseVersion">The mirror version it was started from; null for a local-only copy.</param>
/// <param name="Modified">Whether its content differs from the content it was started from.</param>
/// <param name="ServerChanged">Whether the mirror of its origin has a version other than its base.</param>
/// <param name="Corrupt">Whether its file is not a readable scenario; it is never rewritten or deleted for it.</param>
/// <param name="UnexportedChanges">
/// Whether its content differs from the content last exported, or from the content it started from when it was never
/// exported; always true for a never-exported local-only copy, false for a corrupt one.
/// </param>
/// <param name="LastExport">When it was last exported; null when it never was or its sidecar is missing or corrupt.</param>
public sealed record WorkingCopyEntry(
    string Id,
    string? OriginId,
    string? BaseVersion,
    bool Modified,
    bool ServerChanged,
    bool Corrupt,
    bool UnexportedChanges,
    DateTimeOffset? LastExport
);

/// <summary>An ARTCC's mirror and working copies, as <see cref="LocalScenarioStore.Load"/> found them.</summary>
/// <param name="ArtccId">The ARTCC.</param>
/// <param name="Mirrors">The mirrored server scenarios, by id, each with whether its file is corrupt.</param>
/// <param name="WorkingCopies">The working copies, by id.</param>
/// <param name="IndexRebuilt">Whether the index was missing or corrupt and was rebuilt from the files.</param>
/// <param name="Problems">Every file problem found.</param>
public sealed record ArtccStoreListing(
    string ArtccId,
    IReadOnlyList<MirrorListing> Mirrors,
    IReadOnlyList<WorkingCopyEntry> WorkingCopies,
    bool IndexRebuilt,
    IReadOnlyList<StoreProblem> Problems
);

/// <summary>What <see cref="LocalScenarioStore.TrySaveWorkingCopy"/> did.</summary>
public enum WorkingCopySaveStatus
{
    /// <summary>The working copy was written.</summary>
    Saved,

    /// <summary>The copy on disk no longer has the stamp the caller last saw; nothing was written and no backup taken.</summary>
    ChangedOnDisk,
}

/// <summary>The outcome of a stamp-checked working copy save.</summary>
/// <param name="Status">What the save did.</param>
/// <param name="Stamp">The copy's stamp after the call: the saved text's, or the current file's when nothing was written.</param>
public sealed record WorkingCopySaveResult(WorkingCopySaveStatus Status, string Stamp);

internal static partial class LocalScenarioStoreLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Copying the bundled scenario sidecar {Path} to working copy {Id} failed")]
    internal static partial void CopyingTheBundledScenarioSidecarTo(this ILogger logger, Exception ex, string path, string id);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recorded an export of working copy {Id} of {ArtccId}")]
    internal static partial void RecordedAnExportOfWorkingCopy(this ILogger logger, string id, string artccId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied a merge to working copy {Id} of {ArtccId}")]
    internal static partial void AppliedAMergeToWorkingCopy(this ILogger logger, string id, string artccId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mirror file {Path} could not be read")]
    internal static partial void MirrorFileCouldNotBeRead(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "The index version of mirror {Id} was behind its file; corrected")]
    internal static partial void TheIndexVersionOfMirrorWas(this ILogger logger, string id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario index {Path} is corrupt; kept as {Kept} and rebuilt")]
    internal static partial void ScenarioIndexIsCorruptKeptAs(this ILogger logger, string path, string kept);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not remove the old scenario backup {Path}")]
    internal static partial void CouldNotRemoveTheOldScenario(this ILogger logger, Exception ex, string path);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Scenario {Id} names ARTCC {Field} but was listed under {ArtccId}; it is kept in that ARTCC's folder"
    )]
    internal static partial void ScenarioNamesARTCCButWasListed(this ILogger logger, string id, string field, string artccId);
}
