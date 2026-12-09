using System.Globalization;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests;

public class SimulationWorldTests
{
    private static AircraftState MakeAircraft(string callsign, string cid = "")
    {
        return new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Cid = cid,
        };
    }

    [Fact]
    public void AddAircraft_GeneratesCid_WhenEmpty()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState ac = MakeAircraft("AAL100");

        world.AddAircraft(ac);

        Assert.NotEmpty(ac.Cid);
        Assert.Equal(3, ac.Cid.Length);
    }

    [Fact]
    public void AddAircraft_PreservesCid_WhenProvided()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState ac = MakeAircraft("AAL100", cid: "500");

        world.AddAircraft(ac);

        Assert.Equal("500", ac.Cid);
    }

    [Fact]
    public void GetSnapshot_ReturnsShallowCopy()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        world.AddAircraft(MakeAircraft("AAL100"));

        List<AircraftState> snapshot = world.GetSnapshot();
        snapshot.Add(MakeAircraft("EXTRA1"));
        snapshot.RemoveAt(0);

        Assert.Single(world.GetSnapshot());
    }

    [Fact]
    public void GetSnapshot_ReturnsAllAircraft()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        world.AddAircraft(MakeAircraft("AAL100"));
        world.AddAircraft(MakeAircraft("UAL200"));
        world.AddAircraft(MakeAircraft("DAL300"));

        Assert.Equal(3, world.GetSnapshot().Count);
    }

    [Fact]
    public void RemoveAircraft_RemovesMatchingCallsign()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        world.AddAircraft(MakeAircraft("AAL100"));

        world.RemoveAircraft("AAL100");

        Assert.Empty(world.GetSnapshot());
    }

    [Fact]
    public void RemoveAircraft_NoMatch_DoesNothing()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        world.AddAircraft(MakeAircraft("AAL100"));

        world.RemoveAircraft("UAL200");

        Assert.Single(world.GetSnapshot());
    }

    [Fact]
    public void DrainAllWarnings_ReturnsAndClears()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState ac = MakeAircraft("AAL100");
        ac.PendingWarnings.Add("test warning");
        world.AddAircraft(ac);

        List<(string Callsign, string Warning)> first = world.DrainAllWarnings();
        List<(string Callsign, string Warning)> second = world.DrainAllWarnings();

        Assert.Single(first);
        Assert.Equal(("AAL100", "test warning"), first[0]);
        Assert.Empty(second);
    }

    [Fact]
    public void DrainAllNotifications_ReturnsAndClears()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState ac = MakeAircraft("UAL200");
        ac.PendingNotifications.Add("test notification");
        world.AddAircraft(ac);

        List<(string Callsign, string Notification)> first = world.DrainAllNotifications();
        List<(string Callsign, string Notification)> second = world.DrainAllNotifications();

        Assert.Single(first);
        Assert.Equal(("UAL200", "test notification"), first[0]);
        Assert.Empty(second);
    }

    [Fact]
    public void DrainAllApproachScores_ReturnsAndClears()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState ac = MakeAircraft("DAL300");
        ac.PendingApproachScores.Add(
            new ApproachScore
            {
                Callsign = "DAL300",
                AircraftType = "B738",
                ApproachId = "I28R",
                RunwayId = "28R",
                AirportCode = "OAK",
            }
        );
        world.AddAircraft(ac);

        List<ApproachScore> first = world.DrainAllApproachScores();
        List<ApproachScore> second = world.DrainAllApproachScores();

        Assert.Single(first);
        Assert.Equal("DAL300", first[0].Callsign);
        Assert.Empty(second);
    }

    [Fact]
    public void Clear_ReturnsCount_AndEmptiesWorld()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        world.AddAircraft(MakeAircraft("AAL100"));
        world.AddAircraft(MakeAircraft("UAL200"));
        world.AddAircraft(MakeAircraft("DAL300"));

        int count = world.Clear();

        Assert.Equal(3, count);
        Assert.Empty(world.GetSnapshot());
    }

    [Fact]
    public void Clear_SetsGroundLayoutToNull()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped()) { GroundLayout = new AirportGroundLayout { AirportId = "OAK" } };

        world.Clear();

        Assert.Null(world.GroundLayout);
    }

    [Fact]
    public void GenerateBeaconCode_AllDigitsOctal()
    {
        for (int i = 0; i < 100; i++)
        {
            uint code = SimulationWorld.GenerateBeaconCode(Random.Shared);
            string digits = code.ToString(CultureInfo.InvariantCulture);
            foreach (char digit in digits)
            {
                Assert.True(digit >= '0' && digit <= '7', $"Non-octal digit '{digit}' in beacon code {code}");
            }
        }
    }

    [Fact]
    public void GenerateBeaconCode_NeverReturnsReservedOrNonDiscreteCode()
    {
        // Fixed seed for reproducibility. 50k draws reliably surface an xy00 block
        // code (~1.6% of raw octal draws) and occasionally 7777 — so the old,
        // unfiltered generator fails this within the first few hundred draws.
        var rng = new Random(0);
        for (int i = 0; i < 50_000; i++)
        {
            uint code = SimulationWorld.GenerateBeaconCode(rng);
            Assert.True(
                BeaconCodePool.IsAssignableCode(code),
                $"Generated non-assignable beacon code {code:D4} on draw {i} (reserved SPC, conspicuity, military, or non-discrete block code)"
            );
        }
    }

    [Theory]
    [InlineData(7500u, false)] // hijack SPC
    [InlineData(7600u, false)] // lost-comms SPC
    [InlineData(7700u, false)] // emergency SPC
    [InlineData(7400u, false)] // lost-link SPC
    [InlineData(1200u, false)] // VFR conspicuity (block)
    [InlineData(0u, false)] // 0000
    [InlineData(4600u, false)] // arbitrary xy00 block code
    [InlineData(7777u, false)] // military interceptor
    [InlineData(7540u, false)] // discrete, but inside the withheld 7500-7777 SPC block
    [InlineData(7601u, false)] // discrete radio-failure series — still raises the RF indicator
    [InlineData(1202u, false)] // monitored VFR conspicuity code (gliders)
    [InlineData(301u, true)] // 0301 discrete
    [InlineData(7355u, true)] // discrete, below the withheld block
    public void IsAssignableBeaconCode_ClassifiesCodes(uint code, bool expected) => Assert.Equal(expected, BeaconCodePool.IsAssignableCode(code));

    [Fact]
    public void Tick_CallsPreTick()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        world.AddAircraft(MakeAircraft("AAL100"));

        var invokedCallsigns = new List<string>();
        world.Tick(1.0, 0, (ac, _) => invokedCallsigns.Add(ac.Callsign));

        Assert.Contains("AAL100", invokedCallsigns);
    }
}
