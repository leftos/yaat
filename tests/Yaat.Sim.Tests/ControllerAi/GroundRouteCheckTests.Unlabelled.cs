using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>An aircraft the ground conflict detector stopped for another without giving it a yield label.</summary>
public partial class GroundRouteCheckTests
{
    /// <summary>
    /// A tug left an aircraft on TC with its tail over T: the first aircraft on T stops for it, and the second stops behind the first. The
    /// second rests as long as the first does, so the picture says whom it waits for and nothing of when it drives on.
    /// </summary>
    [Fact]
    public void TaxierStoppedBehindAStoppedTaxier_IsHeldUpByIt_AndStartsAtNoKnownTime()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState pushed = PushedOnto(stage, new LatLon(37.70913628763158, -122.2155708435861), new TrueHeading(35.7));
        AircraftState first = At(stage, Arrival, ("T", "S1"), ("U", "T"));
        first.AircraftType = "A332";
        Taxi(stage, first, "TAXI T U W 30");
        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.GroundSpeed > 1, HangGuardSeconds);
        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.GroundSpeed < 0.1, HangGuardSeconds);
        AircraftState second = At(stage, SecondBlocker, ("T", "S1"), ("U", "T"));
        second.AircraftType = "A320";
        Taxi(stage, second, "TAXI T U W 30");
        AiTestFixture.TickUntil(stage.Engine, SecondBlocker, aircraft => aircraft.GroundSpeed > 1, HangGuardSeconds);
        AiTestFixture.TickUntil(stage.Engine, SecondBlocker, aircraft => aircraft.GroundSpeed < 0.1, HangGuardSeconds);
        AiTestFixture.Tick(stage.Engine, 5);
        Assert.Equal(Departure, first.Ground.AutoYieldTarget);
        Assert.Equal([Arrival], second.Ground.WaitBlockersLastPass);

        TrafficPicture picture = stage.Probe.Scope([pushed, first, second], stage.Engine.Scenario!.ElapsedSeconds).Picture;
        AircraftPicture seen = Assert.Single(picture.Aircraft, aircraft => aircraft.Id == SecondBlocker);

        Assert.Equal([new HeldUp(Arrival, HoldCause.Yields)], seen.HeldUpBy);
        Assert.Null(seen.Route!.StartsInSeconds);
    }

    /// <summary>A CRJ7 holding where its push ended.</summary>
    private static AircraftState PushedOnto(Stage stage, LatLon at, TrueHeading facing)
    {
        AircraftState pushed = HoldingOnTheTaxiway(stage.Engine, stage.Layout, Departure, at, GeoMath.ProjectPoint(at, facing, 0.05));
        pushed.AircraftType = "CRJ7";
        pushed.Phases = new PhaseList();
        pushed.Phases.Add(new HoldingAfterPushbackPhase());
        pushed.Phases.Start(CommandDispatcher.BuildMinimalContext(pushed, ActiveRunways.Empty, stage.Layout));
        return pushed;
    }
}
