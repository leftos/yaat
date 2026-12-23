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

    /// <summary>The working copy has no place for a sidecar: a scenario text no working copy stands behind.</summary>
    NoPlace,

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

    /// <summary>Gets the sidecar file read and the one a save writes, existing or not; null when sidecar writing is off.</summary>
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

    /// <summary>Nothing to copy: the source has no sidecar file beside its working copy.</summary>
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
/// Reads a working copy together with its scenario sidecar: one read gives the merged scenario, both files' stamps and the
/// sidecar's place, the load every reader of what the Scenario Editor shows makes. The sidecar lives beside the working
/// copy in the local store, <c>{store}/{ARTCC}/local/{id}.sidecar.json</c>, named by the store's id.
/// </summary>
public static class ScenarioSidecarFiles
{
    private const string KeptInCopy = "YAAT-only settings stay in the scenario file.";

    private const string NoPlaceNote = "Sidecar writing is off: the working copy has no place for a sidecar.";

    private const string ScenariosFolder = "Scenarios";

    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioSidecarFiles");

    /// <summary>Reads a working copy from the store and merges its scenario sidecar in.</summary>
    /// <param name="store">The store holding the working copy.</param>
    /// <param name="artccId">The ARTCC the store keeps the copy under.</param>
    /// <param name="scenarioId">The id the store keeps the copy under.</param>
    /// <returns>The merged read.</returns>
    /// <exception cref="FileNotFoundException">There is no working copy with that id.</exception>
    public static ScenarioMergedCopy Read(LocalScenarioStore store, string artccId, string scenarioId)
    {
        ArgumentNullException.ThrowIfNull(store);
        return Merge(store.ReadWorkingCopyText(artccId, scenarioId), store.GetScenarioSidecarPath(artccId, scenarioId));
    }

    /// <summary>Merges a working copy's text, already read, with its scenario sidecar.</summary>
    /// <param name="copyText">The working copy's text.</param>
    /// <param name="localSidecarPath">
    /// The sidecar kept beside the working copy (<see cref="LocalScenarioStore.GetScenarioSidecarPath"/>), whatever id the
    /// JSON names; null when the text has no working copy behind it, which turns sidecar writing off.
    /// </param>
    /// <returns>The merged read; never throws for a missing, unreadable or unparsable sidecar.</returns>
    public static ScenarioMergedCopy Merge(string copyText, string? localSidecarPath)
    {
        ArgumentNullException.ThrowIfNull(copyText);
        string copyStamp = ScenarioFileStamp.Of(copyText);
        return localSidecarPath is null
            ? Plain(copyText, copyStamp, ScenarioSidecarOff.NoPlace, NoPlaceNote, [])
            : MergeRead(copyText, copyStamp, localSidecarPath, ShapeOf(copyText));
    }

    /// <summary>Merges a working copy's text, already read, with its scenario sidecar's text, already read.</summary>
    /// <param name="copyText">The working copy's text.</param>
    /// <param name="localSidecarPath">
    /// The sidecar kept beside the working copy (<see cref="LocalScenarioStore.GetScenarioSidecarPath"/>), whatever id the
    /// JSON names; null when the text has no working copy behind it, which turns sidecar writing off.
    /// </param>
    /// <param name="sidecarText">The sidecar file's text as read with the copy; null when the copy has no sidecar file.</param>
    /// <returns>The merged read; never throws for an unparsable sidecar.</returns>
    public static ScenarioMergedCopy Merge(string copyText, string? localSidecarPath, string? sidecarText)
    {
        ArgumentNullException.ThrowIfNull(copyText);
        string copyStamp = ScenarioFileStamp.Of(copyText);
        return localSidecarPath is null
            ? Plain(copyText, copyStamp, ScenarioSidecarOff.NoPlace, NoPlaceNote, [])
            : MergeReadText(copyText, copyStamp, localSidecarPath, ShapeOf(copyText), sidecarText);
    }

