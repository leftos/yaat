using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Situation;

/// <summary>What the tower's traffic is to the tower at a moment: departing, in the pattern, arriving, or none of them.</summary>
public enum TowerTrafficRole
{
    /// <summary>No stated intent, or traffic the tower no longer works as departing, pattern or arriving.</summary>
    None,

    /// <summary>Departing the runway, until it is transferred or leaves.</summary>
    Departure,

    /// <summary>Staying in the tower's pattern.</summary>
    Pattern,

    /// <summary>Arriving at the runway, until its runway operation.</summary>
    Arrival,
}

/// <summary>What the controller said the aircraft does after its next runway operation.</summary>
public enum AfterRunway
{
    /// <summary>Departs and is transferred to departure control (a departure instruction, an IFR low approach's climb-out).</summary>
    Transfer,

    /// <summary>Stays with the tower in its pattern (closed traffic, a VFR go-around or pattern re-entry).</summary>
    Keep,

    /// <summary>Lands to a full stop.</summary>
    FullStop,
}

/// <summary>Why a <see cref="AfterRunway.Keep"/> plan keeps the aircraft: the closed traffic the controller gave it, if any.</summary>
public enum ClosedTraffic
{
    /// <summary>No closed traffic was given: any plan that is no keep, and a keep of an aircraft that stays with the tower without it.</summary>
    None,

    /// <summary>Closed traffic given on its own (a closed-traffic takeoff clearance, MLT, MRT, a go-around into the pattern).</summary>
    Assigned,

    /// <summary>
    /// Closed traffic given with a landing-type clearance (a touch-and-go, stop-and-go or option, or a low approach with a traffic
    /// pattern): it goes with that clearance until its runway operation, and from then on stands as if given on its own.
    /// </summary>
    WithClearance,
}

/// <summary>Where a departure under a <see cref="AfterRunway.Transfer"/> plan is transferred.</summary>
public enum TransferAt
{
    /// <summary>
    /// About 1/2 mile beyond the runway end: 7110.65 3-9-3.b.1 for IFR, SVFR, VFR receiving radar service and TRSA VFR
    /// departures; for any other departure, a simplification.
    /// </summary>
    RunwayEndHalfMile,

    /// <summary>On the exit heading of a pattern-exit departure, once its exit legs are flown.</summary>
    ExitHeading,

    /// <summary>
    /// A go-around or missed approach off an instrument approach: an arrival until it crosses the landing threshold, a departure
    /// thereafter (7110.65 4-8-12), so due once past the threshold and 1/2 mile clear of the runway; one turned before the
    /// threshold is due once 1/2 mile clear of both the runway and its extended final.
    /// </summary>
    PastThreshold,
}

