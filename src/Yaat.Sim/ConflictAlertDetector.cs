using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Yaat.Sim.Data;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;

namespace Yaat.Sim;

/// <summary>
/// Geometric runway approach corridor at an internal-airport runway. STARS suppresses
/// conflict alerts for any track inside such a volume — independent of the track's
/// phase of flight, approach state, or destination. Anchored at <see cref="Threshold"/>
/// and extending out along <see cref="OutboundCourse"/> (the reciprocal of runway heading).
/// </summary>
public record RunwayCorridor(LatLon Threshold, TrueHeading OutboundCourse, double FieldElevationFt);

/// <summary>
/// Bundles per-tick detection parameters for <see cref="ConflictAlertDetector"/>.
/// Build <paramref name="ApproachCorridors"/> via <see cref="ConflictAlertDetector.BuildCorridors"/>.
/// </summary>
public record ConflictAlertContext(HashSet<string> ExistingConflictIds, IReadOnlyList<RunwayCorridor> ApproachCorridors);

/// <summary>Which display's conflict pass is asking <see cref="ConflictAlertDetector.IsPairEligible"/>.</summary>
public enum ConflictAlertPath
{
    /// <summary>The STARS conflict alert pass and its <c>CASUP</c> latch.</summary>
    Stars,

    /// <summary>The ERAM Short-Term Conflict Alert pass, which also raises Mode C intruder alerts.</summary>
    Eram,
}

/// <summary>
/// STARS-style Conflict Alert (CA) detection.
/// Called once per tick after physics. Predicts each aircraft's position 5 seconds
/// into the future and reports pairs whose current or predicted separation violates
/// thresholds, provided separation is not increasing.
/// </summary>
public static class ConflictAlertDetector
{
    private const double PredictionSeconds = 5.0;

    // Standard STARS CA thresholds — applied to all associated tracks regardless of flight rules
    private const double HorizontalNm = 3.0;
    private const double VerticalFt = 1000;

    // Hysteresis thresholds — must exceed these to clear an existing alert
    private const double HysteresisHorizontalNm = 3.3;
    private const double HysteresisVerticalFt = 1100;

    // Final approach suppression zone (anchored at runway threshold)
    private const double ApproachZoneHalfWidthNm = 2.0;
    private const double ApproachZoneLengthNm = 30.0;
    private const double ApproachZoneCeilingAboveGsFt = 1500;

    // Glideslope: tan(3°) * 6076.12 ft/NM ≈ 318 ft/NM
    private const double GlideSlopeFtPerNm = 318.0;

    public record ConflictPair(string CallsignA, string CallsignB, string Id);

    /// <summary>
    /// Detect pairs of aircraft in a separation conflict.
    /// Compares both current and 5-second-predicted separation against thresholds.
    /// Pairs where separation is increasing in both dimensions are suppressed.
    /// </summary>
    public static List<ConflictPair> Detect(List<AircraftState> aircraft, ConflictAlertContext context)
    {
        var results = new List<ConflictPair>();
        List<AircraftState> eligible = FilterEligible(aircraft);

        for (int i = 0; i < eligible.Count; i++)
        {
            for (int j = i + 1; j < eligible.Count; j++)
            {
                AircraftState a = eligible[i];
                AircraftState b = eligible[j];

                if (!IsPairEligible(a, b, context.ApproachCorridors, ConflictAlertPath.Stars))
                {
                    continue;
                }

                string id = MakeConflictId(a.Callsign, b.Callsign);
                bool alreadyInConflict = context.ExistingConflictIds.Contains(id);

                if (IsInConflict(a, b, alreadyInConflict, context))
                {
                    results.Add(new ConflictPair(a.Callsign, b.Callsign, id));
                }
            }
        }

        return results;
    }

