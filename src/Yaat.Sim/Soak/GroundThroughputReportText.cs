using System.Globalization;
using System.Text;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Soak;

/// <summary>Formats a <see cref="GroundThroughputReport"/> as a short table. Lines end with "\n" whatever the platform.</summary>
internal static class GroundThroughputReportText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Formats <paramref name="report"/> under <paramref name="header"/>.</summary>
    /// <param name="report">The report.</param>
    /// <param name="header">The run's header line (scenario and seed).</param>
    /// <returns>The text.</returns>
    public static string Format(GroundThroughputReport report, string header)
    {
        var text = new StringBuilder();
        text.Append(Inv, $"GROUND THROUGHPUT  {header}\nsampled {report.SampledSeconds} s\n");
        AppendMovements(text, report);
        AppendStops(text, report);
        AppendStandstill(text, report);
        AppendBarHolds(text, report);
        AppendGate(text, report);
        return text.ToString();
    }

    private static void AppendMovements(StringBuilder text, GroundThroughputReport report)
    {
        text.Append("\nMOVEMENTS      count  per hour\n");
        AppendCount(text, "departures", report.Departures);
        AppendCount(text, "touchdowns", report.Touchdowns);
        AppendCount(text, "gate-ins", report.GateIns);
    }

    private static void AppendCount(StringBuilder text, string name, ThroughputCount count) =>
        text.Append(Inv, $"{name, -14} {count.Count, 5}  {count.PerHour, 8:F1}\n");

    private static void AppendStops(StringBuilder text, GroundThroughputReport report)
    {
        text.Append(Inv, $"\nSTOPS  median longest {report.MedianLongestStopSeconds:F0} s, longest {report.LongestStopSeconds} s\n");
        foreach ((GroundStopCause cause, int seconds) in report.StoppedSecondsByCause.OrderBy(c => c.Key))
        {
            text.Append(Inv, $"{cause, -20} {seconds, 7} s\n");
        }

        text.Append("\nLONGEST STOPS\ncallsign      start@s  length  taxiway  cause\n");
        foreach (GroundStopRecord stop in report.LongestStops)
        {
            text.Append(Inv, $"{stop.Callsign, -12} {stop.StartSeconds, 8:F0} {stop.LengthSeconds, 7}  {stop.Taxiway ?? "-", -7}  {stop.Cause}\n");
        }
    }

    private static void AppendStandstill(StringBuilder text, GroundThroughputReport report)
    {
        text.Append(Inv, $"\nSTUCK AT THE END  stopped {GroundStandstill.StuckAtEndSeconds} s or more: {report.StuckAtEnd.Count}\n");
        if (report.StuckAtEnd.Count > 0)
        {
            text.Append("callsign      length  taxiway  cause                 waits for / circle / phase\n");
        }

        foreach (StuckAircraftRecord stuck in report.StuckAtEnd)
        {
            text.Append(Inv, $"{stuck.Callsign, -12} {stuck.StoppedSeconds, 7}  {stuck.Taxiway ?? "-", -7}  {stuck.Cause, -20}  ");
            text.Append(Inv, $"{Names(stuck.WaitsFor)} / {Names(stuck.CircleMembers)} / {stuck.Phase ?? "-"}\n");
        }

        text.Append(Inv, $"\nCIRCLES OF WAITS  every member stopped {GridlockDetector.GridlockAfterSeconds:F0} s or more: {report.Circles.Count}\n");
        foreach (WaitCircle circle in report.Circles)
        {
            text.Append(Inv, $"{KindName(circle.Kind), -5}  {string.Join(" -> ", circle.Members.Append(circle.Members[0]))}\n");
        }
    }

    private static string KindName(WaitCircleKind kind) =>
        kind switch
        {
            WaitCircleKind.Alley => "alley",
            WaitCircleKind.Stand => "stand",
            WaitCircleKind.Other => "other",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no name for this kind of circle"),
        };

    private static string Names(IReadOnlyList<string> callsigns) => callsigns.Count == 0 ? "-" : string.Join(", ", callsigns);

    private static void AppendBarHolds(StringBuilder text, GroundThroughputReport report)
    {
        int longest = report.BarHolds.Select(h => h.LengthSeconds).DefaultIfEmpty(0).Max();
        text.Append(Inv, $"\nHOLDS AT AN EXPLICIT BAR  {report.BarHolds.Count}, longest {longest} s\n");
        if (report.BarHolds.Count > 0)
        {
            text.Append("callsign      start@s  length  target\n");
        }

        foreach (BarHoldRecord hold in report.BarHolds)
        {
            text.Append(Inv, $"{hold.Callsign, -12} {hold.StartSeconds, 8:F0} {hold.LengthSeconds, 7}  {hold.Target ?? "-"}\n");
        }
    }

    private static void AppendGate(StringBuilder text, GroundThroughputReport report)
    {
        text.Append("\nGATE DELAY  departed  median s  longest s\n");
        AppendDelay(text, "AI", report.AiDrivenGateDelay);
        AppendDelay(text, "preset", report.PresetGateDelay);
        text.Append(Inv, $"still at the gate {report.StillAtGate}\n");
    }

    private static void AppendDelay(StringBuilder text, string name, GateDelayStats stats) =>
        text.Append(Inv, $"{name, -11} {stats.Aircraft, 8}  {stats.MedianSeconds, 8:F0}  {stats.LongestSeconds, 9:F0}\n");
}
