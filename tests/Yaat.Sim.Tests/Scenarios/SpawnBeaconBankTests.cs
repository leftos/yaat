using Xunit;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Scenarios;

/// <summary>An added or generated aircraft takes its code from the banks by the plan it was built with.</summary>
public class SpawnBeaconBankTests
{
    private const int Seed = 4747;

    public SpawnBeaconBankTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static BeaconCodePool ZoaPool()
    {
        var pool = new BeaconCodePool();
        pool.DrawFromBanks(BeaconBankSource.For(TestArtccConfig.LoadZoa()!, "ZOA")!, Seed);
        return pool;
    }

    private static SpawnRequest Jet(SpawnPositionType position, FlightRulesKind rules, string? vfrDestination) =>
        new()
        {
            Rules = rules,
            Weight = WeightClass.Large,
            Engine = EngineKind.Jet,
            PositionType = position,
            RunwayId = "30",
            FinalDistanceNm = 30,
            Bearing = 360,
            DistanceNm = 10,
            Altitude = 4500,
            VfrFiledDestination = vfrDestination,
        };

    private static AircraftState? Spawn(SpawnRequest request, string? airportId, BeaconCodePool pool) =>
        AircraftGenerator.Generate(request, airportId, [], groundLayout: null, new Random(42), pool).State;

    [Fact]
    public void IfrArrival_BoundForAnAirportOfTheArtcc_TakesAnInternalCode()
    {
        AircraftState? state = Spawn(Jet(SpawnPositionType.OnFinal, FlightRulesKind.Ifr, null), "OAK", ZoaPool());

        Assert.NotNull(state);
        Assert.Equal("KOAK", state.FlightPlan.Destination);
        Assert.InRange(state.Transponder.AssignedCode, 4201u, 4277u);
        Assert.Equal(state.Transponder.AssignedCode, state.Transponder.Code);
        Assert.Equal("C", state.Transponder.Mode);
    }

    [Fact]
    public void IfrAircraft_WithNoDestination_TakesAnExternalCode()
    {
        AircraftState? state = Spawn(Jet(SpawnPositionType.Bearing, FlightRulesKind.Ifr, null), "OAK", ZoaPool());

        Assert.NotNull(state);
        Assert.InRange(state.Transponder.AssignedCode, 3201u, 3277u);
    }

    [Fact]
    public void VfrArrival_WithAFiledDestination_TakesAnInternalCode()
    {
        AircraftState? state = Spawn(Jet(SpawnPositionType.Bearing, FlightRulesKind.Vfr, "KOAK"), "OAK", ZoaPool());

        Assert.NotNull(state);
        Assert.InRange(state.Transponder.AssignedCode, 4201u, 4277u);
    }

    [Theory]
    [InlineData(FlightRulesKind.Ifr, 2u)]
    [InlineData(FlightRulesKind.Vfr, 1u)]
    public void RefusedSpawn_InOrder_UsesUpTheCodeItWouldHaveHad(FlightRulesKind rules, uint next)
    {
        var pool = new BeaconCodePool();

        Assert.Null(Spawn(Jet(SpawnPositionType.Bearing, rules, null), null, pool));

        Assert.Equal(next, pool.AssignCode(new BeaconFlight(false, "")));
    }

    [Fact]
    public void RefusedSpawn_AtRandom_DrawsNothing()
    {
        BeaconCodePool pool = ZoaPool();

        Assert.Null(Spawn(Jet(SpawnPositionType.Bearing, FlightRulesKind.Ifr, null), null, pool));

        var flight = new BeaconFlight(false, "");
        Assert.Equal(ZoaPool().AssignCode(flight), pool.AssignCode(flight));
    }
}