    /// <summary>
    /// Build the per-runway approach corridor volumes for a list of internal airports.
    /// Each physical runway emits two corridors (one per runway end) anchored at that
    /// end's threshold and extending along its reciprocal heading. Tries the id as given, then
    /// the airport's navdata canonical id (HNL → PHNL), then "K" + the id (mirrors <c>ApproachGateDatabase</c>).
    /// The result is cached per <see cref="NavigationDatabase"/> instance and airport set, and one read-only instance is
    /// shared across calls and threads.
    /// </summary>
    public static IReadOnlyList<RunwayCorridor> BuildCorridors(IEnumerable<string> internalAirports, NavigationDatabase navDb)
    {
        ConcurrentDictionary<string, IReadOnlyList<RunwayCorridor>> byAirports = CorridorCache.GetValue(navDb, static _ => NewCorridorSet());
        if (internalAirports is IReadOnlyList<string> airportList)
        {
            Span<char> buffer = stackalloc char[CorridorKeyBufferLength];
            if (TryWriteCorridorKey(airportList, buffer, out int length))
            {
                ConcurrentDictionary<string, IReadOnlyList<RunwayCorridor>>.AlternateLookup<ReadOnlySpan<char>> lookup =
                    byAirports.GetAlternateLookup<ReadOnlySpan<char>>();
                if (lookup.TryGetValue(buffer[..length], out IReadOnlyList<RunwayCorridor>? cached))
                {
                    return cached;
                }
            }
        }

        List<string> airports = [.. internalAirports];
        // The factory takes its inputs as an argument: a lambda capturing navDb would allocate its closure on every call, hits too.
        return byAirports.GetOrAdd(
            string.Join(CorridorKeySeparator, airports),
            static (_, inputs) => BuildCorridorList(inputs.Airports, inputs.NavDb),
            (Airports: airports, NavDb: navDb)
        );
    }

    /// <summary>
    /// The corridors already built, by <see cref="NavigationDatabase"/> instance and then by the internal-airport ids joined in
    /// the order given. Corridors derive only from the instance's runways, so a key never goes stale: another instance (a
    /// reload, a test's <see cref="NavigationDatabase.ScopedOverride"/>) is another key, and the table lets go of an instance's
    /// corridors with the instance.
    /// </summary>
    private static readonly ConditionalWeakTable<NavigationDatabase, ConcurrentDictionary<string, IReadOnlyList<RunwayCorridor>>> CorridorCache = [];

    private const char CorridorKeySeparator = ',';

    /// <summary>The longest airport-set key looked up without building its string; a longer one is joined instead.</summary>
    private const int CorridorKeyBufferLength = 256;

    private static ConcurrentDictionary<string, IReadOnlyList<RunwayCorridor>> NewCorridorSet() => new(StringComparer.Ordinal);

    /// <summary>
    /// Writes <paramref name="airports"/> joined by <see cref="CorridorKeySeparator"/> into <paramref name="buffer"/>, the cache
    /// key <see cref="BuildCorridors"/> would build as a string; false when it does not fit.
    /// </summary>
    private static bool TryWriteCorridorKey(IReadOnlyList<string> airports, Span<char> buffer, out int length)
    {
        length = 0;
        for (int i = 0; i < airports.Count; i++)
        {
            int needed = airports[i].Length + ((i > 0) ? 1 : 0);
            if (length + needed > buffer.Length)
            {
                return false;
            }

            if (i > 0)
            {
                buffer[length++] = CorridorKeySeparator;
            }

            airports[i].AsSpan().CopyTo(buffer[length..]);
            length += airports[i].Length;
        }

        return true;
    }

    private static ReadOnlyCollection<RunwayCorridor> BuildCorridorList(List<string> internalAirports, NavigationDatabase navDb)
    {
        var corridors = new List<RunwayCorridor>();
        foreach (string apt in internalAirports)
        {
            IReadOnlyList<RunwayInfo> runways = navDb.GetRunways(apt);
            if ((runways.Count == 0) && navDb.TryResolveAirport(apt, out string canonical))
            {
                runways = navDb.GetRunways(canonical);
            }

            if (runways.Count == 0)
            {
                runways = navDb.GetRunways("K" + apt);
            }

            foreach (RunwayInfo rw in runways)
            {
                corridors.Add(MakeCorridor(rw, rw.Id.End1));
                corridors.Add(MakeCorridor(rw, rw.Id.End2));
            }
        }

        return corridors.AsReadOnly();
    }

