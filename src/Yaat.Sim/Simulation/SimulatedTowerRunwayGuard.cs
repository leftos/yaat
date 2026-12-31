using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>A takeoff clearance the simulated tower is about to give.</summary>
/// <param name="Departure">The departure; skipped among the traffic.</param>
/// <param name="Runway">The departure's runway.</param>
/// <param name="Clearance">What the clearance will instruct; null to read what the departure holds.</param>
internal sealed record TowerTakeoff(AircraftState Departure, RunwayInfo Runway, IntendedDeparture? Clearance);

/// <summary>
/// Whether the silently simulated tower may clear a departure for takeoff right now. It waits while:
/// <list type="bullet">
/// <item>anyone else is departing, landing, on, crossing, on short final to or fouling the same physical runway, either end
/// (7110.65 3-9-6.a/b, 3-1-3);</item>
/// <item>anyone else is lining up on either end of it, or has a line-up or takeoff clearance there that it is about to act on;</item>
/// <item>anyone else is on its way to a bar of it, either end, with a takeoff clearance stored, at most
/// <see cref="StoredTakeoffReachSeconds"/> of taxi away, or longer when the departure's wake would hold it, and nothing keeps it from using
/// that clearance (<see cref="StoredTakeoffReason"/>);</item>
/// <item>an arrival to that runway is inside the controller-AI crossing gate's final gate
/// (<see cref="RunwayCrossingGate.FinalGateNm"/> or <see cref="RunwayCrossingGate.FinalGateSeconds"/> from the threshold,
/// 7110.65 3-10-3.a);</item>
/// <item>a wake turbulence interval behind any earlier departure from the same runway or a parallel, in either direction,
/// has not run, by the controller-AI takeoff gate's own rules (7110.65 3-9-6, 3-9-7), judged by the departure instruction about to
/// be given; the takeoff to come of one that is not about to make it (still on its way to its runway, or holding short with nothing
/// just taken or pending) is not counted, while a departure it already made is;</item>
/// <item>on a runway that physically crosses the departure runway ahead of the departure's start, someone departing, landing or on it has
/// not yet passed the intersection, someone is cleared for takeoff there, from the clearance on, or on its way there with a takeoff clearance
/// stored as above, or an arrival to it is inside the final gate (7110.65 3-9-8.b). An aircraft lining up or lined up there without a takeoff
/// clearance is not counted (AIM 5-2-5.f), nor is one holding on the crossing runway only because it exited off another runway onto it
/// (<see cref="RunwayOccupancy.IsOnExitRunway"/>).</item>
/// <item>the pilot, at its bar, would refuse the clearance for one that is on final, comes the other way or has yet to leave the runway
/// (<see cref="DepartureBarRefusal"/>).</item>
/// </list>
/// An aircraft that stands on a runway behind one lined up there and waiting for its clearance (<see cref="RunwaysStoodBehindOn"/>) holds no
/// departure from that runway: 7110.65 3-9-6 protects from preceding traffic only. It holds none from a crossing runway either, unless it stands
/// on that one too: 7110.65 3-9-8.b asks that no takeoff roll begins, and it cannot roll before the one ahead has gone. Nose to nose each of two
/// is ahead of the other, and both wait; tail to tail neither is, but one cleared for takeoff can roll at once and holds.
/// Converging non-intersecting runways are not checked, nor is wake turbulence behind a departure from a crossing runway.
/// </summary>
internal static class SimulatedTowerRunwayGuard
{
    /// <summary>
    /// How long before its departure bar, in seconds of taxi at its category's normal speed, an aircraft with a stored takeoff clearance starts
    /// to hold others. A judgement: long enough for the departure to be off the runway when it gets there. The taxi speeds by category
    /// (<see cref="CategoryPerformance.TaxiSpeed"/>) are judgements too.
    /// </summary>
    private const double StoredTakeoffReachSeconds = 90;

    /// <summary>
    /// What the reach adds to the wake turbulence interval the aircraft on its way would owe behind the departure and the time to that departure's
    /// liftoff, in seconds. A judgement: it covers what those leave out, the pilot's readback and reaction, a roll slower than its type's, and
    /// an aircraft that taxis faster than its category's normal speed.
    /// </summary>
    private const double WakeReachMarginSeconds = 30;

    /// <summary>The departure being judged and what it is judged against.</summary>
    /// <param name="Departure">The departure, its start and the world.</param>
    /// <param name="CrossingRunways">The runways that cross the departure's ahead of its start, one end each.</param>
    private sealed record Judged(JudgedDeparture Departure, IReadOnlyList<RunwayInfo> CrossingRunways)
    {
        public AircraftState Aircraft => Departure.Aircraft;

        public RunwayInfo Runway => Departure.Inputs.Runway;

        public AirportGroundLayout? Layout => Departure.Inputs.Layout;

