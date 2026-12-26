using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Sim.Authoring;

/// <summary>
/// Whether a scenario aircraft's airline flies its type, by <see cref="AirlineFleets"/> only: the airline of an airline-style
/// callsign, the flown type of a type written with element a or an equipment suffix, and a tri-state answer that is
/// definite only when the fleet data knows both the airline and the type.
/// </summary>
public static partial class ScenarioFleetRealism
{
    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioFleetRealism");

    // Three letters, then a digit: "SWA1234" is SWA's; "N123AB" is no airline's.
    [GeneratedRegex("^([A-Z]{3})\\d")]
    private static partial Regex AirlineCallsignRegex();

    /// <summary>Gets the airline an airline-style callsign names: its three letters before the first digit.</summary>
    /// <param name="callsign">The callsign as written, or null; it is trimmed and upper-cased.</param>
    /// <returns>The three-letter airline code, or null when the callsign is not airline-style.</returns>
    public static string? AirlineOf(string? callsign)
    {
        Match match = AirlineCallsignRegex().Match((callsign ?? "").Trim().ToUpperInvariant());
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// Gets the type the loader flies for a type as written, by its own split (<see cref="FlightPlanNormalization.SplitTypeAndSuffix"/>):
    /// without element a (a count, an H/J/S indicator) or an equipment suffix.
    /// </summary>
    /// <param name="type">The type as written, such as "H/B744/L" or "2H/F16", or null.</param>
    /// <returns>The upper-cased flown type, such as "B744"; empty for a blank type.</returns>
    public static string BaseType(string? type) => FlightPlanNormalization.SplitTypeAndSuffix((type ?? "").Trim()).Type;

    /// <summary>Gets whether the fleet data records the airline flying the type's base type.</summary>
    /// <param name="airline">The three-letter airline code.</param>
    /// <param name="type">The type as written; its <see cref="BaseType"/> is looked up.</param>
    /// <returns>Null unless the fleet data knows the airline and the base type; then whether the airline operates it.</returns>
    public static bool? Operates(string airline, string type)
    {
        string baseType = BaseType(type);
        if (
            (baseType.Length == 0)
            || (!AirlineFleets.TryGetTypes(airline, out IReadOnlyDictionary<string, int>? fleet))
            || (!AirlineFleets.TryGetAirlinesForType(baseType, out _))
        )
        {
            return null;
        }

        bool operates = fleet.ContainsKey(baseType);
        Log.FleetRealismOperates(airline, baseType, operates);

        return operates;
    }
}

internal static partial class ScenarioFleetRealismLog
{
    [LoggerMessage(Level = LogLevel.Trace, Message = "Fleet realism: {Airline} operates {Type}: {Operates}")]
    internal static partial void FleetRealismOperates(this ILogger logger, string airline, string type, bool operates);
}
