using System.Text;
using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

public partial class Yaat4226ConvergingTaxiersKeepTheirFloorTests
{
    private sealed record ProbeRun(string Title, double LeastFt, string LeastAt, double MovedA, double MovedB, string Notes, string Trace);

    /// <summary>Steps: a callsign and its command, "WAIT n", "DEL CCC3", "RESTORE", "SPAWN3".</summary>
    private ProbeRun? ProbeSteps(int seconds, int passesInFull, params string[] steps)
    {
        if (StageMergeStandoff() is not { } s)
        {
            return null;
        }

        SimulationEngine engine = s.Ground.Engine;
        var trace = new StringBuilder();
        var notes = new StringBuilder();
        AircraftState A() => engine.FindAircraft("AAA1")!;
        AircraftState B() => engine.FindAircraft("BBB2")!;
        string Pose(AircraftState ac) =>
            FormattableString.Invariant(
                $"{ac.Callsign} {ac.Position.Lat:F8},{ac.Position.Lon:F8} hdg {ac.TrueHeading.Degrees:F2} gs {ac.GroundSpeed:F2} lim {Kts(ac.Ground.SpeedLimit)} yield {ac.Ground.AutoYieldTarget ?? "-"} {ac.Phases?.CurrentPhase?.Name} stops {string.Join("/", ac.Ground.GoerStopsLastPass?.Select(n => $"{n.Other}@{n.AheadFt:F1}") ?? [])}"
            );
        LatLon a0 = A().Position;
        LatLon b0 = B().Position;
        trace.AppendLine("standoff: " + Pose(A())).AppendLine("standoff: " + Pose(B()));
        trace.AppendLine(GroundConflictDetector.ProbeWay(A(), B())).AppendLine(GroundConflictDetector.ProbeWay(B(), A()));
        double least = GroundOutline.ClearanceBetween(A(), false, B());
        string leastAt = "start";
        int clock = 100;
        int pass = 0;
        string last = "";
        var lines = new List<string>();
        void Run(int n)
        {
            GroundConflictDetector.DebugSink = lines.Add;
            try
            {
                RunSeconds(
                    engine,
                    (clock, clock + n - 1),
                    (second, sub) =>
                    {
                        pass++;
                        double now = GroundOutline.ClearanceBetween(A(), false, B());
                        if (now < least)
                        {
                            least = now;
                            leastAt = $"t={second - 99}.{sub}";
                        }
                        string limits = string.Join(
                            " ; ",
                            lines
                                .Where(l => l.Contains("[ApplyMinLimit]") || l.Contains("[GoerFoul]"))
                                .Select(l => Regex.Replace(l.Trim(), "limit=[0-9.]+ \\(was[^)]*\\)|dist=.*|stops .*", ""))
                        );
                        bool full = pass <= passesInFull;
                        if (full || limits != last || sub == 3 && second % 5 == 0)
                        {
                            trace.AppendLine(FormattableString.Invariant($"-- t={second - 99}.{sub} clearance {now:F3}"));
                            trace.AppendLine("   " + Pose(A())).AppendLine("   " + Pose(B()));
                            trace
                                .AppendLine("   " + GroundConflictDetector.ProbeWay(B(), A()))
                                .AppendLine("   " + GroundConflictDetector.ProbeWay(A(), B()));
                            if (full)
                            {
                                lines.ForEach(l => trace.AppendLine("     " + l));
                            }
                            else
                            {
                                trace.AppendLine("     " + limits);
                            }
                        }

                        last = limits;
                        lines.Clear();
                    }
                );
            }
            finally
            {
                GroundConflictDetector.DebugSink = null;
            }

            clock += n;
        }

        foreach (string step in steps)
        {
            string[] w = step.Split(' ', 2);
            if (w[0] == "WAIT")
            {
                Run(int.Parse(w[1]));
                continue;
            }
            if (w[0] == "DEL")
            {
                engine.DeleteAircraft(w[1], "DEL");
                continue;
            }
            if (w[0] == "RESTORE")
            {
                engine.RestoreFromSnapshot(JsonRoundTrip(engine.CaptureSnapshot()));
                continue;
            }
            if (w[0] == "SPAWN3")
            {
                MergeStage st = MergeStages["B738"];
                GroundNode junction = (GroundNode)s.Ground.Layout.FindIntersectionNode("A", "M1")!;
                string[] p = w[1].Split(' ');
                Arm arm = ArmOf(junction, (p[0], double.Parse(p[1])));
                GroundNode start = arm.Nodes[^2];
                GroundNode end = arm.Nodes[^1];
                TaxiRoute route = TaxiPathfinder.FindRoute(
                    s.Ground.Layout,
                    start.Id,
                    end.Id,
                    AircraftCategory.Piston,
                    WakeTurbulenceData.WakeClassForType("C172", AircraftCategory.Piston)
                )!;
                AircraftState c = AddTaxiing(
                    s.Ground,
                    ("CCC3", "C172"),
                    (start.Position, new TrueHeading(GeoMath.BearingTo(start.Position, end.Position))),
                    route
                );
                c.IndicatedAirspeed = 0;
                trace.AppendLine($"CCC3 {FeetBetween(c.Position, B().Position):F0} ft from BBB2");
                trace.AppendLine("CCC3 HOLD: " + engine.SendCommand("CCC3", "HOLD").Message);
                continue;
            }

            CommandResult r = engine.SendCommand(w[0], w[1]);
            string said = $"{step}: {(r.Success ? "ok" : "REFUSED")} \"{r.Message}\"";
            notes.Append(said).Append(" | ");
            trace.AppendLine("== " + said);
            trace.AppendLine(GroundConflictDetector.ProbeWay(B(), A())).AppendLine(GroundConflictDetector.ProbeWay(A(), B()));
            trace.AppendLine("   announced now: " + (A().Ground.AnnouncedWaitCycle ?? "-") + " / " + (B().Ground.AnnouncedWaitCycle ?? "-"));
        }

        Run(seconds);
        trace.AppendLine("end: " + Pose(A())).AppendLine("end: " + Pose(B()));
        string ann = $"A:{A().Ground.AnnouncedWaitCycle ?? "-"} B:{B().Ground.AnnouncedWaitCycle ?? "-"}";
        string warn = string.Join(" / ", A().PendingWarnings.Concat(B().PendingWarnings));
        trace.AppendLine("end announced " + ann + " warnings " + warn);
        return new ProbeRun(
            string.Join("; ", steps),
            least,
            leastAt,
            FeetBetween(a0, A().Position),
            FeetBetween(b0, B().Position),
            notes + ann,
            trace.ToString()
        );
    }

