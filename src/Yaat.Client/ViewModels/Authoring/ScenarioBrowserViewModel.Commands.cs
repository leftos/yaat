using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Client.ViewModels.Authoring;

// The toolbar and context-menu commands. Each reads its row and ARTCC on the UI thread when it starts, runs its store
// and file work on a pool thread, and asks its prompts and applies its results through the post. Every failure, a
// prompt's included, becomes a notice naming the scenario; none throws.
public sealed partial class ScenarioBrowserViewModel
{
    /// <summary>The name a new scenario starts with.</summary>
    public const string NewScenarioName = "New scenario";

    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    /// <summary>Re-reads whether a scenario can be tested in the room; the window calls it when that changes.</summary>
    public void RefreshTestInRoom() => TestInRoomCommand.NotifyCanExecuteChanged();

    private bool CanUseArtcc() => _artcc is not null;

    private bool CanDuplicate() => SelectedRow is { Kind: ScenarioRowKind.WorkingCopy, IsCorrupt: false };

    private bool CanDelete() => SelectedRow is { Kind: ScenarioRowKind.WorkingCopy };

    private bool CanSaveCopy() => SelectedRow is not null;

    private bool CanStartWorkingCopy() => SelectedRow is { Kind: ScenarioRowKind.Server, IsCorrupt: false, HasWorkingCopy: false };

    private bool CanOpen() => (SelectedRow is { IsCorrupt: false } row) && !HasCorruptCopy(row);

    /// <summary>What Test in Room needs, shown by each of its controls while it is grayed.</summary>
    public const string TestInRoomNeeds = "Needs a readable working copy selected, a room you are in, and the mentor or instructor role.";

    private bool CanTestInRoom() => (SelectedRow is { Kind: ScenarioRowKind.WorkingCopy, IsCorrupt: false }) && _services.CanLoadInRoom();

    // A server row whose working copy is corrupt, or not listed, opens nothing.
    private bool HasCorruptCopy(ScenarioBrowserRowViewModel row) =>
        (row.Kind == ScenarioRowKind.Server) && row.HasWorkingCopy && (LocalRows.FirstOrDefault(r => r.Id == row.Id) is not { IsCorrupt: false });

    /// <summary>Creates a local-only scenario named <see cref="NewScenarioName"/> with a fresh id; the selection stays on the open copy.</summary>
    [RelayCommand(CanExecute = nameof(CanUseArtcc))]
    private Task NewAsync() => RunNoticedAsync("New", CreateNewAsync);

