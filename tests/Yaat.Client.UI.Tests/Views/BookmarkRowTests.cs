using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>A row of the timeline bar's Bookmarks list shows its whole text, wrapped inside the flyout's width.</summary>
public sealed class BookmarkRowTests
{
    private const double FlyoutWidth = 280;

    [AvaloniaFact]
    public void ALongAiBookmark_WrapsAndShowsItsWholeText()
    {
        using var harness = TimelineTestHarness.BootInPlayback();
        harness.Vm.ApplyBookmarks([new TimelineBookmarkDto("bm-0", 10, "SWA969: AI OAK_GND: aircraft not moving for 3 minutes", null)]);
        harness.Settle();
        Button open = harness.Window.FindControl<Button>("BookmarksButton") ?? throw new InvalidOperationException("No BookmarksButton");
        var flyout = (Flyout)open.Flyout!;

        flyout.ShowAt(open);
        harness.Settle();
        try
        {
            var content = (Control)flyout.Content!;
            content.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            TextBlock row = content
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(t => t.Text?.Contains("OAK_GND", StringComparison.Ordinal) == true);

            // A string as a button's content is an AccessText, which reads "_" as an access key and does not draw it.
            Assert.IsNotType<AccessText>(row);
            Assert.Equal(harness.Vm.Bookmarks[0].ListLabel, row.Text);
            TextBlock rename = content.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "✎");
            Assert.Equal(rename.FontSize, row.FontSize);
            Assert.Equal(TextWrapping.Wrap, row.TextWrapping);
            Assert.Equal(TextTrimming.None, row.TextTrimming);
            Assert.True(row.TextLayout.TextLines.Count > 1, "The row is laid out on one line.");
            Assert.InRange(row.Bounds.Width, 1, FlyoutWidth);
        }
        finally
        {
            flyout.Hide();
        }
    }
}
