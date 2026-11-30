using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Authoring.Gates;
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
    /// The sidecar file is not valid JSON, spells a key the editor writes differently from it, or holds a <c>parkingAreas</c>
    /// value that is not a list; it was left untouched.
    /// </summary>
    UnreadableSidecar,

    /// <summary>An area edit was refused; nothing was written.</summary>
    RefusedEdit,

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
/// The state the Airport Editor gives one sidecar <c>parkingAreas</c> entry, as <see cref="AirportSidecarWriter.WriteSidecar"/>
/// writes it: the area's name as typed, its stands as written, its airline codes (empty writes no <c>airlines</c> key), and
/// its largest design group (null, "Estimate", writes no <c>maxAdg</c> key). No stand deletes the entry.
/// </summary>
/// <param name="Name">The area as typed, e.g. <c>"Terminal 1"</c>; matched to other areas by <see cref="Compact"/>.</param>
/// <param name="Stands">The stand names and patterns, as written into <c>stands</c>.</param>
/// <param name="Airlines">The three-letter ICAO airline codes, as written into <c>airlines</c>.</param>
/// <param name="MaxAdg">The largest design group, or null for the layout's estimate.</param>
public sealed record ParkingAreaState(string Name, IReadOnlyList<string> Stands, IReadOnlyList<string> Airlines, AirplaneDesignGroup? MaxAdg)
{
    /// <summary>Gets whether the area carries <c>{n}</c>, the number a remark gives.</summary>
    public bool UsesNumber => Name.Contains("{n}", StringComparison.OrdinalIgnoreCase);

