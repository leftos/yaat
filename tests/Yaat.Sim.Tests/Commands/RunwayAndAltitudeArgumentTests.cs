using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Commands.Arguments;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// Runway-versus-altitude is decided by <em>position</em>, not by the token alone: where both types are
/// candidates the runway binds first (so <c>MLT 15</c> is runway 15 and a field's 12/15/30/33 can be
/// named), and once the runway slot is bound the next slot is an altitude only, with the full
/// <see cref="AltitudeResolver"/> grammar — two-digit shorthand included (<c>MLT 28R 15</c> is 1,500 ft).
/// The exhaustive sweep below is the guard: every token shape either binds the way the rule says or is
/// rejected, in both positions.
/// </summary>
public class RunwayAndAltitudeArgumentTests
{
    /// <summary>The pattern modifier's shapes: nothing, a runway, an altitude, or a runway then an altitude.</summary>
    private static readonly CommandArgumentType[][] Shapes =
    [
        [],
        [CommandArgumentType.Runway],
        [CommandArgumentType.Altitude],
        [CommandArgumentType.Runway, CommandArgumentType.Altitude],
    ];

    /// <summary>Every numeric token 0–9999, its zero-padded two-digit form, each with no suffix and with L/C/R.</summary>
    private static IEnumerable<string> AllTokens()
    {
        foreach (string? suffix in new[] { "", "L", "C", "R" })
        {
            for (int number = 0; number <= 9999; number++)
            {
                yield return $"{number}{suffix}";
                if (number < 10)
                {
                    yield return $"{number:D2}{suffix}";
                }
            }
        }
    }

    /// <summary>The rule as stated: one or two digits naming 01–36, with an optional L/C/R suffix.</summary>
    private static bool IsRunwayShaped(string token)
    {
        string digits = (token.Length > 0) && (token[^1] is 'L' or 'C' or 'R') ? token[..^1] : token;
        return (digits.Length is 1 or 2) && int.TryParse(digits, out int number) && (number is >= 1 and <= 36);
    }

    [Fact]
    public void AmbiguousPosition_BindsARunwayWhenTheTokenIsRunwayShaped_AnAltitudeOtherwise()
    {
        foreach (string token in AllTokens())
        {
            CommandArgumentResolution resolution = CommandArgumentResolver.Resolve([token], Shapes);

            if (IsRunwayShaped(token))
            {
                Assert.True(resolution.Failure is null, $"'{token}' should bind as a runway but failed: {resolution.Failure}");
                Assert.True(resolution.Has(CommandArgumentType.Runway), $"'{token}' bound as {resolution.Values[0].Type}, expected Runway");
            }
            else if (AltitudeResolver.Resolve(token) is { } feet)
            {
                Assert.True(resolution.Failure is null, $"'{token}' should bind as an altitude but failed: {resolution.Failure}");
                Assert.True(resolution.Has(CommandArgumentType.Altitude), $"'{token}' bound as {resolution.Values[0].Type}, expected Altitude");
                Assert.Equal(feet, resolution.ValueOf<int>(CommandArgumentType.Altitude));
            }
            else
            {
                Assert.False(resolution.Failure is null, $"'{token}' is neither a runway nor an altitude and must be rejected");
            }
        }
    }

    [Fact]
    public void AfterABoundRunway_EveryAltitudeTokenBindsAsAnAltitude()
    {
        foreach (string token in AllTokens())
        {
            CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(["28R", token], Shapes);
            int? expected = AltitudeResolver.Resolve(token);

            if (expected is { } feet)
            {
                Assert.True(resolution.Failure is null, $"'28R {token}' should bind {token} as an altitude but failed: {resolution.Failure}");
                Assert.Equal("28R", resolution.ValueOf<string>(CommandArgumentType.Runway));
                Assert.Equal(feet, resolution.ValueOf<int>(CommandArgumentType.Altitude));
            }
            else
            {
                Assert.False(resolution.Failure is null, $"'28R {token}' must be rejected — {token} is not an altitude");
            }
        }
    }

    [Theory]
    [InlineData("9", "09")]
    [InlineData("09", "09")]
    [InlineData("15", "15")]
    [InlineData("28R", "28R")]
    [InlineData("28r", "28R")]
    [InlineData("1L", "01L")]
    [InlineData("36", "36")]
    [InlineData("18C", "18C")]
    public void RunwayArgument_AcceptsRunwayShapes_Normalized(string token, string expected) =>
        Assert.Equal(expected, RunwayArgument.TryParse(token));

    [Theory]
    [InlineData("015")] // three digits — an altitude, never a runway
    [InlineData("1500")]
    [InlineData("100")]
    [InlineData("0")] // no runway 0
    [InlineData("37")] // designators stop at 36
    [InlineData("28X")] // X is not a runway suffix
    [InlineData("")]
    [InlineData("KOAK+010")]
    public void RunwayArgument_RejectsEverythingElse(string token) => Assert.Null(RunwayArgument.TryParse(token));

