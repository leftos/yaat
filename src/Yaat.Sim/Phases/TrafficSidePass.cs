namespace Yaat.Sim.Phases;

/// <summary>The wing the traffic is kept off.</summary>
public enum WingSide
{
    Left,
    Right,
}

/// <summary>Where an aircraft is and how it moves over the ground; the judge takes it to hold its track and speed.</summary>
public readonly record struct GroundMotion(LatLon Position, double TrackTrueDeg, double SpeedKts)
{
    public static GroundMotion Of(AircraftState aircraft) => new(aircraft.Position, aircraft.TrueTrack.Degrees, aircraft.GroundSpeed);
}

/// <summary>
/// The encounter one judgement looks at: both motions as they are now, the course the offsets are taken from, and the rate
/// the aircraft turns onto an offset track at.
/// </summary>
public readonly record struct SidePassEncounter(GroundMotion Own, GroundMotion Traffic, double CourseTrueDeg, double TurnRateDegPerSec);

/// <summary>
/// How wide a category passes the traffic and how far off course it turns for it. Operating judgements: no FAA publication
/// gives a figure.
/// </summary>
public readonly record struct SidePassFigures(double AimNm, double AcceptNm, int MaxOffsetDeg)
{
    public static SidePassFigures For(AircraftCategory category) =>
        category switch
        {
            AircraftCategory.Jet => new(1.0, 0.5, 45),
            AircraftCategory.Turboprop => new(0.75, 0.5, 45),
            _ => new(0.5, 0.25, 60),
        };
}

/// <summary>
/// What flying an offset (degrees off the course, right positive) leads to: the distance at the closest approach, the side the
/// traffic is on there, and whether the aircraft crosses the traffic's track ahead of it.
/// </summary>
public readonly record struct SidePassOffset(int OffsetDeg, double MissNm, WingSide TrafficSide, bool PassesAhead);

/// <summary>Why the traffic cannot be kept off the named wing.</summary>
public enum SidePassRefusal
{
    HeadOnNoRoom,
    OnlyByPassingAhead,
    TooClose,
    OtherSide,
}

/// <summary>The judge's answer: the offset to fly, or the reason there is none. Exactly one is set.</summary>
public readonly record struct SidePassVerdict(SidePassOffset? Chosen, SidePassRefusal? Refusal);

/// <summary>
/// Judges which track off the course keeps the traffic on the named side. The side is judged at the closest approach, so
/// crossing behind the traffic is a way to do it. The turn is counted: the aircraft flies on along its present track for half
/// the time the turn to the offset track takes, and both stretches are judged.
/// </summary>
public static class TrafficSidePass
{
    private const int OffsetStepDeg = 5;

    /// <summary>An aircraft this near the traffic's track line stands on it: ahead of the traffic, it is in its way.</summary>
    private const double OnTrackLineNm = 0.01;

    /// <summary>Tracks within this of opposite meet head-on.</summary>
    private const double HeadOnDeg = 30.0;

    /// <summary>Further off the aircraft's track than this the traffic is behind the wing.</summary>
    private const double BehindWingDeg = 100.0;

    /// <summary>The offset to fly for the traffic to stay on <paramref name="side"/>, or why there is none.</summary>
    public static SidePassVerdict Judge(SidePassEncounter encounter, WingSide side, SidePassFigures figures)
    {
        List<SidePassOffset> onSide = [.. Candidates(encounter, figures).Where(o => o.TrafficSide == side)];
        int reachesAim = onSide.FindIndex(o => o.MissNm >= figures.AimNm);
        if (reachesAim >= 0)
        {
            return new SidePassVerdict(onSide[reachesAim], null);
        }

        // OrderByDescending is stable, so of two equal misses the smaller offset stays first.
        List<SidePassOffset> accepted = [.. onSide.Where(o => Keeps(o, side, figures)).OrderByDescending(o => o.MissNm)];
        return accepted.Count > 0 ? new SidePassVerdict(accepted[0], null) : new SidePassVerdict(null, WhyNot(encounter, onSide, figures));
    }

    /// <summary>
    /// The offset to fly when <paramref name="presentDeg"/> is already flown: the present one while it reaches the aim, or while
    /// it is still accepted and no other reaches the aim, so the aircraft does not hunt; null when nothing holds.
    /// </summary>
    public static int? Rejudge(SidePassEncounter encounter, WingSide side, SidePassFigures figures, int presentDeg)
    {
        SidePassOffset present = Evaluate(encounter, presentDeg);
        bool presentKeeps = Keeps(present, side, figures);
        if (presentKeeps && (present.MissNm >= figures.AimNm))
        {
            return presentDeg;
        }

        SidePassOffset? best = Judge(encounter, side, figures).Chosen;
        return (presentKeeps && !(best?.MissNm >= figures.AimNm)) ? presentDeg : best?.OffsetDeg;
    }

