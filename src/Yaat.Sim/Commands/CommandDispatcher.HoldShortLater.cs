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
    /// <c>HS</c> with all it takes back. One that takes back nothing but a clearance given for later is taken too, unless that is a bare CROSS and
    /// the runway is not ahead, and so is one given with a taxi for later whose route has no bar it names: the taxi stands, and a warning says that
    /// the hold short does not.
    /// </summary>
    private static CommandResult HoldShortNowAndLater(
        AircraftState aircraft,
        HoldShortCommand hs,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx
    )
    {
        (bool tookAClearance, bool cannotStop) = TakeBackForHoldShort(aircraft, hs.Target, groundLayout, ctx);
        CommandResult result = GroundCommandHandler.HoldShort(aircraft, hs, groundLayout, ctx.ActiveRunways);
        bool isForLater = TakeBackWhatIsForLater(aircraft, hs.Target, groundLayout, ctx);
        if (cannotStop)
        {
            return GroundCommandHandler.HoldShortReadback(hs.Target, unable: true);
        }

        if (result.Success)
        {
            return result;
        }

        bool taxiStands = KeepsClearByItsRoute(aircraft, hs.Target, groundLayout, ctx);
        if (taxiStands && aircraft.HoldShortsNotApplied.IsNew(hs.Target, ctx.GivenTransmissionId))
        {
            aircraft.PendingWarnings.Add($"HS {hs.Target.ToCanonical()} not applied: not on the route");
        }

        return tookAClearance || isForLater || taxiStands ? GroundCommandHandler.HoldShortReadback(hs.Target, unable: false) : result;
    }

    /// <summary>
    /// Whether the hold short, behind a taxi or a crossing that waited for its condition, has nothing left to hold short of: no bar it names is
    /// ahead on the route. Refusing it would refuse the taxi with it.
    /// </summary>
    private static bool KeepsClearByItsRoute(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx
    ) => ctx.FiresOnACondition && ctx.FollowsATaxiInItsBlock && IsRunway(target) && FindsNoBar(OutcomeOnItsRoute(aircraft, target, groundLayout));

    /// <summary>Every deferral of the aircraft, those set aside while another one fires included.</summary>
    private static List<List<DeferredDispatch>> PoolsOf(AircraftState aircraft, DispatchContext ctx) =>
        [aircraft.DeferredDispatches, .. ctx.DeferralsSetAside];

    private static List<ParsedCommand> CommandsOfQueued(CommandBlock block, AircraftState aircraft) =>
        block.ParsedCommands ?? CommandsFromSource(block, aircraft) ?? [];

    private static bool FindsNoBar(ExplicitHoldShortOutcome? outcome) =>
        outcome is null or ExplicitHoldShortOutcome.NotOnRoute or ExplicitHoldShortOutcome.AlreadyEntered;

    /// <summary>What the hold short does to the route the aircraft has; null when it has none.</summary>
    private static ExplicitHoldShortOutcome? OutcomeOnItsRoute(AircraftState aircraft, HoldShortTarget target, AirportGroundLayout? groundLayout) =>
        aircraft.ActiveOrStoredTaxiRoute is { } route
            ? HoldShortAnnotator.PlanExplicitHoldShort(aircraft.Ground.Layout ?? groundLayout, route, target).Outcome
            : null;

    private static bool IsRunway(HoldShortTarget target) => !target.IsSpot && CommandParser.IsRunwayArg(target.Target);

    /// <summary>
    /// Takes the runway of <paramref name="target"/> out of everything given before this command that waits for its condition. A reaction delay is
    /// left alone, since the pilot acts on what he is told in the order he is told it.
    /// </summary>
    /// <returns>Whether the hold short means something for what waits (<see cref="TakenBack.IsAnsweredBy"/>).</returns>
    private static bool TakeBackWhatIsForLater(AircraftState aircraft, HoldShortTarget target, AirportGroundLayout? groundLayout, DispatchContext ctx)
    {
        if (HomesOf(aircraft, target, groundLayout, ctx) is not { } homes)
        {
            return false;
        }

        List<List<DeferredDispatch>> pools = PoolsOf(aircraft, ctx);
        // Read as a whole first, since each block that loses something is replaced in the queue.
        IReadOnlySet<int> waitingTaxis = WaitingTaxisOf(aircraft, pools);
        List<(CommandBlock Block, GivenForLater Start)> queued = StartsOfQueued(aircraft, waitingTaxis, ctx);
        List<GivenForLater> commands =
        [
            .. pools
                .SelectMany(pool => WaitingIn(pool, ctx))
                .SelectMany(pending => GivenForLater.StartsOfBlocks(pending, waitingTaxis))
                .Concat(queued.Select(block => block.Start))
                .SelectMany(start => start.InItsBlock),
        ];
        // Past the bar the hold short is refused, unless a crossing for later gives it something to hold: then every taxi for later gets it, or
        // auto-cross would take the one that lost the crossing across.
        bool holdsLater =
            (OutcomeOnItsRoute(aircraft, target, groundLayout) is not ExplicitHoldShortOutcome.AlreadyEntered) || commands.Exists(homes.ClearsAcross);
        WarnOfBareCrossings(aircraft, commands);
        var takesBack = new TakenBack(homes, target, holdsLater, waitingTaxis);
        bool isForLater = commands.Exists(takesBack.IsAnsweredBy) | TakeOffCarriedCrossing(queued, takesBack, aircraft, ctx);
        foreach (List<DeferredDispatch> pool in pools)
        {
            TakeBackFrom(pool, aircraft, takesBack, ctx);
        }

        foreach ((CommandBlock block, GivenForLater start) in queued)
        {
            TakeBackFrom(block, start, aircraft, takesBack, ctx);
        }

        return isForLater;
    }

    /// <summary>
    /// Takes the runway off every queued line-up and takeoff clearance that carries a crossing of it, and leaves the clearance queued: when it comes
    /// due the pilot answers that he needs to cross.
    /// </summary>
    /// <returns>Whether one of them would have taken the aircraft across from where it holds, of which the controller is told.</returns>
    private static bool TakeOffCarriedCrossing(
        List<(CommandBlock Block, GivenForLater Start)> queued,
        TakenBack takesBack,
        AircraftState aircraft,
        DispatchContext ctx
    )
    {
        RunwayEntryHomes homes = takesBack.Homes;
        HashSet<string> told = [];
        foreach ((CommandBlock block, GivenForLater start) in queued)
        {
            if (!start.InItsBlock.Any(given => homes.LosesItsCarriedCrossing(given, takesBack.Target.OnTaxiway)))
            {
                continue;
            }

            if (start.InItsBlock.Any(homes.CarriesAcross))
            {
                told.UnionWith(start.CarriedCrossings.Where(homes.IsThisRunway));
            }

            List<string> others = [.. start.CarriedCrossings.Where(runway => !homes.IsThisRunway(runway))];
            block.CrossingsClearedInTransmission = others.Count > 0 ? others : null;
            // The action it was queued with still has the crossing.
            if (!RehydrateRestoredBlock(block, aircraft, AsQueued(block, ctx)))
            {
                WarnCutWhole(aircraft, start.Block);
                aircraft.Queue.RemovePassingItsCondition(block);
            }
        }

        if (told.Count > 0)
        {
            WarnCutWhole(aircraft, [new CrossRunwayCommand([.. told], [], Expedite: false)]);
        }

        return told.Count > 0;
    }

    private static IReadOnlySet<int> WaitingTaxisOf(AircraftState aircraft, List<List<DeferredDispatch>> pools) =>
        GivenForLater.WaitingTaxis(
            pools.SelectMany(pool => pool),
            aircraft.Queue.Blocks.Where(block => !block.IsApplied && !block.IsPassed),
            block => CommandsOfQueued(block, aircraft)
        );

    /// <summary>The blocks of the queue given before this command that wait.</summary>
    private static List<(CommandBlock Block, GivenForLater Start)> StartsOfQueued(
        AircraftState aircraft,
        IReadOnlySet<int> waitingTaxis,
        DispatchContext ctx
    )
    {
        List<CommandBlock> waiting = aircraft.Queue.Blocks.FindAll(block =>
            !block.IsApplied && !block.IsPassed && (block.GivenTransmissionId < ctx.GivenTransmissionId)
        );
        return [.. GivenForLater.StartsOfBlocks(waiting, block => CommandsOfQueued(block, aircraft), waitingTaxis)];
    }

    /// <summary>A bare CROSS that goes may have been meant for another runway, so the controller is told of it and can give it again.</summary>
    private static void WarnOfBareCrossings(AircraftState aircraft, List<GivenForLater> commands)
    {
        List<GivenForLater> bare = commands.FindAll(RunwayEntryHomes.IsForWhateverBarIsNext);
        if (bare.Count > 0)
        {
            WarnCutWhole(aircraft, bare.Select(crossing => crossing.Command));
        }
    }

    /// <summary>Reads which commands clear the aircraft for the runway of <paramref name="target"/>; null when there is nothing to read.</summary>
    private static RunwayEntryHomes? HomesOf(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx
    ) =>
        aircraft.IsOnGround
        && IsRunway(target)
        && ((aircraft.Ground.Layout ?? groundLayout) is { } layout)
        && (ResolveRunway(aircraft, target.Target) is { } runway)
            ? new RunwayEntryHomes(aircraft, runway, layout, waitingPilot: "", ctx.SoloTrainingMode)
            : null;

    /// <summary>What a hold short takes back.</summary>
    /// <param name="Homes">Reads which commands clear the aircraft for the runway.</param>
    /// <param name="Target">The runway, and the taxiway when one is named.</param>
    /// <param name="HoldsLater">Whether a taxi for later gets the hold short behind it.</param>
    /// <param name="WaitingTaxis">The transmissions with a taxi for later (<see cref="GivenForLater.WaitingTaxis"/>).</param>
    private sealed record TakenBack(RunwayEntryHomes Homes, HoldShortTarget Target, bool HoldsLater, IReadOnlySet<int> WaitingTaxis)
    {
        /// <summary>What stands in place of <paramref name="given"/>; null when it stays as it is.</summary>
        public IEnumerable<ParsedCommand>? InPlaceOf(GivenForLater given)
        {
            if (RunwayEntryHomes.IsForWhateverBarIsNext(given))
            {
                return [];
            }

            if (StaysUnderTheHoldShort(given))
            {
                return WithTheHoldShortBehind(given);
            }

            if (!Homes.IsTakenBack(given, Target.OnTaxiway) && !NeedsTheHoldShort(given))
            {
                return null;
            }

            IEnumerable<ParsedCommand> left = WithoutTheRunway(given.Command, this);
            return given.InItsBlock.Skip(given.Index + 1).Any(StaysUnderTheHoldShort)
                ? left.Where(command => command != new HoldShortCommand(Target))
                : left;
        }

        /// <summary>
        /// Whether the hold short goes behind the command or takes back a clearance that could be for the runway. A bare CROSS goes either way, but
        /// with the runway behind the aircraft or not on its way it was never for it.
        /// </summary>
        public bool IsAnsweredBy(GivenForLater given) =>
            (InPlaceOf(given) is not null) && (!RunwayEntryHomes.IsForWhateverBarIsNext(given) || Homes.ClearsAcross(given));

        /// <summary>
        /// Whether the command stays as it is with the hold short behind it: with a taxiway named, whatever may cross elsewhere, and otherwise a
        /// bare CROSS that is for another runway's bar.
        /// </summary>
        private bool StaysUnderTheHoldShort(GivenForLater given) =>
            !RunwayEntryHomes.IsForWhateverBarIsNext(given)
            && (Target.OnTaxiway is null ? Homes.IsForAnotherBarBehindARes(given) : Homes.IsPartOfATaxi(given));

        /// <summary>The hold short closes the bar again. One is enough, behind the last command of the block that could open it.</summary>
        private ParsedCommand[]? WithTheHoldShortBehind(GivenForLater given)
        {
            bool isTheLast = !given.InItsBlock.Skip(given.Index + 1).Any(StaysUnderTheHoldShort);
            return isTheLast && NeedsTheHoldShort(given) ? [given.Command, new HoldShortCommand(Target)] : null;
        }

        /// <summary>
        /// A taxi may go across with no crossing named, since from the runway's bar it leads across without one, and where it will start from is
        /// not known yet. One that loses its crossing gets the hold short too, or auto-cross would give it back.
        /// </summary>
        private bool NeedsTheHoldShort(GivenForLater given) => HoldsLater && GoesAcrossUnheld(given);

        /// <summary>Whether the command may take the aircraft across where it is to hold short, with nothing behind it to close the bar.</summary>
        public bool GoesAcrossUnheld(GivenForLater given) => Homes.IsPartOfATaxi(given) && !Homes.IsHeldShort(given, Target.OnTaxiway);
    }

    /// <summary>What a hold short leaves of a block's commands.</summary>
    /// <param name="Commands">The commands, those that lost the runway written anew.</param>
    /// <param name="Untouched">The indices of the commands that stay as they were where the block cannot be written anew.</param>
    private sealed record LeftOfBlock(List<ParsedCommand> Commands, List<int> Untouched)
    {
        /// <summary>Nothing is left that does anything, a WAIT that held back what went included.</summary>
        public bool IsEmpty(bool holdsBackMore) =>
            (Commands.Count == 0) || (!holdsBackMore && Commands.TrueForAll(c => c is WaitCommand or WaitDistanceCommand));
    }

    /// <summary>What is left of the block that starts with <paramref name="start"/>; null when it loses nothing.</summary>
    private static LeftOfBlock? LeftOf(GivenForLater start, TakenBack takesBack)
    {
        List<ParsedCommand> left = [];
        List<int> untouched = [];
        foreach (GivenForLater given in start.InItsBlock)
        {
            if (takesBack.InPlaceOf(given) is { } inItsPlace)
            {
                left.AddRange(inItsPlace);
                continue;
            }

            left.Add(given.Command);
            untouched.Add(given.Index);
        }

        if (untouched.Count == start.Block.Count)
        {
            return null;
        }

        // Without the text there is no hold short for the taxi, so it goes with its crossing rather than across.
        untouched.RemoveAll(index => takesBack.GoesAcrossUnheld(start with { Index = index }));
        return new LeftOfBlock(left, untouched);
    }

    /// <summary>
    /// What stays of a command that clears the aircraft for the runway, or may: a CROSS its other runways, a taxi or a RES all but the crossing,
    /// with the hold short behind it, since from the runway's bar it would lead across without one.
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

    /// <summary>What was given before this command and waits for its condition, a reaction delay left out.</summary>
    private static List<DeferredDispatch> WaitingIn(List<DeferredDispatch> pool, DispatchContext ctx) =>
        pool.FindAll(d => !d.IsReactionDelay && ((d.GivenInTransmission ?? 0) < ctx.GivenTransmissionId));

    private static void TakeBackFrom(List<DeferredDispatch> pool, AircraftState aircraft, TakenBack takesBack, DispatchContext ctx)
    {
        foreach (DeferredDispatch pending in WaitingIn(pool, ctx))
        {
            List<LeftOfBlock?> left = [.. GivenForLater.StartsOfBlocks(pending, takesBack.WaitingTaxis).Select(start => LeftOf(start, takesBack))];
            if (left.TrueForAll(block => block is null))
            {
                continue;
            }

            if (WhatIsLeftOf(pending, left, aircraft) is { } renewed)
            {
                aircraft.HoldShortsNotApplied.PutBehind(takesBack.Target, pending.GivenInTransmission ?? 0, ctx.GivenTransmissionId);
                pool[pool.IndexOf(pending)] = renewed;
            }
            else
            {
                pool.Remove(pending);
            }
        }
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

    private static void TakeBackFrom(CommandBlock block, GivenForLater start, AircraftState aircraft, TakenBack takesBack, DispatchContext ctx)
    {
        if (LeftOf(start, takesBack) is not { } left)
        {
            return;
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
            aircraft.HoldShortsNotApplied.PutBehind(takesBack.Target, block.GivenTransmissionId, ctx.GivenTransmissionId);
            queue.Blocks[queue.Blocks.IndexOf(block)] = renewed;
        }
        else
        {
            List<ParsedCommand> commands = [.. start.Block];
            WarnCutWhole(aircraft, TouchedOf(commands, left));
            LeaveQueued(aircraft, block, commands, left.Untouched);
        }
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
        return RehydrateRestoredBlock(renewed, aircraft, AsQueued(block, ctx)) ? renewed : null;
    }

    /// <summary><paramref name="ctx"/> for building the action of <paramref name="block"/> anew.</summary>
    private static DispatchContext AsQueued(CommandBlock block, DispatchContext ctx) =>
        ctx with
        {
            PreserveConditionals = true,
            IsScenarioScripted = block.IsScenarioScripted,
            IsControllerAi = block.IsControllerAi,
            DeferralsSetAside = [],
        };
}
