using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Routes;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>What AI Ground answers a taxi request with.</summary>
internal abstract record TaxiDecision
{
    /// <summary>Issue the taxi.</summary>
    /// <param name="Canonical">The command.</param>
    /// <param name="Route">The route its words resolve to.</param>
    /// <param name="Why">What to add to the rationale; empty for the first choice.</param>
    internal sealed record Clear(string Canonical, TaxiRoute Route, string Why) : TaxiDecision;

    /// <summary>Stand by: every route within the cost bound meets other traffic, or no route can be put into words.</summary>
    /// <param name="Said">The reason the crew hears, whose coded form the command carries.</param>
    /// <param name="Logged">The reason in the rationale, by callsign.</param>
    /// <param name="WaitsOn">The callsigns waited for; empty when it waits for no traffic.</param>
    /// <param name="NeverEnds">Why nothing the AI does ends the wait, the anomaly's detail; null for a wait that ends.</param>
    internal sealed record Hold(SaidReason Said, string Logged, IReadOnlySet<string> WaitsOn, string? NeverEnds) : TaxiDecision;

    /// <summary>
    /// Stand by for a held push whose reserved alley the first choice enters, as <see cref="ReservedTaxiHold"/> holds one the router's
    /// rough route enters. Reservations last one tick, so it is never remembered: the next pass judges it again.
    /// </summary>
    /// <param name="Reservation">The reservation.</param>
    internal sealed record Reserved(GroundReservation Reservation) : TaxiDecision;
}

/// <summary>A taxi request judged to wait, and what it was judged for: another first ask or destination is another request.</summary>
/// <param name="FirstRequestedAtSeconds">The request's first ask.</param>
/// <param name="To">Where it was to taxi.</param>
/// <param name="JudgedAtSeconds">When its routes were compared with the traffic.</param>
/// <param name="Decision">The standby decided.</param>
internal sealed record HeldTaxi(double FirstRequestedAtSeconds, TaxiDestination To, double JudgedAtSeconds, TaxiDecision.Hold Decision);

/// <summary>What came of answering a taxi request on one tick.</summary>
internal enum TaxiAnswerOutcome
{
    /// <summary>The taxi was issued.</summary>
    Issued,

    /// <summary>The request waits: for other traffic, or for a route that can be put into words.</summary>
    Held,

    /// <summary>Nothing could be said yet; a later tick tries again.</summary>
    NotSaid,
}

/// <summary>
/// Chooses the answer to a taxi request. Every taxi names its taxiways, as a controller says it: the router's route is put into words
/// (<see cref="TaxiInstruction.For"/>), and the route those words resolve to is the one compared with every other ground aircraft's
/// (<see cref="TaxiRouteConflicts"/>), remembered and issued. A route that meets another head-on, or runs into one stopped facing it,
/// is not issued: the crew gets a clear route when one costs little more, else a standby. A route into a stopped aircraft facing it
/// is issued in one case: all of them wait on the asker, none has a taxi request, and no reroute exists (<c>BreakCircle</c>). When no
/// route can be put into words, or its words enter an alley a held push has reserved, nothing is issued: the crew gets a standby.
/// </summary>
internal static class TaxiChooser
{
    private static readonly ILogger Log = SimLog.CreateLogger("TaxiChooser");

    /// <summary>A request that waits is judged again this long after its last judgement, seconds.</summary>
    public const double HeldRecheckSeconds = 5.0;

    /// <summary>A reroute costing at most this much more than the shortest route is taken, seconds.</summary>
    public const double RerouteMaxExtraSeconds = RerouteBounds.MaxExtraSeconds;

    /// <summary>A reroute costing at most this many times the shortest route is taken.</summary>
    public const double RerouteMaxFactor = RerouteBounds.MaxFactor;

    /// <summary>A reroute leaving more than this off the aircraft's heading turns it about, and is not taken, degrees.</summary>
    public const double AboutTurnDeg = 100.0;

