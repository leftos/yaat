using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.VStrips;

namespace Yaat.Client.UI.Tests.Views;

// The long-press wiring in VStripsView (touch, pen and a mouse's left button),
// driven by hand-raised pointer events and a hand-fired long-press scheduler:
// the menu belongs to the press target, one contact arms, Shift/Alt never arm,
// a fired press is cancelled (no drag), and the touch drag threshold is 10px;
// plus the empty-rack tap, the two-finger pinch and the trackpad magnify.
public class StripPressGestureViewTests
{
    [AvaloniaFact]
    public void TouchLongPress_OverStrip_OpensThatStripsMenuAtPressPoint()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point pressInView = s1.TranslatePoint(new Point(30, 20), rig.View)!.Value;
            rig.Press(StripHitTarget(s1), Touch(1), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);

            rig.Scheduler.Fire();

            MenuFlyout? menu = rig.View.LongPressMenu;
            Assert.NotNull(menu);
            Assert.True(menu.IsOpen);
            Assert.Equal(pressInView.X, menu.HorizontalOffset);
            Assert.Equal(pressInView.Y, menu.VerticalOffset);
            // The menu acts on the pressed strip: its Delete deletes S1.
            MenuItem delete = menu.Items.OfType<MenuItem>().Single(i => (i.Header as string) == "Delete");
            menu.Hide();
            delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitForCaptured(rig.Captured, 1);
            Assert.Equal("STRIPD S1", Assert.Single(rig.Captured).Command);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchLongPress_OverEmptyRack_OpensEmptyRackMenu()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = rig.View.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is StripRackViewModel { RackIndex: 1 });
            rig.Press(rack1, Touch(1), rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value);

            rig.Scheduler.Fire();

            MenuFlyout? menu = rig.View.LongPressMenu;
            Assert.NotNull(menu);
            Assert.True(menu.IsOpen);
            Assert.Contains("Add half-strip", Headers(menu));
            Assert.DoesNotContain("Offset", Headers(menu));
            menu.Hide();
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchReleasedBeforeFire_OpensNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, at);
            rig.Release(StripHitTarget(s1), finger, at);
            Assert.True(rig.Scheduler.Disposed);

            rig.Scheduler.Fire();

            Assert.Null(rig.View.LongPressMenu);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchCancelledBeforeFire_OpensNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Border target = StripHitTarget(s1);
            Pointer finger = Touch(1);
            // Touch-down captures the contact to its hit element (TouchDevice's
            // implicit capture); a platform cancel (DOM pointercancel ->
            // RawPointerEventType.TouchCancel) drops that capture, which raises
            // PointerCaptureLost on the element and every ancestor.
            finger.Capture(target);
            rig.Press(target, finger, s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            finger.Capture(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(rig.Scheduler.Disposed, "the cancelled touch left the long-press armed");

            rig.Scheduler.Fire();

            Assert.Null(rig.View.LongPressMenu);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchLongPress_PressedStripRemovedBeforeFire_OpensNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            rig.Press(StripHitTarget(s1), Touch(1), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            StripRackViewModel rack0 = rig.Vm.Bays[0].Racks[0];
            rack0.Strips.Remove(rack0.Strips.Single(s => s.Id == "S1"));
            Dispatcher.UIThread.RunJobs();

            rig.Scheduler.Fire();

            Assert.Null(rig.View.LongPressMenu);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void SecondTouchWhileArmed_Cancels()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            rig.Press(StripHitTarget(s1), Touch(1), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            rig.Press(StripHitTarget(s2), Touch(2), s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value);

            Assert.True(rig.Scheduler.Disposed);
            Assert.Equal(1, rig.Scheduler.ScheduleCount);
            rig.Scheduler.Fire();
            Assert.Null(rig.View.LongPressMenu);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchMove_NinePixelsKeepsPress_ElevenPixelsStartsDrag()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, at);

            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 9, at.Y));
            Assert.True(source.IsVisible, "a 9px touch move started a drag");
            Assert.False(rig.Scheduler.Disposed, "a 9px touch move cancelled the long-press");

            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y));
            Assert.False(source.IsVisible, "an 11px touch move did not start a drag");
            Assert.True(rig.Scheduler.Disposed, "the drag left the long-press armed");

            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void ShiftTouchPress_NeverArms()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            rig.Press(StripHitTarget(s1), Touch(1), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value, KeyModifiers.Shift);

            Assert.Equal(0, rig.Scheduler.ScheduleCount);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchLongPress_CancelsPendingPress_ReleaseStartsNoDragOrReorder()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, at);
            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);

            rig.Scheduler.Fire();
            MenuFlyout? menu = rig.View.LongPressMenu;
            Assert.NotNull(menu);
            menu.Hide();

            // A move far past the touch threshold would start a drag on a
            // live press; after the long-press it is inert, and so is the
            // release.
            var away = new Point(at.X + 20, at.Y - 20);
            rig.Move(StripHitTarget(s1), finger, away);
            Assert.True(source.IsVisible, "the long-press left the press live: the move started a drag");
            rig.Release(StripHitTarget(s1), finger, away);

            // The press's selection stands; nothing was emitted or reordered.
            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);
            Assert.Empty(rig.Captured);
            Assert.Equal(["S1", "S2"], [.. rig.Vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchLongPress_Disconnected_OpensNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            rig.Press(StripHitTarget(s1), Touch(1), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            rig.Vm.SetConnected(false);
            Dispatcher.UIThread.RunJobs();

            rig.Scheduler.Fire();

            Assert.Null(rig.View.LongPressMenu);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void ViewDetached_CancelsPendingLongPress()
    {
        Rig rig = Boot();
        FlightStripControl s1 = StripControl(rig.View, "S1");
        rig.Press(StripHitTarget(s1), Touch(1), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);

        rig.Close();

        Assert.True(rig.Scheduler.Disposed);
    }

    // A platform-cancelled touch (DOM pointercancel -> TouchCancel) raises
    // PointerCaptureLost and no release: the press it made must not survive
    // into the next gesture, which starts off a strip and returns early.
    [AvaloniaFact]
    public void CancelledTouch_ThenTouchPressOffStrip_DragsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Border target = StripHitTarget(s1);
            Pointer cancelled = Touch(1);
            cancelled.Capture(target);
            rig.Press(target, cancelled, s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            cancelled.Capture(null);
            Dispatcher.UIThread.RunJobs();

            Border rack1 = EmptyRack(rig);
            Pointer finger = Touch(2);
            Point at = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value;
            rig.Press(rack1, finger, at);
            rig.Move(rack1, finger, new Point(at.X + 20, at.Y));

            Assert.True(source.IsVisible, "a press after a cancelled touch dragged the cancelled press's strip");
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void CancelledTouch_ThenMousePressOffStrip_DragsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Border target = StripHitTarget(s1);
            Pointer cancelled = Touch(1);
            cancelled.Capture(target);
            rig.Press(target, cancelled, s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            cancelled.Capture(null);
            Dispatcher.UIThread.RunJobs();

            Border rack1 = EmptyRack(rig);
            var mouse = new Pointer(0, PointerType.Mouse, true);
            Point at = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value;
            rig.Press(rack1, mouse, at);
            rig.Move(rack1, mouse, new Point(at.X + 20, at.Y));

            Assert.True(source.IsVisible, "a mouse press after a cancelled touch dragged the cancelled press's strip");
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // A touch or pen pan that starts on a strip drags the strip, so the racks'
    // scroll gesture (5px on touch) must not take that contact; empty rack
    // space, the bay bar and the scrollbars keep panning. Mouse is unchanged.
    [AvaloniaFact]
    public void TouchPressOnStrip_PreventsScrollGestureRecognition()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);

            Assert.True(finger.IsGestureRecognitionSkipped, "a touch press on a strip left the racks' scroll gesture live");
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void MousePressOnStrip_AndTouchPressOnEmptyRack_LeaveScrollGestureRecognition()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var mouse = new Pointer(0, PointerType.Mouse, true);
            rig.Press(StripHitTarget(s1), mouse, at);
            Assert.False(mouse.IsGestureRecognitionSkipped, "a mouse press on a strip prevented the racks' scroll gesture");
            rig.Release(StripHitTarget(s1), mouse, at);

            Border rack1 = EmptyRack(rig);
            Pointer finger = Touch(2);
            rig.Press(rack1, finger, rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value);
            Assert.False(finger.IsGestureRecognitionSkipped, "a touch press on empty rack space stopped the racks panning");
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchOnEmptyRackDuringAMousePress_SkipsScrollGesture()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            var mouse = new Pointer(0, PointerType.Mouse, true);
            rig.Press(StripHitTarget(s1), mouse, s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);

            Border rack1 = EmptyRack(rig);
            Pointer finger = Touch(2);
            rig.Press(rack1, finger, rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value);
            Assert.True(finger.IsGestureRecognitionSkipped, "a touch on empty rack space during a mouse press left the racks' scroll gesture live");
        }
        finally
        {
            rig.Close();
        }
    }

    // A touch or pen pan that starts in a strip's annotation text box drags the
    // strip too, so the racks' scroll gesture must not take that contact either;
    // the long-press stays off inside the box. Mouse is unchanged there.
    [AvaloniaFact]
    public void TouchPressInStripTextBox_PreventsScrollGestureRecognition_WithoutArming()
    {
        Rig rig = Boot();
        try
        {
            TextPresenter text = AnnotationText(StripControl(rig.View, "S1"));
            Point at = Centre(text, rig.Window);
            Pointer finger = Touch(1);
            rig.Press(text, finger, at);

            Assert.True(finger.IsGestureRecognitionSkipped, "a touch press in a strip's text box left the racks' scroll gesture live");
            Assert.Equal(0, rig.Scheduler.ScheduleCount);

            rig.Release(text, finger, at);
            var mouse = new Pointer(0, PointerType.Mouse, true);
            rig.Press(text, mouse, at);
            Assert.False(mouse.IsGestureRecognitionSkipped, "a mouse press in a strip's text box prevented the racks' scroll gesture");
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchPanFromStripTextBox_NinePixelsKeepsPress_ElevenPixelsDragsTheStrip()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            TextPresenter text = AnnotationText(s1);
            Point at = Centre(text, rig.Window);
            Pointer finger = Touch(1);
            rig.Press(text, finger, at);

            rig.Move(text, finger, new Point(at.X - 9, at.Y));
            Assert.True(source.IsVisible, "a 9px touch move in the text box started a drag");

            rig.Move(text, finger, new Point(at.X - 11, at.Y));
            Assert.False(source.IsVisible, "an 11px touch pan from the text box did not drag the strip");

            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void TouchTapInStripTextBox_FocusesTheBox()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            TextBox box = AnnotationBox(s1);
            TextPresenter text = AnnotationText(s1);
            Point at = Centre(text, rig.Window);
            Pointer finger = Touch(1);

            rig.Press(text, finger, at);
            rig.Release(text, finger, at);

            Assert.True(box.IsFocused, "a touch tap in a strip's text box did not focus it for typing");
            Assert.True(s1.FindAncestorOfType<ContentPresenter>()!.IsVisible);
        }
        finally
        {
            rig.Close();
        }
    }

    // A move from a pointer that never pressed (the mouse) does not drag a
    // cancelled touch's strip: the press is the cancelled finger's alone. The
    // capture-lost clear itself is pinned by the cancelled pointer's own move
    // (CancelledTouch_ThenMoveFromTheCancelledPointer_DragsNothing).
    [AvaloniaFact]
    public void CancelledTouch_ThenMoveFromPointerThatNeverPressed_DragsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Border target = StripHitTarget(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer cancelled = Touch(1);
            cancelled.Capture(target);
            rig.Press(target, cancelled, at);
            cancelled.Capture(null);
            Dispatcher.UIThread.RunJobs();

            var mouse = new Pointer(0, PointerType.Mouse, true);
            rig.Move(target, mouse, new Point(at.X + 20, at.Y));

            Assert.True(source.IsVisible, "a move after a cancelled touch dragged the cancelled press's strip");
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // A capture-lost for another pointer (a second finger, the mouse) leaves
    // the press alone: the pressing finger's pan still drags its strip.
    [AvaloniaFact]
    public void CaptureLostForAnotherPointer_KeepsThePress_ElevenPixelsStartsDrag()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, at);
            Pointer other = Touch(2);
            other.Capture(EmptyRack(rig));
            other.Capture(null);
            Dispatcher.UIThread.RunJobs();

            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y));

            Assert.False(source.IsVisible, "a capture-lost for another pointer dropped the press: the pan did not drag");
            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible);
        }
        finally
        {
            rig.Close();
        }
    }

    // A second finger landing on a strip being dragged by the first cancels the
    // drag: the strip returns to its slot, the ghost goes, and nothing is sent,
    // not even by the second finger's release.
    [AvaloniaFact]
    public void DraggingFinger_SecondFingerLands_CancelsTheDragAndDropsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Canvas ghosts = rig.View.FindControl<Canvas>("DragGhostCanvas")!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, at);
            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y + 30));
            Assert.False(source.IsVisible, "the first finger's pan did not start a drag");
            Assert.NotEmpty(ghosts.Children);

            Pointer second = Touch(2);
            Point secondAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s2), second, secondAt);

            Assert.True(source.IsVisible, "the second finger left the dragged strip out of its slot");
            Assert.Empty(ghosts.Children);
            rig.Move(StripHitTarget(s2), second, new Point(secondAt.X + 20, secondAt.Y + 40));
            rig.Release(StripHitTarget(s2), second, new Point(secondAt.X + 20, secondAt.Y + 40));
            rig.Release(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y + 30));
            Assert.True(source.IsVisible);
            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible, "the second finger dragged its strip");
            Assert.Empty(rig.Captured);
            Assert.Equal(["S1", "S2"], [.. rig.Vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            rig.Close();
        }
    }

    // A second finger landing while the first holds a press (long-press armed)
    // cancels the press: no menu, no drag by either finger, no selection change.
    [AvaloniaFact]
    public void PressedFinger_SecondFingerLands_NoLongPressAndNoDrag()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Point secondAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            rig.Press(StripHitTarget(s1), finger, at);
            rig.Press(StripHitTarget(s2), second, secondAt);

            rig.Scheduler.Fire();
            Assert.Null(rig.View.LongPressMenu);
            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 20, at.Y));
            rig.Move(StripHitTarget(s2), second, new Point(secondAt.X + 40, secondAt.Y));

            Assert.True(s1.FindAncestorOfType<ContentPresenter>()!.IsVisible, "the first finger dragged after the second landed");
            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible, "the second finger dragged its strip");
            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // Escape during a one-finger drag cancels the drag, but the finger is still down: a second finger then lands as
    // the second of two, so it neither presses nor drags a strip.
    [AvaloniaFact]
    public void DraggingFinger_Escape_ThenSecondFinger_DragsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, at);
            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y + 30));
            Assert.False(source.IsVisible, "precondition: the first finger's pan did not start a drag");
            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible, "Escape left the dragged strip out of its slot");

            Pointer second = Touch(2);
            Point secondAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s2), second, secondAt);
            rig.Move(StripHitTarget(s2), second, new Point(secondAt.X + 20, secondAt.Y + 40));

            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible, "the second finger dragged its strip after Escape");
            rig.Release(StripHitTarget(s2), second, new Point(secondAt.X + 20, secondAt.Y + 40));
            rig.Release(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y + 30));
            Assert.Empty(rig.Captured);
            Assert.Equal(["S1", "S2"], [.. rig.Vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            rig.Close();
        }
    }

    // A finger resting on the view while a pen writes (a palm) is still down once the pen lifts: the next finger lands
    // held beside it, so it neither presses nor drags a strip, nor pans or pinches with the palm.
    [AvaloniaFact]
    public void PenStroke_FingerRestsThroughIt_NextFingerDragsNothing()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var pen = new Pointer(7, PointerType.Pen, true);
            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 11, at.Y));
            Pointer palm = Touch(1);
            rig.Press(StripHitTarget(s2), palm, s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 11, at.Y));

            Pointer finger = Touch(2);
            Point fingerAt = s1.TranslatePoint(new Point(60, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s1), finger, fingerAt);
            Vector offset = racks.Offset;
            rig.Move(StripHitTarget(s1), finger, new Point(fingerAt.X + 20, fingerAt.Y + 40));

            Assert.True(source.IsVisible, "a finger dragged a strip while a palm rested from the pen's stroke");
            Assert.False(rig.Vm.IsZoomGestureActive, "the finger formed a gesture with the resting palm");
            Assert.Equal(1.5, rig.Vm.ZoomScale, 3);
            Assert.Equal(offset, racks.Offset);
            rig.Release(StripHitTarget(s1), finger, new Point(fingerAt.X + 20, fingerAt.Y + 40));
            Assert.Empty(rig.Captured);
            Assert.Equal(["S1", "S2"], [.. rig.Vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            rig.Close();
        }
    }

    // The palm lifting while the finger that landed beside it rests leaves that finger held: its slide neither drags a
    // strip nor pans or pinches about the lifted palm.
    [AvaloniaFact]
    public void PenStroke_PalmLiftsWhileTheNextFingerRests_TheFingersSlideDoesNothing()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Pointer palm = PenStrokeWithARestingPalm(rig, s1, s2);
            Vector offset = racks.Offset;

            Pointer finger = Touch(2);
            Point fingerAt = s1.TranslatePoint(new Point(60, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s1), finger, fingerAt);
            rig.Release(StripHitTarget(s2), palm, s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            rig.Move(StripHitTarget(s1), finger, new Point(fingerAt.X + 20, fingerAt.Y + 40));

            Assert.True(source.IsVisible, "the held finger dragged a strip once the palm lifted");
            Assert.False(rig.Vm.IsZoomGestureActive, "the held finger formed a gesture about the lifted palm");
            Assert.Equal(1.5, rig.Vm.ZoomScale, 3);
            Assert.Equal(offset, racks.Offset);
            rig.Release(StripHitTarget(s1), finger, new Point(fingerAt.X + 20, fingerAt.Y + 40));
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // Once the palm and the finger that landed beside it have both lifted, the next finger lands alone and drags.
    [AvaloniaFact]
    public void PenStroke_PalmAndHeldFingerLift_TheNextFingerDragsAgain()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Pointer palm = PenStrokeWithARestingPalm(rig, s1, s2);
            Pointer finger = Touch(2);
            Point fingerAt = s1.TranslatePoint(new Point(60, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s1), finger, fingerAt);
            rig.Release(StripHitTarget(s2), palm, s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            rig.Release(StripHitTarget(s1), finger, fingerAt);

            AssertTheNextFingerDrags(rig, s1, source);
        }
        finally
        {
            rig.Close();
        }
    }

    // Detaching the view forgets a palm still resting from a pen's stroke: once reattached, a finger lands alone and
    // drags.
    [AvaloniaFact]
    public void ViewDetachedWithAPalmHeld_TheNextFingerAfterReattachDrags()
    {
        Rig rig = Boot();
        try
        {
            PenStrokeWithARestingPalm(rig, StripControl(rig.View, "S1"), StripControl(rig.View, "S2"));
            rig.Window.Content = null;
            Dispatcher.UIThread.RunJobs();
            rig.Window.Content = rig.View;
            Dispatcher.UIThread.RunJobs();
            rig.Window.UpdateLayout();
            VStripsViewInteractionTests.RealizeContainers(rig.View);

            FlightStripControl s1 = StripControl(rig.View, "S1");
            AssertTheNextFingerDrags(rig, s1, s1.FindAncestorOfType<ContentPresenter>()!);
        }
        finally
        {
            rig.Close();
        }
    }

    // Moves from a pointer that does not own the press leave it alone: a pen
    // hovering with no button does not clear it, and a left-button move from a
    // pointer that never pressed does not drag; the pressing finger still drags.
    [AvaloniaFact]
    public void MovesFromAnotherPointer_LeaveTheFingersPress()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, at);

            rig.Hover(StripHitTarget(s1), new Pointer(5, PointerType.Pen, false), new Point(at.X + 3, at.Y));
            rig.Move(StripHitTarget(s1), new Pointer(0, PointerType.Mouse, true), new Point(at.X + 20, at.Y));
            Assert.True(source.IsVisible, "a move from a pointer that never pressed dragged the strip");

            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y));
            Assert.False(source.IsVisible, "another pointer's move dropped the finger's press: its pan did not drag");
            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible);
        }
        finally
        {
            rig.Close();
        }
    }

    // A capture-lost for a pointer that does not own the drag (no second
    // contact reached the view) leaves the drag live.
    [AvaloniaFact]
    public void CaptureLostForAnotherPointer_DuringDrag_KeepsTheDrag()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            rig.Press(StripHitTarget(s1), finger, at);
            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y));
            Assert.False(source.IsVisible, "the finger's pan did not start a drag");

            Pointer other = Touch(2);
            other.Capture(EmptyRack(rig));
            other.Capture(null);
            Dispatcher.UIThread.RunJobs();

            Assert.False(source.IsVisible, "another pointer's capture-lost cancelled the finger's drag");
            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible);
        }
        finally
        {
            rig.Close();
        }
    }

    // The cancelled pointer's own later move (its capture-lost ended the press)
    // drags nothing: the capture-lost clear, driven by the pointer that pressed.
    [AvaloniaFact]
    public void CancelledTouch_ThenMoveFromTheCancelledPointer_DragsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Border target = StripHitTarget(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer cancelled = Touch(1);
            cancelled.Capture(target);
            rig.Press(target, cancelled, at);
            cancelled.Capture(null);
            Dispatcher.UIThread.RunJobs();

            rig.Move(target, cancelled, new Point(at.X + 20, at.Y));

            Assert.True(source.IsVisible, "a move of the cancelled touch dragged its strip");
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // Two fingers pinch the bay's zoom from the scale at the second contact,
    // clamped to 0.5..1.5; neither finger opens a menu or drags.
    [AvaloniaFact]
    public void TwoFingerPinch_SetsZoomScale_ClampedToHalfAndOneAndAHalf()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            Assert.Equal(0.8, rig.Vm.ZoomScale, 3);
            rig.Press(rack1, finger, new Point(centre.X - 20, centre.Y));
            rig.Press(rack1, second, new Point(centre.X + 20, centre.Y));
            Assert.True(rig.Vm.IsZoomGestureActive);

            rig.Move(rack1, second, new Point(centre.X + 30, centre.Y));
            Assert.Equal(1.0, rig.Vm.ZoomScale, 3);
            rig.Move(rack1, second, new Point(centre.X + 80, centre.Y));
            Assert.Equal(1.5, rig.Vm.ZoomScale, 3);
            rig.Move(rack1, second, new Point(centre.X - 15, centre.Y));
            Assert.Equal(0.5, rig.Vm.ZoomScale, 3);

            rig.Release(rack1, second, new Point(centre.X - 15, centre.Y));
            rig.Release(rack1, finger, new Point(centre.X - 20, centre.Y));
            rig.Scheduler.Fire();
            Assert.Null(rig.View.LongPressMenu);
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // The mouse is not a touch contact: its press past 2px drags as before.
    [AvaloniaFact]
    public void MousePressOnStrip_ThreePixels_StillDrags()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var mouse = new Pointer(0, PointerType.Mouse, true);
            rig.Press(StripHitTarget(s1), mouse, at);
            rig.Move(StripHitTarget(s1), mouse, new Point(at.X + 3, at.Y));

            Assert.False(source.IsVisible, "a 3px mouse move did not start a drag");
            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible);
        }
        finally
        {
            rig.Close();
        }
    }

    // A pen writes and never drags: a finger landing during its stroke is ignored, and the pen's 11 px move draws
    // ink instead of dragging the strip.
    [AvaloniaFact]
    public void PenPress_ThenFinger_FingerIsIgnored_PenWritesAndDragsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var pen = new Pointer(7, PointerType.Pen, true);
            rig.Press(StripHitTarget(s1), pen, at);
            rig.Press(StripHitTarget(s2), Touch(1), s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value);

            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 11, at.Y));
            Assert.True(source.IsVisible, "the pen's move dragged the strip");
            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible);
            StripInkLayer layer = s1.GetVisualDescendants().OfType<StripInkLayer>().Single();
            Assert.NotNull(layer.LiveStroke);
            Assert.True(layer.LiveStroke.Points.Count >= 2, $"the pen's stroke kept {layer.LiveStroke.Points.Count} point(s)");
            Assert.False(rig.Vm.IsZoomGestureActive, "a finger landing during the pen's stroke started a zoom gesture");
        }
        finally
        {
            rig.Close();
        }
    }

    // Two fingers landing during a pen's stroke are ignored: nothing drags, the
    // zoom stays, and the pen keeps writing.
    [AvaloniaFact]
    public void PenStroke_ThenTwoFingers_AreIgnored_PenKeepsWriting()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Canvas ghosts = rig.View.FindControl<Canvas>("DragGhostCanvas")!;
            StripInkLayer layer = s1.GetVisualDescendants().OfType<StripInkLayer>().Single();
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var pen = new Pointer(7, PointerType.Pen, true);
            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 11, at.Y));
            Assert.True(source.IsVisible, "the pen's move dragged the strip");

            Border rack1 = EmptyRack(rig);
            rig.Press(StripHitTarget(s2), Touch(1), s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            rig.Press(rack1, Touch(2), Centre(rack1, rig.Window));

            Assert.True(source.IsVisible);
            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible, "a finger dragged its strip during the pen's stroke");
            Assert.Empty(ghosts.Children);
            Assert.Equal(0.8, rig.Vm.ZoomScale, 3);
            Assert.False(rig.Vm.IsZoomGestureActive, "the fingers started a zoom gesture during the pen's stroke");
            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);
            int before = layer.LiveStroke!.Points.Count;
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 30, at.Y + 15));
            Assert.NotNull(layer.LiveStroke);
            Assert.True(layer.LiveStroke.Points.Count > before, $"the stroke stayed at {before} point(s) after the pen moved on");
        }
        finally
        {
            rig.Close();
        }
    }

    // A mouse owns its press: fingers landing are absorbed, and the mouse drags as before.
    [AvaloniaFact]
    public void MousePress_ThenTwoFingers_AreAbsorbed_MouseStillDrags()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var mouse = new Pointer(0, PointerType.Mouse, true);
            rig.Press(StripHitTarget(s1), mouse, at);
            rig.Press(StripHitTarget(s2), Touch(1), s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            rig.Press(EmptyRack(rig), Touch(2), Centre(EmptyRack(rig), rig.Window));

            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);
            rig.Move(StripHitTarget(s1), mouse, new Point(at.X + 3, at.Y));
            Assert.False(source.IsVisible, "fingers landing cancelled the mouse press");
            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible);
            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible);
        }
        finally
        {
            rig.Close();
        }
    }

    // A finger already scrolling the racks (the racks' scroll gesture took its
    // capture) still forms the gesture with a second finger on a strip: the
    // strip is neither selected nor dragged, the first finger is taken back
    // onto the view, and the two pinch.
    [AvaloniaFact]
    public void FingerScrollingTheRacks_SecondFingerOnStrip_PinchesAndTouchesNoStrip()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            FlightStripControl s2 = StripControl(rig.View, "S2");
            Border rack1 = EmptyRack(rig);
            Point at = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            finger.Capture(rack1);
            rig.Press(rack1, finger, at);
            for (int dx = 4; dx <= 24; dx += 4)
            {
                rig.Move(rack1, finger, new Point(at.X - dx, at.Y));
            }
            Assert.True(racks.Offset.X > 0, "precondition: the finger's pan did not scroll the racks");
            Assert.Null(finger.Captured);

            Pointer second = Touch(2);
            Point secondAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s2), second, secondAt);
            Assert.Same(rig.View, finger.Captured);
            Assert.NotEqual("S2", rig.Vm.SelectedStrip?.Id);
            Assert.True(rig.Vm.IsZoomGestureActive);

            var mid = new Point((at.X - 24 + secondAt.X) / 2, (at.Y + secondAt.Y) / 2);
            rig.Move(StripHitTarget(s2), second, mid);
            Assert.True(rig.Vm.ZoomScale < 1.5, "the two fingers did not pinch");
            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible, "the second finger dragged its strip");
            rig.Release(StripHitTarget(s2), second, mid);
            rig.Release(rack1, finger, new Point(at.X - 24, at.Y));
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // A finger already scrolling the racks, then a second finger held on empty
    // rack space: no empty-rack menu, the two form the gesture and pinch.
    [AvaloniaFact]
    public void FingerScrollingTheRacks_SecondFingerHeldOnEmptyRack_PinchesWithoutAMenu()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            Border rack1 = EmptyRack(rig);
            Point at = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            finger.Capture(rack1);
            rig.Press(rack1, finger, at);
            for (int dx = 4; dx <= 24; dx += 4)
            {
                rig.Move(rack1, finger, new Point(at.X - dx, at.Y));
            }
            Assert.True(racks.Offset.X > 0, "precondition: the finger's pan did not scroll the racks");

            Pointer second = Touch(2);
            var secondAt = new Point(at.X - 24, at.Y - 100);
            rig.Press(rack1, second, secondAt);
            rig.Scheduler.Fire();

            Assert.Null(rig.View.LongPressMenu);
            Assert.True(rig.Vm.IsZoomGestureActive);
            rig.Move(rack1, second, new Point(secondAt.X, secondAt.Y + 50));
            Assert.True(rig.Vm.ZoomScale < 1.5, "the two fingers did not pinch");
        }
        finally
        {
            rig.Close();
        }
    }

    // A second finger during a drop's settle animation is ignored, as any press is then.
    [AvaloniaFact]
    public void TwoFingersDuringDropSettle_AreIgnored()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Canvas ghosts = rig.View.FindControl<Canvas>("DragGhostCanvas")!;
            Border rack1 = EmptyRack(rig);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var mouse = new Pointer(0, PointerType.Mouse, true);
            rig.Press(StripHitTarget(s1), mouse, at);
            Point drop = Centre(rack1, rig.Window);
            rig.Move(rack1, mouse, drop);
            rig.Release(rack1, mouse, drop);
            Assert.NotEmpty(ghosts.Children);

            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            rig.Press(rack1, finger, new Point(drop.X - 20, drop.Y));
            rig.Press(rack1, second, new Point(drop.X + 20, drop.Y));
            rig.Move(rack1, second, new Point(drop.X + 60, drop.Y));

            Assert.Equal(0.8, rig.Vm.ZoomScale, 3);
            Assert.False(rig.Vm.IsZoomGestureActive);
        }
        finally
        {
            rig.Close();
        }
    }

    // A two-finger pan scrolls the racks by the midpoint's travel: fingers
    // moving left by 40 px move the content left by 40 px.
    [AvaloniaFact]
    public void TwoFingerPan_ScrollsTheRacksByTheMidpointsTravel()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(StripControl(rig.View, "S1"), rig.Window);
            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            double before = racks.Offset.X;
            rig.Press(rack1, finger, new Point(centre.X, centre.Y - 30));
            rig.Press(rack1, second, new Point(centre.X, centre.Y + 30));
            // The view captured the first finger at the second contact, so its
            // moves are raised there, as TouchDevice routes a captured pointer's.
            Assert.Same(rig.View, finger.Captured);
            for (int dx = 10; dx <= 40; dx += 10)
            {
                rig.Move(rig.View, finger, new Point(centre.X - dx, centre.Y - 30));
                rig.Move(rack1, second, new Point(centre.X - dx, centre.Y + 30));
            }

            Assert.Equal(before + 40, racks.Offset.X, 1.0);
            Assert.Equal(1.5, rig.Vm.ZoomScale, 3);
        }
        finally
        {
            rig.Close();
        }
    }

    // A pinch zooms about the fingers: the content under their midpoint before
    // a move is under the new midpoint after it.
    [AvaloniaFact]
    public void Pinch_KeepsTheContentUnderTheMidpoint()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(s1, rig.Window);
            Point local = rig.Window.TranslatePoint(centre, s1)!.Value;
            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            rig.Press(rack1, finger, new Point(centre.X - 20, centre.Y));
            rig.Press(rack1, second, new Point(centre.X + 20, centre.Y));

            rig.Move(rack1, second, new Point(centre.X + 30, centre.Y));
            rig.Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1.0, rig.Vm.ZoomScale, 3);
            Point after = s1.TranslatePoint(local, rig.Window)!.Value;
            Assert.Equal(centre.X + 5, after.X, 1.0);
        }
        finally
        {
            rig.Close();
        }
    }

    // A second finger landing on an annotation box joins the gesture and does
    // not focus the box (no soft keyboard).
    [AvaloniaFact]
    public void SecondFingerOnAnnotationBox_DoesNotFocusIt()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            TextBox box = AnnotationBox(s1);
            TextPresenter text = AnnotationText(s1);
            Border rack1 = EmptyRack(rig);
            rig.Press(rack1, Touch(1), Centre(rack1, rig.Window));
            Point at = Centre(text, rig.Window);
            Pointer second = Touch(2);
            rig.Press(text, second, at);
            rig.Release(text, second, at);

            Assert.False(box.IsFocused, "a second finger on the annotation box focused it");
        }
        finally
        {
            rig.Close();
        }
    }

    // After one of the two fingers lifts, every finger does nothing until all
    // have lifted: the remaining one does not drag, and a new one landing on a
    // strip neither selects nor drags it.
    [AvaloniaFact]
    public void AfterOneFingerLifts_TheOtherFingersMoveOverAStripDoesNotDrag()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Border rack1 = EmptyRack(rig);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            rig.Press(StripHitTarget(s1), finger, at);
            rig.Press(rack1, second, Centre(rack1, rig.Window));
            rig.Release(rack1, second, Centre(rack1, rig.Window));
            Assert.False(rig.Vm.IsZoomGestureActive);

            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 20, at.Y));
            Assert.True(source.IsVisible, "the remaining finger dragged the strip");

            // A finger landing now is absorbed too: it neither selects nor drags its strip.
            FlightStripControl s2 = StripControl(rig.View, "S2");
            Point thirdAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer third = Touch(3);
            rig.Press(StripHitTarget(s2), third, thirdAt);
            rig.Move(StripHitTarget(s2), third, new Point(thirdAt.X + 20, thirdAt.Y));
            Assert.NotEqual("S2", rig.Vm.SelectedStrip?.Id);
            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible, "a finger landing before all lifted dragged its strip");
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // A capture-lost of one of the two engaged fingers (a platform cancel) ends
    // the gesture; the survivor does not pinch, and a new finger landing before
    // all have lifted neither selects nor drags its strip.
    [AvaloniaFact]
    public void CaptureLostOfAnEngagedFinger_EndsTheGesture_SurvivorStaysAbsorbed()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Border rack1 = EmptyRack(rig);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            rig.Press(StripHitTarget(s1), finger, at);
            rig.Press(rack1, second, Centre(rack1, rig.Window));
            second.Capture(rack1);
            second.Capture(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(rig.Vm.IsZoomGestureActive);

            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 40, at.Y));
            Assert.Equal(0.8, rig.Vm.ZoomScale, 3);
            Assert.True(source.IsVisible);

            // A finger landing now is absorbed too: it neither selects nor drags its strip.
            FlightStripControl s2 = StripControl(rig.View, "S2");
            Point thirdAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer third = Touch(3);
            rig.Press(StripHitTarget(s2), third, thirdAt);
            rig.Move(StripHitTarget(s2), third, new Point(thirdAt.X + 20, thirdAt.Y));
            Assert.NotEqual("S2", rig.Vm.SelectedStrip?.Id);
            Assert.True(s2.FindAncestorOfType<ContentPresenter>()!.IsVisible, "a finger landing before all lifted dragged its strip");
            Assert.Empty(rig.Captured);
        }
        finally
        {
            rig.Close();
        }
    }

    // A mouse held still opens the same menus a touch hold opens: a touch-display Mac's finger arrives as a mouse with
    // no right button. A hold on a strip opens the strip menu, a hold on empty rack the empty-rack menu.
    [AvaloniaFact]
    public void MouseLongPress_OverStrip_OpensThatStripsMenu()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            rig.Press(StripHitTarget(s1), Mouse(), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            Assert.Equal(StripPressGesture.LongPressDelay, rig.Scheduler.Due);

            rig.Scheduler.Fire();

            MenuFlyout? menu = rig.View.LongPressMenu;
            Assert.NotNull(menu);
            Assert.True(menu.IsOpen);
            Assert.Contains("Delete", Headers(menu));
            menu.Hide();
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void MouseLongPress_OverEmptyRack_OpensEmptyRackMenu()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            rig.Press(rack1, Mouse(), Centre(rack1, rig.Window));

            rig.Scheduler.Fire();

            MenuFlyout? menu = rig.View.LongPressMenu;
            Assert.NotNull(menu);
            Assert.True(menu.IsOpen);
            Assert.Contains("Add half-strip", Headers(menu));
            Assert.DoesNotContain("Offset", Headers(menu));
            menu.Hide();
        }
        finally
        {
            rig.Close();
        }
    }

    // A mouse press that travels past the 2px drag threshold before the hold completes opens no menu: on empty rack
    // nothing happens, on a strip the drag starts.
    [AvaloniaFact]
    public void MousePress_MovedPastTwoPixels_OpensNoMenu_AndTheStripDrags()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            Pointer mouse = Mouse();
            rig.Press(rack1, mouse, centre);
            rig.Move(rack1, mouse, new Point(centre.X + 3, centre.Y));
            rig.Scheduler.Fire();
            Assert.Null(rig.View.LongPressMenu);
            rig.Release(rack1, mouse, new Point(centre.X + 3, centre.Y));

            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s1), mouse, at);
            rig.Move(StripHitTarget(s1), mouse, new Point(at.X + 3, at.Y));
            Assert.False(source.IsVisible, "a 3px mouse move did not start a drag");
            rig.Scheduler.Fire();
            Assert.Null(rig.View.LongPressMenu);
        }
        finally
        {
            rig.Close();
        }
    }

    // A tap on empty rack space (press and lift without travelling past the drag threshold, before the hold fires)
    // clears the selected strip, for a mouse, a finger and a pen alike.
    [AvaloniaFact]
    public void TapOnEmptyRack_ClearsTheSelectedStrip_MouseTouchAndPen()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            foreach (Pointer pointer in new[] { Mouse(), Touch(1), new Pointer(7, PointerType.Pen, true) })
            {
                Select(rig, "S1");
                rig.Press(rack1, pointer, centre);
                rig.Release(rack1, pointer, centre);
                Assert.Null(rig.Vm.SelectedStrip);
            }
        }
        finally
        {
            rig.Close();
        }
    }

    // A pan from empty rack space, or a hold there that opens the empty-rack menu, is not a tap: the selection stays.
    [AvaloniaFact]
    public void PanOrHoldOnEmptyRack_KeepsTheSelectedStrip()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            Select(rig, "S1");

            Pointer finger = Touch(1);
            rig.Press(rack1, finger, centre);
            rig.Move(rack1, finger, new Point(centre.X, centre.Y + 30));
            rig.Release(rack1, finger, new Point(centre.X, centre.Y + 30));
            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);

            Pointer mouse = Mouse();
            rig.Press(rack1, mouse, centre);
            rig.Move(rack1, mouse, new Point(centre.X + 5, centre.Y));
            rig.Release(rack1, mouse, new Point(centre.X + 5, centre.Y));
            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);

            foreach (Pointer pointer in new[] { Touch(1), Mouse() })
            {
                int schedules = rig.Scheduler.ScheduleCount;
                rig.Press(rack1, pointer, centre);
                Assert.Equal(schedules + 1, rig.Scheduler.ScheduleCount);
                rig.Scheduler.Fire();
                MenuFlyout? menu = rig.View.LongPressMenu;
                Assert.NotNull(menu);
                menu.Hide();
                rig.Release(rack1, pointer, centre);
                Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);
            }
        }
        finally
        {
            rig.Close();
        }
    }

    // A trackpad or touch-display Mac pinch arrives as the mouse's magnify gesture: each event multiplies the zoom by
    // one plus its delta, clamped to 0.5..1.5, and the zoom gesture ends once, when the events have gone quiet, so the
    // zoom is saved once.
    [AvaloniaFact]
    public void MagnifyGesture_ZoomsClamped_AndEndsTheZoomGestureOnceWhenQuiet()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            int ends = 0;
            rig.Vm.PropertyChanged += (_, e) =>
            {
                if ((e.PropertyName == nameof(VStripsViewModel.IsZoomGestureActive)) && !rig.Vm.IsZoomGestureActive)
                {
                    ends++;
                }
            };
            Assert.Equal(0.8, rig.Vm.ZoomScale, 3);
            int firstTick = rig.Scheduler.ScheduleCount;

            rig.Magnify(rack1, centre, 0.25);
            Assert.Equal(1.0, rig.Vm.ZoomScale, 3);
            Assert.True(rig.Vm.IsZoomGestureActive);
            rig.Magnify(rack1, centre, 1.0);
            Assert.Equal(1.5, rig.Vm.ZoomScale, 3);
            rig.Scheduler.Fire(firstTick);
            Assert.True(rig.Vm.IsZoomGestureActive, "an earlier quiet tick ended the gesture");
            rig.Magnify(rack1, centre, -0.9);
            Assert.Equal(0.5, rig.Vm.ZoomScale, 3);
            Assert.Equal(0, ends);

            rig.Scheduler.Fire();
            Assert.False(rig.Vm.IsZoomGestureActive);
            Assert.Equal(1, ends);
            Assert.Null(rig.View.LongPressMenu);
        }
        finally
        {
            rig.Close();
        }
    }

    // Only the left (primary) button of a mouse long-presses or taps: a middle press held on a strip opens no menu,
    // and a middle click on empty rack space keeps the selection.
    [AvaloniaFact]
    public void MouseMiddlePress_OpensNoMenu_AndKeepsTheSelection()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Pointer mouse = Mouse();
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            rig.PressWith(StripHitTarget(s1), mouse, at, RawInputModifiers.MiddleMouseButton, PointerUpdateKind.MiddleButtonPressed);
            rig.Scheduler.Fire();
            Assert.Null(rig.View.LongPressMenu);
            rig.ReleaseWith(StripHitTarget(s1), mouse, at, RawInputModifiers.None, PointerUpdateKind.MiddleButtonReleased, MouseButton.Middle);

            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            Select(rig, "S1");
            rig.PressWith(rack1, mouse, centre, RawInputModifiers.MiddleMouseButton, PointerUpdateKind.MiddleButtonPressed);
            rig.ReleaseWith(rack1, mouse, centre, RawInputModifiers.None, PointerUpdateKind.MiddleButtonReleased, MouseButton.Middle);
            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);
        }
        finally
        {
            rig.Close();
        }
    }

    // A right-press while the left button holds a strip opens the right-press menu and cancels the left press's
    // long-press: no second menu opens when the hold interval runs out.
    [AvaloniaFact]
    public void LeftHoldOnStrip_ThenRightPress_OpensNoLongPressMenu()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Pointer mouse = Mouse();
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s1), mouse, at);
            rig.PressWith(
                StripHitTarget(s1),
                mouse,
                at,
                RawInputModifiers.LeftMouseButton | RawInputModifiers.RightMouseButton,
                PointerUpdateKind.RightButtonPressed
            );

            rig.Scheduler.Fire();

            Assert.Null(rig.View.LongPressMenu);
        }
        finally
        {
            rig.Close();
        }
    }

    // A right-press while the left button holds empty rack space ends the left press's tap: the right release keeps
    // the selection while the empty-rack menu is open.
    [AvaloniaFact]
    public void LeftHoldOnEmptyRack_ThenRightClick_KeepsTheSelection()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            Pointer mouse = Mouse();
            Select(rig, "S1");
            rig.Press(rack1, mouse, centre);
            rig.PressWith(
                rack1,
                mouse,
                centre,
                RawInputModifiers.LeftMouseButton | RawInputModifiers.RightMouseButton,
                PointerUpdateKind.RightButtonPressed
            );
            rig.ReleaseWith(rack1, mouse, centre, RawInputModifiers.LeftMouseButton, PointerUpdateKind.RightButtonReleased, MouseButton.Right);

            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);
        }
        finally
        {
            rig.Close();
        }
    }

    // A two-finger pinch that engages and lifts during a trackpad magnify leaves the zoom gesture to the magnify's
    // quiet tick: the zoom-gesture flag stays set until then, and the gesture ends once.
    [AvaloniaFact]
    public void Magnify_ThenTwoFingerPinchLifts_ZoomGestureEndsOnceAtTheMagnifyQuietTick()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            ZoomGestureEnds ends = CountZoomGestureEnds(rig);
            int magnifyTick = rig.Scheduler.ScheduleCount;
            rig.Magnify(rack1, centre, 0.1);
            Assert.True(rig.Vm.IsZoomGestureActive);

            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            rig.Press(rack1, finger, new Point(centre.X - 20, centre.Y));
            rig.Press(rack1, second, new Point(centre.X + 20, centre.Y));
            rig.Release(rack1, second, new Point(centre.X + 20, centre.Y));
            rig.Release(rack1, finger, new Point(centre.X - 20, centre.Y));
            Assert.True(rig.Vm.IsZoomGestureActive, "the pinch's lift ended the magnify's zoom gesture");
            Assert.Equal(0, ends.Count);

            rig.Scheduler.Fire(magnifyTick);
            Assert.False(rig.Vm.IsZoomGestureActive);
            Assert.Equal(1, ends.Count);
        }
        finally
        {
            rig.Close();
        }
    }

    // A magnify event while two fingers pinch is ignored: the pinch owns the zoom.
    [AvaloniaFact]
    public void Magnify_DuringTwoFingerPinch_LeavesTheZoom()
    {
        Rig rig = Boot();
        try
        {
            Border rack1 = EmptyRack(rig);
            Point centre = Centre(rack1, rig.Window);
            Pointer finger = Touch(1);
            Pointer second = Touch(2);
            rig.Press(rack1, finger, new Point(centre.X - 20, centre.Y));
            rig.Press(rack1, second, new Point(centre.X + 20, centre.Y));
            double zoom = rig.Vm.ZoomScale;

            rig.Magnify(rack1, centre, 0.25);

            Assert.Equal(zoom, rig.Vm.ZoomScale, 3);
            rig.Release(rack1, second, new Point(centre.X + 20, centre.Y));
            rig.Release(rack1, finger, new Point(centre.X - 20, centre.Y));
        }
        finally
        {
            rig.Close();
        }
    }

    // ── helpers ─────────────────────────────────────────────────

    private sealed record Rig(
        VStripsViewModel Vm,
        VStripsView View,
        Window Window,
        FakeLongPressScheduler Scheduler,
        List<(string Callsign, string Command)> Captured
    )
    {
        public void Press(Interactive target, Pointer pointer, Point inWindow, KeyModifiers modifiers = KeyModifiers.None)
        {
            var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            target.RaiseEvent(new PointerPressedEventArgs(target, pointer, Window, inWindow, 0, props, modifiers));
            Dispatcher.UIThread.RunJobs();
        }

        public void Move(Interactive target, Pointer pointer, Point inWindow)
        {
            var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
            target.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, target, pointer, Window, inWindow, 0, props, KeyModifiers.None));
            Dispatcher.UIThread.RunJobs();
        }

        public void PressWith(Interactive target, Pointer pointer, Point inWindow, RawInputModifiers buttons, PointerUpdateKind kind)
        {
            var props = new PointerPointProperties(buttons, kind);
            target.RaiseEvent(new PointerPressedEventArgs(target, pointer, Window, inWindow, 0, props, KeyModifiers.None));
            Dispatcher.UIThread.RunJobs();
        }

        public void ReleaseWith(
            Interactive target,
            Pointer pointer,
            Point inWindow,
            RawInputModifiers stillHeld,
            PointerUpdateKind kind,
            MouseButton button
        )
        {
            var props = new PointerPointProperties(stillHeld, kind);
            target.RaiseEvent(new PointerReleasedEventArgs(target, pointer, Window, inWindow, 0, props, KeyModifiers.None, button));
            Dispatcher.UIThread.RunJobs();
        }

        public void Magnify(Interactive target, Point inWindow, double delta)
        {
            var props = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other);
            var mouse = new Pointer(0, PointerType.Mouse, true);
            target.RaiseEvent(
                new PointerDeltaEventArgs(
                    InputElement.PointerTouchPadGestureMagnifyEvent,
                    target,
                    mouse,
                    Window,
                    inWindow,
                    0,
                    props,
                    KeyModifiers.None,
                    new Vector(delta, 0)
                )
            );
            Dispatcher.UIThread.RunJobs();
        }

        public void Hover(Interactive target, Pointer pointer, Point inWindow)
        {
            var props = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other);
            target.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, target, pointer, Window, inWindow, 0, props, KeyModifiers.None));
            Dispatcher.UIThread.RunJobs();
        }

        public void Release(Interactive target, Pointer pointer, Point inWindow)
        {
            var props = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
            target.RaiseEvent(new PointerReleasedEventArgs(target, pointer, Window, inWindow, 0, props, KeyModifiers.None, MouseButton.Left));
            Dispatcher.UIThread.RunJobs();
        }

        public void Close()
        {
            Window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Rig Boot()
    {
        (VStripsViewModel vm, List<(string Callsign, string Command)> captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window window, VStripsView view) = VStripsViewInteractionTests.BootView(vm);
        var scheduler = new FakeLongPressScheduler();
        view.UseLongPressScheduler(scheduler);
        return new Rig(vm, view, window, scheduler, captured);
    }

    private static Pointer Touch(int id) => new(id, PointerType.Touch, id == 1);

    /// <summary>A pen stroke on S1 with a palm landing on S2 during it; the pen lifts and the palm stays down.</summary>
    private static Pointer PenStrokeWithARestingPalm(Rig rig, FlightStripControl s1, FlightStripControl s2)
    {
        Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
        var pen = new Pointer(7, PointerType.Pen, true);
        rig.Press(StripHitTarget(s1), pen, at);
        rig.Move(StripHitTarget(s1), pen, new Point(at.X + 11, at.Y));
        Pointer palm = Touch(1);
        rig.Press(StripHitTarget(s2), palm, s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
        rig.Release(StripHitTarget(s1), pen, new Point(at.X + 11, at.Y));
        return palm;
    }

    /// <summary>A new finger on the strip lands alone: an 11 px move drags it, and Escape puts it back.</summary>
    private static void AssertTheNextFingerDrags(Rig rig, FlightStripControl strip, ContentPresenter source)
    {
        Pointer next = Touch(3);
        Point at = strip.TranslatePoint(new Point(60, 20), rig.Window)!.Value;
        rig.Press(StripHitTarget(strip), next, at);
        rig.Move(StripHitTarget(strip), next, new Point(at.X + 11, at.Y));
        Assert.False(source.IsVisible, "the next finger did not drag the strip once every held contact had lifted");
        rig.Window.DispatchKey(Key.Escape);
        Assert.True(source.IsVisible);
    }

    private static Pointer Mouse() => new(0, PointerType.Mouse, true);

    /// <summary>Counts the times the zoom-gesture flag turns false from here on (each one saves the zoom).</summary>
    private static ZoomGestureEnds CountZoomGestureEnds(Rig rig)
    {
        var ends = new ZoomGestureEnds();
        rig.Vm.PropertyChanged += (_, e) =>
        {
            if ((e.PropertyName == nameof(VStripsViewModel.IsZoomGestureActive)) && !rig.Vm.IsZoomGestureActive)
            {
                ends.Count++;
            }
        };
        return ends;
    }

    private sealed class ZoomGestureEnds
    {
        public int Count { get; set; }
    }

    /// <summary>Selects the strip with the given id, as a press on it would.</summary>
    private static void Select(Rig rig, string stripId)
    {
        rig.Vm.SelectedStrip = StripControl(rig.View, stripId).Tag as StripItemViewModel;
        Assert.Equal(stripId, rig.Vm.SelectedStrip?.Id);
    }

    /// <summary>The racks ScrollViewer at <paramref name="zoom"/>, laid out (1.5 overflows the rig window sideways).</summary>
    private static ScrollViewer Racks(Rig rig, double zoom)
    {
        rig.Vm.ZoomScale = zoom;
        rig.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        ScrollViewer racks = rig.View.FindControl<ScrollViewer>("RacksScrollViewer")!;
        Assert.True(racks.Extent.Width > racks.Viewport.Width + 100, "precondition: the racks do not overflow sideways");
        return racks;
    }

    /// <summary>The second rack of the seeded bay: empty space the rack menu belongs to.</summary>
    private static Border EmptyRack(Rig rig) =>
        rig.View.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is StripRackViewModel { RackIndex: 1 });

    /// <summary>A visual inside the strip (not in a text box), as a fingertip on the strip body would hit.</summary>
    private static Border StripHitTarget(FlightStripControl strip) =>
        strip.GetVisualDescendants().OfType<Border>().First(b => !StripPressGesture.IsInsideTextBox(b));

    /// <summary>The strip's first visible annotation text box.</summary>
    private static TextBox AnnotationBox(FlightStripControl strip) =>
        strip.GetVisualDescendants().OfType<TextBox>().First(t => t.Classes.Contains("annotation") && t.IsEffectivelyVisible);

    /// <summary>The text presenter inside the strip's annotation box: where a fingertip on the box's text lands.</summary>
    private static TextPresenter AnnotationText(FlightStripControl strip) =>
        AnnotationBox(strip).GetVisualDescendants().OfType<TextPresenter>().First();

    private static Point Centre(Visual visual, Window window) =>
        visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), window)!.Value;

    private static void WaitForCaptured(List<(string Callsign, string Command)> captured, int count)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (captured.Count < count)
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(2), $"dispatched {captured.Count} of {count} command(s)");
            System.Threading.Thread.Sleep(25);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static List<string?> Headers(MenuFlyout menu) => [.. menu.Items.OfType<MenuItem>().Select(i => i.Header as string)];

    private static FlightStripControl StripControl(VStripsView view, string stripId) =>
        view.GetVisualDescendants()
            .OfType<FlightStripControl>()
            .Single(c =>
                ((c.DataContext as StripItemViewModel)?.Id == stripId)
                && c.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)
            );
}
