using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;

namespace Yaat.Sim.ControllerAi;

/// <summary>What <see cref="PositionJurisdiction"/> reads besides the aircraft: who is staffed, who is human, and the airports' geometry.</summary>
public sealed record JurisdictionInputs
{
    /// <summary>The AI-staffed positions.</summary>
    public required IReadOnlyList<AiPositionConfig> Staffed { get; init; }

    /// <summary>The ground layout the aircraft is on; null when its airport has none.</summary>
    public required Func<AircraftState, AirportGroundLayout?> LayoutFor { get; init; }

    /// <summary>An airport's runways.</summary>
    public required Func<string?, IReadOnlyList<RunwayInfo>> RunwaysFor { get; init; }

    /// <summary>Whether a human holds the position.</summary>
    public required Func<TrackOwner, bool> IsHumanHeld { get; init; }

    /// <summary>Whether the aircraft with this callsign is assigned to a human connection.</summary>
    public required Func<string, bool> IsAssignedToHuman { get; init; }

    /// <summary>The student's position; null for none.</summary>
    public required TrackOwner? StudentPosition { get; init; }

    /// <summary>The towers the AI-staffed Ground positions can send departures to.</summary>
    public required TowersForGround Towers { get; init; }
}

/// <summary>
/// Which AI-staffed position is responsible for an aircraft. Airborne departures and pattern traffic near the tower follow
/// their tower traffic role (<see cref="TowerTrafficRoles.RoleOf(AircraftState, TrackOwner)"/>); otherwise tower-cab
/// jurisdiction follows the phase family (7110.65 §3-1-3: local control owns the active runway and every use of it other
/// than a crossing; ground control owns the movement area short of it), radar jurisdiction follows track ownership, and a phase-less aircraft near a
/// staffed cab is classified by its use of a runway (<see cref="RunwayOccupancy.ClassifyBest"/>). Null means nobody
/// the AI plays is responsible: a shadow, an aircraft assigned to a human connection, a human-owned track, a phase
/// family no staffed position covers, or another airport.
/// </summary>
public static class PositionJurisdiction
{
    /// <summary>
    /// The AI position responsible for the aircraft, or null when nobody the AI plays is: a shadow, nothing staffed, an aircraft
    /// assigned to a human connection, or none of the rules naming a staffed position.
    /// </summary>
    public static AiPositionConfig? Resolve(AircraftState aircraft, JurisdictionInputs inputs)
    {
        if (aircraft.IsShadow || (inputs.Staffed.Count == 0) || inputs.IsAssignedToHuman(aircraft.Callsign))
        {
            return null;
        }

        return ResolvePlayed(aircraft, inputs);
    }

    /// <summary>The position for an aircraft the AI may act on: its tower traffic role, then its phase, track and runway use.</summary>
    private static AiPositionConfig? ResolvePlayed(AircraftState aircraft, JurisdictionInputs inputs)
    {
        IReadOnlyList<AiPositionConfig> staffed = inputs.Staffed;
        AirborneTraffic traffic = AirborneTrafficOf(aircraft, inputs.StudentPosition);
        if ((traffic == AirborneTraffic.Towers) && (CabPosition(staffed, ControlRole.Local, aircraft.TowerPlan?.Runway.AirportId) is { } local))
        {
            return local;
        }

        // A departure already sent to radar is in no cab phase's jurisdiction, though it may still be flying its initial climb.
        ControlRole? phaseRole = (traffic == AirborneTraffic.TransferredToRadar) ? null : CurrentPhaseRole(aircraft);
        if (PhaseCab(aircraft, inputs, phaseRole) is { } cab)
        {
            return cab;
        }

        if (TryResolveByTrack(aircraft, staffed, inputs.IsHumanHeld, out AiPositionConfig? radar))
        {
            return radar;
        }

        return (phaseRole is null) ? ResolveByRunwayUse(aircraft, staffed, inputs.LayoutFor, inputs.RunwaysFor) : null;
    }

    /// <summary>What the tower traffic role says about an airborne aircraft's jurisdiction.</summary>
    private enum AirborneTraffic
    {
        /// <summary>The role says nothing: the phase, track and runway rules decide.</summary>
        NoOpinion,

        /// <summary>Local's by its role.</summary>
        Towers,

        /// <summary>A departure sent to radar: not the tower's, whatever its phase.</summary>
        TransferredToRadar,
    }

