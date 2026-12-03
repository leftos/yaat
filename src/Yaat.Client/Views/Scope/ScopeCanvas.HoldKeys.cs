using Avalonia.Input;
using Yaat.Client.Views.Scope.Entries;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The canvas's hold keys: a Radar key whose readout shows only while it is held (the STARS beacon code readout, the ERAM type
/// readout). Each readout is held by its own key and let go by that key's release alone; both reach each frame through the
/// display options. The Scope view lets go of both when the canvas loses the keyboard, the window deactivates, the canvas
/// leaves the tree, the view model changes or the profile changes.
/// </summary>
public sealed partial class ScopeCanvas
{
    // The key holding each readout, or null while it is let go.
    private Key? _beaconReadoutKey;
    private Key? _typeReadoutKey;

    private bool IsBeaconReadoutHeld => _beaconReadoutKey is not null;

    private bool IsTypeReadoutHeld => _typeReadoutKey is not null;

    /// <summary>Whether <paramref name="readout"/> is held now. Test seam.</summary>
    internal bool IsReadoutHeld(ScopeHoldKind readout) => KeyHolding(readout) is not null;

    /// <summary>Shows <paramref name="readout"/> until <paramref name="key"/> is let go; a repeated press changes nothing.</summary>
    internal void HoldReadout(Key key, ScopeHoldKind readout)
    {
        if (KeyHolding(readout) != key)
        {
            SetReadoutKey(readout, key);
        }
    }

    /// <summary>Lets go of each readout <paramref name="key"/> holds, whatever modifiers are down now.</summary>
    internal void ReleaseReadoutKey(Key key)
    {
        if (_beaconReadoutKey == key)
        {
            SetReadoutKey(ScopeHoldKind.BeaconReadout, null);
        }

        if (_typeReadoutKey == key)
        {
            SetReadoutKey(ScopeHoldKind.TypeReadout, null);
        }
    }

    /// <summary>Lets go of every held readout.</summary>
    internal void ReleaseReadouts()
    {
        if ((_beaconReadoutKey is null) && (_typeReadoutKey is null))
        {
            return;
        }

        _beaconReadoutKey = null;
        _typeReadoutKey = null;
        RedrawReadout();
    }

    private Key? KeyHolding(ScopeHoldKind readout) => (readout == ScopeHoldKind.BeaconReadout) ? _beaconReadoutKey : _typeReadoutKey;

    private void SetReadoutKey(ScopeHoldKind readout, Key? key)
    {
        if (readout == ScopeHoldKind.BeaconReadout)
        {
            _beaconReadoutKey = key;
        }
        else
        {
            _typeReadoutKey = key;
        }

        RedrawReadout();
    }

    private void RedrawReadout()
    {
        _lastFrame = null;
        MarkDirty();
    }
}
