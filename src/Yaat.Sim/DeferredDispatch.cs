using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

/// <summary>
/// A parsed compound command whose execution is deferred by a WAIT timer.
/// Ticks independently of the phase system; when expired, the payload dispatches
/// fresh through <see cref="CommandDispatcher.DispatchCompound"/>.
/// </summary>
public sealed class DeferredDispatch
{
    private static readonly ILogger Log = SimLog.CreateLogger("DeferredDispatch");

    public double RemainingSeconds { get; set; }
    public double RemainingDistanceNm { get; set; }
    public bool IsDistanceBased { get; }

    /// <summary>
    /// What dispatches when the deferral fires: the payload it was made with, less what has been cut from it (<see cref="CutTo"/>).
    /// </summary>
    public CompoundCommand Payload { get; private set; }

    /// <summary>The payload the deferral was made with, which is what its <see cref="SourceText"/> parses to behind the gate.</summary>
    private readonly CompoundCommand _whole;

    /// <summary>
    /// What cuts have left of the payload its source text parses to, block by block; null while nothing has been cut.
    /// <see cref="Payload"/> is always built from it. Snapshot-serialized.
    /// </summary>
    public IReadOnlyList<KeptOfBlock>? KeptOfPayload { get; private set; }

    /// <summary>
    /// When non-null, this deferred dispatch is gated on a give-way condition:
    /// the payload dispatches only after the named aircraft has passed.
    /// </summary>
    public string? GiveWayTarget { get; init; }

    /// <summary>
    /// The block of the payload that applies when the deferral fires: the first after the leading contact and squawk blocks the dispatcher
    /// applies by themselves. Null when there is none.
    /// </summary>
    public ParsedBlock? ApplyingBlock => Payload.Blocks.Skip(CommandDispatcher.PeeledBlockCount(Payload, Payload.Blocks.Count)).FirstOrDefault();

    /// <summary>
    /// The aircraft this deferral makes the aircraft wait for now, each once. Behind another aircraft (<c>BEHIND</c>): that one. In the
    /// pilot's reaction delay: those the <see cref="ApplyingBlock"/> names, by its give-way condition, or by its <c>GIVEWAY</c> when it
    /// has no condition. Behind a <c>WAIT</c> or a distance: none until it fires.
    /// </summary>
    public IEnumerable<string> AircraftWaitedFor
    {
        get
        {
            if (GiveWayTarget is not null)
            {
                return [GiveWayTarget];
            }

            return IsReactionDelay ? WaitedForBy(ApplyingBlock) : [];
        }
    }

    private static IEnumerable<string> WaitedForBy(ParsedBlock? block)
    {
        if ((block is null) || block.Commands.Exists(command => command is WaitCommand or WaitDistanceCommand))
        {
            return [];
        }

        return block.Condition switch
        {
            GiveWayCondition behind => [behind.TargetCallsign],
            null => block.Commands.OfType<GiveWayCommand>().Select(giveWay => giveWay.TargetCallsign).Distinct(StringComparer.Ordinal),
            _ => [],
        };
    }

    /// <summary>
    /// Original canonical command text (including the WAIT prefix) that produced this dispatch, whole whatever has been cut from the
    /// payload. Used by snapshot serialization to re-derive the payload on restore.
    /// </summary>
    public string? SourceText { get; set; }

    /// <summary>
    /// True when this is an automatic pilot-reaction delay (the command-run delay) rather than a
    /// controller-authored WAIT/BEHIND. Reaction delays fire silently (no "[Deferred]" terminal line):
    /// the controller already saw the "complying in Ns" acknowledgement when the command was issued.
    /// </summary>
    public bool IsReactionDelay { get; init; }

    /// <summary>
    /// True when the deferral was created during a scenario-scripted (preset) dispatch rather
    /// than a live/replayed controller command. Propagated into the re-dispatch context so a
    /// preset WAIT/BEHIND payload firing on the ground does not falsely mark
    /// <see cref="AircraftState.HasMadeInitialContact"/>. Defaults false (live/controller origin).
    /// </summary>
    public bool IsScenarioScripted { get; init; }

