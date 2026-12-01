using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Data;

/// <summary>
/// The scenario-authored sidecar for one scenario: settings that ride beside the scenario JSON instead of inside it.
/// Loaded from <c>ARTCCs/{ARTCC}/Scenarios/{scenarioId}.json</c>; authored by hand or by the Scenario Editor through
/// <see cref="ScenarioSidecarWriter"/>, which edits only the keys it owns and keeps every other key.
/// </summary>
public sealed class ScenarioSidecar
{
    /// <summary>
    /// The sidecar file this was loaded from, which the merge's warnings name; null for a sidecar built in code.
    /// </summary>
    public string? SourcePath { get; init; }

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>>? _activeRunwayTokens;

    /// <summary>
    /// The sidecar's <c>activeRunways</c> as the file carries them: runway tokens by airport, an airport whose runways are
    /// <c>NONE</c> kept as an empty list. The loader keeps only airports whose list reads. A value set in code must already
    /// be canonical (normalized airport ids, each end as <see cref="ActiveRunway.ToToken"/> gives it, no duplicates), or the
    /// setter throws <see cref="ArgumentException"/>; the sidecar keeps its own copy. Null when the file has no
    /// <c>activeRunways</c> key (or it is JSON <c>null</c>): the sidecar leaves the runways to the room. This is the part
    /// <see cref="ScenarioSidecarWriter"/> writes; setting it also sets <see cref="ActiveRunways"/>.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? ActiveRunwayTokens
    {
        get => _activeRunwayTokens;
        init
        {
            _activeRunwayTokens = value is null ? null : CanonicalCopy(value);
            ActiveRunways = _activeRunwayTokens is null ? null : RunwaysOf(_activeRunwayTokens);
        }
    }

    /// <summary>
    /// The runways the scenario's room starts with, built from <see cref="ActiveRunwayTokens"/> without a
    /// navigation-database check: an airport with an empty list has none, as an airport the list omits has none. Null when
    /// <see cref="ActiveRunwayTokens"/> is null; empty when every airport listed is empty or none read.
    /// </summary>
    public ActiveRunways? ActiveRunways { get; private init; }

    /// <summary>
    /// The lowest position type a solo student works (<c>studentLowestPosition</c>: <c>DEL</c>, <c>GND</c>, <c>TWR</c>,
    /// <c>APP</c> or <c>CTR</c>). Null when the file names none, or names one that does not read: the room asks instead.
    /// </summary>
    public AtcPositionLevel? StudentLowestPosition { get; init; }

    /// <summary>
    /// The scenario's VFR arrival generators (<c>vfrArrivalGenerators</c>), replacing the scenario JSON's list. Null when
    /// the file has no such key: the scenario JSON's list stays.
    /// </summary>
    public IReadOnlyList<VfrArrivalGeneratorConfig>? VfrArrivalGenerators { get; init; }

    /// <summary>
    /// The scenario's overflight generators (<c>overflightGenerators</c>), replacing the scenario JSON's list. Null when the
    /// file has no such key: the scenario JSON's list stays.
    /// </summary>
    public IReadOnlyList<OverflightGeneratorConfig>? OverflightGenerators { get; init; }

    /// <summary>The scenario's <c>liveSession</c> flag, winning over the scenario JSON's. Null when the file names none.</summary>
    public bool? LiveSession { get; init; }

    /// <summary>
    /// The enabled flag of the scenario's IFR generators (<c>aircraftGeneratorsEnabled</c>), by generator id, each winning
    /// over the flag the scenario JSON's generator carries. Null when the file has no such key.
    /// </summary>
    public IReadOnlyDictionary<string, bool>? AircraftGeneratorsEnabled { get; init; }

    /// <summary>
    /// The YAAT-only fields of the scenario's aircraft (<c>aircraft</c>), by the scenario aircraft's id, each field winning
    /// over the one the scenario JSON's aircraft carries. Null when the file has no such key.
    /// </summary>
    public IReadOnlyDictionary<string, ScenarioSidecarAircraft>? Aircraft { get; init; }

    /// <summary>Throws when token lists are not canonical, as setting <see cref="ActiveRunwayTokens"/> would.</summary>
    /// <param name="tokens">The token lists by airport.</param>
    /// <exception cref="ArgumentException">The lists are not canonical.</exception>
    internal static void RequireCanonical(IReadOnlyDictionary<string, IReadOnlyList<string>> tokens) => CanonicalCopy(tokens);

