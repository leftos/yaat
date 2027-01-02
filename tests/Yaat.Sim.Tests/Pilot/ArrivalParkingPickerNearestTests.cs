using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>The free parking stand with the shortest taxi route from where a pilot is. Real SFO and OAK layouts, navdata and sidecars.</summary>
public class ArrivalParkingPickerNearestTests(ITestOutputHelper output)
{
    [Fact]
    public void AnAirliner_GetsTheFreeStandOfItsPoolWithTheShortestRoute()
    {
        if (Sfo() is not { } ground)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("ArrivalParkingPicker", LogLevel.Debug).InitializeSimLog();
        var pilot = new AircraftState { Callsign = "SWA200", AircraftType = "B738" };

        NearestStand nearest = Assert.IsType<NearestStand>(Nearest(ground, pilot, []));

        Assert.Equal(Measured(ground, pilot, []), (nearest.Name, nearest.Route.TotalDistanceNm));
        Assert.Contains(nearest.Name, Pool(ground.Layout, pilot.Callsign));
        Assert.Equal(nearest.Name, nearest.Route.DestinationParking);
        Assert.Equal(ground.Layout.FindParkingByName(nearest.Name)!.Id, nearest.Route.Segments[^1].ToNodeId);
        output.WriteLine($"{nearest.Name}: {nearest.Route.TotalDistanceNm:F3} nm");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStandAnotherAircraftHoldsOrHeadsFor_IsPassedBy(bool headingThere)
    {
        if (Sfo() is not { } ground)
        {
            return;
        }

        var pilot = new AircraftState { Callsign = "SWA200", AircraftType = "B738" };
        NearestStand first = Assert.IsType<NearestStand>(Nearest(ground, pilot, []));
        AircraftState other = headingThere ? HeadingFor("UAL1", first.Route) : ParkedOn("UAL1", first.Name);

        NearestStand second = Assert.IsType<NearestStand>(Nearest(ground, pilot, [other]));

        Assert.NotEqual(first.Name, second.Name);
        Assert.Equal(Measured(ground, pilot, [first.Name]), (second.Name, second.Route.TotalDistanceNm));
    }

    [Fact]
    public void WithEveryStandOfThePoolTaken_ThereIsNone()
    {
        if (Sfo() is not { } ground)
        {
            return;
        }

        var pilot = new AircraftState { Callsign = "SWA200", AircraftType = "B738" };
        List<AircraftState> others = [.. Pool(ground.Layout, pilot.Callsign).Select((stand, i) => ParkedOn($"UAL{i}", stand))];

        Assert.Null(Nearest(ground, pilot, others));
    }

    [Fact]
    public void ARegistrationAtOak_GetsAStandOfTheGeneralAviationPool()
    {
        if (At("OAK", "28R", "E") is not { } ground)
        {
            return;
        }

        var pilot = new AircraftState { Callsign = "N123AB", AircraftType = "C172" };

        NearestStand nearest = Assert.IsType<NearestStand>(Nearest(ground, pilot, []));

        Assert.False(ArrivalParkingPicker.IsGateName(nearest.Name), nearest.Name);
        Assert.Equal(Measured(ground, pilot, []), (nearest.Name, nearest.Route.TotalDistanceNm));
        output.WriteLine($"{nearest.Name}: {nearest.Route.TotalDistanceNm:F3} nm");
    }

    private static NearestStand? Nearest(Ground ground, AircraftState pilot, IReadOnlyList<AircraftState> others) =>
        ArrivalParkingPicker.Nearest(pilot, ground.Layout, ground.Bar, others, NavigationDatabase.Instance.AirportSidecars);

    /// <summary>The shortest route to any stand of the pilot's pool but <paramref name="without"/>, every one of them searched.</summary>
    private static (string Name, double DistanceNm) Measured(Ground ground, AircraftState pilot, string[] without)
    {
        AircraftCategory category = AircraftCategorization.Categorize(pilot.AircraftType);
        WakeTurbulenceData.WakeClass wake = WakeTurbulenceData.WakeClassForType(pilot.AircraftType, category);
        return Pool(ground.Layout, pilot.Callsign)
            .Except(without)
            .Select(name => (Name: name, To: ground.Layout.FindParkingByName(name)!.Id))
            .Select(stand => (stand.Name, Route: TaxiPathfinder.FindRoute(ground.Layout, ground.Bar.Id, stand.To, category, wake)))
            .Where(stand => stand.Route is not null)
            .Select(stand => (stand.Name, stand.Route!.TotalDistanceNm))
            .OrderBy(stand => stand.TotalDistanceNm)
            .ThenBy(stand => stand.Name, StringComparer.Ordinal)
            .First();
    }

    private static IReadOnlyList<string> Pool(AirportGroundLayout layout, string callsign)
    {
        AirportSidecarCatalog sidecars = NavigationDatabase.Instance.AirportSidecars;
        IReadOnlySet<string> nonGate = sidecars.GetNonGateParking(layout.AirportId);
        List<string> names =
        [
            .. layout
                .Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.Name is { Length: > 0 }))
                .Select(n => n.Name!.Trim())
                .Where(n => !nonGate.Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal),
        ];
        return ArrivalParkingPicker.Candidates(callsign, names, sidecars.GetGaOperators(layout.AirportId));
    }

    private static AircraftState ParkedOn(string callsign, string stand)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Ground = new AircraftGroundOps { ParkingSpot = stand },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new AtParkingPhase());
        return aircraft;
    }

    private static AircraftState HeadingFor(string callsign, TaxiRoute route)
    {
        var aircraft = new AircraftState { Callsign = callsign, AircraftType = "B738" };
        aircraft.Ground.AssignedTaxiRoute = route;
        return aircraft;
    }

    private static Ground? Sfo() => At("SFO", "28R", "D");

    /// <summary>The layout and the bar of <paramref name="runway"/> on <paramref name="taxiway"/> to the right of it.</summary>
    private static Ground? At(string airport, string runway, string taxiway)
    {
        TestVnasData.EnsureInitialized();
        if (new TestAirportGroundData().GetLayout(airport) is not { } layout)
        {
            return null;
        }

        RunwayInfo own = NavigationDatabase.Instance.GetRunway(airport, runway)!;
        GroundNode bar = layout
            .GetRunwayHoldShortNodes(runway)
            .Single(node =>
                node.Edges.Exists(edge => edge.TaxiwayName == taxiway)
                && (GeoMath.SignedCrossTrackDistanceNm(node.Position, GateTraffic.PointAlong(own, 0), own.TrueHeading) > 0)
            );
        return new Ground(layout, bar);
    }

    private sealed record Ground(AirportGroundLayout Layout, GroundNode Bar);
}
