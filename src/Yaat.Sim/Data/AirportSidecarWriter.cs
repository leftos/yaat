using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Data;

/// <summary>The movement-area mark an author gives a taxiway name in the Airport Editor.</summary>
public enum MovementAreaMark
{
    /// <summary>No mark: the name is in neither sidecar list, so the inferred verdict decides.</summary>
    Inferred,

    /// <summary>The name is listed under <c>movementAreaTaxiways</c>.</summary>
    MovementArea,

    /// <summary>The name is listed under <c>nonMovementTaxilanes</c>.</summary>
    NonMovement,
}

/// <summary>How an <see cref="AirportSidecarWriter"/> write ended.</summary>
public enum SidecarWriteStatus
{
    /// <summary>The sidecar file was written.</summary>
    Written,

    /// <summary>The folder is not a YAAT source checkout; nothing was written.</summary>
    NotACheckout,

    /// <summary>The map's airport id is unknown; nothing was written.</summary>
    UnknownAirport,

    /// <summary>No sidecar holds the airport and its ARTCC is unknown, so no file can be created; nothing was written.</summary>
    UnknownArtcc,

    /// <summary>The airport has no sidecar and every mark is Inferred, so there is nothing to write.</summary>
    NothingToWrite,

    /// <summary>The sidecar already holds every mark; it was not rewritten.</summary>
    Unchanged,

    /// <summary>
    /// The sidecar file is not valid JSON, or spells a key the editor writes differently from it; it was left untouched.
    /// </summary>
    UnreadableSidecar,

    /// <summary>The file system refused a read or the write; the file was left as it was.</summary>
    Failed,
}

/// <summary>The outcome of an <see cref="AirportSidecarWriter"/> write.</summary>
/// <param name="Status">How the write ended.</param>
/// <param name="FilePath">The sidecar file written or refused, or null when none was chosen.</param>
/// <param name="Message">One line for the author: what was refused and why, or empty when written.</param>
public sealed record AirportSidecarWriteResult(SidecarWriteStatus Status, string? FilePath, string Message)
{
    /// <summary>Gets whether the file was written.</summary>
    public bool Written => Status == SidecarWriteStatus.Written;

    /// <summary>Gets the sidecar file relative to the checkout's root, with forward slashes, or null when none was chosen.</summary>
    public string? RelativePath { get; init; }

    /// <summary>
    /// Gets one line per touched name another sidecar of the airport still lists against the mark:
    /// "{name} is also listed in {file}, which still applies; edit it there."
    /// </summary>
    public IReadOnlyList<string> AlsoListed { get; init; } = [];
}

/// <summary>
/// Writes the Airport Editor's movement-area marks into an airport's sidecar in a YAAT source checkout, as a
/// minimal-diff text edit: only a touched top-level key whose entries change has its value replaced, a missing key is
/// appended at the end of the file's object, and every other key keeps its text and its place. The file is the airport's
/// sidecar that loads last (<see cref="AirportSidecarLoader.SidecarFilesInLoadOrder"/>; the last file wins), else a new
/// <c>{ARTCC}/Airports/{faa id}.json</c> holding only <c>airportId</c> and the touched keys. A name is never left in both
/// lists, and a name already in the list its mark names keeps its place. The file is checked to parse before it is
/// touched and replaced only through <see cref="AtomicTextFile"/> (UTF-8 without a byte order mark); the edited value is
/// written with the file's own line end, and the rest of its text is kept as it is.
/// </summary>
public static class AirportSidecarWriter
{
    /// <summary>The sidecar key listing taxiways treated as movement area.</summary>
    public const string MovementAreaKey = "movementAreaTaxiways";

    /// <summary>The sidecar key listing taxiways treated as non-movement ramp taxilanes.</summary>
    public const string NonMovementKey = "nonMovementTaxilanes";

    /// <summary>The refusal for a folder that is not a YAAT source checkout.</summary>
    public const string NotACheckoutMessage = "Write sidecar needs a YAAT source checkout. Choose one under Settings > Sidecar checkout folder.";

