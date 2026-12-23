using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>A placeholder argument's parameter type: its text, its symbol, and whether it may be null or is a collection.</summary>
internal sealed record ArgumentType(string Text, ITypeSymbol Type, bool MaybeNull, bool IsCollection);

/// <summary>The parameter type a placeholder argument gets: the argument expression's own type, as it reads at the generated class.</summary>
internal static class ArgumentTypes
{
    // Containing types kept: a nested type (GroundStopBraking.StopBraking) is not in scope by its bare name at the generated class.
    internal static readonly SymbolDisplayFormat Format = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
    );

    public static ArgumentType? Describe(ExpressionSyntax expression, SemanticModel model, int position, out string? problem)
    {
        TypeInfo info = model.GetTypeInfo(expression);
        ITypeSymbol? type = info.Type;
        problem = type is null ? "has no type" : Problem(type, model.Compilation);
        if (problem is not null)
        {
            return null;
        }

        bool maybeNull = (type!.NullableAnnotation == NullableAnnotation.Annotated) || (info.Nullability.FlowState == NullableFlowState.MaybeNull);
        ITypeSymbol shown = type.IsReferenceType && maybeNull ? type.WithNullableAnnotation(NullableAnnotation.Annotated) : type;
        bool nullableValue = type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        return new ArgumentType(shown.ToMinimalDisplayString(model, position, Format), shown, maybeNull || nullableValue, IsCollection(type));
    }

    /// <summary>An array or an IEnumerable other than string: LoggerExtensions prints it "a, b", the generator's struct "[a, b]".</summary>
    private static bool IsCollection(ITypeSymbol type) =>
        (type is IArrayTypeSymbol)
        || (
            (type.SpecialType != SpecialType.System_String)
            && type.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_IEnumerable)
        );

    /// <summary>Exception, nullable when the argument may be null.</summary>
    public static SiteException Exception(int index, ExpressionSyntax expression, SemanticModel model, int position)
    {
        TypeInfo info = model.GetTypeInfo(expression);
        bool maybeNull =
            (info.Type is null)
            || (info.Type.NullableAnnotation == NullableAnnotation.Annotated)
            || (info.Nullability.FlowState == NullableFlowState.MaybeNull);
        INamedTypeSymbol exception = model.Compilation.GetTypeByMetadataName("System.Exception")!;
        string name = exception.ToMinimalDisplayString(model, position, Format);
        return new SiteException(index, maybeNull ? name + "?" : name, exception);
    }

    private static string? Problem(ITypeSymbol type, Compilation compilation)
    {
        if (type.IsRefLikeType)
        {
            return "is a ref struct";
        }

        if (type.IsAnonymousType || ContainsAnonymous(type))
        {
            return "is an anonymous type";
        }

        if (type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic or TypeKind.Error)
        {
            return $"is a {type.TypeKind} type";
        }

        if (ContainsTypeParameter(type))
        {
            return "uses a type parameter";
        }

        return SpecialProblem(type, compilation);
    }

    private static string? SpecialProblem(ITypeSymbol type, Compilation compilation)
    {
        // The generator takes the first Exception, LogLevel and ILogger parameter as the call's own, not as a placeholder.
        foreach (string special in new[] { "System.Exception", "Microsoft.Extensions.Logging.LogLevel", "Microsoft.Extensions.Logging.ILogger" })
        {
            INamedTypeSymbol? symbol = compilation.GetTypeByMetadataName(special);
            if ((symbol is not null) && IsOrDerives(type, symbol))
            {
                return $"is a {symbol.Name}, which the generator treats specially";
            }
        }

        return compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) ? null : "is not accessible outside its type";
    }

    private static bool IsOrDerives(ITypeSymbol type, INamedTypeSymbol target)
    {
        if (type.AllInterfaces.Contains(target, SymbolEqualityComparer.Default))
        {
            return true;
        }

        for (ITypeSymbol? t = type; t is not null; t = t.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, target))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsTypeParameter(ITypeSymbol type) =>
        type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameter)
                || ((named.ContainingType is not null) && ContainsTypeParameter(named.ContainingType)),
            _ => false,
        };

    private static bool ContainsAnonymous(ITypeSymbol type) =>
        type switch
        {
            IArrayTypeSymbol array => array.ElementType.IsAnonymousType || ContainsAnonymous(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(t => t.IsAnonymousType || ContainsAnonymous(t)),
            _ => false,
        };
}
