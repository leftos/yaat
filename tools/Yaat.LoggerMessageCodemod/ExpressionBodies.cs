using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>
/// A method a dropped guard leaves with one expression statement takes an expression body when it fits on one line, as
/// IDE0022 (csharp_style_expression_bodied_methods = when_on_single_line) asks.
/// </summary>
internal static class ExpressionBodies
{
    private const int MaxLineLength = 150;
    private const int IndentWidth = 4;

    public static CompilationUnitSyntax Apply(CompilationUnitSyntax root, SyntaxAnnotation unwrapped)
    {
        List<MethodDeclarationSyntax> methods =
        [
            .. root.GetAnnotatedNodes(unwrapped)
                .OfType<ExpressionStatementSyntax>()
                .Select(s => s.Parent is BlockSyntax { Statements.Count: 1, Parent: MethodDeclarationSyntax m } ? m : null)
                .OfType<MethodDeclarationSyntax>()
                .Where(Fits)
                .Distinct(),
        ];
        return methods.Count == 0 ? root : root.ReplaceNodes(methods, (_, current) => ToExpressionBody(current));
    }

    private static bool Fits(MethodDeclarationSyntax method)
    {
        BlockSyntax body = method.Body!;
        bool comment = body.DescendantTrivia().Any(t => !t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia));
        if (comment || (method.ConstraintClauses.Count > 0))
        {
            return false;
        }

        // "Single line" is the expression's own line: a long signature puts it on the next line, one indent in.
        var statement = (ExpressionStatementSyntax)body.Statements[0];
        string line = statement.Expression.NormalizeWhitespace().ToFullString() + ";";
        SyntaxToken first = method.Modifiers.Count > 0 ? method.Modifiers[0] : method.ReturnType.GetFirstToken();
        int column = first.GetLocation().GetLineSpan().StartLinePosition.Character + IndentWidth;
        return column + line.Length <= MaxLineLength;
    }

    private static MethodDeclarationSyntax ToExpressionBody(MethodDeclarationSyntax method)
    {
        BlockSyntax body = method.Body!;
        var statement = (ExpressionStatementSyntax)body.Statements[0];
        ParameterListSyntax parameters = method.ParameterList.WithCloseParenToken(
            method.ParameterList.CloseParenToken.WithTrailingTrivia(SyntaxFactory.Space)
        );
        ArrowExpressionClauseSyntax arrow = SyntaxFactory.ArrowExpressionClause(
            SyntaxFactory.Token(SyntaxKind.EqualsGreaterThanToken).WithTrailingTrivia(SyntaxFactory.Space),
            statement.Expression.WithoutTrivia()
        );
        return method
            .WithParameterList(parameters)
            .WithBody(null)
            .WithExpressionBody(arrow)
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken).WithTrailingTrivia(body.CloseBraceToken.TrailingTrivia));
    }
}
