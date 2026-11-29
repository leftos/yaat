using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// Several replacements planned as one, in order, without changing the sources: the filter selects the aircraft once,
/// over the sources as they are; each replacement is planned over in-memory copies holding only those aircraft and applied
/// to them, so the next one works on its result; the changes come back merged to one per aircraft field (or preset
/// command), from the original value to the final one, and a field the chain leaves as it was gets none.
/// </summary>
public static class ScenarioReplaceChain
{
    /// <summary>Plans the replacements in order over the sources.</summary>
    /// <param name="sources">The documents searched; left unchanged.</param>
    /// <param name="filter">The conditions selecting the aircraft, over the sources as they are.</param>
    /// <param name="specs">The replacements, in the order they apply.</param>
    /// <param name="now">The time new preset command ids are made at.</param>
    /// <param name="random">The random source of new preset command ids.</param>
    /// <returns>The merged changes, or the first error that stopped a search or a plan.</returns>
    public static ScenarioReplacePlan Plan(
        IReadOnlyList<ScenarioSearchSource> sources,
        ScenarioSearchFilter filter,
        IReadOnlyList<ScenarioReplaceSpec> specs,
        DateTimeOffset now,
        Random random
    )
    {
        ScenarioSearchResult found = ScenarioSearch.Find(sources, filter);
        if (found.Error is not null)
        {
            return new ScenarioReplacePlan([], found.Error);
        }

        var hitCopies = new HashSet<ScenarioCopyRef>(found.Hits.Select(h => h.Copy));
        List<ScenarioSearchSource> working = [.. sources.Where(s => hitCopies.Contains(s.Copy)).Select(s => Selected(s, found.Hits))];
        var all = new ScenarioSearchFilter([], ScenarioSearchJoin.All);
        var steps = new List<ScenarioChange>();
        foreach (ScenarioReplaceSpec spec in specs)
        {
            ScenarioReplacePlan step = ScenarioSearch.Plan(working, all, spec, now, random);
            if (step.Error is not null)
            {
                return step;
            }

            foreach (ScenarioSearchSource source in working)
            {
                ScenarioSearch.Apply(source.Document.Scenario, source.Copy, step.Changes);
            }

            steps.AddRange(step.Changes);
        }

        return new ScenarioReplacePlan(Merge(steps), null);
    }

    // A copy of the source's document holding only the aircraft the search selected in it.
    private static ScenarioSearchSource Selected(ScenarioSearchSource source, IReadOnlyList<ScenarioSearchHit> hits)
    {
        var ids = new HashSet<string>(hits.Where(h => h.Copy == source.Copy).Select(h => h.AircraftId), StringComparer.Ordinal);
        var copy = ScenarioDocument.Read(source.Document.Write());
        copy.Scenario.Aircraft.RemoveAll(a => !ids.Contains(a.Id));
        return new ScenarioSearchSource(source.Copy, copy);
    }

    // One change per (copy, aircraft, field, preset): the first step's old value and the last step's new value; a skipped
    // step is kept only for a key no step changed, and a key whose final value is its original one is dropped.
    private static List<ScenarioChange> Merge(List<ScenarioChange> steps)
    {
        var merged = new List<ScenarioChange>();
        foreach (IGrouping<(ScenarioCopyRef, string, ScenarioSearchField, string?), ScenarioChange> group in steps.GroupBy(KeyOf))
        {
            List<ScenarioChange> made = [.. group.Where(c => c.Kind != ScenarioChangeKind.Skipped)];
            if (made.Count == 0)
            {
                merged.Add(group.First());
                continue;
            }

            ScenarioChange first = made[0];
            ScenarioChange last = made[^1];
            if (!string.Equals(first.OldValue, last.NewValue, StringComparison.Ordinal))
            {
                merged.Add(first with { NewValue = last.NewValue });
            }
        }

        return merged;
    }

    private static (ScenarioCopyRef, string, ScenarioSearchField, string?) KeyOf(ScenarioChange change) =>
        (change.Copy, change.AircraftId, change.Field, change.PresetId);
}
