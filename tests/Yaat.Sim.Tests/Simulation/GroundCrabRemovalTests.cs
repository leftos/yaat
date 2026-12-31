using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// An A319 that touches down crabbed on KSFO 28R in a steady 20 kt wind square to the runway swings its nose onto the runway
/// in two seconds while it keeps rolling along it, whichever kind of landing it makes.
/// </summary>
public class GroundCrabRemovalTests(ITestOutputHelper output)
{
    private const int WindKts = 20;
    private const int TicksPerSecond = SimulationEngine.PhysicsSubTickRate;

    /// <summary>One physics sub-tick on the ground.</summary>
    private sealed record Sample(double OffsetFt, double NoseOffTargetDeg, double? SecondsLeft, LatLon Position, double HeadingDeg, double TrackDeg);

    [Theory]
    [InlineData("CLAND")]
    [InlineData("TG")]
    [InlineData("SG")]
    public void CrabbedTouchdown_SwingsTheNose_AndHoldsTheTrack(string clearance)
    {
        ShortFinalArrival.Spawned arrival = Spawn(clearance, WindKts);
        List<Sample> samples = FlyToTouchdown(arrival);
        while (samples.Count <= 3 * TicksPerSecond)
        {
            samples.AddRange(TickOneSecond(arrival.Engine, arrival.Aircraft, arrival.Runway));
        }

        output.WriteLine($"{clearance} ft right of the centreline: {string.Join(" ", samples.Select(s => $"{s.OffsetFt:F1}"))}");
        output.WriteLine($"{clearance} nose off its target, deg: {string.Join(" ", samples.Select(s => $"{s.NoseOffTargetDeg:F1}"))}");
        Assert.True(samples[0].NoseOffTargetDeg > 5, $"{clearance} touched down with the nose {samples[0].NoseOffTargetDeg:F1} deg off");
        double touchdownOffsetFt = samples[0].OffsetFt;
        Assert.All(samples.Take((3 * TicksPerSecond) + 1), s => Assert.InRange(s.OffsetFt - touchdownOffsetFt, -15, 15));
        Assert.InRange(samples[(9 * TicksPerSecond) / 4].NoseOffTargetDeg, 0, 1);
    }

