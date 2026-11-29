using System.Text.RegularExpressions;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>The compiled conditions and the replacer behind <see cref="ScenarioSearch"/>.</summary>
public static partial class ScenarioSearch
{
    private readonly record struct Matched(ScenarioSearchSource Source, ScenarioAircraft Aircraft);

    private sealed class Replacer(ScenarioReplaceSpec spec, Regex? find, Regex? whole)
    {
        public ScenarioReplaceSpec Spec { get; } = spec;

        private bool FindsPart => Spec.Partial && (Spec.Find.Length > 0);

        public static (Replacer? Replacer, string? Error) Create(ScenarioReplaceSpec spec)
        {
            if (spec.Field == ScenarioSearchField.ScenarioName)
            {
                return (null, ScenarioNameNotReplacedText);
            }

            if (
                (spec.Mode == ScenarioReplaceMode.Add)
                && (spec.Field == ScenarioSearchField.PresetCommands)
                && string.IsNullOrWhiteSpace(spec.NewValue)
            )
            {
                return (null, EmptyPresetText);
            }

            try
            {
                bool isRegex = spec.FindIsRegex && (spec.Find.Length > 0);
                Regex? find = isRegex ? NewRegex(spec.Find) : null;
                Regex? whole = isRegex ? NewRegex($"^(?:{spec.Find})\\z") : null;
                return (new Replacer(spec, find, whole), null);
            }
            catch (ArgumentException ex)
            {
                return (null, $"The find pattern \"{spec.Find}\" is not a valid regular expression: {ex.Message}");
            }
        }

        public string ReplaceValue(string current)
        {
            if (Spec.Mode == ScenarioReplaceMode.Add)
            {
                return current + Spec.NewValue;
            }

            return FindsPart ? ReplacePart(current) : Spec.NewValue;
        }

        public string ReplaceCommand(string command)
        {
            if (FindsPart)
            {
                return ReplacePart(command);
            }

            return ((Spec.Find.Length == 0) || IsWhole(command)) ? Spec.NewValue : command;
        }

        private string ReplacePart(string text) =>
            (find is not null) ? find.Replace(text, Spec.NewValue) : text.Replace(Spec.Find, Spec.NewValue, StringComparison.OrdinalIgnoreCase);

        private bool IsWhole(string command) =>
            (whole is not null) ? whole.IsMatch(command) : string.Equals(command, Spec.Find, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CompiledCondition(int number, ScenarioSearchCondition condition, Regex? regex)
    {
        public int Number { get; } = number;

        public ScenarioSearchCondition Condition { get; } = condition;

        public Regex? Regex { get; } = regex;

        public static string PatternOf(ScenarioSearchCondition condition) =>
            PositiveOf(condition.Operator) switch
            {
                ScenarioSearchOperator.Equals => $"^(?:{condition.Value})\\z",
                ScenarioSearchOperator.StartsWith => $"^(?:{condition.Value})",
                ScenarioSearchOperator.EndsWith => $"(?:{condition.Value})\\z",
                _ => condition.Value,
            };

        public bool Matches(string? value)
        {
            string text = value ?? "";
            return Condition.Operator switch
            {
                ScenarioSearchOperator.IsEmpty => string.IsNullOrWhiteSpace(text),
                ScenarioSearchOperator.IsNotEmpty => !string.IsNullOrWhiteSpace(text),
                ScenarioSearchOperator.NotContains or ScenarioSearchOperator.NotEquals => !Positive(text),
                _ => Positive(text),
            };
        }

        private static ScenarioSearchOperator PositiveOf(ScenarioSearchOperator op) =>
            op switch
            {
                ScenarioSearchOperator.NotContains => ScenarioSearchOperator.Contains,
                ScenarioSearchOperator.NotEquals => ScenarioSearchOperator.Equals,
                _ => op,
            };

        private bool Positive(string text)
        {
            if (Regex is not null)
            {
                return Regex.IsMatch(text);
            }

            string find = Condition.Value;
            return PositiveOf(Condition.Operator) switch
            {
                ScenarioSearchOperator.Contains => text.Contains(find, StringComparison.OrdinalIgnoreCase),
                ScenarioSearchOperator.Equals => string.Equals(text, find, StringComparison.OrdinalIgnoreCase),
                ScenarioSearchOperator.StartsWith => text.StartsWith(find, StringComparison.OrdinalIgnoreCase),
                ScenarioSearchOperator.EndsWith => text.EndsWith(find, StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }
    }
}
