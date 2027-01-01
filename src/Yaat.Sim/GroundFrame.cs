using Yaat.Sim.Phases.Tower;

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
}
