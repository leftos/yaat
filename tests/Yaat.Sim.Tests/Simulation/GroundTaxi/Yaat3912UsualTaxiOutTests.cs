using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3912: a stand's usual taxi out is the end of its lead-out lane that meets a movement-area taxiway (a Spot node
/// counts), with the bearing of the lane's last edge into that end. Real SFO stands.
/// </summary>
public class Yaat3912UsualTaxiOutTests(ITestOutputHelper output)
{
    /// <summary>How far the lane's bearing into its usual end may lie off the measured one, degrees.</summary>
    private const double BearingToleranceDeg = 1.0;

    /// <summary>D2's lane is T5 and F6's is T7A, each ending on a movement-area taxiway at one end only.</summary>
    [Theory]
    [InlineData("D2", "T5", 117.7)]
    [InlineData("F6", "T7A", 27.0)]
    public void Of_StandWhoseLaneMeetsTheMovementAreaAtOneEnd_IsThatEnd(string stand, string lane, double bearingDeg)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        UsualTaxiOut usual = Assert.IsType<UsualTaxiOut>(Of(ground.Layout, stand, out string whyNot), exactMatch: true);
        Write(usual, whyNot);
        Assert.Equal(lane, usual.Lane);
        AssertBearing(bearingDeg, usual.BearingTrueDeg);
    }

    /// <summary>F6's usual end is T7A's junction with A, where the taxi out joins A.</summary>
    [Fact]
    public void Of_F6_EndsAtTheJunctionWithA()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        UsualTaxiOut usual = Assert.IsType<UsualTaxiOut>(Of(ground.Layout, "F6", out string whyNot), exactMatch: true);
        Write(usual, whyNot);
        Assert.Equal("A", usual.Taxiway);
        Assert.True(
            (usual.LaneEnd.Type == GroundNodeType.Spot) || usual.LaneEnd.Edges.Any(e => RampLaneReposition.EdgeNames(e).Contains("A")),
            $"lane end {usual.LaneEnd.Id} ({usual.LaneEnd.Type}) is neither a spot nor on A"
        );
    }

    /// <summary>D3's lead-out lane ends on the movement area at the same end as D2's.</summary>
    [Fact]
    public void Of_D3_IsItsLeadOutLanesEnd()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        GroundNode d3 = Stand(ground.Layout, "D3");
        UsualTaxiOut usual = Assert.IsType<UsualTaxiOut>(Of(ground.Layout, "D3", out string whyNot), exactMatch: true);
        Write(usual, whyNot);
        Assert.Equal(RampLaneReposition.LeadOutLane(d3), usual.Lane);
        AssertBearing(117.8, usual.BearingTrueDeg);
    }

    /// <summary>F10 leads straight out onto A, a movement-area taxiway: no lane end to taxi out by, and the reason names A.</summary>
    [Fact]
    public void Of_F10_WhoseLeadOutIsA_IsNullNamingA()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        UsualTaxiOut? usual = Of(ground.Layout, "F10", out string whyNot);
        output.WriteLine($"F10: {whyNot}");
        Assert.Null(usual);
        Assert.Contains(" A ", $" {whyNot} ", StringComparison.Ordinal);
    }

    private static UsualTaxiOut? Of(AirportGroundLayout layout, string stand, out string whyNot) =>
        UsualTaxiOut.Of(layout, Stand(layout, stand), MovementAreaClassification.For(layout), out whyNot);

    private static GroundNode Stand(AirportGroundLayout layout, string stand) =>
        layout.FindParkingByName(stand) ?? throw new InvalidOperationException($"SFO layout has no stand {stand}");

    private static void AssertBearing(double expectedDeg, double actualDeg)
    {
        double offDeg = Math.Abs(((actualDeg - expectedDeg + 540.0) % 360.0) - 180.0);
        Assert.True(offDeg <= BearingToleranceDeg, $"bearing {actualDeg:F1}, expected {expectedDeg:F1}");
    }

    private void Write(UsualTaxiOut usual, string whyNot) =>
        output.WriteLine(
            $"lane {usual.Lane} end node {usual.LaneEnd.Id} ({usual.LaneEnd.Type} {usual.LaneEnd.Name}) toward {usual.Taxiway} "
                + $"bearing {usual.BearingTrueDeg:F1} ({whyNot})"
        );
}
