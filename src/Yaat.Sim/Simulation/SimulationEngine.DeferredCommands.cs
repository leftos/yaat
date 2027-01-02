using Microsoft.Extensions.Logging;
using Yaat.Sim.Asdex;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Coordination;

namespace Yaat.Sim.Simulation;

// Commands held until a trigger fires: deferred dispatch and triggered track blocks.
public sealed partial class SimulationEngine
{
    private void ProcessDeferredDispatches(double deltaSeconds)
    {
        foreach (AircraftState aircraft in World.GetSnapshot())
        {
            if (aircraft.DeferredDispatches.Count == 0)
            {
                continue;
            }

            // A scenario-scripted deferral that would end the running tug move waits for the push to
            // finish (see EndsPushback). Captured once, because nothing in this scan starts, advances
            // or clears a phase — the payloads dispatch only after the scan.
            var activePushback = aircraft.Phases?.CurrentPhase as PushbackPhase;

            // Tick timers / evaluate conditions in insertion order and collect the deferrals that are ready
            // this sub-tick. They dispatch in the order their timers expired, with this insertion order as the
            // tiebreak (see the release ordering below), so several commands expiring on the same sub-tick —
            // e.g. two reaction-delayed commands the order-preserving clamp parked on the same fire time —
            // apply in the order they were issued.
            var readyNow = new List<(DeferredDispatch Dispatch, bool JustExpired)>();
            foreach (DeferredDispatch d in aircraft.DeferredDispatches)
            {
                bool justExpired = false;
                bool isReady =
                    (d.GiveWayTarget is not null) || d.IsDistanceBased
                        ? IsConditionMet(aircraft, d, deltaSeconds)
                        : IsTimerExpired(d, deltaSeconds, out justExpired);
                if (isReady)
                {
                    readyNow.Add((d, justExpired));
                }
            }

            // Scripted means the scenario wrote the WAIT, not the instructor: a scenario's own taxi
            // clearance must not take the tug off mid-push (the aircraft would start taxiing tail-first
            // from the middle of the alley). It fires on the first sub-tick whose current phase is no
            // longer a pushback — completed, aborted or cancelled. Two rules hold the rest:
            // (1) a scripted command that would end the tow is held, whatever else is pending;
            // (2) once one is held, every other scripted command on the aircraft that the pushback would
            //     refuse is held too, wherever it sits in the list — a refused command dispatched mid-tow
            //     is lost, and the deferral list is not in time order (time-offset presets are queued and
            //     fired in reverse), so the refused command may well sit ahead of the one holding the queue.
            // A lone scripted refusal, with nothing held ahead of it, keeps its own timing.
            bool holdsPushback =
                (activePushback is not null)
                && readyNow.Exists(entry => entry.Dispatch.IsScenarioScripted && EndsPushback(activePushback, entry.Dispatch));

            List<DeferredDispatch>? ready = null;
            foreach ((DeferredDispatch d, bool justExpired) in readyNow)
            {
                bool waitsForPushback =
                    (activePushback is not null)
                    && d.IsScenarioScripted
                    && (EndsPushback(activePushback, d) || (holdsPushback && PushbackRejects(activePushback, d)));
                if (waitsForPushback)
                {
                    if (justExpired)
                    {
                        string command = DescribeDeferredPayload(d.Payload);
                        _logger.DeferredHeldUntilPushbackCompletes(aircraft.Callsign, command);
                        EmitTerminal("System", aircraft.Callsign, $"{command} held until pushback completes");
                    }

                    continue;
                }

                (ready ??= []).Add(d);
            }

            if (ready is null)
            {
                continue;
            }

            // Release in the order the timers expired: the countdown runs negative while a command waits, so
            // ascending RemainingSeconds is ascending expiry time. OrderBy is stable, so two commands that
            // expired on the same sub-tick keep their insertion order.
            if (ready.Count > 1)
            {
                ready = [.. ready.OrderBy(d => d.RemainingSeconds)];
            }

            FireReadyDeferrals(aircraft, ready);
        }
    }

    /// <summary>
    /// Counts a timed deferral down and returns whether its time is up; <paramref name="justExpired"/> when it ran out on this
    /// sub-tick.
    /// </summary>
    private static bool IsTimerExpired(DeferredDispatch d, double deltaSeconds, out bool justExpired)
    {
        // Left to run negative: the countdown of an expired command kept waiting is what says
        // when its timer expired relative to the others (see the release ordering in ProcessDeferredDispatches), and it
        // is what the snapshot carries, so a restore keeps the order. The conditional list clamps
        // it for display.
        double before = d.RemainingSeconds;
        d.RemainingSeconds = before - deltaSeconds;
        justExpired = before > 0;
        return d.RemainingSeconds <= 0;
    }

    /// <summary>Whether a BEHIND's aircraft has passed, or a WAITD's miles, less this sub-tick's, are flown.</summary>
    private bool IsConditionMet(AircraftState aircraft, DeferredDispatch d, double deltaSeconds)
    {
        if (d.GiveWayTarget is null)
        {
            d.RemainingDistanceNm -= aircraft.GroundSpeed * deltaSeconds / 3600.0;
            return d.RemainingDistanceNm <= 0;
        }

        bool isReady = IsGiveWayDeferredMet(aircraft, d, d.GiveWayTarget);
        if (isReady && aircraft.Ground.Hold is { Kind: HoldKind.GiveWay })
        {
            // Condition met — clear any active GIVEWAY hold so the payload can dispatch
            // cleanly. HoldPosition holds are NOT cleared (a controller's explicit HOLD
            // should not be overridden by a deferred BEHIND condition firing).
            aircraft.Ground.Hold = null;
        }

        return isReady;
    }

