using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.ClearedRunwayEntryHomesTests;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerTaxiBackTests;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The pilot who gave up his takeoff waits for everyone cleared onto the runway ahead of him, and the simulated tower has the student on Ground
/// take those clearances back.
/// </summary>
[Collection("NavDbMutator")]
public class SimulatedTowerCancelsCrossingTests
{
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";
    private const string Third = "SWA400";
    private const string Order = "[Sim tower] Taxi off at";
    private const string CancelCrossing = "[Sim tower] Cancel SWA300's crossing of runway 28R at E, traffic taxiing off the runway";
    private const string CancelEntry = "[Sim tower] Cancel SWA300's clearance onto runway 28R at E, traffic taxiing off the runway";

    public SimulatedTowerCancelsCrossingTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneClearedAcrossAndMoving_IsWaitedFor_AndTheStudentIsToldOnce(bool follower)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState crosser = follower ? FollowerClearedAcross(room) : TaxiingClearedAcrossBoth(room);
        ReadyIn(room, 1);

        Assert.True(TickUntil(room, () => room.TimesSaid(Other, CancelCrossing) > 0, 2), $"no line: {room.Heard(Other)}");
        Assert.True(crosser.GroundSpeed > 0.5, $"stands: {crosser.GroundSpeed:F1} kt");
        Assert.True(TickUntil(room, () => IsOrdered(room), 200), $"no order; the crosser in {crosser.Phases?.CurrentPhase?.Name}");
        Assert.True(IsAcross(room), $"ordered with the crosser in {crosser.Phases?.CurrentPhase?.Name}");
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));
        AssertHeGetsOff(room);
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));
    }

    [Theory]
    [InlineData("at the bar")]
    [InlineData("taxiing")]
    [InlineData("following")]
    public void OnceTheStudentHasHimHoldShort_ThePilotIsOrderedOff_AndTheCrosserGoesAfterHim(string crosserIs)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState crosser = crosserIs switch
        {
            "at the bar" => HoldingAtItsBar(room),
            "taxiing" => TaxiingClearedAcrossBoth(room),
            _ => FollowerClearedAcross(room),
        };
        ReadyIn(room, 1);
        if (crosserIs == "at the bar")
        {
            SetRunDelay(room, 20);
            room.Send(Other, "CROSS 28R");
        }

        Assert.False(TickUntil(room, () => IsOrdered(room), 3), "ordered before the student had him hold short");
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));

        HoldsShortBeforeItReactsToTheCrossing(room);
        AssertOrderedWithinTwoSeconds(room);
        AssertHoldsShortAndGoesAfterHim(room);
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));
    }

    /// <summary>Cleared across and standing for whatever reason, it may go at any time, so he waits until the student has it hold short.</summary>
    [Theory]
    [InlineData("gives way to a departure at 1R")]
    [InlineData("gives way to him")]
    [InlineData("behind an uncleared departure")]
    [InlineData("held")]
    public void OneClearedAcrossThatStands_IsWaitedFor_AndTheStudentIsToldAgain(string crosserIs)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState crosser = CrosserBefore28R(room, 9);
        AircraftState? departure = crosserIs switch
        {
            "gives way to a departure at 1R" => room.HoldShortAt(Third, "1R", room.Bar("1R", 0)),
            "behind an uncleared departure" => HoldsAtTheBarBefore(room, crosser),
            _ => null,
        };
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28R");
        string? hold = crosserIs switch
        {
            "gives way to a departure at 1R" => $"GIVEWAY {Third}",
            "gives way to him" => $"GIVEWAY {Pilot}",
            "held" => "HOLD",
            _ => null,
        };
        if (hold is not null)
        {
            room.Send(Other, hold);
        }

        Assert.False(TickUntil(room, () => IsOrdered(room), 118), $"ordered with the crosser in {crosser.Phases?.CurrentPhase?.Name}");
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));
        Assert.False(TickUntil(room, () => IsOrdered(room), 10), $"ordered with the crosser in {crosser.Phases?.CurrentPhase?.Name}");
        Assert.Equal(2, room.TimesSaid(Other, CancelCrossing));

        room.Send(Other, "HS 28R");
        AssertOrderedWithinTwoSeconds(room);
        if (departure is not null)
        {
            SfoDepartureRoom.MakeDue(departure, room.Now, released: true);
            Assert.True(TickUntil(room, () => !departure.IsOnGround, 500), $"the departure never took off: {departure.Phases?.CurrentPhase?.Name}");
        }
        else
        {
            room.Send(Other, "RES");
        }

        AssertHoldsShortAndGoesAfterHim(room);
        Assert.Equal(2, room.TimesSaid(Other, CancelCrossing));
    }

    /// <summary>A departure with a route ends the giving way by itself after a few seconds.</summary>
    [Fact]
    public void OneThatGivesWayToADepartureOfHisRunway_IsWaitedFor_UntilItHoldsShort()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        room.Send(Third, "TAXIAUTO 28R");
        AircraftState departure = room.Aircraft(Third);
        departure.Ground.AssignedTaxiRoute!.HoldShortPoints.FindAll(IsCrossing).ForEach(bar => bar.IsCleared = true);
        SfoDepartureRoom.PutBefore(departure, room.DepartureBarOf(departure), 5);
        Assert.True(room.TickUntil(() => departure.Phases?.CurrentPhase is HoldingShortPhase, 60), "the departure never held");
        SfoDepartureRoom.MakeDue(departure, room.Now, released: true);

        CrosserBefore28R(room, 9);
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28R");
        room.Send(Other, $"GIVEWAY {Third}");
        Assert.False(TickUntil(room, () => IsOrdered(room), 5), "ordered with the crosser cleared");
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));

        room.Send(Other, "HS 28R");
        AssertOrderedWithinTwoSeconds(room);
        Assert.True(TickUntil(room, () => !departure.IsOnGround, 500), $"the departure never took off: {departure.Phases?.CurrentPhase?.Name}");
        AssertHoldsShortAndGoesAfterHim(room);
    }

    [Fact]
    public void OneClearedAcrossAheadOfHimOnHisWayOff_TheStudentIsToldAtOnce()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState crosser = HoldingAtItsBar(room);
        ReadyIn(room, 1);
        AssertOrderedWithinTwoSeconds(room);
        Assert.False(TickUntil(room, () => HasStoppedOffTheRunway(room), 5));
        Assert.Equal(0, room.TimesSaid(Other, CancelCrossing));

        SetRunDelay(room, 20);
        room.Send(Other, "CROSS 28R");
        TickUntil(room, () => false, 1);
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));

        HoldsShortBeforeItReactsToTheCrossing(room);
        SetRunDelay(room, 0);
        AssertHoldsShortAndGoesAfterHim(room);
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));
    }

    [Theory]
    [InlineData(7500)]
    [InlineData(1000)]
    public void OneClearedAcrossBehindHimOrBeyondHisExit_IsNotWaitedFor(double pilotAtFt)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        TaxiingClearedAcrossBoth(room);
        ReadyAt(room, "28R", pilotAtFt);

        AssertOrderedWithinTwoSeconds(room);
        AssertHeGetsOff(room);
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
        Assert.True(TickUntil(room, () => IsAcross(room), 200), "the crosser never got across");
    }

    [Fact]
    public void OneClearedAcrossTheParallelAndHisRunway_CountsShortOfTheParallel()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState crosser = TaxiingClearedAcrossBoth(room);
        room.Send(Other, "HOLD");
        ReadyIn(room, 1);

        Assert.False(TickUntil(room, () => IsOrdered(room), 60), "ordered with the crosser cleared");
        TaxiRoute route = crosser.Ground.AssignedTaxiRoute!;
        HoldShortPoint parallel = route.HoldShortPoints.First(bar => bar.TargetName!.Contains("28L", StringComparison.Ordinal));
        Assert.NotEqual(int.MaxValue, route.SegmentIndexAhead(parallel.NodeId));
        Assert.Equal(1, room.TimesSaid(Other, CancelCrossing));

        room.Send(Other, "RES");
        Assert.True(TickUntil(room, () => IsOrdered(room), 200), $"no order; the crosser in {crosser.Phases?.CurrentPhase?.Name}");
        Assert.True(IsAcross(room), $"ordered with the crosser in {crosser.Phases?.CurrentPhase?.Name}");
        AssertHeGetsOff(room);
    }

    [Fact]
    public void OneToldToLineUpAtANearerBar_IsWaitedFor_AndTheStudentIsTold()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 5);
        AircraftState departure = room.HoldShortAt(Other, "28R", CrossingBarOf28R(room, room.Aircraft(Other)));
        SetRunDelay(room, 20);
        ReadyIn(room, 1);
        room.Send(Other, "LUAW");

        Assert.False(TickUntil(room, () => IsOrdered(room), 80), $"ordered with the departure in {departure.Phases?.CurrentPhase?.Name}");
        Assert.IsType<LinedUpAndWaitingPhase>(departure.Phases?.CurrentPhase);
        Assert.Equal(1, room.TimesSaid(Other, CancelEntry));

        SetRunDelay(room, 0);
        room.Send(Other, "CTO");
        Assert.True(TickUntil(room, () => IsOrdered(room), 120), $"no order; the departure in {departure.Phases?.CurrentPhase?.Name}");
        AssertHeGetsOff(room);
        Assert.Equal(1, room.TimesSaid(Other, CancelEntry));
    }

    [Fact]
    public void OneClearedForTakeoffBehindAWaitingDeparture_IsWaitedFor_UntilItsClearanceIsCancelled()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState behind = CrosserBefore28R(room, 9);
        AircraftState first = HoldsAtTheBarBefore(room, behind);
        room.TaxiVia(Other, "TAXI E 28R", "CTO", 8);
        ReadyIn(room, 1);

        Assert.False(TickUntil(room, () => IsOrdered(room), 60), $"ordered with the one behind in {behind.Phases?.CurrentPhase?.Name}");
        Assert.Equal(1, room.TimesSaid(Other, CancelEntry));

        room.Send(Other, "CTOC");
        AssertOrderedWithinTwoSeconds(room);
        SfoDepartureRoom.MakeDue(first, room.Now, released: true);
        Assert.True(TickUntil(room, () => !first.IsOnGround, 500), $"the departure never took off: {first.Phases?.CurrentPhase?.Name}");
        Assert.True(TickUntil(room, () => behind.Phases?.CurrentPhase is HoldingShortPhase, 200), $"at no bar: {behind.Phases?.CurrentPhase?.Name}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFollowerReleasedAtItsBar_HoldsShortThere_AndItsCrossingGoes(bool hasARoute)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState follower = FollowerHoldingAt(room, "28R");
        if (!hasARoute)
        {
            follower.Ground.AssignedTaxiRoute = null;
        }

        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28R");
        Assert.NotEmpty(Entries(room));

        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
        Assert.DoesNotContain(QueuedPhases(follower), phase => phase is CrossingRunwayPhase);
        AssertOrderedWithinTwoSeconds(room);
        AssertHoldsShortAndGoesAfterHim(room);
    }

    [Fact]
    public void AFollowerReleasedAcrossBoth_ToldToHoldShortOfHisRunway_KeepsTheParallel()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState follower = FollowerHoldingAt(room, "28L");
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28L 28R");
        Assert.NotEmpty(Entries(room));

        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
        AssertOrderedWithinTwoSeconds(room);
        Assert.Contains("28L", Assert.IsType<CrossingRunwayPhase>(follower.Phases!.CurrentPhase).RunwayId, StringComparison.Ordinal);
        AssertHoldsShortAndGoesAfterHim(room);
    }

    [Theory]
    [InlineData("LUAW 28R")]
    [InlineData("CTO 28R")]
    public void OneClearedOntoHisRunwayAtACrossingBar_ToldToHoldShort_CrossesLaterAndDoesNotDepart(string clearance)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState crosser = HoldingAtItsBar(room);
        ReadyIn(room, 1);
        room.Send(Other, clearance);
        Assert.Equal("28R", crosser.Phases!.AssignedRunway?.Designator);
        Assert.False(Assert.Single(Entries(room)).Crosses);

        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
        Assert.DoesNotContain(QueuedPhases(crosser), phase => phase is LineUpPhase or LinedUpAndWaitingPhase or TakeoffPhase);
        Assert.Equal("19R", crosser.Phases.AssignedRunway?.Designator);
        Assert.Equal("19R", crosser.Procedure.DepartureRunway);
        AssertOrderedWithinTwoSeconds(room);
        AssertHoldsShortAndGoesAfterHim(room);
        Assert.True(TickUntil(room, () => crosser.Phases?.CurrentPhase is TaxiingPhase, 60), $"in {crosser.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>Its route has ended at the bar, so the clearance itself queues the crossing.</summary>
    [Fact]
    public void ACrossingQueuedAtTheEndOfARoute_GoesWithTheRelease()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState crosser = HoldingAtItsBar(room);
        crosser.Ground.AssignedTaxiRoute = null;
        crosser.Phases!.ReplaceUpcoming([]);
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28R");
        Assert.Contains(QueuedPhases(crosser), phase => phase is CrossingRunwayPhase);

        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
        Assert.DoesNotContain(QueuedPhases(crosser), phase => phase is CrossingRunwayPhase);
        AssertOrderedWithinTwoSeconds(room);
        AssertHoldsShortAndGoesAfterHim(room);
    }

    /// <summary>Nobody can take the clearance back, so one that stands for good stops counting after five minutes.</summary>
    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void WithoutTheStudentOnGround_OneThatStandsForGood_IsWaitedForFiveMinutes(string airport)
    {
        if (Load(airport, null) is not { } room)
        {
            return;
        }

        if (airport == "OAK")
        {
            LeaveGroundToNobody(room);
            room.TaxiVia(Other, "TAXI W3 30", "CTO", 8);
        }
        else
        {
            StaffGroundByAi(room);
            CrosserBefore28R(room, 9);
            room.Send(Other, "CROSS 28R");
        }

        room.Send(Other, "HOLD");
        AircraftState pilot = StandsAfterAReject(room, Pilot, airport == "OAK" ? "30" : "28R", airport == "OAK" ? 1000 : 2500);
        double stoppedAt = room.Now - 240;
        pilot.Ground.RejectedTakeoff = pilot.Ground.RejectedTakeoff! with { StoppedAtSeconds = stoppedAt };

        Assert.True(TickUntil(room, () => IsOrdered(room), 70), $"no order; the other in {room.Aircraft(Other).Phases?.CurrentPhase?.Name}");
        Assert.InRange(room.Now - stoppedAt, 300, 301);
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
        RunwayInfo runway = room.RunwayHere(airport == "OAK" ? "30" : "28R");
        Assert.True(TickUntil(room, () => !RunwayOccupancy.IsOnPavement(pilot, runway), 400), "never off the runway");
    }

    [Fact]
    public void WithAnAircraftStandingOnTheFirstExitsWayOff_HeTakesTheNextOne()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        ReadyAt(room, "28R", 1000);
        TaxiBackPlan plan = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, new HashSet<int>()));
        Assert.Equal("N", plan.Exit.Taxiway);
        LatLon bar = plan.ExitPath[^1].Position;
        LatLon beyond = plan.Route.Segments.Select(segment => segment.Edge.ToNode.Position).First(at => FeetBetween(bar, at) >= 60);
        AircraftState standing = room.Aircraft(Third);
        standing.Position = beyond;
        standing.TrueHeading = new TrueHeading(GeoMath.BearingTo(bar, beyond));
        standing.TrueTrack = standing.TrueHeading;
        standing.Ground.Layout = room.Layout;
        StartPhase(room, standing, "28R", new HoldingInPositionPhase());

        AssertOrderedWithinTwoSeconds(room);
        Assert.Equal(1, room.TimesSaid(Pilot, "[Sim tower] Taxi off at D, contact ground"));
        AssertHeGetsOff(room);
    }

    [Fact]
    public void RestoredWhileHeWaits_HeIsOrderedOffInTheSameSecond()
    {
        if ((OrderedAfter(restoredAfter: null) is not { } control) || (OrderedAfter(restoredAfter: 20) is not { } restored))
        {
            return;
        }

        Assert.InRange(control, 21, 200);
        Assert.Equal(control, restored);
    }

    /// <summary>
    /// Seconds from ready to the order, with a crosser on its way; the room restored after <paramref name="restoredAfter"/> of them.
    /// </summary>
    private static int? OrderedAfter(int? restoredAfter)
    {
        if (Load("SFO", null) is not { } room)
        {
            return null;
        }

        TaxiingClearedAcrossBoth(room);
        ReadyIn(room, 1);
        for (int second = 0; second < 200; second++)
        {
            if (second == restoredAfter)
            {
                Restore(room);
            }

            room.Engine.TickOneSecond();
            if (IsOrdered(room))
            {
                return second;
            }
        }

        throw new InvalidOperationException($"no order: {room.Heard(Pilot)}");
    }

    private static IEnumerable<Phase> QueuedPhases(AircraftState aircraft) => aircraft.Phases!.Phases.Skip(aircraft.Phases.CurrentIndex + 1);

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    private static bool IsCrossing(HoldShortPoint bar) => bar.Reason == HoldShortReason.RunwayCrossing;

    internal static bool IsOrdered(SfoDepartureRoom room) => room.TimesSaid(Pilot, Order) > 0;

    internal static bool HasStoppedOffTheRunway(SfoDepartureRoom room) => room.Aircraft(Pilot).Phases?.CurrentPhase is HoldingAfterExitPhase;

    /// <summary>The other aircraft's centre is past the runway's pavement on its far side.</summary>
    internal static bool IsAcross(SfoDepartureRoom room)
    {
        RunwayInfo runway = room.RunwayHere("28R");
        double northNm = GeoMath.SignedCrossTrackDistanceNm(room.Aircraft(Other).Position, GateTraffic.PointAlong(runway, 0), runway.TrueHeading);
        return northNm * GeoMath.FeetPerNm > RunwayOccupancy.StrictHalfWidthFt(runway);
    }

    /// <summary>
    /// As <see cref="SfoDepartureRoom.TickUntil"/>, with nobody crossing or lining up ahead of the pilot while he taxies along the runway.
    /// </summary>
    internal static bool TickUntil(SfoDepartureRoom room, Func<bool> done, int maxSeconds)
    {
        AircraftState pilot = room.Aircraft(Pilot);
        AircraftState other = room.Aircraft(Other);
        return room.TickUntil(
            () =>
            {
                if ((pilot.Phases?.CurrentPhase is RunwayExitPhase { RunwayId: { } designator }) && (other.Phases?.CurrentPhase is not TakeoffPhase))
                {
                    RunwayInfo runway = room.RunwayHere(designator);
                    bool ahead = GateTraffic.AlongFt(other.Position, runway) > GateTraffic.AlongFt(pilot.Position, runway);
                    bool both = RunwayOccupancy.IsOnPavement(pilot, runway) && RunwayOccupancy.IsOnPavement(other, runway);
                    Assert.False(ahead && both, $"both on the runway, the other in {other.Phases?.CurrentPhase?.Name}");
                }

                return done();
            },
            maxSeconds
        );
    }

    internal static void AssertOrderedWithinTwoSeconds(SfoDepartureRoom room) =>
        Assert.True(TickUntil(room, () => IsOrdered(room), 2), $"no order: {room.Heard(Pilot)} | {room.Heard(Other)}");

    internal static void AssertHeGetsOff(SfoDepartureRoom room) =>
        Assert.True(TickUntil(room, () => HasStoppedOffTheRunway(room), 400), $"never off: {room.Aircraft(Pilot).Phases?.CurrentPhase?.Name}");

    /// <summary>The crosser stops at its bar, the pilot gets off, and only then is it cleared across again and goes.</summary>
    internal static void AssertHoldsShortAndGoesAfterHim(SfoDepartureRoom room)
    {
        AircraftState crosser = room.Aircraft(Other);
        Assert.True(
            TickUntil(room, () => HasStoppedOffTheRunway(room) && (crosser.Phases?.CurrentPhase is HoldingShortPhase), 500),
            $"the pilot in {room.Aircraft(Pilot).Phases?.CurrentPhase?.Name}, the crosser in {crosser.Phases?.CurrentPhase?.Name}"
        );
        Assert.Contains("28R", ((HoldingShortPhase)crosser.Phases!.CurrentPhase!).HoldShort.TargetName, StringComparison.Ordinal);
        Assert.False(IsAcross(room));
        SetRunDelay(room, 0);
        room.Send(Other, "CROSS 28R");
        Assert.True(TickUntil(room, () => IsAcross(room), 200), $"never across: {crosser.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>The student's second instruction reaches the pilot no later than the crossing he has not acted on yet.</summary>
    internal static void HoldsShortBeforeItReactsToTheCrossing(SfoDepartureRoom room)
    {
        SetRunDelay(room, room.Aircraft(Other).DeferredDispatches.Count > 0 ? 1 : 0);
        room.Send(Other, "HS 28R");
        Assert.True(TickUntil(room, () => room.Aircraft(Other).DeferredDispatches.Count == 0, 30), "the pilot never reacted");
    }

    internal static AircraftState HoldingAtItsBar(SfoDepartureRoom room)
    {
        AircraftState crosser = CrosserBefore28R(room, 5);
        Assert.True(room.TickUntil(() => crosser.Phases?.CurrentPhase is HoldingShortPhase, 60), "the crosser never held");
        return crosser;
    }

    /// <summary>The other aircraft half a minute of taxi before its bar at 28R, still short of 28L, cleared across both.</summary>
    internal static AircraftState TaxiingClearedAcrossBoth(SfoDepartureRoom room)
    {
        AircraftState crosser = CrosserBefore28R(room, 30);
        Assert.InRange(ToBarOf28RFt(room, crosser), 1000, 2000);
        room.Send(Other, "CROSS 28L 28R");
        return crosser;
    }

    /// <summary>The other aircraft follows the third, which stands across 28R, and is cleared across.</summary>
    private static AircraftState FollowerClearedAcross(SfoDepartureRoom room)
    {
        AircraftState follower = CrosserBefore28R(room, 12);
        room.Send(Third, "TAXIAUTO 19R");
        AircraftState lead = room.Aircraft(Third);
        lead.Ground.AssignedTaxiRoute!.HoldShortPoints.FindAll(IsCrossing).ForEach(bar => bar.IsCleared = true);
        SfoDepartureRoom.PutBefore(lead, lead.Ground.AssignedTaxiRoute.Segments[^2].Edge.ToNode, 1);
        room.Send(Third, "HOLD");
        room.Send(Other, $"FOLLOWG {Third}");
        Assert.True(room.TickUntil(() => follower.Phases?.CurrentPhase is FollowingPhase { FollowRoute: not null }, 5), "never followed");
        room.Send(Other, "CROSS 28R");
        return follower;
    }

    /// <summary>The third aircraft, a departure with no clearance, at the bar the crosser taxies up to, facing the runway.</summary>
    private static AircraftState HoldsAtTheBarBefore(SfoDepartureRoom room, AircraftState crosser)
    {
        GroundNode bar = CrossingBarOf28R(room, crosser);
        AircraftState first = room.HoldShortAt(Third, "28R", bar);
        first.TrueHeading = crosser.TrueHeading;
        first.TrueTrack = crosser.TrueHeading;
        double noseFt = (AircraftFootprint.FromType(first.AircraftType).LengthFt / 2) + 5;
        first.Position = GeoMath.ProjectPoint(bar.Position, crosser.TrueHeading.ToReciprocal(), noseFt / GeoMath.FeetPerNm);
        return first;
    }

    /// <summary>The pilot, stopped <paramref name="atFt"/> down the runway, ready to taxi in a second.</summary>
    internal static void ReadyAt(SfoDepartureRoom room, string runway, double atFt)
    {
        AircraftState pilot = StandsAfterAReject(room, Pilot, runway, atFt);
        pilot.Ground.RejectedTakeoff = pilot.Ground.RejectedTakeoff! with { StoppedAtSeconds = room.Now - 29 };
    }
}
