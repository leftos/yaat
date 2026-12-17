using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3899: an E75L pushed straight back off SFO E3T, beside an aircraft parked at E2, holds 128.5 ft from it. Its usual
/// taxi start, node 1981 ahead of the nose, is ruled out because the free-space leg to it closes on the E2 aircraft (to
/// 124.6 ft, inside the 126.7 ft clearance); the fallback start then must be one a taxi can leave. Node 1982, the nearest
/// fallback, sits on E3T's own lead-in, whose only ways on are the stand and the fillet into E6's lead-in, so every
/// movement-area taxiway is unreachable from it. Real SFO layout and navdata; E2 staged with the type that really parks there.
/// </summary>
public class TaxiAfterPushBesideParkedNeighbourTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL3899";
    private const string Neighbour = "UAL300";
    private const string PusherType = "E75L";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TaxiAAfterBarePushOffE3T_ReachesA_WhetherOrNotE2IsTaken(bool e2Taken)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, PusherType, "E3T");
        pusher.Ground.ParkingSpot = "E3T";
        if (e2Taken)
        {
            string e2Type = Assert.IsType<string>(RealStandTypes.MostCommon("KSFO", "E2"));
            AircraftState parked = SfoGroundHarness.SpawnParked(ground, Neighbour, e2Type, "E2");
            parked.Ground.ParkingSpot = "E2";
        }

        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        Assert.True(push.Success, push.Message);
        Assert.Equal("Push straight back (nose south)", push.Message);
        int heldAt = SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase, 600, null);
        Assert.True(heldAt > 0, $"the push never ended; phase {pusher.Phases?.CurrentPhase?.Name}");

        const string taxiway = "A";
        CommandResult taxi = ground.Engine.SendCommand(Pusher, $"TAXI {taxiway}");
        output.WriteLine($"TAXI {taxiway}: {taxi.Success} \"{taxi.Message}\"");
        Assert.True(taxi.Success, taxi.Message);
        Assert.DoesNotContain("blocked by", taxi.Message);
        TaxiRoute route = Assert.IsType<TaxiRoute>(pusher.Ground.AssignedTaxiRoute);
        Assert.Contains(route.Segments, s => string.Equals(s.TaxiwayName, taxiway, StringComparison.OrdinalIgnoreCase));
        if (e2Taken)
        {
            // 1981 is the usual start the E2 aircraft blocks; 1982 the pocket on E3T's lead-in no route leaves.
            int startNodeId = route.Segments.First(s => !VirtualNode.IsVirtualEdge(s.Edge.Edge)).FromNodeId;
            output.WriteLine($"start node {startNodeId}");
            Assert.NotEqual(1981, startNodeId);
            Assert.NotEqual(1982, startNodeId);
        }
    }
}
