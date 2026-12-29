using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
/// <summary>
/// Tests for the ZOA scenario parse fixes: ExpandMultiCommand, ExpandWait,
/// alias additions, SAY comma handling, bare CAPP/JFAC, $ taxi prefix,
/// TRACK/ACCEPT/TG optional args, SP alias, HOLD flexibility, AT bare, WAIT fix.
/// </summary>
public sealed class ZoaParseFixTests : IDisposable
{
    // NavigationDatabase that resolves any of the fix names used in this test file.
    private static readonly NavigationDatabase Fixes = TestNavDbFactory.WithFixNames(
        "SUNOL",
        "OAK",
        "ARCHI",
        "BRIXX",
        "BESSA",
        "VPBCK",
        "RBL",
        "VPCOL",
        "OAK30NUM",
        "VPMID"
    );

    private readonly IDisposable _navDbScope;

    public ZoaParseFixTests()
    {
        _navDbScope = NavigationDatabase.ScopedOverride(Fixes);
    }

    public void Dispose() => _navDbScope.Dispose();

    // --- ExpandMultiCommand ---

    [Theory]
    [InlineData("FH 270 CM 5000", "FH 270, CM 5000")]
    [InlineData("TL 180 DM 3000", "TL 180, DM 3000")]
    [InlineData("TR 090 CM 100", "TR 090, CM 100")]
    [InlineData("CM 5000 FH 270", "CM 5000, FH 270")]
    [InlineData("DM 040 TL 180", "DM 040, TL 180")]
    [InlineData("SPD 210 DM 040", "SPD 210, DM 040")]
    [InlineData("FH 270 CM 5000 SPD 250", "FH 270, CM 5000, SPD 250")]
    [InlineData("DM 6000 FH 270 SPD 190", "DM 6000, FH 270, SPD 190")]
    public void ExpandMultiCommand_SplitsHeadingAltitudeCombos(string input, string expected) =>
        Assert.Equal(expected, CommandSchemeParser.ExpandMultiCommand(input));

    [Theory]
    [InlineData("FH 270")]
    [InlineData("CM 5000")]
    [InlineData("TAXI Y M1 HS A RWY 01L")]
    public void ExpandMultiCommand_LeavesNonMatchingInputUnchanged(string input) =>
        Assert.Equal(input, CommandSchemeParser.ExpandMultiCommand(input));

    [Fact]
    public void ParseCompound_FH_CM_ReturnsTwoCommands()
    {
        // First verify expansion works
        string expanded = CommandSchemeParser.ExpandMultiCommand("FH 270 CM 5000");
        Assert.Equal("FH 270, CM 5000", expanded);

        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("FH 270 CM 5000");

        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.Equal(2, result.Value!.Blocks[0].Commands.Count);
        Assert.IsType<FlyHeadingCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.IsType<ClimbMaintainCommand>(result.Value!.Blocks[0].Commands[1]);
    }

    // --- ExpandWait ---

    [Theory]
    [InlineData("WAIT 5 FH 270", "WAIT 5; FH 270")]
    [InlineData("WAIT 5 WAIT 10 FH 270", "WAIT 5; WAIT 10; FH 270")]
    [InlineData("DELAY 5 CM 3000", "WAIT 5; CM 3000")]
    public void ExpandWait_SplitsWaitFromFollowingCommand(string input, string expected) =>
        Assert.Equal(expected, CommandSchemeParser.ExpandWait(input));

    [Theory]
    [InlineData("WAIT 5")]
    [InlineData("FH 270")]
    [InlineData("CM 5000; SPD 250")]
    public void ExpandWait_LeavesNonWaitInputUnchanged(string input) => Assert.Equal(input, CommandSchemeParser.ExpandWait(input));

    [Theory]
    [InlineData("WAIT 1NM ERB 28R", "WAITD 1; ERB 28R")]
    [InlineData("DELAY 1.5nm FH 270", "WAITD 1.5; FH 270")]
    [InlineData("wait 2Nm", "WAITD 2")]
    [InlineData("WAIT 5 WAIT 1NM FH 270", "WAIT 5; WAITD 1; FH 270")]
    [InlineData("WAIT 1 NM ERB 28R", "WAITD 1; ERB 28R")]
    [InlineData("DELAY 2 nm", "WAITD 2")]
    [InlineData("WAIT .5NM", "WAITD 0.5")]
    [InlineData("WAIT .5 NM FH 270", "WAITD 0.5; FH 270")]
    public void ExpandWait_NauticalMileArgument_RewritesToWaitDistance(string input, string expected) =>
        Assert.Equal(expected, CommandSchemeParser.ExpandWait(input));

