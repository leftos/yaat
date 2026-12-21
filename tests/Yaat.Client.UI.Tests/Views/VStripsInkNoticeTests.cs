using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.VStrips;

namespace Yaat.Client.UI.Tests.Views;

// The pen ink colour row in the strip menu and the "strip is full" notice: what the menu offers, what a swatch click
// sets, where the callout and its tail sit, and how a second notice replaces the first.
public class VStripsInkNoticeTests
{
    [AvaloniaFact]
    public void StripMenu_FullStrip_HasInkColourItem_WithFourSwatches_BeforeTheDeleteSeparator()
    {
        (VStripsViewModel vm, VStripsView view, Window window) = Boot();
        try
        {
            MenuFlyout menu = view.BuildStripContextMenu(vm.ItemsByIdForTests["S1"], vm);
            MenuItem item = InkItem(menu);
            StackPanel header = Assert.IsType<StackPanel>(item.Header);
            Assert.Equal("PEN INK", Assert.IsType<TextBlock>(header.Children[0]).Text);
            Assert.Equal(4, SwatchRow(item).Children.OfType<Button>().Count());

            List<object?> items = [.. menu.Items];
            int ink = items.IndexOf(item);
            int separator = items.FindIndex(ink + 1, o => o is Separator);
            int delete = items.FindIndex(o => (o as MenuItem)?.Header as string == "Delete");
            Assert.True(ink >= 0, "the strip menu has no ink colour item");
            Assert.True(separator > ink, "the ink colour item does not sit before the separator");
            Assert.True(delete > separator, "the separator does not sit before Delete");
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void ClickingTheThirdSwatch_SetsTheInkColourIndexToTwo()
    {
        (VStripsViewModel vm, VStripsView view, Window window) = Boot();
        try
        {
            Assert.Equal(0, vm.InkColourIndex);
            MenuItem item = InkItem(view.BuildStripContextMenu(vm.ItemsByIdForTests["S1"], vm));

            Button swatch = Assert.IsType<Button>(SwatchRow(item).Children[2]);
            swatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, vm.InkColourIndex);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void EmptyRackMenu_HasNoInkColourItem()
    {
        (VStripsViewModel vm, VStripsView _, Window window) = Boot();
        try
        {
            StripRackViewModel rack = vm.Bays.Single(b => b.BayId == "bay-gnd").Racks[0];
            MenuFlyout? menu = VStripsView.BuildEmptyRackMenu(rack, vm);
            Assert.NotNull(menu);
            Assert.DoesNotContain(menu!.Items.OfType<MenuItem>(), i => i.Name == "InkColourItem");
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => InkHeaderText(i) == "PEN INK");
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void ShowInkNotice_PutsTheCalloutAboveTheStrip_WithItsTailOnThePenPoint()
    {
        (VStripsViewModel _, VStripsView view, Window window) = Boot();
        try
        {
            FlightStripControl strip = StripControl(view, "S1");
            Canvas layer = view.FindControl<Canvas>("InkNoticeLayer")!;
            Canvas callout = view.FindControl<Canvas>("InkNoticeCallout")!;
            Border notice = view.FindControl<Border>("InkNotice")!;
            TextBlock text = view.FindControl<TextBlock>("InkNoticeText")!;
            Polygon tail = view.FindControl<Polygon>("InkNoticeTail")!;
            var atInStrip = new Point(100, 30);

            view.ShowInkNotice(strip, atInStrip, VStripsView.InkFullNotice);
            view.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();

            Assert.True(callout.IsVisible);
            Assert.Contains(notice, callout.Children);
            Assert.Contains(tail, callout.Children);
            DoubleTransition fade = Assert.IsType<DoubleTransition>(Assert.Single(callout.Transitions!));
            Assert.Equal("Opacity", fade.Property?.Name);
            Assert.Equal(TimeSpan.FromMilliseconds(150), fade.Duration);
            Assert.Equal("Strip full: 64 pen strokes is the limit", text.Text);

            double stripTop = strip.TranslatePoint(new Point(0, 0), layer)!.Value.Y;
            double bottom = notice.TranslatePoint(new Point(0, notice.Bounds.Height), layer)!.Value.Y;
            Assert.True(bottom <= stripTop, $"callout bottom {bottom} is below the strip top {stripTop}");

            double expected = strip.TranslatePoint(atInStrip, layer)!.Value.X;
            double tip = tail.TranslatePoint(new Point(5, 0), layer)!.Value.X;
            Assert.InRange(tip, expected - 1.0, expected + 1.0);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void TheHideTimer_FadesTheCalloutOut_AndThenHidesIt()
    {
        (VStripsViewModel _, VStripsView view, Window window) = Boot();
        try
        {
            var scheduler = new FakeLongPressScheduler();
            view.UseLongPressScheduler(scheduler);
            Canvas callout = view.FindControl<Canvas>("InkNoticeCallout")!;

            view.ShowInkNotice(StripControl(view, "S1"), new Point(100, 30), VStripsView.InkFullNotice);
            Assert.True(callout.IsVisible);

            // The hold ends: the 150 ms fade-out begins and schedules its own end; that end takes the callout away.
            scheduler.Fire();
            Assert.True(callout.IsVisible, "the hold's end hid the callout instead of fading it out");
            Assert.True(scheduler.ScheduleCount > 1, "the hold's end did not schedule the fade-out's end");

            scheduler.Fire();
            Assert.False(callout.IsVisible);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void ASecondNotice_ReplacesTheText_AndOnlyItsOwnHideTakesEffect()
    {
        (VStripsViewModel _, VStripsView view, Window window) = Boot();
        try
        {
            var scheduler = new FakeLongPressScheduler();
            view.UseLongPressScheduler(scheduler);
            Canvas callout = view.FindControl<Canvas>("InkNoticeCallout")!;
            TextBlock text = view.FindControl<TextBlock>("InkNoticeText")!;
            FlightStripControl strip = StripControl(view, "S1");

            view.ShowInkNotice(strip, new Point(100, 30), "first");
            view.ShowInkNotice(strip, new Point(120, 40), VStripsView.InkFullNotice);
            Assert.Equal("Strip full: 64 pen strokes is the limit", text.Text);

            // The replaced notice's hide is stale: it leaves the newest notice alone.
            scheduler.Fire(0);
            Assert.True(callout.IsVisible);

            scheduler.Fire(1);
            Assert.True(callout.IsVisible);
            scheduler.Fire();
            Assert.False(callout.IsVisible);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void DetachedAndReattachedView_LeavesNoCalloutUp()
    {
        (VStripsViewModel _, VStripsView view, Window window) = Boot();
        try
        {
            var scheduler = new FakeLongPressScheduler();
            view.UseLongPressScheduler(scheduler);
            Canvas callout = view.FindControl<Canvas>("InkNoticeCallout")!;
            view.ShowInkNotice(StripControl(view, "S1"), new Point(100, 30), VStripsView.InkFullNotice);
            Assert.True(callout.IsVisible);

            // A split-mode change rebuilds the host with the same control, detaching and re-attaching it.
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            window.Content = view;
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.False(callout.IsVisible, "the notice came back with the re-attached view");

            // The hide the old attachment had scheduled does nothing to the new one.
            scheduler.Fire();
            Assert.False(callout.IsVisible);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void APointNearTheRightEdge_KeepsTheBodyInsideTheView_AndTheTailOnThePoint()
    {
        (VStripsViewModel _, VStripsView view, Window window) = Boot(width: 400);
        try
        {
            FlightStripControl strip = StripControl(view, "S1");
            Canvas layer = view.FindControl<Canvas>("InkNoticeLayer")!;
            Border notice = view.FindControl<Border>("InkNotice")!;
            Polygon tail = view.FindControl<Polygon>("InkNoticeTail")!;
            var atInStrip = new Point(strip.Bounds.Width - 2, 30);

            view.ShowInkNotice(strip, atInStrip, VStripsView.InkFullNotice);
            view.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();

            double right = notice.TranslatePoint(new Point(notice.Bounds.Width, 0), layer)!.Value.X;
            Assert.True(right <= layer.Bounds.Width - 4 + 0.5, $"callout right {right} overflows the view width {layer.Bounds.Width}");

            double expected = strip.TranslatePoint(atInStrip, layer)!.Value.X;
            double tip = tail.TranslatePoint(new Point(5, 0), layer)!.Value.X;
            Assert.InRange(tip, expected - 1.0, expected + 1.0);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void PickingASwatchThroughTheShownMenu_ClosesIt()
    {
        (VStripsViewModel vm, VStripsView view, Window window) = Boot();
        try
        {
            StripItemViewModel strip = vm.ItemsByIdForTests["S1"];
            MenuFlyout menu = view.ShowStripContextMenu(view, strip, vm, new Point(10, 10));
            Assert.True(menu.IsOpen);

            Button swatch = Assert.IsType<Button>(SwatchRow(InkItem(menu)).Children[2]);
            swatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(menu.IsOpen);
            Assert.Equal(2, vm.InkColourIndex);
        }
        finally
        {
            Close(window);
        }
    }

    // The ink row stays a menu item (a flyout wraps every other control in one), but it acts as a plain section: the
    // pointer over its label or between its swatches does not highlight it, and a click there leaves the menu open
    // with the colour unchanged.
    [AvaloniaFact]
    public void HoverAndClickOnTheInkRowOffTheSwatches_LeaveTheMenuOpenAndUnhighlighted()
    {
        (VStripsViewModel vm, VStripsView view, Window window) = Boot();
        try
        {
            MenuFlyout menu = view.ShowStripContextMenu(view, vm.ItemsByIdForTests["S1"], vm, new Point(10, 10));
            Dispatcher.UIThread.RunJobs();
            MenuItem item = InkItem(menu);
            TopLevel root = TopLevel.GetTopLevel(item)!;
            Border layoutRoot = item.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_LayoutRoot");
            TextBlock label = Assert.IsType<TextBlock>(Assert.IsType<StackPanel>(item.Header).Children[0]);
            Button first = Assert.IsType<Button>(SwatchRow(item).Children[0]);
            Point onLabel = label.TranslatePoint(new Point(4, label.Bounds.Height / 2), root)!.Value;
            Point betweenSwatches = first.TranslatePoint(new Point(first.Bounds.Width + 4, first.Bounds.Height / 2), root)!.Value;

            Point[] spots = [onLabel, betweenSwatches];
            foreach (Point at in spots)
            {
                root.MouseMove(at);
                Dispatcher.UIThread.RunJobs();
                Assert.True(IsClear(layoutRoot.Background), $"the ink row highlighted under the pointer at {at}");
                root.MouseDown(at, MouseButton.Left);
                root.MouseUp(at, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.True(menu.IsOpen, $"a click on the ink row at {at} closed the menu");
                Assert.True(IsClear(layoutRoot.Background), $"the ink row highlighted after a click at {at}");
            }

            Assert.Equal(0, vm.InkColourIndex);
        }
        finally
        {
            Close(window);
        }
    }

    // Enter on the ink row, the plain section's keyboard click, leaves the menu open with the colour unchanged.
    [AvaloniaFact]
    public void EnterOnTheInkRow_LeavesTheMenuOpenAndTheColourUnchanged()
    {
        (VStripsViewModel vm, VStripsView view, Window window) = Boot();
        try
        {
            MenuFlyout menu = view.ShowStripContextMenu(view, vm.ItemsByIdForTests["S1"], vm, new Point(10, 10));
            Dispatcher.UIThread.RunJobs();
            MenuItem item = InkItem(menu);
            Assert.True(item.Focus(), "precondition: the ink row took no focus");
            Dispatcher.UIThread.RunJobs();

            TopLevel.GetTopLevel(item)!.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.True(menu.IsOpen, "Enter on the ink row closed the menu");
            Assert.Equal(0, vm.InkColourIndex);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void ClickingASwatch_MovesTheSelectionRingToIt()
    {
        (VStripsViewModel vm, VStripsView view, Window window) = Boot();
        try
        {
            MenuItem item = InkItem(view.BuildStripContextMenu(vm.ItemsByIdForTests["S1"], vm));
            List<Button> swatches = [.. SwatchRow(item).Children.OfType<Button>()];

            Assert.NotEqual(Brushes.Transparent, RingOf(swatches[0]));
            Assert.Equal(Brushes.Transparent, RingOf(swatches[2]));

            swatches[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Brushes.Transparent, RingOf(swatches[0]));
            Assert.NotEqual(Brushes.Transparent, RingOf(swatches[2]));
        }
        finally
        {
            Close(window);
        }
    }

    private static (VStripsViewModel Vm, VStripsView View, Window Window) Boot(double width = 1000)
    {
        (VStripsViewModel vm, List<(string Callsign, string Command)> _) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        VStripsViewInteractionTests.SeedStripsInBay(
            vm,
            "bay-gnd",
            [
                ["S1"],
                [],
            ]
        );
        (Window window, VStripsView view) = VStripsViewInteractionTests.BootView(vm, width);
        return (vm, view, window);
    }

    private static bool IsClear(IBrush? brush) => (brush is null) || (brush is ISolidColorBrush { Color.A: 0 });

    private static IBrush? RingOf(Button swatch) => (swatch.Content as Border)?.BorderBrush;

    private static void Close(Window window)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static FlightStripControl StripControl(VStripsView view, string stripId) =>
        view.GetVisualDescendants()
            .OfType<FlightStripControl>()
            .Single(c =>
                ((c.DataContext as StripItemViewModel)?.Id == stripId)
                && c.GetVisualAncestors().OfType<Border>().Any(b => b.Tag is StripRackViewModel)
            );

    private static MenuItem InkItem(MenuFlyout menu) => menu.Items.OfType<MenuItem>().Single(i => i.Name == "InkColourItem");

    private static StackPanel SwatchRow(MenuItem item) => Assert.IsType<StackPanel>(Assert.IsType<StackPanel>(item.Header).Children[1]);

    private static string? InkHeaderText(MenuItem item) => (item.Header as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text;
}
