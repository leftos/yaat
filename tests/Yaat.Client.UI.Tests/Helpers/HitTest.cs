using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Yaat.Client.UI.Tests.Helpers;

// Renders frames until the point's hit test reaches the target. Hit testing reads the compositor's last processed frame, and a
// batch committed while an earlier one is unprocessed waits a frame, so a laid-out control can reach the hit test a tick later.
internal static class HitTest
{
    private const int HangGuardFrames = 100;

    internal static void RenderUntilHit(Window window, Point point, Visual target)
    {
        for (int frames = 0; (window.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors().Contains(target) != true; frames++)
        {
            Assert.True(
                frames < HangGuardFrames,
                $"After {HangGuardFrames} frames, {point} still hits {window.InputHitTest(point)?.GetType().Name ?? "nothing"}, "
                    + $"not the {target.GetType().Name}."
            );
            Render();
        }
    }

    /// <summary>Renders frames until the compositor has processed a batch requested after this call.</summary>
    internal static void RenderUntilProcessed(Window window)
    {
        Task processed = ElementComposition.GetElementVisual(window)!.Compositor.RequestCompositionBatchCommitAsync().Processed;
        for (int frames = 0; !processed.IsCompleted; frames++)
        {
            Assert.True(frames < HangGuardFrames, "hung: the laid-out scene was never processed");
            Render();
        }
    }

    internal static void Render()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
}
