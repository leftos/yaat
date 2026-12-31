using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Simulation;

namespace Yaat.Client.ViewModels.Authoring;

// Import: several files at once, each read, checked and imported on a pool thread. A file whose id is free keeps it; a
// clash asks Compare… / New id / Keep id / Skip, and an answer applied to the remaining files answers the later clashes
// of the same kind (working copy, server scenario or both); a clash of another kind asks again. Compare… opens the merge
// window two-way over the scenario holding the id (mine) and the file (theirs): an applied merge is that file done, while a
// Compare that wrote nothing asks the clash again; it is never applied to the remaining files. A file that cannot be read,
// is rejected, names another ARTCC, or held empty numbers an older YAATEdit version wrote is a notice of the import. A
// scenario zip (Export JSON of a copy with a scenario sidecar) brings its sidecar, which the store writes beside the
// imported copy; Compare does not merge it (the window says so) and the working copy keeps its own. A zip of any other
// shape is not imported.
public sealed partial class ScenarioBrowserViewModel
{
    // The most one entry of a scenario zip may unpack to.
    private const int MaxScenarioZipEntryBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Gets or sets what is run, on the UI thread, before an import, a merge or a delete writes over or removes a
    /// working copy (its ARTCC and id; an import runs it before its ReplaceGuard is asked): the editor lets its save in
    /// flight land first and holds later saves of that copy until <see cref="ReplaceEnded"/>. With no editor it is
    /// complete at once.
    /// </summary>
    public Func<string, string, Task> ReplaceStarting { get; set; } = (_, _) => Task.CompletedTask;

    /// <summary>
    /// Gets or sets what is told, on the UI thread, once for each <see cref="ReplaceStarting"/>, when that import,
    /// merge or delete has ended, done or not (its ARTCC and id); the editor lets the saves held for it go on. With no
    /// editor it does nothing.
    /// </summary>
    public Action<string, string> ReplaceEnded { get; set; } = (_, _) => { };

    /// <summary>
    /// Raised on the UI thread, before <see cref="ReplaceEnded"/>, when a merge's write over a working copy was refused
    /// because the copy changed on disk since the merge window read it: nothing was replaced, so the editor drops the
    /// answer its MergeGuard recorded for the merge.
    /// </summary>
    public event EventHandler<ScenarioWorkingCopyReplacedEventArgs>? MergeRefused;

    /// <summary>The merge window's note when an import is compared with the scenario holding its id.</summary>
    public const string ImportCompareTwoWayNote = "The file and this scenario have no common starting version, so you choose every difference.";

    /// <summary>The merge window's note when an import compared with the scenario holding its id brings YAAT-only settings.</summary>
    public const string ImportYaatOnlyNote = "YAAT-only settings in this file are not merged; the working copy keeps its own.";

    /// <summary>Imports the scenario files the user picks into the shown ARTCC and selects the last one imported.</summary>
    [RelayCommand(CanExecute = nameof(CanUseArtcc))]
    private async Task ImportAsync()
    {
        using IDisposable flow = BeginQuestionFlow();
        string artcc = _artcc!;
        IReadOnlyList<string> paths = await PromptAsync<IReadOnlyList<string>>("Import", () => _services.Prompts.PickImportFilesAsync(), [])
            .ConfigureAwait(false);
        if (paths.Count == 0)
        {
            return;
        }

        ImportTally tally = OnImportStarted();
        var run = new ImportRun(tally);
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                int raised = tally.Raised;
                run.ImportedId = null;
                run.MergedId = null;
                await ImportFileAsync(artcc, paths[i], paths.Count - i - 1, run).ConfigureAwait(false);

                // A file merged by Compare… counts as neither imported nor failed, whatever notices its merge raised.
                OnImportedFile(tally, run.ImportedId, (run.MergedId is null) ? raised : tally.Raised);
            }

