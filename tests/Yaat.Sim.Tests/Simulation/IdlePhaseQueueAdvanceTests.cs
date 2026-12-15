using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Issue #407: untriggered blocks queued behind a phase-installing ground command stranded
/// forever. <c>PUSH; SQ; SQNORM; TAXI B5 HS B</c> was accepted, the pushback completed into
/// HoldingAfterPushbackPhase — which never completes on its own — and the queued SQ/SQNORM/TAXI
/// never dispatched, because FlightPhysics.UpdateCommandQueue never advances untriggered blocks
/// while any phase is active. The fix: phases that idle awaiting a controller command
/// (<see cref="Phase.IsIdleAwaitingCommands"/>) let the queue advance untriggered blocks in
/// strict `;` order.
/// </summary>
public class IdlePhaseQueueAdvanceTests
{
    // FDX440's parking position from the issue-407 bundle (OAK north cargo ramp);
    // PUSH backs it out onto the ramp and TAXI B3 HS B resolves from there.
    private const double SpawnLat = 37.7184;
    private const double SpawnLon = -122.2187;
    private const double SpawnHeading = 297;

    private readonly ITestOutputHelper _output;

    public IdlePhaseQueueAdvanceTests(ITestOutputHelper output)
    {
        _output = output;
        // Pin singletons before any [Fact] body runs (parallel-class race guard).
        TestVnasData.EnsureInitialized();
    }

