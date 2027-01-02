using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Pilot;

/// <summary>
/// The phase a path is predicted for, in its list, with the context it is planned under and whether it has not started yet
/// (<see cref="BravoPathPredictor.PredictPending"/>).
/// </summary>
public readonly record struct RunningPhase(PhaseList Phases, Phase Phase, PhaseContext Context, bool Pending);

/// <summary>The path of an aircraft whose running phase gives no plan, or that runs none: what its control targets have it fly.</summary>
public static partial class BravoPathPredictor
{
    /// <summary>
    /// The path the aircraft flies as things stand, <paramref name="horizonSeconds"/> of travel long: the plan of
    /// <paramref name="running"/> (<see cref="Predict"/>, <see cref="PredictPending"/>) where the phase gives one, else the
    /// path its control targets lead along. In free flight <paramref name="running"/> is null. The targets of a phase without
    /// a plan are followed for <see cref="TriggerLookaheadSeconds"/> at most, since the phase changes them as it runs.
    /// Only what is flown now is predicted: a queued block or a conditional command is not in the targets.
    /// </summary>
    public static PredictedPath PredictFlown(AircraftState aircraft, RunningPhase? running, double horizonSeconds)
    {
        if (running is not { } run)
        {
            return FollowTargets(aircraft, horizonSeconds);
        }

        PredictedPath? planned = run.Pending
            ? PredictPending(aircraft, run.Phases, run.Context, horizonSeconds)
            : Predict(aircraft, run.Phases, run.Phase, run.Context, horizonSeconds);
        return planned ?? FollowTargets(aircraft, Math.Min(horizonSeconds, TriggerLookaheadSeconds));
    }

    /// <summary>
    /// The first sample of <paramref name="path"/> inside one of <paramref name="volumes"/>, entered from a sample that was
    /// not, as <see cref="FirstEntry(PredictedPath, AirspaceDatabase, double, string?)"/> finds it with no margin. An entry
    /// into a volume outside the list does not hide one of them.
    /// </summary>
    public static BravoPathEntry? FirstEntry(PredictedPath path, IReadOnlyList<AirspaceVolume> volumes)
    {
        PathPoint start = path.Points[0];
        List<AirspaceVolume> candidates = _candidateVolumes ??= [];
        candidates.Clear();
        for (int i = 0; i < volumes.Count; i++)
        {
            if (Boxes.GetValue(volumes[i], VolumeBox.Of).IsNear(start.Position, path.Points[^1].AlongNm) && !Holds(volumes[i], start, marginNm: 0))
            {
                candidates.Add(volumes[i]);
            }
        }

        return FirstEntryAmong(path, candidates, marginNm: 0);
    }

    private static PredictedPath FollowTargets(AircraftState aircraft, double horizonSeconds)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        return new PredictedPath(Walk(aircraft, TargetsPlan(aircraft, category), TargetsVertical(aircraft, category), horizonSeconds));
    }

    /// <summary>
    /// The lateral plan the targets give: the route's fixes, then the last one's terminal course or the last track; with no
    /// route, the target heading (the assigned one when no target stands) flown in the present wind; with neither, the
    /// present track. The first turn goes the way <see cref="ControlTargets.PreferredTurnDirection"/> names.
    /// </summary>
    private static PathPlan TargetsPlan(AircraftState aircraft, AircraftCategory category)
    {
        ControlTargets targets = aircraft.Targets;
        double rate = FlightPhysics.TurnRateFor(aircraft, category);
        List<PathWaypoint> fixes = [.. targets.NavigationRoute.Select(fix => new PathWaypoint(fix.Position, rate, fix.IsFlyOver))];
        TrueHeading? end = fixes.Count > 0 ? TerminalCourse(aircraft, targets.NavigationRoute[^1]) : HeadingTrack(aircraft);
        return new PathPlan(fixes, PlannedAltitude: null, Stops: false, end) { EndRateDegPerSec = rate, FirstTurn = targets.PreferredTurnDirection };
    }

    private static TrueHeading? TerminalCourse(AircraftState aircraft, NavigationTarget last) =>
        last.TerminalCourseMagnetic is { } course ? new MagneticHeading(course).ToTrue(aircraft.Declination) : null;

    /// <summary>The track the heading being flown to makes good in the present wind; null with no heading.</summary>
    private static TrueHeading? HeadingTrack(AircraftState aircraft)
    {
        TrueHeading? heading = aircraft.Targets.TargetTrueHeading ?? aircraft.Targets.AssignedMagneticHeading?.ToTrue(aircraft.Declination);
        return heading is { } flown ? FlightPhysics.AirborneGroundVector(aircraft, flown).Track : null;
    }

    /// <summary>
    /// The vertical plan the targets give: to the altitude goal (<see cref="AirspaceDatabase.ResolveAltitudeGoal"/>) at the
    /// present vertical speed when it points there, else at the category's climb or descent rate; with no goal, the present
    /// vertical speed. One under <see cref="LevelVerticalSpeedFpm"/> is level flight.
    /// </summary>
    private static VerticalPlan TargetsVertical(AircraftState aircraft, AircraftCategory category)
    {
        double present = Math.Abs(aircraft.VerticalSpeed) < LevelVerticalSpeedFpm ? 0 : aircraft.VerticalSpeed;
        if (AirspaceDatabase.ResolveAltitudeGoal(aircraft) is not { } goal)
        {
            return new VerticalPlan(null, null) { RateFpm = present };
        }

        int toward = Math.Sign(goal - aircraft.Altitude);
        double rate = toward > 0 ? CategoryPerformance.ClimbRate(category, aircraft.Altitude) : -CategoryPerformance.DescentRate(category);
        return new VerticalPlan(goal, null) { RateFpm = Math.Sign(present) == toward ? present : rate };
    }
}
