using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Asdex;

/// <summary>What a runway user is doing on its runway; the order is the alert ranking.</summary>
public enum AsdexRunwayUserRole
{
    /// <summary>
    /// Airborne inside the runway's own arrival box (before its threshold, inside the arrival range, band and ceiling) whatever its
    /// vertical speed, unless its phase makes it a <see cref="Departure"/>; a live-traffic shadow there always is an arrival;
    /// otherwise landing or rolling out (final approach, landing, runway exit, a touch-and-go before
    /// it re-accelerates, a stop-and-go before its stop, low approach), or going around: a go-around stays a runway user until
    /// it is past the threshold.
    /// </summary>
    Arrival = 0,

    /// <summary>
    /// Rolling for takeoff (or rejecting it) at <see cref="AsdexRunwayUsers.DepartureRollingSpeedKts"/> or more, whether from a line-up
    /// or a takeoff roll, or in the initial climb, even inside another runway's arrival box; and a touch-and-go or a stop-and-go
    /// once it re-accelerates after its touchdown or its stop (7110.65 §3-8-2).
    /// </summary>
    Departure = 1,

    /// <summary>
    /// Any other aircraft: taxiing, crossing, back-taxiing, holding short on the runway after landing, on the ground below
    /// its rolling speed (<see cref="AsdexRunwayUsers.ArrivalRollingSpeedKts"/> as an arrival,
    /// <see cref="AsdexRunwayUsers.DepartureRollingSpeedKts"/> otherwise), an occupant; or with no phase.
    /// </summary>
    Other = 2,
}

/// <summary>
/// One runway an aircraft uses: the runway's index in the facility's list, where along it the aircraft is (feet from end 1),
/// and which way it moves (+1 toward end 2).
/// </summary>
internal readonly record struct AsdexRunwayUse(int RunwayIndex, double AlongFt, int Direction);

/// <summary>The runway an aircraft is an arrival to, and the runway it uses from over it; either or both may be none.</summary>
internal readonly record struct AsdexRunwayUses(AsdexRunwayUse? Arrival, AsdexRunwayUse? OverRunway);

/// <summary>
/// Who uses a runway, for every ASDE-X surface function: the hold bars and every Safety Logic alert kind read this one rule,
/// so bars and alerts switch in the same tick. A runway user is an aircraft tracking along the runway (either direction)
/// that is either an arrival inside about one nautical mile of a landing threshold, or over the runway footprint at its
/// rolling speed or more (<see cref="ArrivalRollingSpeedKts"/> as an arrival, <see cref="DepartureRollingSpeedKts"/>
/// otherwise), on it or airborne below 200 ft above it; these are the vNAS thresholds measured on vNAS Test (yaat-server
/// <c>docs/plans/asdex-probe-sfo</c>). It stops being one when it slows below that speed, climbs through 200 ft above the
/// runway, or crosses the threshold already that high. Taxiing, crossing, hovering, stopped and lined-up aircraft are not
/// users: on the footprint they are occupants. The rule is stateless (one edge each way, no hysteresis), and an aircraft
/// whose alerts are individually inhibited is still a user: the inhibit gates alerts, not bars.
/// </summary>
public static class AsdexRunwayUsers
{
    /// <summary>How far before a landing threshold, along the extended centerline, an arrival is a runway user.</summary>
    public const double ArrivalRangeFt = 6000;

    /// <summary>
    /// How far either side of the extended centerline an arrival may be and still be a runway user. A judgement call: wide
    /// enough for an approach a little off the centerline; close parallels inside it go to the nearest centerline.
    /// </summary>
    public const double ArrivalLateralFt = 1000;

    /// <summary>
    /// The height above field elevation at or above which an arrival is not a runway user. A judgement call standing for the
    /// top of ASDE-X target coverage.
    /// </summary>
    public const double ArrivalCeilingFt = 1500;

