using System.Text.RegularExpressions;
using Xunit;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>
/// The application windows (everything under <c>Views</c> outside the single-theme radar, ground and map surfaces) take every
/// chrome color from the theme palette through <c>{DynamicResource ...}</c>, so they read on Dark and Light. A hex or named
/// color literal is allowed only when it is data (a swatch, a map or video-map color) or a fixed look, listed below with its
/// reason.
/// </summary>
public partial class WindowSourceGuardTests
{
    /// <summary>
    /// Color literals that are allowed, by file and the literal (the attribute value: a hex color or a color name), matched
    /// anywhere in that file. Every entry names why.
    /// </summary>
    private static readonly (string File, string Literal, string Reason)[] Allowlist =
    [
        ("App.axaml", "#EEEBE0", PaperPalette),
        ("App.axaml", "#BFBBAE", PaperPalette),
        ("App.axaml", "#111111", PaperPalette),
        ("App.axaml", "#A02020", PaperPalette),
        ("App.axaml", "#9FA0B0", PaperPalette),
        ("App.axaml", "#F5F4EB", PaperPalette),
        ("App.axaml", "#A01020", PaperPalette),
        ("App.axaml", "#1C6E2E", PaperPalette),
        ("App.axaml", "#E01020", PaperPalette),
        ("App.axaml", "#FFD76A", PaperPalette),
        ("MainWindow.axaml", "#553A8C", "The PLAYBACK badge, a solid purple fill with white text, one look on both themes."),
        (
            "MainWindow.axaml",
            "White",
            "White text on a solid badge fill (PLAYBACK, and the live-session badge's status color), one look on both themes."
        ),
        ("FlightStripControl.axaml", "#1F3FA0", "Strip paper (a printed card), the same on both themes."),
        ("FlightStripControl.axaml", "White", "Strip paper (a printed card), the same on both themes."),
        ("FlightStripControl.axaml", "#8018C7FF", FindHighlight),
        ("FlightStripControl.axaml", "#2818C7FF", FindHighlight),
        ("FlightStripControl.axaml", "#FF18C7FF", FindHighlight),
        ("VStripsView.axaml", "#808080", "The outline of an external bay button, a neutral grey that reads on both themes."),
        ("VStripsView.axaml", "#6A2525", DragOver),
        ("VStripsView.axaml", "#E05555", DragOver),
        ("VStripsView.axaml", "#4A4430", DragOver),
        ("VStripsView.axaml", "#FFD700", DragOver),
        ("VStripsView.axaml", "#992020", Disconnected),
        ("VStripsView.axaml", "#cc4040", Disconnected),
        (
            "VStripsView.axaml",
            "White",
            "White text on a solid fill (the DISCONNECTED banner, the queued-strips badge, the action buttons), one look on both themes."
        ),
        ("VStripsView.axaml", "#3A1A1A", TrashZone),
        ("VStripsView.axaml", "#8A3A3A", TrashZone),
        ("VStripsView.axaml", "#E0C0C0", TrashZone),
        ("VStripsView.axaml", "#C43333", "The queued-strips count badge, a solid red fill with white text."),
        ("VStripsView.axaml", "#2F6FB8", ActionButton),
        ("VStripsView.axaml", "#2EA37A", ActionButton),
        ("VStripsView.axaml", "#B8323A", ActionButton),
    ];

    private const string PaperPalette = "The flight-strip paper palette, the same on both themes (a strip is a printed card).";
    private const string FindHighlight = "The Find highlight on a strip: a cyan overlay drawn over the strip paper, the same on both themes.";
    private const string DragOver =
        "Transient drag-over feedback on the trash zone or a bay button: a saturated state fill that reads on both themes.";
    private const string Disconnected = "The DISCONNECTED banner, a solid red fill with white text, one look on both themes.";
    private const string TrashZone = "The trash zone: a dark red tile with its own light glyph, one look on both themes.";
    private const string ActionButton = "A solid colored action button (blue, green or red) with white text, one look on both themes.";

