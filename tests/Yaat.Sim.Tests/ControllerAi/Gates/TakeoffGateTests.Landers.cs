using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>A C172 behind one that has landed on OAK 28R, on a real rollout and exit (7110.65 3-9-6.b, 3-9-5).</summary>
public partial class TakeoffGateTests
{
    private const string Lander = "N2FL";
    private const string ExitTaxiway = "C1";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    [Fact]
    public void LanderTurningOff_ClearWithin5Seconds_OpensFromTheHoldShortOnly()
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToTurn(_zoa, clear => clear <= 5);
        AssertClosesOnly(false, BehindFromHoldShort(lander), Occupied(null));
        AssertClosed(BehindInPosition(lander), Now + ClearSeconds(lander));
    }

    [Fact]
    public void LanderTurningOff_ClearLater_HasAnOpeningTime()
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToTurn(_zoa, clear => clear > 5);
        double clear = ClearSeconds(lander);
        AssertClosed(BehindFromHoldShort(lander), Now + clear + 5 - 10);
        AssertClosed(BehindInPosition(lander), Now + clear);
    }

    /// <summary>Still on the centreline it may roll on to a later exit, so its clear time only dates the opening.</summary>
    [Fact]
    public void LanderRollingToAKnownExit_HasAnOpeningTime()
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToRollout(_zoa);
        double clear = ClearSeconds(lander);
        AssertOnly(BehindFromHoldShort(lander), Occupied(Now + clear + 5 - 10));
        AssertOnly(BehindInPosition(lander), Occupied(Now + clear));
    }

    [Fact]
    public void LanderRollingWithNoExitKnown_HasNoOpeningTime()
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToRollout(_zoa);
        ((LandingPhase)lander.Phases!.CurrentPhase!).CandidateExit = null;
        AssertOnly(BehindFromHoldShort(lander), Occupied(null));
        AssertOnly(BehindInPosition(lander), Occupied(null));
    }

    [Fact]
    public void LanderWhoseExitStopsItsTailInsideTheLine_HasNoOpeningTime()
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToRollout(_zoa);
        var landing = (LandingPhase)lander.Phases!.CurrentPhase!;
        ResolvedExitInfo exit = landing.CandidateExit!;
        landing.CandidateExit = new ResolvedExitInfo
        {
            HoldShortNode = exit.HoldShortNode,
            TaxiwayName = exit.TaxiwayName,
            TurnOffSpeed = exit.TurnOffSpeed,
            Path = exit.Path,
            BranchPointNode = exit.BranchPointNode,
            Side = exit.Side,
            SelectionDecelRate = exit.SelectionDecelRate,
            StopsTailInsideRunwayLine = true,
        };
        AssertOnly(BehindFromHoldShort(lander), Occupied(null));
        AssertOnly(BehindInPosition(lander), Occupied(null));
    }

    [Theory]
    [InlineData("held")]
    [InlineData("giving way")]
    [InlineData("yielding")]
    [InlineData("waiting")]
    [InlineData("hold issued")]
    [InlineData("give way issued")]
    [InlineData("stopped")]
    public void LanderTurningOffAndStopped_HasNoOpeningTime(string by)
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToTurn(_zoa, clear => clear <= 5);
        Stop(lander, by);
        AssertClosed(BehindFromHoldShort(lander), null);
        AssertClosed(BehindInPosition(lander), null);
    }

    /// <summary>An aircraft standing within the lander's length of the way it has left blocks it; one farther off, or moving, does not.</summary>
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(20, 0, true)]
    [InlineData(200, 0, false)]
    [InlineData(20, 8, false)]
    public void AircraftStoppedOnTheLandersExit_LeavesNoOpeningTime(double pastBarFt, double speedKts, bool blocks)
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToTurn(_zoa, clear => clear <= 5);
        RunwayInfo runway = Runway("OAK", "28R");
        var exit = (RunwayExitPhase)lander.Phases!.CurrentPhase!;
        AircraftState ahead = Aircraft(
            "N3AHD",
            "C172",
            runway,
            Move(exit.TargetHoldShortNode!.Position, exit.HoldShortApproachHeading!.Value, pastBarFt)
        );
        ahead.IndicatedAirspeed = speedKts;
        ahead.Phases = new PhaseList();
        ahead.Phases.Add(new TaxiingPhase { Status = PhaseStatus.Active });
        GateResult result = Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, Now, lander, ahead);
        Assert.Equal(blocks, result.Blocks.Any(block => (block.AircraftId == Lander) && (block.OpensAtSeconds is null)));
        Assert.Equal(!blocks, result.Blocks.All(block => block.AircraftId != Lander));
    }

    /// <summary>A bigger aircraft blocks from farther off: its own half length counts beside the lander's length.</summary>
    [Fact]
    public void AirlinerStandingPastTheBar_BlocksTheLandersExit()
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = TickToTurn(_zoa, clear => clear <= 5);
        RunwayInfo runway = Runway("OAK", "28R");
        var exit = (RunwayExitPhase)lander.Phases!.CurrentPhase!;
        AircraftState ahead = Aircraft("SWA3", "B738", runway, Move(exit.TargetHoldShortNode!.Position, exit.HoldShortApproachHeading!.Value, 65));
        ahead.TrueHeading = exit.HoldShortApproachHeading.Value;
        ahead.Phases = new PhaseList();
        ahead.Phases.Add(new TaxiingPhase { Status = PhaseStatus.Active });
        GateResult result = Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, Now, lander, ahead);
        Assert.Contains(result.Blocks, block => (block.AircraftId == Lander) && (block.OpensAtSeconds is null));
    }

    /// <summary>On the leg down the centreline to its exit the runway still to roll is not measured, so there is no time.</summary>
    [Fact]
    public void LanderOnTheApproachLegToItsExit_HasNoOpeningTime()
    {
        if (_zoa is null)
        {
            return;
        }

        AircraftState lander = AiTestFixture.TickUntil(
            LanderStaging.StageLander(_zoa, ExitTaxiway).Engine,
            Lander,
            ac => ac.Phases?.CurrentPhase is RunwayExitPhase { IsOnApproachLeg: true },
            400
        );
        AssertClosed(BehindFromHoldShort(lander), null);
        AssertClosed(BehindInPosition(lander), null);
    }

    [Fact]
    public void LanderClearOfTheRunway_IsOpen()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = LanderStaging.StageLander(_zoa, ExitTaxiway);
        AircraftState lander = AiTestFixture.TickUntil(
            stage.Engine,
            Lander,
            ac => (ac.Phases?.CurrentPhase is RunwayExitPhase { Vacated: true } or HoldingAfterExitPhase),
            400
        );
        Assert.Empty(BehindFromHoldShort(lander).Blocks);
        Assert.Empty(BehindInPosition(lander).Blocks);
    }

    [Fact]
    public void LanderHoldingOnTheRunway_HasNoOpeningTime()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState lander = Aircraft(Lander, "C172", runway, Along(runway, 3000));
        lander.Phases = WithPhase(runway, new RunwayHoldingPhase("33"));
        foreach (GateResult result in new[] { BehindFromHoldShort(lander), BehindInPosition(lander) })
        {
            Assert.Equal(Lander, Assert.Single(result.Blocks).AircraftId);
            Assert.Null(result.OpensAtSeconds);
        }
    }

    private static void Stop(AircraftState lander, string by)
    {
        switch (by)
        {
            case "held":
                lander.Ground.Hold = HoldDirective.HoldPosition;
                break;
            case "giving way":
                lander.Ground.Hold = HoldDirective.GiveWay("N1");
                break;
            case "yielding":
                lander.Ground.AutoYieldTarget = "N1";
                break;
            case "waiting":
                lander.Ground.WaitBlockersLastPass = ["N1"];
                break;
            case "hold issued":
                Defer(lander, isReactionDelay: true, new HoldPositionCommand());
                break;
            case "give way issued":
                Defer(lander, isReactionDelay: true, new GiveWayCommand("N1"));
                break;
            case "stopped":
                lander.IndicatedAirspeed = 0;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(by), by, "no such stop");
        }
    }

    /// <summary>The lander in the turn off the runway and not clear of it, with a predicted clear time that <paramref name="when"/> takes.</summary>
    private static AircraftState TickToTurn(ArtccConfigRoot zoa, Func<double, bool> when) =>
        AiTestFixture.TickUntil(
            LanderStaging.StageLander(zoa, ExitTaxiway).Engine,
            Lander,
            ac =>
                (ac.Phases?.CurrentPhase is RunwayExitPhase { IsOnCenterline: false, IsOnApproachLeg: false, Vacated: false })
                && when(ClearSeconds(ac)),
            400
        );

    private static AircraftState TickToRollout(ArtccConfigRoot zoa) =>
        AiTestFixture.TickUntil(
            LanderStaging.StageLander(zoa, ExitTaxiway).Engine,
            Lander,
            ac => ac.IsOnGround && (ac.Phases?.CurrentPhase is LandingPhase { CandidateExit: not null }),
            400
        );

    private static double ClearSeconds(AircraftState lander) =>
        SameRunwayArrivalProtection.SecondsToRunwayClear(
            SameRunwayArrivalProtection.TryBuildRollout(lander, 0) ?? throw new InvalidOperationException("no rollout")
        );

    private static GateResult BehindFromHoldShort(AircraftState lander)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        return Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, Now, lander);
    }

    private static GateResult BehindInPosition(AircraftState lander)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        return Evaluate(InPosition(runway, "C172"), runway, Now, lander);
    }

    private static GateBlock Occupied(double? opensAt) => new(GateBlockKind.RunwayOccupied, Lander, "3-9-6.b", opensAt);

    /// <summary>Closed by the lander alone, over the pavement or between its edge and the holding position marking.</summary>
    private static void AssertClosed(GateResult result, double? opensAt)
    {
        GateBlock block = Assert.Single(result.Blocks);
        Assert.Equal((Lander, "3-9-6.b", opensAt), (block.AircraftId, block.Rule, block.OpensAtSeconds));
        Assert.Contains(block.Kind, new[] { GateBlockKind.RunwayOccupied, GateBlockKind.RunwayFouled });
    }
}