    /// <summary>
    /// Deliberately anchored at the pavement threshold, not the landing threshold: the corridor is an
    /// alert-suppression volume, and it has to cover the whole runway surface. Moving it downfield on a
    /// displaced end would leave the pre-threshold pavement outside the corridor, where departures
    /// legitimately roll (AIM 2-3-3.h.2) — and start alerting on them.
    /// </summary>
    private static RunwayCorridor MakeCorridor(RunwayInfo rw, string endDesignator)
    {
        OrientedRunwayEnd oriented = rw.EndFor(endDesignator);
        var outbound = new TrueHeading((oriented.TrueHeading.Degrees + 180.0) % 360.0);
        return new RunwayCorridor(
            Threshold: new LatLon(oriented.ThresholdLatitude, oriented.ThresholdLongitude),
            OutboundCourse: outbound,
            FieldElevationFt: oriented.ElevationFt
        );
    }

    /// <summary>
    /// Pair policy on top of <see cref="IsEligible"/>, shared with <see cref="EramConflictDetector"/>. Live-traffic
    /// shadows: never shadow↔shadow (real pairs are separated by things the sim cannot see — visual, dependent approaches,
    /// MARSA — and inter-source offsets would manufacture continuous alerts); shadow↔simulated only when the shadow is IFR,
    /// not coasting, and not inside an approach corridor. An Unknown-rules shadow never pairs on
    /// <see cref="ConflictAlertPath.Stars"/>; on <see cref="ConflictAlertPath.Eram"/> it pairs only while unowned, so the ERAM
    /// pass can make it a Mode C intruder against a tracked simulated aircraft; an owned one never pairs.
    /// </summary>
    public static bool IsPairEligible(AircraftState a, AircraftState b, IReadOnlyList<RunwayCorridor> corridors, ConflictAlertPath path)
    {
        if (a.IsShadow && b.IsShadow)
        {
            return false;
        }

        AircraftState? shadow =
            a.IsShadow ? a
            : b.IsShadow ? b
            : null;
        if (shadow is null)
        {
            return true;
        }

        return IsShadowPairEligible(shadow, corridors, path);
    }

    /// <summary>
    /// The shadow↔simulated half of <see cref="IsPairEligible"/>: the shadow's flight rules admit it on this path, it is not
    /// coasting, its observation is at most <see cref="ShadowCaMaxSampleAgeSeconds"/> old, and it is outside every corridor.
    /// </summary>
    private static bool IsShadowPairEligible(AircraftState shadow, IReadOnlyList<RunwayCorridor> corridors, ConflictAlertPath path)
    {
        bool uncorrelated = LiveShadowCorrelation.IsUncorrelated(
            shadow.FlightPlan.IsUnknownRules,
            shadow.FlightPlan.HasFlightPlan,
            shadow.Transponder.Code
        );
        bool rulesAdmit = uncorrelated ? IsUncorrelatedShadowAdmitted(shadow, path) : (shadow.FlightPlan.HasFlightPlan && !shadow.FlightPlan.IsVfr);
        return rulesAdmit
            && !shadow.LiveTraffic!.IsCoasting
            && (shadow.LiveTraffic.SecondsSinceSample <= ShadowCaMaxSampleAgeSeconds)
            && !IsInAnyApproachCorridor(shadow, corridors);
    }

