using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Simulation.Actions;

/// <summary>
/// Routes a controller action once, in Yaat.Sim. Every entry point — a fresh command from a controller or an AI
/// position (<see cref="Issue(ActionInput, IActionHost)"/>), a command applied back from a recording
/// (<see cref="Apply(RecordedCommand, IActionHost)"/>), a derived record (<see cref="ApplyRecorded(RecordedAction, IActionHost)"/>) —
/// goes through the same stages: strip the <c>AS</c> prefix; refuse a chain containing a non-compoundable verb; split a
/// compound of scoped specials into units and route each; classify; resolve the scope (a global command resolves
/// nothing, an aircraft-scoped one refuses identically on every run kind when the aircraft is missing) and the issuing
/// identity; run the <see cref="ArmTable"/> row. A fresh action's record is appended to the action log through
/// <see cref="SimulationEngine.RecordAction"/> (the one append site, gated by the run profile), accepted or not; an
/// action applied from a record is never re-recorded, and when its live verdict is known and differs from the replay's
/// a <c>replay-fidelity</c> warning is logged — the instrument that turns a bundle's snapshot/log disagreement into a
/// named cause.
/// </summary>
public sealed class ActionRouter
{
    private static readonly ILogger Log = SimLog.CreateLogger("ActionRouter");

    private readonly SimulationEngine _engine;

    internal ActionRouter(SimulationEngine engine)
    {
        _engine = engine;
    }

    /// <summary>The arm the most recent action took; null before the first.</summary>
    public ActionTrace? LastTrace { get; private set; }

    /// <summary>A fresh action on the bare host: consumers discarded.</summary>
    public ActionOutcome Issue(ActionInput input) => Issue(input, _engine.BareHost);

    public ActionOutcome Issue(ActionInput input, IActionHost host)
    {
        if (input.Baked is not null)
        {
            throw new ArgumentException("A fresh action carries no baked draws — use Apply for a recorded command", nameof(input));
        }

        return Route(input, host, record: null);
    }

    /// <summary>A recorded command on the bare host.</summary>
    public ActionOutcome Apply(RecordedCommand record) => Apply(record, _engine.BareHost);

    public ActionOutcome Apply(RecordedCommand record, IActionHost host)
    {
        var input = new ActionInput(record.Callsign, record.Command, record.ConnectionId, record.Initials, BakedDraws.Of(record));
        return Route(input, host, record);
    }

    /// <summary>A recorded action of any type on the bare host.</summary>
    public CommandResult ApplyRecorded(RecordedAction action) => ApplyRecorded(action, _engine.BareHost);

    /// <summary>
    /// Applies one recorded action: a command through <see cref="Apply(RecordedCommand, IActionHost)"/>, a derived
    /// record (spawn, live-traffic sample or removal, flight-plan amendment, beacon recycle, weather, setting,
    /// generators, STARS shared state, clearance, hold annotation, ERAM entry, ERAM CRR group, ERAM room entry, ASDE-X or SAID
    /// mutation, ASDE-X safety-logic push, strip request, strip ink stroke, CRC attendance, a <c>.AUTOTRACK</c> roster change) through
    /// its Sim applier with the host told what changed. A chat line and a diagnostic record apply
    /// nothing. A derived record the live room applied whose apply refuses here — its aircraft is gone, an ERAM entry's
    /// guard answers differently — logs a <c>replay-fidelity</c> warning like a command whose verdict changed.
    /// </summary>
    public CommandResult ApplyRecorded(RecordedAction action, IActionHost host)
    {
        switch (action)
        {
            case RecordedAircraftSpawn spawn:
                _engine.ApplyRecordedAircraftSpawn(spawn);
                if (_engine.World.FindAircraft(spawn.Aircraft.Callsign) is { } spawned)
                {
                    HandOverSpawn(host, spawned);
                }
                return Applied;
            case RecordedLiveTrafficSample sample:
                // A shadow skips the spawn hooks on replay as it does live, and the host hears of a spawn the way the
                // sync tells it — only when the sample did spawn one.
                if (_engine.ApplyRecordedLiveTrafficSample(sample))
                {
                    host.OnLiveTrafficSpawned(_engine.World.FindAircraft(sample.Callsign)!, sample.Sample.Source);
                }
                return Applied;
            case RecordedLiveTrafficRemoval removal:
                _engine.ApplyRecordedLiveTrafficRemoval(removal);
                host.OnAircraftDeleted(removal.Callsign, lastState: null);
                return Applied;
            case RecordedCommand command:
                return Apply(command, host).Result;
            case RecordedAmendFlightPlan amend:
                // A live amendment that failed was never recorded, so a refusal here is a replay-fidelity break: warn,
                // and print no strip for an amendment that did not land.
                CommandResult amended = _engine.AmendFlightPlan(amend.Callsign, amend.Amendment);
                if (!amended.Success)
                {
                    WarnOnRefusedRecord(amend, amended);
                    return amended;
                }

                _engine.ReprintDepartureStripAfterAmendment(amend.Callsign, amend.StripId);
                _engine.DrainStateChangesInto(host);
                return Applied;
            case RecordedRequestNewBeaconCode recycle:
                _engine.RequestNewBeaconCode(recycle.Callsign, recycle.AssignedByFacilityId, recycle.AssignedBySectorId);
                return Applied;
            case RecordedWeatherChange weather:
                _engine.ApplyRecordedWeatherChange(weather);
                host.OnWeatherChanged();
                return Applied;
            case RecordedSettingChange setting:
                _engine.ApplySettingChange(setting);
                return Applied;
            case RecordedArrivalGeneratorsChange generators:
                _engine.ApplyGeneratorsJson(generators.GeneratorsJson);
                return Applied;
            default:
                CommandResult result = ApplyStateRecord(action, host);
                if (!result.Success)
                {
                    WarnOnRefusedRecord(action, result);
                }

                return result;
        }
    }

