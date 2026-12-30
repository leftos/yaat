using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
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
    /// or <c>cornerFillets</c> value that is not a list; it was left untouched.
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
/// One change of an airport's corner fillet overrides, as the Airport Editor's draft differs from the set it started from:
/// a new corner (no <paramref name="Before"/>), a changed one, or a removed one (no <paramref name="After"/>).
/// </summary>
/// <param name="Before">The corner's entry in the baseline, or null for a corner the baseline lacks.</param>
/// <param name="After">
/// The corner's entry in the draft, or null when the draft removes it; an entry with no edit (<see cref="IsDefault"/>)
/// removes it too.
/// </param>
public sealed record CornerFilletEdit(CornerFilletOverride? Before, CornerFilletOverride? After)
{
    /// <summary>Gets the corner's entry in the baseline, or null for a corner the baseline lacks.</summary>
    /// <exception cref="ArgumentException">Neither <see cref="Before"/> nor <see cref="After"/> is set.</exception>
    public CornerFilletOverride? Before { get; init; } =
        (Before is null) && (After is null)
            ? throw new ArgumentException("A corner fillet edit needs an entry before or after it.", nameof(Before))
            : Before;

    /// <summary>
    /// The edits that turn <paramref name="baseline"/> into <paramref name="draft"/>, corners matched by
    /// <see cref="CornerFilletOverride.HasSameKey"/>: each baseline corner the draft lacks or edits differently, in baseline
    /// order, then each draft corner the baseline lacks, in draft order. Within either set a later entry of a corner wins; a
    /// draft entry with no edit (<see cref="IsDefault"/>) counts as absent.
    /// </summary>
    /// <param name="baseline">The overrides the editor started from.</param>
    /// <param name="draft">The overrides the editor holds now.</param>
    /// <returns>The edits; empty when both sets give every corner the same edits.</returns>
    public static IReadOnlyList<CornerFilletEdit> Between(IReadOnlyList<CornerFilletOverride> baseline, IReadOnlyList<CornerFilletOverride> draft)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(draft);
        List<CornerFilletOverride> live = [.. draft.Where(d => !IsDefault(d))];
        var edits = new List<CornerFilletEdit>();
        foreach (CornerFilletOverride before in Winners(baseline))
        {
            CornerFilletOverride? after = live.LastOrDefault(d => d.HasSameKey(before));
            if ((after is null) || !SameEdits(before, after))
            {
                edits.Add(new CornerFilletEdit(before, after));
            }
        }

        foreach (CornerFilletOverride after in Winners(live).Where(d => !baseline.Any(b => b.HasSameKey(d))))
        {
            edits.Add(new CornerFilletEdit(null, after));
        }

        return edits;
    }

    /// <summary>Whether the entry asks nothing of its corner: no suppress, radius, force or pinned tangent.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>True for an entry a sidecar has no reason to hold.</returns>
    public static bool IsDefault(CornerFilletOverride entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return (!entry.Suppress) && (entry.RadiusFt is null) && (!entry.Force) && (entry.TangentAFt is null) && (entry.TangentBFt is null);
    }

    /// <summary>
    /// <paramref name="entry"/> with its arms in <paramref name="reference"/>'s order: swapped (taxiways, bearings and
    /// tangents) when its first arm is the reference's second.
    /// </summary>
    internal static CornerFilletOverride Oriented(CornerFilletOverride entry, CornerFilletOverride reference)
    {
        return entry.HasArmAFirst(reference.TaxiwayA, reference.BearingA, reference.BearingB)
            ? entry
            : entry with
            {
                TaxiwayA = entry.TaxiwayB,
                TaxiwayB = entry.TaxiwayA,
                BearingA = entry.BearingB,
                BearingB = entry.BearingA,
                TangentAFt = entry.TangentBFt,
                TangentBFt = entry.TangentAFt,
            };
    }

    private static bool SameEdits(CornerFilletOverride first, CornerFilletOverride second)
    {
        CornerFilletOverride oriented = Oriented(second, first);
        return (first.Suppress == oriented.Suppress)
            && (first.RadiusFt == oriented.RadiusFt)
            && (first.Force == oriented.Force)
            && (first.TangentAFt == oriented.TangentAFt)
            && (first.TangentBFt == oriented.TangentBFt);
    }

    private static IEnumerable<CornerFilletOverride> Winners(IReadOnlyList<CornerFilletOverride> entries) =>
        entries.Where((entry, i) => !entries.Skip(i + 1).Any(later => later.HasSameKey(entry)));
}

/// <summary>Everything one Write sidecar writes into an airport's sidecar, in one atomic save of one file.</summary>
/// <param name="Marks">The touched names and their marks; a name not given keeps whatever entry the file has.</param>
/// <param name="AreaEdits">The touched parking areas, applied in order; an area not given keeps its entry's bytes.</param>
/// <param name="CornerFillets">The corner fillet override edits, applied in order; a corner not given keeps its entry's bytes.</param>
/// <param name="Helipads">
/// Stand name to true to list it in <c>helipads</c>, false to unlist it; a name not given keeps whatever the file has.
/// </param>
public sealed record AirportSidecarEdits(
    IReadOnlyDictionary<string, MovementAreaMark> Marks,
    IReadOnlyList<ParkingAreaEdit> AreaEdits,
    IReadOnlyList<CornerFilletEdit> CornerFillets,
    IReadOnlyDictionary<string, bool> Helipads
);

