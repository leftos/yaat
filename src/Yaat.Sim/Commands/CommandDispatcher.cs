using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Commands;

/// <summary>
/// Result of dispatching a command. <see cref="Advisory"/> carries an optional instructor-facing
/// terminal note emitted alongside the command (e.g. a procedure resolved from a retired AIRAC cycle);
/// it is surfaced via <see cref="DispatchContext.TerminalEmitter"/>, not spoken as pilot phraseology.
/// <see cref="NoDispatcherArm"/> marks the dispatcher fallback (a command that reached
/// <c>ApplyCommand</c> with no handler arm in its current context) so callers can branch on the case
/// without parsing the user-facing <see cref="Message"/>.
/// <para>
/// <paramref name="EffectiveCommand"/> is set when a handler applied a rewritten form of the command — a
/// TAXI whose unreachable gate lead-out lane was dropped, or a TAXIAUTO whose <c>@GATE</c> resolved to a stand
/// inside a flight-plan parking area, carrying that area — so the solo pilot reads back the route it will
/// actually taxi, or the area it will park in (<see cref="Pilot.PilotResponder.BuildReadbackAsApplied"/>),
/// instead of the pavement or stand the controller named; null when the command applied as issued.
/// </para>
/// </summary>
public partial record CommandResult(
    bool Success,
    string? Message = null,
    CanonicalCommandType? RejectedCommandType = null,
    string? Advisory = null,
    bool NoDispatcherArm = false,
    ParsedCommand? EffectiveCommand = null
)
{
    /// <summary>
    /// The pilot's readback of the command as the handler resolved it, when the handler builds one — every
    /// <c>PUSH</c> / <c>PUSHM</c> form, whose readback names the goal the tug move reaches, and a bare <c>RES</c> that
    /// pre-cleared a taxiway hold short, read back as the release "continue taxi" — in place of the one
    /// verbalized from the command text (<see cref="Pilot.PilotResponder.BuildReadbackAsApplied"/>). The clause alone,
    /// without the callsign, tagged with the type of the command that produced it; null when the readback comes from the
    /// command.
    /// </summary>
    public HandlerReadback? PilotReadback { get; init; }

    /// <summary>
    /// The readbacks the handlers of a block's later commands built, after <see cref="PilotReadback"/> (the first one), so two
    /// handler-built readbacks in one block ("DEPART SUNOL 270, PA") each replace their own command's clause. Empty when the
    /// result carries one readback or none.
    /// </summary>
    public IReadOnlyList<HandlerReadback> MorePilotReadbacks { get; init; } = [];

    /// <summary>Every handler-built readback of the result, <see cref="PilotReadback"/> first.</summary>
    public IReadOnlyList<HandlerReadback> PilotReadbacks => PilotReadback is { } first ? [first, .. MorePilotReadbacks] : MorePilotReadbacks;

    /// <summary>This result carrying <paramref name="readbacks"/>: the first as <see cref="PilotReadback"/>, the rest after it.</summary>
    public CommandResult WithPilotReadbacks(IReadOnlyList<HandlerReadback> readbacks) =>
        this with
        {
            PilotReadback = readbacks.Count > 0 ? readbacks[0] : null,
            MorePilotReadbacks = [.. readbacks.Skip(1)],
        };

    /// <summary>
    /// The TAXI an <c>RTAXI</c> ran (<see cref="GroundCommandHandler.TryReRouteTaxi"/>): its path with the kept destination. The
    /// readback reads it in place of the issued <see cref="ReRouteTaxiCommand"/>, so an RTAXI reads back exactly as that TAXI does
    /// (<see cref="Pilot.PilotResponder.BuildReadbackAsApplied"/>). Null for any other result.
    /// </summary>
    public TaxiCommand? ReRouteAppliedAs { get; init; }

    /// <summary>
    /// What a TAXI's route readback (<see cref="PilotReadback"/>) is read from, so a block that goes on to pre-clear a hold short
    /// on the route can read it again from the route's final state (<see cref="BlockTaxiReadback"/>); null for any other result.
    /// </summary>
    internal GroundCommandHandler.TaxiRouteReadbackSource? TaxiRouteReadback { get; init; }

    /// <summary>
    /// What the pilot adds at the very end of the readback of the whole transmission, after every other command of it
    /// (<see cref="Pilot.PilotResponder.BuildReadbackAsApplied"/>), as a clause without the callsign; null for none.
    /// </summary>
    public PilotSpeechText? PilotRemark { get; init; }

    /// <summary>
    /// Where a takeoff or line-up-and-wait clearance given at a taxiway hold short leaves the aircraft, so the dispatcher can build its
    /// readback with the clearance's "immediate" or "without delay" wording; null for any other result.
    /// </summary>
    internal TaxiwayHoldTakeoff? TaxiwayHoldTakeoff { get; init; }

    /// <summary>
    /// The pilot's "unable" for a refusal, when the handler builds one — an exit the crew cannot make on the rollout says
    /// <see cref="Pilot.PilotResponder.BuildUnableToExit"/> — in place of the generic <see cref="Pilot.PilotResponder.BuildUnable"/>
    /// over <see cref="Message"/>; null when the generic form applies.
    /// </summary>
    public PilotSpeechText? PilotUnable { get; init; }

    /// <summary>
    /// True for a refusal about YAAT's own command forms (an RPO-only command or a bare RFIS/RTIS refused in solo training,
    /// a FOLLOW without a traffic-in-sight report, a hover HPP or HFIX on an airplane): operator guidance shown in the
    /// terminal only, which no pilot says on frequency, so no "unable" is queued.
    /// </summary>
    public bool IsOperatorGuidance { get; init; }

    /// <summary>
    /// The crossings issued with a direct kept on a cleared approach that the pilot is unable to accept
    /// (<see cref="ApproachDirectCrossings"/>): each with the command that issued it, so the readback speaks the unable in that
    /// command's place in the sequence (<see cref="Pilot.PilotResponder.BuildReadbackAsApplied"/>); null or empty for none.
    /// </summary>
    public IReadOnlyList<CrossingUnable>? CrossingUnables { get; init; }
}

/// <summary>A crossing the pilot is unable to accept: the CFIX or constrained DCTF that issued it, and the unable said.</summary>
/// <param name="Command">The issued command, matched by reference in the readback.</param>
/// <param name="Speech">The pilot's unable as a clause of the readback, "unable, ...", in its terminal and spoken words.</param>
public sealed record CrossingUnable(ParsedCommand Command, PilotSpeechText Speech);

/// <summary>
/// A takeoff or line-up-and-wait clearance given while holding short of a taxiway (<see cref="CommandResult.TaxiwayHoldTakeoff"/>).
/// </summary>
/// <param name="Taxiway">The taxiway held short of.</param>
/// <param name="Outcome">Where the clearance leaves the aircraft.</param>
internal sealed record TaxiwayHoldTakeoff(string Taxiway, TaxiwayHoldTakeoffOutcome Outcome);

/// <summary>
/// Where a takeoff or line-up-and-wait clearance given at a taxiway hold short leaves the aircraft (<see cref="TaxiwayHoldTakeoff"/>).
/// </summary>
internal enum TaxiwayHoldTakeoffOutcome
{
    /// <summary>It taxis onto the taxiway to the runway's hold line on it and lines up (and departs) at the intersection.</summary>
    IntersectionDeparture,

    /// <summary>It taxis onto the taxiway, but the route reaches the runway at another entry, where it lines up (and departs).</summary>
    OtherEntry,

    /// <summary>It stays held short of the taxiway, the clearance stored on its route.</summary>
    StaysHeld,
}

/// <summary>
/// A readback a handler built (<see cref="CommandResult.PilotReadback"/>), tagged with the type of the command that produced it,
/// so it replaces the clause of a command of that type and never one of another.
/// </summary>
/// <param name="Command">The canonical type of the command whose handler built the readback.</param>
/// <param name="Speech">The clause the pilot reads back, without the callsign.</param>
public sealed record HandlerReadback(CanonicalCommandType Command, PilotSpeechText Speech)
{
    /// <summary>
    /// The variant set a varied pilot picks the readback's final clause from (an approach clearance's), filled from
    /// <see cref="Captures"/>; null when the readback is spoken as built in every band.
    /// </summary>
    public BuilderVariantSet? Variants { get; init; }

    /// <summary>The values of <see cref="Variants"/>' captures, spoken; null when it has none.</summary>
    public IReadOnlyDictionary<string, string>? Captures { get; init; }

