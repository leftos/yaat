using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Chain-robustness suite: per-path coverage for how a `;`-sequenced compound advances —
/// completion of the current block, and abort of the remainder when a block fails at fire time.
/// See docs/command-chaining.md for the contract.
/// </summary>
public class ChainAbortAndCompletionTests
{
    // OAK north cargo ramp spawn (same siting as IdlePhaseQueueAdvanceTests).
    private const double SpawnLat = 37.7184;
    private const double SpawnLon = -122.2187;
    private const double SpawnHeading = 297;

    private readonly ITestOutputHelper _output;

    /// <summary>
    /// Warnings drained from PendingWarnings each tick (via SimulationEngine.WarningEmitted) —
    /// PendingWarnings itself is emptied by the post-physics drain, so asserting on it races.
    /// </summary>
    private readonly List<string> _warnings = [];

    public ChainAbortAndCompletionTests(ITestOutputHelper output)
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
        engine.WarningEmitted += (_, warning) => _warnings.Add(warning);
        return engine;
    }

    /// <summary>A grounded aircraft with no phase — chain advancement runs in the free (regime A) path.</summary>
    private static AircraftState AddGroundedPhaseless(SimulationEngine engine, string callsign)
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
        };
        engine.World.AddAircraft(ac);
        return ac;
    }

    private void DumpQueue(AircraftState ac)
    {
        _output.WriteLine(
            $"phase={ac.Phases?.CurrentPhase?.GetType().Name ?? "null"} "
                + $"tgtAlt={ac.Targets.TargetAltitude?.ToString(CultureInfo.InvariantCulture) ?? "null"} "
                + $"queue=[{string.Join(", ", ac.Queue.Blocks.Select(b => $"{b.Description}(applied={b.IsApplied})"))}]"
        );
    }

    /// <summary>
    /// A pre-issued climb on a grounded, phase-less aircraft must not stall the chain:
    /// UpdateAltitude skips altitude resolution while on the ground, so the Altitude tracked
    /// command can only complete via the on-ground escape in UpdateBlockCompletion.
    /// </summary>
    [Fact]
    public void GroundedAltitudeCommand_DoesNotStallChain()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddGroundedPhaseless(engine, "CHN101");
        CommandResult result = engine.SendCommand(ac.Callsign, "CM 5000; SQ");
        Assert.True(result.Success, result.Message);

        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        DumpQueue(ac);
        Assert.Equal(4611u, ac.Transponder.Code);
        Assert.All(ac.Queue.Blocks, b => Assert.True(b.IsApplied, $"block '{b.Description}' never applied"));
    }

    /// <summary>
    /// The on-ground completion escape must complete the tracked command only — the climb stays
    /// armed, so the aircraft still climbs to the pre-issued altitude once airborne.
    /// </summary>
    [Fact]
    public void GroundedAltitudeCommand_StaysArmedForDeparture()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddGroundedPhaseless(engine, "CHN102");
        CommandResult result = engine.SendCommand(ac.Callsign, "CM 5000; SQ");
        Assert.True(result.Success, result.Message);

        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        Assert.Equal(5000, ac.Targets.TargetAltitude);

        // Hand-fly it airborne: the armed target must now drive a climb.
        ac.IsOnGround = false;
        ac.Altitude = 1000;
        ac.IndicatedAirspeed = 180;
        for (int t = 0; t < 20; t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(ac.Altitude > 1200, $"Pre-armed climb never engaged after departure; altitude={ac.Altitude:F0}");
    }

    /// <summary>
    /// A climb pre-issued to a departure that sits in a ground phase (lined up and waiting, as every scenario runway
    /// spawn does) must not hold a later, separate chain once airborne. Completion tracking does not run while a phase is
    /// active, so the on-ground escape in UpdateBlockCompletion never completed the climb; airborne, the regime-A cursor
    /// then waited for the whole climb.
    /// </summary>
    [Fact]
    public void GroundedAltitudeCommand_InAGroundPhase_DoesNotHoldALaterChainOnceAirborne()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = LinedUpAircraft.AtOak28R("CHN110");
        engine.World.AddAircraft(ac);
        Assert.True(engine.SendCommand(ac.Callsign, "CM 7000").Success);
        Assert.True(engine.SendCommand(ac.Callsign, "LV 015 FH 329; WAIT 10; DCT SUNOL").Success);
        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(engine.SendCommand(ac.Callsign, "CTO").Success);
        double? altitudeAtDirect = null;
        for (int t = 0; (t < 400) && (altitudeAtDirect is null); t++)
        {
            engine.TickOneSecond();
            if (ac.Targets.NavigationRoute.Any(n => n.Name == "SUNOL"))
            {
                altitudeAtDirect = ac.Altitude;
            }
        }

        DumpQueue(ac);
        Assert.True(
            altitudeAtDirect is < 6000,
            $"DCT SUNOL ran at {altitudeAtDirect?.ToString("F0", CultureInfo.InvariantCulture) ?? "never"} ft: the chain waited for the separate CM "
                + "7000"
        );
        Assert.Equal(7000, ac.Targets.TargetAltitude); // the pre-issued climb is still armed
    }

    // ------------------------------------------------------------------
    // Abort-remainder matrix: a block that FAILS at fire time must discard
    // the rest of its own chain (equal SourceCommandText), warn naming the
    // discarded blocks, and leave blocks from other dispatches untouched.
    // One test per apply path (regime A / triggered lookahead / idle regime C /
    // ground-entity notify / track dispatch / parallel siblings / survivor).
    // ------------------------------------------------------------------

    /// <summary>An airborne, phase-less aircraft near OAK — regime A (free-flying) advancement.</summary>
    private static AircraftState AddAirborne(SimulationEngine engine, string callsign)
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = new LatLon(37.65, -122.30),
            TrueHeading = new TrueHeading(40),
            Altitude = 5000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "MEM" },
            Transponder = new AircraftTransponder
            {
                AssignedCode = 4611,
                Code = 7654,
                Mode = "C",
            },
        };
        engine.World.AddAircraft(ac);
        return ac;
    }

    private static void TickUntil(SimulationEngine engine, int maxSeconds, Func<bool> done)
    {
        for (int t = 0; (t < maxSeconds) && !done(); t++)
        {
            engine.TickOneSecond();
        }
    }

    private static bool ChainSettled(AircraftState ac) => ac.Queue.Blocks.TrueForAll(b => b.IsApplied) || ac.PendingWarnings.Count > 0;

    /// <summary>Regime A: an untriggered mid-chain block that fails at fire time discards the rest of the chain.</summary>
    [Fact]
    public void RegimeA_MidChainFailure_DiscardsRemainder()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "CHN201");
        // TAXI ZZ parses but fails at apply (airborne aircraft, bogus taxiway).
        CommandResult result = engine.SendCommand(ac.Callsign, "CM 5000; TAXI ZZ; SQ");
        Assert.True(result.Success, result.Message);

        TickUntil(engine, 10, () => _warnings.Count > 0);
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
        Assert.Contains(_warnings, w => w.Contains("discarded", StringComparison.OrdinalIgnoreCase) && w.Contains("SQ", StringComparison.Ordinal));
    }

    /// <summary>Triggered lookahead / fix-sequencing: an AT-fix block that fails discards its chain-mates.</summary>
    [Fact]
    public void TriggeredFixFailure_DiscardsRemainder()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "CHN202");
        CommandResult result = engine.SendCommand(ac.Callsign, "DCT OAK; AT OAK TAXI ZZ; SQ");
        Assert.True(result.Success, result.Message);

        // ~5 nm to the OAK VOR at 250 kts — give it a generous window to sequence the fix.
        TickUntil(engine, 240, () => _warnings.Count > 0);
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.True(_warnings.Count > 0, "AT OAK block never fired/failed");
        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
    }

    /// <summary>Regime C: an idle-phase untriggered block that fails discards its chain-mates.</summary>
    [Fact]
    public void IdlePhaseFailure_DiscardsRemainder()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParkedWithPhase(engine, "CHN203");
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; TAXI ZZ; SQ");
        Assert.True(result.Success, result.Message);

        // Pushback runs ~25-30 s; the TAXI ZZ failure lands right after it settles idle.
        TickUntil(engine, 90, () => _warnings.Any(w => w.Contains("ZZ", StringComparison.OrdinalIgnoreCase)));
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
    }

    /// <summary>
    /// YAAT-93: a fired block's later command that the phase its driver installed refuses (FH 270 once TAXI B3 starts the taxi)
    /// refuses the whole block: nothing of it applies, one warning carries the refusal and the rest of the transmission is
    /// discarded.
    /// </summary>
    [Fact]
    public void Queued_LaterCommandRejectedByInstalledPhase_DiscardsRemainder()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParkedWithPhase(engine, "CHN209");
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; TAXI B3, FH 270; SQ");
        Assert.True(result.Success, result.Message);

        // Pushback runs ~25-30 s; the TAXI B3, FH 270 block fires right after it settles idle.
        TickUntil(engine, 90, () => _warnings.Count > 0);
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.Single(_warnings, w => w.Contains("rest of transmission discarded", StringComparison.Ordinal));
        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.IsNotType<TaxiingPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
    }

    /// <summary>
    /// YAAT-93: a refused fired block ("FH 270, SPD 15": no type flies 15 kt) applies nothing — the heading ahead of the
    /// refused speed included — and discards only its own transmission's remainder; a block another transmission queued stays.
    /// </summary>
    [Fact]
    public void Queued_RefusedBlock_LeavesAnotherTransmissionsQueuedBlockAlive()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "CHN210");
        CommandResult r0 = engine.SendCommand(ac.Callsign, "DCT OAK");
        Assert.True(r0.Success, r0.Message);
        // Another transmission: an unreachable-level conditional (the aircraft stays at 5000), so it never fires.
        CommandResult r1 = engine.SendCommand(ac.Callsign, "LV 100 SQ");
        Assert.True(r1.Success, r1.Message);
        CommandResult r2 = engine.SendCommand(ac.Callsign, "AT OAK FH 270, SPD 15; SQ 1234");
        Assert.True(r2.Success, r2.Message);
        MagneticHeading? headingBefore = ac.Targets.AssignedMagneticHeading;

        TickUntil(engine, 240, () => _warnings.Count > 0);
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.Single(_warnings, w => w.Contains("rest of transmission discarded", StringComparison.Ordinal));
        Assert.Equal(headingBefore, ac.Targets.AssignedMagneticHeading);
        Assert.Null(ac.Targets.AssignedSpeed);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("1234", StringComparison.Ordinal));
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
    }

    /// <summary>Ground-entity notify path: an AT-taxiway block that fails discards its chain-mates.</summary>
    [Fact]
    public void GroundEntityTriggerFailure_DiscardsRemainder()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddParkedWithPhase(engine, "CHN204");
        CommandResult result = engine.SendCommand(ac.Callsign, "PUSH; TAXI B3 HS B; AT B3 TAXI ZZ; SQ");
        Assert.True(result.Success, result.Message);

        TickUntil(engine, 180, () => _warnings.Any(w => w.Contains("ZZ", StringComparison.OrdinalIgnoreCase)));
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.True(_warnings.Any(w => w.Contains("ZZ", StringComparison.OrdinalIgnoreCase)), "AT B3 TAXI ZZ never fired/failed");
        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
    }

    /// <summary>
    /// Track path: a triggered handoff that fails at TrackEngine dispatch discards its chain-mates. A typed compound
    /// containing a track verb never reaches the dispatcher whole — the action router (like the live server) splits it
    /// into units that dispatch independently, so the trailing <c>SQ</c> would apply at issue time. The one path that
    /// hands a track verb its chain-mates is a scenario preset, which dispatches straight into <c>DispatchCompound</c>;
    /// this test takes that path.
    /// </summary>
    [Fact]
    public void TrackDispatchFailure_DiscardsRemainder()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "CHN205");
        ParseResult<CompoundCommand> compound = CommandParser.ParseCompound("DCT OAK; AT OAK HO ZZ9; SQ", ac.FlightPlan.Route);
        Assert.True(compound.IsSuccess, compound.Reason);
        DispatchContext presetContext = TestDispatch.Context(
            engine.World.Rng,
            groundLayout: engine.World.GroundLayout,
            findAircraft: engine.FindAircraft,
            listAircraft: () => engine.World.GetSnapshot(),
            isScenarioScripted: true
        );
        CommandResult result = CommandDispatcher.DispatchCompound(compound.Value!, ac, presetContext);
        Assert.True(result.Success, result.Message);

        TickUntil(engine, 240, () => _warnings.Count > 0);
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.True(_warnings.Count > 0, "AT OAK HO ZZ9 never fired/failed");
        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
    }

    /// <summary>
    /// Parallel siblings: when one command of a `,` block fails, the block was judged whole on a dry-run copy first, so
    /// none of its commands applies, the block counts failed, and the chain remainder is discarded.
    /// </summary>
    [Fact]
    public void ParallelSiblingFailure_DiscardsRemainder_AppliesNothing()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "CHN206");
        CommandResult result = engine.SendCommand(ac.Callsign, "CM 5000; FH 090, TAXI ZZ; SQ");
        Assert.True(result.Success, result.Message);
        TrueHeading? targetBefore = ac.Targets.TargetTrueHeading;

        TickUntil(engine, 10, () => _warnings.Count > 0);
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.Single(_warnings, w => w.Contains("rest of transmission discarded", StringComparison.Ordinal));
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.Equal(targetBefore, ac.Targets.TargetTrueHeading);
        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
    }

    /// <summary>An independent conditional queued by a separate dispatch must survive another chain's abort.</summary>
    [Fact]
    public void IndependentDispatch_SurvivesOtherChainAbort()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "CHN207");
        CommandResult r0 = engine.SendCommand(ac.Callsign, "DCT OAK");
        Assert.True(r0.Success, r0.Message);
        // Dispatch 1: an unreachable-level conditional (aircraft stays at 5000) — never fires,
        // must survive dispatch 2's abort. Conditional-led compounds queue additively.
        CommandResult r1 = engine.SendCommand(ac.Callsign, "LV 100 SQ");
        Assert.True(r1.Success, r1.Message);
        // Dispatch 2: also conditional-led (additive); fails at fire time and aborts its own remainder only.
        CommandResult r2 = engine.SendCommand(ac.Callsign, "AT OAK TAXI ZZ; FH 270");
        Assert.True(r2.Success, r2.Message);

        TickUntil(engine, 240, () => _warnings.Any(w => w.Contains("ZZ", StringComparison.OrdinalIgnoreCase)));
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.True(_warnings.Any(w => w.Contains("ZZ", StringComparison.OrdinalIgnoreCase)), "AT OAK TAXI ZZ never fired/failed");
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("FH", StringComparison.Ordinal));
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
    }

    /// <summary>A parked aircraft with an AtParkingPhase installed (mirrors IdlePhaseQueueAdvanceTests.AddParked).</summary>
    private static AircraftState AddParkedWithPhase(SimulationEngine engine, string callsign)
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

    /// <summary>
    /// The same conditional compound sent twice is two transmissions: the first one's failure discards only its own
    /// remainder, so the second still fires (and fails, and discards its own).
    /// </summary>
    [Fact]
    public void ChainAbort_SameTextTwoTransmissions()
    {
        SimulationEngine? engine = BuildEngine();
        if (engine is null)
        {
            _output.WriteLine("Skipped: OAK layout not available");
            return;
        }

        AircraftState ac = AddAirborne(engine, "CHN208");
        CommandResult r0 = engine.SendCommand(ac.Callsign, "DCT OAK");
        Assert.True(r0.Success, r0.Message);
        CommandResult r1 = engine.SendCommand(ac.Callsign, "AT OAK TAXI ZZ; SQ");
        Assert.True(r1.Success, r1.Message);
        CommandResult r2 = engine.SendCommand(ac.Callsign, "AT OAK TAXI ZZ; SQ");
        Assert.True(r2.Success, r2.Message);

        TickUntil(engine, 30, () => ac.Queue.Blocks.Count(b => b.Trigger is { Type: BlockTriggerType.ReachFix }) == 2);
        List<CommandBlock> armed = [.. ac.Queue.Blocks.Where(b => b.Trigger is { Type: BlockTriggerType.ReachFix })];
        Assert.Equal(2, armed.Count);
        Assert.NotEqual(armed[0].TransmissionId, armed[1].TransmissionId);

        TickUntil(engine, 240, () => armed.TrueForAll(b => b.IsApplied));
        DumpQueue(ac);
        _output.WriteLine($"warnings=[{string.Join(" | ", _warnings)}]");

        Assert.All(armed, b => Assert.True(b.IsApplied, "each transmission's AT OAK block fires on its own"));
        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Description ?? "").Contains("SQ", StringComparison.Ordinal));
    }
}