    private const string NameKey = "name";

    private static readonly ILogger Log = SimLog.CreateLogger("AirportSidecarWriter");

    private static readonly JsonSerializerOptions ValueOptions = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Writes <paramref name="marks"/> into the airport's sidecar in the checkout.</summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, needed only when no sidecar holds the airport yet; null when unknown.</param>
    /// <param name="marks">The touched names and their marks; a name not given keeps whatever entry the file has.</param>
    /// <returns>The outcome; nothing is written unless it is <see cref="SidecarWriteStatus.Written"/>.</returns>
    public static AirportSidecarWriteResult WriteMovementMarks(
        string? checkoutFolder,
        string? airportId,
        string? artccId,
        IReadOnlyDictionary<string, MovementAreaMark> marks
    )
    {
        ArgumentNullException.ThrowIfNull(marks);
        string? root = checkoutFolder?.Trim();
        try
        {
            (SidecarTarget? target, AirportSidecarWriteResult? refusal) = Resolve(root, airportId, artccId);
            if (target is null)
            {
                return refusal!;
            }

            AirportSidecarWriteResult result = File.Exists(target.Path) ? EditExisting(target, marks) : CreateNew(target, marks);
            return result with { RelativePath = target.RelativePath, AlsoListed = AlsoListed(target, marks) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string? path = (ex as SidecarFileException)?.Path ?? root;
            return Failure(path, ex);
        }
    }

    /// <summary>
    /// The marks the airport's sidecar in the checkout gives today: the file <see cref="WriteMovementMarks"/> would write,
    /// read with <see cref="AirportSidecarLoader.LoadFiles"/>; none when that file does not exist yet.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, or null when unknown.</param>
    /// <returns>
    /// Each listed name and its mark (a name in both lists is movement area), or null when the folder is no checkout, the
    /// file cannot be chosen, read or parsed.
    /// </returns>
    public static IReadOnlyDictionary<string, MovementAreaMark>? ReadMovementMarks(string? checkoutFolder, string? airportId, string? artccId)
    {
        try
        {
            if (Resolve(checkoutFolder?.Trim(), airportId, artccId).Target is not { } target)
            {
                return null;
            }

            var marks = new Dictionary<string, MovementAreaMark>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(target.Path))
            {
                return marks;
            }

            if (AirportSidecarLoader.LoadFiles([target.Path]).Airports is not [AirportSidecar sidecar])
            {
                return null;
            }

            AddMarks(marks, sidecar.NonMovementTaxilanes, MovementAreaMark.NonMovement);
            AddMarks(marks, sidecar.MovementAreaTaxiways, MovementAreaMark.MovementArea);
            return marks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Reading {Airport}'s sidecar marks from {Checkout} failed", airportId, checkoutFolder);
            }

            return null;
        }
    }

    private static void AddMarks(Dictionary<string, MovementAreaMark> marks, IReadOnlyList<string> names, MovementAreaMark mark)
    {
        foreach (string name in names)
        {
            marks[name] = mark;
        }
    }

    // The file a write goes to, or the refusal: no checkout, no airport, or no file and no ARTCC to create one in.
    private static (SidecarTarget? Target, AirportSidecarWriteResult? Refusal) Resolve(string? root, string? airportId, string? artccId)
    {
        YaatCheckoutCheck checkout = YaatCheckout.Validate(root);
        if ((checkout.ArtccsFolder is not { } artccs) || (root is null))
        {
            return (null, new AirportSidecarWriteResult(SidecarWriteStatus.NotACheckout, null, NotACheckoutMessage));
        }

        if (string.IsNullOrWhiteSpace(airportId))
        {
            const string NoAirport = "Write sidecar needs the map's airport: open the map from the vNAS cache, or from a file named for its airport.";
            return (null, new AirportSidecarWriteResult(SidecarWriteStatus.UnknownAirport, null, NoAirport));
        }

        string faaId = AirportLayoutDownloader.ToFaaCode(airportId.Trim().ToUpperInvariant());
        List<string> holders = [.. AirportSidecarLoader.SidecarFilesInLoadOrder(artccs).Where(file => HoldsAirport(file, faaId))];
        string? path = holders.LastOrDefault() ?? ConventionalPath(artccs, artccId, faaId);
        if (path is null)
        {
            string noArtcc = $"Write sidecar cannot tell which ARTCC {faaId} belongs to, so it cannot create the airport's sidecar.";
            return (null, new AirportSidecarWriteResult(SidecarWriteStatus.UnknownArtcc, null, noArtcc));
        }

        string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return (new SidecarTarget(root, path, relative, faaId, [.. holders.Where(file => file != path)]), null);
    }

    private static bool HoldsAirport(string file, string faaId)
    {
        string text = ReadText(file);
        try
        {
            string? id = JsonNode.Parse(text)?["airportId"]?.GetValue<string>();
            return (!string.IsNullOrWhiteSpace(id)) && (AirportLayoutDownloader.ToFaaCode(id.Trim().ToUpperInvariant()) == faaId);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            // A file that does not parse cannot be shown to hold the airport; the loader skips it too.
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Sidecar {File} does not parse; not considered for {Airport}", file, faaId);
            }

            return false;
        }
    }

    private static string ReadText(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SidecarFileException(path, ex);
        }
    }

    private static string? ConventionalPath(string artccsFolder, string? artccId, string faaId) =>
        string.IsNullOrWhiteSpace(artccId)
            ? null
            : Path.Combine(artccsFolder, artccId.Trim().ToUpperInvariant(), "Airports", faaId.ToLowerInvariant() + ".json");

    private static AirportSidecarWriteResult CreateNew(SidecarTarget target, IReadOnlyDictionary<string, MovementAreaMark> marks)
    {
        (List<JsonNode> movement, List<JsonNode> nonMovement) = Apply([], [], marks);
        if ((movement.Count == 0) && (nonMovement.Count == 0))
        {
            string nothing = $"No marks to write: {target.FaaId} has no sidecar and every mark is Inferred.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.NothingToWrite, target.Path, nothing);
        }

        var text = new StringBuilder();
        text.Append("{\n  \"airportId\": ").Append(JsonSerializer.Serialize(target.FaaId, ValueOptions));
        AppendKey(text, MovementAreaKey, movement);
        AppendKey(text, NonMovementKey, nonMovement);
        text.Append("\n}\n");
        return Save(target.Path, text.ToString());
    }

    private static void AppendKey(StringBuilder text, string key, List<JsonNode> entries)
    {
        if (entries.Count > 0)
        {
            text.Append(",\n  \"").Append(key).Append("\": ").Append(FormatValue(entries, "\n"));
        }
    }

    private static AirportSidecarWriteResult EditExisting(SidecarTarget target, IReadOnlyDictionary<string, MovementAreaMark> marks)
    {
        string path = target.Path;
        SidecarText parsed;
        try
        {
            parsed = SidecarText.Parse(ReadText(path));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            string unreadable = $"{path} is not valid JSON ({ex.Message}); it was left untouched. Fix it by hand, then write again.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.UnreadableSidecar, path, unreadable);
        }

        if (parsed.MisspelledKey() is { } misspelled)
        {
            string refused = $"{path} has the key {misspelled}; it was left untouched. Fix it by hand, then write again.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.UnreadableSidecar, path, refused);
        }

        (List<JsonNode> movement, List<JsonNode> nonMovement) = Apply(parsed.Entries(MovementAreaKey), parsed.Entries(NonMovementKey), marks);
        var values = new List<(string Key, string Value)>();
        AddChanged(values, parsed, MovementAreaKey, movement);
        AddChanged(values, parsed, NonMovementKey, nonMovement);
        if (values.Count == 0)
        {
            string unchanged = $"No changes to write: {target.RelativePath} already holds these marks.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.Unchanged, path, unchanged);
        }

        return Save(path, parsed.WithValues(values));
    }

    /// <summary>
    /// Adds the key's new value when its entries changed: the list, or an empty list for a key the file has and the
    /// marks emptied. An unchanged key, or an empty list for a key the file lacks, adds nothing, so its text stays.
    /// </summary>
    private static void AddChanged(List<(string Key, string Value)> values, SidecarText parsed, string key, List<JsonNode> after)
    {
        List<JsonNode> before = parsed.Entries(key);
        bool same = (before.Count == after.Count) && before.Zip(after).All(pair => JsonNode.DeepEquals(pair.First, pair.Second));
        if (same || ((after.Count == 0) && (!parsed.Has(key))))
        {
            return;
        }

        values.Add((key, after.Count > 0 ? FormatValue(after, parsed.NewLine) : "[]"));
    }

    /// <summary>The two lists after the marks: each touched name ends in the one its mark names, or in neither.</summary>
    private static (List<JsonNode> Movement, List<JsonNode> NonMovement) Apply(
        List<JsonNode> movement,
        List<JsonNode> nonMovement,
        IReadOnlyDictionary<string, MovementAreaMark> marks
    )
    {
        foreach ((string rawName, MovementAreaMark mark) in marks.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(rawName))
            {
                ApplyOne(movement, nonMovement, rawName.Trim().ToUpperInvariant(), mark);
            }
        }

        return (movement, nonMovement);
    }

    // A name already in the list its mark names stays where it is and only leaves the other list; otherwise it leaves
    // both, keeping its entry (and notes), and joins the end of the list its mark names.
    private static void ApplyOne(List<JsonNode> movement, List<JsonNode> nonMovement, string name, MovementAreaMark mark)
    {
        List<JsonNode>? into = mark switch
        {
            MovementAreaMark.MovementArea => movement,
            MovementAreaMark.NonMovement => nonMovement,
            _ => null,
        };
        if ((into is not null) && into.Exists(entry => IsNamed(entry, name)))
        {
            Take(ReferenceEquals(into, movement) ? nonMovement : movement, name);
            return;
        }

        JsonNode? fromMovement = Take(movement, name);
        JsonNode? fromNonMovement = Take(nonMovement, name);
        into?.Add(fromMovement ?? fromNonMovement ?? new JsonObject { [NameKey] = name });
    }

    /// <summary>Removes every entry named <paramref name="name"/> from <paramref name="entries"/> and returns the first.</summary>
    private static JsonNode? Take(List<JsonNode> entries, string name)
    {
        JsonNode? first = entries.Find(entry => IsNamed(entry, name));
        entries.RemoveAll(entry => IsNamed(entry, name));
        return first;
    }

    private static bool IsNamed(JsonNode entry, string name) => string.Equals(NameOf(entry), name, StringComparison.OrdinalIgnoreCase);

    private static string? NameOf(JsonNode entry) =>
        (entry is JsonObject obj) && (obj[NameKey] is JsonValue value) && value.TryGetValue(out string? name) ? name.Trim() : null;

    /// <summary>The list as the value of a top-level key: indented two spaces deeper than the key, with the given line end.</summary>
    private static string FormatValue(List<JsonNode> entries, string newLine)
    {
        var array = new JsonArray([.. entries.Select(entry => entry.DeepClone())]);
        return array.ToJsonString(ValueOptions).Replace("\n", newLine + "  ", StringComparison.Ordinal);
    }

    /// <summary>The line naming another sidecar of the airport that still lists a name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="file">The other sidecar, relative to the checkout's root.</param>
    /// <returns>"{name} is also listed in {file}, which still applies; edit it there."</returns>
    public static string AlsoListedLine(string name, string file) => $"{name} is also listed in {file}, which still applies; edit it there.";

    /// <summary>
    /// The airport's sidecars in the checkout other than the one <see cref="WriteMovementMarks"/> writes, by each name
    /// they list in either movement key: the catalog merges every file, so those entries apply whatever the target says.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, or null when unknown.</param>
    /// <returns>Each listed name and the files (relative to the checkout) listing it; empty when none or unreadable.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadOtherListings(string? checkoutFolder, string? airportId, string? artccId)
    {
        var listings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Resolve(checkoutFolder?.Trim(), airportId, artccId).Target is { } target)
            {
                foreach (string other in target.OtherHolders)
                {
                    AddListings(listings, target.Root, other);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Reading {Airport}'s other sidecars in {Checkout} failed", airportId, checkoutFolder);
            }
        }

        return listings.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static void AddListings(Dictionary<string, List<string>> listings, string root, string file)
    {
        if (AirportSidecarLoader.LoadFiles([file]).Airports is not [AirportSidecar sidecar])
        {
            return;
        }

        string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        foreach (string name in sidecar.MovementAreaTaxiways.Concat(sidecar.NonMovementTaxilanes).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!listings.TryGetValue(name, out List<string>? files))
            {
                files = [];
                listings[name] = files;
            }

            files.Add(relative);
        }
    }

    // One line per touched name another sidecar of the airport still lists in a list the mark does not name: the catalog
    // merges every file, so that entry still applies.
    private static List<string> AlsoListed(SidecarTarget target, IReadOnlyDictionary<string, MovementAreaMark> marks)
    {
        var lines = new List<string>();
        foreach (string other in target.OtherHolders)
        {
            if (AirportSidecarLoader.LoadFiles([other]).Airports is not [AirportSidecar sidecar])
            {
                continue;
            }

            string relative = Path.GetRelativePath(target.Root, other).Replace('\\', '/');
            foreach ((string name, MovementAreaMark mark) in marks.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (ListsAgainst(sidecar, name.Trim(), mark))
                {
                    lines.Add(AlsoListedLine(name.Trim().ToUpperInvariant(), relative));
                }
            }
        }

        return lines;
    }

    private static bool ListsAgainst(AirportSidecar sidecar, string name, MovementAreaMark mark) =>
        ((mark != MovementAreaMark.MovementArea) && sidecar.MovementAreaTaxiways.Contains(name, StringComparer.OrdinalIgnoreCase))
        || ((mark != MovementAreaMark.NonMovement) && sidecar.NonMovementTaxilanes.Contains(name, StringComparer.OrdinalIgnoreCase));

    private static AirportSidecarWriteResult Save(string path, string text)
    {
        try
        {
            AtomicTextFile.WriteAllText(path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(path, ex);
        }

        return new AirportSidecarWriteResult(SidecarWriteStatus.Written, path, "");
    }

    private static AirportSidecarWriteResult Failure(string? path, Exception ex)
    {
        if (Log.IsEnabled(LogLevel.Warning))
        {
            Log.LogWarning(ex, "Writing the sidecar {Path} failed", path);
        }

        return new AirportSidecarWriteResult(SidecarWriteStatus.Failed, path, $"Writing {path} failed: {ex.Message}");
    }

    /// <summary>The file a write goes to, and the airport's other sidecars in the checkout.</summary>
    private sealed record SidecarTarget(string Root, string Path, string RelativePath, string FaaId, IReadOnlyList<string> OtherHolders);

    /// <summary>A read of one sidecar file failed; carries the file.</summary>
    private sealed class SidecarFileException(string path, Exception inner) : IOException(inner.Message, inner)
    {
        public string Path { get; } = path;
    }

    /// <summary>A sidecar's text with the spans of its top-level keys' values, for a splice that keeps everything else.</summary>
    private sealed class SidecarText
    {
        private static readonly string[] WrittenKeys = [MovementAreaKey, NonMovementKey];

        private static readonly JsonDocumentOptions StrictDocument = new() { AllowDuplicateProperties = false };

        private readonly string _text;
        private readonly JsonObject _root;
        private readonly Dictionary<string, (int Start, int End)> _valueSpans;
        private readonly int _lastValueEnd;

        private SidecarText(string text, JsonObject root, Dictionary<string, (int Start, int End)> valueSpans, int lastValueEnd)
        {
            _text = text;
            _root = root;
            _valueSpans = valueSpans;
            _lastValueEnd = lastValueEnd;
            NewLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        }

        /// <summary>Gets the file's line end: CRLF when its text holds one, else LF.</summary>
        public string NewLine { get; }

        /// <summary>Parses strict JSON (no comments, no trailing commas) whose root is an object.</summary>
        /// <exception cref="JsonException">The text is not valid JSON.</exception>
        /// <exception cref="InvalidOperationException">The root is not an object.</exception>
        /// <exception cref="ArgumentException">The root holds a key twice.</exception>
        public static SidecarText Parse(string text)
        {
            JsonObject root = JsonNode.Parse(text, null, StrictDocument)?.AsObject() ?? throw new InvalidOperationException("The file holds null.");
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            var spans = new Dictionary<string, (int Start, int End)>(StringComparer.Ordinal);
            var reader = new Utf8JsonReader(utf8);
            reader.Read();
            int lastValueEnd = (int)reader.BytesConsumed;
            while (reader.Read() && (reader.TokenType == JsonTokenType.PropertyName))
            {
                string name = reader.GetString() ?? "";
                reader.Read();
                int start = (int)reader.TokenStartIndex;
                reader.Skip();
                lastValueEnd = (int)reader.BytesConsumed;
                spans[name] = (CharIndex(utf8, start), CharIndex(utf8, lastValueEnd));
            }

            return new SidecarText(text, root, spans, CharIndex(utf8, lastValueEnd));
        }

        /// <summary>
        /// A key the loader reads case-insensitively but this writer matches exactly, spelled otherwise: a top-level
        /// movement key, or an entry's <c>name</c>; null when every one is spelled as written.
        /// </summary>
        public string? MisspelledKey()
        {
            foreach (string key in _valueSpans.Keys)
            {
                if (WrittenKeys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase) && (k != key)) is { } expected)
                {
                    return $"{key} where the editor writes {expected}";
                }
            }

            foreach (string key in WrittenKeys)
            {
                string? entryKey = Entries(key).OfType<JsonObject>().SelectMany(e => e.Select(p => p.Key)).FirstOrDefault(IsMisspelledName);
                if (entryKey is not null)
                {
                    return $"{entryKey} in {key} where the editor writes {NameKey}";
                }
            }

            return null;
        }

        /// <summary>A copy of the key's entries, or an empty list when the file has no such key.</summary>
        public List<JsonNode> Entries(string key) =>
            _root[key] is JsonArray array ? [.. array.Where(node => node is not null).Select(node => node!.DeepClone())] : [];

        /// <summary>Whether the file has the top-level key.</summary>
        public bool Has(string key) => _valueSpans.ContainsKey(key);

        /// <summary>The text with each key's value replaced, or the key appended after the last one when the file lacks it.</summary>
        public string WithValues(IReadOnlyList<(string Key, string Value)> values)
        {
            var replacements = new List<(int Start, int End, string Text)>();
            var appended = new StringBuilder();
            foreach ((string key, string value) in values)
            {
                if (_valueSpans.TryGetValue(key, out (int Start, int End) span))
                {
                    replacements.Add((span.Start, span.End, value));
                    continue;
                }

                string comma = ((_valueSpans.Count > 0) || (appended.Length > 0)) ? "," : "";
                appended.Append(comma).Append(NewLine).Append("  \"").Append(key).Append("\": ").Append(value);
            }

            var result = new StringBuilder(_text);
            result.Insert(_lastValueEnd, appended.ToString());
            foreach ((int start, int end, string text) in replacements.OrderByDescending(r => r.Start))
            {
                result.Remove(start, end - start).Insert(start, text);
            }

            return result.ToString();
        }

        private static bool IsMisspelledName(string key) => key.Equals(NameKey, StringComparison.OrdinalIgnoreCase) && (key != NameKey);

        private static int CharIndex(byte[] utf8, int byteIndex) => Encoding.UTF8.GetCharCount(utf8, 0, byteIndex);
    }
}
