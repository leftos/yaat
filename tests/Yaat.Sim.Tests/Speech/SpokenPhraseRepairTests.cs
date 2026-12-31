using Xunit;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests.Speech;

/// <summary>
/// Misheard and split phrases the speech models write, mapped through the whole rule engine, and the phrases that share
/// words with them and must stay as they are.
/// </summary>
public class SpokenPhraseRepairTests
{
    public SpokenPhraseRepairTests() => TestVnasData.EnsureInitialized();

    [Theory]
    // Transcripts the speech models wrote, with the command that was said.
    [InlineData("united twelve seventy four push back face southeast", "UAL1274", "PUSH FACE SE")]
    [InlineData("november three four six golf turn left hitting tree one zero", "N346G", "TL 310")]
    [InlineData("november three four six golf cleared r nav runway two eight right approach", "N346G", "CAPP RNAV28R")]
    [InlineData("United Two Thirty Four cleared r av runway three three approach", "UAL234", "CAPP RNAV33")]
    [InlineData("alaska three thirty one squawk v f r", "ASA331", "SQVFR")]
    [InlineData("november three four six golf squawk stand by", "N346G", "SQSBY")]
    [InlineData("november nine two two five lima a squawk stand by", "N9225L", "SQSBY")]
    [InlineData("november five one four romeo mike hinder left down wind runway one zero left", "N514RM", "ELD 10L")]
    [InlineData("november five one four romeo mike enter left down wind runway one zero left", "N514RM", "ELD 10L")]
    [InlineData("southwest nineteen forty three cancel takeoff clear", "SWA1943", "CTOC")]
    [InlineData("delta five twelve clear for low approach", "DAL512", "LA")]
    [InlineData("november five one four romeo mike clear for the approach", "N514RM", "CAPP")]
    [InlineData("november three four six golf runway one left in the right base", "N346G", "ERB 01L")]
    [InlineData("southwest nineteen forty three runway one zero right into right base", "SWA1943", "ERB 10R")]
    // The other sides, legs and clearances of the same rows.
    [InlineData("in the left base runway two eight left", null, "ELB 28L")]
    [InlineData("into left cross wind", null, "ELC")]
    [InlineData("into right down wind", null, "ERD")]
    [InlineData("turn down wind", null, "TD")]
    [InlineData("turn cross wind", null, "TC")]
    [InlineData("into right crosswind", null, "ERC")]
    [InlineData("hinder right down wind", null, "ERD")]
    [InlineData("hinder left cross wind", null, "ELC")]
    [InlineData("hinder right crosswind", null, "ERC")]
    [InlineData("hinder left base", null, "ELB")]
    [InlineData("hinder right base", null, "ERB")]
    [InlineData("extend down wind", null, "EXT")]
    [InlineData("extend cross wind", null, "EXT")]
    [InlineData("extend up wind", null, "EXT")]
    [InlineData("traffic on a three mile left down wind for runway two eight right a cessna", null, "RTIS DW L 3 28R cessna")]
    [InlineData("clear for approach", null, "CAPP")]
    [InlineData("runway two eight right clear for the option", null, "COPT")]
    [InlineData("clear for touch and go", null, "TG")]
    [InlineData("clear for stop and go", null, "SG")]
    [InlineData("clear for ils runway two eight right approach", null, "CAPP ILS28R")]
    [InlineData("clear for r nav runway two eight right approach", null, "CAPP RNAV28R")]
    [InlineData("clear for localizer runway one niner right approach", null, "CAPP LOC19R")]
    [InlineData("clear for vor runway two eight right approach", null, "CAPP VOR28R")]
    [InlineData("clear for visual approach runway two eight right", null, "CVA 28R")]
    [InlineData("cancel takeoff clear and hold position", null, "CTOC, HOLD")]
    [InlineData("push back approved", null, "PUSH")]
    [InlineData("push back approved facing north", null, "PUSH FACE N")]
    [InlineData("push back facing west", null, "PUSH FACE W")]
    [InlineData("push back tail east", null, "PUSH TAIL E")]
    [InlineData("push back onto bravo face south", null, "PUSH B FACE S")]
    [InlineData("turn right hitting zero niner zero", null, "TR 090")]
    [InlineData("fly hitting two seven zero", null, "FH 270")]
    public void Repaired_Phrase_Maps_To_The_Command_That_Was_Said(string transcript, string? callsign, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, MapContext.Empty);

        Assert.NotNull(result);
        Assert.Equal(expected, result.CanonicalCommand);
        Assert.Equal(callsign, result.Callsign);
    }

    [Theory]
    [InlineData("pushback facing northeast", "PUSH FACE NE")]
    [InlineData("pushback facing north east", "PUSH FACE NE")]
    [InlineData("pushback face south east", "PUSH FACE SE")]
    [InlineData("pushback approved face southwest", "PUSH FACE SW")]
    [InlineData("pushback approved tail south west", "PUSH TAIL SW")]
    [InlineData("pushback tail northwest", "PUSH TAIL NW")]
    [InlineData("pushback onto bravo facing north west approved", "PUSH B FACE NW")]
    [InlineData("pushback onto bravo tail southeast", "PUSH B TAIL SE")]
    public void Pushback_Takes_The_Directions_Between_The_Cardinals(string transcript, string expected) =>
        Assert.Equal(expected, PhraseologyMapper.Map(transcript, MapContext.Empty)?.CanonicalCommand);

    [Theory]
    [InlineData("cleared for takeoff", "cleared for takeoff", "CTO")]
    [InlineData("clear for takeoff", "clear for takeoff", "CTO")]
    [InlineData("stand by for further clearance", "stand by for further clearance", null)]
    [InlineData("clear of the runway", "clear of the runway", null)]
    [InlineData("wind two seven zero at five", "wind 270 at 5", null)]
    [InlineData("cross wind two seven zero at five", "cross wind 270 at 5", null)]
    [InlineData("report down wind", "report down wind", null)]
    [InlineData("in the pattern", "in the pattern", null)]
    [InlineData("in the right down wind cleared to land", "in the right downwind cleared to land", "CLAND")]
    [InlineData("report traffic in the right base", "report traffic in the right base", null)]
    [InlineData("hold short of runway two eight right", "hold short of runway 28R", "HS 28R")]
    [InlineData("cancel takeoff clear to land", "cancel takeoff clear to land", "CLAND")]
    [InlineData("clear for the runway", "clear for the runway", null)]
    [InlineData("push back your discretion", "push back your discretion", null)]
    [InlineData("hitting two seven zero", "hitting 270", null)]
    [InlineData("turn left hitting bravo", "turn left hitting B", null)]
    [InlineData("proceed eastbound", "proceed eastbound", "FH E")]
    [InlineData("heading one zero zero", "heading 100", "FH 100")]
    public void Phrase_Sharing_The_Words_Is_Left_Alone(string transcript, string normalized, string? expected)
    {
        (MapResult? result, RuleMapperTrace trace) = PhraseologyMapper.MapWithTrace(transcript, MapContext.Empty);

        Assert.Equal(normalized, trace.NormalizedTokens);
        Assert.Equal(expected, result?.CanonicalCommand);
    }
}
