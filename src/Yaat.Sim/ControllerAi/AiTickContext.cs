using Yaat.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// What the host hands <see cref="AiControllerService.Tick"/> each second; the service turns it into an
/// <see cref="AiTickContext"/>.
/// </summary>
public sealed record AiTickInputs
{
    public required SimScenarioState Scenario { get; init; }

    public required SimulationWorld World { get; init; }

    public required IReadOnlyList<AircraftState> Aircraft { get; init; }

    public required Func<AircraftState, AirportGroundLayout?> LayoutFor { get; init; }

    public required Func<string?, IReadOnlyList<RunwayInfo>> RunwaysFor { get; init; }

    public required IReadOnlyList<ActiveConflict> ActiveConflicts { get; init; }

    public required IReadOnlyList<EramActiveConflict> EramConflicts { get; init; }

    public required Attendance Attendance { get; init; }

    public required ConsolidationState ConsolidationState { get; init; }
}

/// <summary>Everything a brain may read or act on during one AI tick. Read-only views of the sim plus the AI's own state.</summary>
public sealed class AiTickContext
{
    public required IReadOnlyList<AircraftState> Snapshot { get; init; }

    public required AiWorldView View { get; init; }

    public required SimScenarioState Scenario { get; init; }

    public required SimulationWorld World { get; init; }

    public required IAiCommandSink Sink { get; init; }

    public required IAiStaffing Staffing { get; init; }

    /// <summary>The AI's seed; every position draws its transmission gaps from it.</summary>
    public required int Seed { get; init; }

    /// <summary>Numbers the instructions of every position.</summary>
    public required InstructionNumbers Numbers { get; init; }

    public required double ElapsedSeconds { get; init; }

    public required AiAnomalyLog Anomalies { get; init; }

    /// <summary>Outcomes of the commands issued on earlier ticks that the host has since dispatched.</summary>
    public required IReadOnlyList<AiCommandOutcome> Outcomes { get; init; }

    public required WeatherProfile? Weather { get; init; }

    public required IReadOnlyList<ActiveConflict> ActiveConflicts { get; init; }

    public required IReadOnlyList<EramActiveConflict> EramConflicts { get; init; }

    public required double AutoAcceptDelaySeconds { get; init; }

    /// <summary>The positions CRC clients work in the room, as the auto-accept timer reads them.</summary>
    public required Attendance Attendance { get; init; }

    /// <summary>The room's manual consolidation overrides, which the attendance check resolves a TCP's owner through.</summary>
    public required ConsolidationState ConsolidationState { get; init; }

    /// <summary>The navigation data the room runs on: field elevations for the ERAM coverage check, among others.</summary>
    public required NavigationDatabase NavDb { get; init; }

    /// <summary>The ground layout an aircraft is operating on; null when its airport has none loaded.</summary>
    public required Func<AircraftState, AirportGroundLayout?> LayoutFor { get; init; }

    /// <summary>The runways (pavements) of an airport given as FAA or ICAO id; empty when unknown.</summary>
    public required Func<string?, IReadOnlyList<RunwayInfo>> RunwaysFor { get; init; }

    /// <summary>The session's runway-in-use decisions, shared by every brain so Ground and Local agree.</summary>
    public required RunwayInUseState RunwayInUse { get; init; }

    /// <summary>What the AI positions have asked of and approved for each other; carried tick to tick, forgotten on a reset.</summary>
    public required AiCoordinationBus Coordination { get; init; }

    /// <summary>
    /// The name of the rule running now, which a brain sets before each call into a rule so that a throw can be laid to it; null
    /// while a brain works outside its rules.
    /// </summary>
    public string? CurrentRule { get; set; }
}

/// <summary>A per-position controller brain. Brains tick in (role rank, position id) order; each acts only on its own jurisdiction.</summary>
public interface IPositionBrain
{
    AiPositionConfig Position { get; }

    void Tick(AiTickContext context);

    /// <summary>Forgets every per-aircraft memo — after a scenario reload or a snapshot restore.</summary>
    void Reset();
}
