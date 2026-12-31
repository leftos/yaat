using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using MsBox.Avalonia.Models;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Scenario Editor window's answers to the browser's questions, each shown over the window:
/// <list type="bullet">
/// <item>a Delete/Cancel box before a delete, and a Replace/Cancel box before Test in Room replaces the running scenario;</item>
/// <item>the file pickers for Import, Import notes, Compare, Save copy and the exports;</item>
/// <item>an OK box with what Import notes imported and the issues it found;</item>
/// <item>the import id-conflict dialog, the Compare picker and the merge window;</item>
/// <item>a Save/Discard changes/Cancel box before unsaved edits are left, exported or merged;</item>
/// <item>an Overwrite/Reload from disk/Cancel box before a save writes over a file changed on disk;</item>
/// <item>a Replace/Cancel box before an import replaces the copy open with unsaved edits;</item>
/// <item>before the window closes or the ARTCC switches, an unexported-changes box, or one combined box when the open copy
/// also has unsaved edits.</item>
/// </list>
/// </summary>
/// <param name="owner">The window the boxes and dialogs show over.</param>
/// <param name="picker">The window's file picker.</param>
/// <param name="preferences">Keeps the Compare picker's position and size.</param>
internal sealed class ScenarioBrowserPrompts(Window owner, IFilePickerService picker, UserPreferences preferences) : IScenarioBrowserPrompts
{
    private const string RemoveButton = "Remove";
    private const string DeleteButton = "Delete";
    private const string ReplaceButton = "Replace";
    private const string OverwriteButton = "Overwrite";
    private const string ReloadOnDiskButton = "Reload from disk";
    private const string CancelButton = "Cancel";
    private const string SaveButton = "Save";
    internal const string DiscardButton = "Discard changes";
    private const string ChangedOnDiskTitle = "Changed on disk";
    private const string ChangedOnDiskAdvice =
        "Overwrite replaces the change on disk with your edits. Reload from disk drops your edits and opens the files as they are now.";
    private const string ChangedOnDiskAdviceAfterAPartialSave =
        "Overwrite replaces the change on disk with your edits. Reload from disk drops your edits to the scenario file, "
        + "keeps what was already saved to the sidecar, and opens the files as they are now.";
    private const string SidecarSavedSentence = " Your YAAT-only settings were already saved to the sidecar.";
    private const string ExportAllButton = "Export all";
    private const string SaveAndExportAllButton = "Save and export all";
    internal const string LostLinkSentence = " The link to its server version is lost.";
    private const string UnexportedMessage = "These scenarios have changes you have not exported:";

    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioBrowserPrompts>();

    private static readonly IReadOnlyList<FilePickerFilter> JsonFilter = [new FilePickerFilter("Scenario JSON", ["*.json"])];

    private static readonly IReadOnlyList<FilePickerFilter> ImportFilter = [new FilePickerFilter("Scenario files", ["*.json", "*.zip"])];

    private static readonly IReadOnlyList<FilePickerFilter> ZipFilter = [new FilePickerFilter("Scenario zip", ["*.zip"])];

    private static readonly IReadOnlyList<FilePickerFilter> NotesSheetFilter = [new FilePickerFilter("Notes sheet", ["*.csv", "*.tsv", "*.txt"])];

    /// <summary>
    /// Gets or sets what the merge window's MERGED AIRCRAFT editor and pickers work through: the browser's services, the
    /// ground layouts and the navdata load. The Scenario Editor window sets it once the browser's services are built.
    /// </summary>
    internal ScenarioMergedAircraftServices? MergeServices { get; set; }

    /// <inheritdoc/>
    public async Task<bool> ConfirmDeleteAsync(ScenarioBrowserRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return await ShowChoicesAsync("Delete working copy", DeleteQuestion(row), [DeleteButton]) == DeleteButton;
    }

