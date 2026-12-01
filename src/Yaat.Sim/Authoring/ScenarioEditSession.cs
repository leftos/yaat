using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>
/// One open working copy being edited: the document, its undo and redo steps, and an explicit save. <see cref="Edit"/>
/// is the only way to change the document, each call one undo step; undo and redo replace the document, so a view binds
/// to the session and re-reads <see cref="Document"/> on <see cref="DocumentReplaced"/>, never holding a
/// <see cref="Scenario"/>. A session opened over text (<see cref="OverText"/>) has no working copy behind it and refuses to
/// save. A session opened with a YAAT source checkout (<see cref="Open"/>) holds the working copy merged with its scenario
/// sidecar: <see cref="Document"/> is the merged scenario, and a save splits it, writing the YAAT-only parts to the sidecar
/// and the rest to the copy, refusing when either file changed on disk since it was read. UI-free and single-threaded: the
/// caller runs every member on one thread.
/// </summary>
public sealed class ScenarioEditSession
{
    private static readonly ILogger Log = SimLog.CreateLogger<ScenarioEditSession>();

    private readonly LocalScenarioStore? _store;

    private static readonly JsonSerializerOptions CopyWriteOptions = new() { WriteIndented = true };

    private readonly UndoStack<string> _undo = new();

    // The document as last saved (or as opened), in Write() form, so a fresh open reads clean whatever the file's spelling.
    private string _lastSavedText;

    // The document's Write() text, kept current by every change the session makes (Edit, Undo, Redo).
    private string _currentText;

    // The scenario sidecar's checkout and scenario, and its file; null when sidecar writing is off.
    private readonly ScenarioSidecarTarget? _sidecar;
    private readonly string? _sidecarPath;

    // Each file's stamp as last read or written by this session: a save refuses when the file no longer has it.
    private string _copyStamp;
    private string _sidecarStamp;

    // The sidecar entries the merge could not match at open, written back on each save while the document still lacks their id.
    private readonly IReadOnlyDictionary<string, ScenarioSidecarAircraft> _unmatchedAircraft;
    private readonly IReadOnlyDictionary<string, bool> _unmatchedGeneratorsEnabled;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScenarioEditSession"/> class over a working copy's stored text.
    /// </summary>
    /// <param name="store">The store holding the working copy.</param>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="scenarioId">The working copy's id.</param>
    /// <exception cref="FileNotFoundException">There is no working copy with that id.</exception>
    /// <exception cref="System.Text.Json.JsonException">The working copy is not a readable scenario.</exception>
    public ScenarioEditSession(LocalScenarioStore store, string artccId, string scenarioId)
        : this(store, artccId, scenarioId, ReadMerged(store, artccId, scenarioId, null)) { }

    private ScenarioEditSession(LocalScenarioStore? store, string artccId, string scenarioId, ScenarioMergedCopy read)
    {
        _store = store;
        ArtccId = artccId;
        ScenarioId = scenarioId;
        Document = ScenarioDocument.Read(read.Text);
        _currentText = Document.Write();
        _lastSavedText = _currentText;
        _sidecar = read.Target;
        _sidecarPath = read.SidecarPath;
        _copyStamp = read.CopyStamp;
        _sidecarStamp = read.SidecarStamp;
        _unmatchedAircraft = read.UnmatchedAircraft;
        _unmatchedGeneratorsEnabled = read.UnmatchedGeneratorsEnabled;
        SidecarOff = read.Off;
        SidecarNote = read.OffNote;
        SidecarWarnings = read.Warnings;
    }

    /// <summary>
    /// Opens a session over a working copy merged with its scenario sidecar in a YAAT source checkout; with no checkout, or
    /// when the sidecar is off (<see cref="SidecarOff"/>), the session is the copy's alone, as the constructor opens it.
    /// </summary>
    /// <param name="store">The store holding the working copy.</param>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="scenarioId">The working copy's id.</param>
    /// <param name="checkoutFolder">The YAAT source checkout, or null or blank for none.</param>
    /// <returns>The session, clean.</returns>
    /// <exception cref="FileNotFoundException">There is no working copy with that id.</exception>
    /// <exception cref="System.Text.Json.JsonException">The working copy is not a readable scenario.</exception>
    public static ScenarioEditSession Open(LocalScenarioStore store, string artccId, string scenarioId, string? checkoutFolder) =>
        new(store, artccId, scenarioId, ReadMerged(store, artccId, scenarioId, checkoutFolder));