/// <summary>
/// Writes the Airport Editor's movement-area marks, gate areas and corner fillet overrides into an airport's sidecar in a
/// YAAT source checkout, as a minimal-diff text edit: only a touched top-level key whose entries change has its value replaced, a missing key is
/// appended at the end of the file's object, and every other key keeps its text and its place. The file is the airport's
/// sidecar that loads last (<see cref="AirportSidecarLoader.SidecarFilesInLoadOrder"/>; the last file wins), else a new
/// <c>{ARTCC}/Airports/{faa id}.json</c> holding only <c>airportId</c> and the touched keys. A name is never left in both
/// lists, and a name already in the list its mark names keeps its place. The file is checked to parse before it is
/// touched and replaced only through <see cref="StoreFiles.WriteAtomically"/> (UTF-8 without a byte order mark); the
/// edited value is written with the file's own line end, and the rest of its text is kept as it is. A <c>parkingAreas</c>
/// edit splices per entry: a touched entry is re-serialized alone (its string lists on one line, its other keys kept), a
/// new one is appended, an emptied one deleted, and every other entry keeps its bytes. A <c>cornerFillets</c> edit splices
/// the same way, entries keyed by apex and taxiway pair. A <c>helipads</c> edit lists or unlists stand names, a name already
/// listed keeping its place, the list written on one line.
/// </summary>
public static partial class AirportSidecarWriter
{
    /// <summary>The sidecar key listing taxiways treated as movement area.</summary>
    public const string MovementAreaKey = "movementAreaTaxiways";

    /// <summary>The sidecar key listing taxiways treated as non-movement ramp taxilanes.</summary>
    public const string NonMovementKey = "nonMovementTaxilanes";

    /// <summary>The sidecar key listing parking areas.</summary>
    public const string ParkingAreasKey = "parkingAreas";

    /// <summary>The sidecar key listing per-corner fillet overrides.</summary>
    public const string CornerFilletsKey = "cornerFillets";

    /// <summary>The sidecar key listing the parking names the layout build makes helipads.</summary>
    public const string HelipadsKey = "helipads";

    /// <summary>The refusal for a folder that is not a YAAT source checkout.</summary>
    public const string NotACheckoutMessage =
        "Write sidecar needs a YAAT source checkout. Choose one under Settings > Ground > Sidecar checkout folder.";

    private const string NameKey = "name";

    private static readonly ILogger Log = SimLog.CreateLogger("AirportSidecarWriter");