    /// <summary>
    /// True when an AI controller's dispatch created the deferral (<see cref="DispatchContext.IsControllerAi"/>), propagated into
    /// the re-dispatch context so a waited or reaction-delayed AI <c>CT</c> still retunes the pilot. Defaults false.
    /// </summary>
    public bool IsControllerAi { get; init; }

    /// <summary>
    /// True on the reaction delay that marked its pilot as told to leave (<see cref="AircraftState.IsToldToLeave"/>): the student's
    /// contact it holds set <see cref="AircraftState.TunedPosition"/> to <see cref="TrackOwner.Elsewhere"/> at issue. A fire that
    /// retunes the pilot nowhere drops that mark. Snapshot-serialized.
    /// </summary>
    public bool MarkedToldToLeave { get; set; }

    /// <summary>
    /// The resolved facility hint of the dispatch that created this deferral (<see cref="DispatchContext.FacilityHint"/>:
    /// the issuing position's facility, else the student position's). Propagated into the re-dispatch context when the
    /// deferral fires, so a deferred <c>CT</c> resolves a callsign in the issuing facility. Defaults null, so an older
    /// snapshot and a preset/scripted deferral fall back to the student position's facility.
    /// </summary>
    public string? FacilityHint { get; init; }

    /// <summary>
    /// A reaction delay's pilot answers to the REPORT REACHING / LEAVING requests in its transmission's first block, one per
    /// report (by trigger and altitude), decided when the transmission was issued and read back, and obeyed when the delay
    /// fires (<see cref="DispatchContext.ReportPledges"/>); empty for any other deferral. Snapshot-serialized.
    /// </summary>
    public IReadOnlyList<ReportPledge> ReportPledges { get; init; } = [];

    /// <summary>
    /// A reaction delay's overtakes, in issue order: the commands issued during it that take axes from it. What one takes from the
    /// part that would apply at once is cut before the dispatch (<see cref="CommandDispatcher.CutOvertaken"/>), and what it
    /// takes from the blocks and deferrals the dispatch leaves pending goes once it has fired
    /// (<see cref="CommandDispatcher.ApplyOvertakes"/>). Empty for any other deferral. Snapshot-serialized.
    /// </summary>
    public List<Overtake> OvertakenBy { get; init; } = [];

    /// <summary>
    /// The position the payload acts as when it fires (<see cref="DispatchContext.ActingAs"/> when the deferral was
    /// created): resolved once from a scenario preset's leading <c>AS {tcp}</c>, or the issuer of a controller's typed line;
    /// null when there is no acting identity. Snapshot-serialized and restored as it was, never re-resolved.
    /// </summary>
    public TrackOwner? ActingAs { get; init; }

    /// <summary>
    /// The transmission the deferral was given in (<see cref="DispatchContext.GivenTransmissionId"/>), which its payload keeps
    /// when it fires under an id of its own. Null in an older snapshot. Snapshot-serialized.
    /// </summary>
    public int? GivenInTransmission { get; init; }

    /// <summary>
    /// Set by a <c>HOLD</c> given after this (<see cref="DispatchContext.GivenBeforeHold"/>) and never taken back: whatever HOLD
    /// stands when it fires is later still. Snapshot-serialized.
    /// </summary>
    public bool GivenBeforeHold { get; set; }

    /// <summary>
    /// A reaction delay's: the pilot request this command answered when it was accepted, reopened when the command is refused at the
    /// end of the delay (<see cref="PilotRequestTracker.ReopenRefused"/>). Null when it answered none, or another answer has come
    /// since. Snapshot-serialized.
    /// </summary>
    public ClosedPilotRequest? ClosedRequest { get; set; }

    /// <summary>
    /// A reaction delay's: the number of the AI controller's instruction it holds, which what becomes of it is reported under
    /// (<see cref="Simulation.SimulationEngine.NoteAiAccepted"/>); null for any other deferral. Never snapshotted: after a restore the
    /// AI's memory starts afresh and waits for no earlier number.
    /// </summary>
    public long? AiInstructionNumber { get; set; }