    /// <summary>
    /// Opens a session over a scenario text that no working copy stands behind, so <see cref="Save"/> refuses: the editor
    /// for a merged scenario, and the checks it runs at Apply.
    /// </summary>
    /// <param name="artccId">The ARTCC the text belongs to.</param>
    /// <param name="scenarioId">The scenario's id.</param>
    /// <param name="json">The scenario text.</param>
    /// <returns>The session.</returns>
    /// <exception cref="System.Text.Json.JsonException">The text is not a readable scenario.</exception>
    public static ScenarioEditSession OverText(string artccId, string scenarioId, string json)
    {
        ArgumentNullException.ThrowIfNull(artccId);
        ArgumentNullException.ThrowIfNull(scenarioId);
        ArgumentNullException.ThrowIfNull(json);
        return new ScenarioEditSession(null, artccId, scenarioId, new ScenarioMergedCopy { Text = json, CopyStamp = ScenarioFileStamp.Absent });
    }

    /// <summary>Raised after undo or redo replaced <see cref="Document"/> with a new instance.</summary>
    public event EventHandler? DocumentReplaced;

    /// <summary>Gets the ARTCC the working copy belongs to.</summary>
    public string ArtccId { get; }

    /// <summary>Gets the working copy's id.</summary>
    public string ScenarioId { get; }

    /// <summary>Gets the document being edited; undo and redo replace it.</summary>
    public ScenarioDocument Document { get; private set; }

    /// <summary>Gets why sidecar writing is off, or <see cref="ScenarioSidecarOff.None"/> when the session holds the sidecar.</summary>
    public ScenarioSidecarOff SidecarOff { get; }

    /// <summary>Gets the line that says why sidecar writing is off; null when it is on.</summary>
    public string? SidecarNote { get; }

    /// <summary>Gets what in the sidecar could not be read or merged when the session was opened.</summary>
    public IReadOnlyList<string> SidecarWarnings { get; }

    /// <summary>Gets whether the document differs from what was last saved (or opened).</summary>
    public bool IsDirty => !string.Equals(_currentText, _lastSavedText, StringComparison.Ordinal);

    /// <summary>Gets whether there is an edit to undo.</summary>
    public bool CanUndo => _undo.CanUndo;

    /// <summary>Gets whether there is an undone edit to redo.</summary>
    public bool CanRedo => _undo.CanRedo;

    /// <summary>Gets the description of the edit <see cref="Undo"/> would revert, or null when there is none.</summary>
    public string? UndoDescription => _undo.NextUndoDescription;

    /// <summary>Gets the description of the edit <see cref="Redo"/> would reapply, or null when there is none.</summary>
    public string? RedoDescription => _undo.NextRedoDescription;

    /// <summary>
    /// Applies one edit to the scenario as one undo step, all or nothing: an edit that leaves the document as it was
    /// records no step, and one that throws leaves the document, the undo steps and the dirty state as they were (the
    /// document is restored, <see cref="DocumentReplaced"/> is raised, and the exception is rethrown).
    /// </summary>
    /// <param name="description">The edit's name, as an Undo menu item shows it.</param>
    /// <param name="change">Changes the scenario in place.</param>
    /// <returns>Whether the edit changed the document and so recorded an undo step.</returns>
    public bool Edit(string description, Action<Scenario> change)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(change);
        string before = _currentText;
        string after;
        try
        {
            change(Document.Scenario);
            after = Document.Write();
        }
        catch
        {
            _ = Replace(before);
            throw;
        }

        if (string.Equals(after, before, StringComparison.Ordinal))
        {
            return false;
        }

