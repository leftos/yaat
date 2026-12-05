using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3424, replayed from the S2-SFO-3 bundle: AAL436 crawled through the L-F connector (taxiway LF), a gentle curve drawn
/// as a chain of 37-97 ft straight chords turning 2.5-12° at each node (about a 530 ft radius). Pure pursuit tracks the
/// curve a few feet inside each chord's line, the establish-straight gate in <see cref="GroundNavigator"/> reads that as
/// "off the line" past <see cref="GroundNavigator.ReacquireOffsetFt"/> and holds the aircraft to
/// <see cref="GroundNavigator.ReacquireSpeedKts"/>, so it sawtoothed between 5 and 9 kt for 77 s over 786 ft. A taxiway is
/// flown at 13-30 kt (AC 150/5300-13B §1.5, "Taxiway"), and nothing in the navigator's own speed plan asked for less.
/// </summary>
public class Issue1429SfoLfConnectorSpeedTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1429-sfo-taxi-curve-speed-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "AAL436";
    private const string Connector = "LF";

    /// <summary>Just after AAL436's last taxi instruction (TAXI H G L LF F 28L at t=1682), before it reaches LF (recorded at t=1801).</summary>
    private const double StartSecond = 1683;

    /// <summary>The last second checked; the recording left LF at about t=1878.</summary>
    private const int LastSecond = 1900;

    /// <summary>The low end of the typical taxiway speed range (AC 150/5300-13B §1.5, "Taxiway": 13 to 30 kt).</summary>
    private const double MinAverageKts = 13.0;

    [Fact]
    public void LfConnector_FlownAtTaxiwaySpeed()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        TestVnasData.EnsureInitialized();
        var groundData = RecordingGroundData.Evergreen("a gentle chord-chain curve on today's SFO is flown at taxiway speed");
        if ((recording is null) || (groundData.GetLayout("SFO") is null))
        {
            return;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, StartSecond);

        double? enteredAt = null;
        double? leftAt = null;
        double onConnectorFt = 0;
        double minGs = double.MaxValue;
        int reacquireSubTicks = 0;
        LatLon? last = null;
        int subTicks = (int)((LastSecond - StartSecond) * SimulationEngine.PhysicsSubTickRate);
        for (int i = 1; (i <= subTicks) && (leftAt is null); i++)
        {
            engine.ReplayOneSubTick();
            double t = StartSecond + (i / (double)SimulationEngine.PhysicsSubTickRate);
            AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
            bool onConnector = aircraft.Ground.AssignedTaxiRoute?.CurrentSegment?.TaxiwayName == Connector;
            if (onConnector)
            {
                enteredAt ??= t;
                if (last is { } previous)
                {
                    onConnectorFt += GeoMath.DistanceNm(previous, aircraft.Position) * GeoMath.FeetPerNm;
                }

                minGs = Math.Min(minGs, aircraft.GroundSpeed);
                if (aircraft.Ground.LastNavDiag is { } diag && (diag.TargetSpeedKts <= GroundNavigator.ReacquireSpeedKts))
                {
                    reacquireSubTicks++;
                }

                last = aircraft.Position;
            }
            else if (enteredAt is not null)
            {
                leftAt = t;
            }
        }

        Assert.True(enteredAt is not null, $"{Callsign} never reached {Connector} by t={LastSecond}");
        Assert.True(leftAt is not null, $"{Callsign} entered {Connector} at t={enteredAt:F2} and was still on it at t={LastSecond}");
        double seconds = leftAt!.Value - enteredAt!.Value;
        double averageKts = onConnectorFt / GeoMath.FeetPerNm / (seconds / 3600.0);
        output.WriteLine(
            $"{Connector}: {onConnectorFt:F0} ft in {seconds:F1} s (t={enteredAt:F2}-{leftAt:F2}), average {averageKts:F1} kt, "
                + $"min GS {minGs:F1} kt, {reacquireSubTicks / (double)SimulationEngine.PhysicsSubTickRate:F1} s targeted at or below "
                + $"{GroundNavigator.ReacquireSpeedKts} kt"
        );
        Assert.True(
            averageKts >= MinAverageKts,
            $"{Callsign} flew {Connector} ({onConnectorFt:F0} ft) in {seconds:F1} s, average {averageKts:F1} kt, below the {MinAverageKts} kt "
                + $"low end of taxiway speed; min GS {minGs:F1} kt, "
                + $"{reacquireSubTicks / (double)SimulationEngine.PhysicsSubTickRate:F1} s targeted at or below the re-acquire speed"
        );
    }
}
