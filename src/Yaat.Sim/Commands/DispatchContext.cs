using System.Collections.Immutable;
using Yaat.Sim.Asdex;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// Bundle of context required to dispatch a command. Passed through
/// <see cref="CommandDispatcher.Dispatch"/> and
/// <see cref="CommandDispatcher.DispatchCompound"/> and any internal helpers
/// that need the scenario's ground layout, weather, aircraft lookup, RNG, or
/// dispatch flags.
///
/// Every property is required — tests and production must construct
/// a context explicitly rather than relying on defaults, so that future context
/// additions break at the compiler instead of silently passing null.
///
/// <para><see cref="Weather"/>, <see cref="FindAircraft"/>, and <see cref="ListAircraft"/> are nullable:
/// commands that need them (currently RFIS / RTIS for live visual acquisition)
/// fail gracefully when they are absent, which is the normal case for tests
/// that don't exercise visual detection.</para>
///
/// <para><see cref="TerminalEmitter"/> is nullable: SAY-class verbs broadcast pilot
/// transmissions through it. Callers running outside a simulation (parser tests,
/// dry-run dispatch) leave it null and the broadcasts are discarded.</para>
///
/// <para><see cref="ArtccConfig"/> is nullable: the CT (contact) command resolves a target
/// position to a frequency through it. Callers without an ARTCC config (parser tests,
/// minimal harnesses) leave it null and CT falls back to the verbatim target callsign for
/// the spoken facility name with no frequency component.</para>
///
/// <para><see cref="PreserveConditionals"/> is true only when a deferred dispatch fires its
/// payload (<see cref="Simulation.SimulationEngine"/> deferred path). A firing deferral is
/// the execution of an already-issued conditional, not a fresh controller command, so its
/// payload must not supersede sibling pending conditionals: it preserves triggered queue
/// blocks and leaves other deferred dispatches intact. Every other dispatch (fresh live
/// command, preset, replay) passes false.</para>
///
/// <para><see cref="IsScenarioScripted"/> is true when the dispatch is not the human student
/// talking: scenario scripting (a preset) or an AI-controller dispatch
/// (<see cref="DispatchOrigin.ControllerAi"/>, derived from the <see cref="AiConnectionId"/>
/// connection id live and on replay). Neither is the student establishing two-way comms, so a
/// successful scripted ground clearance must NOT mark
/// <see cref="AircraftState.HasMadeInitialContact"/> — otherwise a runway-spawn CTO-preset
/// departure, or one cleared by AI Local, would never make its post-takeoff check-in with a
/// student radar position. Human-origin live and replayed commands pass false (they
/// additionally record contact via
/// <see cref="Pilot.PilotInitialContactEligibility.RegisterControllerContact"/>). A deferred
/// payload inherits the value from the deferral that produced it (a preset WAIT/BEHIND stays
/// scripted; a reaction-delay deferral carries its command's origin).</para>
///
/// <para><see cref="SessionStartUtc"/> is the instant t=0 of <see cref="ScenarioElapsedSeconds"/> is
/// anchored to (<see cref="Simulation.SimScenarioState.SessionStartUtc"/>); the two together give the
/// session clock a dispatch answers with, so a verb whose reply carries a time of day (SAYEXIT's exit-fix
/// estimate) reads the same clock on a replay as it did live. Callers outside a scenario pass
/// <see cref="Simulation.SimScenarioState.ProcessDayUtc"/>.</para>
/// </summary>
public sealed record DispatchContext
{
    public required AirportGroundLayout? GroundLayout { get; init; }

    public required Random Rng { get; init; }

    public required WeatherProfile? Weather { get; init; }

    public required Func<string, AircraftState?>? FindAircraft { get; init; }

    public required Func<IReadOnlyList<AircraftState>>? ListAircraft { get; init; }

    public required bool ValidateDctFixes { get; init; }

    /// <summary>Which runway crossings the scenario pre-clears (<see cref="SimScenarioState.AutoCrossRunwayMode"/>).</summary>
    public required AutoCrossRunwayMode AutoCrossRunwayMode { get; init; }

    public required bool SoloTrainingMode { get; init; }

    /// <summary>
    /// The scenario's <see cref="Simulation.SimScenarioState.SoloRpoCommandsAllowed"/> development flag: lets solo training
    /// accept the RPO-only commands it otherwise refuses.
    /// </summary>
    public required bool SoloRpoCommandsAllowed { get; init; }

    public required bool RpoShowPilotSpeech { get; init; }

    public required Action<TerminalEntry>? TerminalEmitter { get; init; }

