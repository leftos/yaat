using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3918: <see cref="OdpAirwayIntercepts"/> resolves a textual obstacle departure leg that intercepts an airway into the
/// line it flies, on real navdata and the committed sidecars. Lines are asserted as lines: a fix is on one when its cross-track
/// distance from the anchor on the line's true course is within 0.05 NM.
/// </summary>
public class OdpAirwayInterceptsTests
{
    private readonly ITestOutputHelper _output;

    public OdpAirwayInterceptsTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static OdpRequest Request(string airport, string route) => new(airport, airport, route, "IFR", "T1", null, "C172", null);

    private static (bool Resolved, OdpPath Path) Resolve(string airport, string runway, string route)
    {
        OdpProcedure clause = NavigationDatabase.Instance.Odps.For(airport)!.ClausesFor(runway)[0];
        OdpRequest request = Request(airport, route);
        OdpPath path = OdpGroupSelector.Select(request, clause, airport, out _, out _)!;
        bool resolved = OdpAirwayIntercepts.Resolve(request, new OdpDeparture(runway, null), airport, ref path);
        return (resolved, path);
    }

    private static OdpAirwayLine LineAt(OdpPath path, int index) => Assert.IsType<OdpAirwayLine>(path.AirwayLines[index]);

    private static LatLon Fix(string name)
    {
        (double Lat, double Lon)? pos = NavigationDatabase.Instance.GetFixPosition(name);
        Assert.NotNull(pos);
        return new LatLon(pos.Value.Lat, pos.Value.Lon);
    }

    private static void AssertOnLine(OdpAirwayLine line, string fix)
    {
        double xt = GeoMath.SignedCrossTrackDistanceNm(Fix(fix), line.Anchor, line.CourseTrue);
        Assert.True(Math.Abs(xt) <= 0.05, $"{fix} is {xt:F3} NM off the line through {line.AnchorFix} on {line.CourseTrue.Degrees:F1}");
    }

    private static void AssertCourse(OdpAirwayLine line, double expectedTrue)
    {
        double off = GeoMath.AbsBearingDifference(line.CourseTrue.Degrees, expectedTrue);
        Assert.True(off <= 0.5, $"course {line.CourseTrue.Degrees:F1} true, expected {expectedTrue:F1}");
    }

    private static void AssertAdjacent(string airway, string a, string b)
    {
        IReadOnlyList<string>? fixes = NavigationDatabase.Instance.GetAirwayFragmentWith(airway, a);
        Assert.NotNull(fixes);
        int i = fixes.ToList().FindIndex(f => f == a);
        int j = fixes.ToList().FindIndex(f => f == b);
        Assert.True((i >= 0) && (j >= 0) && (Math.Abs(i - j) == 1), $"{airway}: {a} at {i}, {b} at {j}");
    }

    private static (string From, string To, double AlongNm)? Met(string airport, string runway, int headingMagnetic, string airway)
    {
        OdpPredictionStart start = Assert.IsType<OdpPredictionStart>(OdpPredictionStart.At(airport, runway, null));
        TrueHeading heading = new MagneticHeading(headingMagnetic).ToTrue(start.DeclinationDeg);
        (string From, string To, double AlongNm)? nearest = null;
        foreach (IReadOnlyList<string> fixes in NavigationDatabase.Instance.GetAirwayFragments(airway))
        {
            if (
                (OdpAirwayIntercepts.FirstSegmentMet(fixes, start.Der, heading) is { } met)
                && ((nearest is null) || (met.AlongNm < nearest.Value.AlongNm))
            )
            {
                nearest = (fixes[met.From], fixes[met.To], met.AlongNm);
            }
        }

        return nearest;
    }

    private static void AssertPair((string From, string To, double AlongNm)? met, string a, string b)
    {
        Assert.NotNull(met);
        Assert.True(
            ((met.Value.From == a) && (met.Value.To == b)) || ((met.Value.From == b) && (met.Value.To == a)),
            $"met {met.Value.From}-{met.Value.To}, expected {a}-{b}"
        );
    }

