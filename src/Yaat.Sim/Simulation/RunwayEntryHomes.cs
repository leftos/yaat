using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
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
/// <param name="isSoloRoom">Whether the room is a solo student's, where a taxi clears no crossing by itself.</param>
internal sealed class RunwayEntryHomes(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout layout, string waitingPilot, bool isSoloRoom)
{
    /// <summary>The follow it is on, or takes up again behind the hold or the crossing it is in; its assigned route is then stale.</summary>
    private readonly FollowingPhase? _follow = aircraft.Phases is { CurrentPhase: FollowingPhase or HoldingShortPhase or CrossingRunwayPhase } phases
        ? phases.Phases.Skip(phases.CurrentIndex).OfType<FollowingPhase>().FirstOrDefault()
        : null;

    /// <summary>The hold it is in at a bar of the runway.</summary>
    private readonly HoldingShortPhase? _hold =
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true } hold) && IsBarOf(hold.HoldShort, runway) ? hold : null;

    private readonly Lazy<IReadOnlySet<int>> _waitingTaxis = new(() =>
        GivenForLater.WaitingTaxis(aircraft.DeferredDispatches, WaitingIn(aircraft), CommandsOf)
    );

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
            .. OnAQueuedClearance(),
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
            .SelectMany(given => LessThoseHeldShortOf(given.What, OnceCarriedOut(given.What)));

    /// <summary>A crossing of the runway that a queued line-up or takeoff clearance carries (<see cref="CarriesAcross"/>).</summary>
    private IEnumerable<ClearedRunwayEntry> OnAQueuedClearance() =>
        GivenInTheQueue()
            .Where(given => !given.WaitsForThePilot && CarriesAcross(given.What))
            .SelectMany(given => WhereItIsCarriedAcross(given.What));

    /// <summary>
    /// Whether <paramref name="given"/> is a clearance that would take the aircraft across the runway from where it holds, by a crossing it carries.
    /// Only held short of a taxiway does it use one: anywhere else the CROSS itself has cleared the bar. While that CROSS waits too, it is the one
    /// that counts.
    /// </summary>
    public bool CarriesAcross(GivenForLater given) =>
        CarriesACrossing(given)
        && (GroundCommandHandler.HeldShortTaxiway(aircraft) is not null)
        && !given.Before.OfType<CrossRunwayCommand>().Any(cross => cross.RunwayIds.Any(IsThisRunway));

    /// <summary>
    /// Whether a hold short of the runway, at <paramref name="onTaxiway"/> when that is given, takes the crossing off the clearance
    /// <paramref name="given"/>, wherever the aircraft is by now.
    /// </summary>
    public bool LosesItsCarriedCrossing(GivenForLater given, string? onTaxiway) =>
        CarriesACrossing(given) && ((onTaxiway is null) || WhereItIsCarriedAcross(given).Any(entry => IsAtABarOn(entry, onTaxiway)));

    private bool CarriesACrossing(GivenForLater given) =>
        (given.Command is LineUpAndWaitCommand or ClearedForTakeoffCommand or ClearedTakeoffPresentCommand)
        && given.CarriedCrossings.Any(IsThisRunway);

    /// <summary>At the bars a CROSS of the runway would be for.</summary>
    private IEnumerable<ClearedRunwayEntry> WhereItIsCarriedAcross(GivenForLater given)
    {
        List<int> bars = [.. KnownBars(crosses: true)];
        return bars.Count > 0
            ? bars.SelectMany(bar => AtBar(bar, crosses: true, canBeCancelled: true))
            : AtAnyBar(given, crosses: true, canBeCancelled: true);
    }

    /// <summary>
    /// The entries <paramref name="given"/> clears it for once its condition is met, whatever it is told to hold short of with it. Told to go on
    /// at a bar of the runway it goes across there, whether or not the crossing is named, and told to taxi where a taxi clears that crossing.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> OnceCarriedOut(GivenForLater given) =>
        !ClearsAcross(given) && ReleasesTheBarBeside(given) && (BarBeside() is { } bar)
            ? AtBar(bar.Id, crosses: true, canBeCancelled: true)
            : ClearedBy(given, atAKnownBar: true, elsewhere: true);

    /// <summary>
    /// Whether a hold short of the runway takes something from <paramref name="given"/>, which waits for its condition: a clearance across it, or
    /// onto it, at <paramref name="onTaxiway"/> when that is given.
    /// </summary>
    public bool IsTakenBack(GivenForLater given, string? onTaxiway) =>
        !IsHeldShort(given, onTaxiway) && OnceCarriedOut(given).Any(entry => (onTaxiway is null) || IsAtABarOn(entry, onTaxiway));

    /// <summary>
    /// Whether <paramref name="given"/> has the aircraft taxi, or clears a taxi of its transmission, or one that waits beside it, across the
    /// runway, or may by then, as a bare CROSS behind a RES. A follow stops at every bar it is not cleared across, so it is none.
    /// </summary>
    public bool IsPartOfATaxi(GivenForLater given) =>
        IsTaxi(given.Command)
        || (
            (given.Command is CrossRunwayCommand)
            && (IsBareCross(given.Command) || ClearsAcross(given))
            && (IsForAWaitingTaxi(given) || given.Before.Concat(given.Block).Any(IsTaxi))
        );

    /// <summary>
    /// Whether <paramref name="given"/> is a bare CROSS behind a RES while the next bar is another runway's. It stays for that bar, and may be
    /// for this runway's once the aircraft is past it.
    /// </summary>
    public bool IsForAnotherBarBehindARes(GivenForLater given) =>
        IsBareCross(given.Command) && !IsForWhateverBarIsNext(given) && !ClearsAcross(given);

    /// <summary>
    /// Whether <paramref name="given"/>, or a command behind it in its block, holds short of the runway: everywhere, or at
    /// <paramref name="onTaxiway"/> when that is given.
    /// </summary>
    public bool IsHeldShort(GivenForLater given, string? onTaxiway) =>
        !ClearsOnto(given.Command) && HoldShortsBehind(given).Any(target => Covers(target, onTaxiway));

    private static bool IsTaxi(ParsedCommand command) => (command is ResumeCommand) || IsNewRoute(command);

    internal static bool IsNewRoute(ParsedCommand command) => command is TaxiCommand or TaxiAutoCommand or ReRouteTaxiCommand;

    private static bool Covers(HoldShortTarget target, string? onTaxiway) =>
        (target.OnTaxiway is null) || string.Equals(target.OnTaxiway, onTaxiway, StringComparison.OrdinalIgnoreCase);

    public bool IsThisRunway(string designator) => ClearedRunwayEntry.IsOf(designator, runway);

    private bool IsAtABarOn(ClearedRunwayEntry entry, string taxiway) =>
        layout.Nodes.Values.Any(node =>
            (node.Position == entry.At) && RunwayOccupancy.IsBarOf(layout, node.Id, runway) && node.Edges.Exists(edge => edge.MatchesTaxiway(taxiway))
        );

    /// <summary>
    /// A route from the bar releases it without a CROSS where a taxi clears that crossing, and so does going on from a hold there that is no
    /// departure's.
    /// </summary>
    private bool ReleasesTheBarBeside(GivenForLater given) =>
        ((given.Command is TaxiCommand or TaxiAutoCommand) && GroundCommandHandler.TaxiClearsHeldCrossing(isSoloRoom, given.IsControllerAi))
        || ((given.Command is ResumeCommand) && ((_hold is null) || CrossingRows.IsCrossingBar(_hold.HoldShort)));

    /// <summary>
    /// <paramref name="entries"/> less those at a bar <paramref name="given"/>, or a command behind it in its block, holds short at. A clearance
    /// onto the runway is no crossing, and stays.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> LessThoseHeldShortOf(GivenForLater given, IEnumerable<ClearedRunwayEntry> entries)
    {
        if (ClearsOnto(given.Command))
        {
            return entries;
        }

        List<HoldShortTarget> holds = [.. HoldShortsBehind(given)];
        return entries.Where(entry => !holds.Exists(target => (target.OnTaxiway is not { } taxiway) || IsAtABarOn(entry, taxiway)));
    }

    /// <summary>The hold shorts of the runway given with the command or behind it in its block.</summary>
    private IEnumerable<HoldShortTarget> HoldShortsBehind(GivenForLater given) =>
        given.Block.Skip(given.Index).SelectMany(HoldShortsOf).Where(IsHoldShortOfIt);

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

    private bool IsHoldShortOfIt(HoldShortTarget target) => !target.IsSpot && CommandParser.IsRunwayArg(target.Target) && IsThisRunway(target.Target);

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
        ParsedCommand command = given.What.Command;
        bool movesIt = IsTaxi(command) || (command is FollowGroundCommand);
        return LessThoseHeldShortOf(
            given.What,
            movesIt && !MayCrossElsewhere(given.What) && (BarBeside() is { } bar)
                ? AtBar(bar.Id, crosses: true, canBeCancelled: false)
                : ClearedBy(given.What, atAKnownBar: !movesIt && given.What.IsImmediate, elsewhere: false)
        );
    }

    /// <summary>A command it has been given and has not carried out.</summary>
    /// <param name="What">The command, in its transmission.</param>
    /// <param name="WaitsForThePilot">Whether it waits for the pilot who waits for this aircraft.</param>
    private readonly record struct Given(GivenForLater What, bool WaitsForThePilot);

    private IEnumerable<Given> GivenIn(DeferredDispatch deferral)
    {
        bool waitsForThePilot = IsThePilot(deferral.GiveWayTarget);
        foreach (GivenForLater start in GivenForLater.StartsOfBlocks(deferral, _waitingTaxis.Value))
        {
            ParsedBlock block = deferral.Payload.Blocks[start.BlockIndex];
            waitsForThePilot |= (block.Condition is GiveWayCondition giveWay) && IsThePilot(giveWay.TargetCallsign);
            foreach (GivenForLater given in start.InItsBlock)
            {
                yield return new Given(given, waitsForThePilot);
            }
        }
    }

    private static List<CommandBlock> WaitingIn(AircraftState aircraft) =>
        aircraft.Queue.Blocks.FindAll(block => !block.IsApplied && !block.IsPassed);

    /// <summary>
    /// The commands are null only between a restore and the start of the next second, where the engine reads them from their text again.
    /// </summary>
    private static IReadOnlyList<ParsedCommand> CommandsOf(CommandBlock block) => block.ParsedCommands ?? [];

    private IEnumerable<Given> GivenInTheQueue()
    {
        var behindThePilot = new HashSet<int>();
        foreach ((CommandBlock block, GivenForLater start) in GivenForLater.StartsOfBlocks(WaitingIn(aircraft), CommandsOf, _waitingTaxis.Value))
        {
            if ((block.Trigger is { Type: BlockTriggerType.GiveWay } trigger) && IsThePilot(trigger.TargetCallsign))
            {
                behindThePilot.Add(block.TransmissionId);
            }

            foreach (GivenForLater given in start.InItsBlock)
            {
                yield return new Given(given, behindThePilot.Contains(block.TransmissionId));
            }
        }
    }

    private bool IsThePilot(string? callsign) => string.Equals(callsign, waitingPilot, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The entries onto the runway <paramref name="given"/> clears it for once carried out: at the bars its hold, its follow or its route have,
    /// else at the one beside it, else at any it may come to.
    /// </summary>
    private IEnumerable<ClearedRunwayEntry> ClearedBy(GivenForLater given, bool atAKnownBar, bool elsewhere)
    {
        bool crosses = ClearsAcross(given);
        if (!crosses && !ClearsOnto(given.Command))
        {
            return [];
        }

        List<int> bars = BarsNamedBy(given, crosses);
        if (bars.Count > 0)
        {
            return bars.SelectMany(bar => AtBar(bar, crosses, atAKnownBar));
        }

        return LahsoHold() is null ? AtAnyBar(given, crosses, elsewhere) : [new ClearedRunwayEntry(WhereItsRunwayMeets(), null, crosses, elsewhere)];
    }

    private List<int> BarsNamedBy(GivenForLater given, bool crosses)
    {
        if (IsOnANewRoute(given))
        {
            return [];
        }

        HoldShortPoint? next = IsBareCross(given.Command) && (BarBeside() is null) ? NextToCross() : null;
        IEnumerable<int> first = next is null ? [] : [next.NodeId];
        if (IsForWhateverBarIsNext(given))
        {
            return [.. first.Concat(BarsForABareCross()).Distinct()];
        }

        return [.. next is null ? KnownBars(crosses) : first];
    }

    /// <summary>
    /// Whether the command is for a route that replaces the one the aircraft has, whose bars then say nothing: a taxi, or a crossing given behind
    /// one in its transmission, ahead of one in its block, which carries it onto its route, or for one that waits beside it.
    /// </summary>
    private static bool IsOnANewRoute(GivenForLater given) =>
        IsNewRoute(given.Command) || (IsCrossing(given.Command) && (IsForAWaitingTaxi(given) || given.Before.Concat(given.Block).Any(IsNewRoute)));

    /// <summary>
    /// Whether the crossing may be for the route of a taxi given in another transmission, which the aircraft does not have yet. A bare CROSS the
    /// pilot is only reacting to is for the next bar of the route it has.
    /// </summary>
    private static bool IsForAWaitingTaxi(GivenForLater given) =>
        given.AnotherTaxiWaits && IsCrossing(given.Command) && (!IsBareCross(given.Command) || IsForWhateverBarIsNext(given));

    /// <summary>
    /// Whether it is a bare CROSS that waits and of which nothing says at which bar it will come due: it clears whichever is next by then. Behind a
    /// taxi of its own it is for that taxi's route, and behind a RES of its own for the bar that is next now, unless a taxi of another transmission
    /// waits. Every hold short of a runway takes it back, and it counts for each runway ahead.
    /// </summary>
    public static bool IsForWhateverBarIsNext(GivenForLater given) =>
        IsBareCross(given.Command) && !given.IsImmediate && !given.Before.Any(IsNewRoute) && (given.AnotherTaxiWaits || !given.Before.Any(IsTaxi));

    /// <summary>Whether the command is a CROSS, or a RES that names the runways to cross.</summary>
    private static bool IsCrossing(ParsedCommand command) => command is CrossRunwayCommand or ResumeCommand { CrossRunways.Count: > 0 };

    /// <summary>
    /// Whether the crossing may be at another bar than the one the aircraft stands at: its route is not known yet, and it is told to hold short
    /// at one place.
    /// </summary>
    private bool MayCrossElsewhere(GivenForLater given) =>
        IsOnANewRoute(given) && ClearsAcross(given) && HoldShortsBehind(given).Any(target => target.OnTaxiway is not null);

    /// <summary>At every bar it may come to by a clearance not in effect yet, since nothing says which; where it is when there is none.</summary>
    private IEnumerable<ClearedRunwayEntry> AtAnyBar(GivenForLater given, bool crosses, bool canBeCancelled)
    {
        if (BarBeside() is { } beside)
        {
            IEnumerable<ClearedRunwayEntry> there = AtBar(beside.Id, crosses, canBeCancelled);
            IEnumerable<GroundNode> others = RunwayHoldBars.SameSideBars(layout, runway, aircraft.Position).Where(bar => bar.Id != beside.Id);
            bool isForAnyBar = IsForWhateverBarIsNext(given) && IsForAWaitingTaxi(given);
            return isForAnyBar || MayCrossElsewhere(given) ? there.Concat(AtAnyOf(others, crosses, canBeCancelled)) : there;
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

    /// <summary>
    /// Whether the command clears it across the runway, or may. Hold shorts and the simulated tower's list both read a bare CROSS here.
    /// </summary>
    public bool ClearsAcross(GivenForLater given) =>
        given.Command switch
        {
            CrossRunwayCommand when IsBareCross(given.Command) => MayBareCrossClearIt(given),
            CrossRunwayCommand cross => cross.RunwayIds.Any(IsThisRunway),
            TaxiCommand { CrossRunways: { } crossed } => crossed.Exists(IsThisRunway),
            ReRouteTaxiCommand { Route.CrossRunways: { } crossed } => crossed.Exists(IsThisRunway),
            ResumeCommand resume => resume.CrossRunways.Any(IsThisRunway),
            _ => false,
        };

    /// <summary>
    /// Which bar a bare CROSS behind a taxi will be for is not known before the taxi is carried out, so it counts for each runway, and so does one
    /// that waits while a new route does. Without one it may be for each runway ahead on the route the aircraft has, or for the next alone.
    /// </summary>
    private bool MayBareCrossClearIt(GivenForLater given) =>
        given.Before.Any(IsNewRoute) || IsNextToCross() || (IsForWhateverBarIsNext(given) && (IsOnANewRoute(given) || BarsForABareCross().Any()));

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

    /// <summary>
    /// The bar on its route a bare CROSS would clear, when that is one of the runway; held anywhere, it is for that hold instead. At the
    /// departure's own bar it takes the route on across.
    /// </summary>
    private HoldShortPoint? NextToCross() =>
        (Current is not (HoldingShortPhase or RunwayHoldingPhase))
        && (aircraft.ActiveOrStoredTaxiRoute is { } route)
        && (GroundCommandHandler.NextToCross(route) is { } next)
        && IsForABareCross(next)
        && IsBarOf(next, runway)
            ? next
            : null;

    /// <summary>A follower's assigned route is stale, so the departure's bar on it says nothing.</summary>
    private bool IsForABareCross(HoldShortPoint bar) => _follow is null ? HoldingShortPhase.ProtectsRunway(bar) : CrossingRows.IsCrossingBar(bar);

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

        return held.Concat(Routes().SelectMany(CrossingsAheadOn).Select(bar => bar.NodeId));
    }

    /// <summary>The bars of the runway a bare CROSS that waits may be for: those of its crossings, and the departure's own bar.</summary>
    private IEnumerable<int> BarsForABareCross() =>
        KnownBars(crosses: true).Concat(_follow is null ? Routes().Select(DepartureBarAheadOn).OfType<int>() : []);

    /// <summary>The route it has, and the one stored for after the rollout or the exit.</summary>
    private IEnumerable<TaxiRoute> Routes() => new[] { aircraft.Ground.AssignedTaxiRoute, aircraft.Phases?.TaxiRoute }.OfType<TaxiRoute>();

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

    private int? DepartureBarAhead() => aircraft.Ground.AssignedTaxiRoute is { } route ? DepartureBarAheadOn(route) : null;

    private int? DepartureBarAheadOn(TaxiRoute route) =>
        route
            .HoldShortPoints.FindLast(bar => (bar.Reason == HoldShortReason.DestinationRunway) && IsBarOf(bar, runway) && IsAhead(route, bar))
            ?.NodeId;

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

    /// <summary>
    /// Whether it has a line-up or takeoff clearance for the end of its way: stored, or, over a crossing that ends at the departure bar, turned into
    /// the departure phases behind that crossing already.
    /// </summary>
    private bool HasStoredDeparture() =>
        (aircraft.Phases is { CurrentPhase: TaxiingPhase or HoldingShortPhase or CrossingRunwayPhase } phases)
        && (
            (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff or ClearanceType.LineUpAndWait })
            || (!RunwayClearance.IsGoingOnFromTheBar(aircraft) && phases.Phases.Skip(phases.CurrentIndex + 1).Any(phase => phase is LineUpPhase))
        )
        && IsAssigned();

    private bool IsAssigned() => RunwaySpawnCall.RunwayOf(aircraft)?.Id.Overlaps(runway.Id) ?? false;

    private static bool IsReleased(HoldingShortPhase hold) => hold.Requirements.Any(requirement => requirement.IsSatisfied);

    private static bool IsBarOf(HoldShortPoint bar, RunwayInfo runway) => (bar.TargetName is { } target) && ClearedRunwayEntry.IsOf(target, runway);

    private static bool IsAhead(TaxiRoute route, HoldShortPoint bar) => route.BindingSegmentIndexAhead(bar) != int.MaxValue;

    private IEnumerable<ClearedRunwayEntry> AtBar(int nodeId, bool crosses, bool canBeCancelled) =>
        layout.Nodes.TryGetValue(nodeId, out GroundNode? bar)
            ? [new ClearedRunwayEntry(bar.Position, RunwayHoldBars.BarTaxiwayName(bar), crosses, canBeCancelled)]
            : [];
}
