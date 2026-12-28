using System.Collections.Immutable;
using System.Diagnostics;
using Yaat.Sim.Asdex;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Training;

public enum SoloTrainingEventCategory
{
    Separation,
    RunwayWake,
    AdvisoryVisual,
    Approach,
    Recovery,
}

public enum SoloTrainingEventSeverity
{
    Coach,
    Warning,
    Safety,
}

public sealed record SoloTrainingEvent(
    string Id,
    SoloTrainingEventCategory Category,
    SoloTrainingEventSeverity Severity,
    string Title,
    string Description,
    string RuleReference,
    double StartedAtSeconds,
    double LastObservedAtSeconds,
    double ExposureSeconds,
    bool IsActive,
    List<string> Callsigns,
    string? RunwayId,
    double? RequiredHorizontalNm,
    double? ActualHorizontalNm,
    double? RequiredVerticalFt,
    double? ActualVerticalFt,
    string? RequiredText,
    string? ActualText
);

public sealed record SoloTrainingScoreBucket(string Name, int PointsAvailable, int PointsLost);

public sealed record SoloTrainingReportData(
    bool SoloTrainingMode,
    double ScenarioElapsedSeconds,
    int Score,
    string Grade,
    List<SoloTrainingScoreBucket> ScoreBuckets,
    List<SoloTrainingEvent> ActiveEvents,
    List<SoloTrainingEvent> Timeline,
    List<string> CoachingNotes,
    ApproachReportData ApproachReport,
    IReadOnlyList<AircraftDebriefData> AircraftDebriefs
);

/// <param name="TowerIsSimulatedAt">
/// Whether the tower at an airport is simulated silently (<see cref="PilotContactRoster.TowerIsSimulatedAt"/>): a takeoff or
/// landing on a runway there is the simulated tower's operation, never the student's, and is not scored.
/// </param>
/// <param name="AsdexSafetyLogicConfigs">
/// The room's live ASDE-X Safety Logic configuration per facility (<see cref="SimScenarioState.AsdexSafetyLogicConfigs"/>): the
/// runway-user rule relaxes only where occupied-runway alerting is live (<see cref="AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive"/>).
/// </param>
public sealed record SoloTrainingServiceContext(
    InitialContactEligibilityContext InitialContactEligibility,
    WakeDirectiveCatalog WakeDirectives,
    ArtccConfigRoot? ArtccConfig,
    ImmutableSortedDictionary<string, AsdexSafetyLogicConfig> AsdexSafetyLogicConfigs,
    Func<string?, bool> TowerIsSimulatedAt
)
{
    /// <summary>
    /// The student's position (<see cref="InitialContactEligibilityContext.StudentPosition"/>), against which a pilot's tuned
    /// position says whether it has left the student's frequency (<see cref="AircraftState.IsTunedAwayFrom"/>).
    /// </summary>
    public TrackOwner? StudentPosition => InitialContactEligibility.StudentPosition;

    /// <summary>
    /// The room's pilot-contact roster (<see cref="SimScenarioState.PilotContacts"/>): its "Positions you work" range
    /// (<see cref="PilotContactRoster.StudentRange"/>) and its AI-staffed positions decide which positions besides the student's
    /// own the student works. <see cref="PilotContactRoster.Empty"/> means the student works only their own.
    /// </summary>
    public required PilotContactRoster PilotContacts { get; init; }

    public static SoloTrainingServiceContext Empty { get; } =
        new(InitialContactEligibilityContext.Empty, WakeDirectiveCatalog.Empty, null, AsdexSafetyLogicSeed.Empty, NoSimulatedTower)
        {
            PilotContacts = PilotContactRoster.Empty,
        };

    /// <summary>A <see cref="TowerIsSimulatedAt"/> for a context with no student roster: no tower is simulated anywhere.</summary>
    public static bool NoSimulatedTower(string? airportId) => false;
}

public sealed class SoloTrainingEvaluator
{
    // Largest horizontal minimum any pair can require (terminal radar, 7110.65 §5-5-4). Class B (1.5),
    // Class B/C target resolution (0.25), and the advisory threshold are all smaller. PairTooFarToInteract's
    // broad-phase reject assumes this is the max value ResolveRequirement can return — if solo scenarios ever
    // extend to en-route 5 NM separation, raise this constant and the broad-phase bound together.
    private const double TerminalRadarHorizontalNm = 3.0;
    private const double IfrVerticalFt = 1000.0;
    private const double ClassBHeavyOrTurbojetHorizontalNm = 1.5;
    private const double ClassBTargetResolutionNm = 0.25;
    private const double ClassBVerticalFt = 500.0;
    private const double ClassCTargetResolutionNm = 0.25;
    private const double ClassCVerticalFt = 500.0;
    private const double WarningMargin = 1.10;
    private const double WarningLookaheadSeconds = 30.0;
    private const double CoachLookaheadSeconds = 60.0;

    private readonly Dictionary<string, TrackedEvent> _events = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _advisoryProofs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _fieldAdvisoryProofs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WakeAdvisoryProof> _wakeAdvisoryProofs = [];
    private readonly List<SafetyAlertProof> _safetyAlertProofs = [];
    private readonly List<ImpreciseAdvisoryProof> _impreciseAdvisories = [];
    private readonly SameRunwaySeparationTracker _sameRunwayTracker = new();
    private readonly HashSet<string> _judgedApproaches = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _studentApproaches = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Opt-in diagnostic timing for <see cref="Evaluate"/>'s phases; <c>null</c> in production (zero overhead). Scoped to this
    /// evaluator. Not thread-safe: share one dictionary only between evaluators that run on one thread, as the reconstruction
    /// replay does with the live room's.
    /// </summary>
    public Dictionary<string, (int Count, double Ms)>? DiagnosticPhaseTimings { get; set; }

    private static void RecordPhase(string bucket, Stopwatch? sw, Dictionary<string, (int Count, double Ms)>? timings)
    {
        if ((sw is null) || (timings is null))
        {
            return;
        }

        sw.Stop();
        double ms = sw.Elapsed.TotalMilliseconds;
        timings[bucket] = timings.TryGetValue(bucket, out (int Count, double Ms) entry) ? (entry.Count + 1, entry.Ms + ms) : (1, ms);
        sw.Restart();
    }

    // Debrief cache. BuildReport runs every 2-5 seconds in production while the inputs
    // (active aircraft + completed records + timeline findings) usually haven't changed.
    // A cheap structural hash of the inputs skips the O(n×m) rebuild and per-row record
    // allocation when nothing relevant changed.
    private long _lastDebriefHash;
    private IReadOnlyList<AircraftDebriefData>? _lastDebriefs;

