using Microsoft.Extensions.Logging;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Phases.Pattern;

/// <summary>
/// The controller's "at or above" altitude for a circuit or visual approach (<see cref="PhaseList.PatternAltitudeFloorFt"/>,
/// 7110.65 4-5-7 NOTE): each leg's vertical target becomes the higher of its own and the floor, on the same lateral path.
/// </summary>
public static class PatternAltitudeFloor
{
    /// <summary>How far the profile must sit under the floor, and how close to the floor the aircraft must be, for the pilot to ask.</summary>
    private const double RequestLowerMarginFt = 100.0;

    private static readonly ILogger Log = SimLog.CreateLogger("PatternAltitudeFloor");

    /// <summary><paramref name="targetFt"/>, raised to the floor <paramref name="phases"/> carries when it is lower.</summary>
    public static double Clamp(PhaseList? phases, double targetFt) =>
        phases?.PatternAltitudeFloorFt is { } floorFt ? Math.Max(targetFt, floorFt) : targetFt;

    /// <summary>
    /// The floor a fresh phase list starts with: the one the command gives, else the one the replaced list carried (a new entry
    /// or CVA without an A token keeps it).
    /// </summary>
    public static double? Carry(double? commandedFt, PhaseList? previous) => commandedFt ?? previous?.PatternAltitudeFloorFt;

    /// <summary>
    /// A landing clearance cancels the floor (and the request under it) when it takes effect: CLAND, COPT, TG and SG, whether
    /// issued on a live circuit or pre-armed and consumed later. A low approach keeps it: it never comes down to the runway.
    /// </summary>
    public static void CancelForLandingClearance(PhaseList? phases, ClearanceType clearance)
    {
        if ((phases is null) || (clearance == ClearanceType.ClearedLowApproach))
        {
            return;
        }

        phases.PatternAltitudeFloorFt = null;
        phases.PatternAltitudeFloorAskedLower = false;
    }

    /// <summary>
    /// Whether the floor sits above the altitude the too-high-at-MAP go-around judges against
    /// (<see cref="FinalApproachPhase.TooHighCheckAltitudeFt"/>) for the list's runway: only then can it keep the aircraft from landing.
    /// </summary>
    private static bool BindsAboveMap(PhaseList phases, double floorFt) =>
        (phases.AssignedRunway is { } runway) && (floorFt > FinalApproachPhase.TooHighCheckAltitudeFt(phases.ActiveApproach, runway.ElevationFt));

    /// <summary>
    /// The floor's own decision at the MAP point, whether or not the aircraft is cleared to land and whatever the room's
    /// approach-quality go-around setting: a floor at or below <paramref name="checkAltitudeFt"/>
    /// (<see cref="FinalApproachPhase.TooHighCheckAltitudeFt"/>) never held the aircraft high and ends silently, with its request
    /// latch; a higher one stands under a cleared low approach (<paramref name="lowApproachCleared"/>), which overflies at it;
    /// otherwise the pilot goes around, "unable to descend". True when it went around.
    /// </summary>
    public static bool DecideAtMap(PhaseContext ctx, int checkAltitudeFt, bool lowApproachCleared)
    {
        PhaseList? phases = ctx.Aircraft.Phases;
        if (phases?.PatternAltitudeFloorFt is not { } floorFt)
        {
            return false;
        }

        if (floorFt <= checkAltitudeFt)
        {
            phases.PatternAltitudeFloorFt = null;
            phases.PatternAltitudeFloorAskedLower = false;
            return false;
        }

        if (lowApproachCleared)
        {
            return false;
        }

        Log.PatternFloorFloorFtAboveTheMAP(ctx.Aircraft.Callsign, floorFt, checkAltitudeFt);

        GoAroundHelper.Trigger(ctx, PilotResponder.BuildGoingAroundUnableToDescend(ctx.Aircraft));
        return true;
    }

    /// <summary>
    /// Copies the floor and its "asked lower" latch from <paramref name="previous"/> onto <paramref name="next"/>, a phase list
    /// that replaces it without cancelling the restriction (a pursuit, a hold, a join): the floor stands until cancelled.
    /// </summary>
    public static void CarryOnto(PhaseList? previous, PhaseList next)
    {
        next.PatternAltitudeFloorFt = previous?.PatternAltitudeFloorFt;
        next.PatternAltitudeFloorAskedLower = previous?.PatternAltitudeFloorAskedLower ?? false;
    }

    /// <summary>
    /// The "asked lower" latch a fresh phase list starts with: the replaced list's when the floor is carried unchanged (no A token),
    /// false when the command sets a floor.
    /// </summary>
    public static bool CarryAskedLower(double? commandedFt, PhaseList? previous) =>
        (commandedFt is null) && (previous?.PatternAltitudeFloorAskedLower ?? false);

    /// <summary>
    /// The pilot's one "request lower" under a floor (<see cref="PhaseList.PatternAltitudeFloorAskedLower"/>): spoken when the
    /// unclamped <paramref name="profileTargetFt"/> is more than 100 ft under the floor and the aircraft is within 100 ft above
    /// it, so the floor is what stops its descent.
    /// </summary>
    public static void CheckRequestLower(PhaseContext ctx, double profileTargetFt)
    {
        PhaseList? phases = ctx.Aircraft.Phases;
        if ((phases?.PatternAltitudeFloorFt is not { } floorFt) || phases.PatternAltitudeFloorAskedLower || LowApproachCleared(phases))
        {
            return;
        }

        if (
            (profileTargetFt >= floorFt - RequestLowerMarginFt)
            || (ctx.Aircraft.Altitude > floorFt + RequestLowerMarginFt)
            || !BindsAboveMap(phases, floorFt)
        )
        {
            return;
        }

        phases.PatternAltitudeFloorAskedLower = true;
        Log.PatternFloorFloorFtStopsTheDescent(ctx.Aircraft.Callsign, floorFt, profileTargetFt);

        PilotResponder.RouteByTunedPosition(ctx.Aircraft, PilotReportRouting.From(ctx), PilotResponder.BuildFloorRequestLower(ctx.Aircraft, floorFt));
    }

    /// <summary>A low approach is cleared on this list: it overflies at the floor, so the pilot never asks lower under it.</summary>
    private static bool LowApproachCleared(PhaseList phases) =>
        phases.Phases.Any(p => p is LowApproachPhase { Status: PhaseStatus.Pending or PhaseStatus.Active });

    /// <summary>
    /// The altitude goal with the floor folded in: the higher of <paramref name="goalFt"/> and the floor, or with no goal the
    /// floor itself while the aircraft is more than <paramref name="snapFt"/> below it.
    /// </summary>
    internal static double? FoldIntoGoal(double? goalFt, double altitudeFt, PhaseList? phases, double snapFt)
    {
        if (phases?.PatternAltitudeFloorFt is not { } floorFt)
        {
            return goalFt;
        }

        if (goalFt is { } goal)
        {
            return Math.Max(goal, floorFt);
        }

        return altitudeFt < floorFt - snapFt ? floorFt : null;
    }
}

internal static partial class PatternAltitudeFloorLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[PatternFloor] {Callsign}: floor {Floor:F0}ft above the MAP check altitude {Check}ft, going around unable to descend"
    )]
    internal static partial void PatternFloorFloorFtAboveTheMAP(this ILogger logger, string callsign, double floor, int check);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[PatternFloor] {Callsign}: floor {Floor:F0}ft stops the descent to {Profile:F0}ft, requesting lower"
    )]
    internal static partial void PatternFloorFloorFtStopsTheDescent(this ILogger logger, string callsign, double floor, double profile);
}
