using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data;

/// <summary>
/// The standard service volume class of a VHF navaid (AIM 1-1-8, TBL 1-1-1): a terminal (T) navaid serves radials out to
/// 25 NM, and a low (L) or high (H) one out to 40 NM. <see cref="NavaidServiceVolumes.FromClass"/> reads it from the CIFP
/// navaid class field (ARINC 424 field 5.35), specifically the coverage character after the VOR and DME characters.
/// </summary>
public enum NavaidServiceVolume
{
    /// <summary>A terminal (T-class) navaid: radials out to 25 NM.</summary>
    Terminal,

    /// <summary>A low-altitude (L-class) navaid: radials out to 40 NM.</summary>
    Low,

    /// <summary>A high-altitude (H-class) navaid: radials out to 40 NM.</summary>
    High,

    /// <summary>No readable class (a U-class navaid, a class field too short to hold a coverage character, or an NDB): 25 NM.</summary>
    Undefined,
}

/// <summary>Reads a navaid's standard service volume class from its ARINC 424 navaid class field.</summary>
public static class NavaidServiceVolumes
{
    private static readonly ILogger Log = SimLog.CreateLogger("NavaidServiceVolumes");

    /// <summary>
    /// The service volume an ARINC 424 navaid class (field 5.35, columns 28-32) gives: the coverage character at index 2 is
    /// 'T' for terminal, 'L' for low and 'H' for high; a 'U' (undefined) or blank character, a class field too short to hold
    /// one, and an NDB record are all <see cref="NavaidServiceVolume.Undefined"/>.
    /// </summary>
    /// <param name="isNdb">Whether the record is an NDB, whose class field carries no service volume.</param>
    /// <param name="navClass">The navaid class field as the CIFP parser reads it.</param>
    /// <returns>The service volume class.</returns>
    public static NavaidServiceVolume FromClass(bool isNdb, ReadOnlySpan<char> navClass)
    {
        if (isNdb || (navClass.Length < 3))
        {
            return NavaidServiceVolume.Undefined;
        }

        char coverage = navClass[2];
        switch (coverage)
        {
            case 'T':
                return NavaidServiceVolume.Terminal;
            case 'L':
                return NavaidServiceVolume.Low;
            case 'H':
                return NavaidServiceVolume.High;
            case ' ':
            case 'U':
                return NavaidServiceVolume.Undefined;
            default:
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.NAVAIDClassFieldWithAnUnreadable(coverage, navClass.ToString());
                }
                return NavaidServiceVolume.Undefined;
        }
    }
}

internal static partial class NavaidServiceVolumeLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "NAVAID class field with an unreadable coverage character {Coverage}: {Class}")]
    internal static partial void NAVAIDClassFieldWithAnUnreadable(this ILogger logger, char coverage, string @class);
}