    public DeferredDispatch(double seconds, CompoundCommand payload)
    {
        RemainingSeconds = seconds;
        Payload = _whole = payload;
    }

    public DeferredDispatch(CompoundCommand payload, double distanceNm)
    {
        IsDistanceBased = true;
        RemainingDistanceNm = distanceNm;
        Payload = _whole = payload;
    }

    public DeferredDispatch(CompoundCommand payload, string giveWayTarget)
    {
        GiveWayTarget = giveWayTarget;
        Payload = _whole = payload;
    }

    /// <summary>
    /// Leaves of each block of the payload the commands at <paramref name="kept"/>, null for a block that goes. The condition of one
    /// that goes passes to the block behind it that stays, unless that has its own.
    /// </summary>
    internal void CutTo(IReadOnlyList<IReadOnlyList<int>?> kept)
    {
        var narrowed = new List<KeptOfBlock>();
        int next = 0;
        foreach (KeptOfBlock block in KeptOfPayload ?? [.. _whole.Blocks.Select(KeptOfBlock.All)])
        {
            narrowed.Add((block.Indices is { } indices) ? block with { Indices = kept[next++]?.Select(i => indices[i]).ToList() } : block);
        }

        Keep(narrowed);
    }

    /// <summary>
    /// This deferral with <paramref name="payload"/>, which <paramref name="sourceText"/> parses to behind its gate, in place of its own.
    /// </summary>
    internal DeferredDispatch WithPayload(CompoundCommand payload, string sourceText)
    {
        DeferredDispatch renewed = FromSnapshot(ToSnapshot(), payload);
        renewed.SourceText = sourceText;
        return renewed;
    }

    private void Keep(IReadOnlyList<KeptOfBlock> kept)
    {
        KeptOfPayload = kept;
        Payload = new CompoundCommand(KeptOfBlock.Of(_whole.Blocks, kept)) { SourceText = _whole.SourceText };
    }

    public DeferredDispatchDto ToSnapshot() =>
        new()
        {
            RemainingSeconds = RemainingSeconds,
            RemainingDistanceNm = RemainingDistanceNm,
            IsDistanceBased = IsDistanceBased,
            GiveWayTarget = GiveWayTarget,
            SourceText = SourceText,
            IsReactionDelay = IsReactionDelay,
            IsScenarioScripted = IsScenarioScripted,
            IsControllerAi = IsControllerAi,
            MarkedToldToLeave = MarkedToldToLeave,
            FacilityHint = FacilityHint,
            ReportPledges = (ReportPledges.Count > 0) ? [.. ReportPledges.Select(pledge => pledge.ToSnapshot())] : null,
            OvertakenBy = (OvertakenBy.Count > 0) ? [.. OvertakenBy.Select(overtake => overtake.ToSnapshot())] : null,
            ActingAs = ActingAs?.ToSnapshot(),
            GivenInTransmission = GivenInTransmission,
            GivenBeforeHold = GivenBeforeHold,
            KeptOfPayload = (KeptOfPayload is { } kept) ? [.. kept.Select(block => block.ToSnapshot())] : null,
            ClosedRequest = ClosedRequest?.ToSnapshot(),
        };

    /// <summary>The restored deferral of <paramref name="dto"/>, as <see cref="RestoredFor"/>, for a caller that holds no aircraft.</summary>
    public static DeferredDispatch? FromSnapshot(DeferredDispatchDto dto, string? aircraftRoute, FixResolutionContext ctx) =>
        Restored(dto, aircraftRoute, ctx, "a deferral with no aircraft");

    /// <summary>
    /// The restored deferral of <paramref name="aircraft"/>, its payload parsed from the source text again and cut as it was. Null
    /// when the text no longer parses or nothing is left of it.
    /// </summary>
    internal static DeferredDispatch? RestoredFor(AircraftState aircraft, DeferredDispatchDto dto) =>
        Restored(dto, aircraft.FlightPlan.Route, FixResolutionContext.From(aircraft.FlightPlan), aircraft.Callsign);

