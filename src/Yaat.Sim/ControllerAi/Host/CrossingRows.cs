using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>The crossing being judged: who crosses, the bar it crosses from and the runway it crosses.</summary>
internal sealed record CrossingAsked(AircraftState Crosser, HoldShortPoint Bar, RunwayInfo Pavement);

/// <summary>What the crossing gate is asked.</summary>
/// <param name="CrosserHeld">The crosser is under its own hold directive, and is never sent across.</param>
/// <param name="Question">Who crosses, and where.</param>
/// <param name="Runway">The runway with what others do on it.</param>
internal sealed record CrossingGateRows(bool CrosserHeld, CrossingQuestion Question, RunwayPicture Runway);

/// <summary>
/// Fills the core's rows for a runway crossing: who holds a takeoff clearance for the crossed runway and what is in its way, which other
/// runways the crosser could take off from, and what each aircraft is to a runway its crossing may claim. Whether the crossing is safe is
/// the core's to say (<see cref="CrossingSafety"/>), and so is who claims a runway.
/// </summary>
internal static class CrossingRows
{
    /// <summary>Everything that decides whether the aircraft may cross at the bar now.</summary>
    /// <param name="tick">The traffic.</param>
    /// <param name="crosser">The aircraft that would cross.</param>
    /// <param name="barNodeId">The crossing bar's node.</param>
    /// <returns>Null when the bar is no longer uncleared ahead of the aircraft, or its runway is not known.</returns>
    public static CrossingCheck? CheckOf(AiTickContext tick, AircraftState crosser, int barNodeId)
    {
        if (
            (AiCoordinationBus.UnclearedBar(crosser, barNodeId) is not { TargetName: { } target } bar)
            || (RunwayCrossingGate.PavementFor(target, tick.RunwaysFor(PilotContactRoster.SurfaceAirportOf(crosser))) is not { } pavement)
        )
        {
            return null;
        }

        return CheckOf(tick, new CrossingAsked(crosser, bar, pavement));
    }

    /// <summary>Everything that decides whether a crossing may be made now.</summary>
    /// <param name="tick">The traffic.</param>
    /// <param name="asked">The crossing.</param>
    /// <returns>The check, its lists sorted as the core requires.</returns>
    private static CrossingCheck CheckOf(AiTickContext tick, CrossingAsked asked)
    {
        AircraftState crosser = asked.Crosser;
        CrossingSite site = RunwayCrossingRule.CrossingSiteFor(crosser, asked.Bar, tick.LayoutFor(crosser));
        List<AircraftState> traffic = InIdOrder(tick.Snapshot);
        CrossingGateRows gate = GateOf(crosser, asked.Pavement, traffic, site);
        var byCallsign = traffic.ToDictionary(aircraft => aircraft.Callsign, StringComparer.OrdinalIgnoreCase);
        return new CrossingCheck
        {
            Question = gate.Question,
            Runway = gate.Runway,
            CrosserHeld = gate.CrosserHeld,
            CrosserToBarFt = DistanceToBarFt(crosser, asked.Bar.NodeId),
            Holders =
            [
                .. traffic.Where(other => HoldsATakeoffClearance(other, asked.Pavement)).Select(holder => HolderOf(holder, asked, byCallsign)),
            ],
            OtherRunways =
            [
                .. tick.RunwaysFor(PilotContactRoster.SurfaceAirportOf(crosser))
                    .Where(runway => !runway.Id.Overlaps(asked.Pavement.Id) && HoldsATakeoffClearance(crosser, runway))
                    .Select(runway => new OtherTakeoffRunway(
                        ClaimRunwayOf(runway.AirportId, runway),
                        UnclearedCrossingsAhead(crosser, runway).Any(bar => !Names(bar, asked.Pavement)),
                        [.. traffic.Select(other => ClaimantOf(other, asked, runway, byCallsign))]
                    )),
            ],
            WaitingOnCrosser =
            [
                .. traffic
                    .Where(other => (other != crosser) && GroundWaitChain.WaitsOn(other, crosser.Callsign, byCallsign))
                    .Select(other => other.Callsign),
            ],
        };
    }

