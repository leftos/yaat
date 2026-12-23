using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Commands;

/// <summary>
/// Where a predicted obstacle departure climb starts: the departure end of the runway (DER), its elevation in feet MSL, the
/// runway's true heading, and the magnetic declination at the DER, which turns the legs' magnetic courses true.
/// </summary>
internal sealed record OdpPredictionStart(LatLon Der, double DerElevationFt, double RunwayTrueDeg, double DeclinationDeg)
{
    /// <summary>
    /// The start at the runway's departure end with <paramref name="declinationDeg"/>, else the declination at the DER at the
    /// display evaluation day (<see cref="MagneticDeclination.EvaluationDateUtc"/>); null for no such runway.
    /// </summary>
    internal static OdpPredictionStart? At(string airport, string runway, double? declinationDeg)
    {
        if (NavigationDatabase.Instance.GetRunway(airport, runway) is not { } info)
        {
            return null;
        }

        var der = new LatLon(info.EndLatitude, info.EndLongitude);
        double declination = declinationDeg ?? MagneticDeclination.GetDeclination(der, MagneticDeclination.EvaluationDateUtc);
        return new OdpPredictionStart(der, info.EndElevationFt, info.TrueHeading.Degrees, declination);
    }
}

/// <summary>One second of a predicted climb: the distance flown from the DER along the track, and the altitude in feet MSL.</summary>
internal readonly record struct OdpClimbSample(double DistanceNm, double AltitudeFt);

/// <summary>
/// The altitude a type reaches at an obstacle departure's crossing, flown in still air in one-second steps from 35 ft over the
/// DER: runway heading to 400 ft above the DER, then each leg in turn at the type's initial climb speed (no faster than the
/// leg's speed limit) and climb rate up to its ceiling, turning at its turn rate the way a leg publishes when the sim would
/// fly it so (<see cref="PredictedFlight.ArmTurn"/>). A climb hold is left at the fix at or above its altitude. A leg
/// whose end depends on more than the climb and the track (VM, FM, CD, VD, CR, VR, a climb over the airport) makes the climb
/// not predictable.
/// </summary>
internal static class OdpClimbPredictor
{
    private static readonly ILogger Log = SimLog.CreateLogger("OdpClimbPredictor");

    private const int MaxSteps = 3600;
    private const double DerCrossingHeightFt = 35;
    private const double TurnHeightFt = 400;
    private const double FixReachedNm = 0.5;

    private enum LegEnd
    {
        Flying,
        Reached,
        Unpredictable,
    }

    /// <summary>A leg's steering this second: the true heading to fly, and whether the leg has ended.</summary>
    private readonly record struct Steering(double HeadingTrueDeg, LegEnd End);

    /// <summary>The prediction's next second: a heading to fly, else its end with the altitude at the crossing (null for none).</summary>
    private readonly record struct Step(double HeadingTrueDeg, bool Ended, double? CrossedAtFt)
    {
        internal static Step Fly(double headingTrueDeg) => new(headingTrueDeg, false, null);

        internal static Step Stop(double? crossedAtFt) => new(0, true, crossedAtFt);
    }

    private static readonly Steering NotPredictable = new(0, LegEnd.Unpredictable);

    /// <summary>
    /// One second of the climb walker (<see cref="Walk"/>): whether the climb ended (with the crossing's altitude, null for none),
    /// else the sample flown that second.
    /// </summary>
    private readonly record struct ClimbStep(bool Ended, double? CrossedAtFt, OdpClimbSample Sample);

    /// <summary>
    /// The altitude in feet MSL at the end of the first leg with a crossing floor (<see cref="ProcedureLeg.CrossingAtOrAboveFt"/>);
    /// null when no leg has one, a leg before it is not predictable, or it is not reached within an hour.
    /// </summary>
    internal static double? AltitudeAtCrossing(IReadOnlyList<ProcedureLeg> legs, OdpPredictionStart start, string type, AircraftCategory cat)
    {
        foreach (ClimbStep step in Walk(legs, start, type, cat))
        {
            if (step.Ended)
            {
                return step.CrossedAtFt;
            }
        }

        Log.NoCrossingReachedWithinS(type, MaxSteps);
        return null;
    }

