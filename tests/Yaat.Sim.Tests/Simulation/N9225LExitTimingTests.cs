using System.Globalization;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Regression: N9225L (C172 landing OAK 28R, no exit instruction) must roll out and turn
/// off onto G without the navigator stalling at a 5 kt crawl. Before the Bézier arc-playback
/// fix, the navigator reinterpreted the runway→G corner fillet as a circle of the Bézier's
/// *minimum* radius of curvature (72 ft for endpoints 153 ft apart — geometrically impossible),
/// so closed-form playback ended ~56 ft short of the corner's exit node. The two short follow-on
/// segments then started with a 50–80 ft cross-track, tripping the establish-straight re-acquire
/// gate (5 kt) twice and adding ~9 s. With true Bézier arc-length playback the corner ends exactly
/// on its node and the exit flows.
/// </summary>
[Collection("Acceptance")]
public class N9225LExitTimingTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/s2-oak3-vfr-sequencing-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "N9225L";
    private const int TouchdownSecond = 400;

    // The re-acquire gate pins the navigator's target speed at exactly ReacquireSpeedKts (5.0).
    // A brief re-acquire through a bend lasts a few sub-ticks; a crawl holds it for many seconds.
    // Before the fix the exit had two such plateaus (≈6 s and ≈5 s). Allow up to 2 s of sub-ticks.
    private const int MaxConsecutiveReacquireSubTicks = 8;

    private const int SubTicksPerSecond = SimulationEngine.PhysicsSubTickRate;

    [Fact]
    public void N9225L_ExitsG_WithoutReacquireCrawl()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        if (recording is null)
        {
            return;
        }

        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        var groundData = new TestAirportGroundData(FilletMode.Standard);
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, TouchdownSecond);

        double? stopSecond = null;
        string? exitTaxiway = null;
        int pinnedRun = 0;
        int maxPinnedRun = 0;
        for (int subTick = 1; subTick <= 60 * SubTicksPerSecond; subTick++)
        {
            engine.ReplayOneSubTick();
            AircraftState? ac = engine.FindAircraft(Callsign);
            Assert.NotNull(ac);

            string? twy = ac.Ground.CurrentTaxiway;
            if ((exitTaxiway is null) && (twy is not null) && !twy.StartsWith("RWY", StringComparison.Ordinal))
            {
                exitTaxiway = twy;
            }

            // Count consecutive sub-ticks the navigator targets the re-acquire speed, until the final stop.
            bool pinned = ac.Ground.LastNavDiag is { } diag && (Math.Abs(diag.TargetSpeedKts - GroundNavigator.ReacquireSpeedKts) <= 0.01);
            if (pinned && (exitTaxiway is not null))
            {
                pinnedRun++;
                maxPinnedRun = Math.Max(maxPinnedRun, pinnedRun);
            }
            else
            {
                pinnedRun = 0;
            }

            if ((ac.GroundSpeed <= 1.0) && (subTick > 5 * SubTicksPerSecond))
            {
                stopSecond = TouchdownSecond + ((double)subTick / SubTicksPerSecond);
                break;
            }
        }

        output.WriteLine(
            $"N9225L exit taxiway={exitTaxiway ?? "(none)"} stopped@={stopSecond?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} "
                + $"maxPinnedRun={maxPinnedRun} sub-ticks"
        );

        Assert.Equal("G", exitTaxiway);
        Assert.NotNull(stopSecond);
        Assert.True(
            maxPinnedRun <= MaxConsecutiveReacquireSubTicks,
            $"N9225L's navigator targeted the {GroundNavigator.ReacquireSpeedKts:F0} kt re-acquire speed for {maxPinnedRun} "
                + "consecutive sub-ticks during the 28R→G exit. That means the navigator handed off a corner/short segment "
                + "with a large cross-track (arc playback ending short of its node, or a loose arrival into a short stub) "
                + "and the establish-straight gate pinned it."
        );
    }
}
