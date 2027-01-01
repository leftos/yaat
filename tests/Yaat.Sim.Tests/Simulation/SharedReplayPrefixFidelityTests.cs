using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The claim <see cref="SharedReplayPrefix"/> rests on: an engine it restores at a second goes on as a fresh replay of the recording
/// does, second by simulated second, over the longest window the tests starting there use. A restore that silently dropped state
/// would change what those tests assert.
///
/// <para>
/// The comparison is behavioural, as in <see cref="SfoPrefixRestoreFidelityTests"/>, which names the snapshot leaves that differ
/// between any two runs without being behaviour. Here both runs are written down and compared as lists, so the three seconds of one
/// recording share a single fresh replay.
/// </para>
/// </summary>
public class SharedReplayPrefixFidelityTests(ITestOutputHelper output)
{
    private const string TaxiCurvePath = "TestData/issue1429-sfo-taxi-curve-speed-recording.yaat-bug-report-bundle.zip";
    private const string TaxiCurveWhy = "gentle chord-chain curves on today's SFO";
    private const int FirstTaxiCurveSecond = 1280;

    private const string ExitOntoRunwayPath = "TestData/issue1467-sfo-exit-onto-runway-recording.yaat-bug-report-bundle.zip";
    private const string ExitOntoRunwayWhy = "an exit onto a crossing runway needs the runway split at the crossing node";
    private const int RolloutSecond = 1378;

    private const string GiveWayPath = SfoGiveWayPrefixFixture.BundlePath;
    private const string GiveWayWhy = SfoGiveWayPrefixFixture.LayoutWhy;
    private const int GiveWayLastSecond = 2400;

    /// <summary>The last second any test of the taxi-curve recording may still be running in.</summary>
    private const int TaxiCurveLastSecond = 2700;

    /// <summary>The fresh replay of the taxi-curve recording, from its first shared second on, stepped once for the whole class.</summary>
    private static readonly Lazy<List<SecondState>> FreshTaxiCurve = new(() =>
    {
        SimulationEngine fresh = NewFreshEngine(TaxiCurvePath, RecordingGroundData.Evergreen(TaxiCurveWhy), FirstTaxiCurveSecond);
        return PlayRecording(fresh, TaxiCurveLastSecond);
    });

    /// <summary>
    /// The seconds of the taxi-curve recording: SKW862's rollout before T, AAL436's taxi to LF (followed 400 s, and 10 s more past a
    /// snapshot), and EJA837 held on Z before B1. The engines go on through the recorded commands, a sub-tick at a time.
    /// </summary>
    [Theory]
    [InlineData(FirstTaxiCurveSecond, 1400)]
    [InlineData(1683, 2093)]
    [InlineData(1795, TaxiCurveLastSecond)]
    public void TaxiCurve_RestoredEngine_PlaysOnAsAFreshReplay(int second, int lastSecond)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (SharedReplayPrefix.NewEvergreenEngine(TaxiCurvePath, second, TaxiCurveWhy) is not { } restored)
        {
            return;
        }

