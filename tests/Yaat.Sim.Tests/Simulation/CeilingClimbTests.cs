using Xunit;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A type whose profile climb rate decays to its service ceiling (climbRateFinal 0: pistons, turboprops, the H60) climbs no
/// higher than the ceiling and levels there without losing the clearance it could not reach; a commanded or planned climb
/// rate flies no faster than the type can climb at its present altitude (×1.15). Jets keep their commanded rate.
/// </summary>
public sealed class CeilingClimbTests
{
    public CeilingClimbTests() => TestVnasData.EnsureInitialized();

    private static AircraftState Aircraft(string type, double altitude, double ias)
    {
        return new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = type,
            Position = new LatLon(37.0, -122.0),
            TrueHeading = new TrueHeading(360),
            TrueTrack = new TrueHeading(360),
            Altitude = altitude,
            IndicatedAirspeed = ias,
        };
    }

    [Fact]
    public void C172_ClearedAboveCeiling_LevelsAtCeilingAndKeepsTheClearance()
    {
        // C172 ceiling 13,000 ft: from 12,500 the decayed rate (~124 fpm falling to 100) reaches it in about 4.5 minutes
        AircraftState ac = Aircraft("C172", 12500, 110);
        ac.Targets.TargetAltitude = 15000;
        ac.Targets.DesiredVerticalRate = 500;
        ac.Procedure.IsExpediting = true;

        for (int tick = 0; (tick < 900) && (ac.Altitude < 13000); tick++)
        {
            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Equal(13000, ac.Altitude);
        for (int tick = 0; tick < 60; tick++)
        {
            FlightPhysics.Update(ac, 1.0);
            Assert.Equal(13000, ac.Altitude);
            Assert.Equal(0, ac.VerticalSpeed);
        }

        Assert.Equal(15000, ac.Targets.TargetAltitude);
        Assert.Equal(500, ac.Targets.DesiredVerticalRate);
        Assert.True(ac.Procedure.IsExpediting);
    }

    [Fact]
    public void C172_AboveCeilingClearedHigher_HoldsAltitudeAndNeverDescends()
    {
        // C172 ceiling 13,000 ft: at 13,500 it cannot climb, and a clearance to 15,000 must not send it down to the ceiling
        AircraftState ac = Aircraft("C172", 13500, 110);
        ac.Targets.TargetAltitude = 15000;

        for (int tick = 0; tick < 60; tick++)
        {
            FlightPhysics.Update(ac, 1.0);
            Assert.Equal(13500, ac.Altitude);
            Assert.Equal(0, ac.VerticalSpeed);
        }

        Assert.Equal(15000, ac.Targets.TargetAltitude);
    }

    [Fact]
    public void C172_CommandedRate_CappedAtDecayedRateWithHeadroom()
    {
        // C172 at 10,000 ft climbs at 244 fpm; a commanded 1,500 fpm flies 244 × 1.15 ≈ 281
        AircraftState ac = Aircraft("C172", 10000, 110);
        ac.Targets.TargetAltitude = 12000;
        ac.Targets.DesiredVerticalRate = 1500;

        FlightPhysics.Update(ac, 1.0);

        Assert.Equal(281, ac.VerticalSpeed, 2.0);
    }

    [Fact]
    public void B738_CommandedRate_FlownUncapped()
    {
        AircraftState ac = Aircraft("B738", 10000, 250);
        ac.Targets.TargetAltitude = 15000;
        ac.Targets.DesiredVerticalRate = 4000;

        FlightPhysics.Update(ac, 1.0);

        Assert.Equal(4000, ac.VerticalSpeed, 1.0);
    }
}