    /// <summary>
    /// The altitude validator keeps the whole <see cref="AltitudeResolver"/> grammar — the two-digit
    /// shorthand included. Which of the two types claims a token is the resolver's job, not this one's.
    /// </summary>
    [Theory]
    [InlineData("15", 1500)]
    [InlineData("015", 1500)]
    [InlineData("020", 2000)]
    [InlineData("1500", 1500)]
    [InlineData("100", 10000)]
    public void AltitudeArgument_ReadsEveryAltitudeForm(string token, int expected) => Assert.Equal(expected, AltitudeArgument.TryParse(token));

    [Theory]
    [InlineData("28R")]
    [InlineData("28X")]
    [InlineData("0")]
    [InlineData("")]
    public void AltitudeArgument_RejectsWhatIsNotAnAltitude(string token) => Assert.Null(AltitudeArgument.TryParse(token));

    // ---------------------------------------------------------------------------------------------
    // Overload resolution
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Resolve_NoTokens_MatchesTheEmptyShape()
    {
        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve([], Shapes);

        Assert.Null(resolution.Failure);
        Assert.False(resolution.Has(CommandArgumentType.Runway));
        Assert.False(resolution.Has(CommandArgumentType.Altitude));
    }

    [Fact]
    public void Resolve_RunwayOnly_PicksTheRunwayOverload()
    {
        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(["33"], Shapes);

        Assert.Null(resolution.Failure);
        Assert.Equal("33", resolution.ValueOf<string>(CommandArgumentType.Runway));
        Assert.False(resolution.Has(CommandArgumentType.Altitude));
    }

    [Fact]
    public void Resolve_ThreeDigitToken_PicksTheAltitudeOverload()
    {
        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(["015"], Shapes);

        Assert.Null(resolution.Failure);
        Assert.False(resolution.Has(CommandArgumentType.Runway));
        Assert.Equal(1500, resolution.ValueOf<int>(CommandArgumentType.Altitude));
    }

    [Fact]
    public void Resolve_RunwayThenTwoDigitAltitude_FillsBothSlots()
    {
        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(["28R", "15"], Shapes);

        Assert.Null(resolution.Failure);
        Assert.Equal("28R", resolution.ValueOf<string>(CommandArgumentType.Runway));
        Assert.Equal(1500, resolution.ValueOf<int>(CommandArgumentType.Altitude));
        Assert.Equal("15", resolution.TokenOf(CommandArgumentType.Altitude));
    }

