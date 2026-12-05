using Xunit;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;
using static Yaat.Sim.Tests.Yaat3212MultiFixDctTests;

namespace Yaat.Sim.Tests;

/// <summary>
/// A kept direct to the final approach fix with no altitude assigned: on the published path it holds nothing, and off it the
/// present altitude is held to the FAF (AIM 5-4-7.f) and the final is then flown as today, with no too-high go-around gate.
/// </summary>
public class Yaat3213DctToTheFafAltitudeTests
{
    /// <summary>How far under the held altitude the aircraft may settle and still count as holding it.</summary>
    private const double HeldToleranceFt = 100.0;

    /// <summary>Ticks a leg to a fix may take before the test calls it hung: at 100 kt, 1,500 s is over 40 nm.</summary>
    private const int HangGuardSeconds = 1500;

    /// <summary>Past ZULUP on KSJC L30L with no altitude assigned, a direct to the FAF skips only a step-down on the same course.</summary>
    [Fact]
    public void DctToTheFaf_OnThePublishedPath_HoldsNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeZulup();
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "JENES"), HangGuardSeconds);
        Assert.Null(aircraft.Targets.AssignedAltitude);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "fixture: an altitude is held on the way to JENES");

        Send(engine, aircraft, "DCT HIVAK");

        Assert.True(IsFlyingTo(aircraft, "HIVAK"), "the direct is not flying to HIVAK");
        int t = 0;
        for (; IsFlyingTo(aircraft, "HIVAK"); t++)
        {
            Assert.True(t < HangGuardSeconds, "the chain never sequenced HIVAK");
            Assert.False(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: an altitude was held on the way to HIVAK");
            Assert.Null(aircraft.Targets.AssignedAltitude);
            engine.TickOneSecond();
        }

        Assert.True(IsFlyingTo(aircraft, "FORUL"), "the chain did not fly on to HIVAK's step-down, so HIVAK was never reached");
    }

    /// <summary>
    /// From off the published path with no altitude assigned, the direct to the FAF holds the present 5,000 to HIVAK, which
    /// releases it.
    /// </summary>
    [Fact]
    public void DctToTheFaf_OffThePublishedPath_HoldsThePresentAltitudeToTheFaf()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeBored();

        Send(engine, aircraft, "DCT HIVAK");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct off the published path did not hold the present altitude");
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.True(IsFlyingTo(aircraft, "HIVAK"), "the direct is not flying to HIVAK");
        int t = 0;
        for (; IsFlyingTo(aircraft, "HIVAK"); t++)
        {
            Assert.True(t < HangGuardSeconds, "the chain never sequenced HIVAK");
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: the held 5,000 was released before HIVAK");
            Assert.True(Math.Abs(aircraft.Altitude - 5000) <= HeldToleranceFt, $"t={t}: at {aircraft.Altitude:F0} ft, not the held 5,000");
            engine.TickOneSecond();
        }

        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at HIVAK");
        Assert.True(IsFlyingTo(aircraft, "FORUL"), "the chain did not fly on to HIVAK's step-down, so HIVAK was never reached");
    }

    /// <summary>KSJC L30L, on the chain past ZULUP: the fixture of <c>Dct_PastAStepDownOnTheCourse_HoldsNothing</c>.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedBeforeZulup()
    {
        LatLon zulup = FixPosition("ZULUP");
        LatLon position = GeoMath.ProjectPoint(zulup, new TrueHeading(GeoMath.BearingTo(zulup, FixPosition("KLIDE"))), 5.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, zulup)),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KSJC",
                Route = "ZULUP",
            },
        };
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "ZULUP", Position = zulup });
        aircraft.Approach.Expected = "L30L";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine("SJC");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP L30L");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>The fixture of <c>Dct_FromTheCurrentFix_WithAnOffPathLegAhead_HoldsFromTheLeadIn</c>, flying to BORED.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedBeforeBored()
    {
        LatLon bored = FixPosition("BORED");
        LatLon position = GeoMath.ProjectPoint(bored, new TrueHeading(GeoMath.BearingTo(FixPosition("SWIGS"), bored)), 5.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, bored)),
            Altitude = 5000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KSJC",
                Route = "BORED SWIGS KLIDE ZULUP",
            },
        };
        aircraft.Targets.AssignedAltitude = 5000;
        aircraft.Targets.TargetAltitude = 5000;
        foreach (string fix in (string[])["BORED", "SWIGS", "KLIDE", "ZULUP"])
        {
            aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = fix, Position = FixPosition(fix) });
        }

        aircraft.Approach.Expected = "L30L";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine("SJC");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "JAPP L30L");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.True(IsFlyingTo(aircraft, "BORED"), "fixture: not flying to BORED on the chain");
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "fixture: an altitude is held on the way to BORED");
        aircraft.Targets.AssignedAltitude = null;
        return (engine, aircraft);
    }
}
