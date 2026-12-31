using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

public enum BlockTriggerType
{
    ReachAltitude,
    ReachFix,
    InterceptRadial,
    ReachFrdPoint,
    GiveWay,
    DistanceFinal,
    OnHandoff,
    AtGroundEntity,
    EnteringHoldingAfterExit,

    /// <summary>
    /// Fires once the aircraft has fully crossed a runway via
    /// <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/> — i.e. it has
    /// entered the phase at least once and is no longer in it. Used to defer
    /// blocks chained after <c>CROSS</c> (e.g. <c>CROSS; HOLD</c>) so they fire
    /// when the crossing is complete, not while still holding short of the
    /// runway or mid-crossing.
    /// </summary>
    AfterRunwayCrossing,

    /// <summary>
    /// Fires once the aircraft is climbing out after a cycle terminator — a
    /// <see cref="Yaat.Sim.Phases.Tower.TouchAndGoPhase"/>,
    /// <see cref="Yaat.Sim.Phases.Tower.StopAndGoPhase"/>,
    /// <see cref="Yaat.Sim.Phases.Tower.LowApproachPhase"/> or
    /// <see cref="Yaat.Sim.Phases.Tower.GoAroundPhase"/> — i.e. it has been in one of
    /// those phases at least once since the block was queued, is no longer in it, and is
    /// airborne. Backs the <c>OTG</c> condition prefix: <c>OTG MLT 28L</c> changes the
    /// pattern on the climb-out, never on approach and never on the runway.
    /// </summary>
    AfterCycleTerminator,

    /// <summary>
    /// Fires once the departure turn gate passes: the aircraft's <see cref="Yaat.Sim.Phases.Tower.InitialClimbPhase"/>
    /// reports <see cref="Yaat.Sim.Phases.Tower.InitialClimbPhase.TurnGateReached"/> (400 ft above the field IFR; past the
    /// departure end and pattern altitude less 300 ft VFR); behind a pattern-exit departure (<c>CTO MRC</c>), which flies no
    /// initial climb, once its <see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/> completed. Waits while the takeoff
    /// clearance is held (stored for the taxi, or a takeoff or liftoff pending or running) and, airborne, while a pattern exit
    /// is pending or running (<see cref="CommandBlock.TriggerPatternExitObserved"/>). If the initial climb ended under the gate
    /// (or a SID handed off to its coded legs), fires once the climb was seen (<see cref="CommandBlock.TriggerClimbObserved"/>)
    /// and, VFR, past <see cref="CommandBlock.TriggerDepartureEnd"/>. Missed, and the block dropped with the rest of its
    /// transmission, once the aircraft holds no clearance and no takeoff, initial climb or pattern exit is pending or running:
    /// "no longer cleared for takeoff" on the ground, or airborne with no climb seen (a helicopter cancelled into a hover); "the
    /// pattern exit was cancelled" when the exit left the phase list without completing (closed traffic, a pattern entry, a
    /// vector). Backs the direct the takeoff-clearance fold queues beside a CTO (<c>CTO, DCTF SUNOL</c>), an immediate
    /// instruction a reaction-delayed command does not keep as a conditional. Appended last: serialized as an int.
    /// </summary>
    AfterDepartureTurnGate,
}

public class BlockTrigger
{
    public required BlockTriggerType Type { get; init; }
    public double? Altitude { get; init; }
    public string? FixName { get; init; }
    public double? FixLat { get; init; }
    public double? FixLon { get; init; }

    /// <summary>
    /// For <see cref="BlockTriggerType.InterceptRadial"/> and <see cref="BlockTriggerType.ReachFrdPoint"/> triggers: the true
    /// bearing from the fix in whole degrees. A controller-issued magnetic radial is converted to true with the station's
    /// variation when the block is built.
    /// </summary>
    public int? TrueRadial { get; init; }

    /// <summary>
    /// The magnetic radial as the controller issued it (JRADO, JRADI, <c>AT {fix}{radial}</c>, <c>AT {fix}{radial}{dist}</c>),
    /// for messages that name it back. Null on a trigger no controller radial produced (JAWY's segment course).
    /// </summary>
    public int? IssuedRadial { get; init; }
    public int? DistanceNm { get; init; }
    public double? TargetLat { get; init; }
    public double? TargetLon { get; init; }

    /// <summary>
    /// Target aircraft callsign for GiveWay triggers.
    /// </summary>
    public string? TargetCallsign { get; init; }

    /// <summary>Distance from runway threshold in nm for DistanceFinal triggers.</summary>
    public double? DistanceFinalNm { get; init; }

    public Commands.GroundEntityKind? GroundKind { get; init; }
    public int? GroundNodeId { get; init; }
    public string? GroundTaxiwayName { get; init; }
    public string? GroundEntityToken { get; init; }

    /// <summary>
    /// For an <see cref="BlockTriggerType.AfterRunwayCrossing"/> trigger behind a <c>CROSS</c> that pre-cleared runways on a
    /// moving <c>FOLLOWG</c> follower's route: every runway that <c>CROSS</c> named. The trigger fires once the current
    /// <see cref="Yaat.Sim.Phases.Ground.FollowingPhase"/> is done with all of them: each one's crossing clearance spent and the
    /// follower's tail and wingtips past its bars. Null for a taxi <c>CROSS</c>, whose trigger waits for a
    /// <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/>.
    /// </summary>
    public IReadOnlyList<RunwayIdentifier>? FollowCrossingRunways { get; init; }

    public BlockTriggerDto ToSnapshot() =>
        new()
        {
            Type = (int)Type,
            Altitude = Altitude,
            FixName = FixName,
            FixLat = FixLat,
            FixLon = FixLon,
            TrueRadial = TrueRadial,
            IssuedRadial = IssuedRadial,
            DistanceNm = DistanceNm,
            TargetLat = TargetLat,
            TargetLon = TargetLon,
            TargetCallsign = TargetCallsign,
            DistanceFinalNm = DistanceFinalNm,
            GroundKind = GroundKind is null ? null : (int)GroundKind.Value,
            GroundNodeId = GroundNodeId,
            GroundTaxiwayName = GroundTaxiwayName,
            GroundEntityToken = GroundEntityToken,
            FollowCrossingRunways = FollowCrossingRunways is null ? null : [.. FollowCrossingRunways.Select(static r => r.ToString())],
        };

    public static BlockTrigger FromSnapshot(BlockTriggerDto dto) =>
        new()
        {
            Type = (BlockTriggerType)dto.Type,
            Altitude = dto.Altitude,
            FixName = dto.FixName,
            FixLat = dto.FixLat,
            FixLon = dto.FixLon,
            TrueRadial = dto.TrueRadial,
            IssuedRadial = dto.IssuedRadial,
            DistanceNm = dto.DistanceNm,
            TargetLat = dto.TargetLat,
            TargetLon = dto.TargetLon,
            TargetCallsign = dto.TargetCallsign,
            DistanceFinalNm = dto.DistanceFinalNm,
            GroundKind = dto.GroundKind is null ? null : (Commands.GroundEntityKind)dto.GroundKind.Value,
            GroundNodeId = dto.GroundNodeId,
            GroundTaxiwayName = dto.GroundTaxiwayName,
            GroundEntityToken = dto.GroundEntityToken,
            FollowCrossingRunways = dto.FollowCrossingRunways is null ? null : [.. dto.FollowCrossingRunways.Select(RunwayIdentifier.Parse)],
        };
}

