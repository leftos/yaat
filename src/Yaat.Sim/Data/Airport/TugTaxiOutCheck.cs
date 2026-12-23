using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Data.Airport;

/// <summary>What the taxi-out check judges a plan's push ends against, built once per plan.</summary>
/// <param name="Layout">The airport's ground layout.</param>
/// <param name="Footprint">The pushed aircraft's dimensions; they set its outline and its turn.</param>
/// <param name="Neighbours">The planner's parked neighbours; those at their stands are judged.</param>
/// <param name="Usual">The stand's usual taxi out, or null when it has none.</param>
/// <param name="StandName">The stand the push starts from, named in the debug log, or null.</param>
/// <param name="WhyNoUsual">Why the stand has no usual taxi out, or null when it has one.</param>
internal sealed record TaxiOutQuery(
    AirportGroundLayout Layout,
    AircraftFootprint Footprint,
    IReadOnlyList<TugParkedNeighbour> Neighbours,
    UsualTaxiOut? Usual,
    string? StandName,
    string? WhyNoUsual
)
{
    /// <summary>
    /// The first turn the navigator flies from each push end judged so far, so a plan resolves the route toward the usual taxi
    /// out once per end; null where it does not resolve.
    /// </summary>
    internal Dictionary<PushbackPose, FlownFirstTurn?> FlownTurns { get; } = [];
}

/// <summary>
/// Whether a bare push's end lets the aircraft taxi out past its parked neighbours: the first turn the taxi navigator flies
/// for a TAXI toward the stand's usual taxi out (<see cref="UsualTaxiOut"/>) from that end, its side and shape included
/// (<see cref="GroundNavigator.FirstTurnFrom"/> over <see cref="UsualRoute"/>), then the reversal it holds when it turns
/// about, sampled every <see cref="SampleDeg"/>. It clears when the aircraft's outline keeps every aircraft at its stand at the
/// pair's floor (<see cref="GroundOutlineSweep.FloorFt"/> of the pair's wingtip buffer, anchored to nothing) over the whole
/// turn; a turn the navigator does not lay clears. With no usual taxi out, no route toward it, a brake leg first or a hold for
/// want of room to turn about, the first turn onto the taxilane the push ends on is judged either way instead
/// (<see cref="EitherWayBlocker"/>). The planner prefers an end that clears, and notes the first blocker when none does
/// (<see cref="TugTaxiOutBlockedWarning"/>).
/// </summary>
internal static class TugTaxiOutCheck
{
    private static readonly ILogger Log = SimLog.CreateLogger("TugTaxiOutCheck");

    /// <summary>The step the turn is sampled at, degrees of sweep.</summary>
    internal const double SampleDeg = 5.0;

    /// <summary>
    /// The aircraft at its stand that blocks the taxi out from <paramref name="end"/>: null when there is no aircraft at its stand
    /// (no route is resolved then), or when the turn the navigator flies toward the usual taxi out keeps clear of every one;
    /// else the first one met on it. Judged either way (<see cref="EitherWayBlocker"/>) when that turn cannot be read.
    /// </summary>
    /// <param name="query">What the plan's ends are judged against.</param>
    /// <param name="end">Where the push ends.</param>
    /// <returns>The blocker, or null.</returns>
    internal static TugParkedNeighbour? FirstBlocker(TaxiOutQuery query, PushbackPose end)
    {
        List<TugParkedNeighbour> parked = [.. query.Neighbours.Where(n => n.AtStand)];
        if (parked.Count == 0)
        {
            return null;
        }

        if (UsableTurn(query, end, out string reason) is not { } flown)
        {
            Log.TaxiOutFromStandJudgingThe(query.StandName, reason);

            return EitherWayBlocker(query.Layout, end, query.Footprint, parked);
        }

        return FlownBlocker(query, end, flown, parked);
    }

    /// <summary>
    /// The first turn the navigator flies from <paramref name="end"/> toward the usual taxi out, when it can be judged: null, with
    /// <paramref name="reason"/> saying why, when there is no usual taxi out, no route toward it, a brake leg before the turn
    /// or a hold for want of room to turn about.
    /// </summary>
    private static FlownFirstTurn? UsableTurn(TaxiOutQuery query, PushbackPose end, out string reason)
    {
        if (query.Usual is not { } usual)
        {
            reason = query.WhyNoUsual ?? "no usual taxi out";
            return null;
        }

        FlownFirstTurn? flown = FlownTurn(query, usual, end);
        reason = flown switch
        {
            null => $"no taxi route toward {usual.Taxiway} along {usual.Lane}",
            { Brake: not null } => "the taxi would brake before turning about",
            { HeldUnable: true } => "the taxi would hold, unable to turn about",
            _ => string.Empty,
        };
        return (reason.Length == 0) ? flown : null;
    }

