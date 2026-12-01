using Avalonia;
using Avalonia.Input;
using Yaat.Client.ViewModels.Authoring;

namespace Yaat.Client.Views.Authoring;

/// <summary>The Airport Editor canvas's Fillet mode: the fillet layer it draws and the corner a left click picks.</summary>
public sealed partial class AirportEditorCanvas
{
    private AirportEditorFilletOverlay? _filletOverlay;

    /// <summary>
    /// Raised on the UI thread by a left click in Fillet mode: the corner whose mark is nearest the click, or null for a click
    /// away from every corner, for the window to select it or clear the selection.
    /// </summary>
    public event Action<AirportEditorCornerKey?>? CornerPicked;

    /// <summary>Gets or sets the fillet layer drawn over the map, or null outside Fillet mode; set on the UI thread.</summary>
    internal AirportEditorFilletOverlay? FilletOverlay
    {
        get => _filletOverlay;
        set
        {
            if (!ReferenceEquals(_filletOverlay, value))
            {
                _filletOverlay = value;
                MarkDirty();
            }
        }
    }

    // A Fillet-mode left press picks the corner whose mark is nearest, or nothing.
    private void PickCornerAt(PointerPressedEventArgs e, Point at) =>
        CornerPicked?.Invoke(AirportEditorCornerPick.Nearest(_filletOverlay, Viewport, at, TapSize(e.Pointer.Type)));
}
