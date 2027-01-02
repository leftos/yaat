using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>The takeoff clearances nobody in the room gives.</summary>
public sealed partial class SimulationEngine
{
    /// <summary>
    /// The takeoff clearances nobody in the room gives, in a solo room only, judged in one pass over the three kinds of departure at their departure
    /// runway (<see cref="IsAtItsDepartureRunway"/>):
    /// <list type="bullet">
    /// <item>one released from a hold for release, a deterministic readback jitter after its release (<see cref="IsDueAfterItsRelease"/>);</item>
    /// <item>one the student transferred to a tower that is simulated (<see cref="PilotContactRoster.TowerIsSimulatedAt"/>),
    /// <see cref="SimulatedTowerCtoDelaySeconds"/> after the transfer, or after its pilot refused an earlier takeoff clearance for traffic on the
    /// runway (<see cref="IsDueForSimulatedTowerTakeoff"/>);</item>
    /// <item>one flying VFR from a field with no tower whose pilot refused a takeoff clearance for traffic on the runway, which goes by itself as
    /// long after that (<see cref="IsDueToGoByItself"/>).</item>
    /// </list>
    /// Before them the pilots who gave up a takeoff during the roll are taken a step further on their way off the runway and back, which gives the
    /// simulated tower's taxi orders too (<see cref="ProcessTaxiBacks"/>).
    /// For a pilot who declined his clearance lined up, both delays count from the refusal (<see cref="DeclinedLinedUpAtSeconds"/>).
    /// None is due whose clearance the controller took back, until he has a word for it (<see cref="AircraftGroundOps.AwaitsWordAfterTakeBack"/>),
    /// nor one on his way back from a takeoff he gave up (<see cref="IsBroughtBackByTheTower"/>).
    /// They are taken by the time of the release, the transfer or the refusal, then by callsign, and each is cleared when the runway is free
    /// (<see cref="SimulatedTowerRunwayGuard"/>), counting those cleared before it in the pass. One that has to wait keeps its release or its
    /// transfer, is asked about again next second, and does not stop the next. In an RPO room a released departure is released and nothing more,
    /// and leaves on the RPO's takeoff clearance or its preset. Reads only snapshotted state and the memoized roster, records nothing and draws
    /// no RNG, so every run kind re-derives the clearances.
    /// </summary>
    internal void ProcessDueDepartures()
    {
        SimScenarioState scenario = Scenario!;
        List<AircraftState> traffic = World.GetSnapshot();
        EndUsedReleases(traffic, scenario.SoloTrainingMode);
        if (!scenario.SoloTrainingMode)
        {
            return;
        }

        ProcessTaxiBacks(traffic);
        List<AircraftState> due = traffic.FindAll(ac =>
            !ac.Ground.AwaitsWordAfterTakeBack
            && !IsBroughtBackByTheTower(ac, scenario)
            && (IsDueAfterItsRelease(ac, scenario) || IsDueForSimulatedTowerTakeoff(ac, scenario) || IsDueToGoByItself(ac, scenario))
        );
        due.Sort(CompareByDueTime);
        foreach (AircraftState ac in due)
        {
            ClearWhenTheRunwayIsFree(ac, traffic);
        }
    }

    /// <summary>
    /// Ends the release of every departure it has nothing left to clear for: all of them in an RPO room, else one cleared or gone. One gone has no
    /// refused takeoff clearance to make good either, waits for no word from the controller, and has no takeoff given up and no line it entered
    /// the runway by.
    /// </summary>
    private void EndUsedReleases(List<AircraftState> traffic, bool solo)
    {
        foreach (AircraftState ac in traffic)
        {
            if (!ac.IsOnGround)
            {
                ac.Ground.RefusedTakeoff = null;
                ac.Ground.AwaitsWordAfterTakeBack = false;
                ac.Ground.RejectedTakeoff = null;
                ac.Ground.RunwayEntryBarNodeId = null;
            }

            if (!ac.Ground.ReleasedForDeparture)
            {
                continue;
            }

            if (!solo)
            {
                ac.Ground.ReleasedForDeparture = false;
                LogReleasedInRpoRoom(ac.Callsign);
            }
            else if (!ac.IsOnGround || IsClearedForItsTakeoff(ac))
            {
                ac.Ground.ReleasedForDeparture = false;
            }
        }
    }