    /// <summary>
    /// The first turn the navigator flies from <paramref name="end"/> toward the usual taxi out, read once per end; null with
    /// no route.
    /// </summary>
    private static FlownFirstTurn? FlownTurn(TaxiOutQuery query, UsualTaxiOut usual, PushbackPose end)
    {
        if (query.FlownTurns.TryGetValue(end, out FlownFirstTurn? cached))
        {
            return cached;
        }

        FlownFirstTurn? flown = UsualRoute(query.Layout, end, query.Footprint, usual, query.Neighbours) is { } route
            ? GroundNavigator.FirstTurnFrom(
                route,
                new FirstTurnStart(end.Position, end.NoseTrueDeg, query.Footprint.TypeCode, query.Footprint.Category, query.Layout)
            )
            : null;
        query.FlownTurns[end] = flown;
        return flown;
    }

    /// <summary>
    /// The first aircraft at its stand met on the flown turn, then on the reversal it holds, in the order they are flown; null
    /// when neither is met or the navigator lays no turn.
    /// </summary>
    private static TugParkedNeighbour? FlownBlocker(TaxiOutQuery query, PushbackPose end, FlownFirstTurn flown, List<TugParkedNeighbour> parked)
    {
        var frame = new GroundOutlineFrame(end.Position);
        var moverSize = GroundOutlineSize.Of(query.Footprint, towedNoseFirst: false);
        PathPrimitiveSlowTurn?[] arcs = [flown.Turn, flown.PendingReversal];
        TugParkedNeighbour? blocker = arcs.OfType<PathPrimitiveSlowTurn>()
            .Select(arc => FirstOnArc(arc, frame, moverSize, parked))
            .FirstOrDefault(b => b is not null);
        LogFlownBlocker(query, end, flown, blocker);
        return blocker;
    }

    private static (string Taxiway, string Lane) UsualLogText(TaxiOutQuery query) =>
        (query.Usual?.Taxiway ?? "(null)", query.Usual?.Lane ?? "(null)");

