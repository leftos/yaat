using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Airport;

/// <summary>The path a <see cref="TugMove"/> steers along.</summary>
public enum TugMoveShape
{
    /// <summary>Along the direction of travel the move started with, for <see cref="TugMove.StraightDistanceFt"/>.</summary>
    Straight,

    /// <summary>
    /// Pursues <see cref="TugMove.Point"/> and ends within 1 ft of it, or within 3 ft once the point is abeam or
    /// behind the direction of travel.
    /// </summary>
    ToPoint,

    /// <summary>
    /// Captures and follows the line through <see cref="TugMove.Point"/> along <see cref="TugMove.LineTravelTrueDeg"/>,
    /// ending at <see cref="TugMove.StopAt"/> or, when that is null, at capture.
    /// </summary>
    ViaLine,

    /// <summary>A constant-radius arc until the nose is on <see cref="TugMove.FacingTrueDeg"/>.</summary>
    TurnTo,
}

/// <summary>
/// One continuous push or pull. Built only through the shape factories; the flags (<see cref="Tight"/>,
/// <see cref="Creep"/>, <see cref="DwellBefore"/>) are set with <c>with</c>.
/// </summary>
public sealed record TugMove
{
    private TugMove() { }

    /// <summary>Push (tail-first) or pull (nose-first).</summary>
    public required PushbackLegKind Kind { get; init; }

    /// <summary>The path the move steers along.</summary>
    public required TugMoveShape Shape { get; init; }

    /// <summary><see cref="TugMoveShape.Straight"/>: how far to travel, feet.</summary>
    public double StraightDistanceFt { get; init; }

    /// <summary><see cref="TugMoveShape.ToPoint"/>: the target. <see cref="TugMoveShape.ViaLine"/>: a point on the line.</summary>
    public LatLon Point { get; init; }

    /// <summary><see cref="TugMoveShape.ViaLine"/>: the direction of travel along the line, degrees true.</summary>
    public double LineTravelTrueDeg { get; init; }

    /// <summary>
    /// <see cref="TugMoveShape.ViaLine"/>: where along the line to stop; null stops as soon as the line is
    /// captured (a "floating" stop).
    /// </summary>
    public LatLon? StopAt { get; init; }

    /// <summary><see cref="TugMoveShape.TurnTo"/>: the nose heading to end on, degrees true.</summary>
    public double FacingTrueDeg { get; init; }

    /// <summary>Steer on the type's tight radius instead of its routine one.</summary>
    public bool Tight { get; init; }

    /// <summary>The tug slows to walking-alignment speed for this move.</summary>
    public bool Creep { get; init; }

    /// <summary>The move reverses the previous one, so the aircraft dwells stopped before it starts.</summary>
    public bool DwellBefore { get; init; }

    /// <summary>A move along the direction of travel it starts with.</summary>
    /// <param name="kind">Push or pull.</param>
    /// <param name="distanceFt">How far to travel, feet.</param>
    /// <returns>The move.</returns>
    public static TugMove Straight(PushbackLegKind kind, double distanceFt) =>
        new()
        {
            Kind = kind,
            Shape = TugMoveShape.Straight,
            StraightDistanceFt = distanceFt,
        };

    /// <summary>A move that pursues a point.</summary>
    /// <param name="kind">Push or pull.</param>
    /// <param name="target">The point to reach.</param>
    /// <returns>The move.</returns>
    public static TugMove ToPoint(PushbackLegKind kind, LatLon target) =>
        new()
        {
            Kind = kind,
            Shape = TugMoveShape.ToPoint,
            Point = target,
        };

    /// <summary>A move that captures and follows a line.</summary>
    /// <param name="kind">Push or pull.</param>
    /// <param name="linePoint">A point on the line.</param>
    /// <param name="lineTravelTrueDeg">The direction of travel along the line, degrees true.</param>
    /// <param name="stopAt">Where along the line to stop, or null to stop once the line is captured.</param>
    /// <returns>The move.</returns>
    public static TugMove ViaLine(PushbackLegKind kind, LatLon linePoint, double lineTravelTrueDeg, LatLon? stopAt) =>
        new()
        {
            Kind = kind,
            Shape = TugMoveShape.ViaLine,
            Point = linePoint,
            LineTravelTrueDeg = new TrueHeading(lineTravelTrueDeg).Degrees,
            StopAt = stopAt,
        };

    /// <summary>A constant-radius turn onto a nose heading.</summary>
    /// <param name="kind">Push or pull.</param>
    /// <param name="facingTrueDeg">The nose heading to end on, degrees true.</param>
    /// <returns>The move.</returns>
    public static TugMove TurnTo(PushbackLegKind kind, double facingTrueDeg) =>
        new()
        {
            Kind = kind,
            Shape = TugMoveShape.TurnTo,
            FacingTrueDeg = new TrueHeading(facingTrueDeg).Degrees,
        };
}

