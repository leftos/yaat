using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Soak;

namespace Yaat.Sim.Tests.Soak;

/// <summary>
/// The arrival-spacing sampler over S2-SFO-3 | High Intensity (ZOA), the scenario the recording embeds: arrivals spawn
/// on final to 28L and 28R, two of them abeam at 4 NM at t=0 and one 3 NM behind on 28R, the rest at 14 NM with spawn delays.
/// Arrivals land as cleared, as they do with the soak runner's auto services.
/// </summary>
public class ArrivalSpacingSamplerSfoHighIntensityTests
{
    private const string RecordingPath = "TestData/issue394-sfo-hs-spot17-recording.zip";
    private const int Seed = 522837118;
    private const int BaselineSeconds = 900;

    // The t=0 abeam pair (4 NM on 28L and 28R), the t=0 in-trail pair on 28R (4 and 7 NM) and a delayed pair spawned 25 s
    // apart at 14 NM on opposite parallels (28L first).
    private const string Abeam28L = "UAL733";
    private const string Lead28R = "UAL880";
    private const string Trail28R = "QXE539";
    private const string Heavy28R = "EIN252";
    private const string DelayedLead28L = "DAL884";
    private const string DelayedTrail28R = "DAL839";

    private static readonly string[] OnFinalKinds = ["OnFinal", "OnFinal+delay"];

    // A threshold above the 3 NM the in-trail pair spawns at, so its row is in the flagged in-trail section.
    private static readonly ArrivalSpacingOptions Options = new(ThresholdNm: 3.5, MaxFinalNm: 20);

    private static readonly Lazy<ArrivalSpacingReport> Baseline = new(() => Run(BaselineSeconds, onSecond: null));

    public ArrivalSpacingSamplerSfoHighIntensityTests()
    {
        TestVnasData.EnsureInitialized();
        Yaat.Sim.Testing.TestVnasData.EnsureAircraftDataInitialized();
    }

    private static SessionRecording LoadRecording() =>
        RecordingLoader.Load(RecordingPath) ?? throw new InvalidOperationException($"{RecordingPath} is missing");

    private static ArrivalSpacingReport Run(int seconds, Action<SimulationEngine>? onSecond)
    {
        TestVnasData.EnsureInitialized();
        Yaat.Sim.Testing.TestVnasData.EnsureAircraftDataInitialized();
        SessionRecording recording = LoadRecording();
        var engine = new SimulationEngine(RecordingGroundData.Evergreen("arrival spacing on SFO 28L/28R finals"), PushPlanStore.CreateShipped());
        List<string> errors = engine.LoadScenario(
            recording.ScenarioJson,
            Seed,
            recording.SessionStartUtc ?? MagneticDeclination.EvaluationDateUtc,
            scenario =>
            {
                scenario.AutoClearedToLand = true;
                scenario.FinalApproachSpeedVarietyEnabled = true;
            }
        );
        Assert.Empty(errors);

        var sampler = new ArrivalSpacingSampler(ArrivalSpawnCatalog.FromScenarioJson(recording.ScenarioJson), Options);
        for (int t = 0; t < seconds; t++)
        {
            engine.TickOneSecond();
            sampler.Sample(engine.World.GetSnapshot(), engine.Scenario!.ElapsedSeconds);
            onSecond?.Invoke(engine);
        }

        return sampler.Build();
    }

    private static RunwayInfo SfoRunway(string runway) =>
        NavigationDatabase.Instance.GetRunway("SFO", runway) ?? throw new InvalidOperationException($"SFO {runway} is missing");

    private static OnFinalSample SampleOf(AircraftState aircraft)
    {
        var frame = FinalCourseFrame.From(aircraft.Phases!.AssignedRunway!);
        return new OnFinalSample
        {
            Key = aircraft.Callsign,
            AircraftType = aircraft.AircraftType,
            Frame = frame,
            Position = aircraft.Position,
            AltitudeFt = aircraft.Altitude,
            DistanceNm = frame.DistanceToThresholdNm(aircraft.Position),
            CrossTrackNm = frame.CrossTrackNm(aircraft.Position),
        };
    }

    private static bool IsPair(string a, string b, string x, string y) => ((a == x) && (b == y)) || ((a == y) && (b == x));

    private static bool OnFinal(List<AircraftState> snapshot, string callsign) =>
        snapshot.Any(a => (a.Callsign == callsign) && (a.Phases?.CurrentPhase is FinalApproachPhase));