        /// <summary>The ways onto a runway planned so far in this judgement (<see cref="WayOnto"/>), by aircraft and runway end.</summary>
        public Dictionary<(string Callsign, string End), IReadOnlyList<LatLon>> Ways { get; } = [];
    }

    /// <summary>
    /// Why <paramref name="takeoff"/> may not be given at <paramref name="nowSeconds"/>, naming the first aircraft that keeps it
    /// waiting; null when the runway is clear.
    /// </summary>
    /// <param name="takeoff">The departure the simulated tower would clear, its runway and its clearance.</param>
    /// <param name="traffic">Every aircraft in the world.</param>
    /// <param name="layout">The airport's ground layout, for the landing threshold and the hold-short bars; may be null.</param>
    /// <param name="nowSeconds">Scenario-elapsed seconds now, for the wake turbulence interval.</param>
    /// <returns>The reason to wait, or null.</returns>
    public static string? ReasonToWait(TowerTakeoff takeoff, IReadOnlyList<AircraftState> traffic, AirportGroundLayout? layout, double nowSeconds)
    {
        Judged judged = Judge(takeoff, traffic, layout, nowSeconds);
        foreach (AircraftState other in traffic.Where(other => !IsSameAircraft(other, judged.Aircraft)))
        {
            if (ReasonToWaitFor(other, judged) is { } reason)
            {
                return reason;
            }
        }

        return WakeReason(judged) ?? RefusalReason(judged);
    }

    /// <summary>
    /// The aircraft for which the pilot at the bar would refuse the clearance (<see cref="DepartureBarRefusal.InTheWay"/>), or null: the tower
    /// never gives one that is handed back at once.
    /// </summary>
    private static string? RefusalReason(Judged judged)
    {
        AircraftState departure = judged.Aircraft;
        BarTraffic? inTheWay =
            departure.Phases?.CurrentPhase is HoldingShortPhase
                ? DepartureBarRefusal.InTheWay(
                    departure,
                    judged.Runway,
                    (departure.Position, departure.TrueHeading),
                    (judged.Departure.Inputs.Aircraft, judged.Departure.Inputs.NowSeconds),
                    judged.Layout
                )
                : null;
        return inTheWay is null ? null : $"{inTheWay.Aircraft.Callsign} {inTheWay.Reason} ({judged.Runway.Designator})";
    }

    /// <summary>
    /// Why the departure waits for <paramref name="other"/>, or null. One that stands behind a waiting departure is left out on that one's
    /// runway only: it may stand on the departure's as well, where the two cross.
    /// </summary>
    private static string? ReasonToWaitFor(AircraftState other, Judged judged)
    {
        List<RunwayInfo> stoodBehindOn = [.. RunwaysStoodBehindOn(other, judged)];
        if (stoodBehindOn.Exists(end => GateTraffic.IsSamePavement(end, judged.Runway)))
        {
            return null;
        }

        string? sameRunway = SameRunwayReason(other, judged.Runway, judged.Layout);
        return ((sameRunway is not null) || (stoodBehindOn.Count > 0))
            ? sameRunway
            : ClearedForTheRunwayReason(other, judged.Runway) ?? CrossingRunwaysReason(other, judged) ?? StoredTakeoffReason(other, judged);
    }

    private static Judged Judge(TowerTakeoff takeoff, IReadOnlyList<AircraftState> traffic, AirportGroundLayout? layout, double nowSeconds)
    {
        // The wind and the clearance lag are read by the time to the departure's liftoff alone (SecondsToLiftoff): it is taken in still air
        // with no lag, and WakeReachMarginSeconds covers both.
        var inputs = new GateInputs
        {
            Runway = takeoff.Runway,
            Layout = layout,
            Aircraft = traffic,
            AirportRunways = RunwayOccupancy.AirportRunways(takeoff.Runway.AirportId),
            NowSeconds = nowSeconds,
            LagSeconds = 0,
            Wind = null,
            Intended = takeoff.Clearance,
        };
        var departure = JudgedDeparture.Of(takeoff.Departure, inputs);
        return new Judged(departure, IntersectingRunways(takeoff.Runway, departure.Start.AlongFt));
    }

