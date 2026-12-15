using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// The applied-and-passed prefix of an aircraft's command queue is trimmed at the next physics tick: leading passed blocks go,
/// while the block an apply is running on and a passed block behind an unpassed one stay. The cursor is derived over what
/// remains.
/// </summary>
public class CommandQueueTrimTests
{
    /// <summary>Long enough for a real KOAK taxi from NEW7 parking to runway 30's hold short.</summary>
    private const int TaxiBudgetSeconds = 1800;

    public CommandQueueTrimTests() => TestVnasData.EnsureInitialized();

    private static AircraftState MakeAircraft(bool onGround)
    {
        return new AircraftState
        {
            Callsign = "TST90",
            AircraftType = "B738",
            Position = new LatLon(37.7213, -122.2208),
            TrueHeading = new TrueHeading(090),
            Altitude = onGround ? 9 : 10_000,
            IndicatedAirspeed = onGround ? 0 : 250,
            IsOnGround = onGround,
        };
    }

    private static CommandBlock ImmediateBlock(int transmissionId) =>
        new() { TransmissionId = transmissionId, Commands = [new TrackedCommand { Type = TrackedCommandType.Immediate }] };

    private static CommandBlock UnmetAltitudeBlock(int transmissionId) =>
        new()
        {
            TransmissionId = transmissionId,
            Trigger = new BlockTrigger { Type = BlockTriggerType.ReachAltitude, Altitude = 30_000 },
            Commands = [new TrackedCommand { Type = TrackedCommandType.Immediate }],
        };

