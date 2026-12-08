using Xunit;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

// Coverage for MenuPopups.RunSubmitAsync, the seam both code-built text-entry popups run their submit through: a
// failure from the submit lands in the log instead of escaping the popup's async void event handler into the
// dispatcher, and a successful submit still receives exactly the text the popup collected.
public class PopupSubmitTests
{
    [Fact]
    public async Task RunSubmitAsync_WhenSubmitThrows_CompletesWithoutThrowing()
    {
        await MenuPopups.RunSubmitAsync(
            async _ =>
            {
                await Task.Yield();
                throw new InvalidOperationException("the submit failed");
            },
            "TAXI A BERKS",
            "input"
        );
    }

    [Fact]
    public async Task RunSubmitAsync_PassesTheText()
    {
        string? submitted = null;

        await MenuPopups.RunSubmitAsync(
            text =>
            {
                submitted = text;
                return Task.CompletedTask;
            },
            "TAXI A BERKS",
            "input"
        );

        Assert.Equal("TAXI A BERKS", submitted);
    }
}
