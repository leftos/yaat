using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Scenarios;

public static class AircraftGenerator
{
    private static readonly ILogger Log = SimLog.CreateLogger("AircraftGenerator");

    /// <summary>
    /// Curated pool of common-today ICAO type codes per (weight, engine) bucket. Every
    /// entry must resolve through both <see cref="AircraftProfileDatabase"/> and
    /// <see cref="AircraftCategorization"/>; <see cref="AssertEveryTypeResolves"/>
    /// enforces this at startup.
    ///
    /// The weight tiers track RECAT CWT category: <c>Small</c> = CWT I (lower small),
    /// <c>SmallPlus</c> = CWT H (upper small — business jets), <c>Large</c> = mainline
    /// narrow-bodies (CWT F) plus regional jets (CWT G), <c>Heavy</c> = widebodies. The lone
    /// carve-out is the SmallPlus turboprop pool, which keeps the CWT G commuter turboprops
    /// (AT72/DH8C/SF34) because their far lower landing energy and superior low-speed
    /// deceleration (light weight, propeller/beta drag) keep them short-field appropriate —
    /// even SF34, whose approach speed alone matches the regional jets.
    /// </summary>
    private static readonly Dictionary<(WeightClass, EngineKind), string[]> TypeTable = new()
    {
        [(WeightClass.Small, EngineKind.Piston)] = ["C172", "C182", "P28A", "SR22", "BE36", "C150", "C152"],
        [(WeightClass.Small, EngineKind.Turboprop)] = ["C208", "PC12", "BE20", "P180"],
        [(WeightClass.Small, EngineKind.Jet)] = ["C25A", "C525", "C500", "C501", "C550"],
        [(WeightClass.SmallPlus, EngineKind.Turboprop)] = ["AT72", "DH8C", "SF34", "B190", "B350"],
        [(WeightClass.SmallPlus, EngineKind.Jet)] = ["C560", "C56X", "C680", "LJ60", "LJ45"],
        [(WeightClass.Large, EngineKind.Piston)] = ["AC68", "BE60", "BE58", "C421"],
        [(WeightClass.Large, EngineKind.Jet)] = ["B737", "B738", "B739", "A319", "A320", "A321", "CRJ7", "CRJ9", "E170", "E75L", "E145", "E135"],
        [(WeightClass.Heavy, EngineKind.Jet)] = ["A332", "A333", "B763", "B764", "B772", "B788", "B744"],
        // Helicopters are a single light-civil pool: the ADD weight token is cosmetic for rotorcraft
        // (any weight resolves here via EnumerateBucketFallbackChain). Heavier heli types (H60, S76…)
        // remain reachable as explicit type overrides. These three are the only helicopters with a
        // per-type profile in AircraftProfiles.json, which AssertEveryTypeResolves requires.
        [(WeightClass.Small, EngineKind.Helicopter)] = ["R22", "R44", "B06"],
    };

    private static readonly string[] Airlines = ["UAL", "AAL", "DAL", "SWA", "JBU", "ASA", "NKS", "SKW", "ENY", "RPA"];

    public static string[]? GetTypesForCombo(WeightClass weight, EngineKind engine) => TypeTable.GetValueOrDefault((weight, engine));

    public static IReadOnlyList<string> GetAirlines() => Airlines;

    /// <summary>The category every type the generator draws for an engine kind must categorize as.</summary>
    public static AircraftCategory CategoryFor(EngineKind engine) =>
        engine switch
        {
            EngineKind.Piston => AircraftCategory.Piston,
            EngineKind.Turboprop => AircraftCategory.Turboprop,
            EngineKind.Jet => AircraftCategory.Jet,
            EngineKind.Helicopter => AircraftCategory.Helicopter,
            _ => AircraftCategory.Jet,
        };

    /// <summary>
    /// Verify that every type listed in <see cref="TypeTable"/> resolves through both
    /// <see cref="AircraftProfileDatabase"/> and <see cref="AircraftCategorization"/>,
    /// and that every airline in <see cref="Airlines"/> has fleet data in
    /// <see cref="AirlineFleets"/>. Call once at startup AFTER the data DBs have been
    /// initialized — fails loudly rather than silently degrading to category-default
    /// performance or pairing aircraft with airlines that don't operate them.
    /// </summary>
    public static void AssertEveryTypeResolves()
    {
        var problems = new List<string>();
        foreach (((WeightClass weight, EngineKind engine), string[]? types) in TypeTable)
        {
            foreach (string type in types)
            {
                if (AircraftProfileDatabase.Get(type) is null)
                {
                    problems.Add($"{weight}+{engine}: type '{type}' has no AircraftProfileDatabase entry (and no sibling fallback)");
                }
                AircraftCategory cat = AircraftCategorization.Categorize(type);
                AircraftCategory expectedCat = CategoryFor(engine);
                if (cat != expectedCat)
                {
                    problems.Add($"{weight}+{engine}: type '{type}' categorized as {cat}, expected {expectedCat}");
                }

                // Jet pools feed wake-separation spacing, so every jet type must resolve to a CWT
                // category — otherwise it silently degrades to the coarse weight-class default. This
                // catches non-resolvable designators (e.g. "E175" instead of the real "E75L") that the
                // profile and category checks above miss.
                if (engine == EngineKind.Jet && WakeTurbulenceData.GetCwt(type) is null)
                {
                    problems.Add($"{weight}+{engine}: jet type '{type}' has no CWT category — wake separation would fall back to the coarse default");
                }
            }
        }

        // Every curated airline must be in AirlineFleets. Without fleet data we have no
        // way to constrain type pairing, so the airline would silently land on the
        // bucket pool and we'd be back to "SWA flying an A320".
        if (AirlineFleets.AirlineCount > 0)
        {
            foreach (string airline in Airlines)
            {
                if (!AirlineFleets.TryGetAirline(airline, out _))
                {
                    problems.Add(
                        $"airline '{airline}' is in AircraftGenerator.Airlines but absent from AirlineFleets — type pairing cannot be constrained"
                    );
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException("AircraftGenerator data validation failed:\n  - " + string.Join("\n  - ", problems));
        }
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.AircraftGeneratorTypeTableValidatedTypesAcross(TypeTable.Sum(kv => kv.Value.Length), TypeTable.Count, Airlines.Length);
        }
    }

    /// <summary>
    /// Builds the FP record for an ADD-spawned aircraft. VFR ADD = cold call: blank fields,
    /// HasFlightPlan=false. The controller files via DA / VP later. IFR ADD = filed plan with
    /// the auto-generated type so STARS/strips have a non-blank readout.
    /// </summary>
    /// <summary>
    /// Flight plan for a bearing spawn. A VFR generator that names a destination files a VFR plan — modelling
    /// a VFR aircraft already receiving radar service, which is what earns it a discrete code. Everything else
    /// falls through to the ADD-command behavior.
    /// </summary>
    private static AircraftFlightPlan BuildBearingFlightPlan(SpawnRequest request, string flightRules, string aircraftType)
    {
        if (request.VfrFiledDestination is not { } vfrDestination)
        {
            return BuildAddFlightPlan(flightRules, aircraftType, departure: "", destination: "", route: "");
        }

        return new AircraftFlightPlan
        {
            HasFlightPlan = true,
            FlightRules = "VFR",
            AircraftType = aircraftType,
            Destination = vfrDestination,
        };
    }

    private static AircraftFlightPlan BuildAddFlightPlan(string flightRules, string aircraftType, string departure, string destination, string route)
    {
        if (flightRules.Equals("VFR", StringComparison.OrdinalIgnoreCase))
        {
            return new AircraftFlightPlan
            {
                HasFlightPlan = false,
                FlightRules = "VFR",
                AircraftType = "",
                EquipmentSuffix = "",
            };
        }
        return new AircraftFlightPlan
        {
            HasFlightPlan = true,
            FlightRules = flightRules,
            AircraftType = aircraftType,
            Departure = departure,
            Destination = destination,
            Route = route,
        };
    }

    public static (AircraftState? State, string? Error) Generate(
        SpawnRequest request,
        string? primaryAirportId,
        IReadOnlyCollection<AircraftState> existingAircraft,
        AirportGroundLayout? groundLayout,
        Random rng,
        BeaconCodePool beaconPool
    )
    {
        (AircraftState? State, string? Error) result = GenerateCore(request, primaryAirportId, existingAircraft, groundLayout, rng, beaconPool);
        if (result.State is null)
        {
            Log.ArrivalGenSpawnFAILEDRwy(request.Weight, request.Engine, request.PositionType, request.RunwayId ?? "-", result.Error ?? "(unknown)");
        }
        else
        {
            AircraftState s = result.State;
            AircraftCategory cat = AircraftCategorization.Categorize(s.AircraftType);
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.ArrivalGenSpawnedTypeCatReqOn(
                    s.Callsign,
                    s.AircraftType,
                    cat,
                    request.Weight,
                    request.Engine,
                    request.PositionType,
                    request.RunwayId ?? "-",
                    s.Altitude,
                    s.IndicatedAirspeed
                );
            }
        }
        return result;
    }

