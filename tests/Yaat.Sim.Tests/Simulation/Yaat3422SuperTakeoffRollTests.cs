using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3422: a Super (DLH455, A388, KSFO to EDDF) cleared for takeoff on KSFO 28L lifted off about 3,800 ft after brake
/// release, 32 s into the roll, short of the runway 1R/19L crossing.
///
/// Recording: S2-SFO-3 High Intensity, trimmed to its t=0 and t=620 snapshots. DLH455 is lined up and waiting on 28L at
/// t=620 and is cleared for takeoff at t=623 (recorded `CTO`); no later action names it.
///
/// The A388 has no entry in AircraftProfiles.json and no sibling. Before YAAT-3422 it fell back to the Jet category
/// (Vr 150 kt, 5 kt/s) and rolled like a narrow-body; a takeoff-only override entry now supplies its own 3.2 kt/s
/// steady acceleration and 150 kt rotation.
///
/// The bounds are the lightest realistic A380 departure: the Aviation Week A380 pilot report (390 t, 75% flex thrust)
/// rotated at 37 s and 4,400 ft, and the matching SRS-TSD-005 model lifts off at 41 s and 5,213 ft. A long-haul
/// departure is heavier and rolls longer still.
/// </summary>
public class Yaat3422SuperTakeoffRollTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/yaat3422-sfo-a388-takeoff-recording.yaat-bug-report-bundle.zip";

    private const string Callsign = "DLH455";

    /// <summary>One second before the recorded `CTO` at t=623.</summary>
    private const int BeforeCtoSeconds = 622;

    /// <summary>Sub-ticks to wait for the liftoff: 120 s, well past any A380 roll.</summary>
    private const int SubTickBudget = 480;

    private const double SubTickSeconds = 0.25;

    /// <summary>Least ground roll (ft, brake release to liftoff) of a realistic A380 departure.</summary>
    private const double MinGroundRollFt = 5000;

    /// <summary>Least roll time (s, brake release to liftoff) of a realistic A380 departure.</summary>
    private const double MinRollSeconds = 38;

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            output.WriteLine("SKIP: navdata not available");
            return null;
        }

        var groundData = RecordingGroundData.Evergreen("a Super's takeoff roll length on KSFO 28L");
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    [Fact]
    public void Dlh455_A388ClearedForTakeoff28L_RollsAtLeastALightA380GroundRoll()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        SimulationEngine? engine = BuildEngine();
        if ((recording is null) || (engine is null))
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        engine.Replay(recording, BeforeCtoSeconds);
        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        Assert.Equal("A388", aircraft.AircraftType);

        int? rollStartSub = null;
        LatLon rollStart = default;
        int? liftoffSub = null;
        LatLon liftoff = default;
        double liftoffIas = double.NaN;

        for (int sub = 0; sub < SubTickBudget; sub++)
        {
            engine.ReplayOneSubTick();
            aircraft = engine.FindAircraft(Callsign);
            Assert.NotNull(aircraft);

            if ((rollStartSub is null) && (aircraft.Phases?.CurrentPhase is TakeoffPhase))
            {
                rollStartSub = sub;
                rollStart = aircraft.Position;
            }

            if ((rollStartSub is not null) && (!aircraft.IsOnGround))
            {
                liftoffSub = sub;
                liftoff = aircraft.Position;
                liftoffIas = aircraft.IndicatedAirspeed;
                break;
            }
        }

        Assert.True(rollStartSub is not null, $"{Callsign} never entered TakeoffPhase after the CTO");
        Assert.True(liftoffSub is not null, $"{Callsign} never lifted off within {SubTickBudget * SubTickSeconds:F0} s");

        int rollStartIdx = Assert.NotNull(rollStartSub);
        int liftoffIdx = Assert.NotNull(liftoffSub);
        double rollFt = GeoMath.DistanceNm(rollStart, liftoff) * GeoMath.FeetPerNm;
        double rollSeconds = (liftoffIdx - rollStartIdx) * SubTickSeconds;
        output.WriteLine($"{Callsign} roll: {rollFt:F0} ft in {rollSeconds:F2} s, liftoff IAS {liftoffIas:F1} kt");

        Assert.True(
            rollFt >= MinGroundRollFt,
            $"{Callsign} (A388) lifted off {rollFt:F0} ft after brake release; a light A380 on flex thrust needs at least {MinGroundRollFt:F0} ft"
        );
        Assert.True(
            rollSeconds >= MinRollSeconds,
            $"{Callsign} (A388) lifted off {rollSeconds:F2} s after brake release; a light A380 on flex thrust needs at least {MinRollSeconds:F0} s"
        );
    }
}