        _undo.Record(description, before);
        _currentText = after;
        return true;
    }

    /// <summary>Reverts the last edit, replacing the document.</summary>
    /// <returns>Whether there was an edit to undo.</returns>
    public bool Undo() => Replace(_undo.Undo(_currentText));

    /// <summary>Reapplies the last undone edit, replacing the document.</summary>
    /// <returns>Whether there was an edit to redo.</returns>
    public bool Redo() => Replace(_undo.Redo(_currentText));

    /// <summary>
    /// Writes the document to the working copy when it changed since the last save; a scenario the store would call
    /// corrupt (no name) is refused and nothing is written. Undo and redo steps are kept. The same as
    /// <see cref="PrepareSave"/>, then <see cref="WriteSave"/> and <see cref="CompleteSave"/> on one thread.
    /// </summary>
    /// <returns>Whether the document was saved, had nothing to save, or was refused and why.</returns>
    /// <exception cref="InvalidOperationException">The session was opened over text, so it has no working copy to write.</exception>
    public ScenarioSaveResult Save()
    {
        ScenarioSavePreparation prepared = PrepareSave();
        if (!prepared.HasTicket)
        {
            return prepared.Skipped;
        }

        ScenarioSaveTicket ticket = prepared.Ticket;
        try
        {
            WriteSave(ticket);
        }
        catch
        {
            RecordSidecarWrite(ticket);
            throw;
        }

        CompleteSave(ticket);
        return ticket.Result ?? new ScenarioSaveResult(ScenarioSaveOutcome.Saved, null);
    }

    /// <summary>
    /// The first part of a save, on the session's thread: snapshots the document's text and checks it. A document unchanged
    /// since the last save, or one the store would call corrupt (no name), gives no ticket and the save's result; any other
    /// gives the ticket <see cref="WriteSave"/> writes.
    /// </summary>
    /// <returns>The ticket to write, or the result of a save with nothing to write.</returns>
    /// <exception cref="InvalidOperationException">The session was opened over text, so it has no working copy to write.</exception>
    public ScenarioSavePreparation PrepareSave()
    {
        _ = RequireStore();
        string text = _currentText;
        if (string.Equals(text, _lastSavedText, StringComparison.Ordinal))
        {
            return ScenarioSavePreparation.Skip(new ScenarioSaveResult(ScenarioSaveOutcome.Unchanged, null));
        }

        string? reason = LocalScenarioStore.CheckScenario(text, out _);
        if (reason is not null)
        {
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.LogInformation("Save of scenario {Id} refused: {Reason}", ScenarioId, reason);
            }

            return ScenarioSavePreparation.Skip(new ScenarioSaveResult(ScenarioSaveOutcome.Refused, reason));
        }

        return ScenarioSavePreparation.Write(
            new ScenarioSaveTicket(this, text)
            {
                ExpectedCopyStamp = _copyStamp,
                ExpectedSidecarStamp = _sidecarStamp,
                Sidecar = _sidecar,
                SidecarPath = _sidecarPath,
                UnmatchedAircraft = _unmatchedAircraft,
                UnmatchedGeneratorsEnabled = _unmatchedGeneratorsEnabled,
            }
        );
    }

    /// <summary>
    /// The second part of a save: writes the ticket's text to the working copy, and with sidecar writing on splits it first,
    /// writing the YAAT-only parts to the sidecar before the copy. Both files' stamps are checked before the first byte; a
    /// file changed on disk since the session read it is refused. The outcome is left on the ticket
    /// (<see cref="ScenarioSaveTicket.Result"/>). Safe on any thread, alongside edits on the session's thread: it reads only
    /// the ticket, the store and the files.
    /// </summary>
    /// <param name="ticket">The ticket <see cref="PrepareSave"/> gave this session.</param>
    /// <exception cref="ArgumentException">The ticket belongs to another session.</exception>
    /// <exception cref="InvalidOperationException">The session was opened over text, so it has no working copy to write.</exception>
    /// <exception cref="IOException">The working copy or its backup could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The working copy may not be written.</exception>
    public void WriteSave(ScenarioSaveTicket ticket)
    {
        RequireOwnTicket(ticket);
        LocalScenarioStore store = RequireStore();
        ticket.Result = ticket is { Sidecar: { } target, SidecarPath: { } sidecarPath }
            ? WriteBoth(store, ticket, target, sidecarPath)
            : WriteCopy(store, ticket, ticket.Text, false);
    }

    /// <summary>
    /// The last part of a save, on the session's thread once <see cref="WriteSave"/> wrote the ticket: the ticket's text is
    /// the saved text now, so an edit made while it was written leaves the session dirty. A save refused or failed part way
    /// keeps only what it wrote: the sidecar's new stamp (<see cref="RecordSidecarWrite"/>), the session still dirty.
    /// </summary>
    /// <param name="ticket">The ticket written.</param>
    /// <exception cref="ArgumentException">The ticket belongs to another session.</exception>
    public void CompleteSave(ScenarioSaveTicket ticket)
    {
        RecordSidecarWrite(ticket);
        if ((ticket.Result is not { Outcome: ScenarioSaveOutcome.Saved }) || (ticket.WrittenCopyStamp is not { } copyStamp))
        {
            return;
        }

        _copyStamp = copyStamp;
        _lastSavedText = ticket.Text;
    }

    /// <summary>
    /// Keeps the sidecar's stamp from a save that wrote the sidecar, whatever became of the copy's write, so the next save
    /// does not read the session's own write as a change on disk. Nothing else changes; a ticket that wrote no sidecar
    /// changes nothing.
    /// </summary>
    /// <param name="ticket">The ticket written, or whose write failed.</param>
    /// <exception cref="ArgumentException">The ticket belongs to another session.</exception>
    public void RecordSidecarWrite(ScenarioSaveTicket ticket)
    {
        RequireOwnTicket(ticket);
        if (ticket.WrittenSidecarStamp is { } sidecarStamp)
        {
            _sidecarStamp = sidecarStamp;
        }
    }

    /// <summary>
    /// Re-reads the working copy's stamp from its file, after an import or merge in this process replaced the file under
    /// the open session, so its next save does not read that replace as a change on disk.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session was opened over text, so it has no working copy.</exception>
    /// <exception cref="IOException">The working copy exists but could not be read.</exception>
    public void RestampCopy() => _copyStamp = ScenarioFileStamp.OfFile(RequireStore().GetWorkingCopyPath(ArtccId, ScenarioId));

    /// <summary>
    /// Adopts the files' stamps as they are on disk now, from the refusal of a save that found them changed, so the next
    /// save writes over the change (the user's Overwrite); a file that had not changed keeps its stamp.
    /// </summary>
    /// <param name="changes">The stamps a <see cref="ScenarioSaveOutcome.ChangedOnDisk"/> result carries.</param>
    public void AdoptChanges(ScenarioChangedOnDisk changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.CopyChanged)
        {
            _copyStamp = changes.CopyStamp;
        }

        if (changes.SidecarChanged)
        {
            _sidecarStamp = changes.SidecarStamp;
        }
    }

    /// <summary>
    /// Gets or sets a step run by a save that has sidecar writing on, after the checks and the sidecar's write, right
    /// before the copy is written: how the tests change the copy between them. Null, doing nothing, everywhere else.
    /// </summary>
    internal Action? BeforeCopyWrite { get; set; }

    // The save with sidecar writing on: the split, both stamps checked before the first byte, the sidecar, then the copy.
    // A save that moves no YAAT-only setting and finds no sidecar writes the copy alone, as it reads.
    // The copy is written indented, as the document writes, so a save that changes only the sidecar leaves its bytes.
    private ScenarioSaveResult WriteBoth(LocalScenarioStore store, ScenarioSaveTicket ticket, ScenarioSidecarTarget target, string sidecarPath)
    {
        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(ticket.Text, ScenarioSidecarKinds.All, []);
        ScenarioSidecar parts = WithUnmatched(split.Parts, ticket);
        string copyPath = store.GetWorkingCopyPath(ArtccId, ScenarioId);
        string? onDisk = File.Exists(copyPath) ? File.ReadAllText(copyPath) : null;
        string copyStamp = onDisk is null ? ScenarioFileStamp.Absent : ScenarioFileStamp.Of(onDisk);
        if (ChangedOnDisk(ticket, copyPath, copyStamp, sidecarPath, ScenarioFileStamp.OfFile(sidecarPath)) is { } refused)
        {
            return refused;
        }

        if (!File.Exists(sidecarPath) && !CarriesSettings(parts))
        {
            BeforeCopyWrite?.Invoke();
            return WriteCopy(store, ticket, ticket.Text, false);
        }

        if (WriteSidecar(ticket, parts, target, sidecarPath) is { } failed)
        {
            return failed;
        }

        string copyJson = Indented(split.CopyJson, ticket.Text);
        bool moves = (onDisk is not null) && CarriesSettings(ScenarioSidecarSplit.Split(onDisk, ScenarioSidecarKinds.All, []).Parts);
        if (string.Equals(onDisk, copyJson, StringComparison.Ordinal))
        {
            return CopyKept(ticket);
        }

        BeforeCopyWrite?.Invoke();
        return WriteCopy(store, ticket, copyJson, moves);
    }

    // The split copy as the document writes it (indented); the document's own text when nothing moved out of it.
    private static string Indented(string copyJson, string documentText) =>
        ReferenceEquals(copyJson, documentText) ? documentText : (JsonNode.Parse(copyJson)?.ToJsonString(CopyWriteOptions) ?? copyJson);

    // The split's parts with the sidecar entries the merge could not match at open (aircraft and generators the copy
    // lacked), kept only while the document still has no aircraft or generator of that id.
    private static ScenarioSidecar WithUnmatched(ScenarioSidecar parts, ScenarioSaveTicket ticket)
    {
        if ((ticket.UnmatchedAircraft.Count == 0) && (ticket.UnmatchedGeneratorsEnabled.Count == 0))
        {
            return parts;
        }

        (HashSet<string> aircraftIds, HashSet<string> generatorIds) = ScenarioSidecarFiles.DocumentIds(ticket.Text);
        return new ScenarioSidecar
        {
            VfrArrivalGenerators = parts.VfrArrivalGenerators,
            OverflightGenerators = parts.OverflightGenerators,
            LiveSession = parts.LiveSession,
            AircraftGeneratorsEnabled = Kept(parts.AircraftGeneratorsEnabled, ticket.UnmatchedGeneratorsEnabled, generatorIds),
            Aircraft = Kept(parts.Aircraft, ticket.UnmatchedAircraft, aircraftIds),
        };
    }

    private static IReadOnlyDictionary<string, T>? Kept<T>(
        IReadOnlyDictionary<string, T>? moved,
        IReadOnlyDictionary<string, T> unmatched,
        HashSet<string> documentIds
    )
    {
        if (unmatched.Count == 0)
        {
            return moved;
        }

        var kept = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach ((string id, T value) in moved ?? new Dictionary<string, T>())
        {
            kept[id] = value;
        }

        foreach ((string id, T value) in unmatched.Where(entry => !documentIds.Contains(entry.Key)))
        {
            _ = kept.TryAdd(id, value);
        }

        return kept;
    }

    // The refusal of a save whose copy or sidecar no longer has the stamp the ticket expected, with both files' stamps
    // as they are now; null when neither changed.
    private static ScenarioSaveResult? ChangedOnDisk(
        ScenarioSaveTicket ticket,
        string copyPath,
        string copyStamp,
        string sidecarPath,
        string sidecarStamp
    )
    {
        bool copyChanged = copyStamp != ticket.ExpectedCopyStamp;
        bool sidecarChanged = sidecarStamp != ticket.ExpectedSidecarStamp;
        if (!copyChanged && !sidecarChanged)
        {
            return null;
        }

        ScenarioChangedOnDisk changes = new(copyChanged, copyStamp, sidecarChanged, sidecarStamp);
        return copyChanged
            ? ScenarioSaveResult.Changed(ScenarioSaveFile.WorkingCopy, copyPath, changes, sidecarWritten: false)
            : ScenarioSaveResult.Changed(ScenarioSaveFile.Sidecar, sidecarPath, changes, sidecarWritten: false);
    }

    // The refusal of a save whose own write found the named file changed on disk; the other file's stamp is the one the
    // save left it at, so the question names only the file the write found.
    private static ScenarioSaveResult ChangedRefusal(ScenarioSaveFile file, string path, string fileStamp, string otherStamp, bool sidecarWritten)
    {
        ScenarioChangedOnDisk changes =
            (file == ScenarioSaveFile.WorkingCopy)
                ? new ScenarioChangedOnDisk(true, fileStamp, false, otherStamp)
                : new ScenarioChangedOnDisk(false, otherStamp, true, fileStamp);
        return ScenarioSaveResult.Changed(file, path, changes, sidecarWritten);
    }

    // Writes the YAAT-only parts to the sidecar, each of the five scenario keys the merged document lacks removed from it;
    // the student's lowest position and the active runways keep the file's. Null once written (its stamp on the ticket),
    // else the refusal.
    private static ScenarioSaveResult? WriteSidecar(
        ScenarioSaveTicket ticket,
        ScenarioSidecar parts,
        ScenarioSidecarTarget target,
        string sidecarPath
    )
    {
        ScenarioSidecarWriteResult written = ScenarioSidecarWriter.Write(target, parts, AbsentKeys(parts), ticket.ExpectedSidecarStamp);
        switch (written.Status)
        {
            case ScenarioSidecarWriteStatus.Written:
            case ScenarioSidecarWriteStatus.Unchanged:
                ticket.WrittenSidecarStamp = written.Stamp;
                return null;
            case ScenarioSidecarWriteStatus.ChangedOnDisk:
                return ChangedRefusal(ScenarioSaveFile.Sidecar, sidecarPath, written.Stamp, ticket.ExpectedCopyStamp, sidecarWritten: false);
            default:
                return new ScenarioSaveResult(ScenarioSaveOutcome.SidecarFailed, $"Couldn't write the sidecar: {written.Message}");
        }
    }

    // Writes the copy when it still has the stamp the session holds; a backup is forced when the write moves YAAT-only
    // settings out of it.
    private ScenarioSaveResult WriteCopy(LocalScenarioStore store, ScenarioSaveTicket ticket, string json, bool forceBackup)
    {
        WorkingCopySaveResult saved = store.TrySaveWorkingCopy(ArtccId, ScenarioId, json, ticket.ExpectedCopyStamp, forceBackup);
        if (saved.Status != WorkingCopySaveStatus.Saved)
        {
            string path = store.GetWorkingCopyPath(ArtccId, ScenarioId);
            return ChangedRefusal(
                ScenarioSaveFile.WorkingCopy,
                path,
                saved.Stamp,
                ticket.WrittenSidecarStamp ?? ticket.ExpectedSidecarStamp,
                ticket.WrittenSidecarStamp is not null
            );
        }

        ticket.WrittenCopyStamp = saved.Stamp;
        return new ScenarioSaveResult(ScenarioSaveOutcome.Saved, null);
    }

    // The copy already holds what the split leaves in it (only the sidecar changed): nothing is written to it.
    private static ScenarioSaveResult CopyKept(ScenarioSaveTicket ticket)
    {
        ticket.WrittenCopyStamp = ticket.ExpectedCopyStamp;
        return new ScenarioSaveResult(ScenarioSaveOutcome.Saved, null);
    }

    // Whether the parts carry a setting a scenario without them lacks: liveSession on, a generator, an enabled flag or an
    // aircraft's YAAT-only field. The off flag and empty lists every scenario writes are not.
    private static bool CarriesSettings(ScenarioSidecar parts) =>
        (parts.LiveSession == true)
        || (parts.VfrArrivalGenerators is { Count: > 0 })
        || (parts.OverflightGenerators is { Count: > 0 })
        || (parts.AircraftGeneratorsEnabled is { Count: > 0 })
        || (parts.Aircraft is { Count: > 0 });

    // The scenario keys whose part the split left null: the merged document has none, so the sidecar must not either.
    private static string[] AbsentKeys(ScenarioSidecar parts)
    {
        var keys = new List<string>();
        AddWhenNull(keys, parts.VfrArrivalGenerators, ScenarioSidecarMerge.VfrArrivalGeneratorsKey);
        AddWhenNull(keys, parts.OverflightGenerators, ScenarioSidecarMerge.OverflightGeneratorsKey);
        AddWhenNull(keys, parts.LiveSession, ScenarioSidecarMerge.LiveSessionKey);
        AddWhenNull(keys, parts.AircraftGeneratorsEnabled, ScenarioSidecarMerge.AircraftGeneratorsEnabledKey);
        AddWhenNull(keys, parts.Aircraft, ScenarioSidecarMerge.AircraftKey);
        return [.. keys];
    }

    private static void AddWhenNull(List<string> keys, object? part, string key)
    {
        if (part is null)
        {
            keys.Add(key);
        }
    }

    private LocalScenarioStore RequireStore() =>
        _store
        ?? throw new InvalidOperationException("A session opened over text has no working copy to save to; open the session from the store to save.");

    private void RequireOwnTicket(ScenarioSaveTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (!ReferenceEquals(ticket.Session, this))
        {
            throw new ArgumentException("The save ticket belongs to another session.", nameof(ticket));
        }
    }

    private static ScenarioMergedCopy ReadMerged(LocalScenarioStore store, string artccId, string scenarioId, string? checkoutFolder)
    {
        ArgumentNullException.ThrowIfNull(store);
        return ScenarioSidecarFiles.Read(store, artccId, scenarioId, checkoutFolder);
    }

    private bool Replace(string? snapshot)
    {
        if (snapshot is null)
        {
            return false;
        }

        Document = ScenarioDocument.Read(snapshot);
        _currentText = snapshot;
        DocumentReplaced?.Invoke(this, EventArgs.Empty);
        return true;
    }
}

