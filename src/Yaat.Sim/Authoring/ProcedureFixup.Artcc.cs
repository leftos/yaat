using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>
/// Procedure fixup across every working copy of one ARTCC: each copy's scenario is analysed on its own, and the fixes the
/// author selected are written to each changed copy in place. A copy open in the editor is neither read nor written (the
/// editor applies the selection to its own scenario), a corrupt copy is listed with its reason and never written, and the
/// server mirror is neither read nor written.
/// </summary>
public static partial class ProcedureFixup
{
    /// <summary>
    /// Lists every working copy's out-of-date SIDs and STARs, one entry per copy. A copy whose analysis throws is reported
    /// with its reason and the others still come back.
    /// </summary>
    /// <param name="store">The store the ARTCC's working copies are read from.</param>
    /// <param name="artccId">The ARTCC whose working copies are analysed.</param>
    /// <param name="openCopies">
    /// The scenarios open in the editor, by working-copy id; an open copy is analysed from its in-memory scenario instead
    /// of its file.
    /// </param>
    /// <param name="navigation">The loaded navigation data (callers pass <see cref="NavigationDatabase.InstanceOrNull"/>).</param>
    /// <returns>One entry per working copy, in the store's listing order.</returns>
    public static ProcedureFixupArtccPlan AnalyzeArtcc(
        LocalScenarioStore store,
        string artccId,
        IReadOnlyDictionary<string, Scenario> openCopies,
        NavigationDatabase? navigation
    )
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(openCopies);
        ArtccStoreListing listing = store.Load(artccId);
        var copies = new List<ProcedureFixupCopy>();
        foreach (WorkingCopyEntry entry in listing.WorkingCopies)
        {
            copies.Add(AnalyzeCopy(store, artccId, entry, openCopies, navigation));
        }

