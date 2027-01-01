using Xunit;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>A <c>CROSS</c> that applies under a <c>HOLD</c>, however each of them waited: the one typed last counts.</summary>
public sealed partial class HoldAtRunwayBarTests
{
    private const int HoldDelaySeconds = 5;
    private const int CrossDelaySeconds = 20;

    /// <summary>What an instruction waits for before it applies.</summary>
    public enum Given
    {
        AtOnce,
        Wait,
        ReactionDelay,
    }

    [Theory]
    [InlineData(Given.AtOnce, Given.Wait, true, false)]
    [InlineData(Given.AtOnce, Given.Wait, true, true)]
    [InlineData(Given.AtOnce, Given.Wait, false, false)]
    [InlineData(Given.AtOnce, Given.ReactionDelay, true, false)]
    [InlineData(Given.AtOnce, Given.ReactionDelay, false, false)]
    [InlineData(Given.ReactionDelay, Given.Wait, true, false)]
    [InlineData(Given.ReactionDelay, Given.Wait, false, false)]
    [InlineData(Given.ReactionDelay, Given.ReactionDelay, true, false)]
    [InlineData(Given.ReactionDelay, Given.ReactionDelay, false, false)]
    public void ACrossComingDueUnderAHold_EndsItOnlyWhenTypedAfter(Given hold, Given cross, bool crossTypedFirst, bool restored)
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        if (crossTypedFirst)
        {
            Give(ground, "CROSS 1L", cross, CrossDelaySeconds);
            Give(ground, "HOLD", hold, HoldDelaySeconds);
        }
        else
        {
            Give(ground, "HOLD", hold, HoldDelaySeconds);
            Give(ground, "CROSS 1L", cross, CrossDelaySeconds);
        }

        if (restored)
        {
            (ground, aircraft) = Restored(ground);
        }

        Tick(ground, CrossDelaySeconds + 4);
        if (crossTypedFirst)
        {
            HoldingShortPhase bar = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
            Assert.True(bar.HoldShort.IsCleared, "the CROSS gave no clearance");
            Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
            Send(ground, "RES");
        }

        Assert.Null(aircraft.Ground.Hold);
        AssertCrosses(ground, aircraft);
    }

    private void Give(SfoGround ground, string instruction, Given way, int delaySeconds)
    {
        Delay(ground, way == Given.ReactionDelay ? delaySeconds : 0);
        Send(ground, way == Given.Wait ? $"WAIT {delaySeconds} {instruction}" : instruction);
        Delay(ground, 0);
    }
}
