using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;
using static Yaat.Sim.Tests.Phases.TrafficSidePassE2ETests;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <c>KEEP L</c> and <c>KEEP R</c>: the words, the refusals with the pilot's reason, and the answer. Flown in the engine on real
/// navdata, on the converging pair of <see cref="Phases.TrafficSidePassE2ETests"/>.
/// </summary>
public class KeepOffWingCommandTests
{
    private const string Usage = "KEEP needs L or R, then an optional callsign";

    [Theory]
    [InlineData("KEEP L", WingSide.Left, null, "KEEP L", "Keep the traffic off the left wing")]
    [InlineData("KEEP R", WingSide.Right, null, "KEEP R", "Keep the traffic off the right wing")]
    [InlineData("KEEP L N123AB", WingSide.Left, "N123AB", "KEEP L N123AB", "Keep N123AB off the left wing")]
    [InlineData("keep right n123ab", WingSide.Right, "N123AB", "KEEP R N123AB", "Keep N123AB off the right wing")]
    [InlineData("Keep Left", WingSide.Left, null, "KEEP L", "Keep the traffic off the left wing")]
    public void Parses_AndDescribesItself(string text, WingSide side, string? callsign, string canonical, string natural)
    {
        ParsedCommand? command = CommandParser.Parse(text).Value;

        Assert.Equal(new KeepTrafficOffWingCommand(side, callsign), command);
        Assert.Equal(canonical, CommandDescriber.DescribeCommand(command!));
        Assert.Equal(natural, CommandDescriber.DescribeNatural(command!));
        Assert.Equal(command, CommandParser.Parse(canonical).Value);
    }

    [Theory]
    [InlineData("KEEP")]
    [InlineData("KEEP N123AB")]
    [InlineData("KEEP X N123AB")]
    [InlineData("KEEP L N123AB N456CD")]
    public void WithoutASide_IsRefusedWithTheUsage(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);