public enum TrackedCommandType
{
    Heading,
    Altitude,
    Speed,
    Navigation,
    Immediate,
    Wait,

    /// <summary>
    /// A JRADI or JAWY follow-on's lateral completion: the intercept has applied and the aircraft has turned onto the course
    /// to its active fix, so a chained ';' block fires once it is established rather than at the fix. Appended so the
    /// serialized values of the members above stay put.
    /// </summary>
    Established,
}

[Flags]
public enum CommandDimension
{
    None = 0,
    Lateral = 1 << 0,
    Vertical = 1 << 1,
    Speed = 1 << 2,

    /// <summary>
    /// The surface plan: taxi routes, hold-shorts, runway crossings, pushbacks, and the takeoff
    /// clearances that commit an aircraft to a runway. Deliberately its own axis rather than a
    /// second meaning for <see cref="Lateral"/>: 7110.65 §3-7-2 taxi clearances and §5-6-2 vectors
    /// are disjoint clearance domains, and an instruction in one never amends an instruction in the
    /// other. Sharing a bit would let a departure heading — which §5-8-2.a requires be assigned
    /// before departure — delete the very takeoff clearance it accompanies.
    /// </summary>
    Ground = 1 << 3,

    /// <summary>The three airborne axes. This is the mask the clear-everything fast path tests against.</summary>
    AllAirborne = Lateral | Vertical | Speed,

    /// <summary>Every axis. What a tower clearance, or DEL, seizes when it fires — a surface clearance seizes <see cref="Ground"/>.</summary>
    All = AllAirborne | Ground,
}

public class TrackedCommand
{
    public required TrackedCommandType Type { get; init; }
    public bool IsComplete { get; set; }

    /// <summary>
    /// For an applied direct or CFIX: the last fix the controller typed, at which the command is finished whatever route follows
    /// it (<see cref="HasReachedFix"/>). Set when its block applies, from the commands that applied, so a flown-route alias has
    /// been picked by then. Null for every other command, before the apply, and for a block an older snapshot held applied.
    /// </summary>
    public string? CompletesAtFix { get; set; }

    /// <summary>
    /// Whether the aircraft has reached <see cref="CompletesAtFix"/>: that fix was sequenced and no target of its name is left on
    /// the route (<see cref="CommandQueue.MarkReachedFix"/>), or the route held none when the block applied. A fix taken off the
    /// route unflown is not reached. False with no such fix.
    /// </summary>
    public bool HasReachedFix { get; set; }

    /// <summary>Notes that the aircraft has reached <paramref name="fixName"/>, when this command is not complete and finishes there.</summary>
    internal void MarkReached(string fixName) =>
        HasReachedFix |= !IsComplete && string.Equals(CompletesAtFix, fixName, StringComparison.OrdinalIgnoreCase);

    public TrackedCommandDto ToSnapshot() =>
        new()
        {
            Type = (int)Type,
            IsComplete = IsComplete,
            CompletesAtFix = CompletesAtFix,
            HasReachedFix = HasReachedFix,
        };

    public static TrackedCommand FromSnapshot(TrackedCommandDto dto) =>
        new()
        {
            Type = (TrackedCommandType)dto.Type,
            IsComplete = dto.IsComplete,
            CompletesAtFix = dto.CompletesAtFix,
            HasReachedFix = dto.HasReachedFix,
        };
}

public partial class CommandBlock
{
    /// <summary>
    /// Trigger that gates when this block's commands apply. Normally set by the
    /// dispatcher at construction time from a parsed <see cref="BlockCondition"/>
    /// (LV, AT, ATFN, etc.). <c>internal set</c> covers the auto-attach case
    /// where the dispatcher tags subsequent untriggered blocks with a synthetic
    /// trigger (e.g. <see cref="BlockTriggerType.AfterRunwayCrossing"/> after a
    /// CROSS that cleared a runway hold-short).
    /// </summary>
    public BlockTrigger? Trigger { get; internal set; }
    public List<TrackedCommand> Commands { get; init; } = [];
    public bool IsApplied { get; set; }
    public bool TriggerMet { get; set; }

    /// <summary>
    /// Whether the queue has advanced past this block: set when the block was ready to advance at the head of the
    /// queue, or, for a Ground block whose commands are all Immediate, when it applies with a phase active
    /// (<see cref="FlightPhysics.PassesAtApply"/>), and never cleared. <see cref="CommandQueue.CurrentBlockIndex"/> is
    /// the first block without it, and the queue removes a passed leading block on the next tick
    /// (<see cref="CommandQueue.TrimPassedPrefix"/>).
    /// </summary>
    public bool IsPassed { get; set; }

    /// <summary>
    /// Whether a direct or CFIX ahead of this block in its transmission has finished at its last typed fix, set on the blocks not
    /// yet applied when the queue advances past that direct (<see cref="CommandQueue.Pass"/>): the aircraft may still be flying the
    /// route that direct gave it. Serialized; an older snapshot restores it as false.
    /// </summary>
    public bool FollowsFinishedDirect { get; set; }

    public bool AllComplete => Commands.TrueForAll(c => c.IsComplete);

    /// <summary>
    /// Makes this block, which has no condition of its own, wait for <paramref name="gate"/>'s: its trigger, how far that has come,
    /// and its label on both descriptions, read from the text when a restore lost it.
    /// </summary>
    internal void TakeConditionOf(CommandBlock gate)
    {
        Trigger = gate.Trigger;
        TriggerMet = gate.TriggerMet;
        TriggerClosestApproach = gate.TriggerClosestApproach;
        TriggerMissed = gate.TriggerMissed;
        TriggerCrossingObserved = gate.TriggerCrossingObserved;
        TriggerTerminatorObserved = gate.TriggerTerminatorObserved;
        TriggerClimbObserved = gate.TriggerClimbObserved;
        TriggerDepartureEnd = gate.TriggerDepartureEnd;
        TriggerPatternExitObserved = gate.TriggerPatternExitObserved;
        FollowsFinishedDirect |= gate.FollowsFinishedDirect;
        DescriptionPrefix = LabelOf(gate.DescriptionPrefix, gate.Description);
        NaturalDescriptionPrefix = LabelOf(gate.NaturalDescriptionPrefix, gate.NaturalDescription);
        Description = DescriptionPrefix + Description;
        NaturalDescription = NaturalDescriptionPrefix + NaturalDescription;
    }

    private static string LabelOf(string prefix, string description)
    {
        const string end = ": ";
        int at = description.IndexOf(end, StringComparison.Ordinal);
        return ((prefix.Length > 0) || (at < 0)) ? prefix : description[..(at + end.Length)];
    }

    /// <summary>
    /// Aggregate command dimensions for this block (Lateral, Vertical, Speed).
    /// Set by CommandDispatcher during <see cref="CommandDispatcher.EnqueueBlocks"/>.
    /// </summary>
    public CommandDimension Dimensions { get; set; }

    /// <summary>
    /// The parsed commands that produced this block. Stored to enable block splitting
    /// when a new command only partially conflicts with this block's dimensions.
    /// NOT serialized — recovered from <see cref="SourceCommandText"/> after a snapshot restore by
    /// <c>CommandDispatcher.RehydrateRestoredBlock</c>, which writes them onto the restored block, and by
    /// <c>CommandDispatcher.CopyRebuiltNavigationBlock</c>, which takes them from the
    /// <c>NavigationCommandHandler.Build*Block</c> factory a restored navigation follow-up block is rebuilt
    /// from. <c>CommandDispatcher.CreateBlock</c> sets them for a fresh dispatch (hence settable, not init-only).
    /// </summary>
    public List<ParsedCommand>? ParsedCommands { get; set; }

