using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Scenarios;

/// <summary>
/// The facility and rating a scenario name carries in its prefix, such as "C1-OAK": one derivation shared by the Load
/// Scenario window and the Scenario Editor's browser, so their filters cannot drift.
/// </summary>
public static partial class ScenarioFacility
{
    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioFacility");

    /// <summary>The facility of a name that carries no facility prefix.</summary>
    public const string Unknown = "Unknown";

    // A rating letter and number, a dash, then the facility: "C1-OAK …" is OAK's, "S3-ZOA-NCT" ZOA's.
    [GeneratedRegex(@"^([A-Z]+\d+)-([A-Z]+)")]
    private static partial Regex NamePrefixRegex();

    /// <summary>Gets the facility a scenario name carries in its prefix.</summary>
    /// <param name="name">The scenario name, or null.</param>
    /// <returns>The prefix's facility, or <see cref="Unknown"/> when the name has no prefix.</returns>
    public static string Of(string? name)
    {
        Match match = NamePrefixRegex().Match(name ?? "");
        if ((!match.Success) && (Log.IsEnabled(LogLevel.Trace)))
        {
            Log.ScenarioNameCarriesNoFacilityPrefix(name);
        }

        return match.Success ? match.Groups[2].Value : Unknown;
    }

    /// <summary>Gets the rating and facility a scenario name carries in its prefix, such as "C1-OAK".</summary>
    /// <param name="name">The scenario name, or null.</param>
    /// <returns>The prefix's rating and facility, or <see cref="Unknown"/> when the name has no prefix.</returns>
    public static string RatingOf(string? name)
    {
        Match match = NamePrefixRegex().Match(name ?? "");
        return match.Success ? $"{match.Groups[1].Value}-{match.Groups[2].Value}" : Unknown;
    }
}

internal static partial class ScenarioFacilityLog
{
    [LoggerMessage(Level = LogLevel.Trace, Message = "Scenario name {Name} carries no facility prefix")]
    internal static partial void ScenarioNameCarriesNoFacilityPrefix(this ILogger logger, string? name);
}
