using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>An <c>HS</c> of the runway an aircraft is held at takes its crossing back: no <c>RES</c> starts it, only a new <c>CROSS</c>.</summary>
public sealed partial class HoldAtRunwayBarTests
{
    /// <summary>The RES ends the HOLD and the aircraft stays at the bar until the CROSS, cleared before the HS or not.</summary>
    [Theory]
    [InlineData(At.OnItsTaxi, false, false)]
    [InlineData(At.OnItsTaxi, true, false)]
    [InlineData(At.OnItsTaxi, false, true)]
    [InlineData(At.NoRoute, false, false)]
    public void AnHsOfTheRunwayHeldAt_WinsOverTheRes(At at, bool cleared, bool restored)
    {
        if (UnderAHoldAt(at, cleared) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "HS 1L");
        if (restored)
        {
            (ground, aircraft) = Restored(ground);
        }

        Send(ground, "RES");

        Assert.Null(aircraft.Ground.Hold);
        Assert.False(Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase).HoldShort.IsCleared, "the hold short reads as cleared");
        AssertStays(ground, aircraft, 20);

        Send(ground, "CROSS 1L");
        AssertCrosses(ground, aircraft);
    }

    /// <summary>With no HOLD to end, a RES after the HS changes nothing and is refused; the menu offers none.</summary>
    [Fact]
    public void AResAfterAnHsUnderNoHold_IsRefused()
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Assert.False(GroundCommandHandler.RefusesResumeTaxi(aircraft));
        Send(ground, "HS 1L");

        Assert.True(GroundCommandHandler.RefusesResumeTaxi(aircraft));
        Assert.False(ground.Engine.SendCommand(Callsign, "RES").Success);
        AssertStays(ground, aircraft, 20);
    }

    /// <summary>A new taxi clearance across the runway forgets the HS.</summary>
    [Fact]
    public void AnHsIsForgottenWithANewTaxi()
    {
        if (UnderAHoldAt(At.OnItsTaxi, cleared: false) is not { } staged)
        {
            return;
        }

        Send(staged.Ground, "HS 1L");
        Send(staged.Ground, "TAXI F 28L");

        AssertCrosses(staged.Ground, staged.Aircraft);
    }

    /// <summary>The crossing taken back is not put in front of a follow given after it.</summary>
    [Fact]
    public void AFollowAfterTheHs_GetsNoCrossing()
    {
        if (UnderAHoldAt(At.OnItsTaxi, cleared: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        SfoGroundHarness.SpawnAtSpot(ground, Lead, AircraftType, "1");
        Assert.True(ground.Engine.SendCommand(Lead, "TAXI A L F 28L").Success);
        Send(ground, "HS 1L");
        Send(ground, $"FOLLOWG {Lead}");

        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.IsType<FollowingPhase>(Assert.Single(aircraft.Phases.Phases.Skip(aircraft.Phases.CurrentIndex + 1)));
    }

    /// <summary>Once the crossing has begun the HS is too late.</summary>
    [Fact]
    public void AnHsOfTheRunwayBegun_IsTooLate()
    {
        if (StoppedInTheCrossing(At.OnItsTaxi, onTheRunway: false) is not { } staged)
        {
            return;
        }

        CommandResult result = staged.Ground.Engine.SendCommand(Callsign, "HS 1L");

        Assert.False(result.Success, result.Message);
        Assert.Equal("Already entered RWY 1L; use HOLD or issue a new TAXI", result.Message);
        Assert.Equal(HoldKind.HoldPosition, staged.Aircraft.Ground.Hold?.Kind);
    }

    /// <summary>The aircraft at the 1L bar under a HOLD, cleared across it by a CROSS given before the HOLD, or not.</summary>
    private (SfoGround Ground, AircraftState Aircraft)? UnderAHoldAt(At at, bool cleared)
    {
        if (HeldAtTheBar(at) is not { } staged)
        {
            return null;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        if (cleared)
        {
            Send(ground, "WAIT 5 CROSS 1L");
        }

        Send(ground, "HOLD");
        Tick(ground, 8);
        Assert.Equal(cleared, Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase).HoldShort.IsCleared);
        return (ground, aircraft);
    }
}
