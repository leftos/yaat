using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// An A319 vectored onto the KSFO 28R localizer below the glideslope, in a steady 20 kt wind square to the course: its nose
/// stays crabbed off the course, its track is on it, so it is established, captures the glideslope and lands.
/// </summary>
public class CrosswindApproachCaptureTests(ITestOutputHelper output)
{
    private const int WindKts = 20;
    private const int LimitSeconds = 900;

    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    public void ClearedApproach_JoinedFromBelow_CapturesTheGlideslopeAndLands(int windOffCourseDeg)
    {
        FatFinalHarness arrival = OnAVector(windOffCourseDeg);
        Send(arrival, "CAPP I28R");

        FlyToTheRunway(arrival);
    }

    /// <summary>A lateral-only join holds its altitude on the localizer; the approach clearance given there lets it descend.</summary>
    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    public void LocalizerJoin_ClearedLater_CapturesTheGlideslopeAndLands(int windOffCourseDeg)
    {
        FatFinalHarness arrival = OnAVector(windOffCourseDeg);
        double altitudeFt = arrival.Aircraft.Altitude;
        Send(arrival, "JLOC I28R");
        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is FinalApproachPhase, LimitSeconds);
        for (int t = 0; t < 20; t++)
        {
            arrival.Engine.TickOneSecond();
        }

        Assert.Equal(altitudeFt, arrival.Aircraft.Altitude, 1.0);
        Send(arrival, "CAPP I28R");

        FlyToTheRunway(arrival);
    }

    private static FatFinalHarness OnAVector(int windOffCourseDeg)
    {
        var arrival = FatFinalHarness.Build(
            new FinalPlacement
            {
                AirportId = "SFO",
                RunwayId = "28R",
                AlongNm = 14,
                OffsetNm = 2,
                MagneticHeading = 255,
                AltitudeFt = 3000,
            }
        );
        arrival.Aircraft.AircraftType = "A319";
        double windFromDeg = (arrival.Runway.TrueHeading.Degrees + windOffCourseDeg + 360.0) % 360.0;
        arrival.Engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = windFromDeg, Speed = WindKts }] };
        return arrival;
    }

    private static void Send(FatFinalHarness arrival, string command)
    {
        CommandResult result = arrival.Engine.SendCommand(FatFinalHarness.Callsign, command);
        Assert.True(result.Success, $"{command} failed: {result.Message}");
    }

    /// <summary>Flies the arrival, cleared to land once on final, to the ground: no go-around, the glideslope captured on the way.</summary>
    private void FlyToTheRunway(FatFinalHarness arrival)
    {
        AircraftState aircraft = arrival.Aircraft;
        double? capturedNm = null;
        bool clearedToLand = false;
        for (int t = 1; (t <= LimitSeconds) && !aircraft.IsOnGround; t++)
        {
            arrival.Engine.TickOneSecond();
            bool wentAround = aircraft.Phases?.Phases.OfType<GoAroundPhase>().Any() ?? false;
            string warnings = string.Join(" | ", arrival.Warnings);
            Assert.False(wentAround, $"went around at t={t}, {arrival.DistanceToThresholdNm():F1} nm out: {warnings}");
            if (aircraft.Phases?.CurrentPhase is not FinalApproachPhase final)
            {
                continue;
            }

            if (!clearedToLand)
            {
                Send(arrival, "CLAND");
                clearedToLand = true;
            }

            if ((capturedNm is null) && ((FinalApproachPhaseDto)final.ToSnapshot()).GsCaptured)
            {
                capturedNm = arrival.DistanceToThresholdNm();
                double noseOffDeg = arrival.Runway.TrueHeading.SignedAngleTo(aircraft.TrueHeading);
                double trackOffDeg = arrival.Runway.TrueHeading.SignedAngleTo(aircraft.TrueTrack);
                output.WriteLine($"captured {capturedNm:F1} nm out, nose {noseOffDeg:F1}, track {trackOffDeg:F1} deg off the course");
            }
        }

        Assert.True(aircraft.IsOnGround, $"never landed in {LimitSeconds} s");
        Assert.True(capturedNm is not null, "the glideslope was never captured");
        Assert.InRange(capturedNm.Value, 5, 14);
    }
}