/// <summary>What a move has done so far.</summary>
/// <param name="Start">Where the move started.</param>
/// <param name="StartTravelTrueDeg">The direction of travel the move started with, degrees true.</param>
/// <param name="DistanceFt">Distance travelled, feet.</param>
/// <param name="Captured">A <see cref="TugMoveShape.ViaLine"/> move has captured its line (latched).</param>
/// <param name="MaxTravelDeviationDeg">The largest angle the direction of travel has been from <paramref name="StartTravelTrueDeg"/>.</param>
/// <param name="TravelTrueDeg">
/// The direction of travel now — the path's tangent, degrees true — or null when the move has not begun. A pull moves along
/// the chord of each step's arc with its nose on that chord, so the tangent its pose turns on is kept here, not read back
/// off the nose.
/// </param>
/// <param name="Step">
/// The grid step the move is flying through (<see cref="TugKinematics.Fly"/>), or null when the move has not begun one: the
/// planner's whole steps (<see cref="TugKinematics.Simulate"/>) never carry one. A step part-way flown holds the move's
/// distance, capture and deviation at the grid point it began from, so the move completes only on a grid point.
/// </param>
public readonly record struct TugMoveProgress(
    LatLon Start,
    double StartTravelTrueDeg,
    double DistanceFt,
    bool Captured,
    double MaxTravelDeviationDeg,
    double? TravelTrueDeg,
    TugGridStep? Step
)
{
    /// <summary>The progress of a move that has not yet moved.</summary>
    /// <param name="pose">The pose the move starts from.</param>
    /// <param name="move">The move.</param>
    /// <returns>Zero distance, not captured, no deviation, travelling the way the pose points.</returns>
    public static TugMoveProgress Begin(PushbackPose pose, TugMove move)
    {
        double travelDeg = pose.TravelTrueDeg(move.Kind);
        return new(pose.Position, travelDeg, 0.0, false, 0.0, travelDeg, null);
    }
}

/// <summary>
/// One step of a move's fixed grid (<see cref="TugKinematics.GridStepFt"/>) as the runtime flies through it a sub-tick at a
/// time: the arc from the grid point it began at, turning the travel onto <paramref name="ToTravelTrueDeg"/> over
/// <paramref name="LengthFt"/>, of which <paramref name="DoneFt"/> is flown.
/// </summary>
/// <param name="From">The grid point the step began at.</param>
/// <param name="ToTravelTrueDeg">The direction of travel at the step's end, degrees true (<see cref="TugKinematics.SteerTravel"/>).</param>
/// <param name="LengthFt">The step's length, feet: the grid step, or less where it completes a straight or a turn.</param>
/// <param name="DoneFt">How far along the step the move is, feet; equal to <paramref name="LengthFt"/> once it is flown.</param>
/// <param name="StartDistanceFt">The move's distance at <paramref name="From"/>, feet.</param>
public readonly record struct TugGridStep(PushbackPose From, double ToTravelTrueDeg, double LengthFt, double DoneFt, double StartDistanceFt)
{
    /// <summary>The step is flown to its end, which is a grid point.</summary>
    public bool IsFinished => DoneFt >= LengthFt;
}

/// <summary>One move as <see cref="TugKinematics.Simulate"/> flew it.</summary>
public sealed record TugMoveTrace
{
    /// <summary>The move.</summary>
    public required TugMove Move { get; init; }

    /// <summary>
    /// The start pose, one pose about every 5 ft of travel, then the end pose (never repeated). Empty for a move
    /// skipped because an earlier one was unflyable.
    /// </summary>
    public required IReadOnlyList<PushbackPose> Samples { get; init; }

    /// <summary>The move finished inside its travel budget.</summary>
    public required bool Completed { get; init; }

    /// <summary>Distance travelled, feet.</summary>
    public required double PathLengthFt { get; init; }

    /// <summary>The largest angle the direction of travel wandered from where the move started, degrees.</summary>
    public required double MaxTravelDeviationDeg { get; init; }

    /// <summary>Where the move ended, or where it gave up. For a skipped move, the pose it would have started from.</summary>
    public required PushbackPose End { get; init; }

    /// <summary><see cref="TugMoveShape.ViaLine"/> only: the end's signed cross-track from the line, feet (positive = right).</summary>
    public required double? EndCrossTrackFt { get; init; }

    /// <summary><see cref="TugMoveShape.ViaLine"/> only: the end's |direction of travel − line direction|, degrees.</summary>
    public required double? EndLineTravelErrorDeg { get; init; }

    /// <summary>
    /// <see cref="TugMoveShape.ViaLine"/> with a <see cref="TugMove.StopAt"/> only: how far along the line the end is
    /// past the stop, feet (positive = past it, negative = short of it). Null for every other move.
    /// </summary>
    public required double? EndOvershootFt { get; init; }
}

/// <summary>A sequence of moves as <see cref="TugKinematics.Simulate"/> flew it.</summary>
public sealed record TugSimulation
{
    /// <summary>One trace per move, in order.</summary>
    public required IReadOnlyList<TugMoveTrace> Moves { get; init; }

    /// <summary>The last move's end pose (the start when there are no moves).</summary>
    public required PushbackPose End { get; init; }

    /// <summary>Every move finished inside its travel budget.</summary>
    public bool Completed => Moves.All(m => m.Completed);
}

/// <summary>
/// The motion body of a tug-moved aircraft: pure and deterministic, with no aircraft state. The reference point
/// moves along the aircraft's own axis (the main gear cannot slide sideways): tail-first on a push, nose-first on a
/// pull. Steering is by curvature, never by turn rate — over a step of <c>d</c> feet the direction of travel turns
/// by at most <c>d / R</c> radians, so a stopped aircraft never rotates and the path does not depend on speed.
///
/// <para>Each step is an arc: the travel turns from <c>ψ0</c> to <c>ψ1</c> over it, the reference point moves along the
/// arc's chord (<c>ψ0 + Δψ/2</c>, <see cref="ChordTravelDeg"/>) and the pose ends on the tangent <c>ψ1</c>. A step that
/// would carry a straight or a turn past its end is cut to what is left of it (<see cref="DistanceToEndFt"/>), so a move
/// ends on its end at any step size, and the planner's 1 ft steps and the runtime's sub-tick steps fly the same path.</para>
/// </summary>
public static class TugKinematics
{
    private static readonly ILogger Log = SimLog.CreateLogger("TugKinematics");

    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;

