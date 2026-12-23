using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>Writes the generated [LoggerMessage] methods: into the file's {FileStem}Log class, or a {FileStem}.Log.cs beside it.</summary>
internal static class LogClassWriter
{
    private static readonly SymbolDisplayFormat SeparateFileFormat = ArgumentTypes.Format;

    public static string Parameters(LogMethod method) => string.Join(", ", ParameterList(method, separateFile: false));

    public static CompilationUnitSyntax AddToFile(CompilationUnitSyntax root, FileContext context, List<LogMethod> methods, string newline)
    {
        ClassDeclarationSyntax? existing = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.Identifier.ValueText == context.ClassName);
        if (existing is not null)
        {
            IEnumerable<MemberDeclarationSyntax> added = methods.Select(m => Parse(MethodText(m, newline, separateFile: false), newline));
            return root.ReplaceNode(existing, existing.AddMembers([.. added]));
        }

        MemberDeclarationSyntax logClass = Parse(ClassText(context.ClassName, methods, newline, separateFile: false), newline);
        BaseNamespaceDeclarationSyntax? ns = root.Members.OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
        return ns is null ? root.AddMembers(logClass) : root.ReplaceNode(ns, ns.AddMembers(logClass));
    }

    public static string SeparateFile(FileContext context, List<LogMethod> methods, Compilation compilation)
    {
        string nl = context.Newline;
        var sb = new StringBuilder();
        foreach (string ns in Usings(context.NamespaceName, methods, compilation))
        {
            sb.Append("using ").Append(ns).Append(';').Append(nl);
        }

        sb.Append(nl);
        if (context.NamespaceName.Length > 0)
        {
            sb.Append("namespace ").Append(context.NamespaceName).Append(';').Append(nl).Append(nl);
        }

        return sb.Append(ClassText(context.ClassName, methods, nl, separateFile: true)).ToString();
    }

    private static MemberDeclarationSyntax Parse(string text, string newline) =>
        SyntaxFactory.ParseMemberDeclaration(text)!.WithLeadingTrivia(SyntaxFactory.EndOfLine(newline));

    private static string ClassText(string className, List<LogMethod> methods, string nl, bool separateFile)
    {
        var sb = new StringBuilder();
        sb.Append("internal static partial class ").Append(className).Append(nl).Append('{').Append(nl);
        sb.AppendJoin(nl, methods.Select(m => MethodText(m, nl, separateFile)));
        return sb.Append('}').Append(nl).ToString();
    }

    private static string MethodText(LogMethod method, string nl, bool separateFile)
    {
        string parameters = string.Join(", ", ParameterList(method, separateFile).Prepend("this ILogger logger"));
        IReadOnlyList<string>? parts = MessageLines.Split(method.MessageLiteral);
        string level = method.Level is null ? "" : $"Level = LogLevel.{method.Level}, ";
        string attribute = parts is null
            ? $"    [LoggerMessage({level}Message = {method.MessageLiteral})]{nl}"
            : MessageLines.BrokenAttribute(method.Level, parts, nl);
        return attribute + $"    internal static partial void {method.Name}({parameters});{nl}";
    }

    private static IEnumerable<string> ParameterList(LogMethod method, bool separateFile)
    {
        if (method.Level is null)
        {
            yield return "LogLevel level";
        }

        if (method.Exception is not null)
        {
            string type = separateFile
                ? Display(method.Exception.Type) + (method.Exception.TypeText.EndsWith('?') ? "?" : "")
                : method.Exception.TypeText;
            yield return $"{type} {method.ExceptionName}";
        }

        foreach (SiteArgument argument in method.Arguments)
        {
            yield return $"{(separateFile ? Display(argument.Type) : argument.TypeText)} {argument.ParameterName}";
        }
    }

    private static string Display(ITypeSymbol type) => type.ToDisplayString(SeparateFileFormat);

    /// <summary>Microsoft.Extensions.Logging and every namespace a parameter type needs, less those already in scope.</summary>
    private static SortedSet<string> Usings(string fileNamespace, List<LogMethod> methods, Compilation compilation)
    {
        HashSet<string> global = GlobalUsings(compilation);
        var needed = new SortedSet<string>(StringComparer.Ordinal) { "Microsoft.Extensions.Logging" };
        IEnumerable<ITypeSymbol> types = methods.SelectMany(m =>
            m.Arguments.Select(a => a.Type).Concat(m.Exception is null ? [] : [m.Exception.Type])
        );
        foreach (INamespaceSymbol ns in types.SelectMany(NamespacesOf))
        {
            string name = ns.ToDisplayString();
            bool inScope = (fileNamespace == name) || fileNamespace.StartsWith(name + ".", StringComparison.Ordinal);
            if (!ns.IsGlobalNamespace && !inScope && !global.Contains(name))
            {
                needed.Add(name);
            }
        }

        return needed;
    }

    private static IEnumerable<INamespaceSymbol> NamespacesOf(ITypeSymbol type) =>
        type switch
        {
            IArrayTypeSymbol array => NamespacesOf(array.ElementType),
            INamedTypeSymbol { SpecialType: not SpecialType.None } => [],
            INamedTypeSymbol named => named.TypeArguments.SelectMany(NamespacesOf).Prepend(Outermost(named).ContainingNamespace),
            _ => [],
        };

    private static INamedTypeSymbol Outermost(INamedTypeSymbol type) => type.ContainingType is null ? type : Outermost(type.ContainingType);

    private static HashSet<string> GlobalUsings(Compilation compilation) =>
        compilation
            .SyntaxTrees.Select(t => (CompilationUnitSyntax)t.GetRoot())
            .SelectMany(r => r.Usings)
            .Where(u => (u.GlobalKeyword != default) && (u.Alias is null) && (u.StaticKeyword == default) && (u.Name is not null))
            .Select(u => u.Name!.ToString().Replace("global::", "", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
}
