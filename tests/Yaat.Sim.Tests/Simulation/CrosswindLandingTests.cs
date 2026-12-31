using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// An arrival crabbed into a crosswind is lined up with the runway, so it keeps descending and lands. The level hold over
/// the runway is for a tight turn onto final that is still unfinished, and the descent after one is a normal one.
/// </summary>
public class CrosswindLandingTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/sfo-gusty-19l-landing-recording.yaat-bug-report-bundle.zip";

    /// <summary>How far from the centreline an arrival may touch down, either way.</summary>
    private const double MaxTouchdownOffsetFt = 50;

    private const int SecondsWatchedAfterTouchdown = 5;

    /// <summary>
    /// Two A319s on final to KSFO 19L in a gusty crosswind land. The recorded actions run to
    /// <paramref name="lastActionSeconds"/>: the reporter deleted UAL8374 a second later, after its go-around.
    /// Both touch down near the centreline and stay on the pavement, whose edge is 100 ft from it, while the crab comes out.
    /// </summary>
    [Theory]
    [InlineData("DAL9701", 200, 320, 320)]
    [InlineData("UAL8374", 380, 500, 443)]
    public void RecordedArrival_InAGustyCrosswind_Lands(string callsign, int fromSeconds, int toSeconds, int lastActionSeconds)
    {
        SimulationEngine engine = Restore(fromSeconds, lastActionSeconds);
        List<string> warnings = [];
        engine.WarningEmitted += (cs, warning) =>
        {
            if (cs == callsign)
            {
                warnings.Add(warning);
            }
        };

        RunwayInfo? runway = null;
        List<double> offsetsFt = [];
        for (int tick = 1; tick <= (toSeconds - fromSeconds) * SimulationEngine.PhysicsSubTickRate; tick++)
        {
            engine.ReplayOneSubTick();
            double t = fromSeconds + (tick / (double)SimulationEngine.PhysicsSubTickRate);
            AircraftState? aircraft = engine.FindAircraft(callsign);
            Assert.NotNull(aircraft);
            bool wentAround = aircraft.Phases?.Phases.OfType<GoAroundPhase>().Any() ?? false;
            Assert.False(wentAround, $"{callsign} went around at t={t}: {string.Join(" | ", warnings)}");

            if (aircraft.IsOnGround && (runway is null))
            {
                runway = aircraft.Phases?.AssignedRunway;
                Assert.NotNull(runway);
                Assert.Equal("19L", runway.Designator);
                output.WriteLine($"{callsign} touched down at t={t}, heading {aircraft.TrueHeading.Degrees:F1}");
            }

            if ((runway is not null) && (offsetsFt.Count <= SecondsWatchedAfterTouchdown * SimulationEngine.PhysicsSubTickRate))
            {
                offsetsFt.Add(CenterlineOffsetFt(aircraft, runway));
            }
        }

        Assert.True(runway is not null, $"{callsign} never touched down by t={toSeconds}");
        output.WriteLine($"{callsign} ft right of the centreline from touchdown: {string.Join(" ", offsetsFt.Select(o => $"{o:F0}"))}");
        Assert.InRange(offsetsFt[0], -MaxTouchdownOffsetFt, MaxTouchdownOffsetFt);
        Assert.All(offsetsFt, offsetFt => Assert.InRange(offsetFt, -75, 75));
    }

    /// <summary>
    /// In a steady wind square to the runway the crab is no unfinished turn: each arrival lands from a 3 mile final near the
    /// centreline, and never stays within 5 ft of one height for 3 s between 60 ft and touchdown.
    /// </summary>
    [Theory]
    [InlineData("A319")]
    [InlineData("B738")]
    [InlineData("C172")]
    public void SteadyCrosswind_LandsWithoutALevelHold(string aircraftType)
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand("SFO", "28R", aircraftType, "TST1", 3.0);
        Assert.NotNull(spawned);
        AircraftState aircraft = spawned.Aircraft;
        aircraft.IndicatedAirspeed = CategoryPerformance.ApproachSpeed(AircraftCategorization.Categorize(aircraftType));
        double windFromDeg = (spawned.Runway.TrueHeading.Degrees + 90.0) % 360.0;
        spawned.Engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = windFromDeg, Speed = 20 }] };

        List<Sample> samples = FlyToTouchdown(spawned, 300);

        List<Sample> low = [.. samples.Where(s => (s.AglFt <= 60) && !s.OnGround)];
        double farthestOffDeg = low.Where(s => s.Landing).Select(s => Math.Abs(s.OffHeldHeadingDeg)).DefaultIfEmpty(0).Max();
        output.WriteLine($"{aircraftType}: nose at most {farthestOffDeg:F2} deg off the crabbed heading, {low.Count} samples below 60 ft");
        double touchdownOffsetFt = samples.First(s => s.OnGround).OffsetFt;
        output.WriteLine($"{aircraftType}: touched down {touchdownOffsetFt:F1} ft right of the centreline");
        Assert.NotEmpty(low);
        const int samplesIn3Seconds = 3 * SimulationEngine.PhysicsSubTickRate;
        for (int i = 0; i + samplesIn3Seconds < low.Count; i++)
        {
            List<double> heights = [.. low.Skip(i).Take(samplesIn3Seconds + 1).Select(s => s.AglFt)];
            Assert.True(heights.Max() - heights.Min() > 5, $"{aircraftType} stayed level for 3 s from {heights[0]:F1} ft to {heights[^1]:F1} ft");
        }

        Assert.InRange(touchdownOffsetFt, -MaxTouchdownOffsetFt, MaxTouchdownOffsetFt);
    }

    /// <summary>
    /// A tight left turn onto final to KOAK 28R with 30 degrees to go over the threshold holds level until it is done; the
    /// A319 then descends no faster than 900 fpm and lands.
    /// </summary>
    [Fact]
    public void UnfinishedTurn_HoldsLevel_ThenDescendsAtTheGlidepathRate()
    {
        ShortFinalArrival.Spawned spawned = SpawnInAnUnfinishedTurn(30.0);

        List<Sample> samples = FlyToTouchdown(spawned, 60);

        int holdStart = samples.FindIndex(s => s.IsLevelHold);
        Assert.True(holdStart >= 0, "The unfinished turn began no level hold");
        List<Sample> held = [.. samples.Skip(holdStart).TakeWhile(s => s.IsLevelHold)];
        List<Sample> after = [.. samples.Skip(holdStart + held.Count).Where(s => !s.OnGround)];
        Assert.True(held.Count >= SimulationEngine.PhysicsSubTickRate, $"The hold lasted {held.Count} sub-ticks");
        Assert.NotEmpty(after);
        double steepestFpm = after.Max(s => -s.VerticalSpeedFpm);
        output.WriteLine($"held {held.Count} sub-ticks at {held[0].AglFt:F1} ft, then at most {steepestFpm:F0} fpm down");
        Assert.InRange(steepestFpm, 1, 900);
    }

    /// <summary>
    /// A snapshot taken in the last degrees of a level hold, when only the bank keeps it going, restores into the same hold: the
    /// aircraft flies on to the ground as the run that was not interrupted.
    /// </summary>
    [Fact]
    public void SnapshotInAHoldForTheBankAlone_RestoresToTheSameDescent()
    {
        const double turnLeftDeg = 30.0;
        ShortFinalArrival.Spawned live = SpawnInAnUnfinishedTurn(turnLeftDeg);
        while (!IsHeldForTheBankAlone(live))
        {
            Assert.False(live.Aircraft.IsOnGround, "no second ended in a hold for the bank alone");
            FlightOfOneSecond(live.Engine, live.Aircraft);
        }

        string json = JsonSerializer.Serialize(live.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        ShortFinalArrival.Spawned other = SpawnInAnUnfinishedTurn(turnLeftDeg);
        other.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState? restored = other.Engine.FindAircraft(live.Aircraft.Callsign);
        Assert.NotNull(restored);
        for (int second = 1; (second <= 60) && !live.Aircraft.IsOnGround; second++)
        {
            Assert.Equal(FlightOfOneSecond(live.Engine, live.Aircraft), FlightOfOneSecond(other.Engine, restored));
        }

        Assert.True(live.Aircraft.IsOnGround, "never touched down in 60 s");
    }

    /// <summary>An A319 at the KOAK 28R threshold with <paramref name="turnLeftDeg"/> of its left turn onto the runway to go.</summary>
    private static ShortFinalArrival.Spawned SpawnInAnUnfinishedTurn(double turnLeftDeg)
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand("OAK", "28R", "A319", "TST1", 0.04);
        Assert.NotNull(spawned);
        AircraftState aircraft = spawned.Aircraft;
        TrueHeading course = spawned.Runway.TrueHeading;
        aircraft.Position = GeoMath.ProjectPoint(aircraft.Position, new TrueHeading(course.Degrees - 90.0), 600.0 / GeoMath.FeetPerNm);
        aircraft.TrueHeading = new TrueHeading(course.Degrees + turnLeftDeg);
        aircraft.TrueTrack = aircraft.TrueHeading;
        return spawned;
    }

    /// <summary>Level above any flare with the nose within the 5 degrees that begin a hold and the bank past the 15 that end one.</summary>
    private bool IsHeldForTheBankAlone(ShortFinalArrival.Spawned arrival)
    {
        AircraftState aircraft = arrival.Aircraft;
        double noseOffDeg = arrival.Runway.TrueHeading.AbsAngleTo(aircraft.TrueHeading);
        double aglFt = aircraft.Altitude - arrival.Runway.ElevationFt;
        output.WriteLine($"{aircraft.Phases?.CurrentPhase?.Name}: {aglFt:F1} ft, nose {noseOffDeg:F1} off, bank {aircraft.BankAngle:F1}");
        return (aircraft.Phases?.CurrentPhase is LandingPhase)
            && (aglFt > 30)
            && (aircraft.VerticalSpeed == 0)
            && (noseOffDeg < 5)
            && (Math.Abs(aircraft.BankAngle) > 15);
    }

    /// <summary>The aircraft's position, height, vertical speed and heading at each sub-tick of one second.</summary>
    private static List<(LatLon Position, double AltitudeFt, double VerticalSpeedFpm, double HeadingDeg)> FlightOfOneSecond(
        SimulationEngine engine,
        AircraftState aircraft
    )
    {
        List<(LatLon, double, double, double)> flown = [];
        TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
            engine,
            _ => flown.Add((aircraft.Position, aircraft.Altitude, aircraft.VerticalSpeed, aircraft.TrueHeading.Degrees))
        );
        return flown;
    }

    /// <summary>One physics sub-tick of an arrival.</summary>
    private sealed record Sample(double AglFt, double VerticalSpeedFpm, double OffHeldHeadingDeg, double OffsetFt, bool Landing, bool OnGround)
    {
        /// <summary>Level above any flare: the vertical speed is zero in the flare only at the runway.</summary>
        public bool IsLevelHold => Landing && !OnGround && (AglFt > 30) && (VerticalSpeedFpm == 0);
    }

    /// <summary>The arrival's sub-ticks up to the first one on the ground; fails when it goes around or never lands.</summary>
    private static List<Sample> FlyToTouchdown(ShortFinalArrival.Spawned spawned, int limitSeconds)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = spawned;
        List<string> warnings = [];
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        List<Sample> samples = [];
        for (int t = 1; (t <= limitSeconds) && !aircraft.IsOnGround; t++)
        {
            TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
                engine,
                _ =>
                {
                    double crabDeg = FlightPhysics.SmoothedWindCorrectionAngleDeg(
                        aircraft,
                        engine.World.Weather,
                        runway.TrueHeading.Degrees,
                        engine.Scenario!.ElapsedSeconds
                    );
                    samples.Add(
                        new Sample(
                            aircraft.Altitude - runway.ElevationFt,
                            aircraft.VerticalSpeed,
                            new TrueHeading(runway.TrueHeading.Degrees + crabDeg).SignedAngleTo(aircraft.TrueHeading),
                            CenterlineOffsetFt(aircraft, runway),
                            aircraft.Phases?.CurrentPhase is LandingPhase,
                            aircraft.IsOnGround
                        )
                    );
                }
            );
            bool wentAround = aircraft.Phases?.Phases.OfType<GoAroundPhase>().Any() ?? false;
            Assert.False(wentAround, $"{aircraft.AircraftType} went around at t={t}: {string.Join(" | ", warnings)}");
        }

        Assert.True(aircraft.IsOnGround, $"{aircraft.AircraftType} never touched down in {limitSeconds} s");
        return samples;
    }

    /// <summary>The aircraft's distance from the runway's centreline in feet, positive to the right of it.</summary>
    private static double CenterlineOffsetFt(AircraftState aircraft, RunwayInfo runway) =>
        GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading)
        * GeoMath.FeetPerNm;

    private static SimulationEngine Restore(int seconds, int lastActionSeconds)
    {
        TestVnasData.EnsureInitialized();
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        Assert.NotNull(archive);
        TimedSnapshot? snapshot = archive.ReadSnapshotAt(seconds);
        Assert.NotNull(snapshot);
        Assert.Equal(seconds, snapshot.ElapsedSeconds);

        var groundData = RecordingGroundData.Evergreen("a crabbed arrival lands on today's KSFO");
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        SessionRecording recording = archive.ToBaseSessionRecording();
        engine.Replay(recording, 0);
        engine.RestoreFromSnapshot(snapshot.State);
        engine.ArmReplay([.. recording.Actions.Where(a => a.ElapsedSeconds <= lastActionSeconds)]);
        return engine;
    }
}