    /// <summary>
    /// Nose-gear steering angle for a tight tow turn; a judgement call. The routine turn uses 45°, whose radius is
    /// the wheelbase itself.
    /// </summary>
    private const double TightSteeringAngleDeg = 67.5;

    private const double MinRadiusFt = 1.0;

    /// <summary>
    /// The roll-out radius of a line capture as a multiple of the turn radius. A capture turns in at up to 90°,
    /// flies straight, and rolls out onto its line on an arc this many turn radii wide. The margin over 1 is a
    /// judgement call, sized so the discrete, curvature-limited roll-out never overshoots the line.
    /// </summary>
    public const double RolloutMarginRadii = 1.15;

    /// <summary>The largest angle a line capture intercepts its line at.</summary>
    private const double MaxInterceptDeg = 90.0;

    /// <summary>
    /// Within this distance of its line, a line move's intercept angle scales linearly down to zero instead of
    /// following the roll-out law, whose angle is steepest right at the line (about 2.4° at 0.05 ft for a
    /// narrowbody). A judgement call: without it a move following its line to a far stop chatters from side to
    /// side.
    /// </summary>
    public const double LineBlendFt = 5.0;

    /// <summary>
    /// How far short of its stop a line move may be and still count as at the stop, feet: a line move ends once its line
    /// is captured and the aircraft is no more than this short of the stop.
    /// </summary>
    public const double StopToleranceFt = 1.0;

    /// <summary>
    /// How far off a to-point move may pass its point and still end there, once the point is abeam or behind. A
    /// step longer than the 1 ft window can otherwise step over it and send the move round again.
    /// </summary>
    private const double PassedPointToleranceFt = 3.0;

    /// <summary>How far off its line a line move may be and count as lined up, feet.</summary>
    internal const double CaptureCrossTrackFt = 1.0;

    /// <summary>How far off its line's direction a line move's travel may be and count as lined up, degrees.</summary>
    internal const double CaptureTravelErrorDeg = 1.0;

    /// <summary>
    /// How far off its facing a turn's nose may be and count as complete, degrees: floating-point slack only, so a turn ends
    /// on its facing at every step size (the last step lands on the facing itself).
    /// </summary>
    private const double FacingToleranceDeg = 1e-6;

    /// <summary>
    /// How far short of its distance a straight may be and count as complete, feet: floating-point slack only, so a straight
    /// whose completing step was cut to what it still owed does not take a further sliver of a step.
    /// </summary>
    private const double EndSlackFt = 1e-6;

    /// <summary>
    /// The largest turn over a step that still counts as no turn, degrees: floating-point slack only
    /// (<see cref="ChordTravelDeg"/>).
    /// </summary>
    private const double StraightTurnSlackDeg = 1e-9;

    /// <summary>
    /// The fixed step every tug move is flown on, feet: the planner's step (<see cref="Simulate"/> at this step) and the
    /// runtime's grid (<see cref="Fly"/>), so the two fly the same arcs and a move ends on the same grid point in both.
    /// </summary>
    public const double GridStepFt = 1.0;

    /// <summary>
    /// How little distance counts as none, feet: floating-point slack only (<see cref="Fly"/>), so a sub-tick that physics
    /// moved onto a grid point by a hair less than the step still owed finishes the step.
    /// </summary>
    private const double FlySlackFt = 1e-6;

    private const double SampleSpacingFt = 5.0;
    private const double SampleSpacingSlackFt = 1e-9;
    private const double StraightBudgetSlackFt = 1.0;
    private const double TurnBudgetSlackFt = 50.0;
    private const double ReachBudgetFactor = 3.0;
    private const double MinReachBudgetFt = 600.0;

    /// <summary>
    /// The radius a tug turns the aircraft on, feet. Every number here is a judgement call: the routine radius is
    /// the wheelbase (45° of nose-gear steering), the tight radius is the routine one divided by tan 67.5°
    /// (≈0.41 × wheelbase). A type with no FAA record or no wheelbase falls back by category — Jet 50 ft,
    /// Turboprop 30 ft, Piston 7 ft, Helicopter 10 ft — before the tight factor. Never below 1 ft.
    /// </summary>
    /// <param name="footprint">The aircraft's dimensions; its wheelbase, else its category, sets the radius.</param>
    /// <param name="tight">Use the tight steering angle.</param>
    /// <returns>The turn radius, feet.</returns>
    public static double TurnRadiusFt(AircraftFootprint footprint, bool tight)
    {
        double routineFt = (footprint.WheelbaseFt is { } wheelbase && (wheelbase > 0.0)) ? wheelbase : FallbackRadiusFt(footprint.Category);
        double radiusFt = tight ? routineFt / Math.Tan(TightSteeringAngleDeg * DegToRad) : routineFt;
        return Math.Max(MinRadiusFt, radiusFt);
    }

