using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

// Export JSON, Export clean JSON and Export all unexported. Export JSON (and Export all) of a copy with a scenario sidecar
// writes a zip of the copy and its sidecar; every other export writes a single JSON file. Each asks the ExportGuard first (the editor asks Save /
// Discard / Cancel when the copy is open with unsaved edits), then prepares the export from the saved file on a pool
// thread: a refused or corrupt copy is a notice and writes nothing; a written one names its YAAT-only parts and
// warnings in notices and sets the status line. A failed write is a notice and records nothing; the rows are re-read
// after every export, so the Unexported badge follows.
public sealed partial class ScenarioBrowserViewModel
{
    /// <summary>The status line when Export all unexported finds no copy with unexported changes.</summary>
    public const string NothingToExportText = "Nothing to export.";

    // How many copy names the unexported-changes question lists before "and N more".
    private const int UnexportedNamesShown = 5;

    /// <summary>
    /// Gets or sets what is asked, on the UI thread, before a working copy (its ARTCC and id) is exported: true to export
    /// its saved file, false to stop. The editor sets it to ask when that copy is open with unsaved edits; with no editor
    /// it always answers true.
    /// </summary>
    public Func<string, string, Task<bool>> ExportGuard { get; set; } = (_, _) => Task.FromResult(true);

    /// <summary>
    /// Gets or sets what is asked, on the UI thread, before Test in Room reads a working copy (its ARTCC and id): as the
    /// <see cref="ExportGuard"/>, with the question worded for the room. The editor sets it; with no editor it always
    /// answers true.
    /// </summary>
    public Func<string, string, Task<bool>> TestInRoomGuard { get; set; } = (_, _) => Task.FromResult(true);

    private bool CanExport() => ExportTarget() is not null;

    // Every export is off for a corrupt row and for a server row with no readable working copy.
    private bool CanExportAll() => (_artcc is not null) && ((SelectedRow is null) || CanExport());

    // The working copy the selected row stands for: the row itself, or a server row's copy; null when there is none or
    // it is corrupt.
    private ScenarioBrowserRowViewModel? ExportTarget() =>
        SelectedRow switch
        {
            { Kind: ScenarioRowKind.WorkingCopy, IsCorrupt: false } copy => copy,
            { Kind: ScenarioRowKind.Server, HasWorkingCopy: true } server => LocalRows.FirstOrDefault(r => r.Id == server.Id)
                is { IsCorrupt: false } copy
                ? copy
                : null,
            _ => null,
        };

    /// <summary>Exports the selected working copy as vNAS JSON with every field kept, where the user picks.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportJsonAsync() => RunNoticedAsync("Export", run => ExportSelectedAsync(run, ExportKind.Full));

    /// <summary>Exports the selected working copy as vNAS JSON without the fields YAAT does not model and the YAAT-only parts.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportCleanJsonAsync() => RunNoticedAsync("Export", run => ExportSelectedAsync(run, ExportKind.Clean));

    /// <summary>
    /// Exports every working copy with unexported changes as full vNAS JSON into the folder the user picks, each named after
    /// its scenario and id. With none marked it only says so; a Cancel at the open copy's question stops it before any write.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExportAll))]
    private async Task ExportAllUnexportedAsync()
    {
        using IDisposable flow = BeginQuestionFlow();
        string artcc = _artcc!;
        ScenarioBrowserRowViewModel[] marked = MarkedRows();
        if (marked.Length == 0)
        {
            await OnUiAsync(() => StatusText = NothingToExportText).ConfigureAwait(false);
            return;
        }

        await ExportMarkedAsync(FullJobs(artcc, marked)).ConfigureAwait(false);
    }

    private static ExportJob[] FullJobs(string artcc, IEnumerable<ScenarioBrowserRowViewModel> rows) =>
        [.. rows.Select(r => new ExportJob(artcc, r, ExportKind.Full, null))];

    // The shown ARTCC's working copies with unexported changes, corrupt ones left out.
    private ScenarioBrowserRowViewModel[] MarkedRows() => [.. LocalRows.Where(r => r.HasUnexportedChanges && !r.IsCorrupt)];

