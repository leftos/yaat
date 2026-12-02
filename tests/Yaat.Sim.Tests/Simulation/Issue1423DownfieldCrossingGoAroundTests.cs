using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// GitHub #1423 (YAAT-3335): an S2-SFO-3 session with <c>AutoGoAroundOnOccupiedRunway</c> on. DAL159, cleared to land 28L, went
/// around at t=339 for EIN252 crossing 28L at T 7,400 ft down at 16 kt, and SKW859 at t=227 for UAL880 on the same T to B
/// crossing. Each crosser's route stops at the hold-short of B with part of it inside 28L's far hold marking, which classified the
/// moving crosser a fouler and refused it with no projection. The owner's ruling: a crossing is judged by what the arriving pilot
/// sees, the pavement and the go-around band, with its motion projected to the arrival's threshold crossing; both crossers come
/// to rest outside the band well before the threshold, so neither arrival goes around. The control holds EIN252 on the centreline,
/// where the go-around must still fire.
///
/// Hybrid replay (docs/e2e-tdd-issue-debugging.md §5b, §5c): restore the recorded snapshot before the go-around, replay the recorded
/// actions to just before the trigger, then tick physics and phases alone, so the instructor's own correction (CLANDF DAL159 at
/// t=344) is never applied.
/// </summary>
public class Issue1423DownfieldCrossingGoAroundTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1423-sfo-downfield-crossing-goaround-recording.yaat-bug-report-bundle.zip";

    /// <summary>
    /// The second the arrival first entered <see cref="GoAroundPhase"/>, and the second it first entered <see cref="LandingPhase"/>.
    /// </summary>
    private sealed record Outcome(int? GoAroundAt, int? LandedAt);

    /// <summary>
    /// Restores at <paramref name="restoreAt"/>, replays through <paramref name="replayUntil"/>, then ticks through
    /// <paramref name="endAt"/>, watching <paramref name="arrival"/>; with <paramref name="hold"/>, sends HOLD to that aircraft at
    /// that second. Null when the fixture or the snapshot is unavailable (silent skip).
    /// </summary>
    private Outcome? Observe(string arrival, int restoreAt, int replayUntil, int endAt, (string Callsign, int At)? hold)
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return null;
        }

        using (archive)
        {
            if (RestoreAt(archive, restoreAt) is not { } engine)
            {
                return null;
            }

            int? goAroundAt = null;
            for (int t = restoreAt + 1; t <= endAt; t++)
            {
                StepOneSecond(engine, t, replayUntil, hold);

                Phase? phase = engine.FindAircraft(arrival)?.Phases?.CurrentPhase;
                if ((phase is GoAroundPhase) && (goAroundAt is null))
                {
                    goAroundAt = t;
                    output.WriteLine($"t={t}: {arrival} went around");
                }

                if (phase is LandingPhase)
                {
                    output.WriteLine($"t={t}: {arrival} landing");
                    return new Outcome(goAroundAt, t);
                }
            }

            return new Outcome(goAroundAt, null);
        }
    }

    /// <summary>
    /// The engine at <paramref name="restoreAt"/>: the archive's base session replayed and its snapshot restored. Null when the
    /// archive holds no snapshot there.
    /// </summary>
    private SimulationEngine? RestoreAt(RecordingArchive archive, int restoreAt)
    {
        SimLogBuilder.CreateForTest(output).EnableCategory("OccupiedRunwayGoAround", LogLevel.Debug).InitializeSimLog();
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("a crossing that comes to rest outside the go-around band must not send the arrival around"),
            PushPlanStore.CreateShipped()
        );
        engine.Replay(archive.ToBaseSessionRecording(), 0);
        if (archive.ReadSnapshotAt(restoreAt) is not { } snapshot)
        {
            return null;
        }

        engine.RestoreFromSnapshot(snapshot.State);
        Assert.True(engine.Scenario!.AutoGoAroundOnOccupiedRunway);
        return engine;
    }

    /// <summary>
    /// One second at <paramref name="t"/>: the recorded action while the replay runs, physics afterwards, and the optional HOLD at
    /// its own second.
    /// </summary>
    private void StepOneSecond(SimulationEngine engine, int t, int replayUntil, (string Callsign, int At)? hold)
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
    }

    [Fact]
    public void ArrivalLandsWhenDownfieldCrosserComesToRestOutsideTheGoAroundBand()
    {
        // EIN252 leaves the band at t=355 and rests at B 44.6 ft outside it; DAL159 crosses the threshold at about t=367.
        Outcome? outcome = Observe("DAL159", restoreAt: 320, replayUntil: 343, endAt: 380, hold: null);
        if (outcome is null)
        {
            return;
        }

        Assert.True(outcome.GoAroundAt is null, $"DAL159 went around at t={outcome.GoAroundAt}");
        Assert.NotNull(outcome.LandedAt);
    }

    [Fact]
    public void ArrivalStillGoesAroundWhenTheCrosserStopsOnTheRunway()
    {
        // HOLD at t=347 stops EIN252 about 3 ft from the 28L centreline, 19 s before DAL159's threshold.
        Outcome? outcome = Observe("DAL159", restoreAt: 320, replayUntil: 343, endAt: 380, hold: ("EIN252", 347));
        if (outcome is null)
        {
            return;
        }

        // The HOLD at t=347 is outright, so the go-around fires on the next tick; the 15 s commit path would not fire until about
        // t=351-352.
        Assert.InRange(outcome.GoAroundAt!.Value, 347, 349);
        Assert.Null(outcome.LandedAt);
    }

    [Fact]
    public void SecondArrivalLandsWhenTheFarSideCrosserComesToRestOutsideTheGoAroundBand()
    {
        // SKW859 went around at t=227 for UAL880, past the centreline on the same T to B crossing, which left the band at t=228
        // and rests at B 70 ft outside it; SKW859 crosses the threshold at about t=256.
        Outcome? outcome = Observe("SKW859", restoreAt: 200, replayUntil: 225, endAt: 280, hold: null);
        if (outcome is null)
        {
            return;
        }

        Assert.True(outcome.GoAroundAt is null, $"SKW859 went around at t={outcome.GoAroundAt}");
        Assert.NotNull(outcome.LandedAt);
    }

    [Fact]
    public void QXE539LandsBehindTheLeaderRollingOutOnTheExit()
    {
        // YAAT-3340: QXE539 went around at about t=156 for UAL880, landed on 28R and still rolling out to its exit 30 s before
        // QXE539's threshold. A moving landed leader blocks only by its projection, so QXE539 watches it until 15 s out.
        Outcome? outcome = Observe("QXE539", restoreAt: 130, replayUntil: 155, endAt: 195, hold: null);

        Assert.NotNull(outcome);
        Assert.True(outcome.GoAroundAt is null, $"QXE539 went around at t={outcome.GoAroundAt}");
        Assert.NotNull(outcome.LandedAt);
    }

    [Fact]
    public void QXE539StillGoesAroundWhenTheLeaderIsHeldOnTheRunway()
    {
        // HOLD at t=158 stops UAL880 on 28R's pavement: a held leader blocks outright, so the go-around fires on the next tick.
        Outcome? outcome = Observe("QXE539", restoreAt: 130, replayUntil: 155, endAt: 195, hold: ("UAL880", 158));

        Assert.NotNull(outcome);
        Assert.NotNull(outcome.GoAroundAt);
        Assert.InRange(outcome.GoAroundAt.Value, 158, 160);
    }
}
