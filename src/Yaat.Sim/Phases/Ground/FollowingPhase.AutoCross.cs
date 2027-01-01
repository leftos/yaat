using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Data.Airport.RunwayHoldBars;

namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// Which runways a follow may cross: those of its crossing clearance, and those the room's auto-cross covers, less the ones the
/// controller told it to hold short of.
/// </summary>
public sealed partial class FollowingPhase
{
    /// <summary>
    /// Pre-clears <paramref name="runway"/>, a runway on the follower's route ahead: a <c>CROSS</c> issued while it follows, or
    /// while it holds at a bar of another runway, joins the crossing clearance (<see cref="CrossingClearedRunways"/>) so the
    /// follow does not stop at its bars. A runway the clearance already covers is not added twice. A hold short of it
    /// (<see cref="AircraftGroundOps.RunwayHoldShorts"/>) is the command's to lift, never this one's: auto-cross clears a runway here
    /// too, and only where no hold short stands (<see cref="CommitCoveredCrossing"/>).
    /// </summary>
    public void ClearToCross(RunwayIdentifier runway)
    {
        if (!_crossingClearedRunways.Any(cleared => cleared.Overlaps(runway)))
        {
            _crossingClearedRunways = [.. _crossingClearedRunways, runway];
        }
    }

    /// <summary>
    /// A controller's <c>HS</c> of <paramref name="runway"/> to <paramref name="aircraft"/>, whose follow this is, the most recent
    /// instruction for it: the runway leaves the crossing clearance and is kept on the aircraft
    /// (<see cref="AircraftGroundOps.RunwayHoldShorts"/>), under this follow's lead unless a <c>HOLD</c> has broken the follow off, so the
    /// follow stops at its bars, auto-cross or not, until a new <c>CROSS</c> (<see cref="MustStopAt"/>).
    /// </summary>
    public void HoldShortOfRunway(AircraftState aircraft, RunwayIdentifier runway)
    {
        _crossingClearedRunways = [.. _crossingClearedRunways.Where(cleared => !cleared.Overlaps(runway))];
        _beenOnClearedRunways.RemoveAll(been => been.Overlaps(runway));
        aircraft.Ground.HoldShortOfRunway(runway, _brokenOff ? null : _targetCallsign);
    }

    /// <summary>
    /// Whether any part of <paramref name="aircraft"/>, its nose, centre or tail, is inside the hold line of <paramref name="runway"/>, a
    /// runway of the airport of <paramref name="layout"/>.
    /// </summary>
    internal static bool IsInsideRunway(AircraftState aircraft, AirportGroundLayout layout, RunwayIdentifier runway) =>
        RunwayOccupancy
            .AirportRunways(layout.AirportId)
            .Any(info => info.Id.Overlaps(runway) && IsAnyPartInsideHoldLine(layout, info, NoseOf(aircraft), aircraft.Position, TailOf(aircraft)));

    /// <summary>
    /// Whether auto-cross in <paramref name="mode"/> takes the follow of the aircraft whose ground state is <paramref name="ground"/>
    /// across <paramref name="runway"/> (<see cref="TaxiRouteAutoCross.Covers"/>): the mode covers it and no hold short of it stands
    /// (<see cref="AircraftGroundOps.RunwayHoldShorts"/>).
    /// </summary>
    internal static bool IsCoveredByAutoCross(
        AircraftGroundOps ground,
        RunwayIdentifier runway,
        AutoCrossRunwayMode mode,
        IReadOnlyList<ActiveRunway> activeAtAirport
    ) => !ground.IsToldToHoldShortOf(runway) && TaxiRouteAutoCross.Covers(mode, runway, activeAtAirport);

    /// <summary>
    /// <see cref="IsCoveredByAutoCross(AircraftGroundOps, RunwayIdentifier, AutoCrossRunwayMode, IReadOnlyList{ActiveRunway})"/> for the
    /// aircraft of <paramref name="ctx"/> as the room stands now.
    /// </summary>
    internal static bool IsCoveredByAutoCross(PhaseContext ctx, RunwayIdentifier runway) =>
        (ctx.GroundLayout is { } layout)
        && IsCoveredByAutoCross(ctx.Aircraft.Ground, runway, ctx.AutoCrossRunwayMode, ctx.ActiveRunways.For(layout.AirportId));