    /// <summary>
    /// Whether this block is ready for the queue to advance past it.
    /// If the block has lateral commands (Heading/Navigation), advancement is gated only
    /// by those — altitude and speed are concurrent and don't block the next instruction.
    /// If no lateral commands exist, all commands must complete (original behavior).
    /// </summary>
    public bool ReadyToAdvance
    {
        get
        {
            bool hasLateral = Commands.Exists(c =>
                c.Type is TrackedCommandType.Heading or TrackedCommandType.Navigation or TrackedCommandType.Established
            );

            if (hasLateral)
            {
                return Commands.TrueForAll(c =>
                    c.IsComplete || c.Type is not (TrackedCommandType.Heading or TrackedCommandType.Navigation or TrackedCommandType.Established)
                );
            }

            return AllComplete;
        }
    }

    public double TriggerClosestApproach { get; set; } = double.MaxValue;
    public bool TriggerMissed { get; set; }

    /// <summary>
    /// Latched state for <see cref="BlockTriggerType.AfterRunwayCrossing"/>:
    /// set to <c>true</c> the first tick the aircraft is observed in
    /// <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/> so the trigger
    /// fires once the aircraft has exited that phase, not just because the
    /// aircraft happens to be in (e.g.) TaxiingPhase at dispatch time before
    /// the crossing has begun.
    /// </summary>
    public bool TriggerCrossingObserved { get; set; }

    /// <summary>
    /// Latched state for <see cref="BlockTriggerType.AfterCycleTerminator"/>: set to
    /// <c>true</c> the first tick the aircraft is observed in a cycle-terminator phase
    /// (touch-and-go, stop-and-go, low approach, go-around) so the trigger fires on the
    /// climb-out that follows, not merely because the aircraft happens to be airborne in
    /// some other phase when the block was queued.
    /// </summary>
    public bool TriggerTerminatorObserved { get; set; }

    /// <summary>
    /// Latched state for <see cref="BlockTriggerType.AfterDepartureTurnGate"/>: set while the trigger sees the aircraft in its
    /// <see cref="Yaat.Sim.Phases.Tower.InitialClimbPhase"/>, so the trigger's fallback (airborne, the initial climb over)
    /// fires only for a departure that flew one; a takeoff cancelled into a hover never did.
    /// </summary>
    public bool TriggerClimbObserved { get; set; }

    /// <summary>
    /// For <see cref="BlockTriggerType.AfterDepartureTurnGate"/> on a VFR departure: the runway's departure end, taken from
    /// the initial climb while it runs, so the fallback after the climb also waits until past it. Null for IFR, and until
    /// the climb was seen.
    /// </summary>
    public Yaat.Sim.Phases.Tower.DepartureEnd? TriggerDepartureEnd { get; set; }

    /// <summary>
    /// Latched state for <see cref="BlockTriggerType.AfterDepartureTurnGate"/> behind a pattern-exit departure: set while the
    /// trigger sees the aircraft airborne ahead of its <see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/>, so the direct
    /// fires only once that exit completed, and is missed when the exit leaves the phase list without completing.
    /// </summary>
    public bool TriggerPatternExitObserved { get; set; }

    public bool IsWaitBlock { get; init; }
    public double WaitRemainingSeconds { get; set; }
    public double WaitRemainingDistanceNm { get; set; }

    /// <summary>
    /// Human-readable summary of this block (e.g., "CM 040, FH 090" or "at FIXIE: CM 040").
    /// Set by CommandDispatcher when building the queue.
    /// </summary>
    public string Description { get; set; } = "";

    /// <summary>
    /// Natural-language description for broadcast when a triggered block executes
    /// (e.g., "At 5,000 ft: Climb and maintain 5000"). Set by CommandDispatcher.
    /// </summary>
    public string NaturalDescription { get; set; } = "";

    /// <summary>
    /// The condition label <see cref="Description"/> is prefixed with (e.g. <c>"at FIXIE: "</c>); empty for an
    /// unconditional block. Retained so <c>CommandDispatcher.SplitBlockNonConflicting</c> can re-apply it when a
    /// superseding command forces the block to be rebuilt around its surviving commands.
    ///
    /// NOT serialized — like <see cref="ParsedCommands"/>, it is only needed for the current dispatch lifecycle: a
    /// block restored from a snapshot has no <see cref="ParsedCommands"/> and therefore cannot be split.
    /// </summary>
    public string DescriptionPrefix { get; set; } = "";

    /// <summary>
    /// The condition label <see cref="NaturalDescription"/> is prefixed with (e.g. <c>"At FIXIE: "</c>); empty for an
    /// unconditional block. See <see cref="DescriptionPrefix"/>.
    /// </summary>
    public string NaturalDescriptionPrefix { get; set; } = "";

    /// <summary>
    /// Deferred action that applies this block's commands to the aircraft.
    /// Set by the CommandDispatcher when building the queue.
    /// Returns a CommandResult with success/failure and optional message.
    ///
    /// The second argument, <c>firedFromQueue</c>, is false when the dispatch applies the block on the spot (its result
    /// line reaches the controller) and true when the queue fires it later, when no one reads the result line.
    ///
    /// Settable (not init-only) because a snapshot restore rebuilds it: the closure exists only in the dispatch
    /// that built the block. <c>CommandDispatcher.CreateBlock</c> sets it for a fresh dispatch;
    /// <c>CommandDispatcher.RehydrateRestoredBlock</c> rebuilds it from <see cref="SourceCommandText"/>, and
    /// <c>CommandDispatcher.CopyRebuiltNavigationBlock</c> copies it from the
    /// <c>NavigationCommandHandler.Build*Block</c> factory that builds a restored navigation follow-up block —
    /// without it a restored block fires as a silent no-op.
    /// </summary>
    public Func<AircraftState, bool, Commands.CommandResult>? ApplyAction { get; set; }

    /// <summary>
    /// Original canonical command text that produced this block.
    /// Used by snapshot serialization to re-derive <see cref="ApplyAction"/> on restore.
    /// </summary>
    public string? SourceCommandText { get; init; }

    /// <summary>
    /// True when this block contains a track command (HO/TRACK/DROP/ACCEPT/…). Track commands are not
    /// handled by <see cref="CommandDispatcher.ApplyCommand"/>; instead
    /// <see cref="Simulation.SimulationEngine.ProcessTriggeredTrackBlocks"/> routes them through the
    /// track engine at trigger-fire time (where the live scenario and ARTCC config are available).
    /// Serialized so the routing survives snapshot restore.
    /// </summary>
    public bool HasTrackCommand { get; init; }

    /// <summary>
    /// Guard set once <see cref="HasTrackCommand"/>'s track commands have been dispatched, so they fire
    /// exactly once even though the post-physics scan runs every sub-tick. Serialized so an already-fired
    /// block is not re-dispatched after a snapshot restore.
    /// </summary>
    public bool TrackApplied { get; set; }