        Log.ProcedureFixupOfARTCCAnalysedWorking(artccId, copies.Count);
        return new ProcedureFixupArtccPlan(copies);
    }

    /// <summary>
    /// Writes the selected fixes to each copy of the selection that may be written, one copy at a time: a copy not open
    /// in the editor is saved in place with its previous text backed up, a copy open in the editor is not read or written
    /// and is reported as unchanged with the reason it is the editor's (the editor applies the selection inside its undo
    /// step), and a copy whose selection changes nothing is not written. One copy's failure never stops the others.
    /// </summary>
    /// <param name="store">The store written to.</param>
    /// <param name="artccId">The ARTCC of the copies.</param>
    /// <param name="selectedByCopy">The rows the author accepted, by working-copy id; a copy absent from it is not written.</param>
    /// <param name="openCopyIds">The working copies open in the editor; they are not read and not written.</param>
    /// <returns>One outcome per copy of the selection, in copy-id order.</returns>
    public static ProcedureFixupArtccResult ApplyArtcc(
        LocalScenarioStore store,
        string artccId,
        IReadOnlyDictionary<string, IReadOnlyCollection<ProcedureFixupRow>> selectedByCopy,
        IReadOnlySet<string> openCopyIds
    )
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(selectedByCopy);
        ArgumentNullException.ThrowIfNull(openCopyIds);
        var outcomes = new List<ProcedureFixupCopyOutcome>();
        foreach (string id in selectedByCopy.Keys.Order(StringComparer.Ordinal))
        {
            ProcedureFixupCopyOutcome outcome = openCopyIds.Contains(id) ? OpenCopy(id) : ApplyCopy(store, artccId, id, selectedByCopy[id]);
            LogOutcome(outcome);
            outcomes.Add(outcome);
        }

        return new ProcedureFixupArtccResult(outcomes);
    }

    private static ProcedureFixupCopy AnalyzeCopy(
        LocalScenarioStore store,
        string artccId,
        WorkingCopyEntry entry,
        IReadOnlyDictionary<string, Scenario> openCopies,
        NavigationDatabase? navigation
    )
    {
        try
        {
            if (entry.Corrupt)
            {
                return new ProcedureFixupCopy(entry.Id, "", null, CorruptReason(store, artccId, entry.Id));
            }

            Scenario scenario = openCopies.TryGetValue(entry.Id, out Scenario? open)
                ? open
                : ScenarioDocument.Read(store.ReadWorkingCopyText(artccId, entry.Id)).Scenario;
            return new ProcedureFixupCopy(entry.Id, scenario.Name, Analyze(scenario, navigation), null);
        }
        catch (Exception ex)
        {
            Log.ProcedureFixupAnalysisOfWorkingCopy(ex, entry.Id);
            return new ProcedureFixupCopy(entry.Id, "", null, ex.Message);
        }
    }

    // Why a copy the listing reports corrupt cannot be read as a scenario.
    private static string CorruptReason(LocalScenarioStore store, string artccId, string id) =>
        LocalScenarioStore.CheckScenario(store.ReadWorkingCopyText(artccId, id), out JsonObject? _) ?? "not a readable scenario";

    // A copy open in the editor: not read, not written; the editor applies the selection to its own scenario.
    private static ProcedureFixupCopyOutcome OpenCopy(string id) =>
        new(id, "", ScenarioCopyWriteOutcome.Unchanged, [], WorkingCopyWrite.OpenInEditorText);

    // One copy's write, with any exception it throws recorded as that copy's failure so the others still run.
    private static ProcedureFixupCopyOutcome ApplyCopy(
        LocalScenarioStore store,
        string artccId,
        string id,
        IReadOnlyCollection<ProcedureFixupRow> selected
    )
    {
        try
        {
            return ApplyOneCopy(store, artccId, id, selected);
        }
        catch (Exception ex)
        {
            Log.ProcedureFixupWriteOfWorkingCopy(ex, id);
            return new ProcedureFixupCopyOutcome(id, "", ScenarioCopyWriteOutcome.Failed, [], ex.Message);
        }
    }

    private static ProcedureFixupCopyOutcome ApplyOneCopy(
        LocalScenarioStore store,
        string artccId,
        string id,
        IReadOnlyCollection<ProcedureFixupRow> selected
    )
    {
        (string? text, string? readError) = ReadCopyText(store, artccId, id);
        if (text is null)
        {
            return new ProcedureFixupCopyOutcome(id, "", ScenarioCopyWriteOutcome.Failed, [], readError);
        }

        string? corrupt = LocalScenarioStore.CheckScenario(text, out JsonObject? _);
        if (corrupt is not null)
        {
            return new ProcedureFixupCopyOutcome(id, "", ScenarioCopyWriteOutcome.SkippedCorrupt, [], corrupt);
        }

        ScenarioDocument document;
        try
        {
            document = ScenarioDocument.Read(text);
        }
        catch (JsonException ex)
        {
            return new ProcedureFixupCopyOutcome(id, "", ScenarioCopyWriteOutcome.SkippedCorrupt, [], ex.Message);
        }

        Scenario scenario = document.Scenario;
        IReadOnlyList<ProcedureFixupChange> changes = Apply(scenario, selected);
        if (changes.Count == 0)
        {
            return new ProcedureFixupCopyOutcome(id, scenario.Name, ScenarioCopyWriteOutcome.Unchanged, [], null);
        }

        var copy = new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, id);
        ScenarioCopyWrite write = WorkingCopyWrite.Save(store, artccId, copy, (text, document.Write()), changes.Count);
        return new ProcedureFixupCopyOutcome(id, scenario.Name, write.Outcome, changes, write.Reason);
    }

    // The copy's text, or null with the reason when it is missing, locked or access-denied.
    private static (string? Text, string? Error) ReadCopyText(LocalScenarioStore store, string artccId, string id)
    {
        try
        {
            return (store.ReadWorkingCopyText(artccId, id), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }

    private static void LogOutcome(ProcedureFixupCopyOutcome outcome)
    {
        if (outcome.Outcome is ScenarioCopyWriteOutcome.Failed or ScenarioCopyWriteOutcome.SkippedCorrupt)
        {
            Log.ProcedureFixupDidNotWriteWorking(outcome.CopyId, outcome.Outcome, outcome.Reason);
        }
        else
        {
            Log.ProcedureFixupOfWorkingCopyFields(outcome.CopyId, outcome.Outcome, outcome.Changes.Count, outcome.Reason);
        }
    }
}

internal static partial class ProcedureFixupArtccLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Procedure fixup of ARTCC {ArtccId} analysed {Copies} working copies")]
    internal static partial void ProcedureFixupOfARTCCAnalysedWorking(this ILogger logger, string artccId, int copies);

    [LoggerMessage(Level = LogLevel.Error, Message = "Procedure fixup analysis of working copy {Id} threw")]
    internal static partial void ProcedureFixupAnalysisOfWorkingCopy(this ILogger logger, Exception ex, string id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Procedure fixup write of working copy {Id} threw")]
    internal static partial void ProcedureFixupWriteOfWorkingCopy(this ILogger logger, Exception ex, string id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Procedure fixup did not write working copy {Id}: {Outcome} {Reason}")]
    internal static partial void ProcedureFixupDidNotWriteWorking(this ILogger logger, string id, ScenarioCopyWriteOutcome outcome, string? reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Procedure fixup of working copy {Id}: {Outcome}, {Changes} fields {Reason}")]
    internal static partial void ProcedureFixupOfWorkingCopyFields(
        this ILogger logger,
        string id,
        ScenarioCopyWriteOutcome outcome,
        int changes,
        string? reason
    );
}
