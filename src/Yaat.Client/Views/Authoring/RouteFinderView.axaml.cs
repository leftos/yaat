using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Yaat.Client.Theming;
using Yaat.Client.ViewModels.Authoring;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// Find Route's flyout content over a <see cref="RouteFinderViewModel"/>: the query with its editable boxes and Search,
/// the Sources bar, a line per failed source, the routes with their source badges, counts and notes, Show all, the cruise
/// altitude Apply would file, the real callsign and type, Apply and Cancel. Escape anywhere in the flyout asks it to close.
/// </summary>
public partial class RouteFinderView : UserControl
{
    // The top level the view shows in while attached: the flyout's popup, whose keys Escape is watched on.
    private TopLevel? _top;

    /// <summary>Initializes a new instance of the <see cref="RouteFinderView"/> class.</summary>
    public RouteFinderView()
    {
        InitializeComponent();
    }

    /// <summary>Raised when Escape is pressed in the flyout.</summary>
    public event EventHandler? CloseRequested;

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// A source's pill colours, as palette keys for <c>ThemeBrush</c> (csko blue, navdata grey, preferred green, history purple,
/// any other grey), and red for a failed source's pill; the value is a source name or a <see cref="RouteSourcePill"/>.
/// </summary>
public sealed class RouteSourceKeys : IValueConverter
{
    /// <summary>The pill's background.</summary>
    public static readonly RouteSourceKeys Background = new(0);

    /// <summary>The pill's border.</summary>
    public static readonly RouteSourceKeys Border = new(1);

    /// <summary>The pill's text.</summary>
    public static readonly RouteSourceKeys Foreground = new(2);

    // Background, border and text, per look.
    private static readonly string[] Blue = [ThemeKeys.ToggleOnFill, ThemeKeys.Accent, ThemeKeys.Accent];
    private static readonly string[] Grey = [ThemeKeys.SurfaceRaised, ThemeKeys.Border, ThemeKeys.TextSubtle];
    private static readonly string[] Green = [ThemeKeys.SurfaceRaised, ThemeKeys.Success, ThemeKeys.Success];
    private static readonly string[] Purple = [ThemeKeys.SurfaceRaised, ThemeKeys.GlyphPattern, ThemeKeys.GlyphPattern];
    private static readonly string[] Red = [ThemeKeys.SurfaceRaised, ThemeKeys.Danger, ThemeKeys.Danger];

    private readonly int _part;

    private RouteSourceKeys(int part) => _part = part;

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is RouteSourcePill { Failed: true })
        {
            return Red[_part];
        }

        string? source = (value as RouteSourcePill)?.Source ?? (value as string);
        string[] look = source switch
        {
            "csko" => Blue,
            "preferred" => Green,
            "history" => Purple,
            _ => Grey,
        };
        return look[_part];
    }

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
