using Yaat.ControllerAi.Runways;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim;

/// <summary>
/// The air↔ground frame conversions for <see cref="AircraftState.IndicatedAirspeed"/>.
/// On the ground that field carries groundspeed (the aircraft is wheel-constrained: taxi
/// speeds, rollout coast/exit speeds, and braking rates are all ground-frame quantities,
/// and track = heading, because the gear resists lateral wind; the first seconds after a
/// crabbed touchdown are the exception, when the track is the steering target the nose is
/// still swinging onto, see <see cref="TouchDown"/>; a pushback moves along its own direction). Airborne
/// it carries indicated airspeed. Wind and air density therefore enter the ground frame at
/// exactly the transitions: rotation happens at Vr INDICATED — a headwind shortens the
/// ground roll by the v² law and lowers the surface-radar groundspeed at rotation — and
/// touchdown groundspeed is touchdown TAS minus the headwind component, or for a crabbed touchdown the
/// speed over the ground along the track. Every phase that
/// flips <c>IsOnGround</c> with meaningful speed must route through these helpers so the
/// conversion has exactly one implementation.
/// </summary>
public static class GroundFrame
{
    /// <summary>The ground speed below which an airborne aircraft holds its place.</summary>
    private const double HoldingItsPlaceMaxKts = 1;

    /// <summary>
    /// The indicated airspeed corresponding to a ground-frame speed at the aircraft's
    /// current altitude and cached headwind: TAS = GS + headwind, then density-corrected
    /// to IAS. Used to gate rotation during the takeoff roll.
    /// </summary>
    public static double IasForGroundSpeed(AircraftState aircraft, double groundSpeedKts) =>
        WindInterpolator.TasToIas(groundSpeedKts + aircraft.HeadwindKts, aircraft.Altitude);

    /// <summary>
    /// Air → ground at touchdown: converts the airborne IAS to wheel speed
    /// (TAS − headwind, floored at 0) and flips <see cref="AircraftState.IsOnGround"/>.
    /// </summary>
    public static void EnterGround(AircraftState aircraft, double iasKts)
    {
        double tas = WindInterpolator.IasToTas(iasKts, aircraft.Altitude);
        aircraft.IsOnGround = true;
        aircraft.IndicatedAirspeed = Math.Max(0, tas - aircraft.HeadwindKts);
    }

    /// <summary>How long the nose takes to swing onto the runway after a crabbed touchdown: a judgement, taken from no reference.</summary>
    private const double CrabRemovalSeconds = 2.0;

    /// <summary>The angle between nose and track up to which a touchdown counts as straight: a judgement, taken from no reference.</summary>
    private const double StraightTouchdownDeg = 1.0;

    /// <summary>
    /// The farthest off the runway's heading a nose counts as crabbed: the largest crab and the largest correction toward the
    /// centerline together. A nose farther off is an unfinished turn. A judgement, taken from no reference.
    /// </summary>
    private const double MaxCrabbedNoseDeg = FlightPhysics.MaxSmoothedWindCorrectionDeg + LandingPhase.MaxCenterlineCorrectionDeg;

    /// <summary>
    /// The farthest off the runway's heading the track of a crabbed aircraft lies: a crab keeps the track on the runway, so a track
    /// farther off is an unfinished turn, however far off the nose. A judgement, taken from no reference.
    /// </summary>
    private const double MaxCrabbedTrackDeg = 10.0;

    /// <summary>
    /// The touchdown of a landing: <see cref="EnterGround"/> and, when the nose is crabbed off the track, the start of the
    /// crab's removal (<see cref="AircraftGroundOps.CrabRemovalSecondsLeft"/>). The pilot aligns the nose with the direction of
    /// movement (Airplane Flying Handbook ch. 9, "Crosswind Touchdown"); rolling along the crabbed nose instead would swerve
    /// the aircraft upwind. The wheels then start at the speed over the ground along that track, not at its part along the nose. An
    /// aircraft still turning onto the runway (<see cref="MaxCrabbedNoseDeg"/>, <see cref="MaxCrabbedTrackDeg"/>) starts none: it
    /// turns at the ground rate.
    /// </summary>
    public static void TouchDown(AircraftState aircraft, double iasKts, TrueHeading runwayHeading)
    {
        EnterGround(aircraft, iasKts);
        bool crabbed =
            (aircraft.TrueHeading.AbsAngleTo(aircraft.TrueTrack) > StraightTouchdownDeg)
            && (aircraft.TrueHeading.AbsAngleTo(runwayHeading) <= MaxCrabbedNoseDeg)
            && (aircraft.TrueTrack.AbsAngleTo(runwayHeading) <= MaxCrabbedTrackDeg);
        aircraft.Ground.CrabRemovalSecondsLeft = crabbed ? CrabRemovalSeconds : null;
        if (crabbed)
        {
            aircraft.IndicatedAirspeed = SpeedOverGroundKts(aircraft, iasKts);
        }
    }

