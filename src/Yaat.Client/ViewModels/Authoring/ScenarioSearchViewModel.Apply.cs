using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>Apply ticked and Revert last apply.</summary>
public sealed partial class ScenarioSearchViewModel
{
    /// <summary>The outcome of a copy none of whose changes still applies.</summary>
    public const string UnchangedText = "unchanged: none of its changes still applies";

    private LastApply? _lastApply;

    /// <summary>Gets whether there is a last apply that Revert last apply can undo.</summary>
    public bool CanRevert => _lastApply is not null;

    private bool CanApply => (!IsBusy) && (CheckedCount > 0);

    // The rows of the copy open at the preview become one unsaved undo step in the editor, while that copy is still open and
    // as the preview read it; every other ticked row is written to the store, refused for a copy open now.
    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        List<ScenarioSearchRowViewModel> ticked = [.. Rows.Where(r => r.IsIncluded)];
        var names = Rows.GroupBy(r => r.Change.Copy).ToDictionary(g => g.Key, g => g.First().ScenarioName);
        List<ScenarioChange> inEditor = [.. ticked.Where(r => r.IsOpenCopy).Select(r => r.Change)];
        List<ScenarioChange> toStore = [.. ticked.Where(r => !r.IsOpenCopy).Select(r => r.Change)];
        OutcomeLines.Clear();
        int appliedInEditor = ApplyInEditor(inEditor, names);
        ScenarioSearchWriteResult written = ScenarioSearch.Write(_context.Store, ArtccId, toStore, OpenIds(_context.OpenCopyId()));
        _context.CopiesWritten();
        int routeSkipped = Rows.Count(r => r.HasNewError && (!r.IsIncluded));
        ScenarioCopyRef? editorCopy = (appliedInEditor > 0) ? inEditor[0].Copy : null;
        ShowWritten(written, names);
        int saved = written.Copies.Where(c => c.Outcome == ScenarioCopyWriteOutcome.Saved).Sum(c => c.Applied);
        StatusText =
            $"Last apply {_context.Clock.GetLocalNow():HH:mm}: {saved} {((saved == 1) ? "change" : "changes")} saved, "
            + $"{routeSkipped} skipped by the route check, {appliedInEditor} made in the open scenario and not saved yet";
        bool anything = (editorCopy is not null) || written.Copies.Any(c => c.Outcome == ScenarioCopyWriteOutcome.Saved);
        SetLastApply(anything ? new LastApply(written, editorCopy, names) : null);
        ClearRows();
    }

    [RelayCommand(CanExecute = nameof(CanRevert))]
    private void Revert()
    {
        if (_lastApply is not { } last)
        {
            return;
        }

        ScenarioSearchRevertResult reverted = ScenarioSearch.Revert(_context.Store, ArtccId, last.Written, OpenIds(_context.OpenCopyId()));
        _context.CopiesWritten();
        OutcomeLines.Clear();
        foreach (ScenarioCopyRevert copy in reverted.Copies)
        {
            OutcomeLines.Add($"{NameOf(last.Names, copy.Copy)}: {RevertText(copy)}");
        }

        if (last.EditorCopy is { } editorCopy)
        {
            OutcomeLines.Add($"{NameOf(last.Names, editorCopy)}: {UseUndoThereText}");
        }

        int restored = reverted.Copies.Count(c => c.Outcome is ScenarioRevertOutcome.Restored or ScenarioRevertOutcome.Deleted);
        StatusText = $"Reverted the last apply: {restored} of {reverted.Copies.Count} written copies put back";
        SetLastApply(null);
    }

    // Applies the preview's open-copy rows in the editor when the copy open now is the one the preview read, unchanged;
    // refuses them all otherwise. Returns the number applied.
    private int ApplyInEditor(List<ScenarioChange> changes, Dictionary<ScenarioCopyRef, string> names)
    {
        if (changes.Count == 0)
        {
            return 0;
        }

        string name = NameOf(names, changes[0].Copy);
        if (!OpenCopyAsPreviewed())
        {
            OutcomeLines.Add($"{name}: {OpenCopyChangedText}");
            return 0;
        }

        int applied = _context.ApplyToOpenCopy(changes);
        OutcomeLines.Add($"{name}: {((applied > 0) ? AppliedInEditorText : UnchangedText)}");
        return applied;
    }

    private bool OpenCopyAsPreviewed()
    {
        if ((_previewedOpenCopy is not { } previewed) || (!string.Equals(_context.OpenCopyId(), previewed.Id, StringComparison.Ordinal)))
        {
            return false;
        }

        return string.Equals(_context.OpenCopySource()?.Document.Write(), previewed.Text, StringComparison.Ordinal);
    }

    private void ShowWritten(ScenarioSearchWriteResult written, Dictionary<ScenarioCopyRef, string> names)
    {
        foreach (ScenarioCopyWrite copy in written.Copies)
        {
            OutcomeLines.Add($"{NameOf(names, copy.Copy)}: {WriteText(copy)}");
        }
    }

    private void SetLastApply(LastApply? last)
    {
        _lastApply = last;
        OnPropertyChanged(nameof(ShowsPreviewHeader));
        OnPropertyChanged(nameof(CanRevert));
        RevertCommand.NotifyCanExecuteChanged();
    }

    private static HashSet<string> OpenIds(string? openId) => (openId is null) ? [] : new HashSet<string>([openId], StringComparer.Ordinal);

    private static string NameOf(IReadOnlyDictionary<ScenarioCopyRef, string> names, ScenarioCopyRef copy) => names.GetValueOrDefault(copy, copy.Id);

    private static string WriteText(ScenarioCopyWrite copy) =>
        copy.Outcome switch
        {
            ScenarioCopyWriteOutcome.Saved => (copy.Copy.Kind == ScenarioSourceKind.Mirror) ? "saved as a new working copy" : "saved",
            ScenarioCopyWriteOutcome.Refused => $"not written: {copy.Reason}",
            ScenarioCopyWriteOutcome.Failed => $"failed: {copy.Reason}",
            ScenarioCopyWriteOutcome.SkippedCorrupt => $"skipped, not a readable scenario: {copy.Reason}",
            _ => UnchangedText,
        };

    private static string RevertText(ScenarioCopyRevert copy) =>
        copy.Outcome switch
        {
            ScenarioRevertOutcome.Restored => "restored",
            ScenarioRevertOutcome.Deleted => "deleted the working copy made from the server version",
            _ => $"not reverted: {copy.Reason}",
        };

    // The last apply's writes, what it applied in the editor, and the scenario names its outcome lines use.
    private sealed record LastApply(ScenarioSearchWriteResult Written, ScenarioCopyRef? EditorCopy, Dictionary<ScenarioCopyRef, string> Names);
}