    [Theory]
    [InlineData("WAIT 30", "WAIT 30")]
    [InlineData("WAIT BRIXX", "AT BRIXX")]
    [InlineData("WAIT 1.5NMX", "AT 1.5NMX")]
    [InlineData("WAIT NM", "AT NM")]
    // A non-ASCII digit is not a distance: it must not reach the invariant number parse (which would throw).
    [InlineData("WAIT ١NM", "AT ١NM")]
    public void ExpandWait_NonNauticalMileArgument_KeepsExistingRewrite(string input, string expected) =>
        Assert.Equal(expected, CommandSchemeParser.ExpandWait(input));

    [Fact]
    public void ParseCompound_WaitNmThenErb_ReturnsWaitDistanceThenRightBase()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("WAIT 1NM ERB 28R");

        Assert.True(result.IsSuccess, result.Reason);
        Assert.Equal(2, result.Value!.Blocks.Count);
        WaitDistanceCommand wait = Assert.IsType<WaitDistanceCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.Equal(1.0, wait.DistanceNm);
        EnterRightBaseCommand erb = Assert.IsType<EnterRightBaseCommand>(result.Value!.Blocks[1].Commands[0]);
        Assert.Equal("28R", erb.RunwayId);
    }

    [Fact]
    public void ParseCompound_WaitDistanceDecimal_UnderCommaDecimalCulture_ParsesInvariant()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            ParseResult<CompoundCommand> result = CommandParser.ParseCompound("WAIT 1.5NM FH 270");

            Assert.True(result.IsSuccess, result.Reason);
            WaitDistanceCommand wait = Assert.IsType<WaitDistanceCommand>(result.Value!.Blocks[0].Commands[0]);
            Assert.Equal(1.5, wait.DistanceNm);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ParseCompound_WaitThenHeading_ReturnsTwoBlocks()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("WAIT 5 FH 270");

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Blocks.Count);
        Assert.IsType<WaitCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.IsType<FlyHeadingCommand>(result.Value!.Blocks[1].Commands[0]);
    }

    // --- CF alias for CFIX ---

    [Fact]
    public void Parse_CF_ReturnsCrossFixCommand()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("CF SUNOL 050");
        Assert.NotNull(result.Value);
        Assert.IsType<CrossFixCommand>(result.Value);
    }

    // --- HOLD direction aliases ---

    [Fact]
    public void Parse_Hold_RightAlias()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("HOLD SUNOL 090 10 RIGHT");
        Assert.NotNull(result.Value);
        Assert.IsType<HoldingPatternCommand>(result.Value);
    }

    [Fact]
    public void Parse_Hold_LeftAlias()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("HOLD SUNOL 090 10 LEFT");
        Assert.NotNull(result.Value);
        Assert.IsType<HoldingPatternCommand>(result.Value);
    }

    // --- SAY with commas ---

    [Fact]
    public void ParseCompound_SayWithComma_DoesNotSplit()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("SAY hello, world");

        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.Single(result.Value!.Blocks[0].Commands);
        SayCommand say = Assert.IsType<SayCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.Equal("hello, world", say.Text);
    }

    [Fact]
    public void ParseCompound_WaitSay_PreservesProseWithAndThen()
    {
        // Verbatim ZTL "TWR3 | LZU" AIRBOSS preset. The message contains commas, quotes,
        // interior WAIT/SAY words, and the literal words "AND THEN," — none of which may be
        // rewritten into separators once the WAIT 1 prefix is recognized as transparent.
        const string message =
            "WOULD LIKE TO INQUIRE: ARE THERE ANY ERRORS INVOLVING THE AUTOMATED AIR TRAFFIC CONTROLLERS ACQUIRING ANY TRACKS? "
            + "THE ERRORS MAY SAY SOMETHING ABOUT \"COULD NOT RUN STARS COMMAND INITIATECONTROL (CALLSIGN) (LETTERS): DUP NEW ID\". "
            + "IF THAT IS THE CASE, TYPE THE CALLSIGN SOMEWHERE ON YOUR SCREEN. "
            + "WAIT FOR THE TAG TO \"DISAPPEAR\", AND THEN, TYPE F4 (CALLSIGN) ENTER.";

        ParseResult<CompoundCommand> result = CommandParser.ParseCompound($"WAIT 1 SAY {message}");

        Assert.True(result.IsSuccess, result.Reason);
        Assert.Equal(2, result.Value!.Blocks.Count);
        WaitCommand wait = Assert.IsType<WaitCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.Equal(1, wait.Seconds);
        SayCommand say = Assert.IsType<SayCommand>(Assert.Single(result.Value!.Blocks[1].Commands));
        Assert.Equal(message, say.Text);
    }

    // --- Bare CAPP/JFAC ---

    [Fact]
    public void Parse_BareCapp_ReturnsNullApproachId()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("CAPP");
        Assert.NotNull(result.Value);
        ClearedApproachCommand capp = Assert.IsType<ClearedApproachCommand>(result.Value);
        Assert.Null(capp.ApproachId);
    }

    [Fact]
    public void Parse_BareJfac_ReturnsNullApproachId()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("JFAC");
        Assert.NotNull(result.Value);
        JoinFinalApproachCourseCommand jfac = Assert.IsType<JoinFinalApproachCourseCommand>(result.Value);
        Assert.Null(jfac.ApproachId);
    }

    // --- TAXI @ and $ prefix ---

    [Fact]
    public void Parse_TaxiDollarPrefix_ParsesAsSpot()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("TAXI Y $10");
        Assert.NotNull(result.Value);
        TaxiCommand taxi = Assert.IsType<TaxiCommand>(result.Value);
        Assert.Equal("10", taxi.DestinationSpot);
        Assert.Null(taxi.DestinationParking);
    }

    [Fact]
    public void Parse_TaxiAtPrefix_ParsesAsParking()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("TAXI Y @A10");
        Assert.NotNull(result.Value);
        TaxiCommand taxi = Assert.IsType<TaxiCommand>(result.Value);
        Assert.Equal("A10", taxi.DestinationParking);
        Assert.Null(taxi.DestinationSpot);
    }

    /// <summary>The callsign is stored as aircraft carry it, so every reader that compares it finds the aircraft.</summary>
    [Fact]
    public void Parse_GiveWayInLowerCase_StoresTheCallsignInUpperCase()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("giveway swa200");
        Assert.Equal("SWA200", Assert.IsType<GiveWayCommand>(result.Value).TargetCallsign);
    }

    // --- Alias additions ---

    [Theory]
    [InlineData("GW UAL123", typeof(GiveWayCommand))]
    [InlineData("SLN 250", typeof(ForceSpeedCommand))]
    [InlineData("SCRATCHPAD ABC", typeof(Scratchpad1Command))]
    [InlineData("SPAWNDELAY 5", typeof(SpawnDelayCommand))]
    [InlineData("DELAY 5", typeof(WaitCommand))]
    [InlineData("SQV", typeof(SquawkVfrCommand))]
    [InlineData("SN", typeof(SquawkNormalCommand))]
    [InlineData("SQS", typeof(SquawkStandbyCommand))]
    [InlineData("ID", typeof(IdentCommand))]
    [InlineData("POS", typeof(LineUpAndWaitCommand))]
    [InlineData("LU", typeof(LineUpAndWaitCommand))]
    [InlineData("PH", typeof(LineUpAndWaitCommand))]
    public void Parse_NewAliases(string input, Type expectedType)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);
        Assert.NotNull(result.Value);
        Assert.IsType(expectedType, result.Value);
    }

    // --- GW as compound condition ---

    [Fact]
    public void ParseCompound_GW_WithTaxi_AsCondition()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("GW UAL123 TAXI T U W");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.IsType<GiveWayCondition>(result.Value!.Blocks[0].Condition);
        Assert.Single(result.Value!.Blocks[0].Commands);
        Assert.IsType<TaxiCommand>(result.Value!.Blocks[0].Commands[0]);
    }

    [Fact]
    public void ParseCompound_GW_WithRwyTaxi_AsCondition()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("GW UAL123 RWY 17L TAXI T U W");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.IsType<GiveWayCondition>(result.Value!.Blocks[0].Condition);
    }

    [Fact]
    public void ParseCompound_GW_WithLocation()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("GW AAL1944 G");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.Null(result.Value!.Blocks[0].Condition);
        GiveWayCommand gw = Assert.IsType<GiveWayCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.Equal("AAL1944", gw.TargetCallsign);
        Assert.Equal("G", gw.Location);
    }

    [Fact]
    public void ParseCompound_GW_WithPush_AsCondition()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("BEHIND UAL1744 PUSH T9");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.IsType<GiveWayCondition>(result.Value!.Blocks[0].Condition);
        var cond = (GiveWayCondition)result.Value!.Blocks[0].Condition!;
        Assert.Equal("UAL1744", cond.TargetCallsign);
        Assert.Single(result.Value!.Blocks[0].Commands);
        PushbackCommand push = Assert.IsType<PushbackCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.Equal("T9", push.Taxiway);
    }

    [Fact]
    public void ParseCompound_GW_WithForcedPush_AsCondition()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("BEHIND UAL1744 PUSHF T9");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        GiveWayCondition cond = Assert.IsType<GiveWayCondition>(result.Value!.Blocks[0].Condition);
        Assert.Equal("UAL1744", cond.TargetCallsign);
        PushbackCommand push = Assert.IsType<PushbackCommand>(Assert.Single(result.Value!.Blocks[0].Commands));
        Assert.Equal("T9", push.Taxiway);
        Assert.True(push.Forced);
    }

    [Fact]
    public void ParseCompound_GW_WithFollowG_AsCondition()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("BEHIND UAL1744 FOLLOWG SWA123");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.IsType<GiveWayCondition>(result.Value!.Blocks[0].Condition);
        var cond = (GiveWayCondition)result.Value!.Blocks[0].Condition!;
        Assert.Equal("UAL1744", cond.TargetCallsign);
        Assert.Single(result.Value!.Blocks[0].Commands);
        FollowGroundCommand follow = Assert.IsType<FollowGroundCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.Equal("SWA123", follow.TargetCallsign);
    }

    // --- CTOMRT/CTOMLT ---

    [Fact]
    public void Parse_Ctomrt()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("CTOMRT");
        Assert.NotNull(result.Value);
        Assert.IsType<ClearedForTakeoffCommand>(result.Value);
    }

    [Fact]
    public void Parse_Ctomlt()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("CTOMLT");
        Assert.NotNull(result.Value);
        Assert.IsType<ClearedForTakeoffCommand>(result.Value);
    }

    // --- TRACK with optional TCP ---

    [Fact]
    public void Parse_TrackWithTcp_ReturnsTcpCode()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("TRACK OAK_41_CTR");
        Assert.NotNull(result.Value);
        TrackAircraftCommand track = Assert.IsType<TrackAircraftCommand>(result.Value);
        Assert.Equal("OAK_41_CTR", track.TcpCode);
    }

    [Fact]
    public void Parse_TrackBare_ReturnsNullTcpCode()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("TRACK");
        Assert.NotNull(result.Value);
        TrackAircraftCommand track = Assert.IsType<TrackAircraftCommand>(result.Value);
        Assert.Null(track.TcpCode);
    }

    // --- ACCEPT with optional callsign ---

    [Fact]
    public void Parse_AcceptWithCallsign_ReturnsCallsign()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("ACCEPT JBU33");
        Assert.NotNull(result.Value);
        AcceptHandoffCommand accept = Assert.IsType<AcceptHandoffCommand>(result.Value);
        Assert.Equal("JBU33", accept.Callsign);
    }

    // --- SP alias for SP1 ---

    [Fact]
    public void Parse_SP_Alias_ReturnsScratchpad1()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("SP OA1");
        Assert.NotNull(result.Value);
        Scratchpad1Command sp = Assert.IsType<Scratchpad1Command>(result.Value);
        Assert.Equal("OA1", sp.Text);
    }

    // --- AT + track/scratchpad commands ---

    [Fact]
    public void ParseCompound_AT_Track_WithTcp()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("AT OAK TRACK OAK_41_CTR");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.IsType<AtFixCondition>(result.Value!.Blocks[0].Condition);
        Assert.Single(result.Value!.Blocks[0].Commands);
        TrackAircraftCommand track = Assert.IsType<TrackAircraftCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.Equal("OAK_41_CTR", track.TcpCode);
    }

    [Fact]
    public void ParseCompound_AT_SP_Scratchpad()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("AT ARCHI SP +RGT");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.IsType<AtFixCondition>(result.Value!.Blocks[0].Condition);
        Assert.Single(result.Value!.Blocks[0].Commands);
        Assert.IsType<Scratchpad1Command>(result.Value!.Blocks[0].Commands[0]);
    }

    // --- TG with optional runway ---

    [Fact]
    public void Parse_TG_WithRunway()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("TG 31");
        Assert.NotNull(result.Value);
        TouchAndGoCommand tg = Assert.IsType<TouchAndGoCommand>(result.Value);
        Assert.Equal("31", tg.RunwayId);
    }

    [Fact]
    public void Parse_TG_Bare()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("TG");
        Assert.NotNull(result.Value);
        TouchAndGoCommand tg = Assert.IsType<TouchAndGoCommand>(result.Value);
        Assert.Null(tg.RunwayId);
    }

    // --- SPD in ExpandMultiCommand ---

    [Fact]
    public void ExpandMultiCommand_SPD_DM() => Assert.Equal("SPD 210, DM 040", CommandSchemeParser.ExpandMultiCommand("SPD 210 DM 040"));

    // --- HOLD flexibility ---

    [Fact]
    public void Parse_Hold_4Tokens_NoDirection_DefaultsRight()
    {
        // HOLD VPBCK 080 10 → fix=VPBCK, course=080, leg=10nm, direction=Right (default)
        ParseResult<ParsedCommand> result = CommandParser.Parse("HOLD VPBCK 080 10");
        Assert.NotNull(result.Value);
        HoldingPatternCommand hold = Assert.IsType<HoldingPatternCommand>(result.Value);
        Assert.Equal("VPBCK", hold.FixName);
        Assert.Equal(80, hold.InboundCourse);
        Assert.Equal(10.0, hold.LegLength);
        Assert.Equal(TurnDirection.Right, hold.Direction);
    }

    [Fact]
    public void Parse_Hold_3Tokens_Direction_LeavesLegOmitted()
    {
        // HOLD RBL 341 RIGHT → fix=RBL, course=341, direction=Right, leg omitted: the altitude standard, resolved at dispatch
        ParseResult<ParsedCommand> result = CommandParser.Parse("HOLD RBL 341 RIGHT");
        Assert.NotNull(result.Value);
        HoldingPatternCommand hold = Assert.IsType<HoldingPatternCommand>(result.Value);
        Assert.Equal("RBL", hold.FixName);
        Assert.Equal(341, hold.InboundCourse);
        Assert.Equal(TurnDirection.Right, hold.Direction);
        Assert.Null(hold.LegLength);
        Assert.True(hold.IsMinuteBased);
    }

    [Fact]
    public void Parse_Hold_Course000_Fails()
    {
        // The inbound course is 001-360: 360 and 000 name the same course, and only 360 is accepted.
        ParseResult<ParsedCommand> result = CommandParser.Parse("HOLDP SUNOL 000 R");
        Assert.False(result.IsSuccess);
        Assert.Contains("invalid inbound course '000' (001-360)", result.Reason!);
    }

    [Fact]
    public void Parse_Hold_Course360_Parses()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("HOLDP SUNOL 360 R");
        Assert.NotNull(result.Value);
        HoldingPatternCommand hold = Assert.IsType<HoldingPatternCommand>(result.Value);
        Assert.Equal(360, hold.InboundCourse);
    }

    [Fact]
    public void Parse_Hold_DecimalLeg_UnderGermanCulture_ParsesInvariantly()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            ParseResult<ParsedCommand> result = CommandParser.Parse("HOLDP SUNOL 090 1.5M R");
            Assert.NotNull(result.Value);
            HoldingPatternCommand hold = Assert.IsType<HoldingPatternCommand>(result.Value);
            Assert.Equal(1.5, hold.LegLength);
            Assert.True(hold.IsMinuteBased);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("1e1")]
    [InlineData("-1")]
    [InlineData("INFINITY")]
    [InlineData("INFINITYM")]
    public void Parse_Hold_NonDecimalLeg_Fails(string leg)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse($"HOLDP SUNOL 090 {leg} R");
        Assert.False(result.IsSuccess);
        Assert.Contains("invalid hold leg length", result.Reason!);
    }

    [Fact]
    public void Parse_Hold_4Tokens_Standard_StillWorks()
    {
        // Regression: HOLD SUNOL 090 10 RIGHT → standard 4-token form
        ParseResult<ParsedCommand> result = CommandParser.Parse("HOLD SUNOL 090 10 RIGHT");
        Assert.NotNull(result.Value);
        HoldingPatternCommand hold = Assert.IsType<HoldingPatternCommand>(result.Value);
        Assert.Equal("SUNOL", hold.FixName);
        Assert.Equal(90, hold.InboundCourse);
        Assert.Equal(10.0, hold.LegLength);
        Assert.False(hold.IsMinuteBased);
        Assert.Equal(TurnDirection.Right, hold.Direction);
    }

    // --- WAIT with fix name ---

    [Fact]
    public void ExpandWait_FixName_RewritesToAT()
    {
        // WAIT OAK WAIT 100 DM 5000 → AT OAK WAIT 100 DM 5000
        // (AT prefix is not a WAIT verb, so ExpandWait passes it through;
        //  the AT condition extraction + second ExpandWait in ParseBlockToCanonical does the rest)
        string expanded = CommandSchemeParser.ExpandWait("WAIT OAK WAIT 100 DM 5000");
        Assert.Equal("AT OAK WAIT 100 DM 5000", expanded);
    }

    [Fact]
    public void ParseCompound_WaitFixName_ParsesAsATCondition()
    {
        // End-to-end: WAIT OAK WAIT 100 DM 5000 → AT OAK condition + WAIT 100 + DM 5000
        var scheme = CommandScheme.Default();
        CompoundParseResult? result = CommandSchemeParser.ParseCompound("WAIT OAK WAIT 100 DM 5000", scheme);
        Assert.NotNull(result);
        Assert.Contains("AT OAK", result.CanonicalString);
    }

    // --- AT bare ---

    [Fact]
    public void ParseCompound_AT_Bare_ConditionOnly()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("AT BRIXX");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.IsType<AtFixCondition>(result.Value!.Blocks[0].Condition);
        Assert.Empty(result.Value!.Blocks[0].Commands);
    }

    // --- WAIT N HOLD (combination of WAIT expansion + HOLD 3-token) ---

    [Fact]
    public void ParseCompound_Wait_Hold_3Tokens()
    {
        // WAIT 150 HOLD RBL 341 RIGHT → WAIT 150; HOLD RBL 341 RIGHT
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("WAIT 150 HOLD RBL 341 RIGHT");
        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Blocks.Count);
        Assert.IsType<WaitCommand>(result.Value!.Blocks[0].Commands[0]);
        Assert.IsType<HoldingPatternCommand>(result.Value!.Blocks[1].Commands[0]);
    }

    // --- PO bare (point out with no TCP) ---

    [Fact]
    public void Parse_PO_Bare_ReturnsNullTcpCode()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("PO");
        Assert.NotNull(result.Value);
        PointOutCommand po = Assert.IsType<PointOutCommand>(result.Value);
        Assert.Null(po.TcpCode);
    }

    [Fact]
    public void ParseCompound_AT_PO_Bare()
    {
        ParseResult<CompoundCommand> result = CommandParser.ParseCompound("AT BESSA PO");
        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Blocks);
        Assert.IsType<AtFixCondition>(result.Value!.Blocks[0].Condition);
        Assert.Single(result.Value!.Blocks[0].Commands);
        Assert.IsType<PointOutCommand>(result.Value!.Blocks[0].Commands[0]);
    }

    // --- DCT greedy fix resolution (must reject unknown fix names) ---

    [Theory]
    [InlineData("DCT VPCOL DM 020", "DCT VPCOL, DM 020")]
    [InlineData("DM 020 DCT VPCOL", "DM 020, DCT VPCOL")]
    [InlineData("DCT VPCOL CM 030", "DCT VPCOL, CM 030")]
    [InlineData("DCT VPCOL FH 270", "DCT VPCOL, FH 270")]
    public void ExpandMultiCommand_DCT_DoesNotSwallowFollowingVerbs(string input, string expected) =>
        Assert.Equal(expected, CommandSchemeParser.ExpandMultiCommand(input));

    [Fact]
    public void ParseDirectTo_RejectsUnknownFixNames()
    {
        // "DCT VPCOL NOTAFIX" must fail — NOTAFIX is not in the navdb
        ParseResult<ParsedCommand> result = CommandParser.Parse("DCT VPCOL NOTAFIX");
        Assert.False(result.IsSuccess);
        Assert.Contains("NOTAFIX", result.Reason!);
    }

    [Fact]
    public void ParseCompound_DCT_DM_WithoutComma_MatchesWithComma()
    {
        // "DCT VPCOL DM 020; ERD 28R" must behave like "DCT VPCOL, DM 020; ERD 28R"
        ParseResult<CompoundCommand> withComma = CommandParser.ParseCompound("DCT VPCOL, DM 020; ERD 28R");
        ParseResult<CompoundCommand> withoutComma = CommandParser.ParseCompound("DCT VPCOL DM 020; ERD 28R");

        Assert.True(withComma.IsSuccess, $"With comma: {withComma.Reason}");
        Assert.True(withoutComma.IsSuccess, $"Without comma: {withoutComma.Reason}");

        Assert.Equal(withComma.Value!.Blocks[0].Commands.Count, withoutComma.Value!.Blocks[0].Commands.Count);
        Assert.IsType<DirectToCommand>(withoutComma.Value!.Blocks[0].Commands[0]);
        Assert.IsType<DescendMaintainCommand>(withoutComma.Value!.Blocks[0].Commands[1]);
    }

    // --- DCT list followed by a verb that is also a fix name (CM): backtrack the greedy span ---

    [Fact]
    public void ParseCompound_AtFixDctThenCm_SplitsCmOffTheFixList()
    {
        TestVnasData.EnsureInitialized();
        using IDisposable real = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);

        CompoundParseResult? client = CommandSchemeParser.ParseCompound(
            "AT UXEWE DCT FOZZY CM 5200",
            CommandScheme.Default(),
            out ParseFailure? failure
        );
        Assert.Null(failure);
        Assert.NotNull(client);
        Assert.Equal("AT UXEWE DCT FOZZY, CM 5200", client.CanonicalString);

        ParseResult<CompoundCommand> server = CommandParser.ParseCompound("AT UXEWE DCT FOZZY CM 5200");
        Assert.True(server.IsSuccess, server.Reason);
        ParsedBlock block = Assert.Single(server.Value!.Blocks);
        Assert.Equal("UXEWE", Assert.IsType<AtFixCondition>(block.Condition).FixName);
        Assert.Equal(2, block.Commands.Count);
        Assert.Equal(["FOZZY"], Assert.IsType<DirectToCommand>(block.Commands[0]).Fixes.Select(f => f.Name));
        Assert.Equal(5200, Assert.IsType<ClimbMaintainCommand>(block.Commands[1]).Altitude);
    }

    [Fact]
    public void ParseCompound_WaitDctThenCm_SplitsCmOffTheFixList()
    {
        TestVnasData.EnsureInitialized();
        using IDisposable real = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);

        CompoundParseResult? client = CommandSchemeParser.ParseCompound(
            "WAIT 120 DCT KDTO CM 6500",
            CommandScheme.Default(),
            out ParseFailure? failure
        );
        Assert.Null(failure);
        Assert.NotNull(client);
        Assert.Equal("WAIT 120; DCT KDTO, CM 6500", client.CanonicalString);

        ParseResult<CompoundCommand> server = CommandParser.ParseCompound("WAIT 120 DCT KDTO CM 6500");
        Assert.True(server.IsSuccess, server.Reason);
        Assert.Equal(2, server.Value!.Blocks.Count);
        Assert.Equal(120, Assert.IsType<WaitCommand>(Assert.Single(server.Value.Blocks[0].Commands)).Seconds);
        List<ParsedCommand> commands = server.Value.Blocks[1].Commands;
        Assert.Equal(2, commands.Count);
        Assert.Equal(["KDTO"], Assert.IsType<DirectToCommand>(commands[0]).Fixes.Select(f => f.Name));
        Assert.Equal(6500, Assert.IsType<ClimbMaintainCommand>(commands[1]).Altitude);
    }

    [Fact]
    public void ExpandMultiCommand_DctThenDm_RealNavData_StillSplits()
    {
        TestVnasData.EnsureInitialized();
        using IDisposable real = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);

        Assert.Equal("DCT BILLA, DM 4800", CommandSchemeParser.ExpandMultiCommand("DCT BILLA DM 4800"));
    }
}
