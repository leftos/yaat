using System.Text.RegularExpressions;
using Xunit;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>The context-menu builders draw every text from the Interface font size ramp (<c>MenuText</c>), never a point size. Icon glyph sizes go through <c>MenuText.UseBodyScaled</c>, a multiple of the body size, so none is allowlisted.</summary>
public partial class ContextMenuSourceGuardTests
{
    /// <summary>Font-size assignments that are allowed, by file and the text matched (a prefix). Every entry names why; none is needed now.</summary>
    private static readonly (string File, string Match, string Reason)[] Allowlist = [];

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
                if (!Allowlist.Any(a => (a.File == name) && match.Value.StartsWith(a.Match, StringComparison.Ordinal)))
                {
                    offenders.Add($"{name}: {match.Value}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Font-size assignments (literal or computed) in the context-menu builders (use MenuText):\n" + string.Join('\n', offenders)
        );
    }

    [GeneratedRegex(@"FontSize\s*=(?!=)[^,;\r\n]*")]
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
