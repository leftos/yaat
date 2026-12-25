using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Tests for GitHub issue #100: CAPP issued on an aircraft with no resolvable approach
/// should fail cleanly, not destroy phases. CLAND with a runway arg must parse cleanly (not be
/// treated as an "unsupported command").
///
/// Recording: S2-OAK-5 (1) — JSX170 on final rwy 30, CAPP issued at t=727s.
/// </summary>
public class Issue100CappNoApproachTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions CaseInsensitiveJson = new() { PropertyNameCaseInsensitive = true };

    private const string RecordingPath = "TestData/issue100-capp-no-approach-recording.json";

    private static SessionRecording? LoadRecording()
    {
        if (!File.Exists(RecordingPath))
        {
            return null;
        }

        string json = File.ReadAllText(RecordingPath);
        return JsonSerializer.Deserialize<SessionRecording>(json, CaseInsensitiveJson);
    }

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return null;
        }

        var groundData = new TestAirportGroundData();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();

        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    [Fact]
    public void Capp_NoApproach_FailsAndPreservesPhases()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        // Replay to just before the CAPP command at t=727
        engine.Replay(recording, 726);

        AircraftState? aircraft = engine.FindAircraft("JSX170");
        Assert.NotNull(aircraft);

        // Preconditions: aircraft has phases but no resolvable approach
        Assert.NotNull(aircraft.Phases);
        Assert.Null(aircraft.Phases.ActiveApproach);
        Assert.Null(aircraft.Approach.Expected);

        // Issue CAPP — should fail because no approach is resolvable
        CommandResult result = engine.SendCommand("JSX170", "CAPP");

        aircraft = engine.FindAircraft("JSX170");
        Assert.NotNull(aircraft);

        Assert.False(result.Success, $"CAPP should fail when no approach is resolvable, but got: {result.Message}");
        Assert.NotNull(aircraft.Phases); // Phases must NOT be destroyed
    }

    [Fact]
    public void Cland30_ParsesAsRunway30_NotUnsupported()
    {
        // CLAND with a bare 2-digit runway parses cleanly as "cleared to land runway 30" (never an
        // "unsupported command"). Runway acceptance widened to bare 2-digit forms so the low-approach
        // runway change (CLAND <divergingRunway>, #292) works for runways like 33/30 without an L/C/R.
        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound("CLAND 30", aircraftRoute: null);
        Assert.True(parseResult.IsSuccess, parseResult.Reason);
        ClearedToLandCommand cland = Assert.IsType<ClearedToLandCommand>(Assert.Single(Assert.Single(parseResult.Value!.Blocks).Commands));
        Assert.Equal("30", cland.RunwayId);
    }

    [Fact]
    public void Cland_NoArg_SucceedsOnAircraftWithRunway()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        // Replay to t=989 where FDX3807 has an assigned runway
        engine.Replay(recording, 989);

        AircraftState? aircraft = engine.FindAircraft("FDX3807");
        Assert.NotNull(aircraft);
        Assert.NotNull(aircraft.Phases);
        Assert.NotNull(aircraft.Phases.AssignedRunway);

        CommandResult result = engine.SendCommand("FDX3807", "CLAND");
        Assert.True(result.Success, $"CLAND should succeed on aircraft with assigned runway, but got: {result.Message}");
    }

    [Fact]
    public void Capp_WithResolvableApproach_Succeeds()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        // Replay to t=989 where FDX3807 has phases and a destination runway
        engine.Replay(recording, 989);

        AircraftState? aircraft = engine.FindAircraft("FDX3807");
        Assert.NotNull(aircraft);
        Assert.NotNull(aircraft.Phases);

        // FDX3807 needs an ExpectedApproach or DestinationRunway for CAPP to resolve
        // Set ExpectedApproach explicitly to ensure CAPP can resolve
        if (aircraft.Approach.Expected is null && aircraft.Procedure.DestinationRunway is null)
        {
            aircraft.Approach.Expected = "I30";
        }

        CommandResult result = engine.SendCommand("FDX3807", "CAPP");
        Assert.True(result.Success, $"CAPP should succeed when approach is resolvable, but got: {result.Message}");
    }
}
