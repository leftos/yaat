using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// An aircraft leaving a runway of any committed layout, flown through the engine over the way out and back past the exit bar
/// (<see cref="PullClearLeg"/>): what the leg promises, measured on the aircraft itself.
/// </summary>
internal static class PullClearFlight
{
    /// <summary>The arrival is started this far (ft) before the bar, or where the edge it comes by starts when that is nearer.</summary>
    internal const double UsualStartFt = 100.0;

    /// <summary>The most (s) a flight may take from its start to the hold at the bar.</summary>
    internal const int MaxSeconds = 240;

    private const string Callsign = "OUT1";

    /// <summary>One way off a runway over one of its bars.</summary>
    internal sealed record Exit(string Airport, AirportGroundLayout Layout, RunwayInfo Runway, DirectionalEdge ToBar)
    {
        public GroundNode Bar => ToBar.ToNode;

        public override string ToString() =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{Airport} {Runway.Id} {ToBar.Edge.TaxiwayName} #{Bar.Id} ({Bar.Position.Lat:F6}, {Bar.Position.Lon:F6})"
            );
    }

    /// <summary>How an aircraft starts out: its type, its speed, and how far before the bar its centre is (negative past it).</summary>
    internal readonly record struct Start(string Type, double SpeedKts, double BeforeBarFt);

    /// <summary>Where the aircraft was after one physics sub-tick, the route segment it was on, and whether its turn about was playing.</summary>
    internal readonly record struct Pose(LatLon Position, double HeadingDeg, int Segment, bool IsTurningAbout);

    /// <summary>A flown leg; <paramref name="Taxi"/> is the phase that flew it, as its end left it.</summary>
    internal sealed record Flight(
        Exit Exit,
        Start Start,
        PullClearInput Input,
        PullClearLeg Leg,
        List<Pose> Track,
        TaxiingPhase Taxi,
        HoldingShortPhase? Hold
    );

    /// <summary>An aircraft of <paramref name="type"/> at rest a little past the stop of the bar's own hold, facing away from the runway.</summary>
    internal static Start AtRestPastTheStop(string type) => new(type, 0.0, -((AircraftLength.ResolveFt(type) / 2.0) + 2.5));

    private static double Ft(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>Every way off a runway of <paramref name="airport"/> over one of its bars; empty without the layout.</summary>
    internal static List<Exit> ExitsOf(string airport)
    {
        TestVnasData.EnsureInitialized();
        if ((TestVnasData.NavigationDb is null) || (new TestAirportGroundData().GetLayout(airport) is not { } layout))
        {
            return [];
        }

        List<Exit> exits = [];
        IReadOnlyList<RunwayInfo> runways = RunwayOccupancy.AirportRunways(layout.AirportId);
        foreach (GroundNode bar in layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId is not null)))
        {
            if (runways.FirstOrDefault(r => r.Id.Overlaps(bar.RunwayId!.Value)) is not { } runway)
            {
                continue;
            }

            exits.AddRange(
                bar.Edges.Where(e => RouteRunwayBars.RoleAt(layout, bar, e.OtherNode(bar).Position, null) == RunwayBarRole.Exit)
                    .Select(e => new Exit(airport, layout, runway, e.Directed(e.OtherNode(bar), bar)))
            );
        }

        return [.. exits.OrderBy(e => e.Bar.Id).ThenBy(e => e.ToBar.FromNodeId)];
    }

    /// <summary>The straight way off <paramref name="runway"/> on <paramref name="taxiway"/> whose bar is at <paramref name="barAt"/>.</summary>
    internal static Exit ExitAt(string airport, string runway, string taxiway, LatLon barAt) =>
        ExitsOf(airport)
            .Where(e => e.Runway.Id.Contains(runway) && (e.ToBar.Edge is GroundEdge) && e.ToBar.Edge.MatchesTaxiway(taxiway))
            .Where(e => Ft(e.Bar.Position, barAt) <= 2.0)
            .MinBy(e => e.ToBar.FromNodeId)
        ?? throw new InvalidOperationException(
            $"no way off {airport} {runway} on {taxiway} at {barAt}; it has "
                + string.Join("; ", ExitsOf(airport).Where(e => e.Runway.Id.Contains(runway) && e.ToBar.Edge.MatchesTaxiway(taxiway)))
        );

    /// <summary>The leg for an aircraft of <paramref name="start"/> leaving by <paramref name="exit"/>.</summary>
    internal static PullClearInput InputFor(Exit exit, Start start)
    {
        (LatLon position, double headingDeg) = PoseOf(exit, start.BeforeBarFt);
        List<TaxiRouteSegment> lead =
            start.BeforeBarFt > 0.0 ? [new TaxiRouteSegment { TaxiwayName = exit.ToBar.Edge.TaxiwayName, Edge = exit.ToBar }] : [];
        return new PullClearInput(
            exit.Layout,
            exit.ToBar,
            start.Type,
            exit.Bar.RunwayId!.Value,
            Callsign,
            new PullClearStart(position, headingDeg, start.SpeedKts, null, false, lead),
            NullLogger.Instance
        );
    }

    private static (LatLon Position, double HeadingDeg) PoseOf(Exit exit, double beforeBarFt)
    {
        double edgeFt = exit.ToBar.DistanceNm * GeoMath.FeetPerNm;
        if (beforeBarFt >= edgeFt)
        {
            return (exit.ToBar.FromNode.Position, exit.ToBar.DepartureBearing);
        }

        double headingDeg = exit.ToBar.ArrivalBearing;
        if ((beforeBarFt > 0.0) && (exit.ToBar.Edge is not GroundEdge { IntermediatePoints.Count: 0 }))
        {
            return (exit.ToBar.FromNode.Position, exit.ToBar.DepartureBearing);
        }

        return (GeoMath.ProjectPoint(exit.Bar.Position, new TrueHeading(headingDeg), -beforeBarFt / GeoMath.FeetPerNm), headingDeg);
    }

    /// <summary>Installs the leg on an aircraft at its start and flies it until it holds short, or for <see cref="MaxSeconds"/>.</summary>
    internal static Flight Fly(Exit exit, Start start, PullClearInput input, PullClearLeg leg)
    {
        var hold = new HoldShortPoint
        {
            NodeId = exit.Bar.Id,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = input.Runway.ToString(),
        };
        TaxiRouteSegment over = new() { TaxiwayName = exit.ToBar.Edge.TaxiwayName, Edge = exit.ToBar.Edge.Directed(exit.Bar, exit.ToBar.FromNode) };
        TaxiRoute route = PullClearLeg.Compose(exit.Layout, input.Start.Lead, leg, new TaxiRoute { Segments = [over], HoldShortPoints = [hold] });
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = start.Type,
            Position = input.Start.Position,
            TrueHeading = new TrueHeading(input.Start.HeadingTrueDeg),
            TrueTrack = new TrueHeading(input.Start.HeadingTrueDeg),
            IndicatedAirspeed = start.SpeedKts,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = exit.Airport,
                Destination = exit.Airport,
                FlightRules = "VFR",
            },
        };
        aircraft.Ground.Layout = exit.Layout;
        SimulationEngine engine = EngineAt(exit.Airport);
        engine.World.AddAircraft(aircraft);
        aircraft.Ground.AssignedTaxiRoute = route;
        GroundCommandHandler.RecomputeHoldShortPositions(aircraft, exit.Layout, route, ActiveRunways.Empty);
        aircraft.Phases = new PhaseList();
        var taxi = new TaxiingPhase();
        aircraft.Phases.Add(taxi);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, exit.Layout));

        List<Pose> track = [];
        for (int second = 0; (second < MaxSeconds) && (aircraft.Phases?.CurrentPhase is TaxiingPhase); second++)
        {
            TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
                engine,
                _ => track.Add(new Pose(aircraft.Position, aircraft.TrueHeading.Degrees, route.CurrentSegmentIndex, IsTurningAbout(aircraft)))
            );
        }

        return new Flight(exit, start, input, leg, track, taxi, aircraft.Phases?.CurrentPhase as HoldingShortPhase);
    }

    private static bool IsTurningAbout(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is TaxiingPhase { Navigator: { TurnAboutBrake: null } navigator })
        && ((navigator.PendingTurnAboutArc is not null) || navigator.PlaysTurnAboutReversal);

    private static SimulationEngine EngineAt(string airport) =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-pull-clear",
                ScenarioName = "Pull clear",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airport,
            },
        };

    /// <summary>How far (ft) the part of the aircraft nearest the runway is outside the exit's line; negative while a part is inside.</summary>
    internal static double OutsideFt(Exit exit, string type, LatLon position, double headingDeg)
    {
        var body = AircraftBody.Of(type);
        return -AircraftBody.AllParts.Max(part =>
            RunwayHoldBars.DepthPastMarkingFt(exit.Layout, exit.Runway, exit.Bar, body.PointOf(part, position, headingDeg), position)
        );
    }

    /// <summary>How far (ft) past the turn-about point the turn's first arc started; null when it never turned about there.</summary>
    internal static double? ArcStartPastFt(Flight flight)
    {
        int turning = flight.Track.FindIndex(p => p.IsTurningAbout);
        if (turning < 0)
        {
            return null;
        }

        LatLon from = (turning == 0) ? flight.Input.Start.Position : flight.Track[turning - 1].Position;
        var outward = new TrueHeading(flight.Leg.Out[^1].Edge.ArrivalBearing);
        return GeoMath.AlongTrackDistanceNm(from, flight.Leg.ClearPoint.Position, outward) * GeoMath.FeetPerNm;
    }

    /// <summary>What the flown aircraft did that the leg says it would not; null when it did all of it.</summary>
    internal static string? Failure(Flight flight)
    {
        if (ArcStartPastFt(flight) is not { } pastFt)
        {
            return "never turned about on the taxiway";
        }

        if (pastFt > PullClearLeg.RollPastFt)
        {
            return string.Create(CultureInfo.InvariantCulture, $"first arc {pastFt:F1} ft past the turn-about point");
        }

        int clear = flight.Track.FindIndex(p => OutsideFt(flight.Exit, flight.Start.Type, p.Position, p.HeadingDeg) >= 0.0);
        if (clear < 0)
        {
            return "never wholly outside the line";
        }

        double leastFt = flight.Track.Skip(clear).Min(p => OutsideFt(flight.Exit, flight.Start.Type, p.Position, p.HeadingDeg));
        if (leastFt < 0.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"a part back {-leastFt:F1} ft inside the line");
        }

        if (flight.Hold?.HoldShort.NodeId != flight.Exit.Bar.Id)
        {
            return "never held at the bar";
        }

        if (flight.Taxi.Navigator is { PendingTurnAboutArc: not null } or { PlaysTurnAboutReversal: true })
        {
            return "held before its turn about ended";
        }

        double offDeg = OffTheWayInDeg(flight);
        return (offDeg < 90.0) ? null : string.Create(CultureInfo.InvariantCulture, $"held {offDeg:F0} deg off the way in");
    }

    /// <summary>The largest distance (ft) at equal times between the aircraft the engine flew and the leg's own dry run.</summary>
    internal static double ApartFt(Flight flight)
    {
        PullClearRun run = GroundNavigator.FlyPullClear(flight.Input, flight.Leg, isCleared: false);
        return run.Track.Zip(flight.Track, (dry, flown) => Ft(dry.Position, flown.Position)).Max();
    }

    /// <summary>How far (deg) off the way in to the bar the aircraft points at the end.</summary>
    internal static double OffTheWayInDeg(Flight flight) =>
        GeoMath.AbsBearingDifference(flight.Track[^1].HeadingDeg, flight.Leg.Back[^1].Edge.ArrivalBearing);
}