    // A fresh copy of token lists that must read with no warning and already be in the form they read as.
    private static Dictionary<string, IReadOnlyList<string>> CanonicalCopy(IReadOnlyDictionary<string, IReadOnlyList<string>> tokens)
    {
        var warnings = new List<string>();
        Dictionary<string, IReadOnlyList<string>> read = ActiveRunwayListParser.ReadTokenLists(
            tokens.ToDictionary(entry => entry.Key, entry => entry.Value is null ? null : (List<string>?)[.. entry.Value], StringComparer.Ordinal),
            nameof(ActiveRunwayTokens),
            warnings
        );
        if (warnings.Count > 0)
        {
            throw new ArgumentException(string.Join("; ", warnings), nameof(tokens));
        }

        foreach ((string airport, IReadOnlyList<string> list) in tokens)
        {
            if (!read.TryGetValue(airport, out IReadOnlyList<string>? canonical) || !canonical.SequenceEqual(list, StringComparer.Ordinal))
            {
                string normalized = NavigationDatabase.NormalizeAirport(airport);
                string expected = string.Join(", ", read.GetValueOrDefault(normalized) ?? []);
                throw new ArgumentException(
                    $"{nameof(ActiveRunwayTokens)}: {airport} [{string.Join(", ", list)}] is not canonical; expected {normalized} [{expected}]",
                    nameof(tokens)
                );
            }
        }

        return read;
    }

    // The runtime runways of token lists already read and canonical.
    private static ActiveRunways RunwaysOf(IReadOnlyDictionary<string, IReadOnlyList<string>> tokens) =>
        ActiveRunwayListParser.FromTokenLists(
            tokens.ToDictionary(entry => entry.Key, entry => (List<string>?)[.. entry.Value], StringComparer.Ordinal),
            nameof(ActiveRunwayTokens),
            []
        );

    /// <summary>True when the sidecar carries any part <see cref="ScenarioSidecarMerge"/> applies to the scenario JSON.</summary>
    internal bool HasScenarioParts =>
        (VfrArrivalGenerators is not null)
        || (OverflightGenerators is not null)
        || (LiveSession is not null)
        || (AircraftGeneratorsEnabled is not null)
        || (Aircraft is not null);
}

/// <summary>The YAAT-only fields a scenario sidecar sets on one scenario aircraft; a null field leaves the JSON's.</summary>
public sealed class ScenarioSidecarAircraft
{
    /// <summary>The aircraft's taxi time in whole seconds (<see cref="WorkingCopyExporter.AircraftTaxiSecondsKey"/>).</summary>
    public int? YaatTaxiSeconds { get; init; }

    /// <summary>The aircraft's RPO note (<see cref="WorkingCopyExporter.AircraftRpoNoteKey"/>).</summary>
    public string? YaatRpoNote { get; init; }
}

/// <summary>The scenario sidecars found under one ARTCCs base directory, looked up by ARTCC id and scenario id.</summary>
public sealed class ScenarioSidecarLoadResult
{
    private readonly Dictionary<(string ArtccId, string ScenarioId), ScenarioSidecar> _byKey = [];
    private readonly Dictionary<(string ArtccId, string ScenarioId), string> _sourceByKey = [];
    private readonly List<(string? ArtccId, string Message)> _warnings = [];

    /// <summary>
    /// What could not be loaded, in the order the loader met it. Every entry names the file it came from; an entry
    /// about one airport also names the airport. A caller surfaces these however it surfaces load problems.
    /// </summary>
    public IReadOnlyList<string> Warnings => [.. _warnings.Select(w => w.Message)];

    /// <summary>The warnings from <paramref name="artccId"/>'s own sidecars (matched case-insensitively), in load order.</summary>
    public IReadOnlyList<string> WarningsFor(string artccId)
    {
        string artcc = NormalizeArtcc(artccId);
        return [.. _warnings.Where(w => w.ArtccId == artcc).Select(w => w.Message)];
    }

    /// <summary>
    /// Every other warning, in load order: those from other ARTCCs' sidecars, and those that belong to no ARTCC (a
    /// missing ARTCCs directory).
    /// </summary>
    public IReadOnlyList<string> WarningsOutside(string artccId)
    {
        string artcc = NormalizeArtcc(artccId);
        return [.. _warnings.Where(w => w.ArtccId != artcc).Select(w => w.Message)];
    }

