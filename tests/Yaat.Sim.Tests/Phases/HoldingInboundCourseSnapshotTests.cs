using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// YAAT-920: the hold's inbound leg is a course-to-fix leg the physics flies from the route
/// (<see cref="NavigationTarget.InboundCourseTrueDeg"/>), so the course rides the snapshot: a rewind taken mid-leg flies
/// the same leg as the run it was taken from, and a snapshot written before the field restores the fix as a direct.
/// </summary>
public sealed class HoldingInboundCourseSnapshotTests
{
    private const int InboundSecondsBeforeCapture = 15;
    private const int SecondsAfterCapture = 20;
    private const double PositionToleranceDeg = 1e-9;
    private const double HeadingToleranceDeg = 1e-6;
    private const string CourseField = nameof(NavigationTargetDto.InboundCourseTrueDeg);

    public HoldingInboundCourseSnapshotTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void MidInboundLeg_Rewind_FliesTheSameLegAsTheLiveRun()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 290, Speed = 25 }] };
        AircraftState ac = HoldingInboundCourseTests.AddAirborne(
            engine,
            new HoldingInboundCourseTests.AirborneStart(HoldingInboundCourseTests.FixPosition(HoldingInboundCourseTests.Fix))
        );
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {HoldingInboundCourseTests.Fix} 184 1M R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        int inboundSeconds = 0;
        for (int second = 0; (second < 1_200) && (inboundSeconds < InboundSecondsBeforeCapture); second++)
        {
            engine.TickOneSecond();
            inboundSeconds += (phase.State == HoldingPatternPhase.HoldState.Inbound) ? 1 : 0;
        }

        Assert.Equal(InboundSecondsBeforeCapture, inboundSeconds);
        Assert.Equal(phase.InboundCourse, Assert.Single(ac.Targets.NavigationRoute).InboundCourseTrueDeg);
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        List<(LatLon Position, double Heading)> live = Fly(engine, ac.Callsign);

        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        List<(LatLon Position, double Heading)> replay = Fly(engine, ac.Callsign);

        for (int i = 0; i < SecondsAfterCapture; i++)
        {
            Assert.True(
                (Math.Abs(live[i].Position.Lat - replay[i].Position.Lat) <= PositionToleranceDeg)
                    && (Math.Abs(live[i].Position.Lon - replay[i].Position.Lon) <= PositionToleranceDeg)
                    && (Math.Abs(live[i].Heading - replay[i].Heading) <= HeadingToleranceDeg),
                $"second {i + 1} after the rewind: live {live[i]}, replay {replay[i]}"
            );
        }
    }

    [Fact]
    public void NavigationTargetDto_WithInboundCourse_RoundTrips()
    {
        var leg = new NavigationTarget
        {
            Name = HoldingInboundCourseTests.Fix,
            Position = HoldingInboundCourseTests.FixPosition(HoldingInboundCourseTests.Fix),
            InboundCourseTrueDeg = 197.5,
        };

        string json = JsonSerializer.Serialize(leg.ToSnapshot());
        Assert.Contains(CourseField, json);
        NavigationTargetDto read = JsonSerializer.Deserialize<NavigationTargetDto>(json)!;
        Assert.Equal(197.5, NavigationTarget.FromSnapshot(read).InboundCourseTrueDeg);
    }

    [Fact]
    public void NavigationTargetDto_OlderSnapshotWithoutInboundCourse_RestoresADirect()
    {
        var leg = new NavigationTarget
        {
            Name = HoldingInboundCourseTests.Fix,
            Position = HoldingInboundCourseTests.FixPosition(HoldingInboundCourseTests.Fix),
            InboundCourseTrueDeg = 197.5,
        };
        JsonObject older = JsonNode.Parse(JsonSerializer.Serialize(leg.ToSnapshot()))!.AsObject();
        older.Remove(CourseField);

        NavigationTargetDto read = older.Deserialize<NavigationTargetDto>()!;
        Assert.Null(NavigationTarget.FromSnapshot(read).InboundCourseTrueDeg);

        // A direct writes no course, so a snapshot of a route with none is unchanged from one written before the field.
        var direct = new NavigationTarget
        {
            Name = HoldingInboundCourseTests.Fix,
            Position = HoldingInboundCourseTests.FixPosition(HoldingInboundCourseTests.Fix),
        };
        Assert.DoesNotContain(CourseField, JsonSerializer.Serialize(direct.ToSnapshot()));
    }

    private static List<(LatLon Position, double Heading)> Fly(SimulationEngine engine, string callsign)
    {
        var track = new List<(LatLon Position, double Heading)>();
        for (int i = 0; i < SecondsAfterCapture; i++)
        {
            engine.TickOneSecond();
            AircraftState ac = engine.World.FindAircraft(callsign)!;
            track.Add((ac.Position, ac.TrueHeading.Degrees));
        }

        return track;
    }
}