    /// <summary>
    /// The other commands of the transmission this readback already says, as the issued instances: a TAXI's route readback
    /// rebuilt because a <c>CROSS</c> or <c>RES</c> beside it names only crossings the readback reads
    /// (<see cref="GroundCommandHandler.IsCoveredByRouteReadback"/>), so each listed command adds no clause of its own. Empty for
    /// every other readback.
    /// </summary>
    public IReadOnlyList<ParsedCommand> Covers { get; init; } = [];
}

/// <summary>
/// The TAXI route readback of one block (<see cref="CommandResult.TaxiRouteReadback"/>), read again once the whole block has run
/// when a <c>CROSS</c> or <c>RES</c> of the block, before or after the TAXI, names only crossings that readback reads
/// (<see cref="GroundCommandHandler.IsCoveredByRouteReadback"/>): the rebuilt readback reads them from the route's final state,
/// with the runway ends those commands named, and covers each such command (<see cref="HandlerReadback.Covers"/>).
/// </summary>
internal sealed partial class BlockTaxiReadback
{
    private GroundCommandHandler.TaxiRouteReadbackSource? _source;
    private HandlerReadback? _taxiReadback;

    /// <summary>Takes in a command's <paramref name="result"/>, keeping a TAXI's route readback and what it was read from.</summary>
    public void Observe(CommandResult result)
    {
        if (result.TaxiRouteReadback is { } source)
        {
            _source = source;
            _taxiReadback = result.PilotReadback;
        }
    }

    /// <summary>
    /// The block's handler readbacks, settled: when commands of <paramref name="block"/> are covered on the route the aircraft
    /// still has, the TAXI's readback read again from that route, covering those commands (the covered commands' runways read as
    /// named, an expedited <c>CROSS</c>'s "without delay", and each bar only an uncovered command cleared read as uncleared),
    /// takes the place of the TAXI's own readback wherever it sits, else of the first readback of a covered command's type, else
    /// of none when there are no readbacks; the TAXI's original and every readback of a covered command's type leave the list, so
    /// no later command of that type can take one. Otherwise <paramref name="readbacks"/> as they are.
    /// </summary>
    public List<HandlerReadback> Settle(IReadOnlyList<HandlerReadback> readbacks, IReadOnlyList<ParsedCommand> block, AircraftState aircraft)
    {
        if ((_source is not { } source) || !ReferenceEquals(aircraft.Ground.AssignedTaxiRoute, source.Route))
        {
            return [.. readbacks];
        }

        (List<ParsedCommand> covered, List<HoldShortPoint> uncleared) = Cover(block, source.Route);
        List<CanonicalCommandType> coveredTypes = [.. covered.Select(CommandDescriber.ToCanonicalType)];
        int slot = SlotOfRebuild(readbacks, coveredTypes);
        if ((covered.Count == 0) || (slot < 0) || (Rebuild(source, covered, uncleared) is not { } rebuilt))
        {
            return [.. readbacks];
        }

        bool Stays(HandlerReadback readback) => !ReferenceEquals(readback, _taxiReadback) && !coveredTypes.Contains(readback.Command);
        List<HandlerReadback> settled = [.. readbacks.Where(Stays)];
        settled.Insert(readbacks.Take(slot).Count(Stays), rebuilt);
        return settled;
    }

    /// <summary>
    /// Where the rebuilt readback goes in <paramref name="readbacks"/>: at the TAXI's own readback, else at the first readback of a
    /// covered command's type, else first when there are none; -1 when the readbacks are all of other commands.
    /// </summary>
    private int SlotOfRebuild(IReadOnlyList<HandlerReadback> readbacks, List<CanonicalCommandType> coveredTypes)
    {
        List<HandlerReadback> list = [.. readbacks];
        int taxi = list.FindIndex(readback => ReferenceEquals(readback, _taxiReadback));
        if ((taxi >= 0) || (list.Count == 0))
        {
            return Math.Max(taxi, 0);
        }

        return list.FindIndex(readback => coveredTypes.Contains(readback.Command));
    }

    /// <summary>The TAXI's route readback read again from <paramref name="source"/>, covering <paramref name="covered"/>; null when it cannot be.</summary>
    private static HandlerReadback? Rebuild(
        GroundCommandHandler.TaxiRouteReadbackSource source,
        List<ParsedCommand> covered,
        List<HoldShortPoint> uncleared
    )
    {
        List<string> runways = [.. covered.SelectMany(command => GroundCommandHandler.CoverableRunways(command) ?? [])];
        List<string> expedited = [.. covered.SelectMany(GroundCommandHandler.ExpeditedRunways)];
        return GroundCommandHandler.RebuildRouteReadback(source, runways, expedited, uncleared) is { } rebuilt
            ? rebuilt with
            {
                Covers = covered,
            }
            : null;
    }

    /// <summary>
    /// The commands of <paramref name="block"/> the rebuilt readback covers, and the bars it reads as uncleared: those only an
    /// uncovered command cleared (<see cref="UnclearedBars"/>). Reading a bar as uncleared can stop the readback before another
    /// command's bar and uncover it in turn, so the two are settled together; the uncleared set only grows, so this ends.
    /// </summary>
    private static (List<ParsedCommand> Covered, List<HoldShortPoint> Uncleared) Cover(IReadOnlyList<ParsedCommand> block, TaxiRoute route)
    {
        List<HoldShortPoint> uncleared = [];
        while (true)
        {
            List<ParsedCommand> covered = [.. block.Where(command => GroundCommandHandler.IsCoveredByRouteReadback(command, route, uncleared))];
            List<HoldShortPoint> next = UnclearedBars(block, covered, route);
            if (next.Count == uncleared.Count)
            {
                return (covered, uncleared);
            }

            uncleared = next;
        }
    }

    /// <summary>
    /// The cleared bars on <paramref name="route"/> of the runways the uncovered <c>CROSS</c> and <c>RES</c> commands of
    /// <paramref name="block"/> name, other than a bar of a runway a <paramref name="covered"/> command names: the rebuilt readback
    /// reads them as uncleared, leaving each crossing to the uncovered command's own clause.
    /// </summary>
    private static List<HoldShortPoint> UnclearedBars(IReadOnlyList<ParsedCommand> block, List<ParsedCommand> covered, TaxiRoute route)
    {
        List<HoldShortPoint> coveredBars = [.. covered.SelectMany(command => BarsNamedBy(command, route))];
        return
        [
            .. block
                .Where(command => !covered.Any(c => ReferenceEquals(c, command)))
                .SelectMany(command => BarsNamedBy(command, route))
                .Where(bar => bar.IsCleared && !coveredBars.Any(c => ReferenceEquals(c, bar)))
                .Distinct<HoldShortPoint>(ReferenceEqualityComparer.Instance),
        ];
    }

    /// <summary>
    /// The hold shorts on <paramref name="route"/> of the runways <paramref name="command"/> names, when it is a <c>CROSS</c> or
    /// <c>RES</c>, coverable or not (a <c>CROSS</c> naming a taxiway as well clears its runways' bars all the same).
    /// </summary>
    private static IEnumerable<HoldShortPoint> BarsNamedBy(ParsedCommand command, TaxiRoute route) =>
        (GroundCommandHandler.RunwaysNamedBy(command) ?? []).SelectMany(runway => GroundCommandHandler.BarsOf(route, runway));
}

public static partial class CommandDispatcher
{
    /// <summary>
    /// Sentinel returned by DispatchWithPhase to signal that phases should be cleared,
    /// but only AFTER validation succeeds. This avoids mutating PhaseList before we know
    /// the command is valid (the old approach saved a reference to the PhaseList, but
    /// Clear() mutated it in place, making restore impossible).
    /// </summary>
    private static readonly CommandResult PhaseShouldBeCleared = new(true, "__CLEAR_PHASES__");

    private static readonly ILogger Log = SimLog.CreateLogger("CommandDispatcher");

    /// <summary>A typed ASSUME alone: the whole instruction, with no follow-on command that can refuse it.</summary>
    private static bool IsLoneAssume(CompoundCommand compound) => compound.Blocks is [{ Condition: null, Commands: [AssumeCommand] }];

    /// <summary>
    /// <paramref name="ctx"/> for a transmission being dispatched: its own transmission id, drawn from the aircraft's queue (a
    /// refused transmission hands it back through <see cref="RewindTransmission"/>), and the REPORTs its readback answers.
    /// </summary>
    private static DispatchContext ForTransmission(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx) =>
        ctx with
        {
            TransmissionId = aircraft.Queue.NextTransmissionId(),
            ReportsAnsweredByReadback = ReportsAnsweredByReadback(compound, ctx),
        };

