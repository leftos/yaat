using Microsoft.Extensions.Logging;
using Yaat.ControllerAi;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Situation;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Local rule: an IFR departure off one of the position's airports' runways is transferred to departure control
/// (<c>CT &lt;callsign&gt;</c>, <see cref="DeparturePosition"/>) about half a mile past the runway end (7110.65 §3-9-3.b.1).
/// The core decides it (<see cref="HandToDeparture"/>) from the picture this class builds and gives the
/// instruction at the position's desk; the wording stays here.
/// The rule reads the aircraft's tower traffic role (<see cref="TowerTrafficRoles.RoleOf(AircraftState, TrackOwner)"/>): it watches an
/// airborne IFR fixed-wing aircraft whose role is <see cref="TowerTrafficRole.Departure"/> under a plan for one of the
/// airport's runways (<see cref="AircraftState.TowerPlan"/>), whatever its phase and even with its phase chain cleared, while
/// it is within <see cref="WatchRadiusNm"/> of that runway. Closed traffic, a VFR or visual go-around, an arrival and an
/// IFR low approach before its runway operation never read as departures, and a VFR or helicopter departure is left alone.
/// The plan says where the transfer becomes due (<see cref="TransferAt"/>): <see cref="HandoffClearOfRunwayNm"/> from the
/// runway's threshold-to-end segment (along the course once past the end, abeam it for a turn before the end); never on a
/// pattern exit's legs, whose completion on the exit heading rewrites the plan (AIM 4-3-3); and for a missed approach off an
/// instrument approach once past the landing threshold and that far clear, or that far clear of the extended final for one
/// turned before the threshold (§4-8-12). Think time and pacing then apply as for every rule. A military turboprop or
/// turbojet other than a transport or cargo type (<see cref="AircraftKind.IsMilitaryTurbine"/>) is not transferred below
/// <see cref="MilitaryMinAglFt"/> above the runway (§3-9-3.b.2). The transfer is made once per departure: an aircraft seen
/// with any other role (brought back for another approach) is re-armed, so its next climb-out is transferred again.
/// It scans the whole snapshot, since a SID departure's phase is no tower-cab phase. A pilot already tuned to a radar
/// position (the student's included) is left alone, and so is one tuned to nothing (on the student's frequency) when the
/// student's own position is its departure position. With no departure position found nothing is said, and the miss is
/// logged once per aircraft.
/// </summary>
public sealed class HandToDepartureRule : IDecisionRule
{
    /// <summary>Distance from the departure runway (threshold-to-end segment) at which the transfer becomes due.</summary>
    public const double HandoffClearOfRunwayNm = DepartureRows.HandoffClearOfRunwayNm;

    /// <summary>Distance from the departure runway past which a departure is no longer watched.</summary>
    public const double WatchRadiusNm = HandToDeparture.WatchRadiusNm;

    /// <summary>Height above the runway below which a military turboprop or turbojet is not transferred (7110.65 §3-9-3.b.2).</summary>
    public const double MilitaryMinAglFt = HandToDeparture.MilitaryMinHeightFt;

    private static readonly ILogger Log = SimLog.CreateLogger("HandToDepartureRule");

    private readonly HandToDeparture _rule = new();
    private readonly DeparturePosition _departure = new();
    private readonly HashSet<string> _loggedNoPosition = new(StringComparer.Ordinal);

    public string Name => _rule.Name;

    public void Evaluate(AiRuleScope scope)
    {
        TrafficPicture picture = PictureFor(scope);
        int before = scope.Desk.IssuedThisTick.Count;
        _rule.Evaluate(picture, scope.Position.PositionId, scope.Desk);
        SendSince(scope, before);
    }

    /// <summary>
    /// What the core rule reads this tick. Before building it, settles the departures already transferred; after, logs each
    /// transfer due with no departure position. Called once a tick, before the core rule runs.
    /// </summary>
    internal TrafficPicture PictureFor(AiRuleScope scope)
    {
        foreach (AircraftState aircraft in scope.Tick.Snapshot)
        {
            SettleTransferred(scope, aircraft);
        }

        TrafficPicture picture = PictureBuilder.Build(scope, _departure);
        LogMissingPositions(picture, scope.Position.PositionId, scope.Desk);
        return picture;
    }

    /// <summary>Words and issues what the desk gave out after its first <paramref name="before"/> instructions of the tick.</summary>
    internal static void SendSince(AiRuleScope scope, int before)
    {
        foreach (IssuedInstruction issued in scope.Desk.IssuedThisTick.Skip(before))
        {
            scope.Send(issued);
        }
    }

