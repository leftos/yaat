using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// GitHub #1439 (YAAT-3696): on the recorded S2-SFO-1 session every departure's <c>WAIT 30 STRIP Local</c> preset failed
/// with "Unknown strip bay or invalid rack/index: Local". The preset names the bay bare, as vNAS ATCTrainer scenarios do,
/// and a bare bay is one of the student position's own bays. Replaying the reported bundle past the presets' 0:30 must
/// file each of the six departures' strips into SFO's Local bay with no warning.
/// </summary>
public class Issue1439BareBayStripBundleTests
{
    private const string RecordingPath = "TestData/issue1439-s2-sfo-1-bare-bay-strip-recording.yaat-bug-report-bundle.zip";

    private static readonly string[] Departures = ["UAL859", "DAL2154", "DAL819", "AAL2839", "AAL1766", "SWA7348"];

    public Issue1439BareBayStripBundleTests()
    {
        // Pin singletons before any [Fact] body runs (parallel-class race guard).
        TestVnasData.EnsureInitialized();
    }

    private static SimulationEngine? BuildEngine()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var groundData = RecordingGroundData.Evergreen("strip bay presets do not depend on the airport layout");
        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    [Fact]
    public void BareBayStripPresets_FileIntoTheStudentFacilitysLocalBay()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        SimulationEngine? engine = BuildEngine();
        if ((recording is null) || (engine is null))
        {
            return;
        }

        var terminal = new List<TerminalEntry>();
        engine.TerminalEntryEmitted += terminal.Add;

        engine.Replay(recording, 0);
        for (int t = 1; t <= 40; t++)
        {
            engine.ReplayOneSecond();
        }

        string localBayId = engine
            .Scenario!.ArtccConfig!.GetAllCommandTargetableStripBays(engine.Scenario.StudentPosition!.Callsign)
            .Single(b => (!b.IsExternal) && (b.Owner.Id == "SFO") && (b.Bay.Name == "Local"))
            .Bay.Id;

        foreach (string callsign in Departures)
        {
            Assert.Empty(engine.FindAircraft(callsign)!.PendingStripDispatches);
            StripItemRecord? strip = engine.Strips.Items.Values.FirstOrDefault(i => i.AircraftId == callsign);
            Assert.True(strip is not null, $"{callsign}: no strip");
            Assert.Equal(localBayId, strip.BayId);
            Assert.Equal("SFO", strip.FacilityId);
            Assert.DoesNotContain(
                terminal,
                e => (e.Callsign == callsign) && (e.Kind == "Warning") && e.Message.Contains("Unknown strip bay", StringComparison.Ordinal)
            );
        }
    }
}
