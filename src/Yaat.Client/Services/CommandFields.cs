using System.Text.RegularExpressions;
using Yaat.Sim.Commands;

namespace Yaat.Client.Services;

/// <summary>One placeholder field occurrence in command text, as the half-open span <c>[Start, Start + Length)</c>.</summary>
public readonly record struct CommandFieldSpan(int Start, int Length, string Name)
{
    public int End => Start + Length;
}

/// <summary>A field selected for editing, with the text that stood before and after it when it was selected.</summary>
public sealed record CurrentCommandField(string Name, string Before, string After);

/// <summary>
/// What leaving the current field did to the box's text: the rewritten text, where the caret belongs in it and where the field ends.
/// </summary>
public readonly record struct CommandFieldLeave(string Text, int CaretIndex, int FieldEnd, CommandFields Fields);

/// <summary>
/// The favorite-field state of the command box: the names favorite texts declared, and the field most recently selected.
/// A field is unfilled while its <c>&amp;name</c> still stands in the box; text typed by hand has no fields.
/// </summary>
public sealed record CommandFields(IReadOnlySet<string> Names, CurrentCommandField? Current)
{
    private static readonly IReadOnlySet<string> NoNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>No favorite loaded: no names and no current field.</summary>
    public static CommandFields Empty { get; } = new(NoNames, null);

