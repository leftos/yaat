using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Spine;
using Yaat.Sim.Training;

namespace Yaat.Sim.Simulation;

// Shadow aircraft from the live feed -- samples, beacon tracking and runway-use latching.
public sealed partial class SimulationEngine
{
    /// <summary>
    /// Applies a live-traffic sample to the named shadow, creating it from <paramref name="spawnState"/>
    /// when it does not exist yet, and records the action. Call from pre-physics of the current second
    /// (<see cref="TickLiveTrafficSync"/> does) so the recorded second matches the pre-tick replay placement. Returns
    /// false when nothing changed: the sample is stale, the aircraft has been assumed, or it is unknown
    /// and no spawn state was given.
    /// </summary>
    public bool ApplyLiveTrafficSample(string callsign, LiveTrafficSample sample, AircraftSnapshotDto? spawnState)
    {
        bool spawned = false;
        AircraftState? ac = World.FindAircraft(callsign);
        if (ac is null)
        {
            if (spawnState is null)
            {
                _logger.LiveSampleForUnknownAircraftWithout(callsign);
                return false;
            }

            ac = SpawnShadow(spawnState);
            spawned = true;
        }

        if (!ac.IsShadow)
        {
            return false;
        }

        uint codeBefore = spawned ? 0 : ac.Transponder.Code;
        if (!spawned && !LiveTrafficKinematics.Apply(ac, sample))
        {
            return false;
        }

        double now = Scenario?.ElapsedSeconds ?? 0;
        ac.LiveTraffic!.AppliedAtSimSeconds = now;
        LiveTrafficKinematics.Resync(ac, now, World.Weather, World.MagneticModelDateUtc);
        if (spawned)
        {
            EvaluateSurfaceMembership(ac);
        }

        if (Scenario is not null)
        {
            LiveTrafficOwnerResolver.Apply(ac, sample, Scenario);
        }

        ApplyLiveTrafficFlightRules(ac, sample);
        TrackShadowBeacon(codeBefore, ac.Transponder.Code);
        RecordAction(new RecordedLiveTrafficSample(now, callsign, sample, spawned ? spawnState : null));
        return true;
    }

    /// <summary>
    /// Takes the feed's flight rules (<see cref="LiveTrafficSample.FlightRules"/>) onto the shadow's plan, unless the sample
    /// says nothing, they already match, or a controller amended the shadow's rules in the room
    /// (<see cref="AircraftLiveTraffic.FlightRulesAmended"/>). A single filed altitude is re-kinded with them: the VFR kind for
    /// VFR, the plain kind for IFR and Unknown (only the VFR kind draws a VFR marker); only a plain single altitude changes
    /// kind (<see cref="AircraftFlightPlan.ApplyFlightRulesRekindingAltitude"/>): a block, VFR-on-top, above or fix-qualified
    /// altitude keeps its form, and the ERAM assigned altitude survives. Shared by the live and replay apply paths so a
    /// replay reproduces the rules.
    /// </summary>
    private static void ApplyLiveTrafficFlightRules(AircraftState ac, LiveTrafficSample sample)
    {
        string? rules = sample.FlightRules;
        if (
            (rules is null)
            || (ac.LiveTraffic is { FlightRulesAmended: true })
            || rules.Equals(ac.FlightPlan.FlightRules, StringComparison.OrdinalIgnoreCase)
        )
        {
            return;
        }

        ac.FlightPlan.ApplyFlightRulesRekindingAltitude(rules);
    }

    /// <summary>
    /// A shadow squawks whatever the feed reports, so the pool must learn each code it adopts (a simulated
    /// aircraft must never be issued a real one) and forget the code it gave up — on spawn, on every change,
    /// and on removal.
    /// </summary>
    private void TrackShadowBeacon(uint before, uint after)
    {
        if (before == after)
        {
            return;
        }

        if (before != 0)
        {
            BeaconCodePool.Release(before);
        }

        if (after != 0)
        {
            BeaconCodePool.MarkUsed(after);
        }
    }

    /// <summary>
    /// Per-second runway-use observer for shadows on the room's primary airport (else the shadow's destination / departure
    /// airport, so a satellite-field landing is seen too): the edge from airborne
    /// <see cref="RunwayUseKind.Landing"/> to <see cref="RunwayUseKind.OnSurface"/> is a landing, stamped
    /// <see cref="CompletionReason.Landed"/> so the later feed removal records a completion. It also writes each shadow's
    /// <see cref="AircraftState.LastRunwayUse"/> (<see cref="RecordShadowRunwayUse"/>), which no phase writes for it.
    /// A once-a-second post-physics spine step, so it runs live and on replay.
    /// </summary>
    public void TickLiveTrafficRunwayUse()
    {
        IReadOnlyList<RunwayInfo> runways = RunwayOccupancy.AirportRunways(Scenario?.PrimaryAirportId);
        AirportGroundLayout? layout = World.GroundLayout;
        foreach (AircraftState ac in World.GetSnapshot())
        {
            if (ac.LiveTraffic is not { } lt)
            {
                continue;
            }

            RunwayUse? use =
                RunwayOccupancy.ClassifyBest(ac, runways, layout)
                ?? RunwayOccupancy.ClassifyBest(ac, RunwayOccupancy.AirportRunways(ac.FlightPlan.Destination), layout)
                ?? RunwayOccupancy.ClassifyBest(ac, RunwayOccupancy.AirportRunways(ac.FlightPlan.Departure), layout);
            ObserveShadowRunwayUse(ac, lt, use);
        }
    }

