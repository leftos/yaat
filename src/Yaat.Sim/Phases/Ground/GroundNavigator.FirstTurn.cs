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
);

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
        };
        var ctx = new PhaseContext
        {
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = start.Category,
            DeltaSeconds = deltaSeconds,
            GroundLayout = start.Layout,
            ActiveRunways = ActiveRunways.Empty,
            Logger = NullLogger.Instance,
        };
        return ctx;
    }

    /// <summary>How close (deg) to a straight's bearing the pursuit head's nose must come before the head ends.</summary>
    internal const double PursuitHeadAlignedDeg = 1.0;

    /// <summary>
    /// The path this navigator flies along <paramref name="route"/> from <paramref name="start"/>, out to <paramref name="maxFt"/>:
    /// a throwaway aircraft and context (as <see cref="FirstTurnFrom"/> builds them) and a copy of this navigator restored from its
    /// snapshot (<see cref="ToSnapshot"/>, <see cref="FromSnapshot"/>, so it resumes the primitive it plays, its line anchor and
    /// playback, as a restored session does), set up on the route's current segment and ticked one engine sub-tick (<see
    /// cref="SimulationEngine.PhysicsSubTickRate"/>) at a time, the navigator's
    /// steering (pure pursuit on a straight, the curve or slow turn it plays) moved by the engine's own physics update
    /// (<see cref="FlightPhysics.Update(AircraftState, double, Func{string, AircraftState?}?, WeatherProfile?, double, PhysicsTickOptions)"/>
    /// at <see cref="PhysicsTickOptions.Default"/>), at <paramref name="groundSpeedKts"/> held constant and no slower than
    /// <see cref="ReacquireSpeedKts"/>. Each arrival advances a copy of the route, so the route itself does not move. The head
    /// ends once it has turned through a route node (a node whose segments meet more than <see cref="NearCollinearAngleDeg"/>
    /// off straight) and its nose is within <see cref="PursuitHeadAlignedDeg"/> of the straight it then flies, when the route
    /// runs out, or at <paramref name="maxFt"/>. The thread is in a dry run meanwhile (<see cref="InDryRun"/>).
    /// </summary>
    /// <param name="route">The route the aircraft taxies.</param>
    /// <param name="start">Where it stands now.</param>
    /// <param name="groundSpeedKts">Its ground speed now, knots.</param>
    /// <param name="maxFt">How far to fly the head at most, feet.</param>
    /// <returns>The poses flown and the segment the head ends on.</returns>
    internal PursuitHead PursuitHeadFrom(TaxiRoute route, FirstTurnStart start, double groundSpeedKts, double maxFt)
    {
        _dryRunDepth++;
        try
        {
            GroundNavigator throwaway = FromSnapshot(ToSnapshot());
            throwaway._isDryRun = true;
            return DryRunPursuit(throwaway, DryRunCopyOf(route), start, (Math.Max(groundSpeedKts, ReacquireSpeedKts), maxFt));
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
            GroundNavigator throwaway = FromSnapshot(ToSnapshot());
            throwaway._isDryRun = true;
            return DryRunTurnAbout(throwaway, DryRunCopyOf(route), start, (groundSpeedKts, maxFt));
        }
        finally
        {
            _dryRunDepth--;
        }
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
            FlightPhysics.Update(ctx.Aircraft, ctx.DeltaSeconds, aircraftLookup: null, weather: null, simTimeSeconds: 0, PhysicsTickOptions.Default);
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
    /// immutable), its own hold-short points copied field by field, and its own lists, so nothing the throwaway does reaches the
    /// live route.
    /// </summary>
    private static TaxiRoute DryRunCopyOf(TaxiRoute route) =>
        new()
        {
            Segments = [.. route.Segments],
            HoldShortPoints = [.. route.HoldShortPoints.Select(DryRunCopyOf)],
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

    /// <summary>A field-by-field copy of <paramref name="holdShort"/>.</summary>
    private static HoldShortPoint DryRunCopyOf(HoldShortPoint holdShort) =>
        new()
        {
            NodeId = holdShort.NodeId,
            Reason = holdShort.Reason,
            TargetName = holdShort.TargetName,
            IsCleared = holdShort.IsCleared,
            ClearedByAutoCross = holdShort.ClearedByAutoCross,
            RecrossesLandingRunway = holdShort.RecrossesLandingRunway,
            IsExpedited = holdShort.IsExpedited,
            Latitude = holdShort.Latitude,
            Longitude = holdShort.Longitude,
            Unable = holdShort.Unable,
            StopMoved = holdShort.StopMoved,
            WindowJudged = holdShort.WindowJudged,
            TailOverRunwayNodeId = holdShort.TailOverRunwayNodeId,
            EndsNoDestinationRoute = holdShort.EndsNoDestinationRoute,
        };

    /// <summary>What one sub-tick of a pursuit head did.</summary>
    private enum PursuitStep
    {
        /// <summary>It rolled on along the segment it was on, or onto the next past a straight-through node.</summary>
        Rolled,

        /// <summary>It arrived at a node the route turns through and rolled on onto the next segment.</summary>
        TurnedThrough,

        /// <summary>It arrived at the route's last node: the head ends.</summary>
        Ended,
    }

    /// <summary>The ticking <see cref="PursuitHeadFrom"/> runs inside its dry run.</summary>
    private static PursuitHead DryRunPursuit(GroundNavigator navigator, TaxiRoute route, FirstTurnStart start, (double SpeedKts, double MaxFt) run)
    {
        (double speedKts, double maxFt) = run;
        TaxiRoute copy = route;
        PhaseContext ctx = ThrowawayContext(start, 1.0 / SimulationEngine.PhysicsSubTickRate);
        ctx.Aircraft.IndicatedAirspeed = speedKts;
        navigator.SetupSegment(copy, ctx, HoldShortClearedOn(copy));
        var poses = new List<PursuitPose>();
        double alongFt = 0.0;
        bool turnedThrough = false;
        while (alongFt < maxFt)
        {
            LatLon before = ctx.Aircraft.Position;
            PursuitStep step = StepPursuit(navigator, copy, ctx, speedKts);
            if (step == PursuitStep.Ended)
            {
                return new PursuitHead(poses, copy.Segments.Count);
            }

            turnedThrough |= step == PursuitStep.TurnedThrough;
            alongFt += GeoMath.DistanceNm(before, ctx.Aircraft.Position) * GeoMath.FeetPerNm;
            poses.Add(new PursuitPose(ctx.Aircraft.Position, ctx.Aircraft.TrueHeading.Degrees, alongFt));
            if (turnedThrough && navigator.IsAlignedOnStraight(ctx.Aircraft) && RunsStraightThroughNextNode(copy))
            {
                break;
            }
        }

        return new PursuitHead(poses, copy.CurrentSegmentIndex);
    }

    /// <summary>
    /// One sub-tick of a pursuit head: the navigator ticks (an arrival short of the route's end advances the route's copy and sets
    /// up its next segment), then the engine's physics update moves the throwaway at <paramref name="speedKts"/>.
    /// </summary>
    private static PursuitStep StepPursuit(GroundNavigator navigator, TaxiRoute route, PhaseContext ctx, double speedKts)
    {
        bool isLastSegment = route.CurrentSegmentIndex + 1 >= route.Segments.Count;
        PursuitStep step = PursuitStep.Rolled;
        if (navigator.Tick(ctx, isLastSegment, HoldShortClearedOn(route)) == NavigatorResult.ArrivedAtNode)
        {
            if (isLastSegment)
            {
                return PursuitStep.Ended;
            }

            double inboundDeg = ChordBearingDeg(route.Segments[route.CurrentSegmentIndex]);
            route.CurrentSegmentIndex++;
            navigator.SetupSegment(route, ctx, HoldShortClearedOn(route));
            double turnDeg = Math.Abs(GeoMath.SignedBearingDifference(inboundDeg, ChordBearingDeg(route.Segments[route.CurrentSegmentIndex])));
            step = (turnDeg > NearCollinearAngleDeg) ? PursuitStep.TurnedThrough : PursuitStep.Rolled;
        }

        ctx.Targets.TargetSpeed = speedKts;
        ctx.Aircraft.IndicatedAirspeed = speedKts;
        FlightPhysics.Update(ctx.Aircraft, ctx.DeltaSeconds, aircraftLookup: null, weather: null, simTimeSeconds: 0, PhysicsTickOptions.Default);
        return step;
    }

    /// <summary>Whether the hold-short at a node of <paramref name="route"/> is cleared, as the taxi phase reads it: no hold-short there, or
    /// cleared.</summary>
    private static Func<int, bool> HoldShortClearedOn(TaxiRoute route) =>
        nodeId => (route.GetHoldShortAt(nodeId) is not { } holdShort) || holdShort.IsCleared;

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
