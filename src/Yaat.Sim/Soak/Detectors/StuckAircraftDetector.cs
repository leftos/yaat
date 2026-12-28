using System.Globalization;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier B: an aircraft that makes no progress. A stall is an aircraft in a movement phase
/// (<see cref="StuckAircraftRule.IsMovementPhase"/>) with no ordered stop (<see cref="StuckAircraftRule.IsOrderedStop"/>) that
/// moves less than <see cref="StuckAircraftRule.MovedFt"/> net over <see cref="StuckAircraftRule.StuckAfterSeconds"/>, or over
/// <see cref="StuckAircraftRule.YieldingStuckAfterSeconds"/> when it yielded (an <see cref="AircraftGroundOps.AutoYieldTarget"/>)
/// at any point of the stall, anchored and reset as the rule does. A departure whose chain ends at one holding short of the
/// departure bar of its own runway is queued for departure and exempt: the chain follows each aircraft's yield target (or follow
/// lead), else the ground conflict detector's wait-for edges from it (<see cref="AircraftGroundOps.WaitBlockersLastPass"/>, the
/// blockers its last pass stopped it for), each of which must lead to the bar. An orphaned flight is an airborne
/// aircraft holding its altitude, heading and speed while its distance to the last fix of its route — or, with an empty route
/// and an assigned heading, to its flight-plan destination — keeps rising for <see cref="OrphanAfterSeconds"/>.
/// One condition per aircraft and kind, owned by the callsign; reads the snapshot only.
/// </summary>
public sealed class StuckAircraftDetector(FindingAggregator aggregator) : ISoakDetector
{
    public const string DetectorId = "stuck-aircraft";
    public const double OrphanAfterSeconds = 1200.0;
    public const double OrphanAltitudeBandFt = 100.0;
    public const double OrphanHeadingBandDeg = 5.0;
    public const double OrphanSpeedBandKts = 10.0;
    private const string OrphanPrefix = "orphan|";

    private readonly Dictionary<string, StallTrack> _stalls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OrphanTrack> _orphans = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _open = new(StringComparer.Ordinal);

    public string Id => DetectorId;

    public SoakTier Tier => SoakTier.Progress;

    public void Observe(SoakTickContext ctx)
    {
        Dictionary<string, AircraftState> byCallsign = SoakSnapshot.IndexByCallsign(ctx.Snapshot);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in SoakSnapshot.Ordered(ctx.Snapshot))
        {
            seen.Add(aircraft.Callsign);
            ObserveStall(aircraft, byCallsign, ctx.ElapsedSeconds);
            ObserveOrphan(aircraft, ctx.ElapsedSeconds);
        }

