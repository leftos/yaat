using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The stand a flight plan's remarks name is the one the arrival asks Ground for, when it can be had. Real layouts, sidecars and
/// navdata.
/// </summary>
public class ArrivalRemarkStandTests
{
    public ArrivalRemarkStandTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("UAL101", "B738", "41-12")]
    [InlineData("UAL101", "B738", "42-3")]
    [InlineData("EJA791", "CL30", "SIG5")]
    public void AParkingRemark_NamesTheStandTheArrivalAsksFor(string callsign, string type, string stand)
    {
        ShortFinalArrival.Spawned spawned = ShortFinalArrival.SpawnClearedToLand("SFO", "28L", type, callsign, 3)!;
        spawned.Aircraft.FlightPlan.ReplaceRemarks($"/V/ PARKING {stand}");
        AircraftState landed = AiTestFixture.TickUntil(spawned.Engine, callsign, ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase, 420);
        string? asked = ArrivalParkingPicker.Pick(landed, landed.Ground.Layout, [], 0, NavigationDatabase.Instance.AirportSidecars);
        Assert.Equal(stand, asked);
    }

    [Fact]
    public void TheArrivalsTaxiInRequest_NamesTheRemarkStand()
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa()!;
        ShortFinalArrival.Spawned spawned = ShortFinalArrival.SpawnClearedToLand("SFO", "28L", "B738", "UAL101", 3)!;
        spawned.Aircraft.FlightPlan.ReplaceRemarks("/V/ PARKING 41-12");
        SimScenarioState scenario = spawned.Engine.Scenario!;
        scenario.ArtccConfig = zoa;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = TestAiPositions.SfoGround(zoa).Identity;
        scenario.StudentPositionType = "GND";

        AircraftState aircraft = AiTestFixture.TickUntil(
            spawned.Engine,
            "UAL101",
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi },
            420
        );

        Assert.Equal("41-12", aircraft.PendingPilotRequest!.ParkingName);
        Assert.Contains("41-12", aircraft.PendingPilotRequest.LastPilotLine);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/V/ AUTO GENERATED")]
    public void NoParkingRemark_TheDrawAsBefore(string remarks)
    {
        AirportGroundLayout layout = Layout("SFO");
        AircraftState aircraft = Arrival("UAL101", "B738", remarks);
        AirportSidecarCatalog sidecars = NavigationDatabase.Instance.AirportSidecars;
        List<string> names =
        [
            .. layout
                .Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && !string.IsNullOrWhiteSpace(n.Name))
                .Select(n => n.Name!.Trim())
                .Where(n => !sidecars.GetNonGateParking(layout.AirportId).Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.Ordinal),
        ];

        string? expected = ArrivalParkingPicker.Pick("UAL101", names, new HashSet<string>(), 0, sidecars.GetGaOperators(layout.AirportId));

        Assert.Equal(expected, PickFor(aircraft, layout, [], 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AFreeRemarkStandOutsideTheOperatorsPool_IsAskedFor(int salt) =>
        Assert.Equal("SIG5", PickFor(Arrival("UAL101", "B738", "/V/ PARKING SIG5"), Layout("SFO"), [], salt));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ARemarkStandAnotherAircraftHolds_TheDraw(int salt)
    {
        AirportGroundLayout layout = Layout("SFO");
        string? drawn = PickFor(Arrival("UAL101", "B738", ""), layout, [Parked("41-12")], salt);

        Assert.Equal(drawn, PickFor(Arrival("UAL101", "B738", "/V/ PARKING 41-12"), layout, [Parked("41-12")], salt));
        Assert.NotEqual("41-12", drawn);
    }

    /// <summary>A stand the layout does not have, and SMF's sidecar lists 30 as a marker rather than a gate.</summary>
    [Theory]
    [InlineData("SFO", "Z99")]
    [InlineData("SMF", "30")]
    public void ARemarkNamingNoStandToAskFor_TheDraw(string airport, string stand)
    {
        AirportGroundLayout layout = Layout(airport);
        string? drawn = PickFor(Arrival("UAL101", "B738", ""), layout, [], 0);

        Assert.NotNull(drawn);
        Assert.Equal(drawn, PickFor(Arrival("UAL101", "B738", $"/V/ PARKING {stand}"), layout, [], 0));
    }

    [Fact]
    public void ARemarkStandNoTaxiRouteReaches_TheDraw()
    {
        AirportGroundLayout layout = Layout("DFW");
        GroundNode bar = layout.GetRunwayHoldShortNodes("18R").OrderBy(n => n.Id).First();
        string unreached = layout
            .Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.Name is not null))
            .Select(n => n.Name!)
            .Order(StringComparer.Ordinal)
            .First(name => !Reaches(layout, bar, name));
        AircraftState aircraft = Arrival("SWA1000", "B738", $"/V/ PARKING {unreached}");
        aircraft.Position = bar.Position;
        aircraft.IsOnGround = true;

        string? asked = PickFor(aircraft, layout, [], 0);

        Assert.NotNull(asked);
        Assert.NotEqual(unreached, asked);
        Assert.True(Reaches(layout, bar, asked), asked);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ARemarkArea_AFreeStandOfIt(int salt) =>
        Assert.StartsWith("SIG", PickFor(Arrival("UAL101", "B738", "/V/ PARKING SIGNATURE, 28L"), Layout("SFO"), [], salt));

    [Fact]
    public void ARemarkAreaWithEveryStandHeld_TheDraw()
    {
        AirportGroundLayout layout = Layout("SFO");
        List<AircraftState> held =
        [
            .. layout
                .Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.Name?.StartsWith("SIG", StringComparison.Ordinal) == true))
                .Select(n => Parked(n.Name!)),
        ];
        string? drawn = PickFor(Arrival("UAL101", "B738", ""), layout, held, 0);

        Assert.Equal(drawn, PickFor(Arrival("UAL101", "B738", "/V/ PARKING SIGNATURE, 28L"), layout, held, 0));
    }

    private static AirportGroundLayout Layout(string airport) => Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout(airport));

    private static AircraftState Arrival(string callsign, string type, string remarks)
    {
        var aircraft = new AircraftState { Callsign = callsign, AircraftType = type };
        aircraft.FlightPlan.ReplaceRemarks(remarks);
        return aircraft;
    }

    private static AircraftState Parked(string stand)
    {
        var parked = new AircraftState
        {
            Callsign = $"N{stand}",
            AircraftType = "B738",
            Ground = new AircraftGroundOps { ParkingSpot = stand },
            Phases = new PhaseList(),
        };
        parked.Phases.Add(new AtParkingPhase());
        return parked;
    }

    private static string? PickFor(AircraftState aircraft, AirportGroundLayout layout, IReadOnlyList<AircraftState> others, int salt) =>
        ArrivalParkingPicker.Pick(aircraft, layout, others, salt, NavigationDatabase.Instance.AirportSidecars);

    private static bool Reaches(AirportGroundLayout layout, GroundNode from, string stand)
    {
        AircraftCategory category = AircraftCategorization.Categorize("B738");
        WakeTurbulenceData.WakeClass wake = WakeTurbulenceData.WakeClassForType("B738", category);
        return TaxiPathfinder.FindRoute(layout, from.Id, layout.FindParkingByName(stand)!.Id, category, wake) is not null;
    }
}
