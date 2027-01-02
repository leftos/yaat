using System.Text.Json;
using System.Text.RegularExpressions;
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
public sealed partial class ReactionDelaySupersedeTests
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
        List<string> warnings = CaptureWarnings(engine);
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

        for (int i = 0; i < 30; i++)
        {
            engine.TickOneSecond();
            Assert.NotEqual(5000, ac.Targets.AssignedAltitude);
        }

        Assert.Equal(270, AssignedHeading(ac));
        Assert.Equal(Cleared("FH 270", "CM 5000"), Assert.Single(warnings, w => IsClearedBy(w, "FH 270")));
    }

    /// <summary>
    /// Whatever waits behind a running direct or heading goes with it, its own condition, squawk or frequency change included,
    /// and one warning names each item in queue order.
    /// </summary>
    [Theory]
    [InlineData("DCT SJC; CM 050", "FH 270", "CM 5000")]
    [InlineData("DCT SJC; CM 050", "DCT OAK", "CM 5000")]
    [InlineData("FH 180; CM 080", "FH 270", "CM 8000")]
    [InlineData("DCT SJC; CM 050; SPD 210; AT 3000 SQ 1234", "FH 270", "CM 5000, SPD 210, at 3000ft: SQ 1234")]
    [InlineData("DCT SJC; AT 3000 CM 050", "FH 270", "at 3000ft: CM 5000")]
    [InlineData("DCT SJC; CM 050, SPD 210", "FH 270", "CM 5000, SPD 210")]
    [InlineData("DCT SJC; SQ 1234", "FH 270", "SQ 1234")]
    [InlineData("DCT SJC; CT", "FH 270", "CT")]
    [InlineData("DCT SJC; FCA", "FH 270", "FCA")]
    public void LateralInstruction_DropsWhatWaitsBehindTheRunningLeg(string lead, string command, string lost)
    {
        Outcome left = AssertSameAsUndelayed(Airborne(7000), [lead], command);

        Assert.Empty(left.Blocks);
        Assert.Equal(Cleared(command, lost), Assert.Single(left.Warnings));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(Delay, false)]
    [InlineData(Delay, true)]
    public void Heading_OverARunningDirect_NeverRunsWhatWaitedBehindIt(int delay, bool restore)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(7000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "DCT SJC; CM 050, SQ 1234");
        Tick(engine, Delay + 2);
        Assert.Contains(ac.Targets.NavigationRoute, n => n.Name == "SJC");
        if (restore)
        {
            (engine, ac, warnings) = Restored(engine, delay, Airborne(7000), AsCaptured);
        }

        Send(engine, "FH 270");
        for (int i = 0; i < 60; i++)
        {
            engine.TickOneSecond();
            Assert.NotEqual(5000, ac.Targets.AssignedAltitude);
            Assert.NotEqual(1234u, ac.Transponder.Code);
        }

        Assert.Empty(Unapplied(ac));
        Assert.Equal(270, AssignedHeading(ac));
        Assert.Equal(Cleared("FH 270", "CM 5000, SQ 1234"), Assert.Single(warnings, w => IsClearedBy(w, "FH 270")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Heading_OvertakesADirectStillInsideItsDelay_WithWhatWaitsBehindIt(bool restoreMidDelay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(7000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "DCT SJC; CM 050");
        Tick(engine, 1);
        Send(engine, "FH 270");
        if (restoreMidDelay)
        {
            (engine, ac, warnings) = Restored(engine, Delay, Airborne(7000), AsCaptured);
        }

        for (int i = 0; i < 30; i++)
        {
            engine.TickOneSecond();
            Assert.NotEqual(5000, ac.Targets.AssignedAltitude);
        }

        Assert.Empty(Unapplied(ac));
        Assert.Equal(270, AssignedHeading(ac));
        Assert.Equal(Cleared("FH 270", "CM 5000"), Assert.Single(warnings, w => IsClearedBy(w, "FH 270")));
    }

    [Fact]
    public void Heading_OverADirectWithAClimbInTheSameBlock_KeepsTheClimb()
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (Outcome left, AircraftState ac) = RunPair(delay, Airborne(7000), ["DCT SJC, CM 050"], ["FH 270"]);

            Assert.Empty(left.Warnings);
            Assert.Equal(5000, ac.Targets.AssignedAltitude);
            Assert.Equal(270, AssignedHeading(ac));
        }
    }

    [Fact]
    public void Heading_OverARunningDirect_LeavesAnotherTransmissionsClimb()
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), ["DCT SJC", "AT 6000 CM 070"], "FH 270");

        Assert.Equal("at 6000ft: CM 7000", Assert.Single(left.Blocks));
        Assert.Empty(left.Warnings);
    }

    /// <summary>An instruction on another axis leaves the leg flown and judges what waits behind it item by item.</summary>
    [Theory]
    [InlineData("CM 100", true)]
    [InlineData("CFIX SJC 070", true)]
    [InlineData("SPD 180", false)]
    [InlineData("RNS", false)]
    [InlineData("DSR", false)]
    public void NonLateralInstruction_LeavesTheRunningLeg(string command, bool dropsTheAltitude)
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (Outcome left, AircraftState ac) = RunPair(delay, Airborne(7000), ["DCT SJC; CM 050"], [command]);

            Assert.Contains(ac.Targets.NavigationRoute, n => n.Name == "SJC");
            Assert.Equal(dropsTheAltitude ? [] : ["CM 5000"], left.Blocks);
            Assert.Equal(dropsTheAltitude ? [Cleared(command, "CM 5000")] : [], left.Warnings);
        }
    }

    [Fact]
    public void Climb_OverARunningClimb_StartsTheDirectBehindIt()
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (Outcome left, AircraftState ac) = RunPair(delay, Airborne(7000), ["CM 080; DCT SJC"], ["CM 100"]);

            Assert.Empty(left.Blocks);
            Assert.Empty(left.Warnings);
            Assert.Contains(ac.Targets.NavigationRoute, n => n.Name == "SJC");
        }
    }

    /// <summary>A lateral part that has not started yet, or still waits behind a WAIT, takes its followers with it as before.</summary>
    [Theory]
    [InlineData("CM 080; DCT SJC", "DCT SJC")]
    [InlineData("AT SJC DCT OAK; CM 050", "at SJC: DCT OAK, CM 5000")]
    [InlineData("AT 8000 FH 090; CM 090", "at 8000ft: FH 090, CM 9000")]
    [InlineData("WAIT 60 DCT SJC; CM 050", "WAIT 60; DCT SJC; CM 050")]
    public void Heading_DropsAPendingLateralPartAndItsFollowers(string lead, string lost)
    {
        Outcome left = AssertSameAsUndelayed(Airborne(7000), [lead], "FH 270");

        Assert.Empty(left.Blocks);
        Assert.Empty(left.Waits);
        Assert.Equal(Cleared("FH 270", lost), Assert.Single(left.Warnings));
    }

    [Theory]
    [InlineData("FH 270, CM 100", null, "CM 5000")]
    [InlineData("FH 270; CM 100", "CM 10000", "CM 5000")]
    [InlineData("FH 270; CM 050", "CM 5000", null)]
    public void HeadingWithAnAltitude_ReplacesTheAltitudeBehindTheRunningLeg(string command, string? queued, string? lost)
    {
        Outcome left = AssertSameAsUndelayed(Airborne(7000), ["DCT SJC; CM 050"], command);

        Assert.Equal(queued is null ? [] : [queued], left.Blocks);
        Assert.Equal(lost is null ? [] : [Cleared(command, lost)], left.Warnings);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Delay)]
    public void WaitedHeading_WhenItFires_KeepsTheConditionalBehindTheRunningLeg(int delay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(7000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "DCT SJC; CM 050; AT 3000 SPD 210");
        Tick(engine, Delay + 1);
        Send(engine, "WAIT 5 FH 270");
        Tick(engine, 8);

        Assert.Equal(270, AssignedHeading(ac));
        Assert.Equal("at 3000ft: SPD 210", Assert.Single(Unapplied(ac)));
        Assert.NotEqual(5000, ac.Targets.AssignedAltitude);
        Assert.EndsWith(
            "(lost: CM 5000)",
            Assert.Single(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal)),
            StringComparison.Ordinal
        );
    }

    /// <summary>Blocks restored from before transmission ids form no chain, so the altitude behind the leg is kept.</summary>
    [Fact]
    public void Heading_OverALegWithNoTransmissionId_KeepsWhatWaitsBehindIt()
    {
        (SimulationEngine engine, AircraftState ac) = Build(0, Airborne(7000));
        Send(engine, "DCT SJC; CM 050");
        Tick(engine, 2);
        (engine, ac, List<string> warnings) = Restored(engine, 0, Airborne(7000), json => TransmissionIdKey().Replace(json, "\"TransmissionId\":0"));
        Assert.All(ac.Queue.Blocks, b => Assert.Equal(0, b.TransmissionId));
        Tick(engine, 1);

        Send(engine, "FH 270");
        Tick(engine, 2);

        Assert.Equal(5000, ac.Targets.AssignedAltitude);
        Assert.DoesNotContain(warnings, w => IsClearedBy(w, "FH 270"));
    }

    /// <summary>
    /// An instructor verb runs at once over a command still inside its delay: when that one's time comes it has lost its part on
    /// the verb's axes, the part it would have applied then included, and one warning names it.
    /// </summary>
    [Theory]
    [InlineData("AT 6000 FH 090", "FHN 270", "at 6000ft: FH 090", false)]
    [InlineData("AT 6000 FH 090", "FHN 270", "at 6000ft: FH 090", true)]
    [InlineData("FH 090", "FHN 270", "FH 090", false)]
    [InlineData("FH 090", "FHN 270", "FH 090", true)]
    [InlineData("FH 090; CM 070", "FHN 270", "FH 090, CM 7000", false)]
    [InlineData("CM 100", "CMN 50", "CM 10000", false)]
    [InlineData("AT 6000 CM 100", "CMN 50", "at 6000ft: CM 10000", false)]
    [InlineData("SPD 210", "SPDN 180", "SPD 210", false)]
    [InlineData("AT 6000 SPD 210", "SPDN 180", "at 6000ft: SPD 210", false)]
    [InlineData("SPD 210", "SPDN RFAS", "SPD 210", false)]
    [InlineData("FH 090, SPD 210", "FHN 270; SPD 180", "FH 090, SPD 210", false)]
    public void InstructorVerb_CutsACommandStillInsideItsDelay(string older, string verb, string lost, bool restoreMidDelay)
    {
        (AircraftState ac, List<string> warnings) = RunInstructorVerb(older, verb, restoreMidDelay);

        Assert.Empty(ac.DeferredDispatches);
        Assert.DoesNotContain(Unapplied(ac), b => lost.Contains(b, StringComparison.Ordinal));
        Assert.NotEqual(90, AssignedHeading(ac));
        Assert.NotEqual(7000, ac.Targets.AssignedAltitude);
        Assert.NotEqual(10000, ac.Targets.AssignedAltitude);
        Assert.NotEqual(210, ac.Targets.AssignedSpeed);
        Assert.Equal(Cleared(verb, lost), Assert.Single(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal)));
    }

    [Fact]
    public void ForcedHeading_CutsOnlyTheHeadingOfAPendingCommand()
    {
        (AircraftState ac, List<string> warnings) = RunInstructorVerb("FH 090, CM 070", "FHN 270", restoreMidDelay: false);

        Assert.Equal(7000, ac.Targets.AssignedAltitude);
        Assert.NotEqual(90, AssignedHeading(ac));
        Assert.Equal(Cleared("FHN 270", "FH 090"), Assert.Single(warnings, w => IsClearedBy(w, "FHN 270")));
    }

    [Fact]
    public void ForcedHeading_LeavesAPendingClimb()
    {
        (AircraftState ac, List<string> warnings) = RunInstructorVerb("CM 100", "FHN 270", restoreMidDelay: false);

        Assert.Equal(10000, ac.Targets.AssignedAltitude);
        Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    /// <summary>A WAIT, a verb that claims no axis and a frequency change take nothing from a command still inside its delay.</summary>
    [Theory]
    [InlineData("WAIT 5 FHN 270")]
    [InlineData("TRATE 3")]
    [InlineData("FCA")]
    public void CommandWithNoAxisNow_LeavesAPendingHeading(string command)
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "FH 090");
        Tick(engine, 1);
        Send(engine, command);
        Assert.Empty(Assert.Single(ac.DeferredDispatches, d => d.IsReactionDelay).OvertakenBy);
        Tick(engine, Delay - 1);

        Assert.Equal(90, AssignedHeading(ac));
        Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    [Fact]
    public void RefusedForcedHeading_LeavesAPendingHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        Send(engine, "FH 090");
        Tick(engine, 1);

        Assert.False(engine.SendCommand(Callsign, "FHN 999").Success);
        Assert.Empty(Assert.Single(ac.DeferredDispatches).OvertakenBy);
        Tick(engine, Delay);

        Assert.Equal(90, AssignedHeading(ac));
    }

    [Fact]
    public void HeadingIssuedAfterAForcedHeading_Applies()
    {
        (AircraftState ac, List<string> warnings) = RunInstructorVerb("FHN 270", "FH 090", restoreMidDelay: false);

        Assert.Equal(90, AssignedHeading(ac));
        Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, "AT 6000 FH 090", "at 6000ft: FH 090")]
    [InlineData(Delay, "WAIT 30 FH 090", "WAIT 30; FH 090")]
    public void ForcedHeading_DropsAQueuedOrWaitingHeadingAtOnce(int delay, string lead, string lost)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(5000));
        Send(engine, lead);
        Tick(engine, 1);

        Send(engine, "FHN 270");

        Assert.Empty(Unapplied(ac));
        Assert.Empty(ac.DeferredDispatches);
        Assert.Contains(Cleared("FHN 270", lost), ac.PendingWarnings);
    }

    [Fact]
    public void FreshTaxi_DropsAPendingGroundConditional()
    {
        Outcome left = AssertSameAsUndelayed(ParkedAtOakland, ["RWY 30 TAXI C B W", "AT B HS W"], "TAXI C");

        Assert.Empty(left.Blocks);
        Assert.Contains("HS W", Assert.Single(left.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void AltitudeExpedite_DropsThePendingClimb_AndTheWait()
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), ["AT 6000 CM 100", "WAIT 60 CM 090"], "EXP 80");

        Assert.Empty(left.Blocks);
        Assert.Empty(left.Waits);
        Assert.Equal(Cleared("EXP 80", "at 6000ft: CM 10000, WAIT 60; CM 090"), Assert.Single(left.Warnings));
    }

    [Theory]
    [InlineData("AT SJC CM 100", "EXP 80", "at SJC: CM 10000")]
    [InlineData("WAIT 60 FH 090; CM 090", "EXP 80", "WAIT 60; FH 090; CM 090")]
    [InlineData("DCT SJC; CM 070", "EXP 80", "CM 7000")]
    [InlineData("WAIT 60 CM 090", "EXP 80, FH 270", "WAIT 60; CM 090")]
    public void AltitudeExpedite_DropsPendingAltitudeWork(string lead, string command, string lost)
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), [lead], command);

        Assert.Empty(left.Blocks);
        Assert.Empty(left.Waits);
        Assert.Equal(Cleared(command, lost), Assert.Single(left.Warnings));
    }

    [Theory]
    [InlineData("WAIT 60 FH 090", "EXP 80")]
    [InlineData("WAIT 60 SPD 210", "EXP 80")]
    [InlineData("WAIT 60 SQ 1234", "EXP 80")]
    [InlineData("WAIT 60 APT MRY", "EXP 80")]
    [InlineData("WAIT 60 CM 090", "EXP")]
    [InlineData("WAIT 60 CM 090", "NORM")]
    [InlineData("WAIT 60 CM 090", "AT 9000 EXP 80")]
    public void Expedite_LeavesAWaitItDoesNotReplace(string wait, string command)
    {
        Outcome left = AssertSameAsUndelayed(Airborne(5000), ["CM 120", wait], command);

        Assert.Equal(wait.Replace("WAIT 60 ", "WAIT 60; ", StringComparison.Ordinal), Assert.Single(left.Waits));
        Assert.Empty(left.Warnings);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Delay)]
    public void AltitudeExpedite_DropsAClimbBehindTraffic(int delay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, ParkedAtOakland);
        KoakGroundSpawn.C700AtJsx1(engine, Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("OAK")), "UAL1");
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "BEHIND UAL1 TAXI C B W; CM 090");
        Assert.Single(ac.DeferredDispatches, d => d.GiveWayTarget == "UAL1");

        Send(engine, "EXP 80");
        Tick(engine, Delay + 1);

        Assert.Empty(ac.DeferredDispatches);
        Assert.Equal(Cleared("EXP 80", "BEHIND UAL1 TAXI C B W; CM 090"), Assert.Single(warnings, w => IsClearedBy(w, "EXP 80")));
    }

    [Fact]
    public void AltitudeExpedite_OverARunningClimb_StartsTheDirectBehindIt()
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (Outcome left, AircraftState ac) = RunPair(delay, Airborne(7000), ["CM 080; DCT SJC"], ["EXP 100"]);

            Assert.Empty(left.Blocks);
            Assert.Empty(left.Warnings);
            Assert.Contains(ac.Targets.NavigationRoute, n => n.Name == "SJC");
        }
    }

    [Fact]
    public void AltitudeExpedite_OvertakesAWaitStillInsideItsDelay()
    {
        (Outcome left, _) = RunPair(Delay, Airborne(5000), [], ["SQ 1234; WAIT 30 CM 090", "EXP 80"]);

        Assert.Empty(left.Waits);
        Assert.StartsWith($"{Callsign} queue cleared by EXP 80 (lost: ", Assert.Single(left.Warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Delay)]
    public void WaitedAltitudeExpedite_WhenItFires_LeavesAnotherWait(int delay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(5000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "WAIT 60 CM 090");
        Send(engine, "WAIT 5 EXP 80");
        Tick(engine, 8);

        Assert.Equal(8000, ac.Targets.AssignedAltitude);
        Assert.Equal("WAIT 60; CM 090", Assert.Single(ac.DeferredDispatches).SourceText);
        Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Delay)]
    public void AltitudeExpedite_AfterARestore_DropsThePendingClimb_AndTheWait(int delay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(5000));
        Send(engine, "AT 6000 CM 100");
        Send(engine, "WAIT 60 CM 090");
        Tick(engine, Delay + 1);
        (engine, ac, List<string> warnings) = Restored(engine, delay, Airborne(5000), AsCaptured);

        Send(engine, "EXP 80");
        Tick(engine, Delay + 1);

        Assert.Empty(Unapplied(ac));
        Assert.Empty(ac.DeferredDispatches);
        Assert.Equal(Cleared("EXP 80", "at 6000ft: CM 10000, WAIT 60; CM 090"), Assert.Single(warnings, w => IsClearedBy(w, "EXP 80")));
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

    [Fact]
    public void SameSeedAndInstructorVerbs_GiveIdenticalSnapshots() => Assert.Equal(RunInstructorSequence(), RunInstructorSequence());

    /// <summary>An unsupported verb behind a condition or a heading is accepted with the rest of its compound, delay or none.</summary>
    [Theory]
    [InlineData(0, "FH 270; MLS 99")]
    [InlineData(Delay, "FH 270; MLS 99")]
    [InlineData(0, "AT SJC PS X")]
    [InlineData(Delay, "AT SJC PS X")]
    public void UnsupportedVerbInAnAcceptedCompound_LeavesAPendingClimb(int delay, string command)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(5000));
        Send(engine, "CM 100");
        Tick(engine, 1);

        Send(engine, command);
        Tick(engine, Delay + 1);

        Assert.Equal(10000, ac.Targets.AssignedAltitude);
    }

    /// <summary>A delayed clearance that asserts the field in sight, cut whole before it fires, no longer holds back a later refusal.</summary>
    [Fact]
    public void CutVisualClearance_NoLongerStandsInForTheFieldInSight()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, OnFinalAtFresno(fieldInSight: false));
        Send(engine, "CVAF 29R");
        Tick(engine, 1);
        Assert.Single(ac.DeferredDispatches, d => d.IsReactionDelay);
        Send(engine, "FHN 270");

        Assert.False(engine.SendCommand(Callsign, "CVA 29R").Success);
    }

    [Fact]
    public void CutVisualClearance_NoLongerStandsInForTheOneClearedAfterIt()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, OnFinalAtFresno(fieldInSight: true));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "CVAF 29R");
        Send(engine, "FHN 270");
        Send(engine, "WAIT 60 CM 030");
        Assert.Single(ac.DeferredDispatches, d => !d.IsReactionDelay);

        Send(engine, "CVA 29R");

        Assert.DoesNotContain(ac.DeferredDispatches, d => !d.IsReactionDelay);
        Tick(engine, Delay + 1);
        Assert.Equal(Cleared("CVA 29R", "WAIT 60; CM 030"), Assert.Single(warnings, w => IsClearedBy(w, "CVA 29R")));
    }

    /// <summary>A condition that gates the next condition stays when the climb ahead of it is cut.</summary>
    [Fact]
    public void ForcedAltitude_KeepsAGateWithNoCommandOfItsOwn()
    {
        (SimulationEngine uncut, AircraftState uncutAc) = Build(Delay, Airborne(5000));
        Send(uncut, "ONHO AT SJC FH 090");
        Tick(uncut, Delay + 1);

        (AircraftState ac, List<string> warnings) = RunInstructorVerb("CM 100; ONHO AT SJC FH 090", "CMN 70", restoreMidDelay: false);

        Assert.Equal(2, Unapplied(ac).Count);
        Assert.Equal(Unapplied(uncutAc), Unapplied(ac));
        Assert.Equal(Cleared("CMN 70", "CM 10000"), Assert.Single(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Two commands overtake one still inside its delay, in either order: what the older one held is named once by the command that
    /// took it, and the heading behind its climb never applies, though a cut climb leaves that heading first in line.
    /// </summary>
    [Theory]
    [InlineData("FH 180", "CMN 50", "FH 180|FH 090", "CMN 50|CM 10000")]
    [InlineData("CMN 50", "FH 180", "CMN 50|CM 10000", "FH 180|FH 090")]
    [InlineData("CMN 50", "FHN 180", "CMN 50|CM 10000", "FHN 180|FH 090")]
    [InlineData("FHN 180", "CMN 50", "FHN 180|FH 090", "CMN 50|CM 10000")]
    [InlineData("FH 180", "CM 080", "FH 180|FH 090")]
    [InlineData("CM 080", "FH 180", "FH 180|FH 090")]
    public void TwoOvertakes_TakeWhatWaitedBehindTheFirstBlock(string first, string second, params string[] lost)
    {
        foreach (bool restore in new[] { false, true })
        {
            (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
            List<string> warnings = CaptureWarnings(engine);
            Send(engine, "CM 100; FH 090");
            Send(engine, first);
            Send(engine, second);
            if (restore)
            {
                (engine, ac, warnings) = Restored(engine, Delay, Airborne(5000), AsCaptured);
            }

            for (int i = 0; i < 30; i++)
            {
                engine.TickOneSecond();
                Assert.NotEqual(90, AssignedHeading(ac));
            }

            Assert.Equal(180, AssignedHeading(ac));
            Assert.Empty(Unapplied(ac));
            Assert.Equal(
                lost.Select(l => Cleared(l.Split('|')[0], l.Split('|')[1])),
                warnings.Where(w => w.Contains("queue cleared by", StringComparison.Ordinal))
            );
        }
    }

    /// <summary>
    /// What a cut command deferred or queued comes back from a snapshot without the cut part: the heading is flown at its time and
    /// the climb never, whether the text separates the cut commands or not.
    /// </summary>
    [Theory]
    [InlineData("CM 100; WAIT 30 FH 090", "CMN 70")]
    [InlineData("CM 100 SPD 210; WAIT 30 FH 090", "CMN 70; SPDN 180")]
    public void CutCommand_RestoredAfterItFired_NeverBringsTheCutPartBack(string older, string verb)
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        Send(engine, older);
        Tick(engine, 1);
        Send(engine, verb);
        Tick(engine, Delay + 1);
        Assert.Equal("WAIT 30; FH 090", Assert.Single(ac.DeferredDispatches).SourceText);

        (engine, ac, _) = Restored(engine, Delay, Airborne(5000), AsCaptured);
        Tick(engine, 20);
        Assert.NotEqual(90, AssignedHeading(ac));
        for (int i = 0; i < 20; i++)
        {
            engine.TickOneSecond();
            Assert.NotEqual(10000, ac.Targets.AssignedAltitude);
        }

        Assert.Equal(90, AssignedHeading(ac));
    }

    /// <summary>
    /// A heading still inside its delay and an instructor altitude overtake a command, in either order and over a restore: what a
    /// phase-transparent head leaves first in line counts as the first block, and a block that loses its heading goes whole. A first
    /// block the altitude leaves alone applies and is then replaced, so it is not named.
    /// </summary>
    [Theory]
    [InlineData("SQ 1234; CM 100; FH 090", "FH 090", false)]
    [InlineData("SQ 1234, CM 100; FH 090", "FH 090", false)]
    [InlineData("SQ 1234; FH 090; CM 100", null, false)]
    [InlineData("CM 100; FH 090, SPD 210", "FH 090, SPD 210", false)]
    [InlineData("CM 100, SPD 210; FH 090", "FH 090", true)]
    [InlineData("CM 100; AT SJC FH 090", "at SJC: FH 090", false)]
    public void TwoOvertakes_JudgeTheFirstBlockThatIsNotPeeled(string older, string? lostToHeading, bool keepsSpeed)
    {
        foreach (bool headingFirst in new[] { true, false })
        {
            foreach (bool restore in new[] { false, true })
            {
                (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
                List<string> warnings = CaptureWarnings(engine);
                Send(engine, older);
                Send(engine, headingFirst ? "FH 180" : "CMN 50");
                Send(engine, headingFirst ? "CMN 50" : "FH 180");
                if (restore)
                {
                    (engine, ac, warnings) = Restored(engine, Delay, Airborne(5000), AsCaptured);
                }

                for (int i = 0; i < 30; i++)
                {
                    engine.TickOneSecond();
                    Assert.NotEqual(90, AssignedHeading(ac));
                    Assert.NotEqual(10000, ac.Targets.AssignedAltitude);
                }

                string[] cleared = [.. warnings.Where(w => w.Contains("queue cleared by", StringComparison.Ordinal))];
                _output.WriteLine($"{older} heading first {headingFirst}, restore {restore}: {string.Join(" | ", cleared)}");
                string[] byHeading = lostToHeading is null ? [] : [Cleared("FH 180", lostToHeading)];
                string byAltitude = Cleared("CMN 50", "CM 10000");
                Assert.Equal(headingFirst ? [.. byHeading, byAltitude] : [byAltitude, .. byHeading], cleared);
                Assert.Equal(180, AssignedHeading(ac));
                Assert.Empty(Unapplied(ac));
                Assert.Equal(older.StartsWith("SQ", StringComparison.Ordinal), ac.Transponder.Code == 1234);
                Assert.Equal(keepsSpeed, ac.Targets.AssignedSpeed == 210);
            }
        }
    }

    /// <summary>
    /// A climb cut from commands typed with only spaces between them stays cut over a restore, and the heading behind them is flown.
    /// </summary>
    [Fact]
    public void CutCommandInASpacedBlock_RestoredAfterItFired_NeverBringsTheCutPartBack()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        Send(engine, "CM 100 SQ 1234; WAIT 30 FH 090");
        Tick(engine, 1);
        Send(engine, "CMN 70");
        Tick(engine, Delay + 1);
        Assert.Equal("SQ 1234; WAIT 30; FH 090", Assert.Single(ac.DeferredDispatches).SourceText);

        (engine, ac, _) = Restored(engine, Delay, Airborne(5000), AsCaptured);
        Tick(engine, 20);
        Assert.NotEqual(90, AssignedHeading(ac));
        for (int i = 0; i < 60; i++)
        {
            engine.TickOneSecond();
            Assert.NotEqual(10000, ac.Targets.AssignedAltitude);
        }

        Assert.Equal(90, AssignedHeading(ac));
    }

    [Fact]
    public void CutCommandInASpacedBlock_RestoredAfterItFired_KeepsWhatWaitsBehindTheDirect()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        Send(engine, "DCT SJC; CM 100 SPD 210");
        Tick(engine, 1);
        Send(engine, "SPDN 180");
        Tick(engine, Delay + 1);
        Assert.Equal("CM 10000", Assert.Single(Unapplied(ac)));

        (engine, ac, List<string> warnings) = Restored(engine, Delay, Airborne(5000), AsCaptured);
        Tick(engine, 2);

        Assert.Equal("CM 10000", Assert.Single(Unapplied(ac)));
        Assert.DoesNotContain(warnings, w => w.Contains("lost after restore", StringComparison.Ordinal));
    }

    /// <summary>The expedite left of a cut command is refused once the aircraft is level; the cut heading is still named, once.</summary>
    [Fact]
    public void CutCommandWhoseRemainderIsRefused_NamesTheCutOnce()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "CM 070");
        Tick(engine, Delay + 2);
        Send(engine, "FH 090, EXP");
        Send(engine, "FHN 270");
        Send(engine, "CMN 70");
        Tick(engine, Delay + 1);

        Assert.Empty(ac.DeferredDispatches);
        Assert.False(ac.Procedure.IsExpediting);
        Assert.Equal(270, AssignedHeading(ac));
        Assert.Equal(Cleared("FHN 270", "FH 090"), Assert.Single(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A direct appended to the route, or a DEPART from a fix ahead on it, flies the running leg on: what waits behind it waits on.
    /// </summary>
    [Theory]
    [InlineData("ADCT OAK")]
    [InlineData("ADCTF OAK")]
    [InlineData("DEPART SJC 270")]
    public void LateralThatKeepsTheRunningLeg_LeavesWhatWaitsBehindIt(string command)
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (Outcome left, AircraftState ac) = RunPair(delay, Airborne(7000), ["DCT SJC; CM 050; SPD 210"], [command]);

            Assert.Empty(left.Warnings);
            Assert.Equal(["CM 5000", "SPD 210"], left.Blocks.Where(b => !b.Contains("FH 270", StringComparison.Ordinal)));
            Assert.Equal("SJC", ac.Targets.NavigationRoute[0].Name);
            CommandBlock leg = Assert.Single(ac.Queue.Blocks, b => b.IsApplied && (b.Description == "DCT SJC"));
            Assert.All(leg.Commands, c => Assert.False(c.IsComplete));
            Assert.NotEqual(5000, ac.Targets.AssignedAltitude);
        }
    }

    [Theory]
    [InlineData("DCT SJC; CM 050", "ADCT OAK, CM 100", "CM 5000")]
    [InlineData("DCT SJC; CM 050", "DEPART SJC 270, CM 100", "CM 5000")]
    [InlineData("DCT SJC; CM 050", "DEPART OAK 270", "CM 5000")]
    [InlineData("DCT SJC; CM 050", "ADCT OAK, FH 270", "CM 5000")]
    [InlineData("FH 180; CM 080", "ADCT OAK", "CM 8000")]
    [InlineData("DCT SJC; FH 090", "ADCT OAK", "FH 090")]
    public void LateralThatKeepsTheRunningLeg_StillTakesWhatElseItReplaces(string lead, string command, string lost)
    {
        Outcome left = AssertSameAsUndelayed(Airborne(7000), [lead], command);

        Assert.DoesNotContain(lost, left.Blocks);
        Assert.Equal(Cleared(command, lost), Assert.Single(left.Warnings));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AppendedDirect_OverADirectStillInsideItsDelay_LeavesWhatWaitsBehindIt(bool restoreMidDelay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(7000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "DCT SJC; CM 050");
        Tick(engine, 1);
        Send(engine, "ADCT OAK");
        if (restoreMidDelay)
        {
            (engine, ac, warnings) = Restored(engine, Delay, Airborne(7000), AsCaptured);
        }

        Tick(engine, Delay + 1);

        Assert.Equal("CM 5000", Assert.Single(Unapplied(ac)));
        Assert.Equal(["SJC", "OAK"], ac.Targets.NavigationRoute.Select(n => n.Name));
        Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    /// <summary>A cut climb leaves the direct behind it first in line, so a direct appended after the cut follows it.</summary>
    [Fact]
    public void AppendedDirect_AfterACutClimb_FollowsTheDirectBehindIt()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(7000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "CM 100; DCT SJC");
        Send(engine, "CMN 50");
        Send(engine, "ADCT OAK");
        Tick(engine, Delay + 1);

        Assert.Equal(["SJC", "OAK"], ac.Targets.NavigationRoute.Select(n => n.Name));
        Assert.Equal(Cleared("CMN 50", "CM 10000"), Assert.Single(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Delay)]
    public void RefusedAltitudeExpedite_ClearsNothing(int delay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(5000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, "AT 6000 CM 100");
        Send(engine, "WAIT 60 CM 090");
        Tick(engine, Delay + 1);

        engine.SendCommand(Callsign, "EXP 50");
        Tick(engine, Delay + 1);

        Assert.Equal("at 6000ft: CM 10000", Assert.Single(Unapplied(ac)));
        Assert.Equal("WAIT 60; CM 090", Assert.Single(ac.DeferredDispatches).SourceText);
        Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("WAIT 5 EXP 80")]
    [InlineData("WAIT 5 CM 080")]
    public void WaitedAltitude_WhenItFires_KeepsAConditionalClimb(string command)
    {
        foreach (int delay in new[] { 0, Delay })
        {
            (SimulationEngine engine, AircraftState ac) = Build(delay, Airborne(5000));
            List<string> warnings = CaptureWarnings(engine);
            Send(engine, "AT 6000 CM 100");
            Tick(engine, Delay + 1);
            Send(engine, command);
            Tick(engine, 7);

            Assert.Equal(8000, ac.Targets.AssignedAltitude);
            Assert.Equal("at 6000ft: CM 10000", Assert.Single(Unapplied(ac)));
            Assert.DoesNotContain(warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
        }
    }

    private static string RunInstructorSequence()
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        foreach (string command in new[] { "AT 6000 FH 090", "FHN 270", "FH 090, CM 070", "FHN 180" })
        {
            Send(engine, command);
            Tick(engine, 1);
        }

        string midDelay = JsonSerializer.Serialize(ac.ToSnapshot());
        Tick(engine, 20);
        return midDelay + JsonSerializer.Serialize(ac.ToSnapshot());
    }

    /// <summary>
    /// Sends <paramref name="older"/> and, a second into its delay, <paramref name="verb"/>, restoring a snapshot taken between
    /// the two's delays when asked, and runs until every delay is over.
    /// </summary>
    private static (AircraftState Aircraft, List<string> Warnings) RunInstructorVerb(string older, string verb, bool restoreMidDelay)
    {
        (SimulationEngine engine, AircraftState ac) = Build(Delay, Airborne(5000));
        List<string> warnings = CaptureWarnings(engine);
        Send(engine, older);
        Tick(engine, 1);
        Send(engine, verb);
        if (restoreMidDelay)
        {
            (engine, ac, warnings) = Restored(engine, Delay, Airborne(5000), AsCaptured);
        }

        Tick(engine, Delay + 1);
        return (ac, warnings);
    }

    /// <summary>
    /// A fresh engine restored from <paramref name="engine"/>'s snapshot JSON, rewritten by <paramref name="rewrite"/>
    /// (<see cref="AsCaptured"/> keeps it).
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, List<string> Warnings) Restored(
        SimulationEngine engine,
        int delay,
        Func<SimulationEngine, AircraftState> spawn,
        Func<string, string> rewrite
    )
    {
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        (SimulationEngine restored, _) = Build(delay, spawn);
        List<string> warnings = CaptureWarnings(restored);
        restored.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(rewrite(json), RecordingJsonOptions.Default)!);
        return (restored, restored.FindAircraft(Callsign)!, warnings);
    }

    private static string AsCaptured(string json) => json;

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
            Phases = new PhaseList { AssignedRunway = runway },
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

    [GeneratedRegex("\"TransmissionId\":\\s*\\d+", RegexOptions.IgnoreCase)]
    private static partial Regex TransmissionIdKey();

    private static string Cleared(string by, string lost) => $"{Callsign} queue cleared by {by} (lost: {lost})";

    private static bool IsClearedBy(string warning, string command) =>
        warning.Contains($"queue cleared by {command} (lost: ", StringComparison.Ordinal);

    private static double? AssignedHeading(AircraftState ac) => ac.Targets.AssignedMagneticHeading?.Degrees;

    private static bool JoinApplied(AircraftState ac) =>
        ac.Queue.Blocks.Exists(b => b.IsApplied && (b.Trigger?.Type == BlockTriggerType.InterceptRadial));
}
