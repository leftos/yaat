using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Client.Tests;

public class CommandSchemeParserAliasTests
{
    private static readonly CommandScheme Scheme = CommandScheme.Default();

    [Fact]
    public void SayForceAlias_WithComma_PreservesLiteralText()
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound("SAYF HELLO, WORLD", Scheme);

        Assert.NotNull(result);
        Assert.Equal("SAY HELLO, WORLD", result.CanonicalString);
    }

    [Theory]
    [InlineData("FLAG x", "FLAG x")]
    [InlineData("flag a THEN b", "FLAG a THEN b")]
    [InlineData("FLAG a, b", "FLAG a, b")]
    [InlineData("FLAG a; b", "FLAG a; b")]
    [InlineData("FLAG slow AND late", "FLAG slow AND late")]
    [InlineData("AS 3G FLAG a, b", "AS 3G FLAG a, b")]
    [InlineData("  FLAG   Why so long  ", "FLAG Why so long")]
    [InlineData("FLAGS x", null)]
    [InlineData("FLAG", null)]
    public void ParseCompound_FlagLine_IsOneNote(string typed, string? canonical) =>
        Assert.Equal(canonical, CommandSchemeParser.ParseCompound(typed, Scheme)?.CanonicalString);

    [Theory]
    [InlineData("BM Go-around 28R", "BM Go-around 28R")]
    [InlineData("bm Go-around 28R", "BM Go-around 28R")]
    [InlineData("bookmark Go-around 28R", "BM Go-around 28R")]
    [InlineData("BM Go-around, then Hold 28R", "BM Go-around, then Hold 28R")]
    public void ParseCompound_BookmarkLine_KeepsTheTypedCase(string typed, string canonical) =>
        Assert.Equal(canonical, CommandSchemeParser.ParseCompound(typed, Scheme)?.CanonicalString);

    [Theory]
    [InlineData("NOTE Watch wake", "NOTE Watch wake")]
    [InlineData("note Watch wake", "NOTE Watch wake")]
    [InlineData("FH 270, NOTE Watch Wake", "FH 270, NOTE Watch Wake")]
    [InlineData("TIMER 90", "TIMER 90")]
    [InlineData("tmr 45 Call ground", "TIMER 45 Call ground")]
    [InlineData("TIMER 5:00 check Strips, then call Ground", "TIMER 5:00 check Strips, then call Ground")]
    [InlineData("FH 270; TIMER 1:00 check Strips", "FH 270; TIMER 1:00 check Strips")]
    public void ParseCompound_NoteAndTimerTexts_KeepTheTypedCase(string typed, string canonical) =>
        Assert.Equal(canonical, CommandSchemeParser.ParseCompound(typed, Scheme)?.CanonicalString);

    [Theory]
    [InlineData("AS 3g NOTE Watch wake", "AS 3G NOTE Watch wake")]
    [InlineData("as 3G tmr 45 Call ground", "AS 3G TIMER 45 Call ground")]
    [InlineData("AS 3G BM Go-around 28R", "AS 3G BM Go-around 28R")]
    [InlineData("WAIT 10 AS 3G NOTE Watch wake", "WAIT 10; AS 3G NOTE Watch wake")]
    [InlineData("AS 3G SAY hello there", "AS 3G SAY HELLO THERE")]
    public void ParseCompound_BehindAs_KeepsOnlyNoteTextsInTheTypedCase(string typed, string canonical) =>
        Assert.Equal(canonical, CommandSchemeParser.ParseCompound(typed, Scheme)?.CanonicalString);

    [Theory]
    [InlineData("SAY hello there", "SAY HELLO THERE")]
    [InlineData("RDTXT expect delay", "RDTXT EXPECT DELAY")]
    public void ParseCompound_SpokenAndCoordinationTexts_StayUpperCase(string typed, string canonical) =>
        Assert.Equal(canonical, CommandSchemeParser.ParseCompound(typed, Scheme)?.CanonicalString);

    [Theory]
    [InlineData("TIMER 1:30 Release strips", 90, "Release strips", false)]
    [InlineData("timer cancel all", null, null, true)]
    public void Parse_TypedTimer_StillReadsItsTimeAndCancel(string typed, int? seconds, string? message, bool cancelAll)
    {
        ParsedInput parsed = Assert.IsType<ParsedInput>(CommandSchemeParser.Parse(typed, Scheme));

        TimerCommand timer = Assert.IsType<TimerCommand>(CommandParser.Parse($"TIMER {parsed.Argument}").Value);

        Assert.Equal((double?)seconds, timer.Seconds);
        Assert.Equal(message, timer.Message);
        Assert.Equal(cancelAll, timer.CancelAll);
    }

    [Fact]
    public void Parse_TypedBookmark_NamesTheBookmarkInTheTypedCase()
    {
        ParsedInput parsed = Assert.IsType<ParsedInput>(CommandSchemeParser.Parse("BM Go-around 28R", Scheme));

        BookmarkCommand bookmark = Assert.IsType<BookmarkCommand>(CommandParser.Parse($"BM {parsed.Argument}").Value);

        Assert.Equal("Go-around 28R", bookmark.Name);
    }

    // --- NormalizeSeparatorAliases: direct helper coverage ---

    [Theory]
    [InlineData("H180 AND D250", "H180 , D250")]
    [InlineData("H180 THEN D250", "H180 ; D250")]
    [InlineData("H180 AND D250 THEN CTO 28R", "H180 , D250 ; CTO 28R")]
    [InlineData("h180 then d250", "h180 ; d250")]
    [InlineData("H180 And D250", "H180 , D250")]
    [InlineData("H180,D250 AND CTO 28R", "H180,D250 , CTO 28R")]
    [InlineData("H180; D250 AND CTO 28R", "H180; D250 , CTO 28R")]
    // RDH is not a free-text verb: its text is optional, so "RDH 1 THEN SQVFR" stays the chain "RDH 1; SQVFR" is, and
    // an alias word typed inside an RDH message becomes a separator (the line then fails on the tail, loudly).
    [InlineData("RDH 1 hold short THEN advise", "RDH 1 hold short ; advise")]
    [InlineData("rdh 1 taxi and hold", "rdh 1 taxi , hold")]
    public void NormalizeSeparatorAliases_SubstitutesOutsideSay(string input, string expected) =>
        Assert.Equal(expected, CommandSchemeParser.NormalizeSeparatorAliases(input));

    /// <summary>
    /// A verb whose argument is a free-text message keeps its words: SAY/SAYF, and the coordination message
    /// <c>RDTXT</c>, whose text runs to the end of the line and may well contain the words "then" and "and".
    /// </summary>
    [Theory]
    [InlineData("SAYF READING YOU LOUD AND CLEAR")]
    [InlineData("SAYF GOOD THEN H180")]
    [InlineData("SAY MORNING AND GOODBYE")]
    [InlineData("sayf hello and world")]
    [InlineData("RDTXT /1 fly direct THEN accept")]
    [InlineData("RDTXT EXPECT DELAY AND HOLD")]
    public void NormalizeSeparatorAliases_PreservesSayBlockArguments(string input) =>
        Assert.Equal(input, CommandSchemeParser.NormalizeSeparatorAliases(input));

    [Theory]
    [InlineData("WAIT 1 SAY FOO AND THEN, BAR")]
    [InlineData("DELAY 6 SAY A AND B")]
    [InlineData("WAITD 3 SAY SLOW AND STEADY")]
    [InlineData("AT BRIXX SAY HELLO AND GOODBYE")]
    [InlineData("LV 50 SAY CLIMBING AND TURNING")]
    [InlineData("AT TTE WAIT 5 SAY X AND Y")]
    [InlineData("wait 1 say foo and then, bar")]
    [InlineData("WAIT 1 SAY WAIT FOR THE TAG TO \"DISAPPEAR\", AND THEN, TYPE F4 (CALLSIGN) ENTER.")]
    [InlineData("ONHS SAY HOLDING SHORT AND WAITING")]
    [InlineData("OTG SAY CLIMBING AND TURNING")]
    public void NormalizeSeparatorAliases_PreservesSayAfterTransparentPrefixes(string input) =>
        // WAIT/DELAY/WAITD and condition verbs (AT/LV/ATFN/ONHO/ONH/ONHS/OTG) are transparent
        // prefixes: the token after them starts a command, so SAY there begins a literal
        // message whose AND/THEN words must not become separators.
        Assert.Equal(input, CommandSchemeParser.NormalizeSeparatorAliases(input));

    /// <summary>
    /// <c>OTG</c> ("on the go") is a condition prefix like <c>ONHS</c>: the canonicalizer keeps the
    /// prefix and its inner command in one block, and is case-insensitive about both.
    /// </summary>
    [Theory]
    [InlineData("OTG MLT 28L", "OTG MLT 28L")]
    [InlineData("otg mlt 28l", "OTG MLT 28L")]
    [InlineData("OTG CM 020", "OTG CM 020")]
    public void SchemeParser_OtgCondition_Canonicalizes(string input, string expected)
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound(input, Scheme);

        Assert.NotNull(result);
        Assert.Equal(expected, result.CanonicalString);
    }

    [Fact]
    public void NormalizeSeparatorAliases_ThenBeforeSayStillSubstitutes() =>
        // THEN before SAYF substitutes to `;`; the AND inside the SAYF literal stays put.
        Assert.Equal("H180 ; SAYF GOOD AND CLEAR", CommandSchemeParser.NormalizeSeparatorAliases("H180 THEN SAYF GOOD AND CLEAR"));

    [Fact]
    public void NormalizeSeparatorAliases_SaySubCommandPreservesAndUntilNextComma() =>
        // After `,`, SAYF is at sub-command-start and its literal runs only until the next `,`.
        // AND inside that literal must NOT be rewritten.
        Assert.Equal("H180 , SAYF FOO AND BAR", CommandSchemeParser.NormalizeSeparatorAliases("H180 , SAYF FOO AND BAR"));

    [Fact]
    public void NormalizeSeparatorAliases_SayBlockwideKeepsCommasLiteral() =>
        // SAYF at block start absorbs subsequent commas as literal text — AND after a literal comma
        // inside the SAY argument must still NOT be substituted.
        Assert.Equal("SAYF HELLO, WORLD AND PEACE", CommandSchemeParser.NormalizeSeparatorAliases("SAYF HELLO, WORLD AND PEACE"));

    [Fact]
    public void NormalizeSeparatorAliases_BlockBoundaryAfterSayResumesSubstitution() =>
        // SAYF block ends at `;`; the next block resumes normal AND/THEN substitution.
        Assert.Equal("SAYF HELLO WORLD; H180 , D250", CommandSchemeParser.NormalizeSeparatorAliases("SAYF HELLO WORLD; H180 AND D250"));

    // --- End-to-end ParseCompound: alias inputs produce same canonical as punctuation ---

    [Fact]
    public void ParseCompound_AndAlias_ProducesSameCanonicalAsComma()
    {
        CompoundParseResult? withAnd = CommandSchemeParser.ParseCompound("H180 AND D250", Scheme);
        CompoundParseResult? withComma = CommandSchemeParser.ParseCompound("H180, D250", Scheme);

        Assert.NotNull(withAnd);
        Assert.NotNull(withComma);
        Assert.Equal(withComma.CanonicalString, withAnd.CanonicalString);
    }

    [Fact]
    public void ParseCompound_ThenAlias_ProducesSameCanonicalAsSemicolon()
    {
        CompoundParseResult? withThen = CommandSchemeParser.ParseCompound("H180 THEN D250", Scheme);
        CompoundParseResult? withSemi = CommandSchemeParser.ParseCompound("H180; D250", Scheme);

        Assert.NotNull(withThen);
        Assert.NotNull(withSemi);
        Assert.Equal(withSemi.CanonicalString, withThen.CanonicalString);
    }

    [Fact]
    public void ParseCompound_MixedAndThen_ProducesSameCanonicalAsPunctuation()
    {
        CompoundParseResult? withAliases = CommandSchemeParser.ParseCompound("H180 AND D250 THEN CTO 28R", Scheme);
        CompoundParseResult? withPunct = CommandSchemeParser.ParseCompound("H180, D250; CTO 28R", Scheme);

        Assert.NotNull(withAliases);
        Assert.NotNull(withPunct);
        Assert.Equal(withPunct.CanonicalString, withAliases.CanonicalString);
    }

    [Fact]
    public void ParseCompound_SayfWithAndInLiteral_PreservesText()
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound("SAYF READING YOU LOUD AND CLEAR", Scheme);

        Assert.NotNull(result);
        Assert.Equal("SAY READING YOU LOUD AND CLEAR", result.CanonicalString);
    }

    [Fact]
    public void ParseCompound_WaitSayWithAndThen_PreservesMessageInCanonical()
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound("WAIT 1 SAY FOO AND THEN, BAR", Scheme);

        Assert.NotNull(result);
        Assert.Equal("WAIT 1; SAY FOO AND THEN, BAR", result.CanonicalString);
    }

    [Theory]
    [InlineData("SPEEDN 80")]
    [InlineData("SPDN 80")]
    [InlineData("SLN 80")]
    public void ParseCompound_ForceSpeedAliases_ProduceCanonicalSpdn(string input)
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound(input, Scheme);

        Assert.NotNull(result);
        Assert.Equal("SPDN 80", result.CanonicalString);
    }

    /// <summary>
    /// The pattern modifier's runway and altitude arguments have to survive the client canonicalizer
    /// exactly as the server describer renders them (issue #335): the text typed here is what the
    /// server re-parses, so a dropped pattern runway would fly a different circuit than the one typed.
    /// </summary>
    [Theory]
    [InlineData("MLT", "MLT")]
    [InlineData("MRT", "MRT")]
    [InlineData("MLT 28R", "MLT 28R")]
    [InlineData("mlt 28r", "MLT 28R")]
    [InlineData("MLT 28R 015", "MLT 28R 015")]
    [InlineData("MLT 28R 15", "MLT 28R 15")]
    [InlineData("MRT 15", "MRT 15")]
    [InlineData("MLT 33", "MLT 33")]
    [InlineData("CTO MLT 28R", "CTO MLT 28R")]
    [InlineData("CTO MLT 28R 15", "CTO MLT 28R 15")]
    [InlineData("CTO MRT 15", "CTO MRT 15")]
    [InlineData("COPT MLT 28L", "COPT MLT 28L")]
    [InlineData("TG 28R MLT 28L 15", "TG 28R MLT 28L 15")]
    public void ParseCompound_PatternModifierArguments_RoundTripThroughTheCanonicalizer(string input, string expected)
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound(input, Scheme);

        Assert.NotNull(result);
        Assert.Equal(expected, result.CanonicalString);
    }
}
