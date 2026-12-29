using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

public class PatternCommandHandlerTests
{
    public PatternCommandHandlerTests()
    {
        TestVnasData.EnsureInitialized();
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static RunwayInfo DefaultRunway() => TestRunwayFactory.Make(designator: "28", heading: 280, elevationFt: 100);

    /// <summary>
    /// The default runway with the low pattern OAK authors on the real 28L — 600 ft AGL. A jet's
    /// AIM 4-3-3.a.2 entry crossing (field + 1,500 ft) then sits 400 ft above the circuit, so the
    /// wrong-side rebuild still has an entry height for the teardrop to shed. At an unauthored field the
    /// turbine TPA is itself the entry height and the crossing drops straight onto the downwind.
    /// </summary>
    private static AirportGroundLayout AuthoredLowPatternLayout() =>
        new()
        {
            AirportId = "KTEST",
            Runways =
            [
                new GroundRunway
                {
                    Name = "28 - 10",
                    Coordinates = [],
                    WidthFt = 150,
                    PatternAltitudeAglFt = 600,
                    PatternSizeNm = null,
                },
            ],
        };

    private static AircraftState MakeAircraft(
        double lat = 37.0,
        double lon = -122.0,
        double altitude = 1100,
        double groundSpeed = 200,
        bool onGround = false
    )
    {
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(280),
            Altitude = altitude,
            IndicatedAirspeed = groundSpeed,
            IsOnGround = onGround,
            FlightPlan = new AircraftFlightPlan { Departure = "TEST" },
            Phases = new PhaseList { AssignedRunway = DefaultRunway() },
        };
        return ac;
    }

    // -------------------------------------------------------------------------
    // TryEnterPattern — wrong-side detection
    // -------------------------------------------------------------------------

    [Fact]
    public void TryEnterPattern_WrongSideDownwind_InsertsMidfieldCrossing()
    {
        RunwayInfo rwy = DefaultRunway();
        // Left pattern: crosswind heading = 280-90 = 190. Pattern is south of runway.
        // Put aircraft NORTH of threshold (wrong side for left pattern).
        (double northLat, double northLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, new TrueHeading(10.0), 2.0);
        AircraftState ac = MakeAircraft(lat: northLat, lon: northLon, altitude: 1500);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        Assert.Contains("crossing midfield", result.Message!);
        // Should have a MidfieldCrossingPhase in the phase list
        Assert.Contains(ac.Phases!.Phases, p => p is MidfieldCrossingPhase);
    }

    [Fact]
    public void TryEnterPattern_CorrectSide_NoMidfieldCrossing()
    {
        RunwayInfo rwy = DefaultRunway();
        // Left pattern south of runway. Put aircraft south.
        (double southLat, double southLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, new TrueHeading(190.0), 2.0);
        AircraftState ac = MakeAircraft(lat: southLat, lon: southLon, altitude: 1500);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        Assert.DoesNotContain("crossing midfield", result.Message!);
        Assert.DoesNotContain(ac.Phases!.Phases, p => p is MidfieldCrossingPhase);
    }

    [Fact]
    public void TryEnterPattern_WrongSideBase_InsertsMidfieldCrossing()
    {
        RunwayInfo rwy = DefaultRunway();
        (double northLat, double northLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, new TrueHeading(10.0), 2.0);
        AircraftState ac = MakeAircraft(lat: northLat, lon: northLon, altitude: 1500);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        Assert.Contains(ac.Phases!.Phases, p => p is MidfieldCrossingPhase);
    }

    // -------------------------------------------------------------------------
    // TryEnterPattern — PatternEntryPhase for far aircraft
    // -------------------------------------------------------------------------

    [Fact]
    public void TryEnterPattern_FarAircraft_InsertsPatternEntryPhase()
    {
        RunwayInfo rwy = DefaultRunway();
        // Place aircraft far south (correct side for left pattern, but >1nm from entry point)
        (double farLat, double farLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, new TrueHeading(190.0), 10.0);
        AircraftState ac = MakeAircraft(lat: farLat, lon: farLon, altitude: 3000);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        Assert.Contains(ac.Phases!.Phases, p => p is PatternEntryPhase);
    }

    [Fact]
    public void TryEnterPattern_CloseAircraft_SkipsPatternEntryPhase()
    {
        RunwayInfo rwy = DefaultRunway();
        // Place aircraft very close to the downwind abeam point
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        AircraftState ac = MakeAircraft(lat: wp.DownwindAbeamLat, lon: wp.DownwindAbeamLon, altitude: wp.PatternAltitude);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        Assert.DoesNotContain(ac.Phases!.Phases, p => p is PatternEntryPhase);
    }

    // -------------------------------------------------------------------------
    // TryEnterPattern — no assigned runway
    // -------------------------------------------------------------------------

    [Fact]
    public void TryEnterPattern_NoRunway_Fails()
    {
        AircraftState ac = MakeAircraft();
        ac.Phases = new PhaseList(); // no runway

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("No assigned runway", result.Message!);
    }

    // -------------------------------------------------------------------------
    // TryExtendPattern
    // -------------------------------------------------------------------------

    [Fact]
    public void TryExtendPattern_OnDownwind_SetsExtended()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var downwind = new DownwindPhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(downwind);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryExtendPattern(ac, requestedLeg: null, activeRunways: ActiveRunways.Empty, groundLayout: null);

