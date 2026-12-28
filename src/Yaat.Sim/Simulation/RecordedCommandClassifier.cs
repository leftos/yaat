using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Simulation;

/// <summary>
/// High-level kind of a controller command: the key into <see cref="Actions.ArmTable"/>, which the
/// <see cref="Actions.ActionRouter"/> looks up for every command on every run kind — the live room, a Sim replay, a
/// server reconstruction, the bare test engine. Before the router, live and the two replay paths kept parallel
/// parse-and-decide flows that drifted apart (commit 1f8d1f66 patched the Sim side to fall through to
/// <see cref="CommandParser.ParseCompound"/> on single-parse failure; the server side was not ported and silently
/// dropped every recorded compound command in regenerated bug-bundle snapshots).
///
/// <para>
/// Every <see cref="ParsedCommand"/> subtype has exactly one kind, and every kind has one
/// <see cref="ActionScope"/> (<see cref="RecordedCommandClassifier.ScopeOf"/>). There is no default arm:
/// <see cref="RecordedCommandClassifier.ClassifyParsed"/> throws for a subtype nothing has claimed, so adding a
/// command type means deciding what it is addressed to before it can be recorded and replayed. The default it
/// replaced routed every unclaimed type to <see cref="Compound"/>, which was safe for an aircraft-scoped command and
/// silently dropped every global one at the appliers' aircraft-exists guard (<c>SQALL</c>, <c>TAXIALL</c>, <c>ADD</c>,
/// <c>ASDXALERTS</c>, the TDLS verbs — the 2026-09-05 audit).
/// </para>
/// </summary>
public enum RecordedCommandKind
{
    /// <summary>
    /// An aviation instruction — anything <see cref="CommandDispatcher"/> owns, including a multi-verb chain the
    /// single-command parser cannot read. Routes through <see cref="CommandParser.ParseCompound"/> +
    /// <see cref="CommandDispatcher.DispatchCompound"/> against the addressed aircraft.
    /// </summary>
    Compound,

    /// <summary>The <c>SAY*</c> queries — dispatcher-owned, answered with a terminal line.</summary>
    Say,

    /// <summary>
    /// <c>SHOWAT</c> / <c>SHOWCOND</c> — the aircraft's pending conditionals, read back only to the issuing connection.
    /// A query with no state effect, so deliberately never recorded.
    /// </summary>
    ShowQueued,

    /// <summary>
    /// <c>FP</c> / <c>VP</c> / <c>DA</c> / <c>REMARKS</c> — the flight-plan verbs, filed on every run kind through the Sim's
    /// flight-plan arm (<see cref="Actions.ActionArms.FlightPlan"/>), which applies them through
    /// <see cref="SimulationEngine.AmendFlightPlan"/> and records the <see cref="RecordedAmendFlightPlan"/> the state travels in. Never
    /// through <see cref="CommandDispatcher"/>, whose phase gate would read a flight-plan edit as a non-additive command and cancel a hold.
    /// </summary>
    FlightPlan,
    Delete,

    /// <summary>
    /// <c>UNASSUME</c> — an aircraft assumed from live traffic goes back to the feed. Its own kind rather than
    /// <see cref="Delete"/>'s: the aircraft leaves the world the same way, but the feed suppression a <c>DEL</c>
    /// records must not be applied, or the next sync would never re-spawn the shadow.
    /// </summary>
    Unassume,
    DeleteQueued,
    TrackOwnership,
    GhostTrack,
    Reposition,
    Strip,
    Coordination,

    /// <summary>RDAUTO — coordination auto-acknowledge for a position, no aircraft.</summary>
    GlobalCoordination,
    Consolidate,
    Deconsolidate,
    SpawnNow,
    SpawnDelay,
    SquawkAll,
    AcceptAllHandoffs,
    InitiateHandoffAll,

    /// <summary><c>NOTE</c> — a free-text instructor note on the aircraft; never projected to CRC.</summary>
    Note,