    /// <summary>An area name as the loader matches it: whitespace removed, upper-cased.</summary>
    /// <param name="name">The name, or null.</param>
    /// <returns>The compacted name; empty for null or blank.</returns>
    public static string Compact(string? name) => string.Concat((name ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    /// <summary>The alias the loader would read from this state once written.</summary>
    /// <returns>The alias: the compacted area, the stands trimmed and upper-cased, the airlines upper-cased.</returns>
    public ParkingAreaAlias ToAlias() =>
        new(Compact(Name), [.. Stands.Select(s => s.Trim().ToUpperInvariant())], null)
        {
            MaxAdg = MaxAdg,
            Airlines = [.. Airlines.Select(a => a.Trim().ToUpperInvariant())],
        };
}

/// <summary>One edit of a <c>parkingAreas</c> entry: the entry the target file names <paramref name="Area"/> takes the new state.</summary>
/// <param name="Area">
/// The area as the file names it, matched by <see cref="ParkingAreaState.Compact"/>; null for a new area, appended under the
/// state's name. An Area the file no longer has is appended the same way. A new area named as a live entry is refused;
/// otherwise one with no stand writes nothing.
/// </param>
/// <param name="State">The entry's new state; no stand deletes it.</param>
public sealed record ParkingAreaEdit(string? Area, ParkingAreaState State);

/// <summary>One <c>parkingAreas</c> entry of an airport's sidecar file, as written there, for the Airport Editor's Gate area panel.</summary>
/// <param name="Area">The area as written (the loader's compacted form when read from the loaded catalog).</param>
/// <param name="Stands">The stand names and patterns as written.</param>
/// <param name="Airlines">The airline codes as the loader reads them (as written for an entry the loader skips).</param>
/// <param name="MaxAdg">The design group as the loader reads it, or null.</param>
/// <param name="File">The file, relative to the checkout's root; null when read from the loaded catalog.</param>
public sealed record SidecarParkingArea(
    string Area,
    IReadOnlyList<string> Stands,
    IReadOnlyList<string> Airlines,
    AirplaneDesignGroup? MaxAdg,
    string? File
)
{
    /// <summary>Gets the alias the loader reads from the entry, or null when the loader skips it as invalid.</summary>
    public ParkingAreaAlias? Alias { get; init; }

    /// <summary>Gets whether the loader skips the entry as invalid; it is kept in the file byte for byte and not shown.</summary>
    public bool Skipped => Alias is null;

    /// <summary>Gets whether the area carries <c>{n}</c>, the number a remark gives.</summary>
    public bool UsesNumber => Area.Contains("{n}", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets whether any stand is a pattern (<see cref="IsPattern"/>).</summary>
    public bool HasPattern => Stands.Any(IsPattern);

    /// <summary>Whether a stand entry is a pattern rather than one exact name: it holds <c>*</c> or <c>{n}</c>.</summary>
    /// <param name="stand">The stand entry.</param>
    /// <returns>True for a pattern.</returns>
    public static bool IsPattern(string stand) => stand.Contains('*') || stand.Contains("{n}", StringComparison.OrdinalIgnoreCase);
}

/// <summary>An airport's parking areas as its sidecars in a checkout write them, for the Airport Editor's Gate area panel.</summary>
/// <param name="File">The file <see cref="AirportSidecarWriter.WriteSidecar"/> writes, relative to the checkout; null from the catalog.</param>
/// <param name="Target">That file's entries in file order, skipped ones included.</param>
/// <param name="Others">The airport's other sidecar files' entries, in load order (each loads, and matches, first).</param>
/// <param name="NonGateParking">The stands every sidecar file of the airport lists under <c>nonGateParking</c>.</param>
/// <param name="FromCatalog">Whether these were read from the loaded catalog because no checkout file could be read.</param>
public sealed record SidecarParkingAreas(
    string? File,
    IReadOnlyList<SidecarParkingArea> Target,
    IReadOnlyList<SidecarParkingArea> Others,
    IReadOnlySet<string> NonGateParking,
    bool FromCatalog
);

/// <summary>
/// Writes the Airport Editor's movement-area marks and gate areas into an airport's sidecar in a YAAT source checkout, as a
/// minimal-diff text edit: only a touched top-level key whose entries change has its value replaced, a missing key is
/// appended at the end of the file's object, and every other key keeps its text and its place. The file is the airport's
/// sidecar that loads last (<see cref="AirportSidecarLoader.SidecarFilesInLoadOrder"/>; the last file wins), else a new
/// <c>{ARTCC}/Airports/{faa id}.json</c> holding only <c>airportId</c> and the touched keys. A name is never left in both
/// lists, and a name already in the list its mark names keeps its place. The file is checked to parse before it is
/// touched and replaced only through <see cref="AtomicTextFile"/> (UTF-8 without a byte order mark); the edited value is
/// written with the file's own line end, and the rest of its text is kept as it is. A <c>parkingAreas</c> edit splices
/// per entry: a touched entry is re-serialized alone (its string lists on one line, its other keys kept), a new one is
/// appended, an emptied one deleted, and every other entry keeps its bytes.
/// </summary>
public static class AirportSidecarWriter
{
    /// <summary>The sidecar key listing taxiways treated as movement area.</summary>
    public const string MovementAreaKey = "movementAreaTaxiways";

    /// <summary>The sidecar key listing taxiways treated as non-movement ramp taxilanes.</summary>
    public const string NonMovementKey = "nonMovementTaxilanes";

    /// <summary>The sidecar key listing parking areas.</summary>
    public const string ParkingAreasKey = "parkingAreas";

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
    ) => WriteSidecar(checkoutFolder, airportId, artccId, marks, []);

    /// <summary>
    /// Writes <paramref name="marks"/> and <paramref name="areaEdits"/> into the airport's sidecar in the checkout, in one
    /// atomic save of one file.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, needed only when no sidecar holds the airport yet; null when unknown.</param>
    /// <param name="marks">The touched names and their marks; a name not given keeps whatever entry the file has.</param>
    /// <param name="areaEdits">The touched parking areas, applied in order; an area not given keeps its entry's bytes.</param>
    /// <returns>The outcome; nothing is written unless it is <see cref="SidecarWriteStatus.Written"/>.</returns>
    public static AirportSidecarWriteResult WriteSidecar(
        string? checkoutFolder,
        string? airportId,
        string? artccId,
        IReadOnlyDictionary<string, MovementAreaMark> marks,
        IReadOnlyList<ParkingAreaEdit> areaEdits
    )
    {
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(areaEdits);
        string? root = checkoutFolder?.Trim();
        try
        {
            (SidecarTarget? target, AirportSidecarWriteResult? refusal) = Resolve(root, airportId, artccId);
            if (target is null)
            {
                return refusal!;
            }

            AirportSidecarWriteResult result = File.Exists(target.Path)
                ? EditExisting(target, marks, areaEdits)
                : CreateNew(target, marks, areaEdits);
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

    /// <summary>
    /// The airport's parking areas as its sidecars in the checkout write them: the entries of the file
    /// <see cref="WriteSidecar"/> would write (none when it does not exist yet), the other sidecar files' entries in load
    /// order, and every file's <c>nonGateParking</c>. Falls back to <paramref name="catalog"/> when the folder is no checkout,
    /// the airport cannot be resolved, or the file cannot be read or parsed.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, or null when unknown.</param>
    /// <param name="catalog">The app's loaded sidecars, read when the checkout cannot be.</param>
    /// <returns>The areas; <see cref="SidecarParkingAreas.FromCatalog"/> says which source they came from.</returns>
    public static SidecarParkingAreas ReadParkingAreas(string? checkoutFolder, string? airportId, string? artccId, AirportSidecarCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        try
        {
            if (Resolve(checkoutFolder?.Trim(), airportId, artccId).Target is not { } target)
            {
                return CatalogAreas(catalog, airportId);
            }

            var nonGate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var others = new List<SidecarParkingArea>();
            foreach (string other in target.OtherHolders)
            {
                AddFileAreas(others, nonGate, target.Root, other);
            }

            var own = new List<SidecarParkingArea>();
            if (File.Exists(target.Path))
            {
                AddFileAreas(own, nonGate, target.Root, target.Path);
            }

            return new SidecarParkingAreas(target.RelativePath, own, others, nonGate, FromCatalog: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Reading {Airport}'s parking areas from {Checkout} failed; using the loaded sidecars", airportId, checkoutFolder);
            }

            return CatalogAreas(catalog, airportId);
        }
    }

    private static SidecarParkingAreas CatalogAreas(AirportSidecarCatalog catalog, string? airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return new SidecarParkingAreas(null, [], [], new HashSet<string>(StringComparer.OrdinalIgnoreCase), FromCatalog: true);
        }

        string id = airportId.Trim();
        List<SidecarParkingArea> areas =
        [
            .. catalog
                .GetParkingAreas(id)
                .Select(alias => new SidecarParkingArea(alias.Area, alias.Stands, alias.Airlines, alias.MaxAdg, null) { Alias = alias }),
        ];
        var nonGate = new HashSet<string>(catalog.GetNonGateParking(id), StringComparer.OrdinalIgnoreCase);
        return new SidecarParkingAreas(null, areas, [], nonGate, FromCatalog: true);
    }

    // One file's parkingAreas entries as written, each with the alias the loader reads from it, and its nonGateParking.
    private static void AddFileAreas(List<SidecarParkingArea> areas, HashSet<string> nonGate, string root, string file)
    {
        if (AirportSidecarLoader.LoadFiles([file]).Airports is [AirportSidecar sidecar])
        {
            nonGate.UnionWith(sidecar.NonGateParking);
        }

        List<JsonNode?> entries = JsonNode.Parse(ReadText(file))?[ParkingAreasKey] is JsonArray array ? [.. array] : [];
        ParkingAreaAlias?[] aliases = LoaderAliases(file, entries).Aliases;
        string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i] as JsonObject;
            ParkingAreaAlias? alias = aliases[i];
            List<string> stands = Strings(entry?["stands"]) ?? [];
            IReadOnlyList<string> airlines = alias?.Airlines ?? Strings(entry?["airlines"]) ?? [];
            areas.Add(new SidecarParkingArea(AreaOf(entry) ?? "", stands, airlines, alias?.MaxAdg, relative) { Alias = alias });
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

    private static AirportSidecarWriteResult CreateNew(
        SidecarTarget target,
        IReadOnlyDictionary<string, MovementAreaMark> marks,
        IReadOnlyList<ParkingAreaEdit> areaEdits
    )
    {
        (List<JsonNode> movement, List<JsonNode> nonMovement) = Apply([], [], marks);
        (string? areas, string? refusal) = AreaSplice.Apply(null, [], areaEdits, target.RelativePath);
        if (refusal is not null)
        {
            return new AirportSidecarWriteResult(SidecarWriteStatus.RefusedEdit, target.Path, refusal);
        }

        if ((movement.Count == 0) && (nonMovement.Count == 0) && (areas is null))
        {
            string nothing =
                areaEdits.Count == 0
                    ? $"No marks to write: {target.FaaId} has no sidecar and every mark is Inferred."
                    : $"Nothing to write: {target.FaaId} has no sidecar, every mark is Inferred and no gate area has a stand.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.NothingToWrite, target.Path, nothing);
        }

        var text = new StringBuilder();
        text.Append("{\n  \"airportId\": ").Append(JsonSerializer.Serialize(target.FaaId, ValueOptions));
        AppendKey(text, MovementAreaKey, movement);
        AppendKey(text, NonMovementKey, nonMovement);
        if (areas is not null)
        {
            text.Append(",\n  \"").Append(ParkingAreasKey).Append("\": ").Append(areas);
        }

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

    private static AirportSidecarWriteResult EditExisting(
        SidecarTarget target,
        IReadOnlyDictionary<string, MovementAreaMark> marks,
        IReadOnlyList<ParkingAreaEdit> areaEdits
    )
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

        if (parsed.MisspelledKey(areaEdits.Count > 0) is { } misspelled)
        {
            string refused = $"{path} has the key {misspelled}; it was left untouched. Fix it by hand, then write again.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.UnreadableSidecar, path, refused);
        }

        (List<JsonNode> movement, List<JsonNode> nonMovement) = Apply(parsed.Entries(MovementAreaKey), parsed.Entries(NonMovementKey), marks);
        var values = new List<(string Key, string Value)>();
        AddChanged(values, parsed, MovementAreaKey, movement);
        AddChanged(values, parsed, NonMovementKey, nonMovement);
        if (AddAreas(values, parsed, target, areaEdits) is { } areaRefusal)
        {
            return areaRefusal;
        }

        if (values.Count == 0)
        {
            string held = areaEdits.Count == 0 ? "these marks" : "these marks and gate areas";
            string unchanged = $"No changes to write: {target.RelativePath} already holds {held}.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.Unchanged, path, unchanged);
        }

        return Save(path, parsed.WithValues(values));
    }

    /// <summary>
    /// Adds the new <c>parkingAreas</c> value when the edits change it, or returns the refusal: unreadable for a value that
    /// is not a list, a refused edit otherwise; no edit adds nothing.
    /// </summary>
    private static AirportSidecarWriteResult? AddAreas(
        List<(string Key, string Value)> values,
        SidecarText parsed,
        SidecarTarget target,
        IReadOnlyList<ParkingAreaEdit> areaEdits
    )
    {
        if (areaEdits.Count == 0)
        {
            return null;
        }

        if (parsed.Has(ParkingAreasKey) && (parsed.AreaNodes() is null))
        {
            string notAList = $"{target.RelativePath} has a {ParkingAreasKey} value that is not a list; it was left untouched.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.UnreadableSidecar, target.Path, notAList + " Fix it by hand, then write again.");
        }

        (ParkingAreaAlias?[] loaded, bool matched) = LoaderAliases(target.Path, parsed.AreaNodes() ?? []);
        string? refusal = matched ? null : GateAreaRules.LoaderMismatchRefusal(target.RelativePath);
        if (refusal is null)
        {
            (string? areas, refusal) = AreaSplice.Apply(parsed, loaded, areaEdits, target.RelativePath);
            if (areas is not null)
            {
                values.Add((ParkingAreasKey, areas));
            }
        }

        return refusal is null ? null : new AirportSidecarWriteResult(SidecarWriteStatus.RefusedEdit, target.Path, refusal);
    }

    /// <summary>
    /// The alias the loader reads from each <c>parkingAreas</c> entry of the file (<see cref="PairWithLoader"/>), with a
    /// warning logged when the loader rejects the whole file or when some area the loader reads matched no entry.
    /// </summary>
    private static (ParkingAreaAlias?[] Aliases, bool Matched) LoaderAliases(string path, List<JsonNode?> entries)
    {
        AirportSidecarLoadResult load = AirportSidecarLoader.LoadFiles([path]);
        if (load.Airports is not [AirportSidecar sidecar])
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(
                    "{File}: the loader rejected the file, so its parkingAreas entries could not be paired: {Warnings}",
                    path,
                    string.Join(" ", load.Warnings)
                );
            }

            return (new ParkingAreaAlias?[entries.Count], false);
        }

        IReadOnlyList<ParkingAreaAlias> loaded = sidecar.ParkingAreas;
        (ParkingAreaAlias?[] aliases, bool matched) = PairWithLoader(entries, loaded);
        if ((!matched) && Log.IsEnabled(LogLevel.Warning))
        {
            int paired = aliases.Count(a => a is not null);
            Log.LogWarning(
                "{File}: only {Paired} of the {Loaded} parking areas the loader reads matched its parkingAreas entries",
                path,
                paired,
                loaded.Count
            );
        }

        return (aliases, matched);
    }

    /// <summary>
    /// The alias the loader read from each <c>parkingAreas</c> entry, or null for an entry it skips: the loader's areas are
    /// the valid entries in file order, so each is matched to the next entry its area and stands equal. Matched is false
    /// when some of the loader's areas matched no entry, so the pairing cannot be trusted.
    /// </summary>
    /// <param name="entries">The file's <c>parkingAreas</c> entries as written.</param>
    /// <param name="loaded">The areas the loader read from the same file, in its order.</param>
    /// <returns>Each entry's alias, and whether every loaded area was paired.</returns>
    internal static (ParkingAreaAlias?[] Aliases, bool Matched) PairWithLoader(List<JsonNode?> entries, IReadOnlyList<ParkingAreaAlias> loaded)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(loaded);
        var aliases = new ParkingAreaAlias?[entries.Count];
        int next = 0;
        for (int i = 0; (i < entries.Count) && (next < loaded.Count); i++)
        {
            if ((Normalized(entries[i]) is { } entry) && (entry.Area == loaded[next].Area) && entry.Stands.SequenceEqual(loaded[next].Stands))
            {
                aliases[i] = loaded[next++];
            }
        }

        return (aliases, next == loaded.Count);
    }

