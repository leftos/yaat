using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// Export RPO sheet, from the Scenario Editor's Tools menu: the shown ARTCC's working copies in the store's order, each
/// with a tick box (all readable ones ticked), Select all and Select none, and Export, which writes one workbook of the
/// ticked copies' saved files merged with their scenario sidecars, one sheet each after the Summary sheet. A copy whose
/// file is not a scenario is listed disabled and never exported; the working copies' files are only read, and an export
/// is not recorded as one.
/// </summary>
public sealed partial class RpoSheetViewModel : ObservableObject
{
    /// <summary>The text shown instead of the list when the ARTCC has no working copies.</summary>
    public const string NoCopiesText = "No working copies";

    private static readonly ILogger Log = AppLog.CreateLogger<RpoSheetViewModel>();

    private readonly LocalScenarioStore _store;
    private readonly Func<string, string, Task<bool>> _guard;
    private readonly Func<string, Task<string?>> _pickPath;
    private readonly Func<IDisposable> _questionFlow;

    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    private bool _isExporting;

    /// <summary>Initializes a new instance of the <see cref="RpoSheetViewModel"/> class over an ARTCC's working copies.</summary>
    /// <param name="store">The store whose working copies are listed and read.</param>
    /// <param name="artccId">The ARTCC shown.</param>
    /// <param name="guard">
    /// Asked for each ticked copy (its ARTCC and id) before anything is written: true to export its saved file, false to stop
    /// the export; the editor's export guard, which asks about the open copy's unsaved edits.
    /// </param>
    /// <param name="pickPath">Asks where to write the workbook, offered the suggested file name; null when cancelled.</param>
    /// <param name="questionFlow">Starts the question flow the guard's question and the save prompt hold while they are open.</param>
    public RpoSheetViewModel(
        LocalScenarioStore store,
        string artccId,
        Func<string, string, Task<bool>> guard,
        Func<string, Task<string?>> pickPath,
        Func<IDisposable> questionFlow
    )
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentException.ThrowIfNullOrWhiteSpace(artccId);
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _pickPath = pickPath ?? throw new ArgumentNullException(nameof(pickPath));
        _questionFlow = questionFlow ?? throw new ArgumentNullException(nameof(questionFlow));
        ArtccId = artccId;
        Copies = [.. store.Load(artccId).WorkingCopies.Select(RowOf)];
        foreach (RpoSheetCopyViewModel copy in Copies)
        {
            copy.PropertyChanged += OnCopyChanged;
        }
    }

    /// <summary>Gets the ARTCC whose working copies are listed.</summary>
    public string ArtccId { get; }

    /// <summary>Gets the working copies, in the store's order.</summary>
    public IReadOnlyList<RpoSheetCopyViewModel> Copies { get; }

    /// <summary>Gets a value indicating whether the ARTCC has any working copy; without, <see cref="NoCopiesText"/> shows.</summary>
    public bool HasCopies => Copies.Count > 0;

    /// <summary>Gets the count line: "{ticked} of {readable} selected".</summary>
    public string SelectedCountText => $"{Chosen().Count} of {Copies.Count(c => c.IsReadable)} selected";

    /// <summary>Gets the file name the save prompt offers: "{ARTCC}-RPO-sheet.xlsx".</summary>
    public string SuggestedFileName => $"{ArtccId}-RPO-sheet.xlsx";

    /// <summary>Ticks every readable copy.</summary>
    [RelayCommand]
    private void SelectAll()
    {
        foreach (RpoSheetCopyViewModel copy in Copies.Where(c => c.IsReadable))
        {
            copy.IsSelected = true;
        }
    }

    /// <summary>Unticks every copy.</summary>
    [RelayCommand]
    private void SelectNone()
    {
        foreach (RpoSheetCopyViewModel copy in Copies)
        {
            copy.IsSelected = false;
        }
    }

    private bool CanExport() => (!IsExporting) && (Chosen().Count > 0);

    /// <summary>
    /// Asks the guard about each ticked copy, then where to write, then writes the workbook off the UI thread and says what
    /// was written or why nothing was. A guard that answers Cancel, or a cancelled save prompt, writes nothing.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        using IDisposable flow = _questionFlow();
        List<RpoSheetCopyViewModel> chosen = Chosen();
        IsExporting = true;
        try
        {
            if (!await GuardAllAsync(chosen))
            {
                StatusText = "Export cancelled";
                return;
            }

            if (await _pickPath(SuggestedFileName) is not { Length: > 0 } path)
            {
                return;
            }

            StatusText = "Writing…";
            StatusText = await WriteAsync(chosen, path);
        }
        finally
        {
            IsExporting = false;
        }
    }

    private async Task<bool> GuardAllAsync(List<RpoSheetCopyViewModel> chosen)
    {
        foreach (RpoSheetCopyViewModel copy in chosen)
        {
            if (!await _guard(ArtccId, copy.Id))
            {
                return false;
            }
        }

        return true;
    }

    // The lead of the status line for a workbook that could not be written; the failure's message follows.
    internal const string WriteFailedLead = "Could not write the RPO sheet: ";

    // The status line's part on what was written.
    internal static string WroteText(int written, string fileName) => $"Wrote {written} {((written == 1) ? "scenario" : "scenarios")} to {fileName}";

    // The status line's part on the ticked copies that were left out.
    internal static string NotReadText(IReadOnlyList<string> names) => $"could not read: {string.Join(", ", names)}";

    // The status line once the workbook is written, or why it was not; the read and write run off the UI thread.
    private async Task<string> WriteAsync(List<RpoSheetCopyViewModel> chosen, string path)
    {
        try
        {
            (int written, List<string> skipped) = await Task.Run(() => Write(chosen, path));
            if (written == 0)
            {
                return $"Nothing written: no ticked copy could be read ({string.Join(", ", skipped)})";
            }

            string text = WroteText(written, Path.GetFileName(path));
            return (skipped.Count == 0) ? text : $"{text}; {NotReadText(skipped)}";
        }
        catch (Exception ex)
        {
            Log.WritingTheRPOSheetForTo(ex, ArtccId, path);

            return WriteFailedLead + ex.Message;
        }
    }

    // Reads each ticked copy's saved file, in list order, and writes one workbook of those that read.
    private (int Written, List<string> Skipped) Write(List<RpoSheetCopyViewModel> chosen, string path)
    {
        List<Scenario> scenarios = [];
        List<string> skipped = [];
        foreach (RpoSheetCopyViewModel copy in chosen)
        {
            try
            {
                scenarios.Add(ScenarioDocument.Read(Merged(copy.Id)).Scenario);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Log.RPOSheetWorkingCopyOfCould(ex, copy.Id, ArtccId);

                skipped.Add(copy.Name);
            }
        }

        if (scenarios.Count > 0)
        {
            RpoSheetWriter.Write(RpoSheet.BuildAll(scenarios), path);
        }

        return (scenarios.Count, skipped);
    }

    // A copy's saved text merged with its scenario sidecar, so the sheet lists the RPO notes and taxi times the Scenario
    // Editor shows; a copy whose sidecar cannot be read is read plain, never skipped for it.
    private string Merged(string id)
    {
        string copyText = _store.ReadWorkingCopyText(ArtccId, id);
        return ScenarioSidecarFiles.Merge(copyText, _store.GetScenarioSidecarPath(ArtccId, id)).Text;
    }

    private List<RpoSheetCopyViewModel> Chosen() => [.. Copies.Where(c => c.IsReadable && c.IsSelected)];

    private void OnCopyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RpoSheetCopyViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(SelectedCountText));
            ExportCommand.NotifyCanExecuteChanged();
        }
    }

    private RpoSheetCopyViewModel RowOf(WorkingCopyEntry copy)
    {
        if (copy.Corrupt)
        {
            return new RpoSheetCopyViewModel(copy.Id, copy.Id, readable: false);
        }

        return new RpoSheetCopyViewModel(copy.Id, ScenarioBrowserRows.ReadName(_store, ArtccId, copy.Id) ?? copy.Id, readable: true);
    }
}

