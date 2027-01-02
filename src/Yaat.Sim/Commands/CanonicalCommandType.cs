namespace Yaat.Sim.Commands;

public enum CanonicalCommandType
{
    FlyHeading,
    TurnLeft,
    TurnRight,
    RelativeLeft,
    RelativeRight,
    FlyPresentHeading,
    ClimbMaintain,
    DescendMaintain,
    Speed,
    ForceSpeedFinal,
    Squawk,
    SquawkVfr,
    SquawkNormal,
    SquawkStandby,
    Ident,
    RandomSquawk,
    SquawkAll,
    SquawkNormalAll,
    SquawkStandbyAll,
    DirectTo,
    AppendDirectTo,
    Delete,
    Assume,
    Unassume,
    Pause,
    Unpause,
    SimRate,
    Wait,
    WaitDistance,
    Timer,
    Bookmark,
    LineUpAndWait,
    ClearedForTakeoff,
    CancelTakeoffClearance,
    GoAround,
    ClearedToLand,
    LandAndHoldShort,
    CancelLandingClearance,
    ForceLanding,
    TouchAndGo,
    StopAndGo,
    LowApproach,
    ClearedForOption,

    // Pattern commands
    EnterLeftDownwind,
    EnterRightDownwind,
    EnterLeftCrosswind,
    EnterRightCrosswind,
    EnterLeftBase,
    EnterRightBase,
    EnterFinal,
    MakeLeftTraffic,
    MakeRightTraffic,
    TurnCrosswind,
    TurnDownwind,
    TurnBase,
    ExtendPattern,
    MakeShortApproach,
    MakeLeft360,
    MakeRight360,
    MakeLeft270,
    MakeRight270,
    CircleAirport,
    PatternSize,
    MakeNormalApproach,
    Cancel270,
    MakeLeftSTurns,
    MakeRightSTurns,
    OffsetLeftPattern,
    OffsetRightPattern,
    Plan270,

    // Hold commands
    HoldPresentPosition360Left,
    HoldPresentPosition360Right,
    HoldPresentPositionHover,
    HoldAtFixLeft,
    HoldAtFixRight,
    HoldAtFixHover,

    // Ground commands
    Pushback,
    PushbackMulti,
    ForcedPushback,
    ForcedPushbackMulti,
    PushbackPast,
    Taxi,
    TaxiAuto,
    HoldPosition,
    Resume,
    CrossRunway,
    HoldShort,
    AssignRunway,
    FollowGround,
    GiveWay,
    ExitLeft,
    ExitRight,
    ExitTaxiway,
    TaxiAll,
    BreakConflict,
    ClearRunway,
    Go,

    // Helicopter commands
    AirTaxi,
    Land,
    ClearedTakeoffPresent,

    // Spawn control
    Add,
    SpawnNow,
    SpawnDelay,

    // Hold for release (departure-release control, airport-scoped)
    HoldForRelease,
    DisarmHoldForRelease,
    ReleaseDeparture,

    // Active runways (room state, airport-scoped)
    ActiveRunways,

    // Call For Release release-time window (aircraft-scoped, alert-only)
    Cfr,

    // Track operations
    SetActivePosition,
    TrackAircraft,
    DropTrack,
    InitiateHandoff,
    ForceHandoff,
    AcceptHandoff,
    CancelHandoff,
    AcceptAllHandoffs,
    InitiateHandoffAll,
    PointOut,
    Acknowledge,
    RejectPointout,
    RetractPointout,
    ConvertPointout,
    ForceQuicklook,
    ForceQuicklookClear,
    AcknowledgeConflictAlert,
    InhibitConflictAlert,
    SuppressConflictAlert,
    InhibitDuplicateBeacon,
    PilotReportedAltitude,
    LeaderDirection,
    JRing,
    Cone,
    GhostTrack,
    RepositionToLocation,
    RepositionMove,
    Annotate,
    Scratchpad1,
    Scratchpad2,
    TemporaryAltitude,
    Cruise,
    OnHandoff,
    OnHoldShort,
    OnTheGo,
    CancelAutoDelete,
    Contact,
    FrequencyChangeApproved,
    ClearedBravoAirspace,
    AcknowledgePilotContact,
    SayAgain,
    SayAgainUnaddressed,
    SayStandByUnaddressed,

    // Coordination
    CoordinationRelease,
    CoordinationHold,
    CoordinationRecall,
    CoordinationAcknowledge,
    CoordinationAutoAck,
    CoordinationDelete,
    CoordinationReorder,
    CoordinationModify,

    // Broadcast
    Say,
    SaySpeed,
    SayMach,
    SayExpectedApproach,
    SayAltitude,
    SayHeading,
    SayPosition,