    /// <summary>
    /// Dispatches <paramref name="compound"/> to <paramref name="aircraft"/>. The flown-route aliases of the part that applies now
    /// are picked first (<see cref="PickFixes"/>), so no handler sees one; a part with nothing to name is dropped with a warning,
    /// and a compound with no part left succeeds having done nothing.
    /// </summary>
    public static CommandResult DispatchCompound(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        PickedCompound picked = PickFixes(compound, aircraft);
        aircraft.PendingWarnings.AddRange(picked.Warnings);
        return ((picked.Warnings.Count > 0) && (picked.Compound.Blocks.Count == 0))
            ? new CommandResult(true)
            : DispatchPicked(picked.Compound, aircraft, ctx);
    }

    private static CommandResult DispatchPicked(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if (IsLoneAssume(compound))
        {
            // A typed ASSUME is the whole instruction: there is no follow-on command that can refuse it, so the
            // undo token the automatic gate below needs is discarded here.
            return LiveTraffic.LiveTrafficAssumer.Assume(aircraft, ctx, out _);
        }

        // Anywhere in the compound, not just the leading command: replay reaches this entry without the router's chain
        // check, so a recorded chain could carry one in a later block. Ahead of the shadow gate: a flight-plan edit, or a
        // room-wide squawk this context cannot route, is never dispatched to an aircraft, so it must not be the thing that
        // takes control of a live-traffic shadow either.
        if (RefuseUnroutedScriptedVerb(compound, ctx) is { } scriptedRefusal)
        {
            return scriptedRefusal;
        }

        // The router refuses a chain carrying a verb CompoundPolicy.FindRefusedInChain names before it dispatches anything.
        // Repeated here, with the router's own wording, so a direct dispatch —
        // a deferred payload, a reconstruction, a test — cannot instead have the shadow gate take the aircraft and
        // then drop the rest of the chain on the missing arm.
        ParsedCommand? chainedVerb = FindChainedNonCompoundable(compound);
        if (chainedVerb is not null)
        {
            return RejectChainedCommand(chainedVerb);
        }

        // One id per transmission, shared by every block it queues: a DVIA can tell a crossing restated on its own line from
        // an earlier one, a CFIX can tell a DVIA or CVIA of its own transmission that has applied, and a via or approach
        // clearance can tell a speed accepted with or after it from one assigned before it. A refused transmission hands its
        // id back, so it leaves the counter where it was; scenario presets and replay dispatch through here too, so the
        // ids follow dispatch order alone.
        int lastTransmissionId = aircraft.Queue.LastTransmissionId;
        ctx = ForTransmission(compound, aircraft, ctx);

        CommandResult? refusal = TryAssumeShadow(aircraft, compound, ctx, out AssumeUndo? autoAssumed);
        if (refusal is not null)
        {
            RewindTransmission(aircraft, lastTransmissionId);
            return refusal;
        }

        // A successful command issued to a ground aircraft by the controller is itself evidence of
        // established controller-pilot contact (the pilot read back the clearance the controller
        // spoke). Setting this here covers every controller dispatch path — user-typed
        // (RoomEngine.SendCommandAsync) and replay (RecordingManager) — without each call site
        // re-implementing the gate. Suppresses the spurious post-takeoff airborne check-in for
        // departures the controller cleared during taxi.
        //
        // Scenario-scripted dispatch (a preset, or the automated tower's auto-CTO on
        // hold-for-release) is NOT the student establishing contact, so it must not set this — a
        // runway-spawn CTO-preset departure handed to the student via auto-track still makes its
        // post-takeoff check-in.
        bool wasOnGround = aircraft.IsOnGround;
        CommandResult result = DispatchCompoundCore(compound, aircraft, ctx);
        if (!result.Success)
        {
            RewindTransmission(aircraft, lastTransmissionId);
        }

        // The gate took a real aircraft only so this command could apply to it. It did not, so hand it back: the
        // aircraft is live traffic again and the refusal is the plain refusal, with nothing claiming a hand-off.
        if (autoAssumed is { } undo && !result.Success)
        {
            LiveTraffic.LiveTrafficAssumer.Rollback(aircraft, undo);
            return result;
        }

        if (result.Success && wasOnGround && !ctx.IsScenarioScripted)
        {
            aircraft.HasMadeInitialContact = true;
        }

        return PrefixAssumed(result, aircraft, autoAssumed);
    }

    /// <summary>
    /// The shadow gate. A live-traffic shadow is assumed (<see cref="LiveTraffic.LiveTrafficAssumer.Assume"/>) so the
    /// compound applies to a controllable aircraft, and <paramref name="autoAssumed"/> comes back as the token that
    /// says the hand-off happened here — the prefix on the result, and what
    /// <see cref="LiveTraffic.LiveTrafficAssumer.Rollback"/> hands the aircraft back with when the compound is then
    /// refused. Returns a refusal — leaving the aircraft live traffic — in the four cases where taking a real
    /// aircraft would be wrong, and null for every other compound (including on an aircraft that is not a shadow):
    /// <list type="bullet">
    /// <item>a read-only query (<see cref="IsReadOnlyQuery"/>): a question must not take control as a side effect;</item>
    /// <item>a scripted dispatch — a scenario preset or an AI controller (<see cref="DispatchContext.IsScenarioScripted"/>):
    /// taking a real aircraft is the RPO's decision, never something the scenario or the AI does on its own;</item>
    /// <item>a shadow on the ground: the client offers no assume for one either
    /// (<c>AircraftCommandApplicability.CanAssume</c>), because a surface track carries too little to seed a taxi state.
    /// A typed <c>ASSUME</c> is still honoured — it is answered before this gate.</item>
    /// <item>nothing but WAIT / WAITD gates and room-wide squawks (<see cref="IsGatesAndGlobals"/>): the compound instructs no
    /// aircraft, so it has nothing to take one for.</item>
    /// </list>
    /// </summary>
    private static CommandResult? TryAssumeShadow(
        AircraftState aircraft,
        CompoundCommand compound,
        DispatchContext ctx,
        out LiveTraffic.AssumeUndo? autoAssumed
    )
    {
        autoAssumed = null;
        if (!aircraft.IsShadow)
        {
            return null;
        }

        if (IsReadOnlyQuery(compound) || ctx.IsScenarioScripted || aircraft.IsOnGround || IsGatesAndGlobals(compound))
        {
            return RejectShadow(aircraft);
        }

        CommandResult assumeResult = LiveTraffic.LiveTrafficAssumer.Assume(aircraft, ctx, out AssumeUndo? undo);
        if (!assumeResult.Success)
        {
            return assumeResult;
        }

        autoAssumed = undo;
        return null;
    }

    /// <summary>
    /// One line for the two things that happened: the aircraft was taken from live traffic, and the command applied.
    /// Only a command that applied gets it — a refusal rolls the hand-off back
    /// (<see cref="LiveTraffic.LiveTrafficAssumer.Rollback"/>) and reads as the plain refusal, because after it the
    /// aircraft is live traffic again. The seeded state's own summary is on the log line and its caveats are on
    /// <c>PendingWarnings</c>; the command that follows overrides most of what the seed guessed anyway.
    /// </summary>
    private static CommandResult PrefixAssumed(CommandResult result, AircraftState aircraft, LiveTraffic.AssumeUndo? autoAssumed)
    {
        if (autoAssumed is null)
        {
            return result;
        }

        string assumed = $"{aircraft.Callsign} assumed";
        return result with { Message = result.Message is { Length: > 0 } message ? $"{assumed} — {message}" : assumed };
    }

    /// <summary>
    /// The refusal a live-traffic shadow still gives. Every other command assumes the shadow first and then applies;
    /// see <see cref="TryAssumeShadow"/> for the cases that keep this.
    /// </summary>
    private static CommandResult RejectShadow(AircraftState aircraft) =>
        new(false, $"ASSUME {aircraft.Callsign} first — live traffic is not controllable");

    /// <summary>
    /// A compound that only asks and changes nothing: the <c>SAY*</c> queries plus <c>SAYEXIT</c>, which is the
    /// dispatcher's (<see cref="RecordedCommandKind.Compound"/>) rather than the router's <c>Say</c> arm and so is not
    /// covered by <see cref="RecordedCommandClassifier.IsSayQuery"/> — widening that would move its recorded kind.
    /// Every other compound issued to a shadow assumes it first, so a chain carrying one instruction alongside a query
    /// is an instruction.
    /// </summary>
    private static bool IsReadOnlyQuery(CompoundCommand compound) =>
        compound.Blocks.SelectMany(b => b.Commands).All(c => RecordedCommandClassifier.IsSayQuery(c) || c is SayExitFixEstimateCommand);