    private static (AircraftState? State, string? Error) GenerateCore(
        SpawnRequest request,
        string? primaryAirportId,
        IReadOnlyCollection<AircraftState> existingAircraft,
        AirportGroundLayout? groundLayout,
        Random rng,
        BeaconCodePool beaconPool
    )
    {
        Random r = rng;

        // For IFR aircraft the airline is resolved before the type so an untyped spawn can be constrained
        // to the airline's actual fleet (e.g. SWA never gets paired with an A320). A spawn with an explicit
        // type picks its airline from that type's operators instead. VFR uses N-numbers and has no airline.
        string? airline = null;
        if (request.Rules == FlightRulesKind.Ifr)
        {
            airline = ResolveAirline(request, primaryAirportId, r);
        }

        string? aircraftType = ResolveType(request, airline, r);
        if (aircraftType is null)
        {
            return (null, $"No aircraft types defined for {request.Weight}+{request.Engine}");
        }

        string callsign = GenerateCallsign(request, airline, existingAircraft, r);
        AircraftCategory category = AircraftCategorization.Categorize(aircraftType);
        // Airborne and on-runway spawns squawk Mode C (real-world airborne traffic, including
        // VFR/1200, is altitude-reporting; runway spawns are about to take off with the
        // transponder already on). Parking spawns sit on Standby until the pilot powers up
        // the transponder for taxi.
        string transponderMode = request.PositionType == SpawnPositionType.Parking ? "Standby" : "C";
        string flightRules = request.Rules == FlightRulesKind.Ifr ? "IFR" : "VFR";

        // VFR ADD spawns are cold calls: no AssignedCode, squawking 1200 (FAA
        // VFR conspicuity code). Controller files later via DA / VP, which
        // assigns a discrete beacon. IFR ADD spawns get a discrete code at
        // spawn so they're trackable immediately — drawn from the facility's
        // beacon-code banks, the same allocator that filing a flight plan uses.
        // A VFR spawn that files a plan (VfrFiledDestination) draws from the VFR bank instead.
        bool isVfr = request.Rules == FlightRulesKind.Vfr;
        bool isColdCall = isVfr && request.VfrFiledDestination is null;

        uint assignedCode;
        uint activeCode;
        if (isColdCall)
        {
            assignedCode = 0;
            activeCode = 1200;
        }
        else
        {
            // 0 means every code is in use. Squawk 1200 rather than the illegal all-zeros code.
            uint code = beaconPool.AssignNextCode(isVfr);
            if (code == 0)
            {
                Log.BeaconCodePoolExhaustedSpawningOn(callsign);
            }

            assignedCode = code;
            activeCode = code == 0 ? 1200u : code;
        }

        return request.PositionType switch
        {
            SpawnPositionType.Bearing => GenerateBearing(
                request,
                primaryAirportId,
                callsign,
                aircraftType,
                category,
                assignedCode,
                activeCode,
                transponderMode,
                flightRules
            ),
            SpawnPositionType.Runway => GenerateOnRunway(
                request,
                primaryAirportId,
                callsign,
                aircraftType,
                assignedCode,
                activeCode,
                transponderMode,
                flightRules
            ),
            SpawnPositionType.OnFinal => GenerateOnFinal(
                request,
                primaryAirportId,
                callsign,
                aircraftType,
                category,
                assignedCode,
                activeCode,
                transponderMode,
                flightRules
            ),
            SpawnPositionType.AtFix => GenerateAtFix(
                request,
                primaryAirportId,
                callsign,
                aircraftType,
                category,
                assignedCode,
                activeCode,
                transponderMode,
                flightRules
            ),
            SpawnPositionType.Parking => GenerateAtParking(
                request,
                primaryAirportId,
                groundLayout,
                callsign,
                aircraftType,
                assignedCode,
                activeCode,
                transponderMode,
                flightRules
            ),
            SpawnPositionType.OnStar => GenerateOnStar(
                request,
                primaryAirportId,
                callsign,
                aircraftType,
                category,
                assignedCode,
                activeCode,
                transponderMode,
                flightRules
            ),
            _ => (null, $"Unknown position type: {request.PositionType}"),
        };
    }

