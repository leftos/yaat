using Xunit;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Tests.ViewModels;

/// <summary>
/// The status line of an auto-join on a RoomAvailableForCid push: a pull names the room and the puller, any other
/// auto-join (a restore, another tab) names the room alone.
/// </summary>
public class AutoJoinStatusTextTests
{
    [Fact]
    public void APull_NamesTheRoomAndThePuller() =>
        Assert.Equal("Pulled into (ZOA) AB's Room by MT", MainViewModel.AutoJoinStatusText("(ZOA) AB's Room", "MT"));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void AnAutoJoinWithNoPuller_NamesTheRoomAlone(string? pulledBy) =>
        Assert.Equal("Joined (ZOA) AB's Room", MainViewModel.AutoJoinStatusText("(ZOA) AB's Room", pulledBy));
}
