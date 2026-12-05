using Avalonia;
using Avalonia.Controls;

namespace Yaat.Client.Theming;

/// <summary>
/// Binds a property to a theme resource so it follows the theme variant live, the code-behind equivalent of
/// <c>{DynamicResource}</c>. Resolves through the target's own resource lookup when it is a resource host (so a
/// <c>ThemeVariantScope</c> pin applies) and through <see cref="Application.Current"/> otherwise.
/// </summary>
public static class ThemeBind
{
    /// <summary>
    /// Binds <paramref name="property"/> of <paramref name="target"/> to the resource <paramref name="key"/> (a brush or a size).
    /// Throws when <paramref name="key"/> resolves neither for the target nor for the application.
    /// </summary>
    public static void Bind(AvaloniaObject target, AvaloniaProperty property, string key)
    {
        ThemeResources.RequireReachable(target, key);
        IResourceHost host = (target as IResourceHost) ?? Application.Current ?? throw ThemeResources.Missing(key);
        target.Bind(property, host.GetResourceObservable(key));
    }
}
