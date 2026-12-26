using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The Local brain end to end through the real engine sink: an IFR departure flying the NIMI6 radar-vectors SID off
/// KOAK 30 under an AI tower is handed to the AI approach about half a mile past the runway end (7110.65 §3-9-3.b.1),
/// which retunes the pilot and releases the SID's heading hold.
/// </summary>
public partial class LocalBrainE2ETests
{
    /// <summary>The longest a due transfer waits: the longest think time, then a pacing gap, plus the tick it was seen on.</summary>
    private const double MaxTransferDelaySeconds = AiPacing.ThinkMaxSeconds + AiPacing.MinGapSeconds + AiPacing.GapJitterSeconds + 1;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public LocalBrainE2ETests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void RvSidDeparture_IsHandedToTheAiApproachHalfAMilePastTheRunwayEnd_AndLeavesTheVectorsHold()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(
            LocalRulesTests.RvSidDepartureOn30,
            _zoa,
            7,
            [tower, approach],
            "30",
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new ObserverBrain(p)
        );
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO").Success);
        string towerId = AiConnectionId.Format(tower.PositionId);

        double? dueAt = null;
        RecordedCommand? transfer = null;
        double pastEndAtTransferNm = 0;
        for (int t = 0; (t < 600) && (transfer is null); t++)
        {
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = engine.FindAircraft(LocalRulesTests.Callsign)!;
            double pastEndNm = LocalRulesTests.PastEndNm(departure);
            if ((dueAt is null) && !departure.IsOnGround && (pastEndNm >= HandToDepartureRule.HandoffClearOfRunwayNm))
            {
                dueAt = engine.Scenario!.ElapsedSeconds;
            }

            transfer = Transfers(engine, towerId).FirstOrDefault();
            if (transfer is not null)
            {
                pastEndAtTransferNm = pastEndNm;
                // The SID's vectors hold is still on: no route loaded before the transfer.
                Assert.Empty(departure.Targets.NavigationRoute);
            }
        }

        Assert.NotNull(dueAt);
        Assert.NotNull(transfer);
        Assert.Equal($"CT {approach.Callsign}", transfer.Command);
        Assert.True(pastEndAtTransferNm >= HandToDepartureRule.HandoffClearOfRunwayNm, $"transferred {pastEndAtTransferNm:F2} nm past the end");
        double delay = engine.Scenario!.ElapsedSeconds - dueAt.Value;
        Assert.InRange(delay, 0, MaxTransferDelaySeconds);

        AircraftState released = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Targets.NavigationRoute.Count > 0, 60);
        Assert.Equal(approach.Callsign, released.TunedPosition?.Callsign);
        AiTestFixture.Tick(engine, 60);
        Assert.Single(Transfers(engine, towerId));
    }

    [Fact]
    public void HeadingDeparture_WhoseInitialClimbEndsBeforeHalfAMile_IsStillTransferred()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        string noSid = LocalRulesTests
            .RvSidDepartureOn30.Replace("\"cruiseAltitude\": 17000", "\"cruiseAltitude\": 0", StringComparison.Ordinal)
            .Replace("\"route\": \"NIMI6 OAK SAU\"", "\"route\": \"\"", StringComparison.Ordinal);
        SimulationEngine engine = LoadWithLocal(noSid, 7, tower, approach);
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO H330").Success);
        string towerId = AiConnectionId.Format(tower.PositionId);

        string? phaseWhenDue = null;
        RecordedCommand? transfer = null;
        for (int t = 0; (t < 600) && (transfer is null); t++)
        {
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = engine.FindAircraft(LocalRulesTests.Callsign)!;
            RunwayInfo runway = departure.Phases?.DepartureRunway ?? departure.Phases!.AssignedRunway!;
            if (
                (phaseWhenDue is null)
                && !departure.IsOnGround
                && (HandToDepartureRule.ClearOfRunwayNm(departure, runway) >= HandToDepartureRule.HandoffClearOfRunwayNm)
            )
            {
                phaseWhenDue = departure.Phases?.CurrentPhase?.Name ?? "none";
            }

            transfer = Transfers(engine, towerId).FirstOrDefault();
        }

        // The case under test: the initial climb is over before the aircraft is half a mile clear of the runway.
        Assert.NotNull(phaseWhenDue);
        Assert.False(phaseWhenDue is "InitialClimb" or "DepartureProcedure", phaseWhenDue);
        Assert.NotNull(transfer);
        Assert.Equal($"CT {approach.Callsign}", transfer.Command);
    }

    [Fact]
    public void SameSeed_SameActionsAnomaliesAndSnapshot_WithTheLocalBrain()
    {
        if (_zoa is null)
        {
            return;
        }

        (string Actions, string Anomalies, string Snapshot) first = Run(42);
        (string Actions, string Anomalies, string Snapshot) second = Run(42);

        Assert.Equal(first.Actions, second.Actions);
        Assert.Equal(first.Anomalies, second.Anomalies);
        Assert.Equal(first.Snapshot, second.Snapshot);
        Assert.Contains("CT NCT_APP", first.Actions);
    }

    private (string Actions, string Anomalies, string Snapshot) Run(int seed)
    {
        SimulationEngine engine = LoadWithLocal(
            LocalRulesTests.RvSidDepartureOn30,
            seed,
            TestAiPositions.OakTower(_zoa!),
            TestAiPositions.NorCalApproach(_zoa!)
        );
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO").Success);
        var anomalies = new List<AiAnomalyEvent>();
        for (int t = 0; t < 300; t++)
        {
            AiTestFixture.Tick(engine, 1);
            anomalies.AddRange(engine.Scenario!.AiAnomalies.Drain());
        }

        return (
            JsonSerializer.Serialize(engine.Scenario!.ActionLog, RecordingJsonOptions.Default),
            JsonSerializer.Serialize(anomalies, RecordingJsonOptions.Default),
            WithoutVirtualNodeIds(JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default))
        );
    }

    private SimulationEngine LoadWithLocal(string scenarioJson, int seed, AiPositionConfig tower, AiPositionConfig approach) =>
        AiTestFixture.LoadWith(
            scenarioJson,
            _zoa!,
            seed,
            [tower, approach],
            "30",
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new ObserverBrain(p)
        );

    /// <summary>Virtual ground node ids come from a process-wide counter, so two runs in one process label them differently.</summary>
    private static string WithoutVirtualNodeIds(string snapshotJson)
    {
        string scalar = NodeIdNumberRegex().Replace(snapshotJson, "$1-V");
        return NodeIdListRegex().Replace(scalar, m => m.Groups[1].Value + NegativeIdSuffixRegex().Replace(m.Groups[2].Value, "-V"));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(""[A-Za-z]*NodeId"":)-\d+")]
    private static partial System.Text.RegularExpressions.Regex NodeIdNumberRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"(""[A-Za-z]*NodeIds"":\[)([^\]]*)")]
    private static partial System.Text.RegularExpressions.Regex NodeIdListRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"-\d+")]
    private static partial System.Text.RegularExpressions.Regex NegativeIdSuffixRegex();

    private static IEnumerable<RecordedCommand> Transfers(SimulationEngine engine, string towerId) =>
        engine
            .Scenario!.ActionLog.OfType<RecordedCommand>()
            .Where(a => (a.ConnectionId == towerId) && a.Command.StartsWith("CT ", StringComparison.Ordinal));
}
