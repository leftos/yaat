using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Replay of the OAK session where N7LJ (LJ45) slowed to a creep on B, near node 193, and the instant creep turn recorded a
/// yaw rate the ramp could not brake from in the turn still to go once it sped back up: the nose swung away from its steer
/// target instead of settling on it.
/// </summary>
public class OakN7ljCreepHandoffReplayTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/oak-n7lj-hs28r-b-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "N7LJ";
    private const double NearStopSecond = 1166;
    private const double WatchedSeconds = 10;

    [Fact]
    public void AfterTheNearStopOnB_TheNoseNeverTurnsAwayFromItsTarget()
    {
        TestVnasData.EnsureInitialized();
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        Assert.NotNull(recording);
        var groundData = RecordingGroundData.Evergreen("a creep hand-off must not swing the nose away from its steer target");
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, NearStopSecond);

        double awayDeg = 0;
        for (double t = NearStopSecond; t < (NearStopSecond + WatchedSeconds); t += 0.25)
        {
            double headingBefore = Aircraft(engine).TrueHeading.Degrees;
            engine.ReplayOneSubTick();
            AircraftState ac = Aircraft(engine);
            if ((ac.Phases?.CurrentPhase is not TaxiingPhase) || (ac.Targets.TargetTrueHeading is not { } target))
            {
                continue;
            }

            double errDeg = GeoMath.SignedBearingDifference(headingBefore, target.Degrees);
            double turnedDeg = GeoMath.SignedBearingDifference(headingBefore, ac.TrueHeading.Degrees);
            if ((errDeg * turnedDeg) < 0)
            {
                awayDeg += Math.Abs(turnedDeg);
            }
        }

        output.WriteLine($"{Callsign} turned {awayDeg:F2} deg away from its steer target over {WatchedSeconds:F0} s from t={NearStopSecond}");
        Assert.True(awayDeg <= 3.0, $"{Callsign} turned {awayDeg:F2} deg away from its steer target after the near-stop at node 193");
    }

    private static AircraftState Aircraft(SimulationEngine engine) =>
        engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} not in the replay");
}
