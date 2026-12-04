using Avalonia.Media;
using Yaat.Client.Theming;

namespace Yaat.Client.Views.Authoring;

/// <summary>The Scenario Editor's icons (16 x 16, drawn as lines unless noted) and colours.</summary>
public static class ScenarioEditorIcons
{
    /// <summary>The palette key of a modified badge and of warnings.</summary>
    public const string Amber = ThemeKeys.Warning;

    /// <summary>The palette key of a server-changed badge.</summary>
    public const string Blue = ThemeKeys.Accent;

    /// <summary>The palette key of a corrupt badge.</summary>
    public const string Red = ThemeKeys.Danger;

    /// <summary>The palette key of a local-only badge.</summary>
    public const string Green = ThemeKeys.Success;

    /// <summary>The palette key of a gone-from-server badge.</summary>
    public const string Grey = ThemeKeys.TextSubtle;

    /// <summary>The palette key of a corrupt row's tint (a flat raised fill).</summary>
    public const string CorruptTint = ThemeKeys.SurfaceRaised;

    /// <summary>The palette key of a row name.</summary>
    public const string Text = ThemeKeys.Text;

    /// <summary>The palette key of a dimmed row name.</summary>
    public const string Dim = ThemeKeys.TextSubtle;

    /// <summary>A filled dot: modified.</summary>
    public static readonly Geometry Dot = Geometry.Parse("M4,8 A4,4 0 1 1 12,8 A4,4 0 1 1 4,8 Z");

    /// <summary>A cloud with a down arrow: server changed.</summary>
    public static readonly Geometry CloudArrow = Geometry.Parse(Cloud + " M8,7 V12 M6,10 L8,12 L10,10");

    /// <summary>A crossed-out cloud: gone from server.</summary>
    public static readonly Geometry CloudCrossed = Geometry.Parse(Cloud + " M2.5,2.5 L13.5,13.5");

    /// <summary>A warning triangle: corrupt, notices and the offline status.</summary>
    public static readonly Geometry Warning = Geometry.Parse("M8,2 L14.5,13.5 L1.5,13.5 Z M8,6.5 V10 M8,11.3 V12.3");

    /// <summary>A disc (filled): the ground of the Info glyph, drawn under <see cref="Info"/>.</summary>
    public static readonly Geometry InfoDisc = Geometry.Parse("M1,8 A7,7 0 1 1 15,8 A7,7 0 1 1 1,8 Z");

    /// <summary>An "i": the Info glyph's letter, drawn on <see cref="InfoDisc"/>.</summary>
    public static readonly Geometry Info = Geometry.Parse("M8,7 V11.8 M8,4.2 V5.2");

    /// <summary>A circle with an exclamation mark: an error.</summary>
    public static readonly Geometry Error = Geometry.Parse("M8,1.5 A6.5,6.5 0 1 1 8,14.5 A6.5,6.5 0 1 1 8,1.5 Z M8,4.5 V8.8 M8,10.8 V11.8");

    /// <summary>A check mark: the Checks badge with no findings.</summary>
    public static readonly Geometry Check = Geometry.Parse("M3,8.5 L6.5,12 L13,4.5");

    /// <summary>A laptop: local only.</summary>
    public static readonly Geometry Laptop = Geometry.Parse(
        "M4,3.5 H12 A1,1 0 0 1 13,4.5 V9.5 A1,1 0 0 1 12,10.5 H4 A1,1 0 0 1 3,9.5 V4.5 A1,1 0 0 1 4,3.5 Z M1.5,12.5 H14.5"
    );

    /// <summary>A circular arrow: Refresh.</summary>
    public static readonly Geometry Refresh = Geometry.Parse("M13,8 A5,5 0 1 1 11.5,4.4 M12,1.8 V5 H8.8");

    private const string Cloud = "M4.5,11.5 H11.5 A2.8,2.8 0 0 0 11.8,5.9 A4,4 0 0 0 4.2,6.6 A2.5,2.5 0 0 0 4.5,11.5 Z";
}
