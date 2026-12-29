using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands.Arguments;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// What a <c>PUSH $spot</c> or <c>PUSH @stand</c> destination resolves to: the tug goal with the destination's forced
/// kind applied and the explicit facing to end on, or the refusal the command is answered with.
/// Exactly one of <see cref="Goal"/> and <see cref="Refusal"/> is set: build one with <see cref="Resolved"/> or
/// <see cref="Refused"/>.
/// </summary>
public sealed record StandOrSpotGoal
{
    private StandOrSpotGoal() { }

    /// <summary>The goal, or null when the destination is refused.</summary>
    public TugGoal? Goal { get; private init; }

    /// <summary>The facing the push names, degrees true, or null to leave the goal's own facing (and when refused).</summary>
    public double? FinalFacingTrueDeg { get; private init; }

    /// <summary>Why the destination is refused, or null when it resolved.</summary>
    public string? Refusal { get; private init; }

    /// <summary>A destination resolved to its goal and the facing the push names.</summary>
    public static StandOrSpotGoal Resolved(TugGoal goal, double? finalFacingTrueDeg) =>
        new() { Goal = goal, FinalFacingTrueDeg = finalFacingTrueDeg };

    /// <summary>A destination the command is refused for, with the words it is answered with.</summary>
    public static StandOrSpotGoal Refused(string reason) => new() { Refusal = reason };
}

/// <summary>
/// Handles the ground commands — taxi, pushback and tug moves, hold short, crossings. Public only so the client's
/// ground-view push-route preview can resolve its targets through <see cref="ResolveTugGoal"/> and
/// <see cref="ResolveStandOrSpotGoal"/>, the same bodies the commands themselves use; every other member stays
/// internal to the simulation.
/// </summary>
public static partial class GroundCommandHandler
{
    private static readonly ILogger Log = SimLog.CreateLogger("GroundCommandHandler");

    // A node-reference path pins one segment per drawn node. Allow generous slack for the start
    // bridge, the parking/runway extension, and hold-short splits, then treat anything beyond as a
    // failed resolution rather than a clearance. The reported 48-node route resolved to 544 segments.
    private const int NodeRefSegmentSlack = 20;
    private const int NodeRefSegmentFactor = 2;

    /// <summary>What a TAXI is refused with while the aircraft is not on the ground.</summary>
    private const string TaxiNeedsGroundRefusal = "Taxi requires aircraft on the ground";

    // A gate's first cleared taxiway may be a neighbouring ramp lane the ground graph does not connect to
    // the gate (SFO B20S → M4: M4 only joins M1, but its nearest node is 404 ft away across the M3 lane —
    // exactly where a tug would push the aircraft; 7110.65 §3-7-2 NOTE 2 puts that ramp movement on the
    // pilot/operator, not ATC). TryTaxi drops such a lead-out lane and warns instead of rejecting the whole
    // clearance, but only within this range and only when no runway centerline lies between the gate and the
    // lane: a taxiway across the field (SFO 41-15 → A, 3404 ft, across active runways) stays a hard
    // rejection. Ramp-alley scale: B4 → M3 is 206 ft; the next real taxiway (B20S → M1) is 563 ft, so the
    // radius is kept well short of it.
    private const double GateAdjacentTaxiwayMaxFt = 450.0;

    /// <summary>Smallest turn between two consecutive segments of a held-short leg that counts as a reversal.</summary>
    private const double HeldShortLegReversalDeg = 150.0;

    /// <summary>
    /// A live <c>TAXI</c> from a caller with no world and no auto-cross (a test or the standalone engine): no spot
    /// line-up is planned against other traffic and no runway crossing is pre-cleared. A bare runway destination with
    /// no taxiways named (<c>TAXI 1L</c>) is honoured only when the aircraft is already at that runway's hold-short —
    /// see <see cref="TaxiPathfinder.FindAdjacentRunwayRoute"/>; <see cref="TryTaxiAuto"/> is the explicit auto-route.
    /// </summary>
    internal static CommandResult TryTaxi(
        AircraftState aircraft,
        TaxiCommand taxi,
        AirportGroundLayout? groundLayout,
        AutoCrossRunwayMode autoCrossRunwayMode = AutoCrossRunwayMode.Off
    ) =>
        TryTaxi(
            aircraft,
            taxi,
            groundLayout,
            new TaxiDispatch(
                autoCrossRunwayMode,
                ActiveRunways.Empty,
                IsScenarioScripted: false,
                ResultReachesController: true,
                ListAircraft: null,
                DepartureRunwayClearance.Taxi
            )
        );

    /// <summary>
    /// A <c>TAXI</c> dispatched with the world's aircraft in view: a spot line-up from the ramp
    /// (<see cref="RampLaneReposition.TryPlanSpotLineUp"/>) is planned clear of every other aircraft on the ground.
    /// </summary>
    internal static CommandResult TryTaxi(AircraftState aircraft, TaxiCommand taxi, AirportGroundLayout? groundLayout, TaxiDispatch dispatch) =>
        TryTaxiCore(aircraft, taxi, groundLayout, TaxiCoreOptions.For(dispatch, isTaxiAuto: false));

    /// <summary>How a <c>TAXI</c> or <c>TAXIAUTO</c> reached the handler.</summary>
    /// <param name="AutoCrossRunwayMode">Which runway crossings the scenario pre-clears.</param>
    /// <param name="ActiveRunways">
    /// The room's active runways (<see cref="DispatchContext.ActiveRunways"/>), which <see cref="AutoCrossRunwayMode.InactiveOnly"/>
    /// leaves to a <c>CROSS</c>.
    /// </param>
    /// <param name="IsScenarioScripted">
    /// No controller issued it: a scenario preset or an AI controller (<see cref="DispatchContext.IsScenarioScripted"/>).
    /// </param>
    /// <param name="ResultReachesController">
    /// The result line reaches the controller who issued it: a live clearance applied in the dispatch that received it. A
    /// scripted one, a deferred one firing, or a queued block the queue fires later answers no one, so a warning for the
    /// controller goes to <see cref="AircraftState.PendingWarnings"/> instead.
    /// </param>
    /// <param name="ListAircraft">Every aircraft in the world, or null when the caller has no world.</param>
    /// <param name="Clearance">
    /// The clearance the taxi carries out, named when the departure runway it assigns changes (<see cref="WarnIfDepartureRunwayChanged"/>):
    /// a taxi clearance, or the takeoff or line-up clearance whose implicit taxi it is.
    /// </param>
    internal sealed record TaxiDispatch(
        AutoCrossRunwayMode AutoCrossRunwayMode,
        ActiveRunways ActiveRunways,
        bool IsScenarioScripted,
        bool ResultReachesController,
        Func<IReadOnlyList<AircraftState>>? ListAircraft,
        DepartureRunwayClearance Clearance
    );

    /// <summary>The clearance that assigned a departure runway by taxiing the aircraft to it.</summary>
    internal enum DepartureRunwayClearance
    {
        /// <summary>A TAXI, TAXIAUTO, air taxi or rollout taxi clearance.</summary>
        Taxi,

        /// <summary>A takeoff clearance given at a taxiway hold short, taxiing the aircraft onto the taxiway.</summary>
        Takeoff,

        /// <summary>A line-up-and-wait clearance given at a taxiway hold short, taxiing the aircraft onto the taxiway.</summary>
        LineUpAndWait,
    }

    /// <summary>How the runway-change warning names <paramref name="clearance"/>.</summary>
    private static string DescribeClearance(DepartureRunwayClearance clearance) =>
        clearance switch
        {
            DepartureRunwayClearance.Taxi => "taxi clearance",
            DepartureRunwayClearance.Takeoff => "takeoff clearance",
            DepartureRunwayClearance.LineUpAndWait => "line up and wait clearance",
            _ => throw new ArgumentOutOfRangeException(nameof(clearance), clearance, "unknown departure runway clearance"),
        };

    /// <summary>The dispatch-level switches a TAXI or TAXIAUTO resolves under.</summary>
    /// <param name="AutoCrossRunwayMode">Which runway crossings the scenario pre-clears.</param>
    /// <param name="ActiveRunways">The room's active runways (<see cref="TaxiDispatch.ActiveRunways"/>).</param>
    /// <param name="IsTaxiAuto">
    /// The command is TAXIAUTO (or TAXIALL), the RPO's unrestricted auto-route: a bare runway destination may be routed from
    /// afar, a bare gate or spot destination is not confined to the ramp, and the readback carries no advisory about
    /// taxiways the route drives that no clearance named.
    /// </param>
    /// <param name="IsScenarioScripted">No controller issued it: a scenario preset or an AI controller.</param>
    /// <param name="ResultReachesController">
    /// The result line reaches the controller who issued it (<see cref="TaxiDispatch.ResultReachesController"/>).
    /// </param>
    /// <param name="ListAircraft">Every aircraft in the world, or null when the caller has no world.</param>
    /// <param name="KeepsRunwayAssignment">
    /// The taxi is not a new taxi clearance but a <c>CROSS</c> at a taxiway hold short (<see cref="TryCrossFromTaxiwayHold"/>): the
    /// aircraft keeps its assigned and departure runways (<see cref="PhaseList.AssignedRunway"/>, <see cref="PhaseList.DepartureRunway"/>)
    /// and none is detected from the route's end, so <see cref="AircraftProcedure.DepartureRunway"/> is untouched and no runway
    /// change is warned about. This relies on the CROSS's taxi naming no destination runway, which it never does. False for
    /// every TAXI and TAXIAUTO.
    /// </param>
    private sealed record TaxiCoreOptions(
        AutoCrossRunwayMode AutoCrossRunwayMode,
        ActiveRunways ActiveRunways,
        bool IsTaxiAuto,
        bool IsScenarioScripted,
        bool ResultReachesController,
        Func<IReadOnlyList<AircraftState>>? ListAircraft,
        bool KeepsRunwayAssignment,
        DepartureRunwayClearance Clearance
    )
    {
        /// <summary>
        /// The options a TAXI (<paramref name="isTaxiAuto"/> false) or TAXIAUTO dispatched as <paramref name="dispatch"/> resolves under.
        /// </summary>
        public static TaxiCoreOptions For(TaxiDispatch dispatch, bool isTaxiAuto) =>
            new(
                dispatch.AutoCrossRunwayMode,
                dispatch.ActiveRunways,
                isTaxiAuto,
                dispatch.IsScenarioScripted,
                dispatch.ResultReachesController,
                dispatch.ListAircraft,
                KeepsRunwayAssignment: false,
                dispatch.Clearance
            );

        /// <summary>
        /// A controller issued the clearance and hears the readback, so a type with no room to turn about may refuse it as
        /// "unable" and wait for another. A preset, an AI controller or TAXIAUTO has no one to re-issue it, so the aircraft
        /// takes the route it has.
        /// </summary>
        public bool ControllerIssued => !IsTaxiAuto && !IsScenarioScripted;

        /// <summary>
        /// The taxi is an <c>RTAXI</c> (<see cref="TryReRouteTaxi"/>): an aircraft holding short of a runway the new route crosses stays
        /// held until a <c>CROSS</c>, so no implicit crossing is carried from that hold (<see cref="CarryPriorRunwayCrossing"/>). A bar a
        /// <c>CROSS</c> has already released (<see cref="HoldIsCleared"/>) carries as it does for a TAXI, and so does a crossing under way
        /// or past the entry marking, and leaving a runway after landing. False for every TAXI and TAXIAUTO.
        /// </summary>
        public bool KeepsHeldCrossing { get; init; }

        /// <summary>
        /// The taxi is an <c>RTAXI</c>, which puts a stored takeoff or line-up clearance back or voids it with its own warning
        /// (<see cref="CarryStoredDepartureClearance"/>), so the response does not name it as dropped (<see cref="DroppedClearancesNote"/>).
        /// False for every TAXI and TAXIAUTO.
        /// </summary>
        public bool KeepsStoredDepartureClearance { get; init; }
    }

    /// <summary>What the TAXI readback needs beyond the route, the layout and the clearance.</summary>
    /// <param name="OccupiedTaxiway">The taxiway the aircraft occupies, counted as named.</param>
    /// <param name="EndsShort">The route ends short of its destination (held short of a missing taxiway).</param>
    /// <param name="AdviseUnclearedTaxiways">Warn about each movement-area taxiway driven that the clearance did not name (not for TAXIAUTO).</param>
    /// <param name="ImpliedExitTaxiway">
    /// The taxiway of the exit a rollout TAXI implies, which the readback's exit clause names already: the via list leaves it out and
    /// its "not in the route issued" note is suppressed. Null for a TAXI that implies no exit.
    /// </param>
    /// <param name="ExitClauseTaxiway">
    /// The taxiway the readback's leading exit clause names ("Exit right at J, taxi via …"), left out of the via list; null when no
    /// exit clause leads, so a taxiway the clearance names is read back even when it is the implied exit's.
    /// </param>
    private sealed record TaxiReadbackInputs(
        string? OccupiedTaxiway,
        bool EndsShort,
        bool AdviseUnclearedTaxiways,
        string? ImpliedExitTaxiway,
        string? ExitClauseTaxiway
    )
    {
        /// <summary>
        /// The runway the aircraft stands on (<see cref="StandingRunwayOf"/>), whose leading roll the echo leaves out unless named.
        /// </summary>
        public string? StandingRunway { get; init; }
    }

    /// <summary>What <see cref="ApplySpotLineUp"/> needs beyond the aircraft, the layout and the resolved route.</summary>
    /// <param name="Category">The aircraft's performance category.</param>
    /// <param name="WakeClass">The aircraft's wake-turbulence class.</param>
    /// <param name="AircraftLengthFt">Its fuselage length, feet.</param>
    /// <param name="ClearedPath">The taxiways the clearance named, as the controller worded it.</param>
    /// <param name="ListAircraft">Every aircraft in the world, or null when the caller has no world.</param>
    /// <param name="RouteLogLevel">The level the plan's route-shape line logs at (<see cref="TaxiResolveInputs.RouteLogLevel"/>).</param>
    private sealed record SpotLineUpInputs(
        AircraftCategory Category,
        WakeTurbulenceData.WakeClass WakeClass,
        double AircraftLengthFt,
        IReadOnlyList<string> ClearedPath,
        Func<IReadOnlyList<AircraftState>>? ListAircraft,
        LogLevel RouteLogLevel
    );

    /// <summary>The command a TAXI clearance resolved from, its route, and the failure when no route resolved.</summary>
    private sealed record StartResolution(TaxiCommand Command, TaxiRoute? Route, PathfindingFailure? Failure);

    /// <summary>The aircraft a TAXI clearance is resolved for, by callsign, and the layout it taxis on.</summary>
    private sealed record TaxiingOn(string Callsign, AirportGroundLayout Layout);

    /// <summary>Resolves one candidate command to a route, or to null with the failure.</summary>
    private delegate TaxiRoute? TaxiRouteResolver(TaxiCommand command, out PathfindingFailure? failure);

    /// <summary>The destination token that names the flight-plan remark's stand in place of a stand id (<c>@GATE</c>).</summary>
    internal const string RemarkGateAlias = "GATE";

    /// <summary>
    /// Replaces the <see cref="RemarkGateAlias"/> destination with the stand the aircraft's flight-plan remarks name, so a
    /// clearance to <c>@GATE</c> resolves, reads back and logs exactly as one to the named stand does. A real stand called
    /// <c>GATE</c> on the layout keeps the token for itself; a remark naming only a parking area resolves to a free stand in
    /// it (<see cref="ResolveRemarkArea"/>); a remark naming neither is refused.
    /// </summary>
    /// <param name="aircraft">The aircraft the clearance is for.</param>
    /// <param name="taxi">The command as issued.</param>
    /// <param name="groundLayout">The layout the command resolves on.</param>
    /// <param name="options">The clearance's options, whose traffic says which stands are taken.</param>
    /// <returns>The command to resolve, and the refusal when the remarks name no stand the clearance can take.</returns>
    private static (TaxiCommand Command, CommandResult? Refusal) ResolveRemarkGate(
        AircraftState aircraft,
        TaxiCommand taxi,
        AirportGroundLayout groundLayout,
        TaxiCoreOptions options
    )
    {
        if (!string.Equals(taxi.DestinationParking, RemarkGateAlias, StringComparison.OrdinalIgnoreCase))
        {
            return (taxi, null);
        }

        if ((groundLayout.FindHelipadByName(RemarkGateAlias) ?? groundLayout.FindParkingByName(RemarkGateAlias)) is not null)
        {
            return (taxi, null);
        }

        if (FlightPlanParking.Parse(aircraft.FlightPlan.Remarks, groundLayout.HasStand) is not { } remark)
        {
            string noGate = $"No gate in {aircraft.Callsign}'s flight plan remarks; name the stand with @";
            Log.TryTaxiRefused(aircraft.Callsign, noGate);
            return (taxi, CommandDispatcher.OperatorGuidanceRefusal(noGate));
        }

        if (remark.Stand is { Length: > 0 } stand)
        {
            Log.TryTaxiGATEIsTheRemarkStand(aircraft.Callsign, stand);
            return (taxi with { DestinationParking = stand }, null);
        }

        // FlightPlanParking.Parse sets the area whenever it sets no stand.
        if (remark is not { Area: { } area })
        {
            throw new InvalidOperationException($"{aircraft.Callsign}'s parking remark carries neither a stand nor an area");
        }

        return ResolveRemarkArea(aircraft, taxi, groundLayout, area, options);
    }

    /// <summary>
    /// The stand <c>@GATE</c> takes when the remarks name only a parking area: the area's stands (the airport's sidecar
    /// <c>parkingAreas</c>) that fit the type (<see cref="StandFit"/>), or the whole area when none fits, less the stands other
    /// aircraft hold (<see cref="ArrivalParkingPicker.TakenSpots"/>), drawn by callsign with salt 0 so a repeat picks the same
    /// stand. Refused, naming the area, when it matches no stand of the layout. When every stand of the pool is taken the
    /// command routes toward the pool's pick as if none were and carries <see cref="TaxiCommand.HoldAtAreaRampEdge"/>, so the
    /// route is cut at the area's ramp edge (<see cref="CutAtAreaRampEdge"/>).
    /// </summary>
    /// <param name="aircraft">The aircraft the clearance is for.</param>
    /// <param name="taxi">The command as issued.</param>
    /// <param name="layout">The layout the command resolves on.</param>
    /// <param name="area">The parking area as the remark spells it.</param>
    /// <param name="options">The clearance's options, whose traffic says which stands are taken.</param>
    /// <returns>The command to the picked stand carrying the area, or the refusal.</returns>
    private static (TaxiCommand Command, CommandResult? Refusal) ResolveRemarkArea(
        AircraftState aircraft,
        TaxiCommand taxi,
        AirportGroundLayout layout,
        string area,
        TaxiCoreOptions options
    )
    {
        string callsign = aircraft.Callsign;
        if (ArrivalParkingPicker.AreaPool(aircraft.AircraftType, layout, area) is not { } pool)
        {
            string noMatch = $"{callsign}'s remarks name parking area {area}, which matches no stand at this airport; name the stand with @";
            Log.TryTaxiRefused(callsign, noMatch);
            return (taxi, CommandDispatcher.OperatorGuidanceRefusal(noMatch));
        }

        if (ArrivalParkingPicker.PickFree(callsign, pool.Names, options.ListAircraft?.Invoke() ?? []) is not { } stand)
        {
            // The routing stand: the pick over the pool as if nothing were taken. The route toward it is cut at the area's ramp edge.
            string routing = ArrivalParkingPicker.Choose(callsign, pool.Names, salt: 0);
            Log.TryTaxiGATEInParkingAreaAll(callsign, area, pool.Names.Count, routing);
            return (taxi with { DestinationParking = routing, DestinationArea = area, HoldAtAreaRampEdge = true }, null);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiGATEInParkingAreaPool(
                callsign,
                area,
                pool.Names.Count,
                pool.AreaStandCount,
                pool.Fits ? " that fit the type" : " (none fits the type: the whole area)",
                stand
            );
        }
        return (taxi with { DestinationParking = stand, DestinationArea = area }, null);
    }

    /// <summary>
    /// A <c>@{prefix}*</c> destination: any free stand whose name starts with the prefix. A bare <c>*</c> is not one (the parser
    /// refuses <c>@*</c>), and no stand name of a layout carries a <c>*</c>.
    /// </summary>
    internal static bool IsStandPrefix([NotNullWhen(true)] string? destination) => destination is { Length: > 1 } && (destination[^1] == '*');

    /// <summary>
    /// Replaces a <c>@{prefix}*</c> destination (<see cref="IsStandPrefix"/>) with one concrete free stand, so from here on the
    /// clearance resolves, reads back and logs exactly as one to the typed stand does, and no area is stored. The pool is
    /// <see cref="ArrivalParkingPicker.PrefixPool"/> (the matching stands less the sidecar <c>nonGateParking</c>, those that fit
    /// the type or all of them), less the stands other aircraft hold, drawn by callsign with salt 0
    /// (<see cref="ArrivalParkingPicker.PickFree"/>), so the same traffic gives the same stand. Refused when no stand is free.
    /// </summary>
    /// <param name="aircraft">The aircraft the clearance is for.</param>
    /// <param name="taxi">The command as issued.</param>
    /// <param name="layout">The layout the command resolves on.</param>
    /// <param name="options">The clearance's options, whose traffic says which stands are taken.</param>
    /// <returns>The command to the picked stand, or the refusal.</returns>
    private static (TaxiCommand Command, CommandResult? Refusal) ResolveStandPrefix(
        AircraftState aircraft,
        TaxiCommand taxi,
        AirportGroundLayout layout,
        TaxiCoreOptions options
    )
    {
        if (!IsStandPrefix(taxi.DestinationParking))
        {
            return (taxi, null);
        }

        string prefix = taxi.DestinationParking[..^1].ToUpperInvariant();
        string callsign = aircraft.Callsign;
        ParkingAreaPool? pool = ArrivalParkingPicker.PrefixPool(aircraft.AircraftType, layout, prefix, aircraft.Ground.ParkingSpot);
        if ((pool is null) || (ArrivalParkingPicker.PickFree(callsign, pool.Names, TrafficOf(options)) is not { } stand))
        {
            return (taxi, NoFreeStandRefusal(callsign, prefix, pool));
        }

        LogStandPrefixPick(callsign, prefix, pool, stand);
        return (taxi with { DestinationParking = stand }, null);
    }

    /// <summary>Every aircraft in the clearance's world, or none when the caller has no world.</summary>
    private static IReadOnlyList<AircraftState> TrafficOf(TaxiCoreOptions options) => options.ListAircraft?.Invoke() ?? [];

    /// <summary>What a <c>@{prefix}*</c> destination is refused with when no stand of <paramref name="pool"/> is free, logged.</summary>
    private static CommandResult NoFreeStandRefusal(string callsign, string prefix, ParkingAreaPool? pool)
    {
        string noFree = $"No free stand matching {prefix}* at this airport";
        int poolCount = pool?.Names.Count ?? 0;
        Log.TryTaxiRefusedPool(callsign, noFree, poolCount);
        return CommandDispatcher.OperatorGuidanceRefusal(noFree);
    }

    /// <summary>The debug line for the stand a <c>@{prefix}*</c> destination resolved to (<see cref="ResolveStandPrefix"/>).</summary>
    private static void LogStandPrefixPick(string callsign, string prefix, ParkingAreaPool pool, string stand)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiPoolOfStandSPicked(
                callsign,
                prefix,
                pool.Names.Count,
                pool.AreaStandCount,
                pool.Fits ? " that fit the type" : " (none fits the type: every matching stand)",
                stand
            );
        }
    }

    private static CommandResult TryTaxiCore(AircraftState aircraft, TaxiCommand taxi, AirportGroundLayout? groundLayout, TaxiCoreOptions options)
    {
        if (!aircraft.IsOnGround)
        {
            return TaxiOffGroundRefusal(aircraft, options);
        }

        if (groundLayout is null)
        {
            Log.TryTaxiNoGroundLayoutDepartureDestination(aircraft.Callsign, aircraft.FlightPlan.Departure, aircraft.FlightPlan.Destination);
            return new CommandResult(false, "No airport ground layout available");
        }

        TaxiPrepareOutcome preparation = PrepareTaxi(aircraft, taxi, groundLayout, options);
        if (preparation.Prepared is not { } prepared)
        {
            return preparation.Finished ?? throw new InvalidOperationException("a taxi preparation carries neither a resolution nor a result");
        }

        if (!TryFinaliseTaxiRoute(prepared, out TaxiRoute? finalised, out CommandResult? refusal))
        {
            return refusal;
        }

        TaxiRoute route = finalised;
        if (CarryRouteCrossings(prepared, route, out TaxiCrossings crossings) is { } beforeInstall)
        {
            return beforeInstall;
        }

        InstalledTaxi installed = InstallTaxi(prepared, route);
        if (TryFinishAtZeroSegmentParking(prepared, installed, ref route) is { } atParking)
        {
            return atParking;
        }

        return BuildTaxiResult(prepared, installed, route, crossings);
    }

    /// <summary>What a TAXI is refused with while the aircraft is airborne: the landing phase's own refusal, or the plain one.</summary>
    private static CommandResult TaxiOffGroundRefusal(AircraftState aircraft, TaxiCoreOptions options)
    {
        // Airborne in the landing phase (stabilized approach / flare): the phase's own refusal.
        CanonicalCommandType taxiType = options.IsTaxiAuto ? CanonicalCommandType.TaxiAuto : CanonicalCommandType.Taxi;
        if (
            (aircraft.Phases?.CurrentPhase is LandingPhase airborneLanding)
            && (airborneLanding.CanAcceptCommand(taxiType) is { IsRejected: true } refused)
        )
        {
            return new CommandResult(false, refused.Reason ?? TaxiNeedsGroundRefusal);
        }

        return new CommandResult(false, TaxiNeedsGroundRefusal);
    }

    /// <summary>
    /// The outcome of <see cref="PrepareTaxi"/>: the TAXI resolved from where the aircraft stands, or the result it finished with
    /// before a route was finalised — a refusal, or the turn-off at a makeable exit on the landing rollout.
    /// </summary>
    /// <param name="Prepared">The resolution, or null when the TAXI finished.</param>
    /// <param name="Finished">The result the TAXI finished with, or null when it was prepared.</param>
    private sealed record TaxiPrepareOutcome(PreparedTaxi? Prepared, CommandResult? Finished);

    /// <summary>
    /// Runs the remark gate and resolves the TAXI from where the aircraft stands; on the landing rollout, a TAXI the aircraft can
    /// take from a makeable exit finishes here (<see cref="TryTaxiFromMakeableExit"/>).
    /// </summary>
    private static TaxiPrepareOutcome PrepareTaxi(AircraftState aircraft, TaxiCommand taxi, AirportGroundLayout groundLayout, TaxiCoreOptions options)
    {
        (TaxiCommand remarkGateCommand, CommandResult? remarkGateRefusal) = ResolveRemarkGate(aircraft, taxi, groundLayout, options);
        if (remarkGateRefusal is { } gateRefusal)
        {
            return new TaxiPrepareOutcome(null, gateRefusal);
        }

        taxi = remarkGateCommand;

        (TaxiCommand prefixCommand, CommandResult? prefixRefusal) = ResolveStandPrefix(aircraft, taxi, groundLayout, options);
        if (prefixRefusal is { } noFreeStand)
        {
            return new TaxiPrepareOutcome(null, noFreeStand);
        }

        taxi = prefixCommand;

        TaxiPreparation preparation = ResolveTaxiFromPosition(aircraft, taxi, groundLayout, options, ClearanceLogLevels);
        if (preparation.Prepared is not { } prepared)
        {
            return new TaxiPrepareOutcome(
                null,
                preparation.Refusal ?? throw new InvalidOperationException("a taxi preparation carries neither a resolution nor a refusal")
            );
        }

        // On the landing rollout a TAXIAUTO turns off at the first exit the aircraft can make, and a TAXI whose first taxiway is off
        // the runway, or no route from the runway resolves for, joins from one (GroundCommandHandler.RolloutTaxi.cs).
        if (
            (aircraft.Phases?.CurrentPhase is LandingPhase rollout)
            && (TryTaxiFromMakeableExit(rollout, prepared.Inputs, prepared.Taxi, prepared.Resolved) is { } fromExit)
        )
        {
            return new TaxiPrepareOutcome(null, fromExit);
        }

        return new TaxiPrepareOutcome(prepared, null);
    }

    /// <summary>
    /// Settles the route a prepared TAXI resolved: refuses one that would only end at the no-destination hold the aircraft is held
    /// at, or that is no plausible reading of a drawn route, and places the route's hold-short positions for the aircraft's length.
    /// </summary>
    private static bool TryFinaliseTaxiRoute(
        PreparedTaxi prepared,
        [NotNullWhen(true)] out TaxiRoute? finalised,
        [NotNullWhen(false)] out CommandResult? refusal
    )
    {
        TaxiResolveInputs inputs = prepared.Inputs;
        AircraftState aircraft = inputs.Aircraft;
        AirportGroundLayout groundLayout = inputs.Layout;
        TaxiCoreOptions options = inputs.Options;
        TaxiResolution resolved = prepared.Resolved;
        double aircraftLengthFt = inputs.AircraftLengthFt;
        finalised = null;

        if (resolved.Route is not { } route)
        {
            refusal = resolved.Refusal ?? throw new InvalidOperationException("a taxi resolution carries neither a route nor a refusal");
            return false;
        }

        // From a no-destination hold short of X, a TAXI whose route would only end at the same hold is refused; the aircraft
        // stays held. Judged on the route the resolution settled on, so no turn-about recovery rewrites the refusal.
        if (EndsAtTheNoDestinationTerminusHold(aircraft, route) is { TargetName: { } heldShortOf } terminusHold)
        {
            string reason = TerminusRefusalReason(groundLayout, aircraft, terminusHold, heldShortOf, inputs.Category);
            Log.TryTaxiRefusedTheRouteEndsAt(inputs.FailureLogLevel, aircraft.Callsign, reason);
            refusal = new CommandResult(false, reason) { IsOperatorGuidance = true };
            return false;
        }

        TaxiCommand taxi = resolved.Command;

        // Compute dynamic hold-short positions based on aircraft fuselage length
        HoldShortAnnotator.ComputeHoldShortPositions(
            groundLayout,
            route,
            aircraftLengthFt,
            aircraft.Position,
            RunwayCrossingEnd.TailOverNamer(aircraft.Position, groundLayout, options.ActiveRunways, aircraft.Phases?.AssignedRunway)
        );
        HoldInsideNoDestinationTerminusSetback(aircraft, groundLayout, route, aircraftLengthFt);

        string hsDetails = string.Join(", ", route.HoldShortPoints.Select(h => $"{h.TargetName}@{h.NodeId}({h.Reason})"));
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.TryTaxiRouteResolvedSegmentsHoldShorts(
                aircraft.Callsign,
                route.Segments.Count,
                route.HoldShortPoints.Count,
                hsDetails,
                // The response's turn hints and commanded path, so the log names an along-runway leg by the
                // commanded end ("on 33") instead of the travel-direction fallback ("on 15").
                route.ToSummary(BuildTurnHintMap(taxi), taxi.Path)
            );
        }

        if (!IsPlausibleNodeRefResolution(groundLayout, taxi, route))
        {
            Log.TryTaxiRejectingNodeReferenceRouteSegments(aircraft.Callsign, route.Segments.Count, taxi.Path.Count, route.ToSummary());
            refusal = new CommandResult(false, "Cannot resolve the drawn taxi route from the aircraft's current position");
            return false;
        }

        finalised = route;
        refusal = null;
        return true;
    }

    /// <summary>The runway crossings <see cref="SettleRunwayCrossings"/> settled on a new route.</summary>
    /// <param name="ImplicitCrossLabel">The runway the readback states the aircraft crosses, or null.</param>
    /// <param name="LeftRunwayBar">The bar the aircraft leaves the runway it stands on by, cleared and unread, or null.</param>
    internal sealed record TaxiCrossings(string? ImplicitCrossLabel, HoldShortPoint? LeftRunwayBar)
    {
        /// <summary>The runway the aircraft stood on when cleared (<see cref="StandingRunwayOf"/>), read before the route installs.</summary>
        public string? StandingRunway { get; init; }

        /// <summary>
        /// The bars a controller's taxi clearance leaves unsaid: those the pilot's readback passes in silence
        /// (<see cref="SilentBarsOf"/>), and a carried crossing's bar where the route only leaves that runway
        /// (<see cref="HoldShortAnnotator.IsBarLeavingRunway"/>), as an arrival's does on its exit.
        /// </summary>
        public IReadOnlyCollection<HoldShortPoint> UnsaidBars { get; init; } = [];

        /// <summary>
        /// The carried crossing's bar where the route only leaves that runway, one of <see cref="UnsaidBars"/>; null otherwise. The
        /// pilot's readback passes it in silence too, unless the controller named that runway.
        /// </summary>
        public HoldShortPoint? CarriedLeavingBar { get; init; }
    }

    /// <summary>What settles a route's runway crossings beyond the aircraft, its layout and the route.</summary>
    /// <param name="AutoCrossRunwayMode">Which runway crossings the scenario pre-clears.</param>
    /// <param name="ActiveRunways">The room's active runways.</param>
    /// <param name="KeepsHeldCrossing">The taxi is an <c>RTAXI</c> (<see cref="TaxiCoreOptions.KeepsHeldCrossing"/>).</param>
    internal sealed record RunwayCrossingRules(AutoCrossRunwayMode AutoCrossRunwayMode, ActiveRunways ActiveRunways, bool KeepsHeldCrossing);

    /// <summary>
    /// Settles which runway crossings of a resolved <paramref name="route"/> are cleared before the clearance's own CROSS keywords:
    /// the one carried over from where the aircraft is (<see cref="CarryPriorRunwayCrossing"/>) and those the scenario auto-crosses
    /// (<see cref="TaxiRouteAutoCross.Apply"/>). The install of a TAXI runs it, and so does a preview that needs the bars of
    /// <see cref="ResolveTaxiRoute"/>'s route as the aircraft will drive them. It changes the route only, never the aircraft.
    /// </summary>
    internal static TaxiCrossings SettleRunwayCrossings(
        AircraftState aircraft,
        AirportGroundLayout groundLayout,
        TaxiRoute route,
        RunwayCrossingRules rules
    )
    {
        (string? implicitCrossLabel, HoldShortPoint? leftRunwayBar, HoldShortPoint? carriedBar) = CarryPriorRunwayCrossing(
            aircraft,
            groundLayout,
            route,
            rules.KeepsHeldCrossing
        );
        TaxiRouteAutoCross.Apply(route, rules.AutoCrossRunwayMode, rules.ActiveRunways.For(groundLayout.AirportId));
        List<HoldShortPoint> unsaid = SilentBarsOf(leftRunwayBar, route, aircraft);
        HoldShortPoint? leavingBar = ((carriedBar is not null) && LeavesRunwayAt(groundLayout, route, carriedBar)) ? carriedBar : null;
        if ((leavingBar is not null) && !unsaid.Contains(leavingBar))
        {
            unsaid.Add(leavingBar);
        }

        return new TaxiCrossings(implicitCrossLabel, leftRunwayBar)
        {
            StandingRunway = StandingRunwayOf(aircraft),
            UnsaidBars = unsaid,
            CarriedLeavingBar = leavingBar,
        };
    }

    /// <summary>Whether <paramref name="route"/> reaches <paramref name="bar"/> from its runway's side, leaving that runway.</summary>
    private static bool LeavesRunwayAt(AirportGroundLayout layout, TaxiRoute route, HoldShortPoint bar) =>
        route.Segments.Any(s => (s.ToNodeId == bar.NodeId) && HoldShortAnnotator.IsBarLeavingRunway(layout, s));

    /// <summary>
    /// Clears the runway crossings a finalised route carries over, auto-crosses and the CROSS keywords name. Returns the result the
    /// TAXI finishes with instead of being installed: an instructed exit on the landing rollout, or a route stored at a LAHSO hold.
    /// </summary>
    private static CommandResult? CarryRouteCrossings(PreparedTaxi prepared, TaxiRoute route, out TaxiCrossings crossings)
    {
        TaxiResolveInputs inputs = prepared.Inputs;
        AircraftState aircraft = inputs.Aircraft;
        AirportGroundLayout groundLayout = inputs.Layout;
        TaxiCoreOptions options = inputs.Options;
        TaxiResolution resolved = prepared.Resolved;
        TaxiCommand taxi = resolved.Command;
        crossings = new TaxiCrossings(null, null);

        // On the landing rollout the TAXI is an instructed exit plus a route stored for when the exit completes; the landing's
        // phases keep running (GroundCommandHandler.RolloutTaxi.cs).
        if (aircraft.Phases?.CurrentPhase is LandingPhase landing)
        {
            return TryTaxiOnRollout(landing, new RolloutTaxiRequest(inputs, taxi, route, resolved));
        }

        // Implicit first-crossing clearance: when the aircraft is already holding short of a
        // runway, or is landing on or exiting one (it must taxi past that runway's hold-short
        // bars to finish clearing the runway it just landed on, not hold short of the runway it
        // is leaving), and the new route's first runway crossing is for that same runway, a
        // directed TAXI (one naming a destination or a further taxiway) authorizes that crossing.
        // The pilot readback states it, except at a bar the route only leaves that runway by, which
        // is passed in silence unless the controller named the runway (ReadbackSilentBars). A bare
        // TAXI on the aircraft's own taxiway never reaches this point: IsBareTaxiOnOwnTaxiway
        // refuses it before the route is built.
        // A cleared crossing works the same way once stopping would leave part of the aircraft
        // past the runway's entry holding-position marking — its nose past it, whether the
        // crossing phase is running or the taxi has not yet handed over to it: a TAXI that leaves
        // the crossing out does not cancel it, and the aircraft finishes crossing. Short of the
        // marking the new route holds short as written; HOLD and HS still stop it.
        // An aircraft between a runway's bars, leaving it by a cleared bar and not yet clear of it, keeps that runway cleared too.
        // Subsequent crossings still require explicit clearance.
        crossings = SettleRunwayCrossings(
            aircraft,
            groundLayout,
            route,
            new RunwayCrossingRules(options.AutoCrossRunwayMode, options.ActiveRunways, options.KeepsHeldCrossing)
        );
        ApplyCrossKeywords(route, taxi);
        PrefixClearOfRunwayAdvisory(route);

        // Held on the runway after a LAHSO stop, a TAXI whose route enters the runway held short of is stored until CROSS
        // (GroundCommandHandler.RolloutTaxi.cs); one that never enters it, or carries CROSS of it, is installed below.
        if (TryStoreTaxiAtLahsoHold(new RolloutTaxiRequest(inputs, taxi, route, resolved), crossings.LeftRunwayBar) is { } storedAtHold)
        {
            return storedAtHold;
        }

        return null;
    }

    /// <summary>A TAXI installed on the aircraft, with what the response reads from the state the install replaced.</summary>
    /// <param name="TaxiPhases">The fresh phase list, not yet started.</param>
    /// <param name="UnableEndHold">The no-destination end hold the aircraft is unable to make, or null.</param>
    /// <param name="PushBackStand">The stand left, when it is one normally pushed back from, or null.</param>
    /// <param name="PushTurnAboutNote">The note on a push the aircraft turns about after, or null.</param>
    /// <param name="DroppedNote">The note naming the stored clearances the install dropped, or null.</param>
    private sealed record InstalledTaxi(
        PhaseList TaxiPhases,
        HoldShortTarget? UnableEndHold,
        StandLeft? PushBackStand,
        string? PushTurnAboutNote,
        string? DroppedNote
    );

    /// <summary>
    /// Replaces the aircraft's phases with a fresh taxi phase list on <paramref name="route"/>: reads what the response notes before the
    /// reset erases it, captures the departure-runway assignment, resets the ground flags and assigns the runway the route names.
    /// </summary>
    private static InstalledTaxi InstallTaxi(PreparedTaxi prepared, TaxiRoute route)
    {
        TaxiResolveInputs inputs = prepared.Inputs;
        AircraftState aircraft = inputs.Aircraft;
        AirportGroundLayout groundLayout = inputs.Layout;
        TaxiCoreOptions options = inputs.Options;
        TaxiCommand taxi = prepared.Resolved.Command;
        TaxiCommand asCleared = inputs.AsCleared;
        AircraftCategory category = inputs.Category;

        RunwayInfo? detectedRunway = DetectTaxiRunway(inputs, taxi, route);

        // A live TAXI / TAXIAUTO off a stand that is normally pushed back from is still accepted and taxis; the
        // response notes what the stand usually needs. Read here, while the aircraft is still at its stand: the
        // reset below drops the AtParkingPhase and the parking spot the note reads.
        StandLeft? pushBackStand = PushBackStandTaxiedFrom(aircraft, groundLayout, category);

        // Read while the aircraft still holds after its push: the reset below replaces that phase.
        string? pushTurnAboutNote = PushTurnAboutResultNote(
            aircraft,
            new PushTurnAboutInputs(groundLayout, route, asCleared),
            options.ResultReachesController
        );

        // Captured before the fresh PhaseList below drops the old clearance: both the arrival gate and the
        // runway-change warning read state this reset erases.
        DepartureRunwayAssignment priorAssignment = CaptureDepartureRunwayAssignment(aircraft);
        RunwayInfo? keptAssignedRunway = aircraft.Phases?.AssignedRunway;
        RunwayInfo? keptDepartureRunway = aircraft.Phases?.DepartureRunway;
        string? droppedNote = TaxiDroppedClearancesNote(aircraft, options, detectedRunway, priorAssignment);

        // Clear current phases
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, options.ActiveRunways, groundLayout);
        aircraft.Phases?.Clear(ctx);

        // Set up the taxi route and phase
        aircraft.Ground.AssignedTaxiRoute = route;
        HoldShortTarget? unableEndHold = UnableNoDestinationEndHold(aircraft, groundLayout, route);
        JudgeFirstTaxiwayBarAtArming(aircraft, groundLayout, route);
        aircraft.Ground.AwaitingTaxiInCall = false;
        aircraft.Ground.Hold = null;
        // A fresh taxi clearance resets the commanded taxi speed to the category default, and restates the expedite: a TAXI
        // without EXP ends a running one (7110.65 §2-1-5.b, by analogy: a restated clearance without the expedite cancels it).
        aircraft.Ground.CommandedTaxiSpeedKts = null;
        if (!taxi.Expedite)
        {
            EndRouteExpedite(aircraft);
        }

        aircraft.Ground.IsExpeditingTaxi = taxi.Expedite;
        // The aircraft is leaving whatever stand it was on. A taxi to parking re-sets this when it
        // arrives (the zero-segment fallback below, or TaxiingPhase on route completion).
        aircraft.Ground.ParkingSpot = null;

        if (taxi.NoDelete)
        {
            aircraft.Ground.AutoDeleteExempt = true;
            aircraft.Ground.NoDeleteRequested = true;
        }

        PhaseList taxiPhases = InstallFreshTaxiPhaseList(aircraft, detectedRunway, priorAssignment, options.Clearance);
        if (options.KeepsRunwayAssignment)
        {
            // A stored departure clearance is not carried: this route's end would consume it and depart from past the crossed
            // runway's far-side bar (TaxiingPhase.ApplyDepartureClearanceIfPending).
            taxiPhases.AssignedRunway = keptAssignedRunway;
            taxiPhases.DepartureRunway = keptDepartureRunway;
        }

        return new InstalledTaxi(taxiPhases, unableEndHold, pushBackStand, pushTurnAboutNote, droppedNote);
    }

    /// <summary>
    /// The note a TAXI, TAXIAUTO, RTAXI or a CROSS at a taxiway hold short answers with for the stored clearances its fresh phase list
    /// drops (<see cref="DroppedClearancesNote"/>). Null for the taxi a takeoff or line-up clearance at a taxiway hold short issues
    /// itself, which is no re-TAXI, and an RTAXI leaves its stored takeoff or line-up clearance to
    /// <see cref="CarryStoredDepartureClearance"/>.
    /// </summary>
    private static string? TaxiDroppedClearancesNote(
        AircraftState aircraft,
        TaxiCoreOptions options,
        RunwayInfo? assignedRunway,
        DepartureRunwayAssignment prior
    ) =>
        (options.Clearance == DepartureRunwayClearance.Taxi)
            ? DroppedClearancesNote(aircraft, assignedRunway, prior, includeDeparture: !options.KeepsStoredDepartureClearance)
            : null;

    /// <summary>
    /// The note naming each stored clearance a fresh phase list drops, read before the reset: the takeoff or line-up clearance first,
    /// then the landing clearance, each with the runway it names — <c>(dropped: takeoff clearance for 28R; landing clearance for
    /// 28R)</c>. The takeoff or line-up clearance is left out when <paramref name="includeDeparture"/> is false, and when
    /// <paramref name="assignedRunway"/> changes the departure runway with no departure clearance read: the runway-change warning
    /// then says the takeoff clearance is void (<see cref="WarnIfDepartureRunwayChanged"/>). Null when nothing is dropped.
    /// </summary>
    /// <param name="aircraft">The aircraft, before its phase list is replaced.</param>
    /// <param name="assignedRunway">The runway the new clearance assigns, or null when it assigns none.</param>
    /// <param name="prior">The assignment captured before the reset, which the runway-change warning reads too.</param>
    /// <param name="includeDeparture">Whether a stored takeoff or line-up clearance is named.</param>
    private static string? DroppedClearancesNote(
        AircraftState aircraft,
        RunwayInfo? assignedRunway,
        DepartureRunwayAssignment prior,
        bool includeDeparture
    )
    {
        List<string> dropped = [];
        if (includeDeparture && (DroppedDepartureClearance(aircraft, assignedRunway, prior) is { } departure))
        {
            dropped.Add(departure);
        }

        if ((aircraft.Phases is { LandingClearance: not null } phases) && !HasLandedOnItsClearance(phases))
        {
            dropped.Add(ClearanceForRunway("landing clearance", phases.ClearedRunwayId));
        }

        return (dropped.Count == 0) ? null : $"(dropped: {string.Join("; ", dropped)})";
    }

    /// <summary>
    /// The aircraft has landed on the landing clearance it still carries, which the landing consumed, so a new clearance does not drop
    /// it: its phase list has run a <see cref="LandingPhase"/> or is running one — the rollout, and the taxi to the parallel's hold
    /// short <see cref="RunwayExitPhase"/> appends to the landing's own list — or it is exiting the runway or holding after the exit on
    /// a list of its own. A landing phase still ahead of the current one (an approach) does not count.
    /// </summary>
    private static bool HasLandedOnItsClearance(PhaseList phases)
    {
        int landing = phases.Phases.FindIndex(phase => phase is LandingPhase);
        return ((landing >= 0) && (landing <= phases.CurrentIndex)) || (phases.CurrentPhase is RunwayExitPhase or HoldingAfterExitPhase);
    }

    /// <summary>
    /// The stored takeoff or line-up clearance a fresh phase list drops, as the note names it, or null when there is none or the
    /// runway-change warning already voids it: <paramref name="assignedRunway"/> is not the departure runway it was issued for, and no
    /// departure clearance was read (<paramref name="prior"/>), so the warning names the takeoff clearance.
    /// </summary>
    private static string? DroppedDepartureClearance(AircraftState aircraft, RunwayInfo? assignedRunway, DepartureRunwayAssignment prior)
    {
        if (aircraft.Phases?.DepartureClearance is not { } clearance)
        {
            return null;
        }

        string? briefed = aircraft.Procedure.DepartureRunway;
        if (
            !prior.DepartureClearanceRead
            && (briefed is { Length: > 0 })
            && (assignedRunway is not null)
            && !RunwayIdentifier
                .NormalizeDesignator(briefed)
                .Equals(RunwayIdentifier.NormalizeDesignator(assignedRunway.Designator), StringComparison.OrdinalIgnoreCase)
        )
        {
            return null;
        }

        string kind = (clearance.Type == ClearanceType.LineUpAndWait) ? "line up and wait clearance" : "takeoff clearance";
        return ClearanceForRunway(kind, (briefed is { Length: > 0 }) ? briefed : aircraft.Phases.AssignedRunway?.Designator);
    }

    /// <summary><c>{kind} for 28R</c>, or the bare <paramref name="kind"/> when no runway is known.</summary>
    private static string ClearanceForRunway(string kind, string? runway) =>
        (runway is { Length: > 0 }) ? $"{kind} for {RunwayIdentifier.ToDisplayDesignator(runway)}" : kind;

    /// <summary><paramref name="msg"/> with the dropped-clearances note after it, or unchanged when there is none.</summary>
    private static string WithDroppedNote(string msg, string? droppedNote) => (droppedNote is null) ? msg : $"{msg} {droppedNote}";

    /// <summary>The runway a TAXI assigns: the one it names, else the one its route ends at; none for a CROSS at a taxiway hold.</summary>
    private static RunwayInfo? DetectTaxiRunway(TaxiResolveInputs inputs, TaxiCommand taxi, TaxiRoute route)
    {
        AircraftState aircraft = inputs.Aircraft;
        AirportGroundLayout groundLayout = inputs.Layout;
        TaxiCoreOptions options = inputs.Options;

        // Auto-detect runway from final node when no explicit destination runway; a CROSS at a taxiway hold keeps the one it has.
        RunwayInfo? detectedRunway = null;
        if ((taxi.DestinationRunway is null) && (route.Segments.Count > 0) && !options.KeepsRunwayAssignment)
        {
            detectedRunway = DetectRunwayFromRoute(route, groundLayout, aircraft);
        }
        else if (taxi.DestinationRunway is not null)
        {
            detectedRunway = CommandDispatcher.ResolveRunway(aircraft, taxi.DestinationRunway);
        }

        return detectedRunway;
    }

    /// <summary>
    /// Finishes a TAXI whose route to a gate, helipad or spot has no segments because the aircraft already stands on it: it parks or
    /// holds there. An aircraft only snapped to the destination's node, physically away from it, is re-routed from a neighbour
    /// instead (<see cref="RerouteZeroSegmentParking"/>, which replaces <paramref name="route"/>), and null is returned.
    /// </summary>
    private static CommandResult? TryFinishAtZeroSegmentParking(PreparedTaxi prepared, InstalledTaxi installed, ref TaxiRoute route)
    {
        AirportGroundLayout groundLayout = prepared.Inputs.Layout;
        TaxiCommand taxi = prepared.Resolved.Command;

        // Zero-segment route to parking: A* snapped the aircraft to the destination node.
        // Only skip TaxiingPhase when the aircraft is genuinely at the spot; if it's
        // physically distant (e.g. after pushback), re-route from the nearest neighbor
        // so TaxiingPhase drives the aircraft back to the parking position.
        string? parkingName = route.DestinationParking ?? route.DestinationSpot;
        if ((route.Segments.Count == 0) && (parkingName is not null))
        {
            // A gate or helipad is a stand the aircraft parks on; a taxi spot is an intermediate waypoint
            // it waits on for further instructions. Same rule — and the same discriminator, the route's
            // parking destination — as TaxiingPhase.CompleteRoute, the moving-route counterpart to this
            // standing-on-the-destination shortcut. The sigil is the token that names the destination in a
            // command, so it has to follow the same split.
            bool atStand = route.DestinationParking is not null;
            string destinationSigil = atStand ? "@" : "$";

            GroundNode? destNode = taxi.DestinationSpot is not null
                ? groundLayout.FindSpotNodeByName(taxi.DestinationSpot)
                : (groundLayout.FindHelipadByName(taxi.DestinationParking!) ?? groundLayout.FindParkingByName(taxi.DestinationParking!));

            bool rerouted = RerouteZeroSegmentParking(prepared, destNode, destinationSigil, parkingName, ref route);
            if (!rerouted)
            {
                return HoldAtZeroSegmentParking(prepared, installed, route, destinationSigil, parkingName);
            }
        }

        return null;
    }

    /// <summary>
    /// Re-routes an aircraft that snapped to <paramref name="destNode"/> while physically away from it from the neighbour of the
    /// node closest to it, so TaxiingPhase drives it back onto the stand. Returns whether it did, replacing <paramref name="route"/>.
    /// </summary>
    private static bool RerouteZeroSegmentParking(
        PreparedTaxi prepared,
        GroundNode? destNode,
        string destinationSigil,
        string parkingName,
        ref TaxiRoute route
    )
    {
        TaxiResolveInputs inputs = prepared.Inputs;
        AircraftState aircraft = inputs.Aircraft;
        AirportGroundLayout groundLayout = inputs.Layout;
        TaxiCoreOptions options = inputs.Options;
        TaxiCommand taxi = prepared.Resolved.Command;
        AircraftCategory category = inputs.Category;
        WakeTurbulenceData.WakeClass wakeClass = inputs.WakeClass;
        double aircraftLengthFt = inputs.AircraftLengthFt;

        const double atParkingThresholdNm = RampZeroSegmentRoll.AtDestinationThresholdFt / GeoMath.FeetPerNm;
        double distToDest = (destNode is not null) ? GeoMath.DistanceNm(aircraft.Position, destNode.Position) : 0;

        bool rerouted = false;
        if ((destNode is not null) && (distToDest > atParkingThresholdNm))
        {
            // Aircraft is far from parking but snapped to the same node.
            // Re-route from the neighbor of destNode closest to the aircraft.
            GroundNode? bestNeighbor = NearestNeighborOf(destNode, aircraft);

            if (bestNeighbor is not null)
            {
                TaxiRoute? reroute = TaxiPathfinder.FindRoute(groundLayout, bestNeighbor.Id, destNode.Id, category, wakeClass);
                if ((reroute is not null) && (reroute.Segments.Count > 0))
                {
                    route = TaxiApproachLeg.Prepend(
                        groundLayout,
                        aircraft.Position,
                        aircraft.TrueHeading,
                        SetDestination(reroute, taxi),
                        aircraftLengthFt
                    );
                    aircraft.Ground.AssignedTaxiRoute = route;
                    aircraft.Ground.AwaitingTaxiInCall = false;
                    HoldShortAnnotator.ComputeHoldShortPositions(
                        groundLayout,
                        route,
                        aircraftLengthFt,
                        aircraft.Position,
                        RunwayCrossingEnd.TailOverNamer(aircraft.Position, groundLayout, options.ActiveRunways, aircraft.Phases?.AssignedRunway)
                    );
                    rerouted = true;

                    Log.TryTaxiZeroSegmentReRouteVia(aircraft.Callsign, bestNeighbor.Id, destinationSigil, parkingName, route.Segments.Count);
                }
            }
        }

        return rerouted;
    }

    /// <summary>The neighbour of <paramref name="destNode"/> closest to <paramref name="aircraft"/>, or null when it has none.</summary>
    private static GroundNode? NearestNeighborOf(GroundNode destNode, AircraftState aircraft)
    {
        GroundNode? bestNeighbor = null;
        double bestNeighborDist = double.MaxValue;
        foreach (IGroundEdge edge in destNode.Edges)
        {
            GroundNode neighbor = edge.OtherNode(destNode);
            double d = GeoMath.DistanceNm(aircraft.Position, neighbor.Position);
            if (d < bestNeighborDist)
            {
                bestNeighborDist = d;
                bestNeighbor = neighbor;
            }
        }

        return bestNeighbor;
    }

    /// <summary>Parks the aircraft on the stand, or holds it on the spot, it already stands on, and answers the TAXI.</summary>
    private static CommandResult HoldAtZeroSegmentParking(
        PreparedTaxi prepared,
        InstalledTaxi installed,
        TaxiRoute route,
        string destinationSigil,
        string parkingName
    )
    {
        TaxiResolveInputs inputs = prepared.Inputs;
        AircraftState aircraft = inputs.Aircraft;
        TaxiCoreOptions options = inputs.Options;
        TaxiCommand taxi = prepared.Resolved.Command;
        PhaseList taxiPhases = installed.TaxiPhases;
        bool atStand = route.DestinationParking is not null;

        SetClearanceTaxiways(route, inputs.AsCleared, options.IsTaxiAuto);
        if (atStand)
        {
            aircraft.Ground.ParkingSpot = route.DestinationParking;
        }

        taxiPhases.Add(atStand ? new AtParkingPhase() : new HoldingInPositionPhase());
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, options.ActiveRunways, inputs.Layout);
        taxiPhases.Start(ctx);
        string withoutDelay = taxi.Expedite ? CommandDescriber.WithoutDelaySuffix : "";
        return CommandDispatcher.Ok(WithDroppedNote($"Taxi via {destinationSigil}{parkingName}{withoutDelay}", installed.DroppedNote)) with
        {
            EffectiveCommand = prepared.Resolved.EffectiveCommand,
        };
    }

    /// <summary>Starts the installed taxi on <paramref name="route"/> and answers the TAXI with its readback and notes.</summary>
    private static CommandResult BuildTaxiResult(PreparedTaxi prepared, InstalledTaxi installed, TaxiRoute route, TaxiCrossings crossings)
    {
        TaxiResolveInputs inputs = prepared.Inputs;
        AircraftState aircraft = inputs.Aircraft;
        AirportGroundLayout groundLayout = inputs.Layout;
        TaxiCoreOptions options = inputs.Options;
        TaxiResolution resolved = prepared.Resolved;
        TaxiCommand taxi = resolved.Command;
        TaxiCommand asCleared = inputs.AsCleared;
        PhaseList taxiPhases = installed.TaxiPhases;
        HoldShortTarget? unableEndHold = installed.UnableEndHold;
        string? pushTurnAboutNote = installed.PushTurnAboutNote;
        string? startBlocker = prepared.StartBlocker;

        SetClearanceTaxiways(route, asCleared, options.IsTaxiAuto);
        taxiPhases.Add(new TaxiingPhase());
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, options.ActiveRunways, groundLayout);
        taxiPhases.Start(ctx);
        StandTurn standTurn = JudgeStandTurn(aircraft, installed.PushBackStand, options);

        string msg = TaxiReadbackMessage(prepared, route, unableEndHold, crossings.StandingRunway);
        msg = WithResponseNotes(
            msg,
            RouteWarningsFor(aircraft, route, groundLayout, inputs.Traffic, options.ResultReachesController),
            crossings.ImplicitCrossLabel,
            standTurn.Note
        );
        if (pushTurnAboutNote is not null)
        {
            msg += $" ({pushTurnAboutNote})";
        }

        if (startBlocker is not null)
        {
            msg += $" (blocked by {startBlocker})";
        }

        msg = WithDroppedNote(msg, installed.DroppedNote);
        var readbackSource = new TaxiRouteReadbackSource(route, groundLayout, asCleared, resolved.EndsShort, aircraft, options.ActiveRunways)
        {
            LeftRunwayBar = crossings.LeftRunwayBar,
            StandingRunway = crossings.StandingRunway,
            CarriedLeavingBar = crossings.CarriedLeavingBar,
        };
        return CommandDispatcher.Ok(msg) with
        {
            EffectiveCommand = AsAppliedTaxiAuto(taxi, options, resolved.EffectiveCommand),
            PilotReadback =
                options.IsTaxiAuto ? null
                : (unableEndHold is { } unableHold) ? UnableToHoldShortReadback(unableHold)
                : RouteReadback(readbackSource, new RouteReadbackCrossings([], [], [])),
            // An unable answer is no route readback, so no CROSS or RES of the block reads it again.
            TaxiRouteReadback = (options.IsTaxiAuto || (unableEndHold is not null)) ? null : readbackSource,
            PilotRemark = standTurn.PilotRemark,
        };
    }

    /// <summary>
    /// The readback sentence a TAXI answers with, before its notes: already at the runway, unable to hold short where it ends, the
    /// planned roll onto the destination, or the route read back, its leading roll along <paramref name="standingRunway"/>, the runway
    /// the aircraft stood on, left out unless the clearance names it.
    /// </summary>
    private static string TaxiReadbackMessage(PreparedTaxi prepared, TaxiRoute route, HoldShortTarget? unableEndHold, string? standingRunway)
    {
        TaxiResolution resolved = prepared.Resolved;
        TaxiCommand taxi = resolved.Command;
        TaxiCoreOptions options = prepared.Inputs.Options;

        string msg;
        if ((route.Segments.Count == 0) && (taxi.DestinationRunway is not null))
        {
            string runwayDisplay = RunwayIdentifier.ToDisplayDesignator(taxi.DestinationRunway);
            msg = route.Warnings.Contains(RouteMaterialiser.AlreadyPastHoldLineWarning(taxi.DestinationRunway))
                ? $"Already at runway {runwayDisplay} — holding in place (runway {runwayDisplay} assigned)"
                : $"Already at runway {runwayDisplay} — holding short (runway {runwayDisplay} assigned)";
        }
        else if (unableEndHold is { } unableTarget)
        {
            msg = UnableToHoldShortMessage(unableTarget);
        }
        else
        {
            msg = resolved.RollReadback is { } rollReadback
                ? rollReadback + (taxi.Expedite ? CommandDescriber.WithoutDelaySuffix : "")
                : BuildTaxiReadback(
                    route,
                    prepared.Inputs.Layout,
                    taxi,
                    new TaxiReadbackInputs(resolved.OccupiedTaxiway, resolved.EndsShort, !options.IsTaxiAuto, null, null)
                    {
                        StandingRunway = standingRunway,
                    }
                );
        }

        return msg;
    }

    /// <summary>
    /// The command the solo pilot reads back for a resolved taxi: a <c>TAXIAUTO</c> whose <c>@GATE</c> resolved to a stand picked
    /// inside a flight-plan parking area carries the area (<see cref="TaxiAutoCommand.DestinationArea"/>), so the readback names the
    /// area and not the stand inside it; every other result keeps <paramref name="effectiveCommand"/>.
    /// </summary>
    /// <param name="taxi">The working command the route resolved from.</param>
    /// <param name="options">The clearance's options, whose <see cref="TaxiCoreOptions.IsTaxiAuto"/> says whether it was a TAXIAUTO.</param>
    /// <param name="effectiveCommand">The as-applied TAXI of a dropped lead-out lane, or null.</param>
    private static ParsedCommand? AsAppliedTaxiAuto(TaxiCommand taxi, TaxiCoreOptions options, TaxiCommand? effectiveCommand)
    {
        if (!options.IsTaxiAuto || (taxi.DestinationArea is not { Length: > 0 } area))
        {
            return effectiveCommand;
        }

        return new TaxiAutoCommand(taxi.DestinationRunway, taxi.DestinationParking, taxi.DestinationSpot, taxi.Expedite) { DestinationArea = area };
    }

    /// <summary>
    /// The implicit first-crossing clearance <see cref="TryTaxiCore"/> carries over to a new route: the runway the aircraft is
    /// holding short of, crossing past its entry marking, landing on or exiting, or standing on, whose carried crossing on
    /// <paramref name="route"/> (<see cref="CarriedCrossing"/>) is cleared. Returns the crossing the readback states, and — when the
    /// aircraft stands on that runway and leaves it — the bar it leaves by, cleared and unread, in its place; both null otherwise.
    /// The carried bar itself comes last, null when none is carried.
    /// With <paramref name="keepsHeldCrossing"/> (an <c>RTAXI</c>) a hold short nobody has released carries nothing: the aircraft
    /// stays held until CROSS. A hold a CROSS has already released (<see cref="HoldIsCleared"/>) carries as it does for a TAXI.
    /// </summary>
    private static (string? ImplicitCrossLabel, HoldShortPoint? LeftRunwayBar, HoldShortPoint? CarriedBar) CarryPriorRunwayCrossing(
        AircraftState aircraft,
        AirportGroundLayout groundLayout,
        TaxiRoute route,
        bool keepsHeldCrossing
    )
    {
        string? priorRwy = aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase priorHold when keepsHeldCrossing && !HoldIsCleared(priorHold) => null,
            HoldingShortPhase priorHold when priorHold.HoldShort.TargetName is { Length: > 0 } heldRwy => heldRwy,
            CrossingRunwayPhase crossing
                when (crossing.RunwayId is { Length: > 0 } crossingRwyId) && (crossing.NosePastNearMarkingFt(aircraft, groundLayout) > 0.0) =>
                crossingRwyId,
            TaxiingPhase when TaxiingPhase.CrossingUnderwayRunway(aircraft, groundLayout) is { } underwayRwy => underwayRwy,
            RunwayExitPhase exitPhase when exitPhase.RunwayId is { Length: > 0 } exitRwy => exitRwy,
            HoldingAfterExitPhase afterExit when afterExit.RunwayId is { Length: > 0 } afterExitRwy => afterExitRwy,
            RunwayHoldingPhase
            or HoldingInPositionPhase
                when (aircraft.Phases?.AssignedRunway?.Designator is { Length: > 0 } standingRwy)
                    && TaxiPathfinder.IsOnRunwayPavement(groundLayout, aircraft.Position, standingRwy) => standingRwy,
            _ => null,
        };
        BindLahsoHoldCrossing(aircraft, route);
        string? implicitCrossLabel = null;
        HoldShortPoint? leftRunwayBar = null;
        HoldShortPoint? carriedBar = null;
        if (priorRwy is not null)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.TryTaxiRunwayCrossingCarriedOverTo(aircraft.Callsign, priorRwy, aircraft.Phases?.CurrentPhase?.GetType().Name ?? "none");
            }
            if (CarriedCrossing(route, groundLayout, aircraft, priorRwy) is { TargetName: { Length: > 0 } crossingRwy } firstCrossing)
            {
                firstCrossing.IsCleared = true;
                carriedBar = firstCrossing;
                // Standing on the runway, the aircraft leaves it rather than crosses it: the bar stays cleared, unread.
                bool leavesStandingRunway = StandsOnRunway(aircraft);
                leftRunwayBar = leavesStandingRunway ? firstCrossing : null;
                implicitCrossLabel = leavesStandingRunway ? null : crossingRwy;
                Log.TryTaxiImplicitCrossOfAtNode(aircraft.Callsign, crossingRwy, firstCrossing.NodeId, priorRwy);
            }
        }

        return (implicitCrossLabel, leftRunwayBar, carriedBar);
    }

    /// <summary>
    /// Whether a <c>CROSS</c> has already released <paramref name="hold"/>: its <see cref="ClearanceType.RunwayCrossing"/> requirement
    /// is satisfied, which is what the hold ends on at its next tick. Read before the tick, an <c>RTAXI</c> beside the CROSS sees the
    /// bar as cleared and carries the crossing as a TAXI does.
    /// </summary>
    private static bool HoldIsCleared(HoldingShortPhase hold) =>
        hold.Requirements.Any(static req => (req.Type == ClearanceType.RunwayCrossing) && req.IsSatisfied);

    /// <summary>A TAXI resolved from where the aircraft stands, before anything is installed.</summary>
    /// <param name="Inputs">What the resolution ran on.</param>
    /// <param name="Taxi">The working command it resolved: the clearance with its spot vias rewritten and its hold-short hints folded.</param>
    /// <param name="Resolved">The route, or the refusal.</param>
    /// <param name="StartBlocker">The aircraft that kept the taxi from starting at the nearest node, or null.</param>
    private sealed record PreparedTaxi(TaxiResolveInputs Inputs, TaxiCommand Taxi, TaxiResolution Resolved, string? StartBlocker);

    /// <summary>The outcome of <see cref="ResolveTaxiFromPosition"/>: a resolution, or the refusal given before one could run.</summary>
    private sealed record TaxiPreparation(PreparedTaxi? Prepared, CommandResult? Refusal);

    /// <summary>
    /// The levels a resolution logs at (<see cref="TaxiResolveInputs.FailureLogLevel"/>, <see cref="TaxiResolveInputs.RouteLogLevel"/>,
    /// <see cref="TaxiResolveInputs.ReversalLogLevel"/>).
    /// </summary>
    private readonly record struct TaxiLogLevels(LogLevel Failure, LogLevel Route, LogLevel Anomaly);

    /// <summary>A clearance being given, whose resolution is worth telling once.</summary>
    private static readonly TaxiLogLevels ClearanceLogLevels = new(LogLevel.Warning, LogLevel.Information, LogLevel.Warning);

    /// <summary>A route previewed with nothing installed, which a deferred GIVEWAY runs on every sub-tick.</summary>
    private static readonly TaxiLogLevels PreviewLogLevels = new(LogLevel.Debug, LogLevel.Debug, LogLevel.Debug);

    /// <summary>
    /// Resolves a TAXI from where the aircraft stands without changing it: the clearance's spot vias, its hold-short directional
    /// hints, the start node clear of the traffic in view, and the route from there. <see cref="TryTaxiCore"/> runs this and then
    /// installs; <see cref="ResolveTaxiRoute"/> runs only this.
    /// </summary>
    private static TaxiPreparation ResolveTaxiFromPosition(
        AircraftState aircraft,
        TaxiCommand taxi,
        AirportGroundLayout groundLayout,
        TaxiCoreOptions options,
        TaxiLogLevels logLevels
    )
    {
        // The clearance as the controller worded it. When a cleared taxiway has to be dropped below, the
        // pilot's readback is built from this minus the dropped lane — not from the internally folded /
        // prepended working copy — so the solo student hears "unable M4, taxi via M1 …" and nothing else.
        TaxiCommand asCleared = taxi;

        // A $spot inside the path is a via — the route has to pass through that spot's node on its way to the
        // destination. The resolver already understands a #nodeId token, so the via is rewritten into one here,
        // the one place the clearance first meets the layout. The readback still names the lanes, because it is
        // built from the resolved route's segments and from asCleared above.
        (TaxiCommand withSpotVias, string? unknownSpot) = ResolveSpotVias(groundLayout, taxi);
        if (unknownSpot is not null)
        {
            return new TaxiPreparation(null, new CommandResult(false, $"Unknown spot {unknownSpot}"));
        }

        taxi = withSpotVias;

        // A taxiway named only as a hold-short target ("... HS E") can also be a directional hint.
        // With a destination the clearance is resolved as cleared first and the hint is folded into
        // the path only when that route cannot honor it (see ResolveRoute below — issue #395: SFO
        // "TAXI T7A A A1 1R HS H" crosses H on A and must not detour back to H after A1). Without a
        // destination the hint is the only direction cue, so it is folded up front.
        List<HoldShortTarget> foldTargets = HoldShortTaxiwaysToFold(groundLayout, taxi);
        if ((foldTargets.Count > 0) && !HasDestination(taxi))
        {
            taxi = AugmentPathWithHoldShortTaxiways(taxi, foldTargets);
            foldTargets = [];
        }

        var traffic = TaxiStartTraffic.Of(aircraft, NeighbourCandidate.OnGround(options.ListAircraft?.Invoke()));
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        var inputs = new TaxiResolveInputs
        {
            Aircraft = aircraft,
            Layout = groundLayout,
            AsCleared = asCleared,
            FoldTargets = foldTargets,
            Options = options,
            Traffic = traffic,
            Category = category,
            WakeClass = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category),
            AircraftLengthFt = AircraftLength.ResolveFt(aircraft.AircraftType),
            FailureLogLevel = logLevels.Failure,
            RouteLogLevel = logLevels.Route,
            ReversalLogLevel = logLevels.Anomaly,
        };
        if (ResolveFromFirstRoutableStart(inputs, taxi) is not { } chosen)
        {
            Log.TryTaxiNoNearestNodeAt(logLevels.Failure, aircraft.Callsign, aircraft.Position.Lat, aircraft.Position.Lon);
            return new TaxiPreparation(null, new CommandResult(false, "Cannot find position on taxiway graph"));
        }

        return new TaxiPreparation(new PreparedTaxi(inputs, taxi, chosen.Result, chosen.Candidate.Blocker), null);
    }

    /// <summary>
    /// The clearance resolved (<see cref="ResolveTaxiRouteFromStart"/>) from the first taxi start it routes from
    /// (<see cref="TaxiStartChooser.FirstRoutable"/> over <see cref="AirportGroundLayout.TaxiStartCandidates"/>), with that start;
    /// when it routes from none, the first start's refusal. Null when the layout has no node.
    /// </summary>
    private static ((GroundNode Node, string? Blocker) Candidate, TaxiResolution Result)? ResolveFromFirstRoutableStart(
        TaxiResolveInputs inputs,
        TaxiCommand taxi
    )
    {
        AircraftState aircraft = inputs.Aircraft;
        return TaxiStartChooser.FirstRoutable(
            inputs.Layout.TaxiStartCandidates(aircraft.Position, aircraft.TrueHeading, inputs.Traffic, RunwayTaxiStart.Of(aircraft)),
            start => start.Node,
            start => RoutedOrWhyNot(ResolveTaxiRouteFromStart(inputs, taxi, start.Node)),
            aircraft.Callsign
        );
    }

    /// <summary>
    /// <paramref name="resolved"/>, with why it routes nowhere from this start (<see cref="RefusalDependsOnStart"/>: another start
    /// is tried), or null when it stands: a route, or a refusal no other start could change.
    /// </summary>
    private static (TaxiResolution Result, string? Failure) RoutedOrWhyNot(TaxiResolution resolved) =>
        (resolved, RefusalDependsOnStart(resolved) ? (resolved.Refusal?.Message ?? "no route") : null);

    /// <summary>
    /// Whether <paramref name="resolved"/> is a refusal another taxi start could change: no path from this start, its pathfinding
    /// failure being <see cref="FailureKind.StartNodeUnreachable"/>, <see cref="FailureKind.TaxiwayNotConnected"/> (a cleared taxiway
    /// unreachable from here), <see cref="FailureKind.NoRouteAhead"/> (every junction of the pair lies behind where the walk joined
    /// the first cleared taxiway from this start), <see cref="FailureKind.DestinationUnreachable"/> or
    /// <see cref="FailureKind.SearchExhausted"/>. The refusals that stand as given are those no other start could change: one with
    /// no pathfinding failure (already on the taxiway, already taxied past the whole route, a terminus hold, no room to turn
    /// around, a back-taxi query), the pair refusals that name the clearance itself (<see cref="FailureKind.TaxiwaysDoNotConnect"/>,
    /// <see cref="FailureKind.CannotMakeTurn"/>, <see cref="FailureKind.NoRoomToClearRunway"/>), and a transition between two named
    /// taxiways that is infeasible or ambiguous wherever the aircraft starts.
    /// </summary>
    private static bool RefusalDependsOnStart(TaxiResolution resolved) =>
        (resolved.Route is null)
        && (
            resolved.Failure is
            {
                Kind: FailureKind.StartNodeUnreachable
                    or FailureKind.TaxiwayNotConnected
                    or FailureKind.NoRouteAhead
                    or FailureKind.DestinationUnreachable
                    or FailureKind.SearchExhausted
            }
        );

    /// <summary>
    /// The route a <c>TAXI</c> dispatched as <paramref name="dispatch"/> resolves to from where the aircraft stands, resolved as
    /// <see cref="TryTaxi(AircraftState, TaxiCommand, AirportGroundLayout?, TaxiDispatch)"/> resolves it, with nothing installed on
    /// the aircraft. Null when the aircraft is airborne or the clearance resolves to no route.
    /// </summary>
    internal static TaxiRoute? ResolveTaxiRoute(AircraftState aircraft, TaxiCommand taxi, AirportGroundLayout groundLayout, TaxiDispatch dispatch) =>
        ResolveTaxiRouteWithFailure(aircraft, taxi, groundLayout, dispatch).Route;

    /// <summary>
    /// The route a <c>TAXIAUTO</c> dispatched as <paramref name="dispatch"/> resolves to from where the aircraft stands, resolved as
    /// <see cref="TryTaxiAuto"/> resolves it, with nothing installed on the aircraft. Null when the aircraft is airborne or the
    /// clearance resolves to no route.
    /// </summary>
    internal static TaxiRoute? ResolveTaxiAutoRoute(
        AircraftState aircraft,
        TaxiAutoCommand autoTaxi,
        AirportGroundLayout groundLayout,
        TaxiDispatch dispatch
    ) =>
        aircraft.IsOnGround
            ? ResolveTaxiFromPosition(
                aircraft,
                AsTaxi(autoTaxi),
                groundLayout,
                TaxiCoreOptions.For(dispatch, isTaxiAuto: true),
                PreviewLogLevels
            ).Prepared?.Resolved?.Route
            : null;

    /// <summary>
    /// A <c>TAXI</c> resolved as <see cref="ResolveTaxiRoute"/> resolves it, with the pathfinding failure behind a refusal.
    /// </summary>
    /// <param name="Route">The route, or null when the clearance resolves to none.</param>
    /// <param name="Failure">
    /// The pathfinding failure behind the refusal, or null for a route, for an airborne aircraft, and for a refusal no pathfinder
    /// failure underlies (no start node on the graph, a route already taxied past, a ramp lane).
    /// </param>
    internal sealed record TaxiRouteResolution(TaxiRoute? Route, PathfindingFailure? Failure);

    /// <summary>
    /// The route a <c>TAXI</c> dispatched as <paramref name="dispatch"/> resolves to, with the pathfinding failure behind a refusal:
    /// <see cref="ResolveTaxiRoute"/> for a caller that has to tell one refusal from another.
    /// </summary>
    internal static TaxiRouteResolution ResolveTaxiRouteWithFailure(
        AircraftState aircraft,
        TaxiCommand taxi,
        AirportGroundLayout groundLayout,
        TaxiDispatch dispatch
    )
    {
        if (!aircraft.IsOnGround)
        {
            return new TaxiRouteResolution(null, null);
        }

        TaxiResolution? resolved = ResolveTaxiFromPosition(
            aircraft,
            taxi,
            groundLayout,
            TaxiCoreOptions.For(dispatch, isTaxiAuto: false),
            PreviewLogLevels
        ).Prepared?.Resolved;
        return new TaxiRouteResolution(resolved?.Route, resolved?.Failure);
    }

    /// <summary>
    /// The target of the no-destination end hold (<see cref="NoDestinationEndHold"/>) of the route just assigned, when the rolling
    /// aircraft can no longer brake for it: the hold is flagged unable (<see cref="MarkUnmakeable"/>) and the clearance answered
    /// unable, as an <c>HS</c> armed inside the stopping distance is. The taxi phase then moves the stop to where the firm rate
    /// stops the aircraft. Null when the route has no such hold or the aircraft can make it.
    /// </summary>
    private static HoldShortTarget? UnableNoDestinationEndHold(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route) =>
        (NoDestinationEndHold(route) is { TargetName: { } taxiway } endHold) && MarkUnmakeable(aircraft, layout, route, endHold, 0.0)
            ? new HoldShortTarget(taxiway, null, false)
            : null;

    /// <summary>
    /// Judges the first uncleared bar ahead on the route a TAXI just assigned, once, as an <c>HS</c> is judged at dispatch
    /// (<see cref="MarkUnmakeable"/>): a hold short the clearance carries to a rolling aircraft that can no longer brake for it is
    /// flagged unable, so the taxi phase moves the stop to where the firm rate stops the aircraft and the report at rest is
    /// "holding position on C". Flagged silently: the answer and the readback stay the TAXI's (YAAT-1672 owns any announcement).
    /// Flagged only when the firm-rate stop lies more than <see cref="TaxiingPhase.SetBackStopTakeFt"/> past the farther of the
    /// placed stop and the wingtip envelope entry, so a stop the aircraft makes is never flagged. A bar guarding a runway is never
    /// judged here: it keeps the last-resort dead stop at the marking (hold-short-placement.md, "Inside the stopping distance
    /// without HS"). Nor is a bar whose stop is placed where the aircraft stands (within <see cref="StopAheadToleranceFt"/> of its
    /// position): one already passed is reported beyond it with no unable call (<see cref="HoldShortArrival.BeyondWithoutUnableCall"/>).
    /// A stopped aircraft is never unable.
    /// </summary>
    private static void JudgeFirstTaxiwayBarAtArming(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route)
    {
        if (
            (TaxiingPhase.FirstUnclearedBarAhead(route) is not { Bar: { Unable: false, StopMoved: false } bar })
            || HoldingShortPhase.ProtectsRunway(bar)
            || GuardsARunway(layout, route, bar)
            || StopIsWhereTheAircraftStands(aircraft, bar)
            || !MarkUnmakeable(aircraft, layout, route, bar, TaxiingPhase.SetBackStopTakeFt)
        )
        {
            return;
        }

        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.TaxiHoldShortOfArmedBy(aircraft.Callsign, bar.TargetName, aircraft.GroundSpeed);
        }
    }

    /// <summary>The answer to a hold short the aircraft can no longer brake for: <c>Unable to hold short of T, stopping</c>.</summary>
    private static string UnableToHoldShortMessage(HoldShortTarget target) =>
        $"Unable to hold short of {PhraseologyVerbalizer.RenderHoldShortTarget(target, spoken: false)}, stopping";

    /// <summary>
    /// The crew's answer to a TAXI whose end hold it can no longer brake for, the words an <c>HS</c> inside the stopping distance
    /// is answered with (<see cref="PhraseologyVerbalizer.RenderUnableHoldShort"/>): "unable to hold short of bravo, stopping".
    /// </summary>
    private static HandlerReadback UnableToHoldShortReadback(HoldShortTarget target) =>
        new(
            CanonicalCommandType.Taxi,
            new PilotSpeechText(
                PhraseologyVerbalizer.RenderUnableHoldShort(target, spoken: false),
                PhraseologyVerbalizer.RenderUnableHoldShort(target, spoken: true)
            )
        );

    /// <summary>
    /// A clearance with no destination that ends held short of its last taxiway T
    /// (<see cref="SegmentExpander.NoDestinationTerminusAdvisory"/>), given to an aircraft whose nose is already inside T's
    /// taxiway setback (<c>max(L/2 + buffer, wingtip floor)</c> from T's centreline): when the placed stop lies ahead of the
    /// aircraft, the hold moves to where the aircraft stands, so it holds there rather than taxiing on into the setback. Any
    /// other route keeps the annotator's placement.
    /// </summary>
    private static void HoldInsideNoDestinationTerminusSetback(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route, double lengthFt)
    {
        if (
            (NoDestinationEndHold(route) is not { TargetName: { } taxiway, Latitude: { } lat, Longitude: { } lon } hold)
            || !layout.Nodes.TryGetValue(hold.NodeId, out GroundNode? junction)
        )
        {
            return;
        }

        LatLon nose = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, (lengthFt / 2.0) / GeoMath.FeetPerNm);
        IEnumerable<GroundEdge> junctionEdges = junction.Edges.OfType<GroundEdge>().Where(e => e.MatchesTaxiway(taxiway));
        double noseFt = HoldShortAnnotator.DistanceToCentrelineFt(nose, junctionEdges, junction.Position);
        double floorFt = (layout.Runways.Count > 0) ? HoldShortAnnotator.WingtipClearanceFloorFt(layout.Runways.Max(r => r.WidthFt)) : 0.0;
        double setbackFt = Math.Max((lengthFt / 2.0) + HoldShortAnnotator.TaxiwayHoldShortBufferFt, floorFt);
        var stop = new LatLon(lat, lon);
        double stopAheadFt = GeoMath.DistanceNm(aircraft.Position, stop) * GeoMath.FeetPerNm;
        if ((noseFt >= setbackFt) || !IsAhead(aircraft, stop, stopAheadFt))
        {
            return;
        }

        Log.TryTaxiNoseFtFromInsideIts(aircraft.Callsign, noseFt, taxiway, setbackFt, stopAheadFt);
        hold.Latitude = aircraft.Position.Lat;
        hold.Longitude = aircraft.Position.Lon;
    }

    /// <summary>
    /// The <see cref="HoldShortReason.RouteIncomplete"/> hold on <paramref name="route"/>'s last node that ends a clearance with
    /// no destination (<see cref="HoldShortPoint.EndsNoDestinationRoute"/>); null when the route ends any other way.
    /// </summary>
    private static HoldShortPoint? NoDestinationEndHold(TaxiRoute route) =>
        route.Segments.Count == 0
            ? null
            : route.HoldShortPoints.FirstOrDefault(h =>
                (h.NodeId == route.Segments[^1].ToNodeId) && (h.Reason == HoldShortReason.RouteIncomplete) && h.EndsNoDestinationRoute
            );

    /// <summary>
    /// Whether <paramref name="stop"/>, <paramref name="stopAheadFt"/> from the aircraft, lies ahead of it: farther than
    /// <see cref="StopAheadToleranceFt"/>, and within 90° of its heading.
    /// </summary>
    private static bool IsAhead(AircraftState aircraft, LatLon stop, double stopAheadFt) =>
        (stopAheadFt > StopAheadToleranceFt)
        && (GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, GeoMath.BearingTo(aircraft.Position, stop)) < 90.0);

    /// <summary>
    /// Whether <paramref name="bar"/>'s stop is placed where the aircraft stands: within <see cref="StopAheadToleranceFt"/> of its
    /// position, where the annotator places a stop the nose has already passed. A bar with no computed position is not placed where
    /// the aircraft stands. Measured point to point, not along the route: a stop on a later segment's fillet arc lies a chord's
    /// distance from the route distance to it.
    /// </summary>
    private static bool StopIsWhereTheAircraftStands(AircraftState aircraft, HoldShortPoint bar) =>
        (bar.Latitude is { } lat)
        && (bar.Longitude is { } lon)
        && (GeoMath.DistanceNm(aircraft.Position, new LatLon(lat, lon)) * GeoMath.FeetPerNm <= StopAheadToleranceFt);

    /// <summary>
    /// How far (ft) from the aircraft a placed stop may lie and still count as where it stands: the arming judge skips a bar whose
    /// stop is this close (<see cref="StopIsWhereTheAircraftStands"/>), and an aircraft inside a taxiway's setback is held where it
    /// stands for a stop farther ahead than this (<see cref="IsAhead"/>).
    /// </summary>
    private const double StopAheadToleranceFt = 1.0;

    /// <summary>
    /// What a TAXI's route readback is read from (<see cref="RouteReadback"/>): the route, its layout, the clearance as the
    /// controller worded it, whether the route ends short of its destination, the aircraft reading it back, and the room's
    /// active runways, which pick the end of a runway the clearance did not name.
    /// </summary>
    internal sealed record TaxiRouteReadbackSource(
        TaxiRoute Route,
        AirportGroundLayout Layout,
        TaxiCommand AsCleared,
        bool EndsShort,
        AircraftState Aircraft,
        ActiveRunways ActiveRunways
    )
    {
        /// <summary>
        /// The bar of the runway the aircraft stood on when cleared, carried as cleared and left unread: it leaves that runway, it
        /// does not cross it (<see cref="PhraseologyVerbalizer.TaxiRouteReadbackInputs.SilentBars"/>). Null otherwise.
        /// </summary>
        public HoldShortPoint? LeftRunwayBar { get; init; }

        /// <summary>
        /// The runway the aircraft stood on when cleared (<see cref="StandingRunwayOf"/>), whose leading roll the readback leaves out
        /// unless the clearance names it (<see cref="PhraseologyVerbalizer.TaxiRouteReadbackInputs.StandingRunway"/>). Null otherwise.
        /// </summary>
        public string? StandingRunway { get; init; }

        /// <summary>
        /// The bar the route only leaves a carried crossing's runway by (<see cref="TaxiCrossings.CarriedLeavingBar"/>), left unread
        /// unless the clearance or a covered command names that runway. Null otherwise.
        /// </summary>
        public HoldShortPoint? CarriedLeavingBar { get; init; }
    }

    /// <summary>
    /// The TAXI route readback read again from <paramref name="source"/>'s route as it stands now, after the rest of its block
    /// pre-cleared hold shorts on it (<see cref="BlockTaxiReadback"/>), with <paramref name="coveredRunways"/>, the runways the
    /// covered commands named, picking the end each crossed runway is read as, <paramref name="expeditedRunways"/>, the runways
    /// a covered expedited <c>CROSS</c> named, each read in its own "without delay" clause, and <paramref name="unclearedBars"/>,
    /// the bars an uncovered command of the block cleared, read as uncleared so the walk ends there silently, with no hold
    /// short and nothing past it, and that command's own clause reads the crossing.
    /// </summary>
    internal static HandlerReadback? RebuildRouteReadback(
        TaxiRouteReadbackSource source,
        IReadOnlyCollection<string> coveredRunways,
        IReadOnlyCollection<string> expeditedRunways,
        IReadOnlyCollection<HoldShortPoint> unclearedBars
    ) => RouteReadback(source, new RouteReadbackCrossings(coveredRunways, expeditedRunways, unclearedBars));

    /// <summary>
    /// What a rebuilt TAXI route readback reads its crossings with (<see cref="RebuildRouteReadback"/>): the runways covered commands
    /// named, the expedited ones among them, and the bars read as uncleared. All empty for the TAXI's own readback.
    /// </summary>
    private sealed record RouteReadbackCrossings(
        IReadOnlyCollection<string> NamedRunways,
        IReadOnlyCollection<string> ExpeditedRunways,
        IReadOnlyCollection<HoldShortPoint> UnclearedBars
    );

    /// <summary>
    /// Whether the TAXI route readback read off <paramref name="route"/> already says <paramref name="command"/>, a <c>CROSS</c>
    /// or <c>RES</c> issued in the same block, so its own clause is dropped: it names at least one runway and, a <c>CROSS</c>,
    /// no taxiway (<see cref="CoverableRunways"/>), and every bar of every
    /// runway it names is cleared on the route, is not one of <paramref name="unclearedBars"/> (bars the readback reads as
    /// uncleared), and lies at or before the readback's first stop, so the readback reads that crossing. An expedited
    /// <c>CROSS</c> is covered like any other; the readback reads its runways "without delay".
    /// </summary>
    internal static bool IsCoveredByRouteReadback(ParsedCommand command, TaxiRoute route, IReadOnlyCollection<HoldShortPoint> unclearedBars)
    {
        if (CoverableRunways(command) is not { Count: > 0 } runways)
        {
            return false;
        }

        int stop = FirstStopSegment(route, unclearedBars);
        return runways.All(runway =>
            (BarsOf(route, runway) is { Count: > 0 } bars) && bars.All(hs => IsReadCleared(hs, unclearedBars) && (BarSegment(route, hs) <= stop))
        );
    }

    /// <summary>
    /// The runways a coverable command names (<see cref="RunwaysNamedBy"/>); null for any other command and for a <c>CROSS</c>
    /// naming a taxiway, whose release ("continue taxi") no route readback reads, so it always keeps its own clause.
    /// </summary>
    internal static List<string>? CoverableRunways(ParsedCommand command) =>
        ((command is CrossRunwayCommand cross) && !cross.RunwayIds.All(CommandParser.IsRunwayArg)) ? null : RunwaysNamedBy(command);

    /// <summary>
    /// The runways a <c>CROSS</c> (expedited or not) or <c>RES</c> names (<see cref="RunwaysNamed"/>); null for any other
    /// command.
    /// </summary>
    internal static List<string>? RunwaysNamedBy(ParsedCommand command) =>
        command switch
        {
            CrossRunwayCommand cross => RunwaysNamed(cross.RunwayIds, cross.HoldShorts),
            ResumeCommand resume => RunwaysNamed(resume.CrossRunways, resume.HoldShorts),
            _ => null,
        };

    /// <summary>The runways an expedited <c>CROSS</c> names, which a covering readback reads "without delay"; empty for any other command.</summary>
    internal static List<string> ExpeditedRunways(ParsedCommand command) =>
        command is CrossRunwayCommand { Expedite: true } cross ? [.. cross.RunwayIds.Where(CommandParser.IsRunwayArg)] : [];

    /// <summary>The hold shorts on <paramref name="route"/> for <paramref name="runway"/>, either end.</summary>
    internal static List<HoldShortPoint> BarsOf(TaxiRoute route, string runway) =>
        [.. route.HoldShortPoints.Where(hs => HoldShortAnnotator.TargetMatches(hs.TargetName, runway))];

    /// <summary>Whether a route readback reads <paramref name="bar"/> as cleared: cleared, and not one of <paramref name="unclearedBars"/>.</summary>
    private static bool IsReadCleared(HoldShortPoint bar, IReadOnlyCollection<HoldShortPoint> unclearedBars) =>
        bar.IsCleared && !unclearedBars.Any(hs => ReferenceEquals(hs, bar));

    /// <summary>
    /// The index of the segment ending at the first hold short the TAXI readback stops at
    /// (<see cref="PhraseologyVerbalizer.RenderRouteToFirstStop"/>): an uncleared named one, or one of
    /// <paramref name="unclearedBars"/>, other than the destination runway's own bar; the segment count when none. -1 when the
    /// readback stops at the bar the route starts on (<see cref="PhraseologyVerbalizer.HeldStartBar"/>).
    /// </summary>
    private static int FirstStopSegment(TaxiRoute route, IReadOnlyCollection<HoldShortPoint> unclearedBars)
    {
        if (PhraseologyVerbalizer.HeldStartBar(route, 0, hs => IsReadCleared(hs, unclearedBars)) is not null)
        {
            return -1;
        }

        for (int i = 0; i < route.Segments.Count; i++)
        {
            int node = route.Segments[i].ToNodeId;
            if (
                route.HoldShortPoints.Any(hs =>
                    (hs.NodeId == node)
                    && !IsReadCleared(hs, unclearedBars)
                    && (hs.TargetName is { Length: > 0 })
                    && (hs.Reason != HoldShortReason.DestinationRunway)
                )
            )
            {
                return i;
            }
        }

        return route.Segments.Count;
    }

    /// <summary>
    /// Where the readback walk reaches <paramref name="bar"/>: -1 at the start node, else the index of the first segment
    /// ending at it; <see cref="int.MaxValue"/> when the route never reaches it.
    /// </summary>
    internal static int BarSegment(TaxiRoute route, HoldShortPoint bar)
    {
        if ((route.Segments.Count > 0) && (route.Segments[0].FromNodeId == bar.NodeId))
        {
            return -1;
        }

        int index = route.Segments.FindIndex(s => s.ToNodeId == bar.NodeId);
        return index < 0 ? int.MaxValue : index;
    }

    /// <summary>
    /// The TAXI pilot readback read off the route as cleared and auto-crossed (<see cref="PhraseologyVerbalizer.RenderTaxiRouteReadback"/>):
    /// it stops at the first hold short that stops the aircraft and reads the crossings before it. Null, so the readback
    /// comes from the command, when the route is not read back (<see cref="RouteReadbackInputs"/>).
    /// </summary>
    private static HandlerReadback? RouteReadback(TaxiRouteReadbackSource source, RouteReadbackCrossings rebuild) =>
        RouteReadbackInputs(source, rebuild) is { } inputs ? RenderRouteReadback(source, inputs) : null;

    /// <summary>
    /// The TAXI route readback of <paramref name="source"/> read with <paramref name="inputs"/>
    /// (<see cref="RouteReadbackInputs"/>): the route, then the issued taxiways past its end unless it ends short, opened with
    /// the back-taxi it approves.
    /// </summary>
    private static HandlerReadback RenderRouteReadback(TaxiRouteReadbackSource source, PhraseologyVerbalizer.TaxiRouteReadbackInputs inputs)
    {
        IReadOnlyList<string> beyondRoute = source.EndsShort ? [] : IssuedTaxiwaysBeyondRoute(source.Route, source.Layout, source.AsCleared.Path);
        PilotSpeechText speech = PhraseologyVerbalizer.RenderTaxiRouteReadback(source.AsCleared, inputs, beyondRoute);
        return new HandlerReadback(CanonicalCommandType.Taxi, WithBackTaxi(speech, inputs.BackTaxiRunway));
    }

    /// <summary>
    /// What a TAXI route readback reads off <paramref name="source"/>'s route. The taxiways said are the ones the clearance
    /// named and the route's implied lanes, as in the controller's message, which keeps the full route. Null, so the readback
    /// comes from the command, for a route with no segments and a drawn route of node references alone, which is not voiced.
    /// </summary>
    private static PhraseologyVerbalizer.TaxiRouteReadbackInputs? RouteReadbackInputs(TaxiRouteReadbackSource source, RouteReadbackCrossings rebuild)
    {
        TaxiRoute route = source.Route;
        AirportGroundLayout layout = source.Layout;
        TaxiCommand asCleared = source.AsCleared;
        if ((route.Segments.Count == 0) || (asCleared.Path.All(t => t.StartsWith('#')) && !HasDestination(asCleared)))
        {
            return null;
        }

        List<string> named =
            route.ClearanceTaxiways
            ?? throw new InvalidOperationException(
                $"TAXI route readback for '{string.Join(" ", asCleared.Path)}' before the route's clearance taxiways were set"
            );
        List<string> namedRunways =
        [
            .. asCleared.Path.Where(CommandParser.IsRunwayArg),
            .. asCleared.CrossRunways ?? [],
            .. asCleared.HoldShorts.Select(h => h.Target).Where(CommandParser.IsRunwayArg),
            .. asCleared.DestinationRunway is { } rwy ? [rwy] : Array.Empty<string>(),
            .. rebuild.NamedRunways,
        ];
        return new PhraseologyVerbalizer.TaxiRouteReadbackInputs(
            route,
            0,
            NamedOrImplied(route, named),
            BuildTurnHintMap(asCleared),
            namedRunways,
            rebuild.ExpeditedRunways,
            rebuild.UnclearedBars,
            new PhraseologyVerbalizer.RunwayEndChooser(source.Aircraft, layout, source.ActiveRunways)
        )
        {
            SilentBars = ReadbackSilentBars(source, rebuild),
            StandingRunway = source.StandingRunway,
            BackTaxiRunway = BackTaxiRunway(asCleared, route, source),
        };
    }

    /// <summary>
    /// The bars the readback passes in silence: <see cref="SilentBarsOf"/>, and the bar an aircraft still leaving a runway leaves
    /// it by (<see cref="TaxiRouteReadbackSource.CarriedLeavingBar"/>), which nobody said it may cross, unless the clearance's
    /// <c>CROSS</c> or a command <paramref name="rebuild"/> covers names that runway.
    /// </summary>
    private static List<HoldShortPoint> ReadbackSilentBars(TaxiRouteReadbackSource source, RouteReadbackCrossings rebuild)
    {
        List<HoldShortPoint> silent = SilentBarsOf(source.LeftRunwayBar, source.Route, source.Aircraft);
        IEnumerable<string> cleared = [.. source.AsCleared.CrossRunways ?? [], .. rebuild.NamedRunways];
        if ((source.CarriedLeavingBar is { } bar) && !cleared.Any(runway => HoldShortAnnotator.TargetMatches(bar.TargetName, runway)))
        {
            silent.Add(bar);
        }

        return silent;
    }

    /// <summary>
    /// <paramref name="speech"/> opened with the back-taxi it approves on <paramref name="backTaxiRunway"/> ("back-taxi on runway
    /// 28R, …"; the route readback already leaves out its leading leg on that runway,
    /// <see cref="PhraseologyVerbalizer.TaxiRouteReadbackInputs.BackTaxiRunway"/>); unchanged when it approves none.
    /// </summary>
    private static PilotSpeechText WithBackTaxi(PilotSpeechText speech, string? backTaxiRunway) =>
        backTaxiRunway is null
            ? speech
            : speech with
            {
                Terminal = $"back-taxi on runway {RunwayIdentifier.ToDisplayDesignator(backTaxiRunway)}, {speech.Terminal}",
                Tts = $"back-taxi on runway {PhraseologyVerbalizer.SpellRunway(backTaxiRunway)}, {speech.Tts}",
            };

    /// <summary>
    /// The runway a TAXI approves a back-taxi on: the one the clearance names first, when the aircraft stands on it and the route
    /// turns the aircraft about there (<see cref="TaxiRoute.TurnAboutShape"/>). Null otherwise.
    /// </summary>
    private static string? BackTaxiRunway(TaxiCommand asCleared, TaxiRoute route, TaxiRouteReadbackSource source)
    {
        if ((asCleared.Path is not [{ } first, ..]) || !CommandParser.IsRunwayArg(first))
        {
            return null;
        }

        // Mid-edge the turn about opens with a free-space leg (TurnAboutShape); at a centreline node the route's first segment
        // reverses along the runway (ReversingRunwayEdge, the query's own test).
        GroundEdge? reversed =
            (route.TurnAboutShape != TaxiTurnAboutShape.None)
                ? source.Layout.FindOccupiedRunwayCenterlineEdge(source.Aircraft.Position, first)
                : ReversingRunwayEdge(source.Aircraft, route);
        return ((reversed is not null) && reversed.MatchesRunway(first)) ? first : null;
    }

    /// <summary>A taxiway the clearance named (<paramref name="named"/>) or one of the route's implied lanes: the ones a readback says.</summary>
    private static Func<string, bool> NamedOrImplied(TaxiRoute route, List<string> named) =>
        t => named.Contains(t, StringComparer.OrdinalIgnoreCase) || route.ImpliedLanes.Contains(t, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What a <c>CROSS</c> or <c>RES</c> said, for its continuation readback (<see cref="RouteContinuationReadback"/>): its command
    /// type, the runway designators it named (its crossings and runway hold shorts, which pick the end a runway is read as),
    /// whether it was expedited, and the room's active runways, which pick the end of a runway it did not name.
    /// </summary>
    internal sealed record ContinuationClearance(
        CanonicalCommandType Command,
        IReadOnlyCollection<string> NamedRunways,
        bool Expedite,
        ActiveRunways ActiveRunways
    );

    /// <summary>
    /// The pilot readback of a <c>CROSS</c> or <c>RES</c> that releases <paramref name="released"/> on <paramref name="route"/>,
    /// the aircraft's taxi route in progress, when the route goes on past the bar: the crossing and the queued route up to
    /// the next hold short that stops the aircraft (<see cref="PhraseologyVerbalizer.RenderRouteContinuationReadback"/>). The
    /// walk starts at the first segment from the current one that leaves the bar. Null, so the readback comes from the
    /// command, when the case is not covered (<see cref="ContinuationStart"/>). The taxiways said are the ones the TAXI clearance
    /// named (<see cref="TaxiRoute.ClearanceTaxiways"/>) and the route's implied lanes, then, when nothing stops the aircraft on
    /// the route, the issued taxiways past its end (<see cref="ClearanceTaxiwaysBeyondRoute"/>); a route that does not know its
    /// clearance's taxiways reads every leg and no tail.
    /// </summary>
    internal static HandlerReadback? RouteContinuationReadback(
        AircraftState aircraft,
        TaxiRoute? route,
        HoldShortPoint released,
        ContinuationClearance clearance,
        AirportGroundLayout? layout
    )
    {
        if ((route is null) || (ContinuationStart(aircraft, route, released) is not { } start))
        {
            return null;
        }

        Func<string, bool> named = route.ClearanceTaxiways is { } cleared ? NamedOrImplied(route, cleared) : static _ => true;
        var inputs = new PhraseologyVerbalizer.TaxiRouteReadbackInputs(
            route,
            start,
            named,
            null,
            clearance.NamedRunways,
            [],
            [],
            new PhraseologyVerbalizer.RunwayEndChooser(aircraft, layout, clearance.ActiveRunways)
        );
        return new HandlerReadback(
            clearance.Command,
            PhraseologyVerbalizer.RenderRouteContinuationReadback(inputs, released, clearance.Expedite, ClearanceTaxiwaysBeyondRoute(route, layout))
        );
    }

    /// <summary>
    /// The segment of <paramref name="route"/> the continuation readback walks from: the first from the current one that leaves
    /// <paramref name="released"/>. Null when the case is not covered: the route is complete (a synthetic crossing route
    /// follows) or ends at the bar, the aircraft is following or a follow is armed behind the hold, or, rolling, an uncleared
    /// hold short ahead comes before the released bar, which stops the aircraft first.
    /// </summary>
    private static int? ContinuationStart(AircraftState aircraft, TaxiRoute route, HoldShortPoint released)
    {
        PhaseList? phases = aircraft.Phases;
        if (route.IsComplete || IsFollowing(phases))
        {
            return null;
        }

        if ((phases?.CurrentPhase is not HoldingShortPhase) && StopsBefore(route, route.NextUnclearedHoldShortAhead(), released))
        {
            return null;
        }

        return SegmentLeaving(route, released);
    }

    /// <summary>Whether the aircraft is following, or has a follow armed behind its hold.</summary>
    private static bool IsFollowing(PhaseList? phases) =>
        (phases?.CurrentPhase is FollowingPhase) || ((phases is not null) && (ArmedFollowBehindHold(phases) is not null));

    /// <summary>The first segment of <paramref name="route"/> from the current one that leaves <paramref name="released"/>; null when none.</summary>
    private static int? SegmentLeaving(TaxiRoute route, HoldShortPoint released)
    {
        for (int i = Math.Max(0, route.CurrentSegmentIndex); i < route.Segments.Count; i++)
        {
            if (route.Segments[i].FromNodeId == released.NodeId)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="next"/>, an uncleared hold short ahead, is reached before <paramref name="released"/>; never when
    /// the current segment leaves the released bar.
    /// </summary>
    private static bool StopsBefore(TaxiRoute route, HoldShortPoint? next, HoldShortPoint released) =>
        (next is not null)
        && !ReferenceEquals(next, released)
        && !IsAtCurrentSegmentStart(route, released)
        && (route.SegmentIndexAhead(next.NodeId) < route.SegmentIndexAhead(released.NodeId));

    /// <summary>
    /// The clearance's taxiways after the last one the route drives (<see cref="TaxiRoute.ClearanceTaxiways"/>), by the same rule
    /// as the TAXI readback's tail (<see cref="IssuedTaxiwaysBeyondRoute"/>); none when the route does not know its clearance's
    /// taxiways, ends short of the clearance (its last hold short is <see cref="HoldShortReason.RouteIncomplete"/>), or there
    /// is no ground layout to tell a taxiway from another token.
    /// </summary>
    private static List<string> ClearanceTaxiwaysBeyondRoute(TaxiRoute route, AirportGroundLayout? layout) =>
        (route.ClearanceTaxiways is not { } cleared)
        || (layout is null)
        || (route.HoldShortPoints.LastOrDefault()?.Reason == HoldShortReason.RouteIncomplete)
            ? []
            : IssuedTaxiwaysBeyondRoute(route, layout, cleared);

    /// <summary>
    /// The taxiways <paramref name="path"/> names (<see cref="ClearanceTaxiwayNames"/>), runways left out, each once, in clearance
    /// order.
    /// </summary>
    private static List<string> ClearanceTaxiwaysInOrder(IReadOnlyList<string> path)
    {
        HashSet<string> named = ClearanceTaxiwayNames(path, null);
        return [.. path.Where(t => named.Contains(t) && !CommandParser.IsRunwayArg(t)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Records on <paramref name="route"/>, the route the aircraft will drive, the taxiways <paramref name="asCleared"/> named
    /// (<see cref="TaxiRoute.ClearanceTaxiways"/>); a TAXIAUTO names none of its own, so its route leaves them unknown.
    /// </summary>
    private static void SetClearanceTaxiways(TaxiRoute route, TaxiCommand asCleared, bool isTaxiAuto)
    {
        if (!isTaxiAuto)
        {
            route.ClearanceTaxiways = ClearanceTaxiwaysInOrder(asCleared.Path);
        }
    }

    /// <summary>
    /// The runway designators a <c>CROSS</c> or <c>RES</c> names: its runway crossings and its runway hold shorts; a taxiway it
    /// releases or holds short of is no runway.
    /// </summary>
    internal static List<string> RunwaysNamed(IReadOnlyList<string> crossRunways, IReadOnlyList<HoldShortTarget> holdShorts) =>
        [.. crossRunways.Where(CommandParser.IsRunwayArg), .. holdShorts.Select(h => h.Target).Where(CommandParser.IsRunwayArg)];

    /// <summary>
    /// The first hold short ahead on <paramref name="route"/>, in route order, that <paramref name="matches"/> picks; null when
    /// none.
    /// </summary>
    private static HoldShortPoint? FirstHoldShortAhead(TaxiRoute route, Func<HoldShortPoint, bool> matches) =>
        route
            .HoldShortPoints.Where(matches)
            .Select(hs => (Bar: hs, Index: route.SegmentIndexAhead(hs.NodeId)))
            .Where(static b => (b.Index >= 0) && (b.Index < int.MaxValue))
            .OrderBy(static b => b.Index)
            .Select(static b => b.Bar)
            .FirstOrDefault();

    /// <summary>
    /// Gives the aircraft the empty phase list a taxi clearance starts on, with <paramref name="departureRunway"/> assigned when the
    /// route names or ends at one (<see cref="ApplyDepartureRunway"/>): nothing of the list it replaces carries over.
    /// </summary>
    private static PhaseList InstallFreshTaxiPhaseList(
        AircraftState aircraft,
        RunwayInfo? departureRunway,
        DepartureRunwayAssignment prior,
        DepartureRunwayClearance clearance
    )
    {
        aircraft.Phases = new PhaseList();
        if (departureRunway is not null)
        {
            ApplyDepartureRunway(aircraft, departureRunway, prior, clearance);
        }

        return aircraft.Phases;
    }

    /// <summary>
    /// Pre-clears the route's runway crossings the TAXI's <c>CROSS</c> keywords name, warning about any that crosses nothing. The
    /// install runs it on every route; a caller judging a resolved route before installing it
    /// (<see cref="ResolveTaxiRoute"/>, which does not) runs it to read the route as the install would.
    /// </summary>
    internal static void ApplyCrossKeywords(TaxiRoute route, TaxiCommand taxi)
    {
        if (taxi.CrossRunways is { Count: > 0 })
        {
            var matchedCrossRunways = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HoldShortPoint hs in route.HoldShortPoints)
            {
                if (hs.Reason == HoldShortReason.RunwayCrossing && hs.TargetName is not null)
                {
                    var hsRwyId = RunwayIdentifier.Parse(hs.TargetName);
                    foreach (string crossRwy in taxi.CrossRunways)
                    {
                        if (hsRwyId.Contains(crossRwy))
                        {
                            hs.IsCleared = true;
                            // Explicit user CROSS keyword owns the clearance — clear any
                            // AutoCross attribution so a future AutoCross-OFF toggle does
                            // not revert this user-issued crossing authorization.
                            hs.ClearedByAutoCross = false;
                            matchedCrossRunways.Add(crossRwy);
                            break;
                        }
                    }
                }
            }

            // A CROSS runway that pre-cleared nothing was silently inert; tell the controller.
            foreach (string crossRwy in taxi.CrossRunways)
            {
                if (!matchedCrossRunways.Contains(crossRwy))
                {
                    route.Warnings.Add($"CROSS {crossRwy} not applied — the route crosses no runway {crossRwy}");
                }
            }
        }
    }

    /// <summary>
    /// Prefix a bare crossing's clear-of-runway advisory with how its near bar stands once the implicit cross, auto-cross and
    /// the CROSS keywords have cleared what they clear: <c>holding short of {rwy} at {twy} — </c> while that crossing's hold
    /// short stands, <c>crossing {rwy} at {twy} — </c> once it is cleared (7110.65 3-7-2.c, AIM 4-3-18.a.5). No prefix when the
    /// crossing carries no plain runway-crossing hold short: the controller's own <c>HS</c> of it, which the summary reads back.
    /// </summary>
    private static void PrefixClearOfRunwayAdvisory(TaxiRoute route)
    {
        if (route.ClearOfRunwayEnd is not { } end)
        {
            return;
        }

        int at = route.Warnings.IndexOf(end.Advisory);
        var crossed = RunwayIdentifier.Parse(end.Runway);
        HoldShortPoint? nearBar = route.HoldShortPoints.FirstOrDefault(hs =>
            (hs.Reason == HoldShortReason.RunwayCrossing) && (hs.TargetName is { } target) && RunwayIdentifier.Parse(target).Overlaps(crossed)
        );
        if ((at < 0) || (nearBar is null))
        {
            return;
        }

        string how = nearBar.IsCleared ? "crossing" : "holding short of";
        route.Warnings[at] = $"{how} {end.Runway} at {end.NearTaxiway} — {end.Advisory}";
    }

    /// <summary>What a TAXI clearance resolves from, beyond the working command and the start node.</summary>
    private sealed record TaxiResolveInputs
    {
        /// <summary>The aircraft cleared.</summary>
        public required AircraftState Aircraft { get; init; }

        /// <summary>The airport it is on.</summary>
        public required AirportGroundLayout Layout { get; init; }

        /// <summary>The clearance as the controller worded it.</summary>
        public required TaxiCommand AsCleared { get; init; }

        /// <summary>Hold-short taxiways still to fold into the path when the as-cleared route cannot honor them.</summary>
        public required List<HoldShortTarget> FoldTargets { get; init; }

        /// <summary>The dispatch-level switches.</summary>
        public required TaxiCoreOptions Options { get; init; }

        /// <summary>The aircraft and the other aircraft on the ground, as the TAXI saw them when it was given.</summary>
        public required TaxiStartTraffic Traffic { get; init; }

        /// <summary>The aircraft's performance category.</summary>
        public required AircraftCategory Category { get; init; }

        /// <summary>Its wake-turbulence class.</summary>
        public required WakeTurbulenceData.WakeClass WakeClass { get; init; }

        /// <summary>Its fuselage length, feet.</summary>
        public required double AircraftLengthFt { get; init; }

        /// <summary>The level a failed resolution logs at: Debug for a second attempt whose failure the first one reports.</summary>
        public required LogLevel FailureLogLevel { get; init; }

        /// <summary>
        /// The level the lines describing the route's shape log at: Information for a real clearance, Debug for a preview, which a
        /// deferred GIVEWAY runs on every sub-tick.
        /// </summary>
        public required LogLevel RouteLogLevel { get; init; }

        /// <summary>
        /// The level a reversal in the resolved route, which the resolver should never produce, logs at: Warning for a real clearance,
        /// Debug for a preview.
        /// </summary>
        public required LogLevel ReversalLogLevel { get; init; }
    }

    /// <summary>A TAXI clearance resolved from one start node: the route with its approach leg, or the refusal.</summary>
    private sealed record TaxiResolution
    {
        /// <summary>The route, or null when refused.</summary>
        public required TaxiRoute? Route { get; init; }

        /// <summary>The working command the route resolved from.</summary>
        public required TaxiCommand Command { get; init; }

        /// <summary>The as-applied command when a cleared taxiway was dropped, else null.</summary>
        public required TaxiCommand? EffectiveCommand { get; init; }

        /// <summary>The taxiway the aircraft occupies, counted as named.</summary>
        public required string? OccupiedTaxiway { get; init; }

        /// <summary>The route ends short of its destination (held short of a missing taxiway).</summary>
        public required bool EndsShort { get; init; }

        /// <summary>The refusal, or null when a route resolved.</summary>
        public required CommandResult? Refusal { get; init; }

        /// <summary>
        /// The pathfinding failure behind a refusal: one the recoveries may not rewrite (<see cref="PathfindingFailure.RefusesPair"/>),
        /// or the one the route resolution ended on when no recovery found a route. Null for a route, and for a refusal no
        /// pathfinding failure underlies.
        /// </summary>
        public PathfindingFailure? Failure { get; init; }

        /// <summary>
        /// The readback when the route is the roll onto a ramp destination the taxi started on (<see cref="RampZeroSegmentRoll"/>):
        /// <c>Taxi to spot 2</c>. Null for every other route.
        /// </summary>
        public string? RollReadback { get; init; }

        public static TaxiResolution Refused(TaxiCommand command, CommandResult refusal) =>
            new()
            {
                Route = null,
                Command = command,
                EffectiveCommand = null,
                OccupiedTaxiway = null,
                EndsShort = false,
                Refusal = refusal,
            };
    }

    /// <summary>
    /// Resolves the clearance from <paramref name="startNode"/>, route-aware when the aircraft stands mid-way along a straight taxi edge
    /// (<see cref="AirportGroundLayout.FindMidEdgeTaxiStart"/>) and the start is one of that edge's endpoints: the endpoint ahead, or the nearer one
    /// when the heading crosses the edge. When the route from there drives back over the edge the aircraft is on (<see cref="DrivesOccupiedEdge"/>),
    /// or no route resolves from there, the clearance is re-planned from the edge's other endpoint, and that route wins when it resolves and does not
    /// drive the edge: the aircraft turns about on the taxiway. When its heading is less than <see cref="GroundNavigator.ReversalEntryThresholdDeg"/>
    /// off the bearing to the edge's other endpoint, the turn toward that endpoint is a corner, not a reversal, and any type takes that route on any
    /// clearance. At a reversal, a type whose gear does not fit a turn about where it stands (<see cref="TurnAboutFit"/>: on a runway centreline,
    /// within the runway's half-width; elsewhere, on a taxiway of its design group) does not
    /// turn about on a controller's clearance: where that route would win it refuses for want of room to turn around, whether the endpoint ahead
    /// resolved a route or none. An aircraft holding after a pushback, or still under tow, is never refused that way: it turns about on the ramp it
    /// was pushed over (<see cref="TurnAboutVerdictFor"/>). A clearance no controller issued (<see cref="TaxiCoreOptions.ControllerIssued"/>) is
    /// never refused that way: the type keeps the route from the endpoint ahead, and turns about only when that resolved none. Otherwise the endpoint
    /// ahead wins, with its route or its refusal. A route kept from the endpoint ahead whose first segment drives straight back over the edge turns
    /// the aircraft about where it stands: a type that does not fit refuses it on a controller's clearance, and every other route reports it
    /// (<see cref="TaxiTurnAboutShape.InPlace"/>). A route from the other endpoint that wins always reports its turn about toward that endpoint
    /// (<see cref="TaxiTurnAboutShape.FromFarEnd"/>), whether or not it opens with the free-space leg back to it. Both carry that endpoint as the
    /// target (<see cref="TaxiRoute.TurnAboutTargetNodeId"/>). The attempts log their failures at Debug and a refusal is logged once.
    /// </summary>
    private static TaxiResolution ResolveTaxiRouteFromStart(TaxiResolveInputs inputs, TaxiCommand taxi, GroundNode startNode)
    {
        if (MidEdgeEndingAt(inputs, startNode) is not { } occupied)
        {
            TaxiResolution plain = ResolveTaxiRouteFrom(inputs, taxi, startNode);
            return AtNodeBackTaxiQuery(inputs, taxi, plain.Route) ?? plain;
        }

        TaxiResolution resolved = ResolveFromEitherEnd(inputs with { FailureLogLevel = LogLevel.Debug }, taxi, startNode, occupied);
        if (resolved.Refusal is { } refusal)
        {
            if (Log.IsEnabled(inputs.FailureLogLevel))
            {
                Log.TryTaxiRefused2(inputs.FailureLogLevel, inputs.Aircraft.Callsign, refusal.Message ?? "(null)");
            }
        }

        return resolved;
    }

    /// <summary>
    /// The route-aware start of <see cref="ResolveTaxiRouteFromStart"/> for an aircraft mid-way along
    /// <paramref name="occupied"/>, one of whose ends is <paramref name="startNode"/>.
    /// </summary>
    private static TaxiResolution ResolveFromEitherEnd(TaxiResolveInputs inputs, TaxiCommand taxi, GroundNode startNode, GroundEdge occupied)
    {
        TaxiResolution fromStart = ResolveTaxiRouteFrom(inputs, taxi, startNode);
        if ((fromStart.Route is not null) && !DrivesOccupiedEdge(fromStart.Route, occupied))
        {
            return fromStart;
        }

        GroundNode otherEnd = occupied.OtherNode(startNode);
        (TurnAboutVerdict verdict, string verdictReason) = TurnAboutVerdictFor(inputs, otherEnd);
        if ((verdict == TurnAboutVerdict.KeepRouteAhead) && (fromStart.Route is not null))
        {
            return KeepRouteAhead(inputs, taxi, fromStart, occupied, otherEnd);
        }

        TaxiResolution fromOtherEnd = ResolveTaxiRouteFrom(inputs, taxi, otherEnd);
        TaxiRoute? turned = RouteAvoiding(fromOtherEnd, occupied);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiOnEdgeTheRouteFrom(
                inputs.Aircraft.Callsign,
                occupied.TaxiwayName,
                occupied.Nodes[0].Id,
                occupied.Nodes[1].Id,
                startNode.Id,
                fromStart.Route is null,
                otherEnd.Id,
                turned is not null,
                verdict.ToString(),
                verdictReason
            );
        }
        if (turned is null)
        {
            return KeepRouteAhead(inputs, taxi, fromStart, occupied, otherEnd);
        }

        // The back-taxi query comes before any fit verdict: a bare TAXI is queried whether or not the type has room to turn.
        if (BackTaxiQuery(inputs, taxi, occupied, turned) is { } query)
        {
            return query;
        }

        if (verdict == TurnAboutVerdict.Refuse)
        {
            return NoRoomToTurnAroundOn(inputs, taxi, occupied);
        }

        ReportTurnAbout(inputs.Aircraft, turned, occupied, otherEnd, TaxiTurnAboutShape.FromFarEnd);
        return fromOtherEnd;
    }

    /// <summary>
    /// On a runway centreline edge, a route that reverses along it from where the aircraft stands is a back-taxi: the clearance
    /// approves it by naming the runway the aircraft stands on first ("TAXI 28R L"); otherwise the pilot queries it ("confirm
    /// back-taxi on runway 28R to L?", or with no taxiway to name "confirm back-taxi on runway 28R?") and nothing changes. Null
    /// when the edge is not a runway centreline or the clearance names the runway.
    /// </summary>
    private static TaxiResolution? BackTaxiQuery(TaxiResolveInputs inputs, TaxiCommand taxi, GroundEdge runwayEdge, TaxiRoute route)
    {
        // A clearance no controller issued (TAXIAUTO, a scenario's TAXI) cannot name the runway first: it keeps its turn-about rules.
        if (!inputs.Options.ControllerIssued || !runwayEdge.IsRunwayCenterline || ((taxi.Path.Count > 0) && runwayEdge.MatchesRunway(taxi.Path[0])))
        {
            return null;
        }

        string runway = StandingRunwayEnd(inputs, runwayEdge);
        string? turnOff = BackTaxiTurnOff(taxi, route);
        if (turnOff is null)
        {
            Log.TryTaxiBackTaxiOnNamesNo(inputs.Aircraft.Callsign, runway);
        }

        PilotSpeechText query = PilotResponder.BuildConfirmBackTaxi(inputs.Aircraft, runway, turnOff);
        if (Log.IsEnabled(inputs.FailureLogLevel))
        {
            Log.TryTaxiTurnOffIsBehindOn(inputs.FailureLogLevel, inputs.Aircraft.Callsign, turnOff ?? "(none)", runway);
        }
        return TaxiResolution.Refused(taxi, new CommandResult(false, query.Terminal) { PilotUnable = query });
    }

    /// <summary>
    /// The taxiway a back-taxi turns off on: the clearance's first taxiway, else the route's first straight taxi edge's; never
    /// a runway's own name. Null when there is none.
    /// </summary>
    private static string? BackTaxiTurnOff(TaxiCommand taxi, TaxiRoute route) =>
        taxi.Path.FirstOrDefault(p => !p.StartsWith('#') && !CommandParser.IsRunwayArg(p))
        ?? route
            .Segments.FirstOrDefault(s => (s.Edge.Edge is GroundEdge { IsRunwayCenterline: false, IsRamp: false }) && (s.TaxiwayName.Length > 0))
            ?.TaxiwayName;

    /// <summary>
    /// At rest on a runway centreline node (within <see cref="AirportGroundLayout.AtNodeToleranceFt"/> of the route's first
    /// node), not on the rollout (<see cref="RunwayTaxiStart"/>): a route whose first segment runs along that runway's
    /// centreline at least <see cref="GroundNavigator.ReversalEntryThresholdDeg"/> off the aircraft's heading reverses along the
    /// runway, a back-taxi (<see cref="BackTaxiQuery"/>). Null otherwise.
    /// </summary>
    private static TaxiResolution? AtNodeBackTaxiQuery(TaxiResolveInputs inputs, TaxiCommand taxi, TaxiRoute? route) =>
        ((route is not null) && (ReversingRunwayEdge(inputs.Aircraft, route) is { } runwayEdge))
            ? BackTaxiQuery(inputs, taxi, runwayEdge, route)
            : null;

    /// <summary>
    /// The runway centreline edge <paramref name="route"/>'s first segment reverses along from where <paramref name="aircraft"/>
    /// stands, off the rollout (<see cref="RunwayTaxiStart"/>): the segment starts within
    /// <see cref="AirportGroundLayout.AtNodeToleranceFt"/> of the aircraft and runs at least
    /// <see cref="GroundNavigator.ReversalEntryThresholdDeg"/> off its heading. The one test of a back-taxi from a centreline
    /// node, for the query (<see cref="AtNodeBackTaxiQuery"/>) and the readback (<see cref="WithBackTaxi"/>). Null otherwise.
    /// </summary>
    private static GroundEdge? ReversingRunwayEdge(AircraftState aircraft, TaxiRoute route)
    {
        if (
            (route.Segments is not [{ Edge.Edge: GroundEdge { IsRunwayCenterline: true } runwayEdge } first, ..])
            || !RunwayTaxiStart.Of(aircraft).FromCenterline
        )
        {
            return null;
        }

        double fromNodeFt = GeoMath.DistanceNm(aircraft.Position, first.Edge.FromNode.Position) * GeoMath.FeetPerNm;
        double offHeadingDeg = GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, first.Edge.DepartureBearing);
        bool reverses = (fromNodeFt <= AirportGroundLayout.AtNodeToleranceFt) && (offHeadingDeg >= GroundNavigator.ReversalEntryThresholdDeg);
        return reverses ? runwayEdge : null;
    }

    /// <summary>
    /// The end of the runway <paramref name="occupied"/> is a centreline of that the aircraft faces: its assigned runway when that
    /// is this runway, else the end whose designator bearing is nearest the aircraft's heading — the ends of the layout's runway
    /// record, else those the edge's name carries (<see cref="EdgeRunwayEnds"/>).
    /// </summary>
    private static string StandingRunwayEnd(TaxiResolveInputs inputs, GroundEdge occupied)
    {
        AircraftState aircraft = inputs.Aircraft;
        if ((aircraft.Phases?.AssignedRunway?.Designator is { Length: > 0 } assigned) && occupied.MatchesRunway(assigned))
        {
            return assigned;
        }

        GroundRunway? runway = inputs.Layout.Runways.FirstOrDefault(r => occupied.MatchesRunway(r.Id.End1) || occupied.MatchesRunway(r.Id.End2));
        (string end1, string end2) = (runway is null) ? EdgeRunwayEnds(occupied) : (runway.Id.End1, runway.Id.End2);
        double OffHeadingDeg(string end) => GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, DesignatorBearingDeg(end));
        return (OffHeadingDeg(end1) <= OffHeadingDeg(end2)) ? end1 : end2;
    }

    /// <summary>
    /// The two runway ends a centreline edge's name carries ("RWY10L/28R" → 10L, 28R); the one end twice when it names one.
    /// </summary>
    private static (string End1, string End2) EdgeRunwayEnds(GroundEdge edge)
    {
        string[] ends = edge
            .TaxiwayName.Replace("RWY", "", StringComparison.OrdinalIgnoreCase)
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (ends.Length >= 2) ? (ends[0], ends[1]) : (ends.FirstOrDefault() ?? edge.TaxiwayName, ends.FirstOrDefault() ?? edge.TaxiwayName);
    }

    /// <summary>
    /// The bearing (deg) a runway designator names (<see cref="RunwayIdentifier.DesignatorHeadingDeg"/>): "28R" → 280. One with no
    /// runway number is logged and taken as 0°.
    /// </summary>
    private static double DesignatorBearingDeg(string designator)
    {
        if (RunwayIdentifier.DesignatorHeadingDeg(designator) is { } headingDeg)
        {
            return headingDeg;
        }

        Log.TryTaxiRunwayDesignatorCarriesNoRunway(designator);
        return 0.0;
    }

    /// <summary>What a turn about on the taxiway the aircraft stands mid-way along is open to, by aircraft and clearance.</summary>
    private enum TurnAboutVerdict
    {
        /// <summary>
        /// The aircraft turns about wherever the route needs it to: a type that fits, any type holding after a pushback or
        /// still under tow, or any type when the turn toward the edge's other endpoint is a corner short of
        /// <see cref="GroundNavigator.ReversalEntryThresholdDeg"/>.
        /// </summary>
        TurnAbout,

        /// <summary>
        /// A type whose gear does not fit a turn about, at a reversal, on a clearance no controller issued: it keeps the route
        /// from the endpoint ahead when one resolved, and turns about only when none did.
        /// </summary>
        KeepRouteAhead,

        /// <summary>
        /// A type whose gear does not fit a turn about, at a reversal, on a controller's clearance: it refuses any turn about,
        /// for want of room.
        /// </summary>
        Refuse,
    }

    /// <summary>
    /// The <see cref="TurnAboutVerdict"/> for the aircraft and clearance of <paramref name="inputs"/>, with the reason the
    /// Debug log carries. An aircraft holding after a pushback (<see cref="HoldingAfterPushbackPhase"/>) that has not taxied
    /// since, or still under tow (<see cref="PushbackPhase"/>), turns about on any clearance: a tug kept it on pavement the
    /// whole way, so the ramp it was pushed over is pavement to turn on. When the aircraft's
    /// heading is less than <see cref="GroundNavigator.ReversalEntryThresholdDeg"/> off the bearing to
    /// <paramref name="otherEnd"/>, turning toward it is a corner the navigator flies, not a reversal, so every type turns
    /// on every clearance. At a reversal the verdict goes by whether the type's gear fits a turn about where it stands
    /// (<see cref="TurnAboutFit"/>: on a runway centreline, within the runway's half-width; elsewhere, on a taxiway of its
    /// design group) and who issued the clearance.
    /// </summary>
    private static (TurnAboutVerdict Verdict, string Reason) TurnAboutVerdictFor(TaxiResolveInputs inputs, GroundNode otherEnd)
    {
        AircraftState aircraft = inputs.Aircraft;
        if (aircraft.Phases?.CurrentPhase is HoldingAfterPushbackPhase)
        {
            return (TurnAboutVerdict.TurnAbout, "held after a pushback");
        }

        if (aircraft.Phases?.CurrentPhase is PushbackPhase or TugReleasePhase)
        {
            return (TurnAboutVerdict.TurnAbout, "mid-tow");
        }

        double offOtherEndDeg = OffBearingDeg(aircraft, otherEnd);
        if (offOtherEndDeg < GroundNavigator.ReversalEntryThresholdDeg)
        {
            return (TurnAboutVerdict.TurnAbout, $"corner {offOtherEndDeg:F0}°");
        }

        if (
            TurnAboutFit
                .EvaluateAt(aircraft.AircraftType, inputs.Category, inputs.Layout, aircraft.Position, aircraft.Phases?.AssignedRunway?.Designator)
                .Fits
        )
        {
            return (TurnAboutVerdict.TurnAbout, $"reversal {offOtherEndDeg:F0}°, gear fits");
        }

        TurnAboutVerdict noFit = inputs.Options.ControllerIssued ? TurnAboutVerdict.Refuse : TurnAboutVerdict.KeepRouteAhead;
        return (noFit, $"reversal {offOtherEndDeg:F0}°, gear does not fit");
    }

    /// <summary>
    /// How far off the aircraft's nose, in degrees from 0 to 180, the bearing from it to <paramref name="node"/> lies: at
    /// <see cref="GroundNavigator.ReversalEntryThresholdDeg"/> or more, turning toward the node is a turn about.
    /// </summary>
    private static double OffBearingDeg(AircraftState aircraft, GroundNode node) =>
        GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, GeoMath.BearingTo(aircraft.Position, node.Position));

    /// <summary>The route <paramref name="resolution"/> resolved, when it does not drive <paramref name="occupied"/>; null otherwise.</summary>
    private static TaxiRoute? RouteAvoiding(TaxiResolution resolution, GroundEdge occupied) =>
        (resolution.Route is { } route) && !DrivesOccupiedEdge(route, occupied) ? route : null;

    /// <summary>
    /// The resolution from the endpoint ahead, kept: its refusal, or its route. When that route's first segment drives
    /// straight back over <paramref name="occupied"/> to <paramref name="otherEnd"/>, the aircraft turns about where it
    /// stands, so a type that does not fit on a controller's clearance refuses it (<see cref="TurnAboutVerdict.Refuse"/>) and any
    /// other route reports the turn about in place (<see cref="TaxiTurnAboutShape.InPlace"/>).
    /// </summary>
    private static TaxiResolution KeepRouteAhead(
        TaxiResolveInputs inputs,
        TaxiCommand taxi,
        TaxiResolution fromStart,
        GroundEdge occupied,
        GroundNode otherEnd
    )
    {
        if ((fromStart.Route is not { } ahead) || !TurnsAboutToward(ahead, occupied, otherEnd))
        {
            return fromStart;
        }

        if (BackTaxiQuery(inputs, taxi, occupied, ahead) is { } query)
        {
            return query;
        }

        if (TurnAboutVerdictFor(inputs, otherEnd).Verdict == TurnAboutVerdict.Refuse)
        {
            return NoRoomToTurnAroundOn(inputs, taxi, occupied);
        }

        ReportTurnAbout(inputs.Aircraft, ahead, occupied, otherEnd, TaxiTurnAboutShape.InPlace);
        return fromStart;
    }

    /// <summary>
    /// Marks <paramref name="route"/> as turning the aircraft about in <paramref name="shape"/> toward
    /// <paramref name="otherEnd"/>, the end of <paramref name="occupied"/> behind it (<see cref="TaxiRoute.TurnAboutShape"/>,
    /// <see cref="TaxiRoute.TurnAboutTargetNodeId"/>), and logs it at Debug.
    /// </summary>
    private static void ReportTurnAbout(AircraftState aircraft, TaxiRoute route, GroundEdge occupied, GroundNode otherEnd, TaxiTurnAboutShape shape)
    {
        route.TurnAboutShape = shape;
        route.TurnAboutTargetNodeId = otherEnd.Id;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiTurnsAboutOnTowardNode(
                aircraft.Callsign,
                shape,
                occupied.TaxiwayName,
                otherEnd.Id,
                route.Segments.Count > 0 ? $"segment {route.Segments[0].FromNodeId}->{route.Segments[0].ToNodeId}" : "no segment"
            );
        }
    }

    /// <summary>
    /// True when <paramref name="route"/>'s first segment turns the aircraft about toward <paramref name="otherEnd"/>, the
    /// end of <paramref name="occupied"/> behind it: the free-space leg back to that node (<see cref="TaxiApproachLeg"/>),
    /// or the occupied edge itself driven back to it from the node ahead.
    /// </summary>
    private static bool TurnsAboutToward(TaxiRoute route, GroundEdge occupied, GroundNode otherEnd) =>
        (route.Segments is [{ } first, ..])
        && (first.ToNodeId == otherEnd.Id)
        && (VirtualNode.IsVirtualEdge(first.Edge.Edge) || ReferenceEquals(first.Edge.Edge, occupied));

    /// <summary>
    /// The refusal of a type whose turn about does not fit on <paramref name="occupied"/>: on a runway centreline it names the
    /// runway end the aircraft stands on (<see cref="StandingRunwayEnd"/>), "no room to turn around on runway 28R", spoken
    /// "… on runway two eight right …"; on a taxiway it names the taxiway (<see cref="NoRoomToTurnAround"/>).
    /// </summary>
    private static TaxiResolution NoRoomToTurnAroundOn(TaxiResolveInputs inputs, TaxiCommand taxi, GroundEdge occupied)
    {
        if (!occupied.IsRunwayCenterline)
        {
            return NoRoomToTurnAround(inputs.Aircraft, taxi, occupied.TaxiwayName);
        }

        string runway = StandingRunwayEnd(inputs, occupied);
        string reason = NoRoomToTurnAroundReason($"runway {runway}");
        string spokenReason = NoRoomToTurnAroundReason($"runway {PhraseologyVerbalizer.SpellRunway(runway)}");
        var unable = new PilotSpeechText(
            PilotResponder.BuildUnable(inputs.Aircraft, reason).Terminal,
            PilotResponder.BuildUnable(inputs.Aircraft, spokenReason).Tts
        );
        return TaxiResolution.Refused(taxi, new CommandResult(false, reason) { PilotUnable = unable });
    }

    /// <summary>
    /// Whether an exit instruction for <paramref name="preference"/> replaces the stored taxi route. A route stored behind the
    /// rollout's exit (a TAXI on the rollout) is the plan for the exit it was given with: an instruction naming another turn-off
    /// replaces it, and the aircraft exits there and holds clear for a new TAXI. Held on the runway after a LAHSO stop, any exit
    /// instruction replaces a stored TAXI: the latest instruction wins.
    /// </summary>
    private static bool ExitReplacesStoredTaxiRoute(PhaseList phases, ExitPreference preference) =>
        (phases.TaxiRoute is not null)
        && (
            (phases.CurrentPhase is RunwayHoldingPhase)
            || !string.Equals(preference.Taxiway, phases.RequestedExit?.Taxiway, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>The refusal, terminal and spoken, of a type whose gear does not fit, asked to turn about on <paramref name="taxiway"/>.</summary>
    private static TaxiResolution NoRoomToTurnAround(AircraftState aircraft, TaxiCommand taxi, string taxiway) =>
        TaxiResolution.Refused(
            taxi,
            new CommandResult(false, NoRoomToTurnAroundReason(taxiway))
            {
                PilotUnable = PilotResponder.BuildUnableNoRoomToTurnAround(aircraft, taxiway),
            }
        );

    /// <summary>
    /// The refusal, terminal and spoken, of a clearance whose two named taxiways do not connect
    /// (<see cref="FailureKind.TaxiwaysDoNotConnect"/>), meet only where the route cannot reach ahead
    /// (<see cref="FailureKind.NoRouteAhead"/>), cross a runway by a turn the aircraft cannot make
    /// (<see cref="FailureKind.CannotMakeTurn"/>), or cross one onto a taxiway with no room to clear it
    /// (<see cref="FailureKind.NoRoomToClearRunway"/>), logged at the inputs' failure level naming the aircraft, the taxi and
    /// the refusal.
    /// </summary>
    private static TaxiResolution PairRefused(TaxiResolveInputs inputs, TaxiCommand taxi, PathfindingFailure unconnected)
    {
        if ((unconnected.UnconnectedFrom is not { } from) || (unconnected.UnconnectedTo is not { } to))
        {
            throw new InvalidOperationException($"a {unconnected.Kind} failure names no taxiway pair: '{unconnected.HumanMessage}'");
        }

        AircraftState aircraft = inputs.Aircraft;
        if (Log.IsEnabled(inputs.FailureLogLevel))
        {
            Log.TryTaxiTAXIRefused(inputs.FailureLogLevel, aircraft.Callsign, string.Join(" ", taxi.Path), unconnected.HumanMessage);
        }
        PilotSpeechText unable = unconnected.Kind switch
        {
            FailureKind.NoRouteAhead => PilotResponder.BuildUnableNoRouteAhead(aircraft, from, to, unconnected.IntersectionOnlyBehind),
            FailureKind.CannotMakeTurn => PilotResponder.BuildUnableCannotMakeTurn(aircraft, from, to),
            FailureKind.NoRoomToClearRunway => PilotResponder.BuildUnableNoRoomToClearRunway(
                aircraft,
                to,
                unconnected.UnclearedRunway
                    ?? throw new InvalidOperationException($"a {unconnected.Kind} failure names no runway: '{unconnected.HumanMessage}'")
            ),
            _ => PilotResponder.BuildUnableTaxiwaysDoNotConnect(aircraft, from, to),
        };
        return TaxiResolution.Refused(taxi, new CommandResult(false, unconnected.HumanMessage) { PilotUnable = unable }) with
        {
            Failure = unconnected,
        };
    }

    /// <summary>
    /// The refusal a type whose gear does not fit a turn about gives when the only route that avoids reversing over its
    /// taxiway needs it to turn about there.
    /// </summary>
    public static string NoRoomToTurnAroundReason(string taxiway) => $"Unable, no room to turn around on {taxiway}, request a route ahead";

    /// <summary>
    /// The straight taxi edge — else, off the rollout, the runway centreline edge — the aircraft stands mid-way along
    /// (<see cref="AirportGroundLayout.FindMidEdgeStart"/>, the judge the client's turn-about drawing shares) when
    /// <paramref name="startNode"/> is one of its ends, so the other end is worth planning from; null otherwise.
    /// </summary>
    private static GroundEdge? MidEdgeEndingAt(TaxiResolveInputs inputs, GroundNode startNode) =>
        (inputs.Layout.FindMidEdgeStart(inputs.Aircraft.Position, RunwayTaxiStart.Of(inputs.Aircraft)) is { } occupied)
        && ((occupied.Nodes[0] == startNode) || (occupied.Nodes[1] == startNode))
            ? occupied
            : null;

    /// <summary>Whether the aircraft stands on its runway holding (<see cref="RunwayHoldingPhase"/>, <see cref="HoldingInPositionPhase"/>).</summary>
    private static bool StandsOnRunway(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is RunwayHoldingPhase or HoldingInPositionPhase;

    /// <summary>The runway the aircraft stands on (<see cref="StandsOnRunway"/>), its assigned runway; null when it stands on none.</summary>
    private static string? StandingRunwayOf(AircraftState aircraft) => StandsOnRunway(aircraft) ? aircraft.Phases?.AssignedRunway?.Designator : null;

    /// <summary>
    /// The runway-crossing hold short of <paramref name="route"/> a TAXI carries over as cleared for <paramref name="priorRwy"/>,
    /// the runway the aircraft is at or on: standing on it (<see cref="StandsOnRunway"/>), the crossing of that runway where the
    /// route leaves it (<see cref="HoldShortAnnotator.IsBarLeavingRunway"/>), past any other runway's crossing; otherwise the
    /// route's first crossing when it is of that runway. Null when there is none.
    /// </summary>
    internal static HoldShortPoint? CarriedCrossing(TaxiRoute route, AirportGroundLayout layout, AircraftState aircraft, string priorRwy)
    {
        bool IsOfPriorRunway(HoldShortPoint h) =>
            (h.Reason == HoldShortReason.RunwayCrossing)
            && (h.TargetName is { Length: > 0 } target)
            && RunwayIdentifier.Parse(target).Overlaps(RunwayIdentifier.Parse(priorRwy));
        if (!StandsOnRunway(aircraft))
        {
            HoldShortPoint? first = route.HoldShortPoints.FirstOrDefault(h => h.Reason == HoldShortReason.RunwayCrossing);
            return ((first is not null) && IsOfPriorRunway(first)) ? first : null;
        }

        return route.HoldShortPoints.FirstOrDefault(h => IsOfPriorRunway(h) && LeavesRunwayAt(layout, route, h));
    }

    /// <summary>
    /// True when <paramref name="route"/> drives <paramref name="edge"/>, the edge the aircraft stands on, before it first
    /// leaves that edge's end nodes: the approach portion of the route. A later pass over the edge, after the route has
    /// gone elsewhere, is not a reversal past the aircraft.
    /// </summary>
    private static bool DrivesOccupiedEdge(TaxiRoute route, GroundEdge edge)
    {
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            if (ReferenceEquals(segment.Edge.Edge, edge))
            {
                return true;
            }

            if ((segment.ToNodeId != edge.Nodes[0].Id) && (segment.ToNodeId != edge.Nodes[1].Id))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="startNode"/>, or the node of the first cleared taxiway the aircraft is sitting on. The heading-biased
    /// FindTaxiStartNode can land on an adjacent parallel taxiway after a directional pushback (the aircraft's heading aligns
    /// with the neighbour's edge, not its own taxiway's), which then makes the named first taxiway "unreachable" — WJA1521
    /// pushed onto M4 but the start node resolved onto the parallel M5, so "TAXI M4 M2 ..." was rejected. Only overrides when
    /// the on-taxiway node is at least as close as the heuristic's pick, and never for an aircraft rolling along the taxiway
    /// the start node lies on (<see cref="RollsOnTheStartNodesTaxiway"/>).
    /// </summary>
    private static GroundNode AnchorToFirstClearedTaxiway(AircraftState aircraft, AirportGroundLayout layout, TaxiCommand taxi, GroundNode startNode)
    {
        if (
            (taxi.Path.Count == 0)
            || taxi.Path[0].StartsWith('#')
            || startNode.Edges.Any(e => e.MatchesTaxiway(taxi.Path[0]))
            || RollsOnTheStartNodesTaxiway(aircraft, startNode)
            || (layout.FindNearestNodeOnTaxiway(aircraft.Position, taxi.Path[0], maxDistFt: 100.0) is not { } onFirstCleared)
            || (GeoMath.DistanceNm(aircraft.Position, onFirstCleared.Position) > GeoMath.DistanceNm(aircraft.Position, startNode.Position))
        )
        {
            return startNode;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiStartNodeIsNotOn(aircraft.Callsign, startNode.Id, taxi.Path[0], onFirstCleared.Id);
        }
        return onFirstCleared;
    }

    /// <summary>
    /// Whether the aircraft is rolling (above <see cref="TaxiingPhase.StoppedGroundSpeedKts"/>) and <paramref name="startNode"/>
    /// lies on its current taxiway: the start ahead on the taxiway it is driving is no parallel it was pushed onto. At OAK,
    /// where B merges into C at 14.5°, a B node beside a B738 rolling on C turned a bare <c>TAXI B</c> into a drive along B's
    /// last segments into the C/B junction.
    /// </summary>
    private static bool RollsOnTheStartNodesTaxiway(AircraftState aircraft, GroundNode startNode) =>
        (aircraft.GroundSpeed > TaxiingPhase.StoppedGroundSpeedKts)
        && (aircraft.Ground.CurrentTaxiway is { } current)
        && startNode.Edges.Any(e => e.MatchesTaxiway(current));

    /// <summary>
    /// Route resolutions this thread's TAXI resolver has taken, for tests that pin a clearance's cost by operation count
    /// rather than by time. Written by the resolver's <c>ResolveDirect</c>; nothing in the sim reads it.
    /// </summary>
    [ThreadStatic]
    internal static int ResolveDirectCountForTests;

    /// <summary>
    /// Resolves the clearance from one start node through the approach leg: anchoring to the first cleared taxiway, where
    /// the cleared path starts, the ramp-lane cuts, the dropped-taxiway recoveries, the missing-taxiway fallbacks and the
    /// spot line-up. Reads the aircraft and the layout; changes neither.
    /// </summary>
    private static TaxiResolution ResolveTaxiRouteFrom(TaxiResolveInputs inputs, TaxiCommand taxi, GroundNode startNode)
    {
        AircraftState aircraft = inputs.Aircraft;
        AirportGroundLayout groundLayout = inputs.Layout;
        TaxiCommand asCleared = inputs.AsCleared;
        List<HoldShortTarget> foldTargets = inputs.FoldTargets;
        TaxiCoreOptions options = inputs.Options;
        AircraftCategory category = inputs.Category;
        WakeTurbulenceData.WakeClass wakeClass = inputs.WakeClass;
        double aircraftLengthFt = inputs.AircraftLengthFt;
        TaxiCommand? effectiveCommand = null;

        startNode = AnchorToFirstClearedTaxiway(aircraft, groundLayout, taxi, startNode);

        // A drawn route's leading nodes go stale while the controller is drawing — see the helper.
        taxi = TrimPassedNodeRefPrefix(inputs, startNode, taxi);
        if ((taxi.Path.Count == 0) && (taxi.DestinationRunway is null) && (taxi.DestinationParking is null) && (taxi.DestinationSpot is null))
        {
            return TaxiResolution.Refused(taxi, new CommandResult(false, $"{aircraft.Callsign} has already taxied past the whole route"));
        }

        // Where the cleared path starts: the candidates ResolveFromBestStart tries (see the resolution below
        // ResolveRoute). The taxiway held short of is no candidate when the aircraft already stands on the first
        // cleared taxiway: holding short of K on B, "TAXI B T" continues along B across K.
        bool standsOnFirstCleared = (taxi.Path.Count > 0) && startNode.Edges.Any(e => e.MatchesTaxiway(taxi.Path[0]));
        TaxiCommand? heldShortPrepend =
            (!standsOnFirstCleared && (HeldShortTaxiway(aircraft) is { } heldShortTwy))
                ? PrependTaxiwayJoiningPath(groundLayout, taxi, heldShortTwy)
                : null;
        string? occupiedTaxiway = OccupiedTaxiway(aircraft, startNode, groundLayout);
        if (IsBareTaxiOnOwnTaxiway(inputs, taxi, occupiedTaxiway))
        {
            string reason = AlreadyOnTaxiwayReason(taxi.Path[0]);
            Log.TryTaxiRefused2(inputs.FailureLogLevel, aircraft.Callsign, reason);
            return TaxiResolution.Refused(taxi, new CommandResult(false, reason) { IsOperatorGuidance = true });
        }

        if (BareTaxiHeldShortOfNoDestinationTerminus(inputs, taxi) is { } terminusHold)
        {
            string reason = TerminusRefusalReason(groundLayout, aircraft, terminusHold, taxi.Path[0], inputs.Category);
            Log.TryTaxiRefused2(inputs.FailureLogLevel, aircraft.Callsign, reason);
            return TaxiResolution.Refused(taxi, new CommandResult(false, reason) { IsOperatorGuidance = true });
        }

        TaxiCommand? currentTaxiwayPrepend = CurrentTaxiwayPrepend(groundLayout, occupiedTaxiway, taxi);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiNearestNodeAtDistNm(
                aircraft.Callsign,
                startNode.Id,
                startNode.Type,
                startNode.Position.Lat,
                startNode.Position.Lon,
                GeoMath.DistanceNm(aircraft.Position, startNode.Position),
                string.Join(" ", taxi.Path),
                taxi.DestinationRunway ?? "(none)",
                taxi.DestinationParking ?? "(none)",
                taxi.DestinationSpot ?? "(none)"
            );
        }

        // A plain TAXI naming no taxiway, only a gate or spot, from inside the ramp stays inside it (7110.65 §3-7-2: the
        // route on the movement area is the controller's to issue). TAXIAUTO is the unrestricted auto-route.
        bool confineToRamp =
            !options.IsTaxiAuto
            && (asCleared.Path.Count == 0)
            && ((taxi.DestinationParking is not null) || (taxi.DestinationSpot is not null))
            && RampLaneReposition.StartsOffMovementArea(groundLayout, aircraft.Position, StartsOnOwnStand(aircraft), aircraft.AircraftType);

        double startHeadingTrueDeg = aircraft.TrueHeading.Degrees;
        var startPose = StartPose.Of(aircraft);
        // The roll onto the destination a ramp-confined resolution planned, and its readback: kept only when that very route wins.
        (TaxiRoute Route, string Readback)? plannedRoll = null;
        TaxiRoute? ResolveDirect(TaxiCommand command, out PathfindingFailure? routeFailure)
        {
            ResolveDirectCountForTests++;
            if (confineToRamp && (command.Path.Count == 0))
            {
                TaxiRoute? confined = ResolveRampConfinedRoute(
                    groundLayout,
                    startNode,
                    command,
                    new RampConfinedInputs(
                        aircraft,
                        new SpotLineUpInputs(category, wakeClass, aircraftLengthFt, asCleared.Path, options.ListAircraft, inputs.RouteLogLevel)
                    ),
                    out RampConfinedOutcome outcome
                );
                routeFailure = outcome.Failure;
                plannedRoll = (confined is not null) && (outcome.RollReadback is { } readback) ? (confined, readback) : plannedRoll;
                return confined;
            }

            if (command.DestinationParking is not null || command.DestinationSpot is not null)
            {
                return ResolveParkingRoute(
                    inputs,
                    startNode,
                    command,
                    new StartContext(startHeadingTrueDeg, startPose, StartTaxiwaysOf(command, asCleared, occupiedTaxiway)),
                    out routeFailure
                );
            }

            if ((command.Path.Count == 0) && (command.DestinationRunway is not null))
            {
                TaxiRoute? adjacent = ResolveAdjacentRunwayRoute(
                    groundLayout,
                    startNode,
                    aircraft,
                    command.DestinationRunway,
                    out string? adjacentReason
                );
                // TAXIAUTO at the bar has nothing to route either — the full-length auto-route would
                // otherwise return an empty fallback with no destination hold-short to hold at.
                if (!options.IsTaxiAuto || (adjacent is { Segments.Count: 0 }))
                {
                    routeFailure = adjacent is null ? DestinationFailure(adjacentReason ?? $"No route to runway {command.DestinationRunway}") : null;
                    return adjacent;
                }
            }

            return ResolveStandardRoute(
                inputs,
                startNode,
                command,
                new StartContext(startHeadingTrueDeg, startPose, StartTaxiwaysOf(command, asCleared, occupiedTaxiway)),
                out routeFailure
            );
        }

        // As-cleared first: the route the named taxiways produce on their own wins when it honors every
        // hold-short hint en route (see AsClearedRejectionReason). Only then is the hint's taxiway folded
        // into the path, to steer the route to the hold. Either way a taxiway held short of is never driven:
        // OAK "TAXI D C HS E RWY 28R" reads "runway 28R, taxi via D C, hold short of E", so a route that
        // reaches the runway only over E ends at the hold short of E (HeldShortOfDrivenTarget).
        TaxiRoute? ResolveRoute(TaxiCommand command, out PathfindingFailure? routeFailure)
        {
            if (foldTargets.Count == 0)
            {
                return ResolveDirect(command, out routeFailure);
            }

            TaxiRoute? route = ResolveDirect(command, out routeFailure);
            string? rejection = route is null ? routeFailure?.HumanMessage ?? "no route" : AsClearedRejectionReason(route, command, foldTargets);
            if (rejection is not null)
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.TryTaxiAsClearedRouteSegmentsDoes(
                        aircraft.Callsign,
                        route?.Segments.Count ?? 0,
                        rejection,
                        string.Join(" ", foldTargets.Select(t => t.OnTaxiway ?? t.Target))
                    );
                }
                route = ResolveDirect(AugmentPathWithHoldShortTaxiways(command, foldTargets), out routeFailure);
            }

            return route is null ? null : HeldShortOfDrivenTarget(route, groundLayout, foldTargets) ?? route;
        }

        StartResolution start = ResolveFromBestStart(
            new TaxiingOn(aircraft.Callsign, groundLayout),
            taxi,
            heldShortPrepend,
            currentTaxiwayPrepend,
            ResolveRoute
        );
        taxi = start.Command;
        TaxiRoute? route = start.Route;
        PathfindingFailure? failure = start.Failure;
        string? failReason = failure?.HumanMessage;
        // A roll is flown as planned: it already ends on the destination along its lane, so nothing below re-plans it.
        string? rollReadback = (plannedRoll is { } roll) && ReferenceEquals(roll.Route, route) ? roll.Readback : null;

        // Two named taxiways that meet nowhere the aircraft may join them: refused as issued, controller-issued, scripted or
        // TAXIAUTO alike. No recovery below may rewrite it into a route the clearance never named; the aircraft stays put.
        if ((route is null) && (failure is { RefusesPair: true } unconnected))
        {
            return PairRefused(inputs, taxi, unconnected);
        }

        // A route kept inside the ramp either resolved or is refused as it stands: every recovery below would have the
        // aircraft drive taxiways the clearance never named.
        if (confineToRamp && (route is null))
        {
            Log.TryTaxiRefused2(inputs.FailureLogLevel, aircraft.Callsign, failReason ?? "no route inside the ramp");
            return TaxiResolution.Refused(
                taxi,
                new CommandResult(false, failReason ?? RampConfinedRefusal(taxi, FindTaxiDestinationNode(groundLayout, taxi)))
            ) with
            {
                Failure = failure,
            };
        }

        if ((route is not null) && (rollReadback is not null))
        {
            return new TaxiResolution
            {
                Route = route,
                Command = taxi,
                EffectiveCommand = effectiveCommand,
                OccupiedTaxiway = occupiedTaxiway,
                EndsShort = false,
                Refusal = null,
                RollReadback = rollReadback,
            };
        }

        // A parallel ramp lane the map does not connect (SFO M3 → M4): the pilot cuts across the apron onto it
        // and taxis the clearance as issued — from a gate or mid-lane. Only for sibling numbered lanes over
        // open apron; see RampLaneReposition.
        GroundNode? destinationNode = FindTaxiDestinationNode(groundLayout, taxi);
        if (route is null && failure is not null && !AirportGroundLayout.HasRunwayCenterlineEdge(startNode))
        {
            RampLaneRepositionPlan? plan = RampLaneReposition.TryPlan(
                groundLayout,
                new RampLaneRepositionRequest
                {
                    Position = aircraft.Position,
                    Heading = aircraft.TrueHeading,
                    CurrentTaxiway = aircraft.Ground.CurrentTaxiway,
                    Path = taxi.Path,
                    Options = new ExplicitPathOptions
                    {
                        OccupiedTaxiway = occupiedTaxiway,
                        ImpliedLeadTaxiway = null,
                        AircraftLengthFt = aircraftLengthFt,
                        ExplicitHoldShorts = taxi.HoldShorts,
                        DestinationRunway = taxi.DestinationRunway,
                        DestinationHintNode = destinationNode,
                        PathTurnHints = taxi.PathTurnHints,
                        StartPose = startPose,
                    },
                    Category = category,
                    WakeClass = wakeClass,
                    PlanLogLevel = inputs.RouteLogLevel,
                },
                failure,
                out PathfindingFailure? tailRefusal
            );
            if (plan is not null)
            {
                route = plan.Route;
                failure = null;
                failReason = null;
            }
            else if (tailRefusal is { RefusesPair: true } unconnectedTail)
            {
                return PairRefused(inputs, taxi, unconnectedTail);
            }
        }

        // The mirror image at the far end (OAK "TAXI V T TE @22"): the clearance resolves along its lanes but the
        // last lane's ramp end does not join the stand's lane, so the pilot taxis it to the point nearest the stand
        // and cuts across the apron onto the stand's lane. Only for sibling ramp lanes over open apron.
        if (
            route is null
            && failure is { Kind: FailureKind.DestinationUnreachable, InfeasibleTaxiway: null }
            && destinationNode is { } cutDestination
        )
        {
            RampLaneDestinationCutPlan? cut = RampLaneReposition.TryPlanDestinationCut(
                groundLayout,
                new RampLaneDestinationCutRequest
                {
                    StartNodeId = startNode.Id,
                    Path = taxi.Path,
                    Destination = cutDestination,
                    Options = new ExplicitPathOptions
                    {
                        OccupiedTaxiway = occupiedTaxiway,
                        ImpliedLeadTaxiway = null,
                        AircraftLengthFt = aircraftLengthFt,
                        ExplicitHoldShorts = taxi.HoldShorts,
                        DestinationRunway = taxi.DestinationRunway,
                        PathTurnHints = taxi.PathTurnHints,
                        StartHeadingTrue = startHeadingTrueDeg,
                        StartPose = startPose,
                    },
                    Category = category,
                    WakeClass = wakeClass,
                    AircraftLengthFt = aircraftLengthFt,
                    PlanLogLevel = inputs.RouteLogLevel,
                }
            );
            if (cut is not null)
            {
                route = cut.Route;
                failure = null;
                failReason = null;
            }
        }

        // A route that resolved but only reaches the stand the long way round (SFO "TAXI $5A" from gate D2: 998 ft
        // down T5, out to Alpha and back up T5A for a 529 ft move) is flown as the apron cut instead. The two
        // blocks above only fire when the graph fails; this one improves a success, and only when the crossing is
        // drivable and materially shorter.
        if ((route is not null) && (destinationNode is { } resolvedDestination))
        {
            RampLaneDestinationCutPlan? improved = RampLaneReposition.TryPlanResolvedRouteCut(
                groundLayout,
                route,
                resolvedDestination,
                aircraftLengthFt,
                inputs.RouteLogLevel
            );
            if (improved is not null)
            {
                route = improved.Route;
            }
        }

        // Two recoveries for a clearance that names pavement the aircraft cannot use as issued. Each drops
        // exactly one cleared taxiway, re-resolves, and records the as-applied command for the readback.
        if (route is null && startNode.Type == GroundNodeType.Parking)
        {
            DroppedTaxiwayRoute? leadOut = TryDropGateLeadOut(inputs, taxi, failure, cmd => ResolveRoute(cmd, out _));
            if (leadOut is not null)
            {
                effectiveCommand = WithoutPathToken(asCleared, leadOut.DroppedName);
                taxi = leadOut.Command;
                route = leadOut.Route;
                failure = null;
                failReason = null;
            }
        }

        if (route is null)
        {
            DroppedTaxiwayRoute? via = TryDropContradictoryVia(inputs, taxi, cmd => ResolveRoute(cmd, out _));
            if (via is not null)
            {
                effectiveCommand = WithoutPathToken(asCleared, via.DroppedName);
                taxi = via.Command;
                route = via.Route;
                failReason = null;
            }
        }

        // Last, a clearance whose taxiways do not join up: hold short of the taxiway the route needs, or refuse naming it.
        var startLink = new StartLinkInputs(
            aircraft.Callsign,
            groundLayout,
            startNode,
            taxi,
            occupiedTaxiway,
            category,
            wakeClass,
            inputs.RouteLogLevel
        );
        bool endsAtTargetHold = (route is not null) && EndsAtTargetHold(route, foldTargets);
        MissingTaxiwayFallback fallback = ApplyMissingTaxiwayFallbacks(startLink, route, endsAtTargetHold, cmd => ResolveRoute(cmd, out _));
        route = fallback.Held ?? route;
        if (route is null)
        {
            Log.TryTaxiRouteResolutionFailed(inputs.FailureLogLevel, aircraft.Callsign, failReason ?? "no matching taxiways");
            return TaxiResolution.Refused(taxi, new CommandResult(false, UnresolvedTaxiMessage(fallback.Refusal, failReason, taxi))) with
            {
                Failure = failure,
            };
        }

        bool endsShort = (fallback.Held is not null) || endsAtTargetHold;

        // A route held short of a missing taxiway never reaches the spot, so there is nothing to line up on.
        route = ApplySpotLineUp(
            aircraft,
            groundLayout,
            route,
            endsShort ? null : destinationNode,
            new SpotLineUpInputs(category, wakeClass, aircraftLengthFt, asCleared.Path, options.ListAircraft, inputs.RouteLogLevel)
        );

        // The resolver starts from the nearest graph node, which after a pushback onto open apron can be a
        // hundred feet from the aircraft. Drive it there rather than letting the navigator snap onto segment 0.
        route = TaxiApproachLeg.Prepend(groundLayout, aircraft.Position, aircraft.TrueHeading, route, aircraftLengthFt);

        // A full parking area: the route toward the routing stand ends at the area's ramp edge, where the aircraft holds.
        route = CutAtAreaRampEdge(route, groundLayout, asCleared, aircraftLengthFt);

        return new TaxiResolution
        {
            Route = route,
            Command = taxi,
            EffectiveCommand = effectiveCommand,
            OccupiedTaxiway = occupiedTaxiway,
            EndsShort = endsShort,
            Refusal = null,
        };
    }

    /// <summary>
    /// <paramref name="route"/> cut at the hold short of the first plain taxiway target (<c>HS E</c>, not a located
    /// <c>HS C@J</c>) whose taxiway it drives, the target's explicit hold ending it (<see cref="HoldShortBeforeTaxiway"/>).
    /// Null when it drives none, or when the aircraft already stands at that hold and nothing is left to cut.
    /// </summary>
    private static TaxiRoute? HeldShortOfDrivenTarget(TaxiRoute route, AirportGroundLayout layout, IReadOnlyList<HoldShortTarget> foldTargets)
    {
        string? driven = route
            .Segments.Select(s => s.Edge.Edge)
            .Where(IsTaxiwayDriven)
            .SelectMany(edge => foldTargets.Where(t => (t.OnTaxiway is null) && edge.MatchesTaxiway(t.Target)).Select(t => t.Target))
            .FirstOrDefault();
        return driven is null ? null : HoldShortBeforeTaxiway(route, layout, 0, new TaxiwayCut(driven, Warning: null, EndsNoDestinationRoute: true));
    }

    /// <summary>
    /// True when <paramref name="route"/> ends at the hold short of a plain taxiway target, short of its destination
    /// (<see cref="HeldShortOfDrivenTarget"/>).
    /// </summary>
    private static bool EndsAtTargetHold(TaxiRoute route, IReadOnlyList<HoldShortTarget> foldTargets)
    {
        if ((route.Segments.Count == 0) || route.HoldShortPoints.Exists(h => h.Reason == HoldShortReason.DestinationRunway))
        {
            return false;
        }

        int lastNodeId = route.Segments[^1].ToNodeId;
        return foldTargets.Any(t => (t.OnTaxiway is null) && (RouteMaterialiser.FindBoundHoldShort(route.HoldShortPoints, t)?.NodeId == lastNodeId));
    }

    /// <summary>
    /// The departure-runway state a taxi or air-taxi clearance has to read <em>before</em> it installs a fresh
    /// <see cref="PhaseList"/>: the runway the aircraft was previously assigned, whether this is an arrival being
    /// routed across the field rather than a departure, and what has been issued against the old runway — a SID
    /// initial altitude (the departure clearance was read to the crew) and/or a takeoff clearance stored during
    /// the taxi. The new list carries none of it, so it is captured up front and applied by
    /// <see cref="ApplyDepartureRunway"/>; the two clearance flags also decide which warning the change draws.
    /// </summary>
    private readonly record struct DepartureRunwayAssignment(
        string? PriorDepartureRunway,
        bool IsArrival,
        bool DepartureClearanceRead,
        bool HasStoredTakeoffClearance
    );

    /// <summary>
    /// Snapshots <see cref="DepartureRunwayAssignment"/> from the aircraft as it stands. Arrival context is the
    /// arrival half of <see cref="TryAssignRunway"/>'s test — on a STAR to a filed destination with no departure
    /// clearance pending — without its airborne clause: a taxi clearance already requires the wheels on the
    /// ground, and a helicopter hovering over the field on an air taxi is manoeuvring on the airport, not
    /// arriving. The two clearance flags are what makes a runway change worth warning about: a SID initial
    /// altitude or a climb via in force means the departure clearance has been read to the crew, and
    /// <see cref="PhaseList.DepartureClearance"/> is a takeoff clearance stored while the aircraft taxis. A VFR
    /// or repositioning aircraft has neither.
    /// </summary>
    private static DepartureRunwayAssignment CaptureDepartureRunwayAssignment(AircraftState aircraft)
    {
        bool isArrival =
            (aircraft.Procedure.ActiveStarId is not null)
            && (!string.IsNullOrEmpty(aircraft.FlightPlan.Destination))
            && (aircraft.Phases?.DepartureClearance is null);
        return new DepartureRunwayAssignment(
            aircraft.Procedure.DepartureRunway,
            isArrival,
            (aircraft.Procedure.SidInitialAltitudeFt is not null) || (aircraft.Procedure.ClimbViaTargetFt is not null),
            aircraft.Phases?.DepartureClearance is not null
        );
    }

    /// <summary>
    /// Assigns the runway a taxi/air-taxi clearance resolved. <see cref="PhaseList.AssignedRunway"/> and
    /// <see cref="AircraftProcedure.DepartureRunway"/> are written together — the SID runway transition is
    /// re-derived from the first (<see cref="DepartureClearanceHandler.TryResolveSidFromCifp"/>) and the CVIA
    /// rejoin from the second — except for an arrival, whose taxi across the field must not claim a departure
    /// runway. That gate is only the arrival <em>test</em> <see cref="TryAssignRunway"/> uses; a taxi clearance
    /// does not take its arrival branch's actions (the STAR-runway sync and the pending-approach clear), which
    /// belong to an explicit runway assignment. The runway in a taxi clearance is normally a confirmation
    /// (7110.65 3-7-2), so a clearance that names a different one is honoured and warned about, never refused;
    /// see <see cref="WarnIfDepartureRunwayChanged"/>.
    /// </summary>
    private static void ApplyDepartureRunway(
        AircraftState aircraft,
        RunwayInfo runway,
        DepartureRunwayAssignment prior,
        DepartureRunwayClearance clearance
    )
    {
        aircraft.Phases ??= new PhaseList();
        aircraft.Phases.AssignedRunway = runway;
        if (prior.IsArrival)
        {
            return;
        }

        WarnIfDepartureRunwayChanged(aircraft, runway, prior, clearance);
        aircraft.Procedure.DepartureRunway = runway.Designator;
    }

    /// <summary>
    /// Warns the controller when the runway named in a taxi clearance (or in the takeoff or line-up clearance
    /// <paramref name="clearance"/> whose implicit taxi this is, which the warning names) is a different one from the departure
    /// runway the aircraft is already flying to. 7110.65 3-7-2 frames the runway in a taxi clearance as a
    /// confirmation, so silently moving the aircraft to another one hides what the change costs — and what it
    /// costs depends on what had been issued for the old runway, so the warning says only what applies:
    ///
    /// <list type="bullet">
    /// <item>a departure clearance had been read to the crew (a SID initial altitude is held or a climb via is in force): it no longer
    /// applies, and 4-3-2.c.1 NOTE 1 wants the amended one issued before the aircraft enters the runway;</item>
    /// <item>only a takeoff clearance was stored during the taxi: a takeoff clearance is runway-specific
    /// (3-9-10.a) and is cancelled explicitly (3-9-11), never by re-taxiing the aircraft.</item>
    /// </list>
    ///
    /// Only a genuine change is warned: the first assignment and a re-statement of the same runway are silent,
    /// and so is an aircraft with nothing issued against the old runway.
    /// </summary>
    private static void WarnIfDepartureRunwayChanged(
        AircraftState aircraft,
        RunwayInfo runway,
        DepartureRunwayAssignment prior,
        DepartureRunwayClearance clearance
    )
    {
        if ((prior.PriorDepartureRunway is not { Length: > 0 } previous) || (!prior.DepartureClearanceRead && !prior.HasStoredTakeoffClearance))
        {
            return;
        }

        if (
            RunwayIdentifier
                .NormalizeDesignator(previous)
                .Equals(RunwayIdentifier.NormalizeDesignator(runway.Designator), StringComparison.OrdinalIgnoreCase)
        )
        {
            return;
        }

        string assigned = RunwayIdentifier.ToDisplayDesignator(runway.Designator);
        string briefed = RunwayIdentifier.ToDisplayDesignator(previous);
        string head =
            $"{DescribeClearance(clearance)} names runway {assigned} but the departure runway assigned is {briefed} — this is a runway change, "
            + "not a confirmation (7110.65 3-7-2); ";
        string warning = prior.DepartureClearanceRead
            ? head
                + $"the departure clearance issued for {briefed} no longer applies and the SID runway transition will be "
                + $"resolved for {assigned} when the amended clearance is issued, so issue it before the aircraft enters the "
                + "runway (4-3-2.c.1 NOTE 1)"
            : head
                + $"the takeoff clearance issued for {briefed} is void — a takeoff clearance is runway-specific (3-9-10.a) "
                + "and must be cancelled explicitly (3-9-11)";
        aircraft.PendingWarnings.Add(warning);
        Log.TryTaxiRouteWarning(aircraft.Callsign, warning);
    }

    /// <summary>
    /// The clearance with its first occurrence of <paramref name="token"/> removed from the path (and the
    /// matching turn hint dropped so hints stay index-aligned) — the command as applied after a cleared
    /// taxiway was dropped. Returns the command unchanged when the token is not in the path.
    /// </summary>
    private static TaxiCommand WithoutPathToken(TaxiCommand command, string token)
    {
        int index = command.Path.FindIndex(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return command;
        }

        var path = new List<string>(command.Path);
        path.RemoveAt(index);
        List<TurnDirection?>? hints = null;
        if (command.PathTurnHints is not null)
        {
            hints = [.. command.PathTurnHints];
            if (index < hints.Count)
            {
                hints.RemoveAt(index);
            }
        }

        return command with
        {
            Path = path,
            PathTurnHints = hints,
        };
    }

    private static bool HasDestination(TaxiCommand taxi) =>
        (taxi.DestinationRunway is not null) || (taxi.DestinationParking is not null) || (taxi.DestinationSpot is not null);

    /// <summary>
    /// The refusal of a bare TAXI naming only the taxiway the aircraft is already on: it gives no destination and no
    /// further taxiway, so there is nothing to taxi to. Sim-side only, never spoken.
    /// </summary>
    public static string AlreadyOnTaxiwayReason(string taxiway) =>
        $"TAXI {taxiway} rejected: already on {taxiway}; give a destination or a further taxiway";

    /// <summary>
    /// True for a TAXI whose whole clearance is the taxiway the aircraft already occupies (<paramref name="occupiedTaxiway"/>),
    /// with at most <c>EXP</c> / <c>NODEL</c>: no destination, no further taxiway, no node reference, no turn hint, no hold
    /// short and no crossing. A TAXIAUTO and a TAXI on the landing rollout (the aircraft is on the runway) never are.
    /// </summary>
    private static bool IsBareTaxiOnOwnTaxiway(TaxiResolveInputs inputs, TaxiCommand taxi, string? occupiedTaxiway) =>
        !inputs.Options.IsTaxiAuto
        && (inputs.Aircraft.Phases?.CurrentPhase is not LandingPhase)
        && (occupiedTaxiway is { Length: > 0 })
        && (taxi.Path is [{ } only])
        && string.Equals(only, occupiedTaxiway, StringComparison.OrdinalIgnoreCase)
        && NamesNothingButItsPath(taxi);

    /// <summary>
    /// The refusal of a bare TAXI naming only the taxiway the aircraft holds short of where a clearance with no destination
    /// ended (<see cref="SegmentExpander.NoDestinationTerminusAdvisory"/>): it names no way along that taxiway, so it would
    /// only end at the same hold. Sim-side only, never spoken.
    /// </summary>
    public static string HeldShortOfTerminusReason(string taxiway) =>
        $"holding short of {taxiway}: give a direction (>{taxiway} or <{taxiway}) or a destination";

    /// <summary>
    /// True for a TAXI whose whole clearance is the taxiway the aircraft holds short of by the
    /// <see cref="HoldShortReason.RouteIncomplete"/> hold a clearance with no destination ended in, with at most
    /// <c>EXP</c> / <c>NODEL</c>: no direction (turn hint), destination, hold short or crossing. A TAXIAUTO never is.
    /// </summary>
    private static HoldShortPoint? BareTaxiHeldShortOfNoDestinationTerminus(TaxiResolveInputs inputs, TaxiCommand taxi) =>
        !inputs.Options.IsTaxiAuto
        && (taxi.Path is [{ } only])
        && NamesNothingButItsPath(taxi)
        && (NoDestinationTerminusHold(inputs.Aircraft) is { TargetName: { } target } hold)
        && string.Equals(only, target, StringComparison.OrdinalIgnoreCase)
            ? hold
            : null;

    /// <summary>
    /// The <see cref="HoldShortReason.RouteIncomplete"/> hold the aircraft is holding at where a clearance with no destination
    /// ended held short of its last taxiway (<see cref="HoldShortPoint.EndsNoDestinationRoute"/>); null otherwise.
    /// </summary>
    private static HoldShortPoint? NoDestinationTerminusHold(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase
            is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.RouteIncomplete, EndsNoDestinationRoute: true, TargetName: not null } hold }
            ? hold
            : null;

    /// <summary>
    /// The refusal of a TAXI from the no-destination hold short of <paramref name="heldShortOf"/> that would only end at the
    /// same hold: it asks for a direction when the aircraft can turn onto the taxiway there
    /// (<see cref="HasAdmissibleDirectionOnto"/>), and says the taxiway lies behind when it cannot.
    /// </summary>
    private static string TerminusRefusalReason(
        AirportGroundLayout layout,
        AircraftState aircraft,
        HoldShortPoint hold,
        string heldShortOf,
        AircraftCategory category
    ) =>
        HasAdmissibleDirectionOnto(layout, aircraft, hold, heldShortOf, category)
            ? HeldShortOfTerminusReason(heldShortOf)
            : TerminusBehindReason(heldShortOf);

    /// <summary>
    /// The no-destination hold the aircraft holds at (<see cref="NoDestinationTerminusHold"/>) when <paramref name="route"/>,
    /// the route a new TAXI resolved to, ends at that hold's own node: the TAXI would only end at the same hold.
    /// </summary>
    private static HoldShortPoint? EndsAtTheNoDestinationTerminusHold(AircraftState aircraft, TaxiRoute? route) =>
        (route is { Segments.Count: > 0 }) && (NoDestinationTerminusHold(aircraft) is { } hold) && (route.Segments[^1].ToNodeId == hold.NodeId)
            ? hold
            : null;

    /// <summary>
    /// Whether any edge of the taxiway <paramref name="hold"/> holds short of leaves the hold's node in a turn the pathfinder
    /// admits for <paramref name="category"/> (<see cref="GeometricAdmissibility.AdmitsTurn"/>), arriving as the aircraft's
    /// route arrived there.
    /// </summary>
    private static bool HasAdmissibleDirectionOnto(
        AirportGroundLayout layout,
        AircraftState aircraft,
        HoldShortPoint hold,
        string heldShortOf,
        AircraftCategory category
    )
    {
        if (
            (aircraft.Ground.AssignedTaxiRoute is not { Segments.Count: > 0 } held)
            || (held.Segments[^1].ToNodeId != hold.NodeId)
            || !layout.Nodes.TryGetValue(hold.NodeId, out GroundNode? node)
        )
        {
            return true;
        }

        double arrival = held.Segments[^1].Edge.ArrivalBearing;
        return node
            .Edges.Where(e => e.MatchesTaxiway(heldShortOf))
            .Any(e =>
                GeometricAdmissibility.AdmitsTurn(arrival, e, GeometricAdmissibility.GetDepartureBearing(e, node, e.OtherNode(node)), category)
            );
    }

    /// <summary>
    /// The refusal of a TAXI from a no-destination hold short of <paramref name="taxiway"/> that would end at the same hold
    /// when no way onto the taxiway there is a turn the aircraft can make: it lies behind. Sim-side only, never spoken.
    /// </summary>
    public static string TerminusBehindReason(string taxiway) => $"holding short of {taxiway}: {taxiway} lies behind, give a destination";

    /// <summary>True when <paramref name="taxi"/> carries no destination, turn hint, hold short or crossing.</summary>
    private static bool NamesNothingButItsPath(TaxiCommand taxi) =>
        !HasDestination(taxi)
        && (taxi.HoldShorts.Count == 0)
        && (taxi.CrossRunways is not { Count: > 0 })
        && ((taxi.PathTurnHints is null) || taxi.PathTurnHints.All(h => h is null));

    /// <summary>
    /// The <c>HS</c> targets whose taxiway is a real taxiway on the layout that the path does not already
    /// name — the candidates <see cref="AugmentPathWithHoldShortTaxiways"/> would append. A located target
    /// (<c>HS C@J</c>) contributes its ON-taxiway (<c>J</c>): the aircraft travels J and holds short OF C,
    /// so C itself must never join the cleared path. Runway targets (<c>HS 28L</c>) have no taxiway nodes
    /// and are left to the runway-crossing machinery; a spot target (<c>HS $17</c>) is a point the route
    /// passes through, not a taxiway to steer onto; a second target on an already-collected taxiway
    /// is dropped so the taxiway is folded at most once.
    /// </summary>
    private static List<HoldShortTarget> HoldShortTaxiwaysToFold(AirportGroundLayout groundLayout, TaxiCommand taxi)
    {
        var candidates = new List<HoldShortTarget>();
        var named = new HashSet<string>(taxi.Path, StringComparer.OrdinalIgnoreCase);
        foreach (HoldShortTarget target in taxi.HoldShorts)
        {
            if (target.IsSpot)
            {
                continue;
            }

            string foldTaxiway = target.OnTaxiway ?? target.Target;
            if (named.Contains(foldTaxiway) || (groundLayout.GetNodesOnTaxiway(foldTaxiway).Count == 0))
            {
                continue;
            }

            named.Add(foldTaxiway);
            candidates.Add(target);
        }

        return candidates;
    }

    /// <summary>
    /// Appends the taxiway of each fold target (from <see cref="HoldShortTaxiwaysToFold"/>) to the taxi
    /// command's <see cref="TaxiCommand.Path"/> so the hold-short target steers the route as a directional
    /// hint rather than only annotating an already-chosen route. The target stays in
    /// <see cref="TaxiCommand.HoldShorts"/> so the hold-short is still placed at that intersection: <c>TAXI D C HS E RWY 28R</c>
    /// reads as <c>TAXI D C E HS E RWY 28R</c>, whose route <see cref="HeldShortOfDrivenTarget"/> then ends at the E hold.
    /// It is the fallback reading of a clearance with a destination (see <c>ResolveRoute</c> in
    /// <see cref="TryTaxi"/>) and the only reading of one without.
    /// </summary>
    private static TaxiCommand AugmentPathWithHoldShortTaxiways(TaxiCommand taxi, List<HoldShortTarget> foldTargets)
    {
        if (foldTargets.Count == 0)
        {
            return taxi;
        }

        List<string> path = [.. taxi.Path];
        List<TurnDirection?>? hints = taxi.PathTurnHints is null ? null : [.. taxi.PathTurnHints];
        foreach (HoldShortTarget target in foldTargets)
        {
            path.Add(target.OnTaxiway ?? target.Target);
            hints?.Add(null);
        }

        return taxi with
        {
            Path = path,
            PathTurnHints = hints,
        };
    }

    /// <summary>
    /// Why the as-cleared resolution of a command whose HS taxiways were NOT folded into the path does not
    /// honor the clearance — null when it does. Honoring means the destination was actually reached (a
    /// runway destination has its <see cref="HoldShortReason.DestinationRunway"/> stop; a parking/spot route
    /// is only ever non-null when it reaches the spot) and every fold candidate is bound on the route AND
    /// the route continues on a cleared taxiway past that bar. The continuation test is what separates
    /// "hold short of H, which A crosses on the way to A1" (SFO, issue #395 — no fold) from "hold short of
    /// E, then onto E to the runway" (OAK, E beyond the last cleared taxiway — fold): merely touching the
    /// target's taxiway at a junction and then reaching the runway over free numbered pavement is not the
    /// cleared route, however cheap the pathfinder found it.
    /// </summary>
    private static string? AsClearedRejectionReason(TaxiRoute route, TaxiCommand command, IReadOnlyList<HoldShortTarget> foldTargets)
    {
        if ((command.DestinationRunway is not null) && !route.HoldShortPoints.Exists(h => h.Reason == HoldShortReason.DestinationRunway))
        {
            return $"route does not reach runway {command.DestinationRunway}";
        }

        foreach (HoldShortTarget target in foldTargets)
        {
            HoldShortPoint? bound = RouteMaterialiser.FindBoundHoldShort(route.HoldShortPoints, target);
            if (bound is null)
            {
                return $"HS {target.ToCanonical()} is not on the route";
            }

            if (!ContinuesOnClearedTaxiwayPast(route, bound.NodeId, command.Path))
            {
                return $"route leaves the cleared taxiways at HS {target.ToCanonical()}";
            }
        }

        return null;
    }

    /// <summary>
    /// True when some segment after the hold-short bar at <paramref name="holdShortNodeId"/> runs along a
    /// taxiway the controller named (exact segment name — a junction arc like <c>"C - E"</c> is the turn
    /// OFF the cleared taxiway, not travel along it). A bar at the route's start node counts as index −1,
    /// mirroring the materialiser's start-node hold-short handling.
    /// </summary>
    private static bool ContinuesOnClearedTaxiwayPast(TaxiRoute route, int holdShortNodeId, IReadOnlyList<string> path)
    {
        int holdIndex = -1;
        if ((route.Segments.Count == 0) || (route.Segments[0].FromNodeId != holdShortNodeId))
        {
            holdIndex = route.Segments.FindIndex(s => s.ToNodeId == holdShortNodeId);
            if (holdIndex < 0)
            {
                return false;
            }
        }

        for (int i = holdIndex + 1; i < route.Segments.Count; i++)
        {
            string name = route.Segments[i].TaxiwayName;
            if (path.Any(token => !NodeRefToken.IsNodeReference(token) && string.Equals(token, name, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A spot cleared from the ramp is a line-up to leave it (#456): the aircraft comes up the spot's lane from the
    /// ramp side and stops facing the movement-area taxiway the lane joins, rather than arriving from that taxiway.
    /// Only a spot destination and an aircraft that starts off the movement area qualify — at its stand (the one
    /// phase the geometry cannot see) or by where it stands (<see cref="RampLaneReposition.StartsOffMovementArea"/>);
    /// the plan itself decides the rest and hands the resolved route back when it declines.
    /// </summary>
    /// <param name="aircraft">The aircraft cleared.</param>
    /// <param name="layout">The airport it is on.</param>
    /// <param name="route">The route the clearance resolved to.</param>
    /// <param name="destination">The clearance's destination node, if any.</param>
    /// <param name="inputs">Its category, length, the clearance as worded, and the world's aircraft.</param>
    /// <returns>The line-up route, or <paramref name="route"/>.</returns>
    private static TaxiRoute ApplySpotLineUp(
        AircraftState aircraft,
        AirportGroundLayout layout,
        TaxiRoute route,
        GroundNode? destination,
        SpotLineUpInputs inputs
    )
    {
        if (
            (destination is not { Type: GroundNodeType.Spot })
            || !RampLaneReposition.StartsOffMovementArea(layout, aircraft.Position, StartsOnOwnStand(aircraft), aircraft.AircraftType)
        )
        {
            return route;
        }

        return RampLaneReposition.TryPlanSpotLineUp(layout, SpotLineUpRequestFor(aircraft, route, destination, inputs)) ?? route;
    }

    /// <summary>The spot line-up request for <paramref name="aircraft"/> re-planning <paramref name="route"/> onto <paramref name="spot"/>.</summary>
    private static SpotLineUpRequest SpotLineUpRequestFor(AircraftState aircraft, TaxiRoute route, GroundNode spot, SpotLineUpInputs inputs)
    {
        return new SpotLineUpRequest
        {
            Callsign = aircraft.Callsign,
            AircraftType = aircraft.AircraftType,
            Position = aircraft.Position,
            Route = route,
            Spot = spot,
            Category = inputs.Category,
            WakeClass = inputs.WakeClass,
            AircraftLengthFt = inputs.AircraftLengthFt,
            ClearedTaxiways = inputs.ClearedPath,
            OtherGroundAircraft = OtherGroundCandidates(inputs),
            PlanLogLevel = inputs.RouteLogLevel,
        };
    }

    /// <summary>
    /// Every aircraft on the ground <paramref name="inputs"/> can list, as the neighbours a free-space leg keeps its
    /// wingtip buffer clear of.
    /// </summary>
    private static IReadOnlyList<NeighbourCandidate> OtherGroundCandidates(SpotLineUpInputs inputs)
    {
        IEnumerable<AircraftState> others = inputs.ListAircraft?.Invoke() ?? [];
        return [.. others.Where(a => a.IsOnGround).Select(NeighbourCandidate.From)];
    }

    /// <summary>
    /// TAXIAUTO &lt;RWY&gt;, @&lt;PARKING&gt; or $&lt;SPOT&gt; from a caller with no world and no auto-cross: the
    /// <see cref="TryTaxiAuto(AircraftState, TaxiAutoCommand, AirportGroundLayout?, TaxiDispatch)"/> form, whose result line
    /// reaches a controller unless <paramref name="isScenarioScripted"/>.
    /// </summary>
    /// <param name="aircraft">The aircraft cleared.</param>
    /// <param name="autoTaxi">The command as issued.</param>
    /// <param name="groundLayout">The airport ground layout, or null when the aircraft has none.</param>
    /// <param name="isScenarioScripted">
    /// No controller issued it: a scenario preset or an AI controller (<see cref="DispatchContext.IsScenarioScripted"/>).
    /// </param>
    internal static CommandResult TryTaxiAuto(
        AircraftState aircraft,
        TaxiAutoCommand autoTaxi,
        AirportGroundLayout? groundLayout,
        bool isScenarioScripted
    ) =>
        TryTaxiAuto(
            aircraft,
            autoTaxi,
            groundLayout,
            new TaxiDispatch(
                AutoCrossRunwayMode.Off,
                ActiveRunways.Empty,
                isScenarioScripted,
                ResultReachesController: !isScenarioScripted,
                ListAircraft: null,
                DepartureRunwayClearance.Taxi
            )
        );

    /// <summary>
    /// A <c>TAXIAUTO</c> dispatched as <paramref name="dispatch"/>, as the matching
    /// <see cref="TryTaxi(AircraftState, TaxiCommand, AirportGroundLayout?, TaxiDispatch)"/>: a TAXI with an empty taxiway path,
    /// so the pipeline's A* route resolvers (<see cref="ResolveRunwayRouteByAStar"/> / <see cref="ResolveParkingRoute"/>)
    /// discover the taxiway sequence. Hold-short annotation, auto-cross handling and phase handoff work as for a typed TAXI.
    /// </summary>
    /// <param name="aircraft">The aircraft cleared.</param>
    /// <param name="autoTaxi">The command as issued.</param>
    /// <param name="groundLayout">The airport ground layout, or null when the aircraft has none.</param>
    /// <param name="dispatch">How the TAXIAUTO reached the handler.</param>
    internal static CommandResult TryTaxiAuto(
        AircraftState aircraft,
        TaxiAutoCommand autoTaxi,
        AirportGroundLayout? groundLayout,
        TaxiDispatch dispatch
    )
    {
        if (autoTaxi.DestinationRunway is null && autoTaxi.DestinationParking is null && autoTaxi.DestinationSpot is null)
        {
            return new CommandResult(false, "TAXIAUTO requires a runway, @parking, or $spot destination");
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiAutoDestRwyDestParkingDestSpot(
                aircraft.Callsign,
                autoTaxi.DestinationRunway ?? "(none)",
                autoTaxi.DestinationParking ?? "(none)",
                autoTaxi.DestinationSpot ?? "(none)"
            );
        }

        return TryTaxiAutoToStandPrefix(aircraft, autoTaxi, AsTaxi(autoTaxi), groundLayout, TaxiCoreOptions.For(dispatch, isTaxiAuto: true));
    }

    /// <summary>The <c>TAXI</c> with no path a TAXIAUTO runs as: its destination and its <c>EXP</c>, the taxiways left to the router.</summary>
    private static TaxiCommand AsTaxi(TaxiAutoCommand autoTaxi) =>
        new(
            Path: [],
            HoldShorts: [],
            DestinationRunway: autoTaxi.DestinationRunway,
            DestinationParking: autoTaxi.DestinationParking,
            DestinationSpot: autoTaxi.DestinationSpot,
            Expedite: autoTaxi.Expedite
        );

    /// <summary>
    /// A TAXIAUTO run as <paramref name="taxi"/>. A <c>TAXIAUTO @{prefix}*</c> (<see cref="IsStandPrefix"/>) resolves to one free
    /// stand first (<see cref="ResolveStandPrefix"/>), and the TAXIAUTO to that stand is applied and read back as the typed
    /// <c>TAXIAUTO @{stand}</c> (its <see cref="CommandResult.EffectiveCommand"/> names the stand), so the pilot never reads back
    /// the wildcard. Any other destination, or an aircraft airborne or with no layout, is the plain <see cref="TryTaxiCore"/>,
    /// which refuses the last two as it refuses any TAXIAUTO there.
    /// </summary>
    /// <param name="aircraft">The aircraft cleared.</param>
    /// <param name="autoTaxi">The command as issued.</param>
    /// <param name="taxi">The TAXI the TAXIAUTO runs as.</param>
    /// <param name="groundLayout">The airport ground layout, or null when the aircraft has none.</param>
    /// <param name="options">The clearance's options.</param>
    private static CommandResult TryTaxiAutoToStandPrefix(
        AircraftState aircraft,
        TaxiAutoCommand autoTaxi,
        TaxiCommand taxi,
        AirportGroundLayout? groundLayout,
        TaxiCoreOptions options
    )
    {
        if ((!IsStandPrefix(autoTaxi.DestinationParking)) || (!aircraft.IsOnGround) || (groundLayout is null))
        {
            return TryTaxiCore(aircraft, taxi, groundLayout, options);
        }

        (TaxiCommand toStand, CommandResult? refusal) = ResolveStandPrefix(aircraft, taxi, groundLayout, options);
        if (refusal is not null)
        {
            return refusal;
        }

        CommandResult result = TryTaxiCore(aircraft, toStand, groundLayout, options);
        return result.Success ? result with { EffectiveCommand = autoTaxi with { DestinationParking = toStand.DestinationParking } } : result;
    }

    /// <summary>What an <c>RTAXI</c> is refused with when the aircraft holds no taxi route.</summary>
    internal const string ReRouteNotClearedRefusal = "RTAXI rejected: not cleared to taxi; use TAXI";

    /// <summary>What an <c>RTAXI</c> is refused with when the route it would re-route names no destination.</summary>
    internal const string ReRouteNoDestinationRefusal =
        "RTAXI rejected: route has no destination to keep; give one with TAXI <path> <runway/@gate/$spot>";

    /// <summary>
    /// The destination an <c>RTAXI</c> keeps from the aircraft's taxi route: its runway (the runway of the route's
    /// <see cref="HoldShortReason.DestinationRunway"/> hold), its parking stand or its spot. Exactly one is set.
    /// </summary>
    private sealed record KeptTaxiDestination(string? Runway, string? Parking, string? Spot)
    {
        /// <summary>
        /// The node of the route's runway entry (its <see cref="HoldShortReason.DestinationRunway"/> hold);
        /// null for a stand or spot.
        /// </summary>
        public int? EntryNodeId { get; private init; }

        /// <summary>The destination as TAXI writes it: <c>28L</c>, <c>@B9</c>, <c>$7A</c>.</summary>
        public string Display =>
            (Runway is { } runway) ? RunwayIdentifier.ToDisplayDesignator(runway)
            : (Parking is { } parking) ? $"@{parking}"
            : $"${Spot}";

        /// <summary>The destination <paramref name="route"/> ends at, or null when it names none.</summary>
        public static KeptTaxiDestination? Of(TaxiRoute route)
        {
            if (route.DestinationParking is { } parking)
            {
                return new KeptTaxiDestination(null, parking, null);
            }

            if (route.DestinationSpot is { } spot)
            {
                return new KeptTaxiDestination(null, null, spot);
            }

            // Held at a full parking area's ramp edge: @GATE re-resolves the area from the remarks, cutting again while it is full.
            if (route.DestinationParkingArea is not null)
            {
                return new KeptTaxiDestination(null, RemarkGateAlias, null);
            }

            return (DestinationRunwayHold(route) is { TargetName: { } runway } entry)
                ? new KeptTaxiDestination(runway, null, null) { EntryNodeId = entry.NodeId }
                : null;
        }
    }

    /// <summary>The <see cref="HoldShortReason.DestinationRunway"/> hold of <paramref name="route"/>, or null when it has none.</summary>
    private static HoldShortPoint? DestinationRunwayHold(TaxiRoute route) =>
        route.HoldShortPoints.FirstOrDefault(h => (h.Reason == HoldShortReason.DestinationRunway) && (h.TargetName is not null));

    /// <summary>
    /// <c>RTAXI &lt;path&gt;</c>: a re-route that keeps the destination of the aircraft's taxi route. Builds the TAXI a controller
    /// would have typed — the RTAXI's path, HS, CROSS and EXP with the kept runway, stand or spot, and NODEL kept — and runs it
    /// through <see cref="TryTaxi(AircraftState, TaxiCommand, AirportGroundLayout?, TaxiDispatch)"/>, so routing, the
    /// replace-plan rule, warnings and the readback are TAXI's own. A takeoff or line-up clearance stored on the old route is
    /// kept when the new route reaches the same runway entry, and voided with a warning when it does not.
    /// </summary>
    /// <param name="aircraft">The aircraft re-routed.</param>
    /// <param name="reRoute">The command as issued.</param>
    /// <param name="groundLayout">The airport ground layout, or null when the aircraft has none.</param>
    /// <param name="dispatch">How the RTAXI reached the handler.</param>
    internal static CommandResult TryReRouteTaxi(
        AircraftState aircraft,
        ReRouteTaxiCommand reRoute,
        AirportGroundLayout? groundLayout,
        TaxiDispatch dispatch
    )
    {
        if (ReRouteKeptDestination(aircraft, reRoute.Route, out string? refusal) is not { } kept)
        {
            return CommandDispatcher.OperatorGuidanceRefusal(refusal ?? ReRouteNotClearedRefusal);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryReRouteTaxiKeepsDestination(aircraft.Callsign, kept.Display);
        }

        var stored = new StoredDepartureClearance(aircraft.Phases?.DepartureClearance, aircraft.Procedure.DepartureRunway, kept.EntryNodeId);
        TaxiCommand typed = reRoute.Route;
        var taxi = new TaxiCommand(
            typed.Path,
            typed.HoldShorts,
            typed.Expedite,
            kept.Runway,
            typed.NoDelete || aircraft.Ground.NoDeleteRequested,
            kept.Parking,
            typed.CrossRunways,
            kept.Spot,
            typed.PathTurnHints
        );

        // A hold at a bar of a runway the new route still crosses stays held until CROSS: no implicit crossing is carried from it.
        // One a CROSS in this block has already released carries as it does for a TAXI (HoldIsCleared).
        TaxiCoreOptions options = TaxiCoreOptions.For(dispatch, isTaxiAuto: false) with
        {
            KeepsHeldCrossing = true,
            KeepsStoredDepartureClearance = true,
        };
        CommandResult result = TryTaxiCore(aircraft, taxi, groundLayout, options);
        if (!result.Success)
        {
            // As a failed TAXI leaves it: no phase list, not the empty one the dispatcher kept the stored clearance on.
            if (aircraft.Phases is { CurrentPhase: null, Phases.Count: 0 })
            {
                aircraft.Phases = null;
            }

            return result;
        }

        CarryStoredDepartureClearance(aircraft, stored);
        return result with { ReRouteAppliedAs = taxi };
    }

    /// <summary>
    /// The destination an <c>RTAXI</c> of <paramref name="typed"/> keeps for <paramref name="aircraft"/>, or null with the
    /// <paramref name="refusal"/> when there is no taxi route, it names no destination, the taxi is complete, or the RTAXI names a
    /// different destination.
    /// </summary>
    private static KeptTaxiDestination? ReRouteKeptDestination(AircraftState aircraft, TaxiCommand typed, out string? refusal)
    {
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        KeptTaxiDestination? kept = (route is null) ? null : KeptTaxiDestination.Of(route);
        refusal =
            (route is null) ? ReRouteNotClearedRefusal
            : (kept is null) ? ReRouteNoDestinationRefusal
            : (route.IsComplete && (route.DestinationParkingArea is null)) ? $"RTAXI rejected: taxi to {kept.Display} complete; use TAXI"
            : DifferentDestinationRefusal(kept, typed);
        if (refusal is null)
        {
            return kept;
        }

        Log.TryReRouteTaxiRefused(aircraft.Callsign, refusal);
        return null;
    }

    /// <summary>
    /// A takeoff or line-up clearance stored on the route an <c>RTAXI</c> replaces, the runway it was issued for, and the node of
    /// that route's runway entry (its <see cref="HoldShortReason.DestinationRunway"/> hold); each null when there is none.
    /// </summary>
    private sealed record StoredDepartureClearance(DepartureClearanceInfo? Clearance, string? Runway, int? EntryNodeId);

    /// <summary>
    /// The refusal for a trailing destination <paramref name="typed"/> names that is not the <paramref name="kept"/> one, or null when
    /// it names none or the same one (a redundant restatement).
    /// </summary>
    private static string? DifferentDestinationRefusal(KeptTaxiDestination kept, TaxiCommand typed)
    {
        string? named =
            (typed.DestinationRunway is { } runway) ? RunwayIdentifier.ToDisplayDesignator(runway)
            : (typed.DestinationParking is { } parking) ? $"@{parking}"
            : (typed.DestinationSpot is { } spot) ? $"${spot}"
            : null;
        if ((named is null) || NamesKeptDestination(kept, typed))
        {
            return null;
        }

        string path = string.Join(" ", typed.Path);
        return ((kept.Runway is not null) && (typed.DestinationRunway is not null))
            ? $"RTAXI keeps runway {kept.Display}; use TAXI {path} {named} to change the runway"
            : $"RTAXI keeps {kept.Display}; use TAXI {path} {named} to change the destination";
    }

    /// <summary>Whether the trailing destination of <paramref name="typed"/> is the <paramref name="kept"/> one.</summary>
    private static bool NamesKeptDestination(KeptTaxiDestination kept, TaxiCommand typed)
    {
        if ((kept.Runway is { } runway) && (typed.DestinationRunway is { } typedRunway))
        {
            return HoldShortAnnotator.TargetMatches(runway, typedRunway);
        }

        return ((kept.Parking is not null) && string.Equals(kept.Parking, typed.DestinationParking, StringComparison.OrdinalIgnoreCase))
            || ((kept.Spot is not null) && string.Equals(kept.Spot, typed.DestinationSpot, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// After an <c>RTAXI</c> installed its route: the takeoff or line-up clearance <paramref name="stored"/> on the old route is put back
    /// when the new route's runway entry (its <see cref="HoldShortReason.DestinationRunway"/> hold) is the old one's
    /// (<see cref="StoredDepartureClearance.EntryNodeId"/>), and is otherwise void, with a warning naming the runway it was issued for.
    /// </summary>
    private static void CarryStoredDepartureClearance(AircraftState aircraft, StoredDepartureClearance stored)
    {
        if ((stored.Clearance is not { } clearance) || (aircraft.Phases is not { } phases))
        {
            return;
        }

        int? entryNodeId = (aircraft.Ground.AssignedTaxiRoute is { } route) ? DestinationRunwayHold(route)?.NodeId : null;
        if ((stored.EntryNodeId is not null) && (entryNodeId == stored.EntryNodeId))
        {
            phases.DepartureClearance = clearance;
            Log.TryReRouteTaxiSameEntryNodeStoredKept(aircraft.Callsign, entryNodeId, clearance.Type);
            return;
        }

        string kind = (clearance.Type == ClearanceType.LineUpAndWait) ? "line up and wait" : "takeoff";
        string runway = (stored.Runway is { } issuedFor) ? RunwayIdentifier.ToDisplayDesignator(issuedFor) : "(unknown)";
        string warning =
            $"RTAXI reaches runway {runway} at a different entry: the {kind} clearance issued for {runway} is void and must be re-issued";
        aircraft.PendingWarnings.Add(warning);
        Log.TryReRouteTaxi(aircraft.Callsign, warning);
    }

    /// <summary>
    /// Resolves the cleared path from the first start that resolves. A candidate that fails leaves the as-cleared
    /// command and its failure in place, so the readback and every recovery after it see the clearance as issued.
    /// </summary>
    private static StartResolution ResolveFromBestStart(
        TaxiingOn aircraftAt,
        TaxiCommand asCleared,
        TaxiCommand? heldShortPrepend,
        TaxiCommand? currentTaxiwayPrepend,
        TaxiRouteResolver resolve
    )
    {
        (string callsign, AirportGroundLayout layout) = aircraftAt;

        // The controller clears a continuation ("TAXI E") without re-naming the taxiway the aircraft is on, so the
        // path is resolved from the first of these that resolves:
        //   1. the taxiway the aircraft holds short of, prepended — holding short of K on B, "TAXI A" means
        //      "K A", never back along B to some other B/A junction (#455). Only when its leg turns onto that
        //      taxiway and follows it to the first junction with the first cleared one, holding short of no runway,
        //      crossing none and never reversing (HeldShortLegRejection);
        //   2. the path as cleared, bridging from the start node onto its first taxiway;
        //   3. only when that fails, the taxiway the aircraft occupies prepended. Prepending it unconditionally
        //      forced the entry onto the first cleared taxiway through a junction the two share, whichever way
        //      that entry then had to go: THY9WC on B, "TAXI A F 28L" became "B A F", entered A southbound and
        //      U-turned across 01L/19R where the as-cleared route took B1 (#457).
        if (heldShortPrepend is not null)
        {
            TaxiRoute? heldShortRoute = resolve(heldShortPrepend, out PathfindingFailure? heldShortFailure);
            string? rejection = heldShortRoute is null
                ? (heldShortFailure?.HumanMessage ?? "no route")
                : HeldShortLegRejection(layout, heldShortRoute, heldShortPrepend.Path[1]);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.TryTaxiHoldingShortOfPath(
                    callsign,
                    heldShortPrepend.Path[0],
                    string.Join(" ", heldShortPrepend.Path),
                    rejection is null ? "resolved" : $"not taken — {rejection}"
                );
            }
            if (rejection is null)
            {
                return new StartResolution(heldShortPrepend, heldShortRoute, heldShortFailure);
            }
        }

        TaxiRoute? route = resolve(asCleared, out PathfindingFailure? failure);
        if ((route is not null) || (currentTaxiwayPrepend is null))
        {
            return new StartResolution(asCleared, route, failure);
        }

        TaxiRoute? prepended = resolve(currentTaxiwayPrepend, out PathfindingFailure? prependFailure);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TryTaxiAsClearedPathFailedCurrent(
                callsign,
                failure?.HumanMessage ?? "no route",
                string.Join(" ", currentTaxiwayPrepend.Path),
                prepended is null ? "did not resolve either" : "resolved"
            );
        }
        return prepended is null
            ? new StartResolution(asCleared, null, failure)
            : new StartResolution(currentTaxiwayPrepend, prepended, prependFailure);
    }

    /// <summary>
    /// Why the route of a held-short prepend is not the plain turn onto the taxiway held short of, or null when it is.
    /// Its leg up to <paramref name="firstCleared"/> must join it at the first junction of the two the leg reaches, hold
    /// short of no runway, cross none, and never reverse — including the turn onto <paramref name="firstCleared"/>.
    /// </summary>
    private static string? HeldShortLegRejection(AirportGroundLayout layout, TaxiRoute route, string firstCleared)
    {
        if (HeldShortLegEnd(route, firstCleared) is not { } joinIndex)
        {
            return $"never joins {firstCleared}";
        }

        List<TaxiRouteSegment> leg = route.Segments.GetRange(0, joinIndex);
        int lastTurnIndex = Math.Min(joinIndex, route.Segments.Count - 1);
        return ReversalUpTo(route.Segments, lastTurnIndex) ?? RunwayOnLeg(layout, route, leg) ?? PassedJunctionOnLeg(leg, firstCleared);
    }

    /// <summary>
    /// The index of the first segment on <paramref name="firstCleared"/>; the segment count when the route ends at a
    /// junction with it without entering it, or held short of it where a clearance with no destination ends; null when it
    /// does neither.
    /// </summary>
    private static int? HeldShortLegEnd(TaxiRoute route, string firstCleared)
    {
        int joinIndex = route.Segments.FindIndex(s => s.Edge.Edge.MatchesTaxiway(firstCleared));
        if (joinIndex >= 0)
        {
            return joinIndex;
        }

        if (route.Segments.Count == 0)
        {
            return null;
        }

        int endNodeId = route.Segments[^1].ToNodeId;
        bool endsAtJunction = route.Segments[^1].Edge.ToNode.Edges.Any(e => e.MatchesTaxiway(firstCleared));
        bool heldShortOfIt = route.HoldShortPoints.Any(h =>
            (h.NodeId == endNodeId)
            && (h.Reason == HoldShortReason.RouteIncomplete)
            && string.Equals(h.TargetName, firstCleared, StringComparison.OrdinalIgnoreCase)
        );
        return (endsAtJunction || heldShortOfIt) ? route.Segments.Count : null;
    }

    /// <summary>
    /// Why <paramref name="segments"/> up to <paramref name="lastIndex"/> cannot be a held-short leg because it turns back on itself:
    /// <c>reverses (180°) at node 42</c> for the first turn of <see cref="HeldShortLegReversalDeg"/> or more. Null when none does.
    /// </summary>
    internal static string? ReversalUpTo(List<TaxiRouteSegment> segments, int lastIndex)
    {
        for (int i = 1; i <= lastIndex; i++)
        {
            double turn = GeoMath.AbsBearingDifference(segments[i - 1].Edge.ArrivalBearing, segments[i].Edge.DepartureBearing);
            if (turn >= HeldShortLegReversalDeg)
            {
                return $"reverses ({turn:F0}°) at node {segments[i].FromNodeId}";
            }
        }

        return null;
    }

    /// <summary>
    /// Why <paramref name="leg"/>, the part of <paramref name="route"/> up to the first cleared taxiway, cannot be taken: it reaches a
    /// runway centreline node, crosses a runway on a virtual segment, which touches no such node, or holds short of a runway. Null
    /// when it does none of these.
    /// </summary>
    internal static string? RunwayOnLeg(AirportGroundLayout layout, TaxiRoute route, List<TaxiRouteSegment> leg)
    {
        var legNodeIds = new HashSet<int>();
        foreach (TaxiRouteSegment segment in leg)
        {
            legNodeIds.Add(segment.FromNodeId);
            legNodeIds.Add(segment.ToNodeId);
            if (
                AirportGroundLayout.HasRunwayCenterlineEdge(segment.Edge.ToNode)
                || layout.Runways.Exists(runway => HoldShortAnnotator.VirtualSegmentCrossesRunway(layout, segment, runway.Id))
            )
            {
                return $"crosses a runway at node {segment.ToNodeId}";
            }
        }

        HoldShortPoint? runwayBar = route.HoldShortPoints.FirstOrDefault(h =>
            (h.Reason is HoldShortReason.RunwayCrossing or HoldShortReason.DestinationRunway) && legNodeIds.Contains(h.NodeId)
        );
        return runwayBar is null ? null : $"holds short of runway {runwayBar.TargetName} at node {runwayBar.NodeId}";
    }

    /// <summary>
    /// A junction with <paramref name="firstCleared"/> the leg runs through before the one it turns at. Only straight
    /// edges mark a junction: a fillet's tangent point bears the arc onto <paramref name="firstCleared"/> short of the
    /// junction the leg may still turn at square.
    /// </summary>
    private static string? PassedJunctionOnLeg(List<TaxiRouteSegment> leg, string firstCleared)
    {
        for (int i = 0; i < leg.Count - 1; i++)
        {
            GroundNode node = leg[i].Edge.ToNode;
            if (node.Edges.Any(e => (e is not GroundArc) && e.MatchesTaxiway(firstCleared)))
            {
                return $"passes the {firstCleared} junction at node {node.Id}";
            }
        }

        return null;
    }

    /// <summary>
    /// The taxiway the aircraft holds short of where it stands: the target of the explicit hold-short its
    /// <see cref="HoldingShortPhase"/> is holding at. Null when it is not holding short, or holds short of a
    /// runway or a spot. A runway is recognised by its shape (<c>28L</c>, <c>10L/28R</c>), not by looking it up: the
    /// layout's runway lookup matches one end at a time, so it misses a target naming the whole runway.
    /// </summary>
    public static string? HeldShortTaxiway(AircraftState aircraft)
    {
        if (
            aircraft.Phases?.CurrentPhase
            is not HoldingShortPhase { HoldShort: { Reason: HoldShortReason.ExplicitHoldShort, TargetName: { Length: > 0 } target } }
        )
        {
            return null;
        }

        bool isRunway = (RunwayArgument.TryParse(target) is not null) || target.Contains('/');
        return (HoldShortTarget.IsSpotTargetName(target) || isRunway) ? null : target;
    }

    /// <summary>
    /// The taxiways a route resolution starts from: the one the aircraft occupies, counted as named, and the same taxiway
    /// again as the implied lead of the clearance resolved when the handler put it in front of a clearance that did not name
    /// it first (<see cref="CurrentTaxiwayPrepend"/>).
    /// </summary>
    /// <param name="Occupied">The taxiway the aircraft occupies, or null.</param>
    /// <param name="ImpliedLead">The occupied taxiway when it leads the resolved clearance only by the handler's prepend, else null.</param>
    private sealed record StartTaxiways(string? Occupied, string? ImpliedLead);

    /// <summary>Where a route resolution starts the aircraft: its heading, its pose, and the taxiways it starts from.</summary>
    /// <param name="StartHeadingTrueDeg">The aircraft's true heading, degrees.</param>
    /// <param name="StartPose">The aircraft's pose as the resolution starts it.</param>
    /// <param name="StartTaxiways">The taxiways the resolution starts from.</param>
    private sealed record StartContext(double StartHeadingTrueDeg, StartPose StartPose, StartTaxiways StartTaxiways);

    private static StartTaxiways StartTaxiwaysOf(TaxiCommand command, TaxiCommand asCleared, string? occupiedTaxiway)
    {
        bool prepended =
            (occupiedTaxiway is not null)
            && (command.Path.Count > 0)
            && command.Path[0].Equals(occupiedTaxiway, StringComparison.OrdinalIgnoreCase)
            && ((asCleared.Path.Count == 0) || !asCleared.Path[0].Equals(occupiedTaxiway, StringComparison.OrdinalIgnoreCase));
        return new StartTaxiways(occupiedTaxiway, prepended ? occupiedTaxiway : null);
    }

    /// <summary>
    /// The taxiway the aircraft occupies, prepended to the cleared path — the fallback start when the path as
    /// cleared does not resolve. Null unless the start node lies on <see cref="AircraftGroundOps.CurrentTaxiway"/>
    /// (a stale value never injects a phantom leg) and that taxiway joins the first cleared one.
    /// </summary>
    private static TaxiCommand? CurrentTaxiwayPrepend(AirportGroundLayout groundLayout, string? occupiedTaxiway, TaxiCommand taxi) =>
        occupiedTaxiway is null ? null : PrependTaxiwayJoiningPath(groundLayout, taxi, occupiedTaxiway);

    /// <summary>
    /// The TAXI readback's taxiway filter: the clearance as issued, so a taxiway is named only when the clearance
    /// named it or the aircraft occupies it. A path of node references alone (a drawn route) names nothing, so
    /// every taxiway it drives is shown.
    /// </summary>
    private static Func<string, bool> ReadbackTaxiwayFilter(IReadOnlyList<string> path, string? occupiedTaxiway)
    {
        HashSet<string> named = ClearanceTaxiwayNames(path, occupiedTaxiway);
        return path.All(t => t.StartsWith('#')) ? static _ => true : named.Contains;
    }

    private static HashSet<string> ClearanceTaxiwayNames(IReadOnlyList<string> path, string? occupiedTaxiway)
    {
        var named = new HashSet<string>(path.Where(t => !t.StartsWith('#')), StringComparer.OrdinalIgnoreCase);
        if (occupiedTaxiway is not null)
        {
            named.Add(occupiedTaxiway);
        }

        return named;
    }

    /// <summary>
    /// Warn about each movement-area taxiway the route drives that the clearance did not name (and the readback
    /// therefore leaves out), in the materialiser's words (<c>taxiing via X — not in the route issued</c>). Ramp
    /// taxilanes and RAMP are nonmovement area and stay silent; junction arcs, runway centerlines and free-space
    /// legs are not a taxiway driven; the taxiway the aircraft occupies counts as named. A taxiway another warning
    /// already names (the resolver's connector notices, or this warning itself) is not warned again, and neither is
    /// any of <paramref name="implied"/>, the taxiways the clearance implies (the runway-entry connector, the gate's or
    /// spot's short lead-in) or of the route's <see cref="TaxiRoute.ImpliedLanes"/>, which carry their own note. A drawn
    /// route of node references alone names no taxiway, so it is not checked; a clearance naming no taxiway at all (a bare
    /// <c>TAXI @B2</c>) names none of those it drives, so each is warned.
    /// </summary>
    private static void WarnUnclearedMovementAreaTaxiways(
        TaxiRoute route,
        AirportGroundLayout groundLayout,
        List<string> path,
        string? occupiedTaxiway,
        IEnumerable<string?> implied
    )
    {
        if ((path.Count > 0) && path.All(t => t.StartsWith('#')))
        {
            return;
        }

        var classification = MovementAreaClassification.For(groundLayout);
        HashSet<string> named = ClearanceTaxiwayNames(path, occupiedTaxiway);
        named.UnionWith(implied.OfType<string>());
        named.UnionWith(route.ImpliedLanes);

        IEnumerable<string> driven = route
            .Segments.Select(s => s.Edge.Edge)
            .Where(IsTaxiwayDriven)
            .SelectMany(SegmentExpander.EdgeNames)
            .Where(name => SegmentExpander.IsUnclearedMovementAreaName(name, named, classification));
        foreach (string name in driven)
        {
            if (!route.Warnings.Any(w => NamesTaxiway(w, name)))
            {
                route.Warnings.Add(RouteMaterialiser.NotInRouteIssuedWarning(name));
            }
        }
    }

    /// <summary>An edge that drives a taxiway: not a junction arc between two, a runway centreline, or a free-space leg.</summary>
    private static bool IsTaxiwayDriven(IGroundEdge edge) =>
        (edge is not GroundArc { TaxiwayNames.Length: >= 2 }) && !edge.IsRunwayCenterline && !VirtualNode.IsVirtualEdge(edge);

    /// <summary>
    /// The TAXI readback: the clearance as issued. Lanes and taxiways the driven path adds are left out, and a
    /// movement-area taxiway among them is warned instead (<see cref="WarnUnclearedMovementAreaTaxiways"/>) — except the
    /// implied ones, the runway-entry connector and the gate's or spot's short lead-in, which are driven silently, so the
    /// resolver's own warning about the lead-in is withdrawn too. The one-way lanes the resolver implied
    /// (<see cref="TaxiRoute.ImpliedLanes"/>, SFO <c>TAXI T A @B2</c> entering on M1) are named, since the aircraft drives a
    /// lane the clearance left out. A route that ends short of its destination has no lead-in. A TAXIAUTO carries no
    /// advisory (<see cref="TaxiReadbackInputs.AdviseUnclearedTaxiways"/>). The taxiway of the exit a rollout TAXI implies is driven
    /// silently (<see cref="TaxiReadbackInputs.ImpliedExitTaxiway"/>), and left out of the via list where the route leads with it —
    /// its first leg naming it (<see cref="TaxiReadbackInputs.ExitClauseTaxiway"/>, <see cref="IsImpliedExitTaxiway"/>) — a later leg
    /// naming it stays.
    /// </summary>
    private static string BuildTaxiReadback(TaxiRoute route, AirportGroundLayout layout, TaxiCommand taxi, TaxiReadbackInputs inputs)
    {
        string? occupiedTaxiway = inputs.OccupiedTaxiway;
        string? impliedLeadIn = inputs.EndsShort ? null : ImpliedDestinationLeadIn(route, layout, taxi, occupiedTaxiway);
        if (impliedLeadIn is not null)
        {
            route.Warnings.RemoveAll(w => w == RouteMaterialiser.NotInRouteIssuedWarning(impliedLeadIn));
        }

        if (inputs.AdviseUnclearedTaxiways)
        {
            WarnUnclearedMovementAreaTaxiways(
                route,
                layout,
                taxi.Path,
                occupiedTaxiway,
                [ImpliedRunwayEntryConnector(layout, route, taxi), impliedLeadIn, inputs.ImpliedExitTaxiway]
            );
        }

        Func<string, bool> issued = ReadbackTaxiwayFilter(taxi.Path, occupiedTaxiway);
        bool firstTaxiway = true;
        bool Named(string taxiway)
        {
            bool isLeading = firstTaxiway;
            firstTaxiway = false;
            return !(isLeading && IsImpliedExitTaxiway(taxiway, inputs.ExitClauseTaxiway))
                && (issued(taxiway) || route.ImpliedLanes.Contains(taxiway, StringComparer.OrdinalIgnoreCase));
        }
        IReadOnlyList<string> beyondRoute = inputs.EndsShort ? [] : IssuedTaxiwaysBeyondRoute(route, layout, taxi.Path);
        var summary = new TaxiRoute.SummaryOptions(BuildTurnHintMap(taxi), taxi.Path, Named, beyondRoute, taxi.Expedite)
        {
            StandingRunway = inputs.StandingRunway,
        };
        return $"Taxi via {route.ToSummary(summary)}";
    }

    /// <summary>
    /// The issued taxiways after the last one the route drives: a clearance with no destination ends at the junction
    /// where the last taxiways of the path begin (<c>TAXI TE T U</c> stops where TE meets T and U), and the readback still
    /// names them as issued. Node references and runways are not taxiways; a route that drives none of the path's taxiways
    /// has nothing to anchor the tail on and gets none.
    /// </summary>
    private static List<string> IssuedTaxiwaysBeyondRoute(TaxiRoute route, AirportGroundLayout layout, IReadOnlyList<string> path)
    {
        var taxiways = path.Where(t => !t.StartsWith('#') && layout.Edges.Any(e => !e.IsRunwayCenterline && e.MatchesTaxiway(t))).ToList();
        int lastDriven = taxiways.FindLastIndex(t => route.Segments.Any(s => s.Edge.Edge.MatchesTaxiway(t)));
        return lastDriven < 0 ? [] : taxiways[(lastDriven + 1)..];
    }

    /// <summary>
    /// Whether <paramref name="taxiway"/> is the exit taxiway a rollout TAXI leads with: the drop rule the controller echo and the
    /// pilot readback (<see cref="WithoutTaxiway"/>) share, each applying it at its own leading position — the echo at the route's
    /// first leg, the readback at the clearance's first token (<see cref="LeadingExitTaxiway"/>) — so a later mention of the same
    /// taxiway stays in both.
    /// </summary>
    private static bool IsImpliedExitTaxiway(string taxiway, string? exitTaxiway) =>
        (exitTaxiway is not null) && string.Equals(taxiway, exitTaxiway, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The clearance's leading token when it names the exit taxiway (<see cref="IsImpliedExitTaxiway"/>): the one segment the pilot
    /// readback leaves out, as the controller echo leaves out the route's leading one. Null when the exit taxiway is anywhere but
    /// the path's first segment — the clearance is unchanged then.
    /// </summary>
    internal static string? LeadingExitTaxiway(IReadOnlyList<string> path, string? exitTaxiway) =>
        ((path.Count > 0) && IsImpliedExitTaxiway(path[0], exitTaxiway)) ? path[0] : null;

    /// <summary>
    /// Why an unresolved TAXI is refused: the missing link the start needs (with the resolver's own reason alongside
    /// when it has one), else the resolver's reason, else the path that did not resolve.
    /// </summary>
    private static string UnresolvedTaxiMessage(string? missingLinkRefusal, string? failReason, TaxiCommand taxi) =>
        (missingLinkRefusal, failReason) switch
        {
            ({ } refusal, { } reason) => $"{refusal} ({reason})",
            ({ } refusal, null) => refusal,
            (null, { } reason) => reason,
            _ => $"Cannot resolve taxi route: {string.Join(" ", taxi.Path)}",
        };

    /// <summary>
    /// The runway-entry connector a runway clearance implies: the numbered variant of the clearance's last taxiway
    /// that the resolver extends onto to reach the cleared runway's bar (OAK <c>TAXI U W RWY 30</c> ends on W1). It
    /// is recognised by the resolver's own choice (<see cref="SegmentExpander.IsNumberedVariant"/> of the last
    /// cleared taxiway) on the route's final straight taxiway segment, when the route ends holding short of its
    /// destination runway, and only at the approach end of the assigned runway direction
    /// (<see cref="IsApproachEndBar"/>; 7110.65 §3-7-2.b NOTE): a connector onto a mid-runway or far-end entry is
    /// not implied and is warned as an uncleared taxiway like any other. Null for any other route, and for a
    /// connector the gate refuses.
    /// </summary>
    private static string? ImpliedRunwayEntryConnector(AirportGroundLayout layout, TaxiRoute route, TaxiCommand taxi)
    {
        if ((taxi.DestinationRunway is null) || !route.HoldShortPoints.Any(h => h.Reason == HoldShortReason.DestinationRunway))
        {
            return null;
        }

        string? lastCleared = taxi.Path.LastOrDefault(t => !t.StartsWith('#'));
        TaxiRouteSegment? lastStraight = route.Segments.LastOrDefault(s =>
            (s.Edge.Edge is not GroundArc) && !s.Edge.Edge.IsRunwayCenterline && !VirtualNode.IsVirtualEdge(s.Edge.Edge)
        );
        if ((lastCleared is null) || (lastStraight is null) || !SegmentExpander.IsNumberedVariant(lastStraight.TaxiwayName, lastCleared))
        {
            return null;
        }

        string variant = lastStraight.TaxiwayName;
        int barId = route.HoldShortPoints.First(h => h.Reason == HoldShortReason.DestinationRunway).NodeId;
        if (!layout.Nodes.TryGetValue(barId, out GroundNode? bar))
        {
            return variant;
        }

        switch (IsApproachEndBar(layout, taxi.DestinationRunway, bar))
        {
            case false:
                return null;
            case null:
                Log.TryTaxiImpliedConnectorRunwayHasNo(variant, taxi.DestinationRunway);
                return variant;
            default:
                return variant;
        }
    }

    /// <summary>
    /// How far along the runway past the bar nearest the threshold a hold-short bar still counts as the full-length
    /// entry — the band <see cref="RouteMaterialiser.OrderFullLengthLineupBars"/> builds. Its constant is private and
    /// its file is precompute-hashed, so it is repeated here rather than shared.
    /// </summary>
    private const double ApproachEndBandFt = 200.0;

    /// <summary>
    /// Whether <paramref name="bar"/> serves as the approach-end (full-length) entry of <paramref name="runwayId"/>:
    /// measured along the runway axis from the threshold, as <see cref="RouteMaterialiser.OrderFullLengthLineupBars"/>
    /// measures it, so the bar's sideways offset from the centreline never counts against it. Null when nav data
    /// cannot resolve the runway, or the runway has no hold-short bar, and the caller keeps its permissive answer.
    /// </summary>
    private static bool? IsApproachEndBar(AirportGroundLayout layout, string runwayId, GroundNode bar)
    {
        RunwayInfo? runway = NavigationDatabase.InstanceOrNull?.GetRunway(layout.AirportId, runwayId);
        if (runway is null)
        {
            return null;
        }

        List<GroundNode> bars = layout.GetRunwayHoldShortNodes(runwayId);
        if (bars.Count == 0)
        {
            return null;
        }

        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var farEnd = new LatLon(runway.EndLatitude, runway.EndLongitude);
        var heading = new TrueHeading(GeoMath.BearingTo(threshold, farEnd));
        double firstEntryFt = bars.Min(node => AlongRunwayFt(node.Position, threshold, heading));
        return AlongRunwayFt(bar.Position, threshold, heading) <= (firstEntryFt + ApproachEndBandFt);
    }

    private static double AlongRunwayFt(LatLon position, LatLon threshold, TrueHeading heading) =>
        GeoMath.AlongTrackDistanceNm(position, threshold, heading) * GeoMath.FeetPerNm;

    /// <summary>
    /// The gate's or spot's lead-in taxiway the clearance implies (<see cref="SegmentExpander.ImpliedDestinationLeadIn"/>:
    /// OAK <c>TAXI G @SIG1</c> ends on 635 ft of D), judged on the route as the resolver built it. Null for a runway or
    /// destination-less clearance. The caller skips it for a route held short of a missing taxiway.
    /// </summary>
    private static string? ImpliedDestinationLeadIn(TaxiRoute route, AirportGroundLayout groundLayout, TaxiCommand taxi, string? occupiedTaxiway)
    {
        var classification = MovementAreaClassification.For(groundLayout);
        HashSet<string> named = ClearanceTaxiwayNames(taxi.Path, occupiedTaxiway);
        return SegmentExpander.ImpliedDestinationLeadIn(
            [.. route.Segments.Select(s => s.Edge.Edge)],
            taxi.DestinationParking,
            taxi.DestinationSpot,
            name => SegmentExpander.IsUnclearedMovementAreaName(name, named, classification)
        );
    }

    /// <summary><paramref name="text"/> mentions <paramref name="taxiway"/> as a whole token (<c>A1</c> is not in <c>A10</c>).</summary>
    private static bool NamesTaxiway(string text, string taxiway) =>
        Regex.IsMatch(text, $@"(?<![A-Za-z0-9]){Regex.Escape(taxiway)}(?![A-Za-z0-9])", RegexOptions.IgnoreCase);

    /// <summary>
    /// The taxiway the aircraft occupies: <see cref="AircraftGroundOps.CurrentTaxiway"/> when the start node lies on it
    /// (a stale value — the aircraft has since left that taxiway — never counts as the taxiway it stands on), else the
    /// taxiway whose line the aircraft's position projects onto, within <see cref="RampLaneReposition.CurrentLaneMaxFt"/>:
    /// an aircraft standing on pavement whose current taxiway was never set still occupies it (issue #454). An aircraft on
    /// a stand (its start node is the parking node, or it is still recorded as parked) occupies no taxiway, however
    /// close the stand sits to one.
    ///
    /// <para>The projection is the ground code's own nearest-edge lookup, so fillet arcs, runway centerlines and RAMP
    /// edges are not candidates; an edge whose name is blank is no taxiway, and a ramp taxilane is no taxiway the
    /// controller cleared — an aircraft standing on one (a spot or stand whose nearest edge is the lane hanging off it)
    /// occupies nothing, and the clearance's own route is left to resolve as it always did. A virtual start node — one
    /// not in the layout graph — lies on a layout edge, and the projection names that edge.</para>
    /// </summary>
    private static string? OccupiedTaxiway(AircraftState aircraft, GroundNode startNode, AirportGroundLayout groundLayout)
    {
        bool onStand = (startNode.Type is GroundNodeType.Parking) || (aircraft.Ground.ParkingSpot is not null);
        if (!onStand && (MovementTaxiwayLookup.MidEdge(groundLayout, aircraft.Position) is { } midEdgeTaxiway))
        {
            return midEdgeTaxiway;
        }

        if ((aircraft.Ground.CurrentTaxiway is { Length: > 0 } currentTwy) && startNode.Edges.Any(e => e.MatchesTaxiway(currentTwy)))
        {
            return currentTwy;
        }

        return onStand ? null : MovementTaxiwayLookup.Nearest(groundLayout, aircraft.Position);
    }

    /// <summary>
    /// <paramref name="taxi"/> with <paramref name="taxiway"/> put in front of its path, or null when the path is
    /// empty, already starts with it, or the two taxiways share no direct junction node. When they meet only across
    /// a runway (SFO M↔H across 01L/19R, zero shared nodes) a prepend would re-route the crossing through a
    /// named-junction search instead of the runway-crossing bridge, so that case is left to the bridge.
    /// </summary>
    private static TaxiCommand? PrependTaxiwayJoiningPath(AirportGroundLayout groundLayout, TaxiCommand taxi, string taxiway)
    {
        if (
            (taxi.Path.Count == 0)
            || taxi.Path[0].Equals(taxiway, StringComparison.OrdinalIgnoreCase)
            || !SharesDirectJunction(groundLayout, taxiway, taxi.Path[0])
        )
        {
            return null;
        }

        // No hint was given for the prepended taxiway: a null hint keeps PathTurnHints index-aligned with Path, and the
        // controller's hint on the first cleared taxiway becomes the turn from the prepended taxiway onto it.
        return taxi with
        {
            Path = [taxiway, .. taxi.Path],
            PathTurnHints = taxi.PathTurnHints is null ? null : [null, .. taxi.PathTurnHints],
        };
    }

    /// <summary>
    /// True when a single graph node carries edges on both <paramref name="fromTaxiway"/> and
    /// <paramref name="toTaxiway"/> — i.e. the two taxiways meet at a direct junction the explicit
    /// pathfinder can turn through (mirrors <c>SegmentExpander.FindJunctionCandidates</c>). False when
    /// they meet only across a runway (separate "X - RWY" / "Y - RWY" crossing arcs, no shared node),
    /// where prepending a taxiway would mis-route the crossing.
    /// </summary>
    private static bool SharesDirectJunction(AirportGroundLayout groundLayout, string fromTaxiway, string toTaxiway)
    {
        foreach (GroundNode node in groundLayout.GetNodesOnTaxiway(fromTaxiway))
        {
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.MatchesTaxiway(toTaxiway))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Drop the leading node references the aircraft has already taxied past.
    ///
    /// <para>The ground draw tool anchors its node list at the aircraft's position when the controller
    /// <em>starts</em> drawing, so by the time the command is dispatched the aircraft has moved on and
    /// the first few nodes are behind it. Those nodes are unreachable — a taxiing aircraft cannot
    /// reverse, and <see cref="Data.Airport.Pathfinding.GeometricAdmissibility"/> hard-rejects the
    /// ~180° turn — so routing to them makes the search loop a whole block to turn around, once per
    /// stale node (OAK N16390: a 48-node drawn route resolved to 544 segments across ten laps).</para>
    ///
    /// <para>Two exact tests, no geometry: the aircraft is standing on <paramref name="startNode"/>, so
    /// every drawn node up to and including it is behind; and any drawn node the aircraft has already
    /// traversed on its <em>current</em> taxi route is behind whether or not the start node is on the
    /// drawn line. A free-space "is this node behind my nose" test cannot be used — a stopped aircraft's
    /// heading says nothing about where its next clearance goes, which is exactly why
    /// <c>GeometricAdmissibility</c> exempts the first edge.</para>
    ///
    /// <para>Only the <em>leading contiguous run</em> of <c>#NNNN</c> tokens is scanned, and the scan
    /// stops at the first node that is still ahead: a named-taxiway clearance is untouched, and a drawn
    /// route that legitimately loops back past the aircraft later on keeps its tail.</para>
    /// </summary>
    private static TaxiCommand TrimPassedNodeRefPrefix(TaxiResolveInputs inputs, GroundNode startNode, TaxiCommand taxi)
    {
        AircraftState aircraft = inputs.Aircraft;
        int leadingRun = 0;
        while ((leadingRun < taxi.Path.Count) && NodeRefToken.IsNodeReference(taxi.Path[leadingRun]))
        {
            leadingRun++;
        }

        // The aircraft is standing on the start node, so every drawn node up to and including it is
        // behind. First occurrence only — a drawn route that deliberately loops back through the same
        // node later must keep that leg.
        int drop = 0;
        for (int i = 0; i < leadingRun; i++)
        {
            if (NodeRefToken.ParseNodeId(taxi.Path[i]) == startNode.Id)
            {
                drop = i + 1;
                break;
            }
        }

        // Then consume any further leading nodes the aircraft has already driven through on its
        // current route — this is what catches a start node that snapped off the drawn line.
        HashSet<int> passed = PassedRouteNodeIds(aircraft);
        while ((drop < leadingRun) && passed.Contains(NodeRefToken.ParseNodeId(taxi.Path[drop])))
        {
            drop++;
        }

        if (drop == 0)
        {
            return taxi;
        }

        if (Log.IsEnabled(inputs.RouteLogLevel))
        {
            Log.TryTaxiDroppedNodeReferenceSAlready(
                inputs.RouteLogLevel,
                aircraft.Callsign,
                drop,
                string.Join(" ", taxi.Path.Take(drop)),
                drop < taxi.Path.Count ? taxi.Path[drop] : "(empty)"
            );
        }

        return taxi with
        {
            Path = [.. taxi.Path.Skip(drop)],
            PathTurnHints = taxi.PathTurnHints is null ? null : [.. taxi.PathTurnHints.Skip(drop)],
        };
    }

    /// <summary>
    /// Sanity-check a route resolved from a <em>dense</em> node-reference path — every token a node and
    /// every consecutive pair one edge apart, which is what the ground draw tool emits. Such a path
    /// spells out its own geometry, so it must resolve to about one segment per node; a resolution
    /// several times longer did not follow the drawn line but found some other way there, and issuing
    /// it sends the aircraft on a tour of the airport (544 segments for 48 drawn nodes, in the case
    /// this guard was written for). Sparse or hand-typed node paths carry no such size expectation —
    /// two far-apart nodes legitimately resolve to a long route — so they always pass. Segments that start
    /// at a virtual node are not part of the drawn line and are not counted: the free-space approach leg
    /// (<see cref="Data.Airport.TaxiApproachLeg"/>) and the ramp-lane cut legs alike.
    /// </summary>
    internal static bool IsPlausibleNodeRefResolution(AirportGroundLayout groundLayout, TaxiCommand taxi, TaxiRoute route)
    {
        if ((taxi.Path.Count < 2) || !taxi.Path.All(NodeRefToken.IsNodeReference))
        {
            return true;
        }

        for (int i = 0; i < taxi.Path.Count - 1; i++)
        {
            if (!AreNodesAdjacent(groundLayout, NodeRefToken.ParseNodeId(taxi.Path[i]), NodeRefToken.ParseNodeId(taxi.Path[i + 1])))
            {
                return true;
            }
        }

        return route.Segments.Count(s => s.FromNodeId >= 0) <= (taxi.Path.Count * NodeRefSegmentFactor) + NodeRefSegmentSlack;
    }

    /// <summary>True when a single graph edge joins the two nodes.</summary>
    private static bool AreNodesAdjacent(AirportGroundLayout groundLayout, int fromNodeId, int toNodeId)
    {
        if (!groundLayout.Nodes.TryGetValue(fromNodeId, out GroundNode? fromNode))
        {
            return false;
        }

        foreach (IGroundEdge edge in fromNode.Edges)
        {
            if (edge.OtherNode(fromNode).Id == toNodeId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Nodes the aircraft has already driven through on its current taxi route: the route's own start
    /// node plus the endpoint of every segment before the one being traversed. Empty when the aircraft
    /// has no route (a fresh clearance can then only be trimmed by the start-node test).
    /// </summary>
    private static HashSet<int> PassedRouteNodeIds(AircraftState aircraft)
    {
        var passed = new HashSet<int>();
        if (aircraft.Ground.AssignedTaxiRoute is not { Segments.Count: > 0 } route)
        {
            return passed;
        }

        passed.Add(route.Segments[0].FromNodeId);
        for (int i = 0; (i < route.CurrentSegmentIndex) && (i < route.Segments.Count); i++)
        {
            passed.Add(route.Segments[i].ToNodeId);
        }

        return passed;
    }

    /// <summary>
    /// Map each cleared taxiway the controller prefixed with a <c>&gt;</c>/<c>&lt;</c> turn glyph to its
    /// <see cref="TurnDirection"/>, keyed by taxiway name, for echoing the turn in the response summary
    /// (e.g. "right on J"). Null when the command carries no turn hint.
    /// </summary>
    private static Dictionary<string, TurnDirection>? BuildTurnHintMap(TaxiCommand taxi)
    {
        if (taxi.PathTurnHints is not { } hints)
        {
            return null;
        }

        Dictionary<string, TurnDirection>? map = null;
        for (int i = 0; (i < taxi.Path.Count) && (i < hints.Count); i++)
        {
            if (hints[i] is { } dir)
            {
                map ??= new Dictionary<string, TurnDirection>(StringComparer.OrdinalIgnoreCase);
                map[taxi.Path[i]] = dir;
            }
        }

        return map;
    }

    private static TaxiRoute? ResolveStandardRoute(
        TaxiResolveInputs inputs,
        GroundNode startNode,
        TaxiCommand taxi,
        StartContext start,
        out PathfindingFailure? failure
    )
    {
        AirportGroundLayout groundLayout = inputs.Layout;
        AircraftCategory category = inputs.Category;
        WakeTurbulenceData.WakeClass wakeClass = inputs.WakeClass;
        double aircraftLengthFt = inputs.AircraftLengthFt;
        double startHeadingTrueDeg = start.StartHeadingTrueDeg;
        StartPose startPose = start.StartPose;
        StartTaxiways startTaxiways = start.StartTaxiways;

        // Empty path + destination runway → A* to nearest hold-short node
        if (taxi.Path.Count == 0 && taxi.DestinationRunway is not null)
        {
            TaxiRoute? runwayRoute = ResolveRunwayRouteByAStar(
                groundLayout,
                startNode,
                taxi.DestinationRunway,
                out string? runwayReason,
                category,
                wakeClass
            );
            failure = runwayRoute is null ? DestinationFailure(runwayReason ?? $"No route to runway {taxi.DestinationRunway}") : null;
            return runwayRoute;
        }

        // Crossed-runway directional anchor (issue #172 W6): when CROSS <rwy> is the only directional
        // cue (no destination runway / parking / spot), route the named taxiway(s) toward and across
        // the crossed runway and stop just past it. The far-side hold-short becomes the route terminus,
        // which disambiguates the start direction the way a named destination would — without it,
        // "TAXI G CROSS 28R" from a taxiway that crosses two runways can head the wrong way.
        GroundNode? crossAnchor = ResolveCrossedRunwayAnchor(groundLayout, startNode, taxi);

        return TaxiPathfinder.ResolveExplicitPathDetailed(
            groundLayout,
            startNode.Id,
            taxi.Path,
            out failure,
            new ExplicitPathOptions
            {
                OccupiedTaxiway = startTaxiways.Occupied,
                ImpliedLeadTaxiway = startTaxiways.ImpliedLead,
                AircraftLengthFt = aircraftLengthFt,
                ExplicitHoldShorts = taxi.HoldShorts,
                DestinationRunway = taxi.DestinationRunway,

                DestinationHintNode = crossAnchor,
                PathTurnHints = taxi.PathTurnHints,
                StartHeadingTrue = startHeadingTrueDeg,
                StartPose = startPose,
            },
            category,
            wakeClass
        );
    }

    /// <summary>
    /// Resolve the routing anchor for a <c>TAXI &lt;twy...&gt; CROSS &lt;rwy&gt;</c> with no other destination
    /// (issue #172 W6). The anchor is the crossed runway's hold-short on the <b>far side</b> of the start
    /// — the one reached only after crossing the runway — so the explicit pathfinder routes toward and
    /// across the runway and terminates just past it. Returns null (no anchor; legacy behaviour) when there
    /// is a real destination, no <c>CROSS</c> keyword, no named taxiways, or the runway lacks a near/far
    /// hold-short pair on the <b>last</b> named taxiway. The farthest-along crossed runway wins, so a route
    /// that crosses several runways stops just past the last one.
    ///
    /// <para>The anchor is matched against the <em>last</em> named taxiway only. The anchor sets the route
    /// terminus just past the crossed runway, which is correct only when that runway is crossed by the
    /// final leg. When an earlier taxiway crosses the runway and a later taxiway continues past it (e.g.
    /// <c>TAXI C B CROSS 33</c>, where 33 is crossed on C and B continues beyond), terminating at the
    /// runway would truncate the route before the last taxiway is reached. There the route walks through to
    /// the last taxiway's natural terminus and direction is disambiguated by the look-ahead toward the next
    /// named taxiway; the <c>CROSS</c> keyword still clears the runway crossing post-resolution.</para>
    /// </summary>
    private static GroundNode? ResolveCrossedRunwayAnchor(AirportGroundLayout layout, GroundNode startNode, TaxiCommand taxi)
    {
        if (
            taxi.Path.Count == 0
            || taxi.DestinationRunway is not null
            || taxi.DestinationParking is not null
            || taxi.DestinationSpot is not null
            || taxi.CrossRunways is not { Count: > 0 } crossings
        )
        {
            return null;
        }

        string lastTaxiway = taxi.Path[^1];
        for (int i = crossings.Count - 1; i >= 0; i--)
        {
            if (ResolveCrossedRunwayFarSideHoldShort(layout, startNode, lastTaxiway, crossings[i]) is { } anchor)
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.TryTaxiCROSSAnchorsRouteTowardFar(crossings[i], anchor.Id);
                }
                return anchor;
            }
        }

        return null;
    }

    /// <summary>
    /// Find the crossed runway's hold-short on the far side of <paramref name="startNode"/> — the one
    /// reachable only by crossing the runway. Both of the runway's hold-shorts on <paramref name="lastTaxiway"/>
    /// lie on opposite sides of the runway, so the far one is the farther from the start. Returns null when
    /// the runway has fewer than two hold-shorts on the last taxiway (no near/far pair to anchor with —
    /// the runway is not crossed by the route's final leg, so it should not terminate the route).
    /// </summary>
    private static GroundNode? ResolveCrossedRunwayFarSideHoldShort(
        AirportGroundLayout layout,
        GroundNode startNode,
        string lastTaxiway,
        string crossedRunwayId
    )
    {
        var onLast = new List<GroundNode>();
        foreach (GroundNode node in layout.GetRunwayHoldShortNodes(crossedRunwayId))
        {
            if (node.Edges.Any(e => e.MatchesTaxiway(lastTaxiway)))
            {
                onLast.Add(node);
            }
        }

        if (onLast.Count < 2)
        {
            return null;
        }

        return onLast.MaxBy(n => GeoMath.DistanceNm(startNode.Position, n.Position));
    }

    /// <summary>
    /// Bare <c>TAXI &lt;rwy&gt;</c> with no taxiways named: the aircraft must already be at that runway. Anything
    /// else is rejected with a pointer at the two commands that do carry a route, so a mistyped or under-specified
    /// clearance never taxis an aircraft across the airport on a guessed route (issue #393).
    /// </summary>
    private static TaxiRoute? ResolveAdjacentRunwayRoute(
        AirportGroundLayout groundLayout,
        GroundNode startNode,
        AircraftState aircraft,
        string runwayId,
        out string? failReason
    )
    {
        failReason = null;
        string display = RunwayIdentifier.ToDisplayDesignator(runwayId);
        if (groundLayout.GetRunwayHoldShortNodes(runwayId).Count == 0)
        {
            failReason = $"No hold-short nodes for runway {display}";
            return null;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        TaxiRoute? route = TaxiPathfinder.FindAdjacentRunwayRoute(
            groundLayout,
            startNode,
            StartPose.Of(aircraft),
            runwayId,
            category,
            WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category)
        );
        if (route is null)
        {
            string where = aircraft.Ground.CurrentTaxiway is { Length: > 0 } currentTaxiway ? $" (on taxiway {currentTaxiway})" : "";
            failReason =
                $"{aircraft.Callsign} is not at runway {display}{where} — give a taxi route (TAXI <route> {display}) "
                + $"or use TAXIAUTO {display} to auto-route";
            return null;
        }

        Log.TryTaxiBareTAXIResolvedToThe(aircraft.Callsign, display, route.Segments.Count);
        return route;
    }

    private static TaxiRoute? ResolveRunwayRouteByAStar(
        AirportGroundLayout groundLayout,
        GroundNode startNode,
        string runwayId,
        out string? failReason,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        failReason = null;
        List<GroundNode> holdShortNodes = groundLayout.GetRunwayHoldShortNodes(runwayId);
        if (holdShortNodes.Count == 0)
        {
            failReason = $"No hold-short nodes for runway {RunwayIdentifier.ToDisplayDesignator(runwayId)}";
            return null;
        }

        TaxiRoute? route = TaxiPathfinder.FindRunwayRoute(groundLayout, startNode, runwayId, category, wakeClass);
        if (route is null)
        {
            failReason = $"No route to runway {RunwayIdentifier.ToDisplayDesignator(runwayId)} hold-short";
            return null;
        }

        return route;
    }

    /// <summary>
    /// A clearance re-resolved with one cleared taxiway dropped: which one, the command the route was built
    /// from, and the route. <see cref="TryTaxi"/> derives the pilot-readback command from
    /// <see cref="DroppedName"/> so the readback names what could not be taken.
    /// </summary>
    private sealed record DroppedTaxiwayRoute(string DroppedName, TaxiCommand Command, TaxiRoute Route);

    /// <summary>
    /// The first cleared taxiway can be a ramp lane next to the gate that the graph simply does not connect to
    /// it — SFO B20S "TAXI M4 M1 …": M4 only joins M1, so the resolver reports it unreachable although it lies
    /// 404 ft away across the M3 lane, where a tug would push the aircraft. YAAT has no pushback model for a
    /// gate TAXI (the aircraft pivots out instead), so drop that lane, route the rest, and tell the controller.
    /// Guarded to the first taxiway only, the resolver's own "not connected" verdict for that very taxiway,
    /// gate-adjacent range (<see cref="GateAdjacentTaxiwayMaxFt"/>), and no runway between: a taxiway across the
    /// field stays a hard rejection — clearing via pavement the aircraft cannot reach is worse than refusing.
    /// The caller has already established a parking start. Null when the guard fails or the rest does not resolve.
    /// </summary>
    private static DroppedTaxiwayRoute? TryDropGateLeadOut(
        TaxiResolveInputs inputs,
        TaxiCommand taxi,
        PathfindingFailure? failure,
        Func<TaxiCommand, TaxiRoute?> resolve
    )
    {
        AircraftState aircraft = inputs.Aircraft;
        AirportGroundLayout groundLayout = inputs.Layout;
        if (
            taxi.Path.Count < 2
            || taxi.Path[0].StartsWith('#')
            || groundLayout.TryGetRunwayCenterlineName(taxi.Path[0], out _)
            || failure is not { Kind: FailureKind.TaxiwayNotConnected } leadOutFailure
            || !string.Equals(leadOutFailure.InfeasibleTaxiway, taxi.Path[0], StringComparison.OrdinalIgnoreCase)
            || groundLayout.FindNearestNodeOnTaxiway(aircraft.Position, taxi.Path[0], GateAdjacentTaxiwayMaxFt) is not { } leadOutNode
            || groundLayout.RunwayCenterlineBetween(aircraft.Position, leadOutNode.Position)
        )
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.TryTaxiGateLeadOutDropNot(aircraft.Callsign, string.Join(" ", taxi.Path), failure?.Kind, failure?.InfeasibleTaxiway);
            }
            return null;
        }

        string dropped = taxi.Path[0];
        TaxiCommand withoutLeadOut = taxi with
        {
            Path = [.. taxi.Path.Skip(1)],
            PathTurnHints = taxi.PathTurnHints is null ? null : [.. taxi.PathTurnHints.Skip(1)],
        };
        TaxiRoute? route = resolve(withoutLeadOut);
        if (route is null)
        {
            return null;
        }

        string laneUsed = FirstNonRampTaxiway(route) ?? withoutLeadOut.Path[0];
        if (Log.IsEnabled(inputs.RouteLogLevel))
        {
            Log.TryTaxiDroppedUnreachableGateLeadOut(
                inputs.RouteLogLevel,
                aircraft.Callsign,
                dropped,
                leadOutNode.Id,
                GeoMath.DistanceNm(aircraft.Position, leadOutNode.Position) * GeoMath.FeetPerNm,
                laneUsed
            );
        }
        route.Warnings.Add($"unable via {dropped} — no ramp connection from the gate; taxiing via {laneUsed}");
        return new DroppedTaxiwayRoute(dropped, withoutLeadOut, route);
    }

    /// <summary>
    /// A parking/spot destination whose named path cannot legally reach it (OAK "TAXI C D @GA1": GA1 is east
    /// along C, D leads away northwest, and routing over a runway to satisfy both is forbidden): drop one named
    /// taxiway at a time and keep the shortest resolution that reaches the destination, warning which element
    /// was dropped. The controller's destination wins over a contradictory via — silently failing the whole
    /// clearance helps nobody, silently honoring it via a runway back-taxi is worse. The returned command is the
    /// clearance as applied (without the dropped taxiway). Null when there is no
    /// parking/spot destination, fewer than two path elements, or no single drop resolves.
    /// </summary>
    private static DroppedTaxiwayRoute? TryDropContradictoryVia(TaxiResolveInputs inputs, TaxiCommand taxi, Func<TaxiCommand, TaxiRoute?> resolve)
    {
        if ((taxi.DestinationParking is null && taxi.DestinationSpot is null) || taxi.Path.Count < 2)
        {
            return null;
        }

        string destLabel = taxi.DestinationParking is not null ? $"@{taxi.DestinationParking}" : $"${taxi.DestinationSpot}";
        TaxiRoute? bestDropRoute = null;
        TaxiCommand? bestCommand = null;
        string? droppedName = null;
        for (int drop = 0; drop < taxi.Path.Count; drop++)
        {
            if (taxi.Path[drop].StartsWith('#'))
            {
                continue;
            }

            var reducedPath = taxi.Path.Where((_, idx) => idx != drop).ToList();
            var reducedHints = taxi.PathTurnHints?.Where((_, idx) => idx != drop).ToList();
            TaxiCommand reduced = taxi with { Path = reducedPath, PathTurnHints = reducedHints };
            TaxiRoute? candidate = resolve(reduced);
            if (candidate is not null && (bestDropRoute is null || candidate.TotalDistanceNm < bestDropRoute.TotalDistanceNm))
            {
                bestDropRoute = candidate;
                bestCommand = reduced;
                droppedName = taxi.Path[drop];
            }
        }

        if (bestDropRoute is null || bestCommand is null || droppedName is null)
        {
            return null;
        }

        Log.TryTaxiDroppedContradictoryPathElementTo(inputs.RouteLogLevel, inputs.Aircraft.Callsign, droppedName, destLabel);
        bestDropRoute.Warnings.Add($"unable via {droppedName} — no route via {droppedName} reaches {destLabel}; {droppedName} omitted");
        return new DroppedTaxiwayRoute(droppedName, bestCommand, bestDropRoute);
    }

    /// <summary>
    /// A runway clearance whose resolved route never reaches a holding position for that runway: the route stops
    /// wherever the named taxiways run out (OAK <c>TAXI F C HS 33 RWY 28R</c> ends past the 33 crossing on C).
    /// </summary>
    private static bool IsRunwayRouteShortOfItsRunway(TaxiRoute route, TaxiCommand taxi) =>
        (taxi.DestinationRunway is not null)
        && (route.Segments.Count > 0)
        && !route.HoldShortPoints.Any(h => h.Reason is HoldShortReason.DestinationRunway or HoldShortReason.RouteIncomplete);

    /// <summary>
    /// What the clearance's missing taxiways leave the TAXI with: <paramref name="Held"/>, a route held short of the
    /// taxiway the route needs, or <paramref name="Refusal"/>, the reason naming that taxiway when no route is left.
    /// </summary>
    private sealed record MissingTaxiwayFallback(TaxiRoute? Held, string? Refusal);

    /// <summary>
    /// The recoveries for a clearance whose taxiways do not join up, run after every other one. First the start: when it
    /// does not reach the clearance's first taxiway through the taxiways cleared (N9225L <c>TAXI D @NEW1</c> from the E
    /// exit needs C), the aircraft holds short of the missing link on the taxiway it occupies, or, with no route at all,
    /// the refusal names that link. Then the end (issue #461, OAK <c>RWY 28R TAXI F C HS 33</c> from OLD1): the named
    /// route does not reach its destination — a runway route that resolved without reaching its runway counts — but one
    /// more movement-area taxiway would, so the route is taxied as issued and held short of it. A start that never
    /// reaches the first taxiway is refused rather than held at the end: that hold would drive the missing link silently.
    /// A route that ends at the hold short of a taxiway the clearance names (<paramref name="endsAtTargetHold"/>, OAK
    /// <c>TAXI D C HS E RWY 28R</c>) ends where the controller put it and gets no end recovery.
    /// </summary>
    private static MissingTaxiwayFallback ApplyMissingTaxiwayFallbacks(
        StartLinkInputs inputs,
        TaxiRoute? route,
        bool endsAtTargetHold,
        Func<TaxiCommand, TaxiRoute?> resolve
    )
    {
        if (CheckStartReachesFirstCleared(inputs, route, resolve) is { } link)
        {
            LogStartLinkOutcome(inputs, link, route);
            if ((link.Held is not null) || (route is null))
            {
                return new MissingTaxiwayFallback(link.Held, link.Held is null ? link.Refusal : null);
            }
        }

        bool shortOfDestination = (route is null) || (!endsAtTargetHold && IsRunwayRouteShortOfItsRunway(route, inputs.Taxi));
        TaxiRoute? held = shortOfDestination ? TryHoldShortOfMissingTaxiway(inputs, resolve) : null;
        return new MissingTaxiwayFallback(held, null);
    }

    /// <summary>How the TAXI answers a start that does not reach its first cleared taxiway: held, refused, or the resolved route accepted.</summary>
    private static void LogStartLinkOutcome(StartLinkInputs inputs, MissingLinkOutcome link, TaxiRoute? route)
    {
        string outcome =
            link.Held is { } held ? $"holding short on {inputs.OccupiedTaxiway} at node {held.Segments[^1].ToNodeId}"
            : route is null ? $"refusing: {link.Refusal}"
            : "accepting the route resolved";
        Log.TryTaxiStartDoesNotReachAs(inputs.RouteLogLevel, inputs.Callsign, link.First, link.Missing, outcome);
    }

    /// <summary>
    /// The most candidates <see cref="TryHoldShortOfMissingTaxiway"/> resolves, nearest the destination first: each is a
    /// full route resolution, and the TAXI runs on the shared tick thread.
    /// </summary>
    private const int MaxMissingTaxiwayCandidates = 6;

    /// <summary>What every candidate of <see cref="TryHoldShortOfMissingTaxiway"/> is judged against.</summary>
    private sealed record MissingTaxiwayTarget(TaxiCommand Taxi, string LastCleared, GroundNode? DestinationNode, LatLon? Threshold);

    /// <summary>
    /// One candidate X: <paramref name="Complete"/>, the clearance with X appended resolved to its destination;
    /// <paramref name="Held"/>, that route held short of X; <paramref name="ThresholdNm"/>, how far its runway entry is from
    /// the threshold.
    /// </summary>
    private sealed record MissingTaxiwayCandidate(string Taxiway, TaxiRoute Complete, TaxiRoute Held, double ThresholdNm);

    /// <summary>
    /// Issue #461: the clearance's taxiways do not reach its destination, but one more movement-area taxiway X off the
    /// last cleared taxiway would. The route is the clearance with X appended, resolved as usual — so the junction onto X
    /// is the one the resolver's own destination-reach probe picks, with X counted as cleared — cut at the first node
    /// after the last cleared taxiway is reached that lies on X. The aircraft holds short of X there
    /// (<see cref="HoldShortReason.RouteIncomplete"/>) and the controller is told what the route needs. Among several X,
    /// a runway destination prefers the one whose runway entry is nearest the threshold (the full-length entry, the
    /// resolver's rule for a numbered-variant choice), then the better route; a gate or spot prefers the better route.
    /// A numbered variant of the last taxiway is never X for a runway: the clearance implies it. At most
    /// <see cref="MaxMissingTaxiwayCandidates"/> X are tried, those meeting the last taxiway nearest the destination
    /// first. Against a stand, spot or helipad, an X that cannot reach the destination over the graph — while the
    /// clearance's own taxiways do not already lie on that reach — is skipped without resolving it. Null when the path
    /// ends on no plain taxiway or no single extra taxiway reaches the destination.
    /// </summary>
    private static TaxiRoute? TryHoldShortOfMissingTaxiway(StartLinkInputs inputs, Func<TaxiCommand, TaxiRoute?> resolve)
    {
        AirportGroundLayout layout = inputs.Layout;
        TaxiCommand taxi = inputs.Taxi;
        string? lastCleared = taxi.Path.Count > 0 ? taxi.Path[^1] : null;
        if (!HasDestination(taxi) || (lastCleared is null) || lastCleared.StartsWith('#') || (layout.GetNodesOnTaxiway(lastCleared).Count == 0))
        {
            return null;
        }

        GroundNode? destinationNode = FindTaxiDestinationNode(layout, taxi);
        LatLon? threshold = taxi.DestinationRunway is { } rwy ? RouteMaterialiser.ResolveRunwayThreshold(layout.AirportId, rwy) : null;
        var target = new MissingTaxiwayTarget(taxi, lastCleared, destinationNode, threshold);
        List<string> candidates = MissingTaxiwayCandidates(layout, taxi, lastCleared, destinationNode?.Position ?? threshold);
        MissingTaxiwayReach? reach = MissingTaxiwayReachFor(layout, taxi, destinationNode);
        if (reach is not null)
        {
            candidates = AdmittedMissingTaxiways(candidates, reach, inputs.Callsign);
        }

        MissingTaxiwayCandidate? best = null;
        foreach (string missing in candidates)
        {
            MissingTaxiwayCandidate? candidate = EvaluateMissingTaxiway(layout, target, missing, resolve);
            if ((candidate is not null) && ((best is null) || IsBetterMissingTaxiway(candidate, best)))
            {
                best = candidate;
            }
        }

        if (best is null)
        {
            return null;
        }

        if (Log.IsEnabled(inputs.RouteLogLevel))
        {
            Log.TryTaxiRouteDoesNotReachIts(
                inputs.RouteLogLevel,
                inputs.Callsign,
                best.Taxiway,
                best.Held.Segments[^1].ToNodeId,
                best.Held.ToSummary()
            );
        }
        return best.Held;
    }

    /// <summary>
    /// The clearance with <paramref name="missing"/> appended, when that reaches the destination and can be held short
    /// of <paramref name="missing"/> once the last cleared taxiway is reached; else null.
    /// </summary>
    private static MissingTaxiwayCandidate? EvaluateMissingTaxiway(
        AirportGroundLayout layout,
        MissingTaxiwayTarget target,
        string missing,
        Func<TaxiCommand, TaxiRoute?> resolve
    )
    {
        TaxiCommand taxi = target.Taxi;
        TaxiCommand augmented = taxi with { Path = [.. taxi.Path, missing], PathTurnHints = taxi.PathTurnHints is { } h ? [.. h, null] : null };
        TaxiRoute? complete = resolve(augmented);
        if ((complete is null) || !ReachesDestination(complete, taxi, target.DestinationNode))
        {
            return null;
        }

        int reached = complete.Segments.FindIndex(s => s.Edge.Edge.MatchesTaxiway(target.LastCleared));
        TaxiRoute? held =
            reached < 0
                ? null
                : HoldShortBeforeTaxiway(
                    complete,
                    layout,
                    reached,
                    new TaxiwayCut(missing, MissingTaxiwayWarning(taxi, missing), EndsNoDestinationRoute: false)
                );
        return held is null
            ? null
            : new MissingTaxiwayCandidate(missing, complete, held, DestinationEntryToThresholdNm(layout, complete, target.Threshold));
    }

    /// <summary>
    /// The movement-area taxiways meeting <paramref name="lastCleared"/> that the clearance does not name — never a ramp
    /// taxilane, RAMP, a runway, or (for a runway destination) a numbered variant of the last taxiway that reaches the
    /// runway at its approach end (<see cref="ReachesRunwayAwayFromApproachEnd"/>; a variant the connector gate refuses
    /// is offered like any other uncleared taxiway) — ordered by how near their junction with it lies to
    /// <paramref name="toward"/> (the destination; name order without one), at most
    /// <see cref="MaxMissingTaxiwayCandidates"/>.
    /// </summary>
    private static List<string> MissingTaxiwayCandidates(AirportGroundLayout layout, TaxiCommand taxi, string lastCleared, LatLon? toward)
    {
        var classification = MovementAreaClassification.For(layout);
        var cleared = new HashSet<string>(taxi.Path, StringComparer.OrdinalIgnoreCase);
        var nearestNm = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var awayFromApproachEnd = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (GroundNode node in layout.GetNodesOnTaxiway(lastCleared))
        {
            double nm = toward is { } at ? GeoMath.DistanceNm(node.Position, at) : 0.0;
            foreach (string name in node.Edges.SelectMany(SegmentExpander.EdgeNames))
            {
                bool implied =
                    (taxi.DestinationRunway is not null)
                    && SegmentExpander.IsNumberedVariant(name, lastCleared)
                    && !ReachesRunwayAwayFromApproachEnd(layout, taxi.DestinationRunway, name, awayFromApproachEnd);
                bool candidate = !implied && SegmentExpander.IsUnclearedMovementAreaName(name, cleared, classification);
                if (candidate && (!nearestNm.TryGetValue(name, out double bestNm) || (nm < bestNm)))
                {
                    nearestNm[name] = nm;
                }
            }
        }

        return
        [
            .. nearestNm
                .OrderBy(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Take(MaxMissingTaxiwayCandidates)
                .Select(kv => kv.Key),
        ];
    }

    /// <summary>
    /// Whether <paramref name="variant"/> reaches <paramref name="runwayId"/> only away from its approach end, so an
    /// implied connector naming it is not implied and the variant is offered as a missing-taxiway candidate. False
    /// when the variant has no hold-short bar on that runway, or any of them is the approach-end entry (or the entry
    /// cannot be resolved), which keeps it implied. <paramref name="cache"/> holds each name's answer for the caller's
    /// loop over nodes.
    /// </summary>
    private static bool ReachesRunwayAwayFromApproachEnd(AirportGroundLayout layout, string runwayId, string variant, Dictionary<string, bool> cache)
    {
        if (cache.TryGetValue(variant, out bool cached))
        {
            return cached;
        }

        List<GroundNode> bars =
        [
            .. layout.GetRunwayHoldShortNodes(runwayId).Where(node => HoldShortAnnotator.NodeOnLocationTaxiway(layout, node.Id, variant)),
        ];
        bool away = (bars.Count > 0) && bars.All(bar => IsApproachEndBar(layout, runwayId, bar) == false);
        cache[variant] = away;
        return away;
    }

    /// <summary>The route reaches what the clearance named: the runway's holding position, or the gate / spot node.</summary>
    private static bool ReachesDestination(TaxiRoute route, TaxiCommand taxi, GroundNode? destinationNode)
    {
        if (taxi.DestinationRunway is not null)
        {
            return route.HoldShortPoints.Any(h => h.Reason == HoldShortReason.DestinationRunway);
        }

        return (destinationNode is not null) && (route.Segments.Count > 0) && (route.Segments[^1].ToNodeId == destinationNode.Id);
    }

    /// <summary>
    /// How far the runway entry <paramref name="route"/> holds short at lies from <paramref name="threshold"/>, in nm;
    /// zero when there is no threshold (a gate or spot, or no navdata), so the comparison falls to the route itself.
    /// </summary>
    private static double DestinationEntryToThresholdNm(AirportGroundLayout layout, TaxiRoute route, LatLon? threshold)
    {
        HoldShortPoint? entry = route.HoldShortPoints.FirstOrDefault(h => h.Reason == HoldShortReason.DestinationRunway);
        if ((threshold is not { } at) || (entry is null) || !layout.Nodes.TryGetValue(entry.NodeId, out GroundNode? node))
        {
            return 0.0;
        }

        return GeoMath.DistanceNm(node.Position, at);
    }

    /// <summary>A runway entry nearer the threshold wins (beyond 100 ft); otherwise the better route does.</summary>
    private static bool IsBetterMissingTaxiway(MissingTaxiwayCandidate candidate, MissingTaxiwayCandidate best)
    {
        const double SameEntryNm = 100.0 / GeoMath.FeetPerNm;
        if (Math.Abs(candidate.ThresholdNm - best.ThresholdNm) > SameEntryNm)
        {
            return candidate.ThresholdNm < best.ThresholdNm;
        }

        return SegmentExpander.IsBetterRoute(candidate.Complete, best.Complete);
    }

    /// <summary>
    /// <paramref name="complete"/> cut at the first node, from segment <paramref name="fromIndex"/> on, that lies on
    /// <paramref name="missing"/> — or, when that node is runway pavement, at the runway's near-side bar
    /// (<see cref="KeepOffRunwayPavement"/>): no edge of it is driven, the hold-shorts ahead of the cut are kept, and the
    /// route ends held short (<see cref="HoldShortsAtCut"/>). Warnings that only concern pavement past the cut are dropped
    /// and <see cref="TaxiwayCut.Warning"/>, when given, is built from what the route ends held short of (the missing
    /// taxiway, or the runway whose bar the cut moved back to) and added once. With <paramref name="cut"/>'s
    /// <see cref="TaxiwayCut.EndsNoDestinationRoute"/>, the hold ending the route is marked
    /// (<see cref="HoldShortPoint.EndsNoDestinationRoute"/>). Null when the cut leaves nothing to taxi.
    /// </summary>
    internal static TaxiRoute? HoldShortBeforeTaxiway(TaxiRoute complete, AirportGroundLayout layout, int fromIndex, TaxiwayCut cut)
    {
        string missing = cut.Missing;
        int cutIndex = CutBeforeTaxiway(complete, layout, fromIndex, missing);
        int keep = KeepOffRunwayPavement(complete, layout, cutIndex);
        if (keep <= 0)
        {
            return null;
        }

        List<TaxiRouteSegment> kept = [.. complete.Segments.Take(keep)];
        var droppedNames = complete
            .Segments.Skip(keep)
            .SelectMany(s => SegmentExpander.EdgeNames(s.Edge.Edge))
            .Where(n => !kept.Any(k => k.Edge.Edge.MatchesTaxiway(n)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> warnings = [.. complete.Warnings.Where(w => !droppedNames.Any(n => NamesTaxiway(w, n)))];
        string? warning = cut.Warning?.Invoke(HoldTargetAt(complete, kept, missing, keep < cutIndex));
        if ((warning is not null) && !warnings.Contains(warning))
        {
            warnings.Add(warning);
        }

        return new TaxiRoute
        {
            Segments = kept,
            HoldShortPoints = HoldShortsAtCut(complete, kept, missing, cut.EndsNoDestinationRoute),
            Warnings = warnings,
            ImpliedLanes = [.. complete.ImpliedLanes.Where(lane => !droppedNames.Contains(lane))],
            ClearanceTaxiways = complete.ClearanceTaxiways,
            MandatoryConnectorCount = complete.MandatoryConnectorCount,
        };
    }

    /// <summary>
    /// How many segments of <paramref name="complete"/>, from <paramref name="fromIndex"/> on, reach the first node on
    /// <paramref name="missing"/> without driving it; -1 when the route never meets it.
    /// </summary>
    private static int CutBeforeTaxiway(TaxiRoute complete, AirportGroundLayout layout, int fromIndex, string missing)
    {
        for (int i = fromIndex; i < complete.Segments.Count; i++)
        {
            if (complete.Segments[i].Edge.Edge.MatchesTaxiway(missing))
            {
                return PastBarLeavingRunway(complete, layout, i, missing);
            }

            if (layout.Nodes.TryGetValue(complete.Segments[i].ToNodeId, out GroundNode? node) && node.Edges.Any(e => e.MatchesTaxiway(missing)))
            {
                return PastBarLeavingRunway(complete, layout, i + 1, missing);
            }
        }

        return -1;
    }

    /// <summary>
    /// <paramref name="keep"/>, or one segment more when the first <paramref name="keep"/> segments of
    /// <paramref name="complete"/> end on a runway bar the route leaves that runway by: a bar seated where the taxiway's
    /// fillet onto <paramref name="missing"/> begins (KCOS A2's 17R/35L bar at A) is never the hold that ends the route,
    /// so the stop is placed past it with the tail clear of the hold line (AIM 4-3-21.b).
    /// One more segment only when <see cref="HoldShortAnnotator.BindsPastLeavingBar"/> judges the bar for <paramref name="missing"/>.
    /// </summary>
    private static int PastBarLeavingRunway(TaxiRoute complete, AirportGroundLayout layout, int keep, string missing)
    {
        if ((keep <= 0) || (keep >= complete.Segments.Count) || !HoldShortAnnotator.IsBarLeavingRunway(layout, complete.Segments[keep - 1]))
        {
            return keep;
        }

        TaxiRouteSegment last = complete.Segments[keep - 1];
        TaxiRouteSegment extra = complete.Segments[keep];
        GroundNode extraEnd = extra.Edge.ToNode;
        bool pastBar = HoldShortAnnotator.BindsPastLeavingBar(layout, complete, keep - 1, missing);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.CutBeforeTaxiwayBarLeavesItsRunwayNext(
                missing,
                last.ToNodeId,
                extraEnd.Id,
                extraEnd.Type,
                extra.TaxiwayName,
                extra.Edge.Edge.GetType().Name,
                pastBar ? "kept, the hold binds past the bar" : "not kept"
            );
        }
        return pastBar ? keep + 1 : keep;
    }

    /// <summary>
    /// <paramref name="keep"/> segments of <paramref name="complete"/>, or fewer, so the route never ends on a runway: a
    /// cut past a runway's near-side bar — the node the route holds at to cross it or to reach it — and short of the
    /// far-side bar (SFO <c>TAXI A2 @B1</c> cut where A2 becomes M1 on the 01L threshold) moves back to that bar, which
    /// stays the route's runway hold. A taxiway may change its name on runway pavement, so the first node on the missing
    /// taxiway can be a runway centreline or end node. -1 when the cut is on a runway centreline and no bar comes before it.
    /// A bar the route reaches from its runway's side (an aircraft taxiing off the runway it landed on, OAK <c>TAXI G D J</c>
    /// on the 28R rollout) is where the route leaves that runway, never a near-side bar: a cut past it is off the runway and
    /// stands, so the cleared taxiways beyond it stay in the route.
    /// </summary>
    private static int KeepOffRunwayPavement(TaxiRoute complete, AirportGroundLayout layout, int keep)
    {
        if (keep <= 0)
        {
            return keep;
        }

        int barKeep = NearSideBarKeep(complete, layout, keep, initialBar: null);
        if (barKeep > 0)
        {
            return barKeep;
        }

        return IsOnRunwayCentreline(layout.Nodes.GetValueOrDefault(complete.Segments[keep - 1].ToNodeId)) ? -1 : keep;
    }

    /// <summary>
    /// True when <paramref name="complete"/>'s first node carries a <see cref="HoldShortReason.RunwayCrossing"/> hold and the
    /// near-side bar its first <paramref name="keep"/> segments resolve to, seeded with that bar, is the start bar itself: a
    /// destination-less route that begins on a runway bar is held there, as one beginning one edge earlier is
    /// (<see cref="HoldShortBeforeTaxiway"/>).
    /// </summary>
    internal static bool CutLandsOnStartBar(TaxiRoute complete, AirportGroundLayout layout, int keep)
    {
        if ((complete.Segments.Count == 0) || (keep <= 0))
        {
            return false;
        }

        int startNodeId = complete.Segments[0].FromNodeId;
        HoldShortPoint? startBar = complete.HoldShortPoints.FirstOrDefault(h =>
            (h.NodeId == startNodeId) && (h.Reason == HoldShortReason.RunwayCrossing)
        );
        return (startBar is not null) && (NearSideBarKeep(complete, layout, keep, startBar) == 0);
    }

    /// <summary>
    /// The segment count that ends at the near-side runway bar on the first <paramref name="keep"/> segments of
    /// <paramref name="complete"/>, counting the start bar <paramref name="initialBar"/> (the route's first node, when given) as
    /// 0; -1 when the cut is past the bar or it was invalidated by crossing its runway to another bar.
    /// </summary>
    private static int NearSideBarKeep(TaxiRoute complete, AirportGroundLayout layout, int keep, HoldShortPoint? initialBar)
    {
        var runwayBars = complete.HoldShortPoints.Where(IsRunwayHold).Select(h => h.NodeId).ToHashSet();
        var state = NearSideBarState.Start(runwayBars, initialBar, layout);
        int limit = Math.Min(keep, complete.Segments.Count);
        for (int i = 0; i < limit; i++)
        {
            state = StepNearSideBar(state, complete.Segments[i], layout, i);
        }

        return state.BarKeep;
    }

    private static NearSideBarState StepNearSideBar(NearSideBarState state, TaxiRouteSegment segment, AirportGroundLayout layout, int index)
    {
        GroundNode? node = layout.Nodes.GetValueOrDefault(segment.ToNodeId);
        if (state.RunwayBars.Contains(segment.ToNodeId))
        {
            return AtNearSideBar(state, layout, segment, node, index);
        }

        bool centreline = IsOnRunwayCentreline(node);
        bool dropBar = (state.BarKeep >= 0) && state.OnPavementSinceBar && !centreline && (node?.Type == GroundNodeType.RunwayHoldShort);
        bool onPavement = state.OnPavementSinceBar || CrossesRunwayPavement(state.BarRunway, layout, segment, centreline);
        return state with { BarKeep = dropBar ? -1 : state.BarKeep, OnPavementSinceBar = onPavement };
    }

    private static NearSideBarState AtNearSideBar(
        NearSideBarState state,
        AirportGroundLayout layout,
        TaxiRouteSegment segment,
        GroundNode? node,
        int index
    )
    {
        bool leaving = HoldShortAnnotator.IsBarLeavingRunway(layout, segment);
        if (leaving && PreservesSeededStartBar(state, node))
        {
            return state;
        }

        return state with
        {
            BarKeep = leaving ? -1 : index + 1,
            OnPavementSinceBar = false,
            BarRunway = node?.RunwayId,
        };
    }

    /// <summary>
    /// Whether <paramref name="node"/>, a bar the route leaves a runway by, is a far-side bar of the seeded start bar's own
    /// runway, reached with no pavement seen crossed since the start bar: the start bar stays the route's near-side bar. A route
    /// seen to cross the runway drops it, as it drops a bar reached by a segment.
    /// </summary>
    private static bool PreservesSeededStartBar(NearSideBarState state, GroundNode? node) =>
        (state.BarKeep == 0)
        && !state.OnPavementSinceBar
        && (state.BarRunway is { } seeded)
        && (node?.RunwayId is { } barRunway)
        && seeded.Equals(barRunway);

    private static bool CrossesRunwayPavement(RunwayIdentifier? barRunway, AirportGroundLayout layout, TaxiRouteSegment segment, bool centreline) =>
        centreline || ((barRunway is { } crossed) && HoldShortAnnotator.VirtualSegmentCrossesRunway(layout, segment, crossed));

    private readonly record struct NearSideBarState(HashSet<int> RunwayBars, int BarKeep, RunwayIdentifier? BarRunway, bool OnPavementSinceBar)
    {
        public static NearSideBarState Start(HashSet<int> runwayBars, HoldShortPoint? initialBar, AirportGroundLayout layout)
        {
            if (initialBar is not { } bar)
            {
                return new NearSideBarState(runwayBars, -1, null, false);
            }

            return new NearSideBarState(runwayBars, 0, layout.Nodes.GetValueOrDefault(bar.NodeId)?.RunwayId, false);
        }
    }

    private static bool IsOnRunwayCentreline(GroundNode? node) => (node is not null) && AirportGroundLayout.HasRunwayCenterlineEdge(node);

    private static bool IsRunwayHold(HoldShortPoint hold) => hold.Reason is HoldShortReason.RunwayCrossing or HoldShortReason.DestinationRunway;

    /// <summary>
    /// What the route now holds short of, as <see cref="TaxiwayCut.Warning"/> names it: <c>runway {TargetName}</c> when
    /// <see cref="KeepOffRunwayPavement"/> moved the cut back to a runway's near-side bar, else <paramref name="missing"/>.
    /// </summary>
    private static string HoldTargetAt(TaxiRoute complete, List<TaxiRouteSegment> kept, string missing, bool movedBack)
    {
        if (!movedBack)
        {
            return missing;
        }

        string? runway = complete.HoldShortPoints.FirstOrDefault(h => (h.NodeId == kept[^1].ToNodeId) && IsRunwayHold(h))?.TargetName;
        return (runway is null) ? missing : $"runway {runway}";
    }

    /// <summary>
    /// The hold-shorts of <paramref name="complete"/> on the <paramref name="kept"/> part, ending the route held short:
    /// a runway bar at the cut stays the hold there, uncleared (the route goes no further, so the aircraft holds short of
    /// the runway); any other hold already there stands; with none, a <see cref="HoldShortReason.RouteIncomplete"/> hold
    /// of <paramref name="missing"/> is added. With <paramref name="endsNoDestinationRoute"/>, the hold at the cut is marked
    /// as the one ending the route (<see cref="HoldShortPoint.EndsNoDestinationRoute"/>).
    /// </summary>
    private static List<HoldShortPoint> HoldShortsAtCut(TaxiRoute complete, List<TaxiRouteSegment> kept, string missing, bool endsNoDestinationRoute)
    {
        int holdNodeId = kept[^1].ToNodeId;
        var keptNodes = new HashSet<int>(kept.Select(s => s.ToNodeId)) { kept[0].FromNodeId };
        List<HoldShortPoint> holdShorts =
        [
            .. complete
                .HoldShortPoints.Where(h => keptNodes.Contains(h.NodeId))
                .Select(h => (h.NodeId == holdNodeId) && h.IsCleared && IsRunwayHold(h) ? Uncleared(h) : h),
        ];
        if (!holdShorts.Any(h => h.NodeId == holdNodeId))
        {
            holdShorts.Add(
                new HoldShortPoint
                {
                    NodeId = holdNodeId,
                    Reason = HoldShortReason.RouteIncomplete,
                    TargetName = missing,
                }
            );
        }

        if (endsNoDestinationRoute)
        {
            foreach (HoldShortPoint end in holdShorts.Where(h => h.NodeId == holdNodeId))
            {
                end.EndsNoDestinationRoute = true;
            }
        }

        return holdShorts;
    }

    /// <summary>
    /// What a <see cref="HoldShortBeforeTaxiway"/> cut holds short of: the taxiway <paramref name="Missing"/> it stops before,
    /// <paramref name="Warning"/>, the controller's note to add (none when null), built from what the aircraft holds short
    /// of, and whether the hold it ends at ends a route that goes nowhere past it
    /// (<see cref="HoldShortPoint.EndsNoDestinationRoute"/>).
    /// </summary>
    internal sealed record TaxiwayCut(string Missing, Func<string, string>? Warning, bool EndsNoDestinationRoute);

    private static HoldShortPoint Uncleared(HoldShortPoint hold) =>
        new()
        {
            NodeId = hold.NodeId,
            Reason = hold.Reason,
            TargetName = hold.TargetName,
            Latitude = hold.Latitude,
            Longitude = hold.Longitude,
        };

    /// <summary>
    /// The controller's note for a route held short of <paramref name="missing"/>, built from what the aircraft holds short
    /// of (<c>holding</c>): <c>Holding short of B: route to RWY 28R needs B, not in clearance</c>, or <c>Holding short of
    /// runway 01L/19R: route to @B1 needs M1, not in clearance</c> when the cut moved back to a runway bar. The destination
    /// reads as the command writes it (<c>RWY 28R</c>, <c>@D1</c>, <c>$9</c>); a clearance with no destination reads as its
    /// last taxiway.
    /// </summary>
    private static Func<string, string> MissingTaxiwayWarning(TaxiCommand taxi, string missing)
    {
        string destination =
            taxi.DestinationRunway is { } rwy ? $"RWY {RunwayIdentifier.ToDisplayDesignator(rwy)}"
            : taxi.DestinationParking is { } parking ? $"@{parking}"
            : taxi.DestinationSpot is { } spot ? $"${spot}"
            : taxi.Path.LastOrDefault(t => !t.StartsWith('#')) ?? "the destination";
        return holding => $"Holding short of {holding}: route to {destination} needs {missing}, not in clearance";
    }

    /// <summary>What <see cref="CheckStartReachesFirstCleared"/> needs to know about the TAXI being resolved.</summary>
    private sealed record StartLinkInputs(
        string Callsign,
        AirportGroundLayout Layout,
        GroundNode StartNode,
        TaxiCommand Taxi,
        string? OccupiedTaxiway,
        AircraftCategory Category,
        WakeTurbulenceData.WakeClass WakeClass,
        LogLevel RouteLogLevel
    );

    /// <summary>
    /// A start that does not reach the clearance's first taxiway <paramref name="First"/> as cleared: the route held
    /// short of the missing link <paramref name="Missing"/>, when one can be placed, and the refusal naming that link.
    /// </summary>
    private sealed record MissingLinkOutcome(TaxiRoute? Held, string Refusal, string First, string Missing);

    /// <summary>
    /// N9225L <c>TAXI D @NEW1</c> from the E exit: the start does not reach the clearance's first taxiway through the
    /// cleared and occupied taxiways and the apron, so the way there drives a missing link X — the first uncleared
    /// movement-area taxiway on the resolved route when there is one, else on the unconstrained route to the nearest
    /// node of the first taxiway. When the aircraft occupies a taxiway and the clearance with X added ahead of its first
    /// taxiway resolves as cleared, the aircraft holds short of X on the taxiway it occupies
    /// (<c>Holding short of C: route to @NEW1 needs C, not in clearance</c>); the refusal is always returned
    /// (<c>Unable, route to D from E needs C, not in clearance</c>). Null when the start reaches the first taxiway, the
    /// clearance is a drawn route, or no X is found.
    /// </summary>
    private static MissingLinkOutcome? CheckStartReachesFirstCleared(StartLinkInputs inputs, TaxiRoute? route, Func<TaxiCommand, TaxiRoute?> resolve)
    {
        int firstIndex = FirstClearedTaxiwayAhead(inputs.Layout, inputs.StartNode, inputs.Taxi, inputs.OccupiedTaxiway);
        if (firstIndex < 0)
        {
            return null;
        }

        string first = inputs.Taxi.Path[firstIndex];
        var classification = MovementAreaClassification.For(inputs.Layout);
        HashSet<string> named = ClearanceTaxiwayNames(inputs.Taxi.Path, inputs.OccupiedTaxiway);
        bool IsBlocked(string name) => SegmentExpander.IsUnclearedMovementAreaName(name, named, classification);
        if (ReachesTaxiwayWithout(inputs.StartNode, first, IsBlocked))
        {
            return null;
        }

        IReadOnlyList<TaxiRouteSegment>? way =
            route?.Segments ?? WayToNearestNodeOf(inputs.Layout, inputs.StartNode, first, inputs.Category, inputs.WakeClass)?.Segments;
        if ((way is null) || (FirstBlockedBefore(way, first, IsBlocked) is not { } missing))
        {
            return null;
        }

        string refusal = inputs.OccupiedTaxiway is { } occupied
            ? $"Unable, route to {first} from {occupied} needs {missing}, not in clearance"
            : $"Unable, route to {first} needs {missing}, not in clearance";
        TaxiRoute? held = inputs.OccupiedTaxiway is null ? null : HoldShortOfMissingLink(inputs, firstIndex, missing, resolve);
        return new MissingLinkOutcome(held, refusal, first, missing);
    }

    /// <summary>
    /// The clearance with <paramref name="missing"/> put ahead of its first taxiway, held short of it on the occupied
    /// taxiway — when that route reaches what the clearance clears it to; else null.
    /// </summary>
    private static TaxiRoute? HoldShortOfMissingLink(StartLinkInputs inputs, int firstIndex, string missing, Func<TaxiCommand, TaxiRoute?> resolve)
    {
        TaxiCommand taxi = inputs.Taxi;
        TaxiCommand augmented = taxi with
        {
            Path = [.. taxi.Path.Take(firstIndex), missing, .. taxi.Path.Skip(firstIndex)],
            PathTurnHints = taxi.PathTurnHints is { } hints ? [.. hints.Take(firstIndex), null, .. hints.Skip(firstIndex)] : null,
        };
        TaxiRoute? complete = resolve(augmented);
        return (complete is not null) && ReachesClearance(complete, taxi, inputs.Layout)
            ? HoldShortBeforeTaxiway(
                complete,
                inputs.Layout,
                0,
                new TaxiwayCut(missing, MissingTaxiwayWarning(taxi, missing), EndsNoDestinationRoute: false)
            )
            : null;
    }

    /// <summary>
    /// The index in the path of the clearance's first taxiway the aircraft is not already on: tokens naming the occupied
    /// taxiway or a taxiway at the start node are passed over. -1 for a drawn route (a <c>#node</c> token comes first) or
    /// when that token names no taxiway in the layout (a runway).
    /// </summary>
    private static int FirstClearedTaxiwayAhead(AirportGroundLayout layout, GroundNode start, TaxiCommand taxi, string? occupied)
    {
        for (int i = 0; i < taxi.Path.Count; i++)
        {
            string token = taxi.Path[i];
            if (token.StartsWith('#'))
            {
                return -1;
            }

            if (token.Equals(occupied, StringComparison.OrdinalIgnoreCase) || start.Edges.Any(e => e.MatchesTaxiway(token)))
            {
                continue;
            }

            return layout.GetNodesOnTaxiway(token).Count > 0 ? i : -1;
        }

        return -1;
    }

    /// <summary>
    /// Whether <paramref name="start"/> reaches a straight edge of <paramref name="taxiway"/> over edges carrying no
    /// <paramref name="isBlocked"/> name — never along a runway centreline.
    /// </summary>
    private static bool ReachesTaxiwayWithout(GroundNode start, string taxiway, Func<string, bool> isBlocked)
    {
        var seen = new HashSet<int> { start.Id };
        var frontier = new Queue<GroundNode>([start]);
        while (frontier.TryDequeue(out GroundNode? node))
        {
            if (node.Edges.Any(e => (e is not GroundArc) && e.MatchesTaxiway(taxiway)))
            {
                return true;
            }

            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.IsRunwayCenterline || SegmentExpander.EdgeNames(edge).Any(isBlocked))
                {
                    continue;
                }

                GroundNode next = edge.OtherNode(node);
                if (seen.Add(next.Id))
                {
                    frontier.Enqueue(next);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The unconstrained route from <paramref name="start"/> to the node with a straight edge of <paramref name="taxiway"/>
    /// nearest it.
    /// </summary>
    private static TaxiRoute? WayToNearestNodeOf(
        AirportGroundLayout layout,
        GroundNode start,
        string taxiway,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        GroundNode? nearest = layout
            .GetNodesOnTaxiway(taxiway)
            .Where(n => n.Edges.Any(e => (e is not GroundArc) && e.MatchesTaxiway(taxiway)))
            .MinBy(n => GeoMath.DistanceNm(n.Position, start.Position));
        return nearest is null ? null : TaxiPathfinder.FindRoute(layout, start.Id, nearest.Id, category, wakeClass);
    }

    /// <summary>
    /// The first <paramref name="isBlocked"/> name <paramref name="way"/> drives before it reaches <paramref name="taxiway"/>;
    /// free-space legs and runway centrelines are passed over. Null when the way reaches the taxiway first, or never.
    /// </summary>
    private static string? FirstBlockedBefore(IReadOnlyList<TaxiRouteSegment> way, string taxiway, Func<string, bool> isBlocked)
    {
        foreach (TaxiRouteSegment segment in way)
        {
            IGroundEdge edge = segment.Edge.Edge;
            if (VirtualNode.IsVirtualEdge(edge) || edge.IsRunwayCenterline)
            {
                continue;
            }

            string? blocked = SegmentExpander.EdgeNames(edge).FirstOrDefault(isBlocked);
            if (blocked is not null)
            {
                return blocked;
            }

            if (edge.MatchesTaxiway(taxiway))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// The route reaches what <paramref name="taxi"/> clears it to: its destination (<see cref="ReachesDestination"/>),
    /// or, with none, its last taxiway — driven, or joined at the route's end (a path-only route stops where it meets it).
    /// </summary>
    private static bool ReachesClearance(TaxiRoute route, TaxiCommand taxi, AirportGroundLayout layout)
    {
        if (HasDestination(taxi))
        {
            return ReachesDestination(route, taxi, FindTaxiDestinationNode(layout, taxi));
        }

        string? last = taxi.Path.LastOrDefault(t => !t.StartsWith('#'));
        if ((last is null) || (route.Segments.Count == 0))
        {
            return false;
        }

        bool endsOnLast = layout.Nodes.TryGetValue(route.Segments[^1].ToNodeId, out GroundNode? end) && end.Edges.Any(e => e.MatchesTaxiway(last));
        return endsOnLast || route.Segments.Any(s => s.Edge.Edge.MatchesTaxiway(last));
    }

    /// <summary>
    /// The first taxiway the route actually travels once it leaves the ramp — what a controller needs to
    /// hear when a cleared lane was omitted ("taxiing via M3"). Membership arcs ("M3 - RAMP") contribute
    /// their non-RAMP name; null when the route never leaves RAMP pavement.
    /// </summary>
    private static string? FirstNonRampTaxiway(TaxiRoute route)
    {
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            foreach (string name in segment.TaxiwayName.Split(" - ", StringSplitOptions.RemoveEmptyEntries))
            {
                if (!string.Equals(name, "RAMP", StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Rewrites every <c>$spot</c> via in the path to the <c>#nodeId</c> token the resolver routes through, so a
    /// clearance that names a spot on the way ("A $7B @E2") is made to pass through that spot's node. The trailing
    /// spot destination is not in the path (the parser split it out), so only vias are touched. Returns the command
    /// unchanged with the offending name when the field has no spot by that name.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="taxi">The parsed clearance.</param>
    /// <returns>The rewritten command, and the unknown spot name when one could not be resolved.</returns>
    private static (TaxiCommand Command, string? UnknownSpot) ResolveSpotVias(AirportGroundLayout layout, TaxiCommand taxi)
    {
        if (!taxi.Path.Exists(t => t.StartsWith('$')))
        {
            return (taxi, null);
        }

        var path = new List<string>(taxi.Path.Count);
        foreach (string token in taxi.Path)
        {
            if (!token.StartsWith('$'))
            {
                path.Add(token);
                continue;
            }

            string name = token[1..];
            if (layout.FindSpotNodeByName(name) is not { } spot)
            {
                return (taxi, name);
            }

            path.Add($"#{spot.Id}");
        }

        return (taxi with { Path = path }, null);
    }

    /// <summary>
    /// The name of the last spot the path is routed through, or null when it names none — the via a destination
    /// the graph cannot reach from it is refused by name ("Cannot reach parking 'E2' via 7B"), so the controller
    /// sees which part of his own clearance is the problem rather than a bare "from end of taxi route".
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="path">The clearance path, spot vias already rewritten to node references.</param>
    /// <returns>The spot's name, or null.</returns>
    private static string? LastSpotViaName(AirportGroundLayout layout, List<string> path)
    {
        for (int i = path.Count - 1; i >= 0; i--)
        {
            if (!NodeRefToken.IsNodeReference(path[i]))
            {
                continue;
            }

            if (
                layout.Nodes.TryGetValue(NodeRefToken.ParseNodeId(path[i]), out GroundNode? node)
                && node is { Type: GroundNodeType.Spot, Name: { Length: > 0 } spotName }
            )
            {
                return spotName;
            }
        }

        return null;
    }

    /// <summary>
    /// The node a parking / spot clearance ends at: <c>@</c> = helipad or parking only, <c>$</c> = spot only; null
    /// when absent or unknown.
    /// </summary>
    private static GroundNode? FindTaxiDestinationNode(AirportGroundLayout layout, TaxiCommand taxi)
    {
        if (taxi.DestinationSpot is not null)
        {
            return layout.FindSpotNodeByName(taxi.DestinationSpot);
        }

        return taxi.DestinationParking is not null
            ? layout.FindHelipadByName(taxi.DestinationParking) ?? layout.FindParkingByName(taxi.DestinationParking)
            : null;
    }

    /// <summary>A destination that cannot be resolved or reached — not tied to any one cleared taxiway.</summary>
    private static PathfindingFailure DestinationFailure(string message) => new(FailureKind.DestinationUnreachable, message, null, null, null);

    /// <summary>The aircraft a ramp-confined route plans for, and what a spot line-up needs to plan it.</summary>
    /// <param name="Aircraft">The aircraft cleared.</param>
    /// <param name="LineUp">Its category, wake class and length, the clearance as worded, and the world's aircraft.</param>
    private sealed record RampConfinedInputs(AircraftState Aircraft, SpotLineUpInputs LineUp);

    /// <summary>What a ramp-confined resolution reports beside its route.</summary>
    /// <param name="Failure">The refusal when no route resolved, else null.</param>
    /// <param name="RollReadback">
    /// The readback when the route is the roll onto the destination (<see cref="RampZeroSegmentRoll"/>), else null.
    /// </param>
    private sealed record RampConfinedOutcome(PathfindingFailure? Failure, string? RollReadback);

    /// <summary>
    /// A plain TAXI naming only a gate or spot, from inside the ramp: the route stays inside the ramp
    /// (<see cref="RampLaneReposition.TryPlanRampConfinedRoute"/>). A spot on a ramp taxilane the graph reaches only over the
    /// movement area is still reached by lining up on it across the apron, the spot line-up
    /// (<see cref="RampLaneReposition.TryPlanSpotLineUp"/>) re-planning the unconfined route, when that line-up stays inside
    /// the ramp (SFO <c>TAXI $6B</c> mid-push off a D gate). A taxi that starts on the destination itself, with the aircraft
    /// <see cref="RampZeroSegmentRoll.AtDestinationThresholdFt"/> or more from it, rolls onto it along its lane when the
    /// aircraft faces it there, else takes the route inside the ramp from the destination's nearest neighbour
    /// (<see cref="RampZeroSegmentRoll.Plan"/>). Otherwise there is none and the outcome carries the refusal
    /// (<see cref="RampConfinedRefusal"/>).
    /// </summary>
    private static TaxiRoute? ResolveRampConfinedRoute(
        AirportGroundLayout groundLayout,
        GroundNode startNode,
        TaxiCommand taxi,
        RampConfinedInputs inputs,
        out RampConfinedOutcome outcome
    )
    {
        GroundNode? destNode = FindTaxiDestinationNode(groundLayout, taxi);
        if (destNode is null)
        {
            string destLabel = taxi.DestinationSpot ?? taxi.DestinationParking!;
            outcome = new RampConfinedOutcome(
                DestinationFailure($"Cannot find {(taxi.DestinationSpot is not null ? "spot" : "parking")} '{destLabel}'"),
                null
            );
            return null;
        }

        SpotLineUpInputs lineUp = inputs.LineUp;
        var request = new RampConfinedRouteRequest
        {
            StartNodeId = startNode.Id,
            Destination = destNode,
            Category = lineUp.Category,
            WakeClass = lineUp.WakeClass,
            AircraftLengthFt = lineUp.AircraftLengthFt,
            Callsign = inputs.Aircraft.Callsign,
            AircraftType = inputs.Aircraft.AircraftType,
            OtherGroundAircraft = OtherGroundCandidates(lineUp),
            PlanLogLevel = lineUp.RouteLogLevel,
        };
        TaxiRoute? confined = RampLaneReposition.TryPlanRampConfinedRoute(groundLayout, request);
        TaxiRoute? route;
        string? rollReadback = null;
        if (
            (confined is { Segments.Count: 0 })
            && (startNode.Id == destNode.Id)
            && RampZeroSegmentRoll.IsAwayFrom(inputs.Aircraft.Position, destNode)
        )
        {
            // The taxi starts on the destination the aircraft stands away from: roll onto it, else route in inside the ramp.
            var request0 = new RampZeroSegmentRoll.Request(inputs.Aircraft, request, r => SetDestination(r, taxi));
            RampZeroSegmentRoll.Outcome planned = RampZeroSegmentRoll.Plan(groundLayout, request0);
            route = planned.Route;
            (string kind, _, string name) = DestinationDisplay(taxi, destNode);
            rollReadback = planned.IsRoll ? $"Taxi to {kind} {name}" : null;
        }
        else
        {
            route = confined is not null ? SetDestination(confined, taxi) : RampSpotLineUp(groundLayout, startNode, taxi, destNode, inputs);
        }

        outcome = new RampConfinedOutcome(route is null ? DestinationFailure(RampConfinedRefusal(taxi, destNode)) : null, rollReadback);
        return route;
    }

    /// <summary>
    /// The spot line-up onto <paramref name="spot"/> re-planned from the unconfined graph route, when it plans and stays
    /// inside the ramp (<see cref="StaysInsideTheRamp"/>); null otherwise, or when the destination is no spot.
    /// </summary>
    private static TaxiRoute? RampSpotLineUp(
        AirportGroundLayout layout,
        GroundNode startNode,
        TaxiCommand taxi,
        GroundNode spot,
        RampConfinedInputs inputs
    )
    {
        SpotLineUpInputs lineUp = inputs.LineUp;
        if (
            (spot.Type != GroundNodeType.Spot)
            || (TaxiPathfinder.FindRoute(layout, startNode.Id, spot.Id, lineUp.Category, lineUp.WakeClass) is not { } graph)
        )
        {
            return null;
        }

        TaxiRoute? lined = RampLaneReposition.TryPlanSpotLineUp(
            layout,
            SpotLineUpRequestFor(inputs.Aircraft, SetDestination(graph, taxi), spot, lineUp)
        );
        return (lined is not null) && StaysInsideTheRamp(lined, layout) ? lined : null;
    }

    /// <summary>Every edge the route drives is apron, a ramp taxilane or a free-space leg: no movement-area taxiway, no runway.</summary>
    private static bool StaysInsideTheRamp(TaxiRoute route, AirportGroundLayout layout)
    {
        var classification = MovementAreaClassification.For(layout);
        var nothingCleared = new HashSet<string>();
        return route.Segments.All(s =>
            !s.Edge.Edge.IsRunwayCenterline
            && !(layout.Nodes.TryGetValue(s.ToNodeId, out GroundNode? node) && (node.Type == GroundNodeType.RunwayHoldShort))
            && SegmentExpander.EdgeNames(s.Edge.Edge).All(name => !SegmentExpander.IsUnclearedMovementAreaName(name, nothingCleared, classification))
        );
    }

    /// <summary>
    /// The refusal of a plain TAXI to a gate or spot from inside the ramp that no route inside the ramp reaches:
    /// <c>Unable, need a route to spot 1. To auto-route it: TAXIAUTO $1</c> — the clearance must name the taxiways on the
    /// movement area, or the RPO can have the aircraft find its own way with TAXIAUTO.
    /// </summary>
    private static string RampConfinedRefusal(TaxiCommand taxi, GroundNode? destination)
    {
        (string kind, string sigil, string name) = DestinationDisplay(taxi, destination);
        return $"Unable, need a route to {kind} {name}. To auto-route it: TAXIAUTO {sigil}{name}";
    }

    /// <summary>How a gate or spot clearance names its destination: <c>("spot", "$", "1")</c>, <c>("gate", "@", "A10")</c>.</summary>
    private static (string Kind, string Sigil, string Name) DestinationDisplay(TaxiCommand taxi, GroundNode? destination) =>
        taxi.DestinationSpot is { } spot ? ("spot", "$", spot)
        : destination is { Type: GroundNodeType.Helipad } ? ("helipad", "@", taxi.DestinationParking!)
        : ("gate", "@", taxi.DestinationParking!);

    private static TaxiRoute? ResolveParkingRoute(
        TaxiResolveInputs inputs,
        GroundNode startNode,
        TaxiCommand taxi,
        StartContext start,
        out PathfindingFailure? failure
    )
    {
        AirportGroundLayout groundLayout = inputs.Layout;
        AircraftCategory category = inputs.Category;
        WakeTurbulenceData.WakeClass wakeClass = inputs.WakeClass;
        double aircraftLengthFt = inputs.AircraftLengthFt;
        double startHeadingTrueDeg = start.StartHeadingTrueDeg;
        StartPose startPose = start.StartPose;
        StartTaxiways startTaxiways = start.StartTaxiways;
        failure = null;

        string destLabel = taxi.DestinationSpot ?? taxi.DestinationParking!;
        GroundNode? destNode = FindTaxiDestinationNode(groundLayout, taxi);
        if (destNode is null)
        {
            failure = DestinationFailure($"Cannot find {(taxi.DestinationSpot is not null ? "spot" : "parking")} '{destLabel}'");
            return null;
        }

        var leg = new ParkingLeg(taxi, destNode, destLabel);
        if (taxi.Path.Count == 0)
        {
            return ResolveDirectParkingRoute(inputs, startNode, leg, out failure);
        }

        // Explicit path given — resolve it, then extend to destination via A*
        TaxiRoute? explicitRoute = TaxiPathfinder.ResolveExplicitPathDetailed(
            groundLayout,
            startNode.Id,
            taxi.Path,
            out failure,
            new ExplicitPathOptions
            {
                OccupiedTaxiway = startTaxiways.Occupied,
                ImpliedLeadTaxiway = startTaxiways.ImpliedLead,
                AircraftLengthFt = aircraftLengthFt,
                ExplicitHoldShorts = taxi.HoldShorts,
                DestinationRunway = taxi.DestinationRunway,

                DestinationHintNode = destNode,
                PathTurnHints = taxi.PathTurnHints,
                StartHeadingTrue = startHeadingTrueDeg,
                StartPose = startPose,
            },
            category,
            wakeClass
        );

        if (explicitRoute is null)
        {
            // The clearance named a spot the destination cannot be reached from (SFO "A $7B @E2": T7B's ramp end
            // has no edge to E2). Name the via rather than the graph node, so the refusal points at the clearance.
            failure = WithBlockedSpotVia(groundLayout, leg, failure);
            return null;
        }

        // Find where the explicit path ends. ResolveExplicitPath may have appended a
        // Shortest-A* extension to the parking destination (when SelectBestStopNode
        // cached one), so endNodeId may already be destNode.
        int endNodeId = explicitRoute.Segments.Count > 0 ? explicitRoute.Segments[^1].ToNodeId : startNode.Id;
        return ExtendExplicitParkingRoute(inputs, explicitRoute, endNodeId, leg, ref failure);
    }

    /// <summary>The gate, helipad or spot a parking clearance taxis to.</summary>
    /// <param name="Taxi">The working command.</param>
    /// <param name="Destination">The destination's node.</param>
    /// <param name="Label">The destination as the clearance names it.</param>
    private sealed record ParkingLeg(TaxiCommand Taxi, GroundNode Destination, string Label);

    /// <summary>A parking clearance with no explicit path: A* direct from <paramref name="startNode"/> to the destination.</summary>
    private static TaxiRoute? ResolveDirectParkingRoute(
        TaxiResolveInputs inputs,
        GroundNode startNode,
        ParkingLeg leg,
        out PathfindingFailure? failure
    )
    {
        (TaxiCommand taxi, GroundNode destNode, string destLabel) = leg;
        failure = null;

        // No explicit path — A* direct to destination
        TaxiRoute? route = TaxiPathfinder.FindRoute(inputs.Layout, startNode.Id, destNode.Id, inputs.Category, inputs.WakeClass);
        if (route is null)
        {
            failure = DestinationFailure($"No route to {(taxi.DestinationSpot is not null ? "spot" : "parking")} '{destLabel}'");
            return null;
        }

        return SetDestination(route, taxi);
    }

    /// <summary>
    /// Whether <c>TAXIAUTO @{stand}</c> would find a route from where <paramref name="aircraft"/> would start its taxi, with no
    /// other aircraft considered. True with nothing to judge from: an aircraft still flying or on its landing roll
    /// (<see cref="RunwayTaxiStart"/>), or a layout with no node. False for a stand the layout does not have.
    /// </summary>
    /// <param name="aircraft">The aircraft that would taxi.</param>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="stand">The stand's name.</param>
    internal static bool TaxiReachesStand(AircraftState aircraft, AirportGroundLayout layout, string stand)
    {
        var startRule = RunwayTaxiStart.Of(aircraft);
        if (!aircraft.IsOnGround || !startRule.FromCenterline)
        {
            return true;
        }

        var alone = TaxiStartTraffic.Of(aircraft, []);
        if (layout.PickTaxiStart(aircraft.Position, aircraft.TrueHeading, alone, startRule) is not { } start)
        {
            return true;
        }

        if ((layout.FindHelipadByName(stand) ?? layout.FindParkingByName(stand)) is not { } destination)
        {
            return false;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wakeClass = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        return TaxiPathfinder.FindRoute(layout, start.Node.Id, destination.Id, category, wakeClass) is not null;
    }

    /// <summary>
    /// The failure of an explicit parking path that names the spot via the destination cannot be reached from, in place of
    /// <paramref name="failure"/>; <paramref name="failure"/> itself otherwise.
    /// </summary>
    private static PathfindingFailure? WithBlockedSpotVia(AirportGroundLayout groundLayout, ParkingLeg leg, PathfindingFailure? failure)
    {
        (TaxiCommand taxi, _, string destLabel) = leg;
        if ((failure is { Kind: FailureKind.DestinationUnreachable }) && (LastSpotViaName(groundLayout, taxi.Path) is { } blockedVia))
        {
            string blockedKind = taxi.DestinationSpot is not null ? "spot" : "parking";
            failure = DestinationFailure($"Cannot reach {blockedKind} '{destLabel}' via {blockedVia}");
        }

        return failure;
    }

    /// <summary>
    /// Extends a resolved explicit parking path from <paramref name="endNodeId"/>, where it ends, to the destination by A*, keeping the
    /// explicit route's hold shorts, warnings, implied lanes and connector count. Null, with <paramref name="failure"/> set, when the
    /// destination cannot be reached from there.
    /// </summary>
    private static TaxiRoute? ExtendExplicitParkingRoute(
        TaxiResolveInputs inputs,
        TaxiRoute explicitRoute,
        int endNodeId,
        ParkingLeg leg,
        ref PathfindingFailure? failure
    )
    {
        AirportGroundLayout groundLayout = inputs.Layout;
        (TaxiCommand taxi, GroundNode destNode, string destLabel) = leg;

        // The materialised explicit route already carries the controller-facing warnings ("HS … not
        // applied", "taxiing via X — not in the route issued", connector notices) and its connector
        // count; the rebuild below must keep them or a parking clearance echoes none of them.
        List<TaxiRouteSegment> combined;
        List<HoldShortPoint> holdShorts;
        List<string> warnings = [.. explicitRoute.Warnings];
        if (endNodeId == destNode.Id)
        {
            combined = [.. explicitRoute.Segments];
            holdShorts = [.. explicitRoute.HoldShortPoints];
        }
        else
        {
            // Extend from end of explicit path to destination node via A*
            TaxiRoute? extension = TaxiPathfinder.FindRoute(groundLayout, endNodeId, destNode.Id, inputs.Category, inputs.WakeClass);
            if (extension is null)
            {
                Log.TryTaxiCannotExtendFromNodeTo(endNodeId, destLabel);
                string destKind = taxi.DestinationSpot is not null ? "spot" : "parking";
                string reachedBy = LastSpotViaName(groundLayout, taxi.Path) is { } via ? $"via {via}" : "from end of taxi route";
                failure = DestinationFailure($"Cannot reach {destKind} '{destLabel}' {reachedBy}");
                return null;
            }

            combined = [.. explicitRoute.Segments, .. extension.Segments];

            holdShorts = [.. explicitRoute.HoldShortPoints];
            HoldShortAnnotator.AddImplicitRunwayHoldShorts(groundLayout, extension.Segments, holdShorts, startPose: null);
            warnings.AddRange(extension.Warnings);
        }

        LogParkingRouteReversal(inputs, combined, destLabel);

        return SetDestination(
            new TaxiRoute
            {
                Segments = combined,
                HoldShortPoints = holdShorts,
                Warnings = warnings,
                ImpliedLanes = [.. explicitRoute.ImpliedLanes],
                ClearanceTaxiways = explicitRoute.ClearanceTaxiways,
                MandatoryConnectorCount = explicitRoute.MandatoryConnectorCount,
            },
            taxi
        );
    }

    /// <summary>Logs the first reversal (a→b immediately followed by b→a) in a combined parking route, which should have none.</summary>
    private static void LogParkingRouteReversal(TaxiResolveInputs inputs, List<TaxiRouteSegment> combined, string destLabel)
    {
        // Safety net: the route resolver should eliminate reversals (a→b immediately
        // followed by b→a), but warn if one slips through so we notice regressions rather
        // than quietly producing U-turns.
        for (int i = 0; (i + 1) < combined.Count; i++)
        {
            TaxiRouteSegment a = combined[i];
            TaxiRouteSegment b = combined[i + 1];
            if ((a.FromNodeId == b.ToNodeId) && (a.ToNodeId == b.FromNodeId))
            {
                Log.TryTaxiResolvedTaxiRouteToHas(inputs.ReversalLogLevel, destLabel, i, a.FromNodeId, a.ToNodeId, b.FromNodeId, b.ToNodeId);
                break;
            }
        }
    }

    private static TaxiRoute SetDestination(TaxiRoute route, TaxiCommand taxi)
    {
        // A clearance has exactly one destination: a spot named before a gate is a via in the path, not a second
        // destination (see ParseTaxiTokens). Both set would make the terminal phase — park or hold — ambiguous.
        if ((taxi.DestinationParking is not null) && (taxi.DestinationSpot is not null))
        {
            throw new InvalidOperationException(
                $"taxi clearance names both parking '{taxi.DestinationParking}' and spot '{taxi.DestinationSpot}' as its destination"
            );
        }

        // TaxiRoute uses init-only props, so return a new instance with destination set.
        return new TaxiRoute
        {
            Segments = route.Segments,
            HoldShortPoints = route.HoldShortPoints,
            Warnings = route.Warnings,
            ImpliedLanes = route.ImpliedLanes,
            ClearanceTaxiways = route.ClearanceTaxiways,
            MandatoryConnectorCount = route.MandatoryConnectorCount,
            DestinationParking = taxi.DestinationParking,
            DestinationSpot = taxi.DestinationSpot,
            DestinationParkingArea = route.DestinationParkingArea,
        };
    }

    /// <summary>
    /// <c>PUSH</c> in every form. During a pushback only a heading-only <c>PUSH FACE</c> / <c>PUSH TAIL</c> is taken,
    /// as an amendment (<see cref="TryAmendPushback"/>), unless the push is planned anew (<see cref="ReplansRunningPush"/>). A push
    /// still waiting on its stand for an aircraft in its path takes a new <c>PUSH</c> of any form (a bare push, a taxiway, a spot or
    /// a stand; a facing alone still amends it), re-planned from the stand round every parked aircraft, one parked late in its path
    /// included, its stand still its own. A tow that has moved and is held at rest (<see cref="IsHeldMidPush"/>) takes any form as a
    /// new push from where the aircraft stands, planned round every parked aircraft as one from off a stand is, its first move a
    /// reversal when it goes the other way from the tow's last motion, and the stand record follows the new terminus at once
    /// (<see cref="SetParkingSpotOnReplan"/>). Otherwise the form resolves to one tug goal — a bare push clears the stand, a
    /// facing turns onto it, a taxiway is pushed straight back to or lined up on, a gate or spot is reached — and
    /// <see cref="TugMovePlanner"/> plans the move from where the aircraft is. A refused plan leaves the aircraft untouched.
    /// </summary>
    /// <param name="aircraft">The aircraft to push.</param>
    /// <param name="push">The parsed command.</param>
    /// <param name="groundLayout">The airport's ground layout, or null when it has none.</param>
    /// <param name="listAircraft">Every aircraft in the world, for <see cref="OverlapRefusal"/>; null when the caller has no world.</param>
    /// <param name="activeRunways">The room's active runways, for the phases the tow installs.</param>
    /// <returns>The push's acceptance, or why it was refused.</returns>
    internal static CommandResult TryPushback(
        AircraftState aircraft,
        PushbackCommand push,
        AirportGroundLayout? groundLayout,
        Func<IReadOnlyList<AircraftState>>? listAircraft,
        ActiveRunways activeRunways
    )
    {
        if (PushRefusedOrAmended(aircraft, push, groundLayout, listAircraft) is { } answered)
        {
            return answered;
        }

        PushResolution resolved = ResolvePushTarget(aircraft, push, groundLayout);
        if (resolved.Target is not { } target)
        {
            return new CommandResult(false, resolved.Refusal);
        }

        TugRequest request = PushRequestFor(aircraft, push, target, groundLayout, listAircraft);
        PushbackPose start = request.Start;
        bool atStand = request.StartsAtStand;
        PushbackPhase? heldTow = HeldTowToReplan(aircraft, atStand);
        TugPlan? plan = TugMovePlanner.Plan(groundLayout, request, out string refusal);
        if (plan is null)
        {
            return PlannerRefusal(
                groundLayout,
                new RefusedPush(aircraft.Callsign, request, refusal, push, p => OverlapRefusal(aircraft, p, listAircraft))
            );
        }

        if (OverlapRefusal(aircraft, plan, listAircraft) is { } refused)
        {
            return refused;
        }

        TugAmendment? amendment = atStand ? TugAmendment.For(target.Goal, start) : null;
        string? standNote = push.Forced ? null : TaxiOutStandNote(aircraft, groundLayout);
        InstallTugMove(aircraft, groundLayout, plan, new TugTow(target.Terminus, amendment, KeptPlanOf([target.Goal]), push.Forced), activeRunways);
        SetParkingSpotOnReplan(aircraft, heldTow, target.Terminus);
        return PushAccepted(CanonicalCommandType.Pushback, WithRpoNote(target.Readback(plan), standNote), plan, atStand);
    }

    /// <summary>
    /// The tug request a <c>PUSH</c> to <paramref name="target"/> plans: from where the aircraft stands, off its own stand when it
    /// is still on it (<see cref="StartsOnOwnStand"/>), round the parked aircraft near it and beyond, after the last motion of a
    /// held tow it re-plans (<see cref="HeldTowToReplan"/>).
    /// </summary>
    private static TugRequest PushRequestFor(
        AircraftState aircraft,
        PushbackCommand push,
        PushTarget target,
        AirportGroundLayout? groundLayout,
        Func<IReadOnlyList<AircraftState>>? listAircraft
    )
    {
        bool atStand = StartsOnOwnStand(aircraft);
        return new TugRequest
        {
            Start = PoseOf(aircraft),
            StartsAtStand = atStand,
            StandName = atStand ? aircraft.Ground.ParkingSpot : null,
            Footprint = AircraftFootprint.FromType(aircraft.AircraftType),
            MovementArea = groundLayout is null ? null : MovementAreaClassification.For(groundLayout),
            Goals = [target.Goal],
            ParkedNeighbours = ParkedNeighboursNear(aircraft, listAircraft),
            DistantNeighbours = ParkedNeighboursBeyond(aircraft, listAircraft),
            FinalFacingTrueDeg = target.FinalFacingTrueDeg,
            PreviousKind = LastTugMotionKind(HeldTowToReplan(aircraft, atStand)),
            Forced = push.Forced,
        };
    }

    /// <summary>
    /// The answer to a <c>PUSH</c> that is not planned as a new push: refused while a cleared tow brakes to rest, taken as an
    /// amendment during a pushback (<see cref="TryAmendPushback"/>) that is not planned anew (<see cref="ReplansRunningPush"/>), and
    /// refused for an aircraft neither at its stand nor holding after a push. Null when the push is planned.
    /// </summary>
    private static CommandResult? PushRefusedOrAmended(
        AircraftState aircraft,
        PushbackCommand push,
        AirportGroundLayout? groundLayout,
        Func<IReadOnlyList<AircraftState>>? listAircraft
    )
    {
        // A cleared tow still braking to rest has no push-off left to amend and takes no new push until it stops.
        if (aircraft.Phases?.CurrentPhase is TugReleasePhase)
        {
            return new CommandResult(false, "Unable, tug stopping");
        }

        if (aircraft.Phases is { CurrentPhase: PushbackPhase running } phases)
        {
            return ReplansRunningPush(aircraft, phases, running, push) ? null : TryAmendPushback(aircraft, phases, push, groundLayout, listAircraft);
        }

        if (!StandPresence.IsStillOnStand(aircraft) && (aircraft.Phases?.CurrentPhase is not HoldingAfterPushbackPhase))
        {
            return new CommandResult(false, "Pushback requires aircraft to be at parking");
        }

        return null;
    }

    /// <summary>
    /// Whether a <c>PUSH</c> given during a pushback is planned anew rather than taken as an amendment: the tow is held at a stop
    /// after moving (<see cref="IsHeldMidPush"/>), or the push waits on its stand (<see cref="StandPresence.PushWaitsOnStand"/>) for an
    /// aircraft in its path (<see cref="AircraftGroundOps.TowWaitsFor"/>) and is given any form but a facing alone
    /// (<see cref="IsFacingOnlyAmendment"/>), or a forced push (<c>PUSHF</c>) of any form. That one is planned from the stand as if the
    /// aircraft were parked, round every parked aircraft (one that parked late in its path included), and its stand stays its own; a
    /// <c>PUSH FACE</c> or <c>PUSH TAIL</c> alone amends the waiting push, and a push with nothing waited for takes only that amendment.
    /// </summary>
    private static bool ReplansRunningPush(AircraftState aircraft, PhaseList phases, PushbackPhase running, PushbackCommand push) =>
        IsHeldMidPush(aircraft, phases, running)
        || (StandPresence.PushWaitsOnStandForAircraft(aircraft) && (push.Forced || !IsFacingOnlyAmendment(push)));

    /// <summary>
    /// Whether the <c>PUSH</c> names only a facing (<c>PUSH FACE N</c>, <c>PUSH TAIL S</c>): a heading with no taxiway, facing
    /// taxiway or destination, the one form a push under way takes as an amendment (<see cref="TryAmendPushback"/>).
    /// </summary>
    private static bool IsFacingOnlyAmendment(PushbackCommand push) =>
        (push.Taxiway is null) && (push.FacingTaxiway is null) && (push.Destination is null) && (push.MagneticHeading is not null);

    /// <summary>
    /// Whether a new tug move starts on the aircraft's own stand: it is still on it (<see cref="StandPresence.IsStillOnStand"/>), or
    /// its push off the stand has not moved it yet (<see cref="StandPresence.PushWaitsOnStand"/>).
    /// </summary>
    private static bool StartsOnOwnStand(AircraftState aircraft) =>
        StandPresence.IsStillOnStand(aircraft) || StandPresence.PushWaitsOnStand(aircraft);

    /// <summary>
    /// The running push a new <c>PUSH</c> re-plans from where it stands, or null: none from the stand, where a push that has not
    /// moved the aircraft is replaced as if it were parked (its stand stays its own and it has no last motion).
    /// </summary>
    private static PushbackPhase? HeldTowToReplan(AircraftState aircraft, bool atStand) =>
        atStand ? null : aircraft.Phases?.CurrentPhase as PushbackPhase;

    /// <summary>
    /// The last tug motion a new tug move follows (<see cref="LastTugMotionKind"/>): none from the stand, where a push that has not
    /// moved the aircraft left no motion behind.
    /// </summary>
    private static PushbackLegKind? PreviousTugMotionKind(AircraftState aircraft, bool atStand) =>
        atStand ? null : LastTugMotionKind(aircraft.Phases?.CurrentPhase);

    /// <summary>
    /// Whether a tow under way has moved the aircraft (<see cref="PushbackPhase.TowHasMoved"/>), is held at a stop
    /// (<see cref="AircraftGroundOps.SpeedLimit"/> 0) and has braked to rest (<see cref="TugReleasePhase.AtRestKts"/>): the RPO's
    /// new <c>PUSH</c> then replaces it. A push that has not moved off its stand is not (it waits on the stand), nor a tow from
    /// off a stand held before its first foot, nor one still rolling to the hold.
    /// </summary>
    private static bool IsHeldMidPush(AircraftState aircraft, PhaseList phases, PushbackPhase running) =>
        PushbackPhase.TowHasMoved(phases, running) && (aircraft.Ground.SpeedLimit is <= 0.0) && (aircraft.GroundSpeed <= TugReleasePhase.AtRestKts);

    /// <summary>
    /// Records the stand a held tow re-planned mid-push (<see cref="IsHeldMidPush"/>) ends on, at once, since the tow has already
    /// moved the aircraft off its stand (<see cref="AircraftGroundOps.ParkingSpot"/>): the terminus stand when the new tow ends on
    /// one, else none. Nothing for a push not under tow, which <see cref="SetParkingSpotAtEnd"/> records.
    /// </summary>
    /// <param name="aircraft">The aircraft re-planned.</param>
    /// <param name="heldTow">The held tow the new one replaced, or null for a push not under tow.</param>
    /// <param name="terminus">Where the new tow ends.</param>
    private static void SetParkingSpotOnReplan(AircraftState aircraft, PushbackPhase? heldTow, TugTerminus terminus)
    {
        if (heldTow is not null)
        {
            aircraft.Ground.ParkingSpot = terminus.Kind == TugTerminusKind.Stand ? terminus.Name : null;
        }
    }

    /// <summary>
    /// The RPO note for a push off a taxi-out stand (<see cref="ParkedStandDeparture"/>), naming the stand:
    /// <c>(GA20 is a taxi-out stand)</c>. The push is still made; the note tells the RPO the stand is normally left
    /// under the aircraft's own power. Null on any other stand and off a stand. Read before the tow is installed, while
    /// the aircraft is still at its stand.
    /// </summary>
    private static string? TaxiOutStandNote(AircraftState aircraft, AirportGroundLayout? groundLayout) =>
        ParkedStandDeparture.Of(aircraft, groundLayout) == StandDeparture.TaxiOut ? $"({aircraft.Ground.ParkingSpot} is a taxi-out stand)" : null;

    /// <summary>
    /// The warnings a TAXI / TAXIAUTO response lists: the route's own, then, when the route ends at a stand another aircraft
    /// occupies (<see cref="AirportGroundLayout.StandOccupant"/>), <c>stand FDX1 occupied by FDX440</c>. The aircraft still
    /// taxis; the ground conflict detector holds it short of the occupied stand.
    /// </summary>
    /// <param name="route">The route cleared.</param>
    /// <param name="layout">The airport it is on.</param>
    /// <param name="traffic">The aircraft and the other aircraft on the ground.</param>
    /// <returns>The warnings, in that order.</returns>
    private static List<string> ResponseWarnings(TaxiRoute route, AirportGroundLayout layout, TaxiStartTraffic traffic)
    {
        if ((route.DestinationParking is not { } standName) || (layout.StandOccupant(standName, traffic) is not { } occupant))
        {
            return route.Warnings;
        }

        return [.. route.Warnings, $"stand {standName} occupied by {occupant}"];
    }

    /// <summary>
    /// The warnings a TAXI / TAXIAUTO response carries (<see cref="ResponseWarnings"/>): on the response line when the result
    /// reaches the controller who issued it, else on the aircraft's amber line (<see cref="AircraftState.PendingWarnings"/>),
    /// which the client prefixes with the callsign. A scripted, deferred or queued TAXI answers no one, so its warnings would
    /// otherwise be lost.
    /// </summary>
    /// <param name="aircraft">The aircraft cleared to taxi.</param>
    /// <param name="route">The route it is cleared on.</param>
    /// <param name="layout">The airport it is on.</param>
    /// <param name="traffic">The aircraft and the other aircraft on the ground.</param>
    /// <param name="resultReachesController">The response line reaches the controller who issued the TAXI.</param>
    /// <returns>The warnings to append to the response line: all of them, or none when they went to the amber line.</returns>
    private static IReadOnlyList<string> RouteWarningsFor(
        AircraftState aircraft,
        TaxiRoute route,
        AirportGroundLayout layout,
        TaxiStartTraffic traffic,
        bool resultReachesController
    )
    {
        IReadOnlyList<string> warnings = ResponseWarnings(route, layout, traffic);
        if (resultReachesController)
        {
            return warnings;
        }

        aircraft.PendingWarnings.AddRange(warnings);
        return [];
    }

    /// <summary>
    /// The readback <paramref name="msg"/> with the RPO-only notes a TAXI / TAXIAUTO response carries after it: the
    /// route's <paramref name="warnings"/> as <c> [w1; w2]</c>, the implicit crossing as <c> (cross X)</c>, then the
    /// push-back note. Each is left out when there is none.
    /// </summary>
    /// <param name="msg">The readback sentence.</param>
    /// <param name="warnings">The route's warnings, in route order.</param>
    /// <param name="implicitCrossLabel">The runway implicitly crossed by this clearance, or null.</param>
    /// <param name="pushBackNote">The stand's push-back note, or null.</param>
    /// <returns>The response text.</returns>
    private static string WithResponseNotes(string msg, IReadOnlyList<string> warnings, string? implicitCrossLabel, string? pushBackNote)
    {
        if (warnings.Count > 0)
        {
            msg += " [" + string.Join("; ", warnings) + "]";
        }

        if (implicitCrossLabel is not null)
        {
            msg += $" (cross {implicitCrossLabel})";
        }

        if (pushBackNote is not null)
        {
            msg += $" {pushBackNote}";
        }

        return msg;
    }

    /// <summary><paramref name="readback"/> with <paramref name="note"/> after its own RPO note, if any; unchanged when the note is null.</summary>
    private static PushReadback WithRpoNote(PushReadback readback, string? note) =>
        note is null ? readback : readback with { RpoNote = readback.RpoNote is { } first ? $"{first} {note}" : note };

    /// <summary>
    /// A push the planner refused. A plain <c>PUSH</c> / <c>PUSHM</c> that its forced form would get past — the same
    /// request planned with <see cref="TugRequest.Forced"/>, and that plan passing the check the command makes before it
    /// installs one (<see cref="RefusedPush.InstallRefusal"/>) — says so after the reason, with the command to send:
    /// <c>Unable, the move to spot 6A would put the aircraft on taxiway A. To force it: PUSHF $6A</c>. A refusal forcing
    /// cannot get past, and every refusal of a forced push, is returned as it stands.
    /// </summary>
    /// <param name="groundLayout">The layout the push was planned on.</param>
    /// <param name="refused">The refused push.</param>
    /// <returns>The refusal.</returns>
    private static CommandResult PlannerRefusal(AirportGroundLayout? groundLayout, RefusedPush refused)
    {
        if (refused.Request.Forced || !ForcedFormWouldInstall(groundLayout, refused))
        {
            return new CommandResult(false, refused.Refusal);
        }

        ParsedCommand forced = refused.Command switch
        {
            PushbackCommand push => push with { Forced = true },
            PushbackMultiCommand move => move with { Forced = true },
            _ => throw new ArgumentException($"A {refused.Command.GetType().Name} is not a push", nameof(refused)),
        };
        string separator = refused.Refusal.EndsWith('.') ? " " : ". ";
        return new CommandResult(false, $"{refused.Refusal}{separator}To force it: {CommandDescriber.DescribeCommand(forced)}");
    }

    /// <summary>
    /// Whether the refused push's forced form would be installed: its plan exists and the command's install check passes
    /// it. The plan is a probe for the suggestion, never installed; the log marks it as one.
    /// </summary>
    private static bool ForcedFormWouldInstall(AirportGroundLayout? groundLayout, RefusedPush refused)
    {
        Log.TugMoveSuggestionProbePlanningTheForced(refused.Callsign);
        TugPlan? plan = TugMovePlanner.Plan(groundLayout, refused.Request with { Forced = true }, out _);
        return (plan is not null) && (refused.InstallRefusal(plan) is null);
    }

    /// <summary>A push the planner refused, with what deciding whether to suggest its forced form needs.</summary>
    /// <param name="Callsign">The aircraft's callsign, for the log.</param>
    /// <param name="Request">The refused request.</param>
    /// <param name="Refusal">The planner's reason.</param>
    /// <param name="Command">The command as issued; its forced form is what the suggestion names.</param>
    /// <param name="InstallRefusal">
    /// The check the command makes on a plan before installing it — the start overlap (<see cref="OverlapRefusal"/>) for a
    /// new tow, none for an amendment — returning its refusal, or null when the plan may be installed.
    /// </param>
    private sealed record RefusedPush(
        string Callsign,
        TugRequest Request,
        string Refusal,
        ParsedCommand Command,
        Func<TugPlan, CommandResult?> InstallRefusal
    );

    /// <summary>Logs each rule an installed forced tow's plan overrode (<see cref="TugPlan.ForcedOverrides"/>).</summary>
    private static void LogForcedOverrides(AircraftState aircraft, TugPlan plan)
    {
        foreach (TugForcedOverride forced in plan.ForcedOverrides)
        {
            Log.TugMoveTugMoveForcedPastA(aircraft.Callsign, forced);
        }
    }

    /// <summary>
    /// An accepted <c>PUSH</c> or <c>PUSHM</c>: the response text is the readback sentence, capitalised, then its RPO
    /// note and the plan's notes (<see cref="WithPushNotes"/>); the pilot's readback
    /// (<see cref="CommandResult.PilotReadback"/>) is the same sentence without any note, so the two cannot drift.
    /// </summary>
    /// <param name="command">
    /// The push's command type, <see cref="CanonicalCommandType.Pushback"/> or <see cref="CanonicalCommandType.PushbackMulti"/>.
    /// </param>
    /// <param name="readback">What the push reads back.</param>
    /// <param name="plan">The accepted plan.</param>
    /// <param name="atStand">
    /// The push starts on the aircraft's own stand: a neighbour it passes is noted as waited for at the gate rather than held
    /// short of (<see cref="WithPushNotes"/>, <see cref="PushNote"/>).
    /// </param>
    /// <returns>The acceptance.</returns>
    private static CommandResult PushAccepted(CanonicalCommandType command, PushReadback readback, TugPlan plan, bool atStand)
    {
        string sentence = char.ToUpperInvariant(readback.Words.Terminal[0]) + readback.Words.Terminal[1..];
        string message = readback.RpoNote is { } note ? $"{sentence} {note}" : sentence;
        return CommandDispatcher.Ok(WithPushNotes(message, plan, atStand)) with
        {
            PilotReadback = new HandlerReadback(command, readback.Words.ToSpeech()),
        };
    }

    /// <summary>
    /// What a push reads back: the sentence (<see cref="PushReadbackPhrases"/>), lower-case as a pilot readback clause,
    /// and the RPO-only note, if any.
    /// </summary>
    private sealed record PushReadback(PushWords Words, string? RpoNote);

    /// <summary>A stand by kind: <c>gate 4A</c>, or <c>helipad H1</c> for a helipad.</summary>
    private static PushWords StandWords(GroundNode stand, string name) =>
        PushWords.Named(stand.Type == GroundNodeType.Helipad ? "helipad" : "gate", name);

    /// <summary>A resolved tug goal by kind: <c>gate 4A</c> / <c>helipad H1</c>, <c>spot 6A</c>, or <c>node 1926</c>.</summary>
    private static PushWords GoalWords(TugGoal goal) =>
        goal.Kind switch
        {
            TugGoalKind.Stand => StandWords(goal.Node!, TugGoalName(goal)),
            TugGoalKind.Spot => PushWords.Named("spot", TugGoalName(goal)),
            _ => PushWords.Named("node", goal.Node!.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };

    /// <summary>A marked point's goal for the pushed aircraft, the facing converted to true at its position.</summary>
    private static TugGoal MarkedPointGoal(AircraftState aircraft, PushFreePose pose, MagneticHeading? otherFacing, string label) =>
        ResolveMarkedPointGoal(pose, otherFacing, aircraft.Position, label);

    /// <summary>
    /// A marked point's goal: a node minted at the point (<see cref="VirtualNode.Create"/>, so the same position is the
    /// same node), on the point's own facing or else <paramref name="otherFacing"/> (a <c>FACE</c>/<c>TAIL</c>, or a
    /// <c>PUSHM</c>'s final facing), converted to true as every facing the controller names is.
    ///
    /// <para>Public because the ground view's push-route preview resolves the marked points of the command it is about
    /// to send through this same body, so the drawn path and the executed move convert the facing identically.</para>
    /// </summary>
    /// <param name="pose">The marked point.</param>
    /// <param name="otherFacing">The command's facing when the point carries none of its own, or null.</param>
    /// <param name="declinationAt">Where the magnetic facing is converted to true: the pushed aircraft's position.</param>
    /// <param name="label">How the readback names the point.</param>
    /// <returns>The goal.</returns>
    public static TugGoal ResolveMarkedPointGoal(PushFreePose pose, MagneticHeading? otherFacing, LatLon declinationAt, string label)
    {
        MagneticHeading? facing = pose.Facing ?? otherFacing;
        double? facingTrueDeg = facing is { } magnetic ? MagneticDeclination.MagneticToTrue(magnetic.Degrees, declinationAt) : null;
        string? facingWord = facing is { } named ? GroundCommandParser.CardinalWord(named) : null;
        return TugGoal.FreePose(VirtualNode.Create(pose.Latitude, pose.Longitude), facingWord, pose.Facing is null ? null : facingTrueDeg, label);
    }

    /// <summary>
    /// How a refusal names the marked point at <paramref name="index"/> among a push's targets: <c>the marked point</c>
    /// when it is the only one, <c>marked point 2</c> among several. Public so the ground view's push-route preview
    /// labels its marked points as the executed command does, and so refuses them in the same words.
    /// </summary>
    /// <param name="legs">The push's targets, in order.</param>
    /// <param name="index">The target, a marked point.</param>
    /// <returns>The label.</returns>
    public static string MarkedPointLabel(IReadOnlyList<PushDestination> legs, int index) =>
        PushReadbackPhrases.MarkedPointLabel(PushReadbackPhrases.MarkedPointNumber(legs, index));

    /// <summary>
    /// <c>Push to spot 7A</c> with the push's facing; with none, the RPO note names the taxiway the spot's nose-out facing
    /// points toward (<c>(nose out toward A)</c>), or nothing when the layout cannot name it.
    /// </summary>
    private static PushReadback SpotReadback(PushbackCommand push, GroundNode spot, string name)
    {
        PushWords words = PushReadbackPhrases.ToSpot(push, name);
        string? note =
            (!HasFacing(push) && AirportGroundLayout.TryGetSpotOutboundTaxiway(spot, out string outboundTaxiway))
                ? $"(nose out toward {outboundTaxiway})"
                : null;
        return new PushReadback(words, note);
    }

    /// <summary>
    /// The push readback with the plan's notes for the RPO appended as parentheticals: each <see cref="TugPlan.Warnings"/>
    /// entry, then, when the facing taxiway's junction is far (<see cref="TugPlan.FacingTaxiwayIsFar"/>), that the facing
    /// only chose the direction. The readback is the RPO terminal's text; the pilot's readback
    /// (<see cref="CommandResult.PilotReadback"/>) never carries these.
    /// </summary>
    /// <param name="readback">The readback without notes.</param>
    /// <param name="plan">The accepted plan.</param>
    /// <param name="atStand">
    /// The push starts on the aircraft's own stand: a neighbour it passes is noted as waited for at the gate rather than held
    /// short of (<see cref="PushNote"/>).
    /// </param>
    /// <returns>The readback, followed by its notes when there are any.</returns>
    private static string WithPushNotes(string readback, TugPlan plan, bool atStand)
    {
        List<string> notes = [.. plan.Warnings.Select(warning => PushNote(warning, atStand))];
        if (plan.FacingTaxiwayIsFar && (plan.FacingTaxiwayName is { } facingTaxiway) && (plan.FacingJunctionNoteFt is { } junctionFt))
        {
            notes.Add($"({facingTaxiway} is {junctionFt:F0} ft away; facing only)");
        }

        notes.AddRange(plan.ForcedOverrides.Select(ForcedNote));
        return notes.Count == 0 ? readback : readback + " " + string.Join(" ", notes);
    }

    /// <summary>The RPO note for one rule a forced tow overrode (<see cref="TugPlan.ForcedOverrides"/>).</summary>
    private static string ForcedNote(TugForcedOverride forced) =>
        forced switch
        {
            TugForcedEntersTaxiway entered => $"(forced: tow enters taxiway {entered.Taxiway}, coordinate with ground)",
            TugForcedOvershootsTaxiway overshot => $"(forced: tow runs past taxiway {overshot.Taxiway}, coordinate with ground)",
            TugForcedFoulsTaxiway foul => $"(forced: {FootprintPartName(foul.Part)} fouls taxiway {foul.Taxiway}, coordinate with ground)",
            TugForcedPassesNeighbour { ClosestFt: <= 0.0 } overlaps => $"(forced: overlaps {overlaps.Callsign})",
            TugForcedPassesNeighbour passes => $"(forced: passes {Math.Floor(passes.ClosestFt):F0} ft from {passes.Callsign})",
            TugForcedOverswings swing => $"(forced: nose swings {swing.SwingDeg:F0}°, lane needs {swing.LaneTurnDeg:F0}°)",
            TugForcedIgnoresParked => "(forced: will not stop for parked aircraft)",
            _ => throw new InvalidOperationException($"No push readback note for a {forced.GetType().Name}"),
        };

    /// <summary>
    /// The RPO note for one <see cref="TugPlanWarning"/>. A neighbour the push passes is waited for on the stand when the push
    /// starts there (<paramref name="atStand"/>: <c>(waits at the gate for UAL300)</c>), and held short of otherwise.
    /// </summary>
    private static string PushNote(TugPlanWarning warning, bool atStand) =>
        warning switch
        {
            TugFoulsTaxiwayWarning foul => $"({FootprintPartName(foul.Part)} will foul taxiway {foul.Taxiway}, coordinate with ground)",
            TugLongTowWarning tow => $"(tows {tow.TowFt:F0} ft; long push)",
            TugLongPushWarning longPush => $"(taxiway {longPush.Taxiway} is {longPush.DistanceFt:F0} ft away; long push)",
            TugPassesNeighbourWarning passes when atStand => $"(waits at the gate for {passes.Callsign})",
            TugPassesNeighbourWarning passes => $"(holds short of {passes.Callsign})",
            TugPassesCloseWarning close => $"(passes close to {close.Aircraft})",
            TugTaxiOutBlockedWarning blocked => $"(taxi out blocked by {blocked.Aircraft})",
            TugTurnedStopWarning turned => TurnedStopNote(turned),
            TugStopsInTaxiwayClearanceWarning stops => $"(stops in taxiway {stops.Taxiway}'s clearance)",
            _ => throw new InvalidOperationException($"No push readback note for a {warning.Kind} warning"),
        };

    /// <summary>
    /// The RPO note for a push moved to another stop that faces another way, both ways as the compass word of the magnetic
    /// heading: <c>(ends facing north, not south, to clear UAL300 at F10)</c>.
    /// </summary>
    private static string TurnedStopNote(TugTurnedStopWarning turned)
    {
        string faces = NoseWord(turned.End);
        string usual = NoseWord(turned.End with { NoseTrueDeg = turned.UsualNoseTrueDeg });
        return $"(ends facing {faces}, not {usual}, to clear {turned.Aircraft})";
    }

    /// <summary>The way a pose's nose points, as the 8-point compass word of its magnetic heading.</summary>
    internal static string NoseWord(PushbackPose pose) =>
        GroundCommandParser.CardinalWord(new MagneticHeading(MagneticDeclination.TrueToMagnetic(pose.NoseTrueDeg, pose.Position)));

    private static string FootprintPartName(TugFootprintPart part) =>
        part switch
        {
            TugFootprintPart.Nose => "nose",
            TugFootprintPart.Tail => "tail",
            TugFootprintPart.LeftWing => "left wing",
            TugFootprintPart.RightWing => "right wing",
            _ => throw new ArgumentOutOfRangeException(nameof(part), part, "Unknown aircraft footprint part"),
        };

    /// <summary>
    /// What a <c>PUSH</c> form asks for: the goal, an explicit final facing, where it ends, and its readback given the
    /// accepted plan (a bare push notes the nose the plan ends on; a bare push onto a taxiway reads back how it gets there).
    /// </summary>
    private sealed record PushTarget(TugGoal Goal, double? FinalFacingTrueDeg, TugTerminus Terminus, Func<TugPlan, PushReadback> Readback);

    /// <summary>A resolved <c>PUSH</c> form, or why it cannot be resolved.</summary>
    private readonly record struct PushResolution(PushTarget? Target, string Refusal)
    {
        internal static PushResolution Refused(string refusal) => new(null, refusal);

        internal static PushResolution Of(PushTarget target) => new(target, string.Empty);
    }

    /// <summary>What a tug move leaves the aircraft doing, and on which stand when it parks.</summary>
    private enum TugTerminusKind
    {
        /// <summary>Parked on a stand: <see cref="AtParkingPhase"/>, with the stand as its parking spot.</summary>
        Stand,

        /// <summary>Holding on a ramp spot: <see cref="HoldingAfterPushbackPhase"/>, with no parking spot.</summary>
        Spot,

        /// <summary>Holding anywhere else: <see cref="HoldingAfterPushbackPhase"/>, parking spot untouched.</summary>
        Hold,
    }

    /// <summary>
    /// Where a tug move ends: the phase it leaves the aircraft in, the stand it parks on or the spot it holds on, and the
    /// taxiway its completion records as the aircraft's.
    /// </summary>
    /// <param name="Kind">What the move leaves the aircraft doing.</param>
    /// <param name="Name">
    /// The stand's name, upper-cased, for a move that parks; the spot's name for one that ends on a spot (null for an
    /// unnamed spot node); null otherwise.
    /// </param>
    /// <param name="EndTaxiway">
    /// The taxiway the final goal names — a push onto a taxiway ends on it — or null for every other tow; the last move's
    /// completion records it as the aircraft's (<see cref="PushbackPhase.EndTaxiway"/>).
    /// </param>
    private readonly record struct TugTerminus(TugTerminusKind Kind, string? Name, string? EndTaxiway)
    {
        internal static TugTerminus AtStand(string name) => new(TugTerminusKind.Stand, name.ToUpperInvariant(), null);

        internal static TugTerminus OnSpot(string? spotName) => new(TugTerminusKind.Spot, spotName, null);

        /// <summary>Holding where the tow ends, recording <paramref name="endTaxiway"/> (null off a taxiway) as the aircraft's taxiway.</summary>
        internal static TugTerminus Holding(string? endTaxiway) => new(TugTerminusKind.Hold, null, endTaxiway);
    }

    private static PushResolution ResolvePushTarget(AircraftState aircraft, PushbackCommand push, AirportGroundLayout? groundLayout)
    {
        if (push.Destination?.NodeId is { } nodeId)
        {
            return ResolvePushToNode(aircraft, push, groundLayout, nodeId);
        }

        if (push.Destination?.FreePose is { } pose)
        {
            return ResolvePushToMarkedPoint(aircraft, push, groundLayout, pose);
        }

        if (push.Destination is { } destination)
        {
            return ResolvePushToStandOrSpot(aircraft, push, destination, groundLayout);
        }

        if (push.Taxiway is not null)
        {
            return ResolvePushToTaxiway(aircraft, push, groundLayout);
        }

        if (push.MagneticHeading is not { } heading)
        {
            return PushResolution.Of(new PushTarget(TugGoal.Clear(), null, TugTerminus.Holding(null), StraightBackReadback));
        }

        // The controller names a magnetic facing; the planner works in degrees true.
        double facingTrueDeg = MagneticDeclination.MagneticToTrue(heading.Degrees, aircraft.Position);
        var readback = new PushReadback(PushReadbackPhrases.Back(heading, push.IsTail), null);
        return PushResolution.Of(new PushTarget(TugGoal.Facing(facingTrueDeg), null, TugTerminus.Holding(null), _ => readback));
    }

    /// <summary>
    /// A bare <c>PUSH</c>: <c>Push straight back</c>, or <c>Push back angled 6° right</c> for a push angled from the stand
    /// (<see cref="PushReadbackPhrases.AngledBack"/>), with the nose the plan ends on for the RPO as the 8-point compass
    /// word of its magnetic heading (<c>(nose west)</c>).
    /// </summary>
    private static PushReadback StraightBackReadback(TugPlan plan) =>
        new(
            plan.AngledPushDeg is { } turnDeg ? PushReadbackPhrases.AngledBack(turnDeg) : PushReadbackPhrases.StraightBack(),
            $"(nose {NoseWord(plan.End)})"
        );

    /// <summary>
    /// A bare <c>PUSH &lt;taxiway&gt;</c>, read back as the plan reaches the taxiway: <c>Push onto A, nose along A</c> for
    /// a taxiway alongside the push, else <c>Push straight back to taxiway A</c>.
    /// </summary>
    private static PushReadback StraightBackToTaxiwayReadback(string taxiway, TugPlan plan)
    {
        PushWords words =
            plan.TaxiwayApproach == TugTaxiwayApproach.Alongside
                ? PushReadbackPhrases.AlongsideTaxiway(taxiway)
                : PushReadbackPhrases.StraightBackToTaxiway(taxiway);
        return new PushReadback(words, null);
    }

    /// <summary>
    /// <c>PUSH &lt;taxiway&gt;</c> pushes straight back until the aircraft reaches the taxiway; with a facing taxiway or
    /// a <c>FACE</c> it lines up on the taxiway's centreline through the taxiway's exit node instead.
    /// </summary>
    private static PushResolution ResolvePushToTaxiway(AircraftState aircraft, PushbackCommand push, AirportGroundLayout? groundLayout)
    {
        if (groundLayout is null)
        {
            return PushResolution.Refused("No airport ground layout available");
        }

        string taxiway = push.Taxiway!;
        GroundNode? exitNode = groundLayout.FindExitByTaxiway(aircraft.Position, taxiway);
        if (exitNode is null)
        {
            return PushResolution.Refused($"Cannot find taxiway '{taxiway}' near aircraft");
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushbackTargetTaxiwayAtNode(aircraft.Callsign, taxiway, exitNode.Id, exitNode.Position.Lat, exitNode.Position.Lon);
        }

        if ((push.FacingTaxiway is null) && (push.MagneticHeading is null))
        {
            return PushResolution.Of(
                new PushTarget(
                    TugGoal.StraightBackTo(exitNode, taxiway),
                    null,
                    TugTerminus.Holding(taxiway),
                    plan => StraightBackToTaxiwayReadback(taxiway, plan)
                )
            );
        }

        if (ResolveTaxiwayFacingTrueDeg(aircraft, push, groundLayout, exitNode) is not { } facingTrueDeg)
        {
            return PushResolution.Refused($"Cannot find facing taxiway '{push.FacingTaxiway}' near {taxiway}");
        }

        // The readback words the facing the controller named — the cardinal or taxiway typed, not the snapped edge heading.
        TugGoal goal = TugGoal.TaxiwayLine(exitNode, taxiway, facingTrueDeg) with
        {
            FacingTaxiwayName = push.FacingTaxiway,
        };
        var readback = new PushReadback(PushReadbackPhrases.OntoTaxiway(push, taxiway), null);
        return PushResolution.Of(new PushTarget(goal, null, TugTerminus.Holding(taxiway), _ => readback));
    }

    /// <summary>
    /// The facing a <c>PUSH &lt;taxiway&gt;</c> lines up on, degrees true: the taxiway's edge direction at the exit node
    /// nearest a <c>FACE</c> hint (converted to true first) or nearest the bearing toward the facing taxiway. With no
    /// such edge, the hint or the bearing itself. Null only when the facing taxiway is not near the exit node.
    /// </summary>
    private static double? ResolveTaxiwayFacingTrueDeg(
        AircraftState aircraft,
        PushbackCommand push,
        AirportGroundLayout groundLayout,
        GroundNode exitNode
    )
    {
        string taxiway = push.Taxiway!;
        if (push.MagneticHeading is { } hint)
        {
            double hintTrueDeg = MagneticDeclination.MagneticToTrue(hint.Degrees, aircraft.Position);
            double? edgeDeg = AirportGroundLayout.GetEdgeBearingForTaxiway(exitNode, taxiway, hintTrueDeg);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.PushbackFaceHintMagneticTrueAlong(
                    aircraft.Callsign,
                    hint.ToDisplayInt(),
                    hintTrueDeg,
                    edgeDeg?.ToString("F1", CultureInfo.InvariantCulture) ?? "no edge, the hint itself",
                    taxiway
                );
            }
            return edgeDeg ?? hintTrueDeg;
        }

        GroundNode? facingNode = groundLayout.FindExitByTaxiway(exitNode.Position, push.FacingTaxiway!);
        if (facingNode is null)
        {
            Log.PushbackCannotFindFacingTaxiwayNear(aircraft.Callsign, push.FacingTaxiway);
            return null;
        }

        if ((GeoMath.DistanceNm(exitNode.Position, facingNode.Position) * GeoMath.FeetPerNm) <= CoincidentFacingNodeFt)
        {
            return FacingAtJunctionTrueDeg(aircraft, push, exitNode, facingNode);
        }

        double bearingToFacing = GeoMath.BearingTo(exitNode.Position, facingNode.Position);
        double? edgeBearing = AirportGroundLayout.GetEdgeBearingForTaxiway(exitNode, taxiway, bearingToFacing);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushbackFacingAlongBearingToFacing(
                aircraft.Callsign,
                push.FacingTaxiway,
                edgeBearing?.ToString("F1", CultureInfo.InvariantCulture) ?? "no edge, the bearing itself",
                taxiway,
                bearingToFacing
            );
        }
        return edgeBearing ?? bearingToFacing;
    }

    /// <summary>
    /// How close the facing taxiway's nearest node may lie to the exit node, feet, and still count as the facing
    /// taxiway meeting the taxiway right there: the bearing between two such nodes says nothing. A judgement call.
    /// </summary>
    private const double CoincidentFacingNodeFt = 10.0;

    /// <summary>
    /// How nearly equal, degrees, the two directions along the taxiway may be in their angle to the facing taxiway
    /// before the facing taxiway is taken as leaving square to it and naming neither.
    /// </summary>
    private const double FacingTieDeg = 5.0;

    /// <summary>
    /// The facing along the push-onto taxiway when the facing taxiway meets it at the exit node: the taxiway's direction
    /// nearest the facing taxiway's straight edge leading away from the junction. When that edge leaves square to the
    /// taxiway (both directions within <see cref="FacingTieDeg"/> of each other), or the facing taxiway leaves the
    /// junction by more than one straight edge, neither direction is named, and the push takes the direction nearest the
    /// aircraft's current nose — the least swing — logged as a guess.
    /// </summary>
    private static double FacingAtJunctionTrueDeg(AircraftState aircraft, PushbackCommand push, GroundNode exitNode, GroundNode facingNode)
    {
        string taxiway = push.Taxiway!;
        string facingTwy = push.FacingTaxiway ?? "(null)";
        List<double> leads =
        [
            .. facingNode
                .Edges.OfType<GroundEdge>()
                .Where(e => !e.IsRunwayCenterline && e.MatchesTaxiway(push.FacingTaxiway!))
                .Select(e => GeoMath.BearingTo(facingNode.Position, e.OtherNode(facingNode).Position)),
        ];
        if ((leads.Count == 1) && (AirportGroundLayout.GetEdgeBearingForTaxiway(exitNode, taxiway, leads[0]) is { } toward))
        {
            double reciprocal = new TrueHeading(toward).ToReciprocal().Degrees;
            double away = AirportGroundLayout.GetEdgeBearingForTaxiway(exitNode, taxiway, reciprocal) ?? reciprocal;
            double towardOffDeg = GeoMath.AbsBearingDifference(toward, leads[0]);
            double awayOffDeg = GeoMath.AbsBearingDifference(away, leads[0]);
            if (Math.Abs(towardOffDeg - awayOffDeg) > FacingTieDeg)
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.PushbackLeavesAtNodeOnFacing(aircraft.Callsign, facingTwy, taxiway, exitNode.Id, leads[0], toward, taxiway);
                }
                return toward;
            }
        }

        double nose = aircraft.TrueHeading.Degrees;
        double leastSwing = AirportGroundLayout.GetEdgeBearingForTaxiway(exitNode, taxiway, nose) ?? nose;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushbackLeavesAtNodeNamingNeither(
                aircraft.Callsign,
                facingTwy,
                taxiway,
                exitNode.Id,
                string.Join("/", leads.Select(l => l.ToString("F1", CultureInfo.InvariantCulture))),
                nose,
                leastSwing
            );
        }
        return leastSwing;
    }

    /// <summary>
    /// <c>PUSH @gate</c> (a helipad or parking stand, parked on at the end on the stand's own heading) and
    /// <c>PUSH $spot</c> (a ramp spot, held on at the end with no parking spot — the stand it left is behind it).
    /// A stand destination takes no facing: the parser refuses one, and a hand-built command carrying one is refused
    /// with the parser's words.
    /// </summary>
    private static PushResolution ResolvePushToStandOrSpot(
        AircraftState aircraft,
        PushbackCommand push,
        PushDestination destination,
        AirportGroundLayout? groundLayout
    )
    {
        StandOrSpotGoal resolved = ResolveStandOrSpotGoal(aircraft.Position, push.MagneticHeading, push.FacingTaxiway, destination, groundLayout);
        if (resolved.Goal is not { } goal)
        {
            return PushResolution.Refused(resolved.Refusal!);
        }

        return (destination, groundLayout) switch
        {
            ({ Spot: { } spot }, not null) => ResolvePushToSpot(aircraft, push, spot, (goal, resolved.FinalFacingTrueDeg)),
            ({ Parking: { } stand }, _) => ResolvePushToStand(stand, goal),
            _ => throw new UnreachableException($"PUSH {destination.Token} resolved to a goal without a spot and a layout, or a stand"),
        };
    }

    /// <summary>
    /// Resolves a <c>PUSH $spot</c> or <c>PUSH @stand</c> destination to its tug goal — the destination's forced kind
    /// applied — and the facing the push names, or to the refusal the command is answered with: a stand takes no
    /// facing, and a spot or stand the layout does not carry is not found.
    ///
    /// <para>Public because the ground view's push-route preview resolves a single clicked spot or stand through this
    /// same body, so the preview and the executed <c>PUSH</c> share one resolver and cannot drift apart. The draw mode
    /// gives a clicked spot or stand no facing, so the preview uses only its goal and refusals today.</para>
    /// </summary>
    /// <param name="position">Where the aircraft is; a magnetic facing is converted to true here.</param>
    /// <param name="facing">The facing the push names, magnetic, or null.</param>
    /// <param name="facingTaxiway">The taxiway the push ends facing toward, or null.</param>
    /// <param name="destination">The destination: a spot or a stand.</param>
    /// <param name="groundLayout">The airport's ground layout, or null when none is loaded.</param>
    /// <returns>The goal and its facing, or the refusal.</returns>
    /// <exception cref="ArgumentException">The destination is neither a spot nor a stand.</exception>
    public static StandOrSpotGoal ResolveStandOrSpotGoal(
        LatLon position,
        MagneticHeading? facing,
        string? facingTaxiway,
        PushDestination destination,
        AirportGroundLayout? groundLayout
    )
    {
        if (destination is { Spot: null, Parking: null })
        {
            throw NotASpotOrStand(destination);
        }

        if ((destination.Parking is { } stand) && ((facing is not null) || (facingTaxiway is not null)))
        {
            return StandOrSpotGoal.Refused(GroundCommandParser.StandFacingRefusal($"PUSH @{stand}"));
        }

        if (groundLayout is null)
        {
            return StandOrSpotGoal.Refused("No airport ground layout available");
        }

        return destination switch
        {
            { Spot: not null } => ResolveSpotGoal(position, facing, facingTaxiway, groundLayout, destination),
            { Parking: { } parking } => ResolveStandGoal(groundLayout, parking, destination.ForcedKind),
            _ => throw NotASpotOrStand(destination),
        };
    }

    private static ArgumentException NotASpotOrStand(PushDestination destination) =>
        new($"PUSH destination {destination.Token} is neither a spot nor a stand", nameof(destination));

    private static StandOrSpotGoal ResolveSpotGoal(
        LatLon position,
        MagneticHeading? facing,
        string? facingTaxiway,
        AirportGroundLayout groundLayout,
        PushDestination destination
    )
    {
        string label = destination.Spot!;
        if (groundLayout.FindSpotNodeByName(label) is not { } node)
        {
            return StandOrSpotGoal.Refused($"Cannot find spot '{label}'");
        }

        double? facingTrueDeg = ExplicitSpotFacingTrueDeg(position, facing, facingTaxiway, node, groundLayout);
        return StandOrSpotGoal.Resolved(TugGoal.Spot(node) with { ForcedKind = destination.ForcedKind }, facingTrueDeg);
    }

    private static StandOrSpotGoal ResolveStandGoal(AirportGroundLayout groundLayout, string label, PushbackLegKind? forced)
    {
        if ((groundLayout.FindHelipadByName(label) ?? groundLayout.FindParkingByName(label)) is not { } node)
        {
            return StandOrSpotGoal.Refused($"Cannot find parking '{label}'");
        }

        return StandOrSpotGoal.Resolved(TugGoal.Stand(node) with { ForcedKind = forced }, null);
    }

    /// <summary>
    /// <c>PUSH ~lat/lon[/facing]</c>: a one-goal tug move to a marked point, held on at the end with the parking spot
    /// untouched. Its facing is the point's own or the push's <c>FACE</c>/<c>TAIL</c>; the parser refuses both at once.
    /// </summary>
    private static PushResolution ResolvePushToMarkedPoint(
        AircraftState aircraft,
        PushbackCommand push,
        AirportGroundLayout? groundLayout,
        PushFreePose pose
    )
    {
        if (groundLayout is null)
        {
            return PushResolution.Refused("No airport ground layout available");
        }

        TugGoal goal = MarkedPointGoal(aircraft, pose, push.MagneticHeading, PushReadbackPhrases.MarkedPointLabel(null)) with
        {
            ForcedKind = push.Destination!.ForcedKind,
        };
        double? pushFacingTrueDeg = push.MagneticHeading is { } heading
            ? MagneticDeclination.MagneticToTrue(heading.Degrees, aircraft.Position)
            : null;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushbackToMarkedPointForced(aircraft.Callsign, pose.Token, goal.ForcedKind?.ToString() ?? "none");
        }

        var readback = new PushReadback(PushReadbackPhrases.ToMarkedPoint(push), null);
        return PushResolution.Of(new PushTarget(goal, pushFacingTrueDeg, TugTerminus.Holding(null), _ => readback));
    }

    /// <summary>Whether the push names a facing: a heading or a taxiway to face toward.</summary>
    private static bool HasFacing(PushbackCommand push) => (push.MagneticHeading is not null) || (push.FacingTaxiway is not null);

    private static PushResolution ResolvePushToStand(string label, TugGoal goal)
    {
        var readback = new PushReadback(PushReadbackPhrases.ToStand(StandWords(goal.Node!, label), goal.ForcedKind), null);
        return PushResolution.Of(new PushTarget(goal, null, TugTerminus.AtStand(label), _ => readback));
    }

    private static PushResolution ResolvePushToSpot(
        AircraftState aircraft,
        PushbackCommand push,
        string label,
        (TugGoal Goal, double? FinalFacingTrueDeg) resolved
    )
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushbackToSpotExplicitFacing(
                aircraft.Callsign,
                label,
                resolved.FinalFacingTrueDeg?.ToString("F1", CultureInfo.InvariantCulture) ?? "none"
            );
        }

        PushReadback readback = SpotReadback(push, resolved.Goal.Node!, label);
        return PushResolution.Of(
            new PushTarget(resolved.Goal, resolved.FinalFacingTrueDeg, TugTerminus.OnSpot(resolved.Goal.Node!.Name), _ => readback)
        );
    }

    /// <summary>
    /// <c>PUSH #node</c>: a one-goal tug move to the node, resolved through <see cref="ResolveTugGoal"/> exactly as a
    /// <c>PUSHM</c> target is — a parking or helipad node is a stand (parked on, on its own heading, and taking no
    /// facing), a spot node a spot, and any other node a bare node the aircraft holds on. The optional facing is the
    /// one a <c>PUSH $spot</c> takes.
    /// </summary>
    private static PushResolution ResolvePushToNode(AircraftState aircraft, PushbackCommand push, AirportGroundLayout? groundLayout, int nodeId)
    {
        if (groundLayout is null)
        {
            return PushResolution.Refused("No airport ground layout available");
        }

        string token = $"#{nodeId}";
        if (ResolveTugGoal(groundLayout, token) is not { } resolved)
        {
            return PushResolution.Refused($"Cannot find {DescribeTugTarget(token)}");
        }

        TugGoal goal = resolved with { ForcedKind = push.Destination!.ForcedKind };
        string name = TugGoalName(goal);
        if ((goal.Kind == TugGoalKind.Stand) && HasFacing(push))
        {
            return PushResolution.Refused(GroundCommandParser.StandFacingRefusal($"PUSH {token}"));
        }

        if (goal.Kind == TugGoalKind.Stand)
        {
            var standReadback = new PushReadback(PushReadbackPhrases.ToStandNode(GoalWords(goal), goal.ForcedKind), null);
            return PushResolution.Of(new PushTarget(goal, null, TugTerminus.AtStand(name), _ => standReadback));
        }

        double? facingTrueDeg = ExplicitSpotFacingTrueDeg(aircraft.Position, push.MagneticHeading, push.FacingTaxiway, goal.Node!, groundLayout);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushbackToNodeExplicitFacing(
                aircraft.Callsign,
                nodeId,
                goal.Kind,
                facingTrueDeg?.ToString("F1", CultureInfo.InvariantCulture) ?? "none"
            );
        }

        // A spot node reads as PUSH $spot does; any other node holds where the tug leaves it.
        bool onSpot = goal.Kind == TugGoalKind.Spot;
        PushReadback readback = onSpot
            ? SpotReadback(push, goal.Node!, name)
            : new PushReadback(PushReadbackPhrases.ToNode(push, goal.Node!.Id), null);
        return PushResolution.Of(
            new PushTarget(goal, facingTrueDeg, onSpot ? TugTerminus.OnSpot(goal.Node!.Name) : TugTerminus.Holding(null), _ => readback)
        );
    }

    /// <summary>
    /// The facing a <c>PUSH $spot</c> names, degrees true: a <c>FACE</c> heading converted from magnetic, or the
    /// facing taxiway's edge direction at the spot (the bearing toward it when there is no such edge). Null when the
    /// command names none, or its facing taxiway is not nearby — the spot's own nose-out facing then applies.
    /// </summary>
    private static double? ExplicitSpotFacingTrueDeg(
        LatLon position,
        MagneticHeading? facing,
        string? facingTaxiway,
        GroundNode destNode,
        AirportGroundLayout groundLayout
    )
    {
        if (facing is { } heading)
        {
            return MagneticDeclination.MagneticToTrue(heading.Degrees, position);
        }

        if ((facingTaxiway is not null) && (groundLayout.FindExitByTaxiway(destNode.Position, facingTaxiway) is { } facingNode))
        {
            double bearingToFacing = GeoMath.BearingTo(destNode.Position, facingNode.Position);
            return AirportGroundLayout.GetEdgeBearingForTaxiway(destNode, facingTaxiway, bearingToFacing) ?? bearingToFacing;
        }

        return null;
    }

    /// <summary>
    /// A heading-only <c>PUSH FACE</c> / <c>PUSH TAIL</c> during a pushback (issue #167). Accepted only while the
    /// stand push-off of a single-goal <c>PUSH</c> is still running — before any turn has begun — and then the
    /// same goal is re-planned on the new facing from the stand the push started on. Its first move is the same
    /// push-off, which keeps running; every move queued behind it is replaced. A tug move that ends on a stand is
    /// never amended: the aircraft parks on the stand's own heading. Nor is a tow that keeps its plan
    /// (<see cref="PushbackPhase.KeptPlan"/>): the refusal names the kind of tow and how to change it.
    /// </summary>
    private static CommandResult TryAmendPushback(
        AircraftState aircraft,
        PhaseList phases,
        PushbackCommand push,
        AirportGroundLayout? groundLayout,
        Func<IReadOnlyList<AircraftState>>? listAircraft
    )
    {
        if (!IsFacingOnlyAmendment(push))
        {
            return new CommandResult(false, "Unable, only face/tail amendment accepted during pushback");
        }

        if (!TryGetAmendablePushOff(aircraft, phases, out PushbackPhase? pushOff, out CommandResult? rejection))
        {
            return rejection;
        }

        return BuildAndInstallAmendedPush(aircraft, push, (phases, pushOff), groundLayout, listAircraft);
    }

    /// <summary>
    /// Finds the running stand push-off a facing amendment can re-plan. The reasons it cannot, in the order they are
    /// checked: a tug move ending on a stand keeps the stand's heading, a tow that keeps its plan is refused in words
    /// naming its kind, and anything but a stand push-off that can still be amended has its turn in progress.
    /// </summary>
    /// <returns>True with <paramref name="pushOff"/> set; false with <paramref name="rejection"/> set.</returns>
    private static bool TryGetAmendablePushOff(
        AircraftState aircraft,
        PhaseList phases,
        [NotNullWhen(true)] out PushbackPhase? pushOff,
        [NotNullWhen(false)] out CommandResult? rejection
    )
    {
        pushOff = null;
        rejection = null;
        Phase? current = phases.CurrentPhase;
        if ((current is PushbackPhase) && (phases.Phases[^1] is AtParkingPhase))
        {
            rejection = new CommandResult(false, "Unable, a pushback to a stand keeps the stand's heading");
            return false;
        }

        if (current is PushbackPhase { KeptPlan: not PushPlanKind.None } keeping)
        {
            rejection = new CommandResult(false, KeptPlanRefusal(keeping.KeptPlan));
            return false;
        }

        if ((current is not PushbackPhase running) || !running.CanAmend(aircraft))
        {
            rejection = PushTurnInProgress();
            return false;
        }

        pushOff = running;
        return true;
    }

    private static CommandResult PushTurnInProgress() => new(false, "Unable, pushback turn in progress");

    /// <summary>
    /// Re-plans the running stand push-off's goal on the amended facing and installs the re-plan behind the push-off,
    /// which keeps running as the re-plan's first move. A fresh movement clearance like any push, it releases a HOLD POSITION.
    /// </summary>
    private static CommandResult BuildAndInstallAmendedPush(
        AircraftState aircraft,
        PushbackCommand push,
        (PhaseList Phases, PushbackPhase PushOff) running,
        AirportGroundLayout? groundLayout,
        Func<IReadOnlyList<AircraftState>>? listAircraft
    )
    {
        (PhaseList phases, PushbackPhase pushOff) = running;
        MagneticHeading heading = push.MagneticHeading!.Value;
        TugAmendment amendment = pushOff.Amendment!;
        double facingTrueDeg = MagneticDeclination.MagneticToTrue(heading.Degrees, aircraft.Position);
        if (AmendedGoal(amendment, facingTrueDeg, groundLayout) is not { } amended)
        {
            return PushTurnInProgress();
        }

        // The re-plan starts with the same push-off that is running, so it carries on without a reversal.
        var request = new TugRequest
        {
            Start = amendment.StandStart,
            StartsAtStand = true,
            StandName = aircraft.Ground.ParkingSpot,
            Footprint = AircraftFootprint.FromType(aircraft.AircraftType),
            MovementArea = groundLayout is null ? null : MovementAreaClassification.For(groundLayout),
            Goals = [amended.Goal],
            ParkedNeighbours = ParkedNeighboursNear(aircraft, listAircraft),
            DistantNeighbours = ParkedNeighboursBeyond(aircraft, listAircraft),
            FinalFacingTrueDeg = amended.FinalFacingTrueDeg,
            PreviousKind = LastTugMotionKind(pushOff),
            Forced = push.Forced,
        };
        TugPlan? plan = TugMovePlanner.Plan(groundLayout, request, out string refusal);
        if (plan is null)
        {
            // An amendment is never checked for a start overlap (OverlapRefusal), so its forced form has none to fail.
            return PlannerRefusal(groundLayout, new RefusedPush(aircraft.Callsign, request, refusal, push, _ => null));
        }

        var terminus = TugTerminus.Holding(amended.Goal.TaxiwayName);
        ReleaseHoldPosition(aircraft);
        phases.ReplaceUpcoming(TugMovePhases(plan, true, new TugTow(terminus, null, PushPlanKind.None, push.Forced), 1));
        MarkRunningPushOff(pushOff, plan, terminus.EndTaxiway);
        aircraft.Ground.ForcedTowIgnoresParked = push.Forced;
        aircraft.Ground.SetTowTightPasses(plan.TightPasses);
        aircraft.Ground.SetTowJudgedNeighbours(plan.JudgedNeighbours);
        aircraft.Ground.SetTowWaitsFor(WaitedFor(plan));
        LogForcedOverrides(aircraft, plan);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushbackFaceHeadingAmendedToTrue(aircraft.Callsign, heading.ToDisplayInt(), facingTrueDeg, DescribeMoves(plan));
        }
        return PushAccepted(
            CanonicalCommandType.Pushback,
            new PushReadback(PushReadbackPhrases.Amended(push), null),
            plan,
            StandPresence.PushWaitsOnStand(aircraft)
        );
    }

    /// <summary>
    /// Re-marks the running push-off after a mid-push facing amendment re-planned it: the push-off is move 0 of the
    /// re-plan, so it is the tow's last move — its completion recording <paramref name="endTaxiway"/> as the aircraft's
    /// taxiway — when the re-plan carries no other. Otherwise a later move of the re-plan is the last one, and this
    /// move records nothing.
    /// </summary>
    /// <param name="pushOff">The running stand push-off the re-plan started from.</param>
    /// <param name="plan">The amendment's re-plan.</param>
    /// <param name="endTaxiway">The amended goal's taxiway, or null when it ends on no taxiway.</param>
    internal static void MarkRunningPushOff(PushbackPhase pushOff, TugPlan plan, string? endTaxiway)
    {
        pushOff.IsLastMove = plan.Moves.Count == 1;
        pushOff.EndTaxiway = pushOff.IsLastMove ? endTaxiway : null;
    }

    /// <summary>
    /// The amended push's goal on the new facing: a facing goal turns onto it; a spot ends on it; a taxiway line
    /// re-snaps to the taxiway's edge direction nearest it (the facing itself when the node has no such edge). Null
    /// when the goal's node is gone, the airport has no layout for it, or the goal kind is never amended.
    /// </summary>
    private static (TugGoal Goal, double? FinalFacingTrueDeg)? AmendedGoal(
        TugAmendment amendment,
        double facingTrueDeg,
        AirportGroundLayout? groundLayout
    )
    {
        if (amendment.GoalKind == TugGoalKind.Facing)
        {
            return (TugGoal.Facing(facingTrueDeg), null);
        }

        if ((groundLayout is null) || (amendment.NodeId is not { } nodeId) || !groundLayout.Nodes.TryGetValue(nodeId, out GroundNode? node))
        {
            return null;
        }

        switch (amendment.GoalKind)
        {
            case TugGoalKind.Spot:
                return (TugGoal.Spot(node), facingTrueDeg);
            case TugGoalKind.TaxiwayLine:
                string taxiway = amendment.TaxiwayName!;
                double lineFacingDeg = AirportGroundLayout.GetEdgeBearingForTaxiway(node, taxiway, facingTrueDeg) ?? facingTrueDeg;
                return (TugGoal.TaxiwayLine(node, taxiway, lineFacingDeg), null);
            default:
                return null;
        }
    }

    /// <summary>
    /// A multi-point tug move (<c>PUSHM</c>): resolves each target to a goal, plans the move, and installs one
    /// <see cref="PushbackPhase"/> per planned move followed by the phase the terminus leaves the aircraft in.
    /// Nothing is touched until the plan succeeds, so a refused move leaves the aircraft exactly as it was.
    /// </summary>
    /// <param name="aircraft">The aircraft to move.</param>
    /// <param name="move">The parsed command: the targets in order and an optional final facing.</param>
    /// <param name="groundLayout">The airport's ground layout.</param>
    /// <param name="listAircraft">Every aircraft in the world, for <see cref="OverlapRefusal"/>; null when the caller has no world.</param>
    /// <param name="activeRunways">The room's active runways, for the phases the tow installs.</param>
    /// <returns>The move's acceptance, or the planner's refusal verbatim.</returns>
    internal static CommandResult TryPushbackMulti(
        AircraftState aircraft,
        PushbackMultiCommand move,
        AirportGroundLayout? groundLayout,
        Func<IReadOnlyList<AircraftState>>? listAircraft,
        ActiveRunways activeRunways
    )
    {
        if (groundLayout is null)
        {
            return new CommandResult(false, "No airport ground layout available");
        }

        // A move already under way is a legal starting point: the tug is attached, and an RPO redirecting it is
        // ordinary. The plan is made from where the tug will have braked it to rest (TugReleasePhase.PredictedStopPose),
        // and InstallTugMove drops the running move along with every move still queued behind it, so the new move
        // replaces the old one whole.
        bool atStand = StartsOnOwnStand(aircraft);
        if (!atStand && (aircraft.Phases?.CurrentPhase is not (HoldingAfterPushbackPhase or PushbackPhase or TugReleasePhase)))
        {
            return new CommandResult(false, "A tug move requires the aircraft to be at parking, holding after a pushback, or already under tow");
        }

        if (ResolveMultiGoals(aircraft, move, groundLayout, out string missing) is not { } goals)
        {
            return new CommandResult(false, missing);
        }

        // Off tow a single point is plain PUSH's job. Under tow it is a redirect like any other: the tow re-plans from
        // the predicted stop pose to that one point and replaces the running move.
        if ((goals.Count < 2) && (aircraft.Phases?.CurrentPhase is not (PushbackPhase or TugReleasePhase)))
        {
            return new CommandResult(false, "Unable, a tug move needs at least two points — use PUSH to reach a single one");
        }

        if ((goals[^1].Kind == TugGoalKind.Stand) && (move.FinalFacing is not null))
        {
            return new CommandResult(false, GroundCommandParser.StandFacingRefusal($"PUSHM to {TugGoalName(goals[^1])}"));
        }

        // The planner works in degrees true; the controller names a magnetic facing.
        double? finalFacingTrueDeg = move.FinalFacing is { } facing ? MagneticDeclination.MagneticToTrue(facing.Degrees, aircraft.Position) : null;

        // A redirect whose first move reverses the aircraft's last motion stops and dwells before it moves the other
        // way; a running reversal still in its dwell has not moved yet, so the last motion is the move before it.
        var request = new TugRequest
        {
            Start = TugReleasePhase.PredictedStopPose(aircraft),
            StartsAtStand = atStand,
            StandName = atStand ? aircraft.Ground.ParkingSpot : null,
            Footprint = AircraftFootprint.FromType(aircraft.AircraftType),
            MovementArea = MovementAreaClassification.For(groundLayout),
            Goals = goals,
            ParkedNeighbours = ParkedNeighboursNear(aircraft, listAircraft),
            DistantNeighbours = ParkedNeighboursBeyond(aircraft, listAircraft),
            FinalFacingTrueDeg = finalFacingTrueDeg,
            PreviousKind = PreviousTugMotionKind(aircraft, atStand),
            Forced = move.Forced,
        };
        TugPlan? plan = TugMovePlanner.Plan(groundLayout, request, out string refusal);
        if (plan is null)
        {
            return PlannerRefusal(
                groundLayout,
                new RefusedPush(aircraft.Callsign, request, refusal, move, p => OverlapRefusal(aircraft, p, listAircraft))
            );
        }

        TugGoal last = goals[^1];
        string destination = TugGoalName(last);
        TugTerminus terminus = last.Kind switch
        {
            TugGoalKind.Stand => TugTerminus.AtStand(destination),
            TugGoalKind.Spot => TugTerminus.OnSpot(last.Node!.Name),
            _ => TugTerminus.Holding(last.TaxiwayName),
        };
        if (OverlapRefusal(aircraft, plan, listAircraft) is { } refused)
        {
            return refused;
        }

        string? standNote = move.Forced ? null : TaxiOutStandNote(aircraft, groundLayout);
        InstallTugMove(aircraft, groundLayout, plan, new TugTow(terminus, null, KeptPlanOf(goals), move.Forced), activeRunways);
        return PushAccepted(CanonicalCommandType.PushbackMulti, WithRpoNote(PushMultiReadback(goals, move), standNote), plan, atStand);
    }

    /// <summary>
    /// A <c>PUSHM</c>'s goals, one per leg in order, each carrying its leg's forced kind: a marked point minted where it
    /// lies (the last on the command's final facing when it has none of its own), every other target found in the
    /// layout. Null, with <paramref name="error"/> naming the target, when one is not found.
    /// </summary>
    private static List<TugGoal>? ResolveMultiGoals(
        AircraftState aircraft,
        PushbackMultiCommand move,
        AirportGroundLayout groundLayout,
        out string error
    )
    {
        var goals = new List<TugGoal>(move.Legs.Count);
        for (int i = 0; i < move.Legs.Count; i++)
        {
            PushDestination leg = move.Legs[i];
            MagneticHeading? finalFacing = i == (move.Legs.Count - 1) ? move.FinalFacing : null;
            TugGoal? goal = leg.FreePose is { } pose
                ? MarkedPointGoal(aircraft, pose, finalFacing, MarkedPointLabel(move.Legs, i))
                : ResolveTugGoal(groundLayout, leg.Token);
            if (goal is null)
            {
                error = $"Cannot find {DescribeTugTarget(leg.Token)}";
                return null;
            }

            goals.Add(goal with { ForcedKind = leg.ForcedKind });
        }

        error = string.Empty;
        return goals;
    }

    /// <summary>
    /// A <c>PUSHM</c> reads back its last point and the points on the way, each named by kind, then the final facing
    /// when it names one: <c>Push to spot 6B via spot 6A and node 1926, face east</c>. A forced <c>/PUSH</c> or <c>/PULL</c>
    /// is not read. No park or hold word.
    /// </summary>
    private static PushReadback PushMultiReadback(IReadOnlyList<TugGoal> goals, PushbackMultiCommand move) =>
        new(
            PushReadbackPhrases.Multi(
                move,
                [
                    .. goals.Select(
                        (goal, i) =>
                            goal.Kind == TugGoalKind.FreePose
                                ? PushReadbackPhrases.MarkedPoint(PushReadbackPhrases.MarkedPointNumber(move.Legs, i))
                                : GoalWords(goal)
                    ),
                ]
            ),
            null
        );

    /// <summary>
    /// The parked or held aircraft near the aircraft, as <see cref="TugMovePlanner"/> sees them — built by
    /// <see cref="TugParkedNeighbours.Build"/>, the body the client's push-route preview plans against too. Empty when
    /// the caller has no view of the other aircraft.
    /// </summary>
    /// <param name="aircraft">The aircraft the move is planned for.</param>
    /// <param name="listAircraft">Every aircraft in the world, or null when the caller has none.</param>
    /// <returns>The neighbours to plan around.</returns>
    private static IReadOnlyList<TugParkedNeighbour> ParkedNeighboursNear(AircraftState aircraft, Func<IReadOnlyList<AircraftState>>? listAircraft) =>
        listAircraft is null ? [] : TugParkedNeighbours.Build(NeighbourCandidate.From(aircraft), listAircraft().Select(NeighbourCandidate.From));

    /// <summary>
    /// The parked or held aircraft beyond those of <see cref="ParkedNeighboursNear"/>, built by
    /// <see cref="TugParkedNeighbours.BuildDistant"/>. Empty when the caller has no view of the other aircraft.
    /// </summary>
    private static IReadOnlyList<TugParkedNeighbour> ParkedNeighboursBeyond(
        AircraftState aircraft,
        Func<IReadOnlyList<AircraftState>>? listAircraft
    ) =>
        listAircraft is null
            ? []
            : TugParkedNeighbours.BuildDistant(NeighbourCandidate.From(aircraft), listAircraft().Select(NeighbourCandidate.From));

    /// <summary>
    /// Why a planned tug move may not be installed: the aircraft's <see cref="GroundOutline"/> already touches or
    /// overlaps a parked or held neighbour's where it stands — their clearance is under
    /// <see cref="GroundOutlineSweep.OutlineClearanceSlackFt"/>, the same half-foot of sampling and rounding noise
    /// the detector refuses to read as room (a pair placed exactly wingtip to wingtip measures a few ten-billionths of
    /// a foot, not a clean zero). A modelled collision at the start is a scenario or placement error
    /// the tow must not paper over — the tug would be driving one aircraft through another from its first foot, and
    /// <see cref="GroundConflictDetector"/> can only hold the move at rest against the neighbour it is already
    /// touching, which reads as a move that never starts. Refusing it names both aircraft so the RPO can reposition
    /// one; the detector's clearance floor stays the runtime backstop for a pair that reaches contact some other way.
    ///
    /// <para>Null when the move may go ahead: the caller has no view of the other aircraft
    /// (<paramref name="listAircraft"/> null), or every parked or held neighbour is clear of it. An amendment to a
    /// move already under way is not checked — that aircraft is moving, and the detector owns it from there.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft the move was planned for, where it stands now.</param>
    /// <param name="plan">The planned move; its first leg says whether a tug leads the nose.</param>
    /// <param name="listAircraft">Every aircraft in the world, or null when the caller has none.</param>
    /// <returns>The refusal, or null when nothing overlaps.</returns>
    private static CommandResult? OverlapRefusal(AircraftState aircraft, TugPlan plan, Func<IReadOnlyList<AircraftState>>? listAircraft)
    {
        if (listAircraft is null)
        {
            return null;
        }

        IEnumerable<NeighbourCandidate> others = listAircraft().Select(NeighbourCandidate.From);
        var subject = NeighbourCandidate.From(aircraft);
        if (TugParkedNeighbours.FindStartOverlap(subject, AircraftFootprint.FromType(subject.AircraftType), plan, others) is not { } overlap)
        {
            return null;
        }

        Log.TugMoveRefusedOutlineOverlapsAtThe(aircraft.Callsign, overlap.NeighbourCallsign, overlap.ClearanceFt, overlap.TowedNoseFirst);
        return new CommandResult(false, overlap.Refusal);
    }

    /// <summary>
    /// Clears whatever the aircraft was doing and installs the planned moves, each as its own
    /// <see cref="PushbackPhase"/>, with the terminus's resting phase behind them. The first move is the stand
    /// push-off when the aircraft was parked, and only that move carries the tow's amendment; every move carries
    /// <see cref="TugTow.KeptPlan"/>. A move ending on a stand parks the aircraft there; one ending on a ramp spot
    /// holds with no parking spot — the stand it left is behind it; one ending anywhere else holds and leaves the
    /// parking spot as it was. Records the stand the tow came from (<see cref="AircraftGroundOps.TowedFromStand"/>) unless a
    /// tow is already under way, a redirect of the same physical tow keeping the stand it had.
    /// </summary>
    /// <param name="aircraft">The aircraft to move.</param>
    /// <param name="groundLayout">The airport's ground layout, or null.</param>
    /// <param name="plan">The planned move.</param>
    /// <param name="tow">What the move leaves the aircraft doing, and how a mid-push facing change is taken.</param>
    /// <param name="activeRunways">The room's active runways, for the phases the move installs.</param>
    private static void InstallTugMove(
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        TugPlan plan,
        TugTow tow,
        ActiveRunways activeRunways
    )
    {
        TugTerminus terminus = tow.Terminus;
        bool atStand = StartsOnOwnStand(aircraft);
        bool redirectingTow = aircraft.Phases?.CurrentPhase is PushbackPhase or TugReleasePhase;
        bool waitedToTaxi = StandPresence.WaitsOnStand(aircraft);
        bool callsAfterThisPush = InitialCallupCall.BeforeTow(aircraft, atStand, terminus.Kind == TugTerminusKind.Spot ? terminus.Name : null);
        TugRowAnchor? rowAnchor =
            plan.Moves.Count > 0 ? new TugRowAnchor(TugReleasePhase.PredictedStopPose(aircraft), plan.Moves[0].Move.Kind) : null;
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, groundLayout);
        aircraft.Phases!.Clear(ctx);
        ReleaseHoldPosition(aircraft);
        if (waitedToTaxi)
        {
            DropWaitingTaxi(aircraft);
        }

        aircraft.Phases = new PhaseList();
        foreach (Phase phase in TugMovePhases(plan, atStand, tow, 0))
        {
            aircraft.Phases.Add(phase);
        }

        aircraft.Phases.Start(ctx);
        InitialCallupCall.AfterTow(aircraft, callsAfterThisPush);

        // Set behind the clear: ending the tow it replaces cleared them (PushbackPhase.OnEnd). The row anchor is where this
        // tow begins, the same pose the planner judged it from (TugRequest.Start).
        aircraft.Ground.ForcedTowIgnoresParked = tow.Forced;
        aircraft.Ground.TowRowAnchor = rowAnchor;
        aircraft.Ground.SetTowTightPasses(plan.TightPasses);
        aircraft.Ground.SetTowJudgedNeighbours(plan.JudgedNeighbours);
        aircraft.Ground.SetTowWaitsFor(WaitedFor(plan));
        LogForcedOverrides(aircraft, plan);
        if (!redirectingTow)
        {
            aircraft.Ground.TowedFromStand = atStand ? aircraft.Ground.ParkingSpot : null;
        }

        SetParkingSpotAtEnd(aircraft, terminus, atStand);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TugMoveMovesFromStandTerminus(aircraft.Callsign, plan.Moves.Count, DescribeMoves(plan), atStand, terminus.Kind.ToString());
        }
    }

    /// <summary>The aircraft the plan passes inside the floor of, which a push off a stand waits on the stand for.</summary>
    private static IEnumerable<string> WaitedFor(TugPlan plan) => plan.Warnings.OfType<TugPassesNeighbourWarning>().Select(w => w.Callsign);

    /// <summary>
    /// Records the stand a tow ends on (<see cref="AircraftGroundOps.ParkingSpot"/>): the terminus stand's name, or none for a
    /// spot; any other terminus leaves it. A tow off a stand keeps the gate its own until the tug first moves it
    /// (<see cref="PushbackPhase.ParkingSpotOnFirstMove"/>); any other records it now.
    /// </summary>
    private static void SetParkingSpotAtEnd(AircraftState aircraft, TugTerminus terminus, bool atStand)
    {
        ParkingSpotChange? change = terminus.Kind switch
        {
            TugTerminusKind.Stand => new ParkingSpotChange(terminus.Name),
            TugTerminusKind.Spot => new ParkingSpotChange(null),
            _ => null,
        };
        if (change is null)
        {
            return;
        }

        PushbackPhase? pushOff = atStand ? aircraft.Phases?.Phases.OfType<PushbackPhase>().FirstOrDefault(p => p.StartsAtStand) : null;
        if (pushOff is not null)
        {
            pushOff.ParkingSpotOnFirstMove = change;
        }
        else
        {
            aircraft.Ground.ParkingSpot = change.StandName;
        }
    }

    /// <summary>
    /// One <see cref="PushbackPhase"/> per planned move from <paramref name="firstMove"/> on, then the resting phase.
    /// Move 0 of a plan that started parked is the stand push-off, the only one that carries the amendment. A move
    /// the plan follows with another that does not dwell is flown through at speed
    /// (<see cref="PushbackPhase.ContinuesIntoNextMove"/>); the last move, and one the plan reverses after, stop.
    ///
    /// <para>Off a stand, every move up to the plan's first reversal is leg 1 of the push off it
    /// (<see cref="PushbackPhase.ContinuesStandPushOff"/>), which is what carries the push's ramp priority past the
    /// push-off; the reversal itself and everything behind it is a repositioning tow with no priority. A re-plan that
    /// keeps the running push-off (<paramref name="firstMove"/> of 1) still passes <paramref name="fromStand"/>, so
    /// its moves are judged the same way.</para>
    ///
    /// <para>The plan's last move is marked (<see cref="PushbackPhase.IsLastMove"/>) and carries the terminus's
    /// <see cref="TugTerminus.EndTaxiway"/>, which its completion records as the aircraft's taxiway. A terminus on a
    /// stand parks the aircraft behind the moves; any other holds it.</para>
    /// </summary>
    /// <summary>
    /// How an installed tow ends and how a mid-push facing change is taken: the terminus, the stand push-off's
    /// amendment (null when the push is never amended), the kind of tow that keeps its plan (<see cref="KeptPlanOf"/>), and
    /// whether it is a forced tow (<c>PUSHF</c> / <c>PUSHMF</c>), which the conflict detector does not stop for parked
    /// aircraft (<see cref="AircraftGroundOps.ForcedTowIgnoresParked"/>).
    /// </summary>
    private readonly record struct TugTow(TugTerminus Terminus, TugAmendment? Amendment, PushPlanKind KeptPlan, bool Forced);

    /// <summary>
    /// Whether a tow to <paramref name="goals"/> keeps its plan against a mid-push facing change, and why: a marked point,
    /// or a leg forced to <c>/PUSH</c> or <c>/PULL</c>, is what the controller asked for, and a re-plan would drop it. A
    /// marked point names the tow when it has both.
    /// </summary>
    private static PushPlanKind KeptPlanOf(IReadOnlyList<TugGoal> goals)
    {
        if (goals.Any(goal => goal.Kind == TugGoalKind.FreePose))
        {
            return PushPlanKind.FreePose;
        }

        return goals.Any(goal => goal.ForcedKind is not null) ? PushPlanKind.Forced : PushPlanKind.None;
    }

    /// <summary>The refusal of a mid-push facing change during a tow that keeps its plan, in words naming the tow.</summary>
    private static string KeptPlanRefusal(PushPlanKind kind) =>
        kind switch
        {
            PushPlanKind.FreePose => "Unable, a push to a marked point keeps its plan — issue a new PUSH to change it",
            PushPlanKind.PushPast => "Unable, a push past a point keeps its plan — PUSHM re-plans it, or TAXI out",
            _ => "Unable, a push with a forced /PUSH or /PULL leg keeps its plan — issue a new PUSH to change it",
        };

    private static IEnumerable<Phase> TugMovePhases(TugPlan plan, bool fromStand, TugTow tow, int firstMove)
    {
        (TugTerminus terminus, TugAmendment? amendment, PushPlanKind keptPlan, _) = tow;
        bool inFirstLeg = fromStand;
        for (int i = firstMove; i < plan.Moves.Count; i++)
        {
            TugMoveTrace trace = plan.Moves[i];
            bool pushOff = fromStand && (i == 0);
            bool isLast = (i == (plan.Moves.Count - 1));
            bool continues = !isLast && !plan.Moves[i + 1].Move.DwellBefore;
            if (trace.Move.DwellBefore)
            {
                inFirstLeg = false;
            }

            yield return new PushbackPhase
            {
                Move = trace.Move,
                PlannedEnd = trace.End.Position,
                StartsAtStand = pushOff,
                ContinuesIntoNextMove = continues,
                ContinuesStandPushOff = inFirstLeg && (i > 0),
                Amendment = pushOff ? amendment : null,
                KeptPlan = keptPlan,
                IsLastMove = isLast,
                EndTaxiway = isLast ? terminus.EndTaxiway : null,
            };
        }

        yield return terminus.Kind == TugTerminusKind.Stand ? new AtParkingPhase() : new HoldingAfterPushbackPhase();
    }

    /// <summary>
    /// The kind of the tug's last motion while <paramref name="running"/> is under way, for a re-plan to judge its
    /// first move a reversal by: the running move's own kind once it has moved, and the other kind while it is a
    /// reversal still waiting out its dwell — the aircraft last moved the previous move's way. A cleared tow braking to
    /// rest (<see cref="TugReleasePhase"/>) last moved its own kind's way. Null with no tug move.
    /// </summary>
    private static PushbackLegKind? LastTugMotionKind(Phase? running) =>
        running switch
        {
            TugReleasePhase release => release.Kind,
            PushbackPhase { Move.DwellBefore: true, HasMoved: false } reversal => reversal.Kind == PushbackLegKind.Push
                ? PushbackLegKind.Pull
                : PushbackLegKind.Push,
            PushbackPhase move => move.Kind,
            _ => null,
        };

    private static string DescribeMoves(TugPlan plan) =>
        string.Join(
            ", ",
            plan.Moves.Select(m => $"{m.Move.Kind} {m.Move.Shape}{(m.Move.DwellBefore ? " after a dwell" : "")} {m.PathLengthFt:F0} ft")
        );

    private static PushbackPose PoseOf(AircraftState aircraft) => new(aircraft.Position, aircraft.TrueHeading.Degrees);

    /// <summary>
    /// Resolves one tug-move target token to a goal by its sigil: <c>$</c> is a ramp spot, <c>@</c> a helipad or
    /// parking stand, <c>#</c> a graph node id — a stand when the node is a parking or helipad node, a spot when it
    /// is a spot node, otherwise a bare node. A token never falls back across sigils — a spot and a gate can carry
    /// the same name, and resolving <c>$7</c> to gate 7 moves the aircraft to the wrong side of the ramp.
    ///
    /// <para>Public because the ground view's push-route preview resolves the tokens of the <c>PUSHM</c> it is about
    /// to send through this same body, so the drawn path and the executed move cannot disagree about what a token
    /// means.</para>
    /// </summary>
    /// <param name="groundLayout">The airport's ground layout.</param>
    /// <param name="token">The target token, sigil included.</param>
    /// <returns>The goal, or null when the layout carries no such point.</returns>
    public static TugGoal? ResolveTugGoal(AirportGroundLayout groundLayout, string token)
    {
        string name = token[1..];
        switch (token[0])
        {
            case '$':
                return groundLayout.FindSpotNodeByName(name) is { } spot ? TugGoal.Spot(spot) : null;
            case '@':
                return (groundLayout.FindHelipadByName(name) ?? groundLayout.FindParkingByName(name)) is { } stand ? TugGoal.Stand(stand) : null;
            case '#':
                GroundNode? node = NodeRefToken.IsNodeReference(token) ? groundLayout.Nodes.GetValueOrDefault(NodeRefToken.ParseNodeId(token)) : null;
                return node?.Type switch
                {
                    null => null,
                    GroundNodeType.Parking or GroundNodeType.Helipad => TugGoal.Stand(node),
                    GroundNodeType.Spot => TugGoal.Spot(node),
                    _ => TugGoal.AtNode(node, null),
                };
            default:
                return null;
        }
    }

    /// <summary>
    /// How an unresolvable target token is named back to the controller: <c>spot 'X'</c>, <c>parking 'X'</c> or
    /// <c>node '#N'</c>. Public because the ground view's push-route preview refuses a target it cannot resolve through
    /// this same body, so the preview and the executed move cannot disagree about how a token is named.
    /// </summary>
    /// <param name="token">The target token, sigil included.</param>
    /// <returns>The target's description for the refusal.</returns>
    public static string DescribeTugTarget(string token) =>
        token[0] switch
        {
            '$' => $"spot '{token[1..]}'",
            '@' => $"parking '{token[1..]}'",
            _ => $"node '{token}'",
        };

    /// <summary>How a resolved target is named in a readback: its own name, else its node id.</summary>
    private static string TugGoalName(TugGoal goal) => goal.Node!.Name ?? $"#{goal.Node.Id}";

    /// <summary>
    /// Whether <c>RWY</c> assigns <paramref name="aircraft"/> its runway as an arrival rather than a departure: it is
    /// airborne, or on the ground on a STAR to a filed destination with no departure clearance.
    /// </summary>
    internal static bool IsArrivalRunwayAssignment(AircraftState aircraft) =>
        (!aircraft.IsOnGround)
        || (
            (aircraft.Procedure.ActiveStarId is not null)
            && (!string.IsNullOrEmpty(aircraft.FlightPlan.Destination))
            && (aircraft.Phases?.DepartureClearance is null)
        );

    internal static CommandResult TryAssignRunway(AircraftState aircraft, string runwayId)
    {
        RunwayInfo? runway = CommandDispatcher.ResolveRunway(aircraft, runwayId);
        if (runway is null)
        {
            return new CommandResult(false, $"Unknown runway {RunwayIdentifier.ToDisplayDesignator(runwayId)}");
        }

        aircraft.Phases ??= new PhaseList();
        RunwayInfo? previousRunway = aircraft.Phases.AssignedRunway;
        aircraft.Phases.AssignedRunway = runway;

        if (IsArrivalRunwayAssignment(aircraft))
        {
            NavigationCommandHandler.SyncDestinationRunwayWithActiveStar(aircraft, runway.Designator);
            if (
                aircraft.Approach.PendingClearance is { } pending
                && pending.Clearance.RunwayId is not null
                && !pending.Clearance.RunwayId.Equals(runway.Designator, StringComparison.OrdinalIgnoreCase)
            )
            {
                ApproachCommandHandler.ClearPendingApproach(aircraft);
            }

            ClearExpectedApproachAdviceForAnotherRunway(aircraft, runway);
        }
        else
        {
            aircraft.Procedure.DepartureRunway = runway.Designator;
            // The intersection remembered for the takeoff readback is where the old runway is entered, not the new one.
            if (!string.Equals(previousRunway?.Designator, runway.Designator, StringComparison.OrdinalIgnoreCase))
            {
                aircraft.Phases.LineUpIntersectionTaxiway = null;
            }
        }

        return CommandDispatcher.Ok($"Runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)}");
    }

    /// <summary>
    /// A runway other than the expected approach's leaves the pilot with no approach to expect, so it may ask for one again
    /// (<see cref="AircraftState.ExpectedApproachAdvisedAtSeconds"/> cleared); the expected approach itself is kept. An
    /// expected approach whose runway cannot be resolved keeps the advice.
    /// </summary>
    private static void ClearExpectedApproachAdviceForAnotherRunway(AircraftState aircraft, RunwayInfo runway)
    {
        if ((aircraft.ExpectedApproachAdvisedAtSeconds is null) || (ExpectedApproachRunway(aircraft) is not { } expectedRunway))
        {
            return;
        }

        if (
            !RunwayIdentifier
                .NormalizeDesignator(expectedRunway)
                .Equals(RunwayIdentifier.NormalizeDesignator(runway.Designator), StringComparison.OrdinalIgnoreCase)
        )
        {
            aircraft.ExpectedApproachAdvisedAtSeconds = null;
        }
    }

    /// <summary>
    /// The runway of the aircraft's expected approach (<see cref="AircraftApproachState.Expected"/>): a visual's from its id
    /// (<c>VIS30</c>), a published approach's through <see cref="ApproachCommandHandler.ResolveApproach"/>. Null with no
    /// expected approach or none resolved.
    /// </summary>
    internal static string? ExpectedApproachRunway(AircraftState aircraft)
    {
        string? expected = aircraft.Approach.Expected;
        if (string.IsNullOrEmpty(expected))
        {
            return null;
        }

        if (ApproachIds.TryParseVisual(expected, out string? visualRunway))
        {
            return visualRunway;
        }

        ApproachCommandHandler.ResolvedApproach resolved = ApproachCommandHandler.ResolveApproach(expected, null, aircraft);
        return resolved.Success ? resolved.Runway?.Designator : null;
    }

    internal static CommandResult TryHoldPosition(AircraftState aircraft, ActiveRunways activeRunways)
    {
        if (!aircraft.IsOnGround)
        {
            return new CommandResult(false, "Hold position requires aircraft on the ground");
        }

        Phase? phase = aircraft.Phases?.CurrentPhase;

        // On the takeoff roll the aircraft is committed; hold position does not apply.
        // Cancelling the takeoff clearance (CTOC) is the way to stop it (7110.65 3-9-11).
        if (phase is TakeoffPhase or HelicopterTakeoffPhase)
        {
            return new CommandResult(false, $"{aircraft.Callsign} is on the takeoff roll — CTOC to cancel takeoff clearance");
        }

        // Lining up onto the runway: hold position where we are rather than continuing
        // onto the centerline. This reuses LineUpPhase's hold-in-position freeze (cleared
        // by a fresh CTO or a re-issued LUAW, not RES) instead of Ground.Hold.
        if (phase is LineUpPhase lineup)
        {
            lineup.HoldPosition = true;
            EndRouteExpedite(aircraft);
            return CommandDispatcher.Ok(BuildHoldMessage(aircraft, activeRunways));
        }

        string message = BuildHoldMessage(aircraft, activeRunways);
        BreakOffGroundFollow(aircraft, activeRunways);
        aircraft.Ground.Hold = HoldDirective.HoldPosition;
        EndRouteExpedite(aircraft);
        SpendBreakOnStandHold(aircraft);
        return CommandDispatcher.Ok(message);
    }

    /// <summary>
    /// HOLD breaks off a <c>FOLLOWG</c> follow, as a heading breaks off an airborne follow. Following, the follow ends into a
    /// <see cref="HoldingInPositionPhase"/>, where it stops, as a follow whose lead is gone does; with a follow still ahead in the
    /// chain (armed behind a hold, or behind a crossing), the follow and everything after it go, and the phases before it run on.
    /// A crossing left last before the hold, on the runway inside the follow or ahead of the dropped follow, ends at rest past its
    /// far bar (<see cref="CrossingRunwayPhase.EndAtRest"/>), so the hold starts from rest. Only a new <c>FOLLOWG</c> or
    /// <c>TAXI</c> moves the aircraft on afterwards; a <c>RES</c> releases the hold but resumes no follow.
    /// </summary>
    private static void BreakOffGroundFollow(AircraftState aircraft, ActiveRunways activeRunways)
    {
        if (aircraft.Phases is not { } phases)
        {
            return;
        }

        if (phases.CurrentPhase is FollowingPhase follow)
        {
            if ((aircraft.Ground.Layout is { } layout) && (follow.CrossingToFinish(aircraft, layout) is { } crossing))
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.FollowHOLDBreaksOffTheFollow(aircraft.Callsign, follow.TargetCallsign, crossing.RunwayId);
                }
                PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, layout);
                crossing.EndAtRest(ctx);
                phases.ReplaceUpcoming([crossing, HoldingInPositionPhase.AfterFollowBreakOff()]);
                phases.AdvanceToNext(ctx);
                FlightPhysics.NotifyPhaseAdvanced(aircraft);
                return;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.FollowHOLDBreaksOffTheFollow2(aircraft.Callsign, follow.TargetCallsign);
            }
            phases.ReplaceUpcoming([]);
            follow.BreakOff();
            return;
        }

        List<Phase> upcoming = [.. phases.Phases.Skip(phases.CurrentIndex + 1)];
        if (!upcoming.Exists(static phase => phase is FollowingPhase))
        {
            return;
        }

        List<Phase> kept = [.. upcoming.TakeWhile(static phase => phase is not FollowingPhase)];
        if (((kept.Count > 0) ? kept[^1] : phases.CurrentPhase) is CrossingRunwayPhase lastCrossing)
        {
            lastCrossing.EndAtRest(CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, aircraft.Ground.Layout));
        }

        phases.ReplaceUpcoming([.. kept, HoldingInPositionPhase.AfterFollowBreakOff()]);
    }

    private static string BuildHoldMessage(AircraftState aircraft, ActiveRunways activeRunways)
    {
        Phase? phase = aircraft.Phases?.CurrentPhase;
        string? where = phase switch
        {
            TaxiingPhase => aircraft.Ground.CurrentTaxiway is { } twy ? $"on taxiway {twy}" : "while taxiing",
            CrossingRunwayPhase => "during runway crossing",
            PushbackPhase or TugReleasePhase => "during pushback",
            LineUpPhase or LinedUpAndWaitingPhase => aircraft.Phases?.AssignedRunway?.Designator is { } rwy
                ? $"on runway {RunwayIdentifier.ToDisplayDesignator(rwy)}"
                : "lined up",
            RunwayExitPhase => "during runway exit",
            FollowingPhase => "while following",
            HoldingShortPhase hs => hs.HoldShort.TargetName is { } target
                ? $"already short of {RunwayNamed(aircraft, target, aircraft.Ground.Layout, activeRunways) ?? HoldShortTarget.Describe(target)}"
                : "already holding short",
            HoldingInPositionPhase or HoldingAfterPushbackPhase or HoldingAfterExitPhase => "already in position",
            _ => null,
        };

        return where is null ? "Hold position" : $"Hold position ({where})";
    }

    /// <summary>
    /// Whether a <c>RES</c> is refused (<see cref="RefuseResumeAfterBreakOff"/>) because a <c>HOLD</c> broke off a <c>FOLLOWG</c>
    /// follow and nothing comes after the hold it ends in: holding in that hold with no phase after it, or held short with that
    /// hold the only phase after the hold short. A hold short of a departure runway or at the end of a route keeps its own refusal
    /// of <c>RES</c>. Everywhere else a <c>RES</c> takes its usual path.
    /// </summary>
    public static bool RefusesResumeTaxi(AircraftState aircraft)
    {
        if (aircraft.Phases is not { } phases)
        {
            return false;
        }

        int remaining = phases.Phases.Count - phases.CurrentIndex;
        return phases.CurrentPhase switch
        {
            HoldingInPositionPhase { EndsBrokenOffFollow: true } => remaining == 1,
            HoldingShortPhase
            {
                HoldShort: { Reason: not (HoldShortReason.DestinationRunway or HoldShortReason.RouteIncomplete), EndsNoDestinationRoute: false },
            } => (remaining == 2) && (phases.Phases[^1] is HoldingInPositionPhase { EndsBrokenOffFollow: true }),
            _ => false,
        };
    }

    /// <summary>The refusal of a <c>RES</c> where <see cref="RefusesResumeTaxi"/> holds: no route or follow is left to resume.</summary>
    internal static CommandResult RefuseResumeAfterBreakOff(AircraftState aircraft)
    {
        const string reason = "request taxi instructions";
        return new CommandResult(false, $"unable, {reason}") { PilotUnable = PilotResponder.BuildUnable(aircraft, reason) };
    }

    /// <summary>
    /// RES. Releases a HOLD/GIVEWAY, and — for an aircraft that is not held at all but has been stopped or
    /// pinned to a crawl by the ground conflict detector this tick (<see cref="AircraftGroundOps.SpeedLimit"/>
    /// is at or below <see cref="GroundConflictDetector.SlowTaxiSpeedKts"/>, which the detector clears and
    /// re-derives every pass) — does what the controller plainly means by "resume taxi" to a stalled aircraft:
    /// it breaks the conflict, exactly as BREAK does. Refusing with "not held" left the controller no way to
    /// read the difference between a hold and a detector stall except to know that BREAK is the other word.
    ///
    /// <para>Only a stall or a crawl. A higher cap is the detector holding trail speed behind traffic that is
    /// itself moving — the aircraft is taxiing, just slower — and breaking detection there would switch off
    /// collision protection for <see cref="BreakDurationSeconds"/> seconds on an aircraft nobody asked about. Nor one waiting on its
    /// stand: its 0 is its own wait, which the next detector pass ends once nothing blocks its turn.</para>
    /// </summary>
    internal static CommandResult TryResumeTaxi(AircraftState aircraft)
    {
        if (RefusesResumeTaxi(aircraft))
        {
            return RefuseResumeAfterBreakOff(aircraft);
        }

        if (!aircraft.Ground.IsImmobile)
        {
            if (!IsDetectorStalled(aircraft))
            {
                return new CommandResult(false, "Aircraft is not held");
            }

            if (StandPresence.WaitsOnStand(aircraft))
            {
                // Held at 0 by its own wait on the stand, not by traffic: the next pass ends the wait, with no conflict break.
                EndRouteExpedite(aircraft);
                return CommandDispatcher.Ok("Resume taxi");
            }

            CommandResult broken = TryBreakConflict(aircraft);
            if (!broken.Success)
            {
                return broken;
            }

            // A RES never carries EXP, so it ends a route expedite (YAAT-658 ruling).
            EndRouteExpedite(aircraft);
            return CommandDispatcher.Ok("Resume taxi — breaking ground conflict");
        }

        aircraft.Ground.Hold = null;
        EndRouteExpedite(aircraft);
        return CommandDispatcher.Ok("Resume taxi");
    }

    /// <summary>
    /// A RES that releases a runway hold short clears a HOLD held at it, as <see cref="TryResumeTaxi"/> clears one for an immobile
    /// aircraft: without it the released crossing starts at rest and never moves. Only a <see cref="HoldKind.HoldPosition"/> goes;
    /// a GIVEWAY carries across the release exactly as it carries across CROSS, and no directive is left alone.
    /// </summary>
    internal static void ReleaseHoldPosition(AircraftState aircraft)
    {
        if (aircraft.Ground.Hold is { Kind: HoldKind.HoldPosition })
        {
            aircraft.Ground.Hold = null;
        }
    }

    /// <summary>
    /// Whether a bare <c>RES</c> may pre-clear a hold short ahead of the aircraft: on the route it drives
    /// (<see cref="FollowingPhase.DrivenRouteOf"/>), still being taxied, the next uncleared hold short ahead is a taxiway or spot bar
    /// (<see cref="TaxiRoute.IsTaxiwayClassHoldShort"/>) a bare RES releases (<see cref="PreClearableHoldShortAhead"/>) — never a
    /// controller's hold short on a follower's follow route. The server publishes it as the flag that has the client offer RES.
    /// </summary>
    public static bool BareResMayPreClearAhead(AircraftState aircraft) =>
        (FollowingPhase.DrivenRouteOf(aircraft) is { IsComplete: false } route)
        && (PreClearableHoldShortAhead(aircraft, route) is { } next)
        && TaxiRoute.IsTaxiwayClassHoldShort(next);

    /// <summary>
    /// The next uncleared hold short ahead on <paramref name="route"/> a bare <c>RES</c> may pre-clear, or null: never a controller's
    /// hold short on a follower's follow route (<see cref="IsFollowerControllerHold"/>), which a bare RES while following leaves
    /// armed — it is released at the hold.
    /// </summary>
    private static HoldShortPoint? PreClearableHoldShortAhead(AircraftState aircraft, TaxiRoute route) =>
        (route.NextUnclearedHoldShortAhead() is { } next) && !IsFollowerControllerHold(aircraft, route, next) ? next : null;

    /// <summary>
    /// Whether <paramref name="next"/> is a controller's hold short on a route other than the assigned one: a follower's follow route.
    /// </summary>
    private static bool IsFollowerControllerHold(AircraftState aircraft, TaxiRoute route, HoldShortPoint next) =>
        (next.Reason == HoldShortReason.ExplicitHoldShort) && !ReferenceEquals(route, aircraft.Ground.AssignedTaxiRoute);

    /// <summary>
    /// Why a bare <c>RES</c> pre-clears nothing on <paramref name="route"/>, or null when its next uncleared hold short ahead is one
    /// it may judge: none ahead; a follower's controller hold short, which stays until the follower holds there; the bar ending a
    /// route that could not reach its destination.
    /// </summary>
    private static CommandResult? PreClearRefusal(AircraftState aircraft, TaxiRoute route, HoldShortPoint next)
    {
        if (IsFollowerControllerHold(aircraft, route, next))
        {
            return new CommandResult(
                false,
                $"Hold short of {HoldShortTarget.Describe(next.TargetName ?? "")} stays until the aircraft holds there; RES then releases it"
            );
        }

        return (next.Reason == HoldShortReason.RouteIncomplete) || next.EndsNoDestinationRoute
            ? new CommandResult(false, HoldingShortPhase.RouteIncompleteMessage(next.TargetName))
            : null;
    }

    /// <summary>
    /// True when the ground conflict detector has the aircraft stopped or crawling — its cap at or below
    /// <see cref="GroundConflictDetector.SlowTaxiSpeedKts"/> — the stall a bare RES breaks (<see cref="TryResumeTaxi"/>).
    /// </summary>
    internal static bool IsDetectorStalled(AircraftState aircraft) =>
        (aircraft.Ground.SpeedLimit is { } limit) && (limit <= GroundConflictDetector.SlowTaxiSpeedKts);

    /// <summary>
    /// Bare <c>RES</c> to an aircraft rolling on <paramref name="route"/>, neither held nor stalled by the detector: clears the
    /// next uncleared hold short ahead when it is a taxiway or spot bar (<see cref="TaxiRoute.IsTaxiwayClassHoldShort"/>), the
    /// way bare <c>CROSS</c> does, so the aircraft taxis through without stopping. Only that one bar: a later one stays armed.
    ///
    /// <para>A runway bar is refused and stays armed — crossing a runway is its own clearance, <c>CROSS</c> (7110.65
    /// §3-7-2.a.3) — and so is the bar ending a route that could not reach its destination, which takes a new TAXI. The
    /// pilot reads it back as 7110.65 P/CG CONTINUE ("continue taxi"); release per 3-7-2.a.</para>
    /// </summary>
    internal static CommandResult TryPreClearNextTaxiwayHoldShort(
        AircraftState aircraft,
        TaxiRoute route,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (route.NextUnclearedHoldShortAhead() is not { } next)
        {
            return new CommandResult(false, "No upcoming hold short to clear");
        }

        if (PreClearRefusal(aircraft, route, next) is { } refusal)
        {
            return refusal;
        }

        string runway = string.IsNullOrWhiteSpace(next.TargetName)
            ? ""
            : $" {RunwayNamed(aircraft, next.TargetName, aircraft.Ground.Layout, activeRunways) ?? HoldShortTarget.Describe(next.TargetName)}";
        if (next.Reason == HoldShortReason.DestinationRunway)
        {
            return new CommandResult(false, $"Next hold short is departure runway{runway}; issue CTO or LUAW");
        }

        if (!TaxiRoute.IsTaxiwayClassHoldShort(next) || GuardsARunway(aircraft.Ground.Layout, route, next))
        {
            return new CommandResult(false, $"Next hold short is runway{runway}; use CROSS");
        }

        next.IsCleared = true;
        NotifyTaxiHoldShortsChanged(aircraft);
        // A follower's driven route is not its queued taxi path, so only the assigned route reads on past the bar.
        HandlerReadback? continuation = ReferenceEquals(route, aircraft.Ground.AssignedTaxiRoute)
            ? RouteContinuationReadback(
                aircraft,
                route,
                next,
                new ContinuationClearance(CanonicalCommandType.Resume, [], false, activeRunways),
                layout
            )
            : null;
        return CommandDispatcher.Ok(DescribeTaxiwayHoldShortRelease(next.TargetName)) with
        {
            PilotReadback =
                continuation
                ?? new HandlerReadback(
                    CanonicalCommandType.Resume,
                    new PilotSpeechText(PhraseologyVerbalizer.ContinueTaxiRelease, PhraseologyVerbalizer.ContinueTaxiRelease)
                ),
        };
    }

    /// <summary>
    /// Whether the node a taxiway-class bar stands at also guards a runway: it is a layout
    /// <see cref="GroundNodeType.RunwayHoldShort"/> node — the ground truth the target-name test
    /// can only approximate — or another uncleared runway-class bar on the route shares it. RES never clears such a bar.
    /// </summary>
    private static bool GuardsARunway(AirportGroundLayout? layout, TaxiRoute route, HoldShortPoint bar)
    {
        if ((layout is not null) && layout.Nodes.TryGetValue(bar.NodeId, out GroundNode? node) && (node.Type == GroundNodeType.RunwayHoldShort))
        {
            return true;
        }

        return route.HoldShortPoints.Any(other =>
            !ReferenceEquals(other, bar) && !other.IsCleared && (other.NodeId == bar.NodeId) && HoldingShortPhase.ProtectsRunway(other)
        );
    }

    /// <summary>
    /// Validates that every runway in <paramref name="runways"/> has a matching upcoming crossing on
    /// <paramref name="route"/>, mutating nothing. Returns the refusal when one has no matching crossing,
    /// or matches a DestinationRunway hold-short (use CTO/LUAW for those instead); null when all match.
    /// Strict, so a multi-target pre-clear validates every runway before any is cleared.
    /// </summary>
    private static CommandResult? PlanRouteCrossings(
        AircraftState aircraft,
        TaxiRoute route,
        IReadOnlyList<string> runways,
        ActiveRunways activeRunways
    )
    {
        foreach (string rwy in runways)
        {
            bool matchedAny = false;
            foreach (HoldShortPoint hs in route.HoldShortPoints)
            {
                if (hs.TargetName is null)
                {
                    continue;
                }
                if (!RunwayIdentifier.Parse(hs.TargetName).Contains(rwy))
                {
                    continue;
                }

                // Multi-target pre-clear (e.g. CROSS A B) only clears intermediate crossings on an
                // in-progress route; crossing your own destination runway is handled by single-target
                // CROSS (TryExtendRouteAcrossDestinationRunway), so reject it here.
                if (hs.Reason == HoldShortReason.DestinationRunway)
                {
                    return CannotCrossDestinationRunway(aircraft, hs.TargetName, aircraft.Ground.Layout, activeRunways);
                }

                matchedAny = true;
            }

            if (!matchedAny)
            {
                return new CommandResult(false, $"No hold-short for {rwy} in taxi route");
            }
        }

        return null;
    }

    /// <summary>Marks every crossing validated by <see cref="PlanRouteCrossings"/> as cleared.</summary>
    private static void ApplyRouteCrossings(TaxiRoute route, IReadOnlyList<string> runways)
    {
        foreach (string rwy in runways)
        {
            foreach (HoldShortPoint hs in route.HoldShortPoints)
            {
                if (
                    hs.TargetName is not null
                    && hs.Reason != HoldShortReason.DestinationRunway
                    && RunwayIdentifier.Parse(hs.TargetName).Contains(rwy)
                )
                {
                    hs.IsCleared = true;
                }
            }
        }
    }

    /// <summary>
    /// Plans the hold-short points <paramref name="targets"/> would add or re-arm on <paramref name="route"/>,
    /// mutating nothing, and answers the refusal for a target the aircraft can't honour, or null when every one
    /// plans. Strict: every target is validated before any is applied, so a compound <c>RES HS 28R 09L</c>
    /// whose second target is unreachable leaves the route untouched. Without a layout only targets already on
    /// the route's HoldShortPoints can be matched.
    /// </summary>
    private static CommandResult? PlanExplicitHoldShorts(
        AirportGroundLayout? layout,
        TaxiRoute route,
        IReadOnlyList<HoldShortTarget> targets,
        out IReadOnlyList<ExplicitHoldShortPlan> plans
    )
    {
        var built = new List<ExplicitHoldShortPlan>(targets.Count);
        plans = built;
        foreach (HoldShortTarget target in targets)
        {
            ExplicitHoldShortPlan plan = HoldShortAnnotator.PlanExplicitHoldShort(layout, route, target);
            if (DescribeHoldShortFailure(plan.Outcome, target) is { } failure)
            {
                return failure;
            }

            built.Add(plan);
        }

        return null;
    }

    /// <summary>
    /// Commits the plans <see cref="PlanExplicitHoldShorts"/> made, in the order the controller named the
    /// targets. A runway target re-arms the route's entry-side hold-short for that runway, revoking whatever
    /// cleared it (AutoCross, an earlier CROSS, the implicit first-crossing clearance) — a controller-issued
    /// hold-short is the most recent instruction and wins. A taxiway target adds a new ExplicitHoldShort at
    /// the first matching intersection ahead.
    /// </summary>
    private static void ApplyExplicitHoldShorts(TaxiRoute route, IReadOnlyList<HoldShortTarget> targets, IReadOnlyList<ExplicitHoldShortPlan> plans)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            HoldShortAnnotator.ApplyExplicitHoldShort(route, plans[i], targets[i]);
        }
    }

    /// <summary>The uncleared bar <paramref name="plan"/> added or re-armed on <paramref name="route"/>, or null.</summary>
    private static HoldShortPoint? ArmedBar(TaxiRoute route, ExplicitHoldShortPlan plan)
    {
        int nodeId = plan.Outcome switch
        {
            ExplicitHoldShortOutcome.ReArm when plan.Existing is { } existing => existing.NodeId,
            ExplicitHoldShortOutcome.Add => plan.NodeId,
            _ => -1,
        };

        return route.GetHoldShortAt(nodeId) is { IsCleared: false } bar ? bar : null;
    }

    /// <summary>
    /// Tells a taxi already under way that its hold-shorts changed, so the segment in progress is re-aimed
    /// at the new bar on the next tick instead of driving on to the junction node it was set up for. A follow stops at its bars
    /// itself and finds a nearer controller hold short each tick, so it needs no notice.
    /// </summary>
    private static void NotifyTaxiHoldShortsChanged(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase as TaxiingPhase)?.NotifyHoldShortsChanged();

    /// <summary>
    /// Flags the bar just armed as one the aircraft cannot make — it is closer than the distance needed to
    /// brake to a stop — and answers whether it did. The taxi phase moves the stop forward to the point it
    /// can reach; the answer is decided here, at dispatch, because the controller and the crew are told in
    /// the same breath as the clearance. What cannot be complied with is refused rather than read back:
    /// P/CG "UNABLE" is "inability to comply with a specific instruction, request, or clearance", and the
    /// instruction here is AIM 2-3-5.b.3's — "the pilot MUST STOP so that no part of the aircraft extends
    /// beyond the holding position marking". A route a TAXI on the landing rollout stored behind the exit
    /// (<see cref="PhaseList.TaxiRoute"/>) is never judged: the aircraft is not on it yet.
    /// </summary>
    private static bool MarkUnmakeableHoldShort(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route, ExplicitHoldShortPlan plan) =>
        (ArmedBar(route, plan) is { } bar) && MarkUnmakeable(aircraft, layout, route, bar, 0.0);

    /// <summary>
    /// Flags <paramref name="bar"/> as one the aircraft cannot make — closer than the distance it needs to brake to a stop
    /// (<see cref="TaxiingPhase.IsHoldShortUnmakeable"/>) by more than <paramref name="marginFt"/> — and answers whether it did.
    /// Only a bar on a route the aircraft is on is judged: its assigned route, or the route it drives
    /// (<see cref="FollowingPhase.DrivenRouteOf"/>), a FOLLOWG follower's follow route (<see cref="IsAssignedOrDriven"/>).
    /// </summary>
    private static bool MarkUnmakeable(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route, HoldShortPoint bar, double marginFt)
    {
        if (
            !IsAssignedOrDriven(aircraft, route)
            || (TaxiingPhase.UnmakeableByFt(layout, route, aircraft, bar, 1.0 / SimulationEngine.PhysicsSubTickRate) is not { } byFt)
            || (byFt <= marginFt)
        )
        {
            return false;
        }

        bar.Unable = true;
        return true;
    }

    /// <summary>
    /// The rejection for a hold-short outcome the aircraft can't honour, or <c>null</c> when the plan
    /// is applicable (including the destination-runway no-op, which is a success).
    /// </summary>
    private static CommandResult? DescribeHoldShortFailure(ExplicitHoldShortOutcome outcome, HoldShortTarget target) =>
        outcome switch
        {
            ExplicitHoldShortOutcome.AlreadyEntered => AlreadyEnteredFailure(target),
            ExplicitHoldShortOutcome.NotOnRoute => new CommandResult(false, $"No match for HS {target.ToCanonical()} in taxi route"),
            _ => null,
        };

    /// <summary>
    /// Whether <paramref name="route"/> is one the aircraft is on: its assigned route, or the route it drives
    /// (<see cref="FollowingPhase.DrivenRouteOf"/>) — a FOLLOWG follower's follow route or clearing route.
    /// </summary>
    private static bool IsAssignedOrDriven(AircraftState aircraft, TaxiRoute route) =>
        ReferenceEquals(route, aircraft.Ground.AssignedTaxiRoute) || ReferenceEquals(route, FollowingPhase.DrivenRouteOf(aircraft));

    /// <summary>The refusal of a hold short of a runway the aircraft has already entered.</summary>
    private static CommandResult AlreadyEnteredFailure(HoldShortTarget target) =>
        new(false, $"Already entered RWY {RunwayIdentifier.ToDisplayDesignator(target.Target)}; use HOLD or issue a new TAXI");

    /// <summary>
    /// Recomputes every hold-short's stop position after the set of hold-shorts changed. A newly added
    /// taxiway hold-short has no offset until this runs, and a re-armed one needs its offset re-applied. A route the aircraft is
    /// on — its assigned route, or the follow route it drives (<see cref="IsAssignedOrDriven"/>) — is placed from where it stands;
    /// any other (one stored behind a runway exit) from the start of its current segment.
    /// </summary>
    internal static void RecomputeHoldShortPositions(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        TaxiRoute route,
        ActiveRunways activeRunways
    )
    {
        if (layout is null)
        {
            return;
        }

        double aircraftLengthFt = AircraftLength.ResolveFt(aircraft.AircraftType);
        bool isAssigned = IsAssignedOrDriven(aircraft, route);
        LatLon? onRoute = isAssigned ? aircraft.Position : null;
        RunwayInfo? ownRunway = isAssigned ? aircraft.Phases?.AssignedRunway : null;
        HoldShortAnnotator.ComputeHoldShortPositions(
            layout,
            route,
            aircraftLengthFt,
            onRoute,
            RunwayCrossingEnd.TailOverNamer(onRoute, layout, activeRunways, ownRunway)
        );
    }

    /// <summary>
    /// Applies a combined set of runway-crossing clearances and hold-short targets to the
    /// aircraft's taxi route — the shared core behind both RES and CROSS. Both halves are planned
    /// before either is applied (<see cref="PlanRouteCrossings"/>, <see cref="PlanExplicitHoldShorts"/>),
    /// so a refused hold-short leaves no runway pre-cleared: a refused <c>CROSS 28L HS 28R</c> changes
    /// nothing. The first failure is returned unchanged. On success the crossings are pre-cleared first
    /// and the hold-shorts then added or re-armed, so <c>CROSS 28L HS 28L</c> ends with the bar armed.
    /// Empty lists are a no-op success.
    /// </summary>
    internal static CommandResult TryApplyRouteCrossingsAndHoldShorts(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<string> crossRunways,
        IReadOnlyList<HoldShortTarget> holdShorts,
        ActiveRunways activeRunways
    )
    {
        if (FollowerRunwayHoldShortRefusal(aircraft, layout, holdShorts) is { } followerRefusal)
        {
            return followerRefusal;
        }

        // A follower held at a controller taxiway point crosses on the follow queued behind the hold, never on the assigned route
        // FOLLOWG leaves stale; its hold shorts are the follow's too, applied once the command succeeds (ApplyFollowerHoldShorts).
        if (TaxiwayPointFollow(aircraft) is { } queued)
        {
            return PreClearOnFollow(queued, crossRunways);
        }

        TaxiRoute? route = aircraft.ActiveOrStoredTaxiRoute;
        if (route is null)
        {
            return CrossingsAndHoldShortsWithoutRoute(aircraft, crossRunways, holdShorts);
        }

        if (PlanRouteCrossings(aircraft, route, crossRunways, activeRunways) is { } crossingFailure)
        {
            return crossingFailure;
        }

        // A follower's runway hold shorts are judged against its follow route too and armed after the command succeeds
        // (ApplyFollowerHoldShorts), so a stale assigned route that misses one cannot refuse it.
        IReadOnlyList<HoldShortTarget> onRoute = HoldShortsForTheRoute(aircraft, holdShorts);
        if (PlanExplicitHoldShorts(layout, route, onRoute, out IReadOnlyList<ExplicitHoldShortPlan> plans) is { } holdShortFailure)
        {
            return holdShortFailure;
        }

        ApplyRouteCrossings(route, crossRunways);
        if (plans.Count > 0)
        {
            ApplyExplicitHoldShorts(route, onRoute, plans);
            RecomputeHoldShortPositions(aircraft, layout, route, activeRunways);
            NotifyTaxiHoldShortsChanged(aircraft);
        }

        return CommandDispatcher.Ok("");
    }

    /// <summary>
    /// <see cref="TryApplyRouteCrossingsAndHoldShorts"/> for an aircraft with no taxi route: nothing to apply is a no-op success, and
    /// so is a follower's set of runway hold shorts alone, which only take those runways out of its crossing clearance
    /// (<see cref="RevokeFollowerCrossings"/>); anything else needs a route.
    /// </summary>
    private static CommandResult CrossingsAndHoldShortsWithoutRoute(
        AircraftState aircraft,
        IReadOnlyList<string> crossRunways,
        IReadOnlyList<HoldShortTarget> holdShorts
    )
    {
        if ((crossRunways.Count == 0) && (holdShorts.Count == 0))
        {
            return CommandDispatcher.Ok("");
        }

        return (crossRunways.Count == 0) && holdShorts.All(IsRunwayTarget) && (FollowOf(aircraft) is not null)
            ? CommandDispatcher.Ok("")
            : new CommandResult(false, "No taxi route assigned");
    }

    /// <summary>
    /// The follow a FOLLOWG follower keeps: its current follow, or — holding short or crossing a runway — the follow queued after
    /// it. Null for any other aircraft.
    /// </summary>
    private static FollowingPhase? FollowOf(AircraftState aircraft) =>
        aircraft.Phases switch
        {
            { CurrentPhase: FollowingPhase follow } => follow,
            { CurrentPhase: HoldingShortPhase or CrossingRunwayPhase } phases => phases
                .Phases.Skip(phases.CurrentIndex + 1)
                .OfType<FollowingPhase>()
                .FirstOrDefault(),
            _ => null,
        };

    /// <summary>
    /// The hold shorts <see cref="TryApplyRouteCrossingsAndHoldShorts"/> plans on the assigned route: all of them, less a follower's
    /// runway targets, which <see cref="ApplyFollowerHoldShorts"/> applies once the command succeeds.
    /// </summary>
    private static IReadOnlyList<HoldShortTarget> HoldShortsForTheRoute(AircraftState aircraft, IReadOnlyList<HoldShortTarget> holdShorts) =>
        FollowOf(aircraft) is null ? holdShorts : [.. holdShorts.Where(static target => !IsRunwayTarget(target))];

    /// <summary>
    /// Why a follower's runway hold shorts carried in RES or CROSS are refused, as a plain HS is (<see cref="TryFollowerHoldShort"/>):
    /// a runway it has entered (<see cref="FollowingPhase.HasEnteredRunway"/>), or one neither its follow route nor its assigned route
    /// reaches. A follow with no route yet (armed behind a hold) is judged on entry alone. Null when none is refused, and for any
    /// aircraft that is not a follower.
    /// </summary>
    private static CommandResult? FollowerRunwayHoldShortRefusal(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<HoldShortTarget> holdShorts
    )
    {
        if ((FollowOf(aircraft) is not { } follow) || (ResolvedLayout(aircraft, layout) is not { } resolved))
        {
            return null;
        }

        foreach (HoldShortTarget target in holdShorts.Where(IsRunwayTarget))
        {
            if (follow.HasEnteredRunway(aircraft, resolved, RunwayIdentifier.Parse(target.Target)))
            {
                return AlreadyEnteredFailure(target);
            }

            if (
                (follow.FollowRoute is { } followRoute)
                && !Reaches(resolved, followRoute, target)
                && !Reaches(resolved, aircraft.ActiveOrStoredTaxiRoute, target)
            )
            {
                return NoMatchOnEitherRoute(target);
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="route"/> reaches <paramref name="target"/> ahead of the aircraft.</summary>
    private static bool Reaches(AirportGroundLayout layout, TaxiRoute? route, HoldShortTarget target) =>
        (route is not null)
        && (
            HoldShortAnnotator.PlanExplicitHoldShort(layout, route, target).Outcome
            is not (ExplicitHoldShortOutcome.NotOnRoute or ExplicitHoldShortOutcome.AlreadyEntered)
        );

    /// <summary>
    /// Applies a follower's hold shorts carried in a RES or CROSS that succeeded to its follow (<see cref="FollowOf"/>), as a plain HS
    /// is (<see cref="ApplyFollowerHoldShort"/>): a runway leaves the follow's crossing clearance, a taxiway or spot is kept by it.
    /// Nothing for an aircraft that is not a follower.
    /// </summary>
    internal static void ApplyFollowerHoldShorts(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<HoldShortTarget> holdShorts,
        ActiveRunways activeRunways
    ) => _ = ApplyFollowerHoldShortsAnswering(aircraft, layout, holdShorts, activeRunways);

    /// <summary>
    /// <see cref="ApplyFollowerHoldShorts"/>, answering with the unable call of each hold short the follower can no longer brake for:
    /// empty when there is none, or the aircraft is not a follower.
    /// </summary>
    private static List<string> ApplyFollowerHoldShortsAnswering(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<HoldShortTarget> holdShorts,
        ActiveRunways activeRunways
    )
    {
        if (FollowOf(aircraft) is not { } follow)
        {
            return [];
        }

        AirportGroundLayout? resolved = ResolvedLayout(aircraft, layout);
        List<string> unable = [];
        foreach (HoldShortTarget target in holdShorts)
        {
            if (ApplyFollowerHoldShort(aircraft, follow, target, resolved, activeRunways) is { } answer)
            {
                unable.Add(answer);
            }
        }

        return unable;
    }

    /// <summary>
    /// One hold short carried in a RES or CROSS, applied to the follow <paramref name="follow"/> — the most recent instruction for
    /// it. A runway leaves the follow's crossing clearance (<see cref="FollowingPhase.RevokeCrossingClearance"/>) and is armed on the
    /// assigned route where that reaches it, unless the follower, cleared across it, can no longer brake for its bar: then it keeps
    /// the clearance and continues across (<see cref="ContinuesAcross"/>). A taxiway or spot is armed on the follow route and the
    /// assigned route wherever each reaches it and kept by the follow (<see cref="FollowingPhase.AddControllerHoldShort"/>), so every
    /// later plan arms it again. The unable call when the follower cannot hold short of it; null otherwise.
    /// </summary>
    private static string? ApplyFollowerHoldShort(
        AircraftState aircraft,
        FollowingPhase follow,
        HoldShortTarget target,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (layout is null)
        {
            KeepOnFollow(follow, target);
            return null;
        }

        if (IsRunwayTarget(target))
        {
            return HoldShortOfFollowerRunway(aircraft, follow, target, layout, activeRunways);
        }

        HoldShortArming driven = ArmOnRoute(aircraft, follow.FollowRoute, target, layout, activeRunways);
        ArmOnRoute(aircraft, aircraft.ActiveOrStoredTaxiRoute, target, layout, activeRunways);
        follow.AddControllerHoldShort(target);
        return driven.Unable ? UnableToHoldShortMessage(target) : null;
    }

    /// <summary>
    /// A runway hold short carried in a RES or CROSS for the follow <paramref name="follow"/> (<see cref="ApplyFollowerHoldShort"/>):
    /// the continuing-across call when the follower cannot brake for it (<see cref="ContinuesAcross"/>), else the runway leaves the
    /// clearance and is armed on the assigned route, with no call.
    /// </summary>
    private static string? HoldShortOfFollowerRunway(
        AircraftState aircraft,
        FollowingPhase follow,
        HoldShortTarget target,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        if (ContinuesAcross(aircraft, follow, target, layout, activeRunways))
        {
            return ContinuingAcrossMessage(target);
        }

        follow.RevokeCrossingClearance(RunwayIdentifier.Parse(target.Target));
        ArmOnRoute(aircraft, aircraft.ActiveOrStoredTaxiRoute, target, layout, activeRunways);
        return null;
    }

    /// <summary>
    /// Whether a follower cleared across the runway <paramref name="target"/> names can no longer brake for that runway's next bar on
    /// the follow route it drives (<see cref="IsRunwayBarUnmakeable"/>): the hold short cannot be made, so it keeps the clearance
    /// and continues across. False for a follow with no route (one queued behind a hold or a crossing).
    /// </summary>
    private static bool ContinuesAcross(
        AircraftState aircraft,
        FollowingPhase follow,
        HoldShortTarget target,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    ) =>
        follow.CrossingClearedRunways.Any(cleared => cleared.Overlaps(RunwayIdentifier.Parse(target.Target)))
        && ArmOnRoute(aircraft, follow.FollowRoute, target, layout, activeRunways).Unable;

    /// <summary>
    /// The answer to a runway hold short a follower cleared across it can no longer brake for (<see cref="ContinuesAcross"/>):
    /// <c>Unable to hold short of runway 28R, continuing across</c>.
    /// </summary>
    private static string ContinuingAcrossMessage(HoldShortTarget target) =>
        $"Unable to hold short of {PhraseologyVerbalizer.RenderHoldShortTarget(target, spoken: false)}, continuing across";

    /// <summary><paramref name="message"/> with each unable call joined after it.</summary>
    private static string WithUnableAnswers(string message, IReadOnlyList<string> unable) =>
        unable.Count == 0 ? message : string.Join("; ", [message, .. unable]);

    /// <summary>
    /// Keeps <paramref name="target"/> on <paramref name="follow"/>: a runway leaves its crossing clearance
    /// (<see cref="FollowingPhase.RevokeCrossingClearance"/>), a taxiway or spot is kept (<see cref="FollowingPhase.AddControllerHoldShort"/>).
    /// </summary>
    private static void KeepOnFollow(FollowingPhase follow, HoldShortTarget target)
    {
        if (IsRunwayTarget(target))
        {
            follow.RevokeCrossingClearance(RunwayIdentifier.Parse(target.Target));
        }
        else
        {
            follow.AddControllerHoldShort(target);
        }
    }

    /// <summary>
    /// RES with hold shorts, runways or taxiways, and no crossing, to a follower rolling on its follow (not held, not stalled): it
    /// holds nothing to resume, so it is the hold shorts alone, answered as a plain HS (<see cref="TryFollowerHoldShort"/>) for each.
    /// Null for every other RES, which the release paths answer.
    /// </summary>
    internal static CommandResult? TryRollingFollowerHoldShorts(
        AircraftState aircraft,
        ResumeCommand resume,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (
            !IsRollingFollowerWithOnlyHoldShorts(aircraft, resume, out FollowingPhase? follow)
            || (ResolvedLayout(aircraft, layout) is not { } resolved)
        )
        {
            return null;
        }

        return FollowerRunwayHoldShortRefusal(aircraft, resolved, resume.HoldShorts)
            ?? HoldEachShort(aircraft, follow, resume, resolved, activeRunways);
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/> is a follower rolling on its follow <paramref name="follow"/> (not held, not stalled) and
    /// <paramref name="resume"/> crosses nothing and carries hold shorts, runways or taxiways (<see cref="TryRollingFollowerHoldShorts"/>).
    /// </summary>
    private static bool IsRollingFollowerWithOnlyHoldShorts(
        AircraftState aircraft,
        ResumeCommand resume,
        [NotNullWhen(true)] out FollowingPhase? follow
    )
    {
        follow = aircraft.Phases?.CurrentPhase as FollowingPhase;
        return (follow is not null)
            && !aircraft.Ground.IsImmobile
            && !IsDetectorStalled(aircraft)
            && (resume.CrossRunways.Count == 0)
            && (resume.HoldShorts.Count > 0);
    }

    /// <summary>
    /// Each of <paramref name="resume"/>'s hold shorts, runways or taxiways, as a plain HS to <paramref name="follow"/>'s follower, every one judged
    /// before any is applied: the first refused (<see cref="FollowerHoldShortRefusal"/>) answers the RES with none applied; otherwise
    /// each is applied (<see cref="ApplyFollowerPlainHoldShort"/>) and their answers joined.
    /// </summary>
    private static CommandResult HoldEachShort(
        AircraftState aircraft,
        FollowingPhase follow,
        ResumeCommand resume,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        if (
            resume
                .HoldShorts.Select(target => FollowerHoldShortRefusal(aircraft, follow, target, layout))
                .FirstOrDefault(static r => r is not null) is
            { } refused
        )
        {
            return refused;
        }

        List<CommandResult> answers =
        [
            .. resume.HoldShorts.Select(target => ApplyFollowerPlainHoldShort(aircraft, follow, target, layout, activeRunways)),
        ];
        return answers.Count == 1 ? answers[0] : CommandDispatcher.Ok(string.Join("; ", answers.Select(static a => a.Message)));
    }

    /// <summary>
    /// CROSS, with its <c>EXP</c> ("cross without delay", 7110.65 §3-7-2.j). Every crossing the command releases or pre-clears is
    /// marked <see cref="HoldShortPoint.IsExpedited"/> before the release, so a crossing phase built now reads it; a refused CROSS
    /// takes the marks back. A release from a stop without EXP ends a route expedite, as every release without EXP does; a
    /// pre-clearance while rolling leaves it running.
    /// </summary>
    internal static CommandResult TryCrossRunway(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft,
        ActiveRunways activeRunways
    )
    {
        var holdPhase = aircraft.Phases?.CurrentPhase as HoldingShortPhase;
        bool releasesHold = CrossReleasesHold(holdPhase, cross);
        bool releasesLahsoHold = aircraft.Phases?.CurrentPhase is RunwayHoldingPhase;
        // The hold ending a route cut short of a taxiway it never drives leads nowhere past it, so no CROSS releases it; a runway
        // bar the route ends at is the hold short of that runway, which its CROSS releases across to the far side.
        if (releasesHold && holdPhase is { HoldShort: { EndsNoDestinationRoute: true, Reason: not HoldShortReason.RunwayCrossing } })
        {
            return new CommandResult(false, HoldingShortPhase.RouteIncompleteMessage(holdPhase.HoldShort.TargetName));
        }

        // A release from the post-LAHSO runway hold clears no bar of a stored route, so it marks none expedited either.
        List<HoldShortPoint> targets = releasesLahsoHold ? [] : CrossingTargets(aircraft, cross, releasesHold ? holdPhase : null);
        List<HoldShortPoint> marked = [];
        if (cross.Expedite)
        {
            marked = [.. targets.Where(static hs => !hs.IsExpedited)];
            marked.ForEach(static hs => hs.IsExpedited = true);
        }

        CommandResult result = TryCrossRunwayCore(aircraft, cross, layout, findAircraft, activeRunways);
        if (!result.Success)
        {
            marked.ForEach(static hs => hs.IsExpedited = false);
            return result;
        }

        if (!cross.Expedite)
        {
            EndExpeditesOfAPlainCross(aircraft, releasesHold, targets);
            return result;
        }

        // A release from the post-LAHSO runway hold read its own "without delay" (TryReleaseLahsoHold): there is no continuation
        // readback here to echo it, and a second one must not be added.
        return releasesLahsoHold ? result : WithExpediteEcho(cross, result);
    }

    /// <summary>
    /// An accepted <c>CROSS … EXP</c>'s <paramref name="result"/> with its "without delay": added to a single-runway crossing's
    /// message, while the multi-runway / HS path already echoes the command's own description, its "without delay" included.
    /// </summary>
    private static CommandResult WithExpediteEcho(CrossRunwayCommand cross, CommandResult result)
    {
        bool describesItself = (cross.RunwayIds.Count > 1) || (cross.HoldShorts.Count > 0);
        return describesItself ? result : result with { Message = result.Message + CommandDescriber.WithoutDelaySuffix };
    }

    /// <summary>
    /// Whether <paramref name="cross"/> releases the hold <paramref name="holdPhase"/> holds the aircraft at: a bare CROSS, or
    /// one naming the held bar's runway. False when the aircraft is not holding short.
    /// </summary>
    private static bool CrossReleasesHold(HoldingShortPhase? holdPhase, CrossRunwayCommand cross) =>
        (holdPhase is not null)
        && (
            ((cross.RunwayIds.Count == 0) && (cross.HoldShorts.Count == 0))
            || cross.RunwayIds.Any(r => HoldShortAnnotator.TargetMatches(holdPhase.HoldShort.TargetName, r))
        );

    /// <summary>
    /// A CROSS without EXP restates the crossing clearance without the expedite, which cancels it (7110.65 §2-1-5.b, by
    /// analogy). Released from a stop (<paramref name="releasesHold"/>) it also ends the route expedite, with every crossing
    /// mark; a pre-clearance while rolling clears only the crossings it names (<paramref name="targets"/>).
    /// </summary>
    private static void EndExpeditesOfAPlainCross(AircraftState aircraft, bool releasesHold, List<HoldShortPoint> targets)
    {
        if (releasesHold)
        {
            EndRouteExpedite(aircraft);
        }
        else
        {
            ClearCrossingExpedites(aircraft, targets);
        }
    }

    /// <summary>
    /// Ends the route expedite (<see cref="AircraftGroundOps.IsExpeditingTaxi"/>) and every crossing expedite with it: each mark on the
    /// route's hold-shorts (<see cref="HoldShortPoint.IsExpedited"/>) and each crossing phase flying one. Whatever ends a route expedite
    /// ends them all (YAAT-658 owner ruling): NORM, SPD, RNS, HOLD, HS, GIVEWAY, a TAXI/TAXIAUTO without EXP, a release without EXP.
    /// </summary>
    internal static void EndRouteExpedite(AircraftState aircraft)
    {
        aircraft.Ground.IsExpeditingTaxi = false;
        if (aircraft.ActiveOrStoredTaxiRoute is { } route)
        {
            route.HoldShortPoints.ForEach(static hs => hs.IsExpedited = false);
        }

        foreach (CrossingRunwayPhase crossing in aircraft.Phases?.Phases.OfType<CrossingRunwayPhase>() ?? [])
        {
            crossing.EndExpedite();
        }
    }

    /// <summary>Clears the crossing expedite of <paramref name="crossings"/>, and of any crossing phase crossing at one of them.</summary>
    private static void ClearCrossingExpedites(AircraftState aircraft, List<HoldShortPoint> crossings)
    {
        crossings.ForEach(static hs => hs.IsExpedited = false);
        HashSet<int> approachNodeIds = [.. crossings.Select(static hs => hs.NodeId)];
        foreach (CrossingRunwayPhase crossing in aircraft.Phases?.Phases.OfType<CrossingRunwayPhase>() ?? [])
        {
            if (approachNodeIds.Contains(crossing.ApproachNodeId))
            {
                crossing.EndExpedite();
            }
        }
    }

    /// <summary>
    /// The crossings <paramref name="cross"/> clears: the held bar it releases, every route hold-short of a runway or taxiway it names,
    /// and for a bare CROSS the next uncleared hold-short. A CROSS EXP marks them expedited, a CROSS without EXP clears their marks.
    /// </summary>
    private static List<HoldShortPoint> CrossingTargets(AircraftState aircraft, CrossRunwayCommand cross, HoldingShortPhase? released)
    {
        var targets = new List<HoldShortPoint>();
        if (released is not null)
        {
            targets.Add(released.HoldShort);
        }

        if (aircraft.ActiveOrStoredTaxiRoute is { } route)
        {
            if ((cross.RunwayIds.Count == 0) && (cross.HoldShorts.Count == 0) && (released is null))
            {
                targets.AddRange(route.HoldShortPoints.Where(static hs => !hs.IsCleared).Take(1));
            }

            targets.AddRange(route.HoldShortPoints.Where(hs => cross.RunwayIds.Any(r => HoldShortAnnotator.TargetMatches(hs.TargetName, r))));
        }

        return [.. targets.Distinct()];
    }

    private static CommandResult TryCrossRunwayCore(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft,
        ActiveRunways activeRunways
    )
    {
        // Stopped on the runway after a LAHSO landing: the hold is short of the intersecting runway, with no route of its own
        // behind it; a TAXI may have stored one at the hold or on the rollout.
        if (aircraft.Phases is { CurrentPhase: RunwayHoldingPhase runwayHold } phases)
        {
            // A TAXI stored at the hold starts now, from where the aircraft stands (GroundCommandHandler.RolloutTaxi.cs); a route
            // stored on the rollout is joined from the runway exit after the release, as before.
            AirportGroundLayout? heldLayout = ResolvedLayout(aircraft, layout);
            bool startsStoredRoute = StoredRouteStartsAtAircraft(aircraft, heldLayout);
            CommandResult release = TryReleaseLahsoHold(aircraft, phases, runwayHold, cross, startsStoredRoute);
            if (release.Success && startsStoredRoute)
            {
                StartTaxiStoredAtLahsoHold(aircraft, heldLayout!, activeRunways);
            }

            return release;
        }

        // Bare CROSS: clear the next uncleared hold-short on the route.
        if (cross.RunwayIds.Count == 0 && cross.HoldShorts.Count == 0)
        {
            return TryCrossNextHoldShort(aircraft, cross, layout, activeRunways);
        }

        // A FOLLOWG follower crosses on its own route, which its assigned route predates; the hold shorts it carries are the
        // follow's (TryCrossOnFollowerRoute): a runway leaves the follow's clearance, a taxiway or spot is kept by it.
        if (FollowerRouteFor(aircraft, cross.RunwayIds, layout, findAircraft) is { } followerRoute)
        {
            return TryCrossOnFollowerRoute(aircraft, cross, layout, followerRoute, activeRunways);
        }

        // A single runway with no hold-short modifier keeps its dedicated path, which can also
        // cross a *destination* runway to the far side (TryExtendRouteAcrossDestinationRunway)
        // and drives the CROSS; HOLD chaining. Multi-runway / HS forms use the shared engine.
        if (cross.RunwayIds.Count == 1 && cross.HoldShorts.Count == 0)
        {
            return TryCrossSingleRunway(aircraft, cross, layout, activeRunways);
        }

        return TryCrossMultiple(aircraft, cross, layout, activeRunways);
    }

    /// <summary>
    /// CROSS to an aircraft held on the runway after a LAHSO stop (<see cref="RunwayHoldingPhase"/>). A bare CROSS, or one naming
    /// the runway it holds short of (either end) and nothing else, is the crossing clearance: it satisfies the hold and voids the
    /// LAHSO limit, so the runway exit that follows may take any exit past the point. A CROSS that carries hold-short targets, or
    /// names any other runway, is refused: releasing the hold would drop the rest of the instruction. The hold has no route of
    /// its own; a route stored at it starts from the aircraft on the release (<paramref name="startsStoredRoute"/>), and one
    /// stored on the rollout is joined from the runway exit that follows.
    /// </summary>
    private static CommandResult TryReleaseLahsoHold(
        AircraftState aircraft,
        PhaseList phases,
        RunwayHoldingPhase runwayHold,
        CrossRunwayCommand cross,
        bool startsStoredRoute
    )
    {
        string crossing = runwayHold.CrossingRunwayId;
        string display = RunwayIdentifier.ToDisplayDesignator(crossing);
        if (cross.HoldShorts.Count > 0)
        {
            // A crossing that also names a hold short is a legal clearance YAAT cannot carry from the runway hold: the controller
            // is told how to restate it, and the pilot is not made to refuse a clearance it was never given in a form it can take.
            return new CommandResult(false, $"Unable, holding short of runway {display}; say crossing clearance without hold-short instructions");
        }

        if ((cross.RunwayIds.Count > 0) && !cross.RunwayIds.All(r => HoldShortAnnotator.TargetMatches(crossing, r)))
        {
            return RefuseHeldLahsoCross(aircraft, display, $"Unable, holding short of runway {display}");
        }

        // The crossing's EXP is the runway exit's own expedite, the field RunwayExitPhase reads for a max-effort exit and the one
        // EXIT … EXP sets. A release that starts a stored route (startsStoredRoute) runs no exit: its EXP is the route's
        // expedite. A plain CROSS leaves a standing expedite alone.
        if (cross.Expedite && startsStoredRoute)
        {
            aircraft.Ground.IsExpeditingTaxi = true;
        }
        else if (cross.Expedite)
        {
            aircraft.Ground.IsExpeditingExit = true;
        }

        ReleaseLahsoHold(aircraft, phases, runwayHold);
        // The release reads its own "without delay": the hold's crossing is no hold short on a route that would carry it, and a
        // command naming several runways has no continuation readback of its own to say it (TryCrossRunway skips
        // WithExpediteEcho for a release).
        string expedite = cross.Expedite ? CommandDescriber.WithoutDelaySuffix : "";
        // The pilot reads the crossing back itself, "cross runway one left" (7110.65 §3-7-2.a.3), with the expedite after it
        // (§3-7-2.j): no route continuation says it, not even a stored route's, whose readback came with its TAXI.
        return CommandDispatcher.Ok($"Cross runway {display}{expedite}") with
        {
            PilotReadback = new HandlerReadback(
                CanonicalCommandType.CrossRunway,
                new PilotSpeechText($"cross runway {display}{expedite}", $"cross runway {PhraseologyVerbalizer.SpellRunway(display)}{expedite}")
            ),
        };
    }

    /// <summary>
    /// Releases the post-LAHSO runway hold for a CROSS: satisfies its crossing clearance (the hold completes on its next tick), clears
    /// the LAHSO hold-short from the phase list, so no exit limit remains, and logs the clearance.
    /// </summary>
    private static void ReleaseLahsoHold(AircraftState aircraft, PhaseList phases, RunwayHoldingPhase runwayHold)
    {
        runwayHold.SatisfyClearance(ClearanceType.RunwayCrossing);
        phases.LahsoHoldShort = null;
        Log.LAHSOClearedToCrossRunway(aircraft.Callsign, runwayHold.CrossingRunwayId);
    }

    /// <summary>
    /// Ends the post-LAHSO runway hold for an exit naming the held runway: satisfies its crossing requirement (the hold completes on
    /// its next tick) and logs the release. The LAHSO hold-short stays in force, the exit onto that runway alone exempt from it, so
    /// this is no crossing clearance (<see cref="TryStoreTaxiAtLahsoHold"/> tells the two apart by the hold-short).
    /// </summary>
    private static void SatisfyLahsoHold(AircraftState aircraft, RunwayHoldingPhase runwayHold)
    {
        runwayHold.SatisfyClearance(ClearanceType.RunwayCrossing);
        Log.LAHSOHoldReleasedForExitOntoRunway(aircraft.Callsign, runwayHold.CrossingRunwayId);
    }

    /// <summary>True when <paramref name="preference"/> names the runway <paramref name="runwayHold"/> holds short of, either end.</summary>
    private static bool ExitNamesHeldRunway(ExitPreference preference, RunwayHoldingPhase runwayHold) =>
        (preference.Taxiway is { } token) && HoldShortAnnotator.TargetMatches(runwayHold.CrossingRunwayId, token);

    /// <summary>A CROSS refused while held, with the pilot's own "unable" beside the controller-facing text.</summary>
    private static CommandResult RefuseHeldLahsoCross(AircraftState aircraft, string display, string message) =>
        new(false, message) { PilotUnable = PilotResponder.BuildUnable(aircraft, $"holding short of runway {display}") };

    /// <summary>
    /// Multi-runway (and/or HS-modified) CROSS. If the aircraft is holding short of one of the
    /// listed runways, that clearance is satisfied immediately (it starts crossing); the rest are
    /// pre-cleared on the upcoming route and any hold-shorts are armed, reusing the same atomic
    /// engine as RES (<see cref="TryApplyRouteCrossingsAndHoldShorts"/>).
    /// </summary>
    private static CommandResult TryCrossMultiple(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        var holdPhase = aircraft.Phases?.CurrentPhase as HoldingShortPhase;
        string? currentHoldMatch = null;
        if (holdPhase is not null)
        {
            foreach (string rwy in cross.RunwayIds)
            {
                if (HoldShortAnnotator.TargetMatches(holdPhase.HoldShort.TargetName, rwy))
                {
                    currentHoldMatch = rwy;
                    break;
                }
            }
        }

        // Can't cross a destination runway you're holding short of mid-route (use LUAW/CTO).
        if (currentHoldMatch is not null && holdPhase!.HoldShort.Reason == HoldShortReason.DestinationRunway && !HasArrivedAtHoldShort(aircraft))
        {
            return CannotCrossDestinationRunway(aircraft, holdPhase.HoldShort.TargetName, ResolvedLayout(aircraft, layout), activeRunways);
        }

        // The current-hold runway is satisfied via the phase, so only the remaining listed
        // runways are pre-cleared as upcoming crossings.
        IReadOnlyList<string> upcoming = currentHoldMatch is null
            ? cross.RunwayIds
            : [.. cross.RunwayIds.Where(r => !string.Equals(r, currentHoldMatch, StringComparison.OrdinalIgnoreCase))];

        // A refused release leaves nothing behind: the layout its crossing is planned on is settled before the route's
        // pre-clears land, so a CROSS that cannot plan its crossing pre-clears nothing.
        if ((currentHoldMatch is not null) && (ResolvedLayout(aircraft, layout) is null))
        {
            return NoGroundLayout();
        }

        CommandResult applied = TryApplyRouteCrossingsAndHoldShorts(aircraft, layout, upcoming, cross.HoldShorts, activeRunways);
        if (!applied.Success)
        {
            return applied;
        }

        // The route as queued before the release, which a completed route's synthetic crossing replaces.
        TaxiRoute? queued = aircraft.Ground.AssignedTaxiRoute;
        HoldShortPoint? released = null;
        if (currentHoldMatch is not null)
        {
            CommandResult continuation = PrepareOnwardAfterCrossingRelease(aircraft, holdPhase!, cross.RunwayIds, layout, activeRunways);
            if (!continuation.Success)
            {
                return continuation;
            }

            holdPhase!.SatisfyClearance(ClearanceType.RunwayCrossing);
            released = holdPhase.HoldShort;
        }
        else if ((holdPhase is null) && (queued is not null))
        {
            released = FirstHoldShortAhead(
                queued,
                hs => hs.IsCleared && cross.RunwayIds.Any(r => HoldShortAnnotator.TargetMatches(hs.TargetName, r))
            );
        }

        ApplyFollowerHoldShorts(aircraft, layout, cross.HoldShorts, activeRunways);
        return CommandDispatcher.Ok(CommandDescriber.DescribeNatural(cross)) with
        {
            PilotReadback = released is null
                ? null
                : CrossContinuationReadback(aircraft, queued, released, CrossClearance(cross, activeRunways), layout),
        };
    }

    private static HandlerReadback? CrossContinuationReadback(
        AircraftState aircraft,
        TaxiRoute? queued,
        HoldShortPoint released,
        ContinuationClearance clearance,
        AirportGroundLayout? layout
    ) => RouteContinuationReadback(aircraft, queued, released, clearance, layout);

    /// <summary>What <paramref name="cross"/> said, for its continuation readback, with the room's active runways.</summary>
    private static ContinuationClearance CrossClearance(CrossRunwayCommand cross, ActiveRunways activeRunways) =>
        new(CanonicalCommandType.CrossRunway, RunwaysNamed(cross.RunwayIds, cross.HoldShorts), cross.Expedite, activeRunways);

    private static CommandResult TryCrossSingleRunway(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        string target = cross.RunwayIds[0];
        // Currently holding short AT the requested target: satisfy the clearance now.
        // Target match works for both runway designators (e.g. CROSS 28R against
        // "28R/10L") and taxiway/intersection names (e.g. CROSS B against "B").
        if (aircraft.Phases?.CurrentPhase is HoldingShortPhase holdPhase && HoldShortAnnotator.TargetMatches(holdPhase.HoldShort.TargetName, target))
        {
            // A DestinationRunway hold-short is a departure hold (use LUAW/CTO) only while the
            // taxi is still in progress. Once the route has completed at it, CROSS undesignates
            // the runway and taxis the aircraft across to the far-side hold-short instead.
            if (holdPhase.HoldShort.Reason == HoldShortReason.DestinationRunway && !HasArrivedAtHoldShort(aircraft))
            {
                return CannotCrossDestinationRunway(aircraft, holdPhase.HoldShort.TargetName, ResolvedLayout(aircraft, layout), activeRunways);
            }

            TaxiRoute? queued = aircraft.Ground.AssignedTaxiRoute;
            CommandResult continuation = PrepareOnwardAfterCrossingRelease(aircraft, holdPhase, [target], layout, activeRunways);
            if (!continuation.Success)
            {
                return continuation;
            }

            holdPhase.SatisfyClearance(ClearanceType.RunwayCrossing);
            return CommandDispatcher.Ok(CrossEcho(target)) with
            {
                PilotReadback = CrossContinuationReadback(aircraft, queued, holdPhase.HoldShort, CrossClearance(cross, activeRunways), layout),
            };
        }

        // Either not holding short, or holding short of a different target:
        // pre-clear matching upcoming hold-short(s) on the taxi route. Accepts
        // both runway designators and taxiway/intersection names.
        return TryCrossRoutelessOrRefuse(aircraft, cross, layout, activeRunways)
            ?? TryPreClearRouteCrossing(aircraft, cross, aircraft.ActiveOrStoredTaxiRoute!, layout, activeRunways);
    }

    /// <summary>
    /// <c>CROSS {runway}</c> pre-clearing the hold-shorts of that runway (or taxiway) on <paramref name="route"/>. A destination
    /// runway, or the runway bar ahead that a destination-less route ends at, has the route extended across it; a CROSS that leaves
    /// no hold-short of the target ahead to clear is refused, never answered with an OK that moves the aircraft nowhere.
    /// </summary>
    private static CommandResult TryPreClearRouteCrossing(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        TaxiRoute route,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        string target = cross.RunwayIds[0];
        List<HoldShortPoint> matching = route.HoldShortPoints.FindAll(hs => HoldShortAnnotator.TargetMatches(hs.TargetName, target));
        if (matching.Count == 0)
        {
            return new CommandResult(false, $"No hold-short for {target} in taxi route");
        }

        if (matching.Find(hs => (hs.Reason == HoldShortReason.DestinationRunway) || IsRouteEndBarAhead(route, hs)) is { } extended)
        {
            return (extended.Reason == HoldShortReason.DestinationRunway)
                ? TryExtendRouteAcrossDestinationRunway(aircraft, extended, target, layout, activeRunways)
                : TryExtendRouteAcrossEndBar(aircraft, extended, target, layout, activeRunways);
        }

        // Every bar of the target already behind the aircraft (or the route complete): unless a crossing is under way, the CROSS
        // would move the aircraft nowhere.
        if ((aircraft.Phases?.CurrentPhase is not CrossingRunwayPhase) && !matching.Exists(hs => IsBarStillToCross(route, hs)))
        {
            return NotHoldingShortOf(target);
        }

        matching.ForEach(static hs => hs.IsCleared = true);
        return PreClearedRouteCrossingResult(aircraft, cross, route, layout, activeRunways);
    }

    /// <summary>
    /// <paramref name="hs"/> lies ahead on <paramref name="route"/>, or at the node the aircraft's current segment leaves from (a
    /// route that starts at the bar the aircraft stands at).
    /// </summary>
    private static bool IsBarStillToCross(TaxiRoute route, HoldShortPoint hs) =>
        (route.SegmentIndexAhead(hs.NodeId) != int.MaxValue) || IsAtCurrentSegmentStart(route, hs);

    /// <summary>Whether <paramref name="hs"/> lies at the node the aircraft's current segment on <paramref name="route"/> leaves from.</summary>
    private static bool IsAtCurrentSegmentStart(TaxiRoute route, HoldShortPoint hs) =>
        (route.CurrentSegmentIndex < route.Segments.Count) && (route.Segments[Math.Max(0, route.CurrentSegmentIndex)].FromNodeId == hs.NodeId);

    /// <summary>
    /// The OK of a route pre-clearance: held at another bar the aircraft goes nowhere yet; rolling, it reads on from the first
    /// pre-cleared bar of the target ahead.
    /// </summary>
    private static CommandResult PreClearedRouteCrossingResult(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        TaxiRoute route,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        string target = cross.RunwayIds[0];
        HoldShortPoint? ahead =
            aircraft.Phases?.CurrentPhase is HoldingShortPhase
                ? null
                : FirstHoldShortAhead(route, hs => hs.IsCleared && HoldShortAnnotator.TargetMatches(hs.TargetName, target));
        return CommandDispatcher.Ok(CrossEcho(target)) with
        {
            PilotReadback = ahead is null
                ? null
                : CrossContinuationReadback(aircraft, aircraft.Ground.AssignedTaxiRoute, ahead, CrossClearance(cross, activeRunways), layout),
        };
    }

    /// <summary>
    /// True when <paramref name="cross"/> names one runway, with no hold-short modifier, while the aircraft holds short of a
    /// taxiway (<see cref="HeldShortTaxiway"/>) on a route that holds no hold short of that runway: the case the route's own
    /// pre-clearance cannot serve, which <see cref="TryCrossFromTaxiwayHold"/> answers by taxiing on along the held taxiway. Never
    /// for a <c>FOLLOWG</c> follower with its follow queued behind the hold (<see cref="FollowOf"/>): its crossing is that follow's.
    /// </summary>
    internal static bool CrossesFromTaxiwayHold(AircraftState aircraft, CrossRunwayCommand cross) =>
        IsOneRunwayAlone(cross)
        && (FollowOf(aircraft) is null)
        && (HeldShortTaxiway(aircraft) is not null)
        && (aircraft.ActiveOrStoredTaxiRoute is { } route)
        && !route.HoldShortPoints.Exists(hs => HoldShortAnnotator.TargetMatches(hs.TargetName, cross.RunwayIds[0]));

    /// <summary>Whether <paramref name="cross"/> names one runway and nothing else: no taxiway, no hold short.</summary>
    private static bool IsOneRunwayAlone(CrossRunwayCommand cross) =>
        (cross.RunwayIds.Count == 1) && (cross.HoldShorts.Count == 0) && IsRunwayName(cross.RunwayIds[0]);

    /// <summary>
    /// <c>CROSS {runway}</c> while held short of a taxiway whose route never reaches that runway
    /// (<see cref="CrossesFromTaxiwayHold"/>): the aircraft taxis on along the held taxiway across the runway, the crossing cleared,
    /// and holds at the route's end past the runway's far-side holding position (<c>TAXI {taxiway} CROSS {runway}</c>, whose
    /// far-side anchor ends the route there). When the taxiway reaches another runway first, the pilot says unable, naming it;
    /// when the taxiway does not cross the runway at all, the controller is told. Neither refusal changes anything. The taxi
    /// keeps a commanded taxi speed and pre-clears no other crossing, whatever the room's auto-cross mode. It is not a new taxi
    /// clearance, so the aircraft keeps its runway assignment (<see cref="TaxiCoreOptions.KeepsRunwayAssignment"/>); a stored
    /// departure clearance is dropped, as by any taxi, since the route's end past the far-side bar would otherwise consume it.
    /// </summary>
    internal static CommandResult TryCrossFromTaxiwayHold(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout layout,
        TaxiDispatch dispatch
    )
    {
        string taxiway = HeldShortTaxiway(aircraft) ?? throw new InvalidOperationException($"{aircraft.Callsign} is not held short of a taxiway");
        string target = cross.RunwayIds[0];
        string display = RunwayIdentifier.ToDisplayDesignator(target);
        var taxi = new TaxiCommand([taxiway], [], Expedite: cross.Expedite, CrossRunways: [target]);
        TaxiDispatch crossDispatch = dispatch with { AutoCrossRunwayMode = AutoCrossRunwayMode.Off };
        TaxiRoute? route = ResolveTaxiRoute(aircraft, taxi, layout, crossDispatch with { ListAircraft = null });
        HoldShortPoint? crossing = route?.HoldShortPoints.Find(hs =>
            (hs.Reason == HoldShortReason.RunwayCrossing) && (hs.TargetName is { } name) && RunwayIdentifier.Parse(name).Contains(target)
        );
        if ((route is null) || (crossing is null))
        {
            Log.CROSSHeldShortOfTheTaxiway(aircraft.Callsign, display, taxiway);
            return new CommandResult(false, $"CROSS {display}: taxiway {taxiway} does not cross runway {display}");
        }

        if (route.HoldShortPoints.TakeWhile(hs => !ReferenceEquals(hs, crossing)).FirstOrDefault(IsUnclearedRunwayCrossing) is { } first)
        {
            RunwayInfo? reference = aircraft.Phases?.AssignedRunway ?? CommandDispatcher.ResolveRunway(aircraft, target);
            string firstEnd = RunwayTailClearance.HeldShortRunwayEnd(layout, first.TargetName!, reference, aircraft, dispatch.ActiveRunways);
            PilotSpeechText unable = PilotResponder.BuildUnableNeedToCrossRunway(aircraft, firstEnd, taxiway);
            return new CommandResult(false, unable.Terminal) { PilotUnable = unable };
        }

        double? commandedTaxiSpeedKts = aircraft.Ground.CommandedTaxiSpeedKts;
        TaxiCoreOptions options = TaxiCoreOptions.For(crossDispatch, isTaxiAuto: false) with { KeepsRunwayAssignment = true };
        CommandResult result = TryTaxiCore(aircraft, taxi, layout, options);
        if (!result.Success)
        {
            return result;
        }

        aircraft.Ground.CommandedTaxiSpeedKts = commandedTaxiSpeedKts;
        return result with { PilotReadback = CrossAtTaxiwayReadback(cross, taxiway), TaxiRouteReadback = null };
    }

    /// <summary>
    /// The pilot's readback of <paramref name="cross"/> given at the hold short of <paramref name="taxiway"/>: the crossing as the
    /// rule speaks it, and where it crosses ("cross runway 28R at J"; AIM 4-3-18.a.9.b, 4-3-18.b.1). No taxi route is read back,
    /// since none was issued.
    /// </summary>
    private static HandlerReadback? CrossAtTaxiwayReadback(CrossRunwayCommand cross, string taxiway) =>
        (PhraseologyVerbalizer.VerbalizeTerminal(cross) is { } terminal) && (PhraseologyVerbalizer.Verbalize(cross) is { } spoken)
            ? new HandlerReadback(
                CanonicalCommandType.CrossRunway,
                new PilotSpeechText($"{terminal} at {taxiway}", $"{spoken} at {PhraseologyVerbalizer.SpellTaxiway(taxiway)}")
            )
            : null;

    private static bool IsUnclearedRunwayCrossing(HoldShortPoint hs) =>
        (hs.Reason == HoldShortReason.RunwayCrossing) && !hs.IsCleared && (hs.TargetName is not null);

    /// <summary>
    /// True when the aircraft is standing AT its hold short rather than still taxiing to it: the route completed
    /// there, or there is no route at all because the aircraft was put at the bar by something other than a taxi
    /// clearance (an <c>ATXI</c> to a runway). A destination-runway hold is a departure hold — CROSS is refused
    /// for LUAW/CTO — only while the taxi is still running; once the aircraft is at the bar, CROSS undesignates
    /// the runway and taxis it across.
    /// </summary>
    internal static bool HasArrivedAtHoldShort(AircraftState aircraft) => aircraft.Ground.AssignedTaxiRoute is null or { IsComplete: true };

    /// <summary>
    /// Prepare what follows the hold a crossing clearance is about to release: a follow armed behind it gets a
    /// crossing in front of it, and a completed route gets a synthetic crossing to the far side. Anything else —
    /// a route still in progress — already queues its own crossing. <paramref name="clearedRunways"/> are the
    /// runways the clearance names (the held runway included), which a released follow keeps crossing without
    /// stopping. Refused with "No ground layout available" when neither the aircraft nor the dispatch context
    /// (<paramref name="layout"/>) carries a layout: a released hold with no crossing to drive strands the aircraft and
    /// every command chained behind the crossing.
    /// </summary>
    private static CommandResult PrepareOnwardAfterCrossingRelease(
        AircraftState aircraft,
        HoldingShortPhase holdPhase,
        IReadOnlyList<string> clearedRunways,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (ResolvedLayout(aircraft, layout) is not { } groundLayout)
        {
            return NoGroundLayout();
        }

        if ((aircraft.Phases is { } followPhases) && (ArmedFollowBehindHold(followPhases) is { } armedFollow))
        {
            return TryPrepareCrossingIntoArmedFollow(aircraft, holdPhase, armedFollow, clearedRunways, groundLayout, activeRunways);
        }

        if (aircraft.Ground.AssignedTaxiRoute is { IsComplete: false })
        {
            return CommandDispatcher.Ok("");
        }

        if (aircraft.Phases is not { } phases || phases.Phases.Skip(phases.CurrentIndex + 1).Any(static p => p is CrossingRunwayPhase))
        {
            return CommandDispatcher.Ok("");
        }

        if (!IsRunwayHoldShort(groundLayout, holdPhase.HoldShort, out RunwayIdentifier runwayId))
        {
            return CommandDispatcher.Ok("");
        }

        if (FindCrossingFromBar(aircraft, groundLayout, holdPhase, runwayId) is not { } crossing)
        {
            return NoCrossingRoute(aircraft, holdPhase.HoldShort.TargetName, groundLayout, activeRunways);
        }

        // Mark the synthetic crossing route complete up front: CrossingRunwayPhase.HandRouteBack re-asserts
        // this same index when the crossing finishes, and this early write is what the overlay and the
        // IsComplete readers see for the whole crossing.
        crossing.Route.CurrentSegmentIndex = crossing.Route.Segments.Count;
        aircraft.Ground.AssignedTaxiRoute = crossing.Route;
        phases.ReplaceUpcoming([
            new CrossingRunwayPhase(holdPhase.HoldShort.NodeId, crossing.ExitNodeId, runwayId.ToString())
            {
                IsExpedited = holdPhase.HoldShort.IsExpedited,
            },
            new HoldingInPositionPhase(),
        ]);
        return CommandDispatcher.Ok("");
    }

    /// <summary>
    /// A crossing route across <paramref name="runwayId"/> from the held bar to its far-side bar, found on the layout
    /// rather than taken from the taxi route. Null when the layout has no such route.
    /// </summary>
    private static CompletedRouteCrossing? FindCrossingFromBar(
        AircraftState aircraft,
        AirportGroundLayout layout,
        HoldingShortPhase holdPhase,
        RunwayIdentifier runwayId
    ) => FindCompletedRouteCrossing(aircraft, layout, holdPhase.HoldShort.NodeId, runwayId);

    private static CommandResult NoCrossingRoute(
        AircraftState aircraft,
        string? targetName,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    ) => new(false, $"No crossing route found for {RunwayNamed(aircraft, targetName, layout, activeRunways) ?? targetName ?? "runway"}");

    /// <summary>
    /// The end terminal text names the runway <paramref name="targetName"/> by when the room lists an end of it as active
    /// (<see cref="RunwayCrossingEnd.ActiveEndOf"/>); null when it does not, so the caller keeps its own text.
    /// </summary>
    private static string? RunwayNamed(AircraftState aircraft, string? targetName, AirportGroundLayout? layout, ActiveRunways activeRunways) =>
        RunwayCrossingEnd.ActiveEndOf(aircraft, targetName, layout, activeRunways);

    /// <summary>The refusal of a CROSS of the destination runway mid-route, naming the runway by its active end when it has one.</summary>
    private static CommandResult CannotCrossDestinationRunway(
        AircraftState aircraft,
        string? targetName,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        string runway = RunwayNamed(aircraft, targetName, layout, activeRunways) ?? RunwayIdentifier.ToDisplayDesignator(targetName ?? "");
        return new CommandResult(false, $"Cannot cross destination runway {runway}; use LUAW or CTO");
    }

    /// <summary>The layout a crossing is planned on: the aircraft's own, else the one the dispatch context carries. Never written back.</summary>
    private static AirportGroundLayout? ResolvedLayout(AircraftState aircraft, AirportGroundLayout? layout) => aircraft.Ground.Layout ?? layout;

    /// <summary>The refusal of a crossing clearance with no layout to plan it on, the aircraft's and the dispatch context's both absent.</summary>
    private static CommandResult NoGroundLayout() => new(false, "No ground layout available");

    /// <summary>
    /// The follow queued immediately behind the current hold, if any: the one a FOLLOWG armed at the bar
    /// (<see cref="ArmFollowBehindRunwayHold"/>), or the resume follow <c>FollowingPhase.CheckRunwayHoldShort</c>
    /// leaves when a follower stops at a bar. Either way the aircraft is to keep following once it is across.
    /// </summary>
    private static FollowingPhase? ArmedFollowBehindHold(PhaseList phases)
    {
        int next = phases.CurrentIndex + 1;
        return next < phases.Phases.Count ? phases.Phases[next] as FollowingPhase : null;
    }

    /// <summary>
    /// CROSS releasing a hold with a follow armed behind it: put the crossing in front of the follow, so the
    /// aircraft tracks the painted line across and clear of the runway before it starts following — a follow
    /// started at the bar would stop at that same bar again, since <see cref="FollowingPhase"/> holds short of
    /// any runway bar immediately ahead of it. The crossing comes from the taxi route when the route resumes
    /// from this bar (<see cref="TaxiingPhase.BuildCrossingFromRouteBar"/>); otherwise — a completed route, no
    /// route, or a follower stopped at a bar its route's cursor has moved past — a crossing path is found across
    /// the runway from the bar and handed to the crossing (<see cref="CrossingRunwayPhase.OverOwnPath"/>).
    ///
    /// <para>The taxi route is never replaced here. <see cref="FollowingPhase"/> reads its destination hold-short
    /// to file the follower's departure bar as <see cref="HoldShortReason.DestinationRunway"/>, and
    /// <see cref="RunwayDepartureQueue"/> reads it to queue the aircraft; a synthetic crossing route in its place
    /// would file the departure bar as a crossing, which RES would then release onto the departure runway.</para>
    ///
    /// <para>The follow that starts once across records <paramref name="clearedRunways"/>, so a clearance naming
    /// several runways (<c>CROSS 1L 1R</c>) takes the follower across all of them. A bar that protects no runway
    /// needs no crossing and leaves the follow to start from the bar.</para>
    /// </summary>
    private static CommandResult TryPrepareCrossingIntoArmedFollow(
        AircraftState aircraft,
        HoldingShortPhase holdPhase,
        FollowingPhase armedFollow,
        IReadOnlyList<string> clearedRunways,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        if ((aircraft.Phases is not { } phases) || !IsRunwayHoldShort(layout, holdPhase.HoldShort, out RunwayIdentifier runwayId))
        {
            return CommandDispatcher.Ok("");
        }

        CrossingRunwayPhase? crossing =
            (aircraft.Ground.AssignedTaxiRoute is { IsComplete: false } route)
                ? TaxiingPhase.BuildCrossingFromRouteBar(route, holdPhase.HoldShort, layout)
                : null;
        if (crossing is null)
        {
            if (FindCrossingFromBar(aircraft, layout, holdPhase, runwayId) is not { } found)
            {
                return NoCrossingRoute(aircraft, holdPhase.HoldShort.TargetName, layout, activeRunways);
            }

            crossing = CrossingRunwayPhase.OverOwnPath(
                holdPhase.HoldShort.NodeId,
                found.ExitNodeId,
                runwayId.ToString(),
                found.Route,
                holdPhase.HoldShort.IsExpedited
            );
        }

        phases.ReplaceUpcoming([crossing, FollowBehindCrossing(armedFollow, holdPhase.HoldShort.NodeId, runwayId, clearedRunways)]);
        return CommandDispatcher.Ok("");
    }

    /// <summary>
    /// The follow a crossing of <paramref name="crossedRunway"/> from the bar <paramref name="barNodeId"/> hands over to, in place
    /// of <paramref name="armedFollow"/>: it keeps the armed follow's unused pre-clearances (<see cref="FollowingPhase.PreClearedRunways"/>)
    /// and adds the runways of <paramref name="clearedRunways"/>, so it crosses all of them without stopping. The crossed runway
    /// starts as been on (<see cref="FollowingPhase.BeenOnClearedRunways"/>): the crossing drove it, so its clearance is spent once
    /// the follower is clear of its pavement, and a later bar of it stops the follower again.
    /// </summary>
    private static FollowingPhase FollowBehindCrossing(
        FollowingPhase armedFollow,
        int barNodeId,
        RunwayIdentifier crossedRunway,
        IReadOnlyList<string> clearedRunways
    )
    {
        // Cleared across at the lead's departure bar itself, the follower crosses there rather than departs: the latch goes.
        bool crossingAtLeadBar = armedFollow.LeadDeparture?.NodeId == barNodeId;
        var follow = new FollowingPhase(armedFollow.TargetCallsign)
        {
            LeadDeparture = crossingAtLeadBar ? null : armedFollow.LeadDeparture,
            LeadSeenDeparting = !crossingAtLeadBar && armedFollow.LeadSeenDeparting,
            CrossingClearedRunways = armedFollow.PreClearedRunways,
            BeenOnClearedRunways = [crossedRunway],
            ControllerHoldShorts = armedFollow.ControllerHoldShorts,
        };

        follow.ClearToCross(crossedRunway);

        // A CROSS list may name taxiways too (CROSS 1L B); only the runways bind the follow's hold-short check.
        foreach (string runway in clearedRunways.Where(IsRunwayName))
        {
            follow.ClearToCross(RunwayIdentifier.Parse(runway));
        }

        return follow;
    }

    /// <summary>Whether a CROSS target names a runway (a leading digit) rather than a taxiway.</summary>
    private static bool IsRunwayName(string target) => (target.Length > 0) && char.IsAsciiDigit(target[0]);

    /// <summary>
    /// What a crossing clearance to a <c>FOLLOWG</c> follower is judged against: <paramref name="Follow"/>, the follow it keeps —
    /// its current one, or the one armed behind its hold — and <paramref name="Path"/>, the route it is on (<see cref="FollowerPath"/>),
    /// from the held bar on when it holds. <paramref name="Held"/> is the crossing of the held runway along that path; null while
    /// it follows.
    /// </summary>
    private sealed record FollowerRoute(FollowingPhase Follow, IReadOnlyList<DirectionalEdge> Path, HeldCrossing? Held);

    /// <summary>
    /// The crossing of a follower held by <paramref name="Hold"/> across <paramref name="Runway"/>: <paramref name="Route"/>, the
    /// stretch of its route from the held bar to the first far bar of the runway, <paramref name="ExitNodeId"/>.
    /// </summary>
    private sealed record HeldCrossing(HoldingShortPhase Hold, RunwayIdentifier Runway, TaxiRoute Route, int ExitNodeId);

    /// <summary>
    /// The route a <c>FOLLOWG</c> follower is on, for a crossing clearance: following, <see cref="FollowingRoute"/>; held at a
    /// runway bar with its follow armed behind it, <see cref="HeldRoute"/>. Null when the clearance keeps the crossing it gets
    /// without a route: no layout, or not a follower in either state.
    /// </summary>
    private static FollowerRoute? FollowerRouteOf(AircraftState aircraft, AirportGroundLayout? layout, Func<string, AircraftState?>? findAircraft)
    {
        if ((layout is null) || (aircraft.Phases is not { } phases))
        {
            return null;
        }

        return phases.CurrentPhase is FollowingPhase follow
            ? FollowingRoute(aircraft, layout, follow, findAircraft)
            : HeldRoute(aircraft, layout, phases, findAircraft);
    }

    /// <summary>
    /// The route of a follower following on <paramref name="follow"/>: the rest of its follow route and its lead's path. Null with
    /// no follow route and no lead path to read.
    /// </summary>
    private static FollowerRoute? FollowingRoute(
        AircraftState aircraft,
        AirportGroundLayout layout,
        FollowingPhase follow,
        Func<string, AircraftState?>? findAircraft
    )
    {
        int routeFrom = follow.FollowRoute?.CurrentSegmentIndex ?? 0;
        List<DirectionalEdge>? path = FollowerPath(
            layout,
            aircraft,
            new FollowSource(follow.FollowRoute, routeFrom, follow.TargetCallsign),
            findAircraft
        );
        return path is null ? null : new FollowerRoute(follow, path, null);
    }

    /// <summary>
    /// The route of a follower held with its follow armed behind the hold, from the held point on — the follow route of the follow
    /// that took the hold (<see cref="TakerRoute"/>), then its lead's path. At a runway bar it carries the crossing along it
    /// (<see cref="HeldAtRunwayBar"/>); at a controller taxiway point (<see cref="HeldShortTaxiway"/>) none, so a crossing clearance
    /// there pre-clears the armed follow. Null for any other hold, with no follow armed behind it, with no route to read, or at a
    /// runway bar the route does not leave across its runway.
    /// </summary>
    private static FollowerRoute? HeldRoute(
        AircraftState aircraft,
        AirportGroundLayout layout,
        PhaseList phases,
        Func<string, AircraftState?>? findAircraft
    )
    {
        if ((phases.CurrentPhase is not HoldingShortPhase hold) || (ArmedFollowBehindHold(phases) is not { } armed))
        {
            return null;
        }

        var source = new FollowSource(TakerRoute(phases, armed), 0, armed.TargetCallsign);
        if (FollowerPath(layout, aircraft, source, findAircraft) is not { } full)
        {
            return null;
        }

        if (IsRunwayHoldShort(layout, hold.HoldShort, out RunwayIdentifier runway))
        {
            return HeldAtRunwayBar(layout, full, hold, armed, runway);
        }

        return HeldShortTaxiway(aircraft) is null ? null : new FollowerRoute(armed, PathFrom(full, hold.HoldShort.NodeId), null);
    }

    /// <summary>
    /// <see cref="HeldRoute"/> at a runway bar: the route <paramref name="full"/> from the bar on and the crossing of
    /// <paramref name="runway"/> along it; null when the route does not leave the bar across it.
    /// </summary>
    private static FollowerRoute? HeldAtRunwayBar(
        AirportGroundLayout layout,
        List<DirectionalEdge> full,
        HoldingShortPhase hold,
        FollowingPhase armed,
        RunwayIdentifier runway
    )
    {
        int barNodeId = hold.HoldShort.NodeId;
        if (CrossingAlong(layout, full, barNodeId, runway) is not { } crossing)
        {
            return null;
        }

        int from = full.FindIndex(edge => edge.FromNodeId == barNodeId);
        return new FollowerRoute(armed, full[from..], new HeldCrossing(hold, runway, crossing, crossing.Segments[^1].ToNodeId));
    }

    /// <summary><paramref name="path"/> from its first edge leaving node <paramref name="nodeId"/> on; the whole path when none does.</summary>
    private static List<DirectionalEdge> PathFrom(List<DirectionalEdge> path, int nodeId)
    {
        int from = path.FindIndex(edge => edge.FromNodeId == nodeId);
        return from < 0 ? path : path[from..];
    }

    /// <summary>
    /// The follow route of the follow that took the current hold — the phase before it — when it followed the lead
    /// <paramref name="armed"/> follows; null otherwise.
    /// </summary>
    private static TaxiRoute? TakerRoute(PhaseList phases, FollowingPhase armed) =>
        (phases.CurrentIndex > 0)
        && (phases.Phases[phases.CurrentIndex - 1] is FollowingPhase taker)
        && string.Equals(taker.TargetCallsign, armed.TargetCallsign, StringComparison.OrdinalIgnoreCase)
            ? taker.FollowRoute
            : null;

    /// <summary>
    /// Where a follower's route is read from: <paramref name="Route"/>, its follow route (null with none), from segment
    /// <paramref name="From"/> on, and the lead it follows, <paramref name="Lead"/>.
    /// </summary>
    private readonly record struct FollowSource(TaxiRoute? Route, int From, string Lead);

    /// <summary>
    /// The route a follower is on: its follow route from <see cref="FollowSource.From"/> on, then its lead's path
    /// (<see cref="FollowRoutePlanner.LeadPathOf"/>) past the follow route's end; with no follow route, the lead's path alone. A
    /// lead path that does not reach the follow route's end adds nothing. Null with no follow route and no lead path to read: no
    /// lookup, the lead gone, pushing back, parked or off every taxiway.
    /// </summary>
    private static List<DirectionalEdge>? FollowerPath(
        AirportGroundLayout layout,
        AircraftState follower,
        FollowSource source,
        Func<string, AircraftState?>? findAircraft
    )
    {
        AircraftState? lead = findAircraft?.Invoke(source.Lead);
        IReadOnlyList<DirectionalEdge>? leadPath = lead is null ? null : FollowRoutePlanner.LeadPathOf(layout, lead, follower);
        if (source.Route is not { Segments.Count: > 0 } route)
        {
            return leadPath is null ? null : [.. leadPath];
        }

        List<DirectionalEdge> path = [.. route.Segments.Skip(source.From).Select(static s => s.Edge)];
        int end = route.Segments[^1].ToNodeId;
        if ((leadPath is not null) && (FindLastIndex(leadPath, edge => edge.ToNodeId == end) is var reachesEnd and >= 0))
        {
            path.AddRange(leadPath.Skip(reachesEnd + 1));
        }

        return path;
    }

    private static int FindLastIndex(IReadOnlyList<DirectionalEdge> edges, Func<DirectionalEdge, bool> match)
    {
        for (int i = edges.Count - 1; i >= 0; i--)
        {
            if (match(edges[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// The crossing route along <paramref name="path"/> from the bar <paramref name="barNodeId"/> across <paramref name="runway"/>
    /// to its first far bar (<see cref="FollowRoutePlanner.StretchAcrossFromBar"/>), the exit bar its only hold short, cleared.
    /// Null when the path does not leave the bar, reaches no other bar of the runway, or does not cross it on the way.
    /// </summary>
    private static TaxiRoute? CrossingAlong(AirportGroundLayout layout, IReadOnlyList<DirectionalEdge> path, int barNodeId, RunwayIdentifier runway)
    {
        if (FollowRoutePlanner.StretchAcrossFromBar(path, barNodeId, runway) is not { } stretch)
        {
            return null;
        }

        var exit = new HoldShortPoint
        {
            NodeId = stretch[^1].ToNodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = runway.ToString(),
            IsCleared = true,
        };
        var crossing = new TaxiRoute
        {
            Segments = [.. stretch.Select(static edge => new TaxiRouteSegment { Edge = edge, TaxiwayName = edge.Edge.TaxiwayName ?? "" })],
            HoldShortPoints = [exit],
        };
        return RouteTraversesRunway(layout, crossing, runway) ? crossing : null;
    }

    /// <summary>
    /// CROSS to a <c>FOLLOWG</c> follower with a route (<see cref="FollowerRouteOf"/>). A runway named that is not on the route —
    /// other than the one it holds short of — refuses the whole clearance, nothing applied. Naming the held runway releases the
    /// hold across it along the route (<see cref="ReleaseAlongFollowerRoute"/>); every other runway named is pre-cleared on the
    /// follow (<see cref="FollowingPhase.ClearToCross"/>), never on the assigned route <c>FOLLOWG</c> leaves stale.
    /// </summary>
    private static CommandResult TryCrossOnFollowerRoute(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        FollowerRoute followerRoute,
        ActiveRunways activeRunways
    )
    {
        if (FirstRunwayOffRoute(cross.RunwayIds, followerRoute) is { } offRoute)
        {
            return RunwayNotOnRoute(aircraft, offRoute, followerRoute.Follow);
        }

        if (FollowerRunwayHoldShortRefusal(aircraft, layout, cross.HoldShorts) is { } refused)
        {
            return refused;
        }

        string message = FollowerCrossEcho(cross);
        if ((followerRoute.Held is not { } held) || !cross.RunwayIds.Any(r => HoldShortAnnotator.TargetMatches(held.Hold.HoldShort.TargetName, r)))
        {
            foreach (string runway in cross.RunwayIds)
            {
                followerRoute.Follow.ClearToCross(RunwayIdentifier.Parse(runway));
            }

            IReadOnlyList<string> unable = ApplyFollowerHoldShortsAnswering(aircraft, layout, cross.HoldShorts, activeRunways);
            return CommandDispatcher.Ok(WithUnableAnswers(message, unable));
        }

        if ((held.Hold.HoldShort.Reason == HoldShortReason.DestinationRunway) && !HasArrivedAtHoldShort(aircraft))
        {
            return CannotCrossDestinationRunway(aircraft, held.Hold.HoldShort.TargetName, ResolvedLayout(aircraft, layout), activeRunways);
        }

        TaxiRoute? queued = aircraft.Ground.AssignedTaxiRoute;
        ReleaseAlongFollowerRoute(aircraft, held, followerRoute.Follow, cross.RunwayIds);
        ApplyFollowerHoldShorts(aircraft, layout, cross.HoldShorts, activeRunways);
        return CommandDispatcher.Ok(message) with
        {
            PilotReadback = CrossContinuationReadback(aircraft, queued, held.Hold.HoldShort, CrossClearance(cross, activeRunways), layout),
        };
    }

    /// <summary>A follower's CROSS echo: "Cross runway 28L" for one runway alone, else the command's own description.</summary>
    private static string FollowerCrossEcho(CrossRunwayCommand cross) =>
        (cross.RunwayIds.Count == 1) && (cross.HoldShorts.Count == 0) ? CrossEcho(cross.RunwayIds[0]) : CommandDescriber.DescribeNatural(cross);

    /// <summary>The first of <paramref name="runways"/> not on the follower's route, the held runway excepted; null when all are.</summary>
    private static string? FirstRunwayOffRoute(IReadOnlyList<string> runways, FollowerRoute followerRoute) =>
        runways.FirstOrDefault(r =>
            !((followerRoute.Held is { } held) && HoldShortAnnotator.TargetMatches(held.Hold.HoldShort.TargetName, r))
            && !FollowRoutePlanner.PathCrossesRunway(followerRoute.Path, RunwayIdentifier.Parse(r))
        );

    /// <summary>
    /// The route a crossing clearance naming <paramref name="runways"/> to a <c>FOLLOWG</c> follower is judged on
    /// (<see cref="FollowerRouteOf"/>): the one gate CROSS and RES share, whatever hold shorts they carry. Null when any is not a
    /// runway (a taxiway named), or the follower has no route.
    /// </summary>
    private static FollowerRoute? FollowerRouteFor(
        AircraftState aircraft,
        IReadOnlyList<string> runways,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft
    ) => runways.All(IsRunwayName) ? FollowerRouteOf(aircraft, ResolvedLayout(aircraft, layout), findAircraft) : null;

    /// <summary>
    /// RES naming the held runway to a follower held at a runway bar with a route (<see cref="FollowerRouteFor"/>), judged as a CROSS
    /// naming the same is (<see cref="TryCrossOnFollowerRoute"/>): a runway off the route, or a runway hold short it cannot honour,
    /// refuses it with nothing applied; otherwise the hold is released across along the route and its hold shorts are the follow's
    /// (<see cref="ApplyFollowerHoldShorts"/>).
    /// </summary>
    private static CommandResult ResumeAlongFollowerRoute(
        AircraftState aircraft,
        ResumeCommand resume,
        FollowerRoute followerRoute,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        HeldCrossing held = followerRoute.Held ?? throw new InvalidOperationException($"{aircraft.Callsign} holds at no runway bar on its route");
        if (FirstRunwayOffRoute(resume.CrossRunways, followerRoute) is { } offRoute)
        {
            return RunwayNotOnRoute(aircraft, offRoute, followerRoute.Follow);
        }

        if (FollowerRunwayHoldShortRefusal(aircraft, layout, resume.HoldShorts) is { } refused)
        {
            return refused;
        }

        ReleaseAlongFollowerRoute(aircraft, held, followerRoute.Follow, resume.CrossRunways);
        ApplyFollowerHoldShorts(aircraft, layout, resume.HoldShorts, activeRunways);
        ReleaseHoldPosition(aircraft);
        EndRouteExpedite(aircraft);
        return CommandDispatcher.Ok(CommandDescriber.DescribeNatural(resume));
    }

    /// <summary>
    /// RES at a hold short: the crossings it names and its hold shorts applied on the route (<see cref="TryApplyRouteCrossingsAndHoldShorts"/>).
    /// A follower held at a controller taxiway point with its follow queued (<see cref="TaxiwayPointFollow"/>) has the runways the RES
    /// names judged on that follow's route first, as a CROSS there is (<see cref="TryCrossOnFollowerRoute"/>): one the route does not
    /// cross refuses it with nothing applied (<see cref="RunwayOffTaxiwayPointRoute"/>).
    /// </summary>
    internal static CommandResult TryApplyResumeAtHoldShort(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        ResumeCommand resume,
        Func<string, AircraftState?>? findAircraft,
        ActiveRunways activeRunways
    ) =>
        RunwayOffTaxiwayPointRoute(aircraft, resume.CrossRunways, layout, findAircraft)
        ?? TryApplyRouteCrossingsAndHoldShorts(aircraft, layout, resume.CrossRunways, resume.HoldShorts, activeRunways);

    /// <summary>
    /// The refusal of a crossing clearance naming <paramref name="runways"/> to a follower held at a controller taxiway point with its
    /// follow queued (<see cref="TaxiwayPointFollow"/>) when one is not on the route that follow drives from the point
    /// (<see cref="FollowerRouteFor"/>, <see cref="FirstRunwayOffRoute"/>); null for any other aircraft, with no runway named, or with no
    /// route to judge them on.
    /// </summary>
    private static CommandResult? RunwayOffTaxiwayPointRoute(
        AircraftState aircraft,
        IReadOnlyList<string> runways,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft
    )
    {
        if (
            (runways.Count == 0)
            || (TaxiwayPointFollow(aircraft) is null)
            || (FollowerRouteFor(aircraft, runways, layout, findAircraft) is not { } followerRoute)
        )
        {
            return null;
        }

        return FirstRunwayOffRoute(runways, followerRoute) is { } offRoute ? RunwayNotOnRoute(aircraft, offRoute, followerRoute.Follow) : null;
    }

    /// <summary>
    /// The follow queued behind a <c>FOLLOWG</c> follower's hold at a controller taxiway point (<see cref="HeldShortTaxiway"/>): a
    /// crossing clearance given there is that follow's (<see cref="PreClearOnFollow"/>). Null for any other aircraft.
    /// </summary>
    internal static FollowingPhase? TaxiwayPointFollow(AircraftState aircraft) =>
        (HeldShortTaxiway(aircraft) is not null) && (aircraft.Phases is { } phases) ? ArmedFollowBehindHold(phases) : null;

    /// <summary>Pre-clears each runway of <paramref name="crossRunways"/> on <paramref name="follow"/>; a taxiway named binds nothing.</summary>
    private static CommandResult PreClearOnFollow(FollowingPhase follow, IReadOnlyList<string> crossRunways)
    {
        foreach (string runway in crossRunways.Where(IsRunwayName))
        {
            follow.ClearToCross(RunwayIdentifier.Parse(runway));
        }

        return CommandDispatcher.Ok("");
    }

    /// <summary>The refusal of a crossing clearance naming <paramref name="runway"/>, which is not on the follower's route.</summary>
    private static CommandResult RunwayNotOnRoute(AircraftState aircraft, string runway, FollowingPhase follow) =>
        new(false, $"unable, runway {runway} is not on the route following {follow.TargetCallsign}")
        {
            PilotUnable = PilotResponder.BuildUnableRunwayNotOnRoute(aircraft, runway),
        };

    /// <summary>
    /// Releases the follower's hold across its runway along its own route: the crossing of <paramref name="held"/> goes in front of
    /// a follow that replaces <paramref name="armedFollow"/> and crosses <paramref name="clearedRunways"/> too
    /// (<see cref="FollowBehindCrossing"/>), and the hold's crossing clearance is satisfied.
    /// </summary>
    private static void ReleaseAlongFollowerRoute(
        AircraftState aircraft,
        HeldCrossing held,
        FollowingPhase armedFollow,
        IReadOnlyList<string> clearedRunways
    )
    {
        HoldShortPoint bar = held.Hold.HoldShort;
        var crossing = CrossingRunwayPhase.OverOwnPath(bar.NodeId, held.ExitNodeId, held.Runway.ToString(), held.Route, bar.IsExpedited);
        aircraft.Phases!.ReplaceUpcoming([crossing, FollowBehindCrossing(armedFollow, bar.NodeId, held.Runway, clearedRunways)]);
        held.Hold.SatisfyClearance(ClearanceType.RunwayCrossing);
        Log.FollowCrossingFromBarToAlong(aircraft.Callsign, held.Runway, bar.NodeId, held.ExitNodeId);
    }

    private static bool IsRunwayHoldShort(AirportGroundLayout layout, HoldShortPoint holdShort, out RunwayIdentifier runwayId)
    {
        runwayId = default;
        if (
            !layout.Nodes.TryGetValue(holdShort.NodeId, out GroundNode? node)
            || node.Type != GroundNodeType.RunwayHoldShort
            || node.RunwayId is not { } nodeRunwayId
        )
        {
            return false;
        }

        runwayId = nodeRunwayId;
        return true;
    }

    private static CompletedRouteCrossing? FindCompletedRouteCrossing(
        AircraftState aircraft,
        AirportGroundLayout layout,
        int holdShortNodeId,
        RunwayIdentifier runwayId
    )
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wakeClass = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        CompletedRouteCrossing? best = null;
        double bestDistance = double.MaxValue;

        foreach (GroundNode candidate in layout.Nodes.Values)
        {
            if (
                candidate.Id == holdShortNodeId
                || candidate.Type != GroundNodeType.RunwayHoldShort
                || candidate.RunwayId is not { } candidateRunway
                || !candidateRunway.Equals(runwayId)
            )
            {
                continue;
            }

            TaxiRoute? route = TaxiPathfinder.FindRoute(layout, holdShortNodeId, candidate.Id, category, wakeClass);
            if (route is null || !RouteTraversesRunway(layout, route, runwayId))
            {
                continue;
            }

            if (route.TotalDistanceNm >= bestDistance)
            {
                continue;
            }

            if (route.GetHoldShortAt(candidate.Id) is { } exitHoldShort)
            {
                exitHoldShort.IsCleared = true;
            }

            best = new CompletedRouteCrossing(route, candidate.Id);
            bestDistance = route.TotalDistanceNm;
        }

        return best;
    }

    private static bool RouteTraversesRunway(AirportGroundLayout layout, TaxiRoute route, RunwayIdentifier runwayId)
    {
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            if (segment.Edge.Edge.MatchesRunway(runwayId.End1) || segment.Edge.Edge.MatchesRunway(runwayId.End2))
            {
                return true;
            }

            // A crossing that runs straight through the runway centerline intersection (e.g. a
            // through-taxiway like B at OAK) uses plain taxiway edges, not runway-tagged ones — so
            // detect it by the on-centerline node the route passes through.
            if (NodeIsOnRunwayCenterline(layout, segment.ToNodeId, runwayId))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NodeIsOnRunwayCenterline(AirportGroundLayout layout, int nodeId, RunwayIdentifier runwayId)
    {
        if (!layout.Nodes.TryGetValue(nodeId, out GroundNode? node))
        {
            return false;
        }

        foreach (IGroundEdge edge in node.Edges)
        {
            if (edge.IsRunwayCenterline && (edge.MatchesRunway(runwayId.End1) || edge.MatchesRunway(runwayId.End2)))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record CompletedRouteCrossing(TaxiRoute Route, int ExitNodeId);

    /// <summary>
    /// CROSS issued for the runway the aircraft is taxiing TO — its route's
    /// <see cref="HoldShortReason.DestinationRunway"/> hold-short — before it has arrived.
    /// Extends the still-in-progress route across the runway to the far-side hold-short and
    /// converts the destination hold-short into a pre-cleared <see cref="HoldShortReason.RunwayCrossing"/>,
    /// so <see cref="TaxiingPhase"/> taxis across on arrival instead of stopping for departure.
    /// The echo names the runway as it was cleared: the end the controller typed (<paramref name="typedRunway"/>), the active end
    /// for a bare CROSS, or the bar's combined id when no end of the runway is active.
    /// </summary>
    private static CommandResult TryExtendRouteAcrossDestinationRunway(
        AircraftState aircraft,
        HoldShortPoint terminalHoldShort,
        string? typedRunway,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        TaxiRoute? route = aircraft.ActiveOrStoredTaxiRoute;
        if (route is null)
        {
            return new CommandResult(false, "No taxi route assigned");
        }

        if (ResolvedLayout(aircraft, layout) is not { } groundLayout)
        {
            return NoGroundLayout();
        }

        if (!IsRunwayHoldShort(groundLayout, terminalHoldShort, out RunwayIdentifier runwayId))
        {
            return CannotCrossDestinationRunway(aircraft, terminalHoldShort.TargetName, groundLayout, activeRunways);
        }

        CompletedRouteCrossing? crossing = FindCompletedRouteCrossing(aircraft, groundLayout, terminalHoldShort.NodeId, runwayId);
        if (crossing is null)
        {
            return NoCrossingRoute(aircraft, terminalHoldShort.TargetName, groundLayout, activeRunways);
        }

        // Append the crossing (terminal hold-short → far-side hold-short) onto the live route
        // so TaxiingPhase finds a forward same-runway exit when it reaches the hold-short.
        route.Segments.AddRange(crossing.Route.Segments);
        foreach (HoldShortPoint hs in crossing.Route.HoldShortPoints)
        {
            if (hs.NodeId != terminalHoldShort.NodeId && route.GetHoldShortAt(hs.NodeId) is null)
            {
                route.HoldShortPoints.Add(hs);
            }
        }

        // Undesignate: the destination runway becomes a pre-cleared crossing.
        terminalHoldShort.Reason = HoldShortReason.RunwayCrossing;
        terminalHoldShort.IsCleared = true;

        string? activeEnd = RunwayNamed(aircraft, terminalHoldShort.TargetName, groundLayout, activeRunways);
        string? echoed = (activeEnd is null) ? terminalHoldShort.TargetName : (typedRunway ?? activeEnd);
        return CommandDispatcher.Ok($"Cross runway {echoed}");
    }

    /// <summary>
    /// Bare <c>CROSS</c> (no runway argument). Clears exactly one — the next
    /// uncleared hold-short — either the current <see cref="HoldingShortPhase"/>
    /// or the next one on the taxi route (<see cref="TryPreClearNextHoldShort"/>).
    /// </summary>
    private static CommandResult TryCrossNextHoldShort(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (aircraft.Phases?.CurrentPhase is HoldingShortPhase holdPhase)
        {
            if (holdPhase.HoldShort.Reason == HoldShortReason.DestinationRunway && !HasArrivedAtHoldShort(aircraft))
            {
                return CannotCrossDestinationRunway(aircraft, holdPhase.HoldShort.TargetName, ResolvedLayout(aircraft, layout), activeRunways);
            }

            TaxiRoute? queued = aircraft.Ground.AssignedTaxiRoute;
            CommandResult continuation = PrepareOnwardAfterCrossingRelease(
                aircraft,
                holdPhase,
                [holdPhase.HoldShort.TargetName ?? ""],
                layout,
                activeRunways
            );
            if (!continuation.Success)
            {
                return continuation;
            }

            holdPhase.SatisfyClearance(ClearanceType.RunwayCrossing);
            return CommandDispatcher.Ok(
                DescribeHoldShortRelease(aircraft, holdPhase.HoldShort.TargetName, ResolvedLayout(aircraft, layout), activeRunways)
            ) with
            {
                PilotReadback = CrossContinuationReadback(aircraft, queued, holdPhase.HoldShort, CrossClearance(cross, activeRunways), layout),
            };
        }

        TaxiRoute? route = aircraft.ActiveOrStoredTaxiRoute;
        if ((aircraft.Phases?.TaxiRoute is null) && (TryBareCrossWithoutRoute(aircraft, cross, layout, activeRunways) is { } routeless))
        {
            return routeless;
        }

        if (route is null)
        {
            return new CommandResult(false, "No taxi route assigned");
        }

        return TryPreClearNextHoldShort(aircraft, cross, route, layout, activeRunways);
    }

    /// <summary>
    /// Bare <c>CROSS</c> while rolling: clears the next uncleared hold-short on <paramref name="route"/>, the bar the current
    /// segment leaves from included (<see cref="HeldBarAtCurrentSegmentStart"/>), with the far bar of the runway it crosses
    /// (<see cref="ClearFarBarOf"/>). Rejects when that hold-short is the destination runway (use CTO/LUAW) and when there is no
    /// remaining uncleared hold-short.
    /// </summary>
    private static CommandResult TryPreClearNextHoldShort(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        TaxiRoute route,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        // Route order, not HoldShortPoints list order: a hold short added while taxiing is appended to the list, so a
        // list-order pick can name a bar the aircraft reaches later than the one it added.
        HoldShortPoint? next = HeldBarAtCurrentSegmentStart(route) ?? route.NextUnclearedHoldShortAhead();
        if (next is null)
        {
            return new CommandResult(false, "No upcoming hold-short to cross");
        }

        if (next.Reason == HoldShortReason.DestinationRunway)
        {
            return TryExtendRouteAcrossDestinationRunway(aircraft, next, null, layout, activeRunways);
        }

        next.IsCleared = true;
        ClearFarBarOf(route, next, ResolvedLayout(aircraft, layout));
        return CommandDispatcher.Ok(DescribeHoldShortRelease(aircraft, next.TargetName, ResolvedLayout(aircraft, layout), activeRunways)) with
        {
            PilotReadback = CrossContinuationReadback(
                aircraft,
                aircraft.Ground.AssignedTaxiRoute,
                next,
                CrossClearance(cross, activeRunways),
                layout
            ),
        };
    }

    /// <summary>
    /// The uncleared hold short at the node the current segment of <paramref name="route"/> leaves from: the bar a route starts
    /// on, still ahead of the aircraft's nose. Null when there is none, and for a destination runway's bar.
    /// </summary>
    private static HoldShortPoint? HeldBarAtCurrentSegmentStart(TaxiRoute route) =>
        route.HoldShortPoints.Find(hs => !hs.IsCleared && (hs.Reason != HoldShortReason.DestinationRunway) && IsAtCurrentSegmentStart(route, hs));

    /// <summary>
    /// Clears the next hold short past <paramref name="crossed"/>, a bar just cleared, when it is the bar <paramref name="route"/>
    /// leaves the same runway by, the controller's own hold short of that runway included: one crossing, so the aircraft never
    /// stops on the runway at its far bar.
    /// </summary>
    private static void ClearFarBarOf(TaxiRoute route, HoldShortPoint crossed, AirportGroundLayout? layout)
    {
        if (
            (layout is not null)
            && (route.NextUnclearedHoldShortAhead() is { Reason: HoldShortReason.RunwayCrossing or HoldShortReason.ExplicitHoldShort } far)
            && (far.TargetName == crossed.TargetName)
            && HoldShortAnnotator.IsBarLeavingRunway(layout, route.Segments[route.SegmentIndexAhead(far.NodeId)])
        )
        {
            far.IsCleared = true;
        }
    }

    /// <summary>
    /// Echo for a bare <c>CROSS</c> release. "Cross" is runway vocabulary (7110.65 §3-7-2.a.3); releasing a
    /// spot hold-short is 7110.65 P/CG CONTINUE ("continue taxi"); release per 3-7-2.a, so the echo names the spot that way instead.
    /// A runway with an active end is named by it (no end was typed); otherwise the bar's target as it stands.
    /// </summary>
    private static string DescribeHoldShortRelease(
        AircraftState aircraft,
        string? targetName,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    ) =>
        targetName switch
        {
            null => "Cross next hold-short",
            var spot when HoldShortTarget.IsSpotTargetName(spot) => DescribeTaxiwayHoldShortRelease(spot),
            var target => CrossEcho(RunwayNamed(aircraft, target, layout, activeRunways) ?? target),
        };

    /// <summary>The controller-facing echo of a crossing, naming a runway as the pilot reads it back: "Cross runway 28R".</summary>
    private static string CrossEcho(string target) => IsRunwayName(target) ? $"Cross runway {target}" : $"Cross {target}";

    /// <summary>Echo for releasing a taxiway or spot hold short ahead: "Continue taxi (past B)", "Continue taxi (past spot 17)".</summary>
    private static string DescribeTaxiwayHoldShortRelease(string? targetName) =>
        targetName is null ? "Continue taxi" : $"Continue taxi (past {HoldShortTarget.Describe(targetName)})";

    internal static CommandResult TryHoldShort(
        AircraftState aircraft,
        HoldShortCommand hs,
        AirportGroundLayout? groundLayout,
        ActiveRunways activeRunways
    )
    {
        if (!aircraft.IsOnGround)
        {
            return new CommandResult(false, "Hold short requires aircraft on the ground");
        }

        if (TryHoldShortOnAFollow(aircraft, hs.Target, groundLayout, activeRunways) is { } onAFollow)
        {
            return onAFollow;
        }

        if (TryHoldShortWithExit(aircraft, hs.Target, groundLayout) is { } withExit)
        {
            return withExit;
        }

        TaxiRoute? route = aircraft.ActiveOrStoredTaxiRoute;
        if (route is null)
        {
            return HoldShortWithoutRoute(aircraft, hs.Target) ?? new CommandResult(false, "No taxi route assigned");
        }

        if (groundLayout is null)
        {
            return new CommandResult(false, "No ground layout available");
        }

        ExplicitHoldShortPlan plan = HoldShortAnnotator.PlanExplicitHoldShort(groundLayout, route, hs.Target);
        if (DescribeHoldShortFailure(plan.Outcome, hs.Target) is { } failure)
        {
            return failure;
        }

        HoldShortAnnotator.ApplyExplicitHoldShort(route, plan, hs.Target);
        RecomputeHoldShortPositions(aircraft, groundLayout, route, activeRunways);

        EndRouteExpedite(aircraft);

        bool unable = MarkUnmakeableHoldShort(aircraft, groundLayout, route, plan);
        NotifyTaxiHoldShortsChanged(aircraft);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.HSHoldShortOfUnable(aircraft.Callsign, hs.Target.ToCanonical(), plan.Outcome, unable);
        }

        return HoldShortReadback(hs.Target, unable);
    }

    /// <summary>The answer to an accepted <c>HS</c>: "Hold short of T", or the unable answer when the aircraft cannot brake for it.</summary>
    private static CommandResult HoldShortReadback(HoldShortTarget target, bool unable) =>
        CommandDispatcher.Ok(
            unable ? UnableToHoldShortMessage(target) : $"Hold short of {PhraseologyVerbalizer.RenderHoldShortTarget(target, spoken: false)}"
        );

    /// <summary>Whether an <c>HS</c> target names a runway rather than a taxiway or a spot.</summary>
    private static bool IsRunwayTarget(HoldShortTarget target) => !target.IsSpot && IsRunwayName(target.Target);

    /// <summary>Whether an <c>HS</c> found its target on one route, and whether the bar armed there is one the aircraft cannot brake for.</summary>
    private readonly record struct HoldShortArming(bool OnRoute, bool Unable);

    /// <summary>
    /// Arms <paramref name="target"/> on <paramref name="route"/> for a FOLLOWG follower: not on it (or none) when the route does not
    /// reach it or the aircraft is past it. A runway the follow route reaches is found there but armed nowhere on it — the follow
    /// stops at every runway bar its clearance does not cover. A bar armed on the route the aircraft drives
    /// (<see cref="FollowingPhase.DrivenRouteOf"/>) is judged for whether it can still brake for it (<see cref="MarkUnmakeable"/>).
    /// </summary>
    private static HoldShortArming ArmOnRoute(
        AircraftState aircraft,
        TaxiRoute? route,
        HoldShortTarget target,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        if (route is null)
        {
            return default;
        }

        ExplicitHoldShortPlan plan = HoldShortAnnotator.PlanExplicitHoldShort(layout, route, target);
        if (plan.Outcome is ExplicitHoldShortOutcome.NotOnRoute or ExplicitHoldShortOutcome.AlreadyEntered)
        {
            return default;
        }

        if (IsRunwayTarget(target) && !ReferenceEquals(route, aircraft.ActiveOrStoredTaxiRoute))
        {
            return new HoldShortArming(true, IsRunwayBarUnmakeable(aircraft, layout, route, plan));
        }

        HoldShortAnnotator.ApplyExplicitHoldShort(route, plan, target);
        RecomputeHoldShortPositions(aircraft, layout, route, activeRunways);
        bool driven = ReferenceEquals(route, FollowingPhase.DrivenRouteOf(aircraft));
        return new HoldShortArming(true, driven && MarkUnmakeableHoldShort(aircraft, layout, route, plan));
    }

    /// <summary>
    /// Whether the runway bar <paramref name="plan"/> finds on a follower's follow route <paramref name="route"/> is one it can no
    /// longer brake for at the firm rate (<see cref="TaxiingPhase.UnmakeableByFt"/>), judged at the bar's stop — nose at the bar —
    /// on a copy of the route, so the follow route itself carries no runway point.
    /// </summary>
    private static bool IsRunwayBarUnmakeable(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route, ExplicitHoldShortPlan plan)
    {
        if (plan.Outcome != ExplicitHoldShortOutcome.Add)
        {
            return false;
        }

        var bar = new HoldShortPoint
        {
            NodeId = plan.NodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = plan.TargetName,
        };
        var judged = new TaxiRoute
        {
            Segments = route.Segments,
            HoldShortPoints = [bar],
            CurrentSegmentIndex = route.CurrentSegmentIndex,
        };
        HoldShortAnnotator.ComputeHoldShortPositions(
            layout,
            judged,
            AircraftLength.ResolveFt(aircraft.AircraftType),
            aircraft.Position,
            static runway => runway.ToString()
        );
        return TaxiingPhase.UnmakeableByFt(layout, judged, aircraft, bar, 1.0 / SimulationEngine.PhysicsSubTickRate) is > 0.0;
    }

    /// <summary>
    /// <c>HS</c> to a FOLLOWG follower: a limit on the follow, never a cancel. It is armed on the follow route the follower drives
    /// and on its assigned route wherever each reaches it (<see cref="ArmOnRoute"/>), and refused only when neither does. A taxiway
    /// or spot target is kept by the follow (<see cref="FollowingPhase.AddControllerHoldShort"/>), so every later plan arms it
    /// again and the follower stops there; a runway target only takes the runway out of the follow's crossing clearance
    /// (<see cref="FollowingPhase.RevokeCrossingClearance"/>) — the follow already stops at every runway bar it is not cleared
    /// across. A runway the follower has entered cannot be held short of.
    /// </summary>
    private static CommandResult TryFollowerHoldShort(
        AircraftState aircraft,
        FollowingPhase follow,
        HoldShortTarget target,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    ) => FollowerHoldShortRefusal(aircraft, follow, target, layout) ?? ApplyFollowerPlainHoldShort(aircraft, follow, target, layout, activeRunways);

    /// <summary>
    /// Why a plain HS to a follower is refused, judged with nothing applied (<see cref="TryFollowerHoldShort"/>): a runway it has
    /// entered, or a target neither its follow route nor its assigned route reaches. With no follow route planned yet and no assigned
    /// route nothing is refused: the follow keeps the target for the route it plans, as it keeps one carried in CROSS or RES. Null
    /// when the HS is accepted.
    /// </summary>
    private static CommandResult? FollowerHoldShortRefusal(
        AircraftState aircraft,
        FollowingPhase follow,
        HoldShortTarget target,
        AirportGroundLayout layout
    )
    {
        if (IsRunwayTarget(target) && follow.HasEnteredRunway(aircraft, layout, RunwayIdentifier.Parse(target.Target)))
        {
            return AlreadyEnteredFailure(target);
        }

        TaxiRoute? assigned = aircraft.ActiveOrStoredTaxiRoute;
        bool noRoute = (follow.FollowRoute is null) && (assigned is null);
        return (noRoute || ReachesHoldShort(follow.FollowRoute, target, layout) || ReachesHoldShort(assigned, target, layout))
            ? null
            : NoMatchOnEitherRoute(target);
    }

    /// <summary>
    /// Whether <paramref name="route"/> reaches <paramref name="target"/> ahead of the aircraft, as <see cref="ArmOnRoute"/> finds it,
    /// with nothing armed.
    /// </summary>
    private static bool ReachesHoldShort(TaxiRoute? route, HoldShortTarget target, AirportGroundLayout layout) =>
        (route is not null)
        && (
            HoldShortAnnotator.PlanExplicitHoldShort(layout, route, target).Outcome
            is not (ExplicitHoldShortOutcome.NotOnRoute or ExplicitHoldShortOutcome.AlreadyEntered)
        );

    /// <summary>
    /// A plain HS to a follower <see cref="FollowerHoldShortRefusal"/> accepted, applied: a runway it is cleared across and can no
    /// longer brake for keeps the clearance (<see cref="ContinuesAcross"/>); otherwise the target is armed on the follow route and
    /// the assigned route wherever each reaches it (<see cref="ArmOnRoute"/>) and kept on the follow (<see cref="KeepOnFollow"/>).
    /// The readback, or the unable call.
    /// </summary>
    private static CommandResult ApplyFollowerPlainHoldShort(
        AircraftState aircraft,
        FollowingPhase follow,
        HoldShortTarget target,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        if (IsRunwayTarget(target) && ContinuesAcross(aircraft, follow, target, layout, activeRunways))
        {
            return CommandDispatcher.Ok(ContinuingAcrossMessage(target));
        }

        HoldShortArming driven = ArmOnRoute(aircraft, follow.FollowRoute, target, layout, activeRunways);
        HoldShortArming assigned = ArmOnRoute(aircraft, aircraft.ActiveOrStoredTaxiRoute, target, layout, activeRunways);
        KeepOnFollow(follow, target);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.HSFollowingHoldShortOfFollow(aircraft.Callsign, target.ToCanonical(), driven.OnRoute, assigned.OnRoute, driven.Unable);
        }

        return HoldShortReadback(target, driven.Unable);
    }

    /// <summary>
    /// <c>HS</c> to an aircraft that is following (<see cref="TryFollowerHoldShort"/>), or holding short with a follow armed behind
    /// the hold whose crossing clearance covers the runway named (<see cref="TryHoldShortOnArmedFollow"/>); null for every other
    /// aircraft, which the route path answers.
    /// </summary>
    private static CommandResult? TryHoldShortOnAFollow(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (aircraft.Phases?.CurrentPhase is FollowingPhase follow)
        {
            return layout is null
                ? new CommandResult(false, "No ground layout available")
                : TryFollowerHoldShort(aircraft, follow, target, layout, activeRunways);
        }

        return TryHoldShortOnArmedFollow(aircraft, target, layout, activeRunways);
    }

    /// <summary>
    /// <c>HS</c> to an aircraft holding short or crossing a runway with a follow queued behind (<see cref="QueuedFollow"/>). A runway
    /// the queued follow's crossing clearance covers leaves that clearance (<see cref="HoldShortOfQueuedRunway"/>). A taxiway or spot
    /// target is kept by the queued follow (<see cref="FollowingPhase.AddControllerHoldShort"/>), honoured once it starts, when the
    /// assigned route reaches it — the queued follow has no route yet — and refused as on a follower when it does not. Null for
    /// every other case (no queued follow, no layout, a runway not cleared), which the route path answers.
    /// </summary>
    private static CommandResult? TryHoldShortOnArmedFollow(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if ((QueuedFollow(aircraft) is not { } armed) || (layout is null))
        {
            return null;
        }

        return IsRunwayTarget(target)
            ? HoldShortOfQueuedRunway(aircraft, armed, target, layout, activeRunways)
            : KeepOnArmedFollow(aircraft, armed, target, layout, activeRunways);
    }

    /// <summary>
    /// The follow queued behind the current phase of a follower that is not following now: the one armed right behind its hold
    /// (<see cref="ArmedFollowBehindHold"/>), or the one a runway crossing hands over to (<see cref="FollowOf"/>). Null otherwise.
    /// </summary>
    private static FollowingPhase? QueuedFollow(AircraftState aircraft) =>
        aircraft.Phases switch
        {
            { CurrentPhase: HoldingShortPhase } phases => ArmedFollowBehindHold(phases),
            { CurrentPhase: CrossingRunwayPhase } => FollowOf(aircraft),
            _ => null,
        };

    /// <summary>
    /// A runway <c>HS</c> for the follow <paramref name="queued"/> behind a hold or a crossing: a runway the follower has entered — the
    /// one it is crossing among them — is refused as a RES or CROSS carrying it is (<see cref="FollowerRunwayHoldShortRefusal"/>);
    /// one the queued follow is cleared across leaves that clearance and is armed on the assigned route too where that reaches it.
    /// Null for a runway the queued follow is not cleared across, which the route path answers.
    /// </summary>
    private static CommandResult? HoldShortOfQueuedRunway(
        AircraftState aircraft,
        FollowingPhase queued,
        HoldShortTarget target,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        var runway = RunwayIdentifier.Parse(target.Target);
        if (!queued.CrossingClearedRunways.Any(cleared => cleared.Overlaps(runway)))
        {
            return null;
        }

        if (FollowerRunwayHoldShortRefusal(aircraft, layout, [target]) is { } refused)
        {
            return refused;
        }

        queued.RevokeCrossingClearance(runway);
        ArmOnRoute(aircraft, aircraft.ActiveOrStoredTaxiRoute, target, layout, activeRunways);
        return HoldShortReadback(target, unable: false);
    }

    /// <summary>
    /// A taxiway or spot <c>HS</c> for the follow <paramref name="armed"/> behind a hold: armed on the assigned route and kept by the
    /// follow when the assigned route reaches it, else refused (<see cref="NoMatchOnEitherRoute"/>).
    /// </summary>
    private static CommandResult KeepOnArmedFollow(
        AircraftState aircraft,
        FollowingPhase armed,
        HoldShortTarget target,
        AirportGroundLayout layout,
        ActiveRunways activeRunways
    )
    {
        // Held at that very point already: this hold is that hold short, and one RES releases it; keeping it again would stop the
        // follower there a second time.
        if (IsHeldAtControllerPoint(aircraft, target))
        {
            return HoldShortReadback(target, unable: false);
        }

        // With no assigned route the armed follow, which has none yet either, keeps it for the route it plans.
        if (
            (aircraft.ActiveOrStoredTaxiRoute is not null)
            && !ArmOnRoute(aircraft, aircraft.ActiveOrStoredTaxiRoute, target, layout, activeRunways).OnRoute
        )
        {
            return NoMatchOnEitherRoute(target);
        }

        armed.AddControllerHoldShort(target);
        return HoldShortReadback(target, unable: false);
    }

    /// <summary>
    /// Whether the aircraft holds now at a controller hold short (<see cref="HoldShortReason.ExplicitHoldShort"/>) of
    /// <paramref name="target"/>, matched by name as the follow matches the hold it hands over at (<see cref="HoldShortTarget.MatchKey"/>).
    /// </summary>
    private static bool IsHeldAtControllerPoint(AircraftState aircraft, HoldShortTarget target) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.ExplicitHoldShort } point })
        && string.Equals(point.TargetName, target.MatchKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>The refusal of a follower's <c>HS</c> neither its follow route nor its assigned route reaches; operator text only.</summary>
    private static CommandResult NoMatchOnEitherRoute(HoldShortTarget target) =>
        new(false, $"No match for HS {target.ToCanonical()} in follow route or taxi route");

    /// <summary>
    /// The readback a stationary hold gives an <c>HS</c> it has no route to arm a bar on — Holding In Position, Holding
    /// After Exit and Holding After Pushback read it back and stay put, storing nothing. Null for every other phase, which
    /// keeps the no-route refusal.
    /// </summary>
    private static CommandResult? HoldShortWithoutRoute(AircraftState aircraft, HoldShortTarget target) =>
        StationaryHolds.IsHolding(aircraft.Phases?.CurrentPhase)
            ? CommandDispatcher.Ok($"Hold short of {PhraseologyVerbalizer.RenderHoldShortTarget(target, spoken: false)}")
            : null;

    /// <summary>
    /// <c>HS {runway}</c> during the landing rollout or the runway exit, for any runway the exit path crosses: stored on the exit
    /// preference (<see cref="ExitPreference.HoldShortRunway"/>, which makes the exit hold at that runway's near bar), dropping a
    /// crossing of that runway a <c>CROSS</c> pre-cleared. Null for any other target or phase, and for a runway the exit path does not
    /// cross while a stored taxi route stands, which the route's own hold-short handling then judges; refused with the route
    /// refusal when neither applies.
    /// </summary>
    private static CommandResult? TryHoldShortWithExit(AircraftState aircraft, HoldShortTarget target, AirportGroundLayout? groundLayout)
    {
        if (!IsRunwayTarget(target) || (aircraft.Phases is not { CurrentPhase: LandingPhase or RunwayExitPhase } phases))
        {
            return null;
        }

        if (ExitPathCrossingOf(aircraft, target, groundLayout) is not { } crossedRunwayId)
        {
            return (aircraft.ActiveOrStoredTaxiRoute is null) ? DescribeHoldShortFailure(ExplicitHoldShortOutcome.NotOnRoute, target) : null;
        }

        if ((phases.PreClearedCrossing is { } cleared) && RunwayIdentifier.Parse(crossedRunwayId).Contains(cleared))
        {
            phases.PreClearedCrossing = null;
        }

        AttachExitHoldShort(phases, target.Target);
        return HoldShortReadback(target, unable: false);
    }

    /// <summary>
    /// The runway (both ends) <paramref name="target"/> names among every runway the exit path leads across
    /// (<see cref="AirportGroundLayout.FindRunwayCrossings"/>); null when it names none of them or no exit path is known.
    /// </summary>
    private static string? ExitPathCrossingOf(AircraftState aircraft, HoldShortTarget target, AirportGroundLayout? groundLayout)
    {
        if (
            (ResolvedLayout(aircraft, groundLayout) is not { } layout)
            || (aircraft.Phases?.AssignedRunway is not { } runway)
            || (ExitPathForHoldShort(aircraft, layout, runway) is not { } exit)
        )
        {
            return null;
        }

        string holdTaxiway = RunwayExitPhase.HoldTaxiwayForPath(exit.Path, exit.Taxiway);
        return AirportGroundLayout
            .FindRunwayCrossings(exit.HoldShort, exit.Path[^2], holdTaxiway, runway.Designator)
            .Select(static crossing => crossing.RunwayId)
            .FirstOrDefault(runwayId => HoldShortAnnotator.TargetMatches(runwayId, target.MatchKey));
    }

    /// <summary>An exit path an <c>HS {runway}</c> is judged against: the exit's bar, its node path (the bar last) and its taxiway.</summary>
    private readonly record struct HoldShortExitPath(GroundNode HoldShort, List<GroundNode> Path, string Taxiway);

    /// <summary>
    /// The exit path <c>HS {runway}</c> is judged against: the runway exit's committed path, else the exit the preference names
    /// ahead, else the rollout's candidate. Null when none is known, and for a path of fewer than two nodes (a candidate a snapshot
    /// restored with no path), which crosses nothing.
    /// </summary>
    private static HoldShortExitPath? ExitPathForHoldShort(AircraftState aircraft, AirportGroundLayout layout, RunwayInfo runway) =>
        (AnyExitPathForHoldShort(aircraft, layout, runway) is { Path.Count: >= 2 } path) ? path : null;

    private static HoldShortExitPath? AnyExitPathForHoldShort(AircraftState aircraft, AirportGroundLayout layout, RunwayInfo runway)
    {
        if ((aircraft.Phases?.CurrentPhase is RunwayExitPhase exit) && (exit.ExitPathForHoldShort is { } committed))
        {
            return new HoldShortExitPath(committed.Bar, committed.Path, committed.Taxiway);
        }

        if (aircraft.Phases?.RequestedExit is { Taxiway: { } token } instruction)
        {
            return ResolveExitPathAhead(aircraft, layout, runway, instruction, token);
        }

        return (aircraft.Phases?.CurrentPhase is LandingPhase { CandidateExit: { } candidate })
            ? new HoldShortExitPath(candidate.HoldShortNode, candidate.Path, candidate.TaxiwayName)
            : null;
    }

    /// <summary>
    /// The exit <paramref name="token"/> finds ahead of the aircraft on <paramref name="runway"/>, as its bar, path and taxiway; null
    /// when none is ahead.
    /// </summary>
    private static HoldShortExitPath? ResolveExitPathAhead(
        AircraftState aircraft,
        AirportGroundLayout layout,
        RunwayInfo runway,
        ExitPreference preference,
        string token
    )
    {
        if (layout.TryGetExitRunwayCenterline(token, runway.Designator, out _))
        {
            AirportGroundLayout.CenterlineExitResult? found =
                layout.FindRunwayExitFrom(aircraft.Position, runway.TrueHeading, runway.Designator, token, preference.Side)
                ?? layout.FindRunwayExitFrom(aircraft.Position, runway.TrueHeading, runway.Designator, token, side: null);
            return (found is { } exit) ? new HoldShortExitPath(exit.HoldShort, exit.Path, exit.Taxiway) : null;
        }

        ExitSide? side = preference.Side ?? ArrivalExitSide.Resolve(aircraft, runway, layout, runway.TrueHeading);
        var searchPref = new ExitPreference
        {
            Side = side,
            Taxiway = token,
            HoldShortRunway = preference.HoldShortRunway,
        };
        AirportGroundLayout.CenterlineExitResult? taxiExit = layout.FindOnSidePreferredExit(
            aircraft.Position.Lat,
            aircraft.Position.Lon,
            runway.TrueHeading,
            runway.Designator,
            searchPref,
            side,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: null,
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );
        return (taxiExit is { } exitFound) ? new HoldShortExitPath(exitFound.HoldShort, exitFound.Path, exitFound.Taxiway) : null;
    }

    /// <summary>
    /// Stores <paramref name="runway"/> as the exit's hold-short runway on the standing exit preference, in place so a rollout sees
    /// no new instruction; with none standing, on a preference of the hold-short alone (<see cref="ExitPreference.NamesExit"/>).
    /// </summary>
    private static void AttachExitHoldShort(PhaseList phases, string runway)
    {
        if (phases.RequestedExit is { } existing)
        {
            existing.HoldShortRunway = runway;
        }
        else
        {
            phases.RequestedExit = new ExitPreference { HoldShortRunway = runway };
        }
    }

    internal static CommandResult TryFollow(
        AircraftState aircraft,
        FollowGroundCommand follow,
        AirportGroundLayout? groundLayout,
        Func<string, AircraftState?>? findAircraft,
        Func<IReadOnlyList<AircraftState>>? listAircraft,
        ActiveRunways activeRunways
    )
    {
        Phase? currentPhase = aircraft.Phases?.CurrentPhase;
        if (currentPhase is null)
        {
            return new CommandResult(false, "Aircraft has no active phase");
        }

        // Must be on the ground in a phase that accepts Follow
        if (!aircraft.IsOnGround)
        {
            return new CommandResult(false, "Follow requires the aircraft to be on the ground");
        }

        if (CommandDispatcher.NamesItself(aircraft, follow.TargetCallsign))
        {
            return new CommandResult(false, "Aircraft cannot follow itself");
        }

        // Validate the leader when a lookup is available (minimal harnesses pass null and skip,
        // same graceful contract as DispatchContext.FindAircraft's other consumers).
        AircraftState? leader = findAircraft?.Invoke(follow.TargetCallsign);
        if (findAircraft is not null)
        {
            if (leader is null)
            {
                return new CommandResult(false, $"No aircraft {follow.TargetCallsign}");
            }

            if (!leader.IsOnGround)
            {
                return new CommandResult(false, $"{follow.TargetCallsign} is not on the ground");
            }
        }

        CommandAcceptance acceptance = currentPhase.CanAcceptCommand(CanonicalCommandType.FollowGround);
        if (acceptance.IsRejected)
        {
            string reason = acceptance.Reason ?? $"Cannot follow during {currentPhase.Name}";
            return new CommandResult(false, reason);
        }

        var probe = new FollowProbe(leader, () => NeighbourCandidate.OnGround(listAircraft?.Invoke()));
        if ((acceptance.IsAllowed) && (currentPhase is HoldingShortPhase runwayHold))
        {
            return ArmFollowBehindRunwayHold(aircraft, runwayHold, follow, groundLayout, probe, activeRunways);
        }

        if (RejectUnjoinableFollow(aircraft, follow, groundLayout, probe) is { } unable)
        {
            return unable;
        }

        // Replace phases with FollowingPhase. Clear() marks the active phase as Skipped
        // and advances CurrentIndex past the end, but does not remove the phase entries —
        // truncate the list before adding so Start() lands on the new FollowingPhase at index 0.
        PhaseList phases = aircraft.Phases!;
        // Clear any active ground hold (HOLD/GIVEWAY) so FollowingPhase is not frozen by IsImmobile —
        // FOLLOWG is a fresh movement clearance, same as TryTaxi/TryAirTaxi which also reset Hold.
        aircraft.Ground.Hold = null;
        phases.Clear(CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, groundLayout));
        phases.Phases.Clear();
        phases.Phases.Add(new FollowingPhase(follow.TargetCallsign));
        phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, groundLayout));

        return CommandDispatcher.Ok($"Follow {follow.TargetCallsign}");
    }

    /// <summary>
    /// FOLLOWG at a runway holding position: the follow is armed rather than started. A follow is not a crossing
    /// clearance — 7110.65 §3-7-2d pairs "follow (traffic)" with a separate "cross (runway)" when the aircraft must
    /// cross to follow — so the hold stays current and <c>Ground.Hold</c> is left alone, and the aircraft does not
    /// move until a crossing (or takeoff) clearance releases the bar; every phase queued after the hold is replaced
    /// by the <see cref="FollowingPhase"/>. The taxi route stays assigned — the departure queue and
    /// <c>FollowingPhase</c>'s own destination-bar check read it, and the crossing CROSS builds in front of the
    /// follow is sliced from it where it can be (<see cref="TryPrepareCrossingIntoArmedFollow"/>).
    ///
    /// <para>Refused at the departure bar while the taxi to it is still in progress: CROSS is refused there (the
    /// runway is the departure runway, left by LUAW or CTO), so a follow armed behind it could never be released.
    /// Once the route has completed at the bar CROSS takes the aircraft across, and the follow arms.</para>
    /// </summary>
    private static CommandResult ArmFollowBehindRunwayHold(
        AircraftState aircraft,
        HoldingShortPhase hold,
        FollowGroundCommand follow,
        AirportGroundLayout? groundLayout,
        FollowProbe probe,
        ActiveRunways activeRunways
    )
    {
        if ((hold.HoldShort.Reason == HoldShortReason.DestinationRunway) && !HasArrivedAtHoldShort(aircraft))
        {
            // Terminal text for the controller: the assigned end, else the active end, else the end nearest the aircraft.
            return new CommandResult(false, $"holding short of departure runway {hold.RunwayEndFacing(aircraft, activeRunways)}; issue LUAW or CTO");
        }

        if (RejectUnjoinableFollow(aircraft, follow, groundLayout, probe) is { } unable)
        {
            return unable;
        }

        string leader = follow.TargetCallsign;
        aircraft.Phases!.ReplaceUpcoming([new FollowingPhase(leader)]);

        // Names the runway as the pilot's readback of this FOLLOWG does (PilotResponder's armed-follow clause), so the terminal and
        // the voice agree.
        string target = hold.RunwayEndFacing(aircraft, activeRunways);
        Log.FollowFollowArmedBehindTheHold(aircraft.Callsign, leader, target);
        return CommandDispatcher.Ok($"Follow {leader}, hold short of {target}");
    }

    /// <summary>What a FOLLOWG joinability probe plans with: the lead, when the caller could find it, and the aircraft on the ground.</summary>
    /// <param name="Lead">The lead aircraft, or null when the caller has no lookup.</param>
    /// <param name="OtherGroundAircraft">
    /// Every aircraft on the ground the caller can see, read only when the plan needs a taxi start; empty when it has no world.
    /// </param>
    private readonly record struct FollowProbe(AircraftState? Lead, Func<IReadOnlyList<NeighbourCandidate>> OtherGroundAircraft);

    /// <summary>
    /// The FOLLOWG joinability probe (<see cref="FollowRoutePlanner.Plan"/>): unable when no taxi path reaches the lead's route,
    /// or when the follower stands on the lead's remaining route ahead of it. Null — the follow goes ahead — when it can join or
    /// must wait for the lead, and when there is no layout or no lead aircraft to probe with (minimal harnesses).
    /// </summary>
    private static CommandResult? RejectUnjoinableFollow(
        AircraftState aircraft,
        FollowGroundCommand follow,
        AirportGroundLayout? groundLayout,
        FollowProbe probe
    )
    {
        if ((groundLayout is null) || (probe.Lead is not { } lead))
        {
            return null;
        }

        FollowRoutePlan plan = FollowRoutePlanner.PlanForCommand(groundLayout, aircraft, lead, probe.OtherGroundAircraft);
        return plan switch
        {
            FollowRoutePlan.NoPath => new CommandResult(false, $"unable, no taxi route to {follow.TargetCallsign}'s route"),
            FollowRoutePlan.FollowerAhead => new CommandResult(
                false,
                $"unable, ahead of {follow.TargetCallsign} on its route — issue HOLD, GIVEWAY or TAXI first"
            ),
            FollowRoutePlan.Joinable or FollowRoutePlan.WaitForLead => null,
            _ => throw new InvalidOperationException($"FOLLOWG probe: unhandled follow plan {plan.GetType().Name}"),
        };
    }

    /// <summary>
    /// RES at a runway bar with a follow armed behind it. A RES that names the held runway among its crossings
    /// (<c>RES CROSS 1R</c>) is a crossing clearance, and releases the hold the way CROSS does — the crossing goes
    /// in front of the follow; any other runways it names are pre-cleared on the route and its hold-shorts armed.
    /// A bare RES, or one that does not name the held runway, is refused: starting the follow at the bar would
    /// stop it at that same bar again. The hold is the one <see cref="RunwayHoldWithArmedFollow"/> finds.
    /// </summary>
    /// <exception cref="InvalidOperationException">The aircraft holds at no runway bar with a follow armed behind it.</exception>
    public static CommandResult TryResumeAcrossArmedHold(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        ResumeCommand resume,
        Func<string, AircraftState?>? findAircraft,
        ActiveRunways activeRunways
    )
    {
        HoldingShortPhase hold =
            RunwayHoldWithArmedFollow(aircraft)
            ?? throw new InvalidOperationException($"RES across an armed hold: {aircraft.Callsign} holds at no runway bar with a follow armed");
        string? heldRunway = resume.CrossRunways.FirstOrDefault(r => HoldShortAnnotator.TargetMatches(hold.HoldShort.TargetName, r));
        if (heldRunway is null)
        {
            // Terminal text for the controller: the assigned end, else the active end, else the end nearest the aircraft.
            string runway = hold.RunwayEndFacing(aircraft, activeRunways);
            return new CommandResult(false, $"unable, holding short of {runway} — issue CROSS {runway}");
        }

        // A follower with a route crosses along it, its other runways judged by it and its hold shorts the follow's, as a CROSS
        // naming them is (the gate CROSS shares, FollowerRouteFor).
        if (FollowerRouteFor(aircraft, resume.CrossRunways, layout, findAircraft) is { Held: not null } followerRoute)
        {
            return ResumeAlongFollowerRoute(aircraft, resume, followerRoute, layout, activeRunways);
        }

        // A refused release leaves nothing behind: the layout its crossing is planned on is settled before the route's
        // pre-clears land, so a RES that cannot plan its crossing pre-clears nothing.
        if (ResolvedLayout(aircraft, layout) is null)
        {
            return NoGroundLayout();
        }

        List<string> upcoming = [.. resume.CrossRunways.Where(r => !string.Equals(r, heldRunway, StringComparison.OrdinalIgnoreCase))];
        CommandResult applied = TryApplyRouteCrossingsAndHoldShorts(aircraft, layout, upcoming, resume.HoldShorts, activeRunways);
        if (!applied.Success)
        {
            return applied;
        }

        CommandResult onward = PrepareOnwardAfterCrossingRelease(aircraft, hold, resume.CrossRunways, layout, activeRunways);
        if (!onward.Success)
        {
            return onward;
        }

        hold.SatisfyClearance(ClearanceType.RunwayCrossing);
        ApplyFollowerHoldShorts(aircraft, layout, resume.HoldShorts, activeRunways);
        ReleaseHoldPosition(aircraft);
        // A RES never carries EXP, so the release ends a route expedite.
        EndRouteExpedite(aircraft);
        return CommandDispatcher.Ok(CommandDescriber.DescribeNatural(resume));
    }

    /// <summary>
    /// The follow armed behind a runway hold, if the aircraft has one: the hold is current, protects a runway, and a
    /// <see cref="FollowingPhase"/> is queued right behind it — armed by FOLLOWG at the bar, or the resume follow a
    /// follower leaves when it stops at a bar. Null otherwise.
    /// </summary>
    public static HoldingShortPhase? RunwayHoldWithArmedFollow(AircraftState aircraft) =>
        (aircraft.Phases is { CurrentPhase: HoldingShortPhase { ProtectsARunway: true } hold } phases) && (ArmedFollowBehindHold(phases) is not null)
            ? hold
            : null;

    internal static CommandResult TryGiveWay(AircraftState aircraft, string targetCallsign)
    {
        if (!aircraft.IsOnGround)
        {
            return new CommandResult(false, "Give way requires aircraft on the ground");
        }

        if (aircraft.ActiveOrStoredTaxiRoute is null)
        {
            return new CommandResult(false, "Aircraft must have a taxi route assigned");
        }

        aircraft.Ground.Hold = HoldDirective.GiveWay(targetCallsign);
        EndRouteExpedite(aircraft);
        SpendBreakOnStandHold(aircraft);
        return CommandDispatcher.Ok($"Behind the traffic ({targetCallsign})");
    }

    public static CommandResult TryAirTaxi(AircraftState aircraft, string? destination, AirportGroundLayout? groundLayout)
    {
        if (!TryPrepareAirTaxi(aircraft, destination, groundLayout, out AirTaxiPlan? plan, out CommandResult? refusal))
        {
            return refusal;
        }

        (AirTaxiDestination resolved, RunwayInfo? terminusRunway, AirportGroundLayout layout) = plan;
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout);

        // Captured before the fresh PhaseList drops the old clearance — a runway destination assigns the
        // departure runway exactly as a taxi clearance does, warning included.
        DepartureRunwayAssignment priorAssignment = CaptureDepartureRunwayAssignment(aircraft);
        string? droppedNote = DroppedClearancesNote(aircraft, terminusRunway, priorAssignment, includeDeparture: true);

        // Clear current phases and chain air-taxi → land → the terminus the destination class implies, so the
        // heli lifts off, cruises to the destination, descends, and settles there.
        aircraft.Phases?.Clear(ctx);

        aircraft.Ground.Hold = null;
        // An air taxi supersedes the taxi clearance — the heli flies to the destination, it does not follow the
        // route. Leaving the route behind would also corrupt a restore: AircraftState.FromSnapshot re-binds a
        // restored HoldingShortPhase to Ground.AssignedTaxiRoute.GetHoldShortAt(NodeId), so a stale point at the
        // same node (a cleared crossing, say) would silently replace the terminus hold this command created.
        aircraft.Ground.AssignedTaxiRoute = null;
        aircraft.Phases = new PhaseList();

        // Only a helipad/parking destination is a parking position; a spot or a runway holding position is not,
        // and a stale name there would have the aircraft reported as parked on the taxiway or at the bar.
        aircraft.Ground.ParkingSpot = resolved.Kind == AirTaxiDestinationKind.Parking ? resolved.Name : null;

        aircraft.Phases.Add(new AirTaxiPhase(resolved.Target.Lat, resolved.Target.Lon, resolved.Name));
        aircraft.Phases.Add(new HelicopterLandingPhase());
        AddAirTaxiTerminus(aircraft, resolved, terminusRunway, priorAssignment);
        // No route to the room's active runways: this handler is not given the dispatch context.
        ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout);
        aircraft.Phases.Start(ctx);

        return CommandDispatcher.Ok(WithDroppedNote(BuildAirTaxiMessage(aircraft, resolved, layout), droppedNote)) with
        {
            // The readback names the destination as the layout resolved it, not as typed: a bare "9" that
            // resolved to a runway reads back "air taxi to runway nine" instead of falling silent on the
            // unpadded token. Parking and spot destinations read back exactly as issued.
            EffectiveCommand = resolved.Kind == AirTaxiDestinationKind.Runway ? new AirTaxiCommand(resolved.CanonicalToken) : null,
        };
    }

    /// <summary>An air taxi resolved and judged flyable, before anything is torn down.</summary>
    /// <param name="Resolved">The destination, its runway terminus set back for the fuselage.</param>
    /// <param name="TerminusRunway">The navdata record of a runway destination, or null for any other.</param>
    /// <param name="Layout">The airport the heli is on.</param>
    private sealed record AirTaxiPlan(AirTaxiDestination Resolved, RunwayInfo? TerminusRunway, AirportGroundLayout Layout);

    /// <summary>
    /// Resolves an air taxi to <paramref name="destination"/> and checks it can be flown — a helicopter, on the field, to a destination
    /// the layout and the navdata know — before anything is torn down. False with the <paramref name="refusal"/> otherwise.
    /// </summary>
    private static bool TryPrepareAirTaxi(
        AircraftState aircraft,
        string? destination,
        AirportGroundLayout? groundLayout,
        [NotNullWhen(true)] out AirTaxiPlan? plan,
        [NotNullWhen(false)] out CommandResult? refusal
    )
    {
        plan = null;
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        if (cat != AircraftCategory.Helicopter)
        {
            refusal = new CommandResult(false, "Air taxi is only available for helicopters");
            return false;
        }

        if (destination is null)
        {
            refusal = new CommandResult(false, "ATXI requires a runway, @helipad/@parking, or $spot destination");
            return false;
        }

        if (groundLayout is null)
        {
            refusal = new CommandResult(false, "No airport ground layout available");
            return false;
        }

        if (!TryResolveAirTaxiDestination(groundLayout, destination, aircraft.Position, out AirTaxiDestination? resolved))
        {
            refusal = new CommandResult(false, DescribeUnresolvedAirTaxiDestination(groundLayout, destination));
            return false;
        }

        RunwayInfo? terminusRunway = ResolveAirTaxiTerminusRunway(aircraft, resolved, groundLayout, out refusal);
        if (refusal is not null)
        {
            return false;
        }

        // A runway terminus stops the heli with its nose AT the marking, so the point it flies to is the bar set
        // back by half the fuselage — the nose-at-the-line setback every taxi hold-short gets from
        // HoldShortAnnotator.ComputeHoldShortPositions, which never runs on this path.
        resolved = WithHoldShortSetback(groundLayout, aircraft, resolved);

        refusal = OffFieldAirTaxiRefusal(aircraft, resolved, groundLayout);
        if (refusal is not null)
        {
            return false;
        }

        plan = new AirTaxiPlan(resolved, terminusRunway, groundLayout);
        return true;
    }

    /// <summary>
    /// The navdata record of a runway air-taxi destination, or null for any other destination. The layout knows the pavement, but the
    /// hold and the runway assignment need the record; a runway the layout has and the navdata lacks is refused through
    /// <paramref name="refusal"/>.
    /// </summary>
    private static RunwayInfo? ResolveAirTaxiTerminusRunway(
        AircraftState aircraft,
        AirTaxiDestination resolved,
        AirportGroundLayout groundLayout,
        out CommandResult? refusal
    )
    {
        refusal = null;

        // The layout knows the pavement, but the hold and the runway assignment need the navdata record. Resolve
        // it before anything is torn down: installing a DestinationRunway hold with no assigned runway would
        // leave an aircraft that refuses RES and has nothing to clear it with.
        RunwayInfo? terminusRunway = null;
        if (resolved.Kind == AirTaxiDestinationKind.Runway)
        {
            terminusRunway = CommandDispatcher.ResolveRunway(aircraft, resolved.RunwayId!);
            if (terminusRunway is null)
            {
                string unknown = RunwayIdentifier.ToDisplayDesignator(resolved.RunwayId!);
                Log.TryAirTaxiRunwayIsOnTheLayout(aircraft.Callsign, unknown, groundLayout.AirportId);
                refusal = new CommandResult(false, $"Unable, runway {unknown} has no navdata record");
            }
        }

        return terminusRunway;
    }

    /// <summary>The pilot's "unable" to an air taxi given from off the field, or null when the heli is on it.</summary>
    private static CommandResult? OffFieldAirTaxiRefusal(AircraftState aircraft, AirTaxiDestination resolved, AirportGroundLayout groundLayout)
    {
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout);
        if (!IsOnFieldForAirTaxi(aircraft, groundLayout, ctx.FieldElevation))
        {
            // Air taxi is a ground movement on the airport (AIM §4-3-17.b; 7110.65 §3-11-1.c NOTE, §3-11-3
            // NOTE). From miles out, or well above the field, the pilot advises that the clearance does not
            // fit (AIM §4-3-17.a.3) and asks for the landing clearance §3-11-6.a prefers instead. The
            // message is spoken by the pilot as the "unable" readback: short, about the aircraft, no
            // punctuation the verbalizer cannot voice.
            double distNm = GeoMath.DistanceNm(aircraft.Position, resolved.Target);
            // Over the field but too high for an air taxi reads "0 miles out" as a distance; say where it is.
            string where = distNm < OverheadMaxNm ? "we're overhead" : $"we're {distNm:F0} miles out";
            return new CommandResult(false, $"Unable, {where}, request landing {resolved.SpokenDestination}");
        }

        return null;
    }

    /// <summary>
    /// The controller-facing result line. A runway terminus says where it ends, because an air taxi to a runway
    /// stops at the holding position rather than on the pavement; a spot says it is a spot. The line carries one
    /// warning per runway the direct path crosses (<see cref="RunwaysCrossedByAirTaxi"/>), in the TAXI response's
    /// <c> [w1; w2]</c> form, because the air taxi still needs a crossing clearance for each.
    /// </summary>
    private static string BuildAirTaxiMessage(AircraftState aircraft, AirTaxiDestination resolved, AirportGroundLayout layout)
    {
        string msg = resolved.Kind switch
        {
            AirTaxiDestinationKind.Runway => $"Air taxi to {resolved.Name} (holding short)",
            AirTaxiDestinationKind.Spot => $"Air taxi to spot {resolved.Name}",
            _ => $"Air taxi to {resolved.Name}",
        };
        List<string> warnings =
        [
            .. RunwaysCrossedByAirTaxi(aircraft.Position, resolved, layout).Select(name => $"direct path crosses runway {name}"),
        ];
        return WithResponseNotes(msg, warnings, null, null);
    }

    /// <summary>
    /// The runways the straight path from <paramref name="start"/> to <paramref name="resolved"/>'s target crosses, by
    /// <see cref="GroundRunway.Name"/>, in the order the path meets them. A runway is crossed when the path comes
    /// within half its width of any segment of its centerline. The destination runway of a runway air taxi is not
    /// crossed while the path stays on its own side (the air taxi ends at its bar); a path that cuts its centerline
    /// to reach a far-side bar crosses it, since an assigned runway does not authorize crossing it (AIM 4-3-18.a.6).
    /// Nor is a runway whose pavement the aircraft starts on crossed (it is leaving that runway, not crossing it).
    /// </summary>
    internal static IReadOnlyList<string> RunwaysCrossedByAirTaxi(LatLon start, AirTaxiDestination resolved, AirportGroundLayout layout)
    {
        var path = new AirTaxiPath(start, resolved.Target);
        var crossed = new List<(string Name, double AlongNm)>();
        foreach (GroundRunway runway in layout.Runways)
        {
            bool isDestination =
                (resolved.Kind == AirTaxiDestinationKind.Runway) && runway.MatchesEnd(resolved.RunwayId!) && !CutsCenterline(runway, path);
            if (isDestination || IsWithinRunwayHalfWidth(runway, path.Start))
            {
                continue;
            }

            if (FirstCenterlineHitAlongNm(runway, path) is { } alongNm)
            {
                crossed.Add((runway.Name, alongNm));
            }
        }

        return [.. crossed.OrderBy(c => c.AlongNm).Select(c => c.Name)];
    }

    /// <summary>The straight path an air taxi flies, from where the aircraft is to its destination point.</summary>
    private readonly record struct AirTaxiPath(LatLon Start, LatLon End)
    {
        public double LengthNm => GeoMath.DistanceNm(Start, End);
    }

    /// <summary>The runway's centerline as consecutive vertex pairs.</summary>
    private static IEnumerable<(LatLon A, LatLon B)> CenterlineSegments(GroundRunway runway)
    {
        for (int i = 0; i < runway.Coordinates.Count - 1; i++)
        {
            yield return (
                new LatLon(runway.Coordinates[i].Lat, runway.Coordinates[i].Lon),
                new LatLon(runway.Coordinates[i + 1].Lat, runway.Coordinates[i + 1].Lon)
            );
        }
    }

    /// <summary>Whether <paramref name="path"/> cuts the runway's centerline, passing from one side of it to the other.</summary>
    private static bool CutsCenterline(GroundRunway runway, AirTaxiPath path) =>
        CenterlineSegments(runway).Any(s => GeoMath.SegmentsIntersect(path.Start, path.End, s.A, s.B) is not null);

    /// <summary>Whether <paramref name="point"/> lies on the runway's pavement: within half its width of the centerline.</summary>
    private static bool IsWithinRunwayHalfWidth(GroundRunway runway, LatLon point) =>
        CenterlineSegments(runway).Any(s => GeoMath.DistanceToSegmentFt(point, s.A, s.B) <= runway.WidthFt / 2);

    /// <summary>How far along <paramref name="path"/> it first comes within half the runway's width of its centerline, or null.</summary>
    private static double? FirstCenterlineHitAlongNm(GroundRunway runway, AirTaxiPath path)
    {
        double? first = null;
        foreach ((LatLon a, LatLon b) in CenterlineSegments(runway))
        {
            if (SegmentHitAlongNm(path, a, b, runway.WidthFt / 2) is { } alongNm)
            {
                first = Math.Min(first ?? double.MaxValue, alongNm);
            }
        }

        return first;
    }

    /// <summary>
    /// How far along <paramref name="path"/> it meets the centerline segment <paramref name="a"/>–<paramref name="b"/>:
    /// where the two cut each other, else the nearest point where the path's end or a segment endpoint lies within
    /// <paramref name="halfWidthFt"/> of the other. Null when they never come that close. The path's start is not
    /// tested: a runway whose pavement the aircraft starts on is not crossed.
    /// </summary>
    private static double? SegmentHitAlongNm(AirTaxiPath path, LatLon a, LatLon b, double halfWidthFt)
    {
        if (GeoMath.SegmentsIntersect(path.Start, path.End, a, b) is { } cut)
        {
            return cut.T * path.LengthNm;
        }

        double? hit = GeoMath.DistanceToSegmentFt(path.End, a, b) <= halfWidthFt ? path.LengthNm : null;
        foreach (LatLon vertex in (LatLon[])[a, b])
        {
            if (GeoMath.DistanceToSegmentFt(vertex, path.Start, path.End) <= halfWidthFt)
            {
                hit = Math.Min(hit ?? double.MaxValue, GeoMath.FootOfPerpendicular(vertex, path.Start, path.End).AlongNm);
            }
        }

        return hit;
    }

    /// <summary>
    /// The destination point moved back off a runway holding-position node by half the aircraft length, along the
    /// bar's taxiway away from the runway, so the aircraft centre (its position) settles with the nose at the
    /// marking — <see cref="HoldShortAnnotator.ComputeHoldShortPositions"/>'s setback for a
    /// <see cref="HoldShortReason.DestinationRunway"/> hold, which only runs on a taxi route. Non-runway
    /// destinations, and a bar with no taxiway edge leading away from the runway, are returned unchanged.
    /// </summary>
    private static AirTaxiDestination WithHoldShortSetback(AirportGroundLayout layout, AircraftState aircraft, AirTaxiDestination resolved)
    {
        if ((resolved.Kind != AirTaxiDestinationKind.Runway) || (resolved.HoldShortNodeId is not { } nodeId))
        {
            return resolved;
        }

        if (!layout.Nodes.TryGetValue(nodeId, out GroundNode? bar) || (layout.FindRunway(resolved.RunwayId!) is not { } runway))
        {
            return resolved;
        }

        GroundNode? away = bar
            .Edges.Where(e => !e.IsRunwayCenterline)
            .Select(e => e.OtherNode(bar))
            .MaxBy(n => DistanceToCenterlineFt(runway, n.Position));
        if ((away is null) || (DistanceToCenterlineFt(runway, away.Position) <= DistanceToCenterlineFt(runway, bar.Position)))
        {
            return resolved;
        }

        double lengthFt = AircraftLength.ResolveFt(aircraft.AircraftType);
        double setbackNm = Math.Min((lengthFt / 2.0) / GeoMath.FeetPerNm, GeoMath.DistanceNm(bar.Position, away.Position));
        var heading = new TrueHeading(GeoMath.BearingTo(bar.Position, away.Position));
        return resolved with { Target = GeoMath.ProjectPoint(bar.Position, heading, setbackNm) };
    }

    /// <summary>
    /// Perpendicular distance in feet from a point to the runway's pavement centerline — measured to the
    /// <em>segments</em> between its vertices, not to the vertices themselves. A vertex metric is dominated by
    /// along-track distance on a runway drawn with a handful of far-apart points (KOAK 28L-10R has segments up
    /// to 2,500 ft), which would let a node sitting on the pavement read as "farther from the runway" than the
    /// bar and send the setback the wrong way.
    /// </summary>
    private static double DistanceToCenterlineFt(GroundRunway runway, LatLon position) =>
        runway.Coordinates.Count < 2
            ? double.MaxValue
            : Enumerable
                .Range(0, runway.Coordinates.Count - 1)
                .Min(i =>
                    GeoMath.DistanceToSegmentFt(
                        position,
                        new LatLon(runway.Coordinates[i].Lat, runway.Coordinates[i].Lon),
                        new LatLon(runway.Coordinates[i + 1].Lat, runway.Coordinates[i + 1].Lon)
                    )
                );

    /// <summary>
    /// Adds the phase an air taxi ends in.
    ///
    /// <para>A helipad or parking position is a shutdown spot (<see cref="AtParkingPhase"/>). A taxiway spot is
    /// not: the heli sets down and holds where it is (<see cref="HoldingInPositionPhase"/>). A runway is neither
    /// — an air taxi is a ground movement (AIM 4-3-17.b), and a ground movement to a runway ends at its holding
    /// position (AIM 4-3-18.a.5/6; 7110.65 3-11-1.c "HOLD FOR"), never on the pavement, so the heli holds short
    /// with <see cref="HoldShortReason.DestinationRunway"/> — which refuses RES and takes CTO/LUAW, like any
    /// departure at the bar — and the runway is assigned the same way a taxi clearance assigns it.</para>
    /// </summary>
    private static void AddAirTaxiTerminus(
        AircraftState aircraft,
        AirTaxiDestination resolved,
        RunwayInfo? terminusRunway,
        DepartureRunwayAssignment priorAssignment
    )
    {
        if (resolved.Kind == AirTaxiDestinationKind.Parking)
        {
            aircraft.Phases!.Add(new AtParkingPhase());
            return;
        }

        if (resolved.Kind == AirTaxiDestinationKind.Spot)
        {
            aircraft.Phases!.Add(new HoldingInPositionPhase());
            return;
        }

        string runwayId = resolved.RunwayId!;
        aircraft.Phases!.Add(
            new HoldingShortPhase(
                new HoldShortPoint
                {
                    NodeId = resolved.HoldShortNodeId!.Value,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = runwayId,
                    Latitude = resolved.Target.Lat,
                    Longitude = resolved.Target.Lon,
                },
                HoldShortArrival.HeldShort
            )
        );

        // Non-null for a runway destination: TryAirTaxi refuses the command when the record cannot be resolved.
        ApplyDepartureRunway(aircraft, terminusRunway!, priorAssignment, DepartureRunwayClearance.Taxi);
    }

    /// <summary>
    /// Distance (nm) to the destination inside which the refusal says "overhead" rather than a rounded mileage
    /// that would read "0 miles out".
    /// </summary>
    private const double OverheadMaxNm = 0.5;

    /// <summary>
    /// Distance (nm) from the nearest ground-layout node within which a helicopter counts as over the airport
    /// for the air-taxi gate — the sim's stand-in for "within the boundary of the airport".
    /// </summary>
    private const double OnFieldMarginNm = 0.3;

    /// <summary>
    /// Height (ft AGL) above which a helicopter over the field is treated as inbound rather than manoeuvring
    /// on it. A simulation threshold: the rotorcraft pattern altitude (AIM §4-3-3.a.3) is the figure it
    /// borrows, but no publication ties air taxi to an altitude other than its own ~100 ft AGL (§3-11-1.c).
    /// </summary>
    private const double OnFieldMaxAgl = 500.0;

    /// <summary>
    /// True when a helicopter may fly the air-taxi profile to a spot: on the ground, or airborne over the
    /// airport (within <see cref="OnFieldMarginNm"/> of a layout node) no higher than <see cref="OnFieldMaxAgl"/>.
    /// Anywhere else a LAND is an approach (<see cref="HelicopterApproachPhase"/>) and an ATXI is refused —
    /// air taxi is a ground movement on the airport (AIM §4-3-17.b; 7110.65 §3-11-1.c NOTE, §3-11-3 NOTE).
    /// </summary>
    internal static bool IsOnFieldForAirTaxi(AircraftState aircraft, AirportGroundLayout layout, double fieldElevation)
    {
        if (aircraft.IsOnGround)
        {
            return true;
        }

        GroundNode? nearest = layout.FindNearestNode(aircraft.Position);
        if (nearest is null)
        {
            return false;
        }

        double agl = aircraft.Altitude - fieldElevation;
        return (GeoMath.DistanceNm(aircraft.Position, nearest.Position) <= OnFieldMarginNm) && (agl <= OnFieldMaxAgl);
    }

    /// <summary>What an <c>ATXI</c> destination names — which decides where the air taxi ends.</summary>
    internal enum AirTaxiDestinationKind
    {
        /// <summary>A helipad or a parking position: the heli sets down and parks there.</summary>
        Parking,

        /// <summary>A named taxiway spot: the heli sets down and holds where it is — a spot is not a parking position.</summary>
        Spot,

        /// <summary>A runway: the heli ends at that runway's holding position, clear of the pavement.</summary>
        Runway,
    }

    /// <summary>
    /// A resolved <c>ATXI</c> destination: its class, the point to fly to, the name controller-facing text uses,
    /// and — for the runway form only — the runway held short of and the graph node of that bar.
    /// </summary>
    internal sealed record AirTaxiDestination(AirTaxiDestinationKind Kind, LatLon Target, string Name, string? RunwayId, int? HoldShortNodeId)
    {
        /// <summary>The command token this destination resolved from, normalized: <c>09</c>, <c>28L@J</c>, <c>FDX1</c>.</summary>
        public string CanonicalToken =>
            Kind == AirTaxiDestinationKind.Runway ? new HoldShortTarget(RunwayId!, LocationTaxiway, false).ToCanonical() : Name;

        /// <summary>The destination as a pilot says it: "runway 28L", "at FDX1" — the clause after "request landing".</summary>
        public string SpokenDestination => Kind == AirTaxiDestinationKind.Runway ? Name : $"at {Name}";

        /// <summary>The taxiway a located runway destination names, or null for the bare and non-runway forms.</summary>
        public string? LocationTaxiway { get; init; }
    }

    /// <summary>
    /// Resolve an ATXI destination token by its marker, the same markers a TAXI destination takes: <c>@NAME</c> is
    /// a helipad or a parking position, <c>$NAME</c> a taxi spot, and a bare token is a runway — parsed by
    /// <see cref="HoldShortTarget"/>, the same <c>TARGET@TAXIWAY</c> grammar the located hold short uses. A runway
    /// resolves to its <em>holding position</em>, never the threshold, because an air taxi is a ground movement
    /// (AIM 4-3-17.b) that ends clear of the pavement. Returns false when the marked kind has no such name, or when
    /// a located runway form names a taxiway with no bar on that runway. <paramref name="start"/> is where the
    /// helicopter is, which picks the runway's bar on its own side (<see cref="ResolveRunwayHoldShortNode"/>); null
    /// gives no side preference.
    /// </summary>
    internal static bool TryResolveAirTaxiDestination(
        AirportGroundLayout layout,
        string destination,
        LatLon? start,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AirTaxiDestination? resolved
    )
    {
        string token = destination.Trim().ToUpperInvariant();
        resolved = token switch
        {
            ['@', .. var name] => ResolveAirTaxiStand(layout, name),
            ['$', .. var name] => ResolveAirTaxiSpot(layout, name),
            _ => HoldShortTarget.TryParse(token, out HoldShortTarget target, out _) ? ResolveAirTaxiRunway(layout, target, start) : null,
        };
        return resolved is not null;
    }

    /// <summary>
    /// Why <see cref="TryResolveAirTaxiDestination"/> refused <paramref name="destination"/>, worded for the
    /// controller. A bare token that is no runway at the airport names the markers, since a helipad, gate or spot
    /// of that name is reached only through them.
    /// </summary>
    private static string DescribeUnresolvedAirTaxiDestination(AirportGroundLayout layout, string destination)
    {
        string token = destination.Trim().ToUpperInvariant();
        switch (token)
        {
            case ['@', .. var stand]:
                return $"Unable, no helipad or gate {stand} at {layout.AirportId}";
            case ['$', .. var spot]:
                return $"Unable, no spot {spot} at {layout.AirportId}";
        }

        if (!HoldShortTarget.TryParse(token, out HoldShortTarget target, out _) || (layout.FindRunway(target.Target) is null))
        {
            string typed = RunwayIdentifier.ToDisplayDesignator(token);
            return $"Unable, no runway {typed}, use @{typed} for a helipad or gate, ${typed} for a spot";
        }

        string runway = RunwayIdentifier.ToDisplayDesignator(target.Target);
        return target.OnTaxiway is { } taxiway
            ? $"Unable, runway {runway} has no holding position on {taxiway}"
            : $"Unable, runway {runway} has no holding position";
    }

    /// <summary>The helipad or parking position <paramref name="name"/> names, or null when it names neither.</summary>
    private static AirTaxiDestination? ResolveAirTaxiStand(AirportGroundLayout layout, string name) =>
        (layout.FindHelipadByName(name) ?? layout.FindParkingByName(name)) is { } stand
            ? new AirTaxiDestination(AirTaxiDestinationKind.Parking, stand.Position, name, null, null)
            : null;

    /// <summary>The taxi spot <paramref name="name"/> names, or null when the layout has no spot of that name.</summary>
    private static AirTaxiDestination? ResolveAirTaxiSpot(AirportGroundLayout layout, string name) =>
        layout.FindSpotNodeByName(name) is { } spot ? new AirTaxiDestination(AirTaxiDestinationKind.Spot, spot.Position, name, null, null) : null;

    /// <summary>
    /// The runway holding position <paramref name="target"/> names, or null when the layout has no such runway or
    /// no bar on the named taxiway.
    /// </summary>
    private static AirTaxiDestination? ResolveAirTaxiRunway(AirportGroundLayout layout, HoldShortTarget target, LatLon? start)
    {
        if (layout.FindRunway(target.Target) is null || ResolveRunwayHoldShortNode(layout, target, start) is not { } bar)
        {
            return null;
        }

        string runwayId = RunwayIdentifier.NormalizeDesignator(target.Target);
        string display = RunwayIdentifier.ToDisplayDesignator(runwayId);
        string name = target.OnTaxiway is { } taxiway ? $"runway {display} at {taxiway}" : $"runway {display}";
        return new AirTaxiDestination(AirTaxiDestinationKind.Runway, bar.Position, name, runwayId, bar.Id) { LocationTaxiway = target.OnTaxiway };
    }

    /// <summary>
    /// The holding-position node an air taxi to a runway ends at: the full-length entrance on the side of the runway
    /// <paramref name="start"/> is on (<see cref="RouteMaterialiser.OrderFullLengthLineupBars"/>; null gives no side
    /// preference), narrowed for the located <c>28L@J</c> form to the bars incident to that taxiway, the same
    /// node-incidence test a located hold short (<c>HS 28R@J</c>) binds with. Null when the runway has no hold-short
    /// node at all, or none on the named taxiway.
    /// </summary>
    public static GroundNode? ResolveRunwayHoldShortNode(AirportGroundLayout layout, HoldShortTarget target, LatLon? start)
    {
        List<GroundNode> candidates = HoldShortCandidates(layout, target);
        if (candidates.Count == 0)
        {
            return null;
        }

        // The same order TAXIAUTO's runway routing tries bars in, so both pick the same bar even on a displaced
        // threshold. Node id decides only when the airport has no resolvable runway.
        // A helicopter needs no ground route, so a bar it cannot taxi to is not shadowed.
        Func<GroundNode, bool>? ShadowTest() =>
            (start is { } position) && (layout.FindNearestNode(position) is { } startNode)
                ? TaxiPathfinder.LineupBarShadowTest(
                    layout,
                    startNode.Id,
                    target.Target,
                    new TaxiClass(AircraftCategory.Helicopter, WakeTurbulenceData.WakeClass.Small),
                    unreachableIsShadowed: false,
                    routes: null
                )
                : null;
        return RouteMaterialiser.OrderFullLengthLineupBars(layout.AirportId, target.Target, start, candidates, ShadowTest) is [GroundNode first, ..]
            ? first
            : candidates.OrderBy(node => node.Id).First();
    }

    /// <summary>
    /// The bars of <paramref name="target"/>'s runway it can bind: for the located form, those on its location taxiway; when
    /// that taxiway is a runway (a route along it), also the runway-edge bars painted on that runway
    /// (<see cref="AirportGroundLayout.GetRunwayHoldShortNodes(string, IReadOnlyCollection{RunwayIdentifier})"/>). A bare target
    /// names no runway to hold along, so it never binds a runway-edge bar.
    /// </summary>
    private static List<GroundNode> HoldShortCandidates(AirportGroundLayout layout, HoldShortTarget target)
    {
        if (target.OnTaxiway is not { } taxiway)
        {
            return layout.GetRunwayHoldShortNodes(target.Target);
        }

        return
        [
            .. layout
                .GetRunwayHoldShortNodes(target.Target, layout.RunwaysNamedBy([taxiway]))
                .Where(node => (node.EdgeOfRunway is not null) || HoldShortAnnotator.NodeOnLocationTaxiway(layout, node.Id, taxiway)),
        ];
    }

    internal static CommandResult TryLand(AircraftState aircraft, LandCommand land, AirportGroundLayout? groundLayout)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        if (cat != AircraftCategory.Helicopter)
        {
            return new CommandResult(false, "LAND is only available for helicopters (use CLAND for fixed-wing)");
        }

        if (groundLayout is null)
        {
            return new CommandResult(false, "No airport ground layout available");
        }

        double destLat;
        double destLon;
        string resolvedName;

        if (land.IsTaxiway)
        {
            // Resolve nearest node on the named taxiway
            GroundNode? node = groundLayout.FindExitByTaxiway(aircraft.Position, land.SpotName);
            if (node is null)
            {
                return new CommandResult(false, $"Cannot find taxiway '{land.SpotName}' near aircraft");
            }

            destLat = node.Position.Lat;
            destLon = node.Position.Lon;
            resolvedName = land.SpotName.ToUpperInvariant();
        }
        else
        {
            GroundNode? spot = land.IsTaxiSpot ? groundLayout.FindSpotNodeByName(land.SpotName) : groundLayout.FindSpotByName(land.SpotName);
            if (spot is null)
            {
                return new CommandResult(false, $"Cannot find spot '{land.SpotName}' in airport layout");
            }

            destLat = spot.Position.Lat;
            destLon = spot.Position.Lon;
            resolvedName = land.SpotName.ToUpperInvariant();
        }

        if (land.NoDelete)
        {
            aircraft.Ground.AutoDeleteExempt = true;
            aircraft.Ground.NoDeleteRequested = true;
        }

        // Clear current phases and set up the arrival → land sequence. On the field (or hovering over it
        // at pattern altitude or below) that is an air taxi to the spot; from anywhere else it is a landing
        // clearance flown as an approach (7110.65 §3-11-6), because air taxi is a ground movement on the
        // airport (AIM §4-3-17.b; §3-11-1.c NOTE) and must not carry a helicopter miles across the bay at 100 ft.
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout);
        bool onField = IsOnFieldForAirTaxi(aircraft, groundLayout, ctx.FieldElevation);
        aircraft.Phases?.Clear(ctx);

        aircraft.Ground.Hold = null;
        aircraft.Phases = new PhaseList();
        if (onField)
        {
            aircraft.Phases.Add(new AirTaxiPhase(destLat, destLon, resolvedName));
        }
        else
        {
            aircraft.Phases.Add(new HelicopterApproachPhase(destLat, destLon, resolvedName));
        }

        // A taxiway spot ($NAME) is not a parking position: the heli sets down and holds there with no parking spot, as
        // ATXI $NAME ends, so it is never reported as parked on the taxiway.
        aircraft.Phases.Add(new HelicopterLandingPhase());
        aircraft.Phases.Add(land.IsTaxiSpot ? new HoldingInPositionPhase() : new AtParkingPhase());
        // No route to the room's active runways: this handler is not given the dispatch context.
        ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout);
        aircraft.Phases.Start(ctx);

        aircraft.Ground.ParkingSpot = land.IsTaxiSpot ? null : resolvedName;

        return CommandDispatcher.Ok($"Land at {resolvedName}");
    }

    private static RunwayInfo? DetectRunwayFromRoute(TaxiRoute route, AirportGroundLayout layout, AircraftState aircraft)
    {
        int finalNodeId = route.Segments[^1].ToNodeId;
        if (!layout.Nodes.TryGetValue(finalNodeId, out GroundNode? node))
        {
            return null;
        }

        RunwayIdentifier? rwyId = null;

        // Case 1: RunwayHoldShort node
        if (node.Type == GroundNodeType.RunwayHoldShort && node.RunwayId is not null)
        {
            rwyId = node.RunwayId;
        }
        else
        {
            // Case 2: Runway surface node (edge named "RWY...")
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.IsRunwayCenterline)
                {
                    string rawDesignator = edge.TaxiwayName[3..];
                    rwyId = RunwayIdentifier.Parse(rawDesignator);
                    break;
                }
            }
        }

        if (rwyId is null)
        {
            return null;
        }

        RunwayInfo? runway = ResolveClosestRunwayEnd(rwyId.Value, node.Position.Lat, node.Position.Lon, aircraft);
        if (runway is not null)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.TryTaxiAutoDetectedRunwayFromFinal(aircraft.Callsign, runway.Designator, finalNodeId);
            }
        }

        return runway;
    }

    private static RunwayInfo? ResolveClosestRunwayEnd(RunwayIdentifier rwyId, double nodeLat, double nodeLon, AircraftState aircraft)
    {
        string airportId = aircraft.FlightPlan.Departure;
        if (airportId is null)
        {
            return null;
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        RunwayInfo? info = navDb.GetRunway(airportId, rwyId.End1) ?? navDb.GetRunway(airportId, rwyId.End2);
        if (info is null)
        {
            return null;
        }

        double dist1 = GeoMath.DistanceNm(nodeLat, nodeLon, info.Lat1, info.Lon1);
        double dist2 = GeoMath.DistanceNm(nodeLat, nodeLon, info.Lat2, info.Lon2);
        string closerDesignator = dist1 <= dist2 ? info.Id.End1 : info.Id.End2;
        return info.ForApproach(closerDesignator);
    }

    internal const double BreakDurationSeconds = 15.0;

    internal static CommandResult TryBreakConflict(AircraftState aircraft)
    {
        if (!aircraft.IsOnGround)
        {
            return new CommandResult(false, "Break requires aircraft on the ground");
        }

        aircraft.Ground.ConflictBreakRemainingSeconds = BreakDurationSeconds;
        aircraft.Ground.SpeedLimit = null;
        Log.BreakIgnoringGroundConflictsForS(aircraft.Callsign, BreakDurationSeconds);
        return CommandDispatcher.Ok($"Ignore ground conflicts ({BreakDurationSeconds:F0} s)");
    }

    /// <summary>
    /// CLRWY — pull an aircraft holding short of a taxiway with its tail over a runway (issue #172 W2 state)
    /// forward just until it is clear of the runway, then hold. The taxiway hold-short is superseded and the
    /// hold released, so the aircraft resumes its route to the terminus just past the runway (where the hold
    /// positions it nose-at-the-junction, body back across the taxiway line, tail just clear of the runway
    /// bars) and holds in position. Clearing the tail-over state releases the occupied runway hold-short node
    /// (the "runway not clear" warning). Valid only from the tail-over-runway hold.
    /// </summary>
    internal static CommandResult TryClearRunway(AircraftState aircraft, AirportGroundLayout? groundLayout, ActiveRunways activeRunways)
    {
        if (!aircraft.IsOnGround)
        {
            return new CommandResult(false, "CLRWY requires aircraft on the ground");
        }

        if (aircraft.Phases?.CurrentPhase is not HoldingShortPhase holdPhase || holdPhase.HoldShort.TailOverRunwayNodeId is not { } runwayNodeId)
        {
            return new CommandResult(false, "CLRWY only applies when holding short of a taxiway with the tail over a runway");
        }

        // The approach node is the route node on the runway side of the crossed hold-short, so the
        // ½-length tail-clearance offset projects forward (away from the runway).
        int approachNodeId = aircraft.Ground.AssignedTaxiRoute?.Segments.FirstOrDefault(s => s.ToNodeId == runwayNodeId)?.FromNodeId ?? -1;
        if (
            groundLayout is null
            || approachNodeId < 0
            || !groundLayout.Nodes.ContainsKey(approachNodeId)
            || !groundLayout.Nodes.ContainsKey(runwayNodeId)
        )
        {
            // "Unable, <reason>" — CLRWY is a Ground verb, so PilotResponder.BuildUnable strips the leading
            // "unable" and speaks the rest. "Unable to pull forward, …" would come out as "unable, to pull
            // forward, …".
            return new CommandResult(false, "Unable, runway-clearance geometry unavailable");
        }

        // Supersede the binding taxiway hold-short and release the hold (resolving the tail-over-runway
        // state, which releases the occupied runway node), then drive forward ½ aircraft length past the
        // runway bars and hold there — clear of the runway behind it (issue #172 W5).
        holdPhase.HoldShort.IsCleared = true;
        holdPhase.HoldShort.TailOverRunwayNodeId = null;

        // The runway being cleared stays the aircraft's own until ClearRunwayPhase finds its stop: one that clears it drops it, and
        // one cut back short of another runway's line with the tail still over this one keeps it, so it still reads as an occupant.
        RunwayInfo? keptRunway =
            (
                (aircraft.Phases?.AssignedRunway is { } assigned)
                && (groundLayout.Nodes[runwayNodeId].RunwayId is { } clearedId)
                && assigned.Id.Overlaps(clearedId)
            )
                ? assigned
                : null;

        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, groundLayout);
        aircraft.Phases = new PhaseList { AssignedRunway = keptRunway };
        aircraft.Phases.Add(new ClearRunwayPhase(runwayNodeId, approachNodeId));
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(ctx);

        Log.ClearRunwayPullingForwardClearOfRWY(aircraft.Callsign, runwayNodeId, holdPhase.HoldShort.TargetName ?? "taxiway");
        return CommandDispatcher.Ok("clearing the runway, holding");
    }

    internal static CommandResult TryGo(AircraftState aircraft)
    {
        if (aircraft.Phases?.CurrentPhase is not StopAndGoPhase stopAndGo)
        {
            return new CommandResult(false, "GO requires aircraft in a stop-and-go");
        }

        stopAndGo.TriggerGo();
        Log.GoManualTakeoffRollTriggered(aircraft.Callsign);
        return CommandDispatcher.Ok("Begin takeoff roll");
    }

    /// <summary>
    /// True when <paramref name="preference"/> repeats the taxiway the aircraft is already instructed to take while an
    /// <c>EXIT … EXP</c> stands: the crew is judged at, and goes on braking at, the max-effort rate it was already given, so a bare
    /// <c>EXIT W3</c> after <c>EXIT W3 EXP</c> does not relax the braking. The readback stays the new command's own.
    /// </summary>
    private static bool KeepsStandingExpedite(AircraftState aircraft, ExitPreference preference) =>
        aircraft.Ground.IsExpeditingExit
        && (preference.Taxiway is not null)
        && string.Equals(preference.Taxiway, aircraft.Phases?.RequestedExit?.Taxiway, StringComparison.OrdinalIgnoreCase);

    internal static CommandResult TryExitCommand(
        AircraftState aircraft,
        ExitPreference preference,
        bool noDelete,
        bool expedite,
        AirportGroundLayout? dispatchLayout
    )
    {
        if (aircraft.Phases is null)
        {
            return new CommandResult(false, "Aircraft has no active phase sequence");
        }

        // Require a landing or runway-exit context. EXIT during cruise/enroute
        // would silently store the preference for a landing that may never
        // happen. Real ATC issues EL/ER on short final or during rollout.
        if (!HasLandingOrExitPhase(aircraft, PhaseStatus.Pending))
        {
            return new CommandResult(false, "Exit requires a pending landing or active runway exit");
        }

        // A taxiway-only exit (EXIT D) issued after an explicit side (EL/ER) keeps the
        // standing side, so "ER ; EXIT D" exits right AT D instead of dropping Right and
        // falling back to the inferred side (issue #276). An explicit side on the new
        // command still wins. If D only exists on the other side, the resolver's
        // on-/off-side fallback still takes it — the taxiway name is a hard constraint. Only a side the controller said is
        // kept: the side of an exit a rollout TAXI implied (PhaseList.TaxiImpliedExit) is not, so the exit picks its side as
        // it would with no TAXI.
        // A standing EL/ER applies to EXIT {runway} alike: "ER ; EXIT 1L" exits right onto 1L.
        if (ResolveBareExitRunway(aircraft, ref preference, dispatchLayout) is { } bareRefusal)
        {
            return bareRefusal;
        }

        preference = WithStandingSide(aircraft, aircraft.Phases, preference, dispatchLayout);
        ExitPreference spoken = preference;
        preference = ConfirmedImpliedExit(aircraft.Phases, preference);
        bool expediteStands = expedite || KeepsStandingExpedite(aircraft, preference);

        if (RefuseExitInstruction(aircraft, preference, expediteStands, dispatchLayout) is { } refused)
        {
            return refused;
        }

        StoreExitInstruction(aircraft, aircraft.Phases, preference, noDelete, expediteStands);
        if (aircraft.Phases.CurrentPhase is not RunwayHoldingPhase runwayHold)
        {
            CommandResult result = CommandDispatcher.Ok(ExitResultText(aircraft.Phases, spoken, expedite));
            return WithRunwayExitReadback(aircraft, result, spoken, expedite, dispatchLayout);
        }

        if (ExitNamesHeldRunway(spoken, runwayHold))
        {
            // EXIT {the runway held short of} is the authority to enter it, not to cross it (7110.65 §3-7-2.c): the hold ends and the
            // aircraft turns onto that runway through the runway-exit path, the LAHSO hold-short kept for any other exit, so the
            // result reads back the exit alone, with no "holding short".
            SatisfyLahsoHold(aircraft, runwayHold);
            CommandResult released = CommandDispatcher.Ok(ExitInstructionText(spoken, expedite, atConnector: false));
            return WithRunwayExitReadback(aircraft, released, spoken, expedite, dispatchLayout);
        }

        // Held on the runway after a LAHSO stop, the exit is stored, not flown now, so the pilot reads it back with the hold it
        // leaves the aircraft in: "exit left C, holding short of runway 1L" (7110.65 §3-10-9.d).
        CommandResult held = CommandDispatcher.Ok(ExitResultText(aircraft.Phases, spoken, expedite));
        ParsedCommand instruction = ExitInstructionCommand(spoken, noDelete, expediteStands);
        string display = RunwayIdentifier.ToDisplayDesignator(runwayHold.CrossingRunwayId);
        return held with
        {
            PilotReadback = new HandlerReadback(
                CommandDescriber.ToCanonicalType(instruction),
                new PilotSpeechText(
                    $"{PhraseologyVerbalizer.VerbalizeTerminal(instruction)}, holding short of runway {display}",
                    $"{PhraseologyVerbalizer.Verbalize(instruction)}, holding short of runway {PhraseologyVerbalizer.SpellRunway(display)}"
                )
            ),
        };
    }

    /// <summary>
    /// Stores an accepted exit instruction. One naming a taxiway revives it: an exit the crew gave up on this landing ("unable W3")
    /// is judged afresh under a fresh EXIT naming it, whatever phase the aircraft is in, and by nothing else — a side-only EL/ER
    /// leaves the set as it is (a refused instruction never gets here). A new exit replaces a stored taxi route it does not reach.
    /// </summary>
    private static void StoreExitInstruction(AircraftState aircraft, PhaseList phases, ExitPreference preference, bool noDelete, bool expediteStands)
    {
        if (preference.Taxiway is { } revivedTaxiway)
        {
            phases.GivenUpExitTaxiways.Remove(revivedTaxiway);
        }

        if (ExitReplacesStoredTaxiRoute(phases, preference))
        {
            Log.ExitNewExitInstructionReplacesThe(aircraft.Callsign);
            phases.ClearStoredTaxiRoute();
            (phases.CurrentPhase as LandingPhase)?.DropSideTowardTaxiRoute();
        }

        // A later exit keeps the hold-short runway an HS set on the standing one; it takes effect only where the new exit path
        // crosses that runway.
        if ((preference.HoldShortRunway is null) && (phases.RequestedExit?.HoldShortRunway is { } held))
        {
            preference.HoldShortRunway = held;
        }

        phases.RequestedExit = preference;
        if (noDelete)
        {
            aircraft.Ground.AutoDeleteExempt = true;
            aircraft.Ground.NoDeleteRequested = true;
        }

        aircraft.Ground.IsExpeditingExit = expediteStands;
    }

    /// <summary>
    /// <paramref name="preference"/> with the side of the standing exit instruction when it names a taxiway (or a runway) and no side
    /// of its own, and the standing side is the controller's, not that of an exit a rollout TAXI implied. A standing side is not
    /// strict for a runway: one that does not go that side from the landing runway (<see cref="RunwayGoesSide"/>) keeps the command's
    /// own preference, so the exit takes the side the runway goes and reads that back, as a taxiway found on one side only does.
    /// </summary>
    private static ExitPreference WithStandingSide(
        AircraftState aircraft,
        PhaseList phases,
        ExitPreference preference,
        AirportGroundLayout? dispatchLayout
    )
    {
        ExitPreference? standing = phases.RequestedExit;
        bool standingIsTaxiImplied = (standing is not null) && ReferenceEquals(standing, phases.TaxiImpliedExit);
        if ((preference.Side is not null) || (preference.Taxiway is null) || standingIsTaxiImplied || (standing?.Side is not { } standingSide))
        {
            return preference;
        }

        var merged = new ExitPreference
        {
            Side = standingSide,
            Taxiway = preference.Taxiway,
            HoldShortRunway = preference.HoldShortRunway,
        };
        return RunwayGoesSide(aircraft, merged, dispatchLayout) ? merged : preference;
    }

    /// <summary>
    /// Rewrites a bare-number exit token (<c>EXIT 4</c>, <c>EXIT 30</c>) to the runway designator it names when no taxiway of
    /// that name exists and one runway crosses the landing runway ahead; leaves it a taxiway when none does. A suffix-less number
    /// naming more than one crossing runway is refused: "Unable, say runway: 1L or 1R" / "say again, runway one left or one right?".
    /// Null when the token is not a bare number, names no crossing runway, or was rewritten (see <paramref name="preference"/>).
    /// </summary>
    private static CommandResult? ResolveBareExitRunway(AircraftState aircraft, ref ExitPreference preference, AirportGroundLayout? dispatchLayout)
    {
        if (
            (preference.Taxiway is not { } token)
            || (ResolvedLayout(aircraft, dispatchLayout) is not { } layout)
            || (aircraft.Phases?.AssignedRunway is not { } runway)
            || !token.All(char.IsAsciiDigit)
        )
        {
            return null;
        }

        LatLon from = aircraft.IsOnGround ? aircraft.Position : RunwayExitJudgedFrom(aircraft, layout, runway);
        IReadOnlyList<string> runways = layout.ResolveBareExitRunwayDesignators(token, from, runway.TrueHeading, runway.Designator);
        if (runways.Count == 0)
        {
            return null;
        }

        if (runways.Count == 1)
        {
            preference = new ExitPreference
            {
                Side = preference.Side,
                Taxiway = runways[0],
                HoldShortRunway = preference.HoldShortRunway,
            };
            return null;
        }

        string display = string.Join(" or ", runways.Select(RunwayIdentifier.ToDisplayDesignator));
        string terminal = $"Unable, say runway: {display}";
        string tts = $"say again, runway {string.Join(" or ", runways.Select(PhraseologyVerbalizer.SpellRunway))}?";
        return new CommandResult(false, terminal) { PilotUnable = new PilotSpeechText(terminal, tts) };
    }

    /// <summary>
    /// False only when <paramref name="preference"/> names another runway that does not meet the landing runway on its side
    /// (<see cref="AirportGroundLayout.FindRunwayExitFrom"/> from the landing threshold); true for a taxiway, or with no layout.
    /// </summary>
    private static bool RunwayGoesSide(AircraftState aircraft, ExitPreference preference, AirportGroundLayout? dispatchLayout)
    {
        if ((preference.Taxiway is not { } token) || (RunwayExitTarget(aircraft, preference, dispatchLayout) is not { } target))
        {
            return true;
        }

        LatLon threshold = LandingThreshold.Resolve(target.Runway, target.Layout);
        return target.Layout.FindRunwayExitFrom(threshold, target.Runway.TrueHeading, target.Runway.Designator, token, preference.Side) is not null;
    }

    /// <summary>
    /// The refusal of an exit instruction, or null when it may be read back. An exit onto another runway is judged first at issue
    /// (<see cref="RunwayExitAtIssueRefusal"/>), in any phase. Then the phase: handing a route to the navigator is not the same as
    /// turning off — the route's first segment runs straight down the runway centerline to the branch node, so a committed aircraft
    /// can still have the whole runway to run. The runway exit owns that distinction: it honors a change made before the turn-off
    /// begins and refuses one made after. On the rollout, a named exit is refused here rather than read back and given up a tick
    /// later: with the crew's "unable" when it could be made only by braking past the firm rate (max-effort with EXP, standing or
    /// new), and as "no {taxiway} ahead" when no connection of it is ahead on this runway; the standing preference is left as it
    /// was, and a refusal of the exit the aircraft is already braking for gives that exit up now. Judged with the merged preference
    /// so "ER ; EXIT D" is probed as "right at D", not as a bare D, and with the expedite the instruction will run under
    /// (<paramref name="expediteStands"/>, not the flag as it stands), so both phases judge one instruction alike. Under a LAHSO
    /// clearance an exit onto the crossing runway itself is judged with the LAHSO limit lifted for it alone, in both phases
    /// (<see cref="LandingPhase.EvaluateAndApplyLahsoRunwayExit"/>, <see cref="LandingPhase.IsLahsoCrossingRunwayExit"/>); the
    /// hold-short stays in force for every other exit.
    /// </summary>
    private static CommandResult? RefuseExitInstruction(
        AircraftState aircraft,
        ExitPreference preference,
        bool expediteStands,
        AirportGroundLayout? dispatchLayout
    )
    {
        if (RunwayExitAtIssueRefusal(aircraft, preference, dispatchLayout) is { } atIssue)
        {
            return new CommandResult(false, atIssue.Terminal) { PilotUnable = atIssue };
        }

        ExitInstructionVerdict? verdict = aircraft.Phases?.CurrentPhase switch
        {
            Phases.Ground.RunwayExitPhase exitPhase => exitPhase.EvaluateRetarget(aircraft, preference, expediteStands),
            LandingPhase landing => landing.EvaluateAndApplyLahsoRunwayExit(aircraft, preference, expediteStands)
                ?? landing.EvaluateAndApplyNamedExitInstruction(aircraft, preference, expediteStands),
            _ => null,
        };
        return (verdict is { Allowed: false } refusal) ? new CommandResult(false, refusal.UnableReason!) { PilotUnable = refusal.PilotUnable } : null;
    }

    /// <summary>An exit onto another runway judged at issue: the aircraft, the layout and landing runway, the runway named, and where from.</summary>
    private sealed record RunwayExitIssue(AircraftState Aircraft, AirportGroundLayout Layout, RunwayInfo Runway, string Token, LatLon From);

    /// <summary>
    /// The refusal at issue of an exit onto another runway, on final, on the rollout or held, or null when the phase judges the rest
    /// (reach). Judged by the exit search from where the landing rollout starts (<see cref="RunwayExitJudgedFrom"/>): a runway it does
    /// not find there is refused by <see cref="RunwayExitNotFoundAtIssue"/>; on the ground a crossing already behind the aircraft is
    /// refused here as behind (<see cref="PilotResponder.BuildUnableRunwayExitBehind"/>), in every phase, a hold after a LAHSO stop
    /// included; otherwise the side and the room are judged (<see cref="RunwayExitSideOrRoomRefusal"/>).
    /// Whether the runway is still within reach at rollout is not judged before touchdown.
    /// </summary>
    private static PilotSpeechText? RunwayExitAtIssueRefusal(AircraftState aircraft, ExitPreference preference, AirportGroundLayout? dispatchLayout)
    {
        if ((preference.Taxiway is not { } token) || (RunwayExitTarget(aircraft, preference, dispatchLayout) is not { } target))
        {
            return null;
        }

        var issue = new RunwayExitIssue(aircraft, target.Layout, target.Runway, token, RunwayExitJudgedFrom(aircraft, target.Layout, target.Runway));
        if (FindIssuedRunwayExit(issue, side: null) is not { } anySide)
        {
            return RunwayExitNotFoundAtIssue(issue);
        }

        if (IsBehindOnTheGround(aircraft, anySide, target.Runway))
        {
            return PilotResponder.BuildUnableRunwayExitBehind(aircraft, token);
        }

        return RunwayExitSideOrRoomRefusal(issue, preference.Side, anySide);
    }

    private static AirportGroundLayout.CenterlineExitResult? FindIssuedRunwayExit(RunwayExitIssue issue, ExitSide? side) =>
        issue.Layout.FindRunwayExitFrom(issue.From, issue.Runway.TrueHeading, issue.Runway.Designator, issue.Token, side);

    /// <summary>
    /// The refusal of an exit onto a runway the search does not find ahead of where it starts: one that crosses the landing runway
    /// between the threshold and the forecast touchdown cannot be made ("Unable runway 1L"); one not found from the threshold either
    /// does not cross.
    /// </summary>
    private static PilotSpeechText RunwayExitNotFoundAtIssue(RunwayExitIssue issue)
    {
        LatLon threshold = LandingThreshold.Resolve(issue.Runway, issue.Layout);
        bool crossesBeforeTouchdown = (!issue.Aircraft.IsOnGround) && (FindIssuedRunwayExit(issue with { From = threshold }, side: null) is not null);
        return crossesBeforeTouchdown
            ? PilotResponder.BuildUnableRunwayExit(issue.Aircraft, issue.Token)
            : PilotResponder.BuildUnableRunwayExitDoesNotCross(issue.Aircraft, issue.Token, issue.Runway.Designator);
    }

    /// <summary>
    /// On the ground, whether <paramref name="exit"/>'s crossing (its path's first point) is at or behind the aircraft along the
    /// landing runway: the exit is then refused as behind, before any side or room check.
    /// </summary>
    private static bool IsBehindOnTheGround(AircraftState aircraft, AirportGroundLayout.CenterlineExitResult exit, RunwayInfo runway) =>
        aircraft.IsOnGround && (GeoMath.AlongTrackDistanceNm(exit.Path[0].Position, aircraft.Position, runway.TrueHeading) <= 0.0);

    /// <summary>
    /// The side and room refusals of an exit onto a runway the search finds: a side spoken in this command (<paramref name="instructed"/>)
    /// that the runway does not go is unable on that side; else the exit on that side, or on the ramp side
    /// (<see cref="ArrivalExitSide"/>) or the one side it meets, has no room when the aircraft cannot stop on it with its tail clear of
    /// the landing runway (<see cref="RunwayExitNoRoom"/>).
    /// </summary>
    private static PilotSpeechText? RunwayExitSideOrRoomRefusal(
        RunwayExitIssue issue,
        ExitSide? instructed,
        AirportGroundLayout.CenterlineExitResult anySide
    )
    {
        ExitSide? side = instructed ?? ArrivalExitSide.Resolve(issue.Aircraft, issue.Runway, issue.Layout, issue.Runway.TrueHeading);
        AirportGroundLayout.CenterlineExitResult? sided = FindIssuedRunwayExit(issue, side);
        if ((instructed is { } spokenSide) && (sided is null))
        {
            return PilotResponder.BuildUnableRunwayExitSide(issue.Aircraft, spokenSide, issue.Token);
        }

        return RunwayExitNoRoom(issue, sided ?? anySide);
    }

    /// <summary>
    /// Where an exit onto another runway is judged from at issue: the forecast touchdown while airborne
    /// (<see cref="FinalApproachExitForecast.ProjectTouchdown(AircraftState, AirportGroundLayout?, WeatherProfile?, double)"/>, in calm
    /// wind), so only a runway crossing ahead of touchdown counts; on the ground the landing threshold, the whole runway.
    /// </summary>
    private static LatLon RunwayExitJudgedFrom(AircraftState aircraft, AirportGroundLayout layout, RunwayInfo runway) =>
        (!aircraft.IsOnGround) && (FinalApproachExitForecast.ProjectTouchdown(aircraft, layout, weather: null, simTimeSeconds: 0) is { } touchdown)
            ? touchdown.Position
            : LandingThreshold.Resolve(runway, layout);

    /// <summary>
    /// The no-room refusal of <paramref name="exit"/>: the stop past the landing runway's bar, cut back for the next runway's bar on
    /// the way (<see cref="RunwayTailClearance.StopPastBar"/>), leaves the tail inside the landing runway's marking; the refusal names
    /// that next runway by the end nearest the landing runway's direction. Null when the aircraft fits.
    /// </summary>
    private static PilotSpeechText? RunwayExitNoRoom(RunwayExitIssue issue, AirportGroundLayout.CenterlineExitResult exit)
    {
        if (exit.Path.Count < 2)
        {
            return null;
        }

        double lengthFt = AircraftLength.ResolveFt(issue.Aircraft.AircraftType);
        RunwayTailClearance.Stop stop = RunwayTailClearance.StopPastBar(issue.Layout, exit.Path[^1], exit.Path[^2], lengthFt);
        if (!stop.TailInsideLine || (stop.HeldShortOfBar?.RunwayId is not { } blocking))
        {
            return null;
        }

        string next = RunwayEndNearestInDirection(blocking, issue.Runway.Designator);
        return PilotResponder.BuildUnableRunwayExitNoRoom(issue.Aircraft, issue.Token, next);
    }

    /// <summary>
    /// Of <paramref name="runway"/>'s ends, the one whose number is nearest <paramref name="landingRunway"/>'s around the compass:
    /// <c>28L</c> of <c>10R/28L</c> for an arrival on <c>28R</c>.
    /// </summary>
    private static string RunwayEndNearestInDirection(RunwayIdentifier runway, string landingRunway)
    {
        int landing = RunwayNumber(landingRunway);
        return (CompassGap(RunwayNumber(runway.End1), landing) <= CompassGap(RunwayNumber(runway.End2), landing)) ? runway.End1 : runway.End2;
    }

    private static int CompassGap(int a, int b) => Math.Min(Math.Abs(a - b), 36 - Math.Abs(a - b));

    private static int RunwayNumber(string end) =>
        int.TryParse(string.Concat(end.TakeWhile(char.IsAsciiDigit)), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? number
            : throw new InvalidOperationException($"Runway end '{end}' has no runway number");

    /// <summary>
    /// The runway an exit instruction turns off onto (<c>EXIT 1L</c>), with the layout and the landing runway it is judged on;
    /// null when its argument names a taxiway, or there is no layout (the aircraft's, else the dispatch context's) or assigned
    /// runway to tell (<see cref="AirportGroundLayout.TryGetExitRunwayCenterline"/>).
    /// </summary>
    private static (AirportGroundLayout Layout, RunwayInfo Runway)? RunwayExitTarget(
        AircraftState aircraft,
        ExitPreference preference,
        AirportGroundLayout? dispatchLayout
    ) =>
        (ResolvedLayout(aircraft, dispatchLayout) is { } layout)
        && (aircraft.Phases?.AssignedRunway is { } runway)
        && layout.TryGetExitRunwayCenterline(preference.Taxiway, runway.Designator, out _)
            ? (layout, runway)
            : null;

    /// <summary>
    /// The side a bare exit onto another runway (<c>EXIT 1L</c>) takes, for its readback only: never asked and never stored as
    /// the controller's, the ramp side the arrival's own parking or class gives
    /// (<see cref="ArrivalExitSide.Resolve(AircraftState, RunwayInfo, AirportGroundLayout, TrueHeading)"/>, so it holds before
    /// touchdown too) where the runway meets the landing runway on that side ahead, else the one side it meets it on: the side
    /// the phase's own exit search takes with its inferred side. Null when the runway is not ahead.
    /// </summary>
    private static ExitSide? RunwayExitReadbackSide(AircraftState aircraft, string taxiway, AirportGroundLayout layout, RunwayInfo runway)
    {
        ExitSide? ramp = ArrivalExitSide.Resolve(aircraft, runway, layout, runway.TrueHeading);
        return (
            layout.FindRunwayExitFrom(aircraft.Position, runway.TrueHeading, runway.Designator, taxiway, ramp)
            ?? layout.FindRunwayExitFrom(aircraft.Position, runway.TrueHeading, runway.Designator, taxiway, side: null)
        )?.Side;
    }

    /// <summary>
    /// The accepted exit onto another runway read back with the side it takes, the controller's or else the ramp side
    /// (<see cref="RunwayExitReadbackSide"/>): "left on runway one left" (terminal "Left on runway 1L"), with "without delay"
    /// under <c>EXP</c>. Any other result is returned as it is.
    /// </summary>
    private static CommandResult WithRunwayExitReadback(
        AircraftState aircraft,
        CommandResult result,
        ExitPreference spoken,
        bool expedite,
        AirportGroundLayout? dispatchLayout
    )
    {
        if (
            (spoken.Taxiway is not { } taxiway)
            || (RunwayExitTarget(aircraft, spoken, dispatchLayout) is not { } target)
            || ((spoken.Side ?? RunwayExitReadbackSide(aircraft, taxiway, target.Layout, target.Runway)) is not { } side)
        )
        {
            return result;
        }

        string display = RunwayIdentifier.ToDisplayDesignator(taxiway);
        string suffix = expedite ? CommandDescriber.WithoutDelaySuffix : "";
        (string terminalSide, string spokenSide) = (side == ExitSide.Left) ? ("Left", "left") : ("Right", "right");
        string terminal = $"{terminalSide} on runway {display}{suffix}";
        string tts = $"{spokenSide} on runway {PhraseologyVerbalizer.SpellRunway(display)}{suffix}";
        ParsedCommand instruction = new ExitTaxiwayCommand(taxiway, false, expedite);
        return result with
        {
            Message = terminal,
            PilotReadback = new HandlerReadback(CommandDescriber.ToCanonicalType(instruction), new PilotSpeechText(terminal, tts)),
        };
    }

    /// <summary>
    /// The exit instruction <paramref name="preference"/> stands for, rebuilt as the command the controller gave, so the pilot's
    /// readback of a stored exit is the rule's own words ("exit left at charlie") rather than a second wording made up here.
    /// </summary>
    private static ParsedCommand ExitInstructionCommand(ExitPreference preference, bool noDelete, bool expedite) =>
        preference.Side switch
        {
            ExitSide.Left => new ExitLeftCommand(noDelete, preference.Taxiway, expedite),
            ExitSide.Right => new ExitRightCommand(noDelete, preference.Taxiway, expedite),
            _ => new ExitTaxiwayCommand(preference.Taxiway ?? string.Empty, noDelete, expedite),
        };

    /// <summary>
    /// The result of an accepted exit instruction. Held on the runway after a LAHSO stop, the exit is stored for after the
    /// crossing clearance and the aircraft keeps holding, which the text says.
    /// </summary>
    private static string ExitResultText(PhaseList phases, ExitPreference spoken, bool expedite)
    {
        string text = ExitInstructionText(spoken, expedite, atConnector: false);
        return phases.CurrentPhase is RunwayHoldingPhase runwayHold
            ? $"{text}, holding short of runway {RunwayIdentifier.ToDisplayDesignator(runwayHold.CrossingRunwayId)} (stored until cleared to cross)"
            : text;
    }

    /// <summary>
    /// A bare <c>EL</c>/<c>ER</c> on the side of the exit a rollout TAXI implied (<see cref="PhaseList.TaxiImpliedExit"/>, still the
    /// requested exit) confirms that exit while its stored route still waits: the implied exit itself, so the aircraft still turns
    /// off there into the stored route and the link to the TAXI stays. Any other instruction, and any once the implied exit was
    /// given up with its route, is returned as it is.
    /// </summary>
    private static ExitPreference ConfirmedImpliedExit(PhaseList phases, ExitPreference preference)
    {
        bool confirms =
            (phases.TaxiRoute is not null)
            && (phases.TaxiImpliedExit is { Side: { } impliedSide } implied)
            && ReferenceEquals(implied, phases.RequestedExit)
            && (preference.Taxiway is null)
            && (preference.Side == impliedSide);
        return confirms ? phases.TaxiImpliedExit! : preference;
    }

    /// <summary>
    /// The echo of an exit instruction. The EXIT command's own result names the taxiway as the pilot reads it back — "Exit left V",
    /// "Exit W3, without delay" (<see cref="ExitResultText"/>) — while the rollout TAXI's leading clause keeps its "at"
    /// ("Exit right at J", <see cref="ImpliedExitReadback"/>).
    /// </summary>
    private static string ExitInstructionText(ExitPreference preference, bool expedite, bool atConnector)
    {
        // 7110.65 §3-7-2.j: the phrase is "without delay" (the word "expedite"
        // is reserved by §2-1-5 for imminent situations). The EXP token is just a
        // terse keyboard mnemonic.
        string expediteText = expedite ? CommandDescriber.WithoutDelaySuffix : "";
        if (preference.Taxiway is not null)
        {
            string sideText = preference.Side switch
            {
                ExitSide.Left => "left ",
                ExitSide.Right => "right ",
                _ => "",
            };
            string connector = atConnector ? "at " : "";
            return $"Exit {sideText}{connector}{preference.Taxiway}{expediteText}";
        }

        return (preference.Side == ExitSide.Left ? "Exit left" : "Exit right") + expediteText;
    }

    /// <summary>
    /// True when the aircraft has a Landing/HelicopterLanding/RunwayExit phase at
    /// or beyond <paramref name="minStatus"/>. Pass <see cref="PhaseStatus.Pending"/>
    /// to include short-final landings (EL/ER), or <see cref="PhaseStatus.Active"/>
    /// to require the aircraft to actually be flaring/rolling-out/exiting (standalone EXP).
    /// </summary>
    internal static bool HasLandingOrExitPhase(AircraftState aircraft, PhaseStatus minStatus)
    {
        if (aircraft.Phases is null)
        {
            return false;
        }

        foreach (Phase phase in aircraft.Phases.Phases)
        {
            bool statusMatch =
                minStatus == PhaseStatus.Active ? phase.Status is PhaseStatus.Active : phase.Status is PhaseStatus.Pending or PhaseStatus.Active;
            if (statusMatch && phase is LandingPhase or HelicopterLandingPhase or RunwayExitPhase)
            {
                return true;
            }
        }

        return false;
    }
}
