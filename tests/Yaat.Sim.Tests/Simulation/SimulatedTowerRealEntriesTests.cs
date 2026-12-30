using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The simulated tower between a runway spawn that waits for its clearance and one that taxis in ahead of it with a stored takeoff clearance, on
/// real entries, slanted ones among them: who goes first depends on the room beside the way in, and neither stops the other.
/// </summary>
[Collection("NavDbMutator")]
public class SimulatedTowerRealEntriesTests(ITestOutputHelper output)
{
    /// <summary>How far the waiting one stands from the last place that leaves the other room to line up, before it or past it.</summary>
    private const double MarginFt = 5;

    public static TheoryData<string, string, string, bool> Rows(string entries)
    {
        var rows = new TheoryData<string, string, string, bool>();
        foreach (string entry in entries.Split(','))
        {
            foreach (bool rejects in new[] { true, false })
            {
                rows.Add(entry, "B738", "B738", rejects);
                rows.Add(entry, "C172", "B738", rejects);
                rows.Add(entry, "B738", "C172", rejects);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Rows), "19L via V,19L via C,19L via F1,28R via E")]
    public void WithJustTheRoom_TheOneTaxiingInGoesFirst(string entry, string type, string waitingType, bool rejects) =>
        BothTakeOff(new Pair(entry, type, waitingType, rejects), MarginFt);

    [Theory]
    [MemberData(nameof(Rows), "19L via V,19L via C,19L via F1,28R via E")]
    public void WithoutTheRoom_TheWaitingOneGoesFirst(string entry, string type, string waitingType, bool rejects) =>
        BothTakeOff(new Pair(entry, type, waitingType, rejects), -MarginFt);

    /// <summary>At the runway end itself, abeam a slanted entry that comes back towards it.</summary>
    [Theory]
    [MemberData(nameof(Rows), "LGA 13 via P")]
    public void AtTheRunwayEnd_TheWaitingOneGoesFirst(string entry, string type, string waitingType, bool rejects) =>
        BothTakeOff(new Pair(entry, type, waitingType, rejects), null);

    private sealed record Pair(string Entry, string Type, string WaitingType, bool Rejects)
    {
        public double NeededFt =>
            ((AircraftFootprint.ResolveWingspanFt(Type) + AircraftFootprint.ResolveWingspanFt(WaitingType)) / 2) + GroundOutlineSweep.WingtipBufferFt;
    }

    /// <summary>Runs the pair, the waiting one at the runway end or <paramref name="marginFt"/> before the last place that leaves room.</summary>
    private void BothTakeOff(Pair pair, double? marginFt)
    {
        TestVnasData.EnsureInitialized();
        var entry = RunwayEntry.Of(pair.Entry);
        if (entry.Load() is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = pair.Rejects;
        RunwayInfo runway = room.RunwayHere(entry.Designator);
        AircraftState other = entry.TaxiIn(room, pair.Type, 10);
        room.Aircraft("SWA300").AircraftType = pair.WaitingType;
        AircraftState waiting = room.LineUpAt("SWA300", entry.Designator, 0);
        double alongFt = marginFt is { } margin ? entry.LastPlaceWithRoomFt(room, other, waiting) - margin : 0;
        waiting.Position = GateTraffic.PointAlong(runway, alongFt);
        SfoDepartureRoom.MakeDue(waiting, room.Now, released: true);

        double barFt = GateTraffic.AlongFt(room.DepartureBarOf(other).Position, runway);
        double closestFt = double.MaxValue;
        string? clearedInto = null;
        string? first = null;
        bool wentUp = room.TickUntil(
            () =>
            {
                bool moves = other.IsOnGround && (other.GroundSpeed > 0);
                double apartFt = GeoMath.DistanceNm(other.Position, waiting.Position) * GeoMath.FeetPerNm;
                closestFt = (moves && waiting.IsOnGround) ? Math.Min(closestFt, apartFt) : closestFt;
                bool ahead = GateTraffic.AlongFt(other.Position, runway) > GateTraffic.AlongFt(waiting.Position, runway);
                if ((first is null) && (room.Cleared.Count > 0) && moves && ahead && RunwayOccupancy.IsOnPavement(other, runway))
                {
                    clearedInto = $"cleared with the other {apartFt:F0} ft ahead at {other.GroundSpeed:F0} kt";
                }

                first ??= !other.IsOnGround ? other.Callsign : ((room.Cleared.Count > 0) ? waiting.Callsign : null);
                return !other.IsOnGround && !waiting.IsOnGround;
            },
            400
        );
        string state =
            $"{other.Callsign} {other.Phases?.CurrentPhase?.Name} {other.GroundSpeed:F0} kt, "
            + $"{waiting.Callsign} {waiting.Phases?.CurrentPhase?.Name}, "
            + $"first {first}, closest {closestFt:F0} of {pair.NeededFt:F0} ft, waits for: {room.ReasonToWait(waiting, entry.Designator)}";
        output.WriteLine($"{pair} at {alongFt:F0} ft, bar at {barFt:F0} ft: {state}");

        Assert.Null(clearedInto);
        Assert.True(wentUp, $"not both took off: {state}");
        Assert.True(closestFt >= pair.NeededFt, $"too close: {state}");
        Assert.Equal(marginFt > 0 ? other.Callsign : waiting.Callsign, first);
    }
}