    /// <summary>An entry's area and stands normalized as the loader normalizes them, or null when they are not strings.</summary>
    private static (string Area, List<string> Stands)? Normalized(JsonNode? entry)
    {
        if ((entry is not JsonObject obj) || (Strings(obj["stands"]) is not { } stands))
        {
            return null;
        }

        return (ParkingAreaState.Compact(AreaOf(obj)), [.. stands.Select(s => s.Trim().ToUpperInvariant())]);
    }

    /// <summary>A list of strings, empty for no node, or null when the node is not a list of strings.</summary>
    private static List<string>? Strings(JsonNode? node)
    {
        if (node is null)
        {
            return [];
        }

        if (node is not JsonArray array)
        {
            return null;
        }

        var strings = new List<string>();
        foreach (JsonNode? item in array)
        {
            if ((item is not JsonValue value) || !value.TryGetValue(out string? text))
            {
                return null;
            }

            strings.Add(text);
        }

        return strings;
    }

    private static string? AreaOf(JsonObject? entry) => ((entry?["area"] is JsonValue value) && value.TryGetValue(out string? area)) ? area : null;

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

    /// <summary>
    /// The <c>parkingAreas</c> value after a list of area edits, spliced per entry: an untouched entry keeps its bytes and its
    /// separators, a touched one is re-serialized alone at the list's indent, a new one is appended, an emptied one deleted.
    /// An entry the loader skips is never matched, and a new or renamed area of its name is refused.
    /// </summary>
    private static class AreaSplice
    {
        private const string FreshIndent = "    ";

