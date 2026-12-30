using Microsoft.Extensions.Logging;
using Yaat.ControllerAi;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.Data;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// Runs the controller AI once per sim-second, after physics: refreshes staffing (and publishes it to the scenario so
/// pilots know whom to call), turns last tick's command outcomes into <see cref="AiAnomalyKind.CommandRejected"/>
/// records, builds the world view, and ticks each active brain in (role rank, position id) order. The commands the
/// brains issue are held until every brain has run, then passed to the sink in issue order, so no brain decides on what
/// another did in the same tick. The AI's variability is drawn from its seed by address, never from the pilot or physics
/// streams. <see cref="Reset"/> forgets what the brains remember rather than restoring it from a snapshot (a rewind is not
/// bit-identical for the AI, by design); only the numbering of instructions goes on. A position a person held and left is
/// reset the same way, on its own.
/// </summary>
/// <remarks>
/// When a brain throws, none of the tick's commands reaches the sink, <see cref="AiAnomalyKind.RuleFailed"/> opens for the
/// rule, every brain and the crossings they coordinate are reset, and the exception goes on to the host, marked for
/// <see cref="IsRuleFault"/>. The brains had already noted the dropped commands as issued, and would wait for effects that never
/// come. The runways in use, which depend on no command, are kept.
/// </remarks>
public sealed class AiControllerService(IReadOnlyList<IPositionBrain> brains, IAiStaffing staffing, IAiCommandSink sink, ControllerAiConfig config)
{
    private const string RuleFaultKey = "Yaat.ControllerAiRule";
    private const string OutsideAnyRule = "brain";

    private static readonly ILogger Log = SimLog.CreateLogger("AiControllerService");

    public IReadOnlyList<IPositionBrain> Brains { get; } =
    [.. brains.OrderBy(b => ControlRoles.Rank(b.Position.Role)).ThenBy(b => b.Position.PositionId, StringComparer.Ordinal)];

    public IAiStaffing Staffing { get; } = staffing;

    public IAiCommandSink Sink { get; } = sink;

    public ControllerAiConfig Config { get; } = config;

    /// <summary>
    /// Numbers the instructions of every brain. A reset does not set it back, so a late outcome of an earlier command matches
    /// nothing.
    /// </summary>
    public InstructionNumbers Numbers { get; } = new();

    /// <summary>Per-airport runway-in-use decisions shared by every brain; re-resolved after a reset.</summary>
    public RunwayInUseState RunwayInUse { get; } = new(FacilityOpsDatabase.For);

    /// <summary>The runway crossings the AI positions have asked of and approved for each other; forgotten on a reset.</summary>
    public AiCoordinationBus Coordination { get; } = new();

    public int TickCount { get; private set; }

    /// <summary>The positions a person held on the last tick; the brain of one the AI gets back is reset first.</summary>
    private readonly HashSet<string> _heldByPerson = new(StringComparer.Ordinal);

    /// <summary>The commands that wait out the pilot's reaction delay, by number, until it is known what became of them.</summary>
    private readonly Dictionary<long, AiCommandRequest> _accepted = [];

    /// <summary>
    /// Whether <paramref name="exception"/> was thrown by a brain during <see cref="Tick"/>, so a host can let the room go on
    /// without the tick's AI commands.
    /// </summary>
    public static bool IsRuleFault(Exception exception) => exception.Data.Contains(RuleFaultKey);

    public void Tick(AiTickInputs inputs)
    {
        Staffing.Refresh();
        IReadOnlyList<AiPositionConfig> active = Staffing.ActivePositions;
        SimScenarioState scenario = inputs.Scenario;
        scenario.PublishAiStaffing(Staffing);
        ResetReturnedPositions(active);

        double now = scenario.ElapsedSeconds;
        List<AiCommandOutcome> outcomes = TakeOutcomes(inputs);
        foreach (AiCommandOutcome outcome in outcomes.Where(outcome => outcome.Kind == ReportKind.Refused))
        {
            scenario.AiAnomalies.Record(
                AiAnomalyKind.CommandRejected,
                outcome.Request.From.PositionId,
                outcome.Request.Callsign,
                now,
                $"{outcome.Request.Canonical}: {outcome.Reason}"
            );
        }

        var jurisdiction = new JurisdictionInputs
        {
            Staffed = active,
            LayoutFor = inputs.LayoutFor,
            RunwaysFor = inputs.RunwaysFor,
            IsHumanHeld = Staffing.IsHumanHeld,
            IsAssignedToHuman = Staffing.IsAssignedToHuman,
            StudentPosition = scenario.StudentPosition,
            Towers = scenario.TowersForGround,
        };
        var view = AiWorldView.Build(inputs.Aircraft, jurisdiction);
        var issued = new CollectingSink();
        var context = new AiTickContext
        {
            Snapshot = view.Snapshot,
            View = view,
            Scenario = scenario,
            World = inputs.World,
            Sink = issued,
            Staffing = Staffing,
            Seed = Config.Seed,
            Numbers = Numbers,
            ElapsedSeconds = now,
            Anomalies = scenario.AiAnomalies,
            Outcomes = outcomes,
            Weather = inputs.World.Weather,
            ActiveConflicts = inputs.ActiveConflicts,
            EramConflicts = inputs.EramConflicts,
            AutoAcceptDelaySeconds = scenario.EffectiveAutoAcceptDelaySeconds,
            Attendance = inputs.Attendance,
            ConsolidationState = inputs.ConsolidationState,
            NavDb = NavigationDatabase.Instance,
            LayoutFor = inputs.LayoutFor,
            RunwaysFor = inputs.RunwaysFor,
            RunwayInUse = RunwayInUse,
            Coordination = Coordination,
        };
        Coordination.Prune(view.Snapshot, active);

        TickBrains(active, context, issued);
        issued.PassTo(Sink);
        TickCount++;
    }

