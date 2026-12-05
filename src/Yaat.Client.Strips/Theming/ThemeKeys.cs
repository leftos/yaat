namespace Yaat.Client.Theming;

/// <summary>Resource keys of the app palette defined per theme variant in <c>Theming/Palette.axaml</c>.</summary>
public static class ThemeKeys
{
    public const string WindowBackground = "YaatWindowBackgroundBrush";
    public const string Surface = "YaatSurfaceBrush";
    public const string SurfaceRaised = "YaatSurfaceRaisedBrush";
    public const string ConsoleBackground = "YaatConsoleBackgroundBrush";
    public const string Border = "YaatBorderBrush";
    public const string Divider = "YaatDividerBrush";
    public const string Text = "YaatTextBrush";
    public const string TextSubtle = "SubtleTextBrush";
    public const string Accent = "YaatAccentBrush";
    public const string Hover = "YaatHoverBrush";
    public const string Selection = "YaatSelectionBrush";
    public const string SelectionHover = "YaatSelectionHoverBrush";
    public const string AlternateRow = "YaatAlternateRowBrush";
    public const string Danger = "YaatDangerBrush";
    public const string Warning = "YaatWarningBrush";
    public const string Success = "YaatSuccessBrush";
    public const string ChipFill = "YaatChipFillBrush";
    public const string ToggleOnFill = "YaatToggleOnFillBrush";
    public const string NowFill = "YaatNowFillBrush";
    public const string NowEdge = "YaatNowEdgeBrush";
    public const string Link = "YaatLinkBrush";
    public const string LinkHover = "YaatLinkHoverBrush";

    // Quick-command glyph families (QuickCommandGlyphFamily), each readable on Surface in both variants.
    public const string GlyphTower = "YaatGlyphTowerBrush";
    public const string GlyphGround = "YaatGlyphGroundBrush";
    public const string GlyphFlight = "YaatGlyphFlightBrush";
    public const string GlyphPattern = "YaatGlyphPatternBrush";
    public const string GlyphScopeAndSim = "YaatGlyphScopeAndSimBrush";

    // Flyout panel parts whose Dark shade is their own (the radar popups keep it).
    public const string AltitudeValue = "YaatAltitudeValueBrush";
    public const string AltitudeGreyed = "YaatAltitudeGreyedBrush";
    public const string Mva = "YaatMvaBrush";
    public const string LitText = "YaatLitTextBrush";
    public const string ChipLine = "YaatChipLineBrush";
    public const string VerbCode = "YaatVerbCodeBrush";
    public const string PlainGlyph = "YaatPlainGlyphBrush";

    // The restart banner's solid fills, edge, icon and text, the same on both themes.
    public const string RestartBannerWarningFill = "YaatRestartBannerWarningFillBrush";
    public const string RestartBannerRestoredFill = "YaatRestartBannerRestoredFillBrush";
    public const string RestartBannerEdge = "YaatRestartBannerEdgeBrush";
    public const string RestartBannerIcon = "YaatRestartBannerIconBrush";
    public const string RestartBannerText = "YaatRestartBannerTextBrush";

    // The terminal filter chips' fill while on, dark or light enough for the channel colors to read on it.
    public const string TerminalChipOnFill = "YaatTerminalChipOnFillBrush";

    /// <summary>Style class on a radar or ground menu that stays dark whatever the app theme. Not a resource key.</summary>
    public const string RadarMenuClass = "radar-menu";

    // Legacy app keys kept by name; the Aircraft List grid styles resolve them.
    public const string DataGridAlternateRow = "DataGridAlternateRowBrush";
    public const string DataGridSelectedRow = "DataGridSelectedRowBrush";
    public const string DataGridSelectedRowHover = "DataGridSelectedRowHoverBrush";
}
