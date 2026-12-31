using Xunit;
using Yaat.SpeechSandbox;

namespace Yaat.Client.Tests;

/// <summary>Which engine choices <c>--atc-ouroboros --update-baseline</c> takes: the default one only.</summary>
public sealed class AtcOuroborosUpdateBaselineTests
{
    [Fact]
    public void ParseArgs_Takes_Update_Baseline_For_The_Default_Engine()
    {
        AtcOuroborosRunner.Options? options = AtcOuroborosRunner.ParseArgs(["--update-baseline"]);

        Assert.NotNull(options);
        Assert.True(options.UpdateBaseline);
    }

    [Theory]
    [InlineData("--stt", "openai:m")]
    [InlineData("--stt", "sherpa:m", "--decoding", "beam")]
    public void ParseArgs_Refuses_Update_Baseline_For_Another_Engine(params string[] engineArgs) =>
        Assert.Null(AtcOuroborosRunner.ParseArgs([.. engineArgs, "--update-baseline"]));
}
