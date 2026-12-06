using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-1301: bare <c>CROSS</c> clears the next uncleared hold short in route order, not in
/// <see cref="TaxiRoute.HoldShortPoints"/> list order. A hold short the controller adds while the aircraft is
/// taxiing is appended to the list, after the route's runway bars, so a list-order pick clears a runway crossing
/// the aircraft reaches later than the taxiway bar it was just given.
///
/// The rig is KOAK: a C700 at JSX1 cleared <c>RWY 30 TAXI C B W</c> (the route's first bar is the 28R crossing),
/// then <c>HS C</c>, whose bar lands on C ahead of 28R and is appended to the list.
/// </summary>
public class BareCrossRouteOrderTests(ITestOutputHelper output)
{
    private const string Callsign = "N1301BC";
    private const string Taxi = "RWY 30 TAXI C B W";

    [Fact]
    public void BareCross_ClearsTheEarlierTaxiwayHoldShort_NotTheRunwayBarBehindIt()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = groundData.GetLayout("OAK");
        if (layout is null)
        {
            output.WriteLine("SKIP: KOAK layout unavailable");
            return;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        AircraftState aircraft = KoakGroundSpawn.C700AtJsx1(engine, layout, Callsign);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "yaat-1301-bare-cross-route-order",
            ScenarioName = "Bare CROSS picks the next hold short in route order",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
            AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
        };

        CommandResult taxi = engine.SendCommand(Callsign, Taxi);
        Assert.True(taxi.Success, $"{Taxi} was rejected: {taxi.Message}");
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);

        HoldShortPoint bar28R = Assert.Single(
            route.HoldShortPoints,
            h => (h.Reason == HoldShortReason.RunwayCrossing) && (h.TargetName is { } name) && RunwayIdentifier.Parse(name).Contains("28R")
        );

        // The controller's hold short of C, added after the route was resolved: appended to HoldShortPoints, after the
        // route's runway bars, but reached before 28R.
        CommandResult hold = engine.SendCommand(Callsign, "HS C");
        Assert.True(hold.Success, hold.Message);
        HoldShortPoint barC = Assert.Single(route.HoldShortPoints, h => string.Equals(h.TargetName, "C", StringComparison.OrdinalIgnoreCase));
        int indexOfC = route.SegmentIndexAhead(barC.NodeId);
        int indexOf28R = route.SegmentIndexAhead(bar28R.NodeId);
        Assert.True(indexOfC < route.Segments.Count, "the hold short of C is on no segment ahead of the aircraft");
        Assert.True(indexOfC < indexOf28R, $"the hold short of C (segment {indexOfC}) must be reached before 28R (segment {indexOf28R})");
        Assert.True(
            route.HoldShortPoints.IndexOf(barC) > route.HoldShortPoints.IndexOf(bar28R),
            "precondition: the C bar is appended to the list after the 28R bar"
        );

        CommandResult cross = engine.SendCommand(Callsign, "CROSS");

        Assert.True(cross.Success, cross.Message);
        Assert.True(barC.IsCleared, "bare CROSS did not clear the hold short of C");
        Assert.False(bar28R.IsCleared, "bare CROSS cleared the 28R crossing bar, which the aircraft reaches after C");
    }
}
