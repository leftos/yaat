using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Data;

/// <summary>
/// Airport-keyed lookup over the unified per-airport ground sidecars loaded from
/// <c>Data/ARTCCs/{ARTCC}/Airports/*.json</c>. Replaces the former separate AvoidTaxiway and TaxiRoute
/// catalogs. Keys accept either ICAO ("KOAK", "PHNL") or FAA short form ("OAK", "HNL"); both normalize to the same
/// key through the catalog's airport-key function — the owning database's own key when a
/// <see cref="NavigationDatabase"/> builds it, else <see cref="NavigationDatabase.NormalizeAirport"/>. Multiple files for
/// the same airport merge.
/// All accessors are never-null.
/// </summary>
public sealed class AirportSidecarCatalog
{
    public static AirportSidecarCatalog Empty { get; } = new([]);

    private static readonly ILogger Log = SimLog.CreateLogger("AirportSidecarCatalog");

    private static readonly IReadOnlySet<string> EmptyTaxiwaySet = new HashSet<string>();

    private readonly Dictionary<string, HashSet<string>> _avoidByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<TaxiRouteDefinition>> _routesByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ImplicitConnectorEntry>> _connectorsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CrossingPair>> _crossingPairsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<OneWayConstraint>> _oneWayByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<BlockedTurn>> _blockedTurnsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<AdwWindow>> _adwByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, ExitSide>> _exitDirectionsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<(string Runway, ArrivalClass Class), ExitSide>> _classExitDirectionsByAirport = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<string, HashSet<string>> _cargoOperatorsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _gaOperatorsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _nonGateParkingByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _pushbackAtDiscretionByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _helipadsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ParkingAreaAlias>> _parkingAreasByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ExitCapacityRule>> _exitCapacityByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ClimbOutInstruction>> _climbOutsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _movementAreaByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _nonMovementByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, StandDeparture>> _standDeparturesByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<StandDepartureArea>> _standDepartureAreasByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<StandLeadIn>> _standLeadInsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<SpotEdgeChain>> _spotEdgesByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CornerFilletOverride>> _cornerFilletsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CornerFilletOverrides> _cornerFilletSetsByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _asdexLandingTaxiwaysByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _emptyAsdexLandingTaxiwaysByAirport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _listedAsdexLandingTaxiwaysByAirport = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, StandDeparture> NoStandDepartures = new Dictionary<string, StandDeparture>();

    private readonly Func<string, string> _airportKey;

    public AirportSidecarCatalog(IEnumerable<AirportSidecar> airports)
        : this(airports, NavigationDatabase.NormalizeAirport) { }

    /// <summary>
    /// A catalog keying every write and read by <paramref name="airportKey"/>, so a database building it while another
    /// is installed files each airport under the key its own reads use ("PHNL" and "HNL" alike).
    /// </summary>
    public AirportSidecarCatalog(IEnumerable<AirportSidecar> airports, Func<string, string> airportKey)
    {
        _airportKey = airportKey;
        foreach (AirportSidecar airport in airports)
        {
            if (string.IsNullOrWhiteSpace(airport.AirportId))
            {
                continue;
            }

            string key = _airportKey(airport.AirportId);
            MergeAvoidedTaxiways(key, airport.AvoidTaxiways);
            MergeTaxiRoutes(key, airport.TaxiRoutes);
            MergeImplicitConnectors(key, airport.ImplicitConnectors);
            MergeCrossingPairs(key, airport.CrossingPairs);
            MergeOneWayConstraints(key, airport.OneWayEdges);
            MergeBlockedTurns(key, airport.BlockedTurns);
            MergeAdw(key, airport.Adw);
            MergeExitDirections(key, airport.ExitDirections);
            MergeNames(_cargoOperatorsByAirport, key, airport.CargoOperators);
            MergeNames(_gaOperatorsByAirport, key, airport.GaOperators);
            MergeNames(_nonGateParkingByAirport, key, airport.NonGateParking);
            MergeNames(_pushbackAtDiscretionByAirport, key, airport.PushbackAtDiscretionStands);
            MergeNames(_helipadsByAirport, key, airport.Helipads);
            MergeParkingAreas(key, airport.ParkingAreas);
            MergeExitCapacity(key, airport.ExitCapacity);
            MergeClimbOuts(key, airport.ClimbOuts);
            MergeNames(_movementAreaByAirport, key, airport.MovementAreaTaxiways);
            MergeNames(_nonMovementByAirport, key, airport.NonMovementTaxilanes);
            MergeStandDepartures(key, airport.StandDepartureOverrides);
            MergeStandDepartureAreas(key, airport.StandDepartureAreas);
            MergeStandLeadIns(key, airport.StandLeadIns);
            MergeSpotEdges(key, airport.SpotEdges);
            MergeCornerFillets(key, airport.CornerFillets);
            MergeAsdexLandingTaxiways(key, airport);
        }

        foreach ((string key, List<CornerFilletOverride> list) in _cornerFilletsByAirport)
        {
            _cornerFilletSetsByAirport[key] = new CornerFilletOverrides(list);
        }
    }

