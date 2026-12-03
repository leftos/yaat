using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// Every accepted <c>PUSH</c> form through <c>Describe → parse → Describe</c>. Canonical text is what the
/// replay action router re-derives a command's state from, so a form whose canonical does not re-parse is a
/// replay-fidelity defect, not a cosmetic one.
///
/// <para>Two ways it did not round-trip. A facing rendered as degrees (<c>PUSH A 090</c>), which
/// <c>GroundCommandParser.ParsePushback</c> has refused outright since the cardinal rewrite; and a facing
/// taxiway dropped on the floor (<c>PUSH TE T</c> formatted as <c>PUSH TE</c>), which parses but has lost the
/// facing the controller asked for.</para>
///
/// <para>The forms are the ones documented in <c>COMMANDS.md</c>'s ground-command table. Where input and
/// canonical differ, the canonical is the same clearance in the one spelling the grammar prefers: a facing named by
/// the nose is <c>FACE &lt;cardinal&gt;</c> (<c>&gt;E</c> comes back as <c>FACE E</c>) and one named by the tail is
/// <c>TAIL &lt;cardinal&gt;</c> with the cardinal typed (<c>&lt;W</c> comes back as <c>TAIL W</c>), so the readback
/// can word the facing the way the controller gave it.</para>
/// </summary>
public class PushbackCanonicalRoundTripTests(ITestOutputHelper output)
{
    /// <summary>The eight cardinals the pushback grammar accepts, and the four spellings each has.</summary>
    private static readonly string[] Cardinals = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    [Theory]
    [InlineData("PUSH", "PUSH")]
    [InlineData("PUSH FACE E", "PUSH FACE E")]
    [InlineData("PUSH TAIL W", "PUSH TAIL W")]
    [InlineData("PUSH >NE", "PUSH FACE NE")]
    [InlineData("PUSH <N", "PUSH TAIL N")]
    [InlineData("PUSH A", "PUSH A")]
    [InlineData("PUSH A A1", "PUSH A A1")]
    [InlineData("PUSH A FACE E", "PUSH A FACE E")]
    [InlineData("PUSH TE T", "PUSH TE T")]
    [InlineData("PUSH TE TAIL W", "PUSH TE TAIL W")]
    [InlineData("PUSH @4A", "PUSH @4A")]
    [InlineData("PUSH $7A", "PUSH $7A")]
    [InlineData("PUSH $7A TAIL W", "PUSH $7A TAIL W")]
    [InlineData("PUSH #1926", "PUSH #1926")]
    [InlineData("PUSH #1926 FACE E", "PUSH #1926 FACE E")]
    [InlineData("PUSH #1926 TAIL W", "PUSH #1926 TAIL W")]
    [InlineData("PUSH #1926 F1", "PUSH #1926 F1")]
    [InlineData("PUSH $7A/PULL", "PUSH $7A/PULL")]
    [InlineData("PUSH $7A/push FACE E", "PUSH $7A/PUSH FACE E")]
    [InlineData("PUSH @F8/PULL", "PUSH @F8/PULL")]
    [InlineData("PUSH #1926/PUSH TAIL W", "PUSH #1926/PUSH TAIL W")]
    [InlineData("PUSH ~37.61523/-122.38604", "PUSH ~37.615230/-122.386040")]
    [InlineData("PUSH ~37.61523/-122.38604/90", "PUSH ~37.615230/-122.386040/090")]
    [InlineData("PUSH ~37.61523/-122.38604/360/PULL", "PUSH ~37.615230/-122.386040/360/PULL")]
    [InlineData("PUSH ~37.6152349/-122.3860449 <W", "PUSH ~37.615235/-122.386045 TAIL W")]
    public void EveryAcceptedForm_CanonicalReParsesToTheSameCommand(string input, string expectedCanonical)
    {
        PushbackCommand first = Parse(input);
        string canonical = CommandDescriber.DescribeCommand(first);
        output.WriteLine($"{input} → {canonical}   ({CommandDescriber.DescribeNatural(first)})");

        Assert.Equal(expectedCanonical, canonical);

        PushbackCommand second = Parse(canonical);
        Assert.Equal(first, second);
        Assert.Equal(canonical, CommandDescriber.DescribeCommand(second));
    }

