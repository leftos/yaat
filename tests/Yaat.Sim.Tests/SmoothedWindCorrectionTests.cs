using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>
/// <see cref="FlightPhysics.SmoothedWindCorrectionAngleDeg"/>: the correction angle for the wind averaged over the present
/// second and the six before it.
/// </summary>
public class SmoothedWindCorrectionTests
{
    private const double CourseDeg = 280.0;

    private static AircraftState MakeAircraft() =>
        new()
        {
            Callsign = "TST1",
            AircraftType = "A319",
            Position = new LatLon(37.62, -122.38),
            TrueHeading = new TrueHeading(CourseDeg),
            Altitude = 100,
            IndicatedAirspeed = 135,
        };

    private static WeatherProfile MakeWind(double? gustsKts, double? variabilityDeg) =>
        new()
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 190,
                    Speed = 16,
                    Gusts = gustsKts,
                    DirectionVariabilityDeg = variabilityDeg,
                },
            ],
        };

    [Fact]
    public void SteadyWind_GivesTheInstantAngle()
    {
        AircraftState aircraft = MakeAircraft();
        WeatherProfile weather = MakeWind(null, null);

        double instant = FlightPhysics.WindCorrectionAngleDeg(aircraft, weather, CourseDeg, 100);

        Assert.True(instant < -5, $"the wind should need a crab, got {instant:F2}");
        Assert.Equal(instant, FlightPhysics.SmoothedWindCorrectionAngleDeg(aircraft, weather, CourseDeg, 100), 6);
    }

    [Fact]
    public void GustingWind_GivesAnAngleBetweenTheInstantOnes()
    {
        AircraftState aircraft = MakeAircraft();
        WeatherProfile weather = MakeWind(27, 60);

        for (int t = 6; t <= 120; t++)
        {
            List<double> instants =
            [
                .. Enumerable.Range(0, 7).Select(back => FlightPhysics.WindCorrectionAngleDeg(aircraft, weather, CourseDeg, t - back)),
            ];
            double smoothed = FlightPhysics.SmoothedWindCorrectionAngleDeg(aircraft, weather, CourseDeg, t);

            Assert.True(instants.Max() - instants.Min() > 0.01, $"the wind did not change over the seven seconds to t={t}");
            Assert.InRange(smoothed, instants.Min(), instants.Max());
        }
    }

    [Fact]
    public void SimulationTimeTwo_AveragesThreeSamples()
    {
        AircraftState aircraft = MakeAircraft();
        WeatherProfile weather = MakeWind(27, 60);
        var at = new WindSamplePoint(aircraft.Position, aircraft.Declination);
        double phase = WindVariation.PhaseSecondsFor(aircraft.Callsign);
        List<(double NorthKts, double EastKts)> winds =
        [
            .. Enumerable.Range(0, 3).Select(t => WindInterpolator.GetWindComponents(weather, at, aircraft.Altitude, t, phase)),
        ];
        double north = winds.Average(w => w.NorthKts);
        double east = winds.Average(w => w.EastKts);
        double courseRad = CourseDeg * Math.PI / 180.0;
        double fromTheLeftKts = (east * Math.Cos(courseRad)) - (north * Math.Sin(courseRad));
        double tas = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        double expected = -Math.Asin(fromTheLeftKts / tas) * 180.0 / Math.PI;

        Assert.Equal(expected, FlightPhysics.SmoothedWindCorrectionAngleDeg(aircraft, weather, CourseDeg, 2), 6);
    }

    [Fact]
    public void NoWeather_GivesZero() => Assert.Equal(0, FlightPhysics.SmoothedWindCorrectionAngleDeg(MakeAircraft(), null, CourseDeg, 100));
}