/// <summary>
/// The controller's plan for an aircraft after the runway, written only where the controller states intent. The traffic role
/// is computed from it and the aircraft's latched runway events (<see cref="TowerTrafficRoles.RoleOf"/>).
/// </summary>
/// <param name="AfterRunway">What the aircraft does after its next runway operation.</param>
/// <param name="TransferAt">Where a transferred departure is transferred.</param>
/// <param name="Runway">The runway the plan is for.</param>
/// <param name="OperationCount">The aircraft's <see cref="AircraftState.RunwayOperationCount"/> when the plan was written.</param>
/// <param name="Immediate">
/// The plan is in effect from when it was written rather than after the next runway operation: a takeoff clearance, closed
/// traffic approved, a go-around or missed approach.
/// </param>
/// <param name="ClosedTraffic">The closed traffic a keep was written for.</param>
public sealed record TowerPlan(
    AfterRunway AfterRunway,
    TransferAt TransferAt,
    RunwayInfo Runway,
    int OperationCount,
    bool Immediate,
    ClosedTraffic ClosedTraffic
)
{
    /// <summary>
    /// The plan as its snapshot DTO, the enums as their integer values. A keep always states its closed traffic, so none restores
    /// as none; any other plan has none and leaves it out.
    /// </summary>
    public TowerPlanDto ToSnapshot() =>
        new()
        {
            AfterRunway = (int)AfterRunway,
            TransferAt = (int)TransferAt,
            Runway = Runway.ToSnapshot(),
            OperationCount = OperationCount,
            Immediate = Immediate,
            ClosedTraffic = (AfterRunway == AfterRunway.Keep) ? (int)ClosedTraffic : null,
        };

    /// <summary>The plan a snapshot DTO holds.</summary>
    /// <param name="dto">The snapshot's plan.</param>
    /// <param name="runwayOperationCount">The restored aircraft's <see cref="AircraftState.RunwayOperationCount"/>.</param>
    /// <returns>The restored plan.</returns>
    /// <exception cref="InvalidDataException">An enum value the snapshot holds is not one the enum defines.</exception>
    public static TowerPlan FromSnapshot(TowerPlanDto dto, int runwayOperationCount)
    {
        var plan = new TowerPlan(
            RestoreEnum<AfterRunway>(dto.AfterRunway, nameof(AfterRunway)),
            RestoreEnum<TransferAt>(dto.TransferAt, nameof(TransferAt)),
            RunwayInfo.FromSnapshot(dto.Runway),
            dto.OperationCount,
            dto.Immediate,
            ClosedTraffic.None
        );
        return plan with
        {
            ClosedTraffic = dto.ClosedTraffic is { } stated
                ? RestoreEnum<ClosedTraffic>(stated, nameof(ClosedTraffic))
                : UnstatedClosedTraffic(plan, runwayOperationCount),
        };
    }

    /// <summary>A snapshot that states no closed traffic was written when a keep in effect was closed traffic.</summary>
    private static ClosedTraffic UnstatedClosedTraffic(TowerPlan plan, int runwayOperationCount) =>
        ((plan.AfterRunway == AfterRunway.Keep) && TowerTrafficRoles.InEffect(plan, runwayOperationCount))
            ? ClosedTraffic.Assigned
            : ClosedTraffic.None;

    private static T RestoreEnum<T>(int value, string field)
        where T : struct, Enum =>
        Enum.IsDefined(typeof(T), value)
            ? (T)Enum.ToObject(typeof(T), value)
            : throw new InvalidDataException($"Snapshot TowerPlan.{field} {value} is not a defined value");
}

/// <summary>The tower traffic role, computed from the controller's plan and the aircraft's latched runway events.</summary>
public static class TowerTrafficRoles
{
    /// <summary>
    /// The aircraft's tower traffic role. A full stop is an arrival until it is on the ground; a kept aircraft is pattern traffic
    /// while the pilot is tuned to this tower, except that one kept by a landing-type clearance (not immediate) arrives until its
    /// runway operation (7110.65 3-8-2), wherever the pilot is tuned; a transferred aircraft departs once its plan is in effect (written as
    /// immediate, or a runway operation made since it was written) and arrives before that. A transferred departure tuned to radar still
    /// departs: who owns its communications is separate from its role.
    /// </summary>
    /// <param name="plan">The controller's plan for after the runway (<see cref="AircraftState.TowerPlan"/>); null for none.</param>
    /// <param name="runwayOperationCount">The aircraft's <see cref="AircraftState.RunwayOperationCount"/>.</param>
    /// <param name="isOnGround">Whether the aircraft is on the ground.</param>
    /// <param name="tunedToTheTower">Whether the pilot is tuned to this tower, not to radar, another tower, advisory or nothing.</param>
    /// <returns>The role; <see cref="TowerTrafficRole.None"/> when there is no plan.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The plan's <see cref="TowerPlan.AfterRunway"/> is not a defined value.</exception>
    public static TowerTrafficRole RoleOf(TowerPlan? plan, int runwayOperationCount, bool isOnGround, bool tunedToTheTower)
    {
        if (plan is null)
        {
            return TowerTrafficRole.None;
        }

        return plan.AfterRunway switch
        {
            AfterRunway.FullStop => FullStopRole(isOnGround),
            AfterRunway.Keep => KeepRole(plan, runwayOperationCount, tunedToTheTower),
            AfterRunway.Transfer => TransferRole(plan, runwayOperationCount),
            _ => throw new ArgumentOutOfRangeException(nameof(plan), plan.AfterRunway, "Not a defined AfterRunway value"),
        };
    }