    /// <summary>
    /// The climb along the legs as <see cref="AltitudeAtCrossing"/> flies it, one sample a second from 35 ft over the DER (distance
    /// 0), the distance summed along the track flown; it ends when the last leg ends, at a crossing, at a leg not predictable, or
    /// after an hour.
    /// </summary>
    internal static List<OdpClimbSample> AltitudeAlongTrack(
        IReadOnlyList<ProcedureLeg> legs,
        OdpPredictionStart start,
        string type,
        AircraftCategory cat
    )
    {
        List<OdpClimbSample> samples = [new OdpClimbSample(0, start.DerElevationFt + DerCrossingHeightFt)];
        foreach (ClimbStep step in Walk(legs, start, type, cat))
        {
            if (step.Ended)
            {
                break;
            }

            samples.Add(step.Sample);
        }

        return samples;
    }

    /// <summary>
    /// The climb flown once per second from the DER: runway heading up to 400 ft above the DER, then each leg in turn at the
    /// type's initial climb speed (no faster than the leg's speed limit), turning the way the leg publishes when the sim would fly
    /// it so (<see cref="PredictedFlight.ArmTurn"/>). Yields a second's sample, or the end of the climb: at a crossing with its
    /// altitude, at a leg not predictable or the last leg's end with null, for at most an hour.
    /// </summary>
    private static IEnumerable<ClimbStep> Walk(IReadOnlyList<ProcedureLeg> legs, OdpPredictionStart start, string type, AircraftCategory cat)
    {
        var flight = new PredictedFlight(start, type, cat);
        double turnAltitudeFt = start.DerElevationFt + TurnHeightFt;
        int index = 0;
        double distanceNm = 0;
        for (int second = 0; second < MaxSteps; second++)
        {
            bool climbingOut = flight.AltitudeFt < turnAltitudeFt;
            Step step = climbingOut ? Step.Fly(start.RunwayTrueDeg) : Sequence(legs, ref index, flight);
            if (step.Ended)
            {
                yield return new ClimbStep(true, step.CrossedAtFt, default);
                yield break;
            }

            if (!climbingOut)
            {
                flight.ArmTurn(index, legs[index], step.HeadingTrueDeg);
            }

            flight.Fly(step.HeadingTrueDeg, legs.ElementAtOrDefault(index)?.SpeedLimit?.MaxKias);
            distanceNm += GeoMath.DistanceNm(flight.Previous, flight.Position);
            yield return new ClimbStep(false, null, new OdpClimbSample(distanceNm, flight.AltitudeFt));
        }
    }

    /// <summary>The steering of the leg flown now, sequencing every leg that has ended; the end at a crossing or a leg not predictable.</summary>
    private static Step Sequence(IReadOnlyList<ProcedureLeg> legs, ref int index, PredictedFlight flight)
    {
        while (index < legs.Count)
        {
            ProcedureLeg leg = legs[index];
            Steering steering = Steer(leg, legs.ElementAtOrDefault(index + 1), flight);
            if (steering.End == LegEnd.Unpredictable)
            {
                return Step.Stop(null);
            }

            if (steering.End == LegEnd.Flying)
            {
                return Step.Fly(steering.HeadingTrueDeg);
            }

            if (leg.CrossingAtOrAboveFt is not null)
            {
                return Step.Stop(flight.AltitudeFt);
            }

            flight.Leave(leg);
            index++;
        }

        return Step.Stop(null);
    }

    private static Steering Steer(ProcedureLeg leg, ProcedureLeg? next, PredictedFlight flight) =>
        leg.Type switch
        {
            ProcedureLegType.HeadingToAltitude or ProcedureLegType.CourseToAltitude => ToAltitude(leg, flight),
            ProcedureLegType.HeadingToIntercept or ProcedureLegType.CourseToIntercept => ToIntercept(leg, next, flight),
            ProcedureLegType.CourseToFix => OnCourseToFix(leg, flight),
            ProcedureLegType.DirectToFix or ProcedureLegType.TrackToFix or ProcedureLegType.InitialFix or ProcedureLegType.Arc => DirectToFix(
                leg,
                flight
            ),
            ProcedureLegType.HoldToAltitude => new Steering(flight.HeadingTrueDeg, LegEnd.Reached),
            _ => NotPredictable,
        };