    private static bool IsSameAircraft(AircraftState a, AircraftState b) => string.Equals(a.Callsign, b.Callsign, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The runway ends <paramref name="other"/> stands behind an aircraft on, that is lined up there and waits for its clearance, the departure
    /// or another: lining up, lined up, about to begin its takeoff or holding in position, with or without a clearance of its own. One already
    /// rolling, one rolling out behind it and one crossing there do not stand behind it.
    /// </summary>
    private static IEnumerable<RunwayInfo> RunwaysStoodBehindOn(AircraftState other, Judged judged) =>
        StandsInPosition(other)
            ? WaitingDeparturesBut(other, judged).Where(ahead => StandsBehind(other, ahead, judged)).Select(LinedUpEndOf).OfType<RunwayInfo>()
            : [];

    private static bool StandsInPosition(AircraftState aircraft) =>
        aircraft.IsOnGround
        && aircraft.Phases?.CurrentPhase switch
        {
            LineUpPhase or LinedUpAndWaitingPhase or HoldingInPositionPhase => true,
            TakeoffPhase => GroundWaitChain.StandsStill(aircraft),
            _ => false,
        };

    /// <summary>
    /// Whether <paramref name="other"/> stands behind <paramref name="linedUp"/>: at or behind it along the runway, or stopped on its way onto it
    /// farther on without the room to go on (<see cref="HasRoomToLineUpAhead"/>). One that still moves onto the runway ahead is never behind.
    /// </summary>
    private static bool StandsBehind(AircraftState other, AircraftState linedUp, Judged judged)
    {
        if ((LinedUpEndOf(linedUp) is not { } end) || CanRollFromTheOtherEnd(other, end))
        {
            return false;
        }

        RunwayInfo? own = RunwaySpawnCall.RunwayOf(other);
        bool alongside = GateTraffic.AlongFt(other.Position, end) <= GateTraffic.AlongFt(linedUp.Position, end);
        if ((other.Phases?.CurrentPhase is LineUpPhase) && (own is not null) && GateTraffic.IsSameEnd(own, end))
        {
            return alongside || (GroundWaitChain.StandsStill(other) && !HasRoomToLineUpAhead(other, linedUp, end, judged));
        }

        return IsInPositionOn(other, end) && alongside;
    }

    /// <summary>
    /// Whether an aircraft that stands in position is on <paramref name="end"/>'s pavement: by its departure runway, but one holding in position
    /// may have been stopped on any runway.
    /// </summary>
    private static bool IsInPositionOn(AircraftState aircraft, RunwayInfo end) =>
        aircraft.Phases?.CurrentPhase is HoldingInPositionPhase
            ? RunwayOccupancy.IsOnPavement(aircraft, end)
            : (RunwaySpawnCall.RunwayOf(aircraft) is { } own) && GateTraffic.IsSamePavement(own, end);

    /// <summary>
    /// Departing from the end opposite <paramref name="end"/>, taking off or cleared to: nobody lined up on <paramref name="end"/> is in its way
    /// when the two stand tail to tail.
    /// </summary>
    private static bool CanRollFromTheOtherEnd(AircraftState other, RunwayInfo end) =>
        (RunwaySpawnCall.RunwayOf(other) is { } own)
        && GateTraffic.IsSamePavement(own, end)
        && !GateTraffic.IsSameEnd(own, end)
        && ((other.Phases?.CurrentPhase is TakeoffPhase) || RunwayClearance.IsClearedForTakeoff(other, own));

    /// <summary>
    /// Whether <paramref name="other"/> gets onto <paramref name="end"/> ahead of <paramref name="linedUp"/> (<see cref="LineUpRoom"/>). Stopped on
    /// its way there for the one lined up, neither could move while that one waits, so it can only go after it, as from behind it.
    /// </summary>
    private static bool HasRoomToLineUpAhead(AircraftState other, AircraftState linedUp, RunwayInfo end, Judged judged)
    {
        IReadOnlyList<LatLon> way = WayOnto(end, other, judged);
        return way.Count > 0
            ? LineUpRoom.IsAheadOf(other, way, end, linedUp)
            : LineUpRoom.IsAheadOf(other, StartOf(other, end, judged).AlongFt, end, linedUp);
    }

    /// <summary>
    /// What is left of <paramref name="other"/>'s way onto the centreline of <paramref name="end"/> (<see cref="LineUpPath"/>), planned once in a
    /// judgement; empty when none is known.
    /// </summary>
    private static IReadOnlyList<LatLon> WayOnto(RunwayInfo end, AircraftState other, Judged judged)
    {
        (string, string) key = (other.Callsign, end.Designator);
        if (!judged.Ways.TryGetValue(key, out IReadOnlyList<LatLon>? way))
        {
            way = PlanWayOnto(end, other, judged);
            judged.Ways.Add(key, way);
        }

        return way;
    }

    private static IReadOnlyList<LatLon> PlanWayOnto(RunwayInfo end, AircraftState other, Judged judged)
    {
        if (LineUpStartOf(other, end, judged) is not { } start)
        {
            return [];
        }

        IReadOnlyList<LatLon> points = LineUpRoom.WayOnto(other, end, start, judged.Layout);
        return other.Phases?.CurrentPhase is LineUpPhase ? LineUpPath.Remaining(points, other.Position) : points;
    }

    /// <summary>
    /// Where the line-up starts: for one under way the pose it was planned from, since from within the turn another way would be found, else the bar
    /// its taxi route ends at, heading as the route gets there; null when it has no such bar.
    /// </summary>
    private static (LatLon Position, TrueHeading Heading)? LineUpStartOf(AircraftState other, RunwayInfo end, Judged judged)
    {
        if (other.Phases?.CurrentPhase is LineUpPhase liningUp)
        {
            return liningUp.PlannedFrom ?? (other.Position, other.TrueHeading);
        }

        return
            (RollStart.DepartureBar(other, judged.Departure.Inputs with { Runway = end }) is { } bar)
            && (other.Ground.AssignedTaxiRoute?.Segments.LastOrDefault(segment => segment.ToNodeId == bar.Id) is { } arriving)
            ? (bar.Position, new TrueHeading(arriving.Edge.ArrivalBearing))
            : null;
    }

    /// <summary>
    /// The runway end the aircraft is lined up on and waiting, its pilot having declined a clearance there or not; null when it is not.
    /// </summary>
    private static RunwayInfo? LinedUpEndOf(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is LinedUpAndWaitingPhase) || RejectedTakeoff.AwaitsAnotherClearance(aircraft)
            ? RunwaySpawnCall.RunwayOf(aircraft)
            : null;

    /// <summary>The departure and every other that waits for its clearance, without <paramref name="other"/>.</summary>
    private static IEnumerable<AircraftState> WaitingDeparturesBut(AircraftState other, Judged judged) =>
        judged.Departure.Inputs.Aircraft.Where(ahead =>
            !IsSameAircraft(ahead, other) && (IsSameAircraft(ahead, judged.Aircraft) || IsWaitingForItsClearance(ahead))
        );

    /// <summary>
    /// At the bar of its departure runway, or lined up, with no clearance to go on, taken or waiting out the pilot's reaction delay: whoever is
    /// behind it cannot move. A clearance stored on a hold nothing has satisfied is none, and so is one the pilot declined lined up; one who gave
    /// up a roll waits for no clearance and is an obstacle.
    /// </summary>
    private static bool IsWaitingForItsClearance(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway } => !IsTakeoffAboutToHappen(aircraft),
            LinedUpAndWaitingPhase linedUp => !linedUp.HasTakeoffClearance && !RunwayClearance.HasPendingEntry(aircraft),
            HoldingInPositionPhase => RejectedTakeoff.AwaitsAnotherClearance(aircraft) && !RunwayClearance.HasPendingEntry(aircraft),
            _ => false,
        };

