using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.Simulation.OnTheGoGoAroundTests;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// An on-the-go instruction and what is given after it: of the instruction and a clearance or go-around that replaces it, the one
/// given later wins, whatever delay or WAIT either waits behind. A go-around commanded during one that flies an instruction
/// climbs on, never down.
/// </summary>
public partial class OnTheGoOrderTests
{
    private const int LongDelay = 8;
    private const int ShortDelay = 4;

    public OnTheGoOrderTests()
    {
        TestVnasData.EnsureInitialized();
    }

    // ─── A second go-around never descends ───

    [Theory]
    [InlineData(75, "GA 180")]
    [InlineData(75, "GA RH")]
    [InlineData(28, "GA 180")]
    public void SecondGoAroundWithAHeadingAlone_ClimbsToTheInstructedAltitude(int secondsBetween, string second)
    {
        Arrival arrival = OnTheIls30("OTG FH 270, CM 40", 5.5);
        arrival.Send("GA");
        arrival.Tick(secondsBetween);
        Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        Assert.Equal(secondsBetween < 60, arrival.Aircraft.Altitude < 3900);
        arrival.Send(second);

        AssertFlies(arrival with { Map = null }, (second == "GA RH") ? RunwayMagnetic(arrival) : 180, 4000);
    }

    [Fact]
    public void SecondGoAroundWithAHeadingAlone_OffAVisualApproach_ClimbsToTheInstructedAltitude()
    {
        Arrival arrival = OnTheVisual30(5.5);
        arrival.Send("OTG FH 270, CM 40");
        arrival.Send("GA");
        arrival.Tick(75);
        Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        arrival.Send("GA 180");

        AssertFlies(arrival with { Map = null }, 180, 4000);
    }

    // ─── A delayed go-around with more behind it ───

