using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Tests;

/// <summary>
/// Pins the air↔ground frame model: on the ground IndicatedAirspeed carries wheel speed,
/// rotation happens at Vr INDICATED (headwind shortens the roll by the v² law, density
/// lengthens it), touchdown converts TAS − headwind into wheel speed, and taxi/crosswind
/// operation is wind-immune because the gear resists lateral wind.
/// </summary>
public class GroundWindFrameTests
{
    public GroundWindFrameTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private const double RunwayHeading = 280;

    private static WeatherProfile SteadyWind(double fromDeg, double speedKts) =>
        new()
        {
            WindLayers =
            [
                new WindLayer
                {
                    Altitude = 0,
                    Direction = fromDeg,
                    Speed = speedKts,
                },
            ],
        };

    private sealed record RollResult(double GroundSpeedAtRotation, double WheelSpeedAtRotation, double RollDistanceNm, double MaxTrackHeadingDiffDeg);

    private static RollResult RunGroundRoll(WeatherProfile? weather, double fieldElevationFt)
    {
        RunwayInfo runway = TestRunwayFactory.Make(designator: "28", airportId: "KSFO", heading: RunwayHeading, elevationFt: fieldElevationFt);
        var phase = new TakeoffPhase();
        var phaseList = new PhaseList { AssignedRunway = runway };
        var aircraft = new AircraftState
        {
            Callsign = "ROLL01",
            AircraftType = "B738",
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            TrueHeading = new TrueHeading(RunwayHeading),
            TrueTrack = new TrueHeading(RunwayHeading),
            Altitude = fieldElevationFt,
            IsOnGround = true,
            Phases = phaseList,
        };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 0.25,
            Runway = runway,
            FieldElevation = fieldElevationFt,
            Logger = NullLogger.Instance,
        };

        phase.OnStart(ctx);

        // Prime the wind cache the way the real tick loop does (physics runs every tick).
        FlightPhysics.Update(aircraft, 0.25, null, weather, simTimeSeconds: 0);

        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double gsAtRotation = 0;
        double maxTrackDiff = 0;
        double rollDistance = 0;
        double lastWheelSpeed = 0;
        for (int t = 1; t < 1200; t++)
        {
            double wheelBefore = aircraft.IndicatedAirspeed;
            phase.OnTick(ctx);
            if (!aircraft.IsOnGround)
            {
                lastWheelSpeed = wheelBefore;
                // At the flip IAS is exactly Vr; the airborne GroundSpeed getter gives the
                // rotation groundspeed from the cached wind (TAS − headwind component).
                Assert.Equal(AircraftPerformance.RotationSpeed("B738", AircraftCategory.Jet), aircraft.IndicatedAirspeed, 1);
                gsAtRotation = aircraft.GroundSpeed;
                rollDistance = GeoMath.DistanceNm(threshold, aircraft.Position);
                return new RollResult(gsAtRotation, lastWheelSpeed, rollDistance, maxTrackDiff);
            }

            FlightPhysics.Update(aircraft, 0.25, null, weather, simTimeSeconds: t * 0.25);
            double diff = Math.Abs(((aircraft.TrueTrack.Degrees - aircraft.TrueHeading.Degrees + 540) % 360) - 180);
            maxTrackDiff = Math.Max(maxTrackDiff, diff);
        }

