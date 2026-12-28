using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Scenarios;

public class ScenarioLoadResult
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? PrimaryAirportId { get; init; }
    public string? ArtccId { get; init; }
    public string? StudentPositionId { get; init; }
    public List<ScenarioAtc> AtcEntries { get; init; } = [];
    public List<LoadedAircraft> ImmediateAircraft { get; init; } = [];
    public List<LoadedAircraft> DelayedAircraft { get; init; } = [];
    public List<LoadedAircraft> DeferredAircraft { get; init; } = [];
    public List<InitializationTrigger> Triggers { get; init; } = [];
    public List<ScenarioGeneratorConfig> Generators { get; init; } = [];
    public List<VfrArrivalGeneratorConfig> VfrArrivalGenerators { get; init; } = [];
    public List<OverflightGeneratorConfig> OverflightGenerators { get; init; } = [];
    public bool HasParkingSpawns { get; init; }
    public bool HasArrivalGenerators { get; init; }

    /// <summary>
    /// The scenario keeps producing traffic after load — timed spawns or any generator — so aircraft that reach
    /// their parking spot must leave the field or it fills up. False for a static scenario whose initial aircraft are
    /// all there is (its parked arrivals are its later departures).
    /// </summary>
    public bool HasOngoingTrafficSource { get; init; }

    public string? AutoDeleteMode { get; init; }
    public string? MinimumRating { get; init; }
    public bool IsLiveSession { get; init; }
    public List<string> Warnings { get; init; } = [];

    /// <summary>
    /// Scenario-authored departure-strip pre-placement, keyed by callsign. Resolved from
    /// <see cref="Scenario.FlightStripConfigurations"/> (aircraft ULIDs joined to callsigns)
    /// so the spawn auto-print hook can drop each configured aircraft's strip straight into
    /// its bay instead of the printer queue. Empty when the scenario has no configuration.
    /// </summary>
    public Dictionary<string, ScenarioStripBayAssignment> InitialStripBayByCallsign { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every loaded aircraft — immediate, then delayed, then deferred — in a stable order. Beacon-code
    /// assignment walks this so a rewind draws the same codes in the same sequence as the original load.
    /// </summary>
    public IEnumerable<AircraftState> AllAircraftStates =>
        ImmediateAircraft.Concat(DelayedAircraft).Concat(DeferredAircraft).Select(loaded => loaded.State);
}

public class LoadedAircraft
{
    public required AircraftState State { get; init; }
    public int SpawnDelaySeconds { get; init; }
    public string? DeferralReason { get; init; }
    public List<PresetCommand> PresetCommands { get; init; } = [];
    public AutoTrackConditions? AutoTrackConditions { get; init; }
    public List<string> AutoTrackMessages { get; } = [];
}

public static class ScenarioLoader
{
    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioLoader");

    /// <summary>The deserializer options every reader of a scenario JSON shares, so they all accept the same input.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// Parses a scenario into loadable aircraft. <paramref name="magneticModelDateUtc"/> is the session's magnetic-model
    /// evaluation day (<see cref="Simulation.SimScenarioState.MagneticModelDateUtc"/>) used to convert scenario-authored
    /// magnetic headings to true.
    /// </summary>
    public static ScenarioLoadResult Load(string json, IAirportGroundData? groundData, Random rng, DateTime magneticModelDateUtc)
    {
        Scenario? scenario = JsonSerializer.Deserialize<Scenario>(json, JsonOptions);

        if (scenario is null)
        {
            return new ScenarioLoadResult { Warnings = ["Failed to deserialize scenario JSON"] };
        }

        var warnings = new List<string>();
        var immediate = new List<LoadedAircraft>();
        var delayed = new List<LoadedAircraft>();
        var deferred = new List<LoadedAircraft>();

        foreach (ScenarioAircraft ac in scenario.Aircraft)
        {
            LoadedAircraft? loaded = LoadAircraft(
                ac,
                warnings,
                groundData,
                scenario.PrimaryAirportId,
                scenario.PrimaryApproach,
                rng,
                magneticModelDateUtc
            );
            if (loaded is null)
            {
                continue;
            }

            if (loaded.DeferralReason is not null)
            {
                deferred.Add(loaded);
            }
            else if (loaded.SpawnDelaySeconds > 0)
            {
                delayed.Add(loaded);
            }
            else
            {
                immediate.Add(loaded);
            }
        }

        return new ScenarioLoadResult
        {
            Id = scenario.Id,
            Name = scenario.Name,
            PrimaryAirportId = scenario.PrimaryAirportId,
            ArtccId = string.IsNullOrWhiteSpace(scenario.ArtccId) ? scenario.ArtccId : scenario.ArtccId.Trim().ToUpperInvariant(),
            StudentPositionId = scenario.StudentPositionId,
            AtcEntries = scenario.Atc,
            ImmediateAircraft = immediate,
            DelayedAircraft = delayed,
            DeferredAircraft = deferred,
            Triggers = scenario.InitializationTriggers,
            Generators = scenario.AircraftGenerators,
            VfrArrivalGenerators = scenario.VfrArrivalGenerators,
            OverflightGenerators = scenario.OverflightGenerators,
            // The pacing slider's gate: any loaded aircraft that may make a paced initial call (a runway spawn's calls are not paced).
            HasParkingSpawns = immediate
                .Concat(delayed)
                .Concat(deferred)
                .Any(loaded =>
                    loaded.State.Ground.InitialCallup
                        is not (InitialCallupPlan.None or InitialCallupPlan.RunwaySayOnly or InitialCallupPlan.RunwayNoPreset)
                ),
            // Overflights are deliberately excluded: they are not an arrival source, so they neither surface
            // the solo arrival-rate slider nor get scaled by it.
            HasArrivalGenerators = (scenario.AircraftGenerators.Count > 0) || (scenario.VfrArrivalGenerators.Count > 0),
            HasOngoingTrafficSource =
                (delayed.Count > 0)
                || (scenario.AircraftGenerators.Count > 0)
                || (scenario.VfrArrivalGenerators.Count > 0)
                || (scenario.OverflightGenerators.Count > 0),
            AutoDeleteMode = scenario.AutoDeleteMode,
            MinimumRating = scenario.MinimumRating,
            IsLiveSession = scenario.LiveSession,
            Warnings = warnings,
            InitialStripBayByCallsign = ResolveStripBayAssignments(scenario),
        };
    }