    /// <summary>
    /// The direction of travel after a step: the current travel turned toward the move's commanded travel by at
    /// most <c>stepFt / radiusFt</c> radians, the shorter way. Commanded travel: the start travel (straight), the
    /// bearing to the point (to-point), the roll-out law <c>χL − sign(e)·θ(e)</c> (line; <c>e</c> is the cross-track,
    /// positive right; <c>θ</c> is 90° when <c>|e| ≥ R_c</c>, else <c>acos(1 − |e|/R_c)</c>, with
    /// <c>R_c = <see cref="RolloutMarginRadii"/> × R</c>, and <c>θ(<see cref="LineBlendFt"/>) × |e| / LineBlendFt</c>
    /// within <see cref="LineBlendFt"/> of the line), or the travel that puts the nose on the facing (turn). A line
    /// capture therefore turns in at up to 90°, flies straight, and rolls out on an arc.
    /// </summary>
    /// <param name="pose">The current pose.</param>
    /// <param name="move">The move being flown.</param>
    /// <param name="progress">The move's progress so far.</param>
    /// <param name="radiusFt">The turn radius, feet; must be positive.</param>
    /// <param name="stepFt">The step length, feet. Zero or less returns the current travel unchanged.</param>
    /// <returns>The new direction of travel, degrees true in [0, 360).</returns>
    public static double SteerTravel(PushbackPose pose, TugMove move, TugMoveProgress progress, double radiusFt, double stepFt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(radiusFt);
        double currentDeg = pose.TravelTrueDeg(move.Kind);
        if (stepFt <= 0.0)
        {
            return currentDeg;
        }

        double commandedDeg = CommandedTravelDeg(pose, move, progress, radiusFt);
        double maxTurnDeg = (stepFt / radiusFt) * RadToDeg;
        return GeoMath.TurnHeadingToward(new TrueHeading(currentDeg), commandedDeg, maxTurnDeg).Degrees;
    }

    /// <summary>
    /// How far a move still has to travel before it ends, feet, where that is known in advance: what a straight still owes,
    /// or the arc that turns a turn's travel onto its facing (the turn angle left, in radians, times the radius). Null for a
    /// to-point or line move, which ends inside a window rather than at a distance. A step longer than this overshoots
    /// the move's end, so <see cref="Simulate"/> and the runtime cut the completing step to it.
    /// </summary>
    /// <param name="pose">The current pose.</param>
    /// <param name="move">The move being flown.</param>
    /// <param name="progress">The move's progress so far.</param>
    /// <param name="radiusFt">The turn radius, feet.</param>
    /// <returns>The distance left to the move's end, feet, never negative; null when the move does not end at a distance.</returns>
    public static double? DistanceToEndFt(PushbackPose pose, TugMove move, TugMoveProgress progress, double radiusFt) =>
        move.Shape switch
        {
            TugMoveShape.Straight => Math.Max(0.0, move.StraightDistanceFt - progress.DistanceFt),
            TugMoveShape.TurnTo => AbsDiffDeg(pose.TravelTrueDeg(move.Kind), PushbackPose.FlipForKind(move.FacingTrueDeg, move.Kind))
                * DegToRad
                * radiusFt,
            _ => null,
        };

    /// <summary>
    /// Moves the reference point one step along the arc that turns the pose's direction of travel onto
    /// <paramref name="travelTrueDeg"/> — the step's length along the arc's chord (<see cref="ChordTravelDeg"/>) — and
    /// lines the body up with the new travel. A step that does not turn moves along the travel itself.
    /// </summary>
    /// <param name="pose">The current pose.</param>
    /// <param name="move">The move being flown (its kind sets which end of the body leads).</param>
    /// <param name="travelTrueDeg">The direction of travel at the end of the step (<see cref="SteerTravel"/>), degrees true.</param>
    /// <param name="stepFt">The step length, feet.</param>
    /// <returns>The new pose: nose on the travel for a pull, on its reciprocal for a push.</returns>
    public static PushbackPose Advance(PushbackPose pose, TugMove move, double travelTrueDeg, double stepFt)
    {
        double chordDeg = ChordTravelDeg(pose.TravelTrueDeg(move.Kind), travelTrueDeg);
        LatLon position = GeoMath.ProjectPoint(pose.Position, new TrueHeading(chordDeg), stepFt / GeoMath.FeetPerNm);
        return new PushbackPose(position, PushbackPose.FlipForKind(travelTrueDeg, move.Kind));
    }

    /// <summary>
    /// The direction a step's arc moves the reference point along: the chord's, halfway between the travel the step starts
    /// on and the one it ends on (<c>ψ0 + Δψ/2</c>, the shorter way round). A step that turns by no more than floating-point
    /// slack answers the end travel itself, so a straight leg moves exactly as it is steered.
    /// </summary>
    /// <param name="fromTravelDeg">The direction of travel the step starts on, degrees true.</param>
    /// <param name="toTravelDeg">The direction of travel the step ends on, degrees true.</param>
    /// <returns>The chord's direction, degrees true in [0, 360).</returns>
    public static double ChordTravelDeg(double fromTravelDeg, double toTravelDeg)
    {
        double turnDeg = new TrueHeading(fromTravelDeg).SignedAngleTo(new TrueHeading(toTravelDeg));
        return Math.Abs(turnDeg) <= StraightTurnSlackDeg ? toTravelDeg : new TrueHeading(fromTravelDeg + (turnDeg / 2.0)).Degrees;
    }

