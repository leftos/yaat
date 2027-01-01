namespace Yaat.Sim.Phases.Ground;

/// <summary>The travel an arc's playback owes after a pass that held the aircraft on it.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// Travel (ft) physics has already driven the aircraft that arc playback has not yet played: a pass whose speed limit holds
    /// the aircraft (below <see cref="ArcSpeedFloorKts"/>) plays no step, but the step physics moved it on the sub-tick before is
    /// still owed, so the next pass that plays adds it to its own step instead of writing the aircraft back onto the point the
    /// playback lagged at. Zero once a step has played it, and at the start of every primitive (<see cref="BeginPrimitive"/>).
    /// </summary>
    private double _arcUnplayedFt;

    /// <summary>
    /// The travel (ft) this pass's arc playback advances by, or null when it plays none. A pass whose speed limit holds the
    /// aircraft (below <see cref="ArcSpeedFloorKts"/>) plays none and keeps what it owes — this sub-tick's v·dt, which physics
    /// drove on the sub-tick before — in <see cref="_arcUnplayedFt"/>; an aircraft below the floor plays none and leaves the
    /// carry as it is; otherwise the step is v·dt plus the carry, which it spends.
    /// </summary>
    private double? ArcStepFt(PhaseContext ctx)
    {
        double vKts = ctx.Aircraft.IndicatedAirspeed;
        double owedFt = _arcUnplayedFt + (vKts * GeoMath.FeetPerNm / 3600.0 * ctx.DeltaSeconds);
        if (ctx.Aircraft.Ground.SpeedLimit is < ArcSpeedFloorKts)
        {
            _arcUnplayedFt = owedFt;
            return null;
        }

        if (vKts < ArcSpeedFloorKts)
        {
            return null;
        }

        _arcUnplayedFt = 0.0;
        return owedFt;
    }
}
