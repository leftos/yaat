using Avalonia;
using Avalonia.Controls;

namespace Yaat.Client.Theming;

/// <summary>
/// Binds a property to a palette resource so it follows the theme variant live, the code-behind equivalent of
/// <c>{DynamicResource}</c>. Resolves through the target's own resource lookup when it is a resource host (so a
/// <c>ThemeVariantScope</c> pin applies) and through <see cref="Application.Current"/> otherwise.
/// </summary>
public static class ThemeBind
{
    public static void Brush(AvaloniaObject target, AvaloniaProperty property, string key) => Bind(target, property, key);

    public static void Double(AvaloniaObject target, AvaloniaProperty property, string key) => Bind(target, property, key);

    private static void Bind(AvaloniaObject target, AvaloniaProperty property, string key)
    {
        IResourceHost? host = target as IResourceHost ?? Application.Current;
        if (host is null)
        {
            return;
        }
        target.Bind(property, host.GetResourceObservable(key));
    }
}
