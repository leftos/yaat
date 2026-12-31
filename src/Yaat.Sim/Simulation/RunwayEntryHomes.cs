using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>
/// Every place an aircraft's state keeps a clearance across or onto a runway, one reader for each. A clearance moves from one to another as the
/// aircraft goes on, so a new place to keep one needs its reader here.
/// </summary>
/// <param name="aircraft">The aircraft read.</param>
/// <param name="runway">The runway the clearances are for.</param>
/// <param name="layout">The airport's ground layout.</param>
/// <param name="waitingPilot">Who waits for those clearances: one that waits for him in turn is left out.</param>
internal sealed class RunwayEntryHomes(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout layout, string waitingPilot)
{
    /// <summary>The follow it is on, or takes up again behind the hold or the crossing it is in; its assigned route is then stale.</summary>
    private readonly FollowingPhase? _follow = aircraft.Phases is { CurrentPhase: FollowingPhase or HoldingShortPhase or CrossingRunwayPhase } phases
        ? phases.Phases.Skip(phases.CurrentIndex).OfType<FollowingPhase>().FirstOrDefault()
        : null;

    /// <summary>The hold it is in at a bar of the runway.</summary>
    private readonly HoldingShortPhase? _hold =
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true } hold) && IsBarOf(hold.HoldShort, runway) ? hold : null;

    private Phase? Current => aircraft.Phases?.CurrentPhase;

    /// <summary>What the pilot has not acted on comes last, so that a clearance that can be cancelled is found before it.</summary>
    public IEnumerable<ClearedRunwayEntry> All() =>
        [
            .. AtTheHold(),
            .. OnTheRoute(),
            .. AtAQueuedCrossing(),
            .. OnTheFollow(),
            .. StoredForTheDeparture(),
            .. OnTheRouteBehindTheExit(),
            .. BeforeTheExit(),
            .. AtTheLahsoHold(),
            .. AtTheExitOntoIt(),
            .. OnACondition(),
            .. InTheReactionDelay(),
        ];

    /// <summary>The hold it stands in, released and not yet left: for the crossing, or for the line-up or takeoff queued behind it.</summary>
    private IEnumerable<ClearedRunwayEntry> AtTheHold()
    {
        if ((_hold is null) || !IsReleased(_hold))
        {
            return [];
        }

        bool departs = RunwayClearance.IsGoingOnFromTheBar(aircraft) || (!CrossingRows.IsCrossingBar(_hold.HoldShort) && HasStoredDeparture());
        return AtBar(_hold.HoldShort.NodeId, crosses: !departs, canBeCancelled: true);
    }

    /// <summary>The cleared bars of the route it taxies, the one the route starts at included until that crossing is over.</summary>
    private IEnumerable<ClearedRunwayEntry> OnTheRoute()
    {
        if ((_follow is not null) || (aircraft.Ground.AssignedTaxiRoute is not { } route))
        {
            return [];
        }

        IEnumerable<ClearedRunwayEntry> fromTheStart = ClearedRunwayEntry.CrossingFromTheStart(aircraft, runway, layout) is { } crossing
            ? AtBar(crossing.Bar.NodeId, crosses: true, canBeCancelled: true)
            : [];
        return fromTheStart.Concat(ClearedCrossingsOn(route));
    }

    /// <summary>
    /// A crossing queued further on. The taxi itself queues one behind each hold it takes, so behind a hold nothing has released it is no
    /// clearance.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> AtAQueuedCrossing() =>
        (aircraft.Phases is { } phases)
            ? phases
                .Phases.Skip(phases.CurrentIndex)
                .TakeWhile(phase => (phase is not HoldingShortPhase hold) || !IsBarOf(hold.HoldShort, runway) || IsReleased(hold))
                .Skip(1)
                .OfType<CrossingRunwayPhase>()
                .Where(crossing => (crossing.RunwayId is { } crossed) && ClearedRunwayEntry.IsOf(crossed, runway))
                .SelectMany(crossing => AtBar(crossing.ApproachNodeId, crosses: true, canBeCancelled: true))
            : [];

    /// <summary>
    /// A follower's clearance names runways alone, and its route lists no holding positions of one. At a bar of the runway the hold there says
    /// whether it is released.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> OnTheFollow()
    {
        if ((_hold is not null) || (_follow is null) || !_follow.CrossingClearedRunways.Any(cleared => cleared.Overlaps(runway.Id)))
        {
            return [];
        }

        return NextBarOfTheFollow() is { } bar
            ? AtBar(bar.Id, crosses: true, canBeCancelled: true)
            : [WithNoBarKnown(crosses: true, canBeCancelled: true)];
    }

    /// <summary>
    /// A line-up or takeoff clearance stored for the end of the taxi. Stored on a hold at that very bar that nothing has released it is none.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> StoredForTheDeparture()
    {
        bool holdsThere = (_hold is not null) && !CrossingRows.IsCrossingBar(_hold.HoldShort);
        return (_follow is null) && !holdsThere && HasStoredDeparture() && (DepartureBarAhead() is { } bar)
            ? AtBar(bar, crosses: false, canBeCancelled: true)
            : [];
    }

    /// <summary>The cleared bars of a taxi stored for after the rollout, the exit or the crossing a LAHSO hold waits for.</summary>
    private IEnumerable<ClearedRunwayEntry> OnTheRouteBehindTheExit()
    {
        // A taxi stored at a LAHSO hold has the bar of the runway held short of open, though only the CROSS that ends the hold clears it.
        bool opensWithTheHold = (LahsoHold() is { } hold) && !hold.Requirements.Any(requirement => requirement.IsSatisfied);
        return !opensWithTheHold && (aircraft.Phases?.TaxiRoute is { } stored) ? ClearedCrossingsOn(stored) : [];
    }

    /// <summary>
    /// A crossing given on the rollout or in the exit, which names the runway alone: at the exit's taxiway once that is known, till then at any
    /// bar still ahead of it.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> BeforeTheExit()
    {
        bool isCleared = (aircraft.Phases?.PreClearedCrossing is { } cleared) && ClearedRunwayEntry.IsOf(cleared, runway);
        return isCleared ? WhereverTheExitLeads(crosses: true, canBeCancelled: true) : [];
    }

    private IEnumerable<ClearedRunwayEntry> WhereverTheExitLeads(bool crosses, bool canBeCancelled)
    {
        if (((Current as RunwayExitPhase)?.HoldTaxiway ?? aircraft.Phases?.RequestedExit?.Taxiway) is { } taxiway)
        {
            return NearestBarOn(taxiway) is { } bar ? AtBar(bar.Id, crosses, canBeCancelled) : [WithNoBarKnown(crosses, canBeCancelled)];
        }

        return AtAnyOf(RunwayHoldBars.SameSideBars(layout, runway, aircraft.Position).Where(IsAheadOfTheAircraft), crosses, canBeCancelled);
    }

    private static IEnumerable<ClearedRunwayEntry> AtAnyOf(IEnumerable<GroundNode> bars, bool crosses, bool canBeCancelled) =>
        bars.Select(bar => new ClearedRunwayEntry(bar.Position, null, crosses, canBeCancelled));

    /// <summary>
    /// The hold on another runway short of this one, released by a CROSS. An exit onto this runway releases it too, with the hold short still in
    /// force (<see cref="AtTheExitOntoIt"/>).
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> AtTheLahsoHold() =>
        (LahsoHold() is { } hold) && (aircraft.Phases?.LahsoHoldShort is null) && hold.Requirements.Any(requirement => requirement.IsSatisfied)
            ? [new ClearedRunwayEntry(WhereItsRunwayMeets(), null, Crosses: true, CanBeCancelled: true)]
            : [];

    /// <summary>The exit onto this runway it has been told to take from the one it landed on, which no hold short takes back.</summary>
    private IEnumerable<ClearedRunwayEntry> AtTheExitOntoIt() =>
        (Current is LandingPhase or RunwayExitPhase or RunwayHoldingPhase)
        && (aircraft.Phases is { RequestedExit.Taxiway: { } requested } phases)
        && !phases.GivenUpExitTaxiways.Contains(requested)
        && layout.TryGetExitRunwayCenterline(
            (Current as RunwayExitPhase)?.ExitTaxiway ?? requested,
            phases.AssignedRunway?.Designator,
            out string? centreline
        )
        && IGroundEdge.RunwayNameContainsDesignator(centreline, runway.Designator)
            ? [new ClearedRunwayEntry(WhereItsRunwayMeets(), null, Crosses: false, CanBeCancelled: false)]
            : [];

    /// <summary>
    /// What it has been told to do later: after a time or a distance, behind another aircraft, at a place, or once something before it is done.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> OnACondition() =>
        aircraft
            .DeferredDispatches.Where(deferral => !deferral.IsReactionDelay)
            .SelectMany(GivenIn)
            .Concat(GivenInTheQueue())
            .Where(given => !given.WaitsForThePilot)
            .SelectMany(given => OnceCarriedOut(given.Block, given.Index));

    /// <summary>
    /// The entries the command at <paramref name="index"/> of <paramref name="block"/> clears it for once its condition is met. Told to taxi or to
    /// go on at a bar of the runway it goes across there, whether or not the crossing is named, unless it is told to hold short with it.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> OnceCarriedOut(IReadOnlyList<ParsedCommand> block, int index)
    {
        ParsedCommand command = block[index];
        if (IsToldToHoldShort(block, index))
        {
            return [];
        }

        return !ClearsAcross(command) && ReleasesTheBarBeside(command) && (BarBeside() is { } bar)
            ? AtBar(bar.Id, crosses: true, canBeCancelled: true)
            : ClearedBy(command, atAKnownBar: true, elsewhere: true);
    }

    /// <summary>
    /// Whether a hold short of the runway takes something from the command at <paramref name="index"/> of <paramref name="block"/>, which waits for
    /// its condition: a clearance across it, or onto it at a crossing bar, at <paramref name="onTaxiway"/> when that is given. A clearance of a
    /// departure at its own bar is cancelled as a takeoff clearance is.
    /// </summary>
    public bool IsTakenBack(IReadOnlyList<ParsedCommand> block, int index, string? onTaxiway)
    {
        bool atItsDepartureBar = _hold is null ? DepartureBarAhead() is not null : !CrossingRows.IsCrossingBar(_hold.HoldShort);
        return !(atItsDepartureBar && ClearsOnto(block[index]))
            && OnceCarriedOut(block, index).Any(entry => (onTaxiway is null) || IsAtABarOn(entry, onTaxiway));
    }

    public bool IsThisRunway(string designator) => ClearedRunwayEntry.IsOf(designator, runway);

    private bool IsAtABarOn(ClearedRunwayEntry entry, string taxiway) =>
        layout.Nodes.Values.Any(node =>
            (node.Position == entry.At) && RunwayOccupancy.IsBarOf(layout, node.Id, runway) && node.Edges.Exists(edge => edge.MatchesTaxiway(taxiway))
        );

    /// <summary>A route from the bar, or going on from a hold there that is no departure's, releases it without a CROSS.</summary>
    private bool ReleasesTheBarBeside(ParsedCommand command) =>
        (command is TaxiCommand or TaxiAutoCommand)
        || ((command is ResumeCommand) && ((_hold is null) || CrossingRows.IsCrossingBar(_hold.HoldShort)));

    /// <summary>Whether the command holds short of the runway itself, or one behind it in its block does.</summary>
    private bool IsToldToHoldShort(IReadOnlyList<ParsedCommand> block, int index) =>
        !ClearsOnto(block[index]) && block.Skip(index).SelectMany(HoldShortsOf).Any(HoldsItThere);

    private static IEnumerable<HoldShortTarget> HoldShortsOf(ParsedCommand command) =>
        command switch
        {
            HoldShortCommand hold => [hold.Target],
            TaxiCommand taxi => taxi.HoldShorts,
            ReRouteTaxiCommand reRoute => reRoute.Route.HoldShorts,
            ResumeCommand resume => resume.HoldShorts,
            CrossRunwayCommand cross => cross.HoldShorts,
            _ => [],
        };

    private bool HoldsItThere(HoldShortTarget target) =>
        !target.IsSpot
        && CommandParser.IsRunwayArg(target.Target)
        && IsThisRunway(target.Target)
        && ((target.OnTaxiway is not { } taxiway) || (BarBeside() is not { } bar) || bar.Edges.Exists(edge => edge.MatchesTaxiway(taxiway)));

    /// <summary>
    /// What the pilot has been told and has not acted on. A crossing, line-up or takeoff clearance at a bar that is known can be taken back at
    /// once. A new route may lead anywhere until he takes it, so at the runway's bar it counts whatever it says.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> InTheReactionDelay() =>
        aircraft
            .DeferredDispatches.Where(deferral => deferral.IsReactionDelay)
            .SelectMany(GivenIn)
            .Where(given => !given.WaitsForThePilot)
            .SelectMany(NotActedOn)
            .OrderByDescending(entry => entry.CanBeCancelled);

    private IEnumerable<ClearedRunwayEntry> NotActedOn(Given given)
    {
        if (IsToldToHoldShort(given.Block, given.Index))
        {
            return [];
        }

        bool movesIt = given.Command is TaxiCommand or TaxiAutoCommand or ReRouteTaxiCommand or ResumeCommand or FollowGroundCommand;
        return movesIt && (BarBeside() is { } bar)
            ? AtBar(bar.Id, crosses: true, canBeCancelled: false)
            : ClearedBy(given.Command, atAKnownBar: !movesIt && given.IsImmediate, elsewhere: false);
    }

    /// <summary>A command it has been given and has not carried out.</summary>
    /// <param name="Block">The commands of its block.</param>
    /// <param name="Index">Which of them it is.</param>
    /// <param name="IsImmediate">Whether it takes effect as soon as the pilot reacts, with no condition, time or distance to wait for.</param>
    /// <param name="WaitsForThePilot">Whether it waits for the pilot who waits for this aircraft.</param>
    private readonly record struct Given(IReadOnlyList<ParsedCommand> Block, int Index, bool IsImmediate, bool WaitsForThePilot)
    {
        public ParsedCommand Command => Block[Index];
    }

    private IEnumerable<Given> GivenIn(DeferredDispatch deferral)
    {
        bool waitsForThePilot = IsThePilot(deferral.GiveWayTarget);
        bool isImmediate = deferral.IsReactionDelay;
        foreach (ParsedBlock block in deferral.Payload.Blocks)
        {
            waitsForThePilot |= (block.Condition is GiveWayCondition giveWay) && IsThePilot(giveWay.TargetCallsign);
            isImmediate &= ReactionDelayed.IsImmediate(block);
            for (int i = 0; i < block.Commands.Count; i++)
            {
                yield return new Given(block.Commands, i, isImmediate, waitsForThePilot);
            }
        }
    }

    private IEnumerable<Given> GivenInTheQueue()
    {
        var behindThePilot = new HashSet<int>();
        foreach (CommandBlock block in aircraft.Queue.Blocks.Where(block => !block.IsApplied && !block.IsPassed))
        {
            if ((block.Trigger is { Type: BlockTriggerType.GiveWay } trigger) && IsThePilot(trigger.TargetCallsign))
            {
                behindThePilot.Add(block.TransmissionId);
            }

            // Null only between a restore and the start of the next second, where the engine reads them from their text again.
            List<ParsedCommand> commands = block.ParsedCommands ?? [];
            for (int i = 0; i < commands.Count; i++)
            {
                yield return new Given(commands, i, IsImmediate: false, behindThePilot.Contains(block.TransmissionId));
            }
        }
    }

    private bool IsThePilot(string? callsign) => string.Equals(callsign, waitingPilot, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The entries onto the runway <paramref name="command"/> clears it for once carried out: at the bars its hold, its follow or its route have,
    /// else at the one beside it, else at any it may come to.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> ClearedBy(ParsedCommand command, bool atAKnownBar, bool elsewhere)
    {
        bool crosses = ClearsAcross(command);
        if (!crosses && !ClearsOnto(command))
        {
            return [];
        }

        List<int> bars = IsBareCross(command) && (BarBeside() is null) && (NextToCross() is { } next) ? [next.NodeId] : [.. KnownBars(crosses)];
        if (bars.Count > 0)
        {
            return bars.SelectMany(bar => AtBar(bar, crosses, atAKnownBar));
        }

        return LahsoHold() is null ? AtAnyBar(crosses, elsewhere) : [new ClearedRunwayEntry(WhereItsRunwayMeets(), null, crosses, elsewhere)];
    }

    /// <summary>At every bar it may come to by a clearance not in effect yet, since nothing says which; where it is when there is none.</summary>
    private IEnumerable<ClearedRunwayEntry> AtAnyBar(bool crosses, bool canBeCancelled)
    {
        if (BarBeside() is { } beside)
        {
            return AtBar(beside.Id, crosses, canBeCancelled);
        }

        List<ClearedRunwayEntry> entries =
        [
            .. (Current is LandingPhase or RunwayExitPhase)
                ? WhereverTheExitLeads(crosses, canBeCancelled)
                : AtAnyOf(RunwayHoldBars.SameSideBars(layout, runway, aircraft.Position), crosses, canBeCancelled),
        ];
        return entries.Count > 0 ? entries : [new ClearedRunwayEntry(aircraft.Position, null, crosses, canBeCancelled)];
    }

    private static bool IsBareCross(ParsedCommand command) => command is CrossRunwayCommand { RunwayIds.Count: 0, HoldShorts.Count: 0 };

    private bool ClearsAcross(ParsedCommand command) =>
        command switch
        {
            CrossRunwayCommand when IsBareCross(command) => IsNextToCross(),
            CrossRunwayCommand cross => cross.RunwayIds.Any(IsThisRunway),
            TaxiCommand { CrossRunways: { } crossed } => crossed.Exists(IsThisRunway),
            ReRouteTaxiCommand { Route.CrossRunways: { } crossed } => crossed.Exists(IsThisRunway),
            ResumeCommand resume => resume.CrossRunways.Any(IsThisRunway),
            _ => false,
        };

    private bool ClearsOnto(ParsedCommand command) =>
        command switch
        {
            LineUpAndWaitCommand lineUp => IsForThisRunway(lineUp.Runway),
            ClearedForTakeoffCommand takeoff => IsForThisRunway(takeoff.Runway),
            _ => false,
        };

    /// <summary>
    /// Whether a line-up or takeoff clearance is for the runway. One that names none is for the runway held short of, else for the assigned one.
    /// </summary>
    private bool IsForThisRunway(string? named)
    {
        if (named is not null)
        {
            return IsThisRunway(named);
        }

        return Current is HoldingShortPhase { ProtectsARunway: true } ? _hold is not null : IsAssigned();
    }

    /// <summary>Whether the runway is the one a CROSS that names none is for: held short of, or the next to hold short of.</summary>
    private bool IsNextToCross() => (BarBeside() is not null) || (LahsoHold() is not null) || (NextToCross() is not null);

    /// <summary>The bar on its route a bare CROSS would clear, when that is one of the runway; held anywhere, it is for that hold instead.</summary>
    private HoldShortPoint? NextToCross() =>
        (Current is not (HoldingShortPhase or RunwayHoldingPhase))
        && (aircraft.ActiveOrStoredTaxiRoute is { } route)
        && (GroundCommandHandler.NextToCross(route) is { } next)
        && CrossingRows.IsCrossingBar(next)
        && IsBarOf(next, runway)
            ? next
            : null;

    /// <summary>The bars of the runway a clearance could be for that its hold, its follow or its route show now.</summary>
    private IEnumerable<int> KnownBars(bool crosses)
    {
        IEnumerable<int> held = _hold is null ? [] : [_hold.HoldShort.NodeId];
        if (_follow is not null)
        {
            return (_hold is null) && (NextBarOfTheFollow() is { } next) ? [next.Id] : held;
        }

        if (!crosses)
        {
            return (_hold is null) && (DepartureBarAhead() is { } bar) ? [bar] : held;
        }

        TaxiRoute?[] routes = [aircraft.Ground.AssignedTaxiRoute, aircraft.Phases?.TaxiRoute];
        return held.Concat(routes.OfType<TaxiRoute>().SelectMany(CrossingsAheadOn).Select(bar => bar.NodeId));
    }

    private IEnumerable<ClearedRunwayEntry> ClearedCrossingsOn(TaxiRoute route) =>
        CrossingsAheadOn(route).Where(bar => bar.IsCleared).SelectMany(bar => AtBar(bar.NodeId, crosses: true, canBeCancelled: true));

    /// <summary>The route's bars of the runway still ahead, cleared or not, less the one it holds at.</summary>
    private IEnumerable<HoldShortPoint> CrossingsAheadOn(TaxiRoute route)
    {
        int? leavesBy = LeavesTheRunwayBy(route);
        return route
            .HoldShortPoints.Where(bar =>
                (bar.NodeId != _hold?.HoldShort.NodeId) && CrossingRows.IsCrossingBar(bar) && IsBarOf(bar, runway) && IsAhead(route, bar)
            )
            .Where(bar => bar.NodeId != leavesBy)
            .OrderBy(route.BindingSegmentIndexAhead);
    }

    /// <summary>
    /// The bar at which a route that starts on the runway leaves it for good; null for a route that starts anywhere else, and for one
    /// that comes back over that bar, where it is a crossing's.
    /// </summary>
    private int? LeavesTheRunwayBy(TaxiRoute route)
    {
        if ((route.Segments.Count == 0) || !IsOnThePavement(route.Segments[0].Edge.FromNode.Position))
        {
            return null;
        }

        HoldShortPoint? first = route
            .Segments.Select(segment => route.HoldOfNode(segment.ToNodeId))
            .FirstOrDefault(bar => (bar is not null) && IsBarOf(bar, runway));
        return first is { ExemptFromNodeId: null } ? first.NodeId : null;
    }

    private bool IsOnThePavement(LatLon at)
    {
        double rightNm = GeoMath.SignedCrossTrackDistanceNm(at, GateTraffic.PointAlong(runway, 0), runway.TrueHeading);
        double alongFt = GateTraffic.AlongFt(at, runway);
        bool isBesideTheEdge = Math.Abs(rightNm) * GeoMath.FeetPerNm > RunwayOccupancy.StrictHalfWidthFt(runway);
        return !isBesideTheEdge && (alongFt >= 0) && (alongFt <= runway.PavementLengthFt);
    }

    private int? DepartureBarAhead() =>
        aircraft.Ground.AssignedTaxiRoute is { } route
            ? route
                .HoldShortPoints.FindLast(bar => (bar.Reason == HoldShortReason.DestinationRunway) && IsBarOf(bar, runway) && IsAhead(route, bar))
                ?.NodeId
            : null;

    private GroundNode? NextBarOfTheFollow() =>
        (Current is FollowingPhase) && (FollowingPhase.DrivenRouteOf(aircraft) is { } route)
            ? route
                .Segments.Skip(Math.Max(0, route.CurrentSegmentIndex))
                .Select(segment => segment.Edge.ToNode)
                .FirstOrDefault(node => RunwayOccupancy.IsBarOf(layout, node.Id, runway))
            : null;

    /// <summary>
    /// The bar of the runway it stands at: held short there, or stopped after an exit with that bar the first ahead, or off the runway itself.
    /// </summary>
    private GroundNode? BarBeside()
    {
        if (_hold is not null)
        {
            return layout.Nodes.GetValueOrDefault(_hold.HoldShort.NodeId);
        }

        return Current is HoldingAfterExitPhase exit ? BarBesideAfter(exit) : null;
    }

    private GroundNode? BarBesideAfter(HoldingAfterExitPhase exit)
    {
        if ((exit.RunwayId is { } left) && IsThisRunway(left))
        {
            return RunwayHoldBars.NearestSameSideBar(layout, runway, aircraft.Position);
        }

        return
            ((aircraft.Ground.CurrentTaxiway ?? exit.ExitTaxiway) is { } taxiway)
            && (layout.WalkToFirstBarAhead(aircraft.Position, aircraft.TrueHeading, taxiway) is { } walk)
            && RunwayOccupancy.IsBarOf(layout, walk[^1].Id, runway)
            ? walk[^1]
            : null;
    }

    /// <summary>The entry by the bar on its taxiway, else where it is.</summary>
    private ClearedRunwayEntry WithNoBarKnown(bool crosses, bool canBeCancelled)
    {
        string? taxiway = (Current as RunwayExitPhase)?.HoldTaxiway ?? aircraft.Ground.CurrentTaxiway;
        return (BarBeside() ?? (taxiway is null ? null : NearestBarOn(taxiway))) is { } bar
            ? new ClearedRunwayEntry(bar.Position, RunwayHoldBars.BarTaxiwayName(bar), crosses, canBeCancelled)
            : new ClearedRunwayEntry(aircraft.Position, null, crosses, canBeCancelled);
    }

    private GroundNode? NearestBarOn(string taxiway) =>
        RunwayHoldBars
            .SameSideBars(layout, runway, aircraft.Position)
            .Where(bar => bar.Edges.Exists(edge => edge.MatchesTaxiway(taxiway)))
            .MinBy(bar => GeoMath.DistanceNm(bar.Position, aircraft.Position));

    private bool IsAheadOfTheAircraft(GroundNode bar) =>
        GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, GeoMath.BearingTo(aircraft.Position, bar.Position)) < 90;

    /// <summary>The hold on another runway, after a LAHSO landing, short of this one.</summary>
    private RunwayHoldingPhase? LahsoHold() => (Current is RunwayHoldingPhase hold) && IsThisRunway(hold.CrossingRunwayId) ? hold : null;

    private LatLon WhereItsRunwayMeets() =>
        (aircraft.Phases?.AssignedRunway is { } landed)
        && (RunwayDepartureSeparation.TryResolveRunwayRelation(runway, landed)?.PrecedingIntersectionFt is { } alongFt)
            ? GateTraffic.PointAlong(runway, alongFt)
            : aircraft.Position;

    private bool HasStoredDeparture() =>
        (
            aircraft.Phases is
            {
                CurrentPhase: TaxiingPhase or HoldingShortPhase or CrossingRunwayPhase,
                DepartureClearance.Type: ClearanceType.ClearedForTakeoff or ClearanceType.LineUpAndWait
            }
        ) && IsAssigned();

    private bool IsAssigned() => RunwaySpawnCall.RunwayOf(aircraft)?.Id.Overlaps(runway.Id) ?? false;

    private static bool IsReleased(HoldingShortPhase hold) => hold.Requirements.Any(requirement => requirement.IsSatisfied);

    private static bool IsBarOf(HoldShortPoint bar, RunwayInfo runway) => (bar.TargetName is { } target) && ClearedRunwayEntry.IsOf(target, runway);

    private static bool IsAhead(TaxiRoute route, HoldShortPoint bar) => route.BindingSegmentIndexAhead(bar) != int.MaxValue;

    private IEnumerable<ClearedRunwayEntry> AtBar(int nodeId, bool crosses, bool canBeCancelled) =>
        layout.Nodes.TryGetValue(nodeId, out GroundNode? bar)
            ? [new ClearedRunwayEntry(bar.Position, RunwayHoldBars.BarTaxiwayName(bar), crosses, canBeCancelled)]
            : [];
}
