using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>
/// The aircraft cleared onto the runway ahead of a pilot who gave up his takeoff: he waits for them, and the simulated tower has the student on
/// Ground take their clearances back.
/// </summary>
public sealed partial class SimulationEngine
{
    /// <summary>How long after his stop an aircraft that stands still no longer counts when there is no student on Ground to ask, seconds.</summary>
    private const double StandsForGoodSeconds = 300;

    /// <summary>How long the simulated tower waits before it asks the student again, seconds.</summary>
    private const double CancelRepeatSeconds = 120;

    /// <summary>
    /// When the simulated tower last asked for the clearance of an aircraft in a pilot's way to be cancelled, by the two callsigns. It decides
    /// nothing but when the line is shown, so it is not in a snapshot: after a restore the line may come once more.
    /// </summary>
    private readonly Dictionary<(string Pilot, string Other), double> _simulatedTowerCancelRequests = [];

    /// <summary>An aircraft with a clearance onto the runway, and where it enters it.</summary>
    private readonly record struct ClearedAircraft(AircraftState Aircraft, ClearedRunwayEntry Entry);

    /// <summary>
    /// Who is cleared to enter the runway between the pilot and <paramref name="exitEnd"/> and is not on it yet. What such an aircraft waits for
    /// itself plays no part, since that may end at any time.
    /// </summary>
    private List<ClearedAircraft> ClearedAhead(PilotOnRunway pilot, LatLon exitEnd, List<AircraftState> traffic)
    {
        List<ClearedAircraft> found = [];
        bool isSoloRoom = Scenario!.SoloTrainingMode;
        foreach (AircraftState other in traffic)
        {
            if (ReferenceEquals(other, pilot.Aircraft) || HasEntered(other, pilot))
            {
                continue;
            }

            foreach (ClearedRunwayEntry entry in ClearedRunwayEntry.Of(other, pilot.Runway, pilot.Layout, pilot.Aircraft.Callsign, isSoloRoom))
            {
                if (IsAheadUpTo(pilot, exitEnd, other, entry.At))
                {
                    found.Add(new ClearedAircraft(other, entry));
                    break;
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The first of those cleared ahead that the stopped pilot waits for; null when there is none. A student on Ground is asked to cancel each
    /// clearance there is to cancel. Nobody else can be asked, so without him one that stands still counts for
    /// <see cref="StandsForGoodSeconds"/> only.
    /// </summary>
    private AircraftState? WaitsForCleared(PilotOnRunway pilot, LatLon exitEnd, TaxiBackPass pass)
    {
        List<ClearedAircraft> cleared = ClearedAhead(pilot, exitEnd, pass.Traffic);
        if (StudentAnswersForGround(pilot.Aircraft))
        {
            AskToCancel(pilot, cleared, pass);
        }
        else if (Scenario!.ElapsedSeconds - pilot.Aircraft.Ground.RejectedTakeoff!.StoppedAtSeconds >= StandsForGoodSeconds)
        {
            cleared.RemoveAll(other => GroundWaitChain.StandsStill(other.Aircraft));
        }

        return cleared.Count > 0 ? cleared[0].Aircraft : null;
    }

    /// <summary>
    /// One cleared onto the runway ahead of a pilot who already taxies off it: the student on Ground is asked at once to cancel it.
    /// </summary>
    private void WatchTheWayOff(PilotOnRunway pilot, TaxiBackPass pass)
    {
        if (
            (pilot.Aircraft.Phases?.CurrentPhase is RunwayExitPhase exit)
            && (ExitEndOf(pilot, exit) is { } exitEnd)
            && StudentAnswersForGround(pilot.Aircraft)
        )
        {
            AskToCancel(pilot, ClearedAhead(pilot, exitEnd, pass.Traffic), pass);
        }
    }

    private static LatLon? ExitEndOf(PilotOnRunway pilot, RunwayExitPhase exit) =>
        exit.ExitPathForHoldShort is { } chosen ? FarEndOf(pilot, chosen.Path) : exit.TargetHoldShortNode?.Position;

    private void AskToCancel(PilotOnRunway pilot, List<ClearedAircraft> cleared, TaxiBackPass pass)
    {
        double now = Scenario!.ElapsedSeconds;
        foreach ((AircraftState other, ClearedRunwayEntry entry) in cleared.Where(other => other.Entry.CanBeCancelled))
        {
            (string, string) pair = (pilot.Aircraft.Callsign, other.Callsign);
            pass.AskedToCancel.Add(pair);
            // A room taken back in time has asked "later" than now, which says nothing about this time round.
            if (_simulatedTowerCancelRequests.TryGetValue(pair, out double askedAt) && (now >= askedAt) && (now - askedAt < CancelRepeatSeconds))
            {
                continue;
            }

            _simulatedTowerCancelRequests[pair] = now;
            string what = entry.Crosses ? "crossing of" : "clearance onto";
            string where = entry.Taxiway is { } taxiway ? $" at {taxiway}" : "";
            EmitTerminal(
                "System",
                other.Callsign,
                $"[Sim tower] Cancel {other.Callsign}'s {what} runway {pilot.Runway.Designator}{where}, traffic taxiing off the runway"
            );
        }
    }

    /// <summary>Forgets every request that no longer applies, so that the next clearance of the same aircraft is asked about at once.</summary>
    private void ForgetSettledCancelRequests(TaxiBackPass pass)
    {
        if (_simulatedTowerCancelRequests.Count == 0)
        {
            return;
        }

        foreach ((string, string) pair in _simulatedTowerCancelRequests.Keys.Where(pair => !pass.AskedToCancel.Contains(pair)).ToList())
        {
            _simulatedTowerCancelRequests.Remove(pair);
        }
    }

    private bool StudentAnswersForGround(AircraftState ac) => (GroundAnswering(ac) is { } ground) && IsTheStudent(ground);

    private static bool IsTheStudent(PilotAnsweringPosition ground) =>
        (ground.Agent == PilotAnsweringAgent.Student) || ground.SharesTheStudentsCallsign;
}