    /// <summary>What the crossing gate is asked, wherever it is asked from.</summary>
    /// <param name="crosser">The aircraft that would cross.</param>
    /// <param name="pavement">The runway.</param>
    /// <param name="traffic">All traffic, the crosser included or not.</param>
    /// <param name="site">Where the crossing is.</param>
    /// <returns>The rows, the crosser left out of the runway's users.</returns>
    public static CrossingGateRows GateOf(AircraftState crosser, RunwayInfo pavement, IReadOnlyList<AircraftState> traffic, CrossingSite site) =>
        new(
            crosser.Ground.Hold is not null,
            RunwayUserRows.QuestionOf(crosser, pavement, site),
            RunwayUserRows.PictureOf(
                pavement,
                traffic.Where(other => !string.Equals(other.Callsign, crosser.Callsign, StringComparison.OrdinalIgnoreCase)),
                site.Layout
            )
        );

    /// <summary>The runway that crossings may claim.</summary>
    /// <param name="airport">The airport, as its FAA or its ICAO id.</param>
    /// <param name="pavement">The runway.</param>
    /// <returns>The runway, its ids in the core's form.</returns>
    public static ClaimRunway ClaimRunwayOf(string airport, RunwayInfo pavement) =>
        new(NavigationDatabase.NormalizeAirport(airport), EndIdOf(pavement.Id.End1), EndIdOf(pavement.Id.End2));

    /// <summary>
    /// The one id the core knows a runway end by: padded and in upper case, so "8r", "8R" and "08R" are one end.
    /// </summary>
    /// <param name="designator">The end, however it is written.</param>
    /// <returns>Its id.</returns>
    public static string EndIdOf(string designator) => RunwayIdentifier.NormalizeDesignator(designator).ToUpperInvariant();

    /// <summary>What each aircraft is to a runway its crossing may claim.</summary>
    /// <param name="traffic">The aircraft.</param>
    /// <param name="airport">The runway's airport, as its FAA or its ICAO id.</param>
    /// <param name="pavement">The runway.</param>
    /// <returns>A row for every aircraft, sorted as the core requires.</returns>
    public static IReadOnlyList<ClaimRow> ClaimRowsOf(IReadOnlyList<AircraftState> traffic, string airport, RunwayInfo pavement) =>
        [.. InIdOrder(traffic).Select(aircraft => ClaimRowOf(aircraft, airport, pavement))];

    private static List<AircraftState> InIdOrder(IReadOnlyList<AircraftState> traffic) =>
        [.. traffic.OrderBy(aircraft => aircraft.Callsign, StringComparer.Ordinal)];

    private static TakeoffHolder HolderOf(AircraftState holder, CrossingAsked asked, IReadOnlyDictionary<string, AircraftState> byCallsign) =>
        new(
            holder.Callsign,
            IsHeldForRelease(holder, asked.Pavement),
            GroundWaitChain.WaitsOn(holder, asked.Crosser.Callsign, byCallsign),
            GoesStraightOnto(holder, asked.Pavement),
            UnclearedCrossingsAhead(holder, asked.Pavement).Any(),
            DistanceToBarFt(holder, asked.Bar.NodeId)
        );

    private static Claimant ClaimantOf(
        AircraftState claimant,
        CrossingAsked asked,
        RunwayInfo runway,
        IReadOnlyDictionary<string, AircraftState> byCallsign
    ) =>
        new(
            ClaimRowOf(claimant, runway.AirportId, runway),
            GroundWaitChain.WaitsOn(claimant, asked.Crosser.Callsign, byCallsign),
            DistanceToBarFt(claimant, asked.Bar.NodeId),
            OwnBarOf(claimant, runway, byCallsign.Values)
        );

    private static OwnBar? OwnBarOf(AircraftState claimant, RunwayInfo runway, IEnumerable<AircraftState> traffic) =>
        NextBarNode(claimant, runway) is { } bar
            ? new OwnBar(
                DistanceToBarFt(claimant, bar.Id),
                IsOutside(claimant, bar, runway),
                [.. traffic.Where(front => HoldsUnclearedAt(front, bar.Id, runway)).Select(front => front.Callsign).Order(StringComparer.Ordinal)]
            )
            : null;

