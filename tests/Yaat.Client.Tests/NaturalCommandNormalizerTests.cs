using Xunit;
using Yaat.Client.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.Speech;

namespace Yaat.Client.Tests;

public sealed class NaturalCommandNormalizerTests
{
    private readonly PhraseologyCommandMapper _ruleMapper = new();

    [Fact]
    public async Task TryNormalizeAsync_RuleMappedSoloPhrase_ReturnsDispatchableCanonical()
    {
        var context = new SpeechContext(["SWA123"], [], string.Empty);

        NaturalCommandNormalization? result = await NaturalCommandNormalizer.TryNormalizeAsync(
            "southwest one two three descend and maintain five thousand",
            context,
            _ruleMapper,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal("SWA123", result.Callsign);
        Assert.Equal("DM 5000", result.CanonicalCommand);
        Assert.Equal("SWA123 DM 5000", result.CommandText);
        Assert.NotNull(CommandSchemeParser.ParseCompound(result.CanonicalCommand, CommandScheme.Default()));
    }

    [Fact]
    public async Task TryNormalizeAsync_UnmappedPhraseWithoutCallsign_ReturnsNull()
    {
        var context = new SpeechContext(["SWA123"], [], string.Empty);

        NaturalCommandNormalization? result = await NaturalCommandNormalizer.TryNormalizeAsync(
            "hello there",
            context,
            _ruleMapper,
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task TryNormalizeAsync_UnmappedPhraseWithCallsign_KeepsTheCallsignAndTheText()
    {
        NaturalCommandNormalization? result = await NaturalCommandNormalizer.TryNormalizeAsync(
            "southwest one two three turn left hitting bravo",
            new SpeechContext(["SWA123"], [], string.Empty),
            _ruleMapper,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal("SWA123", result.Callsign);
        Assert.Equal("turn left hitting bravo", result.CanonicalCommand);
        Assert.Null(CommandSchemeParser.ParseCompound(result.CanonicalCommand, CommandScheme.Default()));
    }
}