    /// <summary>
    /// Takes the <paramref name="ready"/> deferrals off the aircraft and dispatches each in turn. What the commands issued during a
    /// deferral's own delay supersede is taken from what it queued as soon as it has applied.
    /// </summary>
    private void FireReadyDeferrals(AircraftState aircraft, List<DeferredDispatch> ready)
    {
        // In issue order, the ready ones included: a HOLD among them is newer than those ahead of it alone.
        List<DeferredDispatch> issued = [.. aircraft.DeferredDispatches];
        foreach (DeferredDispatch d in ready)
        {
            aircraft.DeferredDispatches.Remove(d);
        }

        // DispatchCompound clears DeferredDispatches to supersede pending waits when a NEW command
        // is issued; a deferred RE-dispatch must not cancel its still-pending siblings (e.g. a second
        // reaction-delayed command waiting its turn). Detach the survivors across the dispatch and
        // restore them ahead of any deferral a payload itself adds, preserving issue order.
        var survivingDeferrals = new List<DeferredDispatch>(aircraft.DeferredDispatches);
        aircraft.DeferredDispatches.Clear();

        for (int i = 0; i < ready.Count; i++)
        {
            CompoundCommand applied = FireReadyDeferral(ready[i], aircraft, survivingDeferrals, issued[..issued.IndexOf(ready[i])]);
            PilotRequestTracker.ForgetClosureAnswered(aircraft, applied, survivingDeferrals.Concat(ready.Skip(i + 1)));
        }

        if (survivingDeferrals.Count > 0)
        {
            aircraft.DeferredDispatches.InsertRange(0, survivingDeferrals);
        }
    }

    /// <summary>
    /// Dispatches one ready deferral: what its overtakes leave of it, with the flown-route aliases of the part that applies now
    /// picked off the route being flown (<see cref="CommandDispatcher.PickFixes"/>), so the line announcing it names the fix. A part
    /// with nothing to name is dropped with a warning.
    /// </summary>
    /// <returns>The part that applied: the whole payload, or of a refused one the blocks ahead of the refusal.</returns>
    private CompoundCommand FireReadyDeferral(
        DeferredDispatch d,
        AircraftState aircraft,
        List<DeferredDispatch> survivingDeferrals,
        IReadOnlyList<DeferredDispatch> givenBefore
    )
    {
        // An instructor verb issued during the delay has already taken effect, so its axes go before the dispatch.
        OvertakenPayload due = CommandDispatcher.CutOvertaken(d);
        CommandDispatcher.PickedCompound picked = CommandDispatcher.PickFixes(due.Payload, aircraft);
        CompoundCommand payload = picked.Compound;
        CommandDispatcher.WarnOfDroppedParts(aircraft, picked.Warnings);

        // Reaction delays (the command-run delay) fire silently — the controller already saw
        // the "complying in Ns" acknowledgement when the command was issued. WAIT/BEHIND/distance
        // deferrals were explicitly requested, so they still announce themselves.
        if (!d.IsReactionDelay && (payload.Blocks.Count > 0))
        {
            AnnounceDeferredFire(d, payload, aircraft);
        }

        var before = PendingBeforeFire.Of(aircraft);
        IReadOnlySet<PilotTransmission> readbacksBefore = PreDispatchCapture.PendingReadbacks(aircraft);
        TrackOwner? tunedBefore = aircraft.TunedPosition;
        bool retuned = false;
        DispatchContext firing = BuildDeferredContext(d, aircraft, _ => retuned = true) with { DeferralsGivenBefore = givenBefore };
        bool applied = (payload.Blocks.Count > 0) && FireDeferredDispatch(d, payload, aircraft, firing);
        DropUnusedToldToLeaveMark(d, payload, aircraft, retuned);
        // Whatever the result: a refused payload may have applied a transfer ahead of what was refused, and read it back.
        AwaitFiredReadbacks(d, aircraft, readbacksBefore, tunedBefore);
        if (!applied)
        {
            CommandDispatcher.WarnOvertakenCuts(aircraft, d, due.Cuts);
            CompoundCommand head = HeadAheadOfRefusal(payload);
            ReopenRequestOfRefused(d, head, payload, aircraft);
            return head;
        }

        // The deferrals set aside for the fire are out of the dispatcher's sight: an approach clearance or
        // pattern entry that fired cancels the expected-approach WAITs among them by the issue-time rule.
        CommandDispatcher.CancelExpectedApproachDeferralsAndWarn(aircraft, payload, survivingDeferrals);
        if (d.OvertakenBy.Count > 0)
        {
            DispatchContext ctx = BuildDispatchContext(aircraft, d.IsScenarioScripted, d.IsControllerAi, facilityHint: null) with
            {
                ActingAs = d.ActingAs,
            };
            CommandDispatcher.ApplyOvertakes(aircraft, d, due.Cuts, before, ctx);
        }

        return payload;
    }

    /// <summary>
    /// Reopens the pilot request a reaction-delayed command had answered, its <paramref name="payload"/> now refused
    /// (<see cref="PilotRequestTracker.ReopenRefused"/>). A payload overtaken whole was refused nothing, and reopens nothing.
    /// </summary>
    private void ReopenRequestOfRefused(DeferredDispatch d, CompoundCommand appliedHead, CompoundCommand payload, AircraftState aircraft)
    {
        if ((d.ClosedRequest is { } closed) && (payload.Blocks.Count > 0))
        {
            PilotRequestTracker.ReopenRefused(aircraft, closed, appliedHead, Scenario?.ElapsedSeconds ?? 0);
        }
    }

    /// <summary>
    /// Puts the pilot back on the student's side when the deferral that marked it told to leave
    /// (<see cref="DeferredDispatch.MarkedToldToLeave"/>) has fired without retuning it: its contact never happened. A payload
    /// overtaken whole was refused nothing and keeps the mark.
    /// </summary>
    private static void DropUnusedToldToLeaveMark(DeferredDispatch d, CompoundCommand payload, AircraftState aircraft, bool retuned)
    {
        bool unused = (d.MarkedToldToLeave) && (!retuned) && (payload.Blocks.Count > 0);
        if (unused && (aircraft.TunedPosition?.IsSamePositionByCallsign(TrackOwner.Elsewhere) == true))
        {
            aircraft.TunedPosition = null;
        }
    }

