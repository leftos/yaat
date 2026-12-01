using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Data;

/// <summary>Why a working copy is read without its scenario sidecar, so that nothing is merged in or split out.</summary>
public enum ScenarioSidecarOff
{
    /// <summary>Sidecar writing is on: the sidecar was read (or there is none yet) and merged in.</summary>
    None,

    /// <summary>No YAAT source checkout is chosen.</summary>
    NoCheckout,

    /// <summary>The chosen folder is not a YAAT source checkout.</summary>
    NotACheckout,

    /// <summary>The scenario JSON names no ARTCC or no id, so its sidecar has no place.</summary>
    UnknownScenario,

    /// <summary>The store keeps the copy under another ARTCC or id than its JSON names.</summary>
    IdMismatch,

    /// <summary>The sidecar file could not be read or does not parse.</summary>
    UnreadableSidecar,
}

/// <summary>
/// A working copy read with its scenario sidecar merged in: the merged text, the stamp of each file as read, and where the
/// sidecar is. When sidecar writing is off (<see cref="Off"/>), the text is the copy's own and nothing is merged.
/// </summary>
public sealed class ScenarioMergedCopy
{
    /// <summary>Gets the scenario text: the copy merged with its sidecar, or the copy's own text when writing is off.</summary>
    public required string Text { get; init; }

    /// <summary>Gets the stamp (<see cref="ScenarioFileStamp"/>) of the copy's text as read.</summary>
    public required string CopyStamp { get; init; }

    /// <summary>Gets the sidecar's checkout and scenario; null when sidecar writing is off.</summary>
    public ScenarioSidecarTarget? Target { get; init; }

    /// <summary>Gets the sidecar file, existing or not; null when sidecar writing is off.</summary>
    public string? SidecarPath { get; init; }

    /// <summary>Gets the sidecar file's stamp as read, <see cref="ScenarioFileStamp.Absent"/> when there is no file.</summary>
    public string SidecarStamp { get; init; } = ScenarioFileStamp.Absent;

    /// <summary>Gets why sidecar writing is off, or <see cref="ScenarioSidecarOff.None"/> when it is on.</summary>
    public ScenarioSidecarOff Off { get; init; }

    /// <summary>Gets the line that says why sidecar writing is off; null when it is on.</summary>
    public string? OffNote { get; init; }

    /// <summary>Gets the sidecar's aircraft entries whose id the copy lacks; a save writes them back while the document still lacks the id.</summary>
    public IReadOnlyDictionary<string, ScenarioSidecarAircraft> UnmatchedAircraft { get; init; } = new Dictionary<string, ScenarioSidecarAircraft>();

    /// <summary>Gets the sidecar's generator enabled flags whose generator the copy lacks; a save writes them back while the document still lacks the id.</summary>
    public IReadOnlyDictionary<string, bool> UnmatchedGeneratorsEnabled { get; init; } = new Dictionary<string, bool>();

    /// <summary>Gets what in the sidecar could not be read or merged.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Gets the sidecar's active runways and student's lowest position, which the merged text has no place for; empty when
    /// sidecar writing is off or the sidecar holds neither.
    /// </summary>
    public ScenarioSidecarOnly SidecarOnly { get; init; } = ScenarioSidecarOnly.Empty;
}

/// <summary>What copying a scenario's sidecar to a new id did.</summary>
public enum ScenarioSidecarCopyStatus
{
    /// <summary>The source's sidecar file was copied to the new id.</summary>
    Copied,

    /// <summary>Nothing to copy: no checkout is chosen, the folder is not a checkout, or the source has no sidecar file.</summary>
    NoSource,

    /// <summary>The new id already has a sidecar file, which was kept untouched.</summary>
    TargetExists,

    /// <summary>The copy failed; <see cref="ScenarioSidecarCopyResult.Message"/> says why.</summary>
    Failed,
}

/// <summary>What copying a scenario's sidecar to a new id did, with the failure's message.</summary>
/// <param name="Status">What the copy did.</param>
/// <param name="Message">Why it failed; null unless <see cref="ScenarioSidecarCopyStatus.Failed"/>.</param>
public sealed record ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus Status, string? Message);

