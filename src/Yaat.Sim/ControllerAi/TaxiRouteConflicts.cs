using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.ControllerAi;

/// <summary>How a candidate taxi route meets another aircraft.</summary>
internal enum TaxiConflictKind
{
    /// <summary>Both drive the same pavement in opposite directions at overlapping times.</summary>
    HeadOn,

    /// <summary>The routes meet at a node about the same time, each from its own side.</summary>
    Junction,

    /// <summary>The other aircraft stands on the candidate's pavement, facing against it, with nothing saying when it moves.</summary>
    Occupied,
}

/// <summary>One other aircraft on the ground, as the route check sees it: the route still ahead of it, or where it stands.</summary>
internal sealed record GroundTraffic
{
    public required AircraftState Aircraft { get; init; }

    /// <summary>The route it drives or is about to drive; null when it stands with none.</summary>
    public required TaxiRoute? Route { get; init; }

    /// <summary>The first segment still ahead: a passed segment never counts.</summary>
    public required int FromSegment { get; init; }

    /// <summary>When it moves along the route, seconds from now; null when nothing says.</summary>
    public required double? StartsInSeconds { get; init; }

    /// <summary>False for a clearance issued but not on the aircraft yet.</summary>
    public required bool IsInstalled { get; init; }
}

/// <summary>Where and when a candidate route meets one other aircraft.</summary>
/// <param name="Traffic">The other aircraft.</param>
/// <param name="Kind">How they meet.</param>
/// <param name="NodeId">The candidate's first node of the meeting.</param>
/// <param name="AlongFt">How far along the candidate that node lies, feet.</param>
/// <param name="AskerSeconds">When the asker reaches it, seconds from now.</param>
/// <param name="TrafficSeconds">When the traffic reaches the meeting, seconds from now; null when nothing says.</param>
internal sealed record TaxiConflict(
    AircraftState Traffic,
    TaxiConflictKind Kind,
    int NodeId,
    double AlongFt,
    double AskerSeconds,
    double? TrafficSeconds
);

/// <summary>
/// Compares a taxi route about to be issued with what is left of every other ground aircraft's route. Times are distance over the
/// category's taxi speed, with no allowance for corners.
/// </summary>
internal static class TaxiRouteConflicts
{
    /// <summary>Two aircraft reaching a junction within this many seconds of each other conflict there.</summary>
    public const double JunctionWindowSeconds = 60.0;

    /// <summary>Margin past the time the first aircraft needs to pull its own length clear of a junction, seconds.</summary>
    public const double JunctionClearMarginSeconds = 30.0;

    /// <summary>Two opposite passages of one stretch less than this many seconds apart overlap.</summary>
    public const double HeadOnMarginSeconds = 60.0;

    /// <summary>Opposing segments with less than this between them along the candidate are one stretch, feet.</summary>
    private const double StretchGapFt = 300.0;

    private const double FeetPerSecondPerKnot = 1.68781;

    /// <summary>A heading more than this off the candidate's direction faces against it, degrees.</summary>
    private const double FacingAgainstDeg = 90.0;

    /// <summary>
    /// Every other aircraft on the ground of <paramref name="layout"/>, in ordinal callsign order: one entry for the route it drives,
    /// one for a clearance AI Ground issued that it does not drive yet, or one with no route for an aircraft off its stand with
    /// neither. An aircraft ordered to wait for the asker gives only the entry with no route (none from its stand). An aircraft at its
    /// stand with nothing issued gives none, and neither does one using a runway (<see cref="UsesARunway"/>).
    /// </summary>
    public static IReadOnlyList<GroundTraffic> TrafficFor(AiRuleScope scope, AircraftState asker, AirportGroundLayout layout) =>
        [
            .. scope
                .Tick.Snapshot.Where(other =>
                    !string.Equals(other.Callsign, asker.Callsign, StringComparison.Ordinal)
                    && other.IsOnGround
                    && !UsesARunway(other)
                    && ReferenceEquals(scope.Tick.LayoutFor(other), layout)
                )
                .OrderBy(other => other.Callsign, StringComparer.Ordinal)
                .SelectMany(other => EntriesOf(scope, asker, other)),
        ];