    /// <summary><c>TIMER</c> — a countdown timer on the scenario clock, keyed by callsign; applied by <see cref="TimerCommandApplier"/>.</summary>
    Timer,
    HoldForRelease,
    DisarmHoldForRelease,
    ReleaseDeparture,

    /// <summary>ARWY — replace, clear or show one airport's active runways.</summary>
    ActiveRunways,

    /// <summary>TAXIALL — every aircraft at parking taxis to the named runway.</summary>
    TaxiAll,

    /// <summary>TDLSOPS — a facility's active operational configuration.</summary>
    TdlsOps,

    /// <summary>TDLSQ / TDLSS / TDLSW / TDLSD — one aircraft's PDC lifecycle.</summary>
    Tdls,

    /// <summary>ASDXALERTS — clear every ASDE-X alert inhibit in the room.</summary>
    AsdexEnableAllAlerts,

    /// <summary>ADD — spawn an aircraft from a spawn spec (draws the shared RNG live).</summary>
    AddAircraft,

    /// <summary>CFR — a departure's release window (wall-clock UTC live).</summary>
    Cfr,

    /// <summary>A bare AS — the issuing connection's active position, no aircraft.</summary>
    SetActivePosition,

    /// <summary>BM — timeline bookmarks; deliberately never recorded.</summary>
    Bookmark,

    /// <summary>FLAG — a timeline bookmark about the addressed aircraft or none; deliberately never recorded.</summary>
    Flag,

    /// <summary>PAUSE / UNPAUSE / SIMRATE — the room's clock; deliberately never recorded.</summary>
    Transport,

    /// <summary>
    /// A single verb sent without a selected aircraft (<see cref="CommandScopes.SendsWithoutSelection"/>) whose arguments the
    /// single-command parser rejects, such as <c>HFROFF</c> with no airport: refused with the parser's reason, never
    /// recorded. Without it the body would classify as an aircraft-scoped <see cref="Compound"/> and an empty callsign
    /// would answer the aircraft lookup instead of the mistake.
    /// </summary>
    MalformedGlobal,

    /// <summary>
    /// AGAINU / AGAINU CS — the unaddressed say again, sent with no callsign; the pilot that repeats is chosen when it is
    /// applied (<see cref="Pilot.PilotRepeat.PickUnaddressedTarget"/>) from snapshotted state, so a replay chooses the same one.
    /// </summary>
    SayAgainUnaddressed,

    /// <summary>
    /// STBYU — the unaddressed stand by, sent with no callsign; the blocked pilots it holds, or the pilot it goes to, are
    /// chosen when it is applied from snapshotted state, so a replay chooses the same ones.
    /// </summary>
    SayStandByUnaddressed,
}

/// <summary>A <see cref="ParsedCommand"/> subtype no arm of the classifier has claimed. Decide its kind and scope; there is no default.</summary>
public sealed class UnroutedCommandException(Type commandType)
    : InvalidOperationException(
        $"{commandType.Name} has no RecordedCommandKind — add it to RecordedCommandClassifier.ClassifyParsed (and ScopeOf if it is a new kind)"
    )
{
    public Type CommandType { get; } = commandType;
}

public static class RecordedCommandClassifier
{
    public readonly record struct Classification(RecordedCommandKind Kind, ActionScope Scope, ParsedCommand? Parsed);

    /// <summary>
    /// Classifies a command body. The <see cref="Actions.ActionRouter"/> has already stripped any <c>AS {tcp}</c>
    /// prefix (<c>TrackResolver.ExtractAsPrefix</c>) and resolves it to the acting identity itself, so this sees the
    /// verb alone. A body the single-command parser rejects is, with <c>Parsed</c> null, either a single malformed verb
    /// that is sent without a selection (<see cref="RecordedCommandKind.MalformedGlobal"/>, refused with the parser's
    /// reason) or a multi-verb chain or malformed aircraft verb (<see cref="RecordedCommandKind.Compound"/> against the
    /// addressed aircraft).
    /// </summary>
    public static Classification Classify(string commandText)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(commandText);
        if (!result.IsSuccess || result.Value is null)
        {
            RecordedCommandKind kind = IsSingleVerbSentWithoutSelection(commandText)
                ? RecordedCommandKind.MalformedGlobal
                : RecordedCommandKind.Compound;
            return new Classification(kind, ScopeOf(kind), null);
        }

