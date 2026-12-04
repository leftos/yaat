using Xunit;
using Yaat.Client.Models;

namespace Yaat.Client.Tests;

/// <summary>
/// The terminal swaps to light-readable colors in a light app theme, but only for the colors the operator left at
/// their dark defaults: a color customized in Settings is kept as-is in both themes.
/// </summary>
public class TerminalColorSchemeThemeTests
{
    [Fact]
    public void Dark_ReturnsSameScheme()
    {
        TerminalColorScheme custom = TerminalColorScheme.Default with { Chat = "#FF00FF" };

        Assert.Same(TerminalColorScheme.Default, TerminalColorScheme.Default.ForTheme(isDark: true));
        Assert.Same(custom, custom.ForTheme(isDark: true));
    }

    [Fact]
    public void Light_SwapsUncustomizedDefaults() =>
        Assert.Equal(TerminalColorScheme.LightDefault, TerminalColorScheme.Default.ForTheme(isDark: false));

    [Fact]
    public void LightDefault_HasTheSpecifiedColors()
    {
        TerminalColorScheme light = TerminalColorScheme.LightDefault;

        Assert.Equal("#1B1C1E", light.Command);
        Assert.Equal("#3A3D42", light.Response);
        Assert.Equal("#6B7078", light.System);
        Assert.Equal("#1E7B34", light.Say);
        Assert.Equal("#1E7B34", light.PilotSpeech);
        Assert.Equal("#B35C00", light.Warning);
        Assert.Equal("#C62828", light.Error);
        Assert.Equal("#00838F", light.Chat);
        Assert.Equal("#8A6100", light.Tdls);
        Assert.Equal("#8E3B8A", light.Strip);
    }

    [Fact]
    public void Light_KeepsCustomizedColors()
    {
        TerminalColorScheme themed = (TerminalColorScheme.Default with { Chat = "#FF00FF" }).ForTheme(isDark: false);

        Assert.Equal("#FF00FF", themed.Chat);
        Assert.Equal("#1B1C1E", themed.Command);
        Assert.Equal("#C62828", themed.Error);
    }

    [Fact]
    public void Light_DefaultMatching_IsCaseInsensitive()
    {
        TerminalColorScheme themed = (TerminalColorScheme.Default with { Command = "#ffffff" }).ForTheme(isDark: false);

        Assert.Equal("#1B1C1E", themed.Command);
    }
}