    /// <summary>
    /// True when this block contains a <see cref="Commands.DeleteCommand"/> — a delete the controller
    /// chained behind a condition or another command (<c>ONHS DEL</c>, <c>CROSS 28R; DEL</c>,
    /// <c>AT FIXIE DEL</c>). <c>NODEL</c> strips these blocks, and the server's datablock "*" marker
    /// keys off them. Serialized because <see cref="ParsedCommands"/> deliberately is not: without the
    /// flag, a queue restored from a snapshot (session persistence, timeline rewind) would carry an
    /// invisible, uncancellable delete.
    /// </summary>
    public bool HasDeleteCommand { get; init; }

    /// <summary>
    /// True when the dispatch that created this block was scenario-scripted — a preset or an AI position,
    /// not the student (<see cref="Commands.DispatchContext.IsScenarioScripted"/>). Serialized because a
    /// restored block's <see cref="ApplyAction"/> is rebuilt from a fresh <see cref="Commands.DispatchContext"/>:
    /// without the flag a preset queued behind a trigger fires as if the instructor issued it, so e.g. the
    /// speed assignment it carries is recorded as controller-issued. A block rebuilt by a split carries the
    /// superseding dispatch's flag, not the replaced block's. Read only where a restored block is rehydrated —
    /// a block with no <see cref="SourceCommandText"/> is never rehydrated, so it never reads it. Defaults
    /// false, so an older snapshot restores as student-issued.
    /// </summary>
    public bool IsScenarioScripted { get; init; }

    /// <summary>
    /// True when an AI controller's dispatch created this block (<see cref="Commands.DispatchContext.IsControllerAi"/>), so a queued
    /// AI <c>CT</c> still retunes the pilot when it fires, a restore included. Defaults false, so an older snapshot restores as not AI.
    /// </summary>
    public bool IsControllerAi { get; init; }

    /// <summary>
    /// The resolved facility hint of the dispatch that created this block (<see cref="Commands.DispatchContext.FacilityHint"/>:
    /// the issuing position's facility, else the student position's), which <see cref="Commands.ContactCommandHandler"/> uses to
    /// disambiguate a callsign listed under more than one facility. Serialized because a restored block's
    /// <see cref="ApplyAction"/> is rebuilt from a fresh <see cref="Commands.DispatchContext"/>; a block rebuilt by a split
    /// keeps the replaced block's hint. Defaults null, so an older snapshot restores with the student position's facility.
    /// </summary>
    public string? FacilityHint { get; init; }

    /// <summary>
    /// The id of the transmission that queued this block (<see cref="Commands.DispatchContext.TransmissionId"/>); 0 only
    /// for a block queued outside a dispatch or restored from a snapshot that predates it. Serialized so a restored block's
    /// rebuilt <see cref="ApplyAction"/> stamps the id the live dispatch would have.
    /// </summary>
    public int TransmissionId { get; init; }

    /// <summary>
    /// True only for the block a JRADO, JRADI, JAWY or DEPART dispatch inserts behind itself (<see cref="CommandQueue.InsertFollowUp"/>)
    /// to fire at the intercept or the fix: part of the immediate instruction that queued it, so a later heading supersedes it.
    /// Never true for a block the controller typed, whatever its shape: a typed <c>AT OAK120 JRADO OAK120</c> is a conditional
    /// like any other. Serialized; a snapshot from before it restores its follow-ons as false.
    /// </summary>
    public bool IsNavigationFollowUp { get; init; }

    /// <summary>
    /// The runways a <c>CROSS</c> in an earlier block of the transmission that queued this block cleared
    /// (<see cref="Commands.DispatchContext.CrossingsClearedInTransmission"/>), which a takeoff or line-up clearance here crosses
    /// on its implicit taxi from a taxiway hold short; null when none. Serialized and carried through a split, never
    /// recomputed from <see cref="SourceCommandText"/>: a block that repeats an earlier one, or was split, cannot be placed in
    /// its transmission from the text. Defaults null, so an older snapshot restores with no crossing cleared.
    /// </summary>
    public IReadOnlyList<string>? CrossingsClearedInTransmission { get; init; }

    /// <summary>
    /// Whether a takeoff or line-up clearance follows this block in a later block of the transmission that queued it
    /// (<see cref="Commands.DispatchContext.CrossFeedsFollowingClearance"/>), so a <c>CROSS</c> here at a taxiway hold short
    /// installs nothing and leaves its runways to that clearance's implicit taxi. Serialized and carried through a split, never
    /// recomputed from <see cref="SourceCommandText"/>, as <see cref="CrossingsClearedInTransmission"/> is. Defaults false, so an
    /// older snapshot restores with no clearance following.
    /// </summary>
    public bool CrossFeedsFollowingClearance { get; init; }

    /// <summary>
    /// Set while this runway-entry block waits in the queue for its departure's release (<c>FlightPhysics.WaitsForRelease</c>),
    /// so the RPO's "waits for the release" notice and the wait/resume log lines each come once per block. Not serialized:
    /// it drives notices and logging only, and a restored block that is still held recomputes the wait from
    /// <see cref="AircraftGroundOps.HeldForRelease"/> on its next scan (so a restore announces the wait once more).
    /// </summary>
    public bool WaitingForRelease { get; set; }

    /// <summary>
    /// True while this block's WAIT/WAITD countdown is being decremented: cleared on every block at the top of each queue
    /// update and set again by the countdown that ran without completing, so a WAIT frozen under a phase reads false. For
    /// display only (<see cref="Commands.ConditionalList.Items"/>); nothing in the queue reads it. Serialized so a restore
    /// that lands on a snapshot shows the same countdown as before it.
    /// </summary>
    public bool IsWaitCounting { get; set; }

    public CommandBlockDto ToSnapshot() =>
        new()
        {
            Trigger = Trigger?.ToSnapshot(),
            Commands = [.. Commands.Select(c => c.ToSnapshot())],
            IsApplied = IsApplied,
            TriggerMet = TriggerMet,
            TriggerClosestApproach = TriggerClosestApproach,
            TriggerMissed = TriggerMissed,
            TriggerCrossingObserved = TriggerCrossingObserved,
            TriggerTerminatorObserved = TriggerTerminatorObserved,
            TriggerClimbObserved = TriggerClimbObserved,
            TriggerPatternExitObserved = TriggerPatternExitObserved,
            TriggerDepartureEndLat = TriggerDepartureEnd?.Point.Lat,
            TriggerDepartureEndLon = TriggerDepartureEnd?.Point.Lon,
            TriggerDepartureEndCourseDeg = TriggerDepartureEnd?.Course.Degrees,
            IsWaitBlock = IsWaitBlock,
            WaitRemainingSeconds = WaitRemainingSeconds,
            WaitRemainingDistanceNm = WaitRemainingDistanceNm,
            IsWaitCounting = IsWaitCounting,
            Description = Description,
            NaturalDescription = NaturalDescription,
            SourceCommandText = SourceCommandText,
            Dimensions = (int)Dimensions,
            HasTrackCommand = HasTrackCommand,
            TrackApplied = TrackApplied,
            HasDeleteCommand = HasDeleteCommand,
            IsScenarioScripted = IsScenarioScripted,
            IsControllerAi = IsControllerAi,
            FacilityHint = FacilityHint,
            TransmissionId = TransmissionId,
            IsPassed = IsPassed,
            IsNavigationFollowUp = IsNavigationFollowUp,
            FollowsFinishedDirect = FollowsFinishedDirect,
            CrossingsClearedInTransmission = CrossingsClearedInTransmission is { } crossings ? [.. crossings] : null,
            CrossFeedsFollowingClearance = CrossFeedsFollowingClearance,
            RunwaysCrossedInTransmission = RunwaysCrossedInTransmission is { } crossed ? [.. crossed] : null,
        };