    /// <summary>A VA or CA leg: its heading or course, ended at its altitude.</summary>
    private static Steering ToAltitude(ProcedureLeg leg, PredictedFlight flight)
    {
        bool reached = (leg.TargetAltitudeFt is not { } target) || (flight.AltitudeFt >= target);
        return new Steering(flight.TrueOf(leg.CourseMagnetic), reached ? LegEnd.Reached : LegEnd.Flying);
    }

    /// <summary>
    /// A VI or CI leg: its heading or course, ended when the cross-track distance to the next leg's course line changes sign; not
    /// predictable when the next leg has no course line through a fix.
    /// </summary>
    private static Steering ToIntercept(ProcedureLeg leg, ProcedureLeg? next, PredictedFlight flight)
    {
        if ((next?.FixPosition is not { } anchor) || (next.CourseMagnetic is not { } course))
        {
            return NotPredictable;
        }

        var line = new TrueHeading(flight.TrueOf(course));
        double now = GeoMath.SignedCrossTrackDistanceNm(flight.Position, anchor, line);
        double before = GeoMath.SignedCrossTrackDistanceNm(flight.Previous, anchor, line);
        bool crossed = (now == 0) || (Math.Sign(now) != Math.Sign(before));
        return new Steering(flight.TrueOf(leg.CourseMagnetic), crossed ? LegEnd.Reached : LegEnd.Flying);
    }

    /// <summary>A CF leg: onto its course line through the fix (<see cref="CourseLineSteering"/>), ended near the fix.</summary>
    private static Steering OnCourseToFix(ProcedureLeg leg, PredictedFlight flight)
    {
        if ((leg.FixPosition is not { } fix) || (leg.CourseMagnetic is not { } course))
        {
            return DirectToFix(leg, flight);
        }

        TrueHeading heading = CourseLineSteering.HeadingToward(flight.Position, fix, new TrueHeading(flight.TrueOf(course)));
        return new Steering(heading.Degrees, Reached(flight, fix));
    }

    /// <summary>A DF, TF, IF or arc leg: the bearing to its fix, ended near the fix; not predictable with no fix position.</summary>
    private static Steering DirectToFix(ProcedureLeg leg, PredictedFlight flight) =>
        (leg.FixPosition is { } fix) ? new Steering(GeoMath.BearingTo(flight.Position, fix), Reached(flight, fix)) : NotPredictable;

    private static LegEnd Reached(PredictedFlight flight, LatLon fix) =>
        (GeoMath.DistanceNm(flight.Position, fix) <= FixReachedNm) ? LegEnd.Reached : LegEnd.Flying;

    /// <summary>The predicted aircraft: its position (and the one a second before), altitude and true heading.</summary>
    private sealed class PredictedFlight
    {
        private readonly string _type;
        private readonly AircraftCategory _category;
        private readonly double _declinationDeg;
        private readonly double _climbSpeedKias;
        private readonly double _turnRateDegPerSec;
        private readonly double _ceilingFt;
        private readonly double _initialClimbRateFpm;
        private readonly bool _decaysToCeiling;
        private readonly double _takeoffClimbTopFt;
        private int _armedLeg = -1;
        private TurnDirection? _publishedTurn;

        internal PredictedFlight(OdpPredictionStart start, string type, AircraftCategory category)
        {
            _type = type;
            _category = category;
            _declinationDeg = start.DeclinationDeg;
            _climbSpeedKias = AircraftPerformance.InitialClimbSpeed(type, category);
            _turnRateDegPerSec = AircraftPerformance.TurnRate(type, category);
            _ceilingFt = AircraftPerformance.Ceiling(type) ?? double.MaxValue;
            _initialClimbRateFpm = AircraftPerformance.InitialClimbRate(type, category);
            _decaysToCeiling = AircraftPerformance.DecaysToCeiling(type);
            _takeoffClimbTopFt = start.DerElevationFt + TurnHeightFt;
            Position = start.Der;
            Previous = start.Der;
            AltitudeFt = start.DerElevationFt + DerCrossingHeightFt;
            HeadingTrueDeg = start.RunwayTrueDeg;
        }

        internal LatLon Position { get; private set; }

        internal LatLon Previous { get; private set; }

        internal double AltitudeFt { get; private set; }

        internal double HeadingTrueDeg { get; private set; }

        /// <summary>A magnetic course or heading made true; the present heading for none.</summary>
        internal double TrueOf(double? magneticDeg) => (magneticDeg is { } magnetic) ? Normalized(magnetic + _declinationDeg) : HeadingTrueDeg;

