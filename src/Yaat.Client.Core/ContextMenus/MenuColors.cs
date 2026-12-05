using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Yaat.Client.Theming;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The context-menu colors as live bindings to the palette (<see cref="ThemeKeys"/>), extension methods so they chain onto an
/// object initializer. Each binding resolves through the target's own resource lookup, as <see cref="ThemeBind"/> does, so a
/// menu follows the variant it is shown in and recolors when the app theme changes while it is open; until the target is
/// attached it shows the application's brush, so a view read before it is shown already has its color. A null key paints the
/// property transparent.
/// </summary>
internal static class MenuColors
{
    private static readonly ConditionalWeakTable<StyledElement, Dictionary<string, IDisposable>> ResourceBindings = [];
    private static readonly ConditionalWeakTable<AvaloniaObject, Dictionary<AvaloniaProperty, IDisposable>> PropertyBindings = [];

    /// <summary>
    /// Binds <paramref name="property"/> of <paramref name="target"/> to the palette brush <paramref name="key"/>, or sets it
    /// transparent when <paramref name="key"/> is null. Replaces whatever the property held, an earlier paint's binding included,
    /// so it can be called again as the target's state changes.
    /// </summary>
    public static T Paint<T>(this T target, AvaloniaProperty property, string? key)
        where T : AvaloniaObject
    {
        if (key is not null)
        {
            ThemeResources.RequireReachable(target, key);
        }

        target.Unpaint(property);
        if (key is null)
        {
            target.SetValue(property, Brushes.Transparent);
        }
        else
        {
            Bind(target, property, Observe(target, key, b => b));
        }
        return target;
    }

    /// <summary>
    /// Binds <paramref name="property"/> of <paramref name="target"/> to the palette brush <paramref name="key"/> at
    /// <paramref name="opacity"/>.
    /// </summary>
    public static T PaintFaded<T>(this T target, AvaloniaProperty property, string key, double opacity)
        where T : AvaloniaObject
    {
        ThemeResources.RequireReachable(target, key);
        target.Unpaint(property);
        Bind(target, property, Observe(target, key, b => new ImmutableSolidColorBrush(b.Color, opacity)));
        return target;
    }

    /// <summary>Drops the binding a <see cref="Paint"/> made on <paramref name="property"/> and clears its local value.</summary>
    public static void Unpaint(this AvaloniaObject target, AvaloniaProperty property)
    {
        if (
            PropertyBindings.TryGetValue(target, out Dictionary<AvaloniaProperty, IDisposable>? bindings)
            && bindings.Remove(property, out IDisposable? previous)
        )
        {
            previous.Dispose();
        }
        target.ClearValue(property);
    }

    private static void Bind(AvaloniaObject target, AvaloniaProperty property, IObservable<object?>? source)
    {
        if (source is not null)
        {
            PropertyBindings.GetOrCreateValue(target)[property] = target.Bind(property, source);
        }
    }

    /// <summary>
    /// The palette brush <paramref name="key"/> through <paramref name="convert"/>, as <paramref name="target"/> resolves it once
    /// attached and as the application does before.
    /// </summary>
    private static IObservable<object?>? Observe(AvaloniaObject target, string key, Func<ISolidColorBrush, object?> convert)
    {
        IResourceHost? host = target as IResourceHost ?? Application.Current;
        return host?.GetResourceObservable(
            key,
            o => ((o as ISolidColorBrush ?? AppBrush(key)) is { } brush) ? convert(brush) : AvaloniaProperty.UnsetValue
        );
    }

    private static ISolidColorBrush? AppBrush(string key) => ThemeResources.Find(key) as ISolidColorBrush;

    /// <summary><paramref name="color"/> at <paramref name="opacity"/> (0 to 1) of its own alpha.</summary>
    public static Color Faded(Color color, double opacity) => new((byte)Math.Round(color.A * opacity), color.R, color.G, color.B);

    /// <summary>
    /// A style setter's value following the palette brush <paramref name="key"/>. A style is shared by many targets, so it
    /// resolves through the application's resources; the menus it styles follow the app variant (<c>ThemePin.FollowApp</c>).
    /// Throws when the application has no brush <paramref name="key"/>.
    /// <para><b>Warning:</b> the value follows the app variant, not a local pin: under a <c>ThemeVariantScope</c> or
    /// <c>ThemePin</c> that differs from the app, or a host that overrides the key in its own resources (the radar popups), it
    /// still shows the app's brush. Use <see cref="Paint{T}"/> or <see cref="SetThemedResource"/> for anything that can sit
    /// under such a host.</para>
    /// </summary>
    public static object SetterValue(string key) => AppBinding(key, b => b);

    /// <summary>
    /// A style setter's value made by <paramref name="convert"/> from the color of the palette brush <paramref name="key"/> (a
    /// shadow or a faded brush), with the same application lookup and warning as <see cref="SetterValue(string)"/>.
    /// </summary>
    public static object SetterValue(string key, Func<Color, object> convert) => AppBinding(key, b => convert(b.Color));

    private static Avalonia.Data.BindingBase AppBinding(string key, Func<ISolidColorBrush, object> convert)
    {
        if ((Application.Current is not { } app) || (AppBrush(key) is null))
        {
            throw ThemeResources.Missing(key);
        }
        return app.GetResourceObservable(key, o => (o is ISolidColorBrush b) ? convert(b) : null).ToBinding();
    }

    /// <summary>
    /// Sets the template resource <paramref name="resourceKey"/> (a Fluent key such as <c>ButtonBackgroundPointerOver</c>) of
    /// <paramref name="host"/> to a brush that follows the palette brush <paramref name="paletteKey"/> as <paramref name="host"/>
    /// resolves it, or to transparent when <paramref name="paletteKey"/> is null. Calling it again for the same resource drops the
    /// earlier brush's binding.
    /// </summary>
    public static void SetThemedResource(this StyledElement host, string resourceKey, string? paletteKey)
    {
        if (paletteKey is not null)
        {
            ThemeResources.RequireReachable(host, paletteKey);
        }

        DropBinding(host, resourceKey);
        if (paletteKey is null)
        {
            host.Resources[resourceKey] = Brushes.Transparent;
            return;
        }

        var brush = new SolidColorBrush();
        if (Observe(host, paletteKey, b => b.Color) is { } source)
        {
            ResourceBindings.GetOrCreateValue(host)[resourceKey] = brush.Bind(SolidColorBrush.ColorProperty, source);
        }
        host.Resources[resourceKey] = brush;
    }

    /// <summary>
    /// Removes the template resource <paramref name="resourceKey"/> that <see cref="SetThemedResource"/> set on
    /// <paramref name="host"/>, with its binding.
    /// </summary>
    public static void RemoveThemedResource(this StyledElement host, string resourceKey)
    {
        DropBinding(host, resourceKey);
        host.Resources.Remove(resourceKey);
    }

    private static void DropBinding(StyledElement host, string resourceKey)
    {
        if (
            ResourceBindings.TryGetValue(host, out Dictionary<string, IDisposable>? bindings)
            && bindings.Remove(resourceKey, out IDisposable? previous)
        )
        {
            previous.Dispose();
        }
    }
}