    /// <summary>
    /// Where <paramref name="candidate"/> meets <paramref name="traffic"/>: at most one conflict per aircraft (a head-on before an
    /// occupied taxiway before a junction), the nearest along the candidate first, then by callsign.
    /// </summary>
    /// <param name="layout">The airport ground layout.</param>
    /// <param name="asker">The aircraft the candidate is for.</param>
    /// <param name="candidate">The route it would drive from where it stands.</param>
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
        var route = TimedRoute.OfCandidate(asker, candidate, askerStartsInSeconds);
        return
        [
            .. traffic
                .GroupBy(entry => entry.Aircraft.Callsign, StringComparer.Ordinal)
                .Select(entries =>
                    First(entries.Select(entry => HeadOn(route, entry)))
                    ?? First(entries.Select(entry => Occupied(layout, route, entry)))
                    ?? First(entries.Select(entry => Junction(route, entry)))
                )
                .OfType<TaxiConflict>()
                .OrderBy(conflict => conflict.AlongFt)
                .ThenBy(conflict => conflict.Traffic.Callsign, StringComparer.Ordinal),
        ];
    }

    /// <summary>How long <paramref name="aircraft"/> takes to drive <paramref name="route"/> from where it stands, seconds.</summary>
    public static double TaxiSeconds(AircraftState aircraft, TaxiRoute route)
    {
        var timed = TimedRoute.OfCandidate(aircraft, route, 0.0);
        return timed.SecondsAtFt(timed.StartFt(route.Segments.Count));
    }

    /// <summary>
    /// The index of the segment of <paramref name="route"/> nearest <paramref name="position"/>, the first on a tie, and its distance
    /// in feet.
    /// </summary>
    public static (int Index, double ClearanceFt) NearestSegment(TaxiRoute route, LatLon position) =>
        Enumerable
            .Range(0, route.Segments.Count)
            .Select(i => (Index: i, ClearanceFt: GroundConflictDetector.TrackClearanceFt([route.Segments[i].Edge], position)))
            .MinBy(near => near.ClearanceFt);

    private static TaxiConflict? First(IEnumerable<TaxiConflict?> conflicts) => conflicts.OfType<TaxiConflict>().MinBy(conflict => conflict.AlongFt);

    /// <summary>
    /// Whether the aircraft is on a runway to land, roll out, line up or take off, by its phase: the runway crossing's hold short
    /// keeps a taxier from it. One that has left the runway and stands on its exit is not.
    /// </summary>
    private static bool UsesARunway(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase
            is LandingPhase
                or HelicopterLandingPhase
                or TouchAndGoPhase
                or StopAndGoPhase
                or LowApproachPhase
                or LineUpPhase
                or LinedUpAndWaitingPhase
                or TakeoffPhase
                or RejectedTakeoffPhase
                or RunwayExitPhase { IsOnCenterline: true };

    /// <summary>Whether <paramref name="other"/> is under an order to wait for <paramref name="asker"/>, held or still deferred.</summary>
    private static bool IsOrderedToWaitFor(AircraftState other, AircraftState asker) =>
        string.Equals(other.Ground.Hold?.YieldTarget, asker.Callsign, StringComparison.Ordinal)
        || other.DeferredDispatches.Exists(deferral => string.Equals(deferral.GiveWayTarget, asker.Callsign, StringComparison.Ordinal));

    private static List<GroundTraffic> EntriesOf(AiRuleScope scope, AircraftState asker, AircraftState other)
    {
        bool parked = other.Phases?.CurrentPhase is AtParkingPhase;
        if (IsOrderedToWaitFor(other, asker))
        {
            // It stands where it is until the asker has passed, whatever it has to drive after that.
            return parked ? [] : [Entry(other, null, 0, null)];
        }

        GroundTraffic? issued = IssuedEntry(scope, other);
        if (parked && (issued is null))
        {
            return [];
        }

        List<GroundTraffic> entries = [.. new[] { DrivenEntry(other), issued }.OfType<GroundTraffic>()];
        return (entries.Count > 0) ? entries : [Entry(other, null, 0, null)];
    }

    private static GroundTraffic Entry(AircraftState aircraft, TaxiRoute? route, int fromSegment, double? startsInSeconds) =>
        new()
        {
            Aircraft = aircraft,
            Route = route,
            FromSegment = fromSegment,
            StartsInSeconds = startsInSeconds,
            IsInstalled = true,
        };

    private static GroundTraffic? DrivenEntry(AircraftState other)
    {
        if (FollowingPhase.DrivenRouteOf(other) is not { IsComplete: false } route)
        {
            return null;
        }

        bool stopped =
            (other.Ground.Hold is not null)
            || !string.IsNullOrEmpty(other.Ground.AutoYieldTarget)
            || (other.Phases?.CurrentPhase is HoldingShortPhase);
        return Entry(other, route, Math.Max(0, route.CurrentSegmentIndex), stopped ? null : 0.0);
    }

    /// <summary>
    /// The clearance AI Ground issued <paramref name="other"/> that it does not drive yet: the host has not reported on that very
    /// command, or the pilot's reaction or a condition still defers its AI-issued taxi. Null once neither stands, the memo then stale.
    /// </summary>
    private static GroundTraffic? IssuedEntry(AiRuleScope scope, AircraftState other)
    {
        if (!scope.Memos.TryGetValue(other.Callsign, out AiAircraftMemo? memo) || (memo.IssuedTaxi is not { } issued))
        {
            return null;
        }

        bool inFlight = (memo.InFlight is not null) && (memo.IssuedAtSeconds == issued.IssuedAtSeconds);
        DeferredDispatch? deferral = other.DeferredDispatches.Find(HoldsTaxi);
        if (!inFlight && (deferral is null))
        {
            return null;
        }

        double runsInSeconds = Math.Max(0.0, issued.IssuedAtSeconds + scope.Tick.Scenario.CommandRunDelayMaxSeconds - scope.Now);
        return Entry(other, issued.Route, 0, (deferral?.GiveWayTarget is null) ? runsInSeconds : null) with { IsInstalled = false };
    }

    private static bool HoldsTaxi(DeferredDispatch deferral) =>
        deferral.IsControllerAi
        && deferral.Payload.Blocks.Exists(block => block.Commands.Exists(command => command is TaxiCommand or TaxiAutoCommand));

    /// <summary>The first stretch the candidate and the traffic drive in opposite directions at overlapping times.</summary>
    private static TaxiConflict? HeadOn(TimedRoute asker, GroundTraffic entry)
    {
        if (TimedRoute.OfTraffic(entry) is not { } traffic)
        {
            return null;
        }

        foreach (Stretch stretch in StretchesOf(asker, OpposingSegments(asker, traffic)))
        {
            double alongFt = asker.StartFt(stretch.AskerFirst);
            double askerIn = asker.SecondsAtFt(alongFt);
            double askerOut = asker.SecondsAtFt(asker.StartFt(stretch.AskerLast + 1));
            double? trafficIn = traffic.SecondsAtStart(stretch.TrafficFirst);
            double? trafficOut = traffic.SecondsAtStart(stretch.TrafficLast + 1);
            if (Overlap((askerIn, askerOut), (trafficIn, trafficOut)))
            {
                int nodeId = asker.Route.Segments[stretch.AskerFirst].FromNodeId;
                return new TaxiConflict(entry.Aircraft, TaxiConflictKind.HeadOn, nodeId, alongFt, askerIn, trafficIn);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether two passages come within <see cref="HeadOnMarginSeconds"/> of each other; assumed when a time of the traffic's is
    /// unknown.
    /// </summary>
    private static bool Overlap((double In, double Out) asker, (double? In, double? Out) traffic) =>
        (traffic.In is not { } trafficIn)
        || (traffic.Out is not { } trafficOut)
        || ((asker.In < trafficOut + HeadOnMarginSeconds) && (trafficIn < asker.Out + HeadOnMarginSeconds));

    /// <summary>A run of pavement both drive, in opposite directions: its first and last segment on each route.</summary>
    private readonly record struct Stretch(int AskerFirst, int AskerLast, int TrafficFirst, int TrafficLast);

    /// <summary>The segments of the candidate the traffic drives the other way, each with the traffic's own segment, in candidate order.</summary>
    private static List<(int Asker, int Traffic)> OpposingSegments(TimedRoute asker, TimedRoute traffic)
    {
        var driven = new Dictionary<(int From, int To), int>();
        for (int j = traffic.First; j < traffic.Route.Segments.Count; j++)
        {
            TaxiRouteSegment segment = traffic.Route.Segments[j];
            driven.TryAdd((segment.FromNodeId, segment.ToNodeId), j);
        }

        var opposing = new List<(int Asker, int Traffic)>();
        for (int i = 0; i < asker.Route.Segments.Count; i++)
        {
            TaxiRouteSegment segment = asker.Route.Segments[i];
            if (driven.TryGetValue((segment.ToNodeId, segment.FromNodeId), out int j))
            {
                opposing.Add((i, j));
            }
        }

        return opposing;
    }

    private static List<Stretch> StretchesOf(TimedRoute asker, List<(int Asker, int Traffic)> opposing)
    {
        var stretches = new List<Stretch>();
        foreach ((int i, int j) in opposing)
        {
            if ((stretches.Count > 0) && (asker.StartFt(i) - asker.StartFt(stretches[^1].AskerLast + 1) < StretchGapFt))
            {
                Stretch open = stretches[^1];
                stretches[^1] = new Stretch(open.AskerFirst, i, Math.Min(open.TrafficFirst, j), Math.Max(open.TrafficLast, j));
                continue;
            }

            stretches.Add(new Stretch(i, i, j, j));
        }

        return stretches;
    }

    /// <summary>
    /// The traffic standing on the candidate's pavement with nothing saying when it moves, facing against it. One facing the
    /// candidate's way is a queue, and one on the ramp is not on the movement area; neither is a conflict.
    /// </summary>
    private static TaxiConflict? Occupied(AirportGroundLayout layout, TimedRoute asker, GroundTraffic entry)
    {
        AircraftState other = entry.Aircraft;
        if ((entry.Route is not null) && (entry.StartsInSeconds is not null))
        {
            return null;
        }

        (int index, double clearanceFt) = NearestSegment(asker.Route, other.Position);
        double halfSpansFt =
            (AircraftFootprint.ResolveWingspanFt(asker.Aircraft.AircraftType) + AircraftFootprint.ResolveWingspanFt(other.AircraftType)) / 2.0;
        TaxiRouteSegment nearest = asker.Route.Segments[index];
        double alongBearing = GeoMath.BearingTo(nearest.Edge.FromNode.Position, nearest.Edge.ToNode.Position);
        if (
            (clearanceFt >= halfSpansFt + GroundOutlineSweep.WingtipBufferFt)
            || (GeoMath.AbsBearingDifference(other.TrueHeading.Degrees, alongBearing) <= FacingAgainstDeg)
            || RampLaneReposition.StartsOffMovementArea(layout, other.Position, atParking: false, other.AircraftType)
        )
        {
            return null;
        }

        double alongFt = asker.StartFt(index);
        return new TaxiConflict(other, TaxiConflictKind.Occupied, nearest.FromNodeId, alongFt, asker.SecondsAtFt(alongFt), null);
    }

    /// <summary>The first node both pass at about the same time, each entering it from its own side, with no head-on there.</summary>
    private static TaxiConflict? Junction(TimedRoute asker, GroundTraffic entry)
    {
        if (TimedRoute.OfTraffic(entry) is not { } traffic)
        {
            return null;
        }

        HashSet<int> opposed =
        [
            .. OpposingSegments(asker, traffic)
                .Select(pair => asker.Route.Segments[pair.Asker])
                .SelectMany(segment => new[] { segment.FromNodeId, segment.ToNodeId }),
        ];
        var passes = new Dictionary<int, (int EnteredFrom, double? Seconds)>();
        for (int j = traffic.First; j < traffic.Route.Segments.Count; j++)
        {
            TaxiRouteSegment segment = traffic.Route.Segments[j];
            passes.TryAdd(segment.ToNodeId, (segment.FromNodeId, traffic.SecondsAtStart(j + 1)));
        }

        foreach (NodePass pass in asker.NodePasses().Where(pass => !opposed.Contains(pass.NodeId)))
        {
            double askerSeconds = asker.SecondsAtFt(pass.AlongFt);
            if (
                passes.TryGetValue(pass.NodeId, out (int EnteredFrom, double? Seconds) other)
                && (other.EnteredFrom != pass.EnteredFrom)
                && (other.Seconds is { } trafficSeconds)
                && MeetsAt(asker, askerSeconds, traffic, trafficSeconds)
            )
            {
                return new TaxiConflict(entry.Aircraft, TaxiConflictKind.Junction, pass.NodeId, pass.AlongFt, askerSeconds, trafficSeconds);
            }
        }

        return null;
    }

    private static bool MeetsAt(TimedRoute asker, double askerSeconds, TimedRoute traffic, double trafficSeconds)
    {
        TimedRoute first = (askerSeconds <= trafficSeconds) ? asker : traffic;
        double clearSeconds = AircraftLength.ResolveFt(first.Aircraft.AircraftType) / first.FeetPerSecond;
        return Math.Abs(askerSeconds - trafficSeconds) <= Math.Max(JunctionWindowSeconds, clearSeconds + JunctionClearMarginSeconds);
    }

    /// <summary>One node a route passes: the node it enters it from, and how far along the route it lies.</summary>
    private readonly record struct NodePass(int NodeId, int EnteredFrom, double AlongFt);

    /// <summary>A route from where its aircraft is now, with the distance and the time at each of its nodes.</summary>
    private sealed class TimedRoute
    {
        /// <summary>The distance to the end node of each segment from <see cref="First"/> on; zero for a passed one.</summary>
        private readonly double[] _endFt;

        /// <summary>When the aircraft starts, seconds from now; null when nothing says.</summary>
        private readonly double? _startsInSeconds;

        /// <summary>The segment ending at the first bar not cleared, or past the end when there is none.</summary>
        private readonly int _barSegment;

        private TimedRoute(AircraftState aircraft, TaxiRoute route, int first, double? startsInSeconds, bool stopsAtBars)
        {
            Aircraft = aircraft;
            Route = route;
            First = first;
            _startsInSeconds = startsInSeconds;
            FeetPerSecond = CategoryPerformance.TaxiSpeed(AircraftCategorization.Categorize(aircraft.AircraftType)) * FeetPerSecondPerKnot;
            _endFt = new double[route.Segments.Count];
            _barSegment = route.Segments.Count;
            double alongFt = 0.0;
            for (int i = first; i < route.Segments.Count; i++)
            {
                DirectionalEdge edge = route.Segments[i].Edge;
                double legNm = (i == first) ? GeoMath.DistanceNm(aircraft.Position, edge.ToNode.Position) : edge.DistanceNm;
                alongFt += legNm * GeoMath.FeetPerNm;
                _endFt[i] = alongFt;
            }

            if (stopsAtBars)
            {
                int bar = route.Segments.FindIndex(first, segment => route.GetHoldShortAt(segment.ToNodeId) is { IsCleared: false });
                _barSegment = (bar < 0) ? route.Segments.Count : bar;
            }
        }

        public AircraftState Aircraft { get; }

        public TaxiRoute Route { get; }

        /// <summary>The first segment still ahead of the aircraft.</summary>
        public int First { get; }

        public double FeetPerSecond { get; }

        /// <summary>The route the asker would drive, from its first segment, past every bar as if cleared across it.</summary>
        public static TimedRoute OfCandidate(AircraftState asker, TaxiRoute route, double startsInSeconds) =>
            new(asker, route, 0, startsInSeconds, stopsAtBars: false);

        /// <summary>What is left of the traffic's route; null when it stands with none.</summary>
        public static TimedRoute? OfTraffic(GroundTraffic entry) =>
            (entry.Route is { } route) ? new(entry.Aircraft, route, entry.FromSegment, entry.StartsInSeconds, stopsAtBars: true) : null;

        /// <summary>
        /// The distance to the node segment <paramref name="i"/> starts at (the segment count: the route's end), feet; zero for the one
        /// in progress.
        /// </summary>
        public double StartFt(int i) => (i <= First) ? 0.0 : _endFt[i - 1];

        /// <summary>The time at a distance along the route, seconds from now, for a route whose start is known.</summary>
        public double SecondsAtFt(double alongFt) => (_startsInSeconds ?? 0.0) + (alongFt / FeetPerSecond);

        /// <summary>
        /// The time at the node segment <paramref name="i"/> starts at; null when the start is unknown or an uncleared bar comes
        /// before it.
        /// </summary>
        public double? SecondsAtStart(int i) => ((_startsInSeconds is null) || (i - 1 > _barSegment)) ? null : SecondsAtFt(StartFt(i));

        /// <summary>
        /// Every node the route enters, in order, each fillet arc preceded by the corner it cuts: traffic straight through that
        /// intersection passes in front of the aircraft on the arc.
        /// </summary>
        public IEnumerable<NodePass> NodePasses()
        {
            for (int i = First; i < Route.Segments.Count; i++)
            {
                TaxiRouteSegment segment = Route.Segments[i];
                if ((segment.Edge.Edge is GroundArc arc) && (arc.Corner() is { } corner))
                {
                    LatLon from = (i == First) ? Aircraft.Position : segment.Edge.FromNode.Position;
                    double cornerFt = GeoMath.DistanceNm(from, corner.Node.Position) * GeoMath.FeetPerNm;
                    yield return new NodePass(corner.Node.Id, segment.FromNodeId, StartFt(i) + cornerFt);
                }

                yield return new NodePass(segment.ToNodeId, segment.FromNodeId, _endFt[i]);
            }
        }
    }
}
