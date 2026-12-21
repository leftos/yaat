using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Phases;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3884: <see cref="DepartureProcedurePhase"/> flies a VCOA's <see cref="ProcedureLegType.ClimbOverAirport"/> leg, built by
/// <see cref="OdpRouteResolver.BuildVcoaRoute"/> from the committed ZOA <c>Odps</c> files on real navdata: the aircraft orbits over
/// the airport within 0.869 x the published VCOA visibility of the airport reference point until it is at the VCOA altitude,
/// crosses the field (over a runway, or within 0.5 NM of the reference point), on the published crossing direction within 45
/// degrees when there is one, then flies on. Each aircraft starts airborne at the runway's departure end, as the procedure begins
/// past the takeoff's TERPS gate.
/// </summary>
public sealed class VcoaClimbTests
{
    private const int MaxSeconds = 1_800;
    private const double CrossingRadiusNm = 0.5;
    private const double NmPerSm = 0.869;
    private const double FeetPerNm = 6_076.12;

    private readonly ITestOutputHelper _output;

    public VcoaClimbTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Merced13_Piston_StaysWithinTheVcoaVisibility_CrossesTheFieldAt2200_ThenTurnsTowardFra()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA01", "KMER", "13", "FRA"));
        LatLon arp = Arp("KMER");
        double limitNm = NmPerSm * 3;

        Crossing crossing = FlyUntilTheLegEnds(engine, ac, phase, arp, 2_200);

        _output.WriteLine(
            $"farthest below 2200: {crossing.FarthestBelowNm:F2} nm; crossed at {crossing.AltitudeFt:F0} ft, {crossing.DistanceNm:F2} nm"
        );
        Assert.True(crossing.FarthestBelowNm <= limitNm, $"flew {crossing.FarthestBelowNm:F2} nm from the field below 2200, beyond {limitNm:F3} nm");
        Assert.True(crossing.AltitudeFt >= 2_200, $"crossed the field at {crossing.AltitudeFt:F0} ft");
        Assert.True(OverTheField("KMER", crossing.Position, arp), $"the leg ended {crossing.DistanceNm:F2} nm from the field, over no runway");
        Assert.NotEqual(PhaseStatus.Active, phase.Status);
        Assert.Equal("FRA", ac.Targets.NavigationRoute.FirstOrDefault()?.Name);

        LatLon fra = HoldingInboundCourseTests.FixPosition("FRA");
        for (int second = 0; second < 120; second++)
        {
            engine.TickOneSecond();
        }

