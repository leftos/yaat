using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Tower;

/// <summary>A pilot cleared for takeoff who looks down the runway.</summary>
/// <param name="Pilot">His aircraft.</param>
/// <param name="From">Where he looks from: the bar while he has yet to pass it, else where he is.</param>
/// <param name="Runway">The runway end he departs from.</param>
/// <param name="Layout">The airport's ground layout; may be null.</param>
/// <param name="Weather">The weather; may be null.</param>
internal readonly record struct RunwayLookout(
    AircraftState Pilot,
    LatLon From,
    RunwayInfo Runway,
    AirportGroundLayout? Layout,
    WeatherProfile? Weather
);

/// <summary>
/// Whether a pilot cleared for takeoff notices another aircraft on the runway ahead: by its size, what it does, how far it is and the
/// visibility. He trusts the clearance and gives it up only for traffic he would see, so an aircraft two miles down the runway can escape him.
/// This is the pilot's alone: the towers and the separation rules count every aircraft on the runway. No paragraph says how far a pilot sees
/// an aircraft on a runway, so every distance here is a judgement. Night changes none of them.
/// </summary>
internal static class RunwayTrafficNotice
{
    private const double FeetPerStatuteMile = 5280.0;

    /// <summary>
    /// The part of the reported visibility he makes out an aircraft on the ground within. A judgement: the report is of large, contrasting marks.
    /// </summary>
    private const double VisibilityShare = 0.5;

    /// <summary>Ground speed (kts) from which its movement draws the eye. A judgement, faster than any taxi.</summary>
    private const double FastGroundSpeedKts = 30.0;

    private enum Size
    {
        Light,
        Medium,
        Heavy,
    }

    private enum Look
    {
        /// <summary>Turning off, or stopped at an exit with a part over the pavement: beside the runway he looks down.</summary>
        TurningOff,

        /// <summary>Its whole length in view, or moving fast enough to draw the eye.</summary>
        SideOnOrFast,

        /// <summary>Lined up, holding or rolling slowly: only its tail in view.</summary>
        InLine,
    }

    /// <summary>
    /// Whether he notices <paramref name="other"/>: always when Tower named it to him; else within half the airport's reported visibility, when it
    /// comes toward him or is within its distance (<see cref="DistanceFt"/>).
    /// </summary>
    /// <param name="lookout">The pilot, and where he looks from.</param>
    /// <param name="other">An aircraft on or over his runway.</param>
    /// <returns>True when he notices it.</returns>
    public static bool Notices(RunwayLookout lookout, AircraftState other)
    {
        if (IsNamedToHim(lookout.Pilot, other))
        {
            return true;
        }

        double awayFt = GeoMath.DistanceNm(lookout.From, other.Position) * GeoMath.FeetPerNm;
        return (awayFt <= VisibilityCapFt(lookout))
            && (ComesToward(other, lookout.From) || (awayFt <= DistanceFt(SizeOf(other), LookOf(other, lookout))));
    }

    /// <summary>An aircraft that landed on <paramref name="runway"/>, from either end, and has left its centreline for its exit.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="runway">The runway.</param>
    /// <returns>True from the start of its turn; false while it rolls to the turn or back along the runway to an exit behind it.</returns>
    public static bool IsTurningOff(AircraftState aircraft, RunwayInfo runway) =>
        (aircraft.Phases?.CurrentPhase is RunwayExitPhase { IsOnCenterline: false, IsOnApproachLeg: false, IsBacktracking: false })
        && IsLeaving(aircraft, runway);

    /// <summary>An aircraft in its exit from <paramref name="runway"/>, landed from either end, or stopped after it.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="runway">The runway.</param>
    /// <returns>False for an aircraft leaving another runway, wherever it is.</returns>
    public static bool IsLeaving(AircraftState aircraft, RunwayInfo runway) =>
        aircraft.Phases?.CurrentPhase switch
        {
            RunwayExitPhase exit => IsExitedRunway(exit.RunwayId, aircraft, runway),
            HoldingAfterExitPhase hold => IsExitedRunway(hold.RunwayId, aircraft, runway),
            HoldingInPositionPhase { TailInsideRunway: { } inside } => IsExitedRunway(inside, aircraft, runway),
            _ => false,
        };