    /// <summary>The sidecar for a scenario, or null when that ARTCC has no <c>Scenarios/{scenarioId}.json</c> for it.</summary>
    public ScenarioSidecar? Find(string artccId, string scenarioId)
    {
        (string ArtccId, string ScenarioId) key = (NormalizeArtcc(artccId), ScenarioIdentity.Normalize(scenarioId));
        return _byKey.TryGetValue(key, out ScenarioSidecar? sidecar) ? sidecar : null;
    }

    /// <summary>Records a warning from <paramref name="artccId"/>'s sidecars, or from none when it is null.</summary>
    internal void Warn(string? artccId, string message) => _warnings.Add((artccId is null ? null : NormalizeArtcc(artccId), message));

    internal void Add(string artccId, string filePath, ScenarioSidecar sidecar)
    {
        string scenarioId = Path.GetFileNameWithoutExtension(filePath);
        (string ArtccId, string ScenarioId) key = (NormalizeArtcc(artccId), ScenarioIdentity.Normalize(scenarioId));
        if (_sourceByKey.TryGetValue(key, out string? existing))
        {
            Warn(artccId, $"{filePath}: scenario id {scenarioId} is already loaded from {existing}; skipping");
            return;
        }

        _sourceByKey[key] = filePath;
        _byKey[key] = sidecar;
    }

    internal static string NormalizeArtcc(string artccId) => artccId.Trim().ToUpperInvariant();
}

/// <summary>One scenario's sidecar read from its file in a YAAT source checkout, with the file's stamp.</summary>
/// <param name="Status">
/// Why there is no path (<see cref="ScenarioSidecarWriteStatus.NotACheckout"/>, <see cref="ScenarioSidecarWriteStatus.UnknownScenario"/>
/// or <see cref="ScenarioSidecarWriteStatus.Failed"/>), a file that could not be read
/// (<see cref="ScenarioSidecarWriteStatus.Failed"/>) or parsed (<see cref="ScenarioSidecarWriteStatus.UnreadableSidecar"/>),
/// else <see cref="ScenarioSidecarWriteStatus.Unchanged"/>.
/// </param>
/// <param name="Path">The sidecar file <see cref="ScenarioSidecarWriter"/> writes, existing or not; null when it has no place.</param>
/// <param name="Sidecar">The sidecar read, or null when there is no file or it did not parse.</param>
/// <param name="Stamp">
/// The file's stamp (<see cref="ScenarioFileStamp"/>), <see cref="ScenarioFileStamp.Absent"/> when there is no file. Absent
/// is also given when the file on a <see cref="ScenarioSidecarWriteStatus.Failed"/> result could not be read.
/// </param>
/// <param name="Warnings">What in the file could not be read, as <see cref="ScenarioSidecarLoader.LoadAll"/> reports it.</param>
public sealed record ScenarioSidecarFileRead(
    ScenarioSidecarWriteStatus Status,
    string? Path,
    ScenarioSidecar? Sidecar,
    string Stamp,
    IReadOnlyList<string> Warnings
);

