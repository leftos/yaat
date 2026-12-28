using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>What one aircraft is listed for when more than one rule could name it, and the ends of each rule's range.</summary>
public partial class TakeoffGateTests
{
    [Fact]
    public void HeavyOnItsOwnTakeoffRoll_IsNoHeavyInMotion()
    {
        RunwayInfo runway = Runway("SFO", "28L");
        AircraftState departure = InPosition(runway, "B77W");
        departure.IndicatedAirspeed = 40;
        departure.Phases = WithPhase(runway, new TakeoffPhase());
        Assert.Empty(Evaluate(departure, runway, 100).Blocks);
    }

    [Fact]
    public void DepartureListedInAnotherCase_DoesNotBlockItself()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState itself = InPosition(runway, "C172");
        itself.Callsign = DepartureCallsign.ToLowerInvariant();
        Assert.Empty(Evaluate(InPosition(runway, "C172"), runway, 100, itself).Blocks);
        itself.Callsign = "N1OTHER";
        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, 100, itself), LineUp("N1OTHER"));
    }

    /// <summary>It is an arrival still in the air, but closes the gate with no opening time by being over the pavement.</summary>
    [Fact]
    public void ArrivalAboutToTouchDown_IsListedForTheRunwayOnly()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState arrival = FinalSecondsOut(runway, "B738", 140, -3);
        arrival.Altitude = runway.ElevationFt + 20;
        arrival.Phases = WithPhase(runway, new LandingPhase());
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, arrival), new GateBlock(GateBlockKind.RunwayOccupied, "N9AR", "3-9-6.b", null));
    }

    /// <summary>A wake block with no opening time does not hide the arrival, as a block by use of the runway would.</summary>
    [Fact]
    public void ArrivalThatOwesWakeWithNoOpeningTime_IsListedForBoth()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState arrival = FinalSecondsOut(runway, "B77W", 140, 30);
        arrival.LastRunwayUse = Use(runway, null, null);
        GateResult result = Evaluate(InPosition(runway, "B738"), runway, Now, arrival);
        Assert.Equal([new GateBlock(GateBlockKind.Wake, "N9AR", "3-9-7.a.3", null), Arrival("N9AR")], result.Blocks);
    }

    /// <summary>A headwind faster than the climb-out leaves the departure over the threshold: it never has the separation.</summary>
    [Theory]
    [InlineData(100, true)]
    [InlineData(0, false)]
    public void DepartureThatNeverGetsTheSeparation_ClosesForAnyArrival(double headwindKts, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = InPosition(runway, "C172");
        var wind = new SurfaceWind(runway.TrueHeading.ToMagnetic(departure.Declination).Degrees, headwindKts, null, Variable: false);
        AssertClosesOnly(closes, EvaluateInWind(wind, departure, runway, Now, FinalSecondsOut(runway, "C172", 65, 400)), Arrival("N9AR"));
    }

    /// <summary>Between the pavement edge and the holding position marking the lander fouls the runway and no longer occupies it.</summary>
    [Fact]
    public void LanderOffThePavementAndNotClear_FoulsTheRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState lander = AiTestFixture.TickUntil(
            LanderStaging.StageLander(_zoa, ExitTaxiway).Engine,
            Lander,
            ac =>
                (ac.Phases?.CurrentPhase is RunwayExitPhase { IsOnCenterline: false, IsOnApproachLeg: false, Vacated: false })
                && !RunwayOccupancy.AnyPartOverStrictPavement(
                    AircraftBody.Of(ac.AircraftType),
                    AircraftBody.AllParts,
                    (ac.Position, ac.TrueHeading.Degrees),
                    runway
                )
                && !RunwayOccupancy.IsOnPavement(ac, runway),
            400
        );
        AssertOnly(BehindInPosition(lander), new GateBlock(GateBlockKind.RunwayFouled, Lander, "3-9-6.b", Now + ClearSeconds(lander)));
    }

    /// <summary>
    /// Clear within 5 s, but still rolling down the centreline: it may roll on, so the departure at the hold short waits all the same,
    /// with no wait left to count.
    /// </summary>
    [Fact]
    public void LanderRollingAndClearWithin5Seconds_ClosesFromTheHoldShortToo()
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToRollout(_zoa);
        var landing = (LandingPhase)lander.Phases!.CurrentPhase!;
        ResolvedExitInfo exit = landing.CandidateExit!;
        lander.Position = exit.BranchPointNode.Position;
        landing.CandidateExit = new ResolvedExitInfo
        {
            HoldShortNode = exit.BranchPointNode,
            TaxiwayName = exit.TaxiwayName,
            TurnOffSpeed = exit.TurnOffSpeed,
            Path = [],
            BranchPointNode = exit.BranchPointNode,
            Side = exit.Side,
            SelectionDecelRate = exit.SelectionDecelRate,
            StopsTailInsideRunwayLine = false,
        };
        double clear = ClearSeconds(lander);
        Assert.InRange(clear, 0.1, 5);
        AssertOnly(BehindFromHoldShort(lander), Occupied(Now));
        AssertOnly(BehindInPosition(lander), Occupied(Now + clear));
    }
}