        /// <summary>The new value, or null when the edits leave the list as it is; or why the edits are refused.</summary>
        public static (string? Value, string? Refusal) Apply(
            SidecarText? parsed,
            ParkingAreaAlias?[] loaded,
            IReadOnlyList<ParkingAreaEdit> edits,
            string file
        )
        {
            List<JsonNode?> nodes = parsed?.AreaNodes() ?? [];
            var slots = new List<AreaSlot>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var entry = nodes[i] as JsonObject;
                slots.Add(new AreaSlot(i, entry, entry?.DeepClone().AsObject(), (i < loaded.Length) && (loaded[i] is not null)));
            }

            foreach (ParkingAreaEdit edit in edits)
            {
                if (ApplyEdit(slots, edit, file) is { } refusal)
                {
                    return (null, refusal);
                }
            }

            return (Render(parsed, slots), null);
        }

        private static string? ApplyEdit(List<AreaSlot> slots, ParkingAreaEdit edit, string file)
        {
            ParkingAreaState state = edit.State;
            string newKey = ParkingAreaState.Compact(state.Name);
            AreaSlot? slot = edit.Area is null ? null : slots.Find(s => s.Live && (s.Key == ParkingAreaState.Compact(edit.Area)));
            if ((slot is null) && slots.Exists(s => s.Live && (s.Key == newKey)))
            {
                return GateAreaRules.AreaExistsRefusal(state.Name, file);
            }

            if (state.Stands.Count == 0)
            {
                slot?.Deleted = true;

                return null;
            }

            if (Refusal(slots, slot, state, file) is { } refusal)
            {
                return refusal;
            }

            if (slot is null)
            {
                var entry = new JsonObject();
                Update(entry, state);
                slots.Add(new AreaSlot(-1, null, entry, valid: true));
            }
            else
            {
                Update(slot.Node!, state);
            }

            return null;
        }

