using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// A command refused when its reaction delay ends has answered nothing: the pilot request its acceptance closed is open again and
/// follows up from the refusal, unless something else has answered or replaced it since.
/// </summary>
public class RefusedCommandReopensRequestTests
{
    private static readonly PilotSpeechText Line = new("request.", "request.");

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public RefusedCommandReopensRequestTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void TaxiRefusedWhenItsReactionDelayEnds_LeavesTheRequestOpen()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 8);
        string stand = pair.AskForTaxi(pair.First);
        Send(pair, "TAXIAUTO @ZZ99");
        Assert.False(pair.First.PendingPilotRequest!.IsOpen);
        Assert.Contains(stand, pair.TakenForTheSecond());
        double issuedAt = pair.Engine.Scenario!.ElapsedSeconds;
        AiTestFixture.Tick(pair.Engine, 10);

        Assert.Empty(pair.First.DeferredDispatches);
        Assert.Null(pair.First.ActiveOrStoredTaxiRoute);
        PilotPendingRequest request = pair.First.PendingPilotRequest!;
        Assert.True(request is { IsOpen: true, TaxiIn: true }, $"request {request.ResponseState}");
        Assert.Equal(stand, request.ParkingName);
        Assert.InRange(request.NextFollowUpDueSeconds - PilotRequestTracker.NormalFollowUpDelaySeconds, issuedAt + 7, issuedAt + 9);
        Assert.NotEqual(stand, pair.AskForTaxi(pair.Second));
    }

    [Fact]
    public void TaxiApplied_KeepsTheRequestClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 8);
        string stand = pair.AskForTaxi(pair.First);
        Send(pair, $"TAXIAUTO @{stand}");
        AiTestFixture.Tick(pair.Engine, 10);

        Assert.Equal(stand, pair.First.ActiveOrStoredTaxiRoute?.DestinationParking);
        Assert.False(pair.First.PendingPilotRequest!.IsOpen);
    }

    /// <summary>The second taxi has answered the request meanwhile, so the first one's refusal does not reopen it.</summary>
    [Fact]
    public void RefusedAfterAnotherTaxiAnsweredTheRequest_StaysClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 8);
        string stand = pair.AskForTaxi(pair.First);
        Send(pair, "TAXIAUTO @ZZ99");
        AiTestFixture.Tick(pair.Engine, 3);
        Send(pair, $"TAXIAUTO @{stand}");
        for (int second = 0; second < 12; second++)
        {
            AiTestFixture.Tick(pair.Engine, 1);
            Assert.False(pair.First.PendingPilotRequest!.IsOpen, $"open {second} s on");
        }

        Assert.Equal(stand, pair.First.ActiveOrStoredTaxiRoute?.DestinationParking);
    }

    /// <summary>With both refused, the later one, which the request then waited on, reopens it.</summary>
    [Fact]
    public void BothTaxisRefused_TheLaterOneReopensTheRequest()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 8);
        pair.AskForTaxi(pair.First);
        Send(pair, "TAXIAUTO @ZZ99");
        AiTestFixture.Tick(pair.Engine, 3);
        Send(pair, "TAXIAUTO @ZZ98");
        AiTestFixture.Tick(pair.Engine, 6);
        Assert.Single(pair.First.DeferredDispatches);
        Assert.False(pair.First.PendingPilotRequest!.IsOpen);

        AiTestFixture.Tick(pair.Engine, 4);
        Assert.Empty(pair.First.DeferredDispatches);
        Assert.True(pair.First.PendingPilotRequest!.IsOpen);
    }

    /// <summary>A command that answers nothing leaves the taxi the request's answer, so its refusal still reopens it.</summary>
    [Fact]
    public void ACommandThatAnswersNothingMeanwhile_DoesNotKeepTheRequestClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 8);
        pair.AskForTaxi(pair.First);
        Send(pair, "TAXIAUTO @ZZ99");
        Send(pair, "SQ 1234");
        AiTestFixture.Tick(pair.Engine, 10);

        Assert.True(pair.First.PendingPilotRequest!.IsOpen);
    }

    [Fact]
    public void ARequestMadeDuringTheDelay_IsLeftAlone()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 8);
        pair.AskForTaxi(pair.First);
        Send(pair, "TAXIAUTO @ZZ99");
        AiTestFixture.Tick(pair.Engine, 2);
        PilotPendingRequest replacement = Record(pair.Engine, pair.First, PilotPendingRequestKind.Taxi);
        double due = replacement.NextFollowUpDueSeconds;
        replacement.ResponseState = PilotPendingRequestResponseState.Satisfied;
        AiTestFixture.Tick(pair.Engine, 10);

        Assert.Same(replacement, pair.First.PendingPilotRequest);
        Assert.Equal(PilotPendingRequestResponseState.Satisfied, replacement.ResponseState);
        Assert.Equal(due, replacement.NextFollowUpDueSeconds);
    }

    /// <summary>
    /// Every kind of request a command answers. Descent and further-clearance requests may close again as moot in the second they
    /// reopen, so the follow-up clock, which only a reopening moves, is what shows it. No command answers a release request.
    /// </summary>
    [Theory]
    [InlineData(PilotPendingRequestKind.Taxi, true, "TAXIAUTO @ZZ99", true)]
    [InlineData(PilotPendingRequestKind.Pushback, true, "TAXIAUTO @ZZ99", true)]
    [InlineData(PilotPendingRequestKind.Takeoff, true, "LUAW", true)]
    [InlineData(PilotPendingRequestKind.Clearance, true, "SQ 1234, TAXIAUTO @ZZ99", true)]
    [InlineData(PilotPendingRequestKind.Landing, false, "GA, CAPP I99", true)]
    [InlineData(PilotPendingRequestKind.Approach, false, "CAPP I99", true)]
    [InlineData(PilotPendingRequestKind.AirspaceEntry, false, "CAPP I99", true)]
    [InlineData(PilotPendingRequestKind.Descent, false, "CAPP I99", true)]
    [InlineData(PilotPendingRequestKind.FurtherClearance, false, "FCA, CAPP I99", true)]
    [InlineData(PilotPendingRequestKind.InitialContact, false, "CAPP I99", false)]
    public void RefusedCommand_ReopensEveryKindItAnswered(PilotPendingRequestKind kind, bool onGround, string command, bool reopens)
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        AircraftState aircraft = onGround ? pair.First : Airborne(pair.Engine);
        PilotPendingRequest request = Record(pair.Engine, aircraft, kind);
        double dueBefore = request.NextFollowUpDueSeconds;
        IssueDelayed(pair.Engine, aircraft, command, seconds: 3);
        Assert.False(request.IsOpen, $"{command} answered no {kind} request");

        AiTestFixture.Tick(pair.Engine, 5);

        Assert.Empty(aircraft.DeferredDispatches);
        Assert.Same(request, aircraft.PendingPilotRequest);
        if (!reopens)
        {
            Assert.False(request.IsOpen);
            Assert.Equal(dueBefore, request.NextFollowUpDueSeconds);
            return;
        }

        Assert.InRange(request.NextFollowUpDueSeconds, dueBefore + 2, dueBefore + 4);
        if (kind is not (PilotPendingRequestKind.Descent or PilotPendingRequestKind.FurtherClearance))
        {
            Assert.True(request.IsOpen, $"request {request.ResponseState}");
        }

        Assert.Null(aircraft.Ground.ClearanceObtainedAtSeconds);
    }

    /// <summary>A squawk that applied ahead of the refused taxi has given the departure its clearance.</summary>
    [Fact]
    public void AnAnswerThatAppliedAheadOfTheRefusal_KeepsTheRequestClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        PilotPendingRequest request = Record(pair.Engine, pair.First, PilotPendingRequestKind.Clearance);
        IssueDelayed(pair.Engine, pair.First, "SQ 1234; TAXIAUTO @ZZ99", seconds: 3);
        AiTestFixture.Tick(pair.Engine, 5);

        Assert.Empty(pair.First.DeferredDispatches);
        Assert.False(request.IsOpen);
        Assert.NotNull(pair.First.Ground.ClearanceObtainedAtSeconds);
    }

    /// <summary>The refused EAPP told the pilot nothing, so the approach request it had answered is not moot and is asked again.</summary>
    [Fact]
    public void RefusedExpectedApproach_IsNoAdviceEither()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        AircraftState aircraft = Airborne(pair.Engine);
        PilotPendingRequest request = Record(pair.Engine, aircraft, PilotPendingRequestKind.Approach);
        IssueDelayed(pair.Engine, aircraft, "EAPP I99", seconds: 3);
        Assert.NotNull(aircraft.ExpectedApproachAdvisedAtSeconds);
        AiTestFixture.Tick(pair.Engine, 5);

        Assert.True(request.IsOpen, $"request {request.ResponseState}");
        Assert.Null(aircraft.ExpectedApproachAdvisedAtSeconds);
    }

    /// <summary>A request on standby goes back to standby, its longer wait running from the refusal.</summary>
    [Fact]
    public void ARequestOnStandby_GoesBackToStandby()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        PilotPendingRequest request = Record(pair.Engine, pair.First, PilotPendingRequestKind.Taxi);
        Assert.True(pair.Engine.SendCommand(pair.First.Callsign, "STBY").Success);
        double due = request.NextFollowUpDueSeconds;
        IssueDelayed(pair.Engine, pair.First, "TAXIAUTO @ZZ99", seconds: 3);
        AiTestFixture.Tick(pair.Engine, 5);

        Assert.Equal(PilotPendingRequestResponseState.Standby, request.ResponseState);
        Assert.InRange(request.NextFollowUpDueSeconds, due + 2, due + 4);
    }

    /// <summary>A WAIT the controller gave is no reaction delay: the request it answered when issued stays closed.</summary>
    [Fact]
    public void RefusedAfterAControllersWait_StaysClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 8);
        pair.AskForTaxi(pair.First);
        Send(pair, "WAIT 5 TAXIAUTO @ZZ99");
        AiTestFixture.Tick(pair.Engine, 10);

        Assert.Empty(pair.First.DeferredDispatches);
        Assert.False(pair.First.PendingPilotRequest!.IsOpen);
    }

    /// <summary>A preset that answers the request during the delay is an answer too: the refusal reopens nothing.</summary>
    [Fact]
    public void RefusedAfterAPresetAnsweredTheRequest_StaysClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        PilotPendingRequest request = Record(pair.Engine, pair.First, PilotPendingRequestKind.Taxi);
        IssueDelayed(pair.Engine, pair.First, "TAXIAUTO @ZZ99", seconds: 3);
        PilotRequestTracker.ApplyScriptedResponse(pair.First, Parse("TAXI E A", pair.First), pair.Engine.Scenario!.ElapsedSeconds);
        AiTestFixture.Tick(pair.Engine, 5);

        Assert.Empty(pair.First.DeferredDispatches);
        Assert.False(request.IsOpen);
    }

    /// <summary>A clearance sent by data link during the delay stands whatever becomes of the typed squawk.</summary>
    [Fact]
    public void RefusedAfterADataLinkClearance_StaysClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        PilotPendingRequest request = Record(pair.Engine, pair.First, PilotPendingRequestKind.Clearance);
        IssueDelayed(pair.Engine, pair.First, "SQ 1234, TAXIAUTO @ZZ99", seconds: 3);
        Assert.False(PilotRequestTracker.SatisfyOpenRequest(pair.First, PilotPendingRequestKind.Clearance, pair.Engine.Scenario!.ElapsedSeconds));
        AiTestFixture.Tick(pair.Engine, 5);

        Assert.False(request.IsOpen);
        Assert.NotNull(pair.First.Ground.ClearanceObtainedAtSeconds);
    }

    /// <summary>The Class B clearance an instruction stood as outlives its refusal, so the pilot does not ask for it again.</summary>
    [Fact]
    public void RefusedAfterTheClassBWasCleared_StaysClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        AircraftState aircraft = Airborne(pair.Engine);
        PilotPendingRequest request = PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.AirspaceEntry,
            pair.Engine.Scenario!.ElapsedSeconds,
            Line,
            PilotRequestContext.Airspace(AirspaceClass.Bravo, "SFO", aircraft.Position)
        );
        aircraft.GrantBravoClearance("SFO");
        IssueDelayed(pair.Engine, aircraft, "CAPP I99", seconds: 3);
        AiTestFixture.Tick(pair.Engine, 5);

        Assert.Empty(aircraft.DeferredDispatches);
        Assert.False(request.IsOpen);
    }

    /// <summary>A snapshot taken during the delay restores what the refusal reopens; one with nothing to reopen carries no field.</summary>
    [Fact]
    public void Snapshot_DuringTheDelay_KeepsWhatTheRefusalReopens()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        Record(pair.Engine, pair.First, PilotPendingRequestKind.Taxi);
        IssueDelayed(pair.Engine, pair.First, "TAXIAUTO @ZZ99", seconds: 3);
        IssueDelayed(pair.Engine, pair.First, "SQ 1234", seconds: 3);
        string[] json = [.. pair.First.DeferredDispatches.Select(d => JsonSerializer.Serialize(d.ToSnapshot()))];
        Assert.Contains("ClosedRequest", json[0], StringComparison.Ordinal);
        Assert.DoesNotContain("ClosedRequest", json[1], StringComparison.Ordinal);

        ClosedPilotRequest closed = Assert.IsType<ClosedPilotRequest>(pair.First.DeferredDispatches[0].ClosedRequest);
        pair.First.DeferredDispatches.Clear();
        pair.First.DeferredDispatches.AddRange(json.Select(Restore));
        Assert.Equal(closed, pair.First.DeferredDispatches[0].ClosedRequest);
        pair.First.PendingPilotRequest = PilotPendingRequest.FromSnapshot(pair.First.PendingPilotRequest!.ToSnapshot());
        AiTestFixture.Tick(pair.Engine, 5);

        Assert.True(pair.First.PendingPilotRequest.IsOpen);
    }

    /// <summary>The applied EAPP is the answer, whether the refused CAPP fires later or in the same pass.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(0)]
    public void ExpectedApproachApplied_ThenTheApproachClearanceRefused_StaysClosed(int secondsApart)
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        AircraftState aircraft = AirborneForSfo(pair.Engine);
        PilotPendingRequest request = Record(pair.Engine, aircraft, PilotPendingRequestKind.Approach);
        IssueDelayed(pair.Engine, aircraft, "EAPP I28R", seconds: 8);
        AiTestFixture.Tick(pair.Engine, secondsApart);
        IssueDelayed(pair.Engine, aircraft, "CAPP I99", seconds: 8);
        AiTestFixture.Tick(pair.Engine, 12);

        Assert.Empty(aircraft.DeferredDispatches);
        Assert.False(request.IsOpen, $"request {request.ResponseState}");
        Assert.NotNull(aircraft.ExpectedApproachAdvisedAtSeconds);
    }

    [Fact]
    public void SquawkApplied_ThenASecondSquawkRefused_StaysClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        PilotPendingRequest request = Record(pair.Engine, pair.First, PilotPendingRequestKind.Clearance);
        IssueDelayed(pair.Engine, pair.First, "SQ 1234", seconds: 8);
        AiTestFixture.Tick(pair.Engine, 3);
        IssueDelayed(pair.Engine, pair.First, "SQ 4321, TAXIAUTO @ZZ99", seconds: 8);
        AiTestFixture.Tick(pair.Engine, 12);

        Assert.Empty(pair.First.DeferredDispatches);
        Assert.False(request.IsOpen, $"request {request.ResponseState}");
        Assert.NotNull(pair.First.Ground.ClearanceObtainedAtSeconds);
    }

    [Fact]
    public void LineUpApplied_ThenTheTakeoffClearanceRefused_StaysClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        AircraftState aircraft = HoldingShortOfItsRunway(pair);
        PilotPendingRequest request = Record(pair.Engine, aircraft, PilotPendingRequestKind.Takeoff);
        IssueDelayed(pair.Engine, aircraft, "LUAW", seconds: 8);
        AiTestFixture.Tick(pair.Engine, 3);
        IssueDelayed(pair.Engine, aircraft, "CTO, CAPP I99", seconds: 8);
        AiTestFixture.Tick(pair.Engine, 6);
        Assert.IsNotType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        AiTestFixture.Tick(pair.Engine, 6);

        Assert.Empty(aircraft.DeferredDispatches);
        Assert.False(request.IsOpen, $"request {request.ResponseState}");
    }

    /// <summary>A WAIT given before the request was made answers it when it applies.</summary>
    [Fact]
    public void AWaitAppliedDuringALaterDelay_KeepsTheRequestClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        AircraftState aircraft = pair.First;
        Assert.True(pair.Engine.SendCommand(aircraft.Callsign, "WAIT 3 SQ 1234").Success);
        PilotPendingRequest request = Record(pair.Engine, aircraft, PilotPendingRequestKind.Clearance);
        IssueDelayed(pair.Engine, aircraft, "SQ 4321, TAXIAUTO @ZZ99", seconds: 8);
        Assert.Equal(2, aircraft.DeferredDispatches.Count);
        AiTestFixture.Tick(pair.Engine, 10);

        Assert.Empty(aircraft.DeferredDispatches);
        Assert.False(request.IsOpen, $"request {request.ResponseState}");
        Assert.NotNull(aircraft.Ground.ClearanceObtainedAtSeconds);
    }

    [Fact]
    public void LandingRequest_WithAGoAroundBeforeTheClearanceFires_DoesNotReopen()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        AircraftState aircraft = Airborne(pair.Engine);
        PilotPendingRequest request = Record(pair.Engine, aircraft, PilotPendingRequestKind.Landing);
        IssueDelayed(pair.Engine, aircraft, "CLAND, CAPP I99", seconds: 3);
        // Low enough that the go-around is still being flown when the command fires.
        aircraft.Altitude = 600;
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new GoAroundPhase());
        double due = request.NextFollowUpDueSeconds;
        AiTestFixture.Tick(pair.Engine, 5);

        Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);
        Assert.Empty(aircraft.DeferredDispatches);
        Assert.False(request.IsOpen, $"request {request.ResponseState}");
        Assert.Equal(due, request.NextFollowUpDueSeconds);
    }

    [Fact]
    public void ApproachRequestWithItsReasksUsed_IsCalledOnceMoreThenIsSilent()
    {
        if (_zoa is null)
        {
            return;
        }

        var pair = SfoTwoArrivals.Load(_zoa, reactionDelay: 0);
        AircraftState aircraft = Airborne(pair.Engine);
        PilotPendingRequest request = Record(pair.Engine, aircraft, PilotPendingRequestKind.Approach);
        request.FollowUpsVoiced = PilotRequestTracker.MaxFollowUps;
        IssueDelayed(pair.Engine, aircraft, "CAPP I99", seconds: 3);
        AiTestFixture.Tick(pair.Engine, 5);
        Assert.True(request.IsOpen, $"request {request.ResponseState}");

        double recordedAt = request.LastRequestedAtSeconds;
        AiTestFixture.Tick(pair.Engine, (int)PilotRequestTracker.NormalFollowUpDelaySeconds + 5);
        double calledAt = request.LastRequestedAtSeconds;
        Assert.True(calledAt > recordedAt, $"not called again: voiced {request.FollowUpsVoiced}, {request.ResponseState}");
        Assert.True(request.IsCapped, $"voiced {request.FollowUpsVoiced}, {request.ResponseState}");

        AiTestFixture.Tick(pair.Engine, (int)PilotRequestTracker.NormalFollowUpDelaySeconds + 5);
        Assert.Equal(calledAt, request.LastRequestedAtSeconds);
    }

    /// <summary><see cref="SfoTwoArrivals.First"/> as a departure held short of the runway whose bar it stands at.</summary>
    private static AircraftState HoldingShortOfItsRunway(SfoTwoArrivals pair)
    {
        AircraftState aircraft = pair.First;
        GroundNode bar = pair
            .Ground.Layout.Nodes.Values.Where(n => n.RunwayId is not null)
            .MinBy(n => GeoMath.DistanceNm(n.Position, aircraft.Position))!;
        var hold = new HoldShortPoint
        {
            NodeId = bar.Id,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = bar.RunwayId!.Value.ToString(),
        };
        aircraft.FlightPlan.Departure = "KSFO";
        aircraft.FlightPlan.Destination = "KLAX";
        aircraft.Phases = new PhaseList { AssignedRunway = SfoGroundHarness.Runway(bar.RunwayId.Value.End1) };
        aircraft.Phases.Add(new HoldingShortPhase(hold, HoldShortArrival.HeldShort));
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, pair.Ground.Layout));
        return aircraft;
    }

    private static AircraftState AirborneForSfo(SimulationEngine engine)
    {
        AircraftState aircraft = Airborne(engine);
        aircraft.FlightPlan.Destination = "KSFO";
        return aircraft;
    }

    private static DeferredDispatch Restore(string json) =>
        Assert.IsType<DeferredDispatch>(
            DeferredDispatch.FromSnapshot(JsonSerializer.Deserialize<DeferredDispatchDto>(json)!, null, FixResolutionContext.ForKeptText(null))
        );

    private static CompoundCommand Parse(string command, AircraftState aircraft)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command, aircraft.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return parsed.Value!;
    }

    private static void Send(SfoTwoArrivals pair, string command)
    {
        CommandResult result = pair.Engine.SendCommand(pair.First.Callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private static PilotPendingRequest Record(SimulationEngine engine, AircraftState aircraft, PilotPendingRequestKind kind) =>
        PilotRequestTracker.RecordRequest(aircraft, kind, engine.Scenario!.ElapsedSeconds, Line, PilotRequestContext.None);

    /// <summary>
    /// Issues <paramref name="command"/> as an accepted one inside its reaction delay, past the issue-time dry run that would refuse
    /// it at once: what is left is a command whose circumstances changed during the delay.
    /// </summary>
    private static void IssueDelayed(SimulationEngine engine, AircraftState aircraft, string command, double seconds)
    {
        CompoundCommand compound = Parse(command, aircraft);
        var capture = PreDispatchCapture.BeforeDispatch(aircraft, issuedByStudent: null);
        SimulationEngine.DeferForReaction(aircraft, compound, seconds, DispatchOrigin.Human, facilityHint: null);
        engine.ApplyPostDispatch(aircraft, compound, new CommandResult(true, null), DispatchOrigin.Human, capture);
    }

    private static AircraftState Airborne(SimulationEngine engine)
    {
        AircraftState aircraft = AiTestFixture.Airborne("SWA77", 37.9, -122.1, 9000);
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }
}