    /// <summary>
    /// Only WAIT / WAITD gates and at least one room-wide squawk (<see cref="CompoundPolicy.IsChainableGlobal"/>): the compound
    /// instructs no aircraft.
    /// </summary>
    private static bool IsGatesAndGlobals(CompoundCommand compound)
    {
        var commands = compound.Blocks.SelectMany(b => b.Commands).ToList();
        return commands.Exists(CompoundPolicy.IsChainableGlobal)
            && commands.TrueForAll(c => (c is WaitCommand or WaitDistanceCommand) || CompoundPolicy.IsChainableGlobal(c));
    }

    /// <summary>
    /// The first verb a chain refuses (<see cref="CompoundPolicy.FindRefusedInChain"/>) in a compound that carries more
    /// than one command, or null. A lone one is not a chain, and <c>DEL</c> / <c>APT</c> are outside the set because
    /// they do have chain semantics (<c>CROSS 28R; DEL</c>).
    /// </summary>
    private static ParsedCommand? FindChainedNonCompoundable(CompoundCommand compound)
    {
        var commands = compound.Blocks.SelectMany(b => b.Commands).ToList();
        return commands.Count > 1 ? CompoundPolicy.FindRefusedInChain(commands) : null;
    }

    /// <summary>
    /// The refusal for the first flight-plan or global verb (<see cref="CompoundPolicy.IsScriptedArmCommand"/>) the compound
    /// cannot run, or null. A room-wide squawk rides a chain (<see cref="CompoundPolicy.IsChainableGlobal"/>) only where the
    /// context carries the engine's scripted route (<see cref="DispatchContext.ScriptedArm"/>), and is refused with the chain
    /// wording where it does not; a lone one, and every flight-plan edit, is never the dispatcher's
    /// (<see cref="RejectScriptedArmCommand"/>).
    /// </summary>
    private static CommandResult? RefuseUnroutedScriptedVerb(CompoundCommand compound, DispatchContext ctx)
    {
        var commands = compound.Blocks.SelectMany(b => b.Commands).ToList();
        bool isChain = commands.Count > 1;
        bool chainRunsGlobals = isChain && (ctx.ScriptedArm is not null);
        if (
            commands.Find(cmd => CompoundPolicy.IsScriptedArmCommand(cmd) && !(chainRunsGlobals && CompoundPolicy.IsChainableGlobal(cmd)))
            is not { } verb
        )
        {
            return null;
        }

        return (isChain && CompoundPolicy.IsChainableGlobal(verb)) ? RejectChainedCommand(verb) : RejectScriptedArmCommand(verb);
    }

    /// <summary>
    /// A room-wide squawk a chain carries, run through the engine's scripted route when its block applies; refused with the chain
    /// wording where the context has none.
    /// </summary>
    private static CommandResult ApplyChainedGlobal(ParsedCommand cmd, AircraftState aircraft, DispatchContext ctx) =>
        ctx.ScriptedArm is { } scriptedArm ? scriptedArm(cmd, aircraft) : RejectChainedCommand(cmd);

    /// <summary>The router's wording for a rejection-set verb inside a chain, so the two verdicts cannot drift.</summary>
    private static CommandResult RejectChainedCommand(ParsedCommand cmd) =>
        new(false, $"{CommandDescriber.DescribeCommand(cmd)} cannot be part of a chained command");

    /// <summary>
    /// A flight-plan edit (DA / FP / VP / REMARKS) or a lone global squawk (SQALL / SNALL / SSALL) runs through its arm body from
    /// a typed line (the action router) or a preset (the engine's scripted route) — it never reaches the aircraft's phases or
    /// queue. A global squawk a chain carries is the one that does: its block applies it through
    /// <see cref="DispatchContext.ScriptedArm"/>.
    /// Refused at the public entries so no replay or reconstruction path can push one through the phase gate, where a hold would
    /// cancel on it as a manoeuvring command.
    /// </summary>
    private static CommandResult RejectScriptedArmCommand(ParsedCommand cmd) =>
        new(false, $"{CommandDescriber.DescribeCommand(cmd)} runs from a typed line or a preset, not as an aircraft command");

    /// <summary>
    /// Dispatches <paramref name="compound"/> with a boundary hold standing in front of a held phase lifted out of the list
    /// (<see cref="PhaseList.LiftHold"/>), so every check and handler below judges the command against the held phase; the
    /// hold goes back afterwards only when the held phase survived (<see cref="EndHoldLift"/>). A nested dispatch lifts
    /// nothing.
    /// </summary>
    private static CommandResult DispatchCompoundCore(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        HoldLift? lift = BeginHoldLift(aircraft);
        try
        {
            return DispatchCompoundBody(compound, aircraft, ctx);
        }
        finally
        {
            EndHoldLift(aircraft, lift);
        }
    }

    /// <summary>
    /// Lifts the boundary hold standing in front of a held phase (<see cref="PhaseList.LiftHold"/>) and keeps it on the
    /// aircraft for the whole lift (<see cref="AircraftState.LiftedBoundaryHold"/>), whatever the command does to the list.
    /// Null when no held pair stands, or when a lift is already in progress (a nested dispatch, a block applied within one).
    /// </summary>
    internal static HoldLift? BeginHoldLift(AircraftState aircraft)
    {
        if (aircraft.LiftedBoundaryHold is not null)
        {
            return null;
        }

        HoldLift? lift = aircraft.Phases?.LiftHold();
        aircraft.LiftedBoundaryHold = lift?.Hold;
        return lift;
    }

    /// <summary>
    /// Ends <paramref name="lift"/> and clears <see cref="AircraftState.LiftedBoundaryHold"/>: on the list it was lifted from,
    /// when that list is still the aircraft's, the hold goes back if the held phase survived (<see cref="PhaseList.PutBackHold"/>);
    /// otherwise, or when the command replaced or dropped the list, it is discarded (<see cref="HoldLift.Discard"/>). Nothing
    /// for a null lift.
    /// </summary>
    internal static void EndHoldLift(AircraftState aircraft, HoldLift? lift)
    {
        if (lift is null)
        {
            return;
        }

        aircraft.LiftedBoundaryHold = null;
        if (ReferenceEquals(aircraft.Phases, lift.List) && lift.List.PutBackHold(lift))
        {
            return;
        }

        lift.Discard(BuildMinimalContext(aircraft, ActiveRunways.Empty));
    }

    /// <summary>The route a transmission takes through <see cref="DispatchCompoundBody"/> before the phase gate.</summary>
    internal enum DispatchRoute
    {
        /// <summary>A leading <c>WAIT</c>/<c>WAITD</c> with a payload: deferred (<see cref="TryDeferLeadingWait"/>).</summary>
        LeadingWait,

        /// <summary>A leading <c>BEHIND</c>: deferred behind the give-way (<see cref="TryDeferGiveWay"/>).</summary>
        GiveWay,

        /// <summary>Every command phase-transparent: applied directly (<see cref="ApplyTransparentCompound"/>).</summary>
        AllTransparent,

        /// <summary>A <c>;</c>-sequenced compound led by an all-transparent block: the head peeled off.</summary>
        TransparentHead,

        /// <summary>A parallel first block led by <c>APT</c>: the destination change peeled off.</summary>
        DestinationHead,

        /// <summary>Pattern modifiers on an aircraft with no active phase: applied directly.</summary>
        NoPhaseModifiers,

        /// <summary>A landing clearance pre-issued behind a queued pattern entry, no phase list: applied directly.</summary>
        PendingLandingClearance,

        /// <summary>A plain CAPP for the approach being flown: cleared in place (<see cref="ClearApproachInPlace"/>).</summary>
        ClearInPlace,

        /// <summary><c>JFAC, CAPP</c> while flying the approach's fixes: joined, then cleared in place (<see cref="JoinThenClear"/>).</summary>
        JoinThenClearInPlace,

        /// <summary>
        /// The visual clearance the aircraft already holds, given again (<see cref="SameVisualClearance"/>): a no-op with its
        /// readback (<see cref="SameVisualNoOp"/>).
        /// </summary>
        SameVisual,

        /// <summary>Refused before the phase gate (<see cref="DispatchRoutePlan.Refusal"/>).</summary>
        Refused,

        /// <summary>The aircraft has an active phase: the phase gate decides, then the dry run when it lets the command through.</summary>
        PhaseGate,

        /// <summary>Straight to the dry run.</summary>
        DryRun,
    }