    /// <summary>One second of one shadow: its landing latch, its recorded use, then the latches the next second reads.</summary>
    private void ObserveShadowRunwayUse(AircraftState ac, AircraftLiveTraffic lt, RunwayUse? use)
    {
        double now = Scenario?.ElapsedSeconds ?? 0;
        bool hadLanded = lt.LandedOnRunway;
        bool touchedDown = LatchLanding(ac, lt, use?.Kind);
        SettleLanding(ac, lt, use, now);
        var seen = new ShadowRunwaySighting(use, touchedDown, hadLanded, now, Scenario?.PrimaryAirportId);
        RecordShadowRunwayUse(ac, lt, seen);
        LatchCameFromTheAir(ac, lt, use, now);
        LatchDeparture(ac, lt);
        LatchRunwayUse(ac, lt, seen);
    }

    /// <summary>What this second's runway use leaves for the next: its kind, and the runway the other latches refer to.</summary>
    private static void LatchRunwayUse(AircraftState ac, AircraftLiveTraffic lt, ShadowRunwaySighting seen)
    {
        if (seen.Use is not { } use)
        {
            lt.LastRunwayUse = null;
            return;
        }

        lt.LastRunwayUse = (lt.LandedOnRunway && (use.Kind == RunwayUseKind.Departing)) ? RunwayUseKind.OnSurface : use.Kind;
        if (!HoldsAnotherRunway(ac, lt, seen, use.Runway))
        {
            lt.LatchedRunwayAirport = use.Runway.AirportId;
            lt.LatchedRunwayDesignator = use.Runway.Designator;
        }
    }

    /// <summary>
    /// A takeoff roll, or a landing latched before this second, is under way on another runway: this one is only passed over, on
    /// the way along that runway or beyond its end.
    /// </summary>
    private static bool HoldsAnotherRunway(AircraftState ac, AircraftLiveTraffic lt, ShadowRunwaySighting seen, RunwayInfo runway)
    {
        if (ac.LastRunwayUse is { AirborneAtSeconds: null } roll)
        {
            return !IsUseOf(roll, runway);
        }

        bool stillLanded = lt.LandedOnRunway && seen.HadLanded && !seen.TouchedDown;
        return stillLanded && (LiveTrafficLatchedRunway(lt) is { } latched) && !GateTraffic.IsSamePavement(latched, runway);
    }

    /// <summary>
    /// The landing edge: on a runway's surface after flying low over it, or after coming from the air
    /// (<see cref="AircraftLiveTraffic.CameFromTheAir"/>). The first is stamped as landed at once. The second may still be in the
    /// air, since a surface report says "on the ground" well above the field, so its stamp waits (<see cref="SettleLanding"/>).
    /// </summary>
    private bool LatchLanding(AircraftState ac, AircraftLiveTraffic lt, RunwayUseKind? kind)
    {
        if (!ac.IsOnGround || (kind is not (RunwayUseKind.OnSurface or RunwayUseKind.Departing)))
        {
            return false;
        }

        bool flewOverTheRunway = lt.LastRunwayUse == RunwayUseKind.Landing;
        if (!flewOverTheRunway && (!lt.CameFromTheAir || !IsPositionTrusted(lt)))
        {
            return false;
        }

        lt.LandedOnRunway = true;
        lt.CameFromTheAir = false;
        if (flewOverTheRunway)
        {
            StampLanded(ac);
        }

        return true;
    }

    /// <summary>
    /// Ends the landing latch once the shadow is airborne again, or slow and off the pavement (<see cref="SettleSlowShadow"/>).
    /// Fast and off it, it is on a high-speed exit or past the runway end in a touch-and-go still flagged on the ground.
    /// </summary>
    private void SettleLanding(AircraftState ac, AircraftLiveTraffic lt, RunwayUse? use, double nowSeconds)
    {
        if (!IsPositionTrusted(lt))
        {
            return;
        }

        if (!ac.IsOnGround)
        {
            lt.LandedOnRunway = false;
        }
        else if (IsSlowOnGround(ac))
        {
            SettleSlowShadow(ac, lt, use, nowSeconds);
        }
    }