    /// <summary>
    /// Whether an offset keeps the traffic on <paramref name="side"/> at the accepted miss. A pass ahead of the traffic counts
    /// only at the aim.
    /// </summary>
    public static bool Keeps(SidePassOffset offset, WingSide side, SidePassFigures figures) =>
        (offset.TrafficSide == side) && (offset.MissNm >= (offset.PassesAhead ? figures.AimNm : figures.AcceptNm));

    /// <summary>What flying <paramref name="offsetDeg"/> off the course leads to, the turn to it counted.</summary>
    public static SidePassOffset Evaluate(SidePassEncounter encounter, int offsetDeg)
    {
        double offsetTrackDeg = encounter.CourseTrueDeg + offsetDeg;
        double turnDeg = GeoMath.AbsBearingDifference(encounter.Own.TrackTrueDeg, offsetTrackDeg);
        double lagHours = turnDeg / encounter.TurnRateDegPerSec / 2.0 / 3600.0;

        var turning = Stretch.From(encounter, encounter.Own.TrackTrueDeg, 0.0);
        var offset = Stretch.From(encounter, offsetTrackDeg, lagHours);
        (double Miss, WingSide Side) closest = offset.ClosestWithin(double.PositiveInfinity);
        if ((lagHours > 0.0) && (turning.ClosestWithin(lagHours) is var early) && (early.Miss < closest.Miss))
        {
            closest = early;
        }

        bool ahead = turning.StandsOnTrackAhead() || turning.CrossesAheadWithin(lagHours) || offset.CrossesAheadWithin(double.PositiveInfinity);
        return new SidePassOffset(offsetDeg, closest.Miss, closest.Side, ahead);
    }

    /// <summary>
    /// Whether the manoeuvre is over: the distance grows, and the traffic is behind the named wing with the way back keeping it
    /// there, or is more than twice the aim away, on whichever side, with the way back passing it at the accepted miss. Well
    /// clear counts only when the distance grows on the offset track too: an aircraft about to turn across behind the traffic
    /// has not begun yet. The way back is judged as any offset is, the turn to it counted.
    /// </summary>
    public static bool IsPast(SidePassEncounter encounter, WingSide side, SidePassFigures figures, int offsetDeg)
    {
        GroundMotion own = encounter.Own;
        if (!IsOpening(encounter, own.TrackTrueDeg))
        {
            return false;
        }

        SidePassOffset back = Evaluate(encounter, 0);
        double offTrack = GeoMath.SignedBearingDifference(own.TrackTrueDeg, GeoMath.BearingTo(own.Position, encounter.Traffic.Position));
        bool behindWing = (side == WingSide.Left) ? (offTrack < -BehindWingDeg) : (offTrack > BehindWingDeg);
        if (behindWing && Keeps(back, side, figures))
        {
            return true;
        }

        bool wellClear = GeoMath.DistanceNm(own.Position, encounter.Traffic.Position) > (2.0 * figures.AimNm);
        return wellClear && IsOpening(encounter, encounter.CourseTrueDeg + offsetDeg) && (back.MissNm >= figures.AcceptNm);
    }

    /// <summary>Whether the distance between the two grows with the aircraft on <paramref name="trackDeg"/>.</summary>
    private static bool IsOpening(SidePassEncounter encounter, double trackDeg) => Stretch.From(encounter, trackDeg, 0.0).RangeRate() > 0.0;

    /// <summary>Every offset up to the largest turn: the smallest first, and of a pair the turn away from the traffic first.</summary>
    private static IEnumerable<SidePassOffset> Candidates(SidePassEncounter encounter, SidePassFigures figures)
    {
        double bearing = GeoMath.BearingTo(encounter.Own.Position, encounter.Traffic.Position);
        int away = (GeoMath.SignedBearingDifference(encounter.CourseTrueDeg, bearing) >= 0.0) ? -1 : 1;
        yield return Evaluate(encounter, 0);
        for (int deg = OffsetStepDeg; deg <= figures.MaxOffsetDeg; deg += OffsetStepDeg)
        {
            yield return Evaluate(encounter, away * deg);
            yield return Evaluate(encounter, -away * deg);
        }
    }

