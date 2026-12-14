using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases;

/// <summary>
/// Per-room approach quality tracker. Collects <see cref="ApproachScore"/> objects drained from
/// <see cref="SimulationWorld"/>, computes separation from preceding same-runway traffic, grades
/// each approach, and builds aggregate reports on demand.
/// </summary>
public sealed class ApproachEvaluator
{
    /// <summary>The grade of an approach that never reached the final approach fix: it has no glideslope sample to grade.</summary>
    public const string NoGrade = "n/a";

    private readonly List<StoredApproach> _stored = [];

    // --- Public API ---

    /// <summary>
    /// Records an establishment score with its separation to the closest preceding same-runway aircraft still airborne on
    /// final in <paramref name="snapshot"/>, the world at this establishment tick (see ComputeSeparation).
    /// </summary>
    public void RecordEstablishment(ApproachScore score, List<AircraftState> snapshot)
    {
        double? separation = ComputeSeparation(score, snapshot);
        _stored.Add(new StoredApproach(score, separation));
    }

    /// <summary>
    /// Updates the stored score for the given callsign with the landing timestamp, then
    /// grades the approach and stamps the <see cref="StoredApproach.Grade"/> field.
    /// </summary>
    public void RecordLanding(ApproachScore score)
    {
        StoredApproach? stored = FindSameEstablishment(score) ?? FindStored(score.Callsign, score.RunwayId);
        if (stored is null)
        {
            // Landing received without prior establishment — store it now.
            _stored.Add(new StoredApproach(score, null));
            stored = _stored[^1];
        }

        stored.Score.LandedAtSeconds = score.LandedAtSeconds;

        // A sidestep retargets the active score; after a snapshot restore that is a fresh instance, so the stored one follows it.
        stored.Score.RunwayId = score.RunwayId;

        // After a snapshot restore the landing score is a fresh instance; the grade reads the sample the landing line printed.
        stored.Score.GlideSlopeDeviationAtFafFt = score.GlideSlopeDeviationAtFafFt;
        stored.Score.GlideSlopeDeviationAtInterceptFt = score.GlideSlopeDeviationAtInterceptFt;
        stored.Score.InterceptAltitudeFt = score.InterceptAltitudeFt;
        stored.Score.MinGlideSlopeInterceptAltitudeFt = score.MinGlideSlopeInterceptAltitudeFt;
        stored.Grade = ComputeGrade(stored.Score);
    }

    /// <summary>Builds a complete approach report for the current session.</summary>
    public ApproachReportData BuildReport(double scenarioElapsedSeconds)
    {
        var approaches = _stored.Select(s => new ScoredApproach(s.Score, s.Grade ?? ComputeGrade(s.Score), s.SeparationNm)).ToList();

        List<RunwayStats> runwayStats = BuildRunwayStats(approaches, scenarioElapsedSeconds);
        string overallGrade = ComputeOverallGrade(approaches);

        return new ApproachReportData(approaches, runwayStats, scenarioElapsedSeconds, overallGrade);
    }

    /// <summary>
    /// Formats a one-line establishment broadcast suitable for the terminal panel.
    /// Example: "Established: angle=15°, dist=8.2nm, GS +120ft, 160kts"; an angle judged at least 1° smaller by the runway
    /// number reads "angle=33° (28° by the runway number)".
    /// </summary>
    public static string FormatEstablishmentBroadcast(ApproachScore score)
    {
        string angleStr = $"{score.InterceptAngleDeg:F0}°";
        if ((score.InterceptJudgedAngleDeg is { } judged) && (judged <= score.InterceptAngleDeg - 1.0))
        {
            angleStr += $" ({judged:F0}° by the runway number)";
        }
        string distStr = $"{score.InterceptDistanceNm:F1}nm";
        string gsSign = score.GlideSlopeDeviationFt >= 0 ? "+" : "";
        string gsStr = $"GS {gsSign}{score.GlideSlopeDeviationFt:F0}ft";
        string spdStr = $"{score.SpeedAtInterceptKts:F0}kts";
        string legal = score.IsInterceptAngleLegal && score.IsInterceptDistanceLegal ? "" : " [ILLEGAL]";
        string forced = score.WasForced ? " [FORCED]" : "";
        return $"Established: angle={angleStr}, dist={distStr}, {gsStr}, {spdStr}{legal}{forced}";
    }