    /// <summary>
    /// The airport sidecars' <c>asdexLandingTaxiways</c>. A file with no list is not a declaration, so an airport whose every file
    /// leaves it out keeps any-taxiway alerting. A file's list unions into the airport's set — de-duplicating across an airport's
    /// files — but an empty list is a declaration that nothing alerts, which cannot stand beside another file's list: the list
    /// wins, and the clash is logged with both file names.
    /// </summary>
    private void MergeAsdexLandingTaxiways(string key, AirportSidecar airport)
    {
        if (airport.AsdexLandingTaxiways is not { } declared)
        {
            return;
        }

        if (!_asdexLandingTaxiwaysByAirport.TryGetValue(key, out HashSet<string>? set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _asdexLandingTaxiwaysByAirport[key] = set;
        }

        if (declared.Count == 0)
        {
            if (set.Count > 0)
            {
                LogEmptyDeclarationOverridden(airport.AirportId, airport.SourceFile, _listedAsdexLandingTaxiwaysByAirport.GetValueOrDefault(key));
                return;
            }

            _emptyAsdexLandingTaxiwaysByAirport.TryAdd(key, airport.SourceFile);
            return;
        }

        set.UnionWith(declared);
        _listedAsdexLandingTaxiwaysByAirport.TryAdd(key, airport.SourceFile);
        if (_emptyAsdexLandingTaxiwaysByAirport.Remove(key, out string? emptyFile) && !SameFile(emptyFile, airport.SourceFile))
        {
            LogEmptyDeclarationOverridden(airport.AirportId, emptyFile, airport.SourceFile);
        }
    }

    private static bool SameFile(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    /// <summary>Logs one file's empty <c>asdexLandingTaxiways</c> losing to another file's list for the same airport.</summary>
    private static void LogEmptyDeclarationOverridden(string airportId, string? emptyFile, string? listedFile) =>
        Log.DeclaresAnEmptyAsdexLandingTaxiwaysListWhile(airportId, emptyFile ?? "(unknown file)", listedFile ?? "(unknown file)");

    /// <summary>
    /// Taxiway names the airport's sidecar limits the ASDE-X taxiway-landing alert to, as the layout spells them, matched
    /// case-insensitively. Null when no sidecar declares the list (any taxiway alerts); an empty set when a file declares an empty
    /// list and no other file lists taxiways (no taxiway-landing alert). Another file's list overrides an empty declaration, with a
    /// logged warning. Read by <see cref="Yaat.Sim.Simulation.SimulationEngine.TickAsdexAlerts"/> through
    /// <see cref="Yaat.Sim.Asdex.AsdexConfiguredTaxiways"/>.
    /// </summary>
    public IReadOnlySet<string>? GetAsdexLandingTaxiways(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return null;
        }

        return _asdexLandingTaxiwaysByAirport.TryGetValue(_airportKey(airportId), out HashSet<string>? set) ? set : null;
    }

    private void MergeStandLeadIns(string key, IReadOnlyList<StandLeadIn> leadIns)
    {
        if (leadIns.Count == 0)
        {
            return;
        }

        if (!_standLeadInsByAirport.TryGetValue(key, out List<StandLeadIn>? list))
        {
            list = [];
            _standLeadInsByAirport[key] = list;
        }

        // Last file wins on a per-stand clash, keeping one lead-in per stand.
        foreach (StandLeadIn leadIn in leadIns)
        {
            list.RemoveAll(existing => string.Equals(existing.Stand, leadIn.Stand, StringComparison.OrdinalIgnoreCase));
            list.Add(leadIn);
        }
    }

    /// <summary>
    /// The airport sidecar's stand lead-ins, one per stand, in load order. Never null — returns an empty list when the
    /// airport has none. Passed to <see cref="GeoJsonParser"/>, which draws each listed stand's connector to the named
    /// taxiway's vertex.
    /// </summary>
    public IReadOnlyList<StandLeadIn> GetStandLeadIns(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _standLeadInsByAirport.TryGetValue(key, out List<StandLeadIn>? list) ? list : [];
    }

    private void MergeSpotEdges(string key, IReadOnlyList<SpotEdgeChain> chains)
    {
        if (chains.Count == 0)
        {
            return;
        }

        if (!_spotEdgesByAirport.TryGetValue(key, out List<SpotEdgeChain>? list))
        {
            list = [];
            _spotEdgesByAirport[key] = list;
        }

        // A chain with the same name and path as one an earlier file merged replaces it in its place; others append.
        foreach (SpotEdgeChain chain in chains)
        {
            int existing = list.FindIndex(merged => merged.HasSameNameAndPath(chain));
            if (existing >= 0)
            {
                list[existing] = chain;
            }
            else
            {
                list.Add(chain);
            }
        }
    }

    /// <summary>
    /// The airport sidecar's spot-edge chains, in load order, one per name and path. Never null — returns an empty list
    /// when the airport has none. Passed to <see cref="GeoJsonParser"/> through <see cref="LayoutInputs.SpotEdges"/>.
    /// </summary>
    public IReadOnlyList<SpotEdgeChain> GetSpotEdges(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _spotEdgesByAirport.TryGetValue(key, out List<SpotEdgeChain>? list) ? list : [];
    }

    private void MergeCornerFillets(string key, IReadOnlyList<CornerFilletOverride> overrides)
    {
        if (overrides.Count == 0)
        {
            return;
        }

        if (!_cornerFilletsByAirport.TryGetValue(key, out List<CornerFilletOverride>? list))
        {
            list = [];
            _cornerFilletsByAirport[key] = list;
        }

        // An override for the same corner as one an earlier file merged replaces it in its place; others append.
        foreach (CornerFilletOverride corner in overrides)
        {
            int existing = list.FindIndex(merged => merged.HasSameKey(corner));
            if (existing >= 0)
            {
                list[existing] = corner;
            }
            else
            {
                list.Add(corner);
            }
        }
    }

    /// <summary>
    /// The airport sidecar's per-corner fillet overrides, in load order, one per corner key
    /// (<see cref="CornerFilletOverride.HasSameKey"/>). Never null — returns <see cref="CornerFilletOverrides.None"/> when
    /// the airport has none. Passed to <see cref="GeoJsonParser"/> through <see cref="LayoutInputs.CornerFillets"/>.
    /// </summary>
    public CornerFilletOverrides GetCornerFillets(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return CornerFilletOverrides.None;
        }

        string key = NavigationDatabase.NormalizeAirport(airportId);
        return _cornerFilletSetsByAirport.TryGetValue(key, out CornerFilletOverrides? set) ? set : CornerFilletOverrides.None;
    }

