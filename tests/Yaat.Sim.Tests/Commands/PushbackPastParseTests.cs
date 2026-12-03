using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// The <c>PUSHP {taxiway} {X} {orientation}</c> grammar: strictly positional, X a taxiway or a <c>$spot</c>, <c>@gate</c> or
/// <c>#node</c>, the orientation a bare cardinal (read as FACE), <c>FACE C</c>, <c>TAIL C</c>, <c>&lt;C</c> or <c>&gt;C</c>.
/// </summary>
public class PushbackPastParseTests(ITestOutputHelper output)
{
    [Fact]
    public void PastATaxiway_FaceACardinal()
    {
        PushbackPastCommand push = Parse("PUSHP A G FACE N");

        Assert.Equal("A", push.Taxiway);
        Assert.Equal("G", push.PastTaxiway);
        Assert.Null(push.PastPoint);
        Assert.Equal(360, push.Facing.ToDisplayInt());
        Assert.False(push.IsTail);
    }

    [Fact]
    public void PastASpot_FaceACardinal()
    {
        PushbackPastCommand push = Parse("PUSHP A $24 FACE S");

        Assert.Equal("A", push.Taxiway);
        Assert.Null(push.PastTaxiway);
        Assert.Equal("24", push.PastPoint?.Spot);
        Assert.Equal(180, push.Facing.ToDisplayInt());
        Assert.False(push.IsTail);
    }

    [Fact]
    public void PastAGate_TailACardinal()
    {
        PushbackPastCommand push = Parse("PUSHP Y @B14 TAIL S");

        Assert.Equal("Y", push.Taxiway);
        Assert.Equal("B14", push.PastPoint?.Parking);
        Assert.Equal(360, push.Facing.ToDisplayInt());
        Assert.True(push.IsTail);
    }

    [Fact]
    public void PastANode_FaceACardinal()
    {
        PushbackPastCommand push = Parse("PUSHP Y #1926 FACE N");

        Assert.Equal("Y", push.Taxiway);
        Assert.Equal(1926, push.PastPoint?.NodeId);
        Assert.Equal(360, push.Facing.ToDisplayInt());
        Assert.False(push.IsTail);
    }

    [Fact]
    public void BareCardinal_IsReadAsFace()
    {
        Assert.Equal(Parse("PUSHP A G FACE N"), Parse("PUSHP A G N"));
        Assert.Equal(Parse("PUSHP a g face sw"), Parse("PUSHP A G SW"));
    }

    [Fact]
    public void ArrowForms_AreTailAndFaceAsInPush()
    {
        PushbackPastCommand tail = Parse("PUSHP A G <N");
        Assert.Equal(180, tail.Facing.ToDisplayInt());
        Assert.True(tail.IsTail);

        PushbackPastCommand face = Parse("PUSHP A G >S");
        Assert.Equal(180, face.Facing.ToDisplayInt());
        Assert.False(face.IsTail);
    }

    [Theory]
    [InlineData("PUSHP", "PUSHP needs a taxiway, a point to push past and a facing")]
    [InlineData("PUSHP A", "PUSHP needs a point to push past after the taxiway")]
    [InlineData("PUSHP A G", "PUSHP needs a facing after the point to push past — a cardinal, FACE C, TAIL C, <C or >C: PUSHP A G FACE N")]
    [InlineData("PUSHP A $24", "PUSHP needs a facing after the point to push past")]
    [InlineData("PUSHP A G 360", "PUSHP takes no numeric heading")]
    [InlineData("PUSHP A G 180", "PUSHP takes no numeric heading")]
    [InlineData("PUSHP A G FACE N X", "unexpected tokens after PUSHP orientation")]
    [InlineData("PUSHP A G N S", "unexpected tokens after PUSHP orientation")]
    [InlineData("PUSHP A ~37.61523/-122.38604 FACE N", "not a ~point")]
    [InlineData("PUSHP A ~37.61523/-122.38604/090 N", "not a ~point")]
    [InlineData("PUSHP $24 G FACE N", "is not a taxiway")]
    [InlineData("PUSHP @B14 G FACE N", "is not a taxiway")]
    [InlineData("PUSHP #1926 G FACE N", "is not a taxiway")]
    [InlineData("PUSHP A G FACE", "FACE requires a cardinal direction")]
    [InlineData("PUSHP A G XY", "is not a facing")]
    [InlineData("PUSHP A $24/PULL FACE N", "PUSHP takes no /PUSH or /PULL")]
    [InlineData("PUSHP A # FACE N", "'#' names no spot, gate or node — PUSHP A $24 FACE S, PUSHP Y @B14 TAIL S, PUSHP Y #1926 FACE N")]
    [InlineData("PUSHP A G/PUSH FACE N", "'G/PUSH': PUSHP takes no /PUSH or /PULL — the tug pushes onto the taxiway")]
    [InlineData("PUSHP A $24/ FACE N", "'$24/': PUSHP takes no /PUSH or /PULL — the tug pushes onto the taxiway")]
    [InlineData("PUSHP A $24/PUSH FACE N", "'$24/PUSH': PUSHP takes no /PUSH or /PULL — the tug pushes onto the taxiway")]
    [InlineData("PUSHP A/PULL G FACE N", "'A/PULL': PUSHP takes no /PUSH or /PULL — the tug pushes onto the taxiway")]
    [InlineData("PUSHP A FACE N", "PUSHP needs a point to push past before the facing — PUSHP A G FACE N")]
    [InlineData("PUSHP A TAIL S", "PUSHP needs a point to push past before the facing — PUSHP A G FACE N")]
    [InlineData("PUSHP A <N S", "PUSHP needs a point to push past before the facing — PUSHP A G FACE N")]
    [InlineData("PUSHP A >N", "PUSHP needs a point to push past before the facing — PUSHP A G FACE N")]
    [InlineData("PUSHP FACE N G", "PUSHP needs a point to push past before the facing — PUSHP A G FACE N")]
    [InlineData("PUSHP A 24 N", "'24' is not a taxiway — a spot is $24")]
    [InlineData("PUSHP 360 G N", "'360' is not a taxiway — a spot is $360")]
    [InlineData("PUSHP A #abc FACE N", "'#ABC' is not a node id — PUSHP Y #1926 FACE N")]
    public void MalformedForms_Refused(string input, string expectedReason)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);
        output.WriteLine($"{input} → {result.Reason}");

        Assert.False(result.IsSuccess, $"'{input}' was accepted as {result.Value}");
        Assert.Contains(expectedReason, result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void GiveWayCompound_CarriesPushpAsItsCommand()
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("GIVEWAY UAL1 PUSHP A G N");
        Assert.True(parsed.IsSuccess, parsed.Reason);

        ParsedBlock block = Assert.Single(parsed.Value!.Blocks);
        GiveWayCondition condition = Assert.IsType<GiveWayCondition>(block.Condition);
        Assert.Equal("UAL1", condition.TargetCallsign);
        PushbackPastCommand push = Assert.IsType<PushbackPastCommand>(Assert.Single(block.Commands));
        Assert.Equal("A", push.Taxiway);
        Assert.Equal("G", push.PastTaxiway);
    }

    private static PushbackPastCommand Parse(string input)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);
        Assert.True(result.IsSuccess, $"'{input}' was refused: {result.Reason}");
        return Assert.IsType<PushbackPastCommand>(result.Value);
    }
}