    /// <summary>
    /// <see cref="PlanDispatchRoute"/>'s verdict: the route, and the compound and context it runs with — rewritten
    /// (<see cref="FoldTrafficDirectionIntoTakeoffClearance"/>, <see cref="NormalizeCrossThenClearanceAtCrossingHold"/>,
    /// <see cref="ForTransmissionBlock"/>) on the routes that reach the phase gate or the dry run.
    /// </summary>
    internal sealed record DispatchRoutePlan(DispatchRoute Route, CompoundCommand Compound, DispatchContext Ctx)
    {
        public (ParsedBlock Head, ParsedBlock Tail)? DestinationSplit { get; init; }

        public ApproachClearance? Clearance { get; init; }

        /// <summary>The same visual clearance a <see cref="DispatchRoute.SameVisual"/> plan repeats.</summary>
        public ClearedVisualApproachCommand? Visual { get; init; }

        public CommandResult? Refusal { get; init; }

        /// <summary>
        /// Whether <see cref="Refusal"/> stands at issue time, so <see cref="JudgeAtIssue"/> returns it: the go-around fold's
        /// refusal, which depends only on the typed block, and the above-ceiling refusal (<see cref="PlanAboveCeilingRefusal"/>),
        /// which also reads the aircraft's type, altitude and active SID. Every other pre-gate refusal reads aircraft state a
        /// deferral can change and is judged when the deferral fires.
        /// </summary>
        public bool StandsAtIssue { get; init; }

        public Phase? PhaseBefore { get; init; }

        public bool HadPendingCrossing { get; init; }
    }

    /// <summary>
    /// Decides, without changing anything, the route <see cref="DispatchCompoundBody"/> sends
    /// <paramref name="compound"/> down before the phase gate. Shared by the dispatch and by <see cref="JudgeAtIssue"/>, so
    /// the issue-time verdict and the dispatch cannot route a command differently.
    /// </summary>
    private static DispatchRoutePlan PlanDispatchRoute(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx) =>
        PlanAboveCeilingRefusal(compound, aircraft, ctx)
        ?? PlanGateOrTransparentRoute(compound, ctx)
        ?? PlanNoPhaseRoute(compound, aircraft, ctx)
        ?? PlanRewrittenRoute(compound, aircraft, ctx);

    /// <summary>
    /// A transmission that climbs the aircraft above its type's ceiling in any block (<see cref="AboveCeilingAtIssue"/>) is refused
    /// before any route is chosen, so a deferral (a leading WAIT, a give-way), a clear-in-place, the phase gate's queued blocks and
    /// <see cref="JudgeAtIssue"/> all meet the same refusal, which stands at issue (<see cref="DispatchRoutePlan.StandsAtIssue"/>).
    /// </summary>
    private static DispatchRoutePlan? PlanAboveCeilingRefusal(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx) =>
        (AboveCeilingAtIssue(compound, aircraft, ctx) is { } refusal)
            ? new DispatchRoutePlan(DispatchRoute.Refused, compound, ctx) { Refusal = refusal, StandsAtIssue = true }
            : null;

    /// <summary>
    /// The deferral gates and the phase-transparent routes. Phase-transparent commands (squawk, ident, say, RFIS/RTIS, etc.)
    /// apply directly without consulting phases, clearing the queue, or clearing deferred dispatches — regardless of phase
    /// state, whether phases are active or null (N435C in S2-OAK-5).
    /// <para>
    /// A <c>;</c>-sequenced compound led by an all-transparent block (<c>SQ; SQNORM; PUSH; ...</c>) has the transparent block
    /// peeled off, applied immediately, and the remainder dispatched fresh — so the phase gate is driven by the first block that
    /// actually contains a phase-interactive command (issue #407). Inside a <c>,</c> block only APT is peeled to the front
    /// (<c>APT OAK, ELB 28L 4, CLAND</c>), because a pattern entry or approach behind it resolves its runway at whichever
    /// airport the flight plan names when it runs (N428KK). No other phase-transparent verb is peeled: TR, EXP and DELAT each
    /// have to keep their place among their siblings. A peeled head that applied stays applied when the rest fails.
    /// </para>
    /// </summary>
    private static DispatchRoutePlan? PlanGateOrTransparentRoute(CompoundCommand compound, DispatchContext ctx)
    {
        if (DefersBehindLeadingWait(compound))
        {
            return new DispatchRoutePlan(DispatchRoute.LeadingWait, compound, ctx);
        }

        if (DefersBehindGiveWay(compound))
        {
            return new DispatchRoutePlan(DispatchRoute.GiveWay, compound, ctx);
        }

        if (IsAllTransparent(compound))
        {
            return new DispatchRoutePlan(DispatchRoute.AllTransparent, compound, ctx);
        }

        if ((compound.Blocks.Count > 1) && IsFullyTransparentBlock(compound.Blocks[0]))
        {
            return new DispatchRoutePlan(DispatchRoute.TransparentHead, compound, ctx);
        }

        if ((compound.Blocks.Count > 0) && (TakeLeadingDestinationChanges(compound.Blocks[0]) is { } destinationSplit))
        {
            return new DispatchRoutePlan(DispatchRoute.DestinationHead, compound, ctx) { DestinationSplit = destinationSplit };
        }

        return null;
    }

    /// <summary>
    /// The routes that must not reach ClearConflictingBlocks's All-dimension fast path, which would wipe a queued pattern
    /// entry (an ERD sitting behind DCT VPCOL): pattern modifiers (EXT / SA / MNA) on an aircraft with no active phase, which
    /// ApplyCommand pre-arms against the queued entry (the last-armed modifier wins), and a landing/option clearance pre-issued
    /// behind a still-queued pattern entry with no phase list at all — a CLAND with nothing queued keeps the ordinary
    /// dry-run-guarded path and its ordinary rejection. Then a plain CAPP for the approach the aircraft is already on, cleared
    /// in place (<see cref="PlanClearApproachInPlace"/>).
    /// </summary>
    private static DispatchRoutePlan? PlanNoPhaseRoute(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if (IsNoPhaseModifierCompound(compound, aircraft))
        {
            return new DispatchRoutePlan(DispatchRoute.NoPhaseModifiers, compound, ctx);
        }

        if (IsPendingLandingClearanceCompound(compound, aircraft))
        {
            return new DispatchRoutePlan(DispatchRoute.PendingLandingClearance, compound, ctx);
        }

        return PlanClearApproachInPlace(compound, aircraft, ctx);
    }

    private static bool IsNoPhaseModifierCompound(CompoundCommand compound, AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is null) && (compound.Blocks.Count > 0) && compound.Blocks.All(IsImmediatePhaseModifierBlock);

    private static bool IsPendingLandingClearanceCompound(CompoundCommand compound, AircraftState aircraft) =>
        (aircraft.Phases is null)
        && (compound.Blocks.Count > 0)
        && compound.Blocks.All(IsPendingLandingClearanceBlock)
        && PatternCommandHandler.HasQueuedPatternEntry(aircraft);

    /// <summary>
    /// The routes that reach the phase gate or the dry run, with the transmission's dispatch-time rewrites applied: a TAXI
    /// folded with the crossings chained behind it (which a later takeoff or line-up clearance still carries), the
    /// takeoff clearance folded with its traffic direction (or refused for conflicting departure instructions), a one-block
    /// <c>CROSS, CTO</c> at a crossing hold split into its sequenced form, and the first block's view of its transmission. The
    /// phase before dispatch and whether a crossing was already pending are captured first, for the post-clear logic (the
    /// AfterRunwayCrossing trigger a CROSS arms) to compare against.
    /// </summary>
    private static DispatchRoutePlan PlanRewrittenRoute(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        Phase? phaseBefore = aircraft.Phases?.CurrentPhase;
        bool hadPendingCrossing = HasPendingRunwayCrossing(aircraft, ctx);
        ctx = WithFoldedCrossings(ctx, compound);
        if (RewriteTypedBlocks(ref compound) is { } departureRefusal)
        {
            return new DispatchRoutePlan(DispatchRoute.Refused, compound, ctx) { Refusal = departureRefusal };
        }

        // A go-around and an altitude in a block are one go-around carrying that altitude, folded before the phase gate judges
        // either: the climb-and-maintain must not clear the approach the go-around flies. A block that can never fold is
        // refused here, when it is issued, not when it fires.
        (CompoundCommand foldedCompound, CommandResult? goAroundRefusal) = GoAroundAltitudeFold.FoldTransmission(compound);
        if (goAroundRefusal is not null)
        {
            return new DispatchRoutePlan(DispatchRoute.Refused, foldedCompound, ctx) { Refusal = goAroundRefusal, StandsAtIssue = true };
        }

        compound = NormalizeCrossThenClearanceAtCrossingHold(foldedCompound, aircraft, phaseBefore, hadPendingCrossing, ctx);

        // The first block's view of its transmission: a takeoff or line-up clearance after its CROSS carries that crossing.
        ctx = ForTransmissionBlock(ctx, compound.Blocks, 0);
        if (RefuseCarriedCrossings(compound, aircraft, ctx) is { } carriedRefusal)
        {
            return new DispatchRoutePlan(DispatchRoute.Refused, compound, ctx) { Refusal = carriedRefusal };
        }

        DispatchRoute route = (aircraft.Phases?.CurrentPhase is not null) ? DispatchRoute.PhaseGate : DispatchRoute.DryRun;
        return new DispatchRoutePlan(route, compound, ctx) { PhaseBefore = phaseBefore, HadPendingCrossing = hadPendingCrossing };
    }