    /// <summary>
    /// Arms the read-back gate of a frequency (the third argument, its key) for the read-backs the aircraft has queued since the
    /// set taken before (<see cref="Simulation.PreDispatchCapture.PendingReadbacks"/>). A queued block calls it when the command
    /// queue fires it, which no post-dispatch bookkeeping sees. Null where no engine supplies it (a test harness), in a dry run
    /// and for a scenario preset's dispatch.
    /// </summary>
    public required Action<AircraftState, IReadOnlySet<PilotTransmission>, string>? AwaitReadbacks { get; init; }

    /// <summary>
    /// Called when a CT, MON or FCA sets the frequency the aircraft's pilot is tuned to. A fired reaction delay reads it to learn
    /// whether its contact happened. Null everywhere else, and in a dry run.
    /// </summary>
    public required Action<AircraftState>? PilotRetuned { get; init; }

    public required ArtccConfigRoot? ArtccConfig { get; init; }

    /// <summary>
    /// The room's live ASDE-X Safety Logic configuration per facility (<see cref="SimScenarioState.AsdexSafetyLogicConfigs"/>),
    /// <see cref="AsdexSafetyLogicSeed.Empty"/> outside a scenario. The runway-occupancy advisories stand down only where it
    /// has occupied-runway alerting live (<see cref="AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive"/>).
    /// </summary>
    public required ImmutableSortedDictionary<string, AsdexSafetyLogicConfig> AsdexSafetyLogicConfigs { get; init; }

    /// <summary>The room's towered airports (<see cref="SimScenarioState.ToweredAirports"/>); empty reads every airport as untowered.</summary>
    public required ToweredAirports ToweredAirports { get; init; }

    /// <summary>The room's active runways (<see cref="SimScenarioState.ActiveRunways"/>); empty when it names none.</summary>
    public required ActiveRunways ActiveRunways { get; init; }

    public required double ScenarioElapsedSeconds { get; init; }

    public required DateTime SessionStartUtc { get; init; }

    public required bool PreserveConditionals { get; init; }

    public required bool IsScenarioScripted { get; init; }

    /// <summary>
    /// True when an AI controller issued the dispatch (<see cref="DispatchOrigin.ControllerAi"/>); <see cref="IsScenarioScripted"/> is
    /// then true as well. It tells an AI position's transfer, which retunes the pilot (<see cref="ContactCommandHandler"/>), from a
    /// scenario preset's, which does not. A deferred payload or a queued block inherits it from the dispatch that produced it.
    /// </summary>
    public required bool IsControllerAi { get; init; }

    /// <summary>
    /// The facility a callsign naming positions in several facilities (<c>CT OAK_TWR</c>, listed under NCT and O90)
    /// resolves in: the issuing identity's, else the student's; null picks the first in the config.
    /// </summary>
    public required string? FacilityHint { get; init; }

    /// <summary>
    /// The student's position (<see cref="Simulation.SimScenarioState.StudentPosition"/>), null when the room has no student or
    /// the context is built outside an engine; read to ask whether the pilot has left the student's frequency
    /// (<see cref="AircraftState.IsTunedAwayFrom"/>).
    /// </summary>
    public required TrackOwner? StudentPosition { get; init; }

    /// <summary>
    /// The scenario's resolved positions (<see cref="Simulation.SimScenarioState.AtcPositions"/>), empty outside a scenario; those
    /// with <c>AutoConnect</c> are online. <see cref="FacilityWordResolver"/> reads them to tell apart two positions of one kind:
    /// they are part of the recording, which AI staffing and CRC presence are not.
    /// </summary>
    public required IReadOnlyList<ResolvedAtcPosition> AtcPositions { get; init; }

    /// <summary>
    /// The position a scenario preset acts as, resolved from its leading <c>AS {tcp}</c>
    /// (<see cref="Simulation.PresetActingAs"/>), or the one a deferred preset payload carries to its fire time
    /// (<see cref="DeferredDispatch.ActingAs"/>), or the issuer of a controller's typed line (the action router's aviation
    /// arm), which a deferral the line creates carries to its fire time; null for every other dispatch and for a preset
    /// that names none. The preset, deferred-dispatch and aviation-arm context builders set it.
    /// </summary>
    public TrackOwner? ActingAs { get; init; }

    /// <summary>
    /// The engine's ground layout for an airport id, which a destination change (<c>APT</c>) on an airborne aircraft not
    /// low over its current field switches it to; null where no engine supplies one (a test harness), and the layout then
    /// stays as it is.
    /// </summary>
    public required Func<string, AirportGroundLayout?>? LayoutForAirport { get; init; }

    /// <summary>
    /// The spoken-wording context a handler-built pilot transmission (the CT and FCA readbacks) uses for an aircraft:
    /// the engine's live band, seed, second and abbreviation draws when a pilot is answering, else
    /// <see cref="PilotSpeechContext.Canonical"/>. Read before the controller's transmission is counted on the frequency.
    /// </summary>
    public required Func<AircraftState, PilotSpeechContext> SpeechContextFor { get; init; }