            RowSelection? select = (run.LastId is { } id) ? new RowSelection(ScenarioBrowserTab.Local, id, FollowEditor: true) : null;
            await ReloadAsync(artcc, select, () => MergedStatus(run, paths) ?? ImportStatus(tally, paths)).ConfigureAwait(false);
        }
        finally
        {
            await OnImportFinishedAsync(tally).ConfigureAwait(false);
        }
    }

    // The status line of one file that Compare… merged: "Merged {file} into {name}."; null for any other import.
    private string? MergedStatus(ImportRun run, IReadOnlyList<string> paths) =>
        ((paths.Count == 1) && (run.MergedId is { } id)) ? $"Merged {Path.GetFileName(paths[0])} into {LocalNameOf(id)}." : null;

    private async Task ImportFileAsync(string artcc, string path, int remaining, ImportRun run)
    {
        if (await ReadAndCheckAsync(artcc, path, run).ConfigureAwait(false) is not { } read)
        {
            return;
        }

        ImportFile file = read.File;
        (ImportIdChoice choice, ScenarioIdConflict? conflict) = await ChooseImportIdAsync(artcc, file, read.Conflict, remaining, run)
            .ConfigureAwait(false);
        if (run.MergedId is not null)
        {
            return;
        }

        if (ReplacedCopyId(file, conflict, choice) is { } fileId)
        {
            if (await StoredCopyIdAsync(artcc, file, fileId, run).ConfigureAwait(false) is { } id)
            {
                await ReplacingAsync(artcc, id, () => ImportOverCopyAsync(artcc, file, id, choice, run)).ConfigureAwait(false);
            }

            return;
        }

        await ImportChosenAsync(artcc, file, choice, run).ConfigureAwait(false);
    }

    // The picked file read and what holds its id; null (a notice says why) when it cannot be read or checked.
    private async Task<(ImportFile File, ScenarioIdConflict? Conflict)?> ReadAndCheckAsync(string artcc, string path, ImportRun run)
    {
        (bool read, ImportFile? file) = await TryStoreAsync(run.Notices, Path.GetFileName(path), "read", () => ReadImportFile(path))
            .ConfigureAwait(false);
        if (read && (file is null))
        {
            await OnUiAsync(() => AddNotice(run.Notices, NotAScenarioZipNotice(Path.GetFileName(path)))).ConfigureAwait(false);
        }

        if (!read || (file is null))
        {
            return null;
        }

        LocalScenarioStore store = _services.Store;
        (bool checkedId, ScenarioIdConflict? conflict) = await TryStoreAsync(
                run.Notices,
                file.Label,
                "check the id of",
                () => ConflictOf(store, artcc, file)
            )
            .ConfigureAwait(false);
        return checkedId ? (file, conflict) : null;
    }

    // The working copy the file replaces: the file's id when it keeps an id a working copy holds; else null.
    private static string? ReplacedCopyId(ImportFile file, ScenarioIdConflict? conflict, ImportIdChoice choice) =>
        ((choice == ImportIdChoice.KeepId) && (conflict is ScenarioIdConflict.WorkingCopy or ScenarioIdConflict.Both)) ? file.Id : null;

    // The id of the working copy a Keep-id import replaces as the store holds it, matched ignoring case as the store's
    // import matches it, so the replace mark, the ReplaceGuard and WorkingCopyReplaced all name the stored casing; null (a
    // notice says why) when the id cannot be read.
    private async Task<string?> StoredCopyIdAsync(string artcc, ImportFile file, string fileId, ImportRun run)
    {
        LocalScenarioStore store = _services.Store;
        (bool found, string? id) = await TryStoreAsync(run.Notices, file.Label, "read the id of", () => StoredIdOf(store, artcc, fileId))
            .ConfigureAwait(false);
        return found ? id : null;
    }

    // Keeping the id of a file whose working copy exists replaces that copy, inside ReplacingAsync's mark: the ReplaceGuard
    // is asked first (the editor asks when it has the copy open with unsaved edits); no skips this file only.
    private async Task ImportOverCopyAsync(string artcc, ImportFile file, string id, ImportIdChoice choice, ImportRun run)
    {
        if (await PromptAsync(run.Notices, file.Label, () => ReplaceGuard(artcc, id), false).ConfigureAwait(false))
        {
            await ImportChosenAsync(artcc, file, choice, run).ConfigureAwait(false);
        }
    }

    // Imports the file as chosen on the pool; its notices, and WorkingCopyReplaced when it overwrote a working copy, are
    // posted to the UI thread.
    private async Task ImportChosenAsync(string artcc, ImportFile file, ImportIdChoice choice, ImportRun run)
    {
        LocalScenarioStore store = _services.Store;
        (_, ImportResult? result) = await TryStoreAsync(
                run.Notices,
                file.Label,
                "import",
                () => store.ImportScenario(artcc, file.Text, choice, NextId, file.SidecarText)
            )
            .ConfigureAwait(false);
        if (result is not null)
        {
            run.LastId = result.Id ?? run.LastId;
            run.ImportedId = (result.Outcome == ImportOutcome.Imported) ? result.Id : null;
            await OnUiAsync(() => NoteImport(run.Notices, artcc, file, result)).ConfigureAwait(false);
            if (result.SidecarKept)
            {
                await NoteKeptSidecarAsync(run.Notices, artcc, file, result.Id!).ConfigureAwait(false);
            }
        }
    }

    // A JSON file as text, or a scenario zip's scenario and sidecar; null for a zip that is not a scenario zip. A sidecar
    // that does not parse is dropped, and the file says so.
    private static ImportFile? ReadImportFile(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (!RecordingCompression.IsZipArchive(bytes))
        {
            string text = DecodeText(bytes);
            (string? id, string? name) = PeekIdAndName(text);
            return new ImportFile(path, text, id, name, null);
        }

        string fileName = Path.GetFileName(path);
        if (ReadScenarioZip(fileName, bytes) is not { } zip)
        {
            return null;
        }

        (string? zipId, string? zipName) = PeekIdAndName(zip.Json);
        bool sidecarReads = (zip.Sidecar is { } sidecar) && SidecarReads(fileName, sidecar);
        return new ImportFile(path, zip.Json, zipId, zipName, sidecarReads ? zip.Sidecar : null)
        {
            SidecarDropped = (zip.Sidecar is not null) && !sidecarReads,
        };
    }

    // Whether a scenario zip's sidecar parses; when it does not, the loader's warnings are logged.
    private static bool SidecarReads(string fileName, string sidecar)
    {
        var warnings = new List<string>();
        if (ScenarioSidecarLoader.ReadText(fileName, sidecar, warnings) is not null)
        {
            return true;
        }

        if (Log.IsEnabled(LogLevel.Warning))
        {
            Log.ImportTheSidecarInDoesNot(fileName, string.Join("; ", warnings));
        }

        return false;
    }

    // The text as File.ReadAllText reads it: UTF-8 unless a byte order mark names another encoding, the mark dropped.
    private static string DecodeText(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // A scenario zip's texts, read into memory by name and never extracted; null when the zip is damaged, is not a
    // scenario zip's shape, or has an entry over the ceiling.
    private static (string Json, string? Sidecar)? ReadScenarioZip(string fileName, byte[] bytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            if (ScenarioZipEntries(zip.Entries) is not { } entries)
            {
                return null;
            }

            var reader = new BoundedZipReader(fileName);
            string json = ReadZipEntryText(reader, entries.Scenario);
            return (json, (entries.Sidecar is { } sidecar) ? ReadZipEntryText(reader, sidecar) : null);
        }
        catch (InvalidDataException ex)
        {
            Log.ImportIsNotAReadableScenario(ex, fileName);

            return null;
        }
    }

    // The scenario entry and the sidecar entry, or null when the zip is not a scenario zip: exactly one root entry named
    // "{base}.json" (not ".sidecar.json") and at most one other, named "{base}.sidecar.json", matched exactly (letter case
    // included) as the exporter writes them; no entry name holds a folder.
    private static (ZipArchiveEntry Scenario, ZipArchiveEntry? Sidecar)? ScenarioZipEntries(ReadOnlyCollection<ZipArchiveEntry> entries)
    {
        if (
            (entries.Count > 2)
            || entries.Any(e => (e.FullName.Contains('/', StringComparison.Ordinal)) || (e.FullName.Contains('\\', StringComparison.Ordinal)))
        )
        {
            return null;
        }

        ZipArchiveEntry[] scenarios = [.. entries.Where(e => IsScenarioEntryName(e.FullName))];
        if (scenarios.Length != 1)
        {
            return null;
        }

        ZipArchiveEntry scenario = scenarios[0];
        ZipArchiveEntry? other = entries.FirstOrDefault(e => !ReferenceEquals(e, scenario));
        string sidecarName = scenario.FullName[..^".json".Length] + LocalScenarioStore.ScenarioSidecarSuffix;
        return ((other is null) || string.Equals(other.FullName, sidecarName, StringComparison.Ordinal)) ? (scenario, other) : null;
    }

    private static bool IsScenarioEntryName(string name) =>
        name.EndsWith(".json", StringComparison.Ordinal) && !name.EndsWith(LocalScenarioStore.ScenarioSidecarSuffix, StringComparison.Ordinal);

    // One entry's text, refused past the scenario zip's ceiling: by its header first, then by what it unpacked to.
    private static string ReadZipEntryText(BoundedZipReader reader, ZipArchiveEntry entry)
    {
        if (entry.Length > MaxScenarioZipEntryBytes)
        {
            throw EntryTooLarge(entry);
        }

        byte[] content = reader.Read(entry);
        return (content.Length > MaxScenarioZipEntryBytes) ? throw EntryTooLarge(entry) : DecodeText(content);
    }

    private static InvalidDataException EntryTooLarge(ZipArchiveEntry entry) =>
        new($"{entry.FullName} in the zip is too large to be a scenario (over {MaxScenarioZipEntryBytes / (1024 * 1024)} MB).");

    private static string NotAScenarioZipNotice(string fileName) =>
        $"{fileName} is not a scenario zip: it must hold {{id}}.json and, optionally, {{id}}.sidecar.json.";

    // What holds the file's id; null when the file has no id that can name a file, so it takes a new one.
    private static ScenarioIdConflict? ConflictOf(LocalScenarioStore store, string artcc, ImportFile file) =>
        ((file.Id is not null) && LocalScenarioStore.IsValidId(file.Id)) ? store.FindIdConflict(artcc, file.Id) : null;

    // The file's id and name when it is a JSON object holding them as text; the store judges the rest. Text JsonObject
    // refuses to fill (a repeated root key) has neither, so the store refuses it with the reason it gives.
    private static (string? Id, string? Name) PeekIdAndName(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject scenario ? (TextField(scenario, "id"), TextField(scenario, "name")) : (null, null);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return (null, null);
        }
    }

    private static string? TextField(JsonObject scenario, string key) =>
        ((scenario[key] is { } node) && (node.GetValueKind() == JsonValueKind.String)) ? node.GetValue<string>() : null;

    // A free id is kept; an id that cannot name a file gets a new one; a clash is asked, or answered by an applied answer
    // of the same clash kind.
    private async Task<(ImportIdChoice Choice, ScenarioIdConflict? Conflict)> ChooseImportIdAsync(
        string artcc,
        ImportFile file,
        ScenarioIdConflict? conflict,
        int remaining,
        ImportRun run
    )
    {
        if (conflict is not { } kind)
        {
            return (ImportIdChoice.NewId, conflict);
        }

        if (kind == ScenarioIdConflict.None)
        {
            return (ImportIdChoice.KeepId, conflict);
        }

        if (run.Applied.TryGetValue(kind, out ImportIdChoice applied))
        {
            return (applied, kind);
        }

        return await AskImportConflictAsync(artcc, file, kind, remaining, run).ConfigureAwait(false);
    }

    // Asks the clash. A Compare answer opens the merge window: an applied merge is the file done (run.MergedId, answered as
    // Skip, so nothing more is imported); a Compare that wrote nothing (cancelled or failed) asks the clash again.
    private async Task<(ImportIdChoice Choice, ScenarioIdConflict? Conflict)> AskImportConflictAsync(
        string artcc,
        ImportFile file,
        ScenarioIdConflict kind,
        int remaining,
        ImportRun run
    )
    {
        while (true)
        {
            var question = new ImportConflictQuestion(Path.GetFileName(file.Path), file.Id!, file.Name ?? file.Id!, kind, remaining);
            var skip = new ImportConflictAnswer(ImportIdChoice.Skip, ApplyToRemaining: false, Compare: false);
            ImportConflictAnswer answer = await PromptAsync(run.Notices, file.Label, () => _services.Prompts.AskImportConflictAsync(question), skip)
                .ConfigureAwait(false);
            if (!answer.Compare)
            {
                if (answer.ApplyToRemaining)
                {
                    run.Applied[kind] = answer.Choice;
                }

                return (answer.Choice, kind);
            }

            if (await CompareImportAsync(artcc, file, kind, run).ConfigureAwait(false) is not { } after)
            {
                return (ImportIdChoice.Skip, kind);
            }

            kind = after;
        }
    }

    // Compare…: the merge window over the scenario holding the id (its working copy, after the MergeGuard settles an open
    // copy's unsaved edits; else the server version) and the file, two-way, under the id as stored; its notices are the
    // import's. Returns null once a merge was applied (over a server-only id it made the working copy), noting the id as
    // merged; else what holds the id, unchanged.
    private async Task<ScenarioIdConflict?> CompareImportAsync(string artcc, ImportFile file, ScenarioIdConflict kind, ImportRun run)
    {
        bool hasCopy = kind is ScenarioIdConflict.WorkingCopy or ScenarioIdConflict.Both;
        if (await CompareIdAsync(artcc, file, hasCopy, run.Notices).ConfigureAwait(false) is not { } id)
        {
            return kind;
        }

        LocalScenarioStore store = _services.Store;
        (bool read, string? mine) = await TryStoreAsync(
                run.Notices,
                file.Label,
                "read the scenario to compare with",
                () => hasCopy ? store.ReadWorkingCopyText(artcc, id) : store.ReadMirrorText(artcc, id)
            )
            .ConfigureAwait(false);
        if (!read || (mine is null))
        {
            return kind;
        }

        var target = new ImportMergeTarget(artcc, file, id, hasCopy, run.Notices);
        ScenarioMergeRequest request = ImportCompareRequest(target, new ScenarioMergeTexts(null, mine, file.Text));
        if (await PromptAsync(run.Notices, file.Label, () => _services.Prompts.ShowMergeAsync(request), null).ConfigureAwait(false) is null)
        {
            return kind;
        }

        run.LastId = id;
        run.MergedId = id;
        return null;
    }

    // The id as the store holds it, matched ignoring case as the clash was (a working copy's first, else a mirror's), once
    // the MergeGuard lets a working copy be read; null when the id cannot be read or the guard says no.
    private async Task<string?> CompareIdAsync(string artcc, ImportFile file, bool hasCopy, NoticeRun notices)
    {
        LocalScenarioStore store = _services.Store;
        (bool found, string? id) = await TryStoreAsync(notices, file.Label, "read the id of", () => StoredIdOf(store, artcc, file.Id!))
            .ConfigureAwait(false);
        if (!found || (id is null))
        {
            return null;
        }

        return (!hasCopy || await PromptAsync(notices, file.Label, () => MergeGuard(artcc, id), false).ConfigureAwait(false)) ? id : null;
    }

    private static string StoredIdOf(LocalScenarioStore store, string artcc, string id)
    {
        ArtccStoreListing listing = store.Load(artcc);
        return SameId(listing.WorkingCopies.Select(c => c.Id), id) ?? SameId(listing.Mirrors.Select(m => m.Mirror.Id), id) ?? id;
    }

    // The id equal to id, else the first equal ignoring case, else null.
    private static string? SameId(IEnumerable<string> ids, string id)
    {
        List<string> matches = [.. ids.Where(i => string.Equals(i, id, StringComparison.OrdinalIgnoreCase))];
        return matches.Contains(id, StringComparer.Ordinal) ? id : matches.FirstOrDefault();
    }

    // The merge window's request; a file that brings YAAT-only settings (a scenario zip's sidecar) gets the note that they
    // are not merged.
    private ScenarioMergeRequest ImportCompareRequest(ImportMergeTarget target, ScenarioMergeTexts texts)
    {
        var captions = new ScenarioMergeCaptions(
            $"Compare import: {target.File.Label}",
            target.HasCopy ? "working copy" : "server version",
            "imported file",
            "none",
            ImportCompareTwoWayNote
        );

        // Mine's stamp as the window reads it; null when mine is the server version (the no-copy path checks through ImportScenarioIfNoCopy).
        string? mineStamp = target.HasCopy ? ScenarioFileStamp.Of(texts.Mine) : null;
        return new ScenarioMergeRequest(
            target.Artcc,
            target.Id,
            _services.Store.GetScenarioSidecarPath(target.Artcc, target.Id),
            texts,
            captions,
            merged => WriteImportMergeAsync(target, merged, mineStamp)
        )
        {
            YaatOnlyNote = (target.File.SidecarText is null) ? null : ImportYaatOnlyNote,
        };
    }

    // Apply: onto the working copy, which an open editor then reloads; or, over a server-only id, as that server
    // scenario's working copy (as Keep id makes one, with its other-ARTCC notice). A merge whose id is not the stored one,
    // or a refused write, throws to the merge window, which shows it; nothing is written. Mine changed on disk since the
    // window read it (a working copy with another stamp, or one written where there was none) is the typed refusal the
    // window shows. Its notices are the import's.
    private async Task WriteImportMergeAsync(ImportMergeTarget target, string merged, string? mineStamp)
    {
        (string artcc, ImportFile file, string id, _, NoticeRun notices) = target;
        if (!string.Equals(PeekIdAndName(merged).Id, id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Not written: the merged scenario's id is not {id}");
        }

        if (mineStamp is not { } expected)
        {
            await ImportMergeWithoutCopyAsync(target, merged).ConfigureAwait(false);
            return;
        }

        LocalScenarioStore store = _services.Store;
        string text = ScenarioNullNormalizer.Repair(WithStoredId(merged, id), out int nullsFixed);
        await ReplacingAsync(
                artcc,
                id,
                async () =>
                {
                    WorkingCopySaveResult saved = await Task.Run(() => store.TrySaveWorkingCopy(artcc, id, text, expected, forceBackup: false))
                        .ConfigureAwait(false);
                    RefuseChangedMine(saved);
                    await OnUiAsync(() => NoteRepairedMerge(notices, file, nullsFixed)).ConfigureAwait(false);
                    await OnUiAsync(() => WorkingCopyReplaced?.Invoke(this, new ScenarioWorkingCopyReplacedEventArgs(artcc, id)))
                        .ConfigureAwait(false);
                }
            )
            .ConfigureAwait(false);
    }

    // Apply over a server-only id: the merge as that server scenario's working copy (as Keep id makes one, with its
    // other-ARTCC notice), refused as mine changed on disk when a working copy was written at the id meanwhile.
    private async Task ImportMergeWithoutCopyAsync(ImportMergeTarget target, string merged)
    {
        (string artcc, ImportFile file, _, _, NoticeRun notices) = target;
        LocalScenarioStore store = _services.Store;
        ImportResult result = await Task.Run(() => store.ImportScenarioIfNoCopy(artcc, merged)).ConfigureAwait(false);
        if (result.ChangedOnDisk)
        {
            throw new ScenarioMineChangedException(ScenarioMergeViewModel.MineChangedOnDiskError);
        }

        if (result.Outcome != ImportOutcome.Imported)
        {
            throw new InvalidOperationException($"Not written: {result.Reason}");
        }

        await OnUiAsync(() =>
            {
                if (result.ArtccMismatch)
                {
                    AddNotice(notices, OtherArtccNotice(file.Label, ImportedIntoText, artcc));
                }

                NoteRepairedMerge(notices, file, result.NullsFixed);
            })
            .ConfigureAwait(false);
    }

    // An import's, merge's or delete's write over (or removal of) a working copy, between ReplaceStarting and
    // ReplaceEnded (also when the write throws or never runs), so every start has its one end. A merge refused because
    // mine changed on disk raises MergeRefused first.
    private async Task ReplacingAsync(string artcc, string id, Func<Task> write)
    {
        await OnUiThenAsync(() => ReplaceStarting(artcc, id)).ConfigureAwait(false);
        try
        {
            await write().ConfigureAwait(false);
        }
        catch (ScenarioMineChangedException)
        {
            await OnUiAsync(() => MergeRefused?.Invoke(this, new ScenarioWorkingCopyReplacedEventArgs(artcc, id))).ConfigureAwait(false);
            throw;
        }
        finally
        {
            await OnUiAsync(() => ReplaceEnded(artcc, id)).ConfigureAwait(false);
        }
    }

    // Starts the asynchronous UI work on the UI thread and finishes once it has.
    private async Task OnUiThenAsync(Func<Task> start)
    {
        Task started = Task.CompletedTask;
        await OnUiAsync(() => started = start()).ConfigureAwait(false);
        await started.ConfigureAwait(false);
    }

    // The notice an applied merge posts when it repaired empty numbers an older YAATEdit file left null; nothing otherwise.
    private void NoteRepairedMerge(NoticeRun notices, ImportFile file, int nullsFixed)
    {
        if (nullsFixed > 0)
        {
            AddNotice(notices, WithFixedCount($"{file.Label}: merged", nullsFixed));
        }
    }

    // The merged text as it is when its id is the stored one, else with the stored id written in (as Keep id does), so a
    // copy never holds its id in another letter case, and a merge that took another scenario's id (Compare with…) is
    // written back under the stored one. The text is a scenario object.
    private static string WithStoredId(string merged, string id)
    {
        if (string.Equals(PeekIdAndName(merged).Id, id, StringComparison.Ordinal))
        {
            return merged;
        }

        JsonObject scenario = JsonNode.Parse(merged)!.AsObject();
        scenario["id"] = id;
        return scenario.ToJsonString(ScenarioNullNormalizer.TextOptions);
    }

    private void NoteImport(NoticeRun notices, string artcc, ImportFile file, ImportResult result)
    {
        if ((result.Outcome == ImportOutcome.Imported) && result.Overwrote && (result.Id is { } id))
        {
            WorkingCopyReplaced?.Invoke(this, new ScenarioWorkingCopyReplacedEventArgs(artcc, id));
        }

        if (result.Outcome == ImportOutcome.Rejected)
        {
            AddNotice(notices, $"{file.Label}: not imported: {result.Reason}");
            return;
        }

        if (result.Outcome != ImportOutcome.Imported)
        {
            return;
        }

        if (result.ArtccMismatch)
        {
            AddNotice(notices, WithFixedCount(OtherArtccNotice(file.Label, ImportedIntoText, artcc), result.NullsFixed));
        }
        else if (result.NullsFixed > 0)
        {
            AddNotice(notices, WithFixedCount($"{file.Label}: imported", result.NullsFixed));
        }

        if (file.SidecarDropped)
        {
            AddNotice(notices, $"The sidecar in {Path.GetFileName(file.Path)} could not be read; the scenario was imported without it.");
        }
    }

    // The notice that a new copy's id already had a sidecar. The store renames a new copy, so the name is read back from it.
    private async Task NoteKeptSidecarAsync(NoticeRun notices, string artcc, ImportFile file, string id)
    {
        LocalScenarioStore store = _services.Store;
        Func<string?> read = () => PeekIdAndName(store.ReadWorkingCopyText(artcc, id)).Name;
        (_, string? name) = await TryStoreAsync(notices, file.Label, "read the copy of", read).ConfigureAwait(false);
        await OnUiAsync(() => AddNotice(notices, SidecarKeptText(file.Label, name ?? id))).ConfigureAwait(false);
    }

    // The notice with how many empty numbers the import fixed, as a clause after a semicolon; the notice alone when the
    // import fixed none.
    private static string WithFixedCount(string notice, int nullsFixed) => (nullsFixed > 0) ? $"{notice}; {FixedCountClause(nullsFixed)}" : notice;

    private static string FixedCountClause(int nullsFixed) =>
        $"fixed {nullsFixed} empty {((nullsFixed == 1) ? "number" : "numbers")} YAAT could not read.";

    // What was done in the shown ARTCC with a file written for another one: an import, or a comparison that wrote nothing.
    internal const string ImportedIntoText = "imported into";
    internal const string ComparedInText = "compared in";

    // The notice for a file whose artccId names another ARTCC than the shown one; the verb is one of the two above.
    private static string OtherArtccNotice(string name, string verb, string artcc) => $"{name}: written for another ARTCC; {verb} {artcc}";

    // One picked file: its path, its scenario text, the id and name that text holds when it is a scenario object, and the
    // scenario sidecar a scenario zip brought (null for a plain JSON file, or when it did not parse: then SidecarDropped).
    private sealed record ImportFile(string Path, string Text, string? Id, string? Name, string? SidecarText)
    {
        public string Label => Name ?? System.IO.Path.GetFileName(Path);

        public bool SidecarDropped { get; init; }
    }

    // The state one import carries from file to file.
    private sealed class ImportRun(NoticeRun notices)
    {
        public Dictionary<ScenarioIdConflict, ImportIdChoice> Applied { get; } = [];

        // The import's command run, which the notices of its files count toward.
        public NoticeRun Notices { get; } = notices;

        // The last id imported or merged into, which the reload selects.
        public string? LastId { get; set; }

        // The id the file being imported was imported under; null when it was not (a skip, a failure, or only a merge).
        public string? ImportedId { get; set; }

        // The id the file being imported was merged into by Compare…; null when no merge was applied.
        public string? MergedId { get; set; }
    }

    // Where an import's Compare… writes its merge: the ARTCC, the file, the stored id, whether a working copy holds it, and
    // the import's notices.
    private sealed record ImportMergeTarget(string Artcc, ImportFile File, string Id, bool HasCopy, NoticeRun Notices);
}

internal static partial class ScenarioBrowserViewModelImportLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Import: the sidecar in {File} does not read: {Warnings}")]
    internal static partial void ImportTheSidecarInDoesNot(this ILogger logger, string file, string warnings);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import: {File} is not a readable scenario zip")]
    internal static partial void ImportIsNotAReadableScenario(this ILogger logger, Exception ex, string file);
}
