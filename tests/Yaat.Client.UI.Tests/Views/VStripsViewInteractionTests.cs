using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.VStrips;

namespace Yaat.Client.UI.Tests.Views;

// View-layer coverage for VStripsView interactions that can't be reached from
// pure VStripsViewModel tests (see tests/Yaat.Client.Tests/VStripsViewModelTests.cs).
// Every user action funnels through VStripsViewModel helpers and emits a canonical
// command string, which tests capture via the sendCommand delegate.
public class VStripsViewInteractionTests
{
    private static readonly string[] FindMatchCallsigns = ["UAL111", "AAL222", "UAL333"];

    [AvaloniaFact]
    public void VStripsViewWindow_BootsWithSeededBays()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window? window, VStripsView? view) = BootView(vm);

        Assert.True(window.IsVisible);
        Assert.Equal("Fresno ATCT", vm.FacilityName);
        Assert.Equal(2, vm.Bays.Count);

        // ItemsControl realizes a Button per bay — find at least one to prove
        // the DataTemplate and Tag binding survive the headless layout pass.
        var bayButtons = view.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is StripBayViewModel).ToList();
        Assert.Equal(2, bayButtons.Count);

        // The facility button shows the short id (CRC's "BOS" box shape);
        // the full name lives in its tooltip.
        Button facilityButton = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FacilityButton");
        Assert.Equal("FAC1", facilityButton.Content);
        Assert.Equal("Fresno ATCT — switch this window's facility", ToolTip.GetTip(facilityButton));
    }

    [AvaloniaFact]
    public void StripsInRack_RenderInBottomUpVisualOrder()
    {
        // Regression guard for the entire drop-preview math, which depends
        // on DockPanel bottom-up docking (rack.Strips[0] at the visual
        // bottom, Strips[^1] at the visual top). If the docking direction
        // or the ItemsControl.Styles DockPanel.Dock="Bottom" selector ever
        // flips, strips would render top-down and every ComputeDropIndex
        // branch would silently target the wrong visual slot.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1", "S2", "S3"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        var strips = view.GetVisualDescendants().OfType<FlightStripControl>().Where(c => c.DataContext is StripItemViewModel).ToList();
        // The rack-mounted controls + the drag-ghost slot (not used here) and
        // printer carousels (not used here) share the FlightStripControl type,
        // so filter by bay parent to only see the rack-rendered ones.
        var rackStrips = strips.Where(s => s.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)).ToList();
        Assert.Equal(3, rackStrips.Count);

        var positions = rackStrips
            .Select(s => new { ((StripItemViewModel)s.DataContext!).Id, Y = s.TranslatePoint(new Point(0, 0), view)?.Y ?? double.NaN })
            .ToDictionary(p => p.Id, p => p.Y);
        // Bottom-up: S1 (model idx 0) should have the largest Y, S3 the smallest.
        Assert.True(positions["S1"] > positions["S2"], $"S1 Y={positions["S1"]} should be > S2 Y={positions["S2"]}");
        Assert.True(positions["S2"] > positions["S3"], $"S2 Y={positions["S2"]} should be > S3 Y={positions["S3"]}");
    }

    [AvaloniaFact]
    public void BayBar_WheelScrollsHorizontally()
    {
        // With more bays than fit the window, the header's bay strip must
        // scroll horizontally under the wheel (vertical or tilt) so hidden
        // bay buttons are reachable without resizing the window.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, ManyBaysConfig());
        (Window? window, VStripsView? view) = BootView(vm, width: 520);

        ScrollViewer scroller = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "BayBarScroller");
        Assert.True(scroller.Extent.Width > scroller.Viewport.Width, "bay strip must overflow the 520px window for this test");
        Assert.Equal(0, scroller.Offset.X);

        Point center = scroller.TranslatePoint(new Point(scroller.Bounds.Width / 2, scroller.Bounds.Height / 2), window)!.Value;

        // Wheel down → scroll right (offset grows).
        window.MouseWheel(center, new Vector(0, -1));
        Dispatcher.UIThread.RunJobs();
        double afterDown = scroller.Offset.X;
        Assert.True(afterDown > 0, $"wheel down should scroll right, offset stayed {afterDown}");

        // Wheel up → scroll back left, clamped at 0.
        window.MouseWheel(center, new Vector(0, 1));
        window.MouseWheel(center, new Vector(0, 1));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, scroller.Offset.X);

        // Horizontal tilt wheel scrolls too (positive X → left, so negative X → right).
        window.MouseWheel(center, new Vector(-1, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.True(scroller.Offset.X > 0, "tilt wheel should scroll the bay strip");
    }

    // Racks that overflow sideways but not downward scroll sideways under a vertical wheel (wheel down moves toward
    // the racks hidden on the right), as the bay strip does; a horizontal wheel or tilt scrolls them as before.
    [AvaloniaFact]
    public void RacksWheel_VerticalWheel_ScrollsRacksThatOnlyOverflowSideways()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        (Window? window, VStripsView? view) = BootView(vm, width: 400);

        ScrollViewer racks = view.FindControl<ScrollViewer>("RacksScrollViewer")!;
        Assert.True(racks.Extent.Width > racks.Viewport.Width, "precondition: the racks do not overflow the 400px window sideways");
        Assert.True(racks.Extent.Height <= racks.Viewport.Height, "precondition: the racks overflow downward");
        Point centre = racks.TranslatePoint(new Point(racks.Bounds.Width / 2, racks.Bounds.Height / 2), window)!.Value;

        window.MouseWheel(centre, new Vector(0, -1));
        Dispatcher.UIThread.RunJobs();
        Assert.True(racks.Offset.X > 0, $"wheel down should scroll the racks right, offset stayed {racks.Offset.X}");

        window.MouseWheel(centre, new Vector(0, 1));
        window.MouseWheel(centre, new Vector(0, 1));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, racks.Offset.X);

        window.MouseWheel(centre, new Vector(-1, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.True(racks.Offset.X > 0, "the tilt wheel no longer scrolls the racks sideways");
    }

    // A trackpad's mostly vertical swipe carries a little sideways jitter: it scrolls sideways-only racks as far as a
    // purely vertical wheel does.
    [AvaloniaFact]
    public void RacksWheel_MostlyVerticalDelta_ScrollsSidewaysLikeAVerticalWheel()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                [],
            ]
        );
        (Window? window, VStripsView? view) = BootView(vm, width: 400);
        ScrollViewer racks = view.FindControl<ScrollViewer>("RacksScrollViewer")!;
        Assert.True(racks.Extent.Height <= racks.Viewport.Height, "precondition: the racks overflow downward");
        Point centre = racks.TranslatePoint(new Point(racks.Bounds.Width / 2, racks.Bounds.Height / 2), window)!.Value;

        window.MouseWheel(centre, new Vector(0, -1));
        Dispatcher.UIThread.RunJobs();
        double vertical = racks.Offset.X;
        Assert.True(vertical > 0, "precondition: a vertical wheel does not scroll the racks sideways");
        racks.Offset = new Vector(0, racks.Offset.Y);
        Dispatcher.UIThread.RunJobs();

        window.MouseWheel(centre, new Vector(0.05, -1));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(vertical, racks.Offset.X, 3);
    }

    // Racks that overflow downward keep the vertical wheel scrolling them up and down, not sideways.
    [AvaloniaFact]
    public void RacksWheel_VerticalWheel_ScrollsRacksThatOverflowDownwardVertically()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["S1", "S2", "S3", "S4", "S5", "S6"],
                [],
            ]
        );
        vm.ZoomScale = VStripsViewModel.MaxZoomScale;
        (Window? window, VStripsView? view) = BootView(vm, width: 400);

        ScrollViewer racks = view.FindControl<ScrollViewer>("RacksScrollViewer")!;
        Assert.True(racks.Extent.Height > racks.Viewport.Height, "precondition: the racks do not overflow downward");
        Point centre = racks.TranslatePoint(new Point(racks.Bounds.Width / 2, racks.Bounds.Height / 2), window)!.Value;
        double startY = racks.Offset.Y;
        Assert.True(startY > 0, "precondition: the racks do not start scrolled to their bottom");

        window.MouseWheel(centre, new Vector(0, 1));
        Dispatcher.UIThread.RunJobs();
        Assert.True(racks.Offset.Y < startY, $"wheel up should scroll the racks up, offset stayed {racks.Offset.Y}");
        Assert.Equal(0, racks.Offset.X);
    }

    [AvaloniaFact]
    public void ZoomButtons_StepScaleAndClamp()
    {
        // Covers the zoom +/- buttons added in Round 1.5. Default is 0.8;
        // minus steps by 0.1 down to 0.5, plus steps up to 1.5.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView? view) = BootView(vm);

        Assert.Equal(0.8, vm.ZoomScale, 3);

        Button zoomOut = view.GetVisualDescendants().OfType<Button>().Single(b => b.Content is string s && s == "−");
        Button zoomIn = view.GetVisualDescendants().OfType<Button>().Single(b => b.Content is string s && s == "+");

        zoomOut.Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.7, vm.ZoomScale, 3);

        zoomIn.Command?.Execute(null);
        zoomIn.Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.9, vm.ZoomScale, 3);

        // Clamp at 0.5 — step down 8 times from 0.9.
        for (int i = 0; i < 8; i++)
        {
            zoomOut.Command?.Execute(null);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.5, vm.ZoomScale, 3);

        // Clamp at 1.5 — step up 15 times from 0.5.
        for (int i = 0; i < 15; i++)
        {
            zoomIn.Command?.Execute(null);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1.5, vm.ZoomScale, 3);
    }

    [AvaloniaFact]
    public void StripContextMenu_FullStrip_HasOffsetDeletePush()
    {
        // Right-click on a full strip shows: Offset, Push-to-{bays}, Delete.
        // Half-strip and separator items are absent for full strips.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        StripItemViewModel strip = vm.ItemsByIdForTests["S1"];
        MenuFlyout menu = view.BuildStripContextMenu(strip, vm);
        List<string?> headers = ExtractHeaders(menu);

        Assert.Contains("Offset", headers);
        Assert.Contains("Push to", headers);
        Assert.Contains("Delete", headers);
        Assert.DoesNotContain("Slide", headers);
        Assert.DoesNotContain("Edit lines", headers);
        Assert.DoesNotContain("Edit label", headers);

        // "Push to" sub-menu has one item per bay.
        MenuItem pushItem = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "Push to");
        var pushTargets = pushItem.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        Assert.Equal(2, pushTargets.Count);
        Assert.Contains("GROUND", pushTargets);
        Assert.Contains("LOCAL", pushTargets);
    }

    [AvaloniaFact]
    public void StripContextMenu_RackWithMultipleStrips_HasPushAllInRackToBays()
    {
        // Right-click on a strip whose rack holds more than one strip exposes a
        // "Push all in rack to" submenu with one item per bay. Hidden when the
        // rack has only one strip (then "Push to" already does the same job).
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1", "S2", "S3"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        StripItemViewModel strip = vm.ItemsByIdForTests["S1"];
        MenuFlyout menu = view.BuildStripContextMenu(strip, vm);
        List<string?> headers = ExtractHeaders(menu);

        Assert.Contains("Push all in rack to", headers);
        MenuItem pushAll = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "Push all in rack to");
        var targets = pushAll.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        Assert.Equal(2, targets.Count);
        Assert.Contains("GROUND", targets);
        Assert.Contains("LOCAL", targets);
    }

    [AvaloniaFact]
    public void StripContextMenu_RackWithSingleStrip_HidesPushAllInRack()
    {
        // With only one strip in the rack, "Push all in rack to" is redundant
        // with "Push to" and is suppressed.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        StripItemViewModel strip = vm.ItemsByIdForTests["S1"];
        MenuFlyout menu = view.BuildStripContextMenu(strip, vm);
        List<string?> headers = ExtractHeaders(menu);

        Assert.DoesNotContain("Push all in rack to", headers);
    }

    [AvaloniaFact]
    public async Task StripContextMenu_PushAllInRack_EmitsOneStripCommandPerStrip()
    {
        // Clicking "Push all in rack to LOCAL" with three strips in rack 0 of
        // bay-gnd emits three STRIP canonicals — one per strip — in the
        // source's visual-bottom-to-top order so the destination preserves
        // the same order at its visual bottom.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1", "S2", "S3"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        StripItemViewModel strip = vm.ItemsByIdForTests["S1"];
        MenuFlyout menu = view.BuildStripContextMenu(strip, vm);
        MenuItem pushAll = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "Push all in rack to");
        MenuItem localItem = pushAll.Items.OfType<MenuItem>().Single(m => m.Header as string == "LOCAL");

        // Click handlers are async void Click handlers; await the underlying
        // PushAllInRackAsync indirectly by invoking the same path the click
        // would invoke. We simulate the click via Click handlers RaiseEvent —
        // that fires the registered async lambda, which we then drain.
        localItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        for (int i = 0; i < 4 && captured.Count < 3; i++)
        {
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal(3, captured.Count);
        // PushAllInRackAsync uses null index (append-to-tail), so the wire
        // drops the trailing /index. Each STRIP dispatch is keyed by the
        // strip id (UI default) so duplicate-callsign edges stay distinct.
        Assert.Equal("STRIP S1 FAC1/LOCAL/1", captured[0].Command);
        Assert.Equal("STRIP S2 FAC1/LOCAL/1", captured[1].Command);
        Assert.Equal("STRIP S3 FAC1/LOCAL/1", captured[2].Command);
        Assert.All(captured, c => Assert.Equal("", c.Callsign));
    }

    [AvaloniaFact]
    public void StripContextMenu_FullStrip_NoExternalBays_OmitsScanTo()
    {
        // SimpleConfig has no external bays. The "Scan to" submenu only shows
        // when at least one external bay is accessible — without one, scanning
        // has no destination, so the entry is suppressed.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        StripItemViewModel strip = vm.ItemsByIdForTests["S1"];
        MenuFlyout menu = view.BuildStripContextMenu(strip, vm);
        List<string?> headers = ExtractHeaders(menu);

        Assert.DoesNotContain("Scan to", headers);
    }

    [AvaloniaFact]
    public void StripContextMenu_FullStrip_WithExternalBays_HasScanToSubmenu()
    {
        // When external bays are accessible, the strip context menu surfaces
        // "Scan to" — listing only those external bays as targets. Internal
        // bays stay in the Push-to / Push-all-to submenus where they belong;
        // mixing them under Scan-to would invite a wrong-destination click
        // (server would reject anyway, but the UX should keep the surface
        // semantically clean).
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, ConfigWithExternalBay());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        StripItemViewModel strip = vm.ItemsByIdForTests["S1"];
        MenuFlyout menu = view.BuildStripContextMenu(strip, vm);
        List<string?> headers = ExtractHeaders(menu);

        Assert.Contains("Scan to", headers);
        MenuItem scanItem = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "Scan to");
        var targets = scanItem.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();

        // Only external bays should appear; internal bays would create a
        // confusing "scan to your own facility" affordance.
        Assert.Single(targets);
        Assert.Contains("NCT", targets);
        Assert.DoesNotContain("GROUND", targets);
        Assert.DoesNotContain("LOCAL", targets);
    }

    [AvaloniaFact]
    public async Task StripContextMenu_ScanToBay_EmitsScanCanonical()
    {
        // Clicking "Scan to NCT" emits "SCAN NCT/NCT/1" — the bay-only short form,
        // append-to-tail of rack 1 (CRC bottom-up first-available). The
        // dispatched callsign matches the strip's AircraftId (full-strip
        // aircraft-scoped behavior).
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, ConfigWithExternalBay());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        StripItemViewModel strip = vm.ItemsByIdForTests["S1"];
        MenuFlyout menu = view.BuildStripContextMenu(strip, vm);
        MenuItem scanItem = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "Scan to");
        MenuItem nctItem = scanItem.Items.OfType<MenuItem>().Single(m => m.Header as string == "NCT");

        nctItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        for (int i = 0; i < 4 && captured.Count < 1; i++)
        {
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
        }

        (string Callsign, string Command) emitted = Assert.Single(captured);
        Assert.Equal("S1", emitted.Callsign);
        Assert.Equal("SCAN NCT/NCT/1", emitted.Command);
    }

    [AvaloniaFact]
    public void StripContextMenu_ScannedCopy_ShowsAllItems()
    {
        // A scanned copy is a full strip with id "STRIP_{callsign}_{guid}" —
        // distinguishable from the canonical "STRIP_{callsign}" form.
        // Every menu item now dispatches by strip id (STRIPD STRIP_<id> /
        // STRIPO STRIP_<id> / AN STRIP_<id> / STRIP STRIP_<id> ...), so the
        // receiver can manage the copy without disturbing the original.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, ConfigWithExternalBay());

        var copy = new StripItemDto(
            "STRIP_UAL123_abcdef01",
            "UAL123",
            IsDisconnected: false,
            StripItemType.DepartureStrip,
            IsOffset: false,
            FieldValues: ["UAL123", "", "B738/L"]
        );
        vm.ReconcileItems([copy]);
        vm.ReconcileFullState(
            new FlightStripsStateDto(
                PrinterItems: [],
                BayItems:
                [
                    new StripBayContentsDto(
                        "bay-ext",
                        [
                            ["STRIP_UAL123_abcdef01"],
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
        (Window _, VStripsView? view) = BootView(vm);

        StripItemViewModel strip = vm.ItemsByIdForTests["STRIP_UAL123_abcdef01"];
        MenuFlyout menu = view.BuildStripContextMenu(strip, vm);
        List<string?> headers = ExtractHeaders(menu);

        Assert.Contains("Offset", headers);
        Assert.Contains("Push to", headers);
        Assert.Contains("Scan to", headers);
        Assert.Contains("Delete", headers);
    }

    [AvaloniaFact]
    public void EmptyRackContextMenu_RackWithStrips_HasPushAllToBays()
    {
        // Right-click on rack space below populated strips exposes "Push all
        // to" with one item per bay. Behavior matches the strip context menu.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            rackStrips:
            [
                ["S1", "S2"],
                [],
            ]
        );
        (Window _, VStripsView _) = BootView(vm);

        StripRackViewModel rack = vm.Bays.Single(b => b.BayId == "bay-gnd").Racks[0];
        MenuFlyout? menu = VStripsView.BuildEmptyRackMenu(rack, vm);
        Assert.NotNull(menu);
        List<string?> headers = ExtractHeaders(menu!);

        Assert.Contains("Push all to", headers);
        MenuItem pushAll = menu!.Items.OfType<MenuItem>().Single(m => m.Header as string == "Push all to");
        var targets = pushAll.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        Assert.Equal(2, targets.Count);
        Assert.Contains("GROUND", targets);
        Assert.Contains("LOCAL", targets);
    }

    [AvaloniaFact]
    public void EmptyRackContextMenu_EmptyRack_HidesPushAllTo()
    {
        // No strips in the rack → no "Push all to" submenu.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView _) = BootView(vm);

        StripRackViewModel rack = vm.Bays.Single(b => b.BayId == "bay-gnd").Racks[0];
        MenuFlyout? menu = VStripsView.BuildEmptyRackMenu(rack, vm);
        Assert.NotNull(menu);
        List<string?> headers = ExtractHeaders(menu!);

        Assert.DoesNotContain("Push all to", headers);
    }

    [AvaloniaFact]
    public void EmptyRackContextMenu_Unlocked_OffersAllSeparatorStyles()
    {
        // Right-click on empty rack space in an unlocked facility exposes Add
        // Half-Strip, Add Separator (4 styles: Handwritten, White, Red,
        // Green), and Add Blank Strip. Matches docs/crc/vstrips.md:180-195.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView _) = BootView(vm);

        StripRackViewModel rack = vm.Bays.Single(b => b.BayId == "bay-gnd").Racks[0];
        MenuFlyout? menu = VStripsView.BuildEmptyRackMenu(rack, vm);
        Assert.NotNull(menu);
        List<string?> headers = ExtractHeaders(menu!);

        Assert.Contains("Add half-strip", headers);
        Assert.Contains("Add separator", headers);
        Assert.Contains("Add blank strip", headers);
        Assert.DoesNotContain("Add handwritten separator", headers);

        MenuItem sepItem = menu!.Items.OfType<MenuItem>().Single(m => m.Header as string == "Add separator");
        var styles = sepItem.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        Assert.Equal(4, styles.Count);
        Assert.Contains("Handwritten", styles);
        Assert.Contains("White", styles);
        Assert.Contains("Red", styles);
        Assert.Contains("Green", styles);
    }

    [AvaloniaFact]
    public void EmptyRackContextMenu_Locked_OnlyHandwrittenSeparator()
    {
        // Locked facilities collapse the separator styles to Handwritten only
        // (docs/crc/vstrips.md:195).
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(
            vm,
            new FlightStripsConfigDto(
                FacilityId: "FAC1",
                FacilityName: "Fresno ATCT",
                Bays: [new StripBayConfigDto("bay-gnd", "GROUND", 2, "FAC1"), new StripBayConfigDto("bay-loc", "LOCAL", 2, "FAC1")],
                SeparatorsLocked: true,
                UnderlyingAirports: [],
                EnableArrivalStrips: true,
                EnableSeparateArrDepPrinters: true
            )
        );
        (Window _, VStripsView _) = BootView(vm);

        StripRackViewModel rack = vm.Bays.Single(b => b.BayId == "bay-gnd").Racks[0];
        MenuFlyout? menu = VStripsView.BuildEmptyRackMenu(rack, vm);
        Assert.NotNull(menu);
        List<string?> headers = ExtractHeaders(menu!);

        Assert.Contains("Add half-strip", headers);
        Assert.Contains("Add handwritten separator", headers);
        Assert.Contains("Add blank strip", headers);
        Assert.DoesNotContain("Add separator", headers);
    }

    // ── Auto-sorted racks ────────────────────────────────────────

    [AvaloniaFact]
    public async Task EmptyRackContextMenu_AutoSortItem_IsLast_FollowsTheFlag_AndSendsTheToggle()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["S1"],
                [],
            ],
            autoSortedRows: [0]
        );
        (Window _, VStripsView _) = BootView(vm);
        StripBayViewModel ground = vm.Bays.Single(b => b.BayId == "bay-gnd");

        MenuFlyout sortedMenu = VStripsView.BuildEmptyRackMenu(ground.Racks[0], vm)!;
        MenuFlyout unsortedMenu = VStripsView.BuildEmptyRackMenu(ground.Racks[1], vm)!;

        Assert.Equal(AutoSortHeader, ExtractHeaders(sortedMenu)[^1]);
        Assert.Equal(AutoSortHeader, ExtractHeaders(unsortedMenu)[^1]);
        MenuItem sortedItem = AutoSortItem(sortedMenu);
        MenuItem unsortedItem = AutoSortItem(unsortedMenu);
        Assert.Equal(MenuItemToggleType.CheckBox, sortedItem.ToggleType);
        Assert.True(sortedItem.IsChecked);
        Assert.False(unsortedItem.IsChecked);

        await ClickAndDrain(sortedItem, captured, 1);
        await ClickAndDrain(unsortedItem, captured, 2);

        string[] sent = ["RACKSORT FAC1/GROUND/1 OFF", "RACKSORT FAC1/GROUND/2 ON"];
        Assert.Equal(sent, captured.Select(c => c.Command));
    }

    [AvaloniaFact]
    public async Task StripContextMenu_AutoSortItem_SitsBeforeDelete_FollowsTheFlag_AndSendsTheToggle()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["S1"],
                ["S2"],
            ],
            autoSortedRows: [1]
        );
        (Window _, VStripsView? view) = BootView(vm);

        MenuFlyout unsortedMenu = view.BuildStripContextMenu(vm.ItemsByIdForTests["S1"], vm);
        MenuFlyout sortedMenu = view.BuildStripContextMenu(vm.ItemsByIdForTests["S2"], vm);

        // Order: ..., Auto-sort, the ink colour row (whose header is a panel, so null here), Delete. The
        // Separator before Delete holds no MenuItem and so never reaches headers.
        List<string?> headers = ExtractHeaders(sortedMenu);
        Assert.Equal("Delete", headers[^1]);
        Assert.Null(headers[^2]);
        Assert.Equal(AutoSortHeader, headers[^3]);
        MenuItem sortedItem = AutoSortItem(sortedMenu);
        MenuItem unsortedItem = AutoSortItem(unsortedMenu);
        Assert.Equal(MenuItemToggleType.CheckBox, sortedItem.ToggleType);
        Assert.True(sortedItem.IsChecked);
        Assert.False(unsortedItem.IsChecked);

        await ClickAndDrain(sortedItem, captured, 1);
        await ClickAndDrain(unsortedItem, captured, 2);

        string[] sent = ["RACKSORT FAC1/GROUND/2 OFF", "RACKSORT FAC1/GROUND/1 ON"];
        Assert.Equal(sent, captured.Select(c => c.Command));
        Assert.All(captured, c => Assert.Equal("", c.Callsign));
    }

    [AvaloniaFact]
    public void StripContextMenu_PrinterStrip_HasNoAutoSortItem()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("P1")]);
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
        (Window _, VStripsView? view) = BootView(vm);

        MenuFlyout menu = view.BuildStripContextMenu(vm.ItemsByIdForTests["P1"], vm);

        Assert.DoesNotContain(AutoSortHeader, ExtractHeaders(menu));
    }

    // 0.8 is the default zoom; at 1.5 the zoom transform scales the rack, which the banner shift must carry.
    [AvaloniaTheory]
    [InlineData(0.8)]
    [InlineData(1.5)]
    public void AutoSortedRack_ShowsTopBannerInsideTheViewport_OutsideTheStripsHost(double zoomScale)
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ZoomScale = zoomScale;
        string[] ids = [.. Enumerable.Range(0, 10).Select(i => $"S{i:D2}")];
        SeedStripsInBay(vm, "bay-gnd", [ids, ["T1"]], autoSortedRows: [0]);
        (Window _, VStripsView? view) = BootView(vm);
        ScrollViewer sv = view.FindControl<ScrollViewer>("RacksScrollViewer")!;
        Assert.True(sv.Extent.Height > sv.Viewport.Height, $"content {sv.Extent.Height} must exceed viewport {sv.Viewport.Height}");

        // Scrolled to the middle, neither rack end is in view, so a banner in view proves it is pinned.
        sv.Offset = new Vector(0, (sv.Extent.Height - sv.Viewport.Height) / 2);
        RealizeContainers(view);

        StripBayViewModel ground = vm.Bays.Single(b => b.BayId == "bay-gnd");
        List<Border> sortedBanners = Banners(view, ground.Racks[0]);
        List<Border> unsortedBanners = Banners(view, ground.Racks[1]);

        Assert.Single(sortedBanners);
        Assert.Single(unsortedBanners);
        Assert.All(sortedBanners, b => Assert.True(b.IsEffectivelyVisible));
        Assert.All(sortedBanners, b => Assert.Equal("auto-sort on", Assert.IsType<TextBlock>(b.Child).Text));
        Assert.All(unsortedBanners, b => Assert.False(b.IsEffectivelyVisible));
        Assert.All(sortedBanners, b => Assert.DoesNotContain(b.GetVisualAncestors().OfType<ItemsControl>(), c => c.Name == "RackStripsHost"));

        double[] tops = [.. sortedBanners.Select(b => b.TranslatePoint(new Point(0, 0), sv)!.Value.Y)];
        Assert.Contains(tops, y => Math.Abs(y) <= 1.0);
        Assert.All(tops, y => Assert.InRange(y, -1.0, sv.Viewport.Height + 1.0));
    }

    [AvaloniaFact]
    public void BayButtonClick_SelectsBayViaViewModel()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView? view) = BootView(vm);

        // Click the LOCAL bay (second one). SelectBayAsync on an own-bay is a
        // local-only selection — no server command emitted. We verify the
        // observable property flipped to prove the click handler ran.
        Button? localButton = view.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Tag is StripBayViewModel bay && bay.Name == "LOCAL");
        Assert.NotNull(localButton);

        localButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(vm.SelectedBay);
        Assert.Equal("LOCAL", vm.SelectedBay!.Name);
        Assert.Empty(captured); // selecting an own bay does not send a canonical
    }

    [AvaloniaFact]
    public void Disconnect_ClearsRackStripsAndPrinterButKeepsBayLayout()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["S1", "S2"],
                ["S3"],
            ]
        );
        vm.SetConnected(true);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsConnected);
        Assert.Equal(2, vm.Bays.Count);
        Assert.Equal(2, vm.Bays[0].Racks[0].Strips.Count);
        Assert.Single(vm.Bays[0].Racks[1].Strips);

        vm.SetConnected(false);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsConnected);
        Assert.Equal(2, vm.Bays.Count); // bay shells stay
        Assert.Empty(vm.Bays[0].Racks[0].Strips);
        Assert.Empty(vm.Bays[0].Racks[1].Strips);
        Assert.Empty(vm.Bays[1].Racks[0].Strips);
        Assert.Null(vm.SelectedStrip);
    }

    [AvaloniaFact]
    public void Disconnect_BannerVisibleWhenOfflineAndHidesOnReconnect()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView? view) = BootView(vm);

        // Default state is disconnected; the red banner should be visible.
        Assert.False(vm.IsConnected);
        Border? banner = view.FindControl<Border>("DisconnectedBanner");
        Assert.NotNull(banner);
        Assert.True(banner!.IsVisible);

        vm.SetConnected(true);
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.False(banner.IsVisible);
    }

    [AvaloniaFact]
    public async Task CreateHalfStrip_FocusesFirstInlineCell()
    {
        // Creating a half-strip from this client (HSC) auto-focuses the strip's
        // first inline cell (h0) so the controller can type immediately without
        // clicking. Covers the embedded tab, popped-out window, and /vstrips/
        // webapp — all share this VStripsView / FlightStripControl.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView? view) = BootView(vm);

        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");
        await vm.CreateHalfStripAsync(bay, 0, []);
        Assert.Equal("HSC FAC1/GROUND/1", captured[^1].Command);

        // Simulate the server round-trip: incremental item first (creates the
        // VM and marks it for focus), then full-state placement (materializes
        // the FlightStripControl in rack 0) — the server's actual order.
        vm.ReconcileItems([NewHalfStripDto("HSTRIP_abc12345")]);
        vm.ReconcileFullState(SingleStripInGroundRack("HSTRIP_abc12345"));
        RealizeContainers(view);

        TextBox? h0 = FindVisibleField(view, "HSTRIP_abc12345", "h0");
        Assert.NotNull(h0);
        Assert.True(h0!.IsFocused, "First half-strip cell (h0) should be focused after create");
    }

    [AvaloniaFact]
    public async Task CreateSeparator_FocusesLabel()
    {
        // Creating a separator auto-focuses its single label field so the
        // controller can name the band immediately. Same VStripsView /
        // FlightStripControl as the desktop and webapp builds.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView? view) = BootView(vm);

        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");
        await vm.CreateSeparatorAsync(SeparatorStyle.Handwritten, bay, 0, index: null, label: null);
        Assert.StartsWith("SEP ", captured[^1].Command);

        vm.ReconcileItems([NewSeparatorDto("SEP_abc12345")]);
        vm.ReconcileFullState(SingleStripInGroundRack("SEP_abc12345"));
        RealizeContainers(view);

        TextBox? sep = FindVisibleField(view, "SEP_abc12345", "sep");
        Assert.NotNull(sep);
        Assert.True(sep!.IsFocused, "Separator label should be focused after create");
    }

    [AvaloniaFact]
    public async Task CreateBlank_FocusesFirstAnnotationCell()
    {
        // Creating a blank strip auto-focuses its first annotation cell (Tag "1")
        // — the top-left of the hand-annotation grid, the blank's first editable
        // field.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView? view) = BootView(vm);

        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");
        await vm.CreateBlankAsync(bay, 0, index: null);

        vm.ReconcileItems([NewBlankDto("BLANK_abc12345")]);
        vm.ReconcileFullState(SingleStripInGroundRack("BLANK_abc12345"));
        RealizeContainers(view);

        TextBox? cell = FindVisibleField(view, "BLANK_abc12345", "1");
        Assert.NotNull(cell);
        Assert.True(cell!.IsFocused, "First annotation cell of a blank strip should be focused after create");
    }

    [AvaloniaFact]
    public void NewHalfStrip_NotLocallyCreated_DoesNotStealFocus()
    {
        // A half-strip created elsewhere (no local HSC) arrives via the same
        // reconcile path but must NOT grab focus — that would interrupt the
        // controller mid-task.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView? view) = BootView(vm);

        vm.ReconcileItems([NewHalfStripDto("HSTRIP_remote01")]);
        vm.ReconcileFullState(SingleStripInGroundRack("HSTRIP_remote01"));
        RealizeContainers(view);

        TextBox? h0 = FindVisibleField(view, "HSTRIP_remote01", "h0");
        Assert.NotNull(h0);
        Assert.False(h0!.IsFocused, "A remotely-created half-strip must not steal focus");
    }

    // ── In-view Find (Ctrl+F) ────────────────────────────────────

    [AvaloniaFact]
    public void Find_CtrlFOpensBar_TypingHighlightsMatches_EscClosesAndClears()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["UAL111", "AAL222", "UAL333"],
                [],
            ]
        );
        (Window _, VStripsView? view) = BootView(vm);

        // Ctrl+F opens the find bar.
        view.RaiseEvent(
            new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.F,
                KeyModifiers = KeyModifiers.Control,
            }
        );
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.FindController.IsVisible);

        // Typing a query flags exactly the matching strips; one is the current match.
        view.FindController.Query = "UAL";
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.ItemsByIdForTests["UAL111"].IsFindMatch);
        Assert.True(vm.ItemsByIdForTests["UAL333"].IsFindMatch);
        Assert.False(vm.ItemsByIdForTests["AAL222"].IsFindMatch);
        Assert.Equal("1/2", view.FindController.MatchSummary);
        int currentCount = FindMatchCallsigns.Count(id => vm.ItemsByIdForTests[id].IsCurrentFindMatch);
        Assert.Equal(1, currentCount);

        // Next advances the current match.
        view.FindController.Next();
        Assert.Equal("2/2", view.FindController.MatchSummary);

        // Esc closes and clears every highlight.
        view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Assert.False(view.FindController.IsVisible);
        Assert.False(vm.ItemsByIdForTests["UAL111"].IsFindMatch);
        Assert.False(vm.ItemsByIdForTests["UAL333"].IsFindMatch);
        Assert.False(vm.ItemsByIdForTests["UAL333"].IsCurrentFindMatch);
    }

    [AvaloniaFact]
    public void FindButton_InTheZoomGroupLeftOfZoomOut_OpensTheFindBar()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        (Window _, VStripsView? view) = BootView(vm);

        Button? button = view.FindControl<Button>("FindButton");
        Assert.NotNull(button);
        StackPanel parent = Assert.IsType<StackPanel>(button.Parent);
        Assert.Same(button, parent.Children[0]);
        Button zoomOut = Assert.IsType<Button>(parent.Children[1]);
        Assert.Equal("Zoom out", ToolTip.GetTip(zoomOut));

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Find button size: {button.Bounds.Width}x{button.Bounds.Height}; zoom out size: {zoomOut.Bounds.Width}x{zoomOut.Bounds.Height}"
        );
        Assert.Equal(zoomOut.Bounds.Height, button.Bounds.Height);
        Assert.Equal(zoomOut.Bounds.Width, button.Bounds.Width);
        Assert.True(view.FindController.IsVisible);
        Assert.True(view.FindBar.IsKeyboardFocusWithin);
    }

    [AvaloniaFact]
    public async Task Find_IsScopedToSelectedBay_AndRefreshesOnBaySwitch()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("UAL111"), FullStrip("DAL999")]);
        vm.ReconcileFullState(
            new FlightStripsStateDto(
                PrinterItems: [],
                BayItems:
                [
                    new StripBayContentsDto(
                        "bay-gnd",
                        [
                            ["UAL111"],
                            [],
                        ]
                    ),
                    new StripBayContentsDto(
                        "bay-loc",
                        [
                            ["DAL999"],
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
        (Window _, VStripsView? view) = BootView(vm);

        StripBayViewModel gnd = vm.Bays.Single(b => b.BayId == "bay-gnd");
        StripBayViewModel loc = vm.Bays.Single(b => b.BayId == "bay-loc");
        await vm.SelectBayAsync(gnd);
        Dispatcher.UIThread.RunJobs();

        view.FindController.Open();
        view.FindController.Query = "UAL";
        Dispatcher.UIThread.RunJobs();

        // Only the strip in the shown bay is matched; the other bay is out of scope.
        Assert.True(vm.ItemsByIdForTests["UAL111"].IsFindMatch);
        Assert.False(vm.ItemsByIdForTests["DAL999"].IsFindMatch);
        Assert.Equal("1/1", view.FindController.MatchSummary);

        await vm.SelectBayAsync(loc);
        Dispatcher.UIThread.RunJobs();

        // Switching bays refreshes Find: the old bay's highlight clears and "UAL"
        // matches nothing in LOCAL.
        Assert.False(vm.ItemsByIdForTests["UAL111"].IsFindMatch);
        Assert.Equal("No matches", view.FindController.MatchSummary);
    }

    // ── Sticky-bottom scroll ─────────────────────────────────────

    [AvaloniaFact]
    public void StickyScroll_NewStripAtBottom_KeepsViewPinnedToBottom()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        // Enough strips to overflow the 400px window's rack viewport.
        string[] ids = [.. Enumerable.Range(0, 10).Select(i => $"S{i:D2}")];
        SeedStripsInBay(vm, "bay-gnd", [ids, []]);
        (Window _, VStripsView? view) = BootView(vm);

        ScrollViewer? sv = view.FindControl<ScrollViewer>("RacksScrollViewer");
        Assert.NotNull(sv);
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // The test only means something if the content actually overflows.
        Assert.True(sv!.Extent.Height > sv.Viewport.Height, $"content {sv.Extent.Height} must exceed viewport {sv.Viewport.Height}");

        // Scroll to the bottom.
        double maxBefore = sv.Extent.Height - sv.Viewport.Height;
        sv.Offset = new Vector(sv.Offset.X, maxBefore);
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(sv.Offset.Y >= maxBefore - 1.0);

        // A new strip arrives at the visual bottom (model index 0), growing the content.
        string[] grown = ["SNEW", .. ids];
        SeedStripsInBay(vm, "bay-gnd", [grown, []]);
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        double maxAfter = sv.Extent.Height - sv.Viewport.Height;
        Assert.True(maxAfter > maxBefore, "content should have grown after the new strip");
        Assert.True(sv.Offset.Y >= maxAfter - 1.0, $"offset {sv.Offset.Y} should stay pinned to the new bottom {maxAfter}");
    }

    [AvaloniaFact]
    public void StickyScroll_ScrolledUp_NewStripDoesNotYankToBottom()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        string[] ids = [.. Enumerable.Range(0, 10).Select(i => $"S{i:D2}")];
        SeedStripsInBay(vm, "bay-gnd", [ids, []]);
        (Window _, VStripsView? view) = BootView(vm);

        ScrollViewer? sv = view.FindControl<ScrollViewer>("RacksScrollViewer");
        Assert.NotNull(sv);
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(sv!.Extent.Height > sv.Viewport.Height);

        // User has scrolled up to the top to review older strips.
        sv.Offset = new Vector(sv.Offset.X, 0);
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        string[] grown = ["SNEW", .. ids];
        SeedStripsInBay(vm, "bay-gnd", [grown, []]);
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // The view stays where the controller left it — not yanked to the bottom.
        Assert.True(sv.Offset.Y <= 1.0, $"offset {sv.Offset.Y} should stay near the top");
    }

    // ── Helpers ──────────────────────────────────────────────────

    private static StripItemDto NewHalfStripDto(string id) =>
        new(id, AircraftId: null, IsDisconnected: false, StripItemType.HalfStripLeft, IsOffset: false, FieldValues: [""]);

    private static StripItemDto NewSeparatorDto(string id) =>
        new(id, AircraftId: null, IsDisconnected: false, StripItemType.HandwrittenSeparator, IsOffset: false, FieldValues: [""]);

    private static StripItemDto NewBlankDto(string id) =>
        new(id, AircraftId: null, IsDisconnected: false, StripItemType.BlankStrip, IsOffset: false, FieldValues: []);

    // Places a single strip id in bay-gnd rack 0 — type-agnostic, so half-strips,
    // separators, and blanks all reuse it for the full-state placement step.
    private static FlightStripsStateDto SingleStripInGroundRack(string id) =>
        new(
            PrinterItems: [],
            BayItems:
            [
                new StripBayContentsDto(
                    "bay-gnd",
                    [
                        [id],
                        [],
                    ]
                ),
            ],
            NewItemInPrinter: false,
            NewItemInArrivalPrinter: false,
            NewItemInBayId: null,
            ItemMovedOrCreatedBySessionId: null,
            AutoSortedRacks: []
        );

    private static TextBox? FindVisibleField(VStripsView view, string stripId, string tag)
    {
        FlightStripControl? stripControl = view.GetVisualDescendants()
            .OfType<FlightStripControl>()
            .SingleOrDefault(c => (c.DataContext as StripItemViewModel)?.Id == stripId);
        return stripControl?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => (t.Tag as string) == tag && t.IsEffectivelyVisible);
    }

    // Re-realizes nested ItemsControls (the per-rack strips host) and flushes
    // layout + dispatcher jobs after a post-boot reconcile, so a freshly-added
    // FlightStripControl materializes and its Loaded-priority focus job runs.
    internal static void RealizeContainers(VStripsView view)
    {
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        foreach (ItemsControl itemsControl in view.GetVisualDescendants().OfType<ItemsControl>())
        {
            itemsControl.ApplyTemplate();
            if (itemsControl.Presenter is ItemsPresenter presenter)
            {
                presenter.ApplyTemplate();
            }
        }
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    internal static (VStripsViewModel Vm, List<(string Callsign, string Command)> Captured) MakeVm()
    {
        var captured = new List<(string, string)>();
        var vm = new VStripsViewModel(
            new ServerConnection(),
            sendCommand: (cs, cmd, _) =>
            {
                captured.Add((cs, cmd));
                return Task.CompletedTask;
            },
            getUserInitials: null
        );
        return (vm, captured);
    }

    internal static FlightStripsConfigDto SimpleConfig() =>
        new(
            FacilityId: "FAC1",
            FacilityName: "Fresno ATCT",
            Bays: [new StripBayConfigDto("bay-gnd", "GROUND", 2, "FAC1"), new StripBayConfigDto("bay-loc", "LOCAL", 2, "FAC1")],
            SeparatorsLocked: false,
            UnderlyingAirports: [],
            EnableArrivalStrips: true,
            EnableSeparateArrDepPrinters: true
        );

    /// <summary>
    /// Two own bays plus one external bay (NCT) — used to exercise the
    /// "Scan to" submenu and the scanned-copy footgun gate. External bays
    /// flow through to <c>StripBayViewModel.IsExternal</c>, which is what
    /// the context menu filters on.
    /// </summary>
    private static FlightStripsConfigDto ConfigWithExternalBay() =>
        new(
            FacilityId: "FAC1",
            FacilityName: "Fresno ATCT",
            Bays:
            [
                new StripBayConfigDto("bay-gnd", "GROUND", 2, "FAC1"),
                new StripBayConfigDto("bay-loc", "LOCAL", 2, "FAC1"),
                new StripBayConfigDto("bay-ext", "NCT", 5, "NCT", IsExternal: true),
            ],
            SeparatorsLocked: false,
            UnderlyingAirports: [],
            EnableArrivalStrips: true,
            EnableSeparateArrDepPrinters: true
        );

    /// <summary>Eight own bays — wide enough to overflow any narrow header.</summary>
    internal static FlightStripsConfigDto ManyBaysConfig() =>
        new(
            FacilityId: "FAC1",
            FacilityName: "Fresno ATCT",
            Bays: [.. Enumerable.Range(1, 8).Select(i => new StripBayConfigDto($"bay-{i}", $"BAY {i}", 2, "FAC1"))],
            SeparatorsLocked: false,
            UnderlyingAirports: [],
            EnableArrivalStrips: true,
            EnableSeparateArrDepPrinters: true
        );

    internal static StripItemDto FullStrip(string id) =>
        new(id, id, IsDisconnected: false, StripItemType.DepartureStrip, IsOffset: false, FieldValues: [id, "", "B738/L"]);

    // Seeds a set of full strips into bayId's racks at the positions given by
    // rackStrips (outer = rack index, inner = strip ids in model order bottom-up).
    internal static void SeedStripsInBay(VStripsViewModel vm, string bayId, string[][] rackStrips) =>
        SeedStripsInBay(vm, bayId, rackStrips, autoSortedRows: []);

    // As above, with the rows (positions in rackStrips) the server reports as auto-sorted.
    internal static void SeedStripsInBay(VStripsViewModel vm, string bayId, string[][] rackStrips, int[] autoSortedRows)
    {
        string[] flatIds = [.. rackStrips.SelectMany(r => r)];
        vm.ReconcileItems([.. flatIds.Select(FullStrip)]);
        vm.ReconcileFullState(
            new FlightStripsStateDto(
                PrinterItems: [],
                BayItems: [new StripBayContentsDto(bayId, rackStrips)],
                NewItemInPrinter: false,
                NewItemInArrivalPrinter: false,
                NewItemInBayId: null,
                ItemMovedOrCreatedBySessionId: null,
                AutoSortedRacks: autoSortedRows.Length > 0 ? new Dictionary<string, int[]> { [bayId] = autoSortedRows } : []
            )
        );
    }

    private static List<string?> ExtractHeaders(MenuFlyout menu) => [.. menu.Items.OfType<MenuItem>().Select(i => i.Header as string)];

    private const string AutoSortHeader = "Auto-sort this rack";

    private static MenuItem AutoSortItem(MenuFlyout menu) => menu.Items.OfType<MenuItem>().Single(m => m.Header as string == AutoSortHeader);

    // Raises the item's click and drains the async handler until the capture holds the expected count.
    private static async Task ClickAndDrain(MenuItem item, List<(string Callsign, string Command)> captured, int expectedCount)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        for (int i = 0; i < 4 && captured.Count < expectedCount; i++)
        {
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // The top auto-sort banner drawn in the given rack's column.
    private static List<Border> Banners(VStripsView view, StripRackViewModel rack)
    {
        Border rackBorder = view.GetVisualDescendants().OfType<Border>().Single(b => ReferenceEquals(b.Tag, rack));
        return [.. rackBorder.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("autoSortBanner"))];
    }

    // ApplyBayConfig posts to the dispatcher. Under an Avalonia.Headless test
    // that's fine — RunJobs flushes. The reflection path in the unit-test MakeVm
    // exists for non-Avalonia tests and is not needed here.
    internal static void SeedBays(VStripsViewModel vm, FlightStripsConfigDto config)
    {
        vm.ApplyBayConfig(config);
        Dispatcher.UIThread.RunJobs();
    }

    internal static (Window window, VStripsView view) BootView(VStripsViewModel vm) => BootView(vm, width: 1000);

    internal static (Window window, VStripsView view) BootView(VStripsViewModel vm, double width)
    {
        var view = new VStripsView { DataContext = vm };
        var window = new Window
        {
            Width = width,
            Height = 400,
            Content = view,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        // Realize the bay ItemsControl — without this the DataTemplate containers
        // may not be instantiated yet, and GetVisualDescendants misses them.
        foreach (ItemsControl itemsControl in view.GetVisualDescendants().OfType<ItemsControl>())
        {
            itemsControl.ApplyTemplate();
            if (itemsControl.Presenter is ItemsPresenter presenter)
            {
                presenter.ApplyTemplate();
            }
        }
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }
}
