using Avalonia;
using Xunit;
using Yaat.Client.Views.VStrips;

namespace Yaat.Client.UI.Tests.Views;

// The pure two-finger tracker behind the vStrips pan and pinch: the second
// contact engages it, the midpoint and the distance ratio drive it, a third
// finger is ignored, one lift ends it until every finger is up, and a contact
// held while a pen or mouse owned the press never forms it.
public class TwoFingerGestureTests
{
    [Fact]
    public void FirstContact_IsSolo_SecondEngages()
    {
        var gesture = new TwoFingerGesture();

        Assert.Equal(TwoFingerContact.Solo, gesture.Down(1, new Point(0, 0)));
        Assert.False(gesture.IsEngaged);
        Assert.False(gesture.Owns(1));
        Assert.Equal(TwoFingerContact.Engaged, gesture.Down(2, new Point(40, 0)));
        Assert.True(gesture.IsEngaged);
        Assert.True(gesture.IsActive);
        Assert.True(gesture.Owns(1));
        Assert.True(gesture.Owns(2));
    }

    [Fact]
    public void SoloMove_ReportsNoStep()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));

        Assert.Null(gesture.Move(1, new Point(30, 0)));
    }

    [Fact]
    public void BothFingersMoveTogether_PanByTheMidpointAtScaleOne()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));
        gesture.Down(2, new Point(40, 0));

        TwoFingerStep? first = gesture.Move(1, new Point(10, 20));
        TwoFingerStep? second = gesture.Move(2, new Point(50, 20));

        Assert.Equal(new TwoFingerStep(new Point(20, 0), new Point(25, 10), Math.Sqrt(900 + 400) / 40), first);
        Assert.NotNull(second);
        Assert.Equal(new Point(25, 10), second.Value.PreviousMidpoint);
        Assert.Equal(new Point(30, 20), second.Value.Midpoint);
        Assert.Equal(1.0, second.Value.Scale, 9);
    }

    [Fact]
    public void Pinch_ScaleIsTheDistanceRatioToTheSecondContact()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(100, 100));
        gesture.Down(2, new Point(140, 100));

        TwoFingerStep? apart = gesture.Move(2, new Point(180, 100));
        TwoFingerStep? closer = gesture.Move(1, new Point(160, 100));

        Assert.Equal(2.0, apart!.Value.Scale, 9);
        Assert.Equal(new Point(140, 100), apart.Value.Midpoint);
        Assert.Equal(0.5, closer!.Value.Scale, 9);
        Assert.Equal(new Point(170, 100), closer.Value.Midpoint);
    }

    [Fact]
    public void SoloMoves_SetTheBaselineTheSecondContactStartsFrom()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));
        gesture.Move(1, new Point(10, 0));
        gesture.Down(2, new Point(30, 0));

        TwoFingerStep? step = gesture.Move(2, new Point(50, 0));

        Assert.Equal(2.0, step!.Value.Scale, 9);
        Assert.Equal(new Point(20, 0), step.Value.PreviousMidpoint);
    }

    [Fact]
    public void ThirdFinger_IsAbsorbedAndItsMovesIgnored()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));
        gesture.Down(2, new Point(40, 0));

        Assert.Equal(TwoFingerContact.Absorbed, gesture.Down(3, new Point(80, 0)));
        Assert.True(gesture.Owns(3));
        Assert.Null(gesture.Move(3, new Point(200, 0)));
        Assert.Equal(1.0, gesture.Move(2, new Point(40, 0))!.Value.Scale, 9);
        gesture.Up(3);
        Assert.True(gesture.IsActive);
    }

    [Fact]
    public void OneLift_EndsTheGesture_TheOtherFingerStaysOwnedUntilAllLift()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));
        gesture.Down(2, new Point(40, 0));

        gesture.Up(1);

        Assert.False(gesture.IsActive);
        Assert.True(gesture.IsEngaged);
        Assert.True(gesture.Owns(2));
        Assert.Null(gesture.Move(2, new Point(90, 0)));
        Assert.Equal(TwoFingerContact.Absorbed, gesture.Down(3, new Point(10, 0)));
        gesture.Up(2);
        Assert.True(gesture.IsEngaged);
        gesture.Up(3);
        Assert.False(gesture.IsEngaged);
        Assert.False(gesture.Owns(2));
        Assert.Equal(TwoFingerContact.Solo, gesture.Down(4, new Point(0, 0)));
    }

    // A finger whose moves went to the racks' scroll gesture has a stale
    // position: its first move after the takeover rebases the gesture, so
    // neither the scale nor the midpoint jumps.
    [Fact]
    public void StaleFinger_FirstMoveRebases_WithoutAJump()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));
        gesture.MarkStale(1);
        gesture.Down(2, new Point(40, 0));
        Assert.Equal(2.0, gesture.Move(2, new Point(80, 0))!.Value.Scale, 9);

        Assert.Null(gesture.Move(1, new Point(60, 0)));

        TwoFingerStep? step = gesture.Move(2, new Point(100, 0));
        Assert.Equal(new Point(70, 0), step!.Value.PreviousMidpoint);
        Assert.Equal(new Point(80, 0), step.Value.Midpoint);
        Assert.Equal(2.0 * 40 / 20, step.Value.Scale, 9);
    }

    // A held contact (a palm under a pen) is no contact of the gesture: the next finger is held beside it instead of
    // engaging a pan or pinch about it.
    [Fact]
    public void HeldContact_NextFingerIsAbsorbedAndHeld_NeverEngages()
    {
        var gesture = new TwoFingerGesture();
        gesture.Hold(1);

        Assert.True(gesture.IsHeld(1));
        Assert.True(gesture.Absorbs(1));
        Assert.False(gesture.Owns(1));
        Assert.Equal(TwoFingerContact.Absorbed, gesture.Down(2, new Point(40, 0)));
        Assert.True(gesture.IsHeld(2));
        Assert.False(gesture.IsEngaged);
        Assert.False(gesture.IsActive);
        Assert.Null(gesture.Move(2, new Point(90, 0)));
    }

    // The held set stays while any of it is down: the first held contact lifting leaves the next finger held, and a
    // finger landing then is held too.
    [Fact]
    public void HeldContactLifts_WhileAnotherIsHeld_NewFingersStayHeld()
    {
        var gesture = new TwoFingerGesture();
        gesture.Hold(1);
        gesture.Down(2, new Point(40, 0));

        gesture.Up(1);

        Assert.False(gesture.IsHeld(1));
        Assert.True(gesture.IsHeld(2));
        Assert.Null(gesture.Move(2, new Point(90, 0)));
        Assert.Equal(TwoFingerContact.Absorbed, gesture.Down(3, new Point(10, 0)));
        Assert.False(gesture.IsEngaged);
    }

    // Once every held contact has lifted the next finger lands solo, and a second one engages as usual.
    [Fact]
    public void EveryHeldContactLifts_NextFingerIsSolo()
    {
        var gesture = new TwoFingerGesture();
        gesture.Hold(1);
        gesture.Down(2, new Point(40, 0));
        gesture.Up(1);
        gesture.Up(2);

        Assert.False(gesture.Absorbs(2));
        Assert.Equal(TwoFingerContact.Solo, gesture.Down(3, new Point(0, 0)));
        Assert.Equal(TwoFingerContact.Engaged, gesture.Down(4, new Point(40, 0)));
    }

    // A reset (the view left the tree) forgets held contacts too.
    [Fact]
    public void Reset_ForgetsHeldContacts()
    {
        var gesture = new TwoFingerGesture();
        gesture.Hold(1);

        gesture.Reset();

        Assert.False(gesture.IsHeld(1));
        Assert.Equal(TwoFingerContact.Solo, gesture.Down(2, new Point(0, 0)));
    }

    // A lone finger still down when a pen stroke starts becomes a held contact until it lifts.
    [Fact]
    public void HoldSolo_OfTheLoneFinger_HoldsItUntilItLifts()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));

        Assert.True(gesture.HoldSolo(1));

        Assert.True(gesture.IsHeld(1));
        Assert.True(gesture.Absorbs(1));
        Assert.Null(gesture.Move(1, new Point(30, 0)));
        Assert.Equal(TwoFingerContact.Absorbed, gesture.Down(2, new Point(40, 0)));
        Assert.False(gesture.IsEngaged);
        gesture.Up(1);
        gesture.Up(2);
        Assert.Equal(TwoFingerContact.Solo, gesture.Down(3, new Point(0, 0)));
    }

    [Fact]
    public void HoldSolo_OfAPointerNotDown_ChangesNothing()
    {
        var gesture = new TwoFingerGesture();

        Assert.False(gesture.HoldSolo(1));

        Assert.False(gesture.IsHeld(1));
        Assert.Equal(TwoFingerContact.Solo, gesture.Down(2, new Point(0, 0)));
    }

    [Fact]
    public void HoldSolo_WhileEngaged_ChangesNothing()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));
        gesture.Down(2, new Point(40, 0));

        Assert.False(gesture.HoldSolo(1));

        Assert.True(gesture.Owns(1));
        Assert.False(gesture.IsHeld(1));
    }

    [Fact]
    public void SoloLift_ThenNewFinger_IsSoloAgain()
    {
        var gesture = new TwoFingerGesture();
        gesture.Down(1, new Point(0, 0));
        gesture.Up(1);

        Assert.Equal(TwoFingerContact.Solo, gesture.Down(2, new Point(40, 0)));
        Assert.False(gesture.IsEngaged);
    }
}
