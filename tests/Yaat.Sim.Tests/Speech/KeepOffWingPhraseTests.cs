using Xunit;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests.Speech;

/// <summary>"Keep traffic off your left wing" by voice: KEEP L and KEEP R, with the traffic named or not.</summary>
public class KeepOffWingPhraseTests
{
    public KeepOffWingPhraseTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("keep traffic off your left wing", "KEEP L")]
    [InlineData("keep the traffic off your right wing", "KEEP R")]
    [InlineData("keep that traffic to your left", "KEEP L")]
    [InlineData("keep traffic off your left", "KEEP L")]
    [InlineData("keep united four fifty six off your left wing", "KEEP L UAL456")]
    public void KeepOffWing_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, MapContext.Empty);

        Assert.Equal(expected, result?.CanonicalCommand);
        Assert.Null(result!.Callsign);
    }

    [Fact]
    public void NamedTraffic_OnFrequency_IsTheTraffic()
    {
        MapResult? result = PhraseologyMapper.Map("keep united four fifty six off your left wing", OnFrequency("UAL456"));

        Assert.Equal("KEEP L UAL456", result?.CanonicalCommand);
        Assert.Null(result!.Callsign);
    }

    [Fact]
    public void AddressedAircraft_AndNamedTraffic_AreToldApart()
    {
        MapResult? result = PhraseologyMapper.Map(
            "november eight zero zulu uniform keep american twenty two thirty one off your right wing",
            MapContext.Empty
        );

        Assert.Equal("KEEP R AAL2231", result?.CanonicalCommand);
        Assert.Equal("N80ZU", result!.Callsign);
    }

    [Theory]
    [InlineData("traffic off your left three miles a cessna")]
    [InlineData("keep traffic off your left three miles a cessna")]
    public void PositionWithMiles_StaysTheAdvisory(string transcript) =>
        Assert.Equal("RTIS L 3 cessna", PhraseologyMapper.Map(transcript, MapContext.Empty)?.CanonicalCommand);

    [Theory]
    [InlineData("keep the boeing seven three seven off your left wing")]
    [InlineData("keep the boeing off your left wing")]
    public void DescribedType_IsNoCallsign(string transcript) =>
        Assert.Null(PhraseologyMapper.Map(transcript, OnFrequency("AAL2231", "UAL456"))?.CanonicalCommand);

    [Theory]
    [InlineData("keep the seven three seven off your left wing")]
    [InlineData("keep the one seventy two off your right wing")]
    public void BareTypeNumber_IsNoCallsign(string transcript) => Assert.Null(PhraseologyMapper.Map(transcript, MapContext.Empty)?.CanonicalCommand);

    [Theory]
    [InlineData("keep fedex five sixty eight heavy off your left wing", "KEEP L FDX568")]
    [InlineData("keep fedex five sixty eight super off your left wing", "KEEP L FDX568")]
    [InlineData("keep the united four fifty six off your left wing", "KEEP L UAL456")]
    [InlineData("keep traffic off your left and slightly behind you two miles a cessna", "RTIS LR 2 cessna")]
    public void WeightClassArticleAndPosition(string transcript, string expected) =>
        Assert.Equal(expected, PhraseologyMapper.Map(transcript, MapContext.Empty)?.CanonicalCommand);

    [Fact]
    public void KeepSpeedUp_IsNoKeepOffWing() =>
        Assert.DoesNotContain(
            "KEEP",
            PhraseologyMapper.Map("keep your speed up", MapContext.Empty)?.CanonicalCommand ?? "",
            StringComparison.Ordinal
        );

    private static MapContext OnFrequency(params string[] callsigns) => MapContext.Empty with { ActiveCallsigns = callsigns };
}
