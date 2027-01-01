using Xunit;
using Xunit.Sdk;

namespace Yaat.Client.UI.Tests.Helpers;

// Waits for something a passing run always reaches, under a hang guard minutes long that only a broken product reaches: on expiry
// it fails as hung, never as slow.
internal static class HangGuard
{
    internal static readonly TimeSpan Bound = TimeSpan.FromMinutes(5);

    internal static async Task AwaitOrHangAsync(Task task, string what)
    {
        try
        {
            await task.WaitAsync(Bound, TestContext.Current.CancellationToken);
        }
        catch (TimeoutException) when (!task.IsCompleted)
        {
            throw new XunitException($"hung: {what} did not finish within the 5-minute hang guard");
        }
    }

    internal static async Task<T> AwaitOrHangAsync<T>(Task<T> task, string what)
    {
        await AwaitOrHangAsync((Task)task, what);
        return await task;
    }

    // For a state that only a pumped UI thread reaches, with no task to await.
    internal static async Task UntilAsync(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow + Bound;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"hung: {what} did not happen within the 5-minute hang guard");
            MainWindowHost.Pump();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
