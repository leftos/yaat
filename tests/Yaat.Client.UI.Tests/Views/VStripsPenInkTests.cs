using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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
            Assert.NotNull(layer.PendingStroke);
            rig.Vm.ReconcileItems([Strip("S1", sent)]);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(layer.PendingStroke);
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
            Assert.Null(InkLayer(s1).PendingStroke);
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
            Assert.NotNull(InkLayer(s1).PendingStroke);
            rig.Scheduler.Fire();

            Assert.NotNull(rig.View.LongPressMenu);
            Assert.Null(InkLayer(s1).PendingStroke);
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
            Assert.NotNull(InkLayer(s1).PendingStroke);
            pen.Capture(null);
            Dispatcher.UIThread.RunJobs();

            Assert.Null(InkLayer(s1).PendingStroke);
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
            Assert.Null(InkLayer(s1).PendingStroke);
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
            Assert.Null(InkLayer(s1).PendingStroke);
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
            Assert.Null(InkLayer(h1).PendingStroke);
            rig.Move(StripHitTarget(h1), pen, new Point(grey.X + 20, grey.Y), RawInputModifiers.LeftMouseButton);
            rig.Release(StripHitTarget(h1), pen, new Point(grey.X + 20, grey.Y));
            Assert.Empty(rig.Transport.Sent);
            Assert.Null(InkLayer(h1).PendingStroke);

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
            Assert.Null(InkLayer(s1).PendingStroke);
            rig.Release(StripHitTarget(s1), pen, at);

            Assert.Empty(rig.Transport.Sent);
            Assert.Null(InkLayer(s1).PendingStroke);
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
            Assert.Null(InkLayer(s1).PendingStroke);
            rig.Release(StripHitTarget(s1), mouse, at);

            Assert.Empty(rig.Transport.Sent);
            Assert.Null(InkLayer(s1).PendingStroke);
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
            Assert.Null(InkLayer(s1).PendingStroke);
            rig.Move(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y), RawInputModifiers.LeftMouseButton);
            Assert.True(source.IsVisible, "the pen's eraser end dragged the strip");
            Assert.Null(InkLayer(s1).PendingStroke);
            rig.Release(StripHitTarget(s1), pen, new Point(at.X + 20, at.Y));

            Assert.Empty(rig.Transport.Sent);
            Assert.Null(InkLayer(s1).PendingStroke);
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
            Assert.NotNull(layer.PendingStroke);

            rig.Window.Content = null;
            Dispatcher.UIThread.RunJobs();

            Assert.Null(layer.PendingStroke);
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
            Assert.NotNull(layer.PendingStroke);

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

            Assert.NotNull(layer.PendingStroke);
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

    // ── helpers ─────────────────────────────────────────────────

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

    private static StripInk Decode(byte[] payload)
    {
        StripInkDecodeResult result = StripInkCodec.Decode(payload);
        Assert.Null(result.Error);
        return result.Ink!;
    }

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
            return Task.FromResult(answer);
        }
    }
}
