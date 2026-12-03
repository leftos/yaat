using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A PUSHP whose stop lies just round a bend of the push taxiway, on the real SFO layout: the last line move cannot line up
/// on the leg past the bend before the stop, so flown as planned it would carry on along the line well past the stop (97 ft
/// off E9, 21.5 ft off E5). The planner judges a PUSHP's last line move by the same stop-overshoot rule as a faced goal's
/// (<see cref="TugPlanBuilder.StopOvershootToleranceFt"/>), so the candidate is dropped and the push is refused as a faced
/// goal with no surviving candidate is.
/// </summary>
public class PushPastStopOvershootTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL1";
    private const string Narrowbody = "B738";

    /// <summary>The least turn of a taxiway from one straight edge to the next that makes the node between them a bend, degrees.</summary>
    private const double BendTurnDeg = 15.0;

    /// <summary>
    /// E9 joins T6 short of its bend at the node E7's test calls node 523, E5 joins T6A short of its bend at node 527; the
    /// push past the bend node puts the stop about 110 ft round it, too close for the last line move to line up and stop there.
    /// </summary>
    [Theory]
    [InlineData("E9", "T6", 63.0, "SW")]
    [InlineData("E5", "T6A", 65.0, "SW")]
    public void Pushp_StopJustRoundABend_IsRefused(string gate, string taxiway, double travelNearDeg, string facing)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, gate);
        GroundNode join =
            ground.Layout.FindExitByTaxiway(pusher.Position, taxiway) ?? throw new InvalidOperationException($"no {taxiway} exit off {gate}");
        double travelDeg =
            AirportGroundLayout.GetEdgeBearingForTaxiway(join, taxiway, travelNearDeg) ?? throw new InvalidOperationException($"no {taxiway} edge");
        GroundNode bend = FirstBend(join, taxiway, travelDeg);
        string command = $"PUSHP {taxiway} #{bend.Id} {facing}";
        PushbackPastCommand push = Assert.IsType<PushbackPastCommand>(CommandParser.Parse(command).Value);
        PushPastResolution resolved = GroundCommandHandler.ResolvePushPast(ground.Layout, push, pusher.Position, Narrowbody);
        PushPastStop stop = resolved.Stop ?? throw new InvalidOperationException($"{command} refused: {resolved.Refusal}");
        List<PushPastLeg> legs = GroundCommandHandler.PushPastLegs(stop, AircraftFootprint.FromType(Narrowbody));
        double bendToStopFt = GeoMath.DistanceNm(bend.Position, stop.StopAt) * GeoMath.FeetPerNm;
        output.WriteLine($"join node {join.Id}, bend node {bend.Id}; stop {bendToStopFt:F0} ft past the bend; {legs.Count} leg(s)");

        CommandResult result = ground.Engine.SendCommand(Pusher, command);
        output.WriteLine($"{command} off {gate}: {result.Success} \"{result.Message}\"");
        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, cannot line up on taxiway {taxiway} from here", result.Message);
        Assert.IsType<AtParkingPhase>(pusher.Phases?.CurrentPhase);
    }

    /// <summary>
    /// The first node, walking <paramref name="taxiway"/>'s straight edges from <paramref name="join"/> along
    /// <paramref name="travelDeg"/>, where the taxiway turns <see cref="BendTurnDeg"/> or more.
    /// </summary>
    private static GroundNode FirstBend(GroundNode join, string taxiway, double travelDeg)
    {
        GroundNode at = join;
        double headingDeg = travelDeg;
        GroundEdge? came = null;
        while (
            at
                .Edges.OfType<GroundEdge>()
                .Where(e => !ReferenceEquals(e, came) && e.MatchesTaxiway(taxiway))
                .MinBy(e => GeoMath.AbsBearingDifference(GeoMath.BearingTo(at.Position, e.OtherNode(at).Position), headingDeg))
                is { } edge
        )
        {
            double bearingDeg = GeoMath.BearingTo(at.Position, edge.OtherNode(at).Position);
            if (GeoMath.AbsBearingDifference(bearingDeg, headingDeg) >= BendTurnDeg)
            {
                return at;
            }

            headingDeg = bearingDeg;
            came = edge;
            at = edge.OtherNode(at);
        }

        throw new InvalidOperationException($"{taxiway} never bends past node {join.Id}");
    }
}