    private async Task<bool> CreateNewAsync(NoticeRun run)
    {
        string artcc = _artcc!;
        string id = NextId();
        string json = new JsonObject
        {
            ["id"] = id,
            ["name"] = NewScenarioName,
            ["artccId"] = artcc,
        }.ToJsonString(IndentedJson);
        LocalScenarioStore store = _services.Store;
        if (!await TryDoAsync(run, NewScenarioName, "create", () => store.CreateLocalScenario(artcc, json, id)).ConfigureAwait(false))
        {
            return false;
        }

        await ReloadAsync(artcc, new RowSelection(ScenarioBrowserTab.Local, id, FollowEditor: true), () => $"Created {LocalNameOf(id)}.")
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>Copies the selected working copy under a fresh id as a local-only copy; the selection stays on the open copy.</summary>
    [RelayCommand(CanExecute = nameof(CanDuplicate))]
    private Task DuplicateAsync() => RunNoticedAsync("Duplicate", DuplicateSelectedAsync);

    private async Task<bool> DuplicateSelectedAsync(NoticeRun run)
    {
        if (SelectedRow is not { } row)
        {
            return false;
        }

        string artcc = _artcc!;
        string id = NextId();
        LocalScenarioStore store = _services.Store;
        if (!await TryDoAsync(run, row.Name, "duplicate", () => store.DuplicateWorkingCopy(artcc, row.Id, id)).ConfigureAwait(false))
        {
            return false;
        }

        // What became of the sidecar, when there is something to say, takes the place of the duplicate's line. It is worded once
        // the rows are read again, since only they hold the new copy's name.
        ScenarioSidecarCopyResult sidecar = await Task.Run(() => store.CopyLocalScenarioSidecar(artcc, row.Id, id)).ConfigureAwait(false);
        await ReloadAsync(
                artcc,
                new RowSelection(ScenarioBrowserTab.Local, id, FollowEditor: true),
                () => SidecarCopyLine(sidecar, row.Name, LocalNameOf(id)) ?? $"Duplicated {row.Name} as {LocalNameOf(id)}."
            )
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>Deletes the selected working copy once the user confirms, then raises <see cref="WorkingCopyDeleted"/>.</summary>
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => RunNoticedAsync("Delete", DeleteSelectedAsync);

    private async Task<bool> DeleteSelectedAsync(NoticeRun run)
    {
        if (SelectedRow is not { } row)
        {
            return false;
        }

        string artcc = _artcc!;
        if (!await PromptAsync(run, row.Name, () => _services.Prompts.ConfirmDeleteAsync(row), false).ConfigureAwait(false))
        {
            return false;
        }

        // An open copy's save in flight lands first, and the delete runs inside the copy's replace mark, which holds any save
        // started later until WorkingCopyDeleted has closed the copy, so no save brings the deleted file back.
        await OnUiThenAsync(SaveSettled).ConfigureAwait(false);
        LocalScenarioStore store = _services.Store;
        bool deleted = false;
        await ReplacingAsync(
                artcc,
                row.Id,
                async () =>
                {
                    if (await TryDoAsync(run, row.Name, "delete", () => store.DeleteWorkingCopy(artcc, row.Id)).ConfigureAwait(false))
                    {
                        deleted = true;
                        await OnUiAsync(() => WorkingCopyDeleted?.Invoke(this, new ScenarioWorkingCopyDeletedEventArgs(artcc, row.Id)))
                            .ConfigureAwait(false);
                    }
                }
            )
            .ConfigureAwait(false);
        if (!deleted)
        {
            return false;
        }

        await ReloadAsync(artcc, new RowSelection(ScenarioBrowserTab.Local, row.Id, FollowEditor: true), () => $"Deleted {row.Name}.")
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>Writes the selected scenario's stored file, byte for byte, where the user picks.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveCopy))]
    private async Task SaveCopyAsync()
    {
        if (SelectedRow is not { } row)
        {
            return;
        }

        string artcc = _artcc!;
        string suggested = ScenarioExportViewModel.FileName(row.Name, row.Id);
        string? target = await PromptAsync<string?>(row.Name, () => _services.Prompts.PickSavePathAsync(suggested), null).ConfigureAwait(false);
        if (target is not null)
        {
            await TryDoAsync(null, row.Name, "save a copy of", () => File.WriteAllBytes(target, File.ReadAllBytes(StoredPath(artcc, row))))
                .ConfigureAwait(false);
        }
    }

    /// <summary>Starts the selected server scenario's working copy and selects it on the Local tab.</summary>
    [RelayCommand(CanExecute = nameof(CanStartWorkingCopy))]
    private async Task StartWorkingCopyAsync()
    {
        if (SelectedRow is { } row)
        {
            await CreateWorkingCopyAsync(_artcc!, row, followEditor: true).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Raises <see cref="OpenRequested"/> for the selected working copy. A server row opens its working copy, started
    /// first when there is none, and selects it on the Local tab; a corrupt row or copy opens nothing.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        if ((SelectedRow is not { } row) || !CanOpen())
        {
            return;
        }

        string artcc = _artcc!;
        if (row.Kind == ScenarioRowKind.Server)
        {
            bool ready = row.HasWorkingCopy
                ? TrySelect(new RowSelection(ScenarioBrowserTab.Local, row.Id, FollowEditor: false))
                : await CreateWorkingCopyAsync(artcc, row, followEditor: false).ConfigureAwait(false);
            if (!ready)
            {
                return;
            }
        }

        await OnUiAsync(() => OpenRequested?.Invoke(this, new ScenarioOpenRequestedEventArgs(artcc, row.Id, ScenarioRowKind.WorkingCopy)))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Loads the selected working copy into the room through the room seam. The <see cref="TestInRoomGuard"/> is asked first,
    /// so an open copy's unsaved edits are saved (or dropped) and the room runs what the editor shows; then, while the room
    /// runs a scenario, the user is asked whether to replace it, and a no leaves the room alone.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTestInRoom))]
    private async Task TestInRoomAsync()
    {
        using IDisposable flow = BeginQuestionFlow();
        if (SelectedRow is not { Kind: ScenarioRowKind.WorkingCopy, IsCorrupt: false } row)
        {
            return;
        }

        string artcc = _artcc!;
        if (!await PromptAsync(row.Name, () => TestInRoomGuard(artcc, row.Id), false).ConfigureAwait(false))
        {
            return;
        }

        LocalScenarioStore store = _services.Store;
        (bool read, RoomLoad? load) = await TryStoreAsync(null, row.Name, "read", () => ReadForRoom(store, artcc, row.Id)).ConfigureAwait(false);
        if (!read || (load is null) || !await PromptAsync(row.Name, () => MayReplaceRunningAsync(row), false).ConfigureAwait(false))
        {
            return;
        }

        await LoadInRoomAsync(load, row).ConfigureAwait(false);
    }

    // What Test in Room sends: the working copy's own text, with the empty numbers an older file holds as null repaired (the
    // stored file is left as it is), and the text of the scenario sidecar kept beside it (the server merges it as it merges a
    // bundled one), else "{}": the editor shows the plain copy, so nothing is merged.
    private static RoomLoad ReadForRoom(LocalScenarioStore store, string artcc, string id)
    {
        string json = ScenarioNullNormalizer.Repair(store.ReadWorkingCopyText(artcc, id), out _);
        ScenarioMergedCopy merged = ScenarioSidecarFiles.Merge(json, store.GetScenarioSidecarPath(artcc, id));
        if ((merged.Off != ScenarioSidecarOff.None) || (merged.SidecarPath is not { } path) || !File.Exists(path))
        {
            return new RoomLoad(json, NoSidecar);
        }

        try
        {
            return new RoomLoad(json, File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // The file went between the merge and this read: the copy now has no sidecar.
            return new RoomLoad(json, NoSidecar);
        }
    }

    // True at once with no scenario running; else the user's answer to replacing it.
    private Task<bool> MayReplaceRunningAsync(ScenarioBrowserRowViewModel row) =>
        _services.RoomHasScenario() ? _services.Prompts.ConfirmReplaceRunningScenarioAsync(row.Name) : Task.FromResult(true);

    // The load opens no window, so its failure has its own notice.
    private async Task LoadInRoomAsync(RoomLoad load, ScenarioBrowserRowViewModel row)
    {
        try
        {
            await OnUiThenAsync(() => _services.LoadInRoom(load.Json, row.Name, row.OriginId, load.SidecarJson)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "loading " + row.Name + " in the room");
            await OnUiAsync(() => AddNotice(null, $"Could not load {row.Name} in the room: {ex.Message}")).ConfigureAwait(false);
        }
    }

    // The tail of every notice on a sidecar that was kept, whichever copy it names.
    internal const string SidecarKeptClause = " already had a sidecar with YAAT-only settings; it was kept.";

    // The status line for a duplicate whose id already had a sidecar: it names the new copy, whose sidecar was kept.
    internal static string SidecarKeptText(string sourceName, string newName) =>
        ((newName == sourceName) ? "The duplicate" : newName) + SidecarKeptClause;

    // The status line for what became of the source's sidecar when a duplicate was made: kept because the duplicate's id already
    // had one, or not copied; null when there is nothing to say.
    private static string? SidecarCopyLine(ScenarioSidecarCopyResult result, string sourceName, string newName) =>
        result.Status switch
        {
            ScenarioSidecarCopyStatus.TargetExists => SidecarKeptText(sourceName, newName),
            ScenarioSidecarCopyStatus.Failed => $"Could not copy the scenario sidecar: {result.Message}",
            _ => null,
        };

    // Starts an import's run: its notices are the import's, and it counts the files imported and failed.
    private static ImportTally OnImportStarted() => new();

    // Counts one file of an import: imported when it gave an id, failed when it raised a notice and was not imported.
    private static void OnImportedFile(ImportTally tally, string? importedId, int raisedBefore)
    {
        if (importedId is not null)
        {
            tally.Imported.Add(importedId);
        }
        else if (tally.Raised > raisedBefore)
        {
            tally.Failed++;
        }
    }

    // The import's status line, once its rows are in: the one file's name, or that it failed; how many of several files
    // were imported. Null (the line is left) for one file skipped.
    private string? ImportStatus(ImportTally tally, IReadOnlyList<string> paths)
    {
        if (paths.Count == 1)
        {
            if (tally.Imported.Count == 1)
            {
                return ImportedText(LocalNameOf(tally.Imported[0]));
            }

            return (tally.Failed > 0) ? ImportFailedText(Path.GetFileName(paths[0])) : null;
        }

        string count = $"Imported {tally.Imported.Count} of {paths.Count} files";
        return (tally.Failed > 0) ? $"{count}; {tally.Failed} failed (see notices)." : count + ".";
    }

    // The status line of an import of one file that was imported, by the scenario's name.
    internal static string ImportedText(string name) => $"Imported {name}.";

    // The status line of an import of one file that failed, by the file's name.
    internal static string ImportFailedText(string fileName) => $"Could not import {fileName} (see notices).";

    // Ends an import's run; one that imported a file and raised no notice clears the earlier imports' notices.
    private Task OnImportFinishedAsync(ImportTally tally) => EndNoticesAsync(tally, tally.Imported.Count > 0);

    // An import's run: the ids of the files it imported and how many failed.
    private sealed class ImportTally() : NoticeRun("Import")
    {
        public List<string> Imported { get; } = [];

        public int Failed { get; set; }
    }

    // The text Test in Room carries for a copy with no sidecar: the server merges nothing.
    private const string NoSidecar = "{}";

    private sealed record RoomLoad(string Json, string SidecarJson);

    // Starts the working copy and selects it, or with followEditor the copy the editor has open (Open selects the new copy,
    // since the editor is about to open it; Start working copy follows the editor).
    private async Task<bool> CreateWorkingCopyAsync(string artcc, ScenarioBrowserRowViewModel row, bool followEditor)
    {
        LocalScenarioStore store = _services.Store;
        if (!await TryDoAsync(null, row.Name, "start a working copy of", () => store.CreateWorkingCopy(artcc, row.Id)).ConfigureAwait(false))
        {
            return false;
        }

        await ReloadAsync(artcc, new RowSelection(ScenarioBrowserTab.Local, row.Id, followEditor), null).ConfigureAwait(false);
        return true;
    }

    private string NextId() => ScenarioIdGenerator.Create(_services.Clock.GetUtcNow(), _services.Random);

    private string StoredPath(string artcc, ScenarioBrowserRowViewModel row) =>
        row.Kind == ScenarioRowKind.WorkingCopy ? _services.Store.GetWorkingCopyPath(artcc, row.Id) : _services.Store.GetMirrorPath(artcc, row.Id);

    // Runs the store or file work on a pool thread; a failure is logged and posted as a notice naming the scenario, the
    // given command run's when there is one.
    private async Task<(bool Ok, T? Value)> TryStoreAsync<T>(NoticeRun? run, string name, string what, Func<T> work)
    {
        (T? value, string? failure) = await TryStepAsync(run, name, what, work).ConfigureAwait(false);
        return (failure is null, value);
    }

    // As above, for work outside a command run.
    private Task<(bool Ok, T? Value)> TryStoreAsync<T>(string name, string what, Func<T> work) => TryStoreAsync(null, name, what, work);

    private async Task<bool> TryDoAsync(NoticeRun? run, string name, string what, Action work) =>
        await TryStepAsync(run, name, what, work).ConfigureAwait(false) is null;

    // Runs the store or file work on a pool thread: its value, or default and the failure's message, logged and posted as
    // a notice naming the scenario.
    private async Task<(T? Value, string? Failure)> TryStepAsync<T>(NoticeRun? run, string name, string what, Func<T> work)
    {
        try
        {
            return (await Task.Run(work).ConfigureAwait(false), null);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "trying to " + what + " " + name);
            await OnUiAsync(() => AddNotice(run, StepFailureNotice(what, name, ex.Message))).ConfigureAwait(false);
            return (default, ex.Message);
        }
    }

    // The notice of a failed step. A failure to record an export says itself that the file was written, so no lead goes before it.
    private static string StepFailureNotice(string what, string name, string reason) =>
        reason.StartsWith(LocalScenarioStore.ExportUnmarkedText, StringComparison.Ordinal)
            ? $"{name}: {reason}"
            : $"Could not {what} {name}: {reason}";

    // As the value form, for work with no value: null once done, else the failure's message.
    private async Task<string?> TryStepAsync(NoticeRun? run, string name, string what, Action work)
    {
        (_, string? failure) = await TryStepAsync(
                run,
                name,
                what,
                () =>
                {
                    work();
                    return true;
                }
            )
            .ConfigureAwait(false);
        return failure;
    }

    // Runs a prompt (or other UI work) through the post, holding a question flow until it ends; a failure is a notice
    // naming the scenario and gives the fallback. The notice says "window", since file pickers and the merge window open here too.
    private async Task<T> PromptAsync<T>(NoticeRun? run, string name, Func<Task<T>> prompt, T fallback)
    {
        using IDisposable flow = BeginQuestionFlow();
        try
        {
            return await OnUiAsync(prompt).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "asking about " + name);
            await OnUiAsync(() => AddNotice(run, $"Could not open the window for {name}: {ex.Message}")).ConfigureAwait(false);
            return fallback;
        }
    }

    // As above, for a prompt outside a command run.
    private Task<T> PromptAsync<T>(string name, Func<Task<T>> prompt, T fallback) => PromptAsync(null, name, prompt, fallback);

    private void NotifyCommands()
    {
        NewCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        SaveCopyCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        StartWorkingCopyCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
        TestInRoomCommand.NotifyCanExecuteChanged();
        ExportJsonCommand.NotifyCanExecuteChanged();
        ExportCleanJsonCommand.NotifyCanExecuteChanged();
        ExportAllUnexportedCommand.NotifyCanExecuteChanged();
        ResolveServerChangesCommand.NotifyCanExecuteChanged();
    }
}
