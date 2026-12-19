using Avalonia.Input;

namespace Yaat.Client.Input;

/// <summary>
/// The per-gesture latch a pointer drag reads to tell a real mouse whose release was lost from the
/// touch-display Mac's emulated mouse: a finger arrives as a mouse press that carries the left
/// button flag, while every move it delivers carries none. Once a move of the gesture has reported
/// the held left button, a later move without it means the release went somewhere we never saw, so
/// the drag ends; a gesture whose moves never reported it keeps going.
/// </summary>
public struct HeldButtonLatch
{
    private bool _seen;

    /// <summary>Clears the latch for a new gesture: call where the drag or press starts and where it ends.</summary>
    public void Reset() => _seen = false;

    /// <summary>
    /// Records whether <paramref name="props"/> reports the held left button and returns true when
    /// this move means the button was released elsewhere: the gesture's earlier moves reported it
    /// and this one does not.
    /// </summary>
    /// <param name="props">The moved pointer's properties.</param>
    /// <returns>True when the drag should end because the left button was released unseen.</returns>
    public bool ReleasedElsewhere(PointerPointProperties props)
    {
        _seen |= props.IsLeftButtonPressed;
        return (!props.IsLeftButtonPressed) && _seen;
    }
}
