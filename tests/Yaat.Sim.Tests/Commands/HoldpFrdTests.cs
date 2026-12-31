using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Phases;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// HOLDP at a full fix-radial-distance: the hold is flown at the point the other commands resolve it to, a name the navigation
/// data carries is always that fix, and what is no full fix-radial-distance is refused in the words the other commands use.
/// </summary>
public class HoldpFrdTests
{
    private const string Frd = "OAK106035";

    /// <summary>The context the server and the client's own check parse a typed command in: the one that asks what a navaid gives.</summary>
    private static readonly FixResolutionContext Typed = FixResolutionContext.None with { ChecksNavaidCapability = true };

    public HoldpFrdTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void Send_HoldsAtTheResolvedPoint()
    {
        (SimulationEngine _, AircraftState ac) = Holding();

        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        AssertAtThePoint(phase);
        Assert.Equal(TurnDirection.Right, phase.Direction);
        Assert.Equal(1.0, phase.LegLength);
        Assert.True(phase.IsMinuteBased);
    }

    [Fact]
    public void Snapshot_TakenInTheHold_RestoresIt()
    {
        (SimulationEngine engine, AircraftState ac) = Holding();
        engine.TickOneSecond();
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        Assert.True(engine.SendCommand(ac.Callsign, "FH 090").Success);
        engine.TickOneSecond();

        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);

        AircraftState restored = Assert.IsType<AircraftState>(engine.World.FindAircraft(ac.Callsign));
        AssertAtThePoint(Assert.IsType<HoldingPatternPhase>(restored.Phases?.CurrentPhase));
    }

    /// <summary>A queued hold resolves its point when the block fires, in a dispatch of its own.</summary>
    [Theory]
    [InlineData("WAIT 30 HOLDP OAK106035 286 1M R")]
    [InlineData("AT SUNOL HOLDP OAK106035 286 1M R")]
    public void Queued_HoldsAtTheResolvedPoint(string command)
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        AircraftState ac = HoldingInboundCourseTests.AddAirborne(
            engine,
            new HoldingInboundCourseTests.AirborneStart(HoldingInboundCourseTests.FixPosition("SUNOL"), DistanceNm: 5)
        );
        CommandResult direct = engine.SendCommand(ac.Callsign, "DCT SUNOL");
        Assert.True(direct.Success, direct.Message);
        CommandResult queued = engine.SendCommand(ac.Callsign, command);
        Assert.True(queued.Success, queued.Message);
        Assert.IsNotType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        for (int second = 0; (second < 600) && (ac.Phases?.CurrentPhase is not HoldingPatternPhase); second++)
        {
            engine.TickOneSecond();
        }

        AssertAtThePoint(Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase));
    }

    [Fact]
    public void Replay_OfARecordedHold_HoldsAtTheResolvedPoint()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        AircraftState ac = HoldingInboundCourseTests.AddAirborne(
            engine,
            new HoldingInboundCourseTests.AirborneStart(HoldingInboundCourseTests.FixPosition(HoldingInboundCourseTests.Fix))
        );
        var recorded = new RecordedCommand(0, ac.Callsign, $"HOLDP {Frd} 286 1M R", "", SimulationEngine.LocalConnectionId) { Accepted = true };
        string json = JsonSerializer.Serialize<RecordedAction>(recorded, RecordingJsonOptions.Default);
        RecordedCommand record = Assert.IsType<RecordedCommand>(JsonSerializer.Deserialize<RecordedAction>(json, RecordingJsonOptions.Default));

        CommandResult replayed = engine.Actions.Apply(record).Result;

        Assert.True(replayed.Success, replayed.Message);
        AssertAtThePoint(Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase));
    }

    /// <summary>A replay parses the canonical text again, so it must make the same command.</summary>
    [Theory]
    [InlineData("HOLDP OAK106035 286 1M R")]
    [InlineData("HOLDP OAK106035 286 10 L EFC +15")]
    public void Canonical_ParsesBackToTheSameCommand(string text)
    {
        HoldingPatternCommand hold = Parsed(text);

        string canonical = CommandDescriber.DescribeCommand(hold);

        Assert.Equal(text, canonical);
        Assert.Equal(hold, Parsed(canonical));
    }

    [Theory]
    [InlineData("ZZQQX106035", "fix 'ZZQQX106035' not found")]
    [InlineData("OAK106", "fix 'OAK106' not found")]
    [InlineData("106035", "fix '106035' not found")]
    [InlineData("OAK1060350", "fix 'OAK1060350' not found")]
    [InlineData("VCV090010", "VCV is a VOR without DME and cannot define a fix-radial-distance")]
    [InlineData("WVI090010", "WVI is a DME and cannot define a fix-radial-distance")]
    [InlineData("CEP090010", "CEP is an NDB and cannot define a fix-radial-distance")]
    public void Parse_RefusesWhatIsNoFullFrd(string point, string refusal)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound($"HOLDP {point} 286 1M R", ctx: Typed);

        Assert.False(parsed.IsSuccess);
        Assert.Contains(refusal, parsed.Reason);
    }

    /// <summary>The navigation data names adapted fixes like a fix-radial-distance; one of those is held at where it is itself.</summary>
    [Fact]
    public void Parse_AFixNamedLikeAnFrd_IsTheFix()
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        (double Lat, double Lon) oak = Assert.IsType<(double Lat, double Lon)>(navDb.GetFixPosition("OAK"));
        string name = navDb.FixesNear(new LatLon(oak.Lat, oak.Lon), "OAK").Select(fix => fix.Name).First(FrdResolver.IsFrdIdentifier);

        HoldingPatternCommand hold = Parsed($"HOLDP {name} 286 1M R");

        Assert.Equal(navDb.GetFixPosition(name), (hold.FixLat, hold.FixLon));
    }

    private static HoldingPatternCommand Parsed(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return Assert.IsType<HoldingPatternCommand>(parsed.Value);
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) Holding()
    {
        Assert.Null(NavigationDatabase.Instance.GetFixPosition(Frd));
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        AircraftState ac = HoldingInboundCourseTests.AddAirborne(
            engine,
            new HoldingInboundCourseTests.AirborneStart(HoldingInboundCourseTests.FixPosition(HoldingInboundCourseTests.Fix))
        );
        CommandResult result = engine.SendCommand(ac.Callsign, $"HOLDP {Frd} 286 1M R");
        Assert.True(result.Success, result.Message);
        return (engine, ac);
    }

    private static void AssertAtThePoint(HoldingPatternPhase phase)
    {
        LatLon point = Assert.IsType<LatLon>(FrdResolver.Resolve(Frd, NavigationDatabase.Instance));
        Assert.Equal(Frd, phase.FixName);
        Assert.Equal(point, new LatLon(phase.FixLat, phase.FixLon));
    }
}
