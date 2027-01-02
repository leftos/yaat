using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;
using static Yaat.Sim.Tests.Phases.TrafficSidePassE2ETests;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <c>KEEP</c> beside another command in one block. A heading or a direct is where the aircraft goes back to after the pass,
/// whichever is typed first, and a refusal leaves everything as it was. Flown in the engine on real navdata: a VFR C172 east of
/// OAK on a heading of 270, which leads to OAK, and traffic converging on it from the right.
/// </summary>
public class KeepOffWingBlockTests
{
    private const double AltitudeFt = 3500.0;
    private const double Ias = 110.0;
    private const double ToMeetingNm = 3.5;

    private static (SimulationEngine Engine, AircraftState Own) Westbound()
    {
        SimulationEngine engine = Engine(null);
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("OAK")!.Value;
        var oak = new LatLon(lat, lon);
        AircraftState own = MakeVfr(Own, oak, new TrueHeading(270.0), AltitudeFt, Ias);
        TrueHeading course = new MagneticHeading(270).ToTrue(own.Declination);
        own.Position = GeoMath.ProjectPoint(oak, course.ToReciprocal(), 15.0);
        own.TrueHeading = course;
        own.TrueTrack = course;
        own.Targets.AssignedAltitude = AltitudeFt;
        engine.World.AddAircraft(own);
        LatLon meeting = GeoMath.ProjectPoint(own.Position, course, ToMeetingNm);
        TrueHeading crossing = course - 90.0;
        engine.World.AddAircraft(MakeVfr(Traffic, GeoMath.ProjectPoint(meeting, crossing.ToReciprocal(), ToMeetingNm), crossing, AltitudeFt, Ias));
        Send(engine, $"RTISF {Traffic}");
        return (engine, own);
    }

    private static void Send(SimulationEngine engine, string text)
    {
        CommandResult result = engine.SendCommand(Own, text);
        Assert.True(result.Success, $"{text}: {result.Message}");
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
        Assert.True(IsPassing(own));
        for (int s = 0; (s < 600) && IsPassing(own); s++)
        {
            engine.TickOneSecond();
        }

        Assert.False(IsPassing(own), "the manoeuvre never ended");
    }