    /// <summary>
    /// The engine's scripted route (<see cref="Simulation.SimulationEngine"/>'s <c>ApplyScriptedArm</c>) for a room-wide squawk a
    /// chain carries (<see cref="CompoundPolicy.IsChainableGlobal"/>), acting as the identity the context was built for; it records
    /// nothing. Null outside an engine-built context (a test harness), where such a chain is refused as
    /// "<c>{verb} cannot be part of a chained command</c>". The dry run replaces it with one that answers success without
    /// running the body.
    /// </summary>
    public required Func<ParsedCommand, AircraftState, CommandResult>? ScriptedArm { get; init; }

    /// <summary>
    /// The id of the transmission being dispatched: <see cref="CommandDispatcher.DispatchCompound"/> takes one for every
    /// transmission from the aircraft's <see cref="CommandQueue.NextTransmissionId"/> (a refused one hands it back), and a
    /// queued block puts its own back when it fires. 0 only outside a dispatch. Not required, unlike the rest of the record:
    /// only the dispatcher sets it.
    /// </summary>
    public int TransmissionId { get; internal init; }

    /// <summary>
    /// The transmission a firing deferral was given in (<see cref="DeferredDispatch.GivenInTransmission"/>), or the one a block it
    /// queued carries (<see cref="CommandBlock.GivenInTransmission"/>); null for any other dispatch.
    /// </summary>
    public int? GivenInTransmission { get; internal init; }

    /// <summary>
    /// The deferrals the engine has taken off the aircraft while one of them fires (those still counting down, those to fire after
    /// it), which a command that ends earlier instructions must reach too. The lists are the engine's own. Empty for any other
    /// dispatch, in a dry run and for a block fired from the queue.
    /// </summary>
    internal IReadOnlyList<List<DeferredDispatch>> DeferralsSetAside { get; init; } = [];

    /// <summary>
    /// The transmission in which the controller gave what is being dispatched: earlier than <see cref="TransmissionId"/> for the
    /// payload of a deferral. It orders two instructions by when they were given.
    /// </summary>
    internal int GivenTransmissionId => GivenInTransmission ?? TransmissionId;

    /// <summary>
    /// The runways a <c>CROSS</c> (runways named, no hold short) cleared earlier in the transmission than the command being
    /// applied, or null when none did. It has two sources: a CROSS earlier in the same
    /// block (set per command as the block applies) or in an earlier block (set when the block is built and carried on it,
    /// <see cref="CommandBlock.CrossingsClearedInTransmission"/>, through a snapshot, a split or a wait for the release). A takeoff
    /// or line-up clearance at a taxiway hold short crosses exactly these on its implicit taxi; any other crossing still needs
    /// clearing.
    /// </summary>
    public IReadOnlyList<string>? CrossingsClearedInTransmission { get; internal init; }

    /// <summary>
    /// The runways every <c>CROSS</c> applied earlier in the transmission cleared, whatever its form: bare, with a hold short or
    /// naming a taxiway too. Null when none did. Filled from the results of the CROSS commands as they apply and carried to later
    /// blocks on <see cref="CommandBlock.RunwaysCrossedInTransmission"/>. A TAXI, TAXIAUTO or RTAXI clears them on its new route; a
    /// takeoff or line-up clearance reads <see cref="CrossingsClearedInTransmission"/> instead.
    /// </summary>
    public IReadOnlyList<string>? RunwaysCrossedInTransmission { get; internal init; }

    /// <summary>
    /// True when a <c>HOLD</c> was given after what is being dispatched, while it waited in a deferral
    /// (<see cref="DeferredDispatch.GivenBeforeHold"/>) or in the queue (<see cref="CommandBlock.GivenBeforeHold"/>): a <c>CROSS</c> then
    /// clears its crossing and leaves the HOLD standing.
    /// </summary>
    public bool GivenBeforeHold { get; internal init; }

    /// <summary>
    /// True when a takeoff or line-up clearance follows the command being applied in its transmission, later in its block or in
    /// a later block. A <c>CROSS</c> at a taxiway hold short then installs nothing: that clearance carries its runways
    /// (<see cref="CrossingsClearedInTransmission"/>). A later block's clearance is set when the block is built and carried on it
    /// (<see cref="CommandBlock.CrossFeedsFollowingClearance"/>), through a snapshot or a split.
    /// </summary>
    public bool CrossFeedsFollowingClearance { get; internal init; }

