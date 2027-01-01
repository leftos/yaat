using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Commands;

/// <summary>
/// The points behind a stopped aircraft that a <c>PUSHP</c> takes now, each with its finished command, for a menu to offer.
/// Every offer is the command's own text, parsed, resolved (<see cref="ResolvePushPast"/>) and planned
/// (<see cref="PushPastRequest"/>) as the command is, so what is offered is what the command takes with no other aircraft about.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>The most points offered: what a menu shows without scrolling (a judgement).</summary>
    internal const int MaxPushPastOffers = 8;

    /// <summary>
    /// Whether the aircraft stands on a taxiway a push back could start from: what <see cref="FindPushPastOffers"/> asks first,
    /// at a small part of its cost, so there may still be no point behind to push back past.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="stance">Where and how the aircraft stands.</param>
    /// <returns>False off any taxiway, or holding over a runway.</returns>
    public static bool StandsOnPushTaxiway(AirportGroundLayout layout, PushPastStance stance) => PushPastStartOf(layout, stance) is not null;

    /// <summary>
    /// The points behind a stopped aircraft that <c>PUSHP</c> takes now, nearest first, at most
    /// <see cref="MaxPushPastOffers"/>: the taxiways that meet the one it stands on, and that taxiway's own spots. Reads the
    /// layout and the stance alone: a tow the planner refuses on them is left out, one another aircraft is in the way of is
    /// still offered.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="stance">Where and how the aircraft stands.</param>
    /// <returns>The offers, possibly none; null off any taxiway, or holding over a runway.</returns>
    public static PushPastOffers? FindPushPastOffers(AirportGroundLayout layout, PushPastStance stance)
    {
        if (PushPastStartOf(layout, stance) is not { } start)
        {
            return null;
        }

        IEnumerable<PushPastName> crossings = layout.GetNodesOnTaxiway(start.Taxiway).SelectMany(node => CrossingsAt(node, start)).Distinct();
        IEnumerable<PushPastBehind> points = PointsBehind(start, [.. crossings, .. SpotsOf(start).Select(spot => spot.Name)]);
        return start.Answer([.. OffersPast(start, points).Take(MaxPushPastOffers)]);
    }

    /// <summary>
    /// The one point <paramref name="nodeId"/>, when <c>PUSHP</c> takes it now: with the command its row in
    /// <see cref="FindPushPastOffers"/> carries where a taxiway crosses or a spot sits there, else, or when that one is refused, as a bare node.
    /// A spot's marker off the taxiway answers with that spot's row.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="stance">Where and how the aircraft stands.</param>
    /// <param name="nodeId">The node, on the taxiway the aircraft stands on or the marker of one of its spots.</param>
    /// <returns>The one offer; null when the node is no point to push back past from here.</returns>
    public static PushPastOffers? FindPushPastOfferAt(AirportGroundLayout layout, PushPastStance stance, int nodeId)
    {
        if ((PushPastStartOf(layout, stance) is not { } start) || !layout.Nodes.TryGetValue(nodeId, out GroundNode? node))
        {
            return null;
        }

        PushPastOffer? offer = IsPushPastNode(node, start.Taxiway) ? OfferAtNode(start, node) : OfferAtSpotMarker(start, node);
        return offer is null ? null : start.Answer([offer]);
    }

    private static PushPastOffer? OfferAtNode(PushPastStart start, GroundNode node)
    {
        IEnumerable<PushPastName> spots = SpotsOf(start).Where(spot => spot.On.Id == node.Id).Select(spot => spot.Name);
        IEnumerable<PushPastBehind> named = PointsBehind(start, [.. CrossingsAt(node, start), .. spots]).Where(p => p.Stop.Past.Node?.Id == node.Id);
        return OffersPast(start, named).FirstOrDefault()
            ?? OffersPast(start, PointsBehind(start, [new PushPastName(PushPastOfferKind.Node, $"#{node.Id}")])).FirstOrDefault();
    }

    /// <summary>
    /// The offer of the push taxiway's spot whose marker <paramref name="marker"/> is, off the taxiway's own line; null for any
    /// other node.
    /// </summary>
    private static PushPastOffer? OfferAtSpotMarker(PushPastStart start, GroundNode marker) =>
        OffersPast(start, PointsBehind(start, [.. SpotsOf(start).Where(spot => spot.Marker.Id == marker.Id).Select(spot => spot.Name)]))
            .FirstOrDefault();

    /// <summary>A node of the push taxiway's own line that is neither a stand nor on a runway.</summary>
    private static bool IsPushPastNode(GroundNode node, string taxiway) =>
        IsOnStraightEdgeOf(node, taxiway)
        && (node.Type is not (GroundNodeType.Parking or GroundNodeType.Helipad))
        && !node.Edges.Any(edge => edge.IsRunwayCenterline);

    private static bool IsOnStraightEdgeOf(GroundNode node, string taxiway) =>
        node.Edges.OfType<GroundEdge>().Any(edge => edge.MatchesTaxiway(taxiway));

    /// <summary>
    /// Where a push back from <paramref name="stance"/> starts: the taxiway under the aircraft, at a junction the one whose
    /// edge lies best along its heading, and the compass point nearest its heading. Null off any taxiway, or holding over a
    /// runway, where <see cref="HoldsOverRunway"/> refuses the push.
    /// </summary>
    private static PushPastStart? PushPastStartOf(AirportGroundLayout layout, PushPastStance stance)
    {
        double headingDeg = stance.Heading.Degrees;
        if (stance.Holds && IsOverRunway(stance.AircraftType, (stance.Position, headingDeg), layout.AirportId))
        {
            return null;
        }

        GroundEdge? under = layout
            .Edges.Where(edge => IsTaxiwayEdge(edge) && IsWithinPushTaxiway(edge, stance.Position))
            .MinBy(edge => AcuteToLineDeg(GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[^1].Position), headingDeg));
        var facing = new MagneticHeading(MagneticDeclination.TrueToMagnetic(headingDeg, stance.Position));
        return under is null ? null : new PushPastStart(layout, stance, under.TaxiwayName, facing);
    }

    private static bool IsTaxiwayEdge(GroundEdge edge) => !edge.IsRunwayCenterline && !edge.IsRunwayCrossingLink && !edge.IsRamp;

    /// <summary>The other taxiways whose own line meets the push taxiway's at <paramref name="node"/>, when it is in a tow's reach.</summary>
    private static IEnumerable<PushPastName> CrossingsAt(GroundNode node, PushPastStart start) =>
        (IsOnStraightEdgeOf(node, start.Taxiway) && IsInTowReach(node, start))
            ? node
                .Edges.OfType<GroundEdge>()
                .Where(edge => IsTaxiwayEdge(edge) && !edge.MatchesTaxiway(start.Taxiway))
                .Select(edge => new PushPastName(PushPastOfferKind.Taxiway, edge.TaxiwayName))
            : [];

    /// <summary>The push taxiway's own spots in a tow's reach, each with its marker and the node it is pushed past at.</summary>
    private static IEnumerable<(PushPastName Name, GroundNode Marker, GroundNode On)> SpotsOf(PushPastStart start)
    {
        foreach (GroundNode spot in start.Layout.Nodes.Values)
        {
            if (
                (spot.Type == GroundNodeType.Spot)
                && !string.IsNullOrEmpty(spot.Name)
                && (SpotNodeOn(spot, start.Taxiway) is { } on)
                && IsInTowReach(on, start)
            )
            {
                yield return (new PushPastName(PushPastOfferKind.Spot, $"${spot.Name}"), spot, on);
            }
        }
    }

    /// <summary>Where a spot is on the push taxiway, as <see cref="LeadInPastPoint"/> places it; null for one it only projects.</summary>
    private static GroundNode? SpotNodeOn(GroundNode spot, string taxiway) =>
        IsOnStraightEdgeOf(spot, taxiway) ? spot : TugPlanBuilder.LeadInJunction($"spot {spot.Name}", spot, taxiway)?.Node;

    /// <summary>Whether a tow could get to the node at all: resolving one it cannot searches the whole taxiway for a stop.</summary>
    private static bool IsInTowReach(GroundNode node, PushPastStart start) =>
        DistanceFt(node.Position, start.Stance.Position) <= TugMovePlanner.MaxGoalDistanceFt;

    /// <summary>The points of <paramref name="names"/> that are behind the aircraft and whose stop the command resolves.</summary>
    private static IEnumerable<PushPastBehind> PointsBehind(PushPastStart start, IReadOnlyList<PushPastName> names) =>
        names.Select(name => PointBehind(start, name)).OfType<PushPastBehind>();

    /// <summary>The point as the command naming it resolves it, or null when it is refused or is not behind the nose.</summary>
    private static PushPastBehind? PointBehind(PushPastStart start, PushPastName name)
    {
        string arguments = $"{start.Taxiway} {name.Token} {GroundCommandParser.CardinalToken(start.Facing)}";
        return
            (GroundCommandParser.ParsePushbackPast(arguments).Value is PushbackPastCommand push)
            && (ResolvePushPast(start.Layout, push, start.Stance.Position, start.Stance.AircraftType).Stop is { } stop)
            && IsBehindNose(stop, start.Stance)
            ? new PushPastBehind(name.Kind, $"PUSHP {arguments}", stop)
            : null;
    }

    /// <summary>
    /// Whether the point <paramref name="stop"/> is past lies behind the aircraft's nose along the push taxiway's edges. Never
    /// for a projected point, one off the line walked, or an aircraft off it.
    /// </summary>
    private static bool IsBehindNose(PushPastStop stop, PushPastStance stance)
    {
        PushPastLine line = stop.Line;
        List<PushWalkEdge> behind = [.. line.EdgesThrough(stop.LineNode)];
        List<PushWalkEdge> ahead = [.. PushPastLine.EdgesFrom(line.Join, line.Taxiway, line.NoseTrueDeg, PushPastLine.MaxFirstTurnDeg)];
        return (stop.Past.Node is { } past)
            && (NodeAlongFt(behind, ahead, past) is { } pastFt)
            && (StanceAlongFt(behind, ahead, stance.Position) is { } aircraftFt)
            && (pastFt > aircraftFt - (AircraftBody.Of(stance.AircraftType).LengthFt / 2.0));
    }

    /// <summary>A node's distance from the join along the walked edges, feet: positive behind, negative ahead; null off them.</summary>
    private static double? NodeAlongFt(List<PushWalkEdge> behind, List<PushWalkEdge> ahead, GroundNode node) =>
        EndOnWalkFt(behind, node) ?? -EndOnWalkFt(ahead, node);

    private static double? EndOnWalkFt(List<PushWalkEdge> walk, GroundNode node)
    {
        foreach (PushWalkEdge edge in walk)
        {
            if (edge.From.Id == node.Id)
            {
                return edge.StartFt;
            }

            if (edge.To.Id == node.Id)
            {
                return edge.EndFt;
            }
        }

        return null;
    }

    /// <summary>
    /// The aircraft's distance from the join along the walked edges, feet, signed as <see cref="NodeAlongFt"/>: abeam it on the
    /// edge it is nearest. Null farther than <see cref="OnPushTaxiwayFt"/> from them, on a part of the taxiway the walk leaves out.
    /// </summary>
    private static double? StanceAlongFt(List<PushWalkEdge> behind, List<PushWalkEdge> ahead, LatLon position)
    {
        (PushWalkEdge Edge, double Sign, double OffFt) nearest = behind
            .Select(edge => (Edge: edge, Sign: 1.0, OffFt: OffEdgeFt(edge.Edge, position)))
            .Concat(ahead.Select(edge => (Edge: edge, Sign: -1.0, OffFt: OffEdgeFt(edge.Edge, position))))
            .MinBy(walked => walked.OffFt);
        if (nearest.OffFt > OnPushTaxiwayFt)
        {
            return null;
        }

        double onEdgeFt =
            GeoMath.AlongTrackDistanceNm(position, nearest.Edge.From.Position, new TrueHeading(nearest.Edge.BearingDeg)) * GeoMath.FeetPerNm;
        return nearest.Sign * (nearest.Edge.StartFt + onEdgeFt);
    }

    /// <summary>The offers of <paramref name="points"/> the planner has a tow for, nearest stop first.</summary>
    private static IEnumerable<PushPastOffer> OffersPast(PushPastStart start, IEnumerable<PushPastBehind> points) =>
        points
            .Select(point => OfferPast(start, point))
            .OfType<PushPastOffer>()
            .OrderBy(offer => offer.DistanceFt)
            .ThenBy(offer => offer.Command, StringComparer.Ordinal);

    /// <summary>
    /// The offer of <paramref name="point"/>, as far as the planned tow is long; null when the planner refuses the tow with no
    /// other aircraft about, or when it is none or longer than a tug move may be.
    /// </summary>
    private static PushPastOffer? OfferPast(PushPastStart start, PushPastBehind point)
    {
        PushPastStance stance = start.Stance;
        TugRequest request = PushPastRequest(point.Stop, stance.AircraftType, new PushbackPose(stance.Position, stance.Heading.Degrees));
        if (TugMovePlanner.Plan(start.Layout, request, out _) is not { } plan)
        {
            return null;
        }

        double towFt = PushPastTowFt(plan);
        return ((towFt >= PushPastLeastTowFt) && (towFt <= TugMovePlanner.MaxGoalDistanceFt))
            ? new PushPastOffer(
                point.Stop.Past.Label,
                point.Kind,
                towFt,
                point.Command,
                request.Goals[0],
                EndFacingOtherThan(GroundCommandParser.CardinalWord(start.Facing), plan.End),
                [.. StopsInClearanceWarnings(point.Stop, plan.End).Select(warning => warning.Taxiway)]
            )
            : null;
    }

    private static string? EndFacingOtherThan(string startWord, PushbackPose end) =>
        (NoseWord(end) is { } endWord) && (endWord != startWord) ? endWord : null;

    /// <summary>
    /// What the planner is asked for a push past <paramref name="stop"/>, by the command and by its offer alike: a tow from
    /// <paramref name="start"/>, off any stand and with no other aircraft about. The command adds its stand and its neighbours.
    /// </summary>
    private static TugRequest PushPastRequest(PushPastStop stop, string aircraftType, PushbackPose start)
    {
        var footprint = AircraftFootprint.FromType(aircraftType);
        return new TugRequest
        {
            Start = start,
            StartsAtStand = false,
            StandName = null,
            Footprint = footprint,
            MovementArea = stop.Line.Classification,
            Goals = [PushPastGoal(stop, footprint)],
            ParkedNeighbours = [],
            DistantNeighbours = [],
            FinalFacingTrueDeg = null,
            PreviousKind = null,
            Forced = false,
        };
    }

    /// <summary>The length of the whole planned tow, the stretch along the taxiway to the stop included, feet.</summary>
    private static double PushPastTowFt(TugPlan plan) => plan.Moves.Sum(move => move.PathLengthFt);

    /// <summary>Where a push back starts: the stance, the taxiway under it and its magnetic heading.</summary>
    private sealed record PushPastStart(AirportGroundLayout Layout, PushPastStance Stance, string Taxiway, MagneticHeading Facing)
    {
        internal PushPastOffers Answer(IReadOnlyList<PushPastOffer> offers) => new(Taxiway, GroundCommandParser.CardinalWord(Facing), offers);
    }

    /// <summary>A point to push past as the command names it: <c>BC</c>, <c>$23</c>, <c>#1926</c>.</summary>
    private readonly record struct PushPastName(PushPastOfferKind Kind, string Token);

    /// <summary>A resolved point behind the aircraft, before its tow is planned.</summary>
    private sealed record PushPastBehind(PushPastOfferKind Kind, string Command, PushPastStop Stop);
}

