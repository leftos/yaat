using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Commands;

/// <summary>Folds trailing clearances, runway crossings and traffic directions into the takeoff and crossing clearances they belong to.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// A clearance that trails a pattern entry in the same transmission (<c>DCT VPCOL; ERD 28R; CLAND</c>)
    /// is pre-issued against that entry, so a runway it names must agree with the entry's (7110.65
    /// §3-10-5). Checked before anything is applied so a contradiction rejects the whole compound rather
    /// than landing the leading blocks and failing on the trailing one. Returns null when there is no
    /// such pairing or the two agree.
    /// </summary>
    private static CommandResult? ValidateTrailingClearanceRunway(CompoundCommand compound, AircraftState aircraft)
    {
        string? entryRunwayId = null;
        foreach (ParsedBlock block in compound.Blocks)
        {
            if (block.Commands.Count == 1 && PatternCommandHandler.IsPatternEntryCommand(block.Commands[0]))
            {
                entryRunwayId = PatternCommandHandler.PatternEntryRunwayOf(block.Commands[0]) is { } raw
                    ? RunwayIdentifier.NormalizeDesignator(raw)
                    : null;
                continue;
            }

            if (entryRunwayId is null || !IsPendingLandingClearanceBlock(block))
            {
                continue;
            }

            if (
                block.Commands[0] is ClearedToLandCommand { RunwayId: { } requestedRaw }
                && !string.Equals(RunwayIdentifier.NormalizeDesignator(requestedRaw), entryRunwayId, StringComparison.OrdinalIgnoreCase)
            )
            {
                return new CommandResult(
                    false,
                    $"Cannot clear for runway {RunwayIdentifier.ToDisplayDesignator(requestedRaw)} — {aircraft.Callsign} is queued to enter the pattern for runway {RunwayIdentifier.ToDisplayDesignator(entryRunwayId)}"
                );
            }
        }

        return null;
    }

    /// <summary>
    /// When a compound starts with <c>CROSS</c> and that CROSS clears (or is
    /// about to clear) a runway hold-short, retroactively tag the subsequent
    /// untriggered blocks with <see cref="BlockTriggerType.AfterRunwayCrossing"/>
    /// so they fire only after the aircraft has rolled past the far-side
    /// runway hold bars (i.e. <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/>
    /// has run and completed). Without this, an untriggered <c>HOLD</c> block
    /// would sit in the queue forever (UpdateCommandQueue short-circuits while
    /// any phase is active and the post-CROSS phase chain auto-appends a
    /// TaxiingPhase without an intervening null gap).
    /// </summary>
    private static void AttachAfterRunwayCrossingTrigger(
        CompoundCommand compound,
        AircraftState aircraft,
        int firstNewBlockIdx,
        Phase? phaseBeforeDispatch,
        bool hadPendingCrossingBeforeDispatch,
        DispatchContext ctx
    )
    {
        if (compound.Blocks.Count <= 1)
        {
            return;
        }

        if (compound.Blocks[0].Commands.Count == 0 || compound.Blocks[0].Commands[0] is not CrossRunwayCommand cross)
        {
            return;
        }

        if (AfterCrossingTrigger(cross, aircraft, phaseBeforeDispatch, hadPendingCrossingBeforeDispatch, ctx) is not { } trigger)
        {
            return;
        }

        for (int i = firstNewBlockIdx + 1; i < aircraft.Queue.Blocks.Count; i++)
        {
            CommandBlock block = aircraft.Queue.Blocks[i];
            if (block.Trigger is not null)
            {
                // User provided an explicit trigger (LV / AT / ATFN / …) — respect it.
                continue;
            }

            block.Trigger = trigger;
        }
    }

    /// <summary>
    /// Variant of <see cref="AttachAfterRunwayCrossingTrigger"/> for the
    /// tower-handled-first-block branch in <see cref="DispatchCompound"/>: there
    /// the original compound's first block (CROSS) was already applied via
    /// <see cref="TryApplyTowerCommand"/> and never made it into the queue —
    /// only the remaining blocks reached <see cref="EnqueueBlocks"/>. We still
    /// need to tag them with the post-crossing trigger when the original-first
    /// block was a runway-crossing CROSS.
    /// </summary>
    private static void AttachAfterRunwayCrossingTriggerForToweredFirstBlock(
        CompoundCommand originalCompound,
        AircraftState aircraft,
        int firstRemainingIdx,
        Phase? phaseBeforeDispatch,
        bool hadPendingCrossingBeforeDispatch,
        DispatchContext ctx
    )
    {
        if (originalCompound.Blocks.Count == 0 || originalCompound.Blocks[0].Commands.Count == 0)
        {
            return;
        }

        if (originalCompound.Blocks[0].Commands[0] is not CrossRunwayCommand cross)
        {
            return;
        }

        if (AfterCrossingTrigger(cross, aircraft, phaseBeforeDispatch, hadPendingCrossingBeforeDispatch, ctx) is not { } trigger)
        {
            return;
        }

        for (int i = firstRemainingIdx; i < aircraft.Queue.Blocks.Count; i++)
        {
            CommandBlock block = aircraft.Queue.Blocks[i];
            if (block.Trigger is not null)
            {
                continue;
            }
            block.Trigger = trigger;
        }
    }

    /// <summary>
    /// True when the just-dispatched <c>CROSS</c> puts a
    /// <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/> in the aircraft's future, so the
    /// blocks chained behind it should wait for that crossing. Two shapes qualify:
    ///
    /// <list type="bullet">
    /// <item>the aircraft was stopped at a runway hold-short (implicit
    /// <see cref="HoldShortReason.RunwayCrossing"/> or an explicit-but-runway-named
    /// <see cref="HoldShortReason.ExplicitHoldShort"/>) and the CROSS satisfied it. A
    /// <see cref="HoldShortReason.DestinationRunway"/> hold counts only once the aircraft has arrived at
    /// the bar — the taxi route completed there, or there is no route at all because an <c>ATXI</c> put it
    /// there. That is exactly when CROSS undesignates the runway and taxis across to the far side instead
    /// of rejecting in favour of LUAW/CTO, so the same
    /// <see cref="GroundCommandHandler.HasArrivedAtHoldShort"/> decides both;</item>
    /// <item>the aircraft was still taxiing and the CROSS pre-cleared a runway crossing further along
    /// the route — <see cref="TaxiingPhase"/> drives straight into a
    /// <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/> when it reaches an already-cleared
    /// crossing. <paramref name="hadPendingCrossingBeforeDispatch"/> is what makes this arm specific to
    /// the CROSS just issued: without it, an unrelated crossing already cleared by AutoCross would
    /// defer the chained blocks of (say) a <c>CROSS B; …</c> across a taxiway;</item>
    /// <item>the aircraft was following (<c>FOLLOWG</c>) and the CROSS pre-cleared runways on its follow's route
    /// (<see cref="FollowerPreClearedRunways"/>). It crosses inside the follow, with no
    /// <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/>, so its trigger waits on the follow instead
    /// (<see cref="BlockTrigger.FollowCrossingRunways"/>).</item>
    /// </list>
    ///
    /// Never guess here. A trigger attached to a crossing that never happens strands the block: an
    /// unapplied <see cref="BlockTriggerType.AfterRunwayCrossing"/> block waits forever, and so does an
    /// untriggered one (ground aircraft end in terminal phases, and
    /// <see cref="FlightPhysics.UpdateCommandQueue"/> skips untriggered blocks while a phase is active).
    /// </summary>
    private static bool WillProduceRunwayCrossing(
        CrossRunwayCommand cross,
        AircraftState aircraft,
        Phase? phase,
        bool hadPendingCrossingBeforeDispatch,
        DispatchContext ctx
    )
    {
        if (phase is FollowingPhase follow)
        {
            return FollowerPreClearedRunways(cross, aircraft, follow) is not null;
        }

        if (phase is HoldingShortPhase hp)
        {
            if (hp.HoldShort.TargetName is not { Length: > 0 } target || !char.IsAsciiDigit(target[0]))
            {
                return false;
            }

            // Backstop: the dispatch's dry run already refuses a CROSS that can plan no crossing, so no trigger is
            // attached ahead of it. Kept so a chained block never waits on a crossing that will not happen.
            if ((aircraft.Ground.Layout ?? ctx.GroundLayout) is null)
            {
                return false;
            }

            return (hp.HoldShort.Reason != HoldShortReason.DestinationRunway) || GroundCommandHandler.HasArrivedAtHoldShort(aircraft);
        }

        return !hadPendingCrossingBeforeDispatch && HasPendingRunwayCrossing(aircraft, ctx);
    }

    /// <summary>
    /// A heading, altitude or direct given beside a takeoff clearance in one block (<c>CTO, FH 270</c>, <c>CTO, CM 050</c>,
    /// <c>CTO, DCT SUNOL</c>, <c>CTO, DCTF SUNOL</c>) is an after-departure instruction, not an instruction for the phase the
    /// aircraft is in: the heading folds into the clearance as its <see cref="FlyHeadingDeparture"/>, a plain climb as its
    /// assigned altitude, a direct to one fix as its <see cref="DirectFixDeparture"/>, and a turn direct to one typed fix
    /// (<c>CTO, TLDCT SUNOL</c>, the filed route the parser appends behind it left out) as a <see cref="DirectFixDeparture"/>
    /// carrying the turn direction, the forms <c>CTO H270</c>, <c>CTO 050</c>, <c>CTO DCT SUNOL</c> and <c>CTO TLDCT SUNOL</c>
    /// build; a forced direct, or a direct to several fixes, leaves the block for a block
    /// of its own right behind the clearance, as <c>CTO; DCTF SUNOL</c> queues it, and so does any direct beside a pattern exit
    /// (<c>CTO MRC, DCT SUNOL</c>). A sibling whose slot the clearance already
    /// fills refuses the transmission. Every other sibling stays in the block for the phase gate. A dispatch-time rewrite, run
    /// on every route that reaches the phase gate or the dry run, so the dry run and the dispatch judge the same block.
    /// A CTOPP folds the same siblings under its own rules (<see cref="FoldPresentTakeoffSiblings"/>).
    /// </summary>
    /// <returns>The refusal for a slot the clearance already fills, or null with <paramref name="compound"/> folded.</returns>
    private static CommandResult? FoldDepartureNavigationIntoTakeoffClearance(ref CompoundCommand compound)
    {
        List<ParsedBlock> blocks = [.. compound.Blocks];
        for (int i = 0; i < blocks.Count; i++)
        {
            if ((FoldDepartureSiblings(blocks, i) ?? FoldPresentTakeoffSiblings(blocks, i)) is { } refusal)
            {
                return refusal;
            }
        }

        if (!blocks.SequenceEqual(compound.Blocks))
        {
            compound = compound with { Blocks = blocks };
        }

        return null;
    }

    /// <summary>
    /// Folds block <paramref name="i"/>'s departure-navigation siblings into its CTO
    /// (<see cref="FoldDepartureNavigationIntoTakeoffClearance"/>).
    /// </summary>
    private static CommandResult? FoldDepartureSiblings(List<ParsedBlock> blocks, int i)
    {
        if ((blocks[i].Commands.Find(c => c is ClearedForTakeoffCommand) is not ClearedForTakeoffCommand cto) || (blocks[i].Commands.Count < 2))
        {
            return null;
        }

        List<ParsedCommand> kept = [];
        List<ParsedCommand> requeued = [];
        if (PartitionDepartureSiblings(blocks[i].Commands, ref cto, kept, requeued) is { } refusal)
        {
            return refusal;
        }

        if (kept.Count == blocks[i].Commands.Count)
        {
            return null;
        }

        kept[kept.FindIndex(c => c is ClearedForTakeoffCommand)] = cto;
        blocks[i] = blocks[i] with { Commands = kept };
        if (requeued.Count > 0)
        {
            blocks.Insert(i + 1, new ParsedBlock(RequeuedDirectCondition(blocks[i].Condition), requeued));
        }

        return null;
    }

    /// <summary>The refusal of a climb beside a CTOPP that holds in a hover: a hover clearance authorises no climb.</summary>
    private const string ClimbBesideHover = "unable climb: CTOPP holds in a hover; add a heading or a direct";

    /// <summary>
    /// Folds block <paramref name="i"/>'s departure siblings into its CTOPP, in any order. Beside the plain hover form a heading
    /// becomes its departure (7110.65 3-11-2: "(present position), make right/left turn for (heading, …) departure"):
    /// <c>CTOPP, FH 270</c> is <c>CTOPP 270</c>. So does a direct: <c>CTOPP, DCTF SUNOL</c> is <c>CTOPP DCT SUNOL</c>. It folds whole,
    /// forced or not and to one fix or several, since a CTOPP has no departure turn gate a queued one could wait for. A climb is
    /// the assigned altitude of a CTOPP that departs. A filled slot is refused as a CTO refuses it. Anything else stays in
    /// the block for the phase gate, which refuses it (<see cref="IsJustInstalledLiftoff"/>).
    /// </summary>
    private static CommandResult? FoldPresentTakeoffSiblings(List<ParsedBlock> blocks, int i)
    {
        List<ParsedCommand> commands = blocks[i].Commands;
        if ((commands.Count < 2) || (commands.Find(c => c is ClearedTakeoffPresentCommand) is not ClearedTakeoffPresentCommand issued))
        {
            return null;
        }

        ClearedTakeoffPresentCommand ctopp = issued;
        List<ParsedCommand> kept = [];
        if (PartitionPresentTakeoffSiblings(commands, ref ctopp, kept) is { } refusal)
        {
            return refusal;
        }

        if (kept.Count < commands.Count)
        {
            kept[kept.FindIndex(c => ReferenceEquals(c, issued))] = ctopp;
            blocks[i] = blocks[i] with { Commands = kept };
        }

        return null;
    }

    /// <summary>
    /// Sorts a CTOPP block's commands: a sibling that folds goes into <paramref name="ctopp"/>, everything else (the CTOPP
    /// included) into <paramref name="kept"/>.
    /// </summary>
    /// <returns>The refusal of a sibling the clearance cannot carry beside what it already assigns, or null.</returns>
    private static CommandResult? PartitionPresentTakeoffSiblings(
        List<ParsedCommand> commands,
        ref ClearedTakeoffPresentCommand ctopp,
        List<ParsedCommand> kept
    )
    {
        foreach (ParsedCommand cmd in commands)
        {
            if (PresentTakeoffSiblingRefusal(ctopp, cmd) is { } reason)
            {
                return WithRejectedCommand(new CommandResult(false, ComposeUnable(cmd, reason)), cmd);
            }

            if (WithPresentTakeoffSibling(ctopp, cmd) is { } folded)
            {
                ctopp = folded;
                continue;
            }

            kept.Add(cmd);
        }

        // Judged once the whole block has folded, so "CTOPP, CM 030, DCT SUNOL" departs like "CTOPP, DCT SUNOL, CM 030".
        return (ctopp.Departure is PresentPositionHoverDeparture) && (ctopp.AssignedAltitude is not null)
            ? WithRejectedCommand(new CommandResult(false, ClimbBesideHover), commands.First(c => c is ClimbMaintainCommand))
            : null;
    }

    /// <summary>
    /// <paramref name="compound"/> with every CTOPP carrying its siblings, as it is flown, for the pilot's readback; unchanged when
    /// none folds or the fold refuses.
    /// </summary>
    internal static CompoundCommand WithPresentTakeoffsFolded(CompoundCommand compound)
    {
        List<ParsedBlock> blocks = [.. compound.Blocks];
        for (int i = 0; i < blocks.Count; i++)
        {
            if (FoldPresentTakeoffSiblings(blocks, i) is not null)
            {
                return compound;
            }
        }

        return blocks.SequenceEqual(compound.Blocks) ? compound : compound with { Blocks = blocks };
    }

    /// <summary>
    /// <paramref name="ctopp"/> as the CTO its siblings fold into (<see cref="WithDepartureSibling"/>, <see cref="TakeoffSlotTaken"/>):
    /// the plain hover is a free departure slot, the CTO's default; a hover at a height the controller gave is a filled one.
    /// </summary>
    private static ClearedForTakeoffCommand AsTakeoffClearance(ClearedTakeoffPresentCommand ctopp) =>
        new(IsPlainHover(ctopp) ? new DefaultDeparture() : ctopp.Departure, ctopp.AssignedAltitude);

    private static bool IsPlainHover(ClearedTakeoffPresentCommand ctopp) =>
        ctopp.Departure is PresentPositionHoverDeparture { HoverAltitudeAglFt: PresentPositionHoverDeparture.DefaultAltitudeAglFt };

    /// <summary>Why <paramref name="ctopp"/> refuses <paramref name="sibling"/>, in a CTO's words; null when it folds or stays beside it.</summary>
    private static string? PresentTakeoffSiblingRefusal(ClearedTakeoffPresentCommand ctopp, ParsedCommand sibling) =>
        PresentDirectOf(sibling) is null ? TakeoffSiblingRefusal(AsTakeoffClearance(ctopp), sibling)
        : IsPlainHover(ctopp) ? null
        : $"the takeoff clearance already assigns {DescribeAssignedDeparture(ctopp.Departure)}{ctopp.OnwardFixesText}";

    /// <summary><paramref name="ctopp"/> with <paramref name="sibling"/> folded in, or null when it does not fold.</summary>
    private static ClearedTakeoffPresentCommand? WithPresentTakeoffSibling(ClearedTakeoffPresentCommand ctopp, ParsedCommand sibling)
    {
        if (PresentDirectOf(sibling) is { } direct)
        {
            ResolvedFix first = direct.Fixes[0];
            return ctopp with
            {
                Departure = new DirectFixDeparture(first.Name, first.Lat, first.Lon, direct.Direction),
                OnwardFixes = [.. direct.Fixes.Skip(1)],
                TypedOnwardCount = Math.Max(0, direct.TypedFixCount - 1),
                ChecksProgrammedFixes = direct.Checked,
            };
        }

        if (WithDepartureSibling(AsTakeoffClearance(ctopp), sibling) is not { } folded)
        {
            return null;
        }

        return ctopp with
        {
            Departure = folded.Departure is DefaultDeparture ? ctopp.Departure : folded.Departure,
            AssignedAltitude = folded.AssignedAltitude,
        };
    }

    /// <summary>A direct a CTOPP carries: its fixes, how many of them were typed, its turn, and whether they must be programmed.</summary>
    private readonly record struct PresentDirect(List<ResolvedFix> Fixes, int TypedFixCount, TurnDirection? Direction, bool Checked);

    /// <summary>
    /// The direct a CTOPP can carry whole; null for any other command, and for a direct with skipped fixes, which would lose
    /// them. Only a DCTF skips the programmed-fix check, as it does alone.
    /// </summary>
    private static PresentDirect? PresentDirectOf(ParsedCommand cmd) =>
        cmd switch
        {
            DirectToCommand { SkippedFixes: [], Fixes: [_, ..] fixes } d => new(fixes, d.TypedFixCount, null, true),
            ForceDirectToCommand { SkippedFixes: [], Fixes: [_, ..] fixes } d => new(fixes, d.TypedFixCount, null, false),
            TurnLeftDirectToCommand { SkippedFixes: [], Fixes: [_, ..] fixes } d => new(fixes, d.TypedFixCount, TurnDirection.Left, true),
            TurnRightDirectToCommand { SkippedFixes: [], Fixes: [_, ..] fixes } d => new(fixes, d.TypedFixCount, TurnDirection.Right, true),
            _ => null,
        };

    /// <summary>
    /// The condition of the block the fold queues behind a CTO block: the departure turn gate behind an unconditioned CTO, so
    /// the direct flies at the height a single-fix <c>CTO, DCT SUNOL</c> turns at; none behind a CTO with its own condition,
    /// which keeps the sequential timing.
    /// </summary>
    private static AtDepartureTurnGateCondition? RequeuedDirectCondition(BlockCondition? ctoCondition) =>
        ctoCondition is null ? new AtDepartureTurnGateCondition() : null;

    /// <summary>
    /// Sorts a CTO block's commands: a sibling that folds goes into <paramref name="cto"/>, a direct queued behind the clearance
    /// (<see cref="IsRequeuedBesideTakeoff"/>) into <paramref name="requeued"/>, everything else (the CTO included) into
    /// <paramref name="kept"/>.
    /// </summary>
    /// <returns>The refusal of a sibling whose slot the clearance already fills, or null.</returns>
    private static CommandResult? PartitionDepartureSiblings(
        List<ParsedCommand> commands,
        ref ClearedForTakeoffCommand cto,
        List<ParsedCommand> kept,
        List<ParsedCommand> requeued
    )
    {
        foreach (ParsedCommand cmd in commands)
        {
            if (IsRequeuedBesideTakeoff(cto, cmd))
            {
                requeued.Add(cmd);
                continue;
            }

            if (TakeoffSiblingRefusal(cto, cmd) is { } reason)
            {
                return WithRejectedCommand(new CommandResult(false, ComposeUnable(cmd, reason)), cmd);
            }

            if (WithDepartureSibling(cto, cmd) is { } folded)
            {
                cto = folded;
                continue;
            }

            kept.Add(cmd);
        }

        // Judged once the whole block has folded, so "CTO, DCTF SUNOL, FH 270" refuses like "CTO, FH 270, DCTF SUNOL".
        if ((requeued.Count > 0) && (AfterDepartureDirectSlotTaken(cto) is { } taken))
        {
            return WithRejectedCommand(
                new CommandResult(false, ComposeUnable(requeued[0], $"the takeoff clearance already assigns {taken}")),
                requeued[0]
            );
        }

        return null;
    }

    /// <summary>
    /// What <paramref name="cto"/> already carries that a direct queued behind it (<see cref="IsRequeuedBesideTakeoff"/>) would
    /// contradict: every departure instruction but the default one and a pattern exit. A heading, a relative turn, a direct or
    /// on course already turns the departure off at the gate, runway heading and a hover hold it, and closed traffic flies a
    /// circuit with no gate; a pattern exit's direct waits for the exit to complete. Null when the direct may follow.
    /// </summary>
    private static string? AfterDepartureDirectSlotTaken(ClearedForTakeoffCommand cto) =>
        cto.Departure is DefaultDeparture or PatternExitDeparture ? null : DescribeAssignedDeparture(cto.Departure);

    /// <summary>
    /// A sibling that leaves the CTO block for the block queued behind it (<see cref="RequeuedDirectCondition"/>): a direct the
    /// clearance cannot carry (<see cref="IsAfterDepartureDirect"/>), or any direct beside a pattern exit, which flies once the
    /// exit completes (<c>CTO MRC, DCT SUNOL</c>).
    /// </summary>
    private static bool IsRequeuedBesideTakeoff(ClearedForTakeoffCommand cto, ParsedCommand cmd) =>
        IsAfterDepartureDirect(cmd)
        || ((cto.Departure is PatternExitDeparture) && (cmd is DirectToCommand or TurnLeftDirectToCommand or TurnRightDirectToCommand));

    /// <summary>
    /// Why the takeoff clearance <paramref name="cto"/> refuses <paramref name="sibling"/>: a cardinal heading (<c>FH E</c>) it
    /// cannot carry, or a slot it already fills (<see cref="TakeoffSlotTaken"/>). Null when the sibling may stand beside it.
    /// </summary>
    private static string? TakeoffSiblingRefusal(ClearedForTakeoffCommand cto, ParsedCommand sibling) =>
        sibling is FlyHeadingCommand { Cardinal: not null } ? CardinalHeadingBesideTakeoff
        : TakeoffSlotTaken(cto, sibling) is { } taken ? $"the takeoff clearance already assigns {taken}"
        : null;

    /// <summary>The refusal reason for a cardinal heading (<c>FH E</c>) given beside a takeoff clearance.</summary>
    private const string CardinalHeadingBesideTakeoff = "the takeoff clearance cannot carry a cardinal heading; use a numbered heading";

    /// <summary>
    /// The takeoff clearance <paramref name="cto"/> with <paramref name="sibling"/> folded in, or null when it does not fold.
    /// Only what the clearance's record carries exactly folds: a cardinal heading (<c>FH E</c>, read back "eastbound") or a
    /// direct with skipped fixes would lose that detail, so it stays in the block for the phase gate. A turn direct folds on its
    /// one typed fix, as <c>CTO TLDCT SUNOL</c> builds it: the filed route the parser appended behind that fix is not the
    /// clearance's, and the aircraft rejoins its route from the fix as it does after the modifier form.
    /// </summary>
    private static ClearedForTakeoffCommand? WithDepartureSibling(ClearedForTakeoffCommand cto, ParsedCommand sibling) =>
        sibling switch
        {
            FlyHeadingCommand { Cardinal: null } fh => cto with { Departure = new FlyHeadingDeparture(fh.MagneticHeading, null) },
            TurnLeftCommand tl => cto with { Departure = new FlyHeadingDeparture(tl.MagneticHeading, TurnDirection.Left) },
            TurnRightCommand tr => cto with { Departure = new FlyHeadingDeparture(tr.MagneticHeading, TurnDirection.Right) },
            ClimbMaintainCommand { Modifier: AltitudeAssignmentModifier.None } cm => cto with { AssignedAltitude = cm.Altitude },
            DirectToCommand { Fixes: [var fix], SkippedFixes: [] } => cto with
            {
                Departure = new DirectFixDeparture(fix.Name, fix.Lat, fix.Lon, null),
            },
            TurnLeftDirectToCommand { TypedFixCount: 1, SkippedFixes: [], Fixes: [var l, ..] } => cto with
            {
                Departure = new DirectFixDeparture(l.Name, l.Lat, l.Lon, TurnDirection.Left),
            },
            TurnRightDirectToCommand { TypedFixCount: 1, SkippedFixes: [], Fixes: [var r, ..] } => cto with
            {
                Departure = new DirectFixDeparture(r.Name, r.Lat, r.Lon, TurnDirection.Right),
            },
            _ => null,
        };

    /// <summary>
    /// What <paramref name="cto"/> already carries in the slot a folding <paramref name="sibling"/> would fill ("fly heading 250",
    /// "climb and maintain 5,000", "right closed traffic"); null when the slot is free or the sibling does not fold. A closed-traffic
    /// departure fills the altitude slot too: the circuit flies its pattern altitude. A direct queued for the departure turn
    /// gate is judged on the folded clearance instead (<see cref="AfterDepartureDirectSlotTaken"/>).
    /// </summary>
    private static string? TakeoffSlotTaken(ClearedForTakeoffCommand cto, ParsedCommand sibling)
    {
        if (WithDepartureSibling(cto, sibling) is null)
        {
            return null;
        }

        if (sibling is ClimbMaintainCommand)
        {
            return cto.AssignedAltitude is { } altitude ? $"climb and maintain {altitude:N0}"
                : cto.Departure is ClosedTrafficDeparture circuit ? DescribeAssignedDeparture(circuit)
                : null;
        }

        return cto.Departure is DefaultDeparture ? null : DescribeAssignedDeparture(cto.Departure);
    }

    /// <summary>
    /// The departure instruction a takeoff clearance carries, as a refusal names it: a heading, a direct, on course or a hover
    /// in the clearance's own phrasing (<see cref="DepartureClearanceHandler.FormatDepartureInstructionSuffix"/>: "turn right
    /// heading 090", "fly heading 250", "turn left direct SUNOL", "on course", "hover and hold at 25 feet"), a relative turn
    /// as 7110.65 words it ("turn 30 degrees right"), "runway heading" or the circuit ("right closed traffic"), and an obstacle
    /// departure or VCOA as the clearance says it ("obstacle departure procedure", "climb in visual conditions over the airport").
    /// </summary>
    private static string DescribeAssignedDeparture(DepartureInstruction departure) =>
        departure switch
        {
            FlyHeadingDeparture or DirectFixDeparture or OnCourseDeparture or PresentPositionHoverDeparture or OdpDeparture or VcoaDeparture =>
                DepartureClearanceHandler.FormatDepartureInstructionSuffix(departure).TrimStart(',', ' '),
            RunwayHeadingDeparture => "runway heading",
            RelativeTurnDeparture rel => $"turn {rel.Degrees} degrees {(rel.Direction == TurnDirection.Left ? "left" : "right")}",
            ClosedTrafficDeparture or PatternExitDeparture => DescribeCircuitDeparture(departure),
            _ => "a departure instruction",
        };

    /// <summary>A circuit departure as a refusal names it: "right closed traffic", "left crosswind departure".</summary>
    private static string DescribeCircuitDeparture(DepartureInstruction departure) =>
        departure switch
        {
            ClosedTrafficDeparture { RunwayId: { } runway } ct =>
                $"{PatternSide(ct.Direction)} closed traffic runway {RunwayIdentifier.ToDisplayDesignator(runway)}",
            ClosedTrafficDeparture ct => $"{PatternSide(ct.Direction)} closed traffic",
            PatternExitDeparture pe => $"{PatternSide(pe.Direction)} {pe.ExitLeg.ToString().ToLowerInvariant()} departure",
            _ => "a departure instruction",
        };

    /// <summary>A pattern direction as a refusal names it: "left" or "right".</summary>
    private static string PatternSide(PatternDirection direction) => direction == PatternDirection.Left ? "left" : "right";

    /// <summary>
    /// The takeoff-clearance rewrites of typed text: the traffic direction
    /// (<see cref="FoldTrafficDirectionIntoTakeoffClearance"/>), then the departure navigation
    /// (<see cref="FoldDepartureNavigationIntoTakeoffClearance"/>).
    /// </summary>
    /// <returns>The refusal of the first rewrite that refuses, or null with <paramref name="compound"/> folded.</returns>
    private static CommandResult? FoldIntoTakeoffClearance(ref CompoundCommand compound) =>
        FoldTrafficDirectionIntoTakeoffClearance(ref compound) ?? FoldDepartureNavigationIntoTakeoffClearance(ref compound);

    /// <summary>
    /// Every dispatch-time rewrite of typed text that a queued block must see too: a TAXI with the crossings chained behind it
    /// (<see cref="FoldCrossingsIntoTaxi"/>, first, since it reads the blocks as typed, as the readback does), the takeoff
    /// clearance with its siblings (<see cref="FoldIntoTakeoffClearance"/>), a pattern entry with the altitude beside it
    /// (<see cref="OrderEntryAltitudes"/>), then a KEEP behind its moving command (<see cref="OrderKeepOffWing"/>). The
    /// dispatch (<see cref="PlanRewrittenRoute"/>) and the snapshot restore
    /// (<see cref="RehydrateRestoredBlock"/>) both call it, so a restored block matches the block that was queued.
    /// </summary>
    /// <returns>The refusal of the first rewrite that refuses, or null with <paramref name="compound"/> rewritten.</returns>
    private static CommandResult? RewriteTypedBlocks(ref CompoundCommand compound)
    {
        compound = FoldCrossingsIntoTaxi(compound);
        CommandResult? refusal = FoldIntoTakeoffClearance(ref compound) ?? OrderEntryAltitudes(ref compound);
        compound = OrderKeepOffWing(compound);
        return refusal;
    }

    /// <summary>The refusal reason for an altitude beside a final entry.</summary>
    private const string FinalEntryFliesTheGlideslope = "a final entry flies the glideslope";

    /// <summary>
    /// A CM or DM beside a pattern entry is the altitude the entry is flown at, whichever is typed first: the altitudes ahead of
    /// the entry move right behind it, so <c>CM 015, ERD 28R</c> runs as <c>ERD 28R, CM 015</c> and the entry does not replace the
    /// altitude. Beside a final entry it is refused: that entry descends on the glideslope.
    /// </summary>
    private static CommandResult? OrderEntryAltitudes(ref CompoundCommand compound)
    {
        List<ParsedBlock> blocks = [.. compound.Blocks];
        for (int i = 0; i < blocks.Count; i++)
        {
            List<ParsedCommand> commands = blocks[i].Commands;
            int entry = commands.FindIndex(PatternCommandHandler.IsPatternEntryCommand);
            if ((entry < 0) || (commands.Find(IsClimbOrDescend) is not { } altitude))
            {
                continue;
            }

            if (commands[entry] is EnterFinalCommand)
            {
                return WithRejectedCommand(new CommandResult(false, ComposeUnable(altitude, FinalEntryFliesTheGlideslope)), altitude);
            }

            if (commands.FindIndex(IsClimbOrDescend) < entry)
            {
                List<ParsedCommand> ahead = commands[..entry];
                List<ParsedCommand> ordered =
                [
                    .. ahead.Where(c => !IsClimbOrDescend(c)),
                    commands[entry],
                    .. ahead.Where(IsClimbOrDescend),
                    .. commands[(entry + 1)..],
                ];
                blocks[i] = blocks[i] with { Commands = ordered };
            }
        }

        compound = blocks.SequenceEqual(compound.Blocks) ? compound : compound with { Blocks = blocks };
        return null;
    }

    private static bool IsClimbOrDescend(ParsedCommand cmd) => cmd is ClimbMaintainCommand or DescendMaintainCommand;

    /// <summary>
    /// A refusal of <paramref name="cmd"/>: "unable {command}: {reason}", the command in sentence case ("unable fly heading
    /// 270") and a reason that itself opens with "unable," stripped of it, so the text says unable once.
    /// </summary>
    private static string ComposeUnable(ParsedCommand cmd, string reason)
    {
        string instruction = CommandDescriber.DescribeInstruction(cmd);
        string command =
            ((instruction.Length > 1) && char.IsUpper(instruction[0]) && char.IsLower(instruction[1]))
                ? char.ToLowerInvariant(instruction[0]) + instruction[1..]
                : instruction;
        string because = reason.StartsWith("unable,", StringComparison.OrdinalIgnoreCase) ? reason["unable,".Length..].TrimStart() : reason;
        return $"unable {command}: {because}";
    }

    /// <summary>A direct the takeoff clearance cannot carry, flown once the departure turn gate passes: DCTF, or DCT to several fixes.</summary>
    private static bool IsAfterDepartureDirect(ParsedCommand cmd) => cmd is ForceDirectToCommand or DirectToCommand { Fixes.Count: > 1 };

    /// <summary>
    /// A takeoff clearance chained with a traffic direction (<c>CTO, MLT 28L</c> or <c>CTO; MLT 28L</c>) is the
    /// <c>CTO MLT 28L</c> modifier: the <c>MLT</c>/<c>MRT</c> (direction, runway, altitude) becomes the clearance's
    /// <see cref="ClosedTrafficDeparture"/> and leaves the block list, so the aircraft departs the runway the clearance reads
    /// back and flies the named pattern runway after it. Folded from the CTO's own block when it holds exactly one
    /// <c>MLT</c>/<c>MRT</c>, else from the next <c>;</c> block when that is one unconditioned <c>MLT</c>/<c>MRT</c>. A CTO
    /// already carrying a closed-traffic or pattern-exit modifier is left alone (a later MLT/MRT re-states its circuit).
    /// Only a plain <c>CTO</c> folds: a clearance carrying another departure instruction (a heading, RH, on course, a fix,
    /// <c>CTOPP</c>) chained with MLT/MRT is refused whole, nothing applied. A dispatch-time rewrite, so the recorded text
    /// replays through it unchanged.
    /// </summary>
    /// <returns>The refusal for conflicting departure instructions, or null with <paramref name="compound"/> folded.</returns>
    private static CommandResult? FoldTrafficDirectionIntoTakeoffClearance(ref CompoundCommand compound)
    {
        List<ParsedBlock> blocks = [.. compound.Blocks];
        bool folded = false;
        for (int i = 0; i < blocks.Count; i++)
        {
            ParsedCommand? clearance = blocks[i].Commands.Find(IsTakeoffClearanceWithoutCircuit);
            if (clearance is null)
            {
                continue;
            }

            if (clearance is not ClearedForTakeoffCommand { Departure: DefaultDeparture } cto)
            {
                if (FirstChainedTrafficDirection(blocks, i) is { } chained)
                {
                    string trafficText = CommandDescriber.DescribeCommand(chained);
                    return new CommandResult(
                        false,
                        $"Conflicting departure instructions: {CommandDescriber.DescribeCommand(clearance)} and {trafficText}; use CTO {trafficText}"
                    );
                }

                continue;
            }

            ParsedCommand? traffic = TakeSameBlockTrafficDirection(blocks, i) ?? TakeNextBlockTrafficDirection(blocks, i);
            if (traffic is null)
            {
                continue;
            }

            List<ParsedCommand> commands = [.. blocks[i].Commands];
            commands[commands.FindIndex(c => ReferenceEquals(c, clearance))] = WithClosedTraffic(cto, traffic);
            blocks[i] = blocks[i] with { Commands = commands };
            folded = true;
        }

        if (folded)
        {
            compound = compound with { Blocks = blocks };
        }

        return null;
    }

    private static bool IsTakeoffClearanceWithoutCircuit(ParsedCommand cmd) =>
        cmd is ClearedForTakeoffCommand { Departure: not (ClosedTrafficDeparture or PatternExitDeparture) } or ClearedTakeoffPresentCommand;

    private static bool IsTrafficDirection(ParsedCommand cmd) => cmd is MakeLeftTrafficCommand or MakeRightTrafficCommand;

    /// <summary>The first MLT/MRT in block <paramref name="i"/>, else in the unconditioned block after it; null for none.</summary>
    private static ParsedCommand? FirstChainedTrafficDirection(List<ParsedBlock> blocks, int i) =>
        blocks[i].Commands.Find(IsTrafficDirection)
        ?? ((i + 1 < blocks.Count) && blocks[i + 1] is { Condition: null } next ? next.Commands.Find(IsTrafficDirection) : null);

    /// <summary>The one MLT/MRT in block <paramref name="i"/>, taken out of it; null (block untouched) for none or several.</summary>
    private static ParsedCommand? TakeSameBlockTrafficDirection(List<ParsedBlock> blocks, int i)
    {
        if (blocks[i].Commands.FindAll(IsTrafficDirection) is not [var only])
        {
            return null;
        }

        blocks[i] = blocks[i] with { Commands = blocks[i].Commands.FindAll(c => !ReferenceEquals(c, only)) };
        return only;
    }

    /// <summary>
    /// The MLT/MRT that is the whole of the unconditioned block after <paramref name="i"/>, with that block removed; null when
    /// block <paramref name="i"/> holds an MLT/MRT of its own or the next block is anything else.
    /// </summary>
    private static ParsedCommand? TakeNextBlockTrafficDirection(List<ParsedBlock> blocks, int i)
    {
        if (
            blocks[i].Commands.Exists(IsTrafficDirection)
            || (i + 1 >= blocks.Count)
            || blocks[i + 1] is not { Condition: null, Commands: [var next] }
            || !IsTrafficDirection(next)
        )
        {
            return null;
        }

        blocks.RemoveAt(i + 1);
        return next;
    }

    private static ClearedForTakeoffCommand WithClosedTraffic(ClearedForTakeoffCommand cto, ParsedCommand traffic) =>
        cto with
        {
            Departure = traffic switch
            {
                MakeLeftTrafficCommand mlt => new ClosedTrafficDeparture(PatternDirection.Left, mlt.RunwayId, mlt.Altitude)
                {
                    PatternAltitudeText = mlt.AltitudeText,
                },
                MakeRightTrafficCommand mrt => new ClosedTrafficDeparture(PatternDirection.Right, mrt.RunwayId, mrt.Altitude)
                {
                    PatternAltitudeText = mrt.AltitudeText,
                },
                _ => cto.Departure,
            },
        };

    /// <summary>
    /// <paramref name="compound"/> with a first block of <c>CROSS x, CTO|LUAW y, …</c> split into <c>CROSS x; CTO|LUAW y, …</c> when
    /// the aircraft holds short of a runway that CROSS crosses (<see cref="WillProduceRunwayCrossing"/>), so the one-block 7110.65
    /// 3-9-10.e transmission runs the sequenced form's path: the clearance waits for the crossing
    /// (<see cref="AttachAfterRunwayCrossingTrigger"/>) instead of being judged against the hold short the CROSS releases. The
    /// CROSS half keeps the block's condition. Unchanged anywhere else, a taxiway hold short included, where the one-block form
    /// carries the crossing into the clearance's own taxi.
    /// </summary>
    private static CompoundCommand NormalizeCrossThenClearanceAtCrossingHold(
        CompoundCommand compound,
        AircraftState aircraft,
        Phase? phaseBeforeDispatch,
        bool hadPendingCrossingBeforeDispatch,
        DispatchContext ctx
    )
    {
        if (phaseBeforeDispatch is not HoldingShortPhase || compound.Blocks.Count == 0)
        {
            return compound;
        }

        ParsedBlock first = compound.Blocks[0];
        if ((first.Commands.Count < 2) || first.Commands[0] is not CrossRunwayCommand cross || !IsTakeoffOrLineUp(first.Commands[1]))
        {
            return compound;
        }

        if (!WillProduceRunwayCrossing(cross, aircraft, phaseBeforeDispatch, hadPendingCrossingBeforeDispatch, ctx))
        {
            return compound;
        }

        ParsedBlock crossHalf = first with { Commands = [cross] };
        var clearanceHalf = new ParsedBlock(null, [.. first.Commands.Skip(1)]);
        return compound with { Blocks = [crossHalf, clearanceHalf, .. compound.Blocks.Skip(1)] };
    }

    /// <summary>
    /// The <see cref="BlockTriggerType.AfterRunwayCrossing"/> trigger for the blocks chained behind <paramref name="cross"/>, or
    /// null when it puts no crossing in the aircraft's future (<see cref="WillProduceRunwayCrossing"/>). Behind a pre-clearance on
    /// a moving <c>FOLLOWG</c> follower's route it waits for the follow to be done with every runway named
    /// (<see cref="BlockTrigger.FollowCrossingRunways"/>), so <c>CROSS 1L 1R; HOLD</c> holds once past 1R's bars, whatever the order.
    /// </summary>
    private static BlockTrigger? AfterCrossingTrigger(
        CrossRunwayCommand cross,
        AircraftState aircraft,
        Phase? phaseBeforeDispatch,
        bool hadPendingCrossingBeforeDispatch,
        DispatchContext ctx
    )
    {
        if (phaseBeforeDispatch is FollowingPhase follow)
        {
            return FollowerPreClearedRunways(cross, aircraft, follow) is { } runways
                ? new BlockTrigger { Type = BlockTriggerType.AfterRunwayCrossing, FollowCrossingRunways = runways }
                : null;
        }

        return WillProduceRunwayCrossing(cross, aircraft, phaseBeforeDispatch, hadPendingCrossingBeforeDispatch, ctx)
            ? new BlockTrigger { Type = BlockTriggerType.AfterRunwayCrossing }
            : null;
    }

    /// <summary>
    /// The runways <paramref name="cross"/> named when it pre-cleared them on the route of <paramref name="follow"/>, a
    /// <c>FOLLOWG</c> follower still following on it: the follow is the current phase and carries every one's crossing clearance.
    /// A CROSS carrying hold shorts counts as well: it is applied on the follow as one without is (the follower gate the CROSS
    /// handler shares, GroundCommandHandler.FollowerRouteFor), so <c>CROSS 28L HS 28R; HOLD</c> waits on 28L. Null otherwise: a CROSS
    /// naming a taxiway, or one the follow did not take.
    /// </summary>
    private static List<RunwayIdentifier>? FollowerPreClearedRunways(CrossRunwayCommand cross, AircraftState aircraft, FollowingPhase follow)
    {
        if (
            !ReferenceEquals(aircraft.Phases?.CurrentPhase, follow)
            || (cross.RunwayIds.Count == 0)
            || !cross.RunwayIds.All(static r => (r.Length > 0) && char.IsAsciiDigit(r[0]))
        )
        {
            return null;
        }

        List<RunwayIdentifier> named = [.. cross.RunwayIds.Select(RunwayIdentifier.Parse)];
        return named.TrueForAll(runway => follow.CrossingClearedRunways.Any(r => r.Overlaps(runway))) ? named : null;
    }

    /// <summary>
    /// Whether the aircraft's taxi route still has a cleared runway crossing ahead of its cursor.
    /// Delegates to <see cref="TaxiingPhase.HasPendingClearedRunwayCrossing"/> so the dispatcher and the
    /// phase agree on what counts as a crossing.
    /// </summary>
    private static bool HasPendingRunwayCrossing(AircraftState aircraft, DispatchContext ctx) =>
        TaxiingPhase.HasPendingClearedRunwayCrossing(aircraft.Ground.AssignedTaxiRoute, aircraft.Ground.Layout ?? ctx.GroundLayout);

    private static bool IsPatternEntryWithRunway(ParsedCommand cmd)
    {
        return cmd switch
        {
            EnterLeftDownwindCommand { RunwayId: not null } => true,
            EnterRightDownwindCommand { RunwayId: not null } => true,
            EnterLeftCrosswindCommand { RunwayId: not null } => true,
            EnterRightCrosswindCommand { RunwayId: not null } => true,
            EnterLeftBaseCommand { RunwayId: not null } => true,
            EnterRightBaseCommand { RunwayId: not null } => true,
            EnterFinalCommand { RunwayId: not null } => true,
            MakeLeftTrafficCommand { RunwayId: not null } => true,
            MakeRightTrafficCommand { RunwayId: not null } => true,
            _ => false,
        };
    }
}
