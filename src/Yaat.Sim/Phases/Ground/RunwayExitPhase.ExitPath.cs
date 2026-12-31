using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>The part that flies the exit route: its tick, and the route still ahead for a reader of where the aircraft goes.</summary>
public sealed partial class RunwayExitPhase
{
    /// <summary>
    /// The exit route the navigator is flying, from its current segment on: down the runway to the branch, off it, and past the bar
    /// until the tail is clear. Null before the exit is found and once the route is flown.
    /// </summary>
    internal TaxiRoute? RouteAhead => (_state == ExitState.FollowingExitPath) && (_exitRoute is { IsComplete: false } route) ? route : null;

    private bool TickFollowingExitPath(PhaseContext ctx)
    {
        if (_exitRoute is null || _navigator is null)
        {
            return true;
        }

        // Once the runway is vacated, an exit whose end leads on to a pull-up hands straight to the taxi at its current speed.
        if (_vacated && (PullUpHandOffKts(ctx) is not null) && !ctx.Aircraft.Ground.IsImmobile && StartPullUpAtSpeed(ctx))
        {
            return true;
        }

        // Segment 0 is the virtual approach leg down the runway centerline to the branch node; leaving it
        // means the aircraft is at the turn. The heading test catches the navigator's pre-turn blend, which
        // starts rotating the nose inside the last ~50 ft while still nominally on segment 0.
        if ((_exitRoute.CurrentSegmentIndex > 0) || (_runwayHeading.AbsAngleTo(ctx.Aircraft.TrueHeading) > RetargetMaxHeadingDeviationDeg))
        {
            _turnStarted = true;
        }

        // A stored taxi route the exit joins: the route end is not a stop, the aircraft rolls on into the route at taxi speed.
        bool isLastSegment = IsExitStopSegment(ctx);
        ApplyExitDecelRate(ctx);
        NavigatorResult result = _navigator.Tick(ctx, isLastSegment, _ => true);

        if (result == NavigatorResult.ArrivedAtNode)
        {
            if (_exitRoute.CurrentSegment is { } seg)
            {
                ctx.Aircraft.Ground.CurrentTaxiway = seg.TaxiwayName;
            }

            _exitRoute.CurrentSegmentIndex += 1;
            if (_exitRoute.CurrentSegmentIndex > _exitRoute.Segments.Count)
            {
                _exitRoute.CurrentSegmentIndex = _exitRoute.Segments.Count;
            }

            if (_exitRoute.IsComplete)
            {
                return CompleteExit(ctx);
            }

            ApplyExitDecelRate(ctx);
            _navigator.SetupSegment(_exitRoute, ctx, _ => true);

            // The arrival sub-tick published nothing: fly it on the new segment's plan, or the sub-tick's braking is lost, and
            // a stop planned at the full brake rate never makes it up.
            _navigator.PublishSegmentSpeed(ctx, IsExitStopSegment(ctx), _ => true);
        }

        return false;
    }
}
