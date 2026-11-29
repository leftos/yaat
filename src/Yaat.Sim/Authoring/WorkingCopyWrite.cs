namespace Yaat.Sim.Authoring;

/// <summary>
/// Writing a changed scenario document back to its working copy: the changed text saved in place through
/// <see cref="LocalScenarioStore.SaveWorkingCopy"/> (which backs the copy up first), and what became of the copy. The
/// caller reads the copy, changes its document and checks the text it read; making a working copy from a mirror is the
/// caller's.
/// </summary>
internal static class WorkingCopyWrite
{
    /// <summary>The reason a copy open in the editor is not written by a store-wide write.</summary>
    internal const string OpenInEditorText = "open in the editor";

    /// <summary>
    /// Writes one working copy's changed text in place and reports what became of it: failed with the save's message when
    /// the store did not take it, and saved (carrying the previous text and the written text) when it did.
    /// </summary>
    /// <param name="store">The store written to.</param>
    /// <param name="artccId">The ARTCC of the copy.</param>
    /// <param name="copy">The working copy written.</param>
    /// <param name="text">The copy's text before the change and the changed text to write.</param>
    /// <param name="applied">The number of changes the text carries.</param>
    /// <returns>What became of the copy.</returns>
    internal static ScenarioCopyWrite Save(LocalScenarioStore store, string artccId, ScenarioCopyRef copy, (string Old, string New) text, int applied)
    {
        try
        {
            store.SaveWorkingCopy(artccId, copy.Id, text.New);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ScenarioCopyWrite(copy, ScenarioCopyWriteOutcome.Failed, null, 0, ex.Message, null, null);
        }

        return new ScenarioCopyWrite(copy, ScenarioCopyWriteOutcome.Saved, copy.Id, applied, null, text.Old, text.New);
    }
}
