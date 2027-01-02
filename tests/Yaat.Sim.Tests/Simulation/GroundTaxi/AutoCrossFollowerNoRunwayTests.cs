using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A follower whose <c>TAXI</c> named no runway has no departure runway of its own, so under auto-cross only the lead's departure bar
/// stops it.
/// </summary>
public sealed class AutoCrossFollowerNoRunwayTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    [Theory]
    [InlineData(LeaderDownF, true)]
    [InlineData("TAXI A F", false)]
    public void TheRunwayTheTaxiEndsAt_IsNotTheFollowersOwn(string leaderTaxi, bool stopsAtTheLeadsBar)
    {
        if (SfoGroundHarness.Build(Output, AutoCrossRunwayMode.All) is not { } ground)
        {
            return;
        }

        AircraftState leader = SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Leader, leaderTaxi);
        GroundNode bar = ground
            .Layout.GetNodesOnTaxiway("F")
            .Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId is { } runway) && runway.Contains("28L"))
            .MinBy(n => GeoMath.DistanceNm(n.Position, follower.Position))!;
        AssertSent(ground, Follower, $"TAXI A F1 F #{bar.Id}");
        ground.Engine.TickOneSecond();
        Output.WriteLine(
            $"assigned={follower.Phases?.AssignedRunway?.Designator ?? "none"} bars="
                + string.Join(" ", follower.Ground.AssignedTaxiRoute!.HoldShortPoints.Select(h => $"{h.TargetName}:{h.Reason}:{h.IsCleared}"))
        );
        Assert.Null(follower.Phases?.AssignedRunway);
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");

        bool leaderLinedUp = false;
        int held = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is HoldingShortPhase,
            DepartureBarBudgetSeconds,
            second =>
            {
                if ((second % 30) == 0)
                {
                    Output.WriteLine($"t={second} {follower.Phases?.CurrentPhase?.Name} / {leader.Phases?.CurrentPhase?.Name}");
                }

                // The leader lines up, so the follower comes up to the bar rather than stopping behind it.
                if (!leaderLinedUp && (leader.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway }))
                {
                    leaderLinedUp = ground.Engine.SendCommand(Leader, "LUAW").Success;
                }
            }
        );

        var hold = follower.Phases?.CurrentPhase as HoldingShortPhase;
        Output.WriteLine($"held={held} {hold?.HoldShort.TargetName} {hold?.HoldShort.Reason}");
        Assert.Equal(stopsAtTheLeadsBar, hold?.HoldShort.Reason == HoldShortReason.DestinationRunway);
        Assert.Null(follower.Phases?.AssignedRunway);
    }
}