    private static ClaimRow ClaimRowOf(AircraftState aircraft, string airport, RunwayInfo pavement) =>
        new(
            aircraft.Callsign,
            aircraft.IsOnGround && NavigationDatabase.AirportIdsMatch(PilotContactRoster.SurfaceAirportOf(aircraft), airport),
            AcrossByOf(aircraft, pavement),
            ClearedBarFt(aircraft, pavement),
            ReactionDelayed.RunwaysToCross(aircraft).Any(runway => Names(runway, pavement)),
            (aircraft.Phases?.CurrentPhase is HoldingShortPhase hold) && IsCrossingBarOf(hold.HoldShort, pavement),
            BarDistanceFt(aircraft, pavement)
        );

    private static AcrossBy AcrossByOf(AircraftState aircraft, RunwayInfo pavement) =>
        aircraft.Phases?.CurrentPhase switch
        {
            CrossingRunwayPhase { RunwayId: { } crossed } when Names(crossed, pavement) => AcrossBy.Crossing,
            HoldingShortPhase hold when IsCrossingBarOf(hold.HoldShort, pavement) && IsReleased(hold) => AcrossBy.ReleasedAtItsBar,
            FollowingPhase follow when follow.CrossingClearedRunways.Any(cleared => cleared.Overlaps(pavement.Id)) => AcrossBy.Follow,
            _ => AcrossBy.None,
        };

    /// <summary>How far the aircraft has to go to the nearest cleared crossing bar of the pavement ahead on its route; null with none.</summary>
    private static double? ClearedBarFt(AircraftState aircraft, RunwayInfo pavement)
    {
        if (FollowingPhase.DrivenRouteOf(aircraft) is not { } route)
        {
            return null;
        }

        return route
            .HoldShortPoints.Where(bar => bar.IsCleared && IsCrossingBarOf(bar, pavement))
            .Select(bar => route.SegmentIndexAhead(bar.NodeId))
            .Where(index => index != int.MaxValue)
            .Min(index => (double?)route.RemainingDistanceFt(aircraft.Position, index + 1));
    }

    /// <summary>
    /// How far along the route it drives the aircraft has to go to the next hold-short node of the pavement; null when it drives
    /// none or none is ahead. A follow route lists no hold-short points, so the nodes themselves are read.
    /// </summary>
    private static double? BarDistanceFt(AircraftState aircraft, RunwayInfo pavement) =>
        NextBar(aircraft, pavement) is { } next ? next.Route.RemainingDistanceFt(aircraft.Position, next.Index + 1) : null;

    /// <summary>
    /// The next hold-short node of the pavement along the route the aircraft drives, on either side of it; null when none is ahead.
    /// </summary>
    private static GroundNode? NextBarNode(AircraftState aircraft, RunwayInfo pavement) =>
        NextBar(aircraft, pavement) is { } next ? next.Route.Segments[next.Index].Edge.ToNode : null;

    private static (TaxiRoute Route, int Index)? NextBar(AircraftState aircraft, RunwayInfo pavement)
    {
        if (FollowingPhase.DrivenRouteOf(aircraft) is not { IsComplete: false } route)
        {
            return null;
        }

        int index = route.Segments.FindIndex(Math.Max(0, route.CurrentSegmentIndex), segment => IsBarNodeOf(segment.Edge.ToNode, pavement));
        return (index < 0) ? null : (route, index);
    }

