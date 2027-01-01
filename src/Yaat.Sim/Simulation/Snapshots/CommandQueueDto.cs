using System.Text.Json.Serialization;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation.Snapshots;

public sealed class CommandQueueDto
{
    public required List<CommandBlockDto> Blocks { get; init; }

    // Written as the index of the first block not passed (CommandBlockDto.IsPassed); an older snapshot carries only this,
    // and every block ahead of it restores as passed.
    public required int CurrentBlockIndex { get; init; }

    // The aircraft's transmission counter. Additive, no schema bump: 0 (omitted) before its first transmission and in
    // older snapshots.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LastTransmissionId { get; init; }
}

public sealed class CommandBlockDto
{
    public BlockTriggerDto? Trigger { get; init; }
    public required List<TrackedCommandDto> Commands { get; init; }
    public required bool IsApplied { get; init; }
    public required bool TriggerMet { get; init; }
    public required double TriggerClosestApproach { get; init; }
    public required bool TriggerMissed { get; init; }
    public bool TriggerCrossingObserved { get; init; }

    // Latch for the OTG condition's AfterCycleTerminator trigger. Defaults false so older snapshots —
    // and every block with a different trigger — deserialize as "no terminator seen yet".
    public bool TriggerTerminatorObserved { get; init; }

    /// <summary>
    /// The departure-turn-gate trigger's initial-climb latch (<see cref="CommandBlock.TriggerClimbObserved"/>). Defaults false,
    /// so an older snapshot reads as "no initial climb seen yet".
    /// </summary>
    public bool TriggerClimbObserved { get; init; }

    /// <summary>
    /// Latitude of the departure end a VFR departure-turn-gate trigger waits to pass (<see cref="CommandBlock.TriggerDepartureEnd"/>);
    /// null with no departure end, as in an older snapshot.
    /// </summary>
    public double? TriggerDepartureEndLat { get; init; }

    /// <summary>Longitude of that departure end (<see cref="CommandBlock.TriggerDepartureEnd"/>); null with no departure end.</summary>
    public double? TriggerDepartureEndLon { get; init; }

    /// <summary>
    /// The runway's true course at that departure end, in degrees (<see cref="CommandBlock.TriggerDepartureEnd"/>); null with no
    /// departure end.
    /// </summary>
    public double? TriggerDepartureEndCourseDeg { get; init; }

    /// <summary>
    /// The departure-turn-gate trigger's pattern-exit latch (<see cref="CommandBlock.TriggerPatternExitObserved"/>). Defaults
    /// false, so an older snapshot reads as "no pattern exit seen yet".
    /// </summary>
    public bool TriggerPatternExitObserved { get; init; }
    public required bool IsWaitBlock { get; init; }
    public required double WaitRemainingSeconds { get; init; }
    public required double WaitRemainingDistanceNm { get; init; }

    /// <summary>
    /// Whether the block's WAIT/WAITD countdown is running (<see cref="CommandBlock.IsWaitCounting"/>), display-only so a
    /// restore that lands on a snapshot shows the same countdown as before it. Additive, no schema bump: false (omitted)
    /// in older snapshots, read as not counting.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsWaitCounting { get; init; }

    public required string Description { get; init; }
    public required string NaturalDescription { get; init; }
    public string? SourceCommandText { get; init; }
    public int Dimensions { get; init; }

    // Track commands (HO/TRACK/DROP/…) in a queued block are dispatched through the track engine at
    // trigger-fire time, not through CommandDispatcher.ApplyCommand. HasTrackCommand flags such blocks so
    // SimulationEngine.ProcessTriggeredTrackBlocks knows to route them; TrackApplied guards against
    // re-dispatch (and survives snapshot restore). Both default false so older snapshots — and blocks
    // with no track command — are simply skipped.
    public bool HasTrackCommand { get; init; }
    public bool TrackApplied { get; init; }

    // Flags a queued block that carries a DeleteCommand (ONHS DEL, CROSS 28R; DEL, AT FIXIE DEL) so
    // NODEL can strip it and the server can show the datablock "*" marker. Serialized because
    // ParsedCommands is not: a restored queue would otherwise hold an invisible, uncancellable delete.
    // Defaults false so older snapshots deserialize as blocks with no pending delete.
    public bool HasDeleteCommand { get; init; }