    [Theory]
    [InlineData("V27", new[] { "V27" })]
    [InlineData("V248", new[] { "V248" })]
    [InlineData("V-23", new[] { "V23" })]
    [InlineData("V-230", new[] { "V230" })]
    [InlineData("V-23/T-261", new[] { "V23", "T261" })]
    [InlineData("V107-301", new[] { "V107", "V301" })]
    [InlineData("V20-35", new[] { "V20", "V35" })]
    [InlineData("R-238", new string[0])]
    [InlineData("LAA", new string[0])]
    [InlineData("", new string[0])]
    public void AirwayIds_ReadsEachCompositeForm(string text, string[] expected) => Assert.Equal(expected, OdpAirwayIntercepts.AirwayIds(text));

    [Fact]
    public void Navdata_CarriesTheMetSegments()
    {
        foreach (string airway in new[] { "V23", "T261", "V230", "V27", "V35", "V20", "V107", "V301", "V248" })
        {
            foreach (IReadOnlyList<string> fragment in NavigationDatabase.Instance.GetAirwayFragments(airway))
            {
                _output.WriteLine($"{airway}: {string.Join(' ', fragment)}");
            }
        }

        AssertAdjacent("V23", "PIXEY", "LATON");
        AssertAdjacent("V23", "JINGO", "GONGS");
        AssertAdjacent("T261", "JINGO", "GONGS");
        AssertAdjacent("V230", "AMEER", "ISESY");
        AssertAdjacent("V230", "ISESY", "NIVEE");
        AssertAdjacent("V27", "FOT", "SEGVE");
        AssertAdjacent("V27", "SEGVE", "HEXIT");
        AssertAdjacent("V35", "ELW", "PEDAL");
        AssertAdjacent("V107", "OAK", "COMMO");
        AssertAdjacent("V301", "OAK", "COMMO");
        AssertAdjacent("V248", "SCRAP", "EHF");
        IReadOnlyList<IReadOnlyList<string>> v20 = NavigationDatabase.Instance.GetAirwayFragments("V20");
        _output.WriteLine($"V20: {v20.Count} fragments, holds ELW: {NavigationDatabase.Instance.AirwayContainsFix("V20", "ELW")}");
    }

    [Fact]
    public void FirstSegmentMet_Chico13L_Heading230_MeetsJingoGongs()
    {
        (string From, string To, double AlongNm)? met = Met("KCIC", "13L", 230, "V23");

        AssertPair(met, "JINGO", "GONGS");
        Assert.InRange(met!.Value.AlongNm, 9.1, 10.1);
    }

    [Fact]
    public void FirstSegmentMet_Hanford14_MeetsPixeyLaton() => AssertPair(Met("KHJO", "14", 50, "V23"), "PIXEY", "LATON");

    [Fact]
    public void FirstSegmentMet_Pickens5_MeetsElwPedal() => AssertPair(Met("KLQK", "5", 120, "V35"), "ELW", "PEDAL");

    [Fact]
    public void FirstSegmentMet_Chico13L_Heading050_MeetsNone() => Assert.Null(Met("KCIC", "13L", 50, "V23"));

    [Fact]
    public void Chico13L_FiledGriddV23Rbl_FliesNorthwestTowardGongs()
    {
        (bool resolved, OdpPath path) = Resolve("KCIC", "13L", "GRIDD V23 RBL");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        Assert.Equal("GONGS", line.AnchorFix);
        AssertCourse(line, 338.2);
        AssertOnLine(line, "JINGO");
        Assert.Null(path.Altitudes[1]);
        Assert.True(path.OnCourse);
    }

    [Fact]
    public void Chico13L_DirectRbl_PerpendicularBand_FliesTowardRbl()
    {
        (bool resolved, OdpPath path) = Resolve("KCIC", "13L", "RBL");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        Assert.Equal("GONGS", line.AnchorFix);
        AssertCourse(line, 338.2);
    }