    /// <summary>
    /// An uncorrelated shadow (<see cref="LiveShadowCorrelation.IsUncorrelated"/>) is a Mode C intruder candidate on ERAM only,
    /// while unowned. The other side is a simulated aircraft: <see cref="IsPairEligible"/> already refuses every shadow↔shadow
    /// pair. Its correlation decides, not its rules, so a plan-less one on a discrete code counts whether the feed called it
    /// IFR or VFR. STARS keeps it out of conflict alerts.
    /// </summary>
    private static bool IsUncorrelatedShadowAdmitted(AircraftState shadow, ConflictAlertPath path) =>
        (path == ConflictAlertPath.Eram) && (shadow.Track.Owner is null);

    /// <summary>
    /// Oldest observation a shadow may run CA on. Beyond this the dead-reckoned position error rivals the standard
    /// being alerted against (a turn begun after a 50 s-old en-route observation is ≈ 3 nm off the straight-line
    /// projection at 450 kt), so an ERAM shadow — SFDPS delivers ≈ 35–70 s behind the observation — sits out
    /// shadow↔simulated CA. Terminal observation age is delivery latency (≈ 11 s) plus TAIS's selective-publication
    /// gap (p90 ≈ 22 s), so 30 s keeps typical terminal shadows in (≈ 1.3 nm worst-case turn error at 250 kt against
    /// the 3 nm standard) without letting the en-route horizon through.
    /// </summary>
    public const double ShadowCaMaxSampleAgeSeconds = 30;

    private static List<AircraftState> FilterEligible(List<AircraftState> aircraft)
    {
        var eligible = new List<AircraftState>(aircraft.Count);
        foreach (AircraftState ac in aircraft)
        {
            if (IsEligible(ac))
            {
                eligible.Add(ac);
            }
        }

        return eligible;
    }

    /// <summary>
    /// A track is eligible for conflict alerting when it is airborne, associated (Mode C), not CA-inhibited,
    /// and supported. Shared by <see cref="EramConflictDetector"/> so both display types gate identically.
    /// </summary>
    internal static bool IsEligible(AircraftState ac) =>
        !ac.IsOnGround && ac.Transponder.Mode.Equals("C", StringComparison.OrdinalIgnoreCase) && !ac.Stars.IsCaInhibited && !ac.Ghost.IsUnsupported;

    private static (double Lat, double Lon, double Altitude) Predict(AircraftState ac)
    {
        double distNm = ac.GroundSpeed * PredictionSeconds / 3600.0;
        (double lat, double lon) = GeoMath.ProjectPoint(ac.Position, ac.TrueTrack, distNm);
        double altitude = ac.Altitude + (ac.VerticalSpeed * PredictionSeconds / 60.0);
        return (lat, lon, altitude);
    }

    /// <summary>
    /// Separation is increasing if at least one dimension grows and neither shrinks.
    /// Parallel aircraft (separation constant in both dimensions) return false — they
    /// are NOT diverging, so the alert fires.
    /// </summary>
    private static bool IsDiverging(double currentHorizontal, double currentVertical, double predictedHorizontal, double predictedVertical)
    {
        bool neitherShrinks = (predictedHorizontal >= currentHorizontal) && (predictedVertical >= currentVertical);
        bool atLeastOneGrows = (predictedHorizontal > currentHorizontal) || (predictedVertical > currentVertical);
        return neitherShrinks && atLeastOneGrows;
    }

