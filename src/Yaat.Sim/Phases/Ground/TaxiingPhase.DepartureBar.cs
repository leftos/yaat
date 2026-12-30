using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases.Ground;

/// <summary>The departure bar: the stored clearance taken up there, or refused, and what follows the hold.</summary>
public sealed partial class TaxiingPhase
{
    /// <summary>
    /// Once the departure bar comes within the taxi-rate stopping distance, and as long as the aircraft can still stop there
    /// (<see cref="IsHoldShortUnmakeable"/>), the pilot refuses its stored takeoff clearance for one in the way on the runway
    /// (<see cref="DepartureBarRefusal"/>), and the taxi brakes for the bar as for any that holds it. Not while held: it is not going.
    /// </summary>
    private void RefuseTakeoffNearTheBar(PhaseContext ctx, TaxiRoute route)
    {
        AircraftState aircraft = ctx.Aircraft;
        if (
            aircraft.Ground.IsImmobile
            || !DepartureBarRefusal.IsClearedOnTheWay(aircraft)
            || (ctx.GroundLayout is not { } layout)
            || (DepartureClearanceHandler.DepartureHoldShort(route) is not { } bar)
        )
        {
            return;
        }

        bool near =
            PaintAwareDistanceToHoldShortFt(layout, route, aircraft, bar)
            <= CrossingRunwayPhase.StopCapActivationFt(aircraft.IndicatedAirspeed, ctx.Category);
        if (near && !IsHoldShortUnmakeable(layout, route, aircraft, bar, ctx.DeltaSeconds) && DepartureBarRefusal.RefusesOnTheWay(ctx, route, bar))
        {
            NotifyHoldShortsChanged();
        }
    }

    /// <summary>
    /// What follows the hold the aircraft stands in at <paramref name="bar"/> when nothing but the taxi route does: nothing at its departure bar,
    /// else the way on, from the stop short of the bar's node or from the node.
    /// </summary>
    internal static List<Phase> PhasesBehindTheHold(PhaseContext ctx, HoldShortPoint bar)
    {
        if ((bar.Reason == HoldShortReason.DestinationRunway) || (ctx.Aircraft.Ground.AssignedTaxiRoute is not { } route))
        {
            return [new HoldingInPositionPhase()];
        }

        bool stopsShortOfTheNode = route.SegmentIndexAhead(bar.NodeId) != int.MaxValue;
        return stopsShortOfTheNode ? [new TaxiingPhase()] : BuildResumePhases(ctx, route, bar, advancePastCurrentSegment: false);
    }

    internal static void ApplyDepartureClearanceIfPending(PhaseContext ctx)
    {
        PhaseList? phases = ctx.Aircraft.Phases;
        DepartureClearanceInfo? dep = phases?.DepartureClearance;
        if (dep is null || phases is null)
        {
            return;
        }

        // Hold-for-release: a held departure must not consume a takeoff clearance issued before its
        // airport was armed — it holds short of the runway until released (REL clears the flag).
        if (!ctx.Aircraft.Ground.HeldForRelease && !DepartureBarRefusal.RefusesWhereItIsUsed(ctx))
        {
            InsertDeparturePhases(ctx, phases, dep);
        }
    }