        CloseVanished(seen, ctx.ElapsedSeconds);
    }

    public void Finish(SoakTickContext ctx)
    {
        foreach (string subject in _open)
        {
            aggregator.Close(DetectorId, subject, ctx.ElapsedSeconds);
        }

        _open.Clear();
        _stalls.Clear();
        _orphans.Clear();
    }

    private static string StallMessage(Phase phase, double stalled, string? yieldTarget)
    {
        string cause = yieldTarget is null ? "" : $" while yielding to {yieldTarget}";
        return string.Create(CultureInfo.InvariantCulture, $"{phase.Name}: no net movement for {stalled:F0}s{cause}");
    }

    private static bool StallIsExcused(AircraftState aircraft, Phase? phase, IReadOnlyDictionary<string, AircraftState> byCallsign) =>
        !StuckAircraftRule.IsMovementPhase(phase)
        || StuckAircraftRule.IsOrderedStop(aircraft)
        || GroundWaitChain.IsQueuedForDeparture(aircraft, byCallsign);

    private static bool HasMoved(LatLon anchor, LatLon position) =>
        (GeoMath.DistanceNm(anchor, position) * GeoMath.FeetPerNm) >= StuckAircraftRule.MovedFt;

    private void ObserveStall(AircraftState aircraft, IReadOnlyDictionary<string, AircraftState> byCallsign, double now)
    {
        string subject = aircraft.Callsign;
        Phase? phase = aircraft.Phases?.CurrentPhase;
        if (StallIsExcused(aircraft, phase, byCallsign))
        {
            _stalls.Remove(subject);
            CloseIfOpen(subject, now);
            return;
        }

        string? yieldTarget = aircraft.Ground.AutoYieldTarget;
        if (!_stalls.TryGetValue(subject, out StallTrack? track) || HasMoved(track.Anchor, aircraft.Position))
        {
            _stalls[subject] = new StallTrack(aircraft.Position, now, yieldTarget is not null);
            CloseIfOpen(subject, now);
            return;
        }

        track.YieldedDuringStall |= yieldTarget is not null;
        double stalled = now - track.AnchorAtSeconds;
        double threshold = track.YieldedDuringStall ? StuckAircraftRule.YieldingStuckAfterSeconds : StuckAircraftRule.StuckAfterSeconds;
        if ((stalled >= threshold) && _open.Add(subject))
        {
            Open(subject, aircraft.Callsign, now, StallMessage(phase!, stalled, yieldTarget));
        }
    }

    private void ObserveOrphan(AircraftState aircraft, double now)
    {
        string subject = OrphanPrefix + aircraft.Callsign;
        if (aircraft.IsOnGround || (OrphanReference(aircraft) is not { } reference))
        {
            _orphans.Remove(aircraft.Callsign);
            CloseIfOpen(subject, now);
            return;
        }

        double distanceNm = GeoMath.DistanceNm(aircraft.Position, reference.Position);
        if (!_orphans.TryGetValue(aircraft.Callsign, out OrphanTrack? track) || !track.Holds(aircraft, reference.Name, distanceNm))
        {
            _orphans[aircraft.Callsign] = new OrphanTrack(aircraft, reference.Name, distanceNm, now);
            CloseIfOpen(subject, now);
            return;
        }

        track.LastDistanceNm = distanceNm;
        double rising = now - track.StartedAtSeconds;
        if ((rising >= OrphanAfterSeconds) && _open.Add(subject))
        {
            string message = string.Create(
                CultureInfo.InvariantCulture,
                $"orphaned: {aircraft.Altitude:F0} ft, hdg {aircraft.TrueHeading.Degrees:F0}, {aircraft.IndicatedAirspeed:F0} kt, "
                    + $"{distanceNm:F1} nm from {reference.Name} and rising for {rising:F0}s"
            );
            Open(subject, aircraft.Callsign, now, message);
        }
    }

    /// <summary>
    /// The point the aircraft's distance is measured to, and the name it goes by: the last fix of its route; with an empty
    /// route and an assigned heading (a forgotten vector), its flight-plan destination's airport; null when neither applies.
    /// </summary>
    private static (string Name, LatLon Position)? OrphanReference(AircraftState aircraft)
    {
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        if (route.Count > 0)
        {
            NavigationTarget fix = route[^1];
            return (fix.Name, fix.Position);
        }

        if (
            (aircraft.Targets.AssignedMagneticHeading is null)
            || (NavigationDatabase.Instance.GetAirportPosition(aircraft.FlightPlan.Destination) is not { } airport)
        )
        {
            return null;
        }

        return (aircraft.FlightPlan.Destination, new LatLon(airport.Lat, airport.Lon));
    }

    private void Open(string subject, string callsign, double now, string message) =>
        aggregator.Open(new SoakConditionOpen(DetectorId, subject, callsign, Tier, now, message, null, null));

    private void CloseIfOpen(string subject, double now)
    {
        if (_open.Remove(subject))
        {
            aggregator.Close(DetectorId, subject, now);
        }
    }

    private void CloseVanished(HashSet<string> seen, double now)
    {
        foreach (string callsign in _stalls.Keys.Where(k => !seen.Contains(k)).Order(StringComparer.Ordinal).ToList())
        {
            _stalls.Remove(callsign);
            CloseIfOpen(callsign, now);
        }

        foreach (string callsign in _orphans.Keys.Where(k => !seen.Contains(k)).Order(StringComparer.Ordinal).ToList())
        {
            _orphans.Remove(callsign);
            CloseIfOpen(OrphanPrefix + callsign, now);
        }
    }

    private sealed class StallTrack(LatLon anchor, double anchorAtSeconds, bool yielded)
    {
        public LatLon Anchor { get; } = anchor;

        public double AnchorAtSeconds { get; } = anchorAtSeconds;

        public bool YieldedDuringStall { get; set; } = yielded;
    }

    private sealed class OrphanTrack(AircraftState anchor, string referenceName, double distanceNm, double startedAtSeconds)
    {
        private readonly double _altitudeFt = anchor.Altitude;
        private readonly TrueHeading _heading = anchor.TrueHeading;
        private readonly double _iasKts = anchor.IndicatedAirspeed;

        public double StartedAtSeconds { get; } = startedAtSeconds;

        public double LastDistanceNm { get; set; } = distanceNm;

        /// <summary>Still the same flight state: the same reference point, within every band of the anchor, distance strictly rising.</summary>
        public bool Holds(AircraftState aircraft, string reference, double distance) =>
            string.Equals(reference, referenceName, StringComparison.Ordinal)
            && (Math.Abs(aircraft.Altitude - _altitudeFt) <= OrphanAltitudeBandFt)
            && (aircraft.TrueHeading.AbsAngleTo(_heading) <= OrphanHeadingBandDeg)
            && (Math.Abs(aircraft.IndicatedAirspeed - _iasKts) <= OrphanSpeedBandKts)
            && (distance > LastDistanceNm);
    }
}