    private static string Row(ProbeRun r) =>
        FormattableString.Invariant(
            $"ROW | {r.Title} | least {r.LeastFt:F3} at {r.LeastAt} | A moved {r.MovedA:F0} | B moved {r.MovedB:F0} | {r.Notes}"
        );

    [Fact]
    public void Probe_Trace()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 1 })
        {
            GroundConflictDetector.ProbeMode = mode;
            all.AppendLine($"##### MODE {mode}");
            foreach (
                (int seconds, string[] steps) in new (int, string[])[]
                {
                    (30, ["BBB2 TAXI M1 M3"]),
                    (60, ["BBB2 TAXI A"]),
                    (60, ["BBB2 PUSHP M1 A FACE W"]),
                }
            )
            {
                if (ProbeSteps(seconds, 6, steps) is { } r)
                {
                    all.AppendLine(Row(r)).AppendLine(r.Trace);
                }
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    [Fact]
    public void Probe_Siblings()
    {
        var all = new StringBuilder("PROBE\n");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 1, 2 })
        {
            GroundConflictDetector.ProbeMode = mode;
            all.AppendLine($"##### MODE {mode}");
            foreach (
                string[] steps in new string[][]
                {
                    [],
                    ["BBB2 TAXI M1 M3"],
                    ["AAA1 TAXI A M"],
                    ["BBB2 TAXIAUTO 1L"],
                    ["BBB2 TAXIAUTO 28R"],
                    ["AAA1 TAXIAUTO 1L"],
                    ["AAA1 TAXIAUTO 28R"],
                    ["BBB2 RTAXI M1"],
                    ["BBB2 TAXIAUTO 1L", "BBB2 RTAXI M1 A"],
                    ["BBB2 FOLLOWG AAA1"],
                    ["AAA1 FOLLOWG BBB2"],
                    ["SPAWN3 M1 267", "BBB2 FOLLOWG CCC3"],
                    ["SPAWN3 A 193", "BBB2 FOLLOWG CCC3"],
                    ["SPAWN3 M1 267", "AAA1 FOLLOWG CCC3"],
                    ["BBB2 HOLD", "WAIT 5", "BBB2 RES"],
                    ["AAA1 HOLD", "WAIT 5", "AAA1 RES"],
                    ["AAA1 HOLD", "BBB2 HOLD", "WAIT 5", "BBB2 RES"],
                    ["AAA1 HOLD", "BBB2 HOLD", "WAIT 5", "AAA1 RES"],
                    ["AAA1 HOLD", "WAIT 5"],
                    ["BBB2 HOLD", "WAIT 5"],
                    ["BBB2 RES"],
                    ["AAA1 RES"],
                    ["SPAWN3 M1 267", "BBB2 GIVEWAY CCC3", "WAIT 5", "DEL CCC3"],
                    ["SPAWN3 M1 267", "AAA1 GIVEWAY CCC3", "WAIT 5", "DEL CCC3"],
                    ["AAA1 PUSHP A M FACE S"],
                    ["BBB2 PUSHP M1 A FACE W"],
                    ["BBB2 PUSHP M1 A FACE E"],
                    ["BBB2 PUSHP M1 M3 FACE W"],
                    ["AAA1 PUSHP A M1 FACE S"],
                    ["RESTORE x"],
                    ["BBB2 TAXI M1 M3", "RESTORE x"],
                }
            )
            {
                try
                {
                    if (ProbeSteps(60, 0, steps) is { } r)
                    {
                        all.AppendLine(Row(r));
                    }
                }
                catch (Exception e)
                {
                    all.AppendLine($"ROW | {string.Join("; ", steps)} | threw {e.GetType().Name} {e.Message}");
                }
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }

    [Fact]
    public void Probe_Exits()
    {
        var all = new StringBuilder("PROBE\n");
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        List<string> Crossing(string taxiway) =>
            [
                .. ground
                    .Layout.Nodes.Values.Where(n => n.Edges.Any(e => e.TaxiwayName == taxiway))
                    .SelectMany(n => n.Edges.Select(e => e.TaxiwayName))
                    .Where(t => t != taxiway && !t.Contains(' ') && !t.Contains('-') && t.Length <= 4 && t != "RAMP")
                    .Distinct()
                    .OrderBy(t => t, StringComparer.Ordinal),
            ];
        List<string> onA = Crossing("A");
        List<string> onM1 = Crossing("M1");
        all.AppendLine($"A crosses {string.Join(",", onA)}; M1 crosses {string.Join(",", onM1)}");
        int was = GroundConflictDetector.ProbeMode;
        foreach (int mode in new[] { 0, 1 })
        foreach (string who in new[] { "AAA1", "BBB2" })
        {
            GroundConflictDetector.ProbeMode = mode;
            all.AppendLine($"##### MODE {mode}");
            foreach (string cmd in new[] { "TAXI A", "TAXI M1" }.Concat(onA.Select(t => $"TAXI A {t}")).Concat(onM1.Select(t => $"TAXI M1 {t}")))
            {
                try
                {
                    if (ProbeSteps(60, 0, $"{who} {cmd}") is { } r)
                    {
                        all.AppendLine(Row(r));
                    }
                }
                catch (Exception e)
                {
                    all.AppendLine($"ROW | {who} {cmd} | threw {e.GetType().Name} {e.Message}");
                }
            }
        }

        GroundConflictDetector.ProbeMode = was;
        Assert.Fail(all.ToString());
    }
}