/// <summary>What one <see cref="ScenarioEditSession.Save"/> did.</summary>
public enum ScenarioSaveOutcome
{
    /// <summary>The document was written to the working copy.</summary>
    Saved,

    /// <summary>The document had not changed since the last save; nothing was written.</summary>
    Unchanged,

    /// <summary>The document is not a scenario the store keeps (no name); nothing was written and the result says why.</summary>
    Refused,

    /// <summary>
    /// The working copy or the sidecar changed on disk since the session read it; the result names which. Nothing was
    /// written, unless the sidecar was written before the copy's own check found the change.
    /// </summary>
    ChangedOnDisk,

    /// <summary>The sidecar could not be written; nothing was written and the result says why.</summary>
    SidecarFailed,
}

/// <summary>A file a save writes.</summary>
public enum ScenarioSaveFile
{
    /// <summary>The working copy.</summary>
    WorkingCopy,

    /// <summary>The scenario sidecar in the YAAT source checkout.</summary>
    Sidecar,
}

/// <summary>
/// What <see cref="ScenarioEditSession.PrepareSave"/> found: a ticket to write, or the result of a save with nothing to
/// write.
/// </summary>
/// <remarks>Exactly one of <see cref="Ticket"/> and <see cref="Skipped"/> is set.</remarks>
public sealed class ScenarioSavePreparation
{
    private ScenarioSavePreparation(ScenarioSaveTicket? ticket, ScenarioSaveResult? skipped)
    {
        Ticket = ticket;
        Skipped = skipped;
    }

