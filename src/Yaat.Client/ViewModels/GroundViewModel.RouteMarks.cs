using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Views.Ground;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Client.ViewModels;

/// <summary>What a mark on a shown taxi route says about its bar.</summary>
public enum RouteMarkKind
{
    /// <summary>A planned stop that is not cleared.</summary>
    Stop,

    /// <summary>A bar the aircraft may pass.</summary>
    Approved,

    /// <summary>The departure bar with a line-up clearance stored.</summary>
    LineUp,

    /// <summary>The departure bar with a takeoff clearance stored.</summary>
    Takeoff,
}

/// <summary>One bar of a shown taxi route.</summary>
/// <param name="NodeId">The bar's ground-layout node.</param>
/// <param name="Place">Where the mark stands: where the nose stops, or the node.</param>
/// <param name="RouteBearingDeg">The way the route runs there, degrees true.</param>
/// <param name="Kind">What the mark says.</param>
/// <param name="Text">The tag beside the bar; null for an approved crossing, which has none.</param>
public sealed record RouteMark(int NodeId, LatLon Place, double RouteBearingDeg, RouteMarkKind Kind, string? Text);

/// <summary>A shown taxi route's marks in route order, and the color that keys them to it.</summary>
/// <param name="Color">The color the route is drawn in.</param>
/// <param name="IsPointedAt">Whether the pointer shows it: the hovered aircraft's route, or the one a menu row previews.</param>
/// <param name="Marks">Its marks; empty when it has no bar ahead.</param>
public sealed record MarkedRoute(SKColor Color, bool IsPointedAt, IReadOnlyList<RouteMark> Marks);

/// <summary>
/// The bars the server lists on a taxi route (<see cref="AircraftModel.TaxiHoldShorts"/>): what the overlay's rebuilt route takes from
/// them, and the marks drawn on every route shown.
/// </summary>
public partial class GroundViewModel
{
    /// <summary>The layout the marks stand on, with the room's active runways there, read once for all the routes of a refresh.</summary>
    private sealed record MarkedAirport(AirportGroundLayout Layout, IReadOnlyList<ActiveRunway> Active, HashSet<string> ActiveEnds);

    /// <summary>The marks of every taxi route shown, the pointed one first; null when none has any.</summary>
    [ObservableProperty]
    private IReadOnlyList<MarkedRoute>? _shownRouteMarks;

    /// <summary>The session's rule for crossing runways without a <c>CROSS</c>, read when the marks of a previewed route are made.</summary>
    public required Func<AutoCrossRunwayMode> SessionAutoCrossRunwayMode { get; init; }

    /// <summary>
    /// The route the pointed or focused menu row previews and the runways its command crosses, set and cleared as one; null for none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewRoute))]
    private RoutePreview? _routePreview;

    /// <summary>The route of <see cref="RoutePreview"/>, which the canvas draws.</summary>
    public TaxiRoute? PreviewRoute => RoutePreview?.Route;

    private void RefreshHoverRoute()
    {
        AircraftModel? ac = (_hoveredCallsign is { } callsign) ? _findAircraft?.Invoke(callsign) : null;
        HoverTaxiRoute = ac is null ? null : ResolveRemainingRoute(ac);
        RefreshRouteMarks();
    }

    partial void OnRoutePreviewChanged(RoutePreview? value) => RefreshRouteMarks();

    partial void OnScopePreviewChanged(ScopePreview? value) => RefreshRouteMarks();

    /// <summary>Makes the marks of every route shown again.</summary>
    internal void RefreshRouteMarks()
    {
        List<(ShownTaxiRouteEntry Entry, bool IsPointedAt)> shown = [.. RoutesOfAircraft()];
        if ((_domainLayout is not { } layout) || ((RoutePreview is null) && (shown.Count == 0)))
        {
            ShownRouteMarks = null;
            return;
        }

        IReadOnlyList<ActiveRunway> active = RoomActiveRunwaysAt(layout.AirportId, "Taxi route marks active runways");
        var airport = new MarkedAirport(layout, active, new(active.Select(runway => runway.Designator), StringComparer.OrdinalIgnoreCase));
        List<MarkedRoute> routes = [];
        if (RoutePreview is { } preview)
        {
            routes.Add(new MarkedRoute(GroundRenderer.PreviewRouteColor.WithAlpha(255), IsPointedAt: true, MarksOfPreview(airport, preview)));
        }

        // An aircraft shown more than once is marked on the first of its routes alone.
        foreach ((ShownTaxiRouteEntry entry, bool isPointedAt) in shown.DistinctBy(route => route.Entry.Callsign))
        {
            if (_findAircraft?.Invoke(entry.Callsign) is { } ac)
            {
                routes.Add(new MarkedRoute(entry.Color, isPointedAt, MarksOf(airport, entry.Route, ac)));
            }
        }

        ShownRouteMarks = routes.Exists(route => route.Marks.Count > 0) ? routes : null;
    }

