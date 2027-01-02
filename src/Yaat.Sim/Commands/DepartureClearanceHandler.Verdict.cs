using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>Why a bare takeoff or line-up-and-wait clearance is not taken.</summary>
internal enum DepartureClearanceRefusal
{
    /// <summary>It is taken.</summary>
    None,

    /// <summary>No taxi route to store it on.</summary>
    NoTaxiRoute,

    /// <summary>The taxi route has no departure bar.</summary>
    NoDepartureBar,

    /// <summary>The departure bar names no runway the airport has.</summary>
    UnknownRunway,

    /// <summary>The departure bar's runway is not the assigned one.</summary>
    OtherRunwayAssigned,

    /// <summary>No runway is assigned and the clearance names none.</summary>
    NoRunwayAssigned,

    /// <summary>Holding short of a runway crossed on the way to the assigned one.</summary>
    RunwayToCross,

    /// <summary>The aircraft's state takes no such clearance.</summary>
    NotInThisState,
}

/// <summary>How a bare takeoff or line-up-and-wait clearance would be answered, decided without changing the aircraft.</summary>
/// <param name="Refusal">Why it is not taken; <see cref="DepartureClearanceRefusal.None"/> when it is.</param>
/// <param name="Stored">Taken, but stored for the bar the taxi route ends at rather than acted on now.</param>
/// <param name="Runway">The runway cleared, by the end departed; when refused, the route's, if one was read.</param>
/// <param name="Bar">The route's departure bar when one was read.</param>
internal readonly record struct DepartureClearanceVerdict(DepartureClearanceRefusal Refusal, bool Stored, RunwayInfo? Runway, HoldShortPoint? Bar)
{
    public bool IsTaken => Refusal == DepartureClearanceRefusal.None;

    public static DepartureClearanceVerdict Now(RunwayInfo runway) => new(DepartureClearanceRefusal.None, false, runway, null);

    public static DepartureClearanceVerdict Refused(DepartureClearanceRefusal refusal) => new(refusal, false, null, null);
}

/// <summary>
/// Whether a bare takeoff or line-up-and-wait clearance would be taken, and for which runway: the one judgement the clearance's own
/// branches act on and the situation flags publish.
/// </summary>
internal static partial class DepartureClearanceHandler
{
    /// <summary>
    /// How a <c>CTO</c> or <c>LUAW</c> naming no runway would be answered where the aircraft is; nothing changes. At a taxiway hold short
    /// the implicit taxi the clearance may plan (<see cref="TakeoffFromTaxiwayHold"/>) is judged by the taxiway's own bars
    /// (<see cref="ReachesAssignedRunway"/>), with no route search and no look at traffic on the way, for which the pilot says unable.
    /// Holding in position is not judged and reads as refused.
    /// </summary>
    internal static DepartureClearanceVerdict JudgeBareClearance(AircraftState aircraft, ClearanceType type)
    {
        if ((!aircraft.IsOnGround) || aircraft.IsShadow || aircraft.Ground.HeldForRelease || (aircraft.Phases is not { } phases))
        {
            return NotInThisState;
        }

        return phases.CurrentPhase switch
        {
            TaxiingPhase or CrossingRunwayPhase => JudgeOnRoute(aircraft, namedRunway: null),
            HoldingShortPhase holding => JudgeAtHoldShort(aircraft, holding),
            LineUpPhase lineUp => JudgeLiningUp(phases, lineUp, type),
            LinedUpAndWaitingPhase when type == ClearanceType.ClearedForTakeoff => OnAssignedRunway(phases),
            _ => NotInThisState,
        };
    }

    /// <summary>
    /// Whether the aircraft already holds a clearance of <paramref name="type"/>: stored for the end of its taxi, released at the
    /// runway's bar, or given while lining up or lined up. Lining up and lined up, it has its line-up clearance.
    /// </summary>
    internal static bool HoldsDepartureClearance(PhaseList phases, ClearanceType type) =>
        phases.CurrentPhase switch
        {
            LinedUpAndWaitingPhase lined => (type == ClearanceType.LineUpAndWait) || lined.HasTakeoffClearance,
            LineUpPhase => (type == ClearanceType.LineUpAndWait) || (TowerClearanceAhead(phases) == type),
            HoldingShortPhase when phases.Phases.Any(p => p is LineUpPhase { Status: PhaseStatus.Pending }) => TowerClearanceAhead(phases) == type,
            _ => phases.DepartureClearance?.Type == type,
        };

