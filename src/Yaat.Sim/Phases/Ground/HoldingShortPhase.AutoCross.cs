using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases.Ground;

/// <summary>The release of a held <c>FOLLOWG</c> follower by the room's auto-cross, read live at the bar.</summary>
public sealed partial class HoldingShortPhase
{
    // Set once auto-cross found no way across from this bar, so it is said once while the search goes on each second. Snapshotted.
    private bool _saidNoWayAcross;

    // Set by an HS of this bar's runway given while the aircraft is held here. Snapshotted.
    private bool _toldToHoldShort;

    /// <summary>
    /// Whether the controller told the aircraft, held here, to hold short of this runway and has not cleared it across since: no RES
    /// releases the hold then, only a CROSS.
    /// </summary>
    internal bool IsToldToHoldShort => _toldToHoldShort && !IsCrossingCleared;

    /// <summary>
    /// Whether auto-cross takes the follower held here across this tick: the mode covers its bar (<see cref="IsCovered"/>), its
    /// lead is ahead of it (<see cref="HoldsForFollowLead"/>) and there is a way across, which goes in front of the follow as a
    /// <c>CROSS</c> puts it. While it waits for its lead the bar counts as cleared by auto-cross, and is not once the mode no
    /// longer covers it or the controller gives an <c>HS</c> of the runway.
    /// </summary>
    private bool CrossesByAutoCross(PhaseContext ctx)
    {
        if (FollowRightBehind(ctx.Aircraft.Phases) is null)
        {
            return false;
        }

        if (!IsCovered(ctx))
        {
            WithdrawAutoCross();
            return false;
        }

        MarkClearedByAutoCross();
        if (HoldsForFollowLead(ctx) || (_saidNoWayAcross && !IsFirstTickOfASecond(ctx)))
        {
            return false;
        }

        return ReleaseAcross(ctx);
    }

    /// <summary>Marks the bar as one auto-cross clears, so no reader takes the hold for one waiting on a crossing clearance.</summary>
    internal void MarkClearedByAutoCross()
    {
        _holdShort.IsCleared = true;
        _holdShort.ClearedByAutoCross = true;
    }

    /// <summary>The bar is no longer auto-cross's to clear: the hold waits for a crossing clearance, not for the lead.</summary>
    private void WithdrawAutoCross()
    {
        _waitingForLead = false;
        _saidWaitForLead = false;
        if (_holdShort.ClearedByAutoCross)
        {
            _holdShort.IsCleared = false;
            _holdShort.ClearedByAutoCross = false;
        }
    }

    /// <summary>Whether a crossing clearance has released this hold; auto-cross taking it across once its lead is ahead is none yet.</summary>
    internal bool IsCrossingCleared =>
        Requirements.Any(static requirement => (requirement.Type == ClearanceType.RunwayCrossing) && requirement.IsSatisfied);

    /// <summary>Whether the aircraft, its bar cleared, still stays in this hold: under a HOLD, or for its follow's lead to get ahead.</summary>
    private bool StaysCleared(PhaseContext ctx) => WaitsUnderHold(ctx.Aircraft) || HoldsForFollowLead(ctx);

    /// <summary>
    /// Whether a <c>HOLD</c> keeps the aircraft, its bar cleared, in this hold: the crossing starts only once a RES or a newer CROSS has
    /// released the HOLD, so until then it has not begun and can still be taken back. A line-up or takeoff clearance is not kept: no
    /// RES would follow it. Any wait for a follow's lead is over, the HOLD having ended the follow.
    /// </summary>
    private bool WaitsUnderHold(AircraftState aircraft)
    {
        bool linesUp = aircraft.Phases is { } phases && (phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 1) is LineUpPhase);
        if (linesUp || (aircraft.Ground.Hold is not { Kind: HoldKind.HoldPosition }))
        {
            return false;
        }

        _waitingForLead = false;
        _saidWaitForLead = false;
        return true;
    }

    /// <summary>
    /// The controller takes back the crossing this hold has not used yet: it waits for a new crossing clearance, its bar uncleared.
    /// </summary>
    internal void WithdrawCrossing()
    {
        WithdrawAutoCross();
        _holdShort.IsCleared = false;
        foreach (ClearanceRequirement crossing in Requirements.Where(static requirement => requirement.Type == ClearanceType.RunwayCrossing))
        {
            crossing.IsSatisfied = false;
        }
    }

    /// <summary>
    /// The controller tells the aircraft, held here with its crossing not begun, to hold short of this runway: the crossing is taken back
    /// (<see cref="WithdrawCrossing"/>), and the bar is the controller's own, which auto-cross never releases.
    /// </summary>
    internal void HoldShortHere()
    {
        WithdrawCrossing();
        if (_holdShort is { Reason: HoldShortReason.RunwayCrossing, EndsNoDestinationRoute: false })
        {
            _holdShort.Reason = HoldShortReason.ExplicitHoldShort;
        }

        _toldToHoldShort = true;
    }

    private bool ReleaseAcross(PhaseContext ctx)
    {
        string target = _holdShort.TargetName ?? "";
        CommandResult onward = GroundCommandHandler.PrepareOnwardAfterCrossingRelease(
            ctx.Aircraft,
            this,
            [target],
            ctx.GroundLayout,
            ctx.ActiveRunways
        );
        if (!onward.Success)
        {
            if (!_saidNoWayAcross)
            {
                Log.HoldShortAutoCrossNotReleased(ctx.Aircraft.Callsign, target, onward.Message);
            }

            _saidNoWayAcross = true;
            return false;
        }

        // A HOLD given at the bar before the FOLLOWG would keep the crossing at rest on the runway's edge, as it would after a CROSS.
        GroundCommandHandler.ReleaseHoldPosition(ctx.Aircraft);
        SatisfyClearance(ClearanceType.RunwayCrossing);
        return true;
    }

    private bool IsCovered(PhaseContext ctx) => (CrossingBarRunway(_holdShort) is { } runway) && FollowingPhase.IsCoveredByAutoCross(ctx, runway);

    /// <summary>
    /// The runway whose crossing <paramref name="bar"/> waits for, the only kind of bar auto-cross releases a follower from; null for
    /// the controller's own hold short, the departure bar, and the end of a route cut short of a taxiway. The bar an arrival pulled
    /// up to and the one a route with no destination ends at are crossings: the <c>FOLLOWG</c> is the clearance they wait for.
    /// </summary>
    internal static RunwayIdentifier? CrossingBarRunway(HoldShortPoint bar) =>
        bar.Reason switch
        {
            HoldShortReason.RunwayCrossing => bar.TargetName is { Length: > 0 } target ? RunwayIdentifier.Parse(target) : null,
            HoldShortReason.ExplicitHoldShort => null,
            HoldShortReason.DestinationRunway => null,
            HoldShortReason.RouteIncomplete => null,
            _ => throw new InvalidOperationException($"Unhandled hold-short reason {bar.Reason}"),
        };

    /// <summary>The follow the hold hands over to as it completes, with no crossing prepared in front of it yet; null with none.</summary>
    private static FollowingPhase? FollowRightBehind(PhaseList? phases) =>
        phases?.Phases.ElementAtOrDefault(phases.CurrentIndex + 1) as FollowingPhase;
}
