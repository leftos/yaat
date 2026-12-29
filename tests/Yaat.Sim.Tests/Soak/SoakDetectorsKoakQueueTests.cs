using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Soak;

/// <summary>
/// The two Progress-tier soak detectors (stuck-aircraft and gridlock) on real KOAK data, fed every sim second from the engine's
/// snapshot: a Ground-only departure queue for runway 30 makes no finding on a queued aircraft, so the queued-for-departure
/// exemption holds through the real conflict-detector stops, including a follower yielding to an aircraft stopped with no yield
/// target, over a window past the yielding threshold. The failure message carries the measurement: findings, yield chains at
/// each finding, and yield-target flicker.
/// </summary>
public class SoakDetectorsKoakQueueTests
{
    private const int Seed = 42;
    private const int QueueBudgetSeconds = 5400;
    private const int QueueWatchSeconds = 900;
    private const int QueuedAtLeast = 3;
    private const double StandingKts = 1.0;

    private static readonly string DeparturesScenarioPath = Path.Combine(
        TickRecorder.FindRepoRoot(),
        "docs",
        "atctrainer-scenario-examples",
        "01H08FSWF5NCDXTQMQ3BWB0BND.json"
    );

    private static readonly RunwayIdentifier Runway30 = RunwayIdentifier.Parse("30");

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public SoakDetectorsKoakQueueTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void KoakDepartureQueueFor30_MakesNoStuckOrGridlockFindingOnAQueuedAircraft()
    {
        if (_zoa is null || !File.Exists(DeparturesScenarioPath))
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(
            DeparturesOnly(File.ReadAllText(DeparturesScenarioPath)),
            _zoa,
            Seed,
            [ground],
            "30",
            p => new GroundBrain(p)
        );
        var feed = new DetectorFeed(engine);
        var watch = new QueueWatch(feed);
        int? queueReachedAt = null;
        for (int t = 1; t <= QueueBudgetSeconds + QueueWatchSeconds; t++)
        {
            feed.Step();
            List<AircraftState> queued = [.. feed.Snapshot.Where(QueuedFor30).OrderBy(a => a.Callsign, StringComparer.Ordinal)];
            if ((queueReachedAt is null) && (queued.Count >= QueuedAtLeast) && queued.Any(a => a.Phases?.CurrentPhase is HoldingShortPhase))
            {
                queueReachedAt = t;
            }

            if (queueReachedAt is null)
            {
                if (t >= QueueBudgetSeconds)
                {
                    break;
                }

                continue;
            }

            watch.Observe(t, queued);
            if (t >= queueReachedAt.Value + QueueWatchSeconds)
            {
                break;
            }
        }

        IReadOnlyList<SoakFinding> findings = feed.Finish();
        var onQueued = findings.Where(f => Names(f).Overlaps(watch.EverQueued)).ToList();
        string report = watch.Report(queueReachedAt, findings);
        Assert.True(queueReachedAt is not null, $"no queue of {QueuedAtLeast} for 30 within {QueueBudgetSeconds}s\n{report}");
        Assert.True(onQueued.Count == 0, report);
        Assert.True(watch.ChainedToStalled.Count > 0, $"no queued follower yielded to an aircraft stopped with no yield target\n{report}");
        Assert.True(
            watch.LongestChainedStandSeconds >= StuckAircraftRule.YieldingStuckAfterSeconds,
            $"no follower chained to a stalled aircraft stood {StuckAircraftRule.YieldingStuckAfterSeconds}s, the yielding threshold\n{report}"
        );
    }

    /// <summary>The scenario's thirty parked departures without its arrival generators, as GroundBrainE2ETests stages them.</summary>
    private static string DeparturesOnly(string scenarioJson)
    {
        JsonObject root = JsonNode.Parse(scenarioJson)!.AsObject();
        root.Remove("aircraftGenerators");
        return root.ToJsonString();
    }

