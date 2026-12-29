using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>A solo pilot told to go behind another aircraft names it in the read-back the engine queues.</summary>
public sealed class GiveWayReadbackE2ETests
{
    private const string Follower = "SWA123";
    private const string Traffic = "UAL456";

    public GiveWayReadbackE2ETests() => TestVnasData.EnsureInitialized();

    private static AircraftState OnTheRamp(string callsign, double latitude) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = new LatLon(latitude, -122.2190),
            TrueHeading = new TrueHeading(270),
            Altitude = 9,
            IndicatedAirspeed = 0,
            IsOnGround = true,
        };

    [Fact]
    public void BehindTaxi_QueuedReadbackNamesTheAirline()
    {
        var scenario = new SimScenarioState
        {
            ScenarioId = "test",
            ScenarioName = "Test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            SoloTrainingMode = true,
            PrimaryAirportId = "OAK",
            StudentPositionType = "GND",
        };
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = scenario };
        AircraftState follower = OnTheRamp(Follower, 37.7280);
        engine.World.AddAircraft(follower);
        engine.World.AddAircraft(OnTheRamp(Traffic, 37.7285));

        CommandResult result = engine.SendCommand(Follower, $"BEHIND {Traffic} TAXI B 28R");

        Assert.True(result.Success, result.Message);
        PilotTransmission readback = Assert.Single(follower.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
        Assert.StartsWith("behind the United, ", readback.Text, StringComparison.Ordinal);
    }
}