    /// <summary>
    /// Airborne traffic by its tower traffic role (<see cref="TowerTrafficRoles.RoleOf(AircraftState, TrackOwner)"/>): a departure
    /// tuned to radar (<see cref="TowerTrafficRoles.IsTunedToRadar"/>: tuned to a radar position, or to nothing with a radar
    /// student) is transferred; otherwise a departure or pattern traffic within <see cref="HandToDepartureRule.WatchRadiusNm"/>
    /// of its plan's runway is the tower's, whatever its phase, so a SID departure stays Local's. An arrival is left to the phase
    /// rule, since an approach clearance writes its full-stop plan far out (7110.65 5-9-4 NOTE, 7-6-8 NOTE).
    /// </summary>
    private static AirborneTraffic AirborneTrafficOf(AircraftState aircraft, TrackOwner? studentPosition)
    {
        if (aircraft.IsOnGround || (aircraft.TowerPlan is not { } plan))
        {
            return AirborneTraffic.NoOpinion;
        }

        TowerTrafficRole role = TowerTrafficRoles.RoleOf(aircraft, studentPosition);
        if ((role == TowerTrafficRole.Departure) && TowerTrafficRoles.IsTunedToRadar(aircraft, studentPosition))
        {
            return AirborneTraffic.TransferredToRadar;
        }

        bool worked =
            (role is TowerTrafficRole.Departure or TowerTrafficRole.Pattern)
            && (HandToDepartureRule.ClearOfRunwayNm(aircraft, plan.Runway) < HandToDepartureRule.WatchRadiusNm);
        return worked ? AirborneTraffic.Towers : AirborneTraffic.NoOpinion;
    }

    private static ControlRole? CurrentPhaseRole(AircraftState aircraft) => (aircraft.Phases?.CurrentPhase is { } phase) ? RoleForPhase(phase) : null;

    private static string? AirportOf(AircraftState aircraft) =>
        (aircraft.Phases?.DepartureRunway ?? aircraft.Phases?.AssignedRunway)?.AirportId ?? PilotContactRoster.SurfaceAirportOf(aircraft);

    /// <summary>The staffed cab position of the phase's role, or null when the phase has none or nobody staffs it.</summary>
    private static AiPositionConfig? PhaseCab(AircraftState aircraft, JurisdictionInputs inputs, ControlRole? phaseRole)
    {
        if (phaseRole is not { } cabRole)
        {
            return null;
        }

        string? airport = AirportOf(aircraft);
        if (GroundStillTalkingAtTheDepartureBar(aircraft, inputs, airport) is { } ground)
        {
            return ground;
        }

        // §3-1-3.a.4: taxiing or holding ON or ALONG a runway (anything but crossing it) is local control's,
        // whatever ground phase is driving the aircraft — a back-taxi, a CLRWY pull-forward, an on-runway hold.
        if ((cabRole == ControlRole.Ground) && RunwayOccupancy.IsAlongRunway(aircraft, inputs.RunwaysFor(airport)))
        {
            cabRole = ControlRole.Local;
        }

        return CabPosition(inputs.Staffed, cabRole, airport);
    }

    /// <summary>
    /// The staffed Ground position whose frequency the pilot is still on while it holds short at its departure runway's bar: the
    /// transfer to the tower is that position's to give (7110.65 §2-1-17.a). A pilot tuned to nothing and never put on the student's
    /// frequency (<see cref="AircraftState.TunedToStudent"/>) counts as still on it where a person works the tower. Null
    /// anywhere else, and for a pilot on another frequency.
    /// </summary>
    private static AiPositionConfig? GroundStillTalkingAtTheDepartureBar(AircraftState aircraft, JurisdictionInputs inputs, string? airport)
    {
        if (
            (aircraft.Phases?.CurrentPhase is not HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway })
            || (CabPosition(inputs.Staffed, ControlRole.Ground, airport) is not { } ground)
        )
        {
            return null;
        }

