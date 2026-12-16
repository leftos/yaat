using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// Which route-fix aliases of a line are picked when it is sent and which stay for the part they stand in: a flown-route alias
/// stays in a part that waits, except as the fix of a condition, and everything else is picked.
/// </summary>
public class SendingPicksTests
{
    /// <summary>Names every alias by what it was read as: F for the flown route, R for the filed one, then its position.</summary>
    private static AliasPick Read(string alias, RouteFixAlias read) =>
        (read is { IsFiled: false, Position: 0 }) ? new AliasPick("", $"{alias}: fixes count from 1")
        : (read.Position == 9) ? new AliasPick("", $"{alias}: nothing there")
        : new AliasPick($"{(read.IsFiled ? "R" : "F")}FIX{read.Position}", null);

    private static string Picked(string text, CommandScheme scheme)
    {
        Assert.True(RouteFixAliasText.TryPickOnSending(text, scheme, Read, out string picked, out string? refusal), refusal);
        Assert.Null(refusal);
        return picked;
    }

    [Theory]
    [InlineData("DCT &nav2", "DCT FFIX2")]
    [InlineData("DCT &nav", "DCT FFIX")]
    [InlineData("CM 090, DCT &nav2", "CM 090, DCT FFIX2")]
    [InlineData("AS 2B DCT &nav2", "AS 2B DCT FFIX2")]
    [InlineData("DCTF &nav2/050", "DCTF FFIX2/050")]
    [InlineData("SAY next &nav1", "SAY next FFIX1")]
    [InlineData("SAY wait for &nav1", "SAY wait for FFIX1")]
    [InlineData("SAY wait, delay, &nav1", "SAY wait, delay, FFIX1")]
    [InlineData("SAY expect the turn, at &nav1", "SAY expect the turn, at FFIX1")]
    [InlineData("CAPP AT &nav2 I28R", "CAPP AT FFIX2 I28R")]
    [InlineData("NOTE at wait; then &nav1", "NOTE at wait; then FFIX1")]
    [InlineData("FH 270", "FH 270")]
    [InlineData("DCT &navy", "DCT &navy")]
    public void APartThatActsAtOnce_IsPicked(string text, string expected) => Assert.Equal(expected, Picked(text, CommandScheme.Default()));

    [Theory]
    [InlineData("WAIT 60 DCT &nav2")]
    [InlineData("WAIT 60; DCT &nav2")]
    [InlineData("DELAY 60 DCT &nav2")]
    [InlineData("WAITD 5 DCT &nav2")]
    [InlineData("WAITD 5, DCT &nav2")]
    [InlineData("WAIT 5NM DCT &nav2")]
    [InlineData("WAIT 60, DCT &nav2")]
    [InlineData("WAIT 60 DCT &nav2, SPD 210")]
    [InlineData("WAIT 60 SAY next &nav1")]
    [InlineData("WAIT 60 SAY hold at &nav1")]
    [InlineData("AS 2B WAIT 60 DCT &nav2")]
    [InlineData("CM 090; DCT &nav2")]
    [InlineData("SQ 1234; DCT &nav2")]
    [InlineData("LV 090 DCT &nav2")]
    [InlineData("AT 9000 DCT &nav2")]
    [InlineData("AT FESIK DCT &nav1")]
    [InlineData("AT FESIK WAIT 30 DCT &nav1")]
    [InlineData("ATFN 5 DCT &nav2")]
    [InlineData("ONHO DCT &nav2")]
    [InlineData("ONH DCT &nav2")]
    [InlineData("ONHS DCT &nav2")]
    [InlineData("OTG DCT &nav2")]
    [InlineData("AT $5 DCT &nav2")]
    [InlineData("AT @B12 DCT &nav2")]
    [InlineData("AT A/B DCT &nav2")]
    [InlineData("BEHIND SWA5 TAXI B; DCT &nav2")]
    [InlineData("WAIT 60 CAPP AT &nav2 I28R")]
    [InlineData("WAIT 60 DVIA SPD 230 &nav2")]
    [InlineData("CTO; DCT &nav2")]
    public void APartThatWaits_KeepsTheAlias(string text) => Assert.Equal(text, Picked(text, CommandScheme.Default()));

    [Theory]
    [InlineData("AT &nav2 SPD 180", "AT FFIX2 SPD 180")]
    [InlineData("AT &nav2 DCT &nav2", "AT FFIX2 DCT &nav2")]
    [InlineData("CM 090; AT &nav2 SPD 180", "CM 090; AT FFIX2 SPD 180")]
    [InlineData("WAIT &nav2 SPD 180", "WAIT FFIX2 SPD 180")]
    [InlineData("SPD 210 UNTIL &nav2", "SPD 210 UNTIL FFIX2")]
    [InlineData("CM 090; SPD 210 UNTIL &nav2", "CM 090; SPD 210 UNTIL FFIX2")]
    [InlineData("WAIT 60 SPD 210 &nav2", "WAIT 60 SPD 210 FFIX2")]
    public void AConditionsFix_IsPickedInEveryPart(string text, string expected) => Assert.Equal(expected, Picked(text, CommandScheme.Default()));

