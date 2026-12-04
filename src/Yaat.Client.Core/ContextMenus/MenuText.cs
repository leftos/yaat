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
        if (Observe(target, BodyKey, o => Math.Max(FloorPoints, ((o is double d) ? d : 12.0) * scale)) is { } source)
        {
            target.Bind(TextElement.FontSizeProperty, source);
        }
        return target;
    }

    /// <summary>Sets <paramref name="target"/>'s letter spacing to <paramref name="em"/> times the small size, so tracking follows the text.</summary>
    public static T UseSmallTracking<T>(this T target, double em)
        where T : TextBlock
    {
        if (Observe(target, SmallKey, o => ((o is double d) ? d : DefaultSmall) * em) is { } source)
        {
            target.Bind(TextBlock.LetterSpacingProperty, source);
        }
        return target;
    }

    /// <summary>
    /// Binds <paramref name="target"/>'s font size to the resource <paramref name="key"/> (one of the key constants). The binding
    /// reads the value as <paramref name="target"/> resolves it once attached and as the application does before, so it resolves
    /// before the control is attached to a tree.
    /// </summary>
    public static T Use<T>(T target, string key)
        where T : AvaloniaObject
    {
        if (Observe(target, key, o => o ?? AvaloniaProperty.UnsetValue) is { } source)
        {
            target.Bind(TextElement.FontSizeProperty, source);
        }
        return target;
    }

    /// <summary>
    /// The resource <paramref name="key"/> through <paramref name="convert"/>, observed on <paramref name="target"/> itself when it is a
    /// resource host, so the binding lives and dies with the control; the application's value stands in until it is attached.
    /// Observing the application instead would leave every menu element subscribed to its events for the rest of the session.
    /// </summary>
    private static IObservable<object?>? Observe(AvaloniaObject target, string key, Func<object?, object?> convert)
    {
        IResourceHost? host = target as IResourceHost ?? Application.Current;
        return host?.GetResourceObservable(key, o => convert(((o is null) || (o == AvaloniaProperty.UnsetValue)) ? AppValue(key) : o));
    }

    private static object? AppValue(string key) =>
        ((Application.Current is { } app) && app.TryGetResource(key, app.ActualThemeVariant, out object? value)) ? value : null;
}
