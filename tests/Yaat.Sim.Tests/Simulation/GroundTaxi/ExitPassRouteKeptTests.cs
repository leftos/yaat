using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A route that passes 28R's hold line on G twice, on real KOAK, kept through commands that rebuild it or act on its bars: a follow
/// that loses its lead, and a takeoff clearance given and cancelled. The line holds the aircraft on the way back, never on the way out.
/// </summary>
public sealed class ExitPassRouteKeptTests(ITestOutputHelper output) : ExitAtGArrivalTests(output)
{
    private const string BackOverTheLine = "TAXI C G RWY 28L";
    private const string Lead = "LED1";

    private static TaxiRoute RouteOf(Run run) => Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);

    /// <summary>A C172 at rest on the route's node <paramref name="at"/>, facing the way the route goes on.</summary>
    private static void SpawnLeadOn(Run run, TaxiRouteSegment at)
    {
        var lead = new AircraftState
        {
            Callsign = Lead,
            AircraftType = Type,
            Position = at.Edge.FromNode.Position,
            TrueHeading = new TrueHeading(at.Edge.DepartureBearing),
            IsOnGround = true,
            Phases = new PhaseList(),
        };
        lead.Ground.Layout = run.Layout;
        lead.Phases.Add(new HoldingInPositionPhase());
        lead.Phases.Start(CommandDispatcher.BuildMinimalContext(lead, ActiveRunways.Empty, run.Layout));
        run.Engine.World.AddAircraft(lead);
    }

    [Fact]
    public void FollowLosesItsLeadPastTheLine_ResumedRouteHoldsShortOnTheWayBack()
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        Send(run, BackOverTheLine);
        TaxiRoute assigned = RouteOf(run);
        HoldShortPoint line = Assert.Single(assigned.HoldShortPoints, h => h.ExemptFromNodeId is not null);
        TickOutOverTheLine(run);
        int entry = assigned.BindingSegmentIndexAhead(line);
        SpawnLeadOn(run, assigned.Segments[entry - 1]);
        Send(run, $"FOLLOWG {Lead}");
        Tick(run, 3);
        Assert.IsType<FollowingPhase>(run.Aircraft.Phases?.CurrentPhase);

        run.Engine.World.RemoveAircraft(Lead);
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is TaxiingPhase);

        TaxiRoute resumed = RouteOf(run);
        Assert.NotSame(assigned, resumed);
        HoldShortPoint kept = Assert.Single(resumed.HoldShortPoints, h => h.NodeId == line.NodeId);
        IEnumerable<string> legs = resumed.Segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId}");
        Output.WriteLine($"resumed {string.Join(" ", legs)}; exempt from {kept.ExemptFromNodeId}");
        Assert.True(
            (kept.ExemptFromNodeId is null) || resumed.Segments.Exists(s => (s.ToNodeId == kept.NodeId) && (s.FromNodeId == kept.ExemptFromNodeId)),
            $"the line is exempt from #{kept.ExemptFromNodeId}, which the resumed route never comes from"
        );
        AssertHoldsShortOnTheWayBack(run);
    }

    /// <summary>
    /// A takeoff clearance for 28L clears nothing of the crossing of 28R, so the aircraft goes out over the line without a stop and
    /// holds short of it on the way back, whether or not the clearance is cancelled on the way out.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TakeoffClearanceOnTheWayOut_HoldsShortOnTheWayBack(bool cancelled)
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        Send(run, BackOverTheLine);
        Send(run, "CTO");
        if (cancelled)
        {
            Send(run, "CTOC");
        }

        TickOutOverTheLine(run);
        AssertHoldsShortOnTheWayBack(run);
    }
}
