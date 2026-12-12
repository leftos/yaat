using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// GitHub #1443 (YAAT-3722): an S2-SFO-3 session with the occupied-runway go-around on. QFA681 went around at t=1448 behind
/// SKW1222 turning off 28L at E, whose tail passed the runway edge before QFA681's threshold, and AAL664 at t=766 behind UAE226
/// departing 1R across 28L, past 28L's far edge and airborne before AAL664's threshold (7110.65 3-10-4.a.1). The control holds
/// SKW1222 on the runway, where the go-around must still fire.
///
/// Hybrid replay (docs/e2e-tdd-issue-debugging.md §5b, §5c): restore the recorded snapshot before the go-around, replay the recorded
/// actions to just past it, then tick physics and phases alone.
/// </summary>
public class Issue1443SfoClearInTimeGoAroundTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1443-sfo-clear-in-time-goaround-recording.yaat-bug-report-bundle.zip";

    private sealed record Outcome(int? GoAroundAt, int? LandedAt);

    private Outcome? Observe(string arrival, int restoreAt, int replayUntil, int endAt, (string Callsign, int At)? hold)
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return null;
        }

        using (archive)
        {
            SimLogBuilder.CreateForTest(output).EnableCategory("OccupiedRunwayGoAround", LogLevel.Debug).InitializeSimLog();
            var engine = new SimulationEngine(
                RecordingGroundData.Evergreen("an occupant clear of 28L before the arrival's threshold must not send it around"),
                PushPlanStore.CreateShipped()
            );
            engine.Replay(archive.ToBaseSessionRecording(), 0);
            if (archive.ReadSnapshotAt(restoreAt) is not { } snapshot)
            {
                return null;
            }

            engine.RestoreFromSnapshot(snapshot.State);
            Assert.True(engine.Scenario!.AutoGoArounds.HasFlag(AutoGoAroundReasons.RunwayOccupied));
            int? goAroundAt = null;
            for (int t = restoreAt + 1; t <= endAt; t++)
            {
                if (t <= replayUntil)
                {
                    engine.ReplayOneSecond();
                }
                else
                {
                    engine.TickOneSecond();
                }

                if ((hold is { } h) && (t == h.At))
                {
                    CommandResult result = engine.SendCommand(h.Callsign, "HOLD");
                    output.WriteLine($"t={t}: HOLD {h.Callsign} -> {result.Success} {result.Message}");
                }

                Phase? phase = engine.FindAircraft(arrival)?.Phases?.CurrentPhase;
                if ((phase is GoAroundPhase) && (goAroundAt is null))
                {
                    goAroundAt = t;
                }

                if (phase is LandingPhase)
                {
                    return new Outcome(goAroundAt, t);
                }
            }

            return new Outcome(goAroundAt, null);
        }
    }

    [Fact]
    public void QFA681LandsBehindSkw1222TurningOffAtE()
    {
        // SKW1222's tail passes 28L's edge as it turns off and passes E's bar at about t=1459; QFA681 crosses the threshold at
        // about t=1461.8.
        Outcome outcome = Assert.IsType<Outcome>(Observe("QFA681", restoreAt: 1410, replayUntil: 1470, endAt: 1480, hold: null));
        Assert.True(outcome.GoAroundAt is null, $"QFA681 went around at t={outcome.GoAroundAt}");
        Assert.NotNull(outcome.LandedAt);
    }

    [Fact]
    public void AAL664LandsBehindUae226DepartingAcross28L()
    {
        // UAE226 rolls through 28L on 1R at 159 kt, passes 28L's far edge and lifts off at about t=767.5; AAL664
        // crosses the threshold at about t=773.6 (3-10-4.a.1).
        Outcome outcome = Assert.IsType<Outcome>(Observe("AAL664", restoreAt: 725, replayUntil: 785, endAt: 790, hold: null));
        Assert.True(outcome.GoAroundAt is null, $"AAL664 went around at t={outcome.GoAroundAt}");
        Assert.NotNull(outcome.LandedAt);
    }

    [Fact]
    public void QFA681StillGoesAroundWhenSkw1222IsHeldOnTheRunway()
    {
        // HOLD at t=1446 stops SKW1222 with its tail 5 ft from 28L's centreline: a held occupant blocks outright.
        Outcome outcome = Assert.IsType<Outcome>(Observe("QFA681", restoreAt: 1410, replayUntil: 1470, endAt: 1480, hold: ("SKW1222", 1446)));
        Assert.NotNull(outcome.GoAroundAt);
        Assert.InRange(outcome.GoAroundAt.Value, 1447, 1448);
        Assert.Null(outcome.LandedAt);
    }
}
