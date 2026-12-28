using System.Globalization;
using System.Text;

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
