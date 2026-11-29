using Xunit;
using Yaat.Sim.Authoring.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Authoring.Gates;

/// <summary><see cref="GateAreaFit"/>: the stand-size estimate a gate area shows, over the committed OAK layout.</summary>
public class GateAreaFitTests
{
    [Theory]
    [InlineData(49.0, AirplaneDesignGroup.I)]
    [InlineData(78.9, AirplaneDesignGroup.I)]
    [InlineData(79.0, AirplaneDesignGroup.II)]
    [InlineData(100.0, AirplaneDesignGroup.II)]
    [InlineData(117.9, AirplaneDesignGroup.II)]
    [InlineData(118.0, AirplaneDesignGroup.III)]
    [InlineData(170.0, AirplaneDesignGroup.III)]
    [InlineData(214.0, AirplaneDesignGroup.V)]
    [InlineData(262.0, AirplaneDesignGroup.VI)]
    public void AboutGroup_CapBetweenTwoCeilings_MapsDown(double capFt, AirplaneDesignGroup expected) =>
        Assert.Equal(expected, GateAreaFit.AboutGroup(capFt));

    [Fact]
    public void Estimate_EveryOakStand_AboutGroupNeverAboveItsCap()
    {
        AirportGroundLayout layout = Oak();
        List<GroundNode> stands = [.. layout.Nodes.Values.Where(n => n.Type == GroundNodeType.Parking)];
        Assert.NotEmpty(stands);

        foreach (GroundNode stand in stands)
        {
            StandEstimate estimate = GateAreaFit.Estimate(layout, stand);
            Assert.True(AirplaneDesignGroups.MaxWingspanFt(estimate.About) <= estimate.CapFt, $"{stand.Name}: {estimate}");
            bool largest = (estimate.About == AirplaneDesignGroup.VI) || (AirplaneDesignGroups.MaxWingspanFt(estimate.About + 1) > estimate.CapFt);
            Assert.True(largest, $"{stand.Name}: {estimate}");
        }
    }

    [Fact]
    public void ForArea_OakNorthFieldStands_TightestIsTheSmallestEstimate()
    {
        AirportGroundLayout layout = Oak();
        var area = new ParkingAreaAlias("NORTHFIELD", ["MTN*"], null);
        List<GroundNode> mtn =
        [
            .. layout.Nodes.Values.Where(n =>
                (n.Type == GroundNodeType.Parking) && (n.Name?.StartsWith("MTN", StringComparison.OrdinalIgnoreCase) == true)
            ),
        ];

        GateAreaFitResult fit = GateAreaFit.ForArea(layout, area);

        Assert.Equal(mtn.Count, fit.Stands.Count);
        double least = mtn.Min(n => GateAreaFit.Estimate(layout, n).CapFt);
        Assert.Equal(least, fit.Tightest!.CapFt);
        Assert.Equal(mtn.Count(n => GateAreaFit.Estimate(layout, n).CapFt < 262.0), fit.CountBelow(AirplaneDesignGroup.VI));
    }

    [Fact]
    public void AirportCeiling_Oak_IsV() => Assert.Equal(AirplaneDesignGroup.V, GateAreaFit.AirportCeiling(Oak()));

    private static AirportGroundLayout Oak() => new TestAirportGroundData().GetLayout("OAK") ?? throw new InvalidOperationException("no OAK layout");
}