    [Fact]
    public void EveryOnFinalArrivalWithinTenMinutes_IsReported_AndLands()
    {
        using var doc = JsonDocument.Parse(LoadRecording().ScenarioJson);
        var expected = doc
            .RootElement.GetProperty("aircraft")
            .EnumerateArray()
            .Where(a => a.GetProperty("startingConditions").GetProperty("type").GetString() == "OnFinal")
            .Where(a => !a.TryGetProperty("spawnDelay", out JsonElement delay) || (delay.GetInt32() <= 600))
            .Select(a => a.GetProperty("aircraftId").GetString()!)
            .ToList();
        Assert.True(expected.Count >= 10, $"expected the scenario's OnFinal arrivals, got {expected.Count}");

        foreach (string callsign in expected)
        {
            ArrivalRecord arrival = Assert.Single(Baseline.Value.Arrivals, a => a.Callsign == callsign);
            Assert.Contains(arrival.SpawnKind, OnFinalKinds);
            Assert.True(arrival.TouchdownSeconds is not null, $"{callsign} did not touch down within {BaselineSeconds} s");
        }
    }

    [Fact]
    public void AbeamPairAtStart_StaggerIsGeometric_LandingOrderBesideIt_NoOvertake()
    {
        ArrivalSpacingReport report = Baseline.Value;
        PairRecord pair = Assert.Single(report.Pairs, p => IsPair(p.A, p.B, Abeam28L, Lead28R));
        RunwayRelationRecord relation = Assert.Single(report.RunwayRelations, r => (r.RunwayA == "KSFO 28L") && (r.RunwayB == "KSFO 28R"));

        Assert.Equal(PairRecord.ParallelKind, pair.Kind);
        Assert.Equal("KSFO 28L", pair.RunwayA);
        Assert.True(pair.MinLongitudinalNm < 0.3, $"min geometric stagger {pair.MinLongitudinalNm:F2} NM");
        Assert.True(pair.MinLandingOrderAtSeconds <= 2, $"min landing-order difference at {pair.MinLandingOrderAtSeconds} s");

        // At the stagger minimum: the geometric difference (both in 28L's frame) and the landing-order difference (each to
        // its own threshold) differ by the along-track offset of the two thresholds.
        var frameA = FinalCourseFrame.From(SfoRunway("28L"));
        var a = new LatLon(pair.PositionsAtMin.A.Lat, pair.PositionsAtMin.A.Lon);
        var b = new LatLon(pair.PositionsAtMin.B.Lat, pair.PositionsAtMin.B.Lon);
        double geometric = frameA.DistanceToThresholdNm(a) - frameA.DistanceToThresholdNm(b);
        double landingOrder = pair.PositionsAtMin.A.DistToThresholdNm - pair.PositionsAtMin.B.DistToThresholdNm;
        Assert.Equal(pair.MinLongitudinalNm, Math.Abs(geometric), 0.01);
        Assert.Equal(Math.Abs(relation.ThresholdOffsetNm), Math.Abs(landingOrder - geometric), 0.05);

        Assert.DoesNotContain(report.Overtakes, e => IsPair(e.Overtaker, e.Overtaken, Abeam28L, Lead28R));
        Assert.DoesNotContain("overtake", pair.FlagReasons);
    }