    /// <summary>
    /// Queued for runway 30: holding short of its departure bar for 30, or taxiing or following to 30 and standing (under
    /// <see cref="StandingKts"/>).
    /// </summary>
    private static bool QueuedFor30(AircraftState aircraft) =>
        aircraft.IsOnGround
        && aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase { HoldShort: { Reason: HoldShortReason.DestinationRunway, TargetName: { } bar } } => RunwayIdentifier
                .Parse(bar)
                .Overlaps(Runway30),
            TaxiingPhase or FollowingPhase => (aircraft.GroundSpeed < StandingKts)
                && (RunwaySpawnCall.RunwayOf(aircraft)?.Id.Overlaps(Runway30) ?? false),
            _ => false,
        };

    private static SortedSet<string> Names(SoakFinding finding)
    {
        var names = new SortedSet<string>(finding.SubjectKey.Split('+'), StringComparer.Ordinal);
        names.UnionWith(finding.Aircraft);
        names.UnionWith(finding.Occurrences);
        return names;
    }

    /// <summary>One aircraft at one sim second: what the detectors and the yield chain read.</summary>
    private sealed record Sample(int T, string Callsign, string Phase, double Gs, double? SpeedLimit, string? Yield, string? Lead, string Runway)
    {
        public string Limit => SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "null";

        /// <summary>Stopped by the conflict detector with neither a yield target nor a follow lead, while taxiing.</summary>
        public bool StalledWithoutYield => (Phase == "Taxiing") && (SpeedLimit == 0) && (Yield is null) && (Lead is null);

        public override string ToString() =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{Callsign} {Phase} gs={Gs:F1} lim={Limit} yield={Yield ?? "-"} lead={Lead ?? "-"} rwy={Runway}"
            );
    }

    /// <summary>
    /// The queue for 30 watched each second from the first queue of <see cref="QueuedAtLeast"/>: who was ever queued, the samples
    /// stopped with no yield target, the yield-target changes of a standing aircraft (flicker), and the followers whose yield target
    /// is itself stalled with no yield target, with the longest such follower's continuous stand.
    /// </summary>
    private sealed class QueueWatch(DetectorFeed feed)
    {
        private readonly List<string> _flickers = [];
        private readonly Dictionary<string, int> _standingSince = new(StringComparer.Ordinal);
        private Dictionary<string, Sample> _last = new(StringComparer.Ordinal);
        private int _samples;
        private int _stoppedWithoutYield;
        private int _maxQueued;

        public SortedSet<string> EverQueued { get; } = new(StringComparer.Ordinal);

        public SortedSet<string> ChainedToStalled { get; } = new(StringComparer.Ordinal);

        public int LongestChainedStandSeconds { get; private set; }

        public void Observe(int t, List<AircraftState> queued)
        {
            _maxQueued = Math.Max(_maxQueued, queued.Count);
            var now = new Dictionary<string, Sample>(StringComparer.Ordinal);
            foreach (AircraftState aircraft in queued)
            {
                Sample sample = feed.History[aircraft.Callsign][t];
                now[aircraft.Callsign] = sample;
                EverQueued.Add(aircraft.Callsign);
                _samples++;
                _stoppedWithoutYield += ((sample.SpeedLimit == 0) && (sample.Yield is null)) ? 1 : 0;
                NoteFlicker(t, sample);
                NoteChainedToStalled(t, sample);
            }

            foreach (string gone in _standingSince.Keys.Where(k => !now.ContainsKey(k)).ToList())
            {
                _standingSince.Remove(gone);
            }

            _last = now;
        }

        public string Report(int? queueReachedAt, IReadOnlyList<SoakFinding> findings)
        {
            var report = new StringBuilder();
            string reached = queueReachedAt?.ToString(CultureInfo.InvariantCulture) ?? "never";
            report.AppendLine(
                CultureInfo.InvariantCulture,
                $"queue of {QueuedAtLeast} reached at t={reached}, end t={feed.Now}, max queued {_maxQueued}"
            );
            report.AppendLine(CultureInfo.InvariantCulture, $"ever queued for 30: {string.Join(' ', EverQueued)}");
            report.AppendLine(
                CultureInfo.InvariantCulture,
                $"queued samples {_samples}, SpeedLimit 0 with no AutoYieldTarget {_stoppedWithoutYield}"
            );
            report.AppendLine(
                CultureInfo.InvariantCulture,
                $"chained to a stalled aircraft: {string.Join(' ', ChainedToStalled)}; longest stand {LongestChainedStandSeconds}s"
            );
            report.AppendLine(CultureInfo.InvariantCulture, $"label flicker while standing: {_flickers.Count}");
            _flickers.ForEach(line => report.AppendLine("  " + line));
            report.AppendLine(CultureInfo.InvariantCulture, $"findings: {findings.Count}");
            foreach (SoakFinding finding in findings)
            {
                report.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"  [{finding.DetectorId}] {finding.SubjectKey} t={finding.SimTimeFirst:F0}-{finding.SimTimeLast:F0}: {finding.Message}"
                );
                foreach (string callsign in finding.SubjectKey.Split('+'))
                {
                    report.AppendLine("    chain: " + string.Join(" => ", feed.Chain(callsign, (int)finding.SimTimeFirst)));
                }
            }

            report.AppendLine("queue at end:");
            foreach (AircraftState aircraft in feed.Snapshot.Where(QueuedFor30).OrderBy(a => a.Callsign, StringComparer.Ordinal))
            {
                report.AppendLine("  " + feed.History[aircraft.Callsign][feed.Now]);
            }

            return report.ToString();
        }

        private void NoteFlicker(int t, Sample sample)
        {
            if (
                _last.TryGetValue(sample.Callsign, out Sample? before)
                && (before.Gs < StandingKts)
                && (sample.Gs < StandingKts)
                && !string.Equals(before.Yield, sample.Yield, StringComparison.Ordinal)
            )
            {
                _flickers.Add($"t={t} {sample.Callsign}: {before.Yield ?? "-"} -> {sample.Yield ?? "-"} (lim {sample.Limit})");
            }
        }

        private void NoteChainedToStalled(int t, Sample sample)
        {
            int since = _standingSince.TryGetValue(sample.Callsign, out int s) ? s : t;
            _standingSince[sample.Callsign] = since;
            if (
                (sample.Yield is { } target)
                && feed.History.TryGetValue(target, out SortedList<int, Sample>? samples)
                && samples.TryGetValue(t, out Sample? blocker)
                && blocker.StalledWithoutYield
            )
            {
                ChainedToStalled.Add(sample.Callsign);
                LongestChainedStandSeconds = Math.Max(LongestChainedStandSeconds, t - since);
            }
        }
    }

    /// <summary>
    /// The engine stepped one sim second at a time, the stuck-aircraft and gridlock detectors fed the snapshot each second as
    /// the soak host builds it, and every ground aircraft's <see cref="Sample"/> kept per second.
    /// </summary>
    private sealed class DetectorFeed
    {
        private readonly SimulationEngine _engine;
        private readonly FindingAggregator _aggregator = new();
        private readonly List<ISoakDetector> _detectors;

        public DetectorFeed(SimulationEngine engine)
        {
            _engine = engine;
            _detectors = [new StuckAircraftDetector(_aggregator), new GridlockDetector(_aggregator)];
        }

        public List<AircraftState> Snapshot { get; private set; } = [];

        public int Now { get; private set; }

        public Dictionary<string, SortedList<int, Sample>> History { get; } = new(StringComparer.Ordinal);

        public void Step()
        {
            AiTestFixture.Tick(_engine, 1);
            Now++;
            Snapshot = _engine.World.GetSnapshot();
            foreach (AircraftState aircraft in Snapshot.Where(a => a.IsOnGround))
            {
                if (!History.TryGetValue(aircraft.Callsign, out SortedList<int, Sample>? samples))
                {
                    samples = [];
                    History[aircraft.Callsign] = samples;
                }

                samples[Now] = new Sample(
                    Now,
                    aircraft.Callsign,
                    aircraft.Phases?.CurrentPhase?.Name ?? "none",
                    aircraft.GroundSpeed,
                    aircraft.Ground.SpeedLimit,
                    aircraft.Ground.AutoYieldTarget,
                    (aircraft.Phases?.CurrentPhase as FollowingPhase)?.TargetCallsign,
                    RunwaySpawnCall.RunwayOf(aircraft)?.Designator ?? "-"
                );
            }

            SoakTickContext ctx = Context();
            foreach (ISoakDetector detector in _detectors)
            {
                detector.Observe(ctx);
            }
        }

        public IReadOnlyList<SoakFinding> Finish()
        {
            SoakTickContext ctx = Context();
            foreach (ISoakDetector detector in _detectors)
            {
                detector.Finish(ctx);
            }

            return _aggregator.Finish(Now);
        }

        /// <summary>The aircraft's yield chain (AutoYieldTarget, else follow lead) at sim second <paramref name="t"/>, to a repeat.</summary>
        public List<string> Chain(string callsign, int t)
        {
            var chain = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? next = callsign;
            while ((next is not null) && seen.Add(next))
            {
                if (!History.TryGetValue(next, out SortedList<int, Sample>? samples) || !samples.TryGetValue(t, out Sample? sample))
                {
                    chain.Add(next + " (no sample)");
                    break;
                }

                chain.Add(sample.ToString());
                next = sample.Yield ?? sample.Lead;
            }

            return chain;
        }

        private SoakTickContext Context() =>
            new()
            {
                ElapsedSeconds = Now,
                Snapshot = Snapshot,
                Anomalies = _engine.Scenario?.AiAnomalies.Drain() ?? [],
                Conflicts = [],
                EramConflicts = [],
                LogRecords = [],
            };
    }
}