    // Whether the dispatch that created this queued block was scenario-scripted (a preset or an AI
    // position, not the student). Serialized because the restored ApplyAction is rebuilt from a fresh
    // DispatchContext: without the flag a preset queued behind a trigger fires as if the instructor
    // issued it. Defaults false so older snapshots deserialize as not scripted.
    public bool IsScenarioScripted { get; init; }

    // Whether an AI controller's dispatch created this queued block, so a queued AI CT still retunes the pilot after a restore.
    // Optional — defaults false so older snapshots deserialize as not AI.
    public bool IsControllerAi { get; init; }

    // The resolved facility hint of the dispatch that created this block (the issuing position's facility, else the
    // student position's), so a restored block's CT resolves a callsign in the issuing facility. Additive, no schema
    // bump: null (omitted) in older snapshots, falling back to the student position's facility as before.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FacilityHint { get; init; }

    // The transmission that queued this block, so a restored block's rebuilt ApplyAction stamps the same id.
    // Additive, no schema bump: 0 (omitted) in older snapshots.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TransmissionId { get; init; }

    // The transmission the block's deferral was given in. Additive, no schema bump: null (omitted) for a block queued without one
    // and in older snapshots, which then counts as given in TransmissionId.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? GivenInTransmission { get; init; }

    // Whether the queue has advanced past this block. Additive, no schema bump: false (omitted) in older snapshots, which
    // restore the blocks ahead of CommandQueueDto.CurrentBlockIndex as passed.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPassed { get; init; }

    // Whether a JRADO, JRADI, JAWY or DEPART dispatch inserted this block behind itself as its follow-on; a block the controller
    // typed is never one. Additive, no schema bump: false (omitted) in older snapshots, whose follow-ons restore as conditionals.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNavigationFollowUp { get; init; }

    // Whether a direct or CFIX ahead of this block in its transmission has finished at its typed fix. Additive, no schema bump:
    // false (omitted) in older snapshots.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FollowsFinishedDirect { get; init; }

    // The runways a CROSS earlier in that transmission cleared, which a takeoff or line-up clearance here crosses on its
    // implicit taxi. Additive, no schema bump: null (omitted) in older snapshots.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? CrossingsClearedInTransmission { get; init; }

    // Whether a takeoff or line-up clearance follows in a later block of that transmission, so a CROSS here at a taxiway hold
    // short installs nothing. Additive, no schema bump: false (omitted) in older snapshots.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CrossFeedsFollowingClearance { get; init; }

    // The runways every CROSS applied ahead of this block in that transmission cleared, whatever its form, which a TAXI here
    // clears on its new route. Additive, no schema bump: null (omitted) in older snapshots.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RunwaysCrossedInTransmission { get; init; }

    // Whether a HOLD was given after this block was queued, so a CROSS here does not end it. Additive, no schema bump: false
    // (omitted) in older snapshots.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GivenBeforeHold { get; init; }
}

public sealed class TrackedCommandDto
{
    public required int Type { get; init; }
    public required bool IsComplete { get; init; }

    // The last typed fix of an applied direct or CFIX, at which it is finished. Additive, no schema bump: null (omitted) for any
    // other command and in older snapshots, whose directs finish when the route is flown.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CompletesAtFix { get; init; }

    // Whether the aircraft has reached that fix. Additive, no schema bump: false (omitted) until then, and in older snapshots,
    // which hold no CompletesAtFix either.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasReachedFix { get; init; }
}

public sealed class BlockTriggerDto
{
    public required int Type { get; init; }
    public double? Altitude { get; init; }
    public string? FixName { get; init; }
    public double? FixLat { get; init; }
    public double? FixLon { get; init; }

    /// <summary>
    /// The trigger's true bearing from the fix in whole degrees (<see cref="BlockTrigger.TrueRadial"/>). <c>set</c> so the
    /// V33→V34 migration step can fill it from <see cref="LegacyRadial"/>.
    /// </summary>
    public int? TrueRadial { get; set; }