        private static string? Refusal(List<AreaSlot> slots, AreaSlot? slot, ParkingAreaState state, string file)
        {
            string newKey = ParkingAreaState.Compact(state.Name);
            if (newKey.Length == 0)
            {
                return GateAreaRules.EmptyNameRefusal;
            }

            bool newOrRenamed = (slot is null) || (slot.Key != newKey);
            if (newOrRenamed && (slots.Find(s => (!s.Valid) && (s.Key == newKey)) is { } invalid))
            {
                return GateAreaRules.InvalidEntryRefusal(file, AreaOf(invalid.Node) ?? state.Name);
            }

            return slots.Exists(s => s.Live && (s != slot) && (s.Key == newKey)) ? GateAreaRules.AreaExistsRefusal(state.Name, file) : null;
        }

        // The keys the editor owns, in the shipped order for a new entry; an existing key keeps its place.
        private static void Update(JsonObject entry, ParkingAreaState state)
        {
            entry["area"] = state.Name;
            entry["stands"] = StringArray(state.Stands);
            SetOrRemove(entry, "maxAdg", state.MaxAdg is { } group ? JsonValue.Create(group.ToString()) : null);
            SetOrRemove(entry, "airlines", state.Airlines.Count > 0 ? StringArray(state.Airlines) : null);
        }