        Assert.False(parsed.IsSuccess);
        Assert.Contains(Usage, parsed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void IsAVfrCommand_ThatEndsByItself()
    {
        var command = new KeepTrafficOffWingCommand(WingSide.Left, null);

        Assert.True(VfrCommandPolicy.IsVfrOnly(command));
        Assert.False(CommandDescriber.InstallsIndefiniteHoldPhase(command));
    }

    [Theory]
    [InlineData("KEEP L", "keep the traffic off our left wing", "keep the traffic off the left wing")]
    [InlineData("KEEP R N436MS", "keep the traffic off our right wing", "keep N436MS off the right wing")]
    public void Readback_NamesTheTrafficToTheInstructorOnly(string text, string said, string rpo)
    {
        (_, AircraftState own) = Staged();

        PilotSpeechText readback = PilotResponder.BuildReadback(CommandParser.ParseCompound(text).Value!, own, ActiveRunways.Empty)!;

        Assert.Equal(said, readback.Terminal);
        Assert.StartsWith(said, readback.Tts, StringComparison.Ordinal);
        Assert.Equal(rpo, readback.TerminalForRpo);
    }

    /// <summary>The converging pair, the traffic reported in sight.</summary>
    private static (SimulationEngine Engine, AircraftState Own) Staged()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        own.Approach.HasReportedTrafficInSight = true;
        own.Approach.LastReportedTrafficCallsign = Traffic;
        return (engine, own);
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int s = 0; s < seconds; s++)
        {
            engine.TickOneSecond();
        }
    }

    /// <summary>Flies until the pass is over, 10 minutes at most.</summary>
    private static void FlyToTheEnd(SimulationEngine engine, AircraftState own)
    {
        for (int s = 0; (s < 600) && IsPassing(own); s++)
        {
            engine.TickOneSecond();
        }

        Assert.False(IsPassing(own), "the manoeuvre never ended");
    }

    private static IEnumerable<string> RouteOf(AircraftState aircraft) => aircraft.Targets.NavigationRoute.Select(t => t.Name);

    [Theory]
    [InlineData("KEEP L")]
    [InlineData("KEEP L " + Traffic)]
    public void Accepted_KeepsTheLastReportedTrafficOrTheNamedOne(string text)
    {
        (SimulationEngine engine, AircraftState own) = Staged();

        CommandResult result = engine.SendCommand(Own, text);

        Assert.Equal((true, $"Keep {Traffic} off the left wing"), (result.Success, result.Message));
        TrafficSidePassPhase pass = Assert.IsType<TrafficSidePassPhase>(own.Phases?.CurrentPhase);
        Assert.Equal((Traffic, WingSide.Left), (pass.TargetCallsign, pass.Side));
    }

    private static readonly Dictionary<string, Action<SimulationEngine, AircraftState>> SetUps = new()
    {
        ["not in sight"] = (_, own) => own.Approach.HasReportedTrafficInSight = false,
        ["never named"] = (_, own) => own.Approach.LastReportedTrafficCallsign = null,
        ["IFR"] = (_, own) => own.FlightPlan.FlightRules = "IFR",
        ["downwind"] = (_, own) => PutOnCircuit(own, Oak("28R"), PatternEntryLeg.Downwind),
        ["final"] = (_, own) => PutOnCircuit(own, Oak("28R"), PatternEntryLeg.Final),
        ["holding"] = (engine, _) => Assert.True(engine.SendCommand(Own, "HPPL").Success),
        ["following"] = (_, own) => PutIn(own, new VfrFollowPhase(Traffic, patternReturn: null)),
        ["short of the departure end"] = (_, own) => ClimbOut(own, pastThresholdNm: 0.3),
        ["runway heading, short of the departure end"] = (_, own) => ClimbOut(own, pastThresholdNm: 0.3, new RunwayHeadingDeparture()),
        ["held outside the Bravo"] = (_, own) =>
        {
            ClimbOut(own, pastThresholdNm: 3.0);
            own.Phases!.InsertHoldInFront(
                new AirspaceBoundaryHoldPhase
                {
                    AirspaceClass = AirspaceClass.Bravo,
                    Ident = "SFO",
                    NameText = "SFO",
                    ReferencePosition = new LatLon(37.6213, -122.3790),
                    OrbitDirection = TurnDirection.Left,
                    Mode = AirspaceHoldMode.Orbit,
                }
            );
        },
    };

    /// <summary>Climbing out of runway 28R, above the turn gate's altitude.</summary>
    private static void ClimbOut(AircraftState own, double pastThresholdNm) =>
        ClimbOut(own, pastThresholdNm, new FlyHeadingDeparture(new MagneticHeading(60), TurnDirection.Right));

    private static void ClimbOut(AircraftState own, double pastThresholdNm, DepartureInstruction departure)
    {
        own.Position = OffFinal(Oak("28R"), -pastThresholdNm, 0.0);
        own.Targets.NavigationRoute.Clear();
        StartClimbOut(own, departure, 5500);
    }

    [Theory]
    [InlineData("not in sight", "Traffic not in sight — issue RTIS first")]
    [InlineData("never named", "Unable, say traffic callsign")]
    [InlineData("IFR", "Unable, IFR")]
    [InlineData("downwind", "Unable, in the pattern")]
    [InlineData("final", "Unable, on final")]
    [InlineData("holding", "Unable, holding")]
    [InlineData("following", "Unable, following " + Traffic)]
    [InlineData("short of the departure end", "Unable, still on departure")]
    [InlineData("runway heading, short of the departure end", "Unable, still on departure")]
    [InlineData("held outside the Bravo", "Unable, holding outside the airspace")]
    public void Refused_WithTheReason_KeepsThePhase(string why, string expected)
    {
        (SimulationEngine engine, AircraftState own) = Staged();
        SetUps[why](engine, own);
        Assert.True(engine.SendCommand(Own, "AT COLLI CM 045").Success);
        Assert.True(engine.SendCommand(Own, "WAIT 300 CM 040").Success);
        CommandBlock[] queue = [.. own.Queue.Blocks];
        DeferredDispatch[] waiting = [.. own.DeferredDispatches];
        Assert.NotEmpty(queue);
        Assert.Single(waiting);
        PhaseList? phases = own.Phases;
        Phase? phase = phases?.CurrentPhase;
        (TrueHeading?, string) before = (own.Targets.TargetTrueHeading, string.Join(' ', RouteOf(own)));

        CommandResult result = engine.SendCommand(Own, "KEEP L");

        Assert.Equal((false, expected), (result.Success, result.Message));
        Assert.Same(phases, own.Phases);
        Assert.Same(phase, own.Phases?.CurrentPhase);
        Assert.Equal(before, (own.Targets.TargetTrueHeading, string.Join(' ', RouteOf(own))));
        Assert.Equal(queue, own.Queue.Blocks);
        Assert.Equal(waiting, own.DeferredDispatches);
    }

    /// <summary>Beside a takeoff clearance, too, the reason is the pilot's own, and the whole transmission is refused.</summary>
    [Fact]
    public void BesideATakeoffClearance_IsRefusedWithItsOwnReason()
    {
        AircraftState own = LinedUpAircraft.AtOak28R(Own);
        own.Approach.HasReportedTrafficInSight = true;
        Phase? phase = own.Phases?.CurrentPhase;

        CommandResult result = CommandDispatcher.DispatchCompound(
            CommandParser.ParseCompound($"CTO, KEEP L {Traffic}").Value!,
            own,
            TestDispatch.Context(new Random(42))
        );

        Assert.Equal((false, "Unable, on the ground"), (result.Success, result.Message));
        Assert.Same(phase, own.Phases?.CurrentPhase);
    }

    /// <summary>The traffic abeam on the left, drifting apart a little: keeping it off the right wing means crossing behind it.</summary>
    private static void PutTrafficAbeamLeft(SimulationEngine engine, AircraftState own)
    {
        AircraftState traffic = engine.FindAircraft(Traffic)!;
        traffic.Position = GeoMath.ProjectPoint(own.Position, own.TrueTrack - 90.0, 1.5);
        traffic.TrueHeading = own.TrueTrack - 1.0;
        traffic.TrueTrack = own.TrueTrack - 1.0;
    }

    /// <summary>A pass to the left under way, with a crossing speed on the next fix, then the traffic abeam on the left.</summary>
    private static (SimulationEngine Engine, AircraftState Own) InAPass()
    {
        (SimulationEngine engine, AircraftState own) = Staged();
        Assert.True(engine.SendCommand(Own, "SPD 110").Success);
        Assert.True(engine.SendCommand(Own, "CFIX FESIK A035 100").Success);
        Assert.True(engine.SendCommand(Own, "KEEP L").Success);
        Tick(engine, 10);
        PutTrafficAbeamLeft(engine, own);
        return (engine, own);
    }

    [Fact]
    public void SecondKeep_ReplacesTheFirst_AndGoesBackToTheFirstRoute()
    {
        (SimulationEngine engine, AircraftState own) = InAPass();
        InterruptedCourse first = ((TrafficSidePassPhase)own.Phases!.CurrentPhase!).Interrupted;
        string route = JsonSerializer.Serialize(first.Route.Select(t => t.ToSnapshot()));
        double? speed = own.Targets.AssignedSpeed;
        Assert.Contains(first.Route, NavigationCommandHandler.HasSpeedRevert);

        CommandResult result = engine.SendCommand(Own, "KEEP R");

        Assert.Equal((true, $"Keep {Traffic} off the right wing"), (result.Success, result.Message));
        Assert.Equal(WingSide.Right, ((TrafficSidePassPhase)own.Phases!.CurrentPhase!).Side);
        Assert.Equal(speed, own.Targets.AssignedSpeed);
        FlyToTheEnd(engine, own);
        Assert.Equal(["FESIK", "COLLI"], RouteOf(own));
        Assert.Equal(route, JsonSerializer.Serialize(own.Targets.NavigationRoute.Select(t => t.ToSnapshot())));
    }

    [Fact]
    public void SecondKeep_Refused_TheFirstGoesOn()
    {
        (SimulationEngine engine, AircraftState own) = Staged();
        Assert.True(engine.SendCommand(Own, "KEEP L").Success);
        Tick(engine, 10);
        Phase? first = own.Phases?.CurrentPhase;
        AircraftState traffic = engine.FindAircraft(Traffic)!;
        traffic.Position = GeoMath.ProjectPoint(own.Position, own.TrueTrack, 1.0);
        traffic.TrueTrack = own.TrueTrack.ToReciprocal();

        CommandResult result = engine.SendCommand(Own, "KEEP R");

        Assert.False(result.Success);
        Assert.StartsWith("Unable, ", result.Message, StringComparison.Ordinal);
        Assert.Same(first, own.Phases?.CurrentPhase);
        Assert.Equal(PhaseStatus.Active, first!.Status);
    }

    [Fact]
    public void AfterAWait_KeepsTheTrafficOff()
    {
        (SimulationEngine engine, AircraftState own) = Staged();

        Assert.True(engine.SendCommand(Own, "WAIT 10 KEEP L").Success);
        Tick(engine, 8);
        Assert.False(IsPassing(own));
        Tick(engine, 4);

        Assert.True(IsPassing(own));
    }

    [Fact]
    public void ACommandChainedBehindIt_WaitsForItsEnd()
    {
        (SimulationEngine engine, AircraftState own) = Staged();

        Assert.True(engine.SendCommand(Own, "KEEP L; DCT COLLI").Success);

        Assert.DoesNotContain(own.PendingWarnings, w => w.Contains("will not execute", StringComparison.Ordinal));
        Tick(engine, 10);
        Assert.True(IsPassing(own));
        FlyToTheEnd(engine, own);
        Tick(engine, 2);
        Assert.Equal(["COLLI"], RouteOf(own));
    }

    /// <summary>A snapshot taken after a second KEEP flies on second by second as the live run does, back to the first route.</summary>
    [Fact]
    public void RestoredAfterASecondKeep_FliesTheSame()
    {
        (SimulationEngine live, AircraftState own) = InAPass();
        Assert.True(live.SendCommand(Own, "KEEP R").Success);
        Tick(live, 3);
        Assert.True(IsPassing(own));
        string json = JsonSerializer.Serialize(live.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine engine = Engine(null);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState restored = engine.FindAircraft(Own)!;

        for (int s = 0; s < 240; s++)
        {
            live.TickOneSecond();
            engine.TickOneSecond();
            Assert.Equal((own.Position, own.TrueHeading, IsPassing(own)), (restored.Position, restored.TrueHeading, IsPassing(restored)));
        }

        Assert.Equal(RouteOf(own), RouteOf(restored));
    }
}