    // Export all, answered at the unexported-changes question: true once every marked copy was written; a cancelled
    // folder pick or guard stays, and a copy that failed stays with the status line naming it.
    private async Task<bool> ExportAllBeforeLeavingAsync(ExportJob[] jobs)
    {
        IReadOnlyList<ExportFailure>? failures = await ExportMarkedAsync(jobs).ConfigureAwait(false);
        if (failures is null)
        {
            return false;
        }

        if (failures.Count == 0)
        {
            return true;
        }

        string status = StatusOf(failures[0]);
        await OnUiAsync(() => StatusText = status).ConfigureAwait(false);
        return false;
    }

    // A failure to record says itself that the file was written, so it is shown as it is.
    private static string StatusOf(ExportFailure failure) =>
        failure.Reason.StartsWith(LocalScenarioStore.ExportUnmarkedText, StringComparison.Ordinal)
            ? failure.Reason
            : $"Could not export {failure.Name}: {failure.Reason}";

    // Picks the folder, asks each copy's guard, exports every job's copy into it, then re-reads the shown ARTCC's rows.
    // Null when the pick was cancelled or a guard refused (nothing written); else the copies that were not written.
    private async Task<IReadOnlyList<ExportFailure>?> ExportMarkedAsync(ExportJob[] jobs)
    {
        string? folder = await PromptAsync<string?>("Export all", () => _services.Prompts.PickExportFolderAsync(), null).ConfigureAwait(false);
        if ((folder is null) || !await AllGuardsAllowAsync(jobs).ConfigureAwait(false))
        {
            return null;
        }

        var export = new ScenarioExportViewModel(_services.Store, _services.Clock);
        bool severalArtccs = jobs.Select(j => j.Artcc).Distinct(StringComparer.Ordinal).Skip(1).Any();
        List<ExportFailure> failures = [];
        foreach (ExportJob job in jobs)
        {
            (PreparedExport? prepared, string? failure) = await PrepareExportAsync(export, job).ConfigureAwait(false);
            if (prepared is not { } ready)
            {
                failures.Add(new ExportFailure(job.Row.Name, failure ?? "it could not be read"));
                continue;
            }

            bool zip = ScenarioExportViewModel.ZipsWith(job.Kind, ready.Source);
            string name = BulkFileName(job, severalArtccs);
            string path = Path.Combine(folder, zip ? ScenarioExportViewModel.ZipFileName(name) : name);
            if (await WriteExportAsync(export, job, ready, path, zip).ConfigureAwait(false) is { } reason)
            {
                failures.Add(new ExportFailure(job.Row.Name, reason));
            }
        }

        int written = jobs.Length - failures.Count;
        await OnUiAsync(() => StatusText = $"Exported {written} of {jobs.Length} {(jobs.Length == 1 ? "scenario" : "scenarios")} to {folder}.")
            .ConfigureAwait(false);
        if (_artcc is { } shown)
        {
            await ReloadAsync(shown, null, null).ConfigureAwait(false);
        }

        return failures;
    }

    // A job's file name in Export all: "{name}-{id}.json", led by "{ARTCC}-" when the jobs span several ARTCCs so that two
    // copies with the same name and id do not write the same file.
    private static string BulkFileName(ExportJob job, bool withArtcc)
    {
        string name = ScenarioExportViewModel.BulkFileName(job.Row.Name, job.Row.Id);
        return withArtcc ? $"{job.Artcc}-{name}" : name;
    }

    // The selected copy's export as a run: true once its file was written, so only a written export clears the earlier
    // exports' notices.
    private async Task<bool> ExportSelectedAsync(NoticeRun run, ExportKind kind)
    {
        using IDisposable flow = BeginQuestionFlow();
        if (ExportTarget() is not { } row)
        {
            return false;
        }

        var job = new ExportJob(_artcc!, row, kind, run);
        if (!await PromptAsync(run, row.Name, () => ExportGuard(job.Artcc, row.Id), false).ConfigureAwait(false))
        {
            return false;
        }

        var export = new ScenarioExportViewModel(_services.Store, _services.Clock);
        (PreparedExport? prepared, _) = await PrepareExportAsync(export, job).ConfigureAwait(false);
        bool written = false;
        if (prepared is { } ready)
        {
            bool zip = ScenarioExportViewModel.ZipsWith(kind, ready.Source);
            string? path = await PickExportPathAsync(row, zip).ConfigureAwait(false);
            written = (path is not null) && (await WriteExportAsync(export, job, ready, path, zip).ConfigureAwait(false) is null);
            if (written)
            {
                await OnUiAsync(() => StatusText = $"Exported {row.Name} to {path}.").ConfigureAwait(false);
            }
        }

        await ReloadAsync(job.Artcc, null, null).ConfigureAwait(false);
        return written;
    }