    public static CommandBlock FromSnapshot(CommandBlockDto dto) =>
        new()
        {
            Trigger = dto.Trigger is not null ? BlockTrigger.FromSnapshot(dto.Trigger) : null,
            Commands = [.. dto.Commands.Select(TrackedCommand.FromSnapshot)],
            IsApplied = dto.IsApplied,
            TriggerMet = dto.TriggerMet,
            TriggerClosestApproach = dto.TriggerClosestApproach,
            TriggerMissed = dto.TriggerMissed,
            TriggerCrossingObserved = dto.TriggerCrossingObserved,
            TriggerTerminatorObserved = dto.TriggerTerminatorObserved,
            TriggerClimbObserved = dto.TriggerClimbObserved,
            TriggerPatternExitObserved = dto.TriggerPatternExitObserved,
            TriggerDepartureEnd = Yaat.Sim.Phases.Tower.DepartureEnd.FromSnapshot(
                dto.TriggerDepartureEndLat,
                dto.TriggerDepartureEndLon,
                dto.TriggerDepartureEndCourseDeg
            ),
            IsWaitBlock = dto.IsWaitBlock,
            WaitRemainingSeconds = dto.WaitRemainingSeconds,
            WaitRemainingDistanceNm = dto.WaitRemainingDistanceNm,
            IsWaitCounting = dto.IsWaitCounting,
            Description = dto.Description,
            NaturalDescription = dto.NaturalDescription,
            SourceCommandText = dto.SourceCommandText,
            Dimensions = (CommandDimension)dto.Dimensions,
            HasTrackCommand = dto.HasTrackCommand,
            TrackApplied = dto.TrackApplied,
            HasDeleteCommand = dto.HasDeleteCommand,
            IsScenarioScripted = dto.IsScenarioScripted,
            IsControllerAi = dto.IsControllerAi,
            FacilityHint = dto.FacilityHint,
            TransmissionId = dto.TransmissionId,
            IsPassed = dto.IsPassed,
            IsNavigationFollowUp = dto.IsNavigationFollowUp,
            FollowsFinishedDirect = dto.FollowsFinishedDirect,
            CrossingsClearedInTransmission = dto.CrossingsClearedInTransmission is { Count: > 0 } crossings ? [.. crossings] : null,
            CrossFeedsFollowingClearance = dto.CrossFeedsFollowingClearance,
            RunwaysCrossedInTransmission = dto.RunwaysCrossedInTransmission is { Count: > 0 } crossed ? [.. crossed] : null,
            // ApplyAction is NOT restored here (no DispatchContext): SimulationEngine.RehydrateRestoredQueueBlocks rebuilds it and
            // ParsedCommands before the queue can fire, and ProcessTriggeredTrackBlocks re-dispatches track commands.
        };
}

public class CommandQueue
{
    public List<CommandBlock> Blocks { get; } = [];

    /// <summary>
    /// The block whose apply action is running, set around it by the dispatcher's and the physics loop's block apply and
    /// restored after; null outside an apply. A handler that queues a follow-on block places it behind this one
    /// (<see cref="InsertFollowUp"/>). Transient: never snapshotted.
    /// </summary>
    internal CommandBlock? Applying { get; set; }

    /// <summary>
    /// Queues <paramref name="followUp"/> directly behind <see cref="Applying"/>, ahead of the later blocks of its chain, so
    /// the next block waits on the follow-on; appends when no block is applying or the applying block is not in the queue.
    /// </summary>
    internal void InsertFollowUp(CommandBlock followUp)
    {
        int index = (Applying is { } applying) ? Blocks.IndexOf(applying) : -1;
        if (index < 0)
        {
            Blocks.Add(followUp);
            return;
        }

        Blocks.Insert(index + 1, followUp);
    }

    /// <summary>
    /// The index of the first block the queue has not advanced past (<see cref="CommandBlock.IsPassed"/> false), or
    /// <c>Blocks.Count</c> when every block is passed. Derived, so inserting or removing blocks needs no fix-up. Passed
    /// leading blocks are trimmed on the next tick (<see cref="TrimPassedPrefix"/>), so between ticks this counts only the
    /// leading blocks that passed during the most recent tick (or a passed block an apply is running on).
    /// </summary>
    public int CurrentBlockIndex
    {
        get
        {
            for (int i = 0; i < Blocks.Count; i++)
            {
                if (!Blocks[i].IsPassed)
                {
                    return i;
                }
            }

            return Blocks.Count;
        }
    }

    /// <summary>
    /// Removes the leading blocks the queue has advanced past (<see cref="CommandBlock.IsPassed"/>) that no apply is running
    /// on (<see cref="Applying"/>), and returns how many it removed; it stops at the first block that is not passed or is
    /// applying. Called once each tick so a long chain's applied prefix does not accumulate, in snapshots or in scans. A
    /// passed block behind a block the queue has not advanced past, of any chain, is not part of the prefix and stays.
    /// </summary>
    internal int TrimPassedPrefix()
    {
        int count = 0;
        while ((count < Blocks.Count) && (Blocks[count].IsPassed) && !ReferenceEquals(Blocks[count], Applying))
        {
            count++;
        }

        if (count > 0)
        {
            Blocks.RemoveRange(0, count);
        }

        return count;
    }

    /// <summary>
    /// The frontier of the chain of transmission <paramref name="transmissionId"/> (the blocks one transmission queued; id 0
    /// gathers every block that carries no id into one chain): its first block the queue has not advanced past, or null.
    /// </summary>
    internal CommandBlock? FrontierOf(int transmissionId)
    {
        foreach (CommandBlock block in Blocks)
        {
            if (!block.IsPassed && (block.TransmissionId == transmissionId))
            {
                return block;
            }
        }

        return null;
    }

    /// <summary>True when <paramref name="block"/> is its chain's frontier (<see cref="FrontierOf"/>).</summary>
    internal bool IsFrontier(CommandBlock block) => !block.IsPassed && ReferenceEquals(FrontierOf(block.TransmissionId), block);

    /// <summary>
    /// Writes the distinct transmission ids of the blocks not passed into <paramref name="keys"/>, in frontier order (the
    /// queue order of each chain's frontier), and returns how many; stops when <paramref name="keys"/> is full.
    /// </summary>
    internal int FrontierKeys(Span<int> keys)
    {
        int count = 0;
        foreach (CommandBlock block in Blocks)
        {
            if (block.IsPassed || keys[..count].Contains(block.TransmissionId))
            {
                continue;
            }

            if (count == keys.Length)
            {
                break;
            }

            keys[count++] = block.TransmissionId;
        }

        return count;
    }

    public bool IsComplete => Blocks.TrueForAll(b => b.IsPassed);

    /// <summary>
    /// The id of the last accepted transmission to this aircraft (0 before the first); every dispatched transmission takes
    /// an id and a refused one hands it back. Per aircraft and snapshotted, so a restore followed by the same commands
    /// hands out the same ids.
    /// </summary>
    public int LastTransmissionId { get; private set; }