    private static bool IsInConflict(AircraftState a, AircraftState b, bool alreadyInConflict, ConflictAlertContext context)
    {
        double currentHorizontal = GeoMath.DistanceNm(a.Position, b.Position);
        double currentVertical = Math.Abs(a.Altitude - b.Altitude);

        (double predLatA, double predLonA, double predAltA) = Predict(a);
        (double predLatB, double predLonB, double predAltB) = Predict(b);
        double predictedHorizontal = GeoMath.DistanceNm(new LatLon(predLatA, predLonA), new LatLon(predLatB, predLonB));
        double predictedVertical = Math.Abs(predAltA - predAltB);

        // Divergence check: if separation is increasing in both dimensions, no alert
        if (IsDiverging(currentHorizontal, currentVertical, predictedHorizontal, predictedVertical))
        {
            return false;
        }

        if (!ViolatesSeparation(alreadyInConflict, currentHorizontal, currentVertical, predictedHorizontal, predictedVertical))
        {
            return false;
        }

        // Approach corridor suppression: if EITHER track is inside ANY internal-airport
        // runway approach corridor, suppress the alert. STARS doesn't consult phase of
        // flight or active approach — the volumes are purely geometric.
        return !IsInAnyApproachCorridor(a, context.ApproachCorridors) && !IsInAnyApproachCorridor(b, context.ApproachCorridors);
    }

    /// <summary>
    /// An existing alert holds while the current separation is inside the hysteresis box; a new one needs the current
    /// or the predicted separation to violate the thresholds.
    /// </summary>
    private static bool ViolatesSeparation(
        bool alreadyInConflict,
        double currentHorizontal,
        double currentVertical,
        double predictedHorizontal,
        double predictedVertical
    )
    {
        if (alreadyInConflict)
        {
            return (currentHorizontal < HysteresisHorizontalNm) && (currentVertical < HysteresisVerticalFt);
        }

        // Alert if current OR predicted separation violates thresholds
        bool currentViolation = (currentHorizontal < HorizontalNm) && (currentVertical < VerticalFt);
        bool predictedViolation = (predictedHorizontal < HorizontalNm) && (predictedVertical < VerticalFt);
        return currentViolation || predictedViolation;
    }

    private static bool IsInAnyApproachCorridor(AircraftState ac, IReadOnlyList<RunwayCorridor> corridors)
    {
        foreach (RunwayCorridor corridor in corridors)
        {
            if (IsInsideCorridor(ac, corridor))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Geometric containment test: 4 NM wide, 30 NM long along the extended runway
    /// centerline, from field elevation up to glideslope + 1500 ft (3° GS, ~318 ft/NM).
    /// </summary>
    private static bool IsInsideCorridor(AircraftState ac, RunwayCorridor corridor)
    {
        double crossTrack = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, corridor.Threshold, corridor.OutboundCourse));
        if (crossTrack > ApproachZoneHalfWidthNm)
        {
            return false;
        }

        double alongTrack = GeoMath.AlongTrackDistanceNm(ac.Position, corridor.Threshold, corridor.OutboundCourse);
        if (alongTrack < 0 || alongTrack > ApproachZoneLengthNm)
        {
            return false;
        }

        double glideSlopeAltitude = corridor.FieldElevationFt + (alongTrack * GlideSlopeFtPerNm);
        double ceiling = glideSlopeAltitude + ApproachZoneCeilingAboveGsFt;
        return (ac.Altitude >= corridor.FieldElevationFt) && (ac.Altitude <= ceiling);
    }

    /// <summary>
    /// Whether a latched <c>CASUP</c> suppression still holds: both tracks and the pair are still eligible, and the pair is
    /// still inside the hysteresis box an active alert holds in (3.3 nm / 1,100 ft).
    /// </summary>
    public static bool IsSuppressionLatchHeld(AircraftState a, AircraftState b, IReadOnlyList<RunwayCorridor> corridors) =>
        IsEligible(a)
        && IsEligible(b)
        && IsPairEligible(a, b, corridors, ConflictAlertPath.Stars)
        && (GeoMath.DistanceNm(a.Position, b.Position) < HysteresisHorizontalNm)
        && (Math.Abs(a.Altitude - b.Altitude) < HysteresisVerticalFt);

    internal static string MakeConflictId(string callsignA, string callsignB)
    {
        int cmp = string.Compare(callsignA, callsignB, StringComparison.Ordinal);
        string first = cmp <= 0 ? callsignA : callsignB;
        string second = cmp <= 0 ? callsignB : callsignA;
        return $"CA_{first}_{second}";
    }
}