    /// <summary>
    /// Every aircraft's route shown, in the color it is drawn in: the pointed menu row's two, then the hovered one, then the ones
    /// kept shown.
    /// </summary>
    private IEnumerable<(ShownTaxiRouteEntry Entry, bool IsPointedAt)> RoutesOfAircraft()
    {
        if (ScopePreview is { OwnCallsign: { } own, OwnRoute: { } ownRoute })
        {
            yield return (new ShownTaxiRouteEntry(own, ownRoute, GroundRenderer.PreviewRouteColor.WithAlpha(255)), true);
        }

        if (ScopePreview is { RingCallsign: { } target, TargetRoute: { } targetRoute })
        {
            yield return (new ShownTaxiRouteEntry(target, targetRoute, GroundRenderer.ScopeHighlightColor), true);
        }

        if ((_hoveredCallsign is { } hovered) && (HoverTaxiRoute is { } hoverRoute))
        {
            yield return (new ShownTaxiRouteEntry(hovered, hoverRoute, GroundRenderer.HoverRouteColor), true);
        }

        foreach (ShownTaxiRouteEntry entry in ShownTaxiRoutes ?? [])
        {
            yield return (entry, false);
        }
    }

    /// <summary>
    /// The marks on <paramref name="route"/>, <paramref name="ac"/>'s rebuilt route, from the bars the server lists for it. Under a
    /// Hold short of… row only the bars the route reaches are marked, and not the row's own: its box says it.
    /// </summary>
    private List<RouteMark> MarksOf(MarkedAirport airport, TaxiRoute route, AircraftModel ac)
    {
        List<RouteMark> marks = MarksAt(airport, route, ac.TaxiHoldShorts ?? [], ac);
        if ((ScopePreview is { BarPoint: { } boxed, OwnCallsign: { } own }) && (own == ac.Callsign))
        {
            HashSet<int> reached = [.. route.Segments.Select(segment => segment.FromNodeId), .. route.Segments.Select(segment => segment.ToNodeId)];
            marks.RemoveAll(mark => !reached.Contains(mark.NodeId) || (airport.Layout.Nodes.GetValueOrDefault(mark.NodeId)?.Position == boxed));
        }

        return marks;
    }

    /// <summary>
    /// The marks on a route a menu row previews, from its own hold shorts: nobody drives it, so no clearance is stored, and a
    /// crossing its row's command approves, or the simulation clears as the TAXI is given, is approved.
    /// </summary>
    private List<RouteMark> MarksOfPreview(MarkedAirport airport, RoutePreview preview) =>
        MarksAt(
            airport,
            preview.Route,
            [
                .. HoldsInRouteOrder(preview.Route)
                    .Where(hold =>
                        ReferenceEquals(hold, preview.Route.HoldAtStart()) || (preview.Route.BindingSegmentIndexAhead(hold) != int.MaxValue)
                    )
                    .Select(hold => new TaxiHoldShortDto(
                        hold.NodeId,
                        hold.TargetName,
                        hold.Reason.ToString(),
                        IsApproved(preview, hold, airport.Active),
                        HoldsAt: null
                    )),
            ],
            null
        );