    /// <summary>
    /// The leading blocks of a refused <paramref name="payload"/> the dispatcher applied on their own before the block it refused:
    /// the unconditional ones of nothing but phase-transparent commands (a squawk, a frequency change). None when every block is one,
    /// since the refusal was then among them.
    /// </summary>
    private static CompoundCommand HeadAheadOfRefusal(CompoundCommand payload)
    {
        List<ParsedBlock> head = [.. payload.Blocks.TakeWhile(block => (block.Condition is null) && block.Commands.TrueForAll(IsPhaseTransparent))];
        return new CompoundCommand((head.Count == payload.Blocks.Count) ? [] : head);
    }

    private static bool IsPhaseTransparent(ParsedCommand command) =>
        (command is not UnsupportedCommand) && CommandDescriber.IsPhaseTransparent(CommandDescriber.ToCanonicalType(command));

    /// <summary>
    /// Awaits the read-backs a deferral queued when it fired, accepted or refused, as an immediate command's are: on the
    /// student's frequency for a human's, and for an AI controller's on the frequency the pilot was tuned to before the fire
    /// retuned it. A fire that queued none arms nothing. No controller spoke a scenario preset, so its read-backs are awaited
    /// nowhere.
    /// </summary>
    private void AwaitFiredReadbacks(
        DeferredDispatch d,
        AircraftState aircraft,
        IReadOnlySet<PilotTransmission> readbacksBefore,
        TrackOwner? tunedBefore
    )
    {
        if (SimulationWorld.AwaitedReadbackKey(d.IsScenarioScripted, d.IsControllerAi, tunedBefore) is { } frequencyKey)
        {
            AwaitQueuedReadbacks(aircraft, readbacksBefore, frequencyKey);
        }
    }

    /// <summary>
    /// The "[Deferred] {condition} → {payload}" line of a WAIT, WAITD or BEHIND whose <paramref name="payload"/> is about to
    /// dispatch.
    /// </summary>
    private void AnnounceDeferredFire(DeferredDispatch d, CompoundCommand payload, AircraftState aircraft)
    {
        string payloadDesc = DescribeDeferredPayload(payload);
        string conditionDesc;
        if (d.GiveWayTarget is not null)
        {
            conditionDesc = $"Give-way cleared ({d.GiveWayTarget})";
        }
        else if (d.IsDistanceBased)
        {
            conditionDesc = "Distance reached";
        }
        else
        {
            conditionDesc = "WAIT expired";
        }

        _logger.Deferred(aircraft.Callsign, conditionDesc, payloadDesc);

        EmitTerminal("System", aircraft.Callsign, $"[Deferred] {conditionDesc} → {payloadDesc}");
    }

    /// <summary>
    /// Dispatches what one ready deferral still has to run, its <paramref name="payload"/>, acting as its
    /// <see cref="DeferredDispatch.ActingAs"/>: a pure-track payload to the track engine, a flight-plan or global one to the
    /// scripted route (<see cref="TryApplyScriptedArms"/>) and a pure-coordination one to the coordination handler, mirroring the
    /// preset path, and everything else through <see cref="CommandDispatcher.DispatchCompound"/>. A refusal surfaces as a "could
    /// not apply" warning. Returns false for a refusal.
    /// </summary>
    private bool FireDeferredDispatch(DeferredDispatch d, CompoundCommand payload, AircraftState aircraft, DispatchContext firing)
    {
        // A pure-track deferred payload (e.g. WAIT 5 SP1 …) has no ApplyCommand arm; route it to
        // the track engine directly, mirroring DispatchSinglePreset. Strip payloads stay on
        // DispatchCompound below — the ApplyCommand strip arm queues them for the host to apply.
        if (TryDispatchImmediateTrackPreset(payload, aircraft, d.ActingAs))
        {
            return true;
        }

        CommandResult deferredResult =
            TryApplyScriptedArms(payload, aircraft, d.ActingAs)
            ?? TryDispatchImmediateCoordinationPreset(payload, aircraft, d.ActingAs)
            ?? CommandDispatcher.DispatchCompound(payload, aircraft, firing);
        if (!deferredResult.Success)
        {
            // A deferred/preset command that fails when it finally fires (e.g. a DVIA whose STAR
            // never activated) used to vanish silently after the optimistic line above — surface it.
            _logger.DeferredDispatchFailed(aircraft.Callsign, deferredResult.Message);
            EmitTerminal("Warning", aircraft.Callsign, $"[Deferred] could not apply: {deferredResult.Message}");
        }

        SayCarriedCrossing(aircraft, "Deferred", deferredResult);
        return deferredResult.Success;
    }

    /// <summary>
    /// Names on the terminal the runway crossing the command of <paramref name="result"/> carried over as cleared
    /// (<see cref="CommandResult.CarriedCrossingLine"/>), when it carried one: nothing else shows the message that says it.
    /// </summary>
    private void SayCarriedCrossing(AircraftState aircraft, string source, CommandResult result)
    {
        if (result.CarriedCrossingLine(source) is { } line)
        {
            EmitTerminal("System", aircraft.Callsign, line);
        }
    }

