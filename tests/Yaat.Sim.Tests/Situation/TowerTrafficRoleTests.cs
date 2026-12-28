using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Tests.Situation;

/// <summary>
/// <see cref="TowerTrafficRoles.RoleOf"/> over the tower-traffic case table: the role an aircraft at the runway has from the
/// controller's plan for after the runway (<see cref="TowerPlan"/>), its runway operations so far, whether it is on the ground
/// and the position it is tuned to.
/// </summary>
public class TowerTrafficRoleTests
{
    private static RunwayInfo Oak30 => NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30");

    private static TowerPlan Transfer(int stamp) => new(AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, Oak30, stamp, false, ClosedTraffic.None);

    private static TowerPlan TransferOnTheExitHeading(int stamp) =>
        new(AfterRunway.Transfer, TransferAt.ExitHeading, Oak30, stamp, false, ClosedTraffic.None);

    private static TowerPlan TransferNow(int stamp) =>
        new(AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, Oak30, stamp, true, ClosedTraffic.None);

    private static TowerPlan Keep(int stamp) => new(AfterRunway.Keep, TransferAt.RunwayEndHalfMile, Oak30, stamp, false, ClosedTraffic.None);

    private static TowerPlan KeepNow(int stamp) => new(AfterRunway.Keep, TransferAt.RunwayEndHalfMile, Oak30, stamp, true, ClosedTraffic.Assigned);

    private static TowerPlan FullStop(int stamp) => new(AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, Oak30, stamp, false, ClosedTraffic.None);

    public static TheoryData<string, TowerPlan?, int, bool, bool, TowerTrafficRole> Cases =>
        new()
        {
            { "IFR CTO rolling", TransferNow(0), 0, true, true, TowerTrafficRole.Departure },
            { "IFR CTO airborne", TransferNow(0), 1, false, true, TowerTrafficRole.Departure },
            { "IFR CTO airborne, transferred to radar", TransferNow(0), 1, false, false, TowerTrafficRole.Departure },
            { "chain cleared just past the runway", TransferNow(0), 1, false, true, TowerTrafficRole.Departure },
            { "closed traffic on its first lap", KeepNow(1), 1, false, true, TowerTrafficRole.Pattern },
            { "closed traffic on a later lap", KeepNow(1), 3, false, true, TowerTrafficRole.Pattern },
            { "closed traffic cleared for the option, inbound", Keep(3), 3, false, true, TowerTrafficRole.Arrival },
            { "closed traffic cleared for the option, touched down", Keep(3), 4, true, true, TowerTrafficRole.Pattern },
            { "closed traffic cleared for the option, climbing out", Keep(3), 5, false, true, TowerTrafficRole.Pattern },
            { "closed traffic cleared for the option, tuned away", Keep(3), 3, false, false, TowerTrafficRole.Arrival },
            { "closed traffic cleared to land", FullStop(3), 3, false, true, TowerTrafficRole.Arrival },
            { "closed traffic landed", FullStop(3), 4, true, true, TowerTrafficRole.None },
            { "IFR practice approach with a touch-and-go and a heading, inbound", Transfer(1), 1, false, true, TowerTrafficRole.Arrival },
            { "IFR practice approach touch-and-go, touched down", Transfer(1), 2, true, true, TowerTrafficRole.Departure },
            { "stop-and-go touched down, still rolling", Transfer(1), 1, true, true, TowerTrafficRole.Arrival },
            { "IFR practice approach stop-and-go, stopped", Transfer(1), 2, true, true, TowerTrafficRole.Departure },
            { "IFR low approach with a climb-out, inbound", Transfer(1), 1, false, true, TowerTrafficRole.Arrival },
            { "IFR low approach with a climb-out, past the threshold", Transfer(1), 2, false, true, TowerTrafficRole.Departure },
            { "second approach clearance while ActiveApproach lingers", Transfer(2), 2, false, false, TowerTrafficRole.Arrival },
            { "option climb-out after being brought back", Transfer(2), 3, false, true, TowerTrafficRole.Departure },
            { "IFR CTO MRC/MRD on its exit legs", TransferOnTheExitHeading(0), 1, false, true, TowerTrafficRole.Departure },
            { "360 on the exit's upwind", TransferOnTheExitHeading(0), 1, false, true, TowerTrafficRole.Departure },
            { "S-turns on the exit's crosswind", TransferOnTheExitHeading(0), 1, false, true, TowerTrafficRole.Departure },
            { "360 on the exit leg", TransferOnTheExitHeading(0), 1, false, true, TowerTrafficRole.Departure },
            { "VFR pattern exit", TransferOnTheExitHeading(0), 1, false, true, TowerTrafficRole.Departure },
            { "VFR CTO airborne", TransferNow(0), 1, false, true, TowerTrafficRole.Departure },
            { "full stop inbound", FullStop(1), 1, false, true, TowerTrafficRole.Arrival },
            { "full stop touched down", FullStop(1), 2, true, true, TowerTrafficRole.None },
            { "VFR go-around back into the pattern", KeepNow(2), 2, false, true, TowerTrafficRole.Pattern },
            { "IFR missed approach", TransferNow(2), 2, false, true, TowerTrafficRole.Departure },
            { "leaves the pattern VFR on a heading, still with the tower", KeepNow(1), 1, false, true, TowerTrafficRole.Pattern },
            { "leaves the pattern VFR, tuned to radar", KeepNow(1), 1, false, false, TowerTrafficRole.None },
            { "leaves the pattern VFR, tuned to a neighbouring tower", KeepNow(1), 1, false, false, TowerTrafficRole.None },
            { "leaves the pattern VFR, on advisory or untuned", KeepNow(1), 1, false, false, TowerTrafficRole.None },
            { "VFR transition", null, 0, false, true, TowerTrafficRole.None },
            { "airborne spawn", null, 0, false, false, TowerTrafficRole.None },
            { "departure instruction amended after liftoff", TransferNow(1), 1, false, true, TowerTrafficRole.Departure },
        };

    [Theory]
    [MemberData(nameof(Cases))]
    public void RoleOf_GivesTheCaseTablesRole(
        string scenario,
        TowerPlan? plan,
        int runwayOperationCount,
        bool isOnGround,
        bool tunedToTheTower,
        TowerTrafficRole expected
    )
    {
        TowerTrafficRole role = TowerTrafficRoles.RoleOf(plan, runwayOperationCount, isOnGround, tunedToTheTower);

        Assert.True(role == expected, $"{scenario}: {role}, expected {expected}");
    }

    [Fact]
    public void RoleOf_AnUndefinedAfterRunway_Throws()
    {
        var plan = new TowerPlan((AfterRunway)9, TransferAt.RunwayEndHalfMile, Oak30, 0, false, ClosedTraffic.None);

        Assert.Throws<ArgumentOutOfRangeException>(() => TowerTrafficRoles.RoleOf(plan, 0, false, true));
    }
}
