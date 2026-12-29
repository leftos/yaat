using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Commands;

/// <summary>
/// What a TAXI or TAXIAUTO off a stand normally left by a push does and answers about the turn off it. The taxi is never refused:
/// when an aircraft parked at its stand blocks the turn, the aircraft waits on its stand until it can turn
/// (<see cref="TaxiingPhase.WaitsOnStand"/>), and the answer names the blocker.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>What the answer to a TAXI says of the turn off the stand.</summary>
    /// <param name="Note">The RPO note on the response line, or null when there is none or no one reads the line.</param>
    /// <param name="PilotRemark">What the pilot adds at the end of the readback when the turn is blocked, or null.</param>
    private readonly record struct StandTurn(string? Note, PilotSpeechText? PilotRemark);

    /// <summary>A stand normally left by a push that a TAXI leaves, as it stood before the TAXI cleared the phases.</summary>
    /// <param name="Stand">The stand.</param>
    /// <param name="WaitedFor">
    /// The aircraft a wait on the stand was for when the TAXI came (<see cref="TaxiingPhase.StandWaitFor"/>), or null.
    /// </param>
    /// <param name="OwesAfterPushCall">
    /// Whether the crew owed the after-push call from the stand (<see cref="AtParkingPhase.OwesAfterPushCall"/>): clearing the phases
    /// drops it, and a taxi that waits on the stand has not left, so it is owed again.
    /// </param>
    private sealed record StandLeft(string Stand, string? WaitedFor, bool OwesAfterPushCall);

    /// <summary>
    /// The stand a TAXI / TAXIAUTO leaves when its departure is <see cref="StandDeparture.PushBack"/>
    /// (<see cref="ParkedStandDeparture"/>). Null for a piston or helicopter, and on a taxi-out, either or unnamed stand. Read before
    /// the phases are cleared, while the aircraft is still on its stand.
    /// </summary>
    private static StandLeft? PushBackStandTaxiedFrom(AircraftState aircraft, AirportGroundLayout? groundLayout, AircraftCategory category)
    {
        bool pushBack =
            (category is AircraftCategory.Jet or AircraftCategory.Turboprop)
            && (ParkedStandDeparture.Of(aircraft, groundLayout) == StandDeparture.PushBack);
        if (!pushBack || (aircraft.Ground.ParkingSpot is not { } stand))
        {
            return null;
        }

        string? waitedFor = (aircraft.Phases?.CurrentPhase as TaxiingPhase)?.StandWaitFor;
        return new StandLeft(stand, waitedFor, AtParkingPhase.OwesAfterPushCall(aircraft.Ground));
    }

    /// <summary>
    /// Judges the turn off the stand <paramref name="left"/> (<see cref="PushBackStandTaxiedFrom"/>) with the conflict detector's own
    /// judgement (<see cref="GroundConflictDetector.FindStandTurnBlocker"/>), makes the aircraft wait on the stand when an aircraft
    /// blocks it, and answers for it; an empty answer when no such stand is left. A taxi given while the aircraft already waits there
    /// keeps the wait under the test each pass keeps it by. Read once the taxi has started, so the turn judged is the one the
    /// navigator flies. A scripted taxi waits like any other, with no note.
    /// </summary>
    private static StandTurn JudgeStandTurn(AircraftState aircraft, StandLeft? left, TaxiCoreOptions options)
    {
        if ((left is null) || (aircraft.Phases?.CurrentPhase is not TaxiingPhase taxi))
        {
            return default;
        }

        if (GroundConflictDetector.FindStandTurnBlocker(aircraft, options.ListAircraft?.Invoke() ?? [], left.WaitedFor) is not { } block)
        {
            return new StandTurn(options.IsScenarioScripted ? null : $"({left.Stand} normally needs a push first)", null);
        }

        taxi.StartStandWait(aircraft, left.Stand, block.WaitFor);
        if (left.OwesAfterPushCall)
        {
            aircraft.Ground.InitialCallup = InitialCallupPlan.AfterPush;
        }

        AircraftState blocker = block.Blocker;
        return new StandTurn(
            options.IsScenarioScripted ? null : BlockedTurnNote(aircraft, left.Stand, blocker, options.ResultReachesController),
            options.IsTaxiAuto ? null : BlockedTurnRemark(blocker)
        );
    }

    /// <summary>
    /// The stand <paramref name="blocker"/> is on, while it is still on it (<see cref="StandPresence.IsStillOnStand"/>) or is a parked
    /// aircraft there to everyone else (<see cref="StandPresence.IsParkedOnStandForOthers"/>, a push that has not moved it); else null.
    /// </summary>
    private static string? StandOfBlocker(AircraftState blocker) =>
        (StandPresence.IsStillOnStand(blocker) || StandPresence.IsParkedOnStandForOthers(blocker)) ? blocker.Ground.ParkingSpot : null;

    /// <summary>
    /// The RPO note for a taxi whose turn off <paramref name="stand"/> is blocked:
    /// <c>(29 needs a push first: the turn is blocked by SWA1905 at 27)</c>, without "at 27" once the blocker has left its stand. A
    /// response that reaches no controller carries none: the note goes to <see cref="AircraftState.PendingWarnings"/>, without the
    /// parentheses, and null is returned.
    /// </summary>
    private static string? BlockedTurnNote(AircraftState aircraft, string stand, AircraftState blocker, bool resultReachesController)
    {
        string at = StandOfBlocker(blocker) is { } blockerStand ? $" at {blockerStand}" : "";
        string note = $"{stand} needs a push first: the turn is blocked by {blocker.Callsign}{at}";
        if (resultReachesController)
        {
            return $"({note})";
        }

        aircraft.PendingWarnings.Add(note);
        return null;
    }

    /// <summary>
    /// What the pilot says last when <paramref name="blocker"/> blocks the turn: "we're blocked by the aircraft at gate 27, we'll
    /// wait", the stand named as the pilot's own calls name one. Null when the blocker's stand has no name or it has left it.
    /// </summary>
    private static PilotSpeechText? BlockedTurnRemark(AircraftState blocker)
    {
        if (StandOfBlocker(blocker) is not { Length: > 0 } stand)
        {
            return null;
        }

        (string place, string placeSpoken) = PilotResponder.DescribeReadyToTaxiLocation(ReadyToTaxiLocation.Stand(stand));
        return new PilotSpeechText($"we're blocked by the aircraft {place}, we'll wait", $"we're blocked by the aircraft {placeSpoken}, we'll wait");
    }

    /// <summary>
    /// The refusal of a <c>RES</c> while the aircraft waits on its stand under no <c>HOLD</c> or <c>GIVEWAY</c> it could release and an
    /// aircraft blocks its turn now (<see cref="StandWaitBlocker"/>): "Unable, waiting for SWA1905 at 27". Null otherwise: with nothing
    /// in the turn the RES is the ordinary one, and the next detector pass ends the wait. A push waiting on its stand for an aircraft in
    /// its path (<see cref="PushWaitedFor"/>) is refused the same way: <c>BREAK</c> or <c>PUSHF</c> starts it, and a new <c>PUSH</c> of
    /// any form but a facing alone re-plans it from the stand round every parked aircraft (a facing alone amends it).
    /// </summary>
    internal static CommandResult? ResumeRefusedWhileWaitingOnStand(AircraftState aircraft, Func<IReadOnlyList<AircraftState>>? listAircraft)
    {
        if (PushWaitedFor(aircraft) is { } pushWaitsFor)
        {
            return new CommandResult(false, WaitingOnStandMessage(pushWaitsFor, listAircraft?.Invoke() ?? []));
        }

        if ((aircraft.Phases?.CurrentPhase is not TaxiingPhase { WaitsOnStand: true } taxi) || aircraft.Ground.IsImmobile)
        {
            return null;
        }

        IReadOnlyList<AircraftState> others = listAircraft?.Invoke() ?? [];
        return (StandWaitBlocker(aircraft, taxi, others) is { } waitFor) ? new CommandResult(false, WaitingOnStandMessage(waitFor, others)) : null;
    }

    /// <summary>
    /// The aircraft a push waiting on its stand (<see cref="StandPresence.PushWaitsOnStand"/>) under no <c>HOLD</c> or <c>GIVEWAY</c>
    /// waits for, the first of <see cref="AircraftGroundOps.TowWaitsFor"/> in ordinal order; null when it waits for none or is held,
    /// where the <c>RES</c> releases the hold.
    /// </summary>
    private static string? PushWaitedFor(AircraftState aircraft) =>
        (StandPresence.PushWaitsOnStandForAircraft(aircraft) && !aircraft.Ground.IsImmobile)
            ? aircraft.Ground.TowWaitsFor.Order(StringComparer.Ordinal).First()
            : null;

    /// <summary>
    /// The refusal of a <c>BREAK</c> while a <c>HOLD</c> or <c>GIVEWAY</c> keeps the aircraft waiting on its stand: the BREAK is spent
    /// on the hold and arms nothing. "Unable, waiting for SWA1905 at 27" as a refused <c>RES</c> names it while an aircraft blocks the
    /// turn (<see cref="StandWaitBlocker"/>), else "Unable, holding; RES to taxi": the aircraft waits only for the hold's release.
    /// Null otherwise.
    /// </summary>
    internal static CommandResult? BreakRefusedWhileHeldOnStand(AircraftState aircraft, Func<IReadOnlyList<AircraftState>>? listAircraft)
    {
        if ((aircraft.Phases?.CurrentPhase is not TaxiingPhase { WaitsOnStand: true } taxi) || !aircraft.Ground.IsImmobile)
        {
            return null;
        }

        IReadOnlyList<AircraftState> others = listAircraft?.Invoke() ?? [];
        string message =
            (StandWaitBlocker(aircraft, taxi, others) is { } waitFor) ? WaitingOnStandMessage(waitFor, others) : "Unable, holding; RES to taxi";
        return new CommandResult(false, message);
    }

    /// <summary>
    /// The aircraft <paramref name="aircraft"/> waits for on its stand, its turn judged now
    /// (<see cref="GroundConflictDetector.FindStandTurnBlocker"/>); null when nothing blocks it. Restored before its taxi has built the
    /// turn again, the wait as last judged stands: the aircraft the last pass named, else the one the wait is for.
    /// </summary>
    private static string? StandWaitBlocker(AircraftState aircraft, TaxiingPhase taxi, IReadOnlyList<AircraftState> others)
    {
        if (!taxi.Navigator.HasPrimitive)
        {
            return aircraft.Ground.AutoYieldTarget ?? taxi.StandWaitFor ?? "traffic";
        }

        return GroundConflictDetector.FindStandTurnBlocker(aircraft, others, taxi.StandWaitFor)?.WaitFor;
    }

    /// <summary>
    /// Spends a <c>BREAK</c> on a <c>HOLD</c> or <c>GIVEWAY</c> just given to an aircraft waiting on its stand: the hold keeps it
    /// waiting, and its release leaves the wait on.
    /// </summary>
    internal static void SpendBreakOnStandHold(AircraftState aircraft)
    {
        if (StandPresence.WaitsOnStand(aircraft))
        {
            aircraft.Ground.ConflictBreakRemainingSeconds = 0;
        }
    }

    /// <summary>
    /// "Unable, waiting for SWA1905 at 27": the aircraft the wait is for, <paramref name="waitFor"/>, the stand named while that
    /// aircraft, found in <paramref name="others"/>, is still on it.
    /// </summary>
    private static string WaitingOnStandMessage(string waitFor, IReadOnlyList<AircraftState> others)
    {
        AircraftState? named = others.FirstOrDefault(other => string.Equals(other.Callsign, waitFor, StringComparison.OrdinalIgnoreCase));
        string at = ((named is not null) && (StandOfBlocker(named) is { } stand)) ? $" at {stand}" : "";
        return $"Unable, waiting for {waitFor}{at}";
    }

    /// <summary>
    /// Drops the taxi an aircraft waiting on its stand was cleared for, once a push has replaced it, and a GIVEWAY with it: the
    /// give-way was for the taxi. A HOLD POSITION is released by the push itself (<see cref="InstallTugMove"/>), as on any new
    /// movement clearance; a GIVEWAY on an aircraft not waiting to taxi survives the push.
    /// </summary>
    private static void DropWaitingTaxi(AircraftState aircraft)
    {
        EndRouteExpedite(aircraft);
        aircraft.Ground.AssignedTaxiRoute = null;
        aircraft.Ground.CommandedTaxiSpeedKts = null;
        if (aircraft.Ground.Hold is { Kind: HoldKind.GiveWay })
        {
            aircraft.Ground.Hold = null;
        }
    }
}
