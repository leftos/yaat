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
        (
            "FlightStripControl.axaml",
            "<Setter Property=\"BorderBrush\" Value=\"#1F3FA0\" />",
            "Strip paper (a printed card), the same on both themes."
        ),
        ("FlightStripControl.axaml", "<Setter Property=\"Foreground\" Value=\"White\" />", "Strip paper (a printed card), the same on both themes."),
        ("FlightStripControl.axaml", "<Setter Property=\"CaretBrush\" Value=\"White\" />", "Strip paper (a printed card), the same on both themes."),
        (
            "FlightStripControl.axaml",
            "<Border IsVisible=\"{Binding IsFindMatch}\" IsHitTestVisible=\"False\" BorderBrush=\"#8018C7FF\" BorderThickness=\"2\" Margin=\"-2\" />",
            "The Find highlight on a strip: a cyan overlay drawn over the strip paper, the same on both themes."
        ),
        (
            "FlightStripControl.axaml",
            "Background=\"#2818C7FF\"",
            "The Find highlight on a strip: a cyan overlay drawn over the strip paper, the same on both themes."
        ),
        (
            "FlightStripControl.axaml",
            "BorderBrush=\"#FF18C7FF\"",
            "The Find highlight on a strip: a cyan overlay drawn over the strip paper, the same on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Setter Property=\"BorderBrush\" Value=\"#808080\" />",
            "The outline of an external bay button, a neutral grey that reads on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Setter Property=\"Background\" Value=\"#6A2525\" />",
            "Transient drag-over feedback on the trash zone or a bay button: a saturated state fill that reads on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Setter Property=\"BorderBrush\" Value=\"#E05555\" />",
            "Transient drag-over feedback on the trash zone or a bay button: a saturated state fill that reads on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Setter Property=\"Background\" Value=\"#4A4430\" />",
            "Transient drag-over feedback on the trash zone or a bay button: a saturated state fill that reads on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Setter Property=\"BorderBrush\" Value=\"#FFD700\" />",
            "Transient drag-over feedback on the trash zone or a bay button: a saturated state fill that reads on both themes."
        ),
        ("VStripsView.axaml", "Background=\"#992020\"", "The DISCONNECTED banner, a solid red fill with white text, one look on both themes."),
        ("VStripsView.axaml", "BorderBrush=\"#cc4040\"", "The DISCONNECTED banner, a solid red fill with white text, one look on both themes."),
        (
            "VStripsView.axaml",
            "Foreground=\"White\"",
            "White text on a solid fill (the DISCONNECTED banner, the Print Blank Strip button), one look on both themes."
        ),
        ("VStripsView.axaml", "Background=\"#3A1A1A\"", "The trash zone: a dark red tile with its own light glyph, one look on both themes."),
        ("VStripsView.axaml", "BorderBrush=\"#8A3A3A\"", "The trash zone: a dark red tile with its own light glyph, one look on both themes."),
        ("VStripsView.axaml", "Stroke=\"#E0C0C0\"", "The trash zone: a dark red tile with its own light glyph, one look on both themes."),
        ("VStripsView.axaml", "Background=\"#C43333\"", "The queued-strips count badge, a solid red fill with white text."),
        (
            "VStripsView.axaml",
            "<TextBlock Text=\"{Binding Printer.BadgeText}\" FontFamily=\"{StaticResource MonoFont}\" FontSize=\"10\" Foreground=\"White\" />",
            "White text on the solid red queued-strips badge."
        ),
        (
            "VStripsView.axaml",
            "Background=\"#2F6FB8\"",
            "A solid colored action button (blue, green or red) with white text, one look on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Button Content=\"Request Strip\" Background=\"#2EA37A\" Foreground=\"White\" Padding=\"14,4\" Click=\"OnRequestStripClick\" />",
            "A solid colored action button (blue, green or red) with white text, one look on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Button Content=\"Move to Bay\" Background=\"#2F6FB8\" Foreground=\"White\" Padding=\"14,4\" Click=\"OnArrivalMoveToBayClick\" />",
            "A solid colored action button (blue, green or red) with white text, one look on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Button Content=\"Move All to Bay\" Background=\"#2F6FB8\" Foreground=\"White\" Padding=\"14,4\" Click=\"OnArrivalMoveAllToBayClick\" />",
            "A solid colored action button (blue, green or red) with white text, one look on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Button Content=\"Delete\" Background=\"#B8323A\" Foreground=\"White\" Padding=\"14,4\" Click=\"OnArrivalDeleteClick\" />",
            "A solid colored action button (blue, green or red) with white text, one look on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Button Content=\"Move to Bay\" Background=\"#2F6FB8\" Foreground=\"White\" Padding=\"14,4\" Click=\"OnDepartureMoveToBayClick\" />",
            "A solid colored action button (blue, green or red) with white text, one look on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Button Content=\"Move All to Bay\" Background=\"#2F6FB8\" Foreground=\"White\" Padding=\"14,4\" Click=\"OnDepartureMoveAllToBayClick\" />",
            "A solid colored action button (blue, green or red) with white text, one look on both themes."
        ),
        (
            "VStripsView.axaml",
            "<Button Content=\"Delete\" Background=\"#B8323A\" Foreground=\"White\" Padding=\"14,4\" Click=\"OnDepartureDeleteClick\" />",
            "A solid colored action button (blue, green or red) with white text, one look on both themes."
        ),
    ];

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
                string text = lines[i].Trim();
                if (!ColorLiteral().IsMatch(text))
                {
                    continue;
                }
                if (!Allowlist.Any(a => (a.File == name) && (a.Line == text)))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {text}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"{offenders.Count} color literals in themed views (use a palette {{DynamicResource}}):\n" + string.Join('\n', offenders)
        );
    }

    /// <summary>The source roots whose views are themed: the client app, the vStrips chrome and the Core views (the single-theme surfaces are skipped by <see cref="IsSingleTheme"/>).</summary>
    private static readonly string[][] ThemedRoots =
    [
        ["src", "Yaat.Client"],
        ["src", "Yaat.Client.Strips"],
        ["src", "Yaat.Client.Core"],
    ];

    /// <summary>The directories of a root that hold views or their code; <c>Yaat.Client</c> also holds the view-models and <c>App.axaml</c>.</summary>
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
        "=\"#[0-9A-Fa-f]{3,8}\"|=\"(?:White|Black|Gray|Grey|LightGray|LightGrey|DarkGray|DarkGrey|DimGray|Silver|Red|DarkRed|Green|LightGreen|DarkGreen|Lime|Blue|LightBlue|DodgerBlue|SteelBlue|Orange|DarkOrange|Yellow|Gold|Cyan|Magenta|Salmon|Tomato|Crimson|Goldenrod|Khaki|WhiteSmoke|Gainsboro)\""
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
        ("FlightStripControl.axaml.cs", "Fill = Brushes.Black,", "A barcode bar drawn on the strip paper, black on both themes."),
        ("FlightStripControl.axaml.cs", "Brushes.Black,", "Printed text on the strip paper, black on both themes."),
        ("FlightStripControl.axaml.cs", "Stroke = Brushes.Red,", "The void slash across a strip, red on the paper on both themes."),
        (
            "VStripsView.axaml.cs",
            "Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x00)),",
            "The drop-insertion line, the same yellow as the drag-over bay outline on both themes."
        ),
        (
            "FavoritesBarView.axaml.cs",
            "Color.TryParse(color, out Color parsed) ? new SolidColorBrush(parsed) : new SolidColorBrush(Color.Parse(fallback));",
            "A favorite's colors are the user's own pair (data), with the default pair as the fallback."
        ),
        (
            "HexColorConverter.cs",
            "/// Two-way converter between a hex color string (e.g. \"#00FF00\") and <see cref=\"Color\"/>.",
            "A doc comment example, and the converter handles the user's own color strings (data)."
        ),
        ("HexColorConverter.cs", "return \"#FFFFFF\";", "The converter's fallback for an empty user color string (data)."),
        (
            "MainViewModel.LiveSession.cs",
            "public const string LiveBadgeColor = \"#2F6F3E\";",
            "A solid status fill with white text on the live-session badge, one look on both themes."
        ),
        (
            "MainViewModel.LiveSession.cs",
            "public const string PausedBadgeColor = \"#8A6D1F\";",
            "A solid status fill with white text on the live-session badge, one look on both themes."
        ),
        (
            "MainViewModel.LiveSession.cs",
            "public const string PlaybackBadgeColor = \"#553A8C\";",
            "A solid status fill with white text on the live-session badge, one look on both themes."
        ),
        (
            "MainViewModel.LiveSession.cs",
            "public const string FeedLostBadgeColor = \"#8C2F2F\";",
            "A solid status fill with white text on the live-session badge, one look on both themes."
        ),
        (
            "SettingsViewModel.cs",
            "private string _assignmentTintColor = \"#00FF00\";",
            "The default of a color the user picks (data, shown in a swatch)."
        ),
        (
            "SettingsViewModel.cs",
            "private string _unassignedTintColor = \"#888888\";",
            "The default of a color the user picks (data, shown in a swatch)."
        ),
        (
            "SettingsViewModel.cs",
            "private string _otherRpoTintColor = \"#FFA500\";",
            "The default of a color the user picks (data, shown in a swatch)."
        ),
        ("SettingsViewModel.cs", "private string _selectedColor = \"#FFFFFF\";", "The default of a color the user picks (data, shown in a swatch)."),
        ("RouteComposerViewModel.cs", "public const string DefaultColor = \"#4FC3F7\";", "The default route color, drawn on the map (data)."),
    ];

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
                string text = lines[i].Trim();
                if (!CodeColorLiteral().IsMatch(text))
                {
                    continue;
                }
                if (!CodeAllowlist.Any(a => (a.File == name) && (a.Line == text)))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {text}");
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

    /// <summary>A parsed color or brush, a built color, a hex string of 3 to 8 digits, or a named brush (Transparent excepted).</summary>
    [GeneratedRegex(
        @"\b(?:Solid)?(?:Color)?Brush\.Parse\(|\bColor\.Parse\(|\bnew\s+Color\(|\bColor\.From(?:Rgb|Argb)\(|""#[0-9A-Fa-f]{3,8}""|\bBrushes\.(?!Transparent\b)[A-Z]\w*"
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