    /// <summary>
    /// The first reason that is true, in this order: the course as it is passes the traffic clear on the other side; the
    /// traffic comes head-on; the side is to be had only ahead of it; it is too close. All but the first are of traffic the
    /// course passes within the aim.
    /// </summary>
    private static SidePassRefusal WhyNot(SidePassEncounter encounter, List<SidePassOffset> onSide, SidePassFigures figures)
    {
        if (Evaluate(encounter, 0).MissNm >= figures.AimNm)
        {
            return SidePassRefusal.OtherSide;
        }

        if (IsHeadOn(encounter))
        {
            return SidePassRefusal.HeadOnNoRoom;
        }

        return onSide.Exists(o => o.PassesAhead && (o.MissNm >= figures.AcceptNm)) ? SidePassRefusal.OnlyByPassingAhead : SidePassRefusal.TooClose;
    }

    private static bool IsHeadOn(SidePassEncounter encounter) =>
        (GeoMath.AbsBearingDifference(encounter.CourseTrueDeg, encounter.Traffic.TrackTrueDeg + 180.0) <= HeadOnDeg)
        && !IsOpening(encounter, encounter.CourseTrueDeg);

    /// <summary>A vector over the ground: NM, or knots.</summary>
    private readonly record struct Plane(double East, double North)
    {
        public double Length => Math.Sqrt(Dot(this));

        public static Plane Along(double trueDeg, double length)
        {
            double rad = trueDeg * (Math.PI / 180.0);
            return new Plane(length * Math.Sin(rad), length * Math.Cos(rad));
        }

        public double Dot(Plane other) => (East * other.East) + (North * other.North);

        public Plane Plus(Plane other, double times) => new(East + (other.East * times), North + (other.North * times));
    }

    /// <summary>One straight stretch of the aircraft's path, seen from the aircraft: the traffic's place at its start and its motion.</summary>
    private readonly record struct Stretch(Plane Traffic, Plane Motion, double OwnTrackDeg, double TrafficTrackDeg)
    {
        /// <summary>The stretch flown on <paramref name="trackDeg"/> after <paramref name="lagHours"/> on the present track.</summary>
        public static Stretch From(SidePassEncounter encounter, double trackDeg, double lagHours)
        {
            (GroundMotion own, GroundMotion traffic) = (encounter.Own, encounter.Traffic);
            var place = Plane.Along(GeoMath.BearingTo(own.Position, traffic.Position), GeoMath.DistanceNm(own.Position, traffic.Position));
            var trafficMotion = Plane.Along(traffic.TrackTrueDeg, traffic.SpeedKts);
            Plane whileTurning = trafficMotion.Plus(Plane.Along(own.TrackTrueDeg, own.SpeedKts), -1.0);
            Plane onTrack = trafficMotion.Plus(Plane.Along(trackDeg, own.SpeedKts), -1.0);
            return new Stretch(place.Plus(whileTurning, lagHours), onTrack, trackDeg, traffic.TrackTrueDeg);
        }

        public double RangeRate() => Traffic.Dot(Motion);

        /// <summary>The closest approach within <paramref name="hours"/>, at the start when the two already diverge, and the side there.</summary>
        public (double Miss, WingSide Side) ClosestWithin(double hours)
        {
            double closing = Motion.Dot(Motion);
            double at = (closing < 1e-9) ? 0.0 : Math.Clamp(-RangeRate() / closing, 0.0, hours);
            Plane there = Traffic.Plus(Motion, at);
            double bearing = Math.Atan2(there.East, there.North) * (180.0 / Math.PI);
            WingSide side = (GeoMath.SignedBearingDifference(OwnTrackDeg, bearing) >= 0.0) ? WingSide.Right : WingSide.Left;
            return (there.Length, side);
        }

        public bool StandsOnTrackAhead() => (Math.Abs(OffTrackLine()) <= OnTrackLineNm) && (AheadOfTraffic(0.0) > 0.0);

        /// <summary>Whether the aircraft crosses the traffic's track line within <paramref name="hours"/>, ahead of the traffic.</summary>
        public bool CrossesAheadWithin(double hours)
        {
            double rate = -Motion.Dot(Plane.Along(TrafficTrackDeg + 90.0, 1.0));
            if (Math.Abs(rate) < 1e-6)
            {
                return false;
            }

            double at = -OffTrackLine() / rate;
            return (at >= 0.0) && (at <= hours) && (AheadOfTraffic(at) > 0.0);
        }

        /// <summary>How far the aircraft is right of the traffic's track line at the start.</summary>
        private double OffTrackLine() => -Traffic.Dot(Plane.Along(TrafficTrackDeg + 90.0, 1.0));

        private double AheadOfTraffic(double hours) => -Traffic.Plus(Motion, hours).Dot(Plane.Along(TrafficTrackDeg, 1.0));
    }
}
