using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Commands;

/// <summary>
/// Which commands may participate in a `;`/`,` compound. Shared by the server's dispatch routing
/// (`RoomEngine`) and the client's pre-send validation (`MainViewModel`) so the two cannot drift —
/// a chained non-compoundable command must be rejected with the same verdict on both sides.
/// </summary>
public static class CompoundPolicy
{
    private static readonly ILogger Log = SimLog.CreateLogger("CompoundPolicy");

    /// <summary>
    /// True for a command whose arm in the action router's table is not the aviation arm (sim-control, flight-plan,
    /// spawn, room-wide/global ops) and has no aviation-path chain semantics — e.g. "HO 3G; PAUSE"
    /// must not pause the sim, and a queued PAUSE block would no-op at fire time. A compound
    /// containing one of these is refused with an error naming the verb (<see cref="FindRefusedInChain"/>), except a room-wide
    /// squawk (<see cref="IsChainableGlobal"/>), which rides a chain through the engine's scripted route. Deliberately
    /// NOT in this set: <see cref="DeleteCommand"/> ("CROSS 28R; DEL", issue #311, via
    /// CommandBlock.HasDeleteCommand) and <see cref="ChangeDestinationCommand"/> ("AT 5000 APT OAK")
    /// — both dispatch correctly through the command queue.
    /// </summary>
    public static bool IsNonCompoundable(ParsedCommand cmd) =>
        cmd
            // The live-traffic hand-off verbs. ASSUME is answered by the dispatcher before its shadow gate and only in
            // the lone form; UNASSUME has a router arm of its own. Chained, either one would be taken by the gate (which
            // assumes a shadow for any command) and then dropped for want of an arm — refuse the line instead.
            is AssumeCommand
                or UnassumeCommand
                or ShowQueuedCommand
                or CreateFlightPlanCommand
                or CreateAbbreviatedFlightPlanCommand
                or SetRemarksCommand
                or NoteCommand
                or DeleteQueuedCommand
                or SpawnNowCommand
                or SpawnDelayCommand
                or SetActivePositionCommand
                or AcceptAllHandoffsCommand
                or InitiateHandoffAllCommand
                or SquawkAllCommand
                or SquawkNormalAllCommand
                or SquawkStandbyAllCommand
                or TaxiAllCommand
                or HoldForReleaseCommand
                or DisarmHoldForReleaseCommand
                or ActiveRunwaysCommand
                or ReleaseDepartureCommand
                or CfrDepartureCommand
                or TimerCommand
                or FlagCommand
                or TdlsOpsConfigCommand
                or ConsolidateCommand
                or DeconsolidateCommand
                or PauseCommand
                or UnpauseCommand
                or SimRateCommand
                or AsdexEnableAllAlertsCommand
                or AddAircraftCommand
                or GhostTrackCommand
                // The global coordination command (RDAUTO): it acts on the position's list membership, not on an
                // aircraft, so it cannot ride an aircraft compound.
                or CoordinationAutoAckCommand;

    /// <summary>
    /// True for a command that edits only the flight plan (DA / FP / VP / REMARKS). A typed one runs through the action
    /// router's flight-plan arm and a preset's through the engine's scripted route, both the same Sim body, so it never
    /// touches a phase or the command queue; the dispatcher refuses it outright so no path can turn a flight-plan edit into a
    /// manoeuvre.
    /// </summary>
    public static bool IsFlightPlanCommand(ParsedCommand cmd) =>
        cmd is CreateFlightPlanCommand or CreateAbbreviatedFlightPlanCommand or SetRemarksCommand;

    /// <summary>
    /// True for a command a scenario preset or a deferred payload runs through its action-router arm body (the engine's
    /// scripted route): a flight-plan edit (<see cref="IsFlightPlanCommand"/>) or a room-wide squawk (SQALL / SNALL / SSALL).
    /// None has an aircraft arm: <see cref="CommandDispatcher.DispatchCompound"/> refuses each, save a room-wide squawk a chain
    /// carries, which its block applies through <see cref="DispatchContext.ScriptedArm"/>.
    /// </summary>
    public static bool IsScriptedArmCommand(ParsedCommand cmd) => IsFlightPlanCommand(cmd) || IsChainableGlobal(cmd);

