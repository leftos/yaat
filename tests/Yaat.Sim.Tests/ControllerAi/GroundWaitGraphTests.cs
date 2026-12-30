using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>Whom a waiting aircraft waits on, through the give-way orders the tick's snapshot shows.</summary>
public class GroundWaitGraphTests
{
    private const string Departure = "SWA200";
    private const string Arrival = "SWA100";

    [Fact]
    public void Reach_FollowsAGiveWayHold()
    {
        var waiter = new AircraftState { Callsign = Arrival, AircraftType = "B738" };
        waiter.Ground.Hold = HoldDirective.GiveWay(Departure);

        Assert.Contains(Departure, new GroundWaitGraph().Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [waiter]));
    }

    [Fact]
    public void Reach_FollowsADeferredGiveWay()
    {
        var waiter = new AircraftState { Callsign = Arrival, AircraftType = "B738" };
        waiter.DeferredDispatches.Add(new DeferredDispatch(new CompoundCommand([]), Departure));

        Assert.Contains(Departure, new GroundWaitGraph().Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [waiter]));
    }
}
