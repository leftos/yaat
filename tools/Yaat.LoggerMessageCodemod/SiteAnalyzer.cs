using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Yaat.LoggerMessageCodemod;

/// <summary>The result of reading one invocation: not a LoggerExtensions call, a site, or a skip with its reason.</summary>
internal sealed record SiteResult(LogSite? Site, string? SkipReason)
{
    public static readonly SiteResult NotASite = new(null, null);

    public static SiteResult Skip(string reason) => new(null, reason);
}

internal static class SiteAnalyzer
{
    private static readonly Dictionary<string, string> Levels = new(StringComparer.Ordinal)
    {
        ["LogTrace"] = "Trace",
        ["LogDebug"] = "Debug",
        ["LogInformation"] = "Information",
        ["LogWarning"] = "Warning",
        ["LogError"] = "Error",
        ["LogCritical"] = "Critical",
    };

    private const int MaxPlaceholdersWithoutStruct = 6;

    public static bool MightBeSite(InvocationExpressionSyntax invocation) =>
        invocation.Expression is MemberAccessExpressionSyntax access && Levels.ContainsKey(access.Name.Identifier.ValueText);

    /// <param name="position">Where the generated class's scope starts; types are written as they read there.</param>
    public static SiteResult Analyze(InvocationExpressionSyntax invocation, SemanticModel model, int position)
    {
        if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method || !IsLoggerExtension(method))
        {
            return SiteResult.NotASite;
        }

        string? shapeProblem = ShapeProblem(invocation, model, method);
        if (shapeProblem is not null)
        {
            return SiteResult.Skip(shapeProblem);
        }

        int messageIndex = method.Parameters.IndexOf(method.Parameters.First(p => p.Name == "message"));
        ExpressionSyntax messageExpression = invocation.ArgumentList.Arguments[messageIndex].Expression;
        if (model.GetConstantValue(messageExpression).Value is not string template)
        {
            return SiteResult.Skip("message is not a constant string");
        }

        return BuildSite(invocation, model, position, template, messageIndex);
    }

    private static bool IsLoggerExtension(IMethodSymbol method) =>
        Levels.ContainsKey(method.Name) && (method.ContainingType?.ToDisplayString() == "Microsoft.Extensions.Logging.LoggerExtensions");

    private static string? ShapeProblem(InvocationExpressionSyntax invocation, SemanticModel model, IMethodSymbol method)
    {
        if ((method.MethodKind != MethodKind.ReducedExtension) || (invocation.Expression is not MemberAccessExpressionSyntax))
        {
            return "static LoggerExtensions call form";
        }

        if (invocation.ArgumentList.Arguments.Any(a => a.NameColon is not null))
        {
            return "named argument";
        }

        if (method.Parameters.Any(p => p.Name == "eventId"))
        {
            return "EventId overload";
        }

        if (model.GetOperation(invocation) is not IInvocationOperation operation)
        {
            return "no invocation operation";
        }

        IArgumentOperation? args = operation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "args");
        return (args is not null) && (args.ArgumentKind != ArgumentKind.ParamArray) ? "args passed as an array" : null;
    }

    private static SiteResult BuildSite(InvocationExpressionSyntax invocation, SemanticModel model, int position, string template, int messageIndex)
    {
        IReadOnlyList<string>? holes = Template.ReadHoles(template, out string? holeError);
        if (holes is null)
        {
            return SiteResult.Skip(holeError!);
        }

        int argumentCount = invocation.ArgumentList.Arguments.Count - messageIndex - 1;
        if (argumentCount != holes.Count)
        {
            return SiteResult.Skip($"{holes.Count} placeholders but {argumentCount} arguments");
        }

        var arguments = new List<SiteArgument>();
        bool anyNullOrCollection = false;
        for (int i = 0; i < holes.Count; i++)
        {
            int index = messageIndex + 1 + i;
            ArgumentType? type = ArgumentTypes.Describe(invocation.ArgumentList.Arguments[index].Expression, model, position, out string? problem);
            if (type is null)
            {
                return SiteResult.Skip($"argument for {{{holes[i]}}}: {problem}");
            }

            anyNullOrCollection |= type.MaybeNull || type.IsCollection;
            arguments.Add(new SiteArgument(index, Template.ParameterName(holes[i]), type.Text, type.Type));
        }

        // Past six placeholders the generator formats through its own struct, which prints null as "" and a collection as
        // "[a, b]" where LoggerExtensions prints "(null)" and "a, b".
        if ((holes.Count > MaxPlaceholdersWithoutStruct) && anyNullOrCollection)
        {
            return SiteResult.Skip($"{holes.Count} placeholders with a nullable or collection argument (the generator formats them differently)");
        }

        return Finish(invocation, model, position, template, (messageIndex, arguments));
    }

    private static SiteResult Finish(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        int position,
        string template,
        (int MessageIndex, List<SiteArgument> Arguments) parts
    )
    {
        if (parts.Arguments.Any(a => a.ParameterName is "logger" or "exception" or "@exception"))
        {
            return SiteResult.Skip("a placeholder is named logger or exception");
        }

        SiteException? exception =
            parts.MessageIndex == 0 ? null : ArgumentTypes.Exception(0, invocation.ArgumentList.Arguments[0].Expression, model, position);
        ExpressionSyntax messageExpression = invocation.ArgumentList.Arguments[parts.MessageIndex].Expression;
        (string message, IFieldSymbol? exposed) = MessageText.For(messageExpression, model, position, template);
        string level = Levels[((MemberAccessExpressionSyntax)invocation.Expression).Name.Identifier.ValueText];
        return new SiteResult(new LogSite(invocation, level, template, message, exception, parts.Arguments, exposed), null);
    }
}
