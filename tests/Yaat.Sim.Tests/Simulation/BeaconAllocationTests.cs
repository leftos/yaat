using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Which beacon codes a session gives: at random from the banks of the student's facility (<see cref="BeaconAllocation.Banked"/>),
/// or in order, as every recording made before the switch replays (<see cref="BeaconAllocation.Sequential"/>).
/// </summary>
public sealed class BeaconAllocationTests
{
    private const int Seed = 4747;
    private const string Filed = "AAL100";
    private const string ColdCall = "N655EX";
    private static readonly DateTime SessionStartUtc = new(2026, 9, 30, 0, 0, 0, DateTimeKind.Utc);

    public BeaconAllocationTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static string Aircraft(string callsign, string flightplan) =>
        $$"""
            {
              "id": "{{callsign}}", "aircraftId": "{{callsign}}", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates", "coordinates": { "lat": 37.8, "lon": -122.3 }, "altitude": 5000, "heading": 270, "speed": 250
              },
              {{flightplan}}
              "presetCommands": [], "spawnDelay": 0, "airportId": "OAK"
            }
            """;

    private static string Plan(string rules, string departure, string destination) =>
        $$"""
            "flightplan": {
              "rules": "{{rules}}", "departure": "{{departure}}", "destination": "{{destination}}", "cruiseAltitude": 5000,
              "cruiseSpeed": 250, "route": "", "remarks": "", "aircraftType": "B738"
            },
            """;

    private static string Scenario(params string[] aircraft) =>
        $$"""
            { "name": "Beacon codes", "artccId": "ZOA", "primaryAirportId": "OAK", "aircraft": [ {{string.Join(',', aircraft)}} ] }
            """;

    private static string FiledAndColdCall() => Scenario(Aircraft(Filed, Plan("IFR", "KSFO", "KLAX")), Aircraft(ColdCall, ""));

    private static SimulationEngine NewEngine() => new(new TestAirportGroundData(), PushPlanStore.CreateShipped());

    private static SimulationEngine Load(string scenarioJson, ArtccConfigRoot? config, string? facilityId, BeaconAllocation allocation)
    {
        SimulationEngine engine = NewEngine();
        LoadInto(engine, scenarioJson, config, facilityId, allocation);
        return engine;
    }

    private static void LoadInto(
        SimulationEngine engine,
        string scenarioJson,
        ArtccConfigRoot? config,
        string? facilityId,
        BeaconAllocation allocation
    ) =>
        engine.LoadScenario(
            scenarioJson,
            Seed,
            SessionStartUtc,
            scenario =>
            {
                scenario.ArtccConfig = config;
                scenario.StudentPosition = facilityId is null
                    ? null
                    : new TrackOwner($"{facilityId}_STU", facilityId, null, null, TrackOwnerType.Other);
                scenario.BeaconAllocation = allocation;
            }
        );

    private static ArtccConfigRoot Zoa() => TestArtccConfig.LoadZoa()!;

    private static uint AssignedCode(SimulationEngine engine, string callsign) => engine.FindAircraft(callsign)!.Transponder.AssignedCode;

    private static uint[] Recycle(SimulationEngine engine, int count) =>
        [.. Enumerable.Range(0, count).Select(_ => engine.RequestNewBeaconCode(Filed, null, null))];

