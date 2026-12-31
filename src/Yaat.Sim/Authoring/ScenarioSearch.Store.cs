using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Authoring;

/// <summary>
/// Writing a checked replacement plan to an ARTCC's store, copy by copy with no cross-file transaction, and reverting the
/// last write. A working copy is saved in place (backed up first); a mirror's changes go to a new working copy made from
/// it, and the mirror itself is never written.
/// </summary>
public static partial class ScenarioSearch
{
    /// <summary>The reason a copy open in the editor is not written or reverted.</summary>
    public const string OpenInEditorText = WorkingCopyWrite.OpenInEditorText;

    /// <summary>The reason a mirror's changes are not written when a working copy of it already exists.</summary>
    public const string MirrorHasCopyText = "a working copy of this server version already exists";

    /// <summary>The reason a copy is not reverted when it no longer exists; nothing is recreated.</summary>
    public const string CopyGoneText = "the working copy no longer exists";

    /// <summary>The reason a copy is not reverted when its text is no longer what the write left.</summary>
    public const string ChangedSinceWriteText = "changed since the write; not reverted";

    /// <summary>The reason a mirror's changes are not written when its text changed between the read and the new copy.</summary>
    public const string MirrorChangedText = "the server version changed while YAAT was saving";

    /// <summary>
    /// Writes the changes to the store, one copy at a time: each working copy's text is read, changed and saved through
    /// <see cref="LocalScenarioStore.SaveWorkingCopy"/>; each mirror's changes are made on a new working copy of it (same
    /// id, the mirror as its origin). A copy that cannot be written is left as it was and the others proceed.
    /// </summary>
    /// <param name="store">The store written to.</param>
    /// <param name="artccId">The ARTCC whose copies the changes were planned on.</param>
    /// <param name="checkedChanges">The changes to make; skipped ones are ignored.</param>
    /// <param name="openCopyIds">The working copies open in the editor; their changes are refused, not written.</param>
    /// <returns>One result per copy the changes touch, in the order the changes first name them.</returns>
    public static ScenarioSearchWriteResult Write(
        LocalScenarioStore store,
        string artccId,
        IReadOnlyList<ScenarioChange> checkedChanges,
        IReadOnlySet<string> openCopyIds
    )
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(checkedChanges);
        ArgumentNullException.ThrowIfNull(openCopyIds);
        var results = new List<ScenarioCopyWrite>();
        IEnumerable<IGrouping<ScenarioCopyRef, ScenarioChange>> byCopy = checkedChanges
            .Where(c => c.Kind != ScenarioChangeKind.Skipped)
            .GroupBy(c => c.Copy);
        foreach (IGrouping<ScenarioCopyRef, ScenarioChange> group in byCopy)
        {
            ScenarioCopyWrite result = openCopyIds.Contains(group.Key.Id)
                ? Outcome(group.Key, ScenarioCopyWriteOutcome.Refused, OpenInEditorText)
                : WriteIsolated(store, artccId, group.Key, [.. group]);
            LogWrite(result);
            results.Add(result);
        }

