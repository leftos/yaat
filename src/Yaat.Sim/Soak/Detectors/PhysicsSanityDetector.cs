using System.Globalization;

namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier A: per-aircraft physics sanity. Four conditions per aircraft, each keyed "&lt;kind&gt;|&lt;callsign&gt;" and owned by
/// the callsign: non-finite state in position, altitude, IAS, ground speed or true heading; altitude outside
/// [-1000, 70000] ft; ground speed above 700 kt; and an instant teleport when the aircraft moves further in one second
/// than max(3 * ground speed / 3600, 0.5) NM. The first three stay open while the violation lasts and close the second
/// it clears, reporting the peak excursion or ground speed; the teleport skips first sight, shadows (including the
/// second a shadow is assumed), respawned references, a RepositionCount change (a commanded WARP/WARPG) and a
/// non-finite position. No PeakValue is ever non-finite. Finish closes every open subject at the context's elapsed time.
/// </summary>
public sealed class PhysicsSanityDetector(FindingAggregator aggregator) : ISoakDetector
{
    public const string DetectorId = "physics-sanity";
    public const double MinAltitudeFt = -1000.0;
    public const double MaxAltitudeFt = 70_000.0;
    public const double MaxGroundSpeedKts = 700.0;
    public const double TeleportMinNm = 0.5;
    public const double TeleportSpeedFactor = 3.0;
    private const string NonFiniteKind = "nonfinite";
    private const string AltitudeKind = "altitude";
    private const string SpeedKind = "speed";
    private const string TeleportKind = "teleport";
    private const string AltitudeUnit = "ft";
    private const string SpeedUnit = "kt";
    private const string DistanceUnit = "NM";

    private readonly Dictionary<string, AircraftTrack> _tracks = new(StringComparer.Ordinal);

    public string Id => DetectorId;

    public SoakTier Tier => SoakTier.HardFailure;

    public void Observe(SoakTickContext ctx)
    {
        double now = ctx.ElapsedSeconds;
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in SoakSnapshot.Ordered(ctx.Snapshot))
        {
            present.Add(aircraft.Callsign);
            ObserveAircraft(aircraft, now);
        }

