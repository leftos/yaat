using System.Text.Json;
using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.ControllerAi;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>The simulated tower sends a pilot who gave up his takeoff off the runway, and he comes back to its beginning.</summary>
[Collection("NavDbMutator")]
public class SimulatedTowerTaxiBackTests
{
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";
    private const string Third = "SWA400";
    private const string Order = "[Sim tower] Taxi off at";
    private const string TaxiBackCall = "San Francisco Ground, clear of runway 28R at N, request taxi back to runway 28R.";
    private const string Clearance = "CTO 290 050";
    private const double AtTheBeginningFt = 150;
    private const int ReadySeconds = 30;

    public SimulatedTowerTaxiBackTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData(false, "[Sim tower] Cleared for takeoff, runway 30")]
    [InlineData(true, "[HFR] Released")]
    public void WithNobodyOnGround_HeTaxisOffAndBack_AndIsClearedAgainAsBefore(bool wasReleased, string clearedNote)
    {
        if (Stopped("OAK", "30", 1000) is not { } room)
        {
            return;
        }

        LeaveGroundToNobody(room);
        AircraftState pilot = room.Aircraft(Pilot);
        RejectedTakeoffRecord record = Assert.IsType<RejectedTakeoffRecord>(pilot.Ground.RejectedTakeoff);
        pilot.Ground.ReleasedAtSeconds = wasReleased ? 1 : 0;

        AssertOrderedOffWhenReady(room, "at W4, back to runway 30");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is not RunwayExitPhase, 300), "never left the runway");
        Assert.IsType<TaxiingPhase>(pilot.Phases?.CurrentPhase);
        Assert.True(pilot.GroundSpeed > 1, $"stopped at the exit: {pilot.GroundSpeed:F1} kt");

        AssertComesBackToTheBeginning(room, pilot, "30");
        Assert.Equal(record, pilot.Ground.RejectedTakeoff);
        Assert.Equal(0, room.TimesSaid(Pilot, "clear of runway"));
        Assert.Empty(room.Cleared);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 60), $"never cleared again: {room.Heard(Pilot)}");
        Assert.Null(pilot.Ground.RejectedTakeoff);
        Assert.Equal(1, room.TimesSaid(Pilot, clearedNote));
        AssertClearedAsBefore(pilot, record);
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 200), $"never took off: {pilot.Phases?.CurrentPhase?.Name}");
        Assert.Single(room.Cleared);
    }

    [Theory]
    [InlineData("CT SFO_TWR")]
    [InlineData("FCA")]
    public void WithTheStudentOnGround_HeCallsForTaxiBack_AndIsClearedOnceSentToTheTowerAgain(string transfer)
    {
        if (StoppedAfter(transfer, "SFO", "28R", 1000) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        Assert.NotNull(pilot.Ground.LeftStudentFrequencyAtSeconds);

        AssertOrderedOffWhenReady(room, "at N, contact ground");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingAfterExitPhase, 300), "never held clear");
        Assert.True(room.TickUntil(() => pilot.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi }, 10), "never called");

        PilotPendingRequest request = pilot.PendingPilotRequest!;
        Assert.Equal(TaxiBackCall, request.LastPilotLine);
        Assert.Contains("clear of runway two eight right at november, request taxi back to runway two eight right.", request.LastPilotLineTts);
        Assert.Null(request.ParkingName);
        Assert.False(request.TaxiIn);
        Assert.True(pilot.TunedToStudent);
        Assert.Null(pilot.Ground.RejectedTakeoff);
        Assert.Null(pilot.Ground.LeftStudentFrequencyAtSeconds);
        room.TickUntil(() => false, 60);
        Assert.True(room.TimesSaid(Pilot, "request taxi back") == 1, $"heard: {room.Heard(Pilot)}");

        room.Send(Pilot, "TAXI C 28R");
        AssertComesBackToTheBeginning(room, pilot, "28R");
        room.TickUntil(() => false, 60);
        Assert.Empty(room.Cleared);

        room.Send(Pilot, transfer);
        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 60), $"never cleared again: {room.Heard(Pilot)}");
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 200), $"never took off: {pilot.Phases?.CurrentPhase?.Name}");
    }

    [Theory]
    [InlineData(false, "[Sim tower] Cleared for takeoff")]
    [InlineData(true, "[HFR] Released")]
    public void WithAnAiGround_ItsAnswerSendsHimToARunway_AndTheTowerClearsHimThere(bool wasReleased, string clearedNote)
    {
        if (Stopped("SFO", "28R", 1000) is not { } room)
        {
            return;
        }

        StaffGroundByAi(room);
        AircraftState pilot = room.Aircraft(Pilot);
        pilot.Ground.ReleasedAtSeconds = wasReleased ? 1 : 0;

        AssertOrderedOffWhenReady(room, "at N, contact ground");
        Assert.True(room.TickUntil(() => pilot.PendingPilotRequest is { Kind: PilotPendingRequestKind.Taxi }, 300), "never called");
        Assert.Equal(TaxiBackCall, pilot.PendingPilotRequest!.LastPilotLine);
        Assert.Equal("SFO_GND", pilot.TunedPosition?.Callsign);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is TaxiingPhase, 120), $"never sent on: {room.Heard(Pilot)}");

        TaxiRoute route = Assert.IsType<TaxiRoute>(pilot.Ground.AssignedTaxiRoute);
        Assert.Null(route.DestinationParking);
        Assert.Contains(route.HoldShortPoints, bar => bar.Reason == HoldShortReason.DestinationRunway);
        Assert.StartsWith("TAXI ", TaxiGivenTo(room, Pilot), StringComparison.Ordinal);
        Assert.DoesNotContain('@', TaxiGivenTo(room, Pilot));

        AircraftState arrival = room.LineUpAt(Other, "28R", 1000);
        arrival.Phases = new PhaseList
        {
            AssignedRunway = room.RunwayHere("28R"),
            RequestedExit = new ExitPreference { Side = ExitSide.Right, Taxiway = "N" },
        };
        arrival.Phases.Add(new RunwayExitPhase());
        arrival.Phases.Start(CommandDispatcher.BuildMinimalContext(arrival, ActiveRunways.Empty, room.Layout));

        Assert.True(room.TickUntil(() => arrival.Phases?.CurrentPhase is TaxiingPhase, 400), $"the arrival was never sent on: {room.Heard(Other)}");
        Assert.Equal(1, room.TimesSaid(Other, "clear of runway 28R at N, taxi to"));
        Assert.NotNull(arrival.Ground.AssignedTaxiRoute?.DestinationParking);

        Assert.True(
            room.TickUntil(() => room.TimesSaid(Pilot, clearedNote) > 0, 900),
            $"never cleared again: {pilot.Phases?.CurrentPhase?.Name}; {room.Heard(Pilot)}"
        );
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 200), $"never took off: {pilot.Phases?.CurrentPhase?.Name}");
        Assert.Equal([Pilot], room.Cleared);
    }

    /// <summary>
    /// Sent to the tower either way, he comes to Ground's frequency once off the runway, by the tower's order or by the student's taxi before it,
    /// also with hot brakes, when no order comes; and he is cleared only once sent to the tower again.
    /// </summary>
    [Theory]
    [InlineData("CT SFO_TWR", false, false)]
    [InlineData("FCA", false, false)]
    [InlineData("CT SFO_TWR", true, false)]
    [InlineData("FCA", true, false)]
    [InlineData("CT SFO_TWR", true, true)]
    [InlineData("FCA", true, true)]
    public void OffTheRunway_HeIsOnGround_AndNotClearedUntilSentAgain(string transfer, bool taxiedOffByTheStudent, bool hotBrakes)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        GivesUp(room, "28R", transfer, () => hotBrakes ? pilot.GroundSpeed >= 102 : StopsAtFt(pilot, room.RunwayHere("28R")) >= 1000);
        Assert.Equal(hotBrakes, pilot.Ground.RejectedTakeoff!.PeakGroundSpeedKts >= 100);
        if (taxiedOffByTheStudent)
        {
            room.Send(Pilot, "TAXIAUTO 28R");
        }
        else
        {
            Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, "request taxi back") > 0, 300), $"never called: {room.Heard(Pilot)}");
            room.Send(Pilot, "TAXI C 28R");
        }

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 900), $"at no bar: {pilot.Phases?.CurrentPhase?.Name}");
        Assert.Equal(HoldShortReason.DestinationRunway, ((HoldingShortPhase)pilot.Phases!.CurrentPhase!).HoldShort.Reason);
        Assert.True(pilot.TunedToStudent, "not on the student's frequency");
        room.TickUntil(() => false, 60);
        Assert.Empty(room.Cleared);

        room.Send(Pilot, transfer);
        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 60), $"never cleared again: {room.Heard(Pilot)}");
    }

    [Theory]
    [InlineData("CT SFO_TWR")]
    [InlineData("FCA")]
    public void AfterAPullUpToTheParallelRunway_TheStudentCrossesHim_AndHeCallsOnceAcross(string transfer)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.AutoPullUpToParallel = true;
        room.Send(Pilot, transfer);
        AircraftState pilot = StandsAfterAReject(room, Pilot, "1L", 4500);
        Assert.True(pilot.IsTunedAwayFrom(room.Engine.Scenario.StudentPosition));
        room.HoldShortAt(Other, "1L", BarAt(room, "1L", "C", ExitSide.Left));

        AssertOrderedOffWhenReady(room, "at C, contact ground");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 300), $"holds nowhere: {pilot.Phases?.CurrentPhase?.Name}");
        HoldShortPoint bar = ((HoldingShortPhase)pilot.Phases!.CurrentPhase!).HoldShort;
        Assert.True(RunwayIdentifier.Parse(bar.TargetName!).Contains("1R"), $"holds short of {bar.TargetName}");
        Assert.True(pilot.TunedToStudent, "not on the student's frequency");

        CommandResult crossing = room.Engine.IssueAsStudent(Pilot, "CROSS 1R");
        Assert.True(crossing.Success, crossing.Message);
        Assert.True(room.TickUntil(() => pilot.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi }, 200), "never called");
        Assert.Equal("San Francisco Ground, clear of runway 1L at C, request taxi back to runway 1L.", pilot.PendingPilotRequest!.LastPilotLine);
        Assert.False(RunwayOccupancy.IsOnPavement(pilot, room.RunwayHere("1R")));
        Assert.Null(pilot.Ground.LeftStudentFrequencyAtSeconds);
    }

    [Fact]
    public void OneStoppedAtANearerExitWithItsTailOverTheRunway_IsWaitedFor()
    {
        if (Load("OAK", null) is not { } room)
        {
            return;
        }

        RunwayInfo runway = room.RunwayHere("30");
        AircraftState other = room.LineUpAt(Other, "30", GateTraffic.AlongFt(BarAt(room, "30", "W3", ExitSide.Right).Position, runway));
        var offTheRunway = new TrueHeading(runway.TrueHeading.Degrees + 90);
        other.Position = GeoMath.ProjectPoint(other.Position, offTheRunway, 110 / GeoMath.FeetPerNm);
        other.TrueHeading = offTheRunway;
        other.TrueTrack = offTheRunway;
        StartPhase(room, other, "30", new HoldingAfterExitPhase("30", "W3", BarAt(room, "30", "W3", ExitSide.Right).Id, null));
        Assert.False(RunwayOccupancy.IsOnPavement(other, runway));
        StandsAfterAReject(room, Pilot, "30", 1000);

        room.TickUntil(() => false, 90);
        Assert.Equal(0, room.TimesSaid(Pilot, Order));

        room.HoldShortAt(Other, "28R", room.Bar("28R", 0));
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 5), $"no order: {room.Heard(Pilot)}");
    }

    /// <summary>
    /// Waited for from its clearance on, wherever it is then: at the bar, still in the reaction delay there, or taxiing up to the bar.
    /// </summary>
    [Theory]
    [InlineData(true, 0, 1)]
    [InlineData(true, 20, 5)]
    [InlineData(false, 0, 1)]
    public void ACrosserClearedAtANearerTaxiway_IsWaitedFor(bool heldFirst, int runDelaySeconds, int readyInSeconds)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        RunwayInfo runway = room.RunwayHere("28R");
        AircraftState crosser = CrosserBefore28R(room, heldFirst ? 5 : 8);
        if (heldFirst)
        {
            Assert.True(room.TickUntil(() => crosser.Phases?.CurrentPhase is HoldingShortPhase, 60), "the crosser never held");
        }

        Assert.True(NorthFt() < 0, "the crosser does not come from the south");
        Assert.True(heldFirst || (ToBarOf28RFt(room, crosser) is > 100 and < 500), $"{ToBarOf28RFt(room, crosser):F0} ft before the bar");
        SetRunDelay(room, runDelaySeconds);
        ReadyIn(room, readyInSeconds);
        double clearedAt = room.Now;
        room.Send(Other, "CROSS 28R");

        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 180), $"no order; the crosser: {crosser.Phases?.CurrentPhase?.Name}");
        string when = $"ordered {room.Now - clearedAt:F0} s after CROSS, the crosser {NorthFt():F0} ft north in {crosser.Phases?.CurrentPhase?.Name}";
        Assert.True(NorthFt() > RunwayOccupancy.StrictHalfWidthFt(runway), when);
        bool partOver = RunwayOccupancy.AnyPartOverStrictPavement(
            AircraftBody.Of(crosser.AircraftType),
            AircraftBody.AllParts,
            (crosser.Position, crosser.TrueHeading.Degrees),
            runway
        );
        Assert.False(partOver, when);
        Assert.Equal(1, room.TimesSaid(Pilot, "[Sim tower] Taxi off at D, contact ground"));

        double NorthFt() =>
            GeoMath.SignedCrossTrackDistanceNm(crosser.Position, GateTraffic.PointAlong(runway, 0), runway.TrueHeading) * GeoMath.FeetPerNm;
    }

    [Theory]
    [InlineData("CTO", 0)]
    [InlineData("CTO", 20)]
    [InlineData("LUAW", 0)]
    [InlineData("LUAW", 20)]
    public void ADepartureClearedOntoTheRunwayAtANearerTaxiway_IsWaitedFor(string clearance, int runDelaySeconds)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 5);
        AircraftState departure = room.HoldShortAt(Other, "28R", CrossingBarOf28R(room, room.Aircraft(Other)));
        SetRunDelay(room, runDelaySeconds);
        ReadyIn(room, 5);
        room.Send(Other, clearance);

        bool ordered = room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 30);
        Assert.False(ordered, $"ordered with the departure in {departure.Phases?.CurrentPhase?.Name}");
        bool orderedLater = room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 120);
        Assert.True(orderedLater == (clearance == "CTO"), $"ordered: {orderedLater}, the departure in {departure.Phases?.CurrentPhase?.Name}");
    }

    [Fact]
    public void ADepartureTaxiingClearedUpToANearerBar_IsWaitedFor()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState departure = CrosserBefore28R(room, 9);
        GroundNode bar = CrossingBarOf28R(room, departure);
        room.TaxiVia(Other, "TAXI E 28R", "CTO", 5);
        Assert.Equal(bar.Id, room.DepartureBarOf(departure).Id);
        ReadyIn(room, 1);

        bool ordered = room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 5);
        Assert.False(ordered, $"ordered with the departure in {departure.Phases?.CurrentPhase?.Name}");
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 180), $"no order; the departure: {departure.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>
    /// The other aircraft, bound across 28R by a taxiway between a pilot at 2,500 ft and his exit D, <paramref name="seconds"/> of taxi before
    /// its bar there.
    /// </summary>
    internal static AircraftState CrosserBefore28R(SfoDepartureRoom room, double seconds)
    {
        room.Send(Other, "TAXIAUTO 19R");
        AircraftState crosser = room.Aircraft(Other);
        GroundNode bar = CrossingBarOf28R(room, crosser);
        Assert.InRange(GateTraffic.AlongFt(bar.Position, room.RunwayHere("28R")), 3000, 7500);
        SfoDepartureRoom.PutBefore(crosser, bar, seconds);
        return crosser;
    }

    internal static GroundNode CrossingBarOf28R(SfoDepartureRoom room, AircraftState crosser) =>
        room.Layout.Nodes[
            crosser
                .Ground.AssignedTaxiRoute!.HoldShortPoints.First(point =>
                    (point.Reason == HoldShortReason.RunwayCrossing) && RunwayIdentifier.Parse(point.TargetName!).Contains("28R")
                )
                .NodeId
        ];

    internal static double ToBarOf28RFt(SfoDepartureRoom room, AircraftState crosser)
    {
        TaxiRoute route = crosser.Ground.AssignedTaxiRoute!;
        return route.RemainingDistanceFt(crosser.Position, route.SegmentIndexAhead(CrossingBarOf28R(room, crosser).Id) + 1);
    }

    internal static void SetRunDelay(SfoDepartureRoom room, int seconds)
    {
        room.Engine.Scenario!.CommandRunDelayMinSeconds = seconds;
        room.Engine.Scenario!.CommandRunDelayMaxSeconds = seconds;
    }

    /// <summary>The pilot, stopped 2,500 ft down 28R, ready to taxi in <paramref name="seconds"/>.</summary>
    internal static void ReadyIn(SfoDepartureRoom room, int seconds)
    {
        AircraftState pilot = StandsAfterAReject(room, Pilot, "28R", 2500);
        pilot.Ground.RejectedTakeoff = pilot.Ground.RejectedTakeoff! with { StoppedAtSeconds = room.Now - ReadySeconds + seconds };
    }

    /// <summary>Stopped nose to nose with the same exit between them, both ready in one second.</summary>
    [Fact]
    public void TwoReadyInOneSecondForOneExit_AreNotBothSentToIt()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        StandsAfterAReject(room, Pilot, "28R", 7500);
        StandsAfterAReject(room, Other, "10L", 3500);

        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, ReadySeconds + 5), $"no order: {room.Heard(Pilot)}");
        Assert.Equal(1, room.TimesSaid(Pilot, $"{Order} D"));
        Assert.Equal(0, room.TimesSaid(Other, $"{Order} D"));
        Assert.True(room.TickUntil(() => room.TimesSaid(Other, Order) > 0, 300), $"the other got no order: {room.Heard(Other)}");
    }

    /// <summary>Stopped <paramref name="atFt"/> down the runway now, its takeoff given up at 80 kt, having entered by no holding position.</summary>
    internal static AircraftState StandsAfterAReject(SfoDepartureRoom room, string callsign, string runway, double atFt)
    {
        AircraftState pilot = room.LineUpAt(callsign, runway, atFt);
        pilot.Ground.RejectedTakeoff = new RejectedTakeoffRecord
        {
            StoppedAtSeconds = room.Now,
            PeakGroundSpeedKts = 80,
            Runway = runway,
            DepartureBarNodeId = null,
            Departure = new DefaultDeparture(),
            AssignedAltitude = null,
            ByController = true,
        };
        pilot.Ground.ReleasedToGround = false;
        StartPhase(room, pilot, runway, new HoldingInPositionPhase());
        return pilot;
    }

    internal static void StartPhase(SfoDepartureRoom room, AircraftState aircraft, string runway, Phase phase)
    {
        aircraft.Phases = new PhaseList { AssignedRunway = room.RunwayHere(runway) };
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, room.Layout));
    }

    private static string TaxiGivenTo(SfoDepartureRoom room, string callsign) =>
        room
            .Engine.Scenario!.ActionLog.OfType<RecordedCommand>()
            .Last(given => (given.Callsign == callsign) && given.Command.StartsWith("TAXI", StringComparison.Ordinal))
            .Command;

    [Fact]
    public void ADepartureLinedUpBetweenHimAndTheExit_GoesFirst()
    {
        if (Stopped("OAK", "30", 1000) is not { } room)
        {
            return;
        }

        LeaveGroundToNobody(room);
        double stoppedAt = room.Now;
        AircraftState other = room.LineUpAt(Other, "30", 2500);
        SfoDepartureRoom.MakeDue(other, stoppedAt + 60, released: true);
        room.TickUntil(() => false, 55);
        Assert.Equal(0, room.TimesSaid(Pilot, Order));

        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 120), $"no order; the other: {room.Heard(Other)}");
        Assert.Equal([Other], room.Cleared);
        Assert.True(!other.IsOnGround || (GateTraffic.AlongFt(other.Position, room.RunwayHere("30")) > 4000), "ordered too early");
        AssertComesBackToTheBeginning(room, room.Aircraft(Pilot), "30");
        Assert.True(room.TickUntil(() => room.Cleared.Count == 2, 120), $"never cleared again: {room.Heard(Pilot)}");
    }

    [Fact]
    public void WithACrosserHoldingAtTheNearestExit_HeTakesTheNextOne()
    {
        if (Stopped("SFO", "28R", 1000) is not { } room)
        {
            return;
        }

        AircraftState crosser = room.HoldShortAt(Other, "28R", BarAt(room, "28R", "N", ExitSide.Right));
        SfoDepartureRoom.MakeDue(crosser, room.Now, released: true);

        AssertOrderedOffWhenReady(room, "at D, contact ground");
        AircraftState pilot = room.Aircraft(Pilot);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingAfterExitPhase, 400), $"never off: {pilot.Phases?.CurrentPhase?.Name}");
        Assert.True(room.TickUntil(() => !crosser.IsOnGround, 200), $"the crosser never went: {room.Heard(Other)}");
        Assert.Equal(1, room.TimesSaid(Pilot, "clear of runway 28R at D, request taxi back to runway 28R."));
    }

    [Fact]
    public void ADepartureAtTheBeginning_GoesOnceHeIsOff_AndHeComesBackBehindIt()
    {
        if (Stopped("OAK", "30", 1000) is not { } room)
        {
            return;
        }

        LeaveGroundToNobody(room);
        AircraftState pilot = room.Aircraft(Pilot);
        AircraftState waiting = room.HoldShortAt(Other, "30", room.Bar("30", 0));
        SfoDepartureRoom.MakeDue(waiting, room.Now, released: true);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 300), $"nobody was cleared: {room.Heard(Pilot)}");
        Assert.Equal([Other], room.Cleared);
        Assert.False(RunwayOccupancy.IsOnPavement(pilot, room.RunwayHere("30")), "cleared while he was on the runway");
        AssertComesBackToTheBeginning(room, pilot, "30");
        Assert.True(room.TickUntil(() => room.Cleared.Count == 2, 120), $"never cleared again: {room.Heard(Pilot)}");
        Assert.Equal([Other, Pilot], room.Cleared);
    }

    [Fact]
    public void OfTwoWhoGaveUpOnOneRunway_TheFrontOneLeavesFirst()
    {
        if (Load("OAK", null) is not { } room)
        {
            return;
        }

        LeaveGroundToNobody(room);
        AircraftState rear = room.LineUpAt(Pilot, "30", 200);
        AircraftState front = room.LineUpAt(Other, "30", 1700);
        foreach (AircraftState each in new[] { rear, front })
        {
            room.Send(each.Callsign, "CTO");
        }

        Assert.True(room.TickUntil(() => (rear.GroundSpeed >= 40) && (front.GroundSpeed >= 40), 60), "never rolled");
        foreach (AircraftState each in new[] { rear, front })
        {
            room.Send(each.Callsign, "CTOC");
        }

        Assert.True(room.TickUntil(() => room.TimesSaid(Other, Order) > 0, 90), $"the front one got no order: {room.Heard(Other)}");
        Assert.Equal(0, room.TimesSaid(Pilot, Order));
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 200), $"the rear one got no order: {room.Heard(Pilot)}");
        Assert.True(room.TickUntil(() => room.Cleared.Count == 2, 900), $"not both cleared again: {string.Join(' ', room.Cleared)}");
        Assert.True(room.TickUntil(() => !rear.IsOnGround && !front.IsOnGround, 300), "not both took off");
    }

    /// <summary>Restored before the order, or on the way off, he leaves by the same exit and is cleared again in the same second.</summary>
    [Theory]
    [InlineData(10)]
    [InlineData(40)]
    public void RestoredAfterTheStop_HeGoesTheSameWay(int secondsAfterTheStop)
    {
        if (WayBack(null) is not { } control || WayBack(secondsAfterTheStop) is not { } restored)
        {
            return;
        }

        Assert.Equal(control, restored);
    }

    [Fact]
    public void GivenUpAtAHighSpeed_HeGetsNoOrder_AndTheReasonIsLogged()
    {
        var log = new DebugLogCapture([$"{Pilot} waits"]);
        if (Load("OAK", log) is not { } room)
        {
            return;
        }

        AircraftState pilot = GivesUp(room, "30", null, () => room.Aircraft(Pilot).GroundSpeed >= 102);
        Assert.InRange(pilot.Ground.RejectedTakeoff!.PeakGroundSpeedKts, 102, 119);
        room.TickUntil(() => false, 180);

        Assert.Equal(0, room.TimesSaid(Pilot, Order));
        Assert.IsType<HoldingInPositionPhase>(pilot.Phases?.CurrentPhase);
        Assert.Contains("brakes", Assert.Single(log.Lines), StringComparison.Ordinal);
    }

    [Fact]
    public void InAnRpoRoom_HeGetsNoOrder()
    {
        if (Stopped("OAK", "30", 1000) is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.SoloTrainingMode = false;
        room.TickUntil(() => false, 180);

        Assert.Equal(0, room.TimesSaid(Pilot, Order));
        Assert.IsType<HoldingInPositionPhase>(room.Aircraft(Pilot).Phases?.CurrentPhase);
    }

    /// <summary>
    /// When he was ordered off and where to, his whole state once he holds at the beginning, and when he was cleared again; the room restored from
    /// its own snapshot <paramref name="restoredAfter"/> seconds after his stop.
    /// </summary>
    private static (double OrderedAt, string Order, string AtTheBar, double ClearedAt)? WayBack(int? restoredAfter)
    {
        if (Stopped("OAK", "30", 1000) is not { } room)
        {
            return null;
        }

        LeaveGroundToNobody(room);
        double stoppedAt = room.Now;
        double orderedAt = 0;
        string? atTheBar = null;
        for (int i = 0; (i < 1500) && (room.Cleared.Count == 0); i++)
        {
            if (room.Now - stoppedAt == restoredAfter)
            {
                Restore(room);
            }

            room.Engine.TickOneSecond();
            AircraftState pilot = room.Aircraft(Pilot);
            orderedAt = (orderedAt == 0) && (room.TimesSaid(Pilot, Order) > 0) ? room.Now : orderedAt;
            atTheBar ??= pilot.Phases?.CurrentPhase is HoldingShortPhase ? JsonSerializer.Serialize(pilot.ToSnapshot()) : null;
        }

        Assert.NotEqual(0, orderedAt);
        Assert.Single(room.Cleared);
        return (orderedAt, room.Heard(Pilot), Assert.IsType<string>(atTheBar), room.Now);
    }

    internal static void Restore(SfoDepartureRoom room)
    {
        string json = JsonSerializer.Serialize(room.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        room.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
    }

    internal static GroundNode BarAt(SfoDepartureRoom room, string designator, string taxiway, ExitSide side)
    {
        RunwayInfo runway = room.RunwayHere(designator);
        return room.Layout.Nodes.Values.Single(node =>
            RunwayOccupancy.IsBarOf(room.Layout, node.Id, runway)
            && node.Edges.Exists(edge => edge.TaxiwayName == taxiway)
            && (
                (GeoMath.SignedCrossTrackDistanceNm(node.Position, GateTraffic.PointAlong(runway, 0), runway.TrueHeading) > 0)
                == (side == ExitSide.Right)
            )
        );
    }

    /// <summary>
    /// Has the student work approach alone: a Ground student answers Ground calls at every airport, so in his room somebody is on Ground.
    /// </summary>
    internal static void LeaveGroundToNobody(SfoDepartureRoom room)
    {
        SimScenarioState scenario = room.Engine.Scenario!;
        AiPositionConfig approach = TestAiPositions.NorCalApproach(scenario.ArtccConfig!);
        scenario.StudentPosition = approach.Identity;
        scenario.StudentPositionType = approach.PositionType;
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Approach;
    }

    /// <summary>A radar student, and SFO Ground worked by an AI, that nobody works the tower beside.</summary>
    internal static void StaffGroundByAi(SfoDepartureRoom room)
    {
        LeaveGroundToNobody(room);
        SimScenarioState scenario = room.Engine.Scenario!;
        AiPositionConfig ground = TestAiPositions.SfoGround(scenario.ArtccConfig!);
        var config = new ControllerAiConfig
        {
            Seed = 7,
            EnabledPositionIds = [ground.PositionId],
            RoleOverrides = AiTestFixture.NoOverrides,
            RunwayInUse = null,
            RunwayConfigurations = AiTestFixture.NoRunwayConfigurations,
        };
        scenario.ControllerAi = config;
        room.Engine.ControllerAi = new AiControllerService(
            [new GroundBrain(ground)],
            new HeadlessAiStaffing([ground], scenario),
            new EngineAiCommandSink(room.Engine),
            config
        );
    }

    /// <summary>He stands until 30 s after his stop, and is then sent off with <paramref name="words"/>.</summary>
    private static void AssertOrderedOffWhenReady(SfoDepartureRoom room, string words)
    {
        AircraftState pilot = room.Aircraft(Pilot);
        double stoppedAt = pilot.Ground.RejectedTakeoff!.StoppedAtSeconds;
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, ReadySeconds + 5), $"no order: {room.Heard(Pilot)}");
        Assert.InRange(room.Now - stoppedAt, ReadySeconds, ReadySeconds + 1);
        Assert.True(room.TimesSaid(Pilot, $"[Sim tower] Taxi off {words}") == 1, $"other words: {room.Heard(Pilot)}");
        Assert.IsType<RunwayExitPhase>(pilot.Phases?.CurrentPhase);
    }

    internal static void AssertComesBackToTheBeginning(SfoDepartureRoom room, AircraftState pilot, string runway)
    {
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 900), $"never back: {pilot.Phases?.CurrentPhase?.Name}");
        HoldShortPoint bar = ((HoldingShortPhase)pilot.Phases!.CurrentPhase!).HoldShort;
        Assert.Equal(HoldShortReason.DestinationRunway, bar.Reason);
        Assert.InRange(GateTraffic.AlongFt(room.Layout.Nodes[bar.NodeId].Position, room.RunwayHere(runway)), 0, AtTheBeginningFt);
    }

    internal static void AssertClearedAsBefore(AircraftState pilot, RejectedTakeoffRecord record)
    {
        PhaseList phases = pilot.Phases!;
        Assert.Equal(record.Departure, phases.DepartureClearance?.Departure ?? phases.Phases.OfType<TakeoffPhase>().Single().Departure);
        Assert.Equal(
            record.AssignedAltitude,
            phases.DepartureClearance?.AssignedAltitude ?? phases.Phases.OfType<InitialClimbPhase>().Single().AssignedAltitude
        );
    }

    internal static SfoDepartureRoom? Load(string airport, ILogger? logger) =>
        SfoDepartureRoom.LoadAt(airport, airport == "SFO" ? ["D3", "D2", "A8", "E4"] : ["25", "27", "29", "31"], logger);

    /// <summary>The pilot stopped near <paramref name="stopFt"/> down the runway (<see cref="GivesUp"/>).</summary>
    private static SfoDepartureRoom? Stopped(string airport, string runway, double stopFt) =>
        StoppedAfter(runway == "28R" ? "CT SFO_TWR" : null, airport, runway, stopFt);

    /// <summary>As <see cref="Stopped"/>, sent to the tower with <paramref name="transfer"/>; null for not sent.</summary>
    private static SfoDepartureRoom? StoppedAfter(string? transfer, string airport, string runway, double stopFt)
    {
        if (Load(airport, null) is not { } room)
        {
            return null;
        }

        RunwayInfo own = room.RunwayHere(runway);
        AircraftState pilot = GivesUp(room, runway, transfer, () => StopsAtFt(room.Aircraft(Pilot), own) >= stopFt);
        Assert.InRange(GateTraffic.AlongFt(pilot.Position, own), stopFt - 400, stopFt + 400);
        return room;
    }

    /// <summary>
    /// The pilot taxies to the runway's beginning, sent to the tower by the student with <paramref name="transfer"/> if any, rolls, has his
    /// takeoff cancelled once <paramref name="now"/> says so, and stops.
    /// </summary>
    private static AircraftState GivesUp(SfoDepartureRoom room, string runway, string? transfer, Func<bool> now)
    {
        AircraftState pilot = room.TaxiTowards(Pilot, runway, Clearance, 15);
        if (transfer is not null)
        {
            room.Send(Pilot, transfer);
        }

        Assert.True(room.TickUntil(() => (pilot.Phases?.CurrentPhase is TakeoffPhase) && now(), 300), "never rolled");
        room.Send(Pilot, "CTOC");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingInPositionPhase, 120), "never stopped");
        return pilot;
    }

    /// <summary>About where he would stop if the takeoff were cancelled now: three seconds of reaction, then the brakes.</summary>
    private static double StopsAtFt(AircraftState pilot, RunwayInfo runway)
    {
        double feetPerSecond = pilot.GroundSpeed * GateTiming.KtSecondsToFt;
        return GateTraffic.AlongFt(pilot.Position, runway) + (3 * feetPerSecond) + (feetPerSecond * feetPerSecond / 18);
    }
}