        List<SecondState> expected = [.. FreshTaxiCurve.Value.Where(s => (s.Second > second) && (s.Second <= lastSecond))];
        AssertSameRun(expected, PlayRecording(restored, lastSecond));
    }

    /// <summary>CMD257's rollout on 28R: EXIT 1L to rest on 1L, then CROSS 28L to rest past it.</summary>
    [Fact]
    public void ExitOntoRunway_RestoredEngine_TicksAsAFreshReplay() => AssertRolloutRunsAlike(engine => ExitThenCross(engine, autoPullUp: false));

    /// <summary>CMD257's rollout on 28R with the pull-up on: EXIT 1L to the hold short of 28L on 1L, then CROSS 28L to rest past it.</summary>
    [Fact]
    public void ExitOntoRunway_AutoPullUp_RestoredEngine_TicksAsAFreshReplay() =>
        AssertRolloutRunsAlike(engine => ExitThenCross(engine, autoPullUp: true));

    /// <summary>CMD257's rollout on 28R: EXIT 10R, which is refused, then the ordinary exit to rest off the runway.</summary>
    [Fact]
    public void RefusedExit_RestoredEngine_TicksAsAFreshReplay() => AssertRolloutRunsAlike(RefusedExit);

    /// <summary>CMD257's rollout on 28R: EXIT 1L, then EXIT E, which comes once the turn onto 1L has begun, to rest off the runway.</summary>
    [Fact]
    public void ExitThenExitE_RestoredEngine_TicksAsAFreshReplay() => AssertRolloutRunsAlike(ExitThenExitE);

    /// <summary>UAL2237 held short before its recorded taxi clearance: a deferred GIVEWAY, waited out.</summary>
    [Fact]
    public void GiveWay_RestoredEngine_TicksAsAFreshReplay() => AssertGiveWayRunsAlike("GIVEWAY UAL926 TAXI GL L LF F 28L");

    /// <summary>UAL2237 held short before its recorded taxi clearance: a TAXI with a GIVEWAY block queued behind it, waited out.</summary>
    [Fact]
    public void QueuedGiveWay_RestoredEngine_TicksAsAFreshReplay() => AssertGiveWayRunsAlike("TAXI GL L LF F 28L HS F@LF; GIVEWAY UAL926 RWY 28L");

    /// <summary>
    /// Compares one path from the rollout. The paths part at their first command and a fork of one fresh engine would be a restore,
    /// so each has a fresh replay of its own.
    /// </summary>
    private void AssertRolloutRunsAlike(Func<SimulationEngine, List<SecondState>> run)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (SharedReplayPrefix.NewEvergreenEngine(ExitOntoRunwayPath, RolloutSecond, ExitOntoRunwayWhy) is not { } restored)
        {
            return;
        }

        SimulationEngine fresh = NewFreshEngine(ExitOntoRunwayPath, RecordingGroundData.Evergreen(ExitOntoRunwayWhy), RolloutSecond);
        AssertSameRun(run(fresh), run(restored));
    }

    private void AssertGiveWayRunsAlike(string command)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        int second = SfoGiveWayPrefixFixture.BeforeTaxiClearance;
        if (SharedReplayPrefix.NewVersionPinnedEngine(GiveWayPath, second, GiveWayWhy) is not { } restored)
        {
            return;
        }

        SimulationEngine fresh = NewFreshEngine(GiveWayPath, RecordingGroundData.VersionPinned(GiveWayPath, GiveWayWhy), second);
        AssertSameRun(GiveWay(fresh, command), GiveWay(restored, command));
    }

    private static SimulationEngine NewFreshEngine(string recordingPath, RecordingGroundData groundData, int second)
    {
        TestVnasData.EnsureInitialized();
        SessionRecording recording = Assert.IsType<SessionRecording>(RecordingLoader.Load(recordingPath));
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, second);
        return engine;
    }

    /// <summary>Plays the recording on through <paramref name="lastSecond"/>, by sub-ticks as the recording's tests step it.</summary>
    private static List<SecondState> PlayRecording(SimulationEngine engine, int lastSecond)
    {
        List<SecondState> run = [];
        for (int t = (int)Elapsed(engine) + 1; t <= lastSecond; t++)
        {
            for (int i = 0; i < SimulationEngine.PhysicsSubTickRate; i++)
            {
                engine.ReplayOneSubTick();
            }

            run.Add(Describe(engine));
        }

        return run;
    }

    private static List<SecondState> RefusedExit(SimulationEngine engine)
    {
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        Assert.False(engine.SendCommand("CMD257", "EXIT 10R").Success, "EXIT 10R was accepted");
        return TickUntil(engine, IsAtRestOffTheRunway);
    }

    private static List<SecondState> ExitThenExitE(SimulationEngine engine)
    {
        List<SecondState> run = TickUntil(engine, e => Elapsed(e) >= RolloutSecond + 1);
        AssertAccepted(engine.SendCommand("CMD257", "EXIT 1L"));
        run.AddRange(TickUntil(engine, e => Elapsed(e) >= RolloutSecond + 12));
        engine.SendCommand("CMD257", "EXIT E");
        run.AddRange(TickUntil(engine, IsAtRestOffTheRunway));
        return run;
    }

    private static List<SecondState> ExitThenCross(SimulationEngine engine, bool autoPullUp)
    {
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = autoPullUp;
        AssertAccepted(engine.SendCommand("CMD257", "EXIT 1L"));
        List<SecondState> run = TickUntil(
            engine,
            e => autoPullUp ? IsAtRestIn<HoldingShortPhase>(e, "CMD257") : IsAtRestIn<HoldingAfterExitPhase>(e, "CMD257")
        );
        AssertAccepted(engine.SendCommand("CMD257", "CROSS 28L"));
        bool crossing = false;
        run.AddRange(
            TickUntil(
                engine,
                e =>
                {
                    crossing |= e.FindAircraft("CMD257")?.Phases?.CurrentPhase is CrossingRunwayPhase;
                    return crossing && (IsAtRestIn<HoldingInPositionPhase>(e, "CMD257") || IsAtRestIn<HoldingAfterExitPhase>(e, "CMD257"));
                }
            )
        );
        return run;
    }

    private static List<SecondState> GiveWay(SimulationEngine engine, string command)
    {
        List<SecondState> run = TickUntil(engine, e => Elapsed(e) >= SfoGiveWayPrefixFixture.FirstBandSecond);
        AssertAccepted(engine.SendCommand("UAL2237", command));
        run.AddRange(TickUntil(engine, e => Elapsed(e) >= GiveWayLastSecond));
        return run;
    }

    private static List<SecondState> TickUntil(SimulationEngine engine, Func<SimulationEngine, bool> ended)
    {
        List<SecondState> run = [];
        while (!ended(engine))
        {
            Assert.True(run.Count < 400, "the run never reached its end");
            engine.TickOneSecond();
            run.Add(Describe(engine));
        }

        return run;
    }

    private static bool IsAtRestOffTheRunway(SimulationEngine engine) =>
        IsAtRestIn<HoldingAfterExitPhase>(engine, "CMD257") || IsAtRestIn<HoldingShortPhase>(engine, "CMD257");

    private static bool IsAtRestIn<TPhase>(SimulationEngine engine, string callsign) =>
        engine.FindAircraft(callsign) is { Phases.CurrentPhase: TPhase, GroundSpeed: < 0.5 };

    private static void AssertAccepted(CommandResult result) => Assert.True(result.Success, result.Message);

    private static double Elapsed(SimulationEngine engine) =>
        (engine.Scenario ?? throw new InvalidOperationException("The engine has no scenario loaded.")).ElapsedSeconds;

    private static SecondState Describe(SimulationEngine engine) =>
        new((int)Elapsed(engine), engine.World.GetSnapshot().ToDictionary(a => a.Callsign, Describe, StringComparer.Ordinal));

    private static AircraftSecond Describe(AircraftState aircraft) =>
        new()
        {
            Latitude = aircraft.Position.Lat,
            Longitude = aircraft.Position.Lon,
            TrueHeading = aircraft.TrueHeading.Degrees,
            GroundSpeed = aircraft.GroundSpeed,
            IndicatedAirspeed = aircraft.IndicatedAirspeed,
            Altitude = aircraft.Altitude,
            TargetSpeed = aircraft.Targets.TargetSpeed,
            SpeedLimit = aircraft.Ground.SpeedLimit,
            Taxiway = aircraft.Ground.AssignedTaxiRoute?.CurrentSegment?.TaxiwayName,
            CurrentPhase = aircraft.Phases?.CurrentPhase?.GetType().Name,
            Phases = string.Join(" > ", (aircraft.Phases?.Phases ?? []).Select(p => p.GetType().Name)),
            RequestedExit = aircraft.Phases?.RequestedExit is { } exit ? $"{exit.Taxiway} {exit.Side}" : null,
            WaitingCommands = aircraft.DeferredDispatches.Count + aircraft.Queue.Blocks.Count(b => (b.Trigger is not null) && !b.TriggerMet),
        };

    /// <summary>Fails at the first second the runs differ in, naming every aircraft that differs there.</summary>
    private void AssertSameRun(List<SecondState> fresh, List<SecondState> restored)
    {
        Assert.NotEmpty(fresh);
        foreach ((SecondState expected, SecondState actual) in fresh.Zip(restored))
        {
            Assert.Equal(expected.Second, actual.Second);
            List<string> mismatches =
            [
                .. expected
                    .Aircraft.Keys.Union(actual.Aircraft.Keys, StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Where(c => expected.Aircraft.GetValueOrDefault(c) != actual.Aircraft.GetValueOrDefault(c))
                    .Select(c => Mismatch(c, expected.Aircraft.GetValueOrDefault(c), actual.Aircraft.GetValueOrDefault(c))),
            ];
            Assert.True(
                mismatches.Count == 0,
                $"t={expected.Second}: the restored run diverges from the fresh replay:\n{string.Join("\n", mismatches)}"
            );
        }

        Assert.Equal(fresh.Count, restored.Count);
        output.WriteLine($"{fresh.Count} s compared, t={fresh[0].Second}-{fresh[^1].Second}, {fresh[^1].Aircraft.Count} aircraft at the end");
    }

    private static string Mismatch(string callsign, AircraftSecond? fresh, AircraftSecond? restored) =>
        string.Create(CultureInfo.InvariantCulture, $"{callsign}:\n  fresh   {fresh}\n  restore {restored}");

    private sealed record SecondState(int Second, Dictionary<string, AircraftSecond> Aircraft);

    private sealed record AircraftSecond
    {
        public required double Latitude { get; init; }
        public required double Longitude { get; init; }
        public required double TrueHeading { get; init; }
        public required double GroundSpeed { get; init; }
        public required double IndicatedAirspeed { get; init; }
        public required double Altitude { get; init; }
        public required double? TargetSpeed { get; init; }
        public required double? SpeedLimit { get; init; }
        public required string? Taxiway { get; init; }
        public required string? CurrentPhase { get; init; }
        public required string Phases { get; init; }
        public required string? RequestedExit { get; init; }

        /// <summary>Deferred clearances and queued blocks whose trigger has not been met: a give-way passing moves nothing at once.</summary>
        public required int WaitingCommands { get; init; }
    }
}