        private static JsonArray StringArray(IReadOnlyList<string> strings) => new([.. strings.Select(s => JsonValue.Create(s))]);

        private static void SetOrRemove(JsonObject entry, string key, JsonNode? value)
        {
            if (value is null)
            {
                entry.Remove(key);
            }
            else
            {
                entry[key] = value;
            }
        }

        private static string? Render(SidecarText? parsed, List<AreaSlot> slots)
        {
            if (!slots.Exists(s => s.Changed))
            {
                return null;
            }

            List<AreaSlot> remaining = [.. slots.Where(s => !s.Deleted)];
            if (remaining.Count == 0)
            {
                return parsed?.Has(ParkingAreasKey) == true ? "[]" : null;
            }

            if ((parsed is null) || (parsed.AreaSpans.Count == 0))
            {
                string nl = parsed?.NewLine ?? "\n";
                string separator = "," + nl + FreshIndent;
                return "[" + nl + FreshIndent + string.Join(separator, remaining.Select(s => Serialize(s.Node!, FreshIndent, nl))) + nl + "  ]";
            }

            return Splice(parsed, remaining);
        }

        private static string Splice(SidecarText parsed, List<AreaSlot> remaining)
        {
            string text = parsed.Text;
            List<(int Start, int End)> spans = parsed.AreaSpans;
            (int start, int end) = parsed.ValueSpan(ParkingAreasKey);
            string leading = text[(start + 1)..spans[0].Start];
            string indent = IndentBefore(text, spans[0].Start);
            string fallback = spans.Count > 1 ? Separator(text, spans, 1) : (leading.Contains('\n') ? "," + leading : ", ");
            StringBuilder value = new StringBuilder("[").Append(leading);
            for (int i = 0; i < remaining.Count; i++)
            {
                AreaSlot slot = remaining[i];
                if (i > 0)
                {
                    value.Append(slot.Index > 0 ? Separator(text, spans, slot.Index) : fallback);
                }

                value.Append(slot.Changed ? Serialize(slot.Node!, indent, parsed.NewLine) : text[spans[slot.Index].Start..spans[slot.Index].End]);
            }

            return value.Append(text[spans[^1].End..(end - 1)]).Append(']').ToString();
        }