    /// <summary>
    /// A landed shadow that has slowed is stamped as landed. So is one that slows just after a recorded liftoff: it never left,
    /// an airborne sample over the runway only read so, and the use is cleared.
    /// </summary>
    private void SettleSlowShadow(AircraftState ac, AircraftLiveTraffic lt, RunwayUse? use, double nowSeconds)
    {
        if (RecentLiftoff(ac, nowSeconds) is not null)
        {
            ac.LastRunwayUse = null;
            lt.LandedOnRunway = true;
        }

        if (!lt.LandedOnRunway)
        {
            return;
        }

        StampLanded(ac);
        if (use is null)
        {
            lt.LandedOnRunway = false;
        }
    }

    /// <summary>The roll→airborne edge; dropped back on the ground or past the departure window.</summary>
    private static void LatchDeparture(AircraftState ac, AircraftLiveTraffic lt)
    {
        if ((lt.LastRunwayUse == RunwayUseKind.Departing) && !ac.IsOnGround)
        {
            lt.DepartedOnRunway = true;
        }
        else if (lt.DepartedOnRunway && (ac.IsOnGround || !StillInDepartureWindow(ac, lt)))
        {
            lt.DepartedOnRunway = false;
        }
    }

    private void StampLanded(AircraftState ac)
    {
        if (ac.CompletionReason == CompletionReason.Active)
        {
            ac.CompletionReason = CompletionReason.Landed;
            ac.CompletedAtSeconds = Scenario?.ElapsedSeconds;
            _logger.LiveLandedAt(ac.Callsign, Scenario?.PrimaryAirportId);
        }
    }

    /// <summary>
    /// Sets <see cref="AircraftLiveTraffic.CameFromTheAir"/> while the shadow is airborne, or fast and off every runway's
    /// pavement. A takeoff roll, a landing already latched and a liftoff just recorded each explain the same picture and leave it
    /// off, as does slowing down on the ground.
    /// </summary>
    private static void LatchCameFromTheAir(AircraftState ac, AircraftLiveTraffic lt, RunwayUse? use, double nowSeconds)
    {
        if (!IsPositionTrusted(lt))
        {
            return;
        }

        bool rolling = ac.LastRunwayUse is { AirborneAtSeconds: null };
        if (rolling || lt.LandedOnRunway || IsSlowOnGround(ac) || (RecentLiftoff(ac, nowSeconds) is not null))
        {
            lt.CameFromTheAir = false;
        }
        else if (!ac.IsOnGround || (use is null))
        {
            lt.CameFromTheAir = true;
        }
    }

    /// <summary>On the ground by the feed's flag and slower than any takeoff roll or landing rollout is told by.</summary>
    private static bool IsSlowOnGround(AircraftState ac) => ac.IsOnGround && (ac.GroundSpeed < RunwayOccupancy.DepartingMinGroundSpeedKts);

    /// <summary>The track is not coasting, nor silent too long for its dead-reckoned position to say what the aircraft does.</summary>
    private static bool IsPositionTrusted(AircraftLiveTraffic lt) =>
        !lt.IsCoasting && (lt.DeliverySilenceSeconds <= LiveTrafficKinematics.GroundAccelerationMaxSilenceSeconds);

    /// <summary>The recorded use whose liftoff is newer than <see cref="SameDepartureSeconds"/>; null for none.</summary>
    private static LastRunwayUse? RecentLiftoff(AircraftState ac, double nowSeconds) =>
        (ac.LastRunwayUse is { AirborneAtSeconds: { } airborneAt } use) && ((nowSeconds - airborneAt) < SameDepartureSeconds) ? use : null;

    private static bool LiftedOffLately(AircraftState ac, string airportId, double nowSeconds) =>
        (RecentLiftoff(ac, nowSeconds) is { } use) && NavigationDatabase.AirportIdsMatch(use.AirportId, airportId);

    /// <summary>What the runway-use observer saw of one shadow this second.</summary>
    /// <param name="Use">The runway use classified now; null for none.</param>
    /// <param name="TouchedDown">This second is the landing→surface edge.</param>
    /// <param name="HadLanded">The landing latch as it stood before this second.</param>
    /// <param name="NowSeconds">Scenario seconds now.</param>
    /// <param name="PrimaryAirportId">The room's primary airport; null for none.</param>
    private readonly record struct ShadowRunwaySighting(
        RunwayUse? Use,
        bool TouchedDown,
        bool HadLanded,
        double NowSeconds,
        string? PrimaryAirportId
    );

    /// <summary>Longest one pass over a runway and its departure window lasts: a use this recent is of the departure seen now.</summary>
    private const double SameDepartureSeconds = 120.0;

    /// <summary>A drop below an earlier sample that reads as a descent: one step of the feed's altitude quantisation.</summary>
    private const double DescentStepFt = 100.0;

