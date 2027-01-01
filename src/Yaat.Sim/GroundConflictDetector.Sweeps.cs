using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// The adapters that build an aircraft's <see cref="RemainingSweep"/> from the source the detector reads its path from, each
/// sampled as that source samples it: a taxier's path ahead (<see cref="TaxierAheadSweep"/>, <see cref="TaxierTurnAboutSweep"/>),
/// a FOLLOWG follower's driven route (<see cref="FollowerRouteSweep"/>), a runway crosser's path ahead (<see cref="CrossingPathSweep"/>),
/// a mover with no route to read (<see cref="ExtrapolatedSweep"/>), a tug move's remaining run (<see cref="TugMoveRemainingSweep"/>),
/// a tow's poses (<see cref="TowSweep"/>), a pose at rest
/// (<see cref="RestingSweep"/>), a push waiting on its stand (<see cref="PushStandWaitSweep"/>) and the turn a taxi waiting on its
/// stand starts with (<see cref="StandTurnSweep"/>). Each is built only where its path is read, never once per aircraft per pass:
/// <see cref="PushbackPhase.RemainingPath"/> moves an anchor the snapshot keeps.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>How far apart the taxier's path is sampled, feet.</summary>
    private const double TaxierSweepStepFt = 5.0;

    /// <summary>How far ahead along its route the taxier's path is swept, feet.</summary>
    private const double TaxierSweepLookAheadFt = 800.0;

    /// <summary>How far apart a turn (an arc, or a pivot where the route leaves the taxier's heading) is sampled, degrees.</summary>
    private const double TaxierTurnSampleDeg = 5.0;

    /// <summary>How far apart the tow's remaining path is sampled, feet; its end pose is always included.</summary>
    private const double TowPoseStepFt = 10.0;

    /// <summary>How many points along the current fillet are tried for the one nearest the aircraft.</summary>
    private const int FilletNearestSteps = 40;

    /// <summary>The shortest a head in no turn is flown, feet (<see cref="TaxierHeadFt"/>).</summary>
    private const double TaxierHeadFloorFt = 250.0;

    /// <summary>What a head is flown past the taxier's stopping distance and its fuselage, feet (<see cref="TaxierHeadFt"/>).</summary>
    private const double TaxierHeadMarginFt = 100.0;

    /// <summary>
    /// The tug run behind each towed mover's current move for the <see cref="ApplySpeedLimits"/> pass in flight
    /// (<see cref="TugRunContinuation"/>), keyed by mover. Thread-static, opened by the pass and dropped when it ends,
    /// so two threads running the detector never share one and nothing outlives the pass that built it.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, IReadOnlyList<TugMove>>? _tugRunContinuations;

    /// <summary>
    /// Each taxier's path ahead (<see cref="TaxierAheadSweep"/>) for the pass in flight, built once and shared by every pair that
    /// asks: nothing its dry run reads is written during a pass. Opened and dropped with <see cref="_tugRunContinuations"/>; outside
    /// a pass each call builds afresh.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, RemainingSweep>? _taxierAheadSweeps;

    /// <summary>Each taxier's turn-about path (<see cref="TaxierTurnAboutSweep"/>), kept as <see cref="_taxierAheadSweeps"/> is.</summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, RemainingSweep>? _taxierTurnAboutSweeps;

    /// <summary>Opens the pass's shared paths.</summary>
    private static void OpenSweepPass()
    {
        _tugRunContinuations = new Dictionary<AircraftState, IReadOnlyList<TugMove>>(ReferenceEqualityComparer.Instance);
        _taxierAheadSweeps = new Dictionary<AircraftState, RemainingSweep>(ReferenceEqualityComparer.Instance);
        _taxierTurnAboutSweeps = new Dictionary<AircraftState, RemainingSweep>(ReferenceEqualityComparer.Instance);
        _wholeTowSweeps = new Dictionary<AircraftState, RemainingSweep?>(ReferenceEqualityComparer.Instance);
        _brakingWays = new Dictionary<AircraftState, BrakingWay>(ReferenceEqualityComparer.Instance);
        _goerStops = new Dictionary<AircraftState, List<AircraftGroundOps.GoerStopNote>>(ReferenceEqualityComparer.Instance);
        _mutualStopsJudged = [];
        _pairStops = [];
    }

    /// <summary>Drops the pass's shared paths.</summary>
    private static void CloseSweepPass()
    {
        _tugRunContinuations = null;
        _taxierAheadSweeps = null;
        _taxierTurnAboutSweeps = null;
        _wholeTowSweeps = null;
        _brakingWays = null;
        _goerStops = null;
        _mutualStopsJudged = null;
        _pairStops = null;
    }

    /// <summary>The sweep of a taxier's path ahead (<see cref="TaxierPathAhead"/>), out to <see cref="TaxierSweepLookAheadFt"/>.</summary>
    /// <param name="taxier">The taxiing aircraft.</param>
    /// <param name="phase">Its taxi phase.</param>
    /// <param name="route">The route it taxies.</param>
    /// <returns>Its path ahead.</returns>
    internal static RemainingSweep TaxierAheadSweep(AircraftState taxier, TaxiingPhase phase, TaxiRoute route)
    {
        if ((_taxierAheadSweeps is { } cache) && cache.TryGetValue(taxier, out RemainingSweep cached))
        {
            return cached;
        }

        List<(PushbackPose Pose, double AlongFt)> path = TaxierPathAhead(taxier, phase, route);
        var sweep = new RemainingSweep(
            path.AsReadOnly(),
            [],
            [],
            TowedNoseFirst: false,
            path[^1].AlongFt,
            SweepKind.Taxi,
            Started: false,
            taxier.Ground.IsImmobile
        );
        _taxierAheadSweeps?.Add(taxier, sweep);
        return sweep;
    }

    /// <summary>
    /// The sweep of a taxier turning about (<see cref="TaxierTurnAboutPathAhead"/>): its brake leg, jog and reversal arc, then its
    /// route out to <see cref="TaxierSweepLookAheadFt"/>.
    /// </summary>
    /// <param name="taxier">The taxiing aircraft.</param>
    /// <param name="phase">Its taxi phase.</param>
    /// <param name="route">The route it taxies.</param>
    /// <returns>Its path ahead, the turn about first.</returns>
    internal static RemainingSweep TaxierTurnAboutSweep(AircraftState taxier, TaxiingPhase phase, TaxiRoute route)
    {
        if ((_taxierTurnAboutSweeps is { } cache) && cache.TryGetValue(taxier, out RemainingSweep cached))
        {
            return cached;
        }

        RemainingSweep sweep = BuildTaxierTurnAboutSweep(taxier, phase, route);
        _taxierTurnAboutSweeps?.Add(taxier, sweep);
        return sweep;
    }

    /// <summary>
    /// Builds <see cref="TaxierTurnAboutSweep"/>. With no turn-about piece playing it is the taxier's plain path ahead, so the two
    /// kinds share one head.
    /// </summary>
    private static RemainingSweep BuildTaxierTurnAboutSweep(AircraftState taxier, TaxiingPhase phase, TaxiRoute route)
    {
        if (!phase.Navigator.PlaysTurnAbout)
        {
            return TaxierAheadSweep(taxier, phase, route) with { Kind = SweepKind.TurnAbout };
        }

        List<(PushbackPose Pose, double AlongFt)> path = TaxierTurnAboutPathAhead(taxier, phase.Navigator, route);
        return new RemainingSweep(
            path.AsReadOnly(),
            [],
            [],
            TowedNoseFirst: false,
            path[^1].AlongFt,
            SweepKind.TurnAbout,
            Started: false,
            taxier.Ground.IsImmobile
        );
    }

    /// <summary>
    /// The sweep of a FOLLOWG follower's driven route (<see cref="FollowingPhase.DrivenRouteOf"/>) from where it stands, laid as a
    /// taxier's route is (<see cref="AddRouteAhead"/>), out to <see cref="TaxierSweepLookAheadFt"/>; null while it drives none, or one
    /// it has completed.
    /// </summary>
    /// <param name="follower">The aircraft on its FOLLOWG.</param>
    /// <returns>Its path ahead, or null.</returns>
    internal static RemainingSweep? FollowerRouteSweep(AircraftState follower) =>
        FollowingPhase.DrivenRouteOf(follower) is { IsComplete: false } route
            ? RouteAheadSweep(follower, route, route.CurrentSegmentIndex, onward: null)
            : null;

    /// <summary>
    /// The sweep of a runway crosser's path ahead (<see cref="CrossingRunwayPhase.PathAhead"/>): the rest of its crossing slice, then
    /// the route it takes on, laid as a taxier's route is (<see cref="AddRouteAhead"/>), out to <see cref="TaxierSweepLookAheadFt"/>;
    /// null until its slice is built.
    /// </summary>
    /// <param name="crosser">The aircraft crossing a runway.</param>
    /// <param name="crossing">Its crossing phase.</param>
    /// <returns>Its path ahead, or null.</returns>
    internal static RemainingSweep? CrossingPathSweep(AircraftState crosser, CrossingRunwayPhase crossing) =>
        crossing.PathAhead(crosser) is { } ahead
            ? RouteAheadSweep(crosser, ahead.Slice, ahead.SliceStart, ahead.Onward is { } onward ? (onward, ahead.OnwardStart) : null)
            : null;

    /// <summary>
    /// A route's sweep from the live pose: <paramref name="route"/> from segment <paramref name="fromIndex"/> (from its point nearest
    /// the aircraft), then <paramref name="onward"/> from its own index (whole), out to <see cref="TaxierSweepLookAheadFt"/>.
    /// </summary>
    private static RemainingSweep RouteAheadSweep(AircraftState mover, TaxiRoute route, int fromIndex, (TaxiRoute Route, int FromIndex)? onward)
    {
        var path = new List<(PushbackPose Pose, double AlongFt)> { (new PushbackPose(mover.Position, mover.TrueHeading.Degrees), 0.0) };
        AddRouteAhead(path, route, fromIndex, nearestFirst: true);
        if (onward is { } next)
        {
            AddRouteAhead(path, next.Route, next.FromIndex, nearestFirst: false);
        }

        return new RemainingSweep(path, [], [], TowedNoseFirst: false, path[^1].AlongFt, SweepKind.Taxi, Started: false, mover.Ground.IsImmobile);
    }

    /// <summary>
    /// The sweep of a mover with no route to read (a routeless taxier, a moving live-traffic shadow): a straight line along its
    /// true heading from its live pose, sampled every <see cref="TaxierSweepStepFt"/> or closer, out to the
    /// <see cref="TaxierSweepLookAheadFt"/> a routed taxier's sweep reaches. It has one while its ground speed or its commanded speed
    /// is above 0, or while a swept pair holds it (held last pass, <see cref="_heldBySweptPairLastPass"/>: a hold that brings it to rest
    /// clears its commanded speed); null otherwise: it rolls nowhere.
    /// </summary>
    /// <param name="mover">The aircraft rolling with no route.</param>
    /// <returns>Its straight line, or null.</returns>
    internal static RemainingSweep? ExtrapolatedSweep(AircraftState mover)
    {
        double speedKts = Math.Max(mover.GroundSpeed, mover.Targets.TargetSpeed ?? 0.0);
        if ((speedKts <= 0.0) && (_heldBySweptPairLastPass?.Contains(mover) != true))
        {
            return null;
        }

        const double lengthFt = TaxierSweepLookAheadFt;
        double headingDeg = mover.TrueHeading.Degrees;
        int steps = (int)Math.Ceiling(lengthFt / TaxierSweepStepFt);
        var path = new List<(PushbackPose Pose, double AlongFt)>(steps + 1) { (new PushbackPose(mover.Position, headingDeg), 0.0) };
        for (int step = 1; step <= steps; step++)
        {
            double alongFt = lengthFt * step / steps;
            path.Add((new PushbackPose(GeoMath.ProjectPointRaw(mover.Position, headingDeg, alongFt / FtPerNm), headingDeg), alongFt));
        }

        return new RemainingSweep(path, [], [], TowedNoseFirst: false, lengthFt, SweepKind.Extrapolated, Started: false, mover.Ground.IsImmobile);
    }

    /// <summary>
    /// The sweep of a running tug move: the rest of its move and of the run the tug goes straight on into
    /// (<see cref="PushbackPhase.RemainingPath"/>, <see cref="TugRunContinuation"/>), its tug ahead of the nose on a pull.
    /// </summary>
    /// <param name="mover">The towed aircraft.</param>
    /// <param name="tugMove">Its running tug move.</param>
    /// <returns>Its remaining run.</returns>
    internal static RemainingSweep TugMoveRemainingSweep(AircraftState mover, PushbackPhase tugMove)
    {
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path = tugMove.RemainingPath(mover, TugRunContinuation(mover));
        bool towedNoseFirst = tugMove.Kind == PushbackLegKind.Pull;
        return new RemainingSweep(path, [], [], towedNoseFirst, path[^1].AlongFt, SweepKind.TugMove, tugMove.HasMoved, mover.Ground.IsImmobile);
    }

    /// <summary>
    /// The sweep of <paramref name="tow"/> a taxier is judged against: while its tug move is active (a pull or a push, moving or
    /// stopped partway), its remaining run with its poses where it stands, along the rest of its path every
    /// <see cref="TowPoseStepFt"/> and at its end (duplicates kept); once a completed tow has left it at rest, the one pose where
    /// it rests (<see cref="RestingSweep"/>); null for any other aircraft, a push still waiting on its stand included.
    /// </summary>
    /// <param name="tow">The aircraft a taxier may have to wait for.</param>
    /// <returns>The tow's sweep, or null when it is no tow to the taxier.</returns>
    internal static RemainingSweep? TowSweep(AircraftState tow)
    {
        // A push still waiting on its stand is a parked aircraft to everyone else, judged as one.
        if (StandPresence.IsParkedOnStandForOthers(tow))
        {
            return null;
        }

        var here = new PushbackPose(tow.Position, tow.TrueHeading.Degrees);
        if (tow.Phases?.CurrentPhase is PushbackPhase { Status: PhaseStatus.Active } tugMove)
        {
            IReadOnlyList<(PushbackPose Pose, double AlongFt)> remaining = tugMove.RemainingPath(tow, TugRunContinuation(tow));
            List<PushbackPose> poses = ThinnedTowPoses(here, remaining);
            double remainingFt = remaining.Count > 0 ? remaining[^1].AlongFt : 0.0;
            bool towedNoseFirst = tugMove.Kind == PushbackLegKind.Pull;
            return new RemainingSweep(remaining, poses, [], towedNoseFirst, remainingFt, SweepKind.Tow, tugMove.HasMoved, tow.Ground.IsImmobile);
        }

        return ((tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && IsAtRest(tow))
            ? RestingSweep(here) with
            {
                Frozen = tow.Ground.IsImmobile,
            }
            : null;
    }

    /// <summary>
    /// A tow's poses along <paramref name="remaining"/>: <paramref name="here"/>, then a pose every <see cref="TowPoseStepFt"/>
    /// along the path, then its end pose (duplicates kept).
    /// </summary>
    private static List<PushbackPose> ThinnedTowPoses(PushbackPose here, IReadOnlyList<(PushbackPose Pose, double AlongFt)> remaining)
    {
        List<PushbackPose> poses = [here];
        double nextFt = TowPoseStepFt;
        foreach ((PushbackPose pose, double alongFt) in remaining)
        {
            if (alongFt >= nextFt)
            {
                poses.Add(pose);
                nextFt = alongFt + TowPoseStepFt;
            }
        }

        if (remaining.Count > 0)
        {
            poses.Add(remaining[^1].Pose);
        }

        return poses;
    }

    /// <summary>
    /// The sweep of an aircraft at rest: its one pose, no tug ahead of its nose, no path left; not started, and not frozen
    /// (a pose carries no hold: a caller with the aircraft sets <see cref="RemainingSweep.Frozen"/>).
    /// </summary>
    private static RemainingSweep RestingSweep(PushbackPose pose) =>
        new([], [pose], [], TowedNoseFirst: false, 0.0, SweepKind.Rest, Started: false, Frozen: false);

    /// <summary>
    /// The sweep of a push waiting on its stand, or of a tow a push waits for: the traces of <paramref name="moves"/> simulated
    /// from its live pose (<see cref="PushStandWaitPathOf"/>), kept as they are and kept while its pose and moves stay the same.
    /// </summary>
    /// <param name="pusher">The towed aircraft.</param>
    /// <param name="push">Its tug phase, the key its simulated path is kept by.</param>
    /// <param name="moves">The moves it has left, in order.</param>
    /// <returns>Its traces.</returns>
    internal static RemainingSweep PushStandWaitSweep(AircraftState pusher, PushbackPhase push, IReadOnlyList<TugMove> moves) =>
        new(
            [],
            [],
            PushStandWaitPathOf(pusher, push, moves).Traces,
            TowedNoseFirst: false,
            0.0,
            SweepKind.PendingTugMove,
            push.HasMoved,
            pusher.Ground.IsImmobile
        );

    /// <summary>
    /// The sweep of the turn a taxi waiting on its stand starts with (<see cref="FirstInStandTurn"/>): the turn's poses from its
    /// start, every <see cref="StandTurnSampleDeg"/> of sweep and at its end; not started.
    /// </summary>
    /// <param name="aircraft">The aircraft waiting on its stand.</param>
    /// <param name="turn">The slow turn its taxi starts with.</param>
    /// <returns>The turn's poses.</returns>
    internal static RemainingSweep StandTurnSweep(AircraftState aircraft, PathPrimitiveSlowTurn turn)
    {
        int steps = (int)Math.Ceiling(turn.SweepDeg / StandTurnSampleDeg);
        var poses = new List<PushbackPose>(steps + 1);
        for (int step = 0; step <= steps; step++)
        {
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(turn, Math.Min(step * StandTurnSampleDeg, turn.SweepDeg));
            poses.Add(new PushbackPose(position, headingDeg));
        }

        return new RemainingSweep([], poses, [], TowedNoseFirst: false, 0.0, SweepKind.StandTurn, Started: false, aircraft.Ground.IsImmobile);
    }

    /// <summary>
    /// The taxier's poses ahead, each with how far along it sits, feet, out to <see cref="TaxierSweepLookAheadFt"/>: where it
    /// stands, then the rest of the slow turn its navigator plays (from the sweep already reached) and its route's segments,
    /// straights and fillets, from the current one on (the current fillet from its point nearest the aircraft); with no slow turn,
    /// the path its navigator flies through the first node its route turns through (<see cref="AddPursuitHeadThenRoute"/>) and
    /// the route's segments on from there. No pose behind the aircraft counts.
    /// </summary>
    private static List<(PushbackPose Pose, double AlongFt)> TaxierPathAhead(AircraftState taxier, TaxiingPhase phase, TaxiRoute route)
    {
        var path = new List<(PushbackPose Pose, double AlongFt)> { (new PushbackPose(taxier.Position, taxier.TrueHeading.Degrees), 0.0) };
        if (phase.Navigator.CurrentSlowTurn is not { } turn)
        {
            AddPursuitHeadThenRoute(path, taxier, phase.Navigator, route);
            return path;
        }

        AddSlowTurn(path, turn, SweptSoFarDeg(turn, taxier.Position));
        AddRouteAhead(path, route, route.CurrentSegmentIndex, nearestFirst: true);

        return path;
    }

    /// <summary>
    /// Appends the path the taxier's <paramref name="navigator"/> flies from where it stands (<see cref="GroundNavigator.PursuitHeadFrom"/>: pure
    /// pursuit through the first node its route turns through, at its ground speed), then the route's segments from the one that
    /// head ends on, as <see cref="AddRouteAhead"/> lays them; with no layout to fly the head on, the route's segments alone.
    /// </summary>
    private static void AddPursuitHeadThenRoute(
        List<(PushbackPose Pose, double AlongFt)> path,
        AircraftState taxier,
        GroundNavigator navigator,
        TaxiRoute route
    )
    {
        if ((taxier.Ground.Layout is not { } layout) || (route.CurrentSegment is null))
        {
            AddRouteAhead(path, route, route.CurrentSegmentIndex, nearestFirst: true);
            return;
        }

        FirstTurnStart start = FirstTurnStartOf(taxier, layout);
        PursuitHead head = navigator.PursuitHeadFrom(
            route,
            start,
            taxier.GroundSpeed,
            TaxierHeadFt(taxier, start.TaxiCapKts ?? navigator.MaxSpeedKts),
            TaxierSweepLookAheadFt
        );
        foreach (PursuitPose pose in head.Poses)
        {
            path.Add((new PushbackPose(pose.Position, pose.HeadingTrueDeg), pose.AlongFt));
        }

        AddRouteAhead(path, route, head.EndSegmentIndex, nearestFirst: true);
    }

    /// <summary>
    /// How far a head in no turn is flown, feet: what the taxier needs to stop from the higher of its speed and
    /// <paramref name="freeKts"/>, its free taxi speed, with a fuselage length and a margin more, and never less than
    /// <see cref="TaxierHeadFloorFt"/>. Past the distance in which it can still stop, a later pass judges it again.
    /// </summary>
    private static double TaxierHeadFt(AircraftState taxier, double freeKts)
    {
        double stopFt = GroundStopBraking.StoppingDistanceFt(Math.Max(taxier.GroundSpeed, freeKts), TaxierDecelRate(taxier));
        double lengthFt = AircraftFootprint.FromType(taxier.AircraftType).LengthFt;
        return Math.Max(TaxierHeadFloorFt, stopFt + lengthFt + TaxierHeadMarginFt);
    }

    /// <summary>
    /// The poses the turn-about release (<see cref="TaxierTurnAboutClearsParked"/>) judges, each with how far along it sits,
    /// feet: the path the navigator will fly, in the order it flies it. Where the taxier stands; the brake leg a rolling
    /// taxier holds straight before its turn about (<see cref="GroundNavigator.TurnAboutBrake"/>); the rest of the slow turn
    /// now current (a turn about's jog, or its reversal alone), from its start when the brake leg plays first; the reversal
    /// arc waiting behind the jog (<see cref="GroundNavigator.PendingTurnAboutArc"/>); then the route's segments as
    /// <see cref="TaxierPathAhead"/> lays them, out to <see cref="TaxierSweepLookAheadFt"/>.
    /// </summary>
    private static List<(PushbackPose Pose, double AlongFt)> TaxierTurnAboutPathAhead(
        AircraftState taxier,
        GroundNavigator navigator,
        TaxiRoute route
    )
    {
        var path = new List<(PushbackPose Pose, double AlongFt)> { (new PushbackPose(taxier.Position, taxier.TrueHeading.Degrees), 0.0) };
        if (taxier.Ground.Layout is { } layout)
        {
            IReadOnlyList<PursuitPose> head = navigator.TurnAboutHeadFrom(
                route,
                FirstTurnStartOf(taxier, layout),
                taxier.GroundSpeed,
                TaxierSweepLookAheadFt
            );
            foreach (PursuitPose pose in head)
            {
                path.Add((new PushbackPose(pose.Position, pose.HeadingTrueDeg), pose.AlongFt));
            }
        }
        else
        {
            AddTurnAboutPieces(path, taxier, navigator);
        }

        AddRouteAhead(path, route, route.CurrentSegmentIndex, nearestFirst: true);
        return path;
    }

    /// <summary>
    /// Appends the turn-about pieces <paramref name="navigator"/> plays, laid from their geometry when there is no layout to fly
    /// them on: the brake leg's straight, the rest of the slow turn now current (from its start behind a brake leg), the reversal
    /// waiting behind a jog.
    /// </summary>
    private static void AddTurnAboutPieces(List<(PushbackPose Pose, double AlongFt)> path, AircraftState taxier, GroundNavigator navigator)
    {
        if (navigator.TurnAboutBrake is { } brake)
        {
            AddStraightTo(path, brake.EndPoint);
        }

        if (navigator.CurrentSlowTurn is { } turn)
        {
            AddSlowTurn(path, turn, (navigator.TurnAboutBrake is null) ? SweptSoFarDeg(turn, taxier.Position) : 0.0);
        }

        if (navigator.PendingTurnAboutArc is { } reversal)
        {
            AddSlowTurn(path, reversal, 0.0);
        }
    }

    /// <summary>Where a dry run of <paramref name="taxier"/>'s navigator starts: its pose, its type and the airport.</summary>
    internal static FirstTurnStart FirstTurnStartOf(AircraftState taxier, AirportGroundLayout layout) =>
        new(taxier.Position, taxier.TrueHeading.Degrees, taxier.AircraftType, AircraftCategorization.Categorize(taxier.AircraftType), layout)
        {
            TurnModel = taxier.TurnModel,
            YawRateDegPerSec = taxier.AppliedTurnRateDegPerSec,
            Targets = taxier.Targets,
            TaxiCapKts =
                ((taxier.Phases?.CurrentPhase is TaxiingPhase) && (taxier.Ground.AssignedTaxiRoute is { } route))
                    ? TaxiingPhase.SegmentPace(taxier, route).CapKts
                    : null,
        };

    /// <summary>
    /// Appends <paramref name="route"/>'s segments from <paramref name="fromIndex"/> on while the path is short of
    /// <see cref="TaxierSweepLookAheadFt"/>, the first from its point nearest the last pose when <paramref name="nearestFirst"/>.
    /// </summary>
    private static void AddRouteAhead(List<(PushbackPose Pose, double AlongFt)> path, TaxiRoute route, int fromIndex, bool nearestFirst)
    {
        for (int index = fromIndex; (index < route.Segments.Count) && (path[^1].AlongFt < TaxierSweepLookAheadFt); index++)
        {
            AddSegment(path, PathPrimitiveBuilder.FromSegment(route.Segments[index]), fromNearest: nearestFirst && (index == fromIndex));
        }
    }

    /// <summary>How much of <paramref name="turn"/> the aircraft at <paramref name="position"/> has already swept, degrees.</summary>
    private static double SweptSoFarDeg(PathPrimitiveSlowTurn turn, LatLon position)
    {
        double bearingDeg = GeoMath.BearingTo(new LatLon(turn.CenterLat, turn.CenterLon), position);
        double turnedDeg = turn.RightTurn ? (bearingDeg - turn.StartBearingFromCenterDeg) : (turn.StartBearingFromCenterDeg - bearingDeg);
        double sweptDeg = ((turnedDeg % 360.0) + 360.0) % 360.0;
        return (sweptDeg > turn.SweepDeg) ? 0.0 : sweptDeg;
    }

    /// <summary>
    /// Appends the rest of a slow turn's poses, from <paramref name="fromDeg"/> of sweep on, every
    /// <see cref="TaxierTurnSampleDeg"/>.
    /// </summary>
    private static void AddSlowTurn(List<(PushbackPose Pose, double AlongFt)> path, PathPrimitiveSlowTurn turn, double fromDeg)
    {
        double leftDeg = turn.SweepDeg - fromDeg;
        int steps = Math.Max(1, (int)Math.Ceiling(leftDeg / TaxierTurnSampleDeg));
        double startFt = path[^1].AlongFt;
        for (int step = 1; step <= steps; step++)
        {
            double aheadDeg = leftDeg * step / steps;
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(turn, fromDeg + aheadDeg);
            path.Add((new PushbackPose(position, headingDeg), startFt + (turn.RadiusFt * aheadDeg * Math.PI / 180.0)));
        }
    }

    /// <summary>
    /// Appends one route segment's poses from where the path has got to: a fillet along its curve (from its point nearest the
    /// last pose when <paramref name="fromNearest"/>), a straight from the last pose to its end node, turning in place first when
    /// the straight leaves the last pose's heading.
    /// </summary>
    private static void AddSegment(List<(PushbackPose Pose, double AlongFt)> path, PathPrimitive primitive, bool fromNearest)
    {
        if (primitive is PathPrimitiveBezier bezier)
        {
            double fromT = fromNearest ? NearestT(bezier.Curve, path[^1].Pose.Position) : 0.0;
            double lengthFt = bezier.LengthFt * (1.0 - fromT);
            int steps = Math.Max(1, (int)Math.Ceiling(lengthFt / TaxierSweepStepFt));
            double startFt = path[^1].AlongFt;
            for (int step = 1; step <= steps; step++)
            {
                double t = fromT + ((1.0 - fromT) * step / steps);
                (double lat, double lon) = bezier.Curve.Evaluate(t);
                path.Add((new PushbackPose(new LatLon(lat, lon), bezier.Curve.TangentBearing(t)), startFt + (lengthFt * step / steps)));
            }

            return;
        }

        if (primitive is PathPrimitiveStraight straight)
        {
            AddStraightTo(path, new LatLon(straight.ToLat, straight.ToLon));
        }
    }

    /// <summary>
    /// The curve parameter of the point of <paramref name="curve"/> nearest <paramref name="position"/>, to
    /// 1/<see cref="FilletNearestSteps"/>.
    /// </summary>
    private static double NearestT(CubicBezier curve, LatLon position)
    {
        double bestT = 0.0;
        double bestNm = double.MaxValue;
        for (int step = 0; step <= FilletNearestSteps; step++)
        {
            double t = (double)step / FilletNearestSteps;
            (double lat, double lon) = curve.Evaluate(t);
            double distNm = GeoMath.DistanceNm(position, new LatLon(lat, lon));
            if (distNm < bestNm)
            {
                bestNm = distNm;
                bestT = t;
            }
        }

        return bestT;
    }

    /// <summary>Appends a straight from the last pose to <paramref name="end"/>, with a turn in place first onto its bearing.</summary>
    private static void AddStraightTo(List<(PushbackPose Pose, double AlongFt)> path, LatLon end)
    {
        (PushbackPose from, double startFt) = path[^1];
        double lengthFt = GeoMath.DistanceNm(from.Position, end) * FtPerNm;
        if (lengthFt < TaxierSweepStepFt)
        {
            return;
        }

        double bearingDeg = GeoMath.BearingTo(from.Position, end);
        double offDeg = GeoMath.SignedBearingDifference(from.NoseTrueDeg, bearingDeg);
        int pivotSteps = (int)Math.Ceiling(Math.Abs(offDeg) / TaxierTurnSampleDeg);
        for (int step = 1; step <= pivotSteps; step++)
        {
            path.Add((new PushbackPose(from.Position, from.NoseTrueDeg + (offDeg * step / pivotSteps)), startFt));
        }

        int steps = (int)Math.Ceiling(lengthFt / TaxierSweepStepFt);
        for (int step = 1; step <= steps; step++)
        {
            double fraction = (double)step / steps;
            LatLon position = GeoMath.ProjectPointRaw(from.Position, bearingDeg, lengthFt * fraction / FtPerNm);
            path.Add((new PushbackPose(position, bearingDeg), startFt + (lengthFt * fraction)));
        }
    }

    /// <summary>
    /// The rest of the run the tug goes straight on into after the move it is flying
    /// (<see cref="PushbackPhase.RunContinuation"/>). Every move of the run is the kind the current one is, which is
    /// what lets the sweep judge them all on the one <see cref="GroundOutlineSize"/>.
    ///
    /// <para>Sweeping the run rather than the move is what gives the tug room to brake: a neighbour the next move walks
    /// into is invisible while <see cref="PushbackPhase.RemainingPath"/> covers this move alone, and by the time that
    /// move starts the tow is already carrying its commanded speed into it.</para>
    ///
    /// <para>Built once per mover per <see cref="ApplySpeedLimits"/> pass (<see cref="_tugRunContinuations"/>): the run
    /// is a property of the mover alone and cannot change inside a pass, and the outline sweep asks for it on every
    /// obstacle the mover is measured against.</para>
    /// </summary>
    private static IReadOnlyList<TugMove> TugRunContinuation(AircraftState mover)
    {
        if (_tugRunContinuations is not { } cache)
        {
            return PushbackPhase.RunContinuation(mover);
        }

        if (!cache.TryGetValue(mover, out IReadOnlyList<TugMove>? cached))
        {
            cached = PushbackPhase.RunContinuation(mover);
            cache[mover] = cached;
        }

        return cached;
    }

    /// <summary>
    /// The whole path of a push, or of a tow a push waits for (<see cref="TowFoulsPushPath"/>), from its live pose:
    /// <paramref name="moves"/>, reversals included, simulated as the planner simulates them (<see cref="TugKinematics.Simulate"/>),
    /// for a push every move it has left (<see cref="QueuedTugMoves"/>) and for a tow the moves it still owes
    /// (<see cref="TowMovesOwed"/>). Kept while its pose and moves stay the same.
    /// </summary>
    private static PushStandWaitPath PushStandWaitPathOf(AircraftState pusher, PushbackPhase push, IReadOnlyList<TugMove> moves)
    {
        var pose = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        if (
            PushStandWaitPaths.TryGetValue(push, out PushStandWaitPath? cached)
            && (cached.Pose == pose)
            && cached.Moves.SequenceEqual(moves)
            && string.Equals(cached.AircraftType, pusher.AircraftType, StringComparison.OrdinalIgnoreCase)
        )
        {
            return cached;
        }

        var footprint = AircraftFootprint.FromType(pusher.AircraftType);
        var path = new PushStandWaitPath
        {
            Pose = pose,
            Moves = moves,
            Traces = TugKinematics.Simulate(pose, moves, footprint, TugMovePlanner.StepFt).Moves,
            Footprint = footprint,
            AircraftType = pusher.AircraftType,
        };
        PushStandWaitPaths.AddOrUpdate(push, path);
        return path;
    }
}
