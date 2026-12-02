using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3094: a bare CAPP after EAPP VIS29R is a visual approach clearance, so it flies exactly as CVA 29R does, and
/// neither descends below 2000 ft while the field is not in sight.
/// </summary>
public sealed class Yaat3094BareCappVisualParityTests
{
    public Yaat3094BareCappVisualParityTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BareCappAfterEappVis_FliesExactlyAsCvaRunway(bool fieldInSight)
    {
        double[] capp = Fly(fieldInSight, "EAPP VIS29R", "CAPP");
        double[] cva = Fly(fieldInSight, "EAPP VIS29R", "CVA 29R");
        Assert.Equal(cva, capp);
        Assert.Equal(fieldInSight, capp[^1] < 2000);
    }

    private static double[] Fly(bool fieldInSight, params string[] commands)
    {
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "3094",
                ScenarioName = "3094",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
            },
        };
        RunwayInfo rwy = NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");
        (double Lat, double Lon) pos = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading.ToReciprocal(), 10);
        AircraftState ac = new()
        {
            Callsign = "N3094",
            AircraftType = "B738",
            TrueHeading = rwy.TrueHeading,
            Altitude = 4000,
            IndicatedAirspeed = 210,
            Position = new LatLon(pos.Lat, pos.Lon),
            FlightPlan = new AircraftFlightPlan { Destination = "FAT", FlightRules = "IFR" },
        };
        ac.Approach.HasReportedFieldInSight = fieldInSight;
        engine.World.AddAircraft(ac);
        foreach (string c in commands)
        {
            engine.SendCommand(ac.Callsign, c);
        }

        return
        [
            .. Enumerable
                .Range(0, 120)
                .Select(_ =>
                {
                    engine.TickOneSecond();
                    return Math.Round(ac.Altitude);
                }),
        ];
    }
}
