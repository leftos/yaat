using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Ground;

/// <summary>A stop a dry run brakes to.</summary>
/// <param name="StopFt">How far along the run the stop lies, feet.</param>
/// <param name="EndFt">How far along the run ends, feet: past the stop it goes on at a crawl.</param>
/// <param name="LimitKts">The speed limit (kt) the throwaway aircraft flies under with the given room (ft) left to the stop.</param>
internal readonly record struct DryRunStop(double StopFt, double EndFt, Func<AircraftState, double, double> LimitKts);

/// <summary>A dry run of the navigator under a speed limit that brings the aircraft to a stop.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// The path this navigator flies along <paramref name="route"/> from <paramref name="start"/> while the aircraft brakes to
    /// <paramref name="stop"/>: the throwaway aircraft, context and copy of this navigator <see cref="PursuitHeadFrom"/> uses,
    /// its speed limit set before each sub-tick as the detector sets the live one. The nose turns with the speed, so this path
    /// runs beside the one flown at free speed. Where the limit would bring it to rest it goes on at the slowest speed an arc
    /// plays at (<see cref="ArcSpeedFloorKts"/>), so what lies just past the stop still shows. It ends at
    /// <see cref="DryRunStop.EndFt"/>, where the aircraft comes to rest at a hold short, or where the route does; the route
    /// itself does not move. The thread is in a dry run meanwhile (<see cref="InDryRun"/>).
    /// </summary>
    /// <param name="route">The route the aircraft taxies.</param>
    /// <param name="start">Where it stands now.</param>
    /// <param name="groundSpeedKts">Its ground speed now, knots.</param>
    /// <param name="stop">The stop it brakes to.</param>
    /// <returns>The poses flown after each sub-tick, in order.</returns>
    internal IReadOnlyList<PursuitPose> BrakingPathFrom(TaxiRoute route, FirstTurnStart start, double groundSpeedKts, DryRunStop stop)
    {
        _dryRunDepth++;
        try
        {
            return DryRunBraking(ThrowawayCopy(start), DryRunCopyOf(route), start, (groundSpeedKts, stop));
        }
        finally
        {
            _dryRunDepth--;
        }
    }

    /// <summary>The ticking <see cref="BrakingPathFrom"/> runs inside its dry run.</summary>
    private static List<PursuitPose> DryRunBraking(
        GroundNavigator navigator,
        TaxiRoute route,
        FirstTurnStart start,
        (double SpeedKts, DryRunStop Stop) run
    )
    {
        PhaseContext ctx = ThrowawayContext(start, 1.0 / SimulationEngine.PhysicsSubTickRate);
        ctx.Aircraft.IndicatedAirspeed = run.SpeedKts;
        navigator.SetupSegment(route, ctx, HoldShortClearedOn(route));
        var poses = new List<PursuitPose>();
        double alongFt = 0.0;
        int stillSubTicks = 0;
        while ((alongFt < run.Stop.EndFt) && (stillSubTicks < PursuitHeadStillSubTicks))
        {
            LatLon before = ctx.Aircraft.Position;
            double brakingKts = run.Stop.LimitKts(ctx.Aircraft, Math.Max(run.Stop.StopFt - alongFt, 0.0));
            ctx.Aircraft.Ground.SpeedLimit = Math.Max(brakingKts, ArcSpeedFloorKts);
            if (StepPursuit(navigator, route, ctx) == PursuitStep.Ended)
            {
                break;
            }

            double rolledFt = GeoMath.DistanceNm(before, ctx.Aircraft.Position) * GeoMath.FeetPerNm;
            stillSubTicks = (rolledFt < PursuitHeadStillFt) ? stillSubTicks + 1 : 0;
            alongFt += rolledFt;
            poses.Add(new PursuitPose(ctx.Aircraft.Position, ctx.Aircraft.TrueHeading.Degrees, alongFt));
        }

        return poses;
    }
}
