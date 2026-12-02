using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3096 (GitHub #1420): SKW5299 spawned with the preset <c>CFIX TTE 140; AT TTE WAIT 170 DM 110; RNS</c>; the
/// controller's typed <c>WAIT 180; HO F1F</c> wiped the two queued AT-TTE blocks ("queue cleared by WAIT 180 (lost: …)")
/// and the handoff went out at once. Owner ruling: the handoff is held behind the wait like any block after a <c>;</c>
/// WAIT, and the queued preset blocks stay queued. A WAIT instructs no axis, so it conflicts with nothing queued.
/// <para>
/// One case per row of the debugger's group A table (commands whose fired dimension is None) and of its
/// "WAIT n; coordination unit" table, each asserting the row's expected value against the two queued AT-TTE blocks.
/// </para>
/// </summary>
public class Yaat3096WaitThenHandoffTests
{
    private const string Callsign = "SKW5299";
    private const string Preset = "CFIX TTE 140; AT TTE WAIT 170 DM 110; RNS";
    private const string OakTwrPositionId = "01GEAMB98RKCPP9HCNPW5AVDA5";
    private const string Departure = "SWA1234";
    private static readonly string[] Kept = ["at TTE: WAIT 170, DM 11000", "at TTE: RNS"];
    private static readonly TrackOwner Student = TrackOwner.CreateStars("OAK_TWR", "OAK", 3, "T");
    private static readonly TrackOwner Nct4U = TrackOwner.CreateStars("NCT_4U", "NCT", 4, "U");

    /// <summary>One IFR departure parked on the OAK field, for the coordination list POAK.</summary>
    private const string DepartureAtOak = """
        {
          "id": "yaat-3096-departure",
          "name": "One departure at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SWA1234",
              "aircraftType": "B738",
              "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates",
                "coordinates": { "lat": 37.7213, "lon": -122.2208 },
                "altitude": 9,
                "heading": 290,
                "speed": 0
              },
              "flightplan": {
                "rules": "IFR",
                "departure": "KOAK",
                "destination": "KSFO",
                "cruiseAltitude": 35000,
                "cruiseSpeed": 250,
                "route": "",
                "remarks": "",
                "aircraftType": "B738"
              },
              "presetCommands": [],
              "spawnDelay": 0,
              "airportId": "OAK",
              "difficulty": "Easy"
            }
          ]
        }
        """;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public Yaat3096WaitThenHandoffTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>An IFR arrival 25 nm west of TTE at 14,000, tracked by the student, with the issue's preset dispatched.</summary>
    private (SimulationEngine Engine, AircraftState Aircraft)? Arrival()
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AddPositions(engine.Scenario!);

        (double tteLat, double tteLon) = NavigationDatabase.Instance.GetFixPosition("TTE")!.Value;
        (double lat, double lon) = GeoMath.ProjectPoint(tteLat, tteLon, new TrueHeading(270), 25);
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "CRJ2",
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(90),
            Altitude = 14000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Departure = "KSFO",
                Destination = "KFAT",
            },
        };
        aircraft.Track.Owner = Student;
        engine.World.AddAircraft(aircraft);
        engine.DispatchPresetCommands(
            new LoadedAircraft { State = aircraft, PresetCommands = [new PresetCommand { Command = Preset, TimeOffset = 0 }] }
        );
        engine.TickOneSecond();
        aircraft.PendingWarnings.Clear();
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        return (engine, aircraft);
    }

    /// <summary>The VFR C172 on a 4 nm final to 28R (no instrument approach), tracked by the student, with an ATFN block queued.</summary>
    private (SimulationEngine Engine, AircraftState Aircraft)? OnFinal()
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, _zoa, 7, []);
        AddPositions(engine.Scenario!);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.Track.Owner = Student;
        CommandResult queued = engine.Actions.Issue(new ActionInput(AiTestFixture.Callsign, "ATFN 2 SQ 1234", "conn-1", "XX", Baked: null)).Result;
        Assert.True(queued.Success, queued.Message);
        aircraft.PendingWarnings.Clear();
        return (engine, aircraft);
    }

    /// <summary>The student at OAK_TWR (3T) with NCT_4U (4U) staffed beside it.</summary>
    private static void AddPositions(SimScenarioState scenario)
    {
        scenario.StudentPosition = Student;
        scenario.StudentTcp = new Tcp(3, "T", "tcp-oak-twr", null);
        scenario.AtcPositions.Add(
            new ResolvedAtcPosition
            {
                Source = new ScenarioAtc(),
                Owner = Nct4U,
                Tcp = new Tcp(4, "U", "tcp-nct-4u", null),
            }
        );
    }

    /// <summary>The OAK departure with ZOA's real OAK_TWR (3O, POAK's sender) as the student.</summary>
    private SimulationEngine? CoordinationEngine()
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(DepartureAtOak, _zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = _zoa.ResolvePosition(OakTwrPositionId);
        scenario.StudentTcp = _zoa.GetTcpForPosition(OakTwrPositionId);
        engine.InitializeFromArtcc();
        Assert.True(scenario.CoordinationChannels.ContainsKey("POAK"), "POAK should carry a coordination channel from the ZOA tree");
        return engine;
    }

    private static string[] PendingPresetBlocks(AircraftState aircraft) =>
        [.. aircraft.Queue.Blocks.Where(b => !b.IsApplied).Select(b => string.IsNullOrEmpty(b.Description) ? b.NaturalDescription : b.Description)];

    private static CommandResult Issue(SimulationEngine engine, string command) => Issue(engine, Callsign, command);

    private static CommandResult Issue(SimulationEngine engine, string callsign, string command) =>
        engine.Actions.Issue(new ActionInput(callsign, command, "conn-1", "XX", Baked: null)).Result;

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static void AssertNoQueueClear(AircraftState aircraft) =>
        Assert.DoesNotContain(aircraft.PendingWarnings, w => w.Contains("queue cleared", StringComparison.OrdinalIgnoreCase));

    private static bool HandedOffTo4U(AircraftState aircraft) => aircraft.Track.HandoffPeer?.MatchesPosition(Nct4U) == true;

    private static string[] Records(SimulationEngine engine) => [.. engine.Scenario!.ActionLog.OfType<RecordedCommand>().Select(r => r.Command)];

    // ---- Group A: commands whose fired dimension is None ----

    /// <summary>
    /// A WAIT with nothing behind it, alone or after a peeled transparent head, claims no axis: the queued AT-TTE blocks
    /// stay and no "queue cleared" warning is raised.
    /// </summary>
    [Theory]
    [InlineData("WAIT 180")]
    [InlineData("WAITD 3")]
    [InlineData("SQ 1200; WAIT 30")]
    [InlineData("IDENT; WAIT 30")]
    public void BareWait_KeepsTheQueuedPresetBlocks(string command)
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, command);

        Assert.True(result.Success, result.Message);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>A bare WAIT leaves a pending WAIT deferral alone: the deferred descent still fires.</summary>
    [Fact]
    public void BareWait_KeepsAPendingWaitDeferral()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        engine.DispatchPresetCommands(
            new LoadedAircraft { State = aircraft, PresetCommands = [new PresetCommand { Command = "WAIT 20 DM 120", TimeOffset = 0 }] }
        );
        Assert.Single(aircraft.DeferredDispatches);

        CommandResult result = Issue(engine, "WAIT 60");

        Assert.True(result.Success, result.Message);
        Assert.Single(aircraft.DeferredDispatches);
        Tick(engine, 22);
        Assert.Equal(12000, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>A WAIT leading a payload defers it, and the triggered blocks survive both the issue and the fire.</summary>
    [Theory]
    [InlineData("WAIT 180 DM 050")]
    [InlineData("WAIT 180; DM 050")]
    [InlineData("SQ 1200, WAIT 30")]
    [InlineData("WAIT 30; WAIT 10")]
    public void LeadingWaitWithAPayload_KeepsTheQueueAtIssueAndAtFire(string command)
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, command);

        Assert.True(result.Success, result.Message);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        Tick(engine, 182);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>A conditioned WAIT is one more triggered block, additive to the queue.</summary>
    [Fact]
    public void ConditionedWait_IsQueuedBesideThePresetBlocks()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, "AT TTE WAIT 30");

        Assert.True(result.Success, result.Message);
        Assert.Equal([.. Kept, "at TTE: WAIT 30"], PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>The comma forms the parser refuses, a lone ASSUME and the unsupported verbs touch nothing.</summary>
    [Theory]
    [InlineData("WAIT 30, SQ 1200", "Failed to parse")]
    [InlineData("WAIT 180, HO 4U", "Failed to parse")]
    [InlineData("ASSUME", "not live traffic")]
    [InlineData("PS abc", "not yet supported")]
    [InlineData("MLS 99", "not yet supported")]
    public void RefusedLine_KeepsTheQueue(string command, string reason)
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, command);

        Assert.False(result.Success, result.Message);
        Assert.Contains(reason, result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>SPDN RFAS seizes the speed axis like SPDN 200: the altitude block stays, the speed-touching RNS goes.</summary>
    [Fact]
    public void ForcedFinalApproachSpeed_SupersedesOnlyTheSpeedBlock()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, "SPDN RFAS");

        Assert.True(result.Success, result.Message);
        Assert.Equal(["at TTE: WAIT 170, DM 11000"], PendingPresetBlocks(aircraft));
        Assert.Contains(aircraft.PendingWarnings, w => w.Contains("lost: at TTE: RNS", StringComparison.Ordinal));
    }

    /// <summary>
    /// SPDN RFAS is SPDN with the type's final approach speed: like SPDN it seizes the speed axis and nothing else.
    /// </summary>
    [Fact]
    public void ForcedFinalApproachSpeed_SeizesTheSpeedAxisOnly()
    {
        ParsedCommand forced = CommandParser.Parse("SPDN RFAS").Value!;

        Assert.Equal(CommandDimension.Speed, CommandDescriber.GetCommandDimension(forced));
    }

    /// <summary>A typed WARP is a teleport that starts the aircraft over: it still wipes the queue, with the warning.</summary>
    [Fact]
    public void Warp_StillWipesTheQueue()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, "WARP TTE270010 090 140 250");

        Assert.True(result.Success, result.Message);
        Assert.Empty(PendingPresetBlocks(aircraft));
        Assert.Contains(aircraft.PendingWarnings, w => w.Contains("queue cleared by WARP", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A ground warp starts the aircraft over too: a pending WAIT taxi and a queued conditional are both gone, with the
    /// queue-clear warning naming the queued block.
    /// </summary>
    [Fact]
    public void GroundWarp_StillWipesTheQueueAndThePendingWait()
    {
        if (CoordinationEngine() is not { } engine)
        {
            return;
        }

        AircraftState departure = engine.FindAircraft(Departure)!;
        engine.DispatchPresetCommands(
            new LoadedAircraft { State = departure, PresetCommands = [new PresetCommand { Command = "WAIT 60 TAXI B3 B", TimeOffset = 0 }] }
        );
        Assert.Single(departure.DeferredDispatches);
        CommandResult queued = Issue(engine, Departure, "LV 2000 SQ 1234");
        Assert.True(queued.Success, queued.Message);
        Assert.NotEmpty(PendingPresetBlocks(departure));
        departure.PendingWarnings.Clear();

        CommandResult result = Issue(engine, Departure, "WARPG B B3");

        Assert.True(result.Success, result.Message);
        Assert.Empty(departure.DeferredDispatches);
        Assert.Empty(PendingPresetBlocks(departure));
        Assert.Contains(departure.PendingWarnings, w => w.Contains("queue cleared by WARPG B B3 (lost: ", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A pushback refuses a bare WAIT as it always has; the queued taxi behind the push is untouched.</summary>
    [Fact]
    public void BareWaitDuringPushback_IsRefusedAndKeepsTheQueue()
    {
        if (CoordinationEngine() is not { } engine)
        {
            return;
        }

        AircraftState departure = engine.FindAircraft(Departure)!;
        CommandResult push = Issue(engine, Departure, "PUSH; TAXI B3 HS B");
        Assert.True(push.Success, push.Message);
        engine.TickOneSecond();
        PushbackPhase pushback = Assert.IsType<PushbackPhase>(departure.Phases?.CurrentPhase);
        string[] queued = PendingPresetBlocks(departure);
        Assert.NotEmpty(queued);

        CommandResult result = Issue(engine, Departure, "WAIT 30");

        Assert.False(result.Success, result.Message);
        Assert.Same(pushback, departure.Phases?.CurrentPhase);
        Assert.Equal(queued, PendingPresetBlocks(departure));
        AssertNoQueueClear(departure);
    }

    // ---- "WAIT n; coordination unit" ----

    /// <summary>
    /// The issue's line. The handoff is not offered at issue time nor one second before the wait ends, is offered once it
    /// ends, the preset blocks are still queued throughout, and the line records once as typed.
    /// </summary>
    [Fact]
    public void WaitThenHandoff_HoldsTheHandoffBehindTheWait_AndKeepsTheQueue()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, "WAIT 180; HO 4U");

        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.Equal(180, Assert.Single(aircraft.DeferredDispatches).RemainingSeconds);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
        Assert.Equal(["WAIT 180; HO 4U"], Records(engine));

        Tick(engine, 179);
        Assert.Null(aircraft.Track.HandoffPeer);

        Tick(engine, 2);
        Assert.True(HandedOffTo4U(aircraft), $"handoff peer after the wait: {aircraft.Track.HandoffPeer}");
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
    }

    /// <summary>The raw comma-less form (what a preset or a direct line sends) behaves the same and records as typed.</summary>
    [Fact]
    public void RawWaitHandoff_HoldsTheHandoffBehindTheWait()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Assert.True(Issue(engine, "WAIT 180 HO 4U").Success);
        Assert.Equal(["WAIT 180 HO 4U"], Records(engine));

        Tick(engine, 179);
        Assert.Null(aircraft.Track.HandoffPeer);
        Tick(engine, 2);
        Assert.True(HandedOffTo4U(aircraft));
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>A distance wait holds the handoff for the 3 nm (about 36 s at 250 KIAS and 14,000 ft) in both client forms.</summary>
    [Theory]
    [InlineData("WAITD 3; HO 4U")]
    [InlineData("WAITD 3, HO 4U")]
    public void DistanceWaitThenHandoff_HoldsTheHandoffForTheDistance(string command)
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, command);

        Assert.True(result.Success, result.Message);
        DeferredDispatch deferral = Assert.Single(aircraft.DeferredDispatches);
        Assert.True(deferral.IsDistanceBased);
        Assert.Equal(3, deferral.RemainingDistanceNm);
        Assert.Null(aircraft.Track.HandoffPeer);
        Tick(engine, 20);
        Assert.Null(aircraft.Track.HandoffPeer);
        Tick(engine, 40);
        // 4U may already have accepted the handoff by now, so the track is either offered to 4U or 4U's.
        Assert.True(
            HandedOffTo4U(aircraft) || (aircraft.Track.Owner?.MatchesPosition(Nct4U) == true),
            $"after 3 nm: peer {aircraft.Track.HandoffPeer}, owner {aircraft.Track.Owner}"
        );
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>A handoff behind a fix condition is one more triggered block.</summary>
    [Fact]
    public void FixConditionedHandoff_IsQueuedBesideThePresetBlocks()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Assert.True(Issue(engine, "AT TTE HO 4U").Success);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.Equal([.. Kept, "at TTE: HO 4U"], PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>A handoff and a scratchpad in the held block both go out when the wait ends.</summary>
    [Fact]
    public void WaitThenHandoffAndScratchpad_BothWaitForTheWait()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Assert.True(Issue(engine, "WAIT 180; HO 4U, SP1 ABC").Success);

        Tick(engine, 179);
        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.NotEqual("ABC", aircraft.Stars.Scratchpad1);
        Tick(engine, 2);
        Assert.True(HandedOffTo4U(aircraft));
        Assert.Equal("ABC", aircraft.Stars.Scratchpad1);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
    }

    /// <summary>A handoff then a descent: the handoff at the wait's end, the descent one block later, the AT-TTE blocks kept.</summary>
    [Fact]
    public void WaitThenHandoffThenDescent_RunInOrderAfterTheWait()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Assert.True(Issue(engine, "WAIT 180; HO 4U; DM 050").Success);

        Tick(engine, 179);
        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.NotEqual(5000, aircraft.Targets.AssignedAltitude);
        Tick(engine, 4);
        Assert.True(HandedOffTo4U(aircraft));
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
    }

    /// <summary>A scratchpad alone behind the wait.</summary>
    [Fact]
    public void WaitThenScratchpad_WritesItWhenTheWaitEnds()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Assert.True(Issue(engine, "WAIT 180; SP1 ABC").Success);

        Tick(engine, 179);
        Assert.NotEqual("ABC", aircraft.Stars.Scratchpad1);
        Tick(engine, 2);
        Assert.Equal("ABC", aircraft.Stars.Scratchpad1);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>A point-out behind the wait.</summary>
    [Fact]
    public void WaitThenPointout_PointsOutWhenTheWaitEnds()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Assert.True(Issue(engine, "WAIT 180; PO 4U").Success);

        Tick(engine, 179);
        Assert.Null(aircraft.Track.Pointout);
        Tick(engine, 2);
        Assert.Equal("4U", aircraft.Track.Pointout?.Recipient.ToString());
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>A strip annotation behind the wait is deferred whole: one deferral, the queue kept.</summary>
    [Fact]
    public void WaitThenAnnotate_IsDeferredWhole()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        CommandResult result = Issue(engine, "WAIT 180; AN 1 X");

        Assert.True(result.Success, result.Message);
        Assert.StartsWith("Will execute in 180s", result.Message, StringComparison.Ordinal);
        Assert.Equal(180, Assert.Single(aircraft.DeferredDispatches).RemainingSeconds);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>Two waits in one line: the handoff after the first, the scratchpad after the second.</summary>
    [Fact]
    public void ChainedWaits_HoldEachSpecialBehindItsOwnWait()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Assert.True(Issue(engine, "WAIT 30; HO 4U; WAIT 30; SP1 ABC").Success);

        Tick(engine, 29);
        Assert.Null(aircraft.Track.HandoffPeer);
        Tick(engine, 2);
        Assert.True(HandedOffTo4U(aircraft));
        Tick(engine, 27);
        Assert.NotEqual("ABC", aircraft.Stars.Scratchpad1);
        Tick(engine, 5);
        Assert.Equal("ABC", aircraft.Stars.Scratchpad1);
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
    }

    /// <summary>A deferred TRACK acts as the issuer, so the untracked aircraft is the student's when the wait ends.</summary>
    [Fact]
    public void WaitThenTrack_TracksAsTheIssuerWhenTheWaitEnds()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        aircraft.Track.Owner = null;

        CommandResult result = Issue(engine, "WAIT 30; TRACK");

        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.Track.Owner);
        Tick(engine, 29);
        Assert.Null(aircraft.Track.Owner);
        Tick(engine, 2);
        Assert.True(aircraft.Track.Owner?.MatchesPosition(Student), $"owner after the wait: {aircraft.Track.Owner}");
        Assert.Equal(Kept, PendingPresetBlocks(aircraft));
    }

    /// <summary>A release behind a wait goes on the list when the wait ends, acting as the issuer.</summary>
    [Fact]
    public void WaitThenRelease_ReleasesWhenTheWaitEnds()
    {
        if (CoordinationEngine() is not { } engine)
        {
            return;
        }

        CommandResult result = Issue(engine, Departure, "WAIT 30; RD POAK");

        Assert.True(result.Success, result.Message);
        Assert.Empty(engine.Scenario!.CoordinationChannels["POAK"].Items);
        Tick(engine, 29);
        Assert.Empty(engine.Scenario!.CoordinationChannels["POAK"].Items);
        Tick(engine, 2);
        Assert.Equal(Departure, Assert.Single(engine.Scenario!.CoordinationChannels["POAK"].Items).AircraftId);
    }

    /// <summary>A release mixed with an aviation command after a wait keeps today's split: the release goes out at once.</summary>
    [Fact]
    public void WaitThenReleaseAndDescent_KeepsTheSplit()
    {
        if (CoordinationEngine() is not { } engine)
        {
            return;
        }

        Assert.True(CompoundPolicy.TrySplitSpecialCompound("WAIT 30; RD POAK; DM 050", out List<CompoundUnit>? units));
        Assert.Equal(["WAIT 30", "RD POAK", "DM 050"], units.Select(u => u.Text.Trim()));

        CommandResult result = Issue(engine, Departure, "WAIT 30; RD POAK; DM 050");

        // Each unit answers as it always has: the release goes on the list at once, and the parked departure refuses
        // the descent as it does the WAIT.
        Assert.Contains($"Released {Departure} on list POAK", result.Message, StringComparison.Ordinal);
        Assert.Equal(Departure, Assert.Single(engine.Scenario!.CoordinationChannels["POAK"].Items).AircraftId);
        Assert.NotEqual(5000, engine.FindAircraft(Departure)!.Targets.AssignedAltitude);
        Assert.Empty(engine.FindAircraft(Departure)!.DeferredDispatches);
    }

    /// <summary>A TDLS verb after a wait keeps today's split: no fire route exists for one, so it queues the clearance at once.</summary>
    [Fact]
    public void WaitThenTdlsQueue_KeepsTheSplit()
    {
        Assert.True(CompoundPolicy.TrySplitSpecialCompound("WAIT 30; TDLSQ", out List<CompoundUnit>? units));
        Assert.Equal(["WAIT 30", "TDLSQ"], units.Select(u => u.Text.Trim()));

        if (CoordinationEngine() is not { } engine)
        {
            return;
        }

        Issue(engine, Departure, "WAIT 30; TDLSQ");

        Assert.Single(engine.Tdls.Items);
        Assert.Empty(engine.FindAircraft(Departure)!.DeferredDispatches);
    }

    /// <summary>
    /// A bare TRACK outside one all-track block would fire without the issuer's identity, so the line keeps today's
    /// split: TRACK runs at once as the issuer, and the descent or scratchpad as before.
    /// </summary>
    [Theory]
    [InlineData("WAIT 30; TRACK; DM 050", new[] { "WAIT 30", "TRACK", "DM 050" })]
    [InlineData("WAIT 30; TRACK; SP1 ABC", new[] { "WAIT 30", "TRACK", "SP1 ABC" })]
    [InlineData("WAIT 30; TRACK, DM 050", new[] { "WAIT 30", "TRACK", "DM 050" })]
    public void WaitThenTrackMixed_KeepsTheSplit(string command, string[] expectedUnits)
    {
        Assert.True(CompoundPolicy.TrySplitSpecialCompound(command, out List<CompoundUnit>? units));
        Assert.Equal(expectedUnits, units.Select(u => u.Text.Trim()));

        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        aircraft.Track.Owner = null;

        Issue(engine, command);

        Assert.True(aircraft.Track.Owner?.MatchesPosition(Student), $"owner at issue: {aircraft.Track.Owner}");
        Assert.Empty(aircraft.DeferredDispatches);
        if (command.Contains("DM 050", StringComparison.Ordinal))
        {
            Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        }
        else
        {
            Assert.Equal("ABC", aircraft.Stars.Scratchpad1);
        }
    }

    /// <summary>A free-text message after a wait keeps today's split, so the message's words are never parsed as commands.</summary>
    [Fact]
    public void WaitThenFreeText_KeepsTheSplit()
    {
        Assert.True(CompoundPolicy.TrySplitSpecialCompound("WAIT 30; RDTXT /1 HOLD, GO", out List<CompoundUnit>? units));

        Assert.Equal(["WAIT 30", "RDTXT /1 HOLD, GO"], units.Select(u => u.Text.Trim()));
    }

    /// <summary>A line not led by a WAIT still splits: the handoff goes out at once beside the descent.</summary>
    [Fact]
    public void DescentThenHandoff_IsUnchanged()
    {
        if (Arrival() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Assert.True(Issue(engine, "DM 050; HO 4U").Success);

        Assert.True(HandedOffTo4U(aircraft));
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
    }

    // ---- Phase ----

    /// <summary>
    /// On a VFR final with no instrument approach a bare WAIT neither cancels the approach nor clears the queued ATFN block.
    /// </summary>
    [Fact]
    public void BareWaitOnAVfrFinal_KeepsThePhaseAndTheQueue()
    {
        if (OnFinal() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Phase? before = aircraft.Phases?.CurrentPhase;
        string[] queued = PendingPresetBlocks(aircraft);
        Assert.NotNull(before);
        Assert.NotEmpty(queued);

        CommandResult result = Issue(engine, AiTestFixture.Callsign, "WAIT 30");

        Assert.True(result.Success, result.Message);
        Assert.Same(before, aircraft.Phases?.CurrentPhase);
        Assert.Equal(queued, PendingPresetBlocks(aircraft));
        Assert.DoesNotContain(aircraft.PendingWarnings, w => w.Contains("cancelled by", StringComparison.OrdinalIgnoreCase));
        AssertNoQueueClear(aircraft);
    }

    /// <summary>On the same final, the wait-held handoff defers and leaves the phase and the queue untouched.</summary>
    [Fact]
    public void WaitThenHandoffOnAVfrFinal_KeepsThePhaseAndHoldsTheHandoff()
    {
        if (OnFinal() is not ({ } engine, { } aircraft))
        {
            return;
        }

        Phase? before = aircraft.Phases?.CurrentPhase;
        string[] queued = PendingPresetBlocks(aircraft);

        CommandResult result = Issue(engine, AiTestFixture.Callsign, "WAIT 30; HO 4U");

        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.Same(before, aircraft.Phases?.CurrentPhase);
        Assert.Equal(queued, PendingPresetBlocks(aircraft));
        Assert.DoesNotContain(aircraft.PendingWarnings, w => w.Contains("cancelled by", StringComparison.OrdinalIgnoreCase));
        Tick(engine, 29);
        Assert.Null(aircraft.Track.HandoffPeer);
        Tick(engine, 2);
        Assert.True(HandedOffTo4U(aircraft));
    }
}