    /// <summary>
    /// The magnetic radial as the controller issued it, null for a trigger no controller radial produced
    /// (<see cref="BlockTrigger.IssuedRadial"/>). <c>set</c> so the V33→V34 migration step can fill it from <see cref="LegacyRadial"/>.
    /// </summary>
    public int? IssuedRadial { get; set; }

    /// <summary>
    /// Before V34: the trigger's radial, as the engine then compared it (a true bearing from the fix). Read only by
    /// <see cref="SnapshotSchemaMigrator"/> to fill <see cref="TrueRadial"/> (and <see cref="IssuedRadial"/> for an FRD trigger),
    /// which then nulls it so a rewritten snapshot drops it; never written.
    /// </summary>
    [JsonPropertyName("Radial")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyRadial { get; set; }

    public int? DistanceNm { get; init; }
    public double? TargetLat { get; init; }
    public double? TargetLon { get; init; }
    public string? TargetCallsign { get; init; }
    public double? DistanceFinalNm { get; init; }

    public int? GroundKind { get; init; }
    public int? GroundNodeId { get; init; }
    public string? GroundTaxiwayName { get; init; }
    public string? GroundEntityToken { get; init; }

    /// <summary>
    /// The runways an <c>AfterRunwayCrossing</c> trigger behind a <c>FOLLOWG</c> follower's pre-clearance waits for the follow to be
    /// done with (<see cref="BlockTrigger.FollowCrossingRunways"/>). Null for a taxi <c>CROSS</c>'s trigger and in snapshots before V40.
    /// </summary>
    public List<string>? FollowCrossingRunways { get; init; }
}

public sealed class DeferredDispatchDto
{
    public required double RemainingSeconds { get; init; }
    public required double RemainingDistanceNm { get; init; }
    public required bool IsDistanceBased { get; init; }
    public string? GiveWayTarget { get; init; }
    public string? SourceText { get; init; }

    // Optional — defaults false so older snapshots deserialize as controller-authored WAIT/BEHIND
    // deferrals (predates the command-run delay).
    public bool IsReactionDelay { get; init; }

    // Optional — defaults false so older snapshots deserialize as live/controller-origin deferrals.
    public bool IsScenarioScripted { get; init; }

    // Whether an AI controller's dispatch created the deferral, so a waited AI CT still retunes the pilot after a restore.
    // Optional — defaults false so older snapshots deserialize as not AI.
    public bool IsControllerAi { get; init; }

    /// <summary>
    /// Whether this reaction delay marked its pilot as told to leave (<see cref="DeferredDispatch.MarkedToldToLeave"/>). Written
    /// only when true, so a snapshot with none serializes as before; absent, it restores false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MarkedToldToLeave { get; init; }

    /// <summary>
    /// A reaction delay's REPORT REACHING / LEAVING answers, one per report (<see cref="DeferredDispatch.ReportPledges"/>).
    /// Written only when there is one, so a snapshot with none serializes as before; absent, the deferral restores with none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ReportPledgeDto>? ReportPledges { get; init; }

    /// <summary>
    /// The commands issued during a reaction delay that supersede part of it (<see cref="DeferredDispatch.OvertakenBy"/>), in
    /// issue order. Written only when there is one, so a snapshot with none serializes as before; absent, it restores with none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OvertakeDto>? OvertakenBy { get; init; }

    /// <summary>
    /// The position the deferral's payload acts as (<see cref="DeferredDispatch.ActingAs"/>). Written only when there is one,
    /// so a snapshot with none serializes as before; absent, the deferral restores with no acting identity.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrackOwnerDto? ActingAs { get; init; }

    /// <summary>
    /// The transmission the deferral was given in (<see cref="DeferredDispatch.GivenInTransmission"/>). Additive, no schema bump:
    /// null (omitted) in older snapshots, whose payload then counts as given when it fires.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? GivenInTransmission { get; init; }

    /// <summary>
    /// What cuts have left of the payload <see cref="SourceText"/> parses to, block by block
    /// (<see cref="DeferredDispatch.KeptOfPayload"/>). Additive, no schema bump: null (omitted) for an uncut deferral and in older
    /// snapshots, whose payload is then the whole text.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<KeptOfBlockDto>? KeptOfPayload { get; init; }

