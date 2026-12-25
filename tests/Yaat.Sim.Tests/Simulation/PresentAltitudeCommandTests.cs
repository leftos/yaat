using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3483: a bare <c>PA</c> holds the present altitude rounded to 100 ft toward the direction of travel (the rule PTAC
/// PA uses with no altitude assigned: toward the altitude target when it is 50 ft or more away, else by a vertical speed of
/// 100 fpm or more, else the nearest 100 ft), reads back "maintain {altitude}", and is a CM at that altitude: recorded as
/// the assigned altitude, cancelling climb via, descend via, earlier crossings, floors and ceilings and expedite, accepted
/// and refused by the phases as CM is. Unlike PTAC PA it never keeps an earlier assigned altitude. Real KOAK navdata.
/// </summary>
public sealed class PresentAltitudeCommandTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly IDisposable _navScope;

    public PresentAltitudeCommandTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
        _navScope = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
    }

    public void Dispose() => _navScope.Dispose();

    // --- Rounding toward the direction of travel ---

    [Fact]
    public void ClimbingTowardATarget_RoundsUpTowardIt_IgnoringTheAssignedAltitude()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 4530);
        ac.Targets.AssignedAltitude = 6000;
        ac.Targets.TargetAltitude = 6000;

        AssertMaintained(Dispatch(ac, "PA"), ac, 4600);
    }

    [Fact]
    public void DescendingTowardATarget_RoundsDownTowardIt()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 7230);
        ac.Targets.AssignedAltitude = 5000;
        ac.Targets.TargetAltitude = 5000;

        AssertMaintained(Dispatch(ac, "PA"), ac, 7200);
    }

    [Fact]
    public void DescendingTowardATarget_RoundsDownNotToTheNearest()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 7270);
        ac.Targets.AssignedAltitude = 5000;
        ac.Targets.TargetAltitude = 5000;

        AssertMaintained(Dispatch(ac, "PA"), ac, 7200);
    }

    [Fact]
    public void LevelWithin50FtOfTheTarget_RoundsToTheNearest100()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 5040);
        ac.Targets.AssignedAltitude = 5000;
        ac.Targets.TargetAltitude = 5000;

        AssertMaintained(Dispatch(ac, "PA"), ac, 5000);
    }

    [Fact]
    public void NoTarget_ClimbingAt100FpmOrMore_RoundsUp()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 5040);
        ac.Targets.TargetAltitude = null;
        ac.VerticalSpeed = 500;

        AssertMaintained(Dispatch(ac, "PA"), ac, 5100);
    }

    // --- Cancelled clearances ---

    [Fact]
    public void UnderClimbVia_EndsTheClimbVia()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 4530);
        ac.Targets.AssignedAltitude = 3000;
        ac.Procedure.SidViaMode = true;
        ac.Procedure.ClimbViaTargetFt = 7000;
        ac.Targets.TargetAltitude = 7000;

        AssertMaintained(Dispatch(ac, "PA"), ac, 4600);
        Assert.False(ac.Procedure.SidViaMode);
        Assert.Null(ac.Procedure.ClimbViaTargetFt);
    }

    [Fact]
    public void UnderDescendVia_EndsTheDescendVia()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 13437);
        ac.Targets.AssignedAltitude = 24000;
        ac.Procedure.StarViaMode = true;
        ac.Procedure.StarViaFloor = 11000;
        ac.Targets.TargetAltitude = 11000;

        AssertMaintained(Dispatch(ac, "PA"), ac, 13400);
        Assert.False(ac.Procedure.StarViaMode);
        Assert.Null(ac.Procedure.StarViaFloor);
    }

    [Fact]
    public void CrossFixPending_CancelsTheEarlierCrossingAltitude()
    {
        if (DescendViaSupersedesEarlierAltitudeTests.BuildOakesHarness(_output, 16000) is not { } harness)
        {
            _output.WriteLine("KOAK ground layout is unavailable, skipping");
            return;
        }

        AircraftState ac = harness.Aircraft;
        SendOk(harness.Engine, ac, "DM 100");
        string fixName = ac.Targets.NavigationRoute.Select(t => t.Name).Last(name => !name.StartsWith("RW", StringComparison.OrdinalIgnoreCase));
        SendOk(harness.Engine, ac, $"CFIX {fixName} 6000");
        harness.Engine.TickOneSecond();
        Assert.True(ac.Targets.TargetAltitude < ac.Altitude - 50, $"setup: target {ac.Targets.TargetAltitude} not below {ac.Altitude:F0}");
        // Descending toward the crossing: the present altitude rounded down
        int expected = (int)Math.Floor(ac.Altitude / 100.0) * 100;

        CommandResult result = harness.Engine.SendCommand(ac.Callsign, "PA");

        AssertMaintained(result, ac, expected);
        NavigationTarget fix = ac.Targets.NavigationRoute.First(t => t.Name == fixName);
        Assert.True(
            fix.AltitudeRestriction is not { Source: CifpAltitudeRestrictionSource.Atc },
            $"PA left the earlier crossing at {fixName} ({fix.AltitudeRestriction?.Type} {fix.AltitudeRestriction?.Altitude1Ft})"
        );
    }

    [Fact]
    public void Expediting_EndsTheExpedite()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 7230);
        ac.Targets.AssignedAltitude = 5000;
        ac.Targets.TargetAltitude = 5000;
        ac.Procedure.IsExpediting = true;

        AssertMaintained(Dispatch(ac, "PA"), ac, 7200);
        Assert.False(ac.Procedure.IsExpediting);
    }

    [Fact]
    public void FloorAndCeiling_AreCleared()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 7230);
        ac.Targets.AltitudeFloor = 5000;
        ac.Targets.AltitudeCeiling = 9000;
        ac.Targets.TargetAltitude = null;

        AssertMaintained(Dispatch(ac, "PA"), ac, 7200);
        Assert.Null(ac.Targets.AltitudeFloor);
        Assert.Null(ac.Targets.AltitudeCeiling);
    }

    // --- Phases, as CM ---

    [Fact]
    public void OnTheGround_IsRefusedAsClimbMaintainIs()
    {
        AircraftState pa = MakeTaxiingAircraft();
        AircraftState cm = MakeTaxiingAircraft();

        CommandResult paResult = Dispatch(pa, "PA");
        CommandResult cmResult = Dispatch(cm, "CM 050");

        _output.WriteLine($"PA -> {paResult.Message}; CM -> {cmResult.Message}");
        Assert.False(cmResult.Success);
        Assert.False(paResult.Success);
        Assert.Contains("aircraft is taxiing", paResult.Message, StringComparison.Ordinal);
        Assert.Null(paResult.PilotReadback);
        Assert.Null(pa.Targets.AssignedAltitude);
        Assert.IsType<TaxiingPhase>(pa.Phases?.CurrentPhase);
    }

    [Fact]
    public void OnFinal_ClearsThePhaseAsClimbMaintainDoes()
    {
        AircraftState ac = MakeVfrInPattern<FinalApproachPhase>();
        ac.Altitude = 1530;
        ac.VerticalSpeed = 0;
        ac.Targets.TargetAltitude = null;

        AssertMaintained(Dispatch(ac, "PA"), ac, 1500);
        Assert.Null(ac.Phases?.CurrentPhase);
        Assert.Contains(ac.PendingWarnings, w => w.Contains("cancelled", StringComparison.Ordinal));
    }

    [Fact]
    public void InThePattern_SetsThePatternAltitudeAsClimbMaintainDoes()
    {
        AircraftState ac = MakeVfrInPattern<DownwindPhase>();
        ac.Altitude = 1530;
        ac.VerticalSpeed = 0;
        ac.Targets.TargetAltitude = null;

        AssertMaintained(Dispatch(ac, "PA"), ac, 1500);
        Assert.IsType<DownwindPhase>(ac.Phases?.CurrentPhase);
        Assert.Equal(1500, ac.Pattern.AltitudeOverrideFt);
    }

    [Fact]
    public void InAHold_KeepsTheHoldAsClimbMaintainDoes()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 7230);
        LatLon koak = new(37.7213, -122.2208);
        NavigationCommandHandler.InstallHoldingPhase(
            ac,
            new HoldingPatternPhase
            {
                FixName = "KOAK",
                FixLat = koak.Lat,
                FixLon = koak.Lon,
                InboundCourse = 270,
                LegLength = 1.0,
                IsMinuteBased = true,
                Direction = TurnDirection.Right,
            }
        );
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        ac.Targets.TargetAltitude = null;
        ac.VerticalSpeed = -800;

        AssertMaintained(Dispatch(ac, "PA"), ac, 7200);
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
    }

    // --- On the runway and in the takeoff phase: unable, while CM stays accepted ---

    [Fact]
    public void LinedUpAndWaiting_IsRefusedAsUnable()
    {
        var phase = new LinedUpAndWaitingPhase();
        AircraftState ac = MakeOnRunway(phase);

        AssertRunwayRefusal(Dispatch(ac, "PA"), ac, "unable, on the runway");
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain));
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.DescendMaintain));
    }

    [Fact]
    public void LiningUp_IsRefusedAsUnable()
    {
        var phase = new LineUpPhase();
        AircraftState ac = MakeOnRunway(phase);

        AssertRunwayRefusal(Dispatch(ac, "PA"), ac, "unable, on the runway");
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain));
    }

    [Fact]
    public void TakeoffRoll_IsRefusedAsUnable()
    {
        TakeoffPhase phase = TakeoffAt(airborne: false);
        AircraftState ac = MakeOnRunway(phase);
        ac.IndicatedAirspeed = 90;

        AssertRunwayRefusal(Dispatch(ac, "PA"), ac, "unable, on the runway");
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain));
    }

    [Fact]
    public void AirborneInTheTakeoffPhase_IsRefusedAsUnable()
    {
        TakeoffPhase phase = TakeoffAt(airborne: true);
        AircraftState ac = MakeOnRunway(phase);
        ac.IsOnGround = false;
        ac.Altitude = 250;
        ac.IndicatedAirspeed = 160;
        ac.VerticalSpeed = 2000;

        AssertRunwayRefusal(Dispatch(ac, "PA"), ac, "unable, below 400 ft AGL on the initial climb");
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain));
    }

    // --- Readback beside another handler-built readback in the same block ---

    [Fact]
    public void BesideAnotherHandlerReadback_ReadsBackTheAltitude()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 7230);
        ac.Targets.AssignedAltitude = 5000;
        ac.Targets.TargetAltitude = 5000;
        CompoundCommand compound = ParseOk("OC, PA");
        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, Ctx());
        Assert.True(result.Success, result.Message);

        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(compound, result, ac, PilotSpeechContext.Canonical, ActiveRunways.Empty);

        Assert.NotNull(readback);
        _output.WriteLine(readback.Terminal);
        Assert.Contains("maintain 7200", readback.Terminal, StringComparison.Ordinal);
        Assert.Contains("maintain seven thousand two hundred", readback.Tts, StringComparison.Ordinal);
        Assert.Equal(7200, ac.Targets.AssignedAltitude);
    }

    /// <summary>
    /// A PA refused beside a clearance (lined up with an earlier CM 050, then "CTO, PA": the lined-up phase refuses the PA)
    /// refuses the whole transmission: the takeoff clearance does not apply, and no readback states an altitude — the CM's
    /// 5,000 is not what PA assigned.
    /// </summary>
    [Fact]
    public void RefusedBesideAClearance_RefusesTheTransmissionAndReadsBackNoAltitude()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");
        ac.Targets.AssignedAltitude = 5000;
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "pa-beside-cto",
                ScenarioName = "pa-beside-cto",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        engine.World.AddAircraft(ac);

        // The production path: the engine dispatches and queues the pilot's read-back only for a successful dispatch.
        CommandResult result = engine.SendCommand(ac.Callsign, "CTO, PA");

        _output.WriteLine($"CTO, PA: Success={result.Success} Message={result.Message}");
        _output.WriteLine($"pending: [{string.Join(" | ", ac.PendingPilotTransmissions.Select(t => $"{t.Kind}: {t.Text}"))}]");
        Assert.False(result.Success, result.Message);
        Assert.StartsWith("unable", result.Message, StringComparison.Ordinal);
        Assert.False(Assert.IsType<LinedUpAndWaitingPhase>(ac.Phases!.CurrentPhase).HasTakeoffClearance);
        Assert.DoesNotContain(ac.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
        Assert.DoesNotContain(ac.PendingPilotTransmissions, t => t.Text.Contains("maintain 5,000", StringComparison.Ordinal));
    }

    [Fact]
    public void Deferred_ReadsBackMaintainPresentAltitude()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 7230);
        CompoundCommand compound = ParseOk("AT SUNOL PA");

        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(
            compound,
            new CommandResult(true, "queued"),
            ac,
            PilotSpeechContext.Canonical,
            ActiveRunways.Empty
        );

        Assert.NotNull(readback);
        _output.WriteLine(readback.Terminal);
        Assert.Contains("maintain present altitude", readback.Terminal, StringComparison.Ordinal);
        Assert.Contains("maintain present altitude", readback.Tts, StringComparison.Ordinal);
    }

    // --- The altitude a block judges by ---

    /// <summary>
    /// A REPORT REACHING beside a PA is judged against the altitude PA assigns, the present one rounded: descending through
    /// 7,230 toward 5,000, "REPORT REACHING 060, PA" is past the 7,200 PA levels at, so nothing is armed.
    /// </summary>
    [Fact]
    public void ReportReachingBesidePa_IsJudgedAtThePresentAltitude()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 7230);
        ac.Targets.AssignedAltitude = 5000;
        ac.Targets.TargetAltitude = 5000;
        ac.VerticalSpeed = -1500;

        CommandResult result = Dispatch(ac, "REPORT REACHING 060, PA");

        _output.WriteLine(result.Message ?? "");
        Assert.True(result.Success, result.Message);
        Assert.Null(ac.Approach.ReportReachingAltitudeFt);
        Assert.Equal(7200, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void VectoredOffASidWithPa_DrawsNoVectoringWarning()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 5030);
        ac.Procedure.ActiveSidId = "PORTE3";
        ac.Procedure.SidViaMode = true;
        ac.Targets.TargetAltitude = 10000;
        ac.Targets.AssignedAltitude = 10000;
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SIDAA", Position = new LatLon(37.5, -122.5) });
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SIDBB", Position = new LatLon(37.6, -122.6) });

        CommandResult result = Dispatch(ac, "FH 270, PA");

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("vectored off procedure", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(5100, ac.Targets.AssignedAltitude);
    }

    // --- Parsing ---

    [Theory]
    [InlineData("PA")]
    [InlineData("pa")]
    public void Pa_Parses(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.IsType<MaintainPresentAltitudeCommand>(parsed.Value);
        Assert.Equal(CanonicalCommandType.PresentAltitude, CommandDescriber.ToCanonicalType(parsed.Value));
    }

    [Fact]
    public void PaWithAnAltitude_IsRefused()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("PA 050");
        _output.WriteLine($"PA 050 -> {parsed.Reason}");
        Assert.False(parsed.IsSuccess);
        Assert.Contains("expected: PA", parsed.Reason, StringComparison.Ordinal);

        ParseResult<CompoundCommand> compound = CommandParser.ParseCompound("PA 050");
        Assert.False(compound.IsSuccess);
    }

    [Theory]
    [InlineData("CM PA")]
    [InlineData("cm pa")]
    public void ClimbMaintainPa_ParsesAsPresentAltitude(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.IsType<MaintainPresentAltitudeCommand>(parsed.Value);
    }

    [Theory]
    [InlineData("FH PH")]
    [InlineData("fh ph")]
    public void FlyHeadingPh_ParsesAsPresentHeading(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.IsType<FlyPresentHeadingCommand>(parsed.Value);
    }

    [Fact]
    public void MalformedPtacEndingInPa_IsNotSplitIntoPtacAndPa_AndIsRefused()
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("PTAC 280 025 PA");
        if (parsed.IsSuccess)
        {
            Assert.NotNull(parsed.Value);
            ParsedCommand only = Assert.Single(Assert.Single(parsed.Value.Blocks).Commands);
            Assert.IsType<PositionTurnAltitudeClearanceCommand>(only);
        }

        AircraftState ac = MakeIfrJet(altitudeFt: 4000);
        CommandResult result = parsed is { IsSuccess: true, Value: { } compound }
            ? CommandDispatcher.DispatchCompound(compound, ac, Ctx())
            : new CommandResult(false, parsed.Reason);
        _output.WriteLine($"PTAC 280 025 PA -> {result.Message}");
        Assert.False(result.Success);
        Assert.Null(ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void PtacPhPa_StillParsesAsOnePtac()
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("PTAC PH PA");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.NotNull(parsed.Value);
        ParsedCommand only = Assert.Single(Assert.Single(parsed.Value.Blocks).Commands);
        PositionTurnAltitudeClearanceCommand ptac = Assert.IsType<PositionTurnAltitudeClearanceCommand>(only);
        Assert.Null(ptac.MagneticHeading);
        Assert.Null(ptac.Altitude);
    }

    [Fact]
    public void ClimbMaintainThenPa_InOneBlock_RunInOrder()
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("CM 050, PA");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.NotNull(parsed.Value);
        List<ParsedCommand> commands = Assert.Single(parsed.Value.Blocks).Commands;
        Assert.Collection(commands, c => Assert.IsType<ClimbMaintainCommand>(c), c => Assert.IsType<MaintainPresentAltitudeCommand>(c));

        // CM 050 sets the target above, so PA rounds up toward it
        AircraftState ac = MakeIfrJet(altitudeFt: 3430);
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value, ac, Ctx());
        Assert.True(result.Success, result.Message);
        Assert.Equal(3500, ac.Targets.AssignedAltitude);
        Assert.Equal(3500, ac.Targets.TargetAltitude);
    }

    // --- Helpers ---

    private static void AssertMaintained(CommandResult result, AircraftState ac, int expectedFt)
    {
        Assert.True(result.Success, result.Message);
        Assert.StartsWith($"Maintain {expectedFt}", result.Message, StringComparison.Ordinal);
        Assert.NotNull(result.PilotReadback);
        Assert.Equal(CanonicalCommandType.PresentAltitude, result.PilotReadback.Command);
        Assert.Equal($"maintain {PhraseologyVerbalizer.CompactAltitude(expectedFt)}", result.PilotReadback.Speech.Terminal);
        Assert.Equal($"maintain {PhraseologyVerbalizer.AltitudeWords(expectedFt)}", result.PilotReadback.Speech.Tts);
        Assert.Equal(expectedFt, ac.Targets.AssignedAltitude);
        Assert.Equal(expectedFt, ac.Targets.TargetAltitude);
    }

    private static void AssertRunwayRefusal(CommandResult result, AircraftState ac, string reason)
    {
        Assert.False(result.Success, result.Message);
        Assert.Contains(reason, result.Message, StringComparison.Ordinal);
        Assert.Null(result.PilotReadback);
        Assert.Null(ac.Targets.AssignedAltitude);
    }

    private static CompoundCommand ParseOk(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.NotNull(parsed.Value);
        return parsed.Value;
    }

    private static TakeoffPhase TakeoffAt(bool airborne) =>
        TakeoffPhase.FromSnapshot(
            new TakeoffPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = airborne ? 30 : 5,
                Airborne = airborne,
                FieldElevation = 9,
                RunwayHeadingDeg = 280,
                ThresholdLat = 37.7213,
                ThresholdLon = -122.2208,
            }
        );

    /// <summary>A B738 on a KOAK runway, its current phase <paramref name="phase"/>, nothing assigned.</summary>
    private static AircraftState MakeOnRunway(Phase phase)
    {
        AircraftState ac = MakeTaxiingAircraft();
        ac.IndicatedAirspeed = 0;
        ac.Phases = new PhaseList();
        ac.Phases.Add(phase);
        return ac;
    }

    private static DispatchContext Ctx() => TestDispatch.Context(new Random(1), validateDctFixes: false);

    private static CommandResult Dispatch(AircraftState ac, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.NotNull(parsed.Value);
        return CommandDispatcher.DispatchCompound(parsed.Value, ac, Ctx());
    }

    private void SendOk(SimulationEngine engine, AircraftState ac, string command)
    {
        CommandResult result = engine.SendCommand(ac.Callsign, command);
        _output.WriteLine($"{command} -> {result.Message}");
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    /// <summary>A B738 southwest of KOAK, heading 280, IFR.</summary>
    private static AircraftState MakeIfrJet(double altitudeFt) =>
        new()
        {
            Callsign = "N917YA",
            AircraftType = "B738",
            Position = new LatLon(37.68, -122.42),
            TrueHeading = new TrueHeading(295),
            TrueTrack = new TrueHeading(295),
            Altitude = altitudeFt,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "OAK",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(24000),
            },
            Phases = new PhaseList(),
        };

    /// <summary>A B738 on the ground at KOAK, taxiing.</summary>
    private static AircraftState MakeTaxiingAircraft()
    {
        AircraftState ac = MakeIfrJet(altitudeFt: 9);
        ac.Position = new LatLon(37.7213, -122.2208);
        ac.IndicatedAirspeed = 10;
        ac.IsOnGround = true;
        ac.Phases = new PhaseList();
        ac.Phases.Add(new TaxiingPhase());
        return ac;
    }

    /// <summary>An M20P north of KOAK entering a right downwind for 28R, its phase list advanced to <typeparamref name="TPhase"/>.</summary>
    private static AircraftState MakeVfrInPattern<TPhase>()
        where TPhase : Phase
    {
        var ac = new AircraftState
        {
            Callsign = "N435C",
            AircraftType = "M20P",
            Position = new LatLon(37.87, -122.22),
            TrueHeading = new TrueHeading(180),
            Altitude = 3500,
            IndicatedAirspeed = 110,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "VFR",
                Destination = "KOAK",
            },
        };
        CommandResult entry = Dispatch(ac, "ERD 28R");
        Assert.True(entry.Success, entry.Message);
        while ((ac.Phases?.CurrentPhase is not TPhase) && (ac.Phases?.CurrentPhase is not null))
        {
            ac.Phases.AdvanceToNext(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        }

        Assert.IsType<TPhase>(ac.Phases?.CurrentPhase);
        ac.PendingWarnings.Clear();
        return ac;
    }
}
