using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E tests for GitHub issue #1357 (YAAT-1330): an aircraft cleared <c>CTO MLT 28L</c> from 28R is judged on 28R for the rest
/// of its pattern work.
///
/// Recording: "S2-OAK-3 (2) | VFR Sequencing" at OAK. At t=472 N342T, lined up on 28R, is cleared <c>CTO MLT 28L</c>: the clearance
/// sets its assigned runway to 28L and its departure runway to 28R, and the departure runway is never cleared. Every occupancy
/// judge read <c>DepartureRunway ?? AssignedRunway</c> whatever the phase, so N342T's later touch-and-goes on 28L counted as
/// occupying 28R: N172SP's 28R takeoff clearance at t=857 drew "traffic on runway 28R (N342T)", and at t=1089 N80ZU, cleared to
/// land 28R, went around for "N342T on 28R (landing rollout, …)".
///
/// The fix judges a phase-driven aircraft against the runway its current phase runs on: the departure runway only while it is
/// lining up, taking off or rejecting a takeoff, the assigned runway otherwise. Full replay from t=0: the fix changes no behaviour
/// before the first misjudgement.
/// </summary>
public class Issue1357CrossRunwayTouchAndGoOccupancyTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1357-oak-cto-mlt-28l-occupancy-recording.zip";

    // Inside N342T's 28R takeoff roll after its CTO MLT 28L at t=472: the recording shows it on the ground at 56 kt, lifting off by t=500.
    private const int N342TTakeoffRollTime = 495;

    // N172SP's recorded CTO MRT on 28R (client log 19:50:05).
    private const int N172SpTakeoffClearanceTime = 857;

    // N80ZU's recorded go-around for N342T (client log 20:00:00).
    private const int GoAroundTime = 1089;

    // 30 s past the go-around (20:00:30); the recording itself ends at t=1100.
    private const int GoAroundWindowEnd = 1119;

    // Before N342T's last touch-and-go on 28L in this window (main: touchdown t=1071; painted-map layout: t=1063).
    private const int LastTouchAndGoSearchStart = 1040;

    // N172SP on final, before its rollout picks an exit (it lands 28R at t≈561 and exited at E in the recording).
    private const int N172SpOnFinalTime = 550;

    // The earliest second N172SP's TAXI C B 28R is re-issued, once it is holding after its exit at E.
    private const int N172SpReTaxiEarliestTime = 598;

    private static SessionRecording? LoadRecording() => RecordingLoader.Load(RecordingPath);

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        return new SimulationEngine(
            RecordingGroundData.Evergreen("which runway a pattern aircraft occupies must hold on today's OAK"),
            PushPlanStore.CreateShipped()
        );
    }

    private static void AssertWindGridAttached(SimulationEngine engine) =>
        Assert.True(engine.World.Weather?.WindGrid is not null, "the replay's GFS wind grid is not attached");

    private static RunwayInfo Oak(string designator) =>
        NavigationDatabase.Instance.GetRunway("OAK", designator) ?? throw new InvalidOperationException($"OAK {designator} missing from navdata");

    /// <summary>
    /// YAAT-3291: another test class resetting the wind-grid registry while this class replays must not take the recording's
    /// pinned GFS grid away from the replay.
    /// </summary>
    [Fact]
    public async Task AnotherClassResettingItsIsolatedRegistry_LeavesTheReplayGridAttached()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if ((recording is null) || (engine is null))
        {
            return;
        }

        // Another class's flow: its own isolated registry, registered into and reset.
        await Task.Run(
            () =>
            {
                using IDisposable isolation = WindGridRegistry.IsolateForTests();
                WindGridRegistry.Register(Grib2ReaderTests.LoadSample());
                WindGridRegistry.ResetForTests();
            },
            TestContext.Current.CancellationToken
        );
        engine.Replay(recording, 0);
        AssertWindGridAttached(engine);
    }

    [Fact]
    public void N342T_TouchAndGoOn28L_IsARunwayUserOf28LNot28R()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if ((recording is null) || (engine is null))
        {
            return;
        }

        engine.Replay(recording, LastTouchAndGoSearchStart);
        AssertWindGridAttached(engine);
        AircraftState? n342t = engine.FindAircraft("N342T");
        int t = LastTouchAndGoSearchStart;
        for (; (t < GoAroundWindowEnd) && (n342t?.Phases?.CurrentPhase is not TouchAndGoPhase { HasLiftedOff: true }); t++)
        {
            engine.ReplayOneSecond();
            n342t = engine.FindAircraft("N342T");
        }

        Assert.NotNull(n342t);
        Assert.True(
            n342t.Phases?.CurrentPhase is TouchAndGoPhase { HasLiftedOff: true },
            "hung: N342T never airborne in a touch-and-go before the window end"
        );
        output.WriteLine(
            $"t={t}: phase={n342t.Phases?.CurrentPhase?.GetType().Name} onGround={n342t.IsOnGround} "
                + $"assigned={n342t.Phases?.AssignedRunway?.Designator} departure={n342t.Phases?.DepartureRunway?.Designator}"
        );

        // N342T is airborne in its last touch-and-go on 28L: a touch-and-go is a departure once
        // airborne (7110.65 3-8-2), so the phase classifier calls it Departing — on 28L, not 28R.
        Assert.False(n342t.IsOnGround);
        Assert.Equal(RunwayUseKind.Departing, RunwayOccupancy.ClassifyByPhase(n342t, Oak("28L")));
        Assert.Null(RunwayOccupancy.ClassifyByPhase(n342t, Oak("28R")));
    }

    [Fact]
    public void N80ZU_LandingOn28R_DoesNotGoAroundForN342TOn28L()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if ((recording is null) || (engine is null))
        {
            return;
        }

        List<string> goArounds = [];
        engine.WarningEmitted += (callsign, warning) =>
        {
            if ((callsign == "N80ZU") && warning.Contains("go-around: N342T on 28R", StringComparison.Ordinal))
            {
                goArounds.Add(warning);
            }
        };

        engine.Replay(recording, GoAroundTime - 10);
        AssertWindGridAttached(engine);
        bool landedOn28R = false;
        for (int t = GoAroundTime - 10; t < GoAroundWindowEnd; t++)
        {
            engine.ReplayOneSecond();
            AircraftState? n80zu = engine.FindAircraft("N80ZU");
            landedOn28R |=
                (n80zu?.Phases is { CurrentPhase: LandingPhase or RunwayExitPhase, AssignedRunway: { } assigned }) && assigned.Id.Contains("28R");
        }

        Assert.Empty(goArounds);
        Assert.True(landedOn28R, "N80ZU should reach its 28R landing or exit inside the window");
    }

    [Fact]
    public void N172SP_TakeoffClearanceOn28R_DrawsNoTrafficWarningForN342T()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if ((recording is null) || (engine is null))
        {
            return;
        }

        List<string> warnings = [];
        engine.WarningEmitted += (callsign, warning) =>
        {
            if (callsign == "N172SP")
            {
                warnings.Add(warning);
            }
        };

        // The recording's exit at E: the rollout now judges E a standard exit out of default braking reach and rolls to G,
        // from which the recorded TAXI C B 28R does not resolve.
        engine.Replay(recording, N172SpOnFinalTime);
        AssertWindGridAttached(engine);
        CommandResult exitE = engine.SendCommand("N172SP", "EXIT E");
        Assert.True(exitE.Success, $"EXIT E refused: {exitE.Message}");
        bool reTaxied = false;
        for (int t = N172SpOnFinalTime; t <= N172SpTakeoffClearanceTime; t++)
        {
            // The recorded TAXI C B 28R now lands while N172SP is still rolling out, so it is re-issued once it holds after the exit.
            if (!reTaxied && (t >= N172SpReTaxiEarliestTime) && (engine.FindAircraft("N172SP")?.Phases?.CurrentPhase is HoldingAfterExitPhase))
            {
                CommandResult taxi = engine.SendCommand("N172SP", "TAXI C B 28R");
                Assert.True(taxi.Success, $"t={t}: TAXI C B 28R refused: {taxi.Message}");
                output.WriteLine($"t={t}: N172SP re-issued TAXI C B 28R");
                reTaxied = true;
            }

            engine.ReplayOneSecond();
        }

        AircraftState? n342t = engine.FindAircraft("N342T");
        Assert.NotNull(n342t);
        output.WriteLine($"t={N172SpTakeoffClearanceTime + 1}: N342T phase={n342t.Phases?.CurrentPhase?.GetType().Name}");
        foreach (string warning in warnings)
        {
            output.WriteLine($"N172SP warning: {warning}");
        }

        AircraftState? n172sp = engine.FindAircraft("N172SP");
        Assert.NotNull(n172sp);
        Assert.True(
            n172sp.Phases?.CurrentPhase is LineUpPhase or TakeoffPhase,
            $"N172SP should be lining up or taking off at t={N172SpTakeoffClearanceTime + 1}, was {n172sp.Phases?.CurrentPhase?.GetType().Name}"
        );
        Assert.DoesNotContain(
            warnings,
            w => w.Contains("traffic on runway 28R", StringComparison.Ordinal) && w.Contains("N342T", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void N342T_TakeoffRollOn28R_IsDepartingOn28RNot28L()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if ((recording is null) || (engine is null))
        {
            return;
        }

        engine.Replay(recording, N342TTakeoffRollTime);
        AssertWindGridAttached(engine);
        AircraftState? n342t = engine.FindAircraft("N342T");
        Assert.NotNull(n342t);
        output.WriteLine(
            $"t={N342TTakeoffRollTime}: phase={n342t.Phases?.CurrentPhase?.GetType().Name} "
                + $"assigned={n342t.Phases?.AssignedRunway?.Designator} departure={n342t.Phases?.DepartureRunway?.Designator}"
        );

        Assert.Equal(RunwayUseKind.Departing, RunwayOccupancy.ClassifyByPhase(n342t, Oak("28R")));
        Assert.Null(RunwayOccupancy.ClassifyByPhase(n342t, Oak("28L")));
    }
}
