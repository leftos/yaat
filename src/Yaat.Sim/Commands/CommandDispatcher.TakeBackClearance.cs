using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// CTOC, HS and HOLD take back the line-up and takeoff clearances an aircraft has not begun to use, wherever they are: held for the taxi or at the
/// bar, behind a WAIT, WAITD or BEHIND, in the queue, or in the pilot's reaction delay.
/// </summary>
public static partial class CommandDispatcher
{
    /// <summary>What a command takes back.</summary>
    /// <param name="TakesInHand">Picks the clearance the aircraft holds.</param>
    /// <param name="TakesWaiting">Picks the commands that wait.</param>
    /// <param name="IsDeferralEarlier">Whether a deferral was given before the command; true as its second argument for one set aside.</param>
    /// <param name="IsBlockEarlier">Whether a queued block was given before the command.</param>
    private sealed record TakeBackOrder(
        Predicate<ClearanceInHand> TakesInHand,
        Predicate<GivenForLater> TakesWaiting,
        Func<DeferredDispatch, bool, bool> IsDeferralEarlier,
        Predicate<CommandBlock> IsBlockEarlier
    );

    /// <summary>A command that waited and was taken back, with its condition as the controller is told of it.</summary>
    private sealed record TakenWaiting(ParsedCommand Command, string Text);

    /// <summary>
    /// <c>CTOC</c>: cancels every line-up and takeoff clearance not used yet and names each. A takeoff roll that goes on keeps everything. Lined up,
    /// or lining up, without a takeoff clearance, the aircraft keeps its line-up when one that waits is what there is to cancel.
    /// </summary>
    private static CommandResult TakeBackForCancel(AircraftState aircraft, Phase currentPhase, DispatchContext ctx)
    {
        CommandResult? rolling = currentPhase is TakeoffPhase ? DepartureClearanceHandler.TryCancelTakeoff(aircraft, currentPhase, ctx) : null;
        if (rolling is { Success: false })
        {
            return rolling;
        }

        ClearanceInHand? held = DepartureClearanceHandler.InHand(aircraft);
        List<TakenWaiting> waiting = TakeBackWaiting(aircraft, EveryClearance(static _ => true, static _ => true, ctx), ctx);
        CommandResult? inHand =
            (waiting.Count > 0) && LinesUpWithoutATakeoffClearance(aircraft)
                ? null
                : rolling ?? DepartureClearanceHandler.TryCancelTakeoff(aircraft, currentPhase, ctx);
        CommandResult answer = CancelAnswer(inHand, waiting);

        // A rejected takeoff has used its clearance, so its time stays; a cancel before the roll rejects nothing.
        if (answer.Success && (aircraft.Phases?.CurrentPhase is not RejectedTakeoffPhase))
        {
            aircraft.Ground.TakeoffClearedAtSeconds = null;
            aircraft.Ground.AwaitsWordAfterTakeBack |= rolling is null;
        }

        return WithLineUpReadback(answer, aircraft, held, waiting);
    }

    /// <summary>
    /// Every line-up and takeoff clearance given before the command of <paramref name="ctx"/>, in every home, that <paramref name="isMeant"/> or
    /// <paramref name="isMeantWaiting"/> picks.
    /// </summary>
    private static TakeBackOrder EveryClearance(Predicate<ClearanceInHand> isMeant, Predicate<GivenForLater> isMeantWaiting, DispatchContext ctx) =>
        new(
            isMeant,
            given => (IsTakeoffClearance(given.Command) || (given.Command is LineUpAndWaitCommand)) && isMeantWaiting(given),
            (deferral, _) => IsGivenBefore(deferral, ctx),
            block => IsGivenBefore(block, ctx)
        );

    /// <summary>
    /// <paramref name="answer"/> with the pilot reading back that his line-up is cancelled, when nothing but line-up clearances were and he is short
    /// of the runway; any other answer as it is.
    /// </summary>
    private static CommandResult WithLineUpReadback(CommandResult answer, AircraftState aircraft, ClearanceInHand? held, List<TakenWaiting> waiting)
    {
        bool takesATakeoff = (held is { Type: ClearanceType.ClearedForTakeoff }) || waiting.Exists(static taken => IsTakeoffClearance(taken.Command));
        if (!answer.Success || takesATakeoff || (answer.PilotReadback is not null))
        {
            return answer;
        }

        string? runway = held is not null
            ? held.Runway?.Designator
            : waiting
                .Select(static taken => taken.Command)
                .OfType<LineUpAndWaitCommand>()
                .Select(lineUp => DepartureClearanceHandler.RunwayShortOf(aircraft, lineUp.Runway))
                .LastOrDefault();
        return runway is null ? answer : answer with { PilotReadback = DepartureClearanceHandler.LineUpCancelledReadback(runway) };
    }

