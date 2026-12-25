using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Stamping;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

public static partial class ProcedureFixup
{
    /// <summary>Rewrites the selected rows that offer a rewrite (<see cref="ProcedureFixupRow.IsRewrite"/>), in place.</summary>
    /// <param name="scenario">The scenario the rows were analyzed from; changed in place.</param>
    /// <param name="selected">The rows the author accepted; rows with no rewrite are ignored.</param>
    /// <returns>One change per text field rewritten; empty when nothing changed.</returns>
    public static IReadOnlyList<ProcedureFixupChange> Apply(Scenario scenario, IReadOnlyCollection<ProcedureFixupRow> selected)
    {
        var changes = new List<ProcedureFixupChange>();
        foreach (
            IGrouping<(string, ProcedureFixupField, int), ProcedureFixupRow> group in selected
                .Where(r => r.IsRewrite)
                .GroupBy(r => (r.AircraftId, r.Field, r.ItemIndex))
        )
        {
            (string aircraftId, ProcedureFixupField field, int item) = group.Key;
            string? before = ReadField(scenario, aircraftId, field, item);
            string? after = before is null ? null : Rewrite(before, [.. group]);
            if ((before is not null) && (after is not null))
            {
                WriteField(scenario, group.First(), after);
                changes.Add(new ProcedureFixupChange(aircraftId, field, item, before, after));
            }
        }

        Log.ProcedureFixupOfScenarioRewroteFields(scenario.Id, changes.Count);
        return changes;
    }

    // The rewritten text, or null when no token changed (a stale row), so the field keeps its exact text.
    private static string? Rewrite(string text, IReadOnlyList<ProcedureFixupRow> rows)
    {
        string[] original = [.. RouteTokens.Split(text)];
        string[] tokens = [.. original];
        ApplySubstitutions(tokens, rows);
        ApplyRenames(tokens, rows);
        return tokens.SequenceEqual(original, StringComparer.Ordinal) ? null : RouteTokens.Join(tokens);
    }

    private static void ApplySubstitutions(string[] tokens, IReadOnlyList<ProcedureFixupRow> rows)
    {
        foreach (ProcedureFixupRow row in rows.Where(r => r.IsSubstitution && (r.TokenIndex < tokens.Length)))
        {
            DottedToken dotted = RouteTokens.SplitDotted(tokens[row.TokenIndex]);
            if ((row.New is { } replacement) && SameName(dotted.Head, row.Old))
            {
                tokens[row.TokenIndex] = replacement + dotted.Rest;
            }
        }
    }

    private static void ApplyRenames(string[] tokens, IReadOnlyList<ProcedureFixupRow> rows)
    {
        foreach (ProcedureFixupRow row in rows.Where(r => !r.IsSubstitution))
        {
            if (row.New is not { } replacement)
            {
                continue;
            }

            foreach (int i in Indexes(row, tokens.Length))
            {
                tokens[i] = RenameSegments(tokens[i], row.Old, replacement);
            }
        }
    }

    private static IEnumerable<int> Indexes(ProcedureFixupRow row, int count)
    {
        IReadOnlyList<int> indexes = row.Occurrences.Count > 0 ? row.Occurrences : [row.TokenIndex];
        return indexes.Where(i => (i >= 0) && (i < count));
    }

    private static string RenameSegments(string token, string old, string replacement)
    {
        string[] segments = token.Split('.');
        for (int i = 0; i < segments.Length; i++)
        {
            string core = segments[i].TrimEnd(',', ';');
            if (SameName(core, old))
            {
                segments[i] = replacement + segments[i][core.Length..];
            }
        }

        return string.Join('.', segments);
    }

    private static string? ReadField(Scenario scenario, string aircraftId, ProcedureFixupField field, int item)
    {
        if (field == ProcedureFixupField.Trigger)
        {
            return scenario.InitializationTriggers.ElementAtOrDefault(item)?.Command;
        }

        if (scenario.Aircraft.FirstOrDefault(a => a.Id == aircraftId) is not { } aircraft)
        {
            return null;
        }

        return field switch
        {
            ProcedureFixupField.Route => aircraft.FlightPlan?.Route,
            ProcedureFixupField.NavigationPath => aircraft.StartingConditions.NavigationPath,
            ProcedureFixupField.Preset => aircraft.PresetCommands.ElementAtOrDefault(item)?.Command,
            _ => null,
        };
    }

    private static void WriteField(Scenario scenario, ProcedureFixupRow row, string text)
    {
        ScenarioAircraft? aircraft = scenario.Aircraft.FirstOrDefault(a => a.Id == row.AircraftId);
        switch (row.Field)
        {
            case ProcedureFixupField.Route when aircraft?.FlightPlan is { } plan:
                plan.Route = text;
                break;
            case ProcedureFixupField.NavigationPath when aircraft is not null:
                aircraft.StartingConditions.NavigationPath = text;
                break;
            case ProcedureFixupField.Preset when aircraft is not null:
                aircraft.PresetCommands[row.ItemIndex].Command = text;
                break;
            case ProcedureFixupField.Trigger:
                scenario.InitializationTriggers[row.ItemIndex].Command = text;
                break;
        }
    }
}

internal static partial class ProcedureFixupApplyLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Procedure fixup of scenario {ScenarioId} rewrote {Count} fields")]
    internal static partial void ProcedureFixupOfScenarioRewroteFields(this ILogger logger, string scenarioId, int count);
}
