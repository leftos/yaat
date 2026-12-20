using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The fixtures of the missing-readback rows (YAAT-3530): an arrival on the real SERFR4 STAR into KSFO, a departure on the
/// real PORTE3 SID, the real SJC VOR radials and an aircraft on the real V334 airway between its first two fixes.
/// </summary>
public partial class ReadbackAgreementTests
{
    /// <summary>An IFR B738 at <paramref name="altitude"/> on the SERFR4 arrival into KSFO, SERFR and EPICK on its route.</summary>
    private static AgreementFixture OnSerfr4(double altitude)
    {
        AircraftState aircraft = NewAircraft(altitude, "IFR", "");
        aircraft.FlightPlan.Destination = "KSFO";
        aircraft.Procedure.ActiveStarId = "SERFR4";
        foreach (string name in new[] { "SERFR", "EPICK" })
        {
            ResolvedFix fix = RealFix(name);
            aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = name, Position = new LatLon(fix.Lat, fix.Lon) });
        }

        return Fixture(aircraft);
    }

    private static CompoundCommand DescendViaSpeedAtEpick()
    {
        ResolvedFix epick = RealFix("EPICK");
        return One(new DescendViaCommand(null, 250, "EPICK", epick.Lat, epick.Lon));
    }

    private static CompoundCommand DescendViaExceptSpeed(int? knots, double? mach, string? fixName)
    {
        ResolvedFix? fix = fixName is null ? null : RealFix(fixName);
        return One(new DescendViaExceptSpeedCommand(knots, mach, fixName, fix?.Lat, fix?.Lon));
    }

    /// <summary>An IFR B738 at 10,000 with the PORTE3 SID active.</summary>
    private static AgreementFixture OnPorte3()
    {
        AircraftState aircraft = NewAircraft(10000, "IFR", "");
        aircraft.Procedure.ActiveSidId = "PORTE3";
        return Fixture(aircraft);
    }

    private static CompoundCommand JoinSjcRadial(int radial, bool outbound)
    {
        ResolvedFix sjc = RealFix("SJC");
        return outbound
            ? One(new JoinRadialOutboundCommand("SJC", sjc.Lat, sjc.Lon, radial))
            : One(new JoinRadialInboundCommand("SJC", sjc.Lat, sjc.Lon, radial));
    }

    /// <summary>An IFR B738 at 9,000 midway between V334's first two fixes, heading from the first to the second.</summary>
    private static AgreementFixture OnV334()
    {
        IReadOnlyList<string> fixes =
            (NavigationDatabase.Instance.GetAirwayFragments("V334") is [var first, ..] ? first : null)
            ?? throw new InvalidOperationException("V334 not found");
        ResolvedFix from = RealFix(fixes[0]);
        ResolvedFix to = RealFix(fixes[1]);
        AircraftState aircraft = NewAircraft(9000, "IFR", "");
        aircraft.Position = new LatLon((from.Lat + to.Lat) / 2, (from.Lon + to.Lon) / 2);
        var heading = new TrueHeading(GeoMath.BearingTo(from.Lat, from.Lon, to.Lat, to.Lon));
        aircraft.TrueHeading = heading;
        aircraft.TrueTrack = heading;
        return Fixture(aircraft);
    }

    /// <summary>The transmission <paramref name="text"/> as the parser reads it, its fixes resolved on the real navdata.</summary>
    private static CompoundCommand Parsed(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return parsed.Value!;
    }

    /// <summary>The IFR B738 stationary at the KOAK 28R threshold with no phase list, filed out of KOAK.</summary>
    private static AgreementFixture OnGroundAtKoak28R() => Fixture(OnGroundAt(Koak28R()));
}
