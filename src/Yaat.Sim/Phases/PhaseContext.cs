using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases;

public sealed class PhaseContext
{
    private PilotContactRoster? _pilotContacts;

    public required AircraftState Aircraft { get; init; }
    public required ControlTargets Targets { get; init; }
    public required AircraftCategory Category { get; init; }

    /// <summary>Shortcut for <c>Aircraft.AircraftType</c>.</summary>
    public string AircraftType => Aircraft.AircraftType;
    public required double DeltaSeconds { get; init; }
    public RunwayInfo? Runway { get; init; }
    public double FieldElevation { get; init; }
    public AirportGroundLayout? GroundLayout { get; init; }

    /// <summary>
    /// The room's active runways (<c>SimScenarioState.ActiveRunways</c>), which decide the end a pilot names a runway by
    /// (<see cref="RunwayCrossingEnd.Spoken"/>); <see cref="ActiveRunways.Empty"/> when the room names none.
    /// </summary>
    public required ActiveRunways ActiveRunways { get; init; }

    /// <summary>
    /// The room's auto-cross (<c>SimScenarioState.AutoCrossRunwayMode</c>), read live by a <c>FOLLOWG</c> follower at each runway bar.
    /// Only the engine's per-tick context sets it; a minimal context (<c>CommandDispatcher.BuildMinimalContext</c>) starts and ends
    /// phases and never ticks one, so it leaves it <see cref="Simulation.AutoCrossRunwayMode.Off"/>, which crosses nothing.
    /// </summary>
    public AutoCrossRunwayMode AutoCrossRunwayMode { get; init; }

    /// <summary>The room's towered airports (<c>SimScenarioState.ToweredAirports</c>); empty reads every airport as untowered.</summary>
    public ToweredAirports ToweredAirports { get; init; } = ToweredAirports.Empty;

    /// <summary>
    /// Lookup function to find other aircraft by callsign.
    /// Used by FollowingPhase and ground conflict detection.
    /// </summary>
    public Func<string, AircraftState?>? AircraftLookup { get; init; }

    /// <summary>
    /// Logger for phase diagnostics. Provided by the server tick loop.
    /// </summary>
    public required ILogger Logger { get; init; }

    /// <summary>Active weather profile. Null when no weather is loaded.</summary>
    public WeatherProfile? Weather { get; init; }

    /// <summary>Scenario elapsed time in seconds. Used for approach score timestamps.</summary>
    public double ScenarioElapsedSeconds { get; init; }

    /// <summary>When true, aircraft are automatically cleared to land (no CLAND command needed).</summary>
    public bool AutoClearedToLand { get; init; }

    /// <summary>
    /// When true, an aircraft vacating a runway between two parallels auto-advances to hold short of
    /// the parallel runway when it is reachable on the same exit taxiway with no intervening taxiway
    /// intersection (issue #175). The aircraft still requires an explicit CROSS to cross the parallel.
    /// </summary>
    public bool AutoPullUpToParallel { get; init; }

    /// <summary>
    /// The automatic go-arounds the room lets its pilots fly, by reason (<see cref="Tower.AutoGoAroundReasons"/>). Sourced from
    /// <c>SimScenarioState.AutoGoArounds</c>; with no scenario, the simulation's default.
    /// </summary>
    public Tower.AutoGoAroundReasons AutoGoArounds { get; init; } = Tower.AutoGoAroundReasonsExtensions.SimDefault;

    /// <summary>Whether the room's automatic go-arounds include <paramref name="reason"/>.</summary>
    public bool AllowsAutoGoAround(Tower.AutoGoAroundReasons reason) => (AutoGoArounds & reason) != 0;

    /// <summary>
    /// When true, a departure on its takeoff roll rejects the takeoff on its own when a blocking
    /// occupant is on the runway ahead (<see cref="Tower.RejectedTakeoff"/>). Sourced from
    /// <c>SimScenarioState.AutoRejectTakeoffOnOccupiedRunway</c>.
    /// </summary>
    public bool AutoRejectTakeoffOnOccupiedRunway { get; init; }

