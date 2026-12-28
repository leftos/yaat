using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Situation;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Local rule: an IFR departure off one of the position's airports' runways is transferred to departure control
/// (<c>CT &lt;callsign&gt;</c>, <see cref="DeparturePosition"/>) about half a mile past the runway end (7110.65 §3-9-3.b.1).
/// The rule reads the aircraft's tower traffic role (<see cref="TowerTrafficRoles.RoleOf(AircraftState, TrackOwner)"/>): it watches an
/// airborne IFR fixed-wing aircraft whose role is <see cref="TowerTrafficRole.Departure"/> under a plan for one of the
/// airport's runways (<see cref="AircraftState.TowerPlan"/>), whatever its phase and even with its phase chain cleared, while
/// it is within <see cref="WatchRadiusNm"/> of that runway. Closed traffic, a VFR or visual go-around, an arrival and an
/// option's climb-out before its runway operation never read as departures, and a VFR or helicopter departure is left alone.
/// The plan says where the transfer becomes due (<see cref="TransferAt"/>): <see cref="HandoffClearOfRunwayNm"/> from the
/// runway's threshold-to-end segment (along the course once past the end, abeam it for a turn before the end); never on a
/// pattern exit's legs, whose completion on the exit heading rewrites the plan (AIM 4-3-3); and for a missed approach off an
/// instrument approach once past the landing threshold and that far clear, or that far clear of the extended final for one
/// turned before the threshold (§4-8-12). Think time and pacing then apply as for every rule. A military turboprop or
/// turbojet other than a transport or cargo type (<see cref="IsMilitaryTurbojetOrTurboprop"/>) is not transferred below
/// <see cref="MilitaryMinAglFt"/> above the runway (§3-9-3.b.2). The transfer is made once per departure: an aircraft seen
/// with any other role (brought back for another approach or option) is re-armed, so its next climb-out is transferred again.
/// It scans the whole snapshot, since a SID departure's phase is no tower-cab phase. A pilot already tuned to a radar
/// position (the student's included) is left alone, and so is one tuned to nothing (on the student's frequency) when the
/// student's own position is its departure position. With no departure position found nothing is said, and the miss is
/// logged once per aircraft.
/// </summary>
public sealed class HandToDepartureRule : IDecisionRule
{
    /// <summary>Distance from the departure runway (threshold-to-end segment) at which the transfer becomes due.</summary>
    public const double HandoffClearOfRunwayNm = 0.5;

    /// <summary>Distance from the departure runway past which a departure is no longer watched.</summary>
    public const double WatchRadiusNm = 10;

    /// <summary>Height above the runway below which a military turboprop or turbojet is not transferred (7110.65 §3-9-3.b.2).</summary>
    public const double MilitaryMinAglFt = 2500;