/// <summary>Where and how an aircraft stands, all that <see cref="GroundCommandHandler.FindPushPastOffers"/> reads of it.</summary>
/// <param name="Position">Where its reference point is.</param>
/// <param name="Heading">Its true heading.</param>
/// <param name="AircraftType">Its type, for its length, wingtips and turn radius.</param>
/// <param name="Holds">Whether it holds, in position or short of a bar; a push is refused it over a runway's pavement.</param>
public sealed record PushPastStance(LatLon Position, TrueHeading Heading, string AircraftType, bool Holds);

/// <summary>What a <see cref="PushPastOffer"/>'s point is.</summary>
public enum PushPastOfferKind
{
    /// <summary>A taxiway that meets the push taxiway.</summary>
    Taxiway,

    /// <summary>A spot on the push taxiway, or whose lead-in meets it.</summary>
    Spot,

    /// <summary>A bare node of the push taxiway.</summary>
    Node,
}

/// <summary>A point behind a stopped aircraft that <c>PUSHP</c> takes now, at the distance of the planned tow.</summary>
/// <param name="Label">How the simulation names the point: <c>BC</c>, <c>spot 23</c>, <c>node 1926</c>.</param>
/// <param name="Kind">What the point is.</param>
/// <param name="DistanceFt">How long the planned tow is, feet: what its reference point moves.</param>
/// <param name="Command">The finished command: <c>PUSHP A BC S</c>.</param>
/// <param name="Goal">The tow's goal, as the command plans it.</param>
/// <param name="EndFacingWord">The facing at the stop as a compass word, when it is not the one the aircraft starts with; else null.</param>
/// <param name="InClearanceOf">The other taxiways whose clearance the aircraft stops in, as the command's answer names them.</param>
public sealed record PushPastOffer(
    string Label,
    PushPastOfferKind Kind,
    double DistanceFt,
    string Command,
    TugGoal Goal,
    string? EndFacingWord,
    IReadOnlyList<string> InClearanceOf
);

/// <summary>The points behind a stopped aircraft that <c>PUSHP</c> takes now.</summary>
/// <param name="Taxiway">The taxiway the aircraft is pushed back along.</param>
/// <param name="FacingWord">The facing it keeps, as a compass word: <c>south</c>.</param>
/// <param name="Offers">The points, nearest first.</param>
public sealed record PushPastOffers(string Taxiway, string FacingWord, IReadOnlyList<PushPastOffer> Offers);