    /// <summary>
    /// What became of the brains' commands since the last tick. The sink's outcomes come first: a command accepted into a delay of no
    /// length has fired by now, and its fate counts only once it is known as accepted.
    /// </summary>
    private List<AiCommandOutcome> TakeOutcomes(AiTickInputs inputs)
    {
        List<AiCommandOutcome> outcomes = [.. Sink.DrainOutcomes()];
        foreach (AiCommandOutcome outcome in outcomes.Where(outcome => outcome.Kind == ReportKind.Accepted))
        {
            _accepted[outcome.Request.Number] = outcome.Request;
        }

        foreach (InstructionReport fate in inputs.Scenario.AiCommandFates)
        {
            if (_accepted.Remove(fate.Number, out AiCommandRequest? request))
            {
                outcomes.Add(new AiCommandOutcome(request, fate.Kind, fate.Why));
            }
        }

        inputs.Scenario.AiCommandFates.Clear();
        AddDropped(inputs.Aircraft, outcomes);

        // The outcome of a command to a position a person has since taken is nobody's: its brain is reset before it plays again.
        foreach (AiCommandRequest request in _accepted.Values.Where(IsOfHeldPosition).ToList())
        {
            _accepted.Remove(request.Number);
        }

        outcomes.RemoveAll(outcome => IsOfHeldPosition(outcome.Request));
        return outcomes;
    }

    /// <summary>Adds the accepted commands that no longer wait and never fired: superseded, withdrawn, or gone with their aircraft.</summary>
    private void AddDropped(IReadOnlyList<AircraftState> aircraft, List<AiCommandOutcome> outcomes)
    {
        if (_accepted.Count == 0)
        {
            return;
        }

        HashSet<long> waiting = [.. aircraft.SelectMany(ac => ac.DeferredDispatches).Select(d => d.AiInstructionNumber).OfType<long>()];
        foreach (long number in _accepted.Keys.Where(number => !waiting.Contains(number)).Order().ToList())
        {
            outcomes.Add(new AiCommandOutcome(_accepted[number], ReportKind.Dropped, null));
            _accepted.Remove(number);
        }
    }

    private bool IsOfHeldPosition(AiCommandRequest request) => _heldByPerson.Contains(request.From.PositionId);

    /// <summary>
    /// Resets the brain of each position that goes back from a person to the AI: what it remembers of the traffic is from before
    /// the person worked it. The other brains, and the numbering of instructions, go on.
    /// </summary>
    private void ResetReturnedPositions(IReadOnlyList<AiPositionConfig> active)
    {
        foreach (IPositionBrain brain in Brains)
        {
            string positionId = brain.Position.PositionId;
            if (!active.Any(p => p.PositionId == positionId))
            {
                _heldByPerson.Add(positionId);
            }
            else if (_heldByPerson.Remove(positionId))
            {
                brain.Reset();
            }
        }
    }

    private void TickBrains(IReadOnlyList<AiPositionConfig> active, AiTickContext context, CollectingSink issued)
    {
        foreach (IPositionBrain brain in Brains.Where(brain => active.Any(p => p.PositionId == brain.Position.PositionId)))
        {
            context.CurrentRule = null;
            try
            {
                brain.Tick(context);
            }
            catch (Exception ex)
            {
                RecordRuleFault(brain.Position, context, issued.Count, ex);
                ForgetIssued();
                throw;
            }
        }
    }

    private static void RecordRuleFault(AiPositionConfig position, AiTickContext context, int droppedCommands, Exception exception)
    {
        string rule = context.CurrentRule ?? OutsideAnyRule;
        Log.AiRuleThrew(exception, position.Callsign, rule, droppedCommands);
        exception.Data[RuleFaultKey] = rule;
        context.Anomalies.Open(
            AiAnomalyKind.RuleFailed,
            position.PositionId,
            rule,
            context.ElapsedSeconds,
            $"{rule}: {exception.GetType().Name}: {exception.Message}"
        );
    }

    public void Reset()
    {
        RunwayInUse.Clear();
        ForgetIssued();
    }

    /// <summary>
    /// Forgets what the brains issued and asked of each other. The runways in use stay: they follow from the weather, not from any
    /// command.
    /// </summary>
    private void ForgetIssued()
    {
        Coordination.Clear();
        _accepted.Clear();
        foreach (IPositionBrain brain in Brains)
        {
            brain.Reset();
        }
    }

    /// <summary>The sink the brains see during one tick: it holds their requests in issue order and dispatches nothing.</summary>
    private sealed class CollectingSink : IAiCommandSink
    {
        private readonly List<AiCommandRequest> _issued = [];

        public int Count => _issued.Count;

        public void Issue(AiCommandRequest request) => _issued.Add(request);

        public IReadOnlyList<AiCommandOutcome> DrainOutcomes() =>
            throw new InvalidOperationException($"A brain reads its outcomes from {nameof(AiTickContext)}.{nameof(AiTickContext.Outcomes)}");

        public void PassTo(IAiCommandSink sink)
        {
            foreach (AiCommandRequest request in _issued)
            {
                sink.Issue(request);
            }

            _issued.Clear();
        }
    }
}

internal static partial class AiControllerServiceLog
{
    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "{Position}: AI rule {Rule} threw; {Dropped} command(s) of this tick dropped and the AI's memory reset"
    )]
    internal static partial void AiRuleThrew(this ILogger logger, Exception exception, string position, string rule, int dropped);
}
