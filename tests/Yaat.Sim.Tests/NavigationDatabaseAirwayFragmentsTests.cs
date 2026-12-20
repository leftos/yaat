using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests;

/// <summary>
/// The airway store over the real navigation data, where NavData holds several records for one airway id: every record is
/// kept as its own fragment, and a lookup walks the fragment holding the fixes it names, never a splice of two.
/// </summary>
public class NavigationDatabaseAirwayFragmentsTests
{
    public NavigationDatabaseAirwayFragmentsTests() => TestVnasData.EnsureInitialized();

    private static NavigationDatabase Db => NavigationDatabase.Instance;

    private static LatLon Position(string fix)
    {
        (double lat, double lon) = Db.GetFixPosition(fix) ?? throw new InvalidOperationException($"No {fix} in navdata.");
        return new LatLon(lat, lon);
    }

    /// <summary>JINGO and GONGS sit on V23's second NavData record, which the store used to drop.</summary>
    [Fact]
    public void ExpandAirwaySegment_V23OnItsSecondFragment_WalksThatFragment() =>
        Assert.Equal(["JINGO", "GONGS"], Db.ExpandAirwaySegment("V23", "JINGO", "GONGS"));

    /// <summary>ELW and PEDAL sit on the third NavData record of both V20 and V35.</summary>
    [Theory]
    [InlineData("V20")]
    [InlineData("V35")]
    public void ExpandAirwaySegment_ElwPedalOnALaterFragment_WalksThatFragment(string airway) =>
        Assert.Equal(["ELW", "PEDAL"], Db.ExpandAirwaySegment(airway, "ELW", "PEDAL"));

    /// <summary>The first fragment keeps working.</summary>
    [Fact]
    public void ExpandAirwaySegment_V23OnItsFirstFragment_WalksThatFragment() =>
        Assert.Equal(["EHF", "DELNO"], Db.ExpandAirwaySegment("V23", "EHF", "DELNO"));

    /// <summary>FRAME ends V23's first fragment and EBTUW starts its second: fragments are never spliced.</summary>
    [Fact]
    public void ExpandAirwaySegment_FixesOnDifferentFragments_IsEmpty()
    {
        IReadOnlyList<string>? frame = Db.GetAirwayFragmentWith("V23", "FRAME");
        IReadOnlyList<string>? ebtuw = Db.GetAirwayFragmentWith("V23", "EBTUW");
        Assert.NotNull(frame);
        Assert.NotNull(ebtuw);
        Assert.NotSame(frame, ebtuw);

        Assert.Empty(Db.ExpandAirwaySegment("V23", "FRAME", "EBTUW"));
    }

    /// <summary>A fix on a later fragment lists its airway.</summary>
    [Fact]
    public void AirwaysNear_AFixOnALaterFragment_ListsItsAirway()
    {
        IReadOnlyList<NearbyAirway> airways = Db.AirwaysNear([], Position("JINGO"), 1.0);

        Assert.Contains(airways, airway => airway.Id == "V23");
    }

    /// <summary>
    /// Between JINGO and GONGS heading for JINGO, both V23 fragments have a fix ahead; a JAWY V23 proceeds to JINGO, the nearer
    /// fragment's fix ahead.
    /// </summary>
    [Fact]
    public void AheadFix_SouthboundBetweenJingoAndGongs_TakesTheNearerFragmentsFixAhead()
    {
        LatLon jingo = Position("JINGO");
        LatLon gongs = Position("GONGS");
        var midpoint = new LatLon((jingo.Lat + gongs.Lat) / 2, (jingo.Lon + gongs.Lon) / 2);
        var heading = new TrueHeading(GeoMath.BearingTo(gongs, jingo));

        Assert.True(AirwayBracketing.Find(Db, midpoint, heading, Db.GetAirwayFragments("V23")[0]).AheadIdx >= 0);

        Assert.Equal("JINGO", AirwayBracketing.AheadFix(Db, "V23", midpoint, heading));
    }
}
