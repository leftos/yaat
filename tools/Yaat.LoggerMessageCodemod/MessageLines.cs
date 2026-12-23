using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>
/// A &lt;c&gt;Message =&lt;/c&gt; csharpier cannot break: a string literal too long for its line is split into &lt;c&gt;+&lt;/c&gt;-joined
/// constant parts at word boundaries, each within the line limit where it sits in the broken attribute.
/// </summary>
internal static partial class MessageLines
{
    private const int MaxLineLength = 150;
    private const string MessagePrefix = "        Message = ";
    private const string ContinuationPrefix = "            + ";

    /// <summary>The literal parts, or null when the message is not literals or every line already fits.</summary>
    public static IReadOnlyList<string>? Split(string messageText)
    {
        List<SyntaxToken>? literals = Literals(SyntaxFactory.ParseExpression(messageText));
        if ((literals is null) || Fits([.. literals.Select(t => t.Text)]))
        {
            return null;
        }

        string value = string.Concat(literals.Select(t => t.ValueText));
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (string word in WordEnd().Split(value).Where(w => w.Length > 0))
        {
            int width = MaxLineLength - (parts.Count == 0 ? MessagePrefix.Length : ContinuationPrefix.Length);
            if ((current.Length > 0) && (Quote(current + word).Length > width))
            {
                parts.Add(Quote(current.ToString()));
                current.Clear();
            }

            current.Append(word);
        }

        parts.Add(Quote(current.ToString()));
        return parts;
    }

    /// <summary>The attribute as csharpier lays it out broken: one argument per line, the message's parts one per line.</summary>
    public static string BrokenAttribute(string? level, IReadOnlyList<string> parts, string nl)
    {
        StringBuilder sb = new StringBuilder("    [LoggerMessage(").Append(nl);
        if (level is not null)
        {
            sb.Append("        Level = LogLevel.").Append(level).Append(',').Append(nl);
        }

        sb.Append(MessagePrefix).Append(parts[0]).Append(nl);
        foreach (string part in parts.Skip(1))
        {
            sb.Append(ContinuationPrefix).Append(part).Append(nl);
        }

        return sb.Append("    )]").Append(nl).ToString();
    }

    private static bool Fits(List<string> parts) =>
        (MessagePrefix.Length + parts[0].Length <= MaxLineLength) && parts.Skip(1).All(p => ContinuationPrefix.Length + p.Length <= MaxLineLength);

    private static string Quote(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    /// <summary>The string literals of a literal or a +-concatenation of literals, in order; null for anything else.</summary>
    private static List<SyntaxToken>? Literals(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                return [literal.Token];
            case ParenthesizedExpressionSyntax p:
                return Literals(p.Expression);
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression):
                List<SyntaxToken>? left = Literals(b.Left);
                List<SyntaxToken>? right = Literals(b.Right);
                return (left is null) || (right is null) ? null : [.. left, .. right];
            default:
                return null;
        }
    }

    /// <summary>Splits after each run of spaces, keeping the spaces on the word before them.</summary>
    [GeneratedRegex("(?<= )(?=[^ ])")]
    private static partial Regex WordEnd();
}
