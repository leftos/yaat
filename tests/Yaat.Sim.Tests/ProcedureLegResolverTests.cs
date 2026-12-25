using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

/// <summary>
/// <see cref="ProcedureLegResolver.ExtractActiveDepartureLegs"/> selects the leading run of coded
/// legs (heading/intercept + course-to-fix) a departure procedure phase flies, stopping at the
/// first plain fix so interior fix-to-fix legs keep FlightPhysics' turn anticipation.
/// </summary>
[Collection("NavDbMutator")]
public class ProcedureLegResolverTests
{
    public ProcedureLegResolverTests()
    {
        // Resolving CD/VD/FD/CR/VR legs needs the recommended navaid's position from the nav DB.
        TestVnasData.EnsureInitialized();
    }

    private static CifpLeg DistanceLeg(CifpPathTerminator pt, string navaidOrFix, double course, double distanceNm, CifpAltitudeRestriction? alt) =>
        new(
            FixIdentifier: pt == CifpPathTerminator.FC ? navaidOrFix : "",
            PathTerminator: pt,
            TurnDirection: null,
            Altitude: alt,
            Speed: null,
            FixRole: CifpFixRole.None,
            Sequence: 10,
            OutboundCourse: course,
            LegDistanceNm: distanceNm,
            VerticalAngle: null,
            RecommendedNavaidId: pt == CifpPathTerminator.FC ? null : navaidOrFix
        );

    [Fact]
    public void Coast9Vd_ResolvesToHeadingToDistance_WithNavaidDistanceAndWindow()
    {
        if (NavigationDatabase.Instance.GetFixPosition("OAK") is not { } oak)
        {
            return; // OAK navaid not in test data — skip.
        }

        // KOAK COAST9 RWY 30 leg 10: heading 296° to OAK 4.0 DME, between 1400 and 2000.
        var window = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.Between, 2000, 1400);
        List<ProcedureLeg> legs = ProcedureLegResolver.Resolve([DistanceLeg(CifpPathTerminator.VD, "OAK", 296.0, 4.0, window)], holdAirport: null);

        Assert.Single(legs);
        ProcedureLeg leg = legs[0];
        Assert.Equal(ProcedureLegType.HeadingToDistance, leg.Type);
        Assert.Equal(296.0, leg.CourseMagnetic);
        Assert.Equal(4.0, leg.TerminationDistanceNm);
        Assert.NotNull(leg.TerminationReferencePosition);
        Assert.Equal(oak.Lat, leg.TerminationReferencePosition!.Value.Lat, precision: 4);
        Assert.Equal(oak.Lon, leg.TerminationReferencePosition.Value.Lon, precision: 4);
        Assert.Equal(CifpAltitudeRestrictionType.Between, leg.AltitudeRestriction!.Type);
        Assert.Equal(2000, leg.AltitudeRestriction.Altitude1Ft);