    /// <summary>
    /// The altitude (feet) the first altitude assignment later in the command's own block assigns (a CM, DM, forced altitude
    /// or expedite to an altitude), or null when none follows. A speed or Mach in the block is judged against it in place of
    /// the altitude assigned before the block: a comma block carries no "then", so the order is the pilot's (AIM 4-4-12.e;
    /// 7110.65 §5-7-2.c).
    /// </summary>
    public int? AltitudeAssignedLaterInBlock { get; internal init; }

    /// <summary>
    /// The altitude (feet) the last altitude assignment later in the command's own block assigns, or null when none follows:
    /// the altitude the aircraft is assigned once the block is applied, which a REPORT REACHING / LEAVING is judged against
    /// (<c>REPORT REACHING 050, CM 090, CM 070</c> is judged at 7,000).
    /// </summary>
    public int? LastAltitudeAssignedLaterInBlock { get; internal init; }

    /// <summary>
    /// The altitude (feet) the last CM, DM, forced altitude or expedite to an altitude later in the command's own block assigns
    /// (<see cref="HoldLegAltitude.LastAssignedFt"/>; a PA does not count), or null when none
    /// follows: the altitude a <c>HOLDP</c> in the block is held at, which its standard leg is judged at
    /// (<see cref="HoldLegAltitude"/>; <c>HOLDP SUNOL 184 R, DM 150</c> from 10,000 flies 1½-minute legs).
    /// </summary>
    public int? HoldAltitudeLaterInBlock { get; internal init; }

    /// <summary>
    /// True when a taxi clearance, a RES that goes on with one or a CROSS stands before the command being applied in its own block. Set per
    /// command as the block applies.
    /// </summary>
    internal bool FollowsATaxiInItsBlock { get; init; }

    /// <summary>
    /// True when the command being applied waited for a condition: the payload of a WAIT, WAITD or BEHIND, or a block the queue fires. Nobody
    /// reads its result line then.
    /// </summary>
    internal bool FiresOnACondition { get; init; }

    /// <summary>
    /// The hold shorts behind the command being applied in its own block, when that block waited for a condition
    /// (<see cref="FiresOnACondition"/>); empty otherwise. Set per command as the block applies.
    /// </summary>
    internal IReadOnlyList<HoldShortTarget> HoldShortsBehindIt { get; init; } = [];

    /// <summary>
    /// The pilot's answers to the REPORT REACHING / LEAVING requests in the transmission's first block, one per report (by
    /// trigger and altitude), decided at issue and carried by the reaction delay now firing
    /// (<see cref="DeferredDispatch.ReportPledges"/>); the handler obeys them. Empty in every later block
    /// (<see cref="CommandDispatcher"/> drops them there) and in every other dispatch.
    /// </summary>
    public IReadOnlyList<ReportPledge> ReportPledges { get; internal init; } = [];

    /// <summary>
    /// Who answers pilot calls this session (<see cref="SimScenarioState.PilotContacts"/>), <see cref="PilotContactRoster.Empty"/>
    /// outside a scenario: a pilot answer said at once is routed by it (<see cref="PilotReportRouting.From(DispatchContext)"/>), as
    /// the report pass routes its calls.
    /// </summary>
    public PilotContactRoster PilotContacts { get; internal init; } = PilotContactRoster.Empty;

    /// <summary>
    /// The commands of the transmission's first block when the pilot's readback answers a REPORT REACHING / LEAVING among them
    /// (<see cref="PilotProactive.IsAnsweredAtIssue"/>) and they apply as the transmission is issued, or when its reaction delay
    /// fires carrying those answers (<see cref="ReportPledges"/>); else null. Set once per transmission by
    /// <see cref="CommandDispatcher.DispatchCompound"/> and matched by reference, so a REPORT in a later block, a block peeled
    /// off ahead of it or a block queued for later is never in it. For a REPORT in it the handler obeys the pledge and says
    /// nothing of its own; for any other it says an answer other than the wilco at once.
    /// </summary>
    public IReadOnlyList<ParsedCommand>? ReportsAnsweredByReadback { get; internal init; }

    /// <summary>
    /// The session clock at this dispatch: the record's mirror of <see cref="Simulation.SimScenarioState.SimTimeUtc"/>,
    /// for the verbs whose answer carries a time of day.
    /// </summary>
    public DateTime SessionNowUtc => SessionStartUtc.AddSeconds(ScenarioElapsedSeconds);

    /// <summary>
    /// Whether an RPO-only command (FOLLOWF, CVAF, RFISF, RTISF, CLANDF) is refused: in solo training, unless the
    /// scenario's <see cref="SoloRpoCommandsAllowed"/> flag lets it through.
    /// </summary>
    public bool RefusesRpoOnly => SoloTrainingMode && !SoloRpoCommandsAllowed;
}
