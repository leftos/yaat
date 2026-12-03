using Xunit;
using Xunit.Sdk;

namespace Yaat.Client.UI.Tests.Helpers;

// Awaits a task a passing run always finishes, under a hang guard minutes long that only a broken product reaches: on expiry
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
        catch (TimeoutException)
        {
            throw new XunitException($"hung: {what} did not finish within the 5-minute hang guard");
        }
    }
}
