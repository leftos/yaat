using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// With the pilot-reaction delay on, a fresh command supersedes the pending conditionals and WAITs the same command would
/// with the delay off, when it is issued: the conditional cannot fire during the delay, the work it spares stays, and a
/// command still inside its own delay loses its part once it fires. Driven through the engine's command entry on real navdata.
/// </summary>
[Collection("NavDbMutator")]
public sealed class ReactionDelaySupersedeTests
{
    private const string Callsign = "EJA802";
    private const int Delay = 3;
    private const int Seed = 42;

    private readonly ITestOutputHelper _output;

    public ReactionDelaySupersedeTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>What is left of the aircraft's pending work, and the queue-clear warnings on the way there.</summary>
    private sealed record Outcome(List<string> Blocks, List<string> Waits, List<string> Warnings);

    [Theory]
    [InlineData(0)]
    [InlineData(Delay)]
    public void Heading_DropsAPendingConditionalHeading_WhichNeverFiresDuringTheDelay(int delay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(5500));
        Send(engine, "CM 100");
        Tick(engine, Delay + 1);
        Send(engine, "AT 6000 FH 090");
        Tick(engine, Delay + 1);
        for (int i = 0; (i < 120) && (ac.Altitude < 5940); i++)
        {
            engine.TickOneSecond();
        }

        Assert.InRange(ac.Altitude, 5940, 5999);
        Assert.Single(Unapplied(ac));

        Send(engine, "FH 270");

        Assert.Empty(Unapplied(ac));
        Assert.Contains(ac.PendingWarnings, w => IsClearedBy(w, "FH 270") && w.Contains("FH 090", StringComparison.Ordinal));
        for (int i = 0; i < 30; i++)
        {
            engine.TickOneSecond();
            Assert.NotEqual(90, AssignedHeading(ac));
            Assert.True((i + 1 >= delay) || (delay == 0) || (AssignedHeading(ac) is null), "the heading was assigned before the delay ran out");
        }

