namespace Yaat.ControllerAi.Desks;

/// <summary>
/// One position's frequency: at most one transmission per tick, with a varying gap between two of them, and a think time between
/// noticing something and speaking. Each draw is a pure function of what it is for, so no random stream is carried.
/// </summary>
/// <param name="seed">The run's seed.</param>
/// <param name="positionId">The position's id.</param>
internal sealed class Pacing(ulong seed, string positionId)
{
    /// <summary>The middle of the gap between two transmissions.</summary>
    public const double MinGapSeconds = 5;

    /// <summary>How much shorter or longer than <see cref="MinGapSeconds"/> a gap can be.</summary>
    public const double GapJitterSeconds = 2;

    /// <summary>The shortest think time.</summary>
    public const double ThinkMinSeconds = 2;

    /// <summary>The think time every draw stays below.</summary>
    public const double ThinkMaxSeconds = 8;

    private const double UnitPer53Bits = 1.0 / (1UL << 53);

    private long _transmissions;

    /// <summary>When the frequency is free again; null before the first transmission.</summary>
    public double? NextTransmitAtSeconds { get; private set; }

    /// <summary>The position has spoken this tick.</summary>
    public bool TransmittedThisTick { get; private set; }

    /// <summary>Starts a tick, in which the position may speak once.</summary>
    public void BeginTick() => TransmittedThisTick = false;

    /// <summary>Whether the position may speak now.</summary>
    /// <param name="nowSeconds">The time.</param>
    /// <returns>True when it has not spoken this tick and the gap is over.</returns>
    public bool CanTransmit(double nowSeconds) => !TransmittedThisTick && ((NextTransmitAtSeconds is not { } free) || (nowSeconds >= free));

    /// <summary>Notes a transmission and draws the gap after it.</summary>
    /// <param name="nowSeconds">The time.</param>
    public void MarkTransmitted(double nowSeconds)
    {
        TransmittedThisTick = true;
        NextTransmitAtSeconds = nowSeconds + GapSeconds(seed, positionId, _transmissions);
        _transmissions++;
    }

    /// <summary>Forgets every transmission: the gaps are drawn from the first one again.</summary>
    public void Reset()
    {
        NextTransmitAtSeconds = null;
        TransmittedThisTick = false;
        _transmissions = 0;
    }

    /// <summary>The gap after one transmission.</summary>
    /// <param name="seed">The run's seed.</param>
    /// <param name="positionId">The position's id.</param>
    /// <param name="transmission">How many transmissions the position made before it.</param>
    /// <returns>Seconds until the next transmission may start.</returns>
    public static double GapSeconds(ulong seed, string positionId, long transmission)
    {
        ulong position = Mix(Mix(seed) ^ Fnv64(positionId));
        double unit = (Mix(position ^ (ulong)transmission) >> 11) * UnitPer53Bits;
        return MinGapSeconds + (((2 * unit) - 1) * GapJitterSeconds);
    }

    /// <summary>
    /// Seconds between a rule first applying to the aircraft and the position speaking to it: an FNV-1a draw on both, so no
    /// aircraft is quick under every rule.
    /// </summary>
    /// <param name="aircraftId">The aircraft's id.</param>
    /// <param name="rule">The rule's name.</param>
    /// <returns>The think time.</returns>
    public static double ThinkSeconds(string aircraftId, string rule)
    {
        uint hash = Fnv32(Fnv32(2166136261u, aircraftId), rule);
        return ThinkMinSeconds + ((ThinkMaxSeconds - ThinkMinSeconds) * (hash / 4294967296.0));
    }

    private static uint Fnv32(uint hash, string text)
    {
        foreach (char c in text)
        {
            hash = unchecked((hash ^ c) * 16777619u);
        }

        return hash;
    }

    private static ulong Fnv64(string text)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in text)
        {
            hash = unchecked((hash ^ c) * 1099511628211UL);
        }

        return hash;
    }

    /// <summary>The SplitMix64 step and finaliser: neighbouring inputs give unrelated outputs.</summary>
    private static ulong Mix(ulong value)
    {
        unchecked
        {
            value += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }
}
