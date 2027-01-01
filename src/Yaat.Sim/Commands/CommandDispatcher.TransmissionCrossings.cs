namespace Yaat.Sim.Commands;

/// <summary>Carries the runways a transmission's CROSS commands cleared to the TAXI behind them.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// <see cref="ApplyCross"/>, its result naming the runways it cleared (<see cref="CommandResult.RunwaysClearedToCross"/>). Read
    /// before the CROSS applies: a bare one names no runway, and the bar it stands for is no longer the next one once it is cleared.
    /// </summary>
    private static CommandResult ApplyCrossNamingRunways(
        CrossRunwayCommand cross,
        AircraftState aircraft,
        DispatchContext ctx,
        GroundCommandHandler.TaxiDispatch taxiDispatch
    )
    {
        List<string> cleared = GroundCommandHandler.RunwaysClearedBy(aircraft, cross, ctx.GroundLayout, ctx.ActiveRunways);
        CommandResult result = ApplyCross(cross, aircraft, ctx.GroundLayout, ctx, taxiDispatch);
        if (!result.Success)
        {
            return result;
        }

        bool resolvedBare = (cross is { RunwayIds.Count: 0, HoldShorts.Count: 0 }) && (cleared.Count > 0);
        return result with
        {
            RunwaysClearedToCross = cleared,
            BareCross = resolvedBare ? new ResolvedBareCross(cross, cross with { RunwayIds = cleared }) : null,
        };
    }

    /// <summary>
    /// <paramref name="ctx"/> for what follows an applied command in its transmission: the runways <paramref name="applied"/> cleared
    /// join <see cref="DispatchContext.RunwaysCrossedInTransmission"/>.
    /// </summary>
    private static DispatchContext AfterCrossing(DispatchContext ctx, CommandResult? applied) =>
        applied is { Success: true, RunwaysClearedToCross: { Count: > 0 } cleared }
            ? ctx with
            {
                RunwaysCrossedInTransmission = [.. ctx.RunwaysCrossedInTransmission ?? [], .. cleared],
            }
            : ctx;

    /// <summary>
    /// Hands <paramref name="crossed"/> to the blocks queued behind <paramref name="applied"/> in its transmission. Those blocks were
    /// built before this one applied, when what a bare CROSS in it would clear was not known.
    /// </summary>
    private static void HandCrossingsToLaterBlocks(CommandQueue queue, CommandBlock applied, IReadOnlyList<string>? crossed)
    {
        int index = queue.Blocks.IndexOf(applied);
        if ((index < 0) || (crossed is null))
        {
            return;
        }

        foreach (CommandBlock later in queue.Blocks.Skip(index + 1).Where(b => (b.TransmissionId == applied.TransmissionId) && !b.IsApplied))
        {
            later.RunwaysCrossedInTransmission = crossed;
        }
    }

    /// <summary><paramref name="ctx"/> with what <paramref name="block"/> was queued with, for a block rebuilt from part of it.</summary>
    private static DispatchContext AsQueuedWith(CommandBlock block, DispatchContext ctx) =>
        ctx with
        {
            TransmissionId = block.TransmissionId,
            GivenInTransmission = block.GivenInTransmission,
            CrossingsClearedInTransmission = block.CrossingsClearedInTransmission,
            CrossFeedsFollowingClearance = block.CrossFeedsFollowingClearance,
            RunwaysCrossedInTransmission = block.RunwaysCrossedInTransmission,
            GivenBeforeHold = block.GivenBeforeHold,
            FacilityHint = block.FacilityHint,
        };

    /// <summary>
    /// <paramref name="dispatch"/> for a TAXI, TAXIAUTO or RTAXI, with the crossings given ahead of it in its transmission. A takeoff or
    /// line-up clearance's implicit taxi gets none here: it carries its own (<see cref="DispatchContext.CrossingsClearedInTransmission"/>).
    /// </summary>
    private static GroundCommandHandler.TaxiDispatch WithCrossingsGivenAhead(
        GroundCommandHandler.TaxiDispatch dispatch,
        AircraftState aircraft,
        DispatchContext ctx
    )
    {
        IReadOnlyList<string> crossed = ctx.RunwaysCrossedInTransmission ?? [];
        return dispatch with { RunwaysCrossed = crossed, CrossGivenWithTaxi = GroundCommandHandler.IsHeldRunwayAmong(aircraft, crossed) };
    }
}