    [Fact]
    public void Chico31R_DirectRbl_PerpendicularBand_FliesTowardRbl()
    {
        (bool resolved, OdpPath path) = Resolve("KCIC", "31R", "RBL");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        Assert.Equal("GONGS", line.AnchorFix);
        AssertCourse(line, 338.2);
    }

    /// <summary>
    /// ENI lies 236 degrees true from the V23 crossing southwest of Chico, about 78 degrees from V23 southbound and 102 from
    /// northbound: the course of flight is itself in the band, so the 90-degree rule decides (the forward segment is 95 degrees off
    /// heading 230, so the aircraft flies southeast toward JINGO).
    /// </summary>
    [Fact]
    public void Chico13L_DirectEni_CourseOfFlightInTheBand_FallsBackToTheNinetyDegreeRule_FliesTowardJingo()
    {
        (bool resolved, OdpPath path) = Resolve("KCIC", "13L", "ENI");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        Assert.Equal("JINGO", line.AnchorFix);
        AssertCourse(line, 158.2);
        AssertOnLine(line, "GONGS");
    }

    [Fact]
    public void Chico13L_FiledT261_FliesTowardGongs()
    {
        (bool resolved, OdpPath path) = Resolve("KCIC", "13L", "GONGS T261 HOMAN");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        Assert.Equal("GONGS", line.AnchorFix);
        Assert.Equal("T261", line.Airway);
    }

    [Fact]
    public void Hanford14_Direct_FliesTowardLaton()
    {
        (bool resolved, OdpPath path) = Resolve("KHJO", "14", "FRA");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        Assert.Equal("LATON", line.AnchorFix);
        AssertCourse(line, 337.5);
    }

    [Fact]
    public void Hanford14_FiledV23Ehf_FliesTowardPixey()
    {
        (bool resolved, OdpPath path) = Resolve("KHJO", "14", "LATON V23 EHF");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        Assert.Equal("PIXEY", line.AnchorFix);
        AssertCourse(line, 157.6);
    }

    [Fact]
    public void Madera12_FliesNortheastOnV230()
    {
        (bool resolved, OdpPath path) = Resolve("KMAE", "12", "FRA");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        Assert.True(line.AnchorFix is "ISESY" or "NIVEE", $"anchor {line.AnchorFix}");
        AssertCourse(line, 58.8);
        AssertOnLine(line, "AMEER");
        AssertOnLine(line, "NIVEE");
    }

    [Fact]
    public void Eureka30_DirectEni_PerpendicularBand_FliesSouthOnV27()
    {
        (bool resolved, OdpPath path) = Resolve("KEKA", "30", "ENI");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        AssertCourse(line, 179.7);
        AssertOnLine(line, "FOT");
        AssertOnLine(line, "HOCUT");
    }