    private static (AircraftState? State, string? Error) GenerateBearing(
        SpawnRequest request,
        string? primaryAirportId,
        string callsign,
        string aircraftType,
        AircraftCategory category,
        uint assignedCode,
        uint activeCode,
        string transponderMode,
        string flightRules
    )
    {
        if (string.IsNullOrEmpty(primaryAirportId))
        {
            return (null, "Bearing position requires a primary airport in the scenario");
        }

        (double Lat, double Lon)? airportPos = NavigationDatabase.Instance.GetAirportPosition(primaryAirportId);
        if (airportPos is null)
        {
            return (null, $"Could not find primary airport '{primaryAirportId}' in navdata");
        }

        (double lat, double lon) = ComputePosition(airportPos.Value.Lat, airportPos.Value.Lon, request.Bearing, request.DistanceNm);

        // Heading toward the airport
        TrueHeading trueHeading = new(ComputeBearing(lat, lon, airportPos.Value.Lat, airportPos.Value.Lon));
        double speed = AircraftPerformance.DefaultSpeed(aircraftType, category, request.Altitude, null);

        var state = new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            AirportId = primaryAirportId ?? "",
            Position = new LatLon(lat, lon),
            TrueHeading = trueHeading,
            TrueTrack = trueHeading,
            Altitude = request.Altitude,
            IndicatedAirspeed = speed,
            Transponder = new AircraftTransponder
            {
                Mode = transponderMode,
                AssignedCode = assignedCode,
                Code = activeCode,
            },
            FlightPlan = BuildBearingFlightPlan(request, flightRules, aircraftType),
        };
        state.ClearToFiledDestination();
        state.ClearToFiledAltitude();

