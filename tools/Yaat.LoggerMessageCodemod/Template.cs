using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Yaat.LoggerMessageCodemod;

/// <summary>The placeholders of a message template, read by the rules of LogValuesFormatter.</summary>
internal static class Template
{
    /// <summary>Placeholder names in order (format and alignment cut off), or null with the reason when one is not usable.</summary>
    public static IReadOnlyList<string>? ReadHoles(string template, out string? error)
    {
        List<string> holes = [];
        error = null;
        int i = 0;
        while (i < template.Length)
        {
            if (IsEscaped(template, i))
            {
                i += 2;
                continue;
            }

            if (template[i] == '{')
            {
                int close = template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    error = "unclosed placeholder";
                    return null;
                }

                holes.Add(HoleName(template[(i + 1)..close]));
                i = close + 1;
                continue;
            }

            i++;
        }

        error = FirstProblem(holes);
        return error is null ? holes : null;
    }

    /// <summary>The template with its placeholders and punctuation removed, its first six words in PascalCase.</summary>
    public static string MethodName(string template)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (char c in WithoutHoles(template))
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        string name = string.Concat(words.Take(6).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
        return (name.Length == 0) || char.IsDigit(name[0]) ? "Log" + name : name;
    }

    /// <summary>The placeholder camelCased, escaped with @ when it is a keyword.</summary>
    public static string ParameterName(string hole)
    {
        string name = char.ToLowerInvariant(hole[0]) + hole[1..];
        return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
    }

    private static bool IsEscaped(string template, int i) =>
        (i + 1 < template.Length) && (template[i] == template[i + 1]) && (template[i] is '{' or '}');

    private static string HoleName(string inner)
    {
        int cut = inner.IndexOfAny([',', ':']);
        return (cut < 0 ? inner : inner[..cut]).Trim();
    }

    private static string? FirstProblem(List<string> holes)
    {
        string? invalid = holes.FirstOrDefault(h => !SyntaxFacts.IsValidIdentifier(h) || h.StartsWith('_'));
        if (invalid is not null)
        {
            return $"placeholder {{{invalid}}} is not a valid identifier";
        }

        string? repeated = holes.GroupBy(h => h, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1)?.Key;
        return repeated is null ? null : $"placeholder {{{repeated}}} is repeated";
    }

    private static string WithoutHoles(string template)
    {
        var sb = new StringBuilder();
        int depth = 0;
        for (int i = 0; i < template.Length; i++)
        {
            if (IsEscaped(template, i))
            {
                sb.Append(' ');
                i++;
            }
            else if (template[i] == '{')
            {
                depth++;
            }
            else if (template[i] == '}')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0)
            {
                sb.Append(template[i]);
            }
        }

        return sb.ToString();
    }
}
