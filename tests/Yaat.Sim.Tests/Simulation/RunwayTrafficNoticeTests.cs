using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>Which aircraft ahead on the runway a departing pilot notices: by its size, what it does, how far it is and the visibility.</summary>
public class RunwayTrafficNoticeTests
{
    public RunwayTrafficNoticeTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("C172", "fast", 3000)]
    [InlineData("C172", "side-on", 3000)]
    [InlineData("C172", "in line", 2000)]
    [InlineData("C172", "turning off", 1500)]
    [InlineData("B738", "fast", 6000)]
    [InlineData("B738", "side-on", 6000)]
    [InlineData("B738", "in line", 4500)]
    [InlineData("B738", "turning off", 3000)]
    [InlineData("B738", "stopped at an exit", 3000)]
    [InlineData("B77W", "fast", 8000)]
    [InlineData("B77W", "side-on", 8000)]
    [InlineData("B77W", "in line", 6000)]
    [InlineData("B77W", "turning off", 4000)]
    [InlineData("B738", "held after its exit", 3000)]
    [InlineData("B738", "pulled clear, its tail inside", 3000)]
    [InlineData("B738", "held after its exit, on the centreline", 4500)]
    [InlineData("B738", "off 28L, across", 6000)]
    public void IsNoticedInsideItsDistanceOnly(string type, string state, double limitFt)
    {
        Assert.True(Notices(Other(type, state, limitFt - 100), weather: null), "not noticed 100 ft inside its distance");
        Assert.False(Notices(Other(type, state, limitFt + 100), weather: null), "noticed 100 ft outside its distance");
    }

    [Fact]
    public void HalfTheVisibilityCapsTheDistance()
    {
        Assert.True(Notices(Other("B738", "fast", 2540), Visibility(1)));
        Assert.False(Notices(Other("B738", "fast", 2740), Visibility(1)));
    }

    [Fact]
    public void OneComingTowardHimIsNoticedAtAnyDistance()
    {
        AircraftState other = Other("B738", "in line", 9000);
        other.TrueHeading = Runway.TrueHeading.ToReciprocal();
        other.TrueTrack = other.TrueHeading;
        other.IndicatedAirspeed = 15;

        Assert.True(Notices(other, Visibility(10)));
        other.IndicatedAirspeed = 0;
        Assert.False(Notices(other, Visibility(10)), "one that stands still does not come toward him");
    }

    [Theory]
    [InlineData(15, 10, true)]
    [InlineData(25, 10, false)]
    [InlineData(0, 3, false)]
    public void OneComesTowardHimOnlyOnATrackAtHim_AndWithinTheVisibility(double offDeg, int statuteMiles, bool noticed)
    {
        AircraftState other = Other("B738", "in line", 9000);
        other.TrueTrack = new TrueHeading(Runway.TrueHeading.Degrees + 180 + offDeg);
        other.IndicatedAirspeed = 15;

        Assert.Equal(noticed, Notices(other, Visibility(statuteMiles)));
    }

    [Theory]
    [InlineData("reported")]
    [InlineData("looking for it")]
    public void OneNamedByATrafficAdvisoryIsNoticedAtAnyDistance(string how)
    {
        AircraftState other = Other("B738", "in line", 9000);
        AircraftState pilot = Pilot();
        Assert.False(Notices(pilot, other, Visibility(10)));

        if (how == "reported")
        {
            pilot.Approach.LastReportedTrafficCallsign = other.Callsign;
        }
        else
        {
            pilot.PendingObservations.Add(new TrafficAcquisitionObservation(other.Callsign, 0, false));
        }

        Assert.True(Notices(pilot, other, Visibility(10)));
    }

    private static RunwayInfo Runway => NavigationDatabase.Instance.GetRunway("SFO", "28R")!;

    private static bool Notices(AircraftState other, WeatherProfile? weather) => Notices(Pilot(), other, weather);

    private static bool Notices(AircraftState pilot, AircraftState other, WeatherProfile? weather)
    {
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("no SFO layout");
        return RunwayTrafficNotice.Notices(new RunwayLookout(pilot, pilot.Position, Runway, layout, weather), other);
    }

    private static WeatherProfile Visibility(int statuteMiles) => new() { Metars = [$"KSFO 011756Z 28010KT {statuteMiles}SM CLR 15/10 A3000"] };

    private static AircraftState Pilot() => OnTheRunway("SWA200", "B738", 0);

    private static AircraftState Other(string type, string state, double aheadFt)
    {
        AircraftState other = OnTheRunway("SWA300", type, aheadFt);
        (Phase phase, double turnedDeg, double kts) = state switch
        {
            "fast" => ((Phase)new LandingPhase(), 0.0, 35.0),
            "side-on" => (new LineUpPhase(), 90, 0),
            "in line" => (new LinedUpAndWaitingPhase(), 0, 0),
            "turning off" => (ExitPhaseFixture.ExitOffTheCentreline(Runway), 45, 15),
            "stopped at an exit" => (ExitPhaseFixture.ExitOffTheCentreline(Runway), 45, 0),
            "off 28L, across" => (ExitPhaseFixture.ExitOffTheCentreline(NavigationDatabase.Instance.GetRunway("SFO", "28L")!), 90, 15),
            "held after its exit" or "held after its exit, on the centreline" => (new HoldingAfterExitPhase("28R", "K", null, "28L"), 45, 0),
            "pulled clear, its tail inside" => (new HoldingInPositionPhase("28L", "28R"), 45, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "no such state"),
        };
        bool isOnTheCentreline = state.EndsWith("on the centreline", StringComparison.Ordinal);
        phase.Status = PhaseStatus.Active;
        other.Phases = new PhaseList
        {
            AssignedRunway = state.StartsWith("off 28L", StringComparison.Ordinal) ? NavigationDatabase.Instance.GetRunway("SFO", "28L") : Runway,
        };
        other.Phases.Add(phase);
        other.TrueHeading = new TrueHeading(Runway.TrueHeading.Degrees + (isOnTheCentreline ? 0 : turnedDeg));
        other.TrueTrack = other.TrueHeading;
        other.IndicatedAirspeed = kts;
        if (phase is HoldingAfterExitPhase)
        {
            phase.OnStart(CommandDispatcher.BuildMinimalContext(other, ActiveRunways.Empty));
        }

        if ((phase is HoldingAfterExitPhase or HoldingInPositionPhase) && !isOnTheCentreline)
        {
            PutAbeam(other, aheadFt);
        }

        return other;
    }

    /// <summary>Beside the centreline, as far from the pilot's place as it was on it.</summary>
    private static void PutAbeam(AircraftState other, double awayFt)
    {
        const double AbeamFt = 150;
        LatLon foot = GateTraffic.PointAlong(Runway, Math.Sqrt((awayFt * awayFt) - (AbeamFt * AbeamFt)));
        other.Position = GeoMath.ProjectPoint(foot, new TrueHeading(Runway.TrueHeading.Degrees + 90), AbeamFt / GeoMath.FeetPerNm);
    }

    private static AircraftState OnTheRunway(string callsign, string type, double alongFt) =>
        new()
        {
            Callsign = callsign,
            AircraftType = type,
            Position = GateTraffic.PointAlong(Runway, alongFt),
            TrueHeading = Runway.TrueHeading,
            TrueTrack = Runway.TrueHeading,
            Altitude = Runway.ElevationFt,
            IsOnGround = true,
        };
}