    /// <summary>The ground speed <paramref name="iasKts"/> gives in the air on the present heading and in the cached wind.</summary>
    private static double SpeedOverGroundKts(AircraftState aircraft, double iasKts)
    {
        double tasKts = WindInterpolator.IasToTas(iasKts, aircraft.Altitude);
        double headingRad = aircraft.TrueHeading.Degrees * (Math.PI / 180.0);
        double northKts = (tasKts * Math.Cos(headingRad)) + aircraft.WindComponents.N;
        double eastKts = (tasKts * Math.Sin(headingRad)) + aircraft.WindComponents.E;
        return Math.Sqrt((northKts * northKts) + (eastKts * eastKts));
    }

    /// <summary>
    /// Ground → air at liftoff: the field becomes indicated airspeed at the given value
    /// (rotation happens AT Vr indicated, so no conversion is needed — the ground-frame
    /// speed it implies was what the roll built up to).
    /// Leaving the ground ends a MON's ground monitoring (<see cref="AircraftState.EndGroundMonitoring"/>).
    /// </summary>
    public static void LeaveGround(AircraftState aircraft, double iasKts)
    {
        LiftIntoAirTaxi(aircraft, iasKts);
        aircraft.EndGroundMonitoring();
    }

    /// <summary>
    /// Ground → air for a helicopter's air taxi: the frame conversion of <see cref="LeaveGround"/>, but the aircraft stays under
    /// ground control, so a MON's monitoring mark stays. The runways its follow holds short of go: it is off the ground they lie on.
    /// </summary>
    public static void LiftIntoAirTaxi(AircraftState aircraft, double iasKts)
    {
        aircraft.IsOnGround = false;
        aircraft.Ground.EndFollowWay();
        aircraft.IndicatedAirspeed = iasKts;
    }

    /// <summary>
    /// Ground → air at a runway liftoff (a takeoff, a touch-and-go or a stop-and-go): <see cref="LeaveGround"/>,
    /// one more <see cref="AircraftState.RunwayOperationCount"/>, and the liftoff time and place on
    /// <see cref="AircraftState.LastRunwayUse"/>. A use still on the ground is the roll that ends now and is completed as it is
    /// (its runway, roll start time and place), whatever <paramref name="runway"/> is passed; with none, a new use of
    /// <paramref name="runway"/> is written with no roll start.
    /// </summary>
    public static void LiftOff(AircraftState aircraft, double iasKts, RunwayInfo? runway, double nowSeconds)
    {
        LeaveGround(aircraft, iasKts);
        aircraft.RunwayOperationCount++;
        if (aircraft.LastRunwayUse is { AirborneAtSeconds: null } use)
        {
            aircraft.LastRunwayUse = use with { AirborneAtSeconds = nowSeconds, AirborneAlongFt = AlongFtOnUse(aircraft, runway, use) };
            return;
        }

        if (runway is not null)
        {
            RecordRunwayUse(aircraft, runway, null, nowSeconds, null);
            aircraft.LastRunwayUse = aircraft.LastRunwayUse! with { AirborneAlongFt = AlongPavementFt(aircraft, runway) };
        }
    }

    /// <summary>
    /// Writes a touch-and-go's or stop-and-go's use as it touches down: no times until the liftoff, and where it touched down. With no
    /// <paramref name="runway"/> the last use is left as it is.
    /// </summary>
    /// <param name="aircraft">The aircraft touching down.</param>
    /// <param name="runway">The runway, oriented to the end used.</param>
    public static void RecordTouchdownUse(AircraftState aircraft, RunwayInfo? runway)
    {
        if (runway is not null)
        {
            RecordRunwayUse(aircraft, runway, null, null, null);
            aircraft.LastRunwayUse = aircraft.LastRunwayUse! with { TouchedDownAlongFt = AlongPavementFt(aircraft, runway) };
        }
    }