        return (state, null);
    }

    private static (AircraftState? State, string? Error) GenerateAtFix(
        SpawnRequest request,
        string? primaryAirportId,
        string callsign,
        string aircraftType,
        AircraftCategory category,
        uint assignedCode,
        uint activeCode,
        string transponderMode,
        string flightRules
    )
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        LatLon? resolved = FrdResolver.ResolveLocation(request.FixId, navDb);
        if (resolved is null)
        {
            return (null, $"Could not resolve fix or FRD '{request.FixId}'");
        }

        // If primary airport is known, head toward it; otherwise head north
        TrueHeading trueHeading = new(0);
        if (!string.IsNullOrEmpty(primaryAirportId))
        {
            (double Lat, double Lon)? airportPos = navDb.GetAirportPosition(primaryAirportId);
            if (airportPos is not null)
            {
                trueHeading = new TrueHeading(ComputeBearing(resolved.Value.Lat, resolved.Value.Lon, airportPos.Value.Lat, airportPos.Value.Lon));
            }
        }

        double speed = AircraftPerformance.DefaultSpeed(aircraftType, category, request.Altitude, null);

        var state = new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            AirportId = primaryAirportId ?? "",
            Position = resolved.Value,
            TrueHeading = trueHeading,
            TrueTrack = trueHeading,
            Altitude = request.Altitude,
            IndicatedAirspeed = speed,
            Transponder = new AircraftTransponder
            {
                Mode = transponderMode,
                AssignedCode = assignedCode,
                Code = activeCode,
            },
            FlightPlan = BuildAddFlightPlan(flightRules, aircraftType, departure: "", destination: "", route: ""),
        };
        state.ClearToFiledDestination();
        state.ClearToFiledAltitude();

        return (state, null);
    }

    private static (AircraftState? State, string? Error) GenerateOnStar(
        SpawnRequest request,
        string? primaryAirportId,
        string callsign,
        string aircraftType,
        AircraftCategory category,
        uint assignedCode,
        uint activeCode,
        string transponderMode,
        string flightRules
    )
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;

        string? airport = !string.IsNullOrEmpty(request.DestinationAirportId) ? request.DestinationAirportId : primaryAirportId;
        if (string.IsNullOrEmpty(airport))
        {
            return (null, "Arrival spawn needs a destination airport (none specified and no primary scenario airport)");
        }

        string starId = navDb.ResolveCommandStarId(airport, request.StarId);
        CifpStarProcedure? star = navDb.GetStar(airport, starId);
        if (star is null)
        {
            return (null, $"STAR '{request.StarId}' not found for {airport}");
        }

        LatLon? entryPos = FrdResolver.Resolve(request.StarEntryFix, navDb);
        if (entryPos is null)
        {
            return (null, $"Could not resolve arrival entry waypoint '{request.StarEntryFix}'");
        }

        // Synthetic navigation path in the "<entry> <STAR>[.<runway>]" form ArrivalRouteResolver expects
        // (the dotted runway drives runway-transition resolution). The filed Route, by contrast, carries
        // the BARE versioned STAR token so a later DVIA's TryActivateFiledStar (which calls ResolveStarId
        // per space-separated token, without splitting on '.') can recognize it.
        string navPath = request.StarRunway is not null
            ? $"{request.StarEntryFix} {starId}.{request.StarRunway}"
            : $"{request.StarEntryFix} {starId}";
        string filedRoute = $"{request.StarEntryFix} {starId}";

        var state = new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            AirportId = airport,
            Position = entryPos.Value,
            TrueHeading = new TrueHeading(0),
            TrueTrack = new TrueHeading(0),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = false,
            Transponder = new AircraftTransponder
            {
                Mode = transponderMode,
                AssignedCode = assignedCode,
                Code = activeCode,
            },
            FlightPlan = BuildAddFlightPlan(flightRules, aircraftType, departure: "", destination: airport, route: filedRoute),
        };
        state.ClearToFiledDestination();
        state.ClearToFiledAltitude();

        // The runway-transition designator drives both the lateral route build and the descend-via profile.
        // Zero-pad it (SpawnParser leaves single-digit designators unpadded) so it matches the CIFP
        // "RW01R" key and the RunwayInfo.Designator invariant (issue #273).
        string? starRunway = request.StarRunway is { } runwayTransition ? RunwayIdentifier.NormalizeDesignator(runwayTransition) : null;
        state.Procedure.SetDestinationRunway(starRunway, fromStar: starRunway is not null);

        var warnings = new List<string>();
        ArrivalRouteResolver.PopulateNavigationRoute(state, navPath, warnings);

        // Resolve the STAR's published altitude/speed crossings once, with the route on the aircraft.
        (Dictionary<string, int>? altByFix, Dictionary<string, int>? speedByFix) = ResolveStarRestrictions(star, request.StarRunway, state);

        // Current altitude: explicit if supplied, else a computed establishment altitude from the STAR.
        state.Altitude = request.StarAltitude ?? ComputeDefaultEstablishmentAltitude(state, altByFix, airport);

        // Speed: explicit override, else the STAR's published mandatory speed at the entry/join fix
        // (AIM 5-4-1.a.1 — applies regardless of descend-via), else the per-category default.
        double? joinFixSpeed = speedByFix.TryGetValue(request.StarEntryFix, out int sk) ? sk : null;
        state.IndicatedAirspeed =
            request.StarSpeedKts ?? joinFixSpeed ?? AircraftPerformance.DefaultSpeed(aircraftType, category, state.Altitude, null);

        // A STAR clearance authorizes its published speeds with or without descend-via, but not its altitudes
        // (7110.65 5-7-1.d NOTE; AIM 5-4-1.a.2(a) NOTE 1). A level spawn keeps the STAR's published speeds and no
        // altitude restrictions until a later DVIA overlays the descent profile; the STAR stays in the filed route.
        if (request.DescendVia)
        {
            ArrivalRouteResolver.ApplyAltitudeProfile(state, navPath, warnings);
        }
        else
        {
            ArrivalRouteResolver.ApplyStarSpeedRestrictions(state, navPath, warnings);
        }

        TrueHeading heading = ComputeOnStarHeading(state, entryPos.Value, airport, navDb);
        state.TrueHeading = heading;
        state.TrueTrack = heading;

        foreach (string warning in warnings)
        {
            Log.ArrivalGenOnStar(callsign, starId, warning);
        }

        return (state, null);
    }

    /// <summary>
    /// Resolves a STAR's published altitude and speed crossing restrictions (common legs, runway transition and the enroute
    /// transition <paramref name="state"/>'s route flies, or the speed it publishes at the fix the route starts on), keyed by
    /// fix name, for deriving spawn altitude/speed.
    /// </summary>
    private static (Dictionary<string, int> AltByFix, Dictionary<string, int> SpeedByFix) ResolveStarRestrictions(
        CifpStarProcedure star,
        string? runway,
        AircraftState state
    )
    {
        var orderedLegs = new List<CifpLeg>(star.CommonLegs);
        IReadOnlyList<CifpLeg>? rwLegs = ArrivalRouteResolver.FindRunwayTransition(star, runway, state.Procedure.DestinationRunway);
        if (rwLegs is not null)
        {
            orderedLegs.AddRange(rwLegs);
        }

        var altByFix = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var speedByFix = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // The enroute transition comes last, so the common route's and runway transition's figure for a shared fix stands.
        List<NavigationTarget> targets =
        [
            .. DepartureClearanceHandler.ResolveLegsToTargets(orderedLegs),
            .. ArrivalRouteResolver.ResolveFlownTransitionTargets(star, state),
            .. ArrivalRouteResolver.ResolveJunctionSpeedTargets(star, state, state.FlightPlan.Route),
        ];
        foreach (NavigationTarget target in targets)
        {
            if (target.AltitudeRestriction is { } ar && !altByFix.ContainsKey(target.Name))
            {
                altByFix[target.Name] = ar.Altitude1Ft;
            }

            if (target.SpeedRestriction is { } sr && !speedByFix.ContainsKey(target.Name))
            {
                speedByFix[target.Name] = sr.SpeedKts;
            }
        }

        return (altByFix, speedByFix);
    }

    /// <summary>
    /// Estimates a realistic "established on the STAR" altitude when none was given. Uses the
    /// published crossing at the entry fix (authoritative — returned as-is); failing that, projects
    /// up from the first downstream crossing along a ~3:1 gradient; failing that (unconstrained STAR),
    /// estimates from the flying distance to the destination airport. The derived estimates are
    /// clamped to a sane band, whose top is never below the crossing projected from; all results snap to a 1000-ft step.
    /// </summary>
    private static double ComputeDefaultEstablishmentAltitude(AircraftState state, Dictionary<string, int> altByFix, string airport)
    {
        const double FloorFt = 4000.0;
        const double CapFt = 24000.0; // typical top-of-descent ceiling (FL240) for the derived estimate

        List<NavigationTarget> route = state.Targets.NavigationRoute;

        // 1) Established exactly at the entry fix's published crossing — authoritative, not capped.
        if (route.Count > 0 && altByFix.TryGetValue(route[0].Name, out int entryCrossing))
        {
            return Math.Round(entryCrossing / 1000.0) * 1000.0;
        }

        // 2) Project up from the first downstream crossing along a 3:1 gradient.
        double cumulativeNm = 0;
        double? derived = null;
        double capFt = CapFt;
        for (int i = 1; i < route.Count; i++)
        {
            cumulativeNm += GeoMath.DistanceNm(route[i - 1].Position, route[i].Position);
            if (altByFix.TryGetValue(route[i].Name, out int crossing))
            {
                derived = crossing + (cumulativeNm * FlightPhysics.TopOfDescentFtPerNm);
                capFt = Math.Max(CapFt, crossing); // a spawn below the crossing would climb to it
                break;
            }
        }

        double result;
        if (derived is { } d)
        {
            result = d;
        }
        else
        {
            // 3) Unconstrained STAR — estimate from the flying distance to the destination airport.
            (double Lat, double Lon)? airportPos = NavigationDatabase.Instance.GetAirportPosition(airport);
            double distNm =
                airportPos is not null && route.Count > 0
                    ? GeoMath.DistanceNm(route[0].Position, new LatLon(airportPos.Value.Lat, airportPos.Value.Lon))
                    : 30.0;
            result = distNm * FlightPhysics.TopOfDescentFtPerNm;
        }

        result = Math.Clamp(result, FloorFt, capFt);
        return Math.Round(result / 1000.0) * 1000.0;
    }

    /// <summary>True heading toward the first downstream route fix (the entry fix coincides with the spawn point).</summary>
    private static TrueHeading ComputeOnStarHeading(AircraftState state, LatLon spawnPos, string airport, NavigationDatabase navDb)
    {
        foreach (NavigationTarget fix in state.Targets.NavigationRoute)
        {
            if (GeoMath.DistanceNm(spawnPos, fix.Position) > 0.1)
            {
                return new TrueHeading(ComputeBearing(spawnPos.Lat, spawnPos.Lon, fix.Position.Lat, fix.Position.Lon));
            }
        }

        (double Lat, double Lon)? airportPos = navDb.GetAirportPosition(airport);
        if (airportPos is not null)
        {
            return new TrueHeading(ComputeBearing(spawnPos.Lat, spawnPos.Lon, airportPos.Value.Lat, airportPos.Value.Lon));
        }

        return new TrueHeading(0);
    }

    private static (AircraftState? State, string? Error) GenerateOnRunway(
        SpawnRequest request,
        string? primaryAirportId,
        string callsign,
        string aircraftType,
        uint assignedCode,
        uint activeCode,
        string transponderMode,
        string flightRules
    )
    {
        string airportId = primaryAirportId ?? "";
        if (string.IsNullOrEmpty(airportId))
        {
            return (null, "Runway position requires a primary airport in the scenario");
        }

        RunwayInfo? rwy = NavigationDatabase.Instance.GetRunway(airportId, request.RunwayId);
        if (rwy is null)
        {
            return (null, $"Could not find runway {RunwayIdentifier.ToDisplayDesignator(request.RunwayId)} at {airportId}");
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraftType);
        PhaseInitResult init = AircraftInitializer.InitializeOnRunway(rwy, category);

        // Departure airport (canonical ICAO) for IFR so a filed SID route resolves against it.
        string departure = "";
        if (request.Rules == FlightRulesKind.Ifr)
        {
            departure = NavigationDatabase.Instance.TryResolveAirport(airportId, out string? canonical) ? canonical : airportId;
        }

        var state = new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            AirportId = primaryAirportId ?? "",
            Position = init.Position,
            TrueHeading = init.TrueHeading,
            TrueTrack = init.TrueHeading,
            Altitude = init.Altitude,
            IndicatedAirspeed = init.Speed,
            IsOnGround = init.IsOnGround,
            Transponder = new AircraftTransponder
            {
                Mode = transponderMode,
                AssignedCode = assignedCode,
                Code = activeCode,
            },
            FlightPlan = BuildAddFlightPlan(flightRules, aircraftType, departure: departure, destination: "", route: request.Route),
            Phases = init.Phases,
        };
        // Lined up to depart, so the persistent procedure field names the runway it spawned on, as a held-runway spawn does.
        state.Procedure.DepartureRunway = rwy.Designator;
        state.ClearToFiledDestination();
        state.ClearToFiledAltitude();

        return (state, null);
    }

    private static (AircraftState? State, string? Error) GenerateOnFinal(
        SpawnRequest request,
        string? primaryAirportId,
        string callsign,
        string aircraftType,
        AircraftCategory category,
        uint assignedCode,
        uint activeCode,
        string transponderMode,
        string flightRules
    )
    {
        string airportId = primaryAirportId ?? "";
        if (string.IsNullOrEmpty(airportId))
        {
            return (null, "Final position requires a primary airport in the scenario");
        }

        RunwayInfo? rwy = NavigationDatabase.Instance.GetRunway(airportId, request.RunwayId);
        if (rwy is null)
        {
            return (null, $"Could not find runway {RunwayIdentifier.ToDisplayDesignator(request.RunwayId)} at {airportId}");
        }

        double gsAngle = Phases.GlideSlopeGeometry.AngleForCategory(category);
        double altFromDist = rwy.ElevationFt + (request.FinalDistanceNm * Phases.GlideSlopeGeometry.FeetPerNm(gsAngle));

        PhaseInitResult init = AircraftInitializer.InitializeOnFinal(rwy, category, callsign, altFromDist, aircraftType: aircraftType);

        string destination = "";
        if (request.Rules == FlightRulesKind.Ifr)
        {
            destination = NavigationDatabase.Instance.TryResolveAirport(airportId, out string? canonical) ? canonical : airportId;
        }

        var state = new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            AirportId = primaryAirportId ?? "",
            Position = init.Position,
            TrueHeading = init.TrueHeading,
            TrueTrack = init.TrueHeading,
            Altitude = init.Altitude,
            IndicatedAirspeed = init.Speed,
            IsOnGround = init.IsOnGround,
            Transponder = new AircraftTransponder
            {
                Mode = transponderMode,
                AssignedCode = assignedCode,
                Code = activeCode,
            },
            FlightPlan = BuildAddFlightPlan(flightRules, aircraftType, departure: "", destination: destination, route: ""),
            Phases = init.Phases,
        };
        state.ClearToFiledDestination();
        state.ClearToFiledAltitude();
        // The final-approach and landing phases are the landing a landing clearance installs, so it has that clearance's plan.
        TowerPlanWriter.Apply(state, new ClearedToLandCommand());

        return (state, null);
    }

    /// <summary>
    /// Why a ground spawn other than one on the runway is refused at <paramref name="airportId"/>, which has no ground map
    /// (no vNAS layout, or first named mid-session).
    /// </summary>
    internal static string NoGroundMapRefusal(string? airportId) =>
        $"{airportId} has no ground map: only a runway spawn ready for departure is allowed";

    private static (AircraftState? State, string? Error) GenerateAtParking(
        SpawnRequest request,
        string? primaryAirportId,
        AirportGroundLayout? groundLayout,
        string callsign,
        string aircraftType,
        uint assignedCode,
        uint activeCode,
        string transponderMode,
        string flightRules
    )
    {
        if (groundLayout is null)
        {
            return (null, NoGroundMapRefusal(primaryAirportId));
        }

        // Search parking first, then helipads/spots
        GroundNode? node = groundLayout.FindParkingByName(request.ParkingName) ?? groundLayout.FindSpotByName(request.ParkingName);
        if (node is null)
        {
            return (null, $"Parking/helipad '{request.ParkingName}' not found");
        }

        double elevation = NavigationDatabase.Instance.GetAirportElevation(primaryAirportId ?? "") ?? 0;
        PhaseInitResult init = AircraftInitializer.InitializeAtParking(node, elevation);

        var state = new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            AirportId = primaryAirportId ?? "",
            Position = init.Position,
            TrueHeading = init.TrueHeading,
            TrueTrack = init.TrueHeading,
            Altitude = init.Altitude,
            IndicatedAirspeed = init.Speed,
            IsOnGround = init.IsOnGround,
            Ground = new AircraftGroundOps { ParkingSpot = request.ParkingName, AutoDeleteExempt = true },
            Transponder = new AircraftTransponder
            {
                Mode = transponderMode,
                AssignedCode = assignedCode,
                Code = activeCode,
            },
            FlightPlan = BuildAddFlightPlan(flightRules, aircraftType, departure: "", destination: "", route: ""),
            Phases = init.Phases,
        };
        state.ClearToFiledDestination();
        state.ClearToFiledAltitude();

        return (state, null);
    }

    /// <summary>
    /// Pick an aircraft type for the requested bucket, optionally constrained to types
    /// the given airline actually operates (per <see cref="AirlineFleets"/>). Walks a
    /// fallback chain (see <see cref="EnumerateBucketFallbackChain"/>) so empty buckets
    /// — e.g. <c>Heavy+Piston</c> — degrade to the nearest neighbour rather than failing
    /// the spawn. Same engine wins over same size: a request for a piston aircraft will
    /// always resolve to a piston type as long as any piston bucket has entries.
    ///
    /// If the airline operates no type in the chosen bucket, the airline filter is
    /// dropped on a second pass — the spawn falls back to an N-number callsign rather
    /// than dropping the aircraft entirely.
    /// </summary>
    private static string? ResolveType(SpawnRequest request, string? airline, Random rng)
    {
        if (request.ExplicitType is not null)
        {
            return request.ExplicitType;
        }

        (WeightClass Weight, EngineKind Engine) requested = (request.Weight, request.Engine);

        // Exact-bucket path preserves the original airline-overlap behaviour:
        // when the bucket exists we either pick an airline-compatible type, or
        // (if the airline has no overlap) log a warning and use the bucket pool.
        // We only descend into the fallback chain when the exact bucket is empty
        // — that way airline-vs-bucket mismatches don't silently swap engine type.
        if (TypeTable.TryGetValue(requested, out string[]? exactBucket))
        {
            if (airline is null || !AirlineFleets.TryGetTypes(airline, out IReadOnlyDictionary<string, int>? fleetTypes))
            {
                return exactBucket[rng.Next(exactBucket.Length)];
            }

            string[] compatible = [.. exactBucket.Where(t => fleetTypes.ContainsKey(t))];
            if (compatible.Length > 0)
            {
                return compatible[rng.Next(compatible.Length)];
            }

            Log.ArrivalGenFleetHasNoOverlapWith(airline, request.Weight, request.Engine, string.Join(",", exactBucket));
            return exactBucket[rng.Next(exactBucket.Length)];
        }

        // Exact bucket is empty — walk the fallback chain. Engine wins over size,
        // so a Heavy+Piston request resolves to Large+Piston before any non-piston
        // option. The airline filter is dropped here because the bucket has already
        // diverged from the request; keeping it could pair e.g. SWA with a non-SWA
        // type just because SWA happens to have overlap in a different bucket.
        foreach ((WeightClass Weight, EngineKind Engine) bucket in EnumerateBucketFallbackChain(request.Weight, request.Engine))
        {
            if (!TypeTable.TryGetValue(bucket, out string[]? bucketTypes))
            {
                continue;
            }
            LogBucketFallback(requested, bucket);
            return bucketTypes[rng.Next(bucketTypes.Length)];
        }

        return null;
    }

    private static void LogBucketFallback((WeightClass Weight, EngineKind Engine) requested, (WeightClass Weight, EngineKind Engine) resolved)
    {
        if (requested.Weight == resolved.Weight && requested.Engine == resolved.Engine)
        {
            return;
        }
        Log.ArrivalGenBucketFallbackRequestedResolvedVia(requested.Weight, requested.Engine, resolved.Weight, resolved.Engine);
    }

    /// <summary>
    /// Yield bucket keys in priority order for fallback resolution:
    /// (1) exact <c>(weight, engine)</c>, (2) same engine with other weights nearest
    /// first, (3) same weight with other engines, (4) any remaining combinations.
    /// Engine takes priority over size so a request for piston traffic still resolves
    /// to a piston type when the exact size bucket is empty.
    /// </summary>
    internal static IEnumerable<(WeightClass Weight, EngineKind Engine)> EnumerateBucketFallbackChain(WeightClass weight, EngineKind engine)
    {
        yield return (weight, engine);

        foreach (WeightClass w in OrderByDistance(weight))
        {
            if (w != weight)
            {
                yield return (w, engine);
            }
        }

        foreach (EngineKind e in Enum.GetValues<EngineKind>())
        {
            if (e != engine)
            {
                yield return (weight, e);
            }
        }

        foreach (WeightClass w in Enum.GetValues<WeightClass>())
        {
            if (w == weight)
            {
                continue;
            }
            foreach (EngineKind e in Enum.GetValues<EngineKind>())
            {
                if (e == engine)
                {
                    continue;
                }
                yield return (w, e);
            }
        }
    }

    private static IEnumerable<WeightClass> OrderByDistance(WeightClass center) =>
        Enum.GetValues<WeightClass>().OrderBy(w => Math.Abs((int)w - (int)center));

    private static string GenerateCallsign(SpawnRequest request, string? airline, IReadOnlyCollection<AircraftState> existingAircraft, Random rng)
    {
        var existing = new HashSet<string>(existingAircraft.Select(a => a.Callsign), StringComparer.OrdinalIgnoreCase);

        if (request.Rules == FlightRulesKind.Vfr || airline is null)
        {
            return GenerateNNumber(existing, rng);
        }
        return GenerateAirlineCallsign(airline, existing, rng);
    }

    /// <summary>
    /// Pick an airline that actually operates at least one aircraft type in
    /// <c>TypeTable[(weight, engine)]</c> per <see cref="AirlineFleets"/>. Returns null
    /// when no curated airline matches (e.g. a turboprop bucket where every airline in
    /// <see cref="Airlines"/> has divested turboprops) — caller should fall back to a
    /// VFR N-number callsign in that case.
    /// </summary>
    private static string? PickCompatibleAirline(WeightClass weight, EngineKind engine, Random rng)
    {
        string[] compatible = CompatibleAirlines(weight, engine);
        return compatible.Length > 0 ? compatible[rng.Next(compatible.Length)] : null;
    }

    private static string? PickCompatibleAirportAirline(string? airportId, WeightClass weight, EngineKind engine, Random rng)
    {
        AirportAirlineEntry[] compatible = CompatibleAirportAirlines(airportId, weight, engine);
        if (compatible.Length == 0)
        {
            return null;
        }

        // Weight linearly by real arrival count so the generated carrier mix matches each airport's actual
        // traffic share -- a dominant carrier (e.g. Southwest at Oakland) shows up proportionally often and
        // the long tail of carriers with a handful of yearly arrivals stays rare. (A square-root weighting
        // over-represented that tail by ~100x.)
        double totalWeight = compatible.Sum(a => (double)Math.Max(1, a.Arrivals));
        double pick = rng.NextDouble() * totalWeight;
        foreach (AirportAirlineEntry? entry in compatible)
        {
            pick -= Math.Max(1, entry.Arrivals);
            if (pick <= 0)
            {
                return entry.Icao;
            }
        }

        return compatible[^1].Icao;
    }

    /// <summary>
    /// The airlines <paramref name="airportId"/> serves that operate any type of the <c>(weight, engine)</c> bucket,
    /// in the airport's stored (arrivals-descending) order.
    /// </summary>
    /// <param name="airportId">The airport whose served airlines are consulted.</param>
    /// <param name="weight">The request's weight class, which selects the bucket.</param>
    /// <param name="engine">The request's engine kind, which selects the bucket.</param>
    /// <returns>The compatible entries, or an empty array when none match.</returns>
    private static AirportAirlineEntry[] CompatibleAirportAirlines(string? airportId, WeightClass weight, EngineKind engine)
    {
        if (!TypeTable.TryGetValue((weight, engine), out string[]? bucketTypes))
        {
            return [];
        }

        if (airportId is null || !AirportAirlines.TryGetAirlinesForAirport(airportId, out IReadOnlyList<AirportAirlineEntry>? airportAirlines))
        {
            return [];
        }

        return
        [
            .. airportAirlines.Where(a =>
                AirlineFleets.TryGetTypes(a.Icao, out IReadOnlyDictionary<string, int>? fleet) && bucketTypes.Any(t => fleet.ContainsKey(t))
            ),
        ];
    }

    /// <summary>
    /// The curated <see cref="Airlines"/> that operate any type of the <c>(weight, engine)</c> bucket.
    /// </summary>
    /// <param name="weight">The request's weight class, which selects the bucket.</param>
    /// <param name="engine">The request's engine kind, which selects the bucket.</param>
    /// <returns>The compatible airline ICAO codes in <see cref="Airlines"/> order, or an empty array.</returns>
    private static string[] CompatibleAirlines(WeightClass weight, EngineKind engine)
    {
        if (!TypeTable.TryGetValue((weight, engine), out string[]? bucketTypes))
        {
            return [];
        }

        return
        [
            .. Airlines.Where(a =>
                AirlineFleets.TryGetTypes(a, out IReadOnlyDictionary<string, int>? fleet) && bucketTypes.Any(t => fleet.ContainsKey(t))
            ),
        ];
    }

    /// <summary>
    /// True when the untyped pick for the request's weight/engine bucket would draw from the shared RNG: its airport
    /// stage finds a served airline that operates the bucket, or else the curated stage finds one. A typed ADD draws
    /// when this is true or when its type has any operator at all, so the airline step consumes what the old typed
    /// path did when the callsign kind is unchanged; a typed ADD whose airline appears or disappears still shifts the
    /// stream by the callsign's own draws.
    /// </summary>
    /// <param name="request">The spawn request being generated.</param>
    /// <returns>True when the untyped bucket pick would consume one RNG sample.</returns>
    private static bool BucketPickDraws(SpawnRequest request) =>
        (CompatibleAirportAirlines(request.PreferredAirlineAirportId, request.Weight, request.Engine).Length > 0)
        || (CompatibleAirlines(request.Weight, request.Engine).Length > 0);

    /// <summary>
    /// Pick the airline for an IFR spawn. An explicit <c>*airline</c> always wins, silently, even when that airline
    /// does not operate the requested type. A spawn with an explicit type and no explicit airline picks from that
    /// type's operators, keyed on the airport the aircraft is arriving at or departing from (the STAR form's own
    /// destination airport when it names one). An untyped spawn keeps the weight/engine bucket picks.
    /// </summary>
    /// <param name="request">The spawn request being generated.</param>
    /// <param name="primaryAirportId">The scenario's primary airport, the key airport for every form but a STAR.</param>
    /// <param name="rng">The random source the pick draws from.</param>
    /// <returns>The airline ICAO code, or null for an N-number callsign.</returns>
    private static string? ResolveAirline(SpawnRequest request, string? primaryAirportId, Random rng)
    {
        if (request.ExplicitAirline is not null)
        {
            return request.ExplicitAirline;
        }

        if (request.ExplicitType is not null)
        {
            string? keyAirport =
                (request.PositionType == SpawnPositionType.OnStar) ? (request.DestinationAirportId ?? primaryAirportId) : primaryAirportId;
            double draw = (BucketPickDraws(request) || (OperatorsOfType(request.ExplicitType).Length > 0)) ? rng.NextDouble() : 0.0;
            return PickAirlineForType(keyAirport, request.ExplicitType, draw);
        }

        return PickCompatibleAirportAirline(request.PreferredAirlineAirportId, request.Weight, request.Engine, rng)
            ?? PickCompatibleAirline(request.Weight, request.Engine, rng);
    }

    /// <summary>
    /// Pick an airline that operates <paramref name="type"/>: first the airlines <paramref name="airportId"/> actually
    /// serves, weighted linearly by arrival count; then every operator of the type, the curated
    /// <see cref="Airlines"/> first (sorted ordinally by ICAO code) and the whole fleet map only when no curated
    /// airline operates it. Returns null when no airline is known to operate the type (general aviation, business
    /// jets, military), which gives the spawn an N-number callsign; the typed type itself is never changed.
    /// </summary>
    /// <remarks>
    /// The caller supplies the single draw: <see cref="ResolveAirline"/> takes it from the shared RNG whenever the
    /// untyped bucket pick would have drawn (<see cref="BucketPickDraws"/>) or the type has any operator, and passes
    /// 0.0 only when there is no candidate at all (an N-number either way). The airline step therefore consumes what
    /// the old typed path did when the callsign kind is unchanged; a typed ADD whose airline appears or disappears
    /// still shifts the stream by the callsign's own draws.
    /// </remarks>
    /// <param name="airportId">The airport whose served airlines are preferred; null skips that tier.</param>
    /// <param name="type">The ICAO Doc 8643 type designator the airline must operate.</param>
    /// <param name="draw">The single draw in <c>[0, 1)</c> the tier picks are resolved against.</param>
    /// <returns>The airline ICAO code, or null when no airline is known to operate the type.</returns>
    internal static string? PickAirlineForType(string? airportId, string type, double draw)
    {
        if (PickAirportAirlineForType(airportId, type, draw) is { } airportAirline)
        {
            return airportAirline;
        }

        string[] operators = OperatorsOfType(type);
        return operators.Length > 0 ? operators[(int)(draw * operators.Length)] : null;
    }

    /// <summary>
    /// The arrival-weighted pick over the airlines <paramref name="airportId"/> serves that operate
    /// <paramref name="type"/>, using the caller's pre-drawn <paramref name="draw"/> in <c>[0, 1)</c>.
    /// </summary>
    /// <param name="airportId">The airport whose served airlines are consulted.</param>
    /// <param name="type">The ICAO Doc 8643 type designator the airline must operate.</param>
    /// <param name="draw">The single random draw in <c>[0, 1)</c>, taken for every tier.</param>
    /// <returns>The picked airline, or null when the airport has no airline data or none of its airlines operate the type.</returns>
    private static string? PickAirportAirlineForType(string? airportId, string type, double draw)
    {
        if (airportId is null)
        {
            return null;
        }

        if (!AirportAirlines.TryGetAirlinesForAirport(airportId, out IReadOnlyList<AirportAirlineEntry>? airportAirlines))
        {
            return null;
        }

        AirportAirlineEntry[] compatible = [.. airportAirlines.Where(a => AirlineFleets.Operates(a.Icao, type))];
        if (compatible.Length == 0)
        {
            return null;
        }

        double totalWeight = compatible.Sum(a => (double)Math.Max(1, a.Arrivals));
        double remaining = draw * totalWeight;
        foreach (AirportAirlineEntry entry in compatible)
        {
            remaining -= Math.Max(1, entry.Arrivals);
            if (remaining <= 0)
            {
                return entry.Icao;
            }
        }

        return compatible[^1].Icao;
    }

    /// <summary>
    /// The airlines that operate <paramref name="type"/>, sorted ordinally by ICAO code: the curated
    /// <see cref="Airlines"/> first, and every operator in <see cref="AirlineFleets"/> only when no curated airline
    /// operates the type. Empty when the type is unknown to the fleet data.
    /// </summary>
    /// <param name="type">The ICAO Doc 8643 type designator.</param>
    /// <returns>The candidate airlines in ordinal ICAO order, or an empty array.</returns>
    private static string[] OperatorsOfType(string type)
    {
        string[] curated = [.. Airlines.Where(a => AirlineFleets.Operates(a, type)).OrderBy(a => a, StringComparer.Ordinal)];
        if (curated.Length > 0)
        {
            return curated;
        }

        return AirlineFleets.TryGetAirlinesForType(type, out IReadOnlyDictionary<string, int>? operators)
            ? [.. operators.Keys.OrderBy(icao => icao, StringComparer.Ordinal)]
            : [];
    }

    /// <summary>
    /// A callsign of the airline with a random 3- or 4-digit flight number that is not in <paramref name="existing"/>; after
    /// 100 colliding draws, a 5-digit flight number that is not checked against it.
    /// </summary>
    /// <param name="airline">The airline's ICAO prefix ("SWA").</param>
    /// <param name="existing">Callsigns already in use, compared with the set's own comparer; not modified.</param>
    /// <param name="rng">The random source the draws come from.</param>
    /// <returns>The callsign, e.g. "SWA2495".</returns>
    public static string GenerateAirlineCallsign(string airline, HashSet<string> existing, Random rng)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            int digits = rng.Next(3, 5); // 3 or 4 digits
            int number = rng.Next((int)Math.Pow(10, digits - 1), (int)Math.Pow(10, digits));
            string callsign = $"{airline}{number}";
            if (!existing.Contains(callsign))
            {
                return callsign;
            }
        }

        return $"{airline}{rng.Next(10000, 99999)}";
    }

    /// <summary>
    /// A random US N-number ("N" and five characters: a leading digit 1-9, then digits with up to two trailing letters other
    /// than I and O) that is not in <paramref name="existing"/>; after 100 colliding draws, an all-digit one that is not
    /// checked against it.
    /// </summary>
    /// <param name="existing">Callsigns already in use, compared with the set's own comparer; not modified.</param>
    /// <param name="rng">The random source the draws come from.</param>
    /// <returns>The N-number, e.g. "N4926F".</returns>
    public static string GenerateNNumber(HashSet<string> existing, Random rng)
    {
        // FAA N-number format: N followed by 5 alphanumeric characters. First char
        // must be a digit 1-9 (no leading zero). Up to 2 letters allowed, at the
        // end. I and O are excluded to avoid confusion with 1 and 0.
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string digits = "0123456789";
        for (int attempt = 0; attempt < 100; attempt++)
        {
            int letterCount = rng.Next(0, 3); // 0, 1, or 2 trailing letters
            int digitCount = 5 - letterCount;
            char[] suffix = new char[5];
            suffix[0] = (char)('1' + rng.Next(9));
            for (int i = 1; i < digitCount; i++)
            {
                suffix[i] = digits[rng.Next(digits.Length)];
            }
            for (int i = digitCount; i < 5; i++)
            {
                suffix[i] = letters[rng.Next(letters.Length)];
            }
            string callsign = $"N{new string(suffix)}";
            if (!existing.Contains(callsign))
            {
                return callsign;
            }
        }

        return $"N{rng.Next(10000, 100000)}";
    }

    private static (double Lat, double Lon) ComputePosition(double originLat, double originLon, double bearingDeg, double distanceNm)
    {
        double bearingRad = bearingDeg * Math.PI / 180.0;
        double latRad = originLat * Math.PI / 180.0;
        const double nmPerDegLat = 60.0;

        double lat = originLat + (distanceNm * Math.Cos(bearingRad) / nmPerDegLat);
        double lon = originLon + (distanceNm * Math.Sin(bearingRad) / (nmPerDegLat * Math.Cos(latRad)));

        return (lat, lon);
    }

    private static double ComputeBearing(double lat1, double lon1, double lat2, double lon2)
    {
        double lat1R = lat1 * Math.PI / 180.0;
        double lat2R = lat2 * Math.PI / 180.0;
        double dLon = (lon2 - lon1) * Math.PI / 180.0;

        double y = Math.Sin(dLon) * Math.Cos(lat2R);
        double x = Math.Cos(lat1R) * Math.Sin(lat2R) - Math.Sin(lat1R) * Math.Cos(lat2R) * Math.Cos(dLon);

        double bearing = Math.Atan2(y, x) * 180.0 / Math.PI;
        return ((bearing % 360.0) + 360.0) % 360.0;
    }
}

