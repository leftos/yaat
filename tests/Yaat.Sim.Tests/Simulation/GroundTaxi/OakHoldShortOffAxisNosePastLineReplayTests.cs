using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Replay of the OAK session where N7LJ (LJ45), taxiing south on B, took its hold short of 28R at about t=1182 with its gear
/// 25 ft off its route leg and its heading 18 deg off the leg's. The along-route distance measured the leg in progress straight
/// from the gear to the bar's node and read the stop still ahead while the nose was already 7.5 ft past the 28R holding position
/// marking, beyond the hold-line tolerance, so the aircraft held fouling the runway (AIM 2-3-5.a.1).
/// </summary>
public class OakHoldShortOffAxisNosePastLineReplayTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/oak-n7lj-hs28r-b-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "N7LJ";
    private const double HeldSecond = 1186;

    /// <summary>
    /// How long (s) past <see cref="HeldSecond"/> the replay may run for the hold to be taken: braking on the nose's distance to the
    /// marking, N7LJ comes round onto B slower and takes the hold a few seconds later than it did.
    /// </summary>
    private const int SettleSeconds = 30;

    [Fact]
    public void HoldShort28RAtB_TakenOffTheLeg_KeepsTheNoseBehindThePaint()
    {
        TestVnasData.EnsureInitialized();
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        Assert.NotNull(recording);

        var groundData = RecordingGroundData.Evergreen("a hold short of 28R at B taken off the leg keeps the nose behind the paint");
        AirportGroundLayout layout = groundData.GetLayout("OAK") ?? throw new InvalidOperationException("no OAK layout");
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, HeldSecond);
        for (int waited = 0; (waited < SettleSeconds) && !IsHoldingShort(engine); waited++)
        {
            engine.ReplayOneSecond();
        }

        AircraftState aircraft = engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"no {Callsign}");
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("28R/10L", hold.HoldShort.TargetName);

        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "28R") ?? throw new InvalidOperationException("no OAK 28R in navdata");
        GroundNode bar = layout.Nodes[hold.HoldShort.NodeId];
        LatLon nose = AircraftBody.Of(aircraft.AircraftType).PointOf(AircraftBodyPart.Nose, aircraft.Position, aircraft.TrueHeading.Degrees);
        double noseDepthFt = RunwayHoldBars.DepthPastMarkingFt(layout, runway, bar, nose, aircraft.Position);
        RunwayUseKind? use = RunwayOccupancy.Classify(aircraft, runway, layout)?.Kind;
        output.WriteLine(
            $"{Callsign} holding at bar #{bar.Id} ({hold.Arrival}), hdg {aircraft.TrueHeading.Degrees:F1}, "
                + $"nose {noseDepthFt:F2} ft past the 28R marking, runway use {use?.ToString() ?? "none"}"
        );

        Assert.True(
            noseDepthFt <= RunwayOccupancy.HoldLineFoulToleranceFt,
            $"{Callsign} holds short of 28R at #{bar.Id} with its nose {noseDepthFt:F2} ft past the marking "
                + $"(tolerance {RunwayOccupancy.HoldLineFoulToleranceFt} ft)"
        );
        Assert.NotEqual(RunwayUseKind.Fouling, use);
    }

    private static bool IsHoldingShort(SimulationEngine engine) => engine.FindAircraft(Callsign)?.Phases?.CurrentPhase is HoldingShortPhase;
}