    /// <summary>
    /// The ground speed at or above which an arrival (landing or rolling out) over the runway, on it or airborne low, is a
    /// runway user: the vNAS edge measured on vNAS Test, where a lander flipped from OPP DIR LANDER to OPP DIR TAXI as its
    /// ground speed stepped 84 to 58 kt, and an arrival at 61 kt was still a runway user (yaat-server
    /// <c>docs/plans/asdex-probe-sfo</c>).
    /// </summary>
    public const double ArrivalRollingSpeedKts = 60;

    /// <summary>
    /// The ground speed at or above which a departure, or any other ground aircraft, over the runway, on it or airborne low,
    /// is a runway user: the departure side of the same vNAS probe, where a departure's bars lit as its ground speed stepped
    /// 29 to 51 kt and another was a user at 56–58 kt (yaat-server <c>docs/plans/asdex-probe-sfo</c>).
    /// </summary>
    public const double DepartureRollingSpeedKts = 50;

    /// <summary>
    /// The height above the runway at or above which an airborne aircraft over it is neither a runway user nor an occupant.
    /// </summary>
    public const double OverRunwayCeilingFt = 200;

    /// <summary>Track tolerance (deg) for an aircraft to count as aligned with a runway direction.</summary>
    public const double AlignmentToleranceDeg = 35;

    /// <summary>
    /// The ground speed at or above which an occupant moving toward a runway user along the runway raises an opposite-direction
    /// taxi alert; below it (stopped) the pair is an occupied runway. A judgement call: vNAS raised OPP DIR TAXI for a 20 kt
    /// taxi and was not measured slower; its one stationary sample read RWY OCCUPIED but faced off the runway axis.
    /// </summary>
    public const double OppDirTaxiMinGroundSpeedKts = 5;

    /// <summary>
    /// How far past its own landing threshold an aircraft on the ground moving toward an arrival over the runway may be and
    /// still draw OPP DIR LANDER, moving at <see cref="OppDirTaxiMinGroundSpeedKts"/> or more. A YAAT judgement inside the
    /// bracket measured on vNAS Test (OPP DIR LANDER at about 1,024 ft, OPP DIR DEPARTURE at about 2,180 ft); no
    /// publication states a value.
    /// </summary>
    public const double OppDirLanderRegionFt = 1500;

    /// <summary>
    /// How far beyond the departure end of at least one of two runways their centrelines may meet and the runways still converge: 1 NM, the
    /// distance within which 7110.65 §3-9-9.b treats nonintersecting runways whose extended centrelines cross as intersecting.
    /// </summary>
    public const double ConvergingBeyondEndFt = GeoMath.FeetPerNm;

    /// <summary>Below this ground speed (kt) the aircraft's heading stands for its track, which a stopped aircraft does not have.</summary>
    private const double TrackMinGroundSpeedKts = 1;

    /// <summary>How far from every runway an aircraft is left out before any rule looks at it: well past the arrival range.</summary>
    private const double ConsideredRangeFt = 3 * GeoMath.FeetPerNm;

    /// <summary>The two directions along a runway: +1 toward end 2, -1 toward end 1.</summary>
    private static readonly int[] Directions = [1, -1];

    /// <summary>
    /// The runways <paramref name="aircraft"/> uses among <paramref name="runways"/>, whose axes <paramref name="axes"/> holds
    /// in the same order: the one it is an arrival to and the one it uses from over it.
    /// </summary>
    internal static AsdexRunwayUses UsesOf(
        AircraftState aircraft,
        IReadOnlyList<AsdexHoldBarRunway> runways,
        IReadOnlyList<AsdexRunwayAxis> axes,
        double fieldElevationFt
    )
    {
        if (!NearAnyRunway(aircraft.Position, axes))
        {
            return default;
        }

        return new AsdexRunwayUses(Arrival(aircraft, runways, axes, fieldElevationFt), OverRunway(aircraft, runways, axes));
    }

