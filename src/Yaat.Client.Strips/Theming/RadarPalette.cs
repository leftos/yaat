using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace Yaat.Client.Theming;

/// <summary>
/// The radar menus' own shades for the palette keys the shared flyout parts draw from (the flyout panel parts, the altitude,
/// heading and speed panels, the heading rose and the quick-command glyphs). The radar stays as it was before the context
/// menus took the app palette: <see cref="ThemePin.RadarMenu"/> merges these pre-theming literals into the pinned menu's
/// resources, in its Dark theme dictionary, so every part inside resolves them first while a descendant that follows a light
/// app (<see cref="ThemePin.FollowApp"/>) still reaches the app palette. Where one key replaced two old shades it carries the
/// one the radar panels show (the altitude rows' climb and descend glyphs for Success and Warning).
/// </summary>
public static class RadarPalette
{
    /// <summary>A heading rose's face, over <see cref="ThemeKeys.ChipFill"/>. Not in the app palette: only a host sets it.</summary>
    public const string RoseFaceKey = "YaatRoseFaceBrush";

    /// <summary>A heading rose's cardinal letters, over <see cref="ThemeKeys.Text"/>.</summary>
    public const string RoseCardinalKey = "YaatRoseCardinalBrush";

    /// <summary>A heading rose's degree labels, over <see cref="ThemeKeys.TextSubtle"/>.</summary>
    public const string RoseLabelKey = "YaatRoseLabelBrush";

    /// <summary>A heading rose's major ticks, over <see cref="ThemeKeys.TextSubtle"/>.</summary>
    public const string RoseMajorTickKey = "YaatRoseMajorTickBrush";

    /// <summary>A heading rose's minor ticks, over <see cref="ThemeKeys.Border"/>.</summary>
    public const string RoseMinorTickKey = "YaatRoseMinorTickBrush";

    /// <summary>A heading rose's knob outline and caption disc, over <see cref="ThemeKeys.WindowBackground"/>.</summary>
    public const string RoseKnobKey = "YaatRoseKnobBrush";

    /// <summary>The text of a radar menu's <c>menu-header-title</c>, the app's Dark text (the menu styles in <c>Menus.axaml</c>).</summary>
    public const string MenuTextKey = "YaatRadarMenuTextBrush";

    /// <summary>The text of a radar menu's subsection, detail and code lines, the app's Dark subtle text.</summary>
    public const string MenuSubtleKey = "YaatRadarMenuSubtleBrush";

    /// <summary>The text of a radar menu's section titles, the app's Dark accent.</summary>
    public const string MenuAccentKey = "YaatRadarMenuAccentBrush";

    private static readonly (string Key, string Color)[] Shades =
    [
        (ThemeKeys.Divider, "#3D3D3D"),
        (ThemeKeys.ChipFill, "#23272C"),
        (ThemeKeys.Border, "#3A414B"),
        (ThemeKeys.TextSubtle, "#A4ADB8"),
        (ThemeKeys.Text, "#CFD5DC"),
        (ThemeKeys.ToggleOnFill, "#24406A"),
        (ThemeKeys.Accent, "#8FC1FF"),
        (ThemeKeys.NowFill, "#2F4A6E"),
        (ThemeKeys.NowEdge, "#5B8DEF"),
        (ThemeKeys.Danger, "#E08A8A"),
        (ThemeKeys.Warning, "#F2B880"),
        (ThemeKeys.Success, "#7FD1B9"),
        (ThemeKeys.Hover, "#16FFFFFF"),
        (ThemeKeys.Selection, "#24FFFFFF"),
        (ThemeKeys.GlyphTower, "#FFC062"),
        (ThemeKeys.GlyphGround, "#6EE0CE"),
        (ThemeKeys.GlyphFlight, "#A8CAFF"),
        (ThemeKeys.GlyphPattern, "#DDBDFF"),
        (ThemeKeys.GlyphScopeAndSim, "#DCE2E8"),
        (ThemeKeys.AltitudeValue, "#E4E7EB"),
        (ThemeKeys.AltitudeGreyed, "#7D838B"),
        (ThemeKeys.Mva, "#E0A84A"),
        (ThemeKeys.LitText, "#FFFFFF"),
        (ThemeKeys.ChipLine, "#33383F"),
        (ThemeKeys.VerbCode, "#9AA3AD"),
        (ThemeKeys.PlainGlyph, "#CCCCCC"),
        (RoseFaceKey, "#1D2024"),
        (RoseCardinalKey, "#FFFFFF"),
        (RoseLabelKey, "#B8C0C9"),
        (RoseMajorTickKey, "#9AA3AD"),
        (RoseMinorTickKey, "#4F5762"),
        (RoseKnobKey, "#0B0D10"),
    ];

    /// <summary>The app-palette keys a radar menu's text styles keep, by the radar key they are copied to.</summary>
    private static readonly (string RadarKey, string AppKey)[] MenuText =
    [
        (MenuTextKey, ThemeKeys.Text),
        (MenuSubtleKey, ThemeKeys.TextSubtle),
        (MenuAccentKey, ThemeKeys.Accent),
    ];

    /// <summary>
    /// A new dictionary holding the radar shades in its Dark theme dictionary, with the app's Dark text, subtle text and accent
    /// under the radar menu text keys (<see cref="MenuTextKey"/> and the rest), which the menu text styles use in a radar menu
    /// because the shades above replace those three keys.
    /// </summary>
    public static ResourceDictionary Create()
    {
        var dark = new ResourceDictionary();
        foreach ((string key, string color) in Shades)
        {
            dark[key] = new ImmutableSolidColorBrush(Color.Parse(color));
        }

        if (Application.Current is { } app)
        {
            foreach ((string radarKey, string appKey) in MenuText)
            {
                if (app.TryGetResource(appKey, ThemeVariant.Dark, out object? brush))
                {
                    dark[radarKey] = brush;
                }
            }
        }

        var palette = new ResourceDictionary();
        palette.ThemeDictionaries[ThemeVariant.Dark] = dark;
        return palette;
    }

    /// <summary>Merges a new radar palette (<see cref="Create"/>) into <paramref name="element"/>'s resources, once.</summary>
    public static void ApplyTo(StyledElement element)
    {
        if (!element.Resources.MergedDictionaries.OfType<ResourceDictionary>().Any(d => d.ContainsKey(Marker)))
        {
            ResourceDictionary palette = Create();
            palette[Marker] = true;
            element.Resources.MergedDictionaries.Add(palette);
        }
    }

    private const string Marker = "YaatRadarPalette";
}