    /// <summary>
    /// A <c>PUSHM</c> carrying leg-kind suffixes and marked points: typed text and drawn text are the same text, so the
    /// canonical form re-parses to the same legs.
    /// </summary>
    [Theory]
    [InlineData("PUSHM @F8 $7A/PULL", "PUSHM @F8 $7A/PULL")]
    [InlineData("PUSHM $6A/push $6B/pull FACE N", "PUSHM $6A/PUSH $6B/PULL FACE N")]
    [InlineData("PUSHM ~37.61523/-122.38604/1 ~37.6155/-122.3862/PUSH TAIL S", "PUSHM ~37.615230/-122.386040/001 ~37.615500/-122.386200/PUSH TAIL S")]
    [InlineData("PUSHM #1926/PULL @D15", "PUSHM #1926/PULL @D15")]
    public void EveryForcedOrMarkedPushm_CanonicalReParsesToTheSameLegs(string input, string expectedCanonical)
    {
        PushbackMultiCommand first = Assert.IsType<PushbackMultiCommand>(CommandParser.Parse(input).Value);
        string canonical = CommandDescriber.DescribeCommand(first);
        output.WriteLine($"{input} → {canonical}   ({CommandDescriber.DescribeNatural(first)})");

        Assert.Equal(expectedCanonical, canonical);

        PushbackMultiCommand second = Assert.IsType<PushbackMultiCommand>(CommandParser.Parse(canonical).Value);
        Assert.Equal(first.Legs, second.Legs);
        Assert.Equal(first.FinalFacing, second.FinalFacing);
        Assert.Equal(first.IsTail, second.IsTail);
        Assert.Equal(canonical, CommandDescriber.DescribeCommand(second));
    }

    /// <summary>
    /// A facing renders as a cardinal token, which snaps a heading to the nearest of the eight compass points —
    /// so a facing that is not already on one of them could not round-trip exactly. No accepted <c>PUSH</c> form
    /// produces one, because the grammar accepts nothing but the eight cardinals in their four spellings. That
    /// is asserted here rather than assumed: it is the precondition the canonical form rests on.
    /// </summary>
    [Fact]
    public void EveryFacingTheGrammarAccepts_IsAlreadyOnAnEightPointBoundary()
    {
        foreach (string cardinal in Cardinals)
        {
            foreach (string form in new[] { $"FACE {cardinal}", $"TAIL {cardinal}", $">{cardinal}", $"<{cardinal}" })
            {
                PushbackCommand push = Parse($"PUSH {form}");
                Assert.NotNull(push.MagneticHeading);

                double degrees = push.MagneticHeading.Value.Degrees;
                output.WriteLine($"PUSH {form} → {degrees:000} → {CommandDescriber.DescribeCommand(push)}");
                Assert.Equal(0.0, degrees % 45.0, 6);
            }
        }
    }

    /// <summary>
    /// The natural description names the facing the way the controller gave it: a <c>TAIL</c> spelling keeps the tail's
    /// cardinal, never the nose heading the tail name was converted to, so <c>PUSH TAIL W</c> is not described as a
    /// push facing east.
    /// </summary>
    [Theory]
    [InlineData("PUSH TAIL W", "Pushback, tail W")]
    [InlineData("PUSH <N", "Pushback, tail N")]
    public void Natural_NamesATailFacingByTheTail(string input, string expectedNatural) =>
        Assert.Equal(expectedNatural, CommandDescriber.DescribeNatural(Parse(input)));

