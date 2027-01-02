using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>Applies a queued block when its trigger fires.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Applies one command of a block as it fires, live or from the queue. With a phase active: an altitude assignment on an
    /// approach leg follows <see cref="ApproachAltitudeVerdict"/> (cancel the approach once a dry run accepts the command, or
    /// apply it and hold it until established);
    /// a tower verb goes through <see cref="TryApplyTowerCommand"/>, clearing the phase chain first when it asks to. Anything
    /// else is refused when the phase rejects it, with the text the live path gives (<see cref="FiredGateRefusal"/>), clears the
    /// phase chain first when it is a direct that no longer keeps the cleared approach (<see cref="FiredDirectCancelsTheApproach"/>)
    /// or a move that ends a pass or stands beside a <c>KEEP</c> (<see cref="ApplyUnclaimed"/>), then is <see cref="ApplyCommand"/>;
    /// with no phase it is plainly <see cref="ApplyCommand"/>.
    /// </summary>
    private static CommandResult ApplyBlockCommand(ParsedCommand cmd, AircraftState ac, DispatchContext ctx, bool firedFromQueue, FiredBlock block)
    {
        if (ac.Phases?.CurrentPhase is not { } currentPhase)
        {
            return ApplyCommand(cmd, ac, ctx);
        }

        switch (ApproachAltitudeVerdict(cmd, ac, currentPhase, ctx))
        {
            case ApproachAltitudeOutcome.KeepAndHold:
                return ApplyAndHoldApproachAltitude(cmd, ac, ctx);
            case ApproachAltitudeOutcome.CancelApproach:
                return CancelApproachAndApply(cmd, ac, ctx);
        }

        // A direct to a fix on the cleared approach, live or fired from the queue, re-points the chain instead of clearing it
        // when its whole block keeps the approach (ApproachDirectTo.KeepsApproach, judged once for the block).
        if ((block.Kept is not null) && (ApplyInKeptBlock(cmd, ac, block.Kept, ctx) is { } kept))
        {
            return kept;
        }

        CommandResult? towerResult = TryApplyTowerCommand(cmd, ac, currentPhase, ctx, firedFromQueue);
        if (towerResult is null)
        {
            return ApplyUnclaimed(cmd, ac, currentPhase, ctx, block);
        }

        if (!ReferenceEquals(towerResult, PhaseShouldBeCleared))
        {
            return towerResult;
        }

        // Mirror the phase-clear sequence DispatchCompoundCore performs once validation succeeds. We are already past
        // validation here (the block was enqueued via the same dispatcher); the command then applies against the cleared state.
        DispatchContext applyCtx = ContextAfterClear(cmd, ac, ctx);
        ClearPhaseChainForBlock(ac, [cmd], CommandDescriber.DescribeNatural(cmd));
        return ApplyCommand(cmd, ac, applyCtx);
    }

    /// <summary>
    /// The context a command applies under once <see cref="ClearPhaseChainForBlock"/> clears the chain ahead of it: DCT-fix
    /// validation is turned off for a DCT, TLDCT, TRDCT or ADCT whose typed fixes are all programmed on the state before the
    /// clear, which drops the approach or procedure that programmed them; every other command keeps the context as it is.
    /// </summary>
    private static DispatchContext ContextAfterClear(ParsedCommand cmd, AircraftState ac, DispatchContext ctx) =>
        FlightCommandHandler.DirectTypedFixesAreProgrammed(cmd, ac) ? ctx with { ValidateDctFixes = false } : ctx;

    /// <summary>
    /// A command no tower verb claimed: one the then-current phase rejects refuses the block (<see cref="FiredGateRefusal"/>); a
    /// direct that no longer keeps the cleared approach, a moving command beside a KEEP (<see cref="FiredMoveClearsForKeep"/>) or
    /// during a pass (<see cref="FiredMoveEndsAPass"/>), clears the phase chain first, with the block's own commands so a CFIX at a
    /// reached hold's fix is seen (<see cref="ClearPhaseChainForBlock"/>), then the command applies. A move that ended a pass also
    /// drops what other transmissions had queued behind it (<see cref="DropLateralQueuedByOthers"/>).
    /// </summary>
    private static CommandResult ApplyUnclaimed(ParsedCommand cmd, AircraftState ac, Phase currentPhase, DispatchContext ctx, FiredBlock block)
    {
        if ((FiredGateRefusal(cmd, ac, currentPhase, block) ?? RefusedEndOfAPass(cmd, ac, currentPhase, ctx, block)) is { } refusal)
        {
            return refusal;
        }

        MissedHoldAfterDirect? missedHold = null;
        DispatchContext applyCtx = ctx;
        if (
            FiredDirectCancelsTheApproach(cmd, ac, currentPhase, block)
            || FiredMoveClearsForKeep(cmd, currentPhase, block)
            || FiredMoveEndsAPass(cmd, currentPhase)
        )
        {
            string cancelledBy = string.IsNullOrEmpty(block.InstructionText) ? CommandDescriber.DescribeNatural(cmd) : block.InstructionText;
            missedHold = MissedHoldAfterPreMapDirect(ac, block.Commands);
            applyCtx = ContextAfterClear(cmd, ac, ctx);
            ClearPhaseChainForBlock(ac, block.Commands, cancelledBy);
        }

        CommandResult result = ApplyCommand(cmd, ac, applyCtx);
        if (result.Success)
        {
            InstallMissedHold(ac, missedHold);
            DropLateralQueuedByOthers(cmd, ac, currentPhase);
        }

        return result;
    }

    /// <summary>
    /// The refusal of a fired command the then-current phase rejects at its gate, with the text the live path gives it: the
    /// block's phase-gate driver gets the driver's refusal (<see cref="JudgeDriverAtPhaseGate"/>), any later command the
    /// sibling's "unable {command}: {reason}" (<see cref="SiblingGateRefusal"/>). Null for a queued WAIT, a command that never
    /// reaches the gate or one that the live path lets past it (<see cref="BypassesPhaseGate"/>), and for one the phase accepts
    /// or is cleared by.
    /// </summary>
    private static CommandResult? FiredGateRefusal(ParsedCommand cmd, AircraftState ac, Phase currentPhase, FiredBlock block)
    {
        if (!block.IsDriver)
        {
            return SiblingGateRefusal(cmd, currentPhase);
        }

        // A queued WAIT or WAITD is queue mechanics, not an instruction the phase judges (FlightPhysics.IdlePhaseAcceptsBlock
        // skips a WaitCommand the same way).
        if (cmd is WaitCommand or WaitDistanceCommand)
        {
            return null;
        }

        // The live order (DispatchWithPhase): the refusals before the phase is consulted come first.
        if (PrePhaseGateRefusal(cmd, ac) is { } preGate)
        {
            return preGate;
        }

        if (!ReachesPhaseGate(cmd))
        {
            return null;
        }

        CanonicalCommandType cmdType = PhaseGateType(CommandDescriber.ToCanonicalType(cmd));
        if (BypassesPhaseGate(cmd, ac, currentPhase, cmdType))
        {
            return null;
        }

        CommandResult? verdict = JudgeDriverAtPhaseGate(cmd, currentPhase, cmdType);
        return ReferenceEquals(verdict, PhaseShouldBeCleared) ? null : verdict;
    }

    /// <summary>
    /// A command of a block that keeps the approach: the direct re-points the chain and writes the block's crossings on it
    /// (<see cref="ApproachDirectTo.TryKeep"/>); a CFIX is one of those crossings, applied with the direct, and changes nothing
    /// itself. Null for any other command.
    /// </summary>
    private static CommandResult? ApplyInKeptBlock(
        ParsedCommand cmd,
        AircraftState ac,
        IReadOnlyList<ParsedCommand> keptBlock,
        DispatchContext ctx
    ) => ApproachDirectCrossings.IsCarriedCrossing(cmd) ? new CommandResult(true) : ApproachDirectTo.TryKeep(cmd, keptBlock, ac, ctx);

    /// <summary>
    /// How <see cref="ApplyBlockCommand"/> sees the block a command fires from: all its commands, the text a message names it by
    /// when any (<see cref="InstructionTextOf"/>), <see cref="Kept"/> set to those commands when the block keeps the approach
    /// (<see cref="ApproachDirectTo.KeepsApproach"/>), and whether this command is the block's phase-gate driver, the one
    /// <see cref="DispatchWithPhase"/> gates for a live transmission.
    /// </summary>
    private readonly record struct FiredBlock(
        IReadOnlyList<ParsedCommand> Commands,
        IReadOnlyList<ParsedCommand>? Kept,
        string? InstructionText,
        bool IsDriver
    );

    /// <summary>
    /// The text a message names a fired block by: the source text the queue kept for it, or, when a fix was picked as it fired, its
    /// commands with that fix, since the kept text still holds the alias.
    /// </summary>
    private static string? InstructionTextOf(CommandBlock block, List<ParsedCommand> fired) =>
        fired.Exists(static command => command.PickedText is not null)
            ? string.Join(", ", fired.Select(command => command.PickedText ?? CommandDescriber.DescribeCommand(command)))
            : block.SourceCommandText;

    /// <summary>
    /// Whether a direct-to firing from a queued or conditional block cancels the cleared approach: the fire-time twin of the
    /// live path's clear for a direct that no longer keeps it (<see cref="DispatchCompoundCore"/> skips that clear when
    /// <see cref="ApproachDirectTo.KeepsApproach"/> holds). Only the block's phase-gate driver is judged, as
    /// <see cref="DispatchWithPhase"/> gates only that command, and a block that keeps the approach re-points the chain instead
    /// (<see cref="FiredBlock.Kept"/>). The same holds while flying the published missed approach, its go-around climb included
    /// (<see cref="ApproachDirectTo.IsFlyingTheMissed"/>). False for any other command; a move during a pass clears the chain by
    /// its own rule (<see cref="FiredMoveEndsAPass"/>).
    /// </summary>
    private static bool FiredDirectCancelsTheApproach(ParsedCommand cmd, AircraftState ac, Phase currentPhase, FiredBlock block)
    {
        if ((!block.IsDriver) || (block.Kept is not null) || (ac.Phases?.ActiveApproach is null))
        {
            return false;
        }

        // On the missed approach too, a fired direct that is not kept cancels it as a live one does.
        bool onTheChain = ApproachDirectTo.IsApproachChainPhase(currentPhase) || ApproachDirectTo.IsFlyingTheMissed(ac.Phases);
        if ((!onTheChain) || (!ApproachDirectTo.IsDirectTo(cmd)))
        {
            return false;
        }

        return currentPhase.CanAcceptCommand(PhaseGateType(CommandDescriber.ToCanonicalType(cmd))).ClearsThePhase;
    }

    /// <summary>
    /// Builds a deferred action that applies all commands in a block to the aircraft.
    /// This is stored on the CommandBlock and executed when the block becomes active.
    /// Captures the dispatch context by reference so triggered commands see the same
    /// weather, ground layout, and aircraft lookup as the original dispatch.
    ///
    /// When a phase is active at apply time, tower-only verbs (CTO/LUAW/TAXI/CROSS
    /// etc.) are routed through <see cref="TryApplyTowerCommand"/> first, mirroring
    /// the user-typed dispatch path. Without this, queued tower verbs that re-fire
    /// after a phase transition (e.g. <c>TAXI ... ; CTO MRT</c> firing CTO when
    /// the aircraft reaches the hold-short) would hit the <see cref="ApplyCommand"/>
    /// fallback, which has no arm for those verbs and returns a
    /// <see cref="CommandResult.NoDispatcherArm"/> result.
    ///
    /// The commands run as part of the transmission that queued <paramref name="block"/>: its
    /// <see cref="CommandBlock.TransmissionId"/> is read when it fires, not captured here.
    /// </summary>
    internal static Func<AircraftState, bool, CommandResult> BuildApplyAction(List<ParsedCommand> commands, DispatchContext ctx, CommandBlock block)
    {
        // Capture the parsed commands; they'll be applied when the block activates
        block.QueuedContext = ctx;
        var captured = commands.ToList();
        bool picksWhenFired = HoldsAlias(captured);
        return (ac, firedFromQueue) =>
        {
            // The lift spans the whole block, as DispatchCompoundCore's does: every command is judged against the held phase.
            HoldLift? lift = BeginHoldLift(ac);
            try
            {
                List<ParsedCommand> applied = picksWhenFired ? PickedCommandsOf(block, captured) : captured;
                return firedFromQueue ? ApplyQueueFiredBlock(applied, ctx, block, ac) : ApplyCapturedBlock(applied, ctx, block, ac, firedFromQueue);
            }
            finally
            {
                EndHoldLift(ac, lift);
            }
        };
    }

    /// <summary>
    /// Applies a block the command queue fired and arms the read-back gate for what the pilot read back, whatever the result: a
    /// refused block may have applied a transfer ahead of what was refused. The block's issuer decides which frequency awaits it
    /// (<see cref="SimulationWorld.AwaitedReadbackKey"/>).
    /// </summary>
    private static CommandResult ApplyQueueFiredBlock(List<ParsedCommand> captured, DispatchContext ctx, CommandBlock block, AircraftState ac)
    {
        IReadOnlySet<PilotTransmission> readbacksBefore = PreDispatchCapture.PendingReadbacks(ac);
        TrackOwner? tunedBefore = ac.TunedPosition;
        CommandResult result = ApplyCapturedBlock(captured, ctx, block, ac, firedFromQueue: true);
        if (SimulationWorld.AwaitedReadbackKey(block.IsScenarioScripted, block.IsControllerAi, tunedBefore) is { } frequencyKey)
        {
            ctx.AwaitReadbacks?.Invoke(ac, readbacksBefore, frequencyKey);
        }

        return result;
    }

    /// <summary>
    /// What a block queued with a flown-route alias applies: its commands as they were picked when it came to fire
    /// (<see cref="PickHeldFixes"/>), without its track commands, which the engine dispatches.
    /// </summary>
    private static List<ParsedCommand> PickedCommandsOf(CommandBlock block, List<ParsedCommand> captured) =>
        block.ParsedCommands?.FindAll(static command => !TrackEngine.IsTrackCommand(command)) ?? captured;

    /// <summary>
    /// The body of <see cref="BuildApplyAction"/>'s action: the captured block folds once, a go-around and an altitude in it
    /// becoming one go-around as a typed transmission's block does, and the folded list is judged whole
    /// (<see cref="FiredBlockRefusal"/>) and then applied in order, so the judgement and the application see the same commands.
    /// A command whose fix was never picked has no position to fly to, so it fails the block rather than reach its handler.
    /// </summary>
    private static CommandResult ApplyCapturedBlock(
        List<ParsedCommand> captured,
        DispatchContext ctx,
        CommandBlock block,
        AircraftState ac,
        bool firedFromQueue
    )
    {
        if (captured.Find(static command => command.AliasText is not null) is { } unpicked)
        {
            return new CommandResult(false, $"{unpicked.AliasText} reached its handler with no fix picked");
        }

        (List<ParsedCommand> commands, CommandResult? goAroundRefusal) = GoAroundAltitudeFold.FoldBlock(captured);
        if (goAroundRefusal is not null)
        {
            return goAroundRefusal;
        }

        if (FiredBlockRefusal(commands, ctx, block, ac, firedFromQueue) is { } refusal)
        {
            return refusal;
        }

        CommandResult result = ApplyCapturedCommands(commands, ctx, block, ac, firedFromQueue);
        return result.Success ? WithWhatTheFollowTook(result, TakeQueuedBehindFollow(block, commands, ac, ctx), block, ac) : result;
    }

    /// <summary>
    /// The result of a fired <c>FOLLOWG</c> with the answers to what the follow took from behind it, joined as those of a transmission
    /// given at once are. The queue announces a block that waited for a condition; for one that only waited its turn the answers are
    /// announced here, and so is a hold short the <c>FOLLOWG</c> ended, with nothing taken too.
    /// </summary>
    private static CommandResult WithWhatTheFollowTook(CommandResult result, List<string> said, CommandBlock block, AircraftState aircraft)
    {
        if ((said.Count == 0) && !result.EndedRunwayHoldShorts)
        {
            return result;
        }

        string message = string.Join(" ; then ", said.Prepend(result.Message).Where(static part => !string.IsNullOrEmpty(part)));
        if (block.Trigger is null)
        {
            aircraft.PendingNotifications.Add($"[Executing] {message}");
        }

        return result with
        {
            Message = message,
        };
    }

    /// <summary>
    /// A parallel block is judged whole before any of it applies, as a typed transmission is (<see cref="DryRunValidate"/>):
    /// its commands run in order on a dry-run copy of the aircraft, and the first refusal there — a command the then-current
    /// phase rejects (<see cref="FiredGateRefusal"/>) or one whose own handler fails — refuses the block, so
    /// nothing of it applies. Null for a single-command block, which has nothing applied ahead of its refusal, and when the
    /// copy applies every command.
    /// </summary>
    private static CommandResult? FiredBlockRefusal(
        List<ParsedCommand> captured,
        DispatchContext ctx,
        CommandBlock block,
        AircraftState ac,
        bool firedFromQueue
    )
    {
        if (captured.Count < 2)
        {
            return null;
        }

        AircraftState clone = CloneForDryRun(ac, ctx);
        CommandResult judged = ApplyCapturedCommands(captured, DryRunContext(ctx), block, clone, firedFromQueue);
        return judged.Success ? null : judged;
    }

    /// <summary>Applies <paramref name="captured"/> in order to <paramref name="ac"/>, stopping at the first failure.</summary>
    private static CommandResult ApplyCapturedCommands(
        List<ParsedCommand> captured,
        DispatchContext ctx,
        CommandBlock block,
        AircraftState ac,
        bool firedFromQueue
    )
    {
        Phase? phaseAtStart = ac.Phases?.CurrentPhase;
        bool hadProcedure = (ac.Procedure.ActiveSidId is not null) || (ac.Procedure.ActiveStarId is not null);
        bool hadProcedureAltitudes = AltitudeRestrictionInForce.ProcedureAltitudesInForce(ac);
        DispatchContext current = ctx with
        {
            TransmissionId = block.TransmissionId,
            RunwaysCrossedInTransmission = block.RunwaysCrossedInTransmission,
            GivenBeforeHold = block.GivenBeforeHold,
            DestinationNamed = block.DestinationNamed,
        };
        var outcome = new CapturedBlockOutcome();
        IReadOnlyList<ParsedCommand>? keptBlock = ApproachDirectTo.KeepsApproach(ac, captured) ? captured : null;
        int driverIndex = FindPhaseGateDriverIndex(captured);
        int presentAltitudeFt = ApproachCommandHandler.PresentAltitudeRoundedToTravel(ac);
        string? instruction = InstructionTextOf(block, captured);

        for (int index = 0; index < captured.Count; index++)
        {
            ParsedCommand cmd = captured[index];
            if (HoldShortAheadOfRouteRefusal(captured, index, ac, block, phaseAtStart) is { } holdShortRefusal)
            {
                return holdShortRefusal;
            }

            var firedBlock = new FiredBlock(captured, keptBlock, instruction, index == driverIndex);
            CommandResult result = ApplyBlockCommand(
                cmd,
                ac,
                ForBlockCommand(current, captured, index, presentAltitudeFt),
                firedFromQueue,
                firedBlock
            );

            if (!result.Success)
            {
                return WithRejectedCommand(result, cmd);
            }

            // Release phase-internal state only after the command actually applied
            // (e.g. RV SID heading hold on a successful DCT during InitialClimb).
            if (ac.Phases?.CurrentPhase is { } phaseForNotify)
            {
                NotifyPhaseCommandAccepted(ac, cmd, phaseForNotify, current);
            }

            outcome.Observe(result);
            current = AfterCrossing(current, result);

            // An APT that switched an airborne aircraft's layout: the rest of the block resolves names there.
            if (cmd is ChangeDestinationCommand)
            {
                current = AfterDestinationChange(new ParsedBlock(null, [cmd]), ac, current);
            }
        }

        HandCrossingsToLaterBlocks(ac.Queue, block, current.RunwaysCrossedInTransmission);
        CheckVectoringWarning(ac, captured, hadProcedure, hadProcedureAltitudes);
        return outcome.Build(captured, ac);
    }

    /// <summary>
    /// The instructor-guidance refusal for a no-route <c>HS</c> given to one of the stationary holds ahead of a route-building
    /// command later in the transmission, or null. The readback would stand on no route at all and then be overtaken by a route
    /// with no such bar, so the pilot would taxi through a hold short it acknowledged. An <c>HS</c> after the route command is
    /// left alone, and the refusal is instructor guidance, never a pilot unable.
    /// </summary>
    private static CommandResult? HoldShortAheadOfRouteRefusal(CompoundCommand compound, AircraftState aircraft)
    {
        if (!StationaryHolds.IsHolding(aircraft.Phases?.CurrentPhase) || (aircraft.ActiveOrStoredTaxiRoute is not null))
        {
            return null;
        }

        List<(ParsedCommand Command, int Block, int Index)> order =
        [
            .. compound.Blocks.SelectMany((block, b) => block.Commands.Select((cmd, i) => (Command: cmd, Block: b, Index: i))),
        ];
        int firstRouteIndex = order.FindIndex(entry => BuildsTaxiRoute(entry.Command));
        for (int position = 0; (firstRouteIndex > 0) && (position < firstRouteIndex); position++)
        {
            (ParsedCommand command, int block, int _) = order[position];
            if ((command is HoldShortCommand) && (compound.Blocks[block].Condition is null))
            {
                return WithRejectedCommand(OperatorGuidanceRefusal(HoldShortAfterRouteHint), command);
            }
        }

        return null;
    }

    /// <summary>
    /// The same refusal for the block command at <paramref name="index"/>: a no-route <c>HS</c> in one of the stationary holds
    /// with a route-building command later in the block or in a block still queued behind it in the same transmission. The
    /// phase is the one the block started in, so a driver that clears the hold with the same block cannot hide the refusal.
    /// </summary>
    private static CommandResult? HoldShortAheadOfRouteRefusal(
        List<ParsedCommand> commands,
        int index,
        AircraftState aircraft,
        CommandBlock block,
        Phase? phaseAtStart
    )
    {
        if (!StationaryHolds.IsHolding(phaseAtStart) || (aircraft.ActiveOrStoredTaxiRoute is not null) || (commands[index] is not HoldShortCommand))
        {
            return null;
        }

        bool routeAfter = commands.Skip(index + 1).Any(BuildsTaxiRoute) || QueuedCommandsAfter(aircraft.Queue, block).Any(BuildsTaxiRoute);
        return routeAfter ? WithRejectedCommand(OperatorGuidanceRefusal(HoldShortAfterRouteHint), commands[index]) : null;
    }

    /// <summary>The commands of the blocks still queued behind <paramref name="block"/> in its transmission.</summary>
    private static IEnumerable<ParsedCommand> QueuedCommandsAfter(CommandQueue queue, CommandBlock block)
    {
        int index = queue.Blocks.IndexOf(block);
        return index < 0
            ? []
            : queue
                .Blocks.Skip(index + 1)
                .Where(queued => (queued.TransmissionId == block.TransmissionId) && !queued.IsApplied)
                .SelectMany(queued => queued.ParsedCommands ?? []);
    }

    /// <summary>The hint for an <c>HS</c> given ahead of the route it belongs on.</summary>
    private const string HoldShortAfterRouteHint = "Give HS after the taxi route, e.g. TAXIAUTO 30, HS B";

    /// <summary>
    /// The commands whose handlers write the taxi route the aircraft will drive: TAXI, TAXIAUTO and RTAXI
    /// (<see cref="GroundCommandHandler.TryTaxi"/>, <see cref="GroundCommandHandler.TryTaxiAuto"/>,
    /// <see cref="GroundCommandHandler.TryReRouteTaxi"/>), which set <c>Ground.AssignedTaxiRoute</c>, a TAXI given on the
    /// landing rollout, which stores <c>PhaseList.TaxiRoute</c>, and a CROSS from a held bar, which starts a crossing route. A
    /// PUSH builds a push plan instead, and its route arrives with the TAXI after it.
    /// </summary>
    private static bool BuildsTaxiRoute(ParsedCommand cmd) => cmd is TaxiCommand or TaxiAutoCommand or ReRouteTaxiCommand or CrossRunwayCommand;

    /// <summary>What <see cref="ApplyCapturedCommands"/> collects from each applied command of a block, for the block's one result.</summary>
    private sealed class CapturedBlockOutcome
    {
        private readonly List<string> _messages = [];
        private readonly List<CrossingUnable> _crossingUnables = [];
        private readonly BlockTaxiReadback _taxiReadback = new();
        private readonly List<HandlerReadback> _readbacks = [];
        private TaxiCommand? _reRouteAs;
        private PilotSpeechText? _remark;
        private string? _carriedCrossing;
        private bool _endedRunwayHoldShorts;

        /// <summary>Collects what an applied command's result tells the controller and the pilot reads back.</summary>
        public void Observe(CommandResult result)
        {
            if (result.Message is not null)
            {
                _messages.Add(result.Message);
            }

            _readbacks.AddRange(result.PilotReadbacks);
            _reRouteAs ??= result.ReRouteAppliedAs;
            _remark ??= result.PilotRemark;
            _carriedCrossing ??= result.CarriedCrossingLabel;
            _endedRunwayHoldShorts |= result.EndedRunwayHoldShorts;
            _crossingUnables.AddRange(result.CrossingUnables ?? []);
            _taxiReadback.ObserveApplied(result);
        }

        /// <summary>The block's one successful result from everything collected.</summary>
        public CommandResult Build(List<ParsedCommand> captured, AircraftState ac) =>
            new CommandResult(true, _messages.Count > 0 ? string.Join(", ", _messages) : null)
            {
                ReRouteAppliedAs = _reRouteAs,
                CrossingUnables = _crossingUnables,
                PilotRemark = _remark,
                CarriedCrossingLabel = _carriedCrossing,
                EndedRunwayHoldShorts = _endedRunwayHoldShorts,
            }.WithPilotReadbacks(_taxiReadback.SettleBlock(_readbacks, captured, ac));
    }
}