        Assert.Fail("Aircraft never rotated");
        return new RollResult(0, 0, 0, 0);
    }

    [Fact]
    public void Headwind_RotatesAtLowerGroundspeed_ShorterRoll()
    {
        double vr = AircraftPerformance.RotationSpeed("B738", AircraftCategory.Jet);
        RollResult calm = RunGroundRoll(null, fieldElevationFt: 0);
        RollResult headwind = RunGroundRoll(SteadyWind(RunwayHeading, 20), fieldElevationFt: 0);

        // Sea level: IAS ≈ TAS, so rotation groundspeed drops by the full headwind and
        // the roll shortens by the v² law (≈ (1 − 20/Vr)²).
        Assert.Equal(vr - 20, headwind.GroundSpeedAtRotation, 2.0);
        double expectedRatio = Math.Pow((vr - 20) / vr, 2);
        Assert.Equal(expectedRatio, headwind.RollDistanceNm / calm.RollDistanceNm, 0.06);
    }

    [Fact]
    public void Tailwind_RotatesAtHigherGroundspeed_LongerRoll()
    {
        double vr = AircraftPerformance.RotationSpeed("B738", AircraftCategory.Jet);
        RollResult calm = RunGroundRoll(null, fieldElevationFt: 0);
        RollResult tailwind = RunGroundRoll(SteadyWind((RunwayHeading + 180) % 360, 10), fieldElevationFt: 0);

        Assert.Equal(vr + 10, tailwind.GroundSpeedAtRotation, 2.0);
        Assert.True(
            tailwind.RollDistanceNm > calm.RollDistanceNm * 1.08,
            $"Expected a 10 kt tailwind to lengthen the roll by ~14% (calm={calm.RollDistanceNm:F3} nm wheelRot={calm.WheelSpeedAtRotation:F1}, "
                + $"tailwind={tailwind.RollDistanceNm:F3} nm wheelRot={tailwind.WheelSpeedAtRotation:F1})"
        );
    }

    [Fact]
    public void Crosswind_NoEffectOnRollOrTrack()
    {
        RollResult calm = RunGroundRoll(null, fieldElevationFt: 0);
        RollResult crosswind = RunGroundRoll(SteadyWind((RunwayHeading + 90) % 360, 25), fieldElevationFt: 0);

        // cos 90° = 0: the roll length is unchanged (rotation groundspeed measured after
        // liftoff includes the crosswind drift vector, so the wheels-only invariants are
        // the roll distance and track = heading throughout).
        Assert.Equal(calm.RollDistanceNm, crosswind.RollDistanceNm, 0.02);
        Assert.True(crosswind.MaxTrackHeadingDiffDeg < 0.1, $"Ground track deviated {crosswind.MaxTrackHeadingDiffDeg:F2}° from heading");
    }

    [Fact]
    public void ZeroWeather_RollBehavesAsBefore()
    {
        double vr = AircraftPerformance.RotationSpeed("B738", AircraftCategory.Jet);
        RollResult calm = RunGroundRoll(null, fieldElevationFt: 0);

        // Sea level, no wind: rotation groundspeed equals Vr indicated — bit-compatible
        // with the pre-wind behavior for windless scenarios and recordings.
        Assert.Equal(vr, calm.GroundSpeedAtRotation, 1.0);
    }

    [Fact]
    public void HighElevationField_RollNeedsMoreGroundspeed()
    {
        double vr = AircraftPerformance.RotationSpeed("B738", AircraftCategory.Jet);
        RollResult highField = RunGroundRoll(null, fieldElevationFt: 5000);

        // Density correction: rotation at Vr indicated is a faster TAS (and GS) at altitude.
        double expectedGs = WindInterpolator.IasToTas(vr, 5000);
        Assert.True(expectedGs > vr + 5, "Sanity: TAS at 5000 ft should exceed IAS meaningfully");
        Assert.Equal(expectedGs, highField.GroundSpeedAtRotation, 3.0);
    }

    [Fact]
    public void Touchdown_ConvertsTasMinusHeadwindToWheelSpeed()
    {
        WeatherProfile weather = SteadyWind(RunwayHeading, 15);
        var aircraft = new AircraftState
        {
            Callsign = "LAND01",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(RunwayHeading),
            TrueTrack = new TrueHeading(RunwayHeading),
            Altitude = 50,
            IndicatedAirspeed = 135,
            IsOnGround = false,
        };

        // Cache the wind the way the tick loop does, then flip frames.
        FlightPhysics.Update(aircraft, 0.25, null, weather, simTimeSeconds: 0);
        aircraft.Altitude = 0;
        GroundFrame.EnterGround(aircraft, 135);

        Assert.True(aircraft.IsOnGround);
        Assert.Equal(WindInterpolator.IasToTas(135, 0) - 15, aircraft.IndicatedAirspeed, 1.5);
    }

    [Fact]
    public void Taxi_HeadwindDoesNotSlowTheAircraft()
    {
        // Wheel-driven motion: a 20 kt headwind must not affect a 15 kt taxi.
        WeatherProfile weather = SteadyWind(90, 20);
        var aircraft = new AircraftState
        {
            Callsign = "TAXI01",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(90),
            TrueTrack = new TrueHeading(90),
            Altitude = 0,
            IndicatedAirspeed = 15,
            IsOnGround = true,
        };

        LatLon start = aircraft.Position;
        for (int t = 0; t < 60; t++)
        {
            FlightPhysics.Update(aircraft, 1.0, null, weather, simTimeSeconds: t);
        }

        Assert.Equal(15, aircraft.IndicatedAirspeed, 0.5);
        Assert.Equal(15, aircraft.GroundSpeed, 0.5);
        Assert.Equal(15.0 / 60.0, GeoMath.DistanceNm(start, aircraft.Position), 0.02);
    }

    // --- An airport's own wind ---

    private static WeatherProfile LiveWeather(bool grid, bool marked) =>
        SurfaceWindFieldTests.LiveWeather(
            [SurfaceWindFieldTests.Ksfo, SurfaceWindFieldTests.Koak, SurfaceWindFieldTests.Ksql],
            grid ? GriddedWindSamplingTests.Field : null,
            marked
        );

    private static AircraftState StandingAt(string airport)
    {
        double fieldFt = NavigationDatabase.Instance.GetAirportElevation(airport)!.Value;
        return new AircraftState
        {
            Callsign = "STAND01",
            AircraftType = "B738",
            Position = SurfaceWindFieldTests.Airport(airport),
            TrueHeading = new TrueHeading(RunwayHeading),
            TrueTrack = new TrueHeading(RunwayHeading),
            Altitude = fieldFt,
            IsOnGround = true,
        };
    }

    private static AircraftState ShadowAt(string airport)
    {
        LatLon position = SurfaceWindFieldTests.Airport(airport);
        double fieldFt = NavigationDatabase.Instance.GetAirportElevation(airport)!.Value;
        var sample = new LiveTrafficSample(0, position.Lat, position.Lon, fieldFt, 0, RunwayHeading, 0, LiveTrafficSource.Asdex, 4521);
        return LiveTrafficKinematics.CreateShadow("STAND01", "B738", sample, new AircraftFlightPlan());
    }

    /// <summary>The averaged layer's speed in live weather, which times every gust over it.</summary>
    private const double AveragedLayerKts = 16;

    private static (double N, double E) ReportedComponents(double fromDeg, double speedKts, double gustKts, double second)
    {
        (double gust, double spread) = WindVariation.ResolveAmplitudes(speedKts, gustKts, null, false);
        WindAtAltitude wind = WindVariation.Compute(
            new WindPerturbationInputs(fromDeg, speedKts, gust, spread, false, 0) { EddySpeedKts = AveragedLayerKts },
            second,
            WindVariation.PhaseSecondsFor("STAND01")
        );
        double fromRad = wind.DirectionDeg * Math.PI / 180.0;
        return (-wind.SpeedKts * Math.Cos(fromRad), -wind.SpeedKts * Math.Sin(fromRad));
    }

    [Theory]
    [InlineData("KSFO", true, 180, 18, 29)]
    [InlineData("KSFO", false, 180, 18, 29)]
    [InlineData("KOAK", true, 140, 17, 25)]
    [InlineData("KOAK", false, 140, 17, 25)]
    public void StationWinds_StandingAtAnAirport_FeelsItsOwnReport(string airport, bool grid, double fromDeg, double speedKts, double gustKts)
    {
        WeatherProfile weather = LiveWeather(grid, marked: true);
        AircraftState aircraft = StandingAt(airport);
        AircraftState shadow = ShadowAt(airport);
        Assert.True(shadow.IsOnGround);

        for (int second = 0; second < 60; second += 10)
        {
            FlightPhysics.Update(aircraft, 1.0, null, weather, simTimeSeconds: second);
            LiveTrafficKinematics.Advance(shadow, 0, weather, second, MagneticDeclination.EvaluationDateUtc);

            (double north, double east) = ReportedComponents(fromDeg, speedKts, gustKts, second);
            Assert.Equal(north, aircraft.WindComponents.N, 9);
            Assert.Equal(east, aircraft.WindComponents.E, 9);
            Assert.Equal(north, shadow.WindComponents.N, 9);
            Assert.Equal(east, shadow.WindComponents.E, 9);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutTheStationMark_StandingAtAnAirport_FeelsTheLayersWithoutAPosition(bool grid)
    {
        WeatherProfile weather = LiveWeather(grid, marked: false);
        AircraftState aircraft = StandingAt("KSFO");
        AircraftState shadow = ShadowAt("KSFO");
        double phaseSeconds = WindVariation.PhaseSecondsFor("STAND01");

        for (int second = 0; second < 60; second += 10)
        {
            FlightPhysics.Update(aircraft, 1.0, null, weather, simTimeSeconds: second);
            LiveTrafficKinematics.Advance(shadow, 0, weather, second, MagneticDeclination.EvaluationDateUtc);

            Assert.Equal(WindInterpolator.GetWindComponents(weather, aircraft.Altitude, second, phaseSeconds), aircraft.WindComponents);
            Assert.Equal(WindInterpolator.GetWindComponents(weather, shadow.Altitude, second, phaseSeconds), shadow.WindComponents);
        }
    }

    /// <summary>Marked weather whose stations give no usable wind is the same weather without the mark.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StationWinds_WithNoUsableStation_StandAsWithoutTheMark(bool grid)
    {
        GriddedWindField? field = grid ? GriddedWindSamplingTests.Field : null;
        List<string> unusable = ["KSFO 161456Z 10SM FEW010 18/11 A3000", "KZZZ 161456Z 36040KT 10SM CLR 18/11 A3000"];
        WeatherProfile marked = SurfaceWindFieldTests.LiveWeather(unusable, field, marked: true);
        WeatherProfile unmarked = SurfaceWindFieldTests.LiveWeather(unusable, field, marked: false);

        foreach (string airport in new[] { "KSFO", "KRNO" })
        {
            var at = new WindSamplePoint(SurfaceWindFieldTests.Airport(airport), 13);
            foreach (double altitudeFt in new[] { 0.0, 13, 800, 1_500, 4_415, 10_000 })
            {
                Assert.Equal(
                    WindInterpolator.GetGroundWindComponents(unmarked, at, altitudeFt, 40, 11),
                    WindInterpolator.GetGroundWindComponents(marked, at, altitudeFt, 40, 11)
                );
                WindAtAltitude expected = WindInterpolator.GetWindAt(unmarked, at, altitudeFt, 40, 11);
                Assert.Equal(expected, WindInterpolator.GetWindAt(marked, at, altitudeFt, 40, 11));
                Assert.Equal(
                    WindInterpolator.GetGriddedMeanWindTrueAt(unmarked, at, altitudeFt),
                    WindInterpolator.GetGriddedMeanWindTrueAt(marked, at, altitudeFt)
                );
            }
        }
    }

    /// <summary>Reno, 4,415 ft, lies beyond 50 NM of every station: the averaged layer, not the wind aloft at its elevation.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StationWinds_StandingBeyondEveryStationsReach_FeelsTheAveragedLayer(bool grid)
    {
        WeatherProfile weather = LiveWeather(grid, marked: true);
        AircraftState aircraft = StandingAt("KRNO");

        for (int second = 0; second < 60; second += 10)
        {
            FlightPhysics.Update(aircraft, 1.0, null, weather, simTimeSeconds: second);

            (double north, double east) = ReportedComponents(132, 16, 28, second);
            Assert.Equal(north, aircraft.WindComponents.N, 9);
            Assert.Equal(east, aircraft.WindComponents.E, 9);
        }
    }
}
