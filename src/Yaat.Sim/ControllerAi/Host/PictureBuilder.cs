using System.Runtime.CompilerServices;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Builds the picture the controller core decides from, sorted as the core requires whatever order the tick lists its traffic in.</summary>
internal static class PictureBuilder
{
    /// <summary>
    /// The ICAO designators of the military turboprops and turbojets other than transport and cargo types (7110.65 §3-9-3.b.2):
    /// the fighters, attack aircraft, bombers and jet or turboprop trainers.
    /// </summary>
    private static readonly HashSet<string> MilitaryTurbojetAndTurbopropTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "A10",
        "AJET",
        "B1",
        "B2",
        "B52",
        "BT7",
        "E2",
        "EUFI",
        "F117",
        "F14",
        "F15",
        "F16",
        "F18",
        "F18H",
        "F18S",
        "F22",
        "F35",
        "F4",
        "F5",
        "HAR",
        "HAWK",
        "L39",
        "M346",
        "MG29",
        "MIR2",
        "P3",
        "RFAL",
        "SB39",
        "SU27",
        "T38",
        "TEX2",
        "TOR",
        "U2",
    };

    /// <summary>
    /// Each aircraft's nearest node and whether it is on the movement area, each worked out when first read and kept while it stands
    /// where it was: both walk the whole layout, and few rows are asked for them.
    /// </summary>
    private static readonly ConditionalWeakTable<AircraftState, SurfaceAnswer> SurfaceAnswers = [];

    /// <summary>The tick's traffic and its active AI tower-cab positions.</summary>
    /// <param name="scope">The rule scope of the tick.</param>
    /// <param name="nextPositions">Finds the position that works a departure next.</param>
    /// <returns>The picture.</returns>
    public static TrafficPicture Build(AiRuleScope scope, DeparturePosition nextPositions)
    {
        List<AircraftPicture> traffic =
        [
            .. scope
                .Tick.Snapshot.OrderBy(aircraft => aircraft.Callsign, StringComparer.Ordinal)
                .Select(aircraft => AircraftOf(scope, aircraft, nextPositions)),
        ];
        return new TrafficPicture
        {
            NowSeconds = scope.Now,
            ReactionSeconds = scope.Tick.Scenario.CommandRunDelayMaxSeconds,
            Aircraft = traffic,
            Positions =
            [
                .. scope
                    .Tick.Staffing.ActivePositions.Where(position => CabRolesOf(position.Role) != CabRoles.None)
                    .OrderBy(position => position.PositionId, StringComparer.Ordinal)
                    .Select(PositionOf),
            ],
            Fields =
            [
                .. traffic
                    .Select(aircraft => aircraft.FieldId)
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Select(field => new FieldPicture(field, CabStaffing.TowerCallsign(scope, field))),
            ],
        };
    }

    /// <summary>What kind of aircraft and flight it is.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Its kind.</returns>
    public static AircraftKind KindOf(AircraftState aircraft) =>
        new(
            IsIfr: string.Equals(aircraft.FlightPlan.FlightRules, "IFR", StringComparison.OrdinalIgnoreCase),
            IsHelicopter: AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter,
            IsMilitaryTurbine: MilitaryTurbojetAndTurbopropTypes.Contains(aircraft.AircraftType)
        )
        {
            LengthFt = AircraftLength.ResolveFt(aircraft.AircraftType),
            WingspanFt = AircraftFootprint.ResolveWingspanFt(aircraft.AircraftType),
            TaxiSpeedKts = CategoryPerformance.TaxiSpeed(AircraftCategorization.Categorize(aircraft.AircraftType)),
        };

    /// <summary>One aircraft's row of the picture.</summary>
    /// <param name="scope">The rule scope of the tick.</param>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="nextPositions">Finds the position that works a departure next.</param>
    /// <returns>The row.</returns>
    public static AircraftPicture AircraftOf(AiRuleScope scope, AircraftState aircraft, DeparturePosition nextPositions)
    {
        AirportGroundLayout? layout = aircraft.IsOnGround ? scope.Tick.LayoutFor(aircraft) : null;
        FieldRoute? route = RouteRows.RouteOf(aircraft, layout);
        bool usesARunway = RouteRows.UsesARunway(aircraft);
        AircraftPicture row = SurfaceRowOf(aircraft, layout) with
        {
            Departing = DepartureRows.RowFor(scope, aircraft, nextPositions),
            ResponsiblePositionId = scope.Tick.View.ResponsiblePosition(aircraft)?.PositionId,
            Route = route,
            RouteNumber = RouteRows.NumberOf(aircraft),
            UsingRunway = usesARunway,
            Ask = AskOf(aircraft),
        };
        return ((layout is null) || usesARunway || !MayBeInTheWayWhereItIs(aircraft, route))
            ? row
            : row with
            {
                OnMovementAreaAnswer = SurfaceAnswerOf(aircraft, layout).OnMovementArea,
            };
    }

    /// <summary>
    /// The part of an aircraft's row that needs no tick: what it is, where it stands on <paramref name="layout"/> and what holds it.
    /// It names no departure, no responsible position and no route, so it serves a judgement that reads none of them.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground layout it is judged on; null when there is none.</param>
    /// <returns>The row.</returns>
    public static AircraftPicture SurfaceRowOf(AircraftState aircraft, AirportGroundLayout? layout) =>
        new()
        {
            Id = aircraft.Callsign,
            Kind = KindOf(aircraft),
            Departing = null,
            FieldId = FieldOf(aircraft, layout),
            ResponsiblePositionId = null,
            Place = RouteRows.PlaceOf(aircraft),
            Route = null,
            HeldUpBy = HeldUpByOf(aircraft),
            Told = [.. aircraft.DeferredDispatches.SelectMany(OrdersOf)],
            Rolling = IsRolling(aircraft),
            Position = (layout is null) ? null : FieldFrame.Of(layout).Project(aircraft.Position),
            Facing = (layout is null) ? null : DirectionOf(aircraft.TrueHeading),
            NearestNode = NearestNodeOf(aircraft, layout),
            // Tier 1 is the tail inside a runway, told apart before the layout is read.
            TailInsideRunway = GroundRequestQueue.TaxiTier(aircraft, layout: null) == 1,
            StoppedOnRunwayExit = GroundRequestQueue.HeldOnTheRunwayExit(aircraft),
        };

    /// <summary>The field of a ground layout, as <see cref="AircraftPicture.FieldId"/> names it.</summary>
    /// <param name="layout">The layout.</param>
    /// <returns>The field's id.</returns>
    public static string FieldIdOf(AirportGroundLayout layout) => NavigationDatabase.NormalizeAirport(layout.AirportId);

    /// <summary>
    /// The field of the layout the aircraft is on, so that two aircraft are at one field exactly when they are on one layout; without
    /// a layout, the airport its state names.
    /// </summary>
    private static string? FieldOf(AircraftState aircraft, AirportGroundLayout? layout)
    {
        if (layout is not null)
        {
            return FieldIdOf(layout);
        }

        string? airport = aircraft.IsOnGround ? PilotContactRoster.SurfaceAirportOf(aircraft) : null;
        return (airport is null) ? null : NavigationDatabase.NormalizeAirport(airport);
    }

    private static Lazy<MapNode?> NearestNodeOf(AircraftState aircraft, AirportGroundLayout? layout) =>
        (layout is null) ? new Lazy<MapNode?>((MapNode?)null) : SurfaceAnswerOf(aircraft, layout).Node;

    private static SurfaceAnswer SurfaceAnswerOf(AircraftState aircraft, AirportGroundLayout layout)
    {
        if (
            !SurfaceAnswers.TryGetValue(aircraft, out SurfaceAnswer? answer)
            || !ReferenceEquals(answer.Layout, layout)
            || (answer.Position != aircraft.Position)
            || !string.Equals(answer.AircraftType, aircraft.AircraftType, StringComparison.Ordinal)
        )
        {
            LatLon position = aircraft.Position;
            string type = aircraft.AircraftType;
            answer = new SurfaceAnswer(layout, position, type)
            {
                Node = new Lazy<MapNode?>(() => NodeNearest(layout, position)),
                OnMovementArea = new Lazy<bool?>(() => !RampLaneReposition.StartsOffMovementArea(layout, position, atParking: false, type)),
            };
            SurfaceAnswers.AddOrUpdate(aircraft, answer);
        }

        return answer;
    }

    private static MapNode? NodeNearest(AirportGroundLayout layout, LatLon position) =>
        (layout.FindNearestNode(position) is { } node) ? new MapNode(node.Id, FieldFrame.Of(layout).Project(node.Position)) : null;

    /// <summary>The aircraft's open request; null for one answered and for any kind no core rule reads (<see cref="AskKindOf"/>).</summary>
    private static PilotAsk? AskOf(AircraftState aircraft) =>
        ((aircraft.PendingPilotRequest is { IsOpen: true } request) && (AskKindOf(request) is { } kind))
            ? new PilotAsk(kind)
            {
                Answered = request.ResponseState != PilotPendingRequestResponseState.None,
                HeardAtSeconds = request.ControllerHeardAtSeconds,
                FirstAskedAtSeconds = request.FirstRequestedAtSeconds,
            }
            : null;

    private static AskKind? AskKindOf(PilotPendingRequest request) =>
        request switch
        {
            { Kind: PilotPendingRequestKind.Taxi, TaxiIn: true } => AskKind.TaxiIn,
            { Kind: PilotPendingRequestKind.Taxi } => AskKind.TaxiOut,
            { Kind: PilotPendingRequestKind.GiveWayStopped } => AskKind.PastStoppedTraffic,
            _ => null,
        };

    private static List<HeldUp> HeldUpByOf(AircraftState aircraft)
    {
        var heldUpBy = new List<HeldUp>();
        if (aircraft.Ground.AutoYieldTarget is { Length: > 0 } yieldsTo)
        {
            heldUpBy.Add(new HeldUp(yieldsTo, RouteRows.RollsInTrail(aircraft) ? HoldCause.InTrail : HoldCause.Yields));
        }

        if (aircraft.Ground.Hold?.YieldTarget is { Length: > 0 } givesWayTo)
        {
            heldUpBy.Add(new HeldUp(givesWayTo, HoldCause.ToldToGiveWay));
        }

        heldUpBy.AddRange(UnlabelledWaitsOf(aircraft).Select(blocker => new HeldUp(blocker, HoldCause.Yields)));

        return [.. heldUpBy.OrderBy(held => held.By, StringComparer.Ordinal).ThenBy(held => held.Cause)];
    }

    /// <summary>
    /// The aircraft that one stands for with no label to say so: the ground conflict detector stopped it for them
    /// (<see cref="AircraftGroundOps.WaitBlockersLastPass"/>) and gave it neither a yield target nor a hold. One stopped behind a stopped
    /// taxier has none.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Their callsigns, each once; none for one that rolls, yields by label or is held.</returns>
    internal static IReadOnlyList<string> UnlabelledWaitsOf(AircraftState aircraft) =>
        (!IsRolling(aircraft) && string.IsNullOrEmpty(aircraft.Ground.AutoYieldTarget) && (aircraft.Ground.Hold is null))
            ? [.. (aircraft.Ground.WaitBlockersLastPass ?? []).Distinct(StringComparer.Ordinal)]
            : [];

    /// <summary>One order for each aircraft the deferral waits for, and one that names none when it waits for no aircraft.</summary>
    private static IEnumerable<PendingOrder> OrdersOf(DeferredDispatch deferral)
    {
        bool isTaxi = deferral.ApplyingBlock?.Commands.Exists(command => command is TaxiCommand or TaxiAutoCommand) ?? false;
        OrderKind kind = isTaxi ? OrderKind.Taxi : OrderKind.Other;
        return deferral.AircraftWaitedFor.DefaultIfEmpty().Select(waitedFor => new PendingOrder(kind, waitedFor, deferral.IsControllerAi));
    }

    /// <summary>Whether the aircraft is on the ground and moves (<see cref="AircraftPicture.Rolling"/>).</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>True over the speed of a walking creep.</returns>
    public static bool IsRolling(AircraftState aircraft) => aircraft.IsOnGround && (aircraft.GroundSpeed > GroundRequestQueue.MovingGroundSpeedKts);

    /// <summary>A heading as the core compares directions.</summary>
    /// <param name="heading">The heading.</param>
    /// <returns>The unit vector along it.</returns>
    public static FieldDirection DirectionOf(TrueHeading heading)
    {
        (double east, double north) = Math.SinCos(heading.ToRadians());
        return new FieldDirection(east, north);
    }

    /// <summary>
    /// Whether the aircraft's row says if it is on the movement area. The route check judges by where it is an aircraft that drives no
    /// route now, or has an order that waits for another aircraft, which stands for the route it was issued, or for all it drives when that
    /// other aircraft asks. A rolling one is told too. A runway user is given no answer, whatever this says.
    /// </summary>
    private static bool MayBeInTheWayWhereItIs(AircraftState aircraft, FieldRoute? route)
    {
        bool drives = route is { StartsInSeconds: not null } && (route.LegsDriven < route.Legs.Count);
        return !drives || IsRolling(aircraft) || aircraft.DeferredDispatches.Exists(deferral => deferral.AircraftWaitedFor.Any());
    }

    private static PositionPicture PositionOf(AiPositionConfig position) =>
        new(
            position.PositionId,
            CabRolesOf(position.Role),
            StaffedBy.Ai,
            [.. position.AirportIds.Where(id => !string.IsNullOrEmpty(id)).Select(NavigationDatabase.NormalizeAirport)]
        );

    private static CabRoles CabRolesOf(ControlRole role) =>
        role switch
        {
            ControlRole.Ground => CabRoles.Ground,
            ControlRole.Local => CabRoles.Local,
            _ => CabRoles.None,
        };

    /// <summary>What is worked out of where an aircraft stands, and the layout, position and type it was asked for.</summary>
    private sealed record SurfaceAnswer(AirportGroundLayout Layout, LatLon Position, string AircraftType)
    {
        public required Lazy<MapNode?> Node { get; init; }

        public required Lazy<bool?> OnMovementArea { get; init; }
    }
}