    /// <summary>
    /// A touch-and-go that begins over the threshold with its turn onto the runway unfinished has no crab to take out: the
    /// nose turns at the ground rate. The wind blows down the runway, so nose and track differ all the same.
    /// </summary>
    [Fact]
    public void TouchAndGoStillTurning_StartsNoRemoval()
    {
        ShortFinalArrival.Spawned arrival = Spawn("TG", WindKts);
        AircraftState aircraft = arrival.Aircraft;
        TrueHeading course = arrival.Runway.TrueHeading;
        arrival.Engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = course.Degrees, Speed = WindKts }] };
        var threshold = new LatLon(arrival.Runway.ThresholdLatitude, arrival.Runway.ThresholdLongitude);
        aircraft.Position = GeoMath.ProjectPoint(threshold, course, 0.01);
        aircraft.Altitude = arrival.Runway.ElevationFt + 40;
        aircraft.TrueHeading = new TrueHeading(course.Degrees + 90.0);
        aircraft.TrueTrack = new TrueHeading(course.Degrees + 98.0);

        List<Sample> samples = FlyToTouchdown(arrival);
        samples.AddRange(TickOneSecond(arrival.Engine, aircraft, arrival.Runway));

        output.WriteLine($"nose off its target, deg: {string.Join(" ", samples.Select(s => $"{s.NoseOffTargetDeg:F1}"))}");
        Assert.True(samples[0].NoseOffTargetDeg > 60, $"the touch-and-go began with the nose {samples[0].NoseOffTargetDeg:F1} deg off");
        Assert.All(samples, s => Assert.Null(s.SecondsLeft));
        Assert.All(samples, s => Assert.Equal(s.HeadingDeg, s.TrackDeg));
    }

    /// <summary>
    /// A nose 30 degrees off the runway is inside the largest crab, but with the track as far off it is an unfinished turn: no
    /// removal starts, so the track does not jump onto the runway.
    /// </summary>
    [Fact]
    public void TouchAndGoStillTurning_InsideTheLargestCrab_KeepsItsTrack()
    {
        ShortFinalArrival.Spawned arrival = Spawn("TG", 10);
        AircraftState aircraft = arrival.Aircraft;
        TrueHeading course = arrival.Runway.TrueHeading;
        var threshold = new LatLon(arrival.Runway.ThresholdLatitude, arrival.Runway.ThresholdLongitude);
        aircraft.Position = GeoMath.ProjectPoint(threshold, course, 0.01);
        aircraft.Altitude = arrival.Runway.ElevationFt + 40;
        aircraft.TrueHeading = new TrueHeading(course.Degrees + 30.0);
        aircraft.TrueTrack = new TrueHeading(course.Degrees + 26.0);

        List<(bool OnGround, TrueHeading Track, double? SecondsLeft)> ticks = [(false, aircraft.TrueTrack, null)];
        for (int t = 1; t <= 3; t++)
        {
            TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
                arrival.Engine,
                _ => ticks.Add((aircraft.IsOnGround, aircraft.TrueTrack, aircraft.Ground.CrabRemovalSecondsLeft))
            );
        }

        output.WriteLine($"track off the runway, deg: {string.Join(" ", ticks.Select(s => $"{course.SignedAngleTo(s.Track):F1}"))}");
        int touchdown = ticks.FindIndex(s => s.OnGround);
        Assert.True(touchdown > 0, "the touch-and-go never touched down");
        Assert.True(ticks[touchdown - 1].Track.AbsAngleTo(course) > 20, "the turn was finished before the touchdown");
        Assert.All(ticks, s => Assert.Null(s.SecondsLeft));
        Assert.InRange(ticks[touchdown].Track.AbsAngleTo(ticks[touchdown - 1].Track), 0, 8);
    }

    /// <summary>The wheels start at the speed over the ground the aircraft had in the air, not at the smaller one along its nose.</summary>
    [Fact]
    public void CrabbedTouchdown_KeepsTheSpeedOverTheGround()
    {
        ShortFinalArrival.Spawned arrival = Spawn("C172", "CLAND", new WindFrom(90, WindKts));
        AircraftState aircraft = arrival.Aircraft;
        aircraft.IndicatedAirspeed = 60;
        double airborneKts = 0;
        double? onWheelsKts = null;
        for (int t = 1; (t <= 300) && (onWheelsKts is null); t++)
        {
            TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
                arrival.Engine,
                _ =>
                {
                    if (!aircraft.IsOnGround)
                    {
                        airborneKts = aircraft.GroundSpeed;
                    }
                    else
                    {
                        onWheelsKts ??= aircraft.GroundSpeed;
                    }
                }
            );
        }

        Assert.NotNull(onWheelsKts);
        output.WriteLine($"{airborneKts:F2} kt over the ground before the touchdown, {onWheelsKts:F2} kt after it");
        Assert.InRange(onWheelsKts.Value - airborneKts, -1, 1);
    }

    /// <summary>
    /// A C172 so slow over the ground that it hands off to the runway exit while its crab still comes out: the exit steers along
    /// the runway, not along the nose, and leaves on the side it would leave on in calm air.
    /// </summary>
    [Fact]
    public void HandoffDuringTheRemoval_KeepsTheRunwaysHeading()
    {
        Handoff crabbed = FlyToTheRunwayExit(Spawn("C172", "CLAND", new WindFrom(27, 46)));
        Handoff calm = FlyToTheRunwayExit(Spawn("C172", "CLAND", new WindFrom(27, 0)));

        output.WriteLine($"crabbed: {crabbed}");
        output.WriteLine($"calm: {calm}");
        Assert.InRange(crabbed.SecondsLeft ?? 0, 0.25, 2);
        Assert.True(crabbed.NoseOffRunwayDeg > 5, $"the nose was {crabbed.NoseOffRunwayDeg:F1} deg off the runway at the handoff");
        Assert.Equal(crabbed.RunwayDeg, crabbed.Exit.RunwayHeadingDeg, 0.001);
        Assert.Equal(calm.Exit.InferredSideValue, crabbed.Exit.InferredSideValue);
        Assert.InRange(crabbed.FarthestTrackOffDeg, 0, 10);
    }

    private sealed record Handoff(
        RunwayExitPhaseDto Exit,
        double RunwayDeg,
        double NoseOffRunwayDeg,
        double? SecondsLeft,
        double FarthestTrackOffDeg
    );

    /// <summary>Flies the arrival to the first sub-tick of its runway exit and watches its track for the 2 s after that.</summary>
    private static Handoff FlyToTheRunwayExit(ShortFinalArrival.Spawned arrival)
    {
        AircraftState aircraft = arrival.Aircraft;
        TrueHeading runway = arrival.Runway.TrueHeading;
        Handoff? handoff = null;
        int watched = 0;
        for (int t = 1; (t <= 600) && (watched <= 2 * TicksPerSecond); t++)
        {
            TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
                arrival.Engine,
                _ =>
                {
                    if ((handoff is null) && (aircraft.Phases?.CurrentPhase is RunwayExitPhase exit))
                    {
                        double noseOffDeg = runway.AbsAngleTo(aircraft.TrueHeading);
                        var dto = (RunwayExitPhaseDto)exit.ToSnapshot();
                        handoff = new Handoff(dto, runway.Degrees, noseOffDeg, aircraft.Ground.CrabRemovalSecondsLeft, 0);
                    }

                    if ((handoff is not null) && (watched++ <= 2 * TicksPerSecond))
                    {
                        double trackOffDeg = runway.AbsAngleTo(aircraft.TrueTrack);
                        handoff = handoff with { FarthestTrackOffDeg = Math.Max(handoff.FarthestTrackOffDeg, trackOffDeg) };
                    }
                }
            );
        }

        Assert.NotNull(handoff);
        return handoff;
    }

    [Fact]
    public void SnapshotDuringTheRemoval_RestoresToTheSameRoll()
    {
        ShortFinalArrival.Spawned live = Spawn("CLAND", WindKts);
        FlyToTouchdown(live);
        // The second the arrival touches down in ends about halfway through the removal.
        Assert.InRange(live.Aircraft.Ground.CrabRemovalSecondsLeft ?? 0, 0.5, 1.5);

        string json = JsonSerializer.Serialize(live.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        ShortFinalArrival.Spawned other = Spawn("CLAND", WindKts);
        other.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState? restored = other.Engine.FindAircraft(live.Aircraft.Callsign);
        Assert.NotNull(restored);

        for (int second = 1; second <= 5; second++)
        {
            List<Sample> expected = TickOneSecond(live.Engine, live.Aircraft, live.Runway);
            Assert.Equal(expected, TickOneSecond(other.Engine, restored, live.Runway));
        }
    }

    [Fact]
    public void NoWind_StartsNoRemoval()
    {
        ShortFinalArrival.Spawned arrival = Spawn("CLAND", 0);

        List<Sample> samples = FlyToTouchdown(arrival);
        samples.AddRange(TickOneSecond(arrival.Engine, arrival.Aircraft, arrival.Runway));

        Assert.All(samples, s => Assert.Null(s.SecondsLeft));
    }

    /// <summary>A steady wind from <paramref name="OffCourseDeg"/> to the right of the runway's heading.</summary>
    private readonly record struct WindFrom(double OffCourseDeg, int Kts);

    private static ShortFinalArrival.Spawned Spawn(string clearance, int windKts) => Spawn("A319", clearance, new WindFrom(90, windKts));

    private static ShortFinalArrival.Spawned Spawn(string aircraftType, string clearance, WindFrom wind)
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand("SFO", "28R", aircraftType, "TST1", 3.0);
        Assert.NotNull(spawned);
        spawned.Aircraft.IndicatedAirspeed = CategoryPerformance.ApproachSpeed(AircraftCategorization.Categorize(aircraftType));
        double windFromDeg = (spawned.Runway.TrueHeading.Degrees + wind.OffCourseDeg) % 360.0;
        spawned.Engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = windFromDeg, Speed = wind.Kts }] };
        CommandResult result = spawned.Engine.SendCommand(spawned.Aircraft.Callsign, clearance);
        Assert.True(result.Success, $"{clearance} failed: {result.Message}");
        return spawned;
    }

    /// <summary>Flies the arrival to the end of the second it touches down in; the samples begin at its first sub-tick on the ground.</summary>
    private static List<Sample> FlyToTouchdown(ShortFinalArrival.Spawned arrival)
    {
        for (int t = 1; t <= 300; t++)
        {
            List<Sample> onGround = TickOneSecond(arrival.Engine, arrival.Aircraft, arrival.Runway);
            if (onGround.Count > 0)
            {
                return onGround;
            }
        }

        Assert.Fail("The arrival never touched down");
        return [];
    }

    /// <summary>Runs one second and returns the aircraft's sub-ticks on the ground in it.</summary>
    private static List<Sample> TickOneSecond(SimulationEngine engine, AircraftState aircraft, RunwayInfo runway)
    {
        List<Sample> samples = [];
        TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
            engine,
            _ =>
            {
                if (aircraft.IsOnGround)
                {
                    samples.Add(Observe(aircraft, runway));
                }
            }
        );
        return samples;
    }

    private static Sample Observe(AircraftState aircraft, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        TrueHeading target = aircraft.Targets.TargetTrueHeading ?? runway.TrueHeading;
        return new Sample(
            GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading) * GeoMath.FeetPerNm,
            target.AbsAngleTo(aircraft.TrueHeading),
            aircraft.Ground.CrabRemovalSecondsLeft,
            aircraft.Position,
            aircraft.TrueHeading.Degrees,
            aircraft.TrueTrack.Degrees
        );
    }
}
