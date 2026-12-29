using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Soak;

/// <summary>One soak detector's registry entry: its stable id, tier, one-line description and aggregator-bound factory.</summary>
public sealed record SoakDetectorEntry(string Id, SoakTier Tier, string Description, Func<FindingAggregator, ISoakDetector> Create);

/// <summary>
/// The ordered catalog of every soak detector. HardFailure entries come first, then Progress, then Advisory, ordinal by
/// id within each tier.
/// </summary>
public static class SoakDetectorRegistry
{
    /// <summary>Every detector entry, in fixed registry order (tier, then ordinal id).</summary>
    public static IReadOnlyList<SoakDetectorEntry> All { get; } =
    [
        new(
            CompletionAccountingDetector.DetectorId,
            SoakTier.HardFailure,
            "An aircraft that leaves the world with no completed record.",
            aggregator => new CompletionAccountingDetector(aggregator)
        ),
        new(
            PhysicsSanityDetector.DetectorId,
            SoakTier.HardFailure,
            "Per-aircraft physics sanity: non-finite state, out-of-range altitude or speed, and instant teleports.",
            aggregator => new PhysicsSanityDetector(aggregator)
        ),
        new(
            SimLogErrorDetector.DetectorId,
            SoakTier.HardFailure,
            "Captured sim-log records at Error or above.",
            aggregator => new SimLogErrorDetector(aggregator)
        ),
        new(
            TickExceptionDetector.DetectorId,
            SoakTier.HardFailure,
            "One finding when a tick context carries a caught tick exception.",
            aggregator => new TickExceptionDetector(aggregator)
        ),
        new(
            AiRejectionDetector.DetectorId,
            SoakTier.Progress,
            "The controller AI's anomaly ledger mapped into Progress findings.",
            aggregator => new AiRejectionDetector(aggregator)
        ),
        new(
            GridlockDetector.DetectorId,
            SoakTier.Progress,
            "A ground gridlock: a yield-graph cycle whose members are all held at SpeedLimit 0.",
            aggregator => new GridlockDetector(aggregator)
        ),
        new(
            StuckAircraftDetector.DetectorId,
            SoakTier.Progress,
            "An aircraft that makes no progress: a ground stall or an orphaned flight.",
            aggregator => new StuckAircraftDetector(aggregator)
        ),
        new(
            SeparationDetector.ConflictAlertId,
            SoakTier.Advisory,
            "The sim's STARS conflict-alert pairs, one Advisory condition per pair.",
            aggregator => SeparationDetector.ConflictAlert(aggregator)
        ),
        new(
            SeparationDetector.EramConflictId,
            SoakTier.Advisory,
            "The sim's ERAM conflict pairs, one Advisory condition per pair.",
            aggregator => SeparationDetector.EramConflict(aggregator)
        ),
    ];

    /// <summary>Returns the entry whose id matches <paramref name="id"/> ordinally, or null when none does.</summary>
    public static SoakDetectorEntry? Find(string id) => All.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.Ordinal));
}