        CloseVanished(present, now);
    }

    public void Finish(SoakTickContext ctx)
    {
        foreach (string callsign in _tracks.Keys.Order(StringComparer.Ordinal).ToList())
        {
            CloseAll(_tracks[callsign], ctx.ElapsedSeconds);
        }

        _tracks.Clear();
    }

    private static string Subject(string kind, string callsign) => $"{kind}|{callsign}";

    private static List<string> NonFiniteFields(AircraftState aircraft)
    {
        var fields = new List<string>();
        AddIfNonFinite(fields, "lat", aircraft.Position.Lat);
        AddIfNonFinite(fields, "lon", aircraft.Position.Lon);
        AddIfNonFinite(fields, "altitude", aircraft.Altitude);
        AddIfNonFinite(fields, "indicated airspeed", aircraft.IndicatedAirspeed);
        AddIfNonFinite(fields, "ground speed", aircraft.GroundSpeed);
        AddIfNonFinite(fields, "true heading", aircraft.TrueHeading.Degrees);
        return fields;
    }

    private static void AddIfNonFinite(List<string> fields, string name, double value)
    {
        if (!double.IsFinite(value))
        {
            fields.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {value}"));
        }
    }

    private static bool CanCheckTeleport(AircraftState aircraft, AircraftTrack track)
    {
        if (!ReferenceEquals(track.Previous, aircraft))
        {
            return false;
        }

        if (aircraft.IsShadow || track.WasShadow || !double.IsFinite(aircraft.GroundSpeed))
        {
            return false;
        }

        if (track.RepositionCount != aircraft.RepositionCount)
        {
            return false;
        }

        return IsFinitePosition(track.Position) && IsFinitePosition(aircraft.Position);
    }

    private static bool IsFinitePosition(LatLon position) => double.IsFinite(position.Lat) && double.IsFinite(position.Lon);

    private void ObserveAircraft(AircraftState aircraft, double now)
    {
        string callsign = aircraft.Callsign;
        bool seenBefore = _tracks.TryGetValue(callsign, out AircraftTrack? track);
        AircraftTrack state = track ?? new AircraftTrack();
        ObserveNonFinite(aircraft, state, now);
        ObserveAltitude(aircraft, state, now);
        ObserveSpeed(aircraft, state, now);
        if (seenBefore)
        {
            ObserveTeleport(aircraft, state, now);
        }

        state.Previous = aircraft;
        state.Position = aircraft.Position;
        state.RepositionCount = aircraft.RepositionCount;
        state.WasShadow = aircraft.IsShadow;
        _tracks[callsign] = state;
    }

    private void ObserveNonFinite(AircraftState aircraft, AircraftTrack track, double now)
    {
        string subject = Subject(NonFiniteKind, aircraft.Callsign);
        List<string> fields = NonFiniteFields(aircraft);
        if (fields.Count == 0)
        {
            CloseIfOpen(subject, track, now);
            return;
        }

        string message = "non-finite " + string.Join(", ", fields);
        OpenOrUpdate(subject, aircraft.Callsign, track, now, new ConditionSample(message, null, null));
    }

    private void ObserveAltitude(AircraftState aircraft, AircraftTrack track, double now)
    {
        string subject = Subject(AltitudeKind, aircraft.Callsign);
        double altitude = aircraft.Altitude;
        if (!double.IsFinite(altitude) || ((altitude >= MinAltitudeFt) && (altitude <= MaxAltitudeFt)))
        {
            CloseIfOpen(subject, track, now);
            return;
        }

        double excursion = Math.Max(altitude - MaxAltitudeFt, MinAltitudeFt - altitude);
        string message = string.Create(CultureInfo.InvariantCulture, $"altitude {altitude:F0} ft");
        OpenOrUpdate(subject, aircraft.Callsign, track, now, new ConditionSample(message, excursion, AltitudeUnit));
    }

    private void ObserveSpeed(AircraftState aircraft, AircraftTrack track, double now)
    {
        string subject = Subject(SpeedKind, aircraft.Callsign);
        double groundSpeed = aircraft.GroundSpeed;
        if (!double.IsFinite(groundSpeed) || (groundSpeed <= MaxGroundSpeedKts))
        {
            CloseIfOpen(subject, track, now);
            return;
        }

        string message = string.Create(CultureInfo.InvariantCulture, $"ground speed {groundSpeed:F0} kt");
        OpenOrUpdate(subject, aircraft.Callsign, track, now, new ConditionSample(message, groundSpeed, SpeedUnit));
    }

    private void ObserveTeleport(AircraftState aircraft, AircraftTrack track, double now)
    {
        if (!CanCheckTeleport(aircraft, track))
        {
            return;
        }

        double displacement = GeoMath.DistanceNm(track.Position, aircraft.Position);
        double groundSpeed = aircraft.GroundSpeed;
        double threshold = Math.Max((TeleportSpeedFactor * groundSpeed) / 3600.0, TeleportMinNm);
        if (!double.IsFinite(displacement) || (displacement <= threshold))
        {
            return;
        }

        string subject = Subject(TeleportKind, aircraft.Callsign);
        string message = string.Create(CultureInfo.InvariantCulture, $"moved {displacement:F2} NM in 1 s at {groundSpeed:F0} kt");
        aggregator.Open(new SoakConditionOpen(DetectorId, subject, aircraft.Callsign, Tier, now, message, DistanceUnit, null));
        aggregator.Update(new SoakConditionUpdate(DetectorId, subject, now, displacement, null, null));
        aggregator.Close(DetectorId, subject, now);
    }

    private void OpenOrUpdate(string subject, string callsign, AircraftTrack track, double now, ConditionSample sample)
    {
        if (!track.OpenSubjects.Add(subject))
        {
            aggregator.Update(new SoakConditionUpdate(DetectorId, subject, now, sample.PeakValue, sample.Message, null));
            return;
        }

        aggregator.Open(new SoakConditionOpen(DetectorId, subject, callsign, Tier, now, sample.Message, sample.PeakUnit, null));
        aggregator.Update(new SoakConditionUpdate(DetectorId, subject, now, sample.PeakValue, sample.Message, null));
    }

    private void CloseIfOpen(string subject, AircraftTrack track, double now)
    {
        if (track.OpenSubjects.Remove(subject))
        {
            aggregator.Close(DetectorId, subject, now);
        }
    }

    private void CloseVanished(HashSet<string> present, double now)
    {
        foreach (string callsign in _tracks.Keys.Where(k => !present.Contains(k)).Order(StringComparer.Ordinal).ToList())
        {
            CloseAll(_tracks[callsign], now);
            _tracks.Remove(callsign);
        }
    }

    private void CloseAll(AircraftTrack track, double now)
    {
        foreach (string subject in track.OpenSubjects.Order(StringComparer.Ordinal).ToList())
        {
            aggregator.Close(DetectorId, subject, now);
        }

        track.OpenSubjects.Clear();
    }

    private readonly record struct ConditionSample(string Message, double? PeakValue, string? PeakUnit);

    private sealed class AircraftTrack
    {
        public AircraftState? Previous { get; set; }

        public LatLon Position { get; set; }

        public int RepositionCount { get; set; }

        public bool WasShadow { get; set; }

        public SortedSet<string> OpenSubjects { get; } = new(StringComparer.Ordinal);
    }
}