    /// <summary>
    /// The runways the follower may cross now: its crossing clearance's, and every other runway of the airport auto-cross covers.
    /// The room beyond a bar is measured past all of them, so a close parallel is not taken for a place to stop.
    /// </summary>
    internal IReadOnlyList<RunwayIdentifier> CrossableRunways(PhaseContext ctx)
    {
        if ((ctx.AutoCrossRunwayMode == AutoCrossRunwayMode.Off) || (ctx.GroundLayout is not { } layout))
        {
            return _crossingClearedRunways;
        }

        return
        [
            .. _crossingClearedRunways,
            .. RunwayOccupancy
                .AirportRunways(layout.AirportId)
                .Where(runway => !IsRunwayCrossingCleared(runway) && IsCoveredByAutoCross(ctx, runway.Id))
                .Select(static runway => runway.Id),
        ];
    }

    /// <summary>
    /// Whether <paramref name="runway"/> is the follower's own departure runway: no crossing of it is auto-cross's to give.
    /// </summary>
    internal static bool IsOwnDepartureRunway(PhaseContext ctx, RunwayIdentifier runway) => OwnDepartureEndAt(ctx, runway) is not null;

    /// <summary>
    /// Whether the follower may cross the runway <paramref name="node"/>'s bar protects: cleared across it, or auto-cross covers it.
    /// </summary>
    private bool MayCross(PhaseContext ctx, GroundNode node) =>
        IsClearedToCross(node) || ((node.RunwayId is { } barRunway) && IsCoveredByAutoCross(ctx, barRunway));

    /// <summary>
    /// Turns auto-cross's cover of a runway into this follow's crossing clearance once the follower's nose is inside the hold line on
    /// the way in: from there it goes on across whatever the mode becomes, and the clearance is spent like a <c>CROSS</c>
    /// (<see cref="ExpireUsedCrossingClearance"/>). Until then the cover is read afresh each tick, so a change of the mode or of the
    /// active runways still stops it at the bar.
    /// </summary>
    private void CommitCoveredCrossing(PhaseContext ctx)
    {
        if ((ctx.AutoCrossRunwayMode == AutoCrossRunwayMode.Off) || (ctx.GroundLayout is not { } layout))
        {
            return;
        }

        foreach (RunwayInfo runway in RunwayOccupancy.AirportRunways(layout.AirportId))
        {
            if (
                !IsRunwayCrossingCleared(runway)
                && !AnyOverlaps(_exitingRunways, runway.Id)
                && IsCoveredByAutoCross(ctx, runway.Id)
                && IsCrossingInto(ctx, layout, runway)
            )
            {
                Log.FollowCommittedAcrossByAutoCross(ctx.Aircraft.Callsign, runway.Id);
                ClearToCross(runway.Id);
            }
        }
    }

    /// <summary>
    /// Whether the follower is headed onto <paramref name="runway"/>, its nose nearer the centreline than its tail, with the nose inside
    /// the hold line or past the line it would stop at. Never the runway it departs from, which it does not cross.
    /// </summary>
    private bool IsCrossingInto(PhaseContext ctx, AirportGroundLayout layout, RunwayInfo runway)
    {
        LatLon nose = NoseOf(ctx.Aircraft);
        return (CentrelineFt(runway, nose) < CentrelineFt(runway, TailOf(ctx.Aircraft)))
            && !IsOwnDepartureRunway(ctx, runway.Id)
            && (IsInsideHoldLine(layout, runway, nose, ctx.Aircraft.Position) || IsReachingStopLine(ctx, layout, runway));
    }

    /// <summary>
    /// Whether the nose is past the stop line of a bar of <paramref name="runway"/> ahead by the end of this tick's travel, by the
    /// measure the stop itself is judged by (<see cref="BarAhead.ToStopFt"/>): the painted line can lie a few feet farther on, and a
    /// mode change between the two would stop the follower dead with its nose over the line.
    /// </summary>
    private bool IsReachingStopLine(PhaseContext ctx, AirportGroundLayout layout, RunwayInfo runway)
    {
        double travelFt = ctx.Aircraft.GroundSpeed * GroundStopBraking.FeetPerSecondPerKt * ctx.DeltaSeconds;
        double halfLengthFt = AircraftLength.ResolveFt(ctx.Aircraft.AircraftType) / 2.0;
        double lookAheadFt = BarLookAheadFt(ctx, halfLengthFt);
        return RunwayBars(layout, runway)
            .Any(node =>
                IsBarAhead(ctx, node, lookAheadFt)
                && (ReachedBarAhead(ctx, node, halfLengthFt) is { } bar)
                && IsClosingOnHoldLine(ctx, bar, lookAheadFt)
                && (bar.ToStopFt <= travelFt)
            );
    }
}

internal static partial class FollowingPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Follow] {Callsign}: nose inside runway {Runway}'s hold line under auto-cross; cleared across")]
    internal static partial void FollowCommittedAcrossByAutoCross(this ILogger logger, string callsign, RunwayIdentifier runway);
}
