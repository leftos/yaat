namespace Yaat.Sim.Commands;

public static partial class CommandSchemeParser
{
    // A flag's note, a bookmark's name, an aircraft's note and a timer's message are read by people, so they keep the case
    // typed. The argument ends the line, and upper-casing changes no length, so it is the same-length end of the line as typed.
    private static ParsedInput KeepTypedNote(ParsedInput parsed, string typed) =>
        (IsReadByPeople(parsed.Type) && (parsed.Argument is { } argument)) ? parsed with { Argument = typed[^argument.Length..] } : parsed;

    // "AS {tcp} {command}" parses as one AS argument, so a note command behind it is read again from the line as typed.
    private static ParsedInput? KeepTypedNoteBehindAs(ParsedInput? parsed, string typed, CommandScheme scheme)
    {
        if (parsed is not { Type: CanonicalCommandType.SetActivePosition, Argument: { } argument })
        {
            return parsed;
        }

        string[] parts = typed[^argument.Length..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return ((parts.Length == 2) && (Parse(parts[1], scheme) is { } behind) && IsReadByPeople(behind.Type))
            ? parsed with
            {
                Argument = $"{parts[0].ToUpperInvariant()} {ToCanonical(behind)}",
            }
            : parsed;
    }

    private static bool IsReadByPeople(CanonicalCommandType type) =>
        type is CanonicalCommandType.Flag or CanonicalCommandType.Bookmark or CanonicalCommandType.Note or CanonicalCommandType.Timer;
}
