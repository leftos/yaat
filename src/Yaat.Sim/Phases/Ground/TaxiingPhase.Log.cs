using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

internal static partial class TaxiingPhaseLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "[Taxi] {Callsign}: waits on the stand {Stand}, its first turn is blocked")]
    internal static partial void TaxiWaitsOnTheStandIts(this ILogger logger, string callsign, string stand);

    [LoggerMessage(Level = LogLevel.Information, Message = "[Taxi] {Callsign}: wait on the stand {Stand} over")]
    internal static partial void TaxiWaitOnTheStandOver(this ILogger logger, string callsign, string? stand);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: left the stand with its after-push call unmade; plan dropped")]
    internal static partial void TaxiLeftTheStandWithIts(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: started at the destination hold-short, nothing to taxi")]
    internal static partial void TaxiStartedAtTheDestinationHold(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: held where it stands at the {Area} ramp edge, nothing to taxi")]
    internal static partial void TaxiHeldWhereItStandsAt(this ILogger logger, string callsign, string area);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Taxi] {Callsign}: OnStart but route is {State}")]
    internal static partial void TaxiOnStartButRouteIs(this ILogger logger, string callsign, string state);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: started, {SegCount} segments, first target node {NodeId} at ({Lat:F6}, {Lon:F6})"
    )]
    internal static partial void TaxiStartedSegmentsFirstTargetNode(
        this ILogger logger,
        string callsign,
        int segCount,
        int nodeId,
        double lat,
        double lon
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: late init in OnTick (groundLayout {HasLayout})")]
    internal static partial void TaxiLateInitInOnTickGroundLayout(this ILogger logger, string callsign, string hasLayout);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: route-end speed re-planned to {Speed:F1}kt")]
    internal static partial void TaxiRouteEndSpeedRePlanned(this ILogger logger, string callsign, double speed);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: OnEnd ({Status})")]
    internal static partial void TaxiOnEnd(this ILogger logger, string callsign, PhaseStatus status);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: pull-up bar {NodeId} cleared or passed, speed cap {Cap:F1}kt lifted")]
    internal static partial void TaxiPullUpBarClearedOr(this ILogger logger, string callsign, int nodeId, double cap);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: pull-up bar {NodeId} not ahead and uncleared, or no layout; no braking at the hand-off"
    )]
    internal static partial void TaxiPullUpBarNotAhead(this ILogger logger, string callsign, int nodeId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: pull-up hand-off brakes to {Target:F2}kt at {Rate:F1}kt/s for bar {NodeId}'s stop"
    )]
    internal static partial void TaxiPullUpHandOffBrakes(this ILogger logger, string callsign, double target, double rate, int nodeId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: pull-up hand-off already past node {NodeId}, advance to segment {Next}/{Total}"
    )]
    internal static partial void TaxiPullUpHandOffAlready(this ILogger logger, string callsign, int nodeId, int next, int total);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] no navdata runway for the bar #{NodeId} at {Airport} ({RunwayId}); its nose depth past the marking is not read"
    )]
    internal static partial void TaxiNoNavdataRunwayForThe(this ILogger logger, int nodeId, string airport, RunwayIdentifier runwayId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Taxi] {Callsign}: no nameable target for hold short {Target}; unable call not made")]
    internal static partial void TaxiNoNameableTargetForHold(this ILogger logger, string callsign, string? target);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Taxi] {Callsign}: hold short of {Target} is inside the firm stopping distance at {Gs:F1} kt as the crossing hands over — unable"
    )]
    internal static partial void TaxiHoldShortOfIsInside(this ILogger logger, string callsign, string? target, double gs);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Taxi] {Callsign}: hold short of {Target} flagged unable is makeable now at {Gs:F1}kt — keeping its painted stop"
    )]
    internal static partial void TaxiHoldShortOfFlaggedUnable(this ILogger logger, string callsign, string? target, double gs);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Taxi] {Callsign}: hold short of {Target} at {Gs:F1}kt — its set-back stop {ToStop:F1}ft ahead lies inside the {Flown:F1}ft "
            + "flown stop, the wingtip envelope {ToEnvelope:F1}ft ahead does not; moving the stop to the firm-rate stop"
    )]
    internal static partial void TaxiHoldShortOfAtKt(
        this ILogger logger,
        string callsign,
        string? target,
        double gs,
        double toStop,
        double flown,
        double toEnvelope
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Taxi] {Callsign}: hold short of {Target} unmakeable or window at {Gs:F1}kt — its painted stop {Painted:F1}ft "
            + "ahead lies past the {Flown:F1}ft flown stop, so it is kept"
    )]
    internal static partial void TaxiHoldShortOfUnmakeableOr(
        this ILogger logger,
        string callsign,
        string? target,
        double gs,
        double painted,
        double flown
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Taxi] {Callsign}: hold short of {Target} unmakeable or window at {Gs:F1}kt — stopping {Ahead:F0}ft ahead, "
            + "{ToNode:F0}ft short of node {NodeId}"
    )]
    internal static partial void TaxiHoldShortOfUnmakeableOr2(
        this ILogger logger,
        string callsign,
        string? target,
        double gs,
        double ahead,
        double toNode,
        int nodeId
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Taxi] {Callsign}: SetupCurrentSegment — no current segment (index={Idx})")]
    internal static partial void TaxiSetupCurrentSegmentNoCurrentSegmentIndex(this ILogger logger, string callsign, int idx);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: holding short of {Target} at its set-back stop, segment {SegIdx}, "
            + "{Segs} segment(s) short of node {NodeId} (reason {Reason})"
    )]
    internal static partial void TaxiHoldingShortOfAtIts(
        this ILogger logger,
        string callsign,
        string? target,
        int segIdx,
        int segs,
        int nodeId,
        HoldShortReason reason
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: firm braking at {Rate:F1}kt/s for bar {NodeId}, {Gs:F2}kt with {ToStopFt:F1}ft to its stop"
    )]
    internal static partial void TaxiFirmBrakingAtKtS(this ILogger logger, string callsign, double rate, int nodeId, double gs, double toStopFt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] route starts at hold-short node {NodeId} ({Target}, cleared={Cleared})")]
    internal static partial void TaxiRouteStartsAtHoldShort(this ILogger logger, int nodeId, string? target, bool cleared);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Taxi] {Callsign}: stopped dead short of {Target} at node {NodeId}, nose {ToStop:F1} ft from the holding position marking "
            + "at {Speed:F1} kt: no brake rate made the line"
    )]
    internal static partial void TaxiStoppedDeadShortOfAt(
        this ILogger logger,
        string callsign,
        string? target,
        int nodeId,
        double toStop,
        double speed
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Taxi] {Callsign}: nose {PastFt:F0} ft past the hold line for {Target}, braking from {Speed:F1} kt"
    )]
    internal static partial void TaxiNoseFtPastTheHold(this ILogger logger, string callsign, double pastFt, string? target, double speed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Taxi] {Callsign}: nose {PastFt:F0} ft past the hold line for {Target}, stationary")]
    internal static partial void TaxiNoseFtPastTheHold2(this ILogger logger, string callsign, double pastFt, string? target);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Taxi] {Callsign}: route starts on the uncleared hold-short of {Target} at node {NodeId} with the nose already past its "
            + "marking at {Speed:F1} kt: stopping at the firm rate"
    )]
    internal static partial void TaxiRouteStartsOnTheUncleared(this ILogger logger, string callsign, string? target, int nodeId, double speed);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: nose over the marking of the start-node bar of {Target} at node {NodeId} at {Speed:F1} kt: "
            + "stopping at the firm rate"
    )]
    internal static partial void TaxiNoseOverTheMarkingOf(this ILogger logger, string callsign, string? target, int nodeId, double speed);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: turned about and reached node {NodeId} on segment 0, turn about done")]
    internal static partial void TaxiTurnedAboutAndReachedNode(this ILogger logger, string callsign, int nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: no give-way point for {Target} ({Reason}): stopping where it is")]
    internal static partial void TaxiNoGiveWayPointFor(this ILogger logger, string callsign, string target, string? reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: giving way to {Target} at node {NodeId}, {ToStop:F1} ft from its stop (the give-way point clear of "
            + "its track {GiveWay:F1} ft, the next node a held arrival stops at {NodeStop:F1} ft), {Speed:F1} kt, {Braking} braking"
    )]
    internal static partial void TaxiGivingWayToAtNode(
        this ILogger logger,
        string callsign,
        string target,
        int nodeId,
        double toStop,
        double giveWay,
        double nodeStop,
        double speed,
        GroundStopBraking.StopBraking braking
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: giving way to {Target}, stopped {Seconds:F0} s: asking for instructions")]
    internal static partial void TaxiGivingWayToStoppedS(this ILogger logger, string callsign, string target, double seconds);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: arrived at node {NodeId} (seg {SegIdx}/{SegCount}) gs={Gs:F2}")]
    internal static partial void TaxiArrivedAtNodeSegGs(this ILogger logger, string callsign, int nodeId, int segIdx, int segCount, double gs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: hold-short node {NodeId} occupied by another aircraft, waiting")]
    internal static partial void TaxiHoldShortNodeOccupiedBy(this ILogger logger, string callsign, int nodeId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: hold short at node {NodeId} (target {Target}, reason {Reason}) gsAtArrival={Gs:F2}"
    )]
    internal static partial void TaxiHoldShortAtNodeTarget(
        this ILogger logger,
        string callsign,
        int nodeId,
        string? target,
        HoldShortReason reason,
        double gs
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: advance segment {Prev}→{Next}/{Total} pos=({Lat:F6},{Lon:F6}) hdg={Hdg:F1} ias={Ias:F1}"
    )]
    internal static partial void TaxiAdvanceSegmentPosHdgIas(
        this ILogger logger,
        string callsign,
        int prev,
        int next,
        int total,
        double lat,
        double lon,
        double hdg,
        double ias
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: route complete after {SegCount} segments")]
    internal static partial void TaxiRouteCompleteAfterSegments(this ILogger logger, string callsign, int segCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: {Stand} in {Area} freed, but the taxi to it was refused: {Reason}")]
    internal static partial void TaxiInFreedButTheTaxi(this ILogger logger, string callsign, string stand, string area, string? reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: {Stand} in {Area} freed during the taxi; continuing to it")]
    internal static partial void TaxiInFreedDuringTheTaxi(this ILogger logger, string callsign, string stand, string area);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: holding on {Lane} at the {Area} ramp, no stand free — reporting")]
    internal static partial void TaxiHoldingOnAtTheRamp(this ILogger logger, string callsign, string? lane, string area);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Taxi] {Callsign}: taxi route lost (it could not be rebuilt on restore); stopped{Where}, {NextPhase} next"
    )]
    internal static partial void TaxiTaxiRouteLostItCould(this ILogger logger, string callsign, string where, string nextPhase);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Taxi] {Callsign}: taxi route lost (it could not be rebuilt on restore); holding in position{Where}"
    )]
    internal static partial void TaxiTaxiRouteLostItCould2(this ILogger logger, string callsign, string where);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: nose-at-spot stop at {Spot} — centroid {Along:F0}ft along the route from spot node "
            + "({Dist:F0}ft straight, half-length {Half:F0}ft), hdg {Hdg:F0} against last leg {Leg} bearing {LegBrg:F0}"
    )]
    internal static partial void TaxiNoseAtSpotStopAt(
        this ILogger logger,
        string callsign,
        string spot,
        double along,
        double dist,
        double half,
        double hdg,
        string leg,
        double legBrg
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Taxi] {Callsign}: holding short at route start node {NodeId} (target {Target}, reason {Reason})"
    )]
    internal static partial void TaxiHoldingShortAtRouteStart(
        this ILogger logger,
        string callsign,
        int nodeId,
        string? target,
        HoldShortReason reason
    );

    [LoggerMessage(
        Level = LogLevel.Trace,
        Message = "[Taxi] {Callsign}: seg {SegIdx}/{SegCount} on {Taxiway}, target node {NodeId}, dist={Dist:F4}nm, gs={Gs:F1}kts, hdg={Hdg:F0}"
    )]
    internal static partial void TaxiSegOnTargetNodeDist(
        this ILogger logger,
        string callsign,
        int segIdx,
        int segCount,
        string taxiway,
        int nodeId,
        double dist,
        double gs,
        double hdg
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Taxi] {Callsign}: departure clearance {Type} applied at route end (rolling={Rolling})")]
    internal static partial void TaxiDepartureClearanceAppliedAtRoute(this ILogger logger, string callsign, ClearanceType type, bool rolling);
}
