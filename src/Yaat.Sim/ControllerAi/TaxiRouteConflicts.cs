using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.ControllerAi;

/// <summary>How a candidate taxi route meets another aircraft.</summary>
internal enum TaxiConflictKind
{
    /// <summary>Both drive the same pavement in opposite directions at overlapping times.</summary>
    HeadOn,

    /// <summary>The routes meet at a node about the same time, each from its own side.</summary>
    Junction,

    /// <summary>
    /// The other aircraft stands on the candidate's pavement with nothing saying when it moves: facing against it, or put there by a tug
    /// whichever way it faces.
    /// </summary>
    Occupied,
}

/// <summary>One other aircraft on the ground, as the route check sees it: the route still ahead of it, or where it stands.</summary>
internal sealed record GroundTraffic
{
    public required AircraftState Aircraft { get; init; }

    /// <summary>The route it drives or is about to drive; null when it stands with none.</summary>
    public required TaxiRoute? Route { get; init; }

    /// <summary>The core's entry this one was made from.</summary>
    public required RouteTraffic Entry { get; init; }

    /// <summary>The aircraft this traffic was looked up for, as the core sees it.</summary>
    public required AircraftPicture Asker { get; init; }
}

/// <summary>Where a candidate route meets one other aircraft.</summary>
/// <param name="Traffic">The other aircraft.</param>
/// <param name="Kind">How they meet.</param>
/// <param name="AlongFt">How far along the candidate the meeting begins, feet.</param>
internal sealed record TaxiConflict(AircraftState Traffic, TaxiConflictKind Kind, double AlongFt);

/// <summary>
/// Asks the core how a taxi route about to be issued meets what is left of every other ground aircraft's route
/// (<see cref="RouteConflicts"/>), and hands its answers back by aircraft and taxi route.
/// </summary>
internal static class TaxiRouteConflicts
{
    /// <summary>
    /// Every other aircraft on the ground of <paramref name="layout"/> that may be in the way, in ordinal callsign order
    /// (<see cref="RouteConflicts.TrafficFor"/>). An issued taxi is read from the memos now, so one issued earlier in the tick counts.
    /// </summary>
    /// <param name="scope">The rule evaluation, whose picture is asked.</param>
    /// <param name="asker">The aircraft a route is looked for.</param>
    /// <param name="layout">The ground layout the asker is on.</param>
    /// <exception cref="ArgumentException">The asker is not on that layout.</exception>
    public static IReadOnlyList<GroundTraffic> TrafficFor(AiRuleScope scope, AircraftState asker, AirportGroundLayout layout)
    {
        if (!ReferenceEquals(scope.Tick.LayoutFor(asker), layout))
        {
            throw new ArgumentException($"{asker.Callsign} is not on this layout of {layout.AirportId}; pass the one it is on", nameof(layout));
        }

        AircraftPicture askerRow = AskerOf(scope, asker);
        var byCallsign = scope.Tick.Snapshot.ToDictionary(aircraft => aircraft.Callsign, StringComparer.Ordinal);
        return
        [
            .. RouteConflicts
                .TrafficFor(scope.Picture, askerRow, id => scope.Memos.GetValueOrDefault(id)?.Memory.IssuedRoute)
                .Select(entry => TrafficOf(scope, askerRow, entry, byCallsign[entry.Aircraft.Id])),
        ];
    }

    /// <summary>
    /// Where <paramref name="candidate"/> meets <paramref name="traffic"/>: at most one conflict per aircraft, the nearest along the
    /// candidate first, then by callsign (<see cref="RouteConflicts.Find"/>).
    /// </summary>
    /// <param name="layout">The airport ground layout.</param>
    /// <param name="asker">The aircraft the candidate is for.</param>
    /// <param name="candidate">The route it would drive from where it stands; at least one segment.</param>
    /// <param name="traffic">The other aircraft (<see cref="TrafficFor"/>).</param>
    /// <param name="askerStartsInSeconds">When the asker starts to move, seconds from now.</param>
    public static IReadOnlyList<TaxiConflict> Find(
        AirportGroundLayout layout,
        AircraftState asker,
        TaxiRoute candidate,
        IReadOnlyList<GroundTraffic> traffic,
        double askerStartsInSeconds
    )
    {
        if (traffic.Count == 0)
        {
            return [];
        }

        IReadOnlyList<RouteConflict> conflicts = RouteConflicts.Find(
            traffic[0].Asker,
            RouteRows.CandidateOf(candidate, asker.Position, layout),
            [.. traffic.Select(entry => entry.Entry)],
            askerStartsInSeconds
        );
        return [.. conflicts.Select(conflict => new TaxiConflict(AircraftOf(traffic, conflict.AircraftId), KindOf(conflict.Kind), conflict.AlongFt))];
    }

    /// <summary>The asker's row of the picture, or one made for it alone when the tick's traffic does not list it.</summary>
    private static AircraftPicture AskerOf(AiRuleScope scope, AircraftState asker) =>
        scope.Picture.Aircraft.FirstOrDefault(aircraft => string.Equals(aircraft.Id, asker.Callsign, StringComparison.Ordinal))
        ?? PictureBuilder.AircraftOf(scope, asker, scope.NextPositions);

    private static GroundTraffic TrafficOf(AiRuleScope scope, AircraftPicture asker, RouteTraffic entry, AircraftState aircraft)
    {
        // The core hands back the picture's own route for the one it drives, and another for the one it was issued.
        bool isInstalled = (entry.Route is null) || ReferenceEquals(entry.Route, entry.Aircraft.Route);
        TaxiRoute? driven = (entry.Route is null) ? null : FollowingPhase.DrivenRouteOf(aircraft);
        return new GroundTraffic
        {
            Aircraft = aircraft,
            Route = isInstalled ? driven : scope.Memos[aircraft.Callsign].IssuedTaxi?.Route,
            Entry = entry,
            Asker = asker,
        };
    }

    private static AircraftState AircraftOf(IReadOnlyList<GroundTraffic> traffic, string callsign) =>
        traffic.First(entry => string.Equals(entry.Aircraft.Callsign, callsign, StringComparison.Ordinal)).Aircraft;

    private static TaxiConflictKind KindOf(RouteConflictKind kind) =>
        kind switch
        {
            RouteConflictKind.HeadOn => TaxiConflictKind.HeadOn,
            RouteConflictKind.Junction => TaxiConflictKind.Junction,
            RouteConflictKind.Occupied => TaxiConflictKind.Occupied,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a defined RouteConflictKind value"),
        };
}
