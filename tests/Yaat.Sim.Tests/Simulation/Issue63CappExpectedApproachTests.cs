using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E tests for GitHub issue #63: bare CAPP should auto-resolve from ExpectedApproach.
///
/// Recording: S3-NCTC-2 Area C Sequencing — USC28 has expectedApproach: "I28R",
/// no destinationRunway, spawnDelay=0. A bare CAPP should resolve to ILS 28R.
/// </summary>
public class Issue63CappExpectedApproachTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions CaseInsensitiveJson = new() { PropertyNameCaseInsensitive = true };

    private const string RecordingPath = "TestData/issue63-capp-expected-approach-recording.json";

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

    /// <summary>
    /// USC28 has expectedApproach "I28R" and no destinationRunway.
    /// A bare CAPP (force, to bypass intercept angle at t=5) should resolve to I28R,
    /// set ActiveApproach, and assign DestinationRunway from the approach procedure.
    /// </summary>
    [Fact]
    public void BareCapp_WithExpectedApproach_ResolvesToI28R()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            output.WriteLine("Recording or NavData not available, skipping");
            return;
        }

        engine.Replay(recording, 5);

        AircraftState? aircraft = engine.FindAircraft("USC28");
        Assert.NotNull(aircraft);

        output.WriteLine(
            $"Before: ExpectedApproach={aircraft.Approach.Expected} DestinationRunway={aircraft.Procedure.DestinationRunway} Phases={aircraft.Phases is not null}"
        );

        Assert.Equal("I28R", aircraft.Approach.Expected);
        Assert.Null(aircraft.Procedure.DestinationRunway);

        CommandResult result = engine.SendCommand("USC28", "CAPP");

        output.WriteLine(
            $"After:  Success={result.Success} ActiveApproach={aircraft.Phases?.ActiveApproach?.ApproachId} DestinationRunway={aircraft.Procedure.DestinationRunway}"
        );

        Assert.True(result.Success, $"Bare CAPP should succeed with ExpectedApproach set. Got: {result.Message}");

        // May be immediate (Phases.ActiveApproach) or deferred (PendingApproachClearance)
        string? approachId = aircraft.Phases?.ActiveApproach?.ApproachId ?? aircraft.Approach.PendingClearance?.Clearance.ApproachId;
        Assert.NotNull(approachId);
        Assert.Equal("I28R", approachId);
        Assert.Equal("28R", aircraft.Procedure.DestinationRunway);
    }

    /// <summary>
    /// USC28 with explicit CAPP I28R should succeed without prior runway assignment,
    /// and should set DestinationRunway from the approach procedure.
    /// </summary>
    [Fact]
    public void ExplicitCapp_SetsDestinationRunway()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            output.WriteLine("Recording or NavData not available, skipping");
            return;
        }

        engine.Replay(recording, 5);

        AircraftState? aircraft = engine.FindAircraft("USC28");
        Assert.NotNull(aircraft);
        Assert.Null(aircraft.Procedure.DestinationRunway);

        CommandResult result = engine.SendCommand("USC28", "CAPP I28R");

        output.WriteLine($"CAPP I28R: Success={result.Success} DestinationRunway={aircraft.Procedure.DestinationRunway}");

        Assert.True(result.Success, $"Explicit CAPP I28R should succeed. Got: {result.Message}");
        Assert.Equal("28R", aircraft.Procedure.DestinationRunway);
    }

    /// <summary>
    /// EAPP sets both ExpectedApproach AND DestinationRunway from the resolved approach.
    /// "Expect ILS 30" telegraphs that the arrival runway will be 30, which loads the
    /// active STAR's runway transition (HOPTA → ALLXX → CRSEN on WNDSR2 RW30 etc.)
    /// without needing a separate RWY assignment.
    /// </summary>
    [Fact]
    public void Eapp_SetsExpectedApproach_AndDestinationRunway()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            output.WriteLine("Recording or NavData not available, skipping");
            return;
        }

        engine.Replay(recording, 5);

        AircraftState? aircraft = engine.FindAircraft("USC28");
        Assert.NotNull(aircraft);

        // Clear the scenario-set ExpectedApproach so EAPP's own write is the only source.
        aircraft.Approach.Expected = null;
        aircraft.Procedure.SetDestinationRunway(null, fromStar: false);

        CommandResult result = engine.SendCommand("USC28", "EAPP I30");

        output.WriteLine(
            $"EAPP I30: Success={result.Success} ExpectedApproach={aircraft.Approach.Expected} DestinationRunway={aircraft.Procedure.DestinationRunway}"
        );

        Assert.True(result.Success, $"EAPP should succeed. Got: {result.Message}");
        Assert.Equal("I30", aircraft.Approach.Expected);
        Assert.Equal("30", aircraft.Procedure.DestinationRunway);
    }
}
