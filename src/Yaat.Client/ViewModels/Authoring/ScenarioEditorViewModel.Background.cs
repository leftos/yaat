using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The editor's file work off the UI thread: an open reads and parses the working copy on the pool and builds the tabs
/// back on the UI thread, a newer open dropping an older one's read; a save snapshots and checks the text on the UI
/// thread, writes it on the pool and marks it saved back on the UI thread. One save runs at a time: a second save of the
/// same copy waits for the one in flight and answers its outcome, and every leave question waits for it first. Every save
/// funnels through one check: none starts while an import, a merge or a delete is marked over its copy, and a copy an
/// import replaced under unsaved edits asks before it is written over, once per replace for every save waiting together. A
/// write refused for either file changed on disk asks once, for every save waiting together: Overwrite takes the stamps
/// the files have now and writes again, Reload from disk reopens both files, and Cancel keeps the refusal's message.
/// </summary>
public sealed partial class ScenarioEditorViewModel
{
    /// <summary>The save message while a save is being written.</summary>
    public const string SavingText = "Saving…";

    // The imports and merges about to write over a working copy's file, one entry per start; empty when none is.
    private readonly List<PendingReplace> _pendingReplaces = [];

    private SaveInFlight? _saving;

    // The session a Discard is reloading over, until the reload applies: no save of it starts meanwhile, so the edits
    // discarded are never written.
    private ScenarioEditSession? _discarding;

    // The overwrite-the-import question up for a session and the replace count it was asked at; null when none is. The
    // saves of that session held at that count wait for its answer instead of asking again.
    private (ScenarioEditSession Session, int Replaces, Task<UnsavedChangesChoice> Answer)? _overwriteQuestion;

    // Counts the imports that replaced the open copy's file, so a save written meanwhile keeps the replaced warning.
    private int _replaces;

    // What an open does once its read ended: dropped (overtaken), opened, asks the leave question again, or reads again
    // (a replace or delete landed during the read).
    private enum OpenStep
    {
        Dropped,
        Opened,
        AskAgain,
        ReadAgain,
    }

    /// <summary>Gets a value indicating whether the open copy's save is being written; Save is disabled until it ends.</summary>
    public bool IsSaving => (_saving is { } saving) && ReferenceEquals(saving.Session, Session);

    /// <summary>
    /// Gets or sets the open's pool step: reads a working copy merged with the scenario sidecar kept beside it and parses it.
    /// Reload runs it too. Tests wrap it to hold it.
    /// </summary>
    internal Func<LocalScenarioStore, string, string, ScenarioEditSession> ReadSession { get; set; }

    /// <summary>Gets or sets the save's pool step: writes a ticket. Tests wrap it to hold it or fail it.</summary>
    internal Action<ScenarioEditSession, ScenarioSaveTicket> WriteSession { get; set; } = static (session, ticket) => session.WriteSave(ticket);

    // The pool read of an open; its failure is handed back, not thrown, so the UI thread decides whether it still counts.
    private static async Task<(ScenarioEditSession? Session, Exception? Failure)> ReadOffUiAsync(
        Func<LocalScenarioStore, string, string, ScenarioEditSession> read,
        LocalScenarioStore store,
        string artccId,
        string id
    )
    {
        try
        {
            return (await Task.Run(() => read(store, artccId, id)), null);
        }
        catch (Exception ex)
        {
            return (null, ex);
        }
    }

    // On the UI thread once the read ended: unless the open is dropped, reads again or asks again first (StepBeforeApply),
    // what is open closes and the copy opens, or the read's failure is thrown for OpenAsync's OpenError.
    private OpenStep ApplyOpen(int seq, int epoch, string id, ScenarioEditSession? session, Exception? failure)
    {
        if (StepBeforeApply(seq, epoch, id, failure) is { } step)
        {
            return step;
        }

        CloseSession();
        OpenError = null;
        if (session is null)
        {
            ExceptionDispatchInfo.Throw(failure ?? new InvalidOperationException("The open's read gave no session."));
        }

        HookUp(session);
        return OpenStep.Opened;
    }

