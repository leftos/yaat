using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Yaat.Client.Views.VStrips;

/// <summary>
/// Schedules the long-press timer of a <see cref="StripPressGesture"/>. Production runs it on the UI
/// dispatcher (<see cref="DispatcherLongPressScheduler"/>); tests fire it by hand.
/// </summary>
internal interface ILongPressScheduler
{
    /// <summary>Calls <paramref name="fire"/> once after <paramref name="due"/>; disposing the result cancels it.</summary>
    IDisposable Schedule(TimeSpan due, Action fire);
}

/// <summary>The production long-press timer: a one-shot <see cref="DispatcherTimer"/>.</summary>
internal sealed class DispatcherLongPressScheduler : ILongPressScheduler
{
    public static readonly DispatcherLongPressScheduler Instance = new();

    public IDisposable Schedule(TimeSpan due, Action fire) => DispatcherTimer.RunOnce(fire, due, DispatcherPriority.Input);
}

/// <summary>
/// The pointer-type decisions of a vStrips press, kept free of Avalonia pointer events so they test
/// without a touch device: the drag threshold per pointer type, and the long-press that opens
/// the same menu a right-press opens. A touch, pen or mouse press arms a timer unless Shift or Alt is held or a
/// touch or mouse lands inside a <see cref="TextBox"/> (a tap there still focuses it, and a pan from it drags the strip; a pen
/// inks over a bay strip's box, so it arms there too, but not over a box that takes no ink); one contact arms, so a
/// second press while armed cancels without re-arming, and moves and
/// releases of any other pointer are ignored. Release, a move past the pointer type's drag threshold, or a drag
/// start cancels it; when it fires, the callback gets the press point. A mouse arms because a touch-display Mac's
/// finger arrives as a mouse with no right button; a real mouse held still that long gets the menu too.
/// </summary>
internal sealed class StripPressGesture(ILongPressScheduler scheduler, Action<Point> onLongPress)
{
    /// <summary>How long a press must be held, without moving, to open the menu.</summary>
    public static readonly TimeSpan LongPressDelay = TimeSpan.FromMilliseconds(500);

    // 2px: a drag engages almost immediately (Windows' system drag threshold
    // is 4px — user feedback drove this tighter twice), while a steady
    // click-to-edit still stays a click. Any lower and ordinary clicks with
    // slight hand movement start promoting to accidental micro-drags.
    public const double MouseDragThresholdSq = 2.0 * 2.0;

    // 10px: a fingertip wobbles a few pixels on contact, so a 2px touch
    // threshold turned every tap into a drag.
    public const double TouchDragThresholdSq = 10.0 * 10.0;

    private IDisposable? _timer;
    private int _generation;
    private int _pointerId;
    private Point _pressPoint;

    /// <summary>True while a long-press timer is pending.</summary>
    public bool IsArmed => _timer is not null;

    /// <summary>The squared distance a press must travel before it becomes a drag.</summary>
    public static double DragThresholdSq(PointerType type) => (type == PointerType.Mouse) ? MouseDragThresholdSq : TouchDragThresholdSq;

    /// <summary>True when <paramref name="source"/> is a <see cref="TextBox"/> or lies inside one.</summary>
    public static bool IsInsideTextBox(object? source) =>
        (source is TextBox) || ((source is Visual v) && (v.FindAncestorOfType<TextBox>() is not null));

    /// <summary>
    /// True when a press of this pointer type, source and modifiers may long-press. A finger or mouse in a text box does
    /// not arm (a tap there focuses it); a pen does where it inks (<paramref name="penInks"/>, a strip in the bays),
    /// since its stroke inks over the box rather than typing in it.
    /// </summary>
    public static bool CanArm(PointerType type, object? source, KeyModifiers modifiers, bool penInks) =>
        ((modifiers & (KeyModifiers.Shift | KeyModifiers.Alt)) == KeyModifiers.None)
        && (((type == PointerType.Pen) && penInks) || !IsInsideTextBox(source));

    /// <summary>
    /// Starts a press: arms the long-press for a touch or mouse press outside a text box, or a pen press anywhere it inks
    /// (<paramref name="penInks"/>; elsewhere outside a text box), with neither Shift nor Alt held. A press by another
    /// pointer while armed is a second contact: it cancels.
    /// </summary>
    public void Press(IPointer pointer, Point point, object? source, KeyModifiers modifiers, bool penInks)
    {
        bool secondContact = (_timer is not null) && (pointer.Id != _pointerId);
        Cancel();
        if (secondContact || !CanArm(pointer.Type, source, modifiers, penInks))
        {
            return;
        }
        _pointerId = pointer.Id;
        _pressPoint = point;
        int generation = ++_generation;
        _timer = scheduler.Schedule(LongPressDelay, () => Fire(generation));
    }

    /// <summary>Cancels the pending long-press once the pressing pointer has moved past its type's drag threshold.</summary>
    public void Move(IPointer pointer, Point point)
    {
        if ((_timer is null) || (pointer.Id != _pointerId))
        {
            return;
        }
        double dx = point.X - _pressPoint.X;
        double dy = point.Y - _pressPoint.Y;
        if (((dx * dx) + (dy * dy)) >= DragThresholdSq(pointer.Type))
        {
            Cancel();
        }
    }

    /// <summary>The pressing pointer lifted before the timer fired; other pointers' releases are ignored.</summary>
    public void Release(IPointer pointer)
    {
        if (pointer.Id == _pointerId)
        {
            Cancel();
        }
    }

    /// <summary>Drops the pending long-press, if any.</summary>
    public void Cancel()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Fire(int generation)
    {
        // A tick that outlived its cancellation (or a newer press) is ignored.
        if ((_timer is null) || (generation != _generation))
        {
            return;
        }
        _timer = null;
        onLongPress(_pressPoint);
    }
}