    /// <summary>
    /// Adds a step to a move's progress: the distance, the direction of travel the pose now has, the largest travel deviation
    /// from the start, and — for a line move — the capture latch (within 1 ft of the line and 1° of its direction).
    /// </summary>
    /// <param name="progress">The progress before the step.</param>
    /// <param name="pose">The pose after the step.</param>
    /// <param name="move">The move being flown.</param>
    /// <param name="stepFt">The step length, feet.</param>
    /// <returns>The progress after the step.</returns>
    public static TugMoveProgress Record(TugMoveProgress progress, PushbackPose pose, TugMove move, double stepFt)
    {
        double travelDeg = pose.TravelTrueDeg(move.Kind);
        double deviationDeg = AbsDiffDeg(travelDeg, progress.StartTravelTrueDeg);
        bool captured = progress.Captured || ((move.Shape == TugMoveShape.ViaLine) && IsOnLine(pose, move));
        return progress with
        {
            DistanceFt = progress.DistanceFt + stepFt,
            Captured = captured,
            MaxTravelDeviationDeg = Math.Max(progress.MaxTravelDeviationDeg, deviationDeg),
            TravelTrueDeg = travelDeg,
        };
    }

    /// <summary>
    /// Whether a move has finished — only ever on a grid point, never part-way through a grid step (<see cref="Fly"/>): a
    /// straight has covered its distance (less floating-point slack, <see cref="EndSlackFt"/>); a to-point is within 1 ft of
    /// its point, or
    /// within 3 ft with the point abeam or behind the direction of travel; a floating line move has captured; a line
    /// move with a stop has captured <em>and</em> reached the stop's along-line position less 1 ft — one that reaches
    /// the stop first carries on until it captures, one that captures first carries on along the line to the stop; a
    /// turn has the nose on its facing (within floating-point slack, <see cref="FacingToleranceDeg"/>).
    /// </summary>
    /// <param name="pose">The current pose.</param>
    /// <param name="move">The move being flown.</param>
    /// <param name="progress">The move's progress.</param>
    /// <returns>True when the move is done.</returns>
    public static bool IsComplete(PushbackPose pose, TugMove move, TugMoveProgress progress) =>
        (progress.Step is not { IsFinished: false }) && IsCompleteAtGridPoint(pose, move, progress);

    private static bool IsCompleteAtGridPoint(PushbackPose pose, TugMove move, TugMoveProgress progress) =>
        move.Shape switch
        {
            TugMoveShape.Straight => progress.DistanceFt >= (move.StraightDistanceFt - EndSlackFt),
            TugMoveShape.ToPoint => HasReachedPoint(pose, move),
            TugMoveShape.ViaLine => progress.Captured
                && ((move.StopAt is not { } stop) || (AlongLineFt(pose.Position, stop, move) >= -StopToleranceFt)),
            TugMoveShape.TurnTo => AbsDiffDeg(pose.NoseTrueDeg, move.FacingTrueDeg) <= FacingToleranceDeg,
            _ => throw new ArgumentOutOfRangeException(nameof(move), move.Shape, "Unknown tug move shape"),
        };

    /// <summary>
    /// Flies a move on along its fixed grid by <paramref name="distanceFt"/>, the way the runtime moves a sub-tick at a time:
    /// each grid step is steered from the grid point it begins at, exactly as <see cref="Simulate"/> steers it at
    /// <see cref="GridStepFt"/> (cut where it completes a straight or a turn), and a distance that ends part-way through a
    /// step ends on that step's arc. The planner and the runtime therefore fly the same path whatever the sub-ticks, and a
    /// move completes only on a grid point. Stops early once the move is complete.
    /// </summary>
    /// <param name="pose">The live pose; used only to begin the first grid step when the move has none.</param>
    /// <param name="move">The move being flown.</param>
    /// <param name="progress">The move's progress so far.</param>
    /// <param name="radiusFt">The turn radius, feet.</param>
    /// <param name="distanceFt">How far to fly, feet.</param>
    /// <returns>
    /// The pose and progress after flying, and how much of <paramref name="distanceFt"/> was left unflown because the move
    /// completed first, feet: what a move that runs on carries into the next one.
    /// </returns>
    public static (PushbackPose Pose, TugMoveProgress Progress, double UnflownFt) Fly(
        PushbackPose pose,
        TugMove move,
        TugMoveProgress progress,
        double radiusFt,
        double distanceFt
    )
    {
        PushbackPose at = CursorPose(pose, move, progress);
        double leftFt = distanceFt;
        while ((leftFt > FlySlackFt) && !IsComplete(at, move, progress))
        {
            TugGridStep step = progress.Step is { IsFinished: false } inFlight ? inFlight : BeginGridStep(at, move, progress, radiusFt);
            double roomFt = step.LengthFt - step.DoneFt;
            bool finishes = leftFt >= (roomFt - FlySlackFt);
            (at, progress) = FlyAlong(step, move, progress, finishes ? roomFt : leftFt, finishes);
            leftFt = finishes ? leftFt - roomFt : 0.0;
        }

        return (at, progress, Math.Max(0.0, leftFt));
    }

