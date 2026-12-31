using Xunit;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests.Speech;

/// <summary>"One zero zero zero" is 10,000 where the rules read an altitude, and 1000 everywhere else.</summary>
public class SpokenTenThousandTests
{
    private static readonly MapContext Fixes = MapContext.Empty with { ProgrammedFixes = ["SUNOL"] };

    public SpokenTenThousandTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("climb and maintain one zero zero zero", "CM 10000")]
    [InlineData("climb and maintain one zero zero zero feet", "CM 10000")]
    [InlineData("descend and maintain one zero zero zero", "DM 10000")]
    [InlineData("cross sunol at one zero zero zero", "CFIX SUNOL AT 10000")]
    [InlineData("cross sunol at or above one zero zero zero", "CFIX SUNOL A10000")]
    [InlineData("cross sunol at or below one zero zero zero", "CFIX SUNOL B10000")]
    [InlineData("climb via sid except maintain one zero zero zero", "CVIA 10000")]
    [InlineData("when level at one zero zero zero fly heading two seven zero", "LV 10000 FH 270")]
    [InlineData(
        "fly heading two seven zero descend and maintain one zero zero zero cleared ils runway two eight right approach",
        "PTAC 270 10000 ILS28R"
    )]
    public void Altitude_Slot_Reads_The_Four_Digit_Words_As_Ten_Thousand(string transcript, string expected) =>
        Assert.Equal(expected, PhraseologyMapper.Map(transcript, Fixes)?.CanonicalCommand);

    [Theory]
    [InlineData("climb and maintain one thousand", "CM 1000")]
    [InlineData("climb and maintain 1000", "CM 1000")]
    [InlineData("climb and maintain 1,000", "CM 1000")]
    [InlineData("climb and maintain one zero thousand", "CM 10000")]
    [InlineData("maintain one thousand five hundred", "CM 1500")]
    [InlineData("climb and maintain two zero zero zero", "CM 2000")]
    [InlineData("climb and maintain one one zero zero", "CM 1100")]
    [InlineData("squawk one zero zero zero", "SQ 1000")]
    [InlineData("maintain speed one zero zero", "SPD 100")]
    [InlineData("squawk one zero zero zero climb and maintain one thousand", "SQ 1000, CM 1000")]
    [InlineData("cross sunol at one zero zero zero maintain one thousand", "CFIX SUNOL AT 10000, CM 1000")]
    [InlineData("runway one zero zero zero left cleared for takeoff", "CTO 10L")]
    public void Every_Other_Number_Keeps_Its_Value(string transcript, string expected) =>
        Assert.Equal(expected, PhraseologyMapper.Map(transcript, Fixes)?.CanonicalCommand);

    [Fact]
    public void Trace_Shows_The_Digits_As_Spoken() =>
        Assert.Equal(
            "climb and maintain 1000",
            PhraseologyMapper.MapWithTrace("climb and maintain one zero zero zero", MapContext.Empty).Trace.NormalizedTokens
        );
}