    /// <summary>
    /// Answers <paramref name="ask"/> with a taxi to <paramref name="to"/>, or a standby said once per asking, as
    /// <see cref="ReservedTaxiHold"/> says its own. No route is computed on a tick that could not transmit the answer.
    /// </summary>
    /// <param name="scope">The rule evaluation.</param>
    /// <param name="ask">The request.</param>
    /// <param name="to">Where the aircraft is to taxi.</param>
    /// <param name="why">The rationale of a taxi to there.</param>
    public static TaxiAnswerOutcome Answer(AiRuleScope scope, TaxiAsk ask, TaxiDestination to, string why)
    {
        if (!IsReady(scope, ask))
        {
            // Too early to be sent: all TryAnswer would do now is keep the think clock running, and there is no command to name yet.
            ask.Memo.Observe(ask.Rule, scope.Now);
            return TaxiAnswerOutcome.NotSaid;
        }

        TaxiDecision decision = Decide(scope, ask, to);
        if (decision is TaxiDecision.Hold hold)
        {
            StandBy(scope, ask, hold);
            return TaxiAnswerOutcome.Held;
        }

        if (decision is TaxiDecision.Reserved reserved)
        {
            ReservedTaxiHold.StandBy(scope, ask, reserved.Reservation);
            return TaxiAnswerOutcome.Held;
        }

        var clear = (TaxiDecision.Clear)decision;
        string rationale = (clear.Why.Length == 0) ? why : $"{why}; {clear.Why}";
        if (!scope.TryAnswer(ask.Aircraft, ask.Memo, clear.Canonical, new AiIntent(ask.Rule, rationale), ask.Request))
        {
            return TaxiAnswerOutcome.NotSaid;
        }

        scope.Waits.Clear(ask.Rule, ask.Aircraft.Callsign);
        ask.Memo.EndlessWaitAskedAtSeconds = null;
        ask.Memo.IssuedTaxi = IssuedOf(clear.Route, to, scope, ask);
        return TaxiAnswerOutcome.Issued;
    }

    /// <summary>What to remember of an issued taxi; null when it has nothing to drive, the aircraft already standing where it goes.</summary>
    private static IssuedTaxi? IssuedOf(TaxiRoute route, TaxiDestination to, AiRuleScope scope, TaxiAsk ask) =>
        (route.Segments.Count == 0) ? null : new IssuedTaxi(route, to, scope.Now, ask.Aircraft.Ground.AssignedTaxiRoute);

    /// <summary>
    /// The standby last decided for this very request while <see cref="HeldRecheckSeconds"/> are not over, else a new judgement
    /// (<see cref="Choose"/>), remembered when it is a standby.
    /// </summary>
    private static TaxiDecision Decide(AiRuleScope scope, TaxiAsk ask, TaxiDestination to)
    {
        double askedAt = ask.Request.FirstRequestedAtSeconds;
        if (
            (ask.Memo.HeldTaxi is { } held)
            && (held.FirstRequestedAtSeconds == askedAt)
            && (held.To == to)
            && (scope.Now < held.JudgedAtSeconds + HeldRecheckSeconds)
        )
        {
            return held.Decision;
        }

        TaxiDecision decision = Choose(scope, ask, to);
        ask.Memo.HeldTaxi = (decision is TaxiDecision.Hold hold) ? new HeldTaxi(askedAt, to, scope.Now, hold) : null;
        return decision;
    }

    /// <summary>
    /// Records what the asker waits on and says so, once per asking. A wait that never ends by itself opens an anomaly saying why,
    /// which <see cref="UnansweredPilotRequestRule"/> keeps open until the request is answered.
    /// </summary>
    private static void StandBy(AiRuleScope scope, TaxiAsk ask, TaxiDecision.Hold hold)
    {
        scope.Waits.Set(ask.Rule, ask.Aircraft.Callsign, hold.WaitsOn);
        if (hold.NeverEnds is { } detail)
        {
            ask.Memo.EndlessWaitAskedAtSeconds = ask.Request.FirstRequestedAtSeconds;
            scope.Tick.Anomalies.Open(AiAnomalyKind.UnansweredPilotRequest, scope.Position.PositionId, ask.Aircraft.Callsign, scope.Now, detail);
        }

        if (ask.Request.ResponseState == PilotPendingRequestResponseState.None)
        {
            var standby = new AiIntent(ask.Rule, $"taxi requested; standby: {hold.Logged}");
            scope.TryStandBy(ask.Aircraft, ask.Memo, hold.Said, standby, ask.Request);
        }
    }

    private static bool IsReady(AiRuleScope scope, TaxiAsk ask) =>
        scope.Pacing.CanTransmit(scope.Now)
        && (scope.Now >= ask.Request.FirstRequestedAtSeconds + AiPacing.ThinkTimeSeconds(ask.Aircraft.Callsign, ask.Rule));

