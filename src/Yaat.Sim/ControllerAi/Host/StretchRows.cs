using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Coordination;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Where a taxi route comes to a borrowed stretch it runs.</summary>
/// <param name="Stretch">The stretch.</param>
/// <param name="HoldNode">The node an aircraft on the route holds at to stay off the stretch.</param>
/// <param name="HoldShortOf">The taxiway it is told to hold short of there.</param>
internal sealed record StretchEntry(BorrowedStretch Stretch, int HoldNode, string HoldShortOf);

/// <summary>A borrowed stretch on one airport map.</summary>
/// <param name="Known">The stretch as the facility's file gives it.</param>
/// <param name="Moves">Each move along it, both ways.</param>
/// <param name="FromNode">Where its taxiway meets the one that bounds it at one end.</param>
/// <param name="ToNode">Where its taxiway meets the one that bounds it at the other end.</param>
internal sealed record StretchOnMap(BorrowedStretch Known, IReadOnlySet<(int From, int To)> Moves, int FromNode, int ToNode)
{
    /// <summary>The nodes of the stretch, its two ends included, in order of number.</summary>
    public IReadOnlyList<int> Nodes { get; } = [.. Moves.Select(move => move.From).Distinct().Order()];
}

/// <summary>
/// The taxiway stretches Ground borrows (<see cref="FacilityOps.BorrowedStretches"/>) on an airport's map: which of them a taxi route runs
/// and where it holds short of one, and which belong to their owner now.
/// </summary>
internal static class StretchRows
{
    private static readonly ILogger Log = SimLog.CreateLogger("StretchRows");

    /// <summary>
    /// Each stretch on each layout instance: a re-downloaded map is a new layout and resolves again against its own node ids. Null for
    /// one that is not on the map, so that it is warned about once.
    /// </summary>
    private static readonly ConditionalWeakTable<AirportGroundLayout, ConcurrentDictionary<BorrowedStretch, Lazy<StretchOnMap?>>> Cache = [];

    /// <summary>The stretches of the airport, in the order of the facility's file; none for an airport with no facility knowledge.</summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <returns>The stretches.</returns>
    public static IReadOnlyList<BorrowedStretch> KnownAt(AirportGroundLayout layout) =>
        FacilityOpsDatabase.For(layout.AirportId)?.BorrowedStretches ?? [];

    /// <summary>
    /// Whether the stretch belongs to its owner now: one of the runway ends it is kept clear for is among the departure runways in use.
    /// While nothing decides the runways it does not.
    /// </summary>
    /// <param name="scope">The rule evaluation, whose runway in use is read.</param>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="stretch">The stretch.</param>
    /// <returns>True while Ground has to ask for it.</returns>
    public static bool IsBorrowed(AiRuleScope scope, AirportGroundLayout layout, BorrowedStretch stretch) =>
        (scope.Tick.RunwayInUse.For(layout.AirportId, scope.Tick, scope.Position.PositionId) is { } decision)
        && stretch.WhileDeparting.Exists(end => decision.DepartureRunways.Any(departing => AgainstFlowStretch.IsSameEnd(end, departing)));

    /// <summary>
    /// The stretches the route runs and can hold short of, in the order it comes to them. A route runs a stretch when it drives an edge of
    /// its taxiway between the two that bound it; one that only crosses the taxiway at an end does not. One that starts inside a stretch
    /// has no place short of it.
    /// </summary>
    /// <param name="layout">The ground the route is on.</param>
    /// <param name="route">The route, driven or not.</param>
    /// <param name="known">The stretches to look for.</param>
    /// <returns>Where it comes to each.</returns>
    public static IReadOnlyList<StretchEntry> EntriesOf(AirportGroundLayout layout, TaxiRoute route, IReadOnlyList<BorrowedStretch> known) =>
        [
            .. known
                .Select(stretch => OnMap(layout, stretch))
                .OfType<StretchOnMap>()
                .Select(stretch => (Stretch: stretch, First: FirstMoveOn(route, stretch)))
                .Where(run => run.First > 0)
                .OrderBy(run => run.First)
                .Select(run => EntryAt(layout, route, run.Stretch, run.First))
                .OfType<StretchEntry>(),
        ];