    private static DepartureClearanceVerdict NotInThisState => DepartureClearanceVerdict.Refused(DepartureClearanceRefusal.NotInThisState);

    /// <summary>The clearance the tower phases ahead were built for: a line-up that will wait, or a takeoff.</summary>
    private static ClearanceType TowerClearanceAhead(PhaseList phases) =>
        PendingLinedUpAndWaiting(phases) is { HasTakeoffClearance: false } ? ClearanceType.LineUpAndWait : ClearanceType.ClearedForTakeoff;

    private static LinedUpAndWaitingPhase? PendingLinedUpAndWaiting(PhaseList phases) =>
        phases.Phases.OfType<LinedUpAndWaitingPhase>().FirstOrDefault(p => p.Status == PhaseStatus.Pending);

    private static DepartureClearanceVerdict OnAssignedRunway(PhaseList phases) =>
        phases.AssignedRunway is { } runway ? DepartureClearanceVerdict.Now(runway) : NotInThisState;

    /// <summary>A takeoff clearance needs the wait still ahead; a line-up clearance only lifts a <c>HOLD</c> given during the line-up.</summary>
    private static DepartureClearanceVerdict JudgeLiningUp(PhaseList phases, LineUpPhase lineUp, ClearanceType type)
    {
        bool taken = (type == ClearanceType.ClearedForTakeoff) ? PendingLinedUpAndWaiting(phases) is not null : lineUp.HoldPosition;
        return taken ? OnAssignedRunway(phases) : NotInThisState;
    }

    /// <summary>
    /// A bare clearance at a hold short: taken now for the assigned end of the runway held short of, refused with no runway assigned or at
    /// one crossed on the way to the assigned runway
    /// (7110.65 3-9-10.d), at a taxiway with a bar of the assigned runway taken for that runway, and at any other taxiway or a spot judged
    /// on the route.
    /// </summary>
    private static DepartureClearanceVerdict JudgeAtHoldShort(AircraftState aircraft, HoldingShortPhase holding)
    {
        if (holding.HoldShort.TargetName is not { } target)
        {
            return NotInThisState;
        }

        if (GroundCommandHandler.HeldShortTaxiway(aircraft) is { } taxiway)
        {
            return ((aircraft.Phases?.AssignedRunway is { } assigned) && ReachesAssignedRunway(aircraft, taxiway, assigned))
                ? DepartureClearanceVerdict.Now(assigned)
                : JudgeOnRoute(aircraft, namedRunway: null);
        }

        if (CrossingHold(aircraft, holding) is not null)
        {
            return DepartureClearanceVerdict.Refused(DepartureClearanceRefusal.RunwayToCross);
        }

        if (CommandDispatcher.FindRunway(aircraft, target) is not { } runway)
        {
            return JudgeOnRoute(aircraft, namedRunway: null);
        }

        return EndCleared(aircraft, runway, named: null) is { } cleared
            ? DepartureClearanceVerdict.Now(cleared)
            : DepartureClearanceVerdict.Refused(DepartureClearanceRefusal.NoRunwayAssigned);
    }

    /// <summary>
    /// Whether a hold bar of <paramref name="assigned"/> sits on <paramref name="taxiway"/> or on one of its numbered connectors (OAK's W1 to
    /// W7 off W), onto which the taxi resolution goes on by itself (<see cref="SegmentExpander.FindVariantHoldShorts"/>); read from the
    /// ground layout.
    /// </summary>
    private static bool ReachesAssignedRunway(AircraftState aircraft, string taxiway, RunwayInfo assigned) =>
        (aircraft.Ground.Layout is { } layout)
        && (
            layout.GetNodesOnTaxiway(taxiway).Exists(node => IsBarOn(node, taxiway, assigned))
            || (SegmentExpander.FindVariantHoldShorts(layout, taxiway, assigned.Designator).Count > 0)
        );