    /// <summary>
    /// Joins <see cref="Scenario.FlightStripConfigurations"/> (which reference scenario aircraft
    /// by ULID) against the aircraft list to produce a callsign-keyed pre-placement map. The
    /// runtime <see cref="AircraftState"/> only carries the callsign back to a config entry — its
    /// <c>ScenarioId</c> is the scenario/room id, not the per-aircraft ULID — so the join must
    /// happen here at load time. Configs with no bay are skipped; later configs win on collision.
    /// </summary>
    private static Dictionary<string, ScenarioStripBayAssignment> ResolveStripBayAssignments(Scenario scenario)
    {
        var map = new Dictionary<string, ScenarioStripBayAssignment>(StringComparer.OrdinalIgnoreCase);
        if (scenario.FlightStripConfigurations.Count == 0)
        {
            return map;
        }

        var callsignById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ScenarioAircraft ac in scenario.Aircraft)
        {
            if (!string.IsNullOrEmpty(ac.Id) && !string.IsNullOrEmpty(ac.AircraftId))
            {
                callsignById[ac.Id] = ac.AircraftId;
            }
        }

        foreach (FlightStripConfiguration config in scenario.FlightStripConfigurations)
        {
            if (string.IsNullOrEmpty(config.BayId))
            {
                continue;
            }

            var assignment = new ScenarioStripBayAssignment(config.FacilityId ?? "", config.BayId, config.Rack);
            foreach (string aircraftId in config.AircraftIds)
            {
                if (callsignById.TryGetValue(aircraftId, out string? callsign))
                {
                    map[callsign] = assignment;
                }
            }
        }