    [Fact]
    public void ThemedViews_HaveNoColorLiterals()
    {
        string root = RepoRoot();
        List<string> offenders = [];
        foreach (string file in ThemedFiles(root))
        {
            string name = Path.GetFileName(file);
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (Match match in ColorLiteral().Matches(lines[i]))
                {
                    string literal = match.Value[2..^1];
                    if (!Allowlist.Any(a => (a.File == name) && (a.Literal == literal)))
                    {
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {literal}");
                    }
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"{offenders.Count} color literals in themed views (use a palette {{DynamicResource}}):\n" + string.Join('\n', offenders)
        );
    }

    /// <summary>
    /// The source roots whose views are themed: the client app, the vStrips chrome and the Core views (the single-theme
    /// surfaces are skipped by <see cref="IsSingleTheme"/>).
    /// </summary>
    private static readonly string[][] ThemedRoots =
    [
        ["src", "Yaat.Client"],
        ["src", "Yaat.Client.Strips"],
        ["src", "Yaat.Client.Core"],
    ];

    /// <summary>
    /// The directories of a root that hold views or their code; <c>Yaat.Client</c> also holds the view-models and
    /// <c>App.axaml</c>.
    /// </summary>
    private static IEnumerable<(string Dir, string Base)> ThemedDirs(string root)
    {
        foreach (string[] parts in ThemedRoots)
        {
            string project = Path.Combine([root, .. parts]);
            string[] subdirs = parts[1] == "Yaat.Client" ? ["Views", "ViewModels"] : ["Views"];
            foreach (string sub in subdirs)
            {
                string dir = Path.Combine(project, sub);
                if (Directory.Exists(dir))
                {
                    yield return (dir, project);
                }
            }
        }
    }

    /// <summary>The scope, ground and map surfaces, the canvases, the renderers and the radar palette draw one look on every theme.</summary>
    private static bool IsSingleTheme(string dir, string file)
    {
        string[] single = ["Scope", "Ground", "Map"];
        string rel = Path.GetRelativePath(dir, file);
        string name = Path.GetFileName(file);
        return single.Any(s => rel.StartsWith(s + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            || name.Contains("Canvas")
            || name.Contains("Renderer")
            || name.Contains("RadarPalette")
            || name.StartsWith("GroundViewModel", StringComparison.Ordinal);
    }

    private static IEnumerable<string> ThemedFiles(string root)
    {
        foreach ((string dir, string project) in ThemedDirs(root))
        {
            IEnumerable<string> files = Directory.EnumerateFiles(dir, "*.axaml", SearchOption.AllDirectories);
            foreach (string file in files.Where(f => !IsSingleTheme(dir, f)))
            {
                yield return file;
            }
        }
        yield return Path.Combine(root, "src", "Yaat.Client", "App.axaml");
    }

    /// <summary>A hex color attribute value, or a named color (Transparent excepted) as a brush or color value.</summary>
    [GeneratedRegex(
        "=\"#[0-9A-Fa-f]{3,8}\"|=\"(?:White|Black|Gray|Grey|LightGray|LightGrey|DarkGray|DarkGrey|DimGray|Silver|Red|DarkRed|Green|"
            + "LightGreen|DarkGreen|Lime|Blue|LightBlue|DodgerBlue|SteelBlue|Orange|DarkOrange|Yellow|Gold|Cyan|Magenta|Salmon|Tomato|"
            + "Crimson|Goldenrod|Khaki|WhiteSmoke|Gainsboro)\""
    )]
    private static partial Regex ColorLiteral();

    /// <summary>
    /// Code color literals that are allowed, by file and the literal (the whole parse or build call, a quoted hex string or a
    /// named brush), matched anywhere in that file. Every entry names why.
    /// </summary>
    private static readonly (string File, string Literal, string Reason)[] CodeAllowlist =
    [
        (
            "FavoritesBarView.axaml.cs",
            "Brushes.Black",
            "A favorite button is painted with the user's chosen background and text colors (data, not chrome); its black rim "
                + "frames that pair on either theme."
        ),
        (
            "FavoritesBarView.axaml.cs",
            "Color.Parse(fallback)",
            "A favorite's colors are the user's own pair (data), with the default pair as the fallback."
        ),
        ("FlightStripControl.axaml.cs", "Brushes.Black", "Barcode bars and printed text on the strip paper, black on both themes."),
        ("FlightStripControl.axaml.cs", "Brushes.Red", "The void slash across a strip, red on the paper on both themes."),
        (
            "VStripsView.axaml.cs",
            "Color.FromRgb(0xFF, 0xD7, 0x00)",
            "The drop-insertion line, the same yellow as the drag-over bay outline on both themes."
        ),
        ("HexColorConverter.cs", "\"#00FF00\"", "A doc comment example, and the converter handles the user's own color strings (data)."),
        ("HexColorConverter.cs", "\"#FFFFFF\"", "The converter's fallback for an empty user color string (data)."),
        ("MainViewModel.LiveSession.cs", "\"#2F6F3E\"", LiveBadge),
        ("MainViewModel.LiveSession.cs", "\"#8A6D1F\"", LiveBadge),
        ("MainViewModel.LiveSession.cs", "\"#553A8C\"", LiveBadge),
        ("MainViewModel.LiveSession.cs", "\"#8C2F2F\"", LiveBadge),
        ("SettingsViewModel.cs", "\"#00FF00\"", UserColor),
        ("SettingsViewModel.cs", "\"#888888\"", UserColor),
        ("SettingsViewModel.cs", "\"#FFA500\"", UserColor),
        ("SettingsViewModel.cs", "\"#FFFFFF\"", UserColor),
        ("RouteComposerViewModel.cs", "\"#4FC3F7\"", "The default route color, drawn on the map (data)."),
    ];

    private const string LiveBadge = "A solid status fill with white text on the live-session badge, one look on both themes.";
    private const string UserColor = "The default of a color the user picks (data, shown in a swatch).";

    [Fact]
    public void ThemedCode_HaveNoColorLiterals()
    {
        string root = RepoRoot();
        List<string> offenders = [];
        foreach (string file in ThemedCodeFiles(root))
        {
            string name = Path.GetFileName(file);
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (Match match in CodeColorLiteral().Matches(lines[i]))
                {
                    if (!CodeAllowlist.Any(a => (a.File == name) && (a.Literal == match.Value)))
                    {
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {match.Value}");
                    }
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"{offenders.Count} color literals in themed code (use ThemeBind or a palette key):\n" + string.Join('\n', offenders)
        );
    }

    /// <summary>The views' and view-models' code outside the single-theme surfaces and the terminal color scheme.</summary>
    private static IEnumerable<string> ThemedCodeFiles(string root)
    {
        foreach ((string dir, _) in ThemedDirs(root))
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(file);
                if (
                    IsSingleTheme(dir, file)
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

    /// <summary>
    /// A parsed color or brush or a built color with its whole argument list, a quoted hex string of 3 to 8 digits, or a named
    /// brush (Transparent excepted).
    /// </summary>
    [GeneratedRegex(
        @"\b(?:Solid)?(?:Color)?Brush\.Parse\([^)]*\)|\bColor\.Parse\([^)]*\)|\bnew\s+Color\([^)]*\)|\bColor\.From(?:Rgb|Argb)\([^)]*\)"
            + @"|""#[0-9A-Fa-f]{3,8}""|\bBrushes\.(?!Transparent\b)[A-Z]\w*"
    )]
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