    private static string SnapshotJson(SimulationEngine engine) => JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);

    private static StateSnapshotDto Parse(string json) => JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!;

    [Theory]
    [InlineData("ZOA", "IFR", "KSFO", "KLAX", 3201, 3277)]
    [InlineData("ZOA", "IFR", "KLAX", "KSFO", 4201, 4277)]
    [InlineData("ZOA", "IFR", "KSFO", "KSMF", 4201, 4277)]
    [InlineData("ZOA", "IFR", "KSEA", "KLAX", 3201, 3277)]
    [InlineData("ZOA", "IFR", "KSEA", "KLHM", 4201, 4277)]
    [InlineData("ZOA", "IFR", "KSEA", "KMCE", 4201, 4277)]
    [InlineData("ZOA", "IFR", "KSFO", "", 3201, 3277)]
    [InlineData("ZOA", "VFR", "KOAK", "KSMF", 4201, 4277)]
    [InlineData("ZOA", "VFR", "KOAK", "KLAX", 3201, 3277)]
    [InlineData("NCT", "IFR", "KSFO", "KLAX", 4601, 4677)]
    [InlineData("NCT", "VFR", "KOAK", "KSMF", 301, 377)]
    [InlineData("SFO", "IFR", "KSFO", "KLAX", 4601, 4677)]
    [InlineData("SFO", "VFR", "KOAK", "KSMF", 301, 377)]
    [InlineData("FAT", "IFR", "KFAT", "KLAX", 401, 436)]
    [InlineData("FAT", "VFR", "KFAT", "KLAX", 101, 160)]
    [InlineData("NFL", "IFR", "KNFL", "KLAX", 3201, 3277)]
    [InlineData(null, "IFR", "KSFO", "KLAX", 3201, 3277)]
    [InlineData(null, "IFR", "KLAX", "KSFO", 4201, 4277)]
    public void Banked_TakesTheCodeFromTheBanksOfTheStudentsFacility(
        string? facilityId,
        string rules,
        string departure,
        string destination,
        int start,
        int end
    )
    {
        string scenario = Scenario(Aircraft(Filed, Plan(rules, departure, destination)));

        SimulationEngine engine = Load(scenario, Zoa(), facilityId, BeaconAllocation.Banked);

        Assert.InRange(AssignedCode(engine, Filed), (uint)start, (uint)end);
    }

    /// <summary>ZOA's own ERAM list is empty, so the config here is a copy with one airport outside the ARTCC on it.</summary>
    [Fact]
    public void Banked_DestinationOnTheEramInternalAirportsList_TakesAnInternalCode()
    {
        ArtccConfigRoot config = JsonSerializer.Deserialize<ArtccConfigRoot>(
            JsonSerializer.Serialize(Zoa(), RecordingJsonOptions.Default),
            RecordingJsonOptions.Default
        )!;
        config.Facility.EramConfiguration!.InternalAirports = ["LAX"];
        string scenario = Scenario(Aircraft(Filed, Plan("IFR", "KSEA", "KLAX")));

        SimulationEngine engine = Load(scenario, config, "ZOA", BeaconAllocation.Banked);

        Assert.InRange(AssignedCode(engine, Filed), 4201u, 4277u);
    }

    [Fact]
    public void Banked_WithNoArtccConfig_GivesCodesInOrder()
    {
        SimulationEngine engine = Load(FiledAndColdCall(), null, "ZOA", BeaconAllocation.Banked);

        Assert.Equal(1u, AssignedCode(engine, Filed));
    }

    [Fact]
    public void Banked_StudentFacilityOutsideTheArtcc_GivesCodesInOrder()
    {
        SimulationEngine engine = Load(FiledAndColdCall(), Zoa(), "ZLA", BeaconAllocation.Banked);

        Assert.Equal(1u, AssignedCode(engine, Filed));
    }

    [Fact]
    public void Sequential_LoadInTheSim_GivesCodesInOrderWhateverTheBanks()
    {
        SimulationEngine engine = Load(FiledAndColdCall(), Zoa(), "NCT", BeaconAllocation.Sequential);

        Assert.Equal(1u, AssignedCode(engine, Filed));
    }

    [Fact]
    public void Sequential_LoadAfterABankedOne_GivesCodesInOrder()
    {
        SimulationEngine engine = Load(FiledAndColdCall(), Zoa(), "ZOA", BeaconAllocation.Banked);

        LoadInto(engine, FiledAndColdCall(), Zoa(), "ZOA", BeaconAllocation.Sequential);

        Assert.Equal(1u, AssignedCode(engine, Filed));
    }

    /// <summary>What a host that configures the pool itself gets for a session recorded before the switch.</summary>
    [Theory]
    [InlineData("NCT", 4601u, 4602u)]
    [InlineData("SFO", 1u, 2u)]
    [InlineData("ZOA", 1u, 2u)]
    [InlineData(null, 1u, 2u)]
    public void Sequential_Configured_GivesTheStudentsOwnStarsBanksInOrder(string? facilityId, uint first, uint second)
    {
        SimulationEngine engine = Load(Scenario(), Zoa(), facilityId, BeaconAllocation.Sequential);

        engine.ConfigureBeaconCodes();

        var flight = new BeaconFlight(false, "KLAX");
        Assert.Equal([first, second], [engine.BeaconCodePool.AssignCode(flight), engine.BeaconCodePool.AssignCode(flight)]);
    }

    [Fact]
    public void Banked_TakesNothingFromTheWorldsRandomStream()
    {
        SimulationEngine banked = Load(FiledAndColdCall(), Zoa(), "ZOA", BeaconAllocation.Banked);
        SimulationEngine sequential = Load(FiledAndColdCall(), Zoa(), "ZOA", BeaconAllocation.Sequential);

        Assert.Equal(sequential.World.Rng.GetState(), banked.World.Rng.GetState());
    }

    [Theory]
    [InlineData("IFR", "KSMF", 4201, 4277)]
    [InlineData("VFR", "KLAX", 3201, 3277)]
    public void FiledPlan_TakesItsCodeByTheDestinationFiled(string rules, string destination, int start, int end)
    {
        SimulationEngine engine = Load(FiledAndColdCall(), Zoa(), "ZOA", BeaconAllocation.Banked);

        Assert.True(engine.AmendFlightPlan(ColdCall, new FlightPlanAmendment(false, "B738", FlightRules: rules, Destination: destination)).Success);

        Assert.InRange(AssignedCode(engine, ColdCall), (uint)start, (uint)end);
    }

    [Fact]
    public void RecycledCode_FollowsTheDestinationAsAmended()
    {
        SimulationEngine engine = Load(FiledAndColdCall(), Zoa(), "ZOA", BeaconAllocation.Banked);
        Assert.True(engine.AmendFlightPlan(Filed, new FlightPlanAmendment(false, Destination: "KSFO")).Success);

        Assert.InRange(Recycle(engine, 1)[0], 4201u, 4277u);
    }

    /// <summary>
    /// A recording holds its refused ADDs and runs them again, so in order the later filing keeps the code it had. At random the
    /// refused ADD leaves the stream alone.
    /// </summary>
    [Theory]
    [InlineData(BeaconAllocation.Sequential)]
    [InlineData(BeaconAllocation.Banked)]
    public void RefusedAddBetweenTwoFilings_MovesTheLaterCodeOnlyInOrder(BeaconAllocation allocation)
    {
        uint[] withRefusal = CodesOfTwoFilings(allocation, "ZOA", refusedAdd: true);
        uint[] without = CodesOfTwoFilings(allocation, "ZOA", refusedAdd: false);

        Assert.Equal(withRefusal[0], without[0]);
        if (allocation == BeaconAllocation.Sequential)
        {
            Assert.Equal([1u, 3u], withRefusal);
            Assert.Equal([1u, 2u], without);
        }
        else
        {
            Assert.Equal(without, withRefusal);
        }
    }

    /// <summary>A student facility outside the ARTCC has no banks, so even a Banked session gives its codes in order.</summary>
    [Theory]
    [InlineData(BeaconAllocation.Sequential, 3u)]
    [InlineData(BeaconAllocation.Banked, 2u)]
    public void RefusedAddInASessionWithoutBanks_UsesUpACodeOnlyInASequentialOne(BeaconAllocation allocation, uint second) =>
        Assert.Equal([1u, second], CodesOfTwoFilings(allocation, "ZLA", refusedAdd: true));

    private static uint[] CodesOfTwoFilings(BeaconAllocation allocation, string facilityId, bool refusedAdd)
    {
        SimulationEngine engine = Load(Scenario(Aircraft(ColdCall, ""), Aircraft("N12345", "")), Zoa(), facilityId, allocation);
        var plan = new FlightPlanAmendment(false, "B738", FlightRules: "IFR", Destination: "KLAX");
        Assert.True(engine.AmendFlightPlan(ColdCall, plan).Success);
        if (refusedAdd)
        {
            Assert.Null(engine.AddAircraft("I L J @ZZ99", recorded: null, checksNavaidCapability: false).Aircraft);
        }

        Assert.True(engine.AmendFlightPlan("N12345", plan).Success);
        return [AssignedCode(engine, ColdCall), AssignedCode(engine, "N12345")];
    }

    /// <summary>
    /// A rewind reloads on the session's own switch; a checkpoint restore reloads on the default one and takes the session's from
    /// the snapshot. Both go on with the codes the live session gave.
    /// </summary>
    [Theory]
    [InlineData(BeaconAllocation.Banked)]
    [InlineData(BeaconAllocation.Sequential)]
    public void RestoredSession_GivesTheSameNextCodes(BeaconAllocation reloadedOn)
    {
        SimulationEngine live = Load(FiledAndColdCall(), Zoa(), "ZOA", BeaconAllocation.Banked);
        Recycle(live, 2);
        string snapshot = SnapshotJson(live);
        uint[] next = Recycle(live, 3);
        SimulationEngine restored = Load(FiledAndColdCall(), Zoa(), "ZOA", reloadedOn);

        restored.RestoreFromSnapshot(Parse(snapshot));

        Assert.All(next, code => Assert.InRange(code, 3201u, 3277u));
        Assert.Equal(next, Recycle(restored, 3));
        Assert.Equal(BeaconAllocation.Banked, restored.Scenario!.BeaconAllocation);
    }

    [Fact]
    public void SequentialSession_LeavesTheSwitchOutOfItsSnapshot_AndRestoresSequential()
    {
        string json = SnapshotJson(Load(FiledAndColdCall(), Zoa(), "ZOA", BeaconAllocation.Sequential));
        SimulationEngine fresh = Load(FiledAndColdCall(), null, null, BeaconAllocation.Banked);

        fresh.RestoreFromSnapshot(Parse(json));

        Assert.DoesNotContain(nameof(ScenarioSnapshotDto.BeaconAllocation), json, StringComparison.Ordinal);
        Assert.Equal(BeaconAllocation.Sequential, fresh.Scenario!.BeaconAllocation);
    }
}
