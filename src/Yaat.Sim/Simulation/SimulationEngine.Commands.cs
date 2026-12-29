using Microsoft.Extensions.Logging;
using Yaat.Sim.Asdex;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Tdls;
using Yaat.Sim.Situation;
using Yaat.Sim.Training;

namespace Yaat.Sim.Simulation;

/// <summary>
/// What <see cref="SimulationEngine.ApplyPostDispatch"/> needs that must be taken <em>before</em> a dispatch runs: the
/// Class B the pilot was waiting on (a pattern entry or approach clearance replaces the boundary hold it reads), and the
/// read-backs the aircraft already had pending. The post-dispatch step arms the frequency's read-back gate only for a
/// read-back the dispatch itself queued — one pending afterwards that is not in <paramref name="Readbacks"/> — so a
/// read-back a pilot queued on its own neither arms the gate nor satisfies the one armed for an instruction's read-back.
/// The set compares transmissions by reference, since <see cref="PilotTransmission"/> is a value-equal record.
/// </summary>
/// <param name="BravoWait">The Class B the pilot was waiting on before the dispatch.</param>
/// <param name="Readbacks">The read-backs pending for the aircraft when the dispatch began.</param>
/// <param name="FrequencyKey">
/// The frequency the aircraft was tuned to when the dispatch began (<see cref="SimulationWorld.FrequencyKeyFor"/>): the one
/// an AI-controller instruction is spoken on, and its read-back too, even when the instruction retunes the pilot. A
/// <see cref="DispatchOrigin.Human"/> instruction is spoken on the student's frequency instead
/// (<see cref="SimulationEngine.ApplyPostDispatch"/>).
/// </param>
/// <param name="IssuedByStudent">
/// The host's issue-time verdict that the issuer is the solo-training student (<see cref="ArmContext.IssuedByStudent"/>): only
/// a command not judged someone else's (true, or null when no host decided it: an older recording, a bare-engine send)
/// is recorded as the student's for scoring.
/// </param>
public sealed record PreDispatchCapture(
    BravoClearanceWait? BravoWait,
    IReadOnlySet<PilotTransmission> Readbacks,
    string FrequencyKey,
    bool? IssuedByStudent
)
{
    /// <summary>The AI position that gives the command, or null for a person's.</summary>
    public string? AiPositionId { get; init; }

    /// <summary>Takes the captures for <paramref name="aircraft"/>: what the dispatch is about to change behind it.</summary>
    /// <param name="aircraft">The aircraft about to be dispatched to.</param>
    /// <param name="issuedByStudent">The issuer verdict of the action (<see cref="ArmContext.IssuedByStudent"/>).</param>
    /// <returns>The captures.</returns>
    public static PreDispatchCapture BeforeDispatch(AircraftState aircraft, bool? issuedByStudent) =>
        new(
            ImplicitBravoClearance.CaptureWait(aircraft),
            PendingReadbacks(aircraft),
            SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition),
            issuedByStudent
        );

    /// <summary>The read-backs <paramref name="aircraft"/> has queued and not yet sent, compared by reference.</summary>
    /// <param name="aircraft">The aircraft whose queue is read.</param>
    /// <returns>The set of those read-backs.</returns>
    public static IReadOnlySet<PilotTransmission> PendingReadbacks(AircraftState aircraft) =>
        new HashSet<PilotTransmission>(
            aircraft.PendingPilotTransmissions.Where(t => t.Kind == PilotTransmissionKind.Readback),
            ReferenceEqualityComparer.Instance
        );
}

/// <summary>
/// What a successful dispatch changes in the pilot's readback about Class B: the implicit clearance it granted
/// (<see cref="ImplicitBravoClearance.TryGrant"/>), the vector or direct that takes the pilot into a Class B it is told to
/// remain outside (<see cref="ImplicitBravoClearance.FindRemainOutsideConflict"/>), whose clause is the advisory, and the
/// Class B a landing clearance's cleared path enters uncleared (<see cref="PilotProactive.FindDispatchBravoAdvisory"/>),
/// which the solo pilot reads back as "that'll take us into the bravo".
/// </summary>
/// <param name="Grant">How the pilot words the clearance it took, or null when none was granted.</param>
/// <param name="NotCleared">The instruction whose clause the pilot reads back as the "we're not cleared" advisory, or null.</param>
/// <param name="Advisory">The Class B the cleared path enters uncleared, or null; never set beside a grant or a NotCleared clause.</param>
internal sealed record BravoReadback(BravoClearanceWording? Grant, ParsedCommand? NotCleared, PilotProactive.BravoDispatchAdvisory? Advisory)
{
    /// <summary>No grant and no advisory.</summary>
    public static BravoReadback None { get; } = new(null, null, null);
}

// Command entry points and the aircraft mutations they drive. Routing is the ActionRouter's (Simulation/Actions/);
// this file holds the entry points that call it and the bodies its aviation arm shares with every run kind.
public sealed partial class SimulationEngine
{
    /// <summary>
    /// A controller command from the standalone engine's one controller (a test, the solo client), routed through
    /// <see cref="Actions"/> under <see cref="LocalConnectionId"/> and recorded when the run records.
    /// </summary>
    public CommandResult SendCommand(string callsign, string command) =>
        Actions.Issue(new ActionInput(callsign, command, LocalConnectionId, Initials: "", Baked: null)).Result;

    /// <summary>
    /// Dispatches one command from an AI position exactly the way the live server routes a command from that
    /// position's synthetic connection: through <see cref="Actions"/> under <see cref="AiConnectionId"/>, so track verbs
    /// run under the position's identity and aviation verbs under <see cref="DispatchOrigin.ControllerAi"/>. The command
    /// is recorded with the AI connection id, accepted or not, so a recording of an AI-driven session replays it identically.
    /// </summary>
    public CommandResult DispatchAiCommand(AiPositionConfig from, string callsign, string command)
    {
        if (Scenario is null)
        {
            return ActionRefusals.NoScenario();
        }

        return Actions.Issue(new ActionInput(callsign, command, AiConnectionId.Format(from.PositionId), Initials: "AI", Baked: null)).Result;
    }

    /// <summary>
    /// Enqueues <paramref name="compound"/> as a pilot-reaction deferral firing in <paramref name="seconds"/>; the
    /// aircraft begins complying when it fires through <c>ProcessDeferredDispatches</c>. The seconds come from
    /// <see cref="ReactionDelayPolicy.Decide"/> — sampled live, baked on replay. The deferral carries the origin as its
    /// <c>IsScenarioScripted</c> flag, so an AI command that fires after the delay still never marks student contact, and
    /// the dispatch's resolved <paramref name="facilityHint"/>, so a deferred <c>CT</c> resolves a callsign in the issuing facility.
    ///
    /// <para>
    /// This only adds the deferral. The supersede the undelayed dispatch would have done happens just before, when the command is
    /// issued (<see cref="CommandDispatcher.JudgeAtIssue"/>, then <see cref="CommandDispatcher.SupersedeAtIssue"/>, both called by
    /// the aviation arm). Sibling reaction deferrals are kept, so several commands issued in a row still fire in issue order. An
    /// accepted pushback from any origin replaces the aircraft's pending AI-issued pushback deferrals, and an accepted AI hold
    /// position withdraws them, in that same aviation arm after a successful dispatch.
    /// </para>
    /// </summary>
    public static void DeferForReaction(AircraftState aircraft, CompoundCommand compound, double seconds, DispatchOrigin origin, string? facilityHint)
    {
        aircraft.DeferredDispatches.Add(
            new DeferredDispatch(seconds, compound)
            {
                SourceText = compound.SourceText,
                IsReactionDelay = true,
                IsScenarioScripted = origin == DispatchOrigin.ControllerAi,
                IsControllerAi = origin == DispatchOrigin.ControllerAi,
                FacilityHint = facilityHint,
                GivenInTransmission = aircraft.Queue.NextTransmissionId(),
                // The pilot's answer to each first-block REPORT REACHING / LEAVING, decided now: the readback says it and the
                // handler obeys it when the delay fires.
                ReportPledges = PilotProactive.PledgesAtIssue(aircraft, compound),
            }
        );
    }