    /// <summary>A fresh derived record on the bare host.</summary>
    public CommandResult IssueDerived(RecordedAction action) => IssueDerived(action, _engine.BareHost);

    /// <summary>
    /// A derived record produced now rather than read back from the log — a CRC handler's shared-state, clearance,
    /// hold-annotation, ERAM, CRR-group, ERAM room, strip-request, strip-ink, ASDE-X / SAID, safety-logic or <c>.AUTOTRACK</c> write, or the live
    /// host's derived CRC attendance. Applied through the same body a replay uses and appended to the action log only when it applied, so
    /// the log never carries a write the room refused; a refusal here is the live verdict, not a fidelity break, and is
    /// not warned about.
    /// </summary>
    public CommandResult IssueDerived(RecordedAction action, IActionHost host)
    {
        CommandResult result = ApplyStateRecord(action, host);
        if (result.Success)
        {
            _engine.RecordAction(action);
        }

        return result;
    }

    /// <summary>
    /// The records of state a CRC handler writes plus the live host's recorded inputs — the derived attendance and a
    /// <c>.AUTOTRACK</c> roster change — applied through the one body each has, with what the body touched handed to
    /// the host before the verdict is, exactly as <see cref="Finish"/> does for a routed command.
    /// </summary>
    private CommandResult ApplyStateRecord(RecordedAction action, IActionHost host)
    {
        CommandResult result = ApplyStateRecordCore(action, host);
        _engine.DrainStateChangesInto(host);
        return result;
    }

    private CommandResult ApplyStateRecordCore(RecordedAction action, IActionHost host)
    {
        switch (action)
        {
            case RecordedStarsSharedStateChange shared:
                return ApplyToAircraft(shared.Callsign, ac => TrackEngine.ApplySharedState(ac, shared.TcpId, shared.State));
            case RecordedClearanceChange clearance:
                return ApplyToAircraft(clearance.Callsign, ac => ac.Clearance = AircraftClearance.FromSnapshot(clearance.Clearance));
            case RecordedHoldAnnotationChange hold:
                return ApplyToAircraft(
                    hold.Callsign,
                    ac =>
                        ac.HoldAnnotation = hold.HoldAnnotation is null
                            ? new AircraftHoldAnnotation()
                            : AircraftHoldAnnotation.FromSnapshot(hold.HoldAnnotation)
                );
            case RecordedEramEntry entry:
                return ApplyEramEntry(entry);
            case RecordedEramCrrGroup group:
                _engine.ApplyCrrGroup(group);
                return Applied;
            case RecordedEramRoomEntry roomEntry:
                return _engine.ApplyEramRoomEntry(roomEntry)
                    ? Applied
                    : new CommandResult(false, $"Malformed ERAM room entry '{roomEntry.Entry}' for {roomEntry.FacilityId}");
            case RecordedAsdexMutation asdex:
                _engine.ApplyAsdexMutation(asdex, host);
                return Applied;
            case RecordedSaidMutation said:
                _engine.ApplySaidMutation(said, host);
                return Applied;
            case RecordedStripRequest request:
                return StripRequests.PrintRequestedStrip(_engine, request);
            case RecordedStripInk ink:
                return StripMutations.AppendInk(_engine.Strips, ink.StripId, ink.Stroke);
            case RecordedAsdexSafetyLogicChange safetyLogic:
                _engine.ApplyRecordedAsdexSafetyLogic(safetyLogic);
                return Applied;
            case RecordedAttendanceChange attendance:
                _engine.Attendance.Replace(attendance.AttendedPositionIds, _engine.Scenario?.ArtccConfig);
                return Applied;
            case RecordedAutoTrackChange change:
                return _engine.ApplyAutoTrackChange(change);
            default:
                return Applied;
        }
    }

