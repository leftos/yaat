using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Views.VStrips;

namespace Yaat.Client.UI.Tests.Views;

// Pure decisions of the vStrips press gesture: the per-pointer-type drag
// threshold and the long-press arm/cancel state (touch, pen and mouse),
// driven through a hand-fired scheduler so no real timer is needed.
public class StripPressGestureTests
{
    private static readonly Pointer Finger = new(1, PointerType.Touch, true);
    private static readonly Pointer SecondFinger = new(2, PointerType.Touch, false);

    [Theory]
    [InlineData(PointerType.Mouse, 4.0)]
    [InlineData(PointerType.Touch, 100.0)]
    [InlineData(PointerType.Pen, 100.0)]
    public void DragThresholdSq_DependsOnPointerType(PointerType type, double expected) =>
        Assert.Equal(expected, StripPressGesture.DragThresholdSq(type));

    [Theory]
    [InlineData(PointerType.Touch)]
    [InlineData(PointerType.Pen)]
    public void TouchPress_ThenTimerFires_CallsBackWithPressPoint(PointerType type)
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);

        gesture.Press(new Pointer(1, type, true), new Point(40, 60), source: null, KeyModifiers.None, penInks: true);

        Assert.True(gesture.IsArmed);
        Assert.Equal(StripPressGesture.LongPressDelay, scheduler.Due);
        Assert.Equal(TimeSpan.FromMilliseconds(500), scheduler.Due);
        scheduler.Fire();
        Assert.Equal([new Point(40, 60)], fired);
        Assert.False(gesture.IsArmed);
    }

    [Fact]
    public void TouchPress_ReleasedBeforeFire_NoCallbackAndTimerDisposed()
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);

        gesture.Press(Finger, new Point(40, 60), source: null, KeyModifiers.None, penInks: true);
        gesture.Release(Finger);

        Assert.True(scheduler.Disposed);
        Assert.False(gesture.IsArmed);
        // A late tick from a timer that ignored its disposal still must not fire.
        scheduler.Fire();
        Assert.Empty(fired);
    }

    [Fact]
    public void TouchMove_PastTenPixels_Cancels()
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);

        gesture.Press(Finger, new Point(40, 60), source: null, KeyModifiers.None, penInks: true);
        gesture.Move(Finger, new Point(50, 60));

        Assert.False(gesture.IsArmed);
        Assert.True(scheduler.Disposed);
        scheduler.Fire();
        Assert.Empty(fired);
    }

    [Fact]
    public void TouchMove_NinePixels_StaysArmed()
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);

        gesture.Press(Finger, new Point(40, 60), source: null, KeyModifiers.None, penInks: true);
        gesture.Move(Finger, new Point(49, 60));

        Assert.True(gesture.IsArmed);
        Assert.False(scheduler.Disposed);
        scheduler.Fire();
        Assert.Equal([new Point(40, 60)], fired);
    }

    [Fact]
    public void TouchPress_DragStartCancel_NoCallback()
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);

        gesture.Press(Finger, new Point(40, 60), source: null, KeyModifiers.None, penInks: true);
        gesture.Cancel();

        Assert.False(gesture.IsArmed);
        Assert.True(scheduler.Disposed);
        scheduler.Fire();
        Assert.Empty(fired);
    }

    // A mouse arms as a touch does (a touch-display Mac's finger is a mouse with no right button); a move past the 2px
    // mouse drag threshold cancels it.
    [Fact]
    public void MousePress_Arms_AndAMovePastTwoPixelsCancels()
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);
        var mouse = new Pointer(1, PointerType.Mouse, true);

        gesture.Press(mouse, new Point(40, 60), source: null, KeyModifiers.None, penInks: true);
        Assert.True(gesture.IsArmed);
        Assert.Equal(StripPressGesture.LongPressDelay, scheduler.Due);

        gesture.Move(mouse, new Point(41, 61));
        Assert.True(gesture.IsArmed, "a 1.4px mouse move cancelled the long-press");
        gesture.Move(mouse, new Point(43, 60));
        Assert.False(gesture.IsArmed, "a 3px mouse move left the long-press armed");
        scheduler.Fire();
        Assert.Empty(fired);
    }

    [Theory]
    [InlineData(KeyModifiers.Shift)]
    [InlineData(KeyModifiers.Alt)]
    [InlineData(KeyModifiers.Shift | KeyModifiers.Alt)]
    public void TouchPress_WithShiftOrAlt_NeverArms(KeyModifiers modifiers)
    {
        var scheduler = new FakeLongPressScheduler();
        var gesture = new StripPressGesture(scheduler, _ => Assert.Fail("a Shift/Alt press must never long-press"));

        gesture.Press(Finger, new Point(40, 60), source: null, modifiers, penInks: true);

        Assert.False(gesture.IsArmed);
        Assert.Equal(0, scheduler.ScheduleCount);
    }

    [Fact]
    public void SecondContactWhileArmed_CancelsWithoutRearming()
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);

        gesture.Press(Finger, new Point(40, 60), source: null, KeyModifiers.None, penInks: true);
        gesture.Press(SecondFinger, new Point(140, 60), source: null, KeyModifiers.None, penInks: true);

        Assert.False(gesture.IsArmed);
        Assert.True(scheduler.Disposed);
        Assert.Equal(1, scheduler.ScheduleCount);
        scheduler.Fire();
        Assert.Empty(fired);
    }

    [Fact]
    public void MoveAndReleaseFromAnotherPointer_AreIgnored()
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);

        gesture.Press(Finger, new Point(40, 60), source: null, KeyModifiers.None, penInks: true);
        gesture.Move(SecondFinger, new Point(140, 60));
        gesture.Release(SecondFinger);

        Assert.True(gesture.IsArmed);
        scheduler.Fire();
        Assert.Equal([new Point(40, 60)], fired);
    }

    [Fact]
    public void LateTickOfAnEarlierPress_IsIgnored()
    {
        var scheduler = new FakeLongPressScheduler();
        var fired = new List<Point>();
        var gesture = new StripPressGesture(scheduler, fired.Add);

        gesture.Press(Finger, new Point(40, 60), source: null, KeyModifiers.None, penInks: true);
        gesture.Release(Finger);
        gesture.Press(Finger, new Point(70, 80), source: null, KeyModifiers.None, penInks: true);

        // The first press's timer ticks late, after the second press armed.
        scheduler.Fire(index: 0);
        Assert.Empty(fired);
        Assert.True(gesture.IsArmed);

        scheduler.Fire(index: 1);
        Assert.Equal([new Point(70, 80)], fired);
    }

    [AvaloniaFact]
    public void TouchPress_InsideTextBox_NeverArms()
    {
        var textBox = new TextBox { Text = "ANNOT" };
        var window = new Window
        {
            Width = 200,
            Height = 100,
            Content = textBox,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var scheduler = new FakeLongPressScheduler();
            var gesture = new StripPressGesture(scheduler, _ => Assert.Fail("a press inside a TextBox must never long-press"));

            // A tap on the text lands on the TextBox's templated presenter, so
            // the check must walk ancestors, not only test the source itself.
            TextPresenter presenter = textBox.GetVisualDescendants().OfType<TextPresenter>().First();
            gesture.Press(Finger, new Point(10, 10), presenter, KeyModifiers.None, penInks: true);
            gesture.Press(Finger, new Point(10, 10), textBox, KeyModifiers.None, penInks: true);

            Assert.False(gesture.IsArmed);
            Assert.Equal(0, scheduler.ScheduleCount);

            // Control: a touch press on a non-text visual does arm.
            gesture.Press(Finger, new Point(10, 10), window, KeyModifiers.None, penInks: true);
            Assert.True(gesture.IsArmed);
            gesture.Cancel();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // A pen inks over a text box only where penInks says it does (a strip in the bays): anywhere else a pen in a text
    // box is a tap there and does not arm, while the same press where it inks does.
    [AvaloniaFact]
    public void PenPress_InsideTextBox_ArmsOnlyWhereItInks()
    {
        var textBox = new TextBox { Text = "ANNOT" };
        var window = new Window
        {
            Width = 200,
            Height = 100,
            Content = textBox,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var scheduler = new FakeLongPressScheduler();
            var gesture = new StripPressGesture(scheduler, _ => { });
            var pen = new Pointer(7, PointerType.Pen, true);

            Assert.False(StripPressGesture.CanArm(PointerType.Pen, textBox, KeyModifiers.None, penInks: false));
            gesture.Press(pen, new Point(10, 10), textBox, KeyModifiers.None, penInks: false);
            Assert.False(gesture.IsArmed);
            Assert.Equal(0, scheduler.ScheduleCount);

            gesture.Press(pen, new Point(10, 10), textBox, KeyModifiers.None, penInks: true);
            Assert.True(gesture.IsArmed);
            gesture.Cancel();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}

/// <summary>A long-press scheduler the test fires by hand; it keeps every callback so a late tick can be replayed.</summary>
internal sealed class FakeLongPressScheduler : ILongPressScheduler
{
    private readonly List<Action> _fires = [];

    public TimeSpan Due { get; private set; }
    public int ScheduleCount => _fires.Count;
    public bool Disposed { get; private set; }

    public IDisposable Schedule(TimeSpan due, Action fire)
    {
        Due = due;
        _fires.Add(fire);
        Disposed = false;
        return new Handle(this);
    }

    /// <summary>Runs the last scheduled callback, as a timer tick would (even after disposal).</summary>
    public void Fire()
    {
        if (_fires.Count > 0)
        {
            _fires[^1]();
        }
    }

    /// <summary>Runs the callback of the given schedule call, as a late tick would.</summary>
    public void Fire(int index) => _fires[index]();

    private sealed class Handle(FakeLongPressScheduler owner) : IDisposable
    {
        public void Dispose() => owner.Disposed = true;
    }
}
