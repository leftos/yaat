using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>Transmission pacing: stateless per-aircraft think time, one transmission per position per tick, a seeded gap.</summary>
public class AiPacingTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public AiPacingTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void ThinkTime_IsAPureFunctionOfCallsignAndRule_WithinBounds()
    {
        foreach (string? callsign in new[] { "N152SP", "SWA1234", "UAL1", "N7LJ" })
        {
            double think = AiPacing.ThinkTimeSeconds(callsign, "answer-taxi-out");
            Assert.InRange(think, AiPacing.ThinkMinSeconds, AiPacing.ThinkMaxSeconds);
            Assert.Equal(think, AiPacing.ThinkTimeSeconds(callsign, "answer-taxi-out"));
        }

        // Distinct rules draw independently, so one aircraft is not "quick" on every rule at once.
        Assert.NotEqual(AiPacing.ThinkTimeSeconds("N152SP", "answer-taxi-out"), AiPacing.ThinkTimeSeconds("N152SP", "hand-to-local"));
    }

    [Fact]
    public void ThinkTime_InTheCore_MatchesTheSimsOwnDraw_ForRealCallsignsAndEveryRule()
    {
        string[] callsigns = ["N152SP", "N7LJ", "SWA1234", "UAL1", "AAL2839", "SKW5921", "FDX1406", "DAL418", "N346G", "RCH871", "BAW285", "CAL004"];
        IDecisionRule[] rules =
        [
            new AnswerTaxiInRule(),
            new AnswerTaxiOutRule(),
            new ApproveCrossingRule(),
            new BorrowStretchRule(),
            new ConflictAlertInAiJurisdictionRule(),
            new HandoffUnacceptedRule(),
            new HandToDepartureRule(),
            new HandToLocalRule(),
            new PushOffStandRule(),
            new RunwayCrossingRule(),
            new StuckAircraftRule(),
            new UnansweredPilotRequestRule(),
            new LongWaitRule(),
            new GivenUpRule(),
        ];
        Assert.Equal(
            typeof(IDecisionRule).Assembly.GetTypes().Count(type => type.IsClass && !type.IsAbstract && type.IsAssignableTo(typeof(IDecisionRule))),
            rules.Length
        );

        foreach (string callsign in callsigns)
        {
            foreach (IDecisionRule rule in rules)
            {
                double range = AiPacing.ThinkMaxSeconds - AiPacing.ThinkMinSeconds;
                double expected = AiPacing.ThinkMinSeconds + (range * FinalApproachSpeedVariety.UnitInterval(callsign, rule.Name));
                Assert.Equal(expected, AiPacing.ThinkTimeSeconds(callsign, rule.Name));
            }
        }
    }

    [Fact]
    public void Gap_IsDrawnFromSeedPositionAndCount_AndIsSeedStable()
    {
        var first = new AiPacing(11, "OAK_GND");
        var second = new AiPacing(11, "OAK_GND");
        var otherSeed = new AiPacing(12, "OAK_GND");
        var otherPosition = new AiPacing(11, "OAK_TWR");
        foreach (AiPacing pacing in new[] { first, second, otherSeed, otherPosition })
        {
            pacing.MarkTransmitted(100);
        }

        double free = first.NextTransmitAtSeconds;
        Assert.Equal(free, second.NextTransmitAtSeconds);
        Assert.NotEqual(free, otherSeed.NextTransmitAtSeconds);
        Assert.NotEqual(free, otherPosition.NextTransmitAtSeconds);
        Assert.InRange(free, 100 + AiPacing.MinGapSeconds - AiPacing.GapJitterSeconds, 100 + AiPacing.MinGapSeconds + AiPacing.GapJitterSeconds);
        Assert.True(first.IssuedThisTick);
        Assert.False(first.CanTransmit(200));

        first.BeginTick();
        Assert.False(first.IssuedThisTick);
        Assert.False(first.CanTransmit(101));
        Assert.True(first.CanTransmit(100 + AiPacing.MinGapSeconds + AiPacing.GapJitterSeconds));

        first.MarkTransmitted(100);
        Assert.NotEqual(free, first.NextTransmitAtSeconds);

        first.Reset();
        Assert.True(first.CanTransmit(0));
        first.MarkTransmitted(100);
        Assert.Equal(free, first.NextTransmitAtSeconds);
    }

    [Fact]
    public void TryIssue_WaitsForTheThinkTime_ThenOnePerTick_ThenTheGap()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        var sink = new RecordingAiCommandSink();
        var pacing = new AiPacing(1, ground.PositionId);
        var memo = new AiAircraftMemo();
        var intent = new AiIntent("probe", "pacing test");
        const double now = 100;

        // The think-time clock starts on the first attempt; nothing goes out before it elapses.
        Assert.False(Scope(engine, aircraft, ground, now, pacing, sink).TryIssue(aircraft, memo, "TAXI B 28R", intent));
        Assert.Equal("probe", memo.ObservedRule);
        Assert.Null(memo.InFlight);
        Assert.Empty(sink.Issued);
        double think = AiPacing.ThinkTimeSeconds(aircraft.Callsign, "probe");
        Assert.False(Scope(engine, aircraft, ground, now + think - 0.5, pacing, sink).TryIssue(aircraft, memo, "TAXI B 28R", intent));

        AiRuleScope issuing = Scope(engine, aircraft, ground, now + think, pacing, sink);
        Assert.True(issuing.TryIssue(aircraft, memo, "TAXI B 28R", intent));
        AiCommandRequest request = Assert.Single(sink.Issued);
        Assert.Same(request, memo.InFlight);
        Assert.Equal("TAXI B 28R", request.Canonical);
        Assert.Equal(ground.PositionId, request.From.PositionId);
        Assert.Equal(now + think, memo.IssuedAtSeconds);
        Assert.Equal(now + think + AiRuleScope.EffectGraceSeconds, memo.EffectDeadlineSeconds);
        Assert.False(memo.CanAct(now + think));

        // A second aircraft this tick waits: one transmission per position per tick.
        var other = new AiAircraftMemo();
        other.Observe("probe", 0);
        Assert.False(issuing.TryIssue(aircraft, other, "TAXI B 28L", intent));

        // The next tick is inside the gap; a tick past the longest possible gap is not.
        pacing.BeginTick();
        Assert.False(Scope(engine, aircraft, ground, now + think + 1, pacing, sink).TryIssue(aircraft, other, "TAXI B 28L", intent));
        pacing.BeginTick();
        double clear = now + think + AiPacing.MinGapSeconds + AiPacing.GapJitterSeconds;
        Assert.True(Scope(engine, aircraft, ground, clear, pacing, sink).TryIssue(aircraft, other, "TAXI B 28L", intent));
        Assert.Equal(2, sink.Issued.Count);
    }

    [Fact]
    public void Memo_BoundedRetry_BacksOffAndGivesUpAfterTwoRetries()
    {
        var memo = new AiAircraftMemo();
        var request = new AiCommandRequest(1, null!, "N152SP", "TAXI B 28R", new AiIntent("probe", ""), null);

        memo.MarkIssued(request, 10, 15);
        memo.Intent = GroundIntent.TaxiIssued;
        memo.Complete(success: false, now: 12);
        Assert.Null(memo.InFlight);
        Assert.Equal(GroundIntent.None, memo.Intent);
        Assert.Equal(1, memo.Rejections);
        Assert.False(memo.GaveUp);
        Assert.False(memo.CanAct(12 + AiAircraftMemo.RetryBackoffSeconds - 1));
        Assert.True(memo.CanAct(12 + AiAircraftMemo.RetryBackoffSeconds));

        memo.MarkIssued(request, 22, 15);
        memo.Complete(success: false, now: 23);
        Assert.Equal(2, memo.Rejections);
        Assert.False(memo.GaveUp);
        Assert.True(memo.CanAct(23 + (2 * AiAircraftMemo.RetryBackoffSeconds)));

        memo.MarkIssued(request, 43, 15);
        memo.Complete(success: false, now: 44);
        Assert.Equal(3, memo.Rejections);
        Assert.True(memo.GaveUp);
        Assert.False(memo.CanAct(10_000));

        // A success clears the ledger.
        var fresh = new AiAircraftMemo();
        fresh.MarkIssued(request, 0, 15);
        fresh.Complete(success: false, now: 1);
        fresh.MarkIssued(request, 11, 15);
        fresh.Complete(success: true, now: 12);
        Assert.Equal(0, fresh.Rejections);
        Assert.True(fresh.CanAct(12));
    }

    private static AiRuleScope Scope(
        SimulationEngine engine,
        AircraftState aircraft,
        AiPositionConfig position,
        double now,
        AiPacing pacing,
        IAiCommandSink sink
    )
    {
        AiTickContext context = AiTestFixture.Context(engine, [aircraft], [position], now, [], sink);
        return new AiRuleScope
        {
            Tick = context,
            Position = position,
            Jurisdiction = context.View.Jurisdiction(position),
            Memos = new Dictionary<string, AiAircraftMemo>(StringComparer.Ordinal),
            Pacing = pacing,
        };
    }
}