    /// <summary>
    /// Writes <see cref="AircraftState.LastRunwayUse"/> afresh, replacing the use before it. With no
    /// <paramref name="runway"/> it is left as it is. It is no runway operation:
    /// <see cref="AircraftState.RunwayOperationCount"/> does not change.
    /// </summary>
    /// <param name="aircraft">The aircraft using the runway.</param>
    /// <param name="runway">The runway, oriented to the end used.</param>
    /// <param name="rollStartedAtSeconds">Scenario seconds the takeoff roll began; null for a use without one.</param>
    /// <param name="airborneAtSeconds">Scenario seconds of the liftoff or threshold crossing; null until then.</param>
    /// <param name="rollStartedAlongFt">Where the takeoff roll began (<see cref="AlongPavementFt"/>); null without one and when unknown.</param>
    public static void RecordRunwayUse(
        AircraftState aircraft,
        RunwayInfo? runway,
        double? rollStartedAtSeconds,
        double? airborneAtSeconds,
        double? rollStartedAlongFt
    )
    {
        if (runway is not null)
        {
            aircraft.LastRunwayUse = new LastRunwayUse(
                runway.AirportId,
                runway.Designator,
                rollStartedAtSeconds,
                airborneAtSeconds,
                rollStartedAlongFt
            );
        }
    }

    /// <summary>
    /// Writes the use of a go-around or low approach that ended short of its landing threshold and flies on toward it, as still to come
    /// (<see cref="LastRunwayUse.ToCome"/>), which <see cref="SettleExpectedUse"/> then follows.
    /// </summary>
    /// <param name="aircraft">The aircraft flying to the runway.</param>
    /// <param name="runway">The runway, oriented to the end used.</param>
    /// <param name="threshold">The landing threshold flown to.</param>
    /// <param name="predictedAtSeconds">Scenario seconds at which the aircraft gets there at its present ground speed.</param>
    public static void RecordExpectedRunwayUse(AircraftState aircraft, RunwayInfo runway, LatLon threshold, double predictedAtSeconds)
    {
        aircraft.LastRunwayUse = new LastRunwayUse(runway.AirportId, runway.Designator, null, predictedAtSeconds, null)
        {
            ToCome = new RunwayUseToCome(threshold, runway.TrueHeading),
        };
    }

    /// <summary>
    /// Follows a use that has not been made (<see cref="LastRunwayUse.ToCome"/>). It is removed once the aircraft comes back to land
    /// (<see cref="IsComingBackToLand"/>), made now once the aircraft is at or past the threshold, broken off
    /// (<see cref="LastRunwayUse.IsBrokenOff"/>) for good once it has turned away from the runway (<see cref="HasTurnedOff"/>), and removed
    /// <see cref="LastRunwayUse.LongestWakeSeconds"/> past the predicted second. Nothing for an aircraft on the ground or with no such use.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="nowSeconds">Scenario seconds now.</param>
    public static void SettleExpectedUse(AircraftState aircraft, double nowSeconds)
    {
        if (aircraft.IsOnGround || (aircraft.LastRunwayUse is not { ToCome: { } toCome } use))
        {
            return;
        }

        if (IsComingBackToLand(aircraft))
        {
            aircraft.LastRunwayUse = null;
            return;
        }

        if (use.IsToCome && (GeoMath.AlongTrackDistanceNm(aircraft.Position, toCome.Threshold, toCome.RunwayHeading) >= 0))
        {
            aircraft.LastRunwayUse = use with { AirborneAtSeconds = nowSeconds, ToCome = null };
            return;
        }

        if (use.IsToCome && HasTurnedOff(aircraft, use, toCome.RunwayHeading))
        {
            aircraft.LastRunwayUse = use with { ToCome = toCome with { BrokenOff = true } };
        }

        if (nowSeconds - use.AirborneAtSeconds > LastRunwayUse.LongestWakeSeconds)
        {
            aircraft.LastRunwayUse = null;
        }
    }