    /// <summary>
    /// An aircraft a recorded action put into the world: the engine's spawn hooks first (what a spawn queues is engine
    /// state every run kind carries), then the host's tail. Same order as <see cref="ActionArms"/>' spawn arms and the
    /// pre-physics spawns, so a client learns the callsign before the PDC for it.
    /// </summary>
    private void HandOverSpawn(IActionHost host, AircraftState aircraft)
    {
        _engine.AfterAircraftSpawned(aircraft);
        host.OnAircraftSpawned(aircraft);
    }

    private CommandResult ApplyToAircraft(string callsign, Action<AircraftState> apply)
    {
        AircraftState? aircraft = _engine.FindAircraft(callsign);
        if (aircraft is null)
        {
            return ActionRefusals.AircraftNotFound(callsign);
        }

        apply(aircraft);
        return Applied;
    }

    private CommandResult ApplyEramEntry(RecordedEramEntry entry)
    {
        AircraftState? aircraft = _engine.FindAircraft(entry.Callsign);
        if (aircraft is null)
        {
            return ActionRefusals.AircraftNotFound(entry.Callsign);
        }

        EramEntryContext context = EramContextOf(entry);
        CommandResult result = EramEntryEngine.Apply(aircraft, entry.Entry, context);
        if (result.Success)
        {
            // Only the entries that act as a position (a track started, coasted or handed off) carry an identity.
            _engine.SoloTrainingEvaluator.Gradability.RecordTrackAction(_engine.Scenario?.StudentPosition, issuedByStudent: null, context.Identity);
        }

        return result;
    }

    /// <summary>The position an ERAM entry acts as, the room it acts in, and the swept pose it was recorded with.</summary>
    private EramEntryContext EramContextOf(RecordedEramEntry entry)
    {
        SimScenarioState? scenario = _engine.Scenario;
        TrackOwner? identity =
            (entry.IdentityCode is null) || (scenario is null)
                ? null
                : TrackResolver.ResolveTcpToOwner(scenario, entry.IdentityCode, facilityHint: null);
        ConsolidationRedirect? redirect = scenario is null
            ? null
            : new ConsolidationRedirect(scenario, _engine.ConsolidationState, _engine.Attendance.IsTcpAttended);
        SweptPose? swept =
            ((entry.SweptLat is { } lat) && (entry.SweptLon is { } lon) && (entry.SweptTrackDeg is { } track) && (entry.SweptSimSeconds is { } at))
                ? new SweptPose(new LatLon(lat, lon), track, at)
                : null;
        return new EramEntryContext(identity, scenario, redirect, _engine.EramConflicts, swept);
    }

    private static readonly CommandResult Applied = new(true);

    private static void WarnOnRefusedRecord(RecordedAction record, CommandResult result) =>
        Log.ReplayFidelityAtTWasApplied(record, record.ElapsedSeconds, result.Message ?? "(no message)");

    /// <summary>One pass through the router: the action, the host applying it, and the record it came from (null when fresh).</summary>
    private readonly record struct Routing(ActionInput Input, IActionHost Host, RecordedCommand? Record)
    {
        /// <summary>The classified command, set once the classification has run; null before it and for a body that does not parse.</summary>
        public ParsedCommand? Parsed { get; init; }
    }