    /// <summary>
    /// Writes a shadow's <see cref="AircraftState.LastRunwayUse"/> from what the observer saw: a takeoff roll on the surface, its
    /// liftoff, a touch-and-go's liftoff, a departure or go-around first seen airborne, and nothing for a full-stop landing or a
    /// rejected takeoff, which clear it. A coasting track, or one silent too long to trust its position, neither creates nor
    /// changes a use; only the landing edge clears one. No runway operation is counted and the pose is left as the feed gave it.
    /// </summary>
    private static void RecordShadowRunwayUse(AircraftState ac, AircraftLiveTraffic lt, ShadowRunwaySighting seen)
    {
        if (seen.TouchedDown)
        {
            ac.LastRunwayUse = null;
            return;
        }

        if (!IsPositionTrusted(lt))
        {
            return;
        }

        if (ac.IsOnGround)
        {
            RecordShadowOnSurface(ac, lt, seen);
        }
        else
        {
            RecordShadowAirborne(ac, lt, seen);
        }
    }

    /// <summary>
    /// On the ground by the flag. A landed shadow makes no roll, but one flying past the runway end has lifted off again: its
    /// liftoff is recorded with no roll, and again when the flag turns. Any other opens a roll or goes on with the open one.
    /// </summary>
    private static void RecordShadowOnSurface(AircraftState ac, AircraftLiveTraffic lt, ShadowRunwaySighting seen)
    {
        if (lt.LandedOnRunway)
        {
            if ((ac.LastRunwayUse is null) && (LiveTrafficLatchedRunway(lt) is { } landedOn) && IsFastPastTheEnd(ac, landedOn))
            {
                GroundFrame.RecordRunwayUse(ac, landedOn, null, seen.NowSeconds, null);
            }
        }
        else if (ac.LastRunwayUse is { AirborneAtSeconds: null } open)
        {
            ContinueRoll(ac, open, seen);
        }
        else
        {
            OpenRoll(ac, seen);
        }
    }

    /// <summary>
    /// A roll that ends stopped, or slow and off its runway, was rejected. Fast and off its runway it may be past the end and
    /// climbing, still flagged on the ground, so the use stays open until the flag turns.
    /// </summary>
    private static void ContinueRoll(AircraftState ac, LastRunwayUse open, ShadowRunwaySighting seen)
    {
        bool onItsRunway = (seen.Use is { } current) && IsUseOf(open, current.Runway);
        if (onItsRunway)
        {
            if (ac.GroundSpeed <= RunwayOccupancy.StoppedGroundSpeedKts)
            {
                ac.LastRunwayUse = null;
            }
        }
        else if (IsSlowOnGround(ac))
        {
            ac.LastRunwayUse = null;
            OpenRoll(ac, seen);
        }
    }

    /// <summary>
    /// A roll starts an open use (no liftoff yet). A flag that turns back to the ground just after a liftoff starts none.
    /// </summary>
    private static void OpenRoll(AircraftState ac, ShadowRunwaySighting seen)
    {
        if ((seen.Use is { Kind: RunwayUseKind.Departing } departing) && !LiftedOffLately(ac, departing.Runway.AirportId, seen.NowSeconds))
        {
            // Where the roll began is unknown: the roll is seen some way down the runway.
            GroundFrame.RecordRunwayUse(ac, departing.Runway, seen.NowSeconds, null, null);
        }
    }

    /// <summary>Beyond the runway's far end at a speed no taxi reaches, still on its heading and near its extended centreline.</summary>
    private static bool IsFastPastTheEnd(AircraftState ac, RunwayInfo runway) =>
        !IsSlowOnGround(ac)
        && (GeoMath.AbsBearingDifference(ac.TrueTrack.Degrees, runway.TrueHeading.Degrees) <= RunwayOccupancy.SurfaceAxisToleranceDeg)
        && (CrossTrackNm(ac, runway) <= RunwayOccupancy.ShortFinalCrossTrackNm)
        && (GeoMath.AlongTrackDistanceNm(ac.Position, new LatLon(runway.EndLatitude, runway.EndLongitude), runway.TrueHeading) > 0);

    /// <summary>Airborne: an open roll lifts off now; after a landing it is a touch-and-go, with no roll; else see the unseen case.</summary>
    private static void RecordShadowAirborne(AircraftState ac, AircraftLiveTraffic lt, ShadowRunwaySighting seen)
    {
        if (ac.LastRunwayUse is { AirborneAtSeconds: null } roll)
        {
            ac.LastRunwayUse = roll with { AirborneAtSeconds = seen.NowSeconds };
        }
        else if (seen.HadLanded)
        {
            GroundFrame.RecordRunwayUse(ac, LiveTrafficLatchedRunway(lt), null, seen.NowSeconds, null);
        }
        else
        {
            RecordUnseenDeparture(ac, lt, seen);
        }
    }