    /// <summary>
    /// The phase's own runway counts before the assigned one, which a later clearance changes; that one still tells the airport, since
    /// designators repeat.
    /// </summary>
    private static bool IsExitedRunway(string? exited, AircraftState aircraft, RunwayInfo runway)
    {
        if ((aircraft.Phases?.AssignedRunway is { } assigned) && !NavigationDatabase.AirportIdsMatch(assigned.AirportId, runway.AirportId))
        {
            return false;
        }

        return (exited is not null)
            ? RunwayIdentifier.Parse(exited).Overlaps(runway.Id)
            : aircraft.Phases?.AssignedRunway?.Id.Overlaps(runway.Id) ?? false;
    }

    /// <summary>
    /// Feet from him within which he notices it by day. The least of them, 1,500 ft, is the distance within which nothing escapes him.
    /// </summary>
    private static double DistanceFt(Size size, Look look) =>
        (size, look) switch
        {
            (Size.Light, Look.SideOnOrFast) => 3000,
            (Size.Light, Look.InLine) => 2000,
            (Size.Light, _) => 1500,
            (Size.Medium, Look.SideOnOrFast) => 6000,
            (Size.Medium, Look.InLine) => 4500,
            (Size.Medium, _) => 3000,
            (_, Look.SideOnOrFast) => 8000,
            (_, Look.InLine) => 6000,
            _ => 4000,
        };

    /// <summary>A small jet counts as medium: it is longer than the propeller aircraft of its wake class.</summary>
    private static Size SizeOf(AircraftState aircraft)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        return WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category) switch
        {
            WakeTurbulenceData.WakeClass.Super or WakeTurbulenceData.WakeClass.Heavy => Size.Heavy,
            WakeTurbulenceData.WakeClass.Small when category != AircraftCategory.Jet => Size.Light,
            _ => Size.Medium,
        };
    }

    private static Look LookOf(AircraftState other, RunwayLookout lookout)
    {
        if (IsTurningOff(other, lookout.Runway) || HasStoppedAtAnExit(other, lookout))
        {
            return Look.TurningOff;
        }

        double offHeadingDeg = GeoMath.AbsBearingDifference(other.TrueHeading.Degrees, lookout.Runway.TrueHeading.Degrees);
        double offAxisDeg = Math.Min(offHeadingDeg, 180 - offHeadingDeg);
        return ((other.GroundSpeed >= FastGroundSpeedKts) || (offAxisDeg > RunwayOccupancy.SurfaceAxisToleranceDeg))
            ? Look.SideOnOrFast
            : Look.InLine;
    }

    /// <summary>
    /// Stopped after its exit from his runway with a part of it over the pavement or its tail inside the runway's line; one stopped on the
    /// centreline is in line.
    /// </summary>
    private static bool HasStoppedAtAnExit(AircraftState other, RunwayLookout lookout)
    {
        if (!IsLeaving(other, lookout.Runway))
        {
            return false;
        }

        bool isOffTheCentreline = RunwayHoldBars.CentrelineFt(lookout.Runway, other.Position) > RunwayOccupancy.LateralSlackFt;
        return (isOffTheCentreline && RunwayOccupancy.IsTailInsideRunwayState(other))
            || (RunwayOccupancy.Classify(other, lookout.Runway, lookout.Layout)?.Kind == RunwayUseKind.Fouling);
    }

    private static double VisibilityCapFt(RunwayLookout lookout) =>
        lookout.Weather?.GetWeatherForAirport(lookout.Runway.AirportId)?.VisibilityStatuteMiles is { } miles
            ? miles * FeetPerStatuteMile * VisibilityShare
            : double.MaxValue;

    /// <summary>Traffic he has reported in sight, or that he was told of and still looks for.</summary>
    private static bool IsNamedToHim(AircraftState pilot, AircraftState other) =>
        IsCallsignOf(pilot.Approach.LastReportedTrafficCallsign, other)
        || IsCallsignOf(pilot.PendingObservations.OfType<TrafficAcquisitionObservation>().FirstOrDefault()?.TargetCallsign, other);

    private static bool IsCallsignOf(string? callsign, AircraftState other) =>
        string.Equals(callsign, other.Callsign, StringComparison.OrdinalIgnoreCase);

    private static bool ComesToward(AircraftState other, LatLon him) =>
        !GroundWaitChain.StandsStill(other)
        && (GeoMath.AbsBearingDifference(other.TrueTrack.Degrees, GeoMath.BearingTo(other.Position, him)) <= RunwayOccupancy.SurfaceAxisToleranceDeg);
}
