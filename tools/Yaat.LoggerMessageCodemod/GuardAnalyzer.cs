using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>
/// Finds the IsEnabled guard a converted call no longer needs: <c>if (recv.IsEnabled(LogLevel.Same))</c> whose body is exactly
/// that one call, with no else and no comment, where every argument is cheap. Every other guard shape stays.
/// </summary>
internal static class GuardAnalyzer
{
    /// <returns>The guard to drop, or null; <paramref name="verdict"/> says which for the report.</returns>
    public static IfStatementSyntax? FindDroppable(LogSite site, SemanticModel model, out string verdict)
    {
        IfStatementSyntax? guard = EnclosingGuard(site);
        if (guard is null)
        {
            verdict = HasOtherGuard(site) ? "kept (other guard shape)" : "none";
            return null;
        }

        verdict = KeptReason(site, guard, model) ?? "dropped";
        return verdict == "dropped" ? guard : null;
    }

    /// <summary>The level argument, the exception argument and the placeholder arguments: everything but the constant message.</summary>
    public static IEnumerable<int> ArgumentIndexes(LogSite site)
    {
        IEnumerable<int> indexes = site.Arguments.Select(a => a.ArgumentIndex);
        if (site.Exception is not null)
        {
            indexes = indexes.Prepend(site.Exception.ArgumentIndex);
        }

        return site.LevelArgumentIndex is int level ? indexes.Prepend(level) : indexes;
    }

    private static string? KeptReason(LogSite site, IfStatementSyntax guard, SemanticModel model)
    {
        if (HasComment(guard))
        {
            return "kept (comment in guard)";
        }

        List<ExpressionSyntax> arguments = [.. ArgumentIndexes(site).Select(i => site.Invocation.ArgumentList.Arguments[i].Expression)];
        if (arguments.All(a => IsCheap(a, model, strict: true)))
        {
            return null;
        }

        // Cheap under the looser rule (any property) but not this one: a computed getter.
        return arguments.All(a => IsCheap(a, model, strict: false)) ? "kept (computed property)" : "kept (costly argument)";
    }

    private static IfStatementSyntax? EnclosingGuard(LogSite site)
    {
        if (site.Invocation.Parent is not ExpressionStatementSyntax statement)
        {
            return null;
        }

        IfStatementSyntax? guard = statement.Parent switch
        {
            IfStatementSyntax direct => direct,
            BlockSyntax { Statements.Count: 1, Parent: IfStatementSyntax viaBlock } => viaBlock,
            _ => null,
        };
        return (guard is null) || (guard.Else is not null) || !IsMatchingIsEnabled(guard.Condition, site) ? null : guard;
    }

