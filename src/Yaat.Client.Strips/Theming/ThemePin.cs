using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace Yaat.Client.Theming;

/// <summary>
/// Pins one element's theme variant, so a single-theme surface keeps its look whatever the app theme. Avalonia shares one
/// <c>RequestedThemeVariant</c> property across every styled element and exposes it publicly only through
/// <see cref="ThemeVariantScope"/>'s owner field, which is what the pin sets (as <c>VTdlsView.ApplyTheme</c> does).
/// </summary>
public static class ThemePin
{
    public static void Dark(StyledElement element) => element.SetValue(ThemeVariantScope.RequestedThemeVariantProperty, ThemeVariant.Dark);

    /// <summary>
    /// Pins a radar or ground menu (a <c>ContextMenu</c>, a <c>MenuFlyout</c> presenter or a popup's content) dark and gives it
    /// the <see cref="ThemeKeys.RadarMenuClass"/> style class. A menu opens in a popup with its own visual root, so the pin goes
    /// on the menu object itself, not on the control that opens it. It also merges the radar shades (<see cref="RadarPalette"/>),
    /// so the shared flyout parts inside draw as they did before the context menus took the app palette.
    /// </summary>
    public static void RadarMenu(StyledElement element)
    {
        Dark(element);
        RadarPalette.ApplyTo(element);
        if (!element.Classes.Contains(ThemeKeys.RadarMenuClass))
        {
            element.Classes.Add(ThemeKeys.RadarMenuClass);
        }
    }

    /// <summary>
    /// Makes an element under a pinned ancestor follow the app theme again: it takes <see cref="Application.ActualThemeVariant"/>
    /// when attached and at each change while attached. The app event is subscribed on attach and unsubscribed on detach, so the
    /// application never holds an element that has left the tree.
    /// </summary>
    public static void FollowApp(StyledElement element)
    {
        void Apply()
        {
            if (Application.Current is { } app)
            {
                element.SetValue(ThemeVariantScope.RequestedThemeVariantProperty, app.ActualThemeVariant);
            }
        }

        void OnChanged(object? sender, EventArgs e) => Apply();

        bool subscribed = false;
        void Attach()
        {
            Apply();
            if ((!subscribed) && (Application.Current is { } app))
            {
                app.ActualThemeVariantChanged += OnChanged;
                subscribed = true;
            }
        }

        void Detach()
        {
            if (subscribed && (Application.Current is { } app))
            {
                app.ActualThemeVariantChanged -= OnChanged;
            }
            subscribed = false;
        }

        element.AttachedToLogicalTree += (_, _) => Attach();
        element.DetachedFromLogicalTree += (_, _) => Detach();
        if (((Avalonia.LogicalTree.ILogical)element).IsAttachedToLogicalTree)
        {
            Attach();
        }
    }
}