    /// <summary>
    /// True for a global verb a chain may carry, typed or scripted: the room-wide squawks (SQALL / SNALL / SSALL). Each runs when
    /// its block runs, at once for the first block and at its gate for a later one, through the engine's scripted route
    /// (<see cref="DispatchContext.ScriptedArm"/>).
    /// </summary>
    public static bool IsChainableGlobal(ParsedCommand cmd) => cmd is SquawkAllCommand or SquawkNormalAllCommand or SquawkStandbyAllCommand;

    /// <summary>
    /// True for a command a chain refuses, naming it ("<c>{verb} cannot be part of a chained command</c>"): every
    /// <see cref="IsNonCompoundable"/> verb but the <see cref="IsChainableGlobal"/> ones, which <see cref="FindRefusedInChain"/>
    /// refuses only beside a scoped special.
    /// </summary>
    public static bool IsRefusedInChain(ParsedCommand cmd) => IsNonCompoundable(cmd) && !IsChainableGlobal(cmd);

    /// <summary>
    /// The first command a chain refuses, or null: an <see cref="IsRefusedInChain"/> verb, or a room-wide squawk
    /// (<see cref="IsChainableGlobal"/>) on a line that also carries a scoped special (<see cref="IsScopedSpecial"/>), which the
    /// router would split into units that never reach the engine's scripted route. The one verdict the router's chain check, the
    /// dispatcher's and the client's pre-send check read.
    /// </summary>
    public static ParsedCommand? FindRefusedInChain(IReadOnlyCollection<ParsedCommand> commands)
    {
        bool besideScopedSpecial = commands.Any(IsScopedSpecial);
        return commands.FirstOrDefault(cmd => IsRefusedInChain(cmd) || (besideScopedSpecial && IsChainableGlobal(cmd)));
    }

    /// <summary>
    /// True for a command the pilot must hear to act on: every instruction whose registry definition produces a pilot
    /// "unable" (<see cref="CommandDefinition.ProducesPilotUnable"/>), plus the radio instructions that never answer
    /// "unable" (<see cref="IsHeardWithoutAnUnable"/>). Never one of <see cref="IsNeverARadioInstruction"/>.
    /// </summary>
    public static bool IsRadioInstruction(ParsedCommand cmd)
    {
        if (IsNeverARadioInstruction(cmd))
        {
            return false;
        }

        return IsHeardWithoutAnUnable(cmd) || (CommandRegistry.Get(CommandDescriber.ToCanonicalType(cmd))?.ProducesPilotUnable == true);
    }

    /// <summary>
    /// The commands that are not radio instructions: a command the parser could not resolve (the dispatcher answers it
    /// with its own error), the verbatim <c>SAY</c> broadcast (the instructor scripting a pilot line),
    /// <c>AGAIN</c>/<c>AGAINU</c>/<c>STBYU</c> (the pilot-repeat path answers an away pilot itself), <c>ASSUME</c>, <c>SHOWAT</c>, a
    /// destination change (<c>APT</c>, a flight-plan edit), and every track or flight-plan entry.
    /// </summary>
    private static bool IsNeverARadioInstruction(ParsedCommand cmd) =>
        (
            cmd
            is UnsupportedCommand
                or SayCommand
                or SayAgainCommand
                or SayAgainUnaddressedCommand
                or SayStandByUnaddressedCommand
                or AssumeCommand
                or ShowQueuedCommand
                or ChangeDestinationCommand
        )
        || TrackEngine.IsTrackCommand(cmd)
        || IsFlightPlanCommand(cmd);

    /// <summary>
    /// The radio instructions whose registry definition produces no pilot "unable": a contact or frequency change
    /// (<c>CT</c>, <c>FCA</c>), <c>ROGER</c>/<c>STBY</c>, the Class B clearance, the transponder instructions, the
    /// <c>SAY*</c> queries, the traffic, field, safety and wake advisories (<c>RTIS</c>, <c>RFIS</c>, <c>SAFAL</c>,
    /// <c>CWT</c>) and the IFR cancellation (<c>CIFR</c>).
    /// </summary>
    private static bool IsHeardWithoutAnUnable(ParsedCommand cmd) => IsTransferOrTransponder(cmd) || IsQueryOrAdvisory(cmd);