    /// <summary>Gets the text to write and its session; null when there is nothing to write.</summary>
    public ScenarioSaveTicket? Ticket { get; }

    /// <summary>Gets the save's result when there is nothing to write (unchanged, or refused and why); null otherwise.</summary>
    public ScenarioSaveResult? Skipped { get; }

    /// <summary>Gets a value indicating whether there is a ticket to write; else <see cref="Skipped"/> says why not.</summary>
    [MemberNotNullWhen(true, nameof(Ticket))]
    [MemberNotNullWhen(false, nameof(Skipped))]
    public bool HasTicket => Ticket is not null;

    internal static ScenarioSavePreparation Write(ScenarioSaveTicket ticket) => new(ticket ?? throw new ArgumentNullException(nameof(ticket)), null);

    internal static ScenarioSavePreparation Skip(ScenarioSaveResult result) => new(null, result ?? throw new ArgumentNullException(nameof(result)));
}

/// <summary>
/// One save's text and the stamps the session held, snapshotted on the session's thread, the session it belongs to, and
/// what its write did.
/// </summary>
public sealed class ScenarioSaveTicket
{
    internal ScenarioSaveTicket(ScenarioEditSession session, string text)
    {
        Session = session;
        Text = text;
    }

    /// <summary>Gets the session whose document the text is.</summary>
    public ScenarioEditSession Session { get; }

