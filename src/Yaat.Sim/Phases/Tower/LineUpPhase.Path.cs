using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Phases.Tower;

/// <summary>The path onto the runway: where it was planned from, and the log of which was chosen.</summary>
public sealed partial class LineUpPhase
{
    /// <summary>
    /// The pose the maneuver was planned from, the same before and after a restore's first tick; null when it was planned from none (not planned
    /// yet, or resumed on a plain rollout).
    /// </summary>
    internal (LatLon Position, TrueHeading Heading)? PlannedFrom =>
        _planStartPose ?? (_restoredManeuver is { } restored ? (restored.StartPosition, restored.StartHeading) : null);

    /// <summary>Logs at Debug the way onto the runway that was chosen, and what it was chosen by.</summary>
    private static void LogPlanChosen(RunwayInfo rwy, LineUpPathChoice choice)
    {
        if (!Log.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        if (choice.Graph is { } graph)
        {
            Log.LineUpGraphRouteOntoStartNodeFtAhead(
                rwy.Designator,
                graph.StartNodeId,
                graph.StartAheadFt,
                graph.JunctionNodeId,
                graph.CenterlineNode.Id,
                graph.Route.Segments.Count
            );
        }
        else if (choice.Synthetic is { Measured: { } by } plan)
        {
            LogMeasured(plan.Kind, by);
        }
    }

    private static void LogMeasured(LineUpPathKind kind, LineUpPathMeasurements by)
    {
        if (kind == LineUpPathKind.Pivot)
        {
            Log.LineUpGeometryPivotChosenCrossFtDHdg(
                by.CrossFt,
                by.DHdgDeg,
                by.TurnMagnitudeDeg,
                by.WasteStraightFt,
                by.RemainingRunwayFt,
                by.AlignedTurnOk,
                by.AlignedConverges,
                by.MustPivotByRadius,
                by.MustPivotByWaste
            );
            return;
        }

        Log.LineUpGeometryAlignedChosenCrossFtDHdg(by.CrossFt, by.DHdgDeg, by.TurnMagnitudeDeg, by.WasteStraightFt, by.RemainingRunwayFt);
    }
}

internal static partial class LineUpPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUpGraphRoute] onto {Rwy}: start node {Start} ({Along:F1}ft ahead), junction {Junction}, centerline {Center}, {Segs} segments"
    )]
    internal static partial void LineUpGraphRouteOntoStartNodeFtAhead(
        this ILogger logger,
        string rwy,
        int start,
        double along,
        int junction,
        int center,
        int segs
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUpGeometry] pivot chosen: cross={Cross:F0}ft dHdg={DHdg:F1}° turn={Turn:F0}° wasteStraight={Waste:F0}ft "
            + "remaining={Remain:F0}ft (turn-ok={TurnOk}, converging={Conv}, radius-fail={RadFail}, waste-fail={WasteFail})"
    )]
    internal static partial void LineUpGeometryPivotChosenCrossFtDHdg(
        this ILogger logger,
        double cross,
        double dHdg,
        double turn,
        double waste,
        double remain,
        bool turnOk,
        bool conv,
        bool radFail,
        bool wasteFail
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LineUpGeometry] aligned chosen: cross={Cross:F0}ft dHdg={DHdg:F1}° turn={Turn:F0}° wasteStraight={Waste:F0}ft "
            + "remaining={Remain:F0}ft"
    )]
    internal static partial void LineUpGeometryAlignedChosenCrossFtDHdg(
        this ILogger logger,
        double cross,
        double dHdg,
        double turn,
        double waste,
        double remain
    );
}
