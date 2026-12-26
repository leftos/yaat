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
/// would set them, for prefilling the scenario sidecar's <c>activeRunways</c> and for seeding a room at load. A trigger
/// that is not an <c>ARWY</c>, and the show form that names no runways, is skipped silently; a later trigger for the same
/// airport replaces an earlier one.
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
        return Read(scenario.InitializationTriggers, scenario.PrimaryAirportId, navDb);
    }

    /// <summary>Reads the start-time <c>ARWY</c> commands among <paramref name="triggers"/>.</summary>
    /// <param name="triggers">The scenario's initialization triggers; null reads as none.</param>
    /// <param name="primaryAirportId">The scenario's primary airport, the airport of an <c>ARWY</c> that names none.</param>
    /// <param name="navDb">The navigation data the airports and runways are checked against.</param>
    /// <returns>The runways by airport as sidecar tokens, and a warning for each trigger refused.</returns>
    public static ScenarioArwyRead Read(IEnumerable<InitializationTrigger>? triggers, string? primaryAirportId, NavigationDatabase navDb)
    {
        (List<(string Airport, IReadOnlyList<ActiveRunway> Runways)> read, List<string> warnings) = ReadAll(triggers, primaryAirportId, navDb);
        var runways = new Dictionary<string, List<string>?>(StringComparer.Ordinal);
        foreach ((string airport, IReadOnlyList<ActiveRunway> ends) in read)
        {
            runways[airport] = [.. ends.Select(r => r.ToToken())];
        }

        return new ScenarioArwyRead(runways, warnings);
    }

    /// <summary>
    /// The active runways the start-time <c>ARWY</c> commands among <paramref name="triggers"/> set, keyed by normalized
    /// airport id as a room's active runways are. A refused trigger sets nothing, and an airport set to <c>NONE</c> names
    /// no runway, so it is absent.
    /// </summary>
    /// <param name="triggers">The scenario's initialization triggers; null reads as none.</param>
    /// <param name="primaryAirportId">The scenario's primary airport, the airport of an <c>ARWY</c> that names none.</param>
    /// <param name="navDb">The navigation data the airports and runways are checked against.</param>
    /// <returns>The runways the triggers set at time 0.</returns>
    public static ActiveRunways AtStart(IEnumerable<InitializationTrigger>? triggers, string? primaryAirportId, NavigationDatabase navDb)
    {
        ActiveRunways runways = ActiveRunways.Empty;
        foreach ((string airport, IReadOnlyList<ActiveRunway> ends) in ReadAll(triggers, primaryAirportId, navDb).Read)
        {
            runways = runways.With(airport, ends);
        }

        return runways;
    }

    /// <summary>
    /// Whether the runways a scenario's start-time <c>ARWY</c> triggers set answer the mentor's active-runways load prompt:
    /// the primary airport and every airport the prompt offers each have runways in <paramref name="atStart"/>. The prompt
    /// is all or nothing, since it always shows the primary airport's row; with no airport to ask about there is nothing to
    /// show, so it counts as answered.
    /// </summary>
    /// <param name="atStart">The runways the scenario's start-time <c>ARWY</c> triggers set (<see cref="AtStart"/>).</param>
    /// <param name="primaryAirportId">The scenario's primary airport; null or blank adds no airport.</param>
    /// <param name="offeredAirports">The airports the prompt would offer.</param>
    /// <returns>True when the prompt has nothing left to ask.</returns>
    public static bool CoversPrompt(ActiveRunways atStart, string? primaryAirportId, IEnumerable<string> offeredAirports)
    {
        ArgumentNullException.ThrowIfNull(atStart);
        ArgumentNullException.ThrowIfNull(offeredAirports);
        List<string> asked = [.. string.IsNullOrWhiteSpace(primaryAirportId) ? offeredAirports : offeredAirports.Prepend(primaryAirportId)];
        var covered = new HashSet<string>(atStart.Airports, StringComparer.Ordinal);
        return asked.All(airport => covered.Contains(NavigationDatabase.NormalizeAirport(airport)));
    }

    /// <summary>
    /// The active runways a room starts a fresh scenario load on, per airport: the sidecar's entry whatever it holds
    /// (an empty list, <c>NONE</c>, included), then the runways the start-time <c>ARWY</c> triggers set, then, with no
    /// sidecar runways, the implied guess where it names every runway (<see cref="ImpliedActiveRunways.RoomDefault"/>).
    /// </summary>
    /// <param name="sidecar">The scenario's sidecar, or null when it has none.</param>
    /// <param name="atStart">The runways the scenario's start-time <c>ARWY</c> triggers set (<see cref="AtStart"/>).</param>
    /// <param name="implied">The runways the scenario implies (<see cref="ImpliedActiveRunways.For"/>).</param>
    /// <returns>The room's starting active runways.</returns>
    public static ActiveRunways StartingRunways(ScenarioSidecar? sidecar, ActiveRunways atStart, ActiveRunways implied)
    {
        ArgumentNullException.ThrowIfNull(atStart);
        ActiveRunways seeded = sidecar?.ActiveRunways ?? ImpliedActiveRunways.RoomDefault(implied);
        IEnumerable<string> named = sidecar?.ActiveRunwayTokens?.Keys ?? [];
        foreach (string airport in atStart.Airports.Except(named, StringComparer.Ordinal))
        {
            seeded = seeded.With(airport, atStart.For(airport));
        }

        return seeded;
    }

    /// <summary>
    /// The active-runways prompt's prefill: what it offers (<see cref="ImpliedActiveRunways.OfferedToMentor"/>), with each
    /// airport a start-time <c>ARWY</c> trigger sets showing the trigger's runways verbatim, so accepting the prompt as shown
    /// keeps them.
    /// </summary>
    /// <param name="offered">The runways the prompt offers.</param>
    /// <param name="atStart">The runways the scenario's start-time <c>ARWY</c> triggers set (<see cref="AtStart"/>).</param>
    /// <returns>The prompt's prefill.</returns>
    public static ActiveRunways PromptPrefill(ActiveRunways offered, ActiveRunways atStart)
    {
        ArgumentNullException.ThrowIfNull(offered);
        ArgumentNullException.ThrowIfNull(atStart);
        ActiveRunways prefill = offered;
        foreach (string airport in atStart.Airports)
        {
            prefill = prefill.With(airport, atStart.For(airport));
        }

        return prefill;
    }

    // Every start-time ARWY's airport and runways in trigger order, and a warning for each refused.
    private static (List<(string Airport, IReadOnlyList<ActiveRunway> Runways)> Read, List<string> Warnings) ReadAll(
        IEnumerable<InitializationTrigger>? triggers,
        string? primaryAirportId,
        NavigationDatabase navDb
    )
    {
        ArgumentNullException.ThrowIfNull(navDb);
        var read = new List<(string Airport, IReadOnlyList<ActiveRunway> Runways)>();
        var warnings = new List<string>();
        foreach (InitializationTrigger trigger in AtTimeZero(triggers))
        {
            if (CommandParser.Parse(trigger.Command).Value is not ActiveRunwaysCommand { RunwayText.Length: > 0 } arwy)
            {
                continue;
            }

            (string? airport, IReadOnlyList<ActiveRunway>? runways, string? error) = ReadOne(arwy, primaryAirportId, navDb);
            if ((airport is null) || (runways is null))
            {
                Warn(warnings, $"ARWY trigger '{trigger.Command}': {error}; skipped");
                continue;
            }

            read.Add((airport, runways));
        }

        return (read, warnings);
    }

    private static IEnumerable<InitializationTrigger> AtTimeZero(IEnumerable<InitializationTrigger>? triggers) =>
        (triggers ?? []).Where(t => (t.TimeOffset == 0) && (!string.IsNullOrWhiteSpace(t.Command)));

    // One ARWY's airport and runway tokens, or the refusal the command would answer with.
    private static (string? Airport, IReadOnlyList<ActiveRunway>? Runways, string? Error) ReadOne(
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
        return parsed.IsSuccess ? (airport, parsed.Runways, null) : (null, null, parsed.Error);
    }

    private static void Warn(List<string> warnings, string message)
    {
        warnings.Add(message);
        Log.ScenarioARWYPrefill(message);
    }
}

internal static partial class ScenarioArwyTriggersLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Scenario ARWY prefill: {Warning}")]
    internal static partial void ScenarioARWYPrefill(this ILogger logger, string warning);
}