    /// <summary>
    /// A push to a stand parks on the stand's own heading, so none of the facing spellings — nor a facing taxiway —
    /// is an accepted form with a stand destination.
    /// </summary>
    [Theory]
    [InlineData("PUSH @4A A")]
    [InlineData("PUSH @4A FACE NE")]
    [InlineData("PUSH @4A TAIL W")]
    [InlineData("PUSH @4A >E")]
    [InlineData("PUSH @4A <W")]
    [InlineData("PUSH @4A TE T")]
    [InlineData("PUSH @4A TE FACE E")]
    public void StandDestinationWithAFacing_Refused(string input)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);
        output.WriteLine($"{input} → {result.Reason}");

        Assert.False(result.IsSuccess, $"'{input}' was accepted");
        Assert.Contains("PUSH @4A does not take a facing — the aircraft parks on the stand's own heading", result.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every accepted <c>PUSHP</c> form re-parses from its canonical text, which always spells FACE or TAIL: a bare
    /// cardinal and <c>&gt;C</c> come back as FACE, <c>&lt;C</c> as TAIL.
    /// </summary>
    [Theory]
    [InlineData("PUSHP A G FACE N", "PUSHP A G FACE N")]
    [InlineData("PUSHP A $24 FACE S", "PUSHP A $24 FACE S")]
    [InlineData("PUSHP Y @B14 TAIL S", "PUSHP Y @B14 TAIL S")]
    [InlineData("PUSHP Y #1926 FACE N", "PUSHP Y #1926 FACE N")]
    [InlineData("PUSHP A G N", "PUSHP A G FACE N")]
    [InlineData("pushp a g sw", "PUSHP A G FACE SW")]
    [InlineData("PUSHP A G >S", "PUSHP A G FACE S")]
    [InlineData("PUSHP A G <N", "PUSHP A G TAIL N")]
    public void EveryPushpForm_CanonicalReParsesToTheSameCommand(string input, string expectedCanonical)
    {
        PushbackPastCommand first = Assert.IsType<PushbackPastCommand>(CommandParser.Parse(input).Value);
        string canonical = CommandDescriber.DescribeCommand(first);
        output.WriteLine($"{input} → {canonical}   ({CommandDescriber.DescribeNatural(first)})");

        Assert.Equal(expectedCanonical, canonical);

        PushbackPastCommand second = Assert.IsType<PushbackPastCommand>(CommandParser.Parse(canonical).Value);
        Assert.Equal(first, second);
        Assert.Equal(canonical, CommandDescriber.DescribeCommand(second));
    }

    /// <summary>
    /// A recorded <c>PUSHP</c> replays against its aircraft: the recording classifier routes it as an aircraft-scoped
    /// compound, and the canonical text it replays from parses back to the same command.
    /// </summary>
    [Fact]
    public void RecordedPushp_ClassifiesAircraftScoped_AndReplaysFromItsCanonicalText()
    {
        const string recorded = "PUSHP A G N";

        RecordedCommandClassifier.Classification classified = RecordedCommandClassifier.Classify(recorded);
        PushbackPastCommand parsed = Assert.IsType<PushbackPastCommand>(CommandParser.Parse(recorded).Value);
        string canonical = CommandDescriber.DescribeCommand(parsed);

        Assert.Equal(RecordedCommandKind.Compound, classified.Kind);
        Assert.Equal(ActionScope.Aircraft, classified.Scope);
        Assert.Equal(RecordedCommandKind.Compound, RecordedCommandClassifier.Classify(canonical).Kind);
        Assert.Equal(parsed, Assert.IsType<PushbackPastCommand>(CommandParser.Parse(canonical).Value));
    }

    /// <summary>The natural description of a <c>PUSHP</c> is the pilot's terminal readback, FACE or TAIL as given.</summary>
    [Theory]
    [InlineData("PUSHP A G N", "push onto A, past G, face north")]
    [InlineData("PUSHP A $24 FACE S", "push onto A, past spot 24, face south")]
    [InlineData("PUSHP Y @B14 TAIL S", "push onto Y, past gate B14, tail south")]
    [InlineData("PUSHP Y #1926 FACE N", "push onto Y, past node 1926, face north")]
    public void Natural_PushpReadsLikeTheReadback(string input, string expectedNatural) =>
        Assert.Equal(expectedNatural, CommandDescriber.DescribeNatural(Assert.IsType<PushbackPastCommand>(CommandParser.Parse(input).Value)));

    private static PushbackCommand Parse(string input)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);
        Assert.True(result.IsSuccess, $"'{input}' was refused: {result.Reason}");
        return Assert.IsType<PushbackCommand>(result.Value);
    }
}
