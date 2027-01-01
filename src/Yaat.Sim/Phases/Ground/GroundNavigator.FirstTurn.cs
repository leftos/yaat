using Microsoft.Extensions.Logging.Abstractions;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Where a dry run of the navigator's first turn starts: the aircraft's pose, its type and the airport.</summary>
/// <param name="Position">Where the aircraft stands.</param>
/// <param name="HeadingTrueDeg">Its nose heading, degrees true.</param>
/// <param name="AircraftType">Its ICAO type.</param>
/// <param name="Category">Its performance category.</param>
/// <param name="Layout">The airport's ground layout.</param>
internal readonly record struct FirstTurnStart(
    LatLon Position,
    double HeadingTrueDeg,
    string AircraftType,
    AircraftCategory Category,
    AirportGroundLayout Layout
)
{
    /// <summary>
    /// How the aircraft turns. The pieces <see cref="GroundNavigator.FirstTurnFrom"/> reads are laid alike under either model, so
    /// a start from rest leaves it out.
    /// </summary>
    public TurnModel TurnModel { get; init; }

    /// <summary>The yaw rate it carries, signed degrees per second (<see cref="AircraftState.AppliedTurnRateDegPerSec"/>).</summary>
    public double? YawRateDegPerSec { get; init; }

    /// <summary>
    /// What it steers and drives at now, read and never written; null at rest. The navigator publishes neither on the sub-tick it
    /// arrives at a node, so until the next one the aircraft goes on toward these.
    /// </summary>
    public ControlTargets? Targets { get; init; }

    /// <summary>
    /// The taxi phase's plain speed cap for the segment it is on (<see cref="TaxiingPhase.SegmentPace"/>), knots; null flies the
    /// navigator's own. The navigator's may be a passing cap near a hold, at which a dry run would creep.
    /// </summary>
    public double? TaxiCapKts { get; init; }
}

/// <summary>The first turn the navigator lays for a route from rest, as <see cref="GroundNavigator.FirstTurnFrom"/> reads it.</summary>
/// <param name="Brake">The brake leg before a turn about, or null.</param>
/// <param name="Turn">The slow turn it plays first, or null when it lays none.</param>
/// <param name="PendingReversal">The reversal arc held while a taxiway turn about's jog plays, or null.</param>
/// <param name="HeldUnable">Whether it holds for want of room to turn about.</param>
internal sealed record FlownFirstTurn(
    GroundNavigator.TurnAboutBrakeLeg? Brake,
    PathPrimitiveSlowTurn? Turn,
    PathPrimitiveSlowTurn? PendingReversal,
    bool HeldUnable
);

/// <summary>One pose of a pursuit head (<see cref="GroundNavigator.PursuitHeadFrom"/>), after one engine sub-tick.</summary>
/// <param name="Position">Where the throwaway aircraft stands.</param>
/// <param name="HeadingTrueDeg">Its nose heading, degrees true.</param>
/// <param name="AlongFt">How far it has rolled from the start, feet.</param>
internal readonly record struct PursuitPose(LatLon Position, double HeadingTrueDeg, double AlongFt);

/// <summary>The path a navigator flies from a pose, as <see cref="GroundNavigator.PursuitHeadFrom"/> ticks it out.</summary>
/// <param name="Poses">The poses after each sub-tick, in the order flown.</param>
/// <param name="EndSegmentIndex">The route segment the head ends on, or the route's segment count when it ran out of route.</param>
internal sealed record PursuitHead(IReadOnlyList<PursuitPose> Poses, int EndSegmentIndex);

