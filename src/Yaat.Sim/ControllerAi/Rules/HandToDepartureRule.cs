using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Local rule: an IFR departure off one of the position's airports' runways is transferred to departure control
/// (<c>CT &lt;callsign&gt;</c>, <see cref="DeparturePosition"/>) about half a mile past the runway end (7110.65 §3-9-3.b.1).
/// The rule watches an aircraft that lifted off one of the airport's runways (<see cref="AircraftState.LiftoffRunway"/>,
/// recorded at liftoff), whatever its phase and even with its phase chain cleared, from when it is first seen airborne
/// within <see cref="WatchRadiusNm"/> of that runway until it is transferred or that far from the runway; each new liftoff
/// (<see cref="AircraftState.LiftoffCount"/>) re-arms the watch, so every option's climb-out is transferred (§4-8-12). The transfer
/// becomes due at <see cref="HandoffClearOfRunwayNm"/> from the runway (its threshold-to-end segment: along the course once
/// past the end, abeam it for a turn before the end); think time and pacing then apply as for every rule. A military
/// turboprop or turbojet other than a transport or cargo type (<see cref="IsMilitaryTurbojetOrTurboprop"/>) is not
/// transferred below <see cref="MilitaryMinAglFt"/> above the runway (§3-9-3.b.2), and a pattern-exit departure (CTO MRC/MRD/MLC/MLD)
/// not before its exit is complete, on its exit heading (AIM 4-3-3, <see cref="TowerCabPhases.IsFlyingAPatternExit"/>). It
/// scans the whole snapshot, since a SID departure leaves Local's jurisdiction once its departure procedure starts. VFR,
/// closed-traffic and helicopter departures are left alone, as is an aircraft arriving in the tower's arrival side (a
/// circuit, a final, a landing, a go-around: <see cref="TowerCabPhases.IsArriving"/>, which leaves out a pattern-exit departure's own
/// legs), and so is a pilot already tuned to a radar position (the student's included), or tuned to nothing (on the student's
/// frequency) when the student's own position is its departure position. With no departure position found nothing is said,
/// and the miss is logged once per aircraft.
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
        && (watched.ClearNm >= HandoffClearOfRunwayNm)
        && !TowerCabPhases.IsFlyingAPatternExit(aircraft)
        && (!IsMilitaryTurbojetOrTurboprop(aircraft) || (aircraft.Altitude - watched.Runway.ElevationFt >= MilitaryMinAglFt));

    /// <summary>
    /// The departure the rule watches, with its memo, runway and distance from that runway: an airborne IFR fixed-wing
    /// aircraft that lifted off one of the position's airports' runways (<see cref="AircraftState.LiftoffRunway"/>). The watch
    /// starts when it is seen airborne within <see cref="WatchRadiusNm"/> of that runway, measures from it and ends that far
    /// from it. Null when the aircraft is not watched.
    /// </summary>
    private static WatchedDeparture? WatchedRunway(AiRuleScope scope, AircraftState aircraft)
    {
        if (
            !IsTransferredDepartureAirborne(scope, aircraft)
            || (OwnLiftoffRunway(aircraft, scope.Position.AirportIds) is not { } runway)
            || (WatchingMemo(scope, aircraft) is not { } memo)
        )
        {
            return null;
        }

        double clearNm = ClearOfRunwayNm(aircraft, runway);

        if (clearNm >= WatchRadiusNm)
        {
            memo.DepartureWatch = LocalDepartureWatch.Expired;
            return null;
        }

        return new WatchedDeparture(memo, runway, clearNm);
    }

    /// <summary>
    /// The aircraft's memo while the rule watches it. The watch starts when the aircraft is seen airborne within
    /// <see cref="WatchRadiusNm"/> of the runway it lifted off at one of the position's airports (<see cref="WatchableDepartureRunway"/>).
    /// </summary>
    private static AiAircraftMemo? WatchingMemo(AiRuleScope scope, AircraftState aircraft)
    {
        scope.Memos.TryGetValue(aircraft.Callsign, out AiAircraftMemo? memo);
        RearmForANewLiftoff(memo, aircraft);
        if (
            ((memo?.DepartureWatch ?? LocalDepartureWatch.None) == LocalDepartureWatch.None)
            && (WatchableDepartureRunway(aircraft, scope.Position.AirportIds) is not null)
        )
        {
            memo = scope.MemoFor(aircraft);
            memo.DepartureWatch = LocalDepartureWatch.Watching;
            memo.WatchedLiftoff = aircraft.LiftoffCount;
        }

        return (memo?.DepartureWatch == LocalDepartureWatch.Watching) ? memo : null;
    }

    /// <summary>
    /// Re-arms the watch for a liftoff after the one it watched (an option's climb-out once the aircraft was brought back): a
    /// memo whose <see cref="AiAircraftMemo.WatchedLiftoff"/> is not the aircraft's <see cref="AircraftState.LiftoffCount"/>
    /// forgets its transfer and its watch, so the new climb-out is watched and transferred as a new departure (7110.65 §4-8-12).
    /// </summary>
    private static void RearmForANewLiftoff(AiAircraftMemo? memo, AircraftState aircraft)
    {
        if ((memo is null) || (memo.WatchedLiftoff == aircraft.LiftoffCount))
        {
            return;
        }

        if (memo.Intent == GroundIntent.HandedToDeparture)
        {
            memo.Intent = GroundIntent.None;
        }

        memo.DepartureWatch = LocalDepartureWatch.None;
    }

    /// <summary>
    /// The runway the aircraft lifted off (<see cref="AircraftState.LiftoffRunway"/>) when it is at one of
    /// <paramref name="airportIds"/> and the aircraft is within <see cref="WatchRadiusNm"/> of it, whatever its phase: the
    /// rule's test for starting its watch. The pilot's airborne check-in reads it too, to wait for the transfer only where
    /// this rule would make it. Null otherwise (an airborne spawn, a departure off another airport or gone past the radius).
    /// </summary>
    internal static RunwayInfo? WatchableDepartureRunway(AircraftState aircraft, IReadOnlyList<string> airportIds) =>
        ((OwnLiftoffRunway(aircraft, airportIds) is { } runway) && (ClearOfRunwayNm(aircraft, runway) < WatchRadiusNm)) ? runway : null;

    private static RunwayInfo? OwnLiftoffRunway(AircraftState aircraft, IReadOnlyList<string> airportIds) =>
        ((aircraft.LiftoffRunway is { } runway) && airportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, runway.AirportId))) ? runway : null;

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
        && IsTransferredDepartureType(aircraft);

    /// <summary>
    /// A departure the rule transfers: IFR, fixed-wing, not flying closed traffic and not arriving in the tower's arrival side
    /// (a circuit, a final, a landing or a go-around, <see cref="TowerCabPhases.IsArriving"/>: a pattern-exit departure's own
    /// legs are its departure), which the tower keeps. The pilot's airborne check-in reads it too, to wait for this rule's
    /// transfer instead of calling the student at liftoff.
    /// </summary>
    internal static bool IsTransferredDepartureType(AircraftState aircraft) =>
        string.Equals(aircraft.FlightPlan.FlightRules, "IFR", StringComparison.OrdinalIgnoreCase)
        && (AircraftCategorization.Categorize(aircraft.AircraftType) != AircraftCategory.Helicopter)
        && !IsClosedTraffic(aircraft)
        && !TowerCabPhases.IsArriving(aircraft);

    private static bool IsClosedTraffic(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase
            is TakeoffPhase { Departure: ClosedTrafficDeparture }
                or InitialClimbPhase { Departure: ClosedTrafficDeparture };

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

    private sealed record WatchedDeparture(AiAircraftMemo Memo, RunwayInfo Runway, double ClearNm);
}

internal static partial class HandToDepartureRuleLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Callsign}: no departure position found for {Airport}; not transferred")]
    internal static partial void NoDeparturePosition(this ILogger logger, string callsign, string airport);
}
