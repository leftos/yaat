using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Yaat.LoggerMessageCodemod;

/// <summary>A site with the guard to drop (if any) and the generated method it calls.</summary>
internal sealed record PlannedSite(LogSite Site, IfStatementSyntax? Guard, LogMethod Method);

/// <summary>Converts the sites of one file and writes its {FileStem}Log class.</summary>
internal static class FileConverter
{
    private const int MaxMethodsInFile = 40;

    public static async Task<IReadOnlyList<FileEdit>> ConvertAsync(Document document, Compilation compilation, NamespaceNames names, RunReport report)
    {
        SyntaxTree tree = (await document.GetSyntaxTreeAsync())!;
        SemanticModel model = compilation.GetSemanticModel(tree);
        var root = (CompilationUnitSyntax)await tree.GetRootAsync();
        var context = new FileContext(document.FilePath!, Runner.RelativePath(Directory.GetCurrentDirectory(), document.FilePath!), root);
        List<LogSite> sites = CollectSites(root, model, context, report);
        if (sites.Count == 0)
        {
            return [];
        }

        ClassDeclarationSyntax? existing = FindExistingClass(root, context.ClassName);
        string? conflict = ClassConflict(compilation, context, existing);
        if (conflict is not null)
        {
            sites.ForEach(s => report.Skip(context.Location(s.Invocation), conflict));
            return [];
        }

        List<PlannedSite> planned = Plan(sites, model, context, names, report);
        SourceText source = await document.GetTextAsync();
        return BuildEdits(planned, context, existing, source.Encoding ?? new UTF8Encoding(false), model);
    }

    private static List<LogSite> CollectSites(CompilationUnitSyntax root, SemanticModel model, FileContext context, RunReport report)
    {
        var sites = new List<LogSite>();
        foreach (InvocationExpressionSyntax invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(SiteAnalyzer.MightBeSite))
        {
            SiteResult result = SiteAnalyzer.Analyze(invocation, model, context.ScopePosition);
            if (result.SkipReason is not null)
            {
                report.Skip(context.Location(invocation), result.SkipReason);
            }
            else if (result.Site is not null && !context.IsInFileNamespace(invocation))
            {
                report.Skip(context.Location(invocation), "outside the file's first namespace");
            }
            else if (result.Site is not null)
            {
                sites.Add(result.Site);
            }
        }

        return sites;
    }

    private static ClassDeclarationSyntax? FindExistingClass(CompilationUnitSyntax root, string className) =>
        root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => (c.Identifier.ValueText == className) && c.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax);

    private static string? ClassConflict(Compilation compilation, FileContext context, ClassDeclarationSyntax? existing)
    {
        string metadataName = context.NamespaceName.Length == 0 ? context.ClassName : context.NamespaceName + "." + context.ClassName;
        INamedTypeSymbol? type = compilation.GetTypeByMetadataName(metadataName);
        return (type is not null) && (existing is null) ? $"class {context.ClassName} is already declared in another file" : null;
    }

    private static List<PlannedSite> Plan(List<LogSite> sites, SemanticModel model, FileContext context, NamespaceNames names, RunReport report)
    {
        var byKey = new Dictionary<string, LogMethod>(StringComparer.Ordinal);
        var planned = new List<PlannedSite>();
        foreach (LogSite site in sites)
        {
            var draft = new LogMethod("", site.Level, site.MessageLiteral, site.Exception, site.Arguments);
            if (!byKey.TryGetValue(draft.Key, out LogMethod? method))
            {
                method = draft with { Name = names.Claim(context.NamespaceName, Template.MethodName(site.Template)) };
                byKey[draft.Key] = method;
            }

            IfStatementSyntax? guard = GuardAnalyzer.FindDroppable(site, model, out string verdict);
            string level = site.Level ?? "Dynamic";
            report.Convert(
                context.Location(site.Invocation),
                $"{level} {method.Name}({LogClassWriter.Parameters(method)})",
                verdict,
                site.Level is null
            );
            planned.Add(new PlannedSite(site, guard, method));
        }

        return planned;
    }

    private static List<FileEdit> BuildEdits(
        List<PlannedSite> planned,
        FileContext context,
        ClassDeclarationSyntax? existing,
        Encoding encoding,
        SemanticModel model
    )
    {
        List<LogMethod> methods = [.. planned.Select(p => p.Method).Distinct()];
        CompilationUnitSyntax rewritten = CallRewriter.Rewrite(context.Root, planned);
        string newline = context.Newline;
        int total = methods.Count + (existing?.Members.Count ?? 0);
        if ((existing is null) && (total > MaxMethodsInFile))
        {
            string logPath = Path.Combine(Path.GetDirectoryName(context.FullPath)!, context.Stem + ".Log.cs");
            string logText = LogClassWriter.SeparateFile(context, methods, model.Compilation);
            return [new FileEdit(context.FullPath, rewritten.ToFullString(), encoding), new FileEdit(logPath, logText, encoding)];
        }

        CompilationUnitSyntax withClass = LogClassWriter.AddToFile(rewritten, context, methods, newline);
        return [new FileEdit(context.FullPath, withClass.ToFullString(), encoding)];
    }
}
