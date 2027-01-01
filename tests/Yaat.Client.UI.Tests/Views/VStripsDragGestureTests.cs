using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.VStrips;

namespace Yaat.Client.UI.Tests.Views;

// End-to-end coverage of the pointer-capture strip drag in VStripsView,
// driven through the real headless mouse device (window.MouseDown/Move/Up).
// The device path is required: hand-raised PointerPressed/Released routed
// events do not reproduce pointer-capture semantics, and the drag promotes,
// captures, and completes entirely from captured pointer events.
//
// Every test closes its window in a finally so a leaked pointer capture
// can't bleed into another test's input.
public class VStripsDragGestureTests
{
    [AvaloniaFact]
    public void DragStrip_CrossRack_EmitsMoveAndOptimisticallyRelocates()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            Border rack1 = RackBorder((VStripsView)view, rackIndex: 1);
            // Near the visual bottom of the empty rack — empty racks resolve
            // to insertion index 0 regardless of position.
            Point target = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), window)!.Value;

            window.MouseDrag(start, target);
            WaitForCaptured(captured, 1);

            (string Callsign, string Command) entry = Assert.Single(captured);
            // Wire is slash-compound 1-based: rack 1 → "2", index 0 → "1".
            Assert.Equal("STRIP S1 FAC1/GROUND/2/1", entry.Command);
            // Optimistic move relocated the strip before any server echo.
            Assert.DoesNotContain(vm.Bays[0].Racks[0].Strips, s => s.Id == "S1");
            Assert.Contains(vm.Bays[0].Racks[1].Strips, s => s.Id == "S1");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DragStrip_SameRackToTop_EmitsAppendIndexMove()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2", "S3"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            // S1 renders at the visual bottom (model index 0); drag it above
            // the topmost strip (S3) → append index. With the source hidden
            // during the drag, the visible set is {S2, S3}, so append = 2.
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            Point s3Top = StripPoint((Window)window, (VStripsView)view, "S3");
            var target = new Point(s3Top.X, s3Top.Y - 60);

            window.MouseDrag(start, target, steps: 6);
            WaitForCaptured(captured, 1);

            (string Callsign, string Command) entry = Assert.Single(captured);
            // rack 0 → "1", index 2 → "3".
            Assert.Equal("STRIP S1 FAC1/GROUND/1/3", entry.Command);
            Assert.Equal(["S2", "S3", "S1"], [.. vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DragStrip_ReleaseOnOwnSlot_EmitsNothing()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2", "S3"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            // Promote to a drag, wander a few pixels, release inside the
            // source's own (now vacated) slot — the strip below it has fallen
            // into that slot, and the whole-band rule resolves a release
            // anywhere in it to the source's original index, so the
            // IsNoOpMove guard suppresses the canonical. The release lands
            // well inside the slot, clear of the drop-index hysteresis band
            // at its top edge, so the resolution does not depend on sub-pixel
            // layout differences between runs.
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            ContentPresenter source = StripControl((VStripsView)view, "S1").FindAncestorOfType<ContentPresenter>()!;
            var release = new Point(start.X + 12, start.Y + 22);
            DragHeld((Window)window, start, release, steps: 4);
            Assert.False(source.IsVisible, "the moves never promoted the press to a drag: the source strip was never lifted");
            window.MouseUp(release, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            WaitForSettled(source);

            Assert.Empty(captured);
            Assert.Equal(["S1", "S2", "S3"], [.. vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ShortClick_BelowThreshold_SelectsWithoutEmitting()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S2");
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 1, start.Y), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(start.X + 1, start.Y), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("S2", vm.SelectedStrip?.Id);
            Assert.Empty(captured);
            Assert.Equal(["S1", "S2"], [.. vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void EscDuringDrag_CancelsAndRestoresSource()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 20, start.Y - 20), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();

            ContentPresenter? sourcePresenter = StripControl((VStripsView)view, "S1").FindAncestorOfType<ContentPresenter>();
            Assert.NotNull(sourcePresenter);
            Assert.False(sourcePresenter.IsVisible);

            window.DispatchKey(Key.Escape);

            Assert.True(sourcePresenter.IsVisible);
            Assert.Empty(captured);

            // Releasing after the cancel is inert — no late drop dispatch.
            window.MouseUp(new Point(start.X + 20, start.Y - 20), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(captured);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DisconnectDuringDrag_CancelsAndRestoresSource()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 20, start.Y - 20), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();

            ContentPresenter? sourcePresenter = StripControl((VStripsView)view, "S1").FindAncestorOfType<ContentPresenter>();
            Assert.NotNull(sourcePresenter);
            Assert.False(sourcePresenter.IsVisible);

            vm.SetConnected(false);
            Dispatcher.UIThread.RunJobs();

            Assert.True(sourcePresenter.IsVisible);
            window.MouseUp(new Point(start.X + 20, start.Y - 20), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(captured);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DragToTrash_DeletesById()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            Border trash = view.FindControl<Border>("TrashZone")!;
            Point target = trash.TranslatePoint(new Point(trash.Bounds.Width / 2, trash.Bounds.Height / 2), window)!.Value;

            window.MouseDrag(start, target, steps: 6);
            WaitForCaptured(captured, 1);

            (string Callsign, string Command) entry = Assert.Single(captured);
            Assert.Equal("STRIPD S1", entry.Command);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DragToBayButton_AppendsToBayRackZero()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Button localButton = view.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is StripBayViewModel { Name: "LOCAL" });
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            Point target = localButton.TranslatePoint(new Point(localButton.Bounds.Width / 2, localButton.Bounds.Height / 2), window)!.Value;

            // Drive the drag manually so the mid-drag hover state is
            // observable: the hovered bay button carries the drag-over
            // highlight (the "this drop transfers to another bay" cue).
            window.MouseDown(start, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            for (int i = 1; i <= 6; i++)
            {
                double t = (double)i / 6;
                window.MouseMove(
                    new Point(start.X + ((target.X - start.X) * t), start.Y + ((target.Y - start.Y) * t)),
                    RawInputModifiers.LeftMouseButton
                );
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Contains("drag-over", localButton.Classes);

            window.MouseUp(target, MouseButton.Left);
            WaitForCaptured(captured, 1);

            (string Callsign, string Command) entry = Assert.Single(captured);
            // Bay-button drop appends: no index token on the wire.
            Assert.Equal("STRIP S1 FAC1/LOCAL/1", entry.Command);
            // Highlight clears once the drag ends.
            Assert.DoesNotContain("drag-over", localButton.Classes);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DragFromPrinterCarousel_IntoRack_EmitsMove()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        vm.SetConnected(true);
        vm.ReconcileItems([VStripsViewInteractionTests.FullStrip("P1")]);
        vm.ReconcileFullState(
            new FlightStripsStateDto(
                PrinterItems: ["P1"],
                BayItems: [],
                NewItemInPrinter: false,
                NewItemInArrivalPrinter: false,
                NewItemInBayId: null,
                ItemMovedOrCreatedBySessionId: null,
                AutoSortedRacks: []
            )
        );
        vm.Printer.IsOpen = true;
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            VStripsViewInteractionTests.RealizeContainers((VStripsView)view);
            // The carousel-rendered strip has no rack Border ancestor.
            FlightStripControl carouselStrip = view.GetVisualDescendants()
                .OfType<FlightStripControl>()
                .Single(c =>
                    c.DataContext is StripItemViewModel { Id: "P1" } && !c.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)
                );
            Point start = carouselStrip.TranslatePoint(new Point(30, 20), window)!.Value;
            Border rack0 = RackBorder((VStripsView)view, rackIndex: 0);
            // Bottom-left corner of rack 0, clear of the centered printer modal.
            Point target = rack0.TranslatePoint(new Point(30, rack0.Bounds.Height - 15), window)!.Value;

            window.MouseDrag(start, target, steps: 6);
            WaitForCaptured(captured, 1);

            (string Callsign, string Command) entry = Assert.Single(captured);
            Assert.Equal("STRIP P1 FAC1/GROUND/1/1", entry.Command);
            // Printer drags never hide their source — the carousel strip
            // stays visible for the duration of the drag.
            Assert.True(carouselStrip.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void WheelDuringDrag_ScrollsRacksAndKeepsDragAlive()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        // Enough strips that the rack stack overflows the 400px-tall window,
        // giving the ScrollViewer a scrollable extent.
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2", "S3", "S4", "S5", "S6", "S7", "S8", "S9", "S10"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            ScrollViewer scrollViewer = view.FindControl<ScrollViewer>("RacksScrollViewer")!;
            Assert.True(scrollViewer.Extent.Height > scrollViewer.Viewport.Height, "test setup: rack must overflow the viewport");

            Point start = StripPoint((Window)window, (VStripsView)view, "S2");
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 20, start.Y - 20), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();

            // The sticky-bottom behavior boots the rack pinned to the bottom
            // (offset at max), so scroll UP — the only direction with room.
            double offsetBefore = scrollViewer.Offset.Y;
            window.MouseWheel(new Point(start.X + 20, start.Y - 20), new Vector(0, 1), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            Assert.True(
                scrollViewer.Offset.Y < offsetBefore,
                $"wheel during drag should scroll (before={offsetBefore}, after={scrollViewer.Offset.Y})"
            );

            // The drag survives the scroll: releasing over a rack still
            // moves. The release point must be inside the ScrollViewer's
            // visible viewport (rack 1's bottom is now scrolled out of view
            // and would hit-test to nothing), so combine rack 1's x with the
            // viewport's vertical center.
            Border rack1 = RackBorder((VStripsView)view, rackIndex: 1);
            double rackX = rack1.TranslatePoint(new Point(50, 0), window)!.Value.X;
            double viewportCenterY = scrollViewer.TranslatePoint(new Point(0, scrollViewer.Viewport.Height / 2), window)!.Value.Y;
            var target = new Point(rackX, viewportCenterY);
            window.MouseMove(target, RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            window.MouseUp(target, MouseButton.Left);
            WaitForCaptured(captured, 1);

            (string Callsign, string Command) entry = Assert.Single(captured);
            Assert.Equal("STRIP S2 FAC1/GROUND/2/1", entry.Command);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task BayRoundTripDuringDrag_KeepsSourceHiddenUntilDragEnds()
    {
        // The 500ms bay-hover preview switches SelectedBay mid-drag, which
        // rebuilds every rack container. Returning to the origin bay used to
        // resurrect the dragged strip: its fresh container defaulted to
        // visible while the ghost was still in hand — two copies on screen.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 20, start.Y - 20), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();

            // Simulate what the bay-hover timer does: switch away, then back.
            StripBayViewModel ground = vm.Bays.Single(b => b.Name == "GROUND");
            StripBayViewModel local = vm.Bays.Single(b => b.Name == "LOCAL");
            await vm.SelectBayAsync(local);
            VStripsViewInteractionTests.RealizeContainers((VStripsView)view);
            await vm.SelectBayAsync(ground);
            VStripsViewInteractionTests.RealizeContainers((VStripsView)view);

            // The dragged strip must exist only as the cursor ghost — every
            // rack-mounted rendering of it stays hidden while the drag lives.
            var rackMountedS1 = view.GetVisualDescendants()
                .OfType<FlightStripControl>()
                .Where(c =>
                    c.DataContext is StripItemViewModel { Id: "S1" } && c.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)
                )
                .ToList();
            Assert.NotEmpty(rackMountedS1);
            Assert.All(rackMountedS1, c => Assert.False(c.IsEffectivelyVisible, "dragged strip's rack copy resurrected after bay round-trip"));

            // Cancelling restores exactly one visible copy.
            window.DispatchKey(Key.Escape);
            VStripsViewInteractionTests.RealizeContainers((VStripsView)view);
            int visibleAfterCancel = view.GetVisualDescendants()
                .OfType<FlightStripControl>()
                .Count(c =>
                    c.DataContext is StripItemViewModel { Id: "S1" }
                    && c.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)
                    && c.IsEffectivelyVisible
                );
            Assert.Equal(1, visibleAfterCancel);
            Assert.Empty(captured);

            window.MouseUp(new Point(start.X + 20, start.Y - 20), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DragStrip_ReleaseOutsideAnyRack_ReturnsWithoutEmitting()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2", "S3"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S2");
            ContentPresenter source = StripControl((VStripsView)view, "S2").FindAncestorOfType<ContentPresenter>()!;
            // The facility button carries no rack, bay or trash target (and
            // no ancestor does), so ResolveDropTarget maps it to None.
            Button facility = ((VStripsView)view).FindControl<Button>("FacilityButton")!;
            Point target = facility.TranslatePoint(new Point(facility.Bounds.Width / 2, facility.Bounds.Height / 2), window)!.Value;

            DragHeld((Window)window, start, target, steps: 6);
            // Only the flight home moves the ghost after the release, and the transform keeps where it was sent
            // after the ghost is removed, however long ago the flight ended.
            Canvas canvas = ((VStripsView)view).FindControl<Canvas>("DragGhostCanvas")!;
            TranslateTransform ghost = GhostTranslate(canvas);
            Point released = SentTo(ghost);

            window.MouseUp(target, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            WaitForSettled(source);

            Point home = source.TranslatePoint(new Point(0, 0), canvas)!.Value;
            Point ended = SentTo(ghost);
            Assert.True(Point.Distance(released, home) > 20, $"precondition: the release at {released} is too close to the slot at {home}");
            Assert.True(Point.Distance(ended, home) <= 1, $"the release snapped back instead of flying the strip home: {ended}, slot {home}");

            Assert.Empty(captured);
            Assert.Equal(["S1", "S2", "S3"], [.. vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DragStrip_HoverBottomStripUpperHalf_InsertsAtBottom()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2", "S3"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            // S1 renders at the visual bottom. With S3 lifted out, visible is
            // {S1, S2}; releasing 25% down S1's own band (its upper half)
            // targets S1's slot under the whole-band rule.
            Point start = StripPoint((Window)window, (VStripsView)view, "S3");
            ContentPresenter s1 = StripControl((VStripsView)view, "S1").FindAncestorOfType<ContentPresenter>()!;
            Point target = s1.TranslatePoint(new Point(30, s1.Bounds.Height * 0.25), window)!.Value;

            window.MouseDrag(start, target, steps: 6);
            WaitForCaptured(captured, 1);

            (string Callsign, string Command) entry = Assert.Single(captured);
            // rack 0 → "1", index 0 → "1".
            Assert.Equal("STRIP S3 FAC1/GROUND/1/1", entry.Command);
            Assert.Equal(["S3", "S1", "S2"], [.. vm.Bays[0].Racks[0].Strips.Select(s => s.Id)]);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// A finger drag on a Mac with a touch display reaches Avalonia.Native as AppKit's emulated
    /// mouseDown/mouseDragged, and Avalonia.Native reads the held buttons from
    /// [NSEvent pressedMouseButtons], which a touch does not register in: the press arrives as a
    /// left-button press and every move with no LeftMouseButton modifier (the browser on that Mac
    /// reports buttons=0 on its pointermoves the same way). The press selects the strip; the drag
    /// must start from that first contact too, not need a separate tap first.
    /// </summary>
    [AvaloniaFact]
    public void DragStrip_MovesWithoutLeftButtonFlag_StillDragsFromFirstContact()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            Border rack1 = RackBorder((VStripsView)view, rackIndex: 1);
            Point target = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), window)!.Value;
            ContentPresenter source = StripControl((VStripsView)view, "S1").FindAncestorOfType<ContentPresenter>()!;

            window.MouseDown(start, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            for (int i = 1; i <= 4; i++)
            {
                double t = i / 4.0;
                // RawInputModifiers.None: the move carries no held-button flag, as AppKit's touch emulation delivers it.
                window.MouseMove(new Point(start.X + ((target.X - start.X) * t), start.Y + ((target.Y - start.Y) * t)), RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal("S1", vm.SelectedStrip?.Id);
            Assert.False(source.IsVisible, "the moves never promoted the press to a drag: the source strip was never lifted");

            window.MouseUp(target, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            WaitForCaptured(captured, 1);
            (string Callsign, string Command) entry = Assert.Single(captured);
            Assert.Equal("STRIP S1 FAC1/GROUND/2/1", entry.Command);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// A real mouse whose moves report the held left button and then stop reporting it was
    /// released somewhere our PointerReleased never arrived (another window took the release, or
    /// the left button lifted while the right stayed down): the press ends, it does not become a
    /// drag, and the lift sends nothing.
    /// </summary>
    [AvaloniaFact]
    public void DragStrip_HeldFlagThenButtonlessMove_CancelsThePress()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            Border rack1 = RackBorder((VStripsView)view, rackIndex: 1);
            Point target = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), window)!.Value;
            ContentPresenter source = StripControl((VStripsView)view, "S1").FindAncestorOfType<ContentPresenter>()!;

            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 1, start.Y), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            window.MouseMove(target, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.True(source.IsVisible, "a buttonless move after a held-flag move promoted the cancelled press to a drag");

            window.MouseUp(target, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(captured);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// The same lost release mid-drag: once a move has reported the held left button, a later move
    /// without it cancels the drag, restoring the strip and emitting nothing on the lift.
    /// </summary>
    [AvaloniaFact]
    public void DragStrip_HeldFlagThenButtonlessMoveMidDrag_CancelsTheDrag()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            (VStripsViewModel)vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        vm.SetConnected(true);
        (Window? window, VStripsView? view) = VStripsViewInteractionTests.BootView((VStripsViewModel)vm);
        try
        {
            Point start = StripPoint((Window)window, (VStripsView)view, "S1");
            Border rack1 = RackBorder((VStripsView)view, rackIndex: 1);
            Point target = rack1.TranslatePoint(new Point(50, rack1.Bounds.Height - 20), window)!.Value;
            ContentPresenter source = StripControl((VStripsView)view, "S1").FindAncestorOfType<ContentPresenter>()!;

            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 20, start.Y - 20), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            Assert.False(source.IsVisible, "precondition: a held-flag move did not promote the press to a drag");

            window.MouseMove(target, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(source.IsVisible, "a buttonless move after a held-flag move did not cancel the drag");

            window.MouseUp(target, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(captured);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // ── helpers ─────────────────────────────────────────────────

    // A passing run never waits this out: the slowest observed drop dispatch
    // under deliberate CPU starvation took 7.8s, and a stalled-loaded thread
    // was measured at 31.8s. The guard only fires on a broken drop.
    private static readonly TimeSpan CaptureHangGuard = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Pumps the dispatcher until <paramref name="captured"/> reaches
    /// <paramref name="count"/> entries. Drop dispatches run after the
    /// ghost-settle animation's delay, so canonicals arrive on a posted
    /// continuation rather than synchronously on MouseUp.
    /// </summary>
    private static void WaitForCaptured(List<(string Callsign, string Command)> captured, int count)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (captured.Count < count)
        {
            string dispatched = string.Join(", ", captured.Select(c => c.Command));
            Assert.True(
                stopwatch.Elapsed < CaptureHangGuard,
                $"After {CaptureHangGuard.TotalMinutes} min the drop had dispatched {captured.Count} of {count} command(s): [{dispatched}]"
            );
            System.Threading.Thread.Sleep(25);
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// Pumps the dispatcher until the dragged strip's source slot is visible
    /// again: the drop's cleanup and its dispatch decision run in the same
    /// continuation, so a test can then assert that NOTHING was emitted.
    /// </summary>
    private static void WaitForSettled(ContentPresenter source)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (!source.IsVisible)
        {
            string timedOut = $"After {CaptureHangGuard.TotalMinutes} min the dropped strip's slot was still hidden: the settle never finished";
            Assert.True(stopwatch.Elapsed < CaptureHangGuard, timedOut);
            System.Threading.Thread.Sleep(25);
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// Presses at <paramref name="from"/> and moves to <paramref name="to"/> with the button still held,
    /// so the caller can look at the drag before it releases.
    /// </summary>
    private static void DragHeld(Window window, Point from, Point to, int steps)
    {
        window.MouseDown(from, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        for (int i = 1; i <= steps; i++)
        {
            double t = (double)i / steps;
            window.MouseMove(new Point(from.X + ((to.X - from.X) * t), from.Y + ((to.Y - from.Y) * t)), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static TranslateTransform GhostTranslate(Canvas canvas)
    {
        Border ghost = Assert.IsType<Border>(Assert.Single(canvas.Children));
        return Assert.Single(Assert.IsType<TransformGroup>(ghost.RenderTransform).Children.OfType<TranslateTransform>());
    }

    // The base value is the position last set; X and Y themselves lag behind it while a transition runs.
    private static Point SentTo(TranslateTransform translate) =>
        new(translate.GetBaseValue(TranslateTransform.XProperty).Value, translate.GetBaseValue(TranslateTransform.YProperty).Value);

    private static FlightStripControl StripControl(VStripsView view, string stripId) =>
        view.GetVisualDescendants()
            .OfType<FlightStripControl>()
            .Single(c =>
                ((c.DataContext as StripItemViewModel)?.Id == stripId)
                && c.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)
            );

    /// <summary>A point inside the rack-rendered strip, in window coordinates.</summary>
    private static Point StripPoint(Window window, VStripsView view, string stripId)
    {
        FlightStripControl control = StripControl(view, stripId);
        Point? point = control.TranslatePoint(new Point(30, 20), window);
        Assert.NotNull(point);
        return point.Value;
    }

    private static Border RackBorder(VStripsView view, int rackIndex) =>
        view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is StripRackViewModel r && r.RackIndex == rackIndex);
}