    /// <summary>
    /// Whether the aircraft may pass <paramref name="hold"/> once the previewed row's command is given: the command crosses the runway,
    /// or the session's auto-cross clears it then (<see cref="TaxiRouteAutoCross.Apply"/>), never at the bar the route ends at. A runway
    /// the command holds short of stays a stop, but for the bars before the last when it crosses that runway too.
    /// </summary>
    private bool IsApproved(RoutePreview preview, HoldShortPoint hold, IReadOnlyList<ActiveRunway> active)
    {
        if (hold.IsCleared || (hold.Reason != HoldShortReason.RunwayCrossing))
        {
            return hold.IsCleared;
        }

        RunwayIdentifier? runway = hold.TargetName is { Length: > 0 } target ? RunwayIdentifier.Parse(target) : null;
        bool endsTheRoute = hold.NodeId == preview.Route.EndNodeId;
        bool heldShortOf = Names(preview.HoldShortRunways, runway);
        if (Names(preview.CrossedRunways, runway))
        {
            return !(heldShortOf && endsTheRoute);
        }

        return !heldShortOf && !endsTheRoute && IsAutoCrossed(hold, runway, active);
    }

    /// <summary>Whether the session's auto-cross clears <paramref name="hold"/> on <paramref name="runway"/> as a TAXI is given.</summary>
    private bool IsAutoCrossed(HoldShortPoint hold, RunwayIdentifier? runway, IReadOnlyList<ActiveRunway> active) =>
        !hold.EndsNoDestinationRoute && !hold.AwaitsTaxiClearance && TaxiRouteAutoCross.Covers(SessionAutoCrossRunwayMode(), runway, active);

    private static bool Names(IReadOnlyList<RunwayIdentifier> named, RunwayIdentifier? runway) =>
        (runway is { } bar) && named.Any(other => other.Overlaps(bar));

    private List<RouteMark> MarksAt(MarkedAirport airport, TaxiRoute route, IReadOnlyList<TaxiHoldShortDto> bars, AircraftModel? ac)
    {
        List<RouteMark> marks = [];
        if (route.Segments.Count == 0)
        {
            return marks;
        }

        TaxiHoldShortDto? departureBar = (ac is null) ? null : DepartureBar(bars, ac.AssignedRunway);
        foreach (TaxiHoldShortDto bar in bars)
        {
            if ((bar.HoldsAt ?? airport.Layout.Nodes.GetValueOrDefault(bar.NodeId)?.Position) is { } place)
            {
                (RouteMarkKind kind, string? text) = KindAndTag(airport, bar, place, ReferenceEquals(bar, departureBar) ? ac : null);
                marks.Add(new RouteMark(bar.NodeId, place, RouteBearingAt(route, bar.NodeId, place), kind, text));
            }
        }

        return marks;
    }

    /// <summary>
    /// What <paramref name="bar"/>'s mark says, and its tag; <paramref name="departing"/> is the aircraft whose departure bar it is.
    /// </summary>
    private (RouteMarkKind Kind, string? Text) KindAndTag(MarkedAirport airport, TaxiHoldShortDto bar, LatLon place, AircraftModel? departing)
    {
        (RouteMarkKind kind, string? lead) = KindOf(bar, departing?.DepartureClearanceStored);
        string? target = kind switch
        {
            RouteMarkKind.Approved => null,
            RouteMarkKind.Stop => StopName(airport, bar, place),
            _ => RunwayIdentifier.ToDisplayDesignator(departing!.AssignedRunway),
        };
        return (kind, (target is null) ? lead : $"{lead} {target}");
    }

    /// <summary>
    /// The bar a stored LUAW or CTO applies at, as the simulation picks it: the last destination-runway bar, else the last explicit
    /// hold short that is no spot, when it holds short of <paramref name="assignedRunway"/>. Null when there is none.
    /// </summary>
    private static TaxiHoldShortDto? DepartureBar(IReadOnlyList<TaxiHoldShortDto> bars, string assignedRunway)
    {
        if (bars.LastOrDefault(bar => bar.Reason == nameof(HoldShortReason.DestinationRunway)) is { } destination)
        {
            return destination;
        }

        TaxiHoldShortDto? last = bars.LastOrDefault(bar =>
            (bar.Reason == nameof(HoldShortReason.ExplicitHoldShort)) && !HoldShortTarget.IsSpotTargetName(bar.Target)
        );
        return
            (last?.Target is { } target)
            && (assignedRunway.Length > 0)
            && RunwayIdentifier.Parse(target).Overlaps(RunwayIdentifier.Parse(assignedRunway))
            ? last
            : null;
    }