    /// <summary>
    /// Every aircraft in the world, for phases that must look at other traffic on their runway. Null in
    /// contexts that carry no world (command-time minimal contexts, some tests).
    /// </summary>
    public Func<IReadOnlyList<AircraftState>>? ListAircraft { get; init; }

    /// <summary>
    /// When true, the simulator plays all pilots and emits readbacks / proactive comms via
    /// <c>PilotResponder</c>. Phases gate any pilot-side speech (e.g.,
    /// <c>AtParkingPhase</c>'s spawn check-in) on this flag so instructor-mode users see
    /// zero behavior change.
    /// </summary>
    public bool SoloTrainingMode { get; init; }

    public string? ScenarioId { get; init; }

    public int SoloParkingInitialCallupRatePercent { get; init; } = 100;

    /// <summary>
    /// Per-approach chance (0–100) that an AI aircraft in solo training spontaneously goes
    /// around on entering <see cref="Tower.FinalApproachPhase"/>. Sourced from
    /// <c>SimScenarioState.SoloGoAroundProbabilityPercent</c>; gated by
    /// <see cref="SoloTrainingMode"/>.
    /// </summary>
    public int SoloGoAroundProbabilityPercent { get; init; }

    /// <summary>
    /// When true, arriving aircraft slow to final approach speed at a per-aircraft distance
    /// (<see cref="Tower.FinalApproachSpeedVariety"/>) instead of the uniform tight floor. Sourced from
    /// <c>SimScenarioState.FinalApproachSpeedVarietyEnabled</c>: on for live sessions and their
    /// recordings, off for pre-feature recordings so they replay unchanged.
    /// </summary>
    public bool FinalApproachSpeedVarietyEnabled { get; init; }

    /// <summary>
    /// The session's turn model (<c>SimScenarioState.TurnModel</c>), set from the session only on the engine's per-tick
    /// context. A minimal context (<c>CommandDispatcher.BuildMinimalContext</c>) leaves it <see cref="TurnModel.Instant"/>,
    /// so turn-lead maths reads the model from the per-tick context in <c>OnTick</c> or from
    /// <see cref="PhysicsTickOptions.TurnModel"/>, never in <c>OnStart</c> from a minimal context.
    /// </summary>
    public TurnModel TurnModel { get; init; }

    /// <summary>
    /// Shared deterministic RNG, captured on snapshot for replay fidelity. Phases that
    /// consume RNG (e.g. <see cref="Tower.FinalApproachPhase"/> solo-training go-around
    /// roll) must use this instead of <c>new Random()</c> so replays regenerate the
    /// same outcomes. Null only in tests that don't exercise RNG-dependent code paths.
    /// </summary>
    public SerializableRandom? Rng { get; init; }

    public Func<double, bool>? TryReserveSoloParkingInitialCallupSlot { get; init; }

    /// <summary>
    /// When true (and <see cref="SoloTrainingMode"/> is false), sim-initiated pilot
    /// transmissions route to <c>AircraftState.PendingPilotSpeech</c> as the <c>PilotSpeechText</c>
    /// from <c>PilotResponder</c>, shown with its written form. When false, the same events fall through to
    /// <c>PendingWarnings</c> with terse controller-debug text. Default false.
    /// </summary>
    public bool RpoShowPilotSpeech { get; init; }

    /// <summary>
    /// Student controller position type (TWR/GND/APP/CTR), derived from the vNAS position callsign.
    /// Used by pilot speech to address the right facility radio name without changing non-matching
    /// generic calls such as a ramp aircraft calling ground during a tower-only scenario.
    /// </summary>
    public string? StudentPositionType { get; init; }

    /// <summary>
    /// True when the aircraft is a <see cref="InitialCallupPlan.RunwayNoPreset"/> runway spawn whose call is still open and
    /// the loaded ARTCC config has a tower cab at its runway's airport. Evaluated by the engine (which holds the config)
    /// only for such aircraft; false for every other.
    /// </summary>
    public bool IsRunwaySpawnFieldTowered { get; init; }

