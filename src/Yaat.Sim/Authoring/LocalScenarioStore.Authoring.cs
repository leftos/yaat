using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;

namespace Yaat.Sim.Authoring;

/// <summary>
/// The authoring operations: reading stored text, and creating, duplicating, deleting and importing working copies. A
/// new, duplicated or new-id imported copy is local-only (no origin, no base text); only an import that keeps a server
/// scenario's id, with no working copy of it yet, becomes that scenario's working copy. The server mirror is never
/// written or deleted here.
/// </summary>
public sealed partial class LocalScenarioStore
{
    /// <summary>The full path of a working copy's file, whether or not it exists.</summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>The path of <c>{root}/{artccId}/local/{id}.json</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="artccId"/> or <paramref name="id"/> is not a valid id.</exception>
    public string GetWorkingCopyPath(string artccId, string id)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        return LocalPath(dir, id);
    }

    /// <summary>
    /// The full path of a working copy's scenario sidecar kept beside it (the home of its YAAT-only parts), whether or not it
    /// exists.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="scenarioId">The working copy's id.</param>
    /// <returns>The path of <c>{root}/{artccId}/local/{scenarioId}.sidecar.json</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="artccId"/> or <paramref name="scenarioId"/> is not a valid id.</exception>
    public string GetScenarioSidecarPath(string artccId, string scenarioId)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(scenarioId);
        return ScenarioSidecarFilePath(dir, scenarioId);
    }

    /// <summary>
    /// Backs up a working copy's local scenario sidecar (<see cref="GetScenarioSidecarPath"/>) before a save writes it: to
    /// <c>_backups/{artccId}/{id}/sidecar/</c>, by the copy backups' rules. Nothing when there is no local sidecar,
    /// backups are off and the backup is not forced, or the newest sidecar backup already holds its bytes; past the count
    /// the oldest are removed (none for a forced backup with backups off).
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="force">Backs it up even when backups are set to 0: for a save that moves parts out of the copy.</param>
    /// <exception cref="IOException">The backup could not be written; the caller writes nothing.</exception>
    /// <exception cref="ArgumentException"><paramref name="artccId"/> or <paramref name="id"/> is not a valid id.</exception>
    public void BackUpLocalScenarioSidecar(string artccId, string id, bool force)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        int kept = BackupsKept();
        lock (_gate)
        {
            BackUpScenarioSidecar(dir, id, kept, force);
        }
    }

    /// <summary>
    /// Copies a working copy's local scenario sidecar to a new id beside it, under the store's lock. The text is copied
    /// unchanged as UTF-8 (every key, those the writer does not own included; a leading byte order mark is not kept). The
    /// file holds no id, its name is the id. A sidecar the new id already has is never replaced.
    /// </summary>
    /// <param name="artccId">The ARTCC both copies are under.</param>
    /// <param name="sourceId">The id whose sidecar is copied.</param>
    /// <param name="newId">The id the copy is for.</param>
    /// <returns>What the copy did; never throws for a missing, unreadable or unwritable file.</returns>
    /// <exception cref="ArgumentException"><paramref name="artccId"/> or an id is not a valid id.</exception>
    public ScenarioSidecarCopyResult CopyLocalScenarioSidecar(string artccId, string sourceId, string newId)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(sourceId);
        RequireValidId(newId);
        lock (_gate)
        {
            try
            {
                string source = ScenarioSidecarFilePath(dir, sourceId);
                if (!File.Exists(source))
                {
                    return new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.NoSource, null);
                }

                string target = ScenarioSidecarFilePath(dir, newId);
                bool created = !File.Exists(target) && StoreFiles.TryCreateAtomically(target, File.ReadAllText(source));
                return new ScenarioSidecarCopyResult(created ? ScenarioSidecarCopyStatus.Copied : ScenarioSidecarCopyStatus.TargetExists, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.CopyingTheScenarioSidecarOfTo(ex, sourceId, newId);

                return new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.Failed, ex.Message);
            }
        }
    }

    /// <summary>A working copy's stored text, exactly as it is on disk.</summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>The text.</returns>
    /// <exception cref="FileNotFoundException">There is no working copy with that id.</exception>
    public string ReadWorkingCopyText(string artccId, string id) => File.ReadAllText(GetWorkingCopyPath(artccId, id));

    /// <summary>A server mirror's stored text, exactly as data-api sent it.</summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The scenario id.</param>
    /// <returns>The text.</returns>
    /// <exception cref="FileNotFoundException">There is no mirror with that id.</exception>
    public string ReadMirrorText(string artccId, string id) => File.ReadAllText(GetMirrorPath(artccId, id));

    /// <summary>
    /// A working copy's base text: the server version it was started from or last merged onto. A merge is three-way when
    /// it has one and two-way when it does not.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>
    /// The text, or null when the copy has no usable base: no base text file (a local-only copy, or one made before copies
    /// kept it), or one whose content is not what the sidecar's base content hash records, as a crash between the two
    /// writes leaves it.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="artccId"/> or <paramref name="id"/> is not a valid id.</exception>
    public string? ReadBaseText(string artccId, string id)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        string path = BasePath(dir, id);
        if (!File.Exists(path))
        {
            return null;
        }

        string text = File.ReadAllText(path);
        if (CheckScenario(text, out JsonObject? baseScenario) is not null)
        {
            return null;
        }

        var problems = new List<StoreProblem>();
        string? recordedHash = ReadSidecar(dir, id, problems).BaseContentHash;
        if ((recordedHash is null) || !string.Equals(ComputeContentHash(baseScenario!), recordedHash, StringComparison.Ordinal))
        {
            return null;
        }

        return text;
    }

    /// <summary>Whether an id is taken by a working copy, a server mirror, both or neither.</summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The id to probe.</param>
    /// <returns>What holds the id.</returns>
    public ScenarioIdConflict FindIdConflict(string artccId, string id)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        bool copy = StoredId(dir, LocalFolder, id) is not null;
        bool mirror = StoredId(dir, ServerFolder, id) is not null;
        return (copy, mirror) switch
        {
            (true, true) => ScenarioIdConflict.Both,
            (true, false) => ScenarioIdConflict.WorkingCopy,
            (false, true) => ScenarioIdConflict.Mirror,
            _ => ScenarioIdConflict.None,
        };
    }

    /// <summary>Writes a new local-only working copy: the scenario with its <c>id</c> field set to <paramref name="id"/>.</summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="json">The scenario JSON: an object with a text <c>name</c>; its <c>id</c> is replaced.</param>
    /// <param name="id">The new working copy's id.</param>
    /// <exception cref="ArgumentException">The JSON is not a scenario object with a name, or an id is not valid.</exception>
    /// <exception cref="InvalidOperationException">A working copy with that id exists; it is left as it was.</exception>
    public void CreateLocalScenario(string artccId, string json, string id)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        ArgumentNullException.ThrowIfNull(json);
        string text = WithIdOrThrow(json, id);
        lock (_gate)
        {
            RequireNoWorkingCopy(dir, id);
            WriteLocalOnly(dir, id, text);
        }
    }

    /// <summary>
    /// Copies a working copy under a new id, with the JSON <c>id</c> rewritten; the duplicate is local-only whatever
    /// the source's origin, so it is never server-changed.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="sourceId">The working copy to duplicate.</param>
    /// <param name="newId">The duplicate's id.</param>
    /// <exception cref="InvalidOperationException">
    /// The source is missing or corrupt, or a working copy with <paramref name="newId"/> exists; nothing is written.
    /// </exception>
    public void DuplicateWorkingCopy(string artccId, string sourceId, string newId)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(sourceId);
        RequireValidId(newId);
        lock (_gate)
        {
            string sourcePath = LocalPath(dir, sourceId);
            if (!File.Exists(sourcePath))
            {
                throw new InvalidOperationException($"There is no working copy {sourceId} at {sourcePath}.");
            }

            string? reason = CheckScenario(File.ReadAllText(sourcePath), out JsonObject? scenario);
            if (reason is not null)
            {
                throw new InvalidOperationException($"Nothing was duplicated: the working copy is corrupt, {reason} ({sourcePath}).");
            }

            RequireNoWorkingCopy(dir, newId);
            NameAsCopy(dir, scenario!);
            WriteLocalOnly(dir, newId, RewriteId(scenario!, newId));
        }
    }

    /// <summary>
    /// Makes a local-only working copy of a server scenario's mirror under a new id, with the JSON <c>id</c>
    /// rewritten; the mirror and any working copy of it are left as they were. The scenario sidecar YAAT ships for the
    /// server scenario, when there is one, is copied once to the new copy's local sidecar unless it already has one.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The server scenario whose mirror is copied.</param>
    /// <param name="newId">The new copy's id.</param>
    /// <exception cref="FileNotFoundException">There is no mirror with that id; nothing is written.</exception>
    /// <exception cref="ArgumentException">The mirror is not a scenario object with a name, or an id is not valid.</exception>
    /// <exception cref="InvalidOperationException">A working copy with <paramref name="newId"/> exists; nothing is written.</exception>
    public void CreateFreshCopyFromMirror(string artccId, string id, string newId)
    {
        string path = GetMirrorPath(artccId, id);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"There is no server scenario {id} at {path}.", path);
        }

        string dir = ArtccDirectory(artccId);
        lock (_gate)
        {
            CreateLocalScenario(artccId, File.ReadAllText(path), newId);
            SeedScenarioSidecar(dir, artccId, id, newId);
        }

        Log.MadeFreshCopyOfServerScenario(newId, id, artccId);
    }

    /// <summary>
    /// Deletes a working copy's file, its sidecar and its base text file, any of which may be absent; a corrupt copy is
    /// deleted too.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>Whether any file was deleted.</returns>
    /// <exception cref="IOException">The backup of the copy's text could not be written; nothing was deleted.</exception>
    public bool DeleteWorkingCopy(string artccId, string id)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        int kept = BackupsKept();
        lock (_gate)
        {
            BackUpWorkingCopy(dir, id, kept, force: false);
            BackUpScenarioSidecar(dir, id, kept, force: false);
            bool deleted = DeleteIfPresent(LocalPath(dir, id));
            deleted |= DeleteIfPresent(SidecarPath(dir, id));
            deleted |= DeleteIfPresent(ScenarioSidecarFilePath(dir, id));
            deleted |= DeleteIfPresent(BasePath(dir, id));
            if (deleted && Log.IsEnabled(LogLevel.Information))
            {
                Log.DeletedWorkingCopyOf(id, artccId);
            }

            return deleted;
        }
    }

    /// <summary>
    /// Removes a working copy the caller has just created and not changed: its file, its sidecar and its base text file,
    /// any of which may be absent, with no backup, since the copy holds nothing but what it was made from.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>Whether any file was deleted.</returns>
    internal bool DiscardNewWorkingCopy(string artccId, string id)
    {
        string dir = ArtccDirectory(artccId);
        RequireValidId(id);
        lock (_gate)
        {
            bool deleted = DeleteIfPresent(LocalPath(dir, id));
            deleted |= DeleteIfPresent(SidecarPath(dir, id));
            deleted |= DeleteIfPresent(ScenarioSidecarFilePath(dir, id));
            deleted |= DeleteIfPresent(BasePath(dir, id));
            if (deleted && Log.IsEnabled(LogLevel.Information))
            {
                Log.DiscardedNewWorkingCopyOf(id, artccId);
            }

            return deleted;
        }
    }

    /// <summary>
    /// Imports a scenario file's text as a working copy. <see cref="ImportIdChoice.NewId"/> takes a fresh id from
    /// <paramref name="newId"/> and rewrites the JSON <c>id</c> (local-only); <see cref="ImportIdChoice.Skip"/> writes
    /// nothing; <see cref="ImportIdChoice.KeepId"/> keeps the file's id and text: over an existing working copy it
    /// replaces the text and keeps the sidecar, over a server mirror alone it becomes that mirror's working copy based
    /// on the current mirror version, and otherwise it is a local-only copy. A file whose empty numbers are JSON null (an
    /// older YAATEdit version wrote them) is stored with those repaired (see <see cref="ScenarioNullNormalizer"/>).
    /// </summary>
    /// <param name="artccId">The ARTCC to import into.</param>
    /// <param name="json">The file's text.</param>
    /// <param name="choice">What to do with the file's id.</param>
    /// <param name="newId">Makes the id for <see cref="ImportIdChoice.NewId"/>.</param>
    /// <param name="sidecarText">
    /// The scenario sidecar the file came with (a scenario zip's), or null for a plain JSON file. It is written beside the
    /// imported copy under the store's lock: under a new id it is created and never replaces a sidecar already there (the
    /// result says so with <see cref="ImportResult.SidecarKept"/>); keeping the id it replaces the copy's sidecar, which is
    /// backed up first; a skip writes nothing. Null leaves the sidecars as they are.
    /// </param>
    /// <returns>What was written, or why nothing was.</returns>
    /// <exception cref="IOException">
    /// Keep id over an existing working copy, and the backup of its old text or sidecar could not be written; or keep id
    /// with a sidecar, and the backup of a sidecar already at the id could not be written: nothing was written. A new id's
    /// sidecar is written before its copy, so a failed write leaves at most an orphan sidecar, never a copy without it.
    /// </exception>
    /// <exception cref="InvalidOperationException"><paramref name="newId"/> gave an id a working copy already has.</exception>
    public ImportResult ImportScenario(string artccId, string json, ImportIdChoice choice, Func<string> newId, string? sidecarText)
    {
        if (!Enum.IsDefined(choice))
        {
            throw new ArgumentOutOfRangeException(nameof(choice), choice, "Not an import id choice.");
        }

        string dir = ArtccDirectory(artccId);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(newId);
        string? reason = CheckScenario(json, out JsonObject? scenario);
        if (reason is not null)
        {
            return ImportResult.Rejected(reason);
        }

        string fileId = TextOf(scenario!, "id");
        bool mismatch = NamesOtherArtcc(artccId, scenario!);
        if (mismatch)
        {
            LogImportArtccMismatch(artccId, fileId, scenario!);
        }

        if (choice == ImportIdChoice.Skip)
        {
            return new ImportResult(ImportOutcome.Skipped, null, false, mismatch, null, 0);
        }

        ImportText text = TextToStore(scenario!, json, sidecarText);
        return choice switch
        {
            ImportIdChoice.NewId => ImportWithNewId(dir, scenario!, newId(), mismatch, text),
            ImportIdChoice.KeepId => StoreFiles.IsValidId(fileId)
                ? ImportKeepingId(dir, fileId, scenario!, text, mismatch)
                : ImportResult.Rejected($"{UnusableId(fileId)}; import it as a new copy"),
            _ => throw new ArgumentOutOfRangeException(nameof(choice), choice, "Not an import id choice."),
        };
    }

    /// <summary>
    /// Imports a scenario under its own id as <see cref="ImportScenario"/> with <see cref="ImportIdChoice.KeepId"/> does over
    /// a server scenario or a free id, but only while no working copy holds the id: a copy written since the caller found
    /// none (a merge that read the server version as mine) is refused under the store's lock, before the first byte.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="json">The scenario text.</param>
    /// <returns>
    /// What was written, or why nothing was; rejected with <see cref="ImportResult.ChangedOnDisk"/> when a working copy now
    /// holds the id.
    /// </returns>
    /// <exception cref="IOException">A stray sidecar's backup could not be written; nothing was written.</exception>
    public ImportResult ImportScenarioIfNoCopy(string artccId, string json)
    {
        string dir = ArtccDirectory(artccId);
        ArgumentNullException.ThrowIfNull(json);
        if (CheckScenario(json, out JsonObject? scenario) is { } reason)
        {
            return ImportResult.Rejected(reason);
        }

        string fileId = TextOf(scenario!, "id");
        bool mismatch = NamesOtherArtcc(artccId, scenario!);
        if (mismatch)
        {
            LogImportArtccMismatch(artccId, fileId, scenario!);
        }

        if (!StoreFiles.IsValidId(fileId))
        {
            return ImportResult.Rejected(UnusableId(fileId));
        }

        ImportText text = TextToStore(scenario!, json, null) with { CopyMustBeAbsent = true };
        return ImportKeepingId(dir, fileId, scenario!, text, mismatch);
    }

    private static string UnusableId(string fileId) =>
        $"its id \"{fileId}\" can't be used as a file name (only letters, digits, \"_\" and \"-\" can)";

    // The text an import stores: the file's text, or the file with the empty numbers it holds as null repaired, and how
    // many values that fixed. Text JsonObject refuses (a repeated key) is stored as it is, as it always was.
    private static ImportText TextToStore(JsonObject scenario, string json, string? sidecarText)
    {
        string text = ScenarioNullNormalizer.Repair(json, out int nullsFixed);
        if (nullsFixed > 0)
        {
            // The import writes an id the letter case of the stored one changed into the object CheckScenario parsed, so
            // that object takes the same repair.
            ScenarioNullNormalizer.Fix(scenario);
        }

        return new ImportText(text, nullsFixed, sidecarText);
    }

    // The id comes from the caller's factory before the root lock is taken, so no foreign code runs under it.
    // A sidecar the file came with is created beside the new copy, never over one already there.
    private ImportResult ImportWithNewId(string dir, JsonObject scenario, string id, bool mismatch, ImportText text)
    {
        RequireValidId(id);
        bool sidecarKept;
        lock (_gate)
        {
            RequireNoWorkingCopy(dir, id);
            sidecarKept = (text.SidecarText is { } sidecar) && !StoreFiles.TryCreateAtomically(ScenarioSidecarFilePath(dir, id), sidecar);
            NameAsCopy(dir, scenario);
            WriteLocalOnly(dir, id, RewriteId(scenario, id));
        }

        return new ImportResult(ImportOutcome.Imported, id, false, mismatch, null, text.NullsFixed) { SidecarKept = sidecarKept };
    }

    // An id that matches a stored working copy or mirror in all but letter case takes the stored casing, in the file
    // name, the JSON id and the sidecar origin, so the copy pairs with its mirror under the store's ordinal id compares.
    private ImportResult ImportKeepingId(string dir, string fileId, JsonObject scenario, ImportText text, bool mismatch)
    {
        int kept = BackupsKept();
        lock (_gate)
        {
            if (StoredId(dir, LocalFolder, fileId) is { } copyId)
            {
                if (text.CopyMustBeAbsent)
                {
                    return ImportResult.Rejected("a working copy with this id was saved in the meantime; import the file again") with
                    {
                        ChangedOnDisk = true,
                    };
                }

                BackUpWorkingCopy(dir, copyId, kept, force: false);
                BackUpScenarioSidecar(dir, copyId, kept, force: false);
                StoreFiles.WriteAtomically(LocalPath(dir, copyId), TextWithId(scenario, text.Text, fileId, copyId));
                if (!File.Exists(SidecarPath(dir, copyId)))
                {
                    WriteSidecar(dir, copyId, LocalOnlySidecar);
                }

                WriteImportedSidecar(dir, copyId, text.SidecarText);
                return new ImportResult(ImportOutcome.Imported, copyId, true, mismatch, null, text.NullsFixed);
            }

            if (StoredId(dir, ServerFolder, fileId) is { } mirrorId)
            {
                BackUpStraySidecar(dir, mirrorId, text.SidecarText, kept);
                ImportResult overMirror = ImportOverMirror(
                    dir,
                    mirrorId,
                    TextWithId(scenario, text.Text, fileId, mirrorId),
                    mismatch,
                    text.NullsFixed
                );
                if (overMirror.Outcome == ImportOutcome.Imported)
                {
                    WriteImportedSidecar(dir, mirrorId, text.SidecarText);
                }

                return overMirror;
            }

            BackUpStraySidecar(dir, fileId, text.SidecarText, kept);
            WriteLocalOnly(dir, fileId, text.Text);
            WriteImportedSidecar(dir, fileId, text.SidecarText);
            return new ImportResult(ImportOutcome.Imported, fileId, false, mismatch, null, text.NullsFixed);
        }
    }

    // Before a keep-id import with a sidecar writes anything over a mirror or a free id, a stray local sidecar already at
    // the id is backed up (a no-op when there is none or the newest backup holds it); a failed backup writes nothing.
    private void BackUpStraySidecar(string dir, string id, string? sidecarText, int kept)
    {
        if (sidecarText is not null)
        {
            BackUpScenarioSidecar(dir, id, kept, force: false);
        }
    }

    // A keep-id import's sidecar, under the lock, once any sidecar at the id is backed up: written over it. Nothing for a
    // file that came without one.
    private static void WriteImportedSidecar(string dir, string id, string? sidecarText)
    {
        if (sidecarText is not null)
        {
            StoreFiles.WriteAtomically(ScenarioSidecarFilePath(dir, id), sidecarText);
        }
    }

    // Makes the import the mirror's working copy, based on the mirror as it is now, so the import reads modified when
    // its content differs from the mirror's; a mirror Load would list corrupt is refused and nothing is written.
    private static ImportResult ImportOverMirror(string dir, string mirrorId, string text, bool mismatch, int nullsFixed)
    {
        if (!TryReadMirror(MirrorPath(dir, mirrorId), mirrorId, out string? mirrorText, out JsonObject? mirror, out string? reason))
        {
            return ImportResult.Rejected($"the downloaded server version is damaged ({reason}); import the file as a new copy");
        }

        WriteSidecar(dir, mirrorId, new WorkingCopySidecar(mirrorId, ComputeVersion(mirrorText), ComputeContentHash(mirror), null, null));
        StoreFiles.WriteAtomically(BasePath(dir, mirrorId), mirrorText);
        StoreFiles.WriteAtomically(LocalPath(dir, mirrorId), text);
        return new ImportResult(ImportOutcome.Imported, mirrorId, false, mismatch, null, nullsFixed);
    }

    // The file's text as read when its id is already the stored one, else the scenario with the stored id written in.
    private static string TextWithId(JsonObject scenario, string json, string fileId, string storedId) =>
        string.Equals(fileId, storedId, StringComparison.Ordinal) ? json : RewriteId(scenario, storedId);

    // The id of the file in folder whose name matches id ignoring case (the exact one first), or null when none does,
    // matched the same way on every file system.
    private static string? StoredId(string dir, string folder, string id)
    {
        string path = Path.Combine(dir, folder);
        if (!Directory.Exists(path))
        {
            return null;
        }

        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, MatchType = MatchType.Simple };
        List<string> ids = [.. Directory.EnumerateFiles(path, id + ".json", options).Select(p => Path.GetFileName(p)[..^".json".Length])];
        return ids.Contains(id, StringComparer.Ordinal) ? id : ids.Order(StringComparer.Ordinal).FirstOrDefault();
    }

    // The scenario text with its id set, or ArgumentException when it is not a scenario object with a name.
    private static string WithIdOrThrow(string json, string id)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("The scenario is not valid JSON: " + ex.Message, nameof(json), ex);
        }

        if (node is not JsonObject scenario)
        {
            throw new ArgumentException("The scenario's top-level value is not an object.", nameof(json));
        }

        return HasText(scenario, "name") ? RewriteId(scenario, id) : throw new ArgumentException("The scenario has no name.", nameof(json));
    }

    /// <summary>
    /// The name a new copy of a scenario named <paramref name="name"/> takes: the name with " (copy)", or, when that is
    /// taken or the name already ends in a copy suffix, with the next free number ("(copy 2)", "(copy 3)", ...).
    /// </summary>
    /// <param name="name">The source scenario's name.</param>
    /// <param name="taken">The names the copy must not take.</param>
    /// <returns>The copy's name.</returns>
    internal static string CopyName(string name, IReadOnlySet<string> taken)
    {
        (string stem, int next) = CopyStem(name);
        for (int number = next; ; number++)
        {
            string candidate = (number == 1) ? $"{stem} (copy)" : $"{stem} (copy {number})";
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    // The name without its copy suffix and the first number to try; a name with no suffix of ours tries "(copy)" first.
    private static (string Stem, int Next) CopyStem(string name)
    {
        Match match = CopySuffix().Match(name);
        if (!match.Success)
        {
            return (name, 1);
        }

        Group number = match.Groups["n"];
        if (!number.Success)
        {
            return (match.Groups["stem"].Value, 2);
        }

        bool ours = int.TryParse(number.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && (n >= 2) && (n < int.MaxValue);
        return ours ? (match.Groups["stem"].Value, n + 1) : (name, 1);
    }

    [GeneratedRegex(@"^(?<stem>.*) \(copy(?: (?<n>[1-9][0-9]*))?\)$", RegexOptions.CultureInvariant)]
    private static partial Regex CopySuffix();

    // Renames a new copy's scenario with the copy suffix, clear of every working copy's name in the folder; a scenario
    // with no name keeps none.
    private static void NameAsCopy(string dir, JsonObject scenario)
    {
        if ((scenario["name"] is JsonValue value) && value.TryGetValue(out string? name))
        {
            scenario["name"] = CopyName(name, WorkingCopyNames(dir));
        }
    }

    private static HashSet<string> WorkingCopyNames(string dir)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        string folder = Path.Combine(dir, LocalFolder);
        if (!Directory.Exists(folder))
        {
            return names;
        }

        foreach (string path in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (NameInFile(path) is { } name)
            {
                names.Add(name);
            }
        }

        return names;
    }

    // A stored file's scenario name; null for a file that has none or does not read.
    private static string? NameInFile(string path)
    {
        try
        {
            return ((JsonNode.Parse(File.ReadAllText(path)) as JsonObject)?["name"] is JsonValue value) && value.TryGetValue(out string? name)
                ? name
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.CouldNotReadTheScenarioName(ex, path);

            return null;
        }
    }

    // The store writes the text it rewrites the way the repair does: indented, number text kept as parsed and non-ASCII
    // unescaped.
    private static string RewriteId(JsonObject scenario, string id)
    {
        scenario["id"] = id;
        return scenario.ToJsonString(ScenarioNullNormalizer.TextOptions);
    }

    // A working copy whose id matches in all but letter case counts too: on Windows it is the same file.
    private static void RequireNoWorkingCopy(string dir, string id)
    {
        if (StoredId(dir, LocalFolder, id) is { } existing)
        {
            throw new InvalidOperationException($"A working copy already exists at {LocalPath(dir, existing)}.");
        }
    }

    // The sidecar goes first, as in CreateWorkingCopy, so a crash leaves an orphan sidecar rather than a copy without one.
    private static void WriteLocalOnly(string dir, string id, string text)
    {
        // A local-only copy has no base text: a leftover .base file at the id would otherwise make it read three-way.
        DeleteIfPresent(BasePath(dir, id));
        WriteSidecar(dir, id, LocalOnlySidecar);
        StoreFiles.WriteAtomically(LocalPath(dir, id), text);
    }

    private static bool DeleteIfPresent(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    private static void LogImportArtccMismatch(string artccId, string fileId, JsonObject scenario)
    {
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.ScenarioImportedFileSArtccIdDiffers(fileId, TextOf(scenario, "artccId"), artccId);
        }
    }

    // The text an import stores and how many empty numbers it fixed to make that text readable.
    private sealed record ImportText(string Text, int NullsFixed, string? SidecarText)
    {
        // Whether a working copy at the id refuses the import rather than being overwritten.
        public bool CopyMustBeAbsent { get; init; }
    }
}

/// <summary>What an import does with the file's scenario id.</summary>
public enum ImportIdChoice
{
    /// <summary>Give the import a fresh id, rewritten into its JSON; the copy is local-only.</summary>
    NewId,

    /// <summary>
    /// Keep the file's id: replace the text of a working copy that has it, else become the working copy of a server
    /// mirror that has it, else make a local-only copy with it (see <see cref="LocalScenarioStore.ImportScenario"/>).
    /// </summary>
    KeepId,

    /// <summary>Import nothing.</summary>
    Skip,
}

/// <summary>What already holds a scenario id in an ARTCC's store.</summary>
public enum ScenarioIdConflict
{
    /// <summary>Nothing: the id is free.</summary>
    None,

    /// <summary>A working copy has the id; no server mirror does.</summary>
    WorkingCopy,

    /// <summary>A server mirror has the id; no working copy does.</summary>
    Mirror,

    /// <summary>A working copy and a server mirror both have the id.</summary>
    Both,
}

/// <summary>What one import did.</summary>
public enum ImportOutcome
{
    /// <summary>A working copy was written.</summary>
    Imported,

    /// <summary>The caller chose to skip the file; nothing was written.</summary>
    Skipped,

    /// <summary>The file could not be imported; nothing was written and the result says why.</summary>
    Rejected,
}

/// <summary>The outcome of <see cref="LocalScenarioStore.ImportScenario"/>.</summary>
/// <param name="Outcome">What the import did.</param>
/// <param name="Id">The id of the working copy written; null when nothing was.</param>
/// <param name="Overwrote">Whether it replaced an existing working copy's text.</param>
/// <param name="ArtccMismatch">Whether the file's <c>artccId</c> names another ARTCC than the one it was imported into.</param>
/// <param name="Reason">Why the file was rejected; null otherwise.</param>
/// <param name="NullsFixed">
/// How many empty numbers the file held as null (an older YAATEdit version wrote them) that the import set to 0 or
/// dropped; 0 otherwise.
/// </param>
public sealed record ImportResult(ImportOutcome Outcome, string? Id, bool Overwrote, bool ArtccMismatch, string? Reason, int NullsFixed)
{
    /// <summary>
    /// Gets whether the file's scenario sidecar was not written because the new id already had one, which was kept; false
    /// otherwise.
    /// </summary>
    public bool SidecarKept { get; init; }

    /// <summary>
    /// Gets whether the import was refused because a working copy holds the id that held none when the caller read it
    /// (<see cref="LocalScenarioStore.ImportScenarioIfNoCopy"/>); false otherwise.
    /// </summary>
    public bool ChangedOnDisk { get; init; }

    internal static ImportResult Rejected(string reason) => new(ImportOutcome.Rejected, null, false, false, reason, 0);
}

internal static partial class LocalScenarioStoreAuthoringLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Copying the scenario sidecar of {SourceId} to {NewId} failed")]
    internal static partial void CopyingTheScenarioSidecarOfTo(this ILogger logger, Exception ex, string sourceId, string newId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Made fresh copy {NewId} of server scenario {Id} of {ArtccId}")]
    internal static partial void MadeFreshCopyOfServerScenario(this ILogger logger, string newId, string id, string artccId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted working copy {Id} of {ArtccId}")]
    internal static partial void DeletedWorkingCopyOf(this ILogger logger, string id, string artccId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Discarded new working copy {Id} of {ArtccId}")]
    internal static partial void DiscardedNewWorkingCopyOf(this ILogger logger, string id, string artccId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the scenario name of {Path} while naming a copy")]
    internal static partial void CouldNotReadTheScenarioName(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scenario {Id}: imported file's artccId {Field} differs from {ArtccId}")]
    internal static partial void ScenarioImportedFileSArtccIdDiffers(this ILogger logger, string id, string field, string artccId);
}
