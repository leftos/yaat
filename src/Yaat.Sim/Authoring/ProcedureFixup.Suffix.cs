using Yaat.Sim.Commands;
using Yaat.Sim.Commands.Arguments;

namespace Yaat.Sim.Authoring;

public static partial class ProcedureFixup
{
    private static ProcedureFixupRow? SuffixRow(ProcedureFixupRow template, string rest, Procedure current)
    {
        string suffix = rest.TrimStart('.').Split('.')[0];
        if (suffix.Length == 0)
        {
            return null;
        }

        ProcedureFixupRow row = template with
        {
            Old = template.Old + "." + suffix,
            New = null,
            Action = ProcedureFixupAction.List,
            Class = ProcedureFixupClass.Reauthor,
        };
        if (RunwayOf(rest) is not { } runway)
        {
            return current.Enroute.Keys.Contains(suffix, StringComparer.OrdinalIgnoreCase)
                ? null
                : row with
                {
                    Reason = $"{current.Id} has no {suffix} transition; .{suffix} kept as written",
                    Candidates = Sorted(current.Enroute.Keys),
                };
        }

        if (current.Runway.Count == 0)
        {
            string vectors = current.Kind == ProcedureFixupKind.Star ? " (ends in vectors)" : "";
            return row with { Reason = $"{current.Id} has no runway transitions{vectors}; .{suffix} kept as written" };
        }

        return NavigationCommandHandler.LookupRunwayTransition(current.Runway, runway) is not null
            ? null
            : row with
            {
                Reason = $"{current.Id} has no transition for runway {suffix}; .{suffix} kept as written",
                Candidates = Sorted(current.Runway.Keys),
            };
    }

    private static ProcedureFixupRow[] SuffixRows(ProcedureFixupRow template, string rest, Procedure current) =>
        SuffixRow(template, rest, current) is { } row ? [row] : [];

    // The runway of a dotted suffix (".28R", ".RW28R") by the sim's runway-argument shape; null for a transition name.
    private static string? RunwayOf(string rest)
    {
        string suffix = rest.TrimStart('.').Split('.')[0];
        return RunwayArgument.TryParse(suffix.StartsWith("RW", StringComparison.OrdinalIgnoreCase) ? suffix[2..] : suffix);
    }

    private static string[] Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.Ordinal)];
}