/// <summary>
/// Scans <c>{artccsBaseDir}/{ARTCC}/Scenarios/*.json</c> across every ARTCC subdirectory and loads each scenario's
/// sidecar. The file name without its extension is the scenario id, matched the way the rest of the app matches one
/// (<see cref="ScenarioIdentity.Normalize"/>). A file that does not parse, and anything inside one that does not read,
/// is recorded in the result's warnings and skipped — nothing throws, so one author's typo cannot stop every other
/// scenario from loading.
/// </summary>
public static class ScenarioSidecarLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static ScenarioSidecarLoadResult LoadAll(string artccsBaseDir)
    {
        var result = new ScenarioSidecarLoadResult();
        if (!Directory.Exists(artccsBaseDir))
        {
            result.Warn(null, $"{artccsBaseDir}: ARTCCs directory not found; no scenario sidecars loaded");
            return result;
        }

        foreach (string artccDir in Directory.EnumerateDirectories(artccsBaseDir).Order(StringComparer.Ordinal))
        {
            string scenariosDir = Path.Combine(artccDir, "Scenarios");
            if (!Directory.Exists(scenariosDir))
            {
                continue;
            }

            string artccId = ScenarioSidecarLoadResult.NormalizeArtcc(Path.GetFileName(artccDir));
            foreach (string file in Directory.GetFiles(scenariosDir, "*.json").Order(StringComparer.Ordinal))
            {
                LoadFile(file, artccId, result);
            }
        }

        return result;
    }

    /// <summary>
    /// Reads one scenario's sidecar from the file <see cref="ScenarioSidecarWriter"/> writes for it, as
    /// <see cref="LoadAll"/> reads each file, with the stamp of the text it read.
    /// </summary>
    /// <param name="target">The checkout and the scenario.</param>
    /// <returns>The read; never throws for a missing, unreadable or unparsable file.</returns>
    public static ScenarioSidecarFileRead ReadOne(ScenarioSidecarTarget target)
    {
        ScenarioSidecarResolve resolved = ScenarioSidecarWriter.Resolve(target);
        if (resolved.Path is not { } path)
        {
            return new ScenarioSidecarFileRead(resolved.Status, null, null, ScenarioFileStamp.Absent, []);
        }

        if (!File.Exists(path))
        {
            return new ScenarioSidecarFileRead(ScenarioSidecarWriteStatus.Unchanged, path, null, ScenarioFileStamp.Absent, []);
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ScenarioSidecarFileRead(ScenarioSidecarWriteStatus.Failed, path, null, ScenarioFileStamp.Absent, [ReadFailure(path, ex)]);
        }

        var warnings = new List<string>();
        ScenarioSidecar? sidecar = ReadFile(path, text, warnings);
        ScenarioSidecarWriteStatus status = sidecar is null ? ScenarioSidecarWriteStatus.UnreadableSidecar : ScenarioSidecarWriteStatus.Unchanged;
        return new ScenarioSidecarFileRead(status, path, sidecar, ScenarioFileStamp.Of(text), warnings);
    }

    /// <summary>
    /// Reads a sidecar's text that came from somewhere other than a file under the ARTCCs folder (the sidecar a Test in
    /// Room load carries), as each file is read: anything that does not read is a warning, and a text that does not parse
    /// gives no sidecar. An empty object gives a sidecar with nothing set.
    /// </summary>
    /// <param name="label">What the text is, which the warnings and the sidecar's source name.</param>
    /// <param name="text">The sidecar's text.</param>
    /// <param name="warnings">Receives what could not be read.</param>
    /// <returns>The sidecar, or null when the text does not parse.</returns>
    public static ScenarioSidecar? ReadText(string label, string text, List<string> warnings) => ReadFile(label, text, warnings);

    private static void LoadFile(string filePath, string artccId, ScenarioSidecarLoadResult result)
    {
        var warnings = new List<string>();
        ScenarioSidecar? sidecar;
        try
        {
            sidecar = ReadFile(filePath, File.ReadAllText(filePath), warnings);
        }
        catch (Exception ex)
        {
            warnings.Add(ReadFailure(filePath, ex));
            sidecar = null;
        }

        foreach (string warning in warnings)
        {
            result.Warn(artccId, warning);
        }

        if (sidecar is not null)
        {
            result.Add(artccId, filePath, sidecar);
        }
    }

    private static string ReadFailure(string filePath, Exception ex) => $"{filePath}: could not be read or parsed: {ex.Message}";

    /// <summary>
    /// Reads one sidecar file's text, the per-file step of <see cref="LoadAll"/> and <see cref="ReadOne"/>: anything that
    /// does not read is a warning, and a text that does not parse gives no sidecar.
    /// </summary>
    /// <param name="filePath">The file the text came from, which the warnings and the sidecar's source name.</param>
    /// <param name="text">The file's text.</param>
    /// <param name="warnings">Receives what could not be read.</param>
    /// <returns>The sidecar, or null when the text does not parse.</returns>
    internal static ScenarioSidecar? ReadFile(string filePath, string text, List<string> warnings)
    {
        ScenarioSidecarFile? sidecarFile;
        try
        {
            sidecarFile = JsonSerializer.Deserialize<ScenarioSidecarFile>(text, JsonOptions);
        }
        catch (Exception ex)
        {
            warnings.Add(ReadFailure(filePath, ex));
            return null;
        }

        if (sidecarFile is null)
        {
            warnings.Add($"{filePath}: deserialized to null; skipping");
            return null;
        }

        Dictionary<string, IReadOnlyList<string>>? runwayTokens = sidecarFile.ActiveRunways is null
            ? null
            : ActiveRunwayListParser.ReadTokenLists(sidecarFile.ActiveRunways, filePath, warnings);
        AtcPositionLevel? lowest = ReadStudentLowestPosition(sidecarFile.StudentLowestPosition, filePath, warnings);
        ScenarioSidecarParts parts = ScenarioSidecarPartsReader.Read(sidecarFile, filePath, warnings);
        return new ScenarioSidecar
        {
            SourcePath = filePath,
            ActiveRunwayTokens = runwayTokens,
            StudentLowestPosition = lowest,
            VfrArrivalGenerators = parts.VfrArrivalGenerators,
            OverflightGenerators = parts.OverflightGenerators,
            LiveSession = parts.LiveSession,
            AircraftGeneratorsEnabled = parts.AircraftGeneratorsEnabled,
            Aircraft = parts.Aircraft,
        };
    }

    private static AtcPositionLevel? ReadStudentLowestPosition(string? text, string filePath, List<string> warnings)
    {
        if (text is null)
        {
            return null;
        }

        if (AtcPositionLevels.TryParse(text, out AtcPositionLevel level))
        {
            return level;
        }

        warnings.Add($"{filePath}: studentLowestPosition '{text}' is not one of DEL, GND, TWR, APP, CTR; ignored");
        return null;
    }

    /// <summary>
    /// The sidecar file's shape. Unknown top-level properties are ignored, so the file can carry settings a newer build
    /// understands without an older one refusing the scenario. A null list or a null entry is a warning, not a crash.
    /// </summary>
    internal sealed class ScenarioSidecarFile
    {
        public Dictionary<string, List<string>?>? ActiveRunways { get; init; }

        public string? StudentLowestPosition { get; init; }

        public JsonElement? VfrArrivalGenerators { get; init; }

        public JsonElement? OverflightGenerators { get; init; }

        public JsonElement? LiveSession { get; init; }

        public JsonElement? AircraftGeneratorsEnabled { get; init; }

        public JsonElement? Aircraft { get; init; }
    }
}