    [Fact]
    public void Eureka30_FiledFotV27Eni_FliesSouth()
    {
        (bool resolved, OdpPath path) = Resolve("KEKA", "30", "FOT V27 ENI");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 1);
        AssertCourse(line, 179.7);
        AssertOnLine(line, "FOT");
        AssertOnLine(line, "HOCUT");
    }

    [Fact]
    public void Pickens5_FiledV20Sug_FliesTowardPedalTo3400()
    {
        (bool resolved, OdpPath path) = Resolve("KLQK", "5", "AHN V20 SUG");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 2);
        Assert.Equal("PEDAL", line.AnchorFix);
        AssertCourse(line, 23.2);
        Assert.Equal<int?>(3400, path.Altitudes[2]);
    }

    [Fact]
    public void Pickens5_FiledV35Ahn_FliesTowardElw()
    {
        (bool resolved, OdpPath path) = Resolve("KLQK", "5", "SUG V35 AHN");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 2);
        Assert.Equal("ELW", line.AnchorFix);
        AssertCourse(line, 203.1);
    }

    [Fact]
    public void Shafter12_Westbound_LeavesTheAirwayLegOut()
    {
        (bool resolved, OdpPath path) = Resolve("KMIT", "12", "AVE");

        Assert.True(resolved);
        Assert.All(path.AirwayLines, Assert.Null);
        Assert.Equal("VA,CA", string.Join(',', path.Legs.Select(l => l.Type)));
    }

    [Fact]
    public void Oakland10L_CfCommo_TakesV107IntoCommo()
    {
        (bool resolved, OdpPath path) = Resolve("KOAK", "10L", "SAC");

        Assert.True(resolved);
        OdpAirwayLine line = LineAt(path, 0);
        Assert.Equal("COMMO", line.AnchorFix);
        AssertCourse(line, 304.9);
        AssertOnLine(line, "OAK");
    }

    [Fact]
    public void UnknownAirway_IsNotResolved()
    {
        var path = OdpPath.Of(
            [
                new OdpLegEntry
                {
                    Type = "VI",
                    Turn = "R",
                    Heading = 230,
                },
                new OdpLegEntry { Type = "FM", InterceptAirway = "V9999" },
            ],
            false,
            null
        );

        Assert.False(OdpAirwayIntercepts.Resolve(Request("KCIC", "RBL"), new OdpDeparture("13L", null), "KCIC", ref path));
    }

    [Fact]
    public void NoHeadingBefore_IsNotResolved()
    {
        var path = OdpPath.Of([new OdpLegEntry { Type = "FM", InterceptAirway = "V23" }], false, null);

        Assert.False(OdpAirwayIntercepts.Resolve(Request("KCIC", "RBL"), new OdpDeparture("13L", null), "KCIC", ref path));
    }

    /// <summary>
    /// An airway leg with its own at-or-above altitude above the heading leg's keeps its own: the CA ends at the higher of the two.
    /// </summary>
    [Fact]
    public void OwnAltitudeAboveTheEarlier_IsKept() => Assert.Equal(4000, ResolvedAirwayLegAltitude([2000, 4000]));

    /// <summary>An airway leg with its own at-or-above altitude and no earlier altitude keeps its own.</summary>
    [Fact]
    public void OwnAltitude_NoEarlier_IsKept() => Assert.Equal(4000, ResolvedAirwayLegAltitude([null, 4000]));

    /// <summary>The CA end altitude of a hand-built KCIC 13L path [VI 230, FM V23] at the given at-or-above altitudes.</summary>
    private static double? ResolvedAirwayLegAltitude(int?[] altitudes)
    {
        OdpPath path = OdpPath.Of(
            [
                new OdpLegEntry
                {
                    Type = "VI",
                    Turn = "R",
                    Heading = 230,
                },
                new OdpLegEntry { Type = "FM", InterceptAirway = "V23" },
            ],
            false,
            null
        ) with
        {
            Altitudes = altitudes,
        };

        Assert.True(OdpAirwayIntercepts.Resolve(Request("KCIC", "GRIDD V23 RBL"), new OdpDeparture("13L", null), "KCIC", ref path));
        List<ProcedureLeg> legs = OdpRouteResolver.ProcedureLegsFor(path, null, "KCIC", null);
        Assert.Equal(ProcedureLegType.CourseToAltitude, legs[1].Type);
        return legs[1].TargetAltitudeFt;
    }

    /// <summary>
    /// A VCOA does not resolve airway legs, so one whose legs intercept an airway is refused as YAAT not flying it yet. Built from
    /// the real KMER 13 VCOA with an airway leg added.
    /// </summary>
    [Fact]
    public void Vcoa_WithAnAirwayLeg_IsRefused()
    {
        OdpProcedure clause = NavigationDatabase.Instance.Odps.For("KMER")!.ClausesFor("13")[0];
        OdpVcoaEntry real = clause.Vcoa!;
        var withAirway = new OdpVcoaEntry
        {
            Airport = real.Airport,
            Notes = real.Notes,
            Legs = [.. real.Legs ?? [], new OdpLegEntry { Type = "FM", InterceptAirway = "V23" }],
        };

        Assert.Equal("an airway intercept", OdpRouteResolver.UnsupportedVcoaFeature(clause, withAirway));
    }
}