    /// <summary>
    /// Formats a one-line landing broadcast suitable for the terminal panel.
    /// Example: "Landed Rwy 28R — Grade: B (GS +180ft above at the FAF)", or "Grade: n/a (GS n/a)" for an approach that never
    /// reached the FAF; a graded intercept adds ", GS +500ft above at the intercept" (or "below").
    /// </summary>
    public static string FormatLandingBroadcast(ApproachScore score)
    {
        string grade = ComputeGrade(score);
        string gsDetail = score.GlideSlopeDeviationAtFafFt is { } gs ? $"GS {gs:+0;-0;0}ft {(gs >= 0 ? "above" : "below")} at the FAF" : "GS n/a";
        if (score.GlideSlopeDeviationAtInterceptFt is { } atIntercept)
        {
            gsDetail += $", GS {atIntercept:+0;-0;0}ft {(atIntercept >= 0 ? "above" : "below")} at the intercept";
        }
        return $"Landed Rwy {RunwayIdentifier.ToDisplayDesignator(score.RunwayId)} — Grade: {grade} ({gsDetail})";
    }

    /// <summary>Clears all stored scores. Called on scenario unload.</summary>
    public void Reset() => _stored.Clear();

    // --- Grading ---

    /// <summary>
    /// Demerit-based grading rubric:
    /// The GS term is the offset at the final approach fix (<see cref="ApproachScore.GlideSlopeDeviationAtFafFt"/>). The intercept
    /// terms are forced +3, an illegal angle +2, an illegal distance +2, and the intercept's altitude against the glideslope
    /// (<see cref="InterceptAltitudeDemerits"/>: more than one dot above +2, more than 100 ft under the minimum glideslope
    /// intercept altitude +2). An approach that never reached the FAF has no GS term: it is graded on the intercept terms when
    /// its intercept altitude was judged and breached, and otherwise gets no letter grade (<see cref="NoGrade"/>).
    /// A — no demerits, GS within ±100 ft
    /// B — no demerits
    /// C — one demerit (GS 300–500 ft off)
    /// D — two demerits (an illegal angle or distance, an intercept above the glideslope or below the minimum, GS over 500 ft)
    /// F — three or more (several violations, or forced)
    /// </summary>
    public static string ComputeGrade(ApproachScore score)
    {
        if (score.GlideSlopeDeviationAtFafFt is not { } gsAtFafFt)
        {
            return (InterceptAltitudeDemerits(score) > 0) ? Letter(InterceptDemerits(score), double.PositiveInfinity) : NoGrade;
        }

        double absGs = Math.Abs(gsAtFafFt);
        return Letter(InterceptDemerits(score) + GlideslopeDemerits(absGs), absGs);
    }

    /// <summary>The letter for <paramref name="demerits"/>; a clean approach is an A only within 100 ft at the FAF.</summary>
    private static string Letter(int demerits, double absGsAtFafFt) =>
        demerits switch
        {
            0 when absGsAtFafFt <= 100 => "A",
            0 => "B",
            1 => "C",
            2 => "D",
            _ => "F",
        };

    /// <summary>Forced +3, illegal angle +2, illegal distance +2, and the intercept's altitude (<see cref="InterceptAltitudeDemerits"/>).</summary>
    private static int InterceptDemerits(ApproachScore score) =>
        (score.WasForced ? 3 : 0)
        + (score.IsInterceptAngleLegal ? 0 : 2)
        + (score.IsInterceptDistanceLegal ? 0 : 2)
        + InterceptAltitudeDemerits(score);

    /// <summary>One dot of glideslope deviation, in degrees.</summary>
    private const double GlideslopeDotDeg = 0.35;