    /// <summary>The dispatch context a deferral's payload fires under, acting as <see cref="DeferredDispatch.ActingAs"/>.</summary>
    private DispatchContext BuildDeferredContext(DeferredDispatch d, AircraftState aircraft, Action<AircraftState> onRetuned)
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
            AutoPullUpToParallel = Scenario?.AutoPullUpToParallel ?? false,
            SoloTrainingMode = Scenario?.SoloTrainingMode ?? false,
            SoloRpoCommandsAllowed = Scenario?.SoloRpoCommandsAllowed ?? false,
            RpoShowPilotSpeech = Scenario?.RpoShowPilotSpeech ?? false,
            TerminalEmitter = AddTerminalEntry,
            AwaitReadbacks = AwaitQueuedReadbacks,
            PilotRetuned = onRetuned,
            ArtccConfig = Scenario?.ArtccConfig,
            AsdexSafetyLogicConfigs = Scenario?.AsdexSafetyLogicConfigs ?? AsdexSafetyLogicSeed.Empty,
            ToweredAirports = Scenario?.ToweredAirports ?? ToweredAirports.Empty,
            ActiveRunways = Scenario?.ActiveRunways ?? ActiveRunways.Empty,
            ScenarioElapsedSeconds = Scenario?.ElapsedSeconds ?? 0,
            SessionStartUtc = Scenario?.SessionStartUtc ?? SimScenarioState.ProcessDayUtc,
            PreserveConditionals = true,
            IsScenarioScripted = d.IsScenarioScripted,
            IsControllerAi = d.IsControllerAi,
            ActingAs = d.ActingAs,
            GivenBeforeHold = d.GivenBeforeHold,
            DestinationNamed = d.DestinationNamed,
            ReportPledges = d.ReportPledges,
            ScriptedArm = ScriptedArmFor(d.ActingAs),
            FacilityHint = HintOf(d, Scenario?.StudentPosition?.FacilityId),
            StudentPosition = Scenario?.StudentPosition,
            AtcPositions = Scenario?.AtcPositions ?? [],
            LayoutForAirport = ResolveAirportLayout,
            SpeechContextFor = ac => DispatchSpeechContextFor(ac, d.IsScenarioScripted),
            PilotContacts = Scenario?.PilotContacts ?? PilotContactRoster.Empty,
        };
    }

    /// <summary>The facility hint a deferral fires under: the creating dispatch's, else the student position's facility.</summary>
    private static string? HintOf(DeferredDispatch d, string? studentFacility) => d.FacilityHint ?? studentFacility;

    /// <summary>
    /// The commands of <paramref name="compound"/> when it is one unconditional block whose commands are all
    /// <paramref name="isMember"/>; null for anything else, an empty block included.
    /// </summary>
    private static List<ParsedCommand>? SoleUnconditionalBlockOf(CompoundCommand compound, Predicate<ParsedCommand> isMember)
    {
        if (compound.Blocks.Count != 1 || compound.Blocks[0].Condition is not null)
        {
            return null;
        }

        List<ParsedCommand> commands = compound.Blocks[0].Commands;
        return (commands.Count > 0) && commands.TrueForAll(isMember) ? commands : null;
    }

    /// <summary>
    /// The consolidation redirect a deferred track command dispatches with, built as live input builds it: from the
    /// engine's consolidation overrides and attendance as they stand at the tick the command executes.
    /// </summary>
    private ConsolidationRedirect ConsolidationRedirectFor(SimScenarioState scenario) => new(scenario, ConsolidationState, Attendance.IsTcpAttended);

    /// <summary>
    /// Routes an immediate (unconditional) preset that is purely track commands straight to the track
    /// engine. Such presets never reach <see cref="CommandDispatcher.EnqueueBlocks"/> — the leading block
    /// applies inline through <see cref="CommandDispatcher.ApplyCommand"/>, which has no track-command arm
    /// (the no-dispatcher-arm default). Conditional or mixed compounds return false and fall
    /// through to the normal dispatcher, where <see cref="ProcessTriggeredTrackBlocks"/> handles any
    /// triggered track commands. <paramref name="identity"/> is the position the preset acts as (its leading
    /// <c>AS {tcp}</c>), null when it names none.
    /// </summary>
    private bool TryDispatchImmediateTrackPreset(CompoundCommand compound, AircraftState aircraft, TrackOwner? identity)
    {
        if (SoleUnconditionalBlockOf(compound, TrackEngine.IsTrackCommand) is not { } commands)
        {
            return false;
        }

        SimScenarioState scenario = Scenario!;
        var track = new TrackDispatchContext(Identity: identity, scenario, Redirect: ConsolidationRedirectFor(scenario), ConflictAlerts);
        foreach (ParsedCommand command in commands)
        {
            // A verb the track table has no arm for returns null; treated as a refusal so it warns instead of
            // silently applying nothing.
            CommandResult result = TrackEngine.Dispatch(command, aircraft, track) ?? ActionRefusals.HostOnly(command);
            if (!result.Success)
            {
                string warning = $"{aircraft.Callsign}: {result.Message}";
                aircraft.PendingWarnings.Add(warning);
                _logger.TrackPresetRefused(aircraft.Callsign, warning);
            }
            else
            {
                AfterTrackDispatch(command, aircraft, scenario);
            }
        }

        return true;
    }

    /// <summary>
    /// Routes an immediate (unconditional) preset that is purely STARS coordination verbs (RD, RDACK, …) to
    /// <see cref="CoordinationCommandHandler.Handle"/> acting as <paramref name="identity"/>, which
    /// <see cref="CommandDispatcher.ApplyCommand"/> has no arm for. Returns null when the compound is not such a preset;
    /// else the first refusal, or the last verb's result. No identity refuses as the typed path does with no position.
    /// </summary>
    private CommandResult? TryDispatchImmediateCoordinationPreset(CompoundCommand compound, AircraftState aircraft, TrackOwner? identity)
    {
        if (SoleUnconditionalBlockOf(compound, TrackEngine.IsCoordinationCommand) is not { } commands)
        {
            return null;
        }

        if (identity is null)
        {
            return ActionRefusals.NoActivePosition();
        }

        CommandResult result = new(true, "");
        foreach (ParsedCommand command in commands)
        {
            result =
                (command is CoordinationAutoAckCommand autoAck)
                    ? CoordinationCommandHandler.HandleGlobal(this, autoAck, identity)
                    : CoordinationCommandHandler.Handle(this, command, aircraft.Callsign, identity);
            if (!result.Success)
            {
                return result;
            }
        }

        return result;
    }

    /// <summary>
    /// Dispatches track commands (HO/TRACK/DROP/…) carried by triggered command-queue blocks. Track
    /// commands have no arm in <see cref="CommandDispatcher.ApplyCommand"/>; they must reach
    /// <see cref="TrackEngine.Dispatch"/>, which needs the live <see cref="Scenario"/> and ARTCC config.
    /// Runs inside <see cref="TickPhysics"/> (shared by the standalone sim/replay and the server tick) so
    /// the routing fires regardless of host. The block's own <c>ApplyAction</c> deliberately omits track
    /// commands (see <see cref="CommandDispatcher.EnqueueBlocks"/>), so this is the single place they
    /// execute. <see cref="CommandBlock.TrackApplied"/> guards against the per-sub-tick scan re-firing,
    /// and survives snapshot restore.
    /// </summary>
    public void ProcessTriggeredTrackBlocks()
    {
        SimScenarioState? scenario = Scenario;
        if (scenario is null)
        {
            return;
        }

        var track = new TrackDispatchContext(Identity: null, scenario, Redirect: ConsolidationRedirectFor(scenario), ConflictAlerts);
        foreach (AircraftState aircraft in World.GetSnapshot())
        {
            List<CommandBlock> blocks = aircraft.Queue.Blocks;
            for (int i = 0; i < blocks.Count; i++)
            {
                CommandBlock block = blocks[i];
                if (!block.IsApplied || !block.HasTrackCommand || block.TrackApplied)
                {
                    continue;
                }

                // Mark before dispatching so the scan never re-fires this block, even if dispatch throws.
                block.TrackApplied = true;

                foreach (ParsedCommand trackCommand in ResolveTrackCommandsForBlock(block, aircraft))
                {
                    // Null is "no arm in the track table" — a refusal like any other, never a silent success.
                    CommandResult result = TrackEngine.Dispatch(trackCommand, aircraft, track) ?? ActionRefusals.HostOnly(trackCommand);
                    if (!result.Success)
                    {
                        AbortTriggeredTrackChain(aircraft, block, result);
                        break;
                    }

                    AfterTrackDispatch(trackCommand, aircraft, scenario);
                }
            }
        }
    }

    /// <summary>
    /// Discards what stood behind a triggered block whose track command was refused with <paramref name="result"/>, and warns of
    /// both: the follow-on blocks were premised on it (e.g. "AT FIXIE HO 2B; FH 090" must not fly the heading after a failed
    /// handoff). Same contract as <see cref="FlightPhysics.ApplyBlock"/>.
    /// </summary>
    private void AbortTriggeredTrackChain(AircraftState aircraft, CommandBlock block, CommandResult result)
    {
        List<string> discarded = aircraft.Queue.DiscardChainRemainder(block);
        string label = !string.IsNullOrEmpty(block.SourceCommandText) ? block.SourceCommandText : block.NaturalDescription;
        string warning = $"{aircraft.Callsign} {label}: {result.Message}";
        if (discarded.Count > 0)
        {
            warning += $" — rest of transmission discarded: {string.Join("; ", discarded)}";
        }

        aircraft.PendingWarnings.Add(warning);
        _logger.TriggeredTrackBlockRefused(aircraft.Callsign, warning, result.Message ?? "");
    }

    /// <summary>
    /// Resolves the parsed track commands for a triggered block. Prefers the live
    /// <see cref="CommandBlock.ParsedCommands"/>; when those are absent (the block was restored from a
    /// snapshot, which does not serialize parsed commands) it re-parses
    /// <see cref="CommandBlock.SourceCommandText"/> and recovers the track commands from the matching
    /// sub-block.
    /// </summary>
    private List<ParsedCommand> ResolveTrackCommandsForBlock(CommandBlock block, AircraftState aircraft)
    {
        if (block.ParsedCommands is { } live)
        {
            return [.. live.Where(TrackEngine.IsTrackCommand)];
        }

        if (string.IsNullOrEmpty(block.SourceCommandText))
        {
            return [];
        }

        ParseResult<CompoundCommand> reparsed = CommandParser.ParseCompound(
            block.SourceCommandText,
            aircraft.FlightPlan.Route,
            ctx: FixResolutionContext.ForKeptText(aircraft.FlightPlan)
        );
        if (!reparsed.IsSuccess || reparsed.Value is not { } compound)
        {
            return [];
        }

        var trackBlocks = compound.Blocks.Where(b => b.Commands.Exists(TrackEngine.IsTrackCommand)).ToList();
        if (trackBlocks.Count == 1)
        {
            return [.. trackBlocks[0].Commands.Where(TrackEngine.IsTrackCommand)];
        }

        // Multiple sub-blocks share this source text — disambiguate by the block's at-fix trigger.
        if (block.Trigger is { Type: BlockTriggerType.ReachFix, FixName: { } fixName })
        {
            ParsedBlock? match = trackBlocks.Find(b =>
                b.Condition is AtFixCondition at && string.Equals(at.FixName, fixName, StringComparison.OrdinalIgnoreCase)
            );
            if (match is not null)
            {
                return [.. match.Commands.Where(TrackEngine.IsTrackCommand)];
            }
        }

        _logger.TrackBlockCouldNotDisambiguateRestoredTrack(aircraft.Callsign, block.SourceCommandText);
        return [];
    }

    /// <summary>
    /// Whether a deferred payload would end the running tug move, judged by the classification the phase
    /// itself applies to an incoming command (<see cref="PushbackPhase.CanAcceptCommand"/>): a TAXI /
    /// TAXIAUTO / AIRTAXI / LAND / DEL / PUSHM clears the phase and ends the tow, an ALLOWED verb
    /// (HOLD / RES / a redirecting PUSH) or a REJECTED one (a squawk, a strip op) leaves it running.
    /// Never hard-code the clearing verbs — the phase owns that list.
    ///
    /// <para>Any command of the payload counts, whichever block it sits in: a chain led by a
    /// transparent block peels that block off and re-dispatches the remainder through the phase gate,
    /// so the clearing verb reaches the phase even when it is not the first command.</para>
    /// </summary>
    private static bool EndsPushback(PushbackPhase pushback, DeferredDispatch d) =>
        CommandsOf(d).Any(cmd => AcceptanceOf(pushback, cmd)?.ClearsThePhase == true);

    /// <summary>
    /// Whether the pushback would refuse a deferred payload: it carries a command that reaches the phase gate
    /// (<see cref="CommandDispatcher.ReachesPhaseGate"/>) and the gate answers REJECTED there, or a
    /// <see cref="PushbackPastCommand"/>, which the gate lets through for its handler to refuse in its own words (a push
    /// past a point cannot change a tow under way). Dispatching one mid-tow loses it — the dispatcher surfaces the
    /// refusal and the command is gone (an <c>HS</c> at that moment has no taxi route to bind to).
    /// </summary>
    private static bool PushbackRejects(PushbackPhase pushback, DeferredDispatch d) =>
        CommandsOf(d)
            .Any(cmd =>
                (cmd is PushbackPastCommand) || (CommandDispatcher.ReachesPhaseGate(cmd) && (AcceptanceOf(pushback, cmd)?.IsRejected == true))
            );

    /// <summary>Every command of a deferred payload, in block order.</summary>
    private static IEnumerable<ParsedCommand> CommandsOf(DeferredDispatch d) => d.Payload.Blocks.SelectMany(block => block.Commands);

    /// <summary>
    /// The phase's verdict on one command, or null for a verb that never reaches the gate — an unsupported
    /// command, which <see cref="CommandDescriber.ToCanonicalType"/> throws on rather than mapping.
    /// </summary>
    private static CommandAcceptance? AcceptanceOf(PushbackPhase pushback, ParsedCommand cmd) =>
        cmd is UnsupportedCommand ? null : pushback.CanAcceptCommand(CommandDescriber.ToCanonicalType(cmd));

    private static string DescribeDeferredPayload(CompoundCommand payload)
    {
        var parts = new List<string>();
        foreach (ParsedBlock block in CommandDispatcher.DeferredPayloadAsFired(payload).Blocks)
        {
            string cmds = string.Join(", ", block.Commands.Select(CommandDescriber.DescribeNatural));
            parts.Add(cmds);
        }

        return string.Join("; then ", parts);
    }

    /// <summary>
    /// Whether a deferred <c>GIVEWAY {target} ...</c> may fire. A TAXI anywhere in the payload's first block, with the crossings
    /// chained behind it (<see cref="CommandDispatcher.FoldCrossingsIntoTaxi"/>), decides by the route it would build, whatever the
    /// geometry says (<see cref="IsDeferredTaxiClearOf"/>). The bearing/heading geometry decides when that route decides nothing,
    /// and for a TAXI with no ground layout or one whose route does not build. A TAXI whose route builds waits while the target
    /// drives no route, whatever the geometry. A PUSH, PUSHF, PUSHP or FOLLOWG in that block decides by the path it would drive
    /// (<see cref="IsDeferredPathClearOf"/>), never by the heading test while that path builds. Any other payload is left to the
    /// geometry.
    /// </summary>
    private bool IsGiveWayDeferredMet(AircraftState aircraft, DeferredDispatch deferral, string targetCallsign)
    {
        AircraftState? target = FindAircraft(targetCallsign);
        if (target is null || !target.IsOnGround)
        {
            return true; // Target gone or airborne — no conflict
        }

        List<ParsedBlock> fired = CommandDispatcher.FoldCrossingsIntoTaxi(deferral.Payload).Blocks;
        if (
            (fired.FirstOrDefault()?.Commands.OfType<TaxiCommand>().FirstOrDefault() is { } taxi)
            && (IsDeferredTaxiClearOf(aircraft, target, taxi, deferral) is { } clear)
        )
        {
            return clear;
        }

        if (fired.FirstOrDefault()?.Commands.FirstOrDefault(IsPathJudged) is { } pathed)
        {
            // Judged once a second, on the first physics sub-tick: a path preview plans a route or a tow. Replays run the same
            // sub-ticks, so they judge on the same ones.
            return (_physicsSubTick == 0) && IsDeferredPathClearOf(aircraft, target, pathed, deferral);
        }

        return IsGiveWayGeometryMet(aircraft, targetCallsign);
    }

    /// <summary>
    /// The bearing/heading pass geometry of <see cref="FlightPhysics.IsGiveWayMet"/> for a give-way to
    /// <paramref name="targetCallsign"/>.
    /// </summary>
    private bool IsGiveWayGeometryMet(AircraftState aircraft, string targetCallsign)
    {
        var trigger = new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = targetCallsign };
        return FlightPhysics.IsGiveWayMet(aircraft, trigger, FindAircraft);
    }

    /// <summary>A deferred command judged by the path it would drive (<see cref="IsDeferredPathClearOf"/>): a push of any form, or FOLLOWG.</summary>
    private static bool IsPathJudged(ParsedCommand command) => command is PushbackCommand or PushbackPastCommand or FollowGroundCommand;

    /// <summary>
    /// What the path <paramref name="command"/> would drive says of the deferral (<see cref="PreviewDeferredHeldPath"/>), by the rule a
    /// deferred TAXI's route is judged by (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/>):
    /// held while the target has still to clear a node where its remaining route meets the path, released once its tail has. A
    /// target whose route never meets the path is nothing to wait for; one driving no route (parked, holding, pushing) shows
    /// nothing passing, so the deferral waits.
    ///
    /// <para>
    /// A FOLLOWG whose lead has no path to join yet (parked, pushing, rounding an arc the follower may not drive) or that stands
    /// ahead of its lead keeps waiting. The heading test decides only where no path builds otherwise (no ground layout, a push the
    /// fire path would refuse, a FOLLOWG with no taxi path to its lead's path or no lead), and then only while the target drives a
    /// route; a target driving none still holds it there.
    /// </para>
    /// </summary>
    private bool IsDeferredPathClearOf(AircraftState aircraft, AircraftState target, ParsedCommand command, DeferredDispatch deferral)
    {
        bool drivesRoute = FlightPhysics.DrivesGiveWayTrafficRoute(target);
        HeldPathPreview preview = PreviewHeldPath(aircraft, command);
        if (preview.Path is not { } path)
        {
            LogHeldPathNotBuilt(aircraft, target, command, deferral, preview.KeepsHolding);
            return !preview.KeepsHolding && drivesRoute && IsGiveWayGeometryMet(aircraft, target.Callsign);
        }

        GroundConflictDetector.GiveWayRouteVerdict? verdict = GroundConflictDetector.GiveWayRouteVerdictOf(aircraft, target, path);
        bool clear = verdict?.Clear ?? drivesRoute;
        if (FlightPhysics.LatchGiveWayJudgement(deferral, clear, verdict?.Junction.NodeId) && _logger.IsEnabled(LogLevel.Debug))
        {
            _logger.DeferredGIVEWAYForBehindClearDeciding(
                aircraft.Callsign,
                target.Callsign,
                clear,
                verdict?.Junction.NodeId,
                verdict?.Junction.TailPastFt,
                verdict?.Junction.RequiredPastFt
            );
        }

        return clear;
    }

    /// <summary>
    /// The path a deferred push or FOLLOWG would drive <paramref name="aircraft"/> along, as a route on the ground graph, with nothing
    /// installed: the tow's (<see cref="GroundCommandHandler.PreviewPushPath"/>), or the route FOLLOWG builds to join its lead's path
    /// (<see cref="FollowRoutePlanner.PlanForCommand"/>'s <see cref="FollowRoutePlan.Joinable.PathToMerge"/>). Null with no ground
    /// layout, or when no such path builds.
    /// </summary>
    internal TaxiRoute? PreviewDeferredHeldPath(AircraftState aircraft, ParsedCommand command) => PreviewHeldPath(aircraft, command).Path;

    /// <summary>
    /// <see cref="PreviewDeferredHeldPath"/>, and whether a path that does not build keeps the deferral waiting rather than leaving
    /// it to the heading test (<see cref="PreviewFollowPath"/>).
    /// </summary>
    private HeldPathPreview PreviewHeldPath(AircraftState aircraft, ParsedCommand command)
    {
        if ((aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft)) is not { } groundLayout)
        {
            return new HeldPathPreview(null, KeepsHolding: false);
        }

        return (command is FollowGroundCommand follow)
            ? PreviewFollowPath(aircraft, follow, groundLayout)
            : new HeldPathPreview(
                GroundCommandHandler.PreviewPushPath(aircraft, command, groundLayout, () => World.GetSnapshot()),
                KeepsHolding: false
            );
    }

    /// <summary>
    /// The route <paramref name="follow"/> would build to join its lead's path (<see cref="FollowRoutePlan.Joinable.PathToMerge"/>). With
    /// none, the deferral keeps waiting while the lead has no path to join yet (<see cref="FollowRoutePlan.WaitForLead"/>) or the
    /// follower stands ahead of it (<see cref="FollowRoutePlan.FollowerAhead"/>), and is left to the heading test when no taxi path
    /// reaches the lead's path (<see cref="FollowRoutePlan.NoPath"/>) or there is no lead on the ground.
    /// </summary>
    private HeldPathPreview PreviewFollowPath(AircraftState aircraft, FollowGroundCommand follow, AirportGroundLayout groundLayout)
    {
        if (FindAircraft(follow.TargetCallsign) is not { IsOnGround: true } lead)
        {
            return new HeldPathPreview(null, KeepsHolding: false);
        }

        FollowRoutePlan plan = FollowRoutePlanner.PlanForCommand(
            groundLayout,
            aircraft,
            lead,
            () => NeighbourCandidate.OnGround(World.GetSnapshot())
        );
        return plan switch
        {
            FollowRoutePlan.Joinable joinable => new HeldPathPreview(joinable.PathToMerge, KeepsHolding: false),
            FollowRoutePlan.NoPath => new HeldPathPreview(null, KeepsHolding: false),
            _ => new HeldPathPreview(null, KeepsHolding: true),
        };
    }

    /// <summary>
    /// The path a deferred push or FOLLOWG would drive (<see cref="PreviewDeferredHeldPath"/>), or none, and whether having none keeps
    /// the deferral waiting.
    /// </summary>
    private readonly record struct HeldPathPreview(TaxiRoute? Path, bool KeepsHolding);

    /// <summary>
    /// The physics sub-tick of the second running (0-based; <see cref="RunPhysicsSubTick"/>), 0 outside one. A deferred push or
    /// FOLLOWG is judged on sub-tick 0 only.
    /// </summary>
    private int _physicsSubTick;

    /// <summary>Logs, once per change of judgement, that a deferral's path does not build: it waits, or is left to the geometry.</summary>
    private void LogHeldPathNotBuilt(
        AircraftState aircraft,
        AircraftState target,
        ParsedCommand command,
        DeferredDispatch deferral,
        bool keepsHolding
    )
    {
        bool? verdict = keepsHolding ? false : null;
        if (!FlightPhysics.LatchGiveWayJudgement(deferral, verdict, nodeId: null) || !_logger.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        string described = CommandDescriber.DescribeCommand(command);
        if (keepsHolding)
        {
            _logger.DeferredGIVEWAYForBehindPathWaits(aircraft.Callsign, target.Callsign, described);
        }
        else
        {
            _logger.DeferredGIVEWAYForBehindPathLeftTo(aircraft.Callsign, target.Callsign, described);
        }
    }

    /// <summary>
    /// The route <paramref name="taxi"/> would build for <paramref name="aircraft"/> from where it stands, resolved under the switches
    /// the fire path dispatches a deferred TAXI with, with nothing installed on the aircraft; null with no ground layout, or when the
    /// route does not build. <paramref name="isScenarioScripted"/> is whether a scenario scripted the deferral, which the fire path
    /// dispatches the TAXI with.
    /// </summary>
    internal TaxiRoute? PreviewDeferredTaxiRoute(AircraftState aircraft, TaxiCommand taxi, bool isScenarioScripted)
    {
        if ((aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft)) is not { } groundLayout)
        {
            return null;
        }

        var dispatch = new GroundCommandHandler.TaxiDispatch(
            Scenario?.AutoCrossRunwayMode ?? AutoCrossRunwayMode.Off,
            Scenario?.ActiveRunways ?? ActiveRunways.Empty,
            isScenarioScripted,
            ResultReachesController: false,
            () => World.GetSnapshot(),
            GroundCommandHandler.DepartureRunwayClearance.Taxi
        )
        {
            ClearsHeldCrossing = false,
        };
        return GroundCommandHandler.ResolveTaxiRoute(aircraft, taxi, groundLayout, dispatch);
    }

    /// <summary>
    /// What the route <paramref name="taxi"/> would build says of the deferral (<see cref="PreviewDeferredTaxiRoute"/>): the routes'
    /// verdict, final either way (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/>).
    /// Null when the route decides nothing, or fails to build, which leaves the geometry to decide.
    ///
    /// <para>
    /// The preview is the route resolution only: a TAXI the fire path would refuse for any other reason still waits for the tail
    /// first. The route is rebuilt on each judgement from live state and never kept, so a restore has nothing to restore. Deferrals
    /// have no safety timeout, as on the direct hold's junction path: stopped traffic keeps the deferral, and a fresh TAXI clears one.
    /// </para>
    /// </summary>
    private bool? IsDeferredTaxiClearOf(AircraftState aircraft, AircraftState target, TaxiCommand taxi, DeferredDispatch deferral)
    {
        if (PreviewDeferredTaxiRoute(aircraft, taxi, deferral.IsScenarioScripted) is not { } route)
        {
            if (FlightPhysics.LatchGiveWayJudgement(deferral, verdict: null, nodeId: null) && _logger.IsEnabled(LogLevel.Debug))
            {
                _logger.DeferredGIVEWAYForBehindLeftTo(aircraft.Callsign, target.Callsign);
            }

            return null;
        }

        GroundConflictDetector.GiveWayRouteVerdict? verdict = GroundConflictDetector.GiveWayRouteVerdictOf(aircraft, target, route);
        // Traffic driving no route is not left to the geometry: nothing shows it has passed, so the deferral waits.
        bool? clear = verdict?.Clear ?? (FlightPhysics.DrivesGiveWayTrafficRoute(target) ? null : false);
        if (FlightPhysics.LatchGiveWayJudgement(deferral, clear, verdict?.Junction.NodeId) && _logger.IsEnabled(LogLevel.Debug))
        {
            _logger.DeferredGIVEWAYForBehindClearDeciding(
                aircraft.Callsign,
                target.Callsign,
                clear,
                verdict?.Junction.NodeId,
                verdict?.Junction.TailPastFt,
                verdict?.Junction.RequiredPastFt
            );
        }

        return clear;
    }
}

internal static partial class SimulationEngineDeferredCommandsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Deferred] {Callsign}: {Command} held until pushback completes")]
    internal static partial void DeferredHeldUntilPushbackCompletes(this ILogger logger, string callsign, string command);

    [LoggerMessage(Level = LogLevel.Information, Message = "[Deferred] {Callsign}: {Condition} → {Payload}")]
    internal static partial void Deferred(this ILogger logger, string callsign, string condition, string payload);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Deferred] {Callsign}: dispatch failed — {Message}")]
    internal static partial void DeferredDispatchFailed(this ILogger logger, string callsign, string? message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Track] {Callsign}: refused — {Message}")]
    internal static partial void TrackPresetRefused(this ILogger logger, string callsign, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[TrackBlock] {Callsign}: refused ({Reason}) — {Message}")]
    internal static partial void TriggeredTrackBlockRefused(this ILogger logger, string callsign, string message, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TrackBlock] {Callsign}: could not disambiguate restored track block from source '{Source}'")]
    internal static partial void TrackBlockCouldNotDisambiguateRestoredTrack(this ILogger logger, string callsign, string source);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Deferred GIVEWAY for {Callsign} behind {Target}: left to the geometry, its taxi route does not build"
    )]
    internal static partial void DeferredGIVEWAYForBehindLeftTo(this ILogger logger, string callsign, string target);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Deferred GIVEWAY for {Callsign} behind {Target}: left to the geometry, the path of {Command} does not build"
    )]
    internal static partial void DeferredGIVEWAYForBehindPathLeftTo(this ILogger logger, string callsign, string target, string command);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Deferred GIVEWAY for {Callsign} behind {Target}: waits, {Command} has no path to join its lead yet"
    )]
    internal static partial void DeferredGIVEWAYForBehindPathWaits(this ILogger logger, string callsign, string target, string command);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Deferred GIVEWAY for {Callsign} behind {Target}: clear={Clear}, deciding node {Node}, "
            + "tail past {TailPast:F0} ft (needs {Required:F0} ft)"
    )]
    internal static partial void DeferredGIVEWAYForBehindClearDeciding(
        this ILogger logger,
        string callsign,
        string target,
        bool? clear,
        int? node,
        double? tailPast,
        double? required
    );
}