    private static void LogFlownBlocker(TaxiOutQuery query, PushbackPose end, FlownFirstTurn flown, TugParkedNeighbour? blocker)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            (string taxiway, string lane) = UsualLogText(query);
            Log.TaxiOutFromNoseTowardAlong(
                end.Position.Lat,
                end.Position.Lon,
                end.NoseTrueDeg,
                taxiway,
                lane,
                Sense(flown.Turn),
                flown.Turn?.RadiusFt ?? 0.0,
                flown.Turn?.SweepDeg ?? 0.0,
                Reversal(flown.PendingReversal),
                blocker is null ? "clears" : $"blocked by {blocker.Describe()}"
            );
        }
    }

    /// <summary>A turn's side as the debug log names it: left, right, or no when none is laid.</summary>
    private static string Sense(PathPrimitiveSlowTurn? turn) => turn is null ? "no" : (turn.RightTurn ? "right" : "left");

    /// <summary>The held reversal as the debug log appends it: empty when there is none.</summary>
    private static string Reversal(PathPrimitiveSlowTurn? reversal) =>
        reversal is null
            ? string.Empty
            : FormattableString.Invariant($" then {Sense(reversal)} reversal r={reversal.RadiusFt:F0}ft sweep {reversal.SweepDeg:F0}");

    /// <summary>
    /// The aircraft at its stand that blocks the first turn onto the taxilane the push ends on (the nearest straight taxi edge)
    /// both ways: the slow turn on the main-gear radius onto each of its two directions. Null when either direction clears
    /// every one, or when there is no taxilane; else the first one met on the turn in the taxilane's own direction (its first
    /// node to its second).
    /// </summary>
    private static TugParkedNeighbour? EitherWayBlocker(
        AirportGroundLayout layout,
        PushbackPose end,
        AircraftFootprint footprint,
        List<TugParkedNeighbour> parked
    )
    {
        if (layout.FindNearestTaxiEdge(end.Position) is not { } lane)
        {
            return null;
        }

        double laneDeg = GeoMath.BearingTo(lane.Edge.Nodes[0].Position, lane.Edge.Nodes[1].Position);
        TugParkedNeighbour? first = null;
        double[] travelDegs = [laneDeg, (laneDeg + 180.0) % 360.0];
        foreach (double travelDeg in travelDegs)
        {
            TugParkedNeighbour? blocker = FirstInTurn(end, travelDeg, footprint, parked);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.TaxiOutFromNoseOntoToward(
                    end.Position.Lat,
                    end.Position.Lon,
                    end.NoseTrueDeg,
                    lane.Edge.TaxiwayName,
                    travelDeg,
                    blocker is null ? "clears" : $"blocked by {blocker.Describe()}"
                );
            }

            if (blocker is null)
            {
                return null;
            }

            first ??= blocker;
        }

        return first;
    }

    /// <summary>
    /// A stand-in for the route a TAXI toward <paramref name="usual"/>'s taxiway resolves from <paramref name="end"/>, built from the
    /// pieces the taxi handler also uses: from where the handler starts a taxi (mid-way along a taxi edge, the endpoint that lies
    /// toward the usual end along the lead-out lane's bearing; else the layout's taxi start pick,
    /// <see cref="AirportGroundLayout.FindTaxiStartNode"/>, against the parked neighbours as traffic), the explicit path onto the taxiway, with the
    /// free-space leg from where the aircraft stands prepended (<see cref="TaxiApproachLeg.Prepend"/>). Null when there is no start
    /// node or the path does not resolve.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="end">Where the push ends.</param>
    /// <param name="footprint">The pushed aircraft's dimensions.</param>
    /// <param name="usual">The stand's usual taxi out.</param>
    /// <param name="neighbours">The planner's parked neighbours; the taxi start pick keeps its free-space leg clear of them.</param>
    /// <returns>The route, or null.</returns>
    internal static TaxiRoute? UsualRoute(
        AirportGroundLayout layout,
        PushbackPose end,
        AircraftFootprint footprint,
        UsualTaxiOut usual,
        IReadOnlyList<TugParkedNeighbour> neighbours
    )
    {
        if (StartNode(layout, end, footprint, usual, neighbours) is not { } startNode)
        {
            return null;
        }

        TaxiRoute? route = TaxiPathfinder.ResolveExplicitPathDetailed(
            layout,
            startNode.Id,
            [usual.Taxiway],
            out PathfindingFailure? failure,
            new ExplicitPathOptions
            {
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = footprint.LengthFt,
                StartHeadingTrue = end.NoseTrueDeg,
                StartPose = StartPose.Of(end.Position, end.NoseTrueDeg, footprint.TypeCode),
            },
            footprint.Category,
            WakeTurbulenceData.WakeClassForType(footprint.TypeCode, footprint.Category)
        );
        if (route is null)
        {
            Log.TaxiOutRouteFromNodeVia(startNode.Id, usual.Taxiway, failure);

            return null;
        }

        return TaxiApproachLeg.Prepend(layout, end.Position, new TrueHeading(end.NoseTrueDeg), route, footprint.LengthFt);
    }

    /// <summary>
    /// Where the handler starts a TAXI from a held pose: mid-way along a taxi edge, its endpoint toward the usual end; else the
    /// layout's pick with the arguments the handler passes (GroundCommandHandler's ResolveFromFirstRoutableStart, its first
    /// candidate), the traffic being the parked neighbours (<see cref="AsCandidate"/>) and the start rule of an aircraft not on its
    /// rollout and assigned no runway.
    /// </summary>
    private static GroundNode? StartNode(
        AirportGroundLayout layout,
        PushbackPose end,
        AircraftFootprint footprint,
        UsualTaxiOut usual,
        IReadOnlyList<TugParkedNeighbour> neighbours
    )
    {
        if (layout.FindMidEdgeTaxiStart(end.Position) is { } occupied)
        {
            return EndpointToward(occupied, usual.BearingTrueDeg);
        }

        var traffic = new TaxiStartTraffic
        {
            Callsign = "TAXIOUT-CHECK",
            AircraftType = footprint.TypeCode,
            OtherGroundAircraft = [.. neighbours.Select(AsCandidate)],
        };
        return layout.FindTaxiStartNode(end.Position, new TrueHeading(end.NoseTrueDeg), traffic, RunwayTaxiStart.Of("Holding After Pushback", null));
    }

    /// <summary>
    /// A parked neighbour as the taxi start pick reads traffic: at rest, in the phase of an aircraft at its stand, or holding
    /// after its own push when it is not at its stand, so the pick reads it as parked or held.
    /// </summary>
    private static NeighbourCandidate AsCandidate(TugParkedNeighbour neighbour) =>
        new()
        {
            Callsign = neighbour.Callsign,
            Position = neighbour.Position,
            TrueHeadingDeg = neighbour.TrueHeadingDeg,
            AircraftType = neighbour.Footprint.TypeCode,
            StandName = neighbour.StandName,
            IsImmobile = false,
            PhaseName = neighbour.AtStand ? "At Parking" : "Holding After Pushback",
            GroundSpeedKts = 0.0,
            TargetSpeedKts = null,
        };

    /// <summary>
    /// The endpoint of <paramref name="edge"/> whose bearing from the other endpoint lies within 90° of
    /// <paramref name="bearingDeg"/>.
    /// </summary>
    private static GroundNode EndpointToward(GroundEdge edge, double bearingDeg)
    {
        double towardSecondDeg = GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[1].Position);
        double offDeg = Math.Abs(((towardSecondDeg - bearingDeg + 540.0) % 360.0) - 180.0);
        return (offDeg <= 90.0) ? edge.Nodes[1] : edge.Nodes[0];
    }

    /// <summary>
    /// The first aircraft at its stand the outline comes inside the pair's floor of over the slow turn on the main-gear radius
    /// from <paramref name="end"/> onto <paramref name="travelDeg"/>; null when none.
    /// </summary>
    private static TugParkedNeighbour? FirstInTurn(PushbackPose end, double travelDeg, AircraftFootprint footprint, List<TugParkedNeighbour> parked)
    {
        double radiusFt = CategoryPerformance.MainGearTurnRadiusFt(footprint.Category, footprint.TypeCode);
        PathPrimitiveSlowTurn turn = PathPrimitiveBuilder.SlowTurn(
            end.Position.Lat,
            end.Position.Lon,
            end.NoseTrueDeg,
            travelDeg,
            radiusFt,
            CategoryPerformance.ArcSpeedForRadiusKts(footprint.Category, radiusFt),
            toNodeId: 0
        );
        return FirstOnArc(turn, new GroundOutlineFrame(end.Position), GroundOutlineSize.Of(footprint, towedNoseFirst: false), parked);
    }

    /// <summary>
    /// The first aircraft at its stand the outline comes inside the pair's floor of over <paramref name="arc"/>, sampled every
    /// <see cref="SampleDeg"/>, the first callsign in <paramref name="parked"/>'s order when two are met at once; null when none.
    /// </summary>
    private static TugParkedNeighbour? FirstOnArc(
        PathPrimitiveSlowTurn arc,
        GroundOutlineFrame frame,
        GroundOutlineSize mover,
        List<TugParkedNeighbour> parked
    )
    {
        int steps = (int)Math.Ceiling(arc.SweepDeg / SampleDeg);
        for (int step = 0; step <= steps; step++)
        {
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(arc, Math.Min(step * SampleDeg, arc.SweepDeg));
            var outline = GroundOutline.At(frame.ToLocal(position), headingDeg, mover);
            if (parked.Find(n => IsInsideFloor(outline, mover, frame, n)) is { } blocker)
            {
                return blocker;
            }
        }

        return null;
    }

    /// <summary>Whether one pose of the turn comes inside the pair's floor of a neighbour's outline.</summary>
    private static bool IsInsideFloor(GroundOutline outline, GroundOutlineSize moverSize, GroundOutlineFrame frame, TugParkedNeighbour neighbour)
    {
        var neighbourSize = GroundOutlineSize.Of(neighbour.Footprint, towedNoseFirst: neighbour.TowedNoseFirst);
        double bufferFt = GroundOutlineSweep.PairWingtipBufferFt(moverSize.DesignGroup, neighbourSize.DesignGroup);
        double clearanceFt = GroundOutline.Clearance(
            outline,
            GroundOutline.At(frame.ToLocal(neighbour.Position), neighbour.TrueHeadingDeg, neighbourSize)
        );
        return clearanceFt < GroundOutlineSweep.FloorFt(bufferFt, bufferFt);
    }
}

