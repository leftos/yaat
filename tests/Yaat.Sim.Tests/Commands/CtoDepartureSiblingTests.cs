using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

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

    /// <summary>A B738 IFR departure holding short of OAK 28R, nothing filed beyond its destination.</summary>
    private static AircraftState HoldingShortOak28R(string callsign)
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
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
            Phases = new PhaseList(),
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
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO, DCTF SUNOL");

        Assert.True(result.Success, result.Message);
        CommandBlock queued = Assert.Single(ac.Queue.Blocks);
        Assert.Contains(queued.ParsedCommands ?? [], cmd => cmd is ForceDirectToCommand);
        Assert.False(queued.IsApplied);

        for (int t = 0; (t < 240) && !queued.IsApplied; t++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine(
            $"fired={queued.IsApplied} alt={ac.Altitude:F0} route [{string.Join(" ", ac.Targets.NavigationRoute.Select(n => n.Name))}]"
        );
        Assert.True(queued.IsApplied, "the queued DCTF never fired");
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
        Assert.Equal("unable fly heading 270: the takeoff clearance already assigns heading 250", result.Message);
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
    [InlineData("CTO OC, DCT SUNOL", "unable proceed direct SUNOL: the takeoff clearance already assigns on course")]
    [InlineData("CTO DCT SUNOL, TL 090", "unable turn left heading 090: the takeoff clearance already assigns direct SUNOL")]
    [InlineData("CTO MRT, FH 270", "unable fly heading 270: the takeoff clearance already assigns right closed traffic")]
    [InlineData("CTO MLT, DCT SUNOL", "unable proceed direct SUNOL: the takeoff clearance already assigns left closed traffic")]
    [InlineData("CTO 250 050, CM 070", "unable climb and maintain 7,000: the takeoff clearance already assigns maintain 5,000")]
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
    /// "CTO, FH E": the clearance cannot carry a cardinal heading (read back "proceeding eastbound"), so the sibling is not
    /// folded but judged at the hold short's gate, which refuses the whole transmission.
    /// </summary>
    [Fact]
    public void CtoCommaCardinalHeading_FromTheHoldShort_RefusesWhole()
    {
        AircraftState ac = Fixture("HoldingShort");
        SimulationEngine engine = Engine(ac);

        CommandResult result = Send(engine, ac, "CTO, FH E");

        Assert.False(result.Success, result.Message);
        Assert.StartsWith("unable proceed east", result.Message, StringComparison.Ordinal);
        Assert.IsType<HoldingShortPhase>(ac.Phases!.CurrentPhase);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is LineUpPhase or TakeoffPhase);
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
        Assert.StartsWith("unable proceed direct SUNOL", result.Message, StringComparison.Ordinal);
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
    }
}