    /// <summary>The dispatch context for a controller-issued command against <paramref name="aircraft"/> on this engine.</summary>
    internal DispatchContext BuildDispatchContext(AircraftState aircraft, bool isScenarioScripted, bool isControllerAi, string? facilityHint)
    {
        AirportGroundLayout? groundLayout = aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft);
        return new DispatchContext
        {
            GroundLayout = groundLayout,
            Rng = World.Rng,
            Weather = World.Weather,
            FindAircraft = FindAircraft,
            ListAircraft = () => World.GetSnapshot(),
            ValidateDctFixes = Scenario?.ValidateDctFixes ?? true,
            AutoCrossRunwayMode = Scenario?.AutoCrossRunwayMode ?? AutoCrossRunwayMode.Off,
            SoloTrainingMode = Scenario?.SoloTrainingMode ?? false,
            SoloRpoCommandsAllowed = Scenario?.SoloRpoCommandsAllowed ?? false,
            RpoShowPilotSpeech = Scenario?.RpoShowPilotSpeech ?? false,
            TerminalEmitter = AddTerminalEntry,
            AwaitReadbacks = AwaitQueuedReadbacks,
            PilotRetuned = null,
            ArtccConfig = Scenario?.ArtccConfig,
            AsdexSafetyLogicConfigs = Scenario?.AsdexSafetyLogicConfigs ?? AsdexSafetyLogicSeed.Empty,
            ToweredAirports = Scenario?.ToweredAirports ?? ToweredAirports.Empty,
            ActiveRunways = Scenario?.ActiveRunways ?? ActiveRunways.Empty,
            ScenarioElapsedSeconds = Scenario?.ElapsedSeconds ?? 0,
            SessionStartUtc = Scenario?.SessionStartUtc ?? SimScenarioState.ProcessDayUtc,
            PreserveConditionals = false,
            IsScenarioScripted = isScenarioScripted,
            IsControllerAi = isControllerAi,
            FacilityHint = facilityHint ?? Scenario?.StudentPosition?.FacilityId,
            StudentPosition = Scenario?.StudentPosition,
            LayoutForAirport = ResolveAirportLayout,
            SpeechContextFor = ac => DispatchSpeechContextFor(ac, isScenarioScripted),
            PilotContacts = Scenario?.PilotContacts ?? PilotContactRoster.Empty,
            ScriptedArm = ScriptedArmFor(null),
        };
    }

    /// <summary>
    /// <c>TAXIALL</c>: taxis every aircraft at parking to the destination, each through the dispatcher's TAXIAUTO arm
    /// so the pathfinder discovers a route from where that aircraft stands. 7110.65 3-7-2 wants a specific route in a
    /// taxi clearance; the route-less TAXI is honoured only for an aircraft already at the bar (issue #393), which as a
    /// bulk instruction would move nothing. The result counts the aircraft that took the instruction and the ones that
    /// refused it; the command itself succeeds whenever a destination was given.
    /// </summary>
    public CommandResult TaxiAll(TaxiAllCommand taxiAll)
    {
        if ((taxiAll.DestinationRunway is null) && (taxiAll.DestinationParking is null) && (taxiAll.DestinationSpot is null))
        {
            return new CommandResult(false, "TAXIALL requires a destination runway, @parking, or $spot");
        }

        var taxi = new TaxiAutoCommand(taxiAll.DestinationRunway, taxiAll.DestinationParking, taxiAll.DestinationSpot, Expedite: false);
        int taxied = 0;
        int failed = 0;
        foreach (AircraftState aircraft in World.GetSnapshot())
        {
            if (aircraft.Phases?.CurrentPhase is not AtParkingPhase)
            {
                continue;
            }

            CommandResult result = CommandDispatcher.Dispatch(
                taxi,
                aircraft,
                BuildDispatchContext(aircraft, isScenarioScripted: false, isControllerAi: false, facilityHint: null)
            );
            if (result.Success)
            {
                taxied++;
                LogTaxiAllTaxied(aircraft, result);
            }
            else
            {
                failed++;
                _logger.TaxiAllFailed(aircraft.Callsign, result.Message);
            }
        }

        string message = failed > 0 ? $"TAXIALL: {taxied} aircraft taxied, {failed} failed" : $"TAXIALL: {taxied} aircraft taxied";
        return new CommandResult(true, message);
    }

    /// <summary>Logs at Information that TAXIALL taxied <paramref name="aircraft"/>, with the dispatch's message.</summary>
    private void LogTaxiAllTaxied(AircraftState aircraft, CommandResult result) => _logger.TaxiAll(aircraft.Callsign, result.Message);

    /// <summary>
    /// Post-dispatch bookkeeping for a controller-issued command: two-way-comms registration and, in
    /// solo-training mode, evaluator scoring, pending-request resolution, frequency-gate release, the
    /// "unable" response on rejection, and the pilot read-back.
    ///
    /// The router's aviation arm calls this after every dispatch — fresh or recorded — so the post-dispatch state is
    /// sim state on every run kind. Keeping it in one place is what stops the entry points from drifting: the
    /// pending-request resolution and the frequency-gate release once lived only in <see cref="SendCommand"/> and were
    /// therefore dark on the live server, so pilots re-announced "ready for departure" every 120 s forever (issue #307),
    /// and a replay that skipped the read-back gates left its frequency in a state the live session never had.
    ///
    /// Deferred and preset dispatches do not come through here, so they never re-fire read-backs.
    ///
    /// <paramref name="origin"/> decides which of these are the student's: only a
    /// <see cref="DispatchOrigin.Human"/> dispatch registers controller contact and is evaluator-scored;
    /// an AI-controller dispatch still resolves the pilot's pending request, releases the frequency gate,
    /// and gets the read-back / "unable" whenever anyone answers pilots (<c>PilotContacts.AnyAnswering</c>).
    ///
    /// </summary>
    /// <param name="capture">
    /// What had to be taken before the dispatch ran: the Class B the pilot was waiting on (a pattern entry or approach
    /// clearance replaces the boundary hold the grant reads) and the read-backs the aircraft already had pending, which
    /// is how the gate below arms for this dispatch's read-back and not a pilot's own.
    /// </param>
    public void ApplyPostDispatch(
        AircraftState aircraft,
        CompoundCommand compound,
        CommandResult result,
        DispatchOrigin origin,
        PreDispatchCapture capture
    )
    {
        bool soloTrainingMode = Scenario?.SoloTrainingMode ?? false;
        // The pilot-voice side (request resolution, frequency gates, read-backs, "unable") runs whenever someone answers
        // pilots — the solo student or an AI position (identical to solo mode when the AI is off). Student-only
        // bookkeeping — two-way-comms registration and evaluator scoring — never runs for an AI-controller dispatch.
        bool answering = Scenario?.PilotContacts.AnyAnswering ?? false;
        bool human = origin == DispatchOrigin.Human;
        // The student speaks on the student's frequency whatever the pilot is tuned to, so a human instruction is metered
        // and its read-back awaited there; an AI controller speaks on the frequency the pilot was tuned to.
        string frequencyKey = human ? SimulationWorld.DefaultFrequencyKey : capture.FrequencyKey;
        double elapsedSeconds = Scenario?.ElapsedSeconds ?? 0;
        // Whether the controller had acknowledged the pilot's contact before this command, so the read-back to the command
        // that acknowledges it keeps the full callsign: read before the registration below, and false for a compound
        // carrying a STBY/ROGER, whose dispatch has already set the flag.
        bool acknowledgedBefore =
            aircraft.HasControllerAcknowledgedInitialContact
            && !compound.Blocks.SelectMany(b => b.Commands).Any(c => c is AcknowledgePilotContactCommand);

        if (result.Success)
        {
            // The accepted side — the Class B judgement, tuning, controller contact, the solo evaluator's scored command and
            // the read-back — takes the instruction as applied, while the recording and the echo keep the typed source string.
            ApplyAcceptedDispatch(
                aircraft,
                compound,
                result,
                capture,
                new DispatchFlags(human, answering, soloTrainingMode, elapsedSeconds, acknowledgedBefore, frequencyKey, capture.IssuedByStudent)
            );
        }
        else if (answering)
        {
            QueueSoloUnableIfNeeded(aircraft, result);
        }

        // Every read-back this dispatch queued is awaited, whichever site queued it: the applied read-back above — queued when
        // the instruction is issued even if the command itself is only deferred by a reaction delay — the pilot's "unable"
        // after a refused command, a contact/handoff read-back or a pattern-size reply.
        AwaitQueuedReadbacks(aircraft, capture.Readbacks, frequencyKey);
    }

    /// <summary>
    /// Arms the read-back gate of the frequency of <paramref name="frequencyKey"/> for every read-back
    /// <paramref name="aircraft"/> has queued since <paramref name="pendingBefore"/> was taken, when anyone answers pilots. The
    /// gate holds other pilots until that read-back is on air, so none of them can cut in between the instruction and its
    /// read-back. A read-back the pilot had already queued on its own — its own "unable" about an assigned altitude, a re-asked
    /// request — is not a reply to the instruction and arms nothing.
    /// </summary>
    private void AwaitQueuedReadbacks(AircraftState aircraft, IReadOnlySet<PilotTransmission> pendingBefore, string frequencyKey)
    {
        PilotTransmission[] queuedReadbacks =
        [
            .. aircraft.PendingPilotTransmissions.Where(t => (t.Kind == PilotTransmissionKind.Readback) && !pendingBefore.Contains(t)),
        ];
        if ((Scenario?.PilotContacts.AnyAnswering ?? false) && (queuedReadbacks.Length > 0))
        {
            World.ExpectPilotReadback(frequencyKey, queuedReadbacks, Scenario?.ElapsedSeconds ?? 0);
        }
    }

    /// <summary>What <see cref="ApplyPostDispatch"/> knows about a dispatch before it runs the accepted-command side.</summary>
    private readonly record struct DispatchFlags(
        bool Human,
        bool Answering,
        bool SoloTrainingMode,
        double ElapsedSeconds,
        bool AcknowledgedBefore,
        string FrequencyKey,
        bool? IssuedByStudent
    );

    /// <summary>
    /// A successful dispatch's instruction in both views: <see cref="Typed"/> is the compound as parsed, the object a
    /// pilot-reaction deferral holds and the identity checks match, and <see cref="Applied"/> is it with a go-around's
    /// altitude in its block folded into the go-around.
    /// </summary>
    private readonly record struct AcceptedCompounds(CompoundCommand Typed, CompoundCommand Applied);

    /// <summary>
    /// The side of a successful dispatch, in the order each part depends on the one before: the Class B judgement, the
    /// student's tuning and scored command (human dispatch only), the read-back (when anyone answers pilots), then the Class B
    /// request and RPO warning that follow the read-back. All of it reads the one scenario taken at its start, and the parts
    /// that judge, score and read back the instruction take it as applied — a go-around and an altitude in one block are one
    /// go-around — while the reaction-delay checks keep the typed compound the deferral holds.
    /// </summary>
    private void ApplyAcceptedDispatch(
        AircraftState aircraft,
        CompoundCommand compound,
        CommandResult result,
        PreDispatchCapture capture,
        DispatchFlags flags
    )
    {
        var instruction = new AcceptedCompounds(compound, GoAroundAltitudeFold.FoldTransmission(compound).Compound);
        SimScenarioState? scenario = Scenario;
        BravoReadback bravo = BravoReadback.None;
        PilotProactive.BravoDispatchAdvisory? pathAdvisory = null;
        if (scenario is { } judged)
        {
            (bravo, pathAdvisory) = JudgeBravoAtDispatch(aircraft, instruction, capture, judged, flags.SoloTrainingMode);
        }

        if (capture.AiPositionId is { } speaker)
        {
            RememberAiSpeaker(aircraft, speaker, instruction.Applied);
        }

        if (flags.Human)
        {
            TuneOnHumanInstruction(aircraft, instruction);
            RecordStudentCommand(aircraft, instruction.Applied, flags);
        }

        if (flags.Answering)
        {
            AnswerAcceptedCommand(aircraft, instruction, result, flags, bravo);
        }

        if (scenario is { } room)
        {
            RecordBravoDispatchOutcome(aircraft, pathAdvisory, room, flags.SoloTrainingMode, flags.Answering);
        }
    }

    /// <summary>
    /// Records that the AI position <paramref name="positionId"/> has spoken to the aircraft, or forgets it when the instruction is a
    /// <c>CT</c> that sends the aircraft away: its next call there is a first transmission again (7110.65 2-4-8).
    /// </summary>
    private static void RememberAiSpeaker(AircraftState aircraft, string positionId, CompoundCommand instruction)
    {
        if (instruction.Blocks.SelectMany(block => block.Commands).Any(command => command is ContactCommand))
        {
            aircraft.AiSpokenToByPositionIds.Remove(positionId);
        }
        else
        {
            aircraft.AiSpokenToByPositionIds.Add(positionId);
        }
    }

    /// <summary>
    /// What a successful dispatch decides about Class B, in the order the decisions depend on each other: the implicit
    /// clearance it granted (<see cref="ImplicitBravoClearance.TryGrant"/> — first, so a grant suppresses the advisory), the
    /// vector or direct that takes the pilot into a Class B it is told to remain outside
    /// (<see cref="ImplicitBravoClearance.FindRemainOutsideConflict"/>, whose clause is the 7110.65 §7-9-2 NOTE 1 advisory),
    /// and the Class B a landing clearance's cleared path enters uncleared
    /// (<see cref="PilotProactive.FindDispatchBravoAdvisory"/>), judged only with no grant, no NotCleared clause, and no
    /// reaction delay holding the command back — a delayed clearance builds no phase list now, so the in-phase hold says the
    /// words once the phase runs. The read-back carries the advisory for a solo pilot alone; the RPO warning gets it either way.
    /// </summary>
    private (BravoReadback Bravo, PilotProactive.BravoDispatchAdvisory? Advisory) JudgeBravoAtDispatch(
        AircraftState aircraft,
        AcceptedCompounds instruction,
        PreDispatchCapture capture,
        SimScenarioState scenario,
        bool soloTrainingMode
    )
    {
        BravoClearanceWording? grant = ImplicitBravoClearance.TryGrant(
            aircraft,
            instruction.Applied,
            capture.BravoWait,
            scenario,
            AirspaceDatabase.Default,
            LookupAirportPosition
        );
        ParsedCommand? notCleared = ImplicitBravoClearance.FindRemainOutsideConflict(
            aircraft,
            instruction.Applied,
            scenario,
            AirspaceDatabase.Default
        );
        PilotProactive.BravoDispatchAdvisory? advisory = null;
        if ((grant is null) && (notCleared is null) && !IsHeldByReactionDelay(aircraft, instruction.Typed))
        {
            advisory = PilotProactive.FindDispatchBravoAdvisory(
                aircraft,
                instruction.Applied,
                AirspaceDatabase.Default,
                includeVerticalEntries: !soloTrainingMode,
                BuildBoundaryHoldContext
            );
        }

        return (new BravoReadback(grant, notCleared, soloTrainingMode ? advisory : null), advisory);
    }

    /// <summary>
    /// The two Class B side effects of a successful dispatch that follow the read-back: the solo pilot's Class B request,
    /// recorded only once the controller response has resolved or kept the previous one
    /// (<see cref="PilotProactive.RecordBravoRequestFromAdvisory"/>), and the RPO session's one instructor warning
    /// (<see cref="PilotProactive.WarnRpoAtDispatch"/>) — each only when the dispatch drew an advisory, and the request only
    /// when someone answers pilots.
    /// </summary>
    private static void RecordBravoDispatchOutcome(
        AircraftState aircraft,
        PilotProactive.BravoDispatchAdvisory? advisory,
        SimScenarioState scenario,
        bool soloTrainingMode,
        bool answering
    )
    {
        if (advisory is not { } pathAdvisory)
        {
            return;
        }

        if (soloTrainingMode && answering)
        {
            PilotProactive.RecordBravoRequestFromAdvisory(
                aircraft,
                pathAdvisory.Area,
                pathAdvisory.Reference,
                new PilotProactive.InPhaseSpeech(scenario, AirspaceDatabase.Default, LookupAirportPosition)
            );
        }

        if (!soloTrainingMode)
        {
            PilotProactive.WarnRpoAtDispatch(aircraft, pathAdvisory);
        }
    }

    /// <summary>
    /// The pilot-voice side of a successful dispatch while someone answers pilots: the pending request's resolution, the
    /// controller-response gate, the controller's airtime and the applied read-back. A compound of nothing but say-again
    /// requests answers nothing, so the pilot's call stays unanswered: it resolves no pending request and keeps the
    /// response gate armed, though the controller's transmission still counts on the frequency. A request answered by a command
    /// its reaction delay still holds back is kept on that deferral, whose refusal reopens it
    /// (<see cref="PilotRequestTracker.HoldAnswerOnDelay"/>).
    /// </summary>
    private void AnswerAcceptedCommand(
        AircraftState aircraft,
        AcceptedCompounds instruction,
        CommandResult result,
        DispatchFlags flags,
        BravoReadback bravo
    )
    {
        CompoundCommand compound = instruction.Applied;
        double elapsedSeconds = flags.ElapsedSeconds;
        bool sayAgainOnly = PilotRepeat.IsSayAgainOnly(compound);
        if (!sayAgainOnly)
        {
            ClosedPilotRequest? reopensTo = PilotRequestTracker.RequestBeforeAnswer(aircraft);
            // The student's or a controller AI's accepted descent, once the aircraft has made its initial contact, starts the
            // wait before the pilot asks for lower again; scripted presets never come through here.
            if (aircraft.HasMadeInitialContact)
            {
                PilotRequestTracker.StampDescentClearance(aircraft, compound, elapsedSeconds);
            }

            // An accepted EAPP tells the pilot what approach to expect, so it does not ask for an approach assignment.
            PilotRequestTracker.StampExpectedApproach(aircraft, compound, elapsedSeconds);

            var requestBefore = RequestBeforeAnswer.Of(aircraft);
            PilotRequestTracker.ApplyControllerResponse(aircraft, compound, elapsedSeconds);
            PilotRequestTracker.HoldAnswerOnDelay(aircraft, instruction.Typed, reopensTo);
            // The controller has just spoken to this aircraft, so the
            // awaiting-controller-response gate (if it was set after this pilot's
            // last proactive call) clears. Commands that produce a readback also
            // arm the readback gate in ApplyPostDispatch; both gates are independent.
            World.AcknowledgeControllerResponse(aircraft.Callsign);
            // A pilot whose call was blocked waits for the controller before calling again; this answer ends the wait.
            World.CancelPilotRecalls(aircraft, requestBefore.AnsweredLine());
            KeepGarbledLineOnce(aircraft, compound, flags.FrequencyKey);
        }

        // One controller transmission per successful dispatch, however many commands it chained, recorded
        // before the read-back below reads the load band, so the read-back's band counts the controller's
        // transmission.
        World.RecordControllerTransmission(
            flags.FrequencyKey,
            elapsedSeconds,
            ControllerAirtimeSeconds(compound, result, aircraft, Scenario?.ActiveRunways ?? ActiveRunways.Empty, Scenario?.SimTimeUtc)
        );
        if (sayAgainOnly)
        {
            // After the transmission is recorded, which ends only an unanswered garble's hold: a say again to a blocked
            // pilot calls it again 1-4 s on, and the others wait for every re-call.
            AnswerBlockedCalls(flags.FrequencyKey, aircraft.Callsign, BlockedCallAnswer.SayAgain, elapsedSeconds);
        }

        QueueAppliedReadback(aircraft, compound, result, flags, bravo);
    }

    /// <summary>
    /// The controller's answer to the blocked calls on the frequency of <paramref name="frequencyKey"/>:
    /// <paramref name="callsign"/>'s re-call alone, or every waiting re-call when it is null, moves to the answer's seeded
    /// second (<see cref="FrequencyState.AnswerRecalls"/>). Each answered pilot's pending say again is dropped, since its
    /// re-call already says the garbled line once more.
    /// </summary>
    /// <param name="frequencyKey">The frequency the controller answered on.</param>
    /// <param name="callsign">The blocked pilot answered, or null for every blocked pilot.</param>
    /// <param name="answer">The controller's answer.</param>
    /// <param name="elapsedSeconds">The second the controller's answer ended.</param>
    /// <returns>The callsigns answered, in queue order; empty with no scenario or nothing blocked.</returns>
    internal IReadOnlyList<string> AnswerBlockedCalls(string frequencyKey, string? callsign, BlockedCallAnswer answer, double elapsedSeconds)
    {
        if (Scenario is not { } scenario)
        {
            return [];
        }

        IReadOnlyList<string> answered = World.Frequency(frequencyKey).AnswerRecalls(callsign, answer, elapsedSeconds, scenario.RngSeed);
        foreach (string blocked in answered)
        {
            if (World.FindAircraft(blocked) is { } pilot)
            {
                pilot.PendingRepeat = false;
                pilot.PendingRepeatCallsignOnly = false;
            }
        }

        return answered;
    }

    /// <summary>
    /// A say again inside a compound to a pilot whose blocked call is still queued after the compound's answer: its
    /// re-call already says the garbled line once more, so the pending say again is dropped rather than repeat it twice.
    /// The re-call keeps its second; only a compound of nothing but say agains moves it.
    /// </summary>
    private void KeepGarbledLineOnce(AircraftState aircraft, CompoundCommand compound, string frequencyKey)
    {
        if (
            compound.Blocks.SelectMany(block => block.Commands).Any(command => command is SayAgainCommand)
            && World.Frequency(frequencyKey).RecallCallsigns.Contains(aircraft.Callsign, StringComparer.OrdinalIgnoreCase)
        )
        {
            aircraft.PendingRepeat = false;
            aircraft.PendingRepeatCallsignOnly = false;
        }
    }

    /// <summary>
    /// The unaddressed stand by to <paramref name="target"/> with nothing blocked: its open request, unless an initial
    /// contact, goes on standby; its frequency's response gate is released, the controller having answered; the controller's
    /// words count on the frequency; and the pilot's own calls there wait 20-30 s (<see cref="FrequencyState.StandByCaller"/>).
    /// Communications are not established (AIM 3-2-4), so <see cref="AircraftState.HasControllerAcknowledgedInitialContact"/>
    /// and the contact roster are left alone.
    /// </summary>
    /// <param name="target">The pilot an unaddressed say again would pick.</param>
    /// <param name="scenario">The running scenario, whose clock and seed the hold is drawn on.</param>
    internal CommandResult StandByUnaddressedCaller(AircraftState target, SimScenarioState scenario)
    {
        double now = scenario.ElapsedSeconds;
        if (target.PendingPilotRequest is { IsOpen: true, Kind: not PilotPendingRequestKind.InitialContact })
        {
            PilotRequestTracker.ApplyControllerResponse(
                target,
                new CompoundCommand([new ParsedBlock(null, [new AcknowledgePilotContactCommand()])]),
                now
            );
        }

        World.AcknowledgeControllerResponse(target.Callsign);
        World.RecordControllerTransmission(
            SimulationWorld.FrequencyKeyFor(target.TunedPosition),
            now,
            FrequencyState.EstimateAirtimeSeconds("aircraft calling, stand by")
        );
        World.FrequencyFor(target).StandByCaller(target.Callsign, now, scenario.RngSeed);
        return CommandDispatcher.Ok($"Stand by → {target.Callsign}");
    }

    /// <summary>
    /// The aircraft's pending request as it stood before a controller command's answer applied: the request itself while it
    /// was open, and its response state then.
    /// </summary>
    private readonly record struct RequestBeforeAnswer(PilotPendingRequest? OpenRequest, PilotPendingRequestResponseState StateBefore)
    {
        public static RequestBeforeAnswer Of(AircraftState aircraft) =>
            aircraft.PendingPilotRequest is { IsOpen: true } open ? new(open, open.ResponseState) : new(null, PilotPendingRequestResponseState.None);

        /// <summary>
        /// The line of the request the command answered (closed it, or put a fresh request on standby), or null: a blocked
        /// re-call of that line no longer needs to be said. A request already answered before, or left as it was, answers
        /// nothing.
        /// </summary>
        public string? AnsweredLine()
        {
            if (OpenRequest is not { } request)
            {
                return null;
            }

            bool closed =
                request.ResponseState
                is PilotPendingRequestResponseState.Satisfied
                    or PilotPendingRequestResponseState.Superseded
                    or PilotPendingRequestResponseState.Denied;
            bool newlyOnStandby =
                (request.ResponseState == PilotPendingRequestResponseState.Standby) && (StateBefore != PilotPendingRequestResponseState.Standby);
            return (closed || newlyOnStandby) ? request.LastPilotLine : null;
        }
    }

    /// <summary>
    /// Whether <paramref name="compound"/> is still waiting on a pilot reaction delay: the dispatch has not run, so the
    /// phase list it would build does not exist and there is no cleared path to judge.
    /// </summary>
    private static bool IsHeldByReactionDelay(AircraftState aircraft, CompoundCommand compound) => ReactionDeferralOf(aircraft, compound) is not null;

    /// <summary>The pending reaction delay holding <paramref name="compound"/>, or null when it has none.</summary>
    private static DeferredDispatch? ReactionDeferralOf(AircraftState aircraft, CompoundCommand compound) =>
        aircraft.DeferredDispatches.Find(deferred => deferred.IsReactionDelay && ReferenceEquals(deferred.Payload, compound));

    /// <summary>
    /// The tuning a successful human instruction records at issue time.
    /// <para>
    /// In solo training, a compound whose immediately-applied commands carry a CT, MON or FCA moves the pilot off the
    /// student's frequency now, even when a reaction delay holds the handler back: while the compound waits on that
    /// delay, an aircraft not yet tuned away is tuned to <see cref="TrackOwner.Elsewhere"/>, the deferral records that it set
    /// that mark (<see cref="DeferredDispatch.MarkedToldToLeave"/>), and the handler sets the real target when the contact fires.
    /// In RPO the pilot is retuned only when the handler fires. Undelayed, the handler has
    /// already tuned the pilot, and its target stands (a CT back to the student's own position reads as not tuned away).
    /// </para>
    /// <para>
    /// Any other compound carrying a CT, MON or FCA is left to the contact handler (a queued block tunes the pilot when it
    /// fires). No other instruction retunes the pilot: only a handoff the student accepts brings it back to the student.
    /// </para>
    /// </summary>
    private void TuneOnHumanInstruction(AircraftState aircraft, AcceptedCompounds instruction)
    {
        TrackOwner? student = Scenario?.StudentPosition;
        if (
            SoloTrainingEvaluator
                .EnumerateImmediatelyAppliedCommands(instruction.Applied)
                .Any(c => c is ContactCommand or MonitorCommand or FrequencyChangeApprovedCommand)
        )
        {
            DeferredDispatch? held = ReactionDeferralOf(aircraft, instruction.Typed);
            if ((Scenario?.SoloTrainingMode == true) && (held is not null) && !aircraft.IsTunedAwayFrom(student))
            {
                aircraft.TunedPosition = TrackOwner.Elsewhere;
                held.MarkedToldToLeave = true;
            }
        }
    }

    /// <summary>
    /// The student-only bookkeeping of a successful human dispatch: two-way-comms registration and, in solo training, the
    /// evaluator's record of the command, which only a command not judged someone else's gets
    /// (<see cref="PreDispatchCapture.IssuedByStudent"/>: true, or null on an older recording or a bare-engine send). A
    /// say-again-only compound is neither.
    /// </summary>
    private void RecordStudentCommand(AircraftState aircraft, CompoundCommand compound, DispatchFlags flags)
    {
        // A say again answers nothing, so it neither establishes two-way comms nor counts for scoring.
        if (PilotRepeat.IsSayAgainOnly(compound))
        {
            return;
        }

        Pilot.PilotInitialContactEligibility.RegisterControllerContact(aircraft, Scenario, compound);
        if ((flags.SoloTrainingMode) && (flags.IssuedByStudent != false))
        {
            SoloTrainingEvaluator.RecordControllerCommand(aircraft, compound, flags.ElapsedSeconds, World.GetSnapshot());
        }
    }

    /// <summary>
    /// Queues the pilot's read-back of a successful dispatch, worded for the frequency's load now, with the airtime of the
    /// same read-back said canonically for the meter. A granted Class B clearance, or a cleared path that enters an
    /// uncleared one, joins both forms. A compound with no read-back queues nothing.
    /// </summary>
    /// <param name="flags">
    /// What the dispatch knew before it ran: whether the controller had acknowledged the pilot's contact before this command,
    /// and the frequency the instruction was spoken on, whose load words the read-back.
    /// </param>
    /// <param name="bravo">
    /// The implicit Class B clearance this dispatch granted, if any; the vector or direct that takes the pilot into a
    /// Class B it is told to remain outside, whose clause the pilot reads back as the advisory, the rest of the compound
    /// read back in order around it; and the Class B the cleared path enters uncleared, which the readback advises.
    /// </param>
    private void QueueAppliedReadback(
        AircraftState aircraft,
        CompoundCommand compound,
        CommandResult result,
        DispatchFlags flags,
        BravoReadback bravo
    )
    {
        PilotSpeechContext speechContext = PilotSpeechContextOn(aircraft, flags.AcknowledgedBefore, flags.FrequencyKey);
        var applied = new PilotResponder.AppliedCompound(compound, result, Scenario?.ActiveRunways ?? ActiveRunways.Empty)
        {
            NotClearedIntoBravo = bravo.NotCleared,
            FindTraffic = World.FindAircraft,
        };
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(applied, aircraft, speechContext);
        if (readback is null)
        {
            return;
        }

        // The same read-back without load variation, whose length the frequency meter records, on the same session clock.
        PilotSpeechContext canonicalContext = PilotSpeechContext.Canonical with
        {
            SessionNowUtc = speechContext.SessionNowUtc,
        };
        PilotSpeechText canonical =
            PilotResponder.BuildReadbackAsApplied(applied, aircraft, canonicalContext)
            ?? throw new InvalidOperationException(
                $"{aircraft.Callsign}: the read-back of '{compound.SourceText}' verbalized with a varied context but not canonically"
            );
        if (bravo.Grant is { } wording)
        {
            readback = PilotResponder.WithBravoClearance(aircraft, readback, wording, speechContext);
            canonical = PilotResponder.WithBravoClearance(aircraft, canonical, wording, canonicalContext);
        }
        else if (bravo.Advisory is { } advisory)
        {
            // After the controller response has closed or kept the previous request, so the clause and the recorded request
            // agree: a compound that answers the open request without granting it asks again here.
            bool requestClearance = PilotProactive.ShouldAskForBravoClearance(aircraft, advisory.Area);
            readback = PilotResponder.WithBravoAdvisory(aircraft, readback, requestClearance, speechContext);
            canonical = PilotResponder.WithBravoAdvisory(aircraft, canonical, requestClearance, canonicalContext);
        }

        PilotResponder.QueueSoloPilotTransmission(aircraft, readback, canonical, PilotTransmissionKind.Readback, initialContact: false);
    }

    /// <summary>
    /// The spoken-wording context of a pilot's read-back now: <see cref="PilotSpeechContext.Canonical"/> unless a pilot is
    /// answering, else the varied personality at the band the pilot's trait shifts the frequency's activity to (the raw
    /// band stamped on the transmission for the speech rate never reads the trait), the scenario seed, the whole second,
    /// whether the pilot abbreviates its N-number (<see cref="SpokenFormDraws.CanShortenCallsign"/> against the other
    /// aircraft on the frequency, then <see cref="SpokenFormDraws.DrawShortCallsign"/>), whether a contact read-back
    /// groups its frequency (<see cref="SpokenFormDraws.DrawGroupedContactFrequency"/>) and the aircraft's indicated airspeed
    /// now, against which a speed read-back says it is slowing, speeding up or maintaining.
    /// </summary>
    /// <param name="aircraft">The aircraft reading back.</param>
    /// <param name="acknowledgedBefore">Whether the controller had acknowledged the pilot's contact before this command.</param>
    private PilotSpeechContext PilotSpeechContextFor(AircraftState aircraft, bool acknowledgedBefore) =>
        PilotSpeechContextOn(aircraft, acknowledgedBefore, SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition));

    /// <summary>
    /// The spoken-wording context a dispatch handler words its own read-back with (a contact or FCA read-back): worded
    /// for the frequency the instruction is spoken on, the student's (<see cref="SimulationWorld.DefaultFrequencyKey"/>)
    /// for a human instruction, else the frequency the pilot is tuned to (<see cref="PilotSpeechContextFor"/>).
    /// </summary>
    /// <param name="aircraft">The aircraft reading back.</param>
    /// <param name="isScenarioScripted">Whether the dispatch is an AI-controller or scripted one, not the student's.</param>
    private PilotSpeechContext DispatchSpeechContextFor(AircraftState aircraft, bool isScenarioScripted) =>
        PilotSpeechContextOn(
            aircraft,
            aircraft.HasControllerAcknowledgedInitialContact,
            isScenarioScripted ? SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition) : SimulationWorld.DefaultFrequencyKey
        );

    /// <summary>
    /// <see cref="PilotSpeechContextFor"/> worded for the load of the frequency of <paramref name="frequencyKey"/>.
    /// </summary>
    /// <param name="aircraft">The aircraft reading back.</param>
    /// <param name="acknowledgedBefore">Whether the controller had acknowledged the pilot's contact before this command.</param>
    /// <param name="frequencyKey">The frequency the pilot speaks on.</param>
    private PilotSpeechContext PilotSpeechContextOn(AircraftState aircraft, bool acknowledgedBefore, string frequencyKey)
    {
        if ((Scenario is not { } scenario) || !scenario.PilotContacts.AnyAnswering)
        {
            return PilotSpeechContext.Canonical with { SessionNowUtc = Scenario?.SimTimeUtc };
        }

        double elapsedSeconds = scenario.ElapsedSeconds;
        int second = (int)Math.Floor(elapsedSeconds);
        FrequencyLoadBand band = PilotTraits.EffectiveBand(
            World.Frequency(frequencyKey).GetLoadBand(elapsedSeconds),
            PilotTraits.For(aircraft.Callsign, scenario.RngSeed)
        );
        bool shortenCallsign =
            SpokenFormDraws.CanShortenCallsign(
                aircraft.Callsign,
                acknowledgedBefore,
                aircraft.IsTunedAwayFrom(scenario.StudentPosition),
                OtherCallsignsOnFrequency(aircraft)
            ) && SpokenFormDraws.DrawShortCallsign(aircraft.Callsign, scenario.RngSeed, second);
        return new PilotSpeechContext(PilotPersonality.Varied, band, scenario.RngSeed, second)
        {
            ShortenCallsign = shortenCallsign,
            GroupContactFrequency = SpokenFormDraws.DrawGroupedContactFrequency(aircraft.Callsign, band, scenario.RngSeed, second),
            CurrentIndicatedAirspeed = aircraft.IndicatedAirspeed,
            SessionNowUtc = scenario.SimTimeUtc,
        };
    }

    /// <summary>
    /// The callsigns of the other aircraft still on the student's frequency: live in the session, not shadow traffic, and
    /// not yet sent to another controller.
    /// </summary>
    private IEnumerable<string> OtherCallsignsOnFrequency(AircraftState aircraft) =>
        World
            .GetSnapshot()
            .Where(other =>
                !ReferenceEquals(other, aircraft)
                && !other.IsShadow
                && (other.CompletionReason == CompletionReason.Active)
                && !other.IsTunedAwayFrom(Scenario?.StudentPosition)
            )
            .Select(other => other.Callsign);

    /// <summary>
    /// How long the controller spoke to issue <paramref name="compound"/>: the airtime of its canonical spoken read-back,
    /// the instruction as issued in the pilot's words, or the one-second minimum when it verbalizes to nothing.
    /// </summary>
    /// <param name="compound">The compound the controller issued.</param>
    /// <param name="result">The dispatch's result.</param>
    /// <param name="aircraft">The aircraft addressed.</param>
    /// <param name="activeRunways">The room's active runways.</param>
    /// <param name="sessionNowUtc">The session clock, on which a relative HOLDP EFC is read as its Zulu time; null for none.</param>
    internal static double ControllerAirtimeSeconds(
        CompoundCommand compound,
        CommandResult result,
        AircraftState aircraft,
        ActiveRunways activeRunways,
        DateTime? sessionNowUtc
    )
    {
        // An RTAXI is spoken as the TAXI it ran (the result's ReRouteAppliedAs), else as its own typed route.
        TaxiCommand? reRouteAsTaxi =
            result.ReRouteAppliedAs ?? compound.Blocks.SelectMany(b => b.Commands).OfType<ReRouteTaxiCommand>().FirstOrDefault()?.Route;
        CompoundCommand spoken = PilotResponder.WithReRouteAsTaxi(compound, reRouteAsTaxi);
        return FrequencyState.EstimateAirtimeSeconds(
            PilotResponder.BuildReadback(spoken, aircraft, PilotSpeechContext.Canonical with { SessionNowUtc = sessionNowUtc }, activeRunways)?.Tts
                ?? string.Empty
        );
    }

    private static void QueueSoloUnableIfNeeded(AircraftState aircraft, CommandResult result)
    {
        if (result.IsOperatorGuidance)
        {
            return;
        }

        if (result.RejectedCommandType is not { } rejectedType)
        {
            return;
        }

        CommandDefinition? definition = CommandRegistry.Get(rejectedType);
        if (definition?.ProducesPilotUnable != true)
        {
            return;
        }

        PilotSpeechText transmission = result.PilotUnable ?? PilotResponder.BuildUnable(aircraft, result.Message);
        PilotResponder.QueueSoloPilotTransmission(aircraft, transmission, PilotTransmissionKind.Readback, initialContact: false);
    }

    /// <summary>
    /// How <see cref="AmendFlightPlan"/>'s refusal of an invalid callsign begins; yaat-server matches it to answer an ERAM
    /// amendment with FLID FORMAT, so the wording and the match cannot drift apart.
    /// </summary>
    public const string InvalidCallsignRefusalPrefix = "Invalid callsign '";

    /// <summary>
    /// Applies a flight-plan amendment and reports the outcome: an aircraft whose callsign fails
    /// <see cref="Callsign.IsValid"/>, or one that is not in the world, is left alone and the result says so.
    /// </summary>
    public CommandResult AmendFlightPlan(string callsign, FlightPlanAmendment amendment)
    {
        if (!Callsign.IsValid(callsign))
        {
            _logger.AmendFlightPlanRejectedInvalidCallsign(callsign);
            return new CommandResult(false, $"{InvalidCallsignRefusalPrefix}{callsign}'");
        }

        AircraftState? ac = FindAircraft(callsign);
        if (ac is null)
        {
            return new CommandResult(false, $"Aircraft '{callsign}' not found");
        }

        ClearSentPdcAltitudeOnFacilityChange(ac, amendment.Departure);
        bool filed = ApplyFlightPlanAmendment(ac, amendment);

        // Resolve ground layout if departure/destination changed
        if (amendment.Departure is not null || amendment.Destination is not null)
        {
            ac.Ground.Layout = ResolveGroundLayout(ac);
        }

        // Filing a plan on a radar-only (no-plan) target issues a discrete beacon code (VFR draws from the VFR bank, IFR
        // from the IFR bank). Don't flip Transponder.Code — the pilot keeps squawking their current code until the
        // controller issues SQ. An amendment that deletes the beacon code (ERAM AM BCN deletion) leaves the plan with no
        // code, so nothing is drawn for it.
        if (filed && (ac.Transponder.AssignedCode == 0) && !amendment.ClearBeaconCode)
        {
            // Attribute the filing draw to whatever the amendment carries: the ERAM VP path stamps
            // its sector (7110.65 §5-2-7.a); instructor/STARS filing paths carry null.
            ac.Transponder.AssignCode(
                BeaconCodePool.AssignNextCode(ac.FlightPlan.IsVfr),
                amendment.BeaconAssignedByFacilityId,
                amendment.BeaconAssignedBySectorId
            );
        }

        ExpireItemsAtOtherFacilities(callsign);
        MarkTdlsItemsChanged(callsign);
        return new CommandResult(true, $"Amended {callsign}");
    }

    /// <summary>
    /// Applies a flight-plan amendment to the aircraft's own state, the part of <see cref="AmendFlightPlan"/> that needs no
    /// engine: the filed fields, the scratchpads and the amendment's beacon, and on an aircraft with no plan the filing
    /// itself. The Flight Strip Editor runs it on a scenario aircraft's base state to preview a DA preset's strip, so the
    /// preview and the session apply one code. Returns true when the amendment filed a new plan, which owes the beacon
    /// draw only the engine can make.
    /// </summary>
    /// <param name="ac">The aircraft.</param>
    /// <param name="amendment">The amendment.</param>
    /// <returns>Whether the aircraft had no plan before.</returns>
    internal static bool ApplyFlightPlanAmendment(AircraftState ac, FlightPlanAmendment amendment)
    {
        bool wasFiled = ac.FlightPlan.HasFlightPlan;
        ApplyAircraftAndAirportFields(ac, amendment);
        ApplyClearanceFields(ac, amendment);
        ApplyStarsAndBeaconFields(ac, amendment);

        // Filing establishes the plan. This is the single owner of "filing establishes the plan" and of the /A default
        // for a new plan filed with a type but no equipment suffix; the typed DA/VP/NEW create path reaches it through
        // its own AmendFlightPlan call. On a plan already filed, a null suffix leaves the filed one alone.
        if (!wasFiled)
        {
            ac.FlightPlan.HasFlightPlan = true;
            // A new plan starts proposed: a DM entered while the flight had none belongs to no plan.
            ac.FlightPlan.DepartureMessage = null;
            if (!string.IsNullOrEmpty(ac.FlightPlan.AircraftType) && string.IsNullOrEmpty(ac.FlightPlan.EquipmentSuffix))
            {
                ac.FlightPlan.EquipmentSuffix = "A";
            }
        }

        // Bump the revision counter so the strip can render the new value.
        // CRC displays revision regardless of which fields changed — the counter
        // is a "has been edited" signal, not a per-field diff.
        ac.FlightPlan.RevisionNumber++;
        return !wasFiled;
    }

    /// <summary>
    /// Stores an amended filed type as the bare type. Filed FP type only — never the actual physical type: Tower Cab
    /// (out-the-window) keeps reading <see cref="AircraftState.AircraftType"/>, which is fixed at spawn. A type that
    /// arrives with element a or an equipment suffix (the desktop editor's box text, a CRC echo, a STARS implied type)
    /// is split by <see cref="FlightPlanNormalization.SplitTypeAndSuffix"/>: the parsed suffix and count land in their
    /// own fields, indicator <c>H</c> sets the special aircraft indicator, and a part the string does not give leaves
    /// the stored value alone. Null means the type was not edited.
    /// </summary>
    private static void ApplyAmendedAircraftType(AircraftFlightPlan plan, string? amendedType)
    {
        if (amendedType is null)
        {
            return;
        }

        FiledAircraftType filed = FlightPlanNormalization.SplitTypeAndSuffix(amendedType);
        plan.AircraftType = filed.Type;
        plan.ApplyFiledAircraftData(filed);
    }

    /// <summary>
    /// Copies the aircraft and airport identity fields the amendment carries; a null field means "not edited",
    /// not "cleared". First of the three field groups, which run in the order the fields are filed.
    /// </summary>
    private static void ApplyAircraftAndAirportFields(AircraftState ac, FlightPlanAmendment amendment)
    {
        // Applied before the explicit suffix / count / indicator fields below, so an explicit field wins over the part
        // parsed out of the type string.
        ApplyAmendedAircraftType(ac.FlightPlan, amendment.AircraftType);
        if (amendment.EquipmentSuffix is not null)
        {
            ac.FlightPlan.EquipmentSuffix = amendment.EquipmentSuffix;
        }
        if (amendment.IcaoEquipmentCodes is not null)
        {
            ac.FlightPlan.IcaoEquipmentCodes = amendment.IcaoEquipmentCodes;
        }
        if (amendment.SpecialAircraftIndicator is not null)
        {
            ac.FlightPlan.HasSpecialAircraftIndicator = amendment.SpecialAircraftIndicator.Value;
        }
        if (amendment.NumberOfAircraft is not null)
        {
            ac.FlightPlan.NumberOfAircraft = amendment.NumberOfAircraft.Value == 0 ? null : amendment.NumberOfAircraft.Value;
        }
        ApplyAmendedDeparture(ac, amendment.Departure);
        if (amendment.Destination is not null)
        {
            ac.FlightPlan.Destination = amendment.Destination;
        }
    }

    /// <summary>
    /// A departure amended to another airport is a new departure, whose airport auto-track a drop of the old one did not
    /// use up; a filing that repeats the same departure leaves a dropped track dropped.
    /// </summary>
    private static void ApplyAmendedDeparture(AircraftState ac, string? departure)
    {
        if (departure is null)
        {
            return;
        }

        if (!Data.NavigationDatabase.AirportIdsMatch(ac.FlightPlan.Departure, departure))
        {
            ac.Track.AirportAutoTrackConsumed = false;
        }

        ac.FlightPlan.Departure = departure;
    }

    /// <summary>
    /// Whether the amendment is a filing: it carries a route, departure, destination or aircraft type. Flight rules alone are
    /// no filing, since every ERAM altitude amendment (QZ, AM and DM field 08) carries them with the altitude. A filing that
    /// also carries an altitude gives an aircraft with no filed altitude yet that altitude as its pilot's
    /// (<see cref="AircraftState.FiledCruiseAltitudeFt"/>); an altitude-only amendment (a STARS <c>++</c>, a
    /// <c>CRUISE</c>/<c>QZ</c>, an ERAM altitude amendment) never does.
    /// </summary>
    private static bool IsFiling(FlightPlanAmendment amendment) =>
        (amendment.Route is not null)
        || (amendment.Departure is not null)
        || (amendment.Destination is not null)
        || (amendment.AircraftType is not null);

    /// <summary>
    /// Writes amended flight rules that differ from the plan's own. A controller's change of a live shadow's rules sticks:
    /// the feed's rules no longer change that shadow (<see cref="AircraftLiveTraffic.FlightRulesAmended"/>). An amendment
    /// carrying the rules the plan already has is not a rules amendment and leaves the shadow following the feed.
    /// </summary>
    private static void ApplyFlightRulesAmendment(AircraftState ac, string rules)
    {
        if (rules.Equals(ac.FlightPlan.FlightRules, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        bool wasVfr = ac.FlightPlan.IsVfr;
        ac.FlightPlan.FlightRules = rules;
        if (!wasVfr && ac.FlightPlan.IsVfr)
        {
            // The aircraft's IFR ends here as it does by CIFR, so its tower plan changes as CIFR changes it.
            TowerPlanWriter.Apply(ac, new CancelIfrCommand());
        }

        if (ac.IsShadow && (ac.LiveTraffic is not null))
        {
            ac.LiveTraffic.FlightRulesAmended = true;
        }
    }

    /// <summary>
    /// Copies the cleared profile — speed, altitude, flight rules, route, remarks — and runs the two side effects
    /// that reach past the plan: a route change refreshes the stored departure clearance and the pending
    /// initial-climb phases (a filing that sets the pilot's filed altitude also refreshes their cruise altitude, route or
    /// not), and remarks re-derive the CRC voice type. Route is applied after flight rules because
    /// the departure-route resolution reads the amended rules.
    /// </summary>
    private static void ApplyClearanceFields(AircraftState ac, FlightPlanAmendment amendment)
    {
        ApplySpeedFields(ac.FlightPlan, amendment);
        if (amendment.Altitude is not null)
        {
            ac.FlightPlan.Altitude = amendment.Altitude;
        }
        if (amendment.RequestedAltitude is not null)
        {
            ac.FlightPlan.RequestedAltitude = amendment.RequestedAltitude;
        }
        if (amendment.FlightRules is not null)
        {
            ApplyFlightRulesAmendment(ac, amendment.FlightRules);
        }
        // Before the refresh, which rebuilds the pending initial climb from the pilot's filed altitude.
        bool filedAltitudeSet = SeedFiledCruiseAltitude(ac, amendment);
        if (amendment.Route is not null)
        {
            ac.FlightPlan.Route = amendment.Route;
            DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
            DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);
        }
        // After the route refresh, which leaves the climb alone for a route that resolves no departure route (every VFR plan,
        // or IFR fixes that do not resolve); idempotent after one that rebuilt it.
        if (filedAltitudeSet)
        {
            DepartureClearanceHandler.RefreshPendingInitialClimbCruiseAltitude(ac);
        }
        ApplyRemarksFields(ac, amendment);
    }

    /// <summary>
    /// Gives an aircraft with no filed altitude yet the altitude a filing carries as its pilot's
    /// (<see cref="AircraftState.FiledCruiseAltitudeFt"/>) and its climb-via cap
    /// (<see cref="AircraftState.ClimbViaCruiseCapFt"/>), never one an earlier altitude-only amendment left on the plan.
    /// Returns whether it set the fields, so a filing with no route still rebuilds the pending initial climb.
    /// </summary>
    private static bool SeedFiledCruiseAltitude(AircraftState ac, FlightPlanAmendment amendment)
    {
        if ((ac.FiledCruiseAltitudeFt is not null) || (amendment.Altitude is not { } filedAltitude) || !IsFiling(amendment))
        {
            return false;
        }

        ac.FiledCruiseAltitudeFt = filedAltitude.CruiseFeet;
        ac.ClimbViaCruiseCapFt = filedAltitude.ClimbViaCapFeet;
        return true;
    }

    /// <summary>
    /// The filed speed: a true airspeed (whose 0 keeps a filed Mach or classified speed), a Mach number or a classified
    /// speed, each clearing the others (<see cref="AircraftFlightPlan.SetTrueAirspeed"/>).
    /// </summary>
    private static void ApplySpeedFields(AircraftFlightPlan plan, FlightPlanAmendment amendment)
    {
        if (amendment.CruiseSpeed is { } knots)
        {
            plan.SetTrueAirspeed(knots);
        }
        if (amendment.CruiseMach is { } mach)
        {
            plan.SetMach(mach);
        }
        if (amendment.ClassifiedSpeed)
        {
            plan.SetClassifiedSpeed();
        }
    }

    /// <summary>
    /// The remarks: the whole composed string (<see cref="AircraftFlightPlan.ReplaceRemarks"/>), then either part on its own.
    /// Remarks are canonical for voice type: a /v//r//t/ marker (or its absence = full voice) in the interfacility remarks,
    /// where every voice writer puts it, drives the CRC voice-type field; a marker typed into the intrafacility remarks is
    /// free text. A VATSIM operational convention, not an FAA flight-plan field.
    /// </summary>
    private static void ApplyRemarksFields(AircraftState ac, FlightPlanAmendment amendment)
    {
        if (amendment.Remarks is not null)
        {
            ac.FlightPlan.ReplaceRemarks(amendment.Remarks);
        }
        if (amendment.InterfacilityRemarks is not null)
        {
            ac.FlightPlan.InterfacilityRemarks = amendment.InterfacilityRemarks;
        }
        if (amendment.IntrafacilityRemarks is not null)
        {
            ac.FlightPlan.IntrafacilityRemarks = amendment.IntrafacilityRemarks;
        }
        if ((amendment.Remarks ?? amendment.InterfacilityRemarks ?? amendment.IntrafacilityRemarks) is not null)
        {
            ac.Voice.Type = FlightPlanVoice.ParseVoiceType(ac.FlightPlan.InterfacilityRemarks);
        }
    }

    /// <summary>
    /// Copies the STARS scratchpads and the assigned beacon code — the display-side fields, which are amended
    /// after the filed plan itself.
    /// </summary>
    private static void ApplyStarsAndBeaconFields(AircraftState ac, FlightPlanAmendment amendment)
    {
        if (amendment.Scratchpad1 is not null)
        {
            ac.Stars.Scratchpad1 = amendment.Scratchpad1;
            ac.Stars.WasScratchpad1Cleared = string.IsNullOrEmpty(amendment.Scratchpad1);
        }
        if (amendment.Scratchpad2 is not null)
        {
            ac.Stars.Scratchpad2 = amendment.Scratchpad2;
        }
        if (amendment.BeaconCode is not null)
        {
            // Amend only the *assigned* beacon code, never the code the transponder transmits — a
            // controller assigns a beacon; the pilot keeps squawking the current code until told to
            // squawk the new one (matching the auto-assign-on-filing branch in AmendFlightPlan). The
            // resulting beacon mismatch is shown on the data block until the pilot complies.
            ac.Transponder.AssignCode(amendment.BeaconCode.Value, amendment.BeaconAssignedByFacilityId, amendment.BeaconAssignedBySectorId);
        }
        if (amendment.ClearBeaconCode)
        {
            // Deleting the assigned code (ERAM AM BCN deletion) clears who assigned it too; the transmitted code is the
            // pilot's, as above.
            ac.Transponder.AssignCode(0, null, null);
        }
    }

    /// <summary>
    /// Marks the call sign's TDLS items changed, the counterpart of the departure strip's reprint. Every writer of a
    /// filed flight-plan field owes this: <see cref="AmendFlightPlan"/> here, and the <c>APT</c> and <c>CRUISE</c>
    /// arms, which write the plan without passing through it.
    /// </summary>
    internal void MarkTdlsItemsChanged(string callsign)
    {
        lock (Tdls.Gate)
        {
            TdlsMutations.MarkAircraftChanged(Tdls, callsign);
        }
    }

    /// <summary>
    /// Releases the aircraft's current assigned beacon code back to the pool and draws a fresh
    /// discrete code (VFR bank for VFR, IFR bank for IFR). Does not flip <c>Transponder.Code</c> —
    /// the pilot keeps squawking their current code until the controller issues <c>SQ</c>. The
    /// assigner is the acting ERAM sector when the request came from an ERAM position (bare
    /// <c>QB</c>), else null. Returns the new assigned code, or 0 if the aircraft is unknown or has no
    /// flight plan (YAAT-2340): a beacon code is assigned with a flight plan, never without one, so a
    /// planless aircraft keeps its pool code and transponder untouched. Filing the plan
    /// (<see cref="AmendFlightPlan"/>'s planless branch) draws its code.
    /// </summary>
    public uint RequestNewBeaconCode(string callsign, string? assignedByFacilityId, string? assignedBySectorId)
    {
        AircraftState? ac = FindAircraft(callsign);
        if (ac is null)
        {
            return 0;
        }
        if (!ac.FlightPlan.HasFlightPlan)
        {
            _logger.RequestNewBeaconCodeForDrawsNoCodeNo(callsign);
            return 0;
        }

        BeaconCodePool.Release(ac.Transponder.AssignedCode);
        uint newCode = BeaconCodePool.AssignNextCode(ac.FlightPlan.IsVfr);
        ac.Transponder.AssignCode(newCode, assignedByFacilityId, assignedBySectorId);
        return newCode;
    }
}

internal static partial class SimulationEngineCommandsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "[TaxiAll] {Callsign}: failed — {Message}")]
    internal static partial void TaxiAllFailed(this ILogger logger, string callsign, string? message);

    [LoggerMessage(Level = LogLevel.Information, Message = "[TaxiAll] {Callsign}: {Message}")]
    internal static partial void TaxiAll(this ILogger logger, string callsign, string? message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AmendFlightPlan rejected invalid callsign '{Callsign}'")]
    internal static partial void AmendFlightPlanRejectedInvalidCallsign(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "RequestNewBeaconCode for {Callsign} draws no code: no flight plan")]
    internal static partial void RequestNewBeaconCodeForDrawsNoCodeNo(this ILogger logger, string callsign);
}