        return new ScenarioSearchWriteResult(results);
    }

    /// <summary>
    /// Undoes a write, copy by copy, where the copy is still as the write left it: a saved working copy gets its previous
    /// text back through <see cref="LocalScenarioStore.SaveWorkingCopy"/> (so the undone text is backed up), and a working
    /// copy the write made from a mirror is deleted through <see cref="LocalScenarioStore.DeleteWorkingCopy"/> (backed up
    /// too). A copy open in the editor, changed since the write, or gone is left as it is; nothing else is touched.
    /// </summary>
    /// <param name="store">The store written to.</param>
    /// <param name="artccId">The ARTCC of the write.</param>
    /// <param name="written">The write's result.</param>
    /// <param name="openCopyIds">The working copies open in the editor; they are refused, not reverted.</param>
    /// <returns>One result per copy the write saved, in the write's order.</returns>
    public static ScenarioSearchRevertResult Revert(
        LocalScenarioStore store,
        string artccId,
        ScenarioSearchWriteResult written,
        IReadOnlySet<string> openCopyIds
    )
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(openCopyIds);
        var results = new List<ScenarioCopyRevert>();
        foreach (ScenarioCopyWrite write in written.Copies.Where(c => c.Outcome == ScenarioCopyWriteOutcome.Saved))
        {
            string id = write.WorkingCopyId ?? write.Copy.Id;
            ScenarioCopyRevert result = openCopyIds.Contains(id)
                ? new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Refused, OpenInEditorText)
                : RevertIsolated(store, artccId, write, id);
            LogRevert(result);
            results.Add(result);
        }

        return new ScenarioSearchRevertResult(results);
    }

    // One copy's write, with any exception it throws recorded as that copy's failure so the others still run.
    private static ScenarioCopyWrite WriteIsolated(LocalScenarioStore store, string artccId, ScenarioCopyRef copy, List<ScenarioChange> changes)
    {
        try
        {
            return WriteCopy(store, artccId, copy, changes);
        }
        catch (Exception ex)
        {
            Log.SearchAndReplaceWriteOfThrew(ex, copy.Kind, copy.Id);
            return Outcome(copy, ScenarioCopyWriteOutcome.Failed, ex.Message);
        }
    }

    private static ScenarioCopyWrite WriteCopy(LocalScenarioStore store, string artccId, ScenarioCopyRef copy, List<ScenarioChange> changes)
    {
        bool mirror = copy.Kind == ScenarioSourceKind.Mirror;
        if (mirror && File.Exists(store.GetWorkingCopyPath(artccId, copy.Id)))
        {
            return Outcome(copy, ScenarioCopyWriteOutcome.Refused, MirrorHasCopyText);
        }

        (string? oldText, string? readError) = ReadCopyText(store, artccId, copy);
        if (oldText is null)
        {
            return Outcome(copy, ScenarioCopyWriteOutcome.Failed, readError);
        }

        (ScenarioDocument? document, int applied, string? corrupt) = Changed(oldText, copy, changes);
        if (document is null)
        {
            return Outcome(copy, ScenarioCopyWriteOutcome.SkippedCorrupt, corrupt);
        }

        if (applied == 0)
        {
            return Outcome(copy, ScenarioCopyWriteOutcome.Unchanged, null);
        }

        string newText = document.Write();
        return mirror
            ? SaveFromMirror(store, artccId, copy, (oldText, newText), applied)
            : WorkingCopyWrite.Save(store, artccId, copy, (oldText, newText), applied);
    }

    private static (string? Text, string? Error) ReadCopyText(LocalScenarioStore store, string artccId, ScenarioCopyRef copy)
    {
        try
        {
            string text =
                (copy.Kind == ScenarioSourceKind.Mirror) ? store.ReadMirrorText(artccId, copy.Id) : store.ReadWorkingCopyText(artccId, copy.Id);
            return (text, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }

    // The copy's document with its changes applied, or null and why the text is not a scenario that can be changed.
    private static (ScenarioDocument? Document, int Applied, string? Corrupt) Changed(string text, ScenarioCopyRef copy, List<ScenarioChange> changes)
    {
        string? reason = LocalScenarioStore.CheckScenario(text, out JsonObject? _);
        if (reason is not null)
        {
            return (null, 0, reason);
        }

        ScenarioDocument document;
        try
        {
            document = ScenarioDocument.Read(text);
        }
        catch (JsonException ex)
        {
            return (null, 0, ex.Message);
        }

        int applied = Apply(document.Scenario, copy, changes);
        return (document, applied, null);
    }

    // Makes the mirror's working copy, checks it holds the mirror text the changes were made on, then saves the changed
    // text over it; when the check or the save fails the new copy is discarded, so a failed mirror write leaves no copy.
    private static ScenarioCopyWrite SaveFromMirror(
        LocalScenarioStore store,
        string artccId,
        ScenarioCopyRef copy,
        (string Old, string New) text,
        int applied
    )
    {
        try
        {
            store.CreateWorkingCopy(artccId, copy.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Outcome(copy, ScenarioCopyWriteOutcome.Failed, ex.Message);
        }

        if (!string.Equals(store.ReadWorkingCopyText(artccId, copy.Id), text.Old, StringComparison.Ordinal))
        {
            store.DiscardNewWorkingCopy(artccId, copy.Id);
            return Outcome(copy, ScenarioCopyWriteOutcome.Failed, MirrorChangedText);
        }

        try
        {
            store.SaveWorkingCopy(artccId, copy.Id, text.New);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            store.DiscardNewWorkingCopy(artccId, copy.Id);
            return Outcome(copy, ScenarioCopyWriteOutcome.Failed, ex.Message);
        }

        return new ScenarioCopyWrite(copy, ScenarioCopyWriteOutcome.Saved, copy.Id, applied, null, null, text.New);
    }

    // One copy's revert, with any exception it throws recorded as that copy's failure so the others still run.
    private static ScenarioCopyRevert RevertIsolated(LocalScenarioStore store, string artccId, ScenarioCopyWrite write, string id)
    {
        try
        {
            return RevertCopy(store, artccId, write, id);
        }
        catch (Exception ex)
        {
            Log.SearchAndReplaceRevertOfThrew(ex, id);
            return new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Failed, ex.Message);
        }
    }

    private static ScenarioCopyRevert RevertCopy(LocalScenarioStore store, string artccId, ScenarioCopyWrite write, string id)
    {
        (string? current, string? readError) = ReadCurrentText(store, artccId, id);
        if (current is null)
        {
            return new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Failed, readError);
        }

        if (!string.Equals(current, write.WrittenText, StringComparison.Ordinal))
        {
            return new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Refused, ChangedSinceWriteText);
        }

        try
        {
            return UndoCopy(store, artccId, write, id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Failed, ex.Message);
        }
    }

    // A working copy's text now, or null with CopyGoneText when it no longer exists, or the read's error.
    private static (string? Text, string? Error) ReadCurrentText(LocalScenarioStore store, string artccId, string id)
    {
        if (!File.Exists(store.GetWorkingCopyPath(artccId, id)))
        {
            return (null, CopyGoneText);
        }

        try
        {
            return (store.ReadWorkingCopyText(artccId, id), null);
        }
        catch (FileNotFoundException)
        {
            return (null, CopyGoneText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }

    // Restores a working copy's previous text, or deletes the copy the write made from a mirror.
    private static ScenarioCopyRevert UndoCopy(LocalScenarioStore store, string artccId, ScenarioCopyWrite write, string id)
    {
        if (write.Copy.Kind == ScenarioSourceKind.Mirror)
        {
            return store.DeleteWorkingCopy(artccId, id)
                ? new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Deleted, null)
                : new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Failed, CopyGoneText);
        }

        if (write.PreviousText is null)
        {
            return new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Failed, "YAAT kept no earlier text to go back to");
        }

        store.SaveWorkingCopy(artccId, id, write.PreviousText);
        return new ScenarioCopyRevert(write.Copy, id, ScenarioRevertOutcome.Restored, null);
    }

    private static ScenarioCopyWrite Outcome(ScenarioCopyRef copy, ScenarioCopyWriteOutcome outcome, string? reason) =>
        new(copy, outcome, null, 0, reason, null, null);

    private static void LogWrite(ScenarioCopyWrite result)
    {
        if (result.Outcome is ScenarioCopyWriteOutcome.Failed)
        {
            Log.SearchAndReplaceDidNotWrite(result.Copy.Kind, result.Copy.Id, result.Reason);
        }
        else
        {
            Log.SearchAndReplaceWriteOfChanges(result.Copy.Kind, result.Copy.Id, result.Outcome, result.Applied, result.Reason);
        }
    }

    private static void LogRevert(ScenarioCopyRevert result)
    {
        if (result.Outcome is ScenarioRevertOutcome.Failed or ScenarioRevertOutcome.Refused)
        {
            Log.SearchAndReplaceDidNotRevert(result.WorkingCopyId, result.Outcome, result.Reason);
        }
        else
        {
            Log.SearchAndReplaceRevertOf(result.WorkingCopyId, result.Outcome);
        }
    }
}