    /// <summary>
    /// Runs a route that ends before the phase gate. The phase gate and dry-run routes never reach it:
    /// <see cref="DispatchCompoundBody"/> returns them to the phase gate instead. A route that reaches it without the
    /// payload its plan guarantees (a clear-in-place plan with no clearance, a refusal with no result), or one of those two
    /// routes, is a broken plan and throws rather than applying as transparent.
    /// </summary>
    internal static CommandResult ApplyBypassRoute(DispatchRoutePlan plan, AircraftState aircraft) =>
        plan switch
        {
            { Route: DispatchRoute.LeadingWait } => TryDeferLeadingWait(plan.Compound, aircraft, plan.Ctx),
            { Route: DispatchRoute.GiveWay } => TryDeferGiveWay(plan.Compound, aircraft, plan.Ctx),
            { Route: DispatchRoute.ClearInPlace, Clearance: { } clearance } => ClearApproachInPlace(plan.Compound, aircraft, clearance, plan.Ctx),
            { Route: DispatchRoute.JoinThenClearInPlace, Clearance: { } clearance } => JoinThenClear(plan.Compound, clearance, aircraft, plan.Ctx),
            { Route: DispatchRoute.SameVisual, Clearance: { } clearance, Visual: { } visual } => SameVisualNoOp(
                plan.Compound,
                aircraft,
                clearance,
                visual
            ),
            { Route: DispatchRoute.Refused, Refusal: { } refusal } => refusal,
            {
                Route: DispatchRoute.AllTransparent
                    or DispatchRoute.TransparentHead
                    or DispatchRoute.DestinationHead
                    or DispatchRoute.NoPhaseModifiers
                    or DispatchRoute.PendingLandingClearance,
            } => ApplyTransparentRoute(plan, aircraft),
            _ => throw new InvalidOperationException(
                $"{aircraft.Callsign}: dispatch route {plan.Route} reached the bypass apply without its payload"
            ),
        };

    /// <summary>Runs a phase-transparent route: the peel of a transparent head or a destination change, else the direct apply.</summary>
    private static CommandResult ApplyTransparentRoute(DispatchRoutePlan plan, AircraftState aircraft)
    {
        CompoundCommand compound = plan.Compound;
        if (plan.Route == DispatchRoute.TransparentHead)
        {
            var sequentialRemainder = new CompoundCommand([.. compound.Blocks.Skip(1)]) { SourceText = compound.SourceText };
            return PeelTransparentHead(compound.Blocks[0], sequentialRemainder, " ; then ", aircraft, plan.Ctx);
        }

        if ((plan.Route == DispatchRoute.DestinationHead) && (plan.DestinationSplit is { } split))
        {
            var parallelRemainder = new CompoundCommand([split.Tail, .. compound.Blocks.Skip(1)]) { SourceText = compound.SourceText };
            return PeelTransparentHead(split.Head, parallelRemainder, ", ", aircraft, plan.Ctx);
        }

        return ApplyTransparentCompound(compound, aircraft, plan.Ctx);
    }