    /// <summary>Gets the document's text when the save was prepared.</summary>
    public string Text { get; }

    /// <summary>Gets the write's outcome; null until it ends, or when it threw.</summary>
    public ScenarioSaveResult? Result { get; internal set; }

    /// <summary>Gets the sidecar's stamp once the write wrote it (or found it already holding the parts); null otherwise.</summary>
    public string? WrittenSidecarStamp { get; internal set; }

    internal string? WrittenCopyStamp { get; set; }

    internal string ExpectedCopyStamp { get; init; } = ScenarioFileStamp.Absent;

    internal string ExpectedSidecarStamp { get; init; } = ScenarioFileStamp.Absent;

    internal ScenarioSidecarTarget? Sidecar { get; init; }

    internal string? SidecarPath { get; init; }

    internal IReadOnlyDictionary<string, ScenarioSidecarAircraft> UnmatchedAircraft { get; init; } =
        new Dictionary<string, ScenarioSidecarAircraft>();

    internal IReadOnlyDictionary<string, bool> UnmatchedGeneratorsEnabled { get; init; } = new Dictionary<string, bool>();
}

/// <summary>The outcome of <see cref="ScenarioEditSession.Save"/>.</summary>
/// <param name="Outcome">What the save did.</param>
/// <param name="Reason">Why the save was refused; null otherwise.</param>
public sealed record ScenarioSaveResult(ScenarioSaveOutcome Outcome, string? Reason)
{
    /// <summary>Gets the file that changed on disk, for <see cref="ScenarioSaveOutcome.ChangedOnDisk"/>; null otherwise.</summary>
    public ScenarioSaveFile? ChangedFile { get; init; }