    private SimulationEngine? BuildEngine()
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
            },
        };
        engine.World.GroundLayout = layout;
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        return engine;
    }

    private static AircraftState AddParked(SimulationEngine engine, string callsign = "FDX440")
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B763",
            Position = new LatLon(SpawnLat, SpawnLon),
            TrueHeading = new TrueHeading(SpawnHeading),
            Altitude = 9,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "MEM" },
            Transponder = new AircraftTransponder
            {
                AssignedCode = 4611,
                Code = 7654,
                Mode = "Standby",
            },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new AtParkingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        engine.World.AddAircraft(ac);
        return ac;
    }

    private static void TickUntil(SimulationEngine engine, int maxSeconds, System.Func<bool> done)
    {
        for (int t = 0; (t < maxSeconds) && !done(); t++)
        {
            engine.TickOneSecond();
        }
    }

    private void DumpQueue(AircraftState ac)
    {
        _output.WriteLine(
            $"phase={ac.Phases?.CurrentPhase?.GetType().Name ?? "null"} "
                + $"queue=[{string.Join(", ", ac.Queue.Blocks.Select(b => $"{b.Description}(applied={b.IsApplied})"))}]"
        );
    }

    /// <summary>
    /// The exact issue-407 sequence: PUSH applies immediately; SQ, SQNORM, and TAXI must fire
    /// once the pushback settles into HoldingAfterPushbackPhase (which never self-completes).
    /// </summary>
    [Fact]
    public void PushThenSqSqnormTaxi_FiresAfterPushback()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; SQ; SQNORM; TAXI B3 HS B");
        Assert.True(result.Success, result.Message);
        Assert.IsType<PushbackPhase>(ac.Phases?.CurrentPhase);

        // The pushback runs ~25-30 s; give the queue a generous window.
        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is TaxiingPhase);
        DumpQueue(ac);

        Assert.Equal(4611u, ac.Transponder.Code);
        Assert.Equal("C", ac.Transponder.Mode);
        Assert.True(
            ac.Phases?.CurrentPhase is TaxiingPhase or HoldingShortPhase,
            $"Queued TAXI never fired after pushback; phase={ac.Phases?.CurrentPhase?.GetType().Name ?? "null"}"
        );
        Assert.NotNull(ac.Ground.AssignedTaxiRoute);
        Assert.All(ac.Queue.Blocks, b => Assert.True(b.IsApplied, $"block '{b.Description}' never applied"));
    }

    /// <summary>
    /// A queued block the idle phase rejects (FH 270 while holding after pushback) must stay
    /// queued — visible, unapplied, and without per-tick warning spam — not be force-applied
    /// or dropped.
    /// </summary>
    [Fact]
    public void RejectedBlock_StaysQueued_NoSpam()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; FH 270");
        Assert.True(result.Success, result.Message);

        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        int warningsAtIdle = ac.PendingWarnings.Count;

        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
        }

        DumpQueue(ac);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("FH", System.StringComparison.Ordinal));
        Assert.Equal(0, ac.IndicatedAirspeed);
        Assert.True(
            ac.PendingWarnings.Count <= warningsAtIdle + 1,
            $"Rejected queued block generated warning spam: {ac.PendingWarnings.Count - warningsAtIdle} new warnings in 10 s"
        );
    }

    /// <summary>
    /// Keep-green pin of the transparent family: RFIS and RTIS sit in the broad CommandDescriber.IsPhaseTransparent list
    /// the idle pre-check already skips, so a queued block holding one advances once the aircraft idles after pushback,
    /// exactly as the same command dispatched directly applies.
    /// </summary>
    [Theory]
    [InlineData("RFIS")]
    [InlineData("RTIS")]
    public void PushThenTransparentReport_AdvancesAfterPushback(string command)
    {
        ParseResult<ParsedCommand> parse = CommandParser.Parse(command);
        Assert.True(parse.IsSuccess, parse.Reason);

        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult result = engine.SendCommand(ac.Callsign, $"PUSH; {command}");
        Assert.True(result.Success, result.Message);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains(command, System.StringComparison.Ordinal));

        // The idle phase and the queued apply land in the same sub-tick (PhaseRunner.Tick in PreTick installs the
        // hold, then FlightPhysics.Update applies the block), so the block is already applied when the phase is first
        // observable here; the after-dispatch Contains above is what pins that it was neither applied early nor lost.
        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        int warningsAtIdle = ac.PendingWarnings.Count;

        TickUntil(engine, 120, () => ac.Queue.Blocks.All(b => b.IsApplied));

        DumpQueue(ac);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.All(ac.Queue.Blocks, b => Assert.True(b.IsApplied, $"block '{b.Description}' never applied"));
        Assert.True(
            ac.PendingWarnings.Count <= warningsAtIdle + 1,
            $"Queued {command} generated warning spam: {ac.PendingWarnings.Count - warningsAtIdle} new warnings"
        );
    }

    /// <summary>
    /// A WARP is a sim-control bypass the dispatcher's phase gate never consults: dispatched directly it applies in
    /// any phase. Queued behind PUSH it was judged by the idle phase instead (HoldingAfterPushbackPhase rejects it) and
    /// waited forever, although nothing was there for the gate to protect.
    /// </summary>
    [Fact]
    public void PushThenWarp_AppliesAfterPushback()
    {
        ParseResult<ParsedCommand> parse = CommandParser.Parse("WARP SUNOL");
        Assert.True(parse.IsSuccess, parse.Reason);

        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; WARP SUNOL");
        Assert.True(result.Success, result.Message);

        // The WARP queues behind the push instead of applying at dispatch.
        Assert.IsType<PushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("WARP", System.StringComparison.Ordinal));
        int warningsAtDispatch = ac.PendingWarnings.Count;

        // A few seconds into the tow the WARP is still waiting its turn, not swallowed by the pushback phase.
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<PushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("WARP", System.StringComparison.Ordinal));

        // The pushback runs ~25-30 s; once the aircraft idles the pre-check must let the WARP through. The idle phase
        // and that apply share one sub-tick, so the phase is never observable with the block still unapplied.
        TickUntil(engine, 90, () => ac.Queue.Blocks.All(b => b.IsApplied));

        DumpQueue(ac);
        Assert.All(ac.Queue.Blocks, b => Assert.True(b.IsApplied, $"block '{b.Description}' never applied"));
        // The apply itself cleared the phase list: proof the WARP's handler ran, not an idle-phase accept.
        Assert.Null(ac.Phases?.CurrentPhase);
        Assert.True(
            ac.PendingWarnings.Count <= warningsAtDispatch + 1,
            $"Queued WARP generated warning spam: {ac.PendingWarnings.Count - warningsAtDispatch} new warnings"
        );
    }

    /// <summary>
    /// Untriggered blocks must not advance while a moving (non-idle) phase is current: a HOLD
    /// queued behind TAXI stays unapplied while the aircraft is mid-route in TaxiingPhase.
    /// </summary>
    [Fact]
    public void UntriggeredBlock_DoesNotFire_WhileTaxiingMidRoute()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; TAXI B3 HS B; HOLD");
        Assert.True(result.Success, result.Message);

        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is TaxiingPhase);
        Assert.IsType<TaxiingPhase>(ac.Phases?.CurrentPhase);

        // A couple of seconds into the taxi the aircraft is mid-route and moving;
        // the queued HOLD must not have fired.
        engine.TickOneSecond();
        engine.TickOneSecond();
        DumpQueue(ac);
        Assert.IsType<TaxiingPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Ground.Hold);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("HOLD", System.StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// An untriggered WAIT block counts down while idling before firing its payload:
    /// <c>PUSH; WAIT 15 TAXI ...</c> must not start taxiing the instant the pushback ends.
    /// </summary>
    [Fact]
    public void IdleWaitBlock_CountsDown()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; WAIT 15 TAXI B3 HS B");
        Assert.True(result.Success, result.Message);

        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);

        // Well inside the 15 s wait the TAXI must not have fired.
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        DumpQueue(ac);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);

        // After the wait elapses the TAXI fires.
        TickUntil(engine, 30, () => ac.Phases?.CurrentPhase is TaxiingPhase);
        DumpQueue(ac);
        Assert.True(
            ac.Phases?.CurrentPhase is TaxiingPhase or HoldingShortPhase,
            $"Queued WAIT 15 TAXI never fired; phase={ac.Phases?.CurrentPhase?.GetType().Name ?? "null"}"
        );
    }

    /// <summary>
    /// The `;` frontier: an untriggered block behind an unfired triggered block must not
    /// leapfrog it, even while the aircraft idles.
    /// </summary>
    [Fact]
    public void UntriggeredBlock_BehindUnmetTrigger_DoesNotLeapfrog()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        // LV 500 can never fire on a parked aircraft (it never leaves ~9 ft), so the trailing
        // TAXI must stay queued behind it indefinitely.
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; LV 5 SQ; TAXI B3 HS B");
        Assert.True(result.Success, result.Message);

        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);

        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
        }

        DumpQueue(ac);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("TAXI", System.StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Issue #475: a `,` block whose taxi clears the idle phase carried a sibling the idle phase rejects on its own
    /// (HS while holding after pushback). The idle advance judged every command of the block against
    /// HoldingAfterPushbackPhase, so the block never applied; dispatched directly the same block taxis, because the
    /// taxi clears the phase and the hold-short is judged by the TaxiingPhase it installs.
    /// </summary>
    [Theory]
    [InlineData("SQ; SQNORM; PUSH; TAXIAUTO 30, HS B")]
    [InlineData("SQ; SQNORM; PUSH; TAXI B3, HS B")]
    public void TaxiWithParallelHoldShort_FiresAfterPushback(string command)
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult result = engine.SendCommand(ac.Callsign, command);
        Assert.True(result.Success, result.Message);
        Assert.IsType<PushbackPhase>(ac.Phases?.CurrentPhase);

        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is TaxiingPhase);
        DumpQueue(ac);

        Assert.True(
            ac.Phases?.CurrentPhase is TaxiingPhase or HoldingShortPhase,
            $"Queued taxi never fired after pushback; phase={ac.Phases?.CurrentPhase?.GetType().Name ?? "null"}"
        );
        Assert.NotNull(ac.Ground.AssignedTaxiRoute);
        Assert.Contains(ac.Ground.AssignedTaxiRoute.HoldShortPoints, h => (h.TargetName == "B") && (h.Reason == HoldShortReason.ExplicitHoldShort));
        Assert.All(ac.Queue.Blocks, b => Assert.True(b.IsApplied, $"block '{b.Description}' never applied"));
    }

    /// <summary>
    /// A queued <c>HS B, TAXIAUTO 30</c> fired at the post-pushback hold is refused there with the instructor hint: the hold
    /// short would read back on no route and be overtaken by a route without B, so the block is dropped as any refused fired
    /// block is and no taxi is built (YAAT-3710).
    /// </summary>
    [Fact]
    public void HoldShortAheadOfTaxi_FiredFromThePostPushbackHold_IsRefusedWithTheHint()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH; HS B, TAXIAUTO 30");
        Assert.True(push.Success, push.Message);

        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
        }

        DumpQueue(ac);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
        Assert.Contains(warnings, w => w.Contains("Give HS after the taxi route", StringComparison.Ordinal));
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
    }

    /// <summary>
    /// A queued <c>HS B; TAXIAUTO 30</c> in one transmission: the lone HS block is refused at fire time with the hint and the
    /// route block behind it discarded, so no taxi is ever driven on a route without B.
    /// </summary>
    [Fact]
    public void HoldShortInItsOwnBlockAheadOfTaxi_FiredFromThePostPushbackHold_IsRefusedWithTheHint()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH; HS B; TAXIAUTO 30");
        Assert.True(push.Success, push.Message);

        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
        }

        DumpQueue(ac);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
        Assert.Contains(warnings, w => w.Contains("Give HS after the taxi route", StringComparison.Ordinal));
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
    }

    /// <summary>
    /// A typed <c>PUSH, HS B, TAXIAUTO 30</c> at the post-pushback hold gets the HS hint, not the no-route refusal: the block's
    /// start phase is the hold, before its PUSH driver clears it.
    /// </summary>
    [Fact]
    public void PushWithHoldShortAndTaxi_FromThePostPushbackHold_GetsTheHoldShortHint()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = PushedBack(engine);

        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH, HS B, TAXIAUTO 30");

        Assert.False(result.Success, $"PUSH, HS B, TAXIAUTO 30 was accepted: {result.Message}");
        Assert.True(result.IsOperatorGuidance, "the refusal must be instructor guidance, not a pilot unable");
        Assert.Contains("Give HS after the taxi route", result.Message ?? "", StringComparison.Ordinal);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
    }

    /// <summary>
    /// A block whose idle-rejected command precedes the phase-clearing one fires when the push ends and is refused whole, as
    /// the same line typed at that moment is: one warning names the refused command, nothing applies, and the rest of the
    /// transmission is discarded. The aircraft holds after the push.
    /// </summary>
    [Theory]
    [InlineData("PUSH; CROSS 28R, TAXIAUTO 30", "CROSS 28R")]
    [InlineData("PUSH; FH 270, TAXI B3", "FH 270")]
    [InlineData("PUSH; FH 270, TAXI B3; SQ", "FH 270")]
    public void IdleRejectedLeadingCommand_RefusesTheBlockWhole(string text, string refused)
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        CommandResult result = engine.SendCommand(ac.Callsign, text);
        Assert.True(result.Success, result.Message);

        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);

        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
        }

        DumpQueue(ac);
        _output.WriteLine($"warnings: {string.Join(" | ", warnings)}");
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
        Assert.Contains(refused, Assert.Single(warnings), System.StringComparison.Ordinal);
    }

    /// <summary>
    /// The other order, "PUSH; TAXI B3, FH 270": the taxi clears the hold, so the block fires, and the heading the taxi refuses
    /// refuses it whole.
    /// </summary>
    [Fact]
    public void IdleClearingLeadingCommand_WithARejectedOneBehind_RefusesTheBlockWhole()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        Assert.True(engine.SendCommand(ac.Callsign, "PUSH; TAXI B3, FH 270").Success);
        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        TickUntil(engine, 10, () => false);

        DumpQueue(ac);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
    }

    /// <summary>
    /// Lined up and waiting, where only DEL clears the phase, an accepted block still fires: the queued climb applies and the
    /// queued takeoff clearance clears the aircraft.
    /// </summary>
    [Fact]
    public void LinedUpAndWaiting_FiresAQueuedClimbAndTakeoffClearance()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = LinedUpAircraft.AtOak28R("N1LUAW");
        engine.World.AddAircraft(ac);
        CommandResult result = engine.SendCommand(ac.Callsign, "SQ; CM 050; CTO");
        Assert.True(result.Success, result.Message);
        TickUntil(engine, 5, () => false);

        DumpQueue(ac);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
        Assert.False(ac.Phases?.CurrentPhase is LinedUpAndWaitingPhase { HasTakeoffClearance: false }, "the queued CTO never fired");
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
    }

    /// <summary>
    /// Issue #475 ("lost HS B"): <c>TAXIAUTO 30; HS B</c> left its <c>HS B</c> block queued behind the taxi; the
    /// controller's later single-block <c>TAXIAUTO 30, HS B</c> was handled by the taxiing phase and never cleared
    /// it, so the stale block outlived the clearance that replaced it and was reported lost long after. A fresh taxi
    /// clearance supersedes it, and since the new clearance carries the same hold-short it is not reported lost.
    /// </summary>
    [Fact]
    public void FreshTaxiClearanceWhileTaxiing_SupersedesTheEarlierClearancesQueuedHoldShort()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = TaxiWithQueuedChain(engine, "TAXIAUTO 30; HS B");
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description == "HS B"));

        CommandResult result = engine.SendCommand(ac.Callsign, "TAXIAUTO 30, HS B");
        Assert.True(result.Success, result.Message);
        DumpQueue(ac);

        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("lost:", System.StringComparison.Ordinal));
    }

    /// <summary>
    /// The other half of the #475 ruling: an amendment to the taxi in progress (<c>HOLD</c>, then <c>RES</c>) is not
    /// a fresh clearance, so the chain queued behind the taxi stays in place.
    /// </summary>
    [Fact]
    public void AmendmentWhileTaxiing_KeepsTheQueuedChain()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = TaxiWithQueuedChain(engine, "TAXIAUTO 30; HS B");

        CommandResult hold = engine.SendCommand(ac.Callsign, "HOLD");
        Assert.True(hold.Success, hold.Message);
        DumpQueue(ac);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description == "HS B"));

        CommandResult resume = engine.SendCommand(ac.Callsign, "RES");
        Assert.True(resume.Success, resume.Message);
        DumpQueue(ac);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description == "HS B"));
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("lost:", System.StringComparison.Ordinal));
    }

    /// <summary>
    /// A queued block whose every command the incoming compound carries again is re-issued, not lost; a queued block
    /// the incoming compound does not repeat is still reported. The incoming <c>TAXIAUTO 30, HS B; SQ</c> repeats the
    /// stale <c>HS B</c> inside a block of its own (so no whole-block description matches it) and drops the
    /// <c>HOLD</c>.
    /// </summary>
    [Fact]
    public void FreshTaxiClearanceWhileTaxiing_ReportsOnlyTheQueuedBlocksItDoesNotReissueAsLost()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = TaxiWithQueuedChain(engine, "TAXIAUTO 30; HS B; HOLD");
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult result = engine.SendCommand(ac.Callsign, "TAXIAUTO 30, HS B; SQ");
        Assert.True(result.Success, result.Message);
        DumpQueue(ac);

        string warning = Assert.Single(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
        _output.WriteLine(warning);
        Assert.EndsWith("(lost: HOLD)", warning, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// A heading-only <c>PUSH FACE</c> during the push-off amends the push in progress rather than issuing a fresh
    /// clearance, so the taxi queued behind the push keeps its place and nothing is reported lost.
    /// </summary>
    [Fact]
    public void PushFacingAmendmentDuringPushOff_KeepsTheQueuedTaxi()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH FACE N; TAXIAUTO 30");
        Assert.True(push.Success, push.Message);
        engine.TickOneSecond();
        engine.TickOneSecond();
        Assert.IsType<PushbackPhase>(ac.Phases?.CurrentPhase);
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult amend = engine.SendCommand(ac.Callsign, "PUSH FACE S");
        _output.WriteLine($"amend: success={amend.Success} msg={amend.Message}");
        Assert.True(amend.Success, amend.Message);
        DumpQueue(ac);

        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description == "TAXIAUTO 30"));
        Assert.DoesNotContain(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
    }

    /// <summary>
    /// A fresh taxi clearance cancels a pending give-way deferral that carries an earlier taxi clearance, names it in
    /// the lost warning, and the aircraft keeps the fresh route once the give-way would have been met.
    /// </summary>
    [Fact]
    public void FreshTaxiClearance_CancelsAPendingGiveWayTaxi()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = PushedBack(engine);
        AddParked(engine, "UAL1");
        CommandResult giveWay = engine.SendCommand(ac.Callsign, "GIVEWAY UAL1 TAXI B3 HS B");
        Assert.True(giveWay.Success, giveWay.Message);
        Assert.Single(ac.DeferredDispatches);
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI B3 B");
        Assert.True(taxi.Success, taxi.Message);
        DumpQueue(ac);

        Assert.Empty(ac.DeferredDispatches);
        string warning = Assert.Single(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
        _output.WriteLine(warning);
        Assert.Contains("UAL1", warning, System.StringComparison.Ordinal);

        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
        }

        Assert.NotNull(ac.Ground.AssignedTaxiRoute);
        Assert.DoesNotContain(
            ac.Ground.AssignedTaxiRoute.HoldShortPoints,
            h => (h.TargetName == "B") && (h.Reason == HoldShortReason.ExplicitHoldShort)
        );
    }

    /// <summary>A pending WAIT whose payload has no ground axis (a frequency change) survives a fresh taxi clearance.</summary>
    [Fact]
    public void FreshTaxiClearance_KeepsAPendingWaitWithNoGroundAxis()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = PushedBack(engine);
        CommandResult wait = engine.SendCommand(ac.Callsign, "WAIT 60 CT");
        Assert.True(wait.Success, wait.Message);
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI B3 HS B");
        Assert.True(taxi.Success, taxi.Message);

        DeferredDispatch kept = Assert.Single(ac.DeferredDispatches);
        Assert.IsType<ContactCommand>(Assert.Single(Assert.Single(kept.Payload.Blocks).Commands));
        Assert.DoesNotContain(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
    }

    /// <summary>
    /// A pilot-reaction delay is never cancelled, even one carrying a taxi clearance, so commands issued in a row still
    /// fire in order.
    /// </summary>
    [Fact]
    public void FreshTaxiClearance_KeepsAPendingReactionDelay()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = PushedBack(engine);
        DeferredDispatch reaction = new(5, ParseCompound("TAXI B3 HS B")) { SourceText = "TAXI B3 HS B", IsReactionDelay = true };
        ac.DeferredDispatches.Add(reaction);

        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI B3 B");
        Assert.True(taxi.Success, taxi.Message);

        Assert.Same(reaction, Assert.Single(ac.DeferredDispatches));
    }

    /// <summary>
    /// The JAL57 shape: a scenario-scripted <c>WAIT 30 TAXI M4 M1</c> expired during the pushback and is held until the
    /// push completes. A fresh taxi clearance issued meanwhile cancels it, so it can no longer fire over that clearance.
    /// </summary>
    [Fact]
    public void FreshTaxiClearanceDuringPushback_CancelsAnExpiredHeldScriptedTaxi()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH");
        Assert.True(push.Success, push.Message);
        engine.TickOneSecond();
        var scripted = new DeferredDispatch(0.5, ParseCompound("TAXI M4 M1")) { SourceText = "WAIT 30 TAXI M4 M1", IsScenarioScripted = true };
        ac.DeferredDispatches.Add(scripted);
        engine.TickOneSecond();
        engine.TickOneSecond();
        Assert.IsType<PushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Same(scripted, Assert.Single(ac.DeferredDispatches));
        Assert.True(scripted.RemainingSeconds < 0, $"the scripted taxi has not expired: {scripted.RemainingSeconds}");
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI B3 HS B");
        Assert.True(taxi.Success, taxi.Message);
        DumpQueue(ac);

        Assert.Empty(ac.DeferredDispatches);
        string warning = Assert.Single(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
        _output.WriteLine(warning);
        Assert.Contains("TAXI M4 M1", warning, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// A conditional block in the incoming compound does not re-issue an unconditional queued block: the queued
    /// <c>HS C</c> is dropped by <c>TAXIAUTO 30; AT B HS C</c>, which holds short of C only once on B, so it is lost.
    /// </summary>
    [Fact]
    public void ConditionalReissueInTheIncomingCompound_StillReportsTheUnconditionalBlockLost()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = TaxiWithQueuedChain(engine, "TAXIAUTO 30; HS C");
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult result = engine.SendCommand(ac.Callsign, "TAXIAUTO 30; AT B HS C");
        Assert.True(result.Success, result.Message);
        DumpQueue(ac);

        string warning = Assert.Single(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
        _output.WriteLine(warning);
        Assert.EndsWith("(lost: HS C)", warning, System.StringComparison.Ordinal);
    }

    /// <summary>A plain fresh <c>TAXI</c> from the post-pushback hold supersedes the chain still queued there.</summary>
    [Fact]
    public void FreshPlainTaxi_SupersedesTheQueuedChain()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = PushedBackWithHeldChain(engine);
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI B3 HS B");
        Assert.True(taxi.Success, taxi.Message);
        DumpQueue(ac);

        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
        Assert.Single(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
    }

    /// <summary>A fresh <c>PUSH</c> from the post-pushback hold supersedes the chain still queued there.</summary>
    [Fact]
    public void FreshPushFromHoldingAfterPushback_SupersedesTheQueuedChain()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = PushedBackWithHeldChain(engine);
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH");
        _output.WriteLine($"push: success={push.Success} msg={push.Message}");
        Assert.True(push.Success, push.Message);
        DumpQueue(ac);

        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
        Assert.Single(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
    }

    /// <summary>A fresh <c>PUSH</c> from the stand supersedes a ground chain queued there behind a taxiway trigger.</summary>
    [Fact]
    public void FreshPushFromParking_SupersedesTheQueuedChain()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult chain = engine.SendCommand(ac.Callsign, "AT B HS C; HOLD");
        Assert.True(chain.Success, chain.Message);
        DumpQueue(ac);
        Assert.IsType<AtParkingPhase>(ac.Phases?.CurrentPhase);
        Assert.Equal(2, ac.Queue.Blocks.Count(b => !b.IsApplied));
        int warningsBefore = ac.PendingWarnings.Count;

        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH");
        Assert.True(push.Success, push.Message);
        DumpQueue(ac);

        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
        Assert.Single(ac.PendingWarnings.Skip(warningsBefore), w => w.Contains("lost:", System.StringComparison.Ordinal));
    }

    private static CompoundCommand ParseCompound(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        return parsed.Value! with { SourceText = text };
    }

    /// <summary>Pushes <see cref="AddParked"/>'s aircraft back and ticks it into the idle post-pushback hold.</summary>
    private static AircraftState PushedBack(SimulationEngine engine)
    {
        AircraftState ac = AddParked(engine);
        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH");
        Assert.True(push.Success, push.Message);
        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        return ac;
    }

    /// <summary>
    /// Pushes back with <c>CROSS 28R; TAXIAUTO 30</c> chained behind the push: the post-pushback hold rejects the crossing
    /// clearance and nothing in its block clears the hold, so the chain stays queued there.
    /// </summary>
    private static AircraftState PushedBackWithHeldChain(SimulationEngine engine)
    {
        AircraftState ac = AddParked(engine);
        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH; CROSS 28R; TAXIAUTO 30");
        Assert.True(push.Success, push.Message);
        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied);
        return ac;
    }

    /// <summary>
    /// Pushes <see cref="AddParked"/>'s aircraft back, then issues <paramref name="chain"/> from the idle
    /// post-pushback hold and ticks it two seconds into the taxi, leaving the chain's later blocks queued behind it.
    /// </summary>
    private AircraftState TaxiWithQueuedChain(SimulationEngine engine, string chain)
    {
        AircraftState ac = PushedBack(engine);

        CommandResult taxi = engine.SendCommand(ac.Callsign, chain);
        Assert.True(taxi.Success, taxi.Message);
        engine.TickOneSecond();
        engine.TickOneSecond();
        DumpQueue(ac);
        Assert.IsType<TaxiingPhase>(ac.Phases?.CurrentPhase);
        return ac;
    }

    /// <summary>
    /// A squawk chained behind a taxi clearance fires at the hold-short even though an earlier transmission's climb, armed
    /// for after departure, still waits on its trigger: the two transmissions advance on their own.
    /// </summary>
    [Fact]
    public void ChainedSquawk_NotHeldBehindUnmetSurvivor()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParked(engine);
        CommandResult push = engine.SendCommand(ac.Callsign, "PUSH");
        Assert.True(push.Success, push.Message);
        TickUntil(engine, 90, () => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);

        CommandResult climb = engine.SendCommand(ac.Callsign, "AT 5000 CM 7000");
        Assert.True(climb.Success, climb.Message);
        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI B3 HS B; SQ 1234");
        Assert.True(taxi.Success, taxi.Message);

        TickUntil(engine, 400, () => ac.Phases?.CurrentPhase is HoldingShortPhase);
        Assert.IsType<HoldingShortPhase>(ac.Phases?.CurrentPhase);
        TickUntil(engine, 10, () => ac.Transponder.Code == 1234u);

        DumpQueue(ac);
        Assert.Equal(1234u, ac.Transponder.Code);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.ParsedCommands?.Any(c => c is ClimbMaintainCommand) == true));
    }
}