    [Fact]
    public void WakeOrder_FollowsTheActualLandingOrder_AfterASameRunwaySwap()
    {
        // No same-runway swap can be forced cleanly with SPD here: the closest same-runway spawns are 50 s or more apart and a
        // trailer cannot close that before the leader passes the 5 NM speed gate. So the swap is staged on the tracker from the
        // run's own 28R states: EIN252 (B763, 11 NM at t=0) early behind QXE539 (E75L, 7 NM), then EIN252 near 3.5 NM paired
        // with QXE539 near 4.5 NM.
        var heavy = new List<OnFinalSample>();
        var large = new List<OnFinalSample>();
        Run(
            300,
            engine =>
            {
                foreach (AircraftState a in engine.World.GetSnapshot())
                {
                    if ((a.Phases?.CurrentPhase is FinalApproachPhase) && (a.Phases.AssignedRunway is not null))
                    {
                        (
                            a.Callsign == Heavy28R ? heavy
                            : a.Callsign == Trail28R ? large
                            : null
                        )?.Add(SampleOf(a));
                    }
                }
            }
        );
        OnFinalSample heavyBehind = heavy[0];
        OnFinalSample largeAhead = large[0];
        OnFinalSample heavyAhead = heavy.First(s => s.DistanceNm <= 3.5);
        OnFinalSample largeBehind = large.First(s => s.DistanceNm <= 4.5);
        double heavyLeadsWakeNm = ArrivalClassification.WakeRequiredNm("B763", "E75L");
        Assert.True(heavyLeadsWakeNm > 0);
        Assert.Equal(0, ArrivalClassification.WakeRequiredNm("E75L", "B763"));

        var tracker = new ArrivalPairTracker(PairRecord.InTrailKind, Heavy28R, Trail28R);
        Assert.Null(tracker.Observe(new PairSample(1, heavyBehind, largeAhead)));
        OvertakeEvent? swap = tracker.Observe(new PairSample(2, heavyAhead, largeBehind));

        Assert.NotNull(swap);
        Assert.Equal(Heavy28R, swap.Overtaker);
        Assert.True(swap.SameRunway);
        PairRecord byEndOrder = tracker.ToRecord(3.0, _ => null);
        Assert.Equal((Heavy28R, Trail28R), (byEndOrder.Leader, byEndOrder.Follower));
        Assert.Equal(Heavy28R, byEndOrder.LeaderAtMin);
        Assert.Equal(heavyLeadsWakeNm, byEndOrder.WakeRequiredNm);
        Assert.Contains("below-wake", byEndOrder.FlagReasons);
        Assert.Contains("same-runway-overtake", byEndOrder.FlagReasons);
        PairRecord byTouchdown = tracker.ToRecord(3.0, key => key == Trail28R ? 100 : 200);
        Assert.Equal((Trail28R, Heavy28R), (byTouchdown.Leader, byTouchdown.Follower));
    }

    [Fact]
    public void InTrailPairOn28R_LeaderIsTheCloserAircraft_AndLandsFirst()
    {
        PairRecord pair = Assert.Single(Baseline.Value.Pairs, p => IsPair(p.A, p.B, Lead28R, Trail28R));

        Assert.Equal("in-trail", pair.Kind);
        Assert.Equal(Lead28R, pair.Leader);
        Assert.True(pair.MinLongitudinalNm <= 3.05, $"min in trail {pair.MinLongitudinalNm:F2} NM");
        IReadOnlyList<string> order = Baseline.Value.LandingOrder["KSFO 28R"];
        Assert.Equal([Lead28R, Trail28R], order.Take(2));
    }

    [Fact]
    public void Format_ListsTheInTrailPairRow()
    {
        string text = ArrivalSpacingReportText.Format(Baseline.Value, "S2-SFO-3 | High Intensity  seed 522837118");

        var flaggedInTrail = text.Split('\n')
            .SkipWhile(line => !line.StartsWith("FLAGGED IN-TRAIL (", StringComparison.Ordinal))
            .Skip(1)
            .TakeWhile(line => line.Length > 0)
            .ToList();
        Assert.Contains(
            flaggedInTrail,
            line => line.Contains(Lead28R, StringComparison.Ordinal) && line.Contains(Trail28R, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void CommandedSlowdown_ProducesParallelOvertake()
    {
        CommandResult? slowdown = null;
        ArrivalSpacingReport report = Run(
            600,
            engine =>
            {
                List<AircraftState> snapshot = engine.World.GetSnapshot();
                if ((slowdown is null) && OnFinal(snapshot, DelayedLead28L) && OnFinal(snapshot, DelayedTrail28R))
                {
                    slowdown = engine.SendCommand(DelayedLead28L, "SPD 150");
                }
            }
        );

        Assert.NotNull(slowdown);
        Assert.True(slowdown.Success, slowdown.Message);
        OvertakeEvent overtake = Assert.Single(report.Overtakes, e => IsPair(e.Overtaker, e.Overtaken, DelayedLead28L, DelayedTrail28R));
        Assert.Equal(DelayedTrail28R, overtake.Overtaker);
        Assert.False(overtake.SameRunway);
        PairRecord pair = Assert.Single(report.Pairs, p => IsPair(p.A, p.B, DelayedLead28L, DelayedTrail28R));
        Assert.True(pair.Flagged);
        Assert.Contains("overtake", pair.FlagReasons);
    }
}
