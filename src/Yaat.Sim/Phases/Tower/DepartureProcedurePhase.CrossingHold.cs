using Microsoft.Extensions.Logging;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The climb hold a departure flies when it reaches an obstacle departure's crossing fix (<see cref="ProcedureLeg.CrossingAtOrAboveFt"/>)
/// below the crossing altitude and no hold is published there: the pilot says so, climbs in a hold at the fix, and says so again
/// on leaving it.
/// </summary>
public sealed partial class DepartureProcedurePhase
{
    /// <summary>
    /// When the leg being left ends at a crossing fix the aircraft reaches below the crossing altitude while climbing to it
    /// (<see cref="ClimbsShortOfTheCrossing"/>), inserts after it a climb hold
    /// at the fix (<see cref="ProcedureLeg.UnplannedCrossingHold"/>): inbound on the course flown into the fix, right turns, left at
    /// the crossing altitude. The hold takes over the left leg's join of the route ahead and turn onto course, which the hand-over
    /// reads from the last leg (<see cref="JoinRouteAhead"/>), and the pilot says it is unable to cross and enters the hold. The hold
    /// starts on the next tick, the leg before it ending at its fix (<see cref="ClimbHoldStartsNow"/>).
    /// </summary>
    private void InsertCrossingHoldIfLow(PhaseContext ctx)
    {
        ProcedureLeg left = Legs[_legIndex];
        if (
            (left.CrossingAtOrAboveFt is not { } crossingFt)
            || (left.FixName is not { } fixName)
            || (left.FixPosition is not { } fix)
            || (!ClimbsShortOfTheCrossing(ctx, fix, crossingFt))
        )
        {
            return;
        }

        Legs[_legIndex] = new ProcedureLeg(left) { JoinsRouteAhead = false, OnCourseTurn = null };
        Legs.Insert(
            _legIndex + 1,
            new ProcedureLeg
            {
                Type = ProcedureLegType.HoldToAltitude,
                FixName = fixName,
                FixPosition = fix,
                HoldInboundTrueDeg = (int)Math.Round(ctx.Aircraft.TrueTrack.Degrees) % 360,
                Turn = TurnDirection.Right,
                TargetAltitudeFt = crossingFt,
                HoldLegMinutes = null,
                UnplannedCrossingHold = true,
                JoinsRouteAhead = left.JoinsRouteAhead,
                OnCourseTurn = left.OnCourseTurn,
            }
        );
        Log.DepartureProcedureReachedAtFtBelowThe(ctx.Aircraft.Callsign, fixName, ctx.Aircraft.Altitude, crossingFt);

        PilotSpeechText call = PilotResponder.BuildUnableCrossingEnteringHold(
            ctx.Aircraft,
            fixName,
            crossingFt,
            ctx.Aircraft.Altitude,
            ClimbTargetFt(ctx)
        );
        PilotResponder.RouteByTunedPosition(ctx.Aircraft, PilotReportRouting.From(ctx), call);
    }

    /// <summary>
    /// The altitude the aircraft is climbing to: its target, or with none (levelled off, the target cleared) the altitude it holds.
    /// </summary>
    private static double ClimbTargetFt(PhaseContext ctx) => ctx.Targets.TargetAltitude ?? ctx.Aircraft.Altitude;

    /// <summary>
    /// Whether the aircraft reaches the crossing fix below the crossing altitude while climbing to it: false when its climb target is
    /// below the crossing (a controller's altitude or a ceiling under it wins, so it flies on at its target), else whether the altitude
    /// projected to the fix, at the present climb rate (never a descent) over the distance left at the groundspeed, is below it.
    /// The leg sequences within <see cref="FixArrivalNm"/> of the fix, so the present altitude alone would judge it short of the fix.
    /// </summary>
    private static bool ClimbsShortOfTheCrossing(PhaseContext ctx, LatLon fix, int crossingFt)
    {
        if (ClimbTargetFt(ctx) < crossingFt)
        {
            return false;
        }

        double groundSpeedKts = ctx.Aircraft.GroundSpeed;
        double minutesToFix = (groundSpeedKts > 0) ? (GeoMath.DistanceNm(ctx.Aircraft.Position, fix) / groundSpeedKts * 60.0) : 0;
        double projectedFt = ctx.Aircraft.Altitude + (Math.Max(0, ctx.Aircraft.VerticalSpeed) * minutesToFix);
        return projectedFt < crossingFt;
    }

    /// <summary>
    /// When the leg being left is a climb hold inserted at a crossing fix reached low (<see cref="InsertCrossingHoldIfLow"/>), the
    /// pilot says it is leaving the fix: proceeding to the next leg's fix when one follows, else on course.
    /// </summary>
    private void ReportLeavingCrossingHold(PhaseContext ctx)
    {
        ProcedureLeg left = Legs[_legIndex];
        if ((!left.UnplannedCrossingHold) || (left.FixName is not { } fixName))
        {
            return;
        }

        string? next = Legs.Skip(_legIndex + 1).FirstOrDefault(leg => leg.FixName is not null)?.FixName;
        PilotSpeechText call = PilotResponder.BuildLeavingCrossingHold(ctx.Aircraft, fixName, ctx.Aircraft.Altitude, next);
        PilotResponder.RouteByTunedPosition(ctx.Aircraft, PilotReportRouting.From(ctx), call);
    }
}

internal static partial class DepartureProcedurePhaseCrossingHoldLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[DepartureProcedure] {Callsign}: reached {Fix} at {Alt:F0}ft, below the crossing {Crossing}ft; climbing in a hold there"
    )]
    internal static partial void DepartureProcedureReachedAtFtBelowThe(this ILogger logger, string callsign, string fix, double alt, int crossing);
}
