using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation;
using TakeoffGate = Yaat.Sim.ControllerAi.Gates.TakeoffGate;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>The takeoff gate for an aircraft held short of 28R on J by a real taxi clearance on to 28L.</summary>
public class TakeoffGateOakRouteTests(ITestOutputHelper output, OakPrefixFixture prefix) : OakCtoAtTaxiwayHoldShortTestsBase(output, prefix)
{
    /// <summary>Asked for 28R, it stands at that runway's own bar: it has nothing to cross, and its roll starts at J.</summary>
    [Theory]
    [InlineData("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing)]
    [InlineData("TAXI D J HS 28R RWY 28L", HoldShortReason.ExplicitHoldShort)]
    public void HeldShortOf28ROnJ_AskedFor28R_HasNoCrossingAndStartsAtJ(string clearance, HoldShortReason reason)
    {
        AircraftState departure = HeldShortOf28R(clearance, reason);
        GateInputs inputs = Inputs(departure, "28R");
        Assert.DoesNotContain(TakeoffGate.Evaluate(departure, inputs).Blocks, block => block.Kind == GateBlockKind.CrossingUnmade);

        int barId = Assert.IsType<HoldingShortPhase>(departure.Phases!.CurrentPhase).HoldShort.NodeId;
        double atJ = GateTraffic.AlongFt(departure.Ground.Layout!.Nodes[barId].Position, inputs.Runway);
        double start = RollStart.Of(departure, inputs).AlongFt;
        Output.WriteLine($"J is {atJ:F0} ft down 28R, the roll starts at {start:F0} ft");
        Assert.True(atJ > 500);
        Assert.InRange(start, atJ - 150, atJ + 150);
    }

    [Theory]
    [InlineData("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing)]
    [InlineData("TAXI D J HS 28R RWY 28L", HoldShortReason.ExplicitHoldShort)]
    public void HeldShortOf28ROnJ_AskedFor28L_HasACrossingLeft(string clearance, HoldShortReason reason)
    {
        AircraftState departure = HeldShortOf28R(clearance, reason);
        Assert.Contains(TakeoffGate.Evaluate(departure, Inputs(departure, "28L")).Blocks, block => block.Kind == GateBlockKind.CrossingUnmade);
    }

    private AircraftState HeldShortOf28R(string clearance, HoldShortReason reason)
    {
        AircraftState departure = EngineHoldingShortOfRunway(clearance, reason).FindAircraft(Callsign)!;
        LogRoute("held", departure.Ground.AssignedTaxiRoute);
        return departure;
    }

    private static GateInputs Inputs(AircraftState departure, string designator) =>
        new()
        {
            Runway = NavigationDatabase.Instance.GetRunway("OAK", designator) ?? throw new InvalidOperationException($"no runway OAK {designator}"),
            Layout = departure.Ground.Layout,
            Aircraft = [departure],
            AirportRunways = RunwayOccupancy.AirportRunways("OAK"),
            NowSeconds = 100,
            LagSeconds = 5,
            Wind = null,
        };
}
