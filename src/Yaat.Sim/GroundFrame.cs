using Yaat.Sim.Data;
using Yaat.Sim.Phases;

namespace Yaat.Sim;

/// <summary>
/// The air↔ground frame conversions for <see cref="AircraftState.IndicatedAirspeed"/>.
/// On the ground that field carries groundspeed (the aircraft is wheel-constrained: taxi
/// speeds, rollout coast/exit speeds, and braking rates are all ground-frame quantities,
/// and track = heading is always correct because the gear resists lateral wind). Airborne
/// it carries indicated airspeed. Wind and air density therefore enter the ground frame at
/// exactly the transitions: rotation happens at Vr INDICATED — a headwind shortens the
/// ground roll by the v² law and lowers the surface-radar groundspeed at rotation — and
/// touchdown groundspeed is touchdown TAS minus the headwind component. Every phase that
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
    /// ground control, so a MON's monitoring mark stays.
    /// </summary>
    public static void LiftIntoAirTaxi(AircraftState aircraft, double iasKts)
    {
        aircraft.IsOnGround = false;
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
