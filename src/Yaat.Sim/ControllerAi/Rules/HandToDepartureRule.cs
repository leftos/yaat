using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Local rule: an IFR departure off one of the position's airports' runways is transferred to departure control
/// (<c>CT &lt;callsign&gt;</c>, <see cref="DeparturePosition"/>) about half a mile past the runway end (7110.65 §3-9-3.b.1).
/// The rule starts watching an aircraft once it is airborne in a departure phase off one of the airport's runways and keeps
/// watching it, whatever its phase, until it is transferred or <see cref="WatchRadiusNm"/> from the runway. The transfer
/// becomes due at <see cref="HandoffClearOfRunwayNm"/> from the runway (its threshold-to-end segment: along the course once
/// past the end, abeam it for a turn before the end); think time and pacing then apply as for every rule. A military fast
/// jet is not transferred below <see cref="MilitaryFastJetMinAglFt"/> above the runway (§3-9-3.b.2). It scans the whole
/// snapshot, since a SID departure leaves Local's jurisdiction once its departure procedure starts. VFR, closed-traffic and
/// helicopter departures are left alone, and so is a pilot already tuned to a radar position (the student's included). With
/// no departure position found nothing is said, and the miss is logged once per aircraft.
/// </summary>
public sealed class HandToDepartureRule : IDecisionRule
{
    /// <summary>Distance from the departure runway (threshold-to-end segment) at which the transfer becomes due.</summary>
    public const double HandoffClearOfRunwayNm = 0.5;

    /// <summary>Distance from the departure runway past which a departure is no longer watched.</summary>
    public const double WatchRadiusNm = 10;

    /// <summary>Height above the runway below which a military fast jet is not transferred (7110.65 §3-9-3.b.2).</summary>
    public const double MilitaryFastJetMinAglFt = 2500;

    private static readonly ILogger Log = SimLog.CreateLogger("HandToDepartureRule");

    private readonly DeparturePosition _departure = new();
    private readonly HashSet<string> _loggedNoPosition = new(StringComparer.Ordinal);

    public string Name => "hand-to-departure";

    public void Evaluate(AiRuleScope scope)
    {
        _loggedNoPosition.RemoveWhere(callsign => !scope.Memos.ContainsKey(callsign));
        foreach (AircraftState aircraft in scope.Tick.Snapshot)
        {
            if (WatchedRunway(scope, aircraft) is not { } watched)
            {
                if (scope.Memos.TryGetValue(aircraft.Callsign, out AiAircraftMemo? idle))
                {
                    idle.ForgetObservation(Name);
                }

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
        if (!IsDue(scope, aircraft, watched))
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

        string detail = $"{watched.ClearNm:F2} nm clear of runway {runway.Designator}: transferred to {target.Callsign} ({target.Source})";
        if (scope.TryIssue(aircraft, memo, $"CT {target.Callsign}", new AiIntent(Name, detail)))
        {
            memo.Intent = GroundIntent.HandedToDeparture;
        }
    }

    private static bool IsDue(AiRuleScope scope, AircraftState aircraft, WatchedDeparture watched) =>
        (watched.Memo.Intent != GroundIntent.HandedToDeparture)
        && !IsTunedOffTheTower(scope, aircraft)
        && (watched.ClearNm >= HandoffClearOfRunwayNm)
        && (!IsMilitaryFastJet(aircraft) || (aircraft.Altitude - watched.Runway.ElevationFt >= MilitaryFastJetMinAglFt));

    /// <summary>
    /// The departure the rule watches, with its memo, runway and distance from that runway: an airborne IFR fixed-wing
    /// aircraft off one of the position's airports' runways (its departure runway, else its assigned one: a same-runway
    /// takeoff leaves the departure runway unset). The watch starts when it is seen airborne in a departure phase and ends
    /// <see cref="WatchRadiusNm"/> from the runway. Null when the aircraft is not watched.
    /// </summary>
    private static WatchedDeparture? WatchedRunway(AiRuleScope scope, AircraftState aircraft)
    {
        if (!IsIfrFixedWingAirborne(scope, aircraft) || (OwnRunway(scope, aircraft) is not { } runway))
        {
            return null;
        }

        double clearNm = ClearOfRunwayNm(aircraft, runway);
        if (WatchingMemo(scope, aircraft, clearNm) is not { } memo)
        {
            return null;
        }

        if (clearNm >= WatchRadiusNm)
        {
            memo.DepartureWatch = LocalDepartureWatch.Expired;
            return null;
        }

        return new WatchedDeparture(memo, runway, clearNm);
    }

    /// <summary>The aircraft's memo while the rule watches it, starting the watch when it is seen airborne in a departure phase.</summary>
    private static AiAircraftMemo? WatchingMemo(AiRuleScope scope, AircraftState aircraft, double clearNm)
    {
        scope.Memos.TryGetValue(aircraft.Callsign, out AiAircraftMemo? memo);
        if (
            ((memo?.DepartureWatch ?? LocalDepartureWatch.None) == LocalDepartureWatch.None)
            && (clearNm < WatchRadiusNm)
            && IsDeparturePhase(aircraft)
        )
        {
            memo = scope.MemoFor(aircraft);
            memo.DepartureWatch = LocalDepartureWatch.Watching;
        }

        return (memo?.DepartureWatch == LocalDepartureWatch.Watching) ? memo : null;
    }

    private static RunwayInfo? OwnRunway(AiRuleScope scope, AircraftState aircraft) =>
        ((aircraft.Phases?.DepartureRunway ?? aircraft.Phases?.AssignedRunway) is { } runway)
        && scope.Position.AirportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, runway.AirportId))
            ? runway
            : null;