    /// <summary>
    /// The server's test for "this diverges a tape being played back": true when the arm that routing
    /// <paramref name="command"/> as a fresh action reaches carries <see cref="RecordingPolicy.Text"/>. That is the policy
    /// question, not a prediction that the log grows — <see cref="Finish"/> appends only when the engine also has a
    /// <see cref="SimulationEngine.Scenario"/>, and <see cref="SimulationEngine.RecordAction"/> only when its
    /// <see cref="RunProfile.RecordsActions"/> is set, so on a replay-profile engine no command appends anything and the
    /// policy is still the answer the server wants. It decomposes the text exactly as <see cref="Route"/> does —
    /// the <c>AS</c> prefix stripped first, the two chain refusals answering true because the refusal is itself recorded,
    /// a compound of scoped specials answering for its units — and reads the verdict off the same <see cref="ArmTable"/>
    /// row <see cref="Route"/> runs, so the two cannot disagree about a verb. A body that parses to nothing classifies to
    /// <see cref="RecordedCommandKind.Compound"/> and records, exactly as it does live — unless it is a single verb sent
    /// without a selection, which classifies to <see cref="RecordedCommandKind.MalformedGlobal"/> and records nothing.
    /// <c>WouldRecord_AgreesWithTheLog</c> checks the mirror against a log that actually grows, which is why it issues into a recording engine: on a
    /// replay-profile one the log stays empty for every verb and the comparison would prove nothing.
    /// </summary>
    public static bool WouldRecord(string command)
    {
        // Mirrors Route's decomposition below, in the same order: the two must be changed together, and
        // ActionRouterTests.WouldRecord_AgreesWithTheLog is the behavioural check that they still agree.
        (string? remainder, string? _) = TrackResolver.ExtractAsPrefix(command);

        // Route parses its chain checks with the aircraft's airports too, which a command's text alone does not name.
        var fixes = FixResolutionContext.ForKeptText(null);
        ConditionStandIns judged = RouteFixAliasText.StandInForConditions(remainder, CanonicalScheme);
        if (ChainRefusal(judged, fixes) is not null)
        {
            return true;
        }

        if (TrySplitUnits(judged, fixes, out List<CompoundUnit> units))
        {
            return units.Any(unit => WouldRecord(unit.Text));
        }

        // A fix picked for the line, or the refusal of one that names nothing, leaves the line on an arm of the same policy.
        return ArmTable.For(RecordedCommandClassifier.Classify(remainder).Kind).Recording == RecordingPolicy.Text;
    }

    /// <summary>The canonical scheme a routed command's text is written in.</summary>
    private static readonly CommandScheme CanonicalScheme = CommandScheme.Default();

    /// <summary>
    /// Why <paramref name="judged"/> cannot be run as a chain, in words that name its aliases as they were sent, or null.
    /// <para>
    /// A chain containing a rejection-set verb (PAUSE, spawn, flight-plan ops, room-wide commands) has no chained semantics:
    /// routed as one compound it would swallow the tail or queue a block that no-ops at fire time.
    /// </para>
    /// <para>
    /// <c>CTO, R270</c> is the mis-spelling of the departure modifier <c>CTO MR270</c>: the turn is refused on the ground, so the
    /// block would clear the aircraft for takeoff and drop half of what was typed. Refused whole, naming the modifier. The
    /// sequential <c>CTO; R270</c> queues the turn until airborne and is left alone.
    /// </para>
    /// </summary>
    private static CommandResult? ChainRefusal(ConditionStandIns judged, FixResolutionContext fixes)
    {
        string line = judged.Text;
        if (CompoundPolicy.FindNonCompoundableInChain(line, fixes) is { } nonCompoundable)
        {
            string described = judged.Restore(CommandDescriber.DescribeCommand(nonCompoundable));
            return new CommandResult(false, $"{described} cannot be part of a chained command");
        }

        return (CompoundPolicy.FindTakeoffPairedWithImmediateTurn(line, fixes) is { } pairedTurn)
            ? new CommandResult(false, judged.Restore(CompoundPolicy.TakeoffPairedWithImmediateTurnMessage(pairedTurn)))
            : null;
    }

