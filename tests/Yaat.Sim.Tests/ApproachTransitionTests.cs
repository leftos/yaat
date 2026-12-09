using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;

namespace Yaat.Sim.Tests;

/// <summary>
/// Tests for approach transition selection, fix name resolution, and programmed fix expansion
/// using real NavData.dat + FAACIFP18 data. All tests silently skip if navdata is absent.
/// </summary>
public class ApproachTransitionTests(ITestOutputHelper output)
{
    private static NavigationDatabase? GetNavDb()
    {
        TestVnasData.EnsureInitialized();
        return TestVnasData.NavigationDb;
    }

    private static AircraftState MakeAircraft(
        string callsign = "N123",
        string aircraftType = "B738",
        string route = "",
        double heading = 280,
        double lat = 37.62,
        double lon = -122.38,
        string destination = "KSFO",
        string? destinationRunway = null
    )
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            TrueHeading = new TrueHeading(heading),
            Altitude = 5000,
            Position = new LatLon(lat, lon),
            FlightPlan = new AircraftFlightPlan { Destination = destination, Route = route },
            Procedure = new AircraftProcedure(),
        };
        aircraft.Procedure.SetDestinationRunway(destinationRunway, fromStar: false);
        return aircraft;
    }

    // --- CNF fixes absent from vNAS NavData (resolved from CIFP terminal waypoints) ---

    [Fact]
    public void ExtractMapDistance_KgsoI32Y_ResolvesCnfMapFixFromCifp()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        // The I32-Y MAP is CFMLD, a CNF present in the CIFP but missing from vNAS NavData.
        // Its position must come from the leg's CIFP-carried coordinates, not GetFixPosition.
        CifpApproachProcedure? procedure = navDb.GetApproach("KGSO", "I32-Y");
        Assert.NotNull(procedure);
        RunwayInfo? runway = navDb.GetRunway("KGSO", "32");
        Assert.NotNull(runway);

        double? mapDistance = ApproachCommandHandler.ExtractMapDistance(procedure!, runway!);

        Assert.NotNull(mapDistance);
        Assert.InRange(mapDistance!.Value, 0.0, 1.5);
    }

    // --- Runway-fix MAPs (RWxx) carry no resolvable position ---

    [Fact]
    public void ExtractMapDistance_KsfoI28R_RunwayFixMapLogsNoMissingFixWarning()
    {
        NavigationDatabase? navDb = GetNavDb();
        Assert.NotNull(navDb);
        var capture = WarningLogCapture.Install();
        CifpApproachProcedure? procedure = navDb!.GetApproach("KSFO", "I28R"); // MAP leg is RW28R (CF)
        Assert.NotNull(procedure);
        RunwayInfo? runway = navDb.GetRunway("KSFO", "28R");
        Assert.NotNull(runway);

        CifpLeg mapLeg = Assert.Single(procedure!.CommonLegs, leg => leg.FixRole == CifpFixRole.MAP);
        Assert.Equal("RW28R", mapLeg.FixIdentifier);

        Assert.Null(ApproachCommandHandler.ExtractMapDistance(procedure, runway!));
        Assert.DoesNotContain(capture.Warnings, warning => warning.Contains("'RW28R'", StringComparison.Ordinal));
    }

    // --- SelectBestTransition ---

    [Fact]
    public void SelectBestTransition_NoTransitions_ReturnsNull()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        // SFO LOC/DME 28R (L28R) — verify it has no transitions (localizer-only approaches
        // at SFO typically don't). If it does, find another approach without transitions.
        CifpApproachProcedure? procedure = navDb.GetApproach("KSFO", "L28R");
        if (procedure is null || procedure.Transitions.Count > 0)
        {
            // Fall back to any SFO approach with no transitions
            IReadOnlyList<CifpApproachProcedure> approaches = navDb.GetApproaches("KSFO");
            procedure = approaches.FirstOrDefault(a => a.Transitions.Count == 0);
        }

        if (procedure is null)
        {
            output.WriteLine("No SFO approach without transitions found, skipping");
            return;
        }

        output.WriteLine($"Using {procedure.ApproachId} (0 transitions)");

        AircraftState aircraft = MakeAircraft();
        CifpTransition? result = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);

        Assert.Null(result);
    }

    [Fact]
    public void SelectBestTransition_NavRouteContainsApproachFix_ReturnsNull()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        // SFO I19L has UPEND transition (UPEND → BERKS) and common legs starting at BERKS.
        // An aircraft with BERKS in its NavigationRoute (from ALWYS3 STAR) should NOT match
        // the UPEND transition — it's already heading to the approach.
        CifpApproachProcedure? procedure = navDb.GetApproach("KSFO", "I19L");
        Assert.NotNull(procedure);
        Assert.True(procedure.Transitions.Count > 0, "I19L should have transitions");

        output.WriteLine($"I19L transitions: {string.Join(", ", procedure.Transitions.Keys)}");

        // Find BERKS in the approach (should be in common legs)
        (double Lat, double Lon)? berksPos = navDb.GetFixPosition("BERKS");
        Assert.NotNull(berksPos);

        AircraftState aircraft = MakeAircraft(route: "COORZ6 VOAXA Q136 RUMPS OAL INYOE ALWYS3", heading: 261, lat: 37.64, lon: -120.94);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "BERKS", Position = new LatLon(berksPos.Value.Lat, berksPos.Value.Lon) });

        CifpTransition? result = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);

        output.WriteLine($"Selected: {result?.Name ?? "(none)"}");
        Assert.Null(result);
    }

    [Fact]
    public void SelectBestTransition_NavRouteContainsTransitionOnlyFix_ReturnsTransition()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        // OAK H12-Z has a HIRMO transition. HIRMO is a transition-only fix (not in CommonLegs).
        // An aircraft with HIRMO in its NavigationRoute (from EMZOH4 STAR) should match
        // the HIRMO transition so the full fix sequence is built.
        CifpApproachProcedure? procedure = navDb.GetApproach("KOAK", "H12-Z");
        if (procedure is null)
        {
            output.WriteLine("H12-Z not found at KOAK, skipping");
            return;
        }

        Assert.True(procedure.Transitions.Count > 0, "H12-Z should have transitions");
        output.WriteLine($"H12-Z transitions: {string.Join(", ", procedure.Transitions.Keys)}");

        var commonFixNames = procedure
            .CommonLegs.Where(l => !string.IsNullOrEmpty(l.FixIdentifier))
            .Select(l => l.FixIdentifier!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        output.WriteLine($"Common legs: {string.Join(", ", commonFixNames)}");

        // Find HIRMO — should be in a transition but NOT in common legs
        string transitionName = "HIRMO";
        Assert.True(procedure.Transitions.ContainsKey(transitionName), $"H12-Z should have {transitionName} transition");
        Assert.DoesNotContain(transitionName, commonFixNames);

        (double Lat, double Lon)? hirmoPos = navDb.GetFixPosition(transitionName);
        Assert.NotNull(hirmoPos);

        // Aircraft on EMZOH4 STAR with HIRMO in nav route
        AircraftState aircraft = MakeAircraft(
            route: "KBUR.OROSZ2.COREZ..RGOOD.EMZOH4.KOAK",
            destination: "KOAK",
            heading: 320,
            lat: 37.5,
            lon: -121.8
        );
        aircraft.Targets.NavigationRoute.Add(
            new NavigationTarget { Name = transitionName, Position = new LatLon(hirmoPos.Value.Lat, hirmoPos.Value.Lon) }
        );

        CifpTransition? result = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);

        output.WriteLine($"Selected: {result?.Name ?? "(none)"}");
        Assert.NotNull(result);
        Assert.Equal(transitionName, result.Name);
    }

    [Fact]
    public void Capp_WithNavRouteTransitionFix_DefersApproachAndAppendsFixesToRoute()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KOAK", "H12-Z");
        if (procedure is null)
        {
            output.WriteLine("H12-Z not found at KOAK, skipping");
            return;
        }

        // Resolve positions for STAR fixes preceding HIRMO
        (double Lat, double Lon)? emzohPos = navDb.GetFixPosition("EMZOH");
        (double Lat, double Lon)? hirmoPos = navDb.GetFixPosition("HIRMO");
        Assert.NotNull(emzohPos);
        Assert.NotNull(hirmoPos);

        // Aircraft on EMZOH4 STAR with remaining STAR fixes + HIRMO in nav route
        AircraftState aircraft = MakeAircraft(
            route: "KBUR.OROSZ2.COREZ..RGOOD.EMZOH4.KOAK",
            destination: "KOAK",
            destinationRunway: "12",
            heading: 320,
            lat: 37.5,
            lon: -121.8
        );
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "EMZOH", Position = new LatLon(emzohPos.Value.Lat, emzohPos.Value.Lon) });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "HIRMO", Position = new LatLon(hirmoPos.Value.Lat, hirmoPos.Value.Lon) });
        aircraft.Approach.Expected = "H12-Z";

        var cmd = new ClearedApproachCommand("H12-Z", "KOAK", false, null, null, null, null, null, null, null, null);
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        output.WriteLine($"CAPP result: {result.Success} — {result.Message}");
        Assert.True(result.Success, result.Message);

        // Phases should NOT be started — approach is deferred
        Assert.Null(aircraft.Phases);

        // PendingApproachClearance should be set
        Assert.NotNull(aircraft.Approach.PendingClearance);
        Assert.Equal("H12-Z", aircraft.Approach.PendingClearance.Clearance.ApproachId);

        // NavigationRoute should contain STAR fixes + approach fixes after HIRMO
        var routeNames = aircraft.Targets.NavigationRoute.Select(t => t.Name).ToList();
        output.WriteLine($"Nav route: {string.Join(" → ", routeNames)}");

        // STAR fix EMZOH should still be there
        Assert.Contains("EMZOH", routeNames);
        // HIRMO should still be there (connecting fix)
        Assert.Contains("HIRMO", routeNames);

        // Approach fixes should be appended after HIRMO
        int hirmoIdx = routeNames.IndexOf("HIRMO");
        Assert.True(routeNames.Count > hirmoIdx + 1, "Expected approach fixes after HIRMO in nav route");

        // DestinationRunway should be set
        Assert.Equal("12", aircraft.Procedure.DestinationRunway);
    }

    [Fact]
    public void Capp_SecondDeferred_DifferentRunwayApproach_ReplacesPriorTailAtAllxx()
    {
        // STAR to HIRMO (28B path), deferred CAPP H12-Z, then EAPP I30 + deferred CAPP H30-Z at ALLXX.
        // The second clearance must replace the H12-Z approach tail after ALLXX, not stack on it.
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        if (navDb.GetApproach("KOAK", "H12-Z") is null || navDb.GetApproach("KOAK", "H30-Z") is null)
        {
            output.WriteLine("KOAK H12-Z/H30-Z not available, skipping");
            return;
        }

        (double Lat, double Lon)? hirmoPos = navDb.GetFixPosition("HIRMO");
        (double Lat, double Lon)? allxxPos = navDb.GetFixPosition("ALLXX");
        Assert.NotNull(hirmoPos);
        Assert.NotNull(allxxPos);

        AircraftState aircraft = MakeAircraft(destination: "KOAK", destinationRunway: "12", heading: 320, lat: 37.5, lon: -121.8);
        aircraft.Procedure.ActiveStarId = "WNDSR2";
        foreach (string? name in new[] { "WEBRR", "BOYYS", "HOPTA", "HIRMO" })
        {
            (double Lat, double Lon) pos = navDb.GetFixPosition(name)!.Value;
            aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = name, Position = new LatLon(pos.Lat, pos.Lon) });
        }

        var cappH12 = new ClearedApproachCommand("H12-Z", "KOAK", false, null, null, null, null, null, null, null, null);
        Assert.True(ApproachCommandHandler.TryClearedApproach(cappH12, aircraft, 0).Success, "H12-Z deferred");
        Assert.Equal("H12-Z", aircraft.Approach.PendingClearance!.Clearance.ApproachId);
        Assert.Equal("HIRMO", aircraft.Approach.PendingClearance.ConnectingFix);

        int hirmoIdx = aircraft.Targets.NavigationRoute.ToList().FindIndex(t => t.Name == "HIRMO");
        var h12Tail = aircraft.Targets.NavigationRoute.Skip(hirmoIdx + 1).Select(t => t.Name).ToList();
        Assert.NotEmpty(h12Tail);

        var eapp = new ExpectApproachCommand("I30", null);
        Assert.True(CommandDispatcher.Dispatch(eapp, aircraft, TestDispatch.Context(Random.Shared)).Success);
        aircraft.Procedure.SetDestinationRunway("30", fromStar: false);

        int allxxIdxBeforeH30 = aircraft.Targets.NavigationRoute.ToList().FindIndex(t => t.Name == "ALLXX");
        Assert.True(allxxIdxBeforeH30 >= 0);
        foreach (NavigationTarget staleTarget in aircraft.Targets.NavigationRoute.Skip(hirmoIdx + 1).ToList())
        {
            aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = staleTarget.Name, Position = staleTarget.Position });
        }

        var cappH30 = new ClearedApproachCommand("H30-Z", "KOAK", false, null, null, null, null, null, null, null, null);
        Assert.True(ApproachCommandHandler.TryClearedApproach(cappH30, aircraft, 0).Success, "H30-Z deferred");
        Assert.Equal("H30-Z", aircraft.Approach.PendingClearance!.Clearance.ApproachId);
        Assert.Equal("ALLXX", aircraft.Approach.PendingClearance.ConnectingFix);

        AircraftState reference = MakeAircraft(destination: "KOAK", destinationRunway: "30", heading: 280, lat: 37.75, lon: -122.35);
        foreach (string? name in new[] { "WEBRR", "BOYYS", "HOPTA", "ALLXX" })
        {
            (double Lat, double Lon) pos = navDb.GetFixPosition(name)!.Value;
            reference.Targets.NavigationRoute.Add(new NavigationTarget { Name = name, Position = new LatLon(pos.Lat, pos.Lon) });
        }

        Assert.True(ApproachCommandHandler.TryClearedApproach(cappH30, reference, 0).Success);
        var expectedTail = reference
            .Targets.NavigationRoute.Skip(reference.Targets.NavigationRoute.ToList().FindIndex(t => t.Name == "ALLXX") + 1)
            .Select(t => t.Name)
            .ToList();
        var actualTail = aircraft.Targets.NavigationRoute.Skip(allxxIdxBeforeH30 + 1).Select(t => t.Name).ToList();
        Assert.Equal(expectedTail, actualTail);
    }

    [Fact]
    public void Capp_SecondDeferred_RemovesInjectedStaleTailAfterConnectingFix()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        (double Lat, double Lon)? hirmoPos = navDb.GetFixPosition("HIRMO");
        if (hirmoPos is null || navDb.GetApproach("KOAK", "H12-Z") is null)
        {
            output.WriteLine("KOAK H12-Z / HIRMO not available, skipping");
            return;
        }

        AircraftState aircraft = MakeAircraft(destination: "KOAK", destinationRunway: "12", heading: 320, lat: 37.5, lon: -121.8);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "HIRMO", Position = new LatLon(hirmoPos.Value.Lat, hirmoPos.Value.Lon) });

        var first = new ClearedApproachCommand("H12-Z", "KOAK", false, null, null, null, null, null, null, null, null);
        Assert.True(ApproachCommandHandler.TryClearedApproach(first, aircraft, 0).Success);

        aircraft.Targets.NavigationRoute.Add(
            new NavigationTarget { Name = "STALE_TAIL", Position = new LatLon(hirmoPos.Value.Lat + 0.01, hirmoPos.Value.Lon) }
        );

        var second = new ClearedApproachCommand("H12-Z", "KOAK", false, null, null, null, null, null, null, null, null);
        Assert.True(ApproachCommandHandler.TryClearedApproach(second, aircraft, 0).Success);
        Assert.Equal("HIRMO", aircraft.Approach.PendingClearance?.ConnectingFix);

        var names = aircraft.Targets.NavigationRoute.Select(t => t.Name).ToList();
        Assert.DoesNotContain("STALE_TAIL", names);
        int hirmoIdx = names.IndexOf("HIRMO");
        Assert.True(hirmoIdx >= 0);
        Assert.True(names.Count > hirmoIdx + 1, "Expected a fresh approach tail after HIRMO");
    }

    [Fact]
    public void Capp_ImmediateAfterDeferred_ClearsPendingClearance()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        (double Lat, double Lon)? hirmoPos = navDb.GetFixPosition("HIRMO");
        if (hirmoPos is null || navDb.GetApproach("KOAK", "H12-Z") is null)
        {
            return;
        }

        AircraftState aircraft = MakeAircraft(destination: "KOAK", destinationRunway: "12", heading: 320, lat: 37.5, lon: -121.8);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "HIRMO", Position = new LatLon(hirmoPos.Value.Lat, hirmoPos.Value.Lon) });

        var deferred = new ClearedApproachCommand("H12-Z", "KOAK", false, null, null, null, null, null, null, null, null);
        Assert.True(ApproachCommandHandler.TryClearedApproach(deferred, aircraft, 0).Success);
        Assert.NotNull(aircraft.Approach.PendingClearance);

        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(320);
        var immediate = new ClearedApproachCommand("H12-Z", "KOAK", false, null, null, null, null, null, null, null, null);
        Assert.True(ApproachCommandHandler.TryClearedApproach(immediate, aircraft, 0).Success);

        Assert.Null(aircraft.Approach.PendingClearance);
        Assert.NotNull(aircraft.Phases);
    }

    [Fact]
    public void Capp_OnAssignedHeading_ActivatesImmediately()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KOAK", "H12-Z");
        if (procedure is null)
        {
            output.WriteLine("H12-Z not found at KOAK, skipping");
            return;
        }

        (double Lat, double Lon)? hirmoPos = navDb.GetFixPosition("HIRMO");
        Assert.NotNull(hirmoPos);

        // Aircraft on assigned heading with HIRMO in nav route
        AircraftState aircraft = MakeAircraft(
            route: "KBUR.OROSZ2.COREZ..RGOOD.EMZOH4.KOAK",
            destination: "KOAK",
            destinationRunway: "12",
            heading: 320,
            lat: 37.5,
            lon: -121.8
        );
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(320);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "HIRMO", Position = new LatLon(hirmoPos.Value.Lat, hirmoPos.Value.Lon) });

        var cmd = new ClearedApproachCommand("H12-Z", "KOAK", false, null, null, null, null, null, null, null, null);
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        Assert.True(result.Success, result.Message);
        // On assigned heading → immediate activation via intercept
        Assert.NotNull(aircraft.Phases);
        Assert.Null(aircraft.Approach.PendingClearance);
    }

    [Fact]
    public void Capp_WithAtConnectingFix_DefersLikeBareCapp()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KOAK", "H12-Z");
        if (procedure is null)
        {
            output.WriteLine("H12-Z not found at KOAK, skipping");
            return;
        }

        (double Lat, double Lon)? hirmoPos = navDb.GetFixPosition("HIRMO");
        Assert.NotNull(hirmoPos);

        AircraftState aircraft = MakeAircraft(
            route: "KBUR.OROSZ2.COREZ..RGOOD.EMZOH4.KOAK",
            destination: "KOAK",
            destinationRunway: "12",
            heading: 320,
            lat: 37.5,
            lon: -121.8
        );
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "HIRMO", Position = new LatLon(hirmoPos.Value.Lat, hirmoPos.Value.Lon) });

        // AT HIRMO CAPP H12-Z — AT fix matches the connecting fix in the nav route,
        // so it defers just like a bare CAPP (the AT is redundant).
        var cmd = new ClearedApproachCommand("H12-Z", "KOAK", false, "HIRMO", hirmoPos.Value.Lat, hirmoPos.Value.Lon, null, null, null, null, null);
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        Assert.True(result.Success, result.Message);
        // AT fix matches connecting fix → deferred, same as bare CAPP
        Assert.Null(aircraft.Phases);
        Assert.NotNull(aircraft.Approach.PendingClearance);
        Assert.Equal("H12-Z", aircraft.Approach.PendingClearance.Clearance.ApproachId);
    }

    [Fact]
    public void Capp_WithDctFix_ActivatesImmediately()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KOAK", "H12-Z");
        if (procedure is null)
        {
            output.WriteLine("H12-Z not found at KOAK, skipping");
            return;
        }

        (double Lat, double Lon)? hirmoPos = navDb.GetFixPosition("HIRMO");
        Assert.NotNull(hirmoPos);

        AircraftState aircraft = MakeAircraft(
            route: "KBUR.OROSZ2.COREZ..RGOOD.EMZOH4.KOAK",
            destination: "KOAK",
            destinationRunway: "12",
            heading: 320,
            lat: 37.5,
            lon: -121.8
        );
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "HIRMO", Position = new LatLon(hirmoPos.Value.Lat, hirmoPos.Value.Lon) });

        // DCT HIRMO CAPP → immediate (DCT implies leaving the STAR route)
        var cmd = new ClearedApproachCommand("H12-Z", "KOAK", false, null, null, null, "HIRMO", hirmoPos.Value.Lat, hirmoPos.Value.Lon, null, null);
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);
        Assert.Null(aircraft.Approach.PendingClearance);
    }

    [Fact]
    public void PendingApproach_ActivatesWhenRouteEmpties()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KOAK", "H12-Z");
        if (procedure is null)
        {
            output.WriteLine("H12-Z not found at KOAK, skipping");
            return;
        }

        RunwayInfo? runway = navDb.GetRunway("KOAK", "12");
        Assert.NotNull(runway);

        var clearance = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "H12-Z",
            AirportCode = "KOAK",
            RunwayId = "12",
            FinalApproachCourse = runway.TrueHeading,
            Procedure = procedure,
        };

        AircraftState aircraft = MakeAircraft(destination: "KOAK", heading: 120, lat: 37.73, lon: -122.22);
        aircraft.Approach.PendingClearance = new PendingApproachInfo
        {
            Clearance = clearance,
            AssignedRunway = runway,
            ConnectingFix = null,
        };

        // Simulate route emptying by calling Update with an empty route
        Assert.Empty(aircraft.Targets.NavigationRoute);
        FlightPhysics.Update(aircraft, 1.0);

        // Pending approach should be activated
        Assert.Null(aircraft.Approach.PendingClearance);
        Assert.NotNull(aircraft.Phases);
        Assert.Equal("H12-Z", aircraft.Phases.ActiveApproach?.ApproachId);

        // Should have FinalApproachPhase + LandingPhase
        var phaseTypes = aircraft.Phases.Phases.Select(p => p.GetType().Name).ToList();
        output.WriteLine($"Phases: {string.Join(" → ", phaseTypes)}");
        Assert.Contains("FinalApproachPhase", phaseTypes);
        Assert.Contains("LandingPhase", phaseTypes);
    }

    [Fact]
    public void SelectBestTransition_RouteContainsTransitionIaf_ReturnsTransition()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        // SFO I19L has the UPEND transition. An aircraft with UPEND in its route
        // (not in NavigationRoute — already consumed) should match that transition.
        CifpApproachProcedure? procedure = navDb.GetApproach("KSFO", "I19L");
        Assert.NotNull(procedure);
        Assert.True(procedure.Transitions.ContainsKey("UPEND"), "I19L should have UPEND transition");

        CifpTransition upendTransition = procedure.Transitions["UPEND"];
        var legNames = upendTransition.Legs.Where(l => !string.IsNullOrEmpty(l.FixIdentifier)).Select(l => l.FixIdentifier).ToList();
        output.WriteLine($"UPEND transition legs: {string.Join(" → ", legNames)}");

        // Aircraft route includes UPEND — should match UPEND transition
        AircraftState aircraft = MakeAircraft(route: "SJC V334 UPEND");

        CifpTransition? result = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);

        Assert.NotNull(result);
        Assert.Equal("UPEND", result.Name);
    }

    [Fact]
    public void SelectBestTransition_EmptyRouteNoNavRoute_FallsBackToNearestAhead()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        // SFO I19L with UPEND transition. Aircraft with no route and no NavRoute,
        // heading roughly toward UPEND — fallback should pick nearest transition IAF ahead.
        CifpApproachProcedure? procedure = navDb.GetApproach("KSFO", "I19L");
        Assert.NotNull(procedure);

        // Position northeast of SFO, heading southwest — UPEND should be roughly ahead
        AircraftState aircraft = MakeAircraft(route: "", heading: 250, lat: 38.0, lon: -122.0);

        CifpTransition? result = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);

        // Should find some transition via fallback (UPEND is the only one and should be ahead)
        output.WriteLine($"Selected: {result?.Name ?? "(none)"}");
        Assert.NotNull(result);
    }

    [Fact]
    public void SelectBestTransition_NoNavDb_NoRouteMatch_ReturnsNull()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KSFO", "I19L");
        Assert.NotNull(procedure);

        AircraftState aircraft = MakeAircraft(route: "");

        // No navDb passed → fallback can't run, no route match → null
        CifpTransition? result = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);

        Assert.Null(result);
    }

    // --- GetApproachFixNames ---

    [Fact]
    public void GetApproachFixNames_IncludesTransitionAndCommonFixes()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KSFO", "I19L");
        Assert.NotNull(procedure);

        IReadOnlyList<string> names = ApproachCommandHandler.GetApproachFixNames(procedure);

        output.WriteLine($"Fix names ({names.Count}): {string.Join(", ", names)}");

        // Should include UPEND transition fixes
        Assert.Contains("UPEND", names);

        // Should include common leg fixes (before MAP)
        var commonFixNames = procedure
            .CommonLegs.Where(l => !string.IsNullOrEmpty(l.FixIdentifier) && l.FixRole != CifpFixRole.MAP)
            .Select(l => l.FixIdentifier)
            .ToList();
        foreach (string? fix in commonFixNames)
        {
            Assert.Contains(fix, names);
        }

        // MAP (RW19L) should be excluded
        CifpLeg? map = procedure.CommonLegs.FirstOrDefault(l => l.FixRole == CifpFixRole.MAP);
        if (map is not null && !string.IsNullOrEmpty(map.FixIdentifier))
        {
            Assert.DoesNotContain(map.FixIdentifier, names);
        }
    }

    [Fact]
    public void GetApproachFixNames_WithoutTransitions_ReturnsCommonOnly()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        IReadOnlyList<CifpApproachProcedure> approaches = navDb.GetApproaches("KSFO");
        CifpApproachProcedure? procedure = approaches.FirstOrDefault(a => a.Transitions.Count == 0);
        if (procedure is null)
        {
            output.WriteLine("No SFO approach without transitions, skipping");
            return;
        }

        output.WriteLine($"Using {procedure.ApproachId}");

        IReadOnlyList<string> names = ApproachCommandHandler.GetApproachFixNames(procedure);

        output.WriteLine($"Fix names ({names.Count}): {string.Join(", ", names)}");
        Assert.True(names.Count > 0, "Should have at least one common leg fix");
    }

    [Fact]
    public void GetApproachFixNames_NoDuplicates()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KSFO", "I19L");
        Assert.NotNull(procedure);

        IReadOnlyList<string> names = ApproachCommandHandler.GetApproachFixNames(procedure);

        // Every fix name should appear exactly once (boundary fix dedup)
        var duplicates = names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();

        Assert.Empty(duplicates);
    }

    // --- CAPP with transition ---

    [Fact]
    public void Capp_WithTransitionIafInRoute_BuildsFullFixSequence()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpApproachProcedure? procedure = navDb.GetApproach("KSFO", "I19L");
        Assert.NotNull(procedure);

        // Aircraft with UPEND in route → should select UPEND transition
        AircraftState aircraft = MakeAircraft(route: "SJC V334 UPEND", destinationRunway: "19L", heading: 320, lat: 37.5, lon: -122.1);
        var cmd = new ClearedApproachCommand("I19L", "KSFO", false, null, null, null, null, null, null, null, null);

        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        output.WriteLine($"CAPP result: {result.Success} — {result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);

        ApproachNavigationPhase? navPhase = aircraft.Phases.Phases.OfType<ApproachNavigationPhase>().FirstOrDefault();
        Assert.NotNull(navPhase);

        var fixNames = navPhase.Fixes.Select(f => f.Name).ToList();
        output.WriteLine($"Approach fixes: {string.Join(" → ", fixNames)}");

        // Should include UPEND (from transition)
        Assert.Contains("UPEND", fixNames);

        // Boundary fix should not be duplicated
        CifpTransition upendTransition = procedure.Transitions["UPEND"];
        string? lastTransitionFix = upendTransition.Legs.LastOrDefault(l => !string.IsNullOrEmpty(l.FixIdentifier))?.FixIdentifier;
        string? firstCommonFix = procedure.CommonLegs.FirstOrDefault(l => !string.IsNullOrEmpty(l.FixIdentifier))?.FixIdentifier;
        if (
            lastTransitionFix is not null
            && firstCommonFix is not null
            && lastTransitionFix.Equals(firstCommonFix, StringComparison.OrdinalIgnoreCase)
        )
        {
            int count = fixNames.Count(n => n.Equals(lastTransitionFix, StringComparison.OrdinalIgnoreCase));
            output.WriteLine($"Boundary fix '{lastTransitionFix}' appears {count} time(s)");
            Assert.Equal(1, count);
        }
    }

    /// <summary>
    /// "Approach clearances or climb via/descend via clearances cancel any previously assigned speeds" (7110.65
    /// §5-7-1.d). A target the aircraft is still carrying only because 14 CFR 91.117 held it short of it is one of those
    /// assignments, so the clearance takes it with the rest instead of leaving it to bite when the cap lifts.
    /// </summary>
    [Fact]
    public void Capp_ClearsASpeedTargetTheRegulatoryCapHeldTheAircraftShortOf()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        AircraftState aircraft = MakeAircraft(route: "SJC V334 UPEND", destinationRunway: "19L", heading: 320, lat: 37.5, lon: -122.1);
        // Below 10,000 ft on an assignment above 91.117(a)'s 250 kt: physics flies the cap and the assignment stands.
        aircraft.Altitude = 6000;
        aircraft.IndicatedAirspeed = 250;
        aircraft.Targets.TargetSpeed = 280;
        aircraft.Targets.HasExplicitSpeedCommand = true;
        var cmd = new ClearedApproachCommand("I19L", "KSFO", false, null, null, null, null, null, null, null, null);

        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        output.WriteLine(
            $"CAPP result: {result.Success} — {result.Message}; target "
                + $"{aircraft.Targets.TargetSpeed?.ToString("F0", CultureInfo.InvariantCulture) ?? "(none)"}"
        );
        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.Targets.TargetSpeed);
    }

    // --- ProgrammedFixResolver with STAR runway transitions ---

    [Fact]
    public void ProgrammedFixResolver_WithStarAndRunway_IncludesRunwayTransitionFixes()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        // ALWYS3 at KSFO should have runway transitions (e.g. RW19L/RW19B with fixes like BERKS)
        CifpStarProcedure? star = navDb.GetStar("KSFO", "ALWYS3");
        if (star is null)
        {
            output.WriteLine("ALWYS3 not found at KSFO, skipping");
            return;
        }

        output.WriteLine($"ALWYS3 runway transitions: {string.Join(", ", star.RunwayTransitions.Keys)}");

        // Find a runway transition that has fixes
        KeyValuePair<string, CifpTransition> rwyTransition = star.RunwayTransitions.FirstOrDefault(t =>
            t.Value.Legs.Any(l => !string.IsNullOrEmpty(l.FixIdentifier))
        );
        if (rwyTransition.Value is null)
        {
            output.WriteLine("No runway transition with fixes, skipping");
            return;
        }

        string rwyId = rwyTransition.Key.Replace("RW", "");
        output.WriteLine($"Testing runway transition {rwyTransition.Key} (runway {rwyId})");

        var expectedFixes = rwyTransition.Value.Legs.Where(l => !string.IsNullOrEmpty(l.FixIdentifier)).Select(l => l.FixIdentifier).ToList();
        output.WriteLine($"Expected fixes: {string.Join(", ", expectedFixes)}");

        HashSet<string> result = ProgrammedFixResolver.Resolve("ALWYS3", null, "KSFO", null, null, "ALWYS3", rwyId);

        foreach (string? fix in expectedFixes)
        {
            Assert.Contains(fix, result);
        }
    }

    [Fact]
    public void ProgrammedFixResolver_WithStarNoRunway_DoesNotExpandRunwayTransition()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpStarProcedure? star = navDb.GetStar("KSFO", "ALWYS3");
        if (star is null)
        {
            output.WriteLine("ALWYS3 not found at KSFO, skipping");
            return;
        }

        // Find a fix that only appears in a CIFP runway transition
        // (not in CIFP common legs AND not in the NavData body which is used for route expansion)
        var commonFixNames = star
            .CommonLegs.Where(l => !string.IsNullOrEmpty(l.FixIdentifier))
            .Select(l => l.FixIdentifier)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // NavData body fixes are always included via route expansion, so exclude them too
        IReadOnlyList<string>? navDataBody = navDb.GetStarBody("ALWYS3");
        HashSet<string> navDataBodySet = navDataBody is not null
            ? new HashSet<string>(navDataBody, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? rwyOnlyFix = null;
        foreach (CifpTransition transition in star.RunwayTransitions.Values)
        {
            foreach (CifpLeg leg in transition.Legs)
            {
                if (
                    !string.IsNullOrEmpty(leg.FixIdentifier)
                    && !commonFixNames.Contains(leg.FixIdentifier)
                    && !navDataBodySet.Contains(leg.FixIdentifier)
                )
                {
                    rwyOnlyFix = leg.FixIdentifier;
                    break;
                }
            }

            if (rwyOnlyFix is not null)
            {
                break;
            }
        }

        if (rwyOnlyFix is null)
        {
            output.WriteLine("No runway-transition-only fix found (all fixes also in NavData body or CIFP common legs), skipping");
            return;
        }

        output.WriteLine($"Runway-transition-only fix: {rwyOnlyFix}");

        // Without a runway, runway transitions should NOT be expanded
        HashSet<string> result = ProgrammedFixResolver.Resolve("ALWYS3", null, "KSFO", null, null, "ALWYS3", null);

        Assert.DoesNotContain(rwyOnlyFix, result);
    }

    [Fact]
    public void ProgrammedFixResolver_DeriveRunwayFromExpectedApproach()
    {
        NavigationDatabase? navDb = GetNavDb();
        if (navDb is null)
        {
            return;
        }

        CifpStarProcedure? star = navDb.GetStar("KSFO", "ALWYS3");
        if (star is null)
        {
            output.WriteLine("ALWYS3 not found at KSFO, skipping");
            return;
        }

        // Find a runway transition and a corresponding approach
        foreach ((string? rwyKey, CifpTransition? transition) in star.RunwayTransitions)
        {
            string rwyId = rwyKey.Replace("RW", "");
            var rwyFixes = transition.Legs.Where(l => !string.IsNullOrEmpty(l.FixIdentifier)).Select(l => l.FixIdentifier).ToList();

            if (rwyFixes.Count == 0)
            {
                continue;
            }

            // Find an approach for this runway
            IReadOnlyList<CifpApproachProcedure> approaches = navDb.GetApproaches("KSFO");
            CifpApproachProcedure? approach = approaches.FirstOrDefault(a => a.Runway == rwyId);
            if (approach is null)
            {
                continue;
            }

            output.WriteLine($"STAR runway transition {rwyKey}, approach {approach.ApproachId}");
            output.WriteLine($"Runway transition fixes: {string.Join(", ", rwyFixes)}");

            // No explicit destinationRunway, but expectedApproach should derive it
            HashSet<string> result = ProgrammedFixResolver.Resolve(null, approach.ApproachId, "KSFO", null, null, "ALWYS3", null);

            // Should include runway transition fixes (derived from expected approach → runway)
            foreach (string? fix in rwyFixes)
            {
                Assert.Contains(fix, result);
            }

            return; // Found and tested one case
        }

        output.WriteLine("No matching STAR runway transition + approach found, skipping");
    }
}
