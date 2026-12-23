using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>One LoggerExtensions call the codemod can convert.</summary>
internal sealed record LogSite(
    InvocationExpressionSyntax Invocation,
    string Level,
    string Template,
    string MessageLiteral,
    SiteException? Exception,
    IReadOnlyList<SiteArgument> Arguments,
    IFieldSymbol? ExposedConst
);

/// <summary>The exception argument of an exception-first overload: its index in the call and its parameter type.</summary>
internal sealed record SiteException(int ArgumentIndex, string TypeText, ITypeSymbol Type);

/// <summary>A placeholder argument: its index in the call, the generated parameter name and type.</summary>
internal sealed record SiteArgument(int ArgumentIndex, string ParameterName, string TypeText, ITypeSymbol Type);

/// <summary>A generated [LoggerMessage] method.</summary>
internal sealed record LogMethod(string Name, string Level, string MessageLiteral, SiteException? Exception, IReadOnlyList<SiteArgument> Arguments)
{
    /// <summary>Everything but the name: two sites with the same key share one method.</summary>
    public string Key =>
        string.Join("|", [Level, MessageLiteral, Exception?.TypeText ?? "", .. Arguments.Select(a => a.TypeText + " " + a.ParameterName)]);

    public string ExceptionName => Arguments.Any(a => a.ParameterName == "ex") ? "exception" : "ex";
}
