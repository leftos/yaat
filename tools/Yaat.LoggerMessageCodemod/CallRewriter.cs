using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>Rewrites each site to call its generated method and unwraps each dropped guard.</summary>
internal static class CallRewriter
{
    public static CompilationUnitSyntax Rewrite(CompilationUnitSyntax root, List<PlannedSite> planned)
    {
        var calls = planned.ToDictionary(p => (SyntaxNode)p.Site.Invocation);
        IEnumerable<SyntaxNode> guards = planned.Where(p => p.Guard is not null).Select(p => (SyntaxNode)p.Guard!);
        CompilationUnitSyntax replaced = root.ReplaceNodes(
            calls.Keys.Concat(guards).Concat(ConstDeclarations(planned, root.SyntaxTree)),
            (original, current) =>
                original switch
                {
                    InvocationExpressionSyntax => NewCall((InvocationExpressionSyntax)current, calls[original]),
                    IfStatementSyntax guard => Unwrap((IfStatementSyntax)current, guard),
                    FieldDeclarationSyntax => MakeInternal((FieldDeclarationSyntax)current),
                    _ => current,
                }
        );
        return ExpressionBodies.Apply(replaced, Unwrapped);
    }

    private static readonly SyntaxAnnotation Unwrapped = new("codemod-unwrapped-guard");

    /// <summary>The declarations of the private consts the generated attributes now name.</summary>
    private static IEnumerable<SyntaxNode> ConstDeclarations(List<PlannedSite> planned, SyntaxTree tree) =>
        planned
            .Select(p => p.Site.ExposedConst)
            .OfType<IFieldSymbol>()
            .SelectMany(f => f.DeclaringSyntaxReferences)
            .Where(r => r.SyntaxTree == tree)
            .Select(r => r.GetSyntax().Parent?.Parent)
            .OfType<FieldDeclarationSyntax>()
            .Distinct();

    private static FieldDeclarationSyntax MakeInternal(FieldDeclarationSyntax field)
    {
        SyntaxToken? modifier = field.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.PrivateKeyword));
        return modifier is { } privateToken && privateToken.IsKind(SyntaxKind.PrivateKeyword)
            ? field.WithModifiers(field.Modifiers.Replace(privateToken, SyntaxFactory.Token(SyntaxKind.InternalKeyword).WithTriviaFrom(privateToken)))
            : field;
    }

    private static InvocationExpressionSyntax NewCall(InvocationExpressionSyntax current, PlannedSite planned)
    {
        var access = (MemberAccessExpressionSyntax)current.Expression;
        SeparatedSyntaxList<ArgumentSyntax> old = current.ArgumentList.Arguments;
        IEnumerable<ArgumentSyntax> arguments = GuardAnalyzer.ArgumentIndexes(planned.Site).Select(i => old[i]);
        return current
            .WithExpression(access.WithName(SyntaxFactory.IdentifierName(planned.Method.Name).WithTriviaFrom(access.Name)))
            .WithArgumentList(current.ArgumentList.WithArguments(SyntaxFactory.SeparatedList(arguments)));
    }

    private static StatementSyntax Unwrap(IfStatementSyntax current, IfStatementSyntax original)
    {
        StatementSyntax inner = current.Statement is BlockSyntax block ? block.Statements[0] : current.Statement;
        return inner
            .WithLeadingTrivia(original.GetLeadingTrivia())
            .WithTrailingTrivia(original.GetTrailingTrivia())
            .WithAdditionalAnnotations(Unwrapped);
    }
}