    /// <summary>
    /// Puts the departure phases of the stored clearance <paramref name="dep"/> behind the current phase; the clearance is used up.
    /// </summary>
    private static void InsertDeparturePhases(PhaseContext ctx, PhaseList phases, DepartureClearanceInfo dep)
    {
        Commands.DepartureClearanceHandler.RememberDestinationBarIntersection(ctx.Aircraft, ctx.Aircraft.Ground.CurrentTaxiway);
        var lineup = new LineUpPhase();
        bool isHeli = ctx.Category == AircraftCategory.Helicopter;
        Phase takeoffPhase = isHeli ? new HelicopterTakeoffPhase() : new TakeoffPhase();

        // Rolling takeoff: if CTO is already in hand when the taxi phase
        // consumes the stored clearance, omit LinedUpAndWaitingPhase. See
        // DepartureClearanceHandler.InsertTowerPhasesAfterCurrent for the
        // holding-short insertion site that mirrors this branch.
        //
        // Super and Heavy aircraft are prohibited from rolling takeoffs per
        // 7110.65 §3-9-5.3. Fall back to the traditional stop-then-go
        // sequence with a pre-satisfied LUAW for those categories.
        bool rolling = dep.Type == ClearanceType.ClearedForTakeoff && LineUpPhase.IsAircraftEligibleForRollingTakeoff(ctx.Aircraft.AircraftType);
        bool isCircuit = Commands.DepartureClearanceHandler.IsCircuitDeparture(dep.Departure);
        LinedUpAndWaitingPhase? luawPhase = rolling ? null : new LinedUpAndWaitingPhase();

        if (isCircuit)
        {
            if (rolling)
            {
                phases.InsertAfterCurrent([lineup, takeoffPhase]);
            }
            else
            {
                phases.InsertAfterCurrent([lineup, luawPhase!, takeoffPhase]);
            }
        }
        else
        {
            var climb = new InitialClimbPhase
            {
                Departure = dep.Departure,
                AssignedAltitude = dep.AssignedAltitude,
                DepartureRoute = dep.DepartureRoute ?? [],
                DepartureProcedureLegs = dep.DepartureProcedureLegs,
                DepartureSidId = dep.DepartureSidId,
                SidDepartureHeadingMagnetic = dep.SidDepartureHeadingMagnetic,
                RvSidDeferHeadingUntilMinAlt = dep.RvSidDeferHeadingUntilMinAlt,
                RvSidHoldRunwayHeading = dep.RvSidHoldRunwayHeading,
                IsVfr = ctx.Aircraft.FlightPlan.IsVfr,
                CruiseAltitude = ctx.Aircraft.FiledCruiseAltitudeFt ?? 0,
            };
            if (rolling)
            {
                phases.InsertAfterCurrent([lineup, takeoffPhase, climb]);
            }
            else
            {
                phases.InsertAfterCurrent([lineup, luawPhase!, takeoffPhase, climb]);
            }
        }

        if (dep.Type == ClearanceType.ClearedForTakeoff)
        {
            // For the non-rolling CTO path, LUAW must be pre-satisfied so
            // the aircraft doesn't hang waiting for an already-given
            // clearance. Rolling mode skips LUAW entirely.
            if (luawPhase is not null)
            {
                luawPhase.SatisfyClearance(ClearanceType.ClearedForTakeoff);
                luawPhase.Departure = dep.Departure;
                luawPhase.AssignedAltitude = dep.AssignedAltitude;
                luawPhase.BuiltForTakeoff = true;
            }

            if (takeoffPhase is TakeoffPhase fwT)
            {
                fwT.SetAssignedDeparture(dep.Departure);
            }
            else if (takeoffPhase is HelicopterTakeoffPhase hpT)
            {
                hpT.SetAssignedDeparture(dep.Departure);
            }

            if (Commands.DepartureClearanceHandler.IsCircuitDeparture(dep.Departure) && phases.AssignedRunway is { } rwy)
            {
                // rwy is the departure runway here (AssignedRunway hasn't yet been overwritten to the
                // pattern runway). The circuit apply resolves the pattern runway and cross-runway case.
                Commands.DepartureClearanceHandler.ApplyCircuitDeparture(
                    ctx.Aircraft,
                    phases,
                    new ApplyCircuitDepartureRequest
                    {
                        Departure = dep.Departure,
                        FallbackRunway = rwy,
                        AssignedAltitude = dep.AssignedAltitude,
                        RemoveInitialClimb = false,
                        ActiveRunways = ctx.ActiveRunways,
                    }
                );
            }
        }

        phases.DepartureClearance = null;
        Log.TaxiDepartureClearanceAppliedAtRoute(ctx.Aircraft.Callsign, dep.Type, rolling);
    }
}
