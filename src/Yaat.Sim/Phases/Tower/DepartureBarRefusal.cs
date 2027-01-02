using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The pilot's refusal of a takeoff clearance before it enters the runway: with another aircraft ahead that has not begun its roll, or that stands
/// on the runway, and with one that comes toward it or cannot get clear (<see cref="DepartureBarTraffic"/>), it says "unable" and where the traffic
/// is, gives the clearance back and stays at its bar until it is cleared again. It refuses only for traffic it notices
/// (<see cref="RunwayTrafficNotice"/>); the simulated tower waits for all of it (<see cref="InTheWay"/>).
/// A clearance given at the bar is judged there
/// (<see cref="RefusesAtTheBar"/>), one stored for the taxi when the bar comes within stopping distance (<see cref="RefusesOnTheWay"/>). A line-up
/// clearance is never refused. Whether a roll already begun is given up is <see cref="RejectedTakeoff"/>'s, with its session setting; this holds
/// whatever that is.
/// </summary>
internal static class DepartureBarRefusal
{
    private static readonly ILogger Log = SimLog.CreateLogger("DepartureBarRefusal");

    /// <summary>
    /// The nearest aircraft that keeps <paramref name="departure"/> from lining up at <paramref name="from"/> and starting its roll at once: on
    /// <paramref name="runway"/>, either end, not rolling yet or standing still (<see cref="HasYetToLeave"/>), and not one it lines up ahead of
    /// (<see cref="LineUpRoom"/>), or coming toward it or unable to get clear of the runway, wherever it is (<see cref="DepartureBarTraffic"/>).
    /// Null when nobody does. Whether the pilot would notice it plays no part.
    /// </summary>
    /// <param name="departure">The departure at its bar or on its way there.</param>
    /// <param name="runway">The runway end it departs from.</param>
    /// <param name="from">Where it leaves the bar from, and its heading there.</param>
    /// <param name="traffic">Every aircraft in the world, and the scenario second it is seen at.</param>
    /// <param name="layout">The airport's ground layout; may be null.</param>
    /// <returns>The aircraft in the way and where it is, or null.</returns>
    public static BarTraffic? InTheWay(
        AircraftState departure,
        RunwayInfo runway,
        (LatLon Position, TrueHeading Heading) from,
        (IReadOnlyList<AircraftState> Aircraft, double NowSeconds) traffic,
        AirportGroundLayout? layout
    ) => Nearest(AllInTheWay(departure, runway, from, traffic, layout), from.Position);

    private static BarTraffic? Nearest(IEnumerable<BarTraffic> traffic, LatLon from) =>
        traffic.MinBy(other => GeoMath.DistanceNm(from, other.Aircraft.Position));

    /// <summary>Every aircraft <see cref="InTheWay"/> picks the nearest of.</summary>
    private static IEnumerable<BarTraffic> AllInTheWay(
        AircraftState departure,
        RunwayInfo runway,
        (LatLon Position, TrueHeading Heading) from,
        (IReadOnlyList<AircraftState> Aircraft, double NowSeconds) traffic,
        AirportGroundLayout? layout
    )
    {
        var entry = new DepartureEntry(runway, GateTraffic.AlongFt(from.Position, runway), layout, traffic.NowSeconds);
        List<AircraftState> others =
        [
            .. traffic.Aircraft.Where(other => !string.Equals(other.Callsign, departure.Callsign, StringComparison.OrdinalIgnoreCase)),
        ];
        return StandingAhead(departure, runway, from, others, layout)
            .Select(other => new BarTraffic(other, BarTrafficKind.OnRunway))
            .Concat(
                others.Select(other => DepartureBarTraffic.KindOf(other, entry) is { } kind ? new BarTraffic(other, kind) : null).OfType<BarTraffic>()
            );
    }