    /// <summary>
    /// A climb off a runway whose roll was never seen (no surface surveillance, or a go-around): one that has not descended is a
    /// takeoff, its roll start estimated back from now by the type's time to airborne; one that has is a go-around, with no roll.
    /// A rotorcraft makes no roll. One that came over the threshold without descending only overflies the runway: it is not
    /// recorded, nor is one seen first beyond the departure window, and neither owes wake. A liftoff just recorded at the airport
    /// stands, whichever runway the climb now lies nearest.
    /// </summary>
    private static void RecordUnseenDeparture(AircraftState ac, AircraftLiveTraffic lt, ShadowRunwaySighting seen)
    {
        if ((ac.VerticalSpeed <= RunwayOccupancy.NotClimbingMaxFpm) || (RunwayClimbedFrom(ac, seen.PrimaryAirportId) is not { } runway))
        {
            return;
        }

        if (LiftedOffLately(ac, runway.AirportId, seen.NowSeconds))
        {
            return;
        }

        bool descended = HasDescended(lt);
        if (!descended && CameOverTheThreshold(lt, runway))
        {
            return;
        }

        bool madeNoRoll = descended || RunwayOccupancy.IsRotorcraft(ac);
        double? rollStart = madeNoRoll ? null : seen.NowSeconds - GateTiming.SecondsToAirborne(ac.AircraftType, headwindKts: 0);
        GroundFrame.RecordRunwayUse(ac, runway, rollStart, seen.NowSeconds, null);
    }

    /// <summary>The runway end the aircraft is climbing out over, the nearest centreline of those it could be; null for none.</summary>
    private static RunwayInfo? RunwayClimbedFrom(AircraftState ac, string? primaryAirportId) =>
        new[] { primaryAirportId, ac.FlightPlan.Destination, ac.FlightPlan.Departure }
            .SelectMany(RunwayOccupancy.AirportRunways)
            .Select(pavement => RunwayOccupancy.AlignedEnd(ac.TrueTrack.Degrees, pavement))
            .Where(end => IsClimbingOutOver(ac, end))
            .MinBy(end => CrossTrackNm(ac, end));

    /// <summary>
    /// Aligned with the end's departure direction, low, near its centreline, and between its threshold and
    /// <see cref="DepartureLatchWindowNm"/> past its far end.
    /// </summary>
    private static bool IsClimbingOutOver(AircraftState ac, RunwayInfo end)
    {
        var threshold = new LatLon(end.ThresholdLatitude, end.ThresholdLongitude);
        var farEnd = new LatLon(end.EndLatitude, end.EndLongitude);
        return (GeoMath.AbsBearingDifference(ac.TrueTrack.Degrees, end.TrueHeading.Degrees) <= RunwayOccupancy.SurfaceAxisToleranceDeg)
            && ((ac.Altitude - end.ElevationFt) <= RunwayOccupancy.ShortFinalAglCeilingFt)
            && (CrossTrackNm(ac, end) <= RunwayOccupancy.ShortFinalCrossTrackNm)
            && (GeoMath.AlongTrackDistanceNm(ac.Position, threshold, end.TrueHeading) >= 0)
            && (GeoMath.AlongTrackDistanceNm(ac.Position, farEnd, end.TrueHeading) <= DepartureLatchWindowNm);
    }

