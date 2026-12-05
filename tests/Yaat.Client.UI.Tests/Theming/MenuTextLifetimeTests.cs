using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.ContextMenus;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>
/// A menu text element bound through <see cref="MenuText"/> must not be kept alive by the application's resource events
/// once the menu is gone.
/// </summary>
public class MenuTextLifetimeTests
{
    [AvaloniaFact]
    public void BoundTextBlock_IsCollectedOnceDropped()
    {
        WeakReference weak = Build();
        for (int i = 0; (i < 5) && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(weak.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Build()
    {
        TextBlock text = new TextBlock { Text = "x" }.UseBody();
        TextBlock small = new TextBlock { Text = "y" }
            .UseSmall()
            .UseSmallTracking(0.05);
        _ = small;
        return new WeakReference(text);
    }
}
