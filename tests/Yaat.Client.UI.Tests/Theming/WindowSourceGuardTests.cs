using System.Text.RegularExpressions;
using Xunit;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>
/// The application windows (everything under <c>Views</c> outside the single-theme radar, ground and map surfaces) take every
/// chrome color from the theme palette through <c>{DynamicResource ...}</c>, so they read on Dark and Light. A hex or named
/// color literal is allowed only when it is data (a swatch, a map or video-map color), listed below with its reason.
/// </summary>
public partial class WindowSourceGuardTests
{
    /// <summary>Color literals that are allowed, by file and the trimmed line text. Every entry names why.</summary>
    private static readonly (string File, string Line, string Reason)[] Allowlist =
    [
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripCellBrush\" Color=\"#EEEBE0\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripBorderBrush\" Color=\"#BFBBAE\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripPrintedBrush\" Color=\"#111111\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripFieldNumberBrush\" Color=\"#A02020\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripDropZoneBrush\" Color=\"#9FA0B0\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripSeparatorWhiteBrush\" Color=\"#F5F4EB\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripSeparatorRedBrush\" Color=\"#A01020\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripSeparatorGreenBrush\" Color=\"#1C6E2E\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripDisconnectedBrush\" Color=\"#E01020\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        (
            "App.axaml",
            "<SolidColorBrush x:Key=\"StripSelectedBorderBrush\" Color=\"#FFD76A\" />",
            "The flight-strip paper palette, the same on both themes (a strip is a printed card)."
        ),
        ("MainWindow.axaml", "Background=\"#553A8C\"", "The PLAYBACK badge, a solid purple fill with white text, one look on both themes."),
        (
            "MainWindow.axaml",
            "<TextBlock Text=\"PLAYBACK\" FontSize=\"{DynamicResource UiFontSizeSmall}\" Foreground=\"White\" />",
            "White text on the solid purple PLAYBACK badge."
        ),
        (
            "MainWindow.axaml",
            "<TextBlock Text=\"{Binding LiveSessionBadgeText}\" FontSize=\"{DynamicResource UiFontSizeSmall}\" Foreground=\"White\" />",
            "White text on the live-session badge, whose fill is a solid status color from LiveSessionBadgeBrush."
        ),
    ];

    [Fact]
    public void ThemedViews_HaveNoColorLiterals()
    {
        string root = RepoRoot();
        string client = Path.Combine(root, "src", "Yaat.Client");
        List<string> offenders = [];
        foreach (string file in ThemedFiles(client))
        {
            string name = Path.GetFileName(file);
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string text = lines[i].Trim();
                if (!ColorLiteral().IsMatch(text))
                {
                    continue;
                }
                if (!Allowlist.Any(a => (a.File == name) && (a.Line == text)))
                {
                    offenders.Add($"{Path.GetRelativePath(client, file)}:{i + 1}: {text}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"{offenders.Count} color literals in themed views (use a palette {{DynamicResource}}):\n" + string.Join('\n', offenders)
        );
    }

    private static IEnumerable<string> ThemedFiles(string client)
    {
        string views = Path.Combine(client, "Views");
        string[] single = ["Scope", "Ground", "Map"];
        IEnumerable<string> files = Directory.EnumerateFiles(views, "*.axaml", SearchOption.AllDirectories).Append(Path.Combine(client, "App.axaml"));
        foreach (string file in files)
        {
            string rel = Path.GetRelativePath(views, file);
            if (
                single.Any(s => rel.StartsWith(s + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                || Path.GetFileName(file).Contains("Canvas")
            )
            {
                continue;
            }
            yield return file;
        }
    }

    /// <summary>A hex color attribute value, or a named color (Transparent excepted) as a brush or color value.</summary>
    [GeneratedRegex(
        "=\"#[0-9A-Fa-f]{6,8}\"|=\"(?:White|Black|Gray|Grey|LightGray|LightGrey|DarkGray|DarkGrey|DimGray|Silver|Red|DarkRed|Green|LightGreen|DarkGreen|Lime|Blue|LightBlue|DodgerBlue|SteelBlue|Orange|DarkOrange|Yellow|Gold|Cyan|Magenta|Salmon|Tomato|Crimson|Goldenrod|Khaki|WhiteSmoke|Gainsboro)\""
    )]
    private static partial Regex ColorLiteral();

    /// <summary>Code color literals that are allowed, by file and the trimmed line text. Every entry names why.</summary>
    private static readonly (string File, string Line, string Reason)[] CodeAllowlist =
    [
        (
            "FavoritesBarView.axaml.cs",
            "BorderBrush = Brushes.Black, // a favorite is the user's own color pair; its black rim stays",
            "A favorite button is painted with the user's chosen background and text colors (data, not chrome); its black rim frames that pair on either theme."
        ),
    ];

    [Fact]
    public void ThemedCode_HaveNoColorLiterals()
    {
        string client = Path.Combine(RepoRoot(), "src", "Yaat.Client");
        List<string> offenders = [];
        foreach (string file in ThemedCodeFiles(client))
        {
            string name = Path.GetFileName(file);
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string text = lines[i].Trim();
                if (!CodeColorLiteral().IsMatch(text))
                {
                    continue;
                }
                if (!CodeAllowlist.Any(a => (a.File == name) && (a.Line == text)))
                {
                    offenders.Add($"{Path.GetRelativePath(client, file)}:{i + 1}: {text}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"{offenders.Count} color literals in themed code (use ThemeBind or a palette key):\n" + string.Join('\n', offenders)
        );
    }

    /// <summary>The Views and ViewModels code outside the single-theme surfaces (scope, ground, map, canvases, renderers) and the terminal color scheme.</summary>
    private static IEnumerable<string> ThemedCodeFiles(string client)
    {
        string[] single = ["Scope", "Ground", "Map"];
        foreach (string dirName in new[] { "Views", "ViewModels" })
        {
            string dir = Path.Combine(client, dirName);
            foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(dir, file);
                string name = Path.GetFileName(file);
                if (
                    single.Any(s => rel.StartsWith(s + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    || name.Contains("Canvas")
                    || name.Contains("Renderer")
                    || name.StartsWith("TerminalColorizer", StringComparison.Ordinal)
                    || name.StartsWith("TerminalPanelView", StringComparison.Ordinal)
                )
                {
                    continue;
                }
                yield return file;
            }
        }
    }

    /// <summary>A hex-parsed color, a built color, or a named brush (Transparent excepted).</summary>
    [GeneratedRegex(@"\bColor\.Parse\(""#|\bColor\.From(?:Rgb|Argb)\(|\bBrushes\.(?!Transparent\b)[A-Z]\w*")]
    private static partial Regex CodeColorLiteral();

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
