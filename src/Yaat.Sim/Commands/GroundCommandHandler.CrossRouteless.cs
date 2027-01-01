using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// <c>CROSS {runway}</c> to an arrival with no taxi route: on the landing rollout or during the runway exit it pre-clears the
/// crossing of the parallel runway the exit leads across (<see cref="PhaseList.PreClearedCrossing"/>, which the exit moves onto
/// its pull-up route's bar); stopped at that runway's bar after the exit, or at the runway bar a completed route ends at, it builds
/// the crossing along the taxiway the aircraft stands on to past the far bar and starts it, as the pull-up crossing does.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>A crossing to build from <paramref name="NearBar"/>, a runway's bar, along <paramref name="Taxiway"/> across that runway.</summary>
    internal sealed record CrossingFromBar(AirportGroundLayout Layout, GroundNode NearBar, string Taxiway)
    {
        /// <summary>
        /// The walk the route starts with, from the edge the aircraft stands on along the taxiway to <see cref="NearBar"/> (its last
        /// node, <see cref="AirportGroundLayout.WalkToFirstBarAhead"/>); null for a route that starts at the bar.
        /// </summary>
        public List<GroundNode>? Approach { get; init; }
    }

    /// <summary>
    /// The route from <paramref name="crossing"/>'s near bar along its taxiway across the bar's runway to the far bar, the near bar
    /// cleared: the crossing half of the exit's pull-up route (<see cref="AirportGroundLayout.WalkAcrossToFarHoldShort"/>), with
    /// its hold-shorts placed as the pull-up places them; with an approach walk, the route starts with it, so the implicit
    /// hold-shorts see the whole route. Null when the taxiway does not carry on across the runway from the bar.
    /// </summary>
    internal static TaxiRoute? BuildCrossingFromBar(CrossingFromBar crossing, AircraftState aircraft, ActiveRunways activeRunways)
    {
        (AirportGroundLayout layout, GroundNode nearBar, string taxiway) = crossing;
        if (
            (nearBar.RunwayId is not { } runwayId)
            || (CrossingPath(crossing, runwayId) is not { } path)
            || (RouteAlong(layout, path, taxiway, aircraft, activeRunways) is not { } route)
        )
        {
            return null;
        }

        ClearCrossingAt(route, nearBar.Id);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.CrossingFromBarAlong(aircraft.Callsign, runwayId, nearBar.Id, taxiway, string.Join("→", path.Select(n => n.Id)));
        }

        return route;
    }

    /// <summary>
    /// The route from where the aircraft stands along <paramref name="path"/> on <paramref name="taxiway"/>, holding short at every runway
    /// bar it enters, none cleared. Null when two nodes of the path are not joined.
    /// </summary>
    private static TaxiRoute? RouteAlong(
        AirportGroundLayout layout,
        List<GroundNode> path,
        string taxiway,
        AircraftState aircraft,
        ActiveRunways activeRunways
    )
    {
        if (RunwayExitPhase.BuildRouteSegments(path, taxiway) is not { } segments)
        {
            return null;
        }

        var holdShorts = new List<HoldShortPoint>();
        HoldShortAnnotator.AddImplicitRunwayHoldShorts(layout, segments, holdShorts, StartPose.Of(aircraft));
        var route = new TaxiRoute { Segments = segments, HoldShortPoints = holdShorts };
        HoldShortAnnotator.ComputeHoldShortPositions(
            layout,
            route,
            AircraftLength.ResolveFt(aircraft.AircraftType),
            aircraft.Position,
            RunwayCrossingEnd.TailOverNamer(aircraft.Position, layout, activeRunways, aircraft.Phases?.AssignedRunway)
        );
        return route;
    }

    /// <summary>Clears every hold-short of <paramref name="route"/> at <paramref name="barNodeId"/>.</summary>
    internal static void ClearCrossingAt(TaxiRoute route, int barNodeId)
    {
        foreach (HoldShortPoint hs in route.HoldShortPoints.Where(hs => hs.NodeId == barNodeId))
        {
            hs.IsCleared = true;
        }
    }

    /// <summary>
    /// The node path of <paramref name="crossing"/>'s route: its approach walk, then on across <paramref name="runwayId"/> from the
    /// bar away from the node before it; with no approach, the walk across from the bar alone (<see cref="WalkAcrossFrom"/>).
    /// Null when the taxiway does not carry on across the runway.
    /// </summary>
    private static List<GroundNode>? CrossingPath(CrossingFromBar crossing, RunwayIdentifier runwayId)
    {
        if (crossing.Approach is not { Count: >= 2 } approach)
        {
            return WalkAcrossFrom(crossing, runwayId);
        }

        List<GroundNode>? across = AirportGroundLayout.WalkAcrossToFarHoldShort(crossing.NearBar, approach[^2].Id, crossing.Taxiway, runwayId);
        return (across is null) ? null : [.. approach, .. across.Skip(1)];
    }

    /// <summary>
    /// The walk from the near bar across <paramref name="runwayId"/> to its far bar, along the taxiway in whichever direction
    /// crosses it.
    /// </summary>
    private static List<GroundNode>? WalkAcrossFrom(CrossingFromBar crossing, RunwayIdentifier runwayId) =>
        crossing
            .NearBar.Edges.Where(edge => edge.MatchesTaxiway(crossing.Taxiway))
            .Select(edge =>
                AirportGroundLayout.WalkAcrossToFarHoldShort(crossing.NearBar, edge.OtherNodeId(crossing.NearBar.Id), crossing.Taxiway, runwayId)
            )
            .FirstOrDefault(path => path is not null);

    /// <summary>
    /// Whether a single-runway <c>CROSS</c> is tried without a route first: none assigned, or a completed one, or the aircraft on its
    /// landing rollout, in its runway exit or holding after it, where an assigned route can only be an earlier taxi's (it is not
    /// cleared at takeoff).
    /// </summary>
    private static bool MayCrossWithoutRoute(AircraftState aircraft, TaxiRoute? route) =>
        (route is null) || route.IsComplete || (aircraft.Phases?.CurrentPhase is LandingPhase or RunwayExitPhase or HoldingAfterExitPhase);

    /// <summary>
    /// A single-runway <c>CROSS</c> tried without a route (<see cref="MayCrossWithoutRoute"/>, <see cref="TryCrossWithoutRoute"/>),
    /// else refused for want of one when there is none; null when the route's own pre-clearance applies.
    /// </summary>
    private static CommandResult? TryCrossRoutelessOrRefuse(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        TaxiRoute? route = aircraft.ActiveOrStoredTaxiRoute;
        if (MayCrossWithoutRoute(aircraft, route) && (TryCrossWithoutRoute(aircraft, cross, layout, activeRunways) is { } routeless))
        {
            return routeless;
        }

        return (route is null) ? new CommandResult(false, "No taxi route assigned") : null;
    }

    /// <summary>
    /// A single-runway <c>CROSS</c> with no route to pre-clear on: on the rollout or in the runway exit (no route stored behind the
    /// exit, <see cref="PhaseList.TaxiRoute"/>), or stopped after the exit or at the end of a completed route. Null when none of
    /// these applies, so the caller's own refusal stands.
    /// </summary>
    private static CommandResult? TryCrossWithoutRoute(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if ((ResolvedLayout(aircraft, layout) is not { } groundLayout) || !IsRunwayName(cross.RunwayIds[0]))
        {
            return null;
        }

        bool noRoute = aircraft.Phases?.TaxiRoute is null;
        return aircraft.Phases?.CurrentPhase switch
        {
            RunwayExitPhase exit when noRoute => TryPreClearDuringExit(aircraft, exit, cross),
            LandingPhase when noRoute => PreClearOnRollout(aircraft, cross),
            _ => TryCrossFromStandingBar(aircraft, cross, groundLayout, activeRunways),
        };
    }

    /// <summary>
    /// A bare <c>CROSS</c> with no route, stopped after the exit: the crossing of the runway whose line the nose stopped at (a
    /// crossover too short for the aircraft, <see cref="HoldingAfterExitPhase.HeldShortOfRunway"/>), else of the runway whose bar
    /// is the first one ahead along the taxiway (<see cref="FirstBarAheadRunway"/>). Null otherwise, and with no bar ahead.
    /// </summary>
    private static CommandResult? TryBareCrossWithoutRoute(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if ((aircraft.Phases?.CurrentPhase is not HoldingAfterExitPhase holding) || (ResolvedLayout(aircraft, layout) is not { } groundLayout))
        {
            return null;
        }

        string? runway = holding.HeldShortOfRunway ?? FirstBarAheadRunway(aircraft, groundLayout, activeRunways);
        return (runway is null) ? null : TryCrossFromStandingBar(aircraft, cross with { RunwayIds = [runway] }, groundLayout, activeRunways);
    }

    /// <summary>
    /// The runway end the first bar ahead along the aircraft's taxiway belongs to, named as a hold short of it is
    /// (<c>RunwayTailClearance.HeldShortRunwayEnd</c>);
    /// null with no bar ahead.
    /// </summary>
    private static string? FirstBarAheadRunway(AircraftState aircraft, AirportGroundLayout layout, ActiveRunways activeRunways) =>
        (aircraft.Ground.CurrentTaxiway is { } taxiway) && (FirstBarAhead(aircraft, layout, taxiway) is { } walk)
            ? RunwayTailClearance.HeldShortRunwayEnd(layout, walk[^1], aircraft.Phases?.AssignedRunway, aircraft, activeRunways)
            : null;

    /// <summary>
    /// The walk forward from the aircraft along <paramref name="taxiway"/> to the first runway bar ahead
    /// (<see cref="AirportGroundLayout.WalkToFirstBarAhead"/>); null when there is none.
    /// </summary>
    private static List<GroundNode>? FirstBarAhead(AircraftState aircraft, AirportGroundLayout layout, string taxiway) =>
        layout.WalkToFirstBarAhead(aircraft.Position, aircraft.TrueHeading, taxiway);

    /// <summary>
    /// <c>CROSS {runway}</c> in the runway exit. Once the exit is chosen, it is stored (<see cref="PhaseList.PreClearedCrossing"/>)
    /// when the exit leads across that runway, and read back with where it crosses ("cross runway 19R at H"); refused, nothing
    /// stored, when it leads to no crossing of it. Before the exit is chosen it is taken as on the rollout (null when that does not
    /// apply).
    /// </summary>
    private static CommandResult? TryPreClearDuringExit(AircraftState aircraft, RunwayExitPhase exit, CrossRunwayCommand cross)
    {
        string target = cross.RunwayIds[0];
        string display = RunwayIdentifier.ToDisplayDesignator(target);
        if (exit.HoldTaxiway is not { } taxiway)
        {
            return (aircraft.Phases?.ReportedNoExitAhead == true)
                ? new CommandResult(false, $"CROSS {display}: no exit ahead leads to runway {display}")
                : PreClearOnRollout(aircraft, cross);
        }

        List<RunwayIdentifier> ahead = exit.RunwaysCrossableAhead(aircraft.Phases?.RequestedExit?.HoldShortRunway);
        if (!ahead.Exists(runway => runway.Contains(target)))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.CROSSRefusedInTheExitLeads(aircraft.Callsign, display, taxiway, (ahead.Count == 0) ? "none" : string.Join(", ", ahead));
            }

            return new CommandResult(false, $"CROSS {display}: exit {taxiway} does not lead to runway {display}");
        }

        aircraft.Phases!.PreClearedCrossing = target;
        Log.CROSSStoredInTheExitOnto(aircraft.Callsign, display, taxiway);

        return CommandDispatcher.Ok($"Cross {target}") with
        {
            PilotReadback = CrossAtHoldReadback(aircraft, cross, taxiway),
        };
    }

    /// <summary>
    /// <c>CROSS {runway}</c> on the rollout before an exit is chosen: stored (<see cref="PhaseList.PreClearedCrossing"/>) for the
    /// exit to apply, with the exit pick biased toward that runway's side as an EL/ER sets it, unless an exit instruction already
    /// stands (<see cref="ExitPreference.NamesExit"/>); a hold-short alone is kept on the biased preference. With an exit instructed
    /// that holds short of a runway (<see cref="ExitPreference.HoldShortRunway"/>), a CROSS of that runway is stored too, with no
    /// bias, once it is on that exit's path. Read back as the crossing alone; no taxiway is known yet. Null when the runway is
    /// neither (the landing runway itself, a LAHSO runway), so the caller's refusal stands.
    /// </summary>
    private static CommandResult? PreClearOnRollout(AircraftState aircraft, CrossRunwayCommand cross)
    {
        string target = cross.RunwayIds[0];
        PhaseList phases = aircraft.Phases!;
        if (SideToward(phases.AssignedRunway?.Designator, target) is { } side)
        {
            BiasExitTowardCrossing(phases, side);
        }
        else if (!IsHeldRunwayOnExitPath(aircraft, target))
        {
            return null;
        }

        phases.PreClearedCrossing = target;
        Log.CROSSStoredOnTheRolloutExit(aircraft.Callsign, target, phases.RequestedExit?.Side);

        HandlerReadback? readback =
            (PhraseologyVerbalizer.VerbalizeTerminal(cross) is { } terminal) && (PhraseologyVerbalizer.Verbalize(cross) is { } spoken)
                ? new HandlerReadback(CanonicalCommandType.CrossRunway, new PilotSpeechText(terminal, spoken))
                : null;
        return CommandDispatcher.Ok($"Cross {target}") with { PilotReadback = readback };
    }

    /// <summary>
    /// Biases the exit pick toward <paramref name="side"/>, a rollout <c>CROSS</c>'s runway side, as an EL/ER sets it, unless a
    /// standing preference names an exit; a standing hold-short (<see cref="ExitPreference.HoldShortRunway"/>) is carried onto it.
    /// </summary>
    private static void BiasExitTowardCrossing(PhaseList phases, ExitSide side)
    {
        if (phases.RequestedExit?.NamesExit == true)
        {
            return;
        }

        phases.RequestedExit = new ExitPreference { Side = side, HoldShortRunway = phases.RequestedExit?.HoldShortRunway };
        phases.CrossExitPreference = phases.RequestedExit;
    }

    /// <summary>
    /// Whether <paramref name="target"/> is the runway an instructed exit holds short of (<see cref="ExitPreference.HoldShortRunway"/>
    /// on a preference that names an exit) and that exit's path leads across it (<see cref="ExitPathCrossingOf"/>).
    /// </summary>
    private static bool IsHeldRunwayOnExitPath(AircraftState aircraft, string target)
    {
        if (aircraft.Phases?.RequestedExit is not { NamesExit: true, HoldShortRunway: { } held })
        {
            return false;
        }

        return (ExitPathCrossingOf(aircraft, new HoldShortTarget(held, null, IsSpot: false), null) is { } crossed)
            && RunwayIdentifier.Parse(crossed).Contains(target);
    }

    /// <summary>
    /// The side of <paramref name="landing"/> (an end, e.g. <c>19L</c>) that <paramref name="target"/>, a parallel runway, lies on:
    /// by the end of it with the same number, L left of C left of R. Null when it is not a parallel of the landing runway.
    /// </summary>
    private static ExitSide? SideToward(string? landing, string target)
    {
        if ((landing is null) || (RunwayEndParts(landing) is not { } own))
        {
            return null;
        }

        var targetId = RunwayIdentifier.Parse(target);
        string[] ends = [targetId.End1, targetId.End2];
        foreach (string end in ends)
        {
            if ((RunwayEndParts(end) is { } other) && (other.Number == own.Number) && (other.Order != own.Order))
            {
                return (other.Order > own.Order) ? ExitSide.Right : ExitSide.Left;
            }
        }

        return null;
    }

    /// <summary>A runway end's number and its suffix's order across the field (L 0, C 1, R 2, none 1); null when it has no number.</summary>
    private static (int Number, int Order)? RunwayEndParts(string end)
    {
        string digits = new([.. end.TakeWhile(char.IsDigit)]);
        if (!int.TryParse(digits, out int number))
        {
            return null;
        }

        int order = end[digits.Length..].ToUpperInvariant() switch
        {
            "L" => 0,
            "R" => 2,
            _ => 1,
        };
        return (number, order);
    }

    /// <summary>
    /// <c>CROSS {runway}</c> stopped after the runway exit with no route (<see cref="TryCrossAfterExit"/>), or at rest at the end of
    /// a completed route: at the runway's bar on the taxiway it stands on, the crossing along that taxiway to past the far bar
    /// starts, read back with where it crosses. Null otherwise, so the route's own handling applies.
    /// </summary>
    private static CommandResult? TryCrossFromStandingBar(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        bool afterExit = aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase;
        if ((!afterExit && !StandsAtRouteEnd(aircraft)) || (aircraft.Ground.CurrentTaxiway is not { } taxiway))
        {
            return null;
        }

        if (afterExit)
        {
            return TryCrossAfterExit(aircraft, cross, layout, activeRunways, taxiway);
        }

        string target = cross.RunwayIds[0];
        if (StandingBar(aircraft, layout, target, taxiway) is not { } bar)
        {
            return null;
        }

        if (BuildCrossingFromBar(new CrossingFromBar(layout, bar, taxiway), aircraft, activeRunways) is not { } route)
        {
            return TaxiwayDoesNotCross(RunwayIdentifier.ToDisplayDesignator(target), taxiway);
        }

        StartCrossingFromStand(aircraft, route, bar, layout, activeRunways);
        return CommandDispatcher.Ok($"Cross {target}") with { PilotReadback = CrossAtHoldReadback(aircraft, cross, taxiway) };
    }

    /// <summary>
    /// <c>CROSS {runway}</c> holding after an exit, onto a taxiway or a runway (owner ruling, 2026-12-24): taken when the first runway
    /// bar reached walking forward along <paramref name="taxiway"/> from the aircraft (<see cref="FirstBarAhead"/>) is that runway's,
    /// however far ahead. Within the aircraft's length of the bar the crossing starts there (<see cref="StartCrossingFromStand"/>);
    /// farther, the aircraft taxis along the walked edges to the bar and across (<see cref="StartTaxiToCrossing"/>). Refused, never
    /// across an uncleared runway, when the first bar ahead is another runway's or there is none: "not holding short" when the
    /// taxiway has a bar of the runway, else "taxiway J does not cross runway 19R".
    /// </summary>
    private static CommandResult TryCrossAfterExit(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout layout,
        ActiveRunways activeRunways,
        string taxiway
    )
    {
        string target = cross.RunwayIds[0];
        string display = RunwayIdentifier.ToDisplayDesignator(target);
        if ((FirstBarAhead(aircraft, layout, taxiway) is not { } walk) || (walk[^1].RunwayId is not { } runway) || !runway.Contains(target))
        {
            return TaxiwayHasBarOf(layout, taxiway, target) ? NotHoldingShortOf(target) : TaxiwayDoesNotCross(display, taxiway);
        }

        GroundNode bar = walk[^1];
        bool taxisToBar = !WithinLengthOf(aircraft, bar);
        var crossing = new CrossingFromBar(layout, bar, taxiway) { Approach = taxisToBar ? walk : null };
        if (BuildCrossingFromBar(crossing, aircraft, activeRunways) is not { } route)
        {
            return TaxiwayDoesNotCross(display, taxiway);
        }

        if (taxisToBar)
        {
            StartTaxiToCrossing(aircraft, route, layout, activeRunways);
        }
        else
        {
            StartCrossingFromStand(aircraft, route, bar, layout, activeRunways);
        }

        return CommandDispatcher.Ok($"Cross {target}") with
        {
            PilotReadback = CrossAtHoldReadback(aircraft, cross, taxiway),
        };
    }

    /// <summary>Whether <paramref name="bar"/> lies within the aircraft's length of it, the reach <see cref="StandingBar"/> allows.</summary>
    private static bool WithinLengthOf(AircraftState aircraft, GroundNode bar) =>
        (GeoMath.DistanceNm(aircraft.Position, bar.Position) * GeoMath.FeetPerNm) <= AircraftLength.ResolveFt(aircraft.AircraftType);

    /// <summary>
    /// Starts <paramref name="route"/> (<see cref="BuildCrossingFromBar"/> with an approach walk) as a taxi from where the aircraft
    /// stands: along the taxiway to the cleared bar, across it as a taxi crosses any cleared bar, then holding clear past the far
    /// bar. The runway assignment stays.
    /// </summary>
    private static void StartTaxiToCrossing(AircraftState aircraft, TaxiRoute route, AirportGroundLayout layout, ActiveRunways activeRunways)
    {
        PhaseList phases = aircraft.Phases!;
        aircraft.Ground.AssignedTaxiRoute = route;
        aircraft.Ground.CurrentTaxiway = route.Segments[0].TaxiwayName;
        phases.ReplaceUpcoming([new TaxiingPhase()]);
        phases.AdvanceToNext(CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, layout));
    }

    /// <summary>
    /// The readback of <paramref name="cross"/> at the hold on <paramref name="taxiway"/> (<see cref="CrossAtTaxiwayReadback"/>);
    /// held on a runway's centreline after an exit onto it, it names that runway as the exit's readback does: "cross runway 28L at
    /// runway 1L", spoken "… at runway one left" (<see cref="PilotResponder.HeldRunwayEnd"/>).
    /// </summary>
    private static HandlerReadback? CrossAtHoldReadback(AircraftState aircraft, CrossRunwayCommand cross, string taxiway)
    {
        if (!GroundEdge.IsRunwayCenterlineName(taxiway))
        {
            return CrossAtTaxiwayReadback(cross, taxiway);
        }

        string runway = PilotResponder.HeldRunwayEnd(aircraft, taxiway);
        return (PhraseologyVerbalizer.VerbalizeTerminal(cross) is { } terminal) && (PhraseologyVerbalizer.Verbalize(cross) is { } spoken)
            ? new HandlerReadback(
                CanonicalCommandType.CrossRunway,
                new PilotSpeechText($"{terminal} at runway {runway}", $"{spoken} at runway {PhraseologyVerbalizer.SpellRunway(runway)}")
            )
            : null;
    }

    /// <summary>At rest holding in position where a completed route (or none) left it, with no route stored to follow.</summary>
    private static bool StandsAtRouteEnd(AircraftState aircraft) =>
        (aircraft.Phases is { CurrentPhase: HoldingInPositionPhase, TaxiRoute: null })
        && (aircraft.Ground.AssignedTaxiRoute is null or { IsComplete: true });

    /// <summary>
    /// The bar of <paramref name="target"/> on <paramref name="taxiway"/> the aircraft stands at, at rest at a completed route's end:
    /// ahead of it or under it, and within its length. Null when there is none.
    /// </summary>
    private static GroundNode? StandingBar(AircraftState aircraft, AirportGroundLayout layout, string target, string taxiway)
    {
        double reachFt = AircraftLength.ResolveFt(aircraft.AircraftType);
        return layout
            .Nodes.Values.Where(node => IsBarOn(node, target, taxiway))
            .Select(node => (Node: node, Ft: GeoMath.DistanceNm(aircraft.Position, node.Position) * GeoMath.FeetPerNm))
            .Where(c => (c.Ft <= reachFt) && ((c.Ft <= StopAheadToleranceFt) || IsAhead(aircraft, c.Node.Position, c.Ft)))
            .OrderBy(c => c.Ft)
            .Select(c => c.Node)
            .FirstOrDefault();
    }

    private static bool TaxiwayHasBarOf(AirportGroundLayout layout, string taxiway, string target) =>
        layout.Nodes.Values.Any(node => IsBarOn(node, target, taxiway));

    private static bool IsBarOn(GroundNode node, string target, string taxiway) =>
        (node.Type == GroundNodeType.RunwayHoldShort)
        && (node.RunwayId is { } runway)
        && runway.Contains(target)
        && node.Edges.Any(edge => edge.MatchesTaxiway(taxiway));

    /// <summary>
    /// The phases that cross from <paramref name="bar"/> along <paramref name="route"/> (built by <see cref="BuildCrossingFromBar"/>)
    /// as a release from a held bar at a completed route crosses: a <see cref="CrossingRunwayPhase"/> to its far bar, which holds
    /// clear past it, then holding in position for a TAXI. The caller marks the route complete, as that release does.
    /// </summary>
    internal static List<Phase> CrossingPhasesFrom(TaxiRoute route, GroundNode bar) =>
        [new CrossingRunwayPhase(bar.Id, route.Segments[^1].ToNodeId, bar.RunwayId?.ToString()), new HoldingInPositionPhase()];

    /// <summary>
    /// Starts <paramref name="route"/>, a crossing from <paramref name="bar"/>, where the aircraft stands: assigned, its taxiway
    /// current, the taxi-in call armed when it stopped short of clearing the landing runway (nose at the parallel's line, tail
    /// inside; it owed none, and will hold past a parallel it had to cross first), and the crossing
    /// (<see cref="CrossingPhasesFrom"/>) in place of the hold. The runway assignment stays.
    /// </summary>
    private static void StartCrossingFromStand(
        AircraftState aircraft,
        TaxiRoute route,
        GroundNode bar,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        PhaseList phases = aircraft.Phases!;
        if (phases.CurrentPhase is HoldingAfterExitPhase { HeldShortOfRunway: not null })
        {
            aircraft.Ground.AwaitingTaxiInCall = true;
        }

        route.CurrentSegmentIndex = route.Segments.Count;
        aircraft.Ground.AssignedTaxiRoute = route;
        aircraft.Ground.CurrentTaxiway = route.Segments[0].TaxiwayName;
        phases.ReplaceUpcoming(CrossingPhasesFrom(route, bar));
        phases.AdvanceToNext(CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, layout));
    }

    /// <summary>
    /// Whether <paramref name="hs"/> is the runway bar ahead that a destination-less route ends at, its last segment ending at
    /// the bar: a CROSS of it extends the route across, since the route was issued only up to it. Not a bar whose only pass ahead leaves
    /// the runway over it.
    /// </summary>
    private static bool IsRouteEndBarAhead(TaxiRoute route, HoldShortPoint hs) =>
        hs.EndsNoDestinationRoute
        && (hs.Reason == HoldShortReason.RunwayCrossing)
        && (route.Segments.Count > 0)
        && (route.Segments[^1].ToNodeId == hs.NodeId)
        && (route.BindingSegmentIndexAhead(hs) != int.MaxValue);

    /// <summary>
    /// <c>CROSS</c> of the runway bar a destination-less route ends at, before the aircraft reaches it: the route is extended across
    /// to the far bar (<see cref="TryExtendRouteAcrossDestinationRunway"/>), the bar cleared and no longer the route's end.
    /// </summary>
    private static CommandResult TryExtendRouteAcrossEndBar(
        AircraftState aircraft,
        HoldShortPoint endBar,
        string target,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        CommandResult result = TryExtendRouteAcrossDestinationRunway(aircraft, endBar, target, layout, activeRunways);
        if (result.Success)
        {
            endBar.EndsNoDestinationRoute = false;
        }

        return result;
    }

    private static CommandResult NotHoldingShortOf(string target)
    {
        string display = RunwayIdentifier.ToDisplayDesignator(target);
        return new CommandResult(false, $"CROSS {display}: not holding short of runway {display}");
    }

    private static CommandResult TaxiwayDoesNotCross(string display, string taxiway) =>
        new(false, $"CROSS {display}: taxiway {taxiway} does not cross runway {display}");
}

internal static partial class GroundCommandHandlerCrossRoutelessLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: crossing {Rwy} from bar #{Bar} along {Twy}: [{Path}]")]
    internal static partial void CrossingFromBarAlong(this ILogger logger, string callsign, RunwayIdentifier rwy, int bar, string twy, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: CROSS {Rwy} refused in the exit: {Twy} leads to {Ahead}")]
    internal static partial void CROSSRefusedInTheExitLeads(this ILogger logger, string callsign, string rwy, string twy, string ahead);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: CROSS {Rwy} stored in the exit onto {Twy}")]
    internal static partial void CROSSStoredInTheExitOnto(this ILogger logger, string callsign, string rwy, string twy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: CROSS {Rwy} stored on the rollout, exit side {Side}")]
    internal static partial void CROSSStoredOnTheRolloutExit(this ILogger logger, string callsign, string rwy, ExitSide? side);
}