    /// <summary>
    /// The answer to <paramref name="ask"/> as the ground stands, by its first choice (<see cref="FirstChoice"/>): a standby when there is
    /// none or a held push has reserved an alley it enters, the first choice itself when it has nothing to drive, the aircraft already
    /// standing where it goes, else what the traffic leaves (<see cref="AgainstTraffic"/>).
    /// </summary>
    public static TaxiDecision Choose(AiRuleScope scope, TaxiAsk ask, TaxiDestination to)
    {
        AircraftState aircraft = ask.Aircraft;
        if ((scope.Tick.LayoutFor(aircraft) is not { } layout) || (FirstChoice(scope, aircraft, layout, to) is not { } first))
        {
            return NoRouteInWords(ask, to);
        }

        if (first.Resolved.Segments.Count == 0)
        {
            return new TaxiDecision.Clear(first.Canonical, first.Resolved, "");
        }

        if (ReservedTaxiHold.ReservationOn(scope, ask, first.Resolved) is { } reservation)
        {
            return new TaxiDecision.Reserved(reservation);
        }

        var check = new RouteCheck(scope, ask, layout, TaxiRouteConflicts.TrafficFor(scope, aircraft, layout));
        return AgainstTraffic(check, first, to);
    }

    /// <summary>
    /// The first choice when no traffic blocks it, else a clear reroute within the cost bound, else a standby; when the traffic waits,
    /// through any chain, on the asker, what breaks that circle (<see cref="BreakCircle"/>).
    /// </summary>
    private static TaxiDecision AgainstTraffic(RouteCheck check, ExplicitTaxi first, TaxiDestination to)
    {
        AircraftState aircraft = check.Aircraft;
        List<TaxiConflict> blockers = check.BlockersOf(first.Resolved);
        if (blockers.Count == 0)
        {
            return new TaxiDecision.Clear(first.Canonical, first.Resolved, "");
        }

        ExplicitTaxi? reroute = Reroute(check, new PlannedTaxi(first.Resolved, to), blockers);
        if ((reroute is not null) && IsWithinBounds(aircraft, first.Resolved, reroute.Resolved))
        {
            return new TaxiDecision.Clear(reroute.Canonical, reroute.Resolved, ClearOf(blockers));
        }

        var waitsOn = blockers.Select(blocker => blocker.Traffic.Callsign).ToHashSet(StringComparer.Ordinal);
        var hold = new TaxiDecision.Hold(Said(check, blockers), Logged(blockers), waitsOn, NeverEnds: null);
        if (!check.Scope.Waits.Reach(waitsOn, check.Scope.Tick.Snapshot).Contains(aircraft.Callsign))
        {
            return hold;
        }

        return (BreakCircle(check, first, reroute, blockers) is { } clear)
            ? clear
            : hold with
            {
                NeverEnds = $"{check.Ask.Request.Kind} request held in a circle of waits: {hold.Logged}",
            };
    }

    /// <summary>
    /// The router's route to <paramref name="to"/> put into words, with the route the words resolve to; null when the router finds no
    /// route or its words resolve to none that ends where it does. Words that only take a longer way are kept.
    /// </summary>
    private static ExplicitTaxi? FirstChoice(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiDestination to)
    {
        if (
            (TaxiInstruction.PreviewAuto(scope, aircraft, layout, to) is not { } preview)
            || (TaxiInstruction.For(scope, aircraft, layout, new PlannedTaxi(preview, to)) is not { } worded)
        )
        {
            return null;
        }

        if ((preview.Segments.Count > 0) && !IsWithinCost(aircraft, preview, worded.Resolved))
        {
            Log.WordsTakeALongerRoute(aircraft.Callsign, worded.Canonical, worded.Resolved.TotalDistanceFt, preview.TotalDistanceFt);
        }

        return worded;
    }

    /// <summary>The standby of a request with no route a controller could say; it waits on nobody.</summary>
    private static TaxiDecision.Hold NoRouteInWords(TaxiAsk ask, TaxiDestination to)
    {
        string logged = $"no taxi route in words to {to.Token}";
        return new TaxiDecision.Hold(
            WorkingOnRoute,
            logged,
            new HashSet<string>(StringComparer.Ordinal),
            NeverEnds: $"{ask.Request.Kind} request has {logged}"
        );
    }