    private static readonly Dictionary<string, Action<SimulationEngine, AircraftState>> Before = new()
    {
        ["a hold"] = (engine, _) => Send(engine, "HPPL"),
        ["a held downwind"] = (_, own) =>
        {
            PutOnCircuit(own, Oak("28R"), PatternEntryLeg.Downwind);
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

    [Theory]
    [InlineData("a hold", "FH 270, KEEP L")]
    [InlineData("a hold", "KEEP L, FH 270")]
    [InlineData("a hold", "KEEP L, CM 036, FH 270")]
    [InlineData("a held downwind", "FH 270, KEEP L")]
    public void AHeading_IsWhatItGoesBackTo(string from, string text)
    {
        (SimulationEngine engine, AircraftState own) = Westbound();
        Before[from](engine, own);

        Send(engine, text);

        FlyToTheEnd(engine, own);
        Tick(engine, 40);
        Assert.Null(own.Phases?.CurrentPhase);
        Assert.Equal(new MagneticHeading(270), own.Targets.AssignedMagneticHeading);
        Assert.Empty(own.Targets.NavigationRoute);
        Assert.InRange(own.MagneticHeading.AbsAngleTo(new MagneticHeading(270)), 0.0, 1.0);
    }

    [Theory]
    [InlineData("KEEP L, DCT OAK")]
    [InlineData("DCT OAK, KEEP L")]
    public void ADirect_IsWhereItGoesAfterThePass(string text)
    {
        (SimulationEngine engine, AircraftState own) = Westbound();
        Send(engine, "HPPL");

        Send(engine, text);

        FlyToTheEnd(engine, own);
        Assert.Equal(["OAK"], own.Targets.NavigationRoute.Select(t => t.Name));
    }

    /// <summary>A crossing puts its fix on the route and ends the phase, as a direct does: the pass is flown, then the fix.</summary>
    [Theory]
    [InlineData("KEEP L, CFIX FESIK 035")]
    [InlineData("CFIX FESIK 035, KEEP L")]
    public void ACrossing_IsWhereItGoesAfterThePass(string text)
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        Send(engine, $"RTISF {Traffic}");
        Send(engine, "HPPL");

        Send(engine, text);

        FlyToTheEnd(engine, own);
        NavigationTarget next = own.Targets.NavigationRoute[0];
        Assert.Equal(("FESIK", 3500), (next.Name, next.AltitudeRestriction?.Altitude1Ft));
    }

    /// <summary>Behind a condition met during a pass, the heading takes the place of the course the first pass goes back to.</summary>
    [Fact]
    public void AHeadingBehindACondition_DuringAPass_IsWhatItGoesBackTo()
    {
        (SimulationEngine engine, AircraftState own) = Westbound();
        Send(engine, "DCT OAK");
        Send(engine, "KEEP L");
        Send(engine, "LV 036 FH 270, KEEP L");
        Send(engine, "CM 040");
        Phase? first = own.Phases?.CurrentPhase;
        for (int s = 0; (s < 60) && ReferenceEquals(first, own.Phases?.CurrentPhase); s++)
        {
            engine.TickOneSecond();
        }

        FlyToTheEnd(engine, own);

        Assert.Equal(new MagneticHeading(270), own.Targets.AssignedMagneticHeading);
        Assert.Empty(own.Targets.NavigationRoute);
    }

    /// <summary>A pass to the left under way, with <paramref name="text"/> given behind a condition that is then met.</summary>
    private static (SimulationEngine Engine, AircraftState Own, Phase Pass) FiredDuringAPass(string text)
    {
        (SimulationEngine engine, AircraftState own) = Westbound();
        Send(engine, "DCT OAK");
        Send(engine, "KEEP L");
        Phase pass = own.Phases!.CurrentPhase!;
        Send(engine, $"LV 036 {text}");
        Send(engine, "CM 040");
        for (int s = 0; (s < 60) && (own.Altitude < 3600.0); s++)
        {
            engine.TickOneSecond();
        }

        Tick(engine, 2);
        return (engine, own, pass);
    }

    [Theory]
    [InlineData("FH 360")]
    [InlineData("CM 045, FH 360")]
    public void AHeadingFiredByACondition_EndsThePass_AndIsFlown(string text)
    {
        (SimulationEngine engine, AircraftState own, _) = FiredDuringAPass(text);

        Assert.False(IsPassing(own), "the pass flies on over the heading");
        Tick(engine, 60);
        Assert.Empty(own.Targets.NavigationRoute);
        Assert.InRange(own.MagneticHeading.AbsAngleTo(new MagneticHeading(360)), 0.0, 1.0);
    }

    [Fact]
    public void ADirectFiredByACondition_EndsThePass_AndIsFlown()
    {
        (_, AircraftState own, _) = FiredDuringAPass("DCT FESIK");

        Assert.False(IsPassing(own), "the pass flies on over the direct");
        Assert.Equal(["FESIK"], own.Targets.NavigationRoute.Select(t => t.Name));
    }

    /// <summary>What was to follow the pass would take the place of the heading at once: it goes, and its altitude stays.</summary>
    [Fact]
    public void AHeadingFiredByACondition_DropsTheLateralCommandsQueuedBehindThePass()
    {
        (SimulationEngine engine, AircraftState own) = Westbound();
        Send(engine, "KEEP L; DCT COLLI");
        Send(engine, "LV 036 FH 360");
        Send(engine, "CM 040");
        List<string> warnings = [];
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);

        for (int s = 0; (s < 60) && (own.Altitude < 3600.0); s++)
        {
            engine.TickOneSecond();
        }

        Tick(engine, 60);

        Assert.False(IsPassing(own));
        Assert.Empty(own.Targets.NavigationRoute);
        Assert.InRange(own.MagneticHeading.AbsAngleTo(new MagneticHeading(360)), 0.0, 1.0);
        Assert.Contains(warnings, w => w.EndsWith("(lost: DCT COLLI)", StringComparison.Ordinal));
    }

    /// <summary>The heading a DEPART queued for its fix goes too, when a fired heading ends the pass.</summary>
    [Fact]
    public void AHeadingFiredByACondition_DropsTheHeadingADepartQueued()
    {
        (SimulationEngine engine, AircraftState own) = Westbound();
        Send(engine, "DCT OAK");
        Send(engine, "DEPART OAK 270, KEEP L");
        Send(engine, "LV 036 FH 360");
        Send(engine, "CM 040");

        for (int s = 0; (s < 60) && (own.Altitude < 3600.0); s++)
        {
            engine.TickOneSecond();
        }

        Tick(engine, 60);

        Assert.False(IsPassing(own));
        Assert.DoesNotContain(own.Queue.Blocks, b => !b.IsApplied);
        Assert.InRange(own.MagneticHeading.AbsAngleTo(new MagneticHeading(360)), 0.0, 1.0);
    }