    /// <summary>
    /// The facility hint the deferral was created under (<see cref="DeferredDispatch.FacilityHint"/>). Additive, no schema
    /// bump: null (omitted) in older snapshots and for scripted deferrals, falling back to the student position's facility.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FacilityHint { get; init; }

    /// <summary>
    /// The pilot request a reaction-delayed command answered (<see cref="DeferredDispatch.ClosedRequest"/>). Additive, no schema
    /// bump: null (omitted) when it answered none and in older snapshots, whose refusal then reopens nothing.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClosedPilotRequestDto? ClosedRequest { get; init; }

    /// <summary>
    /// Whether a HOLD was given after this deferral (<see cref="DeferredDispatch.GivenBeforeHold"/>). Additive, no schema bump: false
    /// (omitted) when none was and in older snapshots.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GivenBeforeHold { get; init; }
}

/// <summary>One block of <see cref="DeferredDispatchDto.KeptOfPayload"/> (<see cref="KeptOfBlock"/>).</summary>
public sealed class KeptOfBlockDto
{
    /// <summary>How many commands the block parsed to; a text that parses to another count restores without its on-the-go blocks.</summary>
    public required int CommandCount { get; init; }

    /// <summary>The indices of the commands that stay; null (omitted) for a block that went whole.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? Indices { get; init; }
}

/// <summary>
/// A pilot request closed by a command inside its reaction delay (<see cref="Pilot.ClosedPilotRequest"/>), and what the aircraft
/// remembered before the command (<see cref="Pilot.PilotAnswerMemory"/>).
/// </summary>
public sealed class ClosedPilotRequestDto
{
    public required int Kind { get; init; }
    public required double LastRequestedAtSeconds { get; init; }
    public required int StateBefore { get; init; }
    public double? ClearanceObtainedAtSeconds { get; init; }
    public double? ExpectedApproachAdvisedAtSeconds { get; init; }
    public double? DescentClearedAtSeconds { get; init; }
    public int DescentRequestCap { get; init; }
    public double? DescentRequestCappedAtSeconds { get; init; }
}

/// <summary>A command that overtakes one still inside its reaction delay (<see cref="Commands.Overtake"/>).</summary>
public sealed class OvertakeDto
{
    public required CommandDimension QueueAxes { get; init; }
    public required CommandDimension WaitAxes { get; init; }
    public required string By { get; init; }

    /// <summary>The overtaking command's block descriptions: a lost block among them was re-issued, so it is not reported.</summary>
    public required List<string> ByBlocks { get; init; }

    /// <summary>The overtaking command's unconditional commands, described, for the same test command by command.</summary>
    public required List<string> ByCommands { get; init; }

    /// <summary>
    /// Whether the overtaking command had already taken effect, so the overtaken one's immediate part is cut too
    /// (<see cref="Commands.Overtake.CutsImmediatePart"/>). Additive, no schema bump: false (omitted) in older snapshots.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CutsImmediatePart { get; init; }

    /// <summary>
    /// The axes the overtaking command takes from behind the running leg when it flies that leg on
    /// (<see cref="Commands.Overtake.KeptLegAxes"/>). Additive, no schema bump: null (omitted) in older snapshots.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CommandDimension? KeptLegAxes { get; init; }

    /// <summary>
    /// Whether the overtaking command goes around and leaves the on-the-go blocks to it
    /// (<see cref="Commands.Overtake.KeepsOnTheGo"/>). Additive, no schema bump: false (omitted) in older snapshots.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepsOnTheGo { get; init; }
}

/// <summary>A reaction delay's REPORT REACHING / LEAVING answer (<see cref="Yaat.Sim.ReportPledge"/>).</summary>
public sealed class ReportPledgeDto
{
    public required ReportTrigger Trigger { get; init; }
    public required int AltitudeFt { get; init; }
    public required PilotProactive.ReportAltitudeAnswer Answer { get; init; }
    public required double IssueAltitudeFt { get; init; }
}
