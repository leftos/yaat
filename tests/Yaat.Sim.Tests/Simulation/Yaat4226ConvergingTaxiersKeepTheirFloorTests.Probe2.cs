using System.Text;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

public partial class Yaat4226ConvergingTaxiersKeepTheirFloorTests
{
    private static readonly string[][] GapSteps =
    [
        ["BBB2 TAXI M1 M3"],
        ["BBB2 TAXI A"],
        ["BBB2 FOLLOWG AAA1"],
        ["AAA1 FOLLOWG BBB2"],
        ["AAA1 HOLD", "BBB2 HOLD", "WAIT 5", "BBB2 RES"],
        ["AAA1 HOLD", "BBB2 HOLD", "WAIT 5", "AAA1 RES"],
        ["BBB2 RES"],
        ["AAA1 PUSHP A M FACE S"],
        ["AAA1 PUSHP A M1 FACE S"],
        ["BBB2 PUSHP M1 A FACE W"],
        ["BBB2 PUSHP M1 A FACE W", "WAIT 60", "AAA1 TAXI A"],
        ["BBB2 HOLD", "AAA1 HOLD", "WAIT 5", "BBB2 TAXI M1 M3"],
        ["BBB2 TAXI M1 M3", "RESTORE x"],
    ];

    [Fact]
    public void Probe2_Gaps()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 1, 33, 65, 97, 129, 225, 85, 117 })
        {
            GroundConflictDetector.ProbeMode = mode;
            all.AppendLine($"##### MODE {mode}");
            foreach (string[] steps in GapSteps)
            {
                if (ProbeSteps(90, 0, steps) is { } r)
                {
                    all.AppendLine(Row(r));
                }
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    [Fact]
    public void Probe2_HeadOn()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 97 })
        {
            foreach (string type in new[] { "C172", "B738", "B77W" })
            {
                foreach (double speedKts in new[] { 5.0, 15.0 })
                {
                    GroundConflictDetector.ProbeMode = mode;
                    if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
                    {
                        return;
                    }

                    var junction = (GroundNode)ground.Layout.FindIntersectionNode("A", "M1")!;
                    AircraftState a = SpawnMerging(ground, junction, ("AAA1", type), (new ArmSpot("A", 13.0, 290.0), new ArmSpot("A", 193.0, 300.0)));
                    AircraftState b = SpawnMerging(ground, junction, ("BBB2", type), (new ArmSpot("A", 193.0, 290.0), new ArmSpot("A", 13.0, 300.0)));
                    a.IndicatedAirspeed = speedKts;
                    b.IndicatedAirspeed = speedKts;
                    double least = double.MaxValue;
                    double startFt = GroundOutline.ClearanceBetween(a, false, b);
                    string holds = "";
                    double? firstHeldFt = null;
                    int? restedAt = null;
                    RunSeconds(
                        ground.Engine,
                        (1, 90),
                        (second, _) =>
                        {
                            double ft = GroundOutline.ClearanceBetween(a, false, b);
                            least = Math.Min(least, ft);
                            if ((firstHeldFt is null) && ((a.Ground.SpeedLimit is <= 0.0) || (b.Ground.SpeedLimit is <= 0.0)))
                            {
                                firstHeldFt = ft;
                                holds = FormattableString.Invariant(
                                    $"first held at t={second}: A {Kts(a.Ground.SpeedLimit)} B {Kts(b.Ground.SpeedLimit)}"
                                );
                            }

                            restedAt ??= (a.GroundSpeed <= 0.1) && (b.GroundSpeed <= 0.1) ? second : null;
                        }
                    );
                    all.AppendLine(
                        FormattableString.Invariant(
                            $"ROW | head-on mode {mode} {type} {speedKts} kt | start {startFt:F1} | first hold at clearance {firstHeldFt:F1} {holds} | both at rest t={restedAt} | end clearance {GroundOutline.ClearanceBetween(a, false, b):F2} least {least:F2} | said {a.Ground.AnnouncedWaitCycle ?? "-"}"
                        )
                    );
                }
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    [Fact]
    public void Probe2_Side()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 1, 2, 65, 67 })
        {
            GroundConflictDetector.ProbeMode = mode;
            foreach (double pastFt in new[] { 20.0, 40.0, 60.0, 80.0, 100.0, 120.0, 140.0, 160.0, 180.0 })
            {
                bool full = ((mode is 0 or 67) && (pastFt is 40.0 or 120.0)) || ((mode == 1) && (pastFt == 120.0));
                var trace = new StringBuilder();
                string row = CrosserCase(mode, pastFt, "side", full ? trace : null, 40);
                all.AppendLine(row).Append(trace);
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    [Fact]
    public void Probe2_Crosser()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 1, 9, 73 })
        {
            foreach (string blocker in new[] { "oncoming", "resting" })
            {
                foreach (double shortFt in new[] { 60.0, 90.0, 200.0 })
                {
                    foreach (double pastFt in new[] { 40.0, 100.0 })
                    {
                        GroundConflictDetector.ProbeMode = mode;
                        if ((BuildCrossingStage() is not { } stage) || (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground))
                        {
                            return;
                        }

                        double acrossFt = FeetBetween(stage.Crossing.ApproachBar.Position, stage.Crossing.FarBar.Position);
                        AircraftState crosser = PlaceCrosser(stage, ("XNG1", acrossFt - shortFt), 10.0);
                        AircraftState other = PlaceOncoming(stage, ("TXR2", acrossFt + pastFt), crosser, (blocker == "oncoming") ? 10.0 : 0.0);
                        if (blocker == "resting")
                        {
                            other.Phases = new PhaseList();
                            other.Phases.Add(new Yaat.Sim.Phases.Ground.HoldingInPositionPhase());
                            other.Phases.CurrentPhase!.Status = PhaseStatus.Active;
                        }

                        ground.Engine.World.AddAircraft(crosser);
                        ground.Engine.World.AddAircraft(other);
                        double least = double.MaxValue;
                        string when = "";
                        string restedIn = "";
                        RunSeconds(
                            ground.Engine,
                            (1, 60),
                            (s, sub) =>
                            {
                                double ft = GroundOutline.ClearanceBetween(crosser, false, other);
                                if (ft < least)
                                {
                                    (least, when) = (ft, $"t={s}.{sub}");
                                }

                                if ((restedIn == "") && (crosser.GroundSpeed <= 0.1))
                                {
                                    bool notClear =
                                        (crosser.Phases?.CurrentPhase is Yaat.Sim.Phases.Ground.CrossingRunwayPhase crossing)
                                        && crossing.IsNotClearOfFarMarking(crosser, stage.Layout);
                                    restedIn = $"t={s}.{sub} {crosser.Phases?.CurrentPhase?.Name} clear of far marking: {!notClear}";
                                }
                            }
                        );
                        all.AppendLine(
                            FormattableString.Invariant(
                                $"ROW | crosser mode {mode} {blocker} short {shortFt} past {pastFt} | least {least:F2} at {when} | crosser rested {restedIn} | end gs {crosser.GroundSpeed:F1}/{other.GroundSpeed:F1} {crosser.Phases?.CurrentPhase?.Name}"
                            )
                        );
                    }
                }
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    [Fact]
    public void Probe3_Side()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 2 })
        {
            GroundConflictDetector.ProbeMode = mode;
            foreach (double pastFt in new[] { 120.0, 180.0 })
            {
                var trace = new StringBuilder();
                string row = CrosserCase(mode, pastFt, "side", trace, 40);
                all.AppendLine(row).Append(trace);
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    [Fact]
    public void Probe3_Replay()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        SessionRecording recording = RecordingLoader.Load("TestData/issue1429-sfo-taxi-curve-speed-recording.yaat-bug-report-bundle.zip")!;
        TestVnasData.EnsureInitialized();
        foreach (int mode in new[] { 0, 1, 2, 226 })
        {
            GroundConflictDetector.ProbeMode = mode;
            var engine = new SimulationEngine(RecordingGroundData.Evergreen("probe"), PushPlanStore.CreateShipped());
            GroundConflictDetector.ProbeJudged = 0;
            GroundConflictDetector.ProbeChanged = 0;
            GroundConflictDetector.ProbeTicks = 0;
            var closest = new Dictionary<string, (double Ft, int At)>(StringComparer.Ordinal);
            TimeSpan t0 = Yaat.Sim.Diagnostics.ThreadCpuTime.Current();
            engine.Replay(recording, 0);
            for (int t = 1; t <= 1800; t++)
            {
                engine.ReplayOneSecond();
                List<AircraftState> ground = [.. engine.World.GetSnapshot().Where(ac => ac.IsOnGround)];
                for (int i = 0; i < ground.Count; i++)
                {
                    for (int j = i + 1; j < ground.Count; j++)
                    {
                        if (
                            ((ground[i].GroundSpeed <= 0.1) && (ground[j].GroundSpeed <= 0.1))
                            || (FeetBetween(ground[i].Position, ground[j].Position) > 300.0)
                        )
                        {
                            continue;
                        }

                        double ft = GroundOutline.ClearanceBetween(ground[i], false, ground[j]);
                        string key = $"{ground[i].Callsign}/{ground[j].Callsign}";
                        if ((ft < 5.0) && (!closest.TryGetValue(key, out (double Ft, int At) had) || (ft < had.Ft)))
                        {
                            closest[key] = (ft, t);
                        }
                    }
                }
            }

            TimeSpan cpu = Yaat.Sim.Diagnostics.ThreadCpuTime.Current() - t0;
            double ms = GroundConflictDetector.ProbeTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            all.AppendLine(
                FormattableString.Invariant(
                    $"ROW | replay mode {mode}: cpu {cpu.TotalSeconds:F1} s, judged {GroundConflictDetector.ProbeJudged}, changed {GroundConflictDetector.ProbeChanged}, judging {ms:F0} ms | under 5 ft: {string.Join(", ", closest.Select(c => FormattableString.Invariant($"{c.Key} {c.Value.Ft:F2}@{c.Value.At}")))}"
                )
            );
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    [Fact]
    public void Probe4_StagedClearances()
    {
        var all = new StringBuilder("PROBE\n");
        var lead = new LatLon(37.709154, -122.214694);
        LatLon behind = GeoMath.ProjectPoint(lead, new TrueHeading(36.0), 90.0 / GeoMath.FeetPerNm);
        AircraftFootprint size = AircraftFootprint.FromType("B738");
        double ft = GroundOutline.ClearanceBetween(new PushbackPose(lead, 107.5), size, false, new PushbackPose(behind, 216.0), size);
        all.AppendLine(FormattableString.Invariant($"ROW | SWA863/SWA1182 staged clearance {ft:F2} ft"));
        Assert.Fail(all.ToString());
    }
}
