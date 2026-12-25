using System.Text.Json;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E replay tests that load oak-taxi-recording.json and replay it through SimulationEngine.
/// Silently skip if NavData.dat or oak.geojson is not present in TestData/.
/// </summary>
public class SimulationEngineReplayTests
{
    private static readonly JsonSerializerOptions CaseInsensitiveJson = new() { PropertyNameCaseInsensitive = true };

    private const string RecordingPath = "TestData/oak-taxi-recording.json";

    // NKS2904 starts at parking 11: lat ~37.7107, lon ~-122.2171
    private const double Parking11Lat = 37.71073671539057;
    private const double Parking11Lon = -122.21706518663802;

    private static SessionRecording? LoadRecording()
    {
        if (!File.Exists(RecordingPath))
        {
            return null;
        }

        string json = File.ReadAllText(RecordingPath);
        return JsonSerializer.Deserialize<SessionRecording>(json, CaseInsensitiveJson);
    }

    private static SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return null;
        }

        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            return null;
        }

        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    [Fact]
    public void Replay_OakTaxi_NKS2904_HasTaxiRoute()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        engine.Replay(recording, recording.TotalElapsedSeconds);

        AircraftState? nks = engine.FindAircraft("NKS2904");
        Assert.NotNull(nks);
        Assert.NotNull(nks.Ground.AssignedTaxiRoute);
    }

    [Fact]
    public void Replay_OakTaxi_NKS2904_TaxiRouteFollowsExpectedPath()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        engine.Replay(recording, recording.TotalElapsedSeconds);

        AircraftState? nks = engine.FindAircraft("NKS2904");
        Assert.NotNull(nks);
        Assert.NotNull(nks.Ground.AssignedTaxiRoute);

        // Recording issues "TAXI S T U W W1 HS 30" — route should include all these taxiways
        var taxiways = nks
            .Ground.AssignedTaxiRoute!.Segments.Select(s => s.TaxiwayName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("S", taxiways);
        Assert.Contains("T", taxiways);
        Assert.Contains("U", taxiways);
        Assert.Contains("W", taxiways);
        Assert.Contains("W1", taxiways);
    }

    [Fact]
    public void Replay_OakTaxi_NKS2904_MovedFromParking()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        engine.Replay(recording, recording.TotalElapsedSeconds);

        AircraftState? nks = engine.FindAircraft("NKS2904");
        Assert.NotNull(nks);

        // After 96 seconds of taxiing, aircraft should have moved from parking 11
        double distNm = GeoMath.DistanceNm(nks.Position.Lat, nks.Position.Lon, Parking11Lat, Parking11Lon);
        Assert.True(distNm > 0.01, $"Expected NKS2904 to have moved from parking 11, but distance is only {distNm:F4} nm");
    }
}