internal static partial class AircraftGeneratorLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "AircraftGenerator type table validated: {Count} types across {Buckets} buckets, {Airlines} airlines"
    )]
    internal static partial void AircraftGeneratorTypeTableValidatedTypesAcross(this ILogger logger, int count, int buckets, int airlines);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[ArrivalGen] spawn FAILED ({Weight}/{Engine} {Position} rwy={Runway}): {Error}")]
    internal static partial void ArrivalGenSpawnFAILEDRwy(
        this ILogger logger,
        WeightClass weight,
        EngineKind engine,
        SpawnPositionType position,
        string runway,
        string error
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[ArrivalGen] spawned {Callsign} type={Type} cat={Cat} (req={Weight}/{Engine}) on {Position} "
            + "rwy={Runway} alt={Alt:F0}ft ias={Ias:F0}kts"
    )]
    internal static partial void ArrivalGenSpawnedTypeCatReqOn(
        this ILogger logger,
        string callsign,
        string type,
        AircraftCategory cat,
        WeightClass weight,
        EngineKind engine,
        SpawnPositionType position,
        string runway,
        double alt,
        double ias
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "Beacon code pool exhausted; spawning {Callsign} on 1200 without a discrete code")]
    internal static partial void BeaconCodePoolExhaustedSpawningOn(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[ArrivalGen] {Callsign} OnStar {Star}: {Warning}")]
    internal static partial void ArrivalGenOnStar(this ILogger logger, string callsign, string star, string warning);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[ArrivalGen] {Airline} fleet has no overlap with TypeTable[{Weight}+{Engine}]={Types}; using bucket pool"
    )]
    internal static partial void ArrivalGenFleetHasNoOverlapWith(
        this ILogger logger,
        string airline,
        WeightClass weight,
        EngineKind engine,
        string types
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[ArrivalGen] bucket fallback: requested {ReqWeight}/{ReqEngine} resolved via {ResWeight}/{ResEngine}"
    )]
    internal static partial void ArrivalGenBucketFallbackRequestedResolvedVia(
        this ILogger logger,
        WeightClass reqWeight,
        EngineKind reqEngine,
        WeightClass resWeight,
        EngineKind resEngine
    );
}
