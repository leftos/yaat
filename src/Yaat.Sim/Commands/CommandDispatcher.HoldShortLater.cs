using System.Globalization;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// A hold short of a runway takes the clearances across it out of what the aircraft has been told to do later: behind a WAIT, WAITD or BEHIND, and
/// in its queued blocks. Each payload is written and parsed anew, so that a snapshot, which keeps the text, restores the same one.
/// </summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// <c>HS</c> with all it takes back. One that takes back nothing but a clearance given for later is taken too, and so is one given with a taxi
    /// for later whose route never meets the runway: the taxi stands.
    /// </summary>
    private static CommandResult HoldShortNowAndLater(
        AircraftState aircraft,
        HoldShortCommand hs,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx
    )
    {
        CommandResult result = GroundCommandHandler.HoldShort(aircraft, hs, groundLayout, ctx.ActiveRunways);
        bool tookBack = TakeBackWhatIsForLater(aircraft, hs.Target, groundLayout, ctx);
        return result.Success || !(tookBack || KeepsClearByItsRoute(aircraft, hs.Target, ctx))
            ? result
            : GroundCommandHandler.HoldShortReadback(hs.Target, unable: false);
    }

    private static bool KeepsClearByItsRoute(AircraftState aircraft, HoldShortTarget target, DispatchContext ctx) =>
        ctx.FiresOnACondition
        && ctx.FollowsATaxiInItsBlock
        && IsRunway(target)
        && (aircraft.ActiveOrStoredTaxiRoute is { } route)
        && !route.HoldShortPoints.Exists(bar => HoldShortAnnotator.TargetMatches(bar.TargetName, target.MatchKey));

    private static bool IsRunway(HoldShortTarget target) => !target.IsSpot && CommandParser.IsRunwayArg(target.Target);

    /// <summary>
    /// Takes the runway of <paramref name="target"/> out of everything given before this command that waits for its condition. A reaction delay is
    /// left alone, since the pilot acts on what he is told in the order he is told it.
    /// </summary>
    private static bool TakeBackWhatIsForLater(AircraftState aircraft, HoldShortTarget target, AirportGroundLayout? groundLayout, DispatchContext ctx)
    {
        if (
            !aircraft.IsOnGround
            || !IsRunway(target)
            || ((aircraft.Ground.Layout ?? groundLayout) is not { } layout)
            || (ResolveRunway(aircraft, target.Target) is not { } runway)
        )
        {
            return false;
        }

        var takesBack = new TakenBack(new RunwayEntryHomes(aircraft, runway, layout, waitingPilot: ""), target);
        bool tookBack = false;
        List<List<DeferredDispatch>> pools = [aircraft.DeferredDispatches, .. ctx.DeferralsSetAside];
        foreach (List<DeferredDispatch> pool in pools)
        {
            tookBack |= TakeBackFrom(pool, aircraft, takesBack, ctx);
        }

        List<CommandBlock> waiting = aircraft.Queue.Blocks.FindAll(b => !b.IsApplied && !b.IsPassed);
        foreach (CommandBlock block in waiting.Where(b => b.GivenTransmissionId < ctx.GivenTransmissionId))
        {
            tookBack |= TakeBackFrom(block, aircraft, takesBack, ctx);
        }

        return tookBack;
    }

    /// <summary>What a hold short takes back.</summary>
    /// <param name="Homes">Reads which commands clear the aircraft for the runway.</param>
    /// <param name="Target">The runway, and the taxiway when one is named.</param>
    private sealed record TakenBack(RunwayEntryHomes Homes, HoldShortTarget Target);

    /// <summary>What a hold short leaves of a block's commands.</summary>
    /// <param name="Commands">The commands, those that lost the runway written anew.</param>
    /// <param name="Untouched">The indices of the commands that stay as they were.</param>
    private sealed record LeftOfBlock(List<ParsedCommand> Commands, List<int> Untouched)
    {
        /// <summary>Nothing is left that does anything, a WAIT that held back what went included.</summary>
        public bool IsEmpty(bool holdsBackMore) =>
            (Commands.Count == 0) || (!holdsBackMore && Commands.TrueForAll(c => c is WaitCommand or WaitDistanceCommand));
    }

    /// <summary>What is left of <paramref name="commands"/>, one block's; null when it loses nothing.</summary>
    private static LeftOfBlock? LeftOf(List<ParsedCommand> commands, TakenBack takesBack)
    {
        List<ParsedCommand> left = [];
        List<int> untouched = [];
        for (int i = 0; i < commands.Count; i++)
        {
            if (takesBack.Homes.IsTakenBack(commands, i, takesBack.Target.OnTaxiway))
            {
                left.AddRange(WithoutTheRunway(commands[i], takesBack));
                continue;
            }

            left.Add(commands[i]);
            untouched.Add(i);
        }

        return untouched.Count == commands.Count ? null : new LeftOfBlock(left, untouched);
    }

    /// <summary>
    /// What stays of a command that clears the aircraft for the runway: a CROSS its other runways, a taxi or a RES all but the crossing, with the
    /// hold short behind it, since from the runway's bar it would lead across without one.
    /// </summary>
    private static IEnumerable<ParsedCommand> WithoutTheRunway(ParsedCommand command, TakenBack takesBack)
    {
        var holdShort = new HoldShortCommand(takesBack.Target);
        return command switch
        {
            CrossRunwayCommand cross => Others(cross.RunwayIds) is { Count: > 0 } others
                ? [cross with { RunwayIds = others }]
                : cross.HoldShorts.Select(target => new HoldShortCommand(target)),
            TaxiCommand taxi => [WithoutCrossing(taxi), holdShort],
            ReRouteTaxiCommand reRoute => [reRoute with { Route = WithoutCrossing(reRoute.Route) }, holdShort],
            ResumeCommand resume => [resume with { CrossRunways = Others(resume.CrossRunways) }, holdShort],
            TaxiAutoCommand => [command, holdShort],
            _ => [],
        };

        TaxiCommand WithoutCrossing(TaxiCommand taxi) =>
            taxi with
            {
                CrossRunways = Others(taxi.CrossRunways ?? []) is { Count: > 0 } others ? others : null,
            };

        List<string> Others(IEnumerable<string> runways) => [.. runways.Where(runway => !takesBack.Homes.IsThisRunway(runway))];
    }

    private static bool TakeBackFrom(List<DeferredDispatch> pool, AircraftState aircraft, TakenBack takesBack, DispatchContext ctx)
    {
        bool tookBack = false;
        foreach (DeferredDispatch pending in pool.FindAll(d => !d.IsReactionDelay && ((d.GivenInTransmission ?? 0) < ctx.GivenTransmissionId)))
        {
            List<LeftOfBlock?> left = pending.Payload.Blocks.ConvertAll(block => LeftOf(block.Commands, takesBack));
            if (left.TrueForAll(block => block is null))
            {
                continue;
            }

            tookBack = true;
            if (WhatIsLeftOf(pending, left, aircraft) is { } renewed)
            {
                pool[pool.IndexOf(pending)] = renewed;
            }
            else
            {
                pool.Remove(pending);
            }
        }

        return tookBack;
    }

    /// <summary>The deferral with what is <paramref name="left"/> of its blocks, null for a block that lost nothing; null when nothing is.</summary>
    private static DeferredDispatch? WhatIsLeftOf(DeferredDispatch pending, List<LeftOfBlock?> left, AircraftState aircraft)
    {
        List<ParsedBlock> blocks = BlocksLeft(pending.Payload.Blocks, left);
        if (blocks.Count == 0)
        {
            return null;
        }

        if ((TextOf(pending, blocks) is { } text) && (PayloadReadBack(aircraft, text, blocks) is { } payload))
        {
            return pending.WithPayload(new CompoundCommand(payload) { SourceText = pending.GiveWayTarget is null ? null : text }, text);
        }

        // Cut by the whole command instead, which the snapshot can say of any text.
        WarnCutWhole(aircraft, pending.Payload.Blocks.SelectMany((block, i) => TouchedOf(block.Commands, left[i])));
        pending.CutTo([.. pending.Payload.Blocks.Select((block, i) => KeptIndices(block, left[i]))]);
        return pending.Payload.Blocks.Count > 0 ? pending : null;
    }

    private static List<int>? KeptIndices(ParsedBlock block, LeftOfBlock? left) =>
        left is null ? IndicesWhere(block.Commands, _ => true)
        : left.Untouched.Count > 0 ? left.Untouched
        : null;

    private static IEnumerable<ParsedCommand> TouchedOf(List<ParsedCommand> commands, LeftOfBlock? left) =>
        left is null ? [] : commands.Where((_, i) => !left.Untouched.Contains(i));

    private static void WarnCutWhole(AircraftState aircraft, IEnumerable<ParsedCommand> commands) =>
        aircraft.PendingWarnings.Add($"Cancelled whole by the hold short: {string.Join(", ", commands.Select(CommandDescriber.DescribeCommand))}");

    /// <summary>The blocks that stay. The condition of one that goes passes to the next, unless that has its own.</summary>
    private static List<ParsedBlock> BlocksLeft(List<ParsedBlock> blocks, List<LeftOfBlock?> left)
    {
        var stay = new List<ParsedBlock>();
        BlockCondition? passedOn = null;
        for (int i = 0; i < blocks.Count; i++)
        {
            BlockCondition? condition = blocks[i].Condition ?? passedOn;
            if (left[i]?.IsEmpty(holdsBackMore: i < blocks.Count - 1) == true)
            {
                passedOn = condition;
                continue;
            }

            stay.Add(new ParsedBlock(condition, left[i]?.Commands ?? blocks[i].Commands));
            passedOn = null;
        }

        return stay;
    }

    /// <summary>The canonical text of <paramref name="blocks"/> behind the deferral's gate; null when a condition has none.</summary>
    private static string? TextOf(DeferredDispatch pending, List<ParsedBlock> blocks)
    {
        List<string> texts = [];
        foreach (ParsedBlock block in blocks)
        {
            string commands = CanonicalText(block.Commands);
            if (block.Condition is null)
            {
                texts.Add(commands);
            }
            else if (ConditionText(block.Condition) is { } condition)
            {
                texts.Add($"{condition} {commands}".TrimEnd());
            }
            else
            {
                return null;
            }
        }

        return GateText(pending) + (blocks[0].Condition is null ? " " : "; ") + string.Join("; ", texts);
    }

    /// <summary>The deferral's gate as text. How long it still has is its own state, which the text does not set.</summary>
    private static string GateText(DeferredDispatch pending) =>
        pending switch
        {
            { GiveWayTarget: { } target } => $"BEHIND {target}",
            { IsDistanceBased: true } => FormattableString.Invariant($"WAITD {Math.Max(0.1, Math.Round(pending.RemainingDistanceNm, 1))}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"WAIT {Math.Max(1, Math.Ceiling(pending.RemainingSeconds))}"),
        };

    /// <summary>A block's condition as it is typed; null for one nobody types.</summary>
    private static string? ConditionText(BlockCondition condition) =>
        condition switch
        {
            LevelCondition level => $"LV {level.Altitude}",
            AtFixCondition at => $"AT {at.FixName}{at.Radial:D3}{at.Distance:D3}",
            GiveWayCondition giveWay => $"BEHIND {giveWay.TargetCallsign}",
            DistanceFinalCondition final => FormattableString.Invariant($"ATFN {final.DistanceNm}"),
            OnHandoffCondition => "ONHO",
            OnHoldShortCondition => "ONHS",
            OnTheGoCondition => "OTG",
            AtGroundEntityCondition { Kind: GroundEntityKind.Spot } spot => $"AT ${spot.Token}",
            AtGroundEntityCondition { Kind: GroundEntityKind.Parking } parking => $"AT @{parking.Token}",
            AtGroundEntityCondition { Kind: GroundEntityKind.Intersection } both => $"AT {both.Token}/{both.SecondTaxiway}",
            AtGroundEntityCondition taxiway => $"AT {taxiway.Token}",
            _ => null,
        };

    /// <summary>What <paramref name="text"/> parses to behind its gate; null when that is not <paramref name="blocks"/>.</summary>
    private static List<ParsedBlock>? PayloadReadBack(AircraftState aircraft, string text, List<ParsedBlock> blocks) =>
        (ParseKeptText(text, aircraft) is { } parsed)
        && (StripDeferralGateBlocks(parsed) is { } payload)
        && payload.Select(DescribedWhole).SequenceEqual(blocks.Select(DescribedWhole))
            ? payload
            : null;

    private static (BlockCondition?, string) DescribedWhole(ParsedBlock block) => (block.Condition, CanonicalText(block.Commands));

    private static bool TakeBackFrom(CommandBlock block, AircraftState aircraft, TakenBack takesBack, DispatchContext ctx)
    {
        if (((block.ParsedCommands ?? CommandsFromSource(block, aircraft)) is not { } commands) || (LeftOf(commands, takesBack) is not { } left))
        {
            return false;
        }

        CommandQueue queue = aircraft.Queue;
        bool holdsBackMore = queue
            .Blocks.Skip(queue.Blocks.IndexOf(block) + 1)
            .Any(behind => !behind.IsApplied && (behind.TransmissionId != 0) && (behind.TransmissionId == block.TransmissionId));
        if (left.IsEmpty(holdsBackMore))
        {
            queue.RemovePassingItsCondition(block);
        }
        else if (Renewed(block, left.Commands, aircraft, ctx) is { } renewed)
        {
            queue.Blocks[queue.Blocks.IndexOf(block)] = renewed;
        }
        else
        {
            WarnCutWhole(aircraft, TouchedOf(commands, left));
            LeaveQueued(aircraft, block, commands, left.Untouched);
        }

        return true;
    }

    /// <summary>
    /// <paramref name="block"/> with <paramref name="commands"/> in place of its own, named by their canonical text; null when that does not read
    /// back as them.
    /// </summary>
    private static CommandBlock? Renewed(CommandBlock block, List<ParsedCommand> commands, AircraftState aircraft, DispatchContext ctx)
    {
        string text = CanonicalText(commands);
        if (!ReadsBackAs(aircraft, text, commands))
        {
            return null;
        }

        (string label, string naturalLabel) = block.ConditionLabels();
        CommandBlock renewed = block.WithOnly(
            [],
            commands,
            new CommandBlockText(
                label + string.Join(", ", commands.Select(CommandDescriber.DescribeCommand)),
                naturalLabel + string.Join(", ", commands.Select(CommandDescriber.DescribeNatural)),
                text
            ),
            AggregateDimensions(commands)
        );
        renewed.Commands.AddRange(commands.Select(command => new TrackedCommand { Type = CommandDescriber.ClassifyCommand(command) }));

        // Built at once, since the queue may fire it before the next physics step would.
        DispatchContext queued = ctx with
        {
            PreserveConditionals = true,
            IsScenarioScripted = block.IsScenarioScripted,
            IsControllerAi = block.IsControllerAi,
            DeferralsSetAside = [],
        };
        return RehydrateRestoredBlock(renewed, aircraft, queued) ? renewed : null;
    }
}
