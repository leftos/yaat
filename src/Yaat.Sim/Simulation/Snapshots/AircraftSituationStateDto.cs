using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>Snapshot of <see cref="Yaat.Sim.Situation.AircraftSituationState"/>; every field defaults cleanly.</summary>
public sealed class AircraftSituationStateDto
{
    /// <summary>The stored <see cref="Yaat.Sim.Situation.AircraftSituation"/> as its fixed number.</summary>
    public int Current { get; init; }

    /// <summary>
    /// The last flight-rules situation the <c>Situation</c> step stored, as its fixed number; written only when one is
    /// latched, so a snapshot without one keeps its old bytes, and 0 (unknown) when absent, so a snapshot written before
    /// the field existed reads as unlatched.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LastFlightRules { get; init; }

    /// <summary>Sim time (seconds) of the most recent liftoff; null when none has been seen.</summary>
    public double? AirborneAtSeconds { get; init; }

    /// <summary>Whether the last <c>Situation</c> step saw the aircraft on the ground; false when absent.</summary>
    public bool WasOnGround { get; init; }

    /// <summary>The stored <see cref="Yaat.Sim.Situation.SituationFlags"/> as their fixed bits; 0 (none) when absent.</summary>
    public int Flags { get; init; }

    /// <summary>The runway to cross next, as the end to name in <c>CROSS</c>; null when none or absent.</summary>
    public string? NextCrossingRunway { get; init; }

    /// <summary>
    /// The runway a bare <c>CTO</c> or <c>LUAW</c> would clear the aircraft for, by the end to name; written only when there is one,
    /// so a snapshot without one keeps its old bytes, and null (neither would be taken) when absent.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DepartureClearanceRunway { get; init; }

    /// <summary>
    /// The named exits ahead the last <c>Situation</c> step found; written only when there is a list, so a snapshot without one
    /// keeps its old bytes, and null (no list) when absent.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ExitAheadDto>? ExitsAhead { get; init; }

    /// <summary>
    /// Where the aircraft's route meets other aircraft's, as the last <c>Situation</c> step found; written only when there is a row,
    /// so a snapshot without one keeps its old bytes, and null (none) when absent.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<GroundMeetPointDto>? MeetPoints { get; init; }
}
