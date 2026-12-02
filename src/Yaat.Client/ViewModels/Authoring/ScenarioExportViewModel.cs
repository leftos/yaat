using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// One ARTCC store's exports as vNAS JSON, for the browser's Export JSON, Export clean JSON and Export all unexported:
/// prepares a working copy's export from its saved file, writes it and records it in the copy's sidecar, and words the
/// notices and file names. The export writes the saved copy; its checks and its YAAT-only parts report read the copy
/// merged with its scenario sidecar. Holds no UI state and runs off the UI thread; YAAT sends nothing to vNAS, so an
/// export only ever writes the picked file and the copy's sidecar.
/// </summary>
/// <param name="store">The store whose working copies it exports.</param>
/// <param name="clock">The clock an export's record is stamped with.</param>
internal sealed class ScenarioExportViewModel(LocalScenarioStore store, TimeProvider clock)
{
    /// <summary>
    /// Reads a working copy's saved file, merges its scenario sidecar in, and prepares its export: the checks and the
    /// YAAT-only parts report run over the merged scenario, and the export writes the copy.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="kind">Full or clean.</param>
    /// <returns>The prepared export: written, refused or corrupt.</returns>
    public ExportResult Prepare(string artccId, string id, ExportKind kind)
    {
        string copyText = store.ReadWorkingCopyText(artccId, id);
        ScenarioMergedCopy merged = ScenarioSidecarFiles.Merge(copyText, store.GetScenarioSidecarPath(artccId, id));
        ExportResult result = WorkingCopyExporter.Prepare(copyText, merged.Text, kind, WorkingCopyExporter.DefaultChecks);
        return result with { SidecarSettings = WorkingCopyExporter.DescribeSidecarOnly(merged.SidecarOnly) };
    }

    /// <summary>Writes a prepared export to the path, then records the export; a failed write records nothing.</summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="result">A written result of <see cref="Prepare"/>.</param>
    /// <param name="path">The file to write.</param>
    public void Write(string artccId, string id, ExportResult result, string path)
    {
        WorkingCopyExporter.WriteTo(result, path);
        store.RecordExport(artccId, id, clock.GetUtcNow());
    }

    /// <summary>
    /// Whether Export JSON of the working copy writes a zip: a full export of a copy whose scenario sidecar file exists
    /// beside it. A clean export never does.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id.</param>
    /// <param name="kind">Full or clean.</param>
    /// <returns>True when the export is a zip of the copy and its sidecar.</returns>
    public bool ZipsWith(string artccId, string id, ExportKind kind) =>
        (kind == ExportKind.Full) && File.Exists(store.GetScenarioSidecarPath(artccId, id));

    /// <summary>
    /// Writes a prepared full export as a zip with the copy's scenario sidecar read from its file as it is, then records
    /// the export; a failed write records nothing.
    /// </summary>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="id">The working copy's id, which names both entries.</param>
    /// <param name="result">A written result of <see cref="Prepare"/>.</param>
    /// <param name="path">The zip to write.</param>
    /// <exception cref="InvalidOperationException">The result has nothing to write; nothing is written.</exception>
    public void WriteZip(string artccId, string id, ExportResult result, string path)
    {
        ArgumentNullException.ThrowIfNull(result);
        if ((result.Outcome != ExportOutcome.Written) || (result.Json is null))
        {
            throw new InvalidOperationException($"An export that is {result.Outcome} has nothing to write; {path} was not written.");
        }

        string sidecarText = File.ReadAllText(store.GetScenarioSidecarPath(artccId, id));
        WorkingCopyExporter.WriteZipTo(path, result.Json, sidecarText, id);
        store.RecordExport(artccId, id, clock.GetUtcNow());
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
