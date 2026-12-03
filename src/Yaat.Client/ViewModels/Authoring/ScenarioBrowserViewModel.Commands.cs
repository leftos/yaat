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
        if (!await TryDoAsync(run, NewScenarioName, "creating", () => store.CreateLocalScenario(artcc, json, id)).ConfigureAwait(false))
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
        if (!await TryDoAsync(run, row.Name, "duplicating", () => store.DuplicateWorkingCopy(artcc, row.Id, id)).ConfigureAwait(false))
        {
            return false;
        }

        // A sidecar line, when the copy has one to say, stays on the status line in place of the duplicate's.
        bool sidecarSaid = await CopySidecarToNewIdAsync(artcc, row.Id, id).ConfigureAwait(false);
        await ReloadAsync(
                artcc,
                new RowSelection(ScenarioBrowserTab.Local, id, FollowEditor: true),
                () => sidecarSaid ? null : $"Duplicated {row.Name} as {LocalNameOf(id)}."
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
                    if (await TryDoAsync(run, row.Name, "deleting", () => store.DeleteWorkingCopy(artcc, row.Id)).ConfigureAwait(false))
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
            await TryDoAsync(null, row.Name, "saving a copy", () => File.WriteAllBytes(target, File.ReadAllBytes(StoredPath(artcc, row))))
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
        (bool read, RoomLoad? load) = await TryStoreAsync(null, row.Name, "reading", () => ReadForRoom(store, artcc, row.Id)).ConfigureAwait(false);
        if (!read || (load is null) || !await PromptAsync(row.Name, () => MayReplaceRunningAsync(row), false).ConfigureAwait(false))
        {
            return;
        }

        await PromptAsync(row.Name, () => LoadInRoomAsync(load, row), false).ConfigureAwait(false);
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

    private async Task<bool> LoadInRoomAsync(RoomLoad load, ScenarioBrowserRowViewModel row)
    {
        await _services.LoadInRoom(load.Json, row.Name, row.OriginId, load.SidecarJson).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Copies the scenario sidecar kept beside the working copy of <paramref name="sourceId"/> to <paramref name="newId"/>,
    /// once a copy was written under the new id. No source sidecar copies nothing and says nothing; a sidecar the new id
    /// already has is kept, and a failure leaves the copy as written; either says so on the status line.
    /// </summary>
    /// <returns>True when it wrote a status line.</returns>
    private async Task<bool> CopySidecarToNewIdAsync(string artcc, string sourceId, string newId)
    {
        LocalScenarioStore store = _services.Store;
        ScenarioSidecarCopyResult result = await Task.Run(() => store.CopyLocalScenarioSidecar(artcc, sourceId, newId)).ConfigureAwait(false);
        string? line = result.Status switch
        {
            ScenarioSidecarCopyStatus.TargetExists => $"A scenario sidecar already exists for {newId}; it was kept.",
            ScenarioSidecarCopyStatus.Failed => $"Couldn't copy the scenario sidecar: {result.Message}",
            _ => null,
        };
        if (line is null)
        {
            return false;
        }

        await OnUiAsync(() => StatusText = line).ConfigureAwait(false);
        return true;
    }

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
                return $"Imported {LocalNameOf(tally.Imported[0])}.";
            }

            return (tally.Failed > 0) ? $"Couldn't import {Path.GetFileName(paths[0])} (see notices)." : null;
        }

        string count = $"Imported {tally.Imported.Count} of {paths.Count} files";
        return (tally.Failed > 0) ? $"{count}; {tally.Failed} failed (see notices)." : count + ".";
    }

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
        if (!await TryDoAsync(null, row.Name, "starting a working copy", () => store.CreateWorkingCopy(artcc, row.Id)).ConfigureAwait(false))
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
            LogFailure(ex, what + " " + name);
            await OnUiAsync(() => AddNotice(run, $"{name}: {ex.Message}")).ConfigureAwait(false);
            return (default, ex.Message);
        }
    }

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
    // naming the scenario and gives the fallback.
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
            await OnUiAsync(() => AddNotice(run, $"{name}: {ex.Message}")).ConfigureAwait(false);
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
