using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>
/// The text a generated method's <c>Message =</c> gets: the call's own literal or literal concatenation as written, a const
/// reached through its type (a private const it declares in the same file is made internal), else the merged literal.
/// </summary>
internal static class MessageText
{
    /// <returns>The attribute text, and the private const the rewrite must make internal (or null).</returns>
    public static (string Text, IFieldSymbol? Exposed) For(ExpressionSyntax message, SemanticModel model, int position, string template)
    {
        if (IsLiteralConcatenation(message))
        {
            return (message.WithoutTrivia().ToFullString(), null);
        }

        var field = model.GetSymbolInfo(message).Symbol as IFieldSymbol;
        if ((field is { IsConst: true, ContainingType: not null }) && CanReach(field, model, message.SyntaxTree))
        {
            string text = field.ContainingType.ToMinimalDisplayString(model, position) + "." + field.Name;
            return (text, field.DeclaredAccessibility == Accessibility.Private ? field : null);
        }

        return (SymbolDisplay.FormatLiteral(template, quote: true), null);
    }

    private static bool IsLiteralConcatenation(ExpressionSyntax expression) =>
        expression switch
        {
            LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.StringLiteralExpression),
            ParenthesizedExpressionSyntax p => IsLiteralConcatenation(p.Expression),
            BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression) => IsLiteralConcatenation(b.Left) && IsLiteralConcatenation(b.Right),
            _ => false,
        };

    /// <summary>The const's type is reachable from the generated class, and the const is or can be made internal here.</summary>
    private static bool CanReach(IFieldSymbol field, SemanticModel model, SyntaxTree tree)
    {
        Compilation compilation = model.Compilation;
        if (!compilation.IsSymbolAccessibleWithin(field.ContainingType, compilation.Assembly))
        {
            return false;
        }

        return field.DeclaredAccessibility switch
        {
            Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal => true,
            Accessibility.Private => field.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == tree),
            _ => false,
        };
    }
}
