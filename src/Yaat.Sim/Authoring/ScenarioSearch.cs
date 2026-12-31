using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>
/// Search and Replace over scenario documents: finds aircraft by field conditions, plans a replacement
/// without changing anything, applies a plan in place, and reports the route issues a plan adds to the aircraft it changes.
/// </summary>
public static partial class ScenarioSearch
{
    /// <summary>The route check's refusal when navigation data is not loaded.</summary>
    public const string NavigationNotLoadedText = "Navdata is not loaded, so routes can't be checked.";

    /// <summary>The plan error of a replacement aimed at the scenario name.</summary>
    public const string ScenarioNameNotReplacedText = "The scenario name can be searched but not replaced.";

    /// <summary>The plan error of an Add of an empty preset command.</summary>
    public const string EmptyPresetText = "Enter a command to add.";

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioSearch");

    /// <summary>Finds the aircraft of every source that the filter selects.</summary>
    /// <param name="sources">The documents searched; left unchanged.</param>
    /// <param name="filter">The conditions.</param>
    /// <returns>The hits in source and document order, or the error that stopped the search.</returns>
    public static ScenarioSearchResult Find(IEnumerable<ScenarioSearchSource> sources, ScenarioSearchFilter filter)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(filter);
        (List<Matched> matched, string? error) = Match(sources, filter);
        if (error is not null)
        {
            return new ScenarioSearchResult([], error);
        }

        List<ScenarioSearchHit> hits =
        [
            .. matched.Select(m => new ScenarioSearchHit(m.Source.Copy, m.Source.Document.Scenario.Name, m.Aircraft.Id, m.Aircraft.AircraftId)),
        ];
        Log.SearchMatchedAircraft(hits.Count);

