using Xunit;
using Yaat.SpeechSandbox;

namespace Yaat.Client.Tests;

/// <summary>The sandbox's <c>--sherpa-smoke</c> mode, which the macOS release check runs on an Intel machine.</summary>
public sealed class SherpaSmokeTests
{
    [Fact]
    public void The_Native_Library_Loads_And_The_Mode_Returns_Zero() => Assert.Equal(0, SherpaSmoke.Run());
}
