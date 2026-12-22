namespace Yaat.Sim;

/// <summary>
/// The ERAM radar-target symbol (CRC <c>EramTargetSymbolType</c>, docs/crc/eram.md Table 1). The values are CRC's wire integers.
/// </summary>
public enum EramTargetSymbolType
{
    /// <summary>An uncorrelated strong primary return.</summary>
    UncorrelatedPrimaryStrong = 0,

    /// <summary>An uncorrelated weak primary return.</summary>
    UncorrelatedPrimaryWeak = 1,

    /// <summary>A correlated primary return (a tracked target with no beacon reply).</summary>
    CorrelatedPrimary = 2,

    /// <summary>An uncorrelated beacon.</summary>
    UncorrelatedBeacon = 3,

    /// <summary>A correlated beacon.</summary>
    CorrelatedBeacon = 4,

    /// <summary>A correlated beacon in single-sensor (ASR) coverage, eligible for reduced separation.</summary>
    ReducedSeparation = 5,

    /// <summary>A beacon that is identing.</summary>
    IdentingBeacon = 6,

    /// <summary>A Mode C intruder: an uncorrelated Mode C beacon inside the MCI altitude band.</summary>
    Mci = 7,

    /// <summary>A 1200 (VFR) beacon outside the MCI band.</summary>
    Vfr = 8,
}
