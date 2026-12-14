using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3795: "DCT FRAME" to a FAT departure whose filed route is "BULL3 NTELL FRAME TTE HIHWY IVINS2" was refused
/// "Fix MAIDD, PEPRZ, HEVVY, ROKKR, ZEPPE, IVINS not programmed — use DCTF to override". The refused fixes are the
/// STAR expansion of IVINS2 that the parser chains onto the typed FRAME, not anything the controller typed.
///
/// Bundle: issue3795-fat-dct-first-route-fix-recording.yaat-bug-report-bundle.zip (S3-FAT-7, N500RB at t=854).
/// </summary>
public class Yaat3795FatDctFirstRouteFixTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue3795-fat-dct-first-route-fix-recording.yaat-bug-report-bundle.zip";

    private static SessionRecording? LoadRecording() => RecordingLoader.Load(RecordingPath);

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("CommandDispatcher", LogLevel.Debug).InitializeSimLog();
        return new SimulationEngine(
            RecordingGroundData.Evergreen("a DCT to a filed-route fix ahead of a named STAR on today's airport"),
            PushPlanStore.CreateShipped()
        );
    }

    [Fact]
    public void DctToFirstRouteFix_FiledRouteEndsInNamedStar_AcceptedAndChainsTheStar()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            output.WriteLine("Recording or NavData not available, skipping");
            return;
        }

        engine.Replay(recording, 854);

        AircraftState? aircraft = engine.FindAircraft("N500RB");
        Assert.NotNull(aircraft);
        output.WriteLine($"route={aircraft.FlightPlan.Route} star={aircraft.Procedure.ActiveStarId ?? "(null)"}");

        CommandResult result = engine.SendCommand("N500RB", "DCT FRAME");

        output.WriteLine($"result={result.Success} message={result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("not programmed", result.Message ?? "");
        Assert.Equal(
            ["FRAME", "TTE", "HIHWY", "MAIDD", "PEPRZ", "HEVVY", "ROKKR", "ZEPPE", "IVINS"],
            aircraft.Targets.NavigationRoute.Select(t => t.Name)
        );
    }
}