    /// <summary>
    /// The ICAO designators of the military turboprops and turbojets other than transport and cargo types (7110.65 §3-9-3.b.2):
    /// the fighters, attack aircraft, bombers and jet or turboprop trainers.
    /// </summary>
    private static readonly HashSet<string> MilitaryTurbojetAndTurbopropTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "A10",
        "AJET",
        "B1",
        "B2",
        "B52",
        "BT7",
        "E2",
        "EUFI",
        "F117",
        "F14",
        "F15",
        "F16",
        "F18",
        "F18H",
        "F18S",
        "F22",
        "F35",
        "F4",
        "F5",
        "HAR",
        "HAWK",
        "L39",
        "M346",
        "MG29",
        "MIR2",
        "P3",
        "RFAL",
        "SB39",
        "SU27",
        "T38",
        "TEX2",
        "TOR",
        "U2",
    };

    private static readonly ILogger Log = SimLog.CreateLogger("HandToDepartureRule");

    private readonly DeparturePosition _departure = new();
    private readonly HashSet<string> _loggedNoPosition = new(StringComparer.Ordinal);

    public string Name => "hand-to-departure";

    public void Evaluate(AiRuleScope scope)
    {
        _loggedNoPosition.RemoveWhere(callsign => !scope.Memos.ContainsKey(callsign));
        foreach (AircraftState aircraft in scope.Tick.Snapshot)
        {
            scope.Memos.TryGetValue(aircraft.Callsign, out AiAircraftMemo? known);
            RearmOffTheDepartureRole(known, aircraft, scope.Tick.Scenario.StudentPosition);
            if (WatchedRunway(scope, aircraft) is not { } watched)
            {
                known?.ForgetObservation(Name);
                continue;
            }

            Consider(scope, aircraft, watched);
        }
    }

    /// <summary>Forgets the per-airport catalog lookup and the logged misses (after a scenario reload).</summary>
    public void Reset()
    {
        _departure.Reset();
        _loggedNoPosition.Clear();
    }

    /// <summary>Transfers a watched departure once it is due, or forgets the rule's think time while it is not.</summary>
    private void Consider(AiRuleScope scope, AircraftState aircraft, WatchedDeparture watched)
    {
        AiAircraftMemo memo = watched.Memo;
        if (!IsDue(aircraft, watched))
        {
            memo.ForgetObservation(Name);
            return;
        }

        if (!memo.CanAct(scope.Now))
        {
            return;
        }

        RunwayInfo runway = watched.Runway;
        if (_departure.Resolve(scope, aircraft, runway.AirportId) is not { } target)
        {
            LogNoPositionOnce(aircraft.Callsign, runway.AirportId);
            return;
        }

        if (IsOnTheStudentsFrequencyAsItsDeparturePosition(scope, aircraft, target))
        {
            memo.ForgetObservation(Name);
            return;
        }

        string detail = $"{watched.ClearNm:F2} nm clear of runway {runway.Designator}: transferred to {target.Callsign} ({target.Source})";
        if (scope.TryIssue(aircraft, memo, $"CT {target.Callsign}", new AiIntent(Name, detail)))
        {
            memo.Intent = GroundIntent.HandedToDeparture;
        }
    }

    private static bool IsDue(AircraftState aircraft, WatchedDeparture watched) =>
        (watched.Memo.Intent != GroundIntent.HandedToDeparture)
        && !IsTunedToRadar(aircraft)
        && IsPastTheTransferPoint(aircraft, watched.Plan)
        && (!IsMilitaryTurbojetOrTurboprop(aircraft) || (aircraft.Altitude - watched.Runway.ElevationFt >= MilitaryMinAglFt));

    /// <summary>
    /// Whether the aircraft has reached where its plan transfers it (<see cref="TransferAt"/>). The pilot's airborne check-in
    /// reads it too, so a missed approach with no AI Tower to transfer it calls the student at the same point.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="plan">Its tower plan.</param>
    /// <returns>True once the transfer point is reached; never on a pattern exit's legs.</returns>
    internal static bool IsPastTheTransferPoint(AircraftState aircraft, TowerPlan plan) =>
        plan.TransferAt switch
        {
            TransferAt.RunwayEndHalfMile => ClearOfRunwayNm(aircraft, plan.Runway) >= HandoffClearOfRunwayNm,
            TransferAt.ExitHeading => false,
            TransferAt.PastThreshold => IsClearPastTheThreshold(aircraft, plan.Runway),
            _ => throw new ArgumentOutOfRangeException(nameof(plan), plan.TransferAt, "Not a defined TransferAt value"),
        };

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

    /// <summary>
    /// The departure the rule watches, with its memo, runway, transfer point and distance from that runway: an airborne IFR
    /// fixed-wing departure (<see cref="IsTransferredDepartureType"/>) whose plan is for one of the position's airports' runways,
    /// within <see cref="WatchRadiusNm"/> of it. Null when the aircraft is not watched.
    /// </summary>
    private static WatchedDeparture? WatchedRunway(AiRuleScope scope, AircraftState aircraft)
    {
        if (
            !IsTransferredDepartureAirborne(scope, aircraft)
            || (aircraft.TowerPlan is not { } plan)
            || (PlanRunway(aircraft, scope.Position.AirportIds) is not { } runway)
        )
        {
            return null;
        }

        double clearNm = ClearOfRunwayNm(aircraft, runway);
        return (clearNm < WatchRadiusNm) ? new WatchedDeparture(scope.MemoFor(aircraft), plan, clearNm) : null;
    }

    /// <summary>
    /// Re-arms the transfer for a departure seen with any other role (brought back for another approach or option, landed): a
    /// memo marked <see cref="GroundIntent.HandedToDeparture"/> forgets it, so the next climb-out is transferred as a new
    /// departure (7110.65 §4-8-12).
    /// </summary>
    private static void RearmOffTheDepartureRole(AiAircraftMemo? memo, AircraftState aircraft, TrackOwner? studentPosition)
    {
        if (
            (memo is { Intent: GroundIntent.HandedToDeparture })
            && (TowerTrafficRoles.RoleOf(aircraft, studentPosition) != TowerTrafficRole.Departure)
        )
        {
            memo.Intent = GroundIntent.None;
        }
    }

    /// <summary>
    /// The runway of the aircraft's plan (<see cref="AircraftState.TowerPlan"/>) when it is at one of
    /// <paramref name="airportIds"/> and the aircraft is within <see cref="WatchRadiusNm"/> of it, whatever its phase: where the
    /// rule watches it. The pilot's airborne check-in reads it too, to wait for the transfer only where this rule would make
    /// it. Null otherwise (no plan, a plan for another airport, or gone past the radius).
    /// </summary>
    internal static RunwayInfo? WatchableDepartureRunway(AircraftState aircraft, IReadOnlyList<string> airportIds) =>
        ((PlanRunway(aircraft, airportIds) is { } runway) && (ClearOfRunwayNm(aircraft, runway) < WatchRadiusNm)) ? runway : null;

    private static RunwayInfo? PlanRunway(AircraftState aircraft, IReadOnlyList<string> airportIds) =>
        ((aircraft.TowerPlan?.Runway is { } runway) && airportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, runway.AirportId)))
            ? runway
            : null;

    /// <summary>Distance from the runway's threshold-to-end segment: along the course once past the end, abeam it before.</summary>
    public static double ClearOfRunwayNm(AircraftState aircraft, RunwayInfo runway) =>
        GeoMath.DistanceToSegmentFt(
            aircraft.Position,
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new LatLon(runway.EndLatitude, runway.EndLongitude)
        ) / GeoMath.FeetPerNm;

    private static bool IsTransferredDepartureAirborne(AiRuleScope scope, AircraftState aircraft) =>
        !aircraft.IsShadow
        && !aircraft.IsOnGround
        && !scope.Tick.Staffing.IsAssignedToHuman(aircraft.Callsign)
        && IsTransferredDepartureType(aircraft, scope.Tick.Scenario.StudentPosition);

    /// <summary>
    /// A departure the rule transfers: filed IFR, fixed-wing, and in the <see cref="TowerTrafficRole.Departure"/> role
    /// (<see cref="TowerTrafficRoles.RoleOf(AircraftState, TrackOwner)"/>); closed traffic, pattern traffic and arrivals the tower keeps.
    /// The pilot's airborne check-in reads it too, to wait for this rule's transfer instead of calling the student at liftoff.
    /// </summary>
    internal static bool IsTransferredDepartureType(AircraftState aircraft, TrackOwner? studentPosition) =>
        string.Equals(aircraft.FlightPlan.FlightRules, "IFR", StringComparison.OrdinalIgnoreCase)
        && (AircraftCategorization.Categorize(aircraft.AircraftType) != AircraftCategory.Helicopter)
        && (TowerTrafficRoles.RoleOf(aircraft, studentPosition) == TowerTrafficRole.Departure);

    /// <summary>A military turboprop or turbojet other than a transport or cargo type, by ICAO designator (7110.65 §3-9-3.b.2).</summary>
    private static bool IsMilitaryTurbojetOrTurboprop(AircraftState aircraft) => MilitaryTurbojetAndTurbopropTypes.Contains(aircraft.AircraftType);

    /// <summary>The pilot already left the tower for a radar position (the student's included).</summary>
    private static bool IsTunedToRadar(AircraftState aircraft) => (aircraft.TunedPosition is { } tuned) && DeparturePosition.IsRadar(tuned.Callsign);

    /// <summary>The pilot is on the student's frequency (tuned to nothing) and the student's own position is its departure position.</summary>
    private static bool IsOnTheStudentsFrequencyAsItsDeparturePosition(AiRuleScope scope, AircraftState aircraft, DepartureTarget target) =>
        (aircraft.TunedPosition is null)
        && (scope.Tick.Scenario.StudentPosition is { } student)
        && string.Equals(student.Callsign, target.Callsign, StringComparison.OrdinalIgnoreCase);

    private void LogNoPositionOnce(string callsign, string airport)
    {
        if (_loggedNoPosition.Add(callsign))
        {
            Log.NoDeparturePosition(callsign, airport);
        }
    }

    private sealed record WatchedDeparture(AiAircraftMemo Memo, TowerPlan Plan, double ClearNm)
    {
        public RunwayInfo Runway => Plan.Runway;
    }
}

internal static partial class HandToDepartureRuleLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Callsign}: no departure position found for {Airport}; not transferred")]
    internal static partial void NoDeparturePosition(this ILogger logger, string callsign, string airport);
}
