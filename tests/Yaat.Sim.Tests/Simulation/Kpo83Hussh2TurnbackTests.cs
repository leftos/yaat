using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E regression for the KPO83 turn-back (KOAK HUSSH2 departure). Filed route
/// "HUSSH2 OAK SYRAH Q128 ...": the departure route builder inserted the on-field OAK VOR between
/// NIITE and SYRAH, reversing the aircraft ~140 degrees back over the airport. HUSSH2 is a fixed-path
/// RNAV SID; the correct route applies its published SYRAH enroute transition
/// (NIITE -> REBAS -> TAMMM -> SYRAH) and drops the redundant co-located OAK.
///
/// Hybrid replay: restore the recorded snapshot just before CTO (t=2339), replay through it so the
/// departure route is rebuilt by current code, then tick until the DepartureProcedure phase hands over and loads the
/// NavigationRoute. Ticking after replay avoids the instructor's corrective DCT SYRAH at t=2563. HUSSH3's runway 30 transition
/// turns left direct HUSSH after its heading leg: the phase flies the turn (YAAT-4008) and hands over with HUSSH the route's first target.
/// Recording: S2-OAK-P Practical Exam, ARTCC ZOA, KOAK.
/// </summary>
public class Kpo83Hussh2TurnbackTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/kpo83-hussh2-turnback-recording.zip";

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var groundData = RecordingGroundData.Evergreen("the HUSSH2 route not turning back over OAK");
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    [Fact]
    public void KPO83_AfterCto_DoesNotTurnBackThroughOakVor()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null || BuildEngine() is null)
        {
            output.WriteLine("Skipped: recording or NavData not available");
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            SimulationEngine? engine = BuildEngine();
            Assert.NotNull(engine);

            engine.Replay(recording, 0);
            TimedSnapshot? snap = archive.ReadSnapshotAt(2335); // just before CTO at t=2339
            Assert.NotNull(snap);

            engine.RestoreFromSnapshot(snap.State);
            int t = (int)snap.ElapsedSeconds;
            engine.FastForwardTo(t + 1, recording.Actions);
            t += 1;

            // Replay through CTO (t=2339) so the departure route is rebuilt by current code. Once past
            // the recorded commands, switch to plain ticking so the NavigationRoute can load without
            // applying the later corrective DCT SYRAH / DEL actions. The bound is a hang guard only: the
            // loop ends on the DepartureProcedurePhase's hand-over.
            const int HangGuard = 2335 + 1800;
            IReadOnlyList<NavigationTarget>? route = null;
            bool sawProcedure = false;
            for (; (t < HangGuard) && (route is null); t++)
            {
                if (t < 2385)
                {
                    engine.ReplayOneSecond();
                }
                else
                {
                    engine.TickOneSecond();
                }

                AircraftState? acLoop = engine.FindAircraft("KPO83");
                bool inProcedure = acLoop?.Phases?.CurrentPhase is DepartureProcedurePhase;
                if (sawProcedure && !inProcedure && (acLoop is not null))
                {
                    route = acLoop.Targets.NavigationRoute;
                }

                sawProcedure |= inProcedure;
            }

            Assert.True(route is not null, $"hung: KPO83's DepartureProcedurePhase never handed over by t={t} (saw it: {sawProcedure})");
            var names = route.Select(f => f.Name).ToList();
            output.WriteLine($"KPO83 route @t={t}: [{string.Join(", ", names)}]");
            Assert.NotEmpty(names);

            // The on-field OAK VOR must never appear — routing through it is the turn-back over the field.
            Assert.DoesNotContain("OAK", names);

            // The phase flew the published left turn toward HUSSH and hands over with HUSSH still ahead: the route's first
            // target, flown once.
            Assert.Equal("HUSSH", names[0]);
            Assert.Single(names, name => name == "HUSSH");

            // The published HUSSH2 SYRAH enroute transition must be flown.
            Assert.Contains("REBAS", names);
            Assert.Contains("TAMMM", names);
            Assert.Contains("SYRAH", names);
        }
    }
}
