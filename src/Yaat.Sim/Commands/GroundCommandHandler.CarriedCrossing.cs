using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>What a new taxi route keeps cleared of the runway the aircraft is at, on or crossing when the TAXI is given.</summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// Clears on <paramref name="route"/> what the aircraft already has of the runway it is at (<see cref="CarriedCrossing"/>): the bar
    /// it leaves the runway by, the crossing it is making, or the crossing whose bar it holds short of. The last only when
    /// <paramref name="clearsHeldCrossing"/> says the TAXI clears it (<see cref="TaxiDispatch.ClearsHeldCrossing"/>) or a CROSS given
    /// with it does (<see cref="TaxiDispatch.CrossGivenWithTaxi"/>): a CROSS in an earlier transmission lapses with the TAXI.
    /// A bar the route leaves by and comes back over later stays uncleared, since it does not hold the aircraft on the way out
    /// (<see cref="TaxiRoute.IsExitPass"/>). Returns the crossing the response and the
    /// readback state or, for a bar the aircraft leaves by on the side of the runway it is on, that bar in its place, unread (AIM
    /// 4-3-21). The crossing can also be returned with no bar cleared: it is under way and the new route has no hold short there
    /// (<see cref="CrossingLabelWithNoHoldShort"/>). The carried bar itself, stated or not, comes last. All null when nothing is carried.
    /// </summary>
    private static (string? ImplicitCrossLabel, HoldShortPoint? LeftRunwayBar, HoldShortPoint? CarriedBar) CarryPriorRunwayCrossing(
        AircraftState aircraft,
        AirportGroundLayout groundLayout,
        TaxiRoute route,
        bool clearsHeldCrossing
    )
    {
        string? priorRwy = PriorRunwayOf(aircraft, groundLayout, clearsHeldCrossing);
        BindLahsoHoldCrossing(aircraft, route);
        if (priorRwy is null)
        {
            return (null, null, null);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiRunwayCrossingCarriedOverTo(aircraft.Callsign, priorRwy, aircraft.Phases?.CurrentPhase?.GetType().Name ?? "none");
        }

        if (CarriedCrossing(route, groundLayout, aircraft, priorRwy) is not { TargetName: { Length: > 0 } crossingRwy } carried)
        {
            return (CrossingLabelWithNoHoldShort(route, groundLayout, aircraft, priorRwy), null, null);
        }

        // A bar the route leaves by and comes back over is not cleared: the hold is the later crossing's.
        if (!ComesBackOverFirstBar(route, groundLayout, priorRwy))
        {
            carried.IsCleared = true;
            Log.TryTaxiImplicitCrossOfAtNode(aircraft.Callsign, crossingRwy, carried.NodeId, priorRwy);
        }

        return GoesOverRunway(route, groundLayout, aircraft, priorRwy) ? (crossingRwy, null, carried) : (null, carried, carried);
    }

    /// <summary>Whether a TAXI clears the crossing the aircraft holds short of (<see cref="TaxiDispatch.ClearsHeldCrossing"/>).</summary>
    internal static bool TaxiClearsHeldCrossing(bool isSoloRoom, bool isControllerAi) => !isSoloRoom && !isControllerAi;

    /// <summary>
    /// The runway a TAXI names when <paramref name="route"/> has no hold short to carry for it: the one the aircraft is crossing now.
    /// Null when the route enters that runway at the first bar of it that it meets, which is a crossing of its own, when it has a hold
    /// short of any kind at that bar, which speaks for itself, and when the aircraft is not crossing.
    /// </summary>
    internal static string? CrossingLabelWithNoHoldShort(TaxiRoute route, AirportGroundLayout layout, AircraftState aircraft, string priorRwy) =>
        (IsCrossingNow(aircraft, layout) && SaysNothingAtFirstBar(route, layout, priorRwy)) ? priorRwy : null;

    private static bool SaysNothingAtFirstBar(TaxiRoute route, AirportGroundLayout layout, string runway) =>
        (FirstBarOf(route, layout, runway) is not { } first)
        || (!first.IsEntry && !route.HoldShortPoints.Exists(hold => hold.NodeId == first.NodeId));

    /// <summary>
    /// Whether the aircraft is crossing a runway, as against getting clear of one it was on: it crosses from a near bar, or its taxi
    /// started on the other side of the runway from the bar it leaves by.
    /// </summary>
    private static bool IsCrossingNow(AircraftState aircraft, AirportGroundLayout layout) =>
        aircraft.Phases?.CurrentPhase switch
        {
            CrossingRunwayPhase => true,
            TaxiingPhase => (TaxiingPhase.CrossingUnderwayRunway(aircraft, layout) is { } underway)
                && ((underway.CrossingBarNodeId is not null) || (underway.FarSideExitNodeId is not null)),
            _ => false,
        };

    /// <summary>
    /// Whether the way to and past the first bar of <paramref name="priorRwy"/> goes over that runway: the route enters the runway
    /// there, the aircraft is crossing it already, or it is on the other side of it from the bar it leaves by.
    /// </summary>
    private static bool GoesOverRunway(TaxiRoute route, AirportGroundLayout layout, AircraftState aircraft, string priorRwy) =>
        (FirstBarOf(route, layout, priorRwy) is not { LeavesStartRunway: true } leaving)
        || IsCrossingTo(aircraft, layout, leaving.NodeId)
        || RouteRunwayBars.IsAcrossRunwayFrom(layout, layout.Nodes[leaving.NodeId], aircraft.Position);

    /// <summary>
    /// Whether the aircraft is already crossing the runway it leaves by <paramref name="leavingBarNodeId"/>: it crosses from a near bar,
    /// or its taxi started on the other side of the runway from that bar.
    /// </summary>
    private static bool IsCrossingTo(AircraftState aircraft, AirportGroundLayout layout, int leavingBarNodeId) =>
        aircraft.Phases?.CurrentPhase switch
        {
            CrossingRunwayPhase => true,
            TaxiingPhase => (TaxiingPhase.CrossingUnderwayRunway(aircraft, layout) is { } underway)
                && ((underway.CrossingBarNodeId is not null) || (underway.FarSideExitNodeId == leavingBarNodeId)),
            _ => false,
        };

    /// <summary>
    /// The runway the aircraft holds short of when the TAXI clears the crossing, is crossing with its nose past the entry marking, is
    /// exiting, or stands on; null when it is at none.
    /// </summary>
    private static string? PriorRunwayOf(AircraftState aircraft, AirportGroundLayout groundLayout, bool clearsHeldCrossing) =>
        aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase hold => HeldRunwayOf(hold, clearsHeldCrossing),
            CrossingRunwayPhase crossing => RunwayBeingCrossed(crossing, aircraft, groundLayout),
            TaxiingPhase => TaxiingPhase.CrossingUnderwayRunway(aircraft, groundLayout)?.RunwayId,
            RunwayExitPhase exit => NameOrNull(exit.RunwayId),
            HoldingAfterExitPhase afterExit => NameOrNull(afterExit.RunwayId),
            RunwayHoldingPhase or HoldingInPositionPhase => RunwayStoodOn(aircraft, groundLayout),
            _ => null,
        };

    private static string? HeldRunwayOf(HoldingShortPhase hold, bool clearsHeldCrossing) =>
        clearsHeldCrossing ? NameOrNull(hold.HoldShort.TargetName) : null;

    private static string? RunwayBeingCrossed(CrossingRunwayPhase crossing, AircraftState aircraft, AirportGroundLayout groundLayout) =>
        (crossing.NosePastNearMarkingFt(aircraft, groundLayout) > 0.0) ? NameOrNull(crossing.RunwayId) : null;

    private static string? RunwayStoodOn(AircraftState aircraft, AirportGroundLayout groundLayout) =>
        (NameOrNull(StandingRunwayOf(aircraft)) is { } standing) && TaxiPathfinder.IsOnRunwayPavement(groundLayout, aircraft.Position, standing)
            ? standing
            : null;

    private static string? NameOrNull(string? runway) => string.IsNullOrEmpty(runway) ? null : runway;

    /// <summary>
    /// Whether one of <paramref name="crossed"/>, the runways a CROSS earlier in the same transmission named, is the one
    /// <paramref name="aircraft"/> is held short of, at a runway bar or after a LAHSO stop (<see cref="TaxiDispatch.CrossGivenWithTaxi"/>).
    /// </summary>
    internal static bool IsHeldRunwayAmong(AircraftState aircraft, IReadOnlyList<string> crossed)
    {
        string? held = aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase hold => hold.HoldShort.TargetName,
            RunwayHoldingPhase hold => hold.CrossingRunwayId,
            _ => null,
        };
        return (held is { Length: > 0 }) && crossed.Any(runway => HoldShortAnnotator.TargetMatches(held, runway));
    }

    /// <summary>
    /// The runways <paramref name="cross"/> clears when given to <paramref name="aircraft"/> now: those it names, or for a bare CROSS
    /// the one whose bar it releases, by the end a pilot names it by. A taxiway or spot clears no runway.
    /// </summary>
    internal static List<string> RunwaysClearedBy(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if ((cross.RunwayIds.Count > 0) || (cross.HoldShorts.Count > 0))
        {
            return [.. cross.RunwayIds.Where(IsRunwayName)];
        }

        AirportGroundLayout? groundLayout = ResolvedLayout(aircraft, layout);
        return
        [
            .. BareCrossTargets(aircraft, cross, groundLayout, activeRunways)
                .OfType<string>()
                .Where(IsRunwayName)
                .Select(target => RunwayCrossingEnd.Spoken(aircraft, target, groundLayout, activeRunways)),
        ];
    }

    /// <summary>What a bare CROSS releases, by the phase the aircraft is in: see <see cref="TryCrossRunwayCore"/>.</summary>
    private static IEnumerable<string?> BareCrossTargets(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    ) =>
        aircraft.Phases switch
        {
            { CurrentPhase: RunwayHoldingPhase lahso } => [lahso.CrossingRunwayId],
            not null when RunwayOfCrossingStopped(aircraft) is { } stopped => [stopped],
            { CurrentPhase: HoldingAfterExitPhase exited, TaxiRoute: null } when layout is not null =>
            [
                exited.HeldShortOfRunway ?? FirstBarAheadRunway(aircraft, layout, activeRunways),
            ],
            var phases => CrossingTargets(aircraft, cross, phases?.CurrentPhase as HoldingShortPhase).Select(static hs => hs.TargetName),
        };

    /// <summary>
    /// Clears on <paramref name="route"/> the crossings of <paramref name="runways"/>, given ahead of the TAXI in its transmission. One
    /// the route does not cross is passed over in silence, unlike the TAXI's own keyword (<see cref="ApplyCrossKeywords"/>): the CROSS
    /// was answered already. The bar a route without a destination ends at is no crossing of that route.
    /// </summary>
    private static void ClearCrossingsGivenAhead(TaxiRoute route, IReadOnlyList<string> runways)
    {
        foreach (HoldShortPoint bar in route.HoldShortPoints)
        {
            if (
                (bar is { Reason: HoldShortReason.RunwayCrossing, EndsNoDestinationRoute: false })
                && runways.Any(runway => HoldShortAnnotator.TargetMatches(bar.TargetName, runway))
            )
            {
                // The controller's own clearance: turning auto-cross off later must not take it back.
                bar.IsCleared = true;
                bar.ClearedByAutoCross = false;
            }
        }
    }

    internal sealed partial record TaxiDispatch
    {
        /// <summary>
        /// The runways a CROSS ahead of the TAXI in its transmission cleared
        /// (<see cref="DispatchContext.RunwaysCrossedInTransmission"/>), cleared on the new route too. Empty for a TAXI no CROSS came with.
        /// </summary>
        public IReadOnlyList<string> RunwaysCrossed { get; init; } = [];

        /// <summary>
        /// A CROSS of the runway the aircraft is held short of came in the same transmission, ahead of the TAXI. False for a TAXI no
        /// CROSS came with: a CROSS given before it lapses, and one behind it clears the new route itself.
        /// </summary>
        public bool CrossGivenWithTaxi { get; init; }
    }

    private sealed partial record TaxiCoreOptions
    {
        /// <summary>The runways a CROSS given with the taxi cleared (<see cref="TaxiDispatch.RunwaysCrossed"/>).</summary>
        public IReadOnlyList<string> RunwaysCrossed { get; init; } = [];

        /// <summary>Whether a CROSS of the held runway came with the taxi (<see cref="TaxiDispatch.CrossGivenWithTaxi"/>).</summary>
        public bool CrossGivenWithTaxi { get; init; }
    }

    /// <summary>
    /// The runway-crossing hold short of <paramref name="route"/> a TAXI carries over as cleared for <paramref name="priorRwy"/>, the
    /// runway the aircraft is at or on: the first bar of that runway the route meets, when the route leaves the runway by it, or
    /// enters the runway by it and the aircraft is there (<see cref="IsAtEntry"/>). Any later bar of that runway belongs to a crossing
    /// of its own. Null when there is none.
    /// </summary>
    internal static HoldShortPoint? CarriedCrossing(TaxiRoute route, AirportGroundLayout layout, AircraftState aircraft, string priorRwy)
    {
        if (FirstBarOf(route, layout, priorRwy) is not { } first)
        {
            return null;
        }

        bool carries = first.IsEntry
            ? IsAtEntry(aircraft, layout, first.NodeId)
            : (first.LeavesStartRunway && (aircraft.Phases?.CurrentPhase is not HoldingShortPhase));
        return carries ? route.HoldShortPoints.Find(h => (h.NodeId == first.NodeId) && (h.Reason == HoldShortReason.RunwayCrossing)) : null;
    }

    /// <summary>
    /// Whether <paramref name="route"/> leaves <paramref name="runway"/> over the first bar of it that it meets and comes back over
    /// that bar later (<see cref="TaxiRoute.IsExitPass"/>).
    /// </summary>
    private static bool ComesBackOverFirstBar(TaxiRoute route, AirportGroundLayout layout, string runway) =>
        (FirstBarOf(route, layout, runway) is { } first) && route.IsExitPass(first.SegmentIndex);

    /// <summary>The first bar of <paramref name="runway"/> that <paramref name="route"/> meets, the one it starts on included.</summary>
    private static RouteRunwayBar? FirstBarOf(TaxiRoute route, AirportGroundLayout layout, string runway)
    {
        var named = RunwayIdentifier.Parse(runway);
        return RouteRunwayBars.Of(layout, route.Segments).FirstOrDefault(bar => bar.RunwayId.Overlaps(named));
    }

    /// <summary>
    /// Whether the aircraft is at the crossing entered by <paramref name="barNodeId"/>: it holds short of that bar, crosses from it,
    /// or, taxiing, has reached that crossing with its nose while it is not yet handed over
    /// (<see cref="RunwayUnderway.CrossingBarNodeId"/>). An aircraft exiting a runway, taxiing clear of one or standing on one is at no
    /// entry: going back over the runway is a crossing of its own.
    /// </summary>
    private static bool IsAtEntry(AircraftState aircraft, AirportGroundLayout layout, int barNodeId) =>
        aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase hold => hold.HoldShort.NodeId == barNodeId,
            CrossingRunwayPhase crossing => crossing.ApproachNodeId == barNodeId,
            TaxiingPhase => TaxiingPhase.CrossingUnderwayRunway(aircraft, layout)?.CrossingBarNodeId == barNodeId,
            _ => false,
        };

    /// <summary>
    /// The pilot's readback of a TAXI or TAXIAUTO: unable to hold short where it ends, or the route read back; null, so it comes
    /// from the command, when the route is not (<see cref="ReadsRouteBack"/>).
    /// </summary>
    private static HandlerReadback? TaxiPilotReadback(TaxiRouteReadbackSource source, HoldShortTarget? unableEndHold, string? crossLabel)
    {
        if (ReadsRouteBack(source, unableEndHold, crossLabel))
        {
            return RouteReadback(source, new RouteReadbackCrossings([], [], []));
        }

        return (!source.NamesNoRoute && (unableEndHold is { } unableHold)) ? UnableToHoldShortReadback(unableHold) : null;
    }

    /// <summary>
    /// Whether a TAXI or TAXIAUTO is read back from its route, which a CROSS or RES of the block then reads again: a TAXIAUTO, which
    /// names no route, only to name a carried crossing, <paramref name="crossLabel"/>'s; a TAXI unless the answer is unable.
    /// </summary>
    private static bool ReadsRouteBack(TaxiRouteReadbackSource source, HoldShortTarget? unableEndHold, string? crossLabel) =>
        source.NamesNoRoute ? (crossLabel is not null) : (unableEndHold is null);

    /// <summary>The command a route readback answers: the TAXIAUTO that names no route, else the TAXI.</summary>
    private static CanonicalCommandType RouteReadbackType(TaxiRouteReadbackSource source) =>
        source.NamesNoRoute ? CanonicalCommandType.TaxiAuto : CanonicalCommandType.Taxi;
}

public partial record CommandResult
{
    /// <summary>
    /// The runways an applied CROSS cleared, a bare one's included, for the TAXI behind it in its transmission
    /// (<see cref="DispatchContext.RunwaysCrossedInTransmission"/>). Empty for every other command.
    /// </summary>
    internal IReadOnlyList<string> RunwaysClearedToCross { get; init; } = [];

    /// <summary>
    /// The runway whose crossing a TAXI or TAXIAUTO carried over and states, as its message writes it ("28R/10L"): cleared on the new
    /// route's bar, or under way with no hold short there to clear. Null when it carried none.
    /// </summary>
    public string? CarriedCrossingLabel { get; init; }

    /// <summary>
    /// The terminal line naming the carried crossing for a result whose message is not shown, tagged with where the command came
    /// from ("[Deferred] cross 28R/10L"); null when no crossing was carried.
    /// </summary>
    internal string? CarriedCrossingLine(string source) => (CarriedCrossingLabel is { } label) ? $"[{source}] cross {label}" : null;
}
