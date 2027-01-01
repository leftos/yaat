using Avalonia;
using Yaat.Client.ViewModels;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Views.Ground;

// The planned tug moves the canvas draws: a push route being drawn, and the tow of a pointed Push back past row.
public sealed partial class GroundCanvas
{
    public static readonly StyledProperty<TugPlan?> PushRoutePreviewProperty = AvaloniaProperty.Register<GroundCanvas, TugPlan?>(
        nameof(PushRoutePreview)
    );

    public static readonly StyledProperty<TowPreview?> TowPreviewProperty = AvaloniaProperty.Register<GroundCanvas, TowPreview?>(nameof(TowPreview));

    /// <summary>The planned tug move being drawn, each move with the path it flies, or null when none is.</summary>
    public TugPlan? PushRoutePreview
    {
        get => GetValue(PushRoutePreviewProperty);
        set => SetValue(PushRoutePreviewProperty, value);
    }

    /// <summary>The tow of the menu row pointed at, drawn with the aircraft where it ends, or null when none is.</summary>
    public TowPreview? TowPreview
    {
        get => GetValue(TowPreviewProperty);
        set => SetValue(TowPreviewProperty, value);
    }
}
