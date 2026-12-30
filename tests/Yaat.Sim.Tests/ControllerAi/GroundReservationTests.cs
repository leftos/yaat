using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>A reservation of a stand with no lead-out lane holds by distance: the ramp-area radius round the stand.</summary>
public class GroundReservationTests
{
    [Theory]
    [InlineData(0, 599, true)]
    [InlineData(90, 599, true)]
    [InlineData(180, 599, true)]
    [InlineData(270, 599, true)]
    [InlineData(0, 601, false)]
    [InlineData(90, 601, false)]
    [InlineData(180, 601, false)]
    [InlineData(270, 601, false)]
    public void NoAlley_TheRampRadiusRoundTheStandIsTheAlley(int bearing, int feet, bool inside)
    {
        if (new TestAirportGroundData().GetLayout("OAK") is not { } layout)
        {
            return;
        }

        GroundNode node = layout.Nodes.Values.Where(at => at.Edges.Count > 0).MinBy(at => at.Id)!;
        IGroundEdge edge = node.Edges[0];
        var reservation = new GroundReservation
        {
            Holder = new AircraftState { Callsign = "ASA100", AircraftType = "B738" },
            Stand = "stand",
            StandNode = new GroundNode
            {
                Id = -1,
                Type = GroundNodeType.Parking,
                Position = GeoMath.ProjectPoint(node.Position, new TrueHeading(bearing), feet / GeoMath.FeetPerNm),
            },
            Layout = layout,
            Alley = null,
            WaitsOn = new HashSet<string>(StringComparer.Ordinal),
        };
        var route = new TaxiRoute
        {
            Segments = [new TaxiRouteSegment { Edge = edge.Directed(edge.OtherNode(node), node), TaxiwayName = edge.TaxiwayName }],
            HoldShortPoints = [],
        };
        var taxiing = new AircraftState
        {
            Callsign = "SWA200",
            AircraftType = "B738",
            Position = node.Position,
            IsOnGround = true,
        };

        Assert.Equal(inside, reservation.RouteEntersAlley(route));
        Assert.Equal(!inside, reservation.CanHold(taxiing, new GroundWaitGraph(), []));
    }
}