        bool neverSent = (aircraft.TunedPosition is null) && !aircraft.TunedToStudent && (inputs.Towers.At(airport) is { IsPlayedByAi: false });
        return (neverSent || aircraft.IsOnFrequencyOf(ground.Identity, inputs.StudentPosition)) ? ground : null;
    }

    /// <summary>
    /// No staffed cab position for the phase family (partial staffing) or no cab family at all: the position that owns the track
    /// is responsible — an AI approach keeps its arrivals through final and its departures through the initial climb when nobody
    /// plays the tower. True when the track decides, with a null <paramref name="radar"/> for a human-owned one.
    /// </summary>
    private static bool TryResolveByTrack(
        AircraftState aircraft,
        IReadOnlyList<AiPositionConfig> staffed,
        Func<TrackOwner, bool> isHumanHeld,
        out AiPositionConfig? radar
    )
    {
        radar = null;
        if (aircraft.Track.Owner is not { } owner)
        {
            return false;
        }

        if (isHumanHeld(owner))
        {
            return true;
        }

        radar = staffed.FirstOrDefault(p => (p.Role is ControlRole.Approach or ControlRole.Center) && p.Identity.MatchesPosition(owner));
        return radar is not null;
    }

    /// <summary>A phase-less aircraft near a staffed cab, classified by its use of a runway.</summary>
    private static AiPositionConfig? ResolveByRunwayUse(
        AircraftState aircraft,
        IReadOnlyList<AiPositionConfig> staffed,
        Func<AircraftState, AirportGroundLayout?> layoutFor,
        Func<string?, IReadOnlyList<RunwayInfo>> runwaysFor
    )
    {
        foreach (string candidate in CandidateAirports(aircraft, AirportOf(aircraft)))
        {
            IReadOnlyList<RunwayInfo> runways = runwaysFor(candidate);
            if (runways.Count == 0)
            {
                continue;
            }

            // Jurisdiction stays on the pavement rule: an aircraft past a hold line, off the pavement, is not on the runway.
            RunwayUse? use = RunwayOccupancy.ClassifyBest(aircraft, runways, layoutFor(aircraft));
            if ((use is null) || (use.Kind == RunwayUseKind.Fouling))
            {
                continue;
            }

            return CabPosition(staffed, use.Kind == RunwayUseKind.Crossing ? ControlRole.Ground : ControlRole.Local, candidate);
        }

        return null;
    }

    /// <summary>
    /// The cab role a phase places the aircraft under, or null when the phase is not a tower-cab phase (en-route
    /// navigation, holds, procedures — track ownership decides those). A runway exit becomes Ground's the moment
    /// the aircraft leaves the centerline (AIM 4-3-21.b/c has the pilot stay with the tower until fully clear of the
    /// runway and told to change). A hold-short at the departure runway is Local's by its phase; <see cref="Resolve"/> leaves it with
    /// the AI Ground position whose frequency the pilot is still on.
    /// </summary>
    public static ControlRole? RoleForPhase(Phase phase) =>
        phase switch
        {
            HoldingShortPhase holdingShort => holdingShort.HoldShort.Reason == HoldShortReason.DestinationRunway
                ? ControlRole.Local
                : ControlRole.Ground,
            RunwayExitPhase exit => exit.IsOnCenterline ? ControlRole.Local : ControlRole.Ground,
            AtParkingPhase
            or PushbackPhase
            or TugReleasePhase
            or HoldingAfterPushbackPhase
            or TaxiingPhase
            or FollowingPhase
            or HoldingAfterExitPhase
            or HoldingInPositionPhase
            or CrossingRunwayPhase
            or ClearRunwayPhase
            or AirTaxiPhase => ControlRole.Ground,
            LineUpPhase
            or LinedUpAndWaitingPhase
            or TakeoffPhase
            or RejectedTakeoffPhase
            or HelicopterTakeoffPhase
            or InitialClimbPhase
            or RunwayHoldingPhase => ControlRole.Local,
            _ when TowerCabPhases.IsArrivalSide(phase) => ControlRole.Local,
            _ => null,
        };

    private static AiPositionConfig? CabPosition(IReadOnlyList<AiPositionConfig> staffed, ControlRole role, string? airport)
    {
        if (string.IsNullOrWhiteSpace(airport))
        {
            return null;
        }

        return staffed.FirstOrDefault(p => (p.Role == role) && p.AirportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, airport)));
    }

    private static IEnumerable<string> CandidateAirports(AircraftState aircraft, string? airport)
    {
        if (!string.IsNullOrWhiteSpace(airport))
        {
            yield return airport;
        }

        if (!aircraft.IsOnGround && !string.IsNullOrWhiteSpace(aircraft.FlightPlan.Destination))
        {
            yield return aircraft.FlightPlan.Destination;
        }
    }
}

/// <summary>
/// One tick's view of the world for the AI brains: the aircraft sorted by callsign (ordinal, so every brain iterates
/// in the same order every run) and each aircraft's responsible AI position.
/// </summary>
public sealed class AiWorldView
{
    private static readonly IReadOnlyList<AircraftState> None = [];

    private readonly Dictionary<string, AiPositionConfig?> _responsible = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<AircraftState>> _byPosition = new(StringComparer.Ordinal);

    private AiWorldView(IReadOnlyList<AircraftState> snapshot)
    {
        Snapshot = snapshot;
    }

    public IReadOnlyList<AircraftState> Snapshot { get; }

    public static AiWorldView Build(IReadOnlyList<AircraftState> aircraft, JurisdictionInputs inputs)
    {
        var view = new AiWorldView([.. aircraft.OrderBy(ac => ac.Callsign, StringComparer.Ordinal)]);
        foreach (AircraftState ac in view.Snapshot)
        {
            AiPositionConfig? position = PositionJurisdiction.Resolve(ac, inputs);
            view._responsible[ac.Callsign] = position;
            if (position is not null)
            {
                if (!view._byPosition.TryGetValue(position.PositionId, out List<AircraftState>? list))
                {
                    list = [];
                    view._byPosition[position.PositionId] = list;
                }

                list.Add(ac);
            }
        }

        return view;
    }

    public AiPositionConfig? ResponsiblePosition(AircraftState aircraft) => _responsible.GetValueOrDefault(aircraft.Callsign);

    public IReadOnlyList<AircraftState> Jurisdiction(AiPositionConfig position) =>
        _byPosition.TryGetValue(position.PositionId, out List<AircraftState>? list) ? list : None;
}
