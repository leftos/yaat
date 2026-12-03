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

        // Nobody is connected: the recording attends the student's position from t=1, so drop the reconstructed set
        // here. A handoff to the student must still wait for them, which proves the rule rather than the CRC-attended
        // skip keeps it pending.
        engine.Attendance.Clear();

        // SWA276 hands off from SFO_B_APP to SFO_W_APP at t=957; neither end is the student's position.
        engine.ReplayRange((int)snap.ElapsedSeconds, 962, recording.Actions);

        AircraftState? swa = engine.FindAircraft("SWA276");
        Assert.NotNull(swa);
        Assert.Null(swa.Track.HandoffPeer);
        Assert.Equal("SFO_W_APP", swa.Track.Owner?.Callsign);

        // ASA1303's delayed handoff to the student (1M) fires at t=1024. Turn the room's delay back on first: a rule
        // that made the receiving end follow it would accept ASA1303 by t=1029, so what is asserted below is the
        // student-position rule rather than a room with auto-accept off.
        engine.Scenario!.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        engine.FastForwardTo(1035, recording.Actions);

        // Nobody re-attended a position during the replay, so the handoff still pending is the student-position rule's.
        Assert.Empty(engine.Attendance.PositionIds);

        AircraftState? asa = engine.FindAircraft("ASA1303");
        Assert.NotNull(asa);
        Assert.NotNull(asa.Track.HandoffPeer);
        Assert.True(asa.Track.HandoffPeer.MatchesPosition(engine.Scenario!.StudentPosition!));
    }
}