        Assert.True(result.Success);
        Assert.True(downwind.IsExtended);
    }

    [Fact]
    public void TryExtendPattern_OnUpwind_SetsExtended()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var upwind = new UpwindPhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(upwind);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryExtendPattern(ac, requestedLeg: null, activeRunways: ActiveRunways.Empty, groundLayout: null);

        Assert.True(result.Success);
        Assert.True(upwind.IsExtended);
    }

    [Fact]
    public void TryExtendPattern_OnCrosswind_SetsExtended()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var crosswind = new CrosswindPhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(crosswind);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryExtendPattern(ac, requestedLeg: null, activeRunways: ActiveRunways.Empty, groundLayout: null);

        Assert.True(result.Success);
        Assert.True(crosswind.IsExtended);
    }

    [Fact]
    public void TryExtendPattern_OnBase_Fails()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new BasePhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryExtendPattern(ac, requestedLeg: null, activeRunways: ActiveRunways.Empty, groundLayout: null);

        Assert.False(result.Success);
        Assert.Contains("base", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryExtendPattern_NotInPattern_Fails()
    {
        AircraftState ac = MakeAircraft();
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new InitialClimbPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryExtendPattern(ac, requestedLeg: null, activeRunways: ActiveRunways.Empty, groundLayout: null);

        Assert.False(result.Success);
    }

    // -------------------------------------------------------------------------
    // TryExtendPattern — leg argument (rollback + same-leg + reject)
    // -------------------------------------------------------------------------

    private static AircraftState MakeAircraftOnLeg<TPhase>(out TPhase phase)
        where TPhase : Phase, new()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        phase = new TPhase();
        // All four pattern phases expose Waypoints — set it via reflection-free property dispatch.
        switch (phase)
        {
            case UpwindPhase up:
                up.Waypoints = wp;
                break;
            case CrosswindPhase cw:
                cw.Waypoints = wp;
                break;
            case DownwindPhase dw:
                dw.Waypoints = wp;
                break;
            case BasePhase bp:
                bp.Waypoints = wp;
                break;
        }
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(phase);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    /// <summary>
    /// Build a full pattern circuit (entry leg active, the rest pending) so future-leg
    /// pre-arm can be exercised against the pending Crosswind/Downwind phases that
    /// PatternBuilder.BuildCircuit queues up front in production.
    /// </summary>
    private static AircraftState MakeAircraftWithCircuit(PatternEntryLeg entryLeg, out PhaseList phases) =>
        MakeAircraftWithCircuit(entryLeg, DefaultRunway(), out phases);

    /// <summary>
    /// The same circuit on a supplied runway, so a test can use a real navdata runway instead of the
    /// synthetic DefaultRunway().
    /// </summary>
    private static AircraftState MakeAircraftWithCircuit(PatternEntryLeg entryLeg, RunwayInfo runway, out PhaseList phases)
    {
        AircraftState ac = MakeAircraft();
        List<Phase> circuit = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = runway,
                Category = AircraftCategory.Jet,
                AircraftType = "",
                WindSpeedKt = 0,
                Direction = PatternDirection.Left,
                EntryLeg = entryLeg,
                TouchAndGo = true,
                FinalDistanceNm = null,
                PatternSizeNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = runway };
        foreach (Phase p in circuit)
        {
            ac.Phases.Add(p);
        }
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        phases = ac.Phases;
        return ac;
    }

    [Fact]
    public void TryExtendPattern_LegMatchesCurrent_SetsExtendedOnCurrent()
    {
        AircraftState ac = MakeAircraftOnLeg<UpwindPhase>(out UpwindPhase? upwind);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Upwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.True(upwind.IsExtended);
        // Same-leg path must NOT rebuild — the original phase instance stays current.
        Assert.Same(upwind, ac.Phases!.CurrentPhase);
    }

    [Fact]
    public void TryExtendPattern_RollbackUpwindFromCrosswind_RebuildsCircuit()
    {
        AircraftState ac = MakeAircraftOnLeg<CrosswindPhase>(out CrosswindPhase? crosswind);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Upwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.IsType<UpwindPhase>(ac.Phases!.CurrentPhase);
        var newUpwind = (UpwindPhase)ac.Phases.CurrentPhase!;
        Assert.True(newUpwind.IsExtended);
        Assert.NotSame(crosswind, ac.Phases.CurrentPhase);
    }

    [Fact]
    public void TryExtendPattern_RollbackCrosswindFromDownwind_RebuildsCircuit()
    {
        AircraftState ac = MakeAircraftOnLeg<DownwindPhase>(out _);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Crosswind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.IsType<CrosswindPhase>(ac.Phases!.CurrentPhase);
        Assert.True(((CrosswindPhase)ac.Phases.CurrentPhase!).IsExtended);
    }

    [Fact]
    public void TryExtendPattern_RollbackDownwindFromBase_RebuildsCircuit()
    {
        AircraftState ac = MakeAircraftOnLeg<BasePhase>(out _);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Downwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.IsType<DownwindPhase>(ac.Phases!.CurrentPhase);
        Assert.True(((DownwindPhase)ac.Phases.CurrentPhase!).IsExtended);
    }

    [Fact]
    public void TryExtendPattern_RollbackTwoLegs_Rejected()
    {
        AircraftState ac = MakeAircraftOnLeg<DownwindPhase>(out _);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Upwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.False(result.Success);
        Assert.Contains("roll back", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryExtendPattern_FutureCrosswindFromUpwind_PreArmsPendingCrosswind()
    {
        AircraftState ac = MakeAircraftWithCircuit(PatternEntryLeg.Upwind, out PhaseList? phases);
        Assert.IsType<UpwindPhase>(phases.CurrentPhase);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Crosswind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        // Pre-arm must NOT clear the leg the aircraft is currently flying.
        Assert.IsType<UpwindPhase>(phases.CurrentPhase);
        Assert.True(phases.Phases.OfType<CrosswindPhase>().First().IsExtended);
    }

    [Fact]
    public void TryExtendPattern_FutureDownwindFromUpwind_PreArmsPendingDownwind()
    {
        AircraftState ac = MakeAircraftWithCircuit(PatternEntryLeg.Upwind, out PhaseList? phases);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Downwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.IsType<UpwindPhase>(phases.CurrentPhase);
        Assert.True(phases.Phases.OfType<DownwindPhase>().First().IsExtended);
        // Only the requested leg is armed — the intervening crosswind is untouched.
        Assert.False(phases.Phases.OfType<CrosswindPhase>().First().IsExtended);
    }

    [Fact]
    public void TryExtendPattern_FutureDownwindFromCrosswind_PreArmsPendingDownwind()
    {
        AircraftState ac = MakeAircraftWithCircuit(PatternEntryLeg.Crosswind, out PhaseList? phases);
        Assert.IsType<CrosswindPhase>(phases.CurrentPhase);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Downwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.IsType<CrosswindPhase>(phases.CurrentPhase);
        Assert.True(phases.Phases.OfType<DownwindPhase>().First().IsExtended);
    }

    [Fact]
    public void TryExtendPattern_PreArmedDownwind_PersistsToActiveLeg()
    {
        AircraftState ac = MakeAircraftWithCircuit(PatternEntryLeg.Upwind, out PhaseList? phases);
        PatternCommandHandler.TryExtendPattern(ac, PatternEntryLeg.Downwind, activeRunways: ActiveRunways.Empty, groundLayout: null);

        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        phases.AdvanceToNext(ctx); // upwind -> crosswind
        phases.AdvanceToNext(ctx); // crosswind -> downwind

        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases.CurrentPhase);
        Assert.True(downwind.IsExtended);
    }

    [Fact]
    public void TryExtendPattern_FutureLegNoPendingPhase_Rejected()
    {
        // On upwind with only the single leg queued (no circuit behind it) there is
        // nothing to pre-arm, so a future-leg target is rejected.
        AircraftState ac = MakeAircraftOnLeg<UpwindPhase>(out _);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Downwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.False(result.Success);
        Assert.Contains("downwind", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // TryExtendPattern — during pattern entry (after ERD/ERC, before the numbered
    // leg becomes active). Regression for the N34945 bug: EXT issued while still
    // flying the entry leg must arm the queued leg, not reject.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Build a circuit fronted by an active PatternEntryPhase — the state ERD/ERC installs for
    /// a far aircraft: navigating to the entry point with the numbered legs pending behind it.
    /// </summary>
    private static AircraftState MakeAircraftOnPatternEntry(PatternEntryLeg entryLeg, out PhaseList phases)
    {
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy = DefaultRunway();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        List<Phase> circuit = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = rwy,
                Category = AircraftCategory.Jet,
                AircraftType = "",
                WindSpeedKt = 0,
                Direction = PatternDirection.Left,
                EntryLeg = entryLeg,
                TouchAndGo = false,
                FinalDistanceNm = null,
                PatternSizeNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = rwy };
        ac.Phases.Add(
            new PatternEntryPhase
            {
                EntryLat = wp.DownwindAbeamLat,
                EntryLon = wp.DownwindAbeamLon,
                PatternAltitude = wp.PatternAltitude,
                Kind = PatternEntryKind.FortyFive,
            }
        );
        foreach (Phase p in circuit)
        {
            ac.Phases.Add(p);
        }
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        phases = ac.Phases;
        return ac;
    }

    [Fact]
    public void TryExtendPattern_DownwindArgDuringPatternEntry_PreArmsPendingDownwind()
    {
        AircraftState ac = MakeAircraftOnPatternEntry(PatternEntryLeg.Downwind, out PhaseList? phases);
        Assert.IsType<PatternEntryPhase>(phases.CurrentPhase);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Downwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        // Pre-arm must not tear down the entry leg the aircraft is flying.
        Assert.IsType<PatternEntryPhase>(phases.CurrentPhase);
        Assert.True(phases.Phases.OfType<DownwindPhase>().First().IsExtended);
    }

    [Fact]
    public void TryExtendPattern_BareExtDuringDownwindEntry_ExtendsPendingDownwind()
    {
        AircraftState ac = MakeAircraftOnPatternEntry(PatternEntryLeg.Downwind, out PhaseList? phases);

        CommandResult result = PatternCommandHandler.TryExtendPattern(ac, requestedLeg: null, activeRunways: ActiveRunways.Empty, groundLayout: null);

        Assert.True(result.Success);
        Assert.IsType<PatternEntryPhase>(phases.CurrentPhase);
        Assert.True(phases.Phases.OfType<DownwindPhase>().First().IsExtended);
    }

    [Fact]
    public void TryExtendPattern_BareExtDuringCrosswindEntry_ExtendsPendingCrosswind()
    {
        AircraftState ac = MakeAircraftOnPatternEntry(PatternEntryLeg.Crosswind, out PhaseList? phases);

        CommandResult result = PatternCommandHandler.TryExtendPattern(ac, requestedLeg: null, activeRunways: ActiveRunways.Empty, groundLayout: null);

        Assert.True(result.Success);
        Assert.IsType<PatternEntryPhase>(phases.CurrentPhase);
        // Bare EXT extends the leg the entry leads into (crosswind), not the later downwind.
        Assert.True(phases.Phases.OfType<CrosswindPhase>().First().IsExtended);
        Assert.False(phases.Phases.OfType<DownwindPhase>().First().IsExtended);
    }

    [Fact]
    public void TryExtendPattern_CrosswindArgDuringDownwindEntry_Rejected()
    {
        // ERD-style entry: no crosswind leg in the queue, so EXT CROSSWIND has nothing to arm.
        AircraftState ac = MakeAircraftOnPatternEntry(PatternEntryLeg.Downwind, out _);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Crosswind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.False(result.Success);
        Assert.Contains("crosswind", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryExtendPattern_PatternEntryPreArm_PersistsToActiveDownwind()
    {
        AircraftState ac = MakeAircraftOnPatternEntry(PatternEntryLeg.Downwind, out PhaseList? phases);
        PatternCommandHandler.TryExtendPattern(ac, PatternEntryLeg.Downwind, activeRunways: ActiveRunways.Empty, groundLayout: null);

        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        phases.AdvanceToNext(ctx); // pattern entry -> downwind

        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases.CurrentPhase);
        Assert.True(downwind.IsExtended);
    }

    [Fact]
    public void TryExtendPattern_BaseLegArgument_Rejected()
    {
        AircraftState ac = MakeAircraftOnLeg<BasePhase>(out _);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Base,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.False(result.Success);
        Assert.Contains("base", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryExtendPattern_FinalLegArgument_Rejected()
    {
        AircraftState ac = MakeAircraftOnLeg<DownwindPhase>(out _);

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Final,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.False(result.Success);
        Assert.Contains("final", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryExtendPattern_Rollback_PreservesTouchAndGoIntent()
    {
        // Touch-and-go cycling pattern (TrafficDirection set) must rebuild with
        // a TouchAndGoPhase, not a LandingPhase, so the aircraft keeps cycling
        // after the extended leg + subsequent turn / approach.
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy = DefaultRunway();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = rwy, TrafficDirection = PatternDirection.Left };
        ac.Pattern.TrafficDirection = PatternDirection.Left;
        ac.Phases.Add(new CrosswindPhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Upwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.Contains(ac.Phases!.Phases, p => p is Yaat.Sim.Phases.Tower.TouchAndGoPhase);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is Yaat.Sim.Phases.Tower.LandingPhase);
    }

    [Fact]
    public void TryExtendPattern_Rollback_PreservesPatternSizeOverride()
    {
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy = DefaultRunway();
        ac.Pattern.SizeOverrideNm = 2.5;
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = 2.5,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = rwy, TrafficDirection = PatternDirection.Left };
        ac.Pattern.TrafficDirection = PatternDirection.Left;
        ac.Phases.Add(new CrosswindPhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Upwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        UpwindPhase newUpwind = Assert.IsType<UpwindPhase>(ac.Phases!.CurrentPhase);
        // Pattern altitude is computed from runway elevation + AGL; the size override
        // affects PatternSizeNm which propagates to the downwind abeam offset. Verify
        // the rebuilt waypoints reflect the same authored size by recomputing and
        // comparing the downwind offset.
        PatternWaypoints expectedWp = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = 2.5,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        Assert.Equal(expectedWp.DownwindAbeamLat, newUpwind.Waypoints!.DownwindAbeamLat, precision: 4);
        Assert.Equal(expectedWp.DownwindAbeamLon, newUpwind.Waypoints!.DownwindAbeamLon, precision: 4);
    }

    [Fact]
    public void TryExtendPattern_RollbackFromCrosswind_PreservesPatternDirection()
    {
        // Right pattern aircraft on crosswind, rolling back to upwind: the new
        // UpwindPhase must keep right-traffic geometry (CrosswindHeading derived
        // for a right turn off the runway).
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy = DefaultRunway();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Jet, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var crosswind = new CrosswindPhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = rwy, TrafficDirection = PatternDirection.Right };
        ac.Pattern.TrafficDirection = PatternDirection.Right;
        ac.Phases.Add(crosswind);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryExtendPattern(
            ac,
            PatternEntryLeg.Upwind,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        UpwindPhase newUpwind = Assert.IsType<UpwindPhase>(ac.Phases!.CurrentPhase);
        Assert.Equal(PatternDirection.Right, newUpwind.Waypoints!.Direction);
    }

    // -------------------------------------------------------------------------
    // TryPatternTurnBase
    // -------------------------------------------------------------------------

    [Fact]
    public void TryPatternTurnBase_OnDownwind_AdvancesToBase()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var downwind = new DownwindPhase { Waypoints = wp };
        var basep = new BasePhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(downwind);
        ac.Phases.Add(basep);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryPatternTurnBase(ac);

        Assert.True(result.Success);
        Assert.Equal(basep, ac.Phases.CurrentPhase);
    }

    [Fact]
    public void TryPatternTurnBase_NotOnDownwind_Fails()
    {
        AircraftState ac = MakeAircraft();
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new UpwindPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryPatternTurnBase(ac);

        Assert.False(result.Success);
        Assert.Contains("Not on downwind", result.Message!);
    }

    // -------------------------------------------------------------------------
    // Pattern direction inference
    // -------------------------------------------------------------------------

    [Fact]
    public void TryChangePatternDirection_SetsTrafficDirection()
    {
        AircraftState ac = MakeAircraft();

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(
            ac,
            PatternDirection.Right,
            null,
            null,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.Equal(PatternDirection.Right, ac.Phases!.TrafficDirection);
        Assert.Contains("right traffic", result.Message!);
    }

    [Fact]
    public void TryChangePatternDirection_NoRunway_Fails()
    {
        AircraftState ac = MakeAircraft();
        ac.Phases = new PhaseList(); // no runway

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(
            ac,
            PatternDirection.Left,
            null,
            null,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.False(result.Success);
        Assert.Contains("No assigned runway", result.Message!);
    }

    [Fact]
    public void TryChangePatternDirection_ActiveUpwindWrongSide_InsertsMidfieldCrossing()
    {
        // DefaultRunway heading 280° → Left crosswind heading = 280-90 = 190°
        // (south). North side is the wrong side for Left traffic. Place
        // aircraft north of the threshold while it is on an Active Upwind
        // (built with Right-traffic waypoints), then flip to Left. The
        // rebuild path must insert a MidfieldCrossingPhase so the aircraft
        // can cross to the south side.
        RunwayInfo rwy = DefaultRunway();
        (double northLat, double northLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, new TrueHeading(10.0), 2.0);

        PatternWaypoints wpRight = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Piston, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var upwind = new UpwindPhase { Waypoints = wpRight };
        AircraftState ac = MakeAircraft(lat: northLat, lon: northLon, altitude: 1500);
        ac.Phases = new PhaseList { AssignedRunway = rwy, TrafficDirection = PatternDirection.Right };
        ac.Pattern.TrafficDirection = PatternDirection.Right;
        ac.Phases.Add(upwind);
        ac.Phases.Add(new CrosswindPhase { Waypoints = wpRight });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(
            ac,
            PatternDirection.Left,
            runwayId: null,
            altitudeOverride: null,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.Equal(PatternDirection.Left, ac.Phases!.TrafficDirection);
        Assert.Contains(ac.Phases.Phases, p => p is MidfieldCrossingPhase);
        Assert.IsType<MidfieldCrossingPhase>(ac.Phases.CurrentPhase);
        // No CrosswindPhase should be queued before the MidfieldCrossing in the
        // wrong-side path — the chain becomes MidfieldCrossing → Downwind → ...
        Assert.DoesNotContain(ac.Phases.Phases, p => p is CrosswindPhase);
    }

    /// <summary>
    /// A wrong-side MLT/MRT crosses the field at the jet/turboprop entry height, so at an authored-low
    /// field the aircraft has to lose that height before joining the downwind — the same
    /// <see cref="TeardropReentryPhase"/> an arrival entry gets (AIM 4-3-3.a.2 + AC 90-66C Appendix A, Traffic Pattern Altitudes). Without
    /// it the jet joined the downwind hundreds of feet above pattern altitude.
    /// </summary>
    [Fact]
    public void TryChangePatternDirection_ActiveCrosswindWrongSide_Jet_InsertsTeardropReentry()
    {
        // DefaultRunway heading 280° → Left crosswind = 190° (south), so north is the wrong side.
        RunwayInfo rwy = DefaultRunway();
        (double northLat, double northLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, new TrueHeading(10.0), 2.0);

        PatternWaypoints wpRight = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Jet, "B738", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        AircraftState ac = MakeAircraft(lat: northLat, lon: northLon, altitude: 1500); // B738 → Jet
        ac.Ground.Layout = AuthoredLowPatternLayout();
        ac.Phases = new PhaseList { AssignedRunway = rwy, TrafficDirection = PatternDirection.Right };
        ac.Pattern.TrafficDirection = PatternDirection.Right;
        ac.Phases.Add(new CrosswindPhase { Waypoints = wpRight });
        ac.Phases.Add(new DownwindPhase { Waypoints = wpRight });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(
            ac,
            PatternDirection.Left,
            runwayId: null,
            altitudeOverride: null,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success, result.Message);
        Assert.IsType<MidfieldCrossingPhase>(ac.Phases!.CurrentPhase);
        Assert.Contains(ac.Phases.Phases, p => p is TeardropReentryPhase);
    }

    /// <summary>
    /// The in-pattern crossover to a close parallel is the counterpart: it crosses at pattern altitude
    /// (<see cref="MidfieldCrossingPhase.CrossAtPatternAltitude"/>), so there is nothing to descend and
    /// no teardrop — even for a jet.
    /// </summary>
    [Fact]
    public void TryChangePatternDirection_DownwindCrossoverToParallel_Jet_HasNoTeardrop()
    {
        RunwayInfo? rwy28R = Yaat.Sim.Data.NavigationDatabase.Instance.GetRunway("OAK", "28R");
        if (rwy28R is null)
        {
            return;
        }

        IReadOnlyList<RunwayInfo> airportRunways = Yaat.Sim.Data.NavigationDatabase.Instance.GetRunways(rwy28R.AirportId);
        PatternWaypoints wpRight = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy28R, AircraftCategory.Jet, "B738", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = airportRunways,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        // Early on the right downwind, before midfield.
        (double Lat, double Lon) onDownwind = GeoMath.ProjectPoint(wpRight.DownwindStartLat, wpRight.DownwindStartLon, wpRight.DownwindHeading, 0.3);

        AircraftState ac = MakeAircraft(lat: onDownwind.Lat, lon: onDownwind.Lon, altitude: wpRight.PatternAltitude);
        ac.TrueHeading = wpRight.DownwindHeading;
        ac.Phases = new PhaseList { AssignedRunway = rwy28R, TrafficDirection = PatternDirection.Right };
        ac.Pattern.TrafficDirection = PatternDirection.Right;
        ac.Phases.Add(new DownwindPhase { Waypoints = wpRight });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(
            ac,
            PatternDirection.Left,
            runwayId: "28L",
            altitudeOverride: null,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success, result.Message);
        MidfieldCrossingPhase crossing = Assert.Single(ac.Phases!.Phases.OfType<MidfieldCrossingPhase>());
        Assert.True(crossing.CrossAtPatternAltitude, "an in-pattern crossover crosses at pattern altitude");
        Assert.DoesNotContain(ac.Phases.Phases, p => p is TeardropReentryPhase);
    }

    [Fact]
    public void TryChangePatternDirection_ActiveCrosswindCorrectSide_RewritesTargetHeading()
    {
        // Direction flip without runway change on an Active Crosswind: the
        // bug was that PatternBuilder.UpdateWaypoints swapped the Waypoints
        // reference but never refreshed Targets.TargetTrueHeading (latched
        // by CrosswindPhase.OnStart). After the fix the chain is rebuilt
        // from Crosswind, and the new instance's OnStart writes the new
        // direction's crosswind heading onto Targets.TargetTrueHeading.
        // DefaultRunway heading 280°. Right crosswind = 10°, Left crosswind = 190°.
        RunwayInfo rwy = DefaultRunway();
        // Place aircraft south of the threshold (correct side for Left,
        // so the same-side rebuild path is exercised — not wrong-side).
        (double southLat, double southLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, new TrueHeading(190.0), 1.5);

        PatternWaypoints wpRight = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Piston, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var crosswind = new CrosswindPhase { Waypoints = wpRight };
        AircraftState ac = MakeAircraft(lat: southLat, lon: southLon, altitude: 1500);
        ac.Phases = new PhaseList { AssignedRunway = rwy, TrafficDirection = PatternDirection.Right };
        ac.Pattern.TrafficDirection = PatternDirection.Right;
        ac.Phases.Add(crosswind);
        ac.Phases.Add(new DownwindPhase { Waypoints = wpRight });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        // Sanity: Crosswind.OnStart latched the old (Right) crosswind heading.
        Assert.NotNull(ac.Targets.TargetTrueHeading);
        Assert.Equal(wpRight.CrosswindHeading.Degrees, ac.Targets.TargetTrueHeading.Value.Degrees, 1);

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(
            ac,
            PatternDirection.Left,
            runwayId: null,
            altitudeOverride: null,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.Equal(PatternDirection.Left, ac.Phases!.TrafficDirection);

        // Same-side path: no MidfieldCrossing inserted.
        Assert.DoesNotContain(ac.Phases.Phases, p => p is MidfieldCrossingPhase);

        // The new active phase is a fresh Crosswind (rebuilt from current leg).
        Assert.IsType<CrosswindPhase>(ac.Phases.CurrentPhase);

        // The fix: TargetTrueHeading is now the LEFT crosswind heading, not the
        // OLD Right value. (Old Right ≈ rwy+90 = 10°; new Left ≈ rwy-90 = 190°.)
        PatternWaypoints wpLeft = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Piston, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        Assert.NotNull(ac.Targets.TargetTrueHeading);
        Assert.Equal(wpLeft.CrosswindHeading.Degrees, ac.Targets.TargetTrueHeading.Value.Degrees, 1);
    }

    // -------------------------------------------------------------------------
    // TryPatternTurnTo — early crosswind turn during takeoff/climb (issue #208)
    // -------------------------------------------------------------------------

    // Build a CTO MRC pattern-exit departure: Takeoff (active) -> Upwind (pending) ->
    // PatternExit (pending), aircraft airborne in the initial climb.
    private static AircraftState MakeAircraftOnDepartureClimb(out UpwindPhase pendingUpwind, out PatternExitPhase pendingExit)
    {
        RunwayInfo rwy = DefaultRunway();
        List<Phase> circuit = PatternBuilder.BuildPatternExitCircuit(
            rwy,
            AircraftCategory.Jet,
            "",
            0,
            PatternDirection.Right,
            PatternEntryLeg.Crosswind, // CTO MRC = crosswind exit -> [Upwind, PatternExit]
            assignedAltitude: null,
            cruiseAltitude: 5500,
            patternSizeNm: null,
            altitudeOverrideFt: null,
            airportRunways: null,
            authoredRunway: null,
            activeRunways: ActiveRunways.Empty,
            commanded: PatternCommanded.None
        );
        pendingUpwind = (UpwindPhase)circuit[0];
        pendingExit = (PatternExitPhase)circuit[1];

        AircraftState ac = MakeAircraft(altitude: 350, onGround: false);
        ac.Phases = new PhaseList { AssignedRunway = rwy, TrafficDirection = PatternDirection.Right };
        ac.Phases.Add(new TakeoffPhase());
        foreach (Phase p in circuit)
        {
            ac.Phases.Add(p);
        }
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty)); // Takeoff -> Active; Upwind/PatternExit stay Pending
        return ac;
    }

    [Fact]
    public void TC_DuringTakeoffClimb_ArmsEarlyCrosswindTurn()
    {
        AircraftState ac = MakeAircraftOnDepartureClimb(out UpwindPhase? pendingUpwind, out _);

        Assert.IsType<TakeoffPhase>(ac.Phases!.CurrentPhase);
        Assert.False(pendingUpwind.TurnCrosswindArmed);

        CommandResult result = PatternCommandHandler.TryPatternTurnTo<UpwindPhase>(ac, "crosswind");

        // Regression: rejected today with "Not on the leg before crosswind".
        Assert.True(result.Success);
        Assert.True(pendingUpwind.TurnCrosswindArmed);
    }

    [Fact]
    public void TC_ArmedUpwind_TurnsCrosswindOnFirstActiveTick()
    {
        AircraftState ac = MakeAircraftOnDepartureClimb(out UpwindPhase? pendingUpwind, out PatternExitPhase? pendingExit);
        PatternCommandHandler.TryPatternTurnTo<UpwindPhase>(ac, "crosswind");

        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        ac.Phases!.AdvanceToNext(ctx); // Takeoff -> Upwind (reaches the leg at ~400 ft AGL in flight)
        Assert.Same(pendingUpwind, ac.Phases.CurrentPhase);

        bool complete = pendingUpwind.OnTick(ctx);

        Assert.True(complete); // armed -> completes on the first active tick
        Assert.False(pendingUpwind.TurnCrosswindArmed); // one-shot cleared
        ac.Phases.AdvanceToNext(ctx); // Upwind -> PatternExit (the crosswind departure turn)
        Assert.Same(pendingExit, ac.Phases.CurrentPhase);
    }

    [Fact]
    public void TC_DuringTakeoff_NoPendingUpwind_StillRejected()
    {
        // Plain departure with no pattern circuit appended — nothing to turn into.
        AircraftState ac = MakeAircraft(altitude: 350, onGround: false);
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new TakeoffPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryPatternTurnTo<UpwindPhase>(ac, "crosswind");

        Assert.False(result.Success);
        Assert.Contains("Not on the leg before", result.Message!);
    }

    [Fact]
    public void TD_DuringTakeoffClimb_NotArmed_StillRejected()
    {
        // TD (turn downwind) is out of scope — the typeof(T) gate keeps it rejecting,
        // and it must not arm the early-crosswind flag.
        AircraftState ac = MakeAircraftOnDepartureClimb(out UpwindPhase? pendingUpwind, out _);

        CommandResult result = PatternCommandHandler.TryPatternTurnTo<CrosswindPhase>(ac, "downwind");

        Assert.False(result.Success);
        Assert.Contains("Not on the leg before", result.Message!);
        Assert.False(pendingUpwind.TurnCrosswindArmed);
    }

    // -------------------------------------------------------------------------
    // TryMakeTurn — 360 resumes same leg
    // -------------------------------------------------------------------------

    [Fact]
    public void TryMakeTurn_360OnDownwind_ResumesSameLeg()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var downwind = new DownwindPhase { Waypoints = wp };
        var basep = new BasePhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(downwind);
        ac.Phases.Add(basep);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryMakeTurn(ac, TurnDirection.Left, 360);

        Assert.True(result.Success);
        // Current phase should be the MakeTurnPhase
        Assert.IsType<MakeTurnPhase>(ac.Phases.CurrentPhase);
        // After the turn phase, there should be a fresh DownwindPhase, then BasePhase
        var remaining = ac.Phases.Phases.Skip(ac.Phases.CurrentIndex + 1).ToList();
        Assert.IsType<DownwindPhase>(remaining[0]);
        Assert.IsType<BasePhase>(remaining[1]);
    }

    [Fact]
    public void TryMakeTurn_360OnPatternExitUpwind_KeepsTheDepartureClimbTarget()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(new UpwindPhase { Waypoints = wp, DepartureClimbTargetFt = 3500 });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryMakeTurn(ac, TurnDirection.Left, 360);

        Assert.True(result.Success);
        UpwindPhase resumed = Assert.IsType<UpwindPhase>(ac.Phases.Phases[ac.Phases.CurrentIndex + 1]);
        Assert.Equal(3500, resumed.DepartureClimbTargetFt);
    }

    [Fact]
    public void TryMakeTurn_270OnDownwind_DoesNotClonePhase()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var downwind = new DownwindPhase { Waypoints = wp };
        var basep = new BasePhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(downwind);
        ac.Phases.Add(basep);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryMakeTurn(ac, TurnDirection.Left, 270);

        Assert.True(result.Success);
        Assert.IsType<MakeTurnPhase>(ac.Phases.CurrentPhase);
        // After the turn, next phase should be BasePhase (not another DownwindPhase)
        var remaining = ac.Phases.Phases.Skip(ac.Phases.CurrentIndex + 1).ToList();
        Assert.IsType<BasePhase>(remaining[0]);
    }

    private static AircraftState MakeAircraftOnPatternExitLeg(out PatternExitPhase exit)
    {
        AircraftState ac = MakeAircraft();
        exit = new PatternExitPhase
        {
            ExitHeading = new TrueHeading(DefaultRunway().TrueHeading.Degrees + 90),
            Direction = PatternDirection.Right,
            ClimbTargetFt = 3500,
        };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Right };
        ac.Phases.Add(exit);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    [Fact]
    public void TryMakeTurn_360OnPatternExitLeg_ResumesTheExit()
    {
        AircraftState ac = MakeAircraftOnPatternExitLeg(out PatternExitPhase exit);

        CommandResult result = PatternCommandHandler.TryMakeTurn(ac, TurnDirection.Right, 360);

        Assert.True(result.Success, result.Message);
        Assert.IsType<MakeTurnPhase>(ac.Phases!.CurrentPhase);
        var remaining = ac.Phases.Phases.Skip(ac.Phases.CurrentIndex + 1).ToList();
        PatternExitPhase resumed = Assert.IsType<PatternExitPhase>(Assert.Single(remaining));
        Assert.NotSame(exit, resumed);
        Assert.Equal(exit.ExitHeading.Degrees, resumed.ExitHeading.Degrees);
        Assert.Equal(exit.Direction, resumed.Direction);
        Assert.Equal(3500, resumed.ClimbTargetFt);
    }

    [Fact]
    public void TryMakeTurn_270OnPatternExitLeg_DoesNotCloneTheExit()
    {
        AircraftState ac = MakeAircraftOnPatternExitLeg(out _);

        CommandResult result = PatternCommandHandler.TryMakeTurn(ac, TurnDirection.Right, 270);

        Assert.True(result.Success, result.Message);
        Assert.IsType<MakeTurnPhase>(ac.Phases!.CurrentPhase);
        Assert.Empty(ac.Phases.Phases.Skip(ac.Phases.CurrentIndex + 1));
    }

    // -------------------------------------------------------------------------
    // TryPlan270
    // -------------------------------------------------------------------------

    [Fact]
    public void TryPlan270_OnDownwind_InsertsTurnBeforeBase()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var downwind = new DownwindPhase { Waypoints = wp };
        var basep = new BasePhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(downwind);
        ac.Phases.Add(basep);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryPlan270(ac);

        Assert.True(result.Success);
        // The 270 is flown OPPOSITE the pattern direction (long way round), so left traffic
        // plans a right 270 — that is what rolls the aircraft out on the next leg's course.
        Assert.Contains("Plan right 270", result.Message!);
        // Current phase is still DownwindPhase (not advanced)
        Assert.IsType<DownwindPhase>(ac.Phases.CurrentPhase);
        // Next phase should be MakeTurnPhase(270), then BasePhase
        var remaining = ac.Phases.Phases.Skip(ac.Phases.CurrentIndex + 1).ToList();
        Assert.IsType<MakeTurnPhase>(remaining[0]);
        Assert.Equal(270.0, ((MakeTurnPhase)remaining[0]).TargetDegrees);
        Assert.IsType<BasePhase>(remaining[1]);
    }

    [Fact]
    public void TryPlan270_RightTraffic_UsesLeftDirection()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var downwind = new DownwindPhase { Waypoints = wp };
        var basep = new BasePhase { Waypoints = wp };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Right };
        ac.Phases.Add(downwind);
        ac.Phases.Add(basep);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryPlan270(ac);

        Assert.True(result.Success);
        // Right traffic → left 270 (opposite the pattern), the long way round to final.
        var turnPhase = (MakeTurnPhase)ac.Phases.Phases[ac.Phases.CurrentIndex + 1];
        Assert.Equal(TurnDirection.Left, turnPhase.Direction);
    }

    [Theory]
    [InlineData(PatternDirection.Right, TurnDirection.Left)]
    [InlineData(PatternDirection.Left, TurnDirection.Right)]
    public void TryPlan270_PlansOppositeDirection_SoTurnRollsOutOnFinal(PatternDirection traffic, TurnDirection expectedTurn)
    {
        RunwayInfo runway = DefaultRunway();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, AircraftCategory.Jet, "", 0, traffic)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        AircraftState ac = MakeAircraft();
        // Established on the base leg — the heading MakeTurn will capture as its start.
        ac.TrueHeading = wp.BaseHeading;
        ac.Phases = new PhaseList { AssignedRunway = runway, TrafficDirection = traffic };
        ac.Phases.Add(new BasePhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryPlan270(ac);
        Assert.True(result.Success, result.Message);

        var turn = (MakeTurnPhase)ac.Phases.Phases[ac.Phases.CurrentIndex + 1];
        Assert.Equal(expectedTurn, turn.Direction);

        // The label alone was never enough — the old tests asserted the direction and still shipped
        // the bug. Start the planned turn from the base heading and confirm it rolls out on FINAL,
        // not the reciprocal: a 270 in the pattern's own direction ends 180° off.
        turn.OnStart(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        double exit = turn.ComputeExitHeading().Degrees;
        double delta = ((exit - wp.FinalHeading.Degrees + 540) % 360) - 180;
        Assert.True(Math.Abs(delta) < 1.0, $"270 must roll out on final {wp.FinalHeading.Degrees:F0}°, got exit {exit:F0}°");
    }

    [Fact]
    public void TryPlan270_NotOnPatternLeg_Fails()
    {
        AircraftState ac = MakeAircraft();
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(new FinalApproachPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryPlan270(ac);

        Assert.False(result.Success);
        Assert.Contains("active pattern leg", result.Message!);
    }

    [Fact]
    public void TryPlan270_NoTrafficDirection_Fails()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryPlan270(ac);

        Assert.False(result.Success);
        Assert.Contains("active traffic pattern", result.Message!);
    }

    [Fact]
    public void TryPlan270_AlreadyPlanned_Fails()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Add(new BasePhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        PatternCommandHandler.TryPlan270(ac);
        CommandResult result = PatternCommandHandler.TryPlan270(ac);

        Assert.False(result.Success);
        Assert.Contains("already planned", result.Message!);
    }

    // -------------------------------------------------------------------------
    // TryCancel270
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCancel270_InProgress270_Fails_UseOtherCommand()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Add(new BasePhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        // Start a 270 (advances into MakeTurnPhase)
        PatternCommandHandler.TryMakeTurn(ac, TurnDirection.Left, 270);
        Assert.IsType<MakeTurnPhase>(ac.Phases.CurrentPhase);

        // NO270 does NOT cancel in-progress turns — use FH/FPH/TB instead
        CommandResult result = PatternCommandHandler.TryCancel270(ac);
        Assert.False(result.Success);
    }

    [Fact]
    public void TryCancel270_Planned_RemovesPending()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Add(new BasePhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        PatternCommandHandler.TryPlan270(ac);
        Assert.IsType<DownwindPhase>(ac.Phases.CurrentPhase);

        CommandResult result = PatternCommandHandler.TryCancel270(ac);

        Assert.True(result.Success);
        Assert.Equal("Cancel the 270", result.Message);
        // MakeTurnPhase should be removed; next phase after downwind is BasePhase
        var remaining = ac.Phases.Phases.Skip(ac.Phases.CurrentIndex + 1).ToList();
        Assert.IsType<BasePhase>(remaining[0]);
    }

    [Fact]
    public void TryCancel270_NothingToCancel_Fails()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryCancel270(ac);

        Assert.False(result.Success);
    }

    // -------------------------------------------------------------------------
    // TrySetPatternSize
    // -------------------------------------------------------------------------

    [Fact]
    public void TrySetPatternSize_ValidSize_SetsOverride()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway(), TrafficDirection = PatternDirection.Left };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TrySetPatternSize(
            ac,
            2.5,
            ActiveRunways.Empty,
            soloTrainingMode: false,
            rpoShowPilotSpeech: false,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.Equal(2.5, ac.Pattern.SizeOverrideNm);
    }

    [Fact]
    public void TrySetPatternSize_TooSmall_Fails()
    {
        AircraftState ac = MakeAircraft();

        CommandResult result = PatternCommandHandler.TrySetPatternSize(
            ac,
            0.1,
            ActiveRunways.Empty,
            soloTrainingMode: false,
            rpoShowPilotSpeech: false,
            groundLayout: null
        );

        Assert.False(result.Success);
        Assert.Contains("between", result.Message!);
    }

    [Fact]
    public void TrySetPatternSize_TooLarge_Fails()
    {
        AircraftState ac = MakeAircraft();

        CommandResult result = PatternCommandHandler.TrySetPatternSize(
            ac,
            15.0,
            ActiveRunways.Empty,
            soloTrainingMode: false,
            rpoShowPilotSpeech: false,
            groundLayout: null
        );

        Assert.False(result.Success);
    }

    [Fact]
    public void TrySetPatternSize_BelowFlyabilityFloor_ReadsBackUnable()
    {
        AircraftState ac = MakeAircraft();

        // A jet cannot fly a 0.5 nm pattern (turn-radius floor ≈ 1.8+ nm). The command is
        // stored, but the pilot says so instead of silently ignoring the instruction —
        // the pattern is built at PatternGeometry.MinFlyablePatternSizeNm.
        CommandResult result = PatternCommandHandler.TrySetPatternSize(
            ac,
            0.5,
            ActiveRunways.Empty,
            soloTrainingMode: false,
            rpoShowPilotSpeech: false,
            groundLayout: null
        );

        Assert.True(result.Success);
        Assert.Contains("turn-radius minimum", result.Message!);
        Assert.Equal(0.5, ac.Pattern.SizeOverrideNm);
        Assert.Contains(ac.PendingWarnings, w => w.Contains("unable", StringComparison.OrdinalIgnoreCase));
    }

    // -------------------------------------------------------------------------
    // TryMakeNormalApproach
    // -------------------------------------------------------------------------

    [Fact]
    public void TryMakeNormalApproach_OnBase_ResetsFinalDistance()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var basep = new BasePhase { Waypoints = wp, FinalDistanceNm = 0.5 };
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(basep);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryMakeNormalApproach(ac);

        Assert.True(result.Success);
        Assert.Null(basep.FinalDistanceNm);
    }

    [Fact]
    public void TryMakeNormalApproach_OnDownwind_Succeeds()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryMakeNormalApproach(ac);

        Assert.True(result.Success);
    }

    [Fact]
    public void TryMakeNormalApproach_NotOnPatternLeg_Fails()
    {
        AircraftState ac = MakeAircraft();
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new FinalApproachPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryMakeNormalApproach(ac);

        Assert.False(result.Success);
    }

    [Fact]
    public void TryMakeNormalApproach_ClearsPreArmedDownwindExtension()
    {
        AircraftState ac = MakeAircraftWithCircuit(PatternEntryLeg.Upwind, out PhaseList? phases);
        PatternCommandHandler.TryExtendPattern(ac, PatternEntryLeg.Downwind, activeRunways: ActiveRunways.Empty, groundLayout: null);
        DownwindPhase downwind = phases.Phases.OfType<DownwindPhase>().First();
        Assert.True(downwind.IsExtended);

        CommandResult result = PatternCommandHandler.TryMakeNormalApproach(ac);

        Assert.True(result.Success);
        Assert.False(downwind.IsExtended);
    }

    [Fact]
    public void TryMakeNormalApproach_ClearsPreArmedCrosswindExtension()
    {
        AircraftState ac = MakeAircraftWithCircuit(PatternEntryLeg.Upwind, out PhaseList? phases);
        PatternCommandHandler.TryExtendPattern(ac, PatternEntryLeg.Crosswind, activeRunways: ActiveRunways.Empty, groundLayout: null);
        CrosswindPhase crosswind = phases.Phases.OfType<CrosswindPhase>().First();
        Assert.True(crosswind.IsExtended);

        CommandResult result = PatternCommandHandler.TryMakeNormalApproach(ac);

        Assert.True(result.Success);
        Assert.False(crosswind.IsExtended);
    }

    // -------------------------------------------------------------------------
    // TryMakeSTurns
    // -------------------------------------------------------------------------

    [Fact]
    public void TryMakeSTurns_InsertsAndAdvancesToSTurnPhase()
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Add(new BasePhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryMakeSTurns(ac, TurnDirection.Left, 3);

        Assert.True(result.Success);
        Assert.IsType<STurnPhase>(ac.Phases.CurrentPhase);
        var sturn = (STurnPhase)ac.Phases.CurrentPhase;
        Assert.Equal(TurnDirection.Left, sturn.InitialDirection);
        Assert.Equal(3, sturn.Count);
    }

    [Fact]
    public void TryMakeSTurns_OnPatternExitLeg_ResumesTheExit()
    {
        AircraftState ac = MakeAircraftOnPatternExitLeg(out PatternExitPhase exit);

        CommandResult result = PatternCommandHandler.TryMakeSTurns(ac, TurnDirection.Left, 2);

        Assert.True(result.Success, result.Message);
        Assert.IsType<STurnPhase>(ac.Phases!.CurrentPhase);
        var remaining = ac.Phases.Phases.Skip(ac.Phases.CurrentIndex + 1).ToList();
        PatternExitPhase resumed = Assert.IsType<PatternExitPhase>(Assert.Single(remaining));
        Assert.NotSame(exit, resumed);
        Assert.Equal(exit.ExitHeading.Degrees, resumed.ExitHeading.Degrees);
        Assert.Equal(exit.Direction, resumed.Direction);
        Assert.Equal(exit.ClimbTargetFt, resumed.ClimbTargetFt);
    }

    [Theory]
    [InlineData("CM 004", 400)]
    [InlineData("DM 020", 2000)]
    public void STurn_VerticalCommand_DoesNotClearPhase(string verticalCmd, int expectedAlt)
    {
        AircraftState ac = MakeAircraft();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = DefaultRunway() };
        ac.Phases.Add(new DownwindPhase { Waypoints = wp });
        ac.Phases.Add(new BasePhase { Waypoints = wp });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult sturnResult = PatternCommandHandler.TryMakeSTurns(ac, TurnDirection.Left, 3);
        Assert.True(sturnResult.Success);
        Assert.IsType<STurnPhase>(ac.Phases.CurrentPhase);
        Phase sturnPhase = ac.Phases.CurrentPhase!;

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(verticalCmd, ac.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, $"{verticalCmd} parse failed: {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, ac, TestDispatch.Context(new Random(0), validateDctFixes: false));

        Assert.True(result.Success, $"{verticalCmd}: {result.Message}");
        Assert.Same(sturnPhase, ac.Phases.CurrentPhase);
        Assert.Equal(expectedAlt, ac.Targets.AssignedAltitude);
    }

    // -------------------------------------------------------------------------
    // TryEnterPattern — crosswind entry
    // -------------------------------------------------------------------------

    [Fact]
    public void TryEnterPattern_Crosswind_BuildsCrosswindSequence()
    {
        RunwayInfo rwy = DefaultRunway();
        // Place aircraft near the crosswind turn point
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Jet, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        AircraftState ac = MakeAircraft(lat: wp.CrosswindTurnLat, lon: wp.CrosswindTurnLon, altitude: wp.PatternAltitude);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Crosswind,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        // Should have CrosswindPhase → DownwindPhase → BasePhase → FinalApproachPhase → landing
        List<Phase> phases = ac.Phases!.Phases;
        Assert.Contains(phases, p => p is CrosswindPhase);
        Assert.Contains(phases, p => p is DownwindPhase);
        Assert.Contains(phases, p => p is BasePhase);
    }

    // -------------------------------------------------------------------------
    // TryEnterPattern — short-final runway change rejection
    // -------------------------------------------------------------------------

    [Fact]
    public void TryEnterPattern_RejectsRunwayChange_WhenOnShortFinal()
    {
        RunwayInfo rwy28L = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        // Place aircraft 0.5nm from threshold on the extended centerline (short final)
        (double lat, double lon) = GeoMath.ProjectPoint(rwy28L.ThresholdLatitude, rwy28L.ThresholdLongitude, rwy28L.TrueHeading.ToReciprocal(), 0.5);
        AircraftState ac = MakeAircraft(lat: lat, lon: lon, altitude: (int)rwy28L.ElevationFt + 200);
        ac.AircraftType = "B738";
        ac.FlightPlan.Destination = "KOAK";

        // Set up PhaseList with active FinalApproachPhase for 28L
        var phases = new PhaseList { AssignedRunway = rwy28L };
        var finalPhase = new FinalApproachPhase();
        phases.Add(finalPhase);
        phases.Start(
            new PhaseContext
            {
                ActiveRunways = ActiveRunways.Empty,
                Aircraft = ac,
                Targets = ac.Targets,
                Category = AircraftCategory.Jet,
                DeltaSeconds = 1.0,
                Runway = rwy28L,
                FieldElevation = rwy28L.ElevationFt,
                Logger = NullLogger.Instance,
            }
        );
        ac.Phases = phases;

        // Request EF for 28R — must be rejected (committed to 28L). With the parallel-
        // runway sidestep path active, this case is now caught by the AGL gate (200 ft
        // AGL < the 500 ft sidestep floor) rather than by the loop check, so the
        // rejection message is "too low for sidestep" instead of "short final". Either
        // way, the assertion is the same: EF must not retarget below the stabilized-
        // approach floor.
        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("too low", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryEnterPattern_AcceptsRunwayChange_WhenFarFromThreshold()
    {
        RunwayInfo rwy28L = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        // Place aircraft 5nm from threshold (not short final)
        (double lat, double lon) = GeoMath.ProjectPoint(rwy28L.ThresholdLatitude, rwy28L.ThresholdLongitude, rwy28L.TrueHeading.ToReciprocal(), 5.0);
        AircraftState ac = MakeAircraft(lat: lat, lon: lon, altitude: 2000);
        ac.AircraftType = "B738";
        ac.FlightPlan.Destination = "KOAK";

        // Set up PhaseList with active FinalApproachPhase for 28L
        var phases = new PhaseList { AssignedRunway = rwy28L };
        var finalPhase = new FinalApproachPhase();
        phases.Add(finalPhase);
        phases.Start(
            new PhaseContext
            {
                ActiveRunways = ActiveRunways.Empty,
                Aircraft = ac,
                Targets = ac.Targets,
                Category = AircraftCategory.Jet,
                DeltaSeconds = 1.0,
                Runway = rwy28L,
                FieldElevation = rwy28L.ElevationFt,
                Logger = NullLogger.Instance,
            }
        );
        ac.Phases = phases;

        // Request EF for 28R — should be accepted (far enough from threshold)
        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
    }

    // -------------------------------------------------------------------------
    // TryEnterPattern — Final close-in aligned override
    // -------------------------------------------------------------------------

    [Fact]
    public void TryEnterPattern_Final_CloseInAligned_UsesAircraftPositionAsEntry()
    {
        RunwayInfo rwy = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        // Place the aircraft 3.5 NM out on the FAC: inside the jet 4.7 NM standard
        // intercept, and well beyond the 2.0 NM minimum.
        (double lat, double lon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading.ToReciprocal(), 3.5);
        AircraftState ac = MakeAircraft(lat: lat, lon: lon, altitude: (int)rwy.ElevationFt + 1100);
        ac.AircraftType = "B738";
        ac.TrueHeading = rwy.TrueHeading;
        ac.FlightPlan.Destination = "KOAK";
        ac.Phases = new PhaseList { AssignedRunway = rwy };

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        // useAircraftPositionAsEntry = true → entry distance ≈ 0 → no PatternEntryPhase queued.
        Assert.DoesNotContain(ac.Phases!.Phases, p => p is PatternEntryPhase);
        Assert.Contains(ac.Phases.Phases, p => p is FinalApproachPhase);
    }

    [Fact]
    public void TryEnterPattern_Final_OutsideStandardIntercept_UsesStandardEntry()
    {
        RunwayInfo rwy = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        // 6 NM out — well past the jet 4.7 NM standard intercept distance.
        (double lat, double lon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading.ToReciprocal(), 6.0);
        AircraftState ac = MakeAircraft(lat: lat, lon: lon, altitude: (int)rwy.ElevationFt + 1500);
        ac.AircraftType = "B738";
        ac.TrueHeading = rwy.TrueHeading;
        ac.FlightPlan.Destination = "KOAK";
        ac.Phases = new PhaseList { AssignedRunway = rwy };

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success);
        // Aircraft sits outside the close-in window, so the standard far entry path runs
        // and a PatternEntryPhase is queued (distToEntry > 1.0 NM).
        PatternEntryPhase? entry = ac.Phases!.Phases.OfType<PatternEntryPhase>().FirstOrDefault();
        Assert.NotNull(entry);
        double entryToThresholdNm = GeoMath.DistanceNm(
            new LatLon(entry.EntryLat, entry.EntryLon),
            new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude)
        );
        // Standard intercept: PatternAltitudeAgl(Jet) / FeetPerNm(3°) ≈ 1500/318 ≈ 4.7 NM.
        Assert.InRange(entryToThresholdNm, 4.0, 5.5);
    }

    [Fact]
    public void TryEnterPattern_Final_MisalignedOnCenterline_JoinsAtAltitudeAwareDistance()
    {
        RunwayInfo rwy = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        // 3.5 NM out on the centerline at ~1100 ft AGL (≈ the 3° glideslope altitude
        // there), but heading 35° off the runway — outside the close-in angle envelope,
        // so the altitude-aware "make straight-in" applies. The aircraft isn't established
        // (35° off heading); it can comfortably reach the glideslope by a closer final, so
        // EF shortcuts it in toward the jet minimum (2.0 NM) and queues a short
        // PatternEntryPhase to align — rather than rejecting "short final" the way the old
        // fixed-far-entry loop check did (that entry sat behind the aircraft, forcing a
        // reversal). The join is never sent outbound (capped at the 3.5 NM along-track).
        (double lat, double lon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading.ToReciprocal(), 3.5);
        AircraftState ac = MakeAircraft(lat: lat, lon: lon, altitude: (int)rwy.ElevationFt + 1100);
        ac.AircraftType = "B738";
        ac.TrueHeading = new TrueHeading(rwy.TrueHeading.Degrees - 35.0);
        ac.FlightPlan.Destination = "KOAK";
        ac.Phases = new PhaseList { AssignedRunway = rwy };

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        Assert.Contains(ac.Phases!.Phases, p => p is FinalApproachPhase);
        // Shortcut to ~2.0 NM (jet minimum final), inside the 3.5 NM along-track.
        PatternEntryPhase? entry = ac.Phases.Phases.OfType<PatternEntryPhase>().FirstOrDefault();
        Assert.NotNull(entry);
        double entryToThresholdNm = GeoMath.DistanceNm(
            new LatLon(entry.EntryLat, entry.EntryLon),
            new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude)
        );
        Assert.InRange(entryToThresholdNm, 1.8, 3.5);
        // Descends to the glideslope by the join → no "too high" warning.
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void TryEnterPattern_Final_InsideMinimumDistance_FallsThroughToLoopCheck()
    {
        RunwayInfo rwy = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        // 1.5 NM out, jet — inside the 2.0 NM jet minimum perpendicular base/final.
        // The close-in alongTrack-min safety gate fails, so close-in is skipped
        // and the standard loop check runs. With this geometry (entry behind
        // aircraft, total turn ≈ 360°, IFR jet radius too large) the loop check
        // rejects "short final". The behavior under test is the fall-through —
        // close-in does not reject from inside its block; it defers to the loop
        // check (so an aircraft that *can* fly the standard teardrop still
        // gets a chance, instead of being rejected outright).
        (double lat, double lon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading.ToReciprocal(), 1.5);
        AircraftState ac = MakeAircraft(lat: lat, lon: lon, altitude: (int)rwy.ElevationFt + 500);
        ac.AircraftType = "B738";
        ac.TrueHeading = rwy.TrueHeading;
        ac.FlightPlan.Destination = "KOAK";
        ac.Phases = new PhaseList { AssignedRunway = rwy };

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("short final", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryEnterPattern_Final_TooHighForCloseIn_FallsThroughToLoopCheck()
    {
        RunwayInfo rwy = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        // 3.5 NM out, aligned, but at 8000 ft — alongTrack ≥ 2.0 jet minimum
        // (alongTrack gate passes), but the descent the close-in path can absorb
        // at jet pattern descent rate over a 3.5 NM straight-in is far less
        // than 7991 ft, so the altitude-feasibility gate fails and we fall
        // through to the standard loop check (which rejects "short final").
        (double lat, double lon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading.ToReciprocal(), 3.5);
        AircraftState ac = MakeAircraft(lat: lat, lon: lon, altitude: 8000);
        ac.AircraftType = "B738";
        ac.TrueHeading = rwy.TrueHeading;
        ac.FlightPlan.Destination = "KOAK";
        ac.Phases = new PhaseList { AssignedRunway = rwy };

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("short final", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryEnterPattern_Final_CloseInWithExplicitFinalDistance_SkipsCloseInPath()
    {
        RunwayInfo rwy = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        // 3.5 NM out, aligned, jet — same shape as the close-in success case, but
        // the controller supplies an explicit finalDistanceNm = 5.0. Close-in
        // detection's `finalDistanceNm is null` gate excludes this path; the standard
        // loop check runs against an entry 1.5 NM behind the aircraft and rejects.
        // The success-vs-reject delta vs the close-in-aligned test proves the gate.
        (double lat, double lon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading.ToReciprocal(), 3.5);
        AircraftState ac = MakeAircraft(lat: lat, lon: lon, altitude: (int)rwy.ElevationFt + 1100);
        ac.AircraftType = "B738";
        ac.TrueHeading = rwy.TrueHeading;
        ac.FlightPlan.Destination = "KOAK";
        ac.Phases = new PhaseList { AssignedRunway = rwy };

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = "28L",
                FinalDistanceNm = 5.0,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("short final", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // TryClearedToLand — preconditions
    // -------------------------------------------------------------------------

    [Fact]
    public void TryClearedToLand_Airborne_WithRunway_Succeeds()
    {
        AircraftState ac = MakeAircraft(altitude: 1500, onGround: false);
        ac.Phases!.Add(new LandingPhase());

        CommandResult result = PatternCommandHandler.TryClearedToLand(new ClearedToLandCommand(), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal(ClearanceType.ClearedToLand, ac.Phases.LandingClearance);
        Assert.Equal("28", ac.Phases.ClearedRunwayId);
    }

    [Fact]
    public void TryClearedToLand_NoPendingApproach_Fails()
    {
        // Silent-failure case: CLAND used to set the LandingClearance flag even
        // when there was no pending LandingPhase to replace. Aircraft would never
        // actually transition to LandingPhase.
        AircraftState ac = MakeAircraft(altitude: 1500, onGround: false);
        // No LandingPhase added — just an aircraft in cruise/enroute with a runway assigned.

        CommandResult result = PatternCommandHandler.TryClearedToLand(new ClearedToLandCommand(), ac, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("no pending approach", result.Message!, System.StringComparison.OrdinalIgnoreCase);
        Assert.Null(ac.Phases!.LandingClearance);
    }

    [Theory]
    [InlineData("TG")]
    [InlineData("SG")]
    [InlineData("LA")]
    [InlineData("COPT")]
    public void TrySetupOption_NoPendingApproach_Fails(string verb)
    {
        // Silent-failure case: TG/SG/LA/COPT used to set the LandingClearance
        // flag even when there was no pending approach phase. The aircraft would
        // never actually fly the option.
        AircraftState ac = MakeAircraft(altitude: 1500, onGround: false);

        CommandResult result = verb switch
        {
            "TG" => PatternCommandHandler.TrySetupTouchAndGo(ac, null, OptionPatternModifier.None, TestDispatch.Context(Random.Shared)),
            "SG" => PatternCommandHandler.TrySetupStopAndGo(ac, OptionPatternModifier.None, TestDispatch.Context(Random.Shared)),
            "LA" => PatternCommandHandler.TrySetupLowApproach(ac, OptionPatternModifier.None, TestDispatch.Context(Random.Shared), null, null),
            "COPT" => PatternCommandHandler.TrySetupClearedForOption(ac, OptionPatternModifier.None, TestDispatch.Context(Random.Shared)),
            _ => throw new Xunit.Sdk.XunitException($"Unknown verb: {verb}"),
        };

        Assert.False(result.Success);
        Assert.Contains("no landing phase", result.Message!, System.StringComparison.OrdinalIgnoreCase);
        Assert.Null(ac.Phases!.LandingClearance);
    }

    [Theory]
    [InlineData("TG", ClearanceType.ClearedTouchAndGo)]
    [InlineData("SG", ClearanceType.ClearedStopAndGo)]
    [InlineData("LA", ClearanceType.ClearedLowApproach)]
    [InlineData("COPT", ClearanceType.ClearedForOption)]
    public void TrySetupOption_PendingLandingPhase_Succeeds(string verb, ClearanceType expectedClearance)
    {
        AircraftState ac = MakeAircraft(altitude: 1500, onGround: false);
        ac.Phases!.Add(new LandingPhase());

        CommandResult result = verb switch
        {
            "TG" => PatternCommandHandler.TrySetupTouchAndGo(ac, null, OptionPatternModifier.None, TestDispatch.Context(Random.Shared)),
            "SG" => PatternCommandHandler.TrySetupStopAndGo(ac, OptionPatternModifier.None, TestDispatch.Context(Random.Shared)),
            "LA" => PatternCommandHandler.TrySetupLowApproach(ac, OptionPatternModifier.None, TestDispatch.Context(Random.Shared), null, null),
            "COPT" => PatternCommandHandler.TrySetupClearedForOption(ac, OptionPatternModifier.None, TestDispatch.Context(Random.Shared)),
            _ => throw new Xunit.Sdk.XunitException($"Unknown verb: {verb}"),
        };

        Assert.True(result.Success);
        Assert.Equal(expectedClearance, ac.Phases.LandingClearance);
    }

    // -------------------------------------------------------------------------
    // TG <rwy> — the named landing runway must be the one the aircraft is assigned
    // -------------------------------------------------------------------------

    private static AircraftState MakeAircraftOnOak28L(out PhaseList phases)
    {
        RunwayInfo? runway = Yaat.Sim.Data.NavigationDatabase.Instance.GetRunway("KOAK", "28L");
        Assert.NotNull(runway);
        AircraftState ac = MakeAircraftWithCircuit(PatternEntryLeg.Downwind, runway, out phases);
        ac.FlightPlan.Destination = "KOAK";
        return ac;
    }

    [Fact]
    public void TouchAndGo_NamingAnotherRunway_IsRefusedAndLeavesTheClearanceUnset()
    {
        AircraftState ac = MakeAircraftOnOak28L(out PhaseList phases);
        Type lastPhaseBefore = phases.Phases[^1].GetType();

        CommandResult result = CommandDispatcher.Dispatch(CommandParser.Parse("TG 30").Value!, ac, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Equal($"Cannot clear for runway 30 — {ac.Callsign} is established for runway 28L", result.Message);
        Assert.Null(phases.LandingClearance);
        Assert.Null(phases.ClearedRunwayId);
        Assert.Equal(lastPhaseBefore, phases.Phases[^1].GetType());
    }

    [Fact]
    public void TouchAndGo_NamingTheAssignedRunway_IsAccepted()
    {
        AircraftState ac = MakeAircraftOnOak28L(out PhaseList phases);

        CommandResult result = CommandDispatcher.Dispatch(CommandParser.Parse("TG 28L").Value!, ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, result.Message);
        Assert.Equal(ClearanceType.ClearedTouchAndGo, phases.LandingClearance);
        Assert.Equal("28L", phases.ClearedRunwayId);
    }

    /// <summary>
    /// A pattern modifier on a refused clearance changes nothing: the landing-runway check runs before the
    /// modifier is applied, so no pattern runway or direction is adopted from the refused command.
    /// </summary>
    [Fact]
    public void TouchAndGo_NamingAnotherRunway_WithAPatternModifier_LeavesThePatternUnchanged()
    {
        AircraftState ac = MakeAircraftOnOak28L(out PhaseList phases);
        RunwayInfo? patternRunwayBefore = phases.PatternRunway;
        PatternDirection? phaseDirectionBefore = phases.TrafficDirection;
        PatternDirection? patternDirectionBefore = ac.Pattern.TrafficDirection;

        CommandResult result = CommandDispatcher.Dispatch(CommandParser.Parse("TG 30 MRT 28R").Value!, ac, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Equal($"Cannot clear for runway 30 — {ac.Callsign} is established for runway 28L", result.Message);
        Assert.Equal(patternRunwayBefore, phases.PatternRunway);
        Assert.Equal(phaseDirectionBefore, phases.TrafficDirection);
        Assert.Equal(patternDirectionBefore, ac.Pattern.TrafficDirection);
    }

    /// <summary>
    /// With no PhaseList yet, the clearance attaches to the queued pattern entry, so the mismatch is the
    /// entry's runway: TG 30 while ERD 28R sits behind DCT VPCOL is refused and arms nothing.
    /// </summary>
    [Fact]
    public void TouchAndGo_NamingAnotherRunway_BeforeTheQueuedEntryBuildsThePattern_IsRefused()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        var aircraft = new AircraftState
        {
            Callsign = "TG518",
            AircraftType = "DA62",
            Position = new LatLon(37.66, -122.16),
            TrueHeading = new TrueHeading(280),
            TrueTrack = new TrueHeading(280),
            Altitude = 2000,
            IndicatedAirspeed = 110,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KOAK",
                Destination = "KOAK",
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(2000),
                CruiseSpeed = 150,
            },
        };
        engine.World.AddAircraft(aircraft);

        Assert.True(engine.SendCommand("TG518", "DCT VPCOL; ERD 28R").Success);

        CommandResult result = engine.SendCommand("TG518", "TG 30");

        Assert.False(result.Success);
        Assert.Equal(
            "Cannot clear for runway 30 — TG518 is queued to enter the pattern for runway 28R — re-issue the entry for runway 30, or CLC first",
            result.Message
        );
        AircraftState? queued = engine.FindAircraft("TG518");
        Assert.NotNull(queued);
        Assert.Null(queued.Pattern.PendingLandingClearance);
    }

    [Fact]
    public void TryClearedToLand_OnGround_Fails()
    {
        // Cannot clear an aircraft to land while it's on the ground (taxiing,
        // pushed back, post-landing). Real ATC: CLAND is for inbound traffic
        // on or being vectored to an approach.
        AircraftState ac = MakeAircraft(altitude: 100, onGround: true);

        CommandResult result = PatternCommandHandler.TryClearedToLand(new ClearedToLandCommand(), ac, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("on the ground", result.Message!);
        Assert.Null(ac.Phases!.LandingClearance);
    }

    [Fact]
    public void TryClearedToLand_NoAssignedRunway_Fails()
    {
        // Without an assigned runway the clearance has no target — silently
        // storing it as null was the prior bug (ClearedRunwayId would be null).
        AircraftState ac = MakeAircraft(altitude: 1500, onGround: false);
        ac.Phases!.AssignedRunway = null;

        CommandResult result = PatternCommandHandler.TryClearedToLand(new ClearedToLandCommand(), ac, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("no runway assigned", result.Message!, System.StringComparison.OrdinalIgnoreCase);
        Assert.Null(ac.Phases.LandingClearance);
    }

    // -------------------------------------------------------------------------
    // TryEnterPattern — airborne gate
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(PatternEntryLeg.Downwind)]
    [InlineData(PatternEntryLeg.Crosswind)]
    [InlineData(PatternEntryLeg.Base)]
    [InlineData(PatternEntryLeg.Final)]
    [InlineData(PatternEntryLeg.Upwind)]
    public void TryEnterPattern_OnGround_Fails(PatternEntryLeg entryLeg)
    {
        // Pattern entry only makes sense airborne. Closed-traffic departures
        // should come via CTO MLT/MRT, not via ERD/ELD/etc on a ground aircraft.
        AircraftState ac = MakeAircraft(altitude: 100, onGround: true);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = entryLeg,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("airborne", result.Message!, System.StringComparison.OrdinalIgnoreCase);
    }
}