    private static double CrossTrackNm(AircraftState ac, RunwayInfo end) =>
        Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, new LatLon(end.ThresholdLatitude, end.ThresholdLongitude), end.TrueHeading));

    /// <summary>A past sample lies short of the runway's threshold, at a speed no taxi reaches.</summary>
    private static bool CameOverTheThreshold(AircraftLiveTraffic lt, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return lt.History.Exists(point =>
            (point.GroundSpeedKts >= RunwayOccupancy.DepartingMinGroundSpeedKts)
            && (GeoMath.AlongTrackDistanceNm(new LatLon(point.Lat, point.Lon), threshold, runway.TrueHeading) < 0)
        );
    }

    /// <summary>Whether one source's own altitudes show a descent. Two sources read the same aircraft at different heights.</summary>
    private static bool HasDescended(AircraftLiveTraffic lt) => lt.History.GroupBy(point => point.Source).Any(HasDescended);

    private static bool HasDescended(IEnumerable<LiveTrafficHistoryPoint> points)
    {
        double highest = double.NegativeInfinity;
        foreach (LiveTrafficHistoryPoint point in points)
        {
            if ((highest - point.AltitudeFt) >= DescentStepFt)
            {
                return true;
            }

            highest = Math.Max(highest, point.AltitudeFt);
        }

        return false;
    }

    private static bool IsUseOf(LastRunwayUse use, RunwayInfo runway) =>
        NavigationDatabase.AirportIdsMatch(use.AirportId, runway.AirportId) && (use.Designator == runway.Designator);

    /// <summary>
    /// Departure window for the latch: within a mile of the latched runway's departure end (the §3-9-6 landmarks all lie
    /// inside it).
    /// </summary>
    private const double DepartureLatchWindowNm = 1.0;

    private static bool StillInDepartureWindow(AircraftState ac, AircraftLiveTraffic lt)
    {
        if (LiveTrafficLatchedRunway(lt) is not { } runway)
        {
            return false;
        }

        return GeoMath.DistanceNm(ac.Position, new LatLon(runway.EndLatitude, runway.EndLongitude)) <= DepartureLatchWindowNm;
    }

    /// <summary>The runway the observer latched for a shadow, oriented to the latched designator; null when none.</summary>
    public static RunwayInfo? LiveTrafficLatchedRunway(AircraftLiveTraffic lt)
    {
        if (lt.LatchedRunwayAirport is null || lt.LatchedRunwayDesignator is null)
        {
            return null;
        }

        return RunwayOccupancy
            .AirportRunways(lt.LatchedRunwayAirport)
            .FirstOrDefault(r => r.Id.Contains(lt.LatchedRunwayDesignator))
            ?.ForApproach(lt.LatchedRunwayDesignator);
    }

    /// <summary>
    /// <c>DEL</c> on a live-traffic shadow: removes the shadow with a recorded
    /// <see cref="LiveTrafficRemovalReason.Deleted"/> removal — the record a replay hides it again from — then hides the
    /// callsign from the feed and drops any queued spawn under it (<see cref="HideDeletedLiveTraffic"/>). What the room
    /// does with the removal is the caller's to hand to its host.
    /// </summary>
    public void HideLiveTraffic(string callsign)
    {
        RemoveLiveTraffic(callsign, LiveTrafficRemovalReason.Deleted);
        HideDeletedLiveTraffic(callsign);
    }

    /// <summary>
    /// What a <c>DEL</c> on a shadow leaves behind, live and on replay alike: the callsign in
    /// <see cref="SimScenarioState.SuppressedLiveTraffic"/>, and no queued spawn under it — so a replayed <c>DEL</c> text
    /// always refuses at the aircraft-exists guard.
    /// </summary>
    private void HideDeletedLiveTraffic(string callsign)
    {
        Scenario?.SuppressedLiveTraffic.Add(callsign);
        Scenario?.DelayedQueue.RemoveAll(e => e.Aircraft.State.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Removes a shadow (never an assumed aircraft) and records the removal. Not a completion.</summary>
    public bool RemoveLiveTraffic(string callsign, LiveTrafficRemovalReason reason)
    {
        AircraftState? ac = World.FindAircraft(callsign);
        if (ac is null || !ac.IsShadow)
        {
            return false;
        }

        RegisterDisconnectCoast(ac);
        RemoveFromWorld(callsign);
        TrackShadowBeacon(ac.Transponder.Code, 0);
        RecordAction(new RecordedLiveTrafficRemoval(Scenario?.ElapsedSeconds ?? 0, callsign, reason));
        return true;
    }

    /// <summary>
    /// Seconds of shadow silence before a track the feed still delivers — just outside the room's scope — is removed.
    /// Much shorter than the silence backstop: the feed said where the aircraft is, and it is not here.
    /// </summary>
    public const double LiveTrafficOutOfScopeRemovalSeconds = 15;

    /// <summary>
    /// The pre-physics live-traffic sync, last in pre-physics so a sample placed at second <c>t</c> is recorded at
    /// <c>t</c> and replays pre-tick at <c>t</c>. Asks <paramref name="port"/> what is in scope this second; clears every
    /// shadow first when the port says so; spawns shadows for new tracks and feeds existing ones fresh samples; then
    /// ages out the shadows the feed no longer supports. Every sample and removal goes through
    /// <see cref="ApplyLiveTrafficSample"/> / <see cref="RemoveLiveTraffic"/>, so the recording is the one the replay
    /// twins read; what the room does with a spawn, a removal, a collision or a filter sweep is the host's, told
    /// through <paramref name="host"/>. A host with no feed supplies <see cref="EmptyLiveTrafficFeedPort"/>, whose
    /// every second is inert. Every second live traffic is off forgets the callsigns the instructor hid
    /// (<see cref="SimScenarioState.SuppressedLiveTraffic"/>), on every run kind, so turning it off and on brings them back.
    /// </summary>
    public void TickLiveTrafficSync(ILiveTrafficFeedPort port, IHostConsumers host)
    {
        if (Scenario is not { } scenario)
        {
            return;
        }

        if (!scenario.LiveTrafficEnabled)
        {
            scenario.SuppressedLiveTraffic.Clear();
        }

        LiveTrafficFeedSecond feed = port.BeginSecond();
        if (feed.ClearShadows is { } clearReason)
        {
            ClearLiveTrafficShadows(clearReason, host);
        }

        if (!feed.Syncs)
        {
            return;
        }

        foreach (LiveTrafficFeedTrack track in feed.Tracks)
        {
            if (!track.MatchesFilter)
            {
                // The room's filter excludes it: never spawned, and an existing shadow is torn down below.
                continue;
            }

            ApplyLiveTrafficTrack(track, host, scenario);
        }

        RemoveAbsentLiveTraffic(port, scenario.ElapsedSeconds, host);
        port.EndSecond();
    }

    /// <summary>
    /// Removes every shadow with <paramref name="reason"/>. A re-acquire after a gap that removed any tells the host how
    /// many, so the instructor learns how far the picture moved.
    /// </summary>
    private void ClearLiveTrafficShadows(LiveTrafficRemovalReason reason, IHostConsumers host)
    {
        int removed = 0;
        foreach (AircraftState ac in World.GetSnapshot())
        {
            if (ac.IsShadow && RemoveLiveTrafficShadow(ac, reason, host))
            {
                removed++;
            }
        }

        if ((reason == LiveTrafficRemovalReason.Reanchored) && (removed > 0))
        {
            host.OnLiveTrafficReacquired(removed);
        }
    }

    private void ApplyLiveTrafficTrack(LiveTrafficFeedTrack track, IHostConsumers host, SimScenarioState scenario)
    {
        string callsign = track.Callsign;
        AircraftState? existing = World.FindAircraft(callsign);
        if (existing is not null && !existing.IsShadow)
        {
            // A simulated aircraft owns the callsign: the feed is ignored for it. An *assumed* one is not a collision
            // — the controller took this very track, which any command on a shadow now does — so it is skipped in
            // silence; warning would put a line on the terminal for every routine hand-off.
            if (!existing.AssumedFromLiveTraffic)
            {
                host.OnLiveTrafficCallsignInUse(callsign);
            }

            return;
        }

        if (scenario.SuppressedLiveTraffic.Contains(callsign))
        {
            return;
        }

        if (existing is not null)
        {
            ApplyLiveTrafficSample(callsign, track.Sample, null);
            return;
        }

        if (ApplyLiveTrafficSample(callsign, track.Sample, track.SpawnState()))
        {
            host.OnLiveTrafficSpawned(World.FindAircraft(callsign)!, track.Sample.Source);
        }
    }

    /// <summary>
    /// Tiered teardown, explicit lifecycle first. A shadow whose feed row is ended was ended by the feed itself and is
    /// removed promptly — a landed arrival must not dead-reckon down the runway for a silence window. One the feed has
    /// filtered out goes at once, reported in one line. One the feed still delivers but outside the room's scope goes at
    /// <see cref="LiveTrafficOutOfScopeRemovalSeconds"/>. Only then the silence backstop
    /// (<see cref="LiveTrafficKinematics.RemovalAfterSeconds"/>) — SCDS publishes selectively, so silence alone is weak
    /// evidence and the window is generous; a feed repeating the same view still lands here (repeats are never newer
    /// than the applied sample, so they refresh nothing).
    /// </summary>
    private void RemoveAbsentLiveTraffic(ILiveTrafficFeedPort port, double elapsed, IHostConsumers host)
    {
        int filteredOut = 0;
        foreach (AircraftState ac in World.GetSnapshot())
        {
            if (ac.LiveTraffic is not { } lt)
            {
                continue;
            }

            double silence = elapsed - lt.AppliedAtSimSeconds;
            if (silence < 2)
            {
                continue;
            }

            if (AbsentShadowRemoval(port.ShadowStatus(ac.Callsign), silence, lt.Source) is not { } reason)
            {
                continue;
            }

            if (RemoveLiveTrafficShadow(ac, reason, host) && (reason == LiveTrafficRemovalReason.Filtered))
            {
                filteredOut++;
            }
        }

        if (filteredOut > 0)
        {
            // One report, not one per callsign: a tightened filter can hide dozens at once, and the instructor
            // (who may just have advised traffic on one of them) needs to know they left by filter, not by radar.
            host.OnLiveTrafficFilteredOut(filteredOut);
        }
    }

    /// <summary>The removal tier a silent shadow falls into this second; null while it stays.</summary>
    private static LiveTrafficRemovalReason? AbsentShadowRemoval(LiveTrafficShadowStatus status, double silence, LiveTrafficSource source)
    {
        bool pastBackstop = silence > LiveTrafficKinematics.RemovalAfterSeconds(source);
        return status switch
        {
            // Absence is not an ended track: a freshly opened DVR replay's private store starts empty, and the live
            // store only forgets a row at reap — the silence backstop covers both long before that.
            LiveTrafficShadowStatus.Absent => pastBackstop ? LiveTrafficRemovalReason.Dropped : null,
            LiveTrafficShadowStatus.Ended => LiveTrafficRemovalReason.Dropped,
            LiveTrafficShadowStatus.FilteredOut => LiveTrafficRemovalReason.Filtered,
            _ when silence <= LiveTrafficOutOfScopeRemovalSeconds => null,
            LiveTrafficShadowStatus.OutOfScope => LiveTrafficRemovalReason.OutOfScope,
            _ => pastBackstop ? LiveTrafficRemovalReason.Stale : null,
        };
    }

    /// <summary>Removes one shadow and, when it was one, hands its last state to the host for the room's teardown.</summary>
    private bool RemoveLiveTrafficShadow(AircraftState ac, LiveTrafficRemovalReason reason, IHostConsumers host)
    {
        if (!RemoveLiveTraffic(ac.Callsign, reason))
        {
            return false;
        }

        host.OnLiveTrafficRemoved(ac, reason);
        return true;
    }

    /// <summary>
    /// Replay twin of <see cref="ApplyLiveTrafficSample"/> (no recording). Public so the server brain's
    /// reconstruction and tape playback apply the same action the same way — including the
    /// <see cref="LiveTrafficKinematics.Resync"/> that ages the sample to the replayed second. Returns whether it spawned
    /// the shadow — never for a callsign already in the world, whatever spawn state the sample carries — so the caller
    /// hands a spawn over exactly when the live sync would have.
    /// </summary>
    public bool ApplyRecordedLiveTrafficSample(RecordedLiveTrafficSample recorded)
    {
        bool spawned = false;
        AircraftState? ac = World.FindAircraft(recorded.Callsign);
        if (ac is null)
        {
            if (recorded.SpawnState is null)
            {
                _logger.ReplayedLiveSampleForUnknownAircraft(recorded.Callsign);
                return false;
            }

            ac = SpawnShadow(recorded.SpawnState);
            spawned = true;
            TrackShadowBeacon(0, ac.Transponder.Code);
        }
        else
        {
            if (!ac.IsShadow)
            {
                return false;
            }

            uint codeBefore = ac.Transponder.Code;
            if (!LiveTrafficKinematics.Apply(ac, recorded.Sample))
            {
                return false;
            }

            TrackShadowBeacon(codeBefore, ac.Transponder.Code);
        }

        ac.LiveTraffic!.AppliedAtSimSeconds = Scenario?.ElapsedSeconds ?? 0;
        LiveTrafficKinematics.Resync(ac, Scenario?.ElapsedSeconds ?? 0, World.Weather, World.MagneticModelDateUtc);
        if (spawned)
        {
            EvaluateSurfaceMembership(ac);
        }

        if (Scenario is not null)
        {
            LiveTrafficOwnerResolver.Apply(ac, recorded.Sample, Scenario);
        }

        ApplyLiveTrafficFlightRules(ac, recorded.Sample);

        return spawned;
    }

    /// <summary>
    /// Replay twin of <see cref="RemoveLiveTraffic"/> (no recording), reached from
    /// <see cref="ActionRouter.ApplyRecorded(RecordedAction, IActionHost)"/> — its only caller. A removal the
    /// instructor's <c>DEL</c> produced (<see cref="LiveTrafficRemovalReason.Deleted"/>) also hides the callsign again
    /// (<see cref="SimScenarioState.SuppressedLiveTraffic"/>), whether or not the shadow was still there to remove: the replayed
    /// <c>DEL</c> text cannot, because this record removes the shadow first and the command then refuses at the
    /// aircraft-exists guard. A removal the feed produced hides nothing — that shadow is meant to come back when the feed
    /// re-supplies it.
    /// </summary>
    public void ApplyRecordedLiveTrafficRemoval(RecordedLiveTrafficRemoval recorded)
    {
        AircraftState? ac = World.FindAircraft(recorded.Callsign);
        if (ac is { IsShadow: true })
        {
            RegisterDisconnectCoast(ac);
            RemoveFromWorld(recorded.Callsign);
            TrackShadowBeacon(ac.Transponder.Code, 0);
        }

        if (recorded.Reason == LiveTrafficRemovalReason.Deleted)
        {
            HideDeletedLiveTraffic(recorded.Callsign);
        }
    }

    /// <summary>
    /// Puts a shadow in the world, live and on replay alike. A live shadow spawn never reaches
    /// <see cref="AfterAircraftSpawned"/>, so the disconnect-coast clear a re-supplied callsign owes happens here. The
    /// surface membership is the callers': they evaluate it once the sample is aged to the current second, so live and
    /// replay evaluate at the same position.
    /// </summary>
    private AircraftState SpawnShadow(AircraftSnapshotDto spawnState)
    {
        var state = AircraftState.FromSnapshot(spawnState, null);
        if (Scenario is { } scenario)
        {
            ClearDisconnectCoast(scenario, state.Callsign);
        }

        World.AddAircraft(state);
        return state;
    }
}

internal static partial class SimulationEngineLiveTrafficLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Live sample for unknown aircraft {Callsign} without spawn state; ignored")]
    internal static partial void LiveSampleForUnknownAircraftWithout(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Callsign} (live) landed at {Airport}")]
    internal static partial void LiveLandedAt(this ILogger logger, string callsign, string? airport);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Replayed live sample for unknown aircraft {Callsign} without spawn state; ignored")]
    internal static partial void ReplayedLiveSampleForUnknownAircraft(this ILogger logger, string callsign);
}