    /// <summary>
    /// How far the move has left to the grid point it completes on, feet, when that is no further than
    /// <paramref name="withinFt"/>; null otherwise. Looks ahead grid step by grid step (<see cref="Fly"/>), so the runtime
    /// can land the sub-tick that reaches it exactly on it.
    /// </summary>
    /// <param name="pose">The live pose (<see cref="Fly"/>).</param>
    /// <param name="move">The move being flown.</param>
    /// <param name="progress">The move's progress so far.</param>
    /// <param name="radiusFt">The turn radius, feet.</param>
    /// <param name="withinFt">How far ahead to look, feet.</param>
    /// <returns>The distance to the completing grid point, feet, or null when it lies further than <paramref name="withinFt"/>.</returns>
    public static double? DistanceToCompletionFt(PushbackPose pose, TugMove move, TugMoveProgress progress, double radiusFt, double withinFt)
    {
        PushbackPose at = CursorPose(pose, move, progress);
        double aheadFt = 0.0;
        while (!IsComplete(at, move, progress))
        {
            TugGridStep step = progress.Step is { IsFinished: false } inFlight ? inFlight : BeginGridStep(at, move, progress, radiusFt);
            double roomFt = step.LengthFt - step.DoneFt;
            if ((aheadFt + roomFt) > (withinFt + FlySlackFt))
            {
                return null;
            }

            (at, progress) = FlyAlong(step, move, progress, roomFt, finishes: true);
            aheadFt += roomFt;
        }

        return aheadFt;
    }

    /// <summary>
    /// The pose and progress at the end of the grid step the move is part-way through — the grid point the planner's path
    /// passes next — or the given ones when the move is on a grid point.
    /// </summary>
    /// <param name="pose">The live pose, returned as it is on a grid point.</param>
    /// <param name="move">The move being flown.</param>
    /// <param name="progress">The move's progress so far.</param>
    /// <returns>The next grid point's pose and progress, and how far ahead of the move it is, feet.</returns>
    public static (PushbackPose Pose, TugMoveProgress Progress, double AheadFt) ToGridPoint(PushbackPose pose, TugMove move, TugMoveProgress progress)
    {
        if (progress.Step is not { IsFinished: false } step)
        {
            return (CursorPose(pose, move, progress), progress, 0.0);
        }

        double roomFt = step.LengthFt - step.DoneFt;
        (PushbackPose end, TugMoveProgress after) = FlyAlong(step, move, progress, roomFt, finishes: true);
        return (end, after, roomFt);
    }

    /// <summary>
    /// Where the move's grid has it: the live pose before its first grid step, else the point its grid step has reached
    /// (on the step's arc, or the step's end once it is flown).
    /// </summary>
    private static PushbackPose CursorPose(PushbackPose pose, TugMove move, TugMoveProgress progress) =>
        progress.Step is { } step ? PoseAlong(step, move, step.DoneFt) : pose;

    /// <summary>
    /// Begins a grid step at a grid point: as long as the grid step, or what is left of a straight or a turn, and steered
    /// as <see cref="Simulate"/> steers its step from there.
    /// </summary>
    private static TugGridStep BeginGridStep(PushbackPose at, TugMove move, TugMoveProgress progress, double radiusFt)
    {
        double lengthFt = Math.Min(GridStepFt, DistanceToEndFt(at, move, progress, radiusFt) ?? GridStepFt);
        double travelDeg = SteerTravel(at, move, progress, radiusFt, lengthFt);
        return new TugGridStep(at, travelDeg, lengthFt, 0.0, progress.DistanceFt);
    }

    /// <summary>
    /// Flies <paramref name="flyFt"/> on along a grid step. One that finishes the step lands on its end as
    /// <see cref="Advance"/> and <see cref="Record"/> put it — the planner's grid point, to the bit — and records the step;
    /// one that stops short moves the distance on along the step's arc and the capture and deviation wait for its end.
    /// </summary>
    private static (PushbackPose Pose, TugMoveProgress Progress) FlyAlong(
        TugGridStep step,
        TugMove move,
        TugMoveProgress progress,
        double flyFt,
        bool finishes
    )
    {
        if (finishes)
        {
            PushbackPose end = Advance(step.From, move, step.ToTravelTrueDeg, step.LengthFt);
            TugMoveProgress recorded = Record(progress with { DistanceFt = step.StartDistanceFt }, end, move, step.LengthFt);
            return (end, recorded with { Step = step with { DoneFt = step.LengthFt } });
        }

        double doneFt = step.DoneFt + flyFt;
        PushbackPose along = PoseAlong(step, move, doneFt);
        return (
            along,
            progress with
            {
                DistanceFt = step.StartDistanceFt + doneFt,
                TravelTrueDeg = along.TravelTrueDeg(move.Kind),
                Step = step with { DoneFt = doneFt },
            }
        );
    }

    /// <summary>
    /// The pose <paramref name="alongFt"/> along a grid step's arc: the travel turned by that share of the step's turn, the
    /// reference point moved along the chord of the arc flown so far (<see cref="ChordTravelDeg"/>). At the step's end it is
    /// <see cref="Advance"/>'s pose.
    /// </summary>
    private static PushbackPose PoseAlong(TugGridStep step, TugMove move, double alongFt)
    {
        if (alongFt >= step.LengthFt)
        {
            return Advance(step.From, move, step.ToTravelTrueDeg, step.LengthFt);
        }

        double fromDeg = step.From.TravelTrueDeg(move.Kind);
        double turnDeg = new TrueHeading(fromDeg).SignedAngleTo(new TrueHeading(step.ToTravelTrueDeg));
        double travelDeg = new TrueHeading(fromDeg + (turnDeg * (alongFt / step.LengthFt))).Degrees;
        double chordDeg = ChordTravelDeg(fromDeg, travelDeg);
        LatLon position = GeoMath.ProjectPoint(step.From.Position, new TrueHeading(chordDeg), alongFt / GeoMath.FeetPerNm);
        return new PushbackPose(position, PushbackPose.FlipForKind(travelDeg, move.Kind));
    }

