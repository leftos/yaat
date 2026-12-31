using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Aircraft tab's Import notes: the author picks a summary sheet (CALLSIGN, TYPE, SPAWN DELAY, NOTES as CSV or
/// tab-separated text), <see cref="NotesSheet"/> reads it against the scenario, every note it sets is written to its
/// aircraft's RPO note as one undo step "Import notes", and the author is shown how many notes were imported and each issue
/// the sheet raised.
/// </summary>
public sealed partial class ScenarioAircraftViewModel
{
    /// <summary>The undo step one Import notes records.</summary>
    public const string ImportNotesStep = "Import notes";

    [RelayCommand]
    private async Task ImportNotesAsync()
    {
        using IDisposable flow = BeginQuestionFlow();
        if (await _services.Prompts.PickNotesSheetAsync() is not { } path)
        {
            return;
        }

        string report;
        try
        {
            report = ImportNotes(await File.ReadAllTextAsync(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.ImportNotesCouldNotRead(ex, path);
            report = $"Could not read {Path.GetFileName(path)}: {ex.Message}";
        }

        await _services.Prompts.ShowNotesImportReportAsync(report);
    }

    // Reads the sheet, writes its notes as one undo step, and returns the report: the imported count, then each issue.
    private string ImportNotes(string sheetText)
    {
        NotesSheetResult result = NotesSheet.Parse(sheetText, _session.Document.Scenario);
        if ((result.Edits.Count > 0) && _session.Edit(ImportNotesStep, scenario => WriteNotes(scenario, result.Edits)))
        {
            Rebuild(Selected?.Id, Selected?.Index ?? -1);
            Edited?.Invoke(this, EventArgs.Empty);
        }

        return string.Join("\n", result.Issues.Prepend($"Imported {result.Edits.Count} notes"));
    }

    private static void WriteNotes(Scenario scenario, IReadOnlyList<NotesSheetEdit> edits)
    {
        foreach (NotesSheetEdit edit in edits)
        {
            SetExtension(scenario.Aircraft[edit.AircraftIndex], WorkingCopyExporter.AircraftRpoNoteKey, JsonSerializer.SerializeToElement(edit.Note));
        }
    }
}

internal static partial class ScenarioAircraftViewModelNotesImportLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Import notes could not read {Path}")]
    internal static partial void ImportNotesCouldNotRead(this ILogger logger, Exception ex, string path);
}
