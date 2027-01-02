using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>What a takeoff given up during its roll on SFO 28R leaves behind, and what ends it.</summary>
[Collection("NavDbMutator")]
public class RejectedTakeoffRecordTests
{
    private const string Pilot = "SWA200";
    private const string Ahead = "SWA300";
    private const string Runway = "28R";
    private const string Clearance = "CTO 250 050";

    public RejectedTakeoffRecordTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GivenUpAtSixtyKnots_KeepsTheStopThePeakTheBarAndTheWords(bool byController)
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = RollsFromTheBar(room, 55);
        int bar = room.DepartureBarOf(pilot).Id;
        double decidedAtKts = GivesUp(room, pilot, byController);
        Assert.Null(pilot.Ground.RejectedTakeoff);
        double seenKts = StopsAndReturnsTheHighestSpeedSeen(room, pilot);

        RejectedTakeoffRecord record = Assert.IsType<RejectedTakeoffRecord>(pilot.Ground.RejectedTakeoff);
        Assert.InRange(record.StoppedAtSeconds, room.Now - 1, room.Now);
        Assert.True(record.PeakGroundSpeedKts > decidedAtKts, $"peak {record.PeakGroundSpeedKts:F1} kt, decided at {decidedAtKts:F1} kt");
        Assert.InRange(record.PeakGroundSpeedKts, seenKts, 90);
        Assert.Equal(Runway, record.Runway);
        Assert.Equal(bar, record.DepartureBarNodeId);
        ClearedForTakeoffCommand said = Said();
        Assert.Equal(said.Departure, record.Departure);
        Assert.Equal(said.AssignedAltitude, record.AssignedAltitude);
        Assert.Equal(byController, record.ByController);
        Assert.Null(pilot.Ground.RefusedTakeoff);
    }

    [Fact]
    public void CancelledBeforeTheRollIsUnderWay_LeavesNone()
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = RollsFromTheBar(room, 0);
        pilot.IndicatedAirspeed = 3;
        room.Send(Pilot, "CTOC");
        room.TickUntil(() => false, 5);

        Assert.IsType<HoldingInPositionPhase>(pilot.Phases?.CurrentPhase);
        Assert.Null(pilot.Ground.RejectedTakeoff);
    }

    [Fact]
    public void RestoredInTheMiddleOfTheBraking_LeavesTheSameRecord()
    {
        if (RecordOf(restored: false) is not { } control || RecordOf(restored: true) is not { } restored)
        {
            return;
        }

        Assert.Equal(control, restored);
    }

    [Theory]
    [InlineData("TAXIAUTO 28R", true)]
    [InlineData("CTO", false)]
    [InlineData("LUAW", false)]
    public void ATaxiKeepsIt_ALineUpOrTakeoffClearanceEndsIt(string command, bool keeps)
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = Rejected(room);
        RejectedTakeoffRecord? record = pilot.Ground.RejectedTakeoff;
        Assert.NotNull(record);
        room.Send(Pilot, command);
        room.Engine.TickOneSecond();

        Assert.Equal(keeps ? record : null, pilot.Ground.RejectedTakeoff);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Airborne_EndsIt(bool solo)
    {
        if (Load() is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.SoloTrainingMode = solo;
        AircraftState pilot = Rejected(room);
        RejectedTakeoffRecord? record = pilot.Ground.RejectedTakeoff;
        Assert.NotNull(record);
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 200), "never took off");

        // As left by a takeoff that needed no clearance, which would have ended it before.
        pilot.Ground.RejectedTakeoff = record;
        room.Engine.TickOneSecond();

        Assert.Null(pilot.Ground.RejectedTakeoff);
    }

    /// <summary>
    /// Cleared for takeoff at a line of 28R its route only crosses, on the way to another runway or to the line on the far side: the record names
    /// the line it entered by, also after a decline and a second clearance from where it stood.
    /// </summary>
    [Theory]
    [InlineData("28L", false)]
    [InlineData("28L", true)]
    [InlineData("28R on the far side", false)]
    public void ClearedAtALineItsRouteCrosses_KeepsThatLine(string boundFor, bool declinesFirst)
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = HoldsAtACrossingOf28R(room, boundFor);
        HoldShortPoint bar = Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase).HoldShort;
        Assert.Equal(HoldShortReason.RunwayCrossing, bar.Reason);
        room.Send(Pilot, "CTO 28R");
        if (declinesFirst)
        {
            Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is LineUpPhase, 10), "never lined up");
            LineUpAhead(room, pilot);
            Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingInPositionPhase, 90), "never declined");
            room.HoldShortAt(Ahead, "1L", room.Bar("1L", 0));
            Restore(room);
            pilot = room.Aircraft(Pilot);
            room.Send(Pilot, "CTO");
        }

        Assert.True(room.TickUntil(() => (pilot.Phases?.CurrentPhase is TakeoffPhase) && (pilot.GroundSpeed >= 55), 200), "never rolled");
        GivesUp(room, pilot, byController: true);
        StopsAndReturnsTheHighestSpeedSeen(room, pilot);

        RejectedTakeoffRecord record = Assert.IsType<RejectedTakeoffRecord>(pilot.Ground.RejectedTakeoff);
        Assert.Equal(Runway, record.Runway);
        Assert.Equal(bar.NodeId, record.DepartureBarNodeId);
        Assert.Equal(bar.NodeId, pilot.Ground.RunwayEntryBarNodeId);
        room.Send(Pilot, "TAXIAUTO 28L");
        Assert.Null(pilot.Ground.RunwayEntryBarNodeId);
        Assert.Equal(record, pilot.Ground.RejectedTakeoff);
    }

    /// <summary>A warp moves the aircraft away from the runway and the line it entered it by.</summary>
    [Theory]
    [InlineData("WARPG @D3")]
    [InlineData("WARP SFO 280 030 150")]
    public void AWarp_ForgetsTheLineItEnteredTheRunwayBy(string warp)
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = RollsFromTheBar(room, 0);
        Assert.NotNull(pilot.Ground.RunwayEntryBarNodeId);
        room.Send(Pilot, warp);

        Assert.Null(pilot.Ground.RunwayEntryBarNodeId);
    }

    /// <summary>Taxied up to the first line of 28R on its route to <paramref name="boundFor"/>, and held there.</summary>
    internal static AircraftState HoldsAtACrossingOf28R(SfoDepartureRoom room, string boundFor)
    {
        AircraftState pilot = room.Aircraft(Pilot);
        if (boundFor == "28L")
        {
            room.HoldShortAt(Pilot, Runway, LineNorthOf28R(room, "K"));
            room.Send(Pilot, "TAXIAUTO 28L");
        }
        else
        {
            // No taxi clearance gives a route over its own departure runway, so the far line is put on one that crosses there for another.
            room.Send(Pilot, "TAXIAUTO 19R");
            var far = new HoldShortPoint
            {
                NodeId = LineNorthOf28R(room, "E").Id,
                Reason = HoldShortReason.DestinationRunway,
                TargetName = Runway,
            };
            List<HoldShortPoint> points = pilot.Ground.AssignedTaxiRoute!.HoldShortPoints;
            points.RemoveAll(point => point.Reason == HoldShortReason.DestinationRunway);
            points.Add(far);
        }

        HoldShortPoint crossing = pilot.Ground.AssignedTaxiRoute!.HoldShortPoints.First(point =>
            (point.Reason == HoldShortReason.RunwayCrossing) && RunwayIdentifier.Parse(point.TargetName!).Contains(Runway)
        );
        SfoDepartureRoom.PutBefore(pilot, room.Layout.Nodes[crossing.NodeId], 5);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 60), $"never held: {pilot.Phases?.CurrentPhase?.Name}");
        return pilot;
    }

    private static GroundNode LineNorthOf28R(SfoDepartureRoom room, string taxiway)
    {
        RunwayInfo runway = SfoDepartureRoom.Runway(Runway);
        return room.Layout.Nodes.Values.Single(node =>
            RunwayOccupancy.IsBarOf(room.Layout, node.Id, runway)
            && node.Edges.Exists(edge => edge.TaxiwayName == taxiway)
            && (GeoMath.SignedCrossTrackDistanceNm(node.Position, GateTraffic.PointAlong(runway, 0), runway.TrueHeading) > 0)
        );
    }

    [Fact]
    public void ARunwaySpawnThatNeverTaxied_HasNoBar()
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = room.LineUpAt(Pilot, Runway, 500);
        room.Send(Pilot, Clearance);
        Assert.True(room.TickUntil(() => pilot.GroundSpeed >= 55, 60), "never rolled");
        GivesUp(room, pilot, byController: false);
        StopsAndReturnsTheHighestSpeedSeen(room, pilot);

        RejectedTakeoffRecord record = Assert.IsType<RejectedTakeoffRecord>(pilot.Ground.RejectedTakeoff);
        Assert.Null(record.DepartureBarNodeId);
        Assert.Equal(Runway, record.Runway);
    }

    [Fact]
    public void ARejectedOne_LeavesTheRunwayUncleared_AndAsksGroundForTaxiBack()
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = Rejected(room);
        pilot.Ground.LeftStudentFrequencyAtSeconds = 1;
        room.TickUntil(() => false, 200);

        Assert.Empty(room.Cleared);
        Assert.IsType<HoldingAfterExitPhase>(pilot.Phases?.CurrentPhase);
        Assert.False(RunwayOccupancy.IsOnPavement(pilot, SfoDepartureRoom.Runway(Runway)));
        Assert.Null(pilot.Ground.RejectedTakeoff);
        Assert.Null(pilot.Ground.LeftStudentFrequencyAtSeconds);
        PilotPendingRequest request = Assert.IsType<PilotPendingRequest>(pilot.PendingPilotRequest);
        Assert.True(request.IsOpen);
        Assert.Equal(PilotPendingRequestKind.Taxi, request.Kind);
        Assert.False(request.TaxiIn);
    }

    /// <summary>From 120 kt on the brakes are hot, which an RPO is told once; a solo room is told nothing.</summary>
    [Theory]
    [InlineData(120, false, "Takeoff rejected at 120 knots: brakes are hot")]
    [InlineData(131.6, false, "Takeoff rejected at 132 knots: brakes are hot")]
    [InlineData(119, false, null)]
    [InlineData(120, true, null)]
    public void GivenUpAtAHighSpeed_WarnsTheRpoOfHotBrakes(double peakKts, bool solo, string? warning)
    {
        if (Load() is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.SoloTrainingMode = solo;
        AircraftState pilot = RollsFromTheBar(room, 55);
        GivesUp(room, pilot, byController: true);
        Assert.True(room.TickUntil(() => (pilot.Phases?.CurrentPhase is RejectedTakeoffPhase) && (pilot.GroundSpeed < 40), 30), "never braked");
        RestoreWithPeak(room, peakKts);
        List<string> warnings = [];
        room.Engine.WarningEmitted += (_, line) => warnings.Add(line);
        pilot = room.Aircraft(Pilot);
        StopsAndReturnsTheHighestSpeedSeen(room, pilot);
        room.TickUntil(() => false, 5);

        Assert.Equal(peakKts, pilot.Ground.RejectedTakeoff?.PeakGroundSpeedKts);
        Assert.Equal(warning is null ? [] : [warning], warnings.Where(line => line.Contains("brakes", StringComparison.Ordinal)));
    }

    private static SfoDepartureRoom? Load()
    {
        var room = SfoDepartureRoom.Load(null);
        room?.Engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = true;
        return room;
    }

    private static ClearedForTakeoffCommand Said() =>
        CommandParser.ParseCompound(Clearance, null).Value!.Blocks.SelectMany(block => block.Commands).OfType<ClearedForTakeoffCommand>().Single();

    /// <summary>The pilot taxis to 28R by its bar at L, cleared for takeoff, and rolls at <paramref name="kts"/> or more.</summary>
    private static AircraftState RollsFromTheBar(SfoDepartureRoom room, double kts)
    {
        AircraftState pilot = room.TaxiVia(Pilot, "TAXI A L 28R", Clearance, 20);
        Assert.True(room.TickUntil(() => (pilot.Phases?.CurrentPhase is TakeoffPhase) && (pilot.GroundSpeed >= kts), 200), "never rolled");
        return pilot;
    }

    /// <summary>Has the roll given up now, for one lined up ahead or by a CTOC; returns the speed it was decided at.</summary>
    private static double GivesUp(SfoDepartureRoom room, AircraftState pilot, bool byController)
    {
        double decidedAtKts = pilot.GroundSpeed;
        if (byController)
        {
            room.Send(Pilot, "CTOC");
        }
        else
        {
            LineUpAhead(room, pilot);
            room.Engine.TickOneSecond();
        }

        Assert.Equal(!byController, Assert.IsType<RejectedTakeoffPhase>(pilot.Phases?.CurrentPhase).AutoTriggered);
        return decidedAtKts;
    }

    private static void LineUpAhead(SfoDepartureRoom room, AircraftState pilot) =>
        room.LineUpAt(Ahead, Runway, GateTraffic.AlongFt(pilot.Position, SfoDepartureRoom.Runway(Runway)) + 3500);

    private static double StopsAndReturnsTheHighestSpeedSeen(SfoDepartureRoom room, AircraftState pilot)
    {
        double seenKts = pilot.GroundSpeed;
        bool holds = room.TickUntil(
            () =>
            {
                seenKts = Math.Max(seenKts, pilot.GroundSpeed);
                return pilot.Phases?.CurrentPhase is HoldingInPositionPhase;
            },
            90
        );
        Assert.True(holds, "never stopped");
        return seenKts;
    }

    /// <summary>Rejected for one lined up ahead, which is gone from the runway again.</summary>
    private static AircraftState Rejected(SfoDepartureRoom room)
    {
        AircraftState pilot = RollsFromTheBar(room, 55);
        GivesUp(room, pilot, byController: false);
        StopsAndReturnsTheHighestSpeedSeen(room, pilot);
        room.HoldShortAt(Ahead, "1L", room.Bar("1L", 0));
        return pilot;
    }

    private static RejectedTakeoffRecord? RecordOf(bool restored)
    {
        if (Load() is not { } room)
        {
            return null;
        }

        AircraftState pilot = RollsFromTheBar(room, 55);
        double decidedAtKts = GivesUp(room, pilot, byController: false);
        Assert.True(
            room.TickUntil(() => (pilot.Phases?.CurrentPhase is RejectedTakeoffPhase) && (pilot.GroundSpeed < decidedAtKts - 10), 30),
            "never seen braking"
        );
        if (restored)
        {
            Restore(room);
            pilot = room.Aircraft(Pilot);
            Assert.IsType<RejectedTakeoffPhase>(pilot.Phases?.CurrentPhase);
        }

        StopsAndReturnsTheHighestSpeedSeen(room, pilot);
        if (restored)
        {
            Restore(room);
        }

        return Assert.IsType<RejectedTakeoffRecord>(room.Aircraft(Pilot).Ground.RejectedTakeoff);
    }

    private static void Restore(SfoDepartureRoom room) => RestoreFrom(room, Captured(room));

    /// <summary>Restores the room with the highest speed of the takeoff being given up set to <paramref name="peakKts"/>.</summary>
    private static void RestoreWithPeak(SfoDepartureRoom room, double peakKts)
    {
        var braking = (RejectedTakeoffPhaseDto)room.Aircraft(Pilot).Phases!.CurrentPhase!.ToSnapshot();
        RestoreFrom(room, Captured(room).Replace(JsonSerializer.Serialize(braking.PeakGroundSpeedKts), JsonSerializer.Serialize(peakKts)));
    }

    private static string Captured(SfoDepartureRoom room) => JsonSerializer.Serialize(room.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);

    private static void RestoreFrom(SfoDepartureRoom room, string json) =>
        room.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
}
