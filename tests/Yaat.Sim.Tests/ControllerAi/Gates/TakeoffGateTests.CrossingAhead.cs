using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Departures and landers ahead on a runway that crosses the departure's path (7110.65 3-9-8.b.1 and .b.2).</summary>
public partial class TakeoffGateTests
{
    private const string JetOnSfo10L = """
        {
          "id": "ai-sfo-lander",
          "name": "AI lander at SFO",
          "artccId": "ZOA",
          "primaryAirportId": "SFO",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "UAL1",
              "aircraftType": "C25A",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "10L", "distanceFromRunway": 3 },
              "flightplan": {
                "rules": "VFR", "departure": "KSFO", "destination": "KSFO", "cruiseAltitude": 5000, "cruiseSpeed": 250,
                "route": "", "remarks": "", "aircraftType": "C25A"
              }
            }
          ]
        }
        """;

    [Fact]
    public void RollingOnACrossingRunway_ClosesUntilItIsAirborneAndPast()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = OnTheGround("1L", 0, 0, new TakeoffPhase());

        CrossingPreceding ahead = AheadRow(InPosition(runway, "B738"), runway, other);

        double pastSeconds = GateTiming.SecondsToDistance("B738", Past28RFt, headwindKts: 0);
        Assert.Equal(CrossingPrecedingKind.Departure, ahead.Kind);
        Assert.InRange(ahead.ReleasedInSeconds!.Value, pastSeconds - 1, pastSeconds + 8);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, other), DepartingAhead(Now + ahead.ReleasedInSeconds + 5));
        AssertOnly(Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, Now, other), DepartingAhead(Now + ahead.ReleasedInSeconds - 5));
    }

    /// <summary>Past the crossing with its wheels still on the runway it has not departed.</summary>
    [Fact]
    public void RollingPastTheCrossing_IsHeldForItsLiftoff()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = OnTheGround("1L", 6000, 100, new TakeoffPhase());
        Assert.True(AheadRow(InPosition(runway, "B738"), runway, other).ReleasedInSeconds > 0);
    }

    [Fact]
    public void AirborneShortOfTheCrossing_ClosesUntilItsTailIsPast()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = AirborneAt(Runway("SFO", "1L"), "B738", 4000, 150, new TakeoffPhase());
        double seconds = AheadRow(InPosition(runway, "B738"), runway, other).ReleasedInSeconds!.Value;
        Assert.Equal(Past28RFt - 4000, seconds * other.GroundSpeed * GateTiming.KtSecondsToFt, 30.0);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, other), DepartingAhead(Now + seconds + 5));
    }

    /// <summary>Released 3 s ago it keeps its row: from the hold short the roll starts late enough, in position it does not yet.</summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(6, false)]
    public void AirborneAndPast_KeepsItsRowForFiveSeconds(double secondsAgo, bool hasRow)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        double alongFt = Past28RFt + (secondsAgo * 150 * GateTiming.KtSecondsToFt);
        AircraftState other = AirborneAt(
            Runway("SFO", "1L"),
            "B738",
            alongFt,
            150,
            new InitialClimbPhase { Departure = new RunwayHeadingDeparture() }
        );
        other.LastRunwayUse = Use(Runway("SFO", "1L"), Now - 60, Now - 20);

        Assert.Empty(Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, Now, other).Blocks);
        Assert.Equal(!hasRow, Evaluate(InPosition(runway, "B738"), runway, Now, other).IsOpen);
        if (hasRow)
        {
            Assert.Equal(-secondsAgo, AheadRow(InPosition(runway, "B738"), runway, other).ReleasedInSeconds!.Value, 0.2);
        }
        else
        {
            Assert.Null(Row(InPosition(runway, "B738"), runway, other)?.Ahead);
        }
    }

    /// <summary>It passed on the ground, so it is released by the liftoff, a second ago.</summary>
    [Fact]
    public void LiftedOffPastTheCrossing_IsReleasedByItsLiftoff()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = AirborneAt(Runway("SFO", "1L"), "B738", 7000, 150, new TakeoffPhase());
        other.LastRunwayUse = Use(Runway("SFO", "1L"), Now - 40, Now - 1);
        Assert.Equal(-1, AheadRow(InPosition(runway, "B738"), runway, other).ReleasedInSeconds);
    }

    /// <summary>On a track beside or away from 28R's path it is out of the way; on one that meets the path it is not.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(180, true)]
    [InlineData(20, false)]
    [InlineData(135, false)]
    public void AirborneAndTurned_IsReleasedOnlyWhenItsTrackMeetsNoPathOfTheDeparture(double off28RDeg, bool open)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = AirborneAt(Runway("SFO", "1L"), "B738", 4500, 150, new InitialClimbPhase { Departure = new RunwayHeadingDeparture() });
        other.LastRunwayUse = Use(Runway("SFO", "1L"), Now - 60, Now - 5);
        other.TrueTrack = new TrueHeading(runway.TrueHeading.Degrees + off28RDeg);
        Assert.True(GateTraffic.HasTurnedAway(other, Runway("SFO", "1L")));

        AssertClosesOnly(!open, Evaluate(InPosition(runway, "B738"), runway, Now, other), DepartingAhead(null));
    }

    [Theory]
    [InlineData("in position", true)]
    [InlineData("stored", true)]
    [InlineData("pending", true)]
    [InlineData("lined up only", false)]
    [InlineData("holding short", false)]
    public void ClearedAndNotRolling_ClosesWithNoOpeningTime(string state, bool closes)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "1L");
        AircraftState other = AtHoldShort(own, "B738", Crosser);
        switch (state)
        {
            case "in position":
                other = OnTheGround("1L", 50, 0, new LinedUpAndWaitingPhase());
                other.Phases = WithPhase(own, ClearedInPosition());
                break;
            case "stored":
                other.Phases!.DepartureClearance = new DepartureClearanceInfo
                {
                    Type = ClearanceType.ClearedForTakeoff,
                    Departure = new DefaultDeparture(),
                };
                break;
            case "pending":
                Defer(other, isReactionDelay: true, new ClearedForTakeoffCommand(new DefaultDeparture()));
                break;
            case "lined up only":
                other = OnTheGround("1L", 50, 0, new LinedUpAndWaitingPhase());
                break;
            default:
                break;
        }

        AssertClosesOnly(closes, Evaluate(InPosition(runway, "B738"), runway, Now, other), DepartingAhead(null));
        Assert.Equal(closes, Row(InPosition(runway, "B738"), runway, other)?.Ahead is not null);
    }

    /// <summary>A C172 off 15 passes the end of its runway 441 ft before it crosses 28R's path.</summary>
    [Fact]
    public void Oak15DeparturePastItsOwnEnd_StillCloses28R()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "15");
        double alongFt = own.PavementLengthFt + 100;
        AircraftState other = AirborneAt(own, "C172", alongFt, 70, new InitialClimbPhase { Departure = new RunwayHeadingDeparture() });
        other.LastRunwayUse = Use(own, Now - 60, Now - 20);

        double seconds = AheadRow(InPosition(runway, "C172"), runway, other).ReleasedInSeconds!.Value;

        Assert.InRange(seconds * other.GroundSpeed * GateTiming.KtSecondsToFt, 4101 - alongFt, 4101 - alongFt + 200);
        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, Now, other), DepartingAhead(Now + seconds + 5));
    }

    /// <summary>The 28s are behind a departure from 33 whatever it does.</summary>
    [Fact]
    public void Oak33Departure_HasNoRowFor28R()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "33");
        AircraftState rolling = Aircraft(Crosser, "C172", own, Along(own, 0));
        rolling.Phases = WithPhase(own, new TakeoffPhase());
        AssertNoRow(InPosition(runway, "C172"), runway, rolling);
        AircraftState cleared = AtHoldShort(own, "C172", Crosser);
        Defer(cleared, isReactionDelay: true, new ClearedForTakeoffCommand(new DefaultDeparture()));
        AssertNoRow(InPosition(runway, "C172"), runway, cleared);
    }

    /// <summary>Short of the threshold it arrives, past it it departs, and past the crossing it is gone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GoAroundOrLowApproach_IsAnArrivalThenADeparture(bool goAround)
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState departure = InPosition(runway, "B738");

        Assert.NotNull(ArrivalRow(departure, runway, At(-3000)));
        AircraftState over = At(2000);
        double seconds = AheadRow(departure, runway, over).ReleasedInSeconds!.Value;
        Assert.True(seconds > 0);
        AssertOnly(Evaluate(departure, runway, Now, over), DepartingAhead(Now + seconds + 5));
        Assert.Null(Row(departure, runway, At(9000))?.Ahead);

        AircraftState At(double alongFt) =>
            AirborneAt(Runway("SFO", "28R"), "B738", alongFt, 150, goAround ? new GoAroundPhase { ReenterPattern = false } : new LowApproachPhase());
    }

    [Fact]
    public void PendingGoAround_LeavesTheAircraftAnArrival()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState arrival = OnFinalTo(Runway("SFO", "28R"), "B738", 1, 140);
        Defer(arrival, isReactionDelay: true, new GoAroundCommand(null, null, null, false));
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, arrival), Arriving());
    }

    /// <summary>Its second roll is not projected, on the ground or still floating past the threshold.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TouchAndGoPastTheThreshold_IsADepartureWithNoTime(bool onGround)
    {
        RunwayInfo runway = Runway("OAK", "15");
        AircraftState other = AirborneAt(Runway("OAK", "28R"), "C172", 1000, 55, new TouchAndGoPhase());
        other.IsOnGround = onGround;
        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, Now, other), DepartingAhead(null));
    }

    [Theory]
    [InlineData(3000, null)]
    [InlineData(5636, null)]
    [InlineData(6000, -2.0)]
    public void LanderWithNoExitKnown_IsReleasedOncePast(double alongFt, double? releasedInSeconds)
    {
        RunwayInfo runway = Runway("SFO", "1L");
        CrossingPreceding ahead = AheadRow(InPosition(runway, "B738"), runway, OnTheGround("28R", alongFt, 60, new LandingPhase()));
        Assert.Equal(CrossingPrecedingKind.Lander, ahead.Kind);
        Assert.Equal(releasedInSeconds is null, ahead.ReleasedInSeconds is null);
        if (releasedInSeconds is { } expected)
        {
            Assert.Equal(expected, ahead.ReleasedInSeconds!.Value, 1.0);
        }
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(5636)]
    public void LanderStopped_ClosesWithNoOpeningTime(double alongFt)
    {
        RunwayInfo runway = Runway("OAK", "15");
        RunwayInfo landing = Runway("OAK", "28R");
        AircraftState lander = Aircraft(Crosser, "C172", landing, Along(landing, alongFt * 4447 / 5636));
        lander.Phases = WithPhase(landing, new LandingPhase());
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        AssertOnly(Evaluate(departure, runway, Now, lander), LanderAhead(null));
    }

    /// <summary>A forced lander that has stopped may come back to an exit behind it, so past the crossing it is not gone.</summary>
    [Fact]
    public void LanderPastTheCrossingThatMayTurnBack_ClosesWithNoOpeningTime()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState lander = OnTheGround("28R", 7000, 0, new LandingPhase());
        AssertNoRow(InPosition(runway, "B738"), runway, lander);
        lander.Phases!.ForceLanding = true;
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, lander), LanderAhead(null));
    }

    [Theory]
    [InlineData("1L", 30, true)]
    [InlineData("1L", 0, true)]
    [InlineData("1L", 90, false)]
    [InlineData("1R", 0, false)]
    [InlineData(null, 0, false)]
    public void LanderToldToHoldShort_IsReleasedOnceItsRollIsComplete(string? holdShortOf, double speedKts, bool open)
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState lander = OnTheGround("28R", 4500, speedKts, new LandingPhase());
        if (holdShortOf is not null)
        {
            LatLon point = Along(Runway("SFO", "28R"), 5200);
            lander.Phases!.LahsoHoldShort = new LahsoTarget
            {
                Lat = point.Lat,
                Lon = point.Lon,
                DistFromThresholdNm = 4900 / GeoMath.FeetPerNm,
                CrossingRunwayId = holdShortOf,
            };
        }

        AssertClosesOnly(!open, Evaluate(InPosition(runway, "B738"), runway, Now, lander), LanderAhead(null));
    }

    [Fact]
    public void LanderThatLeftAnotherRunwayOntoTheCrossingOne_HasNoRow()
    {
        RunwayInfo own = Runway("SFO", "1L");
        AircraftState lander = OnTheGround("1L", 4850, 0, new LandingPhase());
        lander.Ground.Layout = Layout("SFO");
        lander.Phases = WithPhase(Runway("SFO", "28L"), new HoldingAfterExitPhase("28L", "RWY1L/19R", null, null));
        Assert.True(RunwayOccupancy.IsOnPavement(lander, own));
        AssertNoRow(InPosition(Runway("SFO", "28R"), "B738"), Runway("SFO", "28R"), lander);
    }

    [Fact]
    public void RejectedTakeoffShortOfTheCrossing_ClosesWithNoOpeningTime()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = OnTheGround("1L", 3000, 80, new RejectedTakeoffPhase(20));
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, other), DepartingAhead(null));
    }

    /// <summary>Live traffic flies no phases; the feed's own mark says that it landed.</summary>
    [Fact]
    public void LiveTrafficThatLanded_IsALander()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState lander = OnTheGround("28R", 4000, 60, new LandingPhase());
        lander.Phases = null;
        lander.LiveTraffic = new AircraftLiveTraffic { Source = LiveTrafficSource.Asdex, LandedOnRunway = true };
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, lander), LanderAhead(null));
    }

    /// <summary>A jet rolls out on 10L toward E, the exit short of 1L: closed with a time while it rolls, open once it turns off at 40 kt.</summary>
    [Fact]
    public void SfoLanderTurningOffBeforeTheCrossing_ReleasesOnceItsRollIsComplete()
    {
        if (_zoa is null)
        {
            return;
        }

        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState departure = InPosition(runway, "B738");
        SimulationEngine engine = AiTestFixture.Load(JetOnSfo10L, _zoa, 7, []);
        CommandResult land = engine.SendCommand(Crosser, "CLAND");
        Assert.True(land.Success, land.Message);
        CommandResult exit = engine.SendCommand(Crosser, "EXIT E");
        Assert.True(exit.Success, exit.Message);

        AircraftState lander = AiTestFixture.TickUntil(
            engine,
            Crosser,
            ac => ac.IsOnGround && (ac.Phases?.CurrentPhase is LandingPhase { CandidateExit: not null }),
            400
        );
        AssertOnly(Evaluate(departure, runway, Now, lander), LanderAhead(Now + ClearSeconds(lander) + 5));

        AiTestFixture.TickUntil(engine, Crosser, ac => LanderClear.IsTurningOff(ac) && (ac.IndicatedAirspeed <= 40), 400);
        Assert.False(((RunwayExitPhase)lander.Phases!.CurrentPhase!).Vacated);
        Assert.Empty(Evaluate(departure, runway, Now, lander).Blocks);
    }

    /// <summary>Feet down SFO 1L at which a B738's tail is past 28R's far edge.</summary>
    private static double Past28RFt => 5291 + (Runway("SFO", "28R").WidthFt / 2) + (AircraftLengthFt("B738") / 2);

    private static GateBlock DepartingAhead(double? opensAt) => new(GateBlockKind.IntersectingRunway, Crosser, "3-9-8.b.1", opensAt);

    private static GateBlock LanderAhead(double? opensAt) => new(GateBlockKind.IntersectingRunway, Crosser, "3-9-8.b.2", opensAt);

    private static AircraftState OnTheGround(string sfoRunway, double alongFt, double speedKts, Phase phase)
    {
        RunwayInfo own = Runway("SFO", sfoRunway);
        AircraftState aircraft = Aircraft(Crosser, "B738", own, Along(own, alongFt));
        aircraft.IndicatedAirspeed = speedKts;
        aircraft.Phases = WithPhase(own, phase);
        return aircraft;
    }

    private static CrossingPreceding AheadRow(AircraftState departure, RunwayInfo runway, AircraftState other)
    {
        CrossingTrafficRow? row = Row(departure, runway, other);
        Assert.NotNull(row);
        Assert.Null(row.Arrival);
        Assert.NotNull(row.Ahead);
        return row.Ahead;
    }
}