    /// <summary>Advances <see cref="LastTransmissionId"/> for a transmission being dispatched and returns it.</summary>
    public int NextTransmissionId() => ++LastTransmissionId;

    /// <summary>Hands back the id a refused transmission took, so the refusal leaves the counter where it was.</summary>
    internal void RewindTransmissionId(int lastTransmissionId) => LastTransmissionId = lastTransmissionId;

    /// <summary>
    /// Aborts the remainder of a chained compound after <paramref name="failedBlock"/> failed at fire
    /// time: every later, not-yet-applied block from the same transmission (equal
    /// <see cref="CommandBlock.TransmissionId"/>, kept by split, rehydrate and follow-on blocks; for id 0, the blocks that
    /// carry no id, also equal <see cref="CommandBlock.SourceCommandText"/>) is removed, and the failed block's tracked
    /// commands are marked complete so the queue advances past it instead of stalling on targets its handler never set.
    /// Blocks queued by other dispatches (independent conditionals) survive; earlier blocks — applied or
    /// still awaiting their trigger — are untouched. Returns the removed blocks' descriptions for the
    /// caller's warning.
    /// </summary>
    public List<string> DiscardChainRemainder(CommandBlock failedBlock)
    {
        var discarded = new List<string>();
        int failedIndex = Blocks.IndexOf(failedBlock);
        if (failedIndex < 0)
        {
            return discarded;
        }

        for (int i = Blocks.Count - 1; i > failedIndex; i--)
        {
            CommandBlock block = Blocks[i];
            if (block.IsApplied || !SameTransmission(block, failedBlock))
            {
                continue;
            }

            discarded.Add(!string.IsNullOrEmpty(block.Description) ? block.Description : block.NaturalDescription);
            Blocks.RemoveAt(i);
        }

        discarded.Reverse();

        foreach (TrackedCommand cmd in failedBlock.Commands)
        {
            cmd.IsComplete = true;
        }

        return discarded;
    }

    /// <summary>
    /// Removes every block of transmission <paramref name="transmissionId"/>, for a transmission whose first block failed at
    /// dispatch; other transmissions' blocks stay queued.
    /// </summary>
    internal void RemoveTransmission(int transmissionId) => Blocks.RemoveAll(b => b.TransmissionId == transmissionId);

    /// <summary>
    /// Advances past <paramref name="block"/>. When it held a direct or CFIX that finishes at a typed fix, the unapplied blocks of its
    /// transmission are marked as following it (<see cref="CommandBlock.FollowsFinishedDirect"/>). Blocks with no transmission id
    /// form no chain and are not marked.
    /// </summary>
    internal void Pass(CommandBlock block)
    {
        block.IsPassed = true;
        if ((block.TransmissionId == 0) || !block.Commands.Exists(c => c.CompletesAtFix is not null))
        {
            return;
        }

        foreach (CommandBlock later in Blocks)
        {
            later.FollowsFinishedDirect |= !later.IsApplied && (later.TransmissionId == block.TransmissionId);
        }
    }

