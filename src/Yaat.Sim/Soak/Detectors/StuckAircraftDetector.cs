using System.Globalization;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier B: an aircraft that makes no progress. A stall is an aircraft in a movement phase
/// (<see cref="StuckAircraftRule.IsMovementPhase"/>) with no ordered stop (<see cref="StuckAircraftRule.IsOrderedStop"/>) that
/// moves less than <see cref="StuckAircraftRule.MovedFt"/> net over <see cref="StuckAircraftRule.StuckAfterSeconds"/>, or over
/// <see cref="StuckAircraftRule.YieldingStuckAfterSeconds"/> when it yielded (an <see cref="AircraftGroundOps.AutoYieldTarget"/>)
/// at any point of the stall, anchored and reset as the rule does. A departure whose yield chain (or follow lead) ends at one
/// holding short of the departure bar of its own runway is queued for departure and exempt. An orphaned flight is an airborne
/// aircraft holding its altitude, heading and speed while its distance to the last fix of its route keeps rising for
/// <see cref="OrphanAfterSeconds"/>.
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

    /// <summary>
    /// Whether the end of the aircraft's chain (<see cref="ChainNext"/>, followed through the snapshot) holds short of the
    /// departure bar of the aircraft's own departure runway. A chain that repeats an aircraft is a cycle, never exempt.
    /// </summary>
    private static bool IsQueuedForDeparture(AircraftState aircraft, IReadOnlyDictionary<string, AircraftState> byCallsign)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { aircraft.Callsign };
        AircraftState end = aircraft;
        while ((ChainNext(end) is { } target) && byCallsign.TryGetValue(target, out AircraftState? next))
        {
            if (!visited.Add(next.Callsign))
            {
                return false;
            }

            end = next;
        }

        return !ReferenceEquals(end, aircraft) && DepartsFromBarRunway(aircraft, end);
    }

    /// <summary>
    /// The aircraft it waits on: its <see cref="AircraftGroundOps.AutoYieldTarget"/>, else the lead of its
    /// <see cref="FollowingPhase"/> (the ground conflict detector never limits a follower against its lead chain).
    /// </summary>
    private static string? ChainNext(AircraftState aircraft) =>
        aircraft.Ground.AutoYieldTarget ?? (aircraft.Phases?.CurrentPhase as FollowingPhase)?.TargetCallsign;

    /// <summary>
    /// The chain's end holds short at the bar its taxi route ends at (<see cref="HoldShortReason.DestinationRunway"/>), and that bar's
    /// runway is the stalled aircraft's own departure runway (<see cref="OwnDepartureRunway"/>).
    /// </summary>
    private static bool DepartsFromBarRunway(AircraftState departure, AircraftState end) =>
        (end.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.DestinationRunway, TargetName: { } barRunway } })
        && (OwnDepartureRunway(departure) is { } own)
        && own.Overlaps(RunwayIdentifier.Parse(barRunway));

    /// <summary>
    /// The departure runway of an aircraft taxiing out or following: its phases' runway (<see cref="RunwaySpawnCall.RunwayOf"/>), else,
    /// following with none of its own, the end of the lead's departure bar it takes (<see cref="FollowingPhase.LeadDeparture"/>).
    /// Null in any other phase: an arrival keeps its landing runway assigned through the runway exit and clear-runway phases.
    /// </summary>
    private static RunwayIdentifier? OwnDepartureRunway(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            TaxiingPhase => RunwaySpawnCall.RunwayOf(aircraft)?.Id,
            FollowingPhase following => RunwaySpawnCall.RunwayOf(aircraft)?.Id ?? LeadDepartureRunway(following),
            _ => null,
        };

    private static RunwayIdentifier? LeadDepartureRunway(FollowingPhase following) =>
        following.LeadDeparture is { } lead ? RunwayIdentifier.Parse(lead.RunwayEnd) : null;

    private static string StallMessage(Phase phase, double stalled, string? yieldTarget)
    {
        string cause = yieldTarget is null ? "" : $" while yielding to {yieldTarget}";
        return string.Create(CultureInfo.InvariantCulture, $"{phase.Name}: no net movement for {stalled:F0}s{cause}");
    }

    private static bool StallIsExcused(AircraftState aircraft, Phase? phase, IReadOnlyDictionary<string, AircraftState> byCallsign) =>
        !StuckAircraftRule.IsMovementPhase(phase) || StuckAircraftRule.IsOrderedStop(aircraft) || IsQueuedForDeparture(aircraft, byCallsign);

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
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        if (aircraft.IsOnGround || (route.Count == 0))
        {
            _orphans.Remove(aircraft.Callsign);
            CloseIfOpen(subject, now);
            return;
        }

        NavigationTarget fix = route[^1];
        double distanceNm = GeoMath.DistanceNm(aircraft.Position, fix.Position);
        if (!_orphans.TryGetValue(aircraft.Callsign, out OrphanTrack? track) || !track.Holds(aircraft, fix.Name, distanceNm))
        {
            _orphans[aircraft.Callsign] = new OrphanTrack(aircraft, fix.Name, distanceNm, now);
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
                    + $"{distanceNm:F1} nm from {fix.Name} and rising for {rising:F0}s"
            );
            Open(subject, aircraft.Callsign, now, message);
        }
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

    private sealed class OrphanTrack(AircraftState anchor, string fixName, double distanceNm, double startedAtSeconds)
    {
        private readonly double _altitudeFt = anchor.Altitude;
        private readonly TrueHeading _heading = anchor.TrueHeading;
        private readonly double _iasKts = anchor.IndicatedAirspeed;

        public double StartedAtSeconds { get; } = startedAtSeconds;

        public double LastDistanceNm { get; set; } = distanceNm;

        /// <summary>Still the same flight state: the same last fix, within every band of the anchor, distance strictly rising.</summary>
        public bool Holds(AircraftState aircraft, string fix, double distance) =>
            string.Equals(fix, fixName, StringComparison.Ordinal)
            && (Math.Abs(aircraft.Altitude - _altitudeFt) <= OrphanAltitudeBandFt)
            && (aircraft.TrueHeading.AbsAngleTo(_heading) <= OrphanHeadingBandDeg)
            && (Math.Abs(aircraft.IndicatedAirspeed - _iasKts) <= OrphanSpeedBandKts)
            && (distance > LastDistanceNm);
    }
}
