using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3423, replayed from the S2-SFO-3 bundle: SKW862 (CRJ7) landed on SFO 28R and turned off onto T, a long gentle curve
/// drawn as straight chords turning 1-4° at each node (about a 1,600 ft radius). Twice on the turn-off the establish-straight
/// gate in <see cref="GroundNavigator"/> dropped it from about 28 kt to <see cref="GroundNavigator.ReacquireSpeedKts"/>: once
/// when pure pursuit's track on the curve drifted 4.5 ft inside a chord's line, once after an early arrival at a 4° bend left
/// it 9 ft off the next chord's line (the YAAT-485 case). The turn-off averaged 15 kt where the navigator's own plan held 26-30 kt.
/// A landing aircraft exits the runway without delay (AIM 4-3-21.a).
/// </summary>
public class Issue1429SfoTurnOffOntoTSpeedTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1429-sfo-taxi-curve-speed-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "SKW862";
    private const string ExitPhaseName = "Runway Exit";

    /// <summary>During SKW862's rollout on 28R, before the exit phase starts (recorded at t=1288).</summary>
    private const double StartSecond = 1280;

    /// <summary>The last second checked; the recording finished the exit at about t=1337.</summary>
    private const int LastSecond = 1400;

    /// <summary>
    /// The turn-off's average speed it must reach: between the 13-30 kt taxiway range (AC 150/5300-13B §1.5, "Taxiway") and the
    /// 26-30 kt the navigator planned along this curve, well above the 15 kt the gate left it.
    /// </summary>
    private const double MinAverageKts = 20.0;

    [Fact]
    public void TurnOffOntoT_FlownWithoutCrawling()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        TestVnasData.EnsureInitialized();
        var groundData = RecordingGroundData.Evergreen("a runway turn-off along a gentle chord-chain curve on today's SFO");
        if ((recording is null) || (groundData.GetLayout("SFO") is null))
        {
            return;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, StartSecond);

        double? startedAt = null;
        double? endedAt = null;
        double exitFt = 0;
        double minGs = double.MaxValue;
        LatLon? last = null;
        int subTicks = (int)((LastSecond - StartSecond) * SimulationEngine.PhysicsSubTickRate);
        for (int i = 1; (i <= subTicks) && (endedAt is null); i++)
        {
            engine.ReplayOneSubTick();
            double t = StartSecond + (i / (double)SimulationEngine.PhysicsSubTickRate);
            AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
            bool exiting = aircraft.Phases?.CurrentPhase?.Name == ExitPhaseName;

            // Measured from where the exit has slowed to taxi speed, so the rollout's own deceleration is not counted.
            if (exiting && (startedAt is null) && (aircraft.GroundSpeed <= CategoryPerformance.TaxiSpeed(AircraftCategory.Jet)))
            {
                startedAt = t;
                last = aircraft.Position;
                continue;
            }

            if (startedAt is null)
            {
                continue;
            }

            if (!exiting)
            {
                endedAt = t;
                break;
            }

            exitFt += GeoMath.DistanceNm(last!.Value, aircraft.Position) * GeoMath.FeetPerNm;
            minGs = Math.Min(minGs, aircraft.GroundSpeed);
            last = aircraft.Position;
        }

        Assert.True(startedAt is not null, $"{Callsign} never started its runway exit at taxi speed by t={LastSecond}");
        Assert.True(endedAt is not null, $"{Callsign} started its exit at t={startedAt:F2} and was still exiting at t={LastSecond}");
        double seconds = endedAt!.Value - startedAt!.Value;
        double averageKts = exitFt / GeoMath.FeetPerNm / (seconds / 3600.0);
        output.WriteLine(
            $"exit onto T: {exitFt:F0} ft in {seconds:F1} s (t={startedAt:F2}-{endedAt:F2}), average {averageKts:F1} kt, min GS {minGs:F1} kt"
        );
        Assert.True(
            averageKts >= MinAverageKts,
            $"{Callsign} turned off 28R onto T ({exitFt:F0} ft) in {seconds:F1} s, average {averageKts:F1} kt (min GS {minGs:F1} kt), "
                + $"below {MinAverageKts} kt"
        );
    }
}
