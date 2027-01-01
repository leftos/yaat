using System.Text;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Diagnostics;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

public partial class Yaat4226ConvergingTaxiersKeepTheirFloorTests
{
    [Fact]
    public void Extra_Crosser()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 1, 8, 9 })
        {
            foreach (double pastFt in new[] { 40.0, 80.0, 120.0, 160.0, 200.0 })
            {
                foreach (string blocker in new[] { "facing", "held", "away", "side" })
                {
                    GroundConflictDetector.ProbeMode = mode;
                    try
                    {
                        all.AppendLine(CrosserCase(mode, pastFt, blocker));
                    }
                    catch (Exception e)
                    {
                        all.AppendLine($"ROW | {mode} {pastFt} {blocker} threw {e.GetType().Name} {e.Message}");
                    }
                }
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    private string CrosserCase(int mode, double pastFt, string blocker, StringBuilder? trace = null, int fromSecond = 0)
    {
        var raw = new List<string>();
        SfoGround ground = SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off)!.Value;
        GroundNode NodeAt((string, string, string) bar)
        {
            AircraftState probe = SfoGroundHarness.SpawnAtHoldShort(ground, "TMP1", "C172", bar);
            GroundNode node = ground.Layout.Nodes.Values.MinBy(n => FeetBetween(n.Position, probe.Position))!;
            ground.Engine.RemoveFromWorld("TMP1");
            return node;
        }

        GroundNode near = NodeAt(("28L", "T", "B"));
        GroundNode far = NodeAt(("28L", "T", "C"));
        GroundNode beyond = NodeAt(("28R", "T", "B"));
        double northDeg = GeoMath.BearingTo(near.Position, far.Position);
        AircraftState crosser = SfoGroundHarness.SpawnAt(ground, "CRS1", "B738", (near, new TrueHeading(northDeg)), new HoldingInPositionPhase());
        CommandResult r = ground.Engine.SendCommand("CRS1", "TAXI T 28R CROSS 28L");
        double onDeg = GeoMath.BearingTo(far.Position, beyond.Position);
        LatLon at = GeoMath.ProjectPoint(far.Position, new TrueHeading(onDeg), pastFt / GeoMath.FeetPerNm);
        TaxiRoute route = TaxiPathfinder.FindRoute(
            ground.Layout,
            beyond.Id,
            far.Id,
            AircraftCategory.Jet,
            WakeTurbulenceData.WakeClassForType("B738", AircraftCategory.Jet)
        )!;
        double noseDeg = blocker switch
        {
            "away" => onDeg,
            "side" => onDeg + 90.0,
            _ => onDeg + 180.0,
        };
        if (blocker == "side")
        {
            at = GeoMath.ProjectPoint(at, new TrueHeading((onDeg + 270.0) % 360.0), 70.0 / GeoMath.FeetPerNm);
        }

        AircraftState b = AddTaxiing(ground, ("BLK2", "B738"), (at, new TrueHeading(noseDeg % 360.0)), route);
        b.IndicatedAirspeed = 0;
        string hold = (blocker is "held" or "away") ? ground.Engine.SendCommand("BLK2", "HOLD").Message ?? "" : "";
        double least = double.MaxValue;
        string when = "";
        var goer = new List<string>();
        string phases = "";
        GroundConflictDetector.DebugSink = l =>
        {
            if (
                l.Contains("[GoerFoul]")
                || l.Contains("mutual")
                || l.Contains("ApplyMinLimit")
                || l.Contains("[Pair]")
                || l.Contains("[Conv")
                || l.Contains("[Clos")
                || l.Contains("[Cross")
            )
            {
                raw.Add(l.Trim());
            }
            if (l.Contains("[GoerFoul]") || l.Contains("mutual") || l.Contains("ApplyMinLimit"))
            {
                string k = System.Text.RegularExpressions.Regex.Replace(l.Trim(), "[0-9.]+(ft|kt)|limit=[0-9.]+|was [0-9.]+", "#");
                if (!goer.Contains(k))
                {
                    goer.Add(k);
                }
            }
        };
        try
        {
            RunSeconds(
                ground.Engine,
                (1, 90),
                (s, sub) =>
                {
                    double ft = GroundOutline.ClearanceBetween(crosser, false, b);
                    if ((trace is not null) && (s >= fromSecond) && (s <= fromSecond + 14))
                    {
                        trace.AppendLine(
                            FormattableString.Invariant(
                                $"t={s}.{sub} clr {ft:F2} | CRS gs {crosser.GroundSpeed:F1} lim {Kts(crosser.Ground.SpeedLimit)} hdg {crosser.TrueHeading.Degrees:F0} | BLK gs {b.GroundSpeed:F1} lim {Kts(b.Ground.SpeedLimit)} hdg {b.TrueHeading.Degrees:F0} {b.Phases?.CurrentPhase?.Name} | {((sub == 0) ? GroundConflictDetector.ProbeWay(b, crosser) : "")} | {string.Join(" ; ", raw)}"
                            )
                        );
                    }

                    raw.Clear();
                    string p = crosser.Phases?.CurrentPhase?.Name ?? "-";
                    if (!phases.EndsWith(p, StringComparison.Ordinal))
                    {
                        phases += ">" + p;
                    }
                    if (ft < least)
                    {
                        least = ft;
                        when = $"t={s}.{sub}";
                    }
                }
            );
        }
        finally
        {
            GroundConflictDetector.DebugSink = null;
        }

        return FormattableString.Invariant(
            $"ROW | mode {mode} past {pastFt} {blocker} | least {least:F2} at {when} | crosser went {FeetBetween(near.Position, crosser.Position):F0} of {FeetBetween(near.Position, far.Position):F0} ft gs {crosser.GroundSpeed:F1} {phases} | blk gs {b.GroundSpeed:F1} moved {FeetBetween(at, b.Position):F0} {b.Phases?.CurrentPhase?.Name} | {r.Success} {r.Message} {hold} | ann {crosser.Ground.AnnouncedWaitCycle ?? "-"} | {string.Join(" ;; ", goer.Take(9))}"
        );
    }

    [Fact]
    public void Cost_Replay()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        SessionRecording recording = RecordingLoader.Load("TestData/issue1429-sfo-taxi-curve-speed-recording.yaat-bug-report-bundle.zip")!;
        TestVnasData.EnsureInitialized();
        foreach (int mode in new[] { 0, 0, 1, 2, 0, 1, 2 })
        {
            GroundConflictDetector.ProbeMode = mode;
            var engine = new SimulationEngine(RecordingGroundData.Evergreen("probe"), PushPlanStore.CreateShipped());
            GroundConflictDetector.ProbeJudged = 0;
            GroundConflictDetector.ProbeChanged = 0;
            GC.Collect();
            TimeSpan t0 = ThreadCpuTime.Current();
            engine.Replay(recording, 1800);
            TimeSpan cpu = ThreadCpuTime.Current() - t0;
            all.AppendLine(
                FormattableString.Invariant(
                    $"ROW | cost mode {mode}: {cpu.TotalSeconds:F2} s CPU, judged {GroundConflictDetector.ProbeJudged}, changed {GroundConflictDetector.ProbeChanged}, aircraft {engine.World.GetSnapshot().Count} on ground {engine.World.GetSnapshot().Count(a => a.IsOnGround)}"
                )
            );
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }
}