    private static bool LinesUpWithoutATakeoffClearance(AircraftState aircraft) =>
        (aircraft.Phases is { CurrentPhase: LineUpPhase or LinedUpAndWaitingPhase } phases) && !RunwayClearance.IsTakeoffAhead(phases);

    /// <summary>The answer of a <c>CTOC</c>: what <paramref name="inHand"/> says of the clearance the aircraft held, then each that waited.</summary>
    private static CommandResult CancelAnswer(CommandResult? inHand, List<TakenWaiting> waiting)
    {
        if ((waiting.Count == 0) && (inHand is not null))
        {
            return inHand;
        }

        IEnumerable<string> cancelled = waiting.Select(static taken => $"Cancel {NameOfClearance(taken.Command)} (waiting: {taken.Text})");
        return inHand is { Success: true }
            ? inHand with
            {
                Message = string.Join("; ", cancelled.Prepend(inHand.Message)),
            }
            : Ok(string.Join("; ", cancelled));
    }

    /// <summary>
    /// A runway <c>HS</c>: takes back what a <c>CTOC</c> does, as far as it is for that runway, at the taxiway named when one is, with a warning for
    /// each.
    /// </summary>
    /// <returns>Whether it took any, and whether the aircraft can no longer stop for the bar that closes again.</returns>
    internal static (bool TookAny, bool CannotStop) TakeBackForHoldShort(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx
    )
    {
        if (!IsRunway(target))
        {
            return (false, false);
        }

        AirportGroundLayout? layout = aircraft.Ground.Layout ?? groundLayout;
        RunwayEntryHomes? homes = HomesOf(aircraft, target, groundLayout, ctx);
        TakeBackOrder order = EveryClearance(
            held => (held.Bar is { } bar) && GroundCommandHandler.IsBarNamed(bar, target, layout),
            given => homes?.IsTakenBack(given, target.OnTaxiway) == true,
            ctx
        );
        (bool tookAny, ClearanceInHand? inHand) = TakeBackWithWarnings(aircraft, order, "hold short", ctx);
        return (tookAny, (inHand is not null) && DepartureClearanceHandler.CannotStopForItsBar(aircraft, inHand, layout));
    }

    /// <summary>
    /// <c>HOLD</c>: takes back the clearance the aircraft has at its bar, and the clearances and RES given before the HOLD that wait, with a warning
    /// for each. One stored for the taxi stays, as the taxi the HOLD stops does.
    /// </summary>
    internal static void TakeBackForHold(AircraftState aircraft, DispatchContext ctx) =>
        TakeBackWithWarnings(
            aircraft,
            new TakeBackOrder(
                static held => held.StandsAtBar,
                static given => IsTakeoffClearance(given.Command) || (given.Command is LineUpAndWaitCommand or ResumeCommand),
                (deferral, isSetAside) => !isSetAside || GroundCommandHandler.IsSetAsideBeforeHold(deferral, ctx),
                block => GroundCommandHandler.IsQueuedBeforeHold(block, ctx)
            ),
            "hold",
            ctx
        );

    private static (bool TookAny, ClearanceInHand? InHand) TakeBackWithWarnings(
        AircraftState aircraft,
        TakeBackOrder order,
        string by,
        DispatchContext ctx
    )
    {
        List<TakenWaiting> waiting = TakeBackWaiting(aircraft, order, ctx);
        ClearanceInHand? held = DepartureClearanceHandler.TakeBackInHand(aircraft, order.TakesInHand, ctx);
        aircraft.Ground.AwaitsWordAfterTakeBack |= (held is not null) || waiting.Exists(static taken => taken.Command is not ResumeCommand);
        List<string> taken = waiting.ConvertAll(static waited => waited.Text);
        if (held is not null)
        {
            string verb = held.Type == ClearanceType.LineUpAndWait ? "LUAW" : "CTO";
            taken.Insert(0, held.Runway is { } runway ? $"{verb} {RunwayIdentifier.ToDisplayDesignator(runway.Designator)}" : verb);
        }

        aircraft.PendingWarnings.AddRange(taken.Select(text => $"Cancelled by the {by}: {text}"));
        return (taken.Count > 0, held);
    }

    private static bool IsTakeoffClearance(ParsedCommand command) => command is ClearedForTakeoffCommand or ClearedTakeoffPresentCommand;

    private static string NameOfClearance(ParsedCommand command) =>
        DepartureClearanceHandler.NameOf(command is LineUpAndWaitCommand ? ClearanceType.LineUpAndWait : ClearanceType.ClearedForTakeoff);