    /// <summary>
    /// What <paramref name="bar"/>'s mark says, and the word its tag opens with; <paramref name="departureClearance"/> is the one
    /// stored at this bar.
    /// </summary>
    private static (RouteMarkKind Kind, string? Lead) KindOf(TaxiHoldShortDto bar, string? departureClearance)
    {
        if (!bar.Cleared)
        {
            return (RouteMarkKind.Stop, "HS");
        }

        return departureClearance switch
        {
            nameof(ClearanceType.LineUpAndWait) => (RouteMarkKind.LineUp, "LUAW"),
            nameof(ClearanceType.ClearedForTakeoff) => (RouteMarkKind.Takeoff, "CTO"),
            _ => (RouteMarkKind.Approved, null),
        };
    }

    /// <summary>
    /// What the aircraft holds short of at <paramref name="bar"/>, a runway by one end: as the Hold short of… ladder names it
    /// (<see cref="RunwayRowName"/>), and where the ladder names both, the end whose threshold is nearer.
    /// </summary>
    private string? StopName(MarkedAirport airport, TaxiHoldShortDto bar, LatLon place)
    {
        if ((bar.Target is not { } target) || !target.Contains('/'))
        {
            return (bar.Target is null) ? null : HoldShortTarget.Describe(bar.Target);
        }

        var runway = RunwayIdentifier.Parse(target);
        string name =
            (airport.Layout.Nodes.TryGetValue(bar.NodeId, out GroundNode? node) && IsHoldShortOf(node, runway))
                ? RunwayRowName(airport.Layout, runway, node, airport.ActiveEnds).Name
                : target;
        return name.Contains('/') ? RunwayCrossingEnd.SpokenFrom(place, target, airport.Layout, ActiveRunways.Empty) : name;
    }

    /// <summary>
    /// The way <paramref name="route"/> runs at <paramref name="place"/>, degrees true: along the leg nearest it among those up to the
    /// pass that holds at <paramref name="nodeId"/>, the last of them when two are as near; among all when none holds there.
    /// </summary>
    private static double RouteBearingAt(TaxiRoute route, int nodeId, LatLon place)
    {
        const double asNearFt = 0.5;
        int last = Enumerable.Range(0, route.Segments.Count).FirstOrDefault(i => EndsAtBar(route, i, nodeId), route.Segments.Count - 1);
        (double OffFt, double BearingDeg) best = (double.MaxValue, 0);
        for (int i = last; (i >= 0) && (best.OffFt > asNearFt); i--)
        {
            (double OffFt, double BearingDeg) leg = BearingAlong(route.Segments[i].Edge, place);
            if (leg.OffFt < best.OffFt - asNearFt)
            {
                best = leg;
            }
        }

        return best.BearingDeg;
    }

    private static bool EndsAtBar(TaxiRoute route, int segment, int nodeId) =>
        (route.Segments[segment].ToNodeId == nodeId) && !route.IsExitPass(segment);

    /// <summary>How far <paramref name="place"/> lies off <paramref name="leg"/>, and the way the leg runs at the point nearest it.</summary>
    private static (double OffFt, double BearingDeg) BearingAlong(DirectionalEdge leg, LatLon place)
    {
        if (leg.Edge is GroundArc arc)
        {
            const double stepFt = 3;
            (double alongFt, double offFt) = arc.Locate(leg.FromNode, place);
            double endFt = arc.Locate(leg.FromNode, leg.ToNode.Position).AlongFt;
            LatLon before = arc.PointAtFt(leg.FromNode, Math.Clamp(alongFt - stepFt, 0, endFt));
            LatLon after = arc.PointAtFt(leg.FromNode, Math.Clamp(alongFt + stepFt, 0, endFt));
            return (offFt, GeoMath.BearingTo(before, after));
        }

        List<LatLon> points = [.. ((leg.Edge as GroundEdge)?.IntermediatePoints ?? []).Select(p => new LatLon(p.Lat, p.Lon))];
        if (leg.Edge.Nodes[0].Id != leg.FromNodeId)
        {
            points.Reverse();
        }

        points = [leg.FromNode.Position, .. points, leg.ToNode.Position];
        return points
            .Zip(points.Skip(1), (from, to) => (OffFt: GeoMath.DistanceToSegmentFt(place, from, to), BearingDeg: GeoMath.BearingTo(from, to)))
            .Reverse()
            .MinBy(piece => piece.OffFt);
    }

