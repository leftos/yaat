using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// When AI Ground transfers a departure to the tower, and when it does so again, on the real taxi from OAK's stand 29 to
/// runway 30, which crosses no runway.
/// </summary>
public class HandToLocalRuleTests
{
    private const string RuleName = "hand-to-local";

    /// <summary>Longer than any think time or gap between transmissions.</summary>
    private const double Ample = 10;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public HandToLocalRuleTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void ThinkTime_Starts400FeetBeforeTheTransferIsDue_AndTheTransferFollows()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = Taxiing(_zoa);
        int early = 0;
        int noticed = 0;
        for (int t = 0; (t < 400) && (run.Probe.Sink.Issued.Count == 0); t++)
        {
            run.Engine.TickOneSecond();
            run.Evaluate(run.Engine.Scenario!.ElapsedSeconds);
            double? distanceFt = TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout);
            bool inNotice = distanceFt <= HandToLocalRule.HandoffDistanceFt + HandToLocalRule.TransferNoticeLeadFt;
            Assert.Equal(inNotice ? RuleName : null, run.Memo.ObservedRule);
            early += inNotice ? 0 : 1;
            noticed += (inNotice && (distanceFt > HandToLocalRule.HandoffDistanceFt)) ? 1 : 0;
        }

        AiCommandRequest said = Assert.Single(run.Probe.Sink.Issued);
        Assert.Equal("CT OAK_TWR", said.Canonical);
        Assert.Equal(RuleName, said.Intent.Rule);
        double atFt = TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout)!.Value;
        Assert.Equal($"{atFt:F0} ft from the departure-runway bar, no crossing ahead: transferred to OAK_TWR", said.Intent.Rationale);
        Assert.True(early > 0);
        Assert.True(noticed > 0);
    }

    [Fact]
    public void AircraftFirstSeenWithItsTransferDue_IsThoughtAboutFirst()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = Due(_zoa);
        double think = AiPacing.ThinkTimeSeconds(AiTestFixture.Callsign, RuleName);

        run.Evaluate(1000);
        run.Evaluate(1000 + think - 0.5);
        Assert.Empty(run.Probe.Sink.Issued);

        run.Evaluate(1000 + think);
        Assert.Single(run.Probe.Sink.Issued);
    }

    [Fact]
    public void HoldShortOfATaxiwayGivenOnTheWay_EndsTheThinkTime()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = Due(_zoa);
        run.Evaluate(1000);
        Assert.Equal(RuleName, run.Memo.ObservedRule);

        TaxiRoute route = run.Aircraft.Ground.AssignedTaxiRoute!;
        var hold = new HoldShortPoint { NodeId = route.CurrentSegment!.ToNodeId, Reason = HoldShortReason.ExplicitHoldShort };
        route.HoldShortPoints.Insert(0, hold);
        run.Evaluate(1000 + Ample);
        Assert.Null(run.Memo.ObservedRule);
        Assert.Empty(run.Probe.Sink.Issued);

        // Known and due, so the transfer is ready the moment nothing is in its way.
        hold.IsCleared = true;
        route.HoldShortPoints.Remove(hold);
        run.Evaluate(1001 + Ample);
        Assert.Single(run.Probe.Sink.Issued);
    }

    [Fact]
    public void RefusedTransfer_IsMadeAgain_AfterTheBackoff()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = Transferred(_zoa);
        run.Memo.Complete(success: false, 1010);
        Assert.Equal(GroundIntent.None, run.Memo.Intent);

        run.Evaluate(1010 + AiAircraftMemo.RetryBackoffSeconds - 1);
        Assert.Single(run.Probe.Sink.Issued);

        run.Evaluate(1010 + AiAircraftMemo.RetryBackoffSeconds + Ample);
        Assert.Equal(2, run.Probe.Sink.Issued.Count);
        Assert.Equal(GroundIntent.HandedToLocal, run.Memo.Intent);
    }

    [Fact]
    public void TransferNotAnsweredYet_IsNotRepeated_EvenWithoutTheMark()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = Transferred(_zoa);
        run.Memo.Intent = GroundIntent.None;

        run.Evaluate(1010 + (2 * Ample));

        Assert.Single(run.Probe.Sink.Issued);
    }

    [Theory]
    [InlineData(GroundIntent.TaxiIssued)]
    [InlineData(GroundIntent.CrossingIssued)]
    [InlineData(GroundIntent.None)]
    public void AnotherCommandToTheAircraft_LetsTheTransferBeMadeAgain(GroundIntent intent)
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = Transferred(_zoa);
        run.Memo.Complete(success: true, 1010);
        run.Evaluate(1010 + Ample);
        Assert.Single(run.Probe.Sink.Issued);
        Assert.Equal(GroundIntent.HandedToLocal, run.Memo.Intent);

        run.Memo.Intent = intent;
        Assert.Equal(intent, run.Memo.Intent);
        run.Evaluate(1010 + (2 * Ample));

        Assert.Equal(2, run.Probe.Sink.Issued.Count);
        Assert.Equal(GroundIntent.HandedToLocal, run.Memo.Intent);
    }

    [Fact]
    public void HumanOnTheTower_GetsTheTransferToo()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = Due(_zoa, TestAiPositions.OakGround(_zoa));
        run.Evaluate(1000);
        run.Evaluate(1000 + Ample);
        Assert.Empty(run.Probe.Sink.Issued);

        run.Engine.Scenario!.SoloTrainingMode = true;
        run.Engine.Scenario.StudentPosition = TestAiPositions.OakTower(_zoa).Identity;
        run.Evaluate(1001 + Ample);

        Assert.Equal("CT OAK_TWR", Assert.Single(run.Probe.Sink.Issued).Canonical);
    }

    /// <summary>Due and transferred at 1010, the outcome still to come.</summary>
    private static TransferRun Transferred(ArtccConfigRoot zoa)
    {
        TransferRun run = Due(zoa);
        run.Evaluate(1000);
        run.Evaluate(1010);
        Assert.Single(run.Probe.Sink.Issued);
        Assert.Equal(GroundIntent.HandedToLocal, run.Memo.Intent);
        return run;
    }

    private static TransferRun Due(ArtccConfigRoot zoa) => Due(zoa, TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa));

    /// <summary>The departure within the hand-off distance of its runway's bar, no pass made yet.</summary>
    private static TransferRun Due(ArtccConfigRoot zoa, params AiPositionConfig[] staffed)
    {
        TransferRun run = Taxiing(zoa, staffed);
        AiTestFixture.TickUntil(
            run.Engine,
            AiTestFixture.Callsign,
            ac => TaxiRouteProgress.DistanceToDestinationBarFt(ac, run.Layout) <= HandToLocalRule.HandoffDistanceFt,
            400
        );
        return run;
    }

    private static TransferRun Taxiing(ArtccConfigRoot zoa) => Taxiing(zoa, TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa));

    private static TransferRun Taxiing(ArtccConfigRoot zoa, params AiPositionConfig[] staffed)
    {
        string scenario = AiTestFixture.ParkedAtOak.Replace("\"parking\": \"SIG1\"", "\"parking\": \"29\"", StringComparison.Ordinal);
        SimulationEngine engine = AiTestFixture.Load(scenario, zoa, 7, staffed);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        return new TransferRun(engine, aircraft, engine.ResolveGroundLayout(aircraft)!, new RuleProbe(engine, staffed), new HandToLocalRule());
    }

    private sealed record TransferRun(
        SimulationEngine Engine,
        AircraftState Aircraft,
        AirportGroundLayout Layout,
        RuleProbe Probe,
        HandToLocalRule Rule
    )
    {
        public AiAircraftMemo Memo => Probe.Memos[AiTestFixture.Callsign];

        public void Evaluate(double now) => Rule.Evaluate(Probe.Scope([Aircraft], now));
    }
}