    /// <summary>Forgets the per-airport catalog lookup and the logged misses (after a scenario reload).</summary>
    public void Reset()
    {
        _departure.Reset();
        _loggedNoPosition.Clear();
    }

    /// <summary>
    /// A departure whose transfer stands has no think time running, so a refused transfer is thought about anew; seen with
    /// any other role (brought back for another approach, landed) it also loses the mark, so the next
    /// climb-out is transferred as a new departure (7110.65 §4-8-12).
    /// </summary>
    private void SettleTransferred(AiRuleScope scope, AircraftState aircraft)
    {
        if (!scope.Memos.TryGetValue(aircraft.Callsign, out AiAircraftMemo? memo) || !memo.Memory.IsStanding(Name))
        {
            return;
        }

        memo.ForgetObservation(Name);
        if (TowerTrafficRoles.RoleOf(aircraft, scope.Tick.Scenario.StudentPosition) != TowerTrafficRole.Departure)
        {
            memo.Memory.ClearStanding(Name);
        }
    }

    /// <summary>Logs, once per aircraft, each transfer that is due while no departure position is known.</summary>
    private void LogMissingPositions(TrafficPicture picture, string positionId, Desk desk)
    {
        _loggedNoPosition.IntersectWith(picture.Aircraft.Select(aircraft => aircraft.Id));
        PositionPicture position = picture.PositionOf(positionId);
        foreach (AircraftPicture aircraft in picture.Aircraft)
        {
            if (
                (aircraft.Departing is { NextPosition: null } departing)
                && HandToDeparture.IsDue(position, aircraft.Kind, departing)
                && desk.CanAct(Name, aircraft.Id)
                && _loggedNoPosition.Add(aircraft.Id)
            )
            {
                Log.NoDeparturePosition(aircraft.Id, departing.FieldId);
            }
        }
    }

    /// <summary>
    /// Whether the aircraft has reached where its plan transfers it (<see cref="DepartureRows.IsPastTheTransferPoint"/>). The
    /// pilot's airborne check-in reads it too, so a missed approach with no AI Tower to transfer it calls the student at the
    /// same point.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="plan">Its tower plan.</param>
    /// <returns>True once the transfer point is reached; never on a pattern exit's legs.</returns>
    internal static bool IsPastTheTransferPoint(AircraftState aircraft, TowerPlan plan) => DepartureRows.IsPastTheTransferPoint(aircraft, plan);

    /// <summary>
    /// The runway of the aircraft's plan (<see cref="AircraftState.TowerPlan"/>) when it is at one of
    /// <paramref name="airportIds"/> and the aircraft is within <see cref="WatchRadiusNm"/> of it, whatever its phase: where the
    /// rule watches it. The pilot's airborne check-in reads it, to wait for the transfer only where this rule would make
    /// it. Null otherwise (no plan, a plan for another airport, or gone past the radius).
    /// </summary>
    internal static RunwayInfo? WatchableDepartureRunway(AircraftState aircraft, IReadOnlyList<string> airportIds) =>
        (
            (aircraft.TowerPlan?.Runway is { } runway)
            && airportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, runway.AirportId))
            && (ClearOfRunwayNm(aircraft, runway) < WatchRadiusNm)
        )
            ? runway
            : null;

    /// <summary>Distance from the runway's threshold-to-end segment: along the course once past the end, abeam it before.</summary>
    public static double ClearOfRunwayNm(AircraftState aircraft, RunwayInfo runway) => DepartureRows.ClearOfRunwayNm(aircraft, runway);

    /// <summary>
    /// A departure the rule transfers: filed IFR, fixed-wing, and in the <see cref="TowerTrafficRole.Departure"/> role
    /// (<see cref="TowerTrafficRoles.RoleOf(AircraftState, TrackOwner)"/>); closed traffic, pattern traffic and arrivals the tower keeps.
    /// The pilot's airborne check-in reads it, to wait for this rule's transfer instead of calling the student at liftoff.
    /// </summary>
    internal static bool IsTransferredDepartureType(AircraftState aircraft, TrackOwner? studentPosition) =>
        HandToDeparture.IsTransferredKind(PictureBuilder.KindOf(aircraft))
        && (TowerTrafficRoles.RoleOf(aircraft, studentPosition) == TowerTrafficRole.Departure);
}

internal static partial class HandToDepartureRuleLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Callsign}: no departure position found for {Airport}; not transferred")]
    internal static partial void NoDeparturePosition(this ILogger logger, string callsign, string airport);
}
