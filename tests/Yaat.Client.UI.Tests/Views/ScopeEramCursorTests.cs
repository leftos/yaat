using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// CRC's ERAM cursor on the Scope canvas (YAAT-4059): the pointer is the ERAM cursor at CURSOR SIZE while the template is
/// ERAM's and the default under STARS, a size change swaps it, the heading-vector and draw-route crosses override it and ending
/// them restores it; and the cursor image's pixels: the white square, its ticks, its black edge and its centred hotspot.
/// </summary>
public class ScopeEramCursorTests
{
    private static (ScopeCanvas Canvas, Window Window) Show()
    {
        var canvas = new ScopeCanvas();
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = canvas,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (canvas, window);
    }

    [AvaloniaFact]
    public void TheEramTemplate_SetsTheEramCursor_AndStarsClearsIt()
    {
        (ScopeCanvas canvas, Window window) = Show();
        try
        {
            canvas.TemplateId = ScopeTemplates.StarsId;
            Assert.Null(canvas.Cursor);

            canvas.TemplateId = ScopeTemplates.EramId;
            Assert.Same(EramCursor.Of(canvas.EramCursorSize), canvas.Cursor);

            canvas.TemplateId = ScopeTemplates.StarsId;
            Assert.Null(canvas.Cursor);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ACursorSizeChange_SwapsTheEramCursor()
    {
        (ScopeCanvas canvas, Window window) = Show();
        try
        {
            canvas.TemplateId = ScopeTemplates.EramId;
            canvas.EramCursorSize = 1;
            Assert.Same(EramCursor.Of(1), canvas.Cursor);

            canvas.EramCursorSize = 3;
            Assert.Same(EramCursor.Of(3), canvas.Cursor);
            Assert.NotSame(EramCursor.Of(1), canvas.Cursor);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheHeadingVectorCross_OverridesTheEramCursor_AndEndingItRestoresIt()
    {
        (ScopeCanvas canvas, Window window) = Show();
        try
        {
            canvas.TemplateId = ScopeTemplates.EramId;
            canvas.EnterHeadingVector("UAL238", new Point(100, 100));
            Assert.Same(ScopeCanvas.HeadingVectorCursor, canvas.Cursor);

            canvas.CancelHeadingVector();
            Assert.Same(EramCursor.Of(canvas.EramCursorSize), canvas.Cursor);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheDrawRouteCross_OverridesTheEramCursor_AndEndingItRestoresIt()
    {
        (ScopeCanvas canvas, Window window) = Show();
        try
        {
            canvas.TemplateId = ScopeTemplates.EramId;
            var route = new DrawRouteState(() => null, (_, _, _) => Task.CompletedTask);
            canvas.DrawRoute = route;
            Assert.Same(EramCursor.Of(canvas.EramCursorSize), canvas.Cursor);

            route.Enter("UAL238");
            Assert.Same(ScopeCanvas.DrawRouteCursor, canvas.Cursor);

            route.Cancel();
            Assert.Same(EramCursor.Of(canvas.EramCursorSize), canvas.Cursor);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// The cursor at <paramref name="size"/>: a <paramref name="side"/> px image whose white square spans
    /// <paramref name="lo"/> to its mirror, a 3 px white tick out of each side's middle, black edging outside the white, and the
    /// square centred on the hotspot pixel (side / 2).
    /// </summary>
    [Theory]
    [InlineData(1, 17, 4)]
    [InlineData(3, 25, 6)]
    public void PixelsOf_DrawsTheSquareAndTicks_CentredOnTheHotspot(int size, int side, int lo)
    {
        byte[,] pixels = EramCursor.PixelsOf(size);
        int hi = side - 1 - lo;
        int mid = side / 2;

        Assert.Equal(side, EramCursor.SideOf(size));
        Assert.Equal(side, pixels.GetLength(0));
        Assert.Equal(side, pixels.GetLength(1));
        Assert.Equal(2 * mid, lo + hi);
        for (int i = lo; i <= hi; i++)
        {
            Assert.Equal(1, pixels[lo, i]);
            Assert.Equal(1, pixels[hi, i]);
            Assert.Equal(1, pixels[i, lo]);
            Assert.Equal(1, pixels[i, hi]);
        }

        for (int t = 1; t <= 3; t++)
        {
            Assert.Equal(1, pixels[mid, lo - t]);
            Assert.Equal(1, pixels[mid, hi + t]);
            Assert.Equal(1, pixels[lo - t, mid]);
            Assert.Equal(1, pixels[hi + t, mid]);
        }

        Assert.Equal(0, pixels[mid, mid]);
        Assert.Equal(2, pixels[mid, lo - 4]);
        Assert.Equal(2, pixels[lo - 1, lo + 1]);
        Assert.Equal(2, pixels[lo + 1, lo + 1]);
        Assert.Equal(0, pixels[0, 0]);
    }
}