    // Asks where a single export goes: the JSON picker, or the zip picker when the copy has a scenario sidecar.
    private Task<string?> PickExportPathAsync(ScenarioBrowserRowViewModel row, bool zip)
    {
        string suggested = ScenarioExportViewModel.FileName(row.Name, row.Id);
        return PromptAsync<string?>(
            row.Name,
            () =>
                zip
                    ? _services.Prompts.PickExportZipPathAsync(ScenarioExportViewModel.ZipFileName(suggested))
                    : _services.Prompts.PickExportPathAsync(suggested),
            null
        );
    }

    // Asks the guard for each copy in turn (only the open copy with unsaved edits asks the user); false at the first no.
    private async Task<bool> AllGuardsAllowAsync(ExportJob[] jobs)
    {
        foreach (ExportJob job in jobs)
        {
            if (!await PromptAsync(job.Row.Name, () => ExportGuard(job.Artcc, job.Row.Id), false).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    // The prepared export and the copy and sidecar text it was built from when it can be written, else null and why not;
    // a refused or corrupt copy is a notice, a failure to read it too.
    private async Task<(PreparedExport? Prepared, string? Failure)> PrepareExportAsync(ScenarioExportViewModel export, ExportJob job)
    {
        (ScenarioExportSource? source, string? readFailure) = await TryStepAsync(
                job.Notices,
                job.Row.Name,
                "reading the copy of",
                () => _services.Store.ReadExportSource(job.Artcc, job.Row.Id)
            )
            .ConfigureAwait(false);
        if (source is null)
        {
            return (null, readFailure ?? "it could not be read");
        }

        (ExportResult? result, string? failure) = await TryStepAsync(
                job.Notices,
                job.Row.Name,
                "preparing the export of",
                () => export.Prepare(job.Artcc, job.Row.Id, job.Kind, source)
            )
            .ConfigureAwait(false);
        if (result is null)
        {
            return (null, failure ?? "it could not be read");
        }

        if (result.Outcome != ExportOutcome.Written)
        {
            await OnUiAsync(() => AddNotice(job.Notices, ScenarioExportViewModel.RefusalNotice(job.Row.Name, result))).ConfigureAwait(false);
            return (null, ScenarioExportViewModel.RefusalReason(result));
        }

        return (new PreparedExport(result, source), null);
    }

    // Writes and records the export, as a zip with the copy's scenario sidecar when zip is set, then posts its warnings:
    // null once written. A failed write is a notice, records nothing and gives its reason.
    private async Task<string?> WriteExportAsync(ScenarioExportViewModel export, ExportJob job, PreparedExport prepared, string path, bool zip)
    {
        Action write = zip
            ? () => export.WriteZip(job.Artcc, job.Row.Id, prepared.Result, path, prepared.Source)
            : () => export.Write(job.Artcc, job.Row.Id, prepared.Result, path, prepared.Source);
        if (await TryStepAsync(job.Notices, job.Row.Name, "exporting", write).ConfigureAwait(false) is { } failure)
        {
            return failure;
        }

        IReadOnlyList<string> notices = ScenarioExportViewModel.WarningNotices(job.Row.Name, job.Kind, prepared.Result, sidecarIncluded: zip);
        if (notices.Count > 0)
        {
            await OnUiAsync(() =>
                {
                    foreach (string notice in notices)
                    {
                        AddNotice(job.Notices, notice);
                    }
                })
                .ConfigureAwait(false);
        }

        return null;
    }

    // One copy's export: its ARTCC, its row, the kind, and the command run its notices count toward (null for none).
    private sealed record ExportJob(string Artcc, ScenarioBrowserRowViewModel Row, ExportKind Kind, NoticeRun? Notices);

    // A written export ready to be written to its file, with the copy and sidecar text it was built from.
    private sealed record PreparedExport(ExportResult Result, ScenarioExportSource Source);

    // A marked copy Export all did not write: its name and why.
    private sealed record ExportFailure(string Name, string Reason);
}