        /// <summary>
        /// One second: the turn toward the heading (<see cref="TurnToward"/>), the move at the true airspeed, and the climb, no higher than
        /// the type's ceiling.
        /// </summary>
        internal void Fly(double targetTrueDeg, int? maxKias)
        {
            double turn = TurnToward(targetTrueDeg);
            HeadingTrueDeg = Normalized(HeadingTrueDeg + Math.Clamp(turn, -_turnRateDegPerSec, _turnRateDegPerSec));
            double kias = (maxKias is { } limit) ? Math.Min(_climbSpeedKias, limit) : _climbSpeedKias;
            double tasKts = WindInterpolator.IasToTas(kias, AltitudeFt);
            Previous = Position;
            Position = GeoMath.ProjectPoint(Position, new TrueHeading(HeadingTrueDeg), tasKts / 3600.0);
            AltitudeFt = Math.Min(AltitudeFt + (ClimbRateNowFpm() / 60.0), _ceilingFt);
        }

        /// <summary>
        /// The climb rate flown this second. Up to 400 ft above the field the takeoff commands the initial climb rate
        /// (<c>TakeoffPhase.SetInitialClimbTargets</c>, cleared when <c>InitialClimbPhase</c> starts there), which the physics caps
        /// for a type whose rate decays to its ceiling at <see cref="AircraftPerformance.DecayingClimbRateHeadroom"/> times its
        /// rate at its altitude; above it, and for any other type, the profile rate.
        /// </summary>
        private double ClimbRateNowFpm()
        {
            double profileFpm = AircraftPerformance.ClimbRate(_type, _category, AltitudeFt);
            if (!_decaysToCeiling || (AltitudeFt >= _takeoffClimbTopFt))
            {
                return profileFpm;
            }

            return Math.Min(_initialClimbRateFpm, profileFpm * AircraftPerformance.DecayingClimbRateHeadroom);
        }

        /// <summary>
        /// Arms the published turn of the leg at <paramref name="index"/> the first second it is flown, as the sim arms a direct-to-fix
        /// leg's (<see cref="DepartureProcedurePhase.ArmsPublishedTurn"/>): flown that way when the turn that way to the leg's
        /// heading is from 10 to 270 degrees, else the shorter way.
        /// </summary>
        internal void ArmTurn(int index, ProcedureLeg leg, double targetTrueDeg)
        {
            if (index == _armedLeg)
            {
                return;
            }

            _armedLeg = index;
            bool armed = (leg.Turn is { } turn) && DepartureProcedurePhase.ArmsPublishedTurn(turn, HeadingTrueDeg, targetTrueDeg);
            _publishedTurn = armed ? leg.Turn : null;
        }

        /// <summary>
        /// The signed turn to the heading, positive right: the armed published turn's way while it still arms
        /// (<see cref="DepartureProcedurePhase.ArmsPublishedTurn"/>), which ends it within 10 degrees of the heading; else the shorter way.
        /// </summary>
        private double TurnToward(double targetTrueDeg)
        {
            double rightWay = Normalized(targetTrueDeg - HeadingTrueDeg);
            if ((_publishedTurn is { } turn) && DepartureProcedurePhase.ArmsPublishedTurn(turn, HeadingTrueDeg, targetTrueDeg))
            {
                return (turn == TurnDirection.Right) ? rightWay : rightWay - 360;
            }

            _publishedTurn = null;
            return (rightWay > 180) ? rightWay - 360 : rightWay;
        }

        /// <summary>The end of a leg: a climb hold is left at its fix at or above its altitude.</summary>
        internal void Leave(ProcedureLeg leg)
        {
            if ((leg.Type != ProcedureLegType.HoldToAltitude) || (leg.FixPosition is not { } fix))
            {
                return;
            }

            Position = fix;
            Previous = fix;
            AltitudeFt = Math.Max(AltitudeFt, leg.TargetAltitudeFt ?? AltitudeFt);
        }

        private static double Normalized(double degrees) => ((degrees % 360) + 360) % 360;
    }
}

internal static partial class OdpClimbPredictorLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Type}: no crossing reached within {Seconds} s")]
    internal static partial void NoCrossingReachedWithinS(this ILogger logger, string type, int seconds);
}