    // What an open does instead of applying its read; null to apply it. An open overtaken by a newer one (or by a dispose)
    // drops its read with no side effect. A read older than a replace or delete of a copy (the epoch moved) is read again.
    // A copy still open with unsaved edits, or with its save still being written (a clean look mid-write can hide an undo
    // the write overtakes), was edited after the leave answer, which only lets a clean, saved or discarded copy go, so the
    // question is asked again first.
    private OpenStep? StepBeforeApply(int seq, int epoch, string id, Exception? failure)
    {
        if (_disposed || (seq != _openSeq))
        {
            Log.ScenarioEditorTheOpenOfWas(failure, id);

            return OpenStep.Dropped;
        }

        if (epoch != _copyEpoch)
        {
            return OpenStep.ReadAgain;
        }

        return ((Session is { IsDirty: true }) || IsSaving) ? OpenStep.AskAgain : null;
    }

    // Every save's funnel; true only when the document was written. A save of this session already in flight is
    // awaited: a failed or refused one answers false, a written one true when the session has closed, is being
    // discarded or holds nothing unsaved, and edits made after it started are saved again, as a new save of what the
    // session holds then. Another session's save in flight, and every import, merge or delete marked over this copy,
    // are waited for first, so two writes never overlap. A session kept open over a file an import replaced asks before
    // writing over it: Save covers the replace it was asked about, so a replace landing meanwhile asks again; Discard
    // reloads the import and anything else keeps the replaced warning, both writing nothing. The last checks and the
    // write's start sit in one UI turn.
    private async Task<bool> TrySaveAsync(ScenarioEditSession session)
    {
        int confirmed = -1;
        while (true)
        {
            if (ReferenceEquals(_discarding, session))
            {
                return false;
            }

            if (await WaitTurnAsync(session) is { } joined)
            {
                return joined;
            }

            if (!ReferenceEquals(Session, session) || ReferenceEquals(_discarding, session))
            {
                return false;
            }

            if (!ReferenceEquals(_replacedUnder, session) || (confirmed == _replaces))
            {
                return await StartSave(session);
            }

            int replaces = _replaces;
            if (!await ConfirmOverwriteImportAsync(session, replaces))
            {
                return false;
            }

            confirmed = replaces;
        }
    }

    // Starts the write of what the session holds now, in the UI turn of the checks before it, and finishes with its
    // outcome. An unchanged or refused document writes nothing and sets the save message at once; a write shows
    // "Saving…" until it ends on the UI thread.
    private Task<bool> StartSave(ScenarioEditSession session)
    {
        ScenarioSavePreparation prepared = session.PrepareSave();
        if (!prepared.HasTicket)
        {
            SaveMessage = prepared.Skipped.Reason;
            NotifyState();
            return Task.FromResult(false);
        }

        var saving = new SaveInFlight(session, _replaces);
        _saving = saving;
        SaveMessage = SavingText;
        NotifyState();
        _ = WriteThenCompleteAsync(saving, prepared.Ticket);
        return saving.Completion;
    }

    // True to write over the imported file. Discard reloads the import instead, in the one save that still finds the
    // session open; Cancel, a failed prompt or a session no longer open writes nothing.
    private async Task<bool> ConfirmOverwriteImportAsync(ScenarioEditSession session, int replaces)
    {
        UnsavedChangesChoice choice = await OverwriteAnswerAsync(session, replaces);
        if (!ReferenceEquals(Session, session))
        {
            return false;
        }

        if (choice == UnsavedChangesChoice.Discard)
        {
            await ReloadAsync(session.ArtccId, session.ScenarioId);
        }

        return choice == UnsavedChangesChoice.Save;
    }

