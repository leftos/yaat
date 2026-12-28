using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.Data;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// Runs the controller AI once per sim-second, after physics: refreshes staffing (and publishes it to the scenario so
/// pilots know whom to call), turns last tick's command outcomes into <see cref="AiAnomalyKind.CommandRejected"/>
/// records, builds the world view, and ticks each active brain in (role rank, position id) order. Owns the AI's RNG
/// stream so AI variability never perturbs the pilot or physics streams; the stream is re-seeded on <see cref="Reset"/>
/// rather than snapshotted (a rewind is not bit-identical for the AI, by design).
/// </summary>
public sealed class AiControllerService(IReadOnlyList<IPositionBrain> brains, IAiStaffing staffing, IAiCommandSink sink, ControllerAiConfig config)
{
    public IReadOnlyList<IPositionBrain> Brains { get; } =
    [.. brains.OrderBy(b => ControlRoles.Rank(b.Position.Role)).ThenBy(b => b.Position.PositionId, StringComparer.Ordinal)];

    public IAiStaffing Staffing { get; } = staffing;

    public IAiCommandSink Sink { get; } = sink;

    public ControllerAiConfig Config { get; } = config;

    public SerializableRandom AiRng { get; private set; } = new SerializableRandom(config.Seed);

    /// <summary>Per-airport runway-in-use decisions shared by every brain; re-resolved after a reset.</summary>
    public RunwayInUseState RunwayInUse { get; } = new(FacilityOpsDatabase.For);

    /// <summary>The runway crossings the AI positions have asked of and approved for each other; forgotten on a reset.</summary>
    public AiCoordinationBus Coordination { get; } = new();

    public int TickCount { get; private set; }

    public void Tick(AiTickInputs inputs)
    {
        Staffing.Refresh();
        IReadOnlyList<AiPositionConfig> active = Staffing.ActivePositions;
        SimScenarioState scenario = inputs.Scenario;
        scenario.SetAiStaffedPositions(active);

        double now = scenario.ElapsedSeconds;
        IReadOnlyList<AiCommandOutcome> outcomes = Sink.DrainOutcomes();
        foreach (AiCommandOutcome outcome in outcomes)
        {
            if (!outcome.Success)
            {
                scenario.AiAnomalies.Record(
                    AiAnomalyKind.CommandRejected,
                    outcome.Request.From.PositionId,
                    outcome.Request.Callsign,
                    now,
                    $"{outcome.Request.Canonical}: {outcome.Reason}"
                );
            }
        }

        var jurisdiction = new JurisdictionInputs
        {
            Staffed = active,
            LayoutFor = inputs.LayoutFor,
            RunwaysFor = inputs.RunwaysFor,
            IsHumanHeld = Staffing.IsHumanHeld,
            IsAssignedToHuman = Staffing.IsAssignedToHuman,
            StudentPosition = scenario.StudentPosition,
        };
        var view = AiWorldView.Build(inputs.Aircraft, jurisdiction);
        var context = new AiTickContext
        {
            Snapshot = view.Snapshot,
            View = view,
            Scenario = scenario,
            World = inputs.World,
            Sink = Sink,
            Staffing = Staffing,
            AiRng = AiRng,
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

        foreach (IPositionBrain brain in Brains)
        {
            if (active.Any(p => p.PositionId == brain.Position.PositionId))
            {
                brain.Tick(context);
            }
        }

        TickCount++;
    }

    public void Reset()
    {
        AiRng = new SerializableRandom(Config.Seed);
        RunwayInUse.Clear();
        Coordination.Clear();
        foreach (IPositionBrain brain in Brains)
        {
            brain.Reset();
        }
    }
}
