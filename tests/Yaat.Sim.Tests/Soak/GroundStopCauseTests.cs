using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Soak;

namespace Yaat.Sim.Tests.Soak;

/// <summary>The stop-cause classifier's ordered rules, staged on the real OAK layout.</summary>
public class GroundStopCauseTests
{
    private static GroundStopCause Classify(AircraftState aircraft, params AircraftState[] others) =>
        GroundStopClassifier.Classify(aircraft, SoakSnapshot.IndexByCallsign([aircraft, .. others]));

    [Fact]
    public void HoldingShortOfItsOwnDepartureRunway_IsDepartureRunway()
    {
        AircraftState holding = GroundStagings.HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState linedUp = GroundStagings.OnGround("SWA2", GroundStagings.BesideBar, new LinedUpAndWaitingPhase());
        AircraftState held = GroundStagings.HoldingShort("AAL1", HoldShortReason.RunwayCrossing);
        held.Ground.HeldForRelease = true;

        Assert.Equal(GroundStopCause.DepartureRunway, Classify(holding));
        Assert.Equal(GroundStopCause.DepartureRunway, Classify(linedUp));
        Assert.Equal(GroundStopCause.DepartureRunway, Classify(held));
    }

    [Fact]
    public void HoldingShortElsewhere_IsRunwayCrossingAtARunwayAndOrderedHoldAtATaxiway()
    {
        AircraftState crossing = GroundStagings.HoldingShort("UAL3", HoldShortReason.RunwayCrossing);
        AircraftState otherRunway = GroundStagings.HoldingShort("SWA2", HoldShortReason.DestinationRunway);
        otherRunway.Phases!.AssignedRunway = GroundStagings.Oak28L();
        AircraftState taxiway = GroundStagings.HoldingShort("AAL1", HoldShortReason.ExplicitHoldShort, "B");

        Assert.Equal(GroundStopCause.RunwayCrossing, Classify(crossing));
        Assert.Equal(GroundStopCause.RunwayCrossing, Classify(otherRunway));
        Assert.Equal(GroundStopCause.OrderedHold, Classify(taxiway));
    }

    [Fact]
    public void HoldingShortWhereItsRouteRanOut_IsWaitingForController()
    {
        AircraftState stuck = GroundStagings.HoldingShort("UAL3", HoldShortReason.RouteIncomplete, "B");
        AircraftState behind = GroundStagings.Taxier("AAL1", "UAL3");

        Assert.Equal(GroundStopCause.WaitingForController, Classify(stuck));
        Assert.Equal(GroundStopCause.GroundConflict, Classify(behind, stuck));
    }

    [Fact]
    public void WaitingOnAnotherAircraft_TakesNoCauseFromACycleOrAMovingHead()
    {
        AircraftState first = GroundStagings.Taxier("AAL1", "SWA2");
        AircraftState second = GroundStagings.Taxier("SWA2", "AAL1");
        AircraftState waiter = GroundStagings.Taxier("UAL3", null);
        waiter.Ground.WaitBlockersLastPass = ["DAL4"];
        AircraftState moving = GroundStagings.HoldingShort("DAL4", HoldShortReason.RunwayCrossing);
        moving.IndicatedAirspeed = 15;

        Assert.Equal(GroundStopCause.GroundConflict, Classify(first, second));
        Assert.Equal(GroundStopCause.GroundConflict, Classify(waiter, moving));
    }

    [Fact]
    public void ATwoAircraftChainToACrossingBar_IsRunwayCrossing()
    {
        AircraftState holding = GroundStagings.HoldingShort("UAL3", HoldShortReason.RunwayCrossing);
        AircraftState middle = GroundStagings.Taxier("SWA2", "UAL3");
        AircraftState waiter = GroundStagings.Taxier("AAL1", null);
        waiter.Ground.WaitBlockersLastPass = ["SWA2"];

        Assert.Equal(GroundStopCause.RunwayCrossing, Classify(waiter, middle, holding));
    }

    [Fact]
    public void AnOrderedStop_IsOrderedHold()
    {
        AircraftState held = GroundStagings.Taxier("AAL1", null);
        held.Ground.Hold = HoldDirective.HoldPosition;

        Assert.Equal(GroundStopCause.OrderedHold, Classify(held));
    }

    [Fact]
    public void NoClearanceToMove_IsWaitingForController()
    {
        AircraftState inPosition = GroundStagings.OnGround("AAL1", GroundStagings.BesideBar, new HoldingInPositionPhase());
        AircraftState noRoute = GroundStagings.Taxier("SWA2", null);

        Assert.Equal(GroundStopCause.WaitingForController, Classify(inPosition));
        Assert.Equal(GroundStopCause.WaitingForController, Classify(noRoute));
    }
}