    /// <summary>
    /// The answer when a blocker waits on the asker, by a request held for it or by yielding to it, so a standby would never end:
    /// the reroute whatever it costs and however it starts; else the first choice, when every blocker only stands in the way with no
    /// taxi request of its own to answer first and waits, itself, through some chain on the asker; else null, a circle nothing
    /// breaks.
    /// </summary>
    private static TaxiDecision.Clear? BreakCircle(RouteCheck check, ExplicitTaxi first, ExplicitTaxi? reroute, List<TaxiConflict> blockers)
    {
        if (reroute is not null)
        {
            return new TaxiDecision.Clear(reroute.Canonical, reroute.Resolved, $"{ClearOf(blockers)}; circle of waits");
        }

        bool standIdle = blockers.TrueForAll(blocker =>
            (blocker.Kind == TaxiConflictKind.Occupied) && !AsksToTaxi(blocker.Traffic) && WaitsOnAsker(check, blocker.Traffic)
        );
        return standIdle ? new TaxiDecision.Clear(first.Canonical, first.Resolved, "") : null;
    }

    private static bool WaitsOnAsker(RouteCheck check, AircraftState blocker) =>
        check
            .Scope.Waits.Reach(new HashSet<string>(StringComparer.Ordinal) { blocker.Callsign }, check.Scope.Tick.Snapshot)
            .Contains(check.Aircraft.Callsign);