    [Theory]
    [InlineData("WAIT 60 DCT &rte2 &nav2", "WAIT 60 DCT RFIX2 &nav2")]
    [InlineData("DCT &nav1; DCT &nav9", "DCT FFIX1; DCT &nav9")]
    [InlineData("DCT &nav1 THEN DCT &nav2", "DCT FFIX1 ; DCT &nav2")]
    [InlineData("DCT &nav1, AT FESIK DCT &nav2", "DCT FFIX1;AT FESIK DCT &nav2")]
    [InlineData("SAY wait, at &nav1; DCT &nav2", "SAY wait, at FFIX1; DCT &nav2")]
    [InlineData("CM 090, AT FESIK SAY turn, at &nav1", "CM 090;AT FESIK SAY turn, at &nav1")]
    public void TheFiledRouteAndTheSeparatorsInWords_AreRead(string text, string expected) =>
        Assert.Equal(expected, Picked(text, CommandScheme.Default()));

    [Theory]
    [InlineData("CTO DCT &nav2", "CTO DCT RFIX2")]
    [InlineData("CTO, DCT &nav2", "CTO, DCT RFIX2")]
    [InlineData("DCT &nav2, CTO", "DCT RFIX2, CTO")]
    [InlineData("CTOPP DCT &nav2", "CTOPP DCT RFIX2")]
    [InlineData("CTOMRT, DCT &nav2", "CTOMRT, DCT RFIX2")]
    [InlineData("WAIT 60 CTO DCT &nav2", "WAIT 60 CTO DCT RFIX2")]
    [InlineData("TAXI B; CTO, DCT &nav2", "TAXI B; CTO, DCT RFIX2")]
    [InlineData("CTO DCT &nav2; DCT &nav3", "CTO DCT RFIX2; DCT &nav3")]
    public void ATakeoffClearance_NamesTheFiledRoute(string text, string expected) => Assert.Equal(expected, Picked(text, CommandScheme.Default()));

    [Theory]
    [InlineData("DCT &nav9", "&nav9: nothing there")]
    [InlineData("DCT &nav1; AT &nav9 SPD 180", "&nav9: nothing there")]
    [InlineData("WAIT 60 DCT &nav0", "&nav0: fixes count from 1")]
    [InlineData("CM 090; DCT &nav0", "&nav0: fixes count from 1")]
    public void AnAliasPickedNowThatNamesNothing_RefusesTheLine(string text, string expected)
    {
        Assert.False(RouteFixAliasText.TryPickOnSending(text, CommandScheme.Default(), Read, out string picked, out string? refusal));

        Assert.Equal(text, picked);
        Assert.Equal(expected, refusal);
    }

    /// <summary>A strip, track or coordination line runs at once, so its words are no conditions, waits or separators.</summary>
    [Theory]
    [InlineData("AN 3 wait 5 &nav1", "AN 3 wait 5 FFIX1")]
    [InlineData("AN 3 rv then &nav1", "AN 3 rv then FFIX1")]
    [InlineData("AN 3 rv, at &nav1", "AN 3 rv, at FFIX1")]
    [InlineData("AS 2B AN 3 wait 5 &nav1", "AS 2B AN 3 wait 5 FFIX1")]
    [InlineData("SP1 &nav1", "SP1 FFIX1")]
    [InlineData("AN 3 wait 5 &rte1 &nav1", "AN 3 wait 5 RFIX1 FFIX1")]
    [InlineData("SP1 ABC; AT FESIK DCT &nav2", "SP1 ABC; AT FESIK DCT &nav2")]
    [InlineData("SP1 ABC; AT FESIK DCT &rte1 &nav2", "SP1 ABC; AT FESIK DCT RFIX1 &nav2")]
    [InlineData("WAIT 5 AN 3 &nav1", "WAIT 5 AN 3 &nav1")]
    public void ALineThatIsNoFlyingInstruction_IsPickedWhole(string text, string expected) =>
        Assert.Equal(expected, Picked(text, CommandScheme.Default()));

    [Fact]
    public void ACustomStripVerb_IsPickedWhole()
    {
        var scheme = CommandScheme.Default();
        scheme.Patterns[CanonicalCommandType.Annotate] = new CommandPattern { Aliases = ["MARK"] };

        Assert.Equal("MARK 3 wait 5 FFIX1", Picked("MARK 3 wait 5 &nav1", scheme));
    }

    [Fact]
    public void ACustomWaitVerb_Waits()
    {
        var scheme = CommandScheme.Default();
        scheme.Patterns[CanonicalCommandType.Wait] = new CommandPattern { Aliases = ["PAUSEFOR"] };

        Assert.Equal("PAUSEFOR 60, DCT &nav2", Picked("PAUSEFOR 60, DCT &nav2", scheme));
    }
}
