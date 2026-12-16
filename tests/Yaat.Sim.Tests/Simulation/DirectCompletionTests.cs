using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A direct or a CFIX is finished when the aircraft reaches its last typed fix, with route left to fly, and what stands behind it
/// starts there. What still waits for a later fix of that route is lost when an instruction takes the aircraft off it. The
/// aircraft flies KOAK to KSAC on V6, from 2 nm short of OAK.
/// </summary>
public class DirectCompletionTests
{
    private const string Callsign = "SWA100";

    public DirectCompletionTests() => TestVnasData.EnsureInitialized();

    private sealed record Flight(SimulationEngine Engine, AircraftState Aircraft)
    {
        public List<string> Warnings { get; } = [];
    }

    private static Flight Listening(SimulationEngine engine, AircraftState aircraft)
    {
        var flight = new Flight(engine, aircraft);
        engine.WarningEmitted += (_, warning) => flight.Warnings.Add(warning);
        return flight;
    }

    private static SimulationEngine Engine(int reactionDelaySeconds)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                CommandRunDelayMinSeconds = reactionDelaySeconds,
                CommandRunDelayMaxSeconds = reactionDelaySeconds,
            },
        };
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        return engine;
    }

    /// <summary>The aircraft at 8,500 ft, 2 nm southwest of <paramref name="nearFix"/>, with no route yet.</summary>
    private static Flight Airborne(string filedRoute, int reactionDelaySeconds = 0, string nearFix = "OAK")
    {
        SimulationEngine engine = Engine(reactionDelaySeconds);
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(nearFix)!.Value;
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(lat, lon), new TrueHeading(225), 2),
            TrueHeading = new TrueHeading(45),
            TrueTrack = new TrueHeading(45),
            Altitude = 8500,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Departure = "KOAK",
                Destination = "KSAC",
                Route = filedRoute,
            },
        };
        engine.World.AddAircraft(aircraft);
        return Listening(engine, aircraft);
    }

    /// <summary>The aircraft flying its filed route: OAK FESIK COLLI PITTS RYMAR REJOY COUPS SAC.</summary>
    private static Flight OnRoute()
    {
        Flight flight = Airborne("OAK V6 SAC");
        Send(flight, "DCT OAK");
        return flight;
    }

    private static void Send(Flight flight, string command)
    {
        CommandResult result = flight.Engine.SendCommand(Callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private static List<string> Names(Flight flight) => FlownRouteFixes.NamesOf(flight.Aircraft.Targets);

    private static bool IsOnRoute(Flight flight, string fix) => Names(flight).Contains(fix);

    private static void Tick(Flight flight, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            flight.Engine.TickOneSecond();
        }
    }

    /// <summary>Ticks until <paramref name="done"/>, at most 15 minutes, and returns how many seconds that took.</summary>
    private static int TickUntil(Flight flight, Func<bool> done)
    {
        for (int second = 1; second <= 900; second++)
        {
            flight.Engine.TickOneSecond();
            if (done())
            {
                return second;
            }
        }

        Assert.Fail($"never happened; route [{string.Join(' ', Names(flight))}], warnings [{string.Join(" | ", flight.Warnings)}]");
        return 0;
    }

    private static string ClimbLostTo(string command) => $"{Callsign} queue cleared by {command} (lost: at PITTS: CM 10000)";

    private static CommandBlock LastBlock(Flight flight) => flight.Aircraft.Queue.Blocks[^1];

    private static List<string> Waiting(Flight flight) =>
        [.. flight.Aircraft.Queue.Blocks.Where(block => !block.IsApplied).Select(block => block.Description)];

    /// <summary>The part starts in the second the fix leaves the route, not before, with <paramref name="next"/> still to fly.</summary>
    private static void AssertStartsAt(Flight flight, CommandBlock part, string fix, string next)
    {
        Assert.True(IsOnRoute(flight, fix));
        Assert.False(part.IsApplied);
        TickUntil(flight, () => part.IsApplied || !IsOnRoute(flight, fix));

        Assert.False(IsOnRoute(flight, fix), $"the part started before {fix}");
        Assert.True(part.IsApplied, $"the part did not start at {fix}");
        Assert.Equal(next, Names(flight)[0]);
    }

    private static Flight Restored(Flight live)
    {
        string json = JsonSerializer.Serialize(live.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine engine = Engine(0);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        return Listening(engine, engine.FindAircraft(Callsign)!);
    }

    // ---- The part behind starts at the last typed fix ----

    [Theory]
    [InlineData("DCT FESIK; CM 100", "FESIK", "COLLI")]
    [InlineData("DCT FESIK COLLI; CM 100", "COLLI", "PITTS")]
    [InlineData("DCTF FESIK; CM 100", "FESIK", "COLLI")]
    [InlineData("DCTF FESIK COLLI; CM 100", "COLLI", "PITTS")]
    [InlineData("DCTF FESIK/080; CM 100", "FESIK", "COLLI")]
    [InlineData("TLDCT FESIK; CM 100", "FESIK", "COLLI")]
    [InlineData("TRDCT FESIK; CM 100", "FESIK", "COLLI")]
    [InlineData("CFIX FESIK 090; SPD 210", "FESIK", "COLLI")]
    [InlineData("CM 090; CFIX FESIK 090; SPD 210", "FESIK", "COLLI")]
    public void PartBehind_StartsAtTheLastTypedFix_WithRouteLeft(string line, string fix, string next)
    {
        Flight flight = OnRoute();
        Send(flight, line);

        AssertStartsAt(flight, LastBlock(flight), fix, next);
    }

    [Theory]
    [InlineData("ADCT FESIK; CM 100", "FESIK", "COLLI")]
    [InlineData("ADCTF FESIK; CM 100", "FESIK", "COLLI")]
    [InlineData("ADCTF FESIK COLLI; CM 100", "COLLI", "PITTS")]
    public void PartBehindAnAppendedDirect_StartsAtTheLastTypedFix(string line, string fix, string next)
    {
        Flight flight = Airborne("FESIK COLLI PITTS");
        Send(flight, "DCTF OAK");
        Send(flight, line);
        Assert.Equal(["OAK", "FESIK", "COLLI", "PITTS"], Names(flight));

        AssertStartsAt(flight, LastBlock(flight), fix, next);
    }

    [Fact]
    public void FixFlownOnAnEarlierRoute_IsNotTakenAsReached()
    {
        Flight flight = OnRoute();
        TickUntil(flight, () => !IsOnRoute(flight, "OAK"));
        Tick(flight, 60);
        Send(flight, "DCT OAK; CM 100");
        CommandBlock climb = LastBlock(flight);
        Tick(flight, 5);
        Assert.False(climb.IsApplied);

        AssertStartsAt(flight, climb, "OAK", "FESIK");
    }

    [Fact]
    public void NoFiledRoute_StartsWhenTheRouteIsFlown()
    {
        Flight flight = Airborne("");
        Send(flight, "DCTF FESIK; CM 100");
        CommandBlock climb = LastBlock(flight);

        TickUntil(flight, () => climb.IsApplied || !IsOnRoute(flight, "FESIK"));

        Assert.True(climb.IsApplied);
        Assert.False(flight.Aircraft.Targets.HasRouteToFly);
    }

    [Fact]
    public void AliasBehindADirect_NamesTheFixAfterIt()
    {
        Flight flight = OnRoute();
        Send(flight, "DCT FESIK; DCT &nav1");
        CommandBlock second = LastBlock(flight);

        TickUntil(flight, () => second.IsApplied);

        Assert.Equal("COLLI", Assert.Single(second.ParsedCommands!.OfType<DirectToCommand>()).Fixes[0].Name);
        Assert.Equal("COLLI", Names(flight)[0]);
        Assert.Empty(flight.Warnings);
    }

    [Fact]
    public void AliasBehindADirect_WithNothingAfterIt_IsDropped()
    {
        Flight flight = Airborne("");
        Send(flight, "DCTF FESIK; DCT &nav1");

        TickUntil(flight, () => flight.Warnings.Count > 0);

        Assert.StartsWith($"{Callsign} dropped DCT &NAV1 (&NAV1: ", Assert.Single(flight.Warnings));
    }

    [Fact]
    public void HeadingBeforeTheFix_DropsTheRest()
    {
        Flight flight = OnRoute();
        Send(flight, "DCT FESIK; CM 100");
        Send(flight, "FH 270");
        Tick(flight, 2);

        Assert.Equal([$"{Callsign} queue cleared by FH 270 (lost: CM 10000)"], flight.Warnings);
        Assert.Null(flight.Aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void RestoredBeforeTheFix_StartsInTheSameSecond()
    {
        Flight live = OnRoute();
        Send(live, "DCT FESIK; CM 100");
        Tick(live, 5);
        Flight restored = Restored(live);

        int liveSecond = TickUntil(live, () => Waiting(live).Count == 0);
        int restoredSecond = TickUntil(restored, () => Waiting(restored).Count == 0);

        Assert.Equal(liveSecond, restoredSecond);
        Assert.Equal("COLLI", Names(restored)[0]);
        Assert.Equal(Names(live), Names(restored));
    }

    // ---- A typed fix cut from the route before it is reached drops what waits behind its direct ----

    private static void AssertDropped(Flight flight, string warning)
    {
        Tick(flight, 1);
        Assert.Equal([$"{Callsign} queue cleared by {warning}"], flight.Warnings);
        Assert.Empty(Waiting(flight));
        Assert.True(flight.Aircraft.Targets.HasRouteToFly);
    }

    [Fact]
    public void FixCutByADepartShortOfIt_DropsThePartBehind()
    {
        Flight flight = OnRoute();
        Send(flight, "DCT FESIK COLLI; CM 100; SPD 210");
        Send(flight, "DEPART FESIK 270");
        Assert.False(IsOnRoute(flight, "COLLI"));

        Tick(flight, 1);
        Assert.Equal([$"{Callsign} queue cleared by DEPART FESIK 270 (lost: CM 10000, SPD 210)"], flight.Warnings);
        Assert.Equal(["at FESIK: FH 270"], Waiting(flight));
    }

    [Fact]
    public void AppendedFixCutByADepartShortOfIt_DropsThePartBehind()
    {
        Flight flight = Airborne("PITTS");
        Send(flight, "DCTF OAK FESIK COLLI");
        Send(flight, "ADCT PITTS; CM 100");
        Send(flight, "DEPART COLLI 270");
        Assert.Equal(["OAK", "FESIK", "COLLI"], Names(flight));

        Tick(flight, 1);
        Assert.Equal([$"{Callsign} queue cleared by DEPART COLLI 270 (lost: CM 10000)"], flight.Warnings);
        Assert.Equal(["at COLLI: FH 270"], Waiting(flight));
    }

    /// <summary>The aircraft on WNDSR2 short of HOPTA, whose transition to runway 28 alone ends at AAAME.</summary>
    private static Flight OnWndsr2(string line, int reactionDelaySeconds = 0)
    {
        Flight flight = Airborne("HOPTA AAAME", reactionDelaySeconds, nearFix: "HOPTA");
        flight.Aircraft.FlightPlan.Destination = "KOAK";
        Send(flight, line);
        Tick(flight, reactionDelaySeconds + 1);
        flight.Aircraft.Procedure.ActiveStarId = "WNDSR2";
        Assert.Equal(["HOPTA", "AAAME"], Names(flight));
        return flight;
    }

    [Fact]
    public void FixCutByAnotherRunwayTransition_DropsThePartBehind()
    {
        Flight flight = OnWndsr2("DCTF HOPTA AAAME; DM 050");

        Send(flight, "EAPP I30");
        Assert.True(IsOnRoute(flight, "CRSEN"));

        AssertDropped(flight, "EAPP I30 (lost: DM 5000)");
    }

    [Fact]
    public void AnotherFixCutByAnotherRunwayTransition_DropsNothing()
    {
        Flight flight = OnWndsr2("DCTF HOPTA; DM 050");

        Send(flight, "EAPP I30");
        Tick(flight, 1);

        Assert.False(IsOnRoute(flight, "AAAME"));
        Assert.Empty(flight.Warnings);
        Assert.Equal(["DM 5000"], Waiting(flight));
    }

    [Fact]
    public void FixNamedTwiceAndCutOnce_DropsNothing()
    {
        Flight flight = Airborne("");
        Send(flight, "DCTF OAK FESIK COLLI FESIK; CM 100");
        Send(flight, "DEPART COLLI 270");
        Tick(flight, 1);

        Assert.Equal(["OAK", "FESIK", "COLLI"], Names(flight));
        Assert.Empty(flight.Warnings);
        Assert.Contains("CM 10000", Waiting(flight));
    }

    [Theory]
    [InlineData("DEPART COLLI 270")]
    [InlineData("AT OAK DEPART COLLI 270")]
    public void ConditionAloneOnACutFix_IsKept(string depart)
    {
        Flight flight = OnRoute();
        Send(flight, "DCT OAK");
        Send(flight, "AT PITTS CM 100");

        Send(flight, depart);
        TickUntil(flight, () => !IsOnRoute(flight, "OAK"));

        Assert.False(IsOnRoute(flight, "PITTS"));
        Assert.Empty(flight.Warnings);
        Assert.Contains("at PITTS: CM 10000", Waiting(flight));
    }

    [Fact]
    public void ConditionAloneOnAFixAnotherRunwayCuts_IsKept()
    {
        Flight flight = OnWndsr2("DCTF HOPTA");
        Send(flight, "AT AAAME DM 050");

        Send(flight, "EAPP I30");
        Tick(flight, 1);

        Assert.False(IsOnRoute(flight, "AAAME"));
        Assert.Empty(flight.Warnings);
        Assert.Equal(["at AAAME: DM 5000"], Waiting(flight));
    }

    /// <summary>Runway 30 takes AAAME, the fix being flown to, off the route; the direct ends at SUNOL, which stays.</summary>
    [Theory]
    [InlineData("RWY 30")]
    [InlineData("LV 090 RWY 30")]
    public void RunwayThatCutsTheNextFix_KeepsADirectToALaterOne(string runway)
    {
        Flight flight = Airborne("", nearFix: "HOPTA");
        flight.Aircraft.FlightPlan.Destination = "KOAK";
        Send(flight, "CM 150");
        Send(flight, "DCTF AAAME SUNOL; DM 050");
        flight.Aircraft.Procedure.ActiveStarId = "WNDSR2";

        Send(flight, runway);
        TickUntil(flight, () => !IsOnRoute(flight, "AAAME"));
        Tick(flight, 2);

        Assert.True(IsOnRoute(flight, "SUNOL"));
        Assert.Empty(flight.Warnings);
        Assert.Equal(["DM 5000"], Waiting(flight));
    }

    // ---- The route an orbit outside an airspace boundary put aside is still the aircraft's route ----

    /// <summary>A heading and a direct leave the route, and so does DEPART, which goes direct: an orbiting aircraft flies no route.</summary>
    [Theory]
    [InlineData("FH 270", true)]
    [InlineData("DCTF SUNOL", true)]
    [InlineData("DEPART FESIK 270", true)]
    [InlineData("CLAND 28R", false)]
    [InlineData("EXT DOWNWIND", false)]
    [InlineData("RWY 28R", false)]
    public void InstructionFiredInABoundaryHold_IsJudgedByTheRoutePutAside(string command, bool isLost)
    {
        Flight flight = OnRoute();
        flight.Aircraft.FlightPlan.Destination = "KOAK";
        flight.Aircraft.FlightPlan.FlightRules = "VFR";
        Send(flight, "CM 150");
        Send(flight, "DCT OAK FESIK; CM 100");
        var hold = new AirspaceBoundaryHoldPhase
        {
            AirspaceClass = AirspaceClass.Bravo,
            Ident = "SFO",
            NameText = "SFO",
            ReferencePosition = new LatLon(37.6213, -122.3790),
        };
        flight.Aircraft.Phases = new PhaseList();
        flight.Aircraft.Phases.Add(hold);
        flight.Aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(flight.Aircraft, ActiveRunways.Empty));
        Assert.Empty(Names(flight));
        Assert.Equal(["OAK", "FESIK"], hold.StashedRoute.Take(2).Select(t => t.Name));

        Send(flight, $"LV 087 {command}");
        CommandBlock fired = LastBlock(flight);
        TickUntil(flight, () => fired.IsApplied);
        Tick(flight, 1);

        AssertLost(flight, "CM 10000", isLost);
    }

    /// <summary>The queue checks a direct right after its fix is sequenced, so the test sequences FESIK itself to stop in between.</summary>
    [Fact]
    public void RestoredBetweenTheFixAndTheQueue_StartsWithRouteLeft()
    {
        Flight live = OnRoute();
        Send(live, "DCT FESIK; CM 100");
        List<NavigationTarget> route = live.Aircraft.Targets.NavigationRoute;
        Assert.Equal("FESIK", route[0].Name);
        route.RemoveAt(0);
        live.Aircraft.Queue.MarkReachedFix("FESIK", route.Select(t => t.Name));

        Flight restored = Restored(live);
        Assert.NotEmpty(Waiting(restored));
        Tick(restored, 1);

        Assert.Empty(Waiting(restored));
        Assert.Equal("COLLI", Names(restored)[0]);
    }

    // ---- Another line's condition replaces a direct still running ----

    [Theory]
    [InlineData("AT OAK DCTF SUNOL")]
    [InlineData("AT OAK FH 270")]
    [InlineData("LV 090 FH 270")]
    public void ReplacedOnAConditionBeforeTheFix_DropsWhatStandsBehind(string conditional)
    {
        Flight flight = OnRoute();
        Send(flight, "CM 120");
        Send(flight, "DCT OAK FESIK; CM 100; SPD 210");
        Send(flight, conditional);

        TickUntil(flight, () => !IsOnRoute(flight, "FESIK"));
        Tick(flight, 1);

        Assert.Equal([$"{Callsign} queue cleared by {conditional} (lost: CM 10000, SPD 210)"], flight.Warnings);
        Assert.Empty(Waiting(flight));
        Assert.Equal(12000, flight.Aircraft.Targets.AssignedAltitude);
    }

    [Theory]
    [InlineData("AT OAK ADCT SAC")]
    [InlineData("AT OAK ADCTF SUNOL")]
    [InlineData("AT OAK DEPART COLLI 270")]
    public void FlownOnAfterAConditionBeforeTheFix_DropsNothing(string conditional)
    {
        Flight flight = OnRoute();
        Send(flight, "DCT OAK FESIK; CM 100");
        CommandBlock climb = LastBlock(flight);
        Send(flight, conditional);

        AssertStartsAt(flight, climb, "FESIK", "COLLI");
        Assert.Empty(flight.Warnings);
    }

    [Fact]
    public void ReplacedByItsOwnLine_TheNextPartStartsAtTheNewFix()
    {
        Flight flight = OnRoute();
        Send(flight, "DCT OAK FESIK; AT OAK DCT COLLI; CM 100");
        CommandBlock climb = LastBlock(flight);
        TickUntil(flight, () => !IsOnRoute(flight, "FESIK"));

        AssertStartsAt(flight, climb, "COLLI", "PITTS");
        Assert.Empty(flight.Warnings);
    }

    // ---- The conditions behind a finished direct are all watched while its route is flown ----

    /// <summary>The radial of CCR that V6 crosses halfway from COLLI to PITTS.</summary>
    private static string RadialBeforePitts()
    {
        static LatLon At(string fix)
        {
            (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(fix)!.Value;
            return new LatLon(lat, lon);
        }

        LatLon ccr = At("CCR");
        LatLon colli = At("COLLI");
        LatLon pitts = At("PITTS");
        double bearing = GeoMath.BearingTo(ccr, new LatLon((colli.Lat + pitts.Lat) / 2, (colli.Lon + pitts.Lon) / 2));
        int radial = Enumerable
            .Range(1, 360)
            .MinBy(r => GeoMath.AbsBearingDifference(NavigationCommandHandler.RadialToTrue("CCR", ccr.Lat, ccr.Lon, r), bearing));
        return $"CCR{radial:000}";
    }

    [Theory]
    [InlineData("LV 100")]
    [InlineData("radial")]
    public void ConditionBehindAnUnmetOne_FiresWhileTheRouteIsFlown(string condition)
    {
        string met = (condition == "radial") ? $"AT {RadialBeforePitts()}" : condition;
        Flight flight = PastFesik($"DCT FESIK; AT PITTS SPD 210; {met} FH 270");
        Send(flight, "CM 120");
        CommandBlock heading = LastBlock(flight).Trigger is null ? flight.Aircraft.Queue.Blocks.Last(b => b.Trigger is not null) : LastBlock(flight);
        Assert.DoesNotContain(
            ConditionalList.Items(flight.Aircraft, nowSeconds: 0),
            item => item.ToString().Contains("after [", StringComparison.Ordinal)
        );

        TickUntil(flight, () => heading.IsApplied || !IsOnRoute(flight, "PITTS"));

        Assert.True(heading.IsApplied, "the aircraft passed PITTS with the heading still waiting");
        Assert.Equal(270, flight.Aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    [Fact]
    public void HeadingBehindAnUnmetFixCondition_DropsItAndKeepsWhatFollows()
    {
        Flight flight = PastFesik("DCT FESIK; AT PITTS SPD 210; LV 100 FH 270; SQ 4321");
        Send(flight, "CM 120");

        TickUntil(flight, () => !IsOnRoute(flight, "PITTS"));
        Assert.Equal(270, flight.Aircraft.Targets.AssignedMagneticHeading?.Degrees);
        Assert.Equal(["SQ 4321"], Waiting(flight));
        TickUntil(flight, () => Waiting(flight).Count == 0);

        string warning = Assert.Single(flight.Warnings);
        Assert.StartsWith($"{Callsign} queue cleared by ", warning);
        Assert.EndsWith(" (lost: at PITTS: SPD 210)", warning);
    }

    // ---- A firing part that leaves the route as it is ----

    [Theory]
    [InlineData("DCT OAK FESIK; CM 100", "RWY 28R")]
    [InlineData("DCT OAK FESIK; CM 100", "AT OAK RWY 28R")]
    [InlineData(null, "DCT OAK FESIK; AT OAK RWY 28R; CM 100")]
    public void AssigningARunway_LeavesTheDirectRunning(string? direct, string runway)
    {
        Flight flight = OnRoute();
        flight.Aircraft.FlightPlan.Destination = "KOAK";
        if (direct is not null)
        {
            Send(flight, direct);
        }

        Send(flight, runway);
        CommandBlock climb = flight.Aircraft.Queue.Blocks.Single(b => b.Description == "CM 10000");

        AssertStartsAt(flight, climb, "FESIK", "COLLI");
        Assert.Empty(flight.Warnings);
    }

    /// <summary>Issues <paramref name="command"/> in one of four ways and ticks until it has taken effect.</summary>
    private static void Issue(Flight flight, string command, string how)
    {
        int level = ((int)flight.Aircraft.Altitude / 100) + 4;
        string line = how switch
        {
            "condition" => $"LV {level:000} {command}",
            "untriggered" => $"LV {level:000} SQ 4321; {command}",
            _ => command,
        };
        Send(flight, line);
        if (how is "condition" or "untriggered")
        {
            CommandBlock last = LastBlock(flight);
            TickUntil(flight, () => last.IsApplied);
        }

        Tick(flight, how == "delayed" ? Delay + 2 : 1);
    }

    private const int Delay = 4;

    private static readonly string[] Ways = ["typed", "condition", "delayed", "untriggered"];

    /// <summary>The aircraft climbing on its filed route short of OAK with <paramref name="line"/> given.</summary>
    private static Flight Climbing(string line, string how)
    {
        int delay = (how == "delayed") ? Delay : 0;
        Flight flight = Airborne("OAK V6 SAC", delay);
        Send(flight, "DCT OAK");
        Tick(flight, delay + 1);
        Send(flight, "CM 150");
        Tick(flight, delay + 1);
        Send(flight, line);
        Tick(flight, delay + 1);

        return flight;
    }

    private static void AssertLost(Flight flight, string part, bool isLost)
    {
        Assert.Equal(
            isLost,
            flight.Warnings.Exists(w => w.Contains("queue cleared", StringComparison.Ordinal) && w.Contains(part, StringComparison.Ordinal))
        );
        Assert.Equal(!isLost, Waiting(flight).Contains(part));
    }

    private static IEnumerable<TheoryDataRow<string, string, bool>> InEveryWay(params (string Command, bool IsLost)[] rows) =>
        from row in rows
        from how in Ways
        select new TheoryDataRow<string, string, bool>(row.Command, how, row.IsLost);

    public static IEnumerable<TheoryDataRow<string, string, bool>> OnARunningDirect() =>
        InEveryWay(
            ("FH 270", true),
            ("DCTF SUNOL", true),
            ("DEPART OAK 270", true),
            ("DEPART FESIK 270", false),
            ("DEPART COLLI 270", false),
            ("ADCT SAC", false),
            ("ADCTF SUNOL", false),
            ("RWY 28R", false)
        );

    [Theory]
    [MemberData(nameof(OnARunningDirect))]
    public void InstructionOnARunningDirect_DropsWhatCanNoLongerStart(string command, string how, bool isLost)
    {
        Flight flight = Climbing("DCT OAK FESIK; CM 100", how);

        Issue(flight, command, how);

        Assert.Equal(!isLost, IsOnRoute(flight, "FESIK"));
        AssertLost(flight, "CM 10000", isLost);
    }

    public static IEnumerable<TheoryDataRow<string, string, bool>> OnAFinishedDirect() =>
        InEveryWay(
            ("FH 270", true),
            ("DCTF SUNOL", true),
            ("DEPART FESIK 270", true),
            ("DEPART PITTS 270", false),
            ("DEPART RYMAR 270", false),
            ("ADCT SAC", false),
            ("ADCTF SUNOL", false),
            ("RWY 28R", false)
        );

    [Theory]
    [MemberData(nameof(OnAFinishedDirect))]
    public void InstructionPastAFinishedDirect_DropsWhatWaitsForALostFix(string command, string how, bool isLost)
    {
        Flight flight = Climbing("DCT OAK; AT PITTS SQ 1234", how);
        TickUntil(flight, () => !IsOnRoute(flight, "OAK"));

        Issue(flight, command, how);

        Assert.Equal(!isLost, IsOnRoute(flight, "PITTS"));
        AssertLost(flight, "at PITTS: SQ 1234", isLost);
    }

    public static IEnumerable<TheoryDataRow<string, string, bool>> OnAStar() => InEveryWay(("EAPP I30", true));

    [Theory]
    [MemberData(nameof(OnAStar))]
    public void ExpectedRunwayThatCutsTheFix_DropsInEveryWay(string command, string how, bool isLost)
    {
        Flight flight = OnWndsr2("DCTF HOPTA AAAME; SQ 1234", (how == "delayed") ? Delay : 0);
        Send(flight, "CM 150");
        Tick(flight, (how == "delayed") ? Delay + 1 : 1);

        Issue(flight, command, how);

        AssertLost(flight, "SQ 1234", isLost);
        Assert.Single(flight.Warnings);
    }

    public static IEnumerable<TheoryDataRow<string, string, bool>> AgainstAQueuedEntry() =>
        InEveryWay(
            ("RWY 28R", false),
            ("CLAND 28R", false),
            ("TG 28R", false),
            ("SG", false),
            ("LA", false),
            ("COPT", false),
            ("EXT DOWNWIND", false),
            ("SA", false),
            ("MNA", false)
        );

    [Theory]
    [MemberData(nameof(AgainstAQueuedEntry))]
    public void ClearanceOrModifierForAQueuedEntry_KeepsTheEntry(string command, string how, bool isLost)
    {
        Flight flight = Climbing("DCTF VPCOL; ERD 28R", how);
        flight.Aircraft.FlightPlan.Destination = "KOAK";
        flight.Aircraft.FlightPlan.FlightRules = "VFR";

        Issue(flight, command, how);

        Assert.True(IsOnRoute(flight, "VPCOL"));
        AssertLost(flight, "ERD 28R", isLost);
        Assert.Empty(flight.Warnings);
    }

    [Fact]
    public void PatternEntryOnACondition_DropsWhatStandsBehindTheDirect()
    {
        Flight flight = OnRoute();
        flight.Aircraft.FlightPlan.Destination = "KOAK";
        Send(flight, "DCT OAK FESIK; CM 100");
        Send(flight, "AT OAK ERD 28R");

        TickUntil(flight, () => !IsOnRoute(flight, "FESIK"));
        Tick(flight, 1);

        Assert.Equal([$"{Callsign} queue cleared by AT OAK ERD 28R (lost: CM 10000)"], flight.Warnings);
    }

    /// <summary>The heading's fire removes the two blocks ahead of both conditions, and the speed still fires at OAK.</summary>
    [Fact]
    public void TwoConditionsAtOneFix_BothFireWhenTheFirstRemovesBlocks()
    {
        Flight flight = OnRoute();
        Send(flight, "DCT OAK FESIK; CM 100; SPD 190");
        Send(flight, "AT OAK FH 270");
        Send(flight, "AT OAK SPD 210");

        TickUntil(flight, () => !IsOnRoute(flight, "FESIK"));
        Tick(flight, 1);

        Assert.Equal([$"{Callsign} queue cleared by AT OAK FH 270 (lost: CM 10000, SPD 190)"], flight.Warnings);
        Assert.Empty(Waiting(flight));
        Assert.Equal(210, flight.Aircraft.Targets.AssignedSpeed);
    }

    // ---- A climb via or descend via cancels the speeds waiting along the route ----

    [Theory]
    [InlineData("DVIA", "DCT FESIK; AT PITTS SPD 210")]
    [InlineData("CVIA", "DCT FESIK; AT PITTS SPD 210")]
    [InlineData("AT COLLI DVIA", "DCT FESIK; AT PITTS SPD 210")]
    [InlineData("AT COLLI CVIA", "DCT FESIK; AT PITTS SPD 210")]
    [InlineData("DVIA", "AT PITTS SPD 210")]
    [InlineData("AT COLLI CVIA", "AT PITTS SPD 210")]
    public void Via_DropsTheSpeedWaitingForAFix(string via, string line)
    {
        Flight flight = OnRoute();
        Send(flight, line);
        TickUntil(flight, () => !IsOnRoute(flight, "FESIK"));
        OnProcedures(flight);

        Send(flight, via);
        TickUntil(flight, () => !IsOnRoute(flight, "COLLI"));
        Tick(flight, 1);

        Assert.Equal([$"{Callsign} queue cleared by {via[^4..]} (lost: at PITTS: SPD 210)"], flight.Warnings);
        Assert.Empty(Waiting(flight));
    }

    [Theory]
    [InlineData("DVIA", "AT PITTS SQ 4321, SPD 210", "at PITTS: SQ 4321")]
    [InlineData("CVIA", "AT PITTS SQ 4321, SPD 210", "at PITTS: SQ 4321")]
    public void Via_KeepsTheRestOfTheBlock(string via, string line, string left)
    {
        Flight flight = OnRoute();
        Send(flight, line);
        OnProcedures(flight);

        Send(flight, via);
        Tick(flight, 1);

        Assert.Equal([left], Waiting(flight));
        Assert.Equal([$"{Callsign} queue cleared by {via} (lost: at PITTS: SPD 210)"], flight.Warnings);
    }

    /// <summary>The part behind a cancelled speed still starts at the speed's fix, not where the via was given.</summary>
    [Theory]
    [InlineData("DCT FESIK; AT PITTS SPD 210; CM 100", "AT COLLI DVIA", "at PITTS: CM 10000")]
    [InlineData("AT PITTS SPD 210; SQ 1234", "DVIA", "at PITTS: SQ 1234")]
    [InlineData("AT PITTS SPD 210; AT RYMAR SQ 1234", "DVIA", "at RYMAR: SQ 1234")]
    public void Via_LeavesTheFixOfTheSpeedToThePartBehind(string line, string via, string left)
    {
        Flight flight = OnRoute();
        Send(flight, line);
        TickUntil(flight, () => !IsOnRoute(flight, "FESIK"));
        OnProcedures(flight);
        Send(flight, via);
        TickUntil(flight, () => !IsOnRoute(flight, "COLLI"));
        Assert.Equal([left], Waiting(flight));
        Assert.Equal([$"{Callsign} queue cleared by DVIA (lost: at PITTS: SPD 210)"], flight.Warnings);

        AssertStartsWithin(flight, LastUnapplied(flight), left.StartsWith("at PITTS", StringComparison.Ordinal) ? "PITTS" : "RYMAR");
    }

    /// <summary>A speed that takes over the fix of a cancelled one is cancelled too; the first part that is no speed starts there.</summary>
    [Theory]
    [InlineData("DVIA", "AT PITTS SPD 210; SPD 190; SQ 1234")]
    [InlineData("CVIA", "AT PITTS SPD 210; SPD 190; SQ 1234")]
    [InlineData("AT COLLI DVIA", "AT PITTS SPD 210; SPD 190; SQ 1234")]
    [InlineData("AT COLLI CVIA", "AT PITTS SPD 210; SPD 190; SQ 1234")]
    [InlineData("DVIA", "AT PITTS SPD 210; SPD 190, SQ 1234")]
    [InlineData("CVIA", "AT PITTS SPD 210; SPD 190, SQ 1234")]
    [InlineData("AT COLLI DVIA", "AT PITTS SPD 210; SPD 190, SQ 1234")]
    [InlineData("AT COLLI CVIA", "AT PITTS SPD 210; SPD 190, SQ 1234")]
    public void Via_DropsTheSpeedsBehindTheSpeedToo(string via, string line)
    {
        Flight flight = OnRoute();
        Send(flight, line);
        OnProcedures(flight);
        Send(flight, via);
        TickUntil(flight, () => !IsOnRoute(flight, "COLLI"));
        Tick(flight, 1);

        Assert.Equal(["at PITTS: SQ 1234"], Waiting(flight));
        Assert.Equal([$"{Callsign} queue cleared by {via[^4..]} (lost: at PITTS: SPD 210, at PITTS: SPD 190)"], flight.Warnings);
        Assert.NotEqual(1234u, flight.Aircraft.Transponder.Code);

        AssertStartsWithin(flight, LastUnapplied(flight), "PITTS");
        Assert.Equal(1234u, flight.Aircraft.Transponder.Code);
    }

    /// <summary>A speed behind a part that stays waits behind that part, not for the fix, so it stays with it.</summary>
    [Theory]
    [InlineData("DVIA")]
    [InlineData("CVIA")]
    [InlineData("AT COLLI DVIA")]
    [InlineData("AT COLLI CVIA")]
    public void Via_KeepsASpeedBehindAPartThatStays(string via)
    {
        Flight flight = OnRoute();
        Send(flight, "AT PITTS SQ 1234; SPD 190");
        OnProcedures(flight);
        Send(flight, via);
        TickUntil(flight, () => !IsOnRoute(flight, "COLLI"));
        Tick(flight, 1);

        Assert.Equal(["at PITTS: SQ 1234", "SPD 190"], Waiting(flight));
        Assert.Empty(flight.Warnings);

        AssertStartsWithin(flight, LastUnapplied(flight), "PITTS");
        Assert.Equal(1234u, flight.Aircraft.Transponder.Code);
        Assert.Equal(190, flight.Aircraft.Targets.AssignedSpeed);
    }

    [Fact]
    public void Via_ThePartThatTookTheFix_StartsThereAfterARestore()
    {
        Flight live = OnRoute();
        Send(live, "DCT FESIK; AT PITTS SPD 210; CM 100");
        Send(live, "AT COLLI DVIA");
        OnProcedures(live);
        TickUntil(live, () => !IsOnRoute(live, "COLLI"));
        Flight restored = Restored(live);
        Assert.Equal(["at PITTS: CM 10000"], Waiting(restored));

        AssertStartsWithin(restored, LastUnapplied(restored), "PITTS");
        Assert.Equal(10000, restored.Aircraft.Targets.AssignedAltitude);
    }

    /// <summary>The part starts at the fix: its condition is met by distance, so just before the fix is sequenced or as it is.</summary>
    private static void AssertStartsWithin(Flight flight, CommandBlock part, string fix)
    {
        TickUntil(flight, () => part.IsApplied || !IsOnRoute(flight, fix));

        Assert.True(part.IsApplied, $"the part did not start at {fix}");
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(fix)!.Value;
        Assert.InRange(GeoMath.DistanceNm(flight.Aircraft.Position, new LatLon(lat, lon)), 0, 1);
    }

    private static CommandBlock LastUnapplied(Flight flight) => flight.Aircraft.Queue.Blocks.Last(block => !block.IsApplied);

    /// <summary>With the direct still running a typed via takes the rest of the line with the leg; a fired one takes the speed.</summary>
    [Theory]
    [InlineData("DVIA", "at PITTS: SPD 210, SQ 1234", new string[0])]
    [InlineData("AT OAK DVIA", "at PITTS: SPD 210", new[] { "at PITTS: SQ 1234" })]
    public void Via_OnARunningDirect(string via, string lost, string[] left)
    {
        Flight flight = OnRoute();
        Send(flight, "DCT OAK FESIK; AT PITTS SPD 210; SQ 1234");
        OnProcedures(flight);

        Send(flight, via);
        TickUntil(flight, () => !IsOnRoute(flight, "OAK"));

        Assert.Equal([$"{Callsign} queue cleared by DVIA (lost: {lost})"], flight.Warnings);
        Assert.Equal(left, Waiting(flight));
    }

    [Fact]
    public void Via_KeepsASpeedOnAnotherConditionAndOneInItsOwnLine()
    {
        Flight flight = OnRoute();
        Send(flight, "LV 150 SPD 210");
        OnProcedures(flight);

        Send(flight, "DVIA; AT PITTS SPD 230");
        Tick(flight, 1);

        Assert.Empty(flight.Warnings);
        Assert.Equal(["at 15000ft: SPD 210", "at PITTS: SPD 230"], Waiting(flight));
    }

    // ---- What still waits for a fix of the route once the direct is finished ----

    private static Flight PastFesik(string line, int reactionDelaySeconds = 0)
    {
        Flight flight = Airborne("OAK V6 SAC", reactionDelaySeconds);
        Send(flight, "DCT OAK");
        Tick(flight, reactionDelaySeconds + 1);
        Send(flight, line);
        TickUntil(flight, () => !IsOnRoute(flight, "FESIK"));
        Assert.True(IsOnRoute(flight, "PITTS"));
        Assert.Empty(flight.Warnings);
        return flight;
    }

    [Theory]
    [InlineData("FH 270")]
    [InlineData("TL 360")]
    [InlineData("DCTF SUNOL")]
    public void LeavingTheRoute_DropsThePartWaitingForAFixOnIt(string command)
    {
        Flight flight = PastFesik("DCT FESIK; AT PITTS CM 100");

        Send(flight, command);
        Tick(flight, 1);

        Assert.Equal([ClimbLostTo(command)], flight.Warnings);
        Assert.Empty(Waiting(flight));
    }

    [Fact]
    public void LeavingTheRoute_DropsWhatStandsBehindThatPart()
    {
        Flight flight = PastFesik("DCT FESIK; AT PITTS CM 100; SPD 210");

        Send(flight, "FH 270");
        Tick(flight, 1);

        Assert.Equal([$"{Callsign} queue cleared by FH 270 (lost: at PITTS: CM 10000, SPD 210)"], flight.Warnings);
        Assert.Empty(Waiting(flight));
    }

    [Theory]
    [InlineData("ADCT SAC", "CM 100", "CM 10000")]
    [InlineData("ADCTF SUNOL", "CM 100", "CM 10000")]
    [InlineData("DEPART RYMAR 270", "CM 100", "CM 10000")]
    [InlineData("SPD 230", "CM 100", "CM 10000")]
    [InlineData("CVIA", "SQ 4321", "SQ 4321")]
    [InlineData("DVIA", "SQ 4321", "SQ 4321")]
    [InlineData("DVXM 230", "SQ 4321", "SQ 4321")]
    public void KeepingTheRoute_DropsNothing(string command, string part, string waiting)
    {
        Flight flight = PastFesik($"DCT FESIK; AT PITTS {part}");
        OnProcedures(flight);

        Send(flight, command);
        Tick(flight, 1);

        Assert.DoesNotContain(flight.Warnings, warning => warning.Contains("queue cleared", StringComparison.Ordinal));
        Assert.Contains($"at PITTS: {waiting}", Waiting(flight));
    }

    /// <summary>Gives the aircraft a SID and a STAR, so a climb via and a descend via are accepted; its route stays.</summary>
    private static void OnProcedures(Flight flight)
    {
        flight.Aircraft.FlightPlan.Destination = "KSMF";
        flight.Aircraft.Procedure.ActiveSidId = "CNDEL5";
        flight.Aircraft.Procedure.ActiveStarId = "SLMMR5";
    }

    [Theory]
    [InlineData("CVIA", "SQ 4321", "SQ 4321")]
    [InlineData("DVIA", "SQ 4321", "SQ 4321")]
    [InlineData("DVXM 230", "SQ 4321", "SQ 4321")]
    public void KeepingTheRouteOnACondition_DropsNothing(string command, string part, string waiting)
    {
        Flight flight = PastFesik($"DCT FESIK; AT PITTS {part}");
        OnProcedures(flight);
        Send(flight, $"AT COLLI {command}");
        CommandBlock via = LastBlock(flight);

        TickUntil(flight, () => !IsOnRoute(flight, "COLLI"));

        Assert.True(via.IsApplied);
        Assert.Empty(flight.Warnings);
        Assert.Contains($"at PITTS: {waiting}", Waiting(flight));
    }

    [Fact]
    public void DepartShortOfTheFix_DropsThePartWaitingBeyondIt()
    {
        Flight flight = PastFesik("DCT FESIK; AT PITTS CM 100; SPD 210");

        Send(flight, "DEPART COLLI 270");
        Tick(flight, 1);

        Assert.Equal([$"{Callsign} queue cleared by DEPART COLLI 270 (lost: at PITTS: CM 10000, SPD 210)"], flight.Warnings);
    }

    [Fact]
    public void DepartAtTheFix_KeepsThePartWaitingThere()
    {
        Flight flight = PastFesik("DCT FESIK; AT COLLI CM 100");
        CommandBlock climb = LastBlock(flight);

        Send(flight, "DEPART COLLI 270");
        TickUntil(flight, () => climb.IsApplied);

        Assert.Empty(flight.Warnings);
        Assert.Equal(10000, flight.Aircraft.Targets.AssignedAltitude);
    }

    [Theory]
    [InlineData("AT PITTS CM 100", true)]
    [InlineData("AT COLLI CM 100", false)]
    public void DepartOnACondition_DropsOnlyThePartWaitingBeyondIt(string part, bool isLost)
    {
        Flight flight = OnRoute();
        Send(flight, $"DCT FESIK; {part}");
        Send(flight, "AT FESIK DEPART COLLI 270");
        TickUntil(flight, () => !IsOnRoute(flight, "FESIK"));
        Tick(flight, 1);
        Assert.Equal(["COLLI"], Names(flight));

        string[] expected = isLost ? [ClimbLostTo("DEPART COLLI 270")] : [];
        Assert.Equal(expected, flight.Warnings);
        Assert.Equal(!isLost, Waiting(flight).Contains("at COLLI: CM 10000"));
    }

    [Fact]
    public void LeavingTheRoute_KeepsAPartWaitingForAnAltitude()
    {
        Flight flight = PastFesik("DCT FESIK; LV 100 SPD 250");

        Send(flight, "FH 270");
        Tick(flight, 1);

        Assert.Empty(flight.Warnings);
        Assert.Single(Waiting(flight));
    }

    /// <summary>COLLI is past the direct's fix; at FESIK itself the heading fires as the direct finishes.</summary>
    [Theory]
    [InlineData("AT COLLI FH 270")]
    [InlineData("AT FESIK FH 270")]
    [InlineData("AT COLLI DCTF SUNOL")]
    public void LeavingTheRouteOnACondition_DropsTheSameParts(string conditional)
    {
        Flight flight = OnRoute();
        Send(flight, "DCT FESIK; AT PITTS CM 100; SPD 210");
        Send(flight, conditional);

        TickUntil(flight, () => !IsOnRoute(flight, "PITTS"));
        Tick(flight, 1);

        Assert.Equal([$"{Callsign} queue cleared by {conditional} (lost: at PITTS: CM 10000, SPD 210)"], flight.Warnings);
        Assert.Empty(Waiting(flight));
    }

    [Fact]
    public void LeavingTheRouteAfterAReactionDelay_WarnsAtIssue()
    {
        Flight flight = PastFesik("DCT FESIK; AT PITTS CM 100", reactionDelaySeconds: 5);

        Send(flight, "FH 270");
        Tick(flight, 1);

        Assert.Null(flight.Aircraft.Targets.AssignedMagneticHeading);
        Assert.Equal([ClimbLostTo("FH 270")], flight.Warnings);
        Assert.Empty(Waiting(flight));
    }

    [Fact]
    public void DepartAfterAReactionDelay_DropsThePartWaitingBeyondIt()
    {
        Flight flight = PastFesik("DCT FESIK; AT PITTS CM 100", reactionDelaySeconds: 5);

        Send(flight, "DEPART COLLI 270");
        Tick(flight, 7);

        Assert.Equal([ClimbLostTo("DEPART COLLI 270")], flight.Warnings);
    }

    [Fact]
    public void RestoredPastTheFix_DropsTheSamePart()
    {
        Flight restored = Restored(PastFesik("DCT FESIK; AT PITTS CM 100"));

        Send(restored, "FH 270");
        Tick(restored, 1);

        Assert.Equal([ClimbLostTo("FH 270")], restored.Warnings);
        Assert.Empty(Waiting(restored));
    }
}
