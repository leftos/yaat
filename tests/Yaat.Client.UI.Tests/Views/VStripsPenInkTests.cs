using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.VStrips;
using Yaat.Sim.Simulation.Strips;
using StripItemType = Yaat.Client.Services.StripItemType;

namespace Yaat.Client.UI.Tests.Views;

// Pen ink capture in VStripsView, driven by hand-raised pen, touch and mouse pointer events over a strips view whose
// transport records every ink send: a pen stroke writes and never drags, a finger still drags, the long-press keeps
// its menu, and the stroke is dropped or refused with the notice above the strip.
public class VStripsPenInkTests
{
    [AvaloniaFact]
    public void PenStroke_OnAFullStrip_SendsOneStrokeInTheChosenColour_AndDragsNothing()
    {
        Rig rig = Boot();
        try
        {
            rig.Vm.InkColourIndex = 2;
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Canvas ghosts = rig.View.FindControl<Canvas>("DragGhostCanvas")!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y + 2), RawInputModifiers.LeftMouseButton);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 40, at.Y + 5), RawInputModifiers.LeftMouseButton);
            Assert.True(source.IsVisible, "the pen's stroke dragged the strip");
            Assert.Empty(ghosts.Children);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 40, at.Y + 5));

            (string stripId, byte[] sent) = Assert.Single(rig.Transport.Sent);
            Assert.Equal("S1", stripId);
            StripInkStroke stroke = Assert.Single(Decode(sent).Strokes);
            Assert.Equal(2, stroke.ColourIndex);
            Assert.True(stroke.Points.Count >= 2, $"the stroke kept {stroke.Points.Count} point(s)");
            Assert.True(source.IsVisible);
            Assert.Empty(ghosts.Children);

            // The live stroke stays drawn until the strip's ink changes from the server.
            StripInkLayer layer = InkLayer(s1);
            Assert.Single(layer.SentStrokes);
            rig.Vm.ReconcileItems([Strip("S1", sent)]);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.SentStrokes);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void PenTap_WithNoMove_SendsAOnePointStroke()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at);
            rig.Release(StripHitTarget(s1), pen, at);

            (string _, byte[] sent) = Assert.Single(rig.Transport.Sent);
            StripInkStroke stroke = Assert.Single(Decode(sent).Strokes);
            Assert.Single(stroke.Points);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void OneFinger_StillDragsAStrip()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var finger = new Pointer(1, PointerType.Touch, true);

            rig.Press(StripHitTarget(s1), finger, at);
            rig.Move(StripHitTarget(s1), finger, new Point(at.X + 11, at.Y), RawInputModifiers.LeftMouseButton);

            Assert.False(source.IsVisible, "an 11px finger move did not drag the strip");
            Assert.Null(InkLayer(s1).LiveStroke);
            rig.Window.DispatchKey(Key.Escape);
            Assert.True(source.IsVisible);
            Assert.Empty(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void PenHeldStill_OpensTheLongPressMenu_AndSendsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at);
            Assert.NotNull(InkLayer(s1).LiveStroke);
            rig.Scheduler.Fire();

            Assert.NotNull(rig.View.LongPressMenu);
            Assert.Null(InkLayer(s1).LiveStroke);
            rig.Release(StripHitTarget(s1), pen, at);
            Assert.Empty(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void PenOverAnnotationBox_Inks_ArmsTheLongPress_AndDoesNotFocusTheBox()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            TextBox box = AnnotationBox(s1);
            TextPresenter text = box.GetVisualDescendants().OfType<TextPresenter>().First();
            Point at = Centre(text, rig.Window);
            Pointer pen = Pen();

            rig.Press(text, pen, at);
            Assert.Equal(1, rig.Scheduler.ScheduleCount);
            rig.Move(text, pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            rig.Release(text, pen, new Point(at.X + 20, at.Y));

            Assert.False(box.IsFocused, "a pen stroke over the annotation box focused it");
            Assert.Single(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void FingerDuringAPenStroke_IsIgnored()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            ContentPresenter s2Source = s2.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Point fingerAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            var finger = new Pointer(1, PointerType.Touch, true);

            rig.Press(StripHitTarget(s1), pen, at);
            rig.Press(StripHitTarget(s2), finger, fingerAt);
            rig.Move(StripHitTarget(s2), finger, new Point(fingerAt.X + 11, fingerAt.Y), RawInputModifiers.LeftMouseButton);
            Assert.True(s2Source.IsVisible, "a finger landing during a pen stroke dragged its strip");
            Assert.Equal("S1", rig.Vm.SelectedStrip?.Id);

            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y));
            rig.Release(StripHitTarget(s2), finger, new Point(fingerAt.X + 11, fingerAt.Y));

            (string stripId, byte[] _) = Assert.Single(rig.Transport.Sent);
            Assert.Equal("S1", stripId);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void CaptureLostMidStroke_SendsNothing_AndClearsTheLiveStroke()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Border target = StripHitTarget(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            pen.Capture(target);

            rig.Press(target, pen, at);
            rig.Move(target, pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            Assert.NotNull(InkLayer(s1).LiveStroke);
            pen.Capture(null);
            Dispatcher.UIThread.RunJobs();

            Assert.Null(InkLayer(s1).LiveStroke);
            rig.Release(target, pen, new Point(at.X + 20, at.Y));
            Assert.Empty(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void StripAtTheStrokeCap_SendsNothing_AndShowsTheFullNotice()
    {
        StripInkStroke dot = new(0, 20, false, [new StripInkPoint(8, 8)], []);
        byte[] full = StripInkCodec.Encode(new StripInk([.. Enumerable.Repeat(dot, StripInk.MaxStrokes)]));
        Rig rig = Boot(s1Annotations: full);
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y));

            Assert.Empty(rig.Transport.Sent);
            Assert.Empty(InkLayer(s1).SentStrokes);
            Assert.True(rig.View.FindControl<Canvas>("InkNoticeCallout")!.IsVisible, "the full strip showed no notice");
            Assert.Equal(VStripsView.InkFullNotice, rig.View.FindControl<TextBlock>("InkNoticeText")!.Text);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void RefusedSend_ShowsTheServersText_AndClearsTheLiveStroke()
    {
        Rig rig = Boot(answer: new CommandResultDto(false, "No such strip"));
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y));

            Assert.Single(rig.Transport.Sent);
            Assert.Empty(InkLayer(s1).SentStrokes);
            Assert.True(rig.View.FindControl<Canvas>("InkNoticeCallout")!.IsVisible, "the refused stroke showed no notice");
            Assert.Equal("No such strip", rig.View.FindControl<TextBlock>("InkNoticeText")!.Text);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void HalfStrip_GreyHalfWritesNothing_CreamHalfWrites()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl h1 = StripControl(rig.View, "H1");
            Pointer pen = Pen();
            Point grey = h1.TranslatePoint(new Point(400, 30), rig.Window)!.Value;

            rig.Press(StripHitTarget(h1), pen, grey);
            Assert.Null(InkLayer(h1).LiveStroke);
            rig.Move(StripHitTarget(h1), pen, new Point(grey.X + 20, grey.Y), RawInputModifiers.LeftMouseButton);
            rig.Release(StripHitTarget(h1), pen, new Point(grey.X + 20, grey.Y));
            Assert.Empty(rig.Transport.Sent);
            Assert.Empty(InkLayer(h1).SentStrokes);

            Point cream = h1.TranslatePoint(new Point(100, 30), rig.Window)!.Value;
            rig.Press(StripHitTarget(h1), pen, cream);
            rig.Move(StripHitTarget(h1), pen, new Point(cream.X + 20, cream.Y), RawInputModifiers.LeftMouseButton);
            rig.Release(StripHitTarget(h1), pen, new Point(cream.X + 20, cream.Y));
            (string stripId, byte[] _) = Assert.Single(rig.Transport.Sent);
            Assert.Equal("H1", stripId);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void ShiftPenPress_OffsetsTheStrip_AndDrawsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at, KeyModifiers.Shift);
            WaitForCaptured(rig.Captured, 1);
            Assert.Null(InkLayer(s1).LiveStroke);
            rig.Release(StripHitTarget(s1), pen, at);

            Assert.Empty(rig.Transport.Sent);
            Assert.Empty(InkLayer(s1).SentStrokes);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void MousePress_DrawsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            var mouse = new Pointer(0, PointerType.Mouse, true);

            rig.Press(StripHitTarget(s1), mouse, at);
            Assert.Null(InkLayer(s1).LiveStroke);
            rig.Release(StripHitTarget(s1), mouse, at);

            Assert.Empty(rig.Transport.Sent);
            Assert.Empty(InkLayer(s1).SentStrokes);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void PenEraser_DrawsNothing_AndDragsNothing()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at, extra: RawInputModifiers.PenEraser);
            Assert.Null(InkLayer(s1).LiveStroke);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            Assert.True(source.IsVisible, "the pen's eraser end dragged the strip");
            Assert.Null(InkLayer(s1).LiveStroke);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y));

            Assert.Empty(rig.Transport.Sent);
            Assert.Empty(InkLayer(s1).SentStrokes);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void DetachingTheViewMidStroke_SendsNothing_AndClearsTheLiveStroke()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            StripInkLayer layer = InkLayer(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            Assert.NotNull(layer.LiveStroke);

            rig.Window.Content = null;
            Dispatcher.UIThread.RunJobs();

            Assert.Null(layer.LiveStroke);
            Assert.Empty(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    // A strip update that brings no new stroke (a field edit, an offset) keeps the sent stroke drawn until its echo.
    [AvaloniaFact]
    public void UnrelatedStripUpdate_AfterASend_KeepsTheLiveStroke()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            StripInkLayer layer = InkLayer(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y));
            Assert.Single(rig.Transport.Sent);
            Assert.Single(layer.SentStrokes);

            rig.Vm.ReconcileItems([
                new StripItemDto(
                    "S1",
                    "S1",
                    IsDisconnected: false,
                    StripItemType.DepartureStrip,
                    IsOffset: false,
                    FieldValues: ["S1", "EDITED", "B738/L"]
                ),
            ]);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(layer.SentStrokes);
        }
        finally
        {
            rig.Close();
        }
    }

    // A second stroke started before the first one's echo leaves the first drawn, and each echo clears only its own
    // stroke, matched by the stroke count it brings.
    [AvaloniaFact]
    public void TwoStrokesBeforeTheFirstEcho_EachStaysDrawnUntilItsOwnEcho()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            StripInkLayer layer = InkLayer(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            DrawStroke(rig, s1, pen, at);
            StripInkStroke first = Assert.Single(layer.SentStrokes);

            Point next = new(at.X + 60, at.Y);
            rig.Press(StripHitTarget(s1), pen, next);
            rig.Move(StripHitTarget(s1), pen, new Point(next.X + 20, next.Y), RawInputModifiers.LeftMouseButton);
            Assert.Same(first, Assert.Single(layer.SentStrokes));
            rig.Release(StripHitTarget(s1), pen, new Point(next.X + 20, next.Y));
            Assert.Equal(2, layer.SentStrokes.Count);
            StripInkStroke second = layer.SentStrokes[1];

            StripInkStroke echoed1 = Decode(rig.Transport.Sent[0].Stroke).Strokes[0];
            StripInkStroke echoed2 = Decode(rig.Transport.Sent[1].Stroke).Strokes[0];
            rig.Vm.ReconcileItems([Strip("S1", StripInkCodec.Encode(new StripInk([echoed1])))]);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(second, Assert.Single(layer.SentStrokes));

            rig.Vm.ReconcileItems([Strip("S1", StripInkCodec.Encode(new StripInk([echoed1, echoed2])))]);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.SentStrokes);
        }
        finally
        {
            rig.Close();
        }
    }

    // A refused stroke drops only its own drawing: a later stroke sent before the refusal stays drawn, and its echo
    // (one stroke fewer than it was sent against) still clears it.
    [AvaloniaFact]
    public void RefusedFirstStroke_DropsOnlyItself_TheSecondClearsOnItsEcho()
    {
        Rig rig = Boot();
        try
        {
            rig.Transport.Held = [];
            FlightStripControl s1 = StripControl(rig.View, "S1");
            StripInkLayer layer = InkLayer(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            DrawStroke(rig, s1, pen, at);
            StripInkStroke first = Assert.Single(layer.SentStrokes);
            DrawStroke(rig, s1, pen, new Point(at.X + 60, at.Y));
            Assert.Equal(2, layer.SentStrokes.Count);
            Assert.Same(first, layer.SentStrokes[0]);
            StripInkStroke second = layer.SentStrokes[1];

            rig.Transport.Held[0].SetResult(new CommandResultDto(false, "Ink stroke too long (512 points max)"));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(second, Assert.Single(layer.SentStrokes));
            rig.Transport.Held[1].SetResult(new CommandResultDto(true, null));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(second, Assert.Single(layer.SentStrokes));

            StripInkStroke echoed2 = Decode(rig.Transport.Sent[1].Stroke).Strokes[0];
            rig.Vm.ReconcileItems([Strip("S1", StripInkCodec.Encode(new StripInk([echoed2])))]);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.SentStrokes);
        }
        finally
        {
            rig.Close();
        }
    }

    // A printer-queue strip takes no ink, so a pen held in its annotation box is a finger's press there: no long-press.
    [AvaloniaFact]
    public void PenInAPrinterStripsTextBox_DoesNotArmTheLongPress()
    {
        Rig rig = Boot();
        try
        {
            rig.Vm.ReconcileItems([Strip("P1", null)]);
            rig.Vm.ReconcileFullState(
                new FlightStripsStateDto(
                    PrinterItems: ["P1"],
                    BayItems:
                    [
                        new StripBayContentsDto(
                            "bay-gnd",
                            [
                                ["S1", "S2", "H1"],
                                [],
                            ]
                        ),
                    ],
                    NewItemInPrinter: false,
                    NewItemInArrivalPrinter: false,
                    NewItemInBayId: null,
                    ItemMovedOrCreatedBySessionId: null,
                    AutoSortedRacks: []
                )
            );
            rig.Vm.Printer.IsOpen = true;
            VStripsViewInteractionTests.RealizeContainers(rig.View);
            FlightStripControl printed = rig
                .View.GetVisualDescendants()
                .OfType<FlightStripControl>()
                .Single(c =>
                    (c.DataContext is StripItemViewModel { Id: "P1" })
                    && !c.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)
                );
            TextPresenter text = AnnotationBox(printed).GetVisualDescendants().OfType<TextPresenter>().First();
            Point at = Centre(text, rig.Window);
            Pointer pen = Pen();

            rig.Press(text, pen, at);
            Assert.Equal(0, rig.Scheduler.ScheduleCount);
            rig.Release(text, pen, at);
            Assert.Empty(rig.Transport.Sent);

            // Control: the same pen hold in a bay strip's annotation box arms.
            TextPresenter bayText = AnnotationBox(StripControl(rig.View, "S1")).GetVisualDescendants().OfType<TextPresenter>().First();
            Point bayAt = Centre(bayText, rig.Window);
            rig.Press(bayText, pen, bayAt);
            Assert.Equal(1, rig.Scheduler.ScheduleCount);
            rig.Release(bayText, pen, bayAt);
        }
        finally
        {
            rig.Close();
        }
    }

    // A pen whose moves never report the held button still writes: only a stroke whose earlier moves reported the
    // button ends when a move stops reporting it.
    [AvaloniaFact]
    public void PenStroke_MovesWithoutLeftButtonFlag_StillSendsTheStroke()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y + 2), RawInputModifiers.None);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 40, at.Y + 5), RawInputModifiers.None);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 40, at.Y + 5));

            (string stripId, byte[] sent) = Assert.Single(rig.Transport.Sent);
            Assert.Equal("S1", stripId);
            StripInkStroke stroke = Assert.Single(Decode(sent).Strokes);
            Assert.True(stroke.Points.Count >= 2, $"the stroke kept {stroke.Points.Count} point(s)");
        }
        finally
        {
            rig.Close();
        }
    }

    // A stroke whose moves reported the held button and then one that does not lost its lift elsewhere: it is dropped.
    [AvaloniaFact]
    public void PenStroke_HeldFlagThenButtonlessMove_DropsTheStroke()
    {
        Rig rig = Boot();
        try
        {
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();

            rig.Press(StripHitTarget(s1), pen, at);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y + 2), RawInputModifiers.LeftMouseButton);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 30, at.Y + 3), RawInputModifiers.LeftMouseButton);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 40, at.Y + 5), RawInputModifiers.None);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 40, at.Y + 5));

            Assert.Empty(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    // A stroke cleared early by another controller's stroke (it brought the count the first was sent against) and then
    // refused leaves a stroke sent after that clear alone: it never counted the refused one, so it stays drawn until
    // its own echo.
    [AvaloniaFact]
    public void RefusedStroke_AfterAnEarlyClear_LeavesTheNextStrokeDrawnUntilItsOwnEcho()
    {
        Rig rig = Boot();
        try
        {
            rig.Transport.Held = [];
            FlightStripControl s1 = StripControl(rig.View, "S1");
            StripInkLayer layer = InkLayer(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            DrawStroke(rig, s1, pen, at);
            StripInkStroke other = new(0, 20, false, [new StripInkPoint(8, 8)], []);
            rig.Vm.ReconcileItems([Strip("S1", StripInkCodec.Encode(new StripInk([other])))]);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.SentStrokes);

            DrawStroke(rig, s1, pen, new Point(at.X + 60, at.Y));
            StripInkStroke second = Assert.Single(layer.SentStrokes);
            rig.Transport.Held[0].SetResult(new CommandResultDto(false, "Ink stroke too long (512 points max)"));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(second, Assert.Single(layer.SentStrokes));
            rig.Transport.Held[1].SetResult(new CommandResultDto(true, null));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(second, Assert.Single(layer.SentStrokes));

            StripInkStroke echoed2 = Decode(rig.Transport.Sent[1].Stroke).Strokes[0];
            rig.Vm.ReconcileItems([Strip("S1", StripInkCodec.Encode(new StripInk([other, echoed2])))]);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.SentStrokes);
        }
        finally
        {
            rig.Close();
        }
    }

    // A later stroke's echo landing before an earlier stroke's refusal clears the earlier one by count; the refusal then
    // lowers the later stroke's expected count to the one already in, so it clears too.
    [AvaloniaFact]
    public void EchoBeforeRefusal_TheRefusalClearsTheLaterStroke()
    {
        Rig rig = Boot();
        try
        {
            rig.Transport.Held = [];
            FlightStripControl s1 = StripControl(rig.View, "S1");
            StripInkLayer layer = InkLayer(s1);
            Point at = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            DrawStroke(rig, s1, pen, at);
            DrawStroke(rig, s1, pen, new Point(at.X + 60, at.Y));
            Assert.Equal(2, layer.SentStrokes.Count);
            StripInkStroke second = layer.SentStrokes[1];

            StripInkStroke echoed2 = Decode(rig.Transport.Sent[1].Stroke).Strokes[0];
            rig.Vm.ReconcileItems([Strip("S1", StripInkCodec.Encode(new StripInk([echoed2])))]);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(second, Assert.Single(layer.SentStrokes));

            rig.Transport.Held[0].SetResult(new CommandResultDto(false, "Ink stroke too long (512 points max)"));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.SentStrokes);
            Assert.Equal(0, rig.View.PendingInkStripCountForTests);
        }
        finally
        {
            rig.Close();
        }
    }

    // The strip's ink count going down (a snapshot restore or a session clear wiped it) can bring no echo: the stroke
    // in flight stops being drawn, the strip stops being watched, and a later answer or ink change draws nothing.
    [AvaloniaFact]
    public void InkCountGoesDown_WithAStrokeInFlight_DropsItAndStopsWatchingTheStrip()
    {
        StripInkStroke dot = new(0, 20, false, [new StripInkPoint(8, 8)], []);
        Rig rig = Boot(s1Annotations: StripInkCodec.Encode(new StripInk([dot])));
        try
        {
            rig.Transport.Held = [];
            FlightStripControl s1 = StripControl(rig.View, "S1");
            StripInkLayer layer = InkLayer(s1);
            DrawStroke(rig, s1, Pen(), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            Assert.Single(layer.SentStrokes);
            Assert.Equal(1, rig.View.PendingInkStripCountForTests);

            rig.Vm.ReconcileItems([Strip("S1", null)]);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.SentStrokes);
            Assert.Equal(0, rig.View.PendingInkStripCountForTests);

            rig.Transport.Held[0].SetResult(new CommandResultDto(true, null));
            Dispatcher.UIThread.RunJobs();
            rig.Vm.ReconcileItems([Strip("S1", StripInkCodec.Encode(new StripInk([dot])))]);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.SentStrokes);
            Assert.Equal(0, rig.View.PendingInkStripCountForTests);
        }
        finally
        {
            rig.Close();
        }
    }

    // The view leaving the tree drops every stroke awaiting its echo and stops watching its strip.
    [AvaloniaFact]
    public void DetachingTheView_WithAStrokeAwaitingItsEcho_DropsIt()
    {
        Rig rig = Boot();
        try
        {
            rig.Transport.Held = [];
            FlightStripControl s1 = StripControl(rig.View, "S1");
            StripInkLayer layer = InkLayer(s1);
            DrawStroke(rig, s1, Pen(), s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value);
            Assert.Single(layer.SentStrokes);

            rig.Window.Content = null;
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(layer.SentStrokes);
            Assert.Equal(0, rig.View.PendingInkStripCountForTests);
        }
        finally
        {
            rig.Close();
        }
    }

    // A palm resting during a pen stroke that drifts on empty rack space is held and never pans the racks; a finger
    // landing on a strip once the pen lifts is held beside it. The palm's lift goes through the view, and once the
    // finger lifts too nothing is left held: the next pen stroke is sent and the next finger lands alone.
    [AvaloniaFact]
    public void PalmDriftingDuringAStroke_ThenAFingerOnAStrip_BothLift_PenAndFingerWorkAgain()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            Border rack1 = EmptyRack(rig);
            Point penAt = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            rig.Press(StripHitTarget(s1), pen, penAt);
            rig.Move(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y), RawInputModifiers.LeftMouseButton);

            Point palmAt = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value;
            var palm = new Pointer(1, PointerType.Touch, true);
            palm.Capture(rack1);
            Vector before = racks.Offset;
            rig.Press(rack1, palm, palmAt);
            for (int dx = 4; dx <= 24; dx += 4)
            {
                rig.Move(rack1, palm, new Point(palmAt.X - dx, palmAt.Y), RawInputModifiers.LeftMouseButton);
            }
            Assert.Equal(before, racks.Offset);
            Assert.Same(rack1, palm.Captured);
            rig.Release(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y));
            Assert.Single(rig.Transport.Sent);

            var finger = new Pointer(2, PointerType.Touch, false);
            Point fingerAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s2), finger, fingerAt);
            rig.Release(rack1, palm, new Point(palmAt.X - 24, palmAt.Y));
            rig.Release(StripHitTarget(s2), finger, fingerAt);

            DrawStroke(rig, s1, pen, new Point(penAt.X + 60, penAt.Y));
            Assert.Equal(2, rig.Transport.Sent.Count);
            ContentPresenter source = s1.FindAncestorOfType<ContentPresenter>()!;
            var next = new Pointer(3, PointerType.Touch, false);
            Point nextAt = s1.TranslatePoint(new Point(60, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s1), next, nextAt);
            rig.Move(StripHitTarget(s1), next, new Point(nextAt.X + 11, nextAt.Y), RawInputModifiers.LeftMouseButton);
            Assert.False(source.IsVisible, "a finger landing once the palm and the held finger lifted did not drag the strip");
            rig.Window.DispatchKey(Key.Escape);
        }
        finally
        {
            rig.Close();
        }
    }

    [AvaloniaFact]
    public void PalmDriftingOnEmptyRackDuringAStroke_LeavesTheRacksUnscrolled()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Border rack1 = EmptyRack(rig);
            Point penAt = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            rig.Press(StripHitTarget(s1), pen, penAt);
            rig.Move(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y), RawInputModifiers.LeftMouseButton);
            Vector before = racks.Offset;

            Point palmAt = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value;
            var palm = new Pointer(1, PointerType.Touch, true);
            palm.Capture(rack1);
            rig.Press(rack1, palm, palmAt);
            rig.Move(rack1, palm, new Point(palmAt.X - 4, palmAt.Y), RawInputModifiers.LeftMouseButton);
            rig.Move(rack1, palm, new Point(palmAt.X - 8, palmAt.Y), RawInputModifiers.LeftMouseButton);

            Assert.Equal(before, racks.Offset);
            rig.Release(rack1, palm, new Point(palmAt.X - 8, palmAt.Y));
            rig.Release(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y));
            Assert.Single(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    // A palm already resting on empty rack space when a pen stroke starts is held from then on: its drift no longer pans
    // the racks.
    [AvaloniaFact]
    public void PalmRestingBeforeAStroke_DriftingOnEmptyRack_LeavesTheRacksUnscrolled()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Border rack1 = EmptyRack(rig);
            Point palmAt = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value;
            var palm = new Pointer(1, PointerType.Touch, true);
            palm.Capture(rack1);
            rig.Press(rack1, palm, palmAt);
            Point penAt = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            rig.Press(StripHitTarget(s1), pen, penAt);
            rig.Move(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y), RawInputModifiers.LeftMouseButton);
            Vector before = racks.Offset;

            MoveWhereCaptured(rig, palm, rack1, new Point(palmAt.X - 4, palmAt.Y));
            MoveWhereCaptured(rig, palm, rack1, new Point(palmAt.X - 8, palmAt.Y));

            Assert.Equal(before, racks.Offset);
            ReleaseWhereCaptured(rig, palm, rack1, new Point(palmAt.X - 8, palmAt.Y));
            rig.Release(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y));
            Assert.Single(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    // A palm already scrolling the racks stops scrolling them when a pen stroke starts. It stays held: a finger landing
    // beside it drags nothing, and once both lift the next stroke and the next finger work.
    [AvaloniaFact]
    public void PalmAlreadyScrolling_WhenAStrokeStarts_StopsScrolling()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            FlightStripControl s1 = StripControl(rig.View, "S1");
            FlightStripControl s2 = StripControl(rig.View, "S2");
            Border rack1 = EmptyRack(rig);
            Point palmAt = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), rig.Window)!.Value;
            var palm = new Pointer(1, PointerType.Touch, true);
            palm.Capture(rack1);
            rig.Press(rack1, palm, palmAt);
            for (int dx = 4; dx <= 24; dx += 4)
            {
                MoveWhereCaptured(rig, palm, rack1, new Point(palmAt.X - dx, palmAt.Y));
            }
            Assert.True(racks.Offset.X > 0, "precondition: the palm's pan did not scroll the racks");

            Point penAt = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            rig.Press(StripHitTarget(s1), pen, penAt);
            rig.Move(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y), RawInputModifiers.LeftMouseButton);
            Assert.Same(rig.View, palm.Captured);
            Vector before = racks.Offset;
            for (int dx = 28; dx <= 48; dx += 4)
            {
                MoveWhereCaptured(rig, palm, rack1, new Point(palmAt.X - dx, palmAt.Y));
            }
            Assert.Equal(before, racks.Offset);
            rig.Release(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y));
            Assert.Single(rig.Transport.Sent);

            ContentPresenter source = s2.FindAncestorOfType<ContentPresenter>()!;
            var finger = new Pointer(2, PointerType.Touch, false);
            Point fingerAt = s2.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s2), finger, fingerAt);
            rig.Move(StripHitTarget(s2), finger, new Point(fingerAt.X + 11, fingerAt.Y), RawInputModifiers.LeftMouseButton);
            Assert.True(source.IsVisible, "a finger landing beside the held palm dragged its strip");
            ReleaseWhereCaptured(rig, palm, rack1, new Point(palmAt.X - 48, palmAt.Y));
            rig.Release(StripHitTarget(s2), finger, fingerAt);

            DrawStroke(rig, s1, pen, new Point(penAt.X + 60, penAt.Y));
            Assert.Equal(2, rig.Transport.Sent.Count);
            var next = new Pointer(3, PointerType.Touch, false);
            Point nextAt = s2.TranslatePoint(new Point(60, 20), rig.Window)!.Value;
            rig.Press(StripHitTarget(s2), next, nextAt);
            rig.Move(StripHitTarget(s2), next, new Point(nextAt.X + 11, nextAt.Y), RawInputModifiers.LeftMouseButton);
            Assert.False(source.IsVisible, "a finger landing once the palm lifted did not drag the strip");
            rig.Window.DispatchKey(Key.Escape);
        }
        finally
        {
            rig.Close();
        }
    }

    // A palm on the racks' scrollbar thumb during a pen stroke does not drag the racks.
    [AvaloniaFact]
    public void PalmOnTheScrollbarThumbDuringAStroke_LeavesTheRacksUnscrolled()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            FlightStripControl s1 = StripControl(rig.View, "S1");
            Point penAt = s1.TranslatePoint(new Point(30, 20), rig.Window)!.Value;
            Pointer pen = Pen();
            rig.Press(StripHitTarget(s1), pen, penAt);
            rig.Move(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y), RawInputModifiers.LeftMouseButton);
            Vector before = racks.Offset;

            DragTheThumbRight(rig, racks);

            Assert.Equal(before, racks.Offset);
            rig.Release(StripHitTarget(s1), pen, new Point(penAt.X + 20, penAt.Y));
            Assert.Single(rig.Transport.Sent);
        }
        finally
        {
            rig.Close();
        }
    }

    // The control for the thumb test above: with no pen, the same drag scrolls the racks.
    [AvaloniaFact]
    public void FingerOnTheScrollbarThumb_WithNoPen_ScrollsTheRacks()
    {
        Rig rig = Boot();
        try
        {
            ScrollViewer racks = Racks(rig, zoom: 1.5);
            double before = racks.Offset.X;

            DragTheThumbRight(rig, racks);

            Assert.True(racks.Offset.X > before, "the thumb drag did not scroll the racks");
        }
        finally
        {
            rig.Close();
        }
    }

    // ── helpers ─────────────────────────────────────────────────

    // A captured pointer's events go to its capture, as TouchDevice routes them; otherwise to the element under it.
    private static void MoveWhereCaptured(Rig rig, Pointer pointer, Interactive under, Point inWindow) =>
        rig.Move((pointer.Captured as Interactive) ?? under, pointer, inWindow, RawInputModifiers.LeftMouseButton);

    private static void ReleaseWhereCaptured(Rig rig, Pointer pointer, Interactive under, Point inWindow) =>
        rig.Release((pointer.Captured as Interactive) ?? under, pointer, inWindow);

    // One touch on the thumb of the racks' own horizontal scrollbar: a press, a 40 px move right, and the lift.
    private static void DragTheThumbRight(Rig rig, ScrollViewer racks)
    {
        ScrollBar bar = racks
            .GetVisualDescendants()
            .OfType<ScrollBar>()
            .Single(b => (b.TemplatedParent == racks) && (b.Orientation == Orientation.Horizontal));
        Thumb thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        Point at = Centre(thumb, rig.Window);
        var touch = new Pointer(1, PointerType.Touch, true);
        touch.Capture(thumb);
        rig.Press(thumb, touch, at);
        MoveWhereCaptured(rig, touch, thumb, new Point(at.X + 20, at.Y));
        MoveWhereCaptured(rig, touch, thumb, new Point(at.X + 40, at.Y));
        ReleaseWhereCaptured(rig, touch, thumb, new Point(at.X + 40, at.Y));
    }

    private sealed record Rig(
        VStripsViewModel Vm,
        VStripsView View,
        Window Window,
        FakeLongPressScheduler Scheduler,
        InkTransport Transport,
        List<(string Callsign, string Command)> Captured
    )
    {
        public void Press(
            Interactive target,
            Pointer pointer,
            Point inWindow,
            KeyModifiers modifiers = KeyModifiers.None,
            RawInputModifiers extra = RawInputModifiers.None
        )
        {
            var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton | extra, PointerUpdateKind.LeftButtonPressed);
            target.RaiseEvent(new PointerPressedEventArgs(target, pointer, Window, inWindow, 0, props, modifiers));
            Dispatcher.UIThread.RunJobs();
        }

        public void Move(Interactive target, Pointer pointer, Point inWindow, RawInputModifiers buttons)
        {
            var props = new PointerPointProperties(buttons, PointerUpdateKind.Other);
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

    // Rack 0 of the ground bay holds two full strips and a left half strip; S1 carries the given ink.
    private static Rig Boot(CommandResultDto? answer = null, byte[]? s1Annotations = null)
    {
        var transport = new InkTransport(answer ?? new CommandResultDto(true, null));
        var captured = new List<(string Callsign, string Command)>();
        var vm = new VStripsViewModel(
            transport,
            sendCommand: (cs, cmd, _) =>
            {
                captured.Add((cs, cmd));
                return Task.CompletedTask;
            },
            getUserInitials: null
        );
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        vm.ReconcileItems([
            Strip("S1", s1Annotations),
            Strip("S2", null),
            new StripItemDto("H1", AircraftId: null, IsDisconnected: false, StripItemType.HalfStripLeft, IsOffset: false, FieldValues: ["H1"]),
        ]);
        vm.ReconcileFullState(
            new FlightStripsStateDto(
                PrinterItems: [],
                BayItems:
                [
                    new StripBayContentsDto(
                        "bay-gnd",
                        [
                            ["S1", "S2", "H1"],
                            [],
                        ]
                    ),
                ],
                NewItemInPrinter: false,
                NewItemInArrivalPrinter: false,
                NewItemInBayId: null,
                ItemMovedOrCreatedBySessionId: null,
                AutoSortedRacks: []
            )
        );
        vm.SetConnected(true);
        (Window window, VStripsView view) = VStripsViewInteractionTests.BootView(vm);
        var scheduler = new FakeLongPressScheduler();
        view.UseLongPressScheduler(scheduler);
        return new Rig(vm, view, window, scheduler, transport, captured);
    }

    private static StripItemDto Strip(string id, byte[]? annotations) =>
        new(id, id, IsDisconnected: false, StripItemType.DepartureStrip, IsOffset: false, FieldValues: [id, "", "B738/L"], Annotations: annotations);

    private static Pointer Pen() => new(7, PointerType.Pen, true);

    // One pen stroke on the strip's body: a press, a 20 px move holding the tip, and the lift.
    private static void DrawStroke(Rig rig, FlightStripControl strip, Pointer pen, Point at)
    {
        rig.Press(StripHitTarget(strip), pen, at);
        rig.Move(StripHitTarget(strip), pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
        rig.Release(StripHitTarget(strip), pen, new Point(at.X + 20, at.Y));
    }

    private static StripInk Decode(byte[] payload)
    {
        StripInkDecodeResult result = StripInkCodec.Decode(payload);
        Assert.Null(result.Error);
        return result.Ink!;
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

    /// <summary>The second rack of the seeded bay: empty rack space.</summary>
    private static Border EmptyRack(Rig rig) =>
        rig.View.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is StripRackViewModel { RackIndex: 1 });

    private static StripInkLayer InkLayer(FlightStripControl strip) => strip.GetVisualDescendants().OfType<StripInkLayer>().Single();

    /// <summary>A visual inside the strip (not in a text box), as a pen tip on the strip body would hit.</summary>
    private static Border StripHitTarget(FlightStripControl strip) =>
        strip.GetVisualDescendants().OfType<Border>().First(b => !StripPressGesture.IsInsideTextBox(b));

    private static TextBox AnnotationBox(FlightStripControl strip) =>
        strip.GetVisualDescendants().OfType<TextBox>().First(t => t.Classes.Contains("annotation") && t.IsEffectivelyVisible);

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

    private static FlightStripControl StripControl(VStripsView view, string stripId) =>
        view.GetVisualDescendants()
            .OfType<FlightStripControl>()
            .Single(c =>
                ((c.DataContext as StripItemViewModel)?.Id == stripId)
                && c.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)
            );

    // A strips transport whose only live call is the ink send: it records each stroke and answers with one result.
    private sealed class InkTransport(CommandResultDto answer) : IStripsTransport
    {
        public List<(string StripId, byte[] Stroke)> Sent { get; } = [];

        // When set, each send waits for its own answer here, in send order, instead of the fixed one.
        public List<TaskCompletionSource<CommandResultDto>>? Held { get; set; }

        public bool IsConnected => true;

        public event Action? Connected
        {
            add { }
            remove { }
        }

        public event Action<Exception?>? Closed
        {
            add { }
            remove { }
        }

        public event Action<Exception?>? Reconnecting
        {
            add { }
            remove { }
        }

        public event Action<string?>? Reconnected
        {
            add { }
            remove { }
        }

        public event Action<FlightStripsConfigDto?>? StripsConfigChanged
        {
            add { }
            remove { }
        }

        public event Action<FlightStripsStateDto>? FlightStripsStateChanged
        {
            add { }
            remove { }
        }

        public event Action<List<StripItemDto>>? StripItemsChanged
        {
            add { }
            remove { }
        }

        public event Action<IReadOnlyList<string>>? MetarsChanged
        {
            add { }
            remove { }
        }

        public Task<List<AccessibleFacilityDto>> GetAccessibleFacilitiesAsync() => Task.FromResult(new List<AccessibleFacilityDto>());

        public Task<FlightStripsConfigDto?> GetFlightStripsConfigForFacilityAsync(string facilityId) => Task.FromResult<FlightStripsConfigDto?>(null);

        public Task<CommandResultDto> RequestFlightStripForAircraftAsync(string callsign) => Task.FromResult(new CommandResultDto(true, null));

        public Task<CommandResultDto> SendStripInkAsync(string stripId, byte[] stroke)
        {
            Sent.Add((stripId, stroke));
            if (Held is null)
            {
                return Task.FromResult(answer);
            }

            var reply = new TaskCompletionSource<CommandResultDto>();
            Held.Add(reply);
            return reply.Task;
        }
    }
}
