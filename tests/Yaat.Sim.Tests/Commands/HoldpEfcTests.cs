using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// The HOLDP expect-further-clearance argument: <c>EFC HHMM</c> (a Zulu time) or <c>EFC +minutes</c> (minutes from the
/// dispatch, converted on the session clock). The pilot reads back "expect further clearance {HHMM}" and never leaves the hold
/// at the EFC on its own (7110.65 4-6-2.b.3 NOTE).
/// </summary>
public class HoldpEfcTests
{
    private const string EfcForms = "EFC must be HHMM (0000-2359) or +minutes (1-99)";

    private static readonly DateTime Issue1500 = new(2026, 3, 1, 15, 0, 0, DateTimeKind.Utc);

    private readonly ITestOutputHelper _output;

    public HoldpEfcTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    // --- Parse ---

    [Theory]
    [InlineData("HOLDP SUNOL 184 R EFC 1530", 1530, null)]
    [InlineData("HOLDP SUNOL 090 1.5M R EFC +15", null, 15)]
    [InlineData("HOLDP SUNOL 090 5 L D EFC 0000", 0, null)]
    [InlineData("HOLDP SUNOL 184 EFC 2359 R", 2359, null)]
    [InlineData("HOLDP SUNOL 184 R EFC +99", null, 99)]
    [InlineData("HOLDP SUNOL 180 1M R T EFC +1", null, 1)]
    [InlineData("HOLDP SUNOL 184 R efc 1530", 1530, null)]
    public void Parse_AcceptsEfc(string text, int? zulu, int? minutes)
    {
        HoldingPatternCommand hold = ParseHold(text);

        Assert.Equal(new HoldEfc(zulu, minutes), hold.Efc);
    }

    [Fact]
    public void Parse_EfcBeforeDirection_KeepsTheThreeTokenForm()
    {
        HoldingPatternCommand hold = ParseHold("HOLDP SUNOL 184 EFC 2359 R");

        Assert.Equal(TurnDirection.Right, hold.Direction);
        Assert.Null(hold.LegLength);
        Assert.Equal(184, hold.InboundCourse);
    }

    [Fact]
    public void Parse_EfcAfterEntry_KeepsLegDirectionAndEntry()
    {
        HoldingPatternCommand hold = ParseHold("HOLDP SUNOL 090 5 L D EFC 0000");

        Assert.Equal(5.0, hold.LegLength);
        Assert.False(hold.IsMinuteBased);
        Assert.Equal(TurnDirection.Left, hold.Direction);
        Assert.Equal(HoldingEntry.Direct, hold.Entry);
    }

    [Theory]
    [InlineData("HOLDP SUNOL 184 R", 184, null, true, TurnDirection.Right, null)]
    [InlineData("HOLDP SUNOL 184 10", 184, 10.0, false, TurnDirection.Right, null)]
    [InlineData("HOLDP SUNOL 090 1.5M R", 90, 1.5, true, TurnDirection.Right, null)]
    [InlineData("HOLDP SUNOL 090 10 L P", 90, 10.0, false, TurnDirection.Left, HoldingEntry.Parallel)]
    [InlineData("HOLDP SUNOL 090 10 15", 90, 10.0, false, TurnDirection.Right, null)]
    [InlineData("HOLDP SUNOL 090 10 R X", 90, 10.0, false, TurnDirection.Right, null)]
    public void Parse_NoEfc_ParsesAsBefore(string text, int course, double? leg, bool isMinuteBased, TurnDirection direction, HoldingEntry? entry)
    {
        (double Lat, double Lon) sunol = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetFixPosition("SUNOL"));
        var expected = new HoldingPatternCommand("SUNOL", sunol.Lat, sunol.Lon, course, leg, isMinuteBased, direction, entry, null);