    /// <summary>Someone on, crossing, landing on, on short final to or fouling the runway, or an arrival to it inside the final gate.</summary>
    private static string? SameRunwayReason(AircraftState other, RunwayInfo runway, AirportGroundLayout? layout)
    {
        RunwayInfo end = RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, runway);
        RunwayUseKind? kind = RunwayOccupancy.Classify(other, end, layout)?.Kind;
        if (
            kind
            is RunwayUseKind.Departing
                or RunwayUseKind.Landing
                or RunwayUseKind.OnSurface
                or RunwayUseKind.Crossing
                or RunwayUseKind.ShortFinal
                or RunwayUseKind.Fouling
        )
        {
            return $"{other.Callsign} {kind} runway {end.Designator}";
        }

        return IsArrivalInsideTheGate(other, runway, layout) ? $"{other.Callsign} inside the final gate for runway {end.Designator}" : null;
    }

    /// <summary>
    /// Someone lining up on either end of the runway, or cleared to line up or take off there, whose takeoff is about to happen
    /// (<see cref="IsTakeoffAboutToHappen"/>): two in one queue must never wait for each other. A clearance just taken at the bar counts too.
    /// </summary>
    private static string? ClearedForTheRunwayReason(AircraftState other, RunwayInfo runway)
    {
        if (!IsTakeoffAboutToHappen(other))
        {
            return null;
        }

        RunwayInfo? end =
            RunwayClearance.ClearedEnd(other, runway) ?? TakeoffClearedEnd(other, runway) ?? RunwayClearance.EndGoingOnFromTheBar(other, runway);
        return end is null ? null : $"{other.Callsign} cleared for runway {end.Designator}";
    }

    /// <summary>The end of the runway <paramref name="other"/> is cleared to take off from and has not begun to; null when neither.</summary>
    private static RunwayInfo? TakeoffClearedEnd(AircraftState other, RunwayInfo runway)
    {
        if (RunwayClearance.IsClearedForTakeoff(other, runway))
        {
            return runway;
        }

        RunwayInfo otherEnd = RunwayClearance.OtherEndOf(runway);
        return RunwayClearance.IsClearedForTakeoff(other, otherEnd) ? otherEnd : null;
    }

    /// <summary>What <paramref name="other"/> does on the first runway crossing the departure's that keeps the departure waiting, or null.</summary>
    private static string? CrossingRunwaysReason(AircraftState other, Judged judged)
    {
        foreach (RunwayInfo pavement in judged.CrossingRunways)
        {
            if (CrossingUseReason(other, pavement, judged) is { } reason)
            {
                return reason;
            }

            if (IsArrivalInsideTheGate(other, pavement, judged.Layout))
            {
                RunwayInfo end = RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, pavement);
                return $"{other.Callsign} inside the final gate for runway {end.Designator}, which crosses runway {judged.Runway.Designator}";
            }
        }

        return null;
    }

    /// <summary>
    /// How <paramref name="other"/> uses the crossing <paramref name="pavement"/> short of the intersection: cleared for takeoff and not rolling
    /// yet, judged by the end it is cleared from and where its roll starts, or using it now (<see cref="UseReason"/>). One lining up or lined up
    /// without a takeoff clearance, or lined up with one its pilot declined, does not restrict the departure.
    /// </summary>
    private static string? CrossingUseReason(AircraftState other, RunwayInfo pavement, Judged judged)
    {
        if (IsTakeoffAboutToHappen(other) && (TakeoffClearedEnd(other, pavement) is { } cleared))
        {
            return StartsBeyondTheIntersection(other, cleared, judged)
                ? null
                : $"{other.Callsign} cleared for takeoff on runway {cleared.Designator}, short of runway {judged.Runway.Designator}";
        }

        if ((other.Phases?.CurrentPhase is LineUpPhase or LinedUpAndWaitingPhase) || RejectedTakeoff.AwaitsAnotherClearance(other))
        {
            return null;
        }

        return UseReason(other, pavement, judged);
    }

    /// <summary>
    /// Departing, landing, on or on short final to the crossing <paramref name="pavement"/>, and not past the intersection. An aircraft there only
    /// because it exited off another runway onto it (<see cref="RunwayOccupancy.IsOnExitRunway"/>) does not restrict the departure; a lander
    /// rolling out on the crossing runway itself does.
    /// </summary>
    private static string? UseReason(AircraftState other, RunwayInfo pavement, Judged judged)
    {
        RunwayInfo end = EndUsed(other, pavement);
        RunwayUseKind? kind = RunwayOccupancy.Classify(other, end, judged.Layout)?.Kind;
        bool usingIt =
            (kind is RunwayUseKind.Departing or RunwayUseKind.Landing or RunwayUseKind.OnSurface or RunwayUseKind.ShortFinal)
            && !RunwayOccupancy.IsOnExitRunway(other, end);
        return (usingIt && !HasPassedTheIntersection(other, end, judged.Runway))
            ? $"{other.Callsign} {kind} runway {end.Designator}, short of runway {judged.Runway.Designator}"
            : null;
    }

    /// <summary>
    /// The end of <paramref name="pavement"/> the aircraft uses: a takeoff's own, since its track says nothing before the roll, else the one its
    /// track is nearest.
    /// </summary>
    private static RunwayInfo EndUsed(AircraftState other, RunwayInfo pavement) =>
        (other is { IsOnGround: true, Phases.CurrentPhase: TakeoffPhase })
        && (RunwaySpawnCall.RunwayOf(other) is { } own)
        && GateTraffic.IsSamePavement(own, pavement)
            ? own
            : RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, pavement);

    /// <summary>
    /// Whether <paramref name="other"/>'s takeoff roll from <paramref name="end"/> starts past where it crosses the departure's runway.
    /// </summary>
    private static bool StartsBeyondTheIntersection(AircraftState other, RunwayInfo end, Judged judged) =>
        (RunwayDepartureSeparation.TryResolveRunwayRelation(end, judged.Runway) is { PrecedingIntersectionFt: { } intersectionFt })
        && (StartOf(other, end, judged).AlongFt > intersectionFt);

    private static RollStart StartOf(AircraftState other, RunwayInfo end, Judged judged) =>
        RollStart.Of(other, judged.Departure.Inputs with { Runway = end, Intended = null });

    /// <summary>
    /// Someone taxiing or crossing with a takeoff clearance stored for either end of the departure's runway, or for a crossing runway short of the
    /// intersection, that is within its reach (<see cref="ReachSeconds"/>) of its bar: it rolls on to the runway without asking. Not one that
    /// cannot use the clearance: held for release, with no route to a departure bar, before a runway bar it is not cleared past, or behind a
    /// departure that waits for its own clearance (<see cref="IsBehindAWaitingDeparture"/>). One that stands still or was told to hold position
    /// counts.
    /// </summary>
    private static string? StoredTakeoffReason(AircraftState other, Judged judged)
    {
        if (!IsOnItsWay(other) || other.Ground.HeldForRelease || (StoredTakeoffEnd(other, judged) is not { } end))
        {
            return null;
        }

        bool near = (StartOf(other, end, judged).SecondsToBar is { } seconds) && (seconds <= ReachSeconds(other, end, judged));
        return (near && !HasAnUnclearedRunwayBarAhead(other, judged.Layout) && !IsBehindAWaitingDeparture(other, end, judged))
            ? $"{other.Callsign} on its way to runway {end.Designator} with a takeoff clearance"
            : null;
    }

    /// <summary>Taxiing or crossing, or about to go on from a hold on the way that is satisfied.</summary>
    private static bool IsOnItsWay(AircraftState other) =>
        other.Phases?.CurrentPhase switch
        {
            TaxiingPhase or CrossingRunwayPhase => true,
            HoldingShortPhase { HoldShort.Reason: not HoldShortReason.DestinationRunway } hold => hold.Requirements.Any(r => r.IsSatisfied),
            _ => false,
        };

    /// <summary>
    /// The runway end the takeoff clearance is for: the departure's runway, or a crossing one short of the intersection; else null.
    /// </summary>
    private static RunwayInfo? StoredTakeoffEnd(AircraftState other, Judged judged) =>
        TakeoffClearedEnd(other, judged.Runway)
        ?? judged
            .CrossingRunways.Select(pavement => TakeoffClearedEnd(other, pavement))
            .FirstOrDefault(end => (end is not null) && !StartsBeyondTheIntersection(other, end, judged));

    /// <summary>
    /// How many seconds of taxi from its bar <paramref name="other"/> starts to hold the departure: <see cref="StoredTakeoffReachSeconds"/>, or,
    /// when it would owe a wake turbulence interval behind the departure on the departure's own runway, that interval, the time to the
    /// departure's liftoff and <see cref="WakeReachMarginSeconds"/>, if that is more. An interval behind the same start runs from the
    /// departure's roll (7110.65 3-9-6 NOTE 2), one from an intersection from its takeoff (3-9-7.a) and one from the other end from its
    /// departure (3-9-6.j); the reach takes the latest for all, and so holds for one from the same start up to the length of the roll too long.
    /// </summary>
    private static double ReachSeconds(AircraftState other, RunwayInfo end, Judged judged)
    {
        double wakeSeconds = GateTraffic.IsSamePavement(end, judged.Runway) ? WakeSecondsBehindTheDeparture(other, end, judged) : 0;
        return wakeSeconds > 0
            ? Math.Max(StoredTakeoffReachSeconds, wakeSeconds + SecondsToLiftoff(judged) + WakeReachMarginSeconds)
            : StoredTakeoffReachSeconds;
    }

    /// <summary>
    /// Seconds from a clearance given now to the departure's liftoff, at the latest: its line-up, if it is still to do, and its roll.
    /// </summary>
    private static double SecondsToLiftoff(Judged judged)
    {
        RollStart start = judged.Departure.Start;
        bool established = start.InPosition && !start.LiningUp;
        return TakeoffTiming.LatestRollStartSeconds(established, judged.Departure.Inputs.LagSeconds)
            + GateTiming.SecondsToAirborne(judged.Aircraft.AircraftType, GateTraffic.HeadwindKts(judged.Aircraft, judged.Departure.Inputs));
    }

    /// <summary>
    /// The wake turbulence interval <paramref name="other"/> would owe off <paramref name="end"/> were the departure rolling now; 0 for none.
    /// </summary>
    private static double WakeSecondsBehindTheDeparture(AircraftState other, RunwayInfo end, Judged judged)
    {
        double now = judged.Departure.Inputs.NowSeconds;
        var follower = JudgedDeparture.Of(other, judged.Departure.Inputs with { Runway = end, Intended = null });
        bool fromOtherEnd = !end.IsActiveEnd(judged.Runway.Designator);
        bool startsApart = fromOtherEnd || RollStart.AreApart(judged.Runway, judged.Departure.Start.AlongFt, end, follower.Start.AlongFt);
        var runway = new LeaderRunway(SamePavement: true, CentrelineFt: 0, PathsCross: true, startsApart, ThresholdsOffset: false);
        LeaderWake wake = LeaderRows.WakeOf(judged.Aircraft, follower) with
        {
            Awaited = null,
            AwaitedFromOtherEnd = null,
            Departed = new LeaderDeparture(runway, fromOtherEnd, RollStartedAtSeconds: now, AirborneAtSeconds: now),
        };
        return (WakeOwed.Behind([wake], now)?.OpensAtSeconds - now) ?? 0;
    }

    /// <summary>Whether a runway bar the aircraft is not cleared past lies on its route before its departure bar.</summary>
    private static bool HasAnUnclearedRunwayBarAhead(AircraftState other, AirportGroundLayout? layout)
    {
        int? heldAt = (other.Phases?.CurrentPhase as HoldingShortPhase)?.HoldShort.NodeId;
        return RunwayBarsAhead(other, layout).Any(bar => !bar.IsCleared && (bar.NodeId != heldAt));
    }

    /// <summary>The runway bars left on the aircraft's taxi route before its departure bar, in the order it reaches them.</summary>
    private static IEnumerable<HoldShortPoint> RunwayBarsAhead(AircraftState aircraft, AirportGroundLayout? layout)
    {
        if ((layout is null) || (aircraft.Ground.AssignedTaxiRoute is not { } route))
        {
            return [];
        }

        return Enumerable
            .Range(0, route.Segments.Count)
            .Skip(Math.Max(0, route.CurrentSegmentIndex))
            .Select(route.HoldAtSegmentEnd)
            .OfType<HoldShortPoint>()
            .TakeWhile(bar => bar.Reason != HoldShortReason.DestinationRunway)
            .Where(bar => layout.Nodes.TryGetValue(bar.NodeId, out GroundNode? node) && (node.Type == GroundNodeType.RunwayHoldShort));
    }

    /// <summary>
    /// Whether <paramref name="other"/>, bound for <paramref name="end"/>, is behind the departure or any other that waits for its clearance: bound
    /// for the same bar, for a start with no room ahead of one lined up, or giving way to it or standing still for it, directly or
    /// through others.
    /// Behind the departure it could only wait for what waits for it; behind another it would have two such queues stop each other.
    /// </summary>
    private static bool IsBehindAWaitingDeparture(AircraftState other, RunwayInfo end, Judged judged)
    {
        HashSet<string> waitedOn = WaitedOnBy(other, judged.Departure.Inputs.Aircraft);
        return WaitingDeparturesBut(other, judged)
            .Any(ahead => waitedOn.Contains(ahead.Callsign) || SharesTheBar(other, ahead) || StartsWithoutRoomAheadOf(ahead, other, end, judged));
    }

    /// <summary>Bound for, or at, one departure bar: node ids repeat across airports.</summary>
    private static bool SharesTheBar(AircraftState a, AircraftState b) =>
        (DepartureBarNodeOf(a) is { } bar)
        && (DepartureBarNodeOf(b) == bar)
        && NavigationDatabase.AirportIdsMatch(a.Ground.LayoutAirportId ?? a.AirportId, b.Ground.LayoutAirportId ?? b.AirportId);

    /// <summary>The node of the departure bar the aircraft holds at, or that its taxi route ends at; null when it has neither.</summary>
    private static int? DepartureBarNodeOf(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.DestinationRunway } held }
            ? held.NodeId
            : aircraft.Ground.AssignedTaxiRoute?.HoldShortPoints.Find(point => point.Reason == HoldShortReason.DestinationRunway)?.NodeId;

    /// <summary>
    /// Whether <paramref name="linedUp"/> stands on <paramref name="end"/> and <paramref name="other"/> would line up there behind it or
    /// too close ahead of it (<see cref="HasRoomToLineUpAhead"/>).
    /// </summary>
    private static bool StartsWithoutRoomAheadOf(AircraftState linedUp, AircraftState other, RunwayInfo end, Judged judged) =>
        (LinedUpEndOf(linedUp) is { } own) && GateTraffic.IsSameEnd(own, end) && !HasRoomToLineUpAhead(other, linedUp, end, judged);

    /// <summary>
    /// The callsigns <paramref name="aircraft"/> gives way to, or stands still for (<see cref="GroundWaitChain.ChainNext"/>), directly or through
    /// others. One that rolls along behind another does not wait on it. The ground conflict detector's own wait-for edges are not read: they are
    /// not in a snapshot.
    /// </summary>
    private static HashSet<string> WaitedOnBy(AircraftState aircraft, IReadOnlyList<AircraftState> traffic)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new Queue<AircraftState>([aircraft]);
        while (open.TryDequeue(out AircraftState? at))
        {
            string? stoodFor = GroundWaitChain.StandsStill(at) ? GroundWaitChain.ChainNext(at) : null;
            foreach (string name in new[] { at.Ground.Hold?.YieldTarget, stoodFor }.OfType<string>().Where(found.Add))
            {
                if (traffic.FirstOrDefault(other => string.Equals(other.Callsign, name, StringComparison.OrdinalIgnoreCase)) is { } next)
                {
                    open.Enqueue(next);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The other runways at the airport whose pavement physically crosses <paramref name="runway"/>'s, one end each, without those crossed before
    /// <paramref name="startFt"/> down it, where the takeoff roll starts.
    /// </summary>
    private static List<RunwayInfo> IntersectingRunways(RunwayInfo runway, double startFt)
    {
        var crossing = new List<RunwayInfo>();
        foreach (RunwayInfo candidate in RunwayOccupancy.AirportRunways(runway.AirportId))
        {
            bool alreadyListed = crossing.Exists(r => r.Id.Overlaps(candidate.Id));
            if (
                !alreadyListed
                && !RunwayDepartureSeparation.IsSamePhysicalRunway(candidate, runway)
                && (RunwayDepartureSeparation.TryResolveRunwayRelation(candidate, runway) is { Kind: RunwayRelationKind.Intersecting } relation)
                && !(relation.SucceedingIntersectionFt < startFt)
            )
            {
                crossing.Add(candidate);
            }
        }

        return crossing;
    }

    /// <summary>Whether <paramref name="other"/>, moving along <paramref name="end"/>, is past where it crosses <paramref name="runway"/>.</summary>
    private static bool HasPassedTheIntersection(AircraftState other, RunwayInfo end, RunwayInfo runway)
    {
        if (RunwayDepartureSeparation.TryResolveRunwayRelation(end, runway) is not { PrecedingIntersectionFt: { } intersectionFt })
        {
            return false;
        }

        double alongFt =
            GeoMath.AlongTrackDistanceNm(other.Position, new LatLon(end.ThresholdLatitude, end.ThresholdLongitude), end.TrueHeading)
            * GeoMath.FeetPerNm;
        return alongFt > intersectionFt;
    }

    /// <summary>
    /// An airborne arrival assigned to <paramref name="pavement"/>, low enough to be landing, inside the controller-AI crossing
    /// gate's final gate: on final within <see cref="RunwayCrossingGate.FinalGateNm"/>, or on final within
    /// <see cref="RunwayCrossingGate.TimeGateMaxNm"/> and at most <see cref="RunwayCrossingGate.FinalGateSeconds"/> from the
    /// threshold.
    /// </summary>
    private static bool IsArrivalInsideTheGate(AircraftState other, RunwayInfo pavement, AirportGroundLayout? layout)
    {
        bool arrivalToIt = !other.IsOnGround && (other.Phases?.AssignedRunway is { } assigned) && assigned.Id.Overlaps(pavement.Id);
        if (!arrivalToIt || (other.Altitude - pavement.AirportElevationFt > RunwayCrossingGate.FinalGateMaxAglFt))
        {
            return false;
        }

        RunwayInfo end = RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, pavement);
        bool insideDistance = RunwayOccupancy.IsOnFinal(other, end, layout, RunwayCrossingGate.FinalGateNm);
        bool insideTime =
            RunwayOccupancy.IsOnFinal(other, end, layout, RunwayCrossingGate.TimeGateMaxNm)
            && (RunwayOccupancy.SecondsToLandingThreshold(other, end, layout) is > 0 and <= RunwayCrossingGate.FinalGateSeconds);
        return insideDistance || insideTime;
    }

    /// <summary>
    /// The wake turbulence interval the controller-AI takeoff gate would still make the departure wait: behind every earlier
    /// departure from the runway or a parallel, in either direction (<see cref="WakeOwed.Behind"/>). Of several, the one that ends last is
    /// named.
    /// </summary>
    private static string? WakeReason(Judged judged)
    {
        double nowSeconds = judged.Departure.Inputs.NowSeconds;
        IEnumerable<LeaderWake> leaders = judged
            .Departure.Inputs.Aircraft.Where(other => !IsSameAircraft(other, judged.Aircraft))
            .Select(other => WakeOwedBy(other, judged));
        GateBlock? longest = WakeOwed.Behind(leaders, nowSeconds);
        if (longest is null)
        {
            return null;
        }

        string left = (longest.OpensAtSeconds is { } opensAt) ? $"{opensAt - nowSeconds:0} s left" : "not yet timed";
        return $"wake interval behind {longest.AircraftId}, {left} (7110.65 {longest.Rule})";
    }

    /// <summary>
    /// What the wake rules read of <paramref name="other"/>: of one whose takeoff is not about to happen
    /// (<see cref="IsTakeoffAboutToHappen"/>), or that stands behind a waiting departure, the departure it made and not the takeoff to come.
    /// </summary>
    private static LeaderWake WakeOwedBy(AircraftState other, Judged judged)
    {
        LeaderWake wake = LeaderRows.WakeOf(other, judged.Departure);
        bool awaited = IsTakeoffAboutToHappen(other) && !RunwaysStoodBehindOn(other, judged).Any();
        return awaited ? wake : wake with { Awaited = null, AwaitedFromOtherEnd = null };
    }

    /// <summary>
    /// By the phase alone: not while taxiing or crossing; holding short, at whichever bar, only with a line-up or takeoff clearance just
    /// taken there or waiting out the pilot's reaction delay, never by one merely stored on a hold nothing has satisfied; in any other
    /// phase it may be.
    /// </summary>
    private static bool IsTakeoffAboutToHappen(AircraftState other) =>
        other.Phases?.CurrentPhase switch
        {
            TaxiingPhase or CrossingRunwayPhase => false,
            HoldingShortPhase => RunwayClearance.IsGoingOnFromTheBar(other) || RunwayClearance.HasPendingEntry(other),
            _ => true,
        };
}