    /// <summary>
    /// True when <paramref name="uses"/> makes the aircraft a user of <c>runways[runwayIndex]</c>: the runway it uses is that
    /// one or, where the configuration names one navdata runway twice, the same navdata runway. A use from over the runway
    /// also needs the aircraft inside that entry's footprint.
    /// </summary>
    internal static bool IsUserOf(AircraftState aircraft, AsdexRunwayUses uses, IReadOnlyList<AsdexHoldBarRunway> runways, int runwayIndex)
    {
        AsdexHoldBarRunway runway = runways[runwayIndex];
        if (ArrivesOn(uses, runways, runwayIndex))
        {
            return true;
        }

        return (uses.OverRunway is { } over) && ReferenceEquals(runways[over.RunwayIndex].Runway, runway.Runway) && IsOverFootprint(aircraft, runway);
    }

    /// <summary>True when the aircraft is inside the runway's footprint ring; never for a runway whose configuration carries none.</summary>
    internal static bool IsOverFootprint(AircraftState aircraft, AsdexHoldBarRunway runway) =>
        (runway.Area.Count >= 3) && GeoMath.PointInRing(aircraft.Position, runway.Area);

    /// <summary>
    /// True when the aircraft occupies the runway: inside its footprint, on the ground or airborne below
    /// <see cref="OverRunwayCeilingFt"/> above it, whatever its speed, track or role.
    /// </summary>
    internal static bool Occupies(AircraftState aircraft, AsdexHoldBarRunway runway) =>
        IsOverFootprint(aircraft, runway) && (aircraft.IsOnGround || ((aircraft.Altitude - RunwayElevationFt(runway)) < OverRunwayCeilingFt));

    /// <summary>
    /// The aircraft's role on one runway. An airborne aircraft inside that runway's arrival box (<paramref name="arrivesOnRunway"/>,
    /// from <see cref="ArrivesOn"/>) is <see cref="AsdexRunwayUserRole.Arrival"/> whatever its vertical speed, unless it is a sim
    /// aircraft whose phase makes it a departure, as one just airborne off a staggered parallel is (a go-around or low approach
    /// stays an arrival, and a live-traffic shadow has no phase to tell it by); inside another runway's box only, it takes the
    /// role it would have anyway. A ground aircraft below its rolling speed (<see cref="RollingSpeedKtsFor"/>) is
    /// <see cref="AsdexRunwayUserRole.Other"/> whatever it is doing. A sim aircraft otherwise takes its role from its current
    /// phase; a live-traffic shadow, which has none, from its kinematics: airborne it is an arrival unless climbing, and on the
    /// ground an arrival while it decelerates and a departure while it accelerates (with no acceleration to read, an arrival
    /// only if it was seen landing).
    /// </summary>
    internal static AsdexRunwayUserRole Role(AircraftState aircraft, bool arrivesOnRunway)
    {
        if (arrivesOnRunway && (aircraft.IsShadow || (PhaseRole(aircraft) != AsdexRunwayUserRole.Departure)))
        {
            return AsdexRunwayUserRole.Arrival;
        }

        if (aircraft.IsOnGround && (aircraft.GroundSpeed < RollingSpeedKtsFor(aircraft)))
        {
            return AsdexRunwayUserRole.Other;
        }

        return aircraft.IsShadow ? KinematicRole(aircraft) : PhaseRole(aircraft);
    }

    /// <summary>
    /// True when the arrival box <paramref name="uses"/> puts the aircraft in is on <c>runways[runwayIndex]</c>'s navdata
    /// runway (matched by <c>RunwayInfo</c> reference, so an entry naming that runway twice matches either).
    /// </summary>
    internal static bool ArrivesOn(AsdexRunwayUses uses, IReadOnlyList<AsdexHoldBarRunway> runways, int runwayIndex) =>
        (uses.Arrival is { } arrival) && ReferenceEquals(runways[arrival.RunwayIndex].Runway, runways[runwayIndex].Runway);