    private static bool IsTransferOrTransponder(ParsedCommand cmd) =>
        cmd
            is ContactCommand
                or MonitorCommand
                or FrequencyChangeApprovedCommand
                or AcknowledgePilotContactCommand
                or ClearedBravoAirspaceCommand
                or RemainOutsideBravoCommand
                or CancelIfrCommand
                or SquawkCommand
                or SquawkVfrCommand
                or SquawkNormalCommand
                or SquawkStandbyCommand
                or IdentCommand
                or RandomSquawkCommand;

    private static bool IsQueryOrAdvisory(ParsedCommand cmd) =>
        cmd
            is SaySpeedCommand
                or SayMachCommand
                or SayExpectedApproachCommand
                or SayAltitudeCommand
                or SayHeadingCommand
                or SayPositionCommand
                or SayExitFixEstimateCommand
                or ReportFieldInSightCommand
                or ReportFieldAdvisoryCommand
                or ReportTrafficInSightCommand
                or ReportTrafficAdvisoryCommand
                or ReportTrafficRelativeCommand
                or ReportTrafficPatternCommand
                or ReportTrafficLandmarkCommand
                or SafetyAlertCommand
                or WakeAdvisoryCommand;

    /// <summary>
    /// Returns the first command a chain refuses (<see cref="FindRefusedInChain"/>) in a genuinely multi-command compound, or a
    /// FLAG standing behind a condition, which refuses the line the same way; null otherwise.
    /// A line the single-command parser accepts whole is not a chain — a free-text command
    /// (NOTE/RMK/...) legitimately swallows ';' into its text, and the server's single-command
    /// router handles it as that one command even when the tail would also parse (e.g.
    /// "NOTE ...; expect delay"). Shared by the server's dispatch routing and the client's
    /// pre-send validation so the verdicts cannot drift.
    /// </summary>
    /// <param name="command">The typed line.</param>
    /// <param name="ctx">The target aircraft's airports, so a fix that is only a CIFP terminal waypoint of them parses as it
    /// does at dispatch; <see cref="FixResolutionContext.None"/> for no aircraft.</param>
    public static ParsedCommand? FindNonCompoundableInChain(string command, FixResolutionContext ctx = default)
    {
        ParsedCommand? chained = TryParseGenuineCompound(command, ctx, out CompoundCommand? compound)
            ? FindRefusedInChain([.. compound.Blocks.SelectMany(b => b.Commands)])
            : null;
        return chained ?? FindFlagBehindACondition(command, ctx);
    }

    /// <summary>
    /// The FLAG a condition holds (<c>AT SUNOL FLAG slow</c>), or null. A flag is raised when it is sent, so one queued for later
    /// would be dropped. A line that is itself a flag is none, whatever its note reads like.
    /// </summary>
    private static FlagCommand? FindFlagBehindACondition(string command, FixResolutionContext ctx)
    {
        if (CommandParser.Parse(command, ctx: ctx).Value is FlagCommand)
        {
            return null;
        }

        CompoundCommand? compound = CommandParser.ParseCompound(command, ctx: ctx).Value;
        return compound?.Blocks.Where(b => b.Condition is not null).SelectMany(b => b.Commands).OfType<FlagCommand>().FirstOrDefault();
    }

    /// <summary>
    /// Parses a line as a genuinely multi-command compound. False — with no compound — when the line parses whole as a
    /// free-text command (<see cref="IsFreeTextCommand"/>: NOTE/RMK and the coordination messages legitimately swallow
    /// a <c>;</c> into their text, and the server's single-command router handles the line as that one command), when
    /// the line does not parse as a compound at all, or when the compound turns out to hold a single command.
    /// <para>
    /// Any other successful whole-line parse still falls through to the walk, because a scoped special whose argument
    /// arm takes any tail (<c>HO</c>, <c>ACCEPT</c>, the scratchpads) parses <c>HO 3G; PAUSE</c> as a handoff to the
    /// TCP <c>"3G; PAUSE"</c> — a parse that succeeds while silently eating the chain. So does a bare verb followed by
    /// a spaced separator, which comes back as an <see cref="UnsupportedCommand"/> holding the rest of the line.
    /// </para>
    /// <para>
    /// A free-text coordination message ends the chain the way it ends a split: everything from the message's start
    /// to the end of the line is message content, so only the head typed before it is parsed. <c>FH 090; RDTXT /1
    /// HOLD, PAUSE</c> is a heading plus a message whose text happens to end in "PAUSE", not a chained PAUSE, and the
    /// head alone decides the verdict. The head needs only one command — the message is the second.
    /// </para>
    /// </summary>
    private static bool TryParseGenuineCompound(string command, FixResolutionContext ctx, [NotNullWhen(true)] out CompoundCommand? compound)
    {
        compound = null;

        ParseResult<ParsedCommand> single = CommandParser.Parse(command, ctx: ctx);
        if ((single.IsSuccess) && (single.Value is not null) && IsFreeTextCommand(single.Value))
        {
            return false;
        }

        if (TryWalkUnits(command, ctx, out _, out FreeTextTail freeText) && freeText.Exists)
        {
            string head = freeText.Normalized[..freeText.NormalizedStart].TrimEnd(' ', '\t', ';', ',');
            if (head.Length == 0)
            {
                return false;
            }

            return TryParseCompoundOfAtLeast(head, 1, ctx, out compound);
        }

        return TryParseCompoundOfAtLeast(command, 2, ctx, out compound);
    }

