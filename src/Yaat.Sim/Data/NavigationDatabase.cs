using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.MilitaryRoutes;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.SectorSlices;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Proto;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Data;

/// <summary>
/// Unified navigation data: NavData fixes/runways/airways/SID/STAR indexes
/// plus CIFP procedures (SIDs, STARs, approaches) parsed per-airport on demand.
/// Both NavData and CIFP are required at construction time.
/// </summary>
public sealed class NavigationDatabase
{
    private readonly Dictionary<string, (double Lat, double Lon)> _navDb = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _elevations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _airportNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _navaidNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _navaidTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _navaidDeclinations = new(StringComparer.OrdinalIgnoreCase);

    // Station declination per (identifier, ICAO region, NDB or VHF): every navaid of an identifier several share (MF K4 and
    // MF K5), for a procedure leg that names its navaid's region.
    private readonly Dictionary<(string Ident, string Region, bool IsNdb), double> _navaidDeclinationsByRegion = [];
    private readonly Dictionary<string, NavaidCapability> _navaidCapabilities = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NavaidServiceVolume> _navaidServiceVolumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, char> _enrouteWaypointTypes = new(StringComparer.OrdinalIgnoreCase);

    // Spatial bucket of airports (1° × 1° grid; ~60nm bucket size). Used by
    // FindNearestAirportElevation for terrain-aware AGL lookups when the aircraft
    // is en route and no precise runway is assigned. Each airport is indexed once
    // under its canonical id; FAA/ICAO duplicates are de-duplicated.
    private readonly Dictionary<(int LatBucket, int LonBucket), List<(string Id, double Lat, double Lon, double Elevation)>> _airportSpatialIndex =
    [];
    private readonly Dictionary<string, List<string>> _sidBodies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _sidAllFixes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(string Name, List<string> Fixes)>> _sidTransitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _starBodies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _starAllFixes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(string Name, List<string> Fixes)>> _starTransitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<List<string>>> _airways = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<RunwayInfo>> _runways = new(StringComparer.OrdinalIgnoreCase);

    // Declared landing distance available (feet) per airport (FAA and ICAO id) and zero-padded runway end,
    // only for ends that declare one. Kept off RunwayInfo so no snapshot or recording ever carries it.
    private readonly Dictionary<string, Dictionary<string, double>> _declaredLandingDistancesFt = new(StringComparer.OrdinalIgnoreCase);

    // AP/1B military training route points, kept out of _navDb on purpose. Both public projections
    // of _navDb — AllFixNames (autocomplete, the DIST suggester, PhoneticFixMatcher, the scope's fix
    // overlay, and FRD anchoring via ScopeMapSource) and GetFixTuples (FRD nearest-
    // fix search) — would otherwise have to filter roughly 7,000 synthetic names out, and a future
    // third projection would silently leak them. Holding them separately means a real fix always
    // wins a name clash by construction, and GetFixPosition consults these only after a miss.
    private readonly Dictionary<string, (double Lat, double Lon)> _militaryRoutePoints = new(StringComparer.OrdinalIgnoreCase);
    private MilitaryRouteDatabase _militaryRoutes = new([]);

    // Maps every recognized airport identifier (FAA "OAK" or ICAO "KOAK") to the
    // canonical ICAO form (or FAA fallback when no ICAO is published). Built from
    // navData.Airports during BuildIndex; consumed by TryResolveAirport so commands
    // can validate user-typed airport codes and normalize storage.
    private readonly Dictionary<string, string> _airportCanonical = new(StringComparer.OrdinalIgnoreCase);

    // Maps every recognized airport identifier (FAA "OAK" or ICAO "KOAK") to the published
    // FAA identifier. Airports with no FAA id (most non-US fields) are deliberately absent so
    // TryResolveFaaId reports failure and callers can fall back to the raw identifier — the same
    // behavior CRC's display path uses. Built from navData.Airports during BuildIndex.
    private readonly Dictionary<string, string> _airportFaaIds = new(StringComparer.OrdinalIgnoreCase);

    // Airport reference points keyed by canonical id (the _airportCanonical value), kept apart from
    // _navDb because a CIFP navaid takes a bare FAA id there (SAC is the SACRAMENTO VORTAC, not
    // Sacramento Executive). GetAirportPosition resolves FAA and ICAO ids to this map.
    private readonly Dictionary<string, (double Lat, double Lon)> _airportPositions = new(StringComparer.OrdinalIgnoreCase);

    // Pure-letter FAA ids of airports that also have an ICAO id (PAO for KPAO), kept out of _navDb: a navigation token names such an
    // airport only by its ICAO id. A NavData fix takes one of these ids only when it lies within MaxAirportLetterIdFixOffsetNm of that
    // airport (IAD); a farther one (CCR's leftover fix) or a foreign one never does, and no CIFP navaid of a foreign region does
    // either. A domestic CIFP navaid still takes it (SAC is the SACRAMENTO VORTAC).
    private readonly HashSet<string> _icaoAirportLetterIds = new(StringComparer.OrdinalIgnoreCase);

    // How far from its airport's reference point a NavData fix may lie and still take that airport's pure-letter FAA id.
    private const double MaxAirportLetterIdFixOffsetNm = 1.0;

    // CIFP per-airport caches (parsed on first access from the CIFP file)
    private readonly ConcurrentDictionary<string, IReadOnlyList<CifpSidProcedure>> _sidCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<CifpStarProcedure>> _starCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<CifpApproachProcedure>> _approachCache = new(StringComparer.OrdinalIgnoreCase);

    // Supplementary CIFP per-(file, airport) caches: prior-cycle procedures parsed on demand, only when a
    // procedure is absent from the current cycle. Keyed by (file path, airport) so each cycle in the chain
    // caches independently.
    private readonly ConcurrentDictionary<(string Path, string Airport), IReadOnlyList<CifpSidProcedure>> _supplementarySidCache = new();
    private readonly ConcurrentDictionary<(string Path, string Airport), IReadOnlyList<CifpStarProcedure>> _supplementaryStarCache = new();
    private readonly ConcurrentDictionary<(string Path, string Airport), IReadOnlyList<CifpApproachProcedure>> _supplementaryApproachCache = new();

    // Supplementary-CIFP approach warnings already logged, keyed by (airport, approach id), so one approach resolved outside
    // the current cycle warns once per instance rather than on every read of a clearance that re-resolves its procedure.
    private readonly ConcurrentDictionary<string, bool> _supplementaryApproachWarned = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, double?> _airportMagVarCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, (double Lat, double Lon)>> _terminalWaypointCache = new(
        StringComparer.OrdinalIgnoreCase
    );

    private readonly string _cifpFilePath;

    /// <summary>
    /// Landing threshold elevation (feet MSL) per (ICAO airport, runway end), from the CIFP. Empty when
    /// no CIFP is available, in which case runway ends fall back to airport elevation.
    /// </summary>
    private readonly IReadOnlyDictionary<(string Airport, string Runway), double> _runwayThresholdElevationsFt =
        new Dictionary<(string, string), double>();

    /// <summary>
    /// ILS category (1, 2 or 3) per (ICAO airport, runway end), from the CIFP localizer records. Empty when no CIFP is
    /// available; an end without an ILS category has no entry.
    /// </summary>
    private readonly IReadOnlyDictionary<(string Airport, string Runway), int> _localizerCategories = new Dictionary<(string, string), int>();

    /// <summary>
    /// Each localizer's own magnetic variation (east-positive degrees) per (ICAO airport, localizer identifier), from the
    /// CIFP localizer records. Empty when no CIFP is available.
    /// </summary>
    private readonly IReadOnlyDictionary<(string Airport, string Localizer), double> _localizerDeclinations =
        new Dictionary<(string, string), double>();

    // Supplementary CIFP chain (newest→oldest cached prior cycles, plus any bundle) consulted when a
    // procedure is absent from the current cycle. Empty when no older source is available.
    private readonly IReadOnlyList<string> _supplementaryCifpFilePaths;

    // ARTCC-supplied CIFP fragments, parsed eagerly at construction and keyed by normalized airport.
    // Consulted after the current cycle and before the supplementary chain, so a pinned procedure resolves
    // identically on every deployment regardless of which prior cycles that machine happens to have cached.
    private readonly Dictionary<string, CustomAirportProcedures> _customProcedures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Paths of the loaded ARTCC procedure fragments. <see cref="ApproachGateDatabase"/> parses these
    /// alongside the primary CIFP so a pinned approach's FAF still yields a real gate distance.
    /// </summary>
    public IReadOnlyList<string> CustomProcedureFilePaths { get; private set; } = [];

    private static readonly ILogger Log = SimLog.CreateLogger("NavigationDatabase");

    private static readonly DefaultSlot _default = new();
    private static readonly AsyncLocal<NavigationDatabase?> _scopedInstance = new();
    private static readonly AsyncLocal<TestHolder?> _testHolder = new();

    // Set once the first per-test holder opens, so a process that never opens one (production) skips the holder lookup.
    private static bool _holdersInUse;

    /// <summary>
    /// Global singleton instance. Returns the async-local scoped override if set, else the per-test
    /// holder's instance if one is open and filled, else the process-wide default, loading it through the
    /// loader registered by <see cref="SetTestDefaultLoader"/> when none is installed. Throws if none is set.
    /// </summary>
    public static NavigationDatabase Instance =>
        InstanceOrNull ?? throw new InvalidOperationException("NavigationDatabase not initialized. Call Initialize() first.");

    /// <summary>
    /// The global instance if initialized (scoped override, else per-test holder, else process-wide
    /// default, loaded through a registered test loader when none is installed), or <c>null</c> if none is
    /// set. Use when a lookup is best-effort and the caller has a fallback — never throws, unlike <see cref="Instance"/>.
    /// </summary>
    public static NavigationDatabase? InstanceOrNull =>
        _scopedInstance.Value ?? (_holdersInUse ? _testHolder.Value?.Db : null) ?? _default.GetOrLoad();

    /// <summary>
    /// The instance already in place (scoped override, else per-test holder, else the installed process-wide default),
    /// never running the registered test loader: what a lookup called while a database builds may read.
    /// </summary>
    private static NavigationDatabase? LoadedInstanceOrNull =>
        _scopedInstance.Value ?? (_holdersInUse ? _testHolder.Value?.Db : null) ?? _default.Installed;

    /// <summary>
    /// Initializes the global singleton with NavData + CIFP. Both are required.
    /// <paramref name="artccsBaseDir"/> overrides the per-ARTCC user-data root (custom fixes,
    /// fix pronunciations, taxi route presets); pass an empty string to skip loading entirely.
    /// </summary>
    public static void Initialize(
        NavDataSet navData,
        string cifpFilePath,
        string? artccsBaseDir = null,
        IReadOnlyList<string>? supplementaryCifpFilePaths = null
    ) => _default.Set(new NavigationDatabase(navData, cifpFilePath, artccsBaseDir, supplementaryCifpFilePaths));

    /// <summary>
    /// Sets the process-wide default instance (for production and test initialization).
    /// </summary>
    public static void SetInstance(NavigationDatabase db) => _default.Set(db);

    /// <summary>
    /// Registers a loader for a test assembly, run once on the first read that finds no scoped override, no
    /// filled per-test holder and no installed default; its result becomes the process-wide default, so a
    /// later <see cref="SetInstance"/> still replaces it. With no loader registered, an empty read is unchanged.
    /// </summary>
    /// <param name="loader">Builds the navigation database the test assembly reads by default.</param>
    public static void SetTestDefaultLoader(Func<NavigationDatabase> loader) => _default.SetLoader(loader);

    /// <summary>
    /// The process-wide default: an installed instance, else the result of the registered loader, which runs at
    /// most once however many threads read at the same moment.
    /// </summary>
    internal sealed class DefaultSlot
    {
        private NavigationDatabase? _installed;
        private Lazy<NavigationDatabase>? _loaded;

        public void Set(NavigationDatabase db) => Volatile.Write(ref _installed, db);

        /// <summary>The installed instance, without running the loader.</summary>
        public NavigationDatabase? Installed => Volatile.Read(ref _installed);

        public void SetLoader(Func<NavigationDatabase> loader) =>
            Volatile.Write(ref _loaded, new Lazy<NavigationDatabase>(loader, LazyThreadSafetyMode.ExecutionAndPublication));

        /// <summary>The installed instance, else the loader's result (installed as the default), else <c>null</c>.</summary>
        public NavigationDatabase? GetOrLoad()
        {
            NavigationDatabase? installed = Volatile.Read(ref _installed);
            if (installed is not null)
            {
                return installed;
            }

            Lazy<NavigationDatabase>? loaded = Volatile.Read(ref _loaded);
            if (loaded is null)
            {
                return null;
            }

            // An instance installed while the loader ran wins, as it would had it been set a moment later.
            NavigationDatabase db = loaded.Value;
            return Interlocked.CompareExchange(ref _installed, db, null) ?? db;
        }
    }

    /// <summary>
    /// Sets an async-local override visible only to the current async execution context, taking
    /// precedence over the per-test holder and the process-wide default. Other threads and tests are
    /// unaffected. Returns an <see cref="IDisposable"/> that restores the override it replaced on dispose,
    /// so scopes nest.
    /// </summary>
    public static IDisposable ScopedOverride(NavigationDatabase db)
    {
        var scope = new OverrideScope(_scopedInstance.Value);
        _scopedInstance.Value = db;
        return scope;
    }

    private sealed class OverrideScope(NavigationDatabase? previous) : IDisposable
    {
        public void Dispose() => _scopedInstance.Value = previous;
    }

    /// <summary>
    /// Opens an empty per-test holder in the current async execution context, for a test framework hook
    /// to call before each test. Unlike <see cref="ScopedOverride"/>, the holder is a shared reference, so
    /// an instance placed in it by <see cref="SetTestInstance"/> inside an async helper is still visible to
    /// the caller after the helper returns.
    /// </summary>
    /// <returns>A handle that restores the holder it replaced on dispose, so holders nest.</returns>
    public static IDisposable OpenTestHolder()
    {
        _holdersInUse = true;
        var scope = new TestHolderScope(_testHolder.Value);
        _testHolder.Value = new TestHolder();
        return scope;
    }

    /// <summary>
    /// Places <paramref name="db"/> in the per-test holder opened by <see cref="OpenTestHolder"/>, where it
    /// takes precedence over the process-wide default for the rest of the test; a <see cref="ScopedOverride"/> still wins inside its scope.
    /// </summary>
    /// <param name="db">The navigation database the current test reads.</param>
    /// <exception cref="InvalidOperationException">No holder is open in this execution context.</exception>
    public static void SetTestInstance(NavigationDatabase db)
    {
        TestHolder holder =
            _testHolder.Value
            ?? throw new InvalidOperationException(
                "No per-test NavigationDatabase holder is open: register the test assembly's hook that calls OpenTestHolder before each test."
            );
        holder.Db = db;
    }

    private sealed class TestHolder
    {
        public NavigationDatabase? Db { get; set; }
    }

    private sealed class TestHolderScope(TestHolder? previous) : IDisposable
    {
        public void Dispose() => _testHolder.Value = previous;
    }