    /// <summary>
    /// Ranks aircraft for an alert by their <paramref name="roles"/>: arrivals, then departures, then the rest; within a role
    /// the faster over the ground, then the ordinal-first callsign, so the order never depends on the aircraft list's. The
    /// detector orders an alert's callsigns (and so its second line) at detect time in the stored order (this ranking, except
    /// OPP DIR DEPARTURE, departure first, and OPP DIR LANDER, the rolled-out lander first, or the arrival first against a
    /// ground mover with no Arrival or Departure role); the server reads that stored
    /// order, never re-ranking, to find the runway end for the first line and aural name, so line 1's end and line 2's first aircraft
    /// belong to the same aircraft.
    /// </summary>
    public static Comparer<AircraftState> First(IReadOnlyDictionary<AircraftState, AsdexRunwayUserRole> roles) =>
        Comparer<AircraftState>.Create(
            (a, b) =>
            {
                int role = roles[a].CompareTo(roles[b]);
                if (role != 0)
                {
                    return role;
                }

                int speed = b.GroundSpeed.CompareTo(a.GroundSpeed);
                return (speed != 0) ? speed : StringComparer.Ordinal.Compare(a.Callsign, b.Callsign);
            }
        );

    /// <summary>
    /// True when <paramref name="a"/> and <paramref name="b"/> head toward each other along the runway: each aligned with it
    /// within <see cref="AlignmentToleranceDeg"/>, one toward end 2 and the other toward end 1, and each ahead of the other
    /// in its direction of travel (a pair that has passed and moves apart does not).
    /// </summary>
    internal static bool HeadsOpposite(AircraftState a, AircraftState b, AsdexRunwayAxis axis)
    {
        foreach (int direction in Directions)
        {
            bool aligned = (OffTrackDeg(a, axis, direction) <= AlignmentToleranceDeg) && (OffTrackDeg(b, axis, -direction) <= AlignmentToleranceDeg);
            // b ahead of a along a's direction of travel, so the two close rather than move apart.
            bool closing = IsAhead(direction, axis.Along(a.Position), axis.Along(b.Position));
            if (aligned && closing)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="other"/> is ahead of the runway user <paramref name="user"/> along the runway in the user's
    /// direction of travel, the direction it is aligned with within <see cref="AlignmentToleranceDeg"/>; false when it is
    /// aligned with neither. An occupant behind a runway user is out of its path (YAAT-3698).
    /// </summary>
    internal static bool HasAhead(AircraftState user, AircraftState other, AsdexRunwayAxis axis)
    {
        foreach (int direction in Directions)
        {
            if (OffTrackDeg(user, axis, direction) <= AlignmentToleranceDeg)
            {
                return IsAhead(direction, axis.Along(user.Position), axis.Along(other.Position));
            }
        }

        return false;
    }

    /// <summary>
    /// True when the point at <paramref name="otherAlongFt"/> lies ahead of one at <paramref name="fromAlongFt"/> for travel
    /// in <paramref name="direction"/> (+1 toward end 2, -1 toward end 1): the one ahead/behind test every ASDE-X rule makes
    /// for a runway user, its alerts and its hold bars alike.
    /// </summary>
    internal static bool IsAhead(int direction, double fromAlongFt, double otherAlongFt) => ((otherAlongFt - fromAlongFt) * direction) > 0;

    /// <summary>
    /// The use <paramref name="uses"/> makes of <c>runways[runwayIndex]</c>'s navdata runway: its arrival box when that is
    /// on the runway, else its use from over it when that is the same navdata runway; null when it makes neither.
    /// </summary>
    internal static AsdexRunwayUse? UseOn(AsdexRunwayUses uses, IReadOnlyList<AsdexHoldBarRunway> runways, int runwayIndex) =>
        ArrivesOn(uses, runways, runwayIndex) ? uses.Arrival : OverRunwayUseOn(uses, runways, runwayIndex);

    /// <summary>
    /// The use <paramref name="uses"/> makes of <c>runways[runwayIndex]</c>'s navdata runway from over it, never through its
    /// arrival box; null when it makes none.
    /// </summary>
    internal static AsdexRunwayUse? OverRunwayUseOn(AsdexRunwayUses uses, IReadOnlyList<AsdexHoldBarRunway> runways, int runwayIndex) =>
        ((uses.OverRunway is { } over) && ReferenceEquals(runways[over.RunwayIndex].Runway, runways[runwayIndex].Runway)) ? over : null;

    /// <summary>
    /// True when two uses of different runways, whose axes <paramref name="axes"/> holds by runway index, converge: the
    /// centrelines cross ahead of each aircraft in its direction of travel, at or past the threshold it enters its runway
    /// over, and no more than <see cref="ConvergingBeyondEndFt"/> beyond the departure end of either runway (beyond the
    /// other's end it may lie any distance). So intersecting runways converge, and so do nonintersecting ones whose flight
    /// paths cross within 1 NM of either departure end (7110.65 §3-10-4.a, §3-9-9.b); a crossing in an arrival's approach,
    /// before its threshold, does not count. The 1 NM reach holds only while each aircraft is still a runway user: a
    /// departure airborne past its runway's end stops counting. How far either aircraft is from the crossing plays no part.
    /// </summary>
    internal static bool ConvergesAhead(AsdexRunwayUse a, AsdexRunwayUse b, IReadOnlyList<AsdexRunwayAxis> axes)
    {
        AsdexRunwayAxis axisA = axes[a.RunwayIndex];
        AsdexRunwayAxis axisB = axes[b.RunwayIndex];
        if (!axisA.TryCrossing(axisB, out LatLon crossing))
        {
            return false;
        }

        if ((BeyondDepartureEndFt(a, axisA, crossing) is not { } beyondA) || (BeyondDepartureEndFt(b, axisB, crossing) is not { } beyondB))
        {
            return false;
        }

        return Math.Min(beyondA, beyondB) <= ConvergingBeyondEndFt;
    }

    /// <summary>
    /// How far (ft) <paramref name="crossing"/> lies beyond the runway's departure end in the use's direction of travel, 0
    /// when it lies on the runway; null when it is not ahead of the use or lies before the threshold it enters over (end 1
    /// when it moves toward end 2).
    /// </summary>
    private static double? BeyondDepartureEndFt(AsdexRunwayUse use, AsdexRunwayAxis axis, LatLon crossing)
    {
        double along = axis.Along(crossing);
        double pastEntryThresholdFt = use.Direction > 0 ? along : axis.LengthFt - along;
        bool ahead = ((along - use.AlongFt) * use.Direction) > 0;
        return (ahead && (pastEntryThresholdFt >= 0)) ? Math.Max(0, pastEntryThresholdFt - axis.LengthFt) : null;
    }

    /// <summary>
    /// True when lander <paramref name="a"/> is further into its landing than <paramref name="b"/>: on the ground while
    /// <paramref name="b"/> is airborne, else further past its own landing threshold, else the ordinal-first callsign.
    /// </summary>
    internal static bool LandedFurther(AircraftState a, AircraftState b, AsdexRunwayAxis axis)
    {
        if (a.IsOnGround != b.IsOnGround)
        {
            return a.IsOnGround;
        }

        double pastA = PastLandingThresholdFt(a, axis);
        double pastB = PastLandingThresholdFt(b, axis);
        return (pastA != pastB) ? (pastA > pastB) : (StringComparer.Ordinal.Compare(a.Callsign, b.Callsign) < 0);
    }

    /// <summary>
    /// True when the aircraft is no more than <see cref="OppDirLanderRegionFt"/> past its own landing threshold (the frame of
    /// <see cref="PastLandingThresholdFt"/>); one behind a displaced threshold, a negative distance, counts as inside.
    /// </summary>
    internal static bool WithinOppDirLanderRegion(AircraftState ac, AsdexRunwayAxis axis) => PastLandingThresholdFt(ac, axis) <= OppDirLanderRegionFt;

    /// <summary>How far the aircraft is past its landing threshold: from end 1 when it moves toward end 2, else from end 2.</summary>
    private static double PastLandingThresholdFt(AircraftState ac, AsdexRunwayAxis axis)
    {
        double along = axis.Along(ac.Position);
        return (OffTrackDeg(ac, axis, 1) <= OffTrackDeg(ac, axis, -1)) ? along : (axis.LengthFt - along);
    }

    /// <summary>
    /// The ground speed at or above which <paramref name="aircraft"/> is a runway user: the arrival edge when its phase or,
    /// for a live-traffic shadow, its kinematics make its role an arrival, the departure edge for everything else.
    /// </summary>
    private static double RollingSpeedKtsFor(AircraftState aircraft) =>
        ((aircraft.IsShadow ? KinematicRole(aircraft) : PhaseRole(aircraft)) == AsdexRunwayUserRole.Arrival)
            ? ArrivalRollingSpeedKts
            : DepartureRollingSpeedKts;

    private static AsdexRunwayUserRole PhaseRole(AircraftState aircraft) =>
        aircraft.Phases?.EffectivePhase switch
        {
            TouchAndGoPhase { IsReaccelerating: true } or StopAndGoPhase { IsReaccelerating: true } => AsdexRunwayUserRole.Departure,
            FinalApproachPhase
            or LandingPhase
            or RunwayExitPhase
            or TouchAndGoPhase
            or StopAndGoPhase
            or LowApproachPhase
            or GoAroundPhase
            or HelicopterApproachPhase
            or HelicopterLandingPhase => AsdexRunwayUserRole.Arrival,
            LineUpPhase or LinedUpAndWaitingPhase or TakeoffPhase or RejectedTakeoffPhase or InitialClimbPhase or HelicopterTakeoffPhase =>
                AsdexRunwayUserRole.Departure,
            _ => AsdexRunwayUserRole.Other,
        };

    private static AsdexRunwayUserRole KinematicRole(AircraftState aircraft)
    {
        if (!aircraft.IsOnGround)
        {
            return aircraft.VerticalSpeed <= 0 ? AsdexRunwayUserRole.Arrival : AsdexRunwayUserRole.Departure;
        }

        if ((RunwayOccupancy.GroundAccelerationKtPerSec(aircraft) is { } acceleration) && (acceleration != 0))
        {
            return acceleration < 0 ? AsdexRunwayUserRole.Arrival : AsdexRunwayUserRole.Departure;
        }

        return aircraft.LiveTraffic is { LandedOnRunway: true } ? AsdexRunwayUserRole.Arrival : AsdexRunwayUserRole.Departure;
    }

    private static bool NearAnyRunway(LatLon position, IReadOnlyList<AsdexRunwayAxis> axes)
    {
        foreach (AsdexRunwayAxis axis in axes)
        {
            double along = axis.Along(position);
            bool alongNear = (along >= -ConsideredRangeFt) && (along <= (axis.LengthFt + ConsideredRangeFt));
            if (alongNear && (Math.Abs(axis.Lateral(position)) <= ConsideredRangeFt))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The arrival the aircraft is, if any: airborne below the ceiling, lined up on a landing direction (aligned, before that
    /// end's threshold, inside the lateral band; when several ends qualify, as close parallels share the band, the one whose
    /// extended centreline the aircraft is nearest, then the nearest threshold), and inside the range of that end alone.
    /// </summary>
    private static AsdexRunwayUse? Arrival(
        AircraftState ac,
        IReadOnlyList<AsdexHoldBarRunway> runways,
        IReadOnlyList<AsdexRunwayAxis> axes,
        double fieldElevationFt
    )
    {
        if (ac.IsOnGround || ((ac.Altitude - fieldElevationFt) >= ArrivalCeilingFt))
        {
            return null;
        }

        AsdexRunwayUse? best = null;
        double bestLateralFt = double.MaxValue;
        double bestToThresholdFt = double.MaxValue;
        for (int i = 0; i < runways.Count; i++)
        {
            AsdexRunwayAxis axis = axes[i];
            double along = axis.Along(ac.Position);
            double lateralFt = Math.Abs(axis.Lateral(ac.Position));
            if (lateralFt > ArrivalLateralFt)
            {
                continue;
            }

            foreach (int direction in Directions)
            {
                // Landing toward end 2 crosses end 1's threshold (along 0); landing toward end 1 crosses end 2's (along = length).
                double toThresholdFt = direction > 0 ? -along : along - axis.LengthFt;
                bool better = (lateralFt < bestLateralFt) || ((lateralFt == bestLateralFt) && (toThresholdFt < bestToThresholdFt));
                if ((toThresholdFt > 0) && better && (OffTrackDeg(ac, axis, direction) <= AlignmentToleranceDeg))
                {
                    bestLateralFt = lateralFt;
                    bestToThresholdFt = toThresholdFt;
                    best = new AsdexRunwayUse(i, along, direction);
                }
            }
        }

        // The range applies to the runway the arrival is lined up on only, so a staggered parallel whose threshold is nearer
        // never counts while the arrival is still outside the range of its own.
        return bestToThresholdFt <= ArrivalRangeFt ? best : null;
    }

    /// <summary>
    /// The runway the aircraft is a user of from over it, if any: inside the footprint, at the rolling speed or more, on the
    /// runway or airborne low over it, and aligned. Where footprints overlap and it is aligned with more than one, the runway
    /// its track lies closest to.
    /// </summary>
    private static AsdexRunwayUse? OverRunway(AircraftState ac, IReadOnlyList<AsdexHoldBarRunway> runways, IReadOnlyList<AsdexRunwayAxis> axes)
    {
        if (ac.GroundSpeed < RollingSpeedKtsFor(ac))
        {
            return null;
        }

        AsdexRunwayUse? best = null;
        double bestOffDeg = double.MaxValue;
        for (int i = 0; i < runways.Count; i++)
        {
            AsdexHoldBarRunway runway = runways[i];
            if (!IsOverFootprint(ac, runway))
            {
                continue;
            }

            if (!ac.IsOnGround && ((ac.Altitude - RunwayElevationFt(runway)) >= OverRunwayCeilingFt))
            {
                continue;
            }

            foreach (int direction in Directions)
            {
                double offDeg = OffTrackDeg(ac, axes[i], direction);
                if ((offDeg <= AlignmentToleranceDeg) && (offDeg < bestOffDeg))
                {
                    bestOffDeg = offDeg;
                    best = new AsdexRunwayUse(i, axes[i].Along(ac.Position), direction);
                }
            }
        }

        return best;
    }

    /// <summary>The runway's elevation the height over it is measured from: the mean of its two ends'.</summary>
    private static double RunwayElevationFt(AsdexHoldBarRunway runway) => (runway.Runway.Elevation1Ft + runway.Runway.Elevation2Ft) / 2;

    /// <summary>
    /// How far (deg) the aircraft's true course is from the runway's true direction toward end 2 (+1) or end 1 (-1): its track,
    /// or its heading when it is too slow to have one.
    /// </summary>
    private static double OffTrackDeg(AircraftState ac, AsdexRunwayAxis axis, int direction)
    {
        double runwayBearingDeg = direction > 0 ? axis.BearingDeg : axis.BearingDeg + 180;
        double courseDeg = ac.GroundSpeed < TrackMinGroundSpeedKts ? ac.TrueHeading.Degrees : ac.TrueTrack.Degrees;
        return GeoMath.AbsBearingDifference(courseDeg, runwayBearingDeg);
    }
}
