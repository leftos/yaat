using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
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
public record CommandResult(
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
internal sealed class BlockTaxiReadback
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

public static class CommandDispatcher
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

    public static CommandResult DispatchCompound(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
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
        /// Whether <see cref="Refusal"/> is the go-around fold's: a pure function of the typed block, so it stands at issue
        /// time, unlike every other pre-gate refusal, which reads aircraft state and is judged when a deferral fires.
        /// </summary>
        public bool FoldRefusal { get; init; }

        public Phase? PhaseBefore { get; init; }

        public bool HadPendingCrossing { get; init; }
    }

    /// <summary>
    /// Decides, without changing anything, the route <see cref="DispatchCompoundBody"/> sends
    /// <paramref name="compound"/> down before the phase gate. Shared by the dispatch and by <see cref="ValidateAtIssue"/>, so
    /// the issue-time verdict and the dispatch cannot route a command differently.
    /// </summary>
    private static DispatchRoutePlan PlanDispatchRoute(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx) =>
        PlanGateOrTransparentRoute(compound, ctx) ?? PlanNoPhaseRoute(compound, aircraft, ctx) ?? PlanRewrittenRoute(compound, aircraft, ctx);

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
    /// The routes that reach the phase gate or the dry run, with the transmission's dispatch-time rewrites applied: the
    /// takeoff clearance folded with its traffic direction (or refused for conflicting departure instructions), a one-block
    /// <c>CROSS, CTO</c> at a crossing hold split into its sequenced form, and the first block's view of its transmission. The
    /// phase before dispatch and whether a crossing was already pending are captured first, for the post-clear logic (the
    /// AfterRunwayCrossing trigger a CROSS arms) to compare against.
    /// </summary>
    private static DispatchRoutePlan PlanRewrittenRoute(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        Phase? phaseBefore = aircraft.Phases?.CurrentPhase;
        bool hadPendingCrossing = HasPendingRunwayCrossing(aircraft, ctx);
        if (FoldIntoTakeoffClearance(ref compound) is { } departureRefusal)
        {
            return new DispatchRoutePlan(DispatchRoute.Refused, compound, ctx) { Refusal = departureRefusal };
        }

        // A go-around and an altitude in a block are one go-around carrying that altitude, folded before the phase gate judges
        // either: the climb-and-maintain must not clear the approach the go-around flies. A block that can never fold is
        // refused here, when it is issued, not when it fires.
        (CompoundCommand foldedCompound, CommandResult? goAroundRefusal) = GoAroundAltitudeFold.FoldTransmission(compound);
        if (goAroundRefusal is not null)
        {
            return new DispatchRoutePlan(DispatchRoute.Refused, foldedCompound, ctx) { Refusal = goAroundRefusal, FoldRefusal = true };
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
        // issue-time verdict on a reaction-delayed command (ValidateAtIssue) follows the same routing.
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
                // up once CurrentPhase becomes null) — except phase-modifier blocks
                // (SA / MNA), which we dispatch immediately via the tower path so
                // they actually arm the just-installed pattern. Otherwise they sit
                // in the queue forever (UpdateCommandQueue short-circuits while a
                // phase is active).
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

                    var modifierMessages = new List<string>();
                    var remainingBlocks = new List<ParsedBlock>();
                    for (int i = 1; i < compound.Blocks.Count; i++)
                    {
                        ParsedBlock pb = compound.Blocks[i];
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
                        DispatchContext remainingCtx = ctx with
                        {
                            CrossingsClearedInTransmission = WithCrossings(
                                ctx.CrossingsClearedInTransmission,
                                compound.Blocks.Take(firstRemainingBlock).SelectMany(b => b.Commands)
                            ),
                        };
                        var remaining = new CompoundCommand(remainingBlocks) { SourceText = compound.SourceText };
                        remainingMessages = EnqueueBlocks(remaining, 0, aircraft, remainingCtx);
                    }

                    AttachAfterRunwayCrossingTriggerForToweredFirstBlock(
                        compound,
                        aircraft,
                        firstRemainingIdx,
                        currentPhaseBeforeDispatch,
                        hadPendingCrossingBeforeDispatch,
                        ctx
                    );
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
        List<string> messages = EnqueueBlocks(compound, 0, aircraft, ctx);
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
                // A clearance in a transmission whose pattern entry is still QUEUED (e.g.
                // "DCT VPCOL; ERD 28R; CLAND") never gets its turn either: the entry installs a phase
                // the moment it fires, and the queue stops advancing from there. Pre-issue it against
                // the queued entry now. Unlike the loop above this steps over the intervening entry
                // block, which must stay queued to fire at its fix.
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
            ReRouteAppliedAs = firstBlockResult.ReRouteAppliedAs,
            CrossingUnables = firstBlockResult.CrossingUnables,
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
    /// Whether an unconditional compound's first block carries a fresh taxi or pushback clearance (<c>TAXI</c>,
    /// <c>TAXIAUTO</c>, <c>PUSH</c>, <c>PUSHM</c> and their forced forms). Such a clearance replaces the one any
    /// queued surface chain was issued with, so it supersedes that chain even as a single block; an amendment to the
    /// movement in progress (<c>HOLD</c>, <c>RES</c>, <c>HS</c>, <c>CROSS</c>) does not. A <c>PUSH</c> issued during a
    /// pushback is such an amendment (a mid-push <c>PUSH FACE</c> / <c>PUSH TAIL</c>), so it is fresh only from another
    /// phase. A conditional compound is purely additive and never qualifies. <c>AIRTAXI</c> and <c>FOLLOWG</c> are
    /// deliberately outside the fresh set (owner scope).
    /// </summary>
    private static bool IsFreshGroundMovementClearance(CompoundCommand compound, Phase? phaseBeforeDispatch) =>
        (compound.Blocks.Count > 0)
        && !IsConditionalIncoming(compound)
        && compound.Blocks[0].Commands.Any(c => IsFreshTaxiOrPushbackClearance(CommandDescriber.ToCanonicalType(c), phaseBeforeDispatch));

    private static bool IsFreshTaxiOrPushbackClearance(CanonicalCommandType type, Phase? phaseBeforeDispatch) =>
        type switch
        {
            CanonicalCommandType.Taxi
            or CanonicalCommandType.TaxiAuto
            or CanonicalCommandType.ReRouteTaxi
            or CanonicalCommandType.PushbackMulti
            or CanonicalCommandType.ForcedPushbackMulti => true,
            CanonicalCommandType.Pushback or CanonicalCommandType.ForcedPushback or CanonicalCommandType.PushbackPast => phaseBeforeDispatch
                is not (PushbackPhase or TugReleasePhase),
            _ => false,
        };

    /// <summary>
    /// The supersede for a compound the active phase took. When it clears the queue (a compound of more than one block, or a
    /// fresh taxi or pushback clearance), the queue is partitioned by axis and the deferrals it supersedes cancelled
    /// (<see cref="CancelSupersededDeferrals"/>), and the non-conflicting blocks are returned for the caller to put back;
    /// otherwise the queue stays as it is and nothing is returned. Either way an approach clearance or pattern entry drops the
    /// expected approaches it overtakes (<see cref="DropExpectedApproaches"/>), and the queue-clear warning names everything lost.
    /// </summary>
    private static List<CommandBlock> SupersedeForPhase(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx, bool clearsQueue)
    {
        List<CommandBlock> dropped = [];
        List<CommandBlock> preserved = clearsQueue ? ClearForIncoming(compound, aircraft, ctx, out dropped) : [];
        List<DeferredDispatch> cancelled = clearsQueue ? CancelSupersededDeferrals(aircraft, compound, ctx) : [];
        cancelled.AddRange(DropExpectedApproaches(compound, aircraft, clearsQueue ? preserved : aircraft.Queue.Blocks, ctx, dropped));
        EmitQueueClearWarning(aircraft, dropped, cancelled, compound);
        return preserved;
    }

    /// <summary>
    /// Cancels the deferred dispatches a compound handled by the active phase supersedes, and returns the ones the lost
    /// warning names. A compound of more than one block cancels the deferrals on its axes (<see cref="CancelDeferralsOnAxes"/>),
    /// each named. A single fresh taxi or pushback clearance cancels only the <c>WAIT</c> / <c>GIVEWAY</c> payloads that
    /// carry surface work (their dimensions overlap <see cref="CommandDimension.Ground"/>), whether still pending or already
    /// expired and held, so none can fire over the new clearance; a deferred frequency change, squawk, altitude or speed is
    /// kept, and a pilot-reaction delay is never cancelled, so commands issued in a row still fire in order. A firing
    /// deferral (<see cref="DispatchContext.PreserveConditionals"/>) cancels nothing.
    /// </summary>
    private static List<DeferredDispatch> CancelSupersededDeferrals(AircraftState aircraft, CompoundCommand compound, DispatchContext ctx)
    {
        if (ctx.PreserveConditionals)
        {
            return [];
        }

        if (compound.Blocks.Count > 1)
        {
            return CancelDeferralsOnAxes(aircraft, compound);
        }

        List<DeferredDispatch> cancelled = aircraft.DeferredDispatches.FindAll(CarriesSurfaceWork);
        aircraft.DeferredDispatches.RemoveAll(CarriesSurfaceWork);
        return cancelled;

        static bool CarriesSurfaceWork(DeferredDispatch d) =>
            !d.IsReactionDelay && ((CommandDescriber.GetQueuedCompoundDimensions(d.Payload) & CommandDimension.Ground) != 0);
    }

    /// <summary>
    /// A plain CAPP for the approach the aircraft is already on, cleared in place rather than by tearing the approach
    /// down and rebuilding it (which would emit a spurious "… cancelled by CAPP" warning). On a JFAC/JLOC lateral join
    /// it authorizes the glideslope descent on the SAME approach, flipping <c>LateralInterceptOnly</c> off. Returns the
    /// clearance result when it cleared in place, or <c>null</c> for the normal CAPP dispatch: forced CAPPF, a different
    /// or newer expected approach, AT/DCT/maintain-altitude forms, a conditional or multi-block transmission, a pattern
    /// circuit's final (<see cref="PhaseList.TrafficDirection"/> set), or an aircraft on no approach it is still flying.
    /// The same visual clearance again (<see cref="SameVisualClearance"/>) is a no-op, pattern circuit or not, unless the
    /// current phase refuses it (the rollout, the flare, the exit), which the normal dispatch then reports.
    /// <para>
    /// The same plain CAPP to an aircraft already fully cleared for that approach (YAAT-2299; AIM 5-4-3.b.1(d),
    /// 5-4-6.f, 5-4-9.a) continues it where it is — on final, intercepting, flying the approach's fixes, in the
    /// hold-in-lieu or the procedure turn — rather than restarting it at the filed transition. <c>JFAC, CAPP</c> on
    /// final or intercepting is that CAPP alone; while flying the approach's fixes it is the join, then upgraded in place.
    /// </para>
    /// </summary>
    private static DispatchRoutePlan? PlanClearApproachInPlace(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if (InPlaceCandidate(compound, aircraft) is not { } clearance)
        {
            return null;
        }

        if (SameVisualClearance(compound.Blocks[0].Commands, clearance, aircraft) is { } visual)
        {
            return new DispatchRoutePlan(DispatchRoute.SameVisual, compound, ctx) { Clearance = clearance, Visual = visual };
        }

        // A pattern circuit's final (a VFR go-around re-entering the pattern) is not the approach being continued.
        if (aircraft.Phases?.TrafficDirection is not null)
        {
            return null;
        }

        DispatchRoute? route = compound.Blocks[0].Commands switch
        {
            [ClearedApproachCommand capp] when ContinuesInPlace(capp, clearance, aircraft) => DispatchRoute.ClearInPlace,
            [JoinFinalApproachCourseCommand jfac, ClearedApproachCommand capp] when JoinNamesActiveApproach(jfac, clearance, aircraft) =>
                JoinThenClearInPlaceRoute(capp, clearance, aircraft),
            _ => null,
        };
        return route is { } found ? new DispatchRoutePlan(found, compound, ctx) { Clearance = clearance } : null;
    }

    /// <summary>
    /// The active approach a single unconditioned block could be cleared in place for; null for a conditional or multi-block
    /// transmission or an aircraft on no approach. A pattern circuit's final is refused by the caller after the same-visual
    /// check, since a visual's own pattern entry stamps a traffic direction too.
    /// </summary>
    private static ApproachClearance? InPlaceCandidate(CompoundCommand compound, AircraftState aircraft) =>
        ((compound.Blocks.Count == 1) && (compound.Blocks[0].Condition is null) && (aircraft.Phases?.ActiveApproach is { } clearance))
            ? clearance
            : null;

    /// <summary>
    /// The visual clearance <paramref name="commands"/> give when they clear again the visual approach <paramref name="clearance"/>
    /// already is, and the current phase does not refuse it; null otherwise. That is a
    /// <c>CVA {rwy}</c>, or a bare <c>CAPP</c> with that visual expected (<see cref="BareCappAsVisual"/>), naming the same
    /// runway (and airport, when it names one), the same traffic to follow or none, and no other pattern side. A FOLLOW change,
    /// <c>CVAF</c> or <c>CAPPF</c>, an airport-level <c>CVA</c> and a different runway are new clearances. A phase that rejects
    /// the command (<see cref="Phase.CanAcceptCommand"/>, judged on the command as issued) leaves it to the normal dispatch.
    /// </summary>
    private static ClearedVisualApproachCommand? SameVisualClearance(
        List<ParsedCommand> commands,
        ApproachClearance clearance,
        AircraftState aircraft
    ) =>
        (AsVisualClearance(commands, aircraft) is { } visual)
        && !visual.Force
        && NamesSameVisualRunway(visual, clearance)
        && KeepsFollowAndSide(visual, aircraft)
        && (aircraft.Phases?.CurrentPhase?.CanAcceptCommand(CommandDescriber.ToCanonicalType(commands[0])) is not { IsRejected: true })
            ? visual
            : null;

    /// <summary>The visual clearance a lone <c>CVA</c>, or a lone bare non-forced <c>CAPP</c> with a visual expected, is.</summary>
    private static ClearedVisualApproachCommand? AsVisualClearance(List<ParsedCommand> commands, AircraftState aircraft) =>
        commands switch
        {
            [ClearedVisualApproachCommand cva] => cva,
            [ClearedApproachCommand { Force: false } capp] => BareCappAsVisual(capp, aircraft),
            _ => null,
        };

    /// <summary>
    /// The <c>CVA {rwy}</c> a bare <c>CAPP</c> (no approach, <c>AT</c>/<c>DCT</c> or altitude) is after <c>EAPP VIS{rwy}</c>; null
    /// for any other CAPP or with no visual expected.
    /// </summary>
    private static ClearedVisualApproachCommand? BareCappAsVisual(ClearedApproachCommand capp, AircraftState aircraft) =>
        (
            (capp is { ApproachId: null, AtFix: null, DctFix: null, CrossFixAltitude: null })
            && ApproachIds.TryParseVisual(aircraft.Approach.Expected, out string? runway)
        )
            ? new ClearedVisualApproachCommand(runway, capp.AirportCode, null, null, Force: false)
            : null;

    /// <summary><paramref name="visual"/> names <paramref name="clearance"/>'s visual runway, and its airport when it names one.</summary>
    private static bool NamesSameVisualRunway(ClearedVisualApproachCommand visual, ApproachClearance clearance) =>
        (visual.RunwayId is { } runway)
        && ApproachIds.Visual(runway).Equals(clearance.ApproachId, StringComparison.OrdinalIgnoreCase)
        && ((visual.AirportCode is null) || NavigationDatabase.AirportIdsMatch(visual.AirportCode, clearance.AirportCode));

    /// <summary>The same traffic to follow as the aircraft follows (or none for none), and no pattern side but the one flown.</summary>
    private static bool KeepsFollowAndSide(ClearedVisualApproachCommand visual, AircraftState aircraft) =>
        string.Equals(visual.FollowCallsign, aircraft.Approach.FollowingCallsign, StringComparison.OrdinalIgnoreCase)
        && ((visual.TrafficDirection is null) || (visual.TrafficDirection == PatternSideFlown(aircraft.Phases)));

    /// <summary>
    /// The side of the pattern the phases fly: the phase list's traffic direction, else the downwind's (a visual's own pattern
    /// entry builds a downwind without stamping the direction); null on a straight-in or angled join.
    /// </summary>
    private static PatternDirection? PatternSideFlown(PhaseList? phases) =>
        phases?.TrafficDirection ?? phases?.Phases.OfType<DownwindPhase>().Select(d => d.Waypoints?.Direction).FirstOrDefault(d => d is not null);

    /// <summary>
    /// The same visual clearance again (<see cref="SameVisualClearance"/>): nothing changes — no acquisition or weather
    /// re-check, no speed cancellation, no supersede of queued blocks or pending WAITs, no "cancelled by" warning, the path
    /// and the landing clearance kept — and the pilot reads it back as the first clearance was read back.
    /// </summary>
    private static CommandResult SameVisualNoOp(
        CompoundCommand compound,
        AircraftState aircraft,
        ApproachClearance clearance,
        ClearedVisualApproachCommand visual
    )
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[CVA] {Callsign} cleared {Approach} again: no change", aircraft.Callsign, clearance.ApproachId);
        }

        CommandResult readback = ApproachCommandHandler.RunwayVisualCleared(visual, clearance.RunwayId);
        return compound.Blocks[0].Commands[0] is ClearedApproachCommand ? AsCappReadback(readback) : readback;
    }

    /// <summary>A visual clearance's result read back as the bare <c>CAPP</c> the controller issued.</summary>
    private static CommandResult AsCappReadback(CommandResult visual) =>
        visual.PilotReadback is { } readback
            ? visual with
            {
                PilotReadback = readback with { Command = CanonicalCommandType.ClearedApproach },
            }
            : visual;

    /// <summary>
    /// A JFAC that joins <paramref name="clearance"/>'s approach: naming it, or bare while the expected approach is unset
    /// or is that same approach. A bare JFAC resolves to the expected approach first (<c>DispatchJfac</c>), so a newer
    /// EAPP, or an expected visual (which JFAC refuses), takes the ordinary dispatch.
    /// </summary>
    private static bool JoinNamesActiveApproach(JoinFinalApproachCourseCommand jfac, ApproachClearance clearance, AircraftState aircraft)
    {
        if (jfac.ApproachId is not null)
        {
            return NamesActiveApproach(jfac.ApproachId, null, clearance, aircraft);
        }

        return (aircraft.Approach.Expected is not { } expected)
            || (!ApproachIds.TryParseVisual(expected, out _) && NamesActiveApproach(expected, null, clearance, aircraft));
    }

    /// <summary>
    /// A plain CAPP for <paramref name="clearance"/>'s approach that leaves the aircraft's phases in place: a lateral-only
    /// join is upgraded, and a full clearance still being flown (<see cref="CanContinueEstablishedApproach"/>) continues.
    /// </summary>
    private static bool ContinuesInPlace(ClearedApproachCommand capp, ApproachClearance clearance, AircraftState aircraft) =>
        IsPlainCappForApproach(capp, clearance, aircraft)
        && (clearance.LateralInterceptOnly || CanContinueEstablishedApproach(capp, clearance, aircraft));

    /// <summary>
    /// A plain, immediate, non-forced CAPP for <paramref name="clearance"/>'s approach (bare, or naming it). Forced (CAPPF),
    /// AT/DCT fixes, a maintain-until-altitude form and a different approach rebuild the approach via the full handler.
    /// </summary>
    private static bool IsPlainCappForApproach(ClearedApproachCommand capp, ApproachClearance clearance, AircraftState aircraft)
    {
        if (capp.Force || (capp.AtFix is not null) || (capp.DctFix is not null) || (capp.CrossFixAltitude is not null))
        {
            return false;
        }

        return NamesActiveApproach(capp.ApproachId, capp.AirportCode, clearance, aircraft);
    }

    /// <summary>True when <paramref name="approachId"/> is null or resolves to <paramref name="clearance"/>'s approach.</summary>
    private static bool NamesActiveApproach(string? approachId, string? airportCode, ApproachClearance clearance, AircraftState aircraft)
    {
        if (approachId is null)
        {
            return true;
        }

        string airport = airportCode ?? ResolveAirport(aircraft);
        string? resolvedId = NavigationDatabase.Instance.ResolveApproachId(airport, approachId);
        return (resolvedId is not null) && resolvedId.Equals(clearance.ApproachId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A full instrument clearance the aircraft is still flying (<see cref="IsApproachStillFlown"/>), which a same-approach
    /// CAPP continues in place. A visual clearance, a bare CAPP while a visual is expected, and a bare CAPP while a newer
    /// expected approach names a different one fall through: a bare CAPP resolves to the expected approach first, as the
    /// full handler does, and never turns a visual into an instrument approach here.
    /// </summary>
    private static bool CanContinueEstablishedApproach(ClearedApproachCommand capp, ApproachClearance clearance, AircraftState aircraft)
    {
        if (ApproachIds.TryParseVisual(clearance.ApproachId, out _))
        {
            return false;
        }

        if ((capp.ApproachId is null) && (aircraft.Approach.Expected is { } expected))
        {
            if (ApproachIds.TryParseVisual(expected, out _) || !NamesActiveApproach(expected, capp.AirportCode, clearance, aircraft))
            {
                return false;
            }
        }

        return IsApproachStillFlown(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// The phases of an approach the aircraft is flying: final, the course intercept, the approach's fixes, the
    /// hold-in-lieu and the procedure turn (AIM 5-4-9.a). A missed approach, its hold and an ATC hold are not.
    /// </summary>
    private static bool IsApproachStillFlown(Phase? phase) =>
        phase
            is FinalApproachPhase
                or InterceptCoursePhase
                or ProcedureTurnPhase
                or ApproachNavigationPhase { IsMissedApproach: false }
                or HoldingPatternPhase { IsHoldInLieu: true, IsMissedApproachHold: false };

    /// <summary>
    /// <c>JFAC, CAPP</c> for the approach the aircraft is cleared for. On final or intercepting the join adds nothing,
    /// so it is the CAPP in place; flying the approach's fixes it is the join alone (onto that approach's course), then
    /// the clearance upgraded in place, never restarted at the transition. Null — the ordinary dispatch — for any other
    /// phase, or a forced or rich CAPP. The JFAC has already been checked to join this approach.
    /// </summary>
    private static DispatchRoute? JoinThenClearInPlaceRoute(ClearedApproachCommand capp, ApproachClearance clearance, AircraftState aircraft)
    {
        if (!ContinuesInPlace(capp, clearance, aircraft))
        {
            return null;
        }

        return aircraft.Phases?.CurrentPhase switch
        {
            FinalApproachPhase or InterceptCoursePhase => DispatchRoute.ClearInPlace,
            ApproachNavigationPhase { IsMissedApproach: false } => DispatchRoute.JoinThenClearInPlace,
            _ => null,
        };
    }

    /// <summary>
    /// The join onto <paramref name="clearance"/>'s course, then the clearance upgraded in place; a refused join is the
    /// result. The turn-rate, turn-direction and follow overrides of the dropped chain are released first, as clearing a
    /// chain does, without its "cancelled" warning. The join's own clearance is replaced by <paramref name="clearance"/>,
    /// the same approach and course, so its missed-approach fixes, missed hold and procedure stay for a go-around.
    /// </summary>
    private static CommandResult JoinThenClear(CompoundCommand compound, ApproachClearance clearance, AircraftState aircraft, DispatchContext ctx)
    {
        ReleaseChainControlState(aircraft, clearedGoAround: false);
        CommandResult joined = NavigationCommandHandler.DispatchJfac(new JoinFinalApproachCourseCommand(clearance.ApproachId), aircraft);
        if (!joined.Success)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("[CAPP] {Callsign} JFAC, CAPP in place: join refused ({Message})", aircraft.Callsign, joined.Message);
            }

            return joined;
        }

        PhaseList phases =
            aircraft.Phases
            ?? throw new InvalidOperationException($"{aircraft.Callsign}: JFAC to {clearance.ApproachId} succeeded but left no phase list");
        if (phases.ActiveApproach is null)
        {
            throw new InvalidOperationException($"{aircraft.Callsign}: JFAC to {clearance.ApproachId} succeeded but left no active approach");
        }

        phases.ActiveApproach = clearance;
        return ClearApproachInPlace(compound, aircraft, clearance, ctx);
    }

    /// <summary>
    /// Clears <paramref name="clearance"/> — the approach the aircraft is already flying — in place: a lateral-only join is
    /// authorized to descend, a full clearance continues unchanged, and the approach-clearance speed rules apply again.
    /// Like any fresh transmission it first supersedes the queued work it conflicts with and cancels pending WAITs.
    /// </summary>
    private static CommandResult ClearApproachInPlace(
        CompoundCommand compound,
        AircraftState aircraft,
        ApproachClearance clearance,
        DispatchContext ctx
    )
    {
        aircraft.Queue.Blocks.AddRange(SupersedeForTransmission(compound, aircraft, ctx));
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[CAPP] {Callsign} cleared {Approach} in place (lateralOnly={LateralOnly}, phase={Phase})",
                aircraft.Callsign,
                clearance.ApproachId,
                clearance.LateralInterceptOnly,
                aircraft.Phases?.CurrentPhase?.Name
            );
        }

        // Authorize the descent on the join already in progress. The glideslope still gates on the
        // aircraft's lateral establishment (5°/0.15nm) — a relaxed join is not a PTACF forced
        // intercept, so ForcedInterceptCapture stays false and the gate is not bypassed even from a
        // steep cut. Like every approach clearance, the upgrade cancels the assigned speed and its flags and
        // restores the published speeds (7110.65 5-7-1.d (5-7-1.c for a restated speed)), and ends the STAR
        // with its last-crossed published speed (7110.65 5-7-1.e NOTE).
        clearance.LateralInterceptOnly = false;
        ApproachCommandHandler.CancelSpeedsForApproachClearance(aircraft);
        ApproachCommandHandler.RestateStandingInTrailReduction(aircraft);
        aircraft.Procedure.ActiveStarId = null;
        aircraft.Procedure.StarViaMode = false;
        aircraft.Procedure.StarViaTransmissionId = null;
        aircraft.Procedure.StarViaFloor = null;
        NavigationCommandHandler.DropSpeedReverts(aircraft);
        NavigationCommandHandler.RestorePublishedSpeedsOfEarlierCrossings(aircraft, ctx.TransmissionId);

        return Ok($"Cleared {clearance.ApproachId} approach, runway {RunwayIdentifier.ToDisplayDesignator(clearance.RunwayId)}");
    }

    /// <summary>
    /// The supersede a fresh, unconditional transmission runs in <see cref="DispatchCompoundCore"/> before it enqueues: queued
    /// blocks conflicting with the axes <paramref name="compound"/> takes now are dropped and the non-conflicting ones
    /// returned for the caller to put back, and the pending WAITs on those axes are cancelled unless a firing deferral is
    /// dispatching (<see cref="CancelDeferralsOnAxes"/>). An approach clearance or pattern entry, fired from a deferral too,
    /// also drops the expected approaches it overtakes (<see cref="DropExpectedApproaches"/>). The queue-clear warning names
    /// all of them. A compound that claims no axis (a bare WAIT) drops nothing and cancels nothing.
    /// </summary>
    private static List<CommandBlock> SupersedeForTransmission(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        List<CommandBlock> preserved = ClearForIncoming(compound, aircraft, ctx, out List<CommandBlock> dropped);
        List<DeferredDispatch> cancelled = ctx.PreserveConditionals ? [] : CancelDeferralsOnAxes(aircraft, compound);
        cancelled.AddRange(DropExpectedApproaches(compound, aircraft, preserved, ctx, dropped));
        EmitQueueClearWarning(aircraft, dropped, cancelled, compound);
        return preserved;
    }

    /// <summary>
    /// Cancels the controller's pending WAIT / BEHIND deferrals whose payload holds an axis an unconditional
    /// <paramref name="compound"/> takes now, and returns them for the queue-clear warning. A payload's axes are the ones it
    /// would hold queued (<see cref="CommandDescriber.GetQueuedCompoundDimensions"/>), so a deferred squawk, frequency or
    /// destination change, or one on another axis, is kept. A pilot-reaction delay is kept too, so commands issued in a row
    /// still fire in order. A reset (WARP, WARPG, DEL) cancels every one, reaction delays included.
    /// </summary>
    internal static List<DeferredDispatch> CancelDeferralsOnAxes(AircraftState aircraft, CompoundCommand compound)
    {
        bool isReset = CommandDescriber.IsResetCompound(compound);
        CommandDimension incomingDims = CommandDescriber.GetUnconditionalDimensions(compound);
        List<DeferredDispatch> cancelled = aircraft.DeferredDispatches.FindAll(Superseded);
        aircraft.DeferredDispatches.RemoveAll(Superseded);
        return cancelled;

        bool Superseded(DeferredDispatch d) =>
            isReset || (!d.IsReactionDelay && ((CommandDescriber.GetQueuedCompoundDimensions(d.Payload) & incomingDims) != CommandDimension.None));
    }

    /// <summary>
    /// <see cref="CancelDeferralsOnAxes"/> with the queue-clear warning that names what it cancelled, for a caller that
    /// supersedes outside the dispatch (the pilot-reaction deferral, <c>SimulationEngine.DeferForReaction</c>).
    /// </summary>
    internal static void CancelDeferralsOnAxesAndWarn(AircraftState aircraft, CompoundCommand compound)
    {
        List<DeferredDispatch> cancelled = CancelDeferralsOnAxes(aircraft, compound);
        EmitQueueClearWarning(aircraft, [], cancelled, compound);
    }

    /// <summary>
    /// The queue clear for an unconditional <paramref name="compound"/>: a reset (WARP, WARPG, DEL) drops every unapplied
    /// block, unless a firing deferral is dispatching it; anything else goes through <see cref="ClearConflictingBlocks"/> on
    /// the axes its unconditional blocks take (<see cref="CommandDescriber.GetUnconditionalDimensions"/>), so a queued block
    /// that occupies no axis (a squawk, an ident, a frequency change) survives even an instruction on every axis.
    /// </summary>
    internal static List<CommandBlock> ClearForIncoming(
        CompoundCommand compound,
        AircraftState aircraft,
        DispatchContext ctx,
        out List<CommandBlock> droppedBlocks
    )
    {
        if (!ctx.PreserveConditionals && CommandDescriber.IsResetCompound(compound))
        {
            droppedBlocks = WipeQueue(aircraft.Queue);
            return [];
        }

        CommandDimension incomingDims = CommandDescriber.GetUnconditionalDimensions(compound);
        return ClearConflictingBlocks(aircraft, incomingDims, ctx, ctx.PreserveConditionals, out droppedBlocks);
    }

    /// <summary>True when an unconditional block of <paramref name="compound"/> clears an approach or enters the pattern.</summary>
    private static bool ClearsForApproachOrPattern(CompoundCommand compound) =>
        compound
            .Blocks.Where(b => b.Condition is null)
            .SelectMany(b => b.Commands)
            .Any(c => CommandDescriber.IsApproachCommand(c) || CommandDescriber.IsPatternEntryCommand(c));

    /// <summary>
    /// An expected approach is advisory, and an approach clearance or pattern entry has precedence over it (AIM 4-4-10.g,
    /// the last clearance has precedence). When an unconditional block of <paramref name="compound"/> is one, every unapplied
    /// EAPP among <paramref name="blocks"/> is dropped (a block holding only EAPP whole, a mixed block split around it) into
    /// <paramref name="dropped"/>, and every pending controller WAIT / BEHIND whose payload holds an EAPP is cancelled and
    /// returned, both for the queue-clear warning. A pilot-reaction deferral is kept: it fires in issue order. EAPP's own
    /// dimensions stay None, so nothing else cancels it. The one EAPP drop, on every path that applies such a clearance:
    /// the dispatcher's supersede (firing deferrals included), the phase path's multi-block and single-block branches.
    /// </summary>
    private static List<DeferredDispatch> DropExpectedApproaches(
        CompoundCommand compound,
        AircraftState aircraft,
        List<CommandBlock> blocks,
        DispatchContext ctx,
        List<CommandBlock> dropped
    )
    {
        if (!ClearsForApproachOrPattern(compound))
        {
            return [];
        }

        DropExpectedApproachBlocks(blocks, ctx, dropped);
        return TakeExpectedApproachDeferrals(compound, aircraft.DeferredDispatches);
    }

    /// <summary>
    /// The deferral half of <see cref="DropExpectedApproaches"/>: removes from <paramref name="pool"/> and returns every
    /// controller WAIT / BEHIND whose payload holds an EAPP, when <paramref name="compound"/> clears for an approach or enters
    /// the pattern. The pool is the aircraft's pending deferrals at issue, or the ones the engine set aside while a deferral
    /// fires (<see cref="CancelExpectedApproachDeferralsAndWarn"/>).
    /// </summary>
    private static List<DeferredDispatch> TakeExpectedApproachDeferrals(CompoundCommand compound, List<DeferredDispatch> pool)
    {
        if (!ClearsForApproachOrPattern(compound))
        {
            return [];
        }

        List<DeferredDispatch> cancelled = pool.FindAll(HoldsExpectedApproach);
        pool.RemoveAll(HoldsExpectedApproach);
        return cancelled;

        static bool HoldsExpectedApproach(DeferredDispatch d) =>
            !d.IsReactionDelay && d.Payload.Blocks.SelectMany(b => b.Commands).Any(c => c is ExpectApproachCommand);
    }

    /// <summary>
    /// For the engine firing a deferred <paramref name="compound"/>: the expected-approach WAITs among the deferrals it set
    /// aside for the fire (<paramref name="pool"/>) are cancelled by the same rule as at issue, and named in the queue-clear
    /// warning.
    /// </summary>
    internal static void CancelExpectedApproachDeferralsAndWarn(AircraftState aircraft, CompoundCommand compound, List<DeferredDispatch> pool)
    {
        List<DeferredDispatch> cancelled = TakeExpectedApproachDeferrals(compound, pool);
        EmitQueueClearWarning(aircraft, [], cancelled, compound);
    }

    /// <summary>
    /// The queue half of <see cref="DropExpectedApproaches"/>: an applied block already fired and is left alone. A block that
    /// cannot be split (its parsed commands missing or out of line with its tracked ones) is dropped whole when it describes
    /// an EAPP, as <see cref="SplitBlockNonConflicting"/> drops an unsplittable conflicting block.
    /// </summary>
    private static void DropExpectedApproachBlocks(List<CommandBlock> blocks, DispatchContext ctx, List<CommandBlock> dropped)
    {
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            CommandBlock block = blocks[i];
            if (block.IsApplied)
            {
                continue;
            }

            if ((block.ParsedCommands is { } commands) && (commands.Count == block.Commands.Count))
            {
                SplitOutExpectedApproach(blocks, i, commands, ctx, dropped);
            }
            else if (DescribesExpectedApproach(block))
            {
                Log.LogWarning("Dropping unsplittable queued block '{Block}' whole: it holds an expected approach", block.Description);
                dropped.Add(block);
                blocks.RemoveAt(i);
            }
        }
    }

    private static bool DescribesExpectedApproach(CommandBlock block) =>
        (block.ParsedCommands?.Any(c => c is ExpectApproachCommand) == true)
        || block.Description.Contains("EAPP ", StringComparison.OrdinalIgnoreCase);

    /// <summary>Drops the EAPP of <paramref name="blocks"/>[<paramref name="index"/>]: the block whole, or split around it.</summary>
    private static void SplitOutExpectedApproach(
        List<CommandBlock> blocks,
        int index,
        List<ParsedCommand> commands,
        DispatchContext ctx,
        List<CommandBlock> dropped
    )
    {
        List<int> eapp = IndicesWhere(commands, c => c is ExpectApproachCommand);
        if (eapp.Count == 0)
        {
            return;
        }

        CommandBlock block = blocks[index];
        List<int> rest = IndicesWhere(commands, c => c is not ExpectApproachCommand);
        if (rest.Count == 0)
        {
            dropped.Add(block);
            blocks.RemoveAt(index);
            return;
        }

        dropped.Add(RebuildKeeping(block, eapp, ctx));
        blocks[index] = RebuildKeeping(block, rest, ctx);
    }

    private static List<int> IndicesWhere(List<ParsedCommand> commands, Func<ParsedCommand, bool> predicate) =>
        [.. Enumerable.Range(0, commands.Count).Where(i => predicate(commands[i]))];

    /// <summary>Empties <paramref name="queue"/> and returns its unapplied blocks, the ones a reset loses.</summary>
    private static List<CommandBlock> WipeQueue(CommandQueue queue)
    {
        // Every passed block was applied, so scanning from the start reports exactly the unapplied blocks.
        List<CommandBlock> dropped = queue.Blocks.FindAll(b => !b.IsApplied);
        queue.Blocks.Clear();
        return dropped;
    }

    /// <summary>
    /// True for the one phase-transparent command that still owns a control axis: <c>EXP &lt;alt&gt;</c>
    /// assigns an altitude, so it has to supersede conflicting queued vertical blocks rather than
    /// take the queue-preserving fast path. Everything else on the transparent list is either
    /// genuinely dimensionless (squawk, RFIS, bare EXP) or a pattern modifier — and those classify
    /// as <see cref="CommandDimension.All"/>, so clearing on their behalf would wipe the queued
    /// pattern entry they exist to modify.
    /// </summary>
    private static bool NeedsVerticalSupersede(ParsedCommand cmd) => cmd is ExpediteCommand { Altitude: not null };

    /// <summary>
    /// A condition-free block whose every command is phase-transparent (broad
    /// <see cref="CommandDescriber.IsPhaseTransparent"/> list). Such a block leading a
    /// `;`-sequenced compound peels off and applies immediately in
    /// <see cref="DispatchCompoundCore"/> instead of driving the phase gate.
    /// </summary>
    private static bool IsFullyTransparentBlock(ParsedBlock block) =>
        block.Condition is null && block.Commands.Count > 0 && block.Commands.All(IsTransparentCommand);

    /// <summary>
    /// Splits a parallel block that opens with one or more <c>APT</c>s into that leading run and the rest
    /// (<c>APT OAK, ELB 28L 4, CLAND</c> → head <c>APT OAK</c>, tail <c>ELB 28L 4, CLAND</c>), so the
    /// destination is in force before the siblings that read it resolve their runway. Null — no split —
    /// when the block is conditional, holds a single command, opens with anything but <c>APT</c>, or is
    /// <c>APT</c> all through: the tail is never empty, and an all-transparent block belongs to the
    /// <c>;</c>-head peel and the all-transparent fast path instead. Only <c>APT</c> is taken; the rest of
    /// the phase-transparent list is not order-free and keeps its place among its siblings.
    /// </summary>
    private static (ParsedBlock Head, ParsedBlock Tail)? TakeLeadingDestinationChanges(ParsedBlock block)
    {
        if (block.Condition is not null || block.Commands.Count <= 1)
        {
            return null;
        }

        List<ParsedCommand> leading = [.. block.Commands.TakeWhile(cmd => cmd is ChangeDestinationCommand)];
        if (leading.Count == 0 || leading.Count == block.Commands.Count)
        {
            return null;
        }

        return (new ParsedBlock(null, leading), new ParsedBlock(null, [.. block.Commands.Skip(leading.Count)]));
    }

    /// <summary>
    /// Applies a transparent head block immediately and dispatches the rest of the compound fresh, joining
    /// the two responses with <paramref name="successSeparator"/> — <c>" ; then "</c> for a sequential head,
    /// <c>", "</c> for commands peeled off the front of one parallel block, which the RPO typed as one
    /// instant. The head is applied through <see cref="ApplyTransparentCompound"/>, which stops at its first
    /// failing command: a head that fails returns alone, but a multi-command head may already have applied
    /// the commands ahead of the failure. A head that applied is named in the failure of whatever follows it,
    /// so the RPO reads which half of the transmission took effect.
    /// </summary>
    private static CommandResult PeelTransparentHead(
        ParsedBlock head,
        CompoundCommand remainder,
        string successSeparator,
        AircraftState aircraft,
        DispatchContext ctx
    )
    {
        CommandResult headResult = ApplyTransparentCompound(new CompoundCommand([head]) { SourceText = remainder.SourceText }, aircraft, ctx);
        if (!headResult.Success)
        {
            return headResult;
        }

        CommandResult tailResult = DispatchCompoundCore(remainder, aircraft, AfterDestinationChange(head, aircraft, ctx));
        string headMsg = headResult.Message ?? "";
        if (string.IsNullOrEmpty(headMsg))
        {
            return tailResult;
        }

        return tailResult.Success
            ? tailResult with
            {
                Message = string.IsNullOrEmpty(tailResult.Message) ? headMsg : $"{headMsg}{successSeparator}{tailResult.Message}",
            }
            : tailResult with
            {
                Message = $"{headMsg}; but {tailResult.Message}",
            };
    }

    /// <summary>
    /// <c>APT</c>: the destination change, and for an airborne aircraft the new destination's own ground layout
    /// (<see cref="DispatchContext.LayoutForAirport"/>, by airport, never the nearer of departure and destination), so a
    /// name a following <c>LAND @HELI1</c> resolves is looked up at the airport the aircraft is now bound for. An aircraft
    /// on the ground, or airborne low over the field its layout covers (<see cref="GroundCommandHandler.IsOnFieldForAirTaxi"/>),
    /// keeps that layout: its ground phases run on the field under it.
    /// </summary>
    private static CommandResult ChangeDestination(AircraftState aircraft, ChangeDestinationCommand dest, DispatchContext ctx)
    {
        CommandResult result = FlightPlanCommandHandler.TryChangeDestination(aircraft, dest.Airport);
        if (
            result.Success
            && !aircraft.IsOnGround
            && !IsLowOverItsField(aircraft)
            && (ctx.LayoutForAirport?.Invoke(aircraft.FlightPlan.Destination) is { } layout)
        )
        {
            aircraft.Ground.Layout = layout;
        }

        return result;
    }

    // Only the field elevation is read; the room's active runways are not used.
    /// <summary>Whether <paramref name="aircraft"/> is low over the field its current ground layout covers.</summary>
    private static bool IsLowOverItsField(AircraftState aircraft) =>
        (aircraft.Ground.Layout is { } current)
        && GroundCommandHandler.IsOnFieldForAirTaxi(aircraft, current, BuildMinimalContext(aircraft, ActiveRunways.Empty, current).FieldElevation);

    /// <summary>
    /// The context the rest of a compound runs in after <paramref name="head"/> applied: when the head changed an airborne
    /// aircraft's destination, the ground layout <see cref="ChangeDestination"/> switched it to; otherwise unchanged.
    /// </summary>
    private static DispatchContext AfterDestinationChange(ParsedBlock head, AircraftState aircraft, DispatchContext ctx) =>
        (!aircraft.IsOnGround && head.Commands.Any(cmd => cmd is ChangeDestinationCommand) && (aircraft.Ground.Layout is { } layout))
            ? ctx with
            {
                GroundLayout = layout,
            }
            : ctx;

    private static bool IsAllTransparent(CompoundCommand compound)
    {
        foreach (ParsedBlock block in compound.Blocks)
        {
            if (block.Condition is not null)
            {
                return false;
            }

            foreach (ParsedCommand cmd in block.Commands)
            {
                if (cmd is UnsupportedCommand)
                {
                    return false;
                }

                if (!CommandDescriber.IsPhaseTransparent(CommandDescriber.ToCanonicalType(cmd)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static CommandResult ApplyTransparentCompound(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        // Transparent commands intentionally bypass DCT-fix validation — preserve that
        // by overriding the flag on a per-call basis.
        DispatchContext transparentCtx = ctx with
        {
            ValidateDctFixes = false,
        };
        var messages = new List<string>();
        foreach (ParsedBlock block in compound.Blocks)
        {
            foreach (ParsedCommand cmd in block.Commands)
            {
                CommandResult result = ApplyTransparentCommand(cmd, compound, aircraft, ctx, transparentCtx);
                if (!result.Success)
                {
                    return WithRejectedCommand(result, cmd);
                }

                if (!string.IsNullOrEmpty(result.Message))
                {
                    messages.Add(result.Message);
                }
            }
        }

        return new CommandResult(true, string.Join(", ", messages));
    }

    /// <summary>
    /// Applies one phase-transparent command. An expedite with an altitude is an altitude assignment: on an approach leg it
    /// follows <see cref="ApproachAltitudeVerdict"/> here too, since this fast path never reaches the phase gate or
    /// <see cref="BuildApplyAction"/>. A cancel happens only once the command is known to succeed: it is first validated on a
    /// clone (<see cref="DryRunValidate"/>), and a refusal returns with the approach, its phases and the queue untouched.
    /// </summary>
    private static CommandResult ApplyTransparentCommand(
        ParsedCommand cmd,
        CompoundCommand compound,
        AircraftState aircraft,
        DispatchContext ctx,
        DispatchContext transparentCtx
    )
    {
        ApproachAltitudeOutcome? altitudeVerdict = aircraft.Phases?.CurrentPhase is { } phase
            ? ApproachAltitudeVerdict(cmd, aircraft, phase, ctx)
            : null;
        if ((altitudeVerdict == ApproachAltitudeOutcome.CancelApproach) && (RefusedApproachCancel(cmd, aircraft, transparentCtx) is { } refused))
        {
            return refused;
        }

        if (NeedsVerticalSupersede(cmd))
        {
            List<CommandBlock> preserved = ClearConflictingBlocks(
                aircraft,
                CommandDimension.Vertical,
                ctx,
                preserveTriggeredBlocks: false,
                out List<CommandBlock>? dropped
            );
            EmitQueueClearWarning(aircraft, dropped, [], compound);
            aircraft.Queue.Blocks.AddRange(preserved);
        }

        if (altitudeVerdict == ApproachAltitudeOutcome.KeepAndHold)
        {
            return ApplyAndHoldApproachAltitude(cmd, aircraft, transparentCtx);
        }

        if (altitudeVerdict == ApproachAltitudeOutcome.CancelApproach)
        {
            ClearPhaseChain(aircraft, CommandDescriber.DescribeNatural(cmd));
        }

        return ApplyCommand(cmd, aircraft, transparentCtx);
    }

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

    private static CommandResult ApplyCommandCore(ParsedCommand command, AircraftState aircraft, DispatchContext ctx)
    {
        Random rng = ctx.Rng;
        bool validateDctFixes = ctx.ValidateDctFixes;

        switch (command)
        {
            // --- Heading ---
            case FlyHeadingCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyHeading(cmd, aircraft), aircraft);
            case TurnLeftCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyTurnLeft(cmd, aircraft), aircraft);
            case TurnRightCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyTurnRight(cmd, aircraft), aircraft);
            case LeftTurnCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyLeftTurn(cmd, aircraft), aircraft);
            case RightTurnCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyRightTurn(cmd, aircraft), aircraft);
            case FlyPresentHeadingCommand:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyFlyPresentHeading(aircraft), aircraft);
            case ForceHeadingCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyForceHeading(cmd, aircraft), aircraft);

            // --- Altitude ---
            case ClimbMaintainCommand cmd:
                return NavigationCommandHandler.CancelEarlierCrossingAltitudes(
                    FlightCommandHandler.ApplyClimbMaintain(cmd, aircraft, ctx.GroundLayout),
                    aircraft,
                    ctx.TransmissionId
                );
            case DescendMaintainCommand cmd:
                return NavigationCommandHandler.CancelEarlierCrossingAltitudes(
                    FlightCommandHandler.ApplyDescendMaintain(cmd, aircraft, ctx.GroundLayout),
                    aircraft,
                    ctx.TransmissionId
                );
            case MaintainPresentAltitudeCommand:
                return NavigationCommandHandler.CancelEarlierCrossingAltitudes(
                    FlightCommandHandler.ApplyMaintainPresentAltitude(aircraft, ctx.GroundLayout),
                    aircraft,
                    ctx.TransmissionId
                );
            case ForceAltitudeCommand cmd:
                return FlightCommandHandler.ApplyForceAltitude(cmd, aircraft);

            // --- Speed ---
            case SpeedCommand cmd:
                return FlightCommandHandler.ApplySpeed(cmd, aircraft, ctx);
            case ResumeNormalSpeedCommand:
                return FlightCommandHandler.ApplyResumeNormalSpeed(aircraft, ctx);
            case ResumePublishedSpeedCommand:
                return FlightCommandHandler.ApplyResumePublishedSpeed(aircraft, ctx);
            case ReduceToFinalApproachSpeedCommand:
                return FlightCommandHandler.ApplyReduceToFinalApproachSpeed(aircraft, ctx);
            case DeleteSpeedRestrictionsCommand:
                return FlightCommandHandler.ApplyDeleteSpeedRestrictions(aircraft, ctx);
            case ExpediteCommand cmd:
                return FlightCommandHandler.ApplyExpedite(cmd, aircraft, ctx.GroundLayout);
            case NormalRateCommand:
                return FlightCommandHandler.ApplyNormalRate(aircraft);
            case MachCommand cmd:
                return FlightCommandHandler.ApplyMach(cmd, aircraft, ctx);
            case SpeedMaxCommand:
                return FlightCommandHandler.ApplySpeedMax(aircraft, ctx);
            case ForceSpeedCommand cmd:
                return FlightCommandHandler.ApplyForceSpeed(cmd, aircraft, ctx);
            case ForceFinalApproachSpeedCommand:
                return FlightCommandHandler.ApplyForceFinalApproachSpeed(aircraft, ctx);

            // --- Squawk ---
            case SquawkCommand cmd:
                return FlightCommandHandler.ApplySquawk(cmd, aircraft);
            case SquawkResetCommand:
                return FlightCommandHandler.ApplySquawkReset(aircraft);
            case SquawkVfrCommand:
                return FlightCommandHandler.ApplySquawkVfr(aircraft);
            case SquawkNormalCommand:
                return FlightCommandHandler.ApplySquawkNormal(aircraft);
            case SquawkStandbyCommand:
                return FlightCommandHandler.ApplySquawkStandby(aircraft);
            case IdentCommand:
                return FlightCommandHandler.ApplyIdent(aircraft);
            case RandomSquawkCommand:
                return FlightCommandHandler.ApplyRandomSquawk(aircraft, rng);

            // --- Direct-to ---
            // Every direct-to shape is checked in one place: each of the seven has its own handler,
            // and a guard added to only some of them is the kind of half-wiring that reads as
            // working. AP/1B routes are one-way and reversals are prohibited.
            case ParsedCommand
                when DirectToFixes(command) is { } directFixes
                    && FlightCommandHandler.RejectBackwardsMilitaryRouteDirect(directFixes, aircraft) is { } rejection:
                return rejection;

            case DirectToCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyDirectTo(cmd, aircraft, validateDctFixes), aircraft);
            case ForceDirectToCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyForceDirectTo(cmd, aircraft), aircraft);
            case ProceedOnCourseCommand:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyOnCourse(aircraft), aircraft);
            case ConstrainedForceDirectToCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyConstrainedForceDirectTo(cmd, aircraft, ctx), aircraft);
            case AppendDirectToCommand cmd:
                return FlightCommandHandler.ApplyAppendDirectTo(cmd, aircraft, validateDctFixes);
            case AppendForceDirectToCommand cmd:
                return FlightCommandHandler.ApplyAppendForceDirectTo(cmd, aircraft);
            case TurnLeftDirectToCommand cmd:
                return EndingPublishedSpeedFloor(
                    FlightCommandHandler.ApplyTurnDirectTo(cmd.Fixes, aircraft, validateDctFixes, TurnDirection.Left),
                    aircraft
                );
            case TurnRightDirectToCommand cmd:
                return EndingPublishedSpeedFloor(
                    FlightCommandHandler.ApplyTurnDirectTo(cmd.Fixes, aircraft, validateDctFixes, TurnDirection.Right),
                    aircraft
                );

            // --- Warp ---
            case WarpCommand cmd:
                return FlightCommandHandler.ApplyWarp(cmd, aircraft);
            case WarpGroundCommand cmd:
                return FlightCommandHandler.ApplyWarpGround(cmd, aircraft, ctx.GroundLayout);

            // --- Turn rate ---
            case SetTurnRateCommand cmd:
                return FlightCommandHandler.ApplySetTurnRate(cmd, aircraft);
            case ClearTurnRateCommand:
                return FlightCommandHandler.ApplyClearTurnRate(aircraft);

            // --- Misc ---
            case DeleteCommand:
                aircraft.Ground.PendingAutoDelete = true;
                return Ok($"{aircraft.Callsign} marked for delete");
            case CancelAutoDeleteCommand:
            {
                int removed = RemoveQueuedDeleteBlocks(aircraft);
                aircraft.Ground.AutoDeleteExempt = true;
                aircraft.Ground.NoDeleteRequested = true;
                aircraft.Ground.PendingAutoDelete = false;
                string msg =
                    removed > 0
                        ? $"Auto-delete cancelled ({removed} pending {(removed == 1 ? "block" : "blocks")} cleared); aircraft will remain on the scope"
                        : "Auto-delete cancelled; aircraft will remain on the scope";
                return Ok(msg);
            }
            case WaitCommand cmd:
                return Ok($"Wait {cmd.Seconds} seconds");
            case WaitDistanceCommand cmd:
                return Ok($"Wait {cmd.DistanceNm} nm");
            case SayCommand sayCmd:
                ctx.TerminalEmitter?.Invoke(new TerminalEntry("Say", aircraft.Callsign, sayCmd.Text));
                return Ok("");
            case ReportCommand reportCmd:
                return NavigationCommandHandler.DispatchReport(reportCmd, aircraft, ctx);
            case SaySpeedCommand:
                ctx.TerminalEmitter?.Invoke(new TerminalEntry("SaySpeed", aircraft.Callsign, PilotSayBuilder.BuildSpeed(aircraft)));
                return Ok("");
            case SayMachCommand:
                ctx.TerminalEmitter?.Invoke(new TerminalEntry("SayMach", aircraft.Callsign, PilotSayBuilder.BuildMach(aircraft)));
                return Ok("");
            case SayAltitudeCommand:
            {
                string altitudeAnswer = PilotSayBuilder.BuildAltitude(aircraft);
                if (ctx.SoloTrainingMode)
                {
                    // Solo queues the answer on the frequency, so it follows the readback of the commands before it.
                    PilotResponder.QueueSoloPilotReadback(aircraft, altitudeAnswer, PilotResponder.SourceSayReadback);
                    return Ok("");
                }

                ctx.TerminalEmitter?.Invoke(new TerminalEntry("SayAltitude", aircraft.Callsign, altitudeAnswer));
                return Ok("");
            }
            case SayHeadingCommand:
                ctx.TerminalEmitter?.Invoke(new TerminalEntry("SayHeading", aircraft.Callsign, PilotSayBuilder.BuildHeading(aircraft)));
                return Ok("");
            case SayPositionCommand:
                ctx.TerminalEmitter?.Invoke(new TerminalEntry("SayPosition", aircraft.Callsign, PilotSayBuilder.BuildPosition(aircraft)));
                return Ok("");
            case SayExitFixEstimateCommand:
                ctx.TerminalEmitter?.Invoke(
                    new TerminalEntry("SayExitFixEstimate", aircraft.Callsign, PilotSayBuilder.BuildExitFixEstimate(aircraft, ctx.SessionNowUtc))
                );
                return Ok("");
            case SayExpectedApproachCommand:
                ctx.TerminalEmitter?.Invoke(
                    new TerminalEntry("SayExpectedApproach", aircraft.Callsign, PilotSayBuilder.BuildExpectedApproach(aircraft))
                );
                return Ok("");

            // --- Contact / Frequency change (M10.1.4) ---
            case ContactCommand contactCmd:
                return ContactCommandHandler.HandleContact(contactCmd, aircraft, ctx);
            case FrequencyChangeApprovedCommand:
                return ContactCommandHandler.HandleFrequencyChangeApproved(aircraft, ctx);
            case ClearedBravoAirspaceCommand:
                ImplicitBravoClearance.GrantExplicit(aircraft, Data.Airspace.AirspaceDatabase.Default);
                return Ok("Cleared through Bravo airspace");
            case RemainOutsideBravoCommand rmob:
                return Ok(
                    ImplicitBravoClearance.ApplyRemainOutside(
                        aircraft,
                        rmob.Minutes,
                        Data.Airspace.AirspaceDatabase.Default,
                        ctx.ScenarioElapsedSeconds
                    )
                );
            case AcknowledgePilotContactCommand:
                aircraft.HasControllerAcknowledgedInitialContact = true;
                return Ok("Radio contact acknowledged");
            case SayAgainCommand sayAgain:
                return PilotRepeat.HandleSayAgain(sayAgain, aircraft, ctx);

            // --- Navigation commands ---
            case JoinRadialOutboundCommand cmd:
                return EndingPublishedSpeedFloor(NavigationCommandHandler.DispatchJrado(cmd, aircraft), aircraft);
            case JoinRadialInboundCommand cmd:
                return EndingPublishedSpeedFloor(NavigationCommandHandler.DispatchJradi(cmd, aircraft), aircraft);
            case DepartFixCommand cmd:
                return EndingPublishedSpeedFloor(NavigationCommandHandler.DispatchDepartFix(cmd, aircraft), aircraft);
            case CrossFixCommand cmd:
                return NavigationCommandHandler.DispatchCrossFix(cmd, aircraft, ctx);
            case ClimbViaCommand cmd:
                return NavigationCommandHandler.DispatchClimbVia(cmd, aircraft, ctx);
            case DescendViaCommand cmd:
                return NavigationCommandHandler.DispatchDescendVia(cmd, aircraft, ctx.TransmissionId);
            case DescendViaExceptSpeedCommand cmd:
                return NavigationCommandHandler.DispatchDescendViaExceptSpeed(cmd, aircraft, ctx);

            // RWY assigns the arrival/departure runway, which is a route decision rather than a surface one, so it
            // must apply with no phase active too — the tower switch has the same arm for the phase path.
            // TryAssignRunway creates the PhaseList itself when there is none.
            case AssignRunwayCommand assignRwy:
                return GroundCommandHandler.TryAssignRunway(aircraft, assignRwy.RunwayId);

            case ExpectApproachCommand eapp when ApproachIds.TryParseVisual(eapp.ApproachId, out string? visualRunwayId):
                return ApproachCommandHandler.TryExpectVisualApproach(visualRunwayId, eapp.AirportCode, aircraft);

            case ExpectApproachCommand eapp:
            {
                ApproachCommandHandler.ResolvedApproach eappResolved = ApproachCommandHandler.ResolveApproach(
                    eapp.ApproachId,
                    eapp.AirportCode,
                    aircraft
                );
                if (!eappResolved.Success)
                {
                    return new CommandResult(false, eappResolved.Error);
                }
                (CifpApproachProcedure? eappProc, RunwayInfo? eappRunway, string _) = eappResolved;
                aircraft.Approach.Expected = eappProc.ApproachId;
                // Telling a pilot to expect "ILS 30" implies the arrival runway is 30. Set
                // DestinationRunway so the active STAR can load its runway transition (and
                // anything else that keys off the assigned runway) without a separate RWY.
                aircraft.Procedure.SetDestinationRunway(eappRunway.Designator, fromStar: false);
                // If a STAR is already active, extend the live NavigationRoute with the
                // runway transition for the new runway — otherwise the published vector
                // segment off the STAR's final fix never enters the route until CAPP.
                NavigationCommandHandler.ExtendActiveStarWithRunwayTransition(aircraft, eappRunway.Designator);
                return Ok(ApproachCommandHandler.ExpectApproachRsp(eapp.ApproachId, eappProc));
            }

            case ListApproachesCommand cmd:
                return NavigationCommandHandler.DispatchListApproaches(cmd, aircraft);
            case JoinStarCommand cmd:
                return NavigationCommandHandler.DispatchJarr(cmd, aircraft);
            case JoinAirwayCommand cmd:
                return EndingPublishedSpeedFloor(NavigationCommandHandler.DispatchJawy(cmd, aircraft), aircraft);
            case ClearedIntoMilitaryRouteCommand cmd:
                return MilitaryRouteCommandHandler.DispatchClearedInto(cmd, aircraft, ctx);
            case MaintainMilitaryRouteAltitudesCommand:
                return MilitaryRouteCommandHandler.DispatchMaintainRouteAltitudes(aircraft);
            case ClearedOutOfMilitaryRouteCommand cmd:
                return MilitaryRouteCommandHandler.DispatchClearedOutOf(cmd, aircraft);
            case ClearedToConductRefuelingCommand cmd:
                return MilitaryRouteCommandHandler.DispatchClearedToConductRefueling(cmd, aircraft);
            case HoldingPatternCommand cmd:
                return NavigationCommandHandler.DispatchHoldingPattern(cmd, aircraft, ctx);
            case JoinFinalApproachCourseCommand cmd:
                return NavigationCommandHandler.DispatchJfac(cmd, aircraft);

            // --- Approach commands ---
            // A bare CAPP after EAPP VIS{rwy} clears that visual, as CVA {rwy} would; its visual readback replaces the
            // CAPP clause the controller issued, since a visual is no instrument approach to read back as "cleared approach".
            case ClearedApproachCommand bareCapp when BareCappAsVisual(bareCapp, aircraft) is { } bareVisual:
                return AsCappReadback(
                    ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryClearedVisualApproach(bareVisual, aircraft, ctx))
                );
            case ClearedApproachCommand cmd:
                return ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryClearedApproach(cmd, aircraft, ctx.TransmissionId));
            case JoinApproachCommand or ClearedApproachStraightInCommand or JoinApproachStraightInCommand:
                return ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryJoinApproach(command, aircraft, ctx.TransmissionId));
            case PositionTurnAltitudeClearanceCommand cmd:
                return ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryPtac(cmd, aircraft));
            case ClearedVisualApproachCommand cmd:
                return ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, ctx));
            case ReportFieldInSightCommand:
                return NavigationCommandHandler.DispatchReportFieldInSight(aircraft, ctx);
            case ReportFieldAdvisoryCommand cmd:
                return NavigationCommandHandler.DispatchReportFieldAdvisory(cmd, aircraft, ctx);
            case ReportFieldInSightForcedCommand:
                return NavigationCommandHandler.DispatchReportFieldInSightForced(aircraft, ctx);
            case ReportTrafficInSightCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficInSight(aircraft, cmd.TargetCallsign, ctx);
            case ReportTrafficAdvisoryCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficAdvisory(cmd, aircraft, ctx);
            case ReportTrafficRelativeCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficRelative(cmd, aircraft, ctx);
            case ReportTrafficPatternCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficPattern(cmd, aircraft, ctx);
            case ReportTrafficLandmarkCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficLandmark(cmd, aircraft, ctx);
            case ReportTrafficInSightForcedCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficInSightForced(aircraft, cmd.TargetCallsign, ctx);
            case SafetyAlertCommand cmd:
                return NavigationCommandHandler.DispatchSafetyAlert(cmd, aircraft, ctx);
            case WakeAdvisoryCommand:
                return Ok("Caution wake turbulence");

            // --- Pattern entry commands ---
            case EnterLeftDownwindCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Downwind,
                        RunwayId = cmd.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightDownwindCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Downwind,
                        RunwayId = cmd.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterLeftCrosswindCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Crosswind,
                        RunwayId = cmd.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightCrosswindCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Crosswind,
                        RunwayId = cmd.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterLeftBaseCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Base,
                        RunwayId = cmd.RunwayId,
                        FinalDistanceNm = cmd.FinalDistanceNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightBaseCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Base,
                        RunwayId = cmd.RunwayId,
                        FinalDistanceNm = cmd.FinalDistanceNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterFinalCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        // EF has no L/R in its verb — let TryEnterPattern infer from runway (28R parallel to 28L → Right, single runway → Left).
                        RequestedDirection = null,
                        EntryLeg = PatternEntryLeg.Final,
                        RunwayId = cmd.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case PatternSizeCommand cmd:
                return PatternCommandHandler.TrySetPatternSize(
                    aircraft,
                    cmd.SizeNm,
                    ctx.ActiveRunways,
                    ctx.SoloTrainingMode,
                    ctx.RpoShowPilotSpeech,
                    ctx.GroundLayout
                );
            case Plan270Command:
                return PatternCommandHandler.TryPlan270(aircraft);

            // Helicopter commands. The dispatch context carries the resolved layout (the aircraft's cached
            // one, else the engine's resolution from its flight plan / airport) — an airborne spawn has no
            // cached layout, and the phase-active arm already uses the resolved one.
            case ClearedTakeoffPresentCommand ctopp:
                return DepartureClearanceHandler.TryClearedTakeoffPresent(ctopp, aircraft, ctx.GroundLayout);
            case AirTaxiCommand atxi:
                return GroundCommandHandler.TryAirTaxi(aircraft, atxi.DestinationToken, ctx.GroundLayout);
            case LandCommand land:
                return GroundCommandHandler.TryLand(aircraft, land, ctx.GroundLayout);

            // Hold commands (orbit/hover)
            case HoldPresentPosition360Command hpp:
                return PatternCommandHandler.TryHoldPresentPosition(aircraft, hpp.Direction);
            case HoldPresentPositionHoverCommand:
                return PatternCommandHandler.TryHoldPresentPosition(aircraft, null);
            case HoldAtFixOrbitCommand hfix:
                return PatternCommandHandler.TryHoldAtFix(aircraft, hfix.FixName, hfix.Lat, hfix.Lon, hfix.Direction);
            case HoldAtFixHoverCommand hfixH:
                return PatternCommandHandler.TryHoldAtFix(aircraft, hfixH.FixName, hfixH.Lat, hfixH.Lon, null);

            // --- Tower commands (also dispatched via TryApplyTowerCommand in the phase path) ---
            case ClearedToLandCommand ctl:
                return PatternCommandHandler.TryClearedToLand(ctl, aircraft, ctx);
            case ForceLandingCommand:
                return PatternCommandHandler.TryForceLanding(aircraft, ctx);
            case LandAndHoldShortCommand lahso:
                return PatternCommandHandler.TryLandAndHoldShort(lahso, aircraft, ctx.GroundLayout, ctx);
            case CancelLandingClearanceCommand:
                return PatternCommandHandler.TryCancelLandingClearance(aircraft);
            case GoAroundCommand ga:
                return PatternCommandHandler.TryGoAround(ga, aircraft, ctx.GroundLayout);
            case MakeLeftTrafficCommand mlt:
                return PatternCommandHandler.TryChangePatternDirection(
                    aircraft,
                    PatternDirection.Left,
                    mlt.RunwayId,
                    mlt.Altitude,
                    activeRunways: ctx.ActiveRunways,
                    ctx.GroundLayout
                );
            case MakeRightTrafficCommand mrt:
                return PatternCommandHandler.TryChangePatternDirection(
                    aircraft,
                    PatternDirection.Right,
                    mrt.RunwayId,
                    mrt.Altitude,
                    activeRunways: ctx.ActiveRunways,
                    ctx.GroundLayout
                );
            case MakeLeft360Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Left, 360);
            case MakeRight360Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Right, 360);
            case MakeLeft270Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Left, 270);
            case MakeRight270Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Right, 270);

            // Pattern modifiers (also dispatched via TryApplyTowerCommand in the phase path).
            // Present here so they can arm a pending pattern entry when no phase is active yet —
            // e.g. EXT DOWNWIND / SA / MNA issued while ERD sits queued behind DCT VPCOL.
            case ExtendPatternCommand ext:
                return PatternCommandHandler.TryExtendPattern(aircraft, ext.Leg, activeRunways: ctx.ActiveRunways, ctx.GroundLayout);
            case MakeShortApproachCommand:
                return PatternCommandHandler.TryMakeShortApproach(aircraft);
            case MakeNormalApproachCommand:
                return PatternCommandHandler.TryMakeNormalApproach(aircraft);

            // Option clearances (also dispatched via TryApplyTowerCommand in the phase path). Present
            // here for the same reason as the modifiers above: with no phase they must reach their
            // handler so it can pre-issue the clearance against a queued pattern entry. Without these
            // arms they fall to the default NoDispatcherArm rejection instead.
            case TouchAndGoCommand tg:
                return PatternCommandHandler.TrySetupTouchAndGo(
                    aircraft,
                    tg.RunwayId,
                    new OptionPatternModifier(tg.TrafficPattern, tg.PatternRunwayId, tg.PatternAltitude),
                    ctx
                );
            case StopAndGoCommand sg:
                return PatternCommandHandler.TrySetupStopAndGo(
                    aircraft,
                    new OptionPatternModifier(sg.TrafficPattern, sg.PatternRunwayId, sg.PatternAltitude),
                    ctx
                );
            case LowApproachCommand la:
                return PatternCommandHandler.TrySetupLowApproach(
                    aircraft,
                    new OptionPatternModifier(la.TrafficPattern, la.PatternRunwayId, la.PatternAltitude),
                    ctx,
                    la.AtOrAboveAltitude,
                    la.AtOrAboveAltitudeText
                );
            case ClearedForOptionCommand opt:
                return PatternCommandHandler.TrySetupClearedForOption(
                    aircraft,
                    new OptionPatternModifier(opt.TrafficPattern, opt.PatternRunwayId, opt.PatternAltitude),
                    ctx
                );

            case FollowCommand follow:
                return TryAirborneFollow(aircraft, follow, ctx);

            // --- Flight plan ---
            // Scenario presets and conditional forms (`AT 5000 APT KOAK`) reach this switch via the
            // queued-block apply path — yaat-server's interactive intercept only covers the bare,
            // unconditioned command. The server's flight-plan change tracker picks the mutation up
            // for CRC/training broadcasts on the next tick.
            case ChangeDestinationCommand dest:
                return ChangeDestination(aircraft, dest, ctx);

            case CancelIfrCommand:
                if (aircraft.FlightPlan.IsVfr)
                {
                    return new CommandResult(false, "Aircraft is already VFR");
                }
                aircraft.FlightPlan.FlightRules = "VFR";
                aircraft.FlightPlan.Altitude = PlannedAltitude.Vfr(null);
                return Ok("IFR cancelled, aircraft is now VFR");

            case UnsupportedCommand cmd:
                return new CommandResult(false, $"Command not yet supported: {cmd.RawText}");

            case SquawkAllCommand
            or SquawkNormalAllCommand
            or SquawkStandbyAllCommand:
                return ApplyChainedGlobal(command, aircraft, ctx);

            case var strip when TrackEngine.IsStripCommand(strip):
                // A strip verb has no effect on the aircraft, so it is queued rather than applied here: the
                // engine's own TickStripDispatches step drains the queue into StripCommandHandler at the end of the
                // second, which is what lets a preset/deferred/triggered strip verb land after the aviation dispatch
                // instead of falling to the no-dispatcher-arm default below.
                aircraft.PendingStripDispatches.Add(new PendingStripDispatch(strip, ctx.IsScenarioScripted));
                return Ok(CommandDescriber.DescribeNatural(strip));

            default:
                // No handler arm for this command in the current context. Keep the command type in the
                // log for bug triage, but give the user a plain, actionable message. The most common
                // trigger is a ground command (TAXI/PUSH/…) sent to an airborne aircraft.
                Log.LogWarning(
                    "No dispatcher arm for {CommandType} ({Description}) on {Callsign}",
                    command.GetType().Name,
                    CommandDescriber.DescribeNatural(command),
                    aircraft.Callsign
                );
                string fallbackMessage =
                    CommandDescriber.IsGroundCommand(command) && !aircraft.IsOnGround
                        ? GroundCommandRequiresGroundMessage(command)
                        : $"Unable to {CommandDescriber.DescribeInstruction(command)}";
                return new CommandResult(false, fallbackMessage, NoDispatcherArm: true);
        }
    }

    /// <summary>
    /// Strips every queued block that carries a <see cref="DeleteCommand"/> and returns how many were
    /// removed. Backs <c>NODEL</c>: a pending delete must die whatever armed it — <c>ONHS DEL</c>,
    /// <c>CROSS 28R; DEL</c>, <c>AT FIXIE DEL</c>. Leaving one behind is not a cosmetic miss: when it
    /// eventually fires it raises <see cref="AircraftGroundOps.PendingAutoDelete"/>, which deliberately
    /// bypasses the <see cref="AircraftGroundOps.AutoDeleteExempt"/> flag NODEL just set, so the
    /// aircraft would disappear despite the cancel.
    /// </summary>
    private static int RemoveQueuedDeleteBlocks(AircraftState aircraft)
    {
        CommandQueue queue = aircraft.Queue;
        var removed = new List<CommandBlock>();

        for (int i = queue.Blocks.Count - 1; i >= 0; i--)
        {
            if (!queue.Blocks[i].HasDeleteCommand)
            {
                continue;
            }

            removed.Add(queue.Blocks[i]);
            queue.Blocks.RemoveAt(i);
        }

        return removed.Count;
    }

    /// <summary>
    /// Validates the immediately-applied commands in a compound by running them
    /// on a snapshot clone of the aircraft. Only the first block is dry-run,
    /// and only when it has no condition — every other block is deferred:
    /// either it has an explicit AT/LV/etc. trigger, or it sits in the queue
    /// behind the previous block's tracked commands and only fires once the
    /// aircraft sequences past them. By that time the aircraft is in a
    /// different state, so dry-running deferred handlers against current
    /// state produces false rejections (e.g. <c>DCT VPCBT; ERB 28R</c> would
    /// reject "too close for base" at present position even though ERB would
    /// fire at VPCBT well outside the base-entry floor).
    ///
    /// Syntax/parse-level errors still bubble up — the parser rejects unknown
    /// verbs and malformed args before <see cref="DispatchCompound"/> is
    /// called. Handler-level failures on deferred blocks surface as
    /// <see cref="AircraftState.PendingWarnings"/> entries at the trigger
    /// fire moment (see <see cref="FlightPhysics.ApplyBlock"/>).
    /// </summary>
    private static CommandResult? DryRunValidate(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx, bool clearsPhaseChain)
    {
        if (HoldShortAheadOfRouteRefusal(compound, aircraft) is { } holdShortRefusal)
        {
            return holdShortRefusal;
        }

        if (compound.Blocks.Count == 0 || compound.Blocks[0].Condition is not null)
        {
            // First block is conditional → entire compound is deferred behind a
            // trigger. Cannot meaningfully evaluate handler feasibility against
            // current state; fire-time evaluation owns this.
            return null;
        }

        AircraftState clone = CloneForDryRun(aircraft, ctx);
        DispatchContext dryCtx = DryRunContext(ctx);
        ParsedBlock firstBlock = compound.Blocks[0];

        // Model the real dispatch path's pre-application queue clear on the clone so a block whose
        // application reads the queue (a pattern modifier scanning for a queued entry) is validated
        // against the same post-clear queue it will actually see. Without this, a modifier-led compound
        // (e.g. "EXT DOWNWIND; CLAND") passes dry-run against the intact clone queue but fails on the
        // real aircraft after ClearConflictingBlocks wipes the queued entry — a silent-wipe-then-fail.
        // A conditional first block already returned above, so the real path always clears here
        // (non-conditional-incoming); mirror its dims and preserve flag. ClearConflictingBlocks is a
        // partition — it removes every pending block and returns the survivors — so the clone has to model
        // the caller's re-append too, or a handler that reads the queue to accept sees a queue the real
        // aircraft will never have.
        List<CommandBlock> clonePreserved = ClearForIncoming(compound, clone, ctx, out _);
        clone.Queue.Blocks.AddRange(clonePreserved);

        // The real path clears the phase chain for a first block the phase gate lets clear it, before anything applies, so
        // the block's later commands meet no phase gate there; the clone keeps its chain (the driver is validated against it
        // as before) and judges no later command at the gate.
        return DryRunFirstBlock(firstBlock, clone, dryCtx, judgeLaterAtGate: !clearsPhaseChain);
    }

    /// <summary>
    /// Applies <paramref name="firstBlock"/> to the dry-run <paramref name="clone"/> in order, returning the first refusal or
    /// null. With <paramref name="judgeLaterAtGate"/>, every command but the block's phase-gate driver
    /// (<see cref="FindPhaseGateDriverIndex(ParsedBlock)"/>) is judged at the then-current phase's gate as a fired block judges
    /// it (<see cref="ApplyUnclaimed"/>).
    /// </summary>
    private static CommandResult? DryRunFirstBlock(ParsedBlock firstBlock, AircraftState clone, DispatchContext dryCtx, bool judgeLaterAtGate)
    {
        // A CFIX in a block that keeps the approach is applied with the direct, on the chain (ApproachDirectCrossings).
        bool keepsApproach = ApproachDirectTo.KeepsApproach(clone, firstBlock.Commands);
        int driverIdx = FindPhaseGateDriverIndex(firstBlock);
        int dryPresentAltitudeFt = ApproachCommandHandler.PresentAltitudeRoundedToTravel(clone);
        for (int index = 0; index < firstBlock.Commands.Count; index++)
        {
            ParsedCommand cmd = firstBlock.Commands[index];
            if (keepsApproach && ApproachDirectCrossings.IsCarriedCrossing(cmd))
            {
                continue;
            }

            DispatchContext cmdCtx = ForBlockCommand(dryCtx, firstBlock.Commands, index, dryPresentAltitudeFt);
            CommandResult result = DryRunApplyCommand(cmd, clone, cmdCtx, judgeAtGate: judgeLaterAtGate && (index != driverIdx));
            if (!result.Success)
            {
                return WithRejectedCommand(result, cmd);
            }
        }

        return null;
    }

    /// <summary>
    /// A snapshot clone of <paramref name="aircraft"/> for a dry run, discarded afterwards. Internal so a test can pin
    /// its fidelity to the real aircraft, block for block.
    /// </summary>
    internal static AircraftState CloneForDryRun(AircraftState aircraft, DispatchContext ctx)
    {
        var clone = AircraftState.FromSnapshot(aircraft.ToSnapshot(), ctx.GroundLayout);

        // A snapshot carries no block ParsedCommands, and the engine's rehydration never runs on a clone, so a queued block
        // a conflicting incoming command only partly overlaps would be dropped whole here while the real aircraft splits it
        // and keeps the rest. Copy the live parse across, block for block: a copy is exact, where a re-parse could diverge.
        CopyParsedCommandsOntoClone(aircraft, clone);

        // PendingObservations is ephemeral runtime state that no snapshot carries, so the clone comes back with an empty
        // list — and a bare FOLLOWF or RTISF that folds in a still-pending traffic acquisition would be rejected here
        // for a reason the real aircraft does not have. The clone is discarded, so sharing the entries is safe.
        clone.PendingObservations.AddRange(aircraft.PendingObservations);

        // The boundary hold a dispatch lifts off the list for its whole span (BeginHoldLift) is runtime state no snapshot
        // carries; without it the clone would judge a block against an aircraft that never held at the boundary.
        clone.LiftedBoundaryHold = aircraft.LiftedBoundaryHold;
        return clone;
    }

    /// <summary>
    /// Gives each of the clone's queue blocks the real block's parsed commands at the same index, so a conflict splits the
    /// clone exactly as it splits the real aircraft. A count mismatch (the clone's queue must mirror the real one's order)
    /// copies nothing and warns; a block whose transmission id differs from the real block at its index is skipped and
    /// counted in the warning, leaving it unsplittable as it was.
    /// </summary>
    private static void CopyParsedCommandsOntoClone(AircraftState aircraft, AircraftState clone)
    {
        if (clone.Queue.Blocks.Count != aircraft.Queue.Blocks.Count)
        {
            Log.LogWarning(
                "{Callsign}: dry-run clone queue holds {CloneCount} blocks against the real queue's "
                    + "{RealCount}, so its queued blocks keep no parsed commands",
                aircraft.Callsign,
                clone.Queue.Blocks.Count,
                aircraft.Queue.Blocks.Count
            );
            return;
        }

        int mismatched = 0;
        for (int i = 0; i < clone.Queue.Blocks.Count; i++)
        {
            CommandBlock real = aircraft.Queue.Blocks[i];
            CommandBlock cloned = clone.Queue.Blocks[i];
            if (real.TransmissionId != cloned.TransmissionId)
            {
                mismatched++;
                continue;
            }

            if ((real.ParsedCommands is { } parsed) && (parsed.Count == cloned.Commands.Count))
            {
                cloned.ParsedCommands = [.. parsed];
            }
        }

        if (mismatched > 0)
        {
            Log.LogWarning(
                "{Callsign}: {Mismatched} of {Total} dry-run clone queue blocks carry another transmission id "
                    + "than the real block at their index, so they keep no parsed commands",
                aircraft.Callsign,
                mismatched,
                clone.Queue.Blocks.Count
            );
        }
    }

    /// <summary>The context a dry run applies its commands under.</summary>
    private static DispatchContext DryRunContext(DispatchContext ctx)
    {
        // Dry-run uses a deterministic RNG and suppresses auto-cross-runway side effects and terminal emission.
        // The clone is discarded; emitting SAY broadcasts here would surface phantom pilot transmissions before the
        // trigger actually fires. DCT-fix validation stays ENABLED: the real path clears conflicting queue blocks and
        // every deferred dispatch before applying the first block, so a rejection that reaches ApplyBlock destroys
        // unrelated pending work on its way out. Catching it here keeps the contract that a rejected command leaves
        // state unchanged.
        return ctx with
        {
            Rng = new Random(0),
            AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            TerminalEmitter = null,
            ScriptedArm = ctx.ScriptedArm is null ? null : static (_, _) => new CommandResult(true, ""),
        };
    }

    /// <summary>
    /// The issue-time verdict on a reaction-delayed compound: the refusal an immediate dispatch of it would return from
    /// <see cref="DryRunValidate"/>, or null. It follows the immediate dispatch's routing (<see cref="PlanDispatchRoute"/>, then
    /// the phase gate on a clone) and its context — the transmission id handed back afterwards, the boundary hold lifted as
    /// <see cref="DispatchCompoundCore"/> lifts it — so a compound an immediate dispatch applies without the dry run (a
    /// phase-transparent or in-place route, a tower command the phase gate handles) gets no verdict here and is judged when its
    /// deferral fires, and so does every pre-gate refusal but the go-around fold's. That refusal alone is a pure function of the
    /// typed block and is returned at issue; the others (the takeoff-clearance fold, a carried crossing) read aircraft state
    /// such as the held-short taxiway and are judged when the deferral fires. That fire-time dispatch runs under the deferred
    /// context (<c>PreserveConditionals</c> set), so it can still differ: state changes during the delay, and the fire-time
    /// "[Deferred] could not apply" warning stays the backstop.
    /// </summary>
    internal static CommandResult? ValidateAtIssue(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if (
            (compound.Blocks.Count == 0)
            || IsLoneAssume(compound)
            || (RefuseUnroutedScriptedVerb(compound, ctx) is not null)
            || (FindChainedNonCompoundable(compound) is not null)
        )
        {
            return null;
        }

        int lastTransmissionId = aircraft.Queue.LastTransmissionId;
        DispatchContext transmissionCtx = ForTransmission(compound, aircraft, ctx);
        HoldLift? lift = BeginHoldLift(aircraft);
        try
        {
            return DryRunVerdictOnRoute(compound, aircraft, transmissionCtx);
        }
        finally
        {
            EndHoldLift(aircraft, lift);
            RewindTransmission(aircraft, lastTransmissionId);
        }
    }

    /// <summary>
    /// The dry run's refusal when the dispatch would route <paramref name="compound"/> to it; null otherwise. The go-around
    /// fold's refusal alone is returned as it stands, being a pure function of the typed block; every other pre-gate refusal
    /// reads aircraft state and is judged when the deferral fires.
    /// </summary>
    private static CommandResult? DryRunVerdictOnRoute(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        DispatchRoutePlan plan = PlanDispatchRoute(compound, aircraft, ctx);
        if ((plan.Route == DispatchRoute.Refused) && plan.FoldRefusal)
        {
            return plan.Refusal;
        }

        PhaseGateOnClone gate = plan.Route switch
        {
            DispatchRoute.DryRun => PhaseGateOnClone.ReachesDryRun,
            DispatchRoute.PhaseGate => PhaseGateReachesDryRun(plan.Compound, aircraft, plan.Ctx),
            _ => PhaseGateOnClone.Handled,
        };
        if (gate == PhaseGateOnClone.Handled)
        {
            return null;
        }

        bool clearsPhaseChain = ClearsPhaseChainFor(plan.Compound, aircraft, gate == PhaseGateOnClone.ClearsThePhase);
        return DryRunValidate(plan.Compound, aircraft, plan.Ctx, clearsPhaseChain);
    }

    /// <summary>
    /// Whether <see cref="DispatchWithPhase"/> lets <paramref name="compound"/> through to the dry run (no result, or the
    /// clear-the-phases sentinel), judged on a dry-run clone since a tower command it handles applies as it goes.
    /// </summary>
    private static PhaseGateOnClone PhaseGateReachesDryRun(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        AircraftState clone = CloneForDryRun(aircraft, ctx);
        if (clone.Phases?.CurrentPhase is not { } clonePhase)
        {
            return PhaseGateOnClone.Handled;
        }

        CommandResult? gate = DispatchWithPhase(compound, clone, clonePhase, DryRunContext(ctx));
        if (gate is null)
        {
            return PhaseGateOnClone.ReachesDryRun;
        }

        return ReferenceEquals(gate, PhaseShouldBeCleared) ? PhaseGateOnClone.ClearsThePhase : PhaseGateOnClone.Handled;
    }

    /// <summary>What <see cref="PhaseGateReachesDryRun"/> saw the phase gate do on a clone.</summary>
    private enum PhaseGateOnClone
    {
        /// <summary>The gate handled or refused the compound itself: no dry run follows.</summary>
        Handled,

        /// <summary>The gate let the compound through with the phase standing.</summary>
        ReachesDryRun,

        /// <summary>The gate let the compound through to clear the phase once it validates.</summary>
        ClearsThePhase,
    }

    /// <summary>
    /// Whether the dispatch clears the phase chain before the first block applies: the phase gate asked for it and the block
    /// does not keep the cleared approach (a direct to a fix on it re-points the chain instead, <see cref="ApproachDirectTo"/>).
    /// </summary>
    private static bool ClearsPhaseChainFor(CompoundCommand compound, AircraftState aircraft, bool shouldClearPhases) =>
        shouldClearPhases && !ApproachDirectTo.KeepsApproach(aircraft, compound.Blocks[0].Commands);

    /// <summary>
    /// The rejection a ground verb earns when the aircraft is airborne. Shared by the dispatcher's no-arm fallback
    /// and the dry-run ground guard so the user reads the same sentence whichever one rejects the command.
    /// </summary>
    private static string GroundCommandRequiresGroundMessage(ParsedCommand cmd) =>
        $"{CommandDescriber.DescribeInstruction(cmd)} requires the aircraft to be on the ground";

    /// <summary>
    /// Applies a single command during dry-run validation. Handles both normal
    /// commands (via ApplyCommand) and tower-only commands that are normally
    /// dispatched through TryApplyTowerCommand.
    /// </summary>
    private static CommandResult DryRunApplyCommand(ParsedCommand cmd, AircraftState clone, DispatchContext ctx, bool judgeAtGate)
    {
        // Try the tower-command path first if phases are active — it handles
        // CTO, CLAND, LUAW, go-around, pattern turns, etc.
        if ((clone.Phases?.CurrentPhase is { } currentPhase) && (DryRunAtPhase(cmd, clone, currentPhase, ctx, judgeAtGate) is { } phaseResult))
        {
            return phaseResult;
        }

        // Then try ApplyCommand — handles flight, nav, pattern entry, etc.
        CommandResult result = ApplyCommand(cmd, clone, ctx);
        return result.NoDispatcherArm ? DryRunNoArm(cmd, clone) : result;
    }

    /// <summary>
    /// A dry-run command with a phase active: a tower handler's result when one claims it; else, for a later command of the
    /// block (<paramref name="judgeAtGate"/>) that no approach-altitude rule takes (<see cref="ApproachAltitudeVerdict"/>), the
    /// then-current phase's refusal (<see cref="SiblingGateRefusal"/>). Null otherwise: the command applies phase-less.
    /// </summary>
    private static CommandResult? DryRunAtPhase(ParsedCommand cmd, AircraftState clone, Phase currentPhase, DispatchContext ctx, bool judgeAtGate)
    {
        if (TryApplyTowerCommand(cmd, clone, currentPhase, ctx, firedFromQueue: false) is { } towerResult)
        {
            return towerResult;
        }

        if ((!judgeAtGate) || (ApproachAltitudeVerdict(cmd, clone, currentPhase, ctx) is not null))
        {
            return null;
        }

        return SiblingGateRefusal(cmd, currentPhase);
    }

    /// <summary>A dry-run command no phase-less dispatcher arm handles.</summary>
    private static CommandResult DryRunNoArm(ParsedCommand cmd, AircraftState clone)
    {
        // Tower command without phases — give a descriptive error.
        if (CommandDescriber.IsTowerCommand(cmd))
        {
            return new CommandResult(false, $"{CommandDescriber.DescribeNatural(cmd)} requires an active runway assignment");
        }

        // A ground command with no phase-less arm reaches here for an airborne aircraft. The real path would reject
        // it in ApplyBlock — after the queue was already cleared — so reject it here, with the message the real
        // path uses, and leave the queue untouched. NoDispatcherArm is carried through with it: the flag is what
        // tells WithRejectedCommand not to stamp a RejectedCommandType, which would otherwise make the solo pilot
        // answer a taxi-to-an-airborne-aircraft with a spoken "unable".
        if (CommandDescriber.IsGroundCommand(cmd) && !clone.IsOnGround)
        {
            return new CommandResult(false, GroundCommandRequiresGroundMessage(cmd), NoDispatcherArm: true);
        }

        // Commands not handled at the Sim level (e.g. DEL, server-side commands)
        // cannot be validated here — assume valid.
        return new CommandResult(true, "");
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
    /// assigned altitude and a direct to one fix as its <see cref="DirectFixDeparture"/>, the forms <c>CTO H270</c>,
    /// <c>CTO 050</c> and <c>CTO DCT SUNOL</c> build; a forced direct, or a direct to several fixes, leaves the block for a block
    /// of its own right behind the clearance, as <c>CTO; DCTF SUNOL</c> queues it, and so does any direct beside a pattern exit
    /// (<c>CTO MRC, DCT SUNOL</c>). A sibling whose slot the clearance already
    /// fills refuses the transmission. Every other sibling stays in the block for the phase gate. A dispatch-time rewrite, run
    /// on every route that reaches the phase gate or the dry run, so the dry run and the dispatch judge the same block.
    /// </summary>
    /// <returns>The refusal for a slot the clearance already fills, or null with <paramref name="compound"/> folded.</returns>
    private static CommandResult? FoldDepartureNavigationIntoTakeoffClearance(ref CompoundCommand compound)
    {
        List<ParsedBlock> blocks = [.. compound.Blocks];
        for (int i = 0; i < blocks.Count; i++)
        {
            if (FoldDepartureSiblings(blocks, i) is { } refusal)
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
        IsAfterDepartureDirect(cmd) || ((cto.Departure is PatternExitDeparture) && (cmd is DirectToCommand));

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
    /// direct with skipped fixes would lose that detail, so it stays in the block for the phase gate.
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
    /// as 7110.65 words it ("turn 30 degrees right"), and "runway heading" or the circuit ("right closed traffic").
    /// </summary>
    private static string DescribeAssignedDeparture(DepartureInstruction departure) =>
        departure switch
        {
            FlyHeadingDeparture or DirectFixDeparture or OnCourseDeparture or PresentPositionHoverDeparture => DepartureClearanceHandler
                .FormatDepartureInstructionSuffix(departure)
                .TrimStart(',', ' '),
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
    /// The takeoff-clearance rewrites every reading of typed text runs before it becomes blocks: the traffic direction
    /// (<see cref="FoldTrafficDirectionIntoTakeoffClearance"/>), then the departure navigation
    /// (<see cref="FoldDepartureNavigationIntoTakeoffClearance"/>). The dispatch (<see cref="PlanRewrittenRoute"/>) and the
    /// snapshot restore (<see cref="RehydrateRestoredBlock"/>) both call it, so a restored block matches the folded block
    /// that was queued.
    /// </summary>
    /// <returns>The refusal of the first rewrite that refuses, or null with <paramref name="compound"/> folded.</returns>
    private static CommandResult? FoldIntoTakeoffClearance(ref CompoundCommand compound) =>
        FoldTrafficDirectionIntoTakeoffClearance(ref compound) ?? FoldDepartureNavigationIntoTakeoffClearance(ref compound);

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

        // Build a description of the deferred payload
        string payloadDesc = string.Join(
            " ; then ",
            payloadBlocks.Select(b => string.Join(", ", b.Commands.Select(CommandDescriber.DescribeNatural)))
        );

        DeferredDispatch deferred;
        string timerDesc;
        if (waitCmd is not null)
        {
            deferred = new DeferredDispatch(waitCmd.Seconds, payload)
            {
                SourceText = compound.SourceText,
                IsScenarioScripted = ctx.IsScenarioScripted,
                ActingAs = ctx.ActingAs,
            };
            timerDesc = $"{waitCmd.Seconds}s";
        }
        else if (waitDistCmd is not null)
        {
            deferred = new DeferredDispatch(payload, waitDistCmd.DistanceNm)
            {
                SourceText = compound.SourceText,
                IsScenarioScripted = ctx.IsScenarioScripted,
                ActingAs = ctx.ActingAs,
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

        string payloadDesc = string.Join(
            " ; then ",
            payloadBlocks.Select(b => string.Join(", ", b.Commands.Select(CommandDescriber.DescribeNatural)))
        );

        // The deferred-dispatch carries its own GiveWayTarget gate; no need to mirror
        // it onto aircraft.Ground.Hold during the wait — the aircraft remains under its
        // prior phase control until the condition fires and the payload dispatches.
        aircraft.DeferredDispatches.Add(
            new DeferredDispatch(payload, gw.TargetCallsign)
            {
                SourceText = compound.SourceText,
                IsScenarioScripted = ctx.IsScenarioScripted,
                ActingAs = ctx.ActingAs,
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
    /// dimension supersedes the queue and pending WAITs: there is nothing for the gate to protect), or a bare WAIT keeping
    /// the phase (<see cref="IsBareWaitKeepingThePhase"/>).
    /// </summary>
    private static bool BypassesPhaseGate(ParsedCommand firstCmd, AircraftState aircraft, Phase currentPhase, CanonicalCommandType cmdType) =>
        IsPhaseTransparentCommand(cmdType) || IsSimControlBypass(cmdType) || IsBareWaitKeepingThePhase(firstCmd, aircraft, currentPhase, cmdType);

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
            Log.LogWarning(
                "{Callsign}: {Command} passed the dry run of its block but failed on the aircraft",
                aircraft.Callsign,
                CommandDescriber.DescribeNatural(diverged)
            );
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
                ForBlockCommand(towerBlock.Ctx, gateBlock.Commands, i, presentAltitudeFt)
            );
            if (subResult is { Success: false })
            {
                return new TowerBlockOutcome(collected.Failure(subResult, sibling), WithRejectedCommand(subResult, sibling), sibling);
            }

            collected.Observe(subResult);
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

        /// <summary>Starts the collection with the driver's result: its message, when it has one, its handler readbacks and its taxi readback.</summary>
        public TowerSiblingMessages(CommandResult towerResult)
        {
            if (!string.IsNullOrEmpty(towerResult.Message))
            {
                _messages.Add(towerResult.Message);
            }

            _readbacks.AddRange(towerResult.PilotReadbacks);
            _taxiReadback.Observe(towerResult);
        }

        /// <summary>Collects an applied sibling's message, its re-route and its taxi readback; null (nothing applied) is skipped.</summary>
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
            _taxiReadback.Observe(subResult);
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
                }
            ).WithPilotReadbacks(_taxiReadback.Settle(_readbacks, gateBlock.Commands, aircraft));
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
    private static CommandResult? ApplyParallelSibling(ParsedCommand sibling, AircraftState aircraft, Phase currentPhase, DispatchContext ctx)
    {
        Phase phase = aircraft.Phases?.CurrentPhase ?? currentPhase;
        bool transparent = IsTransparentCommand(sibling);

        // Mirror ApplyTransparentCompound: transparent commands bypass DCT-fix validation.
        DispatchContext siblingCtx = transparent ? ctx with { ValidateDctFixes = false } : ctx;
        return ApproachAltitudeVerdict(sibling, aircraft, phase, siblingCtx) switch
        {
            ApproachAltitudeOutcome.KeepAndHold => ApplyAndHoldApproachAltitude(sibling, aircraft, siblingCtx),
            ApproachAltitudeOutcome.CancelApproach => CancelApproachAndApply(sibling, aircraft, siblingCtx),
            _ => transparent ? ApplyCommand(sibling, aircraft, siblingCtx) : ApplyNonTransparentSibling(sibling, aircraft, phase, ctx),
        };
    }

    /// <summary>
    /// A non-transparent sibling of a parallel block, decided the way a lone command is decided in
    /// <see cref="DispatchWithPhase"/>: an unsupported verb is refused, a command that never reaches the phase gate
    /// (<see cref="ReachesPhaseGate"/> — the phase-transparent RFIS/RTIS/REPORT/SafetyAlert/WakeAdvisory/NODEL family and
    /// the sim-control WARP/WARPG bypass) applies without it, a tower handler claims the sibling when it has an arm for
    /// it, and the phase gate otherwise.
    /// </summary>
    private static CommandResult? ApplyNonTransparentSibling(ParsedCommand sibling, AircraftState aircraft, Phase phase, DispatchContext ctx)
    {
        if (sibling is UnsupportedCommand unsupported)
        {
            return new CommandResult(false, $"Command not yet supported: {unsupported.RawText}");
        }

        if (!ReachesPhaseGate(sibling))
        {
            return ApplyCommand(sibling, aircraft, ctx);
        }

        return TryApplyTowerCommand(sibling, aircraft, phase, ctx, firedFromQueue: false) ?? JudgeSiblingAtPhaseGate(sibling, aircraft, phase, ctx);
    }

    /// <summary>
    /// A non-transparent sibling of a parallel block that no tower handler claims, judged at the phase gate the way a
    /// lone command is judged in <see cref="DispatchWithPhase"/>: a rejection refuses the whole transmission
    /// (<see cref="SiblingGateRefusal"/>); a command that clears the phase is skipped as before (null); an allowed one applies
    /// with the caller's non-transparent context (so DCT-fix validation stays on) and, once it applied, notifies the active
    /// phase as a lone command does (<see cref="NotifyPhaseCommandAccepted"/>) — a turn that reduced the speed puts it back
    /// when it ends unless the phase knows a speed was taken over mid-manoeuvre.
    /// </summary>
    private static CommandResult? JudgeSiblingAtPhaseGate(ParsedCommand sibling, AircraftState aircraft, Phase phase, DispatchContext ctx)
    {
        if (SiblingGateRefusal(sibling, phase) is { } refusal)
        {
            return refusal;
        }

        if (phase.CanAcceptCommand(PhaseGateType(CommandDescriber.ToCanonicalType(sibling))).ClearsThePhase)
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
    /// The refusal of a later command of a parallel block that the then-current phase rejects at its gate: the whole
    /// transmission is refused, "unable {command}: {reason}". Null when the command never reaches the phase gate
    /// (<see cref="ReachesPhaseGate"/>), and when the phase accepts it or would be cleared by it (a sibling that clears the
    /// phase keeps its own handling). The one judge for every site: a typed block's dry run (<see cref="DryRunApplyCommand"/>),
    /// a tower driver's siblings (<see cref="JudgeSiblingAtPhaseGate"/>) and a fired block (<see cref="ApplyUnclaimed"/>).
    /// </summary>
    private static CommandResult? SiblingGateRefusal(ParsedCommand cmd, Phase phase)
    {
        if (!ReachesPhaseGate(cmd))
        {
            return null;
        }

        CommandAcceptance acceptance = phase.CanAcceptCommand(PhaseGateType(CommandDescriber.ToCanonicalType(cmd)));
        if (!acceptance.IsRejected)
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

    /// <summary>
    /// The pilot's refusal of a bare go-around (no heading, runway heading, altitude or traffic-pattern direction) on an
    /// instrument approach leg outside the published final approach fix, where the published missed approach does not start
    /// from here: "unable go-around, {where}, request vectors". Null when the go-around stands: no approach clearance, another
    /// phase, an instruction given, a visual approach, inside the FAF, or no assigned runway to measure from.
    /// </summary>
    private static CommandResult? RefuseBareGoAroundOutsideFaf(GoAroundCommand ga, AircraftState aircraft, Phase currentPhase, DispatchContext ctx)
    {
        if ((aircraft.Phases?.ActiveApproach is null) || !ApproachAltitudeHold.IsApproachPhase(currentPhase) || GivesGoAroundInstruction(ga))
        {
            return null;
        }

        // A visual approach has no final approach fix and no published missed approach: a go-around ends it from anywhere.
        if (VisualApproachHelper.IsOnVisualApproach(aircraft))
        {
            return null;
        }

        if (aircraft.Phases?.AssignedRunway is not { } runway)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "{Callsign}: bare go-around on {Phase} with no assigned runway; the outside-FAF refusal does not apply",
                    aircraft.Callsign,
                    currentPhase.Name
                );
            }

            return null;
        }

        if (FinalApproachFix.IsInsidePublishedFaf(aircraft, runway, ctx.GroundLayout))
        {
            return null;
        }

        string where = currentPhase switch
        {
            ProcedureTurnPhase => "we're in the procedure turn",
            HoldingPatternPhase => "we're in the hold",
            _ => "we're outside the final approach fix",
        };
        PilotSpeechText unable = PilotResponder.BuildUnableGoAroundRequestVectors(aircraft, where);
        return new CommandResult(false, unable.Terminal) { PilotUnable = unable };
    }

    /// <summary>A go-around that carries an instruction: a heading, runway heading, an altitude or a traffic-pattern direction.</summary>
    private static bool GivesGoAroundInstruction(GoAroundCommand ga) =>
        (ga.AssignedMagneticHeading is not null) || ga.RunwayHeading || (ga.TargetAltitude is not null) || (ga.TrafficPattern is not null);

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

    private static CommandResult? TryApplyTowerCommand(
        ParsedCommand command,
        AircraftState aircraft,
        Phase currentPhase,
        DispatchContext ctx,
        bool firedFromQueue
    )
    {
        CommandResult? result = TryApplyTowerCommandCore(command, aircraft, currentPhase, ctx, firedFromQueue);
        EmitProcedureAdvisory(result, aircraft, ctx);

        // Any tower or ground instruction ends a CLANDF rollout's licence to backtrack on its own: from here the
        // controller directs the aircraft (AIM 4-3-21.a).
        if ((result is { Success: true }) && aircraft.IsOnGround && (aircraft.Phases is { ForcedRollout: true } phases))
        {
            phases.ForcedRollout = false;
        }

        return result;
    }

    /// <summary>
    /// <c>CROSS</c>. At a taxiway hold short with a takeoff or line-up clearance later in the transmission
    /// (<see cref="DispatchContext.CrossFeedsFollowingClearance"/>), the crossing belongs to that clearance's implicit taxi, which
    /// carries it (<see cref="DispatchContext.CrossingsClearedInTransmission"/>): the CROSS itself installs nothing. A single
    /// runway the held taxiway's route never reaches taxis on along that taxiway across it
    /// (<see cref="GroundCommandHandler.TryCrossFromTaxiwayHold"/>); anything else is the ordinary crossing clearance.
    /// </summary>
    private static CommandResult ApplyCross(
        CrossRunwayCommand cross,
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx,
        GroundCommandHandler.TaxiDispatch taxiDispatch
    )
    {
        if (ctx.CrossFeedsFollowingClearance && CarriesIntoClearance(cross) && (GroundCommandHandler.HeldShortTaxiway(aircraft) is not null))
        {
            return Ok(CommandDescriber.DescribeNatural(cross));
        }

        return (groundLayout is not null) && GroundCommandHandler.CrossesFromTaxiwayHold(aircraft, cross)
            ? GroundCommandHandler.TryCrossFromTaxiwayHold(aircraft, cross, groundLayout, taxiDispatch)
            : GroundCommandHandler.TryCrossRunway(aircraft, cross, groundLayout, ctx.FindAircraft, ctx.ActiveRunways);
    }

    /// <summary>
    /// At a taxiway hold short, the refusal of a transmission whose first takeoff or line-up clearance carries crossings from a
    /// CROSS before it that it cannot make (<see cref="DepartureClearanceHandler.RefuseCarriedCrossings"/>), so nothing applies.
    /// Null anywhere else, or when nothing is refused.
    /// </summary>
    private static CommandResult? RefuseCarriedCrossings(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if (GroundCommandHandler.HeldShortTaxiway(aircraft) is not { } taxiway)
        {
            return null;
        }

        var taxiDispatch = new GroundCommandHandler.TaxiDispatch(
            ctx.AutoCrossRunwayMode,
            ctx.ActiveRunways,
            ctx.IsScenarioScripted,
            ResultReachesController: true,
            ListAircraft: null,
            GroundCommandHandler.DepartureRunwayClearance.Taxi
        );
        IReadOnlyList<string>? carried = ctx.CrossingsClearedInTransmission;
        foreach (ParsedCommand cmd in compound.Blocks.SelectMany(static b => b.Commands))
        {
            (string? runway, ClearanceType type)? clearance = cmd switch
            {
                ClearedForTakeoffCommand cto => (cto.Runway, ClearanceType.ClearedForTakeoff),
                LineUpAndWaitCommand luaw => (luaw.Runway, ClearanceType.LineUpAndWait),
                _ => null,
            };
            if (clearance is { } found)
            {
                return carried is null
                    ? null
                    : DepartureClearanceHandler.RefuseCarriedCrossings(aircraft, taxiway, found.runway, found.type, carried, taxiDispatch);
            }

            carried = WithCrossings(carried, [cmd]);
        }

        return null;
    }

    /// <summary>A CROSS whose runways a later takeoff or line-up clearance in its transmission carries: runways named, no hold short.</summary>
    private static bool CarriesIntoClearance(CrossRunwayCommand cross) =>
        (cross.RunwayIds.Count > 0) && (cross.HoldShorts.Count == 0) && cross.RunwayIds.All(static r => (r.Length > 0) && char.IsAsciiDigit(r[0]));

    /// <summary>Whether <paramref name="cmd"/> is a takeoff or line-up clearance, which carries the transmission's earlier crossings.</summary>
    private static bool IsTakeoffOrLineUp(ParsedCommand cmd) => cmd is ClearedForTakeoffCommand or LineUpAndWaitCommand;

    /// <summary>
    /// The runways the CROSS commands in <paramref name="commands"/> name that a later takeoff or line-up clearance carries
    /// (<see cref="CarriesIntoClearance"/>), appended to <paramref name="carried"/>; null when there are none.
    /// </summary>
    private static List<string>? WithCrossings(IReadOnlyList<string>? carried, IEnumerable<ParsedCommand> commands)
    {
        List<string> runways = [.. carried ?? [], .. commands.OfType<CrossRunwayCommand>().Where(CarriesIntoClearance).SelectMany(c => c.RunwayIds)];
        return runways.Count > 0 ? runways : null;
    }

    /// <summary>
    /// <paramref name="ctx"/> for block <paramref name="blockIndex"/> of a transmission's <paramref name="blocks"/>: the
    /// crossings cleared in its earlier blocks carried in (<see cref="DispatchContext.CrossingsClearedInTransmission"/>), and
    /// whether a takeoff or line-up clearance follows in a later block (<see cref="DispatchContext.CrossFeedsFollowingClearance"/>).
    /// </summary>
    /// <remarks>
    /// The reaction delay's REPORT answers (<see cref="DispatchContext.ReportPledges"/>) belong to the first block alone.
    /// </remarks>
    private static DispatchContext ForTransmissionBlock(DispatchContext ctx, List<ParsedBlock> blocks, int blockIndex) =>
        ctx with
        {
            CrossingsClearedInTransmission = WithCrossings(ctx.CrossingsClearedInTransmission, blocks.Take(blockIndex).SelectMany(b => b.Commands)),
            CrossFeedsFollowingClearance = blocks.Skip(blockIndex + 1).Any(b => b.Commands.Exists(IsTakeoffOrLineUp)),
            ReportPledges = (blockIndex == 0) ? ctx.ReportPledges : [],
        };

    /// <summary>
    /// The commands of <paramref name="compound"/>'s first block when the readback answers a REPORT REACHING / LEAVING among
    /// them (<see cref="PilotProactive.BlockAnsweredAtIssue"/>) and they apply now as the readback said: as the transmission is
    /// issued, or from a reaction delay carrying the readback's answers. Null otherwise
    /// (<see cref="DispatchContext.ReportsAnsweredByReadback"/>).
    /// </summary>
    private static List<ParsedCommand>? ReportsAnsweredByReadback(CompoundCommand compound, DispatchContext ctx) =>
        ((PilotProactive.BlockAnsweredAtIssue(compound) is { } first) && (!ctx.PreserveConditionals || (ctx.ReportPledges.Count > 0)))
            ? first.Commands
            : null;

    /// <summary>
    /// <paramref name="blockCtx"/> for command <paramref name="index"/> of a block's <paramref name="commands"/>: a CROSS earlier
    /// in the block adds its crossings, a takeoff or line-up clearance later in the block counts as following, and an altitude
    /// assignment later in the block is the altitude a speed is judged at (<see cref="DispatchContext.AltitudeAssignedLaterInBlock"/>);
    /// the last one is the altitude a REPORT REACHING / LEAVING is judged at (<see cref="DispatchContext.LastAltitudeAssignedLaterInBlock"/>).
    /// A PA there assigns <paramref name="presentAltitudeFt"/>, the present altitude rounded toward travel at the block's start.
    /// </summary>
    private static DispatchContext ForBlockCommand(DispatchContext blockCtx, List<ParsedCommand> commands, int index, int presentAltitudeFt) =>
        blockCtx with
        {
            CrossingsClearedInTransmission = WithCrossings(blockCtx.CrossingsClearedInTransmission, commands.Take(index)),
            CrossFeedsFollowingClearance = blockCtx.CrossFeedsFollowingClearance || commands.Skip(index + 1).Any(IsTakeoffOrLineUp),
            AltitudeAssignedLaterInBlock = commands
                .Skip(index + 1)
                .Select(c => AssignedAltitudeInBlock(c, presentAltitudeFt))
                .FirstOrDefault(altitude => altitude is not null),
            LastAltitudeAssignedLaterInBlock = commands
                .Skip(index + 1)
                .Select(c => AssignedAltitudeInBlock(c, presentAltitudeFt))
                .LastOrDefault(altitude => altitude is not null),
        };

    /// <summary>
    /// <see cref="AssignedAltitudeOf(ParsedCommand)"/>, with a PA assigning <paramref name="presentAltitudeFt"/>, the present
    /// altitude rounded toward travel (<see cref="ApproachCommandHandler.PresentAltitudeRoundedToTravel"/>) at the block's start.
    /// </summary>
    internal static int? AssignedAltitudeInBlock(ParsedCommand cmd, int presentAltitudeFt) =>
        cmd is MaintainPresentAltitudeCommand ? presentAltitudeFt : AssignedAltitudeOf(cmd);

    /// <summary>
    /// The altitude <paramref name="cmd"/> assigns when it is an altitude assignment: CM (not the VFR at-or-above / at-or-below
    /// form), DM, a forced altitude, or an expedite that carries its own altitude. Null otherwise.
    /// </summary>
    internal static int? AssignedAltitudeOf(ParsedCommand cmd) =>
        cmd switch
        {
            ClimbMaintainCommand { Modifier: AltitudeAssignmentModifier.None } climb => climb.Altitude,
            DescendMaintainCommand descend => descend.Altitude,
            ForceAltitudeCommand forced => forced.Altitude,
            ExpediteCommand { Altitude: { } expedite } => expedite,
            _ => null,
        };

    /// <summary>
    /// Once a takeoff or line-up clearance has been given effect (<paramref name="result"/> succeeded, the departure runway
    /// set), resolves what the SID transition's TDLS defaults give an IFR departure with no commanded altitude: a climb via
    /// in force from takeoff, or a maintain <c>InitialClimbPhase</c> holds
    /// (<see cref="DepartureClearanceHandler.StoreSidInitialAltitude"/>). A clearance not given effect, refused or answered
    /// with a query, resolves nothing. Returns <paramref name="result"/>.
    /// </summary>
    private static CommandResult WithDepartureAltitudeStored(
        CommandResult result,
        AircraftState aircraft,
        DispatchContext ctx,
        int? clearanceAltitude,
        bool isTakeoffClearance
    )
    {
        if (result.Success)
        {
            DepartureClearanceHandler.StoreSidInitialAltitude(aircraft, ctx, clearanceAltitude, isTakeoffClearance);
        }

        return result;
    }

    private static CommandResult ApplyClearedForTakeoff(
        ClearedForTakeoffCommand cto,
        AircraftState aircraft,
        Phase currentPhase,
        DispatchContext ctx,
        GroundCommandHandler.TaxiDispatch taxiDispatch
    )
    {
        CommandResult ctoResult = DepartureClearanceHandler.ClearNamingRunway(
            cto.Runway,
            aircraft,
            currentPhase,
            ctx.ActiveRunways,
            () =>
                currentPhase is LinedUpAndWaitingPhase luaw
                    ? DepartureClearanceHandler.TryClearedForTakeoff(cto, aircraft, luaw, ctx)
                    : DepartureClearanceHandler.TryDepartureClearance(
                        aircraft,
                        new DepartureClearanceHandler.DepartureRequest(
                            ClearanceType.ClearedForTakeoff,
                            cto.Departure,
                            cto.AssignedAltitude,
                            cto.Runway,
                            ctx.CrossingsClearedInTransmission ?? [],
                            Immediate: cto.Immediate,
                            WithoutDelay: false
                        ),
                        ctx,
                        taxiDispatch,
                        Log
                    )
        );
        // "Cleared for immediate takeoff" — brisk lineup taxi (+ rolling takeoff via the
        // existing rolling/upgrade machinery). Latest clearance's modifier wins.
        if (ctoResult.Success)
        {
            aircraft.Ground.IsExpeditingLineup = cto.Immediate;
        }

        if (ctoResult.TaxiwayHoldTakeoff is { } taxiwayHold)
        {
            PilotSpeechText readback = PilotResponder.BuildTakeoffClearanceAtTaxiwayHold(
                aircraft,
                cto.Immediate ? "cleared for immediate takeoff" : "cleared for takeoff",
                cto.Departure,
                cto.AssignedAltitude,
                taxiwayHold
            );
            return ctoResult with { PilotReadback = new HandlerReadback(CanonicalCommandType.ClearedForTakeoff, readback) };
        }

        return ctoResult;
    }

    private static CommandResult? TryApplyTowerCommandCore(
        ParsedCommand command,
        AircraftState aircraft,
        Phase currentPhase,
        DispatchContext ctx,
        bool firedFromQueue
    )
    {
        AirportGroundLayout? groundLayout = ctx.GroundLayout;

        // Hold-for-release runway-entry gate: a held departure may not enter the runway (LUAW) or
        // take off (CTO/CTOPP) until released. It stays holding short. Cleared by REL/CTOA.
        if (aircraft.Ground.HeldForRelease && HeldReleaseService.IsRunwayEntryCommand(command))
        {
            return new CommandResult(
                false,
                $"{aircraft.Callsign} is held for release at {aircraft.FlightPlan.Departure} — REL {aircraft.Callsign} first"
            );
        }

        var taxiDispatch = new GroundCommandHandler.TaxiDispatch(
            ctx.AutoCrossRunwayMode,
            ctx.ActiveRunways,
            ctx.IsScenarioScripted,
            ResultReachesController(ctx, firedFromQueue),
            ctx.ListAircraft,
            GroundCommandHandler.DepartureRunwayClearance.Taxi
        );
        switch (command)
        {
            case ClearedForTakeoffCommand cto:
                return WithDepartureAltitudeStored(
                    ApplyClearedForTakeoff(cto, aircraft, currentPhase, ctx, taxiDispatch),
                    aircraft,
                    ctx,
                    cto.AssignedAltitude,
                    isTakeoffClearance: true
                );

            case CancelTakeoffClearanceCommand:
                // Cancelling the takeoff clearance moots any pending expedite intent.
                aircraft.Ground.IsExpeditingLineup = false;
                return DepartureClearanceHandler.TryCancelTakeoff(aircraft, currentPhase, ctx);

            case LineUpAndWaitCommand luawCmd:
            {
                CommandResult luawResult = DepartureClearanceHandler.ClearNamingRunway(
                    luawCmd.Runway,
                    aircraft,
                    currentPhase,
                    ctx.ActiveRunways,
                    () =>
                        DepartureClearanceHandler.TryDepartureClearance(
                            aircraft,
                            new DepartureClearanceHandler.DepartureRequest(
                                ClearanceType.LineUpAndWait,
                                new DefaultDeparture(),
                                null,
                                luawCmd.Runway,
                                ctx.CrossingsClearedInTransmission ?? [],
                                Immediate: false,
                                WithoutDelay: luawCmd.WithoutDelay
                            ),
                            ctx,
                            taxiDispatch,
                            Log
                        )
                );
                // "Line up and wait, without delay" — brisk lineup taxi; still stops at the centerline.
                if (luawResult.Success)
                {
                    aircraft.Ground.IsExpeditingLineup = luawCmd.WithoutDelay;
                }

                if (luawResult.Success)
                {
                    DepartureClearanceHandler.StoreSidInitialAltitude(aircraft, ctx, clearanceAltitude: null, isTakeoffClearance: false);
                }

                if (luawResult.TaxiwayHoldTakeoff is { } taxiwayHold)
                {
                    PilotSpeechText readback = PilotResponder.BuildLineUpAndWaitAtTaxiwayHold(aircraft, luawCmd.WithoutDelay, taxiwayHold);
                    return luawResult with { PilotReadback = new HandlerReadback(CanonicalCommandType.LineUpAndWait, readback) };
                }

                return luawResult;
            }

            case ClearedToLandCommand ctl:
                return PatternCommandHandler.TryClearedToLand(ctl, aircraft, ctx);

            case ForceLandingCommand:
                return PatternCommandHandler.TryForceLanding(aircraft, ctx);

            case LandAndHoldShortCommand lahso:
                return PatternCommandHandler.TryLandAndHoldShort(lahso, aircraft, groundLayout, ctx);

            case CancelLandingClearanceCommand:
                return PatternCommandHandler.TryCancelLandingClearance(aircraft);

            case GoAroundCommand ga:
                // Tower commands deliberately run before the phase acceptance gate so a clearance still applies
                // during phases that would otherwise be cleared by it. That bypass also swallowed the phases which
                // explicitly REJECT a go-around — the post-touchdown energy gate, a helicopter departure, an
                // already-rejected landing — leaving those safety gates unreachable in production. Honour an explicit
                // GA rejection here; every other tower command keeps its bypass.
                if (currentPhase.CanAcceptCommand(CanonicalCommandType.GoAround) is { IsRejected: true } gaGate)
                {
                    return new CommandResult(false, gaGate.Reason ?? "unable to go around from the current phase");
                }

                if (RefuseBareGoAroundOutsideFaf(ga, aircraft, currentPhase, ctx) is { } outsideFafRefusal)
                {
                    return outsideFafRefusal;
                }

                return PatternCommandHandler.TryGoAround(ga, aircraft, ctx.GroundLayout);

            // Pattern entry commands
            case EnterLeftDownwindCommand eld:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Downwind,
                        RunwayId = eld.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightDownwindCommand erd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Downwind,
                        RunwayId = erd.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterLeftCrosswindCommand elc:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Crosswind,
                        RunwayId = elc.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightCrosswindCommand erc:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Crosswind,
                        RunwayId = erc.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterLeftBaseCommand elb:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Base,
                        RunwayId = elb.RunwayId,
                        FinalDistanceNm = elb.FinalDistanceNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightBaseCommand erb:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Base,
                        RunwayId = erb.RunwayId,
                        FinalDistanceNm = erb.FinalDistanceNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterFinalCommand ef:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        // EF has no L/R in its verb — let TryEnterPattern infer from runway (28R parallel to 28L → Right, single runway → Left).
                        RequestedDirection = null,
                        EntryLeg = PatternEntryLeg.Final,
                        RunwayId = ef.RunwayId,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );

            // Pattern modification commands
            case MakeLeftTrafficCommand mlt:
                return PatternCommandHandler.TryChangePatternDirection(
                    aircraft,
                    PatternDirection.Left,
                    mlt.RunwayId,
                    mlt.Altitude,
                    activeRunways: ctx.ActiveRunways,
                    ctx.GroundLayout
                );
            case MakeRightTrafficCommand mrt:
                return PatternCommandHandler.TryChangePatternDirection(
                    aircraft,
                    PatternDirection.Right,
                    mrt.RunwayId,
                    mrt.Altitude,
                    activeRunways: ctx.ActiveRunways,
                    ctx.GroundLayout
                );
            case TurnCrosswindCommand:
                return PatternCommandHandler.TryPatternTurnTo<UpwindPhase>(aircraft, "crosswind");
            case TurnDownwindCommand:
                return PatternCommandHandler.TryPatternTurnTo<CrosswindPhase>(aircraft, "downwind");
            case TurnBaseCommand:
                return PatternCommandHandler.TryPatternTurnBase(aircraft);
            case ExtendPatternCommand ext:
                return PatternCommandHandler.TryExtendPattern(aircraft, ext.Leg, activeRunways: ctx.ActiveRunways, ctx.GroundLayout);
            case MakeShortApproachCommand:
                return PatternCommandHandler.TryMakeShortApproach(aircraft);
            case MakeLeft360Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Left, 360);
            case MakeRight360Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Right, 360);
            case MakeLeft270Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Left, 270);
            case MakeRight270Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Right, 270);
            case CircleAirportCommand:
                return PatternCommandHandler.TryChangePatternDirection(
                    aircraft,
                    PatternDirection.Left,
                    null,
                    null,
                    activeRunways: ctx.ActiveRunways,
                    ctx.GroundLayout
                );
            case PatternSizeCommand ps:
                return PatternCommandHandler.TrySetPatternSize(
                    aircraft,
                    ps.SizeNm,
                    ctx.ActiveRunways,
                    ctx.SoloTrainingMode,
                    ctx.RpoShowPilotSpeech,
                    ctx.GroundLayout
                );
            case MakeNormalApproachCommand:
                return PatternCommandHandler.TryMakeNormalApproach(aircraft);
            case Cancel270Command:
                return PatternCommandHandler.TryCancel270(aircraft);
            case MakeLeftSTurnsCommand mls:
                return PatternCommandHandler.TryMakeSTurns(aircraft, TurnDirection.Left, mls.Count);
            case MakeRightSTurnsCommand mrs:
                return PatternCommandHandler.TryMakeSTurns(aircraft, TurnDirection.Right, mrs.Count);
            case OffsetLeftPatternCommand ofl:
                return PatternCommandHandler.TryOffsetPattern(aircraft, TurnDirection.Left, ofl.OffsetNm);
            case OffsetRightPatternCommand ofr:
                return PatternCommandHandler.TryOffsetPattern(aircraft, TurnDirection.Right, ofr.OffsetNm);
            case Plan270Command:
                return PatternCommandHandler.TryPlan270(aircraft);

            // Option approach / special ops commands
            case TouchAndGoCommand tg:
                return PatternCommandHandler.TrySetupTouchAndGo(
                    aircraft,
                    tg.RunwayId,
                    new OptionPatternModifier(tg.TrafficPattern, tg.PatternRunwayId, tg.PatternAltitude),
                    ctx
                );
            case StopAndGoCommand sg:
                return PatternCommandHandler.TrySetupStopAndGo(
                    aircraft,
                    new OptionPatternModifier(sg.TrafficPattern, sg.PatternRunwayId, sg.PatternAltitude),
                    ctx
                );
            case LowApproachCommand la:
                return PatternCommandHandler.TrySetupLowApproach(
                    aircraft,
                    new OptionPatternModifier(la.TrafficPattern, la.PatternRunwayId, la.PatternAltitude),
                    ctx,
                    la.AtOrAboveAltitude,
                    la.AtOrAboveAltitudeText
                );
            case ClearedForOptionCommand opt:
                return PatternCommandHandler.TrySetupClearedForOption(
                    aircraft,
                    new OptionPatternModifier(opt.TrafficPattern, opt.PatternRunwayId, opt.PatternAltitude),
                    ctx
                );

            // Hold commands
            case HoldPresentPosition360Command hpp:
                return PatternCommandHandler.TryHoldPresentPosition(aircraft, hpp.Direction);
            case HoldPresentPositionHoverCommand:
                return PatternCommandHandler.TryHoldPresentPosition(aircraft, null);
            case HoldAtFixOrbitCommand hfix:
                return PatternCommandHandler.TryHoldAtFix(aircraft, hfix.FixName, hfix.Lat, hfix.Lon, hfix.Direction);
            case HoldAtFixHoverCommand hfixH:
                return PatternCommandHandler.TryHoldAtFix(aircraft, hfixH.FixName, hfixH.Lat, hfixH.Lon, null);

            // RES where a HOLD broke off a follow and nothing comes after the hold it ends in, held short ahead of it included: no
            // route or follow is left to resume, so it is refused before the hold-short release below could run.
            case ResumeCommand when GroundCommandHandler.RefusesResumeTaxi(aircraft):
                return GroundCommandHandler.RefuseResumeAfterBreakOff(aircraft);

            // RES with a follow armed behind a runway hold would start the follow at the bar, which stops at that
            // same bar again: only a RES that is a crossing clearance for the held runway releases it, putting the
            // crossing in front of the follow. The departure bar keeps HoldingShortPhase's own refusal (LUAW/CTO).
            case ResumeCommand armedResume
                when GroundCommandHandler.RunwayHoldWithArmedFollow(aircraft)
                    is { HoldShort: { Reason: not HoldShortReason.DestinationRunway, EndsNoDestinationRoute: false } }:
                return GroundCommandHandler.TryResumeAcrossArmedHold(aircraft, groundLayout, armedResume, ctx.FindAircraft, ctx.ActiveRunways);

            // A helicopter air-taxiing or relocating is held with HPP (hover present position),
            // which routes through the hold-command cases above into a VfrHold hover; to continue
            // the relocation the controller re-issues ATXI/LAND @spot. The ground HOLD/RES verbs
            // don't apply to an airborne heli — they fall through to TryHoldPosition/TryResumeTaxi,
            // which reject with an on-the-ground message.
            case ResumeCommand hsResume
                when currentPhase
                    is HoldingShortPhase
                    {
                        HoldShort: { Reason: HoldShortReason.ExplicitHoldShort or HoldShortReason.RunwayCrossing, EndsNoDestinationRoute: false },
                    } holdShort:
            {
                // A release onto a follow queued at a controller taxiway point reads back only what was said, as CROSS there does:
                // the follow drives, so the assigned route is not the route ahead.
                bool releasesIntoQueuedFollow = GroundCommandHandler.TaxiwayPointFollow(aircraft) is not null;
                CommandResult applied = GroundCommandHandler.TryApplyResumeAtHoldShort(
                    aircraft,
                    groundLayout,
                    hsResume,
                    ctx.FindAircraft,
                    ctx.ActiveRunways
                );
                if (!applied.Success)
                {
                    return applied;
                }
                holdShort.SatisfyClearance(ClearanceType.RunwayCrossing);
                GroundCommandHandler.ApplyFollowerHoldShorts(aircraft, groundLayout, hsResume.HoldShorts, ctx.ActiveRunways);
                // A HOLD given while holding short outlives the release unless it is cleared here: the crossing would otherwise
                // start at rest and never move. A GIVEWAY carries across the release, as it does across CROSS.
                GroundCommandHandler.ReleaseHoldPosition(aircraft);
                // A RES never carries EXP, so the release ends a route expedite.
                GroundCommandHandler.EndRouteExpedite(aircraft);
                return Ok(CommandDescriber.DescribeNatural(hsResume)) with
                {
                    PilotReadback = releasesIntoQueuedFollow
                        ? null
                        : GroundCommandHandler.RouteContinuationReadback(
                            aircraft,
                            aircraft.Ground.AssignedTaxiRoute,
                            holdShort.HoldShort,
                            new GroundCommandHandler.ContinuationClearance(
                                CanonicalCommandType.Resume,
                                GroundCommandHandler.RunwaysNamed(hsResume.CrossRunways, hsResume.HoldShorts),
                                false,
                                ctx.ActiveRunways
                            ),
                            groundLayout
                        ),
                };
            }

            // Helicopter commands
            case AirTaxiCommand atxi:
                return GroundCommandHandler.TryAirTaxi(aircraft, atxi.DestinationToken, groundLayout);
            case LandCommand land:
                return GroundCommandHandler.TryLand(aircraft, land, groundLayout);

            case ClearedTakeoffPresentCommand ctopp:
            {
                CommandResult ctoppResult = DepartureClearanceHandler.TryClearedTakeoffPresent(ctopp, aircraft, groundLayout);
                // A hover clearance authorises no climb: the vertical liftoff's hover altitude stays the target, so nothing
                // is resolved from the SID's TDLS defaults.
                if (ctopp.Departure is PresentPositionHoverDeparture)
                {
                    return ctoppResult;
                }

                return WithDepartureAltitudeStored(ctoppResult, aircraft, ctx, ctopp.AssignedAltitude, isTakeoffClearance: true);
            }

            // Ground commands
            case PushbackCommand push:
                return GroundCommandHandler.TryPushback(aircraft, push, groundLayout, ctx.ListAircraft, ctx.ActiveRunways);
            case PushbackPastCommand pushPast:
                return GroundCommandHandler.TryPushbackPast(aircraft, pushPast, groundLayout, ctx.ListAircraft, ctx.ActiveRunways);
            case PushbackMultiCommand pushMulti:
                return GroundCommandHandler.TryPushbackMulti(aircraft, pushMulti, groundLayout, ctx.ListAircraft, ctx.ActiveRunways);
            case TaxiCommand taxi:
                return GroundCommandHandler.TryTaxi(aircraft, taxi, groundLayout, taxiDispatch);
            case TaxiAutoCommand autoTaxi:
                return GroundCommandHandler.TryTaxiAuto(aircraft, autoTaxi, groundLayout, taxiDispatch);
            case ReRouteTaxiCommand reRoute:
                return GroundCommandHandler.TryReRouteTaxi(aircraft, reRoute, groundLayout, taxiDispatch);
            case HoldPositionCommand:
                return GroundCommandHandler.TryHoldPosition(aircraft, ctx.ActiveRunways);
            // Bare RES to an aircraft rolling free on a taxi route — not held, not stalled by the ground conflict detector —
            // pre-clears the next hold short ahead when it is a taxiway or spot bar. A held or stalled aircraft keeps the
            // release below, and so does one with no active route ("Aircraft is not held"). The route is the one the aircraft
            // drives: a FOLLOWG follower's follow or clearing route, never the assigned route FOLLOWG leaves stale.
            case ResumeCommand { CrossRunways.Count: 0, HoldShorts.Count: 0 }
                when (currentPhase is not HoldingShortPhase)
                    && aircraft.IsOnGround
                    && !aircraft.Ground.IsImmobile
                    && !GroundCommandHandler.IsDetectorStalled(aircraft)
                    && (FollowingPhase.DrivenRouteOf(aircraft) is { IsComplete: false } preClearRoute):
                // A pre-clearance while rolling releases nothing from a stop, so a route expedite keeps running (YAAT-658 ruling).
                return GroundCommandHandler.TryPreClearNextTaxiwayHoldShort(aircraft, preClearRoute, groundLayout, ctx.ActiveRunways);
            case ResumeCommand groundResume when currentPhase is not HoldingShortPhase:
            {
                // A rolling follower's RES of hold shorts alone, runways or taxiways, is those hold shorts: it has nothing held to resume.
                if (GroundCommandHandler.TryRollingFollowerHoldShorts(aircraft, groundResume, groundLayout, ctx.ActiveRunways) is { } asHoldShort)
                {
                    return asHoldShort;
                }

                CommandResult applied = GroundCommandHandler.TryApplyRouteCrossingsAndHoldShorts(
                    aircraft,
                    groundLayout,
                    groundResume.CrossRunways,
                    groundResume.HoldShorts,
                    ctx.ActiveRunways
                );
                if (!applied.Success)
                {
                    return applied;
                }
                CommandResult resumeResult = GroundCommandHandler.TryResumeTaxi(aircraft);
                if (!resumeResult.Success)
                {
                    return resumeResult;
                }
                GroundCommandHandler.ApplyFollowerHoldShorts(aircraft, groundLayout, groundResume.HoldShorts, ctx.ActiveRunways);
                return Ok(CommandDescriber.DescribeNatural(groundResume));
            }
            case CrossRunwayCommand cross:
                return ApplyCross(cross, aircraft, groundLayout, ctx, taxiDispatch);
            case HoldShortCommand hs:
                return GroundCommandHandler.TryHoldShort(aircraft, hs, groundLayout, ctx.ActiveRunways);
            case AssignRunwayCommand assignRwy:
                return GroundCommandHandler.TryAssignRunway(aircraft, assignRwy.RunwayId);
            case FollowGroundCommand followG:
                return GroundCommandHandler.TryFollow(aircraft, followG, groundLayout, ctx.FindAircraft, ctx.ListAircraft, ctx.ActiveRunways);
            case GiveWayCommand gw:
                return GroundCommandHandler.TryGiveWay(aircraft, gw.TargetCallsign);
            case ExitLeftCommand el:
                return GroundCommandHandler.TryExitCommand(
                    aircraft,
                    new ExitPreference { Side = ExitSide.Left, Taxiway = el.Taxiway },
                    el.NoDelete,
                    el.Expedite
                );
            case ExitRightCommand er:
                return GroundCommandHandler.TryExitCommand(
                    aircraft,
                    new ExitPreference { Side = ExitSide.Right, Taxiway = er.Taxiway },
                    er.NoDelete,
                    er.Expedite
                );
            case ExitTaxiwayCommand et:
                return GroundCommandHandler.TryExitCommand(aircraft, new ExitPreference { Taxiway = et.Taxiway }, et.NoDelete, et.Expedite);

            case BreakConflictCommand:
                return GroundCommandHandler.TryBreakConflict(aircraft);
            case ClearRunwayCommand:
                return GroundCommandHandler.TryClearRunway(aircraft, groundLayout, ctx.ActiveRunways);
            case GoCommand:
                return GroundCommandHandler.TryGo(aircraft);

            // TAXIALL is dispatched at the engine level, not per-aircraft
            case TaxiAllCommand:
                return new CommandResult(false, "TAXIALL must be dispatched at the engine level");

            default:
                return null;
        }
    }

    internal static string ResolveAirport(AircraftState aircraft) => ResolveAirport(aircraft.FlightPlan.Destination, aircraft.Phases?.AssignedRunway);

    /// <summary>
    /// <see cref="ResolveAirport(AircraftState)"/> from its two inputs, for a reader that tracks its own destination and
    /// assigned runway (a scenario load reading its presets in order) instead of writing the aircraft.
    /// </summary>
    internal static string ResolveAirport(string? destination, RunwayInfo? assignedRunway)
    {
        // Try destination airport from flight plan
        if (!string.IsNullOrWhiteSpace(destination))
        {
            string dest = destination;
            return dest.StartsWith('K') && dest.Length == 4 ? dest[1..] : dest;
        }

        // Try assigned runway's airport
        if (assignedRunway is { } rwy)
        {
            string apt = rwy.AirportId;
            return apt.StartsWith('K') && apt.Length == 4 ? apt[1..] : apt;
        }

        return "";
    }

    /// <summary>
    /// Replace the first pending approach-ending phase (LandingPhase, HelicopterLandingPhase,
    /// TouchAndGoPhase, StopAndGoPhase, or LowApproachPhase) with the
    /// given replacement. Returns true if a replacement was made.
    /// </summary>
    internal static bool ReplaceApproachEnding(PhaseList phases, Phase replacement)
    {
        for (int i = 0; i < phases.Phases.Count; i++)
        {
            Phase phase = phases.Phases[i];
            if (phase.Status != PhaseStatus.Pending)
            {
                continue;
            }

            if (phase is LandingPhase or HelicopterLandingPhase or TouchAndGoPhase or StopAndGoPhase or LowApproachPhase)
            {
                phases.Phases[i] = replacement;
                return true;
            }
        }

        return false;
    }

    internal static PhaseContext BuildMinimalContext(AircraftState aircraft, ActiveRunways activeRunways, AirportGroundLayout? groundLayout = null)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        RunwayInfo? runway = aircraft.Phases?.AssignedRunway;
        return new PhaseContext
        {
            Aircraft = aircraft,
            ActiveRunways = activeRunways,
            Targets = aircraft.Targets,
            Category = cat,
            DeltaSeconds = 0,
            Runway = runway,
            FieldElevation = runway?.ElevationFt ?? ResolveFieldElevation(aircraft, groundLayout),
            GroundLayout = groundLayout,
            Logger = Log,
        };
    }

    // Climb margin for re-arming the altitude target after a phase clear; mirrors the FlightPhysics
    // altitude snap so a target the aircraft has effectively reached is not re-armed.
    private const double PhaseClearClimbMarginFt = 10.0;

    /// <summary>
    /// A phase-clearing command (e.g. <c>FH</c> issued during a climb phase) is a lateral instruction;
    /// it does not cancel the aircraft's altitude clearance. The cleared phase may have been driving the
    /// climb through an internal target (<c>TakeoffPhase</c> climbs to ~400 ft AGL before handing off,
    /// <c>InitialClimbPhase</c> climbs to the assigned altitude), which would otherwise leave the aircraft
    /// levelling off there. A go-around or missed-approach climb is exempt entirely (see <paramref name="clearedGoAround"/>):
    /// <c>GoAroundPhase</c> climbs to the published missed-approach altitude — the aircraft's real clearance — while
    /// <c>AssignedAltitude</c> still holds the stale approach clearance, so re-arming would either lower the climb (MAP
    /// above the approach clearance) or overshoot it (MAP below); the MAP target is left untouched. Otherwise re-arm the
    /// climb to the last assigned altitude only when the cleared phase was actively climbing (its managed target above
    /// the current altitude), the phase target is at or below the assigned altitude (a guard that never lowers the
    /// target), and the assigned altitude is still above the aircraft. Descents and level-offs are left
    /// untouched — once an aircraft leaves an altitude
    /// it does not climb back without a new clearance (FAA last-assigned-altitude doctrine), so an aircraft
    /// vectored off a descent/approach below its last assigned altitude must hold present altitude, not
    /// climb back up. A command that carries its own altitude applies after this and wins.
    /// </summary>
    internal static void ResumeAssignedAltitudeAfterPhaseClear(AircraftState aircraft, bool clearedGoAround)
    {
        if (aircraft.IsOnGround)
        {
            return;
        }

        // A go-around / missed-approach climb owns its altitude target: GoAroundPhase climbs to the
        // published missed-approach altitude (the real clearance), while AssignedAltitude still holds
        // the stale approach clearance. Re-arming to it would lower the climb (MAP above the approach
        // clearance) or overshoot the MAP (MAP below) — both wrong. Leave the MAP target untouched.
        if (clearedGoAround)
        {
            return;
        }

        if (aircraft.Targets.AssignedAltitude is not { } assigned)
        {
            return;
        }

        if (aircraft.Targets.TargetAltitude is not { } phaseTarget)
        {
            return;
        }

        // The phase was climbing only if its managed target was above the current altitude; this
        // excludes descents/approaches (target at or below current), where re-arming the assigned
        // altitude would command an un-cleared climb back up. The phase-target-at-or-below-assigned
        // guard keeps this from ever lowering a climb target (go-around MAP climbs are handled above).
        bool phaseWasClimbing = phaseTarget > aircraft.Altitude + PhaseClearClimbMarginFt;
        if (phaseWasClimbing && (phaseTarget <= assigned) && (assigned > aircraft.Altitude + PhaseClearClimbMarginFt))
        {
            aircraft.Targets.TargetAltitude = assigned;
        }
    }

    /// <summary>
    /// Tears down the aircraft's whole phase chain and the control state the chain owned: the
    /// <see cref="PhaseList"/> is cleared through a real <see cref="PhaseContext"/> and dropped
    /// (so the runway assignment, landing clearance and cleared-runway id go with it), turn-rate
    /// and turn-direction overrides are released, airborne FOLLOW state is cleared, and the
    /// last assigned altitude is re-armed where <see cref="ResumeAssignedAltitudeAfterPhaseClear"/>
    /// allows it. When the chain described something the controller would want to know about
    /// (<see cref="PhaseClearSummary.Build"/>), a warning naming it and <paramref name="cancelledBy"/>
    /// is appended to <see cref="AircraftState.PendingWarnings"/>.
    /// </summary>
    internal static void ClearPhaseChain(AircraftState aircraft, string cancelledBy)
    {
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext phaseCtx = BuildMinimalContext(aircraft, ActiveRunways.Empty);
        bool clearedGoAround = aircraft.Phases?.CurrentPhase is GoAroundPhase;
        double? missedAltitude = MissedAltitudeOnCancel(aircraft);
        string? clearedSummary = aircraft.Phases is { } pl ? PhaseClearSummary.Build(pl) : null;
        aircraft.Phases?.Clear(phaseCtx);
        aircraft.Phases = null;

        // A tow cleared while moving leaves the tug on for the chain installed behind it to brake to rest; with no chain
        // behind it (DEL) nothing would, so it stops dead here.
        if (aircraft.Ground.TowbarTrueHeading is not null)
        {
            TugReleasePhase.StopDead(aircraft);
        }

        ReleaseChainControlState(aircraft, clearedGoAround);
        ClimbToMissedAltitude(aircraft, missedAltitude);

        if (clearedSummary is not null)
        {
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} {clearedSummary} cancelled by {cancelledBy}");
        }
    }

    /// <summary>
    /// The procedure's published missed-approach altitude when the chain cleared flies the published missed approach, in its
    /// go-around climb or its navigation (<see cref="ApproachNavigationPhase.HighestPublishedMissedFloorFt"/>); else null.
    /// </summary>
    private static double? MissedAltitudeOnCancel(AircraftState aircraft) =>
        (
            (aircraft.Phases?.CurrentPhase is GoAroundPhase or ApproachNavigationPhase { IsMissedApproach: true })
            && ApproachDirectTo.IsFlyingTheMissed(aircraft.Phases)
            && (aircraft.Phases?.ActiveApproach is { } clearance)
        )
            ? ApproachNavigationPhase.HighestPublishedMissedFloorFt(clearance.MissedApproachFixes)
            : null;

    /// <summary>
    /// A cancel off the missed approach with no altitude assigned keeps the climb to the published missed-approach altitude
    /// (AIM 4-4-10.g, 5-4-21.g), not the go-around's first floor; an assigned altitude stands as it is.
    /// </summary>
    private static void ClimbToMissedAltitude(AircraftState aircraft, double? missedAltitude)
    {
        if ((missedAltitude is { } published) && (aircraft.Targets.AssignedAltitude is null) && (aircraft.Altitude < published))
        {
            aircraft.Targets.TargetAltitude = published;
        }
    }

    /// <summary>
    /// Clears the phase chain before <paramref name="commands"/> apply: <see cref="ClearPhaseChainKeepingDepartureClearance"/> when
    /// they hold an <c>RTAXI</c>, otherwise <see cref="ClearPhaseChain"/>. Both the dispatch of a transmission's first block and a
    /// queued or conditional block firing (<c>ApplyBlockCommand</c>) clear through here. A reached hold they end first records its
    /// fix as passed unless they hold a CFIX at that fix (<see cref="RecordHoldingFixLeftBehind"/>).
    /// </summary>
    private static void ClearPhaseChainForBlock(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands, string cancelledBy)
    {
        RecordHoldingFixLeftBehind(aircraft, commands);
        if (commands.Any(c => c is ReRouteTaxiCommand))
        {
            ClearPhaseChainKeepingDepartureClearance(aircraft, cancelledBy);
        }
        else
        {
            ClearPhaseChain(aircraft, cancelledBy);
        }
    }

    /// <summary>
    /// What a direct to the published missed-approach holding fix, given on the approach before the missed approach point,
    /// leaves to install once the approach it cancels is cleared and the direct has applied (AIM 5-3-8.b): the charted hold,
    /// the procedure's missed fixes and published missed-approach altitude, and the altitude held until established, if any.
    /// </summary>
    private sealed record MissedHoldAfterDirect(MissedApproachHold Hold, IReadOnlyList<ApproachFix> MissedFixes, double? PublishedFt, double? HeldFt);

    /// <summary>
    /// Captured before the clear: the block is one direct alone, to one fix, the clearance's missed-approach holding fix, while
    /// the approach is still flown before the missed approach point. Null for a block with any other command in it (it cancels
    /// the approach as before, with no hold), a direct to several fixes, to the approach's hold-in-lieu fix (AIM 5-4-9.a.5: that
    /// hold is the approach's, not the missed approach's), or to any other fix.
    /// </summary>
    private static MissedHoldAfterDirect? MissedHoldAfterPreMapDirect(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands)
    {
        if ((aircraft.Phases is not { ActiveApproach: { MapHold: { } hold } clearance } phases) || !IsApproachStillFlown(phases.CurrentPhase))
        {
            return null;
        }

        bool toTheHold =
            (commands.Count == 1)
            && ApproachDirectTo.IsDirectTo(commands[0])
            && hold.FixName.Equals(ApproachDirectTo.SingleTypedFix(commands[0]), StringComparison.OrdinalIgnoreCase);
        if (!toTheHold || IsHoldInLieuAhead(phases, hold.FixName))
        {
            return null;
        }

        double? held = ApproachAltitudeHold.IsHeld(aircraft) ? aircraft.Targets.AssignedAltitude : null;
        IReadOnlyList<ApproachFix> missed = clearance.MissedApproachFixes;
        return new MissedHoldAfterDirect(hold, missed, ApproachNavigationPhase.HighestPublishedMissedFloorFt(missed), held);
    }

    /// <summary>
    /// Whether the cleared approach still flies a hold-in-lieu at <paramref name="fixName"/>: the running phase or one ahead.
    /// A procedure's hold-in-lieu leg at a fix the clearance does not fly (another transition's, or one a straight-in skips)
    /// does not count.
    /// </summary>
    private static bool IsHoldInLieuAhead(PhaseList phases, string fixName) =>
        phases
            .Phases.Skip(phases.CurrentIndex)
            .Any(p => (p is HoldingPatternPhase { IsHoldInLieu: true } hil) && hil.FixName.Equals(fixName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Once the direct captured by <see cref="MissedHoldAfterPreMapDirect"/> has applied, installs the charted hold at its fix,
    /// indefinite and entered from the bearing to the fix (AIM 5-3-8.j.3), and sets the altitude: the one held until
    /// established; else at or above the published missed-approach altitude the present one
    /// (<see cref="ApproachNavigationPhase.HoldAbovePublishedFt"/>); else the climb to the published one (AIM 5-4-21.g).
    /// </summary>
    private static void InstallMissedHold(AircraftState aircraft, MissedHoldAfterDirect? captured)
    {
        if (captured is null)
        {
            return;
        }

        MissedApproachHold hold = captured.Hold;
        NavigationCommandHandler.InstallHoldingPhase(
            aircraft,
            new HoldingPatternPhase
            {
                FixName = hold.FixName,
                FixLat = hold.FixLat,
                FixLon = hold.FixLon,
                InboundCourse = hold.InboundCourse,
                LegLength = hold.LegLength,
                IsMinuteBased = hold.IsMinuteBased,
                Direction = hold.Direction,
                MaxCircuits = null,
                IsMissedApproachHold = false,
                EntryFromCourseToFix = true,
            }
        );

        double? target = captured.HeldFt ?? ApproachNavigationPhase.HoldAbovePublishedFt(aircraft, captured.MissedFixes) ?? captured.PublishedFt;
        if (target is { } altitude)
        {
            aircraft.Targets.TargetAltitude = altitude;
        }
    }

    /// <summary>
    /// Every command block that clears the phase chain while a hold is the effective phase leaves the holding fix behind the
    /// aircraft, which has flown it every lap: <see cref="HoldingPatternPhase.RecordFixPassed"/> records it as passed (once
    /// the hold has reached it), as when the hold ends on its own. The one exception is a block holding a CFIX at the holding
    /// fix, which records nothing, so that CFIX, validated against the hold, is not then refused as already past. A new route
    /// or approach that holds the fix is still found by the on-route check, which runs before the passed list.
    /// </summary>
    private static void RecordHoldingFixLeftBehind(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands)
    {
        if (aircraft.Phases?.EffectivePhase is not HoldingPatternPhase hold)
        {
            return;
        }

        bool cfixAtTheFix = commands.Any(c => (c is CrossFixCommand cfix) && cfix.FixName.Equals(hold.FixName, StringComparison.OrdinalIgnoreCase));
        if (!cfixAtTheFix)
        {
            hold.RecordFixPassed(aircraft.Targets);
        }
    }

    /// <summary>
    /// <see cref="ClearPhaseChain"/> for an <c>RTAXI</c>: the chain is cleared as for a TAXI, with the same warning, but a takeoff or
    /// line-up clearance stored on the route is left on an empty <see cref="PhaseList"/>, for the re-route to keep when its new
    /// route reaches the same runway entry (<see cref="GroundCommandHandler.TryReRouteTaxi"/>).
    /// </summary>
    private static void ClearPhaseChainKeepingDepartureClearance(AircraftState aircraft, string cancelledBy)
    {
        if (aircraft.Phases?.DepartureClearance is not { } stored)
        {
            ClearPhaseChain(aircraft, cancelledBy);
            return;
        }

        string? clearedSummary = PhaseClearSummary.Build(aircraft.Phases);
        ReplacePhaseChain(aircraft, new PhaseList { DepartureClearance = stored });
        if (clearedSummary is not null)
        {
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} {clearedSummary} cancelled by {cancelledBy}");
        }
    }

    /// <summary>
    /// <see cref="ClearPhaseChain"/> for a command that replaces an approach but keeps its landing clearance
    /// (FOLLOW from an intercept or approach navigation): the chain is cleared and dropped, the turn-rate and
    /// turn-direction overrides released, airborne FOLLOW state cleared and the assigned altitude re-armed, but
    /// an empty <see cref="PhaseList"/> carrying the landing clearance and its runway is left for the caller to
    /// build on. A warning naming <paramref name="cancelledBy"/> is appended.
    /// </summary>
    internal static void ClearPhaseChainKeepingClearance(AircraftState aircraft, string cancelledBy)
    {
        ClearanceType? clearance = aircraft.Phases?.LandingClearance;
        string? clearedRunwayId = aircraft.Phases?.ClearedRunwayId;
        string clearedSummary = ReplacePhaseChain(aircraft, new PhaseList { LandingClearance = clearance, ClearedRunwayId = clearedRunwayId });

        string kept = clearance is null ? "" : ", landing clearance kept";
        aircraft.PendingWarnings.Add($"{aircraft.Callsign} {clearedSummary} cancelled by {cancelledBy}{kept}");
    }

    /// <summary>
    /// <see cref="ClearPhaseChainKeepingClearance"/> for a FOLLOW that re-sequences an approach follower onto another runway:
    /// the landing clearance and its runway go with the chain (7110.65 §3-10-5.a/c ties a landing clearance to its runway),
    /// leaving an empty <see cref="PhaseList"/> for the caller to build on, and the warning names the cancelled clearance's
    /// runway <paramref name="oldRunway"/>.
    /// </summary>
    private static void ClearPhaseChainDroppingClearance(AircraftState aircraft, string oldRunway)
    {
        string clearedSummary = ReplacePhaseChain(aircraft, new PhaseList());
        aircraft.PendingWarnings.Add(FollowVoidedClearanceWarning(aircraft, clearedSummary, oldRunway));
    }

    /// <summary>
    /// The warning every FOLLOW re-sequence that voids a landing clearance gives the RPO (7110.65 §3-10-5.c): the cleared
    /// chain's <paramref name="clearedSummary"/> and the cancelled clearance's runway <paramref name="oldRunway"/>.
    /// </summary>
    private static string FollowVoidedClearanceWarning(AircraftState aircraft, string clearedSummary, string oldRunway)
    {
        string runway = RunwayIdentifier.ToDisplayDesignator(oldRunway);
        return $"{aircraft.Callsign} {clearedSummary} cancelled by FOLLOW, landing clearance RWY {runway} cancelled";
    }

    /// <summary>
    /// <see cref="PatternCommandHandler.TryEnterPattern"/> for a FOLLOW re-sequence onto another runway's pattern: when the
    /// entry voids the standing landing clearance (its runway is no longer the cleared one), the RPO is told with
    /// <see cref="FollowVoidedClearanceWarning"/>, as the approach path does. An entry that keeps the clearance warns nothing.
    /// </summary>
    private static CommandResult EnterPatternForFollow(AircraftState aircraft, EnterPatternRequest request)
    {
        string? clearedRunway = (aircraft.Phases?.LandingClearance is not null) ? aircraft.Phases.ClearedRunwayId : null;
        string clearedSummary = ClearedChainSummary(aircraft);
        CommandResult result = PatternCommandHandler.TryEnterPattern(aircraft, request);
        if (
            result.Success
            && (clearedRunway is not null)
            && !string.Equals(aircraft.Phases?.ClearedRunwayId, clearedRunway, StringComparison.OrdinalIgnoreCase)
        )
        {
            aircraft.PendingWarnings.Add(FollowVoidedClearanceWarning(aircraft, clearedSummary, clearedRunway));
        }

        return result;
    }

    /// <summary>
    /// Clears and drops the aircraft's phase chain, leaves <paramref name="replacement"/> in its place and releases the control
    /// state the chain owned (<see cref="ReleaseChainControlState"/>). The cleared chain's <see cref="PhaseClearSummary"/>, or
    /// "approach" when it had none.
    /// </summary>
    private static string ReplacePhaseChain(AircraftState aircraft, PhaseList replacement)
    {
        bool clearedGoAround = aircraft.Phases?.CurrentPhase is GoAroundPhase;
        string clearedSummary = ClearedChainSummary(aircraft);
        // No route to the room's active runways: this handler is not given the dispatch context.
        aircraft.Phases?.Clear(BuildMinimalContext(aircraft, ActiveRunways.Empty));
        aircraft.Phases = replacement;
        ReleaseChainControlState(aircraft, clearedGoAround);
        return clearedSummary;
    }

    /// <summary>
    /// The aircraft's phase chain as a warning names it when cleared: its <see cref="PhaseClearSummary"/>, or "approach" when
    /// it has none.
    /// </summary>
    private static string ClearedChainSummary(AircraftState aircraft) =>
        ((aircraft.Phases is { } phases) ? PhaseClearSummary.Build(phases) : null) ?? "approach";

    /// <summary>
    /// The control state a torn-down phase chain owned: turn-rate and turn-direction overrides are released,
    /// airborne FOLLOW state is cleared, and the last assigned altitude is re-armed where
    /// <see cref="ResumeAssignedAltitudeAfterPhaseClear"/> allows it.
    /// </summary>
    private static void ReleaseChainControlState(AircraftState aircraft, bool clearedGoAround)
    {
        aircraft.Targets.TurnRateOverride = null;
        aircraft.Targets.HasExplicitTurnRate = false;
        aircraft.Targets.PreferredTurnDirection = null;
        AirborneFollowHelper.ClearFollowState(aircraft);
        ResumeAssignedAltitudeAfterPhaseClear(aircraft, clearedGoAround);
    }

    /// <summary>
    /// Field elevation (ft MSL) for an aircraft without an assigned runway — parked, taxiing, or a
    /// helicopter air-taxi / relocation with no runway. Resolves the operating airport's elevation
    /// rather than defaulting to 0 MSL, so a heli air-taxiing to a helipad descends to field level
    /// (at a non-sea-level airport, nowhere near 0). Prefers <see cref="AircraftState.AirportId"/>
    /// (the aircraft's field: its spawn airport, then the field it last touched down on), then the ground-layout airport, then the
    /// flight-plan departure/destination.
    /// </summary>
    internal static double ResolveFieldElevation(AircraftState aircraft, AirportGroundLayout? groundLayout)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        if (aircraft.AirportId is { Length: > 0 } operatingAirport && navDb.GetAirportElevation(operatingAirport) is { } opElev)
        {
            return opElev;
        }
        if (groundLayout?.AirportId is { Length: > 0 } layoutAirport && navDb.GetAirportElevation(layoutAirport) is { } layoutElev)
        {
            return layoutElev;
        }
        if (aircraft.FlightPlan.Departure is { Length: > 0 } departure && navDb.GetAirportElevation(departure) is { } depElev)
        {
            return depElev;
        }
        if (aircraft.FlightPlan.Destination is { Length: > 0 } destination && navDb.GetAirportElevation(destination) is { } destElev)
        {
            return destElev;
        }
        return 0;
    }

    internal static RunwayInfo? ResolveRunway(AircraftState aircraft, string runwayId)
    {
        RunwayInfo? result = FindRunway(aircraft, runwayId);
        if (result is null)
        {
            LogRunwayLookupMiss(aircraft, runwayId);
        }

        return result;
    }

    /// <summary>
    /// <see cref="ResolveRunway"/>'s miss warning, for a caller that ran <see cref="FindRunway"/> itself and knows the miss is a
    /// real error rather than the expected answer.
    /// </summary>
    internal static void LogRunwayLookupMiss(AircraftState aircraft, string runwayId)
    {
        if (RunwayAirportId(aircraft) is { } airportId)
        {
            var parsed = RunwayIdentifier.Parse(runwayId);
            Log.LogWarning(
                "Runway lookup failed for {Aircraft}: runway '{RunwayId}' not found at {Airport} (tried '{End1}' and '{End2}')",
                aircraft.Callsign,
                runwayId,
                airportId,
                parsed.End1,
                parsed.End2
            );
        }
    }

    /// <summary>
    /// The runway <paramref name="runwayId"/> names at the airport <see cref="ResolveRunway"/> reads it at, or <c>null</c>:
    /// the same lookup without its warning on a miss, for a reader that only asks (a scenario load reading its presets).
    /// A combined hold-short id ("28R/10L") resolves on whichever end the airport has.
    /// </summary>
    internal static RunwayInfo? FindRunway(AircraftState aircraft, string runwayId)
    {
        if (RunwayAirportId(aircraft) is not { } airportId)
        {
            return null;
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        var parsed = RunwayIdentifier.Parse(runwayId);
        return navDb.GetRunway(airportId, parsed.End1) ?? navDb.GetRunway(airportId, parsed.End2);
    }

    /// <summary>
    /// The airport a runway id resolves at. An aircraft physically on the ground departs/taxis on the airport its wheels are
    /// on — never on a filed destination. Prefer the physical/operational airport (mirrors SimulationEngine.ResolveGroundLayout)
    /// before the flight-plan fields, so a VFR plan filed with only a destination (e.g. KAPC while parked at OAK) does not send
    /// the runway lookup to the wrong airport and reject CTO/RWY/TAXI-to-runway. Empty strings are treated as null.
    /// </summary>
    private static string? RunwayAirportId(AircraftState aircraft) =>
        aircraft.Phases?.AssignedRunway?.AirportId is { Length: > 0 } assignedApt ? assignedApt
        : aircraft.AirportId is { Length: > 0 } operatingApt ? operatingApt
        : aircraft.Ground.Layout?.AirportId is { Length: > 0 } layoutApt ? layoutApt
        : aircraft.FlightPlan.Departure is { Length: > 0 } dep ? dep
        : aircraft.FlightPlan.Destination is { Length: > 0 } dest ? dest
        : null;

    internal static string RunwayLabel(AircraftState aircraft) => RunwayLabel(aircraft.Phases?.AssignedRunway);

    /// <summary>The <c>, Runway 28L</c> suffix a readback carries for <paramref name="runway"/>; empty for none.</summary>
    internal static string RunwayLabel(RunwayInfo? runway) =>
        runway is not null ? $", Runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)}" : "";

    internal static GroundNode? FindTaxiwayIntersection(AirportGroundLayout layout, string taxiway1, string taxiway2)
    {
        foreach (GroundNode node in layout.Nodes.Values)
        {
            bool hasTwy1 = false;
            bool hasTwy2 = false;
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.MatchesTaxiway(taxiway1))
                {
                    hasTwy1 = true;
                }

                if (edge.MatchesTaxiway(taxiway2))
                {
                    hasTwy2 = true;
                }

                if (hasTwy1 && hasTwy2)
                {
                    return node;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The fixes a direct-to style command routes to, or null when the command is not one.
    /// Every shape that sends an aircraft direct to a fix belongs here, so a single guard covers
    /// all of them.
    /// </summary>
    private static List<ResolvedFix>? DirectToFixes(ParsedCommand command) =>
        command switch
        {
            DirectToCommand c => c.Fixes,
            ForceDirectToCommand c => c.Fixes,
            ConstrainedForceDirectToCommand c => c.Fixes,
            AppendDirectToCommand c => c.Fixes,
            AppendForceDirectToCommand c => c.Fixes,
            TurnLeftDirectToCommand c => c.Fixes,
            TurnRightDirectToCommand c => c.Fixes,
            _ => null,
        };

    internal static CommandResult Ok(string message) => new(true, message);

    /// <summary>
    /// A refusal about YAAT's own command forms: shown in the terminal only, never voiced as a pilot "unable".
    /// </summary>
    internal static CommandResult OperatorGuidanceRefusal(string message) => new(false, message) { IsOperatorGuidance = true };

    private static CommandResult ApplyBlock(CommandBlock block, AircraftState aircraft)
    {
        block.IsApplied = true;
        CommandBlock? previous = aircraft.Queue.Applying;
        aircraft.Queue.Applying = block;
        CommandResult? result;
        try
        {
            result = block.ApplyAction?.Invoke(aircraft, false);
        }
        finally
        {
            aircraft.Queue.Applying = previous;
        }

        if (result is not null && !result.Success)
        {
            return result;
        }

        if (result?.Message is not null)
        {
            block.NaturalDescription = result.Message;
        }

        foreach (TrackedCommand cmd in block.Commands)
        {
            if (cmd.Type == TrackedCommandType.Immediate)
            {
                cmd.IsComplete = true;
            }
        }

        return result ?? new CommandResult(true);
    }

    /// <summary>
    /// Builds CommandBlocks from parsed blocks starting at <paramref name="startIndex"/>
    /// and appends them to the aircraft's command queue. Returns natural-language messages
    /// for each enqueued block.
    /// </summary>
    /// <summary>
    /// Removes pending queue blocks whose dimensions conflict with the incoming command,
    /// preserving non-conflicting blocks. For each transmission's applied frontier, marks conflicting
    /// tracked commands as complete (superseded). Returns the preserved blocks (removed
    /// from the queue) so the caller can re-append them after enqueueing new blocks.
    /// <paramref name="droppedBlocks"/> receives every pending block that was lost outright
    /// (full conflict), so callers can warn the RPO. Partial splits — where
    /// some commands in a block were preserved — are NOT reported, since the queued
    /// instruction survived in modified form. Already-applied
    /// blocks are likewise NOT reported: their effect already took hold (e.g. a chain of
    /// CFIX crossing restrictions stamped on the route, or an earlier DM/SPEED), so
    /// superseding them is not a loss the RPO needs to re-issue.
    /// </summary>
    private static List<CommandBlock> ClearConflictingBlocks(
        AircraftState aircraft,
        CommandDimension incomingDimensions,
        DispatchContext ctx,
        bool preserveTriggeredBlocks,
        out List<CommandBlock> droppedBlocks
    )
    {
        CommandQueue queue = aircraft.Queue;
        droppedBlocks = [];

        if (preserveTriggeredBlocks)
        {
            return PartitionQueue(queue, incomingDimensions, ctx, preserveTriggeredBlocks, droppedBlocks);
        }

        // A compound that claims no axis (a bare WAIT or WAITD, SQ; WAIT n) instructs nothing, so it conflicts with nothing
        // queued: the queue stays as it is.
        if (incomingDimensions == CommandDimension.None)
        {
            return [];
        }

        // An instruction on every axis still goes command by command: only a reset clears everything, and that is decided
        // before this is called (ClearForIncoming).
        return PartitionQueue(queue, incomingDimensions, ctx, preserveTriggeredBlocks: false, droppedBlocks);
    }

    /// <summary>
    /// The per-block half of <see cref="ClearConflictingBlocks"/>. Passed blocks stay in place. Each transmission's applied
    /// frontier stays in place too, with its conflicting tracked commands marked complete (superseded): partitioning it
    /// would split it and re-queue it as a block that holds its chain until the rest of it finishes. Every other block is
    /// removed and returned when it survives (whole or split), or reported in <paramref name="droppedBlocks"/> when it is an
    /// unapplied block lost outright.
    /// </summary>
    private static List<CommandBlock> PartitionQueue(
        CommandQueue queue,
        CommandDimension incomingDimensions,
        DispatchContext ctx,
        bool preserveTriggeredBlocks,
        List<CommandBlock> droppedBlocks
    )
    {
        var kept = new List<CommandBlock>();
        var preserved = new List<CommandBlock>();
        var supersededChains = new HashSet<int>();
        foreach (CommandBlock block in queue.Blocks)
        {
            if (IsKeptInPlace(queue, block))
            {
                MarkSupersededCommands(block, incomingDimensions);
                kept.Add(block);
                continue;
            }

            // A chain whose pending lateral part the incoming instruction supersedes loses that block whole and every unapplied
            // block after it, their altitude and speed parts included: none is split off. Queue order is chain order.
            if (IsLaterallySuperseded(block, incomingDimensions, preserveTriggeredBlocks))
            {
                supersededChains.Add(block.TransmissionId);
            }

            CommandBlock? survivor =
                (!block.IsApplied && supersededChains.Contains(block.TransmissionId))
                    ? null
                    : SurvivorOf(block, incomingDimensions, ctx, preserveTriggeredBlocks);

            if (survivor is not null)
            {
                preserved.Add(survivor);
            }
            else if (!block.IsApplied)
            {
                // Already-applied blocks have delivered their effect; superseding them is not a
                // loss (e.g. a chain of CFIX restrictions already stamped on the route), so drop
                // them silently. Only not-yet-applied queued work is reported as lost.
                droppedBlocks.Add(block);
            }
        }

        queue.Blocks.Clear();
        queue.Blocks.AddRange(kept);
        return preserved;
    }

    /// <summary>A passed block, or a transmission's applied frontier: both stay where they are in the queue.</summary>
    private static bool IsKeptInPlace(CommandQueue queue, CommandBlock block) => block.IsPassed || (block.IsApplied && queue.IsFrontier(block));

    /// <summary>
    /// What is left of <paramref name="block"/> once the incoming dimensions take theirs: the block whole, when a firing
    /// deferral preserves it as a pending conditional, else its non-conflicting split, or null. A JRADO, JRADI, JAWY or DEPART
    /// follow-on, and the direct queued for the departure turn gate, are part of an immediate instruction rather than a
    /// conditional, so they are split like any other block.
    /// </summary>
    private static CommandBlock? SurvivorOf(
        CommandBlock block,
        CommandDimension incomingDimensions,
        DispatchContext ctx,
        bool preserveTriggeredBlocks
    ) => IsPreservedWhole(block, preserveTriggeredBlocks) ? block : SplitBlockNonConflicting(block, incomingDimensions, ctx);

    /// <summary>
    /// A pending conditional a firing deferral keeps verbatim; never a JRADO, JRADI, JAWY or DEPART follow-on, nor the direct the
    /// takeoff-clearance fold queues for the departure turn gate (<c>CTO, DCTF SUNOL</c>): both are part of an immediate
    /// instruction rather than a conditional the controller typed.
    /// </summary>
    private static bool IsPreservedWhole(CommandBlock block, bool preserveTriggeredBlocks) =>
        preserveTriggeredBlocks && (block.Trigger is { Type: not BlockTriggerType.AfterDepartureTurnGate }) && !block.IsNavigationFollowUp;

    /// <summary>
    /// An unapplied block whose lateral part an incoming lateral instruction supersedes. Blocks with no transmission id
    /// (hand-built, or restored from before ids) form no chain whose rest could be dropped.
    /// </summary>
    private static bool IsLaterallySuperseded(CommandBlock block, CommandDimension incomingDimensions, bool preserveTriggeredBlocks) =>
        ((incomingDimensions & CommandDimension.Lateral) != 0)
        && !block.IsApplied
        && (block.TransmissionId != 0)
        && ((block.Dimensions & CommandDimension.Lateral) != 0)
        && !IsPreservedWhole(block, preserveTriggeredBlocks);

    /// <summary>
    /// Marks an applied frontier's tracked commands the incoming dimensions take over as complete (superseded); a passed
    /// block's commands are already complete or past caring. GetDimension(TrackedCommandType) can never yield Ground — no
    /// tracked type is a surface command — so an incoming Ground marks nothing here by design; the surface half of a
    /// supersede is decided per command in SplitBlockNonConflicting, against the queued dimension.
    /// </summary>
    private static void MarkSupersededCommands(CommandBlock block, CommandDimension incomingDimensions)
    {
        if (block.IsPassed)
        {
            return;
        }

        foreach (TrackedCommand cmd in block.Commands)
        {
            if (!cmd.IsComplete && (CommandDescriber.GetDimension(cmd.Type) & incomingDimensions) != 0)
            {
                cmd.IsComplete = true;
            }
        }
    }

    /// <summary>
    /// Hands back the id a refused transmission took, and forgets that transmission as the source of a DVIA or CVIA or a
    /// speed it applied before the refusal: the next transmission takes the same id, and a CFIX in it must not read the
    /// earlier via clearance as its own, nor a via or approach clearance in it read the earlier speed as restated with it.
    /// The speed half is defensive: no current dispatch shape applies a speed and then refuses the transmission (a
    /// phase-less dispatch dry-runs its first block before applying anything, and a tower driver's block is applied on a
    /// dry-run copy first, so a sibling refused there refuses the transmission before anything applies); only a copy that
    /// diverges from the aircraft lets a speed sibling apply ahead of a later sibling's failure.
    /// </summary>
    private static void RewindTransmission(AircraftState aircraft, int lastTransmissionId)
    {
        aircraft.Queue.RewindTransmissionId(lastTransmissionId);
        if (aircraft.Targets.AssignedSpeedTransmissionId > lastTransmissionId)
        {
            aircraft.Targets.AssignedSpeedTransmissionId = lastTransmissionId;
        }

        if (aircraft.Procedure.StarViaTransmissionId > lastTransmissionId)
        {
            aircraft.Procedure.StarViaTransmissionId = null;
        }

        if (aircraft.Procedure.ClimbViaTransmissionId > lastTransmissionId)
        {
            aircraft.Procedure.ClimbViaTransmissionId = null;
        }
    }

    private static string DescribeQueueBlock(CommandBlock block) =>
        !string.IsNullOrEmpty(block.Description) ? block.Description : block.NaturalDescription;

    /// <summary>A cancelled deferral as the controller typed it, gate included (<c>WAIT 30 TAXI M4 M1</c>), else its payload.</summary>
    private static string DescribeDeferral(DeferredDispatch deferral) =>
        !string.IsNullOrEmpty(deferral.SourceText)
            ? deferral.SourceText
            : string.Join("; ", deferral.Payload.Blocks.Select(b => string.Join(", ", b.Commands.Select(CommandDescriber.DescribeCommand))));

    /// <summary>
    /// Append a "queue cleared" warning to <paramref name="aircraft"/>'s PendingWarnings
    /// when the dispatcher silently dropped one or more queued blocks. The warning lists
    /// what was lost so an RPO can re-issue any instructions that mattered.
    ///
    /// Suppresses dropped blocks the incoming compound re-issues: one whose description equals
    /// one of the incoming blocks, or an unconditional one each of whose commands appears among
    /// the incoming compound's unconditional commands (<c>HS B</c> queued, <c>TAXIAUTO 30, HS B</c>
    /// sent; a conditional <c>AT B HS C</c> does not re-issue a queued <c>HS C</c>). This makes
    /// re-sending an instruction silent rather than emitting a spurious "lost: …" warning that
    /// names exactly what the user just re-issued. Every cancelled deferral in
    /// <paramref name="cancelledDeferrals"/> is named, after the dropped blocks.
    /// </summary>
    private static void EmitQueueClearWarning(
        AircraftState aircraft,
        List<CommandBlock> dropped,
        List<DeferredDispatch> cancelledDeferrals,
        CompoundCommand compound
    )
    {
        if ((dropped.Count == 0) && (cancelledDeferrals.Count == 0))
        {
            return;
        }

        HashSet<string> incomingBlocks = ComputeIncomingBlockDescriptions(compound);
        HashSet<string> incomingCommands = new(
            compound.Blocks.Where(b => b.Condition is null).SelectMany(b => b.Commands).Select(CommandDescriber.DescribeCommand),
            StringComparer.OrdinalIgnoreCase
        );
        var trulyLost = dropped
            .Where(b => !incomingBlocks.Contains(DescribeQueueBlock(b)) && !IsReissuedByIncomingCommands(b, incomingCommands))
            .Select(DescribeQueueBlock)
            .Concat(cancelledDeferrals.Select(DescribeDeferral))
            .ToList();
        if (trulyLost.Count == 0)
        {
            return;
        }

        string src = compound.SourceText ?? CommandDescriber.DescribeNatural(compound.Blocks[0].Commands[0]);
        string lost = string.Join(", ", trulyLost);
        aircraft.PendingWarnings.Add($"{aircraft.Callsign} queue cleared by {src} (lost: {lost})");
    }

    /// <summary>
    /// Whether every command of an unconditional dropped block is among <paramref name="incomingCommands"/>. A triggered
    /// block is re-issued only with its condition, which the whole-block description match covers; a block restored
    /// from a snapshot before rehydration has no parsed commands and is matched by description alone.
    /// </summary>
    private static bool IsReissuedByIncomingCommands(CommandBlock block, HashSet<string> incomingCommands) =>
        (block.Trigger is null)
        && block.ParsedCommands is { Count: > 0 } commands
        && commands.All(c => incomingCommands.Contains(CommandDescriber.DescribeCommand(c)));

    /// <summary>
    /// Mirrors the block-description format produced by <see cref="EnqueueBlocks"/> so the
    /// "queue cleared" warning can suppress entries that the same dispatch is about to
    /// re-enqueue. Keep this in sync with the <c>blockDesc</c> construction there.
    /// </summary>
    private static HashSet<string> ComputeIncomingBlockDescriptions(CompoundCommand compound)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ParsedBlock pb in compound.Blocks)
        {
            string blockDesc = string.Join(", ", pb.Commands.Select(CommandDescriber.DescribeCommand));
            blockDesc = pb.Condition switch
            {
                LevelCondition lv => $"at {lv.Altitude}ft: {blockDesc}",
                AtFixCondition at => $"at {FormatAtLabel(at)}: {blockDesc}",
                AtGroundEntityCondition ge => $"at {FormatGroundLabel(ge)}: {blockDesc}",
                GiveWayCondition gw => $"giveway {gw.TargetCallsign}: {blockDesc}",
                DistanceFinalCondition df => $"at {df.DistanceNm}nm final: {blockDesc}",
                _ => blockDesc,
            };
            set.Add(blockDesc);
        }
        return set;
    }

    /// <summary>
    /// Returns a version of the block with only the non-conflicting commands, or null
    /// if all commands conflict. If no commands conflict, returns the original block.
    /// For partial conflicts, rebuilds the block from the remaining ParsedCommands.
    /// </summary>
    /// <summary>
    /// The condition label a queued block's descriptions are prefixed with — <c>("at OAK: ", "At OAK: ")</c> for
    /// <c>AT OAK …</c>, both empty for an unconditional block. Carried as one value so <see cref="CreateBlock"/> stays
    /// inside the positional-parameter budget.
    /// </summary>
    private readonly record struct BlockLabels(string DescriptionPrefix, string NaturalPrefix);

    /// <summary>
    /// Maps a block's parsed condition to the label its descriptions are prefixed with. The sole source of those
    /// prefixes: <see cref="CreateBlock"/> stores them on the block so a supersede-split can re-apply them verbatim
    /// rather than re-deriving them from the (lossy) <see cref="BlockTrigger"/>.
    /// </summary>
    private static BlockLabels BuildConditionLabels(BlockCondition? condition)
    {
        switch (condition)
        {
            case LevelCondition lv:
                return new BlockLabels($"at {lv.Altitude}ft: ", $"At {lv.Altitude:N0} ft: ");
            case AtFixCondition at:
            {
                string atLabel = FormatAtLabel(at);
                return new BlockLabels($"at {atLabel}: ", $"At {atLabel}: ");
            }
            case AtGroundEntityCondition ge:
            {
                string geLabel = FormatGroundLabel(ge);
                return new BlockLabels($"at {geLabel}: ", $"At {geLabel}: ");
            }
            case GiveWayCondition gw:
                return new BlockLabels($"giveway {gw.TargetCallsign}: ", $"After {gw.TargetCallsign} passes: ");
            case DistanceFinalCondition df:
                return new BlockLabels($"at {df.DistanceNm}nm final: ", $"At {df.DistanceNm}nm final: ");
            case OnHoldShortCondition:
                return new BlockLabels("on hold-short: ", "Once holding short: ");
            case OnTheGoCondition:
                return new BlockLabels("on the go: ", "On the go: ");
            case OnHandoffCondition:
                return new BlockLabels("on handoff: ", "On handoff: ");
            case AtDepartureTurnGateCondition:
                return new BlockLabels("after the departure turn: ", "After the departure turn: ");
            default:
                return new BlockLabels("", "");
        }
    }

    /// <summary>
    /// The single construction point for queued <see cref="CommandBlock"/>s. Everything derivable from the block's
    /// parsed commands — <see cref="CommandBlock.Commands"/>, <see cref="CommandBlock.Dimensions"/>,
    /// <see cref="CommandBlock.HasTrackCommand"/>, <see cref="CommandBlock.IsWaitBlock"/>, and the command list behind
    /// <see cref="CommandBlock.ApplyAction"/> — is derived here, so the enqueue path and the supersede-split path
    /// cannot drift apart.
    /// </summary>
    /// <remarks>
    /// Track commands (HO/TRACK/DROP/…) have no arm in <see cref="ApplyCommand"/>. They stay in
    /// <see cref="CommandBlock.ParsedCommands"/>, where <c>SimulationEngine.ProcessTriggeredTrackBlocks</c> reads them
    /// at trigger-fire time, but are kept out of the <see cref="CommandBlock.ApplyAction"/> so a triggered block never
    /// reaches <see cref="ApplyCommand"/>'s no-dispatcher-arm default.
    ///
    /// A caller rebuilding an existing block must copy that block's live wait countdown and
    /// <see cref="CommandBlock.TrackApplied"/> guard across afterwards: both are per-block runtime state and cannot be
    /// derived from the commands.
    /// </remarks>
    private static CommandBlock CreateBlock(
        List<ParsedCommand> parsedCommands,
        BlockTrigger? trigger,
        BlockLabels labels,
        string? sourceCommandText,
        DispatchContext ctx
    )
    {
        bool hasTrackCommand = parsedCommands.Exists(TrackEngine.IsTrackCommand);
        List<ParsedCommand> applyCommands = hasTrackCommand ? [.. parsedCommands.Where(c => !TrackEngine.IsTrackCommand(c))] : parsedCommands;

        var tracked = new List<TrackedCommand>(parsedCommands.Count);
        foreach (ParsedCommand cmd in parsedCommands)
        {
            tracked.Add(new TrackedCommand { Type = CommandDescriber.ClassifyCommand(cmd) });
        }

        CommandDimension dimensions = AggregateDimensions(parsedCommands);

        // Sum all leading waits — `AT A WAIT 5 WAIT 10 <cmd>` merges two WaitCommands into one block.
        double waitSeconds = parsedCommands.OfType<WaitCommand>().Sum(w => w.Seconds);
        double waitDistanceNm = parsedCommands.OfType<WaitDistanceCommand>().Sum(w => w.DistanceNm);
        bool hasWait = parsedCommands.Exists(c => c is WaitCommand or WaitDistanceCommand);

        string description = labels.DescriptionPrefix + string.Join(", ", parsedCommands.Select(CommandDescriber.DescribeCommand));
        string naturalDescription = labels.NaturalPrefix + string.Join(", ", parsedCommands.Select(CommandDescriber.DescribeNatural));

        var block = new CommandBlock
        {
            Trigger = trigger,
            ParsedCommands = [.. parsedCommands],
            Commands = tracked,
            Dimensions = dimensions,
            Description = description,
            NaturalDescription = naturalDescription,
            DescriptionPrefix = labels.DescriptionPrefix,
            NaturalDescriptionPrefix = labels.NaturalPrefix,
            IsWaitBlock = hasWait,
            WaitRemainingSeconds = waitSeconds,
            WaitRemainingDistanceNm = waitDistanceNm,
            SourceCommandText = sourceCommandText,
            HasTrackCommand = hasTrackCommand,
            HasDeleteCommand = parsedCommands.Exists(c => c is DeleteCommand),
            IsScenarioScripted = ctx.IsScenarioScripted,
            TransmissionId = ctx.TransmissionId,
            CrossingsClearedInTransmission = ctx.CrossingsClearedInTransmission,
            CrossFeedsFollowingClearance = ctx.CrossFeedsFollowingClearance,
        };
        block.ApplyAction = BuildApplyAction(applyCommands, ctx, block);
        return block;
    }

    /// <summary>
    /// Rebuilds the non-serialized halves of a queued block after a snapshot restore:
    /// <see cref="CommandBlock.ParsedCommands"/> and <see cref="CommandBlock.ApplyAction"/>. Both are
    /// closures/objects that only exist in the dispatch that created the block, so a restored block used
    /// to reach its turn, mark itself applied, and silently do nothing — the queued instruction vanished
    /// across every rewind and bug-bundle replay.
    ///
    /// Recovery re-parses <see cref="CommandBlock.SourceCommandText"/> (the same durable text the track
    /// path and the pattern pre-arm already recover from) and picks this block's sub-block by matching
    /// the serialized <see cref="CommandBlock.Description"/> against each candidate's regenerated
    /// description — longest match wins, so a candidate that is a suffix of another can't shadow it.
    ///
    /// A block may hold fewer commands than the candidate it came from: a leading <c>APT</c> is peeled off
    /// the front of its block before the rest is dispatched, and the remainder keeps the whole original
    /// source text. So each candidate is matched on its last <see cref="CommandBlock.Commands"/><c>.Count</c>
    /// commands — that list of <see cref="TrackedCommand"/>s is serialized (<c>CommandBlockDto.Commands</c>),
    /// one entry per parsed command, so it survives the restore and says how many commands this block holds.
    /// Returns false when the text no longer parses or no candidate matches (the caller warns).
    /// </summary>
    internal static bool RehydrateRestoredBlock(CommandBlock block, AircraftState aircraft, DispatchContext ctx)
    {
        if (string.IsNullOrEmpty(block.SourceCommandText))
        {
            return false;
        }

        ParseResult<CompoundCommand> reparsed = CommandParser.ParseCompound(
            block.SourceCommandText,
            aircraft.FlightPlan.Route,
            ctx: FixResolutionContext.From(aircraft.FlightPlan)
        );
        if (!reparsed.IsSuccess || reparsed.Value is not { } compound)
        {
            return false;
        }

        // The navigation verbs that queue a *follow-up* block (JRADO/JRADI/JAWY intercept, DEPART reach-fix)
        // rehydrate from their own factory instead: their dispatch arm sets the immediate half and enqueues
        // the follow-up, so applying the re-parsed instruction would queue a second block rather than rebuild
        // this one. The trigger is the serialized one and is left alone.
        if (TryRebuildQueuedNavigationBlock(block, compound))
        {
            return true;
        }

        if (MatchFoldedOrUnfolded(block, compound) is not { } matched)
        {
            return false;
        }

        // Mirror CreateBlock: track commands stay out of the ApplyAction (they have no ApplyCommand arm
        // and are dispatched by SimulationEngine.ProcessTriggeredTrackBlocks) but stay in ParsedCommands.
        // The crossings cleared in the transmission are the block's own serialized facts, as CreateBlock wrote them.
        var applyCommands = matched.Where(c => !TrackEngine.IsTrackCommand(c)).ToList();
        block.ParsedCommands = matched;
        DispatchContext blockCtx = ctx with
        {
            CrossingsClearedInTransmission = block.CrossingsClearedInTransmission,
            CrossFeedsFollowingClearance = block.CrossFeedsFollowingClearance,
        };
        block.ApplyAction = BuildApplyAction(applyCommands, blockCtx, block);

        // Dimensions is a coarse pre-filter derived from the commands, not durable state, so the live table
        // wins over the value the writing build serialized: a snapshot taken before surface clearances
        // narrowed from All to Ground would otherwise restore a taxi block that still wipes airborne work.
        block.Dimensions = AggregateDimensions(matched);
        return true;
    }

    /// <summary>
    /// The commands <paramref name="block"/> holds, matched in the folded <paramref name="compound"/> first (the block was
    /// queued from the folded transmission: unfolded, a queued "CTO, DCT SUNOL" would match its bare DCT), then in the unfolded
    /// one, which is how a build before the takeoff-clearance fold queued it ([CTO, FH 270]). A fold that refuses leaves only
    /// the unfolded parse. Null when neither matches.
    /// </summary>
    private static List<ParsedCommand>? MatchFoldedOrUnfolded(CommandBlock block, CompoundCommand compound)
    {
        CompoundCommand folded = compound;
        List<ParsedCommand>? matched = (FoldIntoTakeoffClearance(ref folded) is null) ? MatchSourceBlock(block, folded) : null;
        return matched ?? MatchSourceBlock(block, compound);
    }

    /// <summary>
    /// The commands <paramref name="block"/> holds, from the block of <paramref name="compound"/> (re-parsed from its source
    /// text) it came from: each candidate is matched on its last <see cref="CommandBlock.Commands"/><c>.Count</c> commands
    /// against the block's description, longest match winning and, between equal matches (a transmission that repeats a
    /// block), the earliest, whose commands are the same. So the match cannot place a block in its transmission, and
    /// nothing reads that from it. Null when none matches.
    /// </summary>
    private static List<ParsedCommand>? MatchSourceBlock(CommandBlock block, CompoundCommand compound)
    {
        int commandCount = block.Commands.Count;
        List<ParsedCommand>? matched = null;
        int matchedLength = -1;
        foreach (ParsedBlock candidate in compound.Blocks)
        {
            if (commandCount == 0 || candidate.Commands.Count < commandCount)
            {
                continue;
            }

            List<ParsedCommand> suffix = [.. candidate.Commands.Skip(candidate.Commands.Count - commandCount)];
            string candidateDescription = string.Join(", ", suffix.Select(CommandDescriber.DescribeCommand));
            if (candidateDescription.Length > matchedLength && block.Description.EndsWith(candidateDescription, StringComparison.Ordinal))
            {
                matched = suffix;
                matchedLength = candidateDescription.Length;
            }
        }

        return matched;
    }

    /// <summary>
    /// Rebuilds a restored follow-up block queued by <see cref="NavigationCommandHandler"/> (JRADO/JRADI/JAWY
    /// intercept, DEPART reach-fix) from the same factory that built it live. The source text is the
    /// instruction's own canonical text, so the re-parsed command is the *instruction*, not the block's
    /// follow-on action — applying it would set the immediate half and queue a second block.
    ///
    /// The block's <see cref="CommandBlock.Description"/> identifies the follow-up, since the four factories
    /// render it from the instruction alone: a block carrying the same instruction behind a condition
    /// (e.g. <c>AT FIXIE JRADO OAK090</c>) or as an unconditional instruction block has a different
    /// description and keeps the ordinary rebuilt-ApplyAction path. A JAWY block's description names the fix
    /// sequence, which is rebuilt from the block's saved trigger and matched against that same saved
    /// description.
    /// </summary>
    private static bool TryRebuildQueuedNavigationBlock(CommandBlock block, CompoundCommand compound)
    {
        if (compound.Blocks.Count != 1 || compound.Blocks[0].Commands.Count != 1)
        {
            return false;
        }

        ParsedCommand command = compound.Blocks[0].Commands[0];

        // A JAWY block's fix sequence is rebuilt from its trigger, and the saved description picks which of the
        // candidate sequences it was. When nothing matches — a conditional JAWY block, say — this method returns
        // false and the ordinary text-match path in the caller runs instead.
        if (command is JoinAirwayCommand jawy && RebuildRestoredAirwayBlock(jawy, block) is { } airway)
        {
            CopyRebuiltNavigationBlock(block, airway);
            return true;
        }

        CommandBlock? rebuilt = command switch
        {
            JoinRadialOutboundCommand jrado => NavigationCommandHandler.BuildJradoInterceptBlock(jrado, block.TransmissionId),
            JoinRadialInboundCommand jradi => NavigationCommandHandler.BuildJradiInterceptBlock(jradi, block.TransmissionId),
            DepartFixCommand depart => NavigationCommandHandler.BuildDepartBlock(depart, block.TransmissionId),
            _ => null,
        };

        if (rebuilt is null || !string.Equals(rebuilt.Description, block.Description, StringComparison.Ordinal))
        {
            return false;
        }

        CopyRebuiltNavigationBlock(block, rebuilt);
        return true;
    }

    /// <summary>Takes the rebuilt candidate's runtime halves onto the restored block; the trigger stays as serialized.</summary>
    private static void CopyRebuiltNavigationBlock(CommandBlock block, CommandBlock rebuilt)
    {
        block.ParsedCommands = rebuilt.ParsedCommands;
        block.ApplyAction = rebuilt.ApplyAction;
        block.Dimensions = rebuilt.Dimensions;
    }

    private static CommandBlock? RebuildRestoredAirwayBlock(JoinAirwayCommand jawy, CommandBlock block)
    {
        if (block.Trigger is not { } trigger)
        {
            return null;
        }

        foreach (NavigationCommandHandler.AirwayInterceptPlan plan in NavigationCommandHandler.PlanAirwayInterceptsFromTrigger(jawy, trigger))
        {
            CommandBlock candidate = NavigationCommandHandler.BuildAirwayInterceptBlock(jawy, plan, block.TransmissionId);
            if (string.Equals(candidate.Description, block.Description, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// The union of what a block's commands seize when they fire — <see cref="CommandBlock.Dimensions"/>. A coarse
    /// pre-filter only: once it reports an overlap, <see cref="SplitBlockNonConflicting"/> re-tests command by
    /// command. Derived here for both writers (<see cref="CreateBlock"/> and <see cref="RehydrateRestoredBlock"/>)
    /// so the rule has one definition.
    /// </summary>
    private static CommandDimension AggregateDimensions(List<ParsedCommand> parsedCommands)
    {
        CommandDimension dimensions = CommandDimension.None;
        foreach (ParsedCommand cmd in parsedCommands)
        {
            dimensions |= CommandDescriber.GetCommandDimension(cmd);
        }

        return dimensions;
    }

    private static CommandBlock? SplitBlockNonConflicting(CommandBlock block, CommandDimension conflictingDims, DispatchContext ctx)
    {
        // If the block has no dimensional overlap at all, keep it entirely
        if ((block.Dimensions & conflictingDims) == 0)
        {
            return block;
        }

        // If we can't split (no ParsedCommands stored), the whole block conflicts
        if (block.ParsedCommands is null || block.ParsedCommands.Count != block.Commands.Count)
        {
            return null;
        }

        // Find which command indices to keep. This reads GetQueuedCommandDimension — what the command occupies while
        // it waits — not GetDimension(TrackedCommandType), which reports None for every verb that classifies as
        // Immediate. A block whose aggregate Dimensions say "conflict" must not then keep every one of its commands:
        // that is how a queued pattern entry used to survive the vector that replaced its lateral plan, and fire the
        // moment the superseded DCT ahead of it was marked complete.
        var keepIndices = new List<int>();
        for (int i = 0; i < block.Commands.Count; i++)
        {
            if ((CommandDescriber.GetQueuedCommandDimension(block.ParsedCommands[i]) & conflictingDims) == 0)
            {
                keepIndices.Add(i);
            }
        }

        if (keepIndices.Count == 0)
        {
            return null;
        }

        if (keepIndices.Count == block.Commands.Count)
        {
            return block;
        }

        return RebuildKeeping(block, keepIndices, ctx);
    }

    /// <summary>
    /// <paramref name="block"/> rebuilt with only the commands at <paramref name="keepIndices"/>, its runtime state carried
    /// over. <paramref name="block"/>'s ParsedCommands must line up with its Commands.
    /// </summary>
    private static CommandBlock RebuildKeeping(CommandBlock block, List<int> keepIndices, DispatchContext ctx)
    {
        // Rebuild a new block with only the kept commands, keeping the condition label ("at OAK: ") that
        // tells the controller when the survivors will fire.
        List<ParsedCommand> parsed =
            block.ParsedCommands ?? throw new InvalidOperationException($"{block.Description}: a block without parsed commands cannot be split");
        var keptParsed = keepIndices.Select(i => parsed[i]).ToList();
        var labels = new BlockLabels(block.DescriptionPrefix, block.NaturalDescriptionPrefix);

        // The kept commands still belong to the transmission that queued them, not to the superseding one.
        CommandBlock rebuilt = CreateBlock(
            keptParsed,
            block.Trigger,
            labels,
            block.SourceCommandText,
            ctx with
            {
                TransmissionId = block.TransmissionId,
                CrossingsClearedInTransmission = block.CrossingsClearedInTransmission,
                CrossFeedsFollowingClearance = block.CrossFeedsFollowingClearance,
            }
        );

        // Runtime state the surviving commands cannot describe: a partially-elapsed wait, the guard that stops an
        // already-dispatched track command from firing twice, and how far the block's trigger has progressed. All of
        // it belongs to the block being replaced, and CreateBlock returns it defaulted.
        //
        // The trigger flags matter most: TriggerMet is a latch because IsTriggerMet goes false again once the aircraft
        // flies past the fix, so a rebuilt block that forgets it re-arms against a condition that has already
        // happened — it never completes and pins the queue behind it, or re-applies its commands if the trigger can
        // still evaluate true.
        rebuilt.WaitRemainingSeconds = block.WaitRemainingSeconds;
        rebuilt.WaitRemainingDistanceNm = block.WaitRemainingDistanceNm;
        rebuilt.TrackApplied = block.TrackApplied;
        rebuilt.WaitingForRelease = block.WaitingForRelease;
        rebuilt.IsApplied = block.IsApplied;
        rebuilt.IsPassed = block.IsPassed;
        rebuilt.TriggerMet = block.TriggerMet;
        rebuilt.TriggerCrossingObserved = block.TriggerCrossingObserved;
        rebuilt.TriggerTerminatorObserved = block.TriggerTerminatorObserved;
        rebuilt.TriggerClimbObserved = block.TriggerClimbObserved;
        rebuilt.TriggerDepartureEnd = block.TriggerDepartureEnd;
        rebuilt.TriggerPatternExitObserved = block.TriggerPatternExitObserved;
        rebuilt.TriggerMissed = block.TriggerMissed;
        rebuilt.TriggerClosestApproach = block.TriggerClosestApproach;

        return rebuilt;
    }

    private static List<string> EnqueueBlocks(CompoundCommand compound, int startIndex, AircraftState aircraft, DispatchContext ctx)
    {
        var messages = new List<string>();

        for (int i = startIndex; i < compound.Blocks.Count; i++)
        {
            ParsedBlock parsedBlock = compound.Blocks[i];

            BlockTrigger? trigger = ConvertCondition(parsedBlock.Condition, aircraft, ctx);
            if (trigger is null && parsedBlock.Condition is AtGroundEntityCondition unresolved)
            {
                aircraft.PendingWarnings.Add($"AT ground entity not found: {FormatGroundLabel(unresolved)}");
                continue;
            }

            BlockLabels labels = BuildConditionLabels(parsedBlock.Condition);
            DispatchContext blockCtx = ForTransmissionBlock(ctx, compound.Blocks, i);
            CommandBlock commandBlock = CreateBlock([.. parsedBlock.Commands], trigger, labels, compound.SourceText, blockCtx);

            aircraft.Queue.Blocks.Add(commandBlock);
            messages.Add(commandBlock.NaturalDescription);
        }

        return messages;
    }

    /// <summary>
    /// Applies one command of a block as it fires, live or from the queue. With a phase active: an altitude assignment on an
    /// approach leg follows <see cref="ApproachAltitudeVerdict"/> (cancel the approach once a dry run accepts the command, or
    /// apply it and hold it until established);
    /// a tower verb goes through <see cref="TryApplyTowerCommand"/>, clearing the phase chain first when it asks to. Anything
    /// else clears the phase chain first when it is a direct that no longer keeps the cleared approach
    /// (<see cref="FiredDirectCancelsTheApproach"/>), then is <see cref="ApplyCommand"/>; with no phase it is plainly
    /// <see cref="ApplyCommand"/>.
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
        ClearPhaseChainForBlock(ac, [cmd], CommandDescriber.DescribeNatural(cmd));
        return ApplyCommand(cmd, ac, ctx);
    }

    /// <summary>
    /// A command no tower verb claimed: a direct that no longer keeps the cleared approach clears the phase chain first, with the
    /// block's own commands so a CFIX at a reached hold's fix is seen (<see cref="ClearPhaseChainForBlock"/>), then the command
    /// applies.
    /// </summary>
    private static CommandResult ApplyUnclaimed(ParsedCommand cmd, AircraftState ac, Phase currentPhase, DispatchContext ctx, FiredBlock block)
    {
        // A later command of the block the then-current phase rejects refuses the block, as the dry run judged it.
        if ((!block.IsDriver) && (SiblingGateRefusal(cmd, currentPhase) is { } refusal))
        {
            return refusal;
        }

        MissedHoldAfterDirect? missedHold = null;
        if (FiredDirectCancelsTheApproach(cmd, ac, currentPhase, block))
        {
            string cancelledBy = string.IsNullOrEmpty(block.SourceText) ? CommandDescriber.DescribeNatural(cmd) : block.SourceText;
            missedHold = MissedHoldAfterPreMapDirect(ac, block.Commands);
            ClearPhaseChainForBlock(ac, block.Commands, cancelledBy);
        }

        CommandResult result = ApplyCommand(cmd, ac, ctx);
        if (result.Success)
        {
            InstallMissedHold(ac, missedHold);
        }

        return result;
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
    /// How <see cref="ApplyBlockCommand"/> sees the block a command fires from: all its commands, the source text the queue kept
    /// for it when any, <see cref="Kept"/> set to those commands when the block keeps the approach
    /// (<see cref="ApproachDirectTo.KeepsApproach"/>), and whether this command is the block's phase-gate driver, the one
    /// <see cref="DispatchWithPhase"/> gates for a live transmission.
    /// </summary>
    private readonly record struct FiredBlock(
        IReadOnlyList<ParsedCommand> Commands,
        IReadOnlyList<ParsedCommand>? Kept,
        string? SourceText,
        bool IsDriver
    );

    /// <summary>
    /// Whether a direct-to firing from a queued or conditional block cancels the cleared approach: the fire-time twin of the
    /// live path's clear for a direct that no longer keeps it (<see cref="DispatchCompoundCore"/> skips that clear when
    /// <see cref="ApproachDirectTo.KeepsApproach"/> holds). Only the block's phase-gate driver is judged, as
    /// <see cref="DispatchWithPhase"/> gates only that command, and a block that keeps the approach re-points the chain instead
    /// (<see cref="FiredBlock.Kept"/>). The same holds while flying the published missed approach, its go-around climb included
    /// (<see cref="ApproachDirectTo.IsFlyingTheMissed"/>). A command that is not a direct off the approach chain or the missed
    /// approach is not this defect and applies with the phase untouched, as it always has.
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
        var captured = commands.ToList();
        return (ac, firedFromQueue) =>
        {
            // The lift spans the whole block, as DispatchCompoundCore's does: every command is judged against the held phase.
            HoldLift? lift = BeginHoldLift(ac);
            try
            {
                return ApplyCapturedBlock(captured, ctx, block, ac, firedFromQueue);
            }
            finally
            {
                EndHoldLift(ac, lift);
            }
        };
    }

    /// <summary>
    /// The body of <see cref="BuildApplyAction"/>'s action: the captured block folds once, a go-around and an altitude in it
    /// becoming one go-around as a typed transmission's block does, and the folded list is judged whole
    /// (<see cref="FiredBlockRefusal"/>) and then applied in order, so the judgement and the application see the same commands.
    /// </summary>
    private static CommandResult ApplyCapturedBlock(
        List<ParsedCommand> captured,
        DispatchContext ctx,
        CommandBlock block,
        AircraftState ac,
        bool firedFromQueue
    )
    {
        (List<ParsedCommand> commands, CommandResult? goAroundRefusal) = GoAroundAltitudeFold.FoldBlock(captured);
        if (goAroundRefusal is not null)
        {
            return goAroundRefusal;
        }

        if (FiredBlockRefusal(commands, ctx, block, ac, firedFromQueue) is { } refusal)
        {
            return refusal;
        }

        return ApplyCapturedCommands(commands, ctx, block, ac, firedFromQueue);
    }

    /// <summary>
    /// A parallel block is judged whole before any of it applies, as a typed transmission is (<see cref="DryRunValidate"/>):
    /// its commands run in order on a dry-run copy of the aircraft, and the first refusal there — a later command the
    /// then-current phase rejects (<see cref="SiblingGateRefusal"/>) or one whose own handler fails — refuses the block, so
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
        DispatchContext current = ctx with { TransmissionId = block.TransmissionId };
        var outcome = new CapturedBlockOutcome();
        IReadOnlyList<ParsedCommand>? keptBlock = ApproachDirectTo.KeepsApproach(ac, captured) ? captured : null;
        int driverIndex = FindPhaseGateDriverIndex(captured);
        int presentAltitudeFt = ApproachCommandHandler.PresentAltitudeRoundedToTravel(ac);

        for (int index = 0; index < captured.Count; index++)
        {
            ParsedCommand cmd = captured[index];
            if (HoldShortAheadOfRouteRefusal(captured, index, ac, block, phaseAtStart) is { } holdShortRefusal)
            {
                return holdShortRefusal;
            }

            var firedBlock = new FiredBlock(captured, keptBlock, block.SourceCommandText, index == driverIndex);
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

            // An APT that switched an airborne aircraft's layout: the rest of the block resolves names there.
            if (cmd is ChangeDestinationCommand)
            {
                current = AfterDestinationChange(new ParsedBlock(null, [cmd]), ac, current);
            }
        }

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

        /// <summary>Collects an applied command's message, readback, re-route, crossing unables and taxi readback.</summary>
        public void Observe(CommandResult result)
        {
            if (result.Message is not null)
            {
                _messages.Add(result.Message);
            }

            _readbacks.AddRange(result.PilotReadbacks);
            _reRouteAs ??= result.ReRouteAppliedAs;
            _crossingUnables.AddRange(result.CrossingUnables ?? []);
            _taxiReadback.Observe(result);
        }

        /// <summary>The block's one successful result from everything collected.</summary>
        public CommandResult Build(List<ParsedCommand> captured, AircraftState ac) =>
            new CommandResult(true, _messages.Count > 0 ? string.Join(", ", _messages) : null)
            {
                ReRouteAppliedAs = _reRouteAs,
                CrossingUnables = _crossingUnables,
            }.WithPilotReadbacks(_taxiReadback.Settle(_readbacks, captured, ac));
    }

    /// <summary>
    /// Whether <paramref name="cmd"/> replaces the whole ATC speed assignment, so once it applies it stamps its transmission
    /// on the speed (<see cref="ControlTargets.AssignedSpeedTransmissionId"/>) and a via or approach clearance of that
    /// transmission or an earlier one finds the speed restated with it (7110.65 5-7-1.c) and leaves it standing: a speed or Mach, "maintain
    /// maximum forward speed", or "reduce to final approach speed". A crossing speed (a CFIX or constrained direct-to carrying
    /// one, or "DVIA SPD n FIX") restates only its own fix's restriction, which the fix's speed stamp keeps, so the
    /// clearance still cancels the speed assigned before it (7110.65 5-7-1.c, d).
    /// </summary>
    private static bool AssignsSpeed(ParsedCommand cmd) =>
        cmd
            is SpeedCommand
                or ForceSpeedCommand
                or ForceFinalApproachSpeedCommand
                or MachCommand
                or SpeedMaxCommand
                or ReduceToFinalApproachSpeedCommand;

    /// <summary>
    /// Runs an approach clearance (<paramref name="clear"/>), which cancels any speed assigned before it
    /// (7110.65 5-7-1.d; AIM 4-4-12.g), and puts that speed back when it was accepted in the clearance's transmission or a
    /// later one (<see cref="NavigationCommandHandler.SpeedStandsUnderClearance"/>; 7110.65 5-7-1.c, "maintain 180 until the
    /// final approach fix, cleared ILS") or the clearance is refused. A clearance that applies leaves no crossing restriction able to revert
    /// to an earlier speed past its fix
    /// (<see cref="NavigationCommandHandler.DropSpeedReverts"/>) and gives each fix whose crossing speed an earlier
    /// transmission set its published speed back, whether or not a speed is restated with it
    /// (<see cref="NavigationCommandHandler.RestorePublishedSpeedsOfEarlierCrossings"/>); a pending approach does so when it is
    /// cleared. When its cancel stands a crossing speed of its own transmission stays in force
    /// (<see cref="NavigationCommandHandler.KeepTransmissionCrossingSpeed"/>).
    /// </summary>
    private static CommandResult ApplyApproachClearance(AircraftState aircraft, DispatchContext ctx, Func<CommandResult> clear)
    {
        var before = FlightCommandHandler.AssignedSpeedState.Capture(aircraft);
        bool speedStands = NavigationCommandHandler.SpeedStandsUnderClearance(aircraft, ctx.TransmissionId);
        CommandResult result = clear();
        if (!result.Success)
        {
            before.Restore(aircraft);
            return result;
        }

        NavigationCommandHandler.DropSpeedReverts(aircraft);
        NavigationCommandHandler.RestorePublishedSpeedsOfEarlierCrossings(aircraft, ctx.TransmissionId);
        if (speedStands)
        {
            before.Restore(aircraft);

            // The chain was navigated before the speed came back, and the fix's own speed was written then; read the fix again
            // so a crossing speed of the clearance's own transmission still stands at it (7110.65 5-7-1.c).
            if (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: false } nav)
            {
                nav.RefreshCurrentFix(BuildMinimalContext(aircraft, ActiveRunways.Empty));
            }
        }
        else
        {
            NavigationCommandHandler.KeepTransmissionCrossingSpeed(aircraft, NavigationCommandHandler.EffectiveRoute(aircraft), ctx.TransmissionId);
        }

        return result;
    }

    /// <summary>
    /// A vector or direct's <paramref name="result"/>, having ended the published speed floor when it applied
    /// (<see cref="FlightCommandHandler.EndPublishedSpeedFloor"/>); a refused one leaves it.
    /// </summary>
    private static CommandResult EndingPublishedSpeedFloor(CommandResult result, AircraftState aircraft)
    {
        if (result.Success)
        {
            FlightCommandHandler.EndPublishedSpeedFloor(aircraft);
        }

        return result;
    }

    private static CommandResult WithRejectedCommand(CommandResult result, ParsedCommand command)
    {
        if (result.Success || result.RejectedCommandType is not null || command is UnsupportedCommand)
        {
            return result;
        }

        if (result.NoDispatcherArm)
        {
            return result;
        }

        return result with
        {
            RejectedCommandType = CommandDescriber.ToCanonicalType(command),
        };
    }

    /// <summary>
    /// Warns and levels off when an aircraft is vectored off a procedure (SID/STAR)
    /// without an altitude assignment in the same block. Handles two cases:
    /// 1. Procedure fully cleared (heading/DCT off-procedure without altitude)
    /// 2. Procedure preserved but its published altitudes no longer in force (DCT on-procedure without altitude/DVIA/CVIA)
    /// </summary>
    private static void CheckVectoringWarning(AircraftState aircraft, List<ParsedCommand> commands, bool hadProcedure, bool hadProcedureAltitudes)
    {
        if (!hadProcedure)
        {
            return;
        }

        // PTAC always assigns an altitude (explicit or PA), so it counts as an altitude assignment here
        // An OC keeps the assigned altitude (an OC that ends a climb via with no vector assigns the via's top), so with one
        // in force it vectors nothing off a procedure altitude
        bool hasAltCmd =
            commands.Any(c =>
                c is ClimbMaintainCommand or DescendMaintainCommand or MaintainPresentAltitudeCommand or PositionTurnAltitudeClearanceCommand
            ) || (commands.Any(c => c is ProceedOnCourseCommand) && (aircraft.Targets.AssignedAltitude is not null));
        bool procedureCleared = aircraft.Procedure.ActiveSidId is null && aircraft.Procedure.ActiveStarId is null;

        // Only a lateral command (a heading or a direct) vectors the aircraft: a CFIX that writes an altitude does not
        bool hasHeadingCmd = commands.Any(c =>
            c
                is FlyHeadingCommand
                    or TurnLeftCommand
                    or TurnRightCommand
                    or LeftTurnCommand
                    or RightTurnCommand
                    or FlyPresentHeadingCommand
                    or DirectToCommand
                    or ForceDirectToCommand
                    or ConstrainedForceDirectToCommand
                    or TurnLeftDirectToCommand
                    or TurnRightDirectToCommand
                    or ProceedOnCourseCommand
        );

        if (procedureCleared)
        {
            if (hasHeadingCmd && !hasAltCmd)
            {
                aircraft.PendingWarnings.Add("Vectored off procedure without an altitude assignment");
                FlightCommandHandler.LevelOff(aircraft);
            }

            return;
        }

        // Procedure preserved (DCT to on-procedure fix) but the published altitudes that were in force no longer are
        // A JARR re-routes onto the procedure and ends a via clearance, so it counts as a lateral command here
        bool hasLateralCmd = hasHeadingCmd || commands.Any(c => c is JoinStarCommand);
        if (hasLateralCmd && hadProcedureAltitudes && !AltitudeRestrictionInForce.ProcedureAltitudesInForce(aircraft))
        {
            bool hasViaCmd = commands.Any(c => c is ClimbViaCommand or DescendViaCommand or DescendViaExceptSpeedCommand);
            if (!hasAltCmd && !hasViaCmd)
            {
                aircraft.PendingWarnings.Add("Vectored off procedure without an altitude assignment");
                FlightCommandHandler.LevelOff(aircraft);
            }
        }
    }

    private static BlockTrigger? ConvertCondition(BlockCondition? condition, AircraftState aircraft, DispatchContext ctx)
    {
        return condition switch
        {
            LevelCondition lv => new BlockTrigger { Type = BlockTriggerType.ReachAltitude, Altitude = lv.Altitude },
            AtFixCondition { Radial: { } radial, Distance: { } dist } at => ConvertFrdCondition(at, radial, dist),
            AtFixCondition { Radial: { } radial } at => new BlockTrigger
            {
                Type = BlockTriggerType.InterceptRadial,
                FixName = at.FixName,
                FixLat = at.Lat,
                FixLon = at.Lon,
                TrueRadial = NavigationCommandHandler.RadialToTrue(at.FixName, at.Lat, at.Lon, radial),
                IssuedRadial = radial,
            },
            AtFixCondition at => new BlockTrigger
            {
                Type = BlockTriggerType.ReachFix,
                FixName = at.FixName,
                FixLat = at.Lat,
                FixLon = at.Lon,
            },
            AtGroundEntityCondition ge => ConvertGroundEntityCondition(ge, aircraft, ctx),
            GiveWayCondition gw => new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = gw.TargetCallsign },
            DistanceFinalCondition df => new BlockTrigger { Type = BlockTriggerType.DistanceFinal, DistanceFinalNm = df.DistanceNm },
            OnHandoffCondition => new BlockTrigger { Type = BlockTriggerType.OnHandoff },
            OnHoldShortCondition => new BlockTrigger { Type = BlockTriggerType.EnteringHoldingAfterExit },
            OnTheGoCondition => new BlockTrigger { Type = BlockTriggerType.AfterCycleTerminator },
            AtDepartureTurnGateCondition => new BlockTrigger { Type = BlockTriggerType.AfterDepartureTurnGate },
            _ => null,
        };
    }

    private static BlockTrigger? ConvertGroundEntityCondition(AtGroundEntityCondition ge, AircraftState aircraft, DispatchContext ctx)
    {
        AirportGroundLayout? layout = aircraft.Ground.Layout ?? ctx.GroundLayout;
        if (layout is null)
        {
            return null;
        }

        switch (ge.Kind)
        {
            case GroundEntityKind.Spot:
            {
                GroundNode? node = layout.FindSpotNodeByName(ge.Token) ?? layout.FindSpotByName(ge.Token);
                if (node is null)
                {
                    return null;
                }
                return new BlockTrigger
                {
                    Type = BlockTriggerType.AtGroundEntity,
                    GroundKind = ge.Kind,
                    GroundNodeId = node.Id,
                    FixLat = node.Position.Lat,
                    FixLon = node.Position.Lon,
                    GroundEntityToken = ge.Token,
                };
            }
            case GroundEntityKind.Parking:
            {
                GroundNode? node = layout.FindParkingByName(ge.Token);
                if (node is null)
                {
                    return null;
                }
                return new BlockTrigger
                {
                    Type = BlockTriggerType.AtGroundEntity,
                    GroundKind = ge.Kind,
                    GroundNodeId = node.Id,
                    FixLat = node.Position.Lat,
                    FixLon = node.Position.Lon,
                    GroundEntityToken = ge.Token,
                };
            }
            case GroundEntityKind.Intersection:
            {
                if (ge.SecondTaxiway is null)
                {
                    return null;
                }
                GroundNode? node = layout.FindIntersectionNode(ge.Token, ge.SecondTaxiway, aircraft.Position);
                if (node is null)
                {
                    return null;
                }
                return new BlockTrigger
                {
                    Type = BlockTriggerType.AtGroundEntity,
                    GroundKind = ge.Kind,
                    GroundNodeId = node.Id,
                    FixLat = node.Position.Lat,
                    FixLon = node.Position.Lon,
                    GroundTaxiwayName = ge.Token,
                    GroundEntityToken = $"{ge.Token}/{ge.SecondTaxiway}",
                };
            }
            case GroundEntityKind.Taxiway:
            {
                if (layout.GetNodesOnTaxiway(ge.Token).Count == 0)
                {
                    return null;
                }
                return new BlockTrigger
                {
                    Type = BlockTriggerType.AtGroundEntity,
                    GroundKind = ge.Kind,
                    GroundTaxiwayName = ge.Token,
                    GroundEntityToken = ge.Token,
                };
            }
            default:
                return null;
        }
    }

    private static BlockTrigger ConvertFrdCondition(AtFixCondition at, int radial, int dist)
    {
        TrueHeading trueBearing = NavigationCommandHandler.RadialToTrueBearing(at.FixName, at.Lat, at.Lon, radial);
        (double targetLat, double targetLon) = GeoMath.ProjectPointRaw(at.Lat, at.Lon, trueBearing.Degrees, dist);
        return new BlockTrigger
        {
            Type = BlockTriggerType.ReachFrdPoint,
            FixName = at.FixName,
            FixLat = at.Lat,
            FixLon = at.Lon,
            TrueRadial = NavigationCommandHandler.ToWholeTrueRadial(trueBearing),
            IssuedRadial = radial,
            DistanceNm = dist,
            TargetLat = targetLat,
            TargetLon = targetLon,
        };
    }

    private static string FormatAtLabel(AtFixCondition at)
    {
        if (at.Radial is { } radial && at.Distance is { } dist)
        {
            return $"{at.FixName} R{radial:D3} D{dist:D3}";
        }

        if (at.Radial is { } r)
        {
            return $"{at.FixName} R{r:D3}";
        }

        return at.FixName;
    }

    private static string FormatGroundLabel(AtGroundEntityCondition ge) =>
        ge.Kind switch
        {
            GroundEntityKind.Taxiway => $"taxi {ge.Token}",
            GroundEntityKind.Spot => $"spot {ge.Token}",
            GroundEntityKind.Parking => $"parking {ge.Token}",
            GroundEntityKind.Intersection => $"intersection {ge.Token}/{ge.SecondTaxiway}",
            _ => ge.Token,
        };

    private static CommandResult TryAirborneFollow(AircraftState aircraft, FollowCommand follow, DispatchContext ctx)
    {
        if (aircraft.IsOnGround)
        {
            return new CommandResult(false, "FOLLOW requires the aircraft to be airborne");
        }

        if (follow.Force && (ForcedFollowRefusal(ctx) is { } forcedRefusal))
        {
            return forcedRefusal;
        }

        // RTIS gate: a pilot cannot follow traffic they haven't visually acquired.
        // Matches CVA FOLLOW behavior — controllers can force this with RTISF (or FOLLOWF), which folds the
        // traffic-in-sight report into the clearance.
        if (!follow.Force && !aircraft.Approach.HasReportedTrafficInSight)
        {
            return OperatorGuidanceRefusal("Traffic not in sight — issue RTIS first");
        }

        // Message mirrors the "Unable, no traffic specified" wording used by RTIS.
        string? target = ResolveFollowTarget(aircraft, follow);
        if (string.IsNullOrEmpty(target))
        {
            return new CommandResult(false, "Unable, say traffic callsign");
        }

        AircraftState? leadAircraft = ctx.FindAircraft?.Invoke(target);
        CommandResult result = SuperLeadRefusal(leadAircraft, target) ?? RouteFollow(aircraft, leadAircraft, target, ctx);

        // Only an accepted FOLLOWF marks the traffic in sight: a refused one (a departing, ground, behind-in-sequence
        // or super lead) leaves the follower's traffic-in-sight state exactly as the command found it, pending RTIS
        // observation included.
        if (follow.Force && result.Success)
        {
            MarkForcedFollowInSight(aircraft, follow);
        }
        return result;
    }

    /// <summary>
    /// Forced FOLLOW (FOLLOWF): the RPO folds the RTISF into the follow clearance so traffic-in-sight need not be
    /// reported first. RPO-only, like RTISF — a solo student must acquire the traffic with RTIS before following.
    /// The refusal, or null when the command may proceed.
    /// </summary>
    private static CommandResult? ForcedFollowRefusal(DispatchContext ctx) =>
        ctx.RefusesRpoOnly ? OperatorGuidanceRefusal("FOLLOWF is RPO-only; use RTIS/RTISF in solo training") : null;

    /// <summary>
    /// The traffic a FOLLOW names: its explicit callsign always wins; a bare FOLLOWF then folds in the still-pending RTIS
    /// look-for-traffic (<see cref="PendingTrafficCallsign"/>); a bare FOLLOW defaults to the most recently reported
    /// traffic. Null or empty when none is available.
    /// </summary>
    private static string? ResolveFollowTarget(AircraftState aircraft, FollowCommand follow) =>
        follow.TargetCallsign ?? (follow.Force ? PendingTrafficCallsign(aircraft) : null) ?? aircraft.Approach.LastReportedTrafficCallsign;

    /// <summary>
    /// The traffic of the still-pending RTIS look-for-traffic observation, upper-cased: that traffic lives only in
    /// PendingObservations, since LastReportedTrafficCallsign isn't set until acquisition succeeds. Null when none is pending.
    /// </summary>
    private static string? PendingTrafficCallsign(AircraftState aircraft) =>
        aircraft.PendingObservations.OfType<TrafficAcquisitionObservation>().FirstOrDefault()?.TargetCallsign.ToUpperInvariant();

    /// <summary>
    /// Records the accepted FOLLOWF: the traffic is in sight and is the last reported traffic. A pending RTIS
    /// observation for it is consumed — FOLLOWF supersedes that look-for-traffic.
    /// </summary>
    private static void MarkForcedFollowInSight(AircraftState aircraft, FollowCommand follow)
    {
        aircraft.Approach.HasReportedTrafficInSight = true;
        if (!string.IsNullOrWhiteSpace(follow.TargetCallsign))
        {
            aircraft.Approach.LastReportedTrafficCallsign = follow.TargetCallsign.ToUpperInvariant();
            return;
        }

        if (PendingTrafficCallsign(aircraft) is { } pending)
        {
            aircraft.Approach.LastReportedTrafficCallsign = pending;
            aircraft.PendingObservations.RemoveAll(o => o is TrafficAcquisitionObservation);
        }
    }

    /// <summary>
    /// Visual separation — and therefore FOLLOW — is not authorized behind a super (7110.65 §7-2-1;
    /// AIM §5-5-11.2.5). The refusal when the lead resolves to a super, otherwise null.
    /// </summary>
    private static CommandResult? SuperLeadRefusal(AircraftState? lead, string target)
    {
        bool isSuper =
            (lead is not null)
            && (
                WakeTurbulenceData.WakeClassForType(lead.AircraftType, AircraftCategorization.Categorize(lead.AircraftType))
                == WakeTurbulenceData.WakeClass.Super
            );
        return isSuper ? new CommandResult(false, $"Unable, visual separation not authorized behind super {target}") : null;
    }

    /// <summary>
    /// Route an accepted FOLLOW by where the follower is and what the lead is doing: the refusals and the routes that answer
    /// without an install (<see cref="FollowRefusalOrRoute"/>), then the same-runway retarget on a pattern leg, and otherwise
    /// the install (<see cref="InstallFollow"/>).
    /// </summary>
    private static CommandResult RouteFollow(AircraftState aircraft, AircraftState? leadAircraft, string target, DispatchContext ctx)
    {
        Phase? current = aircraft.Phases?.CurrentPhase;
        if (FollowRefusalOrRoute(aircraft, current, leadAircraft, target, ctx) is { } routed)
        {
            return routed;
        }

        // A follower on a pattern leg to the SAME runway the lead is using that passes every refusal
        // keeps its phases and only takes the new target — AirborneFollowHelper handles spacing on
        // every pattern leg. Rebuilding through VfrFollowPhase here would route the follower back through
        // PatternEntry for the same runway it's already flying — wasteful and confusing.
        //
        // When the lead is landing a DIFFERENT runway, in-trail sequencing against the
        // follower's own pattern is meaningless — fall through to the VfrFollowPhase install
        // below, whose auto-join (TryJoinLeadPattern / TryJoinLeadFinal) re-sequences the
        // follower onto the lead's runway with proper in-trail spacing and intercept gates.
        // A climb that counts as the upwind (a re-entering go-around, a closed-traffic climb) is kept the same way.
        if (IsSequencedLeg(aircraft, current) && !IsLeadOnDifferentRunway(aircraft, leadAircraft))
        {
            return RetargetFollowOnPatternLeg(aircraft, current, target);
        }

        return InstallFollow(aircraft, leadAircraft, current, target, ctx);
    }

    /// <summary>
    /// The FOLLOW refusals and the routes that answer without an install, in order: the departing-lead refusal
    /// (<see cref="DepartingLeadRefusal"/>), the IFR follower's own missed-approach refusal
    /// (<see cref="MissedApproachFollowerRefusal"/>, whoever the lead is), the going-around refusal
    /// (<see cref="LeadGoingAroundRefusal"/>), the runwayless-lead guards on a pattern leg or climb
    /// (<see cref="TryRouteRunwaylessLead"/>), the routing of a follower with no pattern leg (<see cref="RouteOffPatternFollow"/>),
    /// the cross-runway refusals (<see cref="CrossRunwayRefusal"/>), the sequence refusal (<see cref="FollowSequenceRefusal"/>)
    /// and the kept approach (<see cref="KeepApproachFollow"/>). Null when none answers.
    /// </summary>
    private static CommandResult? FollowRefusalOrRoute(
        AircraftState aircraft,
        Phase? current,
        AircraftState? lead,
        string target,
        DispatchContext ctx
    ) =>
        DepartingLeadRefusal(lead, target)
        ?? MissedApproachFollowerRefusal(aircraft, current)
        ?? LeadGoingAroundRefusal(aircraft, current, lead, target)
        ?? TryRouteRunwaylessLead(aircraft, lead, target, ctx)
        ?? RouteOffPatternFollow(aircraft, current, lead, target, ctx)
        ?? CrossRunwayRefusal(aircraft, current, lead, target, ctx)
        ?? FollowSequenceRefusal(aircraft, lead, current, target)
        ?? KeepApproachFollow(aircraft, current, lead, target);

    /// <summary>
    /// The cross-runway refusals for a lead landing another runway: from an instrument approach
    /// (<see cref="ApproachCrossRunwayRefusal"/>) and from base or final (<see cref="CrossRunwayFromLegRefusal"/>). Null when
    /// neither applies.
    /// </summary>
    private static CommandResult? CrossRunwayRefusal(
        AircraftState aircraft,
        Phase? current,
        AircraftState? lead,
        string target,
        DispatchContext ctx
    ) => ApproachCrossRunwayRefusal(aircraft, current, lead, target, ctx) ?? CrossRunwayFromLegRefusal(aircraft, current, lead, target);

    /// <summary>
    /// Keep the approach: a follower on an instrument approach before final (<see cref="IsOnInstrumentApproach"/>) told to
    /// follow a lead that passed every refusal and lands its runway, or has no runway (inside the cone), stays on the approach
    /// it was cleared for (<see cref="IsKeptApproachLead"/>). An IFR follow is pilot-applied visual separation and never leaves
    /// that approach, and it is not a visual approach (7110.65 §7-2-1.a.2, §7-4-3; AIM §5-5-12.a.1). Only the lead is
    /// recorded: the phase list, the landing clearance, the turn and speed overrides, the altitude and speed targets and the
    /// traffic-in-sight report all stay as they are. Null for any other follower or lead (a lead landing another runway
    /// re-sequences through <see cref="InstallFollow"/>).
    /// </summary>
    private static CommandResult? KeepApproachFollow(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        if (!IsKeptApproachLead(aircraft, current, lead))
        {
            return null;
        }

        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// True when a follower on an instrument approach before final (<see cref="IsOnInstrumentApproach"/>) keeps that approach
    /// to follow <paramref name="lead"/>: the lead lands its runway or has none (<see cref="IsSameRunwayOrRunwaylessLead"/>).
    /// </summary>
    private static bool IsKeptApproachLead(AircraftState aircraft, Phase? current, AircraftState? lead) =>
        IsOnInstrumentApproach(current) && (lead is not null) && IsSameRunwayOrRunwaylessLead(aircraft, lead);

    /// <summary>
    /// True when <paramref name="lead"/> has no assigned runway, or lands <paramref name="aircraft"/>'s assigned runway
    /// (<see cref="IsSameRunwayLead"/>). False when the follower has no runway to compare a runway-bearing lead with.
    /// </summary>
    private static bool IsSameRunwayOrRunwaylessLead(AircraftState aircraft, AircraftState lead) =>
        (lead.Phases?.AssignedRunway is null) || ((aircraft.Phases?.AssignedRunway is { } runway) && IsSameRunwayLead(lead, runway));

    /// <summary>
    /// The cross-runway refusal for a follower on an instrument approach told to follow a lead landing a different
    /// runway at the same airport: FOLLOW sequences arrivals onto one runway (7110.65 §7-4-3.c.2), and in-trail has no
    /// meaning on the parallel. An IFR follower — filed as such (<see cref="AircraftFlightPlan.HasFlightPlan"/> and not
    /// VFR), so its approach is not a practice one — is refused wherever it is, the controller vectoring the
    /// re-sequence. A VFR follower (or one with no flight plan) is refused only inside the final approach fix
    /// (<see cref="FinalApproachFix.IsInside"/>); outside it the follow falls through and re-sequences the follower onto
    /// the lead's runway as before. Null when the follower is not on an approach, either aircraft has no assigned
    /// runway, the runways match, or a non-IFR follower is outside the FAF.
    /// </summary>
    private static CommandResult? ApproachCrossRunwayRefusal(
        AircraftState aircraft,
        Phase? current,
        AircraftState? lead,
        string target,
        DispatchContext ctx
    )
    {
        if (
            !IsOnInstrumentApproach(current)
            || (aircraft.Phases?.AssignedRunway is not { } followerRunway)
            || (lead?.Phases?.AssignedRunway is not { } leadRunway)
            || AirborneFollowHelper.IsSameRunway(followerRunway, leadRunway)
        )
        {
            return null;
        }

        if (AirborneFollowHelper.IsIfrFollower(aircraft) || FinalApproachFix.IsInside(aircraft, followerRunway, ctx.GroundLayout))
        {
            return new CommandResult(
                false,
                $"Unable, on approach for runway {followerRunway.Designator}, {target} is landing runway {leadRunway.Designator}, request vectors"
            );
        }

        return null;
    }

    /// <summary>
    /// A cross-runway re-sequence needs room to maneuver. From base or final the follower is already low and close in, and
    /// swinging it onto a (typically closely spaced) parallel from there flies a low crossing of the original runway's final
    /// approach course: AIM §4-3-3 FIG 4-3-3 note 7 (do not continue on a track that penetrates the parallel runway's final)
    /// and §4-3-5 (no unexpected pattern maneuvers). The refusal from base or final; the controller re-sequences explicitly
    /// (ERB/ELB), vectors, or sends it around. Null otherwise: re-sequencing from upwind, crosswind, downwind or an entry is
    /// fine.
    /// </summary>
    private static CommandResult? CrossRunwayFromLegRefusal(AircraftState aircraft, Phase? current, AircraftState? lead, string target) =>
        ((current is BasePhase or FinalApproachPhase) && IsLeadOnDifferentRunway(aircraft, lead))
            ? FollowFromLegRefusal(current is BasePhase, aircraft.Phases!.AssignedRunway!, target)
            : null;

    /// <summary>
    /// The departing-lead refusal, the first check on an airborne FOLLOW, from any follower: a lead departing (see
    /// <see cref="IsDepartingLead"/>) any runway or airport is not in the landing sequence (7110.65 §3-8-1 sequences arrivals
    /// behind arrivals). Null when the lead is not departing.
    /// </summary>
    private static CommandResult? DepartingLeadRefusal(AircraftState? lead, string target) =>
        ((lead is not null) && IsDepartingLead(lead)) ? new CommandResult(false, $"Unable, {target} is departing, request vectors") : null;

    /// <summary>
    /// The sequence refusal for an airborne FOLLOW, run after the departing-lead, runwayless-lead and cross-runway guards and
    /// before the same-runway retarget or the install (so a refusal leaves the phase list, its clearance and the follow
    /// untouched): a lead landing the follower's runway that is behind it in sequence (<see cref="IsLeadBehindInSequence"/>),
    /// from upwind, crosswind, downwind, base, final, an instrument approach or a climb that counts as the upwind
    /// (<see cref="ClimbPosition"/>). Following it would take a 360 or other major maneuver (AIM §4-3-5), and the pilot says it
    /// cannot accept the follow (AIM §5-5-12.a.2). A follower on a pattern entry (a crossing-runway transition's climb and upwind
    /// included) is not refused. Null when that does not apply.
    /// </summary>
    private static CommandResult? FollowSequenceRefusal(AircraftState aircraft, AircraftState? lead, Phase? current, string target)
    {
        string? position = SequenceRefusalPosition(aircraft, current);
        if ((lead is null) || (position is null) || (aircraft.Phases?.AssignedRunway is not { } runway))
        {
            return null;
        }

        if (!IsSameRunwayLead(lead, runway) || !IsLeadBehindInSequence(aircraft, lead, current))
        {
            return null;
        }

        return NotAheadOnLegRefusal(position, runway, target);
    }

    /// <summary>The refusal of a lead that is not ahead of a follower at <paramref name="position"/> for <paramref name="runway"/>.</summary>
    private static CommandResult NotAheadOnLegRefusal(string position, RunwayInfo runway, string target) =>
        new(false, $"Unable, on {position} for runway {runway.Designator}, {target} is not ahead of us, request vectors");

    /// <summary>
    /// True when <paramref name="current"/> is a climb FOLLOW keeps in place, setting only the lead: a go-around that re-enters
    /// the pattern, or an airborne closed-traffic takeoff climb off its pattern runway or a close parallel of it at the same
    /// airport (<see cref="AirborneFollowHelper.IsClosedTrafficClimb"/>), each counting as the circuit's upwind
    /// (AIM §4-3-2.c.2); or an airborne closed-traffic climb off a runway crossing its pattern runway at the same airport
    /// (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>), which counts as a pattern entry.
    /// </summary>
    private static bool IsClimbLeg(AircraftState aircraft, Phase? current) =>
        (current is GoAroundPhase { ReenterPattern: true })
        || (
            (current is TakeoffPhase)
            && (AirborneFollowHelper.IsClosedTrafficClimb(aircraft) || AirborneFollowHelper.IsCrossingTransitionClimb(aircraft))
        );

    /// <summary>
    /// True when the follower flies a leg of the landing sequence FOLLOW keeps in place: a pattern leg
    /// (<see cref="IsPatternLeg"/>) or a climb that counts as the upwind (<see cref="IsClimbLeg"/>).
    /// </summary>
    private static bool IsSequencedLeg(AircraftState aircraft, Phase? current) => IsPatternLeg(current) || IsClimbLeg(aircraft, current);

    /// <summary>
    /// The follower's position as a refusal from a climb names it (<see cref="IsClimbLeg"/>, <see cref="ClimbPositionName"/>).
    /// Null for any other phase.
    /// </summary>
    private static string? ClimbPosition(AircraftState aircraft, Phase? current)
    {
        if (!IsClimbLeg(aircraft, current))
        {
            return null;
        }

        return ClimbPositionName(aircraft, current);
    }

    /// <summary>The position an entrant's refusal names: a pattern entry, crossing or teardrop, or a crossing-runway transition.</summary>
    private const string PatternEntryPosition = "pattern entry";

    /// <summary>
    /// The name of a climb FOLLOW keeps (<see cref="IsClimbLeg"/>): "the go-around"; <see cref="PatternEntryPosition"/> for a
    /// crossing-runway transition (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>); else "upwind".
    /// </summary>
    private static string ClimbPositionName(AircraftState aircraft, Phase? climb)
    {
        if (climb is GoAroundPhase)
        {
            return "the go-around";
        }

        return AirborneFollowHelper.IsCrossingTransitionClimb(aircraft) ? PatternEntryPosition : "upwind";
    }

    /// <summary>True when <paramref name="lead"/> lands <paramref name="runway"/> (<see cref="AirborneFollowHelper.IsSameRunway"/>).</summary>
    private static bool IsSameRunwayLead(AircraftState lead, RunwayInfo runway) =>
        (lead.Phases?.AssignedRunway is { } leadRunway) && AirborneFollowHelper.IsSameRunway(runway, leadRunway);

    /// <summary>
    /// True when a lead landing <paramref name="follower"/>'s runway is behind it in the landing sequence, by the lead's leg
    /// (<see cref="AirborneFollowHelper.PatternLegIndex"/>):
    /// <list type="bullet">
    /// <item>no leg in the sequence (a missed approach, a hold): not ahead;</item>
    /// <item>a pattern entry: from an instrument approach, by remaining path to the threshold, the entrant's measured through
    /// its entry route (the running follow's test, <see cref="AirborneFollowHelper.IsLeadPatternFlowBehind"/>), since a
    /// follower 8–10 nm out can fall in behind an entrant close to its join; from base or final, a straight-in entrant
    /// (<see cref="AirborneFollowHelper.IsStraightInEntry"/>) by the same path test, since it joins the same final
    /// (AIM §4-3-3 NOTE 1), and any other entrant behind (getting behind a 45° entrant from there would take a 360,
    /// AIM §4-3-5); from a downwind, behind once the follower is past the point where the entrant joins that downwind by more
    /// than the tolerance (<see cref="AirborneFollowHelper.IsFollowerPastEntrantJoin"/>), else accepted; and accepted from
    /// upwind or crosswind, since the entrant may join the downwind ahead and falling in behind it is the follow's job;</item>
    /// <item>any other leg: the same test the running follow uses (<see cref="AirborneFollowHelper.IsLeadPatternFlowBehind"/>),
    /// by remaining path to the threshold from base, final or an approach, by leg order from the outbound legs, and by
    /// position on a shared leg.</item>
    /// </list>
    /// A follower in a climb that counts as the upwind (<see cref="IsClimbLeg"/>) is ordered as the upwind
    /// (<see cref="IsLeadBehindUpwindFollower"/>).
    /// </summary>
    private static bool IsLeadBehindInSequence(AircraftState follower, AircraftState lead, Phase? current)
    {
        if (IsClimbLeg(follower, current))
        {
            return IsLeadBehindUpwindFollower(follower, lead);
        }

        return AirborneFollowHelper.PatternLegIndex(lead) switch
        {
            null => true,
            AirborneFollowHelper.EntryLegIndex => IsEntryLeadBehind(follower, lead, current),
            _ => AirborneFollowHelper.IsLeadPatternFlowBehind(follower, lead),
        };
    }

    /// <summary>
    /// <see cref="IsLeadBehindInSequence"/> for a lead on a pattern entry: by path where <see cref="IsEntryLeadMeasuredByPath"/>
    /// says so; from a downwind, behind only once the follower is past the point where the entrant joins that downwind
    /// (<see cref="AirborneFollowHelper.IsFollowerPastEntrantJoin"/>); accepted from upwind or crosswind; refused otherwise.
    /// </summary>
    private static bool IsEntryLeadBehind(AircraftState follower, AircraftState lead, Phase? current)
    {
        if (IsEntryLeadMeasuredByPath(lead, current))
        {
            return AirborneFollowHelper.IsLeadPatternFlowBehind(follower, lead);
        }

        return (current is DownwindPhase)
            ? AirborneFollowHelper.IsFollowerPastEntrantJoin(follower, lead)
            : (current is not (UpwindPhase or CrosswindPhase));
    }

    /// <summary>
    /// True when a lead on a pattern entry is ordered by remaining path to the threshold rather than refused by leg: from an
    /// instrument approach, and from base or final when the lead is a straight-in entrant
    /// (<see cref="AirborneFollowHelper.IsStraightInEntry"/>), which joins the final the follower lands on (AIM §4-3-3 NOTE 1).
    /// The running follow orders the same pair the same way (<c>AirborneFollowHelper.IsLeadAheadAcrossLegs</c>).
    /// </summary>
    private static bool IsEntryLeadMeasuredByPath(AircraftState lead, Phase? current) =>
        IsOnInstrumentApproach(current) || ((current is BasePhase or FinalApproachPhase) && AirborneFollowHelper.IsStraightInEntry(lead));

    /// <summary>
    /// True when a lead landing the follower's runway is behind a follower counted as on the upwind (leg 1), as the running
    /// follow orders them (<see cref="AirborneFollowHelper.IsLeadPatternFlowBehindOnUpwind"/>): a lead with no leg in the
    /// sequence is behind; a lead on a pattern entry is accepted, as from the outbound legs (AIM FIG 4-3-3), and stays
    /// flow-behind until it joins; a lead on a later leg is ahead; and on the shared upwind the order is by position.
    /// </summary>
    private static bool IsLeadBehindUpwindFollower(AircraftState follower, AircraftState lead) =>
        AirborneFollowHelper.PatternLegIndex(lead) switch
        {
            null => true,
            AirborneFollowHelper.EntryLegIndex => false,
            _ => AirborneFollowHelper.IsLeadPatternFlowBehindOnUpwind(follower, lead),
        };

    /// <summary>
    /// The follower's position as its sequence refusal names it: the pattern leg (lower-case) for upwind, crosswind,
    /// downwind, base and final, "approach" on an instrument approach, and a climb FOLLOW keeps as <see cref="ClimbPosition"/>
    /// names it. Null on any other phase, a pattern entry included — and so for a crossing-runway transition's climb or upwind
    /// (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>), which is one.
    /// </summary>
    private static string? SequenceRefusalPosition(AircraftState aircraft, Phase? phase) =>
        AirborneFollowHelper.IsCrossingTransitionClimb(aircraft)
            ? null
            : phase switch
            {
                UpwindPhase => "upwind",
                CrosswindPhase => "crosswind",
                DownwindPhase => "downwind",
                BasePhase => "base",
                FinalApproachPhase => "final",
                _ when IsOnInstrumentApproach(phase) => "approach",
                _ => ClimbPosition(aircraft, phase),
            };

    /// <summary>
    /// The follower's position as the runwayless-lead lead-ahead cone refusal names it: the pattern leg (lower-case) for
    /// upwind, crosswind, downwind and base, <see cref="PatternEntryPosition"/> for a pattern-entry phase (entry, crossing,
    /// teardrop) and for a crossing-runway transition's upwind (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>).
    /// Null on any other phase. Unlike <see cref="SequenceRefusalPosition"/>, a pattern entry names a position here: that
    /// refusal is for a same-runway lead and accepts an entry follower, while the cone is for a lead with no runway to
    /// sequence against, from which a follower on its own entry can still be told to look for traffic ahead.
    /// </summary>
    private static string? ConeRefusalPosition(AircraftState aircraft, Phase? phase) =>
        phase switch
        {
            PatternEntryPhase or MidfieldCrossingPhase or TeardropReentryPhase => PatternEntryPosition,
            UpwindPhase when AirborneFollowHelper.IsCrossingTransitionClimb(aircraft) => PatternEntryPosition,
            UpwindPhase => "upwind",
            CrosswindPhase => "crosswind",
            DownwindPhase => "downwind",
            BasePhase => "base",
            _ => null,
        };

    /// <summary>
    /// True when <paramref name="lead"/> counts as ahead of a follower on a pattern leg (<see cref="ConeRefusalPosition"/>):
    /// within ±60° of the follower's own track (<see cref="AirborneFollowHelper.IsLeadAheadOfTrack"/>), or — from upwind
    /// or crosswind, whose next turn is onto the downwind — inside the downwind box
    /// (<see cref="IsLeadInDownwindBox"/>), a lead the follower falls in behind by flying its own circuit, with no
    /// unexpected maneuver (AIM §4-3-5). Every other pattern leg keeps the track test alone.
    /// </summary>
    private static bool IsLeadAheadOnPatternLeg(AircraftState aircraft, AircraftState lead, Phase? current, RunwayInfo runway) =>
        AirborneFollowHelper.IsLeadAheadOfTrack(aircraft, lead)
        || (
            (current is UpwindPhase or CrosswindPhase)
            && (PhaseWaypoints(aircraft, current) is { } waypoints)
            && IsLeadInDownwindBox(lead, waypoints, runway)
        );

    /// <summary>
    /// The circuit waypoints the downwind box of <paramref name="aircraft"/> on <paramref name="phase"/> is measured on: a
    /// crossing-runway transition's queued crossing (<see cref="AirborneFollowHelper.CrossingTransitionWaypoints"/>, the
    /// pattern runway's circuit), else those the phase carries; null when it carries none.
    /// </summary>
    private static PatternWaypoints? PhaseWaypoints(AircraftState aircraft, Phase? phase) =>
        AirborneFollowHelper.CrossingTransitionWaypoints(aircraft.Phases)
        ?? phase switch
        {
            UpwindPhase upwind => upwind.Waypoints,
            CrosswindPhase crosswind => crosswind.Waypoints,
            _ => null,
        };

    /// <summary>How far past the base turn a lead still on the downwind line counts as ahead — a judgement figure
    /// (AIM §4-3-3 / §4-3-5), not a published value.</summary>
    private const double DownwindBoxExtensionNm = 3.0;

    /// <summary>Fraction of the downwind offset below which a lead is inside the follower's circuit rather than on the
    /// downwind line — a judgement figure (AIM §4-3-3 / §4-3-5), not a published value.</summary>
    private const double DownwindBoxInnerFraction = 0.5;

    /// <summary>How far outside the downwind line a lead still counts as on it — a judgement figure (AIM §4-3-3 / §4-3-5),
    /// not a published value.</summary>
    private const double DownwindBoxOuterMarginNm = 1.5;

    /// <summary>
    /// True when <paramref name="lead"/> is inside the follower's downwind box, measured from the follower's circuit
    /// waypoints: between <see cref="DownwindBoxInnerFraction"/> of the downwind offset and that offset plus
    /// <see cref="DownwindBoxOuterMarginNm"/> from the extended runway centerline on the circuit side (a lead nearer the
    /// centerline is traffic between the follower and the runway, not on the downwind line), no further back than the
    /// downwind turn point (the crosswind turn point moved out to the downwind line, where the follower's first turn puts
    /// it) and no further along than the base turn plus <see cref="DownwindBoxExtensionNm"/>, tracking within ±90° of the
    /// downwind heading so it is flying the circuit rather than against it. A lead there is one the follower joins behind
    /// by flying its own circuit, with no unexpected maneuver (AIM §4-3-5).
    /// </summary>
    private static bool IsLeadInDownwindBox(AircraftState lead, PatternWaypoints waypoints, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var downwindTurn = new LatLon(waypoints.DownwindStartLat, waypoints.DownwindStartLon);
        double s = GeoMath.AlongTrackDistanceNm(lead.Position, downwindTurn, waypoints.DownwindHeading);
        double baseTurnS = GeoMath.AlongTrackDistanceNm(
            new LatLon(waypoints.BaseTurnLat, waypoints.BaseTurnLon),
            downwindTurn,
            waypoints.DownwindHeading
        );
        double d = GeoMath.SignedCrossTrackDistanceNm(lead.Position, threshold, runway.TrueHeading);
        if (waypoints.Direction == PatternDirection.Left)
        {
            d = -d;
        }

        return (s >= 0.0)
            && (s <= baseTurnS + DownwindBoxExtensionNm)
            && (d >= (waypoints.PatternSizeNm * DownwindBoxInnerFraction))
            && (d <= (waypoints.PatternSizeNm + DownwindBoxOuterMarginNm))
            && (waypoints.DownwindHeading.AbsAngleTo(lead.TrueTrack) <= 90.0);
    }

    /// <summary>
    /// True when <paramref name="phase"/> flies an instrument approach before its final: a course intercept, an approach's
    /// fixes, a procedure turn or the approach's hold-in-lieu of one (<see cref="AirborneFollowHelper.IsOnApproachBeforeFinal"/>).
    /// </summary>
    private static bool IsOnInstrumentApproach(Phase? phase) => AirborneFollowHelper.IsOnApproachBeforeFinal(phase);

    /// <summary>
    /// True when <paramref name="lead"/> is departing: airborne with a runway, in <see cref="TakeoffPhase"/>,
    /// <see cref="InitialClimbPhase"/> or <see cref="DepartureProcedurePhase"/>, and not climbing out in closed traffic at its
    /// own airport: off its pattern runway or a close parallel of it (<see cref="AirborneFollowHelper.IsClosedTrafficClimb"/>,
    /// which counts as the circuit's upwind), or off a runway crossing it (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>,
    /// a pattern entry). A closed-traffic climb toward a pattern runway at another airport is departing.
    /// </summary>
    private static bool IsDepartingLead(AircraftState lead) =>
        !lead.IsOnGround
        && (lead.Phases?.AssignedRunway is not null)
        && (lead.Phases.CurrentPhase is TakeoffPhase or InitialClimbPhase or DepartureProcedurePhase)
        && !AirborneFollowHelper.IsClosedTrafficClimb(lead)
        && !AirborneFollowHelper.IsCrossingTransitionClimb(lead);

    /// <summary>
    /// Same-runway FOLLOW on a pattern leg: set the target in place and clear any prior EXT (extended leg) on
    /// Upwind/Crosswind/Downwind — FOLLOW supersedes the controller's hold-and-call-the-next-leg instruction
    /// since the pilot now has explicit traffic to sequence behind. A climb that counts as the upwind is retargeted the same
    /// way, and its pending pursuit of an earlier runwayless lead is disarmed.
    /// </summary>
    private static CommandResult RetargetFollowOnPatternLeg(AircraftState aircraft, Phase? current, string target)
    {
        // The lead now flies a runway, so the climb it is set on sequences in-trail rather than pursuing it after the
        // hand-over: disarm any pursuit left pending for the earlier runwayless lead.
        DisarmPendingPursuit(current);
        switch (current)
        {
            case UpwindPhase uw when uw.IsExtended:
                uw.IsExtended = false;
                break;
            case CrosswindPhase cw when cw.IsExtended:
                cw.IsExtended = false;
                break;
            case DownwindPhase dw when dw.IsExtended:
                dw.IsExtended = false;
                break;
        }
        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>Disarm the pursuit a climb holds off for a lead with no runway (<see cref="IPendingPursuitClimb"/>).</summary>
    private static void DisarmPendingPursuit(Phase? climb)
    {
        if (climb is IPendingPursuitClimb pending)
        {
            pending.PursuesRunwaylessLeadAfterClimb = false;
        }
    }

    /// <summary>
    /// Install the follow for a follower not retargeted in place: the pattern entry behind a lead established toward a
    /// runway (<see cref="TryFollowIntoLeadPattern"/>), otherwise free pursuit — retargeting a
    /// <see cref="VfrFollowPhase"/> already flying, or installing a fresh one.
    /// </summary>
    private static CommandResult InstallFollow(
        AircraftState aircraft,
        AircraftState? leadAircraft,
        Phase? current,
        string target,
        DispatchContext ctx
    )
    {
        // The departure leg a pursuit installed here owes, read before the teardown discards the climb it is read from: a
        // follower on its upwind, or climbing out of the pattern with no circuit to read (a go-around flown as the published
        // missed), holds it before it steers at this lead.
        FollowClimbOutGate? climbOutGate = VfrFollowPhase.ClimbOutGateFor(aircraft, ctx.GroundLayout);

        if (TearDownUnkeptChainForFollow(aircraft, current, leadAircraft))
        {
            current = null;
        }

        if (
            (leadAircraft is { IsOnGround: false } establishedLead)
            && IsEstablishedTowardRunway(establishedLead)
            && (TryFollowIntoLeadPattern(aircraft, establishedLead, target, ctx) is { } joined)
        )
        {
            return joined;
        }

        // If the follower is already in VfrFollowPhase, retarget in place. Reached only for
        // free-flight leads — a lead established toward a runway re-sequences via the
        // pattern install above. A pursuit whose circuit compares leads (one that left its
        // circuit from base, or one turning out) has been answered earlier by PursuitNewLeadRoute.
        // A pursuit with a circuit cannot follow a lead landing another runway, exactly as
        // PursuitNewLeadRoute refuses one: the per-tick check would end it on the next tick.
        if (current is VfrFollowPhase vfp)
        {
            if (PursuitCrossRunwayRetargetRefusal(aircraft, leadAircraft, target) is { } refused)
            {
                return refused;
            }

            vfp.UpdateTarget(target);
            aircraft.Approach.FollowingCallsign = target;
            return Ok($"Follow {target}");
        }

        InstallVfrFollowPhase(aircraft, target, patternReturn: null, climbOutGate);
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// The refusal for retargeting a running pursuit that keeps a circuit onto a lead landing another runway
    /// (<see cref="AirborneFollowHelper.FollowerOwnRunway"/> against the lead's assigned runway): the per-tick check would end
    /// the follow on its next tick. Null when the pursuit has no runway of its own or the lead lands the same one, where the
    /// retarget stands.
    /// </summary>
    private static CommandResult? PursuitCrossRunwayRetargetRefusal(AircraftState aircraft, AircraftState? lead, string target)
    {
        if (
            (AirborneFollowHelper.FollowerOwnRunway(aircraft) is not { } ownRunway)
            || (lead?.Phases?.AssignedRunway is not { } leadRunway)
            || AirborneFollowHelper.IsSameRunway(ownRunway, leadRunway)
        )
        {
            return null;
        }

        return new CommandResult(false, LandingOtherRunwayRefusal(target, leadRunway));
    }

    /// <summary>The pilot's refusal to follow a lead landing another runway (<see cref="PursuitNewLeadRoute"/>).</summary>
    private static string LandingOtherRunwayRefusal(string target, RunwayInfo leadRunway) =>
        $"Unable, {target} is landing runway {leadRunway.Designator}, request vectors";

    /// <summary>
    /// Tear down the chain of a follower whose phase FOLLOW does not keep, before the install builds a new one; true when it
    /// was torn down. An approach that is not kept, or a VFR follower's own published missed approach, goes as a phase-clearing
    /// command would take it (<see cref="ClearApproachForFollow"/>): the landing clearance goes with it when the lead lands
    /// another runway, and is never carried off a missed approach. A go-around or takeoff climb that reaches the install (a
    /// lead landing another runway, a missed-approach lead flying no circuit, a closed-traffic climb toward another airport's runway) is cleared
    /// whole (<see cref="ClearPhaseChain"/>), with a warning that FOLLOW cancelled it.
    /// </summary>
    private static bool TearDownUnkeptChainForFollow(AircraftState aircraft, Phase? current, AircraftState? lead)
    {
        if (IsOnInstrumentApproach(current) || AirborneFollowHelper.IsOnMissedApproach(current))
        {
            ClearApproachForFollow(aircraft, current, lead);
            return true;
        }

        if (current is GoAroundPhase or TakeoffPhase)
        {
            ClearPhaseChain(aircraft, "FOLLOW");
            return true;
        }

        return false;
    }

    /// <summary>
    /// Tear down an approach FOLLOW does not keep (<see cref="KeepApproachFollow"/>), or a VFR follower's own missed approach.
    /// The missed approach carries no landing clearance onward (the go-around used it up) and its warning names none. A VFR
    /// follower re-sequenced onto a lead landing another runway loses its landing clearance (7110.65 §3-10-5.a/c) and the
    /// warning names it (<see cref="ClearPhaseChainDroppingClearance"/>); a clearance with no cleared runway id counts as one
    /// for the assigned runway. Otherwise the clearance is kept (<see cref="ClearPhaseChainKeepingClearance"/>).
    /// </summary>
    private static void ClearApproachForFollow(AircraftState aircraft, Phase? current, AircraftState? lead)
    {
        if (AirborneFollowHelper.IsOnMissedApproach(current))
        {
            string clearedSummary = ReplacePhaseChain(aircraft, new PhaseList());
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} {clearedSummary} cancelled by FOLLOW");
            return;
        }

        if (IsLeadOnDifferentRunway(aircraft, lead) && (HeldLandingClearanceRunway(aircraft) is { } oldRunway))
        {
            ClearPhaseChainDroppingClearance(aircraft, oldRunway);
            return;
        }

        ClearPhaseChainKeepingClearance(aircraft, "FOLLOW");
    }

    /// <summary>
    /// The runway a held landing clearance is for: the cleared runway id, else the assigned runway. Null with no landing
    /// clearance, or when neither names a runway.
    /// </summary>
    private static string? HeldLandingClearanceRunway(AircraftState aircraft) =>
        aircraft.Phases is { LandingClearance: not null } phases ? (phases.ClearedRunwayId ?? phases.AssignedRunway?.Designator) : null;

    /// <summary>
    /// Pattern-aware install (issue #352): when the lead is established toward a known
    /// runway (entry, pattern leg, final, landing), FOLLOW is a runway-sequencing
    /// instruction — the correct maneuver is to fly that runway's pattern behind the
    /// lead (continue the downwind, extend, turn base behind), which free pursuit cannot
    /// express: ComputeFreePursuitHeading immediately parallels the lead's track, and
    /// from a downwind-shaped geometry that is an about-face onto a parallel offset
    /// track. Build the pattern entry to the lead's runway instead — on the runway's
    /// established circuit side (ChooseFollowJoinDirection), with the published
    /// midfield-crossing entry when the follower is on the wrong side — and let the
    /// Downwind/AirborneFollowHelper sequencing holds do the spacing. Free pursuit
    /// remains for genuinely free-flight leads (no runway to sequence onto).
    /// For a lead landing a DIFFERENT runway this models an implied runway change:
    /// 7110.65 §3-8-1's codified phraseology for traffic on another runway is a
    /// traffic advisory ("TRAFFIC ... LANDING RUNWAY (number)"), not FOLLOW — the
    /// re-sequence is a deliberate trainer affordance (the controller's intent is the
    /// lead's runway), kept per maintainer decision.
    /// Null when the follower should pursue instead: it can join the lead's final directly, or the entry could
    /// not be built.
    /// </summary>
    private static CommandResult? TryFollowIntoLeadPattern(AircraftState aircraft, AircraftState establishedLead, string target, DispatchContext ctx)
    {
        RunwayInfo leadRunway = establishedLead.Phases!.AssignedRunway!;

        // Exception: the lead is on final and the follower is already positioned to join
        // that final directly — inbound at a workable angle, near the approach course,
        // with no parallel runway's final in between. There the in-trail join
        // (VfrFollowPhase → TryJoinLeadFinal) is the right shape; a full downwind
        // circuit would loop an aircraft that is effectively number two on the approach.
        bool leadOnFinal = establishedLead.Phases.EffectivePhase is FinalApproachPhase or LandingPhase;
        if (leadOnFinal && CanJoinLeadFinalDirectly(aircraft, leadRunway))
        {
            return null;
        }

        PatternDirection joinDirection = ChooseFollowJoinDirection(aircraft, establishedLead.Phases.TrafficDirection, leadRunway);
        CommandResult entryResult = EnterPatternForFollow(
            aircraft,
            new EnterPatternRequest
            {
                RequestedDirection = joinDirection,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = leadRunway.Designator,
                FinalDistanceNm = null,
                ActiveRunways = ctx.ActiveRunways,
                WarnRunwayCrossing = true,
                GroundLayout = ctx.GroundLayout,
            }
        );
        if (entryResult.Success)
        {
            aircraft.Approach.FollowingCallsign = target;
            return Ok($"Follow {target}");
        }

        // The entry could not be built (no airport context / runway lookup failure) —
        // fall through to the free-pursuit install rather than dropping the follow.
        // Invariant this relies on: with (Downwind, finalDistanceNm: null) every
        // TryEnterPattern reject path returns BEFORE mutating the phase chain, so
        // the caller's `current` is still valid. The reject paths that DO
        // leave AssignedRunway repointed without a rebuilt chain are all gated on
        // Final/Base entries, which this call site never requests.
        return null;
    }

    /// <summary>
    /// FOLLOW from a pattern leg when the lead has no current runway:
    /// <list type="bullet">
    /// <item>lead queued to enter the pattern for a different runway — from base or final, refuse (the
    /// same low, close-in re-sequence the cross-runway refusal covers); from any other leg, build a
    /// pattern entry to the queued runway, as the cross-runway re-sequence does;</item>
    /// <item>otherwise (nothing queued, or an entry for the follower's own runway) — trail the lead in free
    /// pursuit with a pattern return to the follower's circuit; from final, refuse (nothing to trail onto
    /// that close in); from every other pattern leg (entry, crossing, teardrop, upwind, crosswind,
    /// downwind, base), only when the lead is ahead within ±60° of the follower's track, or — from upwind
    /// or crosswind — inside the downwind box (see <see cref="IsLeadAheadOnPatternLeg"/>), refused as
    /// <see cref="ConeRefusalPosition"/> names the leg.</item>
    /// </list>
    /// </summary>
    private static CommandResult TryFollowFromPatternLeg(
        AircraftState aircraft,
        AircraftState lead,
        string target,
        RunwayInfo followerRunway,
        DispatchContext ctx
    )
    {
        Phase? current = aircraft.Phases?.CurrentPhase;

        if (QueuedEntryForOtherRunway(lead, followerRunway) is { } queued)
        {
            if (current is BasePhase or FinalApproachPhase)
            {
                return FollowFromLegRefusal(current is BasePhase, followerRunway, target);
            }

            // The queued entry's own side wins; the lead's phase direction is left over from an earlier circuit
            // and only decides an entry that names no side (EF).
            return FollowOntoQueuedRunway(aircraft, target, queued.RunwayId, queued.Direction ?? lead.Phases?.TrafficDirection, ctx);
        }

        if (current is FinalApproachPhase)
        {
            return FollowFromLegRefusal(onBase: false, followerRunway, target);
        }

        if ((ConeRefusalPosition(aircraft, current) is { } position) && !IsLeadAheadOnPatternLeg(aircraft, lead, current, followerRunway))
        {
            return new CommandResult(
                false,
                $"Unable, on {position} for runway {followerRunway.Designator}, {target} is not ahead of us, request vectors"
            );
        }

        InstallVfrFollowPhase(
            aircraft,
            target,
            VfrFollowPhase.BuildFollowPatternReturn(aircraft, followerRunway, ctx.GroundLayout),
            VfrFollowPhase.ClimbOutGateFor(aircraft, ctx.GroundLayout)
        );
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// The pattern entry <paramref name="lead"/> has queued (<see cref="PatternCommandHandler.QueuedPatternEntry"/>) when it
    /// names a runway other than <paramref name="followerRunway"/>; null when nothing is queued or the entry is for that runway.
    /// </summary>
    private static (string RunwayId, PatternDirection? Direction)? QueuedEntryForOtherRunway(AircraftState lead, RunwayInfo followerRunway)
    {
        string ownRunwayId = RunwayIdentifier.NormalizeDesignator(followerRunway.Designator);
        return
            (PatternCommandHandler.QueuedPatternEntry(lead) is { } queued)
            && !string.Equals(queued.RunwayId, ownRunwayId, StringComparison.OrdinalIgnoreCase)
            ? queued
            : null;
    }

    /// <summary>
    /// The refusal for a FOLLOW the follower cannot fly from its base or final (the re-sequence would be a low,
    /// close-in maneuver): reason first, then the request, per the pilot-phraseology conventions.
    /// </summary>
    private static CommandResult FollowFromLegRefusal(bool onBase, RunwayInfo ownRunway, string target)
    {
        string leg = onBase ? "base" : "final";
        return new CommandResult(false, $"Unable, on {leg} for runway {ownRunway.Designator}, request vectors to follow {target}");
    }

    private static bool IsPatternLeg(Phase? phase) =>
        phase
            is PatternEntryPhase
                or MidfieldCrossingPhase
                or TeardropReentryPhase
                or UpwindPhase
                or CrosswindPhase
                or DownwindPhase
                or BasePhase
                or FinalApproachPhase;

    /// <summary>
    /// The lead guards for a FOLLOW issued on a pattern leg, run before the same-runway retarget:
    /// <list type="bullet">
    /// <item>a lead on the ground (parked, taxiing, holding short for another runway, whatever its assigned
    /// runway) is refused, unless it is rolling out on the follower's own runway;</item>
    /// <item>a lead bound for another airport is refused (<see cref="LeadBoundElsewhereRefusal"/>);</item>
    /// <item>a lead with no current runway (free flight, perhaps with a pattern entry queued behind a DCT) gives
    /// the in-place retarget nothing to sequence against, so it goes through <see cref="TryFollowFromPatternLeg"/>,
    /// where the ±60° lead-ahead cone applies on every pattern leg; from a climb that counts as the upwind
    /// (<see cref="IsClimbLeg"/>), through <see cref="ClimbRunwaylessLeadRoute"/>, which keeps the climb.</item>
    /// </list>
    /// Null when none applies (or the follower is not on a pattern leg or climb with a runway) and dispatch continues.
    /// </summary>
    private static CommandResult? TryRouteRunwaylessLead(AircraftState aircraft, AircraftState? lead, string target, DispatchContext ctx)
    {
        Phase? current = aircraft.Phases?.CurrentPhase;
        if (!IsSequencedLeg(aircraft, current) || (lead is null) || (aircraft.Phases?.AssignedRunway is not { } followerRunway))
        {
            return null;
        }

        if (lead.IsOnGround)
        {
            return IsRollingOutOnRunway(lead, followerRunway) ? null : GroundLeadRefusal(lead, target);
        }

        if (LeadBoundElsewhereRefusal(lead, followerRunway.AirportId, target) is { } elsewhere)
        {
            return elsewhere;
        }

        if (lead.Phases?.AssignedRunway is not null)
        {
            return null;
        }

        return IsClimbLeg(aircraft, current)
            ? ClimbRunwaylessLeadRoute(aircraft, lead, target, followerRunway, ctx)
            : TryFollowFromPatternLeg(aircraft, lead, target, followerRunway, ctx);
    }

    /// <summary>
    /// FOLLOW of a lead with no runway from a climb that counts as the upwind (<see cref="IsClimbLeg"/>), answering as the
    /// upwind it hands over to does (<see cref="TryFollowFromPatternLeg"/>): a lead queued to enter the pattern for another
    /// runway (<see cref="QueuedEntryForOtherRunway"/>) re-sequences the follower onto that runway
    /// (<see cref="FollowOntoQueuedRunway"/>); any other lead is accepted when it is ahead
    /// (<see cref="IsRunwaylessLeadAheadOfClimb"/>), keeping the climb and setting only the lead and leaving the pursuit that
    /// starts at the hand-over pending (<see cref="ArmPendingPursuit"/>) — no pursuit from a few hundred feet — and otherwise
    /// refused as not ahead, as <see cref="ClimbPositionName"/> names the climb.
    /// </summary>
    private static CommandResult ClimbRunwaylessLeadRoute(
        AircraftState aircraft,
        AircraftState lead,
        string target,
        RunwayInfo runway,
        DispatchContext ctx
    )
    {
        if (QueuedEntryForOtherRunway(lead, runway) is { } queued)
        {
            return FollowOntoQueuedRunway(aircraft, target, queued.RunwayId, queued.Direction ?? lead.Phases?.TrafficDirection, ctx);
        }

        if (!IsRunwaylessLeadAheadOfClimb(aircraft, lead, runway, ctx))
        {
            return NotAheadOnLegRefusal(ClimbPositionName(aircraft, aircraft.Phases?.CurrentPhase), runway, target);
        }

        aircraft.Approach.FollowingCallsign = target;
        ArmPendingPursuit(aircraft.Phases?.CurrentPhase);
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// Leave the free pursuit this climb starts once it hands over to its circuit's upwind pending on it
    /// (<see cref="TakeoffPhase.PursuesRunwaylessLeadAfterClimb"/>): the lead has no runway to sequence onto, and no pursuit
    /// starts from a few hundred feet.
    /// </summary>
    private static void ArmPendingPursuit(Phase? climb)
    {
        if (climb is IPendingPursuitClimb pending)
        {
            pending.PursuesRunwaylessLeadAfterClimb = true;
        }
    }

    /// <summary>
    /// True when a runwayless lead is ahead of a climb that counts as the upwind: inside the ±60° cone of its track
    /// (<see cref="AirborneFollowHelper.IsLeadAheadOfTrack"/>), or — when the climb's traffic side is known — inside the
    /// downwind box of the circuit it climbs into (<see cref="ClimbCircuitWaypoints"/>, <see cref="IsLeadInDownwindBox"/>), the
    /// same test the upwind it hands over to applies (<see cref="IsLeadAheadOnPatternLeg"/>).
    /// </summary>
    private static bool IsRunwaylessLeadAheadOfClimb(AircraftState aircraft, AircraftState lead, RunwayInfo runway, DispatchContext ctx) =>
        AirborneFollowHelper.IsLeadAheadOfTrack(aircraft, lead)
        || ((ClimbCircuitWaypoints(aircraft, runway, ctx) is { } waypoints) && IsLeadInDownwindBox(lead, waypoints, runway));

    /// <summary>
    /// The circuit a climb that counts as the upwind joins: a closed-traffic climb's queued circuit; for a go-around, the
    /// circuit the auto-cycle will build on <paramref name="runway"/> on the side it will use (the persistent MLT/MRT side,
    /// else the phase list's), computed as MLT/MRT computes it (<see cref="PatternCommandHandler.ComputePatternWaypoints"/>).
    /// Null when the side is not known.
    /// </summary>
    private static PatternWaypoints? ClimbCircuitWaypoints(AircraftState aircraft, RunwayInfo runway, DispatchContext ctx)
    {
        if (aircraft.Phases?.CurrentPhase is TakeoffPhase)
        {
            return AirborneFollowHelper.FirstPatternWaypoints(aircraft.Phases);
        }

        return (aircraft.Pattern.TrafficDirection ?? aircraft.Phases?.TrafficDirection) is { } side
            ? PatternCommandHandler.ComputePatternWaypoints(aircraft, runway, side, ctx.GroundLayout, activeRunways: ctx.ActiveRunways)
            : null;
    }

    /// <summary>
    /// The refusal of a lead on the ground: "has landed" for a lead in its landing, touched down on a landing terminal
    /// (rollout, a touch-and-go's or stop-and-go's roll included) or leaving the runway on the <see cref="RunwayExitPhase"/>
    /// that follows a landing, since its sequence is complete (AIM §4-4-14.a.2 NOTE); "is on the ground" for any other ground
    /// lead (parked, taxiing, holding short, on a takeoff roll).
    /// </summary>
    private static CommandResult GroundLeadRefusal(AircraftState lead, string target) =>
        (lead.Phases?.CurrentPhase is LandingPhase or TouchAndGoPhase or StopAndGoPhase or HelicopterLandingPhase or RunwayExitPhase)
            ? new CommandResult(false, $"Unable, {target} has landed")
            : new CommandResult(false, $"Unable, {target} is on the ground");

    /// <summary>True when <paramref name="lead"/> is on the landing terminal of <paramref name="runway"/> itself.</summary>
    private static bool IsRollingOutOnRunway(AircraftState lead, RunwayInfo runway) =>
        (lead.Phases?.CurrentPhase is LandingPhase or TouchAndGoPhase or StopAndGoPhase)
        && (lead.Phases.AssignedRunway is { } leadRunway)
        && AirborneFollowHelper.IsSameRunway(leadRunway, runway);

    /// <summary>
    /// Route FOLLOW for a follower that is not on a pattern leg — an approach, a missed approach, a pursuit or an aircraft
    /// outside the pattern, after the IFR missed-approach refusal (<see cref="MissedApproachFollowerRefusal"/>): the ground and
    /// elsewhere refusals (<see cref="GroundOrElsewhereLeadRefusal"/>), the VFR re-sequence of a go-around that does not re-enter
    /// the pattern (<see cref="MissedGoAroundResequence"/>), then the re-FOLLOW of the lead already being followed
    /// (<see cref="SameLeadReFollow"/>), then a new lead during a pursuit that compares leads (<see cref="PursuitNewLeadRoute"/>),
    /// then the runwayless-lead cone (<see cref="RunwaylessLeadConeRefusal"/>). Null when none applies, or for a follower on a
    /// pattern leg or a climb that counts as the upwind.
    /// </summary>
    private static CommandResult? RouteOffPatternFollow(
        AircraftState aircraft,
        Phase? current,
        AircraftState? lead,
        string target,
        DispatchContext ctx
    ) =>
        IsSequencedLeg(aircraft, current)
            ? null
            : GroundOrElsewhereLeadRefusal(aircraft, current, lead, target)
                ?? MissedGoAroundResequence(aircraft, lead, target, ctx)
                ?? SameLeadReFollow(aircraft, current, lead, target)
                ?? PursuitNewLeadRoute(aircraft, current, lead, target)
                ?? RunwaylessLeadConeRefusal(aircraft, current, lead, target);

    /// <summary>
    /// A new lead chosen during a pursuit that compares leads on a circuit (<see cref="VfrFollowPhase.NewLeadCircuit"/>: a
    /// pursuit that left its circuit from base, or one turning out). A lead landing another runway is refused first; then a
    /// lead on a pattern entry other than a straight-in (<see cref="IsNonStraightInEntryLead"/>), or one whose remaining path
    /// (<see cref="AirborneFollowHelper.SequenceRemainingPathNm(AircraftState, RunwayInfo)"/>) is longer than the follower's
    /// shortest path to the threshold (<see cref="VfrFollowPhase.FollowerPathToThresholdNm"/>, no tolerance), is refused as
    /// not ahead. A lead ahead is followed in place: the pursuit keeps its pattern return and flies no downwind entry, and a
    /// turn-out under way ends. Null for any other follower, a runwayless lead (the cone, <see cref="RunwaylessLeadConeRefusal"/>)
    /// and a lead on the ground (<see cref="GroundOrElsewhereLeadRefusal"/> has already ruled on it). The lead already being
    /// followed never reaches here: <see cref="SameLeadReFollow"/> answers it first.
    /// </summary>
    private static CommandResult? PursuitNewLeadRoute(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        if (
            (current is not VfrFollowPhase pursuit)
            || (pursuit.NewLeadCircuit is not { } circuit)
            || (lead is not { IsOnGround: false, Phases.AssignedRunway: { } leadRunway })
        )
        {
            return null;
        }

        if (!AirborneFollowHelper.IsSameRunway(leadRunway, circuit.Runway))
        {
            return new CommandResult(false, LandingOtherRunwayRefusal(target, leadRunway));
        }

        if (!IsNewLeadAheadOfPursuit(aircraft, lead, circuit))
        {
            return NotAheadOfUsRefusal(target);
        }

        pursuit.UpdateTarget(target);
        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// True when <paramref name="lead"/> is ahead of a pursuit on <paramref name="circuit"/>: not on a pattern entry other than
    /// a straight-in, and its remaining path to the runway no longer than the follower's (an infinite path, a lead with no
    /// sequence leg, is behind).
    /// </summary>
    private static bool IsNewLeadAheadOfPursuit(AircraftState aircraft, AircraftState lead, FollowPatternReturn circuit) =>
        !IsNonStraightInEntryLead(lead)
        && (AirborneFollowHelper.SequenceRemainingPathNm(lead, circuit.Runway) <= VfrFollowPhase.FollowerPathToThresholdNm(aircraft, circuit));

    /// <summary>
    /// True when <paramref name="lead"/> is on a pattern entry (<see cref="AirborneFollowHelper.EntryLegIndex"/>) that does not
    /// join the final: getting behind it from base or final would need a 360 (AIM §4-3-5). A straight-in entrant
    /// (<see cref="AirborneFollowHelper.IsStraightInEntry"/>) converges on the same final and is measured by path instead
    /// (AIM §4-3-3 NOTE 1; 7110.65 §3-8-1).
    /// </summary>
    private static bool IsNonStraightInEntryLead(AircraftState lead) =>
        (AirborneFollowHelper.PatternLegIndex(lead) == AirborneFollowHelper.EntryLegIndex) && !AirborneFollowHelper.IsStraightInEntry(lead);

    /// <summary>
    /// The refusal for an IFR follower (<see cref="AirborneFollowHelper.IsIfrFollower"/>) flying its own missed approach
    /// (<see cref="IsOnOwnMissedApproach"/>): it flies the missed it was cleared for, not an approach, and its re-sequence is
    /// the controller's, by vectors (7110.65 §4-8-9.a, §4-8-11.e.1), whatever heading or altitude ATC gave the go-around. A VFR
    /// follower there is re-sequenced behind the lead (<see cref="MissedGoAroundResequence"/>, else the install,
    /// <see cref="InstallFollow"/>). Null otherwise.
    /// </summary>
    private static CommandResult? MissedApproachFollowerRefusal(AircraftState aircraft, Phase? current) =>
        (IsOnOwnMissedApproach(current) && AirborneFollowHelper.IsIfrFollower(aircraft))
            ? new CommandResult(false, "Unable, on the missed approach, request vectors")
            : null;

    /// <summary>
    /// True when <paramref name="current"/> flies the follower's own missed approach: a go-around that does not re-enter the
    /// pattern, or the published missed approach after it — its fixes or the hold they end in
    /// (<see cref="AirborneFollowHelper.IsOnMissedApproach"/>).
    /// </summary>
    private static bool IsOnOwnMissedApproach(Phase? current) =>
        (current is GoAroundPhase { ReenterPattern: false }) || AirborneFollowHelper.IsOnMissedApproach(current);

    /// <summary>
    /// The VFR follower on a go-around that does not re-enter the pattern (the IFR one is refused first by
    /// <see cref="MissedApproachFollowerRefusal"/>), told to follow a lead flying a circuit on its runway
    /// (<see cref="LeadCircuitSide"/>): re-sequenced with no landing clearance (7110.65 §4-8-11.e.2, §3-10-5) by converting the
    /// go-around in place to a pattern climb-out on the lead's side, the MLT/MRT path
    /// (<see cref="PatternCommandHandler.TryChangePatternDirection"/>), after which it counts as the upwind. The lead is first
    /// judged as from that upwind (<see cref="IsLeadBehindUpwindFollower"/>), so a lead behind is refused before anything is
    /// converted. Null for any other follower, or a lead flying no circuit on that runway (the install,
    /// <see cref="InstallFollow"/>, then clears the chain as before).
    /// </summary>
    private static CommandResult? MissedGoAroundResequence(AircraftState aircraft, AircraftState? lead, string target, DispatchContext ctx)
    {
        if (
            (aircraft.Phases is not { CurrentPhase: GoAroundPhase { ReenterPattern: false }, AssignedRunway: { } runway } phases)
            || AirborneFollowHelper.IsIfrFollower(aircraft)
            || (lead is null)
            || (LeadCircuitSide(lead, runway) is not { } side)
        )
        {
            return null;
        }

        if (IsLeadBehindUpwindFollower(aircraft, lead))
        {
            return NotAheadOnLegRefusal("the go-around", runway, target);
        }

        CommandResult converted = PatternCommandHandler.TryChangePatternDirection(
            aircraft,
            side,
            runwayId: null,
            altitudeOverride: null,
            activeRunways: ctx.ActiveRunways,
            ctx.GroundLayout
        );
        if (!converted.Success)
        {
            return converted;
        }

        phases.LandingClearance = null;
        phases.ClearedRunwayId = null;
        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// The side of the circuit <paramref name="lead"/> flies on <paramref name="runway"/>: the side of the first pattern leg in
    /// its phase list, else its phase list's traffic direction. Null when it lands another runway, or flies no circuit.
    /// </summary>
    private static PatternDirection? LeadCircuitSide(AircraftState lead, RunwayInfo runway) =>
        IsSameRunwayLead(lead, runway) ? (AirborneFollowHelper.FirstPatternWaypoints(lead.Phases)?.Direction ?? lead.Phases?.TrafficDirection) : null;

    /// <summary>
    /// The refusal for a lead that is going around, checked beside the departing-lead refusal: from a follower on an instrument
    /// approach before final (<see cref="IsOnInstrumentApproach"/>), any go-around, re-entering the pattern or not, or the
    /// published missed approach's fixes (<see cref="AirborneFollowHelper.IsGoingAround"/>), a repeat FOLLOW of that lead
    /// included; from a follower on a pattern leg or a climb that counts as the upwind (<see cref="IsSequencedLeg"/>), or on
    /// its own missed approach (<see cref="IsOnOwnMissedApproach"/>), a lead leaving the sequence
    /// (<see cref="IsLeavingSequence"/>), since a re-entering go-around keeps the upwind's place in it (AIM §4-4-14.a.2 NOTE,
    /// §5-5-12.a.1). Null otherwise.
    /// </summary>
    private static CommandResult? LeadGoingAroundRefusal(AircraftState aircraft, Phase? current, AircraftState? lead, string target) =>
        ((lead is not null) && IsLeadGoingAroundFor(aircraft, current, lead))
            ? new CommandResult(false, OutOfSequenceLeadRefusalText(lead, target))
            : null;

    /// <summary>
    /// The refusal text for a lead out of the landing sequence (<see cref="LeadGoingAroundRefusal"/>): a lead that has reached
    /// its published missed-approach hold has flown the missed approach and is holding, not going around
    /// (<see cref="HoldingPatternPhase.IsMissedApproachHold"/>); a go-around or the missed-approach fixes name the go-around.
    /// </summary>
    private static string OutOfSequenceLeadRefusalText(AircraftState lead, string target) =>
        lead.Phases?.EffectivePhase is HoldingPatternPhase { IsMissedApproachHold: true }
            ? $"Unable, {target} is holding, request vectors"
            : $"Unable, {target} is going around, request vectors";

    /// <summary>
    /// True when <paramref name="lead"/> counts as going around for a follower flying <paramref name="current"/>
    /// (<see cref="LeadGoingAroundRefusal"/>).
    /// </summary>
    private static bool IsLeadGoingAroundFor(AircraftState aircraft, Phase? current, AircraftState lead)
    {
        if (IsOnInstrumentApproach(current))
        {
            return AirborneFollowHelper.IsGoingAround(lead);
        }

        return (IsSequencedLeg(aircraft, current) || IsOnOwnMissedApproach(current)) && IsLeavingSequence(lead);
    }

    /// <summary>
    /// True when <paramref name="lead"/> is leaving the landing sequence: a go-around that does not re-enter the pattern, or the
    /// published missed approach — its fixes or the hold they end in (<see cref="AirborneFollowHelper.IsOnMissedApproach"/>).
    /// The refusal names a lead in that hold as holding (<see cref="OutOfSequenceLeadRefusalText"/>).
    /// </summary>
    private static bool IsLeavingSequence(AircraftState lead) => IsOnOwnMissedApproach(lead.Phases?.EffectivePhase);

    /// <summary>
    /// The ground and elsewhere lead guards for a follower that is not on a pattern leg: a lead on the ground is refused
    /// (unless the follower is pursuing and the lead is rolling out on the runway the pursuit returns to, whose follow the
    /// lead lifecycle ends the next tick), and so is a lead bound for another airport
    /// (<see cref="LeadBoundElsewhereRefusal"/>). There is no circuit here to sequence either into, and following traffic
    /// to another field is not a sequencing instruction (7110.65 §3-8-1).
    /// </summary>
    private static CommandResult? GroundOrElsewhereLeadRefusal(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        if (lead is null)
        {
            return null;
        }

        if (lead.IsOnGround)
        {
            // A lead rolling out on the runway a pursuit returns to is accepted (the lead lifecycle ends the follow on the
            // next tick). From an approach or outside the pattern every ground lead is refused: it is no longer traffic
            // to follow, and accepting it would keep the approach, or install a pursuit, only for the follow to end on the next tick.
            return ((PursuitRunway(aircraft, current) is { } runway) && IsRollingOutOnRunway(lead, runway)) ? null : GroundLeadRefusal(lead, target);
        }

        return LeadBoundElsewhereRefusal(lead, FollowerAirport(aircraft, current), target);
    }

    /// <summary>
    /// Re-FOLLOW of the lead already being followed, in a pursuit or on a kept approach: the pilot is doing what it was told,
    /// so it is acknowledged and nothing changes — a pursuit keeps its phase instance, path, pattern return and a turn-out
    /// under way, even when that lead is no longer inside the ±60° cone (it overtook, or the follower S-turned); an approach
    /// keeps its phases, clearance, traffic-in-sight report and speed and turn state, even when that lead has dropped behind,
    /// but only while the lead still lands its runway or has none (<see cref="IsKeptApproachLead"/>): once the lead lands
    /// another runway, the cross-runway rules run (<see cref="CrossRunwayRefusal"/>). Rebuilding a pursuit (a downwind entry
    /// to an established lead's runway) would discard all of that. Null for any other follower or lead.
    /// </summary>
    private static CommandResult? SameLeadReFollow(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        string? followed = current switch
        {
            VfrFollowPhase pursuit => pursuit.TargetCallsign,
            _ when IsKeptApproachLead(aircraft, current, lead) => aircraft.Approach.FollowingCallsign,
            _ => null,
        };
        if (!string.Equals(followed, target, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// The lead-ahead check for an approach or pursuit follower told to follow a lead with no assigned runway
    /// (<see cref="IsRunwaylessLeadAhead"/>): a lead behind cannot be followed without a 360 (AIM §4-3-5), so the pilot
    /// declines the follow (AIM §5-5-12.a.2). A lead with a runway is sequenced onto it instead (the pattern install).
    /// Null when the check does not apply or the lead is ahead.
    /// </summary>
    private static CommandResult? RunwaylessLeadConeRefusal(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        if ((lead is null) || (lead.Phases?.AssignedRunway is not null) || !IsConeFollower(current) || IsRunwaylessLeadAhead(aircraft, current, lead))
        {
            return null;
        }

        return (current is VfrFollowPhase) ? NotAheadOfUsRefusal(target) : ApproachNotAheadRefusal(aircraft, target);
    }

    /// <summary>
    /// True when a runwayless lead is ahead of a pursuit or approach follower: inside the ±60° cone of its track
    /// (<see cref="AirborneFollowHelper.IsLeadAheadOfTrack"/>, the predicate the pattern legs apply), or — for an approach
    /// follower with an assigned runway — closer to that runway's threshold in a straight line than the follower's
    /// remaining path to it (<see cref="AirborneFollowHelper.FollowerRemainingPathNm"/>, no tolerance). During a procedure
    /// turn or other course reversal on the approach, traffic ahead in sequence sits behind the follower's track.
    /// </summary>
    private static bool IsRunwaylessLeadAhead(AircraftState aircraft, Phase? current, AircraftState lead) =>
        AirborneFollowHelper.IsLeadAheadOfTrack(aircraft, lead)
        || (IsOnInstrumentApproach(current) && (aircraft.Phases?.AssignedRunway is { } runway) && IsLeadCloserToThreshold(aircraft, lead, runway));

    /// <summary>
    /// True when <paramref name="lead"/>'s straight-line distance to <paramref name="runway"/>'s threshold is shorter than
    /// <paramref name="follower"/>'s remaining path to it. False when the follower's path cannot be measured.
    /// </summary>
    private static bool IsLeadCloserToThreshold(AircraftState follower, AircraftState lead, RunwayInfo runway)
    {
        double followerPathNm = AirborneFollowHelper.FollowerRemainingPathNm(follower, runway);
        double leadDistanceNm = GeoMath.DistanceNm(lead.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));
        return double.IsFinite(followerPathNm) && (leadDistanceNm < followerPathNm);
    }

    /// <summary>True when <paramref name="phase"/> takes the runwayless-lead cone: an approach or a pursuit.</summary>
    private static bool IsConeFollower(Phase? phase) => (phase is VfrFollowPhase) || IsOnInstrumentApproach(phase);

    /// <summary>The pursuit follower's cone refusal, and an approach follower's with no runway to name.</summary>
    private static CommandResult NotAheadOfUsRefusal(string target) => new(false, $"Unable, {target} is not ahead of us, request vectors");

    /// <summary>
    /// The approach follower's cone refusal, naming the runway it is on approach for (<see cref="SequenceRefusalPosition"/>'s
    /// wording); with no assigned runway, the pursuit wording (<see cref="NotAheadOfUsRefusal"/>).
    /// </summary>
    private static CommandResult ApproachNotAheadRefusal(AircraftState aircraft, string target) =>
        aircraft.Phases?.AssignedRunway is { } runway
            ? new CommandResult(false, $"Unable, on approach for runway {runway.Designator}, {target} is not ahead of us, request vectors")
            : NotAheadOfUsRefusal(target);

    /// <summary>
    /// The runway a pursuit returns to, for the rolling-out exception: its return circuit
    /// (<see cref="VfrFollowPhase.PatternReturn"/>), else whatever runway its phase list carries. Null for any other
    /// follower: from an approach or outside the pattern every ground lead is refused.
    /// </summary>
    private static RunwayInfo? PursuitRunway(AircraftState aircraft, Phase? current) =>
        (current is VfrFollowPhase pursuit) ? (pursuit.PatternReturn?.Runway ?? aircraft.Phases?.AssignedRunway) : null;

    /// <summary>
    /// The airport the follower is actually working: a pursuit's return-circuit runway's airport
    /// (<see cref="PursuitRunway"/>), else its assigned runway's, else its filed destination. A practice approach or pattern
    /// is flown at the field the follower works, not the one it filed for. Null when none is known.
    /// </summary>
    private static string? FollowerAirport(AircraftState aircraft, Phase? current)
    {
        if ((PursuitRunway(aircraft, current) ?? aircraft.Phases?.AssignedRunway)?.AirportId is { Length: > 0 } runwayAirport)
        {
            return runwayAirport;
        }

        return string.IsNullOrEmpty(aircraft.FlightPlan.Destination) ? null : aircraft.FlightPlan.Destination;
    }

    /// <summary>
    /// The refusal for a lead flying at another airport than the follower's own: its runway's airport, or with
    /// no runway, its filed destination. A lead there cannot be sequenced
    /// behind at this field, whatever its runway designator (OAK and HWD both have 28L/28R). Null when the lead
    /// is at the follower's airport, or its airport, or the follower's, is unknown.
    /// </summary>
    private static CommandResult? LeadBoundElsewhereRefusal(AircraftState lead, string? followerAirport, string target)
    {
        // Only a runway or a filed destination says where the lead is bound; its spawn-time AirportId says where it
        // started, not where it is going, so with neither the airport is unknown and nothing is refused.
        string? leadAirport = lead.Phases?.AssignedRunway?.AirportId;
        if (string.IsNullOrEmpty(leadAirport))
        {
            leadAirport = lead.FlightPlan.Destination;
        }

        if (
            string.IsNullOrEmpty(leadAirport)
            || string.IsNullOrEmpty(followerAirport)
            || NavigationDatabase.AirportIdsMatch(leadAirport, followerAirport)
        )
        {
            return null;
        }

        return new CommandResult(false, $"Unable, {target} is inbound to {NavigationDatabase.NormalizeAirport(leadAirport)}, request vectors");
    }

    /// <summary>
    /// Re-sequence a follower onto the runway its runwayless lead is queued to enter: a downwind entry to that
    /// runway on <paramref name="preferredDirection"/> — the side the queued entry names (ERx right, ELx left);
    /// for an entry with no side (EF), the lead's circuit direction; then
    /// <see cref="ChooseFollowJoinDirection(AircraftState, PatternDirection?, RunwayInfo)"/>'s defaults.
    /// </summary>
    private static CommandResult FollowOntoQueuedRunway(
        AircraftState aircraft,
        string target,
        string queuedRunwayId,
        PatternDirection? preferredDirection,
        DispatchContext ctx
    )
    {
        string airportId = aircraft.Phases!.AssignedRunway!.AirportId;
        RunwayInfo? queuedRunway = NavigationDatabase.Instance.GetRunway(airportId, queuedRunwayId);
        if (queuedRunway is null)
        {
            return new CommandResult(false, $"Runway {RunwayIdentifier.ToDisplayDesignator(queuedRunwayId)} not found at {airportId}");
        }

        PatternDirection joinDirection = ChooseFollowJoinDirection(aircraft, preferredDirection, queuedRunway);
        CommandResult entryResult = EnterPatternForFollow(
            aircraft,
            new EnterPatternRequest
            {
                RequestedDirection = joinDirection,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = queuedRunway.Designator,
                FinalDistanceNm = null,
                ActiveRunways = ctx.ActiveRunways,
                WarnRunwayCrossing = true,
                GroundLayout = ctx.GroundLayout,
            }
        );
        if (!entryResult.Success)
        {
            return entryResult;
        }

        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// Replace the follower's phases with a fresh <see cref="VfrFollowPhase"/> pursuing <paramref name="target"/>.
    /// A new PhaseList (mirrors ApproachCommandHandler.TryClearedVisualApproach) so no stale phase index is
    /// inherited; the standing landing-family clearance and its runway are carried onto it, so a follower
    /// cleared before FOLLOW keeps its clearance through the pursuit, and the armed pattern state
    /// (<see cref="PhaseList.AssignedRunway"/>, <see cref="PhaseList.PatternRunway"/>,
    /// <see cref="PhaseList.TransitionPatternAltitude"/>) rides on too, so an option modifier's armed runway survives the
    /// install. Returns the installed phase.
    /// <paramref name="climbOutGate"/> is the departure leg the pursuit holds first when it starts on the upwind
    /// (<see cref="VfrFollowPhase.ClimbOutGateFor"/>), null for a pursuit that may steer at its lead at once.
    /// </summary>
    internal static VfrFollowPhase InstallVfrFollowPhase(
        AircraftState aircraft,
        string target,
        FollowPatternReturn? patternReturn,
        FollowClimbOutGate? climbOutGate
    )
    {
        // The standing clearance rides on, and so does the armed pattern state, read before the old list is cleared: the runway
        // being flown, a pattern runway an option modifier armed ahead of it (COPT MRT 28L on the 28R circuit) and the
        // altitude it deferred to that runway.
        PhaseList? previous = aircraft.Phases;
        var carried = new PhaseList
        {
            LandingClearance = previous?.LandingClearance,
            ClearedRunwayId = previous?.ClearedRunwayId,
            AssignedRunway = previous?.AssignedRunway,
            PatternRunway = previous?.PatternRunway,
            TransitionPatternAltitude = previous?.TransitionPatternAltitude,
        };

        // A restricted low approach (LA 600) keeps its altitude through the pursuit: the join rebuilds the terminal from the
        // clearance type alone, so the restriction rides on the pursuit phase.
        int? standingLowApproachAtOrAboveFt = previous
            ?.Phases.OfType<LowApproachPhase>()
            .FirstOrDefault(p => p.Status is PhaseStatus.Pending or PhaseStatus.Active)
            ?.AtOrAboveFt;
        // No route to the room's active runways: this handler is not given the dispatch context.
        previous?.Clear(BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout: null));

        var pursuit = new VfrFollowPhase(target, patternReturn)
        {
            ClimbOutGate = climbOutGate,
            LowApproachAtOrAboveFt = standingLowApproachAtOrAboveFt,
        };
        aircraft.Phases = carried;
        aircraft.Phases.Phases.Add(pursuit);
        // No route to the room's active runways: this handler is not given the dispatch context.
        aircraft.Phases.Start(BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout: null));
        aircraft.Approach.FollowingCallsign = target;
        return pursuit;
    }

    /// <summary>
    /// True when both the follower and the lead have a known runway — the follower's own
    /// (<see cref="AirborneFollowHelper.FollowerOwnRunway"/>: its pursuit's circuit, else its assigned runway) and the lead's
    /// assigned runway — and those runways differ. FOLLOW is an in-trail sequencing instruction, and in-trail only has
    /// meaning on a shared runway — a follower told to follow traffic landing the parallel
    /// must be re-sequenced onto that runway (the controller's intent) rather than left on
    /// its own pattern, where none of the spacing or leg-hold logic engages (all of it is
    /// gated on a matching runway). Returns false whenever either runway is unknown, so the
    /// cheap in-place retarget stays the default.
    /// </summary>
    private static bool IsLeadOnDifferentRunway(AircraftState follower, AircraftState? lead)
    {
        RunwayInfo? followerRunway = AirborneFollowHelper.FollowerOwnRunway(follower);
        RunwayInfo? leadRunway = lead?.Phases?.AssignedRunway;
        if ((followerRunway is null) || (leadRunway is null))
        {
            return false;
        }

        // The airport counts too: HWD 28R is not OAK 28R.
        return !AirborneFollowHelper.IsSameRunway(followerRunway, leadRunway);
    }

    /// <summary>
    /// True when the lead has an assigned runway and is on a phase that flows toward it —
    /// a pattern entry/leg, final, or the landing itself. A FOLLOW on such a lead is a
    /// sequencing instruction for that runway, so the follower joins its pattern rather
    /// than free-pursuing the lead's present track.
    /// </summary>
    private static bool IsEstablishedTowardRunway(AircraftState lead) =>
        (lead.Phases?.AssignedRunway is not null)
        && lead.Phases.EffectivePhase
            is PatternEntryPhase
                or MidfieldCrossingPhase
                or TeardropReentryPhase
                or UpwindPhase
                or CrosswindPhase
                or DownwindPhase
                or BasePhase
                or FinalApproachPhase
                or LandingPhase
                or TouchAndGoPhase;

    /// <summary>
    /// Maximum cross-track from the lead's final approach course at which a follower still
    /// counts as positioned for a direct in-trail final join (rather than a pattern join).
    /// Deliberately wider than <see cref="VfrFollowPhase.MaxFinalJoinCrossTrackNm"/> — the
    /// follower converges under free pursuit before the join gates commit the turn.
    /// </summary>
    private const double FollowDirectFinalJoinMaxCrossTrackNm = 2.5;

    /// <summary>
    /// Minimum distance up the final approach course for a direct in-trail join. Below it
    /// the follower is abeam the field (a downwind-shaped position, issue #352) — even if it
    /// is laterally near the extended centerline band, "beside the runway" is pattern
    /// territory, not approach-corridor territory.
    /// </summary>
    private const double FollowDirectFinalJoinMinAlongFinalNm = 1.5;

    /// <summary>
    /// True when the follower is positioned in <paramref name="runway"/>'s final approach
    /// corridor — genuinely out on the arrival side, laterally near the course (within a 45°
    /// cone), and not separated from it by a parallel runway's final. The test is position
    /// only: the instantaneous track is unreliable (the follower may be mid-turn when the
    /// FOLLOW arrives), and free pursuit turns a corridor-positioned follower into trail
    /// without a pattern-shaped maneuver.
    /// </summary>
    private static bool CanJoinLeadFinalDirectly(AircraftState follower, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double alongFinalNm = GeoMath.AlongTrackDistanceNm(follower.Position, threshold, runway.TrueHeading.ToReciprocal());
        double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(follower.Position, threshold, runway.TrueHeading));
        return (alongFinalNm >= FollowDirectFinalJoinMinAlongFinalNm)
            && (crossTrackNm <= FollowDirectFinalJoinMaxCrossTrackNm)
            && (crossTrackNm <= alongFinalNm)
            && !VfrFollowPhase.JoinCapturePathCrossesParallelFinal(follower.Position, runway);
    }

    /// <summary>
    /// Cross-track band around the extended centerline within which the follower has no
    /// meaningful "own side" for the last-resort side fallback.
    /// </summary>
    private const double FollowJoinSideEpsilonNm = 0.25;

    /// <summary>
    /// Pattern side for a follow-driven pattern join: <paramref name="leadDirection"/> first — the side the
    /// caller resolved (the lead's circuit direction, or for a lead queued to enter, the side its queued entry
    /// names, ERx right and ELx left, then for an entry with no side (EF) the lead's circuit direction); null
    /// when there is none. Then the runway's natural direction (parallel-runway inference — 28R with
    /// 28L present flies right traffic), then the side the follower happens to occupy,
    /// then the FAA default Left (AIM §4-3-3). The runway's established circuit must win:
    /// joining on whatever side the follower momentarily occupies can build an opposing
    /// circuit for the same runway, and on close parallels it descends a base leg across
    /// the neighboring runway's final approach course (AIM §4-3-3 FIG 4-3-3 note 7). A
    /// follower left on the wrong side for the chosen circuit takes the published
    /// midfield-crossing entry at pattern altitude (AIM §4-3-3.a.2) via
    /// <see cref="PatternCommandHandler.TryEnterPattern"/>'s wrong-side path — crossing
    /// the field at TPA is the maneuver the AIM prescribes for exactly this geometry.
    /// </summary>
    internal static PatternDirection ChooseFollowJoinDirection(AircraftState follower, PatternDirection? leadDirection, RunwayInfo runway)
    {
        if (leadDirection is { } direction)
        {
            return direction;
        }
        if (PatternGeometry.InferDefaultPatternDirection(runway) is { } naturalDirection)
        {
            return naturalDirection;
        }
        TrueHeading rightSideHeading = runway.TrueHeading + 90.0;
        double sideOffsetNm = GeoMath.AlongTrackDistanceNm(
            follower.Position,
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            rightSideHeading
        );
        if (sideOffsetNm > FollowJoinSideEpsilonNm)
        {
            return PatternDirection.Right;
        }
        if (sideOffsetNm < -FollowJoinSideEpsilonNm)
        {
            return PatternDirection.Left;
        }
        return PatternDirection.Left;
    }
}