    // The loader reads cornerFillets entries with case-insensitive property names.
    private static readonly JsonSerializerOptions FilletEntryOptions = new() { PropertyNameCaseInsensitive = true };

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
    ) => WriteSidecar(checkoutFolder, airportId, artccId, new AirportSidecarEdits(marks, [], [], new Dictionary<string, bool>()));

    /// <summary>
    /// Writes <paramref name="edits"/> (marks, gate areas, corner fillet overrides and helipads) into the airport's sidecar in the
    /// checkout, in one atomic save of one file.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, needed only when no sidecar holds the airport yet; null when unknown.</param>
    /// <param name="edits">What to write; whatever it does not touch keeps its bytes.</param>
    /// <returns>The outcome; nothing is written unless it is <see cref="SidecarWriteStatus.Written"/>.</returns>
    public static AirportSidecarWriteResult WriteSidecar(string? checkoutFolder, string? airportId, string? artccId, AirportSidecarEdits edits)
    {
        ArgumentNullException.ThrowIfNull(edits);
        ArgumentNullException.ThrowIfNull(edits.Marks);
        ArgumentNullException.ThrowIfNull(edits.AreaEdits);
        ArgumentNullException.ThrowIfNull(edits.CornerFillets);
        ArgumentNullException.ThrowIfNull(edits.Helipads);
        string? root = checkoutFolder?.Trim();
        try
        {
            (SidecarTarget? target, AirportSidecarWriteResult? refusal) = Resolve(root, airportId, artccId);
            if (target is null)
            {
                return refusal!;
            }

            AirportSidecarWriteResult result = File.Exists(target.Path) ? EditExisting(target, edits) : CreateNew(target, edits);
            List<string> alsoListed = [.. AlsoListed(target, edits.Marks), .. AlsoListedHelipads(target, edits.Helipads)];
            return result with { RelativePath = target.RelativePath, AlsoListed = alsoListed };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string? path = (ex as SidecarFileException)?.Path ?? root;
            return Failure(path, ex);
        }
    }

    /// <summary>
    /// The helipads the airport's sidecar in the checkout lists today: the file <see cref="WriteSidecar"/> would write, read with
    /// <see cref="AirportSidecarLoader.LoadFiles"/> so they are what the loader reads; none when that file does not exist yet.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, or null when unknown.</param>
    /// <returns>
    /// The upper-cased listed names, compared case-insensitively, or null when the folder is no checkout, or the file cannot
    /// be chosen, read or parsed.
    /// </returns>
    public static IReadOnlySet<string>? ReadHelipads(string? checkoutFolder, string? airportId, string? artccId)
    {
        try
        {
            if (Resolve(checkoutFolder?.Trim(), airportId, artccId).Target is not { } target)
            {
                return null;
            }

            if (!File.Exists(target.Path))
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            return AirportSidecarLoader.LoadFiles([target.Path]).Airports is [AirportSidecar sidecar]
                ? new HashSet<string>(sidecar.Helipads, StringComparer.OrdinalIgnoreCase)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.ReadingSHelipadsFromFailed(ex, airportId, checkoutFolder);

            return null;
        }
    }

    /// <summary>
    /// The corner fillet overrides the airport's sidecar in the checkout gives today: the file <see cref="WriteSidecar"/>
    /// would write, read with <see cref="AirportSidecarLoader.LoadFiles"/> so they are what the loader reads; none when that
    /// file does not exist yet.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, or null when unknown.</param>
    /// <returns>
    /// The file's overrides in file order, or null when the folder is no checkout, or the file cannot be chosen, read or
    /// parsed.
    /// </returns>
    public static CornerFilletOverrides? ReadCornerFillets(string? checkoutFolder, string? airportId, string? artccId)
    {
        try
        {
            if (Resolve(checkoutFolder?.Trim(), airportId, artccId).Target is not { } target)
            {
                return null;
            }

            if (!File.Exists(target.Path))
            {
                return CornerFilletOverrides.None;
            }

            return AirportSidecarLoader.LoadFiles([target.Path]).Airports is [AirportSidecar sidecar]
                ? new CornerFilletOverrides(sidecar.CornerFillets)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.ReadingSCornerFilletOverridesFrom(ex, airportId, checkoutFolder);

            return null;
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
            Log.ReadingSSidecarMarksFromFailed(ex, airportId, checkoutFolder);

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
            Log.ReadingSParkingAreasFromFailed(ex, airportId, checkoutFolder);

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
            Log.SidecarDoesNotParseNotConsidered(ex, file, faaId);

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

    private static AirportSidecarWriteResult CreateNew(SidecarTarget target, AirportSidecarEdits edits)
    {
        (List<JsonNode> movement, List<JsonNode> nonMovement) = Apply([], [], edits.Marks);
        (string? areas, string? areaRefusal) = AreaSplice.Apply(null, [], edits.AreaEdits, target.RelativePath);
        (string? fillets, string? filletRefusal) = FilletSplice.Apply(null, edits.CornerFillets);
        if ((areaRefusal ?? filletRefusal) is { } refusal)
        {
            return new AirportSidecarWriteResult(SidecarWriteStatus.RefusedEdit, target.Path, refusal);
        }

        List<JsonNode> helipads = ApplyHelipads([], edits.Helipads);
        var keys = new StringBuilder();
        AppendKey(keys, MovementAreaKey, movement);
        AppendKey(keys, NonMovementKey, nonMovement);
        AppendValue(keys, ParkingAreasKey, areas);
        AppendValue(keys, CornerFilletsKey, fillets);
        AppendValue(keys, HelipadsKey, helipads.Count > 0 ? FormatNames(helipads) : null);
        if (keys.Length == 0)
        {
            return new AirportSidecarWriteResult(SidecarWriteStatus.NothingToWrite, target.Path, NothingToWrite(target.FaaId, edits));
        }

        var text = new StringBuilder();
        text.Append("{\n  \"airportId\": ").Append(JsonSerializer.Serialize(target.FaaId, ValueOptions));
        text.Append(keys).Append("\n}\n");
        return Save(target.Path, text.ToString());
    }

    private static string NothingToWrite(string faaId, AirportSidecarEdits edits)
    {
        string nothing = NothingToWriteBeyondHelipads(faaId, edits);
        return edits.Helipads.Count > 0 ? nothing + " No helipad is listed." : nothing;
    }

    private static string NothingToWriteBeyondHelipads(string faaId, AirportSidecarEdits edits)
    {
        if (edits.CornerFillets.Count > 0)
        {
            return $"Nothing to write: {faaId} has no sidecar, every mark is Inferred, no gate area has a stand "
                + "and no corner fillet override has an edit.";
        }

        return edits.AreaEdits.Count == 0
            ? $"No marks to write: {faaId} has no sidecar and every mark is Inferred."
            : $"Nothing to write: {faaId} has no sidecar, every mark is Inferred and no gate area has a stand.";
    }

    private static void AppendValue(StringBuilder text, string key, string? value)
    {
        if (value is not null)
        {
            text.Append(",\n  \"").Append(key).Append("\": ").Append(value);
        }
    }

    private static void AppendKey(StringBuilder text, string key, List<JsonNode> entries)
    {
        if (entries.Count > 0)
        {
            text.Append(",\n  \"").Append(key).Append("\": ").Append(FormatValue(entries, "\n"));
        }
    }

    private static AirportSidecarWriteResult EditExisting(SidecarTarget target, AirportSidecarEdits edits)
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

        if (parsed.MisspelledKey(edits) is { } misspelled)
        {
            string refused = $"{path} has the key {misspelled}; it was left untouched. Fix it by hand, then write again.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.UnreadableSidecar, path, refused);
        }

        (List<JsonNode> movement, List<JsonNode> nonMovement) = Apply(parsed.Entries(MovementAreaKey), parsed.Entries(NonMovementKey), edits.Marks);
        var values = new List<(string Key, string Value)>();
        AddChanged(values, parsed, MovementAreaKey, movement);
        AddChanged(values, parsed, NonMovementKey, nonMovement);
        AirportSidecarWriteResult? refusal =
            AddHelipads(values, parsed, target, edits.Helipads)
            ?? AddAreas(values, parsed, target, edits.AreaEdits)
            ?? AddFillets(values, parsed, target, edits.CornerFillets);
        if (refusal is not null)
        {
            return refusal;
        }

        if (values.Count == 0)
        {
            string unchanged = $"No changes to write: {target.RelativePath} already holds {Held(edits)}.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.Unchanged, path, unchanged);
        }

        return Save(path, parsed.WithValues(values));
    }

    /// <summary>
    /// Adds the new <c>helipads</c> value when the edits change it, or returns the refusal for a value that is not a list; no
    /// edit adds nothing.
    /// </summary>
    private static AirportSidecarWriteResult? AddHelipads(
        List<(string Key, string Value)> values,
        SidecarText parsed,
        SidecarTarget target,
        IReadOnlyDictionary<string, bool> edits
    )
    {
        if (edits.Count == 0)
        {
            return null;
        }

        if (parsed.HelipadNodes() is not { } nodes)
        {
            return NotAList(target, HelipadsKey);
        }

        if (!nodes.All(node => (node is JsonValue value) && value.TryGetValue(out string? _)))
        {
            string message =
                $"{target.RelativePath} has a helipads value that is not a list of names; it was left untouched. Fix it by hand, then write again.";
            return new AirportSidecarWriteResult(SidecarWriteStatus.UnreadableSidecar, target.Path, message);
        }

        List<JsonNode> after = ApplyHelipads(parsed.Entries(HelipadsKey), edits);
        AddChanged(values, parsed, HelipadsKey, after, (entries, _) => FormatNames(entries));
        return null;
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
            return NotAList(target, ParkingAreasKey);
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
    /// Adds the new <c>cornerFillets</c> value when the edits change it, or returns the refusal: unreadable for a value that
    /// is not a list, a refused edit otherwise; no edit adds nothing.
    /// </summary>
    private static AirportSidecarWriteResult? AddFillets(
        List<(string Key, string Value)> values,
        SidecarText parsed,
        SidecarTarget target,
        IReadOnlyList<CornerFilletEdit> edits
    )
    {
        if (edits.Count == 0)
        {
            return null;
        }

        if (parsed.FilletNodes() is not { } nodes)
        {
            return NotAList(target, CornerFilletsKey);
        }

        if (UnreadableFilletEntry(nodes, target.RelativePath) is { } unreadable)
        {
            return new AirportSidecarWriteResult(SidecarWriteStatus.UnreadableSidecar, target.Path, unreadable);
        }

        (string? fillets, string? refusal) = FilletSplice.Apply(parsed, edits);
        if (refusal is not null)
        {
            return new AirportSidecarWriteResult(SidecarWriteStatus.RefusedEdit, target.Path, refusal);
        }

        if (fillets is not null)
        {
            values.Add((CornerFilletsKey, fillets));
        }

        return null;
    }

    /// <summary>
    /// The refusal for the first non-null <c>cornerFillets</c> element the loader cannot read at all (not an object, or a
    /// value of the wrong type, which fails the whole file), or null when every element can be read.
    /// </summary>
    private static string? UnreadableFilletEntry(List<JsonNode?> nodes, string file)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            string? reason = nodes[i] switch
            {
                null => null,
                JsonObject entry => DeserializeProblem(entry),
                _ => "it is not an object",
            };
            if (reason is not null)
            {
                return $"{file} has a {CornerFilletsKey}[{i}] entry the loader cannot read ({reason}); it was left untouched. "
                    + "Fix it by hand, then write again.";
            }
        }

        return null;
    }

    private static string? DeserializeProblem(JsonObject entry)
    {
        try
        {
            entry.Deserialize<CornerFilletEntry>(FilletEntryOptions);
            return null;
        }
        catch (JsonException ex)
        {
            return ex.Message;
        }
    }

    private static AirportSidecarWriteResult NotAList(SidecarTarget target, string key)
    {
        string notAList = $"{target.RelativePath} has a {key} value that is not a list; it was left untouched. Fix it by hand, then write again.";
        return new AirportSidecarWriteResult(SidecarWriteStatus.UnreadableSidecar, target.Path, notAList);
    }

    // What an unchanged file already holds, by the kinds of edit the write carried.
    private static string Held(AirportSidecarEdits edits)
    {
        List<string> kinds = ["marks"];
        if (edits.AreaEdits.Count > 0)
        {
            kinds.Add("gate areas");
        }

        if (edits.CornerFillets.Count > 0)
        {
            kinds.Add("corner fillet overrides");
        }

        if (edits.Helipads.Count > 0)
        {
            kinds.Add("helipads");
        }

        string last = kinds[^1];
        return kinds.Count == 1 ? $"these {last}" : $"these {string.Join(", ", kinds.Take(kinds.Count - 1))} and {last}";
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
                Log.TheLoaderRejectedTheFileSo(path, string.Join(" ", load.Warnings));
            }

            return (new ParkingAreaAlias?[entries.Count], false);
        }

        IReadOnlyList<ParkingAreaAlias> loaded = sidecar.ParkingAreas;
        (ParkingAreaAlias?[] aliases, bool matched) = PairWithLoader(entries, loaded);
        if ((!matched) && Log.IsEnabled(LogLevel.Warning))
        {
            int paired = aliases.Count(a => a is not null);
            Log.OnlyOfTheParkingAreasThe(path, paired, loaded.Count);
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
    private static void AddChanged(List<(string Key, string Value)> values, SidecarText parsed, string key, List<JsonNode> after) =>
        AddChanged(values, parsed, key, after, FormatValue);

    /// <summary>
    /// Adds the key's new value as the overload above does, the non-empty list written by <paramref name="format"/> from the
    /// entries and the file's line end.
    /// </summary>
    private static void AddChanged(
        List<(string Key, string Value)> values,
        SidecarText parsed,
        string key,
        List<JsonNode> after,
        Func<List<JsonNode>, string, string> format
    )
    {
        List<JsonNode> before = parsed.Entries(key);
        bool same = (before.Count == after.Count) && before.Zip(after).All(pair => JsonNode.DeepEquals(pair.First, pair.Second));
        if (same || ((after.Count == 0) && (!parsed.Has(key))))
        {
            return;
        }

        values.Add((key, after.Count > 0 ? format(after, parsed.NewLine) : "[]"));
    }

    /// <summary>
    /// The <c>helipads</c> list after the flags: a name flagged true that is listed keeps its place and a new one joins the end;
    /// a name flagged false leaves the list. Names are trimmed and upper-cased, and applied in ordinal order.
    /// </summary>
    private static List<JsonNode> ApplyHelipads(List<JsonNode> listed, IReadOnlyDictionary<string, bool> flags)
    {
        IEnumerable<(string Name, bool Listed)> named = flags
            .Select(pair => (Name: pair.Key.Trim().ToUpperInvariant(), Listed: pair.Value))
            .Where(flag => flag.Name.Length > 0)
            .OrderBy(flag => flag.Name, StringComparer.Ordinal);
        foreach ((string name, bool flagged) in named)
        {
            if (!flagged)
            {
                listed.RemoveAll(node => IsListedName(node, name));
            }
            else if (!listed.Exists(node => IsListedName(node, name)))
            {
                listed.Add(JsonValue.Create(name));
            }
        }

        return listed;
    }

    private static bool IsListedName(JsonNode node, string name) =>
        (node is JsonValue value) && value.TryGetValue(out string? listed) && string.Equals(listed.Trim(), name, StringComparison.OrdinalIgnoreCase);

    /// <summary>A list of names as the value of a top-level key, on one line: <c>["H1", "H2"]</c>.</summary>
    private static string FormatNames(List<JsonNode> names) => "[" + string.Join(", ", names.Select(n => n.ToJsonString(ValueOptions))) + "]";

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
            StoreFiles.WriteAtomically(path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(path, ex);
        }

        return new AirportSidecarWriteResult(SidecarWriteStatus.Written, path, "");
    }

    private static AirportSidecarWriteResult Failure(string? path, Exception ex)
    {
        Log.WritingTheSidecarFailed(ex, path);

        return new AirportSidecarWriteResult(SidecarWriteStatus.Failed, path, $"Writing {path} failed: {ex.Message}");
    }

    /// <summary>
    /// The <c>parkingAreas</c> value after a list of area edits, spliced per entry: an untouched entry keeps its bytes and its
    /// separators, a touched one is re-serialized alone at the list's indent, a new one is appended, an emptied one deleted.
    /// An entry the loader skips is never matched, and a new or renamed area of its name is refused.
    /// </summary>
    private static class AreaSplice
    {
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

        private static string? Render(SidecarText? parsed, List<AreaSlot> slots) =>
            ListSplice.Render(
                parsed,
                ParkingAreasKey,
                parsed?.AreaSpans ?? [],
                slots.Exists(s => s.Changed),
                [.. slots.Where(s => !s.Deleted).Select(s => new ListItem(s.Index, s.Changed, s.Node))]
            );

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

    /// <summary>
    /// The <c>cornerFillets</c> list after the corner edits: entries keyed by apex and taxiway pair
    /// (<see cref="CornerFilletOverride.HasSameKey"/>), an untouched entry keeping its bytes, a changed one rewritten in its
    /// place with its note and other keys kept, a removed or all-default one deleted, a new one appended.
    /// </summary>
    private static class FilletSplice
    {
        /// <summary>The new value, or null when the edits leave the list as it is; or why the edits are refused.</summary>
        public static (string? Value, string? Refusal) Apply(SidecarText? parsed, IReadOnlyList<CornerFilletEdit> edits)
        {
            if (edits.Count == 0)
            {
                return (null, null);
            }

            if (edits.Select(e => HalfPinnedRefusal(e.After)).FirstOrDefault(r => r is not null) is { } refusal)
            {
                return (null, refusal);
            }

            List<FilletSlot> slots = Slots(parsed);
            foreach (CornerFilletEdit edit in edits)
            {
                ApplyEdit(slots, edit);
            }

            List<ListItem> remaining = [.. slots.Where(s => !s.Deleted).Select(s => new ListItem(s.Index, s.Changed, s.Node))];
            return (ListSplice.Render(parsed, CornerFilletsKey, parsed?.FilletSpans ?? [], slots.Exists(s => s.Changed), remaining), null);
        }

        // One slot per element of the file's list, each with the corner the loader reads from it, or none when it skips it.
        private static List<FilletSlot> Slots(SidecarText? parsed)
        {
            List<JsonNode?> nodes = parsed?.FilletNodes() ?? [];
            var slots = new List<FilletSlot>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var entry = nodes[i] as JsonObject;
                slots.Add(new FilletSlot(i, entry, entry?.DeepClone().AsObject(), KeyOf(entry)));
            }

            return slots;
        }

        // Every live entry of the corner is deleted but the last, the one the loader keeps, which takes the new edits; an
        // edit that removes the corner, or leaves it no edit, deletes them all; a corner the file lacks is appended.
        private static void ApplyEdit(List<FilletSlot> slots, CornerFilletEdit edit)
        {
            CornerFilletOverride corner = edit.Before ?? edit.After!;
            List<FilletSlot> matches = slots.FindAll(s => (!s.Deleted) && (s.Key is { } key) && key.HasSameKey(corner));
            CornerFilletOverride? after = (edit.After is { } next) && (!CornerFilletEdit.IsDefault(next)) ? next : null;
            FilletSlot? kept = after is null ? null : matches.LastOrDefault();
            foreach (FilletSlot match in matches.Where(m => m != kept))
            {
                match.Deleted = true;
            }

            if (after is not null)
            {
                Place(slots, kept, after);
            }
        }

        // The corner's new edits: into the entry kept, in that entry's arm order, or as a new entry appended.
        private static void Place(List<FilletSlot> slots, FilletSlot? kept, CornerFilletOverride after)
        {
            if (kept is null)
            {
                var entry = new JsonObject();
                WriteKey(entry, after);
                WriteEdits(entry, after);
                slots.Add(new FilletSlot(-1, null, entry, after));
            }
            else
            {
                WriteEdits(kept.Node!, CornerFilletEdit.Oriented(after, kept.Key!));
            }
        }

        private static string? HalfPinnedRefusal(CornerFilletOverride? after) =>
            (after is not null) && ((after.TangentAFt is null) != (after.TangentBFt is null))
                ? $"The corner of {after.TaxiwayA} and {after.TaxiwayB} pins one tangent only; a sidecar entry pins both or neither."
                : null;

        /// <summary>
        /// The corner an entry names, through the loader's own entry checks
        /// (<see cref="AirportSidecarLoader.CornerFilletEntryProblem"/>); null for a null element or an entry the loader skips,
        /// which is kept as it is and never matched. An entry that does not deserialize was refused before any splice.
        /// </summary>
        private static CornerFilletOverride? KeyOf(JsonObject? entry)
        {
            if (entry is null)
            {
                return null;
            }

            CornerFilletEntry? parsed = entry.Deserialize<CornerFilletEntry>(FilletEntryOptions);
            return AirportSidecarLoader.CornerFilletEntryProblem(parsed) is null ? AirportSidecarLoader.ToCornerFilletOverride(parsed!) : null;
        }

        // The corner's key, in the shipped order for a new entry: apex as [lon, lat], then the taxiways and their bearings.
        private static void WriteKey(JsonObject entry, CornerFilletOverride corner)
        {
            entry["apex"] = new JsonArray(JsonValue.Create(corner.ApexLon), JsonValue.Create(corner.ApexLat));
            entry["taxiways"] = new JsonArray(JsonValue.Create(corner.TaxiwayA), JsonValue.Create(corner.TaxiwayB));
            entry["bearings"] = new JsonArray(JsonValue.Create(corner.BearingA), JsonValue.Create(corner.BearingB));
        }

        // The edit keys the editor owns; a default edit removes its key, an existing key keeps its place.
        private static void WriteEdits(JsonObject entry, CornerFilletOverride corner)
        {
            SetOrRemove(entry, "suppress", corner.Suppress ? JsonValue.Create(true) : null);
            SetOrRemove(entry, "radiusFt", corner.RadiusFt is { } radius ? JsonValue.Create(radius) : null);
            SetOrRemove(entry, "force", corner.Force ? JsonValue.Create(true) : null);
            JsonArray? tangents =
                (corner.TangentAFt is { } a) && (corner.TangentBFt is { } b) ? new JsonArray(JsonValue.Create(a), JsonValue.Create(b)) : null;
            SetOrRemove(entry, "tangentFt", tangents);
        }

        /// <summary>One <c>cornerFillets</c> element: its place in the file (-1 when new), its text before and after the edits.</summary>
        private sealed class FilletSlot(int index, JsonObject? original, JsonObject? node, CornerFilletOverride? key)
        {
            public int Index { get; } = index;

            public JsonObject? Node { get; } = node;

            /// <summary>Gets the corner the entry names, or null when the loader skips the entry; such an entry is kept.</summary>
            public CornerFilletOverride? Key { get; } = key;

            public bool Deleted { get; set; }

            public bool Changed => Deleted || (Index < 0) || !JsonNode.DeepEquals(original, Node);
        }
    }

    /// <summary>One element a list splice keeps: its place in the file (-1 when new), whether it changed, and its node.</summary>
    private sealed record ListItem(int Index, bool Changed, JsonObject? Node);

    /// <summary>
    /// Renders a top-level list of objects after its edits: an unchanged element keeps its text and the separator before it,
    /// a changed or new one is written indented like the first element, each list of scalars on one line.
    /// </summary>
    private static class ListSplice
    {
        private const string FreshIndent = "    ";

        /// <summary>The list's new value, or null when nothing changed or the file lacks the key and keeps no element.</summary>
        public static string? Render(SidecarText? parsed, string key, List<(int Start, int End)> spans, bool anyChanged, List<ListItem> remaining)
        {
            if (!anyChanged)
            {
                return null;
            }

            if (remaining.Count == 0)
            {
                return parsed?.Has(key) == true ? "[]" : null;
            }

            if ((parsed is null) || (spans.Count == 0))
            {
                string nl = parsed?.NewLine ?? "\n";
                string separator = "," + nl + FreshIndent;
                return "[" + nl + FreshIndent + string.Join(separator, remaining.Select(s => Serialize(s.Node!, FreshIndent, nl))) + nl + "  ]";
            }

            return Splice(parsed, key, spans, remaining);
        }

        private static string Splice(SidecarText parsed, string key, List<(int Start, int End)> spans, List<ListItem> remaining)
        {
            string text = parsed.Text;
            (int start, int end) = parsed.ValueSpan(key);
            string leading = text[(start + 1)..spans[0].Start];
            string indent = IndentBefore(text, spans[0].Start);
            string fallback = spans.Count > 1 ? Separator(text, spans, 1) : (leading.Contains('\n') ? "," + leading : ", ");
            StringBuilder value = new StringBuilder("[").Append(leading);
            for (int i = 0; i < remaining.Count; i++)
            {
                ListItem item = remaining[i];
                if (i > 0)
                {
                    value.Append(item.Index > 0 ? Separator(text, spans, item.Index) : fallback);
                }

                value.Append(item.Changed ? Serialize(item.Node!, indent, parsed.NewLine) : text[spans[item.Index].Start..spans[item.Index].End]);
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

        // One entry as an indented object, each list of scalars on one line.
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

            if ((value is JsonArray array) && array.All(item => item is JsonValue))
            {
                return "[" + string.Join(", ", array.Select(item => ScalarText((JsonValue)item!))) + "]";
            }

            return value.ToJsonString(ValueOptions).Replace("\n", newLine + inner, StringComparison.Ordinal);
        }

        private static string ScalarText(JsonValue value) =>
            value.TryGetValue(out string? text) ? JsonSerializer.Serialize(text, ValueOptions) : value.ToJsonString(ValueOptions);
    }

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

    /// <summary>The file a write goes to, and the airport's other sidecars in the checkout.</summary>
    private sealed record SidecarTarget(string Root, string Path, string RelativePath, string FaaId, IReadOnlyList<string> OtherHolders);

    /// <summary>A read of one sidecar file failed; carries the file.</summary>
    private sealed class SidecarFileException(string path, Exception inner) : IOException(inner.Message, inner)
    {
        public string Path { get; } = path;
    }

    /// <summary>A sidecar's text read for the airport keys this writer edits, over the shared splicer.</summary>
    private sealed class SidecarText
    {
        private static readonly string[] WrittenKeys = [MovementAreaKey, NonMovementKey];

        private static readonly string[] AreaEntryKeys = ["area", "stands", "maxAdg", "airlines"];

        private static readonly string[] FilletEntryKeys = ["apex", "taxiways", "bearings", "suppress", "radiusFt", "force", "tangentFt", "note"];

        private readonly SidecarJsonText _json;

        private SidecarText(SidecarJsonText json, SidecarJsonText fillets)
        {
            _json = json;
            AreaSpans = [.. json.ElementSpans];
            FilletSpans = [.. fillets.ElementSpans];
        }

        /// <summary>Gets the file's line end: CRLF when its text holds one, else LF.</summary>
        public string NewLine => _json.NewLine;

        /// <summary>Gets the file's text.</summary>
        public string Text => _json.Text;

        /// <summary>Gets the spans of the <c>parkingAreas</c> list's elements, in order; empty without the key or a list.</summary>
        public List<(int Start, int End)> AreaSpans { get; }

        /// <summary>Gets the spans of the <c>cornerFillets</c> list's elements, in order; empty without the key or a list.</summary>
        public List<(int Start, int End)> FilletSpans { get; }

        /// <summary>The span of a top-level key's value.</summary>
        public (int Start, int End) ValueSpan(string key) => _json.ValueSpan(key);

        /// <summary>A copy of the <c>parkingAreas</c> list's elements (nulls kept), empty without the key, or null when it is no list.</summary>
        public List<JsonNode?>? AreaNodes() => Nodes(ParkingAreasKey);

        /// <summary>A copy of the <c>cornerFillets</c> list's elements (nulls kept), empty without the key, or null when it is no list.</summary>
        public List<JsonNode?>? FilletNodes() => Nodes(CornerFilletsKey);

        /// <summary>A copy of the <c>helipads</c> list's elements (nulls kept), empty without the key, or null when it is no list.</summary>
        public List<JsonNode?>? HelipadNodes() => Nodes(HelipadsKey);

        /// <summary>Parses strict JSON (no comments, no trailing commas) whose root is an object.</summary>
        /// <exception cref="JsonException">The text is not valid JSON.</exception>
        /// <exception cref="InvalidOperationException">The root is not an object.</exception>
        /// <exception cref="ArgumentException">The root holds a key twice.</exception>
        public static SidecarText Parse(string text) =>
            new(SidecarJsonText.Parse(text, ParkingAreasKey), SidecarJsonText.Parse(text, CornerFilletsKey));

        /// <summary>
        /// A key the loader reads case-insensitively but this writer matches exactly, spelled otherwise: a top-level
        /// movement key, or an entry's <c>name</c>; when <paramref name="edits"/> carries area edits, the <c>parkingAreas</c>
        /// key or an area entry's <c>area</c>, <c>stands</c>, <c>maxAdg</c> or <c>airlines</c>; with fillet edits, the
        /// <c>cornerFillets</c> key or a key of one of its entries; with helipad edits, the <c>helipads</c> key; null when
        /// every one is spelled as written.
        /// </summary>
        public string? MisspelledKey(AirportSidecarEdits edits)
        {
            bool withAreas = edits.AreaEdits.Count > 0;
            bool withFillets = edits.CornerFillets.Count > 0;
            if (MisspelledTopKey(edits) is { } topKey)
            {
                return topKey;
            }

            string? listEntryKey =
                (withAreas ? MisspelledEntryKey(ParkingAreasKey, AreaEntryKeys) : null)
                ?? (withFillets ? MisspelledEntryKey(CornerFilletsKey, FilletEntryKeys) : null);
            if (listEntryKey is not null)
            {
                return listEntryKey;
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
            _json.Root[key] is JsonArray array ? [.. array.Where(node => node is not null).Select(node => node!.DeepClone())] : [];

        /// <summary>Whether the file has the top-level key.</summary>
        public bool Has(string key) => _json.Has(key);

        /// <summary>The text with each key's value replaced, or the key appended after the last one when the file lacks it.</summary>
        public string WithValues(IReadOnlyList<(string Key, string Value)> values) =>
            _json.WithValues([.. values.Select(v => (v.Key, (string?)v.Value))]);

        private string? MisspelledTopKey(AirportSidecarEdits edits)
        {
            List<string> topKeys = [.. WrittenKeys];
            if (edits.AreaEdits.Count > 0)
            {
                topKeys.Add(ParkingAreasKey);
            }

            if (edits.CornerFillets.Count > 0)
            {
                topKeys.Add(CornerFilletsKey);
            }

            if (edits.Helipads.Count > 0)
            {
                topKeys.Add(HelipadsKey);
            }

            foreach (string key in _json.Keys)
            {
                if (Misspelling(topKeys, key) is { } expected)
                {
                    return $"{key} where the editor writes {expected}";
                }
            }

            return null;
        }

        private List<JsonNode?>? Nodes(string listKey) =>
            _json.Root[listKey] switch
            {
                JsonArray array => [.. array.Select(node => node?.DeepClone())],
                null => Has(listKey) ? null : [],
                _ => null,
            };

        private string? MisspelledEntryKey(string listKey, string[] entryKeys)
        {
            foreach (JsonObject entry in (Nodes(listKey) ?? []).OfType<JsonObject>())
            {
                foreach (string key in entry.Select(p => p.Key))
                {
                    if (Misspelling(entryKeys, key) is { } expected)
                    {
                        return $"{key} in {listKey} where the editor writes {expected}";
                    }
                }
            }

            return null;
        }

        private static string? Misspelling(IEnumerable<string> keys, string key) =>
            keys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase) && (k != key));

        private static bool IsMisspelledName(string key) => key.Equals(NameKey, StringComparison.OrdinalIgnoreCase) && (key != NameKey);
    }
}