    /// <summary>Distance from the runway's threshold-to-end segment: along the course once past the end, abeam it before.</summary>
    public static double ClearOfRunwayNm(AircraftState aircraft, RunwayInfo runway) =>
        GeoMath.DistanceToSegmentFt(
            aircraft.Position,
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new LatLon(runway.EndLatitude, runway.EndLongitude)
        ) / GeoMath.FeetPerNm;

    private static bool IsIfrFixedWingAirborne(AiRuleScope scope, AircraftState aircraft) =>
        !aircraft.IsShadow
        && !aircraft.IsOnGround
        && !scope.Tick.Staffing.IsAssignedToHuman(aircraft.Callsign)
        && string.Equals(aircraft.FlightPlan.FlightRules, "IFR", StringComparison.OrdinalIgnoreCase)
        && (AircraftCategorization.Categorize(aircraft.AircraftType) != AircraftCategory.Helicopter);

    private static bool IsDeparturePhase(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase) switch
        {
            TakeoffPhase { Departure: ClosedTrafficDeparture } => false,
            InitialClimbPhase { Departure: ClosedTrafficDeparture } => false,
            TakeoffPhase or InitialClimbPhase or DepartureProcedurePhase => true,
            _ => false,
        };

    /// <summary>
    /// A type the sim knows as a military fast jet: one that makes a brakes-held static takeoff
    /// (<see cref="AircraftProfile.StaticRunUpSeconds"/>, the afterburning fighters). The sim has no wider military marker.
    /// </summary>
    private static bool IsMilitaryFastJet(AircraftState aircraft) =>
        AircraftProfileDatabase.Get(aircraft.AircraftType)?.StaticRunUpSeconds is not null;

    /// <summary>The pilot already left the tower: tuned to a radar position, or on the student's frequency when the student works radar.</summary>
    private static bool IsTunedOffTheTower(AiRuleScope scope, AircraftState aircraft) =>
        (aircraft.TunedPosition is { } tuned)
            ? DeparturePosition.IsRadar(tuned.Callsign)
            : ((scope.Tick.Scenario.StudentPosition is { } student) && DeparturePosition.IsRadar(student.Callsign));

    private void LogNoPositionOnce(string callsign, string airport)
    {
        if (_loggedNoPosition.Add(callsign))
        {
            Log.NoDeparturePosition(callsign, airport);
        }
    }

    private sealed record WatchedDeparture(AiAircraftMemo Memo, RunwayInfo Runway, double ClearNm);
}

internal static partial class HandToDepartureRuleLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Callsign}: no departure position found for {Airport}; not transferred")]
    internal static partial void NoDeparturePosition(this ILogger logger, string callsign, string airport);
}
