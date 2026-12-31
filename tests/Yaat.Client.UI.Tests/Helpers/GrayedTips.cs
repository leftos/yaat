using Avalonia.Controls;
using Xunit;

namespace Yaat.Client.UI.Tests.Helpers;

/// <summary>What a test asks of a grayed control: its tooltip shows while it is grayed and says something.</summary>
internal static class GrayedTips
{
    /// <summary>Asserts that the control is grayed and shows a tooltip while it is.</summary>
    /// <param name="control">The control, laid out, since its tooltip may come from a style.</param>
    /// <returns>The tooltip's text.</returns>
    public static string AssertShown(Control control)
    {
        Assert.False(control.IsEffectivelyEnabled, $"{control.Name} is enabled.");
        Assert.True(ToolTip.GetShowOnDisabled(control), $"{control.Name} hides its tooltip while grayed.");
        string? tip = ToolTip.GetTip(control) as string;
        Assert.False(string.IsNullOrWhiteSpace(tip), $"{control.Name} has no tooltip while grayed.");
        return tip;
    }
}