    private static bool IsBarOn(GroundNode node, string taxiway, RunwayInfo runway) =>
        (node.Type == GroundNodeType.RunwayHoldShort)
        && (node.EdgeOfRunway is null)
        && (node.RunwayId is { } barRunway)
        && barRunway.Overlaps(runway.Id)
        && string.Equals(RunwayHoldBars.BarTaxiwayName(node), taxiway, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A clearance stored on the taxi route the aircraft has, for its departure bar (<see cref="DepartureHoldShort"/>): the bar's runway
    /// must resolve and be the assigned one when there is one; with none the clearance must name one (<paramref name="namedRunway"/>).
    /// </summary>
    private static DepartureClearanceVerdict JudgeOnRoute(AircraftState aircraft, string? namedRunway)
    {
        if (aircraft.Ground.AssignedTaxiRoute is not { } route)
        {
            return DepartureClearanceVerdict.Refused(DepartureClearanceRefusal.NoTaxiRoute);
        }

        if (DepartureHoldShort(route) is not { TargetName: { } target } bar)
        {
            return DepartureClearanceVerdict.Refused(DepartureClearanceRefusal.NoDepartureBar);
        }

        if (CommandDispatcher.FindRunway(aircraft, target) is not { } runway)
        {
            return new DepartureClearanceVerdict(DepartureClearanceRefusal.UnknownRunway, false, null, bar);
        }

        if ((aircraft.Phases?.AssignedRunway is { } assigned) && !runway.Id.Overlaps(assigned.Id))
        {
            return new DepartureClearanceVerdict(DepartureClearanceRefusal.OtherRunwayAssigned, false, runway, bar);
        }

        return EndCleared(aircraft, runway, namedRunway) is { } cleared
            ? new DepartureClearanceVerdict(DepartureClearanceRefusal.None, true, cleared, bar)
            : new DepartureClearanceVerdict(DepartureClearanceRefusal.NoRunwayAssigned, false, runway, bar);
    }

    /// <summary>
    /// The end of <paramref name="runway"/> departed: the controller's assigned end when it is an end of the same runway (assigned 28R at
    /// a bar named "10L/28R"), else <paramref name="runway"/> itself.
    /// </summary>
    private static RunwayInfo EndToDepart(AircraftState aircraft, RunwayInfo runway) =>
        ((aircraft.Phases?.AssignedRunway is { } assigned) && runway.Id.Overlaps(assigned.Id)) ? assigned : runway;

    /// <summary>The refusal the controller reads for a clearance <see cref="JudgeOnRoute"/> did not take.</summary>
    private static CommandResult RouteRefusal(AircraftState aircraft, ClearanceType type, DepartureClearanceVerdict verdict)
    {
        string target = verdict.Bar?.TargetName ?? "";
        switch (verdict.Refusal)
        {
            case DepartureClearanceRefusal.NoTaxiRoute:
                return new CommandResult(false, "No taxi route assigned");
            case DepartureClearanceRefusal.NoDepartureBar:
                return new CommandResult(false, "No departure runway hold-short in taxi route");
            case DepartureClearanceRefusal.UnknownRunway:
                CommandDispatcher.LogRunwayLookupMiss(aircraft, target);
                return new CommandResult(false, $"Cannot resolve runway {RunwayIdentifier.ToDisplayDesignator(target)}");
            case DepartureClearanceRefusal.NoRunwayAssigned when verdict is { Runway: { } runway, Bar: { } bar }:
                return AskWhichRunway(aircraft, type, bar, runway);
            case DepartureClearanceRefusal.OtherRunwayAssigned:
                string routeEnd = RunwayIdentifier.ToDisplayDesignator(verdict.Runway?.Designator ?? target);
                string assigned = RunwayIdentifier.ToDisplayDesignator(aircraft.Phases?.AssignedRunway?.Designator ?? "");
                return new CommandResult(
                    false,
                    $"Taxi route ends at {routeEnd} but {assigned} is the assigned runway — re-taxi or re-assign with RWY"
                );
            default:
                throw new InvalidOperationException($"{verdict.Refusal} is no refusal of a clearance stored on the taxi route");
        }
    }

    /// <summary>The end of the crossed runway the pilot names at its bar (<see cref="CrossingRunwayEnd"/>).</summary>
    private static string CrossedEnd(AircraftState aircraft, HoldingShortPhase holding, CrossingHoldRunways crossing, ActiveRunways activeRunways) =>
        CrossingRunwayEnd(aircraft, holding.HoldShort.TargetName ?? crossing.Crossed.Designator, crossing.Assigned, activeRunways);

    /// <summary>The pilot's "unable, need to cross {runway}", which the clearance does not include.</summary>
    private static CommandResult UnableNeedToCross(AircraftState aircraft, string crossedEnd)
    {
        PilotSpeechText unable = PilotResponder.BuildUnableNeedToCrossRunway(aircraft, crossedEnd, taxiway: null);
        return new CommandResult(false, unable.Terminal) { PilotUnable = unable };
    }
}
