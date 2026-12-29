using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// When AI Ground transfers a departure to the tower, and when it does so again, on the real taxi from OAK's stand 29 to
/// runway 30, which crosses no runway, and on taxis that cross one shortly before the departure bar.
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

    /// <summary>From SIG1 to OAK's 28L the taxi crosses 28R less than the hand-off distance before the departure bar.</summary>
    [Fact]
    public void CrossingClearedEarly_WithinTheHandoffDistance_HoldsTheTransfer_UntilItIsBehind()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = TaxiingAcross28R(_zoa);
        HoldShortPoint crossing = TheCrossing(run);
        Assert.InRange(FromBarToDepartureBarFt(run, crossing), 1, HandToLocalRule.HandoffDistanceFt - 1);
        Assert.True(run.Engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
        Assert.True(crossing.IsCleared);

        int heldWithinTheDistance = 0;
        for (int t = 0; (t < 900) && (run.Probe.Sink.Issued.Count == 0); t++)
        {
            run.Engine.TickOneSecond();
            bool ahead = RouteRows
                .RouteOf(run.Aircraft, run.Layout)!
                .Bars.Any(bar => (bar.Bar.Node == crossing.NodeId) && (bar.Leg >= run.Aircraft.Ground.AssignedTaxiRoute!.CurrentSegmentIndex));
            run.Evaluate(run.Engine.Scenario!.ElapsedSeconds);
            if (ahead || (run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase))
            {
                Assert.Empty(run.Probe.Sink.Issued);
                bool within = TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout) <= HandToLocalRule.HandoffDistanceFt;
                heldWithinTheDistance += within ? 1 : 0;
            }
        }

        Assert.True(heldWithinTheDistance > 0);
        Assert.Equal("CT OAK_TWR", Assert.Single(run.Probe.Sink.Issued).Canonical);
    }

    [Fact]
    public void HoldShortOfARunway_CountsAsACrossing_OnceItIsCleared()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = TaxiingAcross28R(_zoa);
        int node = TheCrossing(run).NodeId;
        Assert.True(run.Engine.SendCommand(AiTestFixture.Callsign, "HS 28R").Success);
        HoldShortPoint hold = run.Aircraft.Ground.AssignedTaxiRoute!.GetHoldShortAt(node)!;
        Assert.Equal((HoldShortReason.ExplicitHoldShort, false), (hold.Reason, hold.IsCleared));
        Assert.Equal(BarKind.Taxiway, KindAt(run, node));

        Assert.True(run.Engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);

        Assert.True(hold.IsCleared);
        Assert.Equal(BarKind.RunwayCrossing, KindAt(run, node));
    }

    [Fact]
    public void ClearedHoldShortOfATaxiway_IsNoCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferRun run = TaxiingAcross28R(_zoa);
        TaxiRoute route = run.Aircraft.Ground.AssignedTaxiRoute!;
        int node = route.CurrentSegment!.ToNodeId;
        Assert.Null(run.Layout.Nodes[node].RunwayId);
        route.HoldShortPoints.Insert(
            0,
            new HoldShortPoint
            {
                NodeId = node,
                Reason = HoldShortReason.ExplicitHoldShort,
                IsCleared = true,
            }
        );

        Assert.Equal(BarKind.Taxiway, KindAt(run, node));
    }

    /// <summary>
    /// At SFO, F and C lead across 28L to 28R's bar between the parallels: the departure is sent once its tail is clear of 28L, or
    /// from the bar when Ground has had no time for it before it stands there. The pilot calls the tower only then.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LastCrossingBetweenTheParallels_IsSentOnceAcross_OrFromTheBar(bool atTheBar)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.SfoGround(_zoa);
        AiPositionConfig tower = TestAiPositions.TowerCab(_zoa, "SFO_TWR", ControlRole.Local, "SFO");
        bool standing = false;
        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak.Replace("\"OAK\"", "\"SFO\"").Replace("SIG1", "B12"),
            _zoa,
            7,
            [ground, tower],
            null,
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new BusyGround(p, () => atTheBar && !standing)
        );
        AircraftState departure = SouthOf28LOnF(engine);
        departure.TunedPosition = ground.Identity;
        CommandResult cross = engine.SendCommand(departure.Callsign, "CROSS 28L");
        Assert.True(cross.Success, cross.Message);

        List<RecordedCommand> Contacts() =>
            [
                .. engine
                    .Scenario!.ActionLog.OfType<RecordedCommand>()
                    .Where(said => (said.Callsign == departure.Callsign) && said.Command.StartsWith("CT ", StringComparison.Ordinal)),
            ];
        bool crossed = false;
        for (int t = 0; (t < 600) && (Contacts().Count == 0); t++)
        {
            Assert.Null(departure.PendingPilotRequest);
            AiTestFixture.Tick(engine, 1);
            crossed |= departure.Phases?.CurrentPhase is CrossingRunwayPhase;
            standing |= TaxiRouteProgressTests.IsAtTheDepartureBar(departure);
        }

        Assert.True(crossed);
        Assert.Equal("CT SFO_TWR", Assert.Single(Contacts()).Command);
        Assert.True(TaxiRouteProgressTests.IsAtTheDepartureBar(departure) == atTheBar, departure.Phases?.CurrentPhase?.Name);

        AiTestFixture.TickUntil(engine, departure.Callsign, ac => ac.PendingPilotRequest is { Kind: PilotPendingRequestKind.Takeoff }, 60);
        Assert.True(departure.TunedPosition?.IsSamePositionByCallsign(tower.Identity));
        Assert.Equal(0, engine.Scenario!.AiAnomalies.OpenCount);
        AiTestFixture.Tick(engine, 60);
        Assert.Single(Contacts());
        Assert.True(TaxiRouteProgressTests.IsAtTheDepartureBar(departure), departure.Phases?.CurrentPhase?.Name);
    }

    /// <summary>
    /// A taxi given from 28L's bar starts at that bar, which is then no bar of the route's legs: its crossing still comes first, whether
    /// it is cleared with the taxi or by Ground afterwards.
    /// </summary>
    [Theory]
    [InlineData("TAXI F C 28R CROSS 28L")]
    [InlineData("TAXI F C 28R")]
    public void CrossingFromTheRoutesStart_HoldsTheTransfer_UntilTheTailIsAcross(string taxi)
    {
        if (_zoa is null)
        {
            return;
        }

        SfoStage stage = Sfo(_zoa, personOnTower: false);
        stage.GroundIsBusy = true;
        AircraftState departure = SouthOf28LOnF(stage.Engine);
        departure.TunedPosition = stage.Ground.Identity;
        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, ac => ac.Phases?.CurrentPhase is HoldingShortPhase, 120);
        CommandResult given = stage.Engine.SendCommand(departure.Callsign, taxi);
        Assert.True(given.Success, given.Message);
        stage.GroundIsBusy = false;

        int crossing = 0;
        for (int t = 0; (t < 300) && (stage.TransfersOf(departure).Count == 0); t++)
        {
            AiTestFixture.Tick(stage.Engine, 1);
            if (TailPast28LFt(departure) <= 0)
            {
                Assert.Empty(stage.TransfersOf(departure));
                crossing++;
            }
        }

        Assert.True(crossing > 0);
        Assert.Single(stage.TransfersOf(departure));
    }

    /// <summary>A follower's own route stays undriven, so at the departure bar it still lists the crossing the follower made.</summary>
    [Fact]
    public void FollowerAtItsDepartureBar_IsSentOnce_ThoughItsOwnRouteIsUndriven()
    {
        if (_zoa is null)
        {
            return;
        }

        SfoStage stage = Sfo(_zoa, personOnTower: true);
        stage.GroundIsBusy = true;
        AircraftState lead = SouthOf28LOnF(stage.Engine);
        AircraftState follower = SouthOf28LOnF(stage.Engine, "N2RR", 200);
        follower.TunedPosition = stage.Ground.Identity;
        foreach ((AircraftState aircraft, string command) in new[] { (follower, "FOLLOWG N1RR"), (lead, "CROSS 28L"), (follower, "CROSS 28L") })
        {
            CommandResult given = stage.Engine.SendCommand(aircraft.Callsign, command);
            Assert.True(given.Success, $"{command}: {given.Message}");
        }

        AiTestFixture.TickUntil(stage.Engine, lead.Callsign, TaxiRouteProgressTests.IsAtTheDepartureBar, 300);
        CommandResult takeoff = stage.Engine.SendCommand(lead.Callsign, "CTO");
        Assert.True(takeoff.Success, takeoff.Message);
        AiTestFixture.TickUntil(stage.Engine, follower.Callsign, TaxiRouteProgressTests.IsAtTheDepartureBar, 300);
        Assert.Equal(0, follower.Ground.AssignedTaxiRoute!.CurrentSegmentIndex);
        stage.GroundIsBusy = false;

        AiTestFixture.Tick(stage.Engine, 60);

        Assert.Single(stage.TransfersOf(follower));
        Assert.True(TaxiRouteProgressTests.IsAtTheDepartureBar(follower), follower.Phases?.CurrentPhase?.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PilotSentBackToGround_IsSentAgain_Once_AfterTheThinkTime(bool restored)
    {
        if (_zoa is null)
        {
            return;
        }

        SfoStage stage = Sfo(_zoa, personOnTower: false);
        AircraftState departure = SouthOf28LOnF(stage.Engine);
        departure.TunedPosition = stage.Ground.Identity;
        Assert.True(stage.Engine.SendCommand(departure.Callsign, "CROSS 28L").Success);
        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, TaxiRouteProgressTests.IsAtTheDepartureBar, 600);
        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, ac => ac.TunedPosition?.IsSamePositionByCallsign(stage.Tower.Identity) == true, 60);
        Assert.Single(stage.TransfersOf(departure));
        AiTestFixture.Tick(stage.Engine, 10);

        CommandResult back = stage.Engine.SendCommand(departure.Callsign, "CT SFO_GND");
        Assert.True(back.Success, back.Message);
        double backAt = stage.Engine.Scenario!.ElapsedSeconds;
        if (restored)
        {
            stage.Engine.RestoreFromSnapshot(stage.Engine.CaptureSnapshot());
            stage.Engine.ControllerAi!.Reset();
            departure = stage.Engine.FindAircraft(departure.Callsign)!;
        }

        int before = stage.TransfersOf(departure).Count;
        Assert.True(departure.TunedPosition?.IsSamePositionByCallsign(stage.Ground.Identity));
        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, ac => stage.TransfersOf(ac).Count > before, 60);
        double think = AiPacing.ThinkTimeSeconds(departure.Callsign, RuleName);
        Assert.True(stage.Engine.Scenario!.ElapsedSeconds - backAt >= think);

        AiTestFixture.Tick(stage.Engine, 60);
        Assert.Equal(before + 1, stage.TransfersOf(departure).Count);
        Assert.True(departure.TunedPosition?.IsSamePositionByCallsign(stage.Tower.Identity));
    }

    /// <summary>
    /// Tuned to nothing, a pilot Ground had no time for before it stood at its bar is still Ground's to send to a person. One that calls
    /// the student ready on arrival there is on the tower's frequency by its own call, and is sent nowhere.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PilotTunedToNothing_AtTheBarOfAPersonsTower_IsSentOnce_UnlessItCalledTheStudent(bool isStudent)
    {
        if (_zoa is null)
        {
            return;
        }

        SfoStage stage = Sfo(_zoa, personOnTower: true);
        if (!isStudent)
        {
            stage.Engine.Scenario!.SoloTrainingMode = false;
            stage.Engine.Scenario.StudentPosition = null;
            TowerWorkedStaffing.Install(stage.Engine, personWorksTower: true);
        }

        stage.GroundIsBusy = true;
        AircraftState departure = SouthOf28LOnF(stage.Engine);
        Assert.True(stage.Engine.SendCommand(departure.Callsign, "CROSS 28L").Success);
        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, TaxiRouteProgressTests.IsAtTheDepartureBar, 600);
        Assert.Null(departure.TunedPosition);
        stage.GroundIsBusy = false;

        // Each call records a request of its own; a repeat of one keeps the object.
        var readyCalls = new HashSet<PilotPendingRequest>(ReferenceEqualityComparer.Instance);
        for (int t = 0; t < 120; t++)
        {
            if (departure.PendingPilotRequest is { Kind: PilotPendingRequestKind.Takeoff } call)
            {
                readyCalls.Add(call);
            }

            AiTestFixture.Tick(stage.Engine, 1);
        }

        if (isStudent)
        {
            Assert.Single(readyCalls);
            Assert.True(departure.TunedToStudent);
            Assert.Empty(stage.TransfersOf(departure));
        }
        else
        {
            Assert.Single(stage.TransfersOf(departure));
        }
    }

    [Fact]
    public void PilotWhoCalledTheStudentsTowerReady_IsNotTakenBackByGround()
    {
        if (_zoa is null)
        {
            return;
        }

        SfoStage stage = Sfo(_zoa, personOnTower: true);
        AircraftState departure = AtTheBarWhileGroundIsBusy(stage, ac => ac.TunedPosition = stage.Ground.Identity);
        double atBar = stage.Engine.Scenario!.ElapsedSeconds;
        AiTestFixture.TickUntil(
            stage.Engine,
            departure.Callsign,
            ac => ac.PendingPilotRequest is { Kind: PilotPendingRequestKind.Takeoff },
            2 * (int)HoldingShortPhase.ReadyCallOnGroundWaitSeconds
        );
        double waited = stage.Engine.Scenario.ElapsedSeconds - atBar;
        Assert.InRange(waited, HoldingShortPhase.ReadyCallOnGroundWaitSeconds - 1, HoldingShortPhase.ReadyCallOnGroundWaitSeconds + 1);
        Assert.Null(departure.TunedPosition);
        stage.GroundIsBusy = false;

        AiTestFixture.Tick(stage.Engine, 60);

        Assert.Empty(stage.TransfersOf(departure));
        AssertAtTheBarAndNotGrounds(stage, departure);
    }

    /// <summary>In an instructor room the pilot never calls the tower, so the retune alone says where it is.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void PilotToldToContactTheStudentsTower_IsNotTakenBackByGround(bool solo, bool restored)
    {
        if (_zoa is null)
        {
            return;
        }

        SfoStage stage = Sfo(_zoa, personOnTower: true);
        if (!solo)
        {
            stage.Engine.Scenario!.SoloTrainingMode = false;
            TowerWorkedStaffing.Install(stage.Engine, personWorksTower: true);
        }

        AircraftState departure = AtTheBarWhileGroundIsBusy(stage, ac => ac.TunedPosition = stage.Ground.Identity);
        Assert.Null(departure.PendingPilotRequest);
        CommandResult contact = stage.Engine.SendCommand(departure.Callsign, "CT SFO_TWR");
        Assert.True(contact.Success, contact.Message);
        if (restored)
        {
            stage.Engine.RestoreFromSnapshot(stage.Engine.CaptureSnapshot());
            stage.Engine.ControllerAi!.Reset();
            departure = stage.Engine.FindAircraft(departure.Callsign)!;
        }

        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, ac => ac.TunedPosition is null, 60);
        int before = stage.TransfersOf(departure).Count;
        stage.GroundIsBusy = false;

        AiTestFixture.Tick(stage.Engine, 60);

        Assert.Equal(solo, departure.PendingPilotRequest is { Kind: PilotPendingRequestKind.Takeoff });
        Assert.Equal(before, stage.TransfersOf(departure).Count);
        AssertAtTheBarAndNotGrounds(stage, departure);
    }

    [Fact]
    public void PilotSentBackToTheAiPlayingTheStudentsGround_IsSentAgain_Once_AfterTheThinkTime()
    {
        if (_zoa is null)
        {
            return;
        }

        SfoStage stage = SfoWithAiOnTheStudentsGround(_zoa);
        AircraftState departure = AtTheBarWhileGroundIsBusy(stage, ac => CallGround(_zoa, stage, ac));
        stage.GroundIsBusy = false;
        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, ac => ac.TunedPosition?.IsSamePositionByCallsign(stage.Tower.Identity) == true, 60);
        AiTestFixture.Tick(stage.Engine, 10);

        CommandResult back = stage.Engine.SendCommand(departure.Callsign, "CT SFO_GND");
        Assert.True(back.Success, back.Message);
        Assert.Null(departure.TunedPosition);
        double backAt = stage.Engine.Scenario!.ElapsedSeconds;
        int before = stage.TransfersOf(departure).Count;
        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, ac => stage.TransfersOf(ac).Count > before, 60);
        Assert.True(stage.Engine.Scenario.ElapsedSeconds - backAt >= AiPacing.ThinkTimeSeconds(departure.Callsign, RuleName));

        AiTestFixture.Tick(stage.Engine, 60);
        Assert.Equal(before + 1, stage.TransfersOf(departure).Count);
        Assert.True(departure.TunedPosition?.IsSamePositionByCallsign(stage.Tower.Identity));
    }

    [Fact]
    public void PilotOnTheFrequencyOfTheAiPlayingTheStudentsGround_WaitsAtTheBarForTheTransfer()
    {
        if (_zoa is null)
        {
            return;
        }

        SfoStage stage = SfoWithAiOnTheStudentsGround(_zoa);
        AircraftState departure = AtTheBarWhileGroundIsBusy(stage, ac => CallGround(_zoa, stage, ac));
        Assert.Null(departure.TunedPosition);

        AiTestFixture.Tick(stage.Engine, 20);
        Assert.Null(departure.PendingPilotRequest);

        stage.GroundIsBusy = false;
        AiTestFixture.TickUntil(stage.Engine, departure.Callsign, ac => ac.PendingPilotRequest is { Kind: PilotPendingRequestKind.Takeoff }, 30);
        Assert.Single(stage.TransfersOf(departure));
        Assert.True(departure.TunedPosition?.IsSamePositionByCallsign(stage.Tower.Identity));
    }

    /// <summary>The C172 prepared by <paramref name="onTheTaxi"/>, across 28L and just stopped at 28R's bar with Ground still busy.</summary>
    private static AircraftState AtTheBarWhileGroundIsBusy(SfoStage stage, Action<AircraftState> onTheTaxi)
    {
        stage.GroundIsBusy = true;
        AircraftState departure = SouthOf28LOnF(stage.Engine);
        onTheTaxi(departure);
        CommandResult cross = stage.Engine.SendCommand(departure.Callsign, "CROSS 28L");
        Assert.True(cross.Success, cross.Message);
        return AiTestFixture.TickUntil(stage.Engine, departure.Callsign, TaxiRouteProgressTests.IsAtTheDepartureBar, 600);
    }

    private static void AssertAtTheBarAndNotGrounds(SfoStage stage, AircraftState departure)
    {
        Assert.True(TaxiRouteProgressTests.IsAtTheDepartureBar(departure), departure.Phases?.CurrentPhase?.Name);
        SimScenarioState scenario = stage.Engine.Scenario!;
        JurisdictionInputs inputs = AiTestFixture.Jurisdiction(stage.Engine, new HeadlessAiStaffing([stage.Ground], scenario)) with
        {
            Towers = scenario.TowersForGround,
        };
        Assert.False(inputs.Towers.At("SFO")?.IsPlayedByAi);
        Assert.NotEqual(stage.Ground.PositionId, PositionJurisdiction.Resolve(departure, inputs)?.PositionId);
    }

    /// <summary>An instructor room at SFO whose student position, Ground, the AI plays, and its tower too.</summary>
    private static SfoStage SfoWithAiOnTheStudentsGround(ArtccConfigRoot zoa)
    {
        SfoStage stage = Sfo(zoa, personOnTower: false);
        stage.Engine.Scenario!.StudentPosition = stage.Ground.Identity;
        stage.Engine.Scenario.StudentPositionType = "GND";
        return stage;
    }

    /// <summary>Marks the pilot's first call to Ground as the pilot's own call does.</summary>
    private static void CallGround(ArtccConfigRoot zoa, SfoStage stage, AircraftState aircraft) =>
        PilotContactRoster
            .Build(false, stage.Ground.Identity, "GND", null, [stage.Ground, stage.Tower], zoa)
            .Positions.Single(position => position.SharesTheStudentsCallsign)
            .MarkInitialContact(aircraft);

    /// <summary>SFO with AI Ground, and its tower worked by the AI or by the solo student.</summary>
    private static SfoStage Sfo(ArtccConfigRoot zoa, bool personOnTower)
    {
        AiPositionConfig ground = TestAiPositions.SfoGround(zoa);
        AiPositionConfig tower = TestAiPositions.TowerCab(zoa, "SFO_TWR", ControlRole.Local, "SFO");
        SfoStage? stage = null;
        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak.Replace("\"OAK\"", "\"SFO\"").Replace("SIG1", "B12"),
            zoa,
            7,
            personOnTower ? [ground] : [ground, tower],
            null,
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new BusyGround(p, () => stage!.GroundIsBusy)
        );
        if (personOnTower)
        {
            engine.Scenario!.SoloTrainingMode = true;
            engine.Scenario.StudentPosition = tower.Identity;
            engine.Scenario.StudentPositionType = "TWR";
        }

        stage = new SfoStage(engine, ground, tower);
        return stage;
    }

    private sealed record SfoStage(SimulationEngine Engine, AiPositionConfig Ground, AiPositionConfig Tower)
    {
        public bool GroundIsBusy { get; set; }

        /// <summary>The transfers to the tower the aircraft was given so far.</summary>
        public IReadOnlyList<RecordedCommand> TransfersOf(AircraftState aircraft) =>
            [
                .. Engine
                    .Scenario!.ActionLog.OfType<RecordedCommand>()
                    .Where(said => (said.Callsign == aircraft.Callsign) && (said.Command == "CT SFO_TWR")),
            ];
    }

    /// <summary>How far the aircraft's tail is past 28L's bar on C, the far one from F; negative short of it.</summary>
    private static double TailPast28LFt(AircraftState aircraft)
    {
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO")!;
        GroundNode near = Assert.Single(TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28L", "F"));
        GroundNode far = Assert.Single(TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28L", "C"));
        double noseFt = CrossingRunwayPhase.NosePastMarkingFt(aircraft, far.Position, GeoMath.BearingTo(near.Position, far.Position));
        return noseFt - AircraftLength.ResolveFt(aircraft.AircraftType);
    }

    /// <summary>AI Ground, doing nothing while it is busy.</summary>
    private sealed class BusyGround(AiPositionConfig position, Func<bool> isBusy) : IPositionBrain
    {
        private readonly GroundBrain _ground = new(position);

        public AiPositionConfig Position => _ground.Position;

        public void Tick(AiTickContext context)
        {
            if (!isBusy())
            {
                _ground.Tick(context);
            }
        }

        public void Reset() => _ground.Reset();
    }

    /// <summary>A C172 on F south of 28L, given its taxi across it to 28R.</summary>
    private static AircraftState SouthOf28LOnF(SimulationEngine engine) => SouthOf28LOnF(engine, "N1RR", 80);

    /// <summary>The same under another callsign, on the first node of F that far from 28L's bar.</summary>
    private static AircraftState SouthOf28LOnF(SimulationEngine engine, string callsign, double fromBarFt)
    {
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO")!;
        GroundNode nearBar = Assert.Single(TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28L", "F"));
        GroundNode farBar = Assert.Single(TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28L", "C"));
        static double Ft(GroundNode one, GroundNode other) => GeoMath.DistanceNm(one.Position, other.Position) * GeoMath.FeetPerNm;
        GroundNode start = layout
            .Nodes.Values.Where(node =>
                node.Edges.Any(edge => edge.TaxiwayName == "F") && (Ft(node, nearBar) > fromBarFt) && (Ft(node, farBar) > Ft(nearBar, farBar))
            )
            .MinBy(node => Ft(node, nearBar))!;
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            new SfoGround(engine, layout),
            callsign,
            "C172",
            (start, new TrueHeading(GeoMath.BearingTo(start.Position, nearBar.Position))),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = engine.SendCommand(aircraft.Callsign, "TAXI F C 28R");
        Assert.True(taxi.Success, taxi.Message);
        return aircraft;
    }

    /// <summary>The C172 on SIG1, on Ground's frequency, just given its taxi to runway 28L, which crosses 28R.</summary>
    private static TransferRun TaxiingAcross28R(ArtccConfigRoot zoa)
    {
        AiPositionConfig[] staffed = [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)];
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, staffed);
        CommandResult taxi = engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 28L");
        Assert.True(taxi.Success, taxi.Message);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.TunedPosition = staffed[0].Identity;
        return new TransferRun(engine, aircraft, engine.ResolveGroundLayout(aircraft)!, new RuleProbe(engine, staffed), new HandToLocalRule());
    }

    private static HoldShortPoint TheCrossing(TransferRun run) =>
        Assert.Single(run.Aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints, bar => bar.Reason == HoldShortReason.RunwayCrossing);

    private static double FromBarToDepartureBarFt(TransferRun run, HoldShortPoint crossing)
    {
        FieldRoute route = RouteRows.RouteOf(run.Aircraft, run.Layout)!;
        double EndOf(Func<RouteBar, bool> which) => route.Legs[route.Bars.Single(which).Leg].EndFt;
        return EndOf(bar => bar.Bar.Kind == BarKind.DepartureRunway) - EndOf(bar => bar.Bar.Node == crossing.NodeId);
    }

    private static BarKind KindAt(TransferRun run, int node) =>
        RouteRows.RouteOf(run.Aircraft, run.Layout)!.Bars.Single(bar => bar.Bar.Node == node).Bar.Kind;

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