    /// <summary>
    /// A takeoff clearance stored for the taxi (a held preset CTO that fired on the release), or taken at the bar or lined up. A line-up
    /// clearance is none.
    /// </summary>
    private static bool IsClearedForItsTakeoff(AircraftState ac) =>
        (ac.Phases?.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff })
        || RunwayClearance.IsClearedAtTheBar(ac)
        || (ac.Phases?.CurrentPhase is LinedUpAndWaitingPhase { HasTakeoffClearance: true });

    /// <summary>The earlier release or transfer first, then the callsign.</summary>
    private static int CompareByDueTime(AircraftState a, AircraftState b)
    {
        int byTime = DueSinceSeconds(a).CompareTo(DueSinceSeconds(b));
        return byTime != 0 ? byTime : string.CompareOrdinal(a.Callsign, b.Callsign);
    }

    private static double DueSinceSeconds(AircraftState ac) =>
        ac.Ground.ReleasedForDeparture ? ReleasedOrDeclinedAtSeconds(ac) : TransferredOrRefusedAtSeconds(ac) ?? 0;

    /// <summary>
    /// When the pilot, standing on the runway, declined the clearance he had there; null for any other. He used up his release or his transfer with
    /// that clearance, so the time of neither starts a delay for the next.
    /// </summary>
    private static double? DeclinedLinedUpAtSeconds(AircraftState ac) =>
        RejectedTakeoff.AwaitsAnotherClearance(ac) ? ac.Ground.RefusedTakeoffAtSeconds : null;

    private static double ReleasedOrDeclinedAtSeconds(AircraftState ac) => DeclinedLinedUpAtSeconds(ac) ?? ac.Ground.ReleasedAtSeconds;

    /// <summary>
    /// When the simulated tower's delay started for the departure: at the student's transfer or, for one never transferred before it refused the
    /// takeoff clearance it had, or that declined it lined up, at that refusal. Null for neither.
    /// </summary>
    private static double? TransferredOrRefusedAtSeconds(AircraftState ac) =>
        DeclinedLinedUpAtSeconds(ac)
        ?? (ac.Ground.LeftStudentFrequencyAtSeconds, ac.Ground.RefusedTakeoffAtSeconds) switch
        {
            ({ } transferred, { } refused) => Math.Min(transferred, refused),
            var (transferred, refused) => transferred ?? refused,
        };

    /// <summary>Clears a due departure for takeoff unless the runway guard gives a reason to wait, which is logged.</summary>
    private void ClearWhenTheRunwayIsFree(AircraftState ac, List<AircraftState> traffic)
    {
        if (RunwaySpawnCall.RunwayOf(ac) is not { } runway)
        {
            LogSimulatedTowerWait(ac.Callsign, "no departure runway");
            return;
        }

        var takeoff = new TowerTakeoff(ac, runway, IntendedTakeoffOf(ac));
        AirportGroundLayout? layout = ac.Ground.Layout ?? ResolveGroundLayout(ac);
        string? reason = SentAcross(traffic, runway) ?? SimulatedTowerRunwayGuard.ReasonToWait(takeoff, traffic, layout, Scenario!.ElapsedSeconds);
        if (reason is not null)
        {
            LogSimulatedTowerWait(ac.Callsign, reason);
            return;
        }

        _simulatedTowerWaitReasons.Remove(ac.Callsign);
        string note = TakeoffNoteOf(ac, runway, Scenario!);
        ac.Ground.ReleasedForDeparture = false;
        AutoIssueTakeoffClearance(ac, note);
    }

    /// <summary>What the terminal says of a due departure's takeoff clearance: who gives it, or that the pilot goes by himself.</summary>
    private static string TakeoffNoteOf(AircraftState ac, RunwayInfo runway, SimScenarioState scenario)
    {
        if (ac.Ground.ReleasedForDeparture)
        {
            return "[HFR] Released — cleared for takeoff";
        }

        return MayGoByItself(ac, scenario)
            ? "[Auto] Untowered field — VFR departure on its own"
            : $"[Sim tower] Cleared for takeoff, runway {runway.Designator}";
    }

    /// <summary>Logs at Debug that <paramref name="callsign"/> was released in an RPO room, with no automatic takeoff clearance.</summary>
    private void LogReleasedInRpoRoom(string callsign) => _logger.ReleasedInAnRPORoomNo(callsign);

    /// <summary>Per aircraft, the last reason logged for keeping its departure waiting; logging only, never sim state.</summary>
    private readonly Dictionary<string, string> _simulatedTowerWaitReasons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A departure released, or declined lined up, at least <see cref="ReleaseAutoCtoJitterSeconds"/> ago, at its departure runway, with no
    /// clearance taken there or waiting out the pilot's reaction delay: one the controller is lining up waits for the controller's own takeoff
    /// clearance.
    /// </summary>
    private static bool IsDueAfterItsRelease(AircraftState ac, SimScenarioState scenario) =>
        ac.Ground.ReleasedForDeparture
        && IsAtItsDepartureRunway(ac)
        && (scenario.ElapsedSeconds - ReleasedOrDeclinedAtSeconds(ac) >= ReleaseAutoCtoJitterSeconds(ac.Callsign))
        && !RunwayClearance.IsGoingOnFromTheBar(ac)
        && !RunwayClearance.HasPendingEntry(ac);

    /// <summary>
    /// A ground departure with no takeoff clearance, outside the hold-for-release path, transferred by the student at least
    /// <see cref="SimulatedTowerCtoDelaySeconds"/> ago, or one that refused the takeoff clearance it had as long ago
    /// (<see cref="AircraftGroundOps.RefusedTakeoff"/>), at its departure runway, where the tower is simulated. Any other holds.
    /// </summary>
    private static bool IsDueForSimulatedTowerTakeoff(AircraftState ac, SimScenarioState scenario) =>
        ac.IsOnGround
        && !HasTakeoffClearance(ac)
        && !ac.Ground.HeldForRelease
        && !ac.Ground.ReleasedForDeparture
        && (TransferredOrRefusedAtSeconds(ac) is { } stamp)
        && (scenario.ElapsedSeconds >= stamp + SimulatedTowerCtoDelaySeconds(ac.Callsign))
        && IsAtItsDepartureRunway(ac)
        && scenario.PilotContacts.TowerIsSimulatedAt(PilotContactRoster.SurfaceAirportOf(ac));

    /// <summary>
    /// A departure that may go by itself (<see cref="MayGoByItself"/>), at its departure runway, whose pilot refused the takeoff clearance it had
    /// at least <see cref="SimulatedTowerCtoDelaySeconds"/> ago and has no other, taken or waiting out his reaction delay. One told to hold stays.
    /// </summary>
    private static bool IsDueToGoByItself(AircraftState ac, SimScenarioState scenario) =>
        (ac.Ground.RefusedTakeoffAtSeconds is { } refusedAt)
        && (scenario.ElapsedSeconds >= refusedAt + SimulatedTowerCtoDelaySeconds(ac.Callsign))
        && IsAtItsDepartureRunway(ac)
        && !HasTakeoffClearance(ac)
        && !RunwayClearance.HasPendingEntry(ac)
        && !ac.Ground.IsImmobile
        && MayGoByItself(ac, scenario);

    /// <summary>
    /// Flying VFR from a field with no tower, by the room's own config (<see cref="AiPositionResolver.IsTowered"/>) and by all it has loaded
    /// (<see cref="SimScenarioState.ToweredAirports"/>), where the student works none either, and neither held for release nor released, which has
    /// its own clearance: no controller clears it for takeoff.
    /// </summary>
    private static bool MayGoByItself(AircraftState ac, SimScenarioState scenario) =>
        ac.FlightPlan.IsVfr
        && !ac.Ground.HeldForRelease
        && !ac.Ground.ReleasedForDeparture
        && (RunwaySpawnCall.RunwayOf(ac) is { AirportId: { } airport })
        && !scenario.PilotContacts.StudentWorksTowerAt(airport)
        && !scenario.ToweredAirports.IsTowered(airport)
        && !((scenario.ArtccConfig is { } config) && AiPositionResolver.IsTowered(config, airport));

    /// <summary>
    /// A takeoff clearance stored for the taxi, or one given at the bar or lined up that the phase has not acted on yet: a
    /// clearance issued earlier this second (the hold-for-release path's, or the controller's between ticks) satisfies the
    /// current phase's requirement, and the phase moves on only in the physics step.
    /// </summary>
    private static bool HasTakeoffClearance(AircraftState ac) =>
        (ac.Phases?.DepartureClearance is not null) || (ac.Phases?.CurrentPhase?.Requirements.Any(r => r.IsSatisfied) ?? false);

    /// <summary>Logs why a departure waits for its automatic takeoff clearance, once per aircraft each time the reason changes.</summary>
    private void LogSimulatedTowerWait(string callsign, string reason)
    {
        if (_simulatedTowerWaitReasons.TryGetValue(callsign, out string? last) && (last == reason))
        {
            return;
        }

        _simulatedTowerWaitReasons[callsign] = reason;
        _logger.SimTowerWaitsForItsTakeoff(callsign, reason);
    }
}