/// <summary>
/// Reads a working copy together with its scenario sidecar in a YAAT source checkout: one read gives the merged scenario,
/// both files' stamps and the sidecar's place, the load every reader of what the Scenario Editor shows makes. The sidecar is
/// named by the JSON's ARTCC and id; when the store keeps the copy under another, or the sidecar cannot be read, nothing is
/// merged and sidecar writing is off.
/// </summary>
public static class ScenarioSidecarFiles
{
    private const string KeptInCopy = "YAAT-only settings stay in the scenario file.";

    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioSidecarFiles");

    /// <summary>Reads a working copy from the store and merges its scenario sidecar in.</summary>
    /// <param name="store">The store holding the working copy.</param>
    /// <param name="artccId">The ARTCC the store keeps the copy under.</param>
    /// <param name="scenarioId">The id the store keeps the copy under.</param>
    /// <param name="checkoutFolder">The YAAT source checkout, or null or blank for none.</param>
    /// <returns>The merged read.</returns>
    /// <exception cref="FileNotFoundException">There is no working copy with that id.</exception>
    public static ScenarioMergedCopy Read(LocalScenarioStore store, string artccId, string scenarioId, string? checkoutFolder)
    {
        ArgumentNullException.ThrowIfNull(store);
        return Merge(store.ReadWorkingCopyText(artccId, scenarioId), artccId, scenarioId, checkoutFolder);
    }

    /// <summary>Merges a working copy's text, already read, with its scenario sidecar.</summary>
    /// <param name="copyText">The working copy's text.</param>
    /// <param name="artccId">The ARTCC the store keeps the copy under.</param>
    /// <param name="scenarioId">The id the store keeps the copy under.</param>
    /// <param name="checkoutFolder">The YAAT source checkout, or null or blank for none.</param>
    /// <returns>The merged read; never throws for a missing, unreadable or unparsable sidecar.</returns>
    public static ScenarioMergedCopy Merge(string copyText, string artccId, string scenarioId, string? checkoutFolder)
    {
        ArgumentNullException.ThrowIfNull(copyText);
        string copyStamp = ScenarioFileStamp.Of(copyText);
        if (string.IsNullOrWhiteSpace(checkoutFolder))
        {
            return Plain(copyText, copyStamp, ScenarioSidecarOff.NoCheckout, "Sidecar writing is off: no YAAT source checkout is chosen.", []);
        }

        CopyShape shape = ShapeOf(copyText);
        if ((shape.ArtccId is not { } jsonArtcc) || (shape.Id is not { } jsonId))
        {
            return Plain(
                copyText,
                copyStamp,
                ScenarioSidecarOff.UnknownScenario,
                $"Sidecar writing is off: the scenario names no ARTCC or id. {KeptInCopy}",
                []
            );
        }

        if (!SameScenario(artccId, scenarioId, jsonArtcc, jsonId))
        {
            string note = $"Sidecar writing is off: the copy is kept as {artccId} {scenarioId} but its JSON names {jsonArtcc} {jsonId}. {KeptInCopy}";
            return Plain(copyText, copyStamp, ScenarioSidecarOff.IdMismatch, note, []);
        }

        return MergeRead(copyText, copyStamp, new ScenarioSidecarTarget(checkoutFolder, jsonArtcc, jsonId), shape);
    }

    /// <summary>
    /// Copies a scenario's sidecar file in a YAAT source checkout to a new id beside it: the sidecar's text is copied
    /// unchanged as UTF-8 (every key, those the writer does not own included; a leading byte order mark is not kept). The
    /// file holds no id, its name is the id. A sidecar the new id already has is never replaced.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout, or null or blank for none.</param>
    /// <param name="artccId">The ARTCC both scenarios are under.</param>
    /// <param name="sourceId">The id whose sidecar is copied.</param>
    /// <param name="newId">The id the copy is for.</param>
    /// <returns>What the copy did; never throws for a missing, unreadable or unwritable file.</returns>
    public static ScenarioSidecarCopyResult CopyToNewId(string? checkoutFolder, string artccId, string sourceId, string newId)
    {
        if (string.IsNullOrWhiteSpace(checkoutFolder))
        {
            return new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.NoSource, null);
        }