    /// <inheritdoc/>
    public async Task<bool> ConfirmRemoveAircraftAsync(int count)
    {
        string message = $"Remove {count} aircraft from this scenario? Undo brings them back.";
        return await ShowChoicesAsync("Remove aircraft", message, [RemoveButton]) == RemoveButton;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> PickImportFilesAsync() => picker.OpenFilesAsync(new OpenFileOptions("Import scenarios", ImportFilter));

    /// <inheritdoc/>
    public Task<string?> PickNotesSheetAsync() => picker.OpenFileAsync(new OpenFileOptions("Import notes", NotesSheetFilter));

    /// <inheritdoc/>
    public Task ShowNotesImportReportAsync(string report) => MessageBoxPresenter.ShowStandardAsync(owner, "Import notes", report, ButtonEnum.Ok);

    /// <inheritdoc/>
    public Task<string?> PickCompareFileAsync() => picker.OpenFileAsync(new OpenFileOptions("Compare with a scenario file", JsonFilter));

    /// <inheritdoc/>
    public Task<string?> PickSavePathAsync(string suggestedFileName) =>
        picker.SaveFileAsync(new SaveFileOptions("Save a copy", suggestedFileName, JsonFilter, DefaultExtension: "json"));

    /// <inheritdoc/>
    public Task<string?> PickExportPathAsync(string suggestedFileName) =>
        picker.SaveFileAsync(new SaveFileOptions("Export JSON", suggestedFileName, JsonFilter, DefaultExtension: "json"));

    /// <inheritdoc/>
    public Task<string?> PickExportZipPathAsync(string suggestedFileName) =>
        picker.SaveFileAsync(new SaveFileOptions("Export JSON", suggestedFileName, ZipFilter, DefaultExtension: "zip"));

    /// <inheritdoc/>
    public Task<string?> PickExportFolderAsync() => picker.OpenFolderAsync(new OpenFolderOptions("Export all unexported scenarios"));

    /// <inheritdoc/>
    public Task<ImportConflictAnswer> AskImportConflictAsync(ImportConflictQuestion question) => new ImportConflictDialog(question).ShowAsync(owner);

    /// <inheritdoc/>
    public async Task<UnsavedChangesChoice> AskUnsavedChangesAsync(string scenarioName, UnsavedChangesContext context) =>
        UnsavedChoiceOf(await MessageBoxPresenter.ShowCustomAsync(owner, UnsavedChangesParams(scenarioName, context)));

    /// <inheritdoc/>
    public async Task<ChangedOnDiskChoice> AskChangedOnDiskAsync(string scenarioName, ChangedOnDiskFiles files)
    {
        string answer = await MessageBoxPresenter.ShowCustomAsync(owner, ChangedOnDiskParams(scenarioName, files));
        if (answer == OverwriteButton)
        {
            return ChangedOnDiskChoice.Overwrite;
        }

        return (answer == ReloadOnDiskButton) ? ChangedOnDiskChoice.Reload : ChangedOnDiskChoice.Cancel;
    }

    /// <inheritdoc/>
    public async Task<bool> ConfirmReplaceOpenCopyAsync(string scenarioName)
    {
        var parameters = new MessageBoxCustomParams
        {
            ContentTitle = "Replace working copy",
            ContentMessage = $"Replace \"{scenarioName}\"? Your unsaved changes will be lost.",
            ButtonDefinitions = [new ButtonDefinition { Name = ReplaceButton }, new ButtonDefinition { Name = CancelButton, IsCancel = true }],
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        return await MessageBoxPresenter.ShowCustomAsync(owner, parameters) == ReplaceButton;
    }

    /// <inheritdoc/>
    public async Task<bool> ConfirmReplaceRunningScenarioAsync(string scenarioName)
    {
        string message = $"Replace the running scenario? \"{scenarioName}\" loads in its place.";
        return await ShowChoicesAsync("Test in Room", message, [ReplaceButton]) == ReplaceButton;
    }

    /// <inheritdoc/>
    public async Task<UnexportedChangesChoice> AskUnexportedChangesAsync(IReadOnlyList<string> names, UnexportedChangesContext context)
    {
        ArgumentNullException.ThrowIfNull(names);
        string leave = (context == UnexportedChangesContext.SwitchArtcc) ? "Switch without exporting" : "Close without exporting";
        string answer = await ShowChoicesAsync("Unexported changes", UnexportedBody(names), [ExportAllButton, leave]);
        if (answer == ExportAllButton)
        {
            return UnexportedChangesChoice.ExportAll;
        }

        return (answer == leave) ? UnexportedChangesChoice.Leave : UnexportedChangesChoice.Cancel;
    }

    /// <inheritdoc/>
    public async Task<UnsavedAndUnexportedChoice> AskUnsavedAndUnexportedAsync(
        string openName,
        IReadOnlyList<string> names,
        UnexportedChangesContext context
    )
    {
        ArgumentNullException.ThrowIfNull(names);
        bool switching = context == UnexportedChangesContext.SwitchArtcc;
        string saveAndLeave = switching ? "Save and switch without exporting" : "Save and close without exporting";
        string discardAndLeave = switching ? "Discard and switch" : "Discard and close";
        string body = $"{openName} has unsaved changes.\n\n{UnexportedBody(names)}";
        string answer = await ShowChoicesAsync("Unsaved and unexported changes", body, [SaveAndExportAllButton, saveAndLeave, discardAndLeave]);
        if (answer == SaveAndExportAllButton)
        {
            return UnsavedAndUnexportedChoice.SaveAndExportAll;
        }

        if (answer == saveAndLeave)
        {
            return UnsavedAndUnexportedChoice.SaveAndLeave;
        }

        return (answer == discardAndLeave) ? UnsavedAndUnexportedChoice.DiscardAndLeave : UnsavedAndUnexportedChoice.Cancel;
    }

    /// <inheritdoc/>
    public async Task<ScenarioMergeResult?> ShowMergeAsync(ScenarioMergeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ScenarioMergedAircraftServices services =
            MergeServices ?? throw new InvalidOperationException("The merge window cannot open: the Scenario Editor gave it no services.");
        // The checks read the window's pickers at Apply, long after it is built, so the variable is declared before it is set.
        ScenarioMergeWindow window = null!;
        window = new ScenarioMergeWindow(
            request,
            preferences,
            merged =>
            {
                // The pickers are read here, on the UI thread, so the check task touches nothing of the window.
                IReadOnlySet<string>? positionIds = window.ViewModel.Pickers.CheckedPositionIds;
                return Task.Run(() => CheckAtApply(request, merged, positionIds));
            }
        )
        {
            AircraftServices = services,
        };
        using var loading = new CancellationTokenSource();
        Task pickers = window.ViewModel.LoadPickersAsync(services.Browser, loading.Token);
        try
        {
            return await window.ShowAsync(owner).ConfigureAwait(true);
        }
        finally
        {
            await loading.CancelAsync().ConfigureAwait(true);
            await AwaitPickersAsync(pickers).ConfigureAwait(true);
        }
    }

    /// <inheritdoc/>
    public Task<ScenarioComparePick?> PickCompareAsync(ScenarioComparePickerViewModel picker) =>
        new ScenarioComparePickerWindow(picker, preferences).ShowAsync(owner);

    // The checks at Apply, run off the UI thread: the Scenario Editor's checks over the merged text with the scenario sidecar
    // merged in, with the position ids by the editor's rule once the pickers have loaded (none before, which skips the
    // position checks). No ground layouts: the TAXI-route checks run in the editor's live checks once the copy reloads, not at
    // Apply, so their not-checked findings are dropped here.
    private static IReadOnlyList<ScenarioEditIssue> CheckAtApply(ScenarioMergeRequest request, string merged, IReadOnlySet<string>? positionIds)
    {
        // The merge window loads no ARTCC config, so its Apply check reports strip steps as not checked.
        var inputs = new ScenarioEditInputs(() => NavigationDatabase.InstanceOrNull is not null, positionIds, null, null, null, null);
        return [.. ScenarioMergeViewModel.CheckMerged(request, merged, inputs).Where(i => i.Severity != ScenarioEditIssueSeverity.NotChecked)];
    }

    // The pickers' load once the window has closed and its token is cancelled; a failure is logged, never left unobserved.
    private static async Task AwaitPickersAsync(Task pickers)
    {
        try
        {
            await pickers.ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.MergeWindowLoadingThePickersFailed(ex);
        }
    }

    private static string UnexportedBody(IReadOnlyList<string> names) => UnexportedMessage + "\n\n" + string.Join("\n", names);

    // The unsaved-changes question for what is about to happen to the scenario.
    internal static string UnsavedQuestion(string scenarioName, UnsavedChangesContext context) =>
        context switch
        {
            UnsavedChangesContext.Export => ExportQuestion(scenarioName),
            UnsavedChangesContext.TestInRoom => TestInRoomQuestion(scenarioName),
            UnsavedChangesContext.Merge => MergeQuestion(scenarioName),
            UnsavedChangesContext.OverwriteImport => OverwriteImportQuestion(scenarioName),
            _ => CloseQuestion(scenarioName),
        };

    internal static string ExportQuestion(string scenarioName) =>
        $"Save your changes to \"{scenarioName}\" before exporting it? Discard changes exports the last saved version.";

    internal static string TestInRoomQuestion(string scenarioName) =>
        $"Save your changes to \"{scenarioName}\" before testing it in the room? Discard changes tests the last saved version.";

    internal static string MergeQuestion(string scenarioName) =>
        $"Save your changes to \"{scenarioName}\" before merging? Discard changes merges the last saved version.";

    internal static string OverwriteImportQuestion(string scenarioName) =>
        $"\"{scenarioName}\" was replaced by an import since you opened it. Save your changes over it? "
        + "Discard changes opens the imported version.";

    internal static string CloseQuestion(string scenarioName) =>
        $"Save your changes to \"{scenarioName}\" before closing it? Discard changes keeps the last saved version.";

    // The unsaved-changes box: Save, Discard changes, then Cancel, the default and the Esc answer.
    internal static MessageBoxCustomParams UnsavedChangesParams(string scenarioName, UnsavedChangesContext context) =>
        ChoicesParams("Unsaved changes", UnsavedQuestion(scenarioName, context), [SaveButton, DiscardButton]);

    // The choice a button of the unsaved-changes box stands for; anything else, a closed box included, stops.
    internal static UnsavedChangesChoice UnsavedChoiceOf(string answer) =>
        answer switch
        {
            SaveButton => UnsavedChangesChoice.Save,
            DiscardButton => UnsavedChangesChoice.Discard,
            _ => UnsavedChangesChoice.Cancel,
        };

    // The delete question; the server link clause only for a copy that has one.
    internal static string DeleteQuestion(ScenarioBrowserRowViewModel row)
    {
        string question = $"Delete the working copy \"{row.Name}\"? Its text is kept as a backup unless backups are off in Settings.";
        return (row.OriginId is null) ? question : question + LostLinkSentence;
    }

    // The first line names the files that changed, a save that already wrote the sidecar saying so; the second what each
    // answer does.
    private static string ChangedOnDiskQuestion(string scenarioName, ChangedOnDiskFiles files)
    {
        bool sidecarSaved = (files & ChangedOnDiskFiles.SidecarSaved) != 0;
        string changed = (files & ~ChangedOnDiskFiles.SidecarSaved) switch
        {
            ChangedOnDiskFiles.ScenarioFile => $"The scenario file for \"{scenarioName}\" changed on disk since it was opened.",
            ChangedOnDiskFiles.Sidecar => $"The scenario sidecar for \"{scenarioName}\" changed on disk since it was opened.",
            _ => $"The scenario file and its sidecar for \"{scenarioName}\" changed on disk since they were opened.",
        };
        if (sidecarSaved)
        {
            changed += SidecarSavedSentence;
        }

        return changed + "\n\n" + (sidecarSaved ? ChangedOnDiskAdviceAfterAPartialSave : ChangedOnDiskAdvice);
    }

    // The changed-on-disk box's title, text and buttons: Overwrite, Reload from disk, then Cancel, the default and the Esc
    // answer.
    internal static MessageBoxCustomParams ChangedOnDiskParams(string scenarioName, ChangedOnDiskFiles files) =>
        ChoicesParams(ChangedOnDiskTitle, ChangedOnDiskQuestion(scenarioName, files), [OverwriteButton, ReloadOnDiskButton]);

    // A box with the given buttons in order and then Cancel, the default and the Esc answer; the pressed button's label.
    private Task<string> ShowChoicesAsync(string title, string message, IReadOnlyList<string> buttons) =>
        MessageBoxPresenter.ShowCustomAsync(owner, ChoicesParams(title, message, buttons));

    // The parameters of a box with the given buttons in order and then Cancel, the default and the Esc answer.
    private static MessageBoxCustomParams ChoicesParams(string title, string message, IReadOnlyList<string> buttons) =>
        new()
        {
            ContentTitle = title,
            ContentMessage = message,
            ButtonDefinitions =
            [
                .. buttons.Select(b => new ButtonDefinition { Name = b }),
                new ButtonDefinition
                {
                    Name = CancelButton,
                    IsDefault = true,
                    IsCancel = true,
                },
            ],
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
}

internal static partial class ScenarioBrowserPromptsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Merge window: loading the pickers failed after the window closed")]
    internal static partial void MergeWindowLoadingThePickersFailed(this ILogger logger, Exception ex);
}
