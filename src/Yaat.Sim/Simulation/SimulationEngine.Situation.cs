using Yaat.Sim.Data.Airport;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Simulation;

public sealed partial class SimulationEngine
{
    /// <summary>
    /// Brings up to date what the displays and the menus read from one aircraft: its surface membership
    /// (<see cref="EvaluateSurfaceMembership(AircraftState)"/>) and its situation. The steps that write both run only on ticks, so a body
    /// that puts an aircraft in the world or changes it between ticks (a spawn, a load, an accepted command) calls this, on every run
    /// kind. For an unchanged aircraft it stores what it already holds: each latched value stays set on the state that set it.
    /// </summary>
    public void EvaluateBetweenTicks(AircraftState ac)
    {
        EvaluateSurfaceMembership(ac);
        if (Scenario is { } scenario)
        {
            EvaluateSituation(ac, scenario);
        }
    }

    /// <summary><see cref="EvaluateBetweenTicks(AircraftState)"/> for each aircraft a room-wide command changed.</summary>
    public void EvaluateBetweenTicks(IReadOnlyList<AircraftState> changed)
    {
        foreach (AircraftState ac in changed)
        {
            EvaluateBetweenTicks(ac);
        }
    }

    /// <summary>
    /// Stores one aircraft's <see cref="AircraftSituationState.Current"/>, <see cref="AircraftSituationState.Flags"/> and the two runways
    /// named beside them, from its state and the values stored before. The liftoff stamp, the exits ahead and the meet points are the
    /// <c>Situation</c> step's alone (<see cref="TickSituation"/>).
    /// </summary>
    private void EvaluateSituation(AircraftState ac, SimScenarioState scenario)
    {
        AircraftSituationState situation = ac.Situation;
        situation.Current = SituationClassifier.Classify(ac, scenario.ElapsedSeconds, PreviousSituation(situation));
        RecordFlightRulesSituation(situation, ac.IsOnGround);
        // Layouts are resolved only for the phases that read them: a resolve can fetch and pin an airport's map.
        AirportGroundLayout? groundLayout = SituationFlagCalculator.NeedsGroundLayout(situation.Current, ac.Phases?.CurrentPhase)
            ? (ac.Ground.Layout ?? ResolveGroundLayout(ac))
            : null;
        situation.Flags = SituationFlagCalculator.Compute(ac, situation.Current, situation.Flags, groundLayout, AssignedRunwayLayout(ac));
        situation.DepartureClearanceRunway = SituationFlagCalculator.DepartureClearanceRunway(ac, situation.Flags);
        situation.NextCrossingRunway = SituationFlagCalculator.NextCrossingRunway(ac, situation.Current, groundLayout, scenario.ActiveRunways);
    }

    /// <summary>The ground layout of the assigned runway's own airport on an instrument approach phase, else null.</summary>
    private AirportGroundLayout? AssignedRunwayLayout(AircraftState ac) =>
        (SituationFlagCalculator.IsInstrumentApproachPhase(ac.Phases?.CurrentPhase) && (ac.Phases?.AssignedRunway is { } runway))
            ? ResolveAirportLayout(runway.AirportId)
            : null;
}