    /// <summary>
    /// Flies the moves in order with fixed-length steps, each from the previous one's end pose; the step that completes a
    /// straight or a turn is cut to what is left of it (<see cref="DistanceToEndFt"/>), so the move ends exactly on its end.
    /// A move that travels
    /// past its budget — a straight's distance + 1 ft; a turn's 2πR + 50 ft; otherwise max(3 × the direct distance to
    /// the point, the stop or the line, 600 ft) — is reported not completed, and every later move is skipped.
    /// </summary>
    /// <param name="start">The pose before the first move.</param>
    /// <param name="moves">The moves, in order.</param>
    /// <param name="footprint">The aircraft's dimensions; they set the turn radius.</param>
    /// <param name="stepFt">The step length, feet; must be positive.</param>
    /// <returns>One trace per move, and the end pose.</returns>
    public static TugSimulation Simulate(PushbackPose start, IReadOnlyList<TugMove> moves, AircraftFootprint footprint, double stepFt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepFt);
        var traces = new List<TugMoveTrace>(moves.Count);
        PushbackPose pose = start;
        bool flyable = true;
        foreach (TugMove move in moves)
        {
            TugMoveTrace trace = flyable ? SimulateMove(pose, move, footprint, stepFt) : SkippedTrace(pose, move);
            traces.Add(trace);
            pose = trace.End;
            flyable = trace.Completed;
        }

