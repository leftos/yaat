using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// Brief 4 (GroundCommandHandler) fixtures: every aircraft sits on a committed SFO or OAK layout at a node resolved by name or
/// from a real graph edge, never on synthetic nodes. Each fixture leaves the aircraft in the phase and state its command expects,
/// so the agreement row dispatches the command and compares its RSP with the pilot's Terminal readback.
/// </summary>
public partial class ReadbackAgreementTests
{
    private static AirportGroundLayout Sfo() =>
        new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("SFO layout not committed");

    private static AirportGroundLayout Oak() =>
        new TestAirportGroundData().GetLayout("OAK") ?? throw new InvalidOperationException("OAK layout not committed");

    /// <summary>The airport code the aircraft's flight plan departs from, from the layout it stands on.</summary>
    private static string DepartureFor(AirportGroundLayout layout) => layout.AirportId.StartsWith('K') ? layout.AirportId : $"K{layout.AirportId}";

    /// <summary>A B738 on the ground at <paramref name="position"/>, facing <paramref name="heading"/>, at <paramref name="speedKts"/>.</summary>
    private static AircraftState GroundAircraft(AirportGroundLayout layout, LatLon position, TrueHeading heading, double speedKts)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N98W",
            AircraftType = "B738",
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 6,
            IndicatedAirspeed = speedKts,
            IsOnGround = true,
            Position = position,
            FlightPlan = new AircraftFlightPlan { Departure = DepartureFor(layout) },
            Phases = new PhaseList(),
        };
        aircraft.Ground.Layout = layout;
        return aircraft;
    }

    private static AircraftState OnGround(AirportGroundLayout layout, GroundNode at, double speedKts) =>
        GroundAircraft(layout, at.Position, new TrueHeading(180), speedKts);

    private static void StartTaxiing(AircraftState aircraft)
    {
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new TaxiingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, aircraft.Ground.Layout));
    }

    /// <summary>The first real SFO edge on <paramref name="taxiway"/> whose endpoints are not runway hold-short bars.</summary>
    private static GroundEdge EdgeOn(AirportGroundLayout layout, string taxiway) =>
        layout.Edges.First(edge =>
            string.Equals(edge.TaxiwayName, taxiway, StringComparison.OrdinalIgnoreCase)
            && edge.Nodes.All(static node => node.Type != GroundNodeType.RunwayHoldShort)
        );

    private static TaxiRouteSegment SegmentInto(GroundNode from, GroundNode to, IGroundEdge edge) =>
        new() { TaxiwayName = edge.TaxiwayName, Edge = edge.Directed(from, to) };

    /// <summary>A route of one real edge ending at <paramref name="to"/>, carrying <paramref name="bar"/> or no hold short.</summary>
    private static TaxiRoute RouteInto(GroundNode from, GroundNode to, IGroundEdge edge, HoldShortPoint? bar) =>
        new()
        {
            Segments = [SegmentInto(from, to, edge)],
            HoldShortPoints = bar is null ? [] : [bar],
            CurrentSegmentIndex = 0,
        };

    private static HoldShortPoint BarAt(GroundNode node, HoldShortReason reason, string target) =>
        new()
        {
            NodeId = node.Id,
            Reason = reason,
            TargetName = target,
        };

    /// <summary>Rolling on taxiway B with an uncleared explicit hold-short of B at the route's last node.</summary>
    private static AgreementFixture RollingWithTaxiwayBar()
    {
        AirportGroundLayout layout = Sfo();
        GroundEdge edge = EdgeOn(layout, "B");
        AircraftState aircraft = OnGround(layout, edge.Nodes[0], 0);
        HoldShortPoint bar = BarAt(edge.Nodes[1], HoldShortReason.ExplicitHoldShort, edge.TaxiwayName);
        aircraft.Ground.AssignedTaxiRoute = RouteInto(edge.Nodes[0], edge.Nodes[1], edge, bar);
        StartTaxiing(aircraft);
        return Ground(aircraft, layout);
    }

    /// <summary>Rolling on taxiway B with an uncleared spot hold-short at the route's last node.</summary>
    private static AgreementFixture RollingWithSpotBar()
    {
        AirportGroundLayout layout = Sfo();
        GroundEdge edge = EdgeOn(layout, "B");
        AircraftState aircraft = OnGround(layout, edge.Nodes[0], 0);
        HoldShortPoint bar = BarAt(edge.Nodes[1], HoldShortReason.ExplicitHoldShort, "$17");
        aircraft.Ground.AssignedTaxiRoute = RouteInto(edge.Nodes[0], edge.Nodes[1], edge, bar);
        StartTaxiing(aircraft);
        return Ground(aircraft, layout);
    }

    /// <summary>Taxiing on B, stopped by a plain HOLD it is about to be released from.</summary>
    private static AgreementFixture HeldOnTaxiwayB()
    {
        AirportGroundLayout layout = Sfo();
        GroundEdge edge = EdgeOn(layout, "B");
        AircraftState aircraft = OnGround(layout, edge.Nodes[0], 0);
        StartTaxiing(aircraft);
        aircraft.Ground.Hold = HoldDirective.HoldPosition;
        return Ground(aircraft, layout);
    }

    /// <summary>Taxiing on B, capped to a crawl by the ground conflict detector — the stall a bare RES breaks.</summary>
    private static AgreementFixture DetectorStalledOnTaxiwayB()
    {
        AirportGroundLayout layout = Sfo();
        GroundEdge edge = EdgeOn(layout, "B");
        AircraftState aircraft = OnGround(layout, edge.Nodes[0], 0);
        StartTaxiing(aircraft);
        aircraft.Ground.SpeedLimit = 5.0;
        return Ground(aircraft, layout);
    }

    /// <summary>Taxiing on B with an assigned route, in the HOLD, so the position message names the taxiway.</summary>
    private static AgreementFixture TaxiingOnTaxiwayB()
    {
        AirportGroundLayout layout = Sfo();
        GroundEdge edge = EdgeOn(layout, "B");
        AircraftState aircraft = OnGround(layout, edge.Nodes[0], 0);
        aircraft.Ground.AssignedTaxiRoute = RouteInto(edge.Nodes[0], edge.Nodes[1], edge, null);
        StartTaxiing(aircraft);
        aircraft.Ground.CurrentTaxiway = edge.TaxiwayName;
        return Ground(aircraft, layout);
    }

    /// <summary>The first real SFO hold-short bar of <paramref name="runway"/>, with an edge that leads into it from off the runway.</summary>
    private static (GroundNode Bar, GroundNode From, IGroundEdge Edge) SfoBar(string runway)
    {
        AirportGroundLayout layout = Sfo();
        foreach (GroundNode bar in layout.GetRunwayHoldShortNodes(runway))
        {
            IGroundEdge? edge = bar.Edges.FirstOrDefault(static e =>
                !e.IsRunwayCenterline && !e.TaxiwayName.Contains(":link", StringComparison.OrdinalIgnoreCase)
            );
            if (edge is not null)
            {
                return (bar, edge.OtherNode(bar), edge);
            }
        }

        throw new InvalidOperationException($"SFO has no {runway} hold-short bar with a taxiway edge");
    }

    /// <summary>Rolling into a real SFO runway bar whose route target is <paramref name="target"/>, so a CROSS pre-clears it.</summary>
    private static AgreementFixture RollingIntoRunwayBar(string runway, string target)
    {
        AirportGroundLayout layout = Sfo();
        (GroundNode bar, GroundNode from, IGroundEdge edge) = SfoBar(runway);
        AircraftState aircraft = OnGround(layout, from, 0);
        HoldShortPoint crossing = BarAt(bar, HoldShortReason.RunwayCrossing, target);
        aircraft.Ground.AssignedTaxiRoute = RouteInto(from, bar, edge, crossing);
        StartTaxiing(aircraft);
        return Ground(aircraft, layout);
    }

    /// <summary>Rolling into SFO's 28R bar with the crossing still uncleared, so a CROSS pre-clears it.</summary>
    private static AgreementFixture RollingInto28RBar() => RollingIntoRunwayBar("28R", "28R");

    /// <summary>Rolling into a single-digit runway bar (SFO 01L), so the echo renders "runway 1L".</summary>
    private static AgreementFixture RollingIntoSingleDigitBar() => RollingIntoRunwayBar("01L", "1L");

    /// <summary>Rolling into SFO's 28R bar, holding its runway as an explicit hold-short the aircraft can make.</summary>
    private static AgreementFixture RollingIntoHoldShort28R()
    {
        AirportGroundLayout layout = Sfo();
        (GroundNode bar, GroundNode from, IGroundEdge edge) = SfoBar("28R");
        AircraftState aircraft = OnGround(layout, from, 0);
        HoldShortPoint hold = BarAt(bar, HoldShortReason.ExplicitHoldShort, "28R");
        aircraft.Ground.AssignedTaxiRoute = RouteInto(from, bar, edge, hold);
        StartTaxiing(aircraft);
        return Ground(aircraft, layout);
    }

    /// <summary>Rolling fast into SFO's 28R bar: inside its stopping distance, so the hold-short is unmakeable.</summary>
    private static AgreementFixture RacingIntoHoldShort28R()
    {
        AirportGroundLayout layout = Sfo();
        (GroundNode bar, GroundNode from, IGroundEdge edge) = SfoBar("28R");
        AircraftState aircraft = OnGround(layout, from, 120);
        HoldShortPoint crossing = BarAt(bar, HoldShortReason.RunwayCrossing, "28R");
        aircraft.Ground.AssignedTaxiRoute = RouteInto(from, bar, edge, crossing);
        StartTaxiing(aircraft);
        return Ground(aircraft, layout);
    }

    /// <summary>A B738 on SFO 28R's centreline in a started LandingPhase rollout, no taxiing phase inserted before it.</summary>
    private static AgreementFixture OnSfoRollout()
    {
        AirportGroundLayout layout = Sfo();
        RunwayInfo runway = TestVnasData.NavigationDb?.GetRunway("KSFO", "28R") ?? throw new InvalidOperationException("KSFO 28R not found");
        (double lat, double lon) = GeoMath.ProjectPoint(runway.ThresholdLatitude, runway.ThresholdLongitude, runway.TrueHeading, 0.25);
        AircraftState aircraft = GroundAircraft(layout, new LatLon(lat, lon), runway.TrueHeading, 80);
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        return Ground(aircraft, layout);
    }

    /// <summary>A B738 on SFO 28R held after a LAHSO stop, its landing still pending, so an EXIT is stored.</summary>
    private static AgreementFixture HeldAfterLahsoOnSfo()
    {
        AirportGroundLayout layout = Sfo();
        RunwayInfo runway = TestVnasData.NavigationDb?.GetRunway("KSFO", "28R") ?? throw new InvalidOperationException("KSFO 28R not found");
        (double lat, double lon) = GeoMath.ProjectPoint(runway.ThresholdLatitude, runway.ThresholdLongitude, runway.TrueHeading, 0.25);
        AircraftState aircraft = GroundAircraft(layout, new LatLon(lat, lon), runway.TrueHeading, 0);
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Phases.Add(new RunwayHoldingPhase("01L"));
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        return Ground(aircraft, layout);
    }

    /// <summary>An EC35 helicopter on the OAK field at the 28L threshold, ready for an air taxi to 28L.</summary>
    private static AgreementFixture HelicopterAtOak()
    {
        AirportGroundLayout layout = Oak();
        RunwayInfo runway = TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        GroundNode at =
            layout.Nodes.Values.Where(static n => n.Edges.Count > 0).MinBy(n => GeoMath.DistanceNm(n.Position, threshold))
            ?? throw new InvalidOperationException("OAK layout has no connected node");
        AircraftState aircraft = OnGround(layout, at, 0);
        aircraft.AircraftType = "EC35";
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        return Ground(aircraft, layout);
    }

    private static AgreementFixture Ground(AircraftState aircraft, AirportGroundLayout layout) =>
        new(aircraft, ActiveRunways.Empty, TestDispatch.Context(Random.Shared, groundLayout: layout));
}