        return new ScenarioSearchResult(hits, null);
    }

    /// <summary>
    /// Works out a replacement over the aircraft the filter selects, changing nothing. A selected aircraft whose value the
    /// replacement leaves as it was gets no change; one it cannot be written to gets a skipped change with its reason.
    /// </summary>
    /// <param name="sources">The documents searched; left unchanged.</param>
    /// <param name="filter">The conditions selecting the aircraft.</param>
    /// <param name="spec">What is written.</param>
    /// <param name="now">The time a new preset command's id is made at.</param>
    /// <param name="random">The random source of new preset command ids.</param>
    /// <returns>The changes, or the error that stopped the plan.</returns>
    public static ScenarioReplacePlan Plan(
        IEnumerable<ScenarioSearchSource> sources,
        ScenarioSearchFilter filter,
        ScenarioReplaceSpec spec,
        DateTimeOffset now,
        Random random
    )
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(random);
        (Replacer? replacer, string? error) = Replacer.Create(spec);
        if (replacer is null)
        {
            return new ScenarioReplacePlan([], error);
        }

        (List<Matched> matched, string? searchError) = Match(sources, filter);
        if (searchError is not null)
        {
            return new ScenarioReplacePlan([], searchError);
        }

        var changes = new List<ScenarioChange>();
        try
        {
            foreach (Matched m in matched)
            {
                AddChanges(m, replacer, () => ScenarioIdGenerator.Create(now, random), changes);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new ScenarioReplacePlan(
                [],
                $"The find pattern \"{spec.Find}\" took longer than {MatchTimeout.TotalSeconds:0} s, so the search stopped. Try a simpler pattern."
            );
        }

        Log.PlannedChangesToOverAircraft(changes.Count, spec.Field, matched.Count);

        return new ScenarioReplacePlan(changes, null);
    }

    /// <summary>
    /// Applies one copy's changes to its scenario in place, matching each aircraft by its document id and each preset command
    /// by its id; skipped changes, and changes whose aircraft or command the scenario no longer has, are not applied.
    /// </summary>
    /// <param name="scenario">The copy's scenario, changed in place.</param>
    /// <param name="copy">
    /// The ref the changes were planned on: the scenario's own copy, or, for a new working copy made from a mirror, that
    /// mirror's ref. Rows planned on any other ref are not applied.
    /// </param>
    /// <param name="changes">The plan's changes, of any copies.</param>
    /// <returns>The number of changes applied.</returns>
    public static int Apply(Scenario scenario, ScenarioCopyRef copy, IEnumerable<ScenarioChange> changes)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(changes);
        int applied = 0;
        var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ScenarioChange change in changes)
        {
            ScenarioAircraft? aircraft =
                ((change.Kind == ScenarioChangeKind.Skipped) || (change.Copy != copy))
                    ? null
                    : scenario.Aircraft.Find(a => string.Equals(a.Id, change.AircraftId, StringComparison.Ordinal));
            if ((aircraft is not null) && ApplyOne(aircraft, change))
            {
                applied++;
                if (change.Field == ScenarioSearchField.Callsign)
                {
                    renames[change.OldValue ?? ""] = change.NewValue ?? "";
                }
            }
        }

        // Every callsign the replace wrote, carried into the strip references keyed to the old ones, in this one apply.
        if (renames.Count > 0)
        {
            StripCallsignRename.Rename(scenario, renames);
        }

        Log.AppliedChangesTo(applied, scenario.Id);

        return applied;
    }

    /// <summary>
    /// Runs the scenario validator over each aircraft the changes touch, before and after its changes, and reports the
    /// findings present after and absent before; an aircraft whose findings did not grow reports none. Changes nothing.
    /// </summary>
    /// <param name="sources">The documents the changes were planned over, unapplied.</param>
    /// <param name="changes">The plan's changes; skipped ones are ignored.</param>
    /// <param name="navigation">
    /// The loaded navigation data (<see cref="NavigationDatabase.InstanceOrNull"/>), only a gate: null refuses the check, and
    /// the validator itself reads <see cref="NavigationDatabase.Instance"/>.
    /// </param>
    /// <returns>The new issues, or <see cref="NavigationNotLoadedText"/> as the refusal.</returns>
    public static ScenarioRouteCheck CheckRoutes(
        IEnumerable<ScenarioSearchSource> sources,
        IReadOnlyList<ScenarioChange> changes,
        NavigationDatabase? navigation
    )
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(changes);
        if (navigation is null)
        {
            return new ScenarioRouteCheck([], NavigationNotLoadedText);
        }

        var issues = new List<ScenarioRouteIssue>();
        foreach (ScenarioSearchSource source in sources)
        {
            IEnumerable<IGrouping<string, ScenarioChange>> byAircraft = changes
                .Where(c => (c.Kind != ScenarioChangeKind.Skipped) && (c.Copy == source.Copy))
                .GroupBy(c => c.AircraftId, StringComparer.Ordinal);
            foreach (IGrouping<string, ScenarioChange> group in byAircraft)
            {
                ScenarioAircraft? aircraft = source.Document.Scenario.Aircraft.Find(a => string.Equals(a.Id, group.Key, StringComparison.Ordinal));
                if (aircraft is not null)
                {
                    issues.AddRange(NewIssues(source, aircraft, group));
                }
            }
        }

        Log.RouteCheckFoundNewIssues(issues.Count);

        return new ScenarioRouteCheck(issues, null);
    }

    // The findings on a throwaway copy of the aircraft with its changes applied, less the findings it already had (as a multiset).
    private static List<ScenarioRouteIssue> NewIssues(ScenarioSearchSource source, ScenarioAircraft aircraft, IEnumerable<ScenarioChange> changes)
    {
        Scenario scenario = source.Document.Scenario;
        var before = new Dictionary<(ScenarioEditIssueSeverity, string, string?, string), int>();
        foreach (ScenarioEditIssue issue in ScenarioEditChecks.ValidatorFindings(scenario, aircraft))
        {
            before[KeyOf(issue)] = before.GetValueOrDefault(KeyOf(issue)) + 1;
        }

        ScenarioAircraft probe = JsonSerializer.Deserialize<ScenarioAircraft>(JsonSerializer.Serialize(aircraft))!;
        Apply(
            new Scenario
            {
                Id = scenario.Id,
                Name = scenario.Name,
                Aircraft = [probe],
            },
            source.Copy,
            changes
        );
        var added = new List<ScenarioRouteIssue>();
        foreach (ScenarioEditIssue issue in ScenarioEditChecks.ValidatorFindings(scenario, probe))
        {
            int had = before.GetValueOrDefault(KeyOf(issue));
            if (had > 0)
            {
                before[KeyOf(issue)] = had - 1;
            }
            else
            {
                added.Add(new ScenarioRouteIssue(source.Copy, probe.Id, probe.AircraftId, issue));
            }
        }

        return added;
    }

    private static (ScenarioEditIssueSeverity, string, string?, string) KeyOf(ScenarioEditIssue issue) =>
        (issue.Severity, issue.Field, issue.PresetId, issue.Message);

    private static void AddChanges(Matched m, Replacer replacer, Func<string> newId, List<ScenarioChange> changes)
    {
        ScenarioSearchSource source = m.Source;
        ScenarioAircraft aircraft = m.Aircraft;
        ScenarioSearchField field = replacer.Spec.Field;
        if (field != ScenarioSearchField.PresetCommands)
        {
            string? old = ScenarioSearchFields.Get(source.Document.Scenario, aircraft, field);
            string next = replacer.ReplaceValue(old ?? "");
            if (ScenarioSearchFields.SameValue(field, old ?? "", next))
            {
                return;
            }

            string? reason = ScenarioSearchFields.SkipReason(aircraft, field, next);
            ScenarioChangeKind kind = (reason is null) ? ScenarioChangeKind.Set : ScenarioChangeKind.Skipped;
            changes.Add(new ScenarioChange(source.Copy, aircraft.Id, aircraft.AircraftId, field, kind, null, old, next, reason));
        }
        else if (replacer.Spec.Mode == ScenarioReplaceMode.Add)
        {
            string command = replacer.Spec.NewValue.Trim();
            changes.Add(
                new ScenarioChange(source.Copy, aircraft.Id, aircraft.AircraftId, field, ScenarioChangeKind.AddPreset, newId(), null, command, null)
            );
        }
        else
        {
            AddPresetChanges(m, replacer, changes);
        }
    }

    private static void AddPresetChanges(Matched m, Replacer replacer, List<ScenarioChange> changes)
    {
        ScenarioAircraft aircraft = m.Aircraft;
        foreach (PresetCommand preset in aircraft.PresetCommands)
        {
            string next = replacer.ReplaceCommand(preset.Command);
            if (!string.Equals(next, preset.Command, StringComparison.Ordinal))
            {
                changes.Add(
                    new ScenarioChange(
                        m.Source.Copy,
                        aircraft.Id,
                        aircraft.AircraftId,
                        ScenarioSearchField.PresetCommands,
                        ScenarioChangeKind.Set,
                        preset.Id,
                        preset.Command,
                        next,
                        null
                    )
                );
            }
        }
    }

    private static bool ApplyOne(ScenarioAircraft aircraft, ScenarioChange change)
    {
        string value = change.NewValue ?? "";
        if (change.Kind == ScenarioChangeKind.AddPreset)
        {
            aircraft.PresetCommands.Add(new PresetCommand { Id = change.PresetId ?? "", Command = value });
            return true;
        }

        if (change.Field == ScenarioSearchField.PresetCommands)
        {
            PresetCommand? preset = aircraft.PresetCommands.Find(p => string.Equals(p.Id, change.PresetId, StringComparison.Ordinal));
            preset?.Command = value;

            return preset is not null;
        }

        if ((change.Field == ScenarioSearchField.ScenarioName) || (ScenarioSearchFields.SkipReason(aircraft, change.Field, value) is not null))
        {
            return false;
        }

        ScenarioSearchFields.Set(aircraft, change.Field, value);
        return true;
    }

    private static Regex NewRegex(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);

    private static (List<Matched> Matched, string? Error) Match(IEnumerable<ScenarioSearchSource> sources, ScenarioSearchFilter filter)
    {
        (List<CompiledCondition>? conditions, string? error) = Compile(filter);
        if (conditions is null)
        {
            return ([], error);
        }

        var matched = new List<Matched>();
        foreach (ScenarioSearchSource source in sources)
        {
            Scenario scenario = source.Document.Scenario;
            foreach (ScenarioAircraft aircraft in scenario.Aircraft)
            {
                try
                {
                    if (Selects(conditions, filter.Join, scenario, aircraft))
                    {
                        matched.Add(new Matched(source, aircraft));
                    }
                }
                catch (RegexMatchTimeoutException ex)
                {
                    return ([], TimeoutText(conditions, ex, aircraft, scenario));
                }
            }
        }

        return (matched, null);
    }

    private static (List<CompiledCondition>? Conditions, string? Error) Compile(ScenarioSearchFilter filter)
    {
        var compiled = new List<CompiledCondition>();
        for (int i = 0; i < filter.Conditions.Count; i++)
        {
            ScenarioSearchCondition condition = filter.Conditions[i];
            bool testsEmptiness = condition.Operator is ScenarioSearchOperator.IsEmpty or ScenarioSearchOperator.IsNotEmpty;
            if (!testsEmptiness && string.IsNullOrEmpty(condition.Value))
            {
                continue;
            }

            try
            {
                Regex? regex = (condition.IsRegex && !testsEmptiness) ? NewRegex(CompiledCondition.PatternOf(condition)) : null;
                compiled.Add(new CompiledCondition(i + 1, condition, regex));
            }
            catch (ArgumentException ex)
            {
                return (
                    null,
                    $"Condition {i + 1} ({ScenarioSearchFields.LabelOf(condition.Field)}): "
                        + $"\"{condition.Value}\" is not a valid regular expression: {ex.Message}"
                );
            }
        }

        return (compiled, null);
    }

    private static bool Selects(List<CompiledCondition> conditions, ScenarioSearchJoin join, Scenario scenario, ScenarioAircraft aircraft)
    {
        if (conditions.Count == 0)
        {
            return true;
        }

        bool test(CompiledCondition c) => c.Matches(ScenarioSearchFields.Get(scenario, aircraft, c.Condition.Field));
        return (join == ScenarioSearchJoin.All) ? conditions.All(test) : conditions.Any(test);
    }

    private static string TimeoutText(List<CompiledCondition> conditions, RegexMatchTimeoutException ex, ScenarioAircraft aircraft, Scenario scenario)
    {
        CompiledCondition? slow = conditions.FirstOrDefault(c => string.Equals(c.Regex?.ToString(), ex.Pattern, StringComparison.Ordinal));
        string which = (slow is null) ? "A condition" : $"Condition {slow.Number} ({ScenarioSearchFields.LabelOf(slow.Condition.Field)})";
        string value = slow?.Condition.Value ?? ex.Pattern;
        string limit = $"took longer than {MatchTimeout.TotalSeconds:0} s on {aircraft.AircraftId} in {scenario.Name}";
        return $"{which}: the pattern \"{value}\" {limit}; the search stopped.";
    }
}

internal static partial class ScenarioSearchLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Search matched {Count} aircraft")]
    internal static partial void SearchMatchedAircraft(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Planned {Count} changes to {Field} over {Matched} aircraft")]
    internal static partial void PlannedChangesToOverAircraft(this ILogger logger, int count, ScenarioSearchField field, int matched);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Applied {Count} changes to {ScenarioId}")]
    internal static partial void AppliedChangesTo(this ILogger logger, int count, string scenarioId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Route check found {Count} new issues")]
    internal static partial void RouteCheckFoundNewIssues(this ILogger logger, int count);
}