    /// <summary>
    /// Constructs a NavigationDatabase from NavData + CIFP plus an optional override path
    /// for the per-ARTCC user-data root. <paramref name="artccsBaseDir"/> defaults to
    /// <c>{AppContext.BaseDirectory}/Data/ARTCCs</c>; pass an empty string to skip loading
    /// per-ARTCC data entirely.
    /// </summary>
    public NavigationDatabase(
        NavDataSet navData,
        string cifpFilePath,
        string? artccsBaseDir = null,
        IReadOnlyList<string>? supplementaryCifpFilePaths = null
    )
    {
        _cifpFilePath = cifpFilePath;
        // Keep only existing files that aren't the primary; preserve the caller's newest→oldest order.
        _supplementaryCifpFilePaths =
        [
            .. (supplementaryCifpFilePaths ?? [])
                .Where(p => File.Exists(p) && !string.Equals(p, cifpFilePath, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
        artccsBaseDir ??= Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs");

        // Before BuildIndex: it stamps each runway end's elevation, and the per-end landing threshold
        // elevations only exist in the CIFP.
        CifpParser.CifpRunwayEnds runwayEnds = LoadCifpRunwayEnds(cifpFilePath);
        _runwayThresholdElevationsFt = runwayEnds.ThresholdElevationsFt;
        _localizerCategories = runwayEnds.LocalizerCategories;
        _localizerDeclinations = runwayEnds.LocalizerDeclinations;
        BuildIndex(navData);
        BuildProcedureIndex(navData);
        LoadCifpNavaids(cifpFilePath);
        LoadCifpEnrouteWaypointTypes(cifpFilePath);
        LoadCustomProcedures(artccsBaseDir);
        LoadCustomFixes(artccsBaseDir);
        // After LoadCustomFixes so a name clash is detected against every real fix, and before
        // AllFixNames is built at the end of this constructor.
        LoadMilitaryRoutes(MilitaryRouteDatabase.Default);
        LoadFixPronunciations(artccsBaseDir);
        LoadGatePronunciations(artccsBaseDir);
        LoadProcedurePronunciations(artccsBaseDir);
        InitialContactTransfers = LoadInitialContactTransfers(artccsBaseDir);
        SectorSlices = LoadSectorSlices(artccsBaseDir);
        WakeDirectives = LoadWakeDirectives(artccsBaseDir);
        AirportSidecars = LoadAirportSidecars(artccsBaseDir, AirportKey);
        Odps = LoadOdps(artccsBaseDir, AirportKey);
        AllFixNames = BuildSortedNames();
    }

    /// <summary>
    /// Private constructor for <see cref="ForTesting"/>. Skips NavData/CIFP loading.
    /// </summary>
    private NavigationDatabase(string cifpFilePath)
    {
        _cifpFilePath = cifpFilePath;
        _supplementaryCifpFilePaths = [];
        InitialContactTransfers = InitialContactTransferCatalog.Empty;
        SectorSlices = SectorSliceCatalog.Empty;
        WakeDirectives = WakeDirectiveCatalog.Empty;
        AirportSidecars = AirportSidecarCatalog.Empty;
        Odps = OdpCatalog.Empty;
        AllFixNames = [];
    }

    /// <summary>
    /// Unified per-airport ground sidecars, loaded from <c>Data/ARTCCs/{ARTCC}/Airports/*.json</c> at
    /// construction. Carries per-airport ground-routing overrides — avoided taxiways (consulted by
    /// <see cref="Yaat.Sim.Data.Airport.Pathfinding.SearchContext"/> for auto-routes only) and preset
    /// taxi routes (consumed by the client's aircraft right-click menu).
    /// </summary>
    public AirportSidecarCatalog AirportSidecars { get; private set; }

    /// <summary>
    /// A copy of this database that reads <paramref name="sidecars"/> in place of its own airport sidecars and shares everything
    /// else: for a test that declares a sidecar entry in itself (a <c>crossingPairs</c> pair over a real layout) and installs the
    /// copy with <see cref="ScopedOverride"/>.
    /// </summary>
    public NavigationDatabase WithAirportSidecars(AirportSidecarCatalog sidecars)
    {
        var copy = (NavigationDatabase)MemberwiseClone();
        copy.AirportSidecars = sidecars;
        return copy;
    }

    /// <summary>
    /// The FAA textual obstacle departure procedures, indexed from <c>Data/ARTCCs/{ARTCC}/Odps/*.json</c> at construction and read
    /// per airport on its first lookup. Empty for a <see cref="ForTesting"/> database.
    /// </summary>
    public OdpCatalog Odps { get; private set; }

    /// <summary>
    /// A copy of this database that reads <paramref name="odps"/> in place of its own obstacle departure procedures and shares
    /// everything else: for a test that installs the copy with <see cref="ScopedOverride"/>.
    /// </summary>
    public NavigationDatabase WithOdps(OdpCatalog odps)
    {
        var copy = (NavigationDatabase)MemberwiseClone();
        copy.Odps = odps;
        return copy;
    }

    /// <summary>
    /// ARTCC-specific pilot initial-contact transfer exceptions, indexed by ARTCC, airport,
    /// and source/destination position type. Loaded from <c>Data/ARTCCs/{ARTCC}/InitialContactTransfers/*.json</c>.
    /// </summary>
    public InitialContactTransferCatalog InitialContactTransfers { get; }

    /// <summary>
    /// ARTCC sector slices (vertical shelves of center and TRACON sectors with their default owners and TRACON flow rules),
    /// loaded from <c>Data/ARTCCs/{ARTCC}/SectorSlices/index.json</c> and the GeoJSON shapes beside it.
    /// </summary>
    public SectorSliceCatalog SectorSlices { get; }

    /// <summary>
    /// ARTCC-specific wake scoring directives and static waivers, loaded from
    /// <c>Data/ARTCCs/{ARTCC}/WakeDirectives/*.json</c>.
    /// </summary>
    public WakeDirectiveCatalog WakeDirectives { get; }

    /// <summary>
    /// Creates a NavigationDatabase pre-populated with test data. Intended only for unit tests.
    /// <paramref name="cifpFilePath"/> gives it a CIFP file to read terminal waypoints and procedures from; none by default.
    /// </summary>
    public static NavigationDatabase ForTesting(
        IReadOnlyDictionary<string, (double Lat, double Lon)>? fixes = null,
        IReadOnlyList<RunwayInfo>? runways = null,
        IReadOnlyDictionary<string, IReadOnlyList<CifpApproachProcedure>>? approachesByAirport = null,
        IReadOnlyDictionary<string, double>? elevations = null,
        IReadOnlyList<CifpSidProcedure>? sids = null,
        IReadOnlyList<CifpStarProcedure>? stars = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? starBodies = null,
        IReadOnlyDictionary<string, IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>>? starTransitions = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? airways = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? sidBodies = null,
        IReadOnlyDictionary<string, IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>>? sidTransitions = null,
        IReadOnlyDictionary<string, string>? airports = null,
        IReadOnlyDictionary<string, (double Lat, double Lon)>? airportPositions = null,
        MilitaryRouteDatabase? militaryRoutes = null,
        string? cifpFilePath = null
    )
    {
        var db = new NavigationDatabase(cifpFilePath ?? "");

        // Auto-derive recognized airports from runways, approachesByAirport, and elevations
        // so tests that pre-seed those don't also have to hand-roll an airports map. Explicit
        // `airports` entries override.
        if (runways is not null)
        {
            foreach (RunwayInfo rwy in runways)
            {
                if (!string.IsNullOrEmpty(rwy.AirportId))
                {
                    db._airportCanonical.TryAdd(rwy.AirportId, rwy.AirportId);
                }
            }
        }

        if (approachesByAirport is not null)
        {
            foreach (string key in approachesByAirport.Keys)
            {
                if (!string.IsNullOrEmpty(key))
                {
                    db._airportCanonical.TryAdd(key, key);
                }
            }
        }

        if (elevations is not null)
        {
            foreach (string key in elevations.Keys)
            {
                if (!string.IsNullOrEmpty(key))
                {
                    db._airportCanonical.TryAdd(key, key);
                }
            }
        }

        if (airports is not null)
        {
            foreach ((string? input, string? canonical) in airports)
            {
                if (!string.IsNullOrEmpty(input) && !string.IsNullOrEmpty(canonical))
                {
                    db._airportCanonical[input] = canonical;
                }
            }
        }

        // Derive FAA ids from every airport recognized above. Tests seed identifiers in whichever
        // form they use, so the K-strip approximation is the best available here — the real index
        // built from navData carries published FAA ids. Without this, TryResolveFaaId would report
        // failure for every airport in every test that uses ForTesting.
        foreach (string key in db._airportCanonical.Keys)
        {
            db._airportFaaIds.TryAdd(key, StripConusK(key));
        }

        if (fixes is not null)
        {
            foreach ((string? name, (double Lat, double Lon) pos) in fixes)
            {
                db._navDb[name] = pos;
            }
        }

        if (runways is not null)
        {
            foreach (RunwayInfo rwy in runways)
            {
                void Index(string key)
                {
                    if (!db._runways.TryGetValue(key, out List<RunwayInfo>? list))
                    {
                        list = [];
                        db._runways[key] = list;
                    }

                    list.Add(rwy);
                }

                Index(rwy.AirportId);
            }
        }

        if (approachesByAirport is not null)
        {
            foreach ((string? airportCode, IReadOnlyList<CifpApproachProcedure>? procedures) in approachesByAirport)
            {
                string normalized = db.AirportKey(airportCode);
                db._approachCache[normalized] = procedures;
            }
        }

        if (elevations is not null)
        {
            foreach ((string? code, double elev) in elevations)
            {
                db._elevations[code] = elev;
            }
        }

        if (airportPositions is not null)
        {
            foreach ((string? code, (double Lat, double Lon) pos) in airportPositions)
            {
                if (string.IsNullOrEmpty(code))
                {
                    continue;
                }
                db._navDb[code] = pos;
                db._airportPositions[code] = pos;
                double elev = elevations is not null && elevations.TryGetValue(code, out double e) ? e : 0;
                db.AddAirportToSpatialIndex(code, pos.Lat, pos.Lon, elev);
            }
        }

        if (sids is not null)
        {
            foreach (CifpSidProcedure sid in sids)
            {
                string key = db.AirportKey(sid.Airport);
                db._sidCache.AddOrUpdate(key, [sid], (_, existing) => [.. existing, sid]);
            }
        }

        if (stars is not null)
        {
            foreach (CifpStarProcedure star in stars)
            {
                string key = db.AirportKey(star.Airport);
                db._starCache.AddOrUpdate(key, [star], (_, existing) => [.. existing, star]);
            }
        }

        if (starBodies is not null)
        {
            foreach ((string? starId, IReadOnlyList<string>? body) in starBodies)
            {
                db._starBodies[starId] = [.. body];
            }
        }

        if (starTransitions is not null)
        {
            foreach ((string? starId, IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? transitions) in starTransitions)
            {
                db._starTransitions[starId] = [.. transitions.Select(t => (t.Name, (List<string>)[.. t.Fixes]))];
            }
        }

        if (airways is not null)
        {
            foreach ((string? airwayId, IReadOnlyList<string>? airwayFixes) in airways)
            {
                db._airways[airwayId] =
                [
                    [.. airwayFixes],
                ];
            }
        }

        if (sidBodies is not null)
        {
            foreach ((string? sidId, IReadOnlyList<string>? body) in sidBodies)
            {
                db._sidBodies[sidId] = [.. body];
            }
        }

        if (sidTransitions is not null)
        {
            foreach ((string? sidId, IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? transitions) in sidTransitions)
            {
                db._sidTransitions[sidId] = [.. transitions.Select(t => (t.Name, (List<string>)[.. t.Fixes]))];
            }
        }

        // Injected rather than read from the singleton, so a test class exercising military routes
        // does not race a parallel class that is mid-construction on the shared default.
        if (militaryRoutes is not null)
        {
            db.LoadMilitaryRoutes(militaryRoutes);
        }

        db.AllFixNames = db.BuildSortedNames();
        return db;
    }

    private IReadOnlyList<(string Name, double Lat, double Lon)>? _fixTuples;

    /// <summary>
    /// Returns all fixes as (Name, Lat, Lon) tuples for FRD resolution. Lazily cached.
    /// </summary>
    public IReadOnlyList<(string Name, double Lat, double Lon)> GetFixTuples() =>
        _fixTuples ??= [.. _navDb.Select(kv => (kv.Key, kv.Value.Lat, kv.Value.Lon))];

    /// <summary>
    /// Every fix whose name starts with <paramref name="namePrefix"/> (ignoring case; an empty prefix matches every fix), nearest
    /// to <paramref name="position"/> first, however far. Reads the same fixes as <see cref="GetFixTuples"/>, so military route
    /// points are never listed.
    /// </summary>
    /// <param name="position">Where distances are measured from.</param>
    /// <param name="namePrefix">The start every listed name has; empty for every fix.</param>
    public IReadOnlyList<NearbyFix> FixesNear(LatLon position, string namePrefix)
    {
        List<NearbyFix> near = [];
        foreach ((string name, double lat, double lon) in GetFixTuples())
        {
            if (name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
            {
                var fixPosition = new LatLon(lat, lon);
                near.Add(new NearbyFix(name, fixPosition, GeoMath.DistanceNm(position, fixPosition)));
            }
        }

        near.Sort(NearestFirst);
        return near;
    }

    /// <summary>
    /// Every fix within <paramref name="radiusNm"/> of <paramref name="position"/>, nearest first, ties by name as
    /// <see cref="FixesNear"/> breaks them. Only the fixes inside the radius are kept and sorted, so a small radius costs one
    /// latitude check per fix and no sort of the whole database. Reads the same fixes as <see cref="GetFixTuples"/>.
    /// </summary>
    /// <param name="position">Where distances are measured from.</param>
    /// <param name="radiusNm">The farthest a listed fix is, in nautical miles.</param>
    public IReadOnlyList<NearbyFix> FixesWithin(LatLon position, double radiusNm)
    {
        double latitudeSpan = radiusNm / 60.0;
        List<NearbyFix> near = [];
        foreach ((string name, double lat, double lon) in GetFixTuples())
        {
            if (Math.Abs(lat - position.Lat) > latitudeSpan)
            {
                continue;
            }

            var fixPosition = new LatLon(lat, lon);
            double distanceNm = GeoMath.DistanceNm(position, fixPosition);
            if (distanceNm <= radiusNm)
            {
                near.Add(new NearbyFix(name, fixPosition, distanceNm));
            }
        }

        near.Sort(NearestFirst);
        return near;
    }

    /// <summary>
    /// Every radial navaid (<see cref="IsRadialNavaid"/>: a VOR, VORTAC or TACAN) whose name starts with
    /// <paramref name="namePrefix"/> (ignoring case; an empty prefix matches every one), nearest to <paramref name="position"/>
    /// first, however far, ties by name as <see cref="FixesNear"/> breaks them.
    /// </summary>
    /// <param name="position">Where distances are measured from.</param>
    /// <param name="namePrefix">The start every listed name has; empty for every radial navaid.</param>
    public IReadOnlyList<NearbyFix> NavaidsNear(LatLon position, string namePrefix)
    {
        List<NearbyFix> near = [];
        foreach ((string name, double lat, double lon) in GetFixTuples())
        {
            if (name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase) && IsRadialNavaid(name))
            {
                var navaidPosition = new LatLon(lat, lon);
                near.Add(new NearbyFix(name, navaidPosition, GeoMath.DistanceNm(position, navaidPosition)));
            }
        }

        near.Sort(NearestFirst);
        return near;
    }

    private Dictionary<string, List<string>>? _airwaysByFix;

    /// <summary>
    /// The airways (military training routes left out) that pass through any of <paramref name="routeFixes"/>, however far, or
    /// any fix within <paramref name="radiusNm"/> of <paramref name="position"/>, each once with its nearest such fix, ordered by
    /// that fix's distance from <paramref name="position"/>, ties by id. A route fix without a position adds nothing.
    /// </summary>
    /// <param name="routeFixes">The fixes of the aircraft's route, whose airways are listed at any distance.</param>
    /// <param name="position">Where distances are measured from.</param>
    /// <param name="radiusNm">How far from <paramref name="position"/> a fix brings its airways.</param>
    public IReadOnlyList<NearbyAirway> AirwaysNear(IReadOnlyList<string> routeFixes, LatLon position, double radiusNm)
    {
        Dictionary<string, List<string>> byFix = _airwaysByFix ??= BuildAirwaysByFix();
        var nearest = new Dictionary<string, NearbyFix>(StringComparer.OrdinalIgnoreCase);

        void Consider(NearbyFix fix)
        {
            if (!byFix.TryGetValue(fix.Name, out List<string>? airways))
            {
                return;
            }

            foreach (string airway in airways)
            {
                if (!nearest.TryGetValue(airway, out NearbyFix? held) || (NearestFirst(fix, held) < 0))
                {
                    nearest[airway] = fix;
                }
            }
        }

        foreach (string routeFix in routeFixes)
        {
            if (GetFixPosition(routeFix) is (double lat, double lon))
            {
                var fixPosition = new LatLon(lat, lon);
                Consider(new NearbyFix(routeFix.ToUpperInvariant(), fixPosition, GeoMath.DistanceNm(position, fixPosition)));
            }
        }

        foreach ((string name, double lat, double lon) in GetFixTuples())
        {
            var fixPosition = new LatLon(lat, lon);
            double distance = GeoMath.DistanceNm(position, fixPosition);
            if (distance <= radiusNm)
            {
                Consider(new NearbyFix(name, fixPosition, distance));
            }
        }

        List<NearbyAirway> listed = [.. nearest.Select(pair => new NearbyAirway(pair.Key, pair.Value))];
        listed.Sort(
            (a, b) =>
                (a.JoinFix.DistanceNm != b.JoinFix.DistanceNm)
                    ? a.JoinFix.DistanceNm.CompareTo(b.JoinFix.DistanceNm)
                    : string.CompareOrdinal(a.Id, b.Id)
        );
        return listed;
    }

    /// <summary>Nearest first, ties by name.</summary>
    private static int NearestFirst(NearbyFix a, NearbyFix b) =>
        (a.DistanceNm != b.DistanceNm) ? a.DistanceNm.CompareTo(b.DistanceNm) : string.CompareOrdinal(a.Name, b.Name);

    /// <summary>
    /// Each fix's airways, military training routes left out, from <see cref="AirwayIds"/> and every fragment
    /// <see cref="GetAirwayFragments"/> lists.
    /// </summary>
    private Dictionary<string, List<string>> BuildAirwaysByFix()
    {
        var byFix = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string airway in AirwayIds)
        {
            if (IsMilitaryRoute(airway))
            {
                continue;
            }

            foreach (string fix in GetAirwayFragments(airway).SelectMany(fragment => fragment))
            {
                IndexAirwayAtFix(byFix, fix, airway);
            }
        }

        return byFix;
    }

    /// <summary>Adds <paramref name="airway"/> to <paramref name="fix"/>'s airways, once.</summary>
    private static void IndexAirwayAtFix(Dictionary<string, List<string>> byFix, string fix, string airway)
    {
        if (!byFix.TryGetValue(fix, out List<string>? airways))
        {
            airways = [];
            byFix[fix] = airways;
        }

        if (!airways.Contains(airway, StringComparer.OrdinalIgnoreCase))
        {
            airways.Add(airway);
        }
    }

    public int Count => _navDb.Count;

    /// <summary>
    /// Sorted array of all fix names, for prefix-search autocomplete.
    /// </summary>
    public string[] AllFixNames { get; private set; }

    /// <summary>
    /// Speech-recognition patterns for custom fixes that declared a <c>spokenPatterns</c> field
    /// in their JSON. Used by the speech pipeline's <see cref="Speech.PhraseologyMapper"/> to
    /// collapse multi-token natural-language references (e.g. "the runway 30 numbers") into a
    /// single canonical-alias token before rule matching.
    /// </summary>
    public IReadOnlyList<Speech.CustomFixSpeechPattern> CustomFixSpeechPatterns => _customFixSpeechPatterns;

    private readonly List<Speech.CustomFixSpeechPattern> _customFixSpeechPatterns = [];

    /// <summary>
    /// Every custom fix loaded from an airport's <c>&lt;faa&gt;-landmarks.json</c> that has a position and at least one
    /// non-blank spoken pattern, with that airport. Read by the speech-to-text context layer.
    /// </summary>
    public IReadOnlyList<CustomFixLandmark> CustomFixLandmarks => _customFixLandmarks;

    private readonly List<CustomFixLandmark> _customFixLandmarks = [];

    /// <summary>
    /// Phonetic pronunciation hints for fixes whose spelling doesn't match their spoken form.
    /// Keyed by canonical uppercase fix name; each entry lists one or more phonetic spellings.
    /// Used by <see cref="BuildWhisperPronunciationHint"/> to seed Whisper's <c>initial_prompt</c>
    /// when a programmed fix has a hint.
    /// </summary>
    private readonly Dictionary<string, List<string>> _fixPronunciations = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Friendly natural-language names for custom fixes, keyed by every alias the fix declared.
    /// Sourced from the <c>name</c> field of <c>CustomFixes/*.json</c> definitions. Used by
    /// pilot speech to render aliases like <c>OAK30NUM</c> as "Oakland Runway 30 Numbers"
    /// instead of letter-by-letter.
    /// </summary>
    private readonly Dictionary<string, string> _customFixNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Human-readable display names for fixes that carry a <c>displayName</c> in
    /// <c>FixPronunciations/*.json</c> (e.g. <c>VPCBT</c> → "Lake Chabot"). Distinct from
    /// <see cref="_fixPronunciations"/>, which also holds phonetic-only spelling hints that must
    /// never appear in terminal text. Used by operator-facing command responses and pilot readbacks.
    /// </summary>
    private readonly Dictionary<string, string> _fixDisplayNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gate and spot spoken forms and named ground places from <c>GatePronunciations/*.json</c>, keyed by
    /// <see cref="NormalizeAirport"/>. Read by the speech-to-text context layer only.
    /// </summary>
    private readonly Dictionary<string, AirportGroundPronunciations> _groundPronunciations = new(StringComparer.Ordinal);

    /// <summary>
    /// Spoken base names of SIDs and STARs from <c>ProcedurePronunciations/*.json</c>, keyed by base name (<c>NIMI</c> →
    /// "nimitz"). Read by pilot speech and the speech-to-text context.
    /// </summary>
    private readonly Dictionary<string, List<string>> _procedurePronunciations = new(StringComparer.OrdinalIgnoreCase);

    private sealed class AirportGroundPronunciations
    {
        public Dictionary<string, List<string>> Gates { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> Spots { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<GroundPlaceDefinition> Places { get; } = [];
    }

    // ──────────────────────────────────────────────
    //  NavData lookups (eagerly built)
    // ──────────────────────────────────────────────

    public (double Lat, double Lon)? GetFixPosition(string name)
    {
        if (_navDb.TryGetValue(name, out (double Lat, double Lon) pos))
        {
            return pos;
        }

        // Military route points resolve here but are absent from AllFixNames and GetFixTuples, so
        // an expanded route flies and draws while ~7,000 synthetic names stay out of autocomplete
        // and out of FRD anchoring. A real fix of the same name always wins, since _navDb is first.
        return _militaryRoutePoints.TryGetValue(name, out (double Lat, double Lon) militaryPos) ? militaryPos : null;
    }

    /// <summary>
    /// Resolves a command-argument fix name for an aircraft: <see cref="GetFixPosition(string)"/> first, exactly as
    /// today (NavData, then the military route points), then the CIFP terminal waypoints of the destination airport,
    /// then those of the departure airport. A name found nowhere in that scope returns null.
    /// </summary>
    /// <param name="name">The fix name.</param>
    /// <param name="ctx">The aircraft's airports; <see cref="FixResolutionContext.None"/> for no terminal fallback.</param>
    public (double Lat, double Lon)? GetFixPosition(string name, FixResolutionContext ctx)
    {
        if (GetFixPosition(name) is { } pos)
        {
            return pos;
        }

        if ((ctx.Destination is { } destination) && TryGetTerminalWaypoint(destination, name, out (double Lat, double Lon) destPos))
        {
            return destPos;
        }

        if ((ctx.Departure is { } departure) && TryGetTerminalWaypoint(departure, name, out (double Lat, double Lon) depPos))
        {
            return depPos;
        }

        return null;
    }

    /// <summary>
    /// Looks up one airport's CIFP terminal waypoint (subsection C), reading and caching that airport's records on
    /// first access. False when this database has no CIFP file, the airport is empty, or the airport has no such waypoint.
    /// </summary>
    /// <param name="airport">The airport, FAA ("BCT") or ICAO ("KBCT") id.</param>
    /// <param name="ident">The waypoint identifier.</param>
    /// <param name="pos">The waypoint's position when found.</param>
    public bool TryGetTerminalWaypoint(string airport, string ident, out (double Lat, double Lon) pos)
    {
        pos = default;
        if (string.IsNullOrWhiteSpace(airport) || string.IsNullOrWhiteSpace(ident) || !HasCifpFile)
        {
            return false;
        }

        string icao = CifpIdent(_cifpFilePath, airport);
        IReadOnlyDictionary<string, (double Lat, double Lon)> waypoints = _terminalWaypointCache.GetOrAdd(
            icao,
            key => CifpParser.ParseTerminalWaypoints(_cifpFilePath, key)
        );
        return waypoints.TryGetValue(ident.Trim(), out pos);
    }

    /// <summary>
    /// Returns an airport's reference point for an FAA ("SAC") or ICAO ("KSAC") identifier.
    /// <para>
    /// Use this wherever the identifier means an airport. <see cref="GetFixPosition(string)"/> answers a route
    /// token, and a bare FAA id that also names a CIFP navaid resolves there to the navaid: "SAC" is the
    /// SACRAMENTO VORTAC, 4.97 nm from Sacramento Executive. A pure-letter FAA id of an airport with an ICAO id
    /// names no fix there ("PAO"; "KPAO" names the airport) unless a NavData fix of that id lies within 1 nm of the airport
    /// ("IAD" is that fix).
    /// </para>
    /// </summary>
    /// <param name="id">The airport identifier, FAA or ICAO form, case-insensitive.</param>
    /// <returns>The airport reference point, or null when the identifier names no known airport.</returns>
    public (double Lat, double Lon)? GetAirportPosition(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        string key = id.Trim();
        if (_airportCanonical.TryGetValue(key, out string? canonical) && _airportPositions.TryGetValue(canonical, out (double Lat, double Lon) pos))
        {
            return pos;
        }

        return _airportPositions.TryGetValue(key, out (double Lat, double Lon) direct) ? direct : null;
    }

    /// <summary>
    /// The position of a place a scope entry, an ERAM location or a spawn names: a fix as <see cref="GetFixPosition(string)"/>
    /// resolves it, else an airport by any of its ids (<see cref="GetAirportPosition"/>), so a bare FAA id that names no fix
    /// ("PAO") still names its airport. Never for a token a pilot flies, which names an airport only by its ICAO id.
    /// </summary>
    /// <param name="name">The fix or airport identifier, case-insensitive.</param>
    public (double Lat, double Lon)? GetFixOrAirportPosition(string name) => GetFixPosition(name) ?? GetAirportPosition(name);

    /// <summary>
    /// Resolves a route token to a position, accepting either a fix name or a fix/radial/distance.
    /// <para>
    /// FRD resolution is restricted to the full <c>{FIX}{radial:3}{distance:3}</c> form on purpose.
    /// <see cref="FrdResolver.ParseFrd"/> also accepts a radial-only <c>{FIX}{radial:3}</c> shape,
    /// which matches any five-plus-character identifier ending in three digits and would resolve a
    /// real fix of that shape to its anchor's position instead of its own.
    /// </para>
    /// </summary>
    public (double Lat, double Lon)? ResolveFixOrFrd(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        (double Lat, double Lon)? position = GetFixPosition(token);
        if (position is not null)
        {
            return position;
        }

        (string Fix, int? Radial, int? Distance)? parsed = FrdResolver.ParseFrd(token);
        if (parsed is null || parsed.Value.Radial is null || parsed.Value.Distance is null)
        {
            return null;
        }

        LatLon? resolved = FrdResolver.Resolve(token, this);
        return resolved is null ? null : (resolved.Value.Lat, resolved.Value.Lon);
    }

    /// <summary>
    /// Returns the friendly natural-language name for a custom fix alias (e.g. <c>OAK30NUM</c>
    /// → "Oakland Runway 30 Numbers"), or null if the alias isn't a registered custom fix.
    /// </summary>
    public string? GetCustomFixName(string alias) => _customFixNames.TryGetValue(alias, out string? name) ? name : null;

    /// <summary>
    /// Returns phonetic pronunciations for a fix, or an empty list if none are registered. Used
    /// by the speech pipeline to bias Whisper's decoder toward both canonical and phonetic spellings
    /// of non-obviously-pronounced fix names.
    /// </summary>
    public IReadOnlyList<string> GetFixPronunciations(string fix) => _fixPronunciations.TryGetValue(fix, out List<string>? list) ? list : [];

    /// <summary>The registered spoken forms of a gate (parking) name at an airport, in file order; empty when none.</summary>
    /// <param name="airport">The airport, FAA or ICAO form, any case.</param>
    /// <param name="gateName">The layout gate name, any case.</param>
    public IReadOnlyList<string> GetGatePronunciations(string airport, string gateName) =>
        ((GroundPronunciationsFor(airport) is { } ground) && ground.Gates.TryGetValue(gateName.Trim(), out List<string>? list))
            ? list.AsReadOnly()
            : [];

    /// <summary>The registered spoken forms of a spot name at an airport, in file order; empty when none.</summary>
    /// <param name="airport">The airport, FAA or ICAO form, any case.</param>
    /// <param name="spotName">The layout spot name, any case.</param>
    public IReadOnlyList<string> GetSpotPronunciations(string airport, string spotName) =>
        ((GroundPronunciationsFor(airport) is { } ground) && ground.Spots.TryGetValue(spotName.Trim(), out List<string>? list))
            ? list.AsReadOnly()
            : [];

    /// <summary>The airport's named ground places (FBOs, ramps, bays), in file order; empty when none.</summary>
    /// <param name="airport">The airport, FAA or ICAO form, any case.</param>
    public IReadOnlyList<GroundPlaceDefinition> GetGroundPlaces(string airport) => GroundPronunciationsFor(airport)?.Places.AsReadOnly() ?? [];

    /// <summary>The registered spoken forms of a SID or STAR base name ("NIMI" → "nimitz"), in file order; empty when none.</summary>
    /// <param name="procedureBaseName">The procedure id without its version digits, any case.</param>
    public IReadOnlyList<string> GetProcedurePronunciations(string procedureBaseName) =>
        _procedurePronunciations.TryGetValue(procedureBaseName.Trim(), out List<string>? list) ? list.AsReadOnly() : [];

    private AirportGroundPronunciations? GroundPronunciationsFor(string airport) =>
        _groundPronunciations.TryGetValue(AirportKey(airport), out AirportGroundPronunciations? ground) ? ground : null;

    /// <summary>
    /// Returns the natural-language label for a fix used in spoken traffic advisories: the first
    /// registered pronunciation (e.g. <c>VPCOL</c> → "Oakland Colliseum"), then a custom-fix name
    /// (e.g. <c>OAK30NUM</c> → "Oakland Runway 30 Numbers"), falling back to the raw identifier.
    /// </summary>
    public string GetFixFriendlyName(string fix)
    {
        IReadOnlyList<string> pronunciations = GetFixPronunciations(fix);
        if ((pronunciations.Count > 0) && !string.IsNullOrWhiteSpace(pronunciations[0]))
        {
            return pronunciations[0];
        }

        return GetCustomFixName(fix) ?? fix;
    }

    /// <summary>
    /// Returns the human-readable display name for a fix used in operator-facing terminal text
    /// (command responses, pilot readbacks): an authored <c>displayName</c> from
    /// <c>FixPronunciations/*.json</c> (e.g. <c>VPCBT</c> → "Lake Chabot"), then a custom-fix name
    /// (e.g. <c>OAK30NUM</c> → "Oakland Runway 30 Numbers"), or <c>null</c> when the fix has neither.
    /// Deliberately does NOT fall back to phonetic pronunciations (so "see rah" never leaks into
    /// the display) nor to navaid/airport names (global NavData, not per-ARTCC friendly data).
    /// </summary>
    public string? GetFixDisplayName(string fix)
    {
        if (string.IsNullOrWhiteSpace(fix))
        {
            return null;
        }

        string trimmed = fix.Trim();
        if (_fixDisplayNames.TryGetValue(trimmed, out string? displayName))
        {
            return displayName;
        }

        return GetCustomFixName(trimmed);
    }

    /// <summary>
    /// Composes a Whisper <c>initial_prompt</c> fragment containing the phonetic pronunciations of
    /// any programmed fixes that have hints registered. The returned string is a space-separated
    /// list of pronunciations ready to be concatenated to the rest of the prompt — callers are
    /// responsible for the surrounding whitespace. Returns the empty string when no programmed
    /// fixes have hints.
    ///
    /// Fixes themselves are NOT emitted — the caller already includes canonical fix names in the
    /// prompt. This method only appends the phonetic variants so Whisper sees both forms.
    /// </summary>
    public string BuildWhisperPronunciationHint(IEnumerable<string> programmedFixes)
    {
        if (_fixPronunciations.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        foreach (string fix in programmedFixes)
        {
            if (string.IsNullOrWhiteSpace(fix))
            {
                continue;
            }

            if (_fixPronunciations.TryGetValue(fix, out List<string>? pronunciations))
            {
                parts.AddRange(pronunciations);
            }
        }

        return parts.Count == 0 ? string.Empty : string.Join(' ', parts);
    }

    public double? GetAirportElevation(string code)
    {
        if (_elevations.TryGetValue(code, out double elev))
        {
            return elev;
        }

        // US ICAO (4-letter, K-prefix) → FAA (3-letter) fallback.
        if (code.Length == 4 && code.StartsWith('K') && _elevations.TryGetValue(code[1..], out double byFaa))
        {
            return byFaa;
        }

        // FAA (3-letter) → US ICAO (K-prefix) fallback.
        if (code.Length == 3 && _elevations.TryGetValue("K" + code, out double byIcao))
        {
            return byIcao;
        }

        return null;
    }

    /// <summary>
    /// Returns the published airport name (raw NavData form, typically all-caps like
    /// "METROPOLITAN OAKLAND INTL") for <paramref name="code"/>, or <c>null</c> if the
    /// code is unknown or the airport has no name. Callers that surface this to humans
    /// should title-case the result.
    /// </summary>
    public string? GetAirportName(string code)
    {
        if (_airportNames.TryGetValue(code, out string? name))
        {
            return name;
        }
        if (code.Length == 4 && code.StartsWith('K') && _airportNames.TryGetValue(code[1..], out string? byFaa))
        {
            return byFaa;
        }
        if (code.Length == 3 && _airportNames.TryGetValue("K" + code, out string? byIcao))
        {
            return byIcao;
        }
        return null;
    }

    /// <summary>
    /// Returns the elevation (ft MSL) of the nearest airport to <paramref name="position"/>
    /// within <paramref name="maxRangeNm"/>, or <c>null</c> if no airport is within range.
    /// Used as a terrain proxy for STARS / AGL gating when the aircraft has no precise
    /// runway reference. Uses a 1°-bucketed grid; cost is O(airports in 3×3 neighborhood)
    /// for the default 100nm cap.
    /// </summary>
    public double? FindNearestAirportElevation(LatLon position, double maxRangeNm = 100)
    {
        (int latBucket, int lonBucket) = AirportBucketKey(position.Lat, position.Lon);
        (int latRadius, int lonRadius) = BucketSearchRadii(position, maxRangeNm);

        double bestDist = double.MaxValue;
        double? bestElev = null;
        for (int dLat = -latRadius; dLat <= latRadius; dLat++)
        {
            for (int dLon = -lonRadius; dLon <= lonRadius; dLon++)
            {
                if (
                    !_airportSpatialIndex.TryGetValue(
                        (latBucket + dLat, lonBucket + dLon),
                        out List<(string Id, double Lat, double Lon, double Elevation)>? bucket
                    )
                )
                {
                    continue;
                }
                foreach ((string _, double lat, double lon, double elev) in bucket)
                {
                    double dist = GeoMath.DistanceNm(position, new LatLon(lat, lon));
                    if ((dist < bestDist) && (dist <= maxRangeNm))
                    {
                        bestDist = dist;
                        bestElev = elev;
                    }
                }
            }
        }
        return bestElev;
    }

    /// <summary>
    /// Every airport whose reference point lies within <paramref name="maxRangeNm"/> of <paramref name="position"/>, in
    /// ordinal identifier order. Walks the same 1°-bucket grid as <see cref="FindNearestAirportElevation"/>.
    /// </summary>
    public List<(string Id, LatLon Position)> FindAirportsWithin(LatLon position, double maxRangeNm)
    {
        (int latBucket, int lonBucket) = AirportBucketKey(position.Lat, position.Lon);
        (int latRadius, int lonRadius) = BucketSearchRadii(position, maxRangeNm);
        var found = new List<(string Id, LatLon Position)>();
        for (int dLat = -latRadius; dLat <= latRadius; dLat++)
        {
            for (int dLon = -lonRadius; dLon <= lonRadius; dLon++)
            {
                if (
                    !_airportSpatialIndex.TryGetValue(
                        (latBucket + dLat, lonBucket + dLon),
                        out List<(string Id, double Lat, double Lon, double Elevation)>? bucket
                    )
                )
                {
                    continue;
                }

                foreach ((string id, double lat, double lon, double _) in bucket)
                {
                    var airport = new LatLon(lat, lon);
                    if (GeoMath.DistanceNm(position, airport) <= maxRangeNm)
                    {
                        found.Add((id, airport));
                    }
                }
            }
        }

        found.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        return found;
    }

    /// <summary>
    /// Returns the nearest airport to <paramref name="position"/> within
    /// <paramref name="maxRangeNm"/> whose longest runway is at least
    /// <paramref name="minRunwayLengthFt"/>, or <c>null</c> if none qualifies.
    /// Used by pilot position reports to anchor against an airport a working
    /// controller (or RPO) is likely to recognize, instead of an arbitrary
    /// nearby RNAV waypoint. Walks the same 1°-bucket grid as
    /// <see cref="FindNearestAirportElevation"/>; cost is O(airports in
    /// neighborhood) plus one runway lookup per candidate.
    /// </summary>
    public (string Id, double Lat, double Lon)? FindNearestSizeableAirport(LatLon position, int minRunwayLengthFt, double maxRangeNm)
    {
        (int latBucket, int lonBucket) = AirportBucketKey(position.Lat, position.Lon);
        (int latRadius, int lonRadius) = BucketSearchRadii(position, maxRangeNm);

        double bestDist = double.MaxValue;
        (string Id, double Lat, double Lon)? best = null;
        for (int dLat = -latRadius; dLat <= latRadius; dLat++)
        {
            for (int dLon = -lonRadius; dLon <= lonRadius; dLon++)
            {
                if (
                    !_airportSpatialIndex.TryGetValue(
                        (latBucket + dLat, lonBucket + dLon),
                        out List<(string Id, double Lat, double Lon, double Elevation)>? bucket
                    )
                )
                {
                    continue;
                }
                foreach ((string? id, double lat, double lon, double _) in bucket)
                {
                    double dist = GeoMath.DistanceNm(position, new LatLon(lat, lon));
                    if ((dist >= bestDist) || (dist > maxRangeNm))
                    {
                        continue;
                    }
                    if (!HasRunwayAtLeast(id, minRunwayLengthFt))
                    {
                        continue;
                    }
                    bestDist = dist;
                    best = (id, lat, lon);
                }
            }
        }
        return best;
    }

    private bool HasRunwayAtLeast(string airportId, int minLengthFt)
    {
        if (_runways.TryGetValue(airportId, out List<RunwayInfo>? list) && MaxRunwayLength(list) >= minLengthFt)
        {
            return true;
        }

        // FAA/ICAO key fallback, mirroring GetAirportElevation.
        if (airportId.Length == 4 && airportId.StartsWith('K') && _runways.TryGetValue(airportId[1..], out List<RunwayInfo>? byFaa))
        {
            return MaxRunwayLength(byFaa) >= minLengthFt;
        }
        if (airportId.Length == 3 && _runways.TryGetValue("K" + airportId, out List<RunwayInfo>? byIcao))
        {
            return MaxRunwayLength(byIcao) >= minLengthFt;
        }

        return false;
    }

    /// <summary>
    /// Longest pavement at the field. This gates a "would a controller recognize this airport" filter,
    /// not an operational suitability check, so it asks how big the airport is rather than how much
    /// landing distance either end declares.
    /// </summary>
    private static double MaxRunwayLength(IReadOnlyList<RunwayInfo> runways)
    {
        double max = 0;
        foreach (RunwayInfo r in runways)
        {
            if (r.PavementLengthFt > max)
            {
                max = r.PavementLengthFt;
            }
        }
        return max;
    }

    private static (int LatBucket, int LonBucket) AirportBucketKey(double lat, double lon) => ((int)Math.Floor(lat), (int)Math.Floor(lon));

    /// <summary>
    /// Bucket search radii for the 1°×1° airport grid. Latitude is a flat ~60 nm/°, but one degree of
    /// longitude spans only 60·cos(lat) nm, so the longitude radius must grow toward the poles — otherwise
    /// an airport within <paramref name="maxRangeNm"/> due east/west of the query falls outside the searched
    /// buckets and is silently dropped. Sized at the highest-latitude row the search can reach (smallest
    /// cos → widest longitude span) so coverage holds across the whole searched band.
    /// </summary>
    private static (int LatRadius, int LonRadius) BucketSearchRadii(LatLon position, double maxRangeNm)
    {
        int latRadius = Math.Max(1, (int)Math.Ceiling(maxRangeNm / 60.0));
        double maxAbsLat = Math.Min(89.0, Math.Abs(position.Lat) + latRadius + 1);
        double nmPerLonDeg = 60.0 * Math.Cos(maxAbsLat * Math.PI / 180.0);
        int lonRadius = Math.Max(1, (int)Math.Ceiling(maxRangeNm / nmPerLonDeg));
        return (latRadius, lonRadius);
    }

    private void AddAirportToSpatialIndex(string id, double lat, double lon, double elevation)
    {
        (int LatBucket, int LonBucket) key = AirportBucketKey(lat, lon);
        if (!_airportSpatialIndex.TryGetValue(key, out List<(string Id, double Lat, double Lon, double Elevation)>? bucket))
        {
            bucket = [];
            _airportSpatialIndex[key] = bucket;
        }
        bucket.Add((id, lat, lon, elevation));
    }

    public RunwayInfo? GetRunway(string airportCode, string runwayId)
    {
        if (!_runways.TryGetValue(airportCode, out List<RunwayInfo>? list))
        {
            return null;
        }

        foreach (RunwayInfo rwy in list)
        {
            if (rwy.Id.Contains(runwayId))
            {
                return rwy.ForApproach(runwayId);
            }
        }

        return null;
    }

    public IReadOnlyList<RunwayInfo> GetRunways(string airportCode) => _runways.TryGetValue(airportCode, out List<RunwayInfo>? list) ? list : [];

    public IReadOnlyList<string>? GetSidBody(string sidId) => _sidBodies.TryGetValue(sidId, out List<string>? body) ? body : null;

    /// <summary>
    /// True when <paramref name="sidName"/> resolves to a SID in the vNAS nav data whose body carries
    /// no published lateral path beyond the departure airport's colocated navaid — the signature of a
    /// radar-vectors SID. Used to recognize RV-SIDs when the CIFP procedure (which carries the published
    /// vectors heading) is unavailable — e.g. the SID was retired from the current FAA cycle — so the
    /// aircraft holds runway heading and awaits vectors instead of turning direct to the first enroute fix.
    /// </summary>
    public bool IsRadarVectorsSidWithoutLateralPath(string sidName, string? departureAirport)
    {
        string? sidId = ResolveSidId(sidName);
        if (sidId is null)
        {
            return false;
        }

        IReadOnlyList<string>? body = GetSidBody(sidId);
        if (body is null)
        {
            return false;
        }

        if (body.Count == 0)
        {
            return true;
        }

        if (departureAirport is null)
        {
            return false;
        }

        (double Lat, double Lon)? airportPos = GetAirportPosition(departureAirport);
        if (airportPos is null)
        {
            return false;
        }

        foreach (string fix in body)
        {
            (double Lat, double Lon)? fixPos = GetFixPosition(fix);
            if (fixPos is null)
            {
                return false;
            }

            if (GeoMath.DistanceNm(airportPos.Value.Lat, airportPos.Value.Lon, fixPos.Value.Lat, fixPos.Value.Lon) > 1.0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Resolves a potentially outdated SID ID to the current version.
    /// Returns the input if it matches exactly, the current version if the base name matches
    /// (e.g., "CNDEL5" → "CNDEL6"), or null if no match exists. A version is a single trailing
    /// digit; a longer digit run (an FRD or fix-radial such as SFO145002) never resolves.
    /// </summary>
    public string? ResolveSidId(string rawId)
    {
        if (_sidBodies.ContainsKey(rawId))
        {
            return rawId;
        }

        if (!HasSingleVersionDigit(rawId))
        {
            return null;
        }

        string baseName = StripTrailingDigits(rawId);

        foreach (string key in _sidBodies.Keys)
        {
            if (StripTrailingDigits(key).Equals(baseName, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return null;
    }

    public IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? GetSidTransitions(string sidId)
    {
        if (!_sidTransitions.TryGetValue(sidId, out List<(string Name, List<string> Fixes)>? transitions))
        {
            return null;
        }

        return transitions.Select(t => (t.Name, (IReadOnlyList<string>)t.Fixes)).ToList();
    }

    public IReadOnlyList<string>? GetStarBody(string starId) => _starBodies.TryGetValue(starId, out List<string>? body) ? body : null;

    /// <summary>
    /// Resolves a potentially outdated STAR ID to the current version.
    /// Returns the input if it matches exactly, the current version if the base name matches
    /// (e.g., "BDEGA3" → "BDEGA4"), or null if no match exists. A version is a single trailing
    /// digit; a longer digit run (an FRD or fix-radial such as SFO145002) never resolves.
    /// </summary>
    public string? ResolveStarId(string rawId)
    {
        if (_starBodies.ContainsKey(rawId))
        {
            return rawId;
        }

        if (!HasSingleVersionDigit(rawId))
        {
            return null;
        }

        string baseName = StripTrailingDigits(rawId);

        foreach (string key in _starBodies.Keys)
        {
            if (StripTrailingDigits(key).Equals(baseName, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return null;
    }

    public IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? GetStarTransitions(string starId)
    {
        if (!_starTransitions.TryGetValue(starId, out List<(string Name, List<string> Fixes)>? transitions))
        {
            return null;
        }

        return transitions.Select(t => (t.Name, (IReadOnlyList<string>)t.Fixes)).ToList();
    }

    /// <summary>
    /// Every fragment of <paramref name="airwayId"/>, one per NavData record, in NavData file order; empty for an unknown id.
    /// Fragments are never spliced: a segment lies on one fragment or on none.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> GetAirwayFragments(string airwayId) =>
        _airways.TryGetValue(airwayId, out List<List<string>>? fragments) ? fragments : [];

    /// <summary>The first fragment of <paramref name="airwayId"/>, in file order, holding <paramref name="fix"/>; null when none does.</summary>
    public IReadOnlyList<string>? GetAirwayFragmentWith(string airwayId, string fix) =>
        GetAirwayFragments(airwayId).FirstOrDefault(fragment => fragment.Contains(fix, StringComparer.OrdinalIgnoreCase));

    /// <summary>Whether any fragment of <paramref name="airwayId"/> holds <paramref name="fix"/>.</summary>
    public bool AirwayContainsFix(string airwayId, string fix) => GetAirwayFragmentWith(airwayId, fix) is not null;

    /// <summary>All known airway identifiers (e.g. V27, J80). Symmetric with <see cref="GetAirwayFragments"/>.</summary>
    public IEnumerable<string> AirwayIds => _airways.Keys;

    public bool IsAirway(string id) => _airways.ContainsKey(id);

    /// <summary>
    /// The fixes from <paramref name="fromFix"/> to <paramref name="toFix"/>, both included, along the first fragment of
    /// <paramref name="airwayId"/> in file order that holds both; empty when no fragment does.
    /// </summary>
    public IReadOnlyList<string> ExpandAirwaySegment(string airwayId, string fromFix, string toFix)
    {
        List<string>? fixes = null;
        int fromIdx = -1;
        int toIdx = -1;
        foreach (List<string> fragment in _airways.GetValueOrDefault(airwayId) ?? [])
        {
            (fromIdx, toIdx) = SegmentIndices(fragment, fromFix, toFix);
            if ((fromIdx >= 0) && (toIdx >= 0))
            {
                fixes = fragment;
                break;
            }
        }

        if (fixes is null)
        {
            return [];
        }

        if (RefusesReversal(airwayId, fromIdx, toIdx))
        {
            return [];
        }

        var result = new List<string>();
        int step = fromIdx <= toIdx ? 1 : -1;
        for (int i = fromIdx; i != toIdx + step; i += step)
        {
            result.Add(fixes[i]);
        }

        return result;
    }

    /// <summary>
    /// Military routes are shadowed into the airway index so JAWY and the radar context menu
    /// work unchanged, but AP/1B chapter 1 §V.B.1 makes them one-way and prohibits course
    /// reversals. Refuse to walk one backwards rather than silently returning a reversed leg.
    /// </summary>
    private bool RefusesReversal(string airwayId, int fromIdx, int toIdx)
    {
        if (fromIdx > toIdx && IsMilitaryRoute(airwayId))
        {
            Log.RefusingToReverseAlongMilitaryRoute(airwayId);
            return true;
        }

        return false;
    }

    /// <summary>The first index of <paramref name="fromFix"/> and <paramref name="toFix"/> in <paramref name="fixes"/>, -1 if missing.</summary>
    private static (int FromIdx, int ToIdx) SegmentIndices(List<string> fixes, string fromFix, string toFix)
    {
        int fromIdx = -1;
        int toIdx = -1;
        for (int i = 0; i < fixes.Count; i++)
        {
            if (fromIdx < 0 && string.Equals(fixes[i], fromFix, StringComparison.OrdinalIgnoreCase))
            {
                fromIdx = i;
            }

            if (toIdx < 0 && string.Equals(fixes[i], toFix, StringComparison.OrdinalIgnoreCase))
            {
                toIdx = i;
            }
        }

        return (fromIdx, toIdx);
    }

    /// <summary>
    /// Returns true if the token is a known SID or STAR identifier.
    /// </summary>
    public bool IsSidOrStar(string token) => _sidAllFixes.ContainsKey(token) || _starAllFixes.ContainsKey(token);

    /// <summary>
    /// Expands a route string into constituent fix names.
    /// SID/STAR identifiers are expanded to all body + transition
    /// fixes (ordered). Used for autocomplete highlighting.
    /// </summary>
    public IReadOnlyList<string> ExpandRoute(string route) => RouteExpander.Expand(route, this);

    /// <summary>
    /// Expands a route string for navigation. Strips leading fixes within 1nm of the
    /// departure airport (departure vicinity). RouteExpander handles SID/STAR/airway
    /// expansion and adjacent deduplication.
    /// </summary>
    public IReadOnlyList<string> ExpandRouteForNavigation(string route, string? departureAirport)
    {
        // Flight-plan context: suppress the "emit all transitions on mismatch" fallback so a
        // radar-vectors SID with adapted-route hints (e.g. NIMI5) doesn't fabricate a turn-back
        // through every synthesized transition fix.
        List<string> expanded = RouteExpander.Expand(route, this, includeAllTransitionsOnMismatch: false);
        if (expanded.Count == 0)
        {
            return expanded;
        }

        // Strip leading fixes within 1nm of departure airport
        if (departureAirport is not null)
        {
            (double Lat, double Lon)? airportPos = GetAirportPosition(departureAirport);
            if (airportPos is not null)
            {
                // A bare token is the fix or navaid, never the airport: only the ICAO form ("KSAC") resolves to
                // the field and is stripped here, while a bare "SAC" is the SACRAMENTO VORTAC, 4.97 nm out.
                while (expanded.Count > 0)
                {
                    (double Lat, double Lon)? fixPos = GetFixPosition(expanded[0]);
                    if (fixPos is null)
                    {
                        break;
                    }

                    double dist = GeoMath.DistanceNm(airportPos.Value.Lat, airportPos.Value.Lon, fixPos.Value.Lat, fixPos.Value.Lon);
                    if (dist > 1.0)
                    {
                        break;
                    }

                    expanded.RemoveAt(0);
                }
            }
        }

        return expanded;
    }

    // ──────────────────────────────────────────────
    //  CIFP lookups (parsed per-airport on first access)
    // ──────────────────────────────────────────────

    private bool TryGetCustomProcedures(string airportCode, [MaybeNullWhen(false)] out CustomAirportProcedures custom) =>
        _customProcedures.TryGetValue(AirportKey(airportCode), out custom);

    /// <summary>
    /// Builds the advisory source for a fragment hit. <paramref name="resolvedId"/> is the *matched*
    /// procedure's id (e.g. NIMI5), not the requested one (NIMI6) — version drift means they differ, and the
    /// ARTCC credit is keyed on what was actually loaded.
    /// </summary>
    private static ProcedureSource CustomProcedureSource(CustomAirportProcedures custom, string kind, string resolvedId, string airportCode)
    {
        string artcc = custom.ArtccByProcedureId.TryGetValue(resolvedId, out string? owner) ? owner : "ARTCC";
        Log.AtResolvedFromARTCCSuppliedProcedure(kind, resolvedId, airportCode, artcc);
        return new ProcedureSource(ProcedureSourceKind.ArtccCustom, artcc);
    }

    /// <summary>
    /// The supplementary-CIFP chain resolves version drift in procedures the airport still
    /// publishes (LONGZ3 → LONGZ4, or a recently decoded-out SID). An airport with zero procedures
    /// of the kind in the current cycle never had a version to drift from — walking the chain there
    /// is a burst of full prior-cycle file scans, observed blowing the server tick budget when
    /// route tokens are probed at procedure-less fields. Only skipped while a current cycle is
    /// actually loaded: with no current CIFP at all, the chain is the sole source.
    /// </summary>
    private bool SkipSupplementaryChain(int currentCycleCount, string kind, string airportCode)
    {
        if (!HasCifpFile || currentCycleCount > 0)
        {
            return false;
        }

        if (_supplementaryCifpFilePaths.Count > 0)
        {
            Log.HasNoSInTheCurrent(airportCode, kind);
        }

        return true;
    }

    /// <summary>
    /// The airport's SIDs supplied by an ARTCC CIFP fragment whose base name has no current-cycle SID, ordered by id: the
    /// procedures <see cref="GetSid(string, string)"/> resolves from a fragment. Prior cached cycles are never listed, since
    /// they differ between machines.
    /// </summary>
    /// <param name="airportCode">The airport, FAA or ICAO form, any case.</param>
    public IReadOnlyList<CifpSidProcedure> GetArtccFragmentSids(string airportCode)
    {
        if (!TryGetCustomProcedures(airportCode, out CustomAirportProcedures? custom))
        {
            return [];
        }

        HashSet<string> currentBases = CurrentBaseNames(GetSids(airportCode).Select(sid => sid.ProcedureId));
        return
        [
            .. custom
                .Sids.Where(sid => !currentBases.Contains(StripTrailingDigits(sid.ProcedureId)))
                .OrderBy(sid => sid.ProcedureId, StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// The airport's STARs supplied by an ARTCC CIFP fragment whose base name has no current-cycle STAR, ordered by id: the
    /// procedures <see cref="GetStar(string, string)"/> resolves from a fragment. Prior cached cycles are never listed.
    /// </summary>
    /// <param name="airportCode">The airport, FAA or ICAO form, any case.</param>
    public IReadOnlyList<CifpStarProcedure> GetArtccFragmentStars(string airportCode)
    {
        if (!TryGetCustomProcedures(airportCode, out CustomAirportProcedures? custom))
        {
            return [];
        }

        HashSet<string> currentBases = CurrentBaseNames(GetStars(airportCode).Select(star => star.ProcedureId));
        return
        [
            .. custom
                .Stars.Where(star => !currentBases.Contains(StripTrailingDigits(star.ProcedureId)))
                .OrderBy(star => star.ProcedureId, StringComparer.Ordinal),
        ];
    }

    private static HashSet<string> CurrentBaseNames(IEnumerable<string> procedureIds) =>
        new(procedureIds.Select(StripTrailingDigits), StringComparer.OrdinalIgnoreCase);

    public CifpSidProcedure? GetSid(string airportCode, string sidId) => GetSid(airportCode, sidId, out _);

    /// <summary>
    /// Resolves a SID: current FAA cycle → ARTCC-supplied fragment → supplementary CIFP chain (newest→oldest
    /// cached prior cycles). <paramref name="source"/> identifies the non-current source that supplied the
    /// procedure — the signal for the instructor advisory — and is null when it came from the current cycle.
    /// </summary>
    public CifpSidProcedure? GetSid(string airportCode, string sidId, out ProcedureSource? source)
    {
        source = null;
        foreach ((IReadOnlyList<CifpSidProcedure> sids, Func<CifpSidProcedure, ProcedureSource?> sourceOf) in SidSources(airportCode))
        {
            if (FindSidInList(sids, sidId) is { } match)
            {
                source = sourceOf(match);
                WarnIfSupplementarySid(sidId, airportCode, source);
                return match;
            }
        }

        return null;
    }

    /// <summary>
    /// Warns that the SID <paramref name="sidId"/> came from a supplementary (prior) CIFP cycle, when <paramref name="source"/>
    /// says so.
    /// </summary>
    private static void WarnIfSupplementarySid(string sidId, string airportCode, ProcedureSource? source)
    {
        if (source is { Kind: ProcedureSourceKind.PriorCycle })
        {
            Log.SIDAtResolvedFromSupplementaryCIFP(sidId, airportCode, source.Label);
        }
    }

    /// <summary>
    /// The one SID at <paramref name="airportCode"/> whose id, its version digits stripped, is <paramref name="name"/> with its
    /// spaces removed, compared case-insensitively ("YUBBA" finds YUBBA1): an obstacle departure names the SID it refers to without
    /// its version. The sources are searched in <see cref="GetSid(string, string, out ProcedureSource?)"/>'s order and the first
    /// holding a match decides; null when none matches or that source holds more than one. <paramref name="source"/> is as
    /// <see cref="GetSid(string, string, out ProcedureSource?)"/> sets it.
    /// </summary>
    public CifpSidProcedure? FindSidByBaseName(string airportCode, string name, out ProcedureSource? source)
    {
        source = null;
        string baseName = name.Replace(" ", "", StringComparison.Ordinal);
        foreach ((IReadOnlyList<CifpSidProcedure> sids, Func<CifpSidProcedure, ProcedureSource?> sourceOf) in SidSources(airportCode))
        {
            List<CifpSidProcedure> matches =
            [
                .. sids.Where(s => StripTrailingDigits(s.ProcedureId).Equals(baseName, StringComparison.OrdinalIgnoreCase)).Take(2),
            ];
            if (matches.Count > 0)
            {
                if (matches.Count > 1)
                {
                    return null;
                }

                source = sourceOf(matches[0]);
                WarnIfSupplementarySid(matches[0].ProcedureId, airportCode, source);
                return matches[0];
            }
        }

        return null;
    }

    /// <summary>
    /// The SID lists <see cref="GetSid(string, string, out ProcedureSource?)"/> searches, in its order, each with the source it
    /// reports for a SID found there: the current cycle (null), the ARTCC's custom procedures, then the supplementary CIFP cycles
    /// unless the current cycle rules them out.
    /// </summary>
    private IEnumerable<(IReadOnlyList<CifpSidProcedure> Sids, Func<CifpSidProcedure, ProcedureSource?> SourceOf)> SidSources(string airportCode)
    {
        IReadOnlyList<CifpSidProcedure> currentCycle = GetSids(airportCode);
        yield return (currentCycle, _ => null);
        if (TryGetCustomProcedures(airportCode, out CustomAirportProcedures? custom))
        {
            yield return (custom.Sids, s => CustomProcedureSource(custom, "SID", s.ProcedureId, airportCode));
        }

        if (SkipSupplementaryChain(currentCycle.Count, "SID", airportCode))
        {
            yield break;
        }

        foreach (string path in _supplementaryCifpFilePaths)
        {
            string label = SupplementarySourceLabel(path);
            yield return (GetSupplementarySids(path, AirportKey(airportCode)), _ => new ProcedureSource(ProcedureSourceKind.PriorCycle, label));
        }
    }

    private static CifpSidProcedure? FindSidInList(IReadOnlyList<CifpSidProcedure> sids, string sidId)
    {
        CifpSidProcedure? exact = sids.FirstOrDefault(s => s.ProcedureId.Equals(sidId, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        string baseName = StripTrailingDigits(sidId);
        if (baseName == sidId)
        {
            return null;
        }

        return sids.FirstOrDefault(s => StripTrailingDigits(s.ProcedureId).Equals(baseName, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<CifpSidProcedure> GetSids(string airportCode)
    {
        string normalized = AirportKey(airportCode);
        return _sidCache.GetOrAdd(normalized, LoadSids);
    }

    public CifpStarProcedure? GetStar(string airportCode, string starId) => GetStar(airportCode, starId, out _);

    /// <summary>
    /// Resolves a STAR: current FAA cycle → ARTCC-supplied fragment → supplementary CIFP chain.
    /// <paramref name="source"/> identifies the non-current source that supplied the procedure (the
    /// instructor-advisory signal), null when it came from the current cycle.
    /// </summary>
    public CifpStarProcedure? GetStar(string airportCode, string starId, out ProcedureSource? source)
    {
        source = null;
        IReadOnlyList<CifpStarProcedure> currentCycle = GetStars(airportCode);
        CifpStarProcedure? match = FindStarInList(currentCycle, starId);
        if (match is not null)
        {
            return match;
        }

        if (TryGetCustomProcedures(airportCode, out CustomAirportProcedures? custom) && FindStarInList(custom.Stars, starId) is { } customMatch)
        {
            source = CustomProcedureSource(custom, "STAR", customMatch.ProcedureId, airportCode);
            return customMatch;
        }

        if (SkipSupplementaryChain(currentCycle.Count, "STAR", airportCode))
        {
            return null;
        }

        foreach (string path in _supplementaryCifpFilePaths)
        {
            match = FindStarInList(GetSupplementaryStars(path, AirportKey(airportCode)), starId);
            if (match is not null)
            {
                source = new ProcedureSource(ProcedureSourceKind.PriorCycle, SupplementarySourceLabel(path));
                Log.STARAtResolvedFromSupplementaryCIFP(starId, airportCode, source.Label);
                return match;
            }
        }

        return null;
    }

    private static CifpStarProcedure? FindStarInList(IReadOnlyList<CifpStarProcedure> stars, string starId)
    {
        CifpStarProcedure? exact = stars.FirstOrDefault(s => s.ProcedureId.Equals(starId, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        string baseName = StripTrailingDigits(starId);
        if (baseName == starId)
        {
            return null;
        }

        return stars.FirstOrDefault(s => StripTrailingDigits(s.ProcedureId).Equals(baseName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Resolves a controller-typed STAR identifier — which may omit the version digit
    /// (e.g. <c>"TEJAS"</c> → <c>"TEJAS5"</c>) or be a stale version — to the current
    /// procedure id at the given airport. Searches CIFP first, then the NavData bodies.
    /// Returns <paramref name="rawId"/> unchanged when nothing matches (the caller's
    /// subsequent <see cref="GetStar"/>/<see cref="GetStarBody"/> then fails naturally).
    /// <para>
    /// Unlike <see cref="ResolveStarId"/>, this matches a bare digit-less base name, so it
    /// must only be used for explicit pilot/controller commands (JARR), never for classifying
    /// flight-plan route tokens — otherwise a fix named like a STAR (the fix TEJAS vs the
    /// TEJAS5 arrival) would be misread as the procedure.
    /// </para>
    /// </summary>
    public string ResolveCommandStarId(string airportCode, string rawId)
    {
        IReadOnlyList<CifpStarProcedure> stars = GetStars(airportCode);
        if (stars.Any(s => s.ProcedureId.Equals(rawId, StringComparison.OrdinalIgnoreCase)) || _starBodies.ContainsKey(rawId))
        {
            return rawId;
        }

        string baseName = StripTrailingDigits(rawId);
        CifpStarProcedure? cifpMatch = stars.FirstOrDefault(s =>
            StripTrailingDigits(s.ProcedureId).Equals(baseName, StringComparison.OrdinalIgnoreCase)
        );
        if (cifpMatch is not null)
        {
            return cifpMatch.ProcedureId;
        }

        foreach (string key in _starBodies.Keys)
        {
            if (StripTrailingDigits(key).Equals(baseName, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return rawId;
    }

    public IReadOnlyList<CifpStarProcedure> GetStars(string airportCode)
    {
        string normalized = AirportKey(airportCode);
        return _starCache.GetOrAdd(normalized, LoadStars);
    }

    /// <summary>
    /// Build speech-recognition patterns for every SID and STAR at the given airports.
    /// Used by <see cref="Yaat.Sim.Speech.SidStarNameNormalizer"/> to fuzzy-match multi-token
    /// spoken procedure names ("eagul five") against canonical IDs ("EAGUL5"). Each procedure
    /// is split into a base portion (digits-stripped) plus the digit suffix; the base feeds
    /// <see cref="Yaat.Sim.Speech.PhoneticFixMatcher"/> for fuzzy matching, the suffix is
    /// matched exactly. Procedures without a digit suffix (e.g. "STRADO") use an empty suffix.
    /// </summary>
    public IReadOnlyList<ProcedurePattern> GetProcedurePatterns(IEnumerable<string> airportCodes)
    {
        var result = new List<ProcedurePattern>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string airport in airportCodes)
        {
            if (string.IsNullOrWhiteSpace(airport))
            {
                continue;
            }
            foreach (CifpSidProcedure sid in GetSids(airport))
            {
                AddProcedure(result, seen, sid.ProcedureId, ProcedureKind.Sid);
            }
            foreach (CifpStarProcedure star in GetStars(airport))
            {
                AddProcedure(result, seen, star.ProcedureId, ProcedureKind.Star);
            }
        }
        return result;
    }

    private static void AddProcedure(List<ProcedurePattern> sink, HashSet<string> seen, string procedureId, ProcedureKind kind)
    {
        if (string.IsNullOrWhiteSpace(procedureId))
        {
            return;
        }
        // Dedupe across airports — the same procedure (by ID + kind) can appear on multiple
        // CIFP records when an airport shares it across runway transitions.
        string key = $"{kind}:{procedureId}";
        if (!seen.Add(key))
        {
            return;
        }
        (string? baseName, string? suffix) = SplitProcedureName(procedureId);
        sink.Add(new ProcedurePattern(procedureId, kind, baseName, suffix));
    }

    private static (string BaseName, string DigitSuffix) SplitProcedureName(string procedureId)
    {
        int end = procedureId.Length;
        while (end > 0 && char.IsDigit(procedureId[end - 1]))
        {
            end--;
        }
        // Guard against pathological all-digit names (shouldn't happen for SIDs/STARs but be safe).
        if (end == 0)
        {
            return (procedureId, "");
        }
        return (procedureId[..end], procedureId[end..]);
    }

    public CifpApproachProcedure? GetApproach(string airportCode, string approachId) => GetApproach(airportCode, approachId, out _);

    /// <summary>
    /// Resolves an approach: current FAA cycle → ARTCC-supplied fragment → supplementary CIFP chain.
    /// <paramref name="source"/> identifies the non-current source that supplied the procedure (the
    /// instructor-advisory signal), null when it came from the current cycle.
    /// </summary>
    public CifpApproachProcedure? GetApproach(string airportCode, string approachId, out ProcedureSource? source)
    {
        source = null;
        IReadOnlyList<CifpApproachProcedure> currentCycle = GetApproaches(airportCode);
        CifpApproachProcedure? match = currentCycle.FirstOrDefault(a => a.ApproachId.Equals(approachId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            return match;
        }

        if (TryGetCustomProcedures(airportCode, out CustomAirportProcedures? custom))
        {
            CifpApproachProcedure? customMatch = custom.Approaches.FirstOrDefault(a =>
                a.ApproachId.Equals(approachId, StringComparison.OrdinalIgnoreCase)
            );
            if (customMatch is not null)
            {
                source = CustomProcedureSource(custom, "Approach", customMatch.ApproachId, airportCode);
                return customMatch;
            }
        }

        if (SkipSupplementaryChain(currentCycle.Count, "Approach", airportCode))
        {
            return null;
        }

        foreach (string path in _supplementaryCifpFilePaths)
        {
            match = GetSupplementaryApproaches(path, AirportKey(airportCode))
                .FirstOrDefault(a => a.ApproachId.Equals(approachId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                source = new ProcedureSource(ProcedureSourceKind.PriorCycle, SupplementarySourceLabel(path));
                if (_supplementaryApproachWarned.TryAdd($"{AirportKey(airportCode)}/{match.ApproachId}", true))
                {
                    Log.ApproachAtResolvedFromSupplementaryCIFP(approachId, airportCode, source.Label);
                }

                return match;
            }
        }

        return null;
    }

    public IReadOnlyList<CifpApproachProcedure> GetApproaches(string airportCode)
    {
        string normalized = AirportKey(airportCode);
        return _approachCache.GetOrAdd(normalized, LoadApproaches);
    }

    public string? ResolveApproachId(string airportCode, string shorthand)
    {
        if (string.IsNullOrWhiteSpace(shorthand))
        {
            return null;
        }

        IReadOnlyList<CifpApproachProcedure> approaches = GetApproaches(airportCode);
        if (approaches.Count == 0)
        {
            return null;
        }

        string upper = shorthand.ToUpperInvariant();

        // Exact match first
        CifpApproachProcedure? exact = approaches.FirstOrDefault(a => a.ApproachId.Equals(upper, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact.ApproachId;
        }

        (char? TypeCode, string? Runway, string? Variant)? parsed = ParseShorthand(upper);
        if (parsed is null)
        {
            return null;
        }

        (char? typeCode, string? runway, string? variant) = parsed.Value;

        if (typeCode is not null)
        {
            CifpApproachProcedure? match = approaches.FirstOrDefault(a =>
                a.TypeCode == typeCode
                && a.Runway is not null
                && a.Runway.Equals(runway, StringComparison.OrdinalIgnoreCase)
                && (variant is null || a.ApproachId.EndsWith(variant, StringComparison.OrdinalIgnoreCase))
            );

            if (match is not null)
            {
                return match.ApproachId;
            }

            foreach (char altCode in GetAlternateTypeCodes(typeCode.Value))
            {
                match = approaches.FirstOrDefault(a =>
                    a.TypeCode == altCode
                    && a.Runway is not null
                    && a.Runway.Equals(runway, StringComparison.OrdinalIgnoreCase)
                    && (variant is null || a.ApproachId.EndsWith(variant, StringComparison.OrdinalIgnoreCase))
                );

                if (match is not null)
                {
                    return match.ApproachId;
                }
            }
        }
        else if (runway is not null)
        {
            var candidates = approaches.Where(a => a.Runway is not null && a.Runway.Equals(runway, StringComparison.OrdinalIgnoreCase)).ToList();

            if (candidates.Count > 0)
            {
                CifpApproachProcedure best = candidates.OrderBy(a => CifpParser.ApproachTypeRank(a.TypeCode)).First();
                return best.ApproachId;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns all matching approach IDs for an ambiguous shorthand (e.g. "I17R" may match
    /// both I17RX and I17RZ). Used by <see cref="ApproachCommandHandler"/> to apply
    /// connectivity-based disambiguation when multiple variants match.
    /// </summary>
    public List<string> ResolveApproachCandidates(string airportCode, string shorthand)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(shorthand))
        {
            return result;
        }

        IReadOnlyList<CifpApproachProcedure> approaches = GetApproaches(airportCode);
        if (approaches.Count == 0)
        {
            return result;
        }

        string upper = shorthand.ToUpperInvariant();

        // Exact match — unambiguous
        CifpApproachProcedure? exact = approaches.FirstOrDefault(a => a.ApproachId.Equals(upper, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            result.Add(exact.ApproachId);
            return result;
        }

        (char? TypeCode, string? Runway, string? Variant)? parsed = ParseShorthand(upper);
        if (parsed is null)
        {
            return result;
        }

        (char? typeCode, string? runway, string? variant) = parsed.Value;

        if (typeCode is not null)
        {
            var matches = approaches
                .Where(a =>
                    a.TypeCode == typeCode
                    && a.Runway is not null
                    && a.Runway.Equals(runway, StringComparison.OrdinalIgnoreCase)
                    && (variant is null || a.ApproachId.EndsWith(variant, StringComparison.OrdinalIgnoreCase))
                )
                .ToList();

            if (matches.Count > 0)
            {
                result.AddRange(matches.Select(m => m.ApproachId));
                return result;
            }

            // Try alternate type codes (H↔R for RNAV variants; V↔S↔D for the VOR family).
            foreach (char altCode in GetAlternateTypeCodes(typeCode.Value))
            {
                matches =
                [
                    .. approaches.Where(a =>
                        a.TypeCode == altCode
                        && a.Runway is not null
                        && a.Runway.Equals(runway, StringComparison.OrdinalIgnoreCase)
                        && (variant is null || a.ApproachId.EndsWith(variant, StringComparison.OrdinalIgnoreCase))
                    ),
                ];

                if (matches.Count > 0)
                {
                    result.AddRange(matches.Select(m => m.ApproachId));
                    return result;
                }
            }
        }
        else if (runway is not null)
        {
            var candidates = approaches
                .Where(a => a.Runway is not null && a.Runway.Equals(runway, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => CifpParser.ApproachTypeRank(a.TypeCode))
                .ToList();

            result.AddRange(candidates.Select(c => c.ApproachId));
        }

        return result;
    }

    /// <summary>
    /// Returns the CIFP STAR runway transition fix names for a given airport/STAR/runway.
    /// These are the fixes in the runway-specific transition segment (e.g., EMZOH4 RW30 transition).
    /// </summary>
    public IReadOnlyList<string>? GetStarRunwayTransitions(string airportCode, string starId, string runwayId)
    {
        CifpStarProcedure? star = GetStar(airportCode, starId);
        if (star is null)
        {
            return null;
        }

        // Normalize runway ID: "30" → "RW30", "8L" → "RW08L", "RW30" → "RW30". CIFP runway-transition
        // keys are zero-padded, so a single-digit designator must be padded or the lookup misses.
        string designator = runwayId.StartsWith("RW", StringComparison.OrdinalIgnoreCase) ? runwayId[2..] : runwayId;
        string rwyKey = "RW" + RunwayIdentifier.NormalizeDesignator(designator);

        foreach ((string? key, CifpTransition? transition) in star.RunwayTransitions)
        {
            if (key.Equals(rwyKey, StringComparison.OrdinalIgnoreCase))
            {
                var fixes = new List<string>();
                foreach (CifpLeg leg in transition.Legs)
                {
                    if (!string.IsNullOrEmpty(leg.FixIdentifier))
                    {
                        fixes.Add(leg.FixIdentifier);
                    }
                }

                return fixes;
            }
        }

        return null;
    }

    // ──────────────────────────────────────────────
    //  NavData index building (private)
    // ──────────────────────────────────────────────

    /// <summary>
    /// Indexes one airport: its ids, elevation and name, its fix entries (the ICAO id, and the FAA id unless
    /// <see cref="IndexAirportFaaFix"/> keeps it out) and its canonical id and reference point. An airport with no location is skipped.
    /// </summary>
    private void IndexAirport(Proto.Airport airport)
    {
        if (airport.Location is not { } loc)
        {
            return;
        }

        (double Lat, double Lon) pos = (loc.Lat, loc.Lon);
        if (!string.IsNullOrEmpty(airport.FaaId))
        {
            IndexAirportFaaFix(airport, pos);
            IndexAirportDetails(airport.FaaId, airport);
        }

        if (!string.IsNullOrEmpty(airport.IcaoId))
        {
            _navDb.TryAdd(airport.IcaoId, pos);
            IndexAirportDetails(airport.IcaoId, airport);
        }

        IndexCanonicalAirport(airport, pos);
    }

    /// <summary>
    /// Puts an airport's FAA id in the fix index, unless it is a pure-letter id beside an ICAO id (PAO for KPAO): a navigation token
    /// names such an airport only by its ICAO id, so its FAA id is recorded in <see cref="_icaoAirportLetterIds"/> instead. An FAA id
    /// with a digit (O27, 4A2) and the id of an airport with no ICAO id (HEY) stay fixes.
    /// </summary>
    private void IndexAirportFaaFix(Proto.Airport airport, (double Lat, double Lon) pos)
    {
        bool letterIdBesideIcao =
            !string.IsNullOrEmpty(airport.IcaoId)
            && !string.Equals(airport.FaaId, airport.IcaoId, StringComparison.OrdinalIgnoreCase)
            && airport.FaaId.All(char.IsAsciiLetter);
        if (letterIdBesideIcao)
        {
            _icaoAirportLetterIds.Add(airport.FaaId);
        }
        else
        {
            _navDb.TryAdd(airport.FaaId, pos);
        }
    }

    private void IndexAirportDetails(string id, Proto.Airport airport)
    {
        _elevations.TryAdd(id, airport.Elevation);
        if (!string.IsNullOrEmpty(airport.Name))
        {
            _airportNames.TryAdd(id, airport.Name);
        }
    }

    private void IndexCanonicalAirport(Proto.Airport airport, (double Lat, double Lon) pos)
    {
        string canonical = !string.IsNullOrEmpty(airport.IcaoId) ? airport.IcaoId : airport.FaaId ?? "";
        if (string.IsNullOrEmpty(canonical))
        {
            return;
        }

        AddAirportToSpatialIndex(canonical, pos.Lat, pos.Lon, airport.Elevation);
        _airportPositions.TryAdd(canonical, pos);
        if (!string.IsNullOrEmpty(airport.FaaId))
        {
            _airportCanonical.TryAdd(airport.FaaId, canonical);
        }

        if (!string.IsNullOrEmpty(airport.IcaoId))
        {
            _airportCanonical.TryAdd(airport.IcaoId, canonical);
        }

        if (!string.IsNullOrEmpty(airport.FaaId))
        {
            _airportFaaIds.TryAdd(airport.FaaId, airport.FaaId);
            if (!string.IsNullOrEmpty(airport.IcaoId))
            {
                _airportFaaIds.TryAdd(airport.IcaoId, airport.FaaId);
            }
        }
    }

    /// <summary>
    /// Puts the NavData fixes in the fix index. A fix sharing the pure-letter FAA id of an airport with an ICAO id
    /// (<see cref="_icaoAirportLetterIds"/>) is indexed only when it lies within <see cref="MaxAirportLetterIdFixOffsetNm"/> of
    /// that airport's reference point, the nearest such fix when several do; the first fix of any other id wins.
    /// </summary>
    private void IndexFixes(NavDataSet navData)
    {
        var nearAirportFixes = new Dictionary<string, ((double Lat, double Lon) Pos, double DistanceNm)>(StringComparer.OrdinalIgnoreCase);
        foreach (Fix? fix in navData.Fixes)
        {
            if (fix.Location is not { } loc)
            {
                continue;
            }

            if (_icaoAirportLetterIds.Contains(fix.Id))
            {
                ConsiderNearAirportFix(fix.Id, (loc.Lat, loc.Lon), nearAirportFixes);
            }
            else
            {
                _navDb.TryAdd(fix.Id, (loc.Lat, loc.Lon));
            }
        }

        foreach ((string id, ((double Lat, double Lon) pos, _)) in nearAirportFixes)
        {
            _navDb.TryAdd(id, pos);
        }
    }

    /// <summary>
    /// Holds <paramref name="pos"/> as the fix of the airport letter id <paramref name="id"/> when it lies within
    /// <see cref="MaxAirportLetterIdFixOffsetNm"/> of the airport (inclusive) and nearer than any fix held for it so far.
    /// </summary>
    private void ConsiderNearAirportFix(
        string id,
        (double Lat, double Lon) pos,
        Dictionary<string, ((double Lat, double Lon) Pos, double DistanceNm)> nearAirportFixes
    )
    {
        if (GetAirportPosition(id) is not { } airport)
        {
            return;
        }

        double distanceNm = GeoMath.DistanceNm(airport.Lat, airport.Lon, pos.Lat, pos.Lon);
        bool nearest =
            (distanceNm <= MaxAirportLetterIdFixOffsetNm)
            && (!nearAirportFixes.TryGetValue(id, out ((double Lat, double Lon) Pos, double DistanceNm) held) || (distanceNm < held.DistanceNm));
        if (nearest)
        {
            nearAirportFixes[id] = (pos, distanceNm);
        }
    }

    private void BuildIndex(NavDataSet navData)
    {
        foreach (Proto.Airport? airport in navData.Airports)
        {
            IndexAirport(airport);
        }

        IndexFixes(navData);

        int runwayCount = 0;
        foreach (Proto.Airport? airport in navData.Airports)
        {
            var paired = new HashSet<int>();
            var runwayInfos = new List<RunwayInfo>();

            for (int i = 0; i < airport.Runways.Count; i++)
            {
                if (paired.Contains(i))
                {
                    continue;
                }

                Runway rwy1 = airport.Runways[i];
                if (rwy1.StartLocation is null || rwy1.EndLocation is null)
                {
                    continue;
                }

                int matchIdx = -1;
                for (int j = i + 1; j < airport.Runways.Count; j++)
                {
                    if (paired.Contains(j))
                    {
                        continue;
                    }

                    Runway rwy2 = airport.Runways[j];
                    if (rwy2.StartLocation is null || rwy2.EndLocation is null)
                    {
                        continue;
                    }

                    double dist = GeoMath.DistanceNm(rwy1.EndLocation.Lat, rwy1.EndLocation.Lon, rwy2.StartLocation.Lat, rwy2.StartLocation.Lon);
                    if (dist < 0.05)
                    {
                        matchIdx = j;
                        break;
                    }
                }

                RunwayInfo info;
                if (matchIdx >= 0)
                {
                    Runway rwy2 = airport.Runways[matchIdx];
                    paired.Add(matchIdx);
                    info = new RunwayInfo
                    {
                        AirportId = airport.FaaId ?? airport.IcaoId ?? "",
                        Id = new RunwayIdentifier(rwy1.Id, rwy2.Id),
                        Designator = rwy1.Id,
                        Lat1 = rwy1.StartLocation.Lat,
                        Lon1 = rwy1.StartLocation.Lon,
                        Elevation1Ft = ThresholdElevationFt(airport.IcaoId, airport.FaaId, rwy1.Id, airport.Elevation),
                        TrueHeading1 = new TrueHeading(rwy1.TrueHeading),
                        Lat2 = rwy2.StartLocation!.Lat,
                        Lon2 = rwy2.StartLocation.Lon,
                        Elevation2Ft = ThresholdElevationFt(airport.IcaoId, airport.FaaId, rwy2.Id, airport.Elevation),
                        TrueHeading2 = new TrueHeading(rwy2.TrueHeading),
                        WidthFt = rwy1.Width,
                        AirportElevationFt = airport.Elevation,
                    };
                    IndexDeclaredLandingDistance(airport, rwy2);
                }
                else
                {
                    info = new RunwayInfo
                    {
                        AirportId = airport.FaaId ?? airport.IcaoId ?? "",
                        Id = new RunwayIdentifier(rwy1.Id, rwy1.Id),
                        Designator = rwy1.Id,
                        Lat1 = rwy1.StartLocation.Lat,
                        Lon1 = rwy1.StartLocation.Lon,
                        Elevation1Ft = ThresholdElevationFt(airport.IcaoId, airport.FaaId, rwy1.Id, airport.Elevation),
                        TrueHeading1 = new TrueHeading(rwy1.TrueHeading),
                        Lat2 = rwy1.EndLocation.Lat,
                        Lon2 = rwy1.EndLocation.Lon,
                        // Unpaired: the nav data has no reciprocal end, so there is no second threshold
                        // elevation to look up.
                        Elevation2Ft = ThresholdElevationFt(airport.IcaoId, airport.FaaId, rwy1.Id, airport.Elevation),
                        TrueHeading2 = new TrueHeading(rwy1.TrueHeading + 180.0),
                        WidthFt = rwy1.Width,
                        AirportElevationFt = airport.Elevation,
                    };
                }

                IndexDeclaredLandingDistance(airport, rwy1);
                runwayInfos.Add(info);
                paired.Add(i);
            }

            foreach (RunwayInfo info in runwayInfos)
            {
                void IndexRunway(string key)
                {
                    if (!_runways.TryGetValue(key, out List<RunwayInfo>? list))
                    {
                        list = [];
                        _runways[key] = list;
                    }
                    list.Add(info);
                }

                if (!string.IsNullOrEmpty(airport.FaaId))
                {
                    IndexRunway(airport.FaaId);
                }

                if (!string.IsNullOrEmpty(airport.IcaoId))
                {
                    IndexRunway(airport.IcaoId);
                }

                runwayCount++;
            }
        }

        foreach (Airway? airway in navData.Airways)
        {
            if (!string.IsNullOrEmpty(airway.Id) && airway.Fixes.Count > 0)
            {
                if (!_airways.TryGetValue(airway.Id, out List<List<string>>? fragments))
                {
                    fragments = [];
                    _airways[airway.Id] = fragments;
                }

                fragments.Add([.. airway.Fixes]);
            }
        }

        Log.NavigationDatabaseBuiltEntriesAirportsFixes(_navDb.Count, navData.Airports.Count, navData.Fixes.Count, runwayCount, _airways.Count);
    }

    private void BuildProcedureIndex(NavDataSet navData)
    {
        foreach (Sid? sid in navData.Sids)
        {
            var body = new List<string>(sid.Body);
            _sidBodies.TryAdd(sid.Id, body);

            var transitions = new List<(string Name, List<string> Fixes)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allFixes = new List<string>();
            foreach (string? fix in sid.Body)
            {
                if (seen.Add(fix))
                {
                    allFixes.Add(fix);
                }
            }

            foreach (Transition? trans in sid.Transitions)
            {
                if (trans.Fixes.Count > 0)
                {
                    transitions.Add((trans.Fixes[^1], new List<string>(trans.Fixes)));
                }

                foreach (string? fix in trans.Fixes)
                {
                    if (seen.Add(fix))
                    {
                        allFixes.Add(fix);
                    }
                }
            }

            _sidTransitions.TryAdd(sid.Id, transitions);
            _sidAllFixes.TryAdd(sid.Id, allFixes);
        }

        foreach (Star? star in navData.Stars)
        {
            var body = new List<string>(star.Body);
            _starBodies.TryAdd(star.Id, body);

            var transitions = new List<(string Name, List<string> Fixes)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allFixes = new List<string>();
            foreach (string? fix in star.Body)
            {
                if (seen.Add(fix))
                {
                    allFixes.Add(fix);
                }
            }

            foreach (Transition? trans in star.Transitions)
            {
                if (trans.Fixes.Count > 0)
                {
                    transitions.Add((trans.Fixes[0], new List<string>(trans.Fixes)));
                }

                foreach (string? fix in trans.Fixes)
                {
                    if (seen.Add(fix))
                    {
                        allFixes.Add(fix);
                    }
                }
            }

            _starTransitions.TryAdd(star.Id, transitions);
            _starAllFixes.TryAdd(star.Id, allFixes);
        }

        Log.ProcedureIndexSIDsSTARs(_sidBodies.Count, _starBodies.Count);
    }

    /// <summary>
    /// ARTCC-supplied procedures for one airport. The supplying ARTCC is tracked per procedure id rather
    /// than per airport, so two ARTCCs contributing fragments for the same field are each credited
    /// correctly in the instructor advisory.
    /// </summary>
    private sealed class CustomAirportProcedures
    {
        public List<CifpSidProcedure> Sids { get; } = [];
        public List<CifpStarProcedure> Stars { get; } = [];
        public List<CifpApproachProcedure> Approaches { get; } = [];
        public Dictionary<string, string> ArtccByProcedureId { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses every ARTCC CIFP fragment eagerly (they are small and few) into <see cref="_customProcedures"/>,
    /// then registers SID/STAR bodies on the NavData side for procedures vNAS does not carry — without that,
    /// a fully-custom procedure would not even parse out of a filed route string.
    /// </summary>
    private void LoadCustomProcedures(string baseDir)
    {
        CustomProcedureLoadResult loadResult = CustomProcedureLoader.LoadAll(baseDir);

        foreach (string warning in loadResult.Warnings)
        {
            Log.CustomProcedure(warning);
        }

        foreach (CustomProcedureFragment fragment in loadResult.Fragments)
        {
            foreach (string icao in fragment.AirportIcaos)
            {
                AddCustomProceduresForAirport(fragment, icao);
            }
        }

        CustomProcedureFilePaths = [.. loadResult.Fragments.Select(f => f.FilePath)];

        if (_customProcedures.Count > 0)
        {
            Log.CustomProceduresAirportSFromARTCC(_customProcedures.Count, loadResult.Fragments.Count);
        }
    }

    private void AddCustomProceduresForAirport(CustomProcedureFragment fragment, string icao)
    {
        string normalized = AirportKey(icao);
        if (!_customProcedures.TryGetValue(normalized, out CustomAirportProcedures? bucket))
        {
            bucket = new CustomAirportProcedures();
            _customProcedures[normalized] = bucket;
        }

        foreach (CifpSidProcedure sid in CifpParser.ParseSids(fragment.FilePath, icao))
        {
            if (AcceptCustomProcedure(bucket, sid.ProcedureId, "SID", normalized, fragment))
            {
                bucket.Sids.Add(sid);
                RegisterCustomSidOnNavDataSide(sid);
            }
        }

        foreach (CifpStarProcedure star in CifpParser.ParseStars(fragment.FilePath, icao))
        {
            if (AcceptCustomProcedure(bucket, star.ProcedureId, "STAR", normalized, fragment))
            {
                bucket.Stars.Add(star);
                RegisterCustomStarOnNavDataSide(star);
            }
        }

        foreach (CifpApproachProcedure approach in CifpParser.ParseApproaches(fragment.FilePath, icao))
        {
            if (AcceptCustomProcedure(bucket, approach.ApproachId, "approach", normalized, fragment))
            {
                bucket.Approaches.Add(approach);
            }
        }
    }

    /// <summary>
    /// Gate for one parsed custom procedure: rejects a duplicate id already contributed by an
    /// earlier-sorted ARTCC, and warns when the current FAA cycle publishes the same procedure — that
    /// fragment is now shadowed (the current cycle always wins) and should be deleted. On acceptance,
    /// credits the supplying ARTCC for this procedure id.
    /// </summary>
    private bool AcceptCustomProcedure(
        CustomAirportProcedures bucket,
        string procedureId,
        string kind,
        string normalizedAirport,
        CustomProcedureFragment fragment
    )
    {
        if (bucket.ArtccByProcedureId.TryGetValue(procedureId, out string? owner))
        {
            Log.CustomAtInDuplicatesOneAlready(kind, procedureId, normalizedAirport, fragment.FilePath, owner);
            return false;
        }

        if (CurrentCycleHasProcedure(normalizedAirport, procedureId, kind))
        {
            Log.CustomAtIsShadowedByThe(kind, procedureId, normalizedAirport, fragment.ArtccId, fragment.FilePath);
        }

        bucket.ArtccByProcedureId[procedureId] = fragment.ArtccId;
        return true;
    }

    private bool CurrentCycleHasProcedure(string normalizedAirport, string procedureId, string kind) =>
        kind switch
        {
            "SID" => FindSidInList(GetSids(normalizedAirport), procedureId) is not null,
            "STAR" => FindStarInList(GetStars(normalizedAirport), procedureId) is not null,
            _ => GetApproaches(normalizedAirport).Any(a => a.ApproachId.Equals(procedureId, StringComparison.OrdinalIgnoreCase)),
        };

    /// <summary>
    /// Registers a custom SID's lateral path into the NavData-side body/transition index so
    /// <see cref="ResolveSidId"/> and <see cref="RouteExpander"/> recognize the token in a filed route.
    /// Skipped entirely when vNAS already publishes the procedure — live vNAS data is never shadowed.
    /// </summary>
    private void RegisterCustomSidOnNavDataSide(CifpSidProcedure sid)
    {
        if (ResolveSidId(sid.ProcedureId) is not null)
        {
            return;
        }

        List<string> body = LateralFixes(sid.CommonLegs);
        var transitions = new List<(string Name, List<string> Fixes)>();
        foreach ((string _, CifpTransition? transition) in sid.EnrouteTransitions)
        {
            List<string> fixes = LateralFixes(transition.Legs);
            if (fixes.Count > 0)
            {
                // vNAS keys a SID transition by its terminal fix (see BuildProcedureIndex).
                transitions.Add((fixes[^1], fixes));
            }
        }

        _sidBodies.TryAdd(sid.ProcedureId, body);
        _sidTransitions.TryAdd(sid.ProcedureId, transitions);
        _sidAllFixes.TryAdd(sid.ProcedureId, CombineFixes(body, transitions));
    }

    /// <summary>STAR counterpart of <see cref="RegisterCustomSidOnNavDataSide"/>; transitions key on the first fix.</summary>
    private void RegisterCustomStarOnNavDataSide(CifpStarProcedure star)
    {
        if (ResolveStarId(star.ProcedureId) is not null)
        {
            return;
        }

        List<string> body = LateralFixes(star.CommonLegs);
        var transitions = new List<(string Name, List<string> Fixes)>();
        foreach ((string _, CifpTransition? transition) in star.EnrouteTransitions)
        {
            List<string> fixes = LateralFixes(transition.Legs);
            if (fixes.Count > 0)
            {
                transitions.Add((fixes[0], fixes));
            }
        }

        _starBodies.TryAdd(star.ProcedureId, body);
        _starTransitions.TryAdd(star.ProcedureId, transitions);
        _starAllFixes.TryAdd(star.ProcedureId, CombineFixes(body, transitions));
    }

    /// <summary>
    /// The named fixes a leg sequence actually flies over, in order, with adjacent duplicates collapsed.
    /// Heading/course legs (VA/VM/CA/VI/CI/VD/VR and friends) carry no fix and are dropped — an RV-SID
    /// whose body is only its co-located navaid therefore yields the same shape vNAS itself encodes.
    /// </summary>
    private static List<string> LateralFixes(IReadOnlyList<CifpLeg> legs)
    {
        var fixes = new List<string>();
        foreach (CifpLeg leg in legs)
        {
            if (string.IsNullOrWhiteSpace(leg.FixIdentifier))
            {
                continue;
            }

            string name = leg.FixIdentifier.Trim().ToUpperInvariant();
            if (fixes.Count == 0 || !fixes[^1].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                fixes.Add(name);
            }
        }

        return fixes;
    }

    private static List<string> CombineFixes(List<string> body, List<(string Name, List<string> Fixes)> transitions)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = new List<string>();
        foreach (string? fix in body.Concat(transitions.SelectMany(t => t.Fixes)))
        {
            if (seen.Add(fix))
            {
                all.Add(fix);
            }
        }

        return all;
    }

    private void LoadCustomFixes(string baseDir)
    {
        CustomFixLoadResult loadResult = CustomFixLoader.LoadAll(baseDir);

        foreach (string warning in loadResult.Warnings)
        {
            Log.CustomFix(warning);
        }

        int added = 0;
        foreach (CustomFixDefinition def in loadResult.Fixes)
        {
            (double Lat, double Lon)? pos = null;

            if (def.Lat.HasValue && def.Lon.HasValue)
            {
                pos = (def.Lat.Value, def.Lon.Value);
            }
            else if (def.Frd is not null)
            {
                LatLon? resolved = FrdResolver.Resolve(def.Frd, this);
                if (resolved is null)
                {
                    Log.CustomFixFailedToResolveFRD(def.Aliases[0], def.Frd);
                    continue;
                }

                pos = (resolved.Value.Lat, resolved.Value.Lon);
            }

            if (pos is null)
            {
                continue;
            }

            foreach (string alias in def.Aliases)
            {
                if (_navDb.TryAdd(alias, pos.Value))
                {
                    added++;
                }
                else
                {
                    Log.CustomFixAliasConflictsWithExisting(alias);
                }

                if (!string.IsNullOrWhiteSpace(def.Name))
                {
                    _customFixNames[alias] = def.Name;
                }
            }

            // Build the speech-pattern entries. Each raw phrase string is lowercased, split on
            // whitespace, and paired with the first alias. The phrases are fed through
            // AtcNumberParser so spoken number words ("three zero") collapse to digit form
            // ("30") — matching what PhraseologyMapper does to the transcript itself.
            if (def.SpokenPatterns is { Count: > 0 } patterns && def.Aliases.Count > 0)
            {
                string canonical = def.Aliases[0];
                foreach (string rawPhrase in patterns)
                {
                    if (string.IsNullOrWhiteSpace(rawPhrase))
                    {
                        continue;
                    }

                    string normalized = Speech.AtcNumberParser.NormalizeDigits(rawPhrase).ToLowerInvariant();
                    string[] tokens = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (tokens.Length == 0)
                    {
                        continue;
                    }

                    _customFixSpeechPatterns.Add(new Speech.CustomFixSpeechPattern(tokens, canonical));
                }

                AddLandmark(def, pos.Value);
            }
        }

        // Sort patterns by descending token count so the collapse step's longest-match scan
        // picks the most specific phrase first (e.g. "the oakland runway 30 numbers" wins over
        // "runway 30 numbers" when both would match).
        _customFixSpeechPatterns.Sort((a, b) => b.Tokens.Count.CompareTo(a.Tokens.Count));

        Log.CustomFixesAliasesAddedFromDefinitions(added, loadResult.Fixes.Count, _customFixSpeechPatterns.Count);
    }

    /// <summary>Records a definition from an airport's landmark file whose spoken patterns are not all blank.</summary>
    private void AddLandmark(CustomFixDefinition def, (double Lat, double Lon) pos)
    {
        if ((CustomFixLoader.LandmarkAirport(def.SourceFile) is not { } airport) || (def.SpokenPatterns is null))
        {
            return;
        }

        List<string> patterns = [.. def.SpokenPatterns.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim().ToLowerInvariant())];
        if (patterns.Count > 0)
        {
            _customFixLandmarks.Add(new CustomFixLandmark(airport, def.Aliases[0], patterns, pos.Lat, pos.Lon));
        }
    }

    private void LoadFixPronunciations(string baseDir)
    {
        FixPronunciationLoadResult loadResult = FixPronunciationLoader.LoadAll(baseDir);

        foreach (string warning in loadResult.Warnings)
        {
            Log.FixPronunciation(warning);
        }

        foreach (FixPronunciationDefinition def in loadResult.Definitions)
        {
            if (!string.IsNullOrWhiteSpace(def.DisplayName))
            {
                _fixDisplayNames[def.Fix] = def.DisplayName.Trim();
            }

            if (def.Pronunciations.Count == 0)
            {
                continue;
            }

            if (!_fixPronunciations.TryGetValue(def.Fix, out List<string>? list))
            {
                list = [];
                _fixPronunciations[def.Fix] = list;
            }

            foreach (string pronunciation in def.Pronunciations)
            {
                if (string.IsNullOrWhiteSpace(pronunciation))
                {
                    continue;
                }

                list.Add(pronunciation.Trim());

                // Each pronunciation also collapses in spoken transcripts to the fix identifier, so a
                // landmark advisory like "traffic over the oakland coliseum" resolves VPCOL even though
                // the fix isn't on any aircraft's route. Mirrors the custom-fix spokenPatterns pre-pass.
                // A generated one-word form ("city") is too likely an ordinary word to swallow from a transcript.
                string normalized = Speech.AtcNumberParser.NormalizeDigits(pronunciation).ToLowerInvariant();
                string[] tokens = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                int minimumTokens = def.Generated ? 2 : 1;
                if (tokens.Length >= minimumTokens)
                {
                    _customFixSpeechPatterns.Add(new Speech.CustomFixSpeechPattern(tokens, def.Fix));
                }
            }
        }

        // Re-sort the combined custom-fix + pronunciation patterns by descending token count so the
        // collapse step's longest-match scan picks the most specific phrase first.
        _customFixSpeechPatterns.Sort((a, b) => b.Tokens.Count.CompareTo(a.Tokens.Count));

        Log.FixPronunciationsFixesLoadedFromDefinitions(_fixPronunciations.Count, loadResult.Definitions.Count, _fixDisplayNames.Count);
    }

    /// <summary>
    /// Loads <c>GatePronunciations/*.json</c>. Files for one airport merge in load order: a later file appends forms to a
    /// gate or spot, and a place named again gains the later file's pronunciations and stands. Unlike fix pronunciations,
    /// none of these become custom-fix speech collapse patterns.
    /// </summary>
    private void LoadGatePronunciations(string baseDir)
    {
        GatePronunciationLoadResult loadResult = GatePronunciationLoader.LoadAll(baseDir);
        foreach (string warning in loadResult.Warnings)
        {
            Log.GatePronunciation(warning);
        }

        foreach (GatePronunciationFile file in loadResult.Files)
        {
            string airport = AirportKey(file.AirportId);
            if (!_groundPronunciations.TryGetValue(airport, out AirportGroundPronunciations? ground))
            {
                ground = new AirportGroundPronunciations();
                _groundPronunciations[airport] = ground;
            }

            MergeNamePronunciations(ground.Gates, file.Gates);
            MergeNamePronunciations(ground.Spots, file.Spots);
            foreach (GroundPlaceDefinition place in file.Places)
            {
                MergePlace(ground.Places, place);
            }
        }

        Log.GatePronunciationsAirportsLoadedFromFiles(_groundPronunciations.Count, loadResult.Files.Count);
    }

    private static void MergeNamePronunciations(Dictionary<string, List<string>> target, IEnumerable<NamePronunciation> entries)
    {
        foreach (NamePronunciation entry in entries)
        {
            if (!target.TryGetValue(entry.Name, out List<string>? list))
            {
                list = [];
                target[entry.Name] = list;
            }

            AppendDistinct(list, entry.Pronunciations);
        }
    }

    private static void MergePlace(List<GroundPlaceDefinition> places, GroundPlaceDefinition place)
    {
        int index = places.FindIndex(candidate => string.Equals(candidate.Name, place.Name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            places.Add(place);
            return;
        }

        GroundPlaceDefinition existing = places[index];
        List<string> pronunciations = [.. existing.Pronunciations];
        List<string> stands = [.. existing.Stands];
        AppendDistinct(pronunciations, place.Pronunciations);
        AppendDistinct(stands, place.Stands);
        places[index] = existing with { Pronunciations = pronunciations.AsReadOnly(), Stands = stands.AsReadOnly() };
    }

    private static void AppendDistinct(List<string> target, IEnumerable<string> additions)
    {
        foreach (string addition in additions)
        {
            if (!target.Contains(addition, StringComparer.OrdinalIgnoreCase))
            {
                target.Add(addition);
            }
        }
    }

    private void LoadProcedurePronunciations(string baseDir)
    {
        ProcedurePronunciationLoadResult loadResult = ProcedurePronunciationLoader.LoadAll(baseDir);
        foreach (string warning in loadResult.Warnings)
        {
            Log.ProcedurePronunciation(warning);
        }

        foreach (ProcedurePronunciationDefinition def in loadResult.Definitions)
        {
            if (!_procedurePronunciations.TryGetValue(def.Procedure, out List<string>? list))
            {
                list = [];
                _procedurePronunciations[def.Procedure] = list;
            }

            AppendDistinct(list, def.Pronunciations);
        }

        Log.ProcedurePronunciationsProceduresLoadedFromDefinitions(_procedurePronunciations.Count, loadResult.Definitions.Count);
    }

    private static AirportSidecarCatalog LoadAirportSidecars(string baseDir, Func<string, string> airportKey)
    {
        AirportSidecarLoadResult loadResult = AirportSidecarLoader.LoadAll(baseDir);

        foreach (string warning in loadResult.Warnings)
        {
            Log.AirportSidecar(warning);
        }

        Log.AirportSidecarsAirportSLoadedFrom(loadResult.Airports.Count, baseDir);

        return new AirportSidecarCatalog(loadResult.Airports, airportKey);
    }

    private static OdpCatalog LoadOdps(string baseDir, Func<string, string> airportKey)
    {
        OdpCatalog catalog = OdpLoader.LoadAll(baseDir, airportKey);
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.ObstacleDeparturesAirportFileSIndexed(catalog.AirportIds.Count, baseDir);
        }

        return catalog;
    }

    private static InitialContactTransferCatalog LoadInitialContactTransfers(string baseDir)
    {
        InitialContactTransferLoadResult loadResult = InitialContactTransferLoader.LoadAll(baseDir);

        foreach (string warning in loadResult.Warnings)
        {
            Log.InitialContactTransfer(warning);
        }

        Log.InitialContactTransfersRuleSLoaded(loadResult.Rules.Count, baseDir);

        return new InitialContactTransferCatalog(loadResult.Rules);
    }

    private static SectorSliceCatalog LoadSectorSlices(string baseDir)
    {
        SectorSliceCatalog catalog = SectorSliceLoader.LoadAll(baseDir);

        foreach (string warning in catalog.Warnings)
        {
            Log.SectorSlices(warning);
        }

        Log.SectorSlicesAreaSLoadedFrom(catalog.Areas.Count, baseDir);

        return catalog;
    }

    private static WakeDirectiveCatalog LoadWakeDirectives(string baseDir)
    {
        WakeDirectiveLoadResult loadResult = WakeDirectiveLoader.LoadAll(baseDir);

        foreach (string warning in loadResult.Warnings)
        {
            Log.WakeDirective(warning);
        }

        Log.WakeDirectivesRuleSLoadedFrom(loadResult.Rules.Count, baseDir);

        return new WakeDirectiveCatalog(loadResult.Rules);
    }

    private string[] BuildSortedNames()
    {
        string[] names = [.. _navDb.Keys];
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);
        return names;
    }

    // ──────────────────────────────────────────────
    //  Military training routes (AP/1B)
    // ──────────────────────────────────────────────

    /// <summary>The loaded AP/1B military training routes and aerial refueling tracks.</summary>
    public MilitaryRouteDatabase MilitaryRoutes => _militaryRoutes;

    /// <summary>True when the token names a published military route (<c>IR149</c>, <c>VR1257</c>).</summary>
    public bool IsMilitaryRoute(string id) => _militaryRoutes.Contains(id);

    /// <summary>The published route, or null. Accepts both <c>IR-149</c> and <c>IR149</c>.</summary>
    public MilitaryRoute? GetMilitaryRoute(string id) => _militaryRoutes.Get(id);

    /// <summary>
    /// Registers military route points as resolvable fixes and shadows each route into the airway
    /// index.
    /// <para>
    /// The shadow registration is what lets <c>JAWY</c> and the radar context menu's
    /// <c>GetFiledAirways</c> accept a military route without either of them learning a second
    /// concept. It is deliberately *not* how routes are expanded: <see cref="ExpandAirwaySegment"/>
    /// walks an airway in either direction, which is wrong for a route AP/1B declares one-way, so
    /// expansion takes its own path and that method refuses to reverse along a military route.
    /// </para>
    /// </summary>
    private void LoadMilitaryRoutes(MilitaryRouteDatabase routes)
    {
        _militaryRoutes = routes;
        if (routes.Count == 0)
        {
            return;
        }

        int clashes = 0;
        foreach (MilitaryRoute route in routes.Routes)
        {
            // Every published direction, not just the one Points exposes: a two-direction refueling
            // track's opposing side is separate geometry with its own point names, and leaving it
            // unregistered would make half of AR4A unresolvable.
            foreach (MilitaryRoutePoint point in route.AllPoints)
            {
                if (_navDb.ContainsKey(point.Name))
                {
                    clashes++;
                    Log.MilitaryRoutePointOnClashesWith(point.Name, route.Designator);
                    continue;
                }

                _militaryRoutePoints[point.Name] = (point.Position.Lat, point.Position.Lon);
            }

            if (_airways.ContainsKey(route.Designator))
            {
                Log.MilitaryRouteClashesWithAPublished(route.Designator);
                continue;
            }

            _airways[route.Designator] =
            [
                [.. route.Points.Select(p => p.Name)],
            ];
        }

        Log.MilitaryRoutesRouteSPointS(routes.Count, _militaryRoutePoints.Count, clashes);
    }

    // ──────────────────────────────────────────────
    //  CIFP loaders (private, per-airport on first access)
    // ──────────────────────────────────────────────

    /// <summary>
    /// Whether this database has a CIFP file to read procedures from. False for a
    /// <see cref="ForTesting" /> instance, which carries only the fixes/runways it was handed — every
    /// loader below must check this, because the parser would otherwise be asked to read an empty path.
    /// </summary>
    private bool HasCifpFile => !string.IsNullOrEmpty(_cifpFilePath) && File.Exists(_cifpFilePath);

    private IReadOnlyList<CifpSidProcedure> LoadSids(string normalizedAirport)
    {
        if (!HasCifpFile)
        {
            return [];
        }

        string icao = CifpIdent(_cifpFilePath, normalizedAirport);
        return CifpParser.ParseSids(_cifpFilePath, icao);
    }

    private IReadOnlyList<CifpSidProcedure> GetSupplementarySids(string supplementaryPath, string normalizedAirport) =>
        _supplementarySidCache.GetOrAdd(
            (supplementaryPath, normalizedAirport),
            key => CifpParser.ParseSids(key.Path, CifpIdent(key.Path, key.Airport))
        );

    private IReadOnlyList<CifpStarProcedure> GetSupplementaryStars(string supplementaryPath, string normalizedAirport) =>
        _supplementaryStarCache.GetOrAdd(
            (supplementaryPath, normalizedAirport),
            key => CifpParser.ParseStars(key.Path, CifpIdent(key.Path, key.Airport))
        );

    private IReadOnlyList<CifpApproachProcedure> GetSupplementaryApproaches(string supplementaryPath, string normalizedAirport) =>
        _supplementaryApproachCache.GetOrAdd(
            (supplementaryPath, normalizedAirport),
            key => CifpParser.ParseApproaches(key.Path, CifpIdent(key.Path, key.Airport))
        );

    /// <summary>
    /// The airport ident <paramref name="cifpFilePath"/> files <paramref name="airport"/>'s records under: the navdata
    /// canonical id (PHNL for HNL, KOAK for OAK), else the id as given (a bare LID such as 12J, which the CIFP files
    /// without a K), else "K" + a 3-character id. The first candidate with records in the file wins; with none, the id as given.
    /// </summary>
    private string CifpIdent(string cifpFilePath, string airport)
    {
        string id = airport.Trim().ToUpperInvariant();
        string? canonical = TryResolveAirport(id, out string resolved) ? resolved : null;
        string? kPrefixed = id.Length <= 3 ? "K" + id : null;
        foreach (string? candidate in (string?[])[canonical, id, kPrefixed])
        {
            if ((candidate is not null) && CifpAirportIndex.HasAirport(cifpFilePath, candidate))
            {
                return candidate;
            }
        }

        return id;
    }

    /// <summary>
    /// Human-readable source label for a supplementary CIFP file used in the retired-procedure advisory:
    /// the AIRAC cycle id for a cycle file (<c>FAACIFP18-2604</c> → <c>"2604"</c>), else the file stem
    /// (e.g. <c>"bundled"</c> for the test bundle).
    /// </summary>
    private static string SupplementarySourceLabel(string path)
    {
        const string prefix = "FAACIFP18-";
        string name = Path.GetFileName(path);
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFileNameWithoutExtension(name)[prefix.Length..];
        }

        return Path.GetFileNameWithoutExtension(name);
    }

    private IReadOnlyList<CifpStarProcedure> LoadStars(string normalizedAirport)
    {
        if (!HasCifpFile)
        {
            return [];
        }

        string icao = CifpIdent(_cifpFilePath, normalizedAirport);
        return CifpParser.ParseStars(_cifpFilePath, icao);
    }

    private IReadOnlyList<CifpApproachProcedure> LoadApproaches(string normalizedAirport)
    {
        if (!HasCifpFile)
        {
            return [];
        }

        string icao = CifpIdent(_cifpFilePath, normalizedAirport);
        return CifpParser.ParseApproaches(_cifpFilePath, icao);
    }

    /// <summary>
    /// The airport's magnetic variation of record (east-positive degrees) from the CIFP airport (PA)
    /// record — the declination the published procedure courses were charted against. Returns null when
    /// unavailable (no CIFP, or no record for the airport). Prefer this over the live WMM declination
    /// when converting a published magnetic procedure course to true, so the course stays aligned with
    /// the runway it was drawn for. Lazily parsed and cached per airport.
    /// </summary>
    public double? GetAirportMagneticVariation(string airportCode)
    {
        if (string.IsNullOrWhiteSpace(airportCode))
        {
            return null;
        }

        string normalized = AirportKey(airportCode);
        return _airportMagVarCache.GetOrAdd(normalized, LoadAirportMagneticVariation);
    }

    private double? LoadAirportMagneticVariation(string normalizedAirport)
    {
        if (!HasCifpFile)
        {
            return null;
        }

        string icao = CifpIdent(_cifpFilePath, normalizedAirport);
        return CifpParser.ParseAirportMagneticVariation(_cifpFilePath, icao);
    }

    /// <summary>
    /// Loads each runway end's landing threshold elevation and ILS category from the CIFP in one pass, so
    /// <see cref="BuildIndex"/> can stamp the elevations onto the runway ends instead of giving both airport elevation, and
    /// <see cref="LocalizerCategory"/> can answer.
    /// </summary>
    private static CifpParser.CifpRunwayEnds LoadCifpRunwayEnds(string cifpFilePath)
    {
        if (!File.Exists(cifpFilePath))
        {
            Log.CIFPFileNotFoundRunwayEnds(cifpFilePath);
            return new CifpParser.CifpRunwayEnds(
                new Dictionary<(string, string), double>(),
                new Dictionary<(string, string), int>(),
                new Dictionary<(string, string), double>()
            );
        }

        CifpParser.CifpRunwayEnds runwayEnds = CifpParser.ParseRunwayEnds(cifpFilePath);
        Log.CIFPRunwayEndsThresholdElevationsLocalizer(runwayEnds.ThresholdElevationsFt.Count, runwayEnds.LocalizerCategories.Count);
        return runwayEnds;
    }

    /// <summary>
    /// The ILS category (1, 2 or 3 for CAT I, II or III) of the localizer serving <paramref name="runwayEnd"/> at
    /// <paramref name="airportId"/>, from the CIFP; null when the end has no localizer, a localizer only (category 0), or
    /// the CIFP does not know the airport or the end.
    /// </summary>
    /// <param name="airportId">The airport's FAA or ICAO id (<c>OAK</c>, <c>KOAK</c>).</param>
    /// <param name="runwayEnd">The runway end, zero-padded or not (<c>01L</c>, <c>1L</c>).</param>
    public int? LocalizerCategory(string airportId, string runwayEnd)
    {
        string designator = RunwayIdentifier.NormalizeDesignator(runwayEnd);

        // The CIFP keys everything by ICAO: the navdata airport's own ICAO id first (PANC for ANC), as the threshold
        // elevations resolve it.
        if (
            (_airportCanonical.TryGetValue(airportId, out string? icaoId)) && (_localizerCategories.TryGetValue((icaoId, designator), out int byIcao))
        )
        {
            return byIcao;
        }

        if (_localizerCategories.TryGetValue((airportId, designator), out int category))
        {
            return category;
        }

        // vNAS carries some US airports by FAA id only.
        return ((airportId.Length == 3) && (_localizerCategories.TryGetValue(("K" + airportId, designator), out int byFaa))) ? byFaa : null;
    }

    /// <summary>
    /// The landing distance available the nav data declares for landing on <paramref name="runwayEnd"/> at
    /// <paramref name="airportId"/>, in feet (AIM 4-3-6.d.2(a)(4)); null when the nav data declares none there (it carries a
    /// zero) or does not know the airport or the end. Never part of a <see cref="RunwayInfo"/>, so never serialized.
    /// </summary>
    /// <param name="airportId">The airport's FAA or ICAO id (<c>OAK</c>, <c>KOAK</c>).</param>
    /// <param name="runwayEnd">The end landed on, zero-padded or not (<c>01L</c>, <c>1L</c>).</param>
    public double? DeclaredLandingDistanceFt(string airportId, string runwayEnd) =>
        (
            (_declaredLandingDistancesFt.TryGetValue(airportId, out Dictionary<string, double>? ends))
            && (ends.TryGetValue(RunwayIdentifier.NormalizeDesignator(runwayEnd), out double declaredFt))
        )
            ? declaredFt
            : null;

    /// <summary>Records <paramref name="end"/>'s declared landing distance under the airport's FAA and ICAO ids; a zero declares none.</summary>
    private void IndexDeclaredLandingDistance(Proto.Airport airport, Runway end)
    {
        if (end.LandingDistanceAvailable <= 0)
        {
            return;
        }

        foreach (string? airportId in (string?[])[airport.FaaId, airport.IcaoId])
        {
            if (string.IsNullOrEmpty(airportId))
            {
                continue;
            }

            if (!_declaredLandingDistancesFt.TryGetValue(airportId, out Dictionary<string, double>? ends))
            {
                ends = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                _declaredLandingDistancesFt[airportId] = ends;
            }

            ends[RunwayIdentifier.NormalizeDesignator(end.Id)] = end.LandingDistanceAvailable;
        }
    }

    /// <summary>
    /// Landing threshold elevation for one runway end, falling back to <paramref name="airportElevationFt"/>
    /// when the CIFP has nothing for it (no CIFP loaded, a non-US airport, or a runway the CIFP omits).
    /// </summary>
    private double ThresholdElevationFt(string? icaoId, string? faaId, string runwayId, double airportElevationFt)
    {
        string designator = RunwayIdentifier.NormalizeDesignator(runwayId);

        if (!string.IsNullOrEmpty(icaoId) && _runwayThresholdElevationsFt.TryGetValue((icaoId, designator), out double byIcao))
        {
            return byIcao;
        }

        // vNAS carries some US airports by FAA id only; the CIFP keys everything by ICAO.
        if (!string.IsNullOrEmpty(faaId) && _runwayThresholdElevationsFt.TryGetValue(("K" + faaId, designator), out double byFaa))
        {
            return byFaa;
        }

        return airportElevationFt;
    }

    private bool IsNonCanonicalAirportId(string ident) =>
        _airportCanonical.TryGetValue(ident, out string? canonical) && !string.Equals(canonical, ident, StringComparison.OrdinalIgnoreCase);

    // A three-character canonical airport id is a US-style id published without an ICAO form. NavData carries some
    // of these in the FAA field (HEY) and some in the ICAO field with no FAA id (TNV); a four-character canonical id
    // is a real ICAO id and keeps the airport.
    private bool IsFaaOnlyAirportId(string ident) =>
        (ident.Length == 3)
        && _airportCanonical.TryGetValue(ident, out string? canonical)
        && string.Equals(canonical, ident, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Indexes "K" + <paramref name="faaId"/> as an id of an airport published with only its FAA id, whose bare id
    /// now resolves to a same-named navaid. Skipped when the K-prefixed key already names an airport or a fix.
    /// </summary>
    private void AddKPrefixedAirportId(string faaId)
    {
        string kId = "K" + faaId;
        if (_navDb.ContainsKey(kId) || _airportCanonical.ContainsKey(kId) || !_airportPositions.TryGetValue(faaId, out (double Lat, double Lon) pos))
        {
            return;
        }

        _navDb[kId] = pos;
        _airportCanonical[kId] = faaId;
        if (_airportFaaIds.TryGetValue(faaId, out string? publishedFaaId))
        {
            _airportFaaIds[kId] = publishedFaaId;
        }
        if (_elevations.TryGetValue(faaId, out double elevation))
        {
            _elevations[kId] = elevation;
        }

        if (_airportNames.TryGetValue(faaId, out string? name))
        {
            _airportNames[kId] = name;
        }
    }

    /// <summary>Fills the station declination table keyed by (identifier, ICAO region, NDB or VHF).</summary>
    private void LoadNavaidDeclinationsByRegion(IReadOnlyDictionary<(string Ident, string Region, bool IsNdb), CifpNavaid> byRegion)
    {
        foreach (((string Ident, string Region, bool IsNdb) key, CifpNavaid info) in byRegion)
        {
            // Left out as the identifier table leaves it out: an ILS/DME's ident is its localizer's.
            if ((info.Type != "ILS/DME") && (info.StationDeclination is { } stationDeclination))
            {
                _navaidDeclinationsByRegion[key] = stationDeclination;
            }
        }
    }

    /// <summary>
    /// Supplements the fix database with VOR, VORTAC, TACAN, DME and NDB navaids from CIFP. The DME of an ILS (type
    /// "ILS/DME") is left out: nothing names it as a fix, its ident is the localizer's and its name the airport's.
    /// </summary>
    private void LoadCifpNavaids(string cifpFilePath)
    {
        if (!File.Exists(cifpFilePath))
        {
            Log.CIFPFileNotFound(cifpFilePath);
            return;
        }

        CifpParser.CifpNavaidSet navaidSet = CifpParser.ParseNavaidSet(cifpFilePath);
        LoadNavaidDeclinationsByRegion(navaidSet.ByRegion);
        IReadOnlyDictionary<string, CifpNavaid> navaids = navaidSet.ByIdent;
        var faaOnlyAirportIds = new List<string>();
        foreach ((string? ident, CifpNavaid info) in navaids)
        {
            if ((info.Type == "ILS/DME") || !PlaceNavaid(ident, info, faaOnlyAirportIds))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(info.Name))
            {
                _navaidNames.TryAdd(ident, info.Name);
            }
            if (!string.IsNullOrEmpty(info.Type))
            {
                _navaidTypes.TryAdd(ident, info.Type);
                _navaidCapabilities.TryAdd(ident, info.Capabilities);
                _navaidServiceVolumes.TryAdd(ident, info.ServiceVolume);
            }
            if (info.StationDeclination is { } stationDeclination)
            {
                _navaidDeclinations.TryAdd(ident, stationDeclination);
            }
        }

        // After every navaid is in, so a navaid named like a K-prefixed id is seen whatever the navaid order.
        foreach (string faaId in faaOnlyAirportIds)
        {
            AddKPrefixedAirportId(faaId);
        }
    }

    /// <summary>
    /// Reads the enroute waypoint types from CIFP into the store behind <see cref="IsRnavOnlyWaypoint"/> and
    /// <see cref="IsVfrWaypoint"/>. A missing file is already reported by <see cref="LoadCifpNavaids"/>, which runs first.
    /// </summary>
    private void LoadCifpEnrouteWaypointTypes(string cifpFilePath)
    {
        if (!File.Exists(cifpFilePath))
        {
            return;
        }

        foreach ((string ident, char type) in CifpParser.ParseEnrouteWaypointTypes(cifpFilePath))
        {
            _enrouteWaypointTypes.TryAdd(ident, type);
        }
    }

    /// <summary>
    /// Puts a CIFP navaid's position in the fix database; false when it is left out, and its name, type and declination
    /// with it. A navaid of a foreign ICAO region only fills an ident nothing holds yet and no US airport's FAA id names, so it
    /// never displaces a USA fix or takes an airport's id (TRI is Tri-Cities, not Piarco; PNA is Pinedale). A navaid of a US region places as the
    /// USA ones do, whichever CIFP area files it (the Honolulu VORTAC HNL, area PAC).
    /// </summary>
    private bool PlaceNavaid(string ident, CifpNavaid info, List<string> faaOnlyAirportIds)
    {
        if (!info.IsDomesticRegion)
        {
            return !_icaoAirportLetterIds.Contains(ident) && _navDb.TryAdd(ident, (info.Lat, info.Lon));
        }

        // A bare FAA airport id (SAC, OAK, HEY) that also names a CIFP navaid resolves to the navaid: a route
        // token means the navaid, and airport callers use GetAirportPosition. The ICAO id (KSAC) keeps the
        // airport; an airport published with only its FAA id gains a K-prefixed id ("KHEY") so a command can
        // still name it. With no navaid, a pure-letter FAA id of an airport with an ICAO id names only a NavData fix
        // within 1 nm of that airport, else no fix at all (_icaoAirportLetterIds).
        if (IsNonCanonicalAirportId(ident))
        {
            _navDb[ident] = (info.Lat, info.Lon);
        }
        else if (IsFaaOnlyAirportId(ident))
        {
            _navDb[ident] = (info.Lat, info.Lon);
            faaOnlyAirportIds.Add(ident);
        }
        else
        {
            _navDb.TryAdd(ident, (info.Lat, info.Lon));
        }

        return true;
    }

    /// <summary>
    /// Returns the published navaid name (e.g. "WOODSIDE" for OSI, "POINT REYES" for PYE)
    /// for <paramref name="code"/>, or <c>null</c> if the code isn't a known VHF navaid.
    /// Sourced from CIFP section D primary records.
    /// </summary>
    public string? GetNavaidName(string code) => _navaidNames.TryGetValue(code, out string? name) ? name : null;

    /// <summary>
    /// Returns the spoken facility type for a navaid ("VOR", "VORTAC", "TACAN", "DME", "NDB"),
    /// or <c>null</c> if the code isn't a known navaid. Sourced from the CIFP navaid class field
    /// (ARINC 424 field 5.35). Used by pilot speech to say e.g. "Mendocino VORTAC" rather than
    /// defaulting every navaid to "VOR".
    /// </summary>
    public string? GetNavaidType(string code) => _navaidTypes.TryGetValue(code, out string? type) ? type : null;

    /// <summary>
    /// What the navaid <paramref name="code"/> gives (radials, a distance, an NDB's bearing) from its CIFP class field, or
    /// <c>null</c> when it is not a known navaid. Stored beside <see cref="GetNavaidType"/>, which spells "VOR" for a VOR with
    /// or without a DME; <see cref="NavaidCapabilities.Refusal"/> reads it.
    /// </summary>
    public NavaidCapability? GetNavaidCapability(string code) =>
        _navaidCapabilities.TryGetValue(code, out NavaidCapability capability) ? capability : null;

    /// <summary>Whether <paramref name="code"/> is a navaid that gives radials: a VOR, VORTAC or TACAN (not a DME or an NDB).</summary>
    public bool IsRadialNavaid(string code) => GetNavaidCapability(code)?.HasFlag(NavaidCapability.Radial) == true;

    /// <summary>
    /// Whether <paramref name="code"/> is a navaid that gives both a magnetic radial and a DME — a VOR/DME, a VORTAC or a
    /// TACAN — the kind a fix-radial-distance may anchor on. A plain VOR, a standalone DME, an NDB/DME, an ILS/DME and a
    /// LOC/DME do not count (7110.65 2-5-3 takes a radial-and-distance fix from a VOR/DME, VORTAC, TACAN or ILS/DME, and a
    /// localizer gives no radials). Read from the CIFP class field (<see cref="GetNavaidCapability"/>), which
    /// <see cref="GetNavaidType"/> reports as "VOR" for a VOR/DME.
    /// </summary>
    public bool IsDmeRadialNavaid(string code) => GetNavaidCapability(code)?.HasFlag(NavaidCapability.Radial | NavaidCapability.Distance) == true;

    /// <summary>
    /// The standard service volume of <paramref name="code"/> (AIM 1-1-8 TBL 1-1-1: a terminal class serves 25 NM, a low or
    /// high one 40 NM) from its CIFP class field, or <c>null</c> when it is not a known navaid.
    /// <see cref="Yaat.Sim.Authoring.Routes.RoutePointResolver.Anchor"/> reads it to keep an FRD within the range the navaid
    /// serves.
    /// </summary>
    public NavaidServiceVolume? GetNavaidServiceVolume(string code) =>
        _navaidServiceVolumes.TryGetValue(code, out NavaidServiceVolume volume) ? volume : null;

    /// <summary>
    /// Whether <paramref name="ident"/> is an RNAV-only enroute waypoint: it has at least one CIFP enroute waypoint record
    /// and every one of them carries ARINC 424 waypoint type W (an RNAV waypoint, defined by latitude and longitude alone).
    /// A fix with a C (combined named intersection and RNAV waypoint) or R (named intersection) record anywhere is not, and
    /// a navaid has no enroute waypoint record.
    /// </summary>
    public bool IsRnavOnlyWaypoint(string ident) => _enrouteWaypointTypes.TryGetValue(ident, out char type) && (type == 'W');

    /// <summary>
    /// Whether <paramref name="ident"/> is a VFR waypoint: its CIFP enroute waypoint record carries ARINC 424 waypoint type V.
    /// AIM 1-1-17, VFR Waypoints, item 3 excludes them from IFR flight plans ("VFR waypoints may not be used on IFR flight
    /// plans").
    /// </summary>
    public bool IsVfrWaypoint(string ident) => _enrouteWaypointTypes.TryGetValue(ident, out char type) && (type == 'V');

    /// <summary>
    /// Returns the navaid's station declination (east-positive degrees, the same sign as
    /// <see cref="MagneticDeclination"/>) from its CIFP record, or <c>null</c> when the navaid is unknown or its
    /// record carries none. A course referenced to a VOR is charted against this value (AIM 1-1-17), not the
    /// live magnetic field.
    /// </summary>
    public double? GetStationDeclination(string navaidId) => _navaidDeclinations.TryGetValue(navaidId, out double declination) ? declination : null;

    /// <summary>
    /// The station declination of the navaid <paramref name="navaidId"/> in the ICAO region and of the kind
    /// <paramref name="navaidRef"/> names, or null when no such navaid record carries one. Unlike
    /// <see cref="GetStationDeclination(string)"/>, which takes an identifier's first USA record, this tells apart the
    /// navaids that share an identifier.
    /// </summary>
    public double? GetStationDeclination(string navaidId, CifpNavaidRef navaidRef) =>
        _navaidDeclinationsByRegion.TryGetValue((navaidId.ToUpperInvariant(), navaidRef.Region, navaidRef.IsNdb), out double declination)
            ? declination
            : null;

    /// <summary>
    /// The localizer's own magnetic variation (east-positive degrees) from its CIFP record, or null when the CIFP holds no
    /// localizer <paramref name="localizerId"/> at <paramref name="airportId"/> or its record carries none.
    /// </summary>
    /// <param name="airportId">The airport's FAA or ICAO id (<c>DNV</c>, <c>KDNV</c>).</param>
    /// <param name="localizerId">The localizer identifier (<c>IDNV</c>).</param>
    public double? GetLocalizerDeclination(string airportId, string localizerId)
    {
        if (string.IsNullOrEmpty(airportId))
        {
            return null;
        }

        // The CIFP keys everything by ICAO: the navdata airport's own ICAO id first, as LocalizerCategory resolves it.
        if (
            (_airportCanonical.TryGetValue(airportId, out string? icaoId))
            && (_localizerDeclinations.TryGetValue((icaoId, localizerId), out double byIcao))
        )
        {
            return byIcao;
        }

        if (_localizerDeclinations.TryGetValue((airportId, localizerId), out double declination))
        {
            return declination;
        }

        return ((airportId.Length == 3) && (_localizerDeclinations.TryGetValue(("K" + airportId, localizerId), out double byFaa))) ? byFaa : null;
    }

    /// <summary>
    /// The declination a published procedure course was charted against (east-positive degrees). In order: the
    /// station declination of the navaid the course is referenced to (AIM 1-1-17b.5(j)(1): the facility's variation
    /// of record), the one of <paramref name="navaidRef"/>'s region and kind when it is given, else the identifier's first
    /// USA record; the localizer's own declination when the course is referenced to a localizer of the airport; the
    /// airport's magnetic variation of record; the modelled declination at the navaid; the modelled
    /// declination at <paramref name="fixPosition"/>. The aircraft's live declination is never used: it would bend a
    /// published course as the aircraft moves.
    /// </summary>
    /// <param name="navaidId">The course's recommended navaid, or null/blank for a course with none (RNAV).</param>
    /// <param name="navaidRef">
    /// Which navaid of that identifier the procedure leg names (<see cref="CifpNavaidRef.ForLeg"/>); null for a typed
    /// identifier or a leg that names no region.
    /// </param>
    /// <param name="airportId">The procedure's airport (ICAO or FAA id).</param>
    /// <param name="fixPosition">Where the course is flown, for the last-resort modelled declination.</param>
    public double GetPublishedCourseDeclination(string? navaidId, CifpNavaidRef? navaidRef, string airportId, LatLon fixPosition)
    {
        string? navaid = string.IsNullOrWhiteSpace(navaidId) ? null : navaidId;
        if ((navaid is not null) && (PublishedNavaidDeclination(navaid, navaidRef, airportId) is { } navaidDeclination))
        {
            return navaidDeclination;
        }

        if (GetAirportMagneticVariation(airportId) is { } airportVariation)
        {
            return airportVariation;
        }

        if ((navaid is not null) && (GetFixPosition(navaid) is { } navaidPosition))
        {
            return MagneticDeclination.GetDeclination(navaidPosition.Lat, navaidPosition.Lon);
        }

        return MagneticDeclination.GetDeclination(fixPosition);
    }

    /// <summary>
    /// The declination of record of the navaid a published course names: the station declination of the region's navaid
    /// when <paramref name="navaidRef"/> is given, else the identifier's, else the airport's localizer of that identifier.
    /// </summary>
    private double? PublishedNavaidDeclination(string navaid, CifpNavaidRef? navaidRef, string airportId)
    {
        if ((navaidRef is { } key) && (GetStationDeclination(navaid, key) is { } keyed))
        {
            return keyed;
        }

        return GetStationDeclination(navaid) ?? GetLocalizerDeclination(airportId, navaid);
    }

    /// <summary>
    /// Canonicalizes an airport identifier to its published FAA id through the loaded navdata's ICAO/FAA pairs
    /// ("KOAK" → "OAK", "PHNL" → "HNL", "PHOG" → "OGG"). Used wherever two airport IDs must be compared without
    /// caring whether the caller wrote ICAO or FAA form; scenario files and vNAS data use both interchangeably. An id
    /// the navdata does not pair with an FAA id, or any id while no navdata is loaded, is uppercased with the CONUS
    /// K-prefix stripped from a 4-character id. It never runs the test loader, so it is safe while a database builds.
    /// </summary>
    public static string NormalizeAirport(string code) => LoadedInstanceOrNull?.AirportKey(code) ?? StripConusK(code);

    /// <summary>
    /// The key this database files and reads airport-keyed data under (custom procedures, gate pronunciations, procedure
    /// caches): the published FAA id its own ICAO/FAA pairs give ("KOAK" → "OAK", "PHNL" → "HNL"), else the id with the
    /// CONUS K-prefix stripped. It reads this database's pairs, which BuildIndex fills before any airport-keyed load, so a
    /// key written while the database builds is the key its reads use, whatever database is installed at the time.
    /// </summary>
    private string AirportKey(string code)
    {
        string upper = code.ToUpperInvariant().Trim();
        return _airportFaaIds.TryGetValue(upper, out string? faaId) ? faaId : StripConusK(upper);
    }

    /// <summary>The id uppercased and trimmed, with the CONUS K-prefix stripped from a 4-character id ("KOAK" → "OAK").</summary>
    private static string StripConusK(string code)
    {
        string upper = code.ToUpperInvariant().Trim();
        return (upper.StartsWith('K') && (upper.Length == 4)) ? upper[1..] : upper;
    }

    /// <summary>
    /// Resolves a user-supplied airport identifier in any common form (FAA "OAK",
    /// ICAO "KOAK", mixed case, surrounding whitespace) to the canonical ICAO form
    /// scenarios use in flight-plan fields. Returns false if no airport in the
    /// navigation database matches the input — callers should reject unknown
    /// airports with a clear error rather than storing them.
    /// </summary>
    /// <param name="input">User-typed airport identifier.</param>
    /// <param name="canonicalId">
    /// On success, the canonical ICAO id (or FAA id if the airport has no published
    /// ICAO). Empty string on failure.
    /// </param>
    public bool TryResolveAirport(string? input, out string canonicalId)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            canonicalId = string.Empty;
            return false;
        }

        string key = input.Trim().ToUpperInvariant();
        if (_airportCanonical.TryGetValue(key, out string? resolved))
        {
            canonicalId = resolved;
            return true;
        }

        canonicalId = string.Empty;
        return false;
    }

    /// <summary>
    /// Resolves an airport identifier in any common form (FAA "OAK", ICAO "KOAK") to the published
    /// FAA identifier, which is the form STARS displays, non-CONUS airports included ("PANC" to "ANC"). It reads
    /// the pairs <see cref="NormalizeAirport"/> keys by, but returns false when the input is unknown or the airport
    /// publishes no FAA id, where <see cref="NormalizeAirport"/> falls back to a K-strip — callers should then fall
    /// back to the identifier as filed rather than substituting the ICAO form.
    /// </summary>
    /// <param name="input">Airport identifier as filed.</param>
    /// <param name="faaId">On success, the published FAA id. Empty string on failure.</param>
    public bool TryResolveFaaId(string? input, out string faaId)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            faaId = string.Empty;
            return false;
        }

        string key = input.Trim().ToUpperInvariant();
        if (_airportFaaIds.TryGetValue(key, out string? resolved))
        {
            faaId = resolved;
            return true;
        }

        faaId = string.Empty;
        return false;
    }

    /// <summary>
    /// Returns true when two airport identifiers refer to the same airport after
    /// <see cref="NormalizeAirport"/>: "KOAK" matches "OAK", and "PHNL" matches "HNL" through the
    /// navdata's ICAO/FAA pairs. Safe on null/empty — empty strings never match anything.
    /// </summary>
    public static bool AirportIdsMatch(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
        {
            return false;
        }
        return NormalizeAirport(a).Equals(NormalizeAirport(b), StringComparison.Ordinal);
    }

    /// <summary>
    /// Canonicalizes an approach shorthand prefix for display and prefix-matching: maps a spelled-out
    /// type word to its single-letter CIFP code (<c>ILS</c>→<c>I</c>, <c>RNAV</c>→<c>R</c>, …) and
    /// zero-pads a single-digit runway number (<c>8R</c>→<c>08R</c>) so a FAA-style no-leading-zero
    /// entry aligns with the stored <c>I08R</c> form. Returns the input unchanged when no approach
    /// type prefix is recognized.
    /// </summary>
    public static string NormalizeApproachShorthand(string shorthand)
    {
        if (string.IsNullOrEmpty(shorthand))
        {
            return shorthand;
        }

        (char? code, string? remainder) = TryStripTypePrefix(shorthand);
        if (code is null)
        {
            return shorthand;
        }

        return code.Value + RunwayIdentifier.NormalizeDesignator(remainder);
    }

    /// <summary>
    /// Splits an approach id, typed shorthand ("ILS28R", "RNAV28RZ") or CIFP ("I28R", "H12-Z"), into its type code, its
    /// normalized runway and the text after the runway designator ("Z", "-Z"); a bare runway ("28R") has no type code. Null
    /// when the id names no runway.
    /// </summary>
    public static (char? TypeCode, string? Runway, string? Variant)? ParseShorthand(string s)
    {
        (char? typeCode, string? rest) = TryStripTypePrefix(s);

        if (typeCode is not null && rest.Length > 0)
        {
            int i = 0;
            while (i < rest.Length && char.IsDigit(rest[i]))
            {
                i++;
            }

            if (i == 0)
            {
                return null;
            }

            if (i < rest.Length && rest[i] is 'L' or 'R' or 'C')
            {
                i++;
            }

            string runway = RunwayIdentifier.NormalizeDesignator(rest[..i]);
            string? variant = i < rest.Length ? rest[i..] : null;

            return (typeCode, runway, variant);
        }

        if (s.Length >= 1 && char.IsDigit(s[0]))
        {
            int i = 0;
            while (i < s.Length && char.IsDigit(s[i]))
            {
                i++;
            }

            if (i < s.Length && s[i] is 'L' or 'R' or 'C')
            {
                i++;
            }

            if (i > 0 && i == s.Length)
            {
                return (null, RunwayIdentifier.NormalizeDesignator(s), null);
            }
        }

        return null;
    }

    // The same prefixes ApproachReadbackName.TypeCodeOfPrefix names for a circling approach id, where no runway digits follow
    // the prefix; keep the two lists in step.
    private static (char? Code, string Remainder) TryStripTypePrefix(string s)
    {
        ReadOnlySpan<(string Prefix, char Code)> prefixes =
        [
            ("ILS", 'I'),
            ("LOC", 'L'),
            ("RNAV", 'R'),
            ("GPS", 'P'),
            ("VOR", 'V'),
            ("NDB", 'N'),
            ("LDA", 'X'),
            ("TACAN", 'T'),
            ("SDF", 'U'),
        ];

        foreach ((string? prefix, char code) in prefixes)
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return (code, s[prefix.Length..]);
            }
        }

        if (s.Length >= 2 && char.IsLetter(s[0]) && char.IsDigit(s[1]))
        {
            char code = char.ToUpperInvariant(s[0]);
            return (code, s[1..]);
        }

        return (null, s);
    }

    /// <summary>
    /// True when a token ends in exactly one digit after its base name, the form of a SID/STAR
    /// version (e.g., "BDEGA4"). A token with no trailing digit, or with more than one
    /// (an FRD or fix-radial such as "SFO145002"), is not a procedure version.
    /// </summary>
    public static bool HasSingleVersionDigit(string rawId) => StripTrailingDigits(rawId).Length == rawId.Length - 1;

    /// <summary>
    /// Strips trailing digits from a procedure ID to get the base name.
    /// E.g., "BDEGA4" → "BDEGA", "CNDEL5" → "CNDEL". Preserves at least 2 characters.
    /// Returns the input unchanged if no trailing digits exist.
    /// </summary>
    public static string StripTrailingDigits(string s)
    {
        int end = s.Length;
        while (end > 2 && char.IsDigit(s[end - 1]))
        {
            end--;
        }

        return end == s.Length ? s : s[..end];
    }

    /// <summary>
    /// Alternate CIFP approach route-type codes to try when the primary type code parsed from the
    /// shorthand doesn't match a published approach. RNAV shorthand ('R'/'H') alternates within the
    /// RNAV (GPS)/RNAV (RNP) pair. A spoken/typed "VOR" maps to 'V', but the FAA CIFP codes most VOR
    /// approaches 'S' (VOR) or 'D' (VOR/DME); 'V' appears on a few, so a VOR clearance must also match the 'S'/'D' forms (AIM 1-1-3: VOR,
    /// VOR/DME and VORTAC are one navigation family). NDB ('N') and NDB/DME ('Q') pair the same way.
    /// Ordered so the straight-in forms win first.
    /// </summary>
    private static char[] GetAlternateTypeCodes(char typeCode) =>
        typeCode switch
        {
            'H' => ['R'],
            'R' => ['H'],
            'N' => ['Q'],
            'Q' => ['N'],
            'V' => ['S', 'D'],
            'S' => ['V', 'D'],
            'D' => ['V', 'S'],
            _ => [],
        };
}

internal static partial class NavigationDatabaseLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Refusing to reverse along military route {Route}: routes are one-way")]
    internal static partial void RefusingToReverseAlongMilitaryRoute(this ILogger logger, string route);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "{Kind} {ProcedureId} at {Airport} resolved from {Artcc} ARTCC-supplied procedure data (absent from current FAA cycle)"
    )]
    internal static partial void AtResolvedFromARTCCSuppliedProcedure(
        this ILogger logger,
        string kind,
        string procedureId,
        string airport,
        string artcc
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Airport} has no {Kind}s in the current CIFP cycle; skipping the supplementary-cycle chain")]
    internal static partial void HasNoSInTheCurrent(this ILogger logger, string airport, string kind);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "SID {SidId} at {Airport} resolved from supplementary CIFP {Cycle} (absent from current FAA cycle)"
    )]
    internal static partial void SIDAtResolvedFromSupplementaryCIFP(this ILogger logger, string sidId, string airport, string cycle);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "STAR {StarId} at {Airport} resolved from supplementary CIFP {Cycle} (absent from current FAA cycle)"
    )]
    internal static partial void STARAtResolvedFromSupplementaryCIFP(this ILogger logger, string starId, string airport, string cycle);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Approach {ApproachId} at {Airport} resolved from supplementary CIFP {Cycle} (absent from current FAA cycle)"
    )]
    internal static partial void ApproachAtResolvedFromSupplementaryCIFP(this ILogger logger, string approachId, string airport, string cycle);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Navigation database built: {Count} entries ({Airports} airports + {Fixes} fixes + {Runways} runways + {Airways} airways)"
    )]
    internal static partial void NavigationDatabaseBuiltEntriesAirportsFixes(
        this ILogger logger,
        int count,
        int airports,
        int fixes,
        int runways,
        int airways
    );

    [LoggerMessage(Level = LogLevel.Information, Message = "Procedure index: {Sids} SIDs, {Stars} STARs")]
    internal static partial void ProcedureIndexSIDsSTARs(this ILogger logger, int sids, int stars);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Custom procedure: {Warning}")]
    internal static partial void CustomProcedure(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Information, Message = "Custom procedures: {Airports} airport(s) from {Files} ARTCC fragment(s)")]
    internal static partial void CustomProceduresAirportSFromARTCC(this ILogger logger, int airports, int files);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Custom {Kind} {ProcedureId} at {Airport} in {File} duplicates one already loaded from {Owner}; ignoring the later one"
    )]
    internal static partial void CustomAtInDuplicatesOneAlready(
        this ILogger logger,
        string kind,
        string procedureId,
        string airport,
        string file,
        string owner
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Custom {Kind} {ProcedureId} at {Airport} ({Artcc}) is shadowed by the current FAA CIFP cycle, which publishes it "
            + "— the fragment {File} is no longer needed"
    )]
    internal static partial void CustomAtIsShadowedByThe(
        this ILogger logger,
        string kind,
        string procedureId,
        string airport,
        string artcc,
        string file
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "Custom fix: {Warning}")]
    internal static partial void CustomFix(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Custom fix {Alias}: failed to resolve FRD '{Frd}'")]
    internal static partial void CustomFixFailedToResolveFRD(this ILogger logger, string alias, string frd);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Custom fix alias '{Alias}' conflicts with " + "existing entry")]
    internal static partial void CustomFixAliasConflictsWithExisting(this ILogger logger, string alias);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Custom fixes: {Added} aliases added from {Total} definitions, {Patterns} speech patterns"
    )]
    internal static partial void CustomFixesAliasesAddedFromDefinitions(this ILogger logger, int added, int total, int patterns);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fix pronunciation: {Warning}")]
    internal static partial void FixPronunciation(this ILogger logger, string warning);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Fix pronunciations: {Count} fixes loaded from {Files} definitions ({DisplayNames} display names)"
    )]
    internal static partial void FixPronunciationsFixesLoadedFromDefinitions(this ILogger logger, int count, int files, int displayNames);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Gate pronunciation: {Warning}")]
    internal static partial void GatePronunciation(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Information, Message = "Gate pronunciations: {Airports} airports loaded from {Files} files")]
    internal static partial void GatePronunciationsAirportsLoadedFromFiles(this ILogger logger, int airports, int files);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Procedure pronunciation: {Warning}")]
    internal static partial void ProcedurePronunciation(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Information, Message = "Procedure pronunciations: {Count} procedures loaded from {Definitions} definitions")]
    internal static partial void ProcedurePronunciationsProceduresLoadedFromDefinitions(this ILogger logger, int count, int definitions);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Airport sidecar: {Warning}")]
    internal static partial void AirportSidecar(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Information, Message = "Airport sidecars: {Count} airport(s) loaded from {BaseDir}")]
    internal static partial void AirportSidecarsAirportSLoadedFrom(this ILogger logger, int count, string baseDir);

    [LoggerMessage(Level = LogLevel.Information, Message = "Obstacle departures: {Count} airport file(s) indexed from {BaseDir}")]
    internal static partial void ObstacleDeparturesAirportFileSIndexed(this ILogger logger, int count, string baseDir);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Initial contact transfer: {Warning}")]
    internal static partial void InitialContactTransfer(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Information, Message = "Initial contact transfers: {Count} rule(s) loaded from {BaseDir}")]
    internal static partial void InitialContactTransfersRuleSLoaded(this ILogger logger, int count, string baseDir);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sector slices: {Warning}")]
    internal static partial void SectorSlices(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sector slices: {Count} area(s) loaded from {BaseDir}")]
    internal static partial void SectorSlicesAreaSLoadedFrom(this ILogger logger, int count, string baseDir);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wake directive: {Warning}")]
    internal static partial void WakeDirective(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wake directives: {Count} rule(s) loaded from {BaseDir}")]
    internal static partial void WakeDirectivesRuleSLoadedFrom(this ILogger logger, int count, string baseDir);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Military route point {Point} on {Route} clashes with an existing fix; the real fix wins")]
    internal static partial void MilitaryRoutePointOnClashesWith(this ILogger logger, string point, string route);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Military route {Route} clashes with a published airway; skipping shadow registration")]
    internal static partial void MilitaryRouteClashesWithAPublished(this ILogger logger, string route);

    [LoggerMessage(Level = LogLevel.Information, Message = "Military routes: {RouteCount} route(s), {PointCount} point(s), {Clashes} name clash(es)")]
    internal static partial void MilitaryRoutesRouteSPointS(this ILogger logger, int routeCount, int pointCount, int clashes);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "CIFP file not found, runway ends fall back to airport elevation and none has an ILS category: {Path}"
    )]
    internal static partial void CIFPFileNotFoundRunwayEnds(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "CIFP runway ends: {Elevations} threshold elevations, {Categories} localizer categories")]
    internal static partial void CIFPRunwayEndsThresholdElevationsLocalizer(this ILogger logger, int elevations, int categories);

    [LoggerMessage(Level = LogLevel.Warning, Message = "CIFP file not found: {Path}")]
    internal static partial void CIFPFileNotFound(this ILogger logger, string path);
}
