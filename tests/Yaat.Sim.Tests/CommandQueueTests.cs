using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests;

public class CommandQueueTests
{
    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static AircraftState MakeAircraft(LatLon? position = null, double heading = 090, double altitude = 10_000)
    {
        LatLon pos = position ?? new LatLon(37.7, -122.2);
        return new AircraftState
        {
            Callsign = "TST01",
            AircraftType = "B738",
            Position = pos,
            TrueHeading = new TrueHeading(heading),
            Altitude = altitude,
            IndicatedAirspeed = 250,
            IsOnGround = false,
        };
    }

    private static CommandBlock ImmediateBlock(Func<AircraftState, bool, CommandResult>? applyAction = null) =>
        new() { Commands = [new TrackedCommand { Type = TrackedCommandType.Immediate }], ApplyAction = applyAction };

    private static CommandBlock TriggeredBlock(BlockTrigger trigger, Func<AircraftState, bool, CommandResult>? applyAction = null) =>
        new()
        {
            Trigger = trigger,
            Commands = [new TrackedCommand { Type = TrackedCommandType.Immediate }],
            ApplyAction = applyAction,
        };

    // -------------------------------------------------------------------------
    // Trigger Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void NullTrigger_AppliesImmediately()
    {
        AircraftState ac = MakeAircraft();
        ac.Queue.Blocks.Add(ImmediateBlock());

        FlightPhysics.Update(ac, 1.0);

        Assert.True(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void ReachAltitude_NotMet_WhenFarFromTarget()
    {
        AircraftState ac = MakeAircraft(altitude: 5_000);
        ac.Queue.Blocks.Add(TriggeredBlock(new BlockTrigger { Type = BlockTriggerType.ReachAltitude, Altitude = 10_000 }));

        FlightPhysics.Update(ac, 1.0);

        Assert.False(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void ReachAltitude_Met_WhenWithinSnapRange()
    {
        // AltitudeSnapFt = 10.0 — diff of 5 ft is within range
        AircraftState ac = MakeAircraft(altitude: 9_995);
        ac.Queue.Blocks.Add(TriggeredBlock(new BlockTrigger { Type = BlockTriggerType.ReachAltitude, Altitude = 10_000 }));

        FlightPhysics.Update(ac, 1.0);

        Assert.True(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void ReachFix_NotMet_WhenFar()
    {
        // Aircraft at 37.7/-122.2; fix at 38.5/-122.2 — roughly 48nm apart
        AircraftState ac = MakeAircraft(new LatLon(37.7, -122.2));
        ac.Queue.Blocks.Add(
            TriggeredBlock(
                new BlockTrigger
                {
                    Type = BlockTriggerType.ReachFix,
                    FixLat = 38.5,
                    FixLon = -122.2,
                }
            )
        );

        FlightPhysics.Update(ac, 1.0);

        Assert.False(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void ReachFix_Met_WhenWithinHalfNm()
    {
        // NavArrivalNm = 0.5 — place fix 0.4nm north of aircraft (0.4/60 ≈ 0.00667°)
        AircraftState ac = MakeAircraft(new LatLon(37.7, -122.2));
        double fixLat = ac.Position.Lat + (0.4 / 60.0);
        ac.Queue.Blocks.Add(
            TriggeredBlock(
                new BlockTrigger
                {
                    Type = BlockTriggerType.ReachFix,
                    FixLat = fixLat,
                    FixLon = -122.2,
                }
            )
        );

        FlightPhysics.Update(ac, 1.0);

        Assert.True(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void InterceptRadial_Met_WhenWithin3Degrees()
    {
        // Fix at 37.5/-122.2. Aircraft due north of fix at 37.7/-122.2.
        // Bearing from fix to aircraft ≈ 000°. Radial 001° → diff = 1° < 3°.
        AircraftState ac = MakeAircraft(new LatLon(37.7, -122.2));
        ac.Queue.Blocks.Add(
            TriggeredBlock(
                new BlockTrigger
                {
                    Type = BlockTriggerType.InterceptRadial,
                    FixLat = 37.5,
                    FixLon = -122.2,
                    TrueRadial = 001,
                }
            )
        );

        FlightPhysics.Update(ac, 1.0);

        Assert.True(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void InterceptRadial_NotMet_WhenFarFromRadial()
    {
        // Fix at 37.5/-122.2. Aircraft due north → bearing ≈ 000°. Radial 090° → diff = 90° >> 3°.
        AircraftState ac = MakeAircraft(new LatLon(37.7, -122.2));
        ac.Queue.Blocks.Add(
            TriggeredBlock(
                new BlockTrigger
                {
                    Type = BlockTriggerType.InterceptRadial,
                    FixLat = 37.5,
                    FixLon = -122.2,
                    TrueRadial = 090,
                }
            )
        );

        FlightPhysics.Update(ac, 1.0);

        Assert.False(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void GiveWay_Met_WhenTargetGone()
    {
        // No aircraftLookup provided → trigger resolves to true
        AircraftState ac = MakeAircraft();
        ac.IsOnGround = true;
        ac.Queue.Blocks.Add(TriggeredBlock(new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = "OTHER" }));

        FlightPhysics.Update(ac, 1.0);

        Assert.True(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void GiveWay_Met_WhenTargetAirborne()
    {
        AircraftState ac = MakeAircraft(new LatLon(37.7, -122.2));
        ac.IsOnGround = true;

        AircraftState target = MakeAircraft(new LatLon(37.7001, -122.2));
        target.Callsign = "OTHER";
        target.IsOnGround = false; // airborne — no ground conflict

        var lookup = new Dictionary<string, AircraftState> { ["OTHER"] = target };

        ac.Queue.Blocks.Add(TriggeredBlock(new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = "OTHER" }));

        FlightPhysics.Update(ac, 1.0, s => lookup.GetValueOrDefault(s));

        Assert.True(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void GiveWay_Met_WhenTargetFarAheadSameDirection()
    {
        // Both heading 090. Target is 0.5nm east (ahead) and moving the same
        // direction — it has cleared us and is leaving. Condition met.
        AircraftState ac = MakeAircraft(new LatLon(37.7, -122.2));
        ac.TrueHeading = new TrueHeading(090);
        ac.IndicatedAirspeed = 0;
        ac.IsOnGround = true;

        double lonOffset = 0.5 / (60.0 * Math.Cos(37.7 * Math.PI / 180.0));
        AircraftState target = MakeAircraft(new LatLon(37.7, -122.2 + lonOffset));
        target.Callsign = "OTHER";
        target.TrueHeading = new TrueHeading(090);
        target.IsOnGround = true;

        var lookup = new Dictionary<string, AircraftState> { ["OTHER"] = target };

        ac.Queue.Blocks.Add(TriggeredBlock(new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = "OTHER" }));

        FlightPhysics.Update(ac, 1.0, s => lookup.GetValueOrDefault(s));

        Assert.True(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void GiveWay_NotMet_WhenClose_SameDirection_TargetBehind()
    {
        // Both heading 090. Target is due west (behind us) → bearingDiff = 270° → diffToTarget = 180° > 90° → NOT met.
        // GS=0 so aircraft does not move during the update, keeping the target within 0.1nm.
        AircraftState ac = MakeAircraft(new LatLon(37.7, -122.2));
        ac.TrueHeading = new TrueHeading(090);
        ac.IndicatedAirspeed = 0;
        ac.IsOnGround = true;

        // Place target 0.05nm west: lon diff = 0.05 / (60 * cos(37.7°))
        double lonOffset = 0.05 / (60.0 * Math.Cos(37.7 * Math.PI / 180.0));
        AircraftState target = MakeAircraft(new LatLon(37.7, -122.2 - lonOffset));
        target.Callsign = "OTHER";
        target.TrueHeading = new TrueHeading(090);
        target.IsOnGround = true;

        var lookup = new Dictionary<string, AircraftState> { ["OTHER"] = target };

        ac.Queue.Blocks.Add(TriggeredBlock(new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = "OTHER" }));

        FlightPhysics.Update(ac, 1.0, s => lookup.GetValueOrDefault(s));

        Assert.False(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void GiveWay_Met_WhenClose_SameDirection_TargetAhead()
    {
        // Both heading 090. Target is due east (ahead of us) → bearingDiff = 090° → diffToTarget = 0° < 90° → met.
        // GS=0 so aircraft does not move during the update, keeping the target within 0.1nm.
        AircraftState ac = MakeAircraft(new LatLon(37.7, -122.2));
        ac.TrueHeading = new TrueHeading(090);
        ac.IndicatedAirspeed = 0;
        ac.IsOnGround = true;

        // Place target 0.05nm east
        double lonOffset = 0.05 / (60.0 * Math.Cos(37.7 * Math.PI / 180.0));
        AircraftState target = MakeAircraft(new LatLon(37.7, -122.2 + lonOffset));
        target.Callsign = "OTHER";
        target.TrueHeading = new TrueHeading(090);
        target.IsOnGround = true;

        var lookup = new Dictionary<string, AircraftState> { ["OTHER"] = target };

        ac.Queue.Blocks.Add(TriggeredBlock(new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = "OTHER" }));

        FlightPhysics.Update(ac, 1.0, s => lookup.GetValueOrDefault(s));

        Assert.True(ac.Queue.Blocks[0].IsApplied);
    }

    [Fact]
    public void DistanceFinal_NotMet_WhenNoRunway()
    {
        // Phases is null → IsDistanceFinalMet returns false
        AircraftState ac = MakeAircraft();
        ac.Phases = null;
        ac.Queue.Blocks.Add(TriggeredBlock(new BlockTrigger { Type = BlockTriggerType.DistanceFinal, DistanceFinalNm = 5.0 }));

        FlightPhysics.Update(ac, 1.0);

        Assert.False(ac.Queue.Blocks[0].IsApplied);
    }

    // -------------------------------------------------------------------------
    // Completion Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void ImmediateCommand_CompletesInstantly()
    {
        AircraftState ac = MakeAircraft();
        var cmd = new TrackedCommand { Type = TrackedCommandType.Immediate };
        ac.Queue.Blocks.Add(new CommandBlock { Commands = [cmd] });

        FlightPhysics.Update(ac, 1.0);

        Assert.True(cmd.IsComplete);
    }

    [Fact]
    public void HeadingCommand_Completes_WhenNoTargetHeading()
    {
        // Block is applied on tick 1; completion is evaluated on tick 2.
        AircraftState ac = MakeAircraft();
        ac.Targets.TargetTrueHeading = null;
        var cmd = new TrackedCommand { Type = TrackedCommandType.Heading };
        ac.Queue.Blocks.Add(new CommandBlock { Commands = [cmd] });

        FlightPhysics.Update(ac, 1.0);
        FlightPhysics.Update(ac, 1.0);

        Assert.True(cmd.IsComplete);
    }

    [Fact]
    public void WaitSeconds_DecrementsByDelta()
    {
        // Tick 1: block applied (Wait starts). Ticks 2-4: completion evaluated each tick.
        // WaitRemainingSeconds: 3.0 → 2.0 → 1.0 → 0.0 (complete on tick 4).
        AircraftState ac = MakeAircraft();
        var cmd = new TrackedCommand { Type = TrackedCommandType.Wait };
        var block = new CommandBlock
        {
            Commands = [cmd],
            IsWaitBlock = true,
            WaitRemainingSeconds = 3.0,
        };
        ac.Queue.Blocks.Add(block);

        // Tick 1: apply block
        FlightPhysics.Update(ac, 1.0);
        Assert.False(cmd.IsComplete);

        // Tick 2: 3.0 - 1.0 = 2.0 → still incomplete
        FlightPhysics.Update(ac, 1.0);
        Assert.False(cmd.IsComplete);
        Assert.True(block.WaitRemainingSeconds > 0);

        // Tick 3: 2.0 - 1.0 = 1.0 → still incomplete
        FlightPhysics.Update(ac, 1.0);
        Assert.False(cmd.IsComplete);

        // Tick 4: 1.0 - 1.0 = 0.0 → complete
        FlightPhysics.Update(ac, 1.0);
        Assert.True(cmd.IsComplete);
    }

    [Fact]
    public void WaitDistance_DecrementsByGroundSpeed()
    {
        // On-ground aircraft: GS = 3600 kts → exactly 1.0 nm/sec (avoids floating-point accumulation).
        // WaitRemainingDistanceNm = 3.0. Tick 1: block applied.
        // Tick 2: 3.0 - 1.0 = 2.0 → incomplete. Tick 3: 1.0 → incomplete. Tick 4: 0.0 → complete.
        AircraftState ac = MakeAircraft();
        ac.IsOnGround = true;
        ac.IndicatedAirspeed = 3600;

        var cmd = new TrackedCommand { Type = TrackedCommandType.Wait };
        var block = new CommandBlock
        {
            Commands = [cmd],
            IsWaitBlock = true,
            WaitRemainingDistanceNm = 3.0,
        };
        ac.Queue.Blocks.Add(block);

        // Tick 1: apply block
        FlightPhysics.Update(ac, 1.0);
        Assert.False(cmd.IsComplete);

        // Tick 2: 3.0 - 1.0 = 2.0 → still incomplete
        FlightPhysics.Update(ac, 1.0);
        Assert.False(cmd.IsComplete);

        // Tick 3: 2.0 - 1.0 = 1.0 → still incomplete
        FlightPhysics.Update(ac, 1.0);
        Assert.False(cmd.IsComplete);

        // Tick 4: 1.0 - 1.0 = 0.0 → complete
        FlightPhysics.Update(ac, 1.0);
        Assert.True(cmd.IsComplete);
    }

    [Fact]
    public void MultiCommandBlock_RequiresAllComplete()
    {
        AircraftState ac = MakeAircraft();
        // Give the aircraft an active heading target so HeadingCommand stays incomplete
        ac.Targets.TargetTrueHeading = new TrueHeading(180.0);
        ac.TrueHeading = new TrueHeading(090);

        var immediateCmd = new TrackedCommand { Type = TrackedCommandType.Immediate };
        var headingCmd = new TrackedCommand { Type = TrackedCommandType.Heading };
        var block = new CommandBlock { Commands = [immediateCmd, headingCmd] };
        ac.Queue.Blocks.Add(block);

        FlightPhysics.Update(ac, 1.0);

        Assert.True(immediateCmd.IsComplete);
        Assert.False(headingCmd.IsComplete);
        Assert.False(block.AllComplete);
    }

    // -------------------------------------------------------------------------
    // Block Advancement
    // -------------------------------------------------------------------------

    [Fact]
    public void AdvancesToNextBlock_WhenAllComplete()
    {
        // Tick 1: block 0 applied (Immediate marked complete).
        // Tick 2: block 0 AllComplete → index advances → block 1 applied (Immediate marked complete).
        // Tick 3: block 1 AllComplete → index advances past end → queue complete.
        AircraftState ac = MakeAircraft();
        CommandBlock firstBlock = ImmediateBlock();
        CommandBlock secondBlock = ImmediateBlock();
        ac.Queue.Blocks.Add(firstBlock);
        ac.Queue.Blocks.Add(secondBlock);

        FlightPhysics.Update(ac, 1.0);
        Assert.True(firstBlock.IsApplied);
        Assert.False(secondBlock.IsApplied);

        FlightPhysics.Update(ac, 1.0);
        Assert.True(secondBlock.IsApplied);

        FlightPhysics.Update(ac, 1.0);

        // The first block was trimmed; the second passed this tick, so the cursor is past it.
        Assert.Equal(1, ac.Queue.CurrentBlockIndex);
        Assert.Same(secondBlock, Assert.Single(ac.Queue.Blocks));
        Assert.True(ac.Queue.IsComplete);
    }

    [Fact]
    public void ApplyAction_InvokedOnTrigger()
    {
        AircraftState ac = MakeAircraft(heading: 090);
        var block = new CommandBlock
        {
            Commands = [new TrackedCommand { Type = TrackedCommandType.Immediate }],
            ApplyAction = (a, _) =>
            {
                a.TrueHeading = new TrueHeading(270);
                return new CommandResult(true);
            },
        };
        ac.Queue.Blocks.Add(block);

        FlightPhysics.Update(ac, 1.0);

        Assert.Equal(270, ac.TrueHeading.Degrees);
        Assert.True(block.IsApplied);
    }

    // -------------------------------------------------------------------------
    // ReadyToAdvance (dimension-aware block completion)
    // -------------------------------------------------------------------------

    [Fact]
    public void ReadyToAdvance_LateralGatesAdvancement_AltitudeDoesNot()
    {
        // Block: Navigation (incomplete) + Altitude (incomplete) → NOT ready
        var nav = new TrackedCommand { Type = TrackedCommandType.Navigation };
        var alt = new TrackedCommand { Type = TrackedCommandType.Altitude };
        var block = new CommandBlock { Commands = [nav, alt] };

        Assert.False(block.ReadyToAdvance);

        // Complete altitude but not navigation → still NOT ready (lateral gates)
        alt.IsComplete = true;
        Assert.False(block.ReadyToAdvance);

        // Complete navigation → ready (altitude is fire-and-forget alongside lateral)
        nav.IsComplete = true;
        Assert.True(block.ReadyToAdvance);
    }

    [Fact]
    public void ReadyToAdvance_LateralComplete_AltitudeIncomplete_Advances()
    {
        // Block: Heading (complete) + Altitude (incomplete) → ready
        var hdg = new TrackedCommand { Type = TrackedCommandType.Heading, IsComplete = true };
        var alt = new TrackedCommand { Type = TrackedCommandType.Altitude };
        var block = new CommandBlock { Commands = [hdg, alt] };

        Assert.True(block.ReadyToAdvance);
    }

    [Fact]
    public void ReadyToAdvance_VerticalOnlyBlock_RequiresAllComplete()
    {
        // Block: Altitude only → must complete for advancement
        var alt = new TrackedCommand { Type = TrackedCommandType.Altitude };
        var block = new CommandBlock { Commands = [alt] };

        Assert.False(block.ReadyToAdvance);

        alt.IsComplete = true;
        Assert.True(block.ReadyToAdvance);
    }

    [Fact]
    public void ReadyToAdvance_SpeedOnlyBlock_RequiresAllComplete()
    {
        var spd = new TrackedCommand { Type = TrackedCommandType.Speed };
        var block = new CommandBlock { Commands = [spd] };

        Assert.False(block.ReadyToAdvance);

        spd.IsComplete = true;
        Assert.True(block.ReadyToAdvance);
    }

    [Fact]
    public void ReadyToAdvance_MixedNoLateral_RequiresAllComplete()
    {
        // Block: Altitude + Speed → both must complete
        var alt = new TrackedCommand { Type = TrackedCommandType.Altitude };
        var spd = new TrackedCommand { Type = TrackedCommandType.Speed };
        var block = new CommandBlock { Commands = [alt, spd] };

        alt.IsComplete = true;
        Assert.False(block.ReadyToAdvance);

        spd.IsComplete = true;
        Assert.True(block.ReadyToAdvance);
    }

    [Fact]
    public void ReadyToAdvance_PhysicsTick_AdvancesOnLateralCompletion()
    {
        // DCT (Navigation) + DM (Altitude) in Block 0, then FH in Block 1.
        // Block 0 should advance when Navigation completes, even if Altitude is incomplete.
        AircraftState ac = MakeAircraft();
        ac.Targets.NavigationRoute.Clear();
        ac.Targets.TargetTrueHeading = null;

        var navCmd = new TrackedCommand { Type = TrackedCommandType.Navigation };
        var altCmd = new TrackedCommand { Type = TrackedCommandType.Altitude };
        var block0 = new CommandBlock { Commands = [navCmd, altCmd], IsApplied = true };

        CommandBlock block1 = ImmediateBlock();
        ac.Queue.Blocks.Add(block0);
        ac.Queue.Blocks.Add(block1);

        // Navigation completes (route empty), altitude still tracking
        navCmd.IsComplete = true;

        FlightPhysics.Update(ac, 1.0);

        // Should have advanced to block 1
        Assert.Equal(1, ac.Queue.CurrentBlockIndex);
        Assert.True(block1.IsApplied);
    }

    // -------------------------------------------------------------------------
    // CommandDimension classification
    // -------------------------------------------------------------------------

    [Fact]
    public void GetDimension_MapsTrackedCommandTypes()
    {
        Assert.Equal(CommandDimension.Lateral, CommandDescriber.GetDimension(TrackedCommandType.Heading));
        Assert.Equal(CommandDimension.Lateral, CommandDescriber.GetDimension(TrackedCommandType.Navigation));
        Assert.Equal(CommandDimension.Vertical, CommandDescriber.GetDimension(TrackedCommandType.Altitude));
        Assert.Equal(CommandDimension.Speed, CommandDescriber.GetDimension(TrackedCommandType.Speed));
        Assert.Equal(CommandDimension.None, CommandDescriber.GetDimension(TrackedCommandType.Immediate));
        Assert.Equal(CommandDimension.None, CommandDescriber.GetDimension(TrackedCommandType.Wait));
    }

    [Fact]
    public void GetCommandDimension_TowerCommands_ReturnAll()
    {
        Assert.Equal(CommandDimension.All, CommandDescriber.GetCommandDimension(new EnterRightDownwindCommand(null)));
        Assert.Equal(CommandDimension.All, CommandDescriber.GetCommandDimension(new ClearedToLandCommand()));
        Assert.Equal(CommandDimension.All, CommandDescriber.GetCommandDimension(new GoAroundCommand(null, null, null, RunwayHeading: false)));
    }

    [Fact]
    public void GetCommandDimension_FlightCommands_SingleDimension()
    {
        Assert.Equal(CommandDimension.Lateral, CommandDescriber.GetCommandDimension(new FlyHeadingCommand(new MagneticHeading(270))));
        Assert.Equal(CommandDimension.Vertical, CommandDescriber.GetCommandDimension(new DescendMaintainCommand(2000)));
        Assert.Equal(CommandDimension.Speed, CommandDescriber.GetCommandDimension(new SpeedCommand(250)));
    }

    [Fact]
    public void GetCompoundDimensions_UnionsAllBlocks()
    {
        var compound = new CompoundCommand([
            new ParsedBlock(null, [new FlyHeadingCommand(new MagneticHeading(270))]),
            new ParsedBlock(null, [new DescendMaintainCommand(2000)]),
        ]);

        CommandDimension dims = CommandDescriber.GetCompoundDimensions(compound);
        Assert.Equal(CommandDimension.Lateral | CommandDimension.Vertical, dims);
    }

    /// <summary>
    /// A transmission whose first block fails at dispatch removes only its own blocks: a pre-armed AT 1000 CM 5000 queued
    /// by an earlier transmission survives.
    /// </summary>
    [Fact]
    public void FirstBlockFailure_RemovesOnlyItsOwnChain()
    {
        var queue = new CommandQueue();
        var armed = new CommandBlock
        {
            Trigger = new BlockTrigger { Type = BlockTriggerType.ReachAltitude, Altitude = 1000 },
            Description = "at 1000ft: CM 5000",
            TransmissionId = 1,
        };
        queue.Blocks.Add(armed);
        queue.Blocks.Add(new CommandBlock { Description = "FH 270", TransmissionId = 2 });
        queue.Blocks.Add(new CommandBlock { Description = "DCT SHOEY", TransmissionId = 2 });

        queue.RemoveTransmission(2);

        Assert.Same(armed, Assert.Single(queue.Blocks));
    }

    /// <summary>
    /// A session's passed blocks stay in the queue, so an aircraft given 40 single-block instructions, all passed, then
    /// one pending chain, sizes its queue scan by that one live chain and keeps the scan state on the stack.
    /// </summary>
    [Fact]
    public void ChainScanCapacity_IgnoresPassedBlocks()
    {
        var queue = new CommandQueue();
        for (int id = 1; id <= 40; id++)
        {
            queue.Blocks.Add(
                new CommandBlock
                {
                    Description = $"FH {id:000}",
                    TransmissionId = id,
                    IsApplied = true,
                    IsPassed = true,
                }
            );
        }

        queue.Blocks.Add(new CommandBlock { Description = "DCT SHOEY", TransmissionId = 41 });

        int capacity = FlightPhysics.ChainScanCapacity(queue);

        Assert.Equal(1, capacity);
        Assert.True(capacity <= FlightPhysics.MaxStackChains);
    }
}