/// <summary>One working copy in the Export RPO sheet list: its tick box, name and id; a readable copy starts ticked.</summary>
/// <param name="id">The working copy's id.</param>
/// <param name="name">Its scenario name; its id when the name cannot be read.</param>
/// <param name="readable">Whether its file is a readable scenario; an unreadable copy is never ticked or exported.</param>
public sealed partial class RpoSheetCopyViewModel(string id, string name, bool readable) : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected = readable;

    /// <summary>Gets the working copy's id.</summary>
    public string Id { get; } = id;

    /// <summary>Gets the scenario's name, or the id when the name cannot be read.</summary>
    public string Name { get; } = name;

    /// <summary>Gets a value indicating whether the copy's file is a readable scenario, so its tick box is enabled.</summary>
    public bool IsReadable { get; } = readable;

    /// <summary>Gets the text beside the name: the id, or "(unreadable)" for a copy whose file is not a scenario.</summary>
    public string DetailText => IsReadable ? Id : "(unreadable)";
}

internal static partial class RpoSheetViewModelLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing the RPO sheet for {ArtccId} to {Path} failed")]
    internal static partial void WritingTheRPOSheetForTo(this ILogger logger, Exception ex, string artccId, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "RPO sheet: working copy {Id} of {ArtccId} could not be read; skipped")]
    internal static partial void RPOSheetWorkingCopyOfCould(this ILogger logger, Exception ex, string id, string artccId);
}
