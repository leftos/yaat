using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Pilot;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// An AI ground command that waits out the pilot's reaction delay counts by what becomes of it when the delay ends: a refusal as one
/// given at once, a command that never fires as nothing. SFO with the real ground brain, whose taxi to the arrival is sent to a stand
/// that does not exist, which is found only when the taxi applies.
/// </summary>
public class AiDelayedRefusalTests(ITestOutputHelper output)
{
    private const string NoSuchStand = "Cannot find parking 'ZZ99'";
    private const int Delay = 8;

    /// <summary>Longer than three refused taxis take, each with its delay and the back-off after it.</summary>
    private const int LongEnoughToGiveUp = 240;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    [Fact]
    public void ArrivalTaxiRefusedAtTheEndOfItsDelay_IsReportedAndGivenUpAfterThree()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = Ask(Delay);

        stage.TickUntilIssued(1, 30);
        Assert.Single(stage.Arrival.DeferredDispatches);
        Assert.Empty(stage.Refusals());
        stage.Tick(LongEnoughToGiveUp);

        output.WriteLine($"{stage.Sink.Taxis.Count} taxis: {string.Join("; ", stage.Sink.Taxis.Select(t => $"{t.AtSeconds:0} s {t.Canonical}"))}");
        AiAnomalyEvent[] refusals = stage.Refusals();
        Assert.True(
            (stage.Sink.Taxis.Count == 3) && (refusals.Length == 3),
            $"{stage.Sink.Taxis.Count} taxis in {LongEnoughToGiveUp} s, {refusals.Length} refusals recorded"
        );
        Assert.All(refusals, refusal => Assert.Contains(NoSuchStand, refusal.Detail, StringComparison.Ordinal));
        Assert.True(stage.Memo.GaveUp);
    }

    [Fact]
    public void SupersededBeforeItFires_CountsNothing()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = Ask(Delay);
        stage.TickUntilIssued(2, 60);
        Assert.Equal(1, stage.Memo.Rejections);
        stage.Tick(2);
        Assert.Single(stage.Arrival.DeferredDispatches);

        // A second taxi would only wait its turn behind the first; a set-down cancels what still waits.
        Assert.True(stage.Engine.SendCommand(stage.Callsign, $"WARPG @{stage.Stand}").Success);
        Assert.Empty(stage.Arrival.DeferredDispatches);
        stage.Tick(Delay + 4);

        Assert.Empty(stage.Arrival.DeferredDispatches);
        Assert.Equal(1, stage.Memo.Rejections);
        Assert.Single(stage.Refusals());
        Assert.Equal(2, stage.Sink.Taxis.Count);
    }

    [Fact]
    public void SampledZeroDelay_RefusalCounts()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = Ask(Delay);
        stage.Engine.Scenario!.CommandRunDelayMinSeconds = 0;
        stage.Engine.Scenario.CommandRunDelayMaxSeconds = 1;
        stage.Engine.World.ReactionDelayRng = DrawingZeroFirst();

        stage.TickUntilIssued(1, 30);
        Assert.Equal(0, Assert.Single(stage.Arrival.DeferredDispatches).RemainingSeconds);
        stage.Tick(1);

        Assert.Empty(stage.Arrival.DeferredDispatches);
        Assert.Equal(1, stage.Memo.Rejections);
        Assert.Contains(NoSuchStand, Assert.Single(stage.Refusals()).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AppliedAtTheEndOfItsDelay_ClearsTheCount()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = Ask(Delay);
        stage.TickUntilIssued(1, 30);
        stage.Sink.KeepsTheStand = true;
        stage.TickUntilIssued(2, 60);
        stage.Tick(2);
        Assert.Single(stage.Arrival.DeferredDispatches);
        Assert.Equal(1, stage.Memo.Rejections);

        stage.Tick(Delay);

        Assert.Equal(stage.Stand, stage.Arrival.ActiveOrStoredTaxiRoute?.DestinationParking);
        Assert.Equal(0, stage.Memo.Rejections);
    }

    [Fact]
    public void RestoredDuringTheDelay_StartsAfresh()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = Ask(Delay);
        stage.TickUntilIssued(2, 60);
        stage.Tick(2);
        Assert.Single(stage.Arrival.DeferredDispatches);
        Assert.Single(stage.Refusals());

        stage.Engine.RestoreFromSnapshot(stage.Engine.CaptureSnapshot());
        Assert.Single(stage.Arrival.DeferredDispatches);
        stage.Tick(LongEnoughToGiveUp);

        // The restored taxi was refused too, and counted for nobody; the brain's own three since then are all it counts.
        Assert.Equal(2 + 3, stage.Sink.Taxis.Count);
        Assert.Equal(3, stage.Refusals().Length);
        Assert.True(stage.Memo.GaveUp);
    }

    [Fact]
    public void FateOfAPositionAPersonTookOver_IsNobodys()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = Ask(Delay);
        stage.TickUntilIssued(1, 30);
        stage.Tick(2);
        Assert.Single(stage.Arrival.DeferredDispatches);

        // A person works the position for two seconds and hands it back while the taxi still waits.
        SimScenarioState scenario = stage.Engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = TestAiPositions.SfoGround(_zoa).Identity;
        stage.Tick(2);
        scenario.SoloTrainingMode = false;
        stage.Tick(Delay - 3);

        Assert.Empty(stage.Arrival.DeferredDispatches);
        Assert.Empty(stage.Refusals());
        Assert.False(stage.Brain.Memos.TryGetValue(stage.Callsign, out AiAircraftMemo? memo) && (memo.Rejections > 0));
    }

    [Fact]
    public void FateAfterARuleThrew_IsForgotten()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        var thrower = new ThrowingBrain(TestAiPositions.NorCalApproach(_zoa));
        Stage stage = Ask(_zoa, Delay, thrower);
        stage.TickUntilIssued(1, 30);
        stage.Tick(2);
        Assert.Single(stage.Arrival.DeferredDispatches);

        thrower.Throws = true;
        Assert.Throws<InvalidOperationException>(() => AiTestFixture.Tick(stage.Engine, 1));
        thrower.Throws = false;
        for (int second = 0; (second < LongEnoughToGiveUp) && (stage.Arrival.DeferredDispatches.Count > 0); second++)
        {
            stage.Tick(1);
        }

        Assert.Empty(stage.Arrival.DeferredDispatches);
        Assert.Empty(stage.Refusals());
        Assert.False(stage.Brain.Memos.TryGetValue(stage.Callsign, out AiAircraftMemo? memo) && (memo.Rejections > 0));
    }

    /// <summary>A position whose one rule throws while <see cref="Throws"/> is set.</summary>
    private sealed class ThrowingBrain(AiPositionConfig position) : IPositionBrain
    {
        public AiPositionConfig Position { get; } = position;

        public bool Throws { get; set; }

        public void Tick(AiTickContext context)
        {
            if (Throws)
            {
                throw new InvalidOperationException("the probe rule threw");
            }
        }

        public void Reset() { }
    }

    internal static SerializableRandom DrawingZeroFirst()
    {
        int seed = Enumerable.Range(0, 100).First(s => new SerializableRandom(s).Next(0, 2) == 0);
        return new SerializableRandom(seed);
    }

    /// <summary>
    /// The first of the two arrivals has asked the real ground brain for taxi; each command waits <paramref name="delay"/> seconds.
    /// </summary>
    private Stage Ask(int delay) => Ask(_zoa!, delay);

    /// <summary><see cref="Ask(int)"/>, with the brains of <paramref name="others"/> run beside the ground brain.</summary>
    internal static Stage Ask(ArtccConfigRoot zoa, int delay, params IPositionBrain[] others)
    {
        var pair = SfoTwoArrivals.Load(zoa, delay);
        SimulationEngine engine = pair.Engine;
        AiPositionConfig ground = TestAiPositions.SfoGround(zoa);
        var brain = new GroundBrain(ground);
        var sink = new NoSuchStandSink(engine, pair.First.Callsign);
        engine.ControllerAi = new AiControllerService(
            [brain, .. others],
            new HeadlessAiStaffing([ground, .. others.Select(other => other.Position)], engine.Scenario!),
            sink,
            engine.Scenario!.ControllerAi!
        );
        return new Stage(engine, brain, sink, pair.First.Callsign, pair.AskForTaxi(pair.First));
    }

    internal sealed class Stage(SimulationEngine engine, GroundBrain brain, NoSuchStandSink sink, string callsign, string stand)
    {
        private readonly List<AiAnomalyEvent> _anomalies = [];

        public SimulationEngine Engine => engine;

        public GroundBrain Brain => brain;

        public NoSuchStandSink Sink => sink;

        public string Callsign => callsign;

        public string Stand => stand;

        public AircraftState Arrival => engine.FindAircraft(callsign)!;

        public AiAircraftMemo Memo => brain.Memos[callsign];

        /// <summary>The refusals of the arrival's commands since the last call.</summary>
        public AiAnomalyEvent[] Refusals()
        {
            Collect();
            AiAnomalyEvent[] collected = [.. _anomalies.Where(a => a.Kind == AiAnomalyKind.CommandRejected)];
            _anomalies.RemoveAll(a => a.Kind == AiAnomalyKind.CommandRejected);
            return collected;
        }

        /// <summary>Every opening and closing so far of the arrival's abandoned episode.</summary>
        public AiAnomalyEvent[] Abandonments()
        {
            Collect();
            return [.. _anomalies.Where(a => a.Kind == AiAnomalyKind.CommandAbandoned)];
        }

        public void Tick(int seconds)
        {
            for (int second = 0; second < seconds; second++)
            {
                AiTestFixture.Tick(engine, 1);
                Collect();
            }
        }

        /// <summary>Ticks to the second in which the arrival's taxi of that count is issued.</summary>
        public void TickUntilIssued(int count, int budgetSeconds)
        {
            for (int second = 0; (second < budgetSeconds) && (sink.Taxis.Count < count); second++)
            {
                Tick(1);
            }

            Assert.Equal(count, sink.Taxis.Count);
        }

        private void Collect() => _anomalies.AddRange(engine.Scenario!.AiAnomalies.Drain().Where(a => a.SubjectKey == callsign));
    }

    /// <summary>
    /// The engine's own sink, which hears the brain's taxi of one aircraft with its stand replaced by one that does not exist: the
    /// taxiways and the number stay the brain's.
    /// </summary>
    internal sealed class NoSuchStandSink(SimulationEngine engine, string callsign) : IAiCommandSink
    {
        private readonly EngineAiCommandSink _inner = new(engine);

        /// <summary>Every taxi to a stand issued to the aircraft, as sent on.</summary>
        public List<(double AtSeconds, string Canonical)> Taxis { get; } = [];

        public bool KeepsTheStand { get; set; }

        /// <summary>Those taxis as the brain worded them.</summary>
        public List<string> Worded { get; } = [];

        /// <summary>When each standby was issued to the aircraft.</summary>
        public List<double> Standbys { get; } = [];

        public void Issue(AiCommandRequest request)
        {
            AiCommandRequest sent = request;
            if ((request.Callsign == callsign) && request.Canonical.StartsWith("TAXI ", StringComparison.Ordinal))
            {
                sent = KeepsTheStand ? request : request with { Canonical = ToNoSuchStand(request.Canonical) };
                Taxis.Add((engine.Scenario!.ElapsedSeconds, sent.Canonical));
                Worded.Add(request.Canonical);
            }
            else if ((request.Callsign == callsign) && request.Canonical.StartsWith("STBY", StringComparison.Ordinal))
            {
                Standbys.Add(engine.Scenario!.ElapsedSeconds);
            }

            _inner.Issue(sent);
        }

        public IReadOnlyList<AiCommandOutcome> DrainOutcomes() => _inner.DrainOutcomes();

        private static string ToNoSuchStand(string taxi) => string.Join(' ', taxi.Split(' ').Select(word => word.StartsWith('@') ? "@ZZ99" : word));
    }
}
