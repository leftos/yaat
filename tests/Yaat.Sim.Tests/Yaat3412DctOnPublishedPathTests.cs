using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;
using static Yaat.Sim.Tests.Yaat3212MultiFixDctTests;

namespace Yaat.Sim.Tests;

/// <summary>
/// A kept direct that skips fixes of the cleared approach stays on the published path when every skipped leg's course is
/// within 5 degrees of the direct track and every skipped fix within 1 nm of it (a YAAT convention): on it the aircraft
/// descends by the published altitudes (AIM 5-4-6.h.1); off it, with no altitude assigned, it holds the present altitude to
/// the fix (AIM 5-4-7.f). A multi-fix direct whose first fix is the current fix skips nothing before it and holds nothing
/// until a lead-in whose leg leaves the published path.
/// </summary>
public class Yaat3412DctOnPublishedPathTests
{
    /// <summary>KSJC L30L, on the chain past ZULUP: a direct to HIVAK skips JENES on the same course and holds nothing.</summary>
    [Fact]
    public void Dct_PastAStepDownOnTheCourse_HoldsNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeZulup();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "JENES"), 1500);
        Assert.Null(aircraft.Targets.AssignedAltitude);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "fixture: an altitude is held on the way to JENES");

        Send(engine, aircraft, "DCT HIVAK");

        AssertKept(aircraft, cleared);
        Assert.True(IsFlyingTo(aircraft, "HIVAK"), "not flying to HIVAK");
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the direct along the course held the present altitude");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    /// <summary>KSJC L30L, flying to ZULUP: a direct from the current fix to HIVAK holds nothing, there or after.</summary>
    [Fact]
    public void Dct_FromTheCurrentFix_AlongTheCourse_HoldsNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeZulup();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.True(IsFlyingTo(aircraft, "ZULUP"), "fixture: not flying to ZULUP on the chain");
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "fixture: an altitude is held on the way to ZULUP");

        Send(engine, aircraft, "DCT ZULUP HIVAK");

        AssertKept(aircraft, cleared);
        AssertLeadIn(aircraft, keepsHold: false, "ZULUP");
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the direct from the current fix held the present altitude");
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "HIVAK"), 1500);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an altitude was held on the way to HIVAK");
    }

    /// <summary>
    /// KSJC L30L, flying to BORED: a direct from it to ZULUP holds nothing at first, but the leg from BORED skips SWIGS and
    /// KLIDE off the published path, so the present altitude is held from BORED to ZULUP, which releases it (AIM 5-4-7.f).
    /// </summary>
    [Fact]
    public void Dct_FromTheCurrentFix_WithAnOffPathLegAhead_HoldsFromTheLeadIn()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeBored();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        LatLon bored = FixPosition("BORED");
        LatLon zulup = FixPosition("ZULUP");
        Assert.True(ApproachOnPath.CrossTrackNm(bored, zulup, FixPosition("SWIGS")) > 1.0, "fixture: SWIGS is on the BORED-ZULUP track");
        Assert.False(ApproachOnPath.OnPublishedPath(bored, [FixPosition("SWIGS"), FixPosition("KLIDE")], zulup), "fixture: on the path");

        Send(engine, aircraft, "DCT BORED ZULUP");

        AssertKept(aircraft, cleared);
        AssertLeadIn(aircraft, keepsHold: true, "BORED");
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the direct from the current fix held the present altitude");
        double before = aircraft.Altitude;
        for (int t = 0; (t < 1500) && !IsFlyingTo(aircraft, "ZULUP"); t++)
        {
            before = aircraft.Altitude;
            engine.TickOneSecond();
        }

        Assert.True(IsFlyingTo(aircraft, "ZULUP"), "never flew on to ZULUP");
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the off-path leg from BORED holds no altitude");
        double? held = aircraft.Targets.AssignedAltitude;
        Assert.True(
            (held == Math.Floor(before / 100) * 100) || (held == Math.Floor(aircraft.Altitude / 100) * 100),
            $"held {held}, not the altitude at BORED ({before:F0}-{aircraft.Altitude:F0})"
        );
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "JENES"), 1500);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at ZULUP");
    }

    /// <summary>
    /// KSJC L30L, flying to ZULUP: the lead-in ZULUP keeps the chain's published at-or-above there, so the aircraft does not
    /// descend below it on the way.
    /// </summary>
    [Fact]
    public void Dct_FromTheCurrentFix_TheLeadInKeepsTheChainFixRestriction()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeZulup();
        ApproachNavigationPhase chain = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        ApproachFix onChain = chain.Fixes[chain.CurrentFixIndex];
        Assert.NotNull(onChain.Altitude);

        Send(engine, aircraft, "DCT ZULUP HIVAK");

        AssertLeadIn(aircraft, keepsHold: false, "ZULUP");
        ApproachFix leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase).Fixes[0];
        double lowest = aircraft.Altitude;
        for (int t = 0; (t < 1500) && !IsFlyingTo(aircraft, "HIVAK"); t++)
        {
            engine.TickOneSecond();
            lowest = Math.Min(lowest, aircraft.Altitude);
        }

        Assert.True(IsFlyingTo(aircraft, "HIVAK"), "never passed ZULUP");
        Assert.True(lowest >= onChain.Altitude!.Altitude1Ft - 20, $"descended to {lowest:F0} ft before ZULUP, below its {onChain.Altitude}");
        Assert.Equal(onChain.Altitude, leadIn.Altitude);
        Assert.Equal(onChain.SpeedKts, leadIn.SpeedKts);
    }

    [Fact]
    public void OnPath_NoSkippedFix_IsOn() => Assert.True(ApproachOnPath.OnPublishedPath(new LatLon(0, 0), [], new LatLon(0, 1)));

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.1, false)]
    public void OnPath_SkippedFixOffTheTrack_IsOnUpToOneMile(double offNm, bool on)
    {
        LatLon from = new(0, 0);
        LatLon to = new(0, 0.5);
        LatLon skipped = new(offNm / GeoMath.EarthRadiusNm * 180.0 / Math.PI, 0.25);
        Assert.Equal(offNm, ApproachOnPath.CrossTrackNm(from, to, skipped), 9);

        Assert.Equal(on, ApproachOnPath.OnPublishedPath(from, [skipped], to));
    }

    [Theory]
    [InlineData(5.0, true)]
    [InlineData(5.1, false)]
    public void OnPath_SkippedLegOffTheTrack_IsOnUpToFiveDegrees(double offDeg, bool on)
    {
        LatLon from = new(0, 0);
        LatLon to = new(0, 1);
        LatLon first = new(0, 0.2);
        LatLon second = FromTheEquator(first, 90.0 + offDeg, -0.01);
        Assert.Equal(offDeg, ApproachOnPath.LegOffsetDeg(90.0, first, second), 9);

        Assert.Equal(on, ApproachOnPath.OnPublishedPath(from, [first, second], to));
    }

    [Fact]
    public void OnPath_LegAcrossNorth_MeasuresTheSmallerAngle()
    {
        LatLon from = new(0, 0);
        LatLon to = GeoMath.ProjectPointRaw(from, 358.0, 60.0);
        LatLon first = GeoMath.ProjectPointRaw(from, 358.0, 20.0);
        LatLon second = GeoMath.ProjectPointRaw(first, 2.0, 2.0);
        Assert.Equal(4.0, ApproachOnPath.LegOffsetDeg(GeoMath.BearingTo(from, to), first, second), 1);

        Assert.True(ApproachOnPath.OnPublishedPath(from, [first, second], to));
    }

    /// <summary>
    /// A C172 at 4,000 with no altitude assigned, five miles short of ZULUP on the KLIDE-ZULUP course and heading for it with
    /// ZULUP as its route, KSJC L30L expected, cleared CAPP: the chain flies ZULUP, JENES and HIVAK.
    /// </summary>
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

    /// <summary>
    /// A C172 at 5,000, five miles short of BORED on the SWIGS-BORED course extended and heading for it on the route BORED
    /// SWIGS KLIDE ZULUP, KSJC L30L expected, cleared JAPP and then left with no altitude assigned: the chain flies the BORED
    /// transition.
    /// </summary>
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

    /// <summary>The point at <paramref name="latDeg"/> on the great circle from a point on the equator at a bearing.</summary>
    private static LatLon FromTheEquator(LatLon start, double bearingDeg, double latDeg)
    {
        double lat = latDeg * Math.PI / 180.0;
        double dLon = Math.Asin(Math.Tan(lat) * Math.Tan(bearingDeg * Math.PI / 180.0));
        return new LatLon(latDeg, start.Lon + (dLon * 180.0 / Math.PI));
    }
}