    /// <summary>
    /// The units of a compound that concatenates a track/coordination/strip/TDLS command with ';'/',', each as it was sent. Such a
    /// line cannot be classified as one command: the single-command parser would swallow the separator tail as an argument.
    /// </summary>
    private static bool TrySplitUnits(ConditionStandIns judged, FixResolutionContext fixes, out List<CompoundUnit> units)
    {
        bool splits = CompoundPolicy.TrySplitSpecialCompound(judged.Text, out units, fixes);
        units = units.ConvertAll(unit => unit with { Text = judged.Restore(unit.Text) });
        return splits;
    }

    /// <summary>
    /// The one routing pass. <see cref="WouldRecord"/> mirrors this decomposition to answer whether a command records
    /// without running it; a change to the stages below belongs in both.
    /// </summary>
    private ActionOutcome Route(ActionInput input, IActionHost host, RecordedCommand? record)
    {
        var routing = new Routing(input, host, record);
        (string? remainder, string? asOverrideTcp) = TrackResolver.ExtractAsPrefix(input.Command);

        // The chain checks parse with the target aircraft's airports, as its dispatch will, so a fix that is only a CIFP
        // terminal waypoint of them neither fails a check open nor stops a split; a flown-route alias still to be picked parses
        // for the same reason, and a made-up fix stands in for one that a condition waits for.
        var targetFixes = FixResolutionContext.ForKeptText(_engine.FindAircraft(input.Callsign)?.FlightPlan);
        ConditionStandIns judged = RouteFixAliasText.StandInForConditions(remainder, CanonicalScheme);
        if (ChainRefusal(judged, targetFixes) is { } refusal)
        {
            var refusalTrace = new ActionTrace(RecordedCommandKind.Compound, ActionScope.Aircraft);
            return Finish(routing, refusal, refusalTrace, RecordingPolicy.Text, ctx: null);
        }

        return TrySplitUnits(judged, targetFixes, out List<CompoundUnit> units)
            ? RouteUnits(routing, asOverrideTcp, units)
            : RouteLine(routing, asOverrideTcp, remainder);
    }

    /// <summary>A line that runs as one: its text with the aliases picked on sending picked, what it classifies to, and why it is refused.</summary>
    private readonly record struct PickedLine(string Text, RecordedCommandClassifier.Classification Classification, CommandResult? Refusal);

    /// <summary>
    /// Picks the flown-route aliases of a line addressed to an aircraft, off the route it flies now; those of a part that waits stay
    /// for it, a line for any arm but the aviation one has every alias picked, and one that names nothing refuses the line in the
    /// picker's words. A line that names no aircraft in the world, or one not addressed to an aircraft, is left as it was sent.
    /// </summary>
    private PickedLine PickOnReceipt(string line, string callsign)
    {
        RecordedCommandClassifier.Classification sent = RecordedCommandClassifier.Classify(line);
        bool addressesAircraft = (sent.Scope == ActionScope.Aircraft) || (sent.Kind == RecordedCommandKind.Strip);
        if (!addressesAircraft || (_engine.FindAircraft(callsign) is not { } aircraft))
        {
            return new PickedLine(line, sent, null);
        }

        if (!RouteFixAliasText.TryPickOnSending(line, CanonicalScheme, aircraft, out string picked, out string? unnamed))
        {
            return new PickedLine(line, sent, new CommandResult(false, unnamed));
        }

        return (picked == line) ? new PickedLine(line, sent, null) : new PickedLine(picked, RecordedCommandClassifier.Classify(picked), null);
    }

