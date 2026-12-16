using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests;

/// <summary>
/// The unified conditional list spans pending queue trigger blocks AND deferred dispatches
/// (WAIT/WAITD/BEHIND), numbers them together, excludes internal reaction-delay deferrals,
/// and deletes either kind by that number — backing SHOWAT/SHOWCOND, the "Pending Cmds"
/// column, and DELAT/DELCOND.
/// </summary>
public class ConditionalListTests
{
    private static AircraftState MakeGroundAircraft() =>
        new()
        {
            Callsign = "N69WS",
            AircraftType = "C700",
            Position = new LatLon(30.190, -97.662),
            TrueHeading = new TrueHeading(350),
            Altitude = 542,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "KAUS" },
        };

    private static AircraftState BuildAircraftWithMixedConditionals()
    {
        AircraftState ac = MakeGroundAircraft();
        DispatchContext ctx = TestDispatch.Context(new SerializableRandom(42), validateDctFixes: false);

        // Deferred WAIT-led taxi.
        CommandDispatcher.DispatchCompound(
            new CompoundCommand([new ParsedBlock(null, [new WaitCommand(120), new TaxiCommand(["N", "B"], [], Expedite: false)])]),
            ac,
            ctx
        );
        // Precondition-gated queue block (additive — does not clear the deferral).
        CommandDispatcher.DispatchCompound(
            new CompoundCommand([new ParsedBlock(new OnHandoffCondition(), [new ClimbMaintainCommand(12000)])]),
            ac,
            ctx
        );

        // Internal reaction-delay deferral — must be hidden from the conditional list.
        ac.DeferredDispatches.Add(
            new DeferredDispatch(3, new CompoundCommand([new ParsedBlock(null, [new FlyHeadingCommand(new MagneticHeading(270))])]))
            {
                IsReactionDelay = true,
            }
        );

        return ac;
    }

    [Fact]
    public void Enumerate_SpansQueueBlocksAndDeferrals_ExcludesReactionDelay()
    {
        AircraftState ac = BuildAircraftWithMixedConditionals();

        List<ConditionalEntry> entries = ConditionalList.Enumerate(ac);

        // ONHO queue block (#1) + WAIT-taxi deferral (#2); reaction-delay excluded.
        Assert.Equal(2, entries.Count);
        Assert.Equal(ConditionalEntryKind.QueueBlock, entries[0].Kind);
        Assert.Equal(1, entries[0].Number);
        Assert.Equal(ConditionalEntryKind.Deferred, entries[1].Kind);
        Assert.Equal(2, entries[1].Number);
        Assert.Contains("taxi", entries[1].Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Delete_ByIndex_RemovesDeferral_KeepsQueueBlockAndReactionDelay()
    {
        AircraftState ac = BuildAircraftWithMixedConditionals();

        ConditionalList.DeleteResult result = ConditionalList.Delete(ac, 2); // the WAIT-taxi deferral

        Assert.True(result.Success);
        Assert.Equal(1, result.DeletedCount);
        Assert.Single(ac.Queue.Blocks); // ONHO block stays
        Assert.Single(ac.DeferredDispatches); // only the reaction-delay remains
        Assert.True(ac.DeferredDispatches[0].IsReactionDelay);
    }

    [Fact]
    public void Delete_ByIndex_RemovesQueueBlock_KeepsDeferral()
    {
        AircraftState ac = BuildAircraftWithMixedConditionals();

        ConditionalList.DeleteResult result = ConditionalList.Delete(ac, 1); // the ONHO queue block

        Assert.True(result.Success);
        Assert.Empty(ac.Queue.Blocks);
        // WAIT-taxi deferral + reaction-delay both remain.
        Assert.Equal(2, ac.DeferredDispatches.Count);
        Assert.Contains(ac.DeferredDispatches, d => !d.IsReactionDelay);
    }

    [Fact]
    public void Delete_All_RemovesQueueBlocksAndDeferrals_KeepsReactionDelay()
    {
        AircraftState ac = BuildAircraftWithMixedConditionals();

        ConditionalList.DeleteResult result = ConditionalList.Delete(ac, null);

        Assert.True(result.Success);
        Assert.Equal(2, result.DeletedCount); // ONHO block + WAIT-taxi deferral
        Assert.Empty(ac.Queue.Blocks);
        Assert.Single(ac.DeferredDispatches); // reaction-delay survives
        Assert.True(ac.DeferredDispatches[0].IsReactionDelay);
    }

    [Fact]
    public void Delete_OutOfRange_ReportsDeletableCount()
    {
        AircraftState ac = BuildAircraftWithMixedConditionals();

        ConditionalList.DeleteResult result = ConditionalList.Delete(ac, 9);

        Assert.False(result.Success);
        Assert.Equal(2, result.DeletableCount);
    }

    /// <summary>Two transmissions each running an applied block list both as [Active]; only the pending block is numbered.</summary>
    [Fact]
    public void ConditionalList_TwoRunningChains_TwoActiveEntries()
    {
        TestVnasData.EnsureInitialized();
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("SNS")!.Value;
        var ac = new AircraftState
        {
            Callsign = "EJA802",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(lat, lon), new TrueHeading(240), 14),
            TrueHeading = new TrueHeading(293),
            TrueTrack = new TrueHeading(293),
            Altitude = 3000,
            IndicatedAirspeed = 180,
            IsOnGround = false,
        };
        DispatchContext ctx = TestDispatch.Context(new SerializableRandom(42), validateDctFixes: false);
        foreach (string text in new[] { "CM 7000", "FH 329; DCT SHOEY" })
        {
            ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
            Assert.True(parsed.IsSuccess, parsed.Reason);
            CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, ac, ctx);
            Assert.True(result.Success, $"'{text}': {result.Message}");
        }

        List<string> lines = ConditionalList.ToLines(ac, 0);
        Assert.Equal(3, lines.Count);
        Assert.StartsWith("[Active] ", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("[Active] ", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("[1] ", lines[2], StringComparison.Ordinal);
        Assert.Contains("SHOEY", lines[2], StringComparison.OrdinalIgnoreCase);

        ConditionalList.DeleteResult deleted = ConditionalList.Delete(ac, 1);
        Assert.True(deleted.Success);
        List<string> after = ConditionalList.ToLines(ac, 0);
        Assert.Equal(2, after.Count);
        Assert.All(after, line => Assert.StartsWith("[Active] ", line, StringComparison.Ordinal));
    }

    // --- Items: what each entry waits on ---

    private const string Sns = "SNS";

    /// <summary>A B738 at 3,000 ft, 14 NM from SNS, with no phase.</summary>
    private static AircraftState MakeAirborne()
    {
        TestVnasData.EnsureInitialized();
        return new AircraftState
        {
            Callsign = "EJA802",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(PositionOf(Sns), new TrueHeading(240), 14),
            TrueHeading = new TrueHeading(293),
            TrueTrack = new TrueHeading(293),
            Altitude = 3000,
            IndicatedAirspeed = 180,
            IsOnGround = false,
        };
    }

    private static LatLon PositionOf(string fix)
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(fix)!.Value;
        return new LatLon(lat, lon);
    }

    private static void Dispatch(AircraftState ac, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        DispatchConditional(ac, parsed.Value!);
    }

    private static void DispatchConditional(AircraftState ac, CompoundCommand compound)
    {
        DispatchContext ctx = TestDispatch.Context(new SerializableRandom(42), validateDctFixes: false);
        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, ctx);
        Assert.True(result.Success, result.Message);
    }

    private static void Tick(AircraftState ac, int subTicks)
    {
        for (int i = 0; i < subTicks; i++)
        {
            FlightPhysics.Update(ac, 0.25);
        }
    }

    private static PendingCommandItem ItemFor(AircraftState ac, CommandBlock block, double now)
    {
        ConditionalEntry entry = Assert.Single(
            ConditionalList.Enumerate(ac),
            e => (e.QueueBlockIndex is { } index) && ReferenceEquals(ac.Queue.Blocks[index], block)
        );
        PendingCommandItem item = ConditionalList.Items(ac, now)[ConditionalList.Enumerate(ac).IndexOf(entry)];
        Assert.Equal(entry.Number, item.Number);
        return item;
    }

    private static string ReasonOf(AircraftState ac, CommandBlock block) => PendingCommandText.ReasonText(ItemFor(ac, block, 0), 0);

    private static void EnterPhase(AircraftState ac, bool idle)
    {
        ac.Phases = new PhaseList();
        ac.Phases.Add(new StubPhase(idle));
    }

    private static CompoundCommand Payload() => new([new ParsedBlock(null, [new ClimbMaintainCommand(5000)])]);

    /// <summary>A phase that does nothing, idle or not.</summary>
    private sealed class StubPhase(bool idle) : Phase
    {
        public override string Name => "Stub";

        public override bool IsIdleAwaitingCommands => idle;

        public override PhaseDto ToSnapshot() => throw new NotSupportedException();

        public override void OnStart(PhaseContext ctx) { }

        public override bool OnTick(PhaseContext ctx) => false;
    }

    [Fact]
    public void Items_AppliedFrontier_IsActive()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 270");

        PendingCommandItem item = Assert.Single(ConditionalList.Items(ac, 10));

        Assert.Equal(new PendingCommandItem(0, "active", ac.Queue.Blocks[0].NaturalDescription, null), item);
        Assert.Equal($"[Active] {item.Command}", PendingCommandText.Line(item, 10));
    }

    [Fact]
    public void Items_AppliedBehindARunningFrontier_IsActiveAndNumbered()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "DCT SNS; LV 030 SPD 230");
        CommandBlock speed = ac.Queue.Blocks[1];
        Tick(ac, 1);
        Assert.True(speed.IsApplied);

        PendingCommandItem item = ItemFor(ac, speed, 0);

        Assert.Equal(1, item.Number);
        Assert.Equal("active", item.Reason);
        Assert.Equal(speed.NaturalDescription, item.Command);
        Assert.Equal($"[1] active: {item.Command}", PendingCommandText.Line(item, 0));
    }

    [Fact]
    public void Items_AppliedWait_CountsDown_AndItsEndStaysFixed()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 293; WAIT 30; CM 080");
        CommandBlock wait = ac.Queue.Blocks[1];
        ac.Targets.TargetTrueHeading = null;
        for (int i = 0; (i < 40) && !wait.IsWaitCounting; i++)
        {
            Tick(ac, 1);
        }
        Assert.True(wait.IsApplied && wait.IsWaitCounting);

        PendingCommandItem before = ItemFor(ac, wait, 100);
        Assert.Equal("active", before.Reason);
        Assert.Equal(Math.Round(100 + wait.WaitRemainingSeconds, 2), before.FiresAtSeconds);

        Tick(ac, 4);
        Assert.Equal(before.FiresAtSeconds, ItemFor(ac, wait, 101).FiresAtSeconds);
    }

    [Fact]
    public void Items_AppliedWaitFrozenUnderAPhase_HasNoTimer()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 293; WAIT 30; CM 080");
        CommandBlock wait = ac.Queue.Blocks[1];
        ac.Targets.TargetTrueHeading = null;
        for (int i = 0; (i < 40) && !wait.IsWaitCounting; i++)
        {
            Tick(ac, 1);
        }
        Assert.True(wait.IsWaitCounting);
        double remaining = wait.WaitRemainingSeconds;

        EnterPhase(ac, idle: false);
        Tick(ac, 4);

        Assert.Equal(remaining, wait.WaitRemainingSeconds);
        Assert.False(wait.IsWaitCounting);
        Assert.Null(ItemFor(ac, wait, 100).FiresAtSeconds);
        Assert.Equal("active", ItemFor(ac, wait, 100).Reason);
    }

    [Fact]
    public void Items_AppliedDistanceWait_SaysTheMilesLeft()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 090; WAITD 5");
        CommandBlock wait = ac.Queue.Blocks[1];
        ac.Queue.Blocks[0].IsPassed = true;
        wait.IsApplied = true;
        wait.IsWaitCounting = true;
        wait.WaitRemainingDistanceNm = 2.4;

        PendingCommandItem item = ItemFor(ac, wait, 0);

        Assert.Equal("active, 2.4 nm left", item.Reason);
        Assert.Null(item.FiresAtSeconds);
        Assert.Equal($"[Active] 2.4 nm left: {item.Command}", PendingCommandText.Line(item, 0));
    }

    [Theory]
    [InlineData("LV 030 WAIT 30 FH 090", "in 0:30")]
    [InlineData("LV 030 WAITD 3 FH 090", "in 3 nm")]
    public void Items_TriggeredWaitCounting_SaysWhatIsLeft(string text, string reason)
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, text);
        CommandBlock block = ac.Queue.Blocks[0];
        Tick(ac, 1);

        Assert.False(block.IsApplied);
        Assert.True(block.IsWaitCounting);
        PendingCommandItem item = ItemFor(ac, block, 0);
        Assert.Equal(reason, PendingCommandText.ReasonText(item, 0));
        Assert.DoesNotContain("3,000 ft", item.Command);
    }

    [Fact]
    public void Items_WaitingForTheRelease()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "LV 060 CM 080");
        ac.Queue.Blocks[0].WaitingForRelease = true;

        Assert.Equal("for release", ReasonOf(ac, ac.Queue.Blocks[0]));
    }

    [Fact]
    public void Items_AfterRunwayCrossing_KeepsTheWholeDescription()
    {
        AircraftState ac = MakeGroundAircraft();
        var block = new CommandBlock
        {
            Trigger = new BlockTrigger { Type = BlockTriggerType.AfterRunwayCrossing },
            Commands = [new TrackedCommand { Type = TrackedCommandType.Immediate }],
            NaturalDescription = "Hold position: now",
        };
        ac.Queue.Blocks.Add(block);

        PendingCommandItem item = ItemFor(ac, block, 0);

        Assert.Equal("after crossing", item.Reason);
        Assert.Equal("Hold position: now", item.Command);
    }

    [Fact]
    public void Items_TriggeredBehindAnUntriggeredBlock_IsHeldByIt()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "DCT SHOEY; CM 080; AT SNS SPD 230");
        CommandBlock climb = ac.Queue.Blocks[1];
        CommandBlock speed = ac.Queue.Blocks[2];
        Tick(ac, 1);

        Assert.Equal("after active", ReasonOf(ac, climb));
        Assert.Equal("after [1], at SNS", ReasonOf(ac, speed));

        ac.Position = PositionOf(Sns);
        Tick(ac, 1);

        Assert.False(climb.IsApplied);
        Assert.False(speed.IsApplied);
    }

    [Fact]
    public void Items_AtAFixAheadOnTheRoute_IsNotHeld_BecauseSequencingTheFixFiresIt()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "DCT SNS SHOEY; CM 080; AT SNS SPD 230");
        CommandBlock climb = ac.Queue.Blocks[1];
        CommandBlock speed = ac.Queue.Blocks[2];
        Tick(ac, 1);

        Assert.Equal("after active", ReasonOf(ac, climb));
        Assert.Equal("at SNS", ReasonOf(ac, speed));

        TickUntilSequenced(ac, Sns);

        Assert.False(climb.IsApplied);
        Assert.True(speed.IsApplied);
    }

    [Fact]
    public void Items_DirectFinishedWithRouteLeft_LeavesTheList()
    {
        AircraftState ac = MakeAirborne();
        ac.FlightPlan.Route = "SNS SHOEY";
        Dispatch(ac, "DCT SNS; AT SHOEY SPD 230; CM 080");
        CommandBlock speed = ac.Queue.Blocks[1];
        CommandBlock climb = ac.Queue.Blocks[2];
        Tick(ac, 1);

        Assert.StartsWith("[Active] ", ConditionalList.ToLines(ac, 0)[0]);
        Assert.Equal("at SHOEY", ReasonOf(ac, speed));
        Assert.Equal("after [1]", ReasonOf(ac, climb));

        TickUntilSequenced(ac, Sns);

        Assert.Equal("SHOEY", Assert.Single(ac.Targets.NavigationRoute).Name);
        Assert.DoesNotContain(ConditionalList.ToLines(ac, 0), line => line.StartsWith("[Active]", StringComparison.Ordinal));
        Assert.Equal("at SHOEY", ReasonOf(ac, speed));
        Assert.Equal("after [1]", ReasonOf(ac, climb));
    }

    [Fact]
    public void Items_AtAFixAheadOnTheRoute_BehindAWaitOnTheSameFix_IsHeld()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "DCT SNS SHOEY; CM 080; AT SNS WAIT 30 FH 090; AT SNS SPD 230");
        CommandBlock wait = ac.Queue.Blocks[2];
        CommandBlock speed = ac.Queue.Blocks[3];
        Tick(ac, 1);

        Assert.Equal("after [1], at SNS", ReasonOf(ac, wait));
        Assert.Equal("after [1], at SNS", ReasonOf(ac, speed));

        TickUntilSequenced(ac, Sns);

        Assert.True(wait.TriggerMet);
        Assert.False(wait.IsApplied);
        Assert.False(speed.IsApplied);
    }

    private static void TickUntilSequenced(AircraftState ac, string fix)
    {
        for (int i = 0; (i < 4000) && ac.Targets.NavigationRoute.Exists(t => t.Name == fix); i++)
        {
            Tick(ac, 1);
        }

        Assert.DoesNotContain(ac.Targets.NavigationRoute, t => t.Name == fix);
    }

    [Theory]
    [InlineData("SNS", "at SNS")]
    [InlineData("SHOEY", "after [1], at SNS")]
    public void Items_AtAFixOfTheApproachBeingFlown_IsNotHeld(string approachFix, string reason)
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 090; CM 080; AT SNS SPD 230");
        LatLon position = PositionOf(approachFix);
        ac.Phases = new PhaseList();
        ac.Phases.Add(new ApproachNavigationPhase { Fixes = [new ApproachFix(approachFix, position.Lat, position.Lon)] });

        Assert.Equal(reason, ReasonOf(ac, ac.Queue.Blocks[2]));
    }

    /// <summary>
    /// A B738 taxiing KOAK C then B to 28R: entering B fires its block past the pending one; D is off the route, so it is
    /// never entered and its block is held.
    /// </summary>
    [Fact]
    public void Items_AtATaxiwayAheadOnTheTaxiRoute_IsNotHeld()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(groundData.GetLayout("OAK"));
        GroundNode start = Assert.IsType<GroundNode>(layout.FindIntersectionNode("A", "C"));
        GroundNode next = start.Edges.Where(e => (e is GroundEdge) && e.MatchesTaxiway("C")).Select(e => e.OtherNode(start)).Single();
        SimulationEngine engine = BareTaxiFirstStepHeadingTests.BuildOakEngine(groundData, AutoCrossRunwayMode.Off);
        var ac = new AircraftState
        {
            Callsign = "SWA1314",
            AircraftType = "B738",
            Position = start.Position,
            TrueHeading = new TrueHeading(GeoMath.BearingTo(start.Position, next.Position)),
            IsOnGround = true,
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new HoldingInPositionPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout));
        ac.Ground.Layout = layout;
        ac.Ground.CurrentTaxiway = "C";
        engine.World.AddAircraft(ac);
        CommandResult sent = engine.SendCommand(ac.Callsign, "TAXI C B 28R; CM 080; AT B SPD 5; AT D SPD 5");
        Assert.True(sent.Success, sent.Message);
        CommandBlock climb = Assert.Single(ac.Queue.Blocks, b => b.Trigger is null && !b.IsApplied);
        CommandBlock atB = Assert.Single(ac.Queue.Blocks, b => b.Trigger?.GroundTaxiwayName == "B");
        CommandBlock atD = Assert.Single(ac.Queue.Blocks, b => b.Trigger?.GroundTaxiwayName == "D");

        Assert.IsType<TaxiingPhase>(ac.Phases?.CurrentPhase);
        Assert.Equal("at taxi B", ReasonOf(ac, atB));
        Assert.Equal($"after [{ItemFor(ac, climb, 0).Number}], at taxi D", ReasonOf(ac, atD));

        for (int second = 0; (second < 300) && !atB.IsApplied; second++)
        {
            engine.TickOneSecond();
        }

        Assert.True(atB.IsApplied);
        Assert.False(climb.IsApplied);
        Assert.False(atD.IsApplied);
    }

    [Fact]
    public void Items_TriggeredBehindARunningBlock_IsNotHeld()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "DCT SHOEY; AT SNS SPD 230");
        CommandBlock speed = ac.Queue.Blocks[1];
        Tick(ac, 1);

        PendingCommandItem item = ItemFor(ac, speed, 0);
        Assert.Equal("at SNS", item.Reason);
        Assert.Equal(speed.NaturalDescription, $"At SNS: {item.Command}");
        Assert.Equal($"[1] at SNS: {item.Command}", PendingCommandText.Line(item, 0));

        ac.Position = PositionOf(Sns);
        Tick(ac, 1);

        Assert.True(speed.IsApplied);
    }

    [Fact]
    public void Items_TriggeredFrontier_HoldsALaterConditional_WithNoPhase()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "LV 090 FH 090; AT SNS SPD 230");
        CommandBlock speed = ac.Queue.Blocks[1];

        Assert.Equal("at 9,000 ft", ReasonOf(ac, ac.Queue.Blocks[0]));
        Assert.Equal("after [1], at SNS", ReasonOf(ac, speed));

        ac.Position = PositionOf(Sns);
        Tick(ac, 1);

        Assert.False(speed.IsApplied);
    }

    [Fact]
    public void Items_TriggeredFrontier_DoesNotHoldALaterConditional_DuringAPhase()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "LV 090 FH 090; AT SNS SPD 230");
        CommandBlock speed = ac.Queue.Blocks[1];
        EnterPhase(ac, idle: false);

        Assert.Equal("at SNS", ReasonOf(ac, speed));

        ac.Position = PositionOf(Sns);
        Tick(ac, 1);

        Assert.True(speed.IsApplied);
    }

    [Fact]
    public void Items_TriggerMetBehindACountingWait_NamesOnlyTheHolder()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "LV 030 WAIT 30 FH 090; LV 030 SPD 230");
        CommandBlock speed = ac.Queue.Blocks[1];
        Tick(ac, 1);

        Assert.True(speed.TriggerMet);
        Assert.False(speed.IsApplied);
        Assert.Equal("after [1]", ReasonOf(ac, speed));
    }

    [Fact]
    public void Items_TriggerMetAndNotHeld_IsNext()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "LV 060 FH 090");
        ac.Queue.Blocks[0].TriggerMet = true;

        Assert.Equal("next", ReasonOf(ac, ac.Queue.Blocks[0]));
    }

    [Fact]
    public void Items_UntriggeredBlocks_WaitOnTheNearestEarlierOneOfTheirChain()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "LV 090 SPD 230");
        Dispatch(ac, "FH 090; CM 080; DCT SHOEY");

        List<PendingCommandItem> items = ConditionalList.Items(ac, 0);

        Assert.Equal(["at 9,000 ft", "active", "after active", "after [2]"], items.Select(i => i.Reason));
        Assert.Equal([1, 0, 2, 3], items.Select(i => i.Number));
    }

    [Theory]
    [InlineData(false, "after Stub")]
    [InlineData(true, "next")]
    public void Items_UntriggeredFrontier_WaitsForAPhaseThatIsNotIdle(bool idle, string reason)
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 090; CM 080");
        ac.Queue.Blocks[0].IsPassed = true;
        EnterPhase(ac, idle);

        Assert.Equal(reason, ReasonOf(ac, ac.Queue.Blocks[1]));
    }

    [Fact]
    public void Items_UntriggeredBehindACompletedBlock_WaitsForThePhase()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 090; CM 080");
        CommandBlock climb = ac.Queue.Blocks[1];
        ac.Queue.Blocks[0].Commands.ForEach(c => c.IsComplete = true);
        EnterPhase(ac, idle: false);

        Assert.Equal("after Stub", ReasonOf(ac, climb));

        Tick(ac, 4);

        Assert.False(climb.IsApplied);
    }

    [Fact]
    public void Items_UntriggeredFrontier_WithNoPhase_IsNext()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 090; CM 080");
        ac.Queue.Blocks[0].IsPassed = true;

        Assert.Equal("next", ReasonOf(ac, ac.Queue.Blocks[1]));
    }

    [Fact]
    public void Items_FollowUpBlock_WaitsOnItsRadial()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "JRADO SNS270");
        CommandBlock followUp = Assert.Single(ac.Queue.Blocks, b => b.IsNavigationFollowUp);

        PendingCommandItem item = ItemFor(ac, followUp, 0);

        Assert.StartsWith("on ", item.Reason, StringComparison.Ordinal);
        Assert.EndsWith("270 radial", item.Reason, StringComparison.Ordinal);
        Assert.Equal("fly heading 270", item.Command);
    }

    public static TheoryData<BlockCondition, string> LabelledConditions =>
        new()
        {
            { new LevelCondition(6000), "at 6,000 ft" },
            { new DistanceFinalCondition(5), "at 5nm final" },
            { new OnHoldShortCondition(), "once holding short" },
            { new OnTheGoCondition(), "on the go" },
            { new OnHandoffCondition(), "on handoff" },
        };

    [Theory]
    [MemberData(nameof(LabelledConditions))]
    public void Items_EachCondition_ReadsAsItsLabel(BlockCondition condition, string reason)
    {
        AircraftState ac = MakeAirborne();
        DispatchConditional(ac, new CompoundCommand([new ParsedBlock(condition, [new ClimbMaintainCommand(8000)])]));

        Assert.Equal(reason, ReasonOf(ac, ac.Queue.Blocks[0]));
    }

    [Fact]
    public void Items_QueuedGiveWay_ReadsAsItsLabel()
    {
        AircraftState ac = MakeAirborne();
        DispatchConditional(
            ac,
            new CompoundCommand([
                new ParsedBlock(new LevelCondition(9000), [new FlyHeadingCommand(new MagneticHeading(270))]),
                new ParsedBlock(new GiveWayCondition("SWA123"), [new ClimbMaintainCommand(8000)]),
            ])
        );
        EnterPhase(ac, idle: false);

        Assert.Equal("after SWA123 passes", ReasonOf(ac, ac.Queue.Blocks[1]));
    }

    [Fact]
    public void Items_EveryTriggerType_HasAReason()
    {
        foreach (BlockTriggerType type in Enum.GetValues<BlockTriggerType>())
        {
            AircraftState ac = MakeAirborne();
            var block = new CommandBlock
            {
                Trigger = new BlockTrigger { Type = type },
                Commands = [new TrackedCommand { Type = TrackedCommandType.Immediate }],
                NaturalDescription = "Climb and maintain 8,000",
            };
            ac.Queue.Blocks.Add(block);

            PendingCommandItem item = ItemFor(ac, block, 0);

            Assert.False(string.IsNullOrWhiteSpace(item.Reason), type.ToString());
            Assert.Equal("Climb and maintain 8,000", item.Command);
        }
    }

    [Fact]
    public void Items_ARestoredConditional_KeepsItsReason()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "AT SNS SPD 230");
        PendingCommandItem before = Assert.Single(ConditionalList.Items(ac, 0));

        var restored = CommandBlock.FromSnapshot(ac.Queue.Blocks[0].ToSnapshot());
        ac.Queue.Blocks.Clear();
        ac.Queue.Blocks.Add(restored);

        Assert.Equal("at SNS", before.Reason);
        Assert.Equal(before, Assert.Single(ConditionalList.Items(ac, 0)));
    }

    [Fact]
    public void Items_DeferredWait_HasATimer_AndHidesReactionDelays()
    {
        AircraftState ac = BuildAircraftWithMixedConditionals();

        List<PendingCommandItem> items = ConditionalList.Items(ac, 10);

        Assert.Equal(2, items.Count);
        Assert.Equal("on handoff", items[0].Reason);
        Assert.Equal((2, "", 130.0), (items[1].Number, items[1].Reason, items[1].FiresAtSeconds));
        Assert.Equal($"[2] in 2:00: {items[1].Command}", PendingCommandText.Line(items[1], 10));
        Assert.Equal($"waiting: {items[1].Command}", ConditionalList.Enumerate(ac)[1].Description);
    }

    [Fact]
    public void Items_DeferredDistanceAndGiveWay()
    {
        AircraftState ac = MakeGroundAircraft();
        ac.DeferredDispatches.Add(new DeferredDispatch(Payload(), 2.4));
        ac.DeferredDispatches.Add(new DeferredDispatch(Payload(), "SWA123"));

        List<PendingCommandItem> items = ConditionalList.Items(ac, 10);

        Assert.Equal(["in 2.4 nm", "after SWA123 passes"], items.Select(i => i.Reason));
        Assert.All(items, i => Assert.Null(i.FiresAtSeconds));
    }

    [Fact]
    public void Items_ExpiredDeferral_WaitsForAPushback_ElseIsNext()
    {
        AircraftState ac = MakeGroundAircraft();
        ac.DeferredDispatches.Add(new DeferredDispatch(-3, Payload()));
        Assert.Equal("next", Assert.Single(ConditionalList.Items(ac, 10)).Reason);

        ac.Phases = new PhaseList();
        ac.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, 100),
                PlannedEnd = ac.Position,
                StartsAtStand = false,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );

        Assert.Equal("after pushback", Assert.Single(ConditionalList.Items(ac, 10)).Reason);
    }

    [Fact]
    public void Delete_DescribesTheEntryAsBefore()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "AT SNS SPD 230");
        ac.DeferredDispatches.Add(new DeferredDispatch(120, Payload()));
        ac.DeferredDispatches.Add(new DeferredDispatch(Payload(), "SWA123"));
        string payload = CommandDescriber.DescribeNatural(new ClimbMaintainCommand(5000));
        string conditional = ac.Queue.Blocks[0].NaturalDescription;

        Assert.StartsWith("At SNS: ", conditional, StringComparison.Ordinal);
        Assert.Equal($"behind SWA123: {payload}", ConditionalList.Delete(ac, 3).Description);
        Assert.Equal($"waiting: {payload}", ConditionalList.Delete(ac, 2).Description);
        Assert.Equal(conditional, ConditionalList.Delete(ac, 1).Description);
    }

    [Theory]
    [InlineData(42.0, 0.0, "in 0:42")]
    [InlineData(120.0, 0.0, "in 2:00")]
    [InlineData(4500.0, 0.0, "in 75:00")]
    [InlineData(42.25, 1.0, "in 0:42")]
    [InlineData(42.0, 50.0, "in 0:00")]
    public void ReasonText_FormatsTheTimeLeft(double firesAt, double now, string expected) =>
        Assert.Equal(expected, PendingCommandText.ReasonText(new PendingCommandItem(1, "", "x", firesAt), now));

    [Fact]
    public void ActiveTimer_ReadsAsTimeLeft()
    {
        var item = new PendingCommandItem(0, "active", "Wait 30 seconds", 42);

        Assert.Equal("active, 0:12 left", PendingCommandText.ReasonText(item, 30));
        Assert.Equal("[Active] 0:12 left: Wait 30 seconds", PendingCommandText.Line(item, 30));
    }

    // --- Items: ground events and phase reasons ---

    private const string Oakland = "OAK";

    private static CompoundCommand Parse(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return parsed.Value!;
    }

    private static (SimulationEngine Engine, AirportGroundLayout Layout, AircraftState Aircraft) SpawnOnC()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(groundData.GetLayout(Oakland));
        GroundNode start = Assert.IsType<GroundNode>(layout.FindIntersectionNode("G", "C"));
        GroundNode toward = Assert.IsType<GroundNode>(layout.FindIntersectionNode("H", "C"));
        GroundNode next = start
            .Edges.Where(e => (e is GroundEdge) && e.MatchesTaxiway("C"))
            .Select(e => e.OtherNode(start))
            .OrderBy(n => GeoMath.DistanceNm(n.Position, toward.Position))
            .First();
        SimulationEngine engine = BareTaxiFirstStepHeadingTests.BuildOakEngine(groundData, AutoCrossRunwayMode.Off);
        var ac = new AircraftState
        {
            Callsign = "SWA1314",
            AircraftType = "B738",
            Position = start.Position,
            TrueHeading = new TrueHeading(GeoMath.BearingTo(start.Position, next.Position)),
            IsOnGround = true,
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new HoldingInPositionPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout));
        ac.Ground.Layout = layout;
        ac.Ground.CurrentTaxiway = "G";
        engine.World.AddAircraft(ac);
        return (engine, layout, ac);
    }

    private static (SimulationEngine Engine, AirportGroundLayout Layout, AircraftState Aircraft) SpawnOnB()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(groundData.GetLayout(Oakland));
        List<GroundNode> bar28R = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28R", "B");
        List<GroundNode> bar28L = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28L", "B");
        GroundNode nearBar28R = bar28R.OrderByDescending(node => GeoMath.DistanceNm(node.Position, bar28L[0].Position)).First();
        GroundNode start = nearBar28R
            .Edges.Where(edge => string.Equals(edge.TaxiwayName, "B", StringComparison.OrdinalIgnoreCase))
            .Select(edge => edge.OtherNode(nearBar28R))
            .OrderByDescending(node => GeoMath.DistanceNm(node.Position, bar28L[0].Position))
            .First();
        SimulationEngine engine = BareTaxiFirstStepHeadingTests.BuildOakEngine(groundData, AutoCrossRunwayMode.Off);
        var ac = new AircraftState
        {
            Callsign = "N346G",
            AircraftType = "C560",
            Position = start.Position,
            TrueHeading = new TrueHeading(GeoMath.BearingTo(start.Position, nearBar28R.Position)),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = Oakland,
                Destination = Oakland,
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(1500),
            },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new HoldingInPositionPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout));
        ac.Ground.Layout = layout;
        ac.Ground.CurrentTaxiway = "B";
        engine.World.AddAircraft(ac);
        return (engine, layout, ac);
    }

    private static bool TickEngineUntil(SimulationEngine engine, AircraftState ac, Func<AircraftState, bool> condition, int maxSeconds)
    {
        for (int second = 0; second < maxSeconds; second++)
        {
            if (condition(ac))
            {
                return true;
            }

            engine.TickOneSecond();
        }

        return condition(ac);
    }

    private static bool TickAircraftUntil(AircraftState ac, Func<AircraftState, bool> condition, int maxSubTicks)
    {
        for (int i = 0; i < maxSubTicks; i++)
        {
            if (condition(ac))
            {
                return true;
            }

            Tick(ac, 1);
        }

        return condition(ac);
    }

    private static (string Token, GroundNode Node) FindIntersectionOn(AirportGroundLayout layout, TaxiRoute route, LatLon near, string onTaxiway)
    {
        (string Token, GroundNode Node, int SegmentIndex)? best = null;
        foreach (string other in layout.AllTaxiwayNames)
        {
            (string Token, GroundNode Node, int SegmentIndex)? found = IntersectionOnRoute(layout, route, near, onTaxiway, other);
            if ((found is { } candidate) && ((best is null) || (candidate.SegmentIndex < best.Value.SegmentIndex)))
            {
                best = candidate;
            }
        }

        return best is { } nearest
            ? (nearest.Token, nearest.Node)
            : throw new InvalidOperationException($"no intersection token on taxiway {onTaxiway}");
    }

    private static (string Token, GroundNode Node, int SegmentIndex)? IntersectionOnRoute(
        AirportGroundLayout layout,
        TaxiRoute route,
        LatLon near,
        string onTaxiway,
        string other
    )
    {
        if (!other.All(char.IsLetterOrDigit) || string.Equals(other, onTaxiway, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (layout.FindIntersectionNode(other, onTaxiway, near) is not { } node)
        {
            return null;
        }

        int index = route.Segments.FindIndex(s =>
            (s.ToNodeId == node.Id) && string.Equals(s.TaxiwayName, onTaxiway, StringComparison.OrdinalIgnoreCase)
        );
        return (index < 0) || RouteUsesTaxiwayBefore(route, other, index) ? null : ($"{other}/{onTaxiway}", node, index);
    }

    private static bool RouteUsesTaxiwayBefore(TaxiRoute route, string taxiway, int segmentIndex) =>
        route.Segments.Take(segmentIndex + 1).Any(s => string.Equals(s.TaxiwayName, taxiway, StringComparison.OrdinalIgnoreCase));

    private static (string Name, GroundNode Node) FindFarParking(AirportGroundLayout layout)
    {
        IEnumerable<GroundNode> candidates = layout
            .Nodes.Values.Where(n =>
                (n.Type == GroundNodeType.Parking)
                && !string.IsNullOrEmpty(n.Name)
                && n.Name.All(char.IsLetterOrDigit)
                && (layout.FindParkingByName(n.Name)?.Id == n.Id)
            )
            .OrderBy(n => n.Position.Lat);
        GroundNode? node = candidates.FirstOrDefault();
        if (node?.Name is not { } name)
        {
            throw new InvalidOperationException("no parking node");
        }

        return (name, node);
    }

    [Fact]
    public void Items_TriggeredTaxiwayWait_HoldsALaterIntersectionTriggerOnTheSameEvent()
    {
        (SimulationEngine engine, AirportGroundLayout layout, AircraftState ac) = SpawnOnC();
        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI C F");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = Assert.IsType<TaxiRoute>(ac.Ground.AssignedTaxiRoute);
        (string token, GroundNode node) = FindIntersectionOn(layout, route, ac.Position, "C");

        DispatchConditional(ac, Parse($"AT C WAIT 60 SPD 5; AT {token} SPD 10"));
        CommandBlock wait = Assert.Single(ac.Queue.Blocks, b => b.IsWaitBlock && b.Trigger?.GroundTaxiwayName == "C");
        CommandBlock second = Assert.Single(ac.Queue.Blocks, b => !b.IsWaitBlock && b.Trigger?.GroundNodeId == node.Id);
        int waitNumber = ItemFor(ac, wait, 0).Number;
        string expected = $"after [{waitNumber}], at intersection {token}";

        Assert.Equal(expected, ReasonOf(ac, second));

        Assert.True(TickEngineUntil(engine, ac, _ => wait.IsWaitCounting, 400), "the taxiway WAIT never started counting");
        Assert.Equal(expected, ReasonOf(ac, second));

        int segmentIndex = route.Segments.FindIndex(s => s.ToNodeId == node.Id);
        Assert.True(TickEngineUntil(engine, ac, _ => route.CurrentSegmentIndex > segmentIndex, 400), "the intersection was never passed");
        Assert.True(wait.IsWaitCounting, "the WAIT finished before the intersection was passed");
        Assert.True(second.TriggerMet);
        Assert.False(second.IsApplied);
    }

    [Fact]
    public void Items_TriggeredNodeWait_DoesNotHoldATaxiwayEnteredBeforeTheNode()
    {
        (SimulationEngine engine, AirportGroundLayout layout, AircraftState ac) = SpawnOnC();
        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI C F");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = Assert.IsType<TaxiRoute>(ac.Ground.AssignedTaxiRoute);
        (string token, GroundNode node) = FindIntersectionOn(layout, route, ac.Position, "C");

        DispatchConditional(ac, Parse($"AT {token} WAIT 60 SPD 5; AT C SPD 10"));
        CommandBlock wait = Assert.Single(ac.Queue.Blocks, b => b.IsWaitBlock && b.Trigger?.GroundNodeId == node.Id);
        CommandBlock second = Assert.Single(ac.Queue.Blocks, b => !b.IsWaitBlock && b.Trigger?.GroundTaxiwayName == "C");

        Assert.Equal("at taxi C", ReasonOf(ac, second));
        Assert.True(TickEngineUntil(engine, ac, _ => second.IsApplied, 400), "the taxiway block never fired");
        Assert.False(wait.IsApplied);
    }

    [Fact]
    public void Items_IntersectionAhead_BehindPendingClimb_IsNotHeld()
    {
        (SimulationEngine engine, AirportGroundLayout layout, AircraftState ac) = SpawnOnC();
        CommandResult taxi = engine.SendCommand(ac.Callsign, "TAXI C F");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = Assert.IsType<TaxiRoute>(ac.Ground.AssignedTaxiRoute);
        (string token, GroundNode node) = FindIntersectionOn(layout, route, ac.Position, "C");

        CommandResult chain = engine.SendCommand(ac.Callsign, $"TAXI C F; CM 080; AT {token} SPD 10");
        Assert.True(chain.Success, chain.Message);
        CommandBlock climb = Assert.Single(ac.Queue.Blocks, b => b.Trigger is null && !b.IsApplied);
        CommandBlock at = Assert.Single(ac.Queue.Blocks, b => b.Trigger?.GroundNodeId == node.Id);
        Assert.Equal(climb.TransmissionId, at.TransmissionId);

        Assert.Equal($"at intersection {token}", ReasonOf(ac, at));
        Assert.True(TickEngineUntil(engine, ac, _ => at.IsApplied, 400), "the intersection block never fired");
        Assert.False(climb.IsApplied);
    }

    [Fact]
    public void Items_OffRouteParkingBehindPendingClimb_IsHeldAndNeverFires()
    {
        (SimulationEngine engine, AirportGroundLayout layout, AircraftState ac) = SpawnOnC();
        (string name, GroundNode node) = FindFarParking(layout);
        CommandResult taxi = engine.SendCommand(ac.Callsign, $"TAXI C F; CM 080; AT @{name} SPD 5");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = Assert.IsType<TaxiRoute>(ac.Ground.AssignedTaxiRoute);
        Assert.DoesNotContain(route.Segments, s => s.ToNodeId == node.Id);
        CommandBlock climb = Assert.Single(ac.Queue.Blocks, b => b.Trigger is null && !b.IsApplied);
        CommandBlock at = Assert.Single(ac.Queue.Blocks, b => b.Trigger?.GroundNodeId == node.Id);
        int climbNumber = ItemFor(ac, climb, 0).Number;

        Assert.Equal($"after [{climbNumber}], at parking {name}", ReasonOf(ac, at));
        Assert.True(
            TickEngineUntil(
                engine,
                ac,
                a => (a.Phases?.CurrentPhase is not TaxiingPhase) || (route.CurrentSegmentIndex >= route.Segments.Count),
                600
            ),
            "the taxi never finished"
        );
        Assert.False(at.TriggerMet);
        Assert.False(at.IsApplied);
    }

    [Fact]
    public void Items_TaxiwayBeyondClearedCrossing_IsNotHeldDuringAndAfterCrossing()
    {
        (SimulationEngine engine, _, AircraftState ac) = SpawnOnB();
        CommandResult sent = engine.SendCommand(ac.Callsign, "TAXI B W 30 CROSS 28R 28L; CM 080; AT W SPD 5");
        Assert.True(sent.Success, sent.Message);
        CommandBlock climb = Assert.Single(ac.Queue.Blocks, b => b.Trigger is null && !b.IsApplied);
        CommandBlock atW = Assert.Single(ac.Queue.Blocks, b => b.Trigger?.GroundTaxiwayName == "W");

        Assert.IsType<TaxiingPhase>(ac.Phases?.CurrentPhase);
        Assert.Equal("at taxi W", ReasonOf(ac, atW));

        Assert.True(TickEngineUntil(engine, ac, a => a.Phases?.CurrentPhase is CrossingRunwayPhase, 300), "never entered the crossing");
        Assert.Equal("at taxi W", ReasonOf(ac, atW));

        Assert.True(TickEngineUntil(engine, ac, a => a.Phases?.CurrentPhase is TaxiingPhase, 300), "never left the crossing into a taxiing phase");
        Assert.Equal("at taxi W", ReasonOf(ac, atW));

        Assert.True(TickEngineUntil(engine, ac, _ => atW.IsApplied, 600), "the taxiway block never fired");
        Assert.False(climb.IsApplied);
        Assert.Equal("W", ac.Ground.CurrentTaxiway, ignoreCase: true);
    }

    [Fact]
    public void Items_TaxiwayBeyondHeldBar_IsNotHeldWhileHoldingShort()
    {
        (SimulationEngine engine, _, AircraftState ac) = SpawnOnB();
        CommandResult sent = engine.SendCommand(ac.Callsign, "TAXI B W 30; CM 080; AT W SPD 5");
        Assert.True(sent.Success, sent.Message);
        CommandBlock climb = Assert.Single(ac.Queue.Blocks, b => b.Trigger is null && !b.IsApplied);
        CommandBlock atW = Assert.Single(ac.Queue.Blocks, b => b.Trigger?.GroundTaxiwayName == "W");

        Assert.True(TickEngineUntil(engine, ac, a => a.Phases?.CurrentPhase is HoldingShortPhase, 300), "never held short");
        Assert.Equal("at taxi W", ReasonOf(ac, atW));
        Assert.False(atW.IsApplied);
        Assert.False(climb.IsApplied);
    }

    [Fact]
    public void Items_AtFixOfClearanceLimitDirect_BehindPendingClimb_IsHeld()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 270; CM 080; AT SNS SPD 230");
        ac.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = Sns,
                Position = PositionOf(Sns),
                IsClearanceLimitDirect = true,
            }
        );
        CommandBlock climb = Assert.Single(ac.Queue.Blocks, b => b.Trigger is null && !b.IsApplied);
        CommandBlock at = Assert.Single(ac.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.ReachFix);

        Assert.Single(ac.Targets.NavigationRoute, t => t.IsClearanceLimitDirect && (t.Name == Sns));
        Assert.Equal($"after [{ItemFor(ac, climb, 0).Number}], at SNS", ReasonOf(ac, at));
        Tick(ac, 4);
        Assert.False(at.IsApplied);
    }

    private static void EnterHoldingPhase(AircraftState ac)
    {
        ac.Phases = new PhaseList();
        ac.Phases.Add(new HoldingInPositionPhase());
    }

    private static void EnterApproachPhase(AircraftState ac)
    {
        ac.Phases = new PhaseList();
        ac.Phases.Add(new ApproachNavigationPhase { Fixes = [] });
    }

    [Fact]
    public void Items_UntriggeredBehindAnAppliedSpeed_UnderNonIdlePhase_WaitsForPhase()
    {
        AircraftState ac = MakeAirborne();
        ac.Altitude = 2000;
        ac.IndicatedAirspeed = 250;
        EnterApproachPhase(ac);
        Dispatch(ac, "SPD 180; CM 030");
        CommandBlock speed = Assert.Single(ac.Queue.Blocks, b => b.Commands.Any(c => c.Type == TrackedCommandType.Speed));
        CommandBlock climb = Assert.Single(ac.Queue.Blocks, b => b.Commands.Any(c => c.Type == TrackedCommandType.Altitude));

        Assert.True(speed.IsApplied);
        Assert.Equal("after ApproachNav", ReasonOf(ac, climb));
        Assert.True(TickAircraftUntil(ac, a => a.Targets.TargetSpeed is null, 400), "the speed was never reached");
        Assert.False(climb.IsApplied);
    }

    [Fact]
    public void Items_UntriggeredBehindAnAppliedSpeed_WithNoPhase_IsAfterActive()
    {
        AircraftState ac = MakeAirborne();
        ac.Altitude = 2000;
        ac.IndicatedAirspeed = 250;
        Dispatch(ac, "SPD 180; CM 030");
        CommandBlock speed = Assert.Single(ac.Queue.Blocks, b => b.Commands.Any(c => c.Type == TrackedCommandType.Speed));
        CommandBlock climb = Assert.Single(ac.Queue.Blocks, b => b.Commands.Any(c => c.Type == TrackedCommandType.Altitude));

        Assert.True(speed.IsApplied);
        Assert.Equal("after active", ReasonOf(ac, climb));
        Assert.True(TickAircraftUntil(ac, _ => climb.IsApplied, 800), "the climb never applied after the speed completed");
    }

    [Fact]
    public void Items_UntriggeredBehindAnAppliedSpeed_UnderIdlePhase_IsNext()
    {
        AircraftState ac = MakeGroundAircraft();
        Dispatch(ac, "SPD 10; HOLD");
        CommandBlock speed = ac.Queue.Blocks[0];
        CommandBlock hold = ac.Queue.Blocks[1];
        EnterHoldingPhase(ac);

        Assert.True(speed.IsApplied);
        Assert.False(hold.IsApplied);
        Assert.Equal("next", ReasonOf(ac, hold));

        Tick(ac, 1);

        Assert.True(hold.IsApplied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Items_TriggeredWaitCounting_SurvivesSnapshot(bool withPhase)
    {
        AircraftState ac = MakeAirborne();
        if (withPhase)
        {
            EnterHoldingPhase(ac);
        }

        Dispatch(ac, "LV 030 WAIT 30 FH 090; LV 030 SPD 230");
        CommandBlock wait = ac.Queue.Blocks[0];
        CommandBlock held = ac.Queue.Blocks[1];
        Tick(ac, 1);
        Assert.True(wait.IsWaitCounting);
        Assert.True(wait.TriggerMet);
        Assert.False(held.IsApplied);

        List<PendingCommandItem> before = ConditionalList.Items(ac, 100);
        PendingCommandItem waitItem = ItemFor(ac, wait, 100);
        PendingCommandItem heldItem = ItemFor(ac, held, 100);
        Assert.NotNull(waitItem.FiresAtSeconds);
        Assert.Null(heldItem.FiresAtSeconds);
        Assert.Equal("after [1]", heldItem.Reason);

        var restored = AircraftState.FromSnapshot(ac.ToSnapshot(), null);
        Assert.Equal(before, ConditionalList.Items(restored, 100));
    }

    [Fact]
    public void Items_AppliedWaitFrozenUnderAPhase_StaysWithoutTimerAfterSnapshot()
    {
        AircraftState ac = MakeAirborne();
        Dispatch(ac, "FH 293; WAIT 30; CM 080");
        CommandBlock wait = ac.Queue.Blocks[1];
        ac.Targets.TargetTrueHeading = null;
        for (int i = 0; (i < 40) && !wait.IsWaitCounting; i++)
        {
            Tick(ac, 1);
        }

        Assert.True(wait.IsWaitCounting);
        double remaining = wait.WaitRemainingSeconds;
        EnterHoldingPhase(ac);
        Tick(ac, 4);

        Assert.False(wait.IsWaitCounting);
        Assert.Equal(remaining, wait.WaitRemainingSeconds);
        Assert.Null(ItemFor(ac, wait, 100).FiresAtSeconds);

        var restored = AircraftState.FromSnapshot(ac.ToSnapshot(), null);
        CommandBlock restoredWait = Assert.Single(restored.Queue.Blocks, b => b.IsWaitBlock);
        Assert.False(restoredWait.IsWaitCounting);
        Assert.Equal(remaining, restoredWait.WaitRemainingSeconds);
        Assert.Null(ItemFor(restored, restoredWait, 100).FiresAtSeconds);
        Assert.Equal("active", ItemFor(restored, restoredWait, 100).Reason);
    }
}
