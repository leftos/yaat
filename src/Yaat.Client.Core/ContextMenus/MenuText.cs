using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The context-menu type ramp as live bindings (extension methods, so they chain onto an object initializer) to the Interface font size resources (<c>App.ApplyInterfaceFontSize</c>), so a builder
/// never hard-codes a point size: body is the Interface size, small one point under it (floored at 8), header two over.
/// </summary>
internal static class MenuText
{
    /// <summary>Nothing in a menu draws below this many points, whatever the scale.</summary>
    public const double FloorPoints = 8;

    /// <summary>The small size at the default Interface size of 12, for a resource not yet set.</summary>
    private const double DefaultSmall = 11;

    public const string BodyKey = "UiFontSize";
    public const string SmallKey = "UiFontSizeSmall";
    public const string HeaderKey = "UiFontSizeMenuHeader";

    /// <summary>Binds <paramref name="target"/>'s font size to the body size.</summary>
    public static T UseBody<T>(this T target)
        where T : AvaloniaObject => Use(target, BodyKey);

    /// <summary>Binds <paramref name="target"/>'s font size to the small size.</summary>
    public static T UseSmall<T>(this T target)
        where T : AvaloniaObject => Use(target, SmallKey);

    /// <summary>Binds <paramref name="target"/>'s font size to the header size.</summary>
    public static T UseHeader<T>(this T target)
        where T : AvaloniaObject => Use(target, HeaderKey);

    /// <summary>Binds <paramref name="target"/>'s font size to <paramref name="scale"/> times the body size, for icon glyphs.</summary>
    public static T UseBodyScaled<T>(this T target, double scale)
        where T : AvaloniaObject
    {
        Application? host = Application.Current;
        if (host is null)
        {
            return target;
        }
        target.Bind(
            TextElement.FontSizeProperty,
            host.GetResourceObservable(BodyKey, o => Math.Max(FloorPoints, ((o is double d) ? d : 12.0) * scale))
        );
        return target;
    }

    /// <summary>Sets <paramref name="target"/>'s letter spacing to <paramref name="em"/> times the small size, so tracking follows the text.</summary>
    public static T UseSmallTracking<T>(this T target, double em)
        where T : TextBlock
    {
        Application? host = Application.Current;
        if (host is not null)
        {
            target.Bind(TextBlock.LetterSpacingProperty, host.GetResourceObservable(SmallKey, o => ((o is double d) ? d : DefaultSmall) * em));
        }
        return target;
    }

    /// <summary>
    /// Binds <paramref name="target"/>'s font size to the resource <paramref name="key"/> (one of the key constants). The binding
    /// reads the application's resources, not the control's own scope, so it resolves before the control is attached to a tree.
    /// </summary>
    public static T Use<T>(T target, string key)
        where T : AvaloniaObject
    {
        Application? host = Application.Current;
        if (host is not null)
        {
            target.Bind(TextElement.FontSizeProperty, host.GetResourceObservable(key));
        }
        return target;
    }
}
