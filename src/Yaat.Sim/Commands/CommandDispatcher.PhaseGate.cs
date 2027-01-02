using Microsoft.Extensions.Logging;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Commands;

/// <summary>Defers compounds behind a leading wait or give-way and gates commands against the active phase.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Defers a compound whose first block is a bare (unconditioned) WAIT behind it: the remaining blocks become the payload,
    /// validated now but dispatched later when the timer expires. The route guarantees both the WAIT and the payload —
    /// <see cref="PlanGateOrTransparentRoute"/> picks <see cref="DispatchRoute.LeadingWait"/> only when the strip yields one —
    /// so a missing gate fails loudly instead of falling back to the queue.
    /// </summary>
    private static CommandResult TryDeferLeadingWait(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        ParsedBlock firstBlock = compound.Blocks[0];

        // Find a WAIT command in the first block (could be sole command or parallel with others)
        WaitCommand? waitCmd = null;
        WaitDistanceCommand? waitDistCmd = null;
        foreach (ParsedCommand cmd in firstBlock.Commands)
        {
            if (cmd is WaitCommand w)
            {
                waitCmd = w;
                break;
            }

            if (cmd is WaitDistanceCommand wd)
            {
                waitDistCmd = wd;
                break;
            }
        }

        // Build payload: sibling commands from the same block (minus WAIT) + subsequent blocks.
        // "WAIT 10, FH 270" → payload is [FH 270]; "WAIT 10; FH 270" → payload is [FH 270].
        List<ParsedBlock> payloadBlocks =
            StripDeferralGateBlocks(compound)
            ?? throw new InvalidOperationException($"{aircraft.Callsign}: the leading-wait route stripped no payload");

        var payload = new CompoundCommand(payloadBlocks);

        // Validate the payload commands now so the user gets immediate feedback
        foreach (ParsedBlock block in payloadBlocks)
        {
            foreach (ParsedCommand cmd in block.Commands)
            {
                if (CommandDescriber.IsGroundCommand(cmd) && !aircraft.IsOnGround)
                {
                    return new CommandResult(false, $"{CommandDescriber.DescribeInstruction(cmd)} requires the aircraft to be on the ground");
                }
            }
        }

        string payloadDesc = DescribeDeferredPayload(payload);

        DeferredDispatch deferred;
        string timerDesc;
        if (waitCmd is not null)
        {
            deferred = new DeferredDispatch(waitCmd.Seconds, payload)
            {
                SourceText = compound.SourceText,
                IsScenarioScripted = ctx.IsScenarioScripted,
                IsControllerAi = ctx.IsControllerAi,
                FacilityHint = ctx.FacilityHint,
                ActingAs = ctx.ActingAs,
                GivenBeforeHold = ctx.GivenBeforeHold,
                DestinationNamed = ctx.DestinationNamed,
            };
            timerDesc = $"{waitCmd.Seconds}s";
        }
        else if (waitDistCmd is not null)
        {
            deferred = new DeferredDispatch(payload, waitDistCmd.DistanceNm)
            {
                SourceText = compound.SourceText,
                IsScenarioScripted = ctx.IsScenarioScripted,
                IsControllerAi = ctx.IsControllerAi,
                FacilityHint = ctx.FacilityHint,
                ActingAs = ctx.ActingAs,
                GivenBeforeHold = ctx.GivenBeforeHold,
                DestinationNamed = ctx.DestinationNamed,
            };
            timerDesc = $"{waitDistCmd.DistanceNm}nm";
        }
        else
        {
            throw new InvalidOperationException($"{aircraft.Callsign}: the leading-wait route found no WAIT command");
        }

        aircraft.DeferredDispatches.Add(deferred);
        return new CommandResult(true, $"Will execute in {timerDesc}: {payloadDesc}");
    }

    /// <summary>
    /// A deferred payload as it will be when it fires (<see cref="RewriteTypedBlocks"/>), which every text that shows one reads, so
    /// "CTOPP, DCTF SUNOL" is one clearance with a direct; as typed when the rewrite refuses it.
    /// </summary>
    internal static CompoundCommand DeferredPayloadAsFired(CompoundCommand payload)
    {
        CompoundCommand rewritten = payload;
        return RewriteTypedBlocks(ref rewritten) is null ? rewritten : payload;
    }

    /// <summary>A deferred payload as its acceptance reads it (<see cref="DeferredPayloadAsFired"/>).</summary>
    private static string DescribeDeferredPayload(CompoundCommand payload) =>
        string.Join(
            " ; then ",
            DeferredPayloadAsFired(payload).Blocks.Select(b => string.Join(", ", b.Commands.Select(CommandDescriber.DescribeNatural)))
        );

    /// <summary>
    /// Builds the payload blocks a deferred dispatch runs when its gate fires, by stripping that gate off
    /// <paramref name="compound"/>: a <c>WAIT</c>/<c>WAITD</c> command out of the first block's commands, or a
    /// give-way condition off the first block. Returns null when there is no gate to strip, or when stripping leaves
    /// nothing to run (a bare <c>WAIT</c>).
    ///
    /// Shared by the two dispatch paths that create deferrals and by <see cref="DeferredDispatch.FromSnapshot"/>,
    /// which re-parses the stored source text — gate still attached — and has to strip it exactly the same way. One
    /// implementation is the point: while these were separate, a restored <c>WAIT</c> re-deferred itself and restarted
    /// its full countdown, and a restored <c>BEHIND</c> could be rejected outright and drop its clearance.
    /// </summary>
    internal static List<ParsedBlock>? StripDeferralGateBlocks(CompoundCommand compound)
    {
        if (compound.Blocks.Count == 0)
        {
            return null;
        }

        ParsedBlock firstBlock = compound.Blocks[0];
        var payloadBlocks = new List<ParsedBlock>();

        if (firstBlock.Condition is GiveWayCondition)
        {
            payloadBlocks.Add(new ParsedBlock(null, firstBlock.Commands));
        }
        else
        {
            // Drop the first WAIT/WAITD instance only, mirroring the dispatch path — a second one in the same block
            // stays part of the payload.
            ParsedCommand? gate = firstBlock.Commands.FirstOrDefault(c => c is WaitCommand or WaitDistanceCommand);
            if (gate is null)
            {
                return null;
            }

            var siblings = firstBlock.Commands.Where(c => c != gate).ToList();
            if (siblings.Count > 0)
            {
                payloadBlocks.Add(new ParsedBlock(firstBlock.Condition, siblings));
            }
        }

        for (int i = 1; i < compound.Blocks.Count; i++)
        {
            payloadBlocks.Add(compound.Blocks[i]);
        }

        return payloadBlocks.Count > 0 ? payloadBlocks : null;
    }

    /// <summary>
    /// <see cref="StripDeferralGateBlocks"/> for a deferral restored from its source text. When <paramref name="destinationNamed"/>, the
    /// blocks ahead of the gate applied at issue (<c>APT KOAK; WAIT 60 ERD 28R</c>) and stay out of the payload: applied again, the
    /// <c>APT</c> would undo a destination given since.
    /// </summary>
    internal static List<ParsedBlock>? RestoredPayloadBlocks(CompoundCommand compound, bool destinationNamed) =>
        StripDeferralGateBlocks(
            destinationNamed ? new CompoundCommand([.. compound.Blocks.SkipWhile(block => !HoldsDeferralGate(block))]) : compound
        );

    private static bool HoldsDeferralGate(ParsedBlock block) =>
        (block.Condition is GiveWayCondition)
        || ((block.Condition is null) && block.Commands.Exists(command => command is WaitCommand or WaitDistanceCommand));

    /// <summary>
    /// Whether <see cref="TryDeferLeadingWait"/> defers <paramref name="compound"/>: an unconditioned first block holding a
    /// <c>WAIT</c>/<c>WAITD</c> with something left to run once it is stripped (a bare WAIT is queued instead).
    /// </summary>
    internal static bool DefersBehindLeadingWait(CompoundCommand compound) =>
        (compound.Blocks[0].Condition is null) && (StripDeferralGateBlocks(compound) is not null);

    /// <summary>Whether <see cref="TryDeferGiveWay"/> takes <paramref name="compound"/>: a first block behind a give-way condition.</summary>
    private static bool DefersBehindGiveWay(CompoundCommand compound) => compound.Blocks[0].Condition is GiveWayCondition;

    /// <summary>
    /// Defers a compound whose first block is behind a give-way condition as a give-way-gated deferred dispatch: the aircraft
    /// stays in its current phase (e.g. AtParkingPhase) and the payload dispatches fresh when the target passes. The route
    /// guarantees the give-way head and the payload behind it, so a missing one fails loudly rather than dropping the
    /// clearance.
    ///
    /// When <paramref name="ctx"/>.FindAircraft is wired (production), an unresolved target callsign is hard-rejected so typos
    /// don't silently fire the deferred payload via the "target gone → MET" shortcut in IsGiveWayMet.
    /// </summary>
    private static CommandResult TryDeferGiveWay(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if ((compound.Blocks[0].Condition is not GiveWayCondition gw) || (StripDeferralGateBlocks(compound) is not { } payloadBlocks))
        {
            throw new InvalidOperationException($"{aircraft.Callsign}: the give-way route has no give-way head with a payload");
        }

        if ((ctx.FindAircraft is { } findAircraft) && (findAircraft(gw.TargetCallsign) is null))
        {
            return new CommandResult(false, $"BEHIND target {gw.TargetCallsign} not found");
        }

        var payload = new CompoundCommand(payloadBlocks) { SourceText = compound.SourceText };

        string payloadDesc = DescribeDeferredPayload(payload);

        // The deferred-dispatch carries its own GiveWayTarget gate; no need to mirror
        // it onto aircraft.Ground.Hold during the wait — the aircraft remains under its
        // prior phase control until the condition fires and the payload dispatches.
        aircraft.DeferredDispatches.Add(
            new DeferredDispatch(payload, gw.TargetCallsign)
            {
                SourceText = compound.SourceText,
                IsScenarioScripted = ctx.IsScenarioScripted,
                IsControllerAi = ctx.IsControllerAi,
                FacilityHint = ctx.FacilityHint,
                ActingAs = ctx.ActingAs,
                GivenBeforeHold = ctx.GivenBeforeHold,
                DestinationNamed = ctx.DestinationNamed,
            }
        );
        return new CommandResult(true, $"After {gw.TargetCallsign} passes: {payloadDesc}");
    }

    /// <summary>
    /// Handles command dispatch when aircraft has an active phase.
    /// Returns a result if the command was handled (accepted or rejected),
    /// or null if phases were cleared and normal dispatch should proceed.
    /// </summary>
    private static CommandResult? DispatchWithPhase(CompoundCommand compound, AircraftState aircraft, Phase currentPhase, DispatchContext ctx)
    {
        // Conditional leading blocks (AT FIX, LV altitude, distance-final, on-handoff, ground-entity) defer to the queue's
        // trigger machinery: the wrapped command hasn't fired yet, so the active phase must not be torn down for it (WAIT /
        // GiveWay are short-circuited earlier). Returning null routes the compound through DryRunValidate + EnqueueBlocks,
        // where the block gets a BlockTrigger and waits for it to fire.
        if (compound.Blocks[0].Condition is not null)
        {
            return null;
        }

        // Within a parallel block the phase-interactive command drives the phase gate; its
        // phase-transparent siblings (squawk / ident / say / …) are metadata setters that every
        // phase tolerates. Gating on a leading transparent command wrongly rejects the whole block:
        // "SQ, SQNORM, PUSH" at parking loses the IsAllTransparent fast path (PUSH is interactive),
        // and AtParkingPhase.CanAcceptCommand rejects Squawk — even though each command succeeds
        // when issued on its own.
        ParsedBlock gateBlock = compound.Blocks[0];
        int driverIdx = FindPhaseGateDriverIndex(gateBlock);
        ParsedCommand firstCmd = gateBlock.Commands[driverIdx];

        if (PrePhaseGateRefusal(firstCmd, aircraft) is { } refusal)
        {
            return refusal;
        }

        CanonicalCommandType cmdType = PhaseGateType(CommandDescriber.ToCanonicalType(firstCmd));
        if (BypassesPhaseGate(firstCmd, aircraft, currentPhase, cmdType))
        {
            return null;
        }

        // An altitude assignment on an approach leg with the approach clearance in force: outside the final approach fix the
        // approach is kept (the altitude is held once it applies, in BuildApplyAction); inside it the approach is cancelled.
        if (ApproachAltitudeVerdict(firstCmd, aircraft, currentPhase, ctx) is { } verdict)
        {
            return verdict == ApproachAltitudeOutcome.CancelApproach ? PhaseShouldBeCleared : null;
        }

        // Try tower/ground-specific handling first (phase-interactive commands)
        if (ApplyTowerDriverBlock(new TowerDriverBlock(gateBlock, driverIdx, currentPhase, ctx), aircraft) is { } towerResult)
        {
            return towerResult;
        }

        return JudgeDriverAtPhaseGate(firstCmd, currentPhase, cmdType);
    }

    /// <summary>
    /// Whether the phase-gate driver goes through without the gate (null from <see cref="DispatchWithPhase"/>): a
    /// phase-transparent command (pure status-flag setters such as RFIS/RTIS and their forced variants, with no
    /// navigation/altitude/speed effect, which must never clear a phase; they route through normal dispatch), a sim-control
    /// bypass (the destructive WARP/WARPG teleports, whose handlers clear the phases and route themselves and whose All
    /// dimension supersedes the queue and pending WAITs: there is nothing for the gate to protect), a command whose handler
    /// judges the phase (<see cref="IsPhaseJudgedByHandler"/>), or a bare WAIT keeping the phase
    /// (<see cref="IsBareWaitKeepingThePhase"/>).
    /// </summary>
    private static bool BypassesPhaseGate(ParsedCommand firstCmd, AircraftState aircraft, Phase currentPhase, CanonicalCommandType cmdType) =>
        IsPhaseTransparentCommand(cmdType)
        || IsSimControlBypass(cmdType)
        || IsPhaseJudgedByHandler(firstCmd)
        || IsBareWaitKeepingThePhase(firstCmd, aircraft, currentPhase, cmdType);

    /// <summary>
    /// The phase gate's verdict on a driver no tower handler claims: a rejection fails the transmission; a command that clears
    /// the phase returns the <see cref="PhaseShouldBeCleared"/> sentinel, so DispatchCompound validates it before the phases
    /// are cleared and an invalid command leaves them intact; an allowed one returns null, its phase notification deferred to
    /// <see cref="BuildApplyAction"/> after a successful apply so a later validation or apply failure does not release
    /// internal state (an RV SID hold, say).
    /// </summary>
    private static CommandResult? JudgeDriverAtPhaseGate(ParsedCommand firstCmd, Phase currentPhase, CanonicalCommandType cmdType)
    {
        CommandAcceptance acceptance = currentPhase.CanAcceptCommand(cmdType);
        if (acceptance.IsRejected)
        {
            string reason = acceptance.Reason ?? $"Cannot accept {CommandDescriber.DescribeInstruction(firstCmd)} during {currentPhase.Name}";
            return WithRejectedCommand(new CommandResult(false, reason), firstCmd);
        }

        return acceptance.ClearsThePhase ? PhaseShouldBeCleared : null;
    }

    /// <summary>
    /// A bare WAIT or WAITD (nothing chained: a WAIT with a payload was deferred before the phase gate) only queues a pause,
    /// so it keeps whatever phase is active: on an approach leg with the approach clearance in force, and in every phase
    /// whose acceptance would otherwise clear the phase for it (a VFR final). A phase that refuses it (pushback) still
    /// refuses it.
    /// </summary>
    private static bool IsBareWaitKeepingThePhase(ParsedCommand firstCmd, AircraftState aircraft, Phase currentPhase, CanonicalCommandType cmdType)
    {
        if (firstCmd is not (WaitCommand or WaitDistanceCommand))
        {
            return false;
        }

        if ((aircraft.Phases?.ActiveApproach is not null) && ApproachAltitudeHold.IsApproachPhase(currentPhase))
        {
            return true;
        }

        return !currentPhase.CanAcceptCommand(cmdType).IsRejected;
    }

    /// <summary>
    /// The refusal a phase-gate driver gets before the phase is consulted, or null. An unsupported command must never
    /// interact with phases (the old default fallback in ToCanonicalType mapped it to FlyHeading, which triggered
    /// ClearsPhase and destroyed pattern state). An OC refused for an approach, a pending approach clearance or the ground
    /// is refused before any phase can clear, naming the approach the phase gate cannot see.
    /// </summary>
    private static CommandResult? PrePhaseGateRefusal(ParsedCommand firstCmd, AircraftState aircraft) =>
        firstCmd switch
        {
            UnsupportedCommand unsupported => new CommandResult(false, $"Command not yet supported: {unsupported.RawText}"),
            ProceedOnCourseCommand when FlightCommandHandler.OnCourseRefusal(aircraft) is { } onCourse => WithRejectedCommand(onCourse, firstCmd),
            _ => null,
        };

    /// <summary>
    /// The gate block whose driver a tower handler claims (<see cref="ApplyTowerDriverBlock"/>): the block, its driver's index,
    /// the phase the driver is judged in and the transmission's context.
    /// </summary>
    private readonly record struct TowerDriverBlock(ParsedBlock GateBlock, int DriverIdx, Phase CurrentPhase, DispatchContext Ctx)
    {
        /// <summary>The command the tower handler claims: the gate block's command at <see cref="DriverIdx"/>.</summary>
        public ParsedCommand Driver => GateBlock.Commands[DriverIdx];
    }

    /// <summary>
    /// What applying a tower driver's block did: its result (null when no tower handler claims the driver) and, when a sibling
    /// failed, that sibling's own failure and the sibling itself.
    /// </summary>
    private readonly record struct TowerBlockOutcome(CommandResult? Result, CommandResult? SiblingFailure, ParsedCommand? FailedSibling);

    /// <summary>
    /// The tower path of the phase gate: a tower handler claims the gate block's driver, and the block's other commands apply
    /// after it (<see cref="ApplyTowerDriverSiblings"/>). A block of more than one command is applied on a dry-run copy first
    /// (<see cref="TowerBlockDryRunRefusal"/>): a sibling that fails there, refused at the then-current phase's gate
    /// (<see cref="SiblingGateRefusal"/>) or by its own handler, refuses the whole transmission before the aircraft is
    /// touched, so "CTO, SPD 230" on a lined-up aircraft does not take off. Null when no tower handler claims the driver.
    /// </summary>
    private static CommandResult? ApplyTowerDriverBlock(TowerDriverBlock towerBlock, AircraftState aircraft)
    {
        if ((towerBlock.GateBlock.Commands.Count > 1) && (TowerBlockDryRunRefusal(towerBlock, aircraft) is { } refusal))
        {
            return refusal;
        }

        TowerBlockOutcome outcome = ApplyTowerBlockOn(towerBlock, aircraft);
        if (outcome.FailedSibling is { } diverged)
        {
            // The copy applied every sibling, so the aircraft and its copy diverged; the failure still refuses the transmission.
            Log.PassedTheDryRunOfIts(aircraft.Callsign, CommandDescriber.DescribeNatural(diverged));
        }

        return outcome.Result;
    }

    /// <summary>
    /// The refusal of a tower driver's block judged on a dry-run copy of the aircraft: the first sibling's own failure there,
    /// or null when the copy applies the whole block (or no tower handler claims its driver, or its driver fails, which the
    /// real apply reports itself).
    /// </summary>
    private static CommandResult? TowerBlockDryRunRefusal(TowerDriverBlock towerBlock, AircraftState aircraft)
    {
        AircraftState clone = CloneForDryRun(aircraft, towerBlock.Ctx);
        if (clone.Phases?.CurrentPhase is not { } clonePhase)
        {
            return null;
        }

        TowerDriverBlock cloneBlock = towerBlock with { CurrentPhase = clonePhase, Ctx = DryRunContext(towerBlock.Ctx) };
        return ApplyTowerBlockOn(cloneBlock, clone).SiblingFailure;
    }

    /// <summary>Applies a tower driver's block to <paramref name="aircraft"/>: the driver through its tower handler, then its siblings.</summary>
    private static TowerBlockOutcome ApplyTowerBlockOn(TowerDriverBlock towerBlock, AircraftState aircraft)
    {
        ParsedBlock gateBlock = towerBlock.GateBlock;
        CommandResult? towerResult = TryApplyTowerCommand(
            towerBlock.Driver,
            aircraft,
            towerBlock.CurrentPhase,
            ForBlockCommand(
                towerBlock.Ctx,
                gateBlock.Commands,
                towerBlock.DriverIdx,
                ApproachCommandHandler.PresentAltitudeRoundedToTravel(aircraft)
            ),
            firedFromQueue: false
        );
        if (towerResult is null)
        {
            return default;
        }

        return towerResult.Success
            ? ApplyTowerDriverSiblings(towerResult, towerBlock, aircraft)
            : new TowerBlockOutcome(WithRejectedCommand(towerResult, towerBlock.Driver), null, null);
    }

    /// <summary>
    /// After the gate block's tower driver applied: dispatches the other parallel commands in the same block (e.g. CLAND after
    /// EF 28L, or CROSS after TAXI), collecting every per-command message so the RPO sees the full outcome — without this,
    /// CLAND's "Cleared to land 28L" would be silently dropped and the user would think only the EF took effect. A TAXI driver's
    /// route readback is read again once a <c>CROSS</c> or <c>RES</c> sibling pre-cleared a hold short on its route
    /// (<see cref="BlockTaxiReadback"/>). A sibling that fails, refused at the phase gate or by its own handler, fails the
    /// transmission; <see cref="ApplyTowerDriverBlock"/> has judged the block on a dry-run copy before this runs on the aircraft.
    /// </summary>
    private static TowerBlockOutcome ApplyTowerDriverSiblings(CommandResult towerResult, TowerDriverBlock towerBlock, AircraftState aircraft)
    {
        var collected = new TowerSiblingMessages(towerResult);
        ParsedBlock gateBlock = towerBlock.GateBlock;
        int presentAltitudeFt = ApproachCommandHandler.PresentAltitudeRoundedToTravel(aircraft);
        DispatchContext ctx = AfterCrossing(towerBlock.Ctx, towerResult);
        for (int i = 0; i < gateBlock.Commands.Count; i++)
        {
            if (i == towerBlock.DriverIdx)
            {
                continue;
            }

            ParsedCommand sibling = gateBlock.Commands[i];
            CommandResult? subResult = ApplyParallelSibling(
                sibling,
                aircraft,
                towerBlock.CurrentPhase,
                ForBlockCommand(ctx, gateBlock.Commands, i, presentAltitudeFt),
                towerBlock.Driver
            );
            if (subResult is { Success: false })
            {
                return new TowerBlockOutcome(collected.Failure(subResult, sibling), WithRejectedCommand(subResult, sibling), sibling);
            }

            collected.Observe(subResult);
            ctx = AfterCrossing(ctx, subResult);
        }

        return new TowerBlockOutcome(collected.Build(towerResult, gateBlock, aircraft), null, null);
    }

    /// <summary>What <see cref="ApplyTowerDriverSiblings"/> collects from the driver and each applied sibling for the block's one result.</summary>
    private sealed class TowerSiblingMessages
    {
        private readonly List<string> _messages = [];
        private readonly BlockTaxiReadback _taxiReadback = new();
        private readonly List<HandlerReadback> _readbacks = [];
        private TaxiCommand? _siblingReRouteAs;
        private PilotSpeechText? _siblingRemark;
        private string? _siblingCrossing;
        private readonly List<string> _runwaysCleared = [];

        /// <summary>Starts the collection with the driver's result: its message, when it has one, its handler readbacks and its taxi readback.</summary>
        public TowerSiblingMessages(CommandResult towerResult)
        {
            if (!string.IsNullOrEmpty(towerResult.Message))
            {
                _messages.Add(towerResult.Message);
            }

            _readbacks.AddRange(towerResult.PilotReadbacks);
            _runwaysCleared.AddRange(towerResult.RunwaysClearedToCross);
            _taxiReadback.ObserveApplied(towerResult);
        }

        /// <summary>
        /// Collects an applied sibling's message, re-route, remark, carried crossing and taxi readback; null (nothing applied) is skipped.
        /// </summary>
        public void Observe(CommandResult? subResult)
        {
            if (subResult is null)
            {
                return;
            }

            if (!string.IsNullOrEmpty(subResult.Message))
            {
                _messages.Add(subResult.Message);
            }

            // A sibling RTAXI's applied TAXI rides out with the transmission's result, so the pilot reads the route back.
            _siblingReRouteAs ??= subResult.ReRouteAppliedAs;
            _siblingRemark ??= subResult.PilotRemark;
            _siblingCrossing ??= subResult.CarriedCrossingLabel;
            _runwaysCleared.AddRange(subResult.RunwaysClearedToCross);
            _taxiReadback.ObserveApplied(subResult);
        }

        /// <summary>A sibling's failure after the driver applied, beside the messages so far ("…; but …").</summary>
        public CommandResult Failure(CommandResult subResult, ParsedCommand sibling)
        {
            string combinedFail =
                _messages.Count > 0 ? $"{string.Join(", ", _messages)}; but {subResult.Message}" : subResult.Message ?? "Subsequent command failed";
            return WithRejectedCommand(new CommandResult(false, combinedFail), sibling);
        }

        /// <summary>The block's one result: the driver's, with the collected messages, the driver's readbacks settled, and the re-route.</summary>
        public CommandResult Build(CommandResult towerResult, ParsedBlock gateBlock, AircraftState aircraft) =>
            (
                towerResult with
                {
                    Message = _messages.Count <= 1 ? towerResult.Message : string.Join(", ", _messages),
                    ReRouteAppliedAs = towerResult.ReRouteAppliedAs ?? _siblingReRouteAs,
                    PilotRemark = towerResult.PilotRemark ?? _siblingRemark,
                    CarriedCrossingLabel = towerResult.CarriedCrossingLabel ?? _siblingCrossing,
                    RunwaysClearedToCross = _runwaysCleared,
                }
            ).WithPilotReadbacks(_taxiReadback.SettleBlock(_readbacks, gateBlock.Commands, aircraft));
    }

    /// <summary>What an altitude assignment does to the instrument approach it is given on (<see cref="ApproachAltitudeVerdict"/>).</summary>
    private enum ApproachAltitudeOutcome
    {
        /// <summary>Outside the final approach fix: the approach is kept and the altitude held until established.</summary>
        KeepAndHold,

        /// <summary>Inside the final approach fix: the approach is cancelled.</summary>
        CancelApproach,
    }

    /// <summary>
    /// The one rule for an altitude assignment (CM, DM, a forced altitude, an expedite with an altitude) on an approach leg with
    /// the approach clearance in force, whatever the phase's own table says: outside the published final approach fix it keeps
    /// the approach and is held until established, inside it cancels the approach. Null when the rule does not apply (no
    /// approach clearance, not an approach leg, not an altitude assignment, or a VFR at-or-above / at-or-below altitude): the
    /// phase's own <see cref="Phase.CanAcceptCommand"/> decides. Read by the live gate, a fired queued block and the
    /// phase-transparent fast path alike.
    /// </summary>
    private static ApproachAltitudeOutcome? ApproachAltitudeVerdict(
        ParsedCommand cmd,
        AircraftState aircraft,
        Phase currentPhase,
        DispatchContext ctx
    )
    {
        if ((aircraft.Phases?.ActiveApproach is null) || !ApproachAltitudeHold.IsApproachPhase(currentPhase) || !IsApproachAltitudeAssignment(cmd))
        {
            return null;
        }

        return ApproachAltitudeHold.IsOutsideFaf(aircraft, ctx.GroundLayout)
            ? ApproachAltitudeOutcome.KeepAndHold
            : ApproachAltitudeOutcome.CancelApproach;
    }

    /// <summary>
    /// CM (not the VFR at-or-above / at-or-below form <see cref="FlightCommandHandler"/> applies as a restriction), DM, a forced
    /// altitude, and an expedite that carries its own altitude.
    /// </summary>
    private static bool IsApproachAltitudeAssignment(ParsedCommand cmd) => AssignedAltitudeOf(cmd) is not null;

    /// <summary>
    /// Applies an altitude assignment the approach keeps, then holds it until established. A maintain that omits an earlier
    /// crossing cancels it (AIM 4-4-10.g), so the marks of crossings given in earlier transmissions are cleared from the
    /// chain (<see cref="ApproachDirectCrossings.ClearMarksAhead"/>); one given in the same transmission stands, and the
    /// maintain is held after it once it is flown (AIM 4-4-10.g Example 2; <see cref="ApproachDirectCrossings.HoldAfterOwnCrossings"/>).
    /// A maintain given with a crossing at the fix flown to, on a leg that keeps no hold, is not held: the crossing governs the
    /// leg and the published approach past it (<see cref="ApproachDirectCrossings.ReleaseForOwnCrossingFlownTo"/>).
    /// </summary>
    private static CommandResult ApplyAndHoldApproachAltitude(ParsedCommand cmd, AircraftState aircraft, DispatchContext ctx)
    {
        CommandResult result = ApplyCommand(cmd, aircraft, ctx);
        if ((!result.Success) || (aircraft.Phases is not { } phases))
        {
            return result;
        }

        ApproachDirectCrossings.ClearMarksAhead(phases, (ctx.TransmissionId == 0) ? null : ctx.TransmissionId);
        ApproachDirectCrossings.HoldAfterOwnCrossings(phases, ctx.TransmissionId, AssignedAltitudeOf(cmd));
        if (!ApproachDirectCrossings.ReleaseForOwnCrossingFlownTo(aircraft, phases, ctx.TransmissionId))
        {
            ApproachAltitudeHold.HoldIfOutsideFaf(aircraft, ctx.GroundLayout);
        }

        return result;
    }

    /// <summary>
    /// An altitude assignment that would cancel the approach is first validated alone on a clone (<see cref="DryRunValidate"/>):
    /// its refusal, returned before anything is cleared, so an unable leaves the approach, its phases and the queue untouched;
    /// null when it would succeed.
    /// </summary>
    private static CommandResult? RefusedApproachCancel(ParsedCommand cmd, AircraftState aircraft, DispatchContext ctx) =>
        DryRunValidate(new CompoundCommand([new ParsedBlock(null, [cmd])]), aircraft, ctx, clearsPhaseChain: false);

    /// <summary>
    /// An altitude assignment inside the final approach fix applied after a dry run: refused with the approach in place
    /// (<see cref="RefusedApproachCancel"/>), or the phase chain is cleared and the command applied.
    /// </summary>
    private static CommandResult CancelApproachAndApply(ParsedCommand cmd, AircraftState aircraft, DispatchContext ctx)
    {
        if (RefusedApproachCancel(cmd, aircraft, ctx) is { } refused)
        {
            return refused;
        }

        ClearPhaseChain(aircraft, CommandDescriber.DescribeNatural(cmd));
        return ApplyCommand(cmd, aircraft, ctx);
    }

    /// <summary>
    /// True when a parsed command is phase-transparent — a pure transponder/metadata setter
    /// (squawk, ident, say, scratchpad, …) that no phase needs to gate. Guards
    /// <see cref="UnsupportedCommand"/>, which <see cref="CommandDescriber.ToCanonicalType"/> throws on.
    /// </summary>
    private static bool IsTransparentCommand(ParsedCommand cmd) =>
        cmd is not UnsupportedCommand && CommandDescriber.IsPhaseTransparent(CommandDescriber.ToCanonicalType(cmd));

    /// <summary>
    /// Whether a command reaches the active phase's <see cref="Phase.CanAcceptCommand"/> gate at all. A
    /// phase-transparent command (squawk, ident, say, strip op), a gate bypass
    /// (<see cref="IsPhaseTransparentCommand"/>'s RFIS/RTIS/REPORT family and <see cref="IsSimControlBypass"/>'s
    /// WARP/WARPG) and an unsupported verb never do: they apply, or are refused, without the phase being
    /// consulted. <see cref="DispatchWithPhase"/>'s driver selection, the deferred-dispatch pushback hold, the idle
    /// queue's acceptance pre-check (<c>FlightPhysics.IdlePhaseAcceptsBlock</c>) and <c>ApproachDirectTo</c> all share
    /// it, so no two of them can drift on what the gate sees.
    /// </summary>
    internal static bool ReachesPhaseGate(ParsedCommand cmd)
    {
        if (cmd is UnsupportedCommand)
        {
            return false;
        }

        CanonicalCommandType type = CommandDescriber.ToCanonicalType(cmd);
        return !CommandDescriber.IsPhaseTransparent(type) && !IsPhaseTransparentCommand(type) && !IsSimControlBypass(type);
    }

    /// <summary>
    /// Index of the command in a parallel block that is checked against the active phase's
    /// <see cref="Phase.CanAcceptCommand"/> — the first phase-interactive (non-transparent) command.
    /// Transparent siblings must not drive the gate: a block reaches <see cref="DispatchWithPhase"/>
    /// only because it holds at least one non-transparent command, so gating on a leading transparent
    /// one makes every phase that doesn't whitelist it (e.g. <c>AtParkingPhase</c> vs <c>Squawk</c>)
    /// reject the whole block. Falls back to 0 for an all-transparent block — unreachable now that
    /// <see cref="IsAllTransparent"/> claims all-transparent compounds and the transparent-block peel
    /// in <see cref="DispatchCompoundCore"/> strips an all-transparent Blocks[0] before the gate runs.
    /// </summary>
    private static int FindPhaseGateDriverIndex(ParsedBlock block) => FindPhaseGateDriverIndex(block.Commands);

    /// <summary>The same driver rule over a captured block's commands, for the fire-time gate.</summary>
    private static int FindPhaseGateDriverIndex(List<ParsedCommand> commands)
    {
        for (int i = 0; i < commands.Count; i++)
        {
            if (!IsTransparentCommand(commands[i]))
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>
    /// Applies one non-driver command of a parallel block after the driver was applied via the tower
    /// path. Transparent siblings never reach a tower handler, so route them through
    /// <see cref="ApplyCommand"/> — otherwise <c>PUSH, SQ 0233</c> silently drops the squawk. A
    /// non-transparent sibling the tower handlers have no arm for is judged at the phase gate like a
    /// lone command (<see cref="JudgeSiblingAtPhaseGate"/>), so <c>CTO, SPD 230</c> is refused instead of the speed
    /// being dropped silently. An altitude assignment on an approach leg follows
    /// <see cref="ApproachAltitudeVerdict"/> as it would alone: held until established outside the final approach fix,
    /// cancelling the approach inside it.
    /// </summary>
    private static CommandResult? ApplyParallelSibling(
        ParsedCommand sibling,
        AircraftState aircraft,
        Phase currentPhase,
        DispatchContext ctx,
        ParsedCommand driver
    )
    {
        Phase phase = aircraft.Phases?.CurrentPhase ?? currentPhase;
        bool transparent = IsTransparentCommand(sibling);

        // Mirror ApplyTransparentCompound: transparent commands bypass DCT-fix validation.
        DispatchContext siblingCtx = transparent ? ctx with { ValidateDctFixes = false } : ctx;
        return ApproachAltitudeVerdict(sibling, aircraft, phase, siblingCtx) switch
        {
            ApproachAltitudeOutcome.KeepAndHold => ApplyAndHoldApproachAltitude(sibling, aircraft, siblingCtx),
            ApproachAltitudeOutcome.CancelApproach => CancelApproachAndApply(sibling, aircraft, siblingCtx),
            _ => transparent ? ApplyCommand(sibling, aircraft, siblingCtx) : ApplyNonTransparentSibling(sibling, aircraft, phase, ctx, driver),
        };
    }

    /// <summary>
    /// A non-transparent sibling of a parallel block, decided the way a lone command is decided in
    /// <see cref="DispatchWithPhase"/>: an unsupported verb is refused, a command that never reaches the phase gate
    /// (<see cref="ReachesPhaseGate"/> — the phase-transparent RFIS/RTIS/REPORT/SafetyAlert/WakeAdvisory/NODEL family and
    /// the sim-control WARP/WARPG bypass) or whose handler judges the phase applies without it, a tower handler claims the
    /// sibling when it has an arm for it, and the phase gate otherwise.
    /// </summary>
    private static CommandResult? ApplyNonTransparentSibling(
        ParsedCommand sibling,
        AircraftState aircraft,
        Phase phase,
        DispatchContext ctx,
        ParsedCommand driver
    )
    {
        if (sibling is UnsupportedCommand unsupported)
        {
            return new CommandResult(false, $"Command not yet supported: {unsupported.RawText}");
        }

        if (IsPhaseJudgedByHandler(sibling) || !ReachesPhaseGate(sibling))
        {
            return ApplyCommand(sibling, aircraft, ctx);
        }

        return TryApplyTowerCommand(sibling, aircraft, phase, ctx, firedFromQueue: false)
            ?? JudgeSiblingAtPhaseGate(sibling, aircraft, phase, ctx, driver);
    }

    /// <summary>
    /// A non-transparent sibling of a parallel block that no tower handler claims, judged at the phase gate the way a
    /// lone command is judged in <see cref="DispatchWithPhase"/>: a rejection refuses the whole transmission
    /// (<see cref="SiblingGateRefusal"/>); a command that clears the phase is skipped (null), unless it is the altitude the
    /// entry <paramref name="driver"/> installed is flown at (<see cref="IsAltitudeOfTheEntry"/>); an allowed one applies
    /// with the caller's non-transparent context (so DCT-fix validation stays on) and, once it applied, notifies the active
    /// phase as a lone command does (<see cref="NotifyPhaseCommandAccepted"/>) — a turn that reduced the speed puts it back
    /// when it ends unless the phase knows a speed was taken over mid-manoeuvre.
    /// </summary>
    private static CommandResult? JudgeSiblingAtPhaseGate(
        ParsedCommand sibling,
        AircraftState aircraft,
        Phase phase,
        DispatchContext ctx,
        ParsedCommand driver
    )
    {
        if (SiblingGateRefusal(sibling, phase) is { } refusal)
        {
            return refusal;
        }

        if (
            phase.CanAcceptCommand(PhaseGateType(CommandDescriber.ToCanonicalType(sibling))).ClearsThePhase
            && !IsAltitudeOfTheEntry(sibling, driver, phase)
        )
        {
            return null;
        }

        CommandResult applied = ApplyCommand(sibling, aircraft, ctx);
        if (applied.Success)
        {
            NotifyPhaseCommandAccepted(aircraft, sibling, aircraft.Phases?.CurrentPhase ?? phase, ctx);
        }

        return applied;
    }

    /// <summary>
    /// Whether <paramref name="sibling"/> is a CM or DM beside the pattern entry <paramref name="driver"/> that installed
    /// <paramref name="phase"/> (<c>ERD 28R, CM 015</c>): one instruction, the entry flown at that altitude. The same altitude
    /// given alone later still cancels the entry. A final entry flies the glideslope and has none (<see cref="OrderEntryAltitudes"/>).
    /// </summary>
    private static bool IsAltitudeOfTheEntry(ParsedCommand sibling, ParsedCommand driver, Phase phase) =>
        IsClimbOrDescend(sibling)
        && PatternCommandHandler.IsPatternEntryCommand(driver)
        && (driver is not EnterFinalCommand)
        && IsFlyingToThePattern(phase);

    /// <summary>Whether <paramref name="phase"/> brings the aircraft to the pattern leg an entry joins.</summary>
    private static bool IsFlyingToThePattern(Phase? phase) => phase is PatternEntryPhase or MidfieldCrossingPhase or TeardropReentryPhase;

    /// <summary>
    /// Whether <paramref name="phase"/> is the vertical liftoff a CTOPP earlier in the same block has just installed (a CTO
    /// keeps its line-up or hold short current, so only a CTOPP puts it there, not yet ticked). Nothing but what the clearance
    /// folds in (<see cref="FoldIntoTakeoffClearance"/>) can stand beside it: a command that would clear it is refused.
    /// </summary>
    private static bool IsJustInstalledLiftoff(Phase phase) => phase is HelicopterTakeoffPhase { ElapsedSeconds: 0 };

    /// <summary>
    /// The refusal of a later command of a parallel block that the then-current phase rejects at its gate: the whole
    /// transmission is refused, "unable {command}: {reason}". Null when the command never reaches the phase gate
    /// (<see cref="ReachesPhaseGate"/>) or is judged by its handler, and when the phase accepts it or would be cleared by it (a
    /// sibling that clears the phase keeps its own handling, except beside a CTOPP: <see cref="IsJustInstalledLiftoff"/>). The one judge for every
    /// site: a typed block's dry run (<see cref="DryRunApplyCommand"/>), a tower driver's siblings
    /// (<see cref="JudgeSiblingAtPhaseGate"/>) and a fired block (<see cref="ApplyUnclaimed"/>).
    /// </summary>
    private static CommandResult? SiblingGateRefusal(ParsedCommand cmd, Phase phase)
    {
        if (IsPhaseJudgedByHandler(cmd) || !ReachesPhaseGate(cmd))
        {
            return null;
        }

        CommandAcceptance acceptance = phase.CanAcceptCommand(PhaseGateType(CommandDescriber.ToCanonicalType(cmd)));
        if (!acceptance.IsRejected && !(acceptance.ClearsThePhase && IsJustInstalledLiftoff(phase)))
        {
            return null;
        }

        string reason = acceptance.Reason ?? $"cannot accept during {phase.Name}";
        return WithRejectedCommand(new CommandResult(false, ComposeUnable(cmd, reason)), cmd);
    }

    /// <summary>
    /// Notifies the active phase that a command was accepted without clearing it.
    /// Used on immediate dispatch (<see cref="DispatchWithPhase"/>) and when a queued
    /// block fires (<see cref="BuildApplyAction"/>).
    ///
    /// The Unsupported / phase-transparent / sim-control-bypass guards below are
    /// load-bearing for the <see cref="BuildApplyAction"/> path — queued blocks reach
    /// this helper without the pre-filtering that <see cref="DispatchWithPhase"/>
    /// applies earlier (<see cref="UnsupportedCommand"/> reject at the top, then
    /// <see cref="IsPhaseTransparentCommand"/> and <see cref="IsSimControlBypass"/>
    /// short-circuits). For the immediate-dispatch caller they are redundant but
    /// harmless; do not remove them without also collapsing the BuildApplyAction
    /// invocation back into its own filter.
    /// </summary>
    private static void NotifyPhaseCommandAccepted(AircraftState aircraft, ParsedCommand cmd, Phase currentPhase, DispatchContext ctx)
    {
        if (cmd is UnsupportedCommand)
        {
            return;
        }

        CanonicalCommandType cmdType = PhaseGateType(CommandDescriber.ToCanonicalType(cmd));
        if (IsPhaseTransparentCommand(cmdType) || IsSimControlBypass(cmdType))
        {
            return;
        }

        CommandAcceptance acceptance = currentPhase.CanAcceptCommand(cmdType);
        if (acceptance.IsRejected || acceptance.ClearsThePhase)
        {
            return;
        }

        currentPhase.OnCommandAccepted(cmdType, BuildMinimalContext(aircraft, ctx.ActiveRunways, ctx.GroundLayout));
    }

    /// <summary>
    /// The canonical type an active phase's <see cref="Phase.CanAcceptCommand"/> gate reads. FOLLOWF is FOLLOW with
    /// the traffic-in-sight requirement folded into the clearance (<see cref="MarkForcedFollowInSight"/> is the whole
    /// difference), so the gate must see Follow: normalising here is what keeps FOLLOWF on its pattern leg, its
    /// final approach and its landing clearance. Every phase that lists Follow covers both without a FollowForce
    /// arm of its own, and no phase can clear a chain the plain verb would have kept.
    /// </summary>
    internal static CanonicalCommandType PhaseGateType(CanonicalCommandType cmd) =>
        cmd == CanonicalCommandType.FollowForce ? CanonicalCommandType.Follow : cmd;

    private static bool IsPhaseTransparentCommand(CanonicalCommandType cmd) =>
        cmd switch
        {
            CanonicalCommandType.ReportFieldInSight => true,
            CanonicalCommandType.ReportFieldInSightForced => true,
            CanonicalCommandType.ReportTrafficInSight => true,
            CanonicalCommandType.ReportTrafficInSightForced => true,
            CanonicalCommandType.Report => true,
            CanonicalCommandType.SafetyAlert => true,
            CanonicalCommandType.WakeAdvisory => true,
            // NODEL is a pure controller bookkeeping toggle (flips AutoDeleteExempt /
            // strips queued ONHS DEL blocks); it has no nav/altitude/speed effect and
            // is meaningful in every phase, so bypass the phase gate.
            CanonicalCommandType.CancelAutoDelete => true,
            _ => false,
        };

    private static bool IsSimControlBypass(CanonicalCommandType cmd) =>
        cmd switch
        {
            CanonicalCommandType.Warp => true,
            CanonicalCommandType.WarpGround => true,
            _ => false,
        };

    /// <summary>
    /// Whether a command's result line reaches the controller who issued it: only a live command applied in the dispatch
    /// that received it. A scenario-scripted command (<see cref="DispatchContext.IsScenarioScripted"/>), a deferred payload
    /// firing (<see cref="DispatchContext.PreserveConditionals"/>: <c>WAIT</c>, <c>BEHIND</c>, the pilot's reaction delay) and
    /// a queued block the queue fires later (<paramref name="firedFromQueue"/>) answer no one.
    /// </summary>
    private static bool ResultReachesController(DispatchContext ctx, bool firedFromQueue) =>
        !ctx.IsScenarioScripted && !ctx.PreserveConditionals && !firedFromQueue;
}

internal static partial class CommandDispatcherPhaseGateLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Callsign}: {Command} passed the dry run of its block but failed on the aircraft")]
    internal static partial void PassedTheDryRunOfIts(this ILogger logger, string callsign, string command);
}
