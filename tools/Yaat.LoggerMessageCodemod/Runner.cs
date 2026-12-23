using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace Yaat.LoggerMessageCodemod;

internal static class Runner
{
    public static async Task<int> RunAsync(CliOptions options)
    {
        if (!await RestoreAsync(options.ProjectPath))
        {
            return 3;
        }

        using var workspace = MSBuildWorkspace.Create();
        Project project = await workspace.OpenProjectAsync(Path.GetFullPath(options.ProjectPath));
        Compilation compilation =
            await project.GetCompilationAsync() ?? throw new InvalidOperationException($"no compilation for {options.ProjectPath}");
        if (!await ReportCompilationAsync(workspace, project, compilation, options))
        {
            await Console.Error.WriteLineAsync("the project does not compile; nothing converted");
            return 3;
        }

        var report = new RunReport();
        await ConvertDocumentsAsync(project, compilation, options, report);
        report.Print(Console.Out, options.DryRun);
        return 0;
    }

    /// <summary>Prints the workspace's diagnostics and the first compile errors; false when the project has any.</summary>
    private static async Task<bool> ReportCompilationAsync(MSBuildWorkspace workspace, Project project, Compilation compilation, CliOptions options)
    {
        foreach (WorkspaceDiagnostic diagnostic in workspace.Diagnostics)
        {
            await Console.Error.WriteLineAsync($"workspace {diagnostic.Kind}: {diagnostic.Message}");
        }

        List<Diagnostic> errors = [.. compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)];
        int included = SelectDocuments(project, options).Count();
        await Console.Error.WriteLineAsync(
            $"project {project.Name}: {project.Documents.Count()} documents, {included} included, {errors.Count} compile errors"
        );
        foreach (Diagnostic error in errors.Take(5))
        {
            await Console.Error.WriteLineAsync($"compile error: {error}");
        }

        return errors.Count == 0;
    }

    private static async Task ConvertDocumentsAsync(Project project, Compilation compilation, CliOptions options, RunReport report)
    {
        var names = new NamespaceNames(compilation);
        foreach (Document document in SelectDocuments(project, options))
        {
            IReadOnlyList<FileEdit> edits = await FileConverter.ConvertAsync(document, compilation, names, report);
            if (edits.Count > 0)
            {
                report.FileChanged(document.FilePath!);
            }

            foreach (FileEdit edit in options.DryRun ? [] : edits)
            {
                await edit.WriteAsync();
            }
        }
    }

    /// <summary>A design-time build without restored packages has no references, so restore first.</summary>
    private static async Task<bool> RestoreAsync(string projectPath)
    {
        using var restore = System.Diagnostics.Process.Start("dotnet", ["restore", projectPath]);
        await restore.WaitForExitAsync();
        if (restore.ExitCode != 0)
        {
            await Console.Error.WriteLineAsync($"dotnet restore {projectPath} failed with exit {restore.ExitCode}");
        }

        return restore.ExitCode == 0;
    }

    private static IEnumerable<Document> SelectDocuments(Project project, CliOptions options)
    {
        string root = Directory.GetCurrentDirectory();
        return project
            .Documents.Where(d => d.FilePath is not null)
            .Select(d => (Document: d, Relative: RelativePath(root, d.FilePath!)))
            .Where(x => options.IsIncluded(x.Relative))
            .OrderBy(x => x.Relative, StringComparer.Ordinal)
            .Select(x => x.Document);
    }

    public static string RelativePath(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}
