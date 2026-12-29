using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Situation;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Fills the picture's departures, and holds the geometry of the point where a tower transfers one
/// (<see cref="TransferAt"/>, 7110.65 §3-9-3.b.1 and §4-8-12), which the pilot's airborne check-in reads too.
/// </summary>
internal static class DepartureRows
{
    /// <summary>Distance from the departure runway (threshold-to-end segment) at which the transfer becomes due.</summary>
    public const double HandoffClearOfRunwayNm = 0.5;

    /// <summary>
    /// The aircraft's departure row: an airborne aircraft in the <see cref="TowerTrafficRole.Departure"/> role under a tower plan,
    /// neither a shadow nor assigned to a human. Null for any other.
    /// </summary>
    /// <param name="scope">The rule scope of the tick.</param>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="nextPositions">Finds the position that works the departure next.</param>
    /// <returns>The row, or null when the aircraft is no departure of the AI's.</returns>
    public static DepartureOut? RowFor(AiRuleScope scope, AircraftState aircraft, DeparturePosition nextPositions)
    {
        if (
            aircraft.IsShadow
            || aircraft.IsOnGround
            || (aircraft.TowerPlan is not { } plan)
            || (TowerTrafficRoles.RoleOf(aircraft, scope.Tick.Scenario.StudentPosition) != TowerTrafficRole.Departure)
            || scope.Tick.Staffing.IsAssignedToHuman(aircraft.Callsign)
        )
        {
            return null;
        }

        RunwayInfo runway = plan.Runway;
        DepartureTarget? next = nextPositions.Resolve(scope, aircraft, runway.AirportId);
        return new DepartureOut(
            NavigationDatabase.NormalizeAirport(runway.AirportId),
            runway.Designator,
            ClearOfRunwayNm(aircraft, runway),
            IsPastTheTransferPoint(aircraft, plan),
            aircraft.Altitude - runway.ElevationFt,
            next?.Callsign,
            next?.Source,
            IsTunedToRadar(aircraft) || IsOnTheStudentsFrequencyAsItsNextPosition(scope, aircraft, next)
        );
    }

    /// <summary>Whether the aircraft has reached where its plan transfers it (<see cref="TransferAt"/>).</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="plan">Its tower plan.</param>
    /// <returns>True once the transfer point is reached; never on a pattern exit's legs.</returns>
    public static bool IsPastTheTransferPoint(AircraftState aircraft, TowerPlan plan) =>
        plan.TransferAt switch
        {
            TransferAt.RunwayEndHalfMile => ClearOfRunwayNm(aircraft, plan.Runway) >= HandoffClearOfRunwayNm,
            TransferAt.ExitHeading => false,
            TransferAt.PastThreshold => IsClearPastTheThreshold(aircraft, plan.Runway),
            _ => throw new ArgumentOutOfRangeException(nameof(plan), plan.TransferAt, "Not a defined TransferAt value"),
        };

    /// <summary>Distance from the runway's threshold-to-end segment: along the course once past the end, abeam it before.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="runway">The runway.</param>
    /// <returns>The distance in nautical miles.</returns>
    public static double ClearOfRunwayNm(AircraftState aircraft, RunwayInfo runway) =>
        GeoMath.DistanceToSegmentFt(
            aircraft.Position,
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new LatLon(runway.EndLatitude, runway.EndLongitude)
        ) / GeoMath.FeetPerNm;

    /// <summary>
    /// A missed approach's transfer point (7110.65 §4-8-12): <see cref="HandoffClearOfRunwayNm"/> clear of the runway segment and
    /// abeam or past the landing threshold along the runway's course; short of the threshold, also that far from the extended
    /// final centreline (the ray from the threshold outward), so a go-around still on final is not due.
    /// </summary>
    private static bool IsClearPastTheThreshold(AircraftState aircraft, RunwayInfo runway)
    {
        if (ClearOfRunwayNm(aircraft, runway) < HandoffClearOfRunwayNm)
        {
            return false;
        }

        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        if (GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading) >= 0)
        {
            return true;
        }

        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading)) >= HandoffClearOfRunwayNm;
    }

    /// <summary>The pilot already left the tower for a radar position (the student's included).</summary>
    private static bool IsTunedToRadar(AircraftState aircraft) => (aircraft.TunedPosition is { } tuned) && DeparturePosition.IsRadar(tuned.Callsign);

    /// <summary>The pilot is on the student's frequency (tuned to nothing) and the student's own position is the one that works it next.</summary>
    private static bool IsOnTheStudentsFrequencyAsItsNextPosition(AiRuleScope scope, AircraftState aircraft, DepartureTarget? next) =>
        (aircraft.TunedPosition is null)
        && (next is not null)
        && (scope.Tick.Scenario.StudentPosition is { } student)
        && string.Equals(student.Callsign, next.Callsign, StringComparison.OrdinalIgnoreCase);
}
