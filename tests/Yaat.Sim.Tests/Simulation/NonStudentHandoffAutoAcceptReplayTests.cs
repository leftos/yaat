using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E for auto-accept over who works each end of a handoff, on a recorded ZOA/NCT session. The room turns
/// auto-accept off (<c>AutoAcceptDelay</c> = -1) at t=920. SWA276, owned by SFO_B_APP and handed to SFO_W_APP at
/// t=957, is a handoff between two positions the student does not work: it is accepted five seconds later whatever
/// the delay says. ASA1303's delayed handoff to the student's own position (SJC_M_APP / 1M) at t=1024 waits for the
/// student to accept it.
///
/// Hybrid replay: the recording runs 1724 s, so this restores the snapshot at t=955 (SWA276 spawned and owned, the
/// handoff not yet initiated) and replays the window with current code.
/// </summary>
public class NonStudentHandoffAutoAcceptReplayTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/zoa-ncta-non-student-auto-accept-recording.zip";

    [Fact]
    public void RecordedHandoffs_AcceptTheNonStudentPairAndLeaveTheStudentsToTheStudent()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            output.WriteLine("Recording not available, skipping");
            return;
        }

        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("the non-student handoff auto-accept rule on a recorded ZOA/NCT arrival"),
            PushPlanStore.CreateShipped()
        );

        SessionRecording recording = archive.ToBaseSessionRecording();
        engine.Replay(recording, 0);

        TimedSnapshot? snap = archive.ReadSnapshotAt(955);
        if (snap is null)
        {
            output.WriteLine("No snapshot near t=955, skipping");
            return;
        }

        engine.RestoreFromSnapshot(snap.State);
        Assert.Equal(TimeSpan.FromSeconds(-1), engine.Scenario!.AutoAcceptDelay);

        // SWA276 hands off from SFO_B_APP to SFO_W_APP at t=957; neither end is the student's position.
        engine.ReplayRange((int)snap.ElapsedSeconds, 962, recording.Actions);

        AircraftState? swa = engine.FindAircraft("SWA276");
        Assert.NotNull(swa);
        Assert.Null(swa.Track.HandoffPeer);
        Assert.Equal("SFO_W_APP", swa.Track.Owner?.Callsign);

        // ASA1303's delayed handoff to the student (1M) fires at t=1024 and stays pending past five seconds.
        engine.FastForwardTo(1035, recording.Actions);

        AircraftState? asa = engine.FindAircraft("ASA1303");
        Assert.NotNull(asa);
        Assert.NotNull(asa.Track.HandoffPeer);
        Assert.True(asa.Track.HandoffPeer.MatchesPosition(engine.Scenario!.StudentPosition!));
    }
}
