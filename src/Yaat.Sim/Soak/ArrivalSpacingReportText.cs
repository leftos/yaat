using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Soak;

/// <summary>
/// Formats an <see cref="ArrivalSpacingReport"/> as fixed-width text: the header, then ARRIVALS, LANDING ORDER, FLAGGED IN-TRAIL,
/// PARALLEL OVERTAKES and PARALLEL PAIRS. Lines end with "\n" whatever the platform.
/// </summary>
internal static class ArrivalSpacingReportText
{
    /// <summary>The stagger (NM) under which a parallel pair's row is marked "abeam" (information only).</summary>
    public const double AbeamNm = 0.5;

    private static readonly ILogger Log = SimLog.CreateLogger("ArrivalSpacingReportText");
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Formats <paramref name="report"/> under <paramref name="header"/>.</summary>
    /// <param name="report">The report.</param>
    /// <param name="header">The run's header line (scenario and seed).</param>
    /// <returns>The text.</returns>
    public static string Format(ArrivalSpacingReport report, string header)
    {
        var text = new StringBuilder();
        AppendHeaderSection(text, report, header);
        AppendArrivalsSection(text, report.Arrivals);
        AppendLandingOrderSection(text, report.LandingOrder);
        AppendFlaggedInTrailSection(text, report.Pairs);
        AppendParallelOvertakesSection(text, report.Overtakes);
        AppendParallelPairsSection(text, report.Pairs);
        Log.FormattedArrivalsAndPairs(report.Arrivals.Count, report.Pairs.Count);

        return text.ToString();
    }

    private static void AppendHeaderSection(StringBuilder text, ArrivalSpacingReport report, string header)
    {
        text.Append(Inv, $"ARRIVAL SPACING  {header}\n");
        text.Append(
            Inv,
            $"threshold {report.ThresholdNm:F1} NM, final out to {report.MaxFinalNm:F0} NM, sampled every {report.SampleIntervalSeconds} s\n"
        );
    }

    private static void AppendArrivalsSection(StringBuilder text, IReadOnlyList<ArrivalRecord> arrivals)
    {
        AppendTitle(text, "ARRIVALS", arrivals.Count);
        text.Append("callsign     type  cwt wake   h/757 runway     spawn             delay  final@s  final-nm  landed@s  GA\n");
        foreach (ArrivalRecord a in arrivals)
        {
            string delay = a.SpawnDelaySeconds?.ToString(Inv) ?? "-";
            string landed = a.TouchdownSeconds?.ToString("F0", Inv) ?? "-";
            string heavy = a.HeavyOrB757 ? "yes" : "no";
            text.Append(Inv, $"{a.Callsign, -12} {a.Type, -5} {a.Cwt ?? "-", -3} {a.WakeClass, -6} {heavy, -5} {a.Airport + " " + a.Runway, -10} ");
            text.Append(
                Inv,
                $"{a.SpawnKind, -17} {delay, 5} {a.FirstOnFinalSeconds, 8:F0} {a.FirstOnFinalDistanceNm, 9:F1} {landed, 9} {a.GoArounds, 3}\n"
            );
        }
    }

    private static void AppendLandingOrderSection(StringBuilder text, IReadOnlyDictionary<string, IReadOnlyList<string>> landingOrder)
    {
        AppendTitle(text, "LANDING ORDER", landingOrder.Count);
        foreach ((string runway, IReadOnlyList<string> callsigns) in landingOrder)
        {
            text.Append(Inv, $"{runway, -10} {string.Join(", ", callsigns)}\n");
        }
    }

    private static void AppendFlaggedInTrailSection(StringBuilder text, IReadOnlyList<PairRecord> pairs)
    {
        var flagged = pairs.Where(p => (p.Kind == PairRecord.InTrailKind) && p.Flagged).ToList();
        AppendTitle(text, "FLAGGED IN-TRAIL", flagged.Count);
        foreach (PairRecord p in flagged)
        {
            text.Append(Inv, $"{p.Leader, -12} then {p.Follower, -12} {p.RunwayA, -10} min {p.MinLongitudinalNm, 5:F2} NM at {p.AtSeconds, 5:F0} s");
            text.Append(
                Inv,
                $"  wake {p.WakeRequiredNm:F1} NM ({p.LeaderAtMin} leading)  lateral {p.LateralAtMinNm:F2}  {string.Join(",", p.FlagReasons)}\n"
            );
        }
    }

    private static void AppendParallelOvertakesSection(StringBuilder text, IReadOnlyList<OvertakeEvent> overtakes)
    {
        var parallel = overtakes.Where(o => !o.SameRunway).ToList();
        AppendTitle(text, "PARALLEL OVERTAKES", parallel.Count);
        foreach (OvertakeEvent o in parallel)
        {
            string heavy = o.OvertakerHeavyOrB757 ? "  HEAVY/B757" : "";
            text.Append(Inv, $"{o.AtSeconds, 5:F0} s  {o.Overtaker, -12} {o.OvertakerType, -5} {o.OvertakerRunway, -10} passed {o.Overtaken, -12}");
            text.Append(Inv, $" {o.OvertakenRunway, -10} at {o.OvertakerDistToThresholdNm:F1} NM{heavy}\n");
        }
    }

    private static void AppendParallelPairsSection(StringBuilder text, IReadOnlyList<PairRecord> pairs)
    {
        var parallel = pairs
            .Where(p => p.Kind == PairRecord.ParallelKind)
            .OrderBy(p => p.MinLongitudinalNm)
            .ThenBy(p => p.A, StringComparer.Ordinal)
            .ThenBy(p => p.B, StringComparer.Ordinal)
            .ToList();
        AppendTitle(text, "PARALLEL PAIRS", parallel.Count);
        foreach (PairRecord p in parallel)
        {
            string abeam = p.MinLongitudinalNm < AbeamNm ? "  abeam" : "";
            string flags = p.Flagged ? "  " + string.Join(",", p.FlagReasons) : "";
            text.Append(
                Inv,
                $"{p.A, -12} {p.B, -12} {p.RunwayA + "/" + p.RunwayB, -21} stagger {p.MinLongitudinalNm, 5:F2} NM at {p.AtSeconds, 5:F0} s"
            );
            text.Append(Inv, $"  landing order {p.LandingOrderAtMinNm:F2} (min {p.MinLandingOrderNm:F2})");
            text.Append(Inv, $"  lateral {p.LateralAtMinNm:F2}  min lateral {p.MinLateralNm:F2}{abeam}{flags}\n");
        }
    }

    private static void AppendTitle(StringBuilder text, string title, int count)
    {
        text.Append('\n').Append(Inv, $"{title} ({count})\n");
        if (count == 0)
        {
            text.Append("  (none)\n");
        }
    }
}

internal static partial class ArrivalSpacingReportTextLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Formatted {Arrivals} arrivals and {Pairs} pairs")]
    internal static partial void FormattedArrivalsAndPairs(this ILogger logger, int arrivals, int pairs);
}