    /// <summary>The stretch on the map; null when it is not on it.</summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="stretch">The stretch.</param>
    /// <returns>Its moves and its ends.</returns>
    public static StretchOnMap? OnMap(AirportGroundLayout layout, BorrowedStretch stretch) =>
        Cache.GetOrCreateValue(layout).GetOrAdd(stretch, known => new Lazy<StretchOnMap?>(() => Resolve(layout, known))).Value;

    /// <summary>The aircraft's next stop, when that is an uncleared hold short of a stretch its route runs, whoever gave it.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground it is on.</param>
    /// <returns>Where the route comes to the stretch, and how far ahead that is; null when it stops somewhere else first, or nowhere.</returns>
    public static (StretchEntry Entry, double DistanceFt)? NextHold(AircraftState aircraft, AirportGroundLayout layout) =>
        (
            (KnownAt(layout) is { Count: > 0 } known)
            && (aircraft.Ground.AssignedTaxiRoute is { } route)
            && (TaxiRouteProgress.NextUnclearedTaxiwayHold(aircraft, layout) is { } hold)
            && (EntriesOf(layout, route, known).FirstOrDefault(entry => entry.HoldNode == hold.Point.NodeId) is { } entry)
        )
            ? (entry, hold.DistanceFt)
            : null;

    /// <summary>
    /// The aircraft's next stop, when that is an uncleared hold short of a stretch its route runs: whoever gave it while the stretch is
    /// borrowed, and once it is not any more only one Ground gave or asked about (<see cref="AiAircraftMemo.StretchHold"/>). It waits there
    /// also while it cannot be released (<see cref="IsFreeToGo"/>), so that its request is kept.
    /// </summary>
    /// <param name="scope">The tick, as the Ground position sees it.</param>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Null when it stops somewhere else first, or nowhere.</returns>
    public static StretchAsk? AskOf(AiRuleScope scope, AircraftState aircraft)
    {
        if ((scope.Tick.LayoutFor(aircraft) is not { } layout) || (NextHold(aircraft, layout) is not { } next))
        {
            return null;
        }

        (StretchEntry entry, double distanceFt) = next;
        bool borrowed = IsBorrowed(scope, layout, entry.Stretch);
        return (borrowed || IsGroundsOwn(scope, aircraft, entry.HoldNode))
            ? new StretchAsk
            {
                AircraftId = aircraft.Callsign,
                FieldId = NavigationDatabase.NormalizeAirport(layout.AirportId),
                HoldNode = entry.HoldNode,
                DistanceFt = distanceFt,
                Stretch = entry.Stretch.Name,
                IsBorrowed = borrowed,
                LocalStaffed = CabStaffing.LocalIsStaffed(scope, layout.AirportId),
            }
            : null;
    }

    /// <summary>
    /// Whether a bare RES would clear the hold short of a stretch the aircraft stops at next (<see cref="AskOf"/>) and do nothing else. To
    /// one told HOLD or GIVEWAY it would end that, and one the conflict detector has stopped short of the hold it would drive on.
    /// </summary>
    /// <param name="aircraft">An aircraft whose next stop is such a hold.</param>
    /// <returns>True when Ground may release it.</returns>
    public static bool IsFreeToGo(AircraftState aircraft) =>
        !aircraft.Ground.IsImmobile
        && (
            (aircraft.Phases?.CurrentPhase is HoldingShortPhase)
            || ((GroundCommandHandler.RouteABareResPreClearsOn(aircraft) is { } route) && ReferenceEquals(route, aircraft.Ground.AssignedTaxiRoute))
        );

