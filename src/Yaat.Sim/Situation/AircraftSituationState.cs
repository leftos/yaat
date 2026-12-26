using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Situation;

/// <summary>
/// The aircraft's stored situation and its liftoff time. The <c>Situation</c> spine step classifies the aircraft once
/// a second into <see cref="Current"/>, passing the stored value back as the previous one for the hysteresis bands — or,
/// when the stored value is a mapped phase's, the last flight-rules situation (<see cref="LastFlightRules"/>); the
/// server's training-hub projection reads <see cref="Current"/> rather than classifying again.
/// </summary>
public class AircraftSituationState
{
    /// <summary>The situation the last <c>Situation</c> step computed; <see cref="AircraftSituation.Unknown"/> until it first runs.</summary>
    public AircraftSituation Current { get; set; } = AircraftSituation.Unknown;

    /// <summary>
    /// The last situation the classifier's flight-rules arms (its flight-rules and VFR predicates) produced: one of
    /// <see cref="AircraftSituation.IfrEnroute"/>, <see cref="AircraftSituation.IfrArrival"/>,
    /// <see cref="AircraftSituation.VfrFlightFollowing"/>, <see cref="AircraftSituation.VfrArrivalInbound"/> and
    /// <see cref="AircraftSituation.VfrDeparting"/> (a pattern exit's phase maps to the last even without the
    /// predicates). The <c>Situation</c> step passes it back as the classifier's previous situation whenever
    /// <see cref="Current"/> is a mapped phase's instead, so the hysteresis bands survive an interlude such as a hold.
    /// Reset to <see cref="AircraftSituation.Unknown"/> whenever the step sees the aircraft on the ground, so a new
    /// flight starts unlatched.
    /// </summary>
    public AircraftSituation LastFlightRules { get; set; } = AircraftSituation.Unknown;

    /// <summary>
    /// Sim time (seconds) of the aircraft's most recent liftoff, stamped by the <c>Situation</c> step when it finds the
    /// aircraft airborne after seeing it on the ground (<see cref="WasOnGround"/>), to the second. Null for an aircraft
    /// that has not lifted off since it spawned or was restored from a snapshot written before the field existed: it
    /// reads as departed long ago.
    /// </summary>
    public double? AirborneAtSeconds { get; set; }

    /// <summary>
    /// Whether the aircraft was on the ground at the last <c>Situation</c> step. False until that step first sees it
    /// on the ground, so an aircraft spawned airborne is never stamped; a warp into the air clears it, so a warp is
    /// never a liftoff.
    /// </summary>
    public bool WasOnGround { get; set; }

    /// <summary>
    /// Whether the aircraft was arriving at the last <c>Situation</c> step: cleared for an approach
    /// (<see cref="Yaat.Sim.Phases.PhaseList.ActiveApproach"/>) or in the tower's arrival side
    /// (<see cref="Yaat.Sim.Phases.TowerCabPhases.IsArriving"/>: a pattern-exit departure's own legs are not). The step clears
    /// <see cref="AircraftState.LiftoffRunway"/> on the second this turns true, so an option's liftoff inside the arrival side
    /// keeps the runway it records. False until the step first sees the aircraft arriving.
    /// </summary>
    public bool WasArriving { get; set; }

    /// <summary>
    /// The flags the last <c>Situation</c> step computed (<see cref="SituationFlagCalculator"/>); the next step reads
    /// them back as the previous second's, which the latched flags hold on. <see cref="SituationFlags.None"/> until it
    /// first runs.
    /// </summary>
    public SituationFlags Flags { get; set; }

    /// <summary>
    /// The runway to cross next that the last <c>Situation</c> step found (<see cref="SituationFlagCalculator.NextCrossingRunway"/>),
    /// as the end to name in <c>CROSS</c> (e.g. "28R"); null when the next bar is no runway crossing, or until it first runs.
    /// </summary>
    public string? NextCrossingRunway { get; set; }

    /// <summary>
    /// The named exits ahead the last <c>Situation</c> step found: the rollout's list while <c>LandingPhase</c> rolls out, the
    /// forecast inside the final window (<c>FinalApproachExitForecast</c>). Null when no list applies (anywhere else, or no
    /// layout or hold-short data); empty when one applies but no exit is makeable.
    /// </summary>
    public IReadOnlyList<ExitAheadDto>? ExitsAhead { get; set; }

    /// <summary>
    /// Where the aircraft's driven route meets other aircraft's, as the last <c>Situation</c> step found
    /// (<see cref="GroundConflictDetector.MeetPointsOf"/>): one row per other on-ground aircraft whose route shares a junction
    /// with its own within the convergence look-ahead, in world order. Null when there is none, the aircraft has no route or
    /// no ground layout or is airborne, or until the step first runs.
    /// </summary>
    public IReadOnlyList<GroundMeetPointDto>? MeetPoints { get; set; }

    public AircraftSituationStateDto ToSnapshot() =>
        new()
        {
            Current = (int)Current,
            LastFlightRules = (int)LastFlightRules,
            AirborneAtSeconds = AirborneAtSeconds,
            WasOnGround = WasOnGround,
            WasArriving = WasArriving,
            Flags = (int)Flags,
            NextCrossingRunway = NextCrossingRunway,
            ExitsAhead = ExitsAhead is { } exits ? [.. exits] : null,
            MeetPoints = MeetPoints is { } meetPoints ? [.. meetPoints] : null,
        };

    public static AircraftSituationState FromSnapshot(AircraftSituationStateDto dto) =>
        new()
        {
            Current = (AircraftSituation)dto.Current,
            LastFlightRules = (AircraftSituation)dto.LastFlightRules,
            AirborneAtSeconds = dto.AirborneAtSeconds,
            WasOnGround = dto.WasOnGround,
            WasArriving = dto.WasArriving,
            Flags = (SituationFlags)dto.Flags,
            NextCrossingRunway = dto.NextCrossingRunway,
            ExitsAhead = dto.ExitsAhead,
            MeetPoints = dto.MeetPoints,
        };
}
