using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Recording: C1-ZOA-05, Area South sequencing. UAL1926 climbs to FL310 at a shallow rate, so its live altitude comes within
/// 200 ft of the assigned one between two ERAM sweeps while the swept altitude CRC shows is still below the band. "Reached"
/// set then reads as a <c>-</c> (below an altitude already reached) just before level-off.
/// </summary>
public class Yaat4750ReachedAltitudeReplayTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/eram-reached-altitude-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "UAL1926";
    private const int AssignedFeet = 31000;
    private const int ReplayStartSeconds = 1175;
    private const int ReplayStopSeconds = 1220;

    [Fact]
    public void UAL1926_IsNotReached_WhileTheSweptAltitudeIsBelowTheBand()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        using (archive)
        {
            SimLogBuilder.CreateForTest(output).InitializeSimLog();
            var engine = new SimulationEngine(
                RecordingGroundData.VersionPinned(RecordingPath, "a level-off at the second the recorded session flew it"),
                PushPlanStore.CreateShipped()
            );
            engine.Replay(archive.ToBaseSessionRecording(), ReplayStartSeconds);

            AircraftState? start = engine.FindAircraft(Callsign);
            Assert.NotNull(start);
            Assert.Equal(AssignedFeet, start.FlightPlan.EramAltitudeFeet);
            Assert.False(start.Eram.ReachedAssignedAltitude);

            const int BandFloorFeet = AssignedFeet - EramConformanceKey.ToleranceFeet;
            int secondsLiveAheadOfSweep = 0;
            for (int t = ReplayStartSeconds; t <= ReplayStopSeconds; t++)
            {
                AircraftState? ac = engine.FindAircraft(Callsign);
                Assert.NotNull(ac);
                double? swept = ac.Eram.LastEramSweep?.AltitudeFt;
                bool reached = ac.Eram.ReachedAssignedAltitude;
                output.WriteLine($"t={t} live={ac.Altitude:F0} swept={swept:F0} reached={reached}");

                Assert.NotNull(swept);
                if ((ac.Altitude >= BandFloorFeet) && (swept < BandFloorFeet))
                {
                    secondsLiveAheadOfSweep++;
                }
                Assert.False(reached && (swept < BandFloorFeet), $"t={t}: reached, with the last sweep at {swept:F0} ft");
                engine.ReplayOneSecond();
            }

            // The window holds the fault's staging and the level-off, or the loop above proved nothing.
            Assert.True(secondsLiveAheadOfSweep > 0, "The live altitude never entered the band ahead of the swept one.");
            Assert.True(engine.FindAircraft(Callsign)!.Eram.ReachedAssignedAltitude);
        }
    }
}
