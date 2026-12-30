using System.Text.Json;
using Xunit;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>The path a line-up is said to take is the one it drives, and a restored one is said to take the same.</summary>
[Collection("NavDbMutator")]
public class LineUpPathTests(ITestOutputHelper output)
{
    private const double ToleranceFt = 5;

    [Theory]
    [InlineData("19L via V", "B738")]
    [InlineData("19L via V", "C172")]
    [InlineData("19L via C", "B738")]
    [InlineData("19L via C", "C172")]
    [InlineData("19L via F1", "B738")]
    [InlineData("19L via F1", "C172")]
    [InlineData("28R via E", "B738")]
    [InlineData("28R via E", "C172")]
    [InlineData("LGA 13 via P", "B738")]
    [InlineData("LGA 13 via P", "C172")]
    public void Points_AreTheOnesThePhaseDrives_AndTheSameAfterARestore(string name, string type)
    {
        TestVnasData.EnsureInitialized();
        var entry = RunwayEntry.Of(name);
        if (entry.Load() is not { } room)
        {
            return;
        }

        string callsign = entry.TaxiIn(room, type, 10).Callsign;
        Assert.True(
            room.TickUntil(() => room.Aircraft(callsign).Phases?.CurrentPhase is LineUpPhase { PlannedFrom: not null }, 60),
            "never lined up"
        );
        IReadOnlyList<LatLon> points = PlannedPoints(entry, room, callsign);
        Assert.True(points.Count > 2, "no path");

        int driven = 0;
        double worstFt = 0;
        while (room.Aircraft(callsign).Phases?.CurrentPhase is LineUpPhase)
        {
            worstFt = Math.Max(worstFt, OffFt(points, room.Aircraft(callsign).Position));
            if (++driven == 3)
            {
                string json = JsonSerializer.Serialize(room.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
                room.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
                Assert.Equal(points, PlannedPoints(entry, room, callsign));
            }

            Assert.True(driven < 200, "never finished its line-up");
            room.Engine.TickOneSecond();
        }

        output.WriteLine($"{name} {type}: {points.Count} points, {driven} s driven, at most {worstFt:F1} ft off");
        Assert.True(driven > 3, "gone before the restore");
        Assert.True(worstFt <= ToleranceFt, $"{worstFt:F1} ft off the path");
    }

    private static double OffFt(IReadOnlyList<LatLon> points, LatLon place) =>
        Enumerable.Range(1, points.Count - 1).Min(i => GeoMath.DistanceToSegmentFt(place, points[i - 1], points[i]));

    private static IReadOnlyList<LatLon> PlannedPoints(RunwayEntry entry, SfoDepartureRoom room, string callsign)
    {
        AircraftState aircraft = room.Aircraft(callsign);
        (LatLon position, TrueHeading heading) = Assert.IsType<LineUpPhase>(aircraft.Phases?.CurrentPhase).PlannedFrom!.Value;
        return LineUpPath.Points(entry.InputsFrom(room, aircraft, position, heading));
    }
}
