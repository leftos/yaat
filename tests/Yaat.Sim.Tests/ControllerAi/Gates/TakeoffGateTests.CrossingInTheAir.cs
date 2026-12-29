using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>When an aircraft in the air is out of the way of a departure whose path it crosses, turned or straight out.</summary>
public partial class TakeoffGateTests
{
    /// <summary>Farther along its own runway than the crossing, it still has 28R's path ahead of it.</summary>
    [Fact]
    public void Oak15DepartureTurnedLeftBefore28RsPath_StillCloses()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "15");
        AircraftState other = ClimbingOut(own, "C172", 4109 - 1000, 70);
        other.TrueTrack = new TrueHeading(own.TrueHeading.Degrees - 35);
        other.Position = Move(other.Position, other.TrueTrack, 1400);
        Assert.True(GateTraffic.AlongFt(other.Position, own) > 4109 + 95 + (AircraftLengthFt("C172") / 2));

        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, Now, other), DepartingAhead(null));
    }

    /// <summary>Off 1L a minute ago: north of 28R's path and south of it, back toward it or away from it.</summary>
    [Theory]
    [InlineData(9000, 180, true)]
    [InlineData(9000, 90, false)]
    [InlineData(9000, 0, false)]
    [InlineData(3000, 180, false)]
    public void SfoDepartureThatTurnedBack_ClosesOnlyWhileItsTrackMeetsThePath(double alongFt, double turnedDeg, bool closes)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = ClimbingOut(Runway("SFO", "1L"), "B738", alongFt, 180);
        other.LastRunwayUse = Use(Runway("SFO", "1L"), Now - 110, Now - 75);
        other.TrueTrack = new TrueHeading(other.TrueTrack.Degrees + turnedDeg);

        AssertClosesOnly(closes, Evaluate(InPosition(runway, "B738"), runway, Now, other), DepartingAhead(null));
        Assert.Equal(closes, Row(InPosition(runway, "B738"), runway, other)?.Ahead is not null);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    public void TurnedRightAngledJustPastTheCrossing_IsNotAhead(double turnedDeg)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = ClimbingOut(Runway("SFO", "1L"), "B738", 5500, 150);
        other.TrueTrack = new TrueHeading(other.TrueTrack.Degrees + turnedDeg);
        Assert.Null(Row(InPosition(runway, "B738"), runway, other)?.Ahead);
    }

    /// <summary>A small turn lengthens the way to the path, and leaves the time.</summary>
    [Fact]
    public void TurnedLessThan30Degrees_IsTimedAlongItsTrack()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = ClimbingOut(Runway("SFO", "1L"), "B738", 3000, 150);
        other.TrueTrack = new TrueHeading(other.TrueTrack.Degrees + 25);
        double seconds = AheadOf(InPosition(runway, "B738"), runway, other).ReleasedInSeconds!.Value;
        double wayFt = ((5305 - 3000) / Math.Cos(25 * Math.PI / 180)) + 100 + (AircraftLengthFt("B738") / 2);
        Assert.Equal(wayFt / (other.GroundSpeed * GateTiming.KtSecondsToFt), seconds, 0.3);
    }

    [Fact]
    public void AirborneWithNoGroundSpeedShortOfThePath_HasNoTime()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = ClimbingOut(Runway("SFO", "1L"), "B738", 3000, 0);
        Assert.Null(AheadOf(InPosition(runway, "B738"), runway, other).ReleasedInSeconds);
    }

    /// <summary>33's traffic crossed the 28s' paths on its final, whatever it does over the runway.</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 800)]
    public void Oak33GoAroundOrLiftoff_LeavesThe28sOpen(bool goAround, double alongFt)
    {
        RunwayInfo own = Runway("OAK", "33");
        foreach (string departing in new[] { "28R", "28L" })
        {
            RunwayInfo runway = Runway("OAK", departing);
            AircraftState other = ClimbingOut(own, "C172", alongFt + 10, 65);
            if (goAround)
            {
                other.Phases = WithPhase(own, new GoAroundPhase());
            }

            other.LastRunwayUse = Use(own, null, Now);
            Assert.Empty(Evaluate(InPosition(runway, "C172"), runway, Now, other).Blocks);
            Assert.Null(Row(InPosition(runway, "C172"), runway, other)?.Ahead);
        }
    }

    /// <summary>Turned off its final before it reaches the 28s' paths, a go-around on 33 has 28R's still ahead, or has turned clear of it.</summary>
    [Theory]
    [InlineData(35, true)]
    [InlineData(-90, false)]
    public void Oak33GoAroundShortOfThe28s_ClosesOnlyWhileItsTrackMeetsThePath(double turnedDeg, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "33");
        AircraftState other = AirborneAt(own, "C172", -4250, 65, new GoAroundPhase());
        other.TrueTrack = new TrueHeading(own.TrueHeading.Degrees + turnedDeg);

        AssertClosesOnly(closes, Evaluate(InPosition(runway, "C172"), runway, Now, other), DepartingAhead(null));
        Assert.Equal(closes, Row(InPosition(runway, "C172"), runway, other)?.Ahead is not null);
    }

    /// <summary>From 15 a C172 into a headwind needs more than three minutes to be past the final to 12, 2.7 NM out.</summary>
    [Fact]
    public void DepartureThatNeedsOverThreeMinutesToPass_IsOpenAgainstAnArrivalEightMinutesOut()
    {
        RunwayInfo runway = Runway("OAK", "15");
        AircraftState departure = InPosition(runway, "C172");
        AircraftState arrival = OnFinalTo(Runway("OAK", "12"), "B738", 20, 140);
        var wind = new SurfaceWind(runway.TrueHeading.ToMagnetic(departure.Declination).Degrees, 13, null, Variable: false);

        GateResult result = EvaluateInWind(wind, departure, runway, Now, arrival);

        Assert.Empty(result.Blocks);
        double latestStart = LagSeconds + TakeoffTiming.NextArrivalSpareSeconds;
        double passSeconds = Now + (20 / 140.0 * 3600) - result.ClosesAtSeconds!.Value - latestStart;
        Assert.InRange(passSeconds, 181, 250);
    }

    /// <summary>A departure off <paramref name="own"/> on its initial climb, 20 s after its liftoff.</summary>
    private static AircraftState ClimbingOut(RunwayInfo own, string type, double alongFt, double groundSpeedKts)
    {
        AircraftState aircraft = AirborneAt(own, type, alongFt, groundSpeedKts, new InitialClimbPhase { Departure = new RunwayHeadingDeparture() });
        aircraft.LastRunwayUse = Use(own, Now - 55, Now - 20);
        return aircraft;
    }

    private static CrossingPreceding AheadOf(AircraftState departure, RunwayInfo runway, AircraftState other)
    {
        CrossingPreceding? ahead = Row(departure, runway, other)?.Ahead;
        Assert.NotNull(ahead);
        return ahead;
    }
}