        Assert.Equal(expected, ParseHold(text));
    }

    [Fact]
    public void HoldEfc_BothOrNeitherValue_Throws()
    {
        Assert.Throws<ArgumentException>(() => new HoldEfc(null, null));
        Assert.Throws<ArgumentException>(() => new HoldEfc(1530, 15));
    }

    [Theory]
    [InlineData("2400")]
    [InlineData("2460")]
    [InlineData("0060")]
    [InlineData("153")]
    [InlineData("15300")]
    [InlineData("+0")]
    [InlineData("+100")]
    [InlineData("+-5")]
    [InlineData("+1.5")]
    public void Parse_InvalidEfcValue_IsRefusedNamingTheValue(string value)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse($"HOLDP SUNOL 184 R EFC {value}");

        Assert.False(parsed.IsSuccess);
        Assert.Contains($"'{value}'", parsed.Reason);
        Assert.Contains(EfcForms, parsed.Reason);
    }

    [Theory]
    [InlineData("HOLDP SUNOL 184 R EFC")]
    [InlineData("HOLDP SUNOL 184 R EFC 1530 EFC 1600")]
    public void Parse_EfcWithoutValueOrTwice_IsRefused(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);

        Assert.False(parsed.IsSuccess);
        Assert.Contains(EfcForms, parsed.Reason);
    }

    [Fact]
    public void Parse_CourseMissingAfterStrippingEfc_IsTheExistingRequiresError()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("HOLDP SUNOL EFC 1530");

        Assert.False(parsed.IsSuccess);
        Assert.Contains("requires", parsed.Reason);
    }

    // --- Dispatch and readback ---

    [Fact]
    public void Dispatch_RelativeEfc_ConvertsOnTheSessionClock()
    {
        (CommandResult result, PilotSpeechText? readback) = Dispatch("HOLDP SUNOL 184 R EFC +15", Issue1500);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Hold north of SUNOL on the 184 inbound course, expect further clearance 1515 (right turns, 1 min leg)", result.Message);
        Assert.NotNull(readback);
        Assert.Contains("expect further clearance 1515", readback.Terminal);
        Assert.Contains("expect further clearance one five one five", readback.Tts);
    }

    [Fact]
    public void Dispatch_RelativeEfc_CrossingMidnight_Wraps()
    {
        (CommandResult result, PilotSpeechText? readback) = Dispatch(
            "HOLDP SUNOL 184 R EFC +15",
            new DateTime(2026, 3, 1, 23, 50, 0, DateTimeKind.Utc)
        );

        Assert.Equal("Hold north of SUNOL on the 184 inbound course, expect further clearance 0005 (right turns, 1 min leg)", result.Message);
        Assert.Contains("expect further clearance 0005", readback?.Terminal);
    }

    [Fact]
    public void Dispatch_ZuluEfc_PassesThrough()
    {
        (CommandResult result, PilotSpeechText? readback) = Dispatch("HOLDP SUNOL 184 R EFC 0930", Issue1500);

        Assert.Equal("Hold north of SUNOL on the 184 inbound course, expect further clearance 0930 (right turns, 1 min leg)", result.Message);
        Assert.Contains("expect further clearance 0930", readback?.Terminal);
    }

    [Fact]
    public void Dispatch_NoEfc_RspIsTheReadback_AndTheHandlerReadbackIsTheClause()
    {
        (CommandResult result, PilotSpeechText? readback) = Dispatch("HOLDP SUNOL 184 1M R", Issue1500);

        Assert.Equal("Hold north of SUNOL on the 184 inbound course, 1 minute leg (right turns)", result.Message);
        Assert.Equal("hold north of SUNOL on the 184 inbound course, 1 minute leg", readback?.Terminal);
        Assert.Equal("hold north of SUNOL on the 184 inbound course, 1 minute leg", result.PilotReadback?.Speech.Terminal);
        Assert.DoesNotContain("expect further clearance", readback?.Terminal ?? "");
    }

    [Fact]
    public void QueuedHold_RelativeEfc_ConvertsAtIssue_NotAtFire()
    {
        SimulationEngine? engine = BuildEngine(Issue1500);
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "EFC01");
        CommandResult issued = engine.SendCommand(ac.Callsign, "AT SUNOL HOLDP SUNOL 184 R EFC +15");
        Assert.True(issued.Success, issued.Message);
        CommandBlock block = Assert.Single(ac.Queue.Blocks, b => (b.ParsedCommands ?? []).OfType<HoldingPatternCommand>().Any());

        for (int i = 0; i < 200; i++)
        {
            engine.TickOneSecond();
        }

        // Fired at SUNOL, about 2 minutes after issue: the EFC is the issue time plus 15 (1515), not the fire time plus 15.
        Assert.True(block.IsApplied);
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        Assert.EndsWith(", expect further clearance 1515 (right turns, 1 min leg)", block.NaturalDescription);
    }

    [Fact]
    public void Hold_DoesNotExitAtTheEfc()
    {
        SimulationEngine? engine = BuildEngine(Issue1500);
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "EFC02");
        CommandResult result = engine.SendCommand(ac.Callsign, "HOLDP SUNOL 184 R EFC +1");
        Assert.True(result.Success, result.Message);

        for (int i = 0; i < 240; i++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
    }

    // --- Canonical and natural text ---

    [Theory]
    [InlineData("HOLDP SUNOL 184 1M R EFC 1530")]
    [InlineData("HOLDP SUNOL 184 R EFC +15")]
    [InlineData("HOLDP SUNOL 090 5 L D EFC 0000")]
    public void Canonical_RoundTripsTheOriginalForm(string text)
    {
        HoldingPatternCommand hold = ParseHold(text);

        string canonical = CommandDescriber.DescribeCommand(hold);

        Assert.Equal(text, canonical);
        Assert.Equal(hold, ParseHold(canonical));
    }

    [Theory]
    [InlineData("HOLDP SUNOL 184 R EFC 1530", "Hold north of SUNOL on the 184 inbound course, expect further clearance 1530 (right turns)")]
    [InlineData("HOLDP SUNOL 184 R EFC +15", "Hold north of SUNOL on the 184 inbound course (right turns, expect further clearance in 15 minutes)")]
    public void Natural_NamesTheEfc(string text, string expected) => Assert.Equal(expected, CommandDescriber.DescribeNatural(ParseHold(text)));

    private static HoldingPatternCommand ParseHold(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return Assert.IsType<HoldingPatternCommand>(parsed.Value);
    }

    private static (CommandResult Result, PilotSpeechText? Readback) Dispatch(string text, DateTime sessionStartUtc)
    {
        var ac = new AircraftState
        {
            Callsign = "EFC00",
            AircraftType = "B738",
            Position = new LatLon(37.8, -121.9),
            TrueHeading = new TrueHeading(180),
            Altitude = 8000,
            IndicatedAirspeed = 210,
            IsOnGround = false,
        };
        ParseResult<CompoundCommand> compound = CommandParser.ParseCompound(text);
        Assert.True(compound.IsSuccess, compound.Reason);
        CommandResult result = CommandDispatcher.DispatchCompound(
            compound.Value!,
            ac,
            TestDispatch.Context(Random.Shared, sessionStartUtc: sessionStartUtc)
        );
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(
            compound.Value!,
            result,
            ac,
            PilotSpeechContext.Canonical,
            ActiveRunways.Empty
        );
        return (result, readback);
    }

    private SimulationEngine? BuildEngine(DateTime sessionStartUtc)
    {
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is not { } layout)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(_output).InitializeSimLog();

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                SessionStartUtc = sessionStartUtc,
            },
        };
        engine.World.GroundLayout = layout;
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        return engine;
    }

    private static AircraftState AddAirborne(SimulationEngine engine, string callsign)
    {
        (double Lat, double Lon) fix = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetFixPosition("SUNOL"));
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(fix.Lat, fix.Lon), new TrueHeading(0), 8),
            TrueHeading = new TrueHeading(180),
            Altitude = 8000,
            IndicatedAirspeed = 210,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "MEM" },
        };
        engine.World.AddAircraft(ac);
        return ac;
    }
}
