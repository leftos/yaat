using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// "Keep traffic off your left wing" flown in the engine on real navdata: a VFR C172 north-east of OAK at 3,500 ft on its way
/// to FESIK and COLLI meets another converging on it at the same height, passes it on the named side and goes back on its way.
/// </summary>
public class TrafficSidePassE2ETests(ITestOutputHelper output)
{
    private const string Own = "N172YT";
    private const string Traffic = "N436MS";
    private const double AltitudeFt = 3500.0;
    private const double Ias = 110.0;
    private const double ToFixNm = 10.0;
    private const double ToMeetingNm = 3.5;

    private static LatLon Fix(string name)
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(name)!.Value;
        return new LatLon(lat, lon);
    }

    private static NavigationTarget Target(string name) => new() { Name = name, Position = Fix(name) };

    private static TrueHeading Course() => new(GeoMath.BearingTo(Fix("OAK"), Fix("FESIK")));

    private static SimulationEngine Engine(double? windFromDeg)
    {
        TestVnasData.EnsureInitialized();
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
            },
        };
        if (windFromDeg is { } from)
        {
            engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = from, Speed = 25 }] };
        }

        return engine;
    }

    /// <summary>The pair on tracks that meet: the traffic comes from the right, or from the left.</summary>
    private static (SimulationEngine Engine, AircraftState Own) Converging(bool fromTheRight, double? windFromDeg, double toFixNm)
    {
        SimulationEngine engine = Engine(windFromDeg);
        TrueHeading course = Course();
        LatLon start = GeoMath.ProjectPoint(Fix("FESIK"), course.ToReciprocal(), toFixNm);
        LatLon meeting = GeoMath.ProjectPoint(start, course, ToMeetingNm);
        TrueHeading crossing = course + (fromTheRight ? -90.0 : 90.0);
        AircraftState own = MakeVfr(Own, start, course, AltitudeFt, Ias);
        own.Targets.AssignedAltitude = AltitudeFt;
        engine.World.AddAircraft(own);
        engine.World.AddAircraft(MakeVfr(Traffic, GeoMath.ProjectPoint(meeting, crossing.ToReciprocal(), ToMeetingNm), crossing, AltitudeFt, Ias));
        return (engine, own);
    }

    private static (SimulationEngine Engine, AircraftState Own) ConvergingOnRoute(bool fromTheRight, double? windFromDeg)
    {
        (SimulationEngine engine, AircraftState own) = Converging(fromTheRight, windFromDeg, ToFixNm);
        own.Targets.NavigationRoute.AddRange([Target("FESIK"), Target("COLLI")]);
        return (engine, own);
    }

    private static CommandResult Keep(SimulationEngine engine, AircraftState own, WingSide side) =>
        TrafficSidePassHandler.TryKeepOffWing(own, Traffic, side, engine.FindAircraft);

    private static bool IsPassing(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is TrafficSidePassPhase;

    /// <summary>Flies until the manoeuvre ends; the closest approach over it, with the side the traffic was on there.</summary>
    private (double Nm, WingSide Side) FlyThePass(SimulationEngine engine, AircraftState own, Action<AircraftState> eachSecond)
    {
        (double Nm, WingSide Side) closest = (double.MaxValue, WingSide.Left);
        int second = 0;
        for (; (second < 600) && IsPassing(own); second++)
        {
            engine.TickOneSecond();
            AircraftState traffic = engine.FindAircraft(Traffic)!;
            double nm = GeoMath.DistanceNm(own.Position, traffic.Position);
            if (nm < closest.Nm)
            {
                double bearing = GeoMath.BearingTo(own.Position, traffic.Position);
                closest = (nm, GeoMath.SignedBearingDifference(own.TrueTrack.Degrees, bearing) >= 0.0 ? WingSide.Right : WingSide.Left);
            }

            eachSecond(own);
        }

        output.WriteLine($"closest {closest.Nm:F2} NM, traffic {closest.Side}, done after {second} s");
        Assert.False(IsPassing(own), "the manoeuvre never ended");
        return closest;
    }

    [Theory]
    [InlineData(true, WingSide.Left, null)]
    [InlineData(false, WingSide.Right, null)]
    [InlineData(true, WingSide.Left, 90.0)]
    [InlineData(true, WingSide.Left, -90.0)]
    public void OnARoute_PassesOnTheNamedSide_ThenFliesOnToTheNextFix(bool fromTheRight, WingSide side, double? windOffCourse)
    {
        double? windFrom = windOffCourse is { } off ? (Course() + off).Degrees : null;
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(fromTheRight, windFrom);
        engine.TickOneSecond();

        CommandResult result = Keep(engine, own, side);

        string wing = side == WingSide.Left ? "left" : "right";
        Assert.Equal((true, $"Keep {Traffic} off the {wing} wing"), (result.Success, result.Message));
        Assert.Equal($"Keeping {Traffic} off the {wing} wing", AircraftStatusDescriber.Describe(own, AircraftStatusContext.None).Text);
        (double nm, WingSide passedOn) = FlyThePass(engine, own, StaysLevel);
        Assert.Equal(side, passedOn);
        Assert.True(nm >= 0.45, $"closest {nm:F2} NM");
        Assert.Equal(["FESIK", "COLLI"], own.Targets.NavigationRoute.Select(t => t.Name));

        double toFix = double.MaxValue;
        for (int s = 0; (s < 900) && (own.Targets.NavigationRoute.Count == 2); s++)
        {
            engine.TickOneSecond();
            toFix = Math.Min(toFix, GeoMath.DistanceNm(own.Position, Fix("FESIK")));
        }

        Assert.Equal("COLLI", Assert.Single(own.Targets.NavigationRoute).Name);
        Assert.True(toFix < 0.6, $"passed FESIK at {toFix:F2} NM");
        Assert.Null(own.Approach.FollowingCallsign);
    }

    /// <summary>The altitude and its target are never touched.</summary>
    private static void StaysLevel(AircraftState own)
    {
        Assert.Equal(AltitudeFt, own.Targets.AssignedAltitude);
        Assert.Null(own.Targets.TargetAltitude);
        Assert.Equal(AltitudeFt, own.Altitude, 1.0);
    }

    /// <summary>The pass ends with the fix still ahead, closer than a live-traffic route rejoin would take: it is flown to.</summary>
    [Fact]
    public void EndingJustShortOfTheFix_StillFliesToIt()
    {
        (SimulationEngine engine, AircraftState own) = Converging(true, null, 5.0);
        own.Targets.NavigationRoute.AddRange([Target("FESIK"), Target("SUNOL")]);

        Assert.True(Keep(engine, own, WingSide.Left).Success);
        FlyThePass(engine, own, StaysLevel);

        double left = GeoMath.DistanceNm(own.Position, Fix("FESIK"));
        output.WriteLine($"{left:F2} NM short of FESIK");
        Assert.InRange(left, 1.0, 1.95);
        Assert.Equal(["FESIK", "SUNOL"], own.Targets.NavigationRoute.Select(t => t.Name));
    }

    /// <summary>Told 1.5 NM short of the fix, with the traffic already clear on the named side, the aircraft flies on to the fix.</summary>
    [Fact]
    public void GivenJustShortOfTheFix_KeepsTheCourse()
    {
        (SimulationEngine engine, AircraftState own) = Converging(true, null, 1.5);
        own.Targets.NavigationRoute.AddRange([Target("FESIK"), Target("SUNOL")]);
        AircraftState traffic = engine.FindAircraft(Traffic)!;
        traffic.Position = GeoMath.ProjectPoint(own.Position, Course() - 90.0, 2.0);
        traffic.TrueHeading = Course() - 10.0;
        traffic.TrueTrack = Course() - 10.0;

        Assert.True(Keep(engine, own, WingSide.Left).Success);

        for (int s = 0; s < 25; s++)
        {
            Assert.InRange(own.Targets.TargetTrueHeading!.Value.AbsAngleTo(Course()), 0.0, 1.5);
            engine.TickOneSecond();
        }
    }

    /// <summary>The traffic turns away before the tracks cross and stays on the other side: the aircraft goes back to its route.</summary>
    [Fact]
    public void TrafficTurnedAwayOnTheOtherSide_GoesBackToTheRoute()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        Assert.True(Keep(engine, own, WingSide.Left).Success);
        for (int s = 0; s < 30; s++)
        {
            engine.TickOneSecond();
        }

        engine.FindAircraft(Traffic)!.Targets.TargetTrueHeading = Course() + 90.0;
        (_, WingSide passedOn) = FlyThePass(engine, own, StaysLevel);

        Assert.Equal(WingSide.Right, passedOn);
        Assert.Equal(["FESIK", "COLLI"], own.Targets.NavigationRoute.Select(t => t.Name));
    }

    /// <summary>
    /// Traffic abeam on the wrong side, drifting apart a little: the distance already grows and is past twice the aim, but the
    /// offset closes on it to cross behind, so the manoeuvre is not over before it began.
    /// </summary>
    [Fact]
    public void AbeamOnTheWrongSide_CrossesBehindBeforeItEnds()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        AircraftState traffic = engine.FindAircraft(Traffic)!;
        traffic.Position = GeoMath.ProjectPoint(own.Position, Course() - 90.0, 1.5);
        traffic.TrueHeading = Course() - 1.0;
        traffic.TrueTrack = Course() - 1.0;

        Assert.True(Keep(engine, own, WingSide.Right).Success);
        (double nm, WingSide passedOn) = FlyThePass(engine, own, StaysLevel);

        Assert.Equal(WingSide.Right, passedOn);
        Assert.True(nm >= 0.45, $"closest {nm:F2} NM");
    }

    /// <summary>
    /// CTO 060, past the turn gate in the climb or with the climb over: 060 is what the aircraft goes back to, not its
    /// destination, and a second pass goes back to it too.
    /// </summary>
    [Theory]
    [InlineData(5500, true)]
    [InlineData(1500, false)]
    public void OnTheTakeoffClearancesHeading_TakesThatHeadingAgain(int altitudeFt, bool stillClimbing)
    {
        SimulationEngine engine = Engine(null);
        RunwayInfo runway = Oak("28R");
        AircraftState own = MakeVfr(Own, OffFinal(runway, -1.5, 0.0), runway.TrueHeading, 300.0, 75.0);
        engine.World.AddAircraft(own);
        engine.TickOneSecond();
        TrueHeading cleared = new MagneticHeading(60).ToTrue(own.Declination);
        StartClimbOut(own, new FlyHeadingDeparture(new MagneticHeading(60), TurnDirection.Right), altitudeFt);
        for (int s = 0; (s < 900) && !((own.TrueHeading.AbsAngleTo(cleared) < 1.0) && (stillClimbing || (own.Phases?.CurrentPhase is null))); s++)
        {
            engine.TickOneSecond();
        }

        Assert.Equal(stillClimbing, own.Phases?.CurrentPhase is InitialClimbPhase);
        LatLon meeting = GeoMath.ProjectPoint(own.Position, cleared, ToMeetingNm);
        TrueHeading crossing = cleared - 90.0;
        LatLon start = GeoMath.ProjectPoint(meeting, crossing.ToReciprocal(), ToMeetingNm);
        engine.World.AddAircraft(MakeVfr(Traffic, start, crossing, own.Altitude, own.IndicatedAirspeed));

        CommandResult result = Keep(engine, own, WingSide.Left);
        Assert.True(result.Success, result.Message);
        FlyThePass(engine, own, _ => { });
        for (int s = 0; s < 40; s++)
        {
            engine.TickOneSecond();
        }

        Assert.Empty(own.Targets.NavigationRoute);
        Assert.InRange(own.TrueHeading.AbsAngleTo(cleared), 0.0, 1.0);
        Assert.Equal(cleared.Degrees, InterruptedCourse.Of(own).CourseBackDeg(own), 1.0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(90.0)]
    public void OnAnAssignedHeading_TakesThatHeadingAgain(double? windOffCourse)
    {
        (SimulationEngine engine, AircraftState own) = Converging(true, windOffCourse is { } off ? (Course() + off).Degrees : null, ToFixNm);
        engine.TickOneSecond();
        MagneticHeading assigned = Course().ToMagnetic(own.Declination);
        own.Targets.AssignedMagneticHeading = assigned;
        own.Targets.TargetTrueHeading = Course();

        Assert.True(Keep(engine, own, WingSide.Left).Success);
        (double nm, WingSide passedOn) = FlyThePass(engine, own, StaysLevel);
        for (int s = 0; s < 40; s++)
        {
            engine.TickOneSecond();
        }

        Assert.Equal(WingSide.Left, passedOn);
        Assert.True(nm >= 0.45, $"closest {nm:F2} NM");
        Assert.Equal(assigned, own.Targets.AssignedMagneticHeading);
        Assert.Empty(own.Targets.NavigationRoute);
        Assert.InRange(own.TrueHeading.AbsAngleTo(Course()), 0.0, 1.0);
    }

    [Fact]
    public void AltitudeKeepsIt_AHeadingEndsItForGood()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        Assert.True(Keep(engine, own, WingSide.Left).Success);
        engine.TickOneSecond();

        Assert.True(engine.SendCommand(Own, "CM 045").Success);
        Assert.True(IsPassing(own));
        Assert.Equal(4500.0, own.Targets.AssignedAltitude);

        Assert.True(engine.SendCommand(Own, "FH 180").Success);
        for (int s = 0; s < 240; s++)
        {
            engine.TickOneSecond();
            Assert.False(IsPassing(own));
            Assert.Empty(own.Targets.NavigationRoute);
        }

        Assert.InRange(own.MagneticHeading.AbsAngleTo(new MagneticHeading(180)), 0.0, 1.0);
    }

    /// <summary>A snapshot taken mid-pass flies on second by second as the live run does, through the end and back to the route.</summary>
    [Fact]
    public void RestoredMidPass_FliesTheSame()
    {
        (SimulationEngine live, AircraftState own) = ConvergingOnRoute(true, (Course() + 90.0).Degrees);
        Assert.True(Keep(live, own, WingSide.Left).Success);
        for (int s = 0; s < 33; s++)
        {
            live.TickOneSecond();
        }

        Assert.True(IsPassing(own));
        string json = JsonSerializer.Serialize(live.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine engine = Engine((Course() + 90.0).Degrees);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState restored = engine.FindAircraft(Own)!;

        for (int s = 0; s < 240; s++)
        {
            live.TickOneSecond();
            engine.TickOneSecond();
            Assert.Equal((own.Position, own.TrueHeading, IsPassing(own)), (restored.Position, restored.TrueHeading, IsPassing(restored)));
        }

        Assert.False(IsPassing(restored));
        Assert.Equal(own.Targets.NavigationRoute.Select(t => t.Name), restored.Targets.NavigationRoute.Select(t => t.Name));
    }

    private sealed record Pair(SimulationEngine Engine, AircraftState Own, AircraftState Traffic);

    private static readonly Dictionary<string, Action<Pair>> SetUps = new()
    {
        ["on the ground"] = p => p.Own.IsOnGround = true,
        ["IFR"] = p => p.Own.FlightPlan.FlightRules = "IFR",
        ["pattern"] = p => PutIn(p.Own, new PatternExitPhase()),
        ["climb-out"] = p =>
        {
            p.Own.Altitude = 300.0;
            StartClimbOut(p.Own, new RelativeTurnDeparture(90, TurnDirection.Right), 3500);
        },
        ["unknown traffic"] = p => p.Engine.World.RemoveAircraft(Traffic),
        ["traffic on the ground"] = p => p.Traffic.IsOnGround = true,
        ["super"] = p => p.Traffic.AircraftType = "A388",
        ["head-on"] = p =>
        {
            p.Traffic.Position = GeoMath.ProjectPoint(p.Own.Position, p.Own.TrueTrack, 1.0);
            p.Traffic.TrueTrack = p.Own.TrueTrack.ToReciprocal();
        },
    };

    [Theory]
    [InlineData("on the ground", "Unable, on the ground")]
    [InlineData("IFR", "Unable, IFR")]
    [InlineData("pattern", "Unable, in the pattern")]
    [InlineData("climb-out", "Unable, still on departure")]
    [InlineData("unknown traffic", "Unable, no traffic N436MS")]
    [InlineData("traffic on the ground", "Unable, N436MS is on the ground")]
    [InlineData("super", "Unable, visual separation not authorized behind super N436MS")]
    [InlineData("head-on", "Unable, head-on with N436MS, no room")]
    public void Refused_ChangesNothing(string why, string expected)
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        SetUps[why](new Pair(engine, own, engine.FindAircraft(Traffic)!));
        string before = JsonSerializer.Serialize(own.ToSnapshot(), RecordingJsonOptions.Default);

        CommandResult result = Keep(engine, own, WingSide.Left);

        Assert.Equal((false, expected), (result.Success, result.Message));
        Assert.Equal(before, JsonSerializer.Serialize(own.ToSnapshot(), RecordingJsonOptions.Default));
    }

    /// <summary>What each phase answers; null accepts. Every concrete phase is listed, so a new one must declare its answer.</summary>
    private static readonly Dictionary<Type, string?> AnswerByPhase = new()
    {
        [typeof(InitialClimbPhase)] = null,
        [typeof(AtParkingPhase)] = "on the ground",
        [typeof(PushbackPhase)] = "on the ground",
        [typeof(TugReleasePhase)] = "on the ground",
        [typeof(HoldingInPositionPhase)] = "on the ground",
        [typeof(HoldingAfterExitPhase)] = "on the ground",
        [typeof(HoldingAfterPushbackPhase)] = "on the ground",
        [typeof(TaxiingPhase)] = "on the ground",
        [typeof(FollowingPhase)] = "on the ground",
        [typeof(CrossingRunwayPhase)] = "on the ground",
        [typeof(HoldingShortPhase)] = "on the ground",
        [typeof(RunwayHoldingPhase)] = "on the ground",
        [typeof(LineUpPhase)] = "on the ground",
        [typeof(LinedUpAndWaitingPhase)] = "on the ground",
        [typeof(RunwayExitPhase)] = "on the ground",
        [typeof(ClearRunwayPhase)] = "on the ground",
        [typeof(RejectedTakeoffPhase)] = "on the ground",
        [typeof(AirTaxiPhase)] = "air taxiing",
        [typeof(TakeoffPhase)] = "still on departure",
        [typeof(HelicopterTakeoffPhase)] = "still on departure",
        [typeof(DepartureProcedurePhase)] = "still on departure",
        [typeof(FinalApproachPhase)] = "on final",
        [typeof(LandingPhase)] = "on final",
        [typeof(HelicopterApproachPhase)] = "on final",
        [typeof(HelicopterLandingPhase)] = "on final",
        [typeof(ApproachNavigationPhase)] = "on an approach",
        [typeof(InterceptCoursePhase)] = "on an approach",
        [typeof(ProcedureTurnPhase)] = "on an approach",
        [typeof(GoAroundPhase)] = "going around",
        [typeof(HoldingPatternPhase)] = "holding",
        [typeof(VfrHoldPhase)] = "holding",
        [typeof(AirspaceBoundaryHoldPhase)] = "holding outside the airspace",
        [typeof(AerialRefuelingAnchorPhase)] = "on a military route",
        [typeof(MilitaryRoutePhase)] = "on a military route",
        [typeof(MakeTurnPhase)] = "in a turn",
        [typeof(STurnPhase)] = "in a turn",
        [typeof(TrafficSidePassPhase)] = "already keeping  off the left wing",
        [typeof(VfrFollowPhase)] = "following N9",
        [typeof(UpwindPhase)] = "in the pattern",
        [typeof(CrosswindPhase)] = "in the pattern",
        [typeof(DownwindPhase)] = "in the pattern",
        [typeof(BasePhase)] = "in the pattern",
        [typeof(PatternEntryPhase)] = "in the pattern",
        [typeof(PatternExitPhase)] = "in the pattern",
        [typeof(MidfieldCrossingPhase)] = "in the pattern",
        [typeof(TeardropReentryPhase)] = "in the pattern",
        [typeof(TouchAndGoPhase)] = "in the pattern",
        [typeof(StopAndGoPhase)] = "in the pattern",
        [typeof(LowApproachPhase)] = "in the pattern",
    };

    [Fact]
    public void EveryPhase_IsAcceptedOrRefusedWithItsOwnReason()
    {
        List<Type> phaseTypes = [.. typeof(Phase).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Phase)) && !t.IsAbstract)];
        Assert.Equal(AnswerByPhase.Keys.Select(t => t.Name).Order(), phaseTypes.Select(t => t.Name).Order());

        List<string> mismatches = [];
        foreach ((Type type, string? reason) in AnswerByPhase)
        {
            (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
            PutIn(
                own,
                type == typeof(VfrFollowPhase) ? new VfrFollowPhase("N9", patternReturn: null) : PhaseAcceptanceAuditTests.ConstructWithDefaults(type)
            );

            CommandResult result = Keep(engine, own, WingSide.Left);

            string expected = (reason is null) ? $"Keep {Traffic} off the left wing" : $"Unable, {reason}";
            if (result.Message != expected)
            {
                mismatches.Add($"{type.Name}: expected '{expected}', got '{result.Message}'");
            }
        }

        Assert.Empty(mismatches);
    }

    private static void StartClimbOut(AircraftState aircraft, DepartureInstruction departure, int altitudeFt)
    {
        aircraft.Phases = new PhaseList { AssignedRunway = Oak("28R") };
        aircraft.Phases.Add(
            new InitialClimbPhase
            {
                Departure = departure,
                IsVfr = true,
                AssignedAltitude = altitudeFt,
            }
        );
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
    }

    private static void PutIn(AircraftState aircraft, Phase phase)
    {
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        phase.Status = PhaseStatus.Active;
    }
}
