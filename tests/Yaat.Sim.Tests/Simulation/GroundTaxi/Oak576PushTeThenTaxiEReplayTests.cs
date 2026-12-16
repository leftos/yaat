using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Replayed from the OAK S1-OAK-5 bundle: SWA919's <c>PUSH TE; TAXI $E</c> off stand 20 (t=253) used to
/// stop beside SWA2436, parked at stand 23, and wait for it for good. The push now goes round SWA2436 to the same stop, and the
/// chained taxi carries SWA919 to spot E with nothing more from the controller. The taxi start beside an occupied stand is
/// <see cref="TaxiStartOccupiedStandTests"/>'s.
/// </summary>
public class Oak576PushTeThenTaxiEReplayTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/oak576-push-te-parked-neighbour-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "SWA919";
    private const string ParkedCallsign = "SWA2436";

    /// <summary>The recorded <c>SQ; SQNORM; PUSH TE; TAXI $E</c>.</summary>
    private const int PushSecond = 253;

    /// <summary>SWA919 is at spot E from t=726, once QXE2225 ahead of it taxies off the spot at t=708.</summary>
    private const int LastSecond = 960;

    /// <summary>Half a B737's length, which puts the nosewheel on the spot, and a little over.</summary>
    private const double AtSpotFt = 65.0;

    [Fact]
    public void PushTeThenTaxiE_ReachesSpotEWithoutWaitingForTheParkedNeighbour()
    {
        SessionRecording? recording = RecordingLoader.LoadFresh(RecordingPath);
        TestVnasData.EnsureInitialized();
        var groundData = RecordingGroundData.Evergreen("PUSH TE; TAXI $E off stand 20 passing the occupied stand 23");
        if ((recording is null) || (TestVnasData.NavigationDb is null) || (groundData.GetLayout("OAK") is not { } layout))
        {
            return;
        }

        // The operator's BREAKs and second TAXI $E were the way out of the stall this test forbids.
        recording.Actions.RemoveAll(a => (a is RecordedCommand { Callsign: Callsign }) && (a.ElapsedSeconds > PushSecond + 1));
        GroundNode spot = layout.FindSpotNodeByName("E") ?? throw new InvalidOperationException("OAK has no spot E");
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, PushSecond);
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
        for (int t = PushSecond + 1; t <= LastSecond; t++)
        {
            engine.ReplayOneSecond();
            aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
            Assert.True(
                aircraft.Ground.AutoYieldTarget != ParkedCallsign,
                $"t={t}: {Callsign} in '{aircraft.Phases?.CurrentPhase?.Name}' waits for {ParkedCallsign}, parked at its stand"
            );
        }

        double offSpotFt = GeoMath.DistanceNm(aircraft.Position, spot.Position) * GeoMath.FeetPerNm;
        output.WriteLine($"t={LastSecond}: {aircraft.Phases?.CurrentPhase?.Name}, {offSpotFt:F0} ft from spot E");
        Assert.IsType<HoldingInPositionPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(offSpotFt <= AtSpotFt, $"{Callsign} stands {offSpotFt:F0} ft from spot E at t={LastSecond}");
    }
}
