using Avalonia;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// Which north the Scope has at the top: true north under the ERAM profile, as CRC's ERAM display is never rotated, and
/// magnetic north under STARS and Mixed. Headings and bearings the Scope reads or sends are magnetic under every profile, so
/// each is worked out from positions, never from a screen angle.
/// </summary>
public sealed partial class ScopeCanvas
{
    /// <summary>The kind of the profile the scope shows (<c>ScopeViewModel.ProfileKind</c>).</summary>
    public static readonly StyledProperty<ScopeProfileKind> ProfileKindProperty = AvaloniaProperty.Register<ScopeCanvas, ScopeProfileKind>(
        nameof(ProfileKind),
        defaultValue: ScopeProfileKind.Stars
    );

    // A field rather than a static constructor, which would run every static initializer of the canvas at its first static call,
    // the cursors among them, and they need an Avalonia platform. It follows the property it subscribes to in this file.
    private static readonly IDisposable ProfileKindSubscription = ProfileKindProperty.Changed.AddClassHandler<ScopeCanvas>(
        (canvas, _) => canvas.TurnToProfile()
    );

    public ScopeProfileKind ProfileKind
    {
        get => GetValue(ProfileKindProperty);
        set => SetValue(ProfileKindProperty, value);
    }

    private double RotationAt(double lat, double lon) => (ProfileKind == ScopeProfileKind.Eram) ? 0 : MagneticDeclination.GetDeclination(lat, lon);

    // Turns the view in place: applying the bound centre and range again would move a view zoomed between two ranges.
    private void TurnToProfile()
    {
        Viewport.RotationDeg = RotationAt(Viewport.CenterLat, Viewport.CenterLon);
        _lastFrame = null;
        MarkDirty();
    }
}