/// <summary>
/// Reads the scenario parts of a sidecar file (its generators, <c>liveSession</c>, the IFR generators' enabled overlay and
/// the aircraft's YAAT-only fields). Anything that does not read is a warning naming the file and the entry, and only that
/// entry is skipped.
/// </summary>
internal static class ScenarioSidecarPartsReader
{
    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioSidecarPartsReader");

    internal static ScenarioSidecarParts Read(ScenarioSidecarLoader.ScenarioSidecarFile file, string filePath, List<string> warnings) =>
        new()
        {
            VfrArrivalGenerators = ReadGenerators<VfrArrivalGeneratorConfig>(file.VfrArrivalGenerators, "vfrArrivalGenerators", filePath, warnings),
            OverflightGenerators = ReadGenerators<OverflightGeneratorConfig>(file.OverflightGenerators, "overflightGenerators", filePath, warnings),
            LiveSession = ReadLiveSession(file.LiveSession, filePath, warnings),
            AircraftGeneratorsEnabled = ReadEnabledOverlay(file.AircraftGeneratorsEnabled, filePath, warnings),
            Aircraft = ReadAircraft(file.Aircraft, filePath, warnings),
        };

    // Records a skipped part's warning, and logs it at debug for whoever traces a load.
    private static void Skip(List<string> warnings, string message)
    {
        warnings.Add(message);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("Scenario sidecar: {Warning}", message);
        }
    }

    private static JsonElement? Present(JsonElement? element) => element is { ValueKind: not JsonValueKind.Null } value ? value : null;

    private static List<T>? ReadGenerators<T>(JsonElement? element, string key, string filePath, List<string> warnings)
        where T : class
    {
        if (Present(element) is not { } value)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            Skip(warnings, $"{filePath}: {key} is not a list; ignored");
            return null;
        }

        var generators = new List<T>();
        int position = 0;
        foreach (JsonElement entry in value.EnumerateArray())
        {
            position++;
            if (ReadGenerator<T>(entry, out string? problem) is { } generator)
            {
                generators.Add(generator);
            }
            else
            {
                Skip(warnings, $"{filePath}: {key} entry {EntryName(entry, position)} could not be read ({problem}); skipped");
            }
        }

        return generators;
    }

    private static T? ReadGenerator<T>(JsonElement entry, out string? problem)
        where T : class
    {
        problem = null;
        if (entry.ValueKind != JsonValueKind.Object)
        {
            problem = "not an object";
            return null;
        }

        try
        {
            return entry.Deserialize<T>(ScenarioLoader.JsonOptions);
        }
        catch (JsonException ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    // An entry's id when it has a string one, else "#" and its 1-based position.
    private static string EntryName(JsonElement entry, int position) =>
        (entry.ValueKind == JsonValueKind.Object)
        && entry.TryGetProperty("id", out JsonElement id)
        && (id.ValueKind == JsonValueKind.String)
        && (id.GetString() is { Length: > 0 } text)
            ? $"'{text}'"
            : $"#{position}";

    private static bool? ReadLiveSession(JsonElement? element, string filePath, List<string> warnings)
    {
        if (Present(element) is not { } value)
        {
            return null;
        }

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        Skip(warnings, $"{filePath}: liveSession is not true or false; ignored");
        return null;
    }

    private static Dictionary<string, bool>? ReadEnabledOverlay(JsonElement? element, string filePath, List<string> warnings)
    {
        if (ReadObject(element, "aircraftGeneratorsEnabled", filePath, warnings) is not { } value)
        {
            return null;
        }

        var overlay = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (JsonProperty entry in value.EnumerateObject())
        {
            if (entry.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                overlay[entry.Name] = entry.Value.GetBoolean();
            }
            else
            {
                Skip(warnings, $"{filePath}: aircraftGeneratorsEnabled '{entry.Name}' is not true or false; skipped");
            }
        }

        return overlay;
    }

    private static Dictionary<string, ScenarioSidecarAircraft>? ReadAircraft(JsonElement? element, string filePath, List<string> warnings)
    {
        if (ReadObject(element, "aircraft", filePath, warnings) is not { } value)
        {
            return null;
        }

        var aircraft = new Dictionary<string, ScenarioSidecarAircraft>(StringComparer.Ordinal);
        foreach (JsonProperty entry in value.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                Skip(warnings, $"{filePath}: aircraft '{entry.Name}' is not an object; skipped");
                continue;
            }

            string where = $"{filePath}: aircraft '{entry.Name}'";
            aircraft[entry.Name] = new ScenarioSidecarAircraft
            {
                YaatTaxiSeconds = ReadTaxiSeconds(entry.Value, where, warnings),
                YaatRpoNote = ReadRpoNote(entry.Value, where, warnings),
            };
        }

        return aircraft;
    }

    private static JsonElement? ReadObject(JsonElement? element, string key, string filePath, List<string> warnings)
    {
        if (Present(element) is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            return value;
        }

        Skip(warnings, $"{filePath}: {key} is not an object; ignored");
        return null;
    }

    private static int? ReadTaxiSeconds(JsonElement entry, string where, List<string> warnings)
    {
        if (FindField(entry, WorkingCopyExporter.AircraftTaxiSecondsKey) is not { } value)
        {
            return null;
        }

        if ((value.ValueKind == JsonValueKind.Number) && value.TryGetInt32(out int seconds))
        {
            return seconds;
        }

        Skip(warnings, $"{where}: {WorkingCopyExporter.AircraftTaxiSecondsKey} is not a whole number; skipped");
        return null;
    }

    private static string? ReadRpoNote(JsonElement entry, string where, List<string> warnings)
    {
        if (FindField(entry, WorkingCopyExporter.AircraftRpoNoteKey) is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        Skip(warnings, $"{where}: {WorkingCopyExporter.AircraftRpoNoteKey} is not a string; skipped");
        return null;
    }

    // The entry's field named key, matched case-insensitively as the rest of the file is; null when absent or JSON null.
    private static JsonElement? FindField(JsonElement entry, string key)
    {
        foreach (JsonProperty field in entry.EnumerateObject())
        {
            if (string.Equals(field.Name, key, StringComparison.OrdinalIgnoreCase))
            {
                return Present(field.Value);
            }
        }

        return null;
    }
}

/// <summary>The scenario parts read from one sidecar file; each is null when the file does not name it.</summary>
internal sealed record ScenarioSidecarParts
{
    public List<VfrArrivalGeneratorConfig>? VfrArrivalGenerators { get; init; }

    public List<OverflightGeneratorConfig>? OverflightGenerators { get; init; }

    public bool? LiveSession { get; init; }

    public Dictionary<string, bool>? AircraftGeneratorsEnabled { get; init; }

    public Dictionary<string, ScenarioSidecarAircraft>? Aircraft { get; init; }
}
