using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.SfoGiveWayPair;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>The setup of the cleared-junction tests: the traffic stopped just past the node the two routes share.</summary>
public partial class SfoGiveWayCrossingTests
{
    /// <summary>
    /// Runs UAL926 past the node where <c>TAXI GL L A F 28L</c> meets it and stops it there, the pair's geometry still saying hold.
    /// Returns the give-way trigger that reads that geometry.
    /// </summary>
    private static BlockTrigger StopTrafficPastTheSharedNode(SimulationEngine engine, AircraftState held, AircraftState traffic)
    {
        TaxiCommand taxi = TaxiOf("TAXI GL L A F 28L");
        bool Cleared() => IsCleared(held, traffic, engine.PreviewDeferredTaxiRoute(held, taxi, isScenarioScripted: false));

        TickUntilCleared(engine, held, traffic, taxi);
        Assert.True(Cleared(), "test setup: UAL926 should clear the shared node");
        CommandResult hold = engine.SendCommand(TrafficCallsign, "HOLD");
        Assert.True(hold.Success, hold.Message);
        for (int i = 0; (i < 60) && (traffic.GroundSpeed > 0); i++)
        {
            engine.TickOneSecond();
        }

        var trigger = new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = TrafficCallsign };
        Assert.True(traffic.GroundSpeed <= 0, "test setup: UAL926 should have stopped");
        Assert.True(Cleared(), "test setup: UAL926 should still be past the shared node");
        Assert.False(FlightPhysics.IsGiveWayMet(held, trigger, engine.FindAircraft), "test setup: the geometry should say hold");
        return trigger;
    }

    /// <summary>
    /// Ticks until the traffic is clear of <paramref name="taxi"/>'s route. The route starts from the held aircraft's pose, so it is
    /// previewed again only once that has moved: a preview a second is what these setups would otherwise spend their time on.
    /// </summary>
    private static void TickUntilCleared(SimulationEngine engine, AircraftState held, AircraftState traffic, TaxiCommand taxi)
    {
        TaxiRoute? route = null;
        (LatLon, TrueHeading)? previewedAt = null;
        for (int t = FirstBandSecond + 1; t <= 2400; t++)
        {
            if (previewedAt != (held.Position, held.TrueHeading))
            {
                route = engine.PreviewDeferredTaxiRoute(held, taxi, isScenarioScripted: false);
                previewedAt = (held.Position, held.TrueHeading);
            }

            if (IsCleared(held, traffic, route))
            {
                return;
            }

            engine.TickOneSecond();
        }
    }

    private static bool IsCleared(AircraftState held, AircraftState traffic, TaxiRoute? route) =>
        (route is not null) && (GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, route) is { Clear: true });
}
