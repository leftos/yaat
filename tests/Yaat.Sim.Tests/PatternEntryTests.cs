using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
/// <summary>
/// Tests that pattern entry commands (ERD, ERB, EF, etc.) build the correct
/// phase sequence including PatternEntryPhase for distant aircraft.
/// Uses OAK runway 28R geometry for realistic positions.
///
/// OAK 28R: heading ~292°, threshold at east end, departure end at west end.
/// Right pattern: crosswind heading 22° (NNE), pattern side is north/northeast.
/// Left pattern: crosswind heading 202° (SSW), pattern side is south/southwest.
///
/// Wrong-side detection uses AlongTrackDistanceNm along the crosswind heading.
/// The crosswind axis is perpendicular to the runway. Aircraft with negative
/// projection on this axis are on the wrong side and need a midfield crossing.
/// </summary>
public sealed class PatternEntryTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly IDisposable _navDbScope;

    public PatternEntryTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
        _navDbScope = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(MakeOak28R(), MakeSfo28R(), MakeRunway12()));
    }

    public void Dispose() => _navDbScope.Dispose();

    // OAK runway 28R: heading ~292°, elevation 9ft
    // Threshold at east end, departure end at west end
    private static RunwayInfo MakeOak28R()
    {
        return TestRunwayFactory.Make(
            designator: "28R",
            airportId: "KOAK",
            thresholdLat: 37.72152,
            thresholdLon: -122.20065,
            endLat: 37.73089,
            endLon: -122.21926,
            heading: 292,
            elevationFt: 9,
            widthFt: 150
        );
    }

    /// <summary>
    /// OAK 28R with the low pattern the airport authors on the real 28L — 600 ft AGL. A turbine's
    /// AIM 4-3-3.a.2 entry crossing (field + 1,500 ft) then sits 400 ft above the circuit, so a wrong-side
    /// turbine join still gets the <see cref="TeardropReentryPhase"/> that sheds it. At an unauthored field
    /// the turbine TPA is itself the entry height, the crossing has nothing to shed, and no teardrop is
    /// inserted (<c>PatternBuilder.BuildFieldCrossingPrefix</c>).
    /// </summary>
    private static AirportGroundLayout MakeAuthoredLowPatternLayout() =>
        new()
        {
            AirportId = "KOAK",
            Runways =
            [
                new GroundRunway
                {
                    Name = "28R - 10L",
                    Coordinates = [],
                    WidthFt = 150,
                    PatternAltitudeAglFt = 600,
                    PatternSizeNm = null,
                },
                new GroundRunway
                {
                    Name = "28L - 10R",
                    Coordinates = [],
                    WidthFt = 150,
                    PatternAltitudeAglFt = 600,
                    PatternSizeNm = null,
                },
            ],
        };

    /// <summary>
    /// KOAK 28L from the real navdata, rebuilt on the fixture's airport id and field elevation so it sits in
    /// the same scoped airport as <see cref="MakeOak28R"/>.
    /// </summary>
    private static RunwayInfo MakeOak28L()
    {
        RunwayInfo real =
            TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found in the test navdata");
        return TestRunwayFactory.Make(
            designator: "28L",
            airportId: "KOAK",
            thresholdLat: real.ThresholdLatitude,
            thresholdLon: real.ThresholdLongitude,
            endLat: real.EndLatitude,
            endLon: real.EndLongitude,
            heading: real.TrueHeading.Degrees,
            elevationFt: 9,
            widthFt: real.WidthFt
        );
    }

    /// <summary>
    /// The fixture's navdb with KOAK 28L added, for the option-clearance tests whose pattern runway is 28L. Kept
    /// out of the class-wide scope: a parallel changes the inferred pattern side every other test here relies on.
    /// </summary>
    private static IDisposable ScopeWithOak28L() =>
        NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(MakeOak28R(), MakeOak28L(), MakeSfo28R(), MakeRunway12()));

    private static AircraftState MakeAircraft(double lat, double lon, double alt, double heading)
    {
        return new AircraftState
        {
            Callsign = "N775JW",
            AircraftType = "C182",
            Position = new LatLon(lat, lon),
            Altitude = alt,
            TrueHeading = new TrueHeading(heading),
            IndicatedAirspeed = 120,
            IsOnGround = false,
            Phases = new PhaseList(),
        };
    }

    /// <summary>Category as resolved by the handler (may differ from Piston if AircraftCategorization uninitialized).</summary>
    private static AircraftCategory ResolvedCategory => AircraftCategorization.Categorize("C182");

    private void DumpPhases(AircraftState aircraft)
    {
        List<Phase> phases = aircraft.Phases!.Phases;
        _output.WriteLine($"Phases ({phases.Count}):");
        foreach (Phase p in phases)
        {
            _output.WriteLine($"  {p.GetType().Name}: {p.Name}");
        }
    }

    // ───────────────────────────────────────────────────────────────────────
    // Basic downwind entry (from various directions)
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERD_FromNorth10nm_InsertsPatternEntryPhase()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.87, -122.22, 3500, 180); // 10nm north, heading south

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);

        List<Phase> phases = aircraft.Phases.Phases;
        DumpPhases(aircraft);

        // First phase should be PatternEntryPhase (aircraft is far from pattern)
        Assert.IsType<PatternEntryPhase>(phases[0]);
        var entry = (PatternEntryPhase)phases[0];

        // Entry point should be near the downwind abeam point (midfield per AIM 4-3-3)
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        double distToAbeam = GeoMath.DistanceNm(entry.EntryLat, entry.EntryLon, waypoints.DownwindAbeamLat, waypoints.DownwindAbeamLon);
        _output.WriteLine($"Entry point dist to DownwindAbeam: {distToAbeam:F3}nm");
        Assert.True(distToAbeam < 0.1, $"Entry point should be at the abeam point. Dist: {distToAbeam:F3}nm");

        // Second phase should be DownwindPhase
        Assert.IsType<DownwindPhase>(phases[1]);

        // Should end with FinalApproachPhase + LandingPhase
        Assert.IsType<FinalApproachPhase>(phases[^2]);
    }

    [Fact]
    public void ERD_FromSouth5nm_WrongSide_MidfieldCrossing()
    {
        RunwayInfo runway = MakeOak28R();
        // 5nm south of OAK — for right pattern, pattern is to the north
        // South is the WRONG side
        AircraftState aircraft = MakeAircraft(37.65, -122.20, 2500, 360);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        Assert.IsType<DownwindPhase>(aircraft.Phases.Phases[1]);
        Assert.Contains("crossing midfield", result.Message);
    }

    [Fact]
    public void ERD_FromEast8nm_InsertsPatternEntryPhase()
    {
        RunwayInfo runway = MakeOak28R();
        // 8nm east of threshold (approach side), heading west
        // East projects positively on crosswind axis (22° NNE) → correct side for right pattern
        AircraftState aircraft = MakeAircraft(37.72, -122.07, 3000, 270);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        Assert.IsType<DownwindPhase>(aircraft.Phases.Phases[1]);
    }

    [Fact]
    public void ERD_FromWest6nm_WrongSide_MidfieldCrossing()
    {
        RunwayInfo runway = MakeOak28R();
        // 6nm west of airport — projects negatively on crosswind axis (22° NNE)
        // because west has large negative east-component. Wrong side for right pattern.
        AircraftState aircraft = MakeAircraft(37.73, -122.32, 2500, 90);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        // West is wrong side for right pattern on 292° heading
        Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
    }

    [Fact]
    public void ERD_NearbyAircraft_NoPatternEntryPhase()
    {
        RunwayInfo runway = MakeOak28R();
        // Aircraft already near the downwind abeam point (midfield entry per AIM 4-3-3)
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        AircraftState aircraft = MakeAircraft(waypoints.DownwindAbeamLat + 0.005, waypoints.DownwindAbeamLon, waypoints.PatternAltitude, 112);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        // Should NOT have PatternEntryPhase since aircraft is already near the pattern
        Assert.IsType<DownwindPhase>(aircraft.Phases!.Phases[0]);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Left pattern downwind entries
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ELD_FromNorth8nm_LeftPattern_WrongSide_MidfieldCrossing()
    {
        RunwayInfo runway = MakeOak28R();
        // Left pattern: crosswind heading 202° (SSW), pattern side is south/southwest
        // North is WRONG side for left pattern
        AircraftState aircraft = MakeAircraft(37.85, -122.20, 3000, 180);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        Assert.Contains("crossing midfield", result.Message);
    }

    [Fact]
    public void ELD_FromSouth8nm_LeftPattern_CorrectSide()
    {
        RunwayInfo runway = MakeOak28R();
        // Left pattern: pattern is to the south → south is correct side
        AircraftState aircraft = MakeAircraft(37.60, -122.20, 3000, 360);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        Assert.IsType<DownwindPhase>(aircraft.Phases.Phases[1]);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Base leg entries (from various directions)
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERB_NoDistance_From8nmEast_SkipsPatternEntry_UsesDerivedFinalDistance()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.80, -122.10, 3000, 270); // 8nm east, heading west (NNE of centerline, on approach side)

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        // ERB without a distance now enters base perpendicular from the aircraft's
        // current position: no PatternEntryPhase, BasePhase first with a derived
        // FinalDistanceNm equal to the aircraft's along-track distance (~2.6nm here).
        Assert.IsType<BasePhase>(aircraft.Phases!.Phases[0]);
        var basePhase = (BasePhase)aircraft.Phases.Phases[0];
        Assert.NotNull(basePhase.FinalDistanceNm);
        Assert.InRange(basePhase.FinalDistanceNm!.Value, 2.0, 3.5);
    }

    [Fact]
    public void ERB_FromSouth_WrongSide_MidfieldCrossing()
    {
        RunwayInfo runway = MakeOak28R();
        // South is wrong side for right pattern base entry
        AircraftState aircraft = MakeAircraft(37.65, -122.20, 2500, 360);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
    }

    [Fact]
    public void ERB_3nm_Final_EntryPointFurtherOut()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.80, -122.10, 3000, 270); // 8nm east

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = 3.0,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);

        var entry = (PatternEntryPhase)aircraft.Phases.Phases[0];
        double distToThreshold = GeoMath.DistanceNm(entry.EntryLat, entry.EntryLon, runway.ThresholdLatitude, runway.ThresholdLongitude);
        _output.WriteLine($"Entry with 3nm final: dist to threshold: {distToThreshold:F2}nm");

        // Entry should be roughly 3nm from threshold (plus lateral offset)
        Assert.True(distToThreshold > 2.5, $"Entry should be >2.5nm from threshold with 3nm final, got {distToThreshold:F2}nm");
    }

    // ───────────────────────────────────────────────────────────────────────
    // Straight-in final entries
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void EF_From6nmOnFinal_HasPatternEntryPhase()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.68, -122.14, 2000, 292);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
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

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases.Phases[1]);
    }

    [Fact]
    public void EF_FromNorth_StraightIn()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.85, -122.20, 3000, 180);

        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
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

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases.Phases[1]);
    }

    [Fact]
    public void EnterFinal_Caption_IsMakeStraightIn()
    {
        // 7110.65 §3-10-1.a "MAKE STRAIGHT-IN"; the runway is a separate item of the landing
        // information (§3-10-1.b), so the readback states it after as ", Runway 28R", which the
        // describer says in the same words.
        Assert.Equal("Make straight in, Runway 28R", CommandDescriber.DescribeNatural(new EnterFinalCommand("28R")));
        Assert.Equal("Make straight in", CommandDescriber.DescribeNatural(new EnterFinalCommand()));
    }

    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void DownwindEntryPoint_IsAtMidfieldAbeam_NotDepartureEnd()
    {
        RunwayInfo runway = MakeOak28R();
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );

        AircraftState aircraft = MakeAircraft(37.87, -122.22, 3500, 180);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        var entry = (PatternEntryPhase)aircraft.Phases!.Phases[0];

        double distToAbeam = GeoMath.DistanceNm(entry.EntryLat, entry.EntryLon, waypoints.DownwindAbeamLat, waypoints.DownwindAbeamLon);
        double distToStart = GeoMath.DistanceNm(entry.EntryLat, entry.EntryLon, waypoints.DownwindStartLat, waypoints.DownwindStartLon);

        _output.WriteLine($"Entry dist to DownwindAbeam: {distToAbeam:F3}nm");
        _output.WriteLine($"Entry dist to DownwindStart: {distToStart:F3}nm");

        Assert.True(distToAbeam < 0.01, $"Entry should match DownwindAbeam exactly, dist: {distToAbeam:F4}nm");
        Assert.True(distToStart > distToAbeam, "Entry should be closer to DownwindAbeam than DownwindStart");
    }

    [Fact]
    public void PatternEntryPhase_SetsCorrectAltitude()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.87, -122.22, 3500, 180);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        var entry = (PatternEntryPhase)aircraft.Phases!.Phases[0];
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );

        // Pattern altitude = field elevation + AGL for the resolved category
        double expectedAlt = 9 + CategoryPerformance.PatternAltitudeAgl(ResolvedCategory);
        Assert.Equal(expectedAlt, entry.PatternAltitude);
        Assert.Equal(waypoints.PatternAltitude, entry.PatternAltitude);
        _output.WriteLine(
            $"Pattern altitude: {entry.PatternAltitude:F0}ft (field {runway.ElevationFt:F0} + {CategoryPerformance.PatternAltitudeAgl(ResolvedCategory):F0} AGL)"
        );
    }

    // ───────────────────────────────────────────────────────────────────────
    // Comprehensive directional tests — 8 compass directions
    //
    // Right pattern on 292°: crosswind axis is 22° (NNE).
    // Positive projection = correct (pattern) side.
    // Aircraft far off on the west or south side project negatively.
    //
    // Left pattern on 292°: crosswind axis is 202° (SSW).
    // Positive projection = correct (pattern) side.
    // Aircraft far off on the north or east side project negatively.
    // ───────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("N", 37.87, -122.21, 180, false)] // North → NNE projection positive → correct
    [InlineData("NE", 37.83, -122.10, 225, false)] // NE → positive → correct
    [InlineData("E", 37.72, -122.07, 270, false)] // East → positive → correct
    [InlineData("SE", 37.65, -122.10, 315, true)] // SE → negative → wrong
    [InlineData("S", 37.63, -122.21, 0, true)] // South → negative → wrong
    [InlineData("SW", 37.65, -122.32, 45, true)] // SW → negative → wrong
    [InlineData("W", 37.73, -122.33, 90, true)] // West → negative → wrong
    [InlineData("NW", 37.82, -122.30, 135, false)] // NW → positive → correct
    public void ERD_RightPattern_FromAllDirections(string dir, double lat, double lon, double hdg, bool expectWrongSide)
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(lat, lon, 3000, hdg);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, $"[{dir}] Entry should succeed: {result.Message}");
        DumpPhases(aircraft);

        List<Phase> phases = aircraft.Phases!.Phases;

        if (expectWrongSide)
        {
            Assert.IsType<MidfieldCrossingPhase>(phases[0]);
            _output.WriteLine($"[{dir}] Correctly detected wrong side → midfield crossing");
        }
        else
        {
            Assert.IsType<PatternEntryPhase>(phases[0]);
            _output.WriteLine($"[{dir}] Correctly detected correct side → pattern entry");
        }

        // All should end with approach and landing phases
        Assert.IsType<FinalApproachPhase>(phases[^2]);
    }

    [Theory]
    [InlineData("N", 37.87, -122.21, 180, true)] // North → SSW projection negative → wrong
    [InlineData("NE", 37.83, -122.10, 225, true)] // NE → negative → wrong
    [InlineData("E", 37.72, -122.07, 270, true)] // East → negative → wrong
    [InlineData("SE", 37.65, -122.10, 315, false)] // SE → positive → correct
    [InlineData("S", 37.63, -122.21, 0, false)] // South → positive → correct
    [InlineData("SW", 37.65, -122.32, 45, false)] // SW → positive → correct
    [InlineData("W", 37.73, -122.33, 90, false)] // West → positive → correct
    [InlineData("NW", 37.82, -122.30, 135, true)] // NW → negative → wrong
    public void ELD_LeftPattern_FromAllDirections(string dir, double lat, double lon, double hdg, bool expectWrongSide)
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(lat, lon, 3000, hdg);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, $"[{dir}] Entry should succeed: {result.Message}");
        DumpPhases(aircraft);

        List<Phase> phases = aircraft.Phases!.Phases;

        if (expectWrongSide)
        {
            Assert.IsType<MidfieldCrossingPhase>(phases[0]);
            _output.WriteLine($"[{dir}] Correctly detected wrong side → midfield crossing");
        }
        else
        {
            Assert.IsType<PatternEntryPhase>(phases[0]);
            _output.WriteLine($"[{dir}] Correctly detected correct side → pattern entry");
        }

        Assert.IsType<FinalApproachPhase>(phases[^2]);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Phase sequence validation
    // ───────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(PatternEntryLeg.Downwind, typeof(DownwindPhase))]
    [InlineData(PatternEntryLeg.Final, typeof(FinalApproachPhase))]
    public void EntryLeg_ProducesCorrectFirstPatternPhase(PatternEntryLeg leg, Type expectedPhase)
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.87, -122.22, 3500, 180);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = leg,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        DumpPhases(aircraft);
        List<Phase> phases = aircraft.Phases!.Phases;

        Assert.IsType<PatternEntryPhase>(phases[0]);

        if (leg == PatternEntryLeg.Final)
        {
            Assert.IsType<FinalApproachPhase>(phases[1]);
        }
        else
        {
            Assert.IsType(expectedPhase, phases[1], exactMatch: false);
        }
    }

    [Fact]
    public void DownwindEntry_HasCorrectFullSequence()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.87, -122.22, 3500, 180);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);

        // Expected: PatternEntry → Downwind → Base → FinalApproach → Landing
        Assert.Equal(5, phases.Count);
        Assert.IsType<PatternEntryPhase>(phases[0]);
        Assert.IsType<DownwindPhase>(phases[1]);
        Assert.IsType<BasePhase>(phases[2]);
        Assert.IsType<FinalApproachPhase>(phases[3]);
        Assert.IsType<LandingPhase>(phases[4]);
    }

    [Fact]
    public void BaseEntry_HasCorrectSequence()
    {
        RunwayInfo runway = MakeOak28R();
        // ERB-no-distance requires aircraft on the approach side (along-track > 0.5nm).
        // (37.80, -122.10) is 8nm NE of the threshold → ~2.6nm along-track, ~5.9nm cross-track.
        AircraftState aircraft = MakeAircraft(37.80, -122.10, 3000, 270);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);

        // New ERB-no-distance behavior: no PatternEntryPhase; BasePhase starts from aircraft's present position.
        Assert.Equal(3, phases.Count);
        Assert.IsType<BasePhase>(phases[0]);
        Assert.IsType<FinalApproachPhase>(phases[1]);
        Assert.IsType<LandingPhase>(phases[2]);
    }

    [Fact]
    public void FinalEntry_HasCorrectSequence()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.87, -122.22, 3500, 180);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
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

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);

        Assert.Equal(3, phases.Count);
        Assert.IsType<PatternEntryPhase>(phases[0]);
        Assert.IsType<FinalApproachPhase>(phases[1]);
        Assert.IsType<LandingPhase>(phases[2]);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Midfield crossing validation
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void MidfieldCrossing_RightPattern_HasCorrectWaypoints()
    {
        RunwayInfo runway = MakeOak28R();
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );

        // South of airport — wrong side for right pattern (pattern is north)
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        MidfieldCrossingPhase mc = Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        Assert.NotNull(mc.Waypoints);
        Assert.Equal(PatternDirection.Right, mc.Waypoints!.Direction);

        _output.WriteLine($"Pattern alt: {waypoints.PatternAltitude:F0}, crossing alt target: {waypoints.PatternAltitude + 500:F0}");
    }

    [Fact]
    public void MidfieldCrossing_LeftPattern_HasCorrectWaypoints()
    {
        RunwayInfo runway = MakeOak28R();

        // North of airport — wrong side for left pattern (pattern is south)
        AircraftState aircraft = MakeAircraft(37.87, -122.21, 3000, 180);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        DumpPhases(aircraft);

        Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        Assert.IsType<DownwindPhase>(aircraft.Phases.Phases[1]);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Pattern geometry validation
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void PatternGeometry_LeftPattern_TurnsAreLeft()
    {
        RunwayInfo runway = MakeOak28R();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, AircraftCategory.Piston, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );

        // For left pattern on runway heading 292:
        // Upwind = 292, Crosswind = 292 - 90 = 202, Downwind = 112, Base = 112 - 90 = 22
        Assert.Equal(292, wp.UpwindHeading.Degrees);
        Assert.Equal(202, wp.CrosswindHeading.Degrees);
        Assert.Equal(112, wp.DownwindHeading.Degrees);
        Assert.Equal(22, wp.BaseHeading.Degrees);
        Assert.Equal(292, wp.FinalHeading.Degrees);
        Assert.Equal(PatternDirection.Left, wp.Direction);
    }

    [Fact]
    public void PatternGeometry_RightPattern_TurnsAreRight()
    {
        RunwayInfo runway = MakeOak28R();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, AircraftCategory.Piston, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );

        // For right pattern on runway heading 292:
        // Upwind = 292, Crosswind = 292 + 90 = 22, Downwind = 112, Base = 112 + 90 = 202
        Assert.Equal(292, wp.UpwindHeading.Degrees);
        Assert.Equal(22, wp.CrosswindHeading.Degrees);
        Assert.Equal(112, wp.DownwindHeading.Degrees);
        Assert.Equal(202, wp.BaseHeading.Degrees);
        Assert.Equal(292, wp.FinalHeading.Degrees);
        Assert.Equal(PatternDirection.Right, wp.Direction);
    }

    [Fact]
    public void PatternGeometry_DownwindAbeam_IsAbeamThreshold()
    {
        RunwayInfo runway = MakeOak28R();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, AircraftCategory.Piston, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );

        double distToThreshold = GeoMath.DistanceNm(wp.DownwindAbeamLat, wp.DownwindAbeamLon, wp.ThresholdLat, wp.ThresholdLon);
        double expectedSize = CategoryPerformance.PatternSizeNm(AircraftCategory.Piston);
        _output.WriteLine($"DownwindAbeam dist to threshold: {distToThreshold:F3}nm, expected: {expectedSize:F3}nm");

        Assert.InRange(distToThreshold, expectedSize - 0.05, expectedSize + 0.05);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Closed traffic (takeoff into pattern)
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void CTO_MRT_ReplacesInitialClimbWithPatternPhases()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(runway.ThresholdLatitude, runway.ThresholdLongitude, 9, 292);
        aircraft.IsOnGround = true;
        aircraft.IndicatedAirspeed = 0;

        var phases = new PhaseList { AssignedRunway = runway };
        phases.Add(new LinedUpAndWaitingPhase());
        phases.Add(new TakeoffPhase());
        phases.Add(new InitialClimbPhase());
        aircraft.Phases = phases;

        var cto = new ClearedForTakeoffCommand(new ClosedTrafficDeparture(PatternDirection.Right, null, null));

        var luaw = (LinedUpAndWaitingPhase)phases.Phases[0];
        CommandResult result = DepartureClearanceHandler.TryClearedForTakeoff(cto, aircraft, luaw, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        List<Phase> allPhases = aircraft.Phases.Phases;

        // InitialClimbPhase should have been removed for closed traffic
        Assert.DoesNotContain(allPhases, p => p is InitialClimbPhase);

        // Should have pattern phases
        Assert.Contains(allPhases, p => p is UpwindPhase);
        Assert.Contains(allPhases, p => p is CrosswindPhase);
        Assert.Contains(allPhases, p => p is DownwindPhase);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Edge cases
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERD_NoRunway_Fails()
    {
        AircraftState aircraft = MakeAircraft(37.87, -122.22, 3500, 180);
        aircraft.Phases = new PhaseList();

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = null,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("runway", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ERD_OnGround_Rejected()
    {
        // Pattern entry on the ground would clobber the taxi/takeoff sequence
        // and doesn't match real ATC: closed traffic comes via CTO MLT/MRT
        // (ApplyClosedTraffic), not via ERD/ELD on a ground aircraft.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.87, -122.22, 9, 180);
        aircraft.IsOnGround = true;
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("airborne", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ERD_VeryClose_1nm_NoPatternEntryPhase()
    {
        RunwayInfo runway = MakeOak28R();
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );

        // Place aircraft 0.8nm from the entry point (under 1nm threshold), on correct side
        // Move slightly toward the runway from the abeam point (stays on pattern side)
        double bearingToThreshold = GeoMath.BearingTo(
            waypoints.DownwindAbeamLat,
            waypoints.DownwindAbeamLon,
            runway.ThresholdLatitude,
            runway.ThresholdLongitude
        );
        (double Lat, double Lon) nearEntry = GeoMath.ProjectPoint(
            waypoints.DownwindAbeamLat,
            waypoints.DownwindAbeamLon,
            new TrueHeading(bearingToThreshold),
            0.3
        );
        AircraftState aircraft = MakeAircraft(nearEntry.Lat, nearEntry.Lon, waypoints.PatternAltitude, 112);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        // Should skip PatternEntryPhase when close to entry point
        Assert.IsType<DownwindPhase>(aircraft.Phases!.Phases[0]);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Different runway — SFO 28R (heading ~284°) for variety
    // ───────────────────────────────────────────────────────────────────────

    private static RunwayInfo MakeSfo28R()
    {
        return TestRunwayFactory.Make(
            designator: "28R",
            airportId: "KSFO",
            thresholdLat: 37.61348,
            thresholdLon: -122.35738,
            endLat: 37.62837,
            endLon: -122.39305,
            heading: 284,
            elevationFt: 13,
            widthFt: 200
        );
    }

    [Fact]
    public void SFO_ERD_FromSouth_RightPattern_WrongSide()
    {
        RunwayInfo runway = MakeSfo28R();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(runway));
        // SFO 28R heading 284°, right pattern → pattern is to the north
        // South is wrong side for right pattern
        AircraftState aircraft = MakeAircraft(37.50, -122.37, 3000, 0);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
    }

    [Fact]
    public void SFO_ELD_FromSouth_LeftPattern_CorrectSide()
    {
        RunwayInfo runway = MakeSfo28R();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(runway));
        // SFO 28R heading 284°, left pattern → pattern is to the south
        // South is correct side for left pattern
        AircraftState aircraft = MakeAircraft(37.50, -122.37, 3000, 0);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Different runway heading — runway 12 (heading ~120°) for variety
    // ───────────────────────────────────────────────────────────────────────

    private static RunwayInfo MakeRunway12()
    {
        return TestRunwayFactory.Make(
            designator: "12",
            airportId: "KTEST",
            thresholdLat: 37.75,
            thresholdLon: -122.25,
            endLat: 37.74,
            endLon: -122.235,
            heading: 120,
            elevationFt: 50,
            widthFt: 150
        );
    }

    [Theory]
    [InlineData("N", 37.85, -122.25, 180, false)] // North → left of 120° runway → left pattern side ✓
    [InlineData("S", 37.65, -122.25, 0, true)] // South → right of 120° runway → wrong side for left ✓
    [InlineData("E", 37.75, -122.15, 270, false)] // East → positive on 30° axis → correct side for left
    [InlineData("W", 37.75, -122.35, 90, true)] // West → negative on 30° axis → wrong side for left
    public void Runway12_LeftPattern_WrongSideDetection(string dir, double lat, double lon, double hdg, bool expectWrongSide)
    {
        RunwayInfo runway = MakeRunway12();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(runway));
        AircraftState aircraft = MakeAircraft(lat, lon, 2500, hdg);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "12",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, $"[{dir}] Entry should succeed: {result.Message}");
        DumpPhases(aircraft);

        if (expectWrongSide)
        {
            Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        }
        else
        {
            Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        }
    }

    // ───────────────────────────────────────────────────────────────────────
    // 45° midfield entry selection (AIM 4-3-3)
    //
    // ERD/ELD should prefer a 45° intercept lead-in (from the outside of the
    // pattern, at 45° to the downwind leg) when that requires less maneuvering
    // than a straight-in join to the extended downwind leg. The extended-downwind
    // lead-in is preserved for upwind-aligned aircraft.
    //
    // Right pattern:  entry heading = downwind + 45°, lead-in bearing from abeam = (entry + 180°)
    // Left pattern:   entry heading = downwind - 45°, lead-in bearing from abeam = (entry + 180°)
    // Lead-in distance for 45° entry = 50% of runway length.
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERD_AircraftDownwindOfAbeam_Picks45DegreeLeadIn()
    {
        // VPMOR-like: aircraft east of KOAK heading west. The extended-downwind
        // lead-in would be west of abeam (reverse of downwind heading 112°, i.e. 292°),
        // forcing a near-U-turn at the lead-in and flying past the field.
        // 45° entry lead-in is NNW of abeam (reverse of entry heading 157°, i.e. 337°).
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.72, -122.00, 3000, 270); // ~10nm east, heading west
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        PatternEntryPhase entry = Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        Assert.NotNull(entry.LeadInLat);
        Assert.NotNull(entry.LeadInLon);

        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        double bearingAbeamToLeadIn = GeoMath.BearingTo(wp.DownwindAbeamLat, wp.DownwindAbeamLon, entry.LeadInLat!.Value, entry.LeadInLon!.Value);
        double expected45Bearing = new TrueHeading(wp.DownwindHeading.Degrees + 45.0 + 180.0).Degrees; // 337° for OAK 28R right
        double expectedXDWBearing = wp.DownwindHeading.ToReciprocal().Degrees; // 292° for OAK 28R

        _output.WriteLine(
            $"Lead-in bearing from abeam: {bearingAbeamToLeadIn:F1}° (45° expects {expected45Bearing:F1}°, XDW expects {expectedXDWBearing:F1}°)"
        );

        double distTo45 = GeoMath.AbsBearingDifference(bearingAbeamToLeadIn, expected45Bearing);
        double distToXDW = GeoMath.AbsBearingDifference(bearingAbeamToLeadIn, expectedXDWBearing);
        Assert.True(
            distTo45 < distToXDW,
            $"Lead-in should be on 45° side of abeam. 45° side ({expected45Bearing:F0}°) off by {distTo45:F1}°; XDW side ({expectedXDWBearing:F0}°) off by {distToXDW:F1}°."
        );
    }

    [Fact]
    public void ELD_AircraftDownwindOfAbeam_Picks45DegreeLeadIn()
    {
        // Left pattern mirror: aircraft southeast of KOAK heading west.
        // Left pattern downwind is south of runway. Extended-downwind lead-in
        // would force a near-U-turn. 45° entry lead-in is SW of abeam
        // (reverse of entry heading 67°, i.e. 247°).
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.65, -122.00, 3000, 270); // SE of field, heading west, correct side for left pattern
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        PatternEntryPhase entry = Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        Assert.NotNull(entry.LeadInLat);
        Assert.NotNull(entry.LeadInLon);

        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        double bearingAbeamToLeadIn = GeoMath.BearingTo(wp.DownwindAbeamLat, wp.DownwindAbeamLon, entry.LeadInLat!.Value, entry.LeadInLon!.Value);
        double expected45Bearing = new TrueHeading(wp.DownwindHeading.Degrees - 45.0 + 180.0).Degrees; // 247° for OAK 28R left
        double expectedXDWBearing = wp.DownwindHeading.ToReciprocal().Degrees;

        _output.WriteLine(
            $"Lead-in bearing from abeam: {bearingAbeamToLeadIn:F1}° (45° expects {expected45Bearing:F1}°, XDW expects {expectedXDWBearing:F1}°)"
        );

        double distTo45 = GeoMath.AbsBearingDifference(bearingAbeamToLeadIn, expected45Bearing);
        double distToXDW = GeoMath.AbsBearingDifference(bearingAbeamToLeadIn, expectedXDWBearing);
        Assert.True(
            distTo45 < distToXDW,
            $"Lead-in should be on 45° side of abeam. 45° side ({expected45Bearing:F0}°) off by {distTo45:F1}°; XDW side ({expectedXDWBearing:F0}°) off by {distToXDW:F1}°."
        );
    }

    [Fact]
    public void ERD_AircraftUpwindAligned_PicksExtendedDownwindLeadIn()
    {
        // Aircraft positioned ~5nm upwind of abeam, on the extended downwind leg,
        // heading downwind direction. Extended-downwind entry is a pure straight-in
        // (0° turns everywhere) — should be preferred over 45°.
        RunwayInfo runway = MakeOak28R();
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        (double Lat, double Lon) upwindPos = GeoMath.ProjectPoint(wp.DownwindAbeamLat, wp.DownwindAbeamLon, wp.DownwindHeading.ToReciprocal(), 5.0);
        AircraftState aircraft = MakeAircraft(upwindPos.Lat, upwindPos.Lon, wp.PatternAltitude, wp.DownwindHeading.Degrees);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        PatternEntryPhase entry = Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        Assert.NotNull(entry.LeadInLat);
        Assert.NotNull(entry.LeadInLon);

        double bearingAbeamToLeadIn = GeoMath.BearingTo(wp.DownwindAbeamLat, wp.DownwindAbeamLon, entry.LeadInLat!.Value, entry.LeadInLon!.Value);
        double expected45Bearing = new TrueHeading(wp.DownwindHeading.Degrees + 45.0 + 180.0).Degrees;
        double expectedXDWBearing = wp.DownwindHeading.ToReciprocal().Degrees;

        _output.WriteLine(
            $"Lead-in bearing from abeam: {bearingAbeamToLeadIn:F1}° (45° expects {expected45Bearing:F1}°, XDW expects {expectedXDWBearing:F1}°)"
        );

        double distTo45 = GeoMath.AbsBearingDifference(bearingAbeamToLeadIn, expected45Bearing);
        double distToXDW = GeoMath.AbsBearingDifference(bearingAbeamToLeadIn, expectedXDWBearing);
        Assert.True(
            distToXDW < distTo45,
            $"Upwind-aligned aircraft should pick extended-downwind lead-in. XDW side ({expectedXDWBearing:F0}°) off by {distToXDW:F1}°; 45° side ({expected45Bearing:F0}°) off by {distTo45:F1}°."
        );
    }

    [Fact]
    public void Erd_Piston_LeadInDistanceIs50PercentOfRunwayLength()
    {
        // Pistons get no floor — 0.5 × runway length is the stabilization distance.
        // For OAK 28R (6213ft) with a C182 (piston), that is ~0.511nm.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.72, -122.00, 3000, 270); // C182, VPMOR-like → 45° expected
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        var entry = (PatternEntryPhase)aircraft.Phases!.Phases[0];
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, ResolvedCategory, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        double distAbeamToLeadIn = GeoMath.DistanceNm(wp.DownwindAbeamLat, wp.DownwindAbeamLon, entry.LeadInLat!.Value, entry.LeadInLon!.Value);
        double expectedNm = runway.PavementLengthFt * 0.5 / 6076.12;

        _output.WriteLine($"Piston lead-in distance from abeam: {distAbeamToLeadIn:F3}nm (expected {expectedNm:F3}nm for 6213ft runway)");
        Assert.InRange(distAbeamToLeadIn, expectedNm - 0.03, expectedNm + 0.03);
    }

    [Fact]
    public void Erd_Turboprop_LeadInDistanceHas1_5nmFloor()
    {
        // Turboprops get a 1.5nm floor. For OAK 28R (6213ft), 0.5×length=0.511nm, so
        // the floor dominates: expect 1.5nm.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.72, -122.00, 3000, 270);
        aircraft.AircraftType = "DH8D"; // Dash 8-Q400 — turboprop
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        var entry = (PatternEntryPhase)aircraft.Phases!.Phases[0];
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        Assert.Equal(AircraftCategory.Turboprop, cat);
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, cat, "", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        double distAbeamToLeadIn = GeoMath.DistanceNm(wp.DownwindAbeamLat, wp.DownwindAbeamLon, entry.LeadInLat!.Value, entry.LeadInLon!.Value);

        _output.WriteLine($"Turboprop lead-in distance from abeam: {distAbeamToLeadIn:F3}nm (expected 1.5nm floor)");
        Assert.InRange(distAbeamToLeadIn, 1.47, 1.53);
    }

    [Fact]
    public void Erd_Jet_LeadInDistanceHas2_0nmFloor()
    {
        // Jets get a 2.0nm floor. For OAK 28R (6213ft), expect 2.0nm.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.72, -122.00, 3000, 270);
        aircraft.AircraftType = "B738"; // 737-800 — jet
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        var entry = (PatternEntryPhase)aircraft.Phases!.Phases[0];
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        Assert.Equal(AircraftCategory.Jet, cat);
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, cat, aircraft.AircraftType, aircraft.WindSpeedKts, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        double distAbeamToLeadIn = GeoMath.DistanceNm(wp.DownwindAbeamLat, wp.DownwindAbeamLon, entry.LeadInLat!.Value, entry.LeadInLon!.Value);

        _output.WriteLine($"Jet lead-in distance from abeam: {distAbeamToLeadIn:F3}nm (expected 2.0nm floor)");
        Assert.InRange(distAbeamToLeadIn, 1.97, 2.03);
    }

    [Fact]
    public void Erd_Jet_OnVeryLongRunway_LeadInDistanceIs50PercentOfLength()
    {
        // For a >4nm runway, 0.5×length > 2.0nm, so the floor stops binding.
        // SFO 28R is 11870ft = 1.95nm half-length, which is still under 2.0nm, so
        // the jet floor barely dominates. Use a synthesized runway-length test:
        // we pick a hypothetical 30000ft runway → half=2.47nm > 2.0 floor.
        const double ThresholdLat = 37.72152;
        const double ThresholdLon = -122.20065;
        const double HeadingDeg = 292;
        const double LengthFt = 30_000;
        // The runway's length is the distance between its ends, so project the far end out to it
        // rather than stating a length the coordinates don't back up.
        (double endLat, double endLon) = GeoMath.ProjectPoint(ThresholdLat, ThresholdLon, new TrueHeading(HeadingDeg), LengthFt / GeoMath.FeetPerNm);
        RunwayInfo runway = TestRunwayFactory.Make(
            designator: "28R",
            airportId: "KOAK", // reuse KOAK so NavDb finds the 28R designator
            thresholdLat: ThresholdLat,
            thresholdLon: ThresholdLon,
            endLat: endLat,
            endLon: endLon,
            heading: HeadingDeg,
            elevationFt: 9,
            widthFt: 150
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(runway));

        AircraftState aircraft = MakeAircraft(37.72, -122.00, 3000, 270);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        var entry = (PatternEntryPhase)aircraft.Phases!.Phases[0];
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        PatternWaypoints wp = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, cat, aircraft.AircraftType, aircraft.WindSpeedKts, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        double distAbeamToLeadIn = GeoMath.DistanceNm(wp.DownwindAbeamLat, wp.DownwindAbeamLon, entry.LeadInLat!.Value, entry.LeadInLon!.Value);
        double expectedNm = runway.PavementLengthFt * 0.5 / 6076.12;

        _output.WriteLine($"Jet on long runway lead-in distance: {distAbeamToLeadIn:F3}nm (expected {expectedNm:F3}nm, floor {2.0:F1}nm)");
        Assert.InRange(distAbeamToLeadIn, expectedNm - 0.05, expectedNm + 0.05);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Wrong-side teardrop re-entry (AIM 4-3-3.a.2, AC 90-66C §11.3 and Appendix A)
    //
    // Pistons and helicopters cross midfield at pattern altitude and drop
    // directly into DownwindPhase. A turboprop or jet crosses at the 1,500 ft AGL entry height, and when
    // that sits above the field's pattern altitude (an authored-low field, e.g. OAK 28L's 600 AGL) it
    // hands off to TeardropReentryPhase, which descends to TPA via an outbound leg and 45° intercept to
    // abeam. At an unauthored field the turbine TPA already IS the entry height, so the crossing has
    // nothing to shed and drops straight onto the downwind like a piston.
    // ───────────────────────────────────────────────────────────────────────

    private static PhaseContext MakeContext(AircraftState aircraft) => CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);

    [Fact]
    public void WrongSide_Piston_CrossesAtTpa()
    {
        // C182 south of KOAK 28R, right pattern → south is wrong side.
        // Piston should cross AT pattern altitude (not +500).
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0); // C182 default
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        MidfieldCrossingPhase mc = Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        PhaseContext ctx = MakeContext(aircraft);
        mc.OnStart(ctx);

        double expectedAlt = mc.Waypoints!.PatternAltitude;
        _output.WriteLine($"Piston crossing target alt: {ctx.Targets.TargetAltitude:F0}ft (expected {expectedAlt:F0}ft)");
        Assert.Equal(expectedAlt, ctx.Targets.TargetAltitude);
    }

    [Fact]
    public void WrongSide_Jet_CrossesAt1500AboveTheField()
    {
        // B738 same position. A jet entering from outside the pattern crosses at the AIM 4-3-3.a.2
        // entry height — 1,500 ft AGL — not at TPA+500: the turbine TPA is already 1,500 AGL, so
        // adding 500 to it crossed the field at 2,000 AGL.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        MidfieldCrossingPhase mc = Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        PhaseContext ctx = MakeContext(aircraft);
        mc.OnStart(ctx);

        double expectedAlt = runway.AirportElevationFt + 1500.0;
        _output.WriteLine($"Jet crossing target alt: {ctx.Targets.TargetAltitude:F0}ft (expected {expectedAlt:F0}ft)");
        Assert.Equal(expectedAlt, ctx.Targets.TargetAltitude);
        Assert.NotEqual(mc.Waypoints!.PatternAltitude + 500.0, ctx.Targets.TargetAltitude);
    }

    /// <summary>
    /// At an unauthored field the turbine TPA is itself the AIM 4-3-3.a.2 entry height, so the wrong-side
    /// crossing is flown at pattern altitude and has nothing to shed: no teardrop is inserted, and the
    /// aircraft turns straight onto the downwind, which re-intercepts its computed track (the crossing can
    /// leave it inside the leg). A teardrop flown level at TPA would otherwise send it 2.5 nm outbound
    /// against the 45° entry flow at entrants' altitude.
    /// </summary>
    [Fact]
    public void WrongSide_Turboprop_AtUnauthoredField_JoinsDownwindDirectly()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "DH8D";
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[1]);
        Assert.True(downwind.RejoinTrack, "the downwind after a crossing at pattern altitude must re-intercept its computed track");
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
    }

    /// <summary>Jet counterpart of <see cref="WrongSide_Turboprop_AtUnauthoredField_JoinsDownwindDirectly"/>.</summary>
    [Fact]
    public void WrongSide_Jet_AtUnauthoredField_JoinsDownwindDirectly()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[1]);
        Assert.True(downwind.RejoinTrack, "the downwind after a crossing at pattern altitude must re-intercept its computed track");
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
    }

    /// <summary>
    /// A controller-assigned pattern altitude is flown as assigned by every category (AIM 4-4-7.b), so
    /// the jet crosses at that altitude rather than the 1,500 ft AGL entry height — and a teardrop whose
    /// whole job is to lose the entry height has nothing to descend. The gate is the height actually
    /// flown, not the category.
    /// </summary>
    [Fact]
    public void WrongSide_Jet_WithAssignedPatternAltitude_NoTeardrop()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Pattern.SetAltitudeOverride(1500, null, AircraftCategorization.Categorize(aircraft.AircraftType), null);

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        Assert.IsType<DownwindPhase>(phases[1]);
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
    }

    /// <summary>
    /// A pattern altitude assigned after the wrong-side entry is built but before its crossing starts (<c>CM</c>/<c>DM</c>
    /// in the pattern, a runway-less <c>COPT</c> or <c>MRT</c> with an altitude) is the most recent assignment
    /// (AIM 4-4-10.a): the jet crosses at pattern altitude, so the teardrop the entry queued for the 1,500 ft AGL entry
    /// height has nothing to shed and is taken out, and the downwind re-intercepts its track as the prefix would have built it.
    /// </summary>
    [Theory]
    [InlineData("CM")]
    [InlineData("DM")]
    [InlineData("COPT")]
    [InlineData("MRT")]
    public void WrongSide_Jet_AltitudeAssignedBeforeCrossingStarts_DropsTheTeardrop(string instruction)
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        Assert.IsType<TeardropReentryPhase>(aircraft.Phases.Phases[1]);

        AssignPatternAltitude(aircraft, instruction, 1500);

        List<Phase> phases = aircraft.Phases.Phases;
        DumpPhases(aircraft);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
        MidfieldCrossingPhase crossing = Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[1]);
        Assert.True(downwind.RejoinTrack);
        Assert.Equal(1500.0, crossing.Waypoints!.PatternAltitude);
        PhaseContext ctx = MakeContext(aircraft);
        crossing.OnStart(ctx);
        Assert.Equal(1500.0, ctx.Targets.TargetAltitude);
    }

    /// <summary>
    /// A pattern altitude assigned in the pattern (<c>CM</c>/<c>DM</c>, a runway-less <c>COPT</c> with an altitude) is the
    /// altitude every leg still to come is flown at (AIM 4-4-10.a): the queued crosswind, downwind and base legs carry it,
    /// and the downwind targets it when it starts, not the authored 1,109 ft.
    /// </summary>
    [Theory]
    [InlineData("CM")]
    [InlineData("DM")]
    [InlineData("COPT")]
    public void AltitudeChange_InThePattern_RefreshesPendingLegs(string instruction)
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);

        AssignPatternAltitude(aircraft, instruction, 1500);

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        List<Phase> legs = [.. phases.Where(p => p is DownwindPhase or BasePhase or CrosswindPhase)];
        Assert.NotEmpty(legs);
        foreach (Phase leg in legs)
        {
            Assert.Equal(PhaseStatus.Pending, leg.Status);
            Assert.Equal(1500.0, AirborneFollowHelper.PatternWaypointsOf(leg)!.PatternAltitude);
        }

        DownwindPhase downwind = phases.OfType<DownwindPhase>().First();
        PhaseContext ctx = MakeContext(aircraft);
        downwind.OnStart(ctx);
        Assert.Equal(1500.0, ctx.Targets.TargetAltitude);
    }

    /// <summary>
    /// <c>CM 15</c> while the field crossing is already flying: the crossing flies the assigned 1,500 ft at once, and the
    /// downwind queued after it is flown at 1,500 ft when it starts.
    /// </summary>
    [Fact]
    public void Cm_WhileCrossingActive_LaterDownwindFlies1500()
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        aircraft.Phases!.Start(MakeContext(aircraft));
        Assert.Equal(PhaseStatus.Active, aircraft.Phases.Phases[0].Status);

        AssignPatternAltitude(aircraft, "CM", 1500);

        Assert.Equal(1500.0, aircraft.Targets.TargetAltitude);
        DownwindPhase downwind = aircraft.Phases.Phases.OfType<DownwindPhase>().First();
        PhaseContext ctx = MakeContext(aircraft);
        downwind.OnStart(ctx);
        Assert.Equal(1500.0, ctx.Targets.TargetAltitude);
    }

    /// <summary>
    /// <c>CM 15</c> on a downwind already flying past abeam: the leg holds the assigned 1,500 ft, and its waypoints are left
    /// as they were (an active leg is not refreshed).
    /// </summary>
    [Fact]
    public void Cm_WhileDownwindActive_HoldsAssignedAltitude()
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        PatternWaypoints flownWaypoints = aircraft.Phases!.Phases.OfType<DownwindPhase>().First().Waypoints!;
        var downwind = new DownwindPhase { Waypoints = flownWaypoints };
        var basePhase = new BasePhase { Waypoints = flownWaypoints };
        var phases = new PhaseList { AssignedRunway = aircraft.Phases.AssignedRunway, TrafficDirection = PatternDirection.Right };
        phases.Add(downwind);
        phases.Add(basePhase);
        aircraft.Phases = phases;
        PhaseContext ctx = MakeContext(aircraft);

        aircraft.Position = new LatLon(flownWaypoints.DownwindAbeamLat, flownWaypoints.DownwindAbeamLon);
        aircraft.TrueHeading = flownWaypoints.DownwindHeading;
        aircraft.Altitude = flownWaypoints.PatternAltitude;
        phases.Start(ctx);
        Assert.Equal(PhaseStatus.Active, downwind.Status);
        downwind.OnTick(ctx);

        AssignPatternAltitude(aircraft, "CM", 1500);
        downwind.OnTick(ctx);
        downwind.OnTick(ctx);

        Assert.Equal(1500.0, aircraft.Targets.TargetAltitude);
        Assert.Same(flownWaypoints, downwind.Waypoints);
        Assert.Equal(1500.0, basePhase.Waypoints!.PatternAltitude);
    }

    /// <summary>
    /// An option clearance whose modifier names another runway (<c>COPT MLT 28L 20</c>) defers its altitude to that
    /// runway's circuit, so this circuit's queued legs keep their waypoints and the authored 1,109 ft.
    /// </summary>
    [Fact]
    public void Copt_OtherRunwayWithAltitude_DoesNotRefreshThisCircuit()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        DownwindPhase downwind = aircraft.Phases!.Phases.OfType<DownwindPhase>().First();
        PatternWaypoints before = downwind.Waypoints!;

        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        Assert.Same(before, downwind.Waypoints);
        Assert.Equal(1109.0, downwind.Waypoints!.PatternAltitude);
        Assert.Null(aircraft.Pattern.AltitudeOverrideFt);
    }

    /// <summary>
    /// A teardrop still queued behind a crossing that is already flying keeps its place when <c>CM 15</c> arrives, and is
    /// flown on the refreshed pattern altitude.
    /// </summary>
    [Fact]
    public void Cm_QueuedTeardrop_GetsRefreshedWaypoints()
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        aircraft.Phases!.Start(MakeContext(aircraft));

        AssignPatternAltitude(aircraft, "CM", 1500);

        TeardropReentryPhase teardrop = Assert.IsType<TeardropReentryPhase>(aircraft.Phases.Phases[1]);
        Assert.Equal(PhaseStatus.Pending, teardrop.Status);
        Assert.Equal(1500.0, teardrop.Waypoints.PatternAltitude);
        PhaseContext ctx = MakeContext(aircraft);
        teardrop.OnStart(ctx);
        Assert.Equal(
            [("TDROP-OUT", 1500), ("TDROP-LI", 1500), ("TDROP-ABM", 1500)],
            ctx.Targets.NavigationRoute.Select(t => (t.Name, t.AltitudeRestriction!.Altitude1Ft))
        );
    }

    /// <summary>
    /// <c>MRT 15</c> with a teardrop still queued behind a crossing that is already flying: the direction change swaps the
    /// queued teardrop onto the circuit's new waypoints, so it is flown at the assigned 1,500 ft.
    /// </summary>
    [Fact]
    public void Mrt_QueuedTeardrop_GetsTheNewWaypoints()
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        aircraft.Phases!.Start(MakeContext(aircraft));

        AssignPatternAltitude(aircraft, "MRT", 1500);

        TeardropReentryPhase teardrop = Assert.IsType<TeardropReentryPhase>(aircraft.Phases.Phases[1]);
        Assert.Equal(PhaseStatus.Pending, teardrop.Status);
        Assert.Equal(1500.0, teardrop.Waypoints.PatternAltitude);
    }

    /// <summary>
    /// <c>COPT MRT 28R</c> on an aircraft with no assigned runway changes the pattern runway, which clears the standing
    /// 1,500 ft at once (different runway, different TPA): the queued legs go back to the authored 1,109 ft.
    /// </summary>
    [Fact]
    public void Copt_RunwaylessAircraftNamingAPatternRunway_ClearsTheAltitudeOnTheQueuedLegs()
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: 1500);
        aircraft.FlightPlan.Destination = "KOAK";
        aircraft.Phases!.AssignedRunway = null;
        aircraft.Phases.PatternRunway = null;
        Assert.Equal(1500.0, aircraft.Phases.Phases.OfType<DownwindPhase>().First().Waypoints!.PatternAltitude);

        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Right, "28R", null));

        Assert.Null(aircraft.Pattern.AltitudeOverrideFt);
        List<Phase> legs = [.. aircraft.Phases.Phases.Where(p => p is DownwindPhase or BasePhase)];
        Assert.NotEmpty(legs);
        Assert.All(legs, leg => Assert.Equal(1109.0, AirborneFollowHelper.PatternWaypointsOf(leg)!.PatternAltitude));
    }

    /// <summary>
    /// <c>CM 15</c> during the climb-out of a crossing transition (<c>CTO 33 MRT 28R</c>): the queued legs each keep their own
    /// runway — the upwind 33's, the crossing, downwind and base 28R's — and all take the assigned 1,500 ft.
    /// </summary>
    [Fact]
    public void Cm_DuringCrossingTransitionClimbOut_KeepsEachLegsRunway()
    {
        using IDisposable navDb = ScopeWithRealOakRunways();
        AircraftState aircraft = MakeRealOakTransition("33", "28R", PatternDirection.Right);
        List<Phase> phases = aircraft.Phases!.Phases;
        Assert.IsType<UpwindPhase>(phases[0]);
        Assert.Contains(phases, p => p is MidfieldCrossingPhase);
        List<PatternWaypoints?> before = [.. phases.Select(AirborneFollowHelper.PatternWaypointsOf)];

        AssignPatternAltitude(aircraft, "CM", 1500);

        AssertEachLegKeepsItsGeometryAt1500(phases, before);
        PatternWaypoints upwind = AirborneFollowHelper.PatternWaypointsOf(phases[0])!;
        PatternWaypoints downwind = phases.OfType<DownwindPhase>().First().Waypoints!;
        Assert.NotEqual(upwind.ThresholdLat, downwind.ThresholdLat);
    }

    /// <summary>
    /// <c>CM 15</c> during the climb-out of a close-parallel transition (28L to 28R): the upwind and crosswind keep their
    /// transition anchor (28L's departure end, farther along) and the downwind and base keep 28R's circuit, all at 1,500 ft.
    /// </summary>
    [Fact]
    public void Cm_DuringParallelTransitionClimbOut_KeepsEachLegsRunway()
    {
        using IDisposable navDb = ScopeWithRealOakRunways();
        AircraftState aircraft = MakeRealOakTransition("28L", "28R", PatternDirection.Right);
        List<Phase> phases = aircraft.Phases!.Phases;
        Assert.IsType<CrosswindPhase>(phases[1]);
        List<PatternWaypoints?> before = [.. phases.Select(AirborneFollowHelper.PatternWaypointsOf)];

        AssignPatternAltitude(aircraft, "CM", 1500);

        AssertEachLegKeepsItsGeometryAt1500(phases, before);
        PatternWaypoints crosswind = AirborneFollowHelper.PatternWaypointsOf(phases[1])!;
        PatternWaypoints downwind = phases.OfType<DownwindPhase>().First().Waypoints!;
        Assert.NotEqual(
            JsonSerializer.Serialize(crosswind.ToSnapshot(), RecordingJsonOptions.Default),
            JsonSerializer.Serialize(downwind.ToSnapshot(), RecordingJsonOptions.Default)
        );
    }

    /// <summary>
    /// <c>CM 15</c> through the dispatcher on an aircraft with no cached layout: the dispatch's layout carries the authored
    /// pattern, and the queued downwind and base keep its pattern size while taking the assigned 1,500 ft.
    /// </summary>
    [Fact]
    public void Cm_WithNoCachedLayout_KeepsTheAuthoredPatternSize()
    {
        var layout = new AirportGroundLayout
        {
            AirportId = "KOAK",
            Runways =
            [
                new GroundRunway
                {
                    Name = "28R - 10L",
                    Coordinates = [],
                    WidthFt = 150,
                    PatternAltitudeAglFt = 600,
                    PatternSizeNm = 0.8,
                },
            ],
        };
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = MakeOak28R();
        CommandResult entry = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = layout,
            }
        );
        Assert.True(entry.Success, entry.Message);
        Assert.Null(aircraft.Ground.Layout);
        PatternWaypoints circuit = aircraft.Phases.Phases.OfType<DownwindPhase>().First().Waypoints!;
        double authoredSizeNm = circuit.PatternSizeNm;

        // Flying the downwind, where a CM is additive; the base is still queued.
        var basePhase = new BasePhase { Waypoints = circuit };
        var phases = new PhaseList { AssignedRunway = aircraft.Phases.AssignedRunway, TrafficDirection = PatternDirection.Right };
        phases.Add(new DownwindPhase { Waypoints = circuit });
        phases.Add(basePhase);
        aircraft.Phases = phases;
        aircraft.Position = new LatLon(circuit.DownwindStartLat, circuit.DownwindStartLon);
        aircraft.TrueHeading = circuit.DownwindHeading;
        aircraft.Altitude = circuit.PatternAltitude;
        phases.Start(MakeContext(aircraft));
        List<Phase> legs = [basePhase];

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("CM 015", aircraft.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, $"Parse failed: {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(
            parsed.Value!,
            aircraft,
            TestDispatch.Context(Random.Shared, validateDctFixes: false, groundLayout: layout)
        );
        Assert.True(result.Success, result.Message);
        Assert.All(legs, leg => Assert.Equal(PhaseStatus.Pending, leg.Status));

        foreach (Phase leg in legs)
        {
            PatternWaypoints waypoints = AirborneFollowHelper.PatternWaypointsOf(leg)!;
            Assert.Equal(authoredSizeNm, waypoints.PatternSizeNm);
            Assert.Equal(1500.0, waypoints.PatternAltitude);
        }
    }

    /// <summary>The fixture's navdb with KOAK's real runways, for the runway-transition circuits.</summary>
    private static IDisposable ScopeWithRealOakRunways()
    {
        NavigationDatabase real = TestVnasData.NavigationDb ?? throw new InvalidOperationException("no test navdata");
        return NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways([.. real.GetRunways("KOAK")]));
    }

    /// <summary>
    /// A B738 climbing out of real KOAK <paramref name="flown"/> on the <paramref name="direction"/> traffic transition circuit to
    /// <paramref name="pattern"/>, every leg still queued.
    /// </summary>
    private static AircraftState MakeRealOakTransition(string flown, string pattern, PatternDirection direction)
    {
        NavigationDatabase real = TestVnasData.NavigationDb ?? throw new InvalidOperationException("no test navdata");
        RunwayInfo flownRunway = real.GetRunway("KOAK", flown) ?? throw new InvalidOperationException($"KOAK {flown} not found");
        RunwayInfo patternRunway = real.GetRunway("KOAK", pattern) ?? throw new InvalidOperationException($"KOAK {pattern} not found");
        List<Phase> circuit = PatternBuilder.BuildRunwayTransitionCircuit(
            new RunwayTransitionCircuitRequest
            {
                FlownRunway = flownRunway,
                PatternRunway = patternRunway,
                Category = AircraftCategory.Jet,
                AircraftType = "B738",
                WindSpeedKt = 0,
                Direction = direction,
                TouchAndGo = true,
                PatternSizeNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = real.GetRunways("KOAK"),
                FlownAuthoredRunway = null,
                PatternAuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        AircraftState aircraft = MakeAircraft(flownRunway.EndLatitude, flownRunway.EndLongitude, 600, flownRunway.TrueHeading.Degrees);
        aircraft.AircraftType = "B738";
        var phases = new PhaseList
        {
            AssignedRunway = flownRunway,
            PatternRunway = patternRunway,
            TrafficDirection = direction,
        };
        foreach (Phase phase in circuit)
        {
            phases.Add(phase);
        }

        aircraft.Phases = phases;
        return aircraft;
    }

    /// <summary>
    /// Each phase that carried pattern waypoints in <paramref name="before"/> still flies the same geometry, now at 1,500 ft.
    /// </summary>
    private static void AssertEachLegKeepsItsGeometryAt1500(List<Phase> phases, List<PatternWaypoints?> before)
    {
        Assert.Equal(before.Count, phases.Count);
        for (int i = 0; i < phases.Count; i++)
        {
            if (before[i] is not { } old)
            {
                continue;
            }

            PatternWaypoints now = AirborneFollowHelper.PatternWaypointsOf(phases[i])!;
            Assert.Equal(1500.0, now.PatternAltitude);
            Assert.Equal((old.ThresholdLat, old.ThresholdLon), (now.ThresholdLat, now.ThresholdLon));
            Assert.Equal((old.CrosswindTurnLat, old.CrosswindTurnLon), (now.CrosswindTurnLat, now.CrosswindTurnLon));
            Assert.Equal((old.DownwindAbeamLat, old.DownwindAbeamLon), (now.DownwindAbeamLat, now.DownwindAbeamLon));
            Assert.Equal(old.PatternSizeNm, now.PatternSizeNm);
            Assert.Equal(old.Direction, now.Direction);
        }
    }

    /// <summary>
    /// The same through the dispatcher in one transmission (<c>ERD 28R, CM 015</c>): the altitude assigned with the entry
    /// reaches the crossing the entry just queued, which drops its teardrop.
    /// </summary>
    [Fact]
    public void WrongSide_Jet_EntryAndAltitudeInOneTransmission_DropsTheTeardrop()
    {
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = MakeOak28R();
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("ERD 28R, CM 015", aircraft.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, $"Parse failed: {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(
            parsed.Value!,
            aircraft,
            TestDispatch.Context(Random.Shared, validateDctFixes: false, groundLayout: aircraft.Ground.Layout)
        );
        Assert.True(result.Success, result.Message);

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
        Assert.True(Assert.IsType<DownwindPhase>(phases[1]).RejoinTrack);
    }

    /// <summary>
    /// A wrong-side entry restored from a snapshot before its crossing starts reconciles an altitude assigned after the
    /// restore exactly as the live list does: the serialised phase lists match.
    /// </summary>
    [Fact]
    public void WrongSide_Jet_AltitudeAssignedAfterSnapshotRoundTrip_MatchesTheLiveList()
    {
        AircraftState live = EnterRightDownwind28R(standingOverrideFt: null);
        var restored = AircraftState.FromSnapshot(live.ToSnapshot(), live.Ground.Layout);

        AssignPatternAltitude(live, "CM", 1500);
        AssignPatternAltitude(restored, "CM", 1500);

        Assert.DoesNotContain(live.Phases!.Phases, p => p is TeardropReentryPhase);
        Assert.Equal(
            JsonSerializer.Serialize(live.ToSnapshot().Phases, RecordingJsonOptions.Default),
            JsonSerializer.Serialize(restored.ToSnapshot().Phases, RecordingJsonOptions.Default)
        );
    }

    /// <summary>
    /// The other way: the entry was built on an assigned 1,500 ft (no teardrop), and a runway-naming <c>MRT 28R</c> clears
    /// that altitude before the crossing starts. The jet now crosses at the AIM 4-3-3.a.2 entry height above the authored-low
    /// pattern, so a teardrop is queued after the crossing to shed it, on the crossing's refreshed waypoints, and the downwind
    /// no longer re-intercepts on its own.
    /// </summary>
    [Fact]
    public void WrongSide_Jet_RunwayInstructionClearsTheAltitudeBeforeCrossingStarts_AddsTheTeardrop()
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: 1500);
        Assert.DoesNotContain(aircraft.Phases!.Phases, p => p is TeardropReentryPhase);

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(
            aircraft,
            PatternDirection.Right,
            runwayId: "28R",
            altitudeOverride: null,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );
        Assert.True(result.Success, result.Message);

        List<Phase> phases = aircraft.Phases.Phases;
        DumpPhases(aircraft);
        Assert.Null(aircraft.Pattern.AltitudeOverrideFt);
        MidfieldCrossingPhase crossing = Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        TeardropReentryPhase teardrop = Assert.IsType<TeardropReentryPhase>(phases[1]);
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        Assert.Equal(
            TeardropReentryPhase.ReentryFixes(crossing.Waypoints!, category),
            TeardropReentryPhase.ReentryFixes(teardrop.Waypoints, category)
        );
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[2]);
        Assert.False(downwind.RejoinTrack);
        PhaseContext ctx = MakeContext(aircraft);
        crossing.OnStart(ctx);
        Assert.True(
            ctx.Targets.TargetAltitude > crossing.Waypoints!.PatternAltitude + 10,
            $"crossing at {ctx.Targets.TargetAltitude} ft, pattern {crossing.Waypoints.PatternAltitude} ft"
        );
    }

    /// <summary>
    /// A crossing already flying has read the pattern altitude when it started; an altitude assigned after that leaves the
    /// queued teardrop where it is.
    /// </summary>
    [Fact]
    public void WrongSide_Jet_AltitudeAssignedAfterCrossingStarts_LeavesTheTeardrop()
    {
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        aircraft.Phases!.Start(MakeContext(aircraft));
        Assert.Equal(PhaseStatus.Active, aircraft.Phases.Phases[0].Status);

        AssignPatternAltitude(aircraft, "CM", 1500);

        List<Phase> phases = aircraft.Phases.Phases;
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        Assert.IsType<TeardropReentryPhase>(phases[1]);
        Assert.False(Assert.IsType<DownwindPhase>(phases[2]).RejoinTrack);
    }

    /// <summary>Assigns <paramref name="altitudeFt"/> as the pattern altitude by <paramref name="instruction"/>, live.</summary>
    private static void AssignPatternAltitude(AircraftState aircraft, string instruction, int altitudeFt)
    {
        if (instruction == "COPT")
        {
            IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Right, null, altitudeFt));
            return;
        }

        CommandResult result = instruction switch
        {
            "CM" => FlightCommandHandler.ApplyClimbMaintain(new ClimbMaintainCommand(altitudeFt), aircraft, aircraft.Ground.Layout),
            "DM" => FlightCommandHandler.ApplyDescendMaintain(new DescendMaintainCommand(altitudeFt), aircraft, aircraft.Ground.Layout),
            "MRT" => PatternCommandHandler.TryChangePatternDirection(
                aircraft,
                PatternDirection.Right,
                runwayId: null,
                altitudeOverride: altitudeFt,
                activeRunways: ActiveRunways.Empty,
                groundLayout: null
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(instruction), instruction, "no pattern-altitude instruction by that name"),
        };
        Assert.True(result.Success, result.Message);
    }

    /// <summary>
    /// A pre-issued touch-and-go with a pattern altitude and no pattern runway assigns that altitude to the
    /// circuit the queued entry builds (AIM 4-4-10.a: an assigned altitude holds until amended). The wrong-side
    /// jet crosses at it, has nothing to shed (no teardrop, even at an authored-low field) and flies the downwind
    /// at it; the consume leaves it as the standing override.
    /// </summary>
    [Fact]
    public void WrongSide_PendingTouchAndGoWithPatternAltitude_CrossesAndFliesDownwindAtIt()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();
        aircraft.Pattern.PendingLandingClearance = new PendingLandingClearance(ClearanceType.ClearedTouchAndGo, "28R", null, 1500, null, false);

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
        MidfieldCrossingPhase crossing = Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        PhaseContext ctx = MakeContext(aircraft);
        crossing.OnStart(ctx);
        Assert.Equal(1500.0, ctx.Targets.TargetAltitude);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[1]);
        Assert.Equal(1500.0, downwind.Waypoints!.PatternAltitude);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Null(aircraft.Pattern.PendingLandingClearance);
    }

    /// <summary>
    /// The same pre-issued pattern altitude on a correct-side entry: the entry descends to it and the downwind
    /// is flown at it, not at the authored 1,109 ft.
    /// </summary>
    [Fact]
    public void SameSide_PendingTouchAndGoWithPatternAltitude_EntryAndDownwindAtIt()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.87, -122.22, 3500, 180);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();
        aircraft.Pattern.PendingLandingClearance = new PendingLandingClearance(ClearanceType.ClearedTouchAndGo, "28R", null, 1500, null, false);

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        PatternEntryPhase entry = Assert.IsType<PatternEntryPhase>(phases[0]);
        Assert.Equal(1500.0, entry.PatternAltitude);
        DownwindPhase downwind = phases.OfType<DownwindPhase>().First();
        Assert.Equal(1500.0, downwind.Waypoints!.PatternAltitude);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
    }

    /// <summary>
    /// A pre-issued option whose modifier names another runway (<c>COPT MLT 28L</c>) describes the pattern after
    /// this approach, so it leaves this circuit's altitude alone: the standing 1,500 ft assignment is kept for the
    /// crossing and the downwind, and there is no teardrop.
    /// </summary>
    [Fact]
    public void WrongSide_PendingOptionToOtherRunway_KeepsStandingOverrideThisCircuit()
    {
        using IDisposable navDb = ScopeWithOak28L();
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();
        aircraft.Pattern.SetAltitudeOverride(1500, null, AircraftCategorization.Categorize(aircraft.AircraftType), null);
        aircraft.Pattern.PendingLandingClearance = new PendingLandingClearance(ClearanceType.ClearedForOption, "28R", "28L", null, null, false);

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.Equal("28L", aircraft.Phases.PatternRunway?.Designator);
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
        MidfieldCrossingPhase crossing = Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        PhaseContext ctx = MakeContext(aircraft);
        crossing.OnStart(ctx);
        Assert.Equal(1500.0, ctx.Targets.TargetAltitude);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[1]);
        Assert.Equal(1500.0, downwind.Waypoints!.PatternAltitude);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Equal(new DeferredPatternAltitude(null), aircraft.Phases.TransitionPatternAltitude);
    }

    /// <summary>
    /// With no standing assignment, a pre-issued <c>COPT MLT 28L 20</c>'s altitude belongs to 28L's pattern: this
    /// circuit keeps the authored rules — the jet crosses at the AIM 4-3-3.a.2 entry height (1,509), a teardrop
    /// sheds it down to the authored 1,109 and the downwind is flown there. Nothing on this circuit targets 2,000.
    /// </summary>
    [Fact]
    public void WrongSide_PendingOptionToOtherRunwayWithAltitude_LeavesThisCircuitOnAuthoredRules()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterWrongSideWithPendingOptionTo28L(standingOverrideFt: null, pendingAltitudeFt: 2000);

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.Equal("28L", aircraft.Phases.PatternRunway?.Designator);
        MidfieldCrossingPhase crossing = Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        PhaseContext crossingCtx = MakeContext(aircraft);
        crossing.OnStart(crossingCtx);
        Assert.Equal(1509.0, crossingCtx.Targets.TargetAltitude);

        TeardropReentryPhase teardrop = Assert.IsType<TeardropReentryPhase>(phases[1]);
        PhaseContext teardropCtx = MakeContext(aircraft);
        teardrop.OnStart(teardropCtx);
        List<int> stepAltitudes = [.. teardropCtx.Targets.NavigationRoute.Select(t => t.AltitudeRestriction!.Altitude1Ft)];
        _output.WriteLine($"teardrop steps: {string.Join(", ", stepAltitudes)}");
        int[] expectedSteps = [1109 + 250, 1109 + 50, 1109];
        Assert.Equal(expectedSteps, stepAltitudes);

        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[2]);
        Assert.Equal(1109.0, downwind.Waypoints!.PatternAltitude);
        Assert.Null(aircraft.Pattern.AltitudeOverrideFt);
        Assert.Equal(new DeferredPatternAltitude(2000), aircraft.Phases.TransitionPatternAltitude);
    }

    /// <summary>
    /// The deferred half of the 2b case: once the option is flown, the auto-cycle builds 28L's transition circuit
    /// with the modifier's 2,000 ft as the override.
    /// </summary>
    [Fact]
    public void OptionToOtherRunway_AppliesDeferredAltitudeOnTransitionCircuit()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterWrongSideWithPendingOptionTo28L(standingOverrideFt: null, pendingAltitudeFt: 2000);

        DownwindPhase transitionDownwind = FlyLowApproachIntoNextCircuit(aircraft);

        Assert.Equal("28L", aircraft.Phases!.AssignedRunway?.Designator);
        Assert.Equal(2000.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Equal(2000.0, transitionDownwind.Waypoints!.PatternAltitude);
        Assert.Null(aircraft.Phases.TransitionPatternAltitude);
    }

    /// <summary>
    /// The deferred half of the 2a case: the runway change clears the standing 1,500 ft assignment — different
    /// runway, different TPA — when 28L's transition circuit is built, not before.
    /// </summary>
    [Fact]
    public void OptionToOtherRunway_ClearsStandingOverrideOnTransitionCircuit()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterWrongSideWithPendingOptionTo28L(standingOverrideFt: 1500, pendingAltitudeFt: null);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);

        DownwindPhase transitionDownwind = FlyLowApproachIntoNextCircuit(aircraft);

        Assert.Equal("28L", aircraft.Phases!.AssignedRunway?.Designator);
        Assert.Null(aircraft.Pattern.AltitudeOverrideFt);
        Assert.Equal(1109.0, transitionDownwind.Waypoints!.PatternAltitude);
        Assert.Null(aircraft.Phases.TransitionPatternAltitude);
    }

    /// <summary>
    /// A pending clearance whose modifier names the runway being flown (<c>COPT MRT 28R 15</c> pre-issued for 28R) is
    /// the runway-less case: its altitude is this circuit's. The wrong-side jet crosses at it, has nothing to shed and
    /// flies the downwind at it.
    /// </summary>
    [Fact]
    public void WrongSide_PendingTouchAndGoWithPatternAltitudeForTheFlownRunway_CrossesAndFliesDownwindAtIt()
    {
        using IDisposable navDb = ScopeWithOak28L();
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();
        aircraft.Pattern.PendingLandingClearance = new PendingLandingClearance(ClearanceType.ClearedTouchAndGo, "28R", "28R", 1500, null, false);

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
        MidfieldCrossingPhase crossing = Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        PhaseContext ctx = MakeContext(aircraft);
        crossing.OnStart(ctx);
        Assert.Equal(1500.0, ctx.Targets.TargetAltitude);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[1]);
        Assert.Equal(1500.0, downwind.Waypoints!.PatternAltitude);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Null(aircraft.Phases.TransitionPatternAltitude);
    }

    /// <summary>
    /// <c>COPT MLT 28L 20</c> issued live on an established 28R circuit: this circuit keeps the standing 1,500 ft, the
    /// 2,000 ft waits for 28L, and the transition circuit is built at it.
    /// </summary>
    [Fact]
    public void LiveOptionToOtherRunwayWithAltitude_KeepsThisCircuitAndDefersItToTheTransition()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: 1500);

        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Equal(new DeferredPatternAltitude(2000), aircraft.Phases!.TransitionPatternAltitude);

        DownwindPhase transitionDownwind = FlyLowApproachIntoNextCircuit(aircraft);

        Assert.Equal("28L", aircraft.Phases.AssignedRunway?.Designator);
        Assert.Equal(2000.0, transitionDownwind.Waypoints!.PatternAltitude);
    }

    /// <summary>
    /// A later pattern instruction for the runway being flown (<c>MLT 28R</c>, or <c>COPT MLT 28R</c>) replaces the
    /// armed transition, and the altitude it deferred goes with it.
    /// </summary>
    [Theory]
    [InlineData("MLT")]
    [InlineData("COPT")]
    public void LiveOptionToOtherRunway_ThenInstructionForTheFlownRunway_DisarmsTheDeferral(string instruction)
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        if (instruction == "MLT")
        {
            CommandResult result = PatternCommandHandler.TryChangePatternDirection(
                aircraft,
                PatternDirection.Left,
                "28R",
                altitudeOverride: null,
                activeRunways: ActiveRunways.Empty,
                groundLayout: null
            );
            Assert.True(result.Success, result.Message);
        }
        else
        {
            IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28R", null));
        }

        Assert.Equal("28R", aircraft.Phases!.PatternRunway?.Designator);
        Assert.Null(aircraft.Phases.TransitionPatternAltitude);
    }

    /// <summary>
    /// <c>COPT MRT 15</c> after <c>COPT MLT 28L 20</c>: the most recent assignment wins (AIM 4-4-10.a), so 1,500 ft
    /// becomes the standing override, the deferral is disarmed and 1,500 carries into the 28L circuit.
    /// </summary>
    [Fact]
    public void LiveOptionToOtherRunway_ThenRunwaylessModifierWithAltitude_ReplacesTheDeferral()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Right, null, 1500));

        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Null(aircraft.Phases!.TransitionPatternAltitude);
        Assert.Equal("28L", aircraft.Phases.PatternRunway?.Designator);

        DownwindPhase transitionDownwind = FlyLowApproachIntoNextCircuit(aircraft);

        Assert.Equal("28L", aircraft.Phases.AssignedRunway?.Designator);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Equal(1500.0, transitionDownwind.Waypoints!.PatternAltitude);
    }

    /// <summary>
    /// A plain altitude assignment in the pattern (<c>CM 15</c>, <c>DM 15</c>) after <c>COPT MLT 28L 20</c> is the most
    /// recent assignment: it sets the standing override and disarms the deferral, so the 28L circuit is flown at it.
    /// </summary>
    [Theory]
    [InlineData("CM")]
    [InlineData("DM")]
    public void LiveOptionToOtherRunway_ThenPlainAltitude_ReplacesTheDeferral(string instruction)
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        CommandResult result =
            instruction == "CM"
                ? FlightCommandHandler.ApplyClimbMaintain(new ClimbMaintainCommand(1500), aircraft, aircraft.Ground.Layout)
                : FlightCommandHandler.ApplyDescendMaintain(new DescendMaintainCommand(1500), aircraft, aircraft.Ground.Layout);
        Assert.True(result.Success, result.Message);

        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Null(aircraft.Phases!.TransitionPatternAltitude);

        DownwindPhase transitionDownwind = FlyLowApproachIntoNextCircuit(aircraft);

        Assert.Equal(1500.0, transitionDownwind.Waypoints!.PatternAltitude);
    }

    /// <summary>
    /// A runway-less <c>MLT</c>/<c>MRT</c> with an altitude after <c>COPT MLT 28L 20</c> is the most recent assignment
    /// (AIM 4-4-10.a): 1,500 ft becomes the standing override, the deferral is disarmed and 1,500 carries into the 28L
    /// circuit.
    /// </summary>
    [Theory]
    [InlineData(PatternDirection.Left)]
    [InlineData(PatternDirection.Right)]
    public void LiveOptionToOtherRunway_ThenRunwaylessMltOrMrtWithAltitude_ReplacesTheDeferral(PatternDirection direction)
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(
            aircraft,
            direction,
            runwayId: null,
            altitudeOverride: 1500,
            activeRunways: ActiveRunways.Empty,
            groundLayout: null
        );
        Assert.True(result.Success, result.Message);

        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Null(aircraft.Phases!.TransitionPatternAltitude);
        Assert.Equal("28L", aircraft.Phases.PatternRunway?.Designator);

        DownwindPhase transitionDownwind = FlyLowApproachIntoNextCircuit(aircraft);

        Assert.Equal("28L", aircraft.Phases.AssignedRunway?.Designator);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Equal(1500.0, transitionDownwind.Waypoints!.PatternAltitude);
    }

    /// <summary>
    /// The pending-clearance twin, through the consume: a pre-issued touch-and-go with a runway-less 1,500 ft for 28L, on
    /// an aircraft whose 28L transition deferred 2,000 ft, enters 28L. The clearance's altitude is the more recent
    /// assignment, so the circuit is built at 1,500, the consume leaves it standing and nothing stays armed.
    /// </summary>
    [Fact]
    public void PendingRunwaylessAltitude_EnteringTheArmedRunway_WinsOverTheDeferral()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = MakeOak28R();
        aircraft.Phases.PatternRunway = MakeOak28L();
        aircraft.Phases.TransitionPatternAltitude = new DeferredPatternAltitude(2000);
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();
        aircraft.Pattern.PendingLandingClearance = new PendingLandingClearance(ClearanceType.ClearedTouchAndGo, "28L", null, 1500, null, false);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);
        DownwindPhase downwind = aircraft.Phases!.Phases.OfType<DownwindPhase>().First();
        Assert.Equal(1500.0, downwind.Waypoints!.PatternAltitude);
        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Null(aircraft.Phases.TransitionPatternAltitude);
        Assert.Null(aircraft.Pattern.PendingLandingClearance);
    }

    /// <summary>
    /// Re-naming the flown runway (<c>COPT MRT 28R</c> after <c>COPT MLT 28L</c>) disarms the 28L transition and its
    /// deferred clear; this circuit's standing 1,500 ft is kept — there is no runway change to clear it.
    /// </summary>
    [Fact]
    public void LiveOptionToOtherRunway_ThenOptionForTheFlownRunway_KeepsTheStandingOverride()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: 1500);
        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", null));

        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Right, "28R", null));

        Assert.Equal(1500.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Null(aircraft.Phases!.TransitionPatternAltitude);
        Assert.Equal("28R", aircraft.Phases.PatternRunway?.Designator);
    }

    /// <summary>
    /// Re-issuing the armed runway's modifier with no altitude (<c>COPT MLT 28L</c> after <c>COPT MLT 28L 20</c>) is no
    /// altitude assignment, so the armed 2,000 ft stands.
    /// </summary>
    [Fact]
    public void LiveOption_ReissuedForTheArmedRunwayWithoutAltitude_KeepsTheDeferral()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", null));

        Assert.Equal(new DeferredPatternAltitude(2000), aircraft.Phases!.TransitionPatternAltitude);
        Assert.Null(aircraft.Pattern.AltitudeOverrideFt);
    }

    /// <summary>
    /// Re-issuing the armed runway's modifier with a new altitude (<c>COPT MLT 28L 15</c> after <c>COPT MLT 28L 20</c>)
    /// assigns that runway's pattern a newer altitude (AIM 4-4-10.a), so the deferral becomes 1,500.
    /// </summary>
    [Fact]
    public void LiveOption_ReissuedForTheArmedRunwayWithAltitude_ReplacesTheDeferral()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 1500));

        Assert.Equal(new DeferredPatternAltitude(1500), aircraft.Phases!.TransitionPatternAltitude);
        Assert.Null(aircraft.Pattern.AltitudeOverrideFt);
    }

    /// <summary>
    /// A go-around voids the option clearance the modifier rode on (AIM 5-5-5.a.6), so the armed pattern runway falls back
    /// to the flown runway and the altitude it deferred is voided with it.
    /// </summary>
    [Fact]
    public void OptionToOtherRunway_GoAround_VoidsTheDeferral()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterWrongSideWithPendingOptionTo28L(standingOverrideFt: null, pendingAltitudeFt: 2000);
        Assert.Equal(new DeferredPatternAltitude(2000), aircraft.Phases!.TransitionPatternAltitude);

        PhaseContext ctx = MakeContext(aircraft);
        aircraft.Phases.Clear(ctx);
        var goAround = new GoAroundPhase { ReenterPattern = true, NextLandingFullStop = false };
        aircraft.Phases.Add(goAround);
        aircraft.Altitude = 3000;
        PhaseRunner.Tick(aircraft, ctx);
        PhaseRunner.Tick(aircraft, ctx);

        Assert.Equal(PhaseStatus.Completed, goAround.Status);
        Assert.Equal("28R", aircraft.Phases.PatternRunway?.Designator);
        Assert.Null(aircraft.Phases.TransitionPatternAltitude);
        Assert.Null(aircraft.Pattern.AltitudeOverrideFt);
    }

    /// <summary>A closed-traffic takeoff clearance re-arms the pattern runway itself, which replaces any deferred transition altitude.</summary>
    [Fact]
    public void ClosedTrafficTakeoff_DisarmsTheDeferral()
    {
        using IDisposable navDb = ScopeWithOak28L();
        RunwayInfo runway28R = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.Phases!.AssignedRunway = runway28R;
        aircraft.Phases.PatternRunway = MakeOak28L();
        aircraft.Phases.TransitionPatternAltitude = new DeferredPatternAltitude(2000);

        DepartureClearanceHandler.ApplyClosedTraffic(
            aircraft,
            aircraft.Phases,
            new ApplyClosedTrafficRequest
            {
                Departure = new ClosedTrafficDeparture(PatternDirection.Right, null, null),
                FallbackRunway = runway28R,
                RemoveInitialClimb = false,
                ActiveRunways = ActiveRunways.Empty,
            }
        );

        Assert.Equal("28R", aircraft.Phases.PatternRunway?.Designator);
        Assert.Null(aircraft.Phases.TransitionPatternAltitude);
    }

    /// <summary>
    /// Entering the armed runway's pattern directly (<c>ERD 28L</c> after <c>COPT MLT 28L 20</c>) satisfies the arming, so
    /// the 28L circuit is built at the 2,000 ft the modifier deferred, which becomes the standing override.
    /// </summary>
    [Fact]
    public void LiveOptionToOtherRunway_ThenEnteringThatRunwaysPattern_FliesItAtTheDeferredAltitude()
    {
        using IDisposable navDb = ScopeWithOak28L();
        AircraftState aircraft = EnterRightDownwind28R(standingOverrideFt: null);
        IssueOption(aircraft, new OptionPatternModifier(PatternDirection.Left, "28L", 2000));

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28L",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);
        DownwindPhase downwind = aircraft.Phases!.Phases.OfType<DownwindPhase>().First();
        Assert.Equal(2000.0, downwind.Waypoints!.PatternAltitude);
        Assert.Equal(2000.0, aircraft.Pattern.AltitudeOverrideFt);
        Assert.Null(aircraft.Phases.TransitionPatternAltitude);
    }

    /// <summary>A B738 south of KOAK 28R that has entered right downwind, with no clearance pending.</summary>
    private static AircraftState EnterRightDownwind28R(double? standingOverrideFt)
    {
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = MakeOak28R();
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();
        aircraft.Pattern.SetAltitudeOverride(standingOverrideFt, null, AircraftCategorization.Categorize(aircraft.AircraftType), null);

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        Assert.True(result.Success, result.Message);
        return aircraft;
    }

    /// <summary>Issues <c>COPT</c> with <paramref name="modifier"/> live, on the aircraft's current circuit.</summary>
    private static void IssueOption(AircraftState aircraft, OptionPatternModifier modifier)
    {
        CommandResult result = PatternCommandHandler.TrySetupClearedForOption(aircraft, modifier, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success, result.Message);
    }

    /// <summary>A B738 south of KOAK 28R entering right downwind with <c>COPT</c> pre-issued for a 28L pattern.</summary>
    private static AircraftState EnterWrongSideWithPendingOptionTo28L(double? standingOverrideFt, int? pendingAltitudeFt)
    {
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = MakeOak28R();
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();
        aircraft.Pattern.SetAltitudeOverride(standingOverrideFt, null, AircraftCategorization.Categorize(aircraft.AircraftType), null);
        aircraft.Pattern.PendingLandingClearance = new PendingLandingClearance(
            ClearanceType.ClearedForOption,
            "28R",
            "28L",
            pendingAltitudeFt,
            null,
            false
        );

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        Assert.True(result.Success, result.Message);
        return aircraft;
    }

    /// <summary>
    /// Ends the entered circuit with a low approach on 28R and ticks it to completion, so the auto-cycle builds
    /// the next circuit. Returns that circuit's downwind.
    /// </summary>
    private static DownwindPhase FlyLowApproachIntoNextCircuit(AircraftState aircraft)
    {
        PhaseList phases = aircraft.Phases!;
        PhaseContext ctx = MakeContext(aircraft);
        phases.Clear(ctx);
        var lowApproach = new LowApproachPhase();
        phases.Add(lowApproach);

        // Level at the low-pass floor until the hold ends and the climb begins, then climbed clear of the field:
        // the low approach completes on the next tick. The minimal context's DeltaSeconds is 0, so the hold's
        // elapsed time is advanced here rather than by the ticks.
        aircraft.Altitude = LowApproachPhase.FloorMslFt(ctx.FieldElevation, ctx.Category);
        PhaseRunner.Tick(aircraft, ctx);
        lowApproach.ElapsedSeconds = LowApproachPhase.LevelHoldSeconds;
        PhaseRunner.Tick(aircraft, ctx);
        Assert.True(aircraft.Targets.DesiredVerticalRate > 0, "the low approach did not start its climb when the hold ended");
        aircraft.Altitude = 3000;
        PhaseRunner.Tick(aircraft, ctx);

        Assert.Equal(PhaseStatus.Completed, lowApproach.Status);
        return phases.Phases.OfType<DownwindPhase>().Last();
    }

    [Fact]
    public void WrongSide_Piston_PhaseChain_NoTeardrop()
    {
        // C182 wrong-side: only MidfieldCrossing → Downwind, no teardrop.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        List<Phase> phases = aircraft.Phases!.Phases;
        DumpPhases(aircraft);
        Assert.IsType<MidfieldCrossingPhase>(phases[0]);
        Assert.IsType<DownwindPhase>(phases[1]);
        Assert.DoesNotContain(phases, p => p is TeardropReentryPhase);
    }

    [Fact]
    public void TeardropReentry_RightPattern_OutboundAnchorOnPatternSide()
    {
        // Outbound anchor should be on crosswind heading from abeam (pattern-side perpendicular).
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        var teardrop = (TeardropReentryPhase)aircraft.Phases!.Phases[1];
        PhaseContext ctx = MakeContext(aircraft);
        teardrop.OnStart(ctx);

        List<NavigationTarget> route = ctx.Targets.NavigationRoute;
        Assert.True(route.Count >= 1, "Teardrop route should have at least one waypoint");
        NavigationTarget outbound = route[0];
        double bearingAbeamToOutbound = GeoMath.BearingTo(
            teardrop.Waypoints.DownwindAbeamLat,
            teardrop.Waypoints.DownwindAbeamLon,
            outbound.Position.Lat,
            outbound.Position.Lon
        );
        double expected = teardrop.Waypoints.CrosswindHeading.Degrees; // 22° for right pattern 28R

        _output.WriteLine($"Outbound anchor bearing from abeam: {bearingAbeamToOutbound:F1}° (expected ~{expected:F1}°)");
        Assert.InRange(GeoMath.AbsBearingDifference(bearingAbeamToOutbound, expected), 0, 5.0);
    }

    [Fact]
    public void TeardropReentry_LeftPattern_OutboundAnchorOnPatternSide()
    {
        // Mirror for left pattern — outbound on crosswind heading 202° for 28L.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.87, -122.21, 3000, 180); // N of field, wrong side for left pattern
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        var teardrop = (TeardropReentryPhase)aircraft.Phases!.Phases[1];
        PhaseContext ctx = MakeContext(aircraft);
        teardrop.OnStart(ctx);

        NavigationTarget outbound = ctx.Targets.NavigationRoute[0];
        double bearing = GeoMath.BearingTo(
            teardrop.Waypoints.DownwindAbeamLat,
            teardrop.Waypoints.DownwindAbeamLon,
            outbound.Position.Lat,
            outbound.Position.Lon
        );
        double expected = teardrop.Waypoints.CrosswindHeading.Degrees; // 202° for left pattern

        _output.WriteLine($"Outbound anchor bearing from abeam: {bearing:F1}° (expected ~{expected:F1}°)");
        Assert.InRange(GeoMath.AbsBearingDifference(bearing, expected), 0, 5.0);
    }

    [Fact]
    public void TeardropReentry_LeadInAndAbeamAreOn45DegreeLine()
    {
        // Right pattern: lead-in and abeam (waypoints 2 and 3 in the route) should both be
        // on the 45° reverse-entry line (bearing 337° from abeam).
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        var teardrop = (TeardropReentryPhase)aircraft.Phases!.Phases[1];
        PhaseContext ctx = MakeContext(aircraft);
        teardrop.OnStart(ctx);

        List<NavigationTarget> route = ctx.Targets.NavigationRoute;
        Assert.Equal(3, route.Count);

        double expected45Reverse = new TrueHeading(teardrop.Waypoints.DownwindHeading.Degrees + 45.0 + 180.0).Degrees;

        // Lead-in (route[1]): bearing from abeam should be ~ reverse-45° entry heading.
        double bearingLeadIn = GeoMath.BearingTo(
            teardrop.Waypoints.DownwindAbeamLat,
            teardrop.Waypoints.DownwindAbeamLon,
            route[1].Position.Lat,
            route[1].Position.Lon
        );
        Assert.InRange(GeoMath.AbsBearingDifference(bearingLeadIn, expected45Reverse), 0, 2.0);

        // Abeam (route[2]): should match the abeam point itself.
        Assert.Equal(teardrop.Waypoints.DownwindAbeamLat, route[2].Position.Lat, precision: 5);
        Assert.Equal(teardrop.Waypoints.DownwindAbeamLon, route[2].Position.Lon, precision: 5);
    }

    [Fact]
    public void WrongSide_Helicopter_CrossesAtHelicopterTpa_500Agl()
    {
        // Helicopters fly the pattern at 500 AGL per AIM 4-3-3.1.c.
        // PatternAltitudeAgl(Helicopter) = 500, so Waypoints.PatternAltitude = field + 500.
        // Wrong-side helo should cross at that altitude — not 1000, not 1500.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 1500, 0);
        aircraft.AircraftType = "R44";
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        MidfieldCrossingPhase mc = Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        Assert.Equal(AircraftCategory.Helicopter, cat);
        PhaseContext ctx = MakeContext(aircraft);
        mc.OnStart(ctx);

        double expectedAlt = runway.ElevationFt + 500.0; // helo TPA = 500 AGL
        _output.WriteLine($"Helo crossing target alt: {ctx.Targets.TargetAltitude:F0}ft (expected {expectedAlt:F0}ft = field+500 AGL)");
        Assert.Equal(expectedAlt, ctx.Targets.TargetAltitude);
        Assert.DoesNotContain(aircraft.Phases.Phases, p => p is TeardropReentryPhase);
    }

    [Fact]
    public void TeardropReentry_Jet_OutboundAnchorAt3Nm()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        var teardrop = (TeardropReentryPhase)aircraft.Phases!.Phases[1];
        PhaseContext ctx = MakeContext(aircraft);
        teardrop.OnStart(ctx);

        NavigationTarget outbound = ctx.Targets.NavigationRoute[0];
        double dist = GeoMath.DistanceNm(
            teardrop.Waypoints.DownwindAbeamLat,
            teardrop.Waypoints.DownwindAbeamLon,
            outbound.Position.Lat,
            outbound.Position.Lon
        );
        _output.WriteLine($"Jet outbound distance from abeam: {dist:F2}nm (expected 3.0nm)");
        Assert.InRange(dist, 2.95, 3.05);
    }

    [Fact]
    public void TeardropReentry_Turboprop_OutboundAnchorAt2_5Nm()
    {
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "DH8D";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        var teardrop = (TeardropReentryPhase)aircraft.Phases!.Phases[1];
        PhaseContext ctx = MakeContext(aircraft);
        teardrop.OnStart(ctx);

        NavigationTarget outbound = ctx.Targets.NavigationRoute[0];
        double dist = GeoMath.DistanceNm(
            teardrop.Waypoints.DownwindAbeamLat,
            teardrop.Waypoints.DownwindAbeamLon,
            outbound.Position.Lat,
            outbound.Position.Lon
        );
        _output.WriteLine($"Turboprop outbound distance from abeam: {dist:F2}nm (expected 2.5nm)");
        Assert.InRange(dist, 2.45, 2.55);
    }

    [Fact]
    public void TeardropReentry_AltitudeProfileNeverClimbsAboveTheEntryHeight()
    {
        // Waypoint altitude restrictions step DOWN from the crossing (entry) height to TPA: the teardrop
        // only ever sheds the AIM 4-3-3.a.2 entry height, never climbs above it — its contract is to
        // descend to pattern altitude; climbing above the circuit contradicts AIM 4-3-3.a's recommendation
        // that pattern altitude be maintained. On an authored-low field the crossing is 400 ft above the
        // circuit, so the full profile is flown: anchor TPA + 250, lead-in TPA + 50, abeam TPA.
        RunwayInfo runway = MakeOak28R();
        AircraftState aircraft = MakeAircraft(37.63, -122.21, 2500, 0);
        aircraft.AircraftType = "B738";
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = MakeAuthoredLowPatternLayout();

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        var teardrop = (TeardropReentryPhase)aircraft.Phases!.Phases[1];
        PhaseContext ctx = MakeContext(aircraft);
        teardrop.OnStart(ctx);

        List<NavigationTarget> route = ctx.Targets.NavigationRoute;
        int anchorAlt = route[0].AltitudeRestriction!.Altitude1Ft;
        int leadInAlt = route[1].AltitudeRestriction!.Altitude1Ft;
        int abeamAlt = route[2].AltitudeRestriction!.Altitude1Ft;
        int tpa = (int)teardrop.Waypoints.PatternAltitude;

        _output.WriteLine($"Altitude profile: anchor={anchorAlt}, lead-in={leadInAlt}, abeam={abeamAlt}, TPA={tpa}");
        Assert.Equal(tpa + 250, anchorAlt);
        Assert.Equal(tpa + 50, leadInAlt);
        Assert.Equal(tpa, abeamAlt);
    }
}