    /// <summary>
    /// Finds the scenario sidecar YAAT ships for a scenario id: the file in <c>{artccsFolder}/{ARTCC}/Scenarios/</c> whose
    /// name is the id, matched as the sidecar loader matches it (the ARTCC folder by case-insensitive name, the file name
    /// normalized as a scenario id).
    /// </summary>
    /// <param name="artccsFolder">The ARTCCs folder holding the bundled sidecars.</param>
    /// <param name="artccId">The scenario's ARTCC.</param>
    /// <param name="scenarioId">The scenario's id.</param>
    /// <returns>The bundled sidecar's path, or null when there is none or the folder cannot be read.</returns>
    public static string? FindBundled(string artccsFolder, string artccId, string scenarioId)
    {
        ArgumentNullException.ThrowIfNull(artccsFolder);
        ArgumentNullException.ThrowIfNull(artccId);
        ArgumentNullException.ThrowIfNull(scenarioId);
        try
        {
            if (!Directory.Exists(artccsFolder))
            {
                return null;
            }

            string artcc = artccId.Trim();
            string? artccFolder = Directory
                .EnumerateDirectories(artccsFolder)
                .FirstOrDefault(dir => Path.GetFileName(dir).Equals(artcc, StringComparison.OrdinalIgnoreCase));
            string? scenarios = artccFolder is null ? null : Path.Combine(artccFolder, ScenariosFolder);
            if ((scenarios is null) || !Directory.Exists(scenarios))
            {
                return null;
            }

            string id = ScenarioIdentity.Normalize(scenarioId);
            return Directory
                .GetFiles(scenarios, "*.json")
                .Order(StringComparer.Ordinal)
                .FirstOrDefault(file => ScenarioIdentity.Normalize(Path.GetFileNameWithoutExtension(file)) == id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.LookingForTheBundledScenarioSidecar(ex, artccId, scenarioId);

            return null;
        }
    }

    // The read of the local sidecar: its file read once, then merged by the same rules a text already read goes through.
    private static ScenarioMergedCopy MergeRead(string copyText, string copyStamp, string path, CopyShape shape)
    {
        string? text;
        try
        {
            text = File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Plain(
                copyText,
                copyStamp,
                ScenarioSidecarOff.UnreadableSidecar,
                $"Sidecar writing is off: {path} could not be read. {KeptInCopy}",
                [$"{path}: could not be read or parsed: {ex.Message}"]
            );
        }

        return MergeReadText(copyText, copyStamp, path, shape, text);
    }

    // The read of a sidecar whose text was read with the copy: merged in, or writing off when it does not read. Nothing
    // here reads the sidecar file again, so what is merged is exactly the text the export carries and records.
    private static ScenarioMergedCopy MergeReadText(string copyText, string copyStamp, string path, CopyShape shape, string? sidecarText)
    {
        var warnings = new List<string>();
        ScenarioSidecar? sidecar = (sidecarText is null) ? null : ScenarioSidecarLoader.ReadText(path, sidecarText, warnings);
        string? refusal =
            (sidecarText is null) ? null
            : (sidecar is null) ? $"{path} could not be read"
            : ScenarioSidecarWriter.RefusalOf(sidecarText, path);
        if (refusal is not null)
        {
            return Plain(copyText, copyStamp, ScenarioSidecarOff.UnreadableSidecar, $"Sidecar writing is off: {refusal}. {KeptInCopy}", warnings);
        }

        string stamp = (sidecarText is null) ? ScenarioFileStamp.Absent : ScenarioFileStamp.Of(sidecarText);
        return Merged(copyText, copyStamp, path, shape, new SidecarRead(sidecar, stamp, warnings, UnreadRunwaysIn(sidecarText, sidecar)));
    }

    // The merged read over a sidecar that read or is absent: the copy's text with the sidecar's parts folded in.
    private static ScenarioMergedCopy Merged(string copyText, string copyStamp, string path, CopyShape shape, SidecarRead read) =>
        new()
        {
            Text = ScenarioSidecarMerge.Merge(copyText, read.Sidecar, read.Warnings),
            CopyStamp = copyStamp,
            SidecarPath = path,
            SidecarStamp = read.Stamp,
            Warnings = read.Warnings,
            UnmatchedAircraft = Unmatched(read.Sidecar?.Aircraft, shape.AircraftIds),
            UnmatchedGeneratorsEnabled = Unmatched(read.Sidecar?.AircraftGeneratorsEnabled, shape.GeneratorIds),
            SidecarOnly = ScenarioSidecarOnly.Of(read.Sidecar, read.UnreadRunways),
        };

    // The airports the sidecar file's activeRunways names whose list the loader could not read, so it dropped them.
    private static List<string> UnreadRunwaysIn(string? sidecarText, ScenarioSidecar? sidecar)
    {
        try
        {
            if ((sidecarText is null) || (JsonNode.Parse(sidecarText) is not JsonObject root) || (root["activeRunways"] is not JsonObject listed))
            {
                return [];
            }

            IReadOnlyDictionary<string, IReadOnlyList<string>> read = sidecar?.ActiveRunwayTokens ?? new Dictionary<string, IReadOnlyList<string>>();
            return [.. listed.Select(entry => entry.Key).Where(airport => !read.ContainsKey(NavigationDatabase.NormalizeAirport(airport)))];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // What a sidecar read contributed to a merge: its parsed sidecar, the stamp of the text read, the warnings, and the
    // airports whose runway lists could not be read.
    private sealed record SidecarRead(ScenarioSidecar? Sidecar, string Stamp, List<string> Warnings, IReadOnlyList<string> UnreadRunways);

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

    // The ids of the JSON's aircraft and IFR generators; both empty when the text is not a JSON object.
    private static CopyShape ShapeOf(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                ? new CopyShape(IdsOf(root, "aircraft"), IdsOf(root, "aircraftGenerators"))
                : new CopyShape([], []);
        }
        catch (JsonException)
        {
            return new CopyShape([], []);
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

    private sealed record CopyShape(HashSet<string> AircraftIds, HashSet<string> GeneratorIds);
}

internal static partial class ScenarioSidecarFilesLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Looking for the bundled scenario sidecar of {ArtccId} {ScenarioId} failed")]
    internal static partial void LookingForTheBundledScenarioSidecar(this ILogger logger, Exception ex, string artccId, string scenarioId);
}
