using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases;

public sealed partial class PhaseList
{
    /// <summary>
    /// Whether every phase is over and the last thing flown from a runway was a departure: a takeoff with no approach, landing or
    /// go-around after it. The aircraft has then left the field of <see cref="AssignedRunway"/>; after a go-around it is still there.
    /// </summary>
    public bool IsFinishedDeparture
    {
        get
        {
            int takeoff = Phases.FindLastIndex(phase => phase is TakeoffPhase or HelicopterTakeoffPhase);
            return IsComplete && (takeoff >= 0) && !Phases.Skip(takeoff + 1).Any(IsArrival);
        }
    }

    private static bool IsArrival(Phase phase) => IsApproach(phase) || IsLandingOrGoAround(phase);

    private static bool IsApproach(Phase phase) =>
        phase is InterceptCoursePhase or ApproachNavigationPhase or ProcedureTurnPhase or FinalApproachPhase or HelicopterApproachPhase;

    private static bool IsLandingOrGoAround(Phase phase) =>
        phase is LandingPhase or HelicopterLandingPhase or TouchAndGoPhase or StopAndGoPhase or LowApproachPhase or GoAroundPhase;
}
