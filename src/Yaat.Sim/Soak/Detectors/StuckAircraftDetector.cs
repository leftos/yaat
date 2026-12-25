using System.Globalization;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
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

    /// <summary>The longest chain walked before a departure is judged not queued.</summary>
    private const int MaxChainLength = 64;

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
    /// Whether the aircraft's chain, followed through the snapshot (<see cref="ChainReachesBar"/>), ends at one holding short of the
    /// departure bar of the aircraft's own departure runway (<see cref="OwnDepartureRunway"/>).
    /// </summary>
    private static bool IsQueuedForDeparture(AircraftState aircraft, IReadOnlyDictionary<string, AircraftState> byCallsign) =>
        (OwnDepartureRunway(aircraft) is { } own)
        && ChainReachesBar(aircraft, new ChainWalk(own, byCallsign, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { aircraft.Callsign }, []));

    /// <summary>
    /// Whether the chain from <paramref name="at"/> ends at the bar holder of the walk's runway: through its
    /// <see cref="ChainNext"/> when it has one, else through every wait-for blocker (<see cref="AircraftGroundOps.WaitBlockersLastPass"/>),
    /// each distinct one of which must be that holder or a departure for the same runway and lead on to the holder. A chain that repeats an
    /// aircraft (a cycle), outgrows <see cref="MaxChainLength"/>, names an aircraft not in the snapshot, or ends with no next, is not
    /// queued.
    /// </summary>
    private static bool ChainReachesBar(AircraftState at, ChainWalk walk)
    {
        if (IsBarHolder(at, walk.Runway))
        {
            return true;
        }

        if (walk.Path.Count > MaxChainLength)
        {
            return false;
        }

        if (ChainNext(at) is { } target)
        {
            return walk.ByCallsign.TryGetValue(target, out AircraftState? next) && StepReachesBar(next, walk);
        }

        return (at.Ground.WaitBlockersLastPass is { Count: > 0 } blockers)
            && blockers.Distinct(StringComparer.OrdinalIgnoreCase).All(b => WaitStepReachesBar(b, walk));
    }

    /// <summary>A wait-for hop to <paramref name="blocker"/>: it must be the bar holder or a departure for the walk's runway.</summary>
    private static bool WaitStepReachesBar(string blocker, ChainWalk walk) =>
        walk.ByCallsign.TryGetValue(blocker, out AircraftState? next)
        && (IsBarHolder(next, walk.Runway) || (OwnDepartureRunway(next)?.Overlaps(walk.Runway) ?? false))
        && StepReachesBar(next, walk);

    /// <summary>
    /// Walks on from <paramref name="next"/>: true at once when the walk has already shown it reaches the bar
    /// (<see cref="ChainWalk.Reaches"/>), false when it is already on the walk's path (a cycle).
    /// </summary>
    private static bool StepReachesBar(AircraftState next, ChainWalk walk)
    {
        if (walk.Reaches.Contains(next.Callsign))
        {
            return true;
        }

        if (!walk.Path.Add(next.Callsign))
        {
            return false;
        }

        bool reaches = ChainReachesBar(next, walk);
        walk.Path.Remove(next.Callsign);
        if (reaches)
        {
            walk.Reaches.Add(next.Callsign);
        }

        return reaches;
    }

    /// <summary>
    /// The aircraft it waits on: its <see cref="AircraftGroundOps.AutoYieldTarget"/>, else the lead of its
    /// <see cref="FollowingPhase"/> (the ground conflict detector never limits a follower against its lead chain).
    /// </summary>
    private static string? ChainNext(AircraftState aircraft) =>
        aircraft.Ground.AutoYieldTarget ?? (aircraft.Phases?.CurrentPhase as FollowingPhase)?.TargetCallsign;

    /// <summary>
    /// The aircraft holds short at the bar its taxi route ends at (<see cref="HoldShortReason.DestinationRunway"/>), and that bar's
    /// runway is <paramref name="own"/>, the stalled aircraft's own departure runway.
    /// </summary>
    private static bool IsBarHolder(AircraftState aircraft, RunwayIdentifier own) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.DestinationRunway, TargetName: { } barRunway } })
        && own.Overlaps(RunwayIdentifier.Parse(barRunway));

    /// <summary>
    /// The departure runway of an aircraft taxiing out or following: its phases' runway (<see cref="RunwaySpawnCall.RunwayOf"/>), else,
    /// following with none of its own, the lead's departure bar it latched (<see cref="FollowingPhase.LeadDeparture"/>). A following
    /// aircraft whose flight plan does not depart its airport (<c>FollowingPhase.DepartsFromThisAirport</c>) has none.
    /// Null in any other phase: an arrival keeps its landing runway assigned through the runway exit and clear-runway phases.
    /// </summary>
    private static RunwayIdentifier? OwnDepartureRunway(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            TaxiingPhase => RunwaySpawnCall.RunwayOf(aircraft)?.Id,
            FollowingPhase following when DepartsFromThisAirport(aircraft) => RunwaySpawnCall.RunwayOf(aircraft)?.Id
                ?? LeadDepartureRunway(following),
            _ => null,
        };

    private static bool DepartsFromThisAirport(AircraftState aircraft) =>
        FollowingPhase.DepartsFromThisAirport(aircraft.FlightPlan, aircraft.Ground.Layout?.AirportId ?? aircraft.AirportId);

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

    /// <summary>
    /// One queued-for-departure walk: the stalled aircraft's departure runway, the snapshot, the callsigns on the path, and the
    /// callsigns already shown to reach the bar (only a true result is kept: a false one fails the walk).
    /// </summary>
    private sealed record ChainWalk(
        RunwayIdentifier Runway,
        IReadOnlyDictionary<string, AircraftState> ByCallsign,
        HashSet<string> Path,
        HashSet<string> Reaches
    );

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