    /// <summary>A refusal leaves the pass under way: the traffic the FOLLOW names was never reported.</summary>
    [Theory]
    [InlineData("SQ 4321")]
    [InlineData("CM 045")]
    [InlineData("FOLLOW N9")]
    public void FiredByACondition_LeavesThePass(string text)
    {
        (_, AircraftState own, Phase pass) = FiredDuringAPass(text);

        Assert.Same(pass, own.Phases?.CurrentPhase);
        Assert.Equal(PhaseStatus.Active, pass.Status);
        Assert.DoesNotContain(own.Queue.Blocks, b => !b.IsApplied);
    }

    /// <summary>
    /// On the way to FESIK the traffic passes behind, and can be kept off the right wing; on a heading of 270 it is met head-on.
    /// The refusal leaves the first pass, its route, the queue and the wait.
    /// </summary>
    [Fact]
    public void RefusedDuringAPass_LeavesEverythingAsItWas()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        Send(engine, $"RTISF {Traffic}");
        Send(engine, "KEEP L");
        Tick(engine, 10);
        PutTrafficHeadOn(engine, own, new MagneticHeading(270).ToTrue(own.Declination));

        AssertRefusedInThePass(engine, own, "FH 270, KEEP R", ["FESIK", "COLLI"]);
    }

    /// <summary>
    /// The same with a crossing: the traffic passes behind on the way to FESIK and is met nearly head-on on the way to PYE.
    /// </summary>
    [Fact]
    public void ACrossingRefusedDuringAPass_LeavesEverythingAsItWas()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        Send(engine, $"RTISF {Traffic}");
        Send(engine, "KEEP L");
        Tick(engine, 10);
        PutTrafficHeadOn(engine, own, new MagneticHeading(270).ToTrue(own.Declination));

        AssertRefusedInThePass(engine, own, "CFIX PYE 035, KEEP R", ["FESIK", "COLLI"]);
    }

    private static void PutTrafficHeadOn(SimulationEngine engine, AircraftState own, TrueHeading course)
    {
        AircraftState traffic = engine.FindAircraft(Traffic)!;
        traffic.Position = GeoMath.ProjectPoint(own.Position, course, 2.0);
        traffic.TrueHeading = course.ToReciprocal();
        traffic.TrueTrack = course.ToReciprocal();
    }

    private static void AssertRefusedInThePass(SimulationEngine engine, AircraftState own, string text, string[] route)
    {
        Send(engine, $"AT {route[^1]} CM 045");
        Send(engine, "WAIT 300 FH 090");
        var pass = (TrafficSidePassPhase)own.Phases!.CurrentPhase!;
        CommandBlock[] queue = [.. own.Queue.Blocks];
        DeferredDispatch waiting = Assert.Single(own.DeferredDispatches);
        string before = JsonSerializer.Serialize(own.ToSnapshot(), RecordingJsonOptions.Default);

        CommandResult result = engine.SendCommand(Own, text);

        Assert.False(result.Success, result.Message);
        Assert.StartsWith("Unable, ", result.Message, StringComparison.Ordinal);
        Assert.Same(pass, own.Phases?.CurrentPhase);
        Assert.Equal(route, pass.Interrupted.Route.Select(t => t.Name));
        Assert.NotEmpty(queue);
        Assert.Equal(queue, own.Queue.Blocks);
        Assert.Same(waiting, Assert.Single(own.DeferredDispatches));
        Assert.Equal(before, JsonSerializer.Serialize(own.ToSnapshot(), RecordingJsonOptions.Default));
        Send(engine, "KEEP R");
    }

    [Theory]
    [InlineData("KEEP L, FOLLOW " + Traffic, "Unable, following " + Traffic)]
    [InlineData("KEEP L, HPPL", "Unable, holding")]
    [InlineData("KEEP L, ERD 28R", "Unable, in the pattern")]
    public void BesideACommandWithAPhaseOfItsOwn_IsRefusedWhole(string text, string expected)
    {
        (SimulationEngine engine, AircraftState own) = Westbound();
        Send(engine, "KEEP L");
        Tick(engine, 5);
        string before = JsonSerializer.Serialize(own.ToSnapshot(), RecordingJsonOptions.Default);

        CommandResult result = engine.SendCommand(Own, text);

        Assert.Equal((false, expected), (result.Success, result.Message));
        Assert.Equal(before, JsonSerializer.Serialize(own.ToSnapshot(), RecordingJsonOptions.Default));
    }

    /// <summary>
    /// Cleared on a right turn to 060 off runway 28R, the aircraft flies back past the departure end while it still climbs: its
    /// departure turn is made, so it is no longer on departure.
    /// </summary>
    [Fact]
    public void TurnedBackPastTheDepartureEnd_StillClimbing_IsTaken()
    {
        SimulationEngine engine = Engine(null);
        RunwayInfo runway = Oak("28R");
        AircraftState own = MakeVfr(Own, OffFinal(runway, -1.5, 0.0), runway.TrueHeading, 300.0, 75.0);
        engine.World.AddAircraft(own);
        engine.TickOneSecond();
        StartClimbOut(own, new FlyHeadingDeparture(new MagneticHeading(60), TurnDirection.Right), 5500);
        var climb = (InitialClimbPhase)own.Phases!.CurrentPhase!;
        bool reached = false;
        for (int s = 0; (s < 600) && !(reached && !climb.TurnGateReached(own)); s++)
        {
            reached |= climb.TurnGateReached(own);
            engine.TickOneSecond();
        }

        Assert.True(reached && !climb.TurnGateReached(own), "never flew back past the departure end");
        Assert.Same(climb, own.Phases?.CurrentPhase);
        AddCrossingTraffic(engine, own, own.TrueTrack);

        Send(engine, "KEEP L");

        Assert.True(IsPassing(own));
    }

    /// <summary>Traffic that meets <paramref name="own"/> from the right on its way along <paramref name="course"/>, in sight.</summary>
    private static void AddCrossingTraffic(SimulationEngine engine, AircraftState own, TrueHeading course)
    {
        LatLon meeting = GeoMath.ProjectPoint(own.Position, course, ToMeetingNm);
        TrueHeading crossing = course - 90.0;
        LatLon start = GeoMath.ProjectPoint(meeting, crossing.ToReciprocal(), ToMeetingNm);
        engine.World.AddAircraft(MakeVfr(Traffic, start, crossing, own.Altitude, own.IndicatedAirspeed));
        Send(engine, $"RTISF {Traffic}");
    }

    private static readonly Dictionary<string, DepartureInstruction> Straight = new()
    {
        ["plain"] = new DefaultDeparture(),
        ["runway heading"] = new RunwayHeadingDeparture(),
    };

    /// <summary>
    /// A departure with no turn of its own, above the gate's altitude and short of the departure end: still on departure until a
    /// vector turns it off, and a snapshot remembers the vector. One without that mark reads as never vectored.
    /// </summary>
    [Theory]
    [InlineData("plain")]
    [InlineData("runway heading")]
    public void VectoredOffAStraightDeparture_ShortOfTheDepartureEnd_IsTaken(string departure)
    {
        SimulationEngine live = Engine(null);
        AircraftState own = MakeVfr(Own, OffFinal(Oak("28R"), -0.3, 0.0), Oak("28R").TrueHeading, 2000.0, 90.0);
        live.World.AddAircraft(own);
        StartClimbOut(own, Straight[departure], 5500);
        AddCrossingTraffic(live, own, new MagneticHeading(90).ToTrue(own.Declination));
        Assert.Equal("Unable, still on departure", live.SendCommand(Own, "KEEP L").Message);

        Send(live, "FH 090");

        string json = JsonSerializer.Serialize(live.CaptureSnapshot(), RecordingJsonOptions.Default);
        string unmarked = json.Replace("\"VectoredOffDeparture\":true", "\"VectoredOffDeparture\":null", StringComparison.Ordinal);
        Assert.NotEqual(json, unmarked);
        Assert.Equal("Unable, still on departure", Restored(unmarked).SendCommand(Own, "KEEP L").Message);
        Send(Restored(json), "KEEP L");
        Send(live, "KEEP L");
        Assert.True(IsPassing(own));
    }

    private static SimulationEngine Restored(string json)
    {
        SimulationEngine engine = Engine(null);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        return engine;
    }
}
