using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E test for issue #409: an aircraft holding short that receives CTO while another
/// aircraft is lined up and waiting on the same runway must stop behind the occupant,
/// not taxi through it.
///
/// Recording: OAK TWR | North Field Day 13 — runway 28R, entry via taxiway B.
///   t=853 N630LT (PA31, holding short 28R): LUAW → lines up, LinedUpAndWaiting by t=880
///   t=877 DAL802 (MD81, holding short 28R same entry): CTO → LineUp
///   t=893 (buggy) DAL802 drives straight through the stationary N630LT
///          (interpolated minimum separation ~1 ft) and departs
///   t=910 N630LT: CTO → departs
///
/// Root cause: GroundConflictDetector classified the actively-moving LineUpPhase
/// aircraft as Stationary (phase-name list), putting the pair into the no-op
/// Stationary/Stationary bucket — no speed limit was ever written. The pilot of DAL802
/// refuses the clearance at the bar for the one lined up ahead, holds there until N630LT
/// has departed, and departs on a new clearance.
/// </summary>
[Collection("NavDbMutator")]
public class Issue409LuawTakeoffPassthroughTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue409-luaw-takeoff-passthrough-recording.zip";

    private static SessionRecording? LoadRecording() => RecordingLoader.Load(RecordingPath);

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var groundData = RecordingGroundData.Evergreen("CTO stopping behind a lined-up occupant");
        SimLogBuilder
            .CreateForTest(output)
            .EnableCategory("GroundConflictDetector", LogLevel.Debug)
            .EnableCategory("TakeoffPhase", LogLevel.Debug)
            .EnableCategory("FlightPhysics", LogLevel.Debug)
            .EnableCategory("RejectedTakeoff", LogLevel.Debug)
            .EnableCategory("RejectedTakeoffPhase", LogLevel.Debug)
            .InitializeSimLog();

        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    [Fact]
    public void ClearedForTakeoff_BehindLuawOccupant_StopsInsteadOfPassingThrough()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        // N237RU holds at the E bar on C, 85.8 ft from C's centreline and inside the MD81 wingtip path, so the queue behind it
        // stalls; this fixture is the CTO behind the LUAW occupant, so it is deleted before that queue forms.
        engine.Replay(recording, 780);
        engine.DeleteAircraft("N237RU", "DEL");
        // AAL739, ahead of the pair, refuses its recorded clearance for UAL514 on final and would hold the bar. Cleared again behind UAL514 it
        // goes, but so late that N630LT gets to the bar with UPS1342 lining up ahead and its takeoff clearance of t=910 already given, refuses, and
        // never lines up ahead of DAL802: AAL739 is deleted too.
        engine.DeleteAircraft("AAL739", "DEL");
        // Replay on to just before DAL802's CTO (t=877); N630LT received LUAW at t=853.
        for (int t = 781; t <= 875; t++)
        {
            engine.ReplayOneSecond();
        }

        AircraftState? dal = engine.FindAircraft("DAL802");
        AircraftState? luaw = engine.FindAircraft("N630LT");
        Assert.NotNull(dal);
        Assert.NotNull(luaw);
        output.WriteLine($"t=875 precondition: DAL802 phase={dal.Phases?.CurrentPhase?.Name} N630LT phase={luaw.Phases?.CurrentPhase?.Name}");

        // Step through the conflict window and past N630LT's departure, tracking the
        // closest approach while both aircraft are on the ground.
        double minSeparationFt = double.MaxValue;
        int minSeparationAt = -1;
        int lastTick = -1;
        bool refused = false;
        bool clearedAgain = false;
        for (int t = 876; t <= 1100; t++)
        {
            engine.ReplayOneSecond();
            lastTick = t;
            refused |= (dal.Phases?.CurrentPhase is HoldingShortPhase) && (dal.Ground.RefusedTakeoffAtSeconds is not null);
            if (!luaw.IsOnGround && !clearedAgain)
            {
                clearedAgain = true;
                Assert.True(engine.SendCommand("DAL802", "CTO").Success);
            }

            if (dal.IsOnGround && luaw.IsOnGround)
            {
                double sepFt = GeoMath.DistanceNm(dal.Position, luaw.Position) * 6076.12;
                if (sepFt < minSeparationFt)
                {
                    minSeparationFt = sepFt;
                    minSeparationAt = t;
                }
            }
            else if ((!dal.IsOnGround) && (!luaw.IsOnGround))
            {
                // Both airborne — the conflict window and its resolution are fully observed.
                break;
            }
        }

        output.WriteLine($"min on-ground separation {minSeparationFt:F0} ft at t={minSeparationAt}");
        output.WriteLine($"t={lastTick}: DAL802 phase={dal.Phases?.CurrentPhase?.Name} alt={dal.Altitude:F0} onGround={dal.IsOnGround}");
        output.WriteLine($"t={lastTick}: N630LT phase={luaw.Phases?.CurrentPhase?.Name} alt={luaw.Altitude:F0} onGround={luaw.IsOnGround}");

        // Buggy behavior bottomed out at ~1-40 ft (a pass-through). The conflict
        // detector's proximity stop keeps the pair at least a fuselage apart.
        Assert.True(
            minSeparationFt > 60,
            $"DAL802 passed through the LUAW aircraft N630LT: min on-ground separation {minSeparationFt:F0} ft at t={minSeparationAt}"
        );

        // The hold must resolve, not deadlock: N630LT departs on its t=910 CTO, and
        // DAL802, which refused its first clearance, departs on the second.
        Assert.True(refused, "DAL802 never refused the clearance given behind N630LT");
        Assert.False(luaw.IsOnGround, $"N630LT should have departed (phase={luaw.Phases?.CurrentPhase?.Name})");
        Assert.False(dal.IsOnGround, $"DAL802 should have departed after N630LT cleared the runway (phase={dal.Phases?.CurrentPhase?.Name})");
    }
}