    public void RecordControllerCommand(
        AircraftState aircraft,
        CompoundCommand command,
        double scenarioElapsedSeconds,
        IReadOnlyList<AircraftState> knownAircraft
    )
    {
        var recipient = TrafficAdvisoryCandidate.From(aircraft);
        // Built on the first advisory or safety alert in the compound, not for every accepted command.
        var candidates = new Lazy<List<TrafficAdvisoryCandidate>>(() => [.. knownAircraft.Select(TrafficAdvisoryCandidate.From)]);
        foreach (ParsedCommand parsedCommand in EnumerateImmediatelyAppliedCommands(command))
        {
            if (parsedCommand is ReportFieldAdvisoryCommand)
            {
                _fieldAdvisoryProofs.Add(NormalizeCallsign(aircraft.Callsign));
            }
            else if (parsedCommand is ReportTrafficAdvisoryCommand rtis)
            {
                RecordResolvedAdvisory(
                    aircraft,
                    TrafficAdvisoryMatcher.ResolveStructuredTrafficTarget(recipient, rtis.Details, candidates.Value, out _),
                    scenarioElapsedSeconds
                );
            }
            else if (parsedCommand is ReportTrafficRelativeCommand relative)
            {
                RecordResolvedAdvisory(
                    aircraft,
                    TrafficAdvisoryMatcher.ResolveRelativeTrafficTarget(recipient, relative.Details, candidates.Value, out _),
                    scenarioElapsedSeconds
                );
            }
            else if (parsedCommand is ReportTrafficPatternCommand pattern)
            {
                RecordResolvedAdvisory(
                    aircraft,
                    TrafficAdvisoryMatcher.ResolvePatternTrafficTarget(recipient, pattern.Details, candidates.Value, out _),
                    scenarioElapsedSeconds
                );
            }
            else if (parsedCommand is ReportTrafficLandmarkCommand landmark)
            {
                (double Lat, double Lon)? position = NavigationDatabase.Instance.GetFixPosition(
                    landmark.Details.FixName,
                    FixResolutionContext.From(aircraft.FlightPlan)
                );
                TrafficAdvisoryTargetMatch? match = position is null
                    ? null
                    : TrafficAdvisoryMatcher.ResolveLandmarkTrafficTarget(
                        recipient,
                        new LatLon(position.Value.Lat, position.Value.Lon),
                        landmark.Details.AircraftType,
                        candidates.Value,
                        out _
                    );
                RecordResolvedAdvisory(aircraft, match, scenarioElapsedSeconds);
            }
            else if (parsedCommand is SafetyAlertCommand safetyAlert)
            {
                TrafficAdvisoryCandidate? target = TrafficAdvisoryMatcher.ResolveSafetyAlertTarget(
                    recipient,
                    safetyAlert.Details,
                    candidates.Value,
                    out _
                );
                if (target is not null)
                {
                    _safetyAlertProofs.Add(new SafetyAlertProof(aircraft.Callsign, target.Callsign, scenarioElapsedSeconds));
                }
            }
            else if (parsedCommand is WakeAdvisoryCommand)
            {
                var currentWakeContexts = _sameRunwayTracker
                    .SampleActiveWakeContexts([.. knownAircraft], scenarioElapsedSeconds)
                    .Where(context => context.SucceedingCallsign.Equals(aircraft.Callsign, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (currentWakeContexts.Count == 1)
                {
                    _wakeAdvisoryProofs.Add(new WakeAdvisoryProof(aircraft.Callsign, scenarioElapsedSeconds, currentWakeContexts[0].SourceEventId));
                }
            }
            else if (
                parsedCommand is ClearedForTakeoffCommand { CautionWakeTurbulence: true } or ClearedToLandCommand { CautionWakeTurbulence: true }
            )
            {
                _wakeAdvisoryProofs.Add(new WakeAdvisoryProof(aircraft.Callsign, scenarioElapsedSeconds, sourceEventId: null));
            }
        }
    }

    /// <summary>
    /// Records proof that the controller advised <paramref name="aircraft"/> of a resolved traffic target
    /// (clearing the "advisory needed" warning), plus a graded Coach note when the call was imprecise.
    /// Shared by every RTIS descriptive form (radar clock, relative position, pattern leg, landmark).
    /// </summary>
    private void RecordResolvedAdvisory(AircraftState aircraft, TrafficAdvisoryTargetMatch? match, double scenarioElapsedSeconds)
    {
        if (match is null)
        {
            return;
        }

        _advisoryProofs.Add(MakeAdvisoryProofKey(aircraft.Callsign, match.Target.Callsign));
        if (match.Quality == AdvisoryMatchQuality.Imprecise)
        {
            _impreciseAdvisories.Add(
                new ImpreciseAdvisoryProof(aircraft.Callsign, match.Target.Callsign, scenarioElapsedSeconds, match.ImpreciseDetail)
            );
        }
    }

    public List<SoloTrainingEvent> Evaluate(List<AircraftState> aircraft, double scenarioElapsedSeconds, AirspaceDatabase airspace) =>
        Evaluate(aircraft, scenarioElapsedSeconds, airspace, SoloTrainingServiceContext.Empty);

    public List<SoloTrainingEvent> Evaluate(
        List<AircraftState> aircraft,
        double scenarioElapsedSeconds,
        AirspaceDatabase airspace,
        TrackOwner? studentPosition
    )
    {
        return Evaluate(
            aircraft,
            scenarioElapsedSeconds,
            airspace,
            new SoloTrainingServiceContext(
                new InitialContactEligibilityContext(studentPosition, null, null, null, InitialContactTransferCatalog.Empty),
                WakeDirectiveCatalog.Empty,
                null,
                AsdexSafetyLogicSeed.Empty,
                SoloTrainingServiceContext.NoSimulatedTower
            )
            {
                PilotContacts = PilotContactRoster.Empty,
            }
        );
    }

    public List<SoloTrainingEvent> Evaluate(
        List<AircraftState> aircraft,
        double scenarioElapsedSeconds,
        AirspaceDatabase airspace,
        SoloTrainingServiceContext serviceContext
    )
    {
        var pass = new EvaluationPass(scenarioElapsedSeconds, serviceContext, aircraft);
        var eligible = aircraft.Where(IsEligibleAirborneTarget).ToList();

        Dictionary<string, (int Count, double Ms)>? timings = DiagnosticPhaseTimings;
        Stopwatch? sw = timings is null ? null : Stopwatch.StartNew();

        EvaluatePairs(eligible, airspace, pass);
        RecordPhase("Solo.Pairwise", sw, timings);

        RecordAll(pass, eligible.Select(ac => SampleVisualApproach(ac, scenarioElapsedSeconds, serviceContext)).OfType<TrainingEventSample>());
        RecordPhase("Solo.Visual", sw, timings);

        RecordAll(pass, SampleSafetyAlertOveruse(scenarioElapsedSeconds));
        RecordAll(pass, SampleImpreciseAdvisories(scenarioElapsedSeconds));
        RecordPhase("Solo.SafetyOveruse", sw, timings);

        RecordAll(pass, SampleRejectedTakeoffEvents(aircraft, scenarioElapsedSeconds).Where(pass.InvolvesStudentTraffic));
        RunwayEvaluationResult runwayEvaluation = _sameRunwayTracker.Evaluate(aircraft, scenarioElapsedSeconds, serviceContext);
        RecordAll(
            pass,
            SampleWakeAdvisoryProofs(runwayEvaluation.RunwayEvents, runwayEvaluation.WakeContexts, aircraft, scenarioElapsedSeconds, serviceContext)
        );
        RecordAll(pass, runwayEvaluation.RunwayEvents.Select(e => e.Sample).Where(pass.InvolvesStudentTraffic));
        RecordPhase("Solo.RunwayTracker", sw, timings);

        JudgeApproaches(aircraft, serviceContext);
        DeactivateUnobserved(pass.Observed, scenarioElapsedSeconds);
        return pass.Notices;
    }

    private void EvaluatePairs(List<AircraftState> eligible, AirspaceDatabase airspace, EvaluationPass pass)
    {
        for (int i = 0; i < eligible.Count; i++)
        {
            for (int j = i + 1; j < eligible.Count; j++)
            {
                AircraftState a = eligible[i];
                AircraftState b = eligible[j];
                if ((!IsCoveredByVisualFollow(a, b)) && (!PairTooFarToInteract(a, b)))
                {
                    EvaluatePair(a, b, airspace, pass);
                }
            }
        }
    }

    /// <summary>
    /// One pair's samples: its separation finding scores only while either aircraft is the student's traffic
    /// (<see cref="IsStudentTraffic"/>); the advisory and safety-alert samples that follow it are judged per recipient
    /// (<see cref="IsStudentServiceRecipient"/>).
    /// </summary>
    private void EvaluatePair(AircraftState a, AircraftState b, AirspaceDatabase airspace, EvaluationPass pass)
    {
        SeparationTrainingSample? separationSample = SamplePair(a, b, airspace, pass.Seconds);
        if (separationSample is null)
        {
            RecordAll(pass, SampleNoMinimaAdvisoryPair(a, b, airspace, pass.Seconds, pass.Context));
            return;
        }

        if ((IsStudentTraffic(a, pass.Context)) || (IsStudentTraffic(b, pass.Context)))
        {
            Record(pass, separationSample.Event);
        }

        RecordAll(pass, SampleAdvisoryPair(a, b, separationSample.Requirement, separationSample.Event, pass.Seconds, pass.Context));
    }

    private void Record(EvaluationPass pass, TrainingEventSample sample)
    {
        pass.Observed.Add(sample.Id);
        if (Upsert(sample, pass.Seconds) is { } notice)
        {
            pass.Notices.Add(notice);
        }
    }

    private void RecordAll(EvaluationPass pass, IEnumerable<TrainingEventSample> samples)
    {
        foreach (TrainingEventSample sample in samples)
        {
            Record(pass, sample);
        }
    }

    private void DeactivateUnobserved(HashSet<string> observedThisTick, double scenarioElapsedSeconds)
    {
        foreach (TrackedEvent tracked in _events.Values)
        {
            if (tracked.IsActive && !observedThisTick.Contains(tracked.Id))
            {
                tracked.IsActive = false;
                tracked.LastObservedAtSeconds = scenarioElapsedSeconds;
            }
        }
    }

    /// <summary>
    /// Judges each approach once, at the first evaluation that sees it established (<see cref="AircraftState.ActiveApproachScore"/>):
    /// it counts in the Approaches bucket only when the aircraft is the student's traffic then (<see cref="IsStudentTraffic"/>).
    /// </summary>
    private void JudgeApproaches(List<AircraftState> aircraft, SoloTrainingServiceContext serviceContext)
    {
        foreach (AircraftState ac in aircraft)
        {
            if ((ac.ActiveApproachScore is { } score) && (_judgedApproaches.Add(ApproachKey(score))) && (IsStudentTraffic(ac, serviceContext)))
            {
                _studentApproaches.Add(ApproachKey(score));
            }
        }
    }

    private static string ApproachKey(ApproachScore score) =>
        FormattableString.Invariant($"{NormalizeCallsign(score.Callsign)}|{score.ApproachId}|{score.EstablishedAtSeconds:R}");

    /// <summary>
    /// Whether <paramref name="aircraft"/> is the student's traffic now: its track is owned by a position the student works, or,
    /// after its first contact, it is tuned to one (a null <see cref="AircraftState.TunedPosition"/> is the student's own
    /// frequency). Every scored separation, runway, rejected-takeoff and approach finding counts only for the student's traffic.
    /// </summary>
    private static bool IsStudentTraffic(AircraftState aircraft, SoloTrainingServiceContext serviceContext)
    {
        if ((aircraft.Track.Owner is { } owner) && (IsWorkedByStudent(owner, serviceContext)))
        {
            return true;
        }

        if (!aircraft.HasMadeInitialContact)
        {
            return false;
        }

        return (aircraft.TunedPosition is not { } tuned) || (IsWorkedByStudent(tuned, serviceContext));
    }

    /// <summary>
    /// Whether the student works <paramref name="position"/>: it is the student's own, or its level is in the "Positions you work"
    /// range at its airport (<see cref="StudentWorkedRange.Works"/>, the airport read from the callsign's prefix) and no AI
    /// position staffs it. With no range set, only the student's own position.
    /// </summary>
    private static bool IsWorkedByStudent(TrackOwner position, SoloTrainingServiceContext serviceContext)
    {
        if ((serviceContext.StudentPosition is { } student) && (position.IsSamePositionByCallsign(student)))
        {
            return true;
        }

        PilotContactRoster roster = serviceContext.PilotContacts;
        return (roster.StudentRange is { } range)
            && (AtcPositionLevels.LevelOf(position.Callsign) is { } level)
            && (range.Works(level, AirportPrefixOf(position.Callsign)))
            && (!roster.Positions.Any(p => (p.Agent == PilotAnsweringAgent.ControllerAi) && (p.Owner?.IsSamePositionByCallsign(position) == true)));
    }

    private static string? AirportPrefixOf(string callsign)
    {
        int underscore = callsign.IndexOf('_');
        return underscore > 0 ? callsign[..underscore] : null;
    }

    /// <summary>
    /// One <see cref="Evaluate"/> call's progress: the notices to return, the finding ids observed this tick, and the aircraft
    /// by callsign that say whether a sample involves the student's traffic.
    /// </summary>
    private sealed class EvaluationPass(double seconds, SoloTrainingServiceContext context, List<AircraftState> aircraft)
    {
        private readonly List<AircraftState> _aircraft = aircraft;
        private Dictionary<string, AircraftState>? _byCallsign;

        public double Seconds { get; } = seconds;

        public SoloTrainingServiceContext Context { get; } = context;

        public List<SoloTrainingEvent> Notices { get; } = [];

        public HashSet<string> Observed { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether any aircraft the sample names is the student's traffic (<see cref="IsStudentTraffic"/>).</summary>
        public bool InvolvesStudentTraffic(TrainingEventSample sample)
        {
            _byCallsign ??= IndexByCallsign(_aircraft);
            return sample.Callsigns.Any(callsign => (_byCallsign.TryGetValue(callsign, out AircraftState? ac)) && (IsStudentTraffic(ac, Context)));
        }

        private static Dictionary<string, AircraftState> IndexByCallsign(List<AircraftState> aircraft)
        {
            var byCallsign = new Dictionary<string, AircraftState>(StringComparer.OrdinalIgnoreCase);
            foreach (AircraftState ac in aircraft)
            {
                byCallsign[ac.Callsign] = ac;
            }

            return byCallsign;
        }
    }

    public SoloTrainingReportData BuildReport(
        bool soloTrainingMode,
        double scenarioElapsedSeconds,
        ApproachReportData approachReport,
        AircraftDebriefContext debriefContext
    )
    {
        var timeline = _events.Values.Select(t => t.ToEvent()).OrderByDescending(e => e.StartedAtSeconds).ToList();
        var active = timeline.Where(e => e.IsActive).OrderByDescending(e => e.Severity).ThenByDescending(e => e.ExposureSeconds).ToList();

        int separationLoss = ComputeEventLoss(timeline, SoloTrainingEventCategory.Separation);
        int runwayWakeLoss = ComputeEventLoss(timeline, SoloTrainingEventCategory.RunwayWake);
        int advisoryLoss = ComputeEventLoss(timeline, SoloTrainingEventCategory.AdvisoryVisual);
        int approachLoss = ComputeApproachLoss(approachReport);
        int recoveryLoss = ComputeRecoveryLoss(timeline);

        var buckets = new List<SoloTrainingScoreBucket>
        {
            new("Separation", 45, Math.Min(45, separationLoss)),
            new("Runway / Wake", 30, Math.Min(30, runwayWakeLoss)),
            new("Advisory / Visual", 15, Math.Min(15, advisoryLoss)),
            new("Approaches", 10, Math.Min(10, approachLoss)),
            new("Recovery", 10, Math.Min(10, recoveryLoss)),
        };

        int pointsLost = buckets.Sum(b => b.PointsLost);
        int score = Math.Clamp(100 - pointsLost, 0, 100);

        IReadOnlyList<AircraftDebriefData> debriefs = BuildAircraftDebriefs(timeline, debriefContext);

        return new SoloTrainingReportData(
            soloTrainingMode,
            scenarioElapsedSeconds,
            score,
            GradeFor(score),
            buckets,
            active,
            timeline,
            BuildCoachingNotes(timeline, approachReport),
            approachReport,
            debriefs
        );
    }

    private IReadOnlyList<AircraftDebriefData> BuildAircraftDebriefs(IReadOnlyList<SoloTrainingEvent> timeline, AircraftDebriefContext debriefContext)
    {
        if (debriefContext.ActiveAircraft.Count == 0 && debriefContext.CompletedAircraft.Count == 0)
        {
            _lastDebriefs = null;
            _lastDebriefHash = 0;
            return [];
        }

        // Group findings by participating callsign. SoloTrainingEvent.Callsigns lists every
        // aircraft involved in the finding, so the same finding shows up in both aircraft's
        // debrief blocks (which is what we want — separation losses are shared blame).
        var findingsByCallsign = new Dictionary<string, List<SoloTrainingEvent>>(StringComparer.OrdinalIgnoreCase);
        foreach (SoloTrainingEvent ev in timeline)
        {
            foreach (string cs in ev.Callsigns)
            {
                if (string.IsNullOrWhiteSpace(cs))
                {
                    continue;
                }
                if (!findingsByCallsign.TryGetValue(cs, out List<SoloTrainingEvent>? list))
                {
                    list = [];
                    findingsByCallsign[cs] = list;
                }
                list.Add(ev);
            }
        }

        long hash = ComputeDebriefInputsHash(timeline, debriefContext, findingsByCallsign);
        if (_lastDebriefs is not null && _lastDebriefHash == hash)
        {
            return _lastDebriefs;
        }

        var results = new List<AircraftDebriefData>(debriefContext.ActiveAircraft.Count + debriefContext.CompletedAircraft.Count);

        // Active aircraft come from the live world.
        foreach (AircraftState ac in debriefContext.ActiveAircraft)
        {
            results.Add(BuildDebriefForActive(ac, debriefContext.PrimaryAirportId, findingsByCallsign));
        }

        // Completed-and-removed aircraft come from SimulationWorld's registry. Skip any
        // callsign that's also active (the live entry wins — possible during a same-callsign
        // respawn after a removal). Within the completed list, dedupe by callsign keeping
        // the highest CompletedAtSeconds: if a controller deletes an aircraft, respawns the
        // same callsign, and lands it again, the registry holds two records; the user only
        // wants to see the most recent run on the Aircraft tab.
        var liveCallsigns = new HashSet<string>(debriefContext.ActiveAircraft.Select(a => a.Callsign), StringComparer.OrdinalIgnoreCase);
        var latestByCallsign = new Dictionary<string, CompletedAircraftRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (CompletedAircraftRecord record in debriefContext.CompletedAircraft)
        {
            if (liveCallsigns.Contains(record.Callsign))
            {
                continue;
            }
            if (
                !latestByCallsign.TryGetValue(record.Callsign, out CompletedAircraftRecord? existing)
                || record.CompletedAtSeconds > existing.CompletedAtSeconds
            )
            {
                latestByCallsign[record.Callsign] = record;
            }
        }
        foreach (CompletedAircraftRecord record in latestByCallsign.Values)
        {
            results.Add(BuildDebriefForCompleted(record, debriefContext.PrimaryAirportId, findingsByCallsign));
        }

        // Sort by spawn time so the timeline reads chronologically.
        results.Sort((a, b) => a.SpawnedAtSeconds.CompareTo(b.SpawnedAtSeconds));
        _lastDebriefs = results;
        _lastDebriefHash = hash;
        return results;
    }

    // Structural hash over the inputs that affect debrief output. Cheap to compute; if
    // it matches the previous call, the cached result list can be reused. Must cover
    // every field BuildDebriefForActive / BuildDebriefForCompleted consume — including
    // AircraftType and FlightPlan.Departure/Destination, which drive OperationKind
    // classification and the displayed route, and each callsign's winning top finding
    // (TopFinding), whose Id drives the coaching note. ExposureSeconds is deliberately
    // not hashed: it grows every tick while a finding stays active.
    private static long ComputeDebriefInputsHash(
        IReadOnlyList<SoloTrainingEvent> timeline,
        AircraftDebriefContext debriefContext,
        Dictionary<string, List<SoloTrainingEvent>> findingsByCallsign
    )
    {
        // FNV-1a 64-bit basis / prime. Order-sensitive within each input list; we don't
        // need order-independence since the inputs are produced in a stable order.
        unchecked
        {
            const ulong FnvOffset = 14695981039346656037UL;
            const ulong FnvPrime = 1099511628211UL;
            ulong h = FnvOffset;

            h = Combine(h, (ulong)debriefContext.ActiveAircraft.Count);
            foreach (AircraftState ac in debriefContext.ActiveAircraft)
            {
                h = CombineString(h, ac.Callsign);
                h = CombineString(h, ac.Cid);
                h = CombineString(h, ac.AircraftType);
                h = CombineString(h, ac.FlightPlan.Departure);
                h = CombineString(h, ac.FlightPlan.Destination);
                h = Combine(h, (ulong)ac.CompletionReason);
                h = CombineString(h, ac.CompletionDetail);
                h = Combine(h, BitConverter.DoubleToUInt64Bits(ac.SpawnedAtSeconds));
                h = Combine(h, BitConverter.DoubleToUInt64Bits(ac.CompletedAtSeconds ?? double.NaN));
            }

            h = Combine(h, (ulong)debriefContext.CompletedAircraft.Count);
            foreach (CompletedAircraftRecord rec in debriefContext.CompletedAircraft)
            {
                h = CombineString(h, rec.Callsign);
                h = Combine(h, BitConverter.DoubleToUInt64Bits(rec.CompletedAtSeconds));
                h = Combine(h, (ulong)rec.Reason);
            }

            h = CombineString(h, debriefContext.PrimaryAirportId);

            h = Combine(h, (ulong)timeline.Count);
            foreach (SoloTrainingEvent ev in timeline)
            {
                h = CombineString(h, ev.Id);
                h = Combine(h, (ulong)ev.Severity);
                h = Combine(h, ev.IsActive ? 1UL : 0UL);
            }

            h = Combine(h, (ulong)findingsByCallsign.Count);
            foreach (KeyValuePair<string, List<SoloTrainingEvent>> entry in findingsByCallsign)
            {
                h = CombineString(h, entry.Key);
                h = CombineString(h, TopFinding(entry.Value)?.Id);
            }

            return (long)h;

            static ulong Combine(ulong acc, ulong v) => (acc ^ v) * FnvPrime;
            static ulong CombineString(ulong acc, string? s)
            {
                if (s is null)
                {
                    return Combine(acc, 0);
                }
                ulong h2 = acc;
                foreach (char ch in s)
                {
                    h2 = (h2 ^ ch) * FnvPrime;
                }
                return h2;
            }
        }
    }

    private static AircraftDebriefData BuildDebriefForActive(
        AircraftState ac,
        string? primaryAirportId,
        Dictionary<string, List<SoloTrainingEvent>> findingsByCallsign
    )
    {
        string? departure = string.IsNullOrEmpty(ac.FlightPlan.Departure) ? null : ac.FlightPlan.Departure;
        string? destination = string.IsNullOrEmpty(ac.FlightPlan.Destination) ? null : ac.FlightPlan.Destination;
        OperationKind operation = ClassifyOperation(departure, destination, primaryAirportId);
        List<SoloTrainingEvent> findings = findingsByCallsign.GetValueOrDefault(ac.Callsign) ?? [];
        return BuildDebriefRow(
            ac.Callsign,
            ac.AircraftType,
            departure,
            destination,
            operation,
            ac.SpawnedAtSeconds,
            ac.CompletedAtSeconds,
            ac.CompletionReason,
            ac.CompletionDetail,
            findings
        );
    }

    private static AircraftDebriefData BuildDebriefForCompleted(
        CompletedAircraftRecord record,
        string? primaryAirportId,
        Dictionary<string, List<SoloTrainingEvent>> findingsByCallsign
    )
    {
        OperationKind operation = ClassifyOperation(record.FiledDeparture, record.FiledDestination, primaryAirportId);
        List<SoloTrainingEvent> findings = findingsByCallsign.GetValueOrDefault(record.Callsign) ?? [];
        return BuildDebriefRow(
            record.Callsign,
            record.AircraftType,
            record.FiledDeparture,
            record.FiledDestination,
            operation,
            record.SpawnedAtSeconds,
            record.CompletedAtSeconds,
            record.Reason,
            record.Detail,
            findings
        );
    }

    private static AircraftDebriefData BuildDebriefRow(
        string callsign,
        string aircraftType,
        string? departure,
        string? destination,
        OperationKind operation,
        double spawnedAt,
        double? completedAt,
        CompletionReason completionReason,
        string? completionDetail,
        List<SoloTrainingEvent> findings
    )
    {
        int separation = 0;
        int runwayWake = 0;
        int advisory = 0;
        int approachCount = 0;
        int coach = 0;
        int warning = 0;
        int safety = 0;
        var findingIds = new List<string>(findings.Count);

        foreach (SoloTrainingEvent f in findings)
        {
            findingIds.Add(f.Id);
            switch (f.Category)
            {
                case SoloTrainingEventCategory.Separation:
                    separation++;
                    break;
                case SoloTrainingEventCategory.RunwayWake:
                    runwayWake++;
                    break;
                case SoloTrainingEventCategory.AdvisoryVisual:
                    advisory++;
                    break;
                case SoloTrainingEventCategory.Approach:
                    approachCount++;
                    break;
            }
            switch (f.Severity)
            {
                case SoloTrainingEventSeverity.Coach:
                    coach++;
                    break;
                case SoloTrainingEventSeverity.Warning:
                    warning++;
                    break;
                case SoloTrainingEventSeverity.Safety:
                    safety++;
                    break;
            }
        }

        SoloTrainingEvent? topFinding = TopFinding(findings);
        string note = AircraftDebriefCoachingTemplates.Build(operation, completionReason, completionDetail, topFinding, findings.Count);

        return new AircraftDebriefData(
            callsign,
            aircraftType,
            departure,
            destination,
            operation,
            spawnedAt,
            completedAt,
            completionReason,
            completionDetail,
            separation,
            runwayWake,
            advisory,
            approachCount,
            coach,
            warning,
            safety,
            note,
            findingIds
        );
    }

    // Top finding = highest severity, breaking ties by longest active exposure (most recent
    // activity if both inactive). Mirrors the ordering used for the ActiveEvents pane so the
    // coaching note matches what the controller sees at the top. Shared with the debrief cache
    // hash so the hash and the row always pick the same winner.
    private static SoloTrainingEvent? TopFinding(List<SoloTrainingEvent> findings)
    {
        SoloTrainingEvent? topFinding = null;
        foreach (SoloTrainingEvent f in findings)
        {
            if (topFinding is null || CompareForTop(f, topFinding) > 0)
            {
                topFinding = f;
            }
        }
        return topFinding;
    }

    private static int CompareForTop(SoloTrainingEvent candidate, SoloTrainingEvent incumbent)
    {
        int sev = candidate.Severity.CompareTo(incumbent.Severity);
        if (sev != 0)
        {
            return sev;
        }
        return candidate.ExposureSeconds.CompareTo(incumbent.ExposureSeconds);
    }

    private static OperationKind ClassifyOperation(string? departure, string? destination, string? primaryAirportId)
    {
        if (string.IsNullOrWhiteSpace(primaryAirportId))
        {
            return string.IsNullOrWhiteSpace(departure) && string.IsNullOrWhiteSpace(destination) ? OperationKind.Unknown : OperationKind.Transit;
        }

        bool matchesDeparture = AirportIdMatches(departure, primaryAirportId);
        bool matchesDestination = AirportIdMatches(destination, primaryAirportId);

        // Pattern work (dep == dest == primary) reads as Departure since the aircraft
        // originated there. The completion reason (Landed vs HandedOff) makes the actual
        // outcome clear in the UI.
        if (matchesDeparture)
        {
            return OperationKind.Departure;
        }
        if (matchesDestination)
        {
            return OperationKind.Arrival;
        }
        if (string.IsNullOrWhiteSpace(departure) && string.IsNullOrWhiteSpace(destination))
        {
            return OperationKind.Unknown;
        }
        return OperationKind.Transit;
    }

    // FAA scenarios use 3-letter codes ("OAK"); some flight plans carry the ICAO prefix
    // ("KOAK"). Match either form against either form.
    private static bool AirportIdMatches(string? candidate, string primary)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }
        string c = candidate.Trim();
        string p = primary.Trim();
        if (string.Equals(c, p, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        // Tolerate the optional leading 'K' / 'P' prefix on US/Pacific airports.
        return Strip(c).Equals(Strip(p), StringComparison.OrdinalIgnoreCase);

        static string Strip(string s) => s.Length == 4 && (s[0] == 'K' || s[0] == 'P' || s[0] == 'k' || s[0] == 'p') ? s[1..] : s;
    }

    public void Reset()
    {
        _events.Clear();
        _advisoryProofs.Clear();
        _fieldAdvisoryProofs.Clear();
        _wakeAdvisoryProofs.Clear();
        _safetyAlertProofs.Clear();
        _impreciseAdvisories.Clear();
        _sameRunwayTracker.Reset();
        _judgedApproaches.Clear();
        _studentApproaches.Clear();
        _lastDebriefs = null;
        _lastDebriefHash = 0;
    }

    internal static SeparationRequirement? ResolveRequirement(AircraftState a, AircraftState b, AirspaceDatabase airspace) =>
        ResolveRequirement(a, b, airspace, lookaheadSeconds: 0.0);

    internal static SeparationRequirement? ResolveRequirement(AircraftState a, AircraftState b, AirspaceDatabase airspace, double lookaheadSeconds)
    {
        // VFR-on-top is an IFR flight (AIM §4-4-8) but is never provided IFR separation
        // (7110.65 §7-3-1 NOTE 2), so it is the VFR party for every minimum below — including
        // in Class B, where it takes the reduced Class B VFR standard, not 3 NM / 1000 ft.
        bool aVfrForSeparation = a.FlightPlan.IsVfr || a.FlightPlan.Altitude.IsVfrOnTop;
        bool bVfrForSeparation = b.FlightPlan.IsVfr || b.FlightPlan.Altitude.IsVfrOnTop;

        if (!aVfrForSeparation && !bVfrForSeparation)
        {
            return new SeparationRequirement(
                "IFR radar separation",
                SoloTrainingEventCategory.Separation,
                "7110.65 §5-5-4, §5-5-5, §4-5-1",
                TerminalRadarHorizontalNm,
                IfrVerticalFt,
                "Maintain at least 3 NM radar separation or 1,000 ft vertical separation between IFR aircraft."
            );
        }

        HashSet<AirspaceClass> applicableClasses = FindApplicableAirspaceClasses(a, b, airspace, lookaheadSeconds);
        if (applicableClasses.Contains(AirspaceClass.Bravo))
        {
            // §7-9-4.2/.3: a VFR aircraft is separated from the *other* aircraft, so the 1.5 NM floor
            // keys on what it is separated from — the non-VFR party in a mixed pair, or either party
            // in a VFR-from-VFR pair (each is separated from the other). Reachable only with at least
            // one VFR-for-separation party (the both-IFR case returned above).
            bool separatedFromHeavyOrTurbojet =
                (aVfrForSeparation && bVfrForSeparation)
                    ? IsLargeOrTurbojet(a) || IsLargeOrTurbojet(b)
                    : IsLargeOrTurbojet(aVfrForSeparation ? b : a);
            if (!separatedFromHeavyOrTurbojet)
            {
                return new SeparationRequirement(
                    "Class B target-resolution separation",
                    SoloTrainingEventCategory.Separation,
                    "7110.65 §7-9-4",
                    ClassBTargetResolutionNm,
                    ClassBVerticalFt,
                    "VFR aircraft in Class B require target resolution, 500 ft vertical, or visual separation from aircraft 19,000 lb or less."
                );
            }

            return new SeparationRequirement(
                "Class B large/turbojet separation",
                SoloTrainingEventCategory.Separation,
                "7110.65 §7-9-4",
                ClassBHeavyOrTurbojetHorizontalNm,
                ClassBVerticalFt,
                "VFR aircraft in Class B require 1.5 NM, 500 ft vertical, or visual separation from turbojets and aircraft over 19,000 lb."
            );
        }

        if (
            (applicableClasses.Contains(AirspaceClass.Charlie) || IsClassCOuterAreaPair(a, b, airspace, lookaheadSeconds))
            && (aVfrForSeparation != bVfrForSeparation)
        )
        {
            return new SeparationRequirement(
                applicableClasses.Contains(AirspaceClass.Charlie)
                    ? "Class C IFR/VFR target-resolution separation"
                    : "Class C outer-area IFR/VFR target-resolution separation",
                SoloTrainingEventCategory.Separation,
                "7110.65 §7-8-2; 7110.65 §7-8-3; AIM §3-2-4",
                ClassCTargetResolutionNm,
                ClassCVerticalFt,
                "VFR aircraft in Class C require target resolution, 500 ft vertical, or visual separation from IFR aircraft."
            );
        }

        return null;
    }

    private static bool IsClassCOuterAreaPair(AircraftState a, AircraftState b, AirspaceDatabase airspace, double lookaheadSeconds) =>
        (IsInClassCOuterArea(a, airspace, lookaheadSeconds)) || (IsInClassCOuterArea(b, airspace, lookaheadSeconds));

    private static bool IsInClassCOuterArea(AircraftState aircraft, AirspaceDatabase airspace, double lookaheadSeconds)
    {
        LatLon position = ProjectPosition(aircraft, lookaheadSeconds);
        double altitude = ProjectAltitude(aircraft, lookaheadSeconds);
        NavigationDatabase navDb = NavigationDatabase.Instance;

        foreach (
            IGrouping<string, AirspaceVolume> group in airspace
                .Volumes.Where(v => v.Class == AirspaceClass.Charlie)
                .GroupBy(v => !string.IsNullOrWhiteSpace(v.IcaoId) ? v.IcaoId : v.Ident)
        )
        {
            string airportId = group.Key;
            (double Lat, double Lon)? airport = navDb.GetAirportPosition(airportId);
            if (airport is null)
            {
                continue;
            }

            var airportPosition = new LatLon(airport.Value.Lat, airport.Value.Lon);
            double ceiling = group.Max(v => v.UpperFtMsl);
            if (GeoMath.DistanceNm(position, airportPosition) <= 20.0 && altitude <= ceiling)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEligibleAirborneTarget(AircraftState aircraft) =>
        !aircraft.IsOnGround && aircraft.Transponder.Mode.Equals("C", StringComparison.OrdinalIgnoreCase) && !aircraft.Ghost.IsUnsupported;

    private static HashSet<AirspaceClass> FindApplicableAirspaceClasses(
        AircraftState a,
        AircraftState b,
        AirspaceDatabase airspace,
        double lookaheadSeconds
    )
    {
        var classes = new HashSet<AirspaceClass>();
        foreach (AirspaceVolume volume in FindContainingProjectedAirspace(a, airspace, lookaheadSeconds))
        {
            classes.Add(volume.Class);
        }

        foreach (AirspaceVolume volume in FindContainingProjectedAirspace(b, airspace, lookaheadSeconds))
        {
            classes.Add(volume.Class);
        }

        return classes;
    }

    private static IEnumerable<AirspaceVolume> FindContainingProjectedAirspace(
        AircraftState aircraft,
        AirspaceDatabase airspace,
        double lookaheadSeconds
    )
    {
        LatLon position = ProjectPosition(aircraft, lookaheadSeconds);
        double altitude = ProjectAltitude(aircraft, lookaheadSeconds);
        return airspace.FindContaining(position, altitude);
    }

    private static bool IsLargeOrTurbojet(AircraftState aircraft)
    {
        FaaAircraftRecord? record = FaaAircraftDatabase.Get(aircraft.AircraftType);
        if (record is not null)
        {
            if (record.MtowLb > 19000.0)
            {
                return true;
            }

            return record.PhysicalClassEngine?.Contains("Jet", StringComparison.OrdinalIgnoreCase) == true;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        return category == AircraftCategory.Jet;
    }

    private static bool IsCoveredByVisualFollow(AircraftState a, AircraftState b)
    {
        bool aFollowingB =
            a.Approach.HasReportedTrafficInSight
            && a.Approach.FollowingCallsign is not null
            && a.Approach.FollowingCallsign.Equals(b.Callsign, StringComparison.OrdinalIgnoreCase);
        bool bFollowingA =
            b.Approach.HasReportedTrafficInSight
            && b.Approach.FollowingCallsign is not null
            && b.Approach.FollowingCallsign.Equals(a.Callsign, StringComparison.OrdinalIgnoreCase);
        return aFollowingB || bFollowingA;
    }

    private static string? ResolveTrafficAdvisoryTarget(AircraftState aircraft, ParsedCommand command) =>
        command switch
        {
            ReportTrafficInSightCommand rtis => ResolveTrafficAdvisoryTarget(aircraft, rtis.TargetCallsign),
            ReportTrafficInSightForcedCommand rtisf => ResolveTrafficAdvisoryTarget(aircraft, rtisf.TargetCallsign),
            _ => null,
        };

    private static string? ResolveTrafficAdvisoryTarget(AircraftState aircraft, string? commandTarget) =>
        !string.IsNullOrWhiteSpace(commandTarget) ? commandTarget.Trim().ToUpperInvariant()
        : !string.IsNullOrWhiteSpace(aircraft.Approach.LastReportedTrafficCallsign)
            ? aircraft.Approach.LastReportedTrafficCallsign.Trim().ToUpperInvariant()
        : null;

    /// <summary>
    /// The commands of <paramref name="command"/> that take effect at issue time: the first block when it has no
    /// condition, or every block of an unconditioned compound made only of phase-transparent commands. A conditioned
    /// block, and a later <c>;</c> block that waits on the one before it, apply later (docs/command-chaining.md).
    /// </summary>
    internal static IEnumerable<ParsedCommand> EnumerateImmediatelyAppliedCommands(CompoundCommand command)
    {
        if (IsUnconditionedTransparentCompound(command))
        {
            return command.Blocks.SelectMany(block => block.Commands);
        }

        ParsedBlock? firstBlock = command.Blocks.FirstOrDefault();
        return firstBlock?.Condition is null ? firstBlock?.Commands ?? [] : [];
    }

    private static bool IsUnconditionedTransparentCompound(CompoundCommand command)
    {
        foreach (ParsedBlock block in command.Blocks)
        {
            if (block.Condition is not null)
            {
                return false;
            }

            foreach (ParsedCommand commandInBlock in block.Commands)
            {
                if (commandInBlock is UnsupportedCommand)
                {
                    return false;
                }

                if (!CommandDescriber.IsPhaseTransparent(CommandDescriber.ToCanonicalType(commandInBlock)))
                {
                    return false;
                }
            }
        }

        return command.Blocks.Count > 0;
    }

    /// <summary>
    /// Broad-phase reject for the O(n²) separation/advisory pairwise loop: a pair whose current lateral
    /// separation already exceeds every requirement (max <see cref="TerminalRadarHorizontalNm"/> ×
    /// <see cref="WarningMargin"/>) plus the most they could converge over the longest lookahead
    /// (<see cref="CoachLookaheadSeconds"/>, bounded by the sum of ground speeds) cannot produce any
    /// sample from <see cref="SamplePair"/> or <see cref="SampleNoMinimaAdvisoryPair"/>. Skipping it is
    /// behavior-identical to running them and getting nulls — including the not-observed-this-tick event
    /// teardown — so this is a pure speedup, not a rule change. Conservative on every axis (uses the
    /// largest minima, the warning margin, and a head-on closure upper bound).
    /// </summary>
    private static bool PairTooFarToInteract(AircraftState a, AircraftState b)
    {
        double currentHorizontalNm = GeoMath.DistanceNm(a.Position, b.Position);
        double maxClosureNm = (Math.Max(a.GroundSpeed, 0.0) + Math.Max(b.GroundSpeed, 0.0)) * CoachLookaheadSeconds / 3600.0;
        double broadPhaseNm = (TerminalRadarHorizontalNm * WarningMargin) + maxClosureNm;
        return currentHorizontalNm > broadPhaseNm;
    }

    private static SeparationTrainingSample? SamplePair(AircraftState a, AircraftState b, AirspaceDatabase airspace, double scenarioElapsedSeconds)
    {
        (double HorizontalNm, double VerticalFt) current = ComputeSeparation(a, b, lookaheadSeconds: 0.0);
        (double HorizontalNm, double VerticalFt) projected30 = ComputeSeparation(a, b, WarningLookaheadSeconds);
        (double HorizontalNm, double VerticalFt) projected60 = ComputeSeparation(a, b, CoachLookaheadSeconds);
        SeparationRequirement? currentRequirement = ResolveRequirement(a, b, airspace, lookaheadSeconds: 0.0);
        SeparationRequirement? projected30Requirement = ResolveRequirement(a, b, airspace, WarningLookaheadSeconds);
        SeparationRequirement? projected60Requirement = ResolveRequirement(a, b, airspace, CoachLookaheadSeconds);

        bool currentViolation = (currentRequirement is not null) && Violates(current.HorizontalNm, current.VerticalFt, currentRequirement);
        bool warningViolation =
            (projected30Requirement is not null) && Violates(projected30.HorizontalNm, projected30.VerticalFt, projected30Requirement);
        bool coachViolation =
            (projected60Requirement is not null) && Violates(projected60.HorizontalNm, projected60.VerticalFt, projected60Requirement);
        bool warningMargin = (currentRequirement is not null) && WithinWarningMargin(current.HorizontalNm, current.VerticalFt, currentRequirement);

        SoloTrainingEventSeverity? severity =
            currentViolation ? SoloTrainingEventSeverity.Safety
            : warningViolation || warningMargin ? SoloTrainingEventSeverity.Warning
            : coachViolation ? SoloTrainingEventSeverity.Coach
            : null;
        SampledSeparation? trigger =
            currentViolation || warningMargin ? new SampledSeparation(0.0, current.HorizontalNm, current.VerticalFt, currentRequirement)
            : warningViolation
                ? new SampledSeparation(WarningLookaheadSeconds, projected30.HorizontalNm, projected30.VerticalFt, projected30Requirement)
            : coachViolation ? new SampledSeparation(CoachLookaheadSeconds, projected60.HorizontalNm, projected60.VerticalFt, projected60Requirement)
            : null;

        if (severity is null || trigger?.Requirement is null)
        {
            return null;
        }

        SeparationRequirement requirement = trigger.Requirement;
        string id = MakePairEventId(requirement.Name, a.Callsign, b.Callsign);
        string title = severity == SoloTrainingEventSeverity.Safety ? $"{requirement.Name} loss" : $"{requirement.Name} risk";
        string spacingLabel = trigger.LookaheadSeconds <= 0.0 ? "Current spacing" : $"{trigger.LookaheadSeconds:F0}-second projected spacing";
        string description =
            $"{a.Callsign} and {b.Callsign}: {requirement.CoachingText} {spacingLabel} is "
            + $"{trigger.HorizontalNm:F1} NM and {trigger.VerticalFt:F0} ft.";

        return new SeparationTrainingSample(
            new TrainingEventSample(
                id,
                requirement.Category,
                severity.Value,
                title,
                description,
                requirement.RuleReference,
                scenarioElapsedSeconds,
                [a.Callsign, b.Callsign],
                null,
                requirement.RequiredHorizontalNm,
                trigger.HorizontalNm,
                requirement.RequiredVerticalFt,
                trigger.VerticalFt,
                null,
                null
            ),
            requirement
        );
    }

    private List<TrainingEventSample> SampleAdvisoryPair(
        AircraftState a,
        AircraftState b,
        SeparationRequirement requirement,
        TrainingEventSample separationSample,
        double scenarioElapsedSeconds,
        SoloTrainingServiceContext serviceContext
    )
    {
        var samples = new List<TrainingEventSample>(capacity: 2);
        if (separationSample.Severity == SoloTrainingEventSeverity.Safety)
        {
            if (IsStudentServiceRecipient(a, serviceContext) && !HasSafetyAlertProof(a.Callsign, b.Callsign))
            {
                samples.Add(CreateSafetyAlertSample(a, b, requirement, separationSample, scenarioElapsedSeconds));
            }

            if (IsStudentServiceRecipient(b, serviceContext) && !HasSafetyAlertProof(b.Callsign, a.Callsign))
            {
                samples.Add(CreateSafetyAlertSample(b, a, requirement, separationSample, scenarioElapsedSeconds));
            }
        }
        else
        {
            if (IsStudentServiceRecipient(a, serviceContext) && !HasTrafficAdvisoryProof(a.Callsign, b.Callsign))
            {
                samples.Add(CreateAdvisorySample(a, b, requirement, separationSample, scenarioElapsedSeconds));
            }

            if (IsStudentServiceRecipient(b, serviceContext) && !HasTrafficAdvisoryProof(b.Callsign, a.Callsign))
            {
                samples.Add(CreateAdvisorySample(b, a, requirement, separationSample, scenarioElapsedSeconds));
            }
        }

        return samples;
    }

    private List<TrainingEventSample> SampleNoMinimaAdvisoryPair(
        AircraftState a,
        AircraftState b,
        AirspaceDatabase airspace,
        double scenarioElapsedSeconds,
        SoloTrainingServiceContext serviceContext
    )
    {
        (double HorizontalNm, double VerticalFt) current = ComputeSeparation(a, b, lookaheadSeconds: 0.0);
        if ((current.HorizontalNm > TerminalRadarHorizontalNm) || (current.VerticalFt > IfrVerticalFt))
        {
            return [];
        }

        bool classCContext =
            (FindApplicableAirspaceClasses(a, b, airspace, lookaheadSeconds: 0.0).Contains(AirspaceClass.Charlie))
            || (IsClassCOuterAreaPair(a, b, airspace, lookaheadSeconds: 0.0));
        var requirement = new SeparationRequirement(
            classCContext ? "Class C traffic advisory service" : "Traffic advisory service",
            SoloTrainingEventCategory.AdvisoryVisual,
            classCContext ? "7110.65 §7-8-2, §2-1-21" : "7110.65 §2-1-21",
            TerminalRadarHorizontalNm,
            IfrVerticalFt,
            classCContext
                ? "Provide Class C traffic advisories to participating aircraft when traffic is proximate."
                : "Provide traffic advisories to participating aircraft when traffic is proximate and workload permits."
        );
        var sample = new TrainingEventSample(
            MakePairEventId(requirement.Name, a.Callsign, b.Callsign),
            SoloTrainingEventCategory.AdvisoryVisual,
            SoloTrainingEventSeverity.Warning,
            "Traffic advisory service needed",
            $"{a.Callsign} and {b.Callsign}: {requirement.CoachingText} Current spacing is {current.HorizontalNm:F1} NM "
                + $"and {current.VerticalFt:F0} ft.",
            requirement.RuleReference,
            scenarioElapsedSeconds,
            [a.Callsign, b.Callsign],
            null,
            null,
            current.HorizontalNm,
            null,
            current.VerticalFt,
            null,
            null
        );

        return SampleAdvisoryPair(a, b, requirement, sample, scenarioElapsedSeconds, serviceContext);
    }

    private TrainingEventSample? SampleVisualApproach(
        AircraftState aircraft,
        double scenarioElapsedSeconds,
        SoloTrainingServiceContext serviceContext
    )
    {
        if ((!IsStudentServiceRecipient(aircraft, serviceContext)) || (!IsVisualApproachWithoutFollow(aircraft)) || (HasFieldInSightProof(aircraft)))
        {
            return null;
        }

        string id = $"VISUAL_APPROACH_FIELD_PROOF_{NormalizeCallsign(aircraft.Callsign)}";
        return new TrainingEventSample(
            id,
            SoloTrainingEventCategory.AdvisoryVisual,
            SoloTrainingEventSeverity.Warning,
            "Visual approach field proof missing",
            $"{aircraft.Callsign}: accepted CVA without field-in-sight proof.",
            "7110.65 §7-4-3; AIM §5-4-23",
            scenarioElapsedSeconds,
            [aircraft.Callsign],
            aircraft.Phases?.AssignedRunway?.Designator,
            null,
            null,
            null,
            null,
            "Confirm the airport is in sight before issuing a visual approach clearance.",
            "No accepted structured RFIS proof and the aircraft has not reported the field in sight."
        );
    }

    private static bool IsVisualApproachWithoutFollow(AircraftState aircraft) =>
        (aircraft.Phases?.ActiveApproach?.ApproachId.StartsWith("VIS", StringComparison.OrdinalIgnoreCase) == true)
        && (string.IsNullOrWhiteSpace(aircraft.Approach.FollowingCallsign));

    private bool HasFieldInSightProof(AircraftState aircraft) =>
        (aircraft.Approach.HasReportedFieldInSight) || (_fieldAdvisoryProofs.Contains(NormalizeCallsign(aircraft.Callsign)));

    private static bool IsStudentServiceRecipient(AircraftState aircraft, SoloTrainingServiceContext serviceContext)
    {
        if ((!aircraft.HasMadeInitialContact) || (aircraft.IsTunedAwayFrom(serviceContext.StudentPosition)))
        {
            return false;
        }

        return PilotInitialContactEligibility.CanInitiateWithStudent(aircraft, serviceContext.InitialContactEligibility);
    }

    private bool HasTrafficAdvisoryProof(string recipientCallsign, string targetCallsign) =>
        _advisoryProofs.Contains(MakeAdvisoryProofKey(recipientCallsign, targetCallsign));

    private bool HasSafetyAlertProof(string recipientCallsign, string targetCallsign)
    {
        foreach (SafetyAlertProof proof in _safetyAlertProofs)
        {
            if (
                proof.RecipientCallsign.Equals(recipientCallsign, StringComparison.OrdinalIgnoreCase)
                && proof.TargetCallsign.Equals(targetCallsign, StringComparison.OrdinalIgnoreCase)
            )
            {
                proof.UsedForSafetyState = true;
                return true;
            }
        }

        return false;
    }

    private List<TrainingEventSample> SampleWakeAdvisoryProofs(
        IReadOnlyList<RunwayEventSample> runwaySamples,
        IReadOnlyList<WakeDirectiveContext> wakeContexts,
        List<AircraftState> aircraft,
        double scenarioElapsedSeconds,
        SoloTrainingServiceContext serviceContext
    )
    {
        var candidates = new List<WakeAdvisoryCandidate>();
        var contextIdsWithRunwaySamples = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RunwayEventSample runwaySample in runwaySamples)
        {
            TrainingEventSample sample = runwaySample.Sample;
            if (runwaySample.WakeContext is not null)
            {
                contextIdsWithRunwaySamples.Add(runwaySample.WakeContext.SourceEventId);
            }

            WakeDirectiveContext? wakeContext = ApplyServiceContext(runwaySample.WakeContext, serviceContext);
            if (wakeContext is not null && serviceContext.WakeDirectives.FindMatches(wakeContext).Any(HasSuppressWakeAdvisoryEffect))
            {
                continue;
            }

            if (!IsWakeAdvisoryContext(sample) || sample.Callsigns.Count < 2)
            {
                continue;
            }

            AircraftState? recipient = aircraft.FirstOrDefault(a => a.Callsign.Equals(sample.Callsigns[1], StringComparison.OrdinalIgnoreCase));
            AircraftState? target = aircraft.FirstOrDefault(a => a.Callsign.Equals(sample.Callsigns[0], StringComparison.OrdinalIgnoreCase));
            if (recipient is null || target is null || !IsStudentServiceRecipient(recipient, serviceContext))
            {
                continue;
            }

            candidates.Add(
                new WakeAdvisoryCandidate(
                    sample.Id,
                    recipient,
                    target,
                    sample.RuleReference,
                    sample.RunwayId,
                    sample.ActualHorizontalNm,
                    sample.ActualVerticalFt
                )
            );
        }

        foreach (WakeDirectiveContext context in wakeContexts)
        {
            if (contextIdsWithRunwaySamples.Contains(context.SourceEventId))
            {
                continue;
            }

            WakeDirectiveContext? resolvedContext = ApplyServiceContext(context, serviceContext);
            IReadOnlyList<WakeDirectiveRule> matches = serviceContext.WakeDirectives.FindMatches(resolvedContext!);
            if (!matches.Any(HasRequireWakeAdvisoryEffect) || matches.Any(HasSuppressWakeAdvisoryEffect))
            {
                continue;
            }

            AircraftState? recipient = aircraft.FirstOrDefault(a =>
                a.Callsign.Equals(context.SucceedingCallsign, StringComparison.OrdinalIgnoreCase)
            );
            AircraftState? target = aircraft.FirstOrDefault(a => a.Callsign.Equals(context.PrecedingCallsign, StringComparison.OrdinalIgnoreCase));
            if (recipient is null || target is null || !IsStudentServiceRecipient(recipient, serviceContext))
            {
                continue;
            }

            string ruleReference =
                matches.FirstOrDefault(rule => !string.IsNullOrWhiteSpace(rule.RuleReference))?.RuleReference ?? context.SourceRuleReference;
            string runwayId =
                resolvedContext!.Relation == WakeDirectiveRelation.SameRunway
                    ? resolvedContext.PrecedingRunwayId
                    : $"{resolvedContext.PrecedingRunwayId}/{resolvedContext.SucceedingRunwayId}";
            candidates.Add(new WakeAdvisoryCandidate(resolvedContext.SourceEventId, recipient, target, ruleReference, runwayId, null, null));
        }

        var countByRecipient = candidates
            .GroupBy(candidate => NormalizeCallsign(candidate.Recipient.Callsign), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var results = new List<TrainingEventSample>();
        foreach (WakeAdvisoryCandidate candidate in candidates)
        {
            string recipientKey = NormalizeCallsign(candidate.Recipient.Callsign);
            if (countByRecipient[recipientKey] == 1 && HasWakeAdvisoryProof(candidate))
            {
                continue;
            }

            results.Add(CreateWakeAdvisorySample(candidate, scenarioElapsedSeconds));
        }

        return results;
    }

    private static bool HasRequireWakeAdvisoryEffect(WakeDirectiveRule rule) => rule.Effects.Contains(WakeDirectiveEffect.RequireWakeAdvisory);

    private static bool HasSuppressWakeAdvisoryEffect(WakeDirectiveRule rule) => rule.Effects.Contains(WakeDirectiveEffect.SuppressWakeAdvisory);

    private static WakeDirectiveContext? ApplyServiceContext(WakeDirectiveContext? context, SoloTrainingServiceContext serviceContext) =>
        context is null
            ? null
            : context with
            {
                ArtccId = serviceContext.InitialContactEligibility.ArtccId ?? context.ArtccId,
                AirportId = context.AirportId ?? serviceContext.InitialContactEligibility.PrimaryAirportId,
            };

    private static bool IsWakeAdvisoryContext(TrainingEventSample sample) =>
        sample.Category == SoloTrainingEventCategory.RunwayWake
        && (
            sample.Title.Contains("wake", StringComparison.OrdinalIgnoreCase)
            || sample.RuleReference.Contains("§5-5-4", StringComparison.OrdinalIgnoreCase)
        );

    private bool HasWakeAdvisoryProof(WakeAdvisoryCandidate candidate)
    {
        foreach (WakeAdvisoryProof proof in _wakeAdvisoryProofs)
        {
            if (
                proof.RecipientCallsign.Equals(candidate.Recipient.Callsign, StringComparison.OrdinalIgnoreCase)
                && proof.CanApplyTo(candidate.SourceEventId)
            )
            {
                return true;
            }
        }

        return false;
    }

    private static TrainingEventSample CreateWakeAdvisorySample(WakeAdvisoryCandidate candidate, double scenarioElapsedSeconds)
    {
        string id = $"WAKE_ADVISORY_{NormalizeCallsign(candidate.Recipient.Callsign)}_{candidate.SourceEventId}";
        return new TrainingEventSample(
            id,
            SoloTrainingEventCategory.AdvisoryVisual,
            SoloTrainingEventSeverity.Warning,
            "Wake turbulence advisory missing",
            $"{candidate.Recipient.Callsign}: issue caution wake turbulence for {candidate.Target.Callsign} before the wake-sensitive operation.",
            $"7110.65 §2-1-20; {candidate.SourceRuleReference}",
            scenarioElapsedSeconds,
            [candidate.Recipient.Callsign, candidate.Target.Callsign],
            candidate.RunwayId,
            null,
            candidate.ActualHorizontalNm,
            null,
            candidate.ActualVerticalFt,
            "Issue caution wake turbulence when wake from the preceding aircraft may affect the succeeding aircraft.",
            $"No accepted CWT proof for {candidate.Recipient.Callsign}."
        );
    }

    private static TrainingEventSample CreateAdvisorySample(
        AircraftState recipient,
        AircraftState target,
        SeparationRequirement requirement,
        TrainingEventSample separationSample,
        double scenarioElapsedSeconds
    )
    {
        string id = MakeAdvisoryEventId(requirement.Name, recipient.Callsign, target.Callsign);
        string requiredText =
            requirement.Name.StartsWith("Class B", StringComparison.OrdinalIgnoreCase)
                ? "Issue a mandatory Class B traffic advisory before proximity diminishes below applicable separation minima."
            : requirement.Name.StartsWith("Class C", StringComparison.OrdinalIgnoreCase)
                ? "Issue a Class C traffic advisory before proximity diminishes below applicable IFR/VFR separation minima."
            : "Issue a traffic advisory before proximity diminishes below applicable separation minima.";
        string actualText = $"No accepted structured RTIS proof for {recipient.Callsign} about {target.Callsign}.";
        string description =
            $"{recipient.Callsign}: issue traffic advisory for {target.Callsign}; {requirement.CoachingText} Current spacing is "
            + $"{separationSample.ActualHorizontalNm:F1} NM and {separationSample.ActualVerticalFt:F0} ft.";

        return new TrainingEventSample(
            id,
            SoloTrainingEventCategory.AdvisoryVisual,
            separationSample.Severity,
            separationSample.Severity == SoloTrainingEventSeverity.Safety ? "Traffic advisory missing" : "Traffic advisory needed",
            description,
            AdvisoryRuleReference(requirement),
            scenarioElapsedSeconds,
            [recipient.Callsign, target.Callsign],
            null,
            null,
            null,
            null,
            null,
            requiredText,
            actualText
        );
    }

    private static TrainingEventSample CreateSafetyAlertSample(
        AircraftState recipient,
        AircraftState target,
        SeparationRequirement requirement,
        TrainingEventSample separationSample,
        double scenarioElapsedSeconds
    )
    {
        string id = MakeSafetyAlertEventId(requirement.Name, recipient.Callsign, target.Callsign);
        string description =
            $"{recipient.Callsign}: issue safety alert for {target.Callsign}; current spacing is "
            + $"{separationSample.ActualHorizontalNm:F1} NM and {separationSample.ActualVerticalFt:F0} ft.";

        return new TrainingEventSample(
            id,
            SoloTrainingEventCategory.AdvisoryVisual,
            SoloTrainingEventSeverity.Safety,
            "Safety alert missing",
            description,
            "7110.65 §2-1-6",
            scenarioElapsedSeconds,
            [recipient.Callsign, target.Callsign],
            null,
            null,
            null,
            null,
            null,
            "Issue a traffic safety alert when another aircraft is in unsafe proximity.",
            $"No accepted SAFAL proof for {recipient.Callsign} about {target.Callsign}."
        );
    }

    private static string AdvisoryRuleReference(SeparationRequirement requirement) =>
        requirement.Name.StartsWith("Class B", StringComparison.OrdinalIgnoreCase) ? "7110.65 §7-9-5, §2-1-21"
        : requirement.Name.StartsWith("Class C", StringComparison.OrdinalIgnoreCase) ? "7110.65 §7-8-2, §2-1-21"
        : "7110.65 §2-1-21";

    private IEnumerable<TrainingEventSample> SampleSafetyAlertOveruse(double scenarioElapsedSeconds)
    {
        foreach (SafetyAlertProof proof in _safetyAlertProofs)
        {
            if (proof.UsedForSafetyState || proof.OveruseRecorded)
            {
                continue;
            }

            proof.OveruseRecorded = true;
            string id = $"SAFETY_ALERT_OVERUSE_{proof.RecipientCallsign}_{proof.TargetCallsign}_{proof.ScenarioElapsedSeconds:F0}".ToUpperInvariant();
            yield return new TrainingEventSample(
                id,
                SoloTrainingEventCategory.AdvisoryVisual,
                SoloTrainingEventSeverity.Warning,
                "Safety alert overused",
                $"{proof.RecipientCallsign}: SAFAL was issued for {proof.TargetCallsign} without a current safety-severity unsafe-proximity state.",
                "7110.65 §2-1-6",
                scenarioElapsedSeconds,
                [proof.RecipientCallsign, proof.TargetCallsign],
                null,
                null,
                null,
                null,
                null,
                "Reserve traffic safety alerts for unsafe aircraft proximity.",
                "Accepted SAFAL did not match a current safety-severity pair state."
            );
        }
    }

    private IEnumerable<TrainingEventSample> SampleImpreciseAdvisories(double scenarioElapsedSeconds)
    {
        foreach (ImpreciseAdvisoryProof advisory in _impreciseAdvisories)
        {
            if (advisory.NoteRecorded)
            {
                continue;
            }

            advisory.NoteRecorded = true;
            string id =
                $"ADVISORY_IMPRECISE_{advisory.RecipientCallsign}_{advisory.TargetCallsign}_{advisory.ScenarioElapsedSeconds:F0}".ToUpperInvariant();
            yield return new TrainingEventSample(
                id,
                SoloTrainingEventCategory.AdvisoryVisual,
                SoloTrainingEventSeverity.Coach,
                "Traffic advisory imprecise",
                $"{advisory.RecipientCallsign}: traffic advisory for {advisory.TargetCallsign} was accepted but imprecise ({advisory.Detail}).",
                "7110.65 §2-1-21",
                scenarioElapsedSeconds,
                [advisory.RecipientCallsign, advisory.TargetCallsign],
                null,
                null,
                null,
                null,
                null,
                "Refine the clock, distance, direction, type, or altitude in the traffic call so the pilot can acquire the traffic.",
                advisory.Detail
            );
        }
    }

    private static (double HorizontalNm, double VerticalFt) ComputeSeparation(AircraftState a, AircraftState b, double lookaheadSeconds)
    {
        LatLon aPosition = ProjectPosition(a, lookaheadSeconds);
        LatLon bPosition = ProjectPosition(b, lookaheadSeconds);
        double aAltitude = ProjectAltitude(a, lookaheadSeconds);
        double bAltitude = ProjectAltitude(b, lookaheadSeconds);
        return (GeoMath.DistanceNm(aPosition, bPosition), Math.Abs(aAltitude - bAltitude));
    }

    private static double ProjectAltitude(AircraftState aircraft, double lookaheadSeconds) =>
        aircraft.Altitude + (aircraft.VerticalSpeed * lookaheadSeconds / 60.0);

    private static LatLon ProjectPosition(AircraftState aircraft, double lookaheadSeconds)
    {
        if (lookaheadSeconds <= 0.0 || aircraft.GroundSpeed <= 0.0)
        {
            return aircraft.Position;
        }

        double distanceNm = aircraft.GroundSpeed * lookaheadSeconds / 3600.0;
        return GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueTrack, distanceNm);
    }

    private static bool Violates(double horizontalNm, double verticalFt, SeparationRequirement requirement) =>
        (horizontalNm < requirement.RequiredHorizontalNm) && (verticalFt < requirement.RequiredVerticalFt);

    private static bool WithinWarningMargin(double horizontalNm, double verticalFt, SeparationRequirement requirement) =>
        (horizontalNm < requirement.RequiredHorizontalNm * WarningMargin) && (verticalFt < requirement.RequiredVerticalFt * WarningMargin);

    /// <summary>
    /// Findings for rejected-takeoff episodes (issue #410), sampled from the braking phase's own
    /// state while it is current — so each event goes inactive once the aircraft stops. A
    /// pilot-initiated reject (blocked runway) is the trainable §3-9-6.a event on its own; the
    /// stop running past the blocking occupant, and an overrun of the pavement end, each escalate
    /// to a Safety finding. A CTOC-commanded abort (AutoTriggered false) is the controller
    /// *fixing* the situation and scores nothing by itself.
    /// </summary>
    private static IEnumerable<TrainingEventSample> SampleRejectedTakeoffEvents(List<AircraftState> aircraft, double scenarioElapsedSeconds)
    {
        foreach (AircraftState ac in aircraft)
        {
            if (ac.Phases?.CurrentPhase is not RejectedTakeoffPhase reject)
            {
                continue;
            }

            string? runwayId = ac.Phases.DepartureRunway?.Designator ?? ac.Phases.AssignedRunway?.Designator;
            string runwayClause = runwayId is not null ? $" (runway {runwayId})" : "";

            if (reject.AutoTriggered)
            {
                yield return new TrainingEventSample(
                    $"RTO_{NormalizeCallsign(ac.Callsign)}",
                    SoloTrainingEventCategory.RunwayWake,
                    SoloTrainingEventSeverity.Warning,
                    "Departure rejected its takeoff for a runway occupant",
                    $"{ac.Callsign} rejected its takeoff because another aircraft blocked the runway ahead{runwayClause} — "
                        + "a departure must not roll toward an occupied runway.",
                    "7110.65 3-9-6.a",
                    scenarioElapsedSeconds,
                    [ac.Callsign],
                    runwayId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null
                );
            }

            if (reject.CannotStopShortOf is { } blocked)
            {
                yield return new TrainingEventSample(
                    $"RTO_NO_SEPARATION_{NormalizeCallsign(ac.Callsign)}",
                    SoloTrainingEventCategory.RunwayWake,
                    SoloTrainingEventSeverity.Safety,
                    "Rejected takeoff cannot stop short of the traffic",
                    $"{ac.Callsign} rejected its takeoff but cannot stop short of {blocked} on the runway{runwayClause}.",
                    "7110.65 3-9-6.a",
                    scenarioElapsedSeconds,
                    [ac.Callsign, blocked],
                    runwayId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null
                );
            }

            if (reject.OverrunReported)
            {
                yield return new TrainingEventSample(
                    $"RTO_OVERRUN_{NormalizeCallsign(ac.Callsign)}",
                    SoloTrainingEventCategory.RunwayWake,
                    SoloTrainingEventSeverity.Safety,
                    "Rejected takeoff overran the runway",
                    $"{ac.Callsign} rejected its takeoff for a blocked runway and could not stop on the remaining pavement{runwayClause}.",
                    "7110.65 3-9-6.a",
                    scenarioElapsedSeconds,
                    [ac.Callsign],
                    runwayId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null
                );
            }
        }
    }

    private SoloTrainingEvent? Upsert(TrainingEventSample sample, double scenarioElapsedSeconds)
    {
        if (!_events.TryGetValue(sample.Id, out TrackedEvent? tracked))
        {
            tracked = TrackedEvent.FromSample(sample);
            _events.Add(sample.Id, tracked);
            return tracked.ToEvent();
        }

        SoloTrainingEventSeverity oldSeverity = tracked.Severity;
        tracked.Update(sample, scenarioElapsedSeconds);

        return sample.Severity > oldSeverity ? tracked.ToEvent() : null;
    }

    private static string MakePairEventId(string ruleName, string callsignA, string callsignB)
    {
        int cmp = string.Compare(callsignA, callsignB, StringComparison.OrdinalIgnoreCase);
        string first = cmp <= 0 ? callsignA : callsignB;
        string second = cmp <= 0 ? callsignB : callsignA;
        string normalizedRule = ruleName.Replace(' ', '_').Replace('/', '_');
        return $"{normalizedRule}_{first}_{second}".ToUpperInvariant();
    }

    private static string MakeAdvisoryProofKey(string recipientCallsign, string targetCallsign) =>
        $"{recipientCallsign.Trim().ToUpperInvariant()}>{targetCallsign.Trim().ToUpperInvariant()}";

    private static string NormalizeCallsign(string callsign) => callsign.Trim().ToUpperInvariant();

    private static string MakeAdvisoryEventId(string ruleName, string recipientCallsign, string targetCallsign)
    {
        string normalizedRule = ruleName.Replace(' ', '_').Replace('/', '_');
        return $"TRAFFIC_ADVISORY_{normalizedRule}_{recipientCallsign}_{targetCallsign}".ToUpperInvariant();
    }

    private static string MakeSafetyAlertEventId(string ruleName, string recipientCallsign, string targetCallsign)
    {
        string normalizedRule = ruleName.Replace(' ', '_').Replace('/', '_');
        return $"SAFETY_ALERT_{normalizedRule}_{recipientCallsign}_{targetCallsign}".ToUpperInvariant();
    }

    private static int ComputeEventLoss(List<SoloTrainingEvent> events, SoloTrainingEventCategory category)
    {
        int loss = 0;
        foreach (SoloTrainingEvent? e in events.Where(e => e.Category == category))
        {
            int baseLoss = e.Severity switch
            {
                SoloTrainingEventSeverity.Safety => 12,
                SoloTrainingEventSeverity.Warning => 6,
                _ => 2,
            };
            int exposureLoss = e.Severity switch
            {
                SoloTrainingEventSeverity.Safety => (int)Math.Min(10, Math.Floor(e.ExposureSeconds / 5.0)),
                SoloTrainingEventSeverity.Warning => (int)Math.Min(5, Math.Floor(e.ExposureSeconds / 10.0)),
                _ => 0,
            };
            loss += baseLoss + exposureLoss;
        }

        return loss;
    }

    /// <summary>The Approaches loss: only approaches judged the student's traffic at establishment (<see cref="JudgeApproaches"/>) count.</summary>
    private int ComputeApproachLoss(ApproachReportData approachReport)
    {
        int loss = 0;
        foreach (ScoredApproach approach in approachReport.Approaches.Where(a => _studentApproaches.Contains(ApproachKey(a.Score))))
        {
            loss += approach.Grade switch
            {
                "F" => 8,
                "D" => 5,
                "C" => 2,
                _ => 0,
            };
        }

        return loss;
    }

    private static int ComputeRecoveryLoss(List<SoloTrainingEvent> events) =>
        events.Count(e => e.Severity == SoloTrainingEventSeverity.Safety && e.IsActive) * 2;

    private static string GradeFor(int score) =>
        score switch
        {
            >= 90 => "A",
            >= 80 => "B",
            >= 70 => "C",
            >= 60 => "D",
            _ => "F",
        };

    private static List<string> BuildCoachingNotes(List<SoloTrainingEvent> events, ApproachReportData approachReport)
    {
        var notes = new List<string>();
        foreach (SoloTrainingEvent? e in events.OrderByDescending(e => e.Severity).ThenByDescending(e => e.ExposureSeconds).Take(4))
        {
            notes.Add(e.Description);
        }

        ScoredApproach? weakApproach = approachReport.Approaches.FirstOrDefault(a => a.Grade is "D" or "F");
        if (weakApproach is not null)
        {
            notes.Add($"{weakApproach.Score.Callsign}: review {weakApproach.Score.ApproachId} setup; the approach graded {weakApproach.Grade}.");
        }

        if (notes.Count == 0)
        {
            notes.Add("No active solo-training scoring issues recorded yet.");
        }

        return notes;
    }

    internal sealed record SeparationRequirement(
        string Name,
        SoloTrainingEventCategory Category,
        string RuleReference,
        double RequiredHorizontalNm,
        double RequiredVerticalFt,
        string CoachingText
    );

    private sealed record SampledSeparation(double LookaheadSeconds, double HorizontalNm, double VerticalFt, SeparationRequirement? Requirement);

    private sealed record SeparationTrainingSample(TrainingEventSample Event, SeparationRequirement Requirement);

    private sealed record WakeAdvisoryCandidate(
        string SourceEventId,
        AircraftState Recipient,
        AircraftState Target,
        string SourceRuleReference,
        string? RunwayId,
        double? ActualHorizontalNm,
        double? ActualVerticalFt
    );

    internal sealed record RunwayEvaluationResult(IReadOnlyList<RunwayEventSample> RunwayEvents, IReadOnlyList<WakeDirectiveContext> WakeContexts);

    internal sealed record RunwayEventSample(TrainingEventSample Sample, WakeDirectiveContext? WakeContext);

    private sealed class WakeAdvisoryProof(string recipientCallsign, double scenarioElapsedSeconds, string? sourceEventId)
    {
        public string RecipientCallsign { get; } = recipientCallsign.Trim().ToUpperInvariant();
        public double ScenarioElapsedSeconds { get; } = scenarioElapsedSeconds;
        public string? SourceEventId { get; private set; } = sourceEventId;

        public bool CanApplyTo(string sourceEventId)
        {
            if (SourceEventId is null)
            {
                SourceEventId = sourceEventId;
                return true;
            }

            return SourceEventId.Equals(sourceEventId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class SafetyAlertProof(string recipientCallsign, string targetCallsign, double scenarioElapsedSeconds)
    {
        public string RecipientCallsign { get; } = recipientCallsign.Trim().ToUpperInvariant();
        public string TargetCallsign { get; } = targetCallsign.Trim().ToUpperInvariant();
        public double ScenarioElapsedSeconds { get; } = scenarioElapsedSeconds;
        public bool UsedForSafetyState { get; set; }
        public bool OveruseRecorded { get; set; }
    }

    private sealed class ImpreciseAdvisoryProof(string recipientCallsign, string targetCallsign, double scenarioElapsedSeconds, string detail)
    {
        public string RecipientCallsign { get; } = recipientCallsign.Trim().ToUpperInvariant();
        public string TargetCallsign { get; } = targetCallsign.Trim().ToUpperInvariant();
        public double ScenarioElapsedSeconds { get; } = scenarioElapsedSeconds;
        public string Detail { get; } = detail;
        public bool NoteRecorded { get; set; }
    }

    internal sealed record TrainingEventSample(
        string Id,
        SoloTrainingEventCategory Category,
        SoloTrainingEventSeverity Severity,
        string Title,
        string Description,
        string RuleReference,
        double ObservedAtSeconds,
        List<string> Callsigns,
        string? RunwayId,
        double? RequiredHorizontalNm,
        double? ActualHorizontalNm,
        double? RequiredVerticalFt,
        double? ActualVerticalFt,
        string? RequiredText,
        string? ActualText
    );

    private sealed class TrackedEvent
    {
        public required string Id { get; init; }
        public required SoloTrainingEventCategory Category { get; init; }
        public SoloTrainingEventSeverity Severity { get; private set; }
        public required string Title { get; set; }
        public required string Description { get; set; }
        public required string RuleReference { get; init; }
        public double StartedAtSeconds { get; init; }
        public double LastObservedAtSeconds { get; set; }
        public bool IsActive { get; set; } = true;
        public required List<string> Callsigns { get; init; }
        public string? RunwayId { get; init; }
        public double? RequiredHorizontalNm { get; set; }
        public double? ActualHorizontalNm { get; set; }
        public double? RequiredVerticalFt { get; set; }
        public double? ActualVerticalFt { get; set; }
        public string? RequiredText { get; set; }
        public string? ActualText { get; set; }

        public static TrackedEvent FromSample(TrainingEventSample sample) =>
            new()
            {
                Id = sample.Id,
                Category = sample.Category,
                Severity = sample.Severity,
                Title = sample.Title,
                Description = sample.Description,
                RuleReference = sample.RuleReference,
                StartedAtSeconds = sample.ObservedAtSeconds,
                LastObservedAtSeconds = sample.ObservedAtSeconds,
                Callsigns = sample.Callsigns,
                RunwayId = sample.RunwayId,
                RequiredHorizontalNm = sample.RequiredHorizontalNm,
                ActualHorizontalNm = sample.ActualHorizontalNm,
                RequiredVerticalFt = sample.RequiredVerticalFt,
                ActualVerticalFt = sample.ActualVerticalFt,
                RequiredText = sample.RequiredText,
                ActualText = sample.ActualText,
            };

        public void Update(TrainingEventSample sample, double scenarioElapsedSeconds)
        {
            Severity = sample.Severity > Severity ? sample.Severity : Severity;
            Title = sample.Title;
            Description = sample.Description;
            LastObservedAtSeconds = scenarioElapsedSeconds;
            IsActive = true;
            RequiredHorizontalNm = sample.RequiredHorizontalNm;
            ActualHorizontalNm = sample.ActualHorizontalNm;
            RequiredVerticalFt = sample.RequiredVerticalFt;
            ActualVerticalFt = sample.ActualVerticalFt;
            RequiredText = sample.RequiredText;
            ActualText = sample.ActualText;
        }

        public SoloTrainingEvent ToEvent() =>
            new(
                Id,
                Category,
                Severity,
                Title,
                Description,
                RuleReference,
                StartedAtSeconds,
                LastObservedAtSeconds,
                Math.Max(0.0, LastObservedAtSeconds - StartedAtSeconds),
                IsActive,
                Callsigns,
                RunwayId,
                RequiredHorizontalNm,
                ActualHorizontalNm,
                RequiredVerticalFt,
                ActualVerticalFt,
                RequiredText,
                ActualText
            );
    }

    internal sealed class SameRunwaySeparationTracker
    {
        private readonly Dictionary<string, AircraftRunwayState> _previousStates = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RunwayOperation> _lastOperationByRunway = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<RunwayOperation> _recentOperations = [];
        private readonly Dictionary<string, ActiveSameRunwayViolation> _activeViolations = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ActiveRunwayUserViolation> _activeRunwayUsers = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Height above the runway (ft) at or above which a low approach crossing the threshold is an altitude-restricted one
        /// (7110.65 3-10-10: "at least 500 feet above the airport"), authorized over taxiing aircraft. The sim has no restricted
        /// low-approach state, so the height at the threshold decides; the runway's elevation stands in for the airport's.
        /// </summary>
        private const double RestrictedLowApproachFloorAglFt = 500.0;

        private const string TakeoffRunwayUserRuleReference = "7110.65 3-9-5 / 3-9-6.a / 3-7-2.g.1; AIM 2-3-5.a.1";
        private const string LandingRunwayUserRuleReference = "7110.65 3-10-3.a / 3-7-2.g.2(a) / 3-9-4.c.1(a); AIM 2-3-5.a.1";
        private const double KtSecondsToFt = GeoMath.FeetPerNm / 3600.0;

        public RunwayEvaluationResult Evaluate(List<AircraftState> aircraft, double scenarioElapsedSeconds, SoloTrainingServiceContext serviceContext)
        {
            var samples = new List<RunwayEventSample>();
            var wakeContexts = new Dictionary<string, WakeDirectiveContext>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, AircraftRunwayState> currentStates = BuildCurrentStates(aircraft);
            var aircraftByCallsign = new Dictionary<string, AircraftState>(StringComparer.OrdinalIgnoreCase);
            foreach (AircraftState ac in aircraft)
            {
                aircraftByCallsign[ac.Callsign] = ac;
            }

            foreach (ActiveRunwayUserViolation violation in _activeRunwayUsers.Values.ToList())
            {
                if (TrySampleRunwayUser(violation, aircraftByCallsign, scenarioElapsedSeconds) is { } sample)
                {
                    samples.Add(new RunwayEventSample(sample, null));
                }
                else
                {
                    _activeRunwayUsers.Remove(violation.Id);
                }
            }

            foreach (ActiveSameRunwayViolation? violation in _activeViolations.Values.ToList())
            {
                if (violation.WakeContext is not null)
                {
                    wakeContexts[violation.WakeContext.SourceEventId] = violation.WakeContext;
                }

                if (TrySampleViolation(violation, currentStates, scenarioElapsedSeconds) is { } sample)
                {
                    if (!IsWakeIntervalSuppressed(violation.WakeContext, serviceContext))
                    {
                        samples.Add(new RunwayEventSample(sample, violation.WakeContext));
                    }
                }
                else
                {
                    _activeViolations.Remove(violation.Id);
                }
            }

            foreach (AircraftRunwayState? state in currentStates.Values.OrderBy(s => s.Callsign, StringComparer.OrdinalIgnoreCase))
            {
                bool firstObservation = !_previousStates.TryGetValue(state.Callsign, out AircraftRunwayState? previous);
                RunwayOperation? operation = DetectOperation(state, previous, firstObservation, scenarioElapsedSeconds);
                // A takeoff or landing under a silently simulated tower is the simulated tower's, not the student's.
                if ((operation is null) || serviceContext.TowerIsSimulatedAt(operation.Runway.AirportId))
                {
                    continue;
                }

                foreach (
                    ActiveSameRunwayViolation violation in CreateRunwaySeparationViolations(
                        operation,
                        currentStates,
                        scenarioElapsedSeconds,
                        firstObservation
                    )
                )
                {
                    _activeViolations[violation.Id] = violation;
                    if (TrySampleViolation(violation, currentStates, scenarioElapsedSeconds) is { } sample)
                    {
                        samples.Add(new RunwayEventSample(sample, null));
                    }
                }

                foreach (ActiveSameRunwayViolation violation in CreateWakeViolations(operation, currentStates, scenarioElapsedSeconds))
                {
                    _activeViolations[violation.Id] = violation;
                    if (violation.WakeContext is not null)
                    {
                        wakeContexts[violation.WakeContext.SourceEventId] = violation.WakeContext;
                    }

                    if (TrySampleViolation(violation, currentStates, scenarioElapsedSeconds) is { } sample)
                    {
                        if (!IsWakeIntervalSuppressed(violation.WakeContext, serviceContext))
                        {
                            samples.Add(new RunwayEventSample(sample, violation.WakeContext));
                        }
                    }
                }

                foreach (
                    ActiveRunwayUserViolation violation in CreateRunwayUserViolations(
                        operation,
                        aircraftByCallsign,
                        scenarioElapsedSeconds,
                        firstObservation,
                        serviceContext
                    )
                )
                {
                    _activeRunwayUsers[violation.Id] = violation;
                    if (TrySampleRunwayUser(violation, aircraftByCallsign, scenarioElapsedSeconds) is { } sample)
                    {
                        samples.Add(new RunwayEventSample(sample, null));
                    }
                }

                _lastOperationByRunway[operation.RunwayKey] = operation;
                _recentOperations.Add(operation);
            }

            _previousStates.Clear();
            foreach (AircraftRunwayState state in currentStates.Values)
            {
                _previousStates[state.Callsign] = state;
            }

            foreach (WakeDirectiveContext context in SamplePotentialWakeContexts(currentStates, scenarioElapsedSeconds))
            {
                wakeContexts[context.SourceEventId] = context;
            }

            return new RunwayEvaluationResult(samples, [.. wakeContexts.Values]);
        }

        public List<WakeDirectiveContext> SampleActiveWakeContexts(List<AircraftState> aircraft, double scenarioElapsedSeconds)
        {
            var contexts = new Dictionary<string, WakeDirectiveContext>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, AircraftRunwayState> currentStates = BuildCurrentStates(aircraft);
            foreach (ActiveSameRunwayViolation violation in _activeViolations.Values)
            {
                if (violation.WakeContext is not null && TrySampleViolation(violation, currentStates, scenarioElapsedSeconds) is not null)
                {
                    contexts[violation.WakeContext.SourceEventId] = violation.WakeContext;
                }
            }

            foreach (WakeDirectiveContext context in SamplePotentialWakeContexts(currentStates, scenarioElapsedSeconds))
            {
                contexts[context.SourceEventId] = context;
            }

            return [.. contexts.Values];
        }

        public void Reset()
        {
            _previousStates.Clear();
            _lastOperationByRunway.Clear();
            _recentOperations.Clear();
            _activeViolations.Clear();
            _activeRunwayUsers.Clear();
        }

        private static bool IsWakeIntervalSuppressed(WakeDirectiveContext? context, SoloTrainingServiceContext serviceContext) =>
            ApplyServiceContext(context, serviceContext) is { } resolved
            && serviceContext.WakeDirectives.FindMatches(resolved).Any(rule => rule.Effects.Contains(WakeDirectiveEffect.SuppressWakeInterval));

        private static Dictionary<string, AircraftRunwayState> BuildCurrentStates(List<AircraftState> aircraft)
        {
            var states = new Dictionary<string, AircraftRunwayState>(StringComparer.OrdinalIgnoreCase);
            foreach (AircraftState ac in aircraft)
            {
                if (TryBuildState(ac) is { } state)
                {
                    states[state.Callsign] = state;
                }
            }

            return states;
        }

        internal static AircraftRunwayState? TryBuildState(AircraftState aircraft)
        {
            RunwayInfo? runway = aircraft.Phases?.AssignedRunway;
            RunwayUseKind? runwayUse = RunwayOccupancy.ClassifyByPhase(aircraft, runway: null);
            if (aircraft.IsShadow)
            {
                (runway, runwayUse) = ResolveShadowRunwayUse(aircraft);
            }

            if (runway is null)
            {
                return null;
            }

            // Two datums, because the separation rules use both. A takeoff roll and every runway
            // intersection are referenced to the pavement threshold — pre-threshold pavement is usable
            // for takeoff in either direction (AIM 2-3-3.h.2), and PrecedingIntersectionFt is measured
            // from it. A landing is referenced to the landing threshold: "3,000 feet down the runway"
            // (7110.65 §3-10-3) counts from where the arrival was allowed to touch down, not from
            // pavement it may never land on.
            double alongPavementFt = AlongPavementFt(aircraft.Position, runway);
            GroundRunway? authoredRunway = aircraft.Ground.Layout?.FindRunway(runway.Designator);
            double displacementFt = LandingThreshold.DisplacementFt(runway, authoredRunway);
            Phase? phase = aircraft.Phases?.EffectivePhase;
            string runwayKey = BuildRunwayKey(runway);
            bool restrictedLowApproach =
                (phase is LowApproachPhase) && !aircraft.IsOnGround && ((aircraft.Altitude - runway.ElevationFt) >= RestrictedLowApproachFloorAglFt);
            // A stop-and-go rolls again on its assigned runway; DepartureRunway still names the runway of its first takeoff.
            RunwayInfo ownRunway = (phase is StopAndGoPhase) ? runway : (aircraft.Phases?.DepartureRunway ?? runway);
            return new AircraftRunwayState(
                ownRunway,
                restrictedLowApproach,
                aircraft.Callsign,
                aircraft.AircraftType,
                aircraft.IsOnGround,
                aircraft.Position,
                phase,
                runwayUse,
                runway,
                runwayKey,
                alongPavementFt,
                displacementFt,
                runway.PavementLengthFt,
                SameRunwaySeparation.ResolveSrsCategory(aircraft),
                RunwayDepartureSeparation.CwtCategoryOf(aircraft.AircraftType)
            );
        }

        /// <summary>
        /// A shadow has no assigned runway: the runway it is geometrically using at its destination or departure airport
        /// stands in, and its use kind replaces the phase in every predicate. Airborne, the observer's latches extend the
        /// window: a just-departed shadow stays a <see cref="RunwayUseKind.Departing"/> on its latched runway through the
        /// §3-9-6 landmarks, and an arrival inside the 6 nm ring is <see cref="RunwayUseKind.OnFinal"/> (a simulated
        /// arrival counts from <see cref="FinalApproachPhase"/>, well outside 2 nm).
        /// </summary>
        private static (RunwayInfo? Runway, RunwayUseKind? Use) ResolveShadowRunwayUse(AircraftState aircraft)
        {
            AirportGroundLayout? layout = aircraft.Ground.Layout;
            IReadOnlyList<RunwayInfo> destinationRunways = RunwayOccupancy.AirportRunways(aircraft.FlightPlan.Destination);
            IReadOnlyList<RunwayInfo> departureRunways = RunwayOccupancy.AirportRunways(aircraft.FlightPlan.Departure);
            RunwayUse? use =
                RunwayOccupancy.ClassifyBest(aircraft, destinationRunways, layout)
                ?? RunwayOccupancy.ClassifyBest(aircraft, departureRunways, layout);
            if (use is not null)
            {
                return (use.Runway, use.Kind);
            }

            if (aircraft.IsOnGround)
            {
                return (null, null);
            }

            if (aircraft.LiveTraffic is { DepartedOnRunway: true } lt && SimulationEngine.LiveTrafficLatchedRunway(lt) is { } departed)
            {
                return (departed, RunwayUseKind.Departing);
            }

            RunwayInfo? final = RunwayOccupancy.ClosestFinal(aircraft, destinationRunways, layout, RunwaySafetyAdvisor.OnFinalAdvisoryNm);
            return final is null ? (null, null) : (final, RunwayUseKind.OnFinal);
        }

        private static RunwayOperation? DetectOperation(
            AircraftRunwayState state,
            AircraftRunwayState? previous,
            bool firstObservation,
            double scenarioElapsedSeconds
        )
        {
            if (firstObservation)
            {
                return TrySeedOperation(state, scenarioElapsedSeconds);
            }

            if (
                (previous is not null)
                && !previous.IsTakeoffRoll
                && state.IsTakeoffRoll
                && string.Equals(previous.RunwayKey, state.RunwayKey, StringComparison.OrdinalIgnoreCase)
            )
            {
                return RunwayOperation.FromState(OperationKind.Departure, state, scenarioElapsedSeconds);
            }

            if (
                (previous is not null)
                && previous.IsArrivalApproach
                && state.IsArrivalOrLanding
                && string.Equals(previous.RunwayKey, state.RunwayKey, StringComparison.OrdinalIgnoreCase)
                && (previous.AlongThresholdFt < 0.0)
                && (state.AlongThresholdFt >= 0.0)
            )
            {
                return RunwayOperation.FromState(OperationKind.Landing, state, scenarioElapsedSeconds);
            }

            return null;
        }

        private static RunwayOperation? TrySeedOperation(AircraftRunwayState state, double scenarioElapsedSeconds)
        {
            // A departure only where an uninterrupted run records one: a takeoff roll, a takeoff or initial climb, or a stop-and-go
            // past its second roll's start. A touch-and-go or low approach records only its threshold crossing, never a departure.
            if (state.IsTakeoffRoll || (state.IsDepartureAfterRollStart && state.Phase is not (TouchAndGoPhase or LowApproachPhase)))
            {
                return RunwayOperation.FromState(OperationKind.Departure, state, scenarioElapsedSeconds);
            }

            if (state.IsLandingAfterThreshold)
            {
                return RunwayOperation.FromState(OperationKind.Landing, state, scenarioElapsedSeconds);
            }

            return null;
        }

        private List<ActiveSameRunwayViolation> CreateRunwaySeparationViolations(
            RunwayOperation operation,
            Dictionary<string, AircraftRunwayState> states,
            double scenarioElapsedSeconds,
            bool firstObservation
        )
        {
            var violations = new List<ActiveSameRunwayViolation>();
            if (firstObservation)
            {
                return violations;
            }

            // A stop-and-go's second roll follows its own landing on the same runway: never a pair with itself.
            if (
                _lastOperationByRunway.TryGetValue(operation.RunwayKey, out RunwayOperation? sameRunwayPreceding)
                && !string.Equals(sameRunwayPreceding.Callsign, operation.Callsign, StringComparison.OrdinalIgnoreCase)
            )
            {
                var relation = RunwayRelation.SameActive();
                if (TryCreateViolation(sameRunwayPreceding, operation, states, scenarioElapsedSeconds, relation) is { } violation)
                {
                    violations.Add(violation);
                }
            }

            foreach (RunwayOperation? preceding in _recentOperations.AsEnumerable().Reverse())
            {
                if (string.Equals(preceding.Callsign, operation.Callsign, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(preceding.RunwayKey, operation.RunwayKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (RunwayDepartureSeparation.TryResolveRunwayRelation(preceding.Runway, operation.Runway) is not { } relation)
                {
                    continue;
                }

                if (relation.Kind == RunwayRelationKind.SameActive)
                {
                    continue;
                }

                if (TryCreateViolation(preceding, operation, states, scenarioElapsedSeconds, relation) is { } violation)
                {
                    violations.Add(violation);
                }
            }

            return violations;
        }

        /// <summary>
        /// 7110.65 3-9-5 / 3-9-6.a / 3-7-2.g.1 for a takeoff, 3-10-3.a / 3-7-2.g.2(a) / 3-9-4.c.1(a) for a landing (AIM 2-3-5.a.1):
        /// at <paramref name="operation"/>'s trigger, every other aircraft using its runway (<see cref="ScoredRunwayUse"/>) ahead of
        /// it (<see cref="IsAheadOfOperation"/>) that the pair rules do not already judge (<see cref="IsJudgedByThePairRules"/>) is a
        /// finding, unless an exemption applies (<see cref="ScoresAtTheTrigger"/>): under an altitude-restricted low approach only
        /// an aircraft lined up, holding in position, rejecting a takeoff or (without full safety logic) lining up scores; a crossing
        /// or a fouler beyond a LAHSO arrival's hold-short point does not; nor does a crossing the departure's roll will find clear.
        /// Judged at the trigger second only, never on a first observation.
        /// </summary>
        private List<ActiveRunwayUserViolation> CreateRunwayUserViolations(
            RunwayOperation operation,
            Dictionary<string, AircraftState> aircraftByCallsign,
            double scenarioElapsedSeconds,
            bool firstObservation,
            SoloTrainingServiceContext serviceContext
        )
        {
            var violations = new List<ActiveRunwayUserViolation>();
            if (firstObservation || !aircraftByCallsign.TryGetValue(operation.Callsign, out AircraftState? operationAircraft))
            {
                return violations;
            }

            RunwayInfo runway = RuleRunway(operation);
            var judgement = new RunwayUserJudgement(
                operation,
                operationAircraft,
                runway,
                operationAircraft.Ground.Layout,
                AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive(
                    serviceContext.ArtccConfig,
                    serviceContext.AsdexSafetyLogicConfigs,
                    runway.AirportId
                )
            );
            foreach (AircraftState other in aircraftByCallsign.Values.OrderBy(a => a.Callsign, StringComparer.OrdinalIgnoreCase))
            {
                if (IsJudgedByThePairRules(other, operation, aircraftByCallsign) || !ScoresAtTheTrigger(other, judgement))
                {
                    continue;
                }

                string id = string.Join(
                        '_',
                        "RWYUSER",
                        BuildRunwayKey(runway).Replace('/', '_'),
                        other.Callsign,
                        operation.Callsign,
                        $"{scenarioElapsedSeconds:F0}"
                    )
                    .ToUpperInvariant();
                violations.Add(new ActiveRunwayUserViolation(id, operation, other.Callsign, runway, judgement.Layout));
            }

            return violations;
        }

        /// <summary>
        /// <paramref name="other"/> uses the runway (<see cref="ScoredRunwayUse"/>) ahead of the operation
        /// (<see cref="IsAheadOfOperation"/>) and no exemption applies: under an altitude-restricted low approach only an aircraft
        /// lined up, holding in position, rejecting a takeoff or (without full safety logic) lining up scores
        /// (<see cref="ScoresUnderRestrictedLowApproach"/>);
        /// a crossing or a fouler beyond a LAHSO arrival's hold-short point does not (<see cref="IsBeyondLahsoHoldShort"/>); nor
        /// does a crossing a departure's roll will find clear (<see cref="IsCrossingClearBeforeTheRoll"/>).
        /// </summary>
        private static bool ScoresAtTheTrigger(AircraftState other, RunwayUserJudgement judgement)
        {
            if (
                (ScoredRunwayUse(other, judgement.Runway, judgement.Layout) is not { } kind)
                || !IsAheadOfOperation(other, kind, judgement)
                || (judgement.Operation.IsRestrictedLowApproach && !ScoresUnderRestrictedLowApproach(other, judgement.FullSafetyLogic))
                || IsBeyondLahsoHoldShort(other, kind, judgement)
            )
            {
                return false;
            }

            return (judgement.Operation.Kind != OperationKind.Departure)
                || !IsCrossingClearBeforeTheRoll(other, kind, judgement.Runway, judgement.Layout, judgement.OperationAircraft);
        }

        /// <summary>
        /// 7110.65 3-10-10 and NOTE 2: an altitude-restricted low approach is authorized over preceding landing and taxiing
        /// aircraft, "except over an aircraft holding in position or a departing aircraft". Lined up and waiting, holding in
        /// position, or rejecting a takeoff still scores everywhere; lining up ("taxiing to LUAW") only at an airport without full
        /// safety logic (3-9-4.c.1(a); 3-9-4.c.2(a) permits it with full core alert).
        /// </summary>
        private static bool ScoresUnderRestrictedLowApproach(AircraftState other, bool fullSafetyLogic) =>
            other.Phases?.CurrentPhase switch
            {
                LineUpPhase => !fullSafetyLogic,
                LinedUpAndWaitingPhase or HoldingInPositionPhase or RejectedTakeoffPhase => true,
                _ => false,
            };

        /// <summary>
        /// 7110.65 3-7-2.g.3: with the arrival cleared to land and hold short (<see cref="PhaseList.LahsoHoldShort"/>, measured from
        /// the landing threshold), an aircraft may cross the runway beyond its hold-short point, and a fouler held past a bar there
        /// occupies less of it. An earlier LAHSO arrival holding short there (<see cref="RunwayHoldingPhase"/>, a crossing by
        /// position) is a landed aircraft (3-10-3.a.1), not a crossing, and is not exempt; nor is any other user on the surface.
        /// </summary>
        private static bool IsBeyondLahsoHoldShort(AircraftState other, RunwayUseKind kind, RunwayUserJudgement judgement)
        {
            if (
                (judgement.Operation.Kind != OperationKind.Landing)
                || (kind is not (RunwayUseKind.Crossing or RunwayUseKind.Fouling))
                || (other.Phases?.CurrentPhase is RunwayHoldingPhase)
                || (judgement.OperationAircraft.Phases?.LahsoHoldShort is not { } lahso)
            )
            {
                return false;
            }

            double fromLandingThresholdFt = AlongPavementFt(other.Position, judgement.Runway) - LandingThresholdFt(judgement);
            return fromLandingThresholdFt > (lahso.DistFromThresholdNm * GeoMath.FeetPerNm);
        }

        /// <summary>
        /// The runway the runway-user rule judges: a departure's own as recorded at the trigger (<see cref="PhaseList.DepartureRunway"/>,
        /// else its assigned one; the assigned one for a stop-and-go's second roll), else the operation's.
        /// </summary>
        private static RunwayInfo RuleRunway(RunwayOperation operation) =>
            (operation.Kind == OperationKind.Departure) ? operation.OwnRunway : operation.Runway;

        /// <summary>
        /// The aircraft itself, or one whose operation the pair rules judge against this one: the runway's last operation
        /// (<see cref="CreateRunwaySeparationViolations"/>'s same-runway pair), or a recorded operation on a related, not the same,
        /// runway (its related-runway pairs) — each only while it is still that aircraft's latest operation and still under way
        /// (<see cref="IsUnderWayForThePairRules"/>). An older operation on the same runway is judged by no pair rule, so its
        /// aircraft is an ordinary runway user.
        /// </summary>
        private bool IsJudgedByThePairRules(AircraftState other, RunwayOperation operation, Dictionary<string, AircraftState> aircraftByCallsign)
        {
            if (string.Equals(other.Callsign, operation.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (
                _lastOperationByRunway.TryGetValue(operation.RunwayKey, out RunwayOperation? last)
                && string.Equals(last.Callsign, other.Callsign, StringComparison.OrdinalIgnoreCase)
                && IsLatestOperation(last)
                && IsUnderWayForThePairRules(last, other)
            )
            {
                return true;
            }

            return _recentOperations.Any(recent =>
                string.Equals(recent.Callsign, other.Callsign, StringComparison.OrdinalIgnoreCase)
                && (
                    RunwayDepartureSeparation.TryResolveRunwayRelation(recent.Runway, operation.Runway) is { Kind: not RunwayRelationKind.SameActive }
                )
                && IsLatestOperation(recent)
                && aircraftByCallsign.TryGetValue(recent.Callsign, out AircraftState? recentAircraft)
                && IsUnderWayForThePairRules(recent, recentAircraft)
            );
        }

        /// <summary>The operation is the last one recorded for its aircraft; an earlier one has ended.</summary>
        private bool IsLatestOperation(RunwayOperation operation) =>
            ReferenceEquals(
                _recentOperations.LastOrDefault(o => string.Equals(o.Callsign, operation.Callsign, StringComparison.OrdinalIgnoreCase)),
                operation
            );

        /// <summary>
        /// The pair rules still judge this operation's aircraft: a departure still on the ground (they judge it, a rejected takeoff
        /// included, until it is airborne or past the runway end), or a landing still in the landing family
        /// (<see cref="SameRunwaySeparation.IsLandingFamilyOccupant"/>, the test the pair rules' "clear of the runway" uses).
        /// </summary>
        private static bool IsUnderWayForThePairRules(RunwayOperation operation, AircraftState aircraft) =>
            (operation.Kind == OperationKind.Departure) ? aircraft.IsOnGround : IsLandingFamily(aircraft, operation.Runway);

        /// <summary>
        /// The operation has not ended: a departure until it is airborne or rejects its takeoff, a landing until it has exited or
        /// slowed below its taxi speed. A landing still airborne is under way until it passes the runway end (a low approach, or a
        /// touch-and-go once it lifts off).
        /// </summary>
        private static bool IsOperationUnderWay(RunwayOperation operation, AircraftState aircraft)
        {
            RunwayInfo runway = RuleRunway(operation);
            if (operation.Kind == OperationKind.Departure)
            {
                return IsDepartureRollUnderWay(aircraft, runway);
            }

            if (!aircraft.IsOnGround)
            {
                return AlongPavementFt(aircraft.Position, runway) < runway.PavementLengthFt;
            }

            double taxiKts = CategoryPerformance.TaxiSpeed(AircraftCategorization.Categorize(aircraft.AircraftType));
            return IsLandingFamily(aircraft, runway) && (aircraft.GroundSpeed >= taxiKts);
        }

        /// <summary>
        /// On the ground on its takeoff roll on <paramref name="runway"/>: <see cref="RunwayUseKind.Departing"/> there (a
        /// <see cref="TakeoffPhase"/> of that runway, or a live-traffic roll), or a stop-and-go's second roll. A rejected takeoff
        /// (<see cref="RejectedTakeoffPhase"/>, then a hold in position) is no longer on its roll.
        /// </summary>
        private static bool IsDepartureRollUnderWay(AircraftState aircraft, RunwayInfo runway) =>
            aircraft.IsOnGround
            && (
                (RunwayOccupancy.Classify(aircraft, runway, aircraft.Ground.Layout)?.Kind == RunwayUseKind.Departing)
                || (aircraft.Phases?.CurrentPhase is StopAndGoPhase { IsTakeoffRoll: true })
            );

        /// <summary>
        /// The landing family by phase, or for a phase-less (live-traffic) aircraft still on the pavement: landing, on the runway's
        /// surface or turning off at an exit (<see cref="RunwayUseKind.Crossing"/>), as the pair rules' "clear of the runway" reads it.
        /// </summary>
        private static bool IsLandingFamily(AircraftState aircraft, RunwayInfo runway) =>
            aircraft.Phases?.CurrentPhase is { } phase
                ? SameRunwaySeparation.IsLandingFamilyOccupant(phase, runwayUse: null)
                : RunwayOccupancy.Classify(aircraft, runway, aircraft.Ground.Layout)?.Kind
                    is RunwayUseKind.Landing
                        or RunwayUseKind.OnSurface
                        or RunwayUseKind.Crossing;

        /// <summary>
        /// How <paramref name="other"/> uses <paramref name="runway"/> in a way the runway-user rule scores: on its surface, crossing
        /// it (a LAHSO hold on its pavement is one) or past its hold line (<see cref="RunwayOccupancy.Classify"/> against the
        /// operation aircraft's layout). A line-up counts as on the surface only once its main gear is over the strict pavement
        /// (as ground priority ranks it); before that it scores as past the hold line once any part of it is past the marking,
        /// moving or stopped ("taxiing to LUAW", 3-9-4.c.1(a); <see cref="RunwayOccupancy.AnyPartPastTheHoldLine"/>).
        /// </summary>
        private static RunwayUseKind? ScoredRunwayUse(AircraftState other, RunwayInfo runway, AirportGroundLayout? layout)
        {
            if (
                (other.Phases?.CurrentPhase is LineUpPhase)
                && (RunwayOccupancy.ClassifyByPhase(other, runway) == RunwayUseKind.OnSurface)
                && !RunwayOccupancy.IsOverStrictPavement(other.Position, runway)
            )
            {
                bool pastTheMarking =
                    (layout is not null)
                    && RunwayOccupancy.IsLayoutOf(layout, runway)
                    && RunwayOccupancy.AnyPartPastTheHoldLine(other, runway, layout);
                return pastTheMarking ? RunwayUseKind.Fouling : null;
            }

            return
                (RunwayOccupancy.Classify(other, runway, layout)?.Kind is { } kind)
                && (kind is RunwayUseKind.OnSurface or RunwayUseKind.Crossing or RunwayUseKind.Fouling)
                ? kind
                : null;
        }

        /// <summary>
        /// Ahead of the operation along its runway: past a departure's start point, or past a landing's landing threshold, the
        /// first point it may touch down on. Behind the landing threshold, an aircraft lining up onto this runway (on it or past
        /// its hold line), or lined up and waiting or holding in position on the runway, still scores at an airport without full safety
        /// logic (3-9-4.c.1(a) forbids the landing clearance with it anywhere on the runway;
        /// <see cref="AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive"/>, no ARTCC config being no evidence of one). Any other user
        /// behind the operation is not in its way.
        /// </summary>
        private static bool IsAheadOfOperation(AircraftState other, RunwayUseKind kind, RunwayUserJudgement judgement)
        {
            double otherFt = AlongPavementFt(other.Position, judgement.Runway);
            if (judgement.Operation.Kind == OperationKind.Departure)
            {
                return otherFt > AlongPavementFt(judgement.OperationAircraft.Position, judgement.Runway);
            }

            if (otherFt >= LandingThresholdFt(judgement))
            {
                return true;
            }

            Phase? phase = other.Phases?.CurrentPhase;
            bool liningUpOntoThisRunway =
                (phase is LineUpPhase) && (RunwayOccupancy.ClassifyByPhase(other, judgement.Runway) == RunwayUseKind.OnSurface);
            return !judgement.FullSafetyLogic
                && (liningUpOntoThisRunway || ((kind == RunwayUseKind.OnSurface) && (phase is LinedUpAndWaitingPhase or HoldingInPositionPhase)));
        }

        /// <summary>
        /// The landing threshold's distance from the pavement threshold, from the operation aircraft's layout when it is the
        /// runway's own airport's (<see cref="LandingThreshold.DisplacementFt(RunwayInfo, AirportGroundLayout?)"/>).
        /// </summary>
        private static double LandingThresholdFt(RunwayUserJudgement judgement) =>
            LandingThreshold.DisplacementFt(judgement.Runway, judgement.Layout);

        /// <summary>
        /// A crossing under way on the pavement (<see cref="OccupiedRunwayGoAround.CrossingFarBar"/>) that the go-around's
        /// projection (<see cref="OccupiedRunwayGoAround.SecondsToCrossingClear"/>) has clear of the runway before the departure's
        /// roll reaches its along-track position (<see cref="SecondsForRollToReach"/>). An owner-ruled training convention: 3-9-5
        /// judges at roll start, and 3-7-2.g.1 keeps a crosser off until the departure has passed it.
        /// </summary>
        private static bool IsCrossingClearBeforeTheRoll(
            AircraftState other,
            RunwayUseKind kind,
            RunwayInfo runway,
            AirportGroundLayout? layout,
            AircraftState departure
        )
        {
            if ((layout is null) || (OccupiedRunwayGoAround.CrossingFarBar(other, kind, runway, layout) is not { } farBar))
            {
                return false;
            }

            double clearSeconds = OccupiedRunwayGoAround.SecondsToCrossingClear(other, runway, layout, farBar);
            return clearSeconds <= SecondsForRollToReach(departure, runway, AlongPavementFt(other.Position, runway));
        }

        /// <summary>
        /// Seconds the departure's roll takes from where it is to <paramref name="alongFt"/>: its takeoff ramp
        /// (<see cref="GroundRollProfile"/>, or the measured acceleration of a live-traffic aircraft) from its roll clock.
        /// </summary>
        private static double SecondsForRollToReach(AircraftState departure, RunwayInfo runway, double alongFt)
        {
            double distanceFt = Math.Max(0.0, alongFt - AlongPavementFt(departure.Position, runway));
            GroundRollProfile profile = RunwayOccupancy.GroundAccelerationKtPerSec(departure) is { } measured
                ? GroundRollProfile.Constant(measured)
                : GroundRollProfile.For(departure.AircraftType, AircraftCategorization.Categorize(departure.AircraftType));
            return profile.TimeToCoverKtSeconds(GroundRollProfile.RollClockSeconds(departure, profile), distanceFt / KtSecondsToFt);
        }

        /// <summary>Along-track distance (ft) of <paramref name="position"/> from <paramref name="runway"/>'s pavement threshold.</summary>
        private static double AlongPavementFt(LatLon position, RunwayInfo runway) =>
            GeoMath.AlongTrackDistanceNm(position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading)
            * GeoMath.FeetPerNm;

        /// <summary>
        /// The runway user's use in the instructor's words: the go-around's (<see cref="OccupiedRunwayGoAround.DescribeUse"/>), but
        /// a LAHSO hold (<see cref="RunwayHoldingPhase"/>, a Crossing by position) is holding short on the runway.
        /// </summary>
        private static string DescribeRunwayUser(AircraftState user, RunwayUseKind kind) =>
            (user.Phases?.CurrentPhase is RunwayHoldingPhase) ? "holding short on the runway" : OccupiedRunwayGoAround.DescribeUse(kind);

        /// <summary>
        /// The runway-user finding while it holds: null (satisfied) once the operation has ended (<see cref="IsOperationUnderWay"/>)
        /// or the other aircraft no longer uses the runway (<see cref="ScoredRunwayUse"/>).
        /// </summary>
        private static TrainingEventSample? TrySampleRunwayUser(
            ActiveRunwayUserViolation violation,
            Dictionary<string, AircraftState> aircraftByCallsign,
            double scenarioElapsedSeconds
        )
        {
            if (
                !aircraftByCallsign.TryGetValue(violation.Operation.Callsign, out AircraftState? operationAircraft)
                || !IsOperationUnderWay(violation.Operation, operationAircraft)
                || !aircraftByCallsign.TryGetValue(violation.UserCallsign, out AircraftState? user)
                || (ScoredRunwayUse(user, violation.Runway, violation.Layout) is not { } kind)
            )
            {
                return null;
            }

            bool departure = violation.Operation.Kind == OperationKind.Departure;
            string runwayText = RunwayIdentifier.ToDisplayDesignator(violation.Runway.Designator);
            string use = DescribeRunwayUser(user, kind);
            string operationText = departure ? "began its takeoff roll on" : "crossed the threshold of";
            return new TrainingEventSample(
                violation.Id,
                SoloTrainingEventCategory.RunwayWake,
                SoloTrainingEventSeverity.Safety,
                departure ? "Runway not clear for takeoff" : "Runway not clear for landing",
                $"{violation.Operation.Callsign} {operationText} runway {runwayText} with {violation.UserCallsign} {use}.",
                departure ? TakeoffRunwayUserRuleReference : LandingRunwayUserRuleReference,
                scenarioElapsedSeconds,
                [violation.UserCallsign, violation.Operation.Callsign],
                violation.Runway.Designator,
                null,
                null,
                null,
                null,
                "Runway clear of other aircraft.",
                $"{violation.UserCallsign} {use}"
            );
        }

        private static ActiveSameRunwayViolation? TryCreateViolation(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            Dictionary<string, AircraftRunwayState> states,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            if (
                !states.TryGetValue(preceding.Callsign, out AircraftRunwayState? precedingState)
                || !states.TryGetValue(succeeding.Callsign, out AircraftRunwayState? succeedingState)
            )
            {
                return null;
            }

            // 3-10-3.a ("unless authorized in paragraph 3-10-10") and 3-10-10 NOTE 2: an altitude-restricted low approach is
            // authorized over a preceding landing aircraft on the same runway. Over a departing one it is not, so
            // arrival-behind-departure still applies; nor does 3-10-4 (intersecting runways) defer to 3-10-10. A Landing operation
            // that is now an option counted as departing (SameRunwaySeparation.IsOptionCountedAsDeparting: a touch-and-go, or a
            // stop-and-go from its complete stop) is a departing aircraft too, and falls to the arrival-behind-departure rule.
            if (
                succeeding.IsRestrictedLowApproach
                && (preceding.Kind == OperationKind.Landing)
                && (relation.Kind == RunwayRelationKind.SameActive)
                && !SameRunwaySeparation.IsOptionCountedAsDeparting(precedingState.Phase)
            )
            {
                return null;
            }

            if (relation.Kind == RunwayRelationKind.OppositeDirectionSamePavement)
            {
                return TryCreateOppositeDirectionViolation(preceding, succeeding, precedingState, scenarioElapsedSeconds, relation);
            }

            if (relation.Kind == RunwayRelationKind.Intersecting)
            {
                return TryCreateIntersectingRunwayViolation(preceding, succeeding, precedingState, scenarioElapsedSeconds, relation);
            }

            if (relation.Kind == RunwayRelationKind.ProjectedConverging)
            {
                return TryCreateConvergingRunwayViolation(preceding, succeeding, precedingState, scenarioElapsedSeconds, relation);
            }

            return (succeeding.Kind, preceding.Kind) switch
            {
                (OperationKind.Departure, OperationKind.Departure) => TryCreateDepartureBehindDeparture(
                    preceding,
                    succeeding,
                    precedingState,
                    succeedingState,
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Departure, OperationKind.Landing) => TryCreateDepartureBehindLanding(
                    preceding,
                    succeeding,
                    precedingState,
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Landing, OperationKind.Departure) => TryCreateArrivalBehindDeparture(
                    preceding,
                    succeeding,
                    precedingState,
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Landing, OperationKind.Landing) => TryCreateArrivalBehindLanding(
                    preceding,
                    succeeding,
                    precedingState,
                    scenarioElapsedSeconds,
                    relation
                ),
                _ => null,
            };
        }

        private List<ActiveSameRunwayViolation> CreateWakeViolations(
            RunwayOperation operation,
            Dictionary<string, AircraftRunwayState> states,
            double scenarioElapsedSeconds
        )
        {
            return operation.Kind switch
            {
                OperationKind.Departure => CreateDepartureWakeViolations(operation, states, scenarioElapsedSeconds),
                OperationKind.Landing =>
                [
                    .. CreateApproachWakeViolations(operation, states, scenarioElapsedSeconds),
                    .. CreateArrivalCrossingWakeViolations(operation, states, scenarioElapsedSeconds),
                ],
                _ => [],
            };
        }

        private List<ActiveSameRunwayViolation> CreateDepartureWakeViolations(
            RunwayOperation succeeding,
            Dictionary<string, AircraftRunwayState> states,
            double scenarioElapsedSeconds
        )
        {
            var violations = new List<ActiveSameRunwayViolation>();
            if (!states.TryGetValue(succeeding.Callsign, out AircraftRunwayState? succeedingState))
            {
                return violations;
            }

            foreach (RunwayOperation? preceding in _recentOperations.Where(o => o.Kind is OperationKind.Departure or OperationKind.Landing))
            {
                if (string.Equals(preceding.Callsign, succeeding.Callsign, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!states.TryGetValue(preceding.Callsign, out AircraftRunwayState? precedingState))
                {
                    continue;
                }

                RunwayRelation relation =
                    RunwayDepartureSeparation.TryResolveRunwayRelation(preceding.Runway, succeeding.Runway) ?? RunwayRelation.SameActive();
                if (TryResolveDepartureWakeRequirement(preceding, succeeding, succeedingState, relation) is not { } requirement)
                {
                    continue;
                }

                double elapsedSeconds = Math.Max(0.0, scenarioElapsedSeconds - preceding.TriggeredAtSeconds);
                double? cwtDistanceNm =
                    relation.Kind == RunwayRelationKind.SameActive
                        ? RequiredDirectlyBehindWakeNm(preceding.CwtCategory, succeeding.CwtCategory)
                        : null;
                bool timeSatisfied = elapsedSeconds >= requirement.RequiredSeconds;
                bool distanceSatisfied = cwtDistanceNm.HasValue && (DistanceBetween(precedingState, succeedingState) >= cwtDistanceNm.Value);
                if (timeSatisfied || distanceSatisfied)
                {
                    continue;
                }

                string requiredText = FormatDepartureWakeRequired(requirement, cwtDistanceNm);
                violations.Add(
                    BuildWakeViolation(
                        preceding,
                        succeeding,
                        SameRunwayRule.DepartureWakeInterval,
                        "Departure wake interval",
                        requirement.RuleReference,
                        requiredText,
                        requirement.RequiredSeconds,
                        cwtDistanceNm,
                        scenarioElapsedSeconds,
                        relation
                    )
                );
            }

            return violations;
        }

        private static List<ActiveSameRunwayViolation> CreateApproachWakeViolations(
            RunwayOperation preceding,
            Dictionary<string, AircraftRunwayState> states,
            double scenarioElapsedSeconds
        )
        {
            var violations = new List<ActiveSameRunwayViolation>();
            if (!states.TryGetValue(preceding.Callsign, out AircraftRunwayState? precedingState))
            {
                return violations;
            }

            foreach (AircraftRunwayState succeedingState in states.Values)
            {
                if (string.Equals(preceding.Callsign, succeedingState.Callsign, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!succeedingState.IsArrivalApproach || !RunwaysShareApproachWake(preceding.Runway, succeedingState.Runway))
                {
                    continue;
                }

                if (succeedingState.AlongThresholdFt >= precedingState.AlongThresholdFt)
                {
                    continue;
                }

                double? requiredNm = RequiredApproachWakeNm(preceding.CwtCategory, succeedingState.CwtCategory);
                if (!requiredNm.HasValue)
                {
                    continue;
                }

                double actualNm = DistanceBetween(precedingState, succeedingState);
                if (actualNm >= requiredNm.Value)
                {
                    continue;
                }

                var succeeding = RunwayOperation.FromState(OperationKind.Landing, succeedingState, scenarioElapsedSeconds);
                string relationText = RunwayDepartureSeparation.IsSameRunway(preceding.Runway, succeedingState.Runway)
                    ? "same runway"
                    : "parallel runways less than 2,500 ft";
                violations.Add(
                    BuildWakeViolation(
                        preceding,
                        succeeding,
                        SameRunwayRule.ApproachWakeSpacing,
                        "Approach wake spacing",
                        "7110.65 §5-5-4(h)",
                        $"{relationText}: {requiredNm.Value:N0} NM CWT spacing by Table 5-5-2.",
                        null,
                        requiredNm,
                        scenarioElapsedSeconds,
                        RunwayRelation.SameActive()
                    )
                );
            }

            return violations;
        }

        private List<ActiveSameRunwayViolation> CreateArrivalCrossingWakeViolations(
            RunwayOperation succeeding,
            Dictionary<string, AircraftRunwayState> states,
            double scenarioElapsedSeconds
        )
        {
            var violations = new List<ActiveSameRunwayViolation>();
            if (!states.ContainsKey(succeeding.Callsign))
            {
                return violations;
            }

            foreach (RunwayOperation? preceding in _recentOperations.Where(o => o.Kind == OperationKind.Departure))
            {
                if (!states.ContainsKey(preceding.Callsign))
                {
                    continue;
                }

                if (
                    RunwayDepartureSeparation.TryResolveRunwayRelation(preceding.Runway, succeeding.Runway) is not { } relation
                    || !IsProjectedOrPhysicalIntersection(relation)
                )
                {
                    continue;
                }

                if (
                    TryResolveProjectedFlightPathWakeRequirement(preceding, succeeding, relation, arrivalBehindDeparture: true) is not { } requirement
                )
                {
                    continue;
                }

                double elapsedSeconds = Math.Max(0.0, scenarioElapsedSeconds - preceding.TriggeredAtSeconds);
                if (elapsedSeconds >= requirement.RequiredSeconds)
                {
                    continue;
                }

                violations.Add(
                    BuildWakeViolation(
                        preceding,
                        succeeding,
                        SameRunwayRule.DepartureWakeInterval,
                        "Arrival wake interval",
                        requirement.RuleReference,
                        FormatDepartureWakeRequired(requirement, cwtDistanceNm: null),
                        requirement.RequiredSeconds,
                        requiredDistanceNm: null,
                        scenarioElapsedSeconds,
                        relation
                    )
                );
            }

            return violations;
        }

        private List<WakeDirectiveContext> SamplePotentialWakeContexts(Dictionary<string, AircraftRunwayState> states, double scenarioElapsedSeconds)
        {
            var contexts = new Dictionary<string, WakeDirectiveContext>(StringComparer.OrdinalIgnoreCase);
            foreach (RunwayOperation? succeeding in _recentOperations.Where(o => o.Kind == OperationKind.Departure))
            {
                if (!states.TryGetValue(succeeding.Callsign, out AircraftRunwayState? succeedingState))
                {
                    continue;
                }

                foreach (RunwayOperation? preceding in _recentOperations.Where(o => o.Kind is OperationKind.Departure or OperationKind.Landing))
                {
                    if (
                        string.Equals(preceding.Callsign, succeeding.Callsign, StringComparison.OrdinalIgnoreCase)
                        || (preceding.TriggeredAtSeconds > succeeding.TriggeredAtSeconds)
                        || !states.TryGetValue(preceding.Callsign, out AircraftRunwayState? precedingState)
                    )
                    {
                        continue;
                    }

                    RunwayRelation relation =
                        RunwayDepartureSeparation.TryResolveRunwayRelation(preceding.Runway, succeeding.Runway) ?? RunwayRelation.SameActive();
                    if (TryResolveDepartureWakeRequirement(preceding, succeeding, succeedingState, relation) is not { } requirement)
                    {
                        continue;
                    }

                    string id = MakeRunwayEventId(preceding, succeeding, requirement.RuleReference, relation, succeeding.TriggeredAtSeconds);
                    contexts[id] = BuildWakeDirectiveContext(id, preceding, succeeding, requirement.RuleReference, relation);
                }
            }

            foreach (RunwayOperation? preceding in _recentOperations.Where(o => o.Kind == OperationKind.Landing))
            {
                if (!states.TryGetValue(preceding.Callsign, out AircraftRunwayState? precedingState))
                {
                    continue;
                }

                foreach (AircraftRunwayState succeedingState in states.Values)
                {
                    if (
                        string.Equals(preceding.Callsign, succeedingState.Callsign, StringComparison.OrdinalIgnoreCase)
                        || !succeedingState.IsArrivalApproach
                        || !RunwaysShareApproachWake(preceding.Runway, succeedingState.Runway)
                    )
                    {
                        continue;
                    }

                    if (RequiredApproachWakeNm(preceding.CwtCategory, succeedingState.CwtCategory) is null)
                    {
                        continue;
                    }

                    var succeeding = RunwayOperation.FromState(OperationKind.Landing, succeedingState, scenarioElapsedSeconds);
                    string ruleReference = "7110.65 §5-5-4(h)";
                    // Anchor the Id on the preceding landing's stable trigger time, not the current tick.
                    // succeeding is fabricated fresh each tick from a live approach state, so its
                    // TriggeredAtSeconds is scenarioElapsedSeconds; using it (as the sibling departure/
                    // arrival-crossing blocks use their detected succeeding op's trigger time) would churn the
                    // Id every whole second, flickering the wake-advisory finding and defeating proof clearing.
                    string id = MakeRunwayEventId(preceding, succeeding, ruleReference, RunwayRelation.SameActive(), preceding.TriggeredAtSeconds);
                    contexts[id] = BuildWakeDirectiveContext(id, preceding, succeeding, ruleReference, RunwayRelation.SameActive());
                }
            }

            foreach (RunwayOperation? succeeding in _recentOperations.Where(o => o.Kind == OperationKind.Landing))
            {
                if (!states.ContainsKey(succeeding.Callsign))
                {
                    continue;
                }

                foreach (RunwayOperation? preceding in _recentOperations.Where(o => o.Kind == OperationKind.Departure))
                {
                    if (
                        string.Equals(preceding.Callsign, succeeding.Callsign, StringComparison.OrdinalIgnoreCase)
                        || (preceding.TriggeredAtSeconds > succeeding.TriggeredAtSeconds)
                    )
                    {
                        continue;
                    }

                    if (
                        RunwayDepartureSeparation.TryResolveRunwayRelation(preceding.Runway, succeeding.Runway) is not { } relation
                        || !IsProjectedOrPhysicalIntersection(relation)
                        || TryResolveProjectedFlightPathWakeRequirement(preceding, succeeding, relation, arrivalBehindDeparture: true)
                            is not { } requirement
                    )
                    {
                        continue;
                    }

                    string id = MakeRunwayEventId(preceding, succeeding, requirement.RuleReference, relation, succeeding.TriggeredAtSeconds);
                    contexts[id] = BuildWakeDirectiveContext(id, preceding, succeeding, requirement.RuleReference, relation);
                }
            }

            return [.. contexts.Values];
        }

        private static ActiveSameRunwayViolation? TryCreateDepartureBehindDeparture(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            AircraftRunwayState precedingState,
            AircraftRunwayState succeedingState,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            double requiredFt = SameRunwaySeparation.RequiredDepartureBehindDepartureFt(preceding.SrsCategory, succeeding.SrsCategory);
            if (
                SameRunwaySeparation.DepartureBehindDepartureSatisfied(
                    HasCrossedRunwayEnd(precedingState),
                    !precedingState.IsOnGround,
                    precedingState.AlongThresholdFt - succeedingState.AlongThresholdFt,
                    preceding.SrsCategory,
                    succeeding.SrsCategory
                )
            )
            {
                return null;
            }

            return BuildViolation(
                preceding,
                succeeding,
                "Departure behind departure same-runway separation",
                "7110.65 §3-9-6(a)",
                $"Preceding departure crossed DER/runway end or airborne with {requiredFt:N0} ft spacing.",
                scenarioElapsedSeconds,
                relation
            );
        }

        private static ActiveSameRunwayViolation? TryCreateDepartureBehindLanding(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            AircraftRunwayState precedingState,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            if (IsLandingClearOfRunway(precedingState))
            {
                return null;
            }

            return BuildViolation(
                preceding,
                succeeding,
                "Departure behind landing same-runway separation",
                "7110.65 §3-9-6(b)",
                "Preceding landing aircraft clear of the runway.",
                scenarioElapsedSeconds,
                relation
            );
        }

        private static ActiveSameRunwayViolation? TryCreateArrivalBehindDeparture(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            AircraftRunwayState precedingState,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            double requiredFt = SameRunwaySeparation.RequiredArrivalBehindDepartureFt(preceding.SrsCategory, succeeding.SrsCategory);
            if (
                SameRunwaySeparation.ArrivalBehindDepartureSatisfied(
                    HasCrossedRunwayEnd(precedingState),
                    !precedingState.IsOnGround,
                    precedingState.AlongLandingThresholdFt,
                    preceding.SrsCategory,
                    succeeding.SrsCategory
                )
            )
            {
                return null;
            }

            return BuildViolation(
                preceding,
                succeeding,
                "Arrival behind departure same-runway separation",
                "7110.65 §3-10-3(a)(2)",
                $"Preceding departure crossed DER/runway end or airborne at least {requiredFt:N0} ft from landing threshold.",
                scenarioElapsedSeconds,
                relation
            );
        }

        private static ActiveSameRunwayViolation? TryCreateArrivalBehindLanding(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            AircraftRunwayState precedingState,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            // A touch-and-go, or a stop-and-go from its complete stop, is a departing aircraft (3-8-2) on the ground and after its
            // liftoff alike (SameRunwaySeparation.IsOptionCountedAsDeparting): no 3-10-3.a.1 landed credit and no airborne free
            // pass, so the finding is the arrival-behind-departure one. A stop-and-go still braking is a landed aircraft, judged below.
            if (SameRunwaySeparation.IsOptionCountedAsDeparting(precedingState.Phase))
            {
                return TryCreateArrivalBehindDeparture(
                    preceding with
                    {
                        Kind = OperationKind.Departure,
                    },
                    succeeding,
                    precedingState,
                    scenarioElapsedSeconds,
                    relation
                );
            }

            double? exceptionFt = SameRunwaySeparation.RequiredLandingBehindLandingExceptionFt(preceding.SrsCategory, succeeding.SrsCategory);
            if (
                SameRunwaySeparation.ArrivalBehindLandingSatisfied(
                    IsLandingClearOfRunway(precedingState),
                    precedingState.IsOnGround,
                    precedingState.AlongLandingThresholdFt,
                    preceding.SrsCategory,
                    succeeding.SrsCategory
                )
            )
            {
                return null;
            }

            string required = exceptionFt.HasValue
                ? $"Preceding landing aircraft clear of runway or landed at least {exceptionFt.Value:N0} ft from landing threshold."
                : "Preceding landing aircraft clear of the runway.";
            return BuildViolation(
                preceding,
                succeeding,
                "Arrival behind landing same-runway separation",
                "7110.65 §3-10-3(a)(1)",
                required,
                scenarioElapsedSeconds,
                relation
            );
        }

        private static ActiveSameRunwayViolation? TryCreateOppositeDirectionViolation(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            AircraftRunwayState precedingState,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            return (succeeding.Kind, preceding.Kind) switch
            {
                (OperationKind.Departure, OperationKind.Departure) when HasCrossedRunwayEnd(precedingState) => null,
                (OperationKind.Departure, OperationKind.Departure) => BuildViolation(
                    preceding,
                    succeeding,
                    "Departure behind departure opposite-direction separation",
                    "7110.65 §3-9-6(a)",
                    "Preceding opposite-direction departure crossed DER/runway end.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Departure, OperationKind.Landing) when IsLandingClearOfRunway(precedingState) => null,
                (OperationKind.Departure, OperationKind.Landing) => BuildViolation(
                    preceding,
                    succeeding,
                    "Departure behind landing opposite-direction separation",
                    "7110.65 §3-9-6(b)",
                    "Preceding opposite-direction landing aircraft clear of the runway.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Landing, OperationKind.Departure) when HasCrossedRunwayEnd(precedingState) => null,
                (OperationKind.Landing, OperationKind.Departure) => BuildViolation(
                    preceding,
                    succeeding,
                    "Arrival behind departure opposite-direction separation",
                    "7110.65 §3-10-3(a)(2)",
                    "Preceding opposite-direction departure crossed DER/runway end.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Landing, OperationKind.Landing) when IsLandingClearOfRunway(precedingState) => null,
                (OperationKind.Landing, OperationKind.Landing) => BuildViolation(
                    preceding,
                    succeeding,
                    "Arrival behind landing opposite-direction separation",
                    "7110.65 §3-10-3(a)(1)",
                    "Preceding opposite-direction landing aircraft clear of the runway.",
                    scenarioElapsedSeconds,
                    relation
                ),
                _ => null,
            };
        }

        private static ActiveSameRunwayViolation? TryCreateIntersectingRunwayViolation(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            AircraftRunwayState precedingState,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            double intersectionFt = relation.PrecedingIntersectionFt ?? double.MaxValue;
            bool passedIntersection = precedingState.AlongThresholdFt >= intersectionFt;
            return (succeeding.Kind, preceding.Kind) switch
            {
                (OperationKind.Departure, OperationKind.Departure) when passedIntersection => null,
                (OperationKind.Departure, OperationKind.Departure) => BuildViolation(
                    preceding,
                    succeeding,
                    "Departure behind departure intersecting-runway separation",
                    "7110.65 §3-9-8(a)(1)",
                    "Preceding departure passed the intersection.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Departure, OperationKind.Landing) when (passedIntersection) || (IsLandingClearOfRunway(precedingState)) => null,
                (OperationKind.Departure, OperationKind.Landing) => BuildViolation(
                    preceding,
                    succeeding,
                    "Departure behind landing intersecting-runway separation",
                    "7110.65 §3-9-8(a)(2)",
                    "Preceding landing clear of runway or passed the intersection.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Landing, OperationKind.Departure) when passedIntersection => null,
                (OperationKind.Landing, OperationKind.Departure) => BuildViolation(
                    preceding,
                    succeeding,
                    "Arrival behind departure intersecting-runway separation",
                    "7110.65 §3-10-4(a)(1)",
                    "Preceding departure passed the intersection/flight path.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Landing, OperationKind.Landing) when (passedIntersection) || (IsLandingClearOfRunway(precedingState)) => null,
                (OperationKind.Landing, OperationKind.Landing) => BuildViolation(
                    preceding,
                    succeeding,
                    "Arrival behind landing intersecting-runway separation",
                    "7110.65 §3-10-4(a)(2)",
                    "Preceding landing clear of runway or passed the intersection/flight path.",
                    scenarioElapsedSeconds,
                    relation
                ),
                _ => null,
            };
        }

        private static ActiveSameRunwayViolation? TryCreateConvergingRunwayViolation(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            AircraftRunwayState precedingState,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            double intersectionFt = relation.PrecedingIntersectionFt ?? double.MaxValue;
            bool passedIntersection = precedingState.AlongThresholdFt >= intersectionFt;
            return (succeeding.Kind, preceding.Kind) switch
            {
                (OperationKind.Departure, OperationKind.Departure) when passedIntersection => null,
                (OperationKind.Departure, OperationKind.Departure) => BuildViolation(
                    preceding,
                    succeeding,
                    "Departure behind departure converging-runway separation",
                    "7110.65 §3-9-9(a)(1)",
                    "Preceding departure crossed the projected intersection.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Departure, OperationKind.Landing) when (passedIntersection || IsLandingClearOfRunway(precedingState)) => null,
                (OperationKind.Departure, OperationKind.Landing) => BuildViolation(
                    preceding,
                    succeeding,
                    "Departure behind landing converging-runway separation",
                    "7110.65 §3-9-9(a)(2)",
                    "Preceding landing clear of runway or passed the projected intersection.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Landing, OperationKind.Departure) when passedIntersection => null,
                (OperationKind.Landing, OperationKind.Departure) => BuildViolation(
                    preceding,
                    succeeding,
                    "Arrival behind departure converging-runway separation",
                    "7110.65 §3-10-4(a)(1)",
                    "Preceding departure passed the projected intersection/flight path.",
                    scenarioElapsedSeconds,
                    relation
                ),
                (OperationKind.Landing, OperationKind.Landing) when (passedIntersection || IsLandingClearOfRunway(precedingState)) => null,
                (OperationKind.Landing, OperationKind.Landing) => BuildViolation(
                    preceding,
                    succeeding,
                    "Arrival behind landing converging-runway separation",
                    "7110.65 §3-10-4(a)(2)",
                    "Preceding landing clear of runway or passed the projected intersection/flight path.",
                    scenarioElapsedSeconds,
                    relation
                ),
                _ => null,
            };
        }

        private static TrainingEventSample? TrySampleViolation(
            ActiveSameRunwayViolation violation,
            Dictionary<string, AircraftRunwayState> states,
            double scenarioElapsedSeconds
        )
        {
            if (!states.TryGetValue(violation.Preceding.Callsign, out AircraftRunwayState? precedingState))
            {
                return null;
            }

            if (!states.TryGetValue(violation.Succeeding.Callsign, out AircraftRunwayState? succeedingState))
            {
                return null;
            }

            string actualText;
            bool satisfied;
            switch (violation.Rule)
            {
                case SameRunwayRule.DepartureBehindDeparture:
                    if (IsProjectedOrPhysicalIntersection(violation.Relation))
                    {
                        satisfied = HasPassedIntersection(precedingState, violation);
                        actualText = FormatIntersectionActual(precedingState, violation);
                    }
                    else if (violation.Relation.Kind == RunwayRelationKind.OppositeDirectionSamePavement)
                    {
                        satisfied = HasCrossedRunwayEnd(precedingState);
                        actualText = FormatThresholdDistanceActual(precedingState, fromLandingThreshold: false);
                    }
                    else
                    {
                        satisfied = SameRunwaySeparation.DepartureBehindDepartureSatisfied(
                            HasCrossedRunwayEnd(precedingState),
                            !precedingState.IsOnGround,
                            precedingState.AlongThresholdFt - succeedingState.AlongThresholdFt,
                            violation.Preceding.SrsCategory,
                            violation.Succeeding.SrsCategory
                        );
                        actualText = FormatDepartureSpacingActual(precedingState, succeedingState);
                    }
                    break;

                case SameRunwayRule.DepartureBehindLanding:
                    if (IsProjectedOrPhysicalIntersection(violation.Relation))
                    {
                        satisfied = (HasPassedIntersection(precedingState, violation)) || (IsLandingClearOfRunway(precedingState));
                        actualText = FormatIntersectionOrClearActual(precedingState, violation);
                    }
                    else
                    {
                        satisfied = IsLandingClearOfRunway(precedingState);
                        actualText = FormatRunwayClearActual(precedingState);
                    }
                    break;

                case SameRunwayRule.ArrivalBehindDeparture:
                    if (IsProjectedOrPhysicalIntersection(violation.Relation))
                    {
                        satisfied = HasPassedIntersection(precedingState, violation);
                        actualText = FormatIntersectionActual(precedingState, violation);
                    }
                    else if (violation.Relation.Kind == RunwayRelationKind.OppositeDirectionSamePavement)
                    {
                        satisfied = HasCrossedRunwayEnd(precedingState);
                        actualText = FormatThresholdDistanceActual(precedingState, fromLandingThreshold: false);
                    }
                    else
                    {
                        satisfied = SameRunwaySeparation.ArrivalBehindDepartureSatisfied(
                            HasCrossedRunwayEnd(precedingState),
                            !precedingState.IsOnGround,
                            precedingState.AlongLandingThresholdFt,
                            violation.Preceding.SrsCategory,
                            violation.Succeeding.SrsCategory
                        );
                        actualText = FormatThresholdDistanceActual(precedingState, fromLandingThreshold: true);
                    }
                    break;

                case SameRunwayRule.ArrivalBehindLanding:
                    if (IsProjectedOrPhysicalIntersection(violation.Relation))
                    {
                        satisfied = (HasPassedIntersection(precedingState, violation)) || (IsLandingClearOfRunway(precedingState));
                        actualText = FormatIntersectionOrClearActual(precedingState, violation);
                    }
                    else if (violation.Relation.Kind == RunwayRelationKind.OppositeDirectionSamePavement)
                    {
                        satisfied = IsLandingClearOfRunway(precedingState);
                        actualText = FormatRunwayClearActual(precedingState);
                    }
                    else if (SameRunwaySeparation.IsOptionCountedAsDeparting(precedingState.Phase))
                    {
                        // A touch-and-go, or a stop-and-go since its stop, is departing (3-8-2): judged by 3-10-3.a.2, even once airborne.
                        satisfied = SameRunwaySeparation.ArrivalBehindDepartureSatisfied(
                            HasCrossedRunwayEnd(precedingState),
                            !precedingState.IsOnGround,
                            precedingState.AlongLandingThresholdFt,
                            violation.Preceding.SrsCategory,
                            violation.Succeeding.SrsCategory
                        );
                        actualText = FormatThresholdDistanceActual(precedingState, fromLandingThreshold: true);
                    }
                    else
                    {
                        satisfied = SameRunwaySeparation.ArrivalBehindLandingSatisfied(
                            IsLandingClearOfRunway(precedingState),
                            precedingState.IsOnGround,
                            precedingState.AlongLandingThresholdFt,
                            violation.Preceding.SrsCategory,
                            violation.Succeeding.SrsCategory
                        );
                        actualText = FormatRunwayClearOrThresholdActual(precedingState);
                    }
                    break;

                case SameRunwayRule.DepartureWakeInterval:
                    satisfied = DepartureWakeIntervalSatisfied(violation, precedingState, succeedingState, scenarioElapsedSeconds);
                    actualText = FormatDepartureWakeActual(violation, precedingState, succeedingState, scenarioElapsedSeconds);
                    break;

                case SameRunwayRule.ApproachWakeSpacing:
                    satisfied = ApproachWakeSpacingSatisfied(violation, precedingState, succeedingState);
                    actualText = FormatApproachWakeActual(precedingState, succeedingState);
                    break;

                default:
                    satisfied = true;
                    actualText = "";
                    break;
            }

            if (satisfied)
            {
                return null;
            }

            string relationText = violation.Relation.Kind switch
            {
                RunwayRelationKind.OppositeDirectionSamePavement => "opposite-direction runway",
                RunwayRelationKind.Intersecting => "runway-intersection",
                RunwayRelationKind.ProjectedConverging => "converging-runway",
                _ => "same-runway",
            };
            string runwayText =
                violation.Relation.Kind == RunwayRelationKind.SameActive
                    ? RunwayIdentifier.ToDisplayDesignator(violation.RunwayId)
                    : $"{RunwayIdentifier.ToDisplayDesignator(violation.Succeeding.RunwayId)} against {RunwayIdentifier.ToDisplayDesignator(violation.Preceding.RunwayId)}";
            string description =
                $"{violation.Succeeding.Callsign} used runway {runwayText} behind "
                + $"{violation.Preceding.Callsign} before {relationText} separation existed.";

            return new TrainingEventSample(
                violation.Id,
                SoloTrainingEventCategory.RunwayWake,
                SoloTrainingEventSeverity.Safety,
                violation.Title,
                description,
                violation.RuleReference,
                scenarioElapsedSeconds,
                [violation.Preceding.Callsign, violation.Succeeding.Callsign],
                violation.RunwayId,
                null,
                null,
                null,
                null,
                violation.RequiredText,
                actualText
            );
        }

        private static ActiveSameRunwayViolation BuildViolation(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            string title,
            string ruleReference,
            string requiredText,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            SameRunwayRule rule = (succeeding.Kind, preceding.Kind) switch
            {
                (OperationKind.Departure, OperationKind.Departure) => SameRunwayRule.DepartureBehindDeparture,
                (OperationKind.Departure, OperationKind.Landing) => SameRunwayRule.DepartureBehindLanding,
                (OperationKind.Landing, OperationKind.Departure) => SameRunwayRule.ArrivalBehindDeparture,
                (OperationKind.Landing, OperationKind.Landing) => SameRunwayRule.ArrivalBehindLanding,
                _ => SameRunwayRule.DepartureBehindDeparture,
            };
            double? requiredDistanceFt =
                relation.Kind == RunwayRelationKind.SameActive
                    ? rule switch
                    {
                        SameRunwayRule.DepartureBehindDeparture => SameRunwaySeparation.RequiredDepartureBehindDepartureFt(
                            preceding.SrsCategory,
                            succeeding.SrsCategory
                        ),
                        SameRunwayRule.ArrivalBehindDeparture => SameRunwaySeparation.RequiredArrivalBehindDepartureFt(
                            preceding.SrsCategory,
                            succeeding.SrsCategory
                        ),
                        SameRunwayRule.ArrivalBehindLanding => SameRunwaySeparation.RequiredLandingBehindLandingExceptionFt(
                            preceding.SrsCategory,
                            succeeding.SrsCategory
                        ),
                        _ => null,
                    }
                    : null;
            string id = MakeRunwayEventId(preceding, succeeding, ruleReference, relation, scenarioElapsedSeconds);
            return new ActiveSameRunwayViolation(
                id,
                rule,
                preceding,
                succeeding,
                title,
                ruleReference,
                requiredText,
                requiredDistanceFt,
                null,
                null,
                relation,
                null
            );
        }

        private static ActiveSameRunwayViolation BuildWakeViolation(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            SameRunwayRule rule,
            string title,
            string ruleReference,
            string requiredText,
            double? requiredTimeSeconds,
            double? requiredDistanceNm,
            double scenarioElapsedSeconds,
            RunwayRelation relation
        )
        {
            string id = MakeRunwayEventId(preceding, succeeding, ruleReference, relation, scenarioElapsedSeconds);
            WakeDirectiveContext context = BuildWakeDirectiveContext(id, preceding, succeeding, ruleReference, relation);
            return new ActiveSameRunwayViolation(
                id,
                rule,
                preceding,
                succeeding,
                title,
                ruleReference,
                requiredText,
                null,
                requiredTimeSeconds,
                requiredDistanceNm,
                relation,
                context
            );
        }

        private static WakeDirectiveContext BuildWakeDirectiveContext(
            string sourceEventId,
            RunwayOperation preceding,
            RunwayOperation succeeding,
            string ruleReference,
            RunwayRelation relation
        )
        {
            string? airportId = !string.IsNullOrWhiteSpace(preceding.Runway.AirportId)
                ? NavigationDatabase.NormalizeAirport(preceding.Runway.AirportId)
                : null;
            return new WakeDirectiveContext(
                sourceEventId,
                null,
                airportId,
                preceding.RunwayId,
                succeeding.RunwayId,
                preceding.Callsign,
                succeeding.Callsign,
                ResolveWakeDirectiveOperation(preceding.Kind, succeeding.Kind, ruleReference),
                ResolveWakeDirectiveRelation(preceding.Runway, succeeding.Runway, relation),
                CwtToChar(preceding.CwtCategory),
                CwtToChar(succeeding.CwtCategory),
                ruleReference
            );
        }

        private static WakeDirectiveOperation ResolveWakeDirectiveOperation(
            OperationKind preceding,
            OperationKind succeeding,
            string ruleReference
        ) =>
            ruleReference.Contains("§5-5-4", StringComparison.OrdinalIgnoreCase)
                ? WakeDirectiveOperation.ApproachBehindArrival
                : (succeeding, preceding) switch
                {
                    (OperationKind.Departure, OperationKind.Departure) => WakeDirectiveOperation.DepartureBehindDeparture,
                    (OperationKind.Departure, OperationKind.Landing) => WakeDirectiveOperation.DepartureBehindLanding,
                    (OperationKind.Landing, OperationKind.Departure) => WakeDirectiveOperation.ArrivalBehindDeparture,
                    (OperationKind.Landing, OperationKind.Landing) => WakeDirectiveOperation.ArrivalBehindLanding,
                    _ => WakeDirectiveOperation.Any,
                };

        private static WakeDirectiveRelation ResolveWakeDirectiveRelation(RunwayInfo preceding, RunwayInfo succeeding, RunwayRelation relation) =>
            relation.Kind switch
            {
                RunwayRelationKind.Intersecting => WakeDirectiveRelation.Intersecting,
                RunwayRelationKind.ProjectedConverging => WakeDirectiveRelation.ProjectedConverging,
                RunwayRelationKind.OppositeDirectionSamePavement => WakeDirectiveRelation.OppositeDirection,
                _ => RunwayDepartureSeparation.IsSameRunway(preceding, succeeding)
                    ? WakeDirectiveRelation.SameRunway
                    : WakeDirectiveRelation.CloseParallel,
            };

        private static char CwtToChar(CwtCategory category) => category.ToString()[0];

        private static DepartureWakeRequirement? TryResolveDepartureWakeRequirement(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            AircraftRunwayState succeedingState,
            RunwayRelation relation
        )
        {
            if (IsProjectedOrPhysicalIntersection(relation))
            {
                return TryResolveProjectedFlightPathWakeRequirement(preceding, succeeding, relation, arrivalBehindDeparture: false);
            }

            if (relation.Kind == RunwayRelationKind.OppositeDirectionSamePavement || preceding.Kind != OperationKind.Departure)
            {
                return null;
            }

            bool sameRunway = RunwayDepartureSeparation.IsSameRunway(preceding.Runway, succeeding.Runway);
            double? parallelSpacingFt = sameRunway ? null : ParallelRunwaySpacingFt(preceding.Runway, succeeding.Runway);
            bool parallelUnder700 = parallelSpacingFt is < 700.0;
            bool parallelUnder2500 = parallelSpacingFt is < 2500.0;
            bool sameOrParallelUnder2500 = sameRunway || parallelUnder2500;
            bool sameOrParallelUnder700 = sameRunway || parallelUnder700;
            bool intersectionDeparture = IsIntersectionDeparture(succeedingState);

            if (intersectionDeparture)
            {
                bool categoryIBehindSuperOrHeavy =
                    (succeeding.CwtCategory == CwtCategory.I)
                    && (preceding.CwtCategory is CwtCategory.E or CwtCategory.F or CwtCategory.G or CwtCategory.H);
                if (sameOrParallelUnder700 && categoryIBehindSuperOrHeavy)
                {
                    return new DepartureWakeRequirement(180.0, "7110.65 §3-9-7(a)", WakeRelationText(sameRunway, parallelSpacingFt));
                }

                if (!sameOrParallelUnder2500)
                {
                    return null;
                }

                if (
                    (preceding.CwtCategory == CwtCategory.A)
                    && RunwayDepartureSeparation.IsCategoryRange(succeeding.CwtCategory, CwtCategory.B, CwtCategory.I)
                )
                {
                    return new DepartureWakeRequirement(240.0, "7110.65 §3-9-7(a)", WakeRelationText(sameRunway, parallelSpacingFt));
                }

                bool categoryBThroughIBehindBOrD =
                    (preceding.CwtCategory is CwtCategory.B or CwtCategory.D)
                    && RunwayDepartureSeparation.IsCategoryRange(succeeding.CwtCategory, CwtCategory.B, CwtCategory.I);
                if (categoryBThroughIBehindBOrD)
                {
                    return new DepartureWakeRequirement(180.0, "7110.65 §3-9-7(a)", WakeRelationText(sameRunway, parallelSpacingFt));
                }

                if (
                    (preceding.CwtCategory == CwtCategory.C)
                    && RunwayDepartureSeparation.IsCategoryRange(succeeding.CwtCategory, CwtCategory.E, CwtCategory.I)
                )
                {
                    return new DepartureWakeRequirement(180.0, "7110.65 §3-9-7(a)", WakeRelationText(sameRunway, parallelSpacingFt));
                }

                return null;
            }

            if (!sameOrParallelUnder2500)
            {
                return null;
            }

            return
                RunwayDepartureSeparation.DepartureWakeIntervalFor(preceding.CwtCategory, succeeding.CwtCategory, sameOrParallelUnder700)
                    is { } interval
                ? new DepartureWakeRequirement(interval.Seconds, interval.RuleReference, WakeRelationText(sameRunway, parallelSpacingFt))
                : null;
        }

        private static DepartureWakeRequirement? TryResolveProjectedFlightPathWakeRequirement(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            RunwayRelation relation,
            bool arrivalBehindDeparture
        )
        {
            if (!IsProjectedOrPhysicalIntersection(relation))
            {
                return null;
            }

            if (arrivalBehindDeparture && (preceding.Kind != OperationKind.Departure || succeeding.Kind != OperationKind.Landing))
            {
                return null;
            }

            if (!arrivalBehindDeparture && (succeeding.Kind != OperationKind.Departure))
            {
                return null;
            }

            double? requiredSeconds = RequiredProjectedFlightPathWakeSeconds(preceding.CwtCategory, succeeding.CwtCategory);
            if (!requiredSeconds.HasValue)
            {
                return null;
            }

            string ruleReference =
                arrivalBehindDeparture ? "7110.65 §3-10-4(a)(3)"
                : relation.Kind == RunwayRelationKind.ProjectedConverging ? "7110.65 §3-9-9(a)(3)"
                : "7110.65 §3-9-8(a)(4)";
            string relationText =
                relation.Kind == RunwayRelationKind.ProjectedConverging ? "projected converging flight paths" : "intersecting flight paths";
            return new DepartureWakeRequirement(requiredSeconds.Value, ruleReference, relationText);
        }

        private static double? RequiredProjectedFlightPathWakeSeconds(CwtCategory preceding, CwtCategory succeeding)
        {
            if ((preceding == CwtCategory.A) && RunwayDepartureSeparation.IsCategoryRange(succeeding, CwtCategory.B, CwtCategory.I))
            {
                return 180.0;
            }

            if ((preceding is CwtCategory.B or CwtCategory.D) && RunwayDepartureSeparation.IsCategoryRange(succeeding, CwtCategory.B, CwtCategory.I))
            {
                return 120.0;
            }

            if ((preceding == CwtCategory.C) && RunwayDepartureSeparation.IsCategoryRange(succeeding, CwtCategory.E, CwtCategory.I))
            {
                return 120.0;
            }

            if ((preceding == CwtCategory.E) && (succeeding == CwtCategory.I))
            {
                return 120.0;
            }

            return null;
        }

        private static bool DepartureWakeIntervalSatisfied(
            ActiveSameRunwayViolation violation,
            AircraftRunwayState precedingState,
            AircraftRunwayState succeedingState,
            double scenarioElapsedSeconds
        )
        {
            bool timeSatisfied =
                violation.RequiredTimeSeconds.HasValue
                && ((scenarioElapsedSeconds - violation.Preceding.TriggeredAtSeconds) >= violation.RequiredTimeSeconds.Value);
            bool distanceSatisfied =
                violation.RequiredDistanceNm.HasValue && (DistanceBetween(precedingState, succeedingState) >= violation.RequiredDistanceNm.Value);
            return timeSatisfied || distanceSatisfied;
        }

        private static bool ApproachWakeSpacingSatisfied(
            ActiveSameRunwayViolation violation,
            AircraftRunwayState precedingState,
            AircraftRunwayState succeedingState
        ) => violation.RequiredDistanceNm.HasValue && (DistanceBetween(precedingState, succeedingState) >= violation.RequiredDistanceNm.Value);

        private static string FormatDepartureWakeActual(
            ActiveSameRunwayViolation violation,
            AircraftRunwayState precedingState,
            AircraftRunwayState succeedingState,
            double scenarioElapsedSeconds
        )
        {
            double elapsedSeconds = Math.Max(0.0, scenarioElapsedSeconds - violation.Preceding.TriggeredAtSeconds);
            double actualNm = DistanceBetween(precedingState, succeedingState);
            return $"{elapsedSeconds:N0} seconds elapsed, {actualNm:N1} NM CWT spacing";
        }

        private static string FormatApproachWakeActual(AircraftRunwayState precedingState, AircraftRunwayState succeedingState) =>
            $"{DistanceBetween(precedingState, succeedingState):N1} NM spacing";

        private static bool IsIntersectionDeparture(AircraftRunwayState state) =>
            (state.AlongThresholdFt > 500.0) || (state.Phase is TouchAndGoPhase or StopAndGoPhase);

        private static double DistanceBetween(AircraftRunwayState a, AircraftRunwayState b) => GeoMath.DistanceNm(a.Position, b.Position);

        private static string FormatMinutes(double seconds) => $"{seconds / 60.0:N0} minutes";

        private static string FormatDepartureWakeRequired(DepartureWakeRequirement requirement, double? cwtDistanceNm)
        {
            string minimum = cwtDistanceNm.HasValue
                ? $"{FormatMinutes(requirement.RequiredSeconds)} or {cwtDistanceNm.Value:N1} NM CWT spacing."
                : $"{FormatMinutes(requirement.RequiredSeconds)}.";
            return requirement.RelationText is { Length: > 0 } ? $"{requirement.RelationText}: {minimum}" : minimum;
        }

        private static string WakeRelationText(bool sameRunway, double? parallelSpacingFt)
        {
            if (sameRunway)
            {
                return "same runway";
            }

            if (!parallelSpacingFt.HasValue)
            {
                return "";
            }

            return parallelSpacingFt.Value < 700.0 ? "parallel runways less than 700 ft apart" : "parallel runways less than 2,500 ft apart";
        }

        private static bool RunwaysShareApproachWake(RunwayInfo a, RunwayInfo b)
        {
            if (RunwayDepartureSeparation.IsSameRunway(a, b))
            {
                return true;
            }

            return ParallelRunwaySpacingFt(a, b) is < 2500.0;
        }

        private static double? ParallelRunwaySpacingFt(RunwayInfo a, RunwayInfo b)
        {
            if (!string.Equals(a.AirportId, b.AirportId, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (a.TrueHeading.AbsAngleTo(b.TrueHeading) > 15.0)
            {
                return null;
            }

            double crossTrackNm = Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(
                    new LatLon(b.ThresholdLatitude, b.ThresholdLongitude),
                    new LatLon(a.ThresholdLatitude, a.ThresholdLongitude),
                    a.TrueHeading
                )
            );
            return crossTrackNm * GeoMath.FeetPerNm;
        }

        private static double? RequiredDirectlyBehindWakeNm(CwtCategory preceding, CwtCategory succeeding)
        {
            return preceding switch
            {
                CwtCategory.A => succeeding switch
                {
                    CwtCategory.B => 5.0,
                    CwtCategory.C or CwtCategory.D => 6.0,
                    CwtCategory.E or CwtCategory.F or CwtCategory.G => 7.0,
                    CwtCategory.H or CwtCategory.I => 8.0,
                    _ => null,
                },
                CwtCategory.B => succeeding switch
                {
                    CwtCategory.B => 3.0,
                    CwtCategory.C or CwtCategory.D => 4.0,
                    CwtCategory.E or CwtCategory.F or CwtCategory.G or CwtCategory.H or CwtCategory.I => 5.0,
                    _ => null,
                },
                CwtCategory.C => succeeding switch
                {
                    CwtCategory.E or CwtCategory.F or CwtCategory.G => 3.5,
                    CwtCategory.H or CwtCategory.I => 5.0,
                    _ => null,
                },
                CwtCategory.D => succeeding switch
                {
                    CwtCategory.B => 3.0,
                    CwtCategory.C or CwtCategory.D => 4.0,
                    CwtCategory.E or CwtCategory.F or CwtCategory.G or CwtCategory.H or CwtCategory.I => 5.0,
                    _ => null,
                },
                CwtCategory.E => succeeding == CwtCategory.I ? 4.0 : null,
                _ => null,
            };
        }

        private static double? RequiredApproachWakeNm(CwtCategory preceding, CwtCategory succeeding)
        {
            return preceding switch
            {
                CwtCategory.A => succeeding switch
                {
                    CwtCategory.B => 5.0,
                    CwtCategory.C or CwtCategory.D => 6.0,
                    CwtCategory.E or CwtCategory.F or CwtCategory.G => 7.0,
                    CwtCategory.H or CwtCategory.I => 8.0,
                    _ => null,
                },
                CwtCategory.B => succeeding switch
                {
                    CwtCategory.B => 3.0,
                    CwtCategory.C or CwtCategory.D => 4.0,
                    CwtCategory.E or CwtCategory.F or CwtCategory.G or CwtCategory.H => 5.0,
                    CwtCategory.I => 6.0,
                    _ => null,
                },
                CwtCategory.C => succeeding switch
                {
                    CwtCategory.E or CwtCategory.F or CwtCategory.G => 3.5,
                    CwtCategory.H => 5.0,
                    CwtCategory.I => 6.0,
                    _ => null,
                },
                CwtCategory.D => succeeding switch
                {
                    CwtCategory.B => 3.0,
                    CwtCategory.C or CwtCategory.D => 4.0,
                    CwtCategory.E or CwtCategory.F or CwtCategory.G => 5.0,
                    CwtCategory.H or CwtCategory.I => 6.0,
                    _ => null,
                },
                CwtCategory.E or CwtCategory.F => succeeding == CwtCategory.I ? 4.0 : null,
                _ => null,
            };
        }

        private static bool HasCrossedRunwayEnd(AircraftRunwayState state) => state.AlongThresholdFt >= state.PavementLengthFt;

        private static bool HasPassedIntersection(AircraftRunwayState state, ActiveSameRunwayViolation violation) =>
            violation.Relation.PrecedingIntersectionFt.HasValue && (state.AlongThresholdFt >= violation.Relation.PrecedingIntersectionFt.Value);

        private static bool IsProjectedOrPhysicalIntersection(RunwayRelation relation) =>
            relation.Kind is RunwayRelationKind.Intersecting or RunwayRelationKind.ProjectedConverging;

        private static bool IsLandingClearOfRunway(AircraftRunwayState state)
        {
            if (!state.IsOnGround)
            {
                return true;
            }

            if (state.Phase is null)
            {
                // Live traffic: anything still on the pavement — rolling, turning off at an exit (Crossing) — is not
                // clear (P/CG CLEAR OF THE RUNWAY); once off the pavement the tracker no longer sees it at all.
                return state.RunwayUse is not (RunwayUseKind.Landing or RunwayUseKind.OnSurface or RunwayUseKind.Crossing);
            }

            return !SameRunwaySeparation.IsLandingFamilyOccupant(state.Phase, state.RunwayUse);
        }

        private static string FormatDepartureSpacingActual(AircraftRunwayState precedingState, AircraftRunwayState succeedingState)
        {
            if (HasCrossedRunwayEnd(precedingState))
            {
                return "preceding departure crossed DER/runway end";
            }

            double spacingFt = Math.Max(0.0, precedingState.AlongThresholdFt - succeedingState.AlongThresholdFt);
            return precedingState.IsOnGround
                ? $"preceding departure still on runway, {spacingFt:N0} ft ahead"
                : $"airborne, {spacingFt:N0} ft spacing";
        }

        /// <summary>
        /// Reports the distance on the same datum the rule was judged on, so a displaced runway can't
        /// print a number that looks like it should have satisfied the requirement it just failed.
        /// </summary>
        private static string FormatThresholdDistanceActual(AircraftRunwayState state, bool fromLandingThreshold)
        {
            if (HasCrossedRunwayEnd(state))
            {
                return "preceding departure crossed DER/runway end";
            }

            double distanceFt = fromLandingThreshold ? state.AlongLandingThresholdFt : state.AlongThresholdFt;
            string label = ThresholdLabel(state, fromLandingThreshold);
            return state.IsOnGround ? $"preceding departure still on runway, {distanceFt:N0} ft from {label}" : $"{distanceFt:N0} ft from {label}";
        }

        /// <summary>"threshold" is ambiguous only when the end is displaced; name it explicitly there.</summary>
        private static string ThresholdLabel(AircraftRunwayState state, bool fromLandingThreshold) =>
            state.ThresholdDisplacementFt > 0 ? (fromLandingThreshold ? "landing threshold" : "pavement threshold") : "threshold";

        private static string FormatRunwayClearActual(AircraftRunwayState state) =>
            IsLandingClearOfRunway(state)
                ? "preceding landing clear of runway"
                : $"preceding landing still on runway ({state.Phase?.Name ?? "unknown"})";

        private static string FormatRunwayClearOrThresholdActual(AircraftRunwayState state) =>
            IsLandingClearOfRunway(state)
                ? "preceding landing clear of runway"
                : $"preceding landing {state.AlongLandingThresholdFt:N0} ft from {ThresholdLabel(state, fromLandingThreshold: true)}";

        private static string FormatIntersectionActual(AircraftRunwayState state, ActiveSameRunwayViolation violation)
        {
            if (!violation.Relation.PrecedingIntersectionFt.HasValue)
            {
                // PrecedingIntersectionFt is pavement-referenced, so the fallback text is too.
                return FormatThresholdDistanceActual(state, fromLandingThreshold: false);
            }

            double remainingFt = Math.Max(0.0, violation.Relation.PrecedingIntersectionFt.Value - state.AlongThresholdFt);
            string intersectionText = violation.Relation.Kind == RunwayRelationKind.ProjectedConverging ? "projected intersection" : "intersection";
            return HasPassedIntersection(state, violation)
                ? $"preceding aircraft passed the {intersectionText}"
                : $"preceding aircraft {remainingFt:N0} ft short of the {intersectionText}";
        }

        private static string FormatIntersectionOrClearActual(AircraftRunwayState state, ActiveSameRunwayViolation violation)
        {
            if (IsLandingClearOfRunway(state))
            {
                return "preceding landing clear of runway";
            }

            return FormatIntersectionActual(state, violation);
        }

        private static string BuildRunwayKey(RunwayInfo runway) => $"{runway.AirportId}/{runway.Designator}".ToUpperInvariant();

        private static string MakeRunwayEventId(
            RunwayOperation preceding,
            RunwayOperation succeeding,
            string ruleReference,
            RunwayRelation relation,
            double scenarioElapsedSeconds
        )
        {
            string normalizedRule = ruleReference.Replace(' ', '_').Replace('/', '_').Replace('§', 'S').Replace('(', '_').Replace(')', '_');
            string runway = preceding.RunwayKey.Replace('/', '_');
            string succeedingRunway = succeeding.RunwayKey.Replace('/', '_');
            string key = string.Join(
                '_',
                "SRS",
                relation.Kind,
                runway,
                succeedingRunway,
                preceding.Callsign,
                succeeding.Callsign,
                normalizedRule,
                $"{scenarioElapsedSeconds:F0}"
            );
            return key.ToUpperInvariant();
        }

        /// <param name="RunwayUse">Phase-evidence runway use (<see cref="RunwayOccupancy.ClassifyByPhase"/>); a takeoff roll is <see cref="RunwayUseKind.Departing"/>.</param>
        /// <param name="AlongThresholdFt">Along-track distance from the runway's pavement threshold — the departure/intersection datum.</param>
        /// <param name="ThresholdDisplacementFt">Published displacement of this end's landing threshold; 0 when there is no airport map.</param>
        /// <param name="PavementLengthFt">Physical runway length, for "crossed the runway end".</param>
        /// <param name="OwnRunway">
        /// The aircraft's own runway: <paramref name="Runway"/> in a stop-and-go, else its departure runway when it has one, else
        /// <paramref name="Runway"/>.
        /// </param>
        /// <param name="IsRestrictedLowApproach">
        /// A low approach at or above <see cref="RestrictedLowApproachFloorAglFt"/> (7110.65 3-10-10).
        /// </param>
        internal sealed record AircraftRunwayState(
            RunwayInfo OwnRunway,
            bool IsRestrictedLowApproach,
            string Callsign,
            string AircraftType,
            bool IsOnGround,
            LatLon Position,
            Phase? Phase,
            RunwayUseKind? RunwayUse,
            RunwayInfo Runway,
            string RunwayKey,
            double AlongThresholdFt,
            double ThresholdDisplacementFt,
            double PavementLengthFt,
            SrsCategory SrsCategory,
            CwtCategory CwtCategory
        )
        {
            /// <summary>Along-track distance from the *landing* threshold — the arrival datum.</summary>
            public double AlongLandingThresholdFt => AlongThresholdFt - ThresholdDisplacementFt;

            /// <summary>On the takeoff roll: <see cref="RunwayUseKind.Departing"/>, or a stop-and-go's second roll.</summary>
            public bool IsTakeoffRoll => IsOnGround && ((RunwayUse == RunwayUseKind.Departing) || (Phase is StopAndGoPhase { IsTakeoffRoll: true }));
            public bool IsDepartureAfterRollStart => SameRunwaySeparation.IsDepartureFamilyOccupant(Phase, RunwayUse);
            public bool IsArrivalApproach => (Phase is FinalApproachPhase or LandingPhase) || IsLandingOption || IsShadowArrival;
            public bool IsArrivalOrLanding => (Phase is FinalApproachPhase or LandingPhase or RunwayExitPhase) || IsLandingOption || IsShadowArrival;

            /// <summary>
            /// A touch-and-go (the option flies one), stop-and-go or low approach: it replaces the landing phase, and its threshold
            /// crossing is an operation for every runway rule (3-10-3.a covers every arriving aircraft crossing the threshold).
            /// </summary>
            private bool IsLandingOption => Phase is TouchAndGoPhase or StopAndGoPhase or LowApproachPhase;
            public bool IsLandingAfterThreshold =>
                (AlongLandingThresholdFt >= 0.0)
                && (
                    Phase is LandingPhase or RunwayExitPhase or HoldingAfterExitPhase or TouchAndGoPhase or StopAndGoPhase or LowApproachPhase
                    || (Phase is null && RunwayUse is RunwayUseKind.Landing or RunwayUseKind.OnSurface)
                );

            /// <summary>A phase-less (live-traffic) arrival: on the 6 nm final, short final, or landing.</summary>
            private bool IsShadowArrival => Phase is null && RunwayUse is RunwayUseKind.OnFinal or RunwayUseKind.ShortFinal or RunwayUseKind.Landing;
        }

        /// <param name="OwnRunway">The aircraft's own runway at the trigger (<see cref="AircraftRunwayState.OwnRunway"/>).</param>
        /// <param name="IsRestrictedLowApproach">The operation is an altitude-restricted low approach (7110.65 3-10-10).</param>
        private sealed record RunwayOperation(
            OperationKind Kind,
            string Callsign,
            string AircraftType,
            RunwayInfo Runway,
            string RunwayKey,
            SrsCategory SrsCategory,
            CwtCategory CwtCategory,
            double TriggeredAtSeconds,
            RunwayInfo OwnRunway,
            bool IsRestrictedLowApproach
        )
        {
            public string RunwayId => Runway.Designator;

            public static RunwayOperation FromState(OperationKind kind, AircraftRunwayState state, double scenarioElapsedSeconds) =>
                new(
                    kind,
                    state.Callsign,
                    state.AircraftType,
                    state.Runway,
                    state.RunwayKey,
                    state.SrsCategory,
                    state.CwtCategory,
                    scenarioElapsedSeconds,
                    state.OwnRunway,
                    state.IsRestrictedLowApproach
                );
        }

        private sealed record ActiveSameRunwayViolation(
            string Id,
            SameRunwayRule Rule,
            RunwayOperation Preceding,
            RunwayOperation Succeeding,
            string Title,
            string RuleReference,
            string RequiredText,
            double? RequiredDistanceFt,
            double? RequiredTimeSeconds,
            double? RequiredDistanceNm,
            RunwayRelation Relation,
            WakeDirectiveContext? WakeContext
        )
        {
            public string RunwayId =>
                Relation.Kind == RunwayRelationKind.SameActive ? Preceding.RunwayId : $"{Preceding.RunwayId}/{Succeeding.RunwayId}";
        }

        /// <summary>A runway-user finding: <paramref name="UserCallsign"/> using <paramref name="Runway"/> at the operation's trigger.</summary>
        /// <param name="Layout">The operation aircraft's ground layout at the trigger, which the user is classified against.</param>
        private sealed record ActiveRunwayUserViolation(
            string Id,
            RunwayOperation Operation,
            string UserCallsign,
            RunwayInfo Runway,
            AirportGroundLayout? Layout
        );

        /// <summary>One operation's trigger, as the runway-user rule judges every other aircraft against it.</summary>
        /// <param name="FullSafetyLogic">
        /// The runway's airport has full safety logic live (<see cref="AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive"/>).
        /// </param>
        private sealed record RunwayUserJudgement(
            RunwayOperation Operation,
            AircraftState OperationAircraft,
            RunwayInfo Runway,
            AirportGroundLayout? Layout,
            bool FullSafetyLogic
        );

        private sealed record DepartureWakeRequirement(double RequiredSeconds, string RuleReference, string RelationText);

        private enum OperationKind
        {
            Departure,
            Landing,
        }

        private enum SameRunwayRule
        {
            DepartureBehindDeparture,
            DepartureBehindLanding,
            ArrivalBehindDeparture,
            ArrivalBehindLanding,
            DepartureWakeInterval,
            ApproachWakeSpacing,
        }
    }
}