    /// <summary>Those that have yet to leave the runway (<see cref="HasYetToLeave"/>) and that the departure does not line up ahead of.</summary>
    private static IEnumerable<AircraftState> StandingAhead(
        AircraftState departure,
        RunwayInfo runway,
        (LatLon Position, TrueHeading Heading) from,
        List<AircraftState> others,
        AirportGroundLayout? layout
    )
    {
        List<AircraftState> standing = others.FindAll(other => HasYetToLeave(other, runway));
        if (standing.Count == 0)
        {
            return [];
        }

        IReadOnlyList<LatLon> way = LineUpRoom.WayOnto(departure, runway, from, layout);
        double startFt = GateTraffic.AlongFt(from.Position, runway) + RollStart.LineUpAdvanceFt;
        return standing.Where(other =>
            way.Count > 0 ? !LineUpRoom.IsAheadOf(departure, way, runway, other) : !LineUpRoom.IsAheadOf(departure, startFt, runway, other)
        );
    }

    /// <summary>
    /// Whether the aircraft departs <paramref name="runway"/>'s pavement and has not begun its roll, or stands still with a part of it over that
    /// pavement: after a landing, on its way off, in a crossing or holding in position.
    /// </summary>
    private static bool HasYetToLeave(AircraftState aircraft, RunwayInfo runway)
    {
        if (!aircraft.IsOnGround)
        {
            return false;
        }

        bool departsIt = (RunwaySpawnCall.RunwayOf(aircraft) is { } own) && GateTraffic.IsSamePavement(own, runway);
        return aircraft.Phases?.CurrentPhase switch
        {
            LineUpPhase or LinedUpAndWaitingPhase when departsIt => true,
            TakeoffPhase takeoff when departsIt => takeoff.RunUpRemainingSeconds > 0,
            _ => GroundWaitChain.StandsStill(aircraft) && IsOver(aircraft, runway),
        };
    }

    private static bool IsOver(AircraftState aircraft, RunwayInfo runway)
    {
        if (RunwayOccupancy.IsOnPavement(aircraft, runway))
        {
            return true;
        }

        double alongFt = GateTraffic.AlongFt(aircraft.Position, runway);
        return (alongFt >= 0)
            && (alongFt <= runway.PavementLengthFt)
            && RunwayOccupancy.AnyPartOverStrictPavement(
                AircraftBody.Of(aircraft.AircraftType),
                AircraftBody.AllParts,
                (aircraft.Position, aircraft.TrueHeading.Degrees),
                runway
            );
    }

    /// <summary>
    /// Refuses a takeoff clearance just given to the aircraft holding at <paramref name="bar"/>, when somebody is in the way of the line-up from
    /// where it stands. Returns whether it did; the hold then goes on, uncleared. The pilot answers the clearance with the refusal, so a readback
    /// of it not said yet is withdrawn.
    /// </summary>
    public static bool RefusesAtTheBar(PhaseContext ctx, HoldShortPoint bar)
    {
        AircraftState aircraft = ctx.Aircraft;
        if (!RunwayClearance.IsClearedAtTheBar(aircraft) || (Blocker(ctx, (aircraft.Position, aircraft.TrueHeading)) is not { } other))
        {
            return false;
        }

        RefusedTakeoff refused = WhatItSaid(ctx);
        int? clearance = aircraft.Ground.TakeoffClearedInTransmission;
        aircraft.Phases!.ReplaceUpcoming([]);
        GiveTheClearanceBack(ctx, bar, other, refused);
        if (clearance is { } givenIn)
        {
            aircraft.WithdrawnTakeoffReadbacks.Add(givenIn);
        }

        aircraft.Phases.ReplaceUpcoming(TaxiingPhase.PhasesBehindTheHold(ctx, bar));
        return true;
    }