    private void MergeStandDepartureAreas(string key, IReadOnlyList<StandDepartureArea> areas)
    {
        if (areas.Count == 0)
        {
            return;
        }

        if (!_standDepartureAreasByAirport.TryGetValue(key, out List<StandDepartureArea>? list))
        {
            list = [];
            _standDepartureAreasByAirport[key] = list;
        }

        // Files concatenate in load order, so the first matching rule across them wins.
        list.AddRange(areas);
    }

    /// <summary>
    /// The airport sidecar's stand-departure area rules in load order, the first matching rule winning. Never null —
    /// returns an empty list when the airport has none. Read by <see cref="StandDepartures.StandDepartureOf"/>.
    /// </summary>
    public IReadOnlyList<StandDepartureArea> GetStandDepartureAreas(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _standDepartureAreasByAirport.TryGetValue(key, out List<StandDepartureArea>? list) ? list : [];
    }

    private void MergeStandDepartures(string key, IReadOnlyDictionary<string, StandDeparture> overrides)
    {
        if (overrides.Count == 0)
        {
            return;
        }

        if (!_standDeparturesByAirport.TryGetValue(key, out Dictionary<string, StandDeparture>? byStand))
        {
            byStand = new Dictionary<string, StandDeparture>(StringComparer.OrdinalIgnoreCase);
            _standDeparturesByAirport[key] = byStand;
        }

        // Last file wins on a per-stand clash.
        foreach ((string stand, StandDeparture departure) in overrides)
        {
            byStand[stand] = departure;
        }
    }

