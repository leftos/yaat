using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Soak;

/// <summary>The wake labels the arrival-spacing report puts on an aircraft type.</summary>
internal static class ArrivalClassification
{
    private static readonly ILogger Log = SimLog.CreateLogger("ArrivalClassification");

    /// <summary>The CWT category (A-I) of <paramref name="aircraftType"/>.</summary>
    /// <param name="aircraftType">The ICAO type designator.</param>
    /// <returns>The category letter, or null when the CWT table does not list the type.</returns>
    public static string? Cwt(string aircraftType) => WakeTurbulenceData.GetCwt(aircraftType);

    /// <summary>The coarse wake class of <paramref name="aircraftType"/>.</summary>
    /// <param name="aircraftType">The ICAO type designator.</param>
    /// <returns>The class from the CWT category, else from the engine category.</returns>
    public static WakeTurbulenceData.WakeClass WakeClass(string aircraftType) =>
        WakeTurbulenceData.WakeClassForType(aircraftType, AircraftCategorization.Categorize(aircraftType));

    /// <summary>
    /// Whether <paramref name="aircraftType"/> is a super, a heavy or a B757: CWT A to E (E is the B757). A type with no CWT
    /// category counts when its base type starts with "B75".
    /// </summary>
    /// <param name="aircraftType">The ICAO type designator.</param>
    /// <returns>True for a super, a heavy or a B757.</returns>
    public static bool IsHeavyOrB757(string aircraftType)
    {
        if (Cwt(aircraftType) is { Length: > 0 } cwt)
        {
            return char.ToUpperInvariant(cwt[0]) is >= 'A' and <= 'E';
        }

        bool b757 = AircraftState.NormalizedBaseType(aircraftType).StartsWith("B75", StringComparison.OrdinalIgnoreCase);
        Log.NoCWTCategoryForHeavyOr(aircraftType, b757);

        return b757;
    }

    /// <summary>The on-approach wake separation <paramref name="followerType"/> needs behind <paramref name="leaderType"/>.</summary>
    /// <param name="leaderType">The leader's ICAO type designator.</param>
    /// <param name="followerType">The follower's ICAO type designator.</param>
    /// <returns>NM, 0 when the pair carries no wake requirement.</returns>
    public static double WakeRequiredNm(string leaderType, string followerType) =>
        WakeTurbulenceData.OnApproachWakeSeparationNm(
            leaderType,
            AircraftCategorization.Categorize(leaderType),
            followerType,
            AircraftCategorization.Categorize(followerType)
        );
}

internal static partial class ArrivalClassificationLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "No CWT category for {Type}; heavy-or-B757 from its base type: {IsB757}")]
    internal static partial void NoCWTCategoryForHeavyOr(this ILogger logger, string type, bool isB757);
}
