using Yaat.Sim.Situation;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The quick-command list each classified <see cref="AircraftSituation"/> starts with, most frequent first, as the
/// aviation-reviewed default situation table gives them. An instruction the table annotates "(IFR)" or "(VFR)" carries
/// that flight-rules override; every other entry takes its catalog default. A list names catalog actions only, never a
/// view's display item. <see cref="AircraftSituation.Unknown"/> has no list, so an unclassified aircraft shows no quick
/// commands. Every list but <see cref="AircraftSituation.LiveTraffic"/>'s (a shadow track takes no command) opens with
/// Squawk assigned code, and every ground one with Squawk normal before it: each shows only while the transponder needs it,
/// and is then the first call. Every airborne list carries Ident right after Squawk assigned code, shown only while no
/// position owns the track. Accept handoff, Cancel handoff and Acknowledge pointout follow those rows in each of those
/// lists: Accept shows while a handoff is pending, Cancel while one is pending to a position the client
/// does not act as, and Acknowledge while a pointout is to it. Hand off to the student follows them, shown only while another
/// position owns the track with no handoff pending. <c>UserPreferences</c> inserts the first three into stored lists once, at
/// preferences version 2, Ident at version 5 and Hand off to the student at version 11.
/// Every list that carries Maintain altitude lists it IFR only with Altitude… (VFR only) right after
/// it, and the Pattern, Final and VFR arrival inbound lists carry Altitude… just before Land; preferences version 3 brings
/// stored lists the same rows. The VFR flight following and VFR departure lists carry the Radar's Draw route… right after
/// Draw heading…, which follows Fly heading; the VFR arrival inbound list carries both just before Altitude…. The Pattern
/// and Final lists carry the same two rows VFR only (IFR aircraft in either do not get them by default), also just before
/// Altitude…; no IFR list carries Draw route…. Preferences version 8 brings stored VFR lists the rows their defaults gained.
/// The Holding on ground, Taxiing and Holding short lists carry Push back past… after their taxi entries; preferences version
/// 9 brings it to stored ones. The VFR flight following list carries the five pattern entries, which show only while the
/// aircraft has no destination; preferences version 10 brings them to a stored one in place of Expect approach. The Taxiing list
/// carries Line up and wait right after Cleared for takeoff, as the Holding short list does; preferences version 12 brings it to a
/// stored one.
/// </summary>
public static class QuickCommandDefaults
{
    /// <summary>Every situation's default list; <see cref="AircraftSituation.Unknown"/> is absent.</summary>
    public static IReadOnlyDictionary<AircraftSituation, IReadOnlyList<QuickCommandEntry>> Lists { get; } =
        new Dictionary<AircraftSituation, IReadOnlyList<QuickCommandEntry>>
        {
            [AircraftSituation.AtParking] =
            [
                Entry(MenuIds.SquawkNormal),
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.GroundAirTaxi),
                Entry(MenuIds.GroundPushback),
                Entry(MenuIds.GroundTaxiPreset),
                Entry(MenuIds.GroundDrawTaxiRoute),
                Entry(MenuIds.GroundPushbackTo),
                Entry(MenuIds.CoordinationCheckReleaseWindow),
            ],
            [AircraftSituation.PushingBack] =
            [
                Entry(MenuIds.SquawkNormal),
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.GroundHoldPosition),
                Entry(MenuIds.GroundPushRoute),
            ],
            [AircraftSituation.HoldingOnGround] =
            [
                Entry(MenuIds.SquawkNormal),
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.GroundAirTaxi),
                Entry(MenuIds.GroundResumeTaxi),
                Entry(MenuIds.GroundDrawTaxiRoute),
                Entry(MenuIds.GroundFollow),
                Entry(MenuIds.GroundGiveWay),
                Entry(MenuIds.GroundCrossRunway),
                Entry(MenuIds.GroundPushPast),
            ],
            [AircraftSituation.Taxiing] =
            [
                Entry(MenuIds.SquawkNormal),
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.GroundHoldPosition),
                Entry(MenuIds.GroundResumeTaxi),
                Entry(MenuIds.GroundHoldShort),
                Entry(MenuIds.GroundCrossRunway),
                Entry(MenuIds.GroundFollow),
                Entry(MenuIds.GroundGiveWay),
                Entry(MenuIds.GroundBreakConflict),
                Entry(MenuIds.GroundPushPast),
                Entry(MenuIds.TowerClearedForTakeoff),
                Entry(MenuIds.TowerLineUpAndWait),
                Entry(MenuIds.TowerCancelTakeoff),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            // One list for every bar: takeoff and LUAW show only where the sim would take them, and Cross and Resume taxi only at
            // a bar that is not the departure runway's (the sim refuses RES there).
            [AircraftSituation.HoldingShort] =
            [
                Entry(MenuIds.SquawkNormal),
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.TowerClearedForTakeoff),
                Entry(MenuIds.TowerLineUpAndWait),
                Entry(MenuIds.GroundCrossRunway),
                Entry(MenuIds.GroundAirTaxi),
                Entry(MenuIds.GroundResumeTaxi),
                Entry(MenuIds.GroundHoldShort),
                Entry(MenuIds.GroundPushPast),
            ],
            [AircraftSituation.LinedUp] =
            [
                Entry(MenuIds.SquawkNormal),
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.TowerClearedForTakeoff),
                Entry(MenuIds.TowerCancelTakeoff),
                Entry(MenuIds.GroundDrawTaxiRoute),
            ],
            [AircraftSituation.Departing] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.HeadingFly),
                Entry(MenuIds.HeadingDraw),
                Ifr(MenuIds.AltitudeMaintain),
                Vfr(MenuIds.AltitudeVfr),
                Ifr(MenuIds.ProceduresClimbViaSid),
                Entry(MenuIds.NavigationDirectTo),
                Entry(MenuIds.SpeedAssign),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.IfrEnroute] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.HeadingFly),
                Entry(MenuIds.HeadingDraw),
                Ifr(MenuIds.AltitudeMaintain),
                Vfr(MenuIds.AltitudeVfr),
                Entry(MenuIds.NavigationDirectTo),
                Entry(MenuIds.SpeedAssign),
                Entry(MenuIds.HoldPattern),
                Ifr(MenuIds.ApproachClearedExpected),
                Entry(MenuIds.ProceduresCrossFix),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.IfrArrival] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Ifr(MenuIds.ProceduresDescendViaStar),
                Ifr(MenuIds.AltitudeMaintain),
                Vfr(MenuIds.AltitudeVfr),
                Entry(MenuIds.SpeedAssign),
                Entry(MenuIds.HeadingFly),
                Entry(MenuIds.HeadingDraw),
                Entry(MenuIds.NavigationDirectTo),
                Entry(MenuIds.ApproachExpect),
                Ifr(MenuIds.ApproachClearedExpected),
                Entry(MenuIds.HoldPattern),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.VfrFlightFollowing] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.ApproachReportTrafficInSight),
                Entry(MenuIds.HeadingFly),
                Entry(MenuIds.HeadingDraw),
                Entry(MenuIds.RouteDraw),
                Ifr(MenuIds.AltitudeMaintain),
                Vfr(MenuIds.AltitudeVfr),
                Entry(MenuIds.NavigationDirectTo),
                Entry(MenuIds.PatternEnterLeftDownwind),
                Entry(MenuIds.PatternEnterRightDownwind),
                Entry(MenuIds.PatternEnterLeftBase),
                Entry(MenuIds.PatternEnterRightBase),
                Entry(MenuIds.PatternEnterFinal),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.Approach] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Ifr(MenuIds.ApproachClearedExpected),
                Entry(MenuIds.ApproachCleared),
                Ifr(MenuIds.AltitudeMaintain),
                Vfr(MenuIds.AltitudeVfr),
                Entry(MenuIds.SpeedAssign),
                Entry(MenuIds.ApproachReportFieldInSight),
                Ifr(MenuIds.ApproachClearedVisual),
                Entry(MenuIds.TowerClearedToLand),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            // A VFR hold (VfrHoldPhase, AirspaceBoundaryHoldPhase) also classifies as Holding, so the IFR defaults are
            // followed by VFR-tagged pattern entries rather than a different mapping.
            [AircraftSituation.Holding] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Ifr(MenuIds.ApproachClearedExpected),
                Ifr(MenuIds.ApproachCleared),
                Ifr(MenuIds.ApproachReportFieldInSight),
                Ifr(MenuIds.ApproachClearedVisual),
                Entry(MenuIds.NavigationDirectTo),
                Ifr(MenuIds.AltitudeMaintain),
                Vfr(MenuIds.AltitudeVfr),
                Vfr(MenuIds.PatternEnterLeftDownwind),
                Vfr(MenuIds.PatternEnterRightDownwind),
                Vfr(MenuIds.PatternEnterLeftBase),
                Vfr(MenuIds.PatternEnterRightBase),
                Vfr(MenuIds.PatternEnterFinal),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.Pattern] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.TowerClearedToLand),
                Entry(MenuIds.TowerClearedOption),
                Entry(MenuIds.TowerTouchAndGo),
                Entry(MenuIds.TowerStopAndGo),
                Entry(MenuIds.TowerLowApproach),
                Entry(MenuIds.PatternFollow),
                Entry(MenuIds.PatternExtend),
                Entry(MenuIds.PatternShortApproach),
                Entry(MenuIds.PatternLeft360),
                Entry(MenuIds.PatternRight360),
                Entry(MenuIds.PatternTurnBase),
                Entry(MenuIds.TowerGoAround),
                Vfr(MenuIds.HeadingDraw),
                Vfr(MenuIds.RouteDraw),
                Vfr(MenuIds.AltitudeVfr),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.Final] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.TowerClearedToLand),
                Entry(MenuIds.TowerClearedOption),
                Entry(MenuIds.TowerTouchAndGo),
                Entry(MenuIds.TowerStopAndGo),
                Entry(MenuIds.TowerLowApproach),
                Entry(MenuIds.TowerGoAround),
                Entry(MenuIds.TowerCancelLanding),
                Entry(MenuIds.SpeedFinalApproach),
                Entry(MenuIds.TowerExitLeft),
                Entry(MenuIds.TowerExitRight),
                Vfr(MenuIds.HeadingDraw),
                Vfr(MenuIds.RouteDraw),
                Vfr(MenuIds.AltitudeVfr),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.RolloutExit] =
            [
                Entry(MenuIds.SquawkNormal),
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.TowerExitLeft),
                Entry(MenuIds.TowerExitRight),
                Entry(MenuIds.GroundAirTaxi),
                Entry(MenuIds.GroundCrossRunway),
                Entry(MenuIds.GroundDrawTaxiRoute),
            ],
            [AircraftSituation.GoAround] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.HeadingFly),
                Entry(MenuIds.HeadingDraw),
                Ifr(MenuIds.AltitudeMaintain),
                Vfr(MenuIds.AltitudeVfr),
                Ifr(MenuIds.ApproachClearedExpected),
                Ifr(MenuIds.ApproachCleared),
                Ifr(MenuIds.ApproachReportFieldInSight),
                Ifr(MenuIds.ApproachClearedVisual),
                Vfr(MenuIds.PatternEnterLeftDownwind),
                Vfr(MenuIds.PatternEnterRightDownwind),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.LiveTraffic] = [Entry(MenuIds.LiveTrafficAssume), Entry(MenuIds.LiveTrafficAssumeAndTrack)],
            [AircraftSituation.VfrArrivalInbound] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.PatternEnterLeftDownwind),
                Entry(MenuIds.PatternEnterRightDownwind),
                Entry(MenuIds.PatternEnterLeftBase),
                Entry(MenuIds.PatternEnterRightBase),
                Entry(MenuIds.PatternEnterFinal),
                Entry(MenuIds.ApproachReportWhen),
                Entry(MenuIds.TowerClearedToLand),
                Entry(MenuIds.PatternFollow),
                Entry(MenuIds.HeadingDraw),
                Entry(MenuIds.RouteDraw),
                Vfr(MenuIds.AltitudeVfr),
                Entry(MenuIds.GroundLandHelicopter),
            ],
            [AircraftSituation.VfrDeparting] =
            [
                Entry(MenuIds.SquawkAssigned),
                Entry(MenuIds.SquawkIdent),
                Entry(MenuIds.TrackAcceptHandoff),
                Entry(MenuIds.TrackCancelHandoff),
                Entry(MenuIds.TrackAcknowledgePointout),
                Entry(MenuIds.TrackHandoffToStudent),
                Entry(MenuIds.HeadingFly),
                Entry(MenuIds.HeadingDraw),
                Entry(MenuIds.RouteDraw),
                Entry(MenuIds.NavigationOnCourse),
                Ifr(MenuIds.AltitudeMaintain),
                Vfr(MenuIds.AltitudeVfr),
                Entry(MenuIds.ApproachReportWhen),
                Entry(MenuIds.PatternMakeLeftTraffic),
                Entry(MenuIds.PatternMakeRightTraffic),
                Entry(MenuIds.GroundLandHelicopter),
            ],
        };

    /// <summary>The default list for <paramref name="situation"/>; empty for <see cref="AircraftSituation.Unknown"/>.</summary>
    public static IReadOnlyList<QuickCommandEntry> For(AircraftSituation situation) =>
        Lists.TryGetValue(situation, out IReadOnlyList<QuickCommandEntry>? list) ? list : [];

    /// <summary>
    /// True when <paramref name="entries"/> is <paramref name="situation"/>'s default list, entry for entry; an empty list
    /// is the default for <see cref="AircraftSituation.Unknown"/>.
    /// </summary>
    public static bool IsDefault(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> entries) => entries.SequenceEqual(For(situation));

    private static CatalogQuickCommandEntry Entry(string id) => new(id, null);

    private static CatalogQuickCommandEntry Ifr(string id) => new(id, MenuFlightRules.IfrOnly);

    private static CatalogQuickCommandEntry Vfr(string id) => new(id, MenuFlightRules.VfrOnly);
}
