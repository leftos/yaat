namespace Yaat.Sim.Soak;

/// <summary>One soak detector: observes each sim second's read-only context and reports conditions to the aggregator.</summary>
public interface ISoakDetector
{
    /// <summary>Stable detector id, e.g. "tick-exception".</summary>
    string Id { get; }

    SoakTier Tier { get; }

    /// <summary>Called once per sim-second after post-physics; must only read.</summary>
    void Observe(SoakTickContext ctx);

    /// <summary>Called once at episode end for audits and to close still-open conditions.</summary>
    void Finish(SoakTickContext ctx);
}