        return ClassifyParsed(result.Value);
    }

    /// <summary>
    /// True when the body is one command, with no <c>;</c> or <c>,</c> chain separator, and its first whitespace-separated
    /// token is an alias of a verb sent without a selection. A failing chain stays a <see cref="RecordedCommandKind.Compound"/>
    /// whatever verb leads it (<c>REL OAK; FH 2X0</c>), so it answers the aircraft lookup as every failing chain does.
    /// </summary>
    private static bool IsSingleVerbSentWithoutSelection(string commandText)
    {
        if (commandText.AsSpan().IndexOfAny(';', ',') >= 0)
        {
            return false;
        }

        string[] tokens = commandText.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return (tokens.Length > 0)
            && CommandRegistry.AliasToCanonicType.TryGetValue(tokens[0].ToUpperInvariant(), out CanonicalCommandType type)
            && CommandScopes.SendsWithoutSelection(type);
    }

    /// <summary>
    /// The type-driven half of <see cref="Classify"/>. Exhaustive: a subtype no arm claims throws
    /// <see cref="UnroutedCommandException"/> rather than falling into an aircraft-scoped default.
    /// </summary>
    public static Classification ClassifyParsed(ParsedCommand parsed)
    {
        RecordedCommandKind kind = KindOf(parsed);
        return new Classification(kind, ScopeOf(kind), parsed);
    }

    /// <summary>What each kind is addressed to — the property the router resolves before any arm runs.</summary>
    public static ActionScope ScopeOf(RecordedCommandKind kind) =>
        kind switch
        {
            RecordedCommandKind.Compound => ActionScope.Aircraft,
            RecordedCommandKind.Say => ActionScope.Aircraft,
            RecordedCommandKind.ShowQueued => ActionScope.Aircraft,
            RecordedCommandKind.FlightPlan => ActionScope.Callsign,
            RecordedCommandKind.Delete => ActionScope.Callsign,
            RecordedCommandKind.Unassume => ActionScope.Callsign,
            RecordedCommandKind.DeleteQueued => ActionScope.Aircraft,
            RecordedCommandKind.TrackOwnership => ActionScope.Aircraft,
            RecordedCommandKind.GhostTrack => ActionScope.Callsign,
            RecordedCommandKind.Reposition => ActionScope.Aircraft,
            RecordedCommandKind.Strip => ActionScope.Callsign,
            RecordedCommandKind.Coordination => ActionScope.Aircraft,
            RecordedCommandKind.GlobalCoordination => ActionScope.Position,
            RecordedCommandKind.Consolidate => ActionScope.Global,
            RecordedCommandKind.Deconsolidate => ActionScope.Global,
            RecordedCommandKind.SpawnNow => ActionScope.Callsign,
            RecordedCommandKind.SpawnDelay => ActionScope.Callsign,
            RecordedCommandKind.SquawkAll => ActionScope.Global,
            RecordedCommandKind.AcceptAllHandoffs => ActionScope.Position,
            RecordedCommandKind.InitiateHandoffAll => ActionScope.Position,
            RecordedCommandKind.Note => ActionScope.Aircraft,
            RecordedCommandKind.Timer => ActionScope.Callsign,
            RecordedCommandKind.HoldForRelease => ActionScope.Global,
            RecordedCommandKind.DisarmHoldForRelease => ActionScope.Global,
            RecordedCommandKind.ReleaseDeparture => ActionScope.Global,
            RecordedCommandKind.ActiveRunways => ActionScope.Global,
            RecordedCommandKind.TaxiAll => ActionScope.Global,
            RecordedCommandKind.TdlsOps => ActionScope.Global,
            RecordedCommandKind.Tdls => ActionScope.Callsign,
            RecordedCommandKind.AsdexEnableAllAlerts => ActionScope.Global,
            RecordedCommandKind.AddAircraft => ActionScope.Global,
            RecordedCommandKind.Cfr => ActionScope.Aircraft,
            RecordedCommandKind.SetActivePosition => ActionScope.Position,
            RecordedCommandKind.Bookmark => ActionScope.Global,
            RecordedCommandKind.Flag => ActionScope.Global,
            RecordedCommandKind.Transport => ActionScope.Global,
            RecordedCommandKind.MalformedGlobal => ActionScope.Global,
            RecordedCommandKind.SayAgainUnaddressed => ActionScope.Global,
            RecordedCommandKind.SayStandByUnaddressed => ActionScope.Global,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Every RecordedCommandKind needs an ActionScope"),
        };

    private static RecordedCommandKind KindOf(ParsedCommand parsed) =>
        parsed switch
        {
            _ when IsSayQuery(parsed) => RecordedCommandKind.Say,
            ShowQueuedCommand => RecordedCommandKind.ShowQueued,
            // Before the track family: a bare AS is a member of TrackEngine.IsTrackCommand, but it addresses the
            // issuing connection's position, not an aircraft.
            SetActivePositionCommand => RecordedCommandKind.SetActivePosition,
            _ when CompoundPolicy.IsFlightPlanCommand(parsed) => RecordedCommandKind.FlightPlan,
            DeleteCommand => RecordedCommandKind.Delete,
            UnassumeCommand => RecordedCommandKind.Unassume,
            DeleteQueuedCommand => RecordedCommandKind.DeleteQueued,
            GhostTrackCommand => RecordedCommandKind.GhostTrack,
            RepositionToLocationCommand or RepositionMoveCommand => RecordedCommandKind.Reposition,
            _ when TrackEngine.IsStripCommand(parsed) => RecordedCommandKind.Strip,
            TdlsOpsConfigCommand => RecordedCommandKind.TdlsOps,
            _ when TrackEngine.IsTdlsCommand(parsed) => RecordedCommandKind.Tdls,
            _ when TrackEngine.IsTrackCommand(parsed) => RecordedCommandKind.TrackOwnership,
            // Before the coordination family: RDAUTO is a member of TrackEngine.IsCoordinationCommand but is
            // addressed to a position, not an aircraft.
            CoordinationAutoAckCommand => RecordedCommandKind.GlobalCoordination,
            _ when TrackEngine.IsCoordinationCommand(parsed) => RecordedCommandKind.Coordination,
            ConsolidateCommand => RecordedCommandKind.Consolidate,
            DeconsolidateCommand => RecordedCommandKind.Deconsolidate,
            SpawnNowCommand => RecordedCommandKind.SpawnNow,
            SpawnDelayCommand => RecordedCommandKind.SpawnDelay,
            SquawkAllCommand or SquawkNormalAllCommand or SquawkStandbyAllCommand => RecordedCommandKind.SquawkAll,
            AcceptAllHandoffsCommand => RecordedCommandKind.AcceptAllHandoffs,
            InitiateHandoffAllCommand => RecordedCommandKind.InitiateHandoffAll,
            NoteCommand => RecordedCommandKind.Note,
            TimerCommand => RecordedCommandKind.Timer,
            HoldForReleaseCommand => RecordedCommandKind.HoldForRelease,
            DisarmHoldForReleaseCommand => RecordedCommandKind.DisarmHoldForRelease,
            ReleaseDepartureCommand => RecordedCommandKind.ReleaseDeparture,
            ActiveRunwaysCommand => RecordedCommandKind.ActiveRunways,
            TaxiAllCommand => RecordedCommandKind.TaxiAll,
            AsdexEnableAllAlertsCommand => RecordedCommandKind.AsdexEnableAllAlerts,
            AddAircraftCommand => RecordedCommandKind.AddAircraft,
            CfrDepartureCommand => RecordedCommandKind.Cfr,
            BookmarkCommand => RecordedCommandKind.Bookmark,
            FlagCommand => RecordedCommandKind.Flag,
            PauseCommand or UnpauseCommand or SimRateCommand => RecordedCommandKind.Transport,
            SayAgainUnaddressedCommand => RecordedCommandKind.SayAgainUnaddressed,
            SayStandByUnaddressedCommand => RecordedCommandKind.SayStandByUnaddressed,
            _ when IsAviationCommand(parsed) => RecordedCommandKind.Compound,
            _ => throw new UnroutedCommandException(parsed.GetType()),
        };

    /// <summary>
    /// The <c>SAY*</c> queries (<see cref="RecordedCommandKind.Say"/>): read-only questions to the pilot, answered
    /// with a terminal line and changing nothing. <see cref="CommandDispatcher"/> reads this too — a query must not
    /// take control of a live-traffic shadow as a side effect, so it is refused there where an instruction assumes.
    /// </summary>
    public static bool IsSayQuery(ParsedCommand cmd) =>
        cmd
            is SayCommand
                or SaySpeedCommand
                or SayMachCommand
                or SayExpectedApproachCommand
                or SayAltitudeCommand
                or SayHeadingCommand
                or SayPositionCommand;

    /// <summary>
    /// The command types <see cref="CommandDispatcher"/> owns — every instruction to an aircraft, from a heading to a
    /// taxi clearance, plus the parser's <see cref="UnsupportedCommand"/> placeholder and the live-traffic
    /// <see cref="AssumeCommand"/>, both of which the dispatcher answers itself. Listed explicitly, not defaulted:
    /// <c>ActionRoutingCompletenessTests</c> checks it against the dispatcher in both directions, so a type added
    /// here without a dispatcher arm, or given an arm without being added here, fails the build's tests.
    /// </summary>
    public static bool IsAviationCommand(ParsedCommand cmd) =>
        cmd
            is AcknowledgePilotContactCommand
                or AirTaxiCommand
                or AppendDirectToCommand
                or AppendForceDirectToCommand
                or AssignRunwayCommand
                or AssumeCommand
                or BreakConflictCommand
                or Cancel270Command
                or CancelAltitudeRestrictionCommand
                or CancelAutoDeleteCommand
                or CancelIfrCommand
                or CancelLandingClearanceCommand
                or CancelTakeoffClearanceCommand
                or ChangeDestinationCommand
                or CircleAirportCommand
                or ClearRunwayCommand
                or ClearTurnRateCommand
                or ClearedApproachCommand
                or ClearedApproachStraightInCommand
                or ClearedBravoAirspaceCommand
                or RemainOutsideBravoCommand
                or ClearedForOptionCommand
                or ClearedForTakeoffCommand
                or ClearedIntoMilitaryRouteCommand
                or ClearedOutOfMilitaryRouteCommand
                or ClearedTakeoffPresentCommand
                or ClearedToConductRefuelingCommand
                or ClearedToLandCommand
                or ClearedVisualApproachCommand
                or ClimbMaintainCommand
                or ClimbViaCommand
                or ConstrainedForceDirectToCommand
                or ContactCommand
                or CrossFixCommand
                or CrossRunwayCommand
                or DeleteSpeedRestrictionsCommand
                or DepartFixCommand
                or DescendMaintainCommand
                or MaintainPresentAltitudeCommand
                or DescendViaCommand
                or DescendViaExceptSpeedCommand
                or DirectToCommand
                or ProceedOnCourseCommand
                or EnterFinalCommand
                or EnterLeftBaseCommand
                or EnterLeftCrosswindCommand
                or EnterLeftDownwindCommand
                or EnterRightBaseCommand
                or EnterRightCrosswindCommand
                or EnterRightDownwindCommand
                or ExitLeftCommand
                or ExitRightCommand
                or ExitTaxiwayCommand
                or ExpectApproachCommand
                or ExpediteCommand
                or ExtendPatternCommand
                or FlyHeadingCommand
                or FlyPresentHeadingCommand
                or FollowCommand
                or FollowGroundCommand
                or ForceAltitudeCommand
                or ForceDirectToCommand
                or ForceFinalApproachSpeedCommand
                or ForceHeadingCommand
                or ForceLandingCommand
                or ForceSpeedCommand
                or FrequencyChangeApprovedCommand
                or GiveWayCommand
                or GoAroundCommand
                or GoCommand
                or HoldAtFixHoverCommand
                or HoldAtFixOrbitCommand
                or HoldPositionCommand
                or HoldPresentPosition360Command
                or HoldPresentPositionHoverCommand
                or HoldShortCommand
                or HoldingPatternCommand
                or IdentCommand
                or JoinAirwayCommand
                or JoinApproachCommand
                or JoinApproachStraightInCommand
                or JoinFinalApproachCourseCommand
                or JoinRadialInboundCommand
                or JoinRadialOutboundCommand
                or JoinStarCommand
                or LandAndHoldShortCommand
                or LandCommand
                or LeftTurnCommand
                or LineUpAndWaitCommand
                or ListApproachesCommand
                or LowApproachCommand
                or MachCommand
                or MaintainMilitaryRouteAltitudesCommand
                or MakeLeft270Command
                or MakeLeft360Command
                or MakeLeftSTurnsCommand
                or MakeLeftTrafficCommand
                or MakeNormalApproachCommand
                or MakeRight270Command
                or MakeRight360Command
                or MakeRightSTurnsCommand
                or MakeRightTrafficCommand
                or MakeShortApproachCommand
                or MonitorCommand
                or NormalRateCommand
                or OffsetLeftPatternCommand
                or OffsetRightPatternCommand
                or PatternSizeCommand
                or Plan270Command
                or PositionTurnAltitudeClearanceCommand
                or PushbackCommand
                or PushbackMultiCommand
                or PushbackPastCommand
                or RandomSquawkCommand
                or ReduceToFinalApproachSpeedCommand
                or ReportCommand
                or ReportFieldAdvisoryCommand
                or ReportFieldInSightCommand
                or ReportFieldInSightForcedCommand
                or ReportTrafficAdvisoryCommand
                or ReportTrafficInSightCommand
                or ReportTrafficInSightForcedCommand
                or ReportTrafficLandmarkCommand
                or ReportTrafficPatternCommand
                or ReportTrafficRelativeCommand
                or ResumeCommand
                or ResumeNormalSpeedCommand
                or ResumePublishedSpeedCommand
                or RightTurnCommand
                or SafetyAlertCommand
                or SayAgainCommand
                or SayExitFixEstimateCommand
                or SetTurnRateCommand
                or SpeedCommand
                or SpeedMaxCommand
                or SquawkCommand
                or SquawkNormalCommand
                or SquawkResetCommand
                or SquawkStandbyCommand
                or SquawkVfrCommand
                or StopAndGoCommand
                or TaxiAutoCommand
                or ReRouteTaxiCommand
                or TaxiCommand
                or TouchAndGoCommand
                or TurnBaseCommand
                or TurnCrosswindCommand
                or TurnDownwindCommand
                or TurnLeftCommand
                or TurnLeftDirectToCommand
                or TurnRightCommand
                or TurnRightDirectToCommand
                or UnsupportedCommand
                or WaitCommand
                or WaitDistanceCommand
                or WakeAdvisoryCommand
                or WarpCommand
                or WarpGroundCommand;
}
