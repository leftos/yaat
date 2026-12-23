using Yaat.Sim.Commands;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Watchdog for the radar roles: a handoff to or from this position still pending <see cref="GraceSeconds"/> beyond the
/// moment auto-accept would have taken it. A handoff with the student at either end
/// (<see cref="TrackEngine.IsStudentWorkedPosition"/>) waits the room's auto-accept delay plus <see cref="GraceSeconds"/>;
/// a handoff between two non-student positions waits <see cref="SimScenarioState.MinimumAutoAcceptSeconds"/> plus
/// <see cref="GraceSeconds"/>, whatever the room's delay. Cab positions do not track, so the rule is a no-op for them.
/// A handoff auto-accept withholds (<see cref="TrackEngine.IsAutoAcceptWithheld"/>: below ERAM coverage or a QT coast
/// track) is pending by design and opens no anomaly however long it waits, unless its receiving position is one the rule
/// treats as accepted by hand: a CRC-attended position (directly or through consolidation,
/// <see cref="TrackEngine.IsHandoffPeerControlledByCrc"/>) or the scenario's student position, in any room. That handoff
/// waits on a human, so it opens the anomaly past the same horizon. Two kinds of handoff never open one, whoever receives
/// them: an aircraft on the ground, which a radar controller takes only once it is airborne and tagged, and a track owned
/// from the live feed (<see cref="AircraftTrack.OwnerFromLiveFeed"/>), whose handoff completes when the feed says so, not
/// on the room's clock.
/// </summary>
public sealed class HandoffUnacceptedRule : IDecisionRule
{
    public const double GraceSeconds = 60.0;

    public string Name => "handoff-unaccepted";

    public void Evaluate(AiRuleScope scope)
    {
        if (scope.Position.Role is not (ControlRole.Approach or ControlRole.Center))
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in scope.Tick.Snapshot)
        {
            if (OverdueSeconds(aircraft, scope) is not { } pending)
            {
                continue;
            }

            AircraftTrack track = aircraft.Track;
            seen.Add(aircraft.Callsign);
            scope.Tick.Anomalies.Open(
                AiAnomalyKind.HandoffUnaccepted,
                scope.Position.PositionId,
                aircraft.Callsign,
                scope.Now,
                $"handoff {track.Owner?.Callsign} → {track.HandoffPeer?.Callsign} pending for {pending:F0}s"
            );
        }

        scope.CloseVanished(AiAnomalyKind.HandoffUnaccepted, seen);
    }

    /// <summary>
    /// How long <paramref name="aircraft"/>'s handoff has been pending when it involves this position and has passed its
    /// horizon; null when the rule skips it or it is still within the horizon.
    /// </summary>
    private static double? OverdueSeconds(AircraftState aircraft, AiRuleScope scope)
    {
        AircraftTrack track = aircraft.Track;
        if (!Involves(track, scope.Position.Identity) || !AwaitsAccept(aircraft) || track.HandoffInitiatedAt is not { } initiatedAt)
        {
            return null;
        }

        if (TrackEngine.IsAutoAcceptWithheld(aircraft, scope.Tick.NavDb) && !IsPeerWorkedByHuman(track, scope.Tick))
        {
            return null;
        }

        double pending = scope.Now - initiatedAt;
        return pending > HorizonSeconds(track, scope.Tick) ? pending : null;
    }

    /// <summary>Whether <paramref name="identity"/> owns the track or receives its handoff.</summary>
    private static bool Involves(AircraftTrack track, TrackOwner identity) =>
        (track.Owner is { } owner && owner.MatchesPosition(identity)) || (track.HandoffPeer is { } peer && peer.MatchesPosition(identity));

    /// <summary>Whether the handoff is one the room's clock times: pending, unaccepted, not from the live feed, and airborne.</summary>
    private static bool AwaitsAccept(AircraftState aircraft) =>
        aircraft.Track.OnHandoff && !aircraft.Track.HandoffAccepted && !aircraft.Track.OwnerFromLiveFeed && !aircraft.IsOnGround;

    /// <summary>
    /// The pending time past which the handoff opens the anomaly: the room's auto-accept delay plus grace when the student
    /// works either end, the minimum auto-accept delay plus grace otherwise.
    /// </summary>
    private static double HorizonSeconds(AircraftTrack track, AiTickContext tick)
    {
        bool student =
            TrackEngine.IsStudentWorkedPosition(track.Owner, tick.Scenario, tick.Attendance, tick.ConsolidationState)
            || TrackEngine.IsStudentWorkedPosition(track.HandoffPeer, tick.Scenario, tick.Attendance, tick.ConsolidationState);
        return (student ? tick.AutoAcceptDelaySeconds : SimScenarioState.MinimumAutoAcceptSeconds) + GraceSeconds;
    }

    /// <summary>Whether the rule treats the handoff's receiving position as one a human accepts by hand: CRC-attended, or the student's.</summary>
    private static bool IsPeerWorkedByHuman(AircraftTrack track, AiTickContext tick) =>
        track.HandoffPeer is { } peer
        && (
            TrackEngine.IsHandoffPeerControlledByCrc(peer, tick.Scenario, tick.Attendance, tick.ConsolidationState)
            || (tick.Scenario.StudentPosition is { } student && peer.MatchesPosition(student))
        );
}