        var source = new ScenarioSidecarTarget(checkoutFolder, artccId, sourceId);
        var target = new ScenarioSidecarTarget(checkoutFolder, artccId, newId);
        try
        {
            return CopyFile(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Copying the scenario sidecar of {SourceId} to {NewId} failed", sourceId, newId);
            }

            return new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.Failed, ex.Message);
        }
    }

    // The copy of the source's file to the target's place: nothing when either has no place or the source has no file.
    private static ScenarioSidecarCopyResult CopyFile(ScenarioSidecarTarget source, ScenarioSidecarTarget target)
    {
        ScenarioSidecarResolve from = ScenarioSidecarWriter.Resolve(source);
        if ((from.Path is not { } sourcePath) || !File.Exists(sourcePath))
        {
            return PlaceFailure(from, source) ?? new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.NoSource, null);
        }

        ScenarioSidecarResolve to = ScenarioSidecarWriter.Resolve(target);
        if (to.Path is not { } targetPath)
        {
            return PlaceFailure(to, target) ?? new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.NoSource, null);
        }

        if (File.Exists(targetPath) || !StoreFiles.TryCreateAtomically(targetPath, File.ReadAllText(sourcePath)))
        {
            return new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.TargetExists, null);
        }

        return new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.Copied, null);
    }

    // A resolve that failed reading the checkout, as the copy's failure; null for any other refusal.
    private static ScenarioSidecarCopyResult? PlaceFailure(ScenarioSidecarResolve resolved, ScenarioSidecarTarget target) =>
        resolved.Status == ScenarioSidecarWriteStatus.Failed
            ? new ScenarioSidecarCopyResult(ScenarioSidecarCopyStatus.Failed, ScenarioSidecarWriter.ResolveMessage(target))
            : null;

    // The read of a target that resolved from the JSON: the sidecar merged in, or writing off when it has no place, does
    // not read, or holds what the writer would refuse to edit.
    private static ScenarioMergedCopy MergeRead(string copyText, string copyStamp, ScenarioSidecarTarget target, CopyShape shape)
    {
        ScenarioSidecarFileRead read = ScenarioSidecarLoader.ReadOne(target);
        if (read.Path is not { } path)
        {
            return NoPlace(copyText, copyStamp, target, read);
        }

        string? refusal = read.Status == ScenarioSidecarWriteStatus.Unchanged ? WriterRefusal(path) : $"{path} could not be read";
        if (refusal is not null)
        {
            return Plain(
                copyText,
                copyStamp,
                ScenarioSidecarOff.UnreadableSidecar,
                $"Sidecar writing is off: {refusal}. {KeptInCopy}",
                read.Warnings
            );
        }

        var warnings = new List<string>(read.Warnings);
        return new ScenarioMergedCopy
        {
            Text = ScenarioSidecarMerge.Merge(copyText, read.Sidecar, warnings),
            CopyStamp = copyStamp,
            Target = target,
            SidecarPath = path,
            SidecarStamp = read.Stamp,
            Warnings = warnings,
            UnmatchedAircraft = Unmatched(read.Sidecar?.Aircraft, shape.AircraftIds),
            UnmatchedGeneratorsEnabled = Unmatched(read.Sidecar?.AircraftGeneratorsEnabled, shape.GeneratorIds),
            SidecarOnly = ScenarioSidecarOnly.Of(read.Sidecar, UnreadRunwayAirports(path, read.Sidecar)),
        };
    }

    // The airports the sidecar file's activeRunways names whose list the loader could not read, so it dropped them.
    private static List<string> UnreadRunwayAirports(string path, ScenarioSidecar? sidecar)
    {
        try
        {
            if (
                !File.Exists(path)
                || (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root)
                || (root["activeRunways"] is not JsonObject listed)
            )
            {
                return [];
            }

            IReadOnlyDictionary<string, IReadOnlyList<string>> read = sidecar?.ActiveRunwayTokens ?? new Dictionary<string, IReadOnlyList<string>>();
            return [.. listed.Select(entry => entry.Key).Where(airport => !read.ContainsKey(NavigationDatabase.NormalizeAirport(airport)))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    // A sidecar with no place: not a checkout, or the resolve's own reason.
    private static ScenarioMergedCopy NoPlace(string copyText, string copyStamp, ScenarioSidecarTarget target, ScenarioSidecarFileRead read)
    {
        if (read.Status == ScenarioSidecarWriteStatus.NotACheckout)
        {
            const string NotACheckout = "Sidecar writing is off: the sidecar checkout folder is not a YAAT source checkout.";
            return Plain(copyText, copyStamp, ScenarioSidecarOff.NotACheckout, NotACheckout, read.Warnings);
        }

        string note = $"Sidecar writing is off: {ScenarioSidecarWriter.ResolveMessage(target)} {KeptInCopy}";
        return Plain(copyText, copyStamp, ScenarioSidecarOff.UnknownScenario, note, read.Warnings);
    }

    // Why the writer would refuse to edit the existing sidecar file; null when there is none or it would edit it.
    private static string? WriterRefusal(string path)
    {
        try
        {
            return File.Exists(path) ? ScenarioSidecarWriter.RefusalOf(File.ReadAllText(path), path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{path} could not be read ({ex.Message})";
        }
    }

    // The sidecar's entries whose id the copy lacks, which the merge skipped.
    private static Dictionary<string, T> Unmatched<T>(IReadOnlyDictionary<string, T>? entries, HashSet<string> ids) =>
        entries is null
            ? []
            : entries.Where(entry => !ids.Contains(entry.Key)).ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

    private static ScenarioMergedCopy Plain(string text, string stamp, ScenarioSidecarOff off, string note, IReadOnlyList<string> warnings) =>
        new()
        {
            Text = text,
            CopyStamp = stamp,
            Off = off,
            OffNote = note,
            Warnings = warnings,
        };

    // The store's ARTCC and id against the JSON's, matched as the sidecar loader matches them.
    private static bool SameScenario(string artccId, string scenarioId, string jsonArtcc, string jsonId) =>
        string.Equals(
            ScenarioSidecarLoadResult.NormalizeArtcc(artccId),
            ScenarioSidecarLoadResult.NormalizeArtcc(jsonArtcc),
            StringComparison.Ordinal
        ) && string.Equals(ScenarioIdentity.Normalize(scenarioId), ScenarioIdentity.Normalize(jsonId), StringComparison.Ordinal);

    // The JSON's own artccId and id (each null when absent, blank or not a string) and the ids of its aircraft and IFR
    // generators; all empty when the text is not a JSON object.
    private static CopyShape ShapeOf(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                ? new CopyShape(StringOf(root, "artccId"), StringOf(root, "id"), IdsOf(root, "aircraft"), IdsOf(root, "aircraftGenerators"))
                : new CopyShape(null, null, [], []);
        }
        catch (JsonException)
        {
            return new CopyShape(null, null, [], []);
        }
    }

    /// <summary>The ids of a scenario JSON's aircraft and IFR generators; both empty when the text is not a JSON object.</summary>
    /// <param name="json">The scenario JSON.</param>
    /// <returns>The aircraft ids and the generator ids, matched ordinally.</returns>
    internal static (HashSet<string> AircraftIds, HashSet<string> GeneratorIds) DocumentIds(string json)
    {
        CopyShape shape = ShapeOf(json);
        return (shape.AircraftIds, shape.GeneratorIds);
    }

    private static HashSet<string> IdsOf(JsonElement root, string key) =>
        root.TryGetProperty(key, out JsonElement items) && (items.ValueKind == JsonValueKind.Array)
            ? new HashSet<string>(items.EnumerateArray().Select(item => StringOf(item, "id")).OfType<string>(), StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    private static string? StringOf(JsonElement root, string key) =>
        (root.ValueKind == JsonValueKind.Object)
        && root.TryGetProperty(key, out JsonElement value)
        && (value.ValueKind == JsonValueKind.String)
        && (value.GetString() is { } text)
        && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private sealed record CopyShape(string? ArtccId, string? Id, HashSet<string> AircraftIds, HashSet<string> GeneratorIds);
}
