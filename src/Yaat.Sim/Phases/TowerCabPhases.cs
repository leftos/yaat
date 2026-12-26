using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases;

/// <summary>Phase families that place an airborne aircraft inside the tower's (local control's) jurisdiction.</summary>
public static class TowerCabPhases
{
    /// <summary>
    /// The arrival and pattern side of local control: on final, landing, in the traffic pattern (including the exit
    /// leg of a pattern departure), going around, or flying a tower-issued maneuver on final. An aircraft here never
    /// initiates contact with approach or center — the transferring controller hands it over before it enters the next
    /// jurisdiction (7110.65 §2-1-17.a), and the tower keeps it through the go-around and the pattern. Departures
    /// (takeoff roll, initial climb, departure procedure) are deliberately outside this family: they do check in with
    /// departure control once the tower sends them (AIM 5-2-8).
    /// </summary>
    public static bool IsArrivalSide(Phase? phase) =>
        phase
            is FinalApproachPhase
                or LandingPhase
                or HelicopterLandingPhase
                or HelicopterApproachPhase
                or GoAroundPhase
                or LowApproachPhase
                or TouchAndGoPhase
                or StopAndGoPhase
                or STurnPhase
                or MakeTurnPhase
                or PatternEntryPhase
                or UpwindPhase
                or CrosswindPhase
                or DownwindPhase
                or BasePhase
                or MidfieldCrossingPhase
                or TeardropReentryPhase
                or VfrFollowPhase
                or PatternExitPhase;

    /// <summary>
    /// Whether the aircraft is arriving: in the tower's arrival side (<see cref="IsArrivalSide"/> on the effective phase) and not
    /// on a leg of a pattern-exit departure (CTO MRC/MRD/MLC/MLD) whose exit has not completed. The upwind, crosswind, downwind
    /// and exit legs of that departure, and a 360 or S-turns flown on them, are its own: it leaves the pattern on its exit heading
    /// (AIM 4-3-3). Its later re-entry, and a final, a landing or a go-around at any time, is arriving.
    /// </summary>
    public static bool IsArriving(AircraftState aircraft) => IsArrivalSide(aircraft.Phases?.EffectivePhase) && !IsOnAPatternExitLeg(aircraft);

    /// <summary>
    /// Whether the aircraft flies a pattern-exit departure whose exit has not completed: its circuit's <see cref="PatternExitPhase"/>
    /// (built only by <see cref="PatternBuilder.BuildPatternExitCircuit"/>) is still pending or active.
    /// </summary>
    public static bool IsFlyingAPatternExit(AircraftState aircraft) =>
        (aircraft.Phases is { } phases) && phases.Phases.Exists(p => p is PatternExitPhase { Status: PhaseStatus.Pending or PhaseStatus.Active });

    private static bool IsOnAPatternExitLeg(AircraftState aircraft) =>
        (aircraft.Phases?.EffectivePhase is UpwindPhase or CrosswindPhase or DownwindPhase or PatternExitPhase or MakeTurnPhase or STurnPhase)
        && IsFlyingAPatternExit(aircraft);
}
