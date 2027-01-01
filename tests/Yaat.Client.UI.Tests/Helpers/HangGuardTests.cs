using Xunit;

namespace Yaat.Client.UI.Tests.Helpers;

public sealed class HangGuardTests
{
    [Fact]
    public async Task ATaskThatFaultedWithATimeout_ComesThroughAsItself()
    {
        var faulted = Task.FromException(new TimeoutException("from the task"));

        TimeoutException thrown = await Assert.ThrowsAsync<TimeoutException>(() => HangGuard.AwaitOrHangAsync(faulted, "the operation"));

        Assert.Equal("from the task", thrown.Message);
    }
}