    // The overwrite question for the session at this replace count: the one already up when there is one, so the saves
    // held together ask once; else it is asked now and forgotten once answered, so a later Save asks afresh.
    private async Task<UnsavedChangesChoice> OverwriteAnswerAsync(ScenarioEditSession session, int replaces)
    {
        if ((_overwriteQuestion is { } asked) && ReferenceEquals(asked.Session, session) && (asked.Replaces == replaces))
        {
            return await asked.Answer;
        }

        Task<UnsavedChangesChoice> answer = AskOverwriteImportAsync(session);
        _overwriteQuestion = (session, replaces, answer);
        try
        {
            return await answer;
        }
        finally
        {
            if (ReferenceEquals(_overwriteQuestion?.Answer, answer))
            {
                _overwriteQuestion = null;
            }
        }
    }

    // The unsaved-changes question, as before a close, about writing over the imported file; a failed prompt is Cancel.
    private async Task<UnsavedChangesChoice> AskOverwriteImportAsync(ScenarioEditSession session)
    {
        using IDisposable flow = _browser.BeginQuestionFlow();
        try
        {
            return await _services.Prompts.AskUnsavedChangesAsync(DisplayName(session), UnsavedChangesContext.OverwriteImport);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "asking before a save over an imported file");
            return UnsavedChangesChoice.Cancel;
        }
    }

    // Waits out what must end before this session writes: another session's save, and every import, merge or delete
    // marked over this copy's file; answers when this session's own save in flight settles the caller's save
    // (JoinedOutcome), else null, so the caller writes what the session holds now.
    private async Task<bool?> WaitTurnAsync(ScenarioEditSession session)
    {
        while (true)
        {
            if (_disposed)
            {
                return false;
            }

            if (_saving is { } inFlight)
            {
                if (!ReferenceEquals(inFlight.Session, session))
                {
                    await SettleAsync(inFlight.Completion);
                }
                else if (JoinedOutcome(session, await SettleAsync(inFlight.Completion)) is { } outcome)
                {
                    return outcome;
                }
            }
            else if (ReplaceSettledAsync(session) is { IsCompleted: false } replace)
            {
                await replace;
            }
            else
            {
                return null;
            }
        }
    }

    // What a caller that joined the session's save in flight answers once it ended: false when it wrote nothing
    // (refused, failed or faulted); true when it wrote and the session has closed, is being discarded (its later edits
    // are being dropped, as a close drops them) or holds nothing unsaved; null when edits made after it started are
    // still unsaved, so the caller saves again.
    private bool? JoinedOutcome(ScenarioEditSession session, bool written)
    {
        if (!written)
        {
            return false;
        }

        return ((!ReferenceEquals(Session, session)) || (ReferenceEquals(_discarding, session)) || (!session.IsDirty)) ? true : null;
    }

    // The browser's ReplaceStarting: an import, a merge or a delete is about to write over or remove a working copy.
    // The copy is marked first, so a save of it started from now waits until the write is applied (or abandoned); then
    // the save in flight lands.
    private async Task StartReplaceAsync(string artccId, string id)
    {
        MarkReplacePending(artccId, id);
        await SaveSettledAsync();
    }

    // One more import, merge or delete will write over or remove the copy's file: its saves wait until every replace of
    // it has ended. A new mark completes nothing, so no save held behind an earlier one goes on.
    private void MarkReplacePending(string artccId, string id) => _pendingReplaces.Add(new PendingReplace(artccId, id));

    // The browser's ReplaceEnded: one import, merge or delete of the copy is applied, failed or never ran, so one mark
    // of the copy goes. It is removed before it completes: the saves waiting on it go on inline and wait for the copy's
    // other marks.
    private void EndReplace(string artccId, string id)
    {
        int at = _pendingReplaces.FindIndex(p => p.Covers(artccId, id));
        if (at < 0)
        {
            return;
        }

        PendingReplace ended = _pendingReplaces[at];
        _pendingReplaces.RemoveAt(at);
        ended.Done.TrySetResult();
    }

    // Dispose: every mark goes, so the saves held behind any of them go on and, the editor disposed, write nothing.
    private void EndEveryReplace()
    {
        PendingReplace[] ended = [.. _pendingReplaces];
        _pendingReplaces.Clear();
        foreach (PendingReplace pending in ended)
        {
            pending.Done.TrySetResult();
        }
    }

    // Finishes once the first import, merge or delete marked over the session's copy ended (WaitTurnAsync then looks
    // again); already complete when none is.
    private Task ReplaceSettledAsync(ScenarioEditSession session) =>
        _pendingReplaces.Find(p => p.Covers(session.ArtccId, session.ScenarioId))?.Done.Task ?? Task.CompletedTask;

    // Never faults: the write's outcome, or the failure the UI step rethrows, ends the save's completion. A failure that
    // kept the UI step from running (the post threw) also clears the save in flight, so no leave waits on it again. The
    // save stays in flight while a changed-on-disk question is up, so its waiters share the answer.
    private async Task WriteThenCompleteAsync(SaveInFlight saving, ScenarioSaveTicket ticket)
    {
        bool written;
        try
        {
            written = await SaveUntilSettledAsync(saving, ticket);
        }
        catch (Exception ex)
        {
            EndSave(saving);
            saving.Fail(ex);
            return;
        }

        EndSave(saving);
        saving.Finish(written);
    }

    // Clears the save in flight once it has ended, however it ended, then tells the view on the UI thread, so CanSave and
    // IsSaving read it ended on every route: the Save command, Close, the browser's leave Save and the Export/Merge
    // settle. A post that fails (the failure that ended the save may be one) is logged, so the save still completes.
    private void EndSave(SaveInFlight saving)
    {
        if (ReferenceEquals(_saving, saving))
        {
            _saving = null;
        }

        try
        {
            _services.Post(() =>
            {
                if (!_disposed)
                {
                    NotifyState();
                }
            });
        }
        catch (Exception ex)
        {
            LogFailure(ex, "showing the end of a save");
        }
    }

    // The write, and the question a write refused for a file changed on disk asks: Overwrite takes the stamps the files
    // have now and writes again, Reload from disk reopens both files and writes nothing, Cancel keeps the refusal's
    // message. A second change between the answer and the re-run asks again, so only an answer that stops, or a written
    // save, ends the loop.
    private async Task<bool> SaveUntilSettledAsync(SaveInFlight saving, ScenarioSaveTicket ticket)
    {
        bool written = await WriteOnceAsync(saving, ticket);
        while (!written && (saving.Refused is { } refused))
        {
            saving.Refused = null;
            ScenarioEditSession session = saving.Session;
            ChangedOnDiskChoice choice = await AskChangedOnDiskAsync(session, refused);
            if (choice != ChangedOnDiskChoice.Overwrite)
            {
                if ((choice == ChangedOnDiskChoice.Reload) && ReferenceEquals(Session, session))
                {
                    await ReloadAsync(session.ArtccId, session.ScenarioId);
                }

                return false;
            }

            if (OverwriteOnDisk(session, refused) is not { } again)
            {
                return false;
            }

            ticket = again;
            SaveMessage = SavingText;
            NotifyState();
            written = await WriteOnceAsync(saving, ticket);
        }

        return written;
    }

    // One write of the ticket and its completion on the UI thread; the write's failure is handed to the completion, which
    // rethrows what was not a save failure.
    private async Task<bool> WriteOnceAsync(SaveInFlight saving, ScenarioSaveTicket ticket)
    {
        Action<ScenarioEditSession, ScenarioSaveTicket> write = WriteSession;
        Exception? failure = null;
        try
        {
            await Task.Run(() => write(saving.Session, ticket));
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        return await OnUiAsync(() => CompleteSaveOnUi(saving, ticket, failure));
    }

    // The Overwrite answer: the session takes the stamps the refused files have now, and the save prepares again over
    // them; null when its session is no longer open or nothing is left to write (its message set).
    private ScenarioSaveTicket? OverwriteOnDisk(ScenarioEditSession session, ScenarioSaveResult refused)
    {
        if (!ReferenceEquals(Session, session) || _disposed || (refused.Changes is not { } changes))
        {
            return null;
        }

        session.AdoptChanges(changes);
        ScenarioSavePreparation prepared = session.PrepareSave();
        if (!prepared.HasTicket)
        {
            SaveMessage = prepared.Skipped.Reason;
            NotifyState();
            return null;
        }

        return prepared.Ticket;
    }

    // The changed-on-disk question; a failed prompt is Cancel, which keeps the refusal's message.
    private async Task<ChangedOnDiskChoice> AskChangedOnDiskAsync(ScenarioEditSession session, ScenarioSaveResult refused)
    {
        using IDisposable flow = _browser.BeginQuestionFlow();
        try
        {
            return await _services.Prompts.AskChangedOnDiskAsync(DisplayName(session), ChangedFiles(refused));
        }
        catch (Exception ex)
        {
            LogFailure(ex, "asking about a file changed on disk");
            return ChangedOnDiskChoice.Cancel;
        }
    }

    // Which files the refusal found changed, and whether its sidecar write already landed, for the question's text.
    internal static ChangedOnDiskFiles ChangedFiles(ScenarioSaveResult refused) =>
        (refused.Changes is { CopyChanged: true } ? ChangedOnDiskFiles.ScenarioFile : ChangedOnDiskFiles.None)
        | (refused.Changes is { SidecarChanged: true } ? ChangedOnDiskFiles.Sidecar : ChangedOnDiskFiles.None)
        | (refused.SidecarWritten ? ChangedOnDiskFiles.SidecarSaved : ChangedOnDiskFiles.None);

    // On the UI thread once the write ended. A session no longer open gets nothing applied. An import that replaced the
    // file while it was written keeps the session dirty with the replaced warning, so its next Save asks first.
    private bool CompleteSaveOnUi(SaveInFlight saving, ScenarioSaveTicket ticket, Exception? failure)
    {
        ScenarioEditSession session = saving.Session;
        if (_disposed || !ReferenceEquals(Session, session))
        {
            return CompleteStaleSave(session, ticket, failure);
        }

        if (failure is not null)
        {
            return FailSave(session, ticket, failure);
        }

        if (ticket.Result is { Outcome: not ScenarioSaveOutcome.Saved } refused)
        {
            saving.Refused = (refused.Outcome == ScenarioSaveOutcome.ChangedOnDisk) ? refused : null;
            return RefuseSave(session, ticket, refused);
        }

        if (saving.Replaces == _replaces)
        {
            session.CompleteSave(ticket);
            if (ReferenceEquals(_replacedUnder, session))
            {
                _replacedUnder = null;
            }
        }
        else
        {
            session.RecordSidecarWrite(ticket);
        }

        SaveMessage = ReferenceEquals(_replacedUnder, session) ? ReplacedByImportText : null;
        NotifyState();
        return true;
    }

    // A write refused for a file changed on disk, or a sidecar that could not be written: the session stays dirty with the
    // reason, keeping the sidecar's stamp when the sidecar was written before the copy's check refused.
    private bool RefuseSave(ScenarioEditSession session, ScenarioSaveTicket ticket, ScenarioSaveResult refused)
    {
        session.RecordSidecarWrite(ticket);
        Log.ScenarioEditorTheSaveOfWas(session.ScenarioId, refused.Reason);

        SaveMessage = refused.Reason;
        NotifyState();
        return false;
    }

    // The lead of the save message for a save that failed; the failure's message follows.
    internal const string SaveFailedLead = "Could not save: ";

    // A write failure keeps the session dirty with "Could not save: …"; any other failure clears "Saving…" and is rethrown
    // unlogged, as before the save left the UI thread, for whoever runs the save to report. A sidecar written before the
    // copy's write failed keeps its new stamp, so the next Save finishes the move.
    private bool FailSave(ScenarioEditSession session, ScenarioSaveTicket ticket, Exception failure)
    {
        session.RecordSidecarWrite(ticket);
        if (failure is not (IOException or UnauthorizedAccessException))
        {
            SaveMessage = ReferenceEquals(_replacedUnder, session) ? ReplacedByImportText : null;
            NotifyState();
            ExceptionDispatchInfo.Throw(failure);
        }

        LogFailure(failure, "saving " + session.ScenarioId);
        SaveMessage = SaveFailedLead + failure.Message;
        NotifyState();
        return false;
    }

    // The write of a session closed (or of an editor disposed) while it ran: the file is written or not, and nothing is
    // shown on what is open now; true only when it was written.
    private bool CompleteStaleSave(ScenarioEditSession session, ScenarioSaveTicket ticket, Exception? failure)
    {
        if (failure is not null)
        {
            LogFailure(failure, "saving " + session.ScenarioId + " after it was closed");
        }
        else
        {
            Log.ScenarioEditorTheSaveOfEnded(session.ScenarioId);
        }

        if (!_disposed)
        {
            NotifyState();
        }

        return (failure is null) && !_disposed && (ticket.Result is { Outcome: ScenarioSaveOutcome.Saved });
    }

    // The browser's SaveSettled, and the first step of every leave question here: finishes once the save in flight, if
    // any, has ended; already complete when none is.
    private Task SaveSettledAsync() => (_saving is { } saving) ? SettleAsync(saving.Completion) : Task.CompletedTask;

    // Finishes with the save's outcome. A failure is the save's own to report (its message, or its rethrow to the
    // command); a waiter only notes it and answers false.
    private static async Task<bool> SettleAsync(Task<bool> save)
    {
        try
        {
            return await save;
        }
        catch (Exception ex)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ScenarioEditorTheSaveWaitedFor(ex.Message);
            }

            return false;
        }
    }

    // Runs the function through the post seam and finishes with its result once it has run. The continuations run inline
    // where it completes, on the UI thread, so the caller goes on there (tests run the queue as the UI thread).
    private Task<T> OnUiAsync<T>(Func<T> action)
    {
        var done = new TaskCompletionSource<T>();
        _services.Post(() =>
        {
            try
            {
                done.SetResult(action());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    // An import, merge or delete writing over or removing one working copy; its continuations run inline, on the UI
    // thread where it ends.
    private sealed class PendingReplace(string artccId, string id)
    {
        public string ArtccId { get; } = artccId;

        public string Id { get; } = id;

        public TaskCompletionSource Done { get; } = new();

        public bool Covers(string artccId, string scenarioId) => (ArtccId == artccId) && (Id == scenarioId);
    }

    // One save being written: its session, the replace count when it started, and its completion, which exists before
    // anything about the save is shown. Its continuations run inline, on the UI thread where it ends.
    private sealed class SaveInFlight(ScenarioEditSession session, int replaces)
    {
        private readonly TaskCompletionSource<bool> _done = new();

        public ScenarioEditSession Session { get; } = session;

        public int Replaces { get; } = replaces;

        // The refusal of a file changed on disk, until the question about it is asked; null otherwise.
        public ScenarioSaveResult? Refused { get; set; }

        public Task<bool> Completion => _done.Task;

        public void Finish(bool written) => _done.SetResult(written);

        public void Fail(Exception failure) => _done.SetException(failure);
    }
}

internal static partial class ScenarioEditorViewModelBackgroundLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Scenario editor: the open of {Id} was overtaken by a newer one; its read is dropped")]
    internal static partial void ScenarioEditorTheOpenOfWas(this ILogger logger, Exception? ex, string id);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scenario editor: the save of {Id} was refused: {Reason}")]
    internal static partial void ScenarioEditorTheSaveOfWas(this ILogger logger, string id, string? reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Scenario editor: the save of {Id} ended after it was closed; nothing shown")]
    internal static partial void ScenarioEditorTheSaveOfEnded(this ILogger logger, string id);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Scenario editor: the save waited for failed ({Message}); going on")]
    internal static partial void ScenarioEditorTheSaveWaitedFor(this ILogger logger, string message);
}