    private static CommandResult DispatchCompoundBody(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        // Every route a transmission can take before the phase gate, decided in one place (PlanDispatchRoute) so the
        // issue-time verdict on a reaction-delayed command (JudgeAtIssue) follows the same routing.
        DispatchRoutePlan plan = PlanDispatchRoute(compound, aircraft, ctx);
        if (plan.Route is not (DispatchRoute.PhaseGate or DispatchRoute.DryRun))
        {
            return ApplyBypassRoute(plan, aircraft);
        }

        compound = plan.Compound;
        ctx = plan.Ctx;
        if (HoldShortAheadOfRouteRefusal(compound, aircraft) is { } holdShortRefusal)
        {
            return holdShortRefusal;
        }

        Phase? currentPhaseBeforeDispatch = plan.PhaseBefore;
        bool hadPendingCrossingBeforeDispatch = plan.HadPendingCrossing;

        // Phase interaction: check if aircraft has active phases
        bool shouldClearPhases = false;
        if (aircraft.Phases?.CurrentPhase is { } currentPhase)
        {
            CommandResult? result = DispatchWithPhase(compound, aircraft, currentPhase, ctx);
            if (ReferenceEquals(result, PhaseShouldBeCleared))
            {
                // Phases need clearing, but defer until after validation succeeds.
                // This prevents destroying phases on invalid commands.
                shouldClearPhases = true;
            }
            else if (result is not null)
            {
                // Tower command handled the first block. Enqueue remaining blocks
                // so they execute after phases complete (UpdateCommandQueue picks them
                // up once CurrentPhase becomes null) — except what a FOLLOWG takes from right behind it, and
                // phase-modifier blocks (SA / MNA), which we dispatch immediately via the tower path so they
                // actually arm the just-installed pattern. Otherwise they sit in the queue forever
                // (UpdateCommandQueue short-circuits while a phase is active).
                //
                // A single block supersedes the queue only when it is a fresh taxi or pushback clearance: an
                // amendment to the movement in progress (HOLD / RES / HS / CROSS / a mid-push PUSH FACE) keeps the
                // chain queued behind it, but a new taxi clearance replaces the one that chain was issued with
                // (issue #475). A compound of more than one block cancels the pending WAITs on its axes, as the main path
                // does; a single fresh clearance cancels only the WAIT / GIVEWAY payloads carrying surface work
                // (CancelSupersededDeferrals).
                if (result.Success && ((compound.Blocks.Count > 1) || IsFreshGroundMovementClearance(compound, currentPhaseBeforeDispatch)))
                {
                    List<CommandBlock> phasePreserved = SupersedeForPhase(compound, aircraft, ctx, clearsQueue: true);

                    FollowTake<ParsedBlock> behindFollow = TakeBehindFollow(compound, aircraft, ctx);
                    List<string> modifierMessages = [.. behindFollow.Said];
                    var remainingBlocks = new List<ParsedBlock>();
                    foreach (ParsedBlock pb in behindFollow.Remaining)
                    {
                        if (IsImmediatePhaseModifierBlock(pb))
                        {
                            ParsedCommand modCmd = pb.Commands[0];
                            Phase modPhase = aircraft.Phases?.CurrentPhase ?? currentPhase;
                            CommandResult? modResult = TryApplyTowerCommand(modCmd, aircraft, modPhase, ctx, firedFromQueue: false);
                            if (modResult is null || !modResult.Success)
                            {
                                // Couldn't apply right now — fall back to enqueueing.
                                remainingBlocks.Add(pb);
                                continue;
                            }

                            modifierMessages.Add(modResult.Message ?? CommandDescriber.DescribeNatural(modCmd));
                        }
                        else
                        {
                            remainingBlocks.Add(pb);
                        }
                    }

                    // The queued blocks are a cut-down list, so a crossing in a block the phase took is carried in.
                    int firstRemainingIdx = aircraft.Queue.Blocks.Count;
                    List<string> remainingMessages = [];
                    if (remainingBlocks.Count > 0)
                    {
                        int firstRemainingBlock = compound.Blocks.IndexOf(remainingBlocks[0]);
                        DispatchContext remainingCtx = AfterCrossing(ctx, result) with
                        {
                            CrossingsClearedInTransmission = WithCrossings(
                                ctx.CrossingsClearedInTransmission,
                                compound.Blocks.Take(firstRemainingBlock).SelectMany(b => b.Commands)
                            ),
                        };
                        var remaining = new CompoundCommand(remainingBlocks) { SourceText = compound.SourceText };
                        remainingMessages = EnqueueBlocks(remaining, 0, aircraft, remainingCtx, firstBlockChainCleared: false);
                    }

                    AttachAfterRunwayCrossingTriggerForToweredFirstBlock(
                        compound,
                        aircraft,
                        firstRemainingIdx,
                        currentPhaseBeforeDispatch,
                        hadPendingCrossingBeforeDispatch,
                        ctx
                    );
                    AttachFollowCrossingTrigger(aircraft.Queue.Blocks.Skip(firstRemainingIdx), behindFollow.AfterCrossing);
                    // Ahead of the compound's own blocks, not behind them: a preserved block predates this
                    // transmission and goes back to its place in queue order. Each transmission advances on its own
                    // (its blocks share its TransmissionId), so the order does not decide when it fires.
                    aircraft.Queue.Blocks.InsertRange(firstRemainingIdx, phasePreserved);

                    var combinedMessages = new List<string> { result.Message ?? "" };
                    combinedMessages.AddRange(modifierMessages);
                    combinedMessages.AddRange(remainingMessages);
                    if (combinedMessages.Count > 1)
                    {
                        string combined = string.Join(" ; then ", combinedMessages.Where(m => !string.IsNullOrEmpty(m)));
                        return result with { Message = combined };
                    }
                }
                else if (result.Success)
                {
                    SupersedeForPhase(compound, aircraft, ctx, clearsQueue: false);
                }

                return result;
            }
            // result is null means phase allowed the command, fall through to normal dispatch
        }

        // Dry-run: validate all commands on a snapshot clone before touching the
        // real aircraft. This allows compound commands like "ERD 28R, CLAND" where
        // a later command depends on state created by an earlier one.
        bool clearsPhaseChain = ClearsPhaseChainFor(compound, aircraft, shouldClearPhases);
        CommandResult? dryRunError = DryRunValidate(compound, aircraft, ctx, clearsPhaseChain);
        if (dryRunError is not null)
        {
            return dryRunError;
        }

        // Dry-run only validates the first block, but a clearance trailing a pattern entry in the same
        // transmission is pre-issued against that entry — so its runway must agree. Check it here, before
        // anything is applied, rather than letting the leading blocks land and the trailing one fail.
        CommandResult? trailingClearanceError = ValidateTrailingClearanceRunway(compound, aircraft);
        if (trailingClearanceError is not null)
        {
            return trailingClearanceError;
        }

        // Now that validation passed, clear phases if the command requires it
        // A direct to a fix on the cleared approach keeps it: the block's apply re-points the chain (ApproachDirectTo).
        MissedHoldAfterDirect? missedHold = null;
        if (clearsPhaseChain)
        {
            string src = compound.SourceText ?? CommandDescriber.DescribeNatural(compound.Blocks[0].Commands[0]);
            missedHold = MissedHoldAfterPreMapDirect(aircraft, compound.Blocks[0].Commands);
            ClearPhaseChainForBlock(aircraft, compound.Blocks[0].Commands, src);
        }

        // Conditional incoming commands are purely additive: append the triggered block
        // without disturbing existing queue blocks or pending deferred dispatches. A fresh
        // immediate command supersedes (dimension-aware clear + cancel pending WAITs; one that
        // claims no axis, a bare WAIT, supersedes nothing); a firing deferral
        // (ctx.PreserveConditionals) supersedes conflicting *untriggered* work but keeps
        // triggered conditionals and other deferrals.
        bool conditionalIncoming = IsConditionalIncoming(compound);
        List<CommandBlock> preserved;
        if (conditionalIncoming)
        {
            preserved = [];
        }
        else
        {
            preserved = SupersedeForTransmission(compound, aircraft, ctx);
        }

        int firstNewBlockIdx = aircraft.Queue.Blocks.Count;
        List<string> messages = EnqueueBlocks(compound, 0, aircraft, ctx, firstBlockChainCleared: clearsPhaseChain);
        AttachAfterRunwayCrossingTrigger(compound, aircraft, firstNewBlockIdx, currentPhaseBeforeDispatch, hadPendingCrossingBeforeDispatch, ctx);

        // Preserved blocks go back where they were — ahead of the compound that spared them — rather than
        // behind it: they predate this transmission and keep their own transmission's chain. The insert shifts the
        // compound's blocks right, so every index below counts from the moved first block.
        aircraft.Queue.Blocks.InsertRange(firstNewBlockIdx, preserved);
        firstNewBlockIdx += preserved.Count;

        // Apply the first NEW block immediately (if no trigger). Other transmissions' blocks may sit
        // ahead of it (applied frontiers, preserved blocks), so it is targeted by index.
        CommandResult firstBlockResult = new(true);
        if (firstNewBlockIdx < aircraft.Queue.Blocks.Count)
        {
            CommandBlock firstNewBlock = aircraft.Queue.Blocks[firstNewBlockIdx];
            if (firstNewBlock.Trigger is null)
            {
                CommandResult applyResult = ApplyBlock(firstNewBlock, aircraft);
                if (!applyResult.Success)
                {
                    // First block failed: remove this transmission's blocks and propagate the failure. Other
                    // transmissions' pending work (a pre-armed AT 1000 CM 5000) survives.
                    aircraft.Queue.RemoveTransmission(firstNewBlock.TransmissionId);
                    return applyResult;
                }

                InstallMissedHold(aircraft, missedHold);

                // A handler-built readback (the pilot's runway for an airport-level CVA) rides out with the transmission's result.
                firstBlockResult = applyResult;

                // ApplyBlock may update NaturalDescription (e.g. implied CAPP resolving approach ID). EnqueueBlocks queued one block per
                // message, so the blocks beyond those are the follow-ons (JRADO, JRADI, JAWY, DEPART) this apply inserted behind it.
                SetMessageSlot(messages, 0, firstNewBlock.NaturalDescription);
                int insertedFollowOns = aircraft.Queue.Blocks.Count - firstNewBlockIdx - messages.Count;

                // If the just-applied block installed pattern phases (e.g. ERD), any
                // subsequent SA/MNA/EXT/clearance blocks would otherwise sit in the queue
                // forever — UpdateCommandQueue short-circuits while a phase is active. Apply
                // them immediately via the tower path so they reach the pending leg.
                if (aircraft.Phases?.CurrentPhase is { } postApplyPhase)
                {
                    for (int bi = firstNewBlockIdx + 1; bi < aircraft.Queue.Blocks.Count; bi++)
                    {
                        CommandBlock block = aircraft.Queue.Blocks[bi];
                        if (block.IsApplied || block.Trigger is not null || block.ParsedCommands is not { Count: 1 })
                        {
                            break;
                        }

                        ParsedCommand parsedCmd = block.ParsedCommands[0];
                        if (
                            parsedCmd is not (MakeShortApproachCommand or MakeNormalApproachCommand or ExtendPatternCommand)
                            && !IsPendingLandingClearanceCommand(parsedCmd)
                        )
                        {
                            break;
                        }

                        CommandResult? modResult = TryApplyTowerCommand(parsedCmd, aircraft, postApplyPhase, ctx, firedFromQueue: false);
                        if (modResult is null || !modResult.Success)
                        {
                            break;
                        }

                        block.IsApplied = true;
                        SetMessageSlot(messages, bi - firstNewBlockIdx - insertedFollowOns, modResult.Message ?? block.NaturalDescription);
                    }
                }
                // A clearance in a transmission whose pattern entry is still QUEUED (e.g. "DCT VPCOL; ERD 28R; CLAND") never gets its
                // turn either: the entry installs a phase the moment it fires, and the queue stops advancing from there. Pre-issue it
                // against the queued entry now. Unlike the loop above this steps over the intervening entry block, which must stay
                // queued to fire at its fix.
                else if (aircraft.Phases is null && PatternCommandHandler.HasQueuedPatternEntry(aircraft))
                {
                    for (int bi = firstNewBlockIdx + 1; bi < aircraft.Queue.Blocks.Count; bi++)
                    {
                        CommandBlock block = aircraft.Queue.Blocks[bi];
                        if (
                            block.IsApplied
                            || block.Trigger is not null
                            || block.ParsedCommands is not { Count: 1 }
                            || !IsPendingLandingClearanceCommand(block.ParsedCommands[0])
                        )
                        {
                            continue;
                        }

                        CommandResult armResult = ApplyCommand(block.ParsedCommands[0], aircraft, ctx);
                        if (!armResult.Success)
                        {
                            break;
                        }

                        block.IsApplied = true;
                        SetMessageSlot(messages, bi - firstNewBlockIdx - insertedFollowOns, armResult.Message ?? block.NaturalDescription);
                    }
                }
            }
            // If there's a trigger, the physics tick will check and apply when met
        }

        WarnIndefiniteHoldChain(compound, aircraft);

        string fullMessage = string.Join(" ; then ", messages);
        return new CommandResult(true, fullMessage)
        {
            PilotReadback = firstBlockResult.PilotReadback,
            MorePilotReadbacks = firstBlockResult.MorePilotReadbacks,
            EffectiveCommand = firstBlockResult.EffectiveCommand,
            ReRouteAppliedAs = firstBlockResult.ReRouteAppliedAs,
            CrossingUnables = firstBlockResult.CrossingUnables,
            CarriedCrossingLabel = firstBlockResult.CarriedCrossingLabel,
            PilotRemark = firstBlockResult.PilotRemark,
        };
    }