    /// <summary>Student controller track owner, if the scenario selected a student TCP.</summary>
    public TrackOwner? StudentPosition { get; init; }

    /// <summary>Scenario ARTCC id used to resolve ARTCC-scoped custom SOP data.</summary>
    public string? ArtccId { get; init; }

    /// <summary>Scenario primary airport id used when an aircraft lacks a filed destination.</summary>
    public string? PrimaryAirportId { get; init; }

    /// <summary>
    /// Resolved ATIS information letter for the primary field (e.g. "A"), or null to suppress the
    /// "with information X" clause when the field has no ATIS. Production sets this from
    /// <see cref="Pilot.PilotResponder.ResolvePrimaryFieldAtisLetter"/>; the "A" default keeps the
    /// clause present for test-constructed contexts.
    /// </summary>
    public string? AtisLetter { get; init; } = "A";

    /// <summary>ARTCC-specific SOP exceptions for initial pilot contact transfer.</summary>
    public InitialContactTransferCatalog InitialContactTransfers { get; init; } = InitialContactTransferCatalog.Empty;

    /// <summary>
    /// Who answers pilot calls this session (<see cref="PilotContactRoster"/>): the AI-staffed positions and, in solo
    /// training, the student with their vNAS radio name. Production builders set it from
    /// <c>SimScenarioState.PilotContacts</c>; a hand-built context that leaves it unset derives the student-only
    /// roster from <see cref="SoloTrainingMode"/> / <see cref="StudentPosition"/> (generic facility wording), which is
    /// exactly the pre-roster behavior.
    /// </summary>
    public PilotContactRoster PilotContacts
    {
        get => _pilotContacts ??= PilotContactRoster.ForStudent(SoloTrainingMode, StudentPosition, StudentPositionType, null);
        init => _pilotContacts = value;
    }

    /// <summary>
    /// The towers AI Ground can send departures to. Null in a context whose builder does not say; a pilot on AI Ground's frequency
    /// then takes it that Ground can.
    /// </summary>
    public ControllerAi.TowersForGround? TowersForGround { get; init; }

    /// <summary>The SOP initial-contact inputs the roster's student branch evaluates.</summary>
    public InitialContactEligibilityContext ToEligibilityContext() =>
        new(StudentPosition, StudentPositionType, ArtccId, PrimaryAirportId, InitialContactTransfers);

    /// <summary>
    /// The local tower position (TrackOwner), if the student is controlling tower.
    /// Used by InitialClimbPhase to hold RV SID heading while tower owns the track.
    /// </summary>
    public TrackOwner? TowerPosition { get; init; }

    /// <summary>
    /// Returns true if the given hold-short node is already occupied by another aircraft.
    /// Provided by the server tick loop to prevent stacking at hold-short points.
    /// </summary>
    public Func<int, bool>? IsHoldShortNodeOccupied { get; init; }

    /// <summary>
    /// The set of occupied hold-short node IDs. Passed directly to
    /// <see cref="AirportGroundLayout.FindExitFromCenterline"/> so the BFS
    /// excludes occupied exits during scoring (not just after).
    /// </summary>
    public HashSet<int>? OccupiedHoldShortNodes { get; init; }

    /// <summary>
    /// Marks a hold-short node as occupied within the current tick.
    /// Called when an aircraft snaps to a hold-short, so subsequent aircraft
    /// in the same tick see it as occupied.
    /// </summary>
    public Action<int>? MarkHoldShortNodeOccupied { get; init; }

    /// <summary>
    /// Adds the aircraft, which has just committed to a runway exit, to the current tick's occupants of every
    /// exit-capacity segment that exit enters, so an arrival ticking later in the same tick counts it. Provided by the
    /// server tick loop.
    /// </summary>
    public Action? JoinExitSegmentOccupants { get; init; }
}