    private static DeferredDispatch? Restored(DeferredDispatchDto dto, string? aircraftRoute, FixResolutionContext ctx, string callsign)
    {
        if (PayloadOf(dto, aircraftRoute, ctx) is not { } payload)
        {
            return null;
        }

        DeferredDispatch restored = FromSnapshot(dto, payload);
        if (dto.KeptOfPayload is { } keptDto)
        {
            List<KeptOfBlock> kept = [.. keptDto.Select(KeptOfBlock.FromSnapshot)];
            if (KeptOfBlock.AreMadeFor(kept, payload.Blocks))
            {
                restored.Keep(kept);
            }
            else
            {
                Log.WhatWasCutNoLongerFits(callsign, dto.SourceText);
                restored.CutTo(KeptOfBlock.WithoutOnTheGo(payload.Blocks));
            }
        }

        return (restored.Payload.Blocks.Count > 0) ? restored : null;
    }

    /// <summary>What the source text of <paramref name="dto"/> parses to behind its gate; null when it no longer parses.</summary>
    private static CompoundCommand? PayloadOf(DeferredDispatchDto dto, string? aircraftRoute, FixResolutionContext ctx)
    {
        if (dto.SourceText is null)
        {
            return null;
        }

        // Re-parse with the aircraft's filed route so a route-relative DCT/ADCT/TLDCT payload resolves to the same
        // fixes it did live (the aviation arm parses with the route via ActionArms.Aviation). Without it the payload
        // resolves to only the typed fix, flipping ApplyDirectTo's single-fix TryPreserveProcedure branch on fire and
        // diverging a rewind/reconstruction from the live session. Mirrors RehydrateRestoredBlock and
        // ResolveTrackCommandsForBlock, which also reparse with the route. The aircraft's airports resolve a payload fix
        // that is only a CIFP terminal waypoint of its destination or departure, as the live parse did. A flown-route alias the
        // payload still holds is kept, to be picked when it fires.
        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound(
            dto.SourceText,
            aircraftRoute,
            ctx: ctx with
            {
                AcceptsFlownAliases = true,
            }
        );
        if (!parseResult.IsSuccess)
        {
            return null;
        }

        // SourceText is the whole original command, gate included ("WAIT 120 RWY 18L TAXI N B"), so the re-parsed
        // compound must have that gate stripped exactly the way the dispatch path stripped it. Without this the
        // restored payload re-enters the deferral path when it fires — a WAIT restarts its full countdown, and a
        // BEHIND whose target has since been deleted is rejected and its clearance discarded. Reaction delays store
        // the whole command as their payload and carry no gate, so they are left intact.
        CompoundCommand compound = parseResult.Value!;
        if (dto.IsReactionDelay || (CommandDispatcher.StripDeferralGateBlocks(compound) is not { } payloadBlocks))
        {
            return compound;
        }

        // Mirror the dispatch path's SourceText handling: the give-way payload carries the original text, the
        // WAIT payload does not.
        return new CompoundCommand(payloadBlocks) { SourceText = dto.GiveWayTarget is not null ? dto.SourceText : null };
    }