    private static void Tick(AircraftState aircraft, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            FlightPhysics.Update(aircraft, 1.0);
        }
    }

    /// <summary>The real OAK layout, or null where the test data is unavailable (the repo's silent-skip convention).</summary>
    private static AirportGroundLayout? OakLayout(TestAirportGroundData groundData)
    {
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        return groundData.GetLayout("OAK");
    }

    private static GroundNode Parking(AirportGroundLayout layout, string name) =>
        layout.FindParkingByName(name) ?? throw new InvalidOperationException($"OAK layout has no parking named '{name}'");

    /// <summary>A stationary aircraft in <see cref="AtParkingPhase"/> at the layout node, added to the engine's world.</summary>
    private static AircraftState SpawnParked(SimulationEngine engine, AirportGroundLayout layout, GroundNode parking)
    {
        var aircraft = new AircraftState
        {
            Callsign = "TST90",
            AircraftType = "B738",
            Position = parking.Position,
            TrueHeading = parking.TrueHeading ?? new TrueHeading(280),
            Altitude = 9,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "KLAX",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(30000),
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        aircraft.Ground.Layout = layout;
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    /// <summary>
    /// The mechanism on the real OAK layout: a ground aircraft with no phase, its queue holding the blocks a surface chain
    /// leaves. The leading passed blocks go on the tick after they pass and the cursor is back at 0.
    /// </summary>
    [Fact]
    public void GroundQueue_TrimsThePassedPrefix_OnTheRealOakLayout()
    {
        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = OakLayout(groundData);
        if (layout is null)
        {
            return;
        }

        GroundNode parking = Parking(layout, "NEW7");
        AircraftState ac = MakeAircraft(onGround: true);
        ac.Position = parking.Position;
        ac.TrueHeading = parking.TrueHeading ?? new TrueHeading(280);
        ac.Ground.Layout = layout;

        CommandBlock first = ImmediateBlock(transmissionId: 0);
        CommandBlock second = ImmediateBlock(transmissionId: 0);
        CommandBlock gated = UnmetAltitudeBlock(transmissionId: 0);
        ac.Queue.Blocks.AddRange([first, second, gated]);

        Tick(ac, 6);

        Assert.True(first.IsPassed);
        Assert.True(second.IsPassed);
        Assert.DoesNotContain(first, ac.Queue.Blocks);
        Assert.DoesNotContain(second, ac.Queue.Blocks);
        Assert.Same(gated, ac.Queue.Blocks[0]);
        Assert.Equal(0, ac.Queue.CurrentBlockIndex);
    }

    /// <summary>
    /// The real taxi chain through the dispatcher. The CROSS queued behind it asks to cross the taxi's own destination runway
    /// (runway 30's hold short), so its apply fails ("No crossing route found for 30"); a failed apply never passes, so it
    /// stays in the queue and the trim leaves it alone (YAAT-90).
    /// </summary>
    [Fact]
    public void RealTaxiChain_LeavesAFailedCrossBlockUntrimmed()
    {
        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = OakLayout(groundData);
        if (layout is null)
        {
            return;
        }

        GroundNode parking = Parking(layout, "NEW7");

        // The D route crosses runway 15/33 on its way to 30; auto-cross keeps that crossing from stalling the taxi.
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-oak-trim",
                ScenarioName = "OAK command-queue trim",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                AutoCrossRunwayMode = AutoCrossRunwayMode.All,
            },
        };
        AircraftState ac = SpawnParked(engine, layout, parking);

        CommandResult sent = engine.SendCommand(ac.Callsign, "TAXI D C B W 30; CROSS 30");
        Assert.True(sent.Success, $"the taxi chain should be accepted: {sent.Message}");

        // The taxi installs its phase directly; the CROSS behind it is the chain's queued block.
        Assert.Single(ac.Queue.Blocks);
        CommandBlock queued = ac.Queue.Blocks[0];
        Assert.False(queued.IsApplied, "the CROSS should wait for the taxi to reach the hold short");

        int seconds = 0;
        while (!queued.IsApplied && (seconds < TaxiBudgetSeconds))
        {
            engine.TickOneSecond();
            seconds++;
        }

        Assert.True(queued.IsApplied, $"the CROSS block never applied in {seconds} s: phase={ac.Phases?.CurrentPhase?.Name}");

        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        Assert.False(queued.IsPassed, "a failed apply never passes (YAAT-90)");
        Assert.Contains(queued, ac.Queue.Blocks);
        Assert.Equal(0, ac.Queue.CurrentBlockIndex);
    }

    /// <summary>
    /// The D route holds short of runway 28R on its way to 30. With auto-cross off the CROSS 28R EXP, which stays queued behind
    /// the taxi where a plain CROSS 28R would join it, is what clears that crossing: it applies mid-taxi under the taxiing
    /// phase, is passed at apply, and the trim drops it on the next tick while the aircraft is still taxiing; the taxi then
    /// crosses 28R and carries on to the 28L/10R hold short, the next crossing that needs its own CROSS (YAAT-90).
    /// </summary>
    [Fact]
    public void RealTaxiChain_TrimsAnAppliedCrossBlockWhileTheTaxiRuns()
    {
        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = OakLayout(groundData);
        if (layout is null)
        {
            return;
        }

        GroundNode parking = Parking(layout, "NEW7");

        // No auto-cross: the queued CROSS 28R is what clears the D route's runway 28R crossing.
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-oak-trim-cross28r",
                ScenarioName = "OAK command-queue trim, crossing 28R",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        AircraftState ac = SpawnParked(engine, layout, parking);

        CommandResult sent = engine.SendCommand(ac.Callsign, "TAXI D C B W 30; CROSS 28R EXP");
        Assert.True(sent.Success, $"the taxi chain should be accepted: {sent.Message}");

        Assert.Single(ac.Queue.Blocks);
        CommandBlock queued = ac.Queue.Blocks[0];
        Assert.False(queued.IsApplied, "the CROSS should wait for the taxi to reach the crossing");

        int seconds = 0;
        while (!queued.IsApplied && (seconds < TaxiBudgetSeconds))
        {
            engine.TickOneSecond();
            seconds++;
        }

        Assert.True(
            queued.IsApplied,
            $"the CROSS block never applied in {seconds} s: phase={ac.Phases?.CurrentPhase?.Name}, " + $"natural={queued.NaturalDescription}"
        );
        Assert.True(
            queued.IsPassed,
            $"the applied CROSS block should be passed at apply: phase={ac.Phases?.CurrentPhase?.Name}, " + $"natural={queued.NaturalDescription}"
        );

        engine.TickOneSecond();
        Assert.NotNull(ac.Phases?.CurrentPhase);
        Assert.DoesNotContain(queued, ac.Queue.Blocks);
        Assert.True(ac.IsOnGround);

        // With auto-cross off the D route's next crossing (28L/10R) needs its own CROSS, so the taxi stops at that hold
        // short; reaching it proves the aircraft left the 28R hold and carried on.
        bool sawCrossing = ac.Phases?.CurrentPhase is CrossingRunwayPhase;
        string phase = ac.Phases?.CurrentPhase?.Name ?? "";
        int remaining = TaxiBudgetSeconds;
        while ((remaining-- > 0) && (ac.Phases?.CurrentPhase is not HoldingShortPhase))
        {
            engine.TickOneSecond();
            if (ac.Phases?.CurrentPhase is CrossingRunwayPhase)
            {
                sawCrossing = true;
            }

            phase = ac.Phases?.CurrentPhase?.Name ?? "";
        }

        Assert.True(sawCrossing, $"the taxi should cross runway 28R once the CROSS block has applied: phase={phase}");
        Assert.True(ac.Phases?.CurrentPhase is HoldingShortPhase, $"the taxi should leave the 28R hold and stop at the next barrier: {phase}");
        Assert.StartsWith("Holding Short 28L/10R", phase);
    }

    /// <summary>
    /// A bare CTO claims only the surface plan — it assigns no departure heading or altitude — so it is a Ground block and,
    /// like any Ground block whose commands are all Immediate, is passed when it applies under the phase (YAAT-90).
    /// </summary>
    [Fact]
    public void RealTaxiChain_ABareCtoIsAGroundBlockAndPassesAtApply()
    {
        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = OakLayout(groundData);
        if (layout is null)
        {
            return;
        }

        GroundNode parking = Parking(layout, "NEW7");
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-oak-trim-cto",
                ScenarioName = "OAK command-queue trim, bare takeoff clearance",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                AutoCrossRunwayMode = AutoCrossRunwayMode.All,
            },
        };
        AircraftState ac = SpawnParked(engine, layout, parking);

        CommandResult sent = engine.SendCommand(ac.Callsign, "TAXI D C B W 30; CTO");
        Assert.True(sent.Success, $"the taxi chain should be accepted: {sent.Message}");

        Assert.Single(ac.Queue.Blocks);
        CommandBlock queued = ac.Queue.Blocks[0];
        Assert.Equal(CommandDimension.Ground, queued.Dimensions);
        Assert.False(queued.IsApplied, "the takeoff clearance should wait for the taxi to reach the runway");

        int seconds = 0;
        while (!queued.IsApplied && (seconds < TaxiBudgetSeconds))
        {
            engine.TickOneSecond();
            seconds++;
        }

        Assert.True(queued.IsApplied, $"the CTO block never applied in {seconds} s: phase={ac.Phases?.CurrentPhase?.Name}");

        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        Assert.NotNull(ac.Phases?.CurrentPhase);
        Assert.True(queued.IsPassed, "a Ground block that applied under the phase is passed at apply (YAAT-90)");
        Assert.DoesNotContain(queued, ac.Queue.Blocks);
    }

    [Fact]
    public void AirborneQueue_TrimsThePassedPrefix()
    {
        AircraftState ac = MakeAircraft(onGround: false);
        CommandBlock first = ImmediateBlock(transmissionId: 0);
        CommandBlock second = ImmediateBlock(transmissionId: 0);
        CommandBlock gated = UnmetAltitudeBlock(transmissionId: 0);
        ac.Queue.Blocks.AddRange([first, second, gated]);

        Tick(ac, 6);

        Assert.DoesNotContain(first, ac.Queue.Blocks);
        Assert.DoesNotContain(second, ac.Queue.Blocks);
        Assert.Same(gated, ac.Queue.Blocks[0]);
        Assert.Equal(0, ac.Queue.CurrentBlockIndex);
    }

    [Fact]
    public void ApplyingBlock_IsNeverTrimmed()
    {
        AircraftState ac = MakeAircraft(onGround: false);
        CommandBlock applying = ImmediateBlock(transmissionId: 0);
        applying.IsPassed = true;
        CommandBlock later = ImmediateBlock(transmissionId: 0);
        later.IsPassed = true;
        ac.Queue.Blocks.Add(applying);
        ac.Queue.Blocks.Add(later);
        ac.Queue.Applying = applying;

        Tick(ac, 1);

        Assert.Equal(2, ac.Queue.Blocks.Count);
        Assert.Same(applying, ac.Queue.Blocks[0]);
    }

    [Fact]
    public void PassedBlockBehindAnUnpassedOne_Stays()
    {
        AircraftState ac = MakeAircraft(onGround: false);
        CommandBlock unpassed = UnmetAltitudeBlock(transmissionId: 2);
        CommandBlock passedBehind = ImmediateBlock(transmissionId: 1);
        passedBehind.IsPassed = true;
        ac.Queue.Blocks.Add(unpassed);
        ac.Queue.Blocks.Add(passedBehind);

        Tick(ac, 1);

        Assert.Equal(2, ac.Queue.Blocks.Count);
        Assert.Same(unpassed, ac.Queue.Blocks[0]);
        Assert.Equal(0, ac.Queue.CurrentBlockIndex);
    }

    [Fact]
    public void AllPassedQueue_TrimsToEmpty()
    {
        AircraftState ac = MakeAircraft(onGround: false);
        CommandBlock only = ImmediateBlock(transmissionId: 0);
        ac.Queue.Blocks.Add(only);

        Tick(ac, 3);

        Assert.True(only.IsPassed);
        Assert.Empty(ac.Queue.Blocks);
        Assert.True(ac.Queue.IsComplete);
    }
}