        private static string Separator(string text, List<(int Start, int End)> spans, int index) => text[spans[index - 1].End..spans[index].Start];

        // The whitespace that starts the element's line, or the fresh indent when the element does not start its line.
        private static string IndentBefore(string text, int position)
        {
            int lineStart = text.LastIndexOf('\n', position - 1) + 1;
            string lead = text[lineStart..position];
            return (lineStart > 0) && lead.All(c => c is ' ' or '\t') ? lead : FreshIndent;
        }

        // One entry as an indented object, each list of strings on one line.
        private static string Serialize(JsonObject entry, string indent, string newLine)
        {
            if (entry.Count == 0)
            {
                return "{}";
            }

            string inner = indent + "  ";
            IEnumerable<string> keys = entry.Select(p =>
                inner + JsonSerializer.Serialize(p.Key, ValueOptions) + ": " + ValueText(p.Value, inner, newLine)
            );
            return "{" + newLine + string.Join("," + newLine, keys) + newLine + indent + "}";
        }

        private static string ValueText(JsonNode? value, string inner, string newLine)
        {
            if (value is null)
            {
                return "null";
            }

            if ((value is JsonArray) && (Strings(value) is { } strings))
            {
                return "[" + string.Join(", ", strings.Select(s => JsonSerializer.Serialize(s, ValueOptions))) + "]";
            }

            return value.ToJsonString(ValueOptions).Replace("\n", newLine + inner, StringComparison.Ordinal);
        }

        /// <summary>One <c>parkingAreas</c> element: its place in the file (-1 when new), its text before and after the edits.</summary>
        private sealed class AreaSlot(int index, JsonObject? original, JsonObject? node, bool valid)
        {
            public int Index { get; } = index;

            public JsonObject? Node { get; } = node;

            /// <summary>Gets whether the loader reads the entry; one it skips is never matched or changed.</summary>
            public bool Valid { get; } = valid;

            public bool Deleted { get; set; }

            public string Key => ParkingAreaState.Compact(AreaOf(Node));

            public bool Live => Valid && !Deleted;

            public bool Changed => Deleted || (Index < 0) || !JsonNode.DeepEquals(original, Node);
        }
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

        private static readonly string[] AreaEntryKeys = ["area", "stands", "maxAdg", "airlines"];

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

        /// <summary>Gets the file's text.</summary>
        public string Text => _text;

        /// <summary>Gets the spans of the <c>parkingAreas</c> list's elements, in order; empty without the key or a list.</summary>
        public List<(int Start, int End)> AreaSpans { get; } = [];

        /// <summary>The span of a top-level key's value.</summary>
        public (int Start, int End) ValueSpan(string key) => _valueSpans[key];

