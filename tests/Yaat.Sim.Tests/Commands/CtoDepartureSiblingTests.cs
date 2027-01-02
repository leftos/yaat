using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-93: a heading, altitude or direct given beside a takeoff clearance ("CTO, FH 270", "CTO, CM 050", "CTO, DCT SUNOL",
/// "CTO, DCTF SUNOL") is an after-departure instruction: the clearance stands and the aircraft flies it after liftoff, from a
/// hold short of the runway and from lined up alike. A sibling whose slot the clearance already fills refuses the whole
/// transmission.
/// </summary>
public class CtoDepartureSiblingTests
{
    private readonly ITestOutputHelper _output;

    public CtoDepartureSiblingTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>An IFR departure (a B738 unless named) holding short of OAK 28R, nothing filed beyond its destination.</summary>
    private static AircraftState HoldingShortOak28R(string callsign, string aircraftType = "B738")
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            Position = new LatLon(37.728, -122.218),
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KOAK",
                Destination = "KLAX",
                Route = "",
                Altitude = PlannedAltitude.Ifr(35000),
                FlightRules = "IFR",
            },
            Phases = new PhaseList { AssignedRunway = NavigationDatabase.Instance.GetRunway("OAK", "28R") },
        };
        ac.Phases.Add(
            new HoldingShortPhase(
                new HoldShortPoint
                {
                    NodeId = 10,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "28R",
                },
                HoldShortArrival.HeldShort
            )
        );
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private static AircraftState Fixture(string state) => state == "LinedUp" ? LinedUpAircraft.AtOak28R("CTOS1") : HoldingShortOak28R("CTOS1");

    private static SimulationEngine Engine(AircraftState ac)
    {
        var groundData = new TestAirportGroundData();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "cto-departure-siblings",
                ScenarioName = "cto-departure-siblings",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        engine.World.GroundLayout = groundData.GetLayout("OAK");
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        engine.World.AddAircraft(ac);
        return engine;
    }

    /// <summary>Ticks until the departure's initial climb has ended (its departure turn applied), at most five minutes.</summary>
    private static void TickToClimbOut(SimulationEngine engine, AircraftState ac)
    {
        for (int t = 0; (t < 300) && (ac.IsOnGround || (ac.Phases?.CurrentPhase is not null)); t++)
        {
            engine.TickOneSecond();
        }

        Assert.False(ac.IsOnGround, "the departure never got airborne");
    }

    private CommandResult Send(SimulationEngine engine, AircraftState ac, string text)
    {
        CommandResult result = engine.SendCommand(ac.Callsign, text);
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    [Theory]
    [InlineData("HoldingShort")]
    [InlineData("LinedUp")]
    public void CtoCommaHeading_ClearsAndFliesTheHeadingAfterDeparture(string state)
    {
        AircraftState ac = Fixture(state);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO, FH 270");

        Assert.True(result.Success, result.Message);
        TickToClimbOut(engine, ac);
        TrueHeading target = Assert.IsType<TrueHeading>(ac.Targets.TargetTrueHeading);
        _output.WriteLine($"target {target.Degrees:F1} true, {target.ToMagnetic(ac.Declination).Degrees:F1} magnetic at {ac.Altitude:F0} ft");
        Assert.InRange(target.ToMagnetic(ac.Declination).Degrees, 269.5, 270.5);
    }

    [Theory]
    [InlineData("HoldingShort")]
    [InlineData("LinedUp")]
    public void CtoCommaClimb_ClearsWithTheAssignedAltitude(string state)
    {
        AircraftState ac = Fixture(state);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO, CM 050");

        Assert.True(result.Success, result.Message);
        // The climb is the clearance's own: the departure's initial climb carries it, as "CTO 050" builds it.
        Assert.Equal(5000, Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>()).AssignedAltitude);
        TickToClimbOut(engine, ac);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    /// <summary>"CTO, DCT SUNOL" clears with the direct as the clearance's own departure, exactly as "CTO DCT SUNOL" does.</summary>
    [Theory]
    [InlineData("HoldingShort")]
    [InlineData("LinedUp")]
    public void CtoCommaDirect_ClearsWithTheDirectAsTheDeparture(string state)
    {
        AircraftState ac = Fixture(state);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO, DCT SUNOL");

        Assert.True(result.Success, result.Message);
        TakeoffPhase takeoff = Assert.Single(ac.Phases!.Phases.OfType<TakeoffPhase>());
        DirectFixDeparture direct = Assert.IsType<DirectFixDeparture>(takeoff.Departure);
        Assert.Equal("SUNOL", direct.FixName);
    }

    /// <summary>From the hold short, the IFR departure flies the folded direct once its initial climb applies the departure.</summary>
    [Fact]
    public void CtoCommaDirect_FromTheHoldShort_FliesTheDirectAfterDeparture()
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO, DCT SUNOL");

        Assert.True(result.Success, result.Message);
        TickToClimbOut(engine, ac);
        _output.WriteLine($"route [{string.Join(" ", ac.Targets.NavigationRoute.Select(n => n.Name))}]");
        Assert.Equal("SUNOL", Assert.Single(ac.Targets.NavigationRoute).Name);
    }

    [Theory]
    [InlineData("HoldingShort")]
    [InlineData("LinedUp")]
    public void CtoCommaForcedDirect_ClearsAndQueuesTheDirectBehindTheTakeoff(string state)
    {
        AircraftState ac = Fixture(state);
        // The lined-up fixture files VFR: file both IFR, so both fly the IFR gate.
        ac.FlightPlan.FlightRules = "IFR";
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(35000);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO, DCTF SUNOL");

        Assert.True(result.Success, result.Message);
        CommandBlock queued = Assert.Single(ac.Queue.Blocks);
        Assert.Contains(queued.ParsedCommands ?? [], cmd => cmd is ForceDirectToCommand);
        Assert.False(queued.IsApplied);
        // Owner ruling: the direct beside the CTO fires at the departure turn gate, the height "CTO, DCT SUNOL" turns at.
        Assert.Equal(BlockTriggerType.AfterDepartureTurnGate, queued.Trigger?.Type);

        Fire fire = TickUntilFired(engine, ac, queued);

        // The field is the runway the fixture stands on: 6 ft at the hold short, the runway's 9 ft lined up.
        AssertFiredAtTheIfrGate(fire, state == "LinedUp" ? OakFieldFt + 3 : OakFieldFt);
        Assert.False(ac.IsOnGround);
        Assert.Equal("SUNOL", Assert.Single(ac.Targets.NavigationRoute).Name);
    }

    [Theory]
    [InlineData("HoldingShort")]
    [InlineData("LinedUp")]
    public void CtoWithHeadingCommaHeading_RefusesTheTransmission(string state)
    {
        AircraftState ac = Fixture(state);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO H250, FH 270");

        Assert.False(result.Success, result.Message);
        Assert.Equal("unable fly heading 270: the takeoff clearance already assigns fly heading 250", result.Message);
        Assert.DoesNotContain(ac.Phases!.Phases.OfType<LinedUpAndWaitingPhase>(), p => p.HasTakeoffClearance);
        Assert.Equal(state == "LinedUp" ? typeof(LinedUpAndWaitingPhase) : typeof(HoldingShortPhase), ac.Phases.CurrentPhase?.GetType());
        Assert.DoesNotContain(ac.Phases.Phases, p => p is LineUpPhase);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>"CTO, TR 090" / "CTO, TL 090": the turn folds into the clearance as a heading departure with its turn direction.</summary>
    [Theory]
    [InlineData("HoldingShort", "CTO, TR 090", TurnDirection.Right)]
    [InlineData("HoldingShort", "CTO, TL 090", TurnDirection.Left)]
    [InlineData("LinedUp", "CTO, TR 090", TurnDirection.Right)]
    [InlineData("LinedUp", "CTO, TL 090", TurnDirection.Left)]
    public void CtoCommaTurnHeading_ClearsWithTheTurnAsTheDeparture(string state, string text, TurnDirection direction)
    {
        AircraftState ac = Fixture(state);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.True(result.Success, result.Message);
        TakeoffPhase takeoff = Assert.Single(ac.Phases!.Phases.OfType<TakeoffPhase>());
        FlyHeadingDeparture heading = Assert.IsType<FlyHeadingDeparture>(takeoff.Departure);
        Assert.Equal(90, heading.MagneticHeading.Degrees, 3);
        Assert.Equal(direction, heading.Direction);
    }

    /// <summary>
    /// A sibling whose slot the clearance already fills refuses the whole transmission, and the refusal names what the
    /// clearance carries.
    /// </summary>
    [Theory]
    [InlineData("CTO MRH, TR 090", "unable turn right heading 090: the takeoff clearance already assigns runway heading")]
    [InlineData("CTO OC, DCT SUNOL", "unable proceed direct to SUNOL: the takeoff clearance already assigns on course")]
    [InlineData("CTO DCT SUNOL, TL 090", "unable turn left heading 090: the takeoff clearance already assigns direct SUNOL")]
    [InlineData("CTO MRT, FH 270", "unable fly heading 270: the takeoff clearance already assigns right closed traffic")]
    [InlineData("CTO MLT, DCT SUNOL", "unable proceed direct to SUNOL: the takeoff clearance already assigns left closed traffic")]
    [InlineData("CTO 250 050, CM 070", "unable climb and maintain 7,000: the takeoff clearance already assigns climb and maintain 5,000")]
    [InlineData("CTO RH090, FH 270", "unable fly heading 270: the takeoff clearance already assigns turn right heading 090")]
    [InlineData("CTO MR30, FH 270", "unable fly heading 270: the takeoff clearance already assigns turn 30 degrees right")]
    [InlineData("CTO H270, DCTF SUNOL", "unable force direct SUNOL: the takeoff clearance already assigns fly heading 270")]
    [InlineData("CTO, FH 270, DCTF SUNOL", "unable force direct SUNOL: the takeoff clearance already assigns fly heading 270")]
    [InlineData("CTO DCT SUNOL, DCTF ALTAM", "unable force direct ALTAM: the takeoff clearance already assigns direct SUNOL")]
    [InlineData("CTO MR30, DCT SUNOL ALTAM", "unable proceed direct to SUNOL ALTAM: the takeoff clearance already assigns turn 30 degrees right")]
    [InlineData("CTO MRH, DCTF SUNOL", "unable force direct SUNOL: the takeoff clearance already assigns runway heading")]
    [InlineData("DCTF SUNOL, CTO MRH", "unable force direct SUNOL: the takeoff clearance already assigns runway heading")]
    [InlineData("CTO MR30, DCTF SUNOL", "unable force direct SUNOL: the takeoff clearance already assigns turn 30 degrees right")]
    [InlineData("CTO, DCTF SUNOL, FH 270", "unable force direct SUNOL: the takeoff clearance already assigns fly heading 270")]
    [InlineData("CTO OC, DCTF SUNOL", "unable force direct SUNOL: the takeoff clearance already assigns on course")]
    [InlineData("DCTF SUNOL, CTO OC", "unable force direct SUNOL: the takeoff clearance already assigns on course")]
    [InlineData("CTO, DCTF ALTAM, DCT SUNOL", "unable force direct ALTAM: the takeoff clearance already assigns direct SUNOL")]
    [InlineData("CTO, DCT SUNOL ALTAM, TR 090", "unable proceed direct to SUNOL ALTAM: the takeoff clearance already assigns turn right heading 090")]
    [InlineData("CTO MRT, DCTF SUNOL", "unable force direct SUNOL: the takeoff clearance already assigns right closed traffic")]
    public void CtoWithTheSlotFilled_RefusesNamingWhatTheClearanceCarries(string text, string expected)
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.False(result.Success, result.Message);
        Assert.Equal(expected, result.Message);
        Assert.IsType<HoldingShortPhase>(ac.Phases!.CurrentPhase);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is LineUpPhase or TakeoffPhase);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>
    /// "CTO MRT, CM 050": the closed traffic flies its pattern altitude, so the climb's slot is filled and the transmission
    /// refused.
    /// </summary>
    [Theory]
    [InlineData("HoldingShort")]
    [InlineData("LinedUp")]
    public void CtoClosedTrafficCommaClimb_RefusesWhole(string state)
    {
        AircraftState ac = Fixture(state);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO MRT, CM 050");

        Assert.False(result.Success, result.Message);
        Assert.Equal("unable climb and maintain 5,000: the takeoff clearance already assigns right closed traffic", result.Message);
        Assert.DoesNotContain(ac.Phases!.Phases.OfType<LinedUpAndWaitingPhase>(), p => p.HasTakeoffClearance);
        Assert.Null(ac.Targets.AssignedAltitude);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>
    /// "CTO, FH E": the clearance cannot carry a cardinal heading (read back "proceeding eastbound"), so the transmission is
    /// refused whole with its own reason, from the hold short and from lined up alike.
    /// </summary>
    [Theory]
    [InlineData("HoldingShort")]
    [InlineData("LinedUp")]
    public void CtoCommaCardinalHeading_RefusesWhole(string state)
    {
        AircraftState ac = Fixture(state);
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO, FH E");

        Assert.False(result.Success, result.Message);
        Assert.Equal(
            "unable proceed eastbound (heading 090): the takeoff clearance cannot carry a cardinal heading; use a numbered heading",
            result.Message
        );
        Assert.DoesNotContain(ac.Phases!.Phases.OfType<LinedUpAndWaitingPhase>(), p => p.HasTakeoffClearance);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is LineUpPhase);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>
    /// A direct whose fixes skip some the controller typed cannot fold into the clearance's one-fix departure without losing
    /// them, so it is judged at the hold short's gate, which refuses the whole transmission.
    /// </summary>
    [Fact]
    public void CtoCommaDirectWithSkippedFixes_FromTheHoldShort_RefusesWhole()
    {
        AircraftState ac = Fixture("HoldingShort");
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("CTO, DCT SUNOL", ac.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        ParsedBlock block = Assert.Single(parsed.Value!.Blocks);
        List<ParsedCommand> commands = [.. block.Commands.Select(c => c is DirectToCommand dct ? dct with { SkippedFixes = ["ALTAM"] } : c)];
        CompoundCommand compound = parsed.Value with { Blocks = [block with { Commands = commands }] };

        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, TestDispatch.Context(new Random(42), validateDctFixes: false));

        _output.WriteLine($"CTO, DCT SUNOL (skipping ALTAM): Success={result.Success} Message={result.Message}");
        Assert.False(result.Success, result.Message);
        Assert.StartsWith("unable proceed direct to SUNOL", result.Message, StringComparison.Ordinal);
        Assert.IsType<HoldingShortPhase>(ac.Phases!.CurrentPhase);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is LineUpPhase or TakeoffPhase);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>A B763 parked on the OAK north cargo ramp, at its parking phase.</summary>
    private static AircraftState ParkedAtOak(string callsign)
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B763",
            Position = new LatLon(37.7184, -122.2187),
            TrueHeading = new TrueHeading(297),
            Altitude = 9,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "MEM" },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new AtParkingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    /// <summary>
    /// A takeoff clearance queued behind the taxi, with its siblings folded in at enqueue, crosses a snapshot restore as the
    /// folded clearance (and a forced direct as its own block behind it): the restore re-parses the transmission through the
    /// same fold, so the block's commands are found again rather than its bare sibling, or nothing.
    /// </summary>
    [Theory]
    [InlineData("CTO, DCT SUNOL", "CTO DCT SUNOL", false)]
    [InlineData("CTO, FH 270", "CTO H270", false)]
    [InlineData("CTO, DCTF SUNOL", "CTO", true)]
    [InlineData("CTO, MLT 28L", "CTO MLT 28L", false)]
    public void QueuedCtoBlock_AfterSnapshotRestore_KeepsItsFoldedSiblings(string ctoBlock, string expectedCto, bool forcedDirectBehind)
    {
        AircraftState live = ParkedAtOak("CTOS2");
        SimulationEngine engine = Engine(live);
        CommandResult result = Send(engine, live, $"PUSH; TAXI B3; {ctoBlock}");
        Assert.True(result.Success, result.Message);

        var restored = AircraftState.FromSnapshot(live.ToSnapshot(), null);
        Assert.All(restored.Queue.Blocks, b => Assert.Null(b.ParsedCommands));
        engine.World.RemoveAircraft(live.Callsign);
        engine.World.AddAircraft(restored);
        engine.TickOneSecond();

        IEnumerable<string> restoredBlocks = restored.Queue.Blocks.Select(b =>
            $"{b.Description}: {string.Join(", ", (b.ParsedCommands ?? []).Select(CommandDescriber.DescribeCommand))}"
        );
        _output.WriteLine(
            $"live [{string.Join(" | ", live.Queue.Blocks.Select(b => b.Description))}] restored [{string.Join(" | ", restoredBlocks)}]"
        );
        int ctoIndex = restored.Queue.Blocks.FindIndex(b => b.ParsedCommands is [ClearedForTakeoffCommand]);
        Assert.True(ctoIndex >= 0, "the queued takeoff clearance did not survive the restore");
        Assert.Equal(expectedCto, CommandDescriber.DescribeCommand(restored.Queue.Blocks[ctoIndex].ParsedCommands![0]));
        Assert.Equal(
            forcedDirectBehind,
            (ctoIndex + 1 < restored.Queue.Blocks.Count) && restored.Queue.Blocks[ctoIndex + 1].ParsedCommands is [ForceDirectToCommand]
        );
        if (forcedDirectBehind)
        {
            // The direct's departure-turn-gate trigger crosses the restore with it.
            Assert.Equal(BlockTriggerType.AfterDepartureTurnGate, restored.Queue.Blocks[ctoIndex + 1].Trigger?.Type);
        }
    }

    /// <summary>OAK's field elevation, the base of the departure turn gate.</summary>
    private const double OakFieldFt = 6.0;

    /// <summary>A block's fire: the altitude it fired at, the phase the aircraft was in after it, the initial climb's gate.</summary>
    private readonly record struct Fire(double Altitude, string? PhaseAfter, double? Gate, LatLon Position, DepartureEnd? VfrEnd);

    /// <summary>Ticks until <paramref name="block"/> applies, at most <paramref name="seconds"/>.</summary>
    private Fire TickUntilFired(SimulationEngine engine, AircraftState ac, CommandBlock block, int seconds = 240)
    {
        InitialClimbPhase? climb = null;
        for (int t = 0; (t < seconds) && !block.IsApplied; t++)
        {
            engine.TickOneSecond();
            climb ??= ac.Phases?.Phases.OfType<InitialClimbPhase>().FirstOrDefault(p => p.Status != PhaseStatus.Pending);
        }

        string? phase = ac.Phases?.EffectivePhase?.Name;
        _output.WriteLine(
            $"fired={block.IsApplied} alt={ac.Altitude:F0} phase after={phase} gate={climb?.TurnGateAltitude} "
                + $"route [{string.Join(" ", ac.Targets.NavigationRoute.Select(n => n.Name))}]"
        );
        Assert.True(block.IsApplied, "the queued direct never fired");
        return new Fire(ac.Altitude, phase, climb?.TurnGateAltitude, ac.Position, climb?.VfrDepartureEnd);
    }

    /// <summary>The fire came at the IFR gate, 400 ft above OAK, within one tick of climb past it (the climb ends at 1,500 AGL).</summary>
    private static void AssertFiredAtTheIfrGate(Fire fire, double field = OakFieldFt)
    {
        Assert.Equal(field + 400, fire.Gate);
        Assert.InRange(fire.Altitude, field + 400, field + 400 + 150);
    }

    /// <summary>The VFR gate for the B738: OAK + pattern altitude (1,500 ft AGL, turbine) - 300 ft.</summary>
    private static double VfrGate => OakFieldFt + CategoryPerformance.PatternAltitudeAgl(AircraftCategory.Jet) - 300;

    /// <summary>The OAK 28R hold-short fixture filed VFR.</summary>
    private static AircraftState VfrHoldingShortOak28R(string callsign)
    {
        AircraftState ac = HoldingShortOak28R(callsign);
        ac.FlightPlan.FlightRules = "VFR";
        ac.FlightPlan.Altitude = PlannedAltitude.Vfr(5500);
        return ac;
    }

    /// <summary>The only queued block the fold built for the direct beside the takeoff.</summary>
    private static CommandBlock GateBlock(AircraftState ac) =>
        Assert.Single(ac.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.AfterDepartureTurnGate);

    /// <summary>"CTO, CM 050, DCTF SUNOL": the direct fires at the gate, not once the climb reaches 5,000.</summary>
    [Fact]
    public void CtoCommaClimbCommaForcedDirect_FiresAtTheTurnGate()
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        Assert.True(Send(engine, ac, "CTO, CM 050, DCTF SUNOL").Success);

        AssertFiredAtTheIfrGate(TickUntilFired(engine, ac, GateBlock(ac)));
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    /// <summary>"CTO, DCT SUNOL ALTAM": a direct to several fixes is queued like DCTF and fires at the gate.</summary>
    [Fact]
    public void CtoCommaMultiFixDirect_FiresAtTheTurnGate()
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        Assert.True(Send(engine, ac, "CTO, DCT SUNOL ALTAM").Success);

        AssertFiredAtTheIfrGate(TickUntilFired(engine, ac, GateBlock(ac)));
        Assert.Equal("SUNOL", ac.Targets.NavigationRoute[0].Name);
    }

    /// <summary>"CTO; DCTF SUNOL": the sequential form keeps its end-of-initial-climb timing (self-clear at 1,500 ft AGL).</summary>
    [Fact]
    public void CtoSemicolonForcedDirect_FiresAtTheInitialClimbsEnd()
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        Assert.True(Send(engine, ac, "CTO; DCTF SUNOL").Success);
        CommandBlock queued = Assert.Single(ac.Queue.Blocks);
        Assert.Null(queued.Trigger);

        Fire fire = TickUntilFired(engine, ac, queued);

        Assert.NotEqual("InitialClimb", fire.PhaseAfter);
        Assert.True(fire.Altitude >= OakFieldFt + 1500 - 50, $"fired at {fire.Altitude:F0} ft, before the initial climb ended");
    }

    /// <summary>A VFR (non-circuit) "CTO, DCTF SUNOL" fires at the VFR gate: past the departure end, pattern altitude - 300 ft.</summary>
    [Fact]
    public void VfrCtoCommaForcedDirect_FiresAtTheVfrDepartureTurnGate()
    {
        AircraftState ac = VfrHoldingShortOak28R("CTOS3");
        SimulationEngine engine = Engine(ac);

        Assert.True(Send(engine, ac, "CTO, DCTF SUNOL").Success);

        Fire fire = TickUntilFired(engine, ac, GateBlock(ac));

        Assert.Equal(VfrGate, fire.Gate);
        Assert.InRange(fire.Altitude, VfrGate, VfrGate + 150);
    }

    /// <summary>"CTO MRT, DCTF SUNOL": a circuit has no departure turn gate, so the direct's slot is the circuit's: refused whole.</summary>
    [Fact]
    public void CtoClosedTrafficCommaForcedDirect_RefusesWhole()
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO MRT, DCTF SUNOL");

        Assert.False(result.Success, result.Message);
        Assert.Equal("unable force direct SUNOL: the takeoff clearance already assigns right closed traffic", result.Message);
        Assert.IsType<HoldingShortPhase>(ac.Phases!.CurrentPhase);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>"CTO, CM 004, DCTF SUNOL": the climb ends under the 406 ft gate, so the direct fires as the initial climb ends.</summary>
    [Fact]
    public void CtoCommaLowClimbCommaForcedDirect_FiresAtThePhaseExit()
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        Assert.True(Send(engine, ac, "CTO, CM 004, DCTF SUNOL").Success);

        Fire fire = TickUntilFired(engine, ac, GateBlock(ac));

        Assert.NotEqual("InitialClimb", fire.PhaseAfter);
        Assert.InRange(fire.Altitude, 350, OakFieldFt + 400);
    }

    /// <summary>On a SID with coded legs, the direct fires at the gate and replaces the legs.</summary>
    [Fact]
    public void SidCtoCommaForcedDirect_FiresAtTheTurnGateAndReplacesTheLegs()
    {
        AircraftState ac = HoldingShortOak28R("CTOS4");
        ac.FlightPlan.Route = "CNDEL6 PORTE";
        SimulationEngine engine = Engine(ac);

        Assert.True(Send(engine, ac, "CTO, DCTF SUNOL").Success);
        Assert.NotEmpty(Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>()).DepartureProcedureLegs ?? []);

        Fire fire = TickUntilFired(engine, ac, GateBlock(ac));

        Assert.InRange(fire.Altitude, OakFieldFt + 400, OakFieldFt + 400 + 150);
        Assert.Equal("SUNOL", Assert.Single(ac.Targets.NavigationRoute).Name);
        engine.TickOneSecond();
        Assert.IsNotType<DepartureProcedurePhase>(ac.Phases.EffectivePhase);
    }

    /// <summary>A CTOC before liftoff leaves the direct no departure to fire on: it is dropped with the rest of its transmission.</summary>
    [Fact]
    public void CtoCommaForcedDirect_CancelledBeforeLiftoff_DropsTheDirect()
    {
        AircraftState ac = Fixture("LinedUp");
        SimulationEngine engine = Engine(ac);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);

        Assert.True(Send(engine, ac, "CTO, DCTF SUNOL; SPD 250").Success);
        Assert.True(Send(engine, ac, "CTOC").Success);
        engine.TickOneSecond();
        engine.TickOneSecond();

        _output.WriteLine($"warnings: {string.Join(" | ", warnings)}");
        Assert.DoesNotContain(ac.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.AfterDepartureTurnGate);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
        Assert.Contains("CTOS1 CTO, DCTF SUNOL; SPD 250: unable — no longer cleared for takeoff — rest of transmission discarded: SPD 250", warnings);
    }

    /// <summary>
    /// Snapshots the VFR aircraft while its initial climb is under the gate (the IFR takeoff ends at the IFR gate), restores
    /// it, and swaps it into the engine.
    /// </summary>
    private static AircraftState RestoreUnderTheGate(
        SimulationEngine engine,
        AircraftState live,
        Func<AircraftSnapshotDto, AircraftSnapshotDto>? age = null
    )
    {
        for (int t = 0; (t < 120) && (live.Phases?.EffectivePhase is not InitialClimbPhase); t++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<InitialClimbPhase>(live.Phases?.EffectivePhase);
        Assert.True(live.Altitude < VfrGate, $"the fixture is already past the gate at {live.Altitude:F0} ft");
        AircraftSnapshotDto dto = live.ToSnapshot();
        var restored = AircraftState.FromSnapshot(age is null ? dto : age(dto), null);
        engine.World.RemoveAircraft(live.Callsign);
        engine.World.AddAircraft(restored);
        return restored;
    }

    /// <summary>A snapshot taken while the direct waits restores the trigger and the gate, and the direct fires at the gate.</summary>
    [Fact]
    public void CtoCommaForcedDirect_AfterSnapshotRestore_FiresAtTheTurnGate()
    {
        AircraftState live = VfrHoldingShortOak28R("CTOS5");
        SimulationEngine engine = Engine(live);
        Assert.True(Send(engine, live, "CTO, DCTF SUNOL").Success);

        AircraftState restored = RestoreUnderTheGate(engine, live);

        Assert.Equal(GateBlock(live).Trigger?.Type, GateBlock(restored).Trigger?.Type);
        Assert.Equal(
            Assert.IsType<InitialClimbPhase>(live.Phases?.EffectivePhase).TurnGateAltitude,
            Assert.IsType<InitialClimbPhase>(restored.Phases?.EffectivePhase).TurnGateAltitude
        );
        Fire fire = TickUntilFired(engine, restored, GateBlock(restored));
        Assert.Equal(VfrGate, fire.Gate);
        Assert.InRange(fire.Altitude, VfrGate, VfrGate + 150);
    }

    /// <summary>A snapshot from before the gate was snapshotted has no gate: the direct fires as the initial climb ends.</summary>
    [Fact]
    public void CtoCommaForcedDirect_AfterOlderSnapshotRestore_FiresAtThePhaseExit()
    {
        AircraftState live = VfrHoldingShortOak28R("CTOS6");
        SimulationEngine engine = Engine(live);
        Assert.True(Send(engine, live, "CTO, DCTF SUNOL").Success);

        AircraftState restored = RestoreUnderTheGate(engine, live, WithoutTurnGate);

        Assert.Null(Assert.IsType<InitialClimbPhase>(restored.Phases?.EffectivePhase).TurnGateAltitude);
        Fire fire = TickUntilFired(engine, restored, GateBlock(restored));
        Assert.NotEqual("InitialClimb", fire.PhaseAfter);
        Assert.True(fire.Altitude >= OakFieldFt + 1500 - 50, $"fired at {fire.Altitude:F0} ft, before the initial climb ended");
    }

    /// <summary>The snapshot as one written before InitialClimbPhaseDto.TurnGateAltitude existed.</summary>
    private static AircraftSnapshotDto WithoutTurnGate(AircraftSnapshotDto dto)
    {
        List<PhaseDto> phases = dto.Phases!.Phases;
        int i = phases.FindIndex(p => p is InitialClimbPhaseDto);
        JsonObject json = JsonSerializer.SerializeToNode((InitialClimbPhaseDto)phases[i])!.AsObject();
        Assert.True(json.Remove(nameof(InitialClimbPhaseDto.TurnGateAltitude)));
        phases[i] = json.Deserialize<InitialClimbPhaseDto>()!;
        return dto;
    }

    /// <summary>
    /// A VFR "CTO, CM 004, DCTF SUNOL": the climb ends under the gate, and the direct then waits to pass the runway's departure
    /// end (AIM 4-3-3, FIG 4-3-2 Key). Moved onto the centreline 1 NM short of the end as its initial climb starts, the aircraft
    /// ends the climb short of the end and the direct does not fire; moved 0.2 NM past the end, it does.
    /// </summary>
    [Fact]
    public void VfrCtoCommaLowClimbCommaForcedDirect_FiresOnlyPastTheDepartureEnd()
    {
        AircraftState ac = VfrHoldingShortOak28R("CTOS7");
        SimulationEngine engine = Engine(ac);
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("OAK", "28R"));
        var end = new LatLon(runway.EndLatitude, runway.EndLongitude);

        Assert.True(Send(engine, ac, "CTO, CM 004, DCTF SUNOL").Success);
        CommandBlock gate = GateBlock(ac);
        TickUntil(engine, ac, a => a.Phases?.EffectivePhase is InitialClimbPhase, "in the initial climb");
        ac.Position = GeoMath.ProjectPoint(end, runway.TrueHeading.ToReciprocal(), 1.0);
        TickUntil(engine, ac, a => a.Phases?.EffectivePhase is not InitialClimbPhase, "out of the initial climb");

        double pastEndNm = GeoMath.AlongTrackDistanceNm(ac.Position, end, runway.TrueHeading);
        _output.WriteLine($"the initial climb ended at {ac.Altitude:F0} ft, {pastEndNm:F2} NM past the departure end, fired={gate.IsApplied}");
        Assert.True(pastEndNm < 0, $"the initial climb ended {pastEndNm:F2} NM past the departure end");
        Assert.False(gate.IsApplied, "the direct fired short of the departure end");
        engine.TickOneSecond();
        Assert.False(gate.IsApplied, "the direct fired short of the departure end");

        ac.Position = GeoMath.ProjectPoint(end, runway.TrueHeading, 0.2);
        engine.TickOneSecond();
        Assert.True(gate.IsApplied, "the direct did not fire past the departure end");
    }

    /// <summary>
    /// A helicopter "CTO, DCTF SUNOL" cancelled above 50 ft into a hover never flies an initial climb: the direct is dropped
    /// with the no-longer-cleared warning, never flown from the hover.
    /// </summary>
    [Fact]
    public void HelicopterCtoCommaForcedDirect_CancelledIntoAHover_DropsTheDirect()
    {
        AircraftState ac = HoldingShortOak28R("CTOS8", "S76");
        SimulationEngine engine = Engine(ac);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);

        Assert.True(Send(engine, ac, "CTO, DCTF SUNOL").Success);
        Assert.Contains(ac.Phases!.Phases, p => p is HelicopterTakeoffPhase);
        for (int t = 0; (t < 180) && !((ac.Phases.CurrentPhase is HelicopterTakeoffPhase) && (ac.Altitude > OakFieldFt + 80)); t++)
        {
            engine.TickOneSecond();
        }

        CommandResult cancel = Send(engine, ac, "CTOC");
        Assert.Equal("Cancel takeoff clearance (holding hover)", cancel.Message);
        for (int t = 0; t < 15; t++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine($"phase {ac.Phases.EffectivePhase?.Name} alt {ac.Altitude:F0} warnings: {string.Join(" | ", warnings)}");
        Assert.False(ac.IsOnGround);
        Assert.DoesNotContain(ac.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.AfterDepartureTurnGate);
        Assert.Contains("CTOS8 CTO, DCTF SUNOL: unable — no longer cleared for takeoff", warnings);
    }

    /// <summary>
    /// A queued CTO block a build before the fold wrote ([CTO, FH 270], described "CTO, FH 270") finds no folded candidate on
    /// restore, so it rehydrates from the unfolded parse.
    /// </summary>
    [Fact]
    public void QueuedUnfoldedCtoBlock_FromAnOlderBuild_RehydratesFromTheUnfoldedParse()
    {
        AircraftState live = ParkedAtOak("CTOS9");
        SimulationEngine engine = Engine(live);
        Assert.True(Send(engine, live, "PUSH; TAXI B3; CTO, FH 270").Success);

        AircraftSnapshotDto dto = live.ToSnapshot();
        List<CommandBlockDto> blocks = dto.Queue.Blocks;
        int i = blocks.FindIndex(b => b.Description == "CTO H270");
        Assert.True(i >= 0, $"no folded CTO block in [{string.Join(" | ", blocks.Select(b => b.Description))}]");
        blocks[i] = AsUnfoldedShape(blocks[i]);
        var restored = AircraftState.FromSnapshot(dto, null);
        engine.World.RemoveAircraft(live.Callsign);
        engine.World.AddAircraft(restored);
        engine.TickOneSecond();

        CommandBlock block = Assert.Single(restored.Queue.Blocks, b => b.Description == "CTO, FH 270");
        Assert.NotNull(block.ApplyAction);
        Assert.Collection(block.ParsedCommands ?? [], c => Assert.IsType<ClearedForTakeoffCommand>(c), c => Assert.IsType<FlyHeadingCommand>(c));
    }

    /// <summary>
    /// A pattern exit with a direct beside it, in either order and forced or not ("CTO MRC, DCTF SUNOL", "DCT SUNOL, CTO MRC"),
    /// flies the exit: the direct is still queued once the aircraft is in the exit leg, and it flies the direct as the exit
    /// completes, established on its heading.
    /// </summary>
    [Theory]
    [InlineData("CTO MRC, DCTF SUNOL", "SUNOL")]
    [InlineData("DCTF SUNOL, CTO MRC", "SUNOL")]
    [InlineData("CTO MRC, DCT SUNOL", "SUNOL")]
    [InlineData("DCT SUNOL, CTO MRC", "SUNOL")]
    [InlineData("CTO MRC, DCT SUNOL ALTAM", "SUNOL ALTAM")]
    public void VfrCtoPatternExitCommaDirect_FliesTheDirectOnceTheExitCompletes(string text, string route)
    {
        AircraftState ac = VfrHoldingShortOak28R("CTOS10");
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.True(result.Success, result.Message);
        CommandBlock gate = GateBlock(ac);
        TickUntil(engine, ac, a => a.Phases?.EffectivePhase is PatternExitPhase, "in the pattern exit", 300);
        PatternExitPhase exit = Assert.IsType<PatternExitPhase>(ac.Phases?.EffectivePhase);
        Assert.False(gate.IsApplied, "the direct fired before the pattern exit completed");

        TickUntilFired(engine, ac, gate);

        Assert.Equal(PhaseStatus.Completed, exit.Status);
        Assert.Equal(route, string.Join(" ", ac.Targets.NavigationRoute.Select(n => n.Name)));
    }

    /// <summary>
    /// "CTO MRC, DCT SUNOL" then MRT on the upwind: closed traffic takes the pattern exit's place before it completes, so the
    /// direct is dropped with the pattern-exit-cancelled warning and the aircraft flies the circuit, never toward SUNOL.
    /// </summary>
    [Fact]
    public void VfrCtoPatternExitCommaDirect_ClosedTrafficOnTheUpwind_DropsTheDirect()
    {
        AircraftState ac = VfrHoldingShortOak28R("CTOS12");
        SimulationEngine engine = Engine(ac);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);

        Assert.True(Send(engine, ac, "CTO MRC, DCT SUNOL").Success);
        TickUntil(engine, ac, a => a.Phases?.EffectivePhase is UpwindPhase, "on the upwind");
        CommandResult mrt = Send(engine, ac, "MRT");
        Assert.True(mrt.Success, mrt.Message);
        for (int t = 0; (t < 60) && ac.Queue.Blocks.Exists(IsGateBlock); t++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine(
            $"phases [{string.Join(" ", (ac.Phases?.Phases ?? []).Select(p => $"{p.Name}:{p.Status}"))}] warnings: {string.Join(" | ", warnings)}"
        );
        Assert.DoesNotContain(ac.Queue.Blocks, IsGateBlock);
        Assert.Contains("CTOS12 CTO MRC, DCT SUNOL: unable — the pattern exit was cancelled", warnings);
        Assert.Contains(ac.Phases!.Phases, p => p is DownwindPhase);
        Assert.DoesNotContain(ac.Targets.NavigationRoute, n => n.Name == "SUNOL");
    }

    /// <summary>
    /// A heading given while the direct beside the takeoff clearance waits (in the initial climb under the VFR gate, or on a
    /// pattern exit's upwind) drops the direct under the pilot's reaction delay as it does without one: the direct the fold
    /// queues is an immediate instruction, not a typed conditional the delayed heading keeps.
    /// </summary>
    [Theory]
    [InlineData("CTO, DCTF SUNOL", "InitialClimb")]
    [InlineData("CTO MRC, DCTF SUNOL", "Upwind")]
    public void ReactionDelayedHeading_WhileTheDirectWaits_DropsTheDirect(string text, string phase)
    {
        AircraftState ac = VfrHoldingShortOak28R("CTOS13");
        SimulationEngine engine = DelayedEngine(ac);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        Func<AircraftState, bool> inPhase =
            phase == "Upwind" ? a => a.Phases?.EffectivePhase is UpwindPhase : a => a.Phases?.EffectivePhase is InitialClimbPhase;

        Assert.True(Send(engine, ac, text).Success);
        TickUntil(engine, ac, inPhase, $"in the {phase}");
        Assert.True(ac.Altitude < VfrGate, $"already at {ac.Altitude:F0} ft, over the {VfrGate:F0} ft gate");
        Assert.Contains(ac.Queue.Blocks, IsGateBlock);
        Assert.True(Send(engine, ac, "FH 270").Success);
        // The direct goes when the heading is issued; the heading itself still sits in the pilot's reaction delay.
        Assert.DoesNotContain(ac.Queue.Blocks, IsGateBlock);
        Assert.NotEqual(270, ac.Targets.AssignedMagneticHeading?.Degrees);
        for (int t = 0; t < 90; t++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine($"phase {ac.Phases?.EffectivePhase?.Name} alt {ac.Altitude:F0} warnings: {string.Join(" | ", warnings)}");
        Assert.DoesNotContain(ac.Queue.Blocks, IsGateBlock);
        Assert.DoesNotContain(ac.Targets.NavigationRoute, n => n.Name == "SUNOL");
        TrueHeading target = Assert.IsType<TrueHeading>(ac.Targets.TargetTrueHeading);
        Assert.InRange(target.ToMagnetic(ac.Declination).Degrees, 269.5, 270.5);
        Assert.DoesNotContain(warnings, w => w.Contains("the pattern exit was cancelled", StringComparison.Ordinal));
    }

    /// <summary>The engine with the pilot's reaction delay fixed at <paramref name="seconds"/> (the scenario's command run delay).</summary>
    private static SimulationEngine DelayedEngine(AircraftState ac, int seconds = 3)
    {
        SimulationEngine engine = Engine(ac);
        engine.Scenario!.CommandRunDelayMinSeconds = seconds;
        engine.Scenario.CommandRunDelayMaxSeconds = seconds;
        return engine;
    }

    /// <summary>
    /// A takeoff clearance cancelled before the departure flies leaves the direct beside it no departure: CTOC while lining up
    /// from the hold short, CTOC to a taxiing aircraft holding the clearance stored for the runway, and a CTOC below V1 that
    /// rejects the takeoff each drop the direct with the rest of its transmission.
    /// </summary>
    [Theory]
    [InlineData("LiningUp")]
    [InlineData("Taxiing")]
    [InlineData("RejectedTakeoff")]
    public void CtoCommaForcedDirect_CancelledBeforeTheDeparture_DropsTheDirect(string when)
    {
        AircraftState ac = when == "Taxiing" ? ParkedAtOak("CTOS1") : Fixture(when == "LiningUp" ? "HoldingShort" : "LinedUp");
        SimulationEngine engine = Engine(ac);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        if (when == "Taxiing")
        {
            Assert.True(Send(engine, ac, "PUSH; TAXI B3 B W W1 30").Success);
            TickUntil(engine, ac, a => a.Phases?.CurrentPhase is TaxiingPhase, "taxiing");
        }

        Assert.True(Send(engine, ac, "CTO, DCTF SUNOL; SPD 250").Success);
        TickUntil(engine, ac, CancelPoint(when), when);
        Assert.True(Send(engine, ac, "CTOC").Success);
        for (int t = 0; (t < 60) && ac.Queue.Blocks.Exists(IsGateBlock); t++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine($"phase {ac.Phases?.CurrentPhase?.Name} ias {ac.IndicatedAirspeed:F0} warnings: {string.Join(" | ", warnings)}");
        Assert.DoesNotContain(ac.Queue.Blocks, IsGateBlock);
        Assert.Contains("CTOS1 CTO, DCTF SUNOL; SPD 250: unable — no longer cleared for takeoff — rest of transmission discarded: SPD 250", warnings);
    }

    /// <summary>Where the cancel case <paramref name="when"/> sends its CTOC.</summary>
    private static Func<AircraftState, bool> CancelPoint(string when) =>
        when switch
        {
            "LiningUp" => a => (a.Phases?.CurrentPhase is LineUpPhase) && (a.IndicatedAirspeed > 2.0),
            "Taxiing" => a => (a.Phases?.CurrentPhase is TaxiingPhase) && (a.Phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff }),
            _ => a => (a.Phases?.CurrentPhase is TakeoffPhase) && (a.IndicatedAirspeed >= 60),
        };

    /// <summary>A block the fold queued for the departure turn gate.</summary>
    private static bool IsGateBlock(CommandBlock block) => block.Trigger?.Type == BlockTriggerType.AfterDepartureTurnGate;

    /// <summary>Ticks until <paramref name="reached"/> holds, at most <paramref name="seconds"/>, failing with <paramref name="what"/>.</summary>
    private static void TickUntil(SimulationEngine engine, AircraftState ac, Func<AircraftState, bool> reached, string what, int seconds = 180)
    {
        for (int t = 0; (t < seconds) && !reached(ac); t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(reached(ac), $"never {what}: phase {ac.Phases?.CurrentPhase?.Name} at {ac.Altitude:F0} ft, {ac.IndicatedAirspeed:F0} kt");
    }

    /// <summary>The CTO block as a build before the fold wrote it: two commands, described "CTO, FH 270".</summary>
    private static CommandBlockDto AsUnfoldedShape(CommandBlockDto dto)
    {
        JsonObject json = JsonSerializer.SerializeToNode(dto)!.AsObject();
        json["Description"] = "CTO, FH 270";
        JsonArray commands = json["Commands"]!.AsArray();
        commands.Add(commands[0]!.DeepClone());
        return json.Deserialize<CommandBlockDto>()!;
    }

    /// <summary>The S76 holding short of OAK 28R that the CTOPP cases clear.</summary>
    private static AircraftState HelicopterAtOak() => HoldingShortOak28R("CTOPP1", "S76");

    /// <summary>
    /// "CTOPP, DCTF SUNOL" is one clearance: the helicopter lifts off from its present position, climbs out and flies the
    /// direct. The terminal answer names it, and nothing is left queued.
    /// </summary>
    [Theory]
    [InlineData("CTOPP, DCTF SUNOL", null, "direct SUNOL")]
    [InlineData("DCTF SUNOL, CTOPP", null, "direct SUNOL")]
    [InlineData("CTOPP, DCT SUNOL", null, "direct SUNOL")]
    [InlineData("CTOPP, TLDCT SUNOL", TurnDirection.Left, "turn left direct SUNOL")]
    [InlineData("CTOPP, TRDCT SUNOL", TurnDirection.Right, "turn right direct SUNOL")]
    public void CtoppCommaDirect_DepartsAndFliesTheDirect(string text, TurnDirection? direction, string answer)
    {
        AircraftState ac = HelicopterAtOak();
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.True(result.Success, result.Message);
        Assert.Equal($"Cleared for takeoff, present position, {answer}", result.Message);
        DirectFixDeparture direct = Assert.IsType<DirectFixDeparture>(Assert.Single(ac.Phases!.Phases.OfType<HelicopterTakeoffPhase>()).Departure);
        Assert.Equal("SUNOL", direct.FixName);
        Assert.Equal(direction, direct.Direction);
        Assert.Empty(ac.Queue.Blocks);
        AssertFliesToSunol(engine, ac, ["SUNOL"]);
    }

    /// <summary>Ticks the climb-out: airborne, on course to SUNOL before the climb ends, the route still holding it.</summary>
    private void AssertFliesToSunol(SimulationEngine engine, AircraftState ac, string[] route)
    {
        TickToClimbOut(engine, ac);
        for (int t = 0; t < 30; t++)
        {
            engine.TickOneSecond();
        }

        string[] flown = [.. ac.Targets.NavigationRoute.Select(n => n.Name)];
        double bearing = GeoMath.BearingTo(ac.Position, ac.Targets.NavigationRoute[0].Position);
        double off = ac.TrueHeading.AbsAngleTo(new TrueHeading(bearing));
        _output.WriteLine($"alt {ac.Altitude:F0} route [{string.Join(" ", flown)}] heading {ac.TrueHeading.Degrees:F0} bearing {bearing:F0}");
        Assert.True(ac.Altitude > 1000, $"only at {ac.Altitude:F0} ft");
        Assert.Equal(route, flown);
        Assert.InRange(off, 0, 10);
    }

    /// <summary>"CTOPP" alone still lifts to a 25 ft hover and holds there.</summary>
    [Fact]
    public void CtoppAlone_StillHoversAt25Feet()
    {
        AircraftState ac = HelicopterAtOak();
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTOPP");

        Assert.Equal("Cleared for takeoff, present position, hover and hold at 25 feet", result.Message);
        for (int t = 0; t < 60; t++)
        {
            engine.TickOneSecond();
        }

        Assert.False(ac.IsOnGround);
        Assert.InRange(ac.Altitude, OakFieldFt + 20, OakFieldFt + 35);
        Assert.IsType<VfrHoldPhase>(ac.Phases?.CurrentPhase);
    }

    /// <summary>A heading beside the hover form is the departure, as "CTOPP 270" is, and a climb beside a departing one its altitude.</summary>
    [Theory]
    [InlineData("CTOPP, FH 270", "CTOPP 270")]
    [InlineData("CTOPP, TL 270", "CTOPP LT270")]
    [InlineData("CTOPP, TR 340", "CTOPP RT340")]
    [InlineData("CTOPP 270, CM 030", "CTOPP 270 030")]
    [InlineData("CTOPP OC, CM 030", "CTOPP OC 030")]
    [InlineData("CTOPP, FH 270, CM 030", "CTOPP 270 030")]
    [InlineData("CTOPP, CM 030, DCT SUNOL", "CTOPP DCT SUNOL 030")]
    public void CtoppWithSiblings_DepartsAsTheModifierFormDoes(string text, string modifierForm)
    {
        AircraftState ac = HelicopterAtOak();
        AircraftState reference = HelicopterAtOak();

        CommandResult result = Send(Engine(ac), ac, text);
        CommandResult expected = Send(Engine(reference), reference, modifierForm);

        Assert.True(result.Success, result.Message);
        Assert.Equal(expected.Message, result.Message);
        InitialClimbPhase climb = Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());
        InitialClimbPhase reClimb = Assert.Single(reference.Phases!.Phases.OfType<InitialClimbPhase>());
        Assert.Equal(reClimb.Departure, climb.Departure);
        Assert.Equal(reClimb.AssignedAltitude, climb.AssignedAltitude);
        Assert.Equal(reference.Targets.AssignedAltitude, ac.Targets.AssignedAltitude);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>
    /// A sibling the clearance cannot carry refuses the whole transmission with its reason, never a silent skip: the helicopter
    /// stays at the hold short.
    /// </summary>
    [Theory]
    [InlineData("CTOPP 340, DCT SUNOL", "unable proceed direct to SUNOL: the takeoff clearance already assigns fly heading 340")]
    [InlineData("CTOPP 340, DCTF SUNOL", "unable force direct SUNOL: the takeoff clearance already assigns fly heading 340")]
    [InlineData("CTOPP 270 050, CM 030", "unable climb and maintain 3,000: the takeoff clearance already assigns climb and maintain 5,000")]
    [InlineData("CTOPP +001, DCT SUNOL", "unable proceed direct to SUNOL: the takeoff clearance already assigns hover and hold at 100 feet")]
    [InlineData("CTOPP, DCT SUNOL, FH 270", "unable fly heading 270: the takeoff clearance already assigns direct SUNOL")]
    [InlineData("CTOPP, CM 030", "unable climb: CTOPP holds in a hover; add a heading or a direct")]
    [InlineData(
        "CTOPP, FH E",
        "unable proceed eastbound (heading 090): the takeoff clearance cannot carry a cardinal heading; use a numbered heading"
    )]
    [InlineData("CTOPP, SPD 90", "unable maintain 90 knots: cannot accept during Takeoff-H")]
    [InlineData("CTOPP 270, SPD 90", "unable maintain 90 knots: cannot accept during Takeoff-H")]
    [InlineData("CTOPP 270, DM 010", "unable descend and maintain 1,000: cannot accept during Takeoff-H")]
    public void CtoppWithASiblingItCannotCarry_RefusesWhole(string text, string expected)
    {
        AircraftState ac = HelicopterAtOak();
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.False(result.Success, result.Message);
        Assert.Equal(expected, result.Message);
        Assert.True(ac.IsOnGround);
        Assert.IsType<HoldingShortPhase>(ac.Phases!.CurrentPhase);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is HelicopterTakeoffPhase);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>"CTOPP, SQ 0233": a squawk never reaches the phase gate, so it still applies beside the hover clearance.</summary>
    [Fact]
    public void CtoppCommaSquawk_AppliesBoth()
    {
        AircraftState ac = HelicopterAtOak();

        CommandResult result = Send(Engine(ac), ac, "CTOPP, SQ 0233");

        Assert.True(result.Success, result.Message);
        Assert.IsType<HelicopterTakeoffPhase>(ac.Phases!.CurrentPhase);
        Assert.Equal(233u, ac.Transponder.Code);
    }

    /// <summary>A queued "CTOPP, DCTF SUNOL" behind a condition fires as one clearance, live and after a snapshot restore.</summary>
    [Theory]
    [InlineData(false, "DCTF SUNOL", "SUNOL")]
    [InlineData(true, "DCTF SUNOL", "SUNOL")]
    [InlineData(true, "DCT SUNOL ALTAM", "SUNOL ALTAM")]
    public void QueuedCtoppCommaDirect_FliesTheDirect(bool restore, string direct, string route)
    {
        AircraftState ac = HelicopterAtOak();
        SimulationEngine engine = Engine(ac);
        CommandResult result = Send(engine, ac, $"ONHO CTOPP, {direct}");
        Assert.True(result.Success, result.Message);
        Assert.True(ac.IsOnGround);
        Assert.Single(ac.Queue.Blocks);

        if (restore)
        {
            var restored = AircraftState.FromSnapshot(ac.ToSnapshot(), null);
            engine.World.RemoveAircraft(ac.Callsign);
            engine.World.AddAircraft(restored);
            ac = restored;
        }

        ac.Track.HandoffAccepted = true;

        for (int t = 0; (t < 20) && ac.IsOnGround; t++)
        {
            engine.TickOneSecond();
        }

        Assert.False(ac.IsOnGround, "the queued clearance never fired");
        AssertFliesToSunol(engine, ac, route.Split(' '));
    }

    /// <summary>A direct to several fixes beside the CTOPP: the first fix is the departure, the whole list the route flown.</summary>
    [Theory]
    [InlineData("CTOPP, DCT SUNOL ALTAM", "direct SUNOL ALTAM")]
    [InlineData("CTOPP, DCTF SUNOL ALTAM", "direct SUNOL ALTAM")]
    [InlineData("CTOPP, TRDCT SUNOL ALTAM", "turn right direct SUNOL ALTAM")]
    public void CtoppCommaMultiFixDirect_FliesTheWholeList(string text, string answer)
    {
        AircraftState ac = HelicopterAtOak();
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, text);

        Assert.True(result.Success, result.Message);
        Assert.Equal($"Cleared for takeoff, present position, {answer}", result.Message);
        Assert.Empty(ac.Queue.Blocks);
        AssertFliesToSunol(engine, ac, ["SUNOL", "ALTAM"]);
    }

    /// <summary>The pilot reads the clearance and its direct back as one, naming every fix and never a hover.</summary>
    [Theory]
    [InlineData("CTOPP", "cleared for takeoff, present position, holding present position")]
    [InlineData("CTOPP, DCTF SUNOL", "cleared for takeoff, present position, direct SUNOL")]
    [InlineData("CTOPP, DCT SUNOL ALTAM, CM 030", "cleared for takeoff, present position, direct SUNOL, ALTAM, climb and maintain 3000")]
    [InlineData("CTOPP, TR 340", "cleared for takeoff, present position, turn right heading 340")]
    public void CtoppWithSiblings_ReadsBackAsOneClearance(string text, string expected)
    {
        AircraftState ac = HelicopterAtOak();
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text, ac.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, parsed.Reason);

        string? terminal = Yaat.Sim.Pilot.PilotResponder.BuildReadback(parsed.Value!, ac, ActiveRunways.Empty)?.Terminal;

        _output.WriteLine($"{text}: {terminal}");
        Assert.StartsWith(expected, terminal, StringComparison.Ordinal);
    }

    /// <summary>On an aircraft in no phase the dry run judges the block: the direct folds, and a speed is refused whole.</summary>
    [Fact]
    public void CtoppWithSiblings_InNoPhase_FoldsOrRefusesTheSame()
    {
        AircraftState ac = HelicopterAtOak();
        ac.Phases = null;
        SimulationEngine engine = Engine(ac);

        CommandResult speed = Send(engine, ac, "CTOPP, SPD 90");
        Assert.False(speed.Success, speed.Message);
        Assert.Equal("unable maintain 90 knots: cannot accept during Takeoff-H", speed.Message);
        Assert.True(ac.IsOnGround);

        CommandResult direct = Send(engine, ac, "CTOPP, DCTF SUNOL");
        Assert.True(direct.Success, direct.Message);
        AssertFliesToSunol(engine, ac, ["SUNOL"]);
    }

    /// <summary>A queued "CTOPP, SPD 90" is refused whole with a warning when it fires: the helicopter stays on the ground.</summary>
    [Fact]
    public void QueuedCtoppCommaSpeed_IsRefusedWithAWarningWhenItFires()
    {
        AircraftState ac = HelicopterAtOak();
        SimulationEngine engine = Engine(ac);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        Assert.True(Send(engine, ac, "ONHO CTOPP, SPD 90").Success);

        ac.Track.HandoffAccepted = true;
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine(string.Join(" | ", warnings));
        Assert.Contains(
            "unable maintain 90 knots: cannot accept during Takeoff-H",
            Assert.Single(warnings, w => w.Contains("CTOPP, SPD 90", StringComparison.Ordinal)),
            StringComparison.Ordinal
        );
        Assert.True(ac.IsOnGround);
        Assert.IsType<HoldingShortPhase>(ac.Phases!.CurrentPhase);
    }

    /// <summary>
    /// A direct folded into a CTOPP keeps the programmed-fix check on the fixes typed; a forced one skips it, and so does any with
    /// the check off.
    /// </summary>
    [Theory]
    [InlineData("CTOPP, DCT ALTAM", true, false)]
    [InlineData("CTOPP, TLDCT ALTAM", true, false)]
    [InlineData("CTOPP, TRDCT SUNOL ALTAM", true, false)]
    [InlineData("CTOPP, DCTF ALTAM", true, true)]
    [InlineData("CTOPP, DCT SUNOL", true, true)]
    [InlineData("CTOPP, DCT ALTAM", false, true)]
    public void CtoppCommaDirect_ChecksTheTypedFixesAreProgrammed(string text, bool validate, bool accepted)
    {
        AircraftState ac = HelicopterAtOak();
        ac.FlightPlan.Route = "SUNOL MOD";
        SimulationEngine engine = Engine(ac);
        engine.Scenario!.ValidateDctFixes = validate;

        CommandResult result = Send(engine, ac, text);

        Assert.Equal(accepted, result.Success);
        if (!accepted)
        {
            Assert.Equal("Fix ALTAM not programmed — use DCTF to override", result.Message);
            Assert.True(ac.IsOnGround);
            Assert.IsType<HoldingShortPhase>(ac.Phases!.CurrentPhase);
        }
    }

    /// <summary>The answer and the readback name the fix typed; the filed route behind it is still flown.</summary>
    [Fact]
    public void CtoppCommaDirectOnTheFiledRoute_NamesOnlyTheTypedFix()
    {
        AircraftState ac = HelicopterAtOak();
        ac.FlightPlan.Route = "SUNOL MOD";
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTOPP, DCT SUNOL");

        Assert.Equal("Cleared for takeoff, present position, direct SUNOL", result.Message);
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("CTOPP, DCT SUNOL", ac.FlightPlan.Route);
        string? spoken = Yaat.Sim.Pilot.PilotResponder.BuildReadback(parsed.Value!, ac, ActiveRunways.Empty)?.Tts;
        _output.WriteLine(spoken ?? "(none)");
        Assert.DoesNotContain("Modesto", spoken, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("then direct", spoken, StringComparison.Ordinal);
        AssertFliesToSunol(engine, ac, ["SUNOL", "MOD"]);
    }

    /// <summary>Several typed fixes are spoken as a direct's are: "direct SUNOL, then direct ALTAM".</summary>
    [Fact]
    public void CtoppCommaMultiFixDirect_IsSpokenAsASequence()
    {
        AircraftState ac = HelicopterAtOak();
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("CTOPP, DCT SUNOL ALTAM, CM 030", ac.FlightPlan.Route);

        string? spoken = Yaat.Sim.Pilot.PilotResponder.BuildReadback(parsed.Value!, ac, ActiveRunways.Empty)?.Tts;

        _output.WriteLine(spoken ?? "(none)");
        Assert.Contains("direct sunol, then direct altam, climb and maintain three thousand", spoken, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The acceptance of a deferred CTOPP describes the clearance it will give, not a hover beside a direct.</summary>
    [Theory]
    [InlineData("WAIT 10 CTOPP, DCTF SUNOL", "Will execute in 10s: ", "Cleared for takeoff, present position, direct SUNOL")]
    [InlineData("WAIT 10; CTOPP, TR 340", "Will execute in 10s: ", "Cleared for takeoff, present position, turn right heading 340")]
    [InlineData("BEHIND CTOPP2 TAXI B; CTOPP, DCTF SUNOL", "After CTOPP2 passes: ", " ; then Cleared for takeoff, present position, direct SUNOL")]
    public void DeferredCtoppCommaDirect_IsAcceptedAsTheFoldedClearance(string text, string starts, string ends)
    {
        AircraftState ac = HelicopterAtOak();
        SimulationEngine engine = Engine(ac);
        engine.World.AddAircraft(HoldingShortOak28R("CTOPP2"));

        CommandResult result = Send(engine, ac, text);

        Assert.True(result.Success, result.Message);
        Assert.StartsWith(starts, result.Message, StringComparison.Ordinal);
        Assert.EndsWith(ends, result.Message, StringComparison.Ordinal);
    }
}