internal static partial class TugTaxiOutCheckLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Taxi out from stand {Stand}: {Reason}; judging the first turn onto the taxilane either way")]
    internal static partial void TaxiOutFromStandJudgingThe(this ILogger logger, string? stand, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Taxi out from {Lat:F6},{Lon:F6} nose {NoseDeg:F0} onto {Lane} toward {TravelDeg:F0}: {Result}")]
    internal static partial void TaxiOutFromNoseOntoToward(
        this ILogger logger,
        double lat,
        double lon,
        double noseDeg,
        string lane,
        double travelDeg,
        string result
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "Taxi out route from node {Node} via {Taxiway} does not resolve: {Failure}")]
    internal static partial void TaxiOutRouteFromNodeVia(this ILogger logger, int node, string taxiway, PathfindingFailure? failure);

    // Ten placeholders: the generator's own formatting struct prints null as "", so the maybe-null parts come pre-formatted.
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Taxi out from {Lat:F6},{Lon:F6} nose {NoseDeg:F0} toward {Taxiway} along {Lane}: "
            + "flown {Sense} turn r={RadiusFt:F0}ft sweep {SweepDeg:F0}{Reversal}: {Result}"
    )]
    internal static partial void TaxiOutFromNoseTowardAlong(
        this ILogger logger,
        double lat,
        double lon,
        double noseDeg,
        string taxiway,
        string lane,
        string sense,
        double radiusFt,
        double sweepDeg,
        string reversal,
        string result
    );
}