        var toFra = new TrueHeading(GeoMath.BearingTo(ac.Position, fra));
        Assert.True(
            ac.TrueTrack.AbsAngleTo(toFra) < 15,
            $"track {ac.TrueTrack.Degrees:F0} two minutes after the crossing, FRA bears {toFra.Degrees:F0}"
        );
    }

    [Fact]
    public void NutTree20_CrossesTheFieldEastbound()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA02", "KVCB", "20", "SAC"));
        ProcedureLeg climb = phase.Legs[0];
        Assert.Equal(ProcedureLegType.ClimbOverAirport, climb.Type);
        Assert.Equal(90, climb.CrossingCourseMagnetic);

        Crossing crossing = FlyUntilTheLegEnds(engine, ac, phase, Arp("KVCB"), 1_300);

        _output.WriteLine($"crossed at {crossing.AltitudeFt:F0} ft on magnetic track {crossing.MagneticTrack:F0}");
        Assert.True(crossing.AltitudeFt >= 1_300, $"crossed the field at {crossing.AltitudeFt:F0} ft");
        Assert.True(
            GeoMath.AbsBearingDifference(crossing.MagneticTrack, 90) <= 45,
            $"crossed on magnetic track {crossing.MagneticTrack:F0}, not eastbound"
        );
        Assert.True(
            OverTheField("KVCB", crossing.Position, Arp("KVCB")),
            $"the leg ended {crossing.DistanceNm:F2} nm from the field, over no runway"
        );
    }

    [Fact]
    public void Monterey10L_VcoaLegs_ClimbOverTheAirportTo1800_ThenCourseToSns_ThenTheSnsClimbHold()
    {
        AircraftState ac = Airborne("VCA03", new VcoaCase("VCA03", "KMRY", "10L", "SNS V25 CASRA"));

        DepartureRouteResult route = Assert.IsType<DepartureRouteResult>(OdpRouteResolver.BuildVcoaRoute(ac, "10L", null, null));

        List<ProcedureLeg> legs = Assert.IsType<List<ProcedureLeg>>(route.ProcedureLegs);
        Assert.Equal([ProcedureLegType.ClimbOverAirport, ProcedureLegType.CourseToFix, ProcedureLegType.HoldToAltitude], legs.Select(l => l.Type));
        Assert.Equal(1_800, legs[0].TargetAltitudeFt);
        Assert.Null(legs[0].FixName);
        Assert.Equal("KMRY", legs[0].AirportId);
        Assert.Equal("SNS", legs[1].FixName);
        Assert.Equal("SNS", legs[2].FixName);
    }

    [Fact]
    public void SnapshotInTheOrbit_RestoresAndCrossesAsATwinThatWasNotRestored()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA04", "KMER", "13", "FRA"));
        SimulationEngine twinEngine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState twin, DepartureProcedurePhase twinPhase) = Install(twinEngine, new VcoaCase("VCA04", "KMER", "13", "FRA"));
        for (int second = 0; second < 45; second++)
        {
            engine.TickOneSecond();
            twinEngine.TickOneSecond();
        }

        Assert.True(phase.Status == PhaseStatus.Active, "setup: the procedure ended before the snapshot");
        Assert.True(ac.Altitude < 2_200, $"setup: at {ac.Altitude:F0} ft at the snapshot, not climbing in the orbit");
        string json = JsonSerializer.Serialize(phase.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.Contains("VcoaOrbitCentre", json, StringComparison.Ordinal);
        Assert.Contains("OrbitRadiusNm", json, StringComparison.Ordinal);
        Assert.Contains("AirportId", json, StringComparison.Ordinal);
        DepartureProcedurePhaseDto dto = Assert.IsType<DepartureProcedurePhaseDto>(
            JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default)
        );
        var restored = DepartureProcedurePhase.FromSnapshot(dto);
        PhaseList phases = Assert.IsType<PhaseList>(ac.Phases);
        phases.Phases[phases.Phases.IndexOf(phase)] = restored;
        Assert.Equal(phase.VcoaOrbitCentre, restored.VcoaOrbitCentre);

        int restoredDone = FlyToCompletion(engine, ac, restored);
        int twinDone = FlyToCompletion(twinEngine, twin, twinPhase);

        Assert.Equal(twinDone, restoredDone);
        double apartFt = GeoMath.DistanceNm(ac.Position, twin.Position) * FeetPerNm;
        Assert.True(apartFt <= 1, $"the restored run ended {apartFt:F2} ft from its twin");
        Assert.True(Math.Abs(ac.Altitude - twin.Altitude) <= 1, $"the restored run ended at {ac.Altitude:F1} ft, its twin at {twin.Altitude:F1} ft");
    }

    [Fact]
    public void TurnRateGivenInTheOrbit_KeepsTheControllersRate_ThroughTheLegAndAfterIt()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA05", "KMER", "13", "FRA"));
        for (int second = 0; second < 45; second++)
        {
            engine.TickOneSecond();
        }

        Assert.NotNull(phase.VcoaOrbitCentre);
        CommandResult trate = engine.SendCommand(ac.Callsign, "TRATE 5");
        Assert.True(trate.Success, trate.Message);
        Assert.True(phase.Status == PhaseStatus.Active, "the turn rate ended the procedure");
        for (int second = 0; (phase.Status == PhaseStatus.Active) && (phase.ActiveLegIndex == 0); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the climb over the airport never ended");
            engine.TickOneSecond();
            Assert.True(ac.Targets.TurnRateOverride == 5.0, $"turn rate {ac.Targets.TurnRateOverride} {second + 1} s after TRATE 5");
        }

        for (int second = 0; second < 10; second++)
        {
            engine.TickOneSecond();
            Assert.True(ac.Targets.TurnRateOverride == 5.0, $"turn rate {ac.Targets.TurnRateOverride} {second + 1} s after the leg ended");
        }
    }

    [Fact]
    public void NutTree20_LeftTheOrbitForTheField_StaysCrossingThoughTheBearingDriftsOffEastbound()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA06", "KVCB", "20", "SAC"));
        LatLon arp = Arp("KVCB");
        for (int second = 0; Dto(phase).VcoaCrossing != true; second++)
        {
            Assert.True(second < MaxSeconds, "hung: the aircraft never left the orbit for the field");
            engine.TickOneSecond();
            Assert.True((phase.Status == PhaseStatus.Active) && (phase.ActiveLegIndex == 0), "setup: the leg ended before it left the orbit");
        }

        // Real flight does not reach it on this field; set it up: 1.5 NM south of the field flying north, the bearing to the field
        // 90 degrees off the eastbound crossing course, outside the 45 degrees that let it leave the orbit.
        ac.Position = GeoMath.ProjectPoint(arp, new TrueHeading(180), 1.5);
        ac.TrueHeading = new TrueHeading(0);
        ac.TrueTrack = ac.TrueHeading;
        for (int second = 0; second < 5; second++)
        {
            engine.TickOneSecond();
            Assert.True(Dto(phase).VcoaCrossing == true, $"went back to the orbit {second + 1} s after the bearing drifted");
            Assert.Equal(0, phase.ActiveLegIndex);
        }
    }

    [Fact]
    public void TwelveN21_E75L_OrbitsAtNoMoreThan30DegreesOfBank()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA07", "12N", "21", "SAX", "E75L"));
        LatLon arp = Arp("12N");
        Assert.Equal(ProcedureLegType.ClimbOverAirport, phase.Legs[0].Type);

        LegFlight flight = FlyTheLegBelow(engine, ac, phase, 1_800);

        Assert.True(flight.MaxBankBelowDeg <= 30.5, $"banked {flight.MaxBankBelowDeg:F1} degrees in the orbit below 1800 ft");
        Assert.NotEmpty(flight.Ceilings);
        Assert.All(flight.Ceilings, c => Assert.True((c is { } kts) && (Math.Abs(kts - 156) <= 1), $"speed ceiling {c} in the orbit"));

        LegEnd end = FlyOnToTheLegEnd(engine, ac, phase, arp, 300);

        _output.WriteLine($"crossed {end.Seconds} s after 1800 ft at {end.AltitudeFt:F0} ft, {end.DistanceNm:F2} nm from the field");
        Assert.True(end.AltitudeFt >= 1_800, $"crossed the field at {end.AltitudeFt:F0} ft");
        Assert.True(OverTheField("12N", end.Position, arp), $"the leg ended {end.DistanceNm:F2} nm from the field, over no runway");
        Assert.Equal("SAX", ac.Targets.NavigationRoute.FirstOrDefault()?.Name);
    }

    [Fact]
    public void TwelveN21_E75L_WindAloft_HoldsALowerCeiling()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 210, Speed = 15 }] };
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA08", "12N", "21", "SAX", "E75L"));

        LegFlight flight = FlyTheLeg(engine, ac, phase, 1_800);

        Assert.NotEmpty(flight.Ceilings);
        Assert.All(flight.Ceilings, c => Assert.True((c is { } kts) && (kts <= 146) && (kts >= 141), $"speed ceiling {c} in the orbit, wind 15 kt"));
    }

    [Fact]
    public void TwelveN21_E75L_TenKnotWind_HoldsTheFitCeiling146()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 210, Speed = 10 }] };
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA11", "12N", "21", "SAX", "E75L"));

        LegFlight flight = FlyTheLeg(engine, ac, phase, 1_800);

        Assert.NotEmpty(flight.Ceilings);
        Assert.All(flight.Ceilings, c => Assert.True((c is { } kts) && (Math.Abs(kts - 146) <= 1), $"speed ceiling {c} in the orbit, wind 10 kt"));
    }

    [Fact]
    public void TwelveN21_E75L_GustingWind_HoldsOneCeilingThroughTheOrbit()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        engine.World.Weather = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 210,
                    Speed = 10,
                    Gusts = 20,
                    DirectionVariabilityDeg = 30,
                },
            ],
        };
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA12", "12N", "21", "SAX", "E75L"));

        LegFlight flight = FlyTheLeg(engine, ac, phase, 1_800);

        Assert.NotEmpty(flight.Ceilings);
        Assert.Single(flight.Ceilings.Distinct());
    }

    [Fact]
    public void TwelveN21_E75L_AtTheVcoaAltitude_HoldsNoFitCeiling_AndSpd200IsFlown()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA13", "12N", "21", "SAX", "E75L"));
        for (int second = 0; ac.Altitude < 1_800; second++)
        {
            Assert.True(second < MaxSeconds, "hung: never reached 1800 ft");
            engine.TickOneSecond();
        }

        engine.TickOneSecond();

        Assert.True((phase.Status == PhaseStatus.Active) && (phase.ActiveLegIndex == 0), "setup: the climb over the airport ended at 1800 ft");
        Assert.Null(ac.Targets.SpeedCeiling);
        CommandResult spd = engine.SendCommand(ac.Callsign, "SPD 200");
        Assert.True(spd.Success, spd.Message);
    }

    [Fact]
    public void TwelveN21_E75L_Spd250AtTheVcoaAltitude_ExtendsThenCrossesTheField()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA14", "12N", "21", "SAX", "E75L"));
        LatLon arp = Arp("12N");
        for (int second = 0; ac.Altitude < 1_800; second++)
        {
            Assert.True(second < MaxSeconds, "hung: never reached 1800 ft");
            engine.TickOneSecond();
        }

        engine.TickOneSecond();

        Assert.True((phase.Status == PhaseStatus.Active) && (phase.ActiveLegIndex == 0), "setup: the climb over the airport ended at 1800 ft");
        Assert.Null(ac.Targets.SpeedCeiling);
        CommandResult spd = engine.SendCommand(ac.Callsign, "SPD 250");
        Assert.True(spd.Success, spd.Message);

        LegEnd end = FlyOnToTheLegEnd(engine, ac, phase, arp, 600);

        _output.WriteLine($"crossed {end.Seconds} s after 1800 ft at {end.AltitudeFt:F0} ft, {end.DistanceNm:F2} nm from the field");
        Assert.True(end.AltitudeFt >= 1_800, $"crossed the field at {end.AltitudeFt:F0} ft");
        Assert.True(OverTheField("12N", end.Position, arp), $"the leg ended {end.DistanceNm:F2} nm from the field, over no runway");
    }

    [Fact]
    public void TwelveN21_E75L_FieldInsideItsTurnCircle_HoldsItsHeading()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA15", "12N", "21", "SAX", "E75L"));
        LatLon arp = Arp("12N");
        LeaveOrbitForTheField(engine, phase);

        // 0.8 NM west of the field heading and tracking north: outside the 0.5 NM capture, the field lies east inside the turn circle.
        StageHeadingNorth(ac, arp, 0.8);
        ac.Targets.TargetTrueHeading = ac.TrueHeading;
        (double rate, double radiusNm) = FieldTurn(ac);
        string staging = $"GS {ac.GroundSpeed:F1} kt, rate {rate:F2} deg/s, R_g {radiusNm:F2} nm, R_g + 0.1 {radiusNm + 0.1:F2} nm";
        _output.WriteLine($"staged 0.8 nm west: {staging}");
        engine.TickOneSecond();

        Assert.True(Dto(phase).VcoaCrossing == true, "went back to the orbit");
        Assert.Equal(0, phase.ActiveLegIndex);
        Assert.NotNull(ac.Targets.TargetTrueHeading);
        Assert.True(
            ac.Targets.TargetTrueHeading.Value.AbsAngleTo(new TrueHeading(0)) <= 1.0,
            $"target heading {ac.Targets.TargetTrueHeading.Value.Degrees:F1} with the field inside the turn circle ({staging})"
        );
    }

    [Fact]
    public void TwelveN21_E75L_FieldInTheHysteresisBand_HoldsUnlatched_TurnsLatched()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA16", "12N", "21", "SAX", "E75L"));
        LatLon arp = Arp("12N");
        LeaveOrbitForTheField(engine, phase);
        (double rate, double radiusNm) = FieldTurn(ac);

        // The field 2 R_g east of the aircraft puts the turn centre R_g from it, inside the band between R_g - 0.1 and R_g + 0.1.
        StageHeadingNorth(ac, arp, 2.0 * radiusNm);
        ac.Targets.TargetTrueHeading = ac.TrueHeading;
        LatLon centre = GeoMath.ProjectPoint(ac.Position, new TrueHeading(90), radiusNm);
        string staging =
            $"GS {ac.GroundSpeed:F1} kt, rate {rate:F2} deg/s, R_g {radiusNm:F2} nm, "
            + $"centre to field {GeoMath.DistanceNm(centre, arp):F2} nm, aircraft to field {GeoMath.DistanceNm(ac.Position, arp):F2} nm";
        _output.WriteLine($"case A (unlatched): {staging}");
        engine.TickOneSecond();

        Assert.True(Dto(phase).VcoaCrossing == true, "went back to the orbit");
        Assert.Equal(0, phase.ActiveLegIndex);
        Assert.NotNull(ac.Targets.TargetTrueHeading);
        Assert.True(
            ac.Targets.TargetTrueHeading.Value.AbsAngleTo(new TrueHeading(0)) <= 1.0,
            $"case A: target heading {ac.Targets.TargetTrueHeading.Value.Degrees:F1} unlatched in the band ({staging})"
        );

        StageHeadingNorth(ac, arp, 2.0 * radiusNm);
        ac.Targets.TargetTrueHeading = new TrueHeading(30);
        _output.WriteLine($"case B (latched): {staging}");
        engine.TickOneSecond();

        Assert.True(Dto(phase).VcoaCrossing == true, "went back to the orbit");
        Assert.Equal(0, phase.ActiveLegIndex);
        Assert.NotNull(ac.Targets.TargetTrueHeading);
        var toField = new TrueHeading(GeoMath.BearingTo(ac.Position, arp));
        Assert.True(
            ac.Targets.TargetTrueHeading.Value.AbsAngleTo(toField) <= 2.0,
            $"case B: target heading {ac.Targets.TargetTrueHeading.Value.Degrees:F1}, field bears {toField.Degrees:F1} ({staging})"
        );
    }

    [Fact]
    public void Tahoe18_B738_OrbitsAtNoMoreThan30DegreesOfBank()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA09", "KTVL", "18", "FMG", "B738", 13_000));
        Assert.Equal(ProcedureLegType.ClimbOverAirport, phase.Legs[0].Type);
        double altitudeFt = Assert.IsType<double>(phase.Legs[0].TargetAltitudeFt);

        LegFlight flight = FlyTheLeg(engine, ac, phase, altitudeFt);

        Assert.True(flight.MaxBankBelowDeg <= 30.5, $"banked {flight.MaxBankBelowDeg:F1} degrees in the orbit below {altitudeFt:F0} ft");
    }

    [Fact]
    public void Merced13_C172_HoldsNoFitCeiling()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA10", "KMER", "13", "FRA"));

        LegFlight flight = FlyTheLeg(engine, ac, phase, 2_200);

        Assert.NotEmpty(flight.Ceilings);
        Assert.All(flight.Ceilings, c => Assert.Null(c));
    }

    [Fact]
    public void Boulder27_Piston_OrbitsTo4100_PositionsNorth_CrossesBldSoutheastBound()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA21", "KBVU", "27", "LYNSY", CruiseFt: 8_000));
        Assert.Equal("BLD", phase.Legs[1].FixName);
        Assert.Equal(150, phase.Legs[1].CrossingCourseMagnetic);

        FixCrossing crossing = FlyUntilTheFixIsCrossed(engine, ac, phase, Arp("KBVU"), 4_100);

        AssertCrossed(crossing, NmPerSm * 3, 4_100);
        double bldLatitude = Assert.IsType<LatLon>(phase.Legs[1].FixPosition).Lat;
        Assert.True(crossing.NorthmostLatitude > bldLatitude, $"never north of BLD ({crossing.NorthmostLatitude:F4} vs {bldLatitude:F4})");
    }

    [Fact]
    public void Boulder27_Piston_With20KnotCrosswind_CrossesBldSoutheastBound_WithoutLooping()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 250, Speed = 20 }] };
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA25", "KBVU", "27", "LYNSY", CruiseFt: 8_000));

        FixCrossing crossing = FlyUntilTheFixIsCrossed(engine, ac, phase, Arp("KBVU"), 4_100);

        AssertCrossed(crossing, NmPerSm * 3, 4_100);
        Assert.True(crossing.SetUpAfterLinedUp == 0, $"turned back to the set-up point on {crossing.SetUpAfterLinedUp} ticks after lining up");
    }

    [Fact]
    public void Mojave22_CrossesWavorSouthwestBound()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA22", "KMHV", "22", "LHS", CruiseFt: 10_000));
        Assert.Equal("WAVOR", phase.Legs[1].FixName);
        Assert.Equal(203, phase.Legs[1].CrossingCourseMagnetic);

        FixCrossing crossing = FlyUntilTheFixIsCrossed(engine, ac, phase, Arp("KMHV"), 5_500);

        AssertCrossed(crossing, NmPerSm * 3, 5_500);
    }

    [Fact]
    public void Steamboat14_FliesDirectToBqz_WithNoPositioning()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA23", "KSBS", "14", "SBURG", CruiseFt: 16_000));
        Assert.Equal("BQZ", phase.Legs[1].FixName);
        Assert.Equal(172, phase.Legs[1].CrossingCourseMagnetic);

        FixCrossing crossing = FlyUntilTheFixIsCrossed(engine, ac, phase, Arp("KSBS"), 10_400);

        AssertCrossed(crossing, NmPerSm * 3, 10_400);
        Assert.True(crossing.SetUpTicks == 0, $"steered to the set-up point on {crossing.SetUpTicks} ticks of the crossing leg");
    }

    [Fact]
    public void SnapshotInTheCrossing_RestoresAndCrossesAsATwin()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, new VcoaCase("VCA24", "KBVU", "27", "LYNSY", CruiseFt: 8_000));
        SimulationEngine twinEngine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState twin, DepartureProcedurePhase twinPhase) = Install(twinEngine, new VcoaCase("VCA24", "KBVU", "27", "LYNSY", CruiseFt: 8_000));
        for (int second = 0; phase.ActiveLegIndex < 1; second++)
        {
            engine.TickOneSecond();
            twinEngine.TickOneSecond();
            Assert.True((second < MaxSeconds) && (phase.Status == PhaseStatus.Active), "setup: the procedure never reached the crossing leg");
        }

        for (int second = 0; second < 30; second++)
        {
            engine.TickOneSecond();
            twinEngine.TickOneSecond();
        }

        Assert.True((phase.Status == PhaseStatus.Active) && (phase.ActiveLegIndex == 1), "setup: the crossing leg ended before the snapshot");
        string json = JsonSerializer.Serialize(phase.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.Contains("CrossingCourseMagnetic", json, StringComparison.Ordinal);
        DepartureProcedurePhaseDto dto = Assert.IsType<DepartureProcedurePhaseDto>(
            JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default)
        );
        var restored = DepartureProcedurePhase.FromSnapshot(dto);
        PhaseList phases = Assert.IsType<PhaseList>(ac.Phases);
        phases.Phases[phases.Phases.IndexOf(phase)] = restored;

        int restoredDone = FlyToCompletion(engine, ac, restored);
        int twinDone = FlyToCompletion(twinEngine, twin, twinPhase);

        Assert.Equal(twinDone, restoredDone);
        double apartFt = GeoMath.DistanceNm(ac.Position, twin.Position) * FeetPerNm;
        Assert.True(apartFt <= 1, $"the restored run ended {apartFt:F2} ft from its twin");
        Assert.True(Math.Abs(ac.Altitude - twin.Altitude) <= 1, $"the restored run ended at {ac.Altitude:F1} ft, its twin at {twin.Altitude:F1} ft");
    }

    private static DepartureProcedurePhaseDto Dto(DepartureProcedurePhase phase) => Assert.IsType<DepartureProcedurePhaseDto>(phase.ToSnapshot());

    /// <summary>Flies until the aircraft leaves the orbit for the field, the leg still the first and active.</summary>
    private static void LeaveOrbitForTheField(SimulationEngine engine, DepartureProcedurePhase phase)
    {
        for (int second = 0; Dto(phase).VcoaCrossing != true; second++)
        {
            Assert.True(second < MaxSeconds, "hung: the aircraft never left the orbit for the field");
            engine.TickOneSecond();
            Assert.True((phase.Status == PhaseStatus.Active) && (phase.ActiveLegIndex == 0), "setup: the leg ended before it left the orbit");
        }
    }

    /// <summary>The turn rate and ground-speed turn radius as the field steering takes them at <paramref name="ac"/>'s state.</summary>
    private static (double RateDegPerSec, double RadiusNm) FieldTurn(AircraftState ac)
    {
        double standard = AircraftPerformance.TurnRate(ac.AircraftType, AircraftCategorization.Categorize(ac.AircraftType));
        double rate = Math.Min(standard, VcoaOrbitFit.MaxTurnRate(WindInterpolator.IasToTas(ac.IndicatedAirspeed, ac.Altitude)));
        return (rate, TurnShape.RadiusNm(ac.GroundSpeed, rate));
    }

    /// <summary>Places the aircraft <paramref name="westNm"/> NM west of <paramref name="arp"/>, heading and tracking 000 true.</summary>
    private static void StageHeadingNorth(AircraftState ac, LatLon arp, double westNm)
    {
        ac.Position = GeoMath.ProjectPoint(arp, new TrueHeading(270), westNm);
        ac.TrueHeading = new TrueHeading(0);
        ac.TrueTrack = ac.TrueHeading;
    }

    /// <summary>Where the climb-over-airport leg ended and the farthest the aircraft flew from the field below the VCOA altitude.</summary>
    private sealed record Crossing(LatLon Position, double AltitudeFt, double MagneticTrack, double DistanceNm, double FarthestBelowNm);

    /// <summary>Where the climb-over-airport leg ended and the simulated seconds flown to it.</summary>
    private sealed record LegEnd(LatLon Position, double AltitudeFt, double DistanceNm, int Seconds);

    /// <summary>One VCOA case: the callsign, the airport, the runway, the filed route.</summary>
    private sealed record VcoaCase(string Callsign, string Airport, string Runway, string Route, string Type = "C172", int CruiseFt = 5_000);

    /// <summary>
    /// What the climb-over-airport leg flew: the most bank and the speed ceiling on each tick of the leg below the VCOA altitude.
    /// </summary>
    private sealed record LegFlight(double MaxBankBelowDeg, List<double?> Ceilings);

    /// <summary>
    /// Flies until the climb-over-airport leg (the first) sequences or the procedure ends; the aircraft's position, altitude and
    /// track on the tick the leg ended (the engine moves the aircraft before its phases tick), and the farthest it flew from
    /// <paramref name="arp"/> below <paramref name="altitudeFt"/>.
    /// </summary>
    private Crossing FlyUntilTheLegEnds(SimulationEngine engine, AircraftState ac, DepartureProcedurePhase phase, LatLon arp, double altitudeFt)
    {
        double farthest = 0;
        for (int second = 0; second < MaxSeconds; second++)
        {
            engine.TickOneSecond();
            (LatLon position, double altitude, double track) = (ac.Position, ac.Altitude, ac.MagneticTrack.Degrees);
            farthest = (altitude < altitudeFt) ? Math.Max(farthest, GeoMath.DistanceNm(position, arp)) : farthest;
            if ((phase.Status != PhaseStatus.Active) || (phase.ActiveLegIndex > 0))
            {
                _output.WriteLine($"the climb over the airport ended at t={second}");
                return new Crossing(position, altitude, track, GeoMath.DistanceNm(position, arp), farthest);
            }
        }

        Assert.Fail($"hung: the climb over the airport never ended (alt={ac.Altitude:F0})");
        return new Crossing(ac.Position, ac.Altitude, 0, 0, farthest);
    }

    /// <summary>
    /// Flies on from the aircraft's present state until the climb-over-airport leg (the first) sequences or the procedure ends,
    /// within <paramref name="maxSeconds"/> simulated seconds of the call; where the leg ended and the seconds it took.
    /// </summary>
    private LegEnd FlyOnToTheLegEnd(SimulationEngine engine, AircraftState ac, DepartureProcedurePhase phase, LatLon arp, int maxSeconds)
    {
        for (int second = 1; second <= maxSeconds; second++)
        {
            engine.TickOneSecond();
            if ((phase.Status != PhaseStatus.Active) || (phase.ActiveLegIndex > 0))
            {
                _output.WriteLine($"the climb over the airport ended {second} s later at {ac.Altitude:F0} ft");
                return new LegEnd(ac.Position, ac.Altitude, GeoMath.DistanceNm(ac.Position, arp), second);
            }
        }

        Assert.Fail(
            $"hung: the climb over the airport did not end within {maxSeconds} s (alt={ac.Altitude:F0}, "
                + $"{GeoMath.DistanceNm(ac.Position, arp):F2} nm from the field, track {ac.TrueTrack.Degrees:F0}, "
                + $"target {ac.Targets.TargetTrueHeading?.Degrees:F0}, crossing {Dto(phase).VcoaCrossing})"
        );
        return new LegEnd(ac.Position, ac.Altitude, 0, maxSeconds);
    }

    /// <summary>
    /// Flies until the climb-over-airport leg (the first) sequences or the procedure ends, reading the bank and the speed ceiling on
    /// every tick of the leg below <paramref name="altitudeFt"/>.
    /// </summary>
    private LegFlight FlyTheLeg(SimulationEngine engine, AircraftState ac, DepartureProcedurePhase phase, double altitudeFt)
    {
        double maxBank = 0;
        var ceilings = new List<double?>();
        for (int second = 0; second < MaxSeconds; second++)
        {
            engine.TickOneSecond();
            if ((phase.Status != PhaseStatus.Active) || (phase.ActiveLegIndex > 0))
            {
                _output.WriteLine($"the climb over the airport ended at t={second}; most bank below {altitudeFt:F0} ft {maxBank:F1}");
                return new LegFlight(maxBank, ceilings);
            }

            if (ac.Altitude < altitudeFt)
            {
                ceilings.Add(ac.Targets.SpeedCeiling);
                maxBank = Math.Max(maxBank, Math.Abs(ac.BankAngle));
            }
        }

        Assert.Fail($"hung: the climb over the airport never ended (alt={ac.Altitude:F0})");
        return new LegFlight(maxBank, ceilings);
    }

    /// <summary>
    /// Flies the climb-over-airport leg (the first) until the aircraft first reaches <paramref name="altitudeFt"/> or the leg ends,
    /// reading the bank and the speed ceiling on every tick below it.
    /// </summary>
    private LegFlight FlyTheLegBelow(SimulationEngine engine, AircraftState ac, DepartureProcedurePhase phase, double altitudeFt)
    {
        double maxBank = 0;
        var ceilings = new List<double?>();
        for (int second = 0; second < MaxSeconds; second++)
        {
            engine.TickOneSecond();
            if ((phase.Status != PhaseStatus.Active) || (phase.ActiveLegIndex > 0) || (ac.Altitude >= altitudeFt))
            {
                _output.WriteLine($"reached {ac.Altitude:F0} ft at t={second}; most bank below {altitudeFt:F0} ft {maxBank:F1}");
                return new LegFlight(maxBank, ceilings);
            }

            ceilings.Add(ac.Targets.SpeedCeiling);
            maxBank = Math.Max(maxBank, Math.Abs(ac.BankAngle));
        }

        Assert.Fail($"hung: never reached {altitudeFt:F0} ft in the climb over the airport (alt={ac.Altitude:F0})");
        return new LegFlight(maxBank, ceilings);
    }

    private int FlyToCompletion(SimulationEngine engine, AircraftState ac, DepartureProcedurePhase phase)
    {
        for (int second = 0; second < MaxSeconds; second++)
        {
            engine.TickOneSecond();
            if (phase.Status != PhaseStatus.Active)
            {
                _output.WriteLine($"procedure ended at t={second}: alt={ac.Altitude:F0}");
                return second + 1;
            }
        }

        Assert.Fail($"hung: the procedure never ended (alt={ac.Altitude:F0})");
        return MaxSeconds;
    }

    /// <summary>
    /// Where a VCOA's crossing leg (the second) sequenced and what the flight to it did: the distance from the fix of the track flown
    /// on the sequencing tick, the true track and altitude on that tick, the course the crossing is judged on (true), the farthest the
    /// aircraft flew from the airport below the VCOA altitude, the northmost latitude on the crossing leg, the crossing-leg ticks the
    /// steering chose the set-up point (not lined up, <see cref="VcoaClimbSteering.LinedUp"/>), and those after the first lined-up tick.
    /// </summary>
    private sealed record FixCrossing(
        double SequencingNm,
        double TrueTrack,
        double AltitudeFt,
        double CourseTrue,
        double FarthestBelowNm,
        double NorthmostLatitude,
        int SetUpTicks,
        int SetUpAfterLinedUp
    );

    /// <summary>
    /// Flies until the crossing leg (the second) sequences or the procedure ends, reading on each crossing-leg tick whether the
    /// steering chose the set-up point, judged on the state the phase steered from (the engine moves the aircraft before its phases
    /// tick), and the farthest from <paramref name="arp"/> below <paramref name="altitudeFt"/>.
    /// </summary>
    private FixCrossing FlyUntilTheFixIsCrossed(
        SimulationEngine engine,
        AircraftState ac,
        DepartureProcedurePhase phase,
        LatLon arp,
        double altitudeFt
    )
    {
        ProcedureLeg leg = phase.Legs[1];
        LatLon fix = Assert.IsType<LatLon>(leg.FixPosition);
        double courseMagnetic = Assert.IsType<double>(leg.CrossingCourseMagnetic);
        (double farthest, double northmost, int setUp, int setUpAfter, bool linedUpOnce) = (0.0, -90.0, 0, 0, false);
        for (int second = 0; second < MaxSeconds * 2; second++)
        {
            LatLon before = ac.Position;
            engine.TickOneSecond();
            farthest = (ac.Altitude < altitudeFt) ? Math.Max(farthest, GeoMath.DistanceNm(ac.Position, arp)) : farthest;
            double courseTrue = new MagneticHeading(courseMagnetic).ToTrue(ac.Declination).Degrees;
            if ((phase.Status != PhaseStatus.Active) || (phase.ActiveLegIndex > 1))
            {
                var crossing = new FixCrossing(
                    SegmentDistanceNm(fix, before, ac.Position),
                    ac.TrueTrack.Degrees,
                    ac.Altitude,
                    courseTrue,
                    farthest,
                    northmost,
                    setUp,
                    setUpAfter
                );
                _output.WriteLine(
                    $"{leg.FixName} crossed at t={second}: {crossing.SequencingNm:F2} nm at sequencing, track {crossing.TrueTrack:F0}T "
                        + $"(course {courseTrue:F0}T), {crossing.AltitudeFt:F0} ft; farthest below {altitudeFt:F0} ft {farthest:F2} nm; "
                        + $"set-up ticks {setUp}, after lined up {setUpAfter}"
                );
                return crossing;
            }

            if (phase.ActiveLegIndex == 1)
            {
                northmost = Math.Max(northmost, ac.Position.Lat);
                bool linedUp = VcoaClimbSteering.LinedUp(ac, fix, courseTrue);
                setUp += linedUp ? 0 : 1;
                setUpAfter += ((!linedUp) && linedUpOnce) ? 1 : 0;
                linedUpOnce |= linedUp;
            }
        }

        Assert.Fail($"hung: {leg.FixName} never crossed (alt={ac.Altitude:F0}, leg {phase.ActiveLegIndex})");
        return new FixCrossing(0, 0, 0, courseMagnetic, farthest, northmost, setUp, setUpAfter);
    }

    /// <summary>
    /// The crossing within 0.5 NM of the fix on the sequencing tick, on a track within 45 degrees of the course after it (so never on
    /// a pass the other way), at or above <paramref name="altitudeFt"/>, with the climb below it within <paramref name="limitNm"/> of
    /// the airport.
    /// </summary>
    private static void AssertCrossed(FixCrossing crossing, double limitNm, double altitudeFt)
    {
        Assert.True(crossing.SequencingNm < CrossingRadiusNm, $"sequenced {crossing.SequencingNm:F2} nm from the fix");
        Assert.True(
            GeoMath.AbsBearingDifference(crossing.TrueTrack, crossing.CourseTrue) <= 45,
            $"crossed on track {crossing.TrueTrack:F0}T, course {crossing.CourseTrue:F0}T"
        );
        Assert.True(crossing.AltitudeFt >= altitudeFt, $"crossed at {crossing.AltitudeFt:F0} ft");
        Assert.True(crossing.FarthestBelowNm <= limitNm, $"flew {crossing.FarthestBelowNm:F2} nm from the field below {altitudeFt:F0}");
        Assert.True(crossing.SetUpAfterLinedUp == 0, $"turned back to the set-up point on {crossing.SetUpAfterLinedUp} ticks after lining up");
    }

    /// <summary>
    /// Distance in NM from <paramref name="point"/> to the segment <paramref name="start"/> to <paramref name="end"/>.
    /// </summary>
    private static double SegmentDistanceNm(LatLon point, LatLon start, LatLon end)
    {
        double lengthNm = GeoMath.DistanceNm(start, end);
        if (lengthNm <= 0.0)
        {
            return GeoMath.DistanceNm(point, start);
        }

        var track = new TrueHeading(GeoMath.BearingTo(start, end));
        double alongNm = GeoMath.AlongTrackDistanceNm(point, start, track);
        return ((alongNm >= 0.0) && (alongNm <= lengthNm))
            ? Math.Abs(GeoMath.SignedCrossTrackDistanceNm(point, start, track))
            : Math.Min(GeoMath.DistanceNm(point, start), GeoMath.DistanceNm(point, end));
    }

    /// <summary>Whether <paramref name="position"/> is within 0.5 NM of the airport reference point or over one of its runways.</summary>
    private static bool OverTheField(string airport, LatLon position, LatLon arp) =>
        (GeoMath.DistanceNm(position, arp) < CrossingRadiusNm) || NavigationDatabase.Instance.GetRunways(airport).Any(r => OverRunway(r, position));

    private static bool OverRunway(RunwayInfo runway, LatLon position)
    {
        var end1 = new LatLon(runway.Lat1, runway.Lon1);
        double along = GeoMath.AlongTrackDistanceNm(position, end1, runway.TrueHeading1);
        double across = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, end1, runway.TrueHeading1)) * FeetPerNm;
        return (along >= 0) && (along * FeetPerNm <= runway.PavementLengthFt) && (across <= runway.WidthFt / 2);
    }

    private static LatLon Arp(string airport)
    {
        (double Lat, double Lon) position = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetAirportPosition(airport));
        return new LatLon(position.Lat, position.Lon);
    }

    /// <summary>
    /// An IFR aircraft of the case's type (a C172 unless it names one) 400 ft above the field at the departure end of the case's
    /// runway, on runway heading at 80 KIAS, filed the case's route from its airport.
    /// </summary>
    private static AircraftState Airborne(string callsign, VcoaCase c)
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(c.Airport, c.Runway));
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = c.Type,
            Position = new LatLon(runway.EndLatitude, runway.EndLongitude),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.AirportElevationFt + 400,
            IndicatedAirspeed = 80,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = c.Airport,
                Destination = "KFAT",
                Route = c.Route,
            },
            Phases = new PhaseList(),
        };
        return ac;
    }

    /// <summary>
    /// The case's airborne aircraft (<see cref="Airborne"/>) with the runway's VCOA route (<see cref="OdpRouteResolver.BuildVcoaRoute"/>)
    /// installed as its departure procedure, added to <paramref name="engine"/>.
    /// </summary>
    private static (AircraftState Aircraft, DepartureProcedurePhase Phase) Install(SimulationEngine engine, VcoaCase c)
    {
        AircraftState ac = Airborne(c.Callsign, c);
        DepartureRouteResult route = Assert.IsType<DepartureRouteResult>(OdpRouteResolver.BuildVcoaRoute(ac, c.Runway, null, null));
        var phase = new DepartureProcedurePhase
        {
            Legs = Assert.IsType<List<ProcedureLeg>>(route.ProcedureLegs),
            PostRoute = route.Targets,
            CruiseAltitude = c.CruiseFt,
        };
        ac.Phases!.Add(phase);
        engine.World.AddAircraft(ac);
        return (ac, phase);
    }
}