    private static bool AsksToTaxi(AircraftState aircraft) => aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi };

    private static string ClearOf(List<TaxiConflict> blockers) =>
        $"rerouted clear of {string.Join(", ", blockers.Select(blocker => blocker.Traffic.Callsign))}";

    /// <summary>One asker's route check on one tick: its layout and the traffic every candidate is compared with.</summary>
    private sealed record RouteCheck(AiRuleScope Scope, TaxiAsk Ask, AirportGroundLayout Layout, IReadOnlyList<GroundTraffic> Traffic)
    {
        public AircraftState Aircraft => Ask.Aircraft;

        public AircraftCategory Category => AircraftCategorization.Categorize(Aircraft.AircraftType);

        public WakeTurbulenceData.WakeClass WakeClass => WakeTurbulenceData.WakeClassForType(Aircraft.AircraftType, Category);

        /// <summary>The conflicts that keep <paramref name="route"/> from being issued: a head-on, or a stopped aircraft facing it.</summary>
        public List<TaxiConflict> BlockersOf(TaxiRoute route) =>
            [
                .. TaxiRouteConflicts
                    .Find(Layout, Aircraft, route, Traffic, Scope.Tick.Scenario.CommandRunDelayMaxSeconds)
                    .Where(conflict => conflict.Kind is TaxiConflictKind.HeadOn or TaxiConflictKind.Occupied),
            ];

        /// <summary>The routes <paramref name="traffic"/> has ahead of it.</summary>
        public IEnumerable<GroundTraffic> RoutesOf(AircraftState traffic) =>
            Traffic.Where(entry => ReferenceEquals(entry.Aircraft, traffic) && (entry.Route is not null));
    }

    /// <summary>
    /// The cheapest route to where <paramref name="first"/> ends that never drives against a head-on blocker's route nor over the
    /// pavement a stopped one stands on, as an explicit clearance, whatever it costs; null when there is none, or it may not be
    /// issued (<see cref="IsIssuable"/>).
    /// </summary>
    private static ExplicitTaxi? Reroute(RouteCheck check, PlannedTaxi first, List<TaxiConflict> blockers)
    {
        var request = new NearestGoalRequest(
            new HashSet<int> { first.Route.Segments[^1].ToNodeId },
            null,
            null,
            ForbiddenMoves(check, first.Route, blockers)
        );
        GoalRoute? found = TaxiPathfinder.FindRouteToNearestGoal(
            check.Layout,
            first.Route.Segments[0].FromNodeId,
            check.Category,
            check.WakeClass,
            request
        );
        if (
            (found is null)
            || (TaxiInstruction.For(check.Scope, check.Aircraft, check.Layout, new PlannedTaxi(found.Route, first.Destination)) is not { } reroute)
        )
        {
            return null;
        }

        return IsIssuable(check, first.Route, reroute.Resolved) ? reroute : null;
    }

    private static HashSet<(int From, int To)> ForbiddenMoves(RouteCheck check, TaxiRoute candidate, List<TaxiConflict> blockers)
    {
        var forbidden = new HashSet<(int From, int To)>();
        foreach (TaxiConflict blocker in blockers)
        {
            if (blocker.Kind == TaxiConflictKind.Occupied)
            {
                TaxiRouteSegment under = candidate.Segments[TaxiRouteConflicts.NearestSegment(candidate, blocker.Traffic.Position).Index];
                forbidden.Add((under.FromNodeId, under.ToNodeId));
                forbidden.Add((under.ToNodeId, under.FromNodeId));
                continue;
            }

            IEnumerable<TaxiRouteSegment> ahead = check.RoutesOf(blocker.Traffic).SelectMany(entry => entry.Route!.Segments.Skip(entry.FromSegment));
            forbidden.UnionWith(ahead.Select(segment => (segment.ToNodeId, segment.FromNodeId)));
        }

        return forbidden;
    }

    /// <summary>
    /// Whether <paramref name="reroute"/> has segments, no blocker of its own, keeps to the airport's taxi flow
    /// (<see cref="KeepsTheFlow"/>) and enters no alley a held push has reserved, as the first route is checked
    /// (<see cref="ReservedTaxiHold"/>).
    /// </summary>
    private static bool IsIssuable(RouteCheck check, TaxiRoute first, TaxiRoute reroute) =>
        (reroute.Segments.Count > 0)
        && KeepsTheFlow(check, first, reroute)
        && (check.BlockersOf(reroute).Count == 0)
        && (ReservedTaxiHold.ReservationOn(check.Scope, check.Ask, reroute) is null);

    /// <summary>
    /// Whether <paramref name="reroute"/> drives no one-way lane against its direction and no avoided taxiway
    /// <paramref name="first"/> does not drive: the router relaxes both when the forbidden moves leave it nothing else.
    /// </summary>
    private static bool KeepsTheFlow(RouteCheck check, TaxiRoute first, TaxiRoute reroute)
    {
        IReadOnlySet<(int From, int To)> againstTheFlow = OneWayResolver.GetForbiddenMoves(check.Layout, check.WakeClass);
        if (reroute.Segments.Exists(segment => againstTheFlow.Contains((segment.FromNodeId, segment.ToNodeId))))
        {
            return false;
        }

        IReadOnlySet<string> avoided = check.Scope.Tick.NavDb.AirportSidecars.GetAvoidedTaxiways(check.Layout.AirportId);
        List<string> firstDrives = TaxiRouteFormatter.CleanTaxiwaySequence(first);
        return !TaxiRouteFormatter
            .CleanTaxiwaySequence(reroute)
            .Exists(name => avoided.Contains(name) && !firstDrives.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether <paramref name="reroute"/>'s taxi time is within either cost bound of <paramref name="shortest"/>'s and, for an
    /// aircraft off its stand, it does not start by turning about.
    /// </summary>
    private static bool IsWithinBounds(AircraftState aircraft, TaxiRoute shortest, TaxiRoute reroute)
    {
        if (!IsWithinCost(aircraft, shortest, reroute))
        {
            return false;
        }

        double leavesAt = reroute.Segments[0].Edge.DepartureBearing;
        return (aircraft.Phases?.CurrentPhase is AtParkingPhase)
            || (GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, leavesAt) <= AboutTurnDeg);
    }

    /// <summary>Whether <paramref name="route"/>'s taxi time is within either cost bound of <paramref name="shortest"/>'s.</summary>
    private static bool IsWithinCost(AircraftState aircraft, TaxiRoute shortest, TaxiRoute route)
    {
        double shortestSeconds = TaxiRouteConflicts.TaxiSeconds(aircraft, shortest);
        double maxSeconds = Math.Max(shortestSeconds + RerouteMaxExtraSeconds, shortestSeconds * RerouteMaxFactor);
        return TaxiRouteConflicts.TaxiSeconds(aircraft, route) <= maxSeconds;
    }

    /// <summary>The standby's reason when several aircraft block the route.</summary>
    internal static readonly SaidReason MultipleAircraft = SaidReason.Of("multiple aircraft on your route", new MultipleOnRoute());

    /// <summary>The standby's reason when no route can be put into words.</summary>
    internal static readonly SaidReason WorkingOnRoute = SaidReason.Of("working on your route", new WorkingOnRoute());

    private static SaidReason Said(RouteCheck check, List<TaxiConflict> blockers) =>
        (blockers.Count == 1)
            ? GroundTrafficSaid.Traffic(blockers[0].Traffic, check.Layout, check.RoutesOf(blockers[0].Traffic).Any())
            : MultipleAircraft;

    private static string Logged(List<TaxiConflict> blockers) =>
        string.Join(
            ", ",
            blockers.Select(blocker =>
                $"{blocker.Traffic.Callsign} {((blocker.Kind == TaxiConflictKind.HeadOn) ? "head-on" : "stopped")} on the route"
            )
        );
}

internal static partial class TaxiChooserLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: the route of {Canonical} is {WordedFt:F0} ft, the router's {RouterFt:F0} ft: over the reroute cost bound"
    )]
    internal static partial void WordsTakeALongerRoute(this ILogger logger, string callsign, string canonical, double wordedFt, double routerFt);
}