    /// <summary>
    /// Whether the aircraft taxis or crosses with a takeoff clearance it will use at its departure bar without stopping: stored, or, over a crossing
    /// that ends at that bar, already turned into the departure phases behind it. One held for release will not use it.
    /// </summary>
    public static bool IsClearedOnTheWay(AircraftState aircraft) =>
        !aircraft.Ground.HeldForRelease
        && (aircraft.Phases is { } phases)
        && (
            (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff })
            || ((phases.CurrentPhase is CrossingRunwayPhase) && RunwayClearance.IsTakeoffAhead(phases))
        );

    /// <summary>
    /// Refuses the takeoff clearance of an aircraft on its way (<see cref="IsClearedOnTheWay"/>) to <paramref name="bar"/>, the departure bar of
    /// <paramref name="route"/>, when somebody is in the way of the line-up from there. Returns whether it did; the bar then holds it as it holds
    /// any taxi without a clearance, unless it was opened by something other than this clearance. The caller has judged that the bar is near
    /// enough to decide and that the aircraft can still stop there.
    /// </summary>
    public static bool RefusesOnTheWay(PhaseContext ctx, TaxiRoute route, HoldShortPoint bar)
    {
        if (
            (ctx.GroundLayout?.Nodes.GetValueOrDefault(bar.NodeId) is not { } node)
            || (route.Segments.LastOrDefault(segment => segment.ToNodeId == bar.NodeId) is not { } arriving)
            || (Blocker(ctx, (node.Position, new TrueHeading(arriving.Edge.ArrivalBearing))) is not { } other)
        )
        {
            return false;
        }

        PhaseList phases = ctx.Aircraft.Phases!;
        RefusedTakeoff refused = WhatItSaid(ctx);
        bool crossingIntoTheDeparture = phases.DepartureClearance is null;
        if (crossingIntoTheDeparture)
        {
            // The clearance was used up when the crossing began, and with it the list of the bars it had opened: this is the one left ahead.
            bar.IsCleared = false;
            phases.ReplaceUpcoming([]);
        }

        GiveTheClearanceBack(ctx, bar, other, refused);
        if (crossingIntoTheDeparture)
        {
            phases.ReplaceUpcoming([new HoldingShortPhase(bar, HoldShortArrival.HeldShort), new HoldingInPositionPhase()]);
        }

        return true;
    }

    /// <summary>
    /// The last chance to refuse a stored clearance, where the taxi is about to use it: the aircraft stands at its departure bar, so it was never
    /// judged on its way. Returns whether it refused; the hold at the bar then follows.
    /// </summary>
    public static bool RefusesWhereItIsUsed(PhaseContext ctx)
    {
        AircraftState aircraft = ctx.Aircraft;
        if (
            (aircraft.GroundSpeed > TaxiingPhase.StoppedGroundSpeedKts)
            || (aircraft.Phases?.DepartureClearance is null)
            || !IsClearedOnTheWay(aircraft)
            || (aircraft.Ground.AssignedTaxiRoute is not { } route)
            || (DepartureClearanceHandler.DepartureHoldShort(route) is not { IsCleared: true } bar)
            || !StandsAt(ctx, bar)
            || !RefusesOnTheWay(ctx, route, bar)
        )
        {
            return false;
        }

        aircraft.Phases!.InsertAfterCurrent([new HoldingShortPhase(bar, HoldShortArrival.HeldShort), new HoldingInPositionPhase()]);
        return true;
    }

    private static bool StandsAt(PhaseContext ctx, HoldShortPoint bar) =>
        (ctx.GroundLayout?.Nodes.GetValueOrDefault(bar.NodeId) is { } node)
        && (GeoMath.DistanceNm(ctx.Aircraft.Position, node.Position) * GeoMath.FeetPerNm <= TaxiingPhase.SetBackStopTakeFt);

    /// <summary>The nearest aircraft in the way that the pilot notices from the bar; one in the air that comes at him he always does.</summary>
    private static BarTraffic? Blocker(PhaseContext ctx, (LatLon Position, TrueHeading Heading) from)
    {
        if ((ctx.ListAircraft is not { } traffic) || (RunwaySpawnCall.RunwayOf(ctx.Aircraft) is not { } runway))
        {
            return null;
        }

        var lookout = new RunwayLookout(ctx.Aircraft, from.Position, runway, ctx.GroundLayout, ctx.Weather);
        return Nearest(
            AllInTheWay(ctx.Aircraft, runway, from, (traffic(), ctx.ScenarioElapsedSeconds), ctx.GroundLayout)
                .Where(other => (other.Kind != BarTrafficKind.OnRunway) || RunwayTrafficNotice.Notices(lookout, other.Aircraft)),
            from.Position
        );
    }

    /// <summary>
    /// Whether the aircraft holding at <paramref name="bar"/> departs from there: at the bar its taxi route ends at for the departure, or, once it
    /// has refused a takeoff clearance, at another bar of its runway, which its route only crosses or it was told to hold short of.
    /// </summary>
    public static bool IsItsDepartureBar(AircraftState aircraft, HoldShortPoint bar) =>
        (bar.Reason == HoldShortReason.DestinationRunway)
        || (
            (aircraft.Ground.RefusedTakeoff is not null)
            && (bar.TargetName is { } target)
            && (RunwaySpawnCall.RunwayOf(aircraft) is { } runway)
            && RunwayIdentifier.Parse(target).Overlaps(runway.Id)
        );

    /// <summary>
    /// The takeoff clearance the aircraft holds, stored or already built into its departure phases, as the record of its refusal now. Asked before
    /// those phases are dropped.
    /// </summary>
    internal static RefusedTakeoff WhatItSaid(PhaseContext ctx)
    {
        PhaseList phases = ctx.Aircraft.Phases!;
        if (phases.DepartureClearance is { } stored)
        {
            return new RefusedTakeoff(ctx.ScenarioElapsedSeconds, stored.Departure, stored.AssignedAltitude);
        }

        List<Phase> ahead = [.. phases.Phases.Skip(phases.CurrentIndex)];
        DepartureInstruction? departure = ahead.Select(DepartureOf).FirstOrDefault(instruction => instruction is not null);
        int? altitude = ahead.OfType<InitialClimbPhase>().FirstOrDefault()?.AssignedAltitude ?? PatternExitAltitude(ctx.Aircraft, ahead);
        return new RefusedTakeoff(ctx.ScenarioElapsedSeconds, departure ?? new DefaultDeparture(), altitude);
    }

    private static DepartureInstruction? DepartureOf(Phase phase) =>
        phase switch
        {
            TakeoffPhase takeoff => takeoff.Departure,
            HelicopterTakeoffPhase takeoff => takeoff.Departure,
            _ => null,
        };

    /// <summary>
    /// The altitude a clearance to leave the pattern assigned: its last leg climbs to it, or to the cruise altitude when none was assigned.
    /// </summary>
    private static int? PatternExitAltitude(AircraftState aircraft, List<Phase> ahead) =>
        (ahead.OfType<PatternExitPhase>().FirstOrDefault() is { } exit) && (aircraft.Targets.AssignedAltitude == exit.ClimbTargetFt)
            ? exit.ClimbTargetFt
            : null;

    /// <summary>Says "unable" and undoes the clearance, remembering it as <paramref name="refused"/>.</summary>
    private static void GiveTheClearanceBack(PhaseContext ctx, HoldShortPoint bar, BarTraffic other, RefusedTakeoff refused)
    {
        AircraftState aircraft = ctx.Aircraft;
        Log.TakeoffRefusedAtTheBar(aircraft.Callsign, bar.TargetName ?? "?", other.Aircraft.Callsign, other.Reason);
        Undo(ctx, refused, DepartureRunwayBefore(ctx));
        PilotResponder.RouteByTunedPosition(aircraft, PilotReportRouting.From(ctx), PilotResponder.BuildUnable(aircraft, other.PilotWords));
    }

    /// <summary>
    /// Undoes the clearance the pilot refused, remembering it as <paramref name="refused"/>, and has the aircraft depart from
    /// <paramref name="departure"/> again. Where nobody in the room answers for the tower, a departure that was released gets its release back,
    /// which the clearance had used up; where somebody does, a release still standing ends, since the next clearance is that controller's.
    /// </summary>
    internal static void Undo(PhaseContext ctx, RefusedTakeoff refused, RunwayInfo departure)
    {
        AircraftState aircraft = ctx.Aircraft;
        bool isForAnotherRunway = TakeDown(aircraft, refused.Departure, departure);
        aircraft.Ground.RefusedTakeoff = isForAnotherRunway ? refused.ForAnotherRunway() : refused;
        aircraft.Ground.ReleasedForDeparture = ctx.SoloTrainingMode && (aircraft.Ground.ReleasedAtSeconds > 0) && (TowerAnswering(ctx) is null);
    }

    /// <summary>
    /// Takes a clearance for <paramref name="given"/> off the aircraft, with the circuit and the runway that came with it, and has it depart from
    /// <paramref name="departure"/> again. Returns whether the clearance was for another runway.
    /// </summary>
    internal static bool TakeDown(AircraftState aircraft, DepartureInstruction given, RunwayInfo departure)
    {
        if ((aircraft.Phases!.DepartureClearance is null) && DepartureClearanceHandler.IsCircuitDeparture(given))
        {
            TakeDownTheCircuit(aircraft, given);
        }

        DepartureClearanceHandler.RevertDepartureClearance(aircraft);
        return RestoreDepartureRunway(aircraft, departure);
    }

    /// <summary>
    /// Undoes what a circuit departure sets when its phases are built. There was none before: an aircraft on the ground gets no traffic direction
    /// ahead of its takeoff clearance, and a full stop ends the one it landed with.
    /// </summary>
    private static void TakeDownTheCircuit(AircraftState aircraft, DepartureInstruction departure)
    {
        PhaseList phases = aircraft.Phases!;
        phases.TrafficDirection = null;
        phases.PatternRunway = null;
        aircraft.Pattern.TrafficDirection = null;
        if (departure is ClosedTrafficDeparture { PatternAltitude: not null })
        {
            aircraft.Pattern.SetAltitudeOverride(null, phases, AircraftCategorization.Categorize(aircraft.AircraftType), runway: null);
        }
    }

    /// <summary>
    /// The runway an aircraft at a bar departed from before the clearance: the one its taxi route was given for when the clearance was for
    /// another, a runway the route only crosses, else the one it was cleared from.
    /// </summary>
    private static RunwayInfo DepartureRunwayBefore(PhaseContext ctx)
    {
        RunwayInfo cleared = RunwaySpawnCall.RunwayOf(ctx.Aircraft)!;
        return (RunwayTheTaxiWasFor(ctx) is { } own) && !own.Id.Overlaps(cleared.Id) ? own : cleared;
    }

    /// <summary>
    /// Gives the aircraft <paramref name="departure"/> back as its runway, which a closed-traffic clearance had replaced by the pattern's. Returns
    /// whether the clearance was for another runway.
    /// </summary>
    private static bool RestoreDepartureRunway(AircraftState aircraft, RunwayInfo departure)
    {
        PhaseList phases = aircraft.Phases!;
        RunwayInfo cleared = RunwaySpawnCall.RunwayOf(aircraft)!;
        phases.AssignedRunway = departure;
        phases.DepartureRunway = null;
        aircraft.Procedure.DepartureRunway = departure.Designator;
        return !ReferenceEquals(departure, cleared);
    }

    private static RunwayInfo? RunwayTheTaxiWasFor(PhaseContext ctx)
    {
        string? target = ctx
            .Aircraft.Ground.AssignedTaxiRoute?.HoldShortPoints.FindLast(point => point.Reason == HoldShortReason.DestinationRunway)
            ?.TargetName;
        return target is null
            ? null
            : CommandDispatcher.ResolveRunway(
                ctx.Aircraft,
                RunwayCrossingEnd.ActiveEndOf(ctx.Aircraft, target, ctx.GroundLayout, ctx.ActiveRunways) ?? target
            );
    }

    /// <summary>Whom in the room the pilot calls ready to; null where the tower is simulated or nobody works it.</summary>
    public static PilotAnsweringPosition? TowerAnswering(PhaseContext ctx) =>
        ctx.PilotContacts.ResolveFor(ctx.Aircraft, "TWR", PilotContactRoster.SurfaceAirportOf(ctx.Aircraft), ctx.ToEligibilityContext(), false);
}

internal static partial class DepartureBarRefusalLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[DepartureBarRefusal] {Callsign}: refuses its takeoff clearance at the bar of {Runway}, {Other} {Reason}"
    )]
    internal static partial void TakeoffRefusedAtTheBar(this ILogger logger, string callsign, string runway, string other, string reason);
}
