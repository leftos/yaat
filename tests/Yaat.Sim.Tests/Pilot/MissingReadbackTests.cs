using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The spoken readbacks of the commands that had none (YAAT-3530): descend via names the active STAR, the radial and airway
/// joins fly present heading, a final approach course join names the localizer or the final approach course and its runway,
/// and a runway assignment echoes the runway. Each row is a <see cref="ReadbackAgreementTests"/> row, dispatched on its own
/// fixture; the Terminal and the spoken text are exact, the spoken text up to the callsign.
/// </summary>
public class MissingReadbackTests
{
    private static readonly DateTime Issue1500 = new(2026, 3, 1, 15, 0, 0, DateTimeKind.Utc);

    private readonly ITestOutputHelper _output;

    public MissingReadbackTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(
        "DVIA 11000",
        "descend via the SERFR4 arrival, except maintain 11000",
        "descend via the surfer four arrival, except maintain one one thousand"
    )]
    [InlineData(
        "DVXM 280 EPICK",
        "descend via the SERFR4 arrival, except maintain 280 knots until EPICK",
        "descend via the surfer four arrival, except maintain two eight zero knots until epic"
    )]
    [InlineData(
        "JRADO SJC 270",
        "fly present heading, intercept the SJC 270 radial outbound",
        "fly present heading, intercept the San Jose VOR two seven zero radial outbound"
    )]
    [InlineData(
        "JRADI SJC 090",
        "fly present heading, intercept the SJC 090 radial inbound",
        "fly present heading, intercept the San Jose VOR zero nine zero radial inbound"
    )]
    [InlineData(
        "DVXM M.78",
        "descend via the SERFR4 arrival, except maintain Mach 0.78",
        "descend via the surfer four arrival, except maintain mach point seven eight"
    )]
    [InlineData(
        "DVIA FL190",
        "descend via the SERFR4 arrival, except maintain FL190",
        "descend via the surfer four arrival, except maintain flight level one nine zero"
    )]
    [InlineData(
        "DVIA SPD 250 EPICK",
        "descend via the SERFR4 arrival, except cross EPICK at 250 knots",
        "descend via the surfer four arrival, except cross epic at two five zero knots"
    )]
    [InlineData("JAWY V334", "fly present heading, join V334", "fly present heading, join victor three thirty four")]
    [InlineData("JFAC RNAV28RZ", "join the final approach course runway 28R", "join the final approach course runway two eight right")]
    [InlineData("RWY 28R ground", "runway 28R", "runway two eight right")]
    [InlineData("JFAC ILS28R", "join the localizer runway 28R", "join the localizer runway two eight right")]
    [InlineData("RWY 28R airborne", "runway 28R", "runway two eight right")]
    [InlineData(
        "HOLDP SUNOL 270 L",
        "hold east of SUNOL on the 270 inbound course, left turns",
        "hold east of sunol on the two seven zero inbound course, left turns"
    )]
    [InlineData("HOLDP SUNOL 270 R", "hold east of SUNOL on the 270 inbound course", "hold east of sunol on the two seven zero inbound course")]
    [InlineData(
        "HOLDP SUNOL 270 10",
        "hold east of SUNOL on the 270 inbound course, 10 mile leg",
        "hold east of sunol on the two seven zero inbound course, ten mile leg"
    )]
    [InlineData(
        "HOLDP SUNOL 270 1M R",
        "hold east of SUNOL on the 270 inbound course, 1 minute leg",
        "hold east of sunol on the two seven zero inbound course, one minute leg"
    )]
    [InlineData(
        "HOLDP SUNOL 270 1.5M L",
        "hold east of SUNOL on the 270 inbound course, 1.5 minute leg, left turns",
        "hold east of sunol on the two seven zero inbound course, one and one half minute leg, left turns"
    )]
    [InlineData(
        "HOLDP SJC 090 10 L",
        "hold west of SJC on the 270 radial, 10 mile leg, left turns",
        "hold west of San Jose VOR on the two seven zero radial, ten mile leg, left turns"
    )]
    [InlineData(
        "HOLDP SJC 090 10 L T EFC 1530",
        "hold west of SJC on the 270 radial, 10 mile leg, left turns, expect further clearance 1530",
        "hold west of San Jose VOR on the two seven zero radial, ten mile leg, left turns, expect further clearance one five three zero"
    )]
    public void Readback_SaysTheInstruction(string row, string terminal, string tts)
    {
        ReadbackAgreementTests.AgreementRow agreementRow = ReadbackAgreementTests.Rows.Single(r => r.Name == row);
        ReadbackAgreementTests.AgreementFixture fixture = agreementRow.Setup!();
        CompoundCommand compound = agreementRow.Command!();

        CommandResult result = CommandDispatcher.DispatchCompound(compound, fixture.Aircraft, fixture.Context);
        Assert.True(result.Success, result.Message);
        PilotSpeechText? readback = PilotResponder.BuildReadback(compound, fixture.Aircraft, fixture.ActiveRunways);

        Assert.NotNull(readback);
        Assert.Equal(terminal, readback.Terminal);
        Assert.StartsWith($"{tts}, ", readback.Tts, StringComparison.Ordinal);
    }

    /// <summary>
    /// A JFAC with no approach installed by its dispatch (not dispatched, as a queued one is at issue) has no localizer or
    /// final approach course to name, so it reads back as the verbalizer says the command.
    /// </summary>
    [Fact]
    public void Jfac_WithNoInstalledApproach_ReadsBackTheVerbalizedCommand()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N98W",
            AircraftType = "B738",
            Position = new LatLon(37.72, -122.22),
            TrueHeading = new TrueHeading(280),
            Altitude = 3000,
            IndicatedAirspeed = 180,
        };
        var compound = new CompoundCommand([new ParsedBlock(null, [new JoinFinalApproachCourseCommand("ILS28R")])]);

        PilotSpeechText? readback = PilotResponder.BuildReadback(compound, aircraft, ActiveRunways.Empty);

        Assert.Null(readback);
    }

    /// <summary>
    /// A dispatched bare JFAC (no approach id, no expected approach) on a destination runway with more than one approach reads
    /// back exactly the procedure its dispatch installed: the dispatch attaches the readback it built from that procedure.
    /// </summary>
    [Fact]
    public void DispatchedBareJfac_ReadsBackTheInstalledProcedure()
    {
        ReadbackAgreementTests.AgreementFixture fixture = ReadbackAgreementTests.Rows.Single(r => r.Name == "JFAC ILS28R").Setup!();
        AircraftState aircraft = fixture.Aircraft;
        aircraft.Approach.Expected = null;
        aircraft.Procedure.SetDestinationRunway("28R", fromStar: false);
        var compound = new CompoundCommand([new ParsedBlock(null, [new JoinFinalApproachCourseCommand(null)])]);

        CommandResult result = CommandDispatcher.DispatchCompound(compound, aircraft, fixture.Context);
        Assert.True(result.Success, result.Message);
        CifpApproachProcedure installed = Assert.IsType<CifpApproachProcedure>(aircraft.Phases?.ActiveApproach?.Procedure);
        string expected = $"join the {PilotResponder.FinalCourseWords(installed)} runway {RunwayIdentifier.ToDisplayDesignator(installed.Runway!)}";
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(
            compound,
            result,
            aircraft,
            PilotSpeechContext.Canonical,
            fixture.ActiveRunways
        );

        Assert.Equal(expected, result.PilotReadback?.Speech.Terminal);
        Assert.Equal(expected, readback?.Terminal);
    }

    /// <summary>
    /// A JFAC queued behind a condition while an earlier approach is installed reads back the approach the JFAC itself names,
    /// never the installed one: the RNAV's final approach course, not the ILS's localizer.
    /// </summary>
    [Fact]
    public void QueuedJfac_WithAnotherApproachInstalled_ReadsBackItsOwnApproach()
    {
        ReadbackAgreementTests.AgreementRow ils = ReadbackAgreementTests.Rows.Single(r => r.Name == "JFAC ILS28R");
        ReadbackAgreementTests.AgreementFixture fixture = ils.Setup!();
        CommandResult joined = CommandDispatcher.DispatchCompound(ils.Command!(), fixture.Aircraft, fixture.Context);
        Assert.True(joined.Success, joined.Message);
        Assert.Equal("I28R", fixture.Aircraft.Phases?.ActiveApproach?.ApproachId);
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("AT SUNOL JFAC RNAV28RZ");
        Assert.True(parsed.IsSuccess, parsed.Reason);

        CommandResult queued = CommandDispatcher.DispatchCompound(parsed.Value!, fixture.Aircraft, fixture.Context);
        Assert.True(queued.Success, queued.Message);
        string? terminal = PilotResponder.BuildReadback(parsed.Value!, fixture.Aircraft, fixture.ActiveRunways)?.Terminal;

        Assert.NotNull(terminal);
        Assert.EndsWith("join the final approach course runway 28R", terminal, StringComparison.Ordinal);
    }

    /// <summary>
    /// A DVIA queued behind another block reads back before it activates the STAR: with no active STAR it names the STAR the
    /// flight plan files (the one the descend via activates when it applies).
    /// </summary>
    [Fact]
    public void LaterBlockDvia_WithOnlyAFiledStar_NamesTheFiledStar()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N98W",
            AircraftType = "B738",
            Position = new LatLon(37.72, -122.22),
            TrueHeading = new TrueHeading(180),
            Altitude = 30000,
            IndicatedAirspeed = 280,
            FlightPlan = new AircraftFlightPlan
            {
                Destination = "KSFO",
                Route = "SERFR SERFR4",
                FlightRules = "IFR",
            },
        };
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("DM 240; DVIA");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.Null(aircraft.Procedure.ActiveStarId);

        PilotSpeechText? readback = PilotResponder.BuildReadback(parsed.Value!, aircraft, ActiveRunways.Empty);

        Assert.Equal("descend and maintain FL240, then descend via the SERFR4 arrival", readback?.Terminal);
    }

    /// <summary>
    /// The direction of holding from the fix: the eight-point compass direction of the reciprocal of the inbound course, in
    /// 45-degree buckets centred on each point; a reciprocal exactly on a 22.5-degree boundary goes clockwise.
    /// </summary>
    [Theory]
    [InlineData(0.0, "south")]
    [InlineData(22.5, "southwest")]
    [InlineData(45.0, "southwest")]
    [InlineData(90.0, "west")]
    [InlineData(180.0, "north")]
    [InlineData(202.5, "northeast")]
    [InlineData(270.0, "east")]
    [InlineData(337.5, "south")]
    [InlineData(359.0, "south")]
    public void HoldingDirection_IsTheCompassPointOfTheReciprocal(double inbound, string expected) =>
        Assert.Equal(expected, PilotResponder.HoldingDirection(inbound));

    /// <summary>
    /// A HOLDP with a relative EFC reads back the Zulu time the dispatch converted on the session clock, and the RSP states it;
    /// built with no session clock (the canonical context) the relative EFC is left out of the readback.
    /// </summary>
    [Fact]
    public void Holdp_RelativeEfc_ReadsBackTheConvertedZuluTime()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N98W",
            AircraftType = "B738",
            Position = new LatLon(37.72, -122.22),
            TrueHeading = new TrueHeading(180),
            Altitude = 5000,
            IndicatedAirspeed = 250,
        };
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("HOLDP SUNOL 270 L EFC +15");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CompoundCommand compound = parsed.Value!;

        CommandResult result = CommandDispatcher.DispatchCompound(
            compound,
            aircraft,
            TestDispatch.Context(Random.Shared, sessionStartUtc: Issue1500)
        );
        Assert.True(result.Success, result.Message);
        PilotSpeechText? applied = PilotResponder.BuildReadbackAsApplied(
            compound,
            result,
            aircraft,
            PilotSpeechContext.Canonical,
            ActiveRunways.Empty
        );
        PilotSpeechText? unclocked = PilotResponder.BuildReadback(compound, aircraft, ActiveRunways.Empty);

        Assert.Equal("Hold east of SUNOL on the 270 inbound course, left turns, expect further clearance 1515 (1 min leg)", result.Message);
        Assert.Equal("hold east of SUNOL on the 270 inbound course, left turns, expect further clearance 1515", applied?.Terminal);
        Assert.StartsWith(
            "hold east of sunol on the two seven zero inbound course, left turns, expect further clearance one five one five, ",
            applied?.Tts,
            StringComparison.Ordinal
        );
        Assert.Equal("hold east of SUNOL on the 270 inbound course, left turns", unclocked?.Terminal);
    }

    /// <summary>
    /// A HOLDP queued behind a condition reads back at issue with its relative EFC converted on the issue-time session clock
    /// (YAAT-193), through the engine's readback path.
    /// </summary>
    [Fact]
    public void QueuedHoldp_RelativeEfc_ReadsBackTheIssueTimeZulu()
    {
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is not { } layout)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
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
                SessionStartUtc = Issue1500,
                SoloTrainingMode = true,
                StudentPositionType = "APP",
            },
        };
        engine.World.GroundLayout = layout;
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        Assert.True(engine.Scenario.PilotContacts.AnyAnswering, "Precondition: nobody answers pilots, so no readback is queued");
        (double Lat, double Lon) sunol = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetFixPosition("SUNOL"));
        var aircraft = new AircraftState
        {
            Callsign = "EFC03",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(sunol.Lat, sunol.Lon), new TrueHeading(0), 8),
            TrueHeading = new TrueHeading(180),
            Altitude = 8000,
            IndicatedAirspeed = 210,
            IsOnGround = false,
            HasMadeInitialContact = true,
            HasControllerAcknowledgedInitialContact = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "MEM" },
        };
        engine.World.AddAircraft(aircraft);

        CommandResult issued = engine.SendCommand(aircraft.Callsign, "AT SUNOL HOLDP SUNOL 184 R EFC +15");

        Assert.True(issued.Success, issued.Message);
        string readbacks = string.Join(" | ", aircraft.PendingPilotTransmissions.Select(t => t.Text));
        _output.WriteLine(readbacks);
        Assert.Contains("hold north of SUNOL on the 184 inbound course, expect further clearance 1515", readbacks, StringComparison.Ordinal);

        // The canonical copy the frequency meter times is built on the same session clock, so it reads the EFC too.
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("AT SUNOL HOLDP SUNOL 184 R EFC +15");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        PilotSpeechContext clocked = PilotSpeechContext.Canonical with { SessionNowUtc = Issue1500 };
        string canonicalTts = PilotResponder.BuildReadback(parsed.Value!, aircraft, clocked, ActiveRunways.Empty)?.Tts ?? "";
        string unclockedTts = PilotResponder.BuildReadback(parsed.Value!, aircraft, ActiveRunways.Empty)?.Tts ?? "";
        Assert.Contains("expect further clearance one five one five", canonicalTts, StringComparison.Ordinal);
        Assert.NotEqual(FrequencyState.EstimateAirtimeSeconds(unclockedTts), FrequencyState.EstimateAirtimeSeconds(canonicalTts));
        PilotTransmission hold = Assert.Single(aircraft.PendingPilotTransmissions, t => t.Text.Contains("hold north", StringComparison.Ordinal));
        Assert.Equal(FrequencyState.EstimateAirtimeSeconds(canonicalTts), hold.CanonicalAirtimeSeconds);
    }
}