    /// <summary>
    /// The airport sidecar's stand-departure overrides, stand name (case-insensitive) to departure. Never null — returns
    /// an empty map when the airport overrides none. Read by <see cref="StandDepartures.StandDepartureOf"/>.
    /// </summary>
    public IReadOnlyDictionary<string, StandDeparture> GetStandDepartureOverrides(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return NoStandDepartures;
        }

        string key = _airportKey(airportId);
        return _standDeparturesByAirport.TryGetValue(key, out Dictionary<string, StandDeparture>? byStand) ? byStand : NoStandDepartures;
    }

    private static void MergeNames(Dictionary<string, HashSet<string>> byAirport, string key, IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return;
        }

        if (!byAirport.TryGetValue(key, out HashSet<string>? set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            byAirport[key] = set;
        }

        set.UnionWith(names);
    }

    /// <summary>
    /// Taxiway names the airport's sidecar forces to movement area. Never null — returns an empty set when the
    /// airport lists none. Read by <see cref="Yaat.Sim.Data.Airport.MovementAreaClassification"/>, where it wins over
    /// <see cref="GetNonMovementTaxilanes"/> for a name both list.
    /// </summary>
    public IReadOnlySet<string> GetMovementAreaTaxiways(string airportId) => NamesFor(_movementAreaByAirport, airportId);

    /// <summary>
    /// Taxiway names the airport's sidecar forces to non-movement ramp taxilanes. Never null — returns an empty set
    /// when the airport lists none. Read by <see cref="Yaat.Sim.Data.Airport.MovementAreaClassification"/>.
    /// </summary>
    public IReadOnlySet<string> GetNonMovementTaxilanes(string airportId) => NamesFor(_nonMovementByAirport, airportId);

    private IReadOnlySet<string> NamesFor(Dictionary<string, HashSet<string>> byAirport, string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return EmptyTaxiwaySet;
        }

        return byAirport.TryGetValue(_airportKey(airportId), out HashSet<string>? set) ? set : EmptyTaxiwaySet;
    }

    private void MergeExitDirections(string key, IReadOnlyList<ExitDirectionOverride> overrides)
    {
        if (overrides.Count == 0)
        {
            return;
        }

        // Last file wins on a per-runway (and per-class) clash, mirroring the loader's within-file rule.
        foreach (ExitDirectionOverride entry in overrides)
        {
            if (entry.ArrivalClass is { } arrivalClass)
            {
                if (!_classExitDirectionsByAirport.TryGetValue(key, out Dictionary<(string Runway, ArrivalClass Class), ExitSide>? byClass))
                {
                    byClass = [];
                    _classExitDirectionsByAirport[key] = byClass;
                }

                byClass[(entry.Runway.ToUpperInvariant(), arrivalClass)] = entry.Side;
                continue;
            }

            if (!_exitDirectionsByAirport.TryGetValue(key, out Dictionary<string, ExitSide>? byRunway))
            {
                byRunway = new Dictionary<string, ExitSide>(StringComparer.OrdinalIgnoreCase);
                _exitDirectionsByAirport[key] = byRunway;
            }

            byRunway[entry.Runway] = entry.Side;
        }
    }

    private void MergeParkingAreas(string key, IReadOnlyList<ParkingAreaAlias> areas)
    {
        if (areas.Count == 0)
        {
            return;
        }

        if (!_parkingAreasByAirport.TryGetValue(key, out List<ParkingAreaAlias>? list))
        {
            list = [];
            _parkingAreasByAirport[key] = list;
        }

        // Files concatenate in load order, so the first area matching a remark across them wins.
        list.AddRange(areas);
    }

    /// <summary>
    /// The upper-cased three-letter operators whose arrivals the airport's sidecar counts as cargo. Never null — returns an
    /// empty set when the airport lists none. Read by <see cref="ArrivalExitSide"/>.
    /// </summary>
    public IReadOnlySet<string> GetCargoOperators(string airportId) => NamesFor(_cargoOperatorsByAirport, airportId);

    /// <summary>
    /// The upper-cased three-letter operators whose arrivals the airport's sidecar counts as general aviation: for a
    /// <c>ga</c> <c>exitDirections</c> entry (<see cref="ArrivalExitSide"/>) and for the parking pool, where a listed
    /// operator parks among the general-aviation stands rather than an airline's
    /// (<see cref="Yaat.Sim.Pilot.ArrivalParkingPicker"/>). Never null — returns an empty set when the airport lists none.
    /// </summary>
    public IReadOnlySet<string> GetGaOperators(string airportId) => NamesFor(_gaOperatorsByAirport, airportId);

    /// <summary>
    /// The parking names the airport's sidecar lists in <c>nonGateParking</c> (runway and terminal markers, layout
    /// placeholders), compared case-insensitively: an arrival never picks one for itself
    /// (<see cref="Yaat.Sim.Pilot.ArrivalParkingPicker"/>). Never null — returns an empty set when the airport lists none.
    /// </summary>
    public IReadOnlySet<string> GetNonGateParking(string airportId) => NamesFor(_nonGateParkingByAirport, airportId);

    /// <summary>
    /// Whether the airport's sidecar marks the stand in <c>pushbackAtDiscretionStands</c>, by name or by a pattern ending in
    /// <c>*</c>, case-insensitive. False for an airport or a stand no sidecar lists.
    /// </summary>
    public bool IsPushbackAtDiscretion(string airportId, string standName) =>
        NamesFor(_pushbackAtDiscretionByAirport, airportId).Any(pattern => StandPattern.Matches(pattern, standName));

    /// <summary>
    /// The parking names the airport's sidecar lists in <c>helipads</c>, in ordinal order: the layout build makes each parking
    /// feature of a listed name a helipad (<see cref="Yaat.Sim.Data.Airport.GeoJsonParser"/>). Never null — returns an
    /// empty list when the airport lists none.
    /// </summary>
    public IReadOnlyList<string> GetHelipads(string airportId) => [.. NamesFor(_helipadsByAirport, airportId).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The parking areas a flight-plan remark may name at the airport, in load order, the first match winning. Never null —
    /// returns an empty list when the airport has none. Read by <see cref="ArrivalExitSide"/>.
    /// </summary>
    public IReadOnlyList<ParkingAreaAlias> GetParkingAreas(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _parkingAreasByAirport.TryGetValue(key, out List<ParkingAreaAlias>? list) ? list : [];
    }

    /// <summary>
    /// Sidecar-authored default exit side for arrivals of <paramref name="arrivalClass"/> on one landing runway end, or null
    /// when none is authored for that class (a class-less entry is not consulted: see
    /// <see cref="GetExitDirection(string, string)"/>). Read by <see cref="ArrivalExitSide"/>. The designator is
    /// zero-pad-normalized before lookup.
    /// </summary>
    public ExitSide? GetExitDirection(string airportId, string runwayDesignator, ArrivalClass arrivalClass)
    {
        if (string.IsNullOrWhiteSpace(airportId) || string.IsNullOrWhiteSpace(runwayDesignator))
        {
            return null;
        }

        string key = _airportKey(airportId);
        if (!_classExitDirectionsByAirport.TryGetValue(key, out Dictionary<(string Runway, ArrivalClass Class), ExitSide>? byClass))
        {
            return null;
        }

        string runway = RunwayIdentifier.NormalizeDesignator(runwayDesignator.Trim().ToUpperInvariant());
        return byClass.TryGetValue((runway, arrivalClass), out ExitSide side) ? side : null;
    }

    private void MergeExitCapacity(string key, IReadOnlyList<ExitCapacityRule> rules)
    {
        if (rules.Count == 0)
        {
            return;
        }

        if (!_exitCapacityByAirport.TryGetValue(key, out List<ExitCapacityRule>? list))
        {
            list = [];
            _exitCapacityByAirport[key] = list;
        }

        list.AddRange(rules);
    }

    private void MergeClimbOuts(string key, IReadOnlyList<ClimbOutInstruction> climbOuts)
    {
        if (climbOuts.Count == 0)
        {
            return;
        }

        if (!_climbOutsByAirport.TryGetValue(key, out List<ClimbOutInstruction>? list))
        {
            list = [];
            _climbOutsByAirport[key] = list;
        }

        // Last file wins per runway, and for the airport's default.
        foreach (ClimbOutInstruction climbOut in climbOuts)
        {
            list.RemoveAll(existing => existing.Runway == climbOut.Runway);
            list.Add(climbOut);
        }
    }

    /// <summary>
    /// What the airport's sidecar has IFR traffic fly after a low approach off an instrument approach to
    /// <paramref name="runwayDesignator"/>: that runway's entry, else the airport's default. Null when it has neither.
    /// </summary>
    public ClimbOutInstruction? GetClimbOut(string airportId, string runwayDesignator)
    {
        if (string.IsNullOrWhiteSpace(airportId) || !_climbOutsByAirport.TryGetValue(_airportKey(airportId), out List<ClimbOutInstruction>? list))
        {
            return null;
        }

        string runway = RunwayIdentifier.NormalizeDesignator(runwayDesignator.Trim().ToUpperInvariant());
        return list.Find(climbOut => climbOut.Runway == runway) ?? list.Find(climbOut => climbOut.Runway is null);
    }

    private void MergeAdw(string key, IReadOnlyList<AdwWindow> windows)
    {
        if (windows.Count == 0)
        {
            return;
        }

        if (!_adwByAirport.TryGetValue(key, out List<AdwWindow>? list))
        {
            list = [];
            _adwByAirport[key] = list;
        }

        list.AddRange(windows);
    }

    private void MergeAvoidedTaxiways(string key, IReadOnlyList<AvoidTaxiwayEntry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        if (!_avoidByAirport.TryGetValue(key, out HashSet<string>? set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _avoidByAirport[key] = set;
        }

        foreach (AvoidTaxiwayEntry entry in entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.Name))
            {
                set.Add(entry.Name);
            }
        }
    }

    private void MergeTaxiRoutes(string key, IReadOnlyList<TaxiRouteDefinition> routes)
    {
        if (routes.Count == 0)
        {
            return;
        }

        if (!_routesByAirport.TryGetValue(key, out List<TaxiRouteDefinition>? list))
        {
            list = [];
            _routesByAirport[key] = list;
        }

        list.AddRange(routes);
    }

    private void MergeImplicitConnectors(string key, IReadOnlyList<ImplicitConnectorEntry> connectors)
    {
        if (connectors.Count == 0)
        {
            return;
        }

        if (!_connectorsByAirport.TryGetValue(key, out List<ImplicitConnectorEntry>? list))
        {
            list = [];
            _connectorsByAirport[key] = list;
        }

        list.AddRange(connectors);
    }

    private void MergeCrossingPairs(string key, IReadOnlyList<CrossingPair> pairs)
    {
        if (pairs.Count == 0)
        {
            return;
        }

        if (!_crossingPairsByAirport.TryGetValue(key, out List<CrossingPair>? list))
        {
            list = [];
            _crossingPairsByAirport[key] = list;
        }

        list.AddRange(pairs);
    }

    private void MergeOneWayConstraints(string key, IReadOnlyList<OneWayConstraint> constraints)
    {
        if (constraints.Count == 0)
        {
            return;
        }

        if (!_oneWayByAirport.TryGetValue(key, out List<OneWayConstraint>? list))
        {
            list = [];
            _oneWayByAirport[key] = list;
        }

        list.AddRange(constraints);
    }

    private void MergeBlockedTurns(string key, IReadOnlyList<BlockedTurn> turns)
    {
        if (turns.Count == 0)
        {
            return;
        }

        if (!_blockedTurnsByAirport.TryGetValue(key, out List<BlockedTurn>? list))
        {
            list = [];
            _blockedTurnsByAirport[key] = list;
        }

        list.AddRange(turns);
    }

    /// <summary>
    /// Set of taxiway names the AUTO router should avoid at the given airport. Never null — returns an
    /// empty set when the airport has no configured avoided taxiways.
    /// </summary>
    public IReadOnlySet<string> GetAvoidedTaxiways(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return EmptyTaxiwaySet;
        }

        string key = _airportKey(airportId);
        return _avoidByAirport.TryGetValue(key, out HashSet<string>? set) ? set : EmptyTaxiwaySet;
    }

    /// <summary>
    /// Preset taxi routes registered for the given airport. Never null — returns an empty list when the
    /// airport has no configured routes.
    /// </summary>
    public IReadOnlyList<TaxiRouteDefinition> GetTaxiRoutes(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _routesByAirport.TryGetValue(key, out List<TaxiRouteDefinition>? list) ? list : [];
    }

    /// <summary>
    /// Implicitly-allowed named connectors at the given airport. Never null — returns an empty list when
    /// the airport has no configured connectors. The pathfinder authorizes a connector only when the
    /// controller's cleared sequence places its two <c>between</c> taxiways adjacent.
    /// </summary>
    public IReadOnlyList<ImplicitConnectorEntry> GetImplicitConnectors(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _connectorsByAirport.TryGetValue(key, out List<ImplicitConnectorEntry>? list) ? list : [];
    }

    /// <summary>
    /// Taxiway pairs declared a crossing of a runway at the given airport. Never null — returns an empty list when the
    /// airport has none. The offset-crossing rule reads them (<see cref="Yaat.Sim.Data.Airport.Pathfinding.SearchContext.CrossingPairs"/>).
    /// </summary>
    public IReadOnlyList<CrossingPair> GetCrossingPairs(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _crossingPairsByAirport.TryGetValue(key, out List<CrossingPair>? list) ? list : [];
    }

    /// <summary>
    /// One-way taxiway constraints at the given airport. Never null — returns an empty list when the
    /// airport has none. Resolved against a concrete layout by
    /// <see cref="Yaat.Sim.Data.Airport.Pathfinding.OneWayResolver"/>.
    /// </summary>
    public IReadOnlyList<OneWayConstraint> GetOneWayConstraints(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _oneWayByAirport.TryGetValue(key, out List<OneWayConstraint>? list) ? list : [];
    }

    /// <summary>
    /// Blocked turns at the given airport — intersection corners no aircraft may turn through. Never null;
    /// returns an empty list when the airport has none. Resolved against a concrete layout by
    /// <see cref="Yaat.Sim.Data.Airport.Pathfinding.BlockedTurnResolver"/>.
    /// </summary>
    public IReadOnlyList<BlockedTurn> GetBlockedTurns(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _blockedTurnsByAirport.TryGetValue(key, out List<BlockedTurn>? list) ? list : [];
    }

    /// <summary>
    /// Arrival/Departure Windows published for the given airport — reference marks only, nothing in the
    /// simulation acts on them. Never null; returns an empty list when the airport has none. Resolved
    /// against a concrete layout by <see cref="Yaat.Sim.Data.Airport.AdwResolver"/>.
    /// </summary>
    public IReadOnlyList<AdwWindow> GetAdwWindows(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _adwByAirport.TryGetValue(key, out List<AdwWindow>? list) ? list : [];
    }

    /// <summary>
    /// Exit-capacity rules at the given airport — how many aircraft may stand between a landing runway's exit
    /// hold-short and the parallel runway's. Never null; returns an empty list when the airport has none. Resolved
    /// against a concrete layout by <see cref="Yaat.Sim.Data.Airport.ExitCapacityResolver"/>.
    /// </summary>
    public IReadOnlyList<ExitCapacityRule> GetExitCapacity(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return [];
        }

        string key = _airportKey(airportId);
        return _exitCapacityByAirport.TryGetValue(key, out List<ExitCapacityRule>? list) ? list : [];
    }

    /// <summary>
    /// Sidecar-authored default exit (turn-off) side for one landing runway end, or null when none is
    /// authored without an arrival class. Consulted by <see cref="Yaat.Sim.Data.Airport.AirportGroundLayout.InferPreferredExitSide"/>
    /// ahead of the GeoJSON-authored turnoff and the layout heuristics. The designator is
    /// zero-pad-normalized before lookup, so "9" and "09" resolve identically.
    /// </summary>
    public ExitSide? GetExitDirection(string airportId, string runwayDesignator)
    {
        if (string.IsNullOrWhiteSpace(airportId) || string.IsNullOrWhiteSpace(runwayDesignator))
        {
            return null;
        }

        string key = _airportKey(airportId);
        if (!_exitDirectionsByAirport.TryGetValue(key, out Dictionary<string, ExitSide>? byRunway))
        {
            return null;
        }

        return byRunway.TryGetValue(RunwayIdentifier.NormalizeDesignator(runwayDesignator), out ExitSide side) ? side : null;
    }
}

internal static partial class AirportSidecarCatalogLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{AirportId}: {EmptyFile} declares an empty asdexLandingTaxiways list while {ListedFile} lists taxiways for the same "
            + "airport; the list stands and the empty declaration is ignored"
    )]
    internal static partial void DeclaresAnEmptyAsdexLandingTaxiwaysListWhile(
        this ILogger logger,
        string airportId,
        string emptyFile,
        string listedFile
    );
}