    /// <summary>Gets the path of the file that changed on disk; null unless <see cref="ChangedFile"/> is set.</summary>
    public string? ChangedPath { get; init; }

    /// <summary>
    /// Gets which files changed on disk and their stamps now, for <see cref="ScenarioSaveOutcome.ChangedOnDisk"/>; null
    /// otherwise.
    /// </summary>
    public ScenarioChangedOnDisk? Changes { get; init; }

    // The refusal of a file changed on disk, saying whether the sidecar was written before the copy's check found it.
    internal static ScenarioSaveResult Changed(ScenarioSaveFile file, string path, ScenarioChangedOnDisk changes, bool sidecarWritten) =>
        new(
            ScenarioSaveOutcome.ChangedOnDisk,
            sidecarWritten
                ? $"{path} changed on disk since it was opened; the sidecar was saved, the scenario file was not"
                : $"{path} changed on disk since it was opened; nothing was saved"
        )
        {
            ChangedFile = file,
            ChangedPath = path,
            Changes = changes,
        };
}

/// <summary>
/// Which of a session's two files changed on disk since it read them, and their stamps now: what a save refused for
/// <see cref="ScenarioSaveOutcome.ChangedOnDisk"/> carries, so the question names every file that changed and an
/// overwrite can adopt their stamps.
/// </summary>
/// <param name="CopyChanged">Whether the working copy changed.</param>
/// <param name="CopyStamp">The working copy's stamp now.</param>
/// <param name="SidecarChanged">Whether the scenario sidecar changed.</param>
/// <param name="SidecarStamp">The sidecar's stamp now.</param>
public sealed record ScenarioChangedOnDisk(bool CopyChanged, string CopyStamp, bool SidecarChanged, string SidecarStamp);