    /// <summary>
    /// The aircraft's tower traffic role from its own plan, runway operations, ground state and tuned position: every reader
    /// asks through this overload with the student's position, so they agree on whether the pilot is tuned to the tower
    /// (<see cref="IsTunedToTheTower"/>).
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="studentPosition">The student's position (<see cref="SimScenarioState.StudentPosition"/>); null for none.</param>
    /// <returns>The role; <see cref="TowerTrafficRole.None"/> when there is no plan.</returns>
    public static TowerTrafficRole RoleOf(AircraftState aircraft, TrackOwner? studentPosition) =>
        RoleOf(aircraft.TowerPlan, aircraft.RunwayOperationCount, aircraft.IsOnGround, IsTunedToTheTower(aircraft, studentPosition));

    /// <summary>
    /// Whether the pilot counts as tuned to the tower for its traffic role: tuned to a tower-cab local position, or tuned to
    /// nothing (on the student's frequency) unless the student works a radar position.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="studentPosition">The student's position (<see cref="SimScenarioState.StudentPosition"/>); null for none.</param>
    /// <returns>True when the pilot is on the tower's frequency.</returns>
    public static bool IsTunedToTheTower(AircraftState aircraft, TrackOwner? studentPosition) =>
        (aircraft.TunedPosition is { } tuned) ? (AtcPositionTypeClassifier.Classify(tuned.Callsign) is "TWR") : !IsRadarPosition(studentPosition);

    /// <summary>
    /// Whether the pilot has been transferred to radar: tuned to a radar position, or tuned to nothing (on the student's
    /// frequency) when the student works a radar position.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="studentPosition">The student's position (<see cref="SimScenarioState.StudentPosition"/>); null for none.</param>
    /// <returns>True when the pilot is on a radar position's frequency.</returns>
    public static bool IsTunedToRadar(AircraftState aircraft, TrackOwner? studentPosition) =>
        (aircraft.TunedPosition is { } tuned) ? DeparturePosition.IsRadar(tuned.Callsign) : IsRadarPosition(studentPosition);

    private static bool IsRadarPosition(TrackOwner? position) => (position is { } radar) && DeparturePosition.IsRadar(radar.Callsign);

    private static TowerTrafficRole FullStopRole(bool isOnGround) => isOnGround ? TowerTrafficRole.None : TowerTrafficRole.Arrival;

    private static TowerTrafficRole KeepRole(TowerPlan plan, int runwayOperationCount, bool tunedToTheTower)
    {
        if (!InEffect(plan, runwayOperationCount))
        {
            return TowerTrafficRole.Arrival;
        }

        return tunedToTheTower ? TowerTrafficRole.Pattern : TowerTrafficRole.None;
    }

    private static TowerTrafficRole TransferRole(TowerPlan plan, int runwayOperationCount) =>
        InEffect(plan, runwayOperationCount) ? TowerTrafficRole.Departure : TowerTrafficRole.Arrival;

    /// <summary>Whether the plan is in effect: written as immediate, or a runway operation made since it was written.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="runwayOperationCount">The aircraft's <see cref="AircraftState.RunwayOperationCount"/>.</param>
    /// <returns>True once the plan applies.</returns>
    public static bool InEffect(TowerPlan plan, int runwayOperationCount) => plan.Immediate || (runwayOperationCount > plan.OperationCount);
}