    /// <summary>Routes a line that is one unit: picks its aliases, classifies it, resolves its scope and runs its arm.</summary>
    private ActionOutcome RouteLine(Routing routing, string? asOverrideTcp, string remainder)
    {
        (ActionInput? input, IActionHost? host, RecordedCommand? record) = routing;
        PickedLine line = PickOnReceipt(remainder, input.Callsign);
        RecordedCommandClassifier.Classification classification = line.Classification;
        ActionArm arm = ArmTable.For(classification.Kind);
        var trace = new ActionTrace(arm.Kind, arm.Scope);
        routing = routing with { Parsed = classification.Parsed };
        if (line.Refusal is { } unnamed)
        {
            return Finish(routing, unnamed, trace, arm.Recording, ctx: null);
        }

        // A kind that is never recorded (the session clock, bookmarks, the SHOW query) is never applied from a record
        // either: the legacy PAUSE / SIMRATE / BM records older recordings carry must not pause a rewind or re-add a
        // bookmark. A malformed global verb parses to nothing and its arm only refuses, so a record of one (recorded
        // as a rejected compound before it had a kind of its own) answers the same refusal as live.
        if ((record is not null) && (arm.Recording == RecordingPolicy.Never) && (classification.Parsed is { } neverApplied))
        {
            string verb = CommandDescriber.DescribeCommand(neverApplied);
            return Finish(routing, new CommandResult(false, $"{verb} is not applied from a recording"), trace, arm.Recording, ctx: null);
        }

        AircraftState? aircraft = null;
        if (arm.Scope == ActionScope.Aircraft)
        {
            aircraft = _engine.FindAircraft(input.Callsign);
            if (aircraft is null)
            {
                return Finish(routing, ActionRefusals.AircraftNotFound(input.Callsign), trace, arm.Recording, ctx: null);
            }
        }

        var ctx = new ArmContext
        {
            Engine = _engine,
            Host = host,
            Input = input,
            Remainder = line.Text,
            AsOverrideTcp = asOverrideTcp,
            Parsed = classification.Parsed,
            Aircraft = aircraft,
            Identity = _engine.Scenario is null ? null : _engine.ResolveIdentity(input.ConnectionId, asOverrideTcp),
        };

        CommandResult result = arm.Run(ctx);
        RecordStudentTrackAction(ctx, arm.Kind, result);
        return Finish(routing, result, trace, arm.Recording, ctx);
    }

    /// <summary>
    /// Tells solo scoring of an accepted track or handoff action, which never reaches the evaluator as an instruction to a
    /// pilot does.
    /// </summary>
    private void RecordStudentTrackAction(ArmContext ctx, RecordedCommandKind kind, CommandResult result)
    {
        if ((result.Success) && (IsTrackAction(kind)) && (!DropsUnsupportedBlock(ctx)) && (ctx.Origin != DispatchOrigin.ControllerAi))
        {
            _engine.SoloTrainingEvaluator.Gradability.RecordTrackAction(_engine.Scenario?.StudentPosition, ctx.IssuedByStudent, ctx.Identity);
        }
    }

    private static bool IsTrackAction(RecordedCommandKind kind) =>
        kind
            is RecordedCommandKind.TrackOwnership
                or RecordedCommandKind.AcceptAllHandoffs
                or RecordedCommandKind.InitiateHandoffAll
                or RecordedCommandKind.Reposition;

    /// <summary>The drop of an unsupported data block, which the host sends itself to undo a refused flight plan.</summary>
    private static bool DropsUnsupportedBlock(ArmContext ctx) => (ctx.Parsed is DropTrackCommand) && (ctx.Aircraft is { Ghost.IsUnsupported: true });

    /// <summary>
    /// Routes the units of a scoped-special compound in order — each is recorded on its own, so replay stays
    /// per-unit — and joins their messages the way an aviation compound's response reads: parallel units with
    /// <c>", "</c>, sequential blocks with <c>" ; then "</c>. A recorded compound's verdict is checked once, on the whole.
    /// </summary>
    private ActionOutcome RouteUnits(Routing routing, string? asOverrideTcp, List<CompoundUnit> units)
    {
        (ActionInput? input, IActionHost? host, RecordedCommand? record) = routing;
        string prefix = asOverrideTcp is null ? "" : $"AS {asOverrideTcp} ";
        var messages = new List<(int BlockIndex, string Message)>();
        bool allSuccess = true;
        ActionTrace last = default;
        foreach (CompoundUnit unit in units)
        {
            string unitCommand = prefix + unit.Text;
            ActionInput unitInput = input with { Command = unitCommand };
            RecordedCommand? unitRecord = record is null ? null : record with { Command = unitCommand, Accepted = null };
            ActionOutcome sub = Route(unitInput, host, unitRecord);
            allSuccess &= sub.Result.Success;
            if (!string.IsNullOrEmpty(sub.Result.Message))
            {
                messages.Add((unit.BlockIndex, sub.Result.Message));
            }

            last = sub.Trace;
        }

        string combined = string.Join(
            " ; then ",
            messages.GroupBy(m => m.BlockIndex).OrderBy(g => g.Key).Select(g => string.Join(", ", g.Select(m => m.Message)))
        );
        var result = new CommandResult(allSuccess, combined);
        if (record is not null)
        {
            WarnOnVerdictChange(record, result);
        }

        LastTrace = last;
        return new ActionOutcome(result, null, last);
    }

