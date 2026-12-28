using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The stand an arrival asked for stays its own, answered or not, until it parks, leaves the world or is sent somewhere else.
/// </summary>
public class ArrivalStandHoldTests
{
    /// <summary>A stand neither arrival draws, reached from both.</summary>
    private const string OtherStand = "B20";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public ArrivalStandHoldTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void StandAskedFor_StaysHeld_OnceTheTaxiToItIsAccepted(int reactionDelay)
    {
        if (Asked(reactionDelay) is not { } asked)
        {
            return;
        }

        Accept(asked, $"TAXIAUTO @{asked.Stand}");
        Assert.Equal((reactionDelay > 0) ? 1 : 0, asked.Pair.First.DeferredDispatches.Count);

        Assert.NotEqual(asked.Stand, asked.Pair.AskForTaxi(asked.Pair.Second));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void StandAskedFor_StaysHeld_AfterATaxiThatNamesNoStand(int reactionDelay)
    {
        if (Asked(reactionDelay) is not { } asked)
        {
            return;
        }

        Accept(asked, "TAXI E A");
        Assert.Contains(asked.Stand, asked.Pair.TakenForTheSecond());
        AiTestFixture.Tick(asked.Pair.Engine, reactionDelay + 2);
        Assert.Null(asked.Pair.First.ActiveOrStoredTaxiRoute?.DestinationParking);

        Assert.NotEqual(asked.Stand, asked.Pair.AskForTaxi(asked.Pair.Second));
    }

    [Fact]
    public void StandAskedFor_StaysHeld_WhenTheTaxiIsRefusedAtOnce()
    {
        if (Asked(0) is not { } asked)
        {
            return;
        }

        Assert.False(asked.Pair.Engine.SendCommand(asked.Pair.First.Callsign, "TAXIAUTO @ZZ99").Success);

        Assert.True(asked.Pair.First.PendingPilotRequest!.IsOpen);
        Assert.NotEqual(asked.Stand, asked.Pair.AskForTaxi(asked.Pair.Second));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void SentToAnotherStand_HoldsThatOne_NotTheOneAskedFor(int reactionDelay)
    {
        if (Asked(reactionDelay) is not { } asked)
        {
            return;
        }

        Accept(asked, $"TAXIAUTO @{OtherStand}");
        AssertHolds(asked, OtherStand);
        AiTestFixture.Tick(asked.Pair.Engine, reactionDelay + 2);

        AssertHolds(asked, OtherStand);
        Assert.Equal(asked.Stand, asked.Pair.AskForTaxi(asked.Pair.Second));
    }

    [Fact]
    public void SentToARunway_GivesUpTheStand_OnceTheTaxiApplies()
    {
        if (Asked(8) is not { } asked)
        {
            return;
        }

        Accept(asked, "TAXIAUTO 28R");
        Assert.Contains(asked.Stand, asked.Pair.TakenForTheSecond());
        AiTestFixture.Tick(asked.Pair.Engine, 10);
        Assert.NotNull(asked.Pair.First.ActiveOrStoredTaxiRoute);

        Assert.DoesNotContain(asked.Stand, asked.Pair.TakenForTheSecond());
    }

    /// <summary>The stand does not come back once the route to the runway is gone.</summary>
    [Fact]
    public void SentToARunway_ThenLosingItsRoute_DoesNotTakeTheStandBack()
    {
        if (Asked(0) is not { } asked)
        {
            return;
        }

        Accept(asked, "TAXIAUTO 28R");
        AiTestFixture.Tick(asked.Pair.Engine, 2);
        asked.Pair.First.Ground.AssignedTaxiRoute = null;
        asked.Pair.First.Phases = null;

        Assert.DoesNotContain(asked.Stand, asked.Pair.TakenForTheSecond());
    }

    [Fact]
    public void ParkedAtTheStandAskedFor_HoldsIt()
    {
        if (Asked(0) is not { } asked)
        {
            return;
        }

        Accept(asked, "TAXI E A");
        Accept(asked, $"WARPG @{asked.Stand}");
        AiTestFixture.Tick(asked.Pair.Engine, 2);

        Assert.Equal(asked.Stand, asked.Pair.First.Ground.ParkingSpot);
        Assert.Contains(asked.Stand, asked.Pair.TakenForTheSecond());
    }

    [Fact]
    public void ParkedAtAnotherStand_GivesUpTheStandAskedFor_ForGood()
    {
        if (Asked(0) is not { } asked)
        {
            return;
        }

        Accept(asked, "TAXI E A");
        Accept(asked, $"WARPG @{OtherStand}");
        AssertHolds(asked, OtherStand);

        AiTestFixture.Tick(asked.Pair.Engine, 2);
        asked.Pair.First.Ground.ParkingSpot = null;
        Assert.DoesNotContain(asked.Stand, asked.Pair.TakenForTheSecond());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void Deleted_GivesUpTheStand(int reactionDelay)
    {
        if (Asked(reactionDelay) is not { } asked)
        {
            return;
        }

        Accept(asked, $"TAXIAUTO @{asked.Stand}");
        Accept(asked, "DEL");
        AiTestFixture.Tick(asked.Pair.Engine, 10);

        Assert.Null(asked.Pair.Engine.FindAircraft(asked.Pair.First.Callsign));
        Assert.DoesNotContain(asked.Stand, asked.Pair.TakenForTheSecond());
    }

    /// <summary>Someone else parks on the stand meanwhile and leaves again: the arrival that asked still holds it.</summary>
    [Fact]
    public void StandOccupiedBySomeoneElseSince_IsStillHeldWhenTheyLeave()
    {
        if (Asked(0) is not { } asked)
        {
            return;
        }

        Accept(asked, "TAXI E A");
        AircraftState squatter = SfoGroundHarness.SpawnParked(asked.Pair.Ground, "UAL11", "B738", asked.Stand);
        squatter.Ground.ParkingSpot = asked.Stand;
        Assert.Contains(asked.Stand, asked.Pair.TakenForTheSecond());

        asked.Pair.Engine.World.RemoveAircraft(squatter.Callsign);
        Assert.Contains(asked.Stand, asked.Pair.TakenForTheSecond());
    }

    /// <summary>The first arrival has asked for its stand, the one the second would have asked for too; null with no ZOA config.</summary>
    private (SfoTwoArrivals Pair, string Stand)? Asked(int reactionDelay)
    {
        if (_zoa is null)
        {
            return null;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay);
        string stand = pair.AskForTaxi(pair.First);
        Assert.Equal(stand, pair.SecondsPickWithoutTheFirst());
        Assert.NotEqual(OtherStand, stand);
        return (pair, stand);
    }

    private static void Accept((SfoTwoArrivals Pair, string Stand) asked, string command)
    {
        CommandResult result = asked.Pair.Engine.SendCommand(asked.Pair.First.Callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private static void AssertHolds((SfoTwoArrivals Pair, string Stand) asked, string stand)
    {
        HashSet<string> taken = asked.Pair.TakenForTheSecond();
        Assert.Contains(stand, taken);
        Assert.DoesNotContain(asked.Stand, taken);
    }
}