    /// <summary>
    /// The distinct field names matching the macro slot pattern in <paramref name="text"/>, in first-appearance order. A
    /// route-fix alias (<see cref="RouteFixAliasNames"/>) is no field.
    /// </summary>
    public static IReadOnlyList<string> NamesIn(string text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (Match match in MacroDefinition.ParamSlotRegex.Matches(text))
        {
            string name = match.Groups[1].Value;
            if (!RouteFixAliasNames.IsAlias(name) && seen.Add(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>This state with <paramref name="names"/> added to the kept set; names compare ignoring case.</summary>
    public CommandFields WithNames(IEnumerable<string> names)
    {
        var combined = new HashSet<string>(Names, StringComparer.OrdinalIgnoreCase);
        combined.UnionWith(names);
        return this with { Names = combined };
    }

    /// <summary>Every span in <paramref name="text"/> whose <c>&amp;name</c> is one of the kept names, in text order.</summary>
    public IReadOnlyList<CommandFieldSpan> Unfilled(string text)
    {
        var spans = new List<CommandFieldSpan>();
        if (Names.Count == 0)
        {
            return spans;
        }

        foreach (Match match in MacroDefinition.ParamSlotRegex.Matches(text))
        {
            string name = match.Groups[1].Value;
            if (Names.Contains(name))
            {
                spans.Add(new CommandFieldSpan(match.Index, match.Length, name));
            }
        }

        return spans;
    }

    /// <summary>Whether any kept name still stands as a <c>&amp;name</c> field in <paramref name="text"/>.</summary>
    public bool HasUnfilled(string text) => Unfilled(text).Count > 0;

    /// <summary>Whether a field is left to fill: an unfilled field stands in the text, or the current field was blanked.</summary>
    public bool HasFieldToLeave(string text) => HasUnfilled(text) || ((Current is not null) && CurrentIsBlank(text));

    /// <summary>The first unfilled field in <paramref name="text"/>, or null when none is left.</summary>
    public CommandFieldSpan? FirstUnfilled(string text) => NextUnfilled(text, -1);

    /// <summary>
    /// The first unfilled field starting at or after <paramref name="index"/>, wrapping to the first field when none follows;
    /// null when no field is unfilled.
    /// </summary>
    public CommandFieldSpan? NextUnfilled(string text, int index)
    {
        IReadOnlyList<CommandFieldSpan> spans = Unfilled(text);
        if (spans.Count == 0)
        {
            return null;
        }

        foreach (CommandFieldSpan span in spans)
        {
            if (span.Start >= index)
            {
                return span;
            }
        }

        return spans[0];
    }

    /// <summary>Makes <paramref name="span"/> the current field, remembering the text before and after it in <paramref name="text"/>.</summary>
    public CommandFields Select(string text, CommandFieldSpan span)
    {
        int start = Math.Clamp(span.Start, 0, text.Length);
        int end = Math.Clamp(span.End, start, text.Length);
        return this with { Current = new CurrentCommandField(span.Name, text[..start], text[end..]) };
    }

    /// <summary>
    /// Applies the current field's value: a blank value puts its <c>&amp;name</c> back, and any other value also replaces
    /// every other <c>&amp;name</c> of the same name. Text edited around the field is left unchanged. Returns the resulting
    /// text, the caret's place in it, the index just past the field and the state without a current field.
    /// </summary>
    public CommandFieldLeave LeaveCurrent(string text, int caretIndex)
    {
        if (Current is not { } current)
        {
            return new CommandFieldLeave(text, caretIndex, caretIndex, this);
        }

        CommandFields cleared = this with { Current = null };
        if (!TryReadValue(text, current, out string value))
        {
            return new CommandFieldLeave(text, caretIndex, caretIndex, cleared);
        }

        bool blank = string.IsNullOrWhiteSpace(value);
        string replacement = blank ? "&" + current.Name : value;
        string prefix = blank ? current.Before : ReplaceName(current.Before, current.Name, replacement);
        string suffix = blank ? current.After : ReplaceName(current.After, current.Name, replacement);
        string rewritten = prefix + replacement + suffix;
        int fieldEnd = prefix.Length + replacement.Length;
        int caret = MapCaret(text, caretIndex, blank, replacement, fieldEnd);
        return new CommandFieldLeave(rewritten, caret, fieldEnd, cleared);
    }

    private bool CurrentIsBlank(string text) =>
        (Current is { } current) && TryReadValue(text, current, out string value) && string.IsNullOrWhiteSpace(value);

    private int MapCaret(string text, int caretIndex, bool blank, string replacement, int fieldEnd)
    {
        if (Current is not { } current)
        {
            return Math.Clamp(caretIndex, 0, text.Length);
        }

        int caret = Math.Clamp(caretIndex, 0, text.Length);
        int valueStart = current.Before.Length;
        int valueEnd = text.Length - current.After.Length;
        if ((caret >= valueStart) && (caret <= valueEnd))
        {
            return fieldEnd;
        }

        if (caret < valueStart)
        {
            return blank ? caret : MapThroughReplacements(current.Before, caret, current.Name, replacement);
        }

        int suffixOffset = caret - valueEnd;
        int mappedSuffix =
            (blank || current.After.Length == 0) ? suffixOffset : MapThroughReplacements(current.After, suffixOffset, current.Name, replacement);
        return fieldEnd + mappedSuffix;
    }

    private static int MapThroughReplacements(string text, int position, string name, string replacement)
    {
        int delta = 0;
        foreach (Match match in MacroDefinition.ParamSlotRegex.Matches(text))
        {
            if (!string.Equals(match.Groups[1].Value, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (position <= match.Index)
            {
                return position + delta;
            }

            if (position < (match.Index + match.Length))
            {
                return match.Index + delta + replacement.Length;
            }

            delta += replacement.Length - match.Length;
        }

        return position + delta;
    }

    private static bool TryReadValue(string text, CurrentCommandField current, out string value)
    {
        value = "";
        if (
            (text.Length < (current.Before.Length + current.After.Length))
            || !text.StartsWith(current.Before, StringComparison.Ordinal)
            || !text.EndsWith(current.After, StringComparison.Ordinal)
        )
        {
            return false;
        }

        int length = text.Length - current.Before.Length - current.After.Length;
        value = text.Substring(current.Before.Length, length);
        return true;
    }

    private static string ReplaceName(string text, string name, string value)
    {
        if (text.Length == 0)
        {
            return text;
        }

        return MacroDefinition.ParamSlotRegex.Replace(
            text,
            match => string.Equals(match.Groups[1].Value, name, StringComparison.OrdinalIgnoreCase) ? value : match.Value
        );
    }
}