    [Theory]
    [InlineData("GA; SPD 210", 0, false)]
    [InlineData("GA; FCA", 0, false)]
    [InlineData("SQ 1234; GA", 0, false)]
    [InlineData("GA; SPD 210", ShortDelay, false)]
    [InlineData("GA; SPD 210", ShortDelay, true)]
    public void DelayedGoAroundWithMoreInItsTransmission_FliesTheInstruction(string goAround, int instructionDelay, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 4.0);
        SendDelayed(arrival, OnTheGo, instructionDelay);
        SendDelayed(arrival, goAround, ShortDelay);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.Tick(ShortDelay + 1);
        Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);

        AssertFlies(arrival, 270, 3000);
    }

    // ─── The one given later wins ───

    [Theory]
    [InlineData("CLAND")]
    [InlineData("CLANDF")]
    [InlineData("CAPP I30 OAK")]
    public void InstructionGivenAfterAClearance_IsKept(string clearance)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Send(clearance);
        arrival.Send(OnTheGo);

        AssertKeptAndFlown(arrival);
    }

    [Fact]
    public void InstructionGivenAfterLandAndHoldShort_IsKept()
    {
        Arrival arrival = OnTheFinalOf("KSFO", "I28R", ["CEPIN", "AXMUL"]);
        arrival.Send("LAHSO 1L");
        arrival.Send(OnTheGo);
        arrival.Tick(2);

        Assert.Contains(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
    }

    [Theory]
    [InlineData("CLAND", LongDelay, OnTheGo, LongDelay, false)]
    [InlineData("CLAND", LongDelay, "WAIT 1 " + OnTheGo, 0, false)]
    [InlineData("CLAND", LongDelay, "WAIT 1 " + OnTheGo, 0, true)]
    public void InstructionGivenAfterADelayedClearance_IsKept(string clearance, int delay, string instruction, int instructionDelay, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        SendDelayed(arrival, clearance, delay);
        SendDelayed(arrival, instruction, instructionDelay);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        AssertKeptAndFlown(arrival);
    }

    [Theory]
    [InlineData(OnTheGo, LongDelay, "CLAND", LongDelay, false)]
    [InlineData(OnTheGo, LongDelay, "WAIT 3 CLAND", 0, false)]
    [InlineData(OnTheGo, LongDelay, "WAIT 3 CLAND", 0, true)]
    [InlineData(OnTheGo, LongDelay, "WAIT 10 CLAND", 0, false)]
    [InlineData(OnTheGo, LongDelay, "WAIT 10 CLAND", 0, true)]
    [InlineData(OnTheGo, LongDelay, "WAIT 3 CLANDF", 0, false)]
    [InlineData(OnTheGo, LongDelay, "WAIT 10 CAPP I30 OAK", 0, false)]
    [InlineData(OnTheGo, LongDelay, "WAIT 3 CAPP I30 OAK", 0, false)]
    [InlineData("WAIT 5 " + OnTheGo, 0, "WAIT 10 CLAND", 0, false)]
    [InlineData("WAIT 10 " + OnTheGo, 0, "WAIT 5 CLAND", 0, false)]
    [InlineData("WAIT 10 " + OnTheGo, 0, "CLAND", 0, false)]
    [InlineData("WAITD 3; " + OnTheGo, 0, "CLAND", 0, false)]
    public void InstructionGivenBeforeAClearance_IsDropped(string instruction, int delay, string clearance, int clearanceDelay, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.5);
        SendDelayed(arrival, instruction, delay);
        SendDelayed(arrival, clearance, clearanceDelay);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        AssertDroppedOnce(arrival);
        arrival.Send("GA");

        AssertFliesThePublishedMissed(arrival);
    }

    [Theory]
    [InlineData(OnTheGo, LongDelay, "WAIT 3 GA 180 40", false)]
    [InlineData(OnTheGo, LongDelay, "WAIT 3 GA 180 40", true)]
    [InlineData(OnTheGo, LongDelay, "WAIT 10 GA 180 40", false)]
    [InlineData("WAIT 10 " + OnTheGo, 0, "GA 180 40", false)]
    public void InstructionGivenBeforeAGoAroundWithItsOwnHeading_IsDropped(string instruction, int delay, string goAround, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        SendDelayed(arrival, instruction, delay);
        arrival.Send(goAround);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        AssertDroppedOnce(arrival);
        AssertFlies(arrival with { Map = null }, 180, 4000);
    }

    [Theory]
    [InlineData("WAIT 15 GA 180 40", false)]
    [InlineData("WAIT 15 GA 180 40", true)]
    [InlineData("WAIT 15 GA RH", false)]
    [InlineData("WAIT 15 GA", false)]
    public void InstructionGivenAfterAWaitingGoAround_IsFlown(string goAround, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Send(goAround);
        arrival.Tick(1);
        arrival.Send(OnTheGo);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is GoAroundPhase);
        arrival.AssertNothingWaits();

        AssertFlies(arrival, 270, 3000);
    }

    [Fact]
    public void DelayedInstruction_AppliedDuringTheGoAroundGivenAfterIt_IsFlown()
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        SendDelayed(arrival, OnTheGo, LongDelay);
        arrival.Send("WAIT 3 GA");
        arrival.Tick(LongDelay + 1);
        Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);

        AssertFlies(arrival, 270, 3000);
    }

    // ─── What of a pending transmission goes ───

    /// <summary>A landing clearance ends the instruction and what follows it; what stands ahead of it still applies.</summary>
    [Theory]
    [InlineData("SQ 4321; OTG FH 270, CM 30; SQ 1111", LongDelay, false)]
    [InlineData("SQ 4321; OTG FH 270, CM 30; SQ 1111", LongDelay, true)]
    [InlineData("WAIT 8 SQ 4321; OTG FH 270, CM 30; SQ 1111", 0, true)]
    public void LandingClearance_LeavesWhatStandsAheadOfThePendingInstruction(string instruction, int delay, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        SendDelayed(arrival, instruction, delay);
        arrival.Send("WAIT 3 CLAND");
        arrival.Tick(4);
        Assert.NotEmpty(arrival.Aircraft.DeferredDispatches);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        AssertDroppedOnce(arrival);
        arrival.AssertNothingWaits();
        Assert.Equal(4321u, arrival.Aircraft.Transponder.Code);
    }

    /// <summary>A go-around or approach clearance takes the heading and altitude alone; the speed waits for the climb-out as given.</summary>
    [Theory]
    [InlineData("OTG FH 270, CM 30, SPD 210", LongDelay, false)]
    [InlineData("OTG FH 270, CM 30, SPD 210", LongDelay, true)]
    [InlineData("OTG FH 270, CM 30; SPD 210, FH 360", LongDelay, true)]
    [InlineData("WAIT 8 OTG FH 270, CM 30; SPD 210", 0, true)]
    [InlineData("WAIT 8 OTG SPD 210, FH 270, CM 30", 0, true)]
    public void ApproachClearance_LeavesTheSpeedOfThePendingInstruction(string instruction, int delay, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.5);
        SendDelayed(arrival, instruction, delay);
        arrival.Send("WAIT 3 CAPP I30 OAK");
        arrival.Tick(4);
        Assert.NotEmpty(arrival.Aircraft.DeferredDispatches);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);
        arrival.Tick(1);
        AssertWarnedOnceOfTheLoss(arrival);
        CommandBlock left = Assert.Single(arrival.Aircraft.Queue.Blocks, block => !block.IsApplied);
        Assert.Equal(BlockTriggerType.AfterCycleTerminator, left.Trigger?.Type);
        Assert.Equal(210, Assert.IsType<SpeedCommand>(Assert.Single(left.ParsedCommands!)).Speed);
    }

    /// <summary>What is left behind a condition of its own keeps it, across a snapshot too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApproachClearance_LeavesTheConditionOfWhatFollowsThePendingInstruction(bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.5);
        SendDelayed(arrival, "OTG FH 270, CM 30; LV 050 SPD 210, FH 360", LongDelay);
        arrival.Send("WAIT 3 CAPP I30 OAK");
        arrival.Tick(4);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);
        CommandBlock left = Assert.Single(arrival.Aircraft.Queue.Blocks, block => !block.IsApplied);
        Assert.Equal(BlockTriggerType.ReachAltitude, left.Trigger?.Type);
        Assert.IsType<SpeedCommand>(Assert.Single(left.ParsedCommands!));
    }

    /// <summary>One warning names what one clearance ends, waiting in the queue and still inside its delay.</summary>
    [Fact]
    public void ClearanceEndingAWaitingAndAPendingInstruction_WarnsOnce()
    {
        Arrival arrival = OnTheIls30("OTG FH 180, CM 50", 5.0);
        SendDelayed(arrival, OnTheGo, LongDelay);
        arrival.Send("WAIT 3 CLAND");
        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);
        arrival.Tick(1);

        string warning = Assert.Single(arrival.Warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
        Assert.Contains("FH 180, CM 5000", warning, StringComparison.Ordinal);
        Assert.Contains("FH 270, CM 3000", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusedClearance_DropsNothing()
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        SendDelayed(arrival, OnTheGo, LongDelay);
        arrival.Send("WAIT 3 LAHSO 99");
        arrival.Tick(LongDelay + 1);

        Assert.DoesNotContain(arrival.Warnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
        AssertKeptAndFlown(arrival);
    }

    /// <summary>
    /// A snapshot from before the number was kept: a delayed transmission counts from when it fires, so the instruction that
    /// applies first is the earlier one.
    /// </summary>
    [Theory]
    [InlineData(OnTheGo, LongDelay, "CLAND", LongDelay)]
    [InlineData("CLAND", LongDelay, "WAIT 1 " + OnTheGo, 0)]
    public void RestoredWithoutTheNumber_IsJudgedByWhenItFires(string first, int firstDelay, string second, int secondDelay)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        SendDelayed(arrival, first, firstDelay);
        SendDelayed(arrival, second, secondDelay);
        string json = GivenNumber().Replace(JsonSerializer.Serialize(arrival.Engine.CaptureSnapshot()), "");
        arrival.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        AssertDroppedOnce(arrival);
    }

    [GeneratedRegex(",\\s*\"GivenInTransmission\":\\s*\\d+")]
    private static partial Regex GivenNumber();

    // ─── A dropped instruction stays dropped ───

    /// <summary>What goes of a pending transmission does not come back, though one typed piece of it holds two blocks.</summary>
    [Theory]
    [InlineData("SQ 4321; OTG LV 010 FH 270, CM 30", LongDelay, "WAIT 3 CLAND", false)]
    [InlineData("SQ 4321; OTG LV 010 FH 270, CM 30", LongDelay, "WAIT 3 CLAND", true)]
    [InlineData("SQ 4321; OTG LV 010 FH 270, CM 30", LongDelay, "WAIT 3 CAPP I30 OAK", false)]
    [InlineData("SQ 4321; OTG LV 010 FH 270, CM 30", LongDelay, "WAIT 3 CAPP I30 OAK", true)]
    [InlineData("WAIT 8 SQ 4321; OTG LV 010 FH 270, CM 30", 0, "WAIT 3 CLAND", false)]
    [InlineData("WAIT 8 SQ 4321; OTG LV 010 FH 270, CM 30", 0, "WAIT 3 CLAND", true)]
    [InlineData("SQ 4321; OTG AT OAK FH 270, CM 30", LongDelay, "WAIT 3 CLAND", false)]
    [InlineData("SQ 4321; OTG AT OAK FH 270, CM 30", LongDelay, "WAIT 3 CLAND", true)]
    public void InstructionOfSeveralBlocks_DroppedByAClearance_StaysDropped(string instruction, int delay, string clearance, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.5);
        SendDelayed(arrival, instruction, delay);
        arrival.Send(clearance);
        arrival.Tick(4);
        Assert.NotEmpty(arrival.Aircraft.DeferredDispatches);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        AssertDroppedOnce(arrival);
        arrival.AssertNothingWaits();
        if (instruction.Contains("SQ 4321", StringComparison.Ordinal))
        {
            Assert.Equal(4321u, arrival.Aircraft.Transponder.Code);
        }
    }

    // ─── The later of two altitudes wins ───

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoAroundAltitudeGivenBeforeTheInstruction_LosesToItsAltitude(bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Send("WAIT 15 GA, CM 40");
        arrival.Tick(1);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.Send(OnTheGo);
        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is GoAroundPhase);

        AssertFlies(arrival, 270, 3000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoAroundAltitudeGivenAfterADelayedInstruction_BeatsItsAltitude(bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        SendDelayed(arrival, OnTheGo, LongDelay);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.Send("WAIT 3 GA, CM 40");
        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is GoAroundPhase);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        Assert.NotEmpty(arrival.Aircraft.DeferredDispatches);
        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);

        AssertFlies(arrival, 270, 4000);
    }

    /// <summary>Waiting instructions add up in the order they were given, not the order their WAITs ran out.</summary>
    [Fact]
    public void WaitingInstructions_AddUpInTheOrderGiven()
    {
        Arrival arrival = OnTheIls30(null, 5.5);
        arrival.Send("WAIT 5 OTG CM 30");
        arrival.Send("OTG CM 40");
        arrival.Tick(7);
        arrival.Send("GA");

        Assert.Equal(4000, arrival.Aircraft.Targets.AssignedAltitude);
    }

    // ─── What is left of a cut transmission, across a snapshot ───

    /// <summary>What a go-around leaves of a waiting transmission is the same after a restore, and is queued in the same second.</summary>
    [Theory]
    [InlineData("WAIT 8 OTG FH 270, CM 30, SQ 4321")]
    [InlineData("WAITD 3; OTG FH 270, CM 30, SQ 4321")]
    [InlineData("WAIT 60 OTG FH 270, CM 30, SQ 4321")]
    public void WhatIsLeftOfACutTransmission_IsTheSameAfterARestore(string instruction)
    {
        LeftOfACut live = CutByAGoAround(instruction, roundTrip: false);
        LeftOfACut restored = CutByAGoAround(instruction, roundTrip: true);

        Assert.Equal("OnTheGoCondition { }: SQ 4321", live.Payload);
        Assert.Equal(live, restored);
    }

    [Fact]
    public void WhatIsLeftBehindSeveralConditions_IsTheSameAfterARestore()
    {
        const string Instruction = "WAIT 8 OTG LV 010 AT OAK FH 270, SQ 4321";
        LeftOfACut live = CutByAGoAround(Instruction, roundTrip: false);
        LeftOfACut restored = CutByAGoAround(Instruction, roundTrip: true);

        string last = live.Payload.Split(" | ")[^1];
        Assert.StartsWith("AtFixCondition { FixName = OAK", last, StringComparison.Ordinal);
        Assert.EndsWith(": SQ 4321", last, StringComparison.Ordinal);
        Assert.DoesNotContain("270", restored.Payload, StringComparison.Ordinal);
        Assert.Equal(live, restored);
    }

    /// <summary>What a cut left of a delayed transmission survives a restore once the delay has run out and it waits in the queue.</summary>
    [Theory]
    [InlineData("OTG FH 270, CM 30, SPD 210")]
    [InlineData("OTG SPD 210, FH 270, CM 30")]
    [InlineData("OTG FH 270, CM 30; LV 050 SPD 210, FH 360")]
    public void WhatIsLeftOfACutTransmission_IsRestoredFromTheQueueToo(string instruction)
    {
        Arrival arrival = OnTheIls30(null, 5.5);
        SendDelayed(arrival, instruction, LongDelay);
        arrival.Send("WAIT 3 CAPP I30 OAK");
        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);
        RoundTrip(arrival.Engine);
        arrival.Tick(1);

        CommandBlock left = Assert.Single(arrival.Aircraft.Queue.Blocks, block => !block.IsApplied);
        Assert.Equal(210, Assert.IsType<SpeedCommand>(Assert.Single(left.ParsedCommands!)).Speed);
    }

    /// <summary>A text that no longer parses to what the cut was made for brings nothing of the dropped instruction back.</summary>
    [Fact]
    public void CutThatNoLongerFitsItsText_RestoresWithoutTheInstruction()
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        SendDelayed(arrival, "SQ 4321; OTG FH 270, CM 30, SPD 210", LongDelay);
        arrival.Send("WAIT 3 GA 180 40");
        arrival.Tick(4);
        string json = JsonSerializer.Serialize(arrival.Engine.CaptureSnapshot());
        Assert.Contains("\"CommandCount\":3", json, StringComparison.Ordinal);
        json = json.Replace("\"CommandCount\":3", "\"CommandCount\":2", StringComparison.Ordinal);
        arrival.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        Assert.Equal(": SQ 4321", PayloadText(Assert.Single(arrival.Aircraft.DeferredDispatches)));
        RoundTrip(arrival.Engine);
        Assert.Equal(": SQ 4321", PayloadText(Assert.Single(arrival.Aircraft.DeferredDispatches)));
    }

    // ─── The last given wins, whichever waits ───

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 12)]
    [InlineData(true, 1)]
    [InlineData(true, 12)]
    public void WaitingInstructionGivenBeforeAnother_LosesToIt(bool byReactionDelay, int secondsToTheGoAround)
    {
        Arrival arrival = OnTheIls30(null, 5.5);
        SendDelayed(arrival, (byReactionDelay ? "" : "WAIT 10 ") + "OTG FH 180, CM 50", byReactionDelay ? 10 : 0);
        arrival.Send(OnTheGo);
        arrival.Tick(secondsToTheGoAround);
        arrival.Send("GA");

        AssertFlies(arrival, 270, 3000);
    }

    [Theory]
    [InlineData("WAIT 8 GA 180 30", "OTG CM 50", 180)]
    [InlineData("WAIT 8 GA 180 30", "OTG FH 270, CM 50", 270)]
    [InlineData("WAIT 8 GA RH 30", "OTG CM 50", null)]
    [InlineData("WAIT 8 GA RH 30", "OTG FH 270, CM 50", 270)]
    public void WaitingGoAroundGivenBeforeTheInstruction_LosesToItsAltitude(string goAround, string instruction, int? heading)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Send(goAround);
        arrival.Send(instruction);
        arrival.Send("GA");
        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);

        AssertFlies((heading == 270) ? arrival : (arrival with { Map = null }), heading ?? RunwayMagnetic(arrival), 5000);
    }

    [Fact]
    public void SecondGoAroundWithALowerAltitude_DoesNotDescend()
    {
        Arrival arrival = OnTheIls30("OTG FH 270, CM 40", 5.5);
        arrival.Send("GA");
        arrival.Tick(60);
        double atTheCommandFt = arrival.Aircraft.Altitude;
        Assert.True(atTheCommandFt > 2500, $"only at {atTheCommandFt:F0} ft");
        arrival.Send("GA, CM 20");

        for (int t = 0; t < 120; t++)
        {
            arrival.Tick(1);
            Assert.True(
                arrival.Aircraft.Altitude > atTheCommandFt - 60,
                $"t={t}: down to {arrival.Aircraft.Altitude:F0} ft from {atTheCommandFt:F0}"
            );
        }
    }

    // ─── Staging ───

    /// <summary>What a cut left of a pending transmission: its blocks, the second they were queued in, and what then waits.</summary>
    private sealed record LeftOfACut(string Payload, int QueuedAfterSeconds, string Queue);

    /// <summary>Gives <paramref name="instruction"/>, cuts it with a go-around on a heading of its own and lets the rest fire.</summary>
    private static LeftOfACut CutByAGoAround(string instruction, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Send(instruction);
        arrival.Send("WAIT 3 GA 180 40");
        arrival.Tick(4);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        string payload = PayloadText(Assert.Single(arrival.Aircraft.DeferredDispatches));
        int seconds = 0;
        while (arrival.Aircraft.DeferredDispatches.Count > 0)
        {
            Assert.True(seconds < 300, $"hung with {payload}");
            arrival.Tick(1);
            seconds++;
        }

        return new LeftOfACut(payload, seconds, string.Join(" | ", arrival.Aircraft.Queue.Blocks.Select(block => block.Description)));
    }

    private static string PayloadText(DeferredDispatch pending) =>
        string.Join(
            " | ",
            pending.Payload.Blocks.Select(block => $"{block.Condition}: {string.Join(", ", block.Commands.Select(CommandDescriber.DescribeCommand))}")
        );

    private static double RunwayMagnetic(Arrival arrival) => Oak30().TrueHeading.ToMagnetic(arrival.Aircraft.Declination).Degrees;

    /// <summary>Sends <paramref name="command"/> to a pilot who acts on it in <paramref name="delay"/> seconds; later ones act at once.</summary>
    private static void SendDelayed(Arrival arrival, string command, int delay)
    {
        SetDelay(arrival, delay);
        arrival.Send(command);
        SetDelay(arrival, 0);
    }

    private static void SetDelay(Arrival arrival, int delay)
    {
        arrival.Engine.Scenario!.CommandRunDelayMinSeconds = delay;
        arrival.Engine.Scenario.CommandRunDelayMaxSeconds = delay;
    }

    /// <summary>Once every delay and WAIT has run out nothing of the instruction waits, and one warning named it.</summary>
    private static void AssertDroppedOnce(Arrival arrival)
    {
        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);
        arrival.Tick(1);
        Assert.DoesNotContain(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
        AssertWarnedOnceOfTheLoss(arrival);
    }

    private static void AssertWarnedOnceOfTheLoss(Arrival arrival) =>
        Assert.Single(
            arrival.Warnings,
            w => w.Contains("queue cleared by", StringComparison.Ordinal) && w.Contains("FH 270", StringComparison.Ordinal)
        );

    private static void AssertKeptAndFlown(Arrival arrival)
    {
        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);
        arrival.Tick(1);
        Assert.Contains(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
        arrival.Send("GA");

        AssertFlies(arrival, 270, 3000);
    }
}