    /// <summary>The least height above the glideslope graded as above it, however close the capture.</summary>
    private const double MinAboveGlideslopeFt = 100.0;

    /// <summary>How far under the minimum glideslope intercept altitude a capture may be before it is graded below it.</summary>
    private const double BelowMinimumToleranceFt = 100.0;

    /// <summary>
    /// 7110.65 5-9-1: the intercept is not above the glideslope nor below the minimum glideslope intercept altitude. More than one
    /// dot (never under 100 ft) above the glideslope at the capture distance +2; more than 100 ft under the chart's minimum +2.
    /// A side with no value is not graded.
    /// </summary>
    private static int InterceptAltitudeDemerits(ApproachScore score)
    {
        double oneDotFt = Math.Max(
            MinAboveGlideslopeFt,
            score.InterceptDistanceNm * GeoMath.FeetPerNm * Math.Tan(GlideslopeDotDeg * Math.PI / 180.0)
        );
        bool above = (score.GlideSlopeDeviationAtInterceptFt is { } deviationFt) && (deviationFt > oneDotFt);
        bool below =
            (score.InterceptAltitudeFt is { } altitudeFt)
            && (score.MinGlideSlopeInterceptAltitudeFt is { } minimumFt)
            && (altitudeFt < minimumFt - BelowMinimumToleranceFt);
        return (above ? 2 : 0) + (below ? 2 : 0);
    }

    /// <summary>GS more than 500 ft off +2, more than 300 ft +1.</summary>
    private static int GlideslopeDemerits(double absGsFt) =>
        (absGsFt > 500) ? 2
        : (absGsFt > 300) ? 1
        : 0;

    // --- Private helpers ---

    /// <summary>
    /// The stored, not yet landed establishment of the approach <paramref name="landing"/> lands from: same callsign, same
    /// establishment time. Looked up before the runway, so a restored copy of a score a sidestep (FinalApproachPhase.RetargetRunway)
    /// moved to another runway lands its own approach, not an earlier unlanded one (a go-around) on that runway. Null when there
    /// is none.
    /// </summary>
    private StoredApproach? FindSameEstablishment(ApproachScore landing)
    {
        for (int i = _stored.Count - 1; i >= 0; i--)
        {
            ApproachScore s = _stored[i].Score;
            if (
                s.Callsign.Equals(landing.Callsign, StringComparison.OrdinalIgnoreCase)
                && (s.LandedAtSeconds is null)
                && (s.EstablishedAtSeconds == landing.EstablishedAtSeconds)
            )
            {
                return _stored[i];
            }
        }

        return null;
    }

    private StoredApproach? FindStored(string callsign, string runwayId)
    {
        for (int i = _stored.Count - 1; i >= 0; i--)
        {
            StoredApproach s = _stored[i];
            if (
                s.Score.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase)
                && s.Score.RunwayId.Equals(runwayId, StringComparison.OrdinalIgnoreCase)
            )
            {
                return s;
            }
        }