    private static DeferredDispatch FromSnapshot(DeferredDispatchDto dto, CompoundCommand payload)
    {
        TrackOwner? actingAs = (dto.ActingAs is { } owner) ? TrackOwner.FromSnapshot(owner) : null;
        if (dto.GiveWayTarget is not null)
        {
            return new DeferredDispatch(payload, dto.GiveWayTarget)
            {
                SourceText = dto.SourceText,
                IsScenarioScripted = dto.IsScenarioScripted,
                IsControllerAi = dto.IsControllerAi,
                FacilityHint = dto.FacilityHint,
                ActingAs = actingAs,
                GivenInTransmission = dto.GivenInTransmission,
                GivenBeforeHold = dto.GivenBeforeHold,
            };
        }

        if (dto.IsDistanceBased)
        {
            return new DeferredDispatch(payload, dto.RemainingDistanceNm)
            {
                SourceText = dto.SourceText,
                IsScenarioScripted = dto.IsScenarioScripted,
                IsControllerAi = dto.IsControllerAi,
                FacilityHint = dto.FacilityHint,
                ActingAs = actingAs,
                GivenInTransmission = dto.GivenInTransmission,
                GivenBeforeHold = dto.GivenBeforeHold,
            };
        }

        return new DeferredDispatch(dto.RemainingSeconds, payload)
        {
            SourceText = dto.SourceText,
            IsReactionDelay = dto.IsReactionDelay,
            IsScenarioScripted = dto.IsScenarioScripted,
            IsControllerAi = dto.IsControllerAi,
            MarkedToldToLeave = dto.MarkedToldToLeave,
            FacilityHint = dto.FacilityHint,
            ReportPledges = ReportPledge.FromSnapshots(dto.ReportPledges),
            OvertakenBy = [.. (dto.OvertakenBy ?? []).Select(Overtake.FromSnapshot)],
            ActingAs = actingAs,
            GivenInTransmission = dto.GivenInTransmission,
            GivenBeforeHold = dto.GivenBeforeHold,
            ClosedRequest = (dto.ClosedRequest is { } closed) ? ClosedPilotRequest.FromSnapshot(closed) : null,
        };
    }
}

/// <summary>
/// What cuts have left of one block of a deferral's payload as its source text parses: <paramref name="Indices"/> of the commands
/// that stay, null for a block that went. <paramref name="CommandCount"/> is how many commands the block had when this was made.
/// </summary>
public sealed record KeptOfBlock(int CommandCount, IReadOnlyList<int>? Indices)
{
    /// <summary>All of <paramref name="block"/>.</summary>
    internal static KeptOfBlock All(ParsedBlock block) => new(block.Commands.Count, [.. Enumerable.Range(0, block.Commands.Count)]);

    /// <summary>
    /// What <paramref name="kept"/> leaves of <paramref name="blocks"/>. The condition of a block that went passes to the next one that
    /// stays, unless that has its own.
    /// </summary>
    internal static List<ParsedBlock> Of(IReadOnlyList<ParsedBlock> blocks, IReadOnlyList<KeptOfBlock> kept)
    {
        var left = new List<ParsedBlock>();
        BlockCondition? passedOn = null;
        for (int i = 0; i < blocks.Count; i++)
        {
            ParsedBlock block = blocks[i];
            BlockCondition? condition = block.Condition ?? passedOn;
            if (kept[i].Indices is not { } indices)
            {
                passedOn = condition;
                continue;
            }

            left.Add(new ParsedBlock(condition, [.. indices.Select(c => block.Commands[c])]));
            passedOn = null;
        }

        return left;
    }

    /// <summary>Whether <paramref name="kept"/> was made for blocks of the counts <paramref name="blocks"/> have.</summary>
    internal static bool AreMadeFor(IReadOnlyList<KeptOfBlock> kept, IReadOnlyList<ParsedBlock> blocks) =>
        kept.Select(block => block.CommandCount).SequenceEqual(blocks.Select(block => block.Commands.Count));

    /// <summary>
    /// What stays of <paramref name="blocks"/> without the first on-the-go one and all that follows it; nothing when none of them is
    /// one, since it cannot be told what to leave out.
    /// </summary>
    internal static List<IReadOnlyList<int>?> WithoutOnTheGo(IReadOnlyList<ParsedBlock> blocks)
    {
        int ahead = blocks.TakeWhile(block => block.Condition is not OnTheGoCondition).Count();
        return [.. blocks.Select((block, i) => ((i < ahead) && (ahead < blocks.Count)) ? All(block).Indices : null)];
    }

    public KeptOfBlockDto ToSnapshot() => new() { CommandCount = CommandCount, Indices = (Indices is null) ? null : [.. Indices] };

    public static KeptOfBlock FromSnapshot(KeptOfBlockDto dto) => new(dto.CommandCount, dto.Indices);
}

internal static partial class DeferredDispatchLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: what was cut from a deferred transmission does not fit its text, its on-the-go instructions are dropped: {SourceText}"
    )]
    internal static partial void WhatWasCutNoLongerFits(this ILogger logger, string callsign, string? sourceText);
}