    private ActionOutcome Finish(Routing routing, CommandResult result, ActionTrace trace, RecordingPolicy recording, ArmContext? ctx)
    {
        LastTrace = trace;

        // Whatever the arm touched reaches the host before the result does — fresh or recorded, accepted or refused —
        // so a live command's broadcast still precedes its response and a playback pushes per record.
        _engine.DrainStateChangesInto(routing.Host);

        if (routing.Record is { } record)
        {
            WarnOnVerdictChange(record, result);
            return new ActionOutcome(result, null, trace);
        }

        ActionInput input = routing.Input;
        RecordedCommand? toRecord = null;
        if ((recording == RecordingPolicy.Text) && _engine.Scenario is { } scenario)
        {
            toRecord = new RecordedCommand(
                scenario.ElapsedSeconds,
                input.Callsign,
                RecordedText(input.Command, routing.Parsed),
                input.Initials,
                input.ConnectionId
            )
            {
                ReactionDelaySeconds = ctx?.ReactionDelaySeconds,
                SpawnJitterSeconds = ctx?.SpawnJitterSeconds,
                SpawnedAircraft = ctx?.SpawnedAircraft,
                IssuedAtUtc = ctx?.IssuedAtUtc,
                StripId = ctx?.StripId,
                Accepted = result.Success,
                IssuedByStudent = input.IssuedByStudent,
                Source = input.Source,
                ChecksNavaidCapability = input.ChecksNavaidCapability,
            };
            _engine.RecordAction(toRecord);
        }

        return new ActionOutcome(result, toRecord, trace);
    }

    /// <summary>
    /// The text a log entry and a recording carry for <paramref name="command"/>: a <c>TTP</c> route records the
    /// <c>TAXI … @GATE</c> its parse expands it to, so the log, the echo and a replay on a build without the verb all say the
    /// same thing. A command with another leading verb, or one that did not parse to a taxi, keeps the text as sent.
    /// </summary>
    private static string RecordedText(string command, ParsedCommand? parsed)
    {
        string firstToken = command.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return (parsed is TaxiCommand taxi) && CommandRegistry.IsAliasFor(CanonicalCommandType.TaxiToParking, firstToken)
            ? CommandDescriber.DescribeCommand(taxi)
            : command;
    }

    /// <summary>
    /// A recorded command rejected on replay is usually expected — the live session rejected it too (a <c>TDLSS</c> to a
    /// parked aircraft, a verb the bare host refuses). Logged at Debug so a command that stopped taking effect because
    /// the replay layout drifted from the captured one can be surfaced; a verdict the record contradicts is a warning.
    /// </summary>
    private static void WarnOnVerdictChange(RecordedCommand record, CommandResult result)
    {
        if (!result.Success)
        {
            LogReplayRejection(record, result);
        }

        if (record.Accepted is bool accepted && accepted != result.Success)
        {
            Log.ReplayFidelityForAtTWas(
                record.Command,
                record.Callsign,
                record.ElapsedSeconds,
                accepted ? "accepted" : "rejected",
                result.Success ? "accepted" : "rejected",
                result.Message ?? "(no message)"
            );
        }
    }

    /// <summary>Logs at Debug that the recorded command was rejected on replay, with the rejection's message.</summary>
    private static void LogReplayRejection(RecordedCommand record, CommandResult result)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ReplayForAtTWasRejected(record.Command, record.Callsign, record.ElapsedSeconds, result.Message ?? "(no message)");
        }
    }
}

internal static partial class ActionRouterLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "replay-fidelity: {Record} at t={Seconds} was applied live but refused on replay — {Message}")]
    internal static partial void ReplayFidelityAtTWasApplied(this ILogger logger, RecordedAction record, double seconds, string message);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "replay-fidelity: '{Command}' for {Callsign} at t={Seconds} was {LiveVerdict} live but {ReplayVerdict} on replay — {Message}"
    )]
    internal static partial void ReplayFidelityForAtTWas(
        this ILogger logger,
        string command,
        string callsign,
        double seconds,
        string liveVerdict,
        string replayVerdict,
        string message
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "replay: '{Command}' for {Callsign} at t={Seconds} was rejected — {Message}")]
    internal static partial void ReplayForAtTWasRejected(this ILogger logger, string command, string callsign, double seconds, string message);
}
