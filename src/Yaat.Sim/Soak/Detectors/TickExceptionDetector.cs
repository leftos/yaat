namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier A: one HardFailure finding when a tick context carries a caught tick exception. The host ends the episode on
/// the same exception; the detector only records it, with the stack in the finding's data. HardFailure is exempt from
/// the aggregator's grace period.
/// </summary>
public sealed class TickExceptionDetector(FindingAggregator aggregator) : ISoakDetector
{
    public const string DetectorId = "tick-exception";

    public string Id => DetectorId;

    public SoakTier Tier => SoakTier.HardFailure;

    public void Observe(SoakTickContext ctx)
    {
        if (ctx.TickException is not { } failure)
        {
            return;
        }

        aggregator.Open(
            new SoakConditionOpen(
                DetectorId,
                failure.Type,
                null,
                Tier,
                failure.SimTime,
                $"{failure.Type}: {failure.Message}",
                null,
                failure.StackTrace
            )
        );
        aggregator.Close(DetectorId, failure.Type, failure.SimTime);
    }

    public void Finish(SoakTickContext ctx)
    {
        // The exception is recorded and closed in the same tick, so nothing is left open.
    }
}