        Assert.True(ac.Altitude > 6000, $"at {ac.Altitude:F0} ft the trigger was never crossed");
        Assert.Equal(270, AssignedHeading(ac));
    }

    [Fact]
    public void Heading_DropsAConditionalBlockWhole_ItsClimbIncluded()
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), ["AT 6000 FH 090, CM 070"], "FH 270");

        Assert.Empty(left.Blocks);
        string warning = Assert.Single(left.Warnings);
        Assert.Contains("FH 090", warning, StringComparison.Ordinal);
        Assert.Contains("CM", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Climb_SplitsItsPartOffAConditionalBlock_AndLeavesTheHeading()
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), ["AT 6000 FH 090, CM 070"], "CM 100");

        Assert.Equal("at 6000ft: FH 090", Assert.Single(left.Blocks));
        Assert.Empty(left.Warnings);
    }

    [Fact]
    public void Heading_LeavesASeparateConditionalClimb()
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), ["AT 6000 FH 090", "AT 6000 CM 070"], "FH 270");

        Assert.Contains("CM", Assert.Single(left.Blocks), StringComparison.Ordinal);
        Assert.Contains("FH 090", Assert.Single(left.Warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Heading_OvertakesAConditionalStillInsideItsOwnDelay(bool restoreMidDelay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "AT 6000 FH 090");
        Tick(engine, 1);
        Send(engine, "FH 270");
        Tick(engine, 1);
        Assert.Equal(2, ac.DeferredDispatches.Count);
        if (restoreMidDelay)
        {
            string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
            (engine, _) = Build(Delay, Airborne(5000));
            warnings = CaptureWarnings(engine);
            engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
            ac = engine.FindAircraft(Callsign)!;
            Assert.Equal(2, ac.DeferredDispatches.Count);
        }

        Tick(engine, Delay + 2);

        Assert.Empty(ac.DeferredDispatches);
        Assert.Empty(Unapplied(ac));
        Assert.Equal(270, AssignedHeading(ac));
        Assert.Contains("FH 090", Assert.Single(warnings, w => IsClearedBy(w, "FH 270")), StringComparison.Ordinal);
    }

    [Fact]
    public void Heading_OvertakesOnlyTheTurnOfACommandStillInsideItsDelay()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        Send(engine, "CM 070; AT 6000 FH 090");
        Tick(engine, 1);
        Send(engine, "FH 270");
        Tick(engine, Delay + 2);

        Assert.Equal(7000, ac.Targets.AssignedAltitude);
        Assert.DoesNotContain(Unapplied(ac), b => b.Contains("FH 090", StringComparison.Ordinal));
        Assert.Equal(270, AssignedHeading(ac));
    }

    [Fact]
    public void Heading_OvertakesAWaitBehindASquawkStillInsideItsDelay()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "SQ 1234; WAIT 30 FH 090");
        Assert.True(Assert.Single(ac.DeferredDispatches).IsReactionDelay);
        Tick(engine, 1);
        Send(engine, "FH 270");
        Tick(engine, Delay + 2);

        Assert.Equal(1234u, ac.Transponder.Code);
        Assert.Empty(ac.DeferredDispatches);
        Assert.Single(warnings, w => IsClearedBy(w, "FH 270"));
        Tick(engine, 40);
        Assert.Equal(270, AssignedHeading(ac));
    }

    [Fact]
    public void ConditionalIssuedDuringTheDelay_Survives()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        Send(engine, "FH 270");
        Tick(engine, 1);
        Send(engine, "AT 6000 FH 090");
        Tick(engine, Delay + 2);

        Assert.Equal(270, AssignedHeading(ac));
        Assert.Contains("FH 090", Assert.Single(Unapplied(ac)), StringComparison.Ordinal);
    }

    [Fact]
    public void LandingClearanceBehindAQueuedPatternEntry_LeavesTheEntry()
    {
        Outcome left = AssertSameAsUndelayed(OverOakland(), ["DCT VPCOL; ERD 28R"], "CLAND");

        Assert.Contains("ERD", Assert.Single(left.Blocks), StringComparison.Ordinal);
        Assert.Empty(left.Warnings);
    }

    [Fact]
    public void TakeoffClearanceHoldingShort_LeavesThePreArmedTurn()
    {
        Outcome left = AssertSameAsUndelayed(HoldingShortOf28R, ["AT 2000 TL 270"], "CTO LT270");

        Assert.Contains("270", Assert.Single(left.Blocks), StringComparison.Ordinal);
        Assert.Empty(left.Warnings);
    }

    [Fact]
    public void HeadingBehindASquawk_DropsThePendingConditional()
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), ["AT 6000 FH 090"], "SQ 1234; FH 270");

        Assert.Empty(left.Blocks);
        Assert.Contains("FH 090", Assert.Single(left.Warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Delay)]
    public void CommandRefusedAtIssue_ChangesNothing(int delay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, OnFinalAtFresno(fieldInSight: false));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "AT 6000 FH 090");
        Tick(engine, Delay + 1);

        Assert.False(engine.SendCommand(Callsign, "CVA 29R").Success);
        Tick(engine, Delay + 1);

        Assert.Contains("FH 090", Assert.Single(Unapplied(ac)), StringComparison.Ordinal);
        Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
        Assert.Empty(ac.DeferredDispatches);
    }

    [Fact]
    public void RadialCrossedDuringTheDelay_NeverJoins()
    {
        const string Join = "JRADO SNS264; DCT SHOEY";
        (SimulationEngine twin, AircraftState twinAc) = Build(Delay, WestOfSalinas());
        Send(twin, Join);
        int joinedAt = 0;
        while (!JoinApplied(twinAc))
        {
            Assert.True(++joinedAt < 1800, "the undisturbed join never applied");
            twin.TickOneSecond();
        }

        _output.WriteLine($"the undisturbed join applies {joinedAt} s after it is sent");
        Assert.True(joinedAt > Delay + 2);
        (SimulationEngine engine, AircraftState ac) = Build(Delay, WestOfSalinas());
        Send(engine, Join);
        Tick(engine, joinedAt - 1);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied && (b.Trigger?.Type == BlockTriggerType.InterceptRadial));

        Send(engine, "FH 360");
        for (int i = 0; i < 60; i++)
        {
            engine.TickOneSecond();
            Assert.False(JoinApplied(ac), $"the join applied {i + 1} s after FH 360");
            Assert.DoesNotContain(ac.Targets.NavigationRoute, n => n.Name == "SHOEY");
        }

        Assert.Equal(0, AssignedHeading(ac) % 360);
    }

    [Fact]
    public void RunningLeg_IsNotEndedUntilTheDelayFires()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(7000));
        Send(engine, "DCT SJC; CM 050");
        Tick(engine, Delay + 2);
        Assert.Contains(ac.Targets.NavigationRoute, n => n.Name == "SJC");
        Assert.NotEqual(5000, ac.Targets.AssignedAltitude);

        Send(engine, "FH 270");
        for (int i = 0; i < Delay - 1; i++)
        {
            engine.TickOneSecond();
            Assert.Null(AssignedHeading(ac));
            Assert.NotEqual(5000, ac.Targets.AssignedAltitude);
            Assert.Contains(ac.Targets.NavigationRoute, n => n.Name == "SJC");
        }

        Tick(engine, 3);
        Assert.Equal(270, AssignedHeading(ac));
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void FreshTaxi_DropsAPendingGroundConditional()
    {
        Outcome left = AssertSameAsUndelayed(ParkedAtOakland, ["RWY 30 TAXI C B W", "AT B HS W"], "TAXI C");

        Assert.Empty(left.Blocks);
        Assert.Contains("HS W", Assert.Single(left.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void AltitudeExpedite_DropsThePendingClimb_AndLeavesTheWait()
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), ["AT 6000 CM 100", "WAIT 60 CM 090"], "EXP 80");

        Assert.Empty(left.Blocks);
        Assert.Contains("CM 090", Assert.Single(left.Waits), StringComparison.Ordinal);
        Assert.Single(left.Warnings);
    }

    [Fact]
    public void LandingClearanceOnFinal_LeavesAPendingWait()
    {
        Outcome left = AssertSameAsUndelayed(OnFinalAtFresno(fieldInSight: true), ["CVA 29R", "WAIT 30 FH 090"], "CLAND");

        Assert.Contains("FH 090", Assert.Single(left.Waits), StringComparison.Ordinal);
        Assert.Empty(left.Warnings);
    }

    [Theory]
    [InlineData("CLAND", ClearanceType.ClearedToLand)]
    [InlineData("TG", ClearanceType.ClearedTouchAndGo)]
    public void LandingClearance_BehindAPatternEntryStillInsideItsDelay_LeavesTheEntry(string clearance, ClearanceType armed)
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (Outcome left, AircraftState ac) = RunPair(delay, OverOakland(), [], ["DCT VPCOL; ERD 28R", clearance]);

            Assert.Contains("ERD", Assert.Single(left.Blocks), StringComparison.Ordinal);
            Assert.Empty(left.Warnings);
            Assert.Equal(armed, ac.Pattern.PendingLandingClearance?.Clearance);
        }
    }

    [Fact]
    public void SameVisualAgain_BehindASquawkStillInsideItsDelay_LeavesAPendingWait()
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (Outcome left, AircraftState ac) = RunPair(
                delay,
                OnFinalAtFresno(fieldInSight: true),
                ["CVA 29R", "WAIT 30 SPD 160"],
                ["SQ 1234", "CVA 29R"]
            );

            Assert.Contains("SPD 160", Assert.Single(left.Waits), StringComparison.Ordinal);
            Assert.Empty(left.Warnings);
            Assert.Equal(1234u, ac.Transponder.Code);
        }
    }

    /// <summary>
    /// The visual needs the field in sight, which only the command ahead of it, still inside its own delay, reports: the clearance
    /// is judged as if that had applied, so it cancels the WAIT when it is issued, as it does without the delay.
    /// </summary>
    [Fact]
    public void VisualBehindAFieldInSightStillInsideItsDelay_CancelsAPendingWaitAtIssue()
    {
        var ends = new List<Outcome>();
        foreach (int delay in new[] { 0, Delay })
        {
            (SimulationEngine engine, AircraftState ac) = Build(delay, OnFinalAtFresno(fieldInSight: false));
            List<string> warnings = CaptureWarnings(engine);
            Send(engine, "WAIT 30 FH 090");
            Send(engine, "RFISF");
            Assert.Equal(delay == 0, ac.Approach.HasReportedFieldInSight);
            Tick(engine, 1);
            Assert.Contains(ac.DeferredDispatches, d => !d.IsReactionDelay);

            Send(engine, "CVA 29R");

            Assert.DoesNotContain(ac.DeferredDispatches, d => !d.IsReactionDelay);
            Tick(engine, Delay + 1);
            Assert.DoesNotContain(ac.DeferredDispatches, d => d.IsReactionDelay);
            Assert.Equal("VIS29R", ac.Phases?.ActiveApproach?.ApproachId);
            ends.Add(LeftOn(ac, warnings));
        }

        Assert.Equal(ends[0].Blocks, ends[1].Blocks);
        Assert.Equal(ends[0].Waits, ends[1].Waits);
        Assert.Equal(ends[0].Warnings, ends[1].Warnings);
        Assert.Contains("FH 090", Assert.Single(ends[1].Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void SameChainAgain_WhileTheFirstIsInsideItsDelay_ReportsNoLoss()
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (Outcome left, _) = RunPair(delay, Airborne(7000), [], ["DCT SJC; CM 050", "DCT SJC; CM 050"]);

            Assert.Contains("CM", Assert.Single(left.Blocks), StringComparison.Ordinal);
            Assert.Empty(left.Warnings);
        }
    }

    [Fact]
    public void SameChainAgain_RestoredBeforeTheFirstFires_ReportsNoLoss()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(7000));
        Send(engine, "DCT SJC; CM 050");
        Tick(engine, 1);
        Send(engine, "DCT SJC; CM 050");
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        List<Overtake> stamped = ac.DeferredDispatches[0].OvertakenBy;

        (engine, _) = Build(Delay, Airborne(7000));
        List<string> warnings = CaptureWarnings(engine);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        ac = engine.FindAircraft(Callsign)!;
        Assert.Equal(
            JsonSerializer.Serialize(Assert.Single(stamped).ToSnapshot()),
            JsonSerializer.Serialize(Assert.Single(ac.DeferredDispatches[0].OvertakenBy).ToSnapshot())
        );
        Tick(engine, Delay + 2);

        Assert.Empty(ac.DeferredDispatches);
        Assert.Contains("CM", Assert.Single(Unapplied(ac)), StringComparison.Ordinal);
        Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    [Fact]
    public void ConditionalIssuedAfterAHeading_OutlivesTheOneTheHeadingOvertook()
    {
        (Outcome left, AircraftState ac) = RunPair(Delay, Airborne(5000), [], ["AT 6000 FH 090", "FH 270", "AT 6000 FH 180"]);

        Assert.Equal("at 6000ft: FH 180", Assert.Single(left.Blocks));
        Assert.Contains("FH 090", Assert.Single(left.Warnings), StringComparison.Ordinal);
        Assert.Equal(270, AssignedHeading(ac));
    }

    [Fact]
    public void SameSeedAndCommands_GiveIdenticalSnapshots() => Assert.Equal(RunSequence(), RunSequence());

    private static string RunSequence()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        foreach (string command in new[] { "AT 6000 FH 090, CM 070", "WAIT 20 SPD 210", "CM 100", "SQ 1234; WAIT 30 FH 090", "FH 270", "EXP 80" })
        {
            Send(engine, command);
            Tick(engine, 1);
        }

        string midDelay = JsonSerializer.Serialize(ac.ToSnapshot());
        Tick(engine, 45);
        return midDelay + JsonSerializer.Serialize(ac.ToSnapshot());
    }

    /// <summary>
    /// Sends <paramref name="lead"/> and then <paramref name="command"/> with no delay and with it, on the same timeline, and
    /// asserts both leave the same pending work and warn alike once the delay has run out. Returns that outcome.
    /// </summary>
    private Outcome AssertSameAsUndelayed(Func<SimulationEngine, AircraftState> spawn, string[] lead, string command)
    {
        Outcome undelayed = Run(0, spawn, lead, command);
        Outcome delayed = Run(Delay, spawn, lead, command);
        Assert.Equal(undelayed.Blocks, delayed.Blocks);
        Assert.Equal(undelayed.Waits, delayed.Waits);
        Assert.Equal(undelayed.Warnings, delayed.Warnings);
        return delayed;
    }

    private Outcome Run(int delay, Func<SimulationEngine, AircraftState> spawn, string[] lead, string command)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, spawn);
        List<string> warnings = CaptureWarnings(engine);
        foreach (string leading in lead)
        {
            Send(engine, leading);
            Tick(engine, Delay + 1);
        }

        Send(engine, command);
        Tick(engine, Delay + 1);
        Assert.DoesNotContain(ac.DeferredDispatches, d => d.IsReactionDelay);
        Outcome left = LeftOn(ac, warnings);
        _output.WriteLine(
            $"delay {delay}: blocks [{string.Join(" | ", left.Blocks)}] waits [{string.Join(" | ", left.Waits)}] "
                + $"warnings [{string.Join(" | ", warnings)}]"
        );
        return left;
    }

    /// <summary>
    /// Sends each of <paramref name="lead"/> and lets its delay run out, then <paramref name="inARow"/> one second apart, and
    /// returns what is left once every delay has run out.
    /// </summary>
    private (Outcome Left, AircraftState Aircraft) RunPair(int delay, Func<SimulationEngine, AircraftState> spawn, string[] lead, string[] inARow)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, spawn);
        List<string> warnings = CaptureWarnings(engine);
        foreach (string leading in lead)
        {
            Send(engine, leading);
            Tick(engine, Delay + 1);
        }

        foreach (string command in inARow)
        {
            Send(engine, command);
            Tick(engine, 1);
        }

        Tick(engine, Delay);
        _output.WriteLine($"delay {delay}: warnings [{string.Join(" | ", warnings)}]");
        Assert.DoesNotContain(ac.DeferredDispatches, d => d.IsReactionDelay);
        return (LeftOn(ac, warnings), ac);
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(int delay, Func<SimulationEngine, AircraftState> spawn)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = Seed,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                CommandRunDelayMinSeconds = delay,
                CommandRunDelayMaxSeconds = delay,
            },
        };
        engine.World.ReactionDelayRng = new SerializableRandom(Seed);
        return (engine, spawn(engine));
    }

    private static Func<SimulationEngine, AircraftState> Airborne(double altitude) =>
        engine => Add(engine, Jet(new LatLon(37.7, -122.2), new TrueHeading(90), altitude, 250));

    private static Func<SimulationEngine, AircraftState> WestOfSalinas() =>
        engine =>
        {
            (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("SNS")!.Value;
            LatLon start = GeoMath.ProjectPoint(new LatLon(lat, lon), new TrueHeading(240), 14);
            return Add(engine, Jet(start, new TrueHeading(293), 3000, 180));
        };

    private static Func<SimulationEngine, AircraftState> OverOakland() =>
        engine =>
            Add(
                engine,
                new AircraftState
                {
                    Callsign = Callsign,
                    AircraftType = "C172",
                    Position = new LatLon(37.75, -122.05),
                    TrueHeading = new TrueHeading(200),
                    TrueTrack = new TrueHeading(200),
                    Altitude = 2000,
                    IndicatedAirspeed = 100,
                    IsOnGround = false,
                    FlightPlan = new AircraftFlightPlan { Destination = "OAK", FlightRules = "VFR" },
                }
            );

    private static Func<SimulationEngine, AircraftState> OnFinalAtFresno(bool fieldInSight) =>
        engine =>
        {
            RunwayInfo runway = NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");
            var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
            LatLon start = GeoMath.ProjectPoint(threshold, runway.TrueHeading.ToReciprocal(), 10);
            AircraftState ac = Jet(start, runway.TrueHeading, 4000, 210);
            ac.FlightPlan.Destination = "FAT";
            ac.Approach.HasReportedFieldInSight = fieldInSight;
            return Add(engine, ac);
        };

    private static AircraftState ParkedAtOakland(SimulationEngine engine) =>
        KoakGroundSpawn.C700AtJsx1(engine, Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("OAK")), Callsign);

    private static AircraftState HoldingShortOf28R(SimulationEngine engine)
    {
        (AirportGroundLayout layout, RunwayInfo runway, GroundNode bar) = RunwayBarFixture.RunwayBar("OAK", "28R")!.Value;
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = bar.Position,
            TrueHeading = runway.TrueHeading,
            Altitude = 6,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "KLAX",
                FlightRules = "IFR",
            },
            Phases = new PhaseList(),
        };
        ac.Ground.Layout = layout;
        var holdShort = new HoldShortPoint
        {
            NodeId = bar.Id,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "28R",
        };
        ac.Phases.Add(new HoldingShortPhase(holdShort, HoldShortArrival.HeldShort));
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout));
        return Add(engine, ac);
    }

    private static AircraftState Jet(LatLon position, TrueHeading heading, double altitude, double speed) =>
        new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = altitude,
            IndicatedAirspeed = speed,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Destination = "KSJC", FlightRules = "IFR" },
        };

    private static AircraftState Add(SimulationEngine engine, AircraftState ac)
    {
        engine.World.AddAircraft(ac);
        return ac;
    }

    private static void Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static List<string> CaptureWarnings(SimulationEngine engine)
    {
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        return warnings;
    }

    private static List<string> Unapplied(AircraftState ac) => [.. ac.Queue.Blocks.Where(b => !b.IsApplied).Select(b => b.Description)];

    private static Outcome LeftOn(AircraftState ac, List<string> warnings) =>
        new(
            Unapplied(ac),
            [.. ac.DeferredDispatches.Select(d => d.SourceText ?? "")],
            [.. warnings.Where(w => w.Contains("queue cleared by", StringComparison.Ordinal))]
        );

    private static bool IsClearedBy(string warning, string command) =>
        warning.Contains($"queue cleared by {command} (lost: ", StringComparison.Ordinal);

    private static double? AssignedHeading(AircraftState ac) => ac.Targets.AssignedMagneticHeading?.Degrees;

    private static bool JoinApplied(AircraftState ac) =>
        ac.Queue.Blocks.Exists(b => b.IsApplied && (b.Trigger?.Type == BlockTriggerType.InterceptRadial));
}
