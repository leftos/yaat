using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Yaat.Client.ContextMenus;
using Yaat.Client.Theming;

namespace Yaat.Client.Views.Scope.FieldMenus;

/// <summary>
/// The radar popups' own shades for the palette keys the shared flyout parts draw from (<see cref="FlyoutPanelParts"/>, the
/// altitude, heading and speed panels, the <see cref="HeadingRose"/> and the quick-command glyphs). The radar stays exactly as
/// it was before the context menus took the app palette: these are the pre-theming literals, set on the popup itself so every
/// part inside resolves them first, whatever the app theme. Where one key replaced two old shades it carries the one the radar
/// panels show most (the altitude rows' climb and descend glyphs for Success and Warning, the toggles' line for Border).
/// </summary>
internal static class RadarPalette
{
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
        (HeadingRose.FaceKey, "#1D2024"),
        (HeadingRose.CardinalKey, "#FFFFFF"),
        (HeadingRose.LabelKey, "#B8C0C9"),
        (HeadingRose.MajorTickKey, "#9AA3AD"),
        (HeadingRose.MinorTickKey, "#4F5762"),
        (HeadingRose.KnobKey, "#0B0D10"),
    ];

    /// <summary>Puts the radar shades in <paramref name="host"/>'s own resources, over the app palette.</summary>
    public static void ApplyTo(Control host)
    {
        foreach ((string key, string color) in Shades)
        {
            host.Resources[key] = new ImmutableSolidColorBrush(Color.Parse(color));
        }
    }
}
