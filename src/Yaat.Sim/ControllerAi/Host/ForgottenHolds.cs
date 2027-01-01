using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The aircraft that stand at a hold short of a stretch that is no longer borrowed, where Ground does not know the hold as its own
/// (<see cref="StretchRows.IsGroundsOwn"/>): it gave it before a rewind, or an instructor gave it. Ground never releases one of these. It
/// tells the room once that the aircraft still stands there. Nothing is said of one a person holds (<see cref="StretchRows.IsFreeToGo"/>),
/// since a RES would end that hold too.
/// </summary>
internal static class ForgottenHolds
{
    /// <summary>How long the aircraft stands there before it is reported: as long as a request goes without an answer.</summary>
    public const double ReportedAfterSeconds = RunwayCrossingRule.CoordinationTimeoutSeconds;

    /// <summary>
    /// Reports each that has stood long enough, once the stretch is clear, on its terminal and as a
    /// <see cref="AiAnomalyKind.ForgottenHold"/>, and closes the episode of each that has moved on, is gone or was forgotten. The
    /// time runs from when the aircraft stopped, which the phase knows, so a rewind does not start it again; from when it was free to go,
    /// for one held there.
    /// </summary>
    /// <param name="scope">The tick, as the Ground position sees it.</param>
    public static void Report(AiRuleScope scope)
    {
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            NoteHeld(scope, aircraft);
            StretchEntry? entry = Of(scope, aircraft);
            int? reported = scope.Memos.GetValueOrDefault(aircraft.Callsign)?.ReportedHoldNode;
            if ((reported is not null) && (entry?.HoldNode != reported))
            {
                scope.MemoFor(aircraft).ReportedHoldNode = null;
                scope.Tick.Anomalies.Close(AiAnomalyKind.ForgottenHold, scope.Position.PositionId, aircraft.Callsign, scope.Now);
                reported = null;
            }

            if ((reported is null) && (entry is not null) && HasBeenFreeLongEnough(scope, aircraft) && IsClear(scope, aircraft, entry))
            {
                Say(scope, aircraft, entry);
            }
        }

        scope.CloseVanished(AiAnomalyKind.ForgottenHold, ReportedIn(scope).Select(aircraft => aircraft.Callsign).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>The aircraft reported and still there, whose episode stays open.</summary>
    private static IEnumerable<AircraftState> ReportedIn(AiRuleScope scope) =>
        scope.Jurisdiction.Where(aircraft => scope.Memos.GetValueOrDefault(aircraft.Callsign)?.ReportedHoldNode is not null);

    private static void NoteHeld(AiRuleScope scope, AircraftState aircraft)
    {
        if ((aircraft.Phases?.CurrentPhase is HoldingShortPhase) && !StretchRows.IsFreeToGo(aircraft))
        {
            scope.MemoFor(aircraft).HeldAtBarAtSeconds = scope.Now;
        }
    }

    private static bool HasBeenFreeLongEnough(AiRuleScope scope, AircraftState aircraft) =>
        (scope.Memos.GetValueOrDefault(aircraft.Callsign)?.HeldAtBarAtSeconds is not { } heldAt) || ((scope.Now - heldAt) >= ReportedAfterSeconds);

    /// <summary>The hold the aircraft has stood at long enough, when it is such a one.</summary>
    private static StretchEntry? Of(AiRuleScope scope, AircraftState aircraft) =>
        (
            (aircraft.Phases?.CurrentPhase is HoldingShortPhase { ElapsedSeconds: >= ReportedAfterSeconds })
            && (scope.Tick.LayoutFor(aircraft) is { } layout)
            && (StretchRows.NextHold(aircraft, layout) is { } next)
            && !StretchRows.IsBorrowed(scope, layout, next.Entry.Stretch)
            && !StretchRows.IsGroundsOwn(scope, aircraft, next.Entry.HoldNode)
        )
            ? next.Entry
            : null;

    /// <summary>A departure still on its way keeps the stretch closed after its runway has stopped departing.</summary>
    private static bool IsClear(AiRuleScope scope, AircraftState aircraft, StretchEntry entry)
    {
        AirportGroundLayout layout =
            scope.Tick.LayoutFor(aircraft) ?? throw new InvalidOperationException($"{aircraft.Callsign} holds short on no ground layout");
        return new TickStretchChecks(scope.Tick).CheckOf(NavigationDatabase.NormalizeAirport(layout.AirportId), entry.Stretch.Name).IsSafe;
    }

    private static void Say(AiRuleScope scope, AircraftState aircraft, StretchEntry entry)
    {
        string line = CoordinationWords.StillHolds(aircraft.Callsign, entry);
        scope.MemoFor(aircraft).ReportedHoldNode = entry.HoldNode;
        aircraft.PendingWarnings.Add(line);
        scope.Tick.Anomalies.Open(AiAnomalyKind.ForgottenHold, scope.Position.PositionId, aircraft.Callsign, scope.Now, line);
    }
}