    /// <summary>An enclosing if, inside the same member, whose condition calls IsEnabled on the call's receiver in any shape.</summary>
    private static bool HasOtherGuard(LogSite site)
    {
        ExpressionSyntax receiver = Receiver(site);
        return site
            .Invocation.Ancestors()
            .TakeWhile(n => n is not (MemberDeclarationSyntax or LambdaExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<IfStatementSyntax>()
            .Any(i => i.Condition.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(c => IsEnabledOn(c, receiver)));
    }

    private static ExpressionSyntax Receiver(LogSite site) => ((MemberAccessExpressionSyntax)site.Invocation.Expression).Expression;

    private static bool IsEnabledOn(InvocationExpressionSyntax call, ExpressionSyntax receiver) =>
        call.Expression is MemberAccessExpressionSyntax check
        && (check.Name.Identifier.ValueText == "IsEnabled")
        && SyntaxFactory.AreEquivalent(check.Expression, receiver);

    private static bool IsMatchingIsEnabled(ExpressionSyntax condition, LogSite site) =>
        condition is InvocationExpressionSyntax call
        && IsEnabledOn(call, Receiver(site))
        && (call.ArgumentList.Arguments.Count == 1)
        && call.ArgumentList.Arguments[0].Expression is MemberAccessExpressionSyntax level
        && (level.Name.Identifier.ValueText == site.Level)
        && level.Expression.ToString().EndsWith("LogLevel", StringComparison.Ordinal);

    private static bool HasComment(IfStatementSyntax guard) =>
        guard
            .DescendantTrivia()
            .Where(t => !guard.GetLeadingTrivia().Contains(t) && !guard.GetTrailingTrivia().Contains(t))
            .Any(t => !t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia));

    /// <summary>
    /// An identifier, a literal, this, a member-access chain of cheap members, or a cast or null-forgiving of one. With
    /// <paramref name="strict"/>, a property is cheap only when auto-implemented or a collection's Count or Length.
    /// </summary>
    public static bool IsCheap(ExpressionSyntax expression, SemanticModel model, bool strict) =>
        expression switch
        {
            IdentifierNameSyntax id => IsCheapName(id, model, strict),
            LiteralExpressionSyntax or ThisExpressionSyntax => true,
            ParenthesizedExpressionSyntax p => IsCheap(p.Expression, model, strict),
            CastExpressionSyntax c => IsCheap(c.Expression, model, strict),
            PostfixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.SuppressNullableWarningExpression) => IsCheap(u.Operand, model, strict),
            MemberAccessExpressionSyntax m when m.IsKind(SyntaxKind.SimpleMemberAccessExpression) => IsCheapMember(m.Name, model, strict)
                && IsCheap(m.Expression, model, strict),
            ConditionalAccessExpressionSyntax c => IsCheap(c.Expression, model, strict) && IsCheapBinding(c.WhenNotNull, model, strict),
            _ => false,
        };

    private static bool IsCheapBinding(ExpressionSyntax expression, SemanticModel model, bool strict) =>
        expression switch
        {
            MemberBindingExpressionSyntax b => IsCheapMember(b.Name, model, strict),
            MemberAccessExpressionSyntax m when m.IsKind(SyntaxKind.SimpleMemberAccessExpression) => IsCheapMember(m.Name, model, strict)
                && IsCheapBinding(m.Expression, model, strict),
            ConditionalAccessExpressionSyntax c => IsCheapBinding(c.Expression, model, strict) && IsCheapBinding(c.WhenNotNull, model, strict),
            _ => false,
        };

    /// <summary>A bare identifier: a local, a parameter or a type name is cheap; a field or property by the member rule.</summary>
    private static bool IsCheapName(IdentifierNameSyntax name, SemanticModel model, bool strict) =>
        model.GetSymbolInfo(name).Symbol is not IPropertySymbol property || !strict || IsCheapProperty(property);

    private static bool IsCheapMember(SimpleNameSyntax name, SemanticModel model, bool strict) =>
        model.GetSymbolInfo(name).Symbol switch
        {
            IFieldSymbol => true,
            IPropertySymbol property => !strict || IsCheapProperty(property),
            _ => false,
        };

    private static bool IsCheapProperty(IPropertySymbol property) => IsAutoProperty(property) || IsCountOrLength(property);

    private static bool IsAutoProperty(IPropertySymbol property) =>
        property.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property));

    private static readonly HashSet<string> CollectionInterfaces = new(StringComparer.Ordinal)
    {
        "System.Collections.ICollection",
        "System.Collections.Generic.ICollection<T>",
        "System.Collections.Generic.IReadOnlyCollection<T>",
        "System.Span<T>",
        "System.ReadOnlySpan<T>",
    };

    private static bool IsCountOrLength(IPropertySymbol property)
    {
        INamedTypeSymbol type = property.ContainingType;
        if ((property.Name is not ("Count" or "Length")) || (type.SpecialType == SpecialType.System_String))
        {
            return property.Name == "Length" && (type.SpecialType == SpecialType.System_String);
        }

        return type.AllInterfaces.Prepend(type).Any(t => CollectionInterfaces.Contains(t.OriginalDefinition.ToDisplayString()));
    }
}
