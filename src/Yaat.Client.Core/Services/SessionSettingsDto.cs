namespace Yaat.Client.Services;

/// <summary>The <c>SessionSettingsChanged</c> event: the room's session settings.</summary>
public record SessionSettingsDto(
    string? AutoDeleteOverride,
    string? EffectiveAutoDeleteMode,
    double? DepartureAutoDeleteDistanceNm,
    int AutoAcceptDelaySeconds,
    bool AutoClearedToLand,
    Yaat.Sim.Data.Airport.AutoCrossRunwayMode AutoCrossRunwayMode,
    bool AutoPullUpToParallel,
    Yaat.Sim.Phases.Tower.AutoGoAroundReasons AutoGoArounds,
    bool RunScenarioStripMoves,
    bool AutoRejectTakeoffOnOccupiedRunway,
    bool AutoArrivalSpacingOnOccupiedRunway,
    bool ValidateDctFixes,
    bool SoloTrainingMode,
    int SoloParkingInitialCallupRatePercent,
    int SoloArrivalGeneratorRatePercent,
    int SoloGoAroundProbabilityPercent,
    bool HasSoloParkingInitialCallupSource,
    bool HasSoloArrivalGeneratorSource,
    bool RpoShowPilotSpeech,
    int CommandRunDelayMinSeconds = 0,
    int CommandRunDelayMaxSeconds = 0,
    bool LiveTrafficEnabled = false,
    int LiveTrafficCeilingFt = 0,
    string LiveTrafficFilter = "",
    // The lowest position type the solo student works, as a level code; null when unset or with no scenario.
    string? StudentLowestWorkedLevel = null,
    // The level of the student's own position, as a level code; null when the scenario has no typed student position.
    string? StudentOwnLevel = null,
    // Whether pilots in an RPO room say when they need to start down; off for a server that does not send it.
    bool PilotsSayWhenToDescend = false
);