    /// <summary>
    /// The compound <paramref name="text"/> parses as, when it carries at least <paramref name="minCommands"/> commands.
    /// </summary>
    private static bool TryParseCompoundOfAtLeast(
        string text,
        int minCommands,
        FixResolutionContext ctx,
        [NotNullWhen(true)] out CompoundCommand? compound
    )
    {
        compound = null;

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text, ctx: ctx);
        if ((!parsed.IsSuccess) || (parsed.Value is null) || (parsed.Value.Blocks.Sum(b => b.Commands.Count) < minCommands))
        {
            return false;
        }

        compound = parsed.Value;
        return true;
    }

    /// <summary>
    /// The immediate turn in a parallel block that also carries a takeoff clearance (CTO, CTOPP or GO), or null.
    /// `CTO, R270` is a mis-spelling of the departure modifier `CTO MR270`: applied as typed, the clearance rolls
    /// the aircraft and the turn is rejected on the ground (or, before the guard, wedged it). The sequential form
    /// `CTO; R270` is deliberate — the turn queues until airborne — and is not matched.
    /// </summary>
    private static ParsedCommand? FindTakeoffPairedWithImmediateTurn(CompoundCommand compound)
    {
        foreach (ParsedBlock block in compound.Blocks)
        {
            if (!block.Commands.Any(IsTakeoffClearance))
            {
                continue;
            }

            ParsedCommand? turn = block.Commands.FirstOrDefault(IsImmediateTurn);
            if (turn is not null)
            {
                return turn;
            }
        }

        return null;
    }

    /// <summary>
    /// The text form the enforcement sites (the server's routing, the client's pre-send validation) call: they hold
    /// the typed line, not a parsed compound.
    /// </summary>
    public static ParsedCommand? FindTakeoffPairedWithImmediateTurn(string command, FixResolutionContext ctx = default) =>
        TryParseGenuineCompound(command, ctx, out CompoundCommand? compound) ? FindTakeoffPairedWithImmediateTurn(compound) : null;

    /// <summary>The single wording of the paired-turn refusal, so the server and the client cannot drift.</summary>
    public static string TakeoffPairedWithImmediateTurnMessage(ParsedCommand turn) =>
        $"{CommandDescriber.DescribeCommand(turn)} cannot be paired with a takeoff clearance — {DepartureTurnHint(TurnDegrees(turn))}";

    /// <summary>
    /// The departure form to reach for instead of an immediate turn on the ground. There is a CTO modifier for a
    /// 270 (<c>CTO MR270</c> / <c>CTO ML270</c>) but none for a 360: a bare <c>CTO 360</c> is the fly-heading-360
    /// departure and the MR/ML modifiers cap at 359, so a 360 can only be flown once the aircraft is airborne.
    /// </summary>
    internal static string DepartureTurnHint(int degrees) =>
        degrees == 360
            ? "there is no 360 departure form — clear for takeoff, then issue R360/L360 once airborne"
            : "for a 270° departure use CTO MR270 or CTO ML270";

    /// <summary>A takeoff clearance: bare CTO, the present-position form (CTOPP), and the takeoff-roll release (GO).</summary>
    private static bool IsTakeoffClearance(ParsedCommand cmd) => cmd is ClearedForTakeoffCommand or ClearedTakeoffPresentCommand or GoCommand;

    /// <summary>A 270/360 turn verb: dispatched, it installs a MakeTurnPhase at once rather than queueing.</summary>
    private static bool IsImmediateTurn(ParsedCommand cmd) =>
        cmd is MakeLeft270Command or MakeRight270Command or MakeLeft360Command or MakeRight360Command;

    /// <summary>How far an immediate turn verb turns — the discriminator for the departure-form hint.</summary>
    private static int TurnDegrees(ParsedCommand turn) => turn is MakeLeft360Command or MakeRight360Command ? 360 : 270;

    /// <summary>
    /// A per-aircraft immediate STARS op that bypasses <see cref="CommandDispatcher"/> (track, coordination, strip,
    /// TDLS) — the commands a single-command router would swallow a <c>;</c>/<c>,</c> tail into.
    /// </summary>
    public static bool IsScopedSpecial(ParsedCommand cmd) =>
        TrackEngine.IsTrackCommand(cmd)
        || TrackEngine.IsCoordinationCommand(cmd)
        || TrackEngine.IsStripCommand(cmd)
        || TrackEngine.IsTdlsCommand(cmd);

    /// <summary>
    /// True for a scoped special whose argument is a free-text message that runs to the end of the line: the
    /// coordination message verbs (<c>RDTXT</c>, and <c>RDH &lt;list&gt; &lt;text&gt;</c>). A <c>,</c> or <c>;</c>
    /// the instructor typed inside such a message is message content, so the walk stops there and the message keeps
    /// the rest of the line — mirroring the <c>NOTE …; …</c> rule in <see cref="TryParseGenuineCompound"/>.
    /// Deliberately NOT free text: the scratchpad verbs (a STARS scratchpad is 3–4 alphanumerics, so a separator
    /// after one is never message text — <c>SP1 ABC, HO 3G</c> stays a chain), <see cref="StripAnnotateCommand"/>
    /// (the pinned chain contracts <c>AN 1 X, AN 2 Y</c> and <c>AN 1 X; SQVFR</c>), and the half-strip verbs (the
    /// pinned recording rewrite <c>HSA HSTRIP_x a; AN 3 RV</c>). A hold-release with no message (<c>RDH</c>,
    /// <c>RDH 1</c>) carries no text and is not free text.
    /// </summary>
    private static bool IsFreeTextSpecial(ParsedCommand cmd) => cmd is CoordinationModifyCommand or CoordinationHoldCommand { Text: not null };

    /// <summary>
    /// True for a command whose argument is free text running to the end of the line, so every <c>;</c>/<c>,</c> after
    /// its verb is content and the line is one command however much of it would also parse: the instructor notes
    /// (<c>NOTE</c>, <c>RMK</c>, <c>FLAG</c>) and the coordination messages (<see cref="IsFreeTextSpecial"/>). Every other whole-line
    /// parse is only a parse — the walk decides whether the line is a chain.
    /// </summary>
    private static bool IsFreeTextCommand(ParsedCommand cmd) => (cmd is NoteCommand or SetRemarksCommand or FlagCommand) || IsFreeTextSpecial(cmd);

    /// <summary>
    /// True when <paramref name="text"/> parses whole as one free-text special — i.e. the single-command parser owns
    /// every separator after its verb as message text. Asked of one walked piece, never of the whole line: a message
    /// can start after a <c>,</c> as easily as after a <c>;</c>.
    /// </summary>
    private static bool IsFreeTextLine(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        return (parsed.IsSuccess) && (parsed.Value is not null) && IsFreeTextSpecial(parsed.Value);
    }

    /// <summary>
    /// The splitter's bail set: every <see cref="IsNonCompoundable"/> verb plus <c>DEL</c> and <c>APT</c>, which DO have aviation-path chain
    /// semantics (<c>CROSS 28R; DEL</c>, <c>AT 5000 APT OAK</c>) and must reach the dispatcher whole — never be
    /// special-split, never be rejected.
    /// </summary>
    public static bool IsSplitterBail(ParsedCommand cmd) => IsNonCompoundable(cmd) || cmd is DeleteCommand or ChangeDestinationCommand;

    /// <summary>
    /// Detects a multi-command compound (via <c>;</c>/<c>,</c>) that includes a track/coordination/strip/TDLS command
    /// and produces its ordered dispatch units. Returns false — leaving the caller on the single-command path — for a
    /// single command, an aviation-only compound (dispatched whole so its triggers survive), or any compound
    /// containing a bail-set command. A block containing a scoped special is split on <c>,</c> into single commands
    /// so each dispatches alone; an aviation-only block is kept whole.
    /// <para>
    /// Also false when the split gives back the input unchanged. A condition-prefixed scoped special
    /// (<c>WAIT 1 AN 1 ✓</c>, <c>AT FIX HO 3G</c>) has no separator at all: the scheme expander turns the one block
    /// into two commands, which passes the multi-command check, but it is one dispatch unit and splitting it on
    /// <c>,</c> yields the whole input back. The caller re-routes each unit, so returning true there is an infinite
    /// recursion — the aviation arm must take it instead, queueing the strip verb behind the condition. That same
    /// guard declines a line that is nothing but a free-text message (<c>RDTXT /1 HOLD, GO</c>).
    /// </para>
    /// <para>
    /// A free-text message (<see cref="IsFreeTextSpecial"/>) ends the walk wherever it starts — after a <c>;</c> or
    /// after a <c>,</c> — and becomes one unit holding the rest of the line, because everything past its verb is
    /// message content. Its words are never parsed: scanning them for scoped specials or bail verbs is what made
    /// <c>HO 3G; RDTXT /1 HOLD, DEL</c> look like a chained delete.
    /// </para>
    /// </summary>
    public static bool TrySplitSpecialCompound(string command, out List<CompoundUnit> units, FixResolutionContext ctx = default)
    {
        units = [];

        if (IsHeldByLeadingWait(command, ctx))
        {
            return false;
        }

        if (!TryWalkUnits(command, ctx, out List<CompoundUnit>? walked, out FreeTextTail freeText))
        {
            return false;
        }

        if ((walked.Count == 1) && string.Equals(walked[0].Text.Trim(), command.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        int freeTextUnits = freeText.Exists ? 1 : 0;
        if (
            (!TryParseUnitCommands(walked, walked.Count - freeTextUnits, ctx, out List<ParsedCommand>? commands))
            || (!IsSplittableChain(commands, freeTextUnits))
        )
        {
            return false;
        }

        units = walked;
        return true;
    }

    /// <summary>
    /// Whether the dispatcher would defer the whole line behind its leading <c>WAIT</c>/<c>WAITD</c>
    /// (<see cref="CommandDispatcher.DefersBehindLeadingWait"/>): such a line is one unit, so a scoped special after the
    /// <c>;</c> fires when the wait ends instead of at once. A held payload the deferral cannot fire as typed keeps the
    /// split: any TDLS verb (no fire route exists for one), a coordination verb mixed with any other command (the
    /// dispatcher has no arm for it), a free-text message (the dispatcher would parse its words as commands), or a track
    /// verb that needs the issuer's identity outside one unconditional all-track block (<see cref="LosesTheIssuer"/>).
    /// </summary>
    private static bool IsHeldByLeadingWait(string command, FixResolutionContext ctx)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(CommandSchemeParser.NormalizeSeparatorAliases(command), ctx: ctx);
        if ((!parsed.IsSuccess) || (parsed.Value is not { } compound) || (!CommandDispatcher.DefersBehindLeadingWait(compound)))
        {
            return false;
        }

        if (CommandDispatcher.StripDeferralGateBlocks(compound) is not { } payload)
        {
            return false;
        }

        List<ParsedCommand> held = [.. payload.SelectMany(b => b.Commands)];
        if (held.Any(IsFreeTextSpecial) || held.Any(TrackEngine.IsTdlsCommand) || LosesTheIssuer(payload, held))
        {
            return false;
        }

        return (held.Count == 1) || (!held.Any(TrackEngine.IsCoordinationCommand));
    }

    /// <summary>
    /// Whether a held payload would fire a track verb that needs the issuer's identity (a bare <c>TRACK</c>) without it:
    /// only the all-track fire route, taken by one unconditional block of track verbs, reads the deferral's identity.
    /// </summary>
    private static bool LosesTheIssuer(List<ParsedBlock> payload, List<ParsedCommand> held)
    {
        bool allTrackBlock = (payload.Count == 1) && (payload[0].Condition is null) && payload[0].Commands.All(TrackEngine.IsTrackCommand);
        return !allTrackBlock && held.Any(cmd => TrackEngine.IsTrackCommand(cmd) && TrackEngine.MayRequireIdentity(cmd));
    }

    /// <summary>
    /// Walks the line's dispatch units in order: <c>;</c> splits it into blocks, a block holding a scoped special
    /// splits further on <c>,</c> into pieces, and a block without one stays whole. The first piece that is a free-text
    /// message ends the walk — it contributes one last unit holding the rest of the original line, taken by offset from
    /// <paramref name="command"/> so the typed spacing survives, and <paramref name="freeText"/> reports where that
    /// message starts. False when a block or a piece no longer parses, which puts the caller back on the
    /// single-command path.
    /// <para>
    /// The walk runs over <see cref="CommandSchemeParser.NormalizeSeparatorAliases"/>'s output, the one place that
    /// decides whether a <c>THEN</c>/<c>AND</c> is a separator or message text, so <c>HO 3G THEN ACCEPT</c> is the
    /// chain <c>ParseCompound</c> already reads it as. A second, walk-local scanner for the word aliases would be a
    /// second tokenizer to drift from — see the client-canonicalizer drift in docs/command-chaining.md. Offsets are
    /// mapped back to <paramref name="command"/> by <see cref="MapNormalizedToOriginal"/> so a free-text tail is still
    /// sliced out of the line as typed, while the head before it is re-parsed from the normalized form.
    /// </para>
    /// </summary>
    private static bool TryWalkUnits(string command, FixResolutionContext ctx, out List<CompoundUnit> units, out FreeTextTail freeText)
    {
        units = [];

        string normalized = CommandSchemeParser.NormalizeSeparatorAliases(command);
        freeText = new FreeTextTail(-1, -1, normalized);

        if (MapNormalizedToOriginal(command, normalized) is not { } map)
        {
            return false;
        }

        string[] blockStrings = normalized.Split(';');
        int blockStart = 0;
        for (int bi = 0; bi < blockStrings.Length; bi++)
        {
            if (!TryBlockPieces(blockStrings[bi], blockStart, ctx, out List<LinePiece>? pieces))
            {
                units = [];
                return false;
            }

            foreach (LinePiece piece in pieces)
            {
                if (IsFreeTextLine(piece.Text))
                {
                    freeText = new FreeTextTail(map[piece.Start], piece.Start, normalized);
                    units.Add(new CompoundUnit(bi, command[freeText.Start..].Trim()));
                    return true;
                }

                units.Add(new CompoundUnit(bi, piece.Text));
            }

            blockStart += blockStrings[bi].Length + 1;
        }

        return true;
    }

    /// <summary>
    /// Where a walked line's free-text tail begins — in the line as typed (<see cref="Start"/>) and in its
    /// alias-normalized form (<see cref="NormalizedStart"/>) — together with that normalized form. Both coordinates are
    /// needed: the tail is sliced from the typed line so its spacing reaches the coordination list unchanged, while the
    /// head before it is re-parsed from the normalized line, where a <c>THEN</c>/<c>AND</c> that ended the head is
    /// already the separator it stands for. <see cref="Start"/> is -1 when the line has no free-text tail.
    /// </summary>
    private readonly record struct FreeTextTail(int Start, int NormalizedStart, string Normalized)
    {
        public bool Exists => Start >= 0;
    }

    /// <summary>
    /// For each index of <paramref name="normalized"/>, the index in <paramref name="original"/> it came from. The only
    /// edits <see cref="CommandSchemeParser.NormalizeSeparatorAliases"/> makes are the word aliases
    /// (<see cref="CommandSchemeParser.SeparatorAliases"/>) — every other character is copied through — so walking the
    /// two strings in lockstep and consuming the alias word wherever they diverge recovers the offsets exactly, without
    /// re-scanning the line's grammar. Null, with a warning, when the two cannot be reconciled: the normalizer would be
    /// editing the line in a way this map does not know about, and the caller then falls back to the single-command
    /// path — where a chain is swallowed, so it must not pass silently.
    /// </summary>
    private static int[]? MapNormalizedToOriginal(string original, string normalized)
    {
        int[] map = new int[normalized.Length + 1];
        int oi = 0;

        for (int ni = 0; ni < normalized.Length; ni++)
        {
            map[ni] = oi;

            if ((oi < original.Length) && (original[oi] == normalized[ni]))
            {
                oi++;
                continue;
            }

            string? alias = AliasWordFor(normalized[ni]);
            if ((alias is null) || (!original.AsSpan(oi).StartsWith(alias, StringComparison.OrdinalIgnoreCase)))
            {
                Log.CouldNotMapTheAliasNormalized(normalized, original, ni);
                return null;
            }

            oi += alias.Length;
        }

        map[normalized.Length] = original.Length;
        return map;
    }

    /// <summary>
    /// The word alias a substituted separator stands for, or null when the character is not one of them. Read from
    /// <see cref="CommandSchemeParser.SeparatorAliases"/>, the table the substitution itself uses, so an alias added
    /// there cannot leave this map unable to reconcile a line.
    /// </summary>
    private static string? AliasWordFor(char separator)
    {
        foreach ((string? word, char aliasSeparator) in CommandSchemeParser.SeparatorAliases)
        {
            if (aliasSeparator == separator)
            {
                return word;
            }
        }

        return null;
    }

    /// <summary>
    /// The pieces one <c>;</c> block contributes, each with its offset in the original line: a block holding a scoped
    /// special is split on <c>,</c> so every command dispatches alone, an aviation-only block stays whole. False when
    /// the block itself no longer parses.
    /// </summary>
    private static bool TryBlockPieces(string block, int blockStart, FixResolutionContext ctx, out List<LinePiece> pieces)
    {
        pieces = [];

        string trimmed = block.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(trimmed, ctx: ctx);
        if ((!parsed.IsSuccess) || (parsed.Value is null))
        {
            return false;
        }

        if (!parsed.Value.Blocks.SelectMany(b => b.Commands).Any(IsScopedSpecial))
        {
            pieces.Add(new LinePiece(blockStart, trimmed));
            return true;
        }

        return TryCommaPieces(block, blockStart, pieces, ctx);
    }

    /// <summary>
    /// Splits a block on <c>,</c> into single-command pieces. False when a fragment no longer parses: a comma inside a
    /// scoped argument that is not free text over-splits into pieces the parser rejects, and the caller bails to the
    /// single-command path rather than dispatch half an argument.
    /// </summary>
    private static bool TryCommaPieces(string block, int blockStart, List<LinePiece> pieces, FixResolutionContext ctx)
    {
        int pieceStart = blockStart;
        foreach (string piece in block.Split(','))
        {
            string text = piece.Trim();
            if ((text.Length == 0) || (!CommandParser.ParseCompound(text, ctx: ctx).IsSuccess))
            {
                return false;
            }

            pieces.Add(new LinePiece(pieceStart, text));
            pieceStart += piece.Length + 1;
        }

        return true;
    }

    /// <summary>
    /// The commands the first <paramref name="count"/> units parse to — the units before a free-text tail. The tail is
    /// deliberately not parsed: everything in it is message content, so scanning it for verbs is the bug the free-text
    /// rule exists to prevent.
    /// </summary>
    private static bool TryParseUnitCommands(List<CompoundUnit> units, int count, FixResolutionContext ctx, out List<ParsedCommand> commands)
    {
        commands = [];

        for (int i = 0; i < count; i++)
        {
            ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(units[i].Text, ctx: ctx);
            if ((!parsed.IsSuccess) || (parsed.Value is null))
            {
                return false;
            }

            commands.AddRange(parsed.Value.Blocks.SelectMany(b => b.Commands));
        }

        return true;
    }

    /// <summary>
    /// The split verdict over the walked units: at least two commands in all, at least one scoped special, and no
    /// bail-set command among them. A free-text tail counts as the one scoped-special command it is, and can never be
    /// a bail command — its words were never commands.
    /// </summary>
    private static bool IsSplittableChain(List<ParsedCommand> commands, int freeTextUnits)
    {
        if (commands.Count + freeTextUnits < 2)
        {
            return false;
        }

        if ((freeTextUnits == 0) && (!commands.Any(IsScopedSpecial)))
        {
            return false;
        }

        return !commands.Any(IsSplitterBail);
    }

    /// <summary>One walked piece of the typed line: its offset in the original string and its trimmed text.</summary>
    private readonly record struct LinePiece(int Start, string Text);
}

/// <summary>One dispatch unit of a split scoped-special compound: the <c>;</c> block it came from and its text.</summary>
public readonly record struct CompoundUnit(int BlockIndex, string Text);

internal static partial class CompoundPolicyLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Could not map the alias-normalized command \"{Normalized}\" back onto \"{Command}\" at index {Index} — routing it as a single "
            + "command"
    )]
    internal static partial void CouldNotMapTheAliasNormalized(this ILogger logger, string normalized, string command, int index);
}