        return null;
    }

    /// <summary>
    /// The trailer's in-trail separation: the smallest straight-line distance from its establishment position to each stored
    /// same-runway leader established before it that is still airborne on final at that instant. The snapshot is taken at the
    /// trailer's establishment tick, so a leader counts only when it is in the snapshot, not on the ground, and flying a
    /// final approach or landing phase; a leader that landed, went around or left the snapshot is skipped. Null when none counts.
    /// </summary>
    private double? ComputeSeparation(ApproachScore score, List<AircraftState> snapshot)
    {
        double? minSep = null;

        foreach (StoredApproach stored in _stored)
        {
            if (!stored.Score.RunwayId.Equals(score.RunwayId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (stored.Score.EstablishedAtSeconds >= score.EstablishedAtSeconds)
            {
                continue;
            }

            AircraftState? live = snapshot.FirstOrDefault(a => a.Callsign.Equals(stored.Score.Callsign, StringComparison.OrdinalIgnoreCase));
            if ((live is null) || !IsAirborneOnFinal(live))
            {
                continue;
            }

            double sep = GeoMath.DistanceNm(score.EstablishedLat, score.EstablishedLon, live.Position.Lat, live.Position.Lon);
            if (minSep is null || sep < minSep.Value)
            {
                minSep = sep;
            }
        }

        return minSep;
    }

    /// <summary>A leader still in the arrival stream: airborne and flying its final approach or its landing (the flare).</summary>
    private static bool IsAirborneOnFinal(AircraftState leader) =>
        (!leader.IsOnGround) && (leader.Phases?.CurrentPhase is FinalApproachPhase or LandingPhase);

    private static List<RunwayStats> BuildRunwayStats(List<ScoredApproach> approaches, double scenarioElapsedSeconds)
    {
        var byRunway = new Dictionary<string, List<ScoredApproach>>(StringComparer.OrdinalIgnoreCase);

        foreach (ScoredApproach a in approaches)
        {
            if (!byRunway.TryGetValue(a.Score.RunwayId, out List<ScoredApproach>? list))
            {
                list = [];
                byRunway[a.Score.RunwayId] = list;
            }

            list.Add(a);
        }

        var stats = new List<RunwayStats>();

        foreach ((string? runwayId, List<ScoredApproach>? group) in byRunway)
        {
            var landed = group.Where(a => a.Score.LandedAtSeconds.HasValue).OrderBy(a => a.Score.LandedAtSeconds!.Value).ToList();
            int landingCount = landed.Count;

            double arrivalRatePerHour = 0;
            double averageTimeBetweenSec = 0;

            if (scenarioElapsedSeconds > 0 && landingCount > 0)
            {
                arrivalRatePerHour = landingCount / (scenarioElapsedSeconds / 3600.0);
            }

            if (landed.Count >= 2)
            {
                var intervals = new List<double>();
                for (int i = 1; i < landed.Count; i++)
                {
                    intervals.Add(landed[i].Score.LandedAtSeconds!.Value - landed[i - 1].Score.LandedAtSeconds!.Value);
                }

                averageTimeBetweenSec = intervals.Average();
            }

            double? minSep = null;
            foreach (ScoredApproach a in group)
            {
                if (a.SeparationNm.HasValue && (minSep is null || a.SeparationNm.Value < minSep.Value))
                {
                    minSep = a.SeparationNm;
                }
            }

            stats.Add(new RunwayStats(runwayId, landingCount, arrivalRatePerHour, averageTimeBetweenSec, minSep));
        }

        return stats;
    }

    private static string ComputeOverallGrade(List<ScoredApproach> approaches)
    {
        if (approaches.Count == 0)
        {
            return "N/A";
        }

        // Numeric score: A=4, B=3, C=2, D=1, F=0
        static int GradeValue(string g) =>
            g switch
            {
                "A" => 4,
                "B" => 3,
                "C" => 2,
                "D" => 1,
                _ => 0,
            };

        // An approach with no letter grade (it never reached the FAF) is left out of the average.
        List<ScoredApproach> graded = [.. approaches.Where(a => a.Grade != NoGrade)];
        if (graded.Count == 0)
        {
            return "N/A";
        }

        double avg = graded.Average(a => GradeValue(a.Grade));

        return avg switch
        {
            >= 3.5 => "A",
            >= 2.5 => "B",
            >= 1.5 => "C",
            >= 0.5 => "D",
            _ => "F",
        };
    }

    // --- Inner types ---

    private sealed class StoredApproach(ApproachScore score, double? separationNm)
    {
        public ApproachScore Score { get; } = score;
        public double? SeparationNm { get; } = separationNm;
        public string? Grade { get; set; }
    }
}

// --- Report data models ---

public record ApproachReportData(List<ScoredApproach> Approaches, List<RunwayStats> RunwayStats, double ScenarioElapsedSeconds, string OverallGrade);

public record ScoredApproach(ApproachScore Score, string Grade, double? SeparationNm);

public record RunwayStats(
    string RunwayId,
    int LandingCount,
    double ArrivalRatePerHour,
    double AverageTimeBetweenLandingsSec,
    double? MinSeparationNm
);
