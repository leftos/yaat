using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Microsoft.Extensions.Logging;
using Yaat.Sim;

namespace Yaat.Client.Theming;

/// <summary>
/// The one lookup of an application resource (a palette brush, a font size) for code that cannot use
/// <c>{DynamicResource}</c>, and the one way a missing or mistyped key fails: <see cref="Missing"/> logs an error naming the
/// key and returns the exception the caller throws, and <see cref="WrongType"/> does the same for a key that resolves to
/// something other than the type its caller needs.
/// </summary>
internal static class ThemeResources
{
    private static readonly ILogger Log = SimLog.CreateLogger("ThemeResources");

    /// <summary>The application's value for <paramref name="key"/> under its current theme variant, or null when it has none.</summary>
    public static object? Find(string key) => (Application.Current is { } app) ? Find(app, key, app.ActualThemeVariant) : null;

    /// <summary>The application's value for <paramref name="key"/> under <paramref name="variant"/>, or null when it has none.</summary>
    public static object? Find(string key, ThemeVariant variant) => (Application.Current is { } app) ? Find(app, key, variant) : null;

    /// <summary>The application's value for <paramref name="key"/> under its current theme variant; throws when it has none.</summary>
    public static object Require(string key) => Find(key) ?? throw Missing(key);

    /// <summary>
    /// Throws unless <paramref name="key"/> resolves for <paramref name="target"/>: through its own resources and its ancestors'
    /// when it is a resource host, else through the application.
    /// </summary>
    public static void RequireReachable(AvaloniaObject target, string key)
    {
        if ((target is IResourceHost host) && host.TryFindResource(key, out _))
        {
            return;
        }

        _ = Require(key);
    }

    /// <summary>Logs that <paramref name="key"/> does not resolve and returns the exception to throw.</summary>
    public static InvalidOperationException Missing(string key)
    {
        Log.TheThemeResourceDoesNotResolve(key);
        return new InvalidOperationException($"The theme resource '{key}' does not resolve.");
    }

    /// <summary>
    /// Logs that <paramref name="key"/> resolves to something other than a <paramref name="expected"/> and returns the
    /// exception to throw.
    /// </summary>
    public static InvalidOperationException WrongType(string key, string expected)
    {
        Log.TheThemeResourceIsNotA(key, expected);
        return new InvalidOperationException($"The theme resource '{key}' is not a {expected}.");
    }

    private static object? Find(Application app, string key, ThemeVariant variant) =>
        app.TryGetResource(key, variant, out object? value) ? value : null;
}

internal static partial class ThemeResourcesLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "The theme resource {Key} does not resolve")]
    internal static partial void TheThemeResourceDoesNotResolve(this ILogger logger, string key);

    [LoggerMessage(Level = LogLevel.Error, Message = "The theme resource {Key} is not a {Expected}")]
    internal static partial void TheThemeResourceIsNotA(this ILogger logger, string key, string expected);
}
