using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Yaat.LoggerMessageCodemod;

/// <summary>One file's paths, its first namespace and the class name its generated methods go in.</summary>
internal sealed class FileContext
{
    public FileContext(string fullPath, string relativePath, CompilationUnitSyntax root)
    {
        FullPath = fullPath;
        RelativePath = relativePath;
        Root = root;
        Namespace = root.Members.OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
        NamespaceName = Namespace?.Name.ToString() ?? "";
        string fileName = Path.GetFileName(fullPath);
        Stem = fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? fileName[..^3] : fileName;
        ClassName = string.Concat(Stem.Where(char.IsLetterOrDigit)) + "Log";
        Newline = root.ToFullString().Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    }

    public string FullPath { get; }

    public string RelativePath { get; }

    public CompilationUnitSyntax Root { get; }

    public BaseNamespaceDeclarationSyntax? Namespace { get; }

    public string NamespaceName { get; }

    public string Stem { get; }

    public string ClassName { get; }

    public string Newline { get; }

    /// <summary>A position whose scope is the generated class's: inside the namespace, outside every type.</summary>
    public int ScopePosition =>
        Namespace switch
        {
            { Members.Count: > 0 } n => n.Members[0].SpanStart,
            FileScopedNamespaceDeclarationSyntax f => f.SemicolonToken.Span.End,
            NamespaceDeclarationSyntax n => n.OpenBraceToken.Span.End,
            _ => Root.Usings.LastOrDefault()?.Span.End ?? 0,
        };

    public bool IsInFileNamespace(SyntaxNode node) =>
        (Namespace is null) || (node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().LastOrDefault() == Namespace);

    public string Location(SyntaxNode node) => $"{RelativePath}:{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
}