    // Navigation (continued)
    ForceDirectTo,
    AppendForceDirectTo,
    TurnLeftDirectTo,
    TurnRightDirectTo,

    // Approach commands
    ExpectApproach,
    ClearedApproach,
    JoinApproach,
    ClearedApproachStraightIn,
    JoinApproachStraightIn,
    ClearedApproachForce,
    JoinApproachForce,
    JoinFinalApproachCourse,
    JoinStar,
    JoinAirway,

    // Military training routes (DoD AP/1B; FAA JO 7110.65 §9-2-6)
    ClearedIntoMilitaryRoute,
    MaintainMilitaryRouteAltitudes,
    ClearedOutOfMilitaryRoute,
    SayExitFixEstimate,

    // Aerial refueling (DoD AP/1B chapter 5; FAA JO 7110.65 §9-2-13)
    ClearedToConductRefueling,

    JoinRadialOutbound,
    JoinRadialInbound,
    HoldingPattern,
    PositionTurnAltitudeClearance,
    PositionTurnAltitudeClearanceForce,
    ClimbVia,
    DescendVia,
    CrossFix,
    DepartFix,
    ListApproaches,
    ClearedVisualApproach,
    ClearedVisualApproachForce,
    Follow,
    FollowForce,
    KeepTrafficOffWing,
    ReportFieldInSight,
    ReportFieldInSightForced,
    ReportTrafficInSight,
    ReportTrafficInSightForced,
    Report,
    SafetyAlert,
    WakeAdvisory,
    ResumeNormalSpeed,
    ResumePublishedSpeed,
    ReduceToFinalApproachSpeed,
    DeleteSpeedRestrictions,
    Expedite,
    NormalRate,
    Mach,
    SpeedMax,

    // Force (immediate override) commands
    ForceHeading,
    ForceAltitude,
    ForceSpeed,
    Warp,
    WarpGround,

    // Queue
    DeleteQueuedCommands,
    ShowQueuedCommands,

    // Consolidation
    Consolidate,
    ConsolidateFull,
    Deconsolidate,

    // Flight plan amendments
    ChangeDestination,
    CreateFlightPlan,
    CreateVfrFlightPlan,
    CreateAbbreviatedFlightPlan,
    SetRemarks,
    Note,
    CancelIfr,

    // Strip operations
    StripMove,
    StripScan,
    StripDelete,
    StripOffset,
    HalfStripCreate,
    HalfStripAmend,
    HalfStripDelete,
    HalfStripMove,
    HalfStripOffset,
    HalfStripSlide,
    SeparatorCreate,
    SeparatorDelete,
    SeparatorEdit,
    SeparatorMove,
    RackSort,
    BlankCreate,
    BlankDelete,

    // vTDLS (Pre-Departure Clearance lifecycle)
    TdlsQueue,
    TdlsSend,
    TdlsWilco,
    TdlsDump,
    TdlsOpsConfig,

    // Turn rate
    SetTurnRate,

    // ASDE-X display state (CRC-equivalent mutations issued from the YAAT terminal)
    AsdexScratchpad1,
    AsdexScratchpad2,
    AsdexCallsign,
    AsdexBeaconCode,
    AsdexCategory,
    AsdexAircraftType,
    AsdexFix,
    AsdexTagTarget,
    AsdexTerminate,
    AsdexSuspend,
    AsdexUnsuspend,
    AsdexInhibitAlerts,
    AsdexEnableAllAlerts,

    // Ground re-route that keeps the taxi destination (RTAXI); appended last so no stored value shifts
    ReRouteTaxi,

    // Ground taxi to the flight-plan-remark gate (TTP), expanded to TAXI ... @GATE at parse time; appended last so no stored value shifts
    TaxiToParking,

    // Airborne proceed on course (OC): rejoin the filed route at the next fix ahead, else direct to the destination;
    // appended last so no stored value shifts
    OnCourse,

    // VFR remain outside Bravo airspace (RMOB [minutes]), FAA 7110.65 §7-9-2.a; appended last so no stored value shifts
    RemainOutsideBravo,

    // Descend via the STAR, except maintain a speed until a fix (DVXM), 7110.65 §5-7-2.e; appended last so no stored value shifts
    DescendViaExceptSpeed,

    // Maintain present altitude (PA): CM at the present altitude rounded toward the direction of travel; appended last so no
    // stored value shifts
    PresentAltitude,

    // Cancel a pattern entry's or CVA's "at or above" altitude (CNCLALT); appended last so no stored value shifts
    CancelAltitudeRestriction,

    // Move a blank strip by id, keeping its text and ink (BLANKM); appended last so no stored value shifts
    BlankMove,

    // Monitor a position on the ground without checking in (MON), FAA 7110.65 §2-1-17.e; appended last so no stored value shifts
    Monitor,
}
