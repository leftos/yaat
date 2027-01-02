using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Tests;

// Covers GroundViewModel.FinishDrawRoute: the ground "draw route" tool must commit the
// FULL ordered node sequence of the previewed route, not just the clicked waypoints, so
// the server reproduces exactly what the user drew instead of re-routing onto a parallel
// taxiway. It must also append the @parking / $spot token when the drawn route ends inside
// a stand, so the aircraft actually parks. Reproduces the OAK draw-tool fidelity bug where
// drawing W-V-T taxied W-U-T and drawing into parking skipped the turn.
public class GroundViewModelDrawRouteTests
{
    public GroundViewModelDrawRouteTests() => Yaat.Sim.Testing.TestVnasData.EnsureInitialized();

    private const double Lat0 = 37.620;
    private const double Lon0 = -122.380;

    [Fact]
    public void FinishDrawRoute_EmitsEveryNode_NotJustClickedWaypoints()
    {
        GroundViewModel vm = MakeViewModel();
        vm.SetLayoutForTesting(LinearLayout());
        AircraftModel ac = MakeAircraft(Lat0, Lon0);

        vm.StartDrawRoute(ac);
        // Click only the far node 3; node 2 is an UN-clicked intermediate on the path.
        Assert.True(vm.AddDrawWaypoint(3));
        (TaxiRoute Route, string NodeRefPath, TaxiSpotDestination? Spot)? result = vm.FinishDrawRoute();

        Assert.NotNull(result);
        // Dense: the command carries the intermediate node 2, not just the clicked node 3.
        Assert.Equal("#2 #3", result!.Value.NodeRefPath);
        Assert.Null(result.Value.Spot);
    }

    [Fact]
    public void FinishDrawRoute_ParkingTerminus_AppendsAtToken()
    {
        GroundViewModel vm = MakeViewModel();
        vm.SetLayoutForTesting(LinearLayout());
        AircraftModel ac = MakeAircraft(Lat0, Lon0);

        vm.StartDrawRoute(ac);
        Assert.True(vm.AddDrawWaypoint(3));
        Assert.True(vm.AddDrawWaypoint(4)); // node 4 = Parking "8B"
        (TaxiRoute Route, string NodeRefPath, TaxiSpotDestination? Spot)? result = vm.FinishDrawRoute();

        Assert.NotNull(result);
        Assert.Equal("#2 #3 #4", result!.Value.NodeRefPath);
        Assert.NotNull(result.Value.Spot);
        Assert.Equal("@8B", result.Value.Spot!.Token);
    }

    [Fact]
    public void BuildDrawRouteCopyCommand_MidTaxiwayEndpoint_UsesReadableNamePlusTerminalPin()
    {
        GroundViewModel vm = MakeViewModel();
        vm.SetLayoutForTesting(LinearLayout());
        AircraftModel ac = MakeAircraft(Lat0, Lon0);

        vm.StartDrawRoute(ac);
        Assert.True(vm.AddDrawWaypoint(3)); // mid-taxiway intersection, no stand
        (TaxiRoute Route, string NodeRefPath, TaxiSpotDestination? Spot)? result = vm.FinishDrawRoute();
        Assert.NotNull(result);

        (TaxiRoute? route, string _, TaxiSpotDestination? spot) = result!.Value;
        Assert.Null(spot);
        string command = GroundViewModel.BuildDrawRouteCopyCommand(route, spot);

        // Readable taxiway name (not the dense "#2 #3"), pinned at the drawn endpoint node so the
        // aircraft stops where it was drawn instead of running to the end of taxiway V.
        Assert.Equal("TAXI V #3", command);
    }

    [Fact]
    public void BuildDrawRouteCopyCommand_ParkingEndpoint_UsesTokenNotNodeRef()
    {
        GroundViewModel vm = MakeViewModel();
        vm.SetLayoutForTesting(LinearLayout());
        AircraftModel ac = MakeAircraft(Lat0, Lon0);

        vm.StartDrawRoute(ac);
        Assert.True(vm.AddDrawWaypoint(3));
        Assert.True(vm.AddDrawWaypoint(4)); // node 4 = Parking "8B"
        (TaxiRoute Route, string NodeRefPath, TaxiSpotDestination? Spot)? result = vm.FinishDrawRoute();
        Assert.NotNull(result);

        (TaxiRoute? route, string _, TaxiSpotDestination? spot) = result!.Value;
        string command = GroundViewModel.BuildDrawRouteCopyCommand(route, spot);

        // The @parking token pins the stop, so no terminal node-ref is appended.
        Assert.Equal("TAXI V @8B", command);
        Assert.DoesNotContain('#', command);
    }

    [Fact]
    public void FinishDrawRoute_SpotTerminus_AppendsDollarToken()
    {
        GroundViewModel vm = MakeViewModel();
        vm.SetLayoutForTesting(SpotLayout());
        AircraftModel ac = MakeAircraft(Lat0, Lon0);

        vm.StartDrawRoute(ac);
        Assert.True(vm.AddDrawWaypoint(3)); // node 3 = Spot "7"
        (TaxiRoute Route, string NodeRefPath, TaxiSpotDestination? Spot)? result = vm.FinishDrawRoute();

        Assert.NotNull(result);
        Assert.NotNull(result!.Value.Spot);
        Assert.Equal("$7", result.Value.Spot!.Token);
    }

    private static GroundViewModel MakeViewModel()
    {
        var connection = new ServerConnection();
        return new GroundViewModel(connection, sendCommand: (_, _, _) => Task.CompletedTask, onSelectionChanged: null, preferences: null)
        {
            RoomActiveRunways = () => new Dictionary<string, IReadOnlyList<string>>(),
            SessionAutoCrossRunwayMode = () => AutoCrossRunwayMode.Off,
        };
    }

    private static AircraftModel MakeAircraft(double lat, double lon) => new() { Callsign = "TST123", Position = new LatLon(lat, lon) };

    // Linear chain 1-2-3 on taxiway V, then parking node 4 ("8B") via a RAMP edge.
    private static GroundLayoutDto LinearLayout() =>
        new(
            "TST",
            [
                new GroundNodeDto(1, Lat0, Lon0, "TaxiwayIntersection", null, null, null, null),
                new GroundNodeDto(2, Lat0 + 0.001, Lon0, "TaxiwayIntersection", null, null, null, null),
                new GroundNodeDto(3, Lat0 + 0.002, Lon0, "TaxiwayIntersection", null, null, null, null),
                new GroundNodeDto(4, Lat0 + 0.003, Lon0, "Parking", "8B", null, null, null),
            ],
            [new GroundEdgeDto(1, 2, "V", 0.06, null), new GroundEdgeDto(2, 3, "V", 0.06, null), new GroundEdgeDto(3, 4, "RAMP", 0.06, null)],
            null,
            null,
            null,
            IsRunwaysOnly: false
        );

    // Linear chain 1-2 on taxiway V, then spot node 3 ("7") via a RAMP edge.
    private static GroundLayoutDto SpotLayout() =>
        new(
            "TST",
            [
                new GroundNodeDto(1, Lat0, Lon0, "TaxiwayIntersection", null, null, null, null),
                new GroundNodeDto(2, Lat0 + 0.001, Lon0, "TaxiwayIntersection", null, null, null, null),
                new GroundNodeDto(3, Lat0 + 0.002, Lon0, "Spot", "7", null, null, null),
            ],
            [new GroundEdgeDto(1, 2, "V", 0.06, null), new GroundEdgeDto(2, 3, "RAMP", 0.06, null)],
            null,
            null,
            null,
            IsRunwaysOnly: false
        );
}
