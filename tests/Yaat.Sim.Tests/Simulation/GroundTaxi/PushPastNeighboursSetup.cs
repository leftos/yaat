using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The pushes past other aircraft at SFO that the replanned-push tests share: each push with what it is planned past, and the
/// requests the planner gets for them. Real SFO stands, spots and taxiways, B738s.
/// </summary>
internal static class PushPastNeighboursSetup
{
    internal const string Type = "B738";
    internal const string Other = "UAL300";
    internal const string Holder = "UAL302";

    /// <summary>
    /// Every push of <see cref="PushReplannedPastNeighboursTests"/>, and what it is planned past: aircraft parked on stands
    /// (<c>E7</c>), and one holding after its own push
    /// onto a spot (<c>D3>5A</c>), after a bare one (<c>D4></c>) or where it stands (<c>@D9</c>). The push is to spots, to a
    /// taxiway, or to a taxiway facing another.
    /// </summary>
    public static TheoryData<string, string, string> PushesPastOthers =>
        new()
        {
            { "E10U", "$6A", "E7" },
            { "D9", "$5A", "D3" },
            { "D8", "$6B", "D14" },
            { "D10", "$5A", "D2" },
            { "D2", "$5A", "D4>" },
            { "D4", "$5A", "D3>5A" },
            { "D10", "$5A", "D2 D4>5A" },
            { "SIG4", "C T421", "SIG6" },
            { "42-2", "C T421", "42-1" },
            { "F11", "T7A", "F10" },
            { "2-1", "M2", "2-1A" },
            { "2-1B", "M2", "2-1A" },
            { "G6", "A T8", "G10" },
            { "B4", "$2", "A13R" },
            { "B4", "$2", "A13V" },
            { "B4", "$2", "A14T" },
            { "B5S", "$2", "A13R" },
            { "B5S", "$2", "A13V" },
            { "B5S", "$2", "A14T" },
            { "B4", "$2", "A13V A10" },
            { "B4", "$2", "A14T A10" },
            { "D10", "$6A", "D9" },
            { "D15", "$7B", "E6 E4>" },
            { "E10U", "$6A", "E7 D10>6A" },
            { "D8", "$6B", "D14 E7>6B" },
            { "E7", "$6B", "D15>" },
            { "D10", "$6A", "@D9" },
            { "D9", "$6 $6A", "D12" },
            { "D9", "$6 $7B", "E9" },
            { "F17", "$7A", "F16" },
            { "F14", "$7B", "F12" },
            { "B11", "$2", "B15" },
            { "F3", "T9", "F2" },
            { "F14", "$7A $9", "F12" },
            { "D4", "$5A $5 $5A $5 $5A $5", "D5" },
            { "2-1B", "$4", "2-1A" },
            { "12-4", "$17", "12-3" },
        };

    internal static TugGoal[] GoalsOf(SfoGround ground, string stand, string push)
    {
        string[] words = push.Split(' ');
        if (words[0].StartsWith('$'))
        {
            return [.. words.Select(w => Spot(ground, w[1..]))];
        }

        GroundNode exit = Assert.IsType<GroundNode>(ground.Layout.FindExitByTaxiway(StartOf(ground, stand).Position, words[0]));
        if (words.Length == 1)
        {
            return [TugGoal.StraightBackTo(exit, words[0])];
        }

        GroundNode junction = ground
            .Layout.Nodes.Values.Where(n => n.Edges.Any(e => e.MatchesTaxiway(words[0])) && n.Edges.Any(e => e.MatchesTaxiway(words[1])))
            .MinBy(n => GeoMath.DistanceNm(n.Position, exit.Position))!;
        double facingDeg = GeoMath.BearingTo(exit.Position, junction.Position);
        return [TugGoal.TaxiwayLine(exit, words[0], facingDeg) with { FacingTaxiwayName = words[1] }];
    }

    /// <summary>An aircraft to plan past, as <see cref="PushesPastOthers"/> writes one.</summary>
    internal static TugParkedNeighbour About(SfoGround ground, string callsign, string where)
    {
        if (where.StartsWith('@'))
        {
            return Neighbour(callsign, StartOf(ground, where[1..]), standName: null);
        }

        string[] pushed = where.Split('>');
        if (pushed.Length == 1)
        {
            return Neighbour(callsign, StartOf(ground, where), where);
        }

        TugGoal goal = pushed[1].Length == 0 ? TugGoal.Clear() : Spot(ground, pushed[1]);
        TugPlan held = Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, Request(ground, pushed[0], goal), out _));
        return Neighbour(callsign, held.End, standName: null);
    }

    internal static TugParkedNeighbour Neighbour(string callsign, PushbackPose pose, string? standName) =>
        new()
        {
            Callsign = callsign,
            Position = pose.Position,
            TrueHeadingDeg = pose.NoseTrueDeg,
            Footprint = AircraftFootprint.FromType(Type),
            StandName = standName,
            AtStand = standName is not null,
            TowedNoseFirst = false,
        };

    internal static TugRequest Past(TugRequest request, List<TugParkedNeighbour> about)
    {
        ILookup<bool, TugParkedNeighbour> near = about.ToLookup(n =>
            (GeoMath.DistanceNm(n.Position, request.Start.Position) * GeoMath.FeetPerNm) <= TugParkedNeighbours.RangeFt
        );
        return request with { ParkedNeighbours = [.. near[true]], DistantNeighbours = [.. near[false]] };
    }

    internal static PushbackPose StartOf(SfoGround ground, string stand)
    {
        GroundNode node = Assert.IsType<GroundNode>(ground.Layout.FindParkingByName(stand));
        return new PushbackPose(node.Position, node.TrueHeading!.Value.Degrees);
    }

    internal static TugRequest Past(TugRequest request, AircraftState pusher, params AircraftState[] others)
    {
        var subject = NeighbourCandidate.From(pusher);
        List<NeighbourCandidate> about = [.. others.Select(NeighbourCandidate.From)];
        return request with
        {
            ParkedNeighbours = TugParkedNeighbours.Build(subject, about),
            DistantNeighbours = TugParkedNeighbours.BuildDistant(subject, about),
        };
    }

    internal static double TowFt(TugPlan plan) => plan.Moves.Sum(m => m.PathLengthFt);

    internal static TugRequest SpotRequest(SfoGround ground, string stand, string spot) => Request(ground, stand, Spot(ground, spot));

    internal static TugGoal Spot(SfoGround ground, string spot) => TugGoal.Spot(Assert.IsType<GroundNode>(ground.Layout.FindSpotNodeByName(spot)));

    internal static TugRequest Request(SfoGround ground, string stand, params TugGoal[] goals)
    {
        return PushTargetPlanner.RequestFor(
            StartOf(ground, stand),
            AircraftFootprint.FromType(Type),
            MovementAreaClassification.For(ground.Layout),
            goals[0],
            startsAtStand: true
        ) with
        {
            Goals = goals,
        };
    }
}
