using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>
/// One open working copy being edited: the document, its undo and redo steps, and an explicit save. <see cref="Edit"/>
/// is the only way to change the document, each call one undo step; undo and redo replace the document, so a view binds
/// to the session and re-reads <see cref="Document"/> on <see cref="DocumentReplaced"/>, never holding a
/// <see cref="Scenario"/>. A session opened over text (<see cref="OverText"/>) has no working copy behind it and refuses to
/// save. UI-free and single-threaded: the caller runs every member on one thread.
/// </summary>
public sealed class ScenarioEditSession
{
    private static readonly ILogger Log = SimLog.CreateLogger<ScenarioEditSession>();

    private readonly LocalScenarioStore? _store;

    private readonly UndoStack<string> _undo = new();

    // The document as last saved (or as opened), in Write() form, so a fresh open reads clean whatever the file's spelling.
    private string _lastSavedText;

    // The document's Write() text, kept current by every change the session makes (Edit, Undo, Redo).
    private string _currentText;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScenarioEditSession"/> class over a working copy's stored text.
    /// </summary>
    /// <param name="store">The store holding the working copy.</param>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="scenarioId">The working copy's id.</param>
    /// <exception cref="FileNotFoundException">There is no working copy with that id.</exception>
    /// <exception cref="System.Text.Json.JsonException">The working copy is not a readable scenario.</exception>
    public ScenarioEditSession(LocalScenarioStore store, string artccId, string scenarioId)
        : this(store, artccId, scenarioId, ReadWorkingCopyText(store, artccId, scenarioId)) { }

    private ScenarioEditSession(LocalScenarioStore? store, string artccId, string scenarioId, string text)
    {
        _store = store;
        ArtccId = artccId;
        ScenarioId = scenarioId;
        Document = ScenarioDocument.Read(text);
        _currentText = Document.Write();
        _lastSavedText = _currentText;
    }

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
        return new ScenarioEditSession(null, artccId, scenarioId, json);
    }

    /// <summary>Raised after undo or redo replaced <see cref="Document"/> with a new instance.</summary>
    public event EventHandler? DocumentReplaced;

    /// <summary>Gets the ARTCC the working copy belongs to.</summary>
    public string ArtccId { get; }

    /// <summary>Gets the working copy's id.</summary>
    public string ScenarioId { get; }

    /// <summary>Gets the document being edited; undo and redo replace it.</summary>
    public ScenarioDocument Document { get; private set; }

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

        WriteSave(prepared.Ticket);
        CompleteSave(prepared.Ticket);
        return new ScenarioSaveResult(ScenarioSaveOutcome.Saved, null);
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

        return ScenarioSavePreparation.Write(new ScenarioSaveTicket(this, text));
    }

    /// <summary>
    /// The second part of a save: writes the ticket's text to the working copy. Safe on any thread, alongside edits on
    /// the session's thread: it reads only the ticket and the store, which serialises its writes.
    /// </summary>
    /// <param name="ticket">The ticket <see cref="PrepareSave"/> gave this session.</param>
    /// <exception cref="ArgumentException">The ticket belongs to another session.</exception>
    /// <exception cref="InvalidOperationException">The session was opened over text, so it has no working copy to write.</exception>
    /// <exception cref="IOException">The working copy or its backup could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The working copy may not be written.</exception>
    public void WriteSave(ScenarioSaveTicket ticket)
    {
        RequireOwnTicket(ticket);
        RequireStore().SaveWorkingCopy(ArtccId, ScenarioId, ticket.Text);
    }

    /// <summary>
    /// The last part of a save, on the session's thread once <see cref="WriteSave"/> wrote the ticket: the ticket's text is
    /// the saved text now, so an edit made while it was written leaves the session dirty.
    /// </summary>
    /// <param name="ticket">The ticket written.</param>
    /// <exception cref="ArgumentException">The ticket belongs to another session.</exception>
    public void CompleteSave(ScenarioSaveTicket ticket)
    {
        RequireOwnTicket(ticket);
        _lastSavedText = ticket.Text;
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

    private static string ReadWorkingCopyText(LocalScenarioStore store, string artccId, string scenarioId)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.ReadWorkingCopyText(artccId, scenarioId);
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

/// <summary>One save's text, snapshotted on the session's thread, and the session it belongs to.</summary>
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
}

/// <summary>The outcome of <see cref="ScenarioEditSession.Save"/>.</summary>
/// <param name="Outcome">What the save did.</param>
/// <param name="Reason">Why the save was refused; null otherwise.</param>
public sealed record ScenarioSaveResult(ScenarioSaveOutcome Outcome, string? Reason);
