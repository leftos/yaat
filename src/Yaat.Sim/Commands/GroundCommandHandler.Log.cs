using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Commands;

internal static partial class GroundCommandHandlerLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "[TryTaxi] {Callsign}: refused — {Reason}")]
    internal static partial void TryTaxiRefused(this ILogger logger, string callsign, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryTaxi] {Callsign}: @GATE is the remark stand {Stand}")]
    internal static partial void TryTaxiGATEIsTheRemarkStand(this ILogger logger, string callsign, string stand);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: @GATE in parking area {Area}: all {Pool} pool stand(s) taken; routing toward {Stand}, cut at the ramp "
            + "edge"
    )]
    internal static partial void TryTaxiGATEInParkingAreaAll(this ILogger logger, string callsign, string area, int pool, string stand);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: @GATE in parking area {Area}: pool {Pool} of {AreaCount} stand(s){Fallback}, picked {Stand}"
    )]
    internal static partial void TryTaxiGATEInParkingAreaPool(
        this ILogger logger,
        string callsign,
        string area,
        int pool,
        int areaCount,
        string fallback,
        string stand
    );

    [LoggerMessage(Level = LogLevel.Information, Message = "[TryTaxi] {Callsign}: refused — {Reason} (pool {Pool})")]
    internal static partial void TryTaxiRefusedPool(this ILogger logger, string callsign, string reason, int pool);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: @{Prefix}*: pool {Pool} of {Matching} stand(s){Fallback}, picked {Stand}"
    )]
    internal static partial void TryTaxiPoolOfStandSPicked(
        this ILogger logger,
        string callsign,
        string prefix,
        int pool,
        int matching,
        string fallback,
        string stand
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "[TryTaxi] {Callsign}: no ground layout (departure={Dep}, destination={Dest})")]
    internal static partial void TryTaxiNoGroundLayoutDepartureDestination(this ILogger logger, string callsign, string dep, string dest);

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: refused — {Reason} (the route ends at the same hold)")]
    internal static partial void TryTaxiRefusedTheRouteEndsAt(this ILogger logger, LogLevel level, string callsign, string reason);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[TryTaxi] {Callsign}: route resolved — {SegCount} segments, {HsCount} hold-shorts [{HsDetails}], summary: {Summary}"
    )]
    internal static partial void TryTaxiRouteResolvedSegmentsHoldShorts(
        this ILogger logger,
        string callsign,
        int segCount,
        int hsCount,
        string hsDetails,
        string summary
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[TryTaxi] {Callsign}: rejecting node-reference route — {SegCount} segments for {NodeCount} drawn nodes: {Summary}"
    )]
    internal static partial void TryTaxiRejectingNodeReferenceRouteSegments(
        this ILogger logger,
        string callsign,
        int segCount,
        int nodeCount,
        string summary
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[TryTaxi] {Callsign}: zero-segment re-route via neighbor {NeighborId} to {Sigil}{Destination} ({SegCount} segments)"
    )]
    internal static partial void TryTaxiZeroSegmentReRouteVia(
        this ILogger logger,
        string callsign,
        int neighborId,
        string sigil,
        string destination,
        int segCount
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: runway crossing carried over to the new route: {PriorRwy} (phase {Phase})"
    )]
    internal static partial void TryTaxiRunwayCrossingCarriedOverTo(this ILogger logger, string callsign, string priorRwy, string phase);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[TryTaxi] {Callsign}: implicit cross of {Rwy} at node {NodeId} (already at/exiting {PriorRwy})"
    )]
    internal static partial void TryTaxiImplicitCrossOfAtNode(this ILogger logger, string callsign, string rwy, int nodeId, string priorRwy);

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: no nearest node at ({Lat:F6}, {Lon:F6})")]
    internal static partial void TryTaxiNoNearestNodeAt(this ILogger logger, LogLevel level, string callsign, double lat, double lon);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Taxi] {Callsign}: hold short of {Target} armed by TAXI inside the firm stopping distance at {Gs:F1} kt — flagged unable"
    )]
    internal static partial void TaxiHoldShortOfArmedBy(this ILogger logger, string callsign, string? target, double gs);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[TryTaxi] {Callsign}: nose {NoseFt:F0} ft from {Taxiway}, inside its {SetbackFt:F0} ft setback; holding short where it stands, "
            + "not {AheadFt:F0} ft ahead"
    )]
    internal static partial void TryTaxiNoseFtFromInsideIts(
        this ILogger logger,
        string callsign,
        double noseFt,
        string taxiway,
        double setbackFt,
        double aheadFt
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "[TryTaxi] {Callsign}: back-taxi on {Runway} names no taxiway to turn off on")]
    internal static partial void TryTaxiBackTaxiOnNamesNo(this ILogger logger, string callsign, string runway);

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: turn-off {TurnOff} is behind on {Runway}; querying the back-taxi")]
    internal static partial void TryTaxiTurnOffIsBehindOn(this ILogger logger, LogLevel level, string callsign, string turnOff, string runway);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[TryTaxi] runway designator '{Designator}' carries no runway number; its bearing is taken as 0°"
    )]
    internal static partial void TryTaxiRunwayDesignatorCarriesNoRunway(this ILogger logger, string designator);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: turns about {Shape} on {Taxiway} toward node {Other}; the route opens with {First}"
    )]
    internal static partial void TryTaxiTurnsAboutOnTowardNode(
        this ILogger logger,
        string callsign,
        TaxiTurnAboutShape shape,
        string taxiway,
        int other,
        string first
    );

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: TAXI {Taxi} refused — {Reason}")]
    internal static partial void TryTaxiTAXIRefused(this ILogger logger, LogLevel level, string callsign, string taxi, string reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: start node {Old} is not on cleared {Twy}; anchoring to nearer on-taxiway node {New}"
    )]
    internal static partial void TryTaxiStartNodeIsNotOn(this ILogger logger, string callsign, int old, string twy, int @new);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[TryTaxi] {Callsign}: start node {Old} is not on occupied {Twy}; its answer is replaced by the one from on-taxiway node {New}"
    )]
    internal static partial void TryTaxiAnswerReplacedFromOccupied(this ILogger logger, string callsign, int old, string twy, int @new);

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: refused — {Reason}")]
    internal static partial void TryTaxiRefused2(this ILogger logger, LogLevel level, string callsign, string reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: nearest node {NodeId} ({NodeType}) at ({NLat:F6}, {NLon:F6}), dist={Dist:F4}nm, path=[{Path}], "
            + "destRwy={Rwy}, destParking={Pkg}, destSpot={Spot}"
    )]
    internal static partial void TryTaxiNearestNodeAtDistNm(
        this ILogger logger,
        string callsign,
        int nodeId,
        GroundNodeType nodeType,
        double nLat,
        double nLon,
        double dist,
        string path,
        string rwy,
        string pkg,
        string spot
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: as-cleared route ({Segs} segments) does not honor the hold-short hint — {Reason}; folding [{Twys}] "
            + "into the path"
    )]
    internal static partial void TryTaxiAsClearedRouteSegmentsDoes(this ILogger logger, string callsign, int segs, string reason, string twys);

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: route resolution failed — {Reason}")]
    internal static partial void TryTaxiRouteResolutionFailed(this ILogger logger, LogLevel level, string callsign, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryTaxi] {Callsign}: {Warning}")]
    internal static partial void TryTaxiRouteWarning(this ILogger logger, string callsign, string warning);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryTaxiAuto] {Callsign}: destRwy={Rwy} destParking={Parking} destSpot={Spot}")]
    internal static partial void TryTaxiAutoDestRwyDestParkingDestSpot(this ILogger logger, string callsign, string rwy, string parking, string spot);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryReRouteTaxi] {Callsign}: keeps destination {Destination}")]
    internal static partial void TryReRouteTaxiKeepsDestination(this ILogger logger, string callsign, string destination);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryReRouteTaxi] {Callsign}: refused — {Reason}")]
    internal static partial void TryReRouteTaxiRefused(this ILogger logger, string callsign, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryReRouteTaxi] {Callsign}: same entry node {Node}, stored {Clearance} kept")]
    internal static partial void TryReRouteTaxiSameEntryNodeStoredKept(this ILogger logger, string callsign, int? node, ClearanceType clearance);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryReRouteTaxi] {Callsign}: {Warning}")]
    internal static partial void TryReRouteTaxi(this ILogger logger, string callsign, string warning);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryTaxi] {Callsign}: holding short of {Twy}; path [{Path}] {Outcome}")]
    internal static partial void TryTaxiHoldingShortOfPath(this ILogger logger, string callsign, string twy, string path, string outcome);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: as-cleared path failed ({Reason}); current-taxiway path [{Path}] {Outcome}"
    )]
    internal static partial void TryTaxiAsClearedPathFailedCurrent(this ILogger logger, string callsign, string reason, string path, string outcome);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] implied connector {Variant}: runway {Runway} has no resolvable threshold; keeping it implied"
    )]
    internal static partial void TryTaxiImpliedConnectorRunwayHasNo(this ILogger logger, string variant, string runway);

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: dropped {Count} node reference(s) already taxied past ({Dropped}); path now starts at {Head}")]
    internal static partial void TryTaxiDroppedNodeReferenceSAlready(
        this ILogger logger,
        LogLevel level,
        string callsign,
        int count,
        string dropped,
        string head
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryTaxi] CROSS {Rwy} anchors route toward far-side hold-short node {Anchor}")]
    internal static partial void TryTaxiCROSSAnchorsRouteTowardFar(this ILogger logger, string rwy, int anchor);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: bare TAXI {Rwy} resolved to the adjacent hold-short ({SegCount} segments)"
    )]
    internal static partial void TryTaxiBareTAXIResolvedToThe(this ILogger logger, string callsign, string rwy, int segCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryTaxi] {Callsign}: gate lead-out drop not applicable (path=[{Path}], failure={Kind}/{Twy})")]
    internal static partial void TryTaxiGateLeadOutDropNot(this ILogger logger, string callsign, string path, FailureKind? kind, string? twy);

    [LoggerMessage(
        Message = "[TryTaxi] {Callsign}: dropped unreachable gate lead-out taxiway {Twy} (nearest node {NodeId}, {Dist:F0} ft away); taxiing via "
            + "{Lane}"
    )]
    internal static partial void TryTaxiDroppedUnreachableGateLeadOut(
        this ILogger logger,
        LogLevel level,
        string callsign,
        string twy,
        int nodeId,
        double dist,
        string lane
    );

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: dropped contradictory path element {Dropped} to reach {Dest}")]
    internal static partial void TryTaxiDroppedContradictoryPathElementTo(
        this ILogger logger,
        LogLevel level,
        string callsign,
        string dropped,
        string dest
    );

    [LoggerMessage(Message = "[TryTaxi] {Callsign}: start does not reach {First} as cleared; missing link {Missing} — {Outcome}")]
    internal static partial void TryTaxiStartDoesNotReachAs(
        this ILogger logger,
        LogLevel level,
        string callsign,
        string first,
        string missing,
        string outcome
    );

    [LoggerMessage(
        Message = "[TryTaxi] {Callsign}: route does not reach its destination as cleared; holding short of {Missing} at node {Node} ({Summary})"
    )]
    internal static partial void TryTaxiRouteDoesNotReachIts(
        this ILogger logger,
        LogLevel level,
        string callsign,
        string missing,
        int node,
        string summary
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[CutBeforeTaxiway] {Missing}: bar #{Bar} leaves its runway; next #{Next} ({NextType}) on {Taxiway} ({Kind}): {Verdict}"
    )]
    internal static partial void CutBeforeTaxiwayBarLeavesItsRunwayNext(
        this ILogger logger,
        string missing,
        int bar,
        int next,
        GroundNodeType nextType,
        string taxiway,
        string kind,
        string verdict
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryTaxi] Cannot extend from node {EndNode} to {DestLabel}")]
    internal static partial void TryTaxiCannotExtendFromNodeTo(this ILogger logger, int endNode, string destLabel);

    [LoggerMessage(Message = "[TryTaxi] Resolved taxi route to {DestLabel} has a reversal at index {Index}: ({FromA}→{ToA}) then ({FromB}→{ToB})")]
    internal static partial void TryTaxiResolvedTaxiRouteToHas(
        this ILogger logger,
        LogLevel level,
        string destLabel,
        int index,
        int fromA,
        int toA,
        int fromB,
        int toB
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TugMove] {Callsign}: suggestion probe: planning the forced form of the refused push, not to be installed"
    )]
    internal static partial void TugMoveSuggestionProbePlanningTheForced(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TugMove] {Callsign}: tug move forced past a rule: {Override}")]
    internal static partial void TugMoveTugMoveForcedPastA(this ILogger logger, string callsign, TugForcedOverride @override);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Pushback] {Callsign}: target taxiway {Twy} at node {NodeId} ({Lat:F6}, {Lon:F6})")]
    internal static partial void PushbackTargetTaxiwayAtNode(this ILogger logger, string callsign, string twy, int nodeId, double lat, double lon);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Pushback] {Callsign}: face hint {Hint:000} magnetic ({HintTrue:F1} true) → {Facing} along {PTwy}"
    )]
    internal static partial void PushbackFaceHintMagneticTrueAlong(
        this ILogger logger,
        string callsign,
        int hint,
        double hintTrue,
        string facing,
        string pTwy
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Pushback] {Callsign}: cannot find facing taxiway '{FTwy}' near exit node")]
    internal static partial void PushbackCannotFindFacingTaxiwayNear(this ILogger logger, string callsign, string? fTwy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Pushback] {Callsign}: facing {FTwy} → {Facing} along {PTwy} (bearingToFacing={Brg:F0})")]
    internal static partial void PushbackFacingAlongBearingToFacing(
        this ILogger logger,
        string callsign,
        string? fTwy,
        string facing,
        string pTwy,
        double brg
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Pushback] {Callsign}: to marked point {Point}, forced {Forced}")]
    internal static partial void PushbackToMarkedPointForced(this ILogger logger, string callsign, string point, string forced);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Pushback] {Callsign}: to spot {Label}, explicit facing {Facing}")]
    internal static partial void PushbackToSpotExplicitFacing(this ILogger logger, string callsign, string label, string facing);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Pushback] {Callsign}: to node #{NodeId} ({Kind}), explicit facing {Facing}")]
    internal static partial void PushbackToNodeExplicitFacing(this ILogger logger, string callsign, int nodeId, TugGoalKind kind, string facing);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Pushback] {Callsign}: face heading amended to {Heading:000} ({FacingTrue:F1} true), re-planned as {Moves}"
    )]
    internal static partial void PushbackFaceHeadingAmendedToTrue(this ILogger logger, string callsign, int heading, double facingTrue, string moves);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TugMove] {Callsign}: refused, outline overlaps {Other} at the start (clearance {ClearanceFt:F1} ft, towed nose-first={Towed})"
    )]
    internal static partial void TugMoveRefusedOutlineOverlapsAtThe(
        this ILogger logger,
        string callsign,
        string other,
        double clearanceFt,
        bool towed
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Follow] {Callsign}: HOLD breaks off the follow of {Target} inside runway {Runway}'s markings; held on its crossing"
    )]
    internal static partial void FollowHOLDBreaksOffTheFollow(this ILogger logger, string callsign, string target, string? runway);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Follow] {Callsign}: HOLD breaks off the follow of {Target}")]
    internal static partial void FollowHOLDBreaksOffTheFollow2(this ILogger logger, string callsign, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LAHSO] {Callsign}: cleared to cross runway {CrossRwy}")]
    internal static partial void LAHSOClearedToCrossRunway(this ILogger logger, string callsign, string crossRwy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LAHSO] {Callsign}: hold released for an exit onto runway {Rwy}")]
    internal static partial void LAHSOHoldReleasedForExitOntoRunway(this ILogger logger, string callsign, string rwy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: CROSS {Runway} held short of {Taxiway} — the taxiway does not cross it")]
    internal static partial void CROSSHeldShortOfTheTaxiway(this ILogger logger, string callsign, string runway, string taxiway);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Follow] {Callsign}: crossing {Runway} from bar {Bar} to {Exit} along its follow route")]
    internal static partial void FollowCrossingFromBarToAlong(this ILogger logger, string callsign, RunwayIdentifier runway, int bar, int exit);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[HS] {Callsign}: hold short of {Target} ({Outcome}), unable={Unable}")]
    internal static partial void HSHoldShortOfUnable(
        this ILogger logger,
        string callsign,
        string target,
        ExplicitHoldShortOutcome outcome,
        bool unable
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[HS] {Callsign}: following, hold short of {Target}: follow route {OnFollow}, assigned route {OnAssigned}, unable={Unable}"
    )]
    internal static partial void HSFollowingHoldShortOfFollow(
        this ILogger logger,
        string callsign,
        string target,
        bool onFollow,
        bool onAssigned,
        bool unable
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Follow] {Callsign}: follow {Leader} armed behind the hold short of {Target}")]
    internal static partial void FollowFollowArmedBehindTheHold(this ILogger logger, string callsign, string leader, string target);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[TryAirTaxi] {Callsign}: runway {Rwy} is on the {Airport} layout but has no navdata record")]
    internal static partial void TryAirTaxiRunwayIsOnTheLayout(this ILogger logger, string callsign, string rwy, string airport);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TryTaxi] {Callsign}: auto-detected runway {Rwy} from final node {NodeId}")]
    internal static partial void TryTaxiAutoDetectedRunwayFromFinal(this ILogger logger, string callsign, string rwy, int nodeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[Break] {Callsign}: ignoring ground conflicts for {Duration}s")]
    internal static partial void BreakIgnoringGroundConflictsForS(this ILogger logger, string callsign, double duration);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[ClearRunway] {Callsign}: pulling forward clear of RWY node {Rwy} from hold-short of {Target}"
    )]
    internal static partial void ClearRunwayPullingForwardClearOfRWY(this ILogger logger, string callsign, int rwy, string target);

    [LoggerMessage(Level = LogLevel.Information, Message = "[Go] {Callsign}: manual takeoff roll triggered")]
    internal static partial void GoManualTakeoffRollTriggered(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Information, Message = "[Exit] {Callsign}: new exit instruction replaces the stored taxi route")]
    internal static partial void ExitNewExitInstructionReplacesThe(this ILogger logger, string callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TryTaxi] {Callsign}: on {Taxiway} edge {First}-{Second}, the route from node {Start} is refused ({Refused}) or drives back over "
            + "the edge; from node {Other} it avoids it ({Avoids}); turn about {Verdict} ({VerdictReason})"
    )]
    internal static partial void TryTaxiOnEdgeTheRouteFrom(
        this ILogger logger,
        string callsign,
        string taxiway,
        int first,
        int second,
        int start,
        bool refused,
        int other,
        bool avoids,
        string verdict,
        string verdictReason
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Pushback] {Callsign}: {FTwy} leaves {PTwy} at node {NodeId} on {Lead:F1} → facing {Facing:F1} along {AlongTwy}"
    )]
    internal static partial void PushbackLeavesAtNodeOnFacing(
        this ILogger logger,
        string callsign,
        string fTwy,
        string pTwy,
        int nodeId,
        double lead,
        double facing,
        string alongTwy
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Pushback] {Callsign}: {FTwy} leaves {PTwy} at node {NodeId} naming neither direction ({Leads}); guessing the least swing from "
            + "nose {Nose:F1} → {Facing:F1}"
    )]
    internal static partial void PushbackLeavesAtNodeNamingNeither(
        this ILogger logger,
        string callsign,
        string fTwy,
        string pTwy,
        int nodeId,
        string leads,
        double nose,
        double facing
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TugMove] {Callsign}: {MoveCount} moves ({Moves}), fromStand={FromStand}, terminus={Terminus}")]
    internal static partial void TugMoveMovesFromStandTerminus(
        this ILogger logger,
        string callsign,
        int moveCount,
        string moves,
        bool fromStand,
        string terminus
    );
}
