using System.Reflection;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <c>CommandDispatcher.SplitBlockNonConflicting</c> is a second construction path parallel to
/// <c>CreateBlock</c>/<c>EnqueueBlocks</c>: when a supersede partially conflicts with a queued
/// conditional block, the survivors are rebuilt into a fresh block. Two production bugs (#281
/// HasTrackCommand loss, the condition-label loss) came from fields this rebuild forgot. These
/// tests pin the full contract: every <see cref="CommandBlock"/> property is either re-derived by
/// CreateBlock from the kept commands or explicitly copied from the block being replaced — and a
/// NEW property added to CommandBlock fails the reflection pin below until someone decides which.
/// </summary>
public sealed class SplitBlockPreservationTests : IDisposable
{
    private readonly IDisposable _navScope;

    public SplitBlockPreservationTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _navScope = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
    }

    public void Dispose() => _navScope.Dispose();

    /// <summary>
    /// Every settable/init property of CommandBlock, each tagged with how the split rebuild covers
    /// it. Adding a property to CommandBlock fails this test until it is added here AND handled in
    /// SplitBlockNonConflicting (copied) or CreateBlock (re-derived) — the drift that produced
    /// issue #281.
    /// </summary>
    private static readonly Dictionary<string, string> SplitCoverage = new()
    {
        // Re-derived by CreateBlock from (keptParsed, trigger, labels, sourceText, ctx):
        ["Trigger"] = "CreateBlock",
        ["Commands"] = "CreateBlock",
        ["Dimensions"] = "CreateBlock",
        ["ParsedCommands"] = "CreateBlock",
        ["IsWaitBlock"] = "CreateBlock",
        ["Description"] = "CreateBlock",
        ["NaturalDescription"] = "CreateBlock",
        ["DescriptionPrefix"] = "CreateBlock",
        ["NaturalDescriptionPrefix"] = "CreateBlock",
        ["ApplyAction"] = "CreateBlock",
        ["SourceCommandText"] = "CreateBlock",
        ["HasTrackCommand"] = "CreateBlock",
        ["HasDeleteCommand"] = "CreateBlock",
        ["IsScenarioScripted"] = "CreateBlock",
        ["IsControllerAi"] = "CreateBlock",
        // CreateBlock re-derives it from a ctx carrying the split block's own id (YAAT-956)
        ["TransmissionId"] = "CreateBlock",
        // The split passes the block's own facts through the ctx CreateBlock reads
        ["CrossingsClearedInTransmission"] = "CreateBlock",
        ["CrossFeedsFollowingClearance"] = "CreateBlock",
        ["RunwaysCrossedInTransmission"] = "CreateBlock",
        ["GivenBeforeHold"] = "CreateBlock",
        ["DestinationNamed"] = "CreateBlock",
        ["FacilityHint"] = "CreateBlock",
        // Runtime state explicitly copied by SplitBlockNonConflicting:
        ["WaitRemainingSeconds"] = "copied",
        ["WaitRemainingDistanceNm"] = "copied",
        ["TrackApplied"] = "copied",
        ["WaitingForRelease"] = "copied",
        ["IsWaitCounting"] = "copied",
        ["IsApplied"] = "copied",
        ["IsPassed"] = "copied",
        ["FollowsFinishedDirect"] = "copied",
        ["TriggerMet"] = "copied",
        ["TriggerCrossingObserved"] = "copied",
        ["TriggerTerminatorObserved"] = "copied",
        ["TriggerClimbObserved"] = "copied",
        ["TriggerDepartureEnd"] = "copied",
        ["TriggerPatternExitObserved"] = "copied",
        ["TriggerMissed"] = "copied",
        ["TriggerClosestApproach"] = "copied",
        // Never rebuilt: a follow-on holds one command, which SplitBlockNonConflicting keeps whole or drops
        ["IsNavigationFollowUp"] = "single-command block: SplitBlockNonConflicting keeps it whole or it is dropped, never rebuilt",
    };

    [Fact]
    public void EveryCommandBlockProperty_HasDeclaredSplitCoverage()
    {
        var settable = typeof(CommandBlock)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite)
            .Select(p => p.Name)
            .OrderBy(n => n)
            .ToList();

        Assert.Equal(settable, [.. SplitCoverage.Keys.OrderBy(n => n)]);
    }

    [Fact]
    public void VerticalSupersede_SplitConditionalBlock_PreservesEveryField()
    {
        var ac = new AircraftState
        {
            Callsign = "N435C",
            AircraftType = "B738",
            Position = new LatLon(37.62, -122.19),
            TrueHeading = new TrueHeading(340),
            Altitude = 10_000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Destination = "KOAK",
            },
        };

        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false);
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("AT OAK CM 050, HO 2W");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult dispatchResult = CommandDispatcher.DispatchCompound(parsed.Value!, ac, ctx);
        Assert.True(dispatchResult.Success, dispatchResult.Message);

        CommandBlock original = Assert.Single(ac.Queue.Blocks);
        string? sourceText = original.SourceCommandText;
        Assert.False(string.IsNullOrEmpty(sourceText));

        // Distinctive runtime state the rebuild must carry over verbatim.
        original.TriggerMet = true;
        original.TriggerCrossingObserved = true;
        original.TriggerTerminatorObserved = true;
        original.TriggerMissed = true;
        original.TriggerClosestApproach = 3.25;
        original.TrackApplied = true;
        original.WaitingForRelease = true;
        original.IsWaitCounting = true;
        original.FollowsFinishedDirect = true;
        original.RunwaysCrossedInTransmission = ["28R"];
        original.GivenBeforeHold = true;
        original.DestinationNamed = true;

        // A fresh immediate vertical supersede conflicts with the CM half only, so the block is split.
        ParseResult<CompoundCommand> supersede = CommandParser.ParseCompound("CM 080");
        Assert.True(supersede.IsSuccess, supersede.Reason);
        CommandResult supersedeResult = CommandDispatcher.DispatchCompound(supersede.Value!, ac, ctx);
        Assert.True(supersedeResult.Success, supersedeResult.Message);

        CommandBlock survivor = Assert.Single(ac.Queue.Blocks, b => b.Trigger is { Type: BlockTriggerType.ReachFix });
        Assert.NotSame(original, survivor);

        // Re-derived by CreateBlock from the surviving HO:
        Assert.NotNull(survivor.ApplyAction);
        Assert.NotNull(survivor.ParsedCommands);
        ParsedCommand kept = Assert.Single(survivor.ParsedCommands!);
        Assert.True(TrackEngine.IsTrackCommand(kept));
        Assert.True(survivor.HasTrackCommand);
        Assert.False(survivor.HasDeleteCommand);
        Assert.False(survivor.IsWaitBlock);
        Assert.Equal(sourceText, survivor.SourceCommandText);
        Assert.StartsWith("at OAK: ", survivor.Description, StringComparison.Ordinal);
        Assert.Equal("at OAK: ", survivor.DescriptionPrefix);
        Assert.Single(survivor.Commands);

        // Runtime state explicitly copied:
        Assert.True(survivor.TriggerMet, "TriggerMet latch lost — the rebuilt block would re-arm against a passed fix");
        Assert.True(survivor.TriggerCrossingObserved);
        Assert.True(survivor.TriggerTerminatorObserved);
        Assert.True(survivor.TriggerMissed);
        Assert.Equal(3.25, survivor.TriggerClosestApproach);
        Assert.True(survivor.TrackApplied, "TrackApplied guard lost — an already-fired handoff would re-dispatch");
        Assert.True(survivor.WaitingForRelease, "WaitingForRelease lost — the RPO would be told of the same wait twice");
        Assert.True(survivor.IsWaitCounting);
        Assert.True(survivor.FollowsFinishedDirect);
        Assert.Equal("28R", Assert.Single(survivor.RunwaysCrossedInTransmission ?? []));
        Assert.True(survivor.GivenBeforeHold);
        Assert.True(survivor.DestinationNamed);
        Assert.False(survivor.IsApplied);
    }

    /// <summary>
    /// A split rebuilds the surviving block around the superseding dispatch's context, but the block keeps the facility hint
    /// of the dispatch that created it: the superseding command's hint does not replace it.
    /// </summary>
    [Fact]
    public void VerticalSupersede_SplitConditionalBlock_KeepsTheOriginalFacilityHint()
    {
        var ac = new AircraftState
        {
            Callsign = "N435C",
            AircraftType = "B738",
            Position = new LatLon(37.62, -122.19),
            TrueHeading = new TrueHeading(340),
            Altitude = 10_000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Destination = "KOAK",
            },
        };

        DispatchContext originalCtx = TestDispatch.Context(Random.Shared, validateDctFixes: false) with { FacilityHint = "O90" };
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("AT OAK CM 050, HO 2W");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult dispatchResult = CommandDispatcher.DispatchCompound(parsed.Value!, ac, originalCtx);
        Assert.True(dispatchResult.Success, dispatchResult.Message);
        CommandBlock original = Assert.Single(ac.Queue.Blocks);
        Assert.Equal("O90", original.FacilityHint);

        DispatchContext supersedeCtx = TestDispatch.Context(Random.Shared, validateDctFixes: false) with { FacilityHint = "NCT" };
        ParseResult<CompoundCommand> supersede = CommandParser.ParseCompound("CM 080");
        Assert.True(supersede.IsSuccess, supersede.Reason);
        CommandResult supersedeResult = CommandDispatcher.DispatchCompound(supersede.Value!, ac, supersedeCtx);
        Assert.True(supersedeResult.Success, supersedeResult.Message);

        CommandBlock survivor = Assert.Single(ac.Queue.Blocks, b => b.Trigger is { Type: BlockTriggerType.ReachFix });
        Assert.NotSame(original, survivor);
        Assert.Equal("O90", survivor.FacilityHint);
    }

    [Fact]
    public void LateralSupersede_DropsTheConditionalBlockWhole()
    {
        var ac = new AircraftState
        {
            Callsign = "N435C",
            AircraftType = "B738",
            Position = new LatLon(37.62, -122.19),
            TrueHeading = new TrueHeading(340),
            Altitude = 10_000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Destination = "KOAK",
            },
        };

        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false);
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("AT OAK FH 270, HO 2W");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult dispatchResult = CommandDispatcher.DispatchCompound(parsed.Value!, ac, ctx);
        Assert.True(dispatchResult.Success, dispatchResult.Message);
        CommandBlock original = Assert.Single(ac.Queue.Blocks);

        // A lateral supersede takes the FH half, so the block goes whole, its HO included: nothing is split off.
        ParseResult<CompoundCommand> supersede = CommandParser.ParseCompound("FH 090");
        Assert.True(supersede.IsSuccess, supersede.Reason);
        CommandResult supersedeResult = CommandDispatcher.DispatchCompound(supersede.Value!, ac, ctx);
        Assert.True(supersedeResult.Success, supersedeResult.Message);

        Assert.DoesNotContain(ac.Queue.Blocks, b => b.TransmissionId == original.TransmissionId);
        Assert.DoesNotContain(ac.Queue.Blocks, b => b.Trigger is { Type: BlockTriggerType.ReachFix });
    }

    /// <summary>
    /// The dry-run clone comes from a snapshot, which carries no <see cref="CommandBlock.ParsedCommands"/> and is never
    /// rehydrated, so <c>SplitBlockNonConflicting</c> would drop a conflicting queued block whole on the clone while the
    /// real aircraft splits it. <c>CloneForDryRun</c> copies the live parse block for block.
    /// </summary>
    [Fact]
    public void DryRunClone_QueuedBlock_CarriesItsParsedCommands()
    {
        AircraftState ac = AircraftWithQueuedBlock();
        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false);

        AircraftState clone = CommandDispatcher.CloneForDryRun(ac, ctx);

        CommandBlock real = Assert.Single(ac.Queue.Blocks);
        CommandBlock cloned = Assert.Single(clone.Queue.Blocks);
        Assert.NotNull(cloned.ParsedCommands);
        Assert.Equal(real.ParsedCommands!.Count, cloned.ParsedCommands!.Count);
        Assert.Equal(cloned.Commands.Count, cloned.ParsedCommands.Count);
        Assert.Equal(real.ParsedCommands.Select(c => c.GetType()), cloned.ParsedCommands.Select(c => c.GetType()));
    }

    /// <summary>
    /// A conflicting command's dry run must split the clone's queued block exactly as it splits the live aircraft's: the
    /// vertical supersede takes the CM half and the HO half survives, the split
    /// <see cref="VerticalSupersede_SplitConditionalBlock_PreservesEveryField"/> pins on the real aircraft.
    /// </summary>
    [Fact]
    public void DryRunClone_VerticalSupersede_KeepsTheNonConflictingCommand()
    {
        AircraftState ac = AircraftWithQueuedBlock();
        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false);
        AircraftState clone = CommandDispatcher.CloneForDryRun(ac, ctx);

        ParseResult<CompoundCommand> supersede = CommandParser.ParseCompound("CM 080");
        Assert.True(supersede.IsSuccess, supersede.Reason);
        List<CommandBlock> preserved = CommandDispatcher.ClearForIncoming(supersede.Value!, clone, ctx, out List<CommandBlock> dropped);
        clone.Queue.Blocks.AddRange(preserved);

        CommandBlock survivor = Assert.Single(clone.Queue.Blocks);
        Assert.NotNull(survivor.ParsedCommands);
        ParsedCommand kept = Assert.Single(survivor.ParsedCommands!);
        Assert.True(TrackEngine.IsTrackCommand(kept));
        Assert.True(survivor.HasTrackCommand);
        Assert.Empty(dropped);
    }

    /// <summary>An airborne aircraft with <c>AT OAK CM 050, HO 2W</c> queued as one block: a vertical half and a track half.</summary>
    private static AircraftState AircraftWithQueuedBlock()
    {
        var ac = new AircraftState
        {
            Callsign = "N435C",
            AircraftType = "B738",
            Position = new LatLon(37.62, -122.19),
            TrueHeading = new TrueHeading(340),
            Altitude = 10_000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Destination = "KOAK",
            },
        };

        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false);
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("AT OAK CM 050, HO 2W");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult dispatchResult = CommandDispatcher.DispatchCompound(parsed.Value!, ac, ctx);
        Assert.True(dispatchResult.Success, dispatchResult.Message);
        Assert.Single(ac.Queue.Blocks);
        return ac;
    }
}