    private static bool IsGivenBefore(DeferredDispatch deferral, DispatchContext ctx) =>
        (deferral.GivenInTransmission ?? 0) < ctx.GivenTransmissionId;

    private static bool IsGivenBefore(CommandBlock block, DispatchContext ctx) => block.GivenTransmissionId < ctx.GivenTransmissionId;

    /// <summary>Takes what <paramref name="order"/> picks out of the queue and the deferrals, with what depends on it, and returns it.</summary>
    private static List<TakenWaiting> TakeBackWaiting(AircraftState aircraft, TakeBackOrder order, DispatchContext ctx)
    {
        List<List<DeferredDispatch>> pools = PoolsOf(aircraft, ctx);
        IReadOnlySet<int> waitingTaxis = WaitingTaxisOf(aircraft, pools);
        List<CommandBlock> queued = aircraft.Queue.Blocks.FindAll(block => !block.IsApplied && !block.IsPassed && order.IsBlockEarlier(block));
        List<(CommandBlock Block, GivenForLater Start)> starts =
        [
            .. GivenForLater.StartsOfBlocks(queued, block => CommandsOfQueued(block, aircraft), waitingTaxis),
        ];
        List<TakenWaiting> taken = [];
        // Zero is no transmission: a block without one stands alone.
        foreach (
            IGrouping<object, (CommandBlock Block, GivenForLater Start)> chain in starts.GroupBy(static start =>
                start.Block.TransmissionId == 0 ? (object)start.Block : start.Block.TransmissionId
            )
        )
        {
            taken.AddRange(TakeFromQueue(aircraft, [.. chain], order, ctx));
        }

        foreach (List<DeferredDispatch> pool in pools)
        {
            bool isSetAside = !ReferenceEquals(pool, aircraft.DeferredDispatches);
            foreach (DeferredDispatch pending in pool.FindAll(deferral => order.IsDeferralEarlier(deferral, isSetAside)))
            {
                taken.AddRange(TakeFromDeferral(aircraft, pool, pending, GivenForLater.StartsOfBlocks(pending, waitingTaxis), order));
            }
        }

        return taken;
    }

    /// <summary>What a transmission that waits loses.</summary>
    /// <param name="Taken">The commands taken back.</param>
    /// <param name="Kept">The indices of the commands each block keeps; null for a block that goes.</param>
    private sealed record TransmissionCut(List<GivenForLater> Taken, List<List<int>?> Kept);

    /// <summary>
    /// What the transmission whose blocks start with <paramref name="starts"/> loses; null when <paramref name="order"/> picks nothing in it.
    /// <paramref name="followsOn"/> says which blocks have no condition of their own but the departure turn.
    /// </summary>
    private static TransmissionCut? CutOf(List<GivenForLater> starts, TakeBackOrder order, Func<int, bool> followsOn)
    {
        List<GivenForLater> taken = [.. starts.SelectMany(static start => start.InItsBlock).Where(given => order.TakesWaiting(given))];
        if (taken.Count == 0)
        {
            return null;
        }

        List<List<ParsedCommand>> chain = starts.ConvertAll<List<ParsedCommand>>(static start => [.. start.Block]);
        List<List<int>?> kept =
        [
            .. chain.Select(
                (commands, block) => IndicesWhere(commands, command => !taken.Exists(given => GoesWith(given, block, command, followsOn)))
            ),
        ];
        return new TransmissionCut(taken, WithoutIdleWaits(chain, kept));
    }

    /// <summary>
    /// Whether <paramref name="command"/> is the one taken back or depends on it: what a takeoff clearance carries from beside it in its block, and
    /// the direct or the traffic direction given right behind it, which would otherwise turn an aircraft on the ground.
    /// </summary>
    private static bool GoesWith(GivenForLater taken, int block, ParsedCommand command, Func<int, bool> followsOn) =>
        (block == taken.BlockIndex)
            ? ReferenceEquals(command, taken.Command) || IsPartOfTakeoffClearance(taken.Command, command)
            : (block == taken.BlockIndex + 1)
                && IsTakeoffClearance(taken.Command)
                && followsOn(block)
                && (IsDirect(command) || IsTrafficDirection(command));

    private static bool IsPartOfTakeoffClearance(ParsedCommand clearance, ParsedCommand sibling) =>
        clearance switch
        {
            ClearedForTakeoffCommand cto => IsRequeuedBesideTakeoff(cto, sibling)
                || IsTrafficDirection(sibling)
                || (WithDepartureSibling(cto, sibling) is not null),
            ClearedTakeoffPresentCommand ctopp => WithPresentTakeoffSibling(ctopp, sibling) is not null,
            _ => false,
        };

