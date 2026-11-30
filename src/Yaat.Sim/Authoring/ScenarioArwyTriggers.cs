using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Authoring;

/// <summary>The runways a scenario's start-time <c>ARWY</c> triggers set, and what could not be read.</summary>
/// <param name="ActiveRunways">Airport to runway tokens, in the scenario sidecar's <c>activeRunways</c> shape; an empty list for <c>NONE</c>.</param>
/// <param name="Warnings">One entry per <c>ARWY</c> trigger whose airport or runways were refused, in trigger order.</param>
public sealed record ScenarioArwyRead(IReadOnlyDictionary<string, List<string>?> ActiveRunways, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads the runways a scenario's initialization triggers set at its start (time offset 0), as the <c>ARWY</c> command
/// would set them, for prefilling the scenario sidecar's <c>activeRunways</c>. A trigger that is not an <c>ARWY</c>, and
/// the show form that names no runways, is skipped silently; a later trigger for the same airport replaces an earlier one.
/// </summary>
public static class ScenarioArwyTriggers
{
    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioArwyTriggers");

    /// <summary>Reads <paramref name="scenario"/>'s start-time <c>ARWY</c> triggers.</summary>
    /// <param name="scenario">The scenario; its primary airport is the airport of an <c>ARWY</c> that names none.</param>
    /// <param name="navDb">The navigation data the airports and runways are checked against.</param>
    /// <returns>The runways by airport, and a warning for each trigger refused.</returns>
    public static ScenarioArwyRead Read(Scenario scenario, NavigationDatabase navDb)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(navDb);
        var runways = new Dictionary<string, List<string>?>(StringComparer.Ordinal);
        var warnings = new List<string>();
        foreach (
            InitializationTrigger trigger in (scenario.InitializationTriggers ?? []).Where(t =>
                (t.TimeOffset == 0) && (!string.IsNullOrWhiteSpace(t.Command))
            )
        )
        {
            if (CommandParser.Parse(trigger.Command).Value is not ActiveRunwaysCommand { RunwayText.Length: > 0 } arwy)
            {
                continue;
            }

            (string? airport, List<string>? tokens, string? error) = ReadOne(arwy, scenario.PrimaryAirportId, navDb);
            if ((airport is null) || (tokens is null))
            {
                Warn(warnings, $"ARWY trigger '{trigger.Command}': {error}; skipped");
                continue;
            }

            runways[airport] = tokens;
        }

        return new ScenarioArwyRead(runways, warnings);
    }

    // One ARWY's airport and runway tokens, or the refusal the command would answer with.
    private static (string? Airport, List<string>? Tokens, string? Error) ReadOne(
        ActiveRunwaysCommand arwy,
        string? primary,
        NavigationDatabase navDb
    )
    {
        if (!ActionArms.TryResolveActiveRunwayAirport(arwy.AirportId ?? primary, navDb, out string? airport, out string? airportError))
        {
            return (null, null, airportError);
        }

        ActiveRunwayParseResult parsed = ActiveRunwayListParser.ParseWithNone(airport, arwy.RunwayText, navDb);
        return parsed.IsSuccess ? (airport, [.. parsed.Runways.Select(r => r.ToToken())], null) : (null, null, parsed.Error);
    }

    private static void Warn(List<string> warnings, string message)
    {
        warnings.Add(message);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("Scenario ARWY prefill: {Warning}", message);
        }
    }
}