        /// <summary>A copy of the <c>parkingAreas</c> list's elements (nulls kept), empty without the key, or null when it is no list.</summary>
        public List<JsonNode?>? AreaNodes() =>
            _root[ParkingAreasKey] switch
            {
                JsonArray array => [.. array.Select(node => node?.DeepClone())],
                null => Has(ParkingAreasKey) ? null : [],
                _ => null,
            };

        /// <summary>Parses strict JSON (no comments, no trailing commas) whose root is an object.</summary>
        /// <exception cref="JsonException">The text is not valid JSON.</exception>
        /// <exception cref="InvalidOperationException">The root is not an object.</exception>
        /// <exception cref="ArgumentException">The root holds a key twice.</exception>
        public static SidecarText Parse(string text)
        {
            JsonObject root = JsonNode.Parse(text, null, StrictDocument)?.AsObject() ?? throw new InvalidOperationException("The file holds null.");
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            var spans = new Dictionary<string, (int Start, int End)>(StringComparer.Ordinal);
            var areaSpans = new List<(int Start, int End)>();
            var reader = new Utf8JsonReader(utf8);
            reader.Read();
            int lastValueEnd = (int)reader.BytesConsumed;
            while (reader.Read() && (reader.TokenType == JsonTokenType.PropertyName))
            {
                string name = reader.GetString() ?? "";
                reader.Read();
                int start = (int)reader.TokenStartIndex;
                if ((name == ParkingAreasKey) && (reader.TokenType == JsonTokenType.StartArray))
                {
                    ReadElementSpans(ref reader, utf8, areaSpans);
                }
                else
                {
                    reader.Skip();
                }

                lastValueEnd = (int)reader.BytesConsumed;
                spans[name] = (CharIndex(utf8, start), CharIndex(utf8, lastValueEnd));
            }

            var parsed = new SidecarText(text, root, spans, CharIndex(utf8, lastValueEnd));
            parsed.AreaSpans.AddRange(areaSpans);
            return parsed;
        }

        // The reader is on a list's start; it ends on the list's end, each element's span recorded.
        private static void ReadElementSpans(ref Utf8JsonReader reader, byte[] utf8, List<(int Start, int End)> spans)
        {
            while (reader.Read() && (reader.TokenType != JsonTokenType.EndArray))
            {
                int start = (int)reader.TokenStartIndex;
                reader.Skip();
                spans.Add((CharIndex(utf8, start), CharIndex(utf8, (int)reader.BytesConsumed)));
            }
        }

        /// <summary>
        /// A key the loader reads case-insensitively but this writer matches exactly, spelled otherwise: a top-level
        /// movement key, or an entry's <c>name</c>, and with <paramref name="withAreas"/> the <c>parkingAreas</c> key or an
        /// area entry's <c>area</c>, <c>stands</c>, <c>maxAdg</c> or <c>airlines</c>; null when every one is spelled as written.
        /// </summary>
        public string? MisspelledKey(bool withAreas)
        {
            string[] topKeys = withAreas ? [.. WrittenKeys, ParkingAreasKey] : WrittenKeys;
            foreach (string key in _valueSpans.Keys)
            {
                if (Misspelling(topKeys, key) is { } expected)
                {
                    return $"{key} where the editor writes {expected}";
                }
            }

            if (withAreas && (MisspelledAreaKey() is { } areaKey))
            {
                return areaKey;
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

        private string? MisspelledAreaKey()
        {
            foreach (JsonObject entry in (AreaNodes() ?? []).OfType<JsonObject>())
            {
                foreach (string key in entry.Select(p => p.Key))
                {
                    if (Misspelling(AreaEntryKeys, key) is { } expected)
                    {
                        return $"{key} in {ParkingAreasKey} where the editor writes {expected}";
                    }
                }
            }

            return null;
        }

        private static string? Misspelling(string[] keys, string key) =>
            keys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase) && (k != key));

        private static bool IsMisspelledName(string key) => key.Equals(NameKey, StringComparison.OrdinalIgnoreCase) && (key != NameKey);

        private static int CharIndex(byte[] utf8, int byteIndex) => Encoding.UTF8.GetCharCount(utf8, 0, byteIndex);
    }
}