    /// <summary>
    /// Whether the aircraft is an arrival again: cleared to land, or on final or landing, which is where one cleared for a low approach, a
    /// touch-and-go, a stop-and-go or the option counts, since it writes its own use at the runway.
    /// </summary>
    private static bool IsComingBackToLand(AircraftState aircraft) =>
        aircraft.Phases
            is { LandingClearance: ClearanceType.ClearedToLand }
                or { CurrentPhase: FinalApproachPhase or LandingPhase or HelicopterLandingPhase };

    /// <summary>
    /// Whether the aircraft has turned away from the runway of <paramref name="use"/>. A turn toward a close parallel is no turn away until the
    /// aircraft has crossed that centreline, and one that holds its place (<see cref="IsHoldingItsPlace"/>) has not turned.
    /// </summary>
    private static bool HasTurnedOff(AircraftState aircraft, LastRunwayUse use, TrueHeading runwayHeading) =>
        !IsHoldingItsPlace(aircraft)
        && (aircraft.TrueTrack.AbsAngleTo(runwayHeading) >= LastRunwayUse.TurnedAwayDeg)
        && !IsCrossingToACloseParallel(aircraft, use);

    /// <summary>Whether the aircraft hangs in one place, as a hovering helicopter does, so that its track says nothing of where it goes.</summary>
    internal static bool IsHoldingItsPlace(AircraftState aircraft) => aircraft.GroundSpeed < HoldingItsPlaceMaxKts;

    /// <summary>Whether <paramref name="aircraft"/>'s track takes it toward the centreline of <paramref name="runway"/>, from either side.</summary>
    internal static bool IsTrackingToward(AircraftState aircraft, RunwayInfo runway)
    {
        var end = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double acrossNm = GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, end, runway.TrueHeading);
        double driftRad = runway.TrueHeading.SignedAngleTo(aircraft.TrueTrack) * Math.PI / 180;
        return acrossNm * Math.Sin(driftRad) < 0;
    }

    /// <summary>
    /// Whether the aircraft flies toward the centreline of a parallel under <see cref="DepartureWake.CloseParallelFt"/> from the runway
    /// <paramref name="use"/> names, either end.
    /// </summary>
    private static bool IsCrossingToACloseParallel(AircraftState aircraft, LastRunwayUse use)
    {
        IReadOnlyList<RunwayInfo> runways = RunwayOccupancy.AirportRunways(use.AirportId);
        if (runways.FirstOrDefault(runway => runway.Id.Contains(use.Designator))?.ForApproach(use.Designator) is not { } own)
        {
            return false;
        }

        return runways
            .Where(runway => !runway.Id.Contains(use.Designator))
            .Select(runway => RunwayOccupancy.AlignedEnd(own.TrueHeading.Degrees, runway))
            .Any(parallel =>
                RunwayGeometry.AreParallelRunways(own, parallel)
                && (RunwayGeometry.CenterlineSeparationNm(own, parallel) * GeoMath.FeetPerNm < DepartureWake.CloseParallelFt)
                && IsTrackingToward(aircraft, parallel)
            );
    }

    /// <summary>
    /// Where <paramref name="aircraft"/> stands on <paramref name="runway"/>: feet from the pavement end in use. Every place on
    /// <see cref="AircraftState.LastRunwayUse"/> is measured so. Null with no runway.
    /// </summary>
    public static double? AlongPavementFt(AircraftState aircraft, RunwayInfo? runway) =>
        runway is null
            ? null
            : GeoMath.AlongTrackDistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading)
                * GeoMath.FeetPerNm;

    /// <summary>
    /// <see cref="AlongPavementFt"/> on the runway <paramref name="use"/> names; null when <paramref name="runway"/> is not that end, since
    /// the use's places would then be measured from two ends.
    /// </summary>
    private static double? AlongFtOnUse(AircraftState aircraft, RunwayInfo? runway, LastRunwayUse use) =>
        (runway is not null)
        && NavigationDatabase.AirportIdsMatch(runway.AirportId, use.AirportId)
        && string.Equals(runway.Designator, use.Designator, StringComparison.OrdinalIgnoreCase)
            ? AlongPavementFt(aircraft, runway)
            : null;
}