    private static bool IsDirect(ParsedCommand command) =>
        command is DirectToCommand or ForceDirectToCommand or TurnLeftDirectToCommand or TurnRightDirectToCommand;

    private static List<TakenWaiting> TakeFromDeferral(
        AircraftState aircraft,
        List<DeferredDispatch> pool,
        DeferredDispatch pending,
        IEnumerable<GivenForLater> starts,
        TakeBackOrder order
    )
    {
        List<ParsedBlock> blocks = pending.Payload.Blocks;
        if (CutOf([.. starts], order, block => blocks[block].Condition is null or AtDepartureTurnGateCondition) is not { } cut)
        {
            return [];
        }

        string? gate = GateAsGiven(pending, aircraft);
        List<TakenWaiting> taken =
        [
            .. cut.Taken.Select(given => new TakenWaiting(
                given.Command,
                WaitingText([gate, blocks[given.BlockIndex].Condition is { } condition ? ConditionText(condition) : null], given)
            )),
        ];
        if (cut.Kept.TrueForAll(static kept => kept is null))
        {
            pool.Remove(pending);
        }
        else
        {
            pending.CutTo(cut.Kept);
        }

        aircraft.WithdrawnTakeoffReadbacks.Add(pending.GivenInTransmission ?? 0);
        return taken;
    }

    /// <summary>The deferral's gate as the controller gave it; null for a reaction delay, which has none.</summary>
    private static string? GateAsGiven(DeferredDispatch pending, AircraftState aircraft)
    {
        if (pending.IsReactionDelay)
        {
            return null;
        }

        ParsedCommand? wait = pending.GiveWayTarget is null
            ? ParseKeptText(pending.SourceText, aircraft)?.Blocks.FirstOrDefault()?.Commands.Find(IsWait)
            : null;
        return wait is null ? GateText(pending) : CommandDescriber.DescribeCommand(wait);
    }

    private static bool IsWait(ParsedCommand command) => command is WaitCommand or WaitDistanceCommand;

    /// <summary>A command that waits, behind its <paramref name="conditions"/> and the WAITs ahead of it in its block.</summary>
    private static string WaitingText(IEnumerable<string?> conditions, GivenForLater given) =>
        string.Join(
            " ",
            conditions
                .OfType<string>()
                .Concat(given.Block.Take(given.Index).Where(IsWait).Append(given.Command).Select(CommandDescriber.DescribeCommand))
                .Where(static text => text.Length > 0)
        );

    private static List<TakenWaiting> TakeFromQueue(
        AircraftState aircraft,
        List<(CommandBlock Block, GivenForLater Start)> chain,
        TakeBackOrder order,
        DispatchContext ctx
    )
    {
        bool FollowsOn(int block) => chain[block].Block.Trigger is null or { Type: BlockTriggerType.AfterDepartureTurnGate };
        if (CutOf(chain.ConvertAll(static link => link.Start), order, FollowsOn) is not { } cut)
        {
            return [];
        }

        List<TakenWaiting> taken =
        [
            .. cut.Taken.Select(given => new TakenWaiting(
                given.Command,
                WaitingText([chain[given.BlockIndex].Block.ConditionLabels().Description.TrimEnd()], given)
            )),
        ];
        aircraft.WithdrawnTakeoffReadbacks.Add(chain[0].Block.GivenTransmissionId);
        for (int i = 0; i < chain.Count; i++)
        {
            KeepOnly(aircraft, chain[i].Block, [.. chain[i].Start.Block], cut.Kept[i], ctx);
        }

        return taken;
    }

    /// <summary>Leaves of a queued block its commands at <paramref name="kept"/>, or nothing when that is null.</summary>
    private static void KeepOnly(AircraftState aircraft, CommandBlock block, List<ParsedCommand> commands, List<int>? kept, DispatchContext ctx)
    {
        CommandQueue queue = aircraft.Queue;
        if (kept is null)
        {
            // What a cancelled takeoff would have triggered gates nothing else.
            if (block.Trigger is { Type: BlockTriggerType.AfterDepartureTurnGate })
            {
                queue.Blocks.Remove(block);
                return;
            }

            queue.RemovePassingItsCondition(block);
        }
        else if (kept.Count < commands.Count)
        {
            if (Renewed(block, [.. kept.Select(index => commands[index])], aircraft, ctx) is { } renewed)
            {
                queue.Blocks[queue.Blocks.IndexOf(block)] = renewed;
                return;
            }

            LeaveQueued(aircraft, block, commands, kept);
        }
    }
}
