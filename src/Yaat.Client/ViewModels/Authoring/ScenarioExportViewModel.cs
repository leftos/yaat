using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// One ARTCC store's exports as vNAS JSON, for the browser's Export JSON, Export clean JSON and Export all unexported:
/// prepares a working copy's export from a read of the copy and its scenario sidecar, writes it and records it in the
/// copy's sidecar, and words the notices and file names. The export writes the saved copy; its checks and its YAAT-only
/// parts report read the copy merged with its scenario sidecar, from the same read the record hashes. Holds no UI state
/// and runs off the UI thread; YAAT sends nothing to vNAS, so an export only ever writes the picked file and the copy's
/// sidecar.
/// </summary>
/// <param name="store">The store whose working copies it exports.</param>
/// <param name="clock">The clock an export's record is stamped with.</param>
internal sealed class ScenarioExportViewModel(LocalScenarioStore store, TimeProvider clock)
{
    /// <summary>
    /// Prepares a working copy's export from the source it was read into: the checks and the YAAT-only parts report run
    /// over the copy merged with its scenario sidecar, and the export writes the copy.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="kind">Full or clean.</param>
    /// <param name="source">The copy and scenario-sidecar text the export is built from.</param>
    /// <returns>The prepared export: written, refused or corrupt.</returns>
    public ExportResult Prepare(string artccId, string id, ExportKind kind, ScenarioExportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ScenarioMergedCopy merged = ScenarioSidecarFiles.Merge(source.CopyText, store.GetScenarioSidecarPath(artccId, id), source.SidecarText);
        ExportResult result = WorkingCopyExporter.Prepare(source.CopyText, merged.Text, kind, WorkingCopyExporter.DefaultChecks);
        return result with { SidecarSettings = WorkingCopyExporter.DescribeSidecarOnly(merged.SidecarOnly) };
    }

    /// <summary>Writes a prepared export to the path, then records the export; a failed write records nothing.</summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="result">A written result of <see cref="Prepare(string, string, ExportKind, ScenarioExportSource)"/>.</param>
    /// <param name="path">The file to write.</param>
    /// <param name="source">The copy and scenario-sidecar text the export was built from.</param>
    public void Write(string artccId, string id, ExportResult result, string path, ScenarioExportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        WorkingCopyExporter.WriteTo(result, path);
        store.RecordExport(artccId, id, clock.GetUtcNow(), source);
    }

    /// <summary>
    /// Whether Export JSON of the working copy writes a zip: a full export of a copy whose read carried a scenario
    /// sidecar. A clean export never does.
    /// </summary>
    /// <param name="kind">Full or clean.</param>
    /// <param name="source">The copy and scenario-sidecar text the export is built from.</param>
    /// <returns>True when the export is a zip of the copy and its sidecar.</returns>
    public static bool ZipsWith(ExportKind kind, ScenarioExportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return (kind == ExportKind.Full) && (source.SidecarText is not null);
    }

    /// <summary>
    /// Writes a prepared full export as a zip with the copy's scenario sidecar as it was read with the copy, then records
    /// the export; a failed write records nothing.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id, which names both entries.</param>
    /// <param name="result">A written result of <see cref="Prepare(string, string, ExportKind, ScenarioExportSource)"/>.</param>
    /// <param name="path">The zip to write.</param>
    /// <param name="source">The copy and scenario-sidecar text the export was built from.</param>
    /// <exception cref="InvalidOperationException">The result has nothing to write, or the source no sidecar; nothing is written.</exception>
    public void WriteZip(string artccId, string id, ExportResult result, string path, ScenarioExportSource source)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(source);
        if ((result.Outcome != ExportOutcome.Written) || (result.Json is null))
        {
            throw new InvalidOperationException($"An export that is {result.Outcome} has nothing to write; {path} was not written.");
        }

        string sidecarText =
            source.SidecarText ?? throw new InvalidOperationException($"The copy has no scenario sidecar to zip with; {path} was not written.");
        WorkingCopyExporter.WriteZipTo(path, result.Json, sidecarText, id);
        store.RecordExport(artccId, id, clock.GetUtcNow(), source);
    }

    /// <summary>The notice of a refused or corrupt export: the scenario's name and each error.</summary>
    /// <param name="name">The scenario's name.</param>
    /// <param name="result">The refused or corrupt result.</param>
    /// <returns>The notice line.</returns>
    public static string RefusalNotice(string name, ExportResult result) => $"{name}: not exported: {RefusalReason(result)}";

    /// <summary>Why an export was refused: each error of its checks, joined by "; ".</summary>
    /// <param name="result">The refused or corrupt result.</param>
    /// <returns>The errors.</returns>
    public static string RefusalReason(ExportResult result) =>
        string.Join("; ", result.Issues.Where(i => i.Severity == ExportIssueSeverity.Error).Select(i => i.Message));

    /// <summary>
    /// The notices of a written export: the YAAT-only parts it kept or dropped, then each warning of its checks, each
    /// line headed by the scenario's name. Empty when there is nothing to warn about.
    /// </summary>
    /// <param name="name">The scenario's name.</param>
    /// <param name="kind">Full or clean.</param>
    /// <param name="result">The written result.</param>
    /// <param name="sidecarIncluded">
    /// Whether the export carries the scenario sidecar (a zip): then the parts and the settings only the sidecar holds are
    /// in it, and the notice does not say they are missing or dropped.
    /// </param>
    /// <returns>The notice lines.</returns>
    public static IReadOnlyList<string> WarningNotices(string name, ExportKind kind, ExportResult result, bool sidecarIncluded)
    {
        var notices = new List<string>();
        IReadOnlyList<YaatOnlyPart> sidecarParts = sidecarIncluded ? [] : result.SidecarParts;
        IReadOnlyList<string> sidecarSettings = sidecarIncluded ? [] : result.SidecarSettings;
        if (WorkingCopyExporter.DescribeParts(kind, result.Parts, sidecarParts, sidecarSettings) is { } parts)
        {
            notices.Add($"{name}: {parts}");
        }

        notices.AddRange(result.Issues.Where(i => i.Severity == ExportIssueSeverity.Warning).Select(i => $"{name}: {i.Message}"));
        return notices;
    }

    /// <summary>The file name a single export offers: the scenario's name made safe for a file name, or its id.</summary>
    /// <param name="name">The scenario's name.</param>
    /// <param name="id">The scenario's id.</param>
    /// <returns>The file name, with <c>.json</c>.</returns>
    public static string FileName(string name, string id) => (SafeName(name) is { Length: > 0 } safe ? safe : id) + ".json";

    /// <summary>
    /// The file name Export all unexported writes: the scenario's name made safe for a file name, a dash and its id, so two
    /// scenarios of one name never clash; the id alone when the name leaves nothing.
    /// </summary>
    /// <param name="name">The scenario's name.</param>
    /// <param name="id">The scenario's id.</param>
    /// <returns>The file name, with <c>.json</c>.</returns>
    public static string BulkFileName(string name, string id) => (SafeName(name) is { Length: > 0 } safe ? $"{safe}-{id}" : id) + ".json";

    /// <summary>A JSON export's file name with <c>.zip</c> in place of its extension, for a zip export.</summary>
    /// <param name="fileName">The JSON file name from <see cref="FileName"/> or <see cref="BulkFileName"/>.</param>
    /// <returns>The zip's file name.</returns>
    public static string ZipFileName(string fileName) => Path.ChangeExtension(fileName, ".zip");

    // The name with every character a file name cannot hold replaced by an underscore, trimmed.
    private static string SafeName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
    }
}