    /// <summary>Whether Ground gave the hold at the node or asked about it, as far as it remembers.</summary>
    /// <param name="scope">The tick, as the Ground position sees it.</param>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="holdNode">The node of the hold.</param>
    /// <returns>False also after a rewind, which makes it forget.</returns>
    public static bool IsGroundsOwn(AiRuleScope scope, AircraftState aircraft, int holdNode) =>
        (scope.Memos.GetValueOrDefault(aircraft.Callsign)?.StretchHold is { } own)
        && (own.Node == holdNode)
        && ((own.On is null) || ReferenceEquals(own.On, aircraft.Ground.AssignedTaxiRoute));

    private static StretchOnMap? Resolve(AirportGroundLayout layout, BorrowedStretch stretch)
    {
        if (TaxiFlow.MovesBetween(layout, stretch.Taxiway, stretch.From, stretch.To) is not { Count: > 0 } moves)
        {
            Log.StretchIsNotOnTheMap(layout.AirportId, stretch.Name, stretch.Taxiway, stretch.From, stretch.To);
            return null;
        }

        HashSet<(int From, int To)> bothWays = [.. moves, .. moves.Select(move => (move.To, move.From))];
        return new StretchOnMap(stretch, bothWays, moves[0].From, moves[^1].To);
    }

    private static int FirstMoveOn(TaxiRoute route, StretchOnMap stretch) =>
        route.Segments.FindIndex(segment => stretch.Moves.Contains((segment.FromNodeId, segment.ToNodeId)));

    /// <summary>
    /// Where the route holds short of the stretch whose first move is its segment <paramref name="first"/>. Along the stretch's own
    /// taxiway it holds short of the one that bounds it; turning onto the taxiway, short of that. Null when it comes along the taxiway from
    /// inside the stretch.
    /// </summary>
    private static StretchEntry? EntryAt(AirportGroundLayout layout, TaxiRoute route, StretchOnMap stretch, int first)
    {
        IGroundEdge before = route.Segments[first - 1].Edge.Edge;
        string? target =
            ((before is GroundEdge) && before.MatchesTaxiway(stretch.Known.Taxiway))
                ? BoundAt(stretch, route.Segments[first].FromNodeId)
                : stretch.Known.Taxiway;
        return ((target is not null) && (HoldNodeBefore(layout, route, first, target) is { } node))
            ? new StretchEntry(stretch.Known, node, target)
            : null;
    }

    private static string? BoundAt(StretchOnMap stretch, int node) =>
        (node == stretch.FromNode) ? stretch.Known.From
        : (node == stretch.ToNode) ? stretch.Known.To
        : null;

    /// <summary>
    /// The first node on <paramref name="taxiway"/> along the one taxiway the route follows up to its segment <paramref name="first"/>:
    /// where the junction of the two begins, which may be a turn's node before their crossing. Null when the route starts past it.
    /// </summary>
    private static int? HoldNodeBefore(AirportGroundLayout layout, TaxiRoute route, int first, string taxiway)
    {
        int? node = null;
        string? along = null;
        for (int i = first - 1; i >= 0; i--)
        {
            // A turn's arc belongs to the junction it rounds, whatever its two names.
            if (route.Segments[i].Edge.Edge is GroundEdge straight)
            {
                along ??= straight.TaxiwayName;
                if (!straight.MatchesTaxiway(along))
                {
                    break;
                }
            }

            node = IsOn(layout, route.Segments[i].ToNodeId, taxiway) ? route.Segments[i].ToNodeId : node;
        }

        return node;
    }

    private static bool IsOn(AirportGroundLayout layout, int nodeId, string taxiway) =>
        layout.Nodes.TryGetValue(nodeId, out GroundNode? node) && node.Edges.Any(edge => edge.MatchesTaxiway(taxiway));
}

internal static partial class StretchRowsLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Borrowed stretch {Stretch} at {Airport}: {Taxiway} from {From} to {To} is not on the airport map; nobody holds short of it"
    )]
    internal static partial void StretchIsNotOnTheMap(this ILogger logger, string airport, string stretch, string taxiway, string from, string to);
}
