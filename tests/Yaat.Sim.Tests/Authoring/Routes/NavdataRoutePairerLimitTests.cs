using Xunit;
using Yaat.Sim.Authoring.Routes;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Authoring.Routes;

/// <summary>
/// <see cref="NavdataRoutePairer.LegLimitNm"/>: the longest off-airway direct leg a non-RNAV aircraft may fly, from the
/// AIM 5-1-6c.3 bands and the two ends' navaid classes, over the committed navdata's real navaids and waypoints.
/// </summary>
public class NavdataRoutePairerLimitTests
{
    public NavdataRoutePairerLimitTests() => TestVnasData.EnsureInitialized();

    private static NavigationDatabase Db => NavigationDatabase.Instance;

    [Fact]
    public void LowToLow_IsTheLowStructureBand()
    {
        // PXN (Panoche) and DAG (Daggett) are low-class VORTACs 230 NM apart: AIM 5-1-6c.3(c) allows "not more than 80 NM
        // apart" below 18,000 feet MSL.
        Assert.Equal(NavaidServiceVolume.Low, Db.GetNavaidServiceVolume("PXN"));
        Assert.Equal(NavaidServiceVolume.Low, Db.GetNavaidServiceVolume("DAG"));

        NavdataRoutePairer.DirectLeg leg = Leg("PXN", "DAG");

        Assert.InRange(leg.Nm, 220.0, 240.0);
        Assert.Equal(NavdataRoutePairer.LowLegLimitNm, NavdataRoutePairer.LegLimitNm(Db, leg));
    }

    [Fact]
    public void LowToHigh_TakesTheLowEndsLimit()
    {
        Assert.Equal(NavaidServiceVolume.Low, Db.GetNavaidServiceVolume("PXN"));
        Assert.Equal(NavaidServiceVolume.High, Db.GetNavaidServiceVolume("LHS"));

        NavdataRoutePairer.DirectLeg leg = Leg("PXN", "LHS");

        Assert.InRange(leg.Nm, 150.0, 175.0);
        Assert.Equal(NavdataRoutePairer.LowLegLimitNm, NavdataRoutePairer.LegLimitNm(Db, leg));
    }

    [Fact]
    public void HighToHigh_IsTheHighStructureBand()
    {
        // LHS (Lake Hughes) and BTY (Beatty) are high-class VORTACs: AIM 5-1-6c.3(b) allows "not more than 260 NM apart"
        // from 18,000 feet MSL to FL 450.
        Assert.Equal(NavaidServiceVolume.High, Db.GetNavaidServiceVolume("LHS"));
        Assert.Equal(NavaidServiceVolume.High, Db.GetNavaidServiceVolume("BTY"));

        NavdataRoutePairer.DirectLeg leg = Leg("LHS", "BTY");

        Assert.InRange(leg.Nm, 145.0, 165.0);
        Assert.Equal(NavdataRoutePairer.HighLegLimitNm, NavdataRoutePairer.LegLimitNm(Db, leg));
    }

    [Fact]
    public void TerminalEnd_KeepsTheLegAtFiftyNm()
    {
        // CCR (Concord) is a terminal-class VOR: 25 NM of service volume at each end (AIM 1-1-8 TBL 1-1-1).
        Assert.Equal(NavaidServiceVolume.Terminal, Db.GetNavaidServiceVolume("CCR"));
        Assert.Equal(NavaidServiceVolume.High, Db.GetNavaidServiceVolume("LHS"));

        Assert.Equal(NavdataRoutePairer.ShortLegLimitNm, NavdataRoutePairer.LegLimitNm(Db, Leg("CCR", "LHS")));
    }

    [Fact]
    public void WaypointToHighNavaid_TakesTheNavaidsLimit()
    {
        // DERBB is a named intersection (ARINC 424 type C), so only BTY's high-altitude class limits the leg.
        Assert.Null(Db.GetNavaidServiceVolume("DERBB"));
        Assert.False(Db.IsRnavOnlyWaypoint("DERBB"));

        Assert.Equal(NavdataRoutePairer.HighLegLimitNm, NavdataRoutePairer.LegLimitNm(Db, Leg("DERBB", "BTY")));
    }

    [Fact]
    public void WaypointToWaypoint_IsALowStructureLeg()
    {
        // Neither end is a navaid, so the leg is capped by the low-structure band.
        NavdataRoutePairer.DirectLeg leg = Leg("DERBB", "ALTAM");

        Assert.InRange(leg.Nm, 170.0, 200.0);
        Assert.Equal(NavdataRoutePairer.LowLegLimitNm, NavdataRoutePairer.LegLimitNm(Db, leg));
    }

    [Fact]
    public void DepartureAirportLeg_IsThePlausibilityCap()
    {
        // The airport leg of a radar-vector SID is flown on vectors, so no navaid spacing applies to it.
        Assert.Equal(
            NavdataRoutePairer.HighLegLimitNm,
            NavdataRoutePairer.LegLimitNm(Db, new NavdataRoutePairer.DirectLeg("KOAK", "OAK", 12.0, StartsAtAirport: true))
        );
    }

    private static (double Lat, double Lon) Position(string ident) =>
        Db.GetFixPosition(ident) ?? throw new InvalidOperationException($"{ident} is not in the navdata");

    private static NavdataRoutePairer.DirectLeg Leg(string from, string to)
    {
        (double Lat, double Lon) start = Position(from);
        (double Lat, double Lon) end = Position(to);
        return new NavdataRoutePairer.DirectLeg(from, to, GeoMath.DistanceNm(start.Lat, start.Lon, end.Lat, end.Lon), StartsAtAirport: false);
    }
}