        // The distance leg is a coded leg, so it stays the leading leg the phase flies.
        List<ProcedureLeg>? active = ProcedureLegResolver.ExtractActiveDepartureLegs(legs);
        Assert.NotNull(active);
        Assert.Equal(ProcedureLegType.HeadingToDistance, active![0].Type);
    }

    [Fact]
    public void CdLeg_ResolvesToCourseToDistance()
    {
        if (NavigationDatabase.Instance.GetFixPosition("OAK") is null)
        {
            return;
        }
        List<ProcedureLeg> legs = ProcedureLegResolver.Resolve([DistanceLeg(CifpPathTerminator.CD, "OAK", 135.0, 9.0, null)], holdAirport: null);
        Assert.Single(legs);
        Assert.Equal(ProcedureLegType.CourseToDistance, legs[0].Type);
        Assert.Equal(9.0, legs[0].TerminationDistanceNm);
    }

    [Fact]
    public void FcLeg_ResolvesFromOriginFix_NotNavaid()
    {
        if (NavigationDatabase.Instance.GetFixPosition("SEGUL") is not { } segul)
        {
            return;
        }
        // FC: track a course from SEGUL for 5 nm. Reference is the origin fix, not a navaid.
        List<ProcedureLeg> legs = ProcedureLegResolver.Resolve([DistanceLeg(CifpPathTerminator.FC, "SEGUL", 90.0, 5.0, null)], holdAirport: null);
        Assert.Single(legs);
        Assert.Equal(ProcedureLegType.CourseToDistance, legs[0].Type);
        Assert.Equal(segul.Lat, legs[0].TerminationReferencePosition!.Value.Lat, precision: 4);
    }

    [Fact]
    public void VrLeg_ResolvesToHeadingToRadial_WithTheta()
    {
        if (NavigationDatabase.Instance.GetFixPosition("OAK") is null)
        {
            return;
        }
        var leg = new CifpLeg(
            FixIdentifier: "",
            PathTerminator: CifpPathTerminator.VR,
            TurnDirection: null,
            Altitude: null,
            Speed: null,
            FixRole: CifpFixRole.None,
            Sequence: 10,
            OutboundCourse: 120.0,
            LegDistanceNm: null,
            VerticalAngle: null,
            RecommendedNavaidId: "OAK",
            Theta: 165.0
        );
        List<ProcedureLeg> legs = ProcedureLegResolver.Resolve([leg], holdAirport: null);
        Assert.Single(legs);
        Assert.Equal(ProcedureLegType.HeadingToRadial, legs[0].Type);
        Assert.Equal(165.0, legs[0].TerminationRadialMagnetic);
    }

    private static ProcedureLeg Va() =>
        new()
        {
            Type = ProcedureLegType.HeadingToAltitude,
            CourseMagnetic = 343,
            TargetAltitudeFt = 9100,
        };

    private static ProcedureLeg Vi() =>
        new()
        {
            Type = ProcedureLegType.HeadingToIntercept,
            CourseMagnetic = 273,
            TerminatesOnNextLegIntercept = true,
        };

    private static ProcedureLeg Cf(string fix) =>
        new()
        {
            Type = ProcedureLegType.CourseToFix,
            CourseMagnetic = 303,
            FixName = fix,
            FixPosition = new LatLon(39.3, -107.1),
        };

    private static ProcedureLeg Tf(string fix) =>
        new()
        {
            Type = ProcedureLegType.TrackToFix,
            FixName = fix,
            FixPosition = new LatLon(39.4, -107.2),
        };

    [Fact]
    public void LindzShape_ReturnsAllThreeCodedLegs()
    {
        List<ProcedureLeg>? prefix = ProcedureLegResolver.ExtractActiveDepartureLegs([Va(), Vi(), Cf("LINDZ"), Tf("SLOLM")]);
        Assert.NotNull(prefix);
        Assert.Equal(3, prefix!.Count);
        Assert.Equal(ProcedureLegType.CourseToFix, prefix[2].Type);
    }

    [Fact]
    public void LeadingCfThenFix_ReturnsOnlyTheLeadingCf()
    {
        List<ProcedureLeg>? prefix = ProcedureLegResolver.ExtractActiveDepartureLegs([Cf("ABCDE"), Tf("FGHIJ"), Tf("KLMNO")]);
        Assert.NotNull(prefix);
        Assert.Single(prefix!);
        Assert.Equal(ProcedureLegType.CourseToFix, prefix![0].Type);
    }

    private static ProcedureLeg Ca() =>
        new()
        {
            Type = ProcedureLegType.CourseToAltitude,
            CourseMagnetic = 343,
            TargetAltitudeFt = 9100,
        };

    private static ProcedureLeg Df(string fix, TurnDirection? turn) =>
        new()
        {
            Type = ProcedureLegType.DirectToFix,
            FixName = fix,
            FixPosition = new LatLon(39.5, -107.3),
            Turn = turn,
        };

    /// <summary>
    /// YAAT-4008: a direct-to-fix leg with a published turn directly after the leading coded run joins it, marked to end once its
    /// turn is complete (<see cref="ProcedureLeg.EndsAfterTurn"/>) so the route flies its fix.
    /// </summary>
    [Fact]
    public void VaThenTurnedDfThenTf_TheDfJoinsTheRun_EndingAfterItsTurn()
    {
        List<ProcedureLeg>? prefix = ProcedureLegResolver.ExtractActiveDepartureLegs([Va(), Df("FESKO", TurnDirection.Left), Tf("ABCDE")]);

        Assert.NotNull(prefix);
        Assert.Equal(2, prefix.Count);
        Assert.Equal(ProcedureLegType.DirectToFix, prefix[1].Type);
        Assert.Equal(TurnDirection.Left, prefix[1].Turn);
        Assert.True(prefix[1].EndsAfterTurn);
        Assert.False(prefix[0].EndsAfterTurn);
    }

    [Fact]
    public void VaThenDfWithNoTurn_TheRunIsTheVaAlone()
    {
        List<ProcedureLeg>? prefix = ProcedureLegResolver.ExtractActiveDepartureLegs([Va(), Df("FESKO", null), Tf("ABCDE")]);

        Assert.NotNull(prefix);
        Assert.Equal(ProcedureLegType.HeadingToAltitude, Assert.Single(prefix).Type);
    }

    [Fact]
    public void CaThenTurnedDf_TheDfJoinsTheRun()
    {
        List<ProcedureLeg>? prefix = ProcedureLegResolver.ExtractActiveDepartureLegs([Ca(), Df("SKORR", TurnDirection.Right)]);

        Assert.NotNull(prefix);
        Assert.Equal(2, prefix.Count);
        Assert.True(prefix[1].EndsAfterTurn);
    }

    [Fact]
    public void LeadingTurnedDf_ReturnsNull() =>
        Assert.Null(ProcedureLegResolver.ExtractActiveDepartureLegs([Df("FESKO", TurnDirection.Left), Tf("ABCDE")]));

    [Fact]
    public void VaThenTwoTurnedDfs_OnlyTheFirstJoins()
    {
        List<ProcedureLeg>? prefix = ProcedureLegResolver.ExtractActiveDepartureLegs([
            Va(),
            Df("FESKO", TurnDirection.Left),
            Df("ABCDE", TurnDirection.Right),
        ]);

        Assert.NotNull(prefix);
        Assert.Equal(2, prefix.Count);
        Assert.Equal("FESKO", prefix[1].FixName);
    }

    [Fact]
    public void LeadingPlainFix_ReturnsNull() => Assert.Null(ProcedureLegResolver.ExtractActiveDepartureLegs([Tf("ABCDE"), Cf("FGHIJ")]));

    [Fact]
    public void AllPlainFixes_ReturnsNull() => Assert.Null(ProcedureLegResolver.ExtractActiveDepartureLegs([Tf("ABCDE"), Tf("FGHIJ"), Tf("KLMNO")]));

    /// <summary>
    /// The committed Hayward (KHAF) runway 12 obstacle departure's climb-hold path: direct OSI (left turn), then climb in the OSI
    /// holding pattern (hold SE, left turns, 321° inbound) to cross OSI at or above 5100. The clause's first leg (heading 122° to
    /// 3000) is left out, so the path is the DF and HA pair a climb hold is built from.
    /// </summary>
    internal static OdpPath OsiHoldPath()
    {
        TestVnasData.EnsureInitialized();
        OdpAirport haf = Assert.IsType<OdpAirport>(NavigationDatabase.Instance.Odps.For("KHAF"));
        OdpProcedure clause = haf.ClausesFor("12").Single(c => c.Legs.Any(l => l.Type == "HA"));
        Assert.Empty(clause.Groups);
        Assert.Equal(["VA", "DF", "HA"], clause.Legs.Select(l => l.Type));
        OdpLegEntry[] legs = [.. clause.Legs.Skip(1)];
        return OdpPath.Of(legs, clause.OnCourse, clause.OnCourseTurn);
    }

    /// <summary>
    /// The climb-hold fixtures were laid out around the KCCR runway 19R hold, inbound 208° true (191° magnetic, CCR station
    /// declination E017), which AIRAC 2613 removed. A bearing from the fix in that layout turned by the difference between the OSI
    /// hold's true inbound course and 208° is the same bearing relative to the OSI hold, so each entry keeps its sector.
    /// </summary>
    internal static TrueHeading FromCcrLayout(double degrees)
    {
        ProcedureLeg hold = OdpRouteResolver
            .ProcedureLegsFor(OsiHoldPath(), runwayMagnetic: null, airport: "KHAF", openTurn: null)
            .Single(l => l.Type == ProcedureLegType.HoldToAltitude);
        int inboundTrue = Assert.IsType<int>(hold.HoldInboundTrueDeg);
        return new TrueHeading((((degrees + inboundTrue - 208) % 360) + 360) % 360);
    }

    /// <summary>
    /// An obstacle departure's HA leg after a DF to the same fix is kept as a climb in the holding pattern, its
    /// inbound course turned true with the declination a published hold course is read with.
    /// </summary>
    [Fact]
    public void OsiClimbHold_ProcedureLegsFor_KeepsTheHoldAfterTheDirect()
    {
        List<ProcedureLeg> legs = OdpRouteResolver.ProcedureLegsFor(OsiHoldPath(), runwayMagnetic: null, airport: "KHAF", openTurn: null);

        Assert.Equal(2, legs.Count);
        Assert.Equal(ProcedureLegType.DirectToFix, legs[0].Type);
        Assert.Equal("OSI", legs[0].FixName);
        Assert.Equal(TurnDirection.Left, legs[0].Turn);
        ProcedureLeg hold = legs[1];
        Assert.Equal(ProcedureLegType.HoldToAltitude, hold.Type);
        Assert.Equal("OSI", hold.FixName);
        Assert.Equal(5100, hold.TargetAltitudeFt);
        Assert.Equal(TurnDirection.Left, hold.Turn);
        Assert.Equal(321, hold.CourseMagnetic);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, hold.AltitudeRestriction?.Type);
        LatLon fix = Assert.IsType<LatLon>(hold.FixPosition);
        double declination = NavigationDatabase.Instance.GetPublishedCourseDeclination("OSI", null, "KHAF", fix);
        Assert.Equal((int)Math.Round(321 + declination) % 360, hold.HoldInboundTrueDeg);
        Assert.Null(hold.HoldLegMinutes);
    }

    /// <summary>With no hold airport the same CIFP legs resolve as before: the HA's fix repeats the DF's and is dropped.</summary>
    [Fact]
    public void OsiClimbHold_WithoutFlyHolds_KeepsTheDirectOnly()
    {
        List<CifpLeg> cifpLegs = OdpRouteResolver.BuildCifpLegs(OsiHoldPath(), runwayMagnetic: null);

        List<ProcedureLeg> legs = ProcedureLegResolver.Resolve(cifpLegs, holdAirport: null);

        ProcedureLeg only = Assert.Single(legs);
        Assert.Equal(ProcedureLegType.DirectToFix, only.Type);
        Assert.Equal("OSI", only.FixName);
    }

    /// <summary>
    /// The no-hold row: when the leg before the HA already crosses its fix above the HA's own altitude (the KHAF 12 path with the
    /// direct's at-or-above set to 5200, above the hold's 5100), there is nothing to climb in the hold and the path is the direct
    /// alone. A direct to the same 5100 only targets the climb, so the published hold stays for a low arrival.
    /// </summary>
    [Fact]
    public void OsiClimbHold_EarlierAboveMeetsTheHold_GivesTheDirectOnly()
    {
        OdpPath path = OsiHoldPath();
        OdpPath directAtTheAltitude = path with { Altitudes = [5200, .. path.Altitudes.Skip(1)] };

        List<ProcedureLeg> legs = OdpRouteResolver.ProcedureLegsFor(directAtTheAltitude, runwayMagnetic: null, airport: "KHAF", openTurn: null);

        ProcedureLeg only = Assert.Single(legs);
        Assert.Equal(ProcedureLegType.DirectToFix, only.Type);
        Assert.Equal("OSI", only.FixName);
    }

    /// <summary>
    /// A clause crossing at the hold fix above the HA's own at-or-above raises the exit altitude to the crossing. No committed
    /// obstacle departure crosses at an HA's fix, so the crossing (OSI at or above 5700, the shape a clause's crossings take) is
    /// added in the test to the KHAF 12 path.
    /// </summary>
    [Fact]
    public void OsiClimbHold_ClauseCrossingAboveTheHold_RaisesTheExitAltitude()
    {
        OdpCrossingEntry[] crossings = [new() { Fix = "OSI", AtOrAbove = new OdpAltitudeValue(5700, null) }];
        OdpPath path = OdpRouteResolver.WithHoldCrossings(crossings, OsiHoldPath());

        List<ProcedureLeg> legs = OdpRouteResolver.ProcedureLegsFor(path, runwayMagnetic: null, airport: "KHAF", openTurn: null);

        Assert.Equal([ProcedureLegType.DirectToFix, ProcedureLegType.HoldToAltitude], legs.Select(l => l.Type));
        Assert.Equal(5700, legs[1].TargetAltitudeFt);
    }
}