    /// <summary>
    /// The route rebuilt from <paramref name="request"/>, ending where the simulation's route does
    /// (<see cref="AircraftModel.TaxiRouteEndNodeId"/>). The bars listed are not always the clearance's: one given later never cut the
    /// route, one the aircraft has passed is listed no more, and the assigned runway can be one the route only crosses. So the first
    /// reading that reaches the end is cut there: as sent, without the hold shorts, then both again without the runway. As sent,
    /// uncut, when none reaches it, or when the end is not on the client's map (a free-space leg's).
    /// </summary>
    private TaxiRoute? ResolveToTheEnd(AircraftModel ac, RemainingRouteRequest request)
    {
        TaxiRoute? asSent = ResolveFromAnyStart(ac, request);
        if ((ac.TaxiRouteEndNodeId is { } end) && request.Layout.Nodes.ContainsKey(end))
        {
            TaxiRoute? reaching =
                CutAtEnd(asSent, end)
                ?? OtherReadings(request)
                    .Select(reading => CutAtEnd(ResolveFromAnyStart(ac, reading), end))
                    .FirstOrDefault(route => route is not null);
            if (reaching is not null)
            {
                return reaching;
            }
        }

        return EndAtRouteHold(asSent, ParseRouteHoldTaxiway(ac.TaxiRoute));
    }

    private static IEnumerable<RemainingRouteRequest> OtherReadings(RemainingRouteRequest request)
    {
        ExplicitPathOptions sent = request.Options;
        bool hasHoldShorts = sent.ExplicitHoldShorts is { Count: > 0 };
        if (hasHoldShorts)
        {
            yield return request with
            {
                Options = sent with { ExplicitHoldShorts = null },
            };
        }

        if (sent.DestinationRunway is null)
        {
            yield break;
        }

        yield return request with
        {
            Options = sent with { DestinationRunway = null },
        };
        if (hasHoldShorts)
        {
            yield return request with
            {
                Options = sent with { DestinationRunway = null, ExplicitHoldShorts = null },
            };
        }
    }

    /// <summary><paramref name="route"/> cut at the node <paramref name="end"/>, or null when it does not reach it.</summary>
    private static TaxiRoute? CutAtEnd(TaxiRoute? route, int end)
    {
        if (route is not { Segments.Count: > 0 })
        {
            return null;
        }

        if (route.Segments[^1].ToNodeId == end)
        {
            return route;
        }

        TaxiRoute cut = route.TruncateAt(end);
        return ReferenceEquals(cut, route) ? null : cut;
    }

    /// <summary>
    /// The controller's own hold shorts ahead of <paramref name="ac"/>, cleared or not (a cleared one still shaped the route), as the
    /// pathfinder takes them from a clearance on <paramref name="routeTaxiways"/>.
    /// </summary>
    private static List<HoldShortTarget> ExplicitHoldShortsOf(AirportGroundLayout layout, AircraftModel ac, IReadOnlyList<string> routeTaxiways) =>
        [
            .. (ac.TaxiHoldShorts ?? [])
                .Where(bar => (bar.Reason == nameof(HoldShortReason.ExplicitHoldShort)) && (bar.Target is not null))
                .Select(bar => ExplicitHoldShort(layout, bar, routeTaxiways)),
        ];

    /// <summary>
    /// <paramref name="bar"/> as a clearance names it. The server sends the node and not how the clearance told its crossing from
    /// another (<c>HS C@J</c>), so the hold short is located on the route taxiway the node lies on: a bare target would bind the
    /// first crossing the route meets. A runway's bar carries both its ends ("28R/10L") and is named by one.
    /// </summary>
    private static HoldShortTarget ExplicitHoldShort(AirportGroundLayout layout, TaxiHoldShortDto bar, IReadOnlyList<string> routeTaxiways)
    {
        string name = bar.Target!;
        var target = HoldShortTarget.Parse(name.Contains('/') ? RunwayIdentifier.Parse(name).End1 : name);
        if (target.IsSpot || !layout.Nodes.TryGetValue(bar.NodeId, out GroundNode? node))
        {
            return target;
        }

        string? onTaxiway = routeTaxiways.FirstOrDefault(taxiway =>
            !string.Equals(taxiway, target.Target, StringComparison.OrdinalIgnoreCase) && node.Edges.Any(edge => edge.MatchesTaxiway(taxiway))
        );
        return target with { OnTaxiway = onTaxiway };
    }
}