internal static partial class ScenarioSearchStoreLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Search and replace write of {Kind} {Id} threw")]
    internal static partial void SearchAndReplaceWriteOfThrew(this ILogger logger, Exception ex, ScenarioSourceKind kind, string id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Search and replace revert of {Id} threw")]
    internal static partial void SearchAndReplaceRevertOfThrew(this ILogger logger, Exception ex, string id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Search and replace did not write {Kind} {Id}: {Reason}")]
    internal static partial void SearchAndReplaceDidNotWrite(this ILogger logger, ScenarioSourceKind kind, string id, string? reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Search and replace write of {Kind} {Id}: {Outcome}, {Applied} changes {Reason}")]
    internal static partial void SearchAndReplaceWriteOfChanges(
        this ILogger logger,
        ScenarioSourceKind kind,
        string id,
        ScenarioCopyWriteOutcome outcome,
        int applied,
        string? reason
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "Search and replace did not revert {Id}: {Outcome} {Reason}")]
    internal static partial void SearchAndReplaceDidNotRevert(this ILogger logger, string id, ScenarioRevertOutcome outcome, string? reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Search and replace revert of {Id}: {Outcome}")]
    internal static partial void SearchAndReplaceRevertOf(this ILogger logger, string id, ScenarioRevertOutcome outcome);
}