/// <summary>A dry run of the navigator's own segment set-up, for judges that must see the turn it will fly.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>Whether the navigator holds the aircraft for want of room to turn about (<see cref="_turnAboutHold"/>).</summary>
    internal bool HoldsUnableToTurnAbout => _turnAboutHold is not null;

    /// <summary>How many dry runs (<see cref="FirstTurnFrom"/>) this thread is inside.</summary>
    [ThreadStatic]
    private static int _dryRunDepth;

    /// <summary>
    /// Whether this thread is inside a dry run: the navigator then logs nothing, and the turn-about fit spends no
    /// once-per-type warning (<see cref="TurnAboutFit"/>).
    /// </summary>
    internal static bool InDryRun => _dryRunDepth > 0;

    /// <summary>
    /// The first turn a navigator lays for <paramref name="route"/> from an aircraft at rest at <paramref name="start"/>: a throwaway
    /// aircraft, context and navigator run <see cref="SetupSegment"/> on the route's current segment, so no shared state is
    /// touched and the route's segment index does not move. The thread is in a dry run meanwhile (<see cref="InDryRun"/>), so
    /// nothing is logged under the throwaway callsign and no once-per-type warning is spent; it leaves the dry run however
    /// the set-up ends.
    /// </summary>
    /// <param name="route">The route the aircraft would taxi.</param>
    /// <param name="start">Where it starts.</param>
    /// <returns>The pieces the set-up laid.</returns>
    internal static FlownFirstTurn FirstTurnFrom(TaxiRoute route, FirstTurnStart start)
    {
        _dryRunDepth++;
        try
        {
            return DryRunSetup(route, start);
        }
        finally
        {
            _dryRunDepth--;
        }
    }

    /// <summary>The set-up <see cref="FirstTurnFrom"/> runs inside its dry run.</summary>
    private static FlownFirstTurn DryRunSetup(TaxiRoute route, FirstTurnStart start)
    {
        PhaseContext ctx = ThrowawayContext(start, deltaSeconds: 0);
        var navigator = new GroundNavigator { _isDryRun = true };
        navigator.SetupSegment(route, ctx, _ => false);
        return new FlownFirstTurn(
            navigator.TurnAboutBrake,
            navigator.CurrentSlowTurn,
            navigator.PendingTurnAboutArc,
            navigator.HoldsUnableToTurnAbout
        );
    }

    /// <summary>A throwaway aircraft at rest at <paramref name="start"/> and the context a navigator ticks it in.</summary>
    private static PhaseContext ThrowawayContext(FirstTurnStart start, double deltaSeconds)
    {
        var aircraft = new AircraftState
        {
            Callsign = "TAXIOUT-CHECK",
            AircraftType = start.AircraftType,
            Position = start.Position,
            TrueHeading = new TrueHeading(start.HeadingTrueDeg),
            IndicatedAirspeed = 0,
            IsOnGround = true,
            TurnModel = start.TurnModel,
            AppliedTurnRateDegPerSec = start.YawRateDegPerSec,
        };
        if (start.Targets is { } live)
        {
            aircraft.Targets.TargetTrueHeading = live.TargetTrueHeading;
            aircraft.Targets.TargetSpeed = live.TargetSpeed;
            aircraft.Targets.DesiredAccelRate = live.DesiredAccelRate;
            aircraft.Targets.DesiredDecelRate = live.DesiredDecelRate;
            aircraft.Targets.TurnRateOverride = live.TurnRateOverride;
        }

        var ctx = new PhaseContext
        {
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = start.Category,
            DeltaSeconds = deltaSeconds,
            GroundLayout = start.Layout,
            ActiveRunways = ActiveRunways.Empty,
            Logger = NullLogger.Instance,
            TurnModel = start.TurnModel,
        };
        return ctx;
    }

    /// <summary>The engine's own physics update of a dry run's throwaway aircraft, under the turn model its live aircraft flies.</summary>
    private static void MoveThrowaway(PhaseContext ctx) =>
        FlightPhysics.Update(
            ctx.Aircraft,
            ctx.DeltaSeconds,
            aircraftLookup: null,
            weather: null,
            simTimeSeconds: 0,
            PhysicsTickOptions.Default with
            {
                TurnModel = ctx.TurnModel,
            }
        );

    /// <summary>How close (deg) to a straight's bearing the pursuit head's nose must come before the head ends.</summary>
    internal const double PursuitHeadAlignedDeg = 1.0;

    /// <summary>A sub-tick that rolls the pursuit head less than this, feet, leaves it standing.</summary>
    private const double PursuitHeadStillFt = 0.001;

    /// <summary>
    /// How many sub-ticks running the pursuit head may stand before it ends there: 2 s, longer than an aircraft setting off from
    /// rest stands, so what ends is one stopped at a hold short it is not cleared past.
    /// </summary>
    private const int PursuitHeadStillSubTicks = 2 * SimulationEngine.PhysicsSubTickRate;

    /// <summary>
    /// The path this navigator flies along <paramref name="route"/> from <paramref name="start"/>, out to <paramref name="maxFt"/>:
    /// a throwaway aircraft and context (as <see cref="FirstTurnFrom"/> builds them) and a copy of this navigator restored from its
    /// snapshot (<see cref="ToSnapshot"/>, <see cref="FromSnapshot"/>, so it resumes the primitive it plays, its line anchor and
    /// playback, as a restored session does), set up on the route's current segment and ticked one engine sub-tick (<see
    /// cref="SimulationEngine.PhysicsSubTickRate"/>) at a time under the taxi phase's plain cap
    /// (<see cref="FirstTurnStart.TaxiCapKts"/>), the navigator's steering (pure pursuit on a straight, the curve or slow turn it
    /// plays) moved by the engine's own physics update
    /// (<see cref="FlightPhysics.Update(AircraftState, double, Func{string, AircraftState?}?, WeatherProfile?, double, PhysicsTickOptions)"/>
    /// under the live aircraft's turn model, from the yaw rate it carries), its speed left to that update from
    /// <paramref name="groundSpeedKts"/>: it accelerates or brakes to the speed the navigator publishes, and no detector limit is
    /// part of it. Each arrival advances a copy of the route, so the route itself does not move. The head
    /// ends once it has covered <paramref name="headFt"/> with its nose within <see cref="PursuitHeadAlignedDeg"/> of the straight it
    /// flies there and, once it has turned through a route node (a node whose segments meet more than
    /// <see cref="NearCollinearAngleDeg"/> off straight), no such node next (a head inside a turn at that distance flies the turn
    /// out, and one that ended sooner, on a short straight between two bends, would leave the second bend to the route's own
    /// corners, which the aircraft does not fly), when the route runs out, once it stands at a hold short, or at <paramref
    /// name="maxFt"/>. The thread is
    /// in a dry run meanwhile (<see cref="InDryRun"/>).
    /// </summary>
    /// <param name="route">The route the aircraft taxies.</param>
    /// <param name="start">Where it stands now.</param>
    /// <param name="groundSpeedKts">Its ground speed now, knots.</param>
    /// <param name="headFt">How far to fly a head that is in no turn, feet.</param>
    /// <param name="maxFt">How far to fly the head at most, feet.</param>
    /// <returns>The poses flown and the segment the head ends on.</returns>
    internal PursuitHead PursuitHeadFrom(TaxiRoute route, FirstTurnStart start, double groundSpeedKts, double headFt, double maxFt)
    {
        _dryRunDepth++;
        try
        {
            return DryRunPursuit(ThrowawayCopy(start), DryRunCopyOf(route), start, (groundSpeedKts, headFt, maxFt));
        }
        finally
        {
            _dryRunDepth--;
        }
    }

    /// <summary>
    /// The path this navigator flies through the turn about it plays now (<see cref="PlaysTurnAbout"/>: its brake leg, its
    /// current slow turn, the reversal waiting behind a jog), from <paramref name="start"/>: a throwaway aircraft, context and
    /// copy of this navigator, as <see cref="PursuitHeadFrom"/> builds them, ticked one engine sub-tick at a time and moved by the
    /// engine's physics update, with the throwaway's speed left to that update from <paramref name="groundSpeedKts"/> (it
    /// accelerates or brakes to the speed the navigator publishes, as the live aircraft does). The head ends once no turn-about
    /// piece plays, on an arrival, or at <paramref name="maxFt"/>; the route itself does not move. The thread is in a dry run
    /// meanwhile (<see cref="InDryRun"/>).
    /// </summary>
    /// <param name="route">The route the aircraft taxies.</param>
    /// <param name="start">Where it stands now.</param>
    /// <param name="groundSpeedKts">Its ground speed now, knots.</param>
    /// <param name="maxFt">How far to fly the head at most, feet.</param>
    /// <returns>The poses flown after each sub-tick, in order.</returns>
    internal IReadOnlyList<PursuitPose> TurnAboutHeadFrom(TaxiRoute route, FirstTurnStart start, double groundSpeedKts, double maxFt)
    {
        _dryRunDepth++;
        try
        {
            return DryRunTurnAbout(ThrowawayCopy(start), DryRunCopyOf(route), start, (groundSpeedKts, maxFt));
        }
        finally
        {
            _dryRunDepth--;
        }
    }

    /// <summary>A copy of this navigator a dry run from <paramref name="start"/> may tick, restored from its snapshot.</summary>
    private GroundNavigator ThrowawayCopy(FirstTurnStart start)
    {
        GroundNavigator throwaway = FromSnapshot(ToSnapshot());
        throwaway._isDryRun = true;
        throwaway.MaxSpeedKts = start.TaxiCapKts ?? throwaway.MaxSpeedKts;
        return throwaway;
    }

    /// <summary>Whether the navigator plays a turn about: a brake leg, a slow turn, or a reversal waiting behind a jog.</summary>
    internal bool PlaysTurnAbout => (TurnAboutBrake is not null) || (CurrentSlowTurn is not null) || (PendingTurnAboutArc is not null);

    /// <summary>The ticking <see cref="TurnAboutHeadFrom"/> runs inside its dry run.</summary>
    private static List<PursuitPose> DryRunTurnAbout(
        GroundNavigator navigator,
        TaxiRoute route,
        FirstTurnStart start,
        (double SpeedKts, double MaxFt) run
    )
    {
        PhaseContext ctx = ThrowawayContext(start, 1.0 / SimulationEngine.PhysicsSubTickRate);
        ctx.Aircraft.IndicatedAirspeed = run.SpeedKts;
        navigator.SetupSegment(route, ctx, HoldShortClearedOn(route));
        var poses = new List<PursuitPose>();
        double alongFt = 0.0;
        while ((alongFt < run.MaxFt) && navigator.PlaysTurnAbout)
        {
            LatLon before = ctx.Aircraft.Position;
            bool isLastSegment = route.CurrentSegmentIndex + 1 >= route.Segments.Count;
            NavigatorResult result = navigator.Tick(ctx, isLastSegment, HoldShortClearedOn(route));
            MoveThrowaway(ctx);
            alongFt += GeoMath.DistanceNm(before, ctx.Aircraft.Position) * GeoMath.FeetPerNm;
            poses.Add(new PursuitPose(ctx.Aircraft.Position, ctx.Aircraft.TrueHeading.Degrees, alongFt));
            if (result == NavigatorResult.ArrivedAtNode)
            {
                break;
            }
        }

        return poses;
    }

    /// <summary>
    /// Whether this navigator is a dry run's throwaway (<see cref="PursuitHeadFrom"/>, <see cref="FirstTurnFrom"/>): its ticks then
    /// run no teleport check and no orbit guard, which judge and report the live aircraft's playback, not a prediction's.
    /// </summary>
    private bool _isDryRun;

    /// <summary>
    /// A copy of <paramref name="route"/> a dry run may advance and set up on: its own segment list (the segments themselves are
    /// immutable), its own copies of the hold-short points, and its own lists, so nothing the throwaway does reaches the
    /// live route.
    /// </summary>
    private static TaxiRoute DryRunCopyOf(TaxiRoute route) =>
        new()
        {
            Segments = [.. route.Segments],
            HoldShortPoints = [.. route.HoldShortPoints.Select(static hold => hold.Copy())],
            Warnings = [.. route.Warnings],
            ImpliedLanes = [.. route.ImpliedLanes],
            ClearanceTaxiways = route.ClearanceTaxiways is null ? null : [.. route.ClearanceTaxiways],
            MandatoryConnectorCount = route.MandatoryConnectorCount,
            ClearOfRunwayEnd = route.ClearOfRunwayEnd,
            DestinationParking = route.DestinationParking,
            DestinationSpot = route.DestinationSpot,
            DestinationParkingArea = route.DestinationParkingArea,
            SpotLineUpPullFromSegment = route.SpotLineUpPullFromSegment,
            TurnAboutShape = route.TurnAboutShape,
            TurnAboutTargetNodeId = route.TurnAboutTargetNodeId,
            CurrentSegmentIndex = route.CurrentSegmentIndex,
        };

    /// <summary>What one sub-tick of a pursuit head did.</summary>
    private enum PursuitStep
    {
        /// <summary>It rolled on along the segment it was on, or onto the next past a straight-through node.</summary>
        Rolled,

        /// <summary>It arrived at a node the route turns through and rolled on onto the next segment.</summary>
        TurnedThrough,

        /// <summary>It arrived at the route's last node, or at a hold short it is not cleared past: the head ends.</summary>
        Ended,
    }

    /// <summary>The ticking <see cref="PursuitHeadFrom"/> runs inside its dry run.</summary>
    private static PursuitHead DryRunPursuit(
        GroundNavigator navigator,
        TaxiRoute route,
        FirstTurnStart start,
        (double SpeedKts, double HeadFt, double MaxFt) run
    )
    {
        PhaseContext ctx = ThrowawayContext(start, 1.0 / SimulationEngine.PhysicsSubTickRate);
        ctx.Aircraft.IndicatedAirspeed = run.SpeedKts;
        navigator.SetupSegment(route, ctx, HoldShortClearedOn(route));
        var poses = new List<PursuitPose>();
        double alongFt = 0.0;
        bool turnedThrough = false;
        int stillSubTicks = 0;
        while ((alongFt < run.MaxFt) && (stillSubTicks < PursuitHeadStillSubTicks))
        {
            LatLon before = ctx.Aircraft.Position;
            PursuitStep step = StepPursuit(navigator, route, ctx);
            if (step == PursuitStep.Ended)
            {
                return new PursuitHead(poses, route.CurrentSegmentIndex);
            }

            turnedThrough |= step == PursuitStep.TurnedThrough;
            double rolledFt = GeoMath.DistanceNm(before, ctx.Aircraft.Position) * GeoMath.FeetPerNm;
            if (rolledFt < PursuitHeadStillFt)
            {
                stillSubTicks++;
                continue;
            }

            stillSubTicks = 0;
            alongFt += rolledFt;
            poses.Add(new PursuitPose(ctx.Aircraft.Position, ctx.Aircraft.TrueHeading.Degrees, alongFt));
            bool mayEnd = (alongFt >= run.HeadFt) && (!turnedThrough || RunsStraightThroughNextNode(route));
            if (mayEnd && navigator.IsAlignedOnStraight(ctx.Aircraft))
            {
                break;
            }
        }

        return new PursuitHead(poses, route.CurrentSegmentIndex);
    }

    /// <summary>
    /// One sub-tick of a pursuit head: the navigator ticks (an arrival short of the route's end advances the route's copy and sets
    /// up its next segment), then the engine's physics update moves the throwaway toward the speed the navigator published.
    /// </summary>
    private static PursuitStep StepPursuit(GroundNavigator navigator, TaxiRoute route, PhaseContext ctx)
    {
        bool isLastSegment = route.CurrentSegmentIndex + 1 >= route.Segments.Count;
        PursuitStep step = PursuitStep.Rolled;
        if (navigator.Tick(ctx, isLastSegment, HoldShortClearedOn(route)) == NavigatorResult.ArrivedAtNode)
        {
            if (isLastSegment || !HoldShortClearedOn(route)(navigator.TargetNodeId))
            {
                route.CurrentSegmentIndex++;
                return PursuitStep.Ended;
            }

            double inboundDeg = ChordBearingDeg(route.Segments[route.CurrentSegmentIndex]);
            route.CurrentSegmentIndex++;
            navigator.SetupSegment(route, ctx, HoldShortClearedOn(route));
            double turnDeg = Math.Abs(GeoMath.SignedBearingDifference(inboundDeg, ChordBearingDeg(route.Segments[route.CurrentSegmentIndex])));
            step = (turnDeg > NearCollinearAngleDeg) ? PursuitStep.TurnedThrough : PursuitStep.Rolled;
        }

        MoveThrowaway(ctx);
        return step;
    }

    /// <summary>Whether the hold-short at a node of <paramref name="route"/> is cleared, as the taxi phase reads it: no hold-short there, or
    /// cleared.</summary>
    private static Func<int, bool> HoldShortClearedOn(TaxiRoute route) =>
        nodeId => (route.HoldAtNextPass(nodeId) is not { } holdShort) || holdShort.IsCleared;

    /// <summary>
    /// Whether <paramref name="route"/>'s current segment is its last, or meets the next one within <see cref="NearCollinearAngleDeg"/>
    /// of straight: the head is on a straight run, not between the chords of a curve.
    /// </summary>
    private static bool RunsStraightThroughNextNode(TaxiRoute route)
    {
        int index = route.CurrentSegmentIndex;
        return (index + 1 >= route.Segments.Count)
            || (
                Math.Abs(GeoMath.SignedBearingDifference(ChordBearingDeg(route.Segments[index]), ChordBearingDeg(route.Segments[index + 1])))
                <= NearCollinearAngleDeg
            );
    }

    /// <summary>The bearing from a segment's from node to its to node, degrees true.</summary>
    private static double ChordBearingDeg(TaxiRouteSegment segment) =>
        GeoMath.BearingTo(segment.Edge.FromNode.Position, segment.Edge.ToNode.Position);

    /// <summary>Whether the navigator flies a straight (no entry alignment pending) with the nose within <see cref="PursuitHeadAlignedDeg"/> of
    /// it.</summary>
    private bool IsAlignedOnStraight(AircraftState aircraft) =>
        (_currentPrimitive is PathPrimitiveStraight straight)
        && !IsEntryAligning
        && (Math.Abs(GeoMath.SignedBearingDifference(aircraft.TrueHeading.Degrees, straight.BearingDeg)) <= PursuitHeadAlignedDeg);
}