internal static partial class AirportSidecarWriterLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading {Airport}'s corner fillet overrides from {Checkout} failed")]
    internal static partial void ReadingSCornerFilletOverridesFrom(this ILogger logger, Exception ex, string? airport, string? checkout);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading {Airport}'s sidecar marks from {Checkout} failed")]
    internal static partial void ReadingSSidecarMarksFromFailed(this ILogger logger, Exception ex, string? airport, string? checkout);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading {Airport}'s sidecar helipads from {Checkout} failed")]
    internal static partial void ReadingSHelipadsFromFailed(this ILogger logger, Exception ex, string? airport, string? checkout);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading {Airport}'s parking areas from {Checkout} failed; using the loaded sidecars")]
    internal static partial void ReadingSParkingAreasFromFailed(this ILogger logger, Exception ex, string? airport, string? checkout);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sidecar {File} does not parse; not considered for {Airport}")]
    internal static partial void SidecarDoesNotParseNotConsidered(this ILogger logger, Exception ex, string file, string airport);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{File}: the loader rejected the file, so its parkingAreas entries could not be paired: {Warnings}"
    )]
    internal static partial void TheLoaderRejectedTheFileSo(this ILogger logger, string file, string warnings);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{File}: only {Paired} of the {Loaded} parking areas the loader reads matched its parkingAreas entries"
    )]
    internal static partial void OnlyOfTheParkingAreasThe(this ILogger logger, string file, int paired, int loaded);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading {Airport}'s other sidecars in {Checkout} failed")]
    internal static partial void ReadingSOtherSidecarsInFailed(this ILogger logger, Exception ex, string? airport, string? checkout);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing the sidecar {Path} failed")]
    internal static partial void WritingTheSidecarFailed(this ILogger logger, Exception ex, string? path);
}