    /// <summary>
    /// Notes on every applied direct and CFIX that the aircraft has just sequenced <paramref name="fixName"/>
    /// (<see cref="TrackedCommand.HasReachedFix"/>), unless <paramref name="left"/>, the names of the fixes left to fly after it,
    /// holds that name again.
    /// </summary>
    internal void MarkReachedFix(string fixName, IEnumerable<string> left)
    {
        if (left.Contains(fixName, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (TrackedCommand cmd in Blocks.Where(b => b.IsApplied).SelectMany(b => b.Commands))
        {
            cmd.MarkReached(fixName);
        }
    }

    /// <summary>Whether a target of <paramref name="route"/> bears the name <paramref name="fixName"/>.</summary>
    internal static bool HoldsFix(IReadOnlyList<NavigationTarget> route, string fixName) =>
        route.Any(target => string.Equals(target.Name, fixName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="block"/> still waits to reach a fix among <paramref name="fixes"/>.</summary>
    internal static bool WaitsForFixOf(CommandBlock block, IReadOnlyList<NavigationTarget> fixes) =>
        !block.IsApplied && !block.TriggerMet && (block.Trigger is { Type: BlockTriggerType.ReachFix, FixName: { } fix }) && HoldsFix(fixes, fix);

    /// <summary>
    /// The blocks lost when <paramref name="firing"/>, which just fired, took the aircraft off <paramref name="route"/>, as the typed
    /// instruction would lose them. In another transmission: every unapplied block behind a direct it replaced
    /// (<see cref="IsReplacedLeg"/>), and behind a finished direct the first block waiting for a fix of that route with every
    /// unapplied block behind that one. In its own: each block ahead of it waiting for such a fix.
    /// </summary>
    internal List<CommandBlock> LostWithRoute(CommandBlock firing, List<NavigationTarget> route)
    {
        List<CommandBlock> ahead = Blocks[..Math.Max(Blocks.IndexOf(firing), 0)];
        List<CommandBlock> lost = ahead.FindAll(b =>
            (b.TransmissionId != 0) && (b.TransmissionId == firing.TransmissionId) && WaitsForFixOf(b, route)
        );
        var chains = new HashSet<int> { 0, firing.TransmissionId };
        foreach (CommandBlock first in Blocks.FindAll(b => !b.IsApplied && IsLostWhenFiring(b, firing, route)))
        {
            if (chains.Add(first.TransmissionId))
            {
                lost.AddRange(Blocks.Skip(Blocks.IndexOf(first)).Where(b => !b.IsApplied && (b.TransmissionId == first.TransmissionId)));
            }
        }

        return lost;
    }

    private bool IsLostWhenFiring(CommandBlock block, CommandBlock firing, List<NavigationTarget> route) =>
        ((AppliedFrontierOf(block.TransmissionId) is { } leg) && IsReplacedLeg(leg, firing, route)) || WaitsBehindDirect(block, route);

    /// <summary>
    /// Whether <paramref name="block"/> waits for one of <paramref name="fixes"/> behind a direct or CFIX of its own transmission,
    /// running or finished: what it waits for is part of the route that direct gave. A condition sent on its own is not.
    /// </summary>
    private bool WaitsBehindDirect(CommandBlock block, List<NavigationTarget> fixes) =>
        WaitsForFixOf(block, fixes)
        && (
            block.FollowsFinishedDirect
            || ((AppliedFrontierOf(block.TransmissionId) is { } leg) && leg.Commands.Exists(c => c.CompletesAtFix is not null))
        );

    private CommandBlock? AppliedFrontierOf(int transmissionId) => (FrontierOf(transmissionId) is { IsApplied: true } frontier) ? frontier : null;

    /// <summary>
    /// Whether <paramref name="block"/> is the one whose apply is running or stands behind it in its transmission, so it is a later
    /// instruction than the one being carried out.
    /// </summary>
    internal bool IsBehindApplying(CommandBlock block) =>
        (Applying is { } applying) && (block.TransmissionId == applying.TransmissionId) && (Blocks.IndexOf(block) >= Blocks.IndexOf(applying));

    /// <summary>
    /// Removes and returns what is lost when <paramref name="cut"/>, fixes not flown and no longer on the route, are taken off it: in
    /// each transmission every unapplied block behind a running direct or CFIX that was to finish at one of them, else the first
    /// block waiting for one of them behind a direct (<see cref="WaitsBehindDirect"/>) with every unapplied block behind it. What
    /// stands behind the instruction that cut them stays (<see cref="IsBehindApplying"/>).
    /// </summary>
    internal List<CommandBlock> TakeBehindCutFixes(List<NavigationTarget> cut)
    {
        var chains = new HashSet<int>();
        var lost = new List<CommandBlock>();
        foreach (CommandBlock block in Blocks.Where(b => !b.IsApplied && (b.TransmissionId != 0) && !IsBehindApplying(b)))
        {
            int key = block.TransmissionId;
            if (chains.Contains(key) || WaitsBehindDirect(block, cut) || FinishesAtOneOf(AppliedFrontierOf(key), cut))
            {
                chains.Add(key);
                lost.Add(block);
            }
        }

        Blocks.RemoveAll(lost.Contains);
        return lost;
    }

    /// <summary>
    /// Removes <paramref name="gate"/>, a conditional block whose commands are cancelled, without starting what stood behind it: the
    /// next unapplied block of its transmission takes the condition over, unless it has one of its own. Returns the block that took
    /// it, null when none did.
    /// </summary>
    internal CommandBlock? RemovePassingItsCondition(CommandBlock gate)
    {
        int index = Blocks.IndexOf(gate);
        Blocks.RemoveAt(index);
        CommandBlock? next =
            (gate.TransmissionId == 0) ? null : Blocks.Skip(index).FirstOrDefault(b => !b.IsApplied && (b.TransmissionId == gate.TransmissionId));
        if (next is not { Trigger: null })
        {
            return null;
        }

        next.TakeConditionOf(gate);
        return next;
    }

    private static bool FinishesAtOneOf(CommandBlock? leg, List<NavigationTarget> fixes) =>
        (leg is not null) && leg.Commands.Exists(c => !c.IsComplete && !c.HasReachedFix && (c.CompletesAtFix is { } fix) && HoldsFix(fixes, fix));

    /// <summary>
    /// Whether <paramref name="leg"/> is a running navigation instruction <paramref name="firing"/> replaced by taking the aircraft
    /// off <paramref name="route"/>. One that has reached its typed fix is finished, not replaced.
    /// </summary>
    private static bool IsReplacedLeg(CommandBlock leg, CommandBlock firing, List<NavigationTarget> route) =>
        route.Exists(target => !target.IsClearanceLimitDirect) && IsFlyingLeg(leg) && !HasReachedFixAt(leg, firing);

    private static bool IsFlyingLeg(CommandBlock block) => block.Commands.Exists(c => !c.IsComplete && (c.Type == TrackedCommandType.Navigation));

    /// <summary>
    /// Whether <paramref name="leg"/> holds a direct or CFIX that has reached its typed fix, or whose fix is the one
    /// <paramref name="firing"/> waited for: that condition is met by distance, and may be so before the fix is sequenced.
    /// </summary>
    private static bool HasReachedFixAt(CommandBlock leg, CommandBlock firing)
    {
        string? reached = (firing.Trigger is { Type: BlockTriggerType.ReachFix } trigger) ? trigger.FixName : null;
        return leg.Commands.Exists(c =>
            c.HasReachedFix || ((c.CompletesAtFix is { } fix) && string.Equals(fix, reached, StringComparison.OrdinalIgnoreCase))
        );
    }

    /// <summary>
    /// Ends the navigation instructions still running when <paramref name="firing"/>, which fired from the queue, took the aircraft
    /// off their route, its own transmission's included, as a typed instruction ends the leg it replaces: no fix of theirs will be
    /// sequenced any more.
    /// </summary>
    internal void CompleteReplacedLegs(CommandBlock firing)
    {
        foreach (CommandBlock block in Blocks.Where(b => b.IsApplied && !b.IsPassed && !ReferenceEquals(b, firing)))
        {
            foreach (TrackedCommand cmd in block.Commands.Where(c => c.Type == TrackedCommandType.Navigation))
            {
                cmd.IsComplete = true;
            }
        }
    }

    /// <summary>
    /// Whether the conditionals behind <paramref name="block"/>, its chain's unapplied frontier, are still checked while its own
    /// condition is unmet: they are behind a finished direct whose route is still flown, as while that direct was running.
    /// </summary>
    internal static bool KeepsLookaheadOpen(CommandBlock block, ControlTargets targets) => block.FollowsFinishedDirect && targets.HasRouteToFly;

    /// <summary>
    /// For an instruction that fired from the queue (<paramref name="firing"/>): removes <paramref name="lostWithRoute"/>, what it
    /// cost by taking the aircraft off its route (<see cref="LostWithRoute"/>), and, when it is a heading
    /// (<paramref name="supersedesFollowUps"/>), every other transmission's pending navigation follow-on
    /// (<see cref="CommandBlock.IsNavigationFollowUp"/>) together with the rest of that transmission's unapplied blocks, as a typed
    /// heading would. Returns the removed blocks' descriptions, in queue order.
    /// </summary>
    internal List<string> DiscardFollowUpsSupersededBy(CommandBlock firing, List<CommandBlock> lostWithRoute, bool supersedesFollowUps)
    {
        Span<int> storage = stackalloc int[TransmissionSet.StackCapacity];
        var chains = new TransmissionSet(storage);
        foreach (CommandBlock block in Blocks)
        {
            if (supersedesFollowUps && IsFollowUpSupersededBy(block, firing))
            {
                chains.Add(block.TransmissionId);
            }
        }

        var discarded = new List<string>();
        for (int i = Blocks.Count - 1; i >= 0; i--)
        {
            CommandBlock block = Blocks[i];
            if (!block.IsApplied && (chains.Contains(block.TransmissionId) || lostWithRoute.Contains(block)))
            {
                discarded.Add(!string.IsNullOrEmpty(block.Description) ? block.Description : block.NaturalDescription);
                Blocks.RemoveAt(i);
            }
        }

        discarded.Reverse();
        return discarded;
    }

    /// <summary>A pending follow-on of another, identified transmission than <paramref name="firing"/>'s.</summary>
    private static bool IsFollowUpSupersededBy(CommandBlock block, CommandBlock firing) =>
        !block.IsApplied && block.IsNavigationFollowUp && (block.TransmissionId != 0) && (block.TransmissionId != firing.TransmissionId);

    private static bool SameTransmission(CommandBlock block, CommandBlock other) =>
        (block.TransmissionId == other.TransmissionId)
        && ((block.TransmissionId != 0) || string.Equals(block.SourceCommandText, other.SourceCommandText, StringComparison.Ordinal));

    public CommandQueueDto ToSnapshot() =>
        new()
        {
            Blocks = [.. Blocks.Select(b => b.ToSnapshot())],
            CurrentBlockIndex = CurrentBlockIndex,
            LastTransmissionId = LastTransmissionId,
        };

    public static CommandQueue FromSnapshot(CommandQueueDto dto)
    {
        var queue = new CommandQueue { LastTransmissionId = dto.LastTransmissionId };
        for (int i = 0; i < dto.Blocks.Count; i++)
        {
            var block = CommandBlock.FromSnapshot(dto.Blocks[i]);
            // A snapshot from before the per-block flag carries only the cursor: every block ahead of it was passed.
            block.IsPassed = dto.Blocks[i].IsPassed || (i < dto.CurrentBlockIndex);
            queue.Blocks.Add(block);
        }
        return queue;
    }
}

/// <summary>
/// A small set of transmission ids over caller-owned storage (stack memory), for queue scans that must not allocate. When
/// the storage is full the set saturates and reports every id as a member, which holds every transmission back the way one
/// queue-wide flag would.
/// </summary>
internal ref struct TransmissionSet
{
    /// <summary>The storage a scan stackallocs for its set.</summary>
    internal const int StackCapacity = 32;

    private readonly Span<int> _storage;
    private int _count;
    private bool _saturated;

    public TransmissionSet(Span<int> storage)
    {
        _storage = storage;
    }

    public void Add(int transmissionId)
    {
        if (Contains(transmissionId))
        {
            return;
        }

        if (_count == _storage.Length)
        {
            _saturated = true;
            return;
        }

        _storage[_count++] = transmissionId;
    }

    public readonly bool Contains(int transmissionId) => _saturated || _storage[.._count].Contains(transmissionId);
}

/// <summary>
/// A parsed compound command whose execution is deferred by a WAIT timer.
/// Ticks independently of the phase system; when expired, the payload dispatches
/// fresh through <see cref="Commands.CommandDispatcher.DispatchCompound"/>.
/// </summary>
public sealed class DeferredDispatch
{
    public double RemainingSeconds { get; set; }
    public double RemainingDistanceNm { get; set; }
    public bool IsDistanceBased { get; }
    public Commands.CompoundCommand Payload { get; }

    /// <summary>
    /// When non-null, this deferred dispatch is gated on a give-way condition:
    /// the payload dispatches only after the named aircraft has passed.
    /// </summary>
    public string? GiveWayTarget { get; init; }

    /// <summary>
    /// Original canonical command text (including the WAIT prefix) that produced this dispatch.
    /// Used by snapshot serialization to re-derive the payload on restore.
    /// </summary>
    public string? SourceText { get; init; }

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
    /// True when an AI controller's dispatch created the deferral (<see cref="Commands.DispatchContext.IsControllerAi"/>), propagated into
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
    /// The resolved facility hint of the dispatch that created this deferral (<see cref="Commands.DispatchContext.FacilityHint"/>:
    /// the issuing position's facility, else the student position's). Propagated into the re-dispatch context when the
    /// deferral fires, so a deferred <c>CT</c> resolves a callsign in the issuing facility. Defaults null, so an older
    /// snapshot and a preset/scripted deferral fall back to the student position's facility.
    /// </summary>
    public string? FacilityHint { get; init; }

    /// <summary>
    /// A reaction delay's pilot answers to the REPORT REACHING / LEAVING requests in its transmission's first block, one per
    /// report (by trigger and altitude), decided when the transmission was issued and read back, and obeyed when the delay
    /// fires (<see cref="Commands.DispatchContext.ReportPledges"/>); empty for any other deferral. Snapshot-serialized.
    /// </summary>
    public IReadOnlyList<ReportPledge> ReportPledges { get; init; } = [];

    /// <summary>
    /// A reaction delay's overtakes, in issue order: the commands issued during it that take axes from it. What one takes from the
    /// part that would apply at once is cut before the dispatch (<see cref="Commands.CommandDispatcher.CutOvertaken"/>), and what it
    /// takes from the blocks and deferrals the dispatch leaves pending goes once it has fired
    /// (<see cref="Commands.CommandDispatcher.ApplyOvertakes"/>). Empty for any other deferral. Snapshot-serialized.
    /// </summary>
    public List<Commands.Overtake> OvertakenBy { get; init; } = [];

    /// <summary>
    /// The position the payload acts as when it fires (<see cref="Commands.DispatchContext.ActingAs"/> when the deferral was
    /// created): resolved once from a scenario preset's leading <c>AS {tcp}</c>, or the issuer of a controller's typed line;
    /// null when there is no acting identity. Snapshot-serialized and restored as it was, never re-resolved.
    /// </summary>
    public TrackOwner? ActingAs { get; init; }

    /// <summary>
    /// A reaction delay's: the pilot request this command answered when it was accepted, reopened when the command is refused at the
    /// end of the delay (<see cref="PilotRequestTracker.ReopenRefused"/>). Null when it answered none, or another answer has come
    /// since. Snapshot-serialized.
    /// </summary>
    public ClosedPilotRequest? ClosedRequest { get; set; }

    public DeferredDispatch(double seconds, Commands.CompoundCommand payload)
    {
        RemainingSeconds = seconds;
        Payload = payload;
    }

    public DeferredDispatch(Commands.CompoundCommand payload, double distanceNm)
    {
        IsDistanceBased = true;
        RemainingDistanceNm = distanceNm;
        Payload = payload;
    }

    public DeferredDispatch(Commands.CompoundCommand payload, string giveWayTarget)
    {
        GiveWayTarget = giveWayTarget;
        Payload = payload;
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
            ClosedRequest = ClosedRequest?.ToSnapshot(),
        };

    public static DeferredDispatch? FromSnapshot(DeferredDispatchDto dto, string? aircraftRoute, Commands.FixResolutionContext ctx)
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
        ParseResult<CompoundCommand> parseResult = Commands.CommandParser.ParseCompound(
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
        CompoundCommand payload = parseResult.Value!;
        if (!dto.IsReactionDelay && Commands.CommandDispatcher.StripDeferralGateBlocks(payload) is { } payloadBlocks)
        {
            // Mirror the dispatch path's SourceText handling: the give-way payload carries the original text, the
            // WAIT payload does not.
            payload = new Commands.CompoundCommand(payloadBlocks) { SourceText = dto.GiveWayTarget is not null ? dto.SourceText : null };
        }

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
            OvertakenBy = [.. (dto.OvertakenBy ?? []).Select(Commands.Overtake.FromSnapshot)],
            ActingAs = actingAs,
            ClosedRequest = (dto.ClosedRequest is { } closed) ? ClosedPilotRequest.FromSnapshot(closed) : null,
        };
    }
}

/// <summary>
/// The pilot's answer to the REPORT REACHING / LEAVING (<see cref="Trigger"/>, <see cref="AltitudeFt"/>) in a reaction-delayed
/// transmission's first block, judged when the transmission is issued: the readback says <see cref="Answer"/>, and the
/// handler obeys it when the delay fires, whatever the aircraft has done since. <see cref="IssueAltitudeFt"/> is the
/// aircraft's altitude at issue, the first sample of the report it arms, so a crossing during the delay is caught.
/// </summary>
public sealed record ReportPledge(ReportTrigger Trigger, int AltitudeFt, PilotProactive.ReportAltitudeAnswer Answer, double IssueAltitudeFt)
{
    /// <summary>Whether <paramref name="report"/> is the report this answers: the same trigger and altitude.</summary>
    public bool Matches(ReportCommand report) => (report.Trigger == Trigger) && (report.AltitudeFt == AltitudeFt);

    public ReportPledgeDto ToSnapshot() =>
        new()
        {
            Trigger = Trigger,
            AltitudeFt = AltitudeFt,
            Answer = Answer,
            IssueAltitudeFt = IssueAltitudeFt,
        };

    /// <summary>The answers a snapshot's deferral carries (<see cref="ToSnapshot"/>); empty when it carries none.</summary>
    public static IReadOnlyList<ReportPledge> FromSnapshots(IReadOnlyList<ReportPledgeDto>? dtos) =>
        dtos is null ? [] : [.. dtos.Select(dto => new ReportPledge(dto.Trigger, dto.AltitudeFt, dto.Answer, dto.IssueAltitudeFt))];
}