    /// <summary>Writes <paramref name="text"/> into the transmission's message slot <paramref name="slot"/>, when it has one.</summary>
    private static void SetMessageSlot(List<string> messages, int slot, string text)
    {
        if (slot < messages.Count)
        {
            messages[slot] = text;
        }
    }

    /// <summary>
    /// Warns at dispatch time when untriggered blocks are chained behind a command that installs a
    /// never-self-completing phase (see <see cref="CommandDescriber.InstallsIndefiniteHoldPhase"/>):
    /// untriggered blocks do not advance while a phase is active, and these phases never end on their
    /// own, so the trailing commands sit queued until the hold/follow is cancelled. The chain still
    /// queues — "after the hold, do X" is preserved; this is feedback, not a rejection. Triggered
    /// trailing blocks still fire mid-phase (regime B) and get no warning.
    /// </summary>
    private static void WarnIndefiniteHoldChain(CompoundCommand compound, AircraftState aircraft)
    {
        for (int i = 0; i < compound.Blocks.Count; i++)
        {
            ParsedCommand? installer = compound.Blocks[i].Commands.Find(CommandDescriber.InstallsIndefiniteHoldPhase);
            if (installer is null)
            {
                continue;
            }

            var trailing = new List<string>();
            for (int j = i + 1; j < compound.Blocks.Count; j++)
            {
                if (compound.Blocks[j].Condition is null)
                {
                    trailing.Add(string.Join(", ", compound.Blocks[j].Commands.Select(CommandDescriber.DescribeCommand)));
                }
            }

            if (trailing.Count > 0)
            {
                string verb = CommandDescriber.DescribeCommand(installer);
                string noun = installer is FollowCommand ? "follow" : "hold";
                aircraft.PendingWarnings.Add(
                    $"{aircraft.Callsign}: commands after {verb} will not execute until the {noun} is cancelled or further clearance is issued: "
                        + string.Join("; ", trailing)
                );
            }

            return;
        }
    }

    /// <summary>
    /// True when the incoming compound leads with a precondition (AT / LV / ATFN / ONHO /
    /// ONHS / DistanceFinal / AtGroundEntity). Leading bare-WAIT and leading-BEHIND are
    /// already siphoned into deferred dispatches by <see cref="TryDeferLeadingWait"/> /
    /// <see cref="TryDeferGiveWay"/> before this is consulted, so a conditional incoming
    /// compound is one the controller (or a preset) wants to fire when its trigger is met.
    /// Such commands are purely additive — they never clear sibling conditionals or pending
    /// deferred dispatches; only a fresh immediate command supersedes pending work.
    /// </summary>
    public static bool IsConditionalIncoming(CompoundCommand compound) => compound.Blocks.Count > 0 && compound.Blocks[0].Condition is not null;

    /// <summary>
    /// Single-command convenience over <see cref="DispatchCompound"/>: wraps <paramref name="command"/> in one
    /// unconditional block so a lone verb takes the production path — dry run on a clone, phase gate, dimension-aware
    /// supersede — and never a path of its own.
    /// </summary>
    public static CommandResult Dispatch(ParsedCommand command, AircraftState aircraft, DispatchContext ctx) =>
        DispatchCompound(new CompoundCommand([new ParsedBlock(null, [command])]), aircraft, ctx);

    private static CommandResult ApplyCommand(ParsedCommand command, AircraftState aircraft, DispatchContext ctx)
    {
        CommandResult result = ApplyCommandCore(command, aircraft, ctx);
        if (result.Success && AssignsSpeed(command))
        {
            aircraft.Targets.AssignedSpeedTransmissionId = ctx.TransmissionId;
        }

        EmitProcedureAdvisory(result, aircraft, ctx);
        return result;
    }

    /// <summary>
    /// Surfaces an instructor-facing advisory (e.g. a procedure resolved from a retired AIRAC cycle) on the
    /// terminal via <see cref="DispatchContext.TerminalEmitter"/>. A no-op during dry-run validation, whose
    /// context nulls the emitter — so it never double-fires when a command is validated then applied.
    /// </summary>
    private static void EmitProcedureAdvisory(CommandResult? result, AircraftState aircraft, DispatchContext ctx)
    {
        if (result is { Advisory: { Length: > 0 } advisory })
        {
            ctx.TerminalEmitter?.Invoke(new TerminalEntry("Warning", aircraft.Callsign, advisory));
        }
    }

    /// <summary>
    /// Instructor advisory text for a procedure whose coded legs did not come from the current FAA CIFP —
    /// either recovered from a cached prior AIRAC cycle, or supplied by an ARTCC CIFP fragment. The
    /// procedure may be retired, or still charted but missing from the CIFP dataset. Returns null when the
    /// procedure came from the current cycle.
    /// </summary>
    internal static string? ProcedureSourceAdvisory(string kind, string procedureId, ProcedureSource? source)
    {
        if (source is null)
        {
            return null;
        }

        return source.Kind switch
        {
            ProcedureSourceKind.PriorCycle =>
                $"{procedureId} ({kind}) resolved from a prior AIRAC cycle ({source.Label}) — its coded data is absent from the current FAA CIFP. Verify against current charts and vector as needed.",
            ProcedureSourceKind.ArtccCustom =>
                $"{procedureId} ({kind}) resolved from FAA CIFP data archived by {source.Label} — its coded data is absent from the current FAA CIFP. Verify against current charts and vector as needed.",
            _ => null,
        };
    }

    /// <summary>
    /// True when a parsed block in a compound, occurring after a tower-handled
    /// first block (e.g. <c>ERD 28R</c> or <c>COPT</c>), can be applied immediately
    /// rather than enqueued. These commands modify the just-installed or pending
    /// pattern phases (arming a pending downwind for short approach, extending the
    /// current or upcoming upwind, etc.) and would otherwise sit in the command
    /// queue forever — <see cref="FlightPhysics"/>.UpdateCommandQueue short-
    /// circuits while any phase is active, so the chained modifier would never
    /// run before its target moment.
    /// </summary>
    private static bool IsImmediatePhaseModifierBlock(ParsedBlock block)
    {
        if (block.Condition is not null || block.Commands.Count != 1)
        {
            return false;
        }

        return block.Commands[0] is MakeShortApproachCommand or MakeNormalApproachCommand or ExtendPatternCommand;
    }

    /// <summary>
    /// True when a block is a single, unconditional landing/option clearance (CLAND/TG/SG/LA/COPT).
    /// These are tower commands, so <see cref="CommandDescriber.GetCommandDimension"/> reports
    /// <see cref="CommandDimension.All"/> and the All fast path in
    /// <see cref="ClearConflictingBlocks"/> wipes the whole queue — destroying the very queued pattern
    /// entry the clearance is meant to pre-arm. (Today a no-phase CLAND survives only because
    /// DryRunValidate rejects it before dispatch reaches the wipe.) Deliberately distinct from
    /// <see cref="IsImmediatePhaseModifierBlock"/>, which is about modifier blocks that follow a
    /// tower-handled first block and whose commands carry the <c>None</c> dimension instead.
    /// </summary>
    private static bool IsPendingLandingClearanceBlock(ParsedBlock block)
    {
        if (block.Condition is not null || block.Commands.Count != 1)
        {
            return false;
        }

        return IsPendingLandingClearanceCommand(block.Commands[0]);
    }

    /// <summary>The landing/option clearance verbs that can be pre-issued against a queued pattern entry.</summary>
    private static bool IsPendingLandingClearanceCommand(ParsedCommand command) =>
        command is ClearedToLandCommand or TouchAndGoCommand or StopAndGoCommand or LowApproachCommand or ClearedForOptionCommand;

    internal static CommandResult Ok(string message) => new(true, message);

    /// <summary>
    /// A refusal about YAAT's own command forms: shown in the terminal only, never voiced as a pilot "unable".
    /// </summary>
    internal static CommandResult OperatorGuidanceRefusal(string message) => new(false, message) { IsOperatorGuidance = true };
}
