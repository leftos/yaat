using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests;

/// <summary>
/// Coverage for <see cref="RunwayEntryPoint.Resolve"/> on the real OAK layout. KOAK 28R departs to the
/// west, so its full-length entrances are the two taxiway-B hold shorts at the east end (~40 ft from the
/// threshold); everything further down — E at ~1625 ft, G, H, P, J — is an intersection departure. The
/// reciprocal 10L flips that: C1 is full length and B becomes the far-end intersection.
/// Nodes are selected by their edge taxiway names, never by node id (fillet node ids are geometry-coupled).
/// </summary>
public class RunwayEntryPointTests
{
    private readonly AirportGroundLayout? _layout;

    public RunwayEntryPointTests()
    {
        TestVnasData.EnsureInitialized();
        _layout = new TestAirportGroundData().GetLayout("OAK");
    }

    /// <summary>Taxiway names on a node's straight edges — how a hold short is identified to a controller.</summary>
    private static HashSet<string> StraightTaxiways(GroundNode node) =>
        node.Edges.OfType<GroundEdge>().Select(e => e.TaxiwayName).Where(n => !string.IsNullOrEmpty(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private List<GroundNode> HoldShortsOn(string runway, string taxiway) =>
        _layout is null ? [] : [.. _layout.GetRunwayHoldShortNodes(runway).Where(n => StraightTaxiways(n).SetEquals([taxiway]))];

    [Fact]
    public void OppositeSidesOfTheSameEnd_AreBothFullLength_EvenOnDifferentTaxiways()
    {
        // KOAK 15 is entered from F on one side at ~27 ft and D on the other at ~123 ft. Different names, but
        // opposite sides of the same runway end — one entrance reachable from either side, so both are full
        // length.
        List<GroundNode> foxtrot = HoldShortsOn("15", "F");
        List<GroundNode> delta = HoldShortsOn("15", "D");
        if (_layout is null || foxtrot.Count == 0 || delta.Count == 0)
        {
            return;
        }

        Assert.All(foxtrot, node => Assert.Null(RunwayEntryPoint.Resolve(_layout, node.Id, "15", currentTaxiway: null)));
        Assert.All(delta, node => Assert.Null(RunwayEntryPoint.Resolve(_layout, node.Id, "15", currentTaxiway: null)));
    }

    [Fact]
    public void SameTaxiwayCrossingTheEndDiagonally_IsFullLengthOnBothSides()
    {
        // KOAK 33 is entered by C, which crosses the end at an angle — its two bars are ~271 ft apart
        // along-track, past the opposite-side band, but one taxiway is one entrance.
        List<GroundNode> charlie = HoldShortsOn("33", "C");
        if (_layout is null || charlie.Count < 2)
        {
            return;
        }

        Assert.All(charlie, node => Assert.Null(RunwayEntryPoint.Resolve(_layout, node.Id, "33", currentTaxiway: null)));
    }

    [Fact]
    public void OppositeSideFarDownTheRunway_IsStillAnIntersection()
    {
        // KOAK 10L: C1 at ~44 ft is full length; J sits on the other side but ~419 ft down, well past the
        // band and on a different taxiway, so it is a real intersection departure.
        List<GroundNode> c1 = HoldShortsOn("10L", "C1");
        List<GroundNode> j = HoldShortsOn("10L", "J");
        if (_layout is null || c1.Count == 0 || j.Count == 0)
        {
            return;
        }

        Assert.All(c1, node => Assert.Null(RunwayEntryPoint.Resolve(_layout, node.Id, "10L", currentTaxiway: null)));
        Assert.Contains(j, node => RunwayEntryPoint.Resolve(_layout, node.Id, "10L", currentTaxiway: null) == "J");
    }

    [Fact]
    public void BothTaxiwayBHoldShorts_AreFullLengthFor28R()
    {
        List<GroundNode> nodes = HoldShortsOn("28R", "B");
        if (_layout is null || nodes.Count == 0)
        {
            return;
        }

        Assert.Equal(2, nodes.Count);
        foreach (GroundNode node in nodes)
        {
            Assert.Null(RunwayEntryPoint.Resolve(_layout, node.Id, "28R", currentTaxiway: null));
        }
    }

    [Theory]
    [InlineData("E")]
    [InlineData("G")]
    [InlineData("H")]
    [InlineData("P")]
    public void HoldShortsDownTheRunway_AreIntersectionsFor28R(string taxiway)
    {
        List<GroundNode> nodes = HoldShortsOn("28R", taxiway);
        if (_layout is null || nodes.Count == 0)
        {
            return;
        }

        foreach (GroundNode node in nodes)
        {
            Assert.Equal(taxiway, RunwayEntryPoint.Resolve(_layout, node.Id, "28R", currentTaxiway: null));
        }
    }

    [Fact]
    public void ReciprocalEnd_FlipsWhichHoldShortIsFullLength()
    {
        List<GroundNode> c1 = HoldShortsOn("10L", "C1");
        List<GroundNode> b = HoldShortsOn("10L", "B");
        if (_layout is null || c1.Count == 0 || b.Count == 0)
        {
            return;
        }

        Assert.All(c1, node => Assert.Null(RunwayEntryPoint.Resolve(_layout, node.Id, "10L", currentTaxiway: null)));
        Assert.All(b, node => Assert.Equal("B", RunwayEntryPoint.Resolve(_layout, node.Id, "10L", currentTaxiway: null)));
    }

    [Fact]
    public void TwoEntrancesOnTheSameSide_AtTheThreshold_AreBothFullLength()
    {
        // KSMF 17R has A3 and A both on the same side of the end, ~27 ft apart. Same side is two entrances, but A sits
        // ~31 ft past A3, inside MinIntersectionAlongFt of it, so it is not named as an intersection (YAAT-3033).
        AirportGroundLayout? smf = new TestAirportGroundData().GetLayout("SMF");
        if (smf is null)
        {
            return;
        }

        var a3 = smf.GetRunwayHoldShortNodes("17R").Where(n => StraightTaxiways(n).SetEquals(["A3"])).ToList();
        // Taxiway A also has a bar at the far (35L) end; take the one beside A3, not that one.
        var a = smf.GetRunwayHoldShortNodes("17R")
            .Where(n => StraightTaxiways(n).SetEquals(["A"]))
            .OrderBy(n => a3.Count == 0 ? 0 : GeoMath.DistanceNm(n.Position, a3[0].Position))
            .ToList();
        if (a3.Count == 0 || a.Count == 0)
        {
            return;
        }

        Assert.Null(RunwayEntryPoint.Resolve(smf, a3[0].Id, "17R", currentTaxiway: null));
        Assert.Null(RunwayEntryPoint.Resolve(smf, a[0].Id, "17R", currentTaxiway: null));
    }

    [Fact]
    public void CurrentTaxiwayHint_DoesNotOverrideTheNodesOwnTaxiway()
    {
        List<GroundNode> nodes = HoldShortsOn("28R", "E");
        if (_layout is null || nodes.Count == 0)
        {
            return;
        }

        Assert.Equal("E", RunwayEntryPoint.Resolve(_layout, nodes[0].Id, "28R", currentTaxiway: "G"));
    }

    [Fact]
    public void UnknownRunwayOrNode_ReturnsNull()
    {
        List<GroundNode> nodes = HoldShortsOn("28R", "E");
        if (_layout is null || nodes.Count == 0)
        {
            return;
        }

        Assert.Null(RunwayEntryPoint.Resolve(_layout, nodes[0].Id, "99X", currentTaxiway: null));
        Assert.Null(RunwayEntryPoint.Resolve(_layout, -1, "28R", currentTaxiway: null));
    }

    /// <summary>
    /// YAAT-3033: a bar names an intersection only when it lies at least 100 ft down the runway from the full-length entrance and its
    /// taxiway is not the full-length entrance's taxiway on either side. AVL 17 "A" sits 1 ft past A8 and MIA 09 "S1" level with S;
    /// COS 17R's second "B1" bar, 284 ft down on the same side, is on the full-length entry's taxiway. SFO 1L at M (277 ft past A2), OAK
    /// 28R at E (~1610 ft past B), TUS 12 at A3 and PHX 26 at A11 (both near the runway end but far past a full-length bar that sits
    /// well behind it) stay intersections. Nodes come from the YAAT-3033 layout sweep; each is checked to carry its taxiway first,
    /// so a regenerated layout fails here rather than testing another bar.
    /// </summary>
    [Theory]
    [InlineData("AVL", "17", 137, "A", null)]
    [InlineData("MIA", "09", 605, "S1", null)]
    [InlineData("COS", "17R", 27, "B1", null)]
    [InlineData("SFO", "1L", 881, "M", "M")]
    [InlineData("OAK", "28R", 369, "E", "E")]
    [InlineData("TUS", "12", 47, "A3", "A3")]
    [InlineData("PHX", "26", 349, "A11", "A11")]
    public void IntersectionGuard_NamesOnlyBarsDownTheRunwayOffTheFullLengthTaxiway(
        string airport,
        string runway,
        int nodeId,
        string taxiway,
        string? expected
    )
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout(airport);
        if (layout is null)
        {
            return;
        }

        Assert.True(layout.Nodes.TryGetValue(nodeId, out GroundNode? node), $"{airport} has no node {nodeId}");
        Assert.Contains(taxiway, StraightTaxiways(node));
        Assert.Equal(expected, RunwayEntryPoint.Resolve(layout, nodeId, runway, currentTaxiway: null));
    }
}