    private static bool IsBarNodeOf(GroundNode node, RunwayInfo pavement) =>
        (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } runway) && runway.Overlaps(pavement.Id);

    /// <summary>The hold is cleared, or its clearance is given and the pilot has not started across yet.</summary>
    private static bool IsReleased(HoldingShortPhase hold) =>
        hold.HoldShort.IsCleared || hold.Requirements.Any(requirement => requirement.IsSatisfied);

    /// <summary>A bar the route crosses the pavement at: a crossing's, or a controller's own hold short of the runway.</summary>
    private static bool IsCrossingBarOf(HoldShortPoint bar, RunwayInfo pavement) =>
        IsCrossingBar(bar) && (bar.TargetName is { } target) && Names(target, pavement);

    /// <summary>A runway's bar on a route that goes on across it: a crossing's, or a controller's own hold short of a runway.</summary>
    internal static bool IsCrossingBar(HoldShortPoint bar) =>
        (bar.Reason != HoldShortReason.DestinationRunway) && HoldingShortPhase.ProtectsRunway(bar);

    /// <summary>
    /// On the bar's side of the runway and further from its centreline than the bar: the bar is not one it comes off the runway at.
    /// </summary>
    private static bool IsOutside(AircraftState aircraft, GroundNode bar, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double barNm = GeoMath.SignedCrossTrackDistanceNm(bar.Position, threshold, runway.TrueHeading);
        double aircraftNm = GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading);
        return (aircraftNm * Math.Sign(barNm)) > Math.Abs(barNm);
    }

    /// <summary>
    /// The aircraft holds short at the bar, its hold not released, with no line-up or takeoff clearance for the runway, the pilot's
    /// reaction delay included. A crossing still in that delay is not looked for: its holder claims the runway itself
    /// (<see cref="RunwayClaims.Of"/>), whatever is made of the aircraft behind it.
    /// </summary>
    private static bool HoldsUnclearedAt(AircraftState aircraft, int barNodeId, RunwayInfo runway) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase hold)
        && (hold.HoldShort.NodeId == barNodeId)
        && !IsReleased(hold)
        && (RunwayClearance.ClearedEnd(aircraft, runway) is null);

    /// <summary>
    /// On the ground, not rolling yet, with a takeoff clearance for the pavement: turned into its takeoff phases, stored for the
    /// taxi, or still in the pilot's reaction delay.
    /// </summary>
    private static bool HoldsATakeoffClearance(AircraftState other, RunwayInfo pavement)
    {
        if (!other.IsOnGround || (other.Phases is not { } phases))
        {
            return false;
        }

        bool ownRunway = IsOwnRunway(phases, pavement);
        return HasTakeoffInItsPhases(phases, pavement)
            || (ownRunway && (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff }))
            || IsBeingClearedForTakeoff(other, pavement, ownRunway);
    }

    private static bool IsOwnRunway(PhaseList phases, RunwayInfo pavement) =>
        NamesPavement(phases.DepartureRunway ?? phases.AssignedRunway, pavement);

    private static bool HasTakeoffInItsPhases(PhaseList phases, RunwayInfo pavement) =>
        IsOwnRunway(phases, pavement) && HasClearedTakeoffAhead(phases);

    /// <summary>
    /// Whether a takeoff clearance for the pavement is accepted and waits out the pilot's reaction delay: one naming the runway, or
    /// naming none with the runway the holder's own or its taxi's destination.
    /// </summary>
    private static bool IsBeingClearedForTakeoff(AircraftState other, RunwayInfo pavement, bool ownRunway) =>
        ReactionDelayed
            .Commands<ClearedForTakeoffCommand>(other)
            .Any(clearance =>
                (clearance.Runway is { } named)
                    ? IsAtAirportOf(other, pavement) && pavement.Id.Contains(named)
                    : ownRunway || TaxiesTo(other, pavement)
            );

    private static bool TaxiesTo(AircraftState other, RunwayInfo pavement) =>
        (other.Phases is { DepartureRunway: null, AssignedRunway: null })
        && IsAtAirportOf(other, pavement)
        && (other.Ground.AssignedTaxiRoute is { } route)
        && route.HoldShortPoints.Exists(bar => (bar.Reason == HoldShortReason.DestinationRunway) && Names(bar, pavement));

    /// <summary>A hold for release stops the clearance from becoming takeoff phases; once it has, the hold no longer stops the takeoff.</summary>
    private static bool IsHeldForRelease(AircraftState holder, RunwayInfo pavement) =>
        holder.Ground.HeldForRelease && !((holder.Phases is { } phases) && HasTakeoffInItsPhases(phases, pavement));

    /// <summary>
    /// The holder stands at a hold short of the pavement or is lining up on it: its takeoff clearance takes it onto the runway from
    /// there, whatever its old taxi route holds later.
    /// </summary>
    private static bool GoesStraightOnto(AircraftState holder, RunwayInfo pavement) =>
        holder.Phases?.CurrentPhase switch
        {
            HoldingShortPhase hold => hold.ProtectsARunway && Names(hold.HoldShort, pavement),
            LineUpPhase or LinedUpAndWaitingPhase => true,
            _ => false,
        };

    /// <summary>
    /// The bars at which the holder must still be cleared across another runway: the one it holds at, and those ahead on the route it
    /// drives. A bar is passed from the moment its crossing is issued: it is cleared, its hold is released, or the crossing waits out
    /// the pilot's reaction delay. A bar of the pavement itself never counts, since the takeoff clearance clears it.
    /// </summary>
    private static IEnumerable<HoldShortPoint> UnclearedCrossingsAhead(AircraftState holder, RunwayInfo pavement)
    {
        List<string> issued = [.. ReactionDelayed.RunwaysToCross(holder)];
        bool Stops(HoldShortPoint bar) =>
            IsCrossingBar(bar) && !bar.IsCleared && !Names(bar, pavement) && !issued.Exists(runway => IsOfRunway(bar, runway));

        var hold = holder.Phases?.CurrentPhase as HoldingShortPhase;
        IEnumerable<HoldShortPoint> held = (hold is not null) && !IsReleased(hold) && Stops(hold.HoldShort) ? [hold.HoldShort] : [];
        TaxiRoute? route = FollowingPhase.DrivenRouteOf(holder);
        IEnumerable<HoldShortPoint> ahead =
            route?.HoldShortPoints.Where(bar =>
                (bar.NodeId != hold?.HoldShort.NodeId) && (route.SegmentIndexAhead(bar.NodeId) != int.MaxValue) && Stops(bar)
            )
            ?? [];
        return held.Concat(ahead);
    }

    /// <summary>How far the aircraft has to go to the bar along the route it drives: 0 holding at it, null when it is not ahead.</summary>
    private static double? DistanceToBarFt(AircraftState aircraft, int barNodeId)
    {
        if ((aircraft.Phases?.CurrentPhase is HoldingShortPhase hold) && (hold.HoldShort.NodeId == barNodeId))
        {
            return 0;
        }

        if (FollowingPhase.DrivenRouteOf(aircraft) is not { } route)
        {
            return null;
        }

        int index = route.SegmentIndexAhead(barNodeId);
        return (index == int.MaxValue) ? null : route.RemainingDistanceFt(aircraft.Position, index + 1);
    }

    private static bool NamesPavement(RunwayInfo? runway, RunwayInfo pavement) =>
        (runway is not null) && NavigationDatabase.AirportIdsMatch(runway.AirportId, pavement.AirportId) && runway.Id.Overlaps(pavement.Id);

    private static bool Names(HoldShortPoint bar, RunwayInfo pavement) =>
        (bar.TargetName is { } target) && RunwayIdentifier.Parse(target).Overlaps(pavement.Id);

    private static bool IsOfRunway(HoldShortPoint bar, string runway) =>
        (bar.TargetName is { } target) && RunwayIdentifier.Parse(target).Overlaps(RunwayIdentifier.Parse(runway));

    private static bool IsAtAirportOf(AircraftState aircraft, RunwayInfo pavement) =>
        NavigationDatabase.AirportIdsMatch(PilotContactRoster.SurfaceAirportOf(aircraft), pavement.AirportId);

    /// <summary>A takeoff still to come, with no line-up-and-wait before it that has no takeoff clearance.</summary>
    private static bool HasClearedTakeoffAhead(PhaseList phases) =>
        phases.Phases.Exists(phase => (phase is TakeoffPhase or HelicopterTakeoffPhase) && (phase.Status == PhaseStatus.Pending))
        && !phases.Phases.Exists(phase =>
            (phase is LinedUpAndWaitingPhase { HasTakeoffClearance: false }) && (phase.Status is PhaseStatus.Pending or PhaseStatus.Active)
        );

    private static bool Names(string runway, RunwayInfo pavement) => RunwayIdentifier.Parse(runway).Overlaps(pavement.Id);
}
