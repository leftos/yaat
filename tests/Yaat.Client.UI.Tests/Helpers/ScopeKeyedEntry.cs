using Avalonia.Input;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.Helpers;

/// <summary>
/// Enters text on the Scope as the user does (YAAT-3813): an entry led by an upper-case STARS key command's word (MIN, INIT, MF,
/// ...) presses that command's key and types the rest after it, as only a key starts a key command. The key is pressed only
/// when, in its dialect on this Scope, it starts that STARS command; any other entry is typed whole, nothing pressed.
/// </summary>
internal static class ScopeKeyedEntry
{
    private static readonly Dictionary<string, (Key Key, KeyModifiers Modifiers)> Keys = new(StringComparer.Ordinal)
    {
        ["RP"] = (Key.F2, KeyModifiers.None),
        ["INIT"] = (Key.F3, KeyModifiers.None),
        ["TERM"] = (Key.F4, KeyModifiers.None),
        ["HND"] = (Key.F5, KeyModifiers.None),
        ["DA"] = (Key.F6, KeyModifiers.None),
        ["MF"] = (Key.F7, KeyModifiers.None),
        ["VP"] = (Key.F9, KeyModifiers.None),
        ["CA"] = (Key.F11, KeyModifiers.None),
        ["CO"] = (Key.F13, KeyModifiers.None),
        ["MIN"] = (Key.End, KeyModifiers.None),
        ["RANGE"] = (Key.F10, KeyModifiers.Control),
        ["MAPS"] = (Key.F2, KeyModifiers.Control),
    };

    private static readonly Dictionary<string, string> Prompts = new(StringComparer.Ordinal)
    {
        ["RP"] = "RP",
        ["INIT"] = "IC",
        ["TERM"] = "TC",
        ["HND"] = "HD",
        ["DA"] = "DA",
        ["MF"] = "F",
        ["VP"] = "VP",
        ["CA"] = "CA",
        ["CO"] = "RD",
        ["MIN"] = "MIN",
        ["RANGE"] = "RANGE",
        ["MAPS"] = "MAP",
    };

    /// <summary>
    /// The echo of a STARS entry <see cref="Type"/> entered: a key command's CRC prompt, then its parameters (MULTIFUNC's F glued
    /// to them); any other entry as typed.
    /// </summary>
    public static string Echo(string entry)
    {
        (string word, string parameters) = Split(entry);
        if (!Prompts.TryGetValue(word, out string? prompt))
        {
            return entry;
        }

        return (word == "MF") ? prompt + parameters : $"{prompt} {parameters}".TrimEnd();
    }

    /// <summary>Enters <paramref name="entry"/> as the user does.</summary>
    /// <returns>As <see cref="ScopeViewModel.TypeEntryText"/> does; true for a key command with no parameters.</returns>
    public static bool Type(ScopeViewModel scope, string entry)
    {
        (string word, string parameters) = Split(entry);
        if (StartCommand(scope, word))
        {
            return (parameters.Length == 0) || scope.TypeEntryText(parameters);
        }

        return scope.TypeEntryText(entry);
    }

    // Presses the key of the STARS command word names when the row the key binds on this Scope starts that command; false, with
    // nothing pressed, else.
    private static bool StartCommand(ScopeViewModel scope, string word)
    {
        if (
            !Keys.TryGetValue(word, out (Key Key, KeyModifiers Modifiers) chord)
            || (scope.KeyRowFor(chord.Key, chord.Modifiers) is not { Prompt: not null } row)
            || (row.Command != word)
        )
        {
            return false;
        }

        return (row.Action is null) ? scope.StartKeyEntry(chord.Key, chord.Modifiers) : scope.RunKeyAction(chord.Key, chord.Modifiers);
    }

    private static (string Word, string Parameters) Split(string entry)
    {
        int space = entry.IndexOf(' ');
        return (space < 0) ? (entry, "") : (entry[..space], entry[(space + 1)..]);
    }
}
