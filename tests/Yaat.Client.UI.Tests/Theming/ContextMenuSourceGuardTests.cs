using System.Text.RegularExpressions;
using Xunit;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>
/// The context-menu builders draw every text from the Interface font size ramp (<c>MenuText</c>), never a point size.
/// Icon glyph sizes go through <c>MenuText.UseBodyScaled</c>, a multiple of the body size, so none is allowlisted.
/// </summary>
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

    /// <summary>
    /// Color literals that are allowed, by file and the full text matched. Only map-semantics colors belong here: colors
    /// whose meaning comes from the airport-diagram or signage convention rather than the menu chrome, so they read the same
    /// on both themes.
    /// </summary>
    private static readonly (string File, string Match, string Reason)[] ColorAllowlist =
    [
        ("AdvisoryBuilderParts.cs", "Brushes.Gray", "The pattern sketch's runway stroke, a runway-diagram line."),
        (
            "HoldShortLadder.cs",
            "Color.Parse(\"#E8A33D\")",
            "A runway bar's amber, the airport-diagram runway color; a filled mark read on both themes."
        ),
        (
            "HoldShortLadder.cs",
            "Color.Parse(\"#4FB8A8\")",
            "A taxiway bar's teal, the airport-diagram taxiway color; a filled mark read on both themes."
        ),
        ("HoldShortLadder.cs", "Brushes.Black", "The runway or taxiway badge's text on its filled map color."),
        ("PushbackToMenu.cs", "Color.Parse(background)", "A push-target badge's fill, one of the map colors below."),
        ("PushbackToMenu.cs", "Color.Parse(foreground)", "A push-target badge's text, one of the dark text colors below."),
        ("PushbackToMenu.cs", "#E0A84A", "A taxilane badge's fill, the airport-diagram taxilane color."),
        ("PushbackToMenu.cs", "#F2D04B", "A taxiway badge's fill, the yellow of a taxiway sign."),
        ("PushbackToMenu.cs", "#7FD1B9", "A parking spot badge's fill, the airport-diagram spot color."),
        ("PushbackToMenu.cs", "#1B1B1B", "A taxilane or taxiway badge's dark text on its filled sign color."),
        ("PushbackToMenu.cs", "#10241E", "A spot badge's dark text on its filled spot color."),
    ];

    /// <summary>The files outside the context-menu builders whose menus follow the app theme.</summary>
    private static readonly string[] ThemedViewFiles =
    [
        "CommandFlyout.cs",
        "NoteFlyout.cs",
        "FlagFlyout.cs",
        "FavoritesContextMenu.cs",
        "LiveTrafficDvrFlyout.cs",
    ];

    [Fact]
    public void ContextMenus_HaveNoColorLiterals()
    {
        string root = RepoRoot();
        string dir = Path.Combine(root, "src", "Yaat.Client.Core", "ContextMenus");
        IEnumerable<string> files = Directory
            .EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Concat(ThemedViewFiles.Select(f => Path.Combine(root, "src", "Yaat.Client", "Views", f)));
        List<string> offenders = [];
        foreach (string file in files)
        {
            Assert.True(File.Exists(file), file + " is missing");
            string name = Path.GetFileName(file);
            foreach (Match match in ColorLiteral().Matches(File.ReadAllText(file)))
            {
                if (!ColorAllowlist.Any(a => (a.File == name) && (match.Value == a.Match)))
                {
                    offenders.Add($"{name}: {match.Value}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Color literals in the themed context menus (use ThemeKeys through ThemeBind or FlyoutPanelParts):\n" + string.Join('\n', offenders)
        );
    }

    /// <summary>
    /// A parsed color with its whole argument, a hex color, a built color, or a named color or brush. Transparent is no color,
    /// so it is allowed. The allowlist matches a hit's full text, so an allowed <c>Color.Parse("#…")</c> allows that hex only.
    /// </summary>
    [GeneratedRegex(
        @"\b(?:Color|Brush|SolidColorBrush)\.Parse\([^)]*\)|(?<="")#[0-9A-Fa-f]{3,8}\b|\bnew\s+Color\([^)]*\)"
            + @"|\bColor\.From\w+|\b(?:Colors|Brushes)\.(?!Transparent\b)\w+"
    )]
    private static partial Regex ColorLiteral();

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
