using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Aircraft on a crossing runway that hold nothing up and are still traffic to tell about (7110.65 3-9-8.a, 3-9-4.j).</summary>
public partial class TakeoffGateTests
{
    [Theory]
    [InlineData(50, false, true)]
    [InlineData(50, true, true)]
    [InlineData(4900, false, true)]
    [InlineData(6000, false, false)]
    public void LinedUpOnTheCrossingRunwayWithNoTakeoffClearance_IsNamedShortOfTheCrossingOrOnIt(double alongFt, bool liningUp, bool named)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = OnTheGround("1L", alongFt, 0, liningUp ? new LineUpPhase() : new LinedUpAndWaitingPhase());
        if (liningUp)
        {
            other.Phases!.Add(new LinedUpAndWaitingPhase());
        }

        AssertOpenTelling(named, runway, other);
        Assert.Equal(named, Row(InPosition(runway, "B738"), runway, other)?.IsThere ?? false);
    }

    /// <summary>On the crossing it is on the departure's runway too, which closes the gate by itself.</summary>
    [Fact]
    public void LinedUpOnTheCrossingItself_IsThere()
    {
        AircraftState other = OnTheGround("1L", 5305, 0, new LinedUpAndWaitingPhase());
        CrossingTrafficRow? row = Row(InPosition(Runway("SFO", "28R"), "B738"), Runway("SFO", "28R"), other);
        Assert.True(row?.IsThere);
        Assert.Null(row!.Ahead);
    }

    [Fact]
    public void LanderHoldingShortOfTheCrossing_IsNamed()
    {
        AircraftState lander = OnTheGround("28R", 4500, 0, new LandingPhase());
        LatLon point = Along(Runway("SFO", "28R"), 5200);
        lander.Phases!.LahsoHoldShort = new LahsoTarget
        {
            Lat = point.Lat,
            Lon = point.Lon,
            DistFromThresholdNm = 4900 / GeoMath.FeetPerNm,
            CrossingRunwayId = "1L",
        };
        AssertOpenTelling(true, Runway("SFO", "1L"), lander);
    }

    /// <summary>It is named while it turns off, and gone once it is clear of its runway.</summary>
    [Fact]
    public void LanderTurningOffBeforeTheCrossing_IsNamedUntilItIsClear()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(JetOnSfo10L, _zoa, 7, []);
        Assert.True(engine.SendCommand(Crosser, "CLAND").Success);
        Assert.True(engine.SendCommand(Crosser, "EXIT E").Success);
        AircraftState lander = AiTestFixture.TickUntil(engine, Crosser, ac => LanderClear.IsTurningOff(ac) && (ac.IndicatedAirspeed <= 40), 800);
        AssertOpenTelling(true, Runway("SFO", "1L"), lander);

        AiTestFixture.TickUntil(engine, Crosser, ac => ac.Phases?.CurrentPhase is not RunwayExitPhase { Vacated: false }, 400);
        AssertOpenTelling(false, Runway("SFO", "1L"), lander);
    }

    /// <summary>The nearer runway sets the times; the cut-off that applies is the larger of the two, whichever runway it is for.</summary>
    [Theory]
    [InlineData(1.5, 2.5, 2.5)]
    [InlineData(2.5, 1.5, 2.5)]
    [InlineData(null, 1.5, 1.5)]
    [InlineData(1.5, null, 1.5)]
    [InlineData(null, null, null)]
    public void ArrivalToTwoCrossingRunways_GetsTheTighterTimesAndTheLargerCutoff(double? tighterNm, double? looserNm, double? expectedNm)
    {
        var tighter = new CrossingArrival(100, 100, 4, PassAfterRollSeconds: 45, tighterNm);
        var looser = new CrossingArrival(110, 110, 4.4, PassAfterRollSeconds: 40, looserNm);
        CrossingArrival expected = tighter with { CutoffNm = expectedNm };
        Assert.Equal(expected, CrossingTrafficRows.Tighter(tighter, looser));
        Assert.Equal(expected, CrossingTrafficRows.Tighter(looser, tighter));
        Assert.Equal(tighter, CrossingTrafficRows.Tighter(null, tighter));
    }

    private static void AssertOpenTelling(bool named, RunwayInfo runway, AircraftState other)
    {
        GateResult result = Evaluate(InPosition(runway, "B738"), runway, Now, other);
        Assert.Empty(result.Blocks);
        Assert.Equal(named ? [Crosser] : [], result.TrafficToTell);
    }
}
