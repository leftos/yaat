using System.Text.RegularExpressions;
using Xunit;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>The context-menu builders draw every text from the Interface font size ramp (<c>MenuText</c>), never a point size. Icon glyph sizes go through <c>MenuText.UseBodyScaled</c>, a multiple of the body size, so none is allowlisted.</summary>
public partial class ContextMenuSourceGuardTests
{
    [Fact]
    public void ContextMenus_HaveNoLiteralFontSizes()
    {
        string root = RepoRoot();
        string dir = Path.Combine(root, "src", "Yaat.Client.Core", "ContextMenus");
        List<string> offenders = [];
        foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            foreach (Match match in LiteralFontSize().Matches(File.ReadAllText(file)))
            {
                offenders.Add($"{name}: {match.Value}");
            }
        }

        Assert.True(offenders.Count == 0, "Literal font sizes in the context-menu builders (use MenuText):\n" + string.Join('\n', offenders));
    }

    [GeneratedRegex(@"FontSize\s*=\s*[0-9][^,;\r\n]*")]
    private static partial Regex LiteralFontSize();

    private static string RepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while ((dir is not null) && !File.Exists(Path.Combine(dir, "yaat.slnx")))
        {
            dir = Path.GetDirectoryName(dir);
        }
        return dir ?? throw new InvalidOperationException("yaat.slnx not found above " + AppContext.BaseDirectory);
    }
}