        return map;
    }

    public static AircraftState CreateBaseState(ScenarioAircraft ac, string? primaryAirportId, string? primaryApproach)
    {
        // Top-level wins for the actual physical type. Filed FP type is opt-in: only set when
        // the scenario explicitly populates FlightPlan.aircraftType. The filed string is split by
        // the shared parser: the plan keeps the bare type, element a goes to NumberOfAircraft and
        // the special aircraft indicator, and the suffix to EquipmentSuffix. The suffix derives
        // from the filed string when present, else from the actual type so legacy scenarios
        // without a filed type still surface a sensible suffix on strips. A filed plan with no
        // suffix keeps it empty, as vNAS shows it. Cold calls (no scenario flightPlan block) get
        // a blank suffix — controllers file via DA / VP.
        bool hasFiledFp = ac.FlightPlan is not null;
        string actualType = ac.AircraftType;
        FiledAircraftType filed = FlightPlanNormalization.SplitTypeAndSuffix(ac.FlightPlan?.AircraftType ?? "");
        FiledAircraftType suffixSource = filed.Type.Length > 0 ? filed : FlightPlanNormalization.SplitTypeAndSuffix(actualType);
        string equipmentSuffix = hasFiledFp ? (suffixSource.Suffix ?? "") : "";

        // primaryApproach is only intended for the scenario's primary airport.
        // Aircraft destined elsewhere must not inherit it — even if the same approach ID
        // exists at their destination, it was chosen for the primary airport's routes.
        string? effectiveApproach = ac.ExpectedApproach;
        if (effectiveApproach is null && primaryApproach is not null)
        {
            string? dest = ac.FlightPlan?.Destination;
            bool destMatchesPrimary =
                primaryAirportId is null || string.IsNullOrEmpty(dest) || NavigationDatabase.AirportIdsMatch(dest, primaryAirportId);
            if (destMatchesPrimary)
            {
                effectiveApproach = primaryApproach;
            }
        }

        var state = new AircraftState
        {
            Callsign = ac.AircraftId,
            AircraftType = actualType,
            AirportId = ac.AirportId ?? primaryAirportId ?? "",
            Transponder = new AircraftTransponder { Mode = ac.TransponderMode },
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = InferFlightRules(ac.FlightPlan),
                AircraftType = filed.Type,
                Altitude = BuildFiledAltitude(ac.FlightPlan),
                CruiseSpeed = ac.FlightPlan?.CruiseSpeed ?? 0,
                Departure = ac.FlightPlan?.Departure ?? "",
                Destination = ac.FlightPlan?.Destination ?? "",
                Route = ac.FlightPlan?.Route ?? "",
                InterfacilityRemarks = ac.FlightPlan?.Remarks ?? "",
                EquipmentSuffix = equipmentSuffix,
                HasFlightPlan = hasFiledFp,
            },
            // Voice type is carried in the FP remarks (/v//r//t/, full voice implied when absent) — a VATSIM
            // convention. Derive it so a scenario that files a text-only pilot renders correctly on the FDB.
            // The scenario's remarks load as the interfacility remarks, the part every voice read takes.
            Voice = new AircraftVoice { Type = FlightPlanVoice.ParseVoiceType(ac.FlightPlan?.Remarks) },
            Approach = new AircraftApproachState { Expected = effectiveApproach },
            // The scenario sidecar's RPO note seeds the live note as one line; the sidecar keeps the original and NOTE overwrites it.
            Note = AircraftState.TruncateNote(AircraftState.FlattenNote(RpoSheet.RpoNoteOf(ac))),
        };
        state.FlightPlan.ApplyFiledAircraftData(filed);
        state.ClearToFiledDestination();
        state.ClearToFiledAltitude();
        return state;
    }

    public static string InferFlightRules(ScenarioFlightPlan? fp)
    {
        if (fp?.Rules is not null)
        {
            return fp.Rules;
        }

        if ((fp is null) || (fp.CruiseAltitude <= 0))
        {
            return "VFR";
        }

        return "IFR";
    }

    /// <summary>
    /// Builds the filed <see cref="PlannedAltitude"/> from a scenario flight plan's plain
    /// <c>CruiseAltitude</c> (feet) and inferred rules. Scenarios only file single altitudes;
    /// block/OTP/above forms arrive later via ATC amendment.
    /// </summary>
    public static PlannedAltitude BuildFiledAltitude(ScenarioFlightPlan? fp)
    {
        int feet = fp?.CruiseAltitude ?? 0;
        if (InferFlightRules(fp).Equals("VFR", StringComparison.OrdinalIgnoreCase))
        {
            return PlannedAltitude.Vfr(feet > 0 ? feet : null);
        }
        return feet > 0 ? PlannedAltitude.Ifr(feet) : PlannedAltitude.None;
    }

    /// <summary>
    /// Assigns spawn beacon codes to freshly loaded scenario aircraft. Aircraft with a filed flight plan
    /// draw a discrete code from <paramref name="beaconPool"/> — the same allocator filing a plan uses, so
    /// codes come from the facility's configured banks and never duplicate a live aircraft's. Cold-call
    /// aircraft (no flightplan field in the scenario JSON) get no AssignedCode and squawk 1200 (FAA VFR
    /// conspicuity code); controllers file via DA / VP later, which assigns the discrete code.
    ///
    /// Runs as a post-load pass rather than inline during <see cref="Load"/> because the pool's banks come
    /// from the ARTCC config, which can only be resolved after the scenario's ARTCC and student position
    /// are known — i.e. after the load has already parsed them.
    /// </summary>
    public static void AssignSpawnBeacons(BeaconCodePool beaconPool, IEnumerable<AircraftState> aircraft)
    {
        foreach (AircraftState state in aircraft)
        {
            if (state.FlightPlan.HasFlightPlan)
            {
                // 0 means every code is in use. Squawk 1200 rather than the illegal all-zeros code.
                uint code = beaconPool.AssignNextCode(state.FlightPlan.IsVfr);
                if (code == 0)
                {
                    Log.BeaconCodePoolExhaustedLoadingOn(state.Callsign);
                }

                state.Transponder.AssignedCode = code;
                state.Transponder.Code = code == 0 ? 1200u : code;
            }
            else
            {
                state.Transponder.Code = 1200;
            }
        }
    }

    /// <summary>
    /// Every airport whose ground layout <see cref="Load"/> can ask <see cref="IAirportGroundData"/> for while
    /// loading <paramref name="ac"/>, by its starting-condition type. <see cref="ScenarioResourceManifest"/> reads the
    /// same list, so a scenario's prefetched layouts cannot drift from the ones the loader reads. Entries may be null
    /// or empty.
    /// </summary>
    internal static IEnumerable<string?> LayoutAirportIds(ScenarioAircraft ac, string? primaryAirportId)
    {
        switch (ac.StartingConditions.Type)
        {
            case "Coordinates":
            case "FixOrFrd":
                yield return GroundSpawnAirportId(ac, primaryAirportId);
                yield return ArrivalAirportId(ac);
                break;

            case "OnRunway":
                yield return RunwaySpawnAirportId(ac);
                break;

            case "OnFinal":
                yield return ArrivalAirportId(ac);
                break;

            case "Parking":
                yield return ParkingAirportId(ac, primaryAirportId);
                break;
        }
    }

    /// <summary>
    /// The airports whose full ground map <paramref name="ac"/>'s spawn needs: the airport a <c>Parking</c> spawn is placed
    /// at, and the field under a <c>Coordinates</c> / <c>FixOrFrd</c> spawn that <see cref="Load"/> puts on the ground. An
    /// <c>OnRunway</c> or <c>OnFinal</c> spawn takes its runway from navdata, and an airborne spawn needs no map at spawn.
    /// <see cref="ScenarioResourceManifest"/> reads the same rule. Entries may be null or empty.
    /// </summary>
    internal static IEnumerable<string?> MapRequiredAirportIds(ScenarioAircraft ac, string? primaryAirportId)
    {
        switch (ac.StartingConditions.Type)
        {
            case "Parking":
                yield return ParkingAirportId(ac, primaryAirportId);
                break;

            case "Coordinates":
            case "FixOrFrd":
                if (IsCoordinateGroundSpawn(ac, primaryAirportId))
                {
                    yield return GroundSpawnAirportId(ac, primaryAirportId);
                }

                break;
        }
    }

    /// <summary>
    /// True when a <c>Coordinates</c> / <c>FixOrFrd</c> spawn lands on the ground: <see cref="IsGroundSpawn"/> against the
    /// field the spawn resolves to. <see cref="MapRequiredAirportIds"/> and <see cref="IsAirborneSpawn"/> both read it.
    /// </summary>
    private static bool IsCoordinateGroundSpawn(ScenarioAircraft ac, string? primaryAirportId)
    {
        StartingConditions cond = ac.StartingConditions;
        double fieldElevation = FieldElevation(GroundSpawnAirportId(ac, primaryAirportId));
        return IsGroundSpawn(cond.Altitude ?? fieldElevation, AuthoredSpeedSentinel(cond), fieldElevation);
    }

    /// <summary>
    /// True when <paramref name="ac"/> spawns airborne, by the gate <c>LoadAircraft</c> applies: a <c>Parking</c> or
    /// <c>OnRunway</c> start is on the ground, an <c>OnFinal</c> start is airborne, and a <c>Coordinates</c> or
    /// <c>FixOrFrd</c> start passes the loader's ground gate. A kind the loader does not place never becomes a strip.
    /// </summary>
    internal static bool IsAirborneSpawn(ScenarioAircraft ac, string? primaryAirportId)
    {
        return ac.StartingConditions.Type switch
        {
            "Parking" or "OnRunway" => false,
            "OnFinal" => true,
            "Coordinates" or "FixOrFrd" => !IsCoordinateGroundSpawn(ac, primaryAirportId),
            _ => false,
        };
    }

    /// <summary>
    /// True when <c>LoadAircraft</c> would place <paramref name="ac"/>: a <c>Coordinates</c> start carrying coordinates, a
    /// <c>FixOrFrd</c> start whose fix resolves, and a <c>Parking</c>, <c>OnRunway</c> or <c>OnFinal</c> start. Their
    /// placement failures (a missing stand, runway or field) are not mirrored, so a start that passes here can still be
    /// dropped; a start type the loader does not know never loads. The editor's strip labels read it so an aircraft the
    /// loader drops is never called an arrival and never given a spawn target.
    /// </summary>
    internal static bool WillLoad(ScenarioAircraft ac)
    {
        ArgumentNullException.ThrowIfNull(ac);
        StartingConditions cond = ac.StartingConditions;
        return cond.Type switch
        {
            "Coordinates" => cond.Coordinates is not null,
            "FixOrFrd" => (cond.Fix is not null) && (FrdResolver.ResolveLocation(cond.Fix, NavigationDatabase.Instance) is not null),
            "Parking" or "OnRunway" or "OnFinal" => true,
            _ => false,
        };
    }

    private static double FieldElevation(string? airportId) =>
        !string.IsNullOrEmpty(airportId) ? NavigationDatabase.Instance.GetAirportElevation(airportId) ?? 0 : 0;

    /// <summary>
    /// A <c>Coordinates</c> / <c>FixOrFrd</c> spawn's authored speed before any default: 0 when neither altitude nor speed is
    /// authored, -1 when only the altitude is, else the authored speed.
    /// </summary>
    private static double AuthoredSpeedSentinel(StartingConditions cond) => ((cond.Altitude is null) && (cond.Speed is null)) ? 0 : cond.Speed ?? -1;

    /// <summary>
    /// The ground gate of a <c>Coordinates</c> / <c>FixOrFrd</c> spawn: no positive authored speed and under 200 ft above
    /// the field. It runs against the unresolved speed sentinel, before the cruise-speed default.
    /// </summary>
    private static bool IsGroundSpawn(double altitude, double speedSentinel, double fieldElevation) =>
        (speedSentinel <= 0) && ((altitude - fieldElevation) < 200);

    /// <summary>
    /// The field under a <c>Coordinates</c> / <c>FixOrFrd</c> spawn: <c>airportId</c> first (the way the OnRunway/OnFinal
    /// paths and FieldElevationResolver resolve it), then the filed departure/destination, then the scenario's primary
    /// airport, which is what <see cref="CreateBaseState"/> assigns the aircraft anyway. A cold-call ground spawn usually
    /// has no flight plan, and an unresolved field (elevation 0) would fail the ground gate at any high-elevation airport
    /// and spawn it airborne.
    /// </summary>
    private static string? GroundSpawnAirportId(ScenarioAircraft ac, string? primaryAirportId) =>
        ac.AirportId ?? ac.FlightPlan?.Departure ?? ac.FlightPlan?.Destination ?? primaryAirportId;

    /// <summary>The airport an <c>OnRunway</c> or <c>OnFinal</c> spawn's runway is looked up at.</summary>
    private static string RunwaySpawnAirportId(ScenarioAircraft ac) => ac.AirportId ?? ac.FlightPlan?.Departure ?? "";

    /// <summary>The airport a <c>Parking</c> spawn is placed at.</summary>
    private static string ParkingAirportId(ScenarioAircraft ac, string? primaryAirportId) =>
        ac.AirportId ?? primaryAirportId ?? ac.FlightPlan?.Departure ?? "";

    /// <summary>The airport an airborne spawn lands at, whose layout it carries from spawn.</summary>
    private static string? ArrivalAirportId(ScenarioAircraft ac) => ac.FlightPlan?.Destination;

    private static LoadedAircraft? LoadAircraft(
        ScenarioAircraft ac,
        List<string> warnings,
        IAirportGroundData? groundData,
        string? primaryAirportId,
        string? primaryApproach,
        Random rng,
        DateTime magneticModelDateUtc
    )
    {
        StartingConditions cond = ac.StartingConditions;
        double lat,
            lon,
            alt,
            speed;

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string? groundAirportId = GroundSpawnAirportId(ac, primaryAirportId);
        double fieldElevation = FieldElevation(groundAirportId);

        switch (cond.Type)
        {
            case "Coordinates":
                if (cond.Coordinates is null)
                {
                    warnings.Add($"{ac.AircraftId}: Coordinates " + "type but no coordinates provided");
                    return null;
                }
                lat = cond.Coordinates.Lat;
                lon = cond.Coordinates.Lon;
                alt = cond.Altitude ?? fieldElevation;
                speed = AuthoredSpeedSentinel(cond);
                break;

            case "FixOrFrd":
                if (cond.Fix is null)
                {
                    warnings.Add($"{ac.AircraftId}: FixOrFrd type " + "but no fix provided");
                    return null;
                }
                LatLon? resolved = FrdResolver.ResolveLocation(cond.Fix, navDb);
                if (resolved is null)
                {
                    warnings.Add($"{ac.AircraftId}: Could not " + $"resolve fix '{cond.Fix}'");
                    return null;
                }
                lat = resolved.Value.Lat;
                lon = resolved.Value.Lon;
                alt = cond.Altitude ?? fieldElevation;
                speed = AuthoredSpeedSentinel(cond);
                break;

            case "OnRunway":
                return LoadOnRunway(ac, groundData, warnings, primaryAirportId, primaryApproach, rng);

            case "OnFinal":
                return LoadOnFinal(ac, groundData, warnings, primaryAirportId, primaryApproach, rng);

            case "Parking":
                return LoadAtParking(ac, groundData, primaryAirportId, warnings, primaryApproach, rng);

            default:
                warnings.Add($"{ac.AircraftId}: Unknown starting " + $"condition type '{cond.Type}'");
                return null;
        }

        AircraftCategory category = AircraftCategorization.Categorize(ac.AircraftType);

        // Ground detection runs against the *unresolved* speed sentinel, before the cruise-speed
        // default. `speed` is 0 (altitude and speed both omitted) or -1 (altitude authored at field
        // elevation, speed omitted) — both mean "no positive authored speed", i.e. a ground spawn.
        // Resolving DefaultSpeed first would turn the -1 sentinel into a positive cruise speed and
        // make the gate fail, spawning a departure that sits at field elevation airborne.
        bool onGround = IsGroundSpawn(alt, speed, fieldElevation);
        if (onGround)
        {
            speed = 0;
        }
        else if (speed < 0)
        {
            speed = AircraftPerformance.DefaultSpeed(ac.AircraftType, category, alt, null);
        }

        AircraftState state = CreateBaseState(ac, primaryAirportId, primaryApproach);
        state.Position = new LatLon(lat, lon);
        state.Altitude = alt;
        state.IndicatedAirspeed = speed;

        if (onGround)
        {
            state.IsOnGround = true;
            var phases = new PhaseList();
            phases.Add(new AtParkingPhase());
            state.Phases = phases;

            // Resolve the ground layout from the same airport used for field elevation (airportId,
            // then departure/destination), mirror the Parking path: exempt from Parked auto-delete.
            // The initial call-up plan waits for the snap below, which says whether it sits on a taxiway.
            // The aircraft's field is that airport too, so the layout it carries is its field's.
            if (!string.IsNullOrEmpty(groundAirportId))
            {
                state.AirportId = groundAirportId;
            }

            state.Ground.Layout = !string.IsNullOrEmpty(groundAirportId) ? groundData?.GetLayout(groundAirportId) : null;
            state.Ground.AutoDeleteExempt = true;
        }
        else
        {
            // An airborne spawn lands at its destination: carry that layout from spawn, as the OnFinal path does,
            // so the aircraft is not left without one once it is on the ground (issue #448).
            string? destId = ArrivalAirportId(ac);
            state.Ground.Layout = !string.IsNullOrEmpty(destId) ? groundData?.GetLayout(destId) : null;
        }

        string navigationPath = ResolveVersionChanges(cond.NavigationPath ?? "", state, warnings);
        ArrivalRouteResolver.PopulateNavigationRoute(state, navigationPath, warnings);

        // Derive heading: scenario-assigned heading (magnetic) or bearing to first nav route fix (already true)
        if (cond.Heading is not null)
        {
            // Scenario headings are in the magnetic (controller/pilot) reference frame
            double trueHeadingDeg = MagneticDeclination.MagneticToTrue(cond.Heading.Value, lat, lon, magneticModelDateUtc);
            state.TrueHeading = new TrueHeading(trueHeadingDeg);
            state.TrueTrack = state.TrueHeading;
        }
        else if (state.Targets.NavigationRoute.Count > 0)
        {
            // BearingTo returns a true bearing
            NavigationTarget first = state.Targets.NavigationRoute[0];
            double bearingDeg = GeoMath.BearingTo(new LatLon(lat, lon), first.Position);
            state.TrueHeading = new TrueHeading(bearingDeg);
            state.TrueTrack = state.TrueHeading;
        }
        else
        {
            state.TrueHeading = new TrueHeading(0.0);
            state.TrueTrack = state.TrueHeading;
        }

        if (ac.OnAltitudeProfile)
        {
            ArrivalRouteResolver.ApplyAltitudeProfile(state, navigationPath, warnings);
        }
        else
        {
            // A STAR clearance authorizes its published speeds but not its altitudes (7110.65 5-7-1.d NOTE).
            ArrivalRouteResolver.ApplyStarSpeedRestrictions(state, navigationPath, warnings);
        }

        // Snap "Coordinates" / "FixOrFrd" ground spawns onto the nearest taxi
        // edge and rotate the heading to match. Coord spawns are how
        // scenarios express "ready to taxi from this point" (parking spawns
        // use the "Parking" type and are already on a graph node); without
        // the snap, the aircraft ends up a few feet off every taxiway and
        // any TAXI preset has to cut diagonally across terrain to acquire
        // the first segment. After snap, the TAXI command plans from an
        // on-edge, aligned pose. Runs AFTER heading derivation so the
        // scenario's intended heading is used as the "which edge direction"
        // tiebreaker.
        if (onGround)
        {
            ArmCoordinateGroundSpawn(state, ac);
        }

        return new LoadedAircraft
        {
            State = state,
            SpawnDelaySeconds = ac.SpawnDelay,
            PresetCommands = ac.PresetCommands,
            AutoTrackConditions = ac.AutoTrackConditions,
        };
    }

    private static LoadedAircraft? LoadOnRunway(
        ScenarioAircraft ac,
        IAirportGroundData? groundData,
        List<string> warnings,
        string? primaryAirportId,
        string? primaryApproach,
        Random _
    )
    {
        string? runwayId = ac.StartingConditions.Runway;
        string airportId = RunwaySpawnAirportId(ac);

        if (string.IsNullOrEmpty(runwayId) || string.IsNullOrEmpty(airportId))
        {
            warnings.Add($"{ac.AircraftId}: OnRunway requires runway and airport ID");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, "OnRunway (missing runway/airport)");
        }

        RunwayInfo? rwy = NavigationDatabase.Instance.GetRunway(airportId, runwayId);
        if (rwy is null)
        {
            warnings.Add($"{ac.AircraftId}: Could not find runway {RunwayIdentifier.ToDisplayDesignator(runwayId)} at {airportId}");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, $"OnRunway ({airportId}/{runwayId} not found)");
        }

        AircraftCategory rwyCategory = AircraftCategorization.Categorize(ac.AircraftType);
        PhaseInitResult init = AircraftInitializer.InitializeOnRunway(rwy, rwyCategory);

        AircraftState state = CreateBaseState(ac, primaryAirportId, primaryApproach);
        state.Position = init.Position;
        state.TrueHeading = init.TrueHeading;
        state.TrueTrack = init.TrueHeading;
        state.Altitude = init.Altitude;
        state.IndicatedAirspeed = init.Speed;
        state.IsOnGround = init.IsOnGround;
        state.Phases = init.Phases;
        state.Procedure.DepartureRunway = rwy.Designator;
        state.Ground.Layout = groundData?.GetLayout(airportId);
        state.Ground.InitialCallup = InitialCallupClassifier
            .Classify(
                ac.AircraftId,
                ac.PresetCommands,
                new InitialCallupSpawn(IsRunwaySpawn: true, HasTaxiGraph: state.Ground.Layout is { HasTaxiGraph: true })
            )
            .Plan;

        return new LoadedAircraft
        {
            State = state,
            SpawnDelaySeconds = ac.SpawnDelay,
            PresetCommands = ac.PresetCommands,
            AutoTrackConditions = ac.AutoTrackConditions,
        };
    }

    private static LoadedAircraft? LoadOnFinal(
        ScenarioAircraft ac,
        IAirportGroundData? groundData,
        List<string> warnings,
        string? primaryAirportId,
        string? primaryApproach,
        Random _
    )
    {
        string? runwayId = ac.StartingConditions.Runway;
        string airportId = RunwaySpawnAirportId(ac);

        if (string.IsNullOrEmpty(runwayId) || string.IsNullOrEmpty(airportId))
        {
            warnings.Add($"{ac.AircraftId}: OnFinal requires runway and airport ID");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, "OnFinal (missing runway/airport)");
        }

        RunwayInfo? rwy = NavigationDatabase.Instance.GetRunway(airportId, runwayId);
        if (rwy is null)
        {
            warnings.Add($"{ac.AircraftId}: Could not find runway {RunwayIdentifier.ToDisplayDesignator(runwayId)} at {airportId}");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, $"OnFinal ({airportId}/{runwayId} not found)");
        }

        AircraftCategory category = AircraftCategorization.Categorize(ac.AircraftType);
        PhaseInitResult init = AircraftInitializer.InitializeOnFinal(
            rwy,
            category,
            ac.AircraftId,
            ac.StartingConditions.Altitude,
            ac.StartingConditions.Speed,
            ac.StartingConditions.DistanceFromRunway,
            ac.AircraftType
        );

        AircraftState state = CreateBaseState(ac, primaryAirportId, primaryApproach);
        state.Position = init.Position;
        state.TrueHeading = init.TrueHeading;
        state.TrueTrack = init.TrueHeading;
        state.Altitude = init.Altitude;
        state.IndicatedAirspeed = init.Speed;
        state.IsOnGround = init.IsOnGround;
        state.Phases = init.Phases;
        // The final-approach and landing phases are the landing a landing clearance installs, so it has that clearance's plan.
        TowerPlanWriter.Apply(state, new ClearedToLandCommand());

        // Arriving aircraft: use destination airport layout for runway exit after landing
        string? destId = ArrivalAirportId(ac);
        state.Ground.Layout = !string.IsNullOrEmpty(destId) ? groundData?.GetLayout(destId) : null;

        return new LoadedAircraft
        {
            State = state,
            SpawnDelaySeconds = ac.SpawnDelay,
            PresetCommands = ac.PresetCommands,
            AutoTrackConditions = ac.AutoTrackConditions,
        };
    }

    private static LoadedAircraft? LoadAtParking(
        ScenarioAircraft ac,
        IAirportGroundData? groundData,
        string? primaryAirportId,
        List<string> warnings,
        string? primaryApproach,
        Random _
    )
    {
        StartingConditions cond = ac.StartingConditions;
        string airportId = ParkingAirportId(ac, primaryAirportId);

        if (string.IsNullOrEmpty(airportId))
        {
            warnings.Add($"{ac.AircraftId}: Parking requires airport ID");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, "Parking (missing airport)");
        }

        if (groundData is null)
        {
            warnings.Add($"{ac.AircraftId}: Parking requires airport ground data");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, "Parking (no ground data)");
        }

        AirportGroundLayout? layout = groundData.GetLayout(airportId);
        if (layout is null)
        {
            warnings.Add($"{ac.AircraftId}: {AircraftGenerator.NoGroundMapRefusal(airportId)}");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, $"Parking ({airportId} has no ground data)");
        }

        string? parkingName = cond.Parking;
        if (string.IsNullOrEmpty(parkingName))
        {
            warnings.Add($"{ac.AircraftId}: Parking type but no parking name");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, "Parking (missing parking name)");
        }

        // Search parking first, then helipads and other spots
        GroundNode? node = layout.FindParkingByName(parkingName) ?? layout.FindSpotByName(parkingName);
        if (node is null)
        {
            warnings.Add($"{ac.AircraftId}: Parking '{parkingName}' not found at {airportId}");
            return BuildDeferredAircraft(ac, primaryAirportId, primaryApproach, $"Parking ({parkingName} not found)");
        }

        double elevation = NavigationDatabase.Instance.GetAirportElevation(airportId) ?? 0;
        PhaseInitResult init = AircraftInitializer.InitializeAtParking(node, elevation);

        AircraftState state = CreateBaseState(ac, primaryAirportId, primaryApproach);
        state.Position = init.Position;
        state.TrueHeading = init.TrueHeading;
        state.TrueTrack = init.TrueHeading;
        state.Altitude = init.Altitude;
        state.IndicatedAirspeed = init.Speed;
        state.IsOnGround = init.IsOnGround;
        state.Phases = init.Phases;
        state.Ground.AutoDeleteExempt = true;
        state.Ground.Layout = layout;
        // The stand the aircraft occupies, canonical-cased from the graph node — the same datum the
        // PUSH/TAXI/LAND writers store, so the Info column names the stand from the first broadcast.
        state.Ground.ParkingSpot = node.Name;
        InitialCallupDecision callup = InitialCallupClassifier.Classify(
            ac.AircraftId,
            ac.PresetCommands,
            new InitialCallupSpawn(IsRunwaySpawn: false, HasTaxiGraph: layout.HasTaxiGraph)
        );
        state.Ground.InitialCallup = callup.Plan;
        state.Ground.PresetTaxiStop = callup.TaxiStop;

        return new LoadedAircraft
        {
            State = state,
            SpawnDelaySeconds = ac.SpawnDelay,
            PresetCommands = ac.PresetCommands,
            AutoTrackConditions = ac.AutoTrackConditions,
        };
    }

    /// <summary>
    /// Snaps a <c>Coordinates</c> / <c>FixOrFrd</c> ground spawn onto its taxi graph and sets its initial call-up plan. The
    /// movement-area taxiway it sits on, judged from where it was before the snap (<see cref="GroundSpawnSnap.SpawnTaxiwayAt"/>),
    /// is recorded as <see cref="AircraftGroundOps.SpawnTaxiway"/>.
    /// </summary>
    private static void ArmCoordinateGroundSpawn(AircraftState state, ScenarioAircraft ac)
    {
        AirportGroundLayout? layout = state.Ground.Layout;
        LatLon preSnapPosition = state.Position;
        AirportGroundLayout.NearestTaxiEdge? nearest = layout is not null ? GroundSpawnSnap.Apply(state, layout) : null;
        state.Ground.SpawnTaxiway =
            (layout is not null) && (nearest is { } edge) ? GroundSpawnSnap.SpawnTaxiwayAt(layout, preSnapPosition, edge) : null;
        InitialCallupDecision callup = InitialCallupClassifier.Classify(
            ac.AircraftId,
            ac.PresetCommands,
            new InitialCallupSpawn(IsRunwaySpawn: false, HasTaxiGraph: layout is { HasTaxiGraph: true })
        );
        state.Ground.InitialCallup = callup.Plan;
        state.Ground.PresetTaxiStop = callup.TaxiStop;
    }

    private static LoadedAircraft BuildDeferredAircraft(ScenarioAircraft ac, string? primaryAirportId, string? primaryApproach, string reason)
    {
        return new LoadedAircraft
        {
            State = CreateBaseState(ac, primaryAirportId, primaryApproach),
            DeferralReason = reason,
            PresetCommands = ac.PresetCommands,
        };
    }

    /// <summary>
    /// Detects SID/STAR version upgrades in the navigation path, emits warnings,
    /// and substitutes stale transition fixes with the geographically closest valid one.
    /// Returns the (possibly modified) navigation path. Also updates state.FlightPlan.Route in place.
    /// </summary>
    private static string ResolveVersionChanges(string navigationPath, AircraftState state, List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(navigationPath))
        {
            return navigationPath;
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string[] tokens = navigationPath.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<string> routeTokens = [.. state.FlightPlan.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        bool modified = false;

        for (int i = 0; i < tokens.Length; i++)
        {
            string[] dotParts = tokens[i].Split('.');
            string rawName = dotParts[0];

            // Skip numeric tokens (altitude/speed constraints)
            if (double.TryParse(rawName, out _))
            {
                continue;
            }

            // --- SID upgrade ---
            string? resolvedSidId = navDb.ResolveSidId(rawName);
            if (resolvedSidId is not null && !resolvedSidId.Equals(rawName, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{state.Callsign}: SID {rawName} not found, using current version {resolvedSidId}");

                // Replace procedure name in tokens and route
                ReplaceProcedureToken(tokens, i, dotParts, resolvedSidId);
                ReplaceInRoute(routeTokens, rawName, resolvedSidId);
                modified = true;

                // Find the next non-numeric token — if it was a transition exit fix on the
                // old SID version, it may no longer exist on the new one.
                int nextIdx = FindNextNonNumericTokenIndex(tokens, i + 1);
                if (nextIdx >= 0)
                {
                    string[] nextFixDotParts = tokens[nextIdx].Split('.');
                    string nextFixName = nextFixDotParts[0];
                    if (!IsFixOnSid(nextFixName, resolvedSidId, state.FlightPlan.Departure, navDb))
                    {
                        IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? transitions = navDb.GetSidTransitions(resolvedSidId);
                        if (transitions is not null && transitions.Count > 0)
                        {
                            string? closest = FindClosestTransitionFix(nextFixName, transitions, navDb);

                            // Fallback: old fix not in navdb — use the fix after it as a
                            // geographic reference (the aircraft is heading toward that fix).
                            if (closest is null)
                            {
                                int beyondIdx = FindNextNonNumericTokenIndex(tokens, nextIdx + 1);
                                if (beyondIdx >= 0)
                                {
                                    (double Lat, double Lon)? beyondPos = ResolveTokenPosition(tokens[beyondIdx], navDb);
                                    if (beyondPos is not null)
                                    {
                                        closest = FindClosestTransitionFixToPosition(beyondPos.Value, transitions, navDb);
                                    }
                                }
                            }

                            if (closest is not null)
                            {
                                warnings.Add($"{state.Callsign}: SID fix {nextFixName} not on {resolvedSidId}, using closest transition: {closest}");
                                string newToken = nextFixDotParts.Length > 1 ? closest + "." + nextFixDotParts[1] : closest;
                                ReplaceInRoute(routeTokens, nextFixName, closest);
                                tokens[nextIdx] = newToken;
                                modified = true;
                            }
                            else
                            {
                                warnings.Add($"{state.Callsign}: SID fix {nextFixName} not on {resolvedSidId} and no suitable replacement found");
                            }
                        }
                    }
                }

                continue;
            }

            // --- STAR upgrade ---
            string? resolvedStarId = navDb.ResolveStarId(rawName);
            if (resolvedStarId is not null && !resolvedStarId.Equals(rawName, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{state.Callsign}: STAR {rawName} not found, using current version {resolvedStarId}");

                // Replace procedure name in tokens and route
                ReplaceProcedureToken(tokens, i, dotParts, resolvedStarId);
                ReplaceInRoute(routeTokens, rawName, resolvedStarId);
                modified = true;

                // Find the preceding non-numeric token — if it was a transition entry fix
                // on the old STAR version, it may no longer exist on the new one.
                int prevIdx = FindPrecedingNonNumericTokenIndex(tokens, i - 1);
                if (prevIdx >= 0)
                {
                    string[] prevFixDotParts = tokens[prevIdx].Split('.');
                    string prevFixName = prevFixDotParts[0];
                    if (!IsFixOnStar(prevFixName, resolvedStarId, state.FlightPlan.Destination, navDb))
                    {
                        IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? transitions = navDb.GetStarTransitions(resolvedStarId);
                        if (transitions is not null && transitions.Count > 0)
                        {
                            string? closest = FindClosestTransitionFix(prevFixName, transitions, navDb);

                            // Fallback: old fix not in navdb — use the fix before it as a
                            // geographic reference (the aircraft is coming from that fix).
                            if (closest is null)
                            {
                                int beforeIdx = FindPrecedingNonNumericTokenIndex(tokens, prevIdx - 1);
                                if (beforeIdx >= 0)
                                {
                                    (double Lat, double Lon)? beforePos = ResolveTokenPosition(tokens[beforeIdx], navDb);
                                    if (beforePos is not null)
                                    {
                                        closest = FindClosestTransitionFixToPosition(beforePos.Value, transitions, navDb);
                                    }
                                }
                            }

                            if (closest is not null)
                            {
                                warnings.Add(
                                    $"{state.Callsign}: STAR fix {prevFixName} not on {resolvedStarId}, using closest transition: {closest}"
                                );
                                string newToken = prevFixDotParts.Length > 1 ? closest + "." + prevFixDotParts[1] : closest;
                                ReplaceInRoute(routeTokens, prevFixName, closest);
                                tokens[prevIdx] = newToken;
                                modified = true;
                            }
                            else
                            {
                                warnings.Add($"{state.Callsign}: STAR fix {prevFixName} not on {resolvedStarId} and no suitable replacement found");
                            }
                        }
                    }
                }
            }
        }

        if (modified)
        {
            state.FlightPlan.Route = string.Join(" ", routeTokens);
            return string.Join(" ", tokens);
        }

        return navigationPath;
    }

    private static void ReplaceProcedureToken(string[] tokens, int index, string[] dotParts, string resolvedId) =>
        tokens[index] = dotParts.Length > 1 ? resolvedId + "." + dotParts[1] : resolvedId;

    private static void ReplaceInRoute(List<string> routeTokens, string oldName, string newName)
    {
        for (int i = 0; i < routeTokens.Count; i++)
        {
            if (routeTokens[i].Split('.')[0].Equals(oldName, StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = routeTokens[i].Split('.');
                routeTokens[i] = parts.Length > 1 ? newName + "." + parts[1] : newName;
                return;
            }
        }
    }

    /// <summary>
    /// Returns true if the fix appears anywhere on the SID: NavData body, NavData enroute
    /// transitions (names + fix lists), or CIFP runway transition legs. If true, RouteExpander
    /// will handle it correctly and no substitution is needed.
    /// </summary>
    internal static bool IsFixOnSid(string fixName, string sidId, string airportCode, NavigationDatabase navDb)
    {
        IReadOnlyList<string>? body = navDb.GetSidBody(sidId);
        if (body is not null && body.Any(f => f.Equals(fixName, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? transitions = navDb.GetSidTransitions(sidId);
        if (
            transitions is not null
            && transitions.Any(t =>
                t.Name.Equals(fixName, StringComparison.OrdinalIgnoreCase) || t.Fixes.Any(f => f.Equals(fixName, StringComparison.OrdinalIgnoreCase))
            )
        )
        {
            return true;
        }

        // Check CIFP runway transitions (not in NavData)
        if (!string.IsNullOrEmpty(airportCode))
        {
            CifpSidProcedure? cifpSid = navDb.GetSid(airportCode, sidId);
            if (cifpSid is not null && HasFixInRunwayTransitions(fixName, cifpSid.RunwayTransitions))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true if the fix appears anywhere on the STAR: NavData body, NavData enroute
    /// transitions (names + fix lists), or CIFP runway transition legs. If true, RouteExpander
    /// will handle it correctly and no substitution is needed.
    /// </summary>
    internal static bool IsFixOnStar(string fixName, string starId, string airportCode, NavigationDatabase navDb)
    {
        IReadOnlyList<string>? body = navDb.GetStarBody(starId);
        if (body is not null && body.Any(f => f.Equals(fixName, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? transitions = navDb.GetStarTransitions(starId);
        if (
            transitions is not null
            && transitions.Any(t =>
                t.Name.Equals(fixName, StringComparison.OrdinalIgnoreCase) || t.Fixes.Any(f => f.Equals(fixName, StringComparison.OrdinalIgnoreCase))
            )
        )
        {
            return true;
        }

        // Check CIFP runway transitions (not in NavData)
        if (!string.IsNullOrEmpty(airportCode))
        {
            CifpStarProcedure? cifpStar = navDb.GetStar(airportCode, starId);
            if (cifpStar is not null && HasFixInRunwayTransitions(fixName, cifpStar.RunwayTransitions))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasFixInRunwayTransitions(string fixName, IReadOnlyDictionary<string, CifpTransition> runwayTransitions)
    {
        foreach ((string _, CifpTransition? transition) in runwayTransitions)
        {
            if (transition.Legs.Any(leg => leg.FixIdentifier.Equals(fixName, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    internal static string? FindClosestTransitionFix(
        string oldFixName,
        IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)> transitions,
        NavigationDatabase navDb
    )
    {
        (double Lat, double Lon)? oldPos = navDb.GetFixPosition(oldFixName);
        if (oldPos is null)
        {
            return null;
        }

        return FindClosestTransitionFixToPosition(oldPos.Value, transitions, navDb);
    }

    internal static string? FindClosestTransitionFixToPosition(
        (double Lat, double Lon) referencePosition,
        IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)> transitions,
        NavigationDatabase navDb
    )
    {
        string? closest = null;
        double minDist = double.MaxValue;

        foreach ((string Name, IReadOnlyList<string> Fixes) trans in transitions)
        {
            (double Lat, double Lon)? pos = navDb.GetFixPosition(trans.Name);
            if (pos is null)
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(referencePosition.Lat, referencePosition.Lon, pos.Value.Lat, pos.Value.Lon);
            if (dist < minDist)
            {
                minDist = dist;
                closest = trans.Name;
            }
        }

        return closest;
    }

    /// <summary>
    /// Resolves a navigation path token to a lat/lon position, trying in order:
    /// named fix, FRD (fix-radial-distance), lat/lon coordinate (e.g., "3904N/10916W").
    /// </summary>
    internal static (double Lat, double Lon)? ResolveTokenPosition(string token, NavigationDatabase navDb)
    {
        string rawName = token.Split('.')[0];

        // 1. Named fix
        (double Lat, double Lon)? fixPos = navDb.GetFixPosition(rawName);
        if (fixPos is not null)
        {
            return fixPos;
        }

        // 2. FRD (e.g., "LNK136052")
        LatLon? frd = FrdResolver.Resolve(rawName, navDb);
        if (frd is not null)
        {
            return (frd.Value.Lat, frd.Value.Lon);
        }

        // 3. Lat/lon coordinate (e.g., "3904N/10916W")
        (double Lat, double Lon)? coord = ParseNavPathCoordinate(rawName);
        if (coord is not null)
        {
            return coord;
        }

        return null;
    }

    /// <summary>
    /// Parses a nav path coordinate in the format "DDMMN/DDDMMW" (e.g., "3904N/10916W").
    /// Returns null if the token doesn't match this format.
    /// </summary>
    internal static (double Lat, double Lon)? ParseNavPathCoordinate(string token)
    {
        int slashIdx = token.IndexOf('/');
        if (slashIdx < 3)
        {
            return null;
        }

        string latPart = token[..slashIdx];
        string lonPart = token[(slashIdx + 1)..];

        if (latPart.Length < 3 || lonPart.Length < 4)
        {
            return null;
        }

        char latDir = latPart[^1];
        char lonDir = lonPart[^1];

        if ((latDir != 'N' && latDir != 'S') || (lonDir != 'E' && lonDir != 'W'))
        {
            return null;
        }

        if (!int.TryParse(latPart[..^1], out int latRaw) || !int.TryParse(lonPart[..^1], out int lonRaw))
        {
            return null;
        }

        double latDeg = (latRaw / 100) + ((latRaw % 100) / 60.0);
        double lonDeg = (lonRaw / 100) + ((lonRaw % 100) / 60.0);

        if (latDir == 'S')
        {
            latDeg = -latDeg;
        }

        if (lonDir == 'W')
        {
            lonDeg = -lonDeg;
        }

        return (latDeg, lonDeg);
    }

    private static int FindNextNonNumericTokenIndex(string[] tokens, int startIndex)
    {
        for (int j = startIndex; j < tokens.Length; j++)
        {
            if (!double.TryParse(tokens[j].Split('.')[0], out _))
            {
                return j;
            }
        }

        return -1;
    }

    private static int FindPrecedingNonNumericTokenIndex(string[] tokens, int startIndex)
    {
        for (int j = startIndex; j >= 0; j--)
        {
            if (!double.TryParse(tokens[j].Split('.')[0], out _))
            {
                return j;
            }
        }

        return -1;
    }
}

internal static partial class ScenarioLoaderLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Beacon code pool exhausted; loading {Callsign} on 1200 without a discrete code")]
    internal static partial void BeaconCodePoolExhaustedLoadingOn(this ILogger logger, string callsign);
}