        return new TugSimulation { Moves = traces, End = pose };
    }

    private static TugMoveTrace SimulateMove(PushbackPose start, TugMove move, AircraftFootprint footprint, double stepFt)
    {
        double radiusFt = TurnRadiusFt(footprint, move.Tight);
        double budgetFt = TravelBudgetFt(start, move, radiusFt);
        var progress = TugMoveProgress.Begin(start, move);
        PushbackPose pose = start;
        var samples = new List<PushbackPose>(SampleCapacity(budgetFt, stepFt)) { start };
        double sinceSampleFt = 0.0;
        bool completed = IsComplete(pose, move, progress);
        while (!completed && (progress.DistanceFt <= budgetFt))
        {
            double thisStepFt = Math.Min(stepFt, DistanceToEndFt(pose, move, progress, radiusFt) ?? stepFt);
            double travelDeg = SteerTravel(pose, move, progress, radiusFt, thisStepFt);
            pose = Advance(pose, move, travelDeg, thisStepFt);
            progress = Record(progress, pose, move, thisStepFt);
            completed = IsComplete(pose, move, progress);
            sinceSampleFt += thisStepFt;
            if (sinceSampleFt >= (SampleSpacingFt - SampleSpacingSlackFt))
            {
                samples.Add(pose);
                sinceSampleFt = 0.0;
            }
        }

        if (sinceSampleFt > 0.0)
        {
            samples.Add(pose);
        }

        if (!completed)
        {
            Log.TugMoveUnflyableTravelledFtPast(move.Kind, move.Shape, progress.DistanceFt, budgetFt, radiusFt);
        }

        bool isLine = move.Shape == TugMoveShape.ViaLine;
        return new TugMoveTrace
        {
            Move = move,
            Samples = samples,
            Completed = completed,
            PathLengthFt = progress.DistanceFt,
            MaxTravelDeviationDeg = progress.MaxTravelDeviationDeg,
            End = pose,
            EndCrossTrackFt = isLine ? CrossTrackFt(pose.Position, move) : null,
            EndLineTravelErrorDeg = isLine ? AbsDiffDeg(pose.TravelTrueDeg(move.Kind), move.LineTravelTrueDeg) : null,
            EndOvershootFt = (isLine && (move.StopAt is { } stop)) ? AlongLineFt(pose.Position, stop, move) : null,
        };
    }

    /// <summary>
    /// How many samples a move flown up to <paramref name="budgetFt"/> can record: the start, one per sample spacing (or
    /// per step, when a step is longer), the step past the budget and the end pose. Capped, so a far goal cannot reserve
    /// a large list up front, and at least one, so a negative budget (a straight of negative distance) still holds the start.
    /// </summary>
    private static int SampleCapacity(double budgetFt, double stepFt)
    {
        const int MaxCapacity = 1024;
        double perSampleFt = Math.Max(stepFt, SampleSpacingFt - SampleSpacingSlackFt);
        double samples = (budgetFt / perSampleFt) + 3.0;
        if (!(samples >= 1.0))
        {
            return 1;
        }

        return samples < MaxCapacity ? (int)samples : MaxCapacity;
    }

    private static TugMoveTrace SkippedTrace(PushbackPose pose, TugMove move) =>
        new()
        {
            Move = move,
            Samples = [],
            Completed = false,
            PathLengthFt = 0.0,
            MaxTravelDeviationDeg = 0.0,
            End = pose,
            EndCrossTrackFt = null,
            EndLineTravelErrorDeg = null,
            EndOvershootFt = null,
        };

    private static double TravelBudgetFt(PushbackPose start, TugMove move, double radiusFt) =>
        move.Shape switch
        {
            TugMoveShape.Straight => move.StraightDistanceFt + StraightBudgetSlackFt,
            TugMoveShape.TurnTo => (2.0 * Math.PI * radiusFt) + TurnBudgetSlackFt,
            TugMoveShape.ToPoint => ReachBudgetFt(FeetBetween(start.Position, move.Point)),
            TugMoveShape.ViaLine => ReachBudgetFt(
                move.StopAt is { } stop ? FeetBetween(start.Position, stop) : Math.Abs(CrossTrackFt(start.Position, move))
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(move), move.Shape, "Unknown tug move shape"),
        };

    private static double ReachBudgetFt(double directFt) => Math.Max(ReachBudgetFactor * directFt, MinReachBudgetFt);

    /// <summary>
    /// The direction of travel the move is steering for, before the curvature limit: the start travel (straight),
    /// the bearing to the point (to-point), the roll-out law (line), or the travel that puts the nose on the
    /// facing (turn). <see cref="SteerTravel"/> turns toward it by at most one step's curvature.
    /// </summary>
    /// <param name="pose">The current pose.</param>
    /// <param name="move">The move being flown.</param>
    /// <param name="progress">The move's progress so far.</param>
    /// <param name="radiusFt">The turn radius, feet; sets a line capture's roll-out.</param>
    /// <returns>The commanded direction of travel, degrees true.</returns>
    public static double CommandedTravelDeg(PushbackPose pose, TugMove move, TugMoveProgress progress, double radiusFt) =>
        move.Shape switch
        {
            TugMoveShape.Straight => progress.StartTravelTrueDeg,
            TugMoveShape.ToPoint => GeoMath.BearingTo(pose.Position, move.Point),
            TugMoveShape.ViaLine => LineGuidanceDeg(pose, move, radiusFt),
            TugMoveShape.TurnTo => PushbackPose.FlipForKind(move.FacingTrueDeg, move.Kind),
            _ => throw new ArgumentOutOfRangeException(nameof(move), move.Shape, "Unknown tug move shape"),
        };

    /// <summary>
    /// The roll-out law: the line direction turned toward the line by the intercept angle for the cross-track,
    /// blended linearly to zero within <see cref="LineBlendFt"/> of the line.
    /// </summary>
    private static double LineGuidanceDeg(PushbackPose pose, TugMove move, double radiusFt)
    {
        double crossFt = CrossTrackFt(pose.Position, move);
        double offLineFt = Math.Abs(crossFt);
        double rolloutFt = RolloutMarginRadii * radiusFt;
        double interceptDeg =
            offLineFt < LineBlendFt ? InterceptDeg(LineBlendFt, rolloutFt) * (offLineFt / LineBlendFt) : InterceptDeg(offLineFt, rolloutFt);
        return new TrueHeading(move.LineTravelTrueDeg - (Math.Sign(crossFt) * interceptDeg)).Degrees;
    }

    /// <summary>
    /// The largest intercept angle from which one arc of radius <paramref name="rolloutFt"/> still rolls out onto the
    /// line: 90° at or beyond one roll-out radius off it, else <c>acos(1 − offLine / rolloutFt)</c>.
    /// </summary>
    private static double InterceptDeg(double offLineFt, double rolloutFt) =>
        offLineFt >= rolloutFt ? MaxInterceptDeg : Math.Acos(1.0 - (offLineFt / rolloutFt)) * RadToDeg;

    private static bool HasReachedPoint(PushbackPose pose, TugMove move)
    {
        double offFt = FeetBetween(pose.Position, move.Point);
        if (offFt <= StopToleranceFt)
        {
            return true;
        }

        double aheadFt = GeoMath.AlongTrackDistanceNm(move.Point, pose.Position, new TrueHeading(pose.TravelTrueDeg(move.Kind))) * GeoMath.FeetPerNm;
        return (offFt <= PassedPointToleranceFt) && (aheadFt <= 0.0);
    }

    private static bool IsOnLine(PushbackPose pose, TugMove move) =>
        (Math.Abs(CrossTrackFt(pose.Position, move)) <= CaptureCrossTrackFt)
        && (AbsDiffDeg(pose.TravelTrueDeg(move.Kind), move.LineTravelTrueDeg) <= CaptureTravelErrorDeg);

    private static double FallbackRadiusFt(AircraftCategory category) =>
        category switch
        {
            AircraftCategory.Jet => 50.0,
            AircraftCategory.Turboprop => 30.0,
            AircraftCategory.Piston => 7.0,
            AircraftCategory.Helicopter => 10.0,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown aircraft category"),
        };

    private static double CrossTrackFt(LatLon point, TugMove move) =>
        GeoMath.SignedCrossTrackDistanceNm(point, move.Point, new TrueHeading(move.LineTravelTrueDeg)) * GeoMath.FeetPerNm;

    private static double AlongLineFt(LatLon point, LatLon reference, TugMove move) =>
        GeoMath.AlongTrackDistanceNm(point, reference, new TrueHeading(move.LineTravelTrueDeg)) * GeoMath.FeetPerNm;

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    private static double AbsDiffDeg(double a, double b) => new TrueHeading(a).AbsAngleTo(new TrueHeading(b));
}

internal static partial class TugKinematicsLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Tug {Kind} {Shape} move unflyable: travelled {DistanceFt:F0} ft past its {BudgetFt:F0} ft budget (R={RadiusFt:F1} ft)"
    )]
    internal static partial void TugMoveUnflyableTravelledFtPast(
        this ILogger logger,
        PushbackLegKind kind,
        TugMoveShape shape,
        double distanceFt,
        double budgetFt,
        double radiusFt
    );
}
