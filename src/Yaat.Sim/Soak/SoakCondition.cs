namespace Yaat.Sim.Soak;

/// <summary>
/// Opens a condition keyed by (detectorId, subjectKey). Aircraft is the callsign when the condition belongs to one
/// aircraft (driving the per-aircraft cap and the finding's aircraft list), null otherwise.
/// </summary>
public sealed record SoakConditionOpen(
    string DetectorId,
    string SubjectKey,
    string? Aircraft,
    SoakTier Tier,
    double AtSeconds,
    string Message,
    string? PeakUnit,
    string? Stack
);

/// <summary>Updates a condition that is still open: last-seen time, peak value, latest message and attached occurrences.</summary>
public sealed record SoakConditionUpdate(
    string DetectorId,
    string SubjectKey,
    double AtSeconds,
    double? PeakValue,
    string? Message,
    string? Occurrence
);