    /// <summary>Two runway-shaped tokens: the second slot is an altitude, and 28L is not one.</summary>
    [Fact]
    public void Resolve_SecondRunwayDesignator_FailsNamingThePosition()
    {
        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(["28R", "28L"], Shapes);

        Assert.NotNull(resolution.Failure);
        Assert.Contains("'28L'", resolution.Failure, StringComparison.Ordinal);
        Assert.Contains("after runway 28R", resolution.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_UnreadableFirstToken_NamesBothCandidateTypes()
    {
        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(["BOGUS"], Shapes);

        Assert.NotNull(resolution.Failure);
        Assert.Contains("BOGUS", resolution.Failure, StringComparison.Ordinal);
        Assert.Contains("runway", resolution.Failure, StringComparison.Ordinal);
        Assert.Contains("altitude", resolution.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_MoreTokensThanAnyOverloadTakes_Fails()
    {
        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(["28R", "015", "020"], Shapes);

        Assert.NotNull(resolution.Failure);
        Assert.Contains("'020'", resolution.Failure, StringComparison.Ordinal);
        Assert.Contains("no more arguments", resolution.Failure, StringComparison.Ordinal);
    }

    /// <summary>An overload that still needs an argument is a failure, not a silent partial match.</summary>
    [Fact]
    public void Resolve_ShapeNeedingMoreArguments_Fails()
    {
        CommandArgumentType[][] runwayThenAltitudeOnly =
        [
            [CommandArgumentType.Runway, CommandArgumentType.Altitude],
        ];

        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(["28R"], runwayThenAltitudeOnly);

        Assert.NotNull(resolution.Failure);
        Assert.Contains("altitude", resolution.Failure, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------------------------------
    // Terminal commands read their altitude through AltitudeResolver (YAAT-3922)
    // ---------------------------------------------------------------------------------------------

    /// <summary>LA reads its restriction as every command does: 1-3 digits are hundreds, so LA 600 is 60,000 ft.</summary>
    [Theory]
    [InlineData("LA 6", 600)]
    [InlineData("LA 006", 600)]
    [InlineData("LA 15", 1500)]
    [InlineData("LA 600", 60000)]
    [InlineData("LA 1500", 1500)]
    public void LowApproach_ReadsTheSharedAltitude(string input, int expectedFt)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(input);

        LowApproachCommand la = Assert.IsType<LowApproachCommand>(parsed.Value);
        Assert.Equal(expectedFt, la.AtOrAboveAltitude);
    }

    /// <summary>TA and CRUISE (YAAT names) read the shared altitude and keep whole hundreds; TA 0 clears; P is ERAM's prefix.</summary>
    [Theory]
    [InlineData("TA 5000", 50)]
    [InlineData("TA 50", 50)]
    [InlineData("TA 120", 120)]
    [InlineData("TA 0", 0)]
    [InlineData("TA P120", 120)]
    [InlineData("TEMPALT 5000", 50)]
    [InlineData("TEMP 050", 50)]
    public void TemporaryAltitude_ReadsTheSharedAltitudeInHundreds(string input, int expectedHundreds)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(input);

        TemporaryAltitudeCommand ta = Assert.IsType<TemporaryAltitudeCommand>(parsed.Value);
        Assert.Equal(expectedHundreds, ta.AltitudeHundreds);
    }

    [Theory]
    [InlineData("CRUISE 5000", 50)]
    [InlineData("CRUISE 50", 50)]
    [InlineData("CRUISE 120", 120)]
    [InlineData("CRUISE P120", 120)]
    public void Cruise_ReadsTheSharedAltitudeInHundreds(string input, int expectedHundreds)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(input);

        CruiseCommand cruise = Assert.IsType<CruiseCommand>(parsed.Value);
        Assert.Equal(expectedHundreds, cruise.AltitudeHundreds);
    }

    [Theory]
    [InlineData("TA 5050")]
    [InlineData("CRUISE 5050")]
    public void TemporaryAndCruiseAltitude_NotAWholeHundred_IsRefused(string input)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(input);

        Assert.False(parsed.IsSuccess, $"'{input}' was accepted");
        Assert.Contains("takes whole hundreds of feet (5000 or 50)", parsed.Reason, StringComparison.Ordinal);
    }

    /// <summary>QQ and QZ are ERAM's names, so they keep ERAM's hundreds-only field exactly as before.</summary>
    [Theory]
    [InlineData("QQ 120", 120)]
    [InlineData("QQ 5050", 50)]
    [InlineData("QQ P120", 120)]
    public void Qq_KeepsTheEramHundredsField(string input, int expectedHundreds)
    {
        TemporaryAltitudeCommand ta = Assert.IsType<TemporaryAltitudeCommand>(CommandParser.Parse(input).Value);
        Assert.Equal(expectedHundreds, ta.AltitudeHundreds);
    }

    [Theory]
    [InlineData("QZ 120", 120)]
    [InlineData("QZ 5050", 50)]
    public void Qz_KeepsTheEramHundredsField(string input, int expectedHundreds)
    {
        CruiseCommand cruise = Assert.IsType<CruiseCommand>(CommandParser.Parse(input).Value);
        Assert.Equal(expectedHundreds, cruise.AltitudeHundreds);
    }

    /// <summary>CFIX reads the AGL form the shared parser reads, on the real KOAK elevation.</summary>
    [Fact]
    public void Cfix_AcceptsTheAglForm()
    {
        double? elevation = NavigationDatabase.Instance.GetAirportElevation("KOAK");
        Assert.NotNull(elevation);

        CrossFixCommand cfix = Assert.IsType<CrossFixCommand>(CommandParser.Parse("CFIX SUNOL KOAK+010").Value);
        Assert.Equal((int)Math.Round(elevation.Value) + 1000, cfix.Altitude);
        Assert.Equal(CrossFixAltitudeType.At, cfix.AltType);
    }

    [Theory]
    [InlineData("CFIX SUNOL A050", 5000, CrossFixAltitudeType.AtOrAbove)]
    [InlineData("CFIX SUNOL B5000", 5000, CrossFixAltitudeType.AtOrBelow)]
    [InlineData("CFIX SUNOL 050", 5000, CrossFixAltitudeType.At)]
    public void Cfix_KeepsTheAtOrAboveAndBelowPrefixes(string input, int expectedFt, CrossFixAltitudeType expectedType)
    {
        CrossFixCommand cfix = Assert.IsType<CrossFixCommand>(CommandParser.Parse(input).Value);
        Assert.Equal(expectedFt, cfix.Altitude);
        Assert.Equal(expectedType, cfix.AltType);
    }

    /// <summary>An inline altitude that does not parse refuses the command instead of being dropped.</summary>
    [Theory]
    [InlineData("DCTF SUNOL/+050")]
    [InlineData("DCTF SUNOL/BOGUS")]
    [InlineData("DCTF OAK090010/+050")]
    [InlineData("CAPP DCT SUNOL CFIX +050 ILS28R")]
    [InlineData("CFIX SUNOL +050")]
    public void BadInlineAltitude_IsRefused(string input)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(input);

        Assert.False(parsed.IsSuccess, $"'{input}' was accepted as {parsed.Value}");
    }

    // ---------------------------------------------------------------------------------------------
    // The typed ERAM verb through the client, CVIA/DVIA, and canonical writers
    // ---------------------------------------------------------------------------------------------

    /// <summary>The client's canonical text keeps QQ/QZ when typed, so the server reads ERAM's field; TA keeps the shared reading.</summary>
    [Theory]
    [InlineData("QQ 5050", 50)]
    [InlineData("QZ 5050", 50)]
    [InlineData("TA 5000", 50)]
    public void SchemeCanonical_KeepsTheTypedEramVerb(string typed, int expectedHundreds)
    {
        CompoundParseResult? canonical = CommandSchemeParser.ParseCompound(typed, CommandScheme.Default());
        Assert.NotNull(canonical);

        ParsedCommand cmd = Assert.IsType<ParsedCommand>(CommandParser.Parse(canonical.CanonicalString).Value, exactMatch: false);
        int hundreds = cmd switch
        {
            TemporaryAltitudeCommand ta => ta.AltitudeHundreds,
            CruiseCommand cruise => cruise.AltitudeHundreds,
            _ => throw new InvalidOperationException($"unexpected {cmd}"),
        };
        Assert.Equal(expectedHundreds, hundreds);
    }

    [Fact]
    public void SchemeCanonical_TaNotAWholeHundred_IsRefused()
    {
        CompoundParseResult? canonical = CommandSchemeParser.ParseCompound("TA 5050", CommandScheme.Default());
        Assert.NotNull(canonical);

        ParseResult<ParsedCommand> parsed = CommandParser.Parse(canonical.CanonicalString);
        Assert.False(parsed.IsSuccess, $"'{canonical.CanonicalString}' was accepted");
        Assert.Contains("takes whole hundreds of feet (5000 or 50)", parsed.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CVIA 050", 5000)]
    [InlineData("CVIA 5000", 5000)]
    public void Cvia_ReadsTheSharedAltitude(string input, int expectedFt)
    {
        ClimbViaCommand cvia = Assert.IsType<ClimbViaCommand>(CommandParser.Parse(input).Value);
        Assert.Equal(expectedFt, cvia.Altitude);
    }

    [Fact]
    public void Cvia_AglForm_AddsTheRealElevation()
    {
        double? elevation = NavigationDatabase.Instance.GetAirportElevation("KOAK");
        Assert.NotNull(elevation);

        ClimbViaCommand cvia = Assert.IsType<ClimbViaCommand>(CommandParser.Parse("CVIA KOAK+010").Value);
        Assert.Equal((int)Math.Round(elevation.Value) + 1000, cvia.Altitude);
    }

    [Fact]
    public void Cvia_SignedAltitude_IsRefused() => Assert.False(CommandParser.Parse("CVIA +050").IsSuccess);

    [Theory]
    [InlineData("DVIA +050")]
    [InlineData("DVIA 0")]
    [InlineData("DVIA ZZZZ+010")]
    public void Dvia_NotAnAltitudeButShapedLikeOne_IsRefused(string input)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(input);

        Assert.False(parsed.IsSuccess, $"'{input}' was accepted as {parsed.Value}");
        Assert.Contains("invalid DVIA altitude", parsed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Dvia_LetterToken_IsAStarJoin() =>
        Assert.Equal("ROKKR1", Assert.IsType<JoinStarCommand>(CommandParser.Parse("DVIA ROKKR1").Value).StarId);

    [Fact]
    public void Dvia_ReadsTheSharedAltitude_AndANonAltitudeIsAStar()
    {
        DescendViaCommand dvia = Assert.IsType<DescendViaCommand>(CommandParser.Parse("DVIA 040").Value);
        Assert.Equal(4000, dvia.Altitude);

        JoinStarCommand star = Assert.IsType<JoinStarCommand>(CommandParser.Parse("DVIA HHOOD5").Value);
        Assert.Equal("HHOOD5", star.StarId);
    }

    /// <summary>
    /// CFIX, DCTF /alt and CAPP CFIX write an altitude the parser reads back: three-digit hundreds for a whole hundred, feet at
    /// 1,000 ft and above otherwise (an AGL result such as 1,009), and exact four-digit feet below 1,000 ft (550 as 0550).
    /// </summary>
    [Fact]
    public void CrossingWriters_AglAltitude_RoundTripsInFeet()
    {
        int expected = (int)Math.Round(NavigationDatabase.Instance.GetAirportElevation("KOAK")!.Value) + 1000;
        string feet = expected.ToString(System.Globalization.CultureInfo.InvariantCulture);

        AssertRoundTrips("CFIX SUNOL KOAK+010", $"CFIX SUNOL {feet}");
        AssertRoundTrips("DCTF SUNOL/KOAK+010", $"DCTF SUNOL/{feet}");
        AssertRoundTrips("CAPP DCT SUNOL CFIX KOAK+010 ILS28R", $"CAPP DCT SUNOL CFIX {feet} ILS28R");
    }

    [Theory]
    [InlineData("CFIX SUNOL 1000", "CFIX SUNOL 010")]
    [InlineData("CFIX SUNOL A5000", "CFIX SUNOL A050")]
    [InlineData("DCTF SUNOL/B1000", "DCTF SUNOL/B010")]
    public void CrossingWriters_WholeHundred_IsWrittenInHundreds(string input, string canonical) => AssertRoundTrips(input, canonical);

    [Theory]
    [InlineData(550, "CFIX SUNOL 0550")]
    [InlineData(40, "CFIX SUNOL 0040")]
    [InlineData(500, "CFIX SUNOL 005")]
    public void CrossingWriters_UnderAThousand_RoundTripsExactly(int feet, string expectedCanonical)
    {
        string canonical = CommandDescriber.DescribeCommand(new CrossFixCommand("SUNOL", 37.5, -121.8, feet, CrossFixAltitudeType.At, null));

        Assert.Equal(expectedCanonical, canonical);
        Assert.Equal(feet, Assert.IsType<CrossFixCommand>(CommandParser.Parse(canonical).Value).Altitude);
    }

    /// <summary>An LA with no typed text (built from its altitude) is written in a form LA reads back as those feet.</summary>
    [Theory]
    [InlineData(600, "LA 006")]
    [InlineData(650, "LA 0650")]
    [InlineData(1500, "LA 1500")]
    public void LowApproachWriter_WithoutTypedText_RoundTripsExactly(int feet, string expectedCanonical)
    {
        string canonical = CommandDescriber.DescribeCommand(new LowApproachCommand(null, null, null) { AtOrAboveAltitude = feet });

        Assert.Equal(expectedCanonical, canonical);
        Assert.Equal(feet, Assert.IsType<LowApproachCommand>(CommandParser.Parse(canonical).Value).AtOrAboveAltitude);
    }

    [Theory]
    [InlineData("CTOPP +0050", 50)]
    [InlineData("CTOPP +005", 500)]
    [InlineData("CTOPP +1500", 1500)]
    public void CtoppHoverWriter_RoundTripsAgl(string input, int expectedAglFt)
    {
        ClearedTakeoffPresentCommand first = Assert.IsType<ClearedTakeoffPresentCommand>(CommandParser.Parse(input).Value);
        Assert.Equal(expectedAglFt, Assert.IsType<PresentPositionHoverDeparture>(first.Departure).HoverAltitudeAglFt);

        string canonical = CommandDescriber.DescribeCommand(first);
        ClearedTakeoffPresentCommand second = Assert.IsType<ClearedTakeoffPresentCommand>(CommandParser.Parse(canonical).Value);
        Assert.Equal(expectedAglFt, Assert.IsType<PresentPositionHoverDeparture>(second.Departure).HoverAltitudeAglFt);
    }

    public enum AltitudeWriter
    {
        ClimbMaintain,
        ClimbMaintainAtOrAbove,
        ClimbMaintainAtOrBelow,
        DescendMaintain,
        ForceAltitude,
        ClimbVia,
        DescendVia,
        ClearedForTakeoff,
        ClearedTakeoffPresent,
        ReportReaching,
        ReportLeaving,
        Expedite,
        MakeLeftTraffic,
        GoAround,
        Ptac,
        PtacForced,
        ClearedIntoMilitaryRoute,
        ClearedOutOfMilitaryRoute,
        TrafficAdvisory,
        ClearedIntoMilitaryRouteAtOrBelow,
        EnterRightDownwindFloor,
        ClearedVisualApproachFloor,
    }

    [Theory]
    [InlineData(AltitudeWriter.ClimbMaintain, 500)]
    [InlineData(AltitudeWriter.ClimbMaintain, 550)]
    [InlineData(AltitudeWriter.ClimbMaintain, 1000)]
    [InlineData(AltitudeWriter.ClimbMaintain, 1009)]
    [InlineData(AltitudeWriter.ClimbMaintain, 5000)]
    [InlineData(AltitudeWriter.ClimbMaintain, 17500)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrAbove, 500)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrAbove, 550)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrAbove, 1000)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrAbove, 1009)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrAbove, 5000)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrAbove, 17500)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrBelow, 500)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrBelow, 550)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrBelow, 1000)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrBelow, 1009)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrBelow, 5000)]
    [InlineData(AltitudeWriter.ClimbMaintainAtOrBelow, 17500)]
    [InlineData(AltitudeWriter.DescendMaintain, 500)]
    [InlineData(AltitudeWriter.DescendMaintain, 550)]
    [InlineData(AltitudeWriter.DescendMaintain, 1000)]
    [InlineData(AltitudeWriter.DescendMaintain, 1009)]
    [InlineData(AltitudeWriter.DescendMaintain, 5000)]
    [InlineData(AltitudeWriter.DescendMaintain, 17500)]
    [InlineData(AltitudeWriter.ForceAltitude, 500)]
    [InlineData(AltitudeWriter.ForceAltitude, 550)]
    [InlineData(AltitudeWriter.ForceAltitude, 1000)]
    [InlineData(AltitudeWriter.ForceAltitude, 1009)]
    [InlineData(AltitudeWriter.ForceAltitude, 5000)]
    [InlineData(AltitudeWriter.ForceAltitude, 17500)]
    [InlineData(AltitudeWriter.ClimbVia, 500)]
    [InlineData(AltitudeWriter.ClimbVia, 550)]
    [InlineData(AltitudeWriter.ClimbVia, 1000)]
    [InlineData(AltitudeWriter.ClimbVia, 1009)]
    [InlineData(AltitudeWriter.ClimbVia, 5000)]
    [InlineData(AltitudeWriter.ClimbVia, 17500)]
    [InlineData(AltitudeWriter.DescendVia, 500)]
    [InlineData(AltitudeWriter.DescendVia, 550)]
    [InlineData(AltitudeWriter.DescendVia, 1000)]
    [InlineData(AltitudeWriter.DescendVia, 1009)]
    [InlineData(AltitudeWriter.DescendVia, 5000)]
    [InlineData(AltitudeWriter.DescendVia, 17500)]
    [InlineData(AltitudeWriter.ClearedForTakeoff, 500)]
    [InlineData(AltitudeWriter.ClearedForTakeoff, 550)]
    [InlineData(AltitudeWriter.ClearedForTakeoff, 1000)]
    [InlineData(AltitudeWriter.ClearedForTakeoff, 1009)]
    [InlineData(AltitudeWriter.ClearedForTakeoff, 5000)]
    [InlineData(AltitudeWriter.ClearedForTakeoff, 17500)]
    [InlineData(AltitudeWriter.ClearedTakeoffPresent, 500)]
    [InlineData(AltitudeWriter.ClearedTakeoffPresent, 550)]
    [InlineData(AltitudeWriter.ClearedTakeoffPresent, 1000)]
    [InlineData(AltitudeWriter.ClearedTakeoffPresent, 1009)]
    [InlineData(AltitudeWriter.ClearedTakeoffPresent, 5000)]
    [InlineData(AltitudeWriter.ClearedTakeoffPresent, 17500)]
    [InlineData(AltitudeWriter.ReportReaching, 500)]
    [InlineData(AltitudeWriter.ReportReaching, 550)]
    [InlineData(AltitudeWriter.ReportReaching, 1000)]
    [InlineData(AltitudeWriter.ReportReaching, 1009)]
    [InlineData(AltitudeWriter.ReportReaching, 5000)]
    [InlineData(AltitudeWriter.ReportReaching, 17500)]
    [InlineData(AltitudeWriter.ReportLeaving, 500)]
    [InlineData(AltitudeWriter.ReportLeaving, 550)]
    [InlineData(AltitudeWriter.ReportLeaving, 1000)]
    [InlineData(AltitudeWriter.ReportLeaving, 1009)]
    [InlineData(AltitudeWriter.ReportLeaving, 5000)]
    [InlineData(AltitudeWriter.ReportLeaving, 17500)]
    [InlineData(AltitudeWriter.Expedite, 500)]
    [InlineData(AltitudeWriter.Expedite, 550)]
    [InlineData(AltitudeWriter.Expedite, 1000)]
    [InlineData(AltitudeWriter.Expedite, 1009)]
    [InlineData(AltitudeWriter.Expedite, 5000)]
    [InlineData(AltitudeWriter.Expedite, 17500)]
    [InlineData(AltitudeWriter.MakeLeftTraffic, 500)]
    [InlineData(AltitudeWriter.MakeLeftTraffic, 550)]
    [InlineData(AltitudeWriter.MakeLeftTraffic, 1000)]
    [InlineData(AltitudeWriter.MakeLeftTraffic, 1009)]
    [InlineData(AltitudeWriter.MakeLeftTraffic, 5000)]
    [InlineData(AltitudeWriter.MakeLeftTraffic, 17500)]
    [InlineData(AltitudeWriter.GoAround, 500)]
    [InlineData(AltitudeWriter.GoAround, 550)]
    [InlineData(AltitudeWriter.GoAround, 1000)]
    [InlineData(AltitudeWriter.GoAround, 1009)]
    [InlineData(AltitudeWriter.GoAround, 5000)]
    [InlineData(AltitudeWriter.GoAround, 17500)]
    [InlineData(AltitudeWriter.Ptac, 500)]
    [InlineData(AltitudeWriter.Ptac, 550)]
    [InlineData(AltitudeWriter.Ptac, 1000)]
    [InlineData(AltitudeWriter.Ptac, 1009)]
    [InlineData(AltitudeWriter.Ptac, 5000)]
    [InlineData(AltitudeWriter.Ptac, 17500)]
    [InlineData(AltitudeWriter.PtacForced, 500)]
    [InlineData(AltitudeWriter.PtacForced, 550)]
    [InlineData(AltitudeWriter.PtacForced, 1000)]
    [InlineData(AltitudeWriter.PtacForced, 1009)]
    [InlineData(AltitudeWriter.PtacForced, 5000)]
    [InlineData(AltitudeWriter.PtacForced, 17500)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRoute, 500)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRoute, 550)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRoute, 1000)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRoute, 1009)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRoute, 5000)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRoute, 17500)]
    [InlineData(AltitudeWriter.ClearedOutOfMilitaryRoute, 500)]
    [InlineData(AltitudeWriter.ClearedOutOfMilitaryRoute, 550)]
    [InlineData(AltitudeWriter.ClearedOutOfMilitaryRoute, 1000)]
    [InlineData(AltitudeWriter.ClearedOutOfMilitaryRoute, 1009)]
    [InlineData(AltitudeWriter.ClearedOutOfMilitaryRoute, 5000)]
    [InlineData(AltitudeWriter.ClearedOutOfMilitaryRoute, 17500)]
    [InlineData(AltitudeWriter.TrafficAdvisory, 500)]
    [InlineData(AltitudeWriter.TrafficAdvisory, 550)]
    [InlineData(AltitudeWriter.TrafficAdvisory, 1000)]
    [InlineData(AltitudeWriter.TrafficAdvisory, 1009)]
    [InlineData(AltitudeWriter.TrafficAdvisory, 5000)]
    [InlineData(AltitudeWriter.TrafficAdvisory, 17500)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRouteAtOrBelow, 500)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRouteAtOrBelow, 550)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRouteAtOrBelow, 1000)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRouteAtOrBelow, 1009)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRouteAtOrBelow, 5000)]
    [InlineData(AltitudeWriter.ClearedIntoMilitaryRouteAtOrBelow, 17500)]
    [InlineData(AltitudeWriter.EnterRightDownwindFloor, 550)]
    [InlineData(AltitudeWriter.EnterRightDownwindFloor, 1009)]
    [InlineData(AltitudeWriter.ClearedVisualApproachFloor, 550)]
    [InlineData(AltitudeWriter.ClearedVisualApproachFloor, 1009)]
    public void AltitudeWriters_RoundTripTheWrittenAltitude(AltitudeWriter writer, int feet)
    {
        string canonical = CommandDescriber.DescribeCommand(BuildAltitudeWriterCommand(writer, feet));

        ParsedCommand parsed = Assert.IsType<ParsedCommand>(CommandParser.Parse(canonical).Value, exactMatch: false);
        Assert.Equal(feet, WrittenAltitudeOf(parsed));
    }

    private static ParsedCommand BuildAltitudeWriterCommand(AltitudeWriter writer, int feet) =>
        writer switch
        {
            AltitudeWriter.ClimbMaintain => new ClimbMaintainCommand(feet),
            AltitudeWriter.ClimbMaintainAtOrAbove => new ClimbMaintainCommand(feet, AltitudeAssignmentModifier.AtOrAbove),
            AltitudeWriter.ClimbMaintainAtOrBelow => new ClimbMaintainCommand(feet, AltitudeAssignmentModifier.AtOrBelow),
            AltitudeWriter.DescendMaintain => new DescendMaintainCommand(feet),
            AltitudeWriter.ForceAltitude => new ForceAltitudeCommand(feet),
            AltitudeWriter.ClimbVia => new ClimbViaCommand(feet),
            AltitudeWriter.DescendVia => new DescendViaCommand(feet),
            AltitudeWriter.ClearedForTakeoff => new ClearedForTakeoffCommand(new FlyHeadingDeparture(new MagneticHeading(270), null), feet),
            AltitudeWriter.ClearedTakeoffPresent => new ClearedTakeoffPresentCommand(new FlyHeadingDeparture(new MagneticHeading(270), null), feet),
            AltitudeWriter.ReportReaching => new ReportCommand(ReportTrigger.ReachingAltitude, AltitudeFt: feet),
            AltitudeWriter.ReportLeaving => new ReportCommand(ReportTrigger.LeavingAltitude, AltitudeFt: feet),
            _ => BuildClearanceOrAdvisoryWriterCommand(writer, feet),
        };

    private static ParsedCommand BuildClearanceOrAdvisoryWriterCommand(AltitudeWriter writer, int feet) =>
        writer switch
        {
            AltitudeWriter.Expedite => new ExpediteCommand(feet),
            AltitudeWriter.MakeLeftTraffic => new MakeLeftTrafficCommand(null, feet),
            AltitudeWriter.GoAround => new GoAroundCommand(new MagneticHeading(270), feet, null, RunwayHeading: false),
            AltitudeWriter.Ptac => new PositionTurnAltitudeClearanceCommand(new MagneticHeading(270), null, feet, null, Forced: false),
            AltitudeWriter.PtacForced => new PositionTurnAltitudeClearanceCommand(new MagneticHeading(270), null, feet, null, Forced: true),
            AltitudeWriter.ClearedIntoMilitaryRoute => new ClearedIntoMilitaryRouteCommand("IR149", feet, AtOrBelow: false),
            AltitudeWriter.ClearedOutOfMilitaryRoute => new ClearedOutOfMilitaryRouteCommand("KTCM", null, feet),
            AltitudeWriter.TrafficAdvisory => new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 3, "N", "C172", feet)),
            _ => BuildRouteOrFloorWriterCommand(writer, feet),
        };

    private static ParsedCommand BuildRouteOrFloorWriterCommand(AltitudeWriter writer, int feet) =>
        writer switch
        {
            AltitudeWriter.ClearedIntoMilitaryRouteAtOrBelow => new ClearedIntoMilitaryRouteCommand("IR149", feet, AtOrBelow: true),
            AltitudeWriter.EnterRightDownwindFloor => new EnterRightDownwindCommand("29R", AtOrAboveFt: feet),
            AltitudeWriter.ClearedVisualApproachFloor => new ClearedVisualApproachCommand("29R", null, null, null, Force: false, AtOrAboveFt: feet),
            _ => throw new ArgumentOutOfRangeException(nameof(writer), writer, null),
        };

    private static int? WrittenAltitudeOf(ParsedCommand parsed) =>
        parsed switch
        {
            ClimbMaintainCommand cmd => cmd.Altitude,
            DescendMaintainCommand cmd => cmd.Altitude,
            ForceAltitudeCommand cmd => cmd.Altitude,
            ClimbViaCommand cmd => cmd.Altitude,
            DescendViaCommand cmd => cmd.Altitude,
            _ => WrittenDepartureOrReportAltitude(parsed),
        };

    private static int? WrittenDepartureOrReportAltitude(ParsedCommand parsed) =>
        parsed switch
        {
            ClearedForTakeoffCommand cmd => cmd.AssignedAltitude,
            ClearedTakeoffPresentCommand cmd => cmd.AssignedAltitude,
            ReportCommand cmd => cmd.AltitudeFt,
            _ => WrittenClearanceAltitude(parsed),
        };

    private static int? WrittenClearanceAltitude(ParsedCommand parsed) =>
        parsed switch
        {
            ExpediteCommand cmd => cmd.Altitude,
            MakeLeftTrafficCommand cmd => cmd.Altitude,
            GoAroundCommand cmd => cmd.TargetAltitude,
            PositionTurnAltitudeClearanceCommand cmd => cmd.Altitude,
            _ => WrittenRouteOrAdvisoryAltitude(parsed),
        };

    private static int? WrittenRouteOrAdvisoryAltitude(ParsedCommand parsed) =>
        parsed switch
        {
            ClearedIntoMilitaryRouteCommand cmd => cmd.AltitudeFt,
            ClearedOutOfMilitaryRouteCommand cmd => cmd.AltitudeFt,
            ReportTrafficAdvisoryCommand cmd => cmd.Details.Altitude,
            EnterRightDownwindCommand cmd => (int?)cmd.AtOrAboveFt,
            ClearedVisualApproachCommand cmd => (int?)cmd.AtOrAboveFt,
            _ => throw new InvalidOperationException($"unexpected {parsed}"),
        };

    [Theory]
    [InlineData(500, 1000)]
    [InlineData(17500, 25000)]
    public void RefuelingBlockWriter_RoundTripsTheWrittenBlock(int floor, int ceiling)
    {
        string canonical = CommandDescriber.DescribeCommand(new ClearedToConductRefuelingCommand("AR1", floor, ceiling));

        ClearedToConductRefuelingCommand parsed = Assert.IsType<ClearedToConductRefuelingCommand>(CommandParser.Parse(canonical).Value);
        Assert.Equal(floor, parsed.BlockFloorFt);
        Assert.Equal(ceiling, parsed.BlockCeilingFt);
    }

    [Theory]
    [InlineData("GA 270 030", "GA 270 005", "GA with CM 005: give one altitude, as GA 270 005 or CM 005, GA")]
    [InlineData("GA RH 030", "GA RH 005", "GA with CM 005: give one altitude, as GA RH 005 or CM 005, GA")]
    [InlineData("GA MRT 030", "GA MRT 005", "GA with CM 005: give one altitude, as GA MRT 005 or CM 005, GA")]
    [InlineData("GA", null, "GA with CM 005: give one altitude, as CM 005, GA")]
    public void GoAroundRefusalHint_KeepsTheGoAroundFormWithTheClimbAltitude(string goAroundText, string? expectedHint, string expectedMessage)
    {
        GoAroundCommand goAround = Assert.IsType<GoAroundCommand>(CommandParser.Parse(goAroundText).Value);
        List<ParsedCommand> block = [goAround, new ClimbMaintainCommand(500), new ClimbMaintainCommand(6000)];

        CommandResult? refusal = GoAroundAltitudeFold.FoldBlock(block).Refusal;

        Assert.NotNull(refusal);
        Assert.Equal(expectedMessage, refusal.Message);
        if (expectedHint is not null)
        {
            GoAroundCommand hinted = Assert.IsType<GoAroundCommand>(CommandParser.Parse(expectedHint).Value);
            Assert.Equal(goAround with { TargetAltitude = 500 }, hinted);
        }
    }

    private static void AssertRoundTrips(string input, string expectedCanonical)
    {
        ParsedCommand cmd = Assert.IsType<ParsedCommand>(CommandParser.Parse(input).Value, exactMatch: false);
        string canonical = CommandDescriber.DescribeCommand(cmd);

        Assert.Equal(expectedCanonical, canonical);
        Assert.Equal(canonical, CommandDescriber.DescribeCommand(CommandParser.Parse(canonical).Value!));
    }
}
