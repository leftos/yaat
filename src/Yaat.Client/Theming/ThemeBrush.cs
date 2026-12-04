using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace Yaat.Client.Theming;

/// <summary>
/// Attached properties that paint a brush property from a palette key, so a view-model or converter hands the view a key
/// (a string such as <c>YaatDangerBrush</c>) and the paint follows the theme live. A null key clears the paint, so the
/// inherited value shows. <see cref="Resolve"/> is the one-shot lookup for code that has no control to bind.
/// </summary>
public static class ThemeBrush
{
    public static readonly AttachedProperty<string?> ForegroundKeyProperty;
    public static readonly AttachedProperty<string?> BackgroundKeyProperty;
    public static readonly AttachedProperty<string?> BorderBrushKeyProperty;
    public static readonly AttachedProperty<string?> StrokeKeyProperty;
    public static readonly AttachedProperty<string?> FillKeyProperty;

    static ThemeBrush()
    {
        ForegroundKeyProperty = AvaloniaProperty.RegisterAttached<AvaloniaObject, string?>("ForegroundKey", typeof(ThemeBrush));
        Follow(ForegroundKeyProperty, _ => TextBlock.ForegroundProperty);
        BackgroundKeyProperty = AvaloniaProperty.RegisterAttached<AvaloniaObject, string?>("BackgroundKey", typeof(ThemeBrush));
        Follow(BackgroundKeyProperty, BackgroundOf);
        BorderBrushKeyProperty = AvaloniaProperty.RegisterAttached<AvaloniaObject, string?>("BorderBrushKey", typeof(ThemeBrush));
        Follow(BorderBrushKeyProperty, _ => Border.BorderBrushProperty);
        StrokeKeyProperty = AvaloniaProperty.RegisterAttached<AvaloniaObject, string?>("StrokeKey", typeof(ThemeBrush));
        Follow(StrokeKeyProperty, _ => Shape.StrokeProperty);
        FillKeyProperty = AvaloniaProperty.RegisterAttached<AvaloniaObject, string?>("FillKey", typeof(ThemeBrush));
        Follow(FillKeyProperty, _ => Shape.FillProperty);
    }

    public static string? GetForegroundKey(AvaloniaObject o) => o.GetValue(ForegroundKeyProperty);

    public static void SetForegroundKey(AvaloniaObject o, string? v) => o.SetValue(ForegroundKeyProperty, v);

    public static string? GetBackgroundKey(AvaloniaObject o) => o.GetValue(BackgroundKeyProperty);

    public static void SetBackgroundKey(AvaloniaObject o, string? v) => o.SetValue(BackgroundKeyProperty, v);

    public static string? GetBorderBrushKey(AvaloniaObject o) => o.GetValue(BorderBrushKeyProperty);

    public static void SetBorderBrushKey(AvaloniaObject o, string? v) => o.SetValue(BorderBrushKeyProperty, v);

    public static string? GetStrokeKey(AvaloniaObject o) => o.GetValue(StrokeKeyProperty);

    public static void SetStrokeKey(AvaloniaObject o, string? v) => o.SetValue(StrokeKeyProperty, v);

    public static string? GetFillKey(AvaloniaObject o) => o.GetValue(FillKeyProperty);

    public static void SetFillKey(AvaloniaObject o, string? v) => o.SetValue(FillKeyProperty, v);

    /// <summary>The palette brush for <paramref name="key"/> under the app's current theme, or transparent when it is missing. A snapshot: use it only where nothing can bind.</summary>
    public static IBrush Resolve(string key)
    {
        Application? app = Application.Current;
        if ((app is not null) && app.TryGetResource(key, app.ActualThemeVariant, out object? value) && (value is IBrush brush))
        {
            return brush;
        }
        return Brushes.Transparent;
    }

    private static AvaloniaProperty? BackgroundOf(AvaloniaObject o) =>
        o switch
        {
            Border => Border.BackgroundProperty,
            Panel => Panel.BackgroundProperty,
            TemplatedControl => TemplatedControl.BackgroundProperty,
            _ => null,
        };

    private static void Follow(AttachedProperty<string?> property, Func<AvaloniaObject, AvaloniaProperty?> target) =>
        property.Changed.AddClassHandler<AvaloniaObject>(
            (o, e) =>
            {
                AvaloniaProperty? prop = target(o);
                if (prop is null)
                {
                    return;
                }
                if (e.NewValue is string key)
                {
                    ThemeBind.Brush(o, prop, key);
                }
                else
                {
                    o.ClearValue(prop);
                }
            }
        );
}
