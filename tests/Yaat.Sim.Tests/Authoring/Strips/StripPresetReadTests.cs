using System.Text.Json;
using Xunit;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Tests.Authoring.Strips;

/// <summary>
/// The Read classifier over the matcher examples: owned steps are one strip command in the editor's spelling, anything
/// else holding a strip command is external, and the rest is no step. Expected values come from the parser's record,
/// and the aircraft decides whether the full-strip forms carry the arrival id.
/// </summary>
public class StripPresetReadTests
{
    private const string ArrivalId = "ARRIVAL_CS";
    private const string AirborneArrivalId = "ARRIVAL_ASA451";

    private static readonly StartingConditions Airborne = new()
    {
        Type = "Coordinates",
        Coordinates = new ScenarioCoordinates { Lat = 37.85, Lon = -122.3 },
        Altitude = 6000,
        Speed = 250,
    };

    private static readonly StartingConditions Parked = new() { Type = "Parking", Parking = "A1" };

    private static readonly StartingConditions OnRunway = new() { Type = "OnRunway", Runway = "30" };

    private static readonly StartingConditions Ground = new()
    {
        Type = "Coordinates",
        Coordinates = new ScenarioCoordinates { Lat = 37.7213, Lon = -122.2208 },
        Altitude = 9,
        Speed = 0,
    };

    public StripPresetReadTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>An aircraft airborne and filed out of the primary airport: never an arrival.</summary>
    private static ScenarioAircraft Departure() => Aircraft("KOAK", "KSEA", Airborne, "CS");

    /// <summary>An aircraft airborne and filed into the primary airport: an arrival.</summary>
    private static ScenarioAircraft Arrival() => Aircraft("KSEA", "KOAK", Airborne, "CS");

    private static ScenarioAircraft Aircraft(string departure, string destination, StartingConditions conditions, string callsign)
    {
        return new ScenarioAircraft
        {
            Id = "a1",
            AircraftId = callsign,
            AircraftType = "B738",
            StartingConditions = conditions,
            FlightPlan = new ScenarioFlightPlan
            {
                Rules = "IFR",
                Departure = departure,
                Destination = destination,
                CruiseAltitude = 35000,
            },
        };
    }

    private static ParsedCommand ParseOne(string command)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return Assert.Single(Assert.Single(parsed.Value!.Blocks).Commands);
    }

    private static (IReadOnlyList<StripStep> Owned, IReadOnlyList<StripStep> External) Read(
        string command,
        ScenarioAircraft? aircraft = null,
        string? primaryAirportId = "OAK",
        int timeOffset = 42
    )
    {
        ScenarioAircraft target = aircraft ?? Departure();
        target.PresetCommands =
        [
            new PresetCommand
            {
                Id = "P1",
                Command = command,
                TimeOffset = timeOffset,
            },
        ];
        return StripPresets.Read(target, primaryAirportId, []);
    }

    private static StripStep Owned(string command, ScenarioAircraft? aircraft = null)
    {
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = Read(command, aircraft);
        Assert.Empty(external);
        StripStep step = Assert.Single(owned);
        Assert.Equal("P1", step.PresetId);
        Assert.Equal(42, step.TimeOffsetSeconds);
        Assert.Null(step.SourceText);
        return step;
    }

    private static StripStep External(string command, ScenarioAircraft? aircraft = null)
    {
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = Read(command, aircraft);
        Assert.Empty(owned);
        StripStep step = Assert.Single(external);
        Assert.Equal("P1", step.PresetId);
        Assert.Equal(command, step.SourceText);
        Assert.NotNull(step.DerivedTimeSeconds);
        return step;
    }

    private static void AssertNoStep(string command)
    {
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = Read(command);
        Assert.Empty(owned);
        Assert.Empty(external);
    }

    private static void AssertAnnotate(string command, StripStep step)
    {
        var record = (StripAnnotateCommand)ParseOne(command);
        Assert.Equal(StripStepKind.Annotate, step.Kind);
        Assert.Equal(record.Box, step.Box!.Canonical);
        Assert.Equal(record.Text, step.Text);
    }

    [Fact]
    public void An10_IsOwned() => AssertAnnotate("AN 10 X", Owned("AN 10 X"));

    [Fact]
    public void An8a_IsOwned() => AssertAnnotate("AN 8a X", Owned("AN 8a X"));

    [Fact]
    public void An8BUpper_IsOwned() => AssertAnnotate("AN 8B x", Owned("AN 8B x"));

    [Fact]
    public void AnArrivalId_IsOwnedForThatArrival() => AssertAnnotate("AN ARRIVAL_CS 10 X", Owned("AN ARRIVAL_CS 10 X", Arrival()));

    [Fact]
    public void An1_ReadsAsBox1AndIsWrittenBackAsAn10()
    {
        StripStep step = Owned("AN 1 x");
        AssertAnnotate("AN 1 x", step);

        PresetCommand written = Assert.Single(StripPresets.Write(Departure(), "OAK", [step], () => "P2"));

        Assert.Equal("AN 10 x", written.Command);
    }

    [Fact]
    public void An19_DoesNotParse_NoStep() => AssertNoStep("AN 19 X");

    [Fact]
    public void LowerCase_ParsesAsTheParserDoes()
    {
        AssertAnnotate("an 10 x", Owned("an 10 x"));
        StripStep move = Owned("strip oak/ground 1/2");
        Assert.Equal(("OAK", "GROUND 1", 2, (int?)null), (move.FacilityId, move.BayName, move.Rack, move.Slot));
    }

    [Fact]
    public void StripWithSlot_IsOwned()
    {
        var record = (StripMoveCommand)ParseOne("STRIP OAK/Ground 1/2/1");
        Assert.Equal(["OAK/Ground", "1/2/1"], record.Tokens);

        StripStep step = Owned("STRIP OAK/Ground 1/2/1");

        Assert.Equal(StripStepKind.Move, step.Kind);
        Assert.Equal(("OAK", "GROUND 1", 2, (int?)1), (step.FacilityId, step.BayName, step.Rack, step.Slot));
    }

    [Fact]
    public void StripRackOnly_IsOwned()
    {
        StripStep step = Owned("STRIP OAK/Ground 1/2");

        Assert.Equal(StripStepKind.Move, step.Kind);
        Assert.Equal(("OAK", "GROUND 1", 2, (int?)null), (step.FacilityId, step.BayName, step.Rack, step.Slot));
    }

    [Fact]
    public void Stripo_IsOwned()
    {
        Assert.Null(((StripOffsetCommand)ParseOne("STRIPO")).StripId);
        Assert.Equal(StripStepKind.Offset, Owned("STRIPO").Kind);
    }

    [Fact]
    public void Stripd_IsOwned()
    {
        Assert.Null(((StripDeleteCommand)ParseOne("STRIPD")).StripId);
        Assert.Equal(StripStepKind.Delete, Owned("STRIPD").Kind);
    }

    [Fact]
    public void Hsc_IsOwned()
    {
        var record = (HalfStripCreateCommand)ParseOne("HSC OAK/Local 1/2 a\\b");

        StripStep step = Owned("HSC OAK/Local 1/2 a\\b");

        Assert.Equal(StripStepKind.HalfCreate, step.Kind);
        Assert.Equal((record.FacilityId, record.BayName, record.Rack + 1), (step.FacilityId, step.BayName, step.Rack));
        Assert.Equal(record.Lines, step.Lines);
    }

    [Fact]
    public void Hsa_IsOwned()
    {
        var record = (HalfStripAmendCommand)ParseOne("HSA a\\b");

        StripStep step = Owned("HSA a\\b");

        Assert.Equal(StripStepKind.HalfAmend, step.Kind);
        Assert.Equal(record.Tokens, step.Lines);
    }

    [Fact]
    public void Hsm_IsOwned()
    {
        StripStep step = Owned("HSM OAK/Local 1/1");

        Assert.Equal(StripStepKind.HalfMove, step.Kind);
        Assert.Equal(("OAK", "LOCAL 1", 1), (step.FacilityId, step.BayName, step.Rack));
    }

    [Fact]
    public void Hso_IsOwned() => Assert.Equal(StripStepKind.HalfOffset, Owned("HSO").Kind);

    [Fact]
    public void Hss_IsOwned() => Assert.Equal(StripStepKind.HalfSlide, Owned("HSS").Kind);

    [Fact]
    public void Hsd_IsOwned() => Assert.Equal(StripStepKind.HalfDelete, Owned("HSD").Kind);

    [Fact]
    public void AnKeyed_IsExternal()
    {
        Assert.Equal("STRIP_CS_ab12", ((StripAnnotateCommand)ParseOne("AN STRIP_CS_ab12 3 y")).StripId);
        Assert.Equal(StripStepKind.Annotate, External("AN STRIP_CS_ab12 3 y").Kind);
    }

    [Fact]
    public void AnArrivalId_IsExternalForADeparture() => External("AN ARRIVAL_CS 10 X");

    [Fact]
    public void AnBare_OnAnArrival_IsExternal() => Assert.Equal(StripStepKind.Annotate, External("AN 10 X", Arrival()).Kind);

    [Fact]
    public void HsaBayScoped_IsExternal()
    {
        Assert.Equal("OAK", ((HalfStripAmendCommand)ParseOne("HSA OAK/Local 1/1 KEY\\a")).FacilityId);
        Assert.Equal(StripStepKind.HalfAmend, External("HSA OAK/Local 1/1 KEY\\a").Kind);
    }

    [Fact]
    public void HsaHalfStripId_IsExternal() => Assert.Equal(StripStepKind.HalfAmend, External("HSA HSTRIP_x a\\b").Kind);

    [Fact]
    public void HsdHalfStripId_IsExternal() => Assert.Equal(StripStepKind.HalfDelete, External("HSD HSTRIP_x").Kind);

    [Fact]
    public void HsoKey_IsExternal()
    {
        Assert.Equal("KEY", ((HalfStripOffsetCommand)ParseOne("HSO KEY")).LookupKey);
        Assert.Equal(StripStepKind.HalfOffset, External("HSO KEY").Kind);
    }

    [Fact]
    public void WaitChain_IsExternal()
    {
        StripStep step = External("WAIT 5 AN 10 X");

        Assert.Equal(StripStepKind.Annotate, step.Kind);
        Assert.Equal(42, step.TimeOffsetSeconds);
    }

    [Fact]
    public void AtFixChain_IsExternalWithItsCondition()
    {
        StripStep step = External("AT SUNOL AN 10 X");

        Assert.Equal(StripStepKind.Annotate, step.Kind);
        Assert.Equal("at SUNOL", step.ConditionText);
    }

    [Fact]
    public void LevelChain_IsExternalWithItsCondition()
    {
        StripStep step = External("LV 100 STRIP OAK/Ground 1/2");

        Assert.Equal(StripStepKind.Move, step.Kind);
        Assert.StartsWith("at ", step.ConditionText);
    }

    [Fact]
    public void SemicolonChain_IsExternal() =>
        Assert.Equal([StripStepKind.Annotate, StripStepKind.Annotate], Externals("AN 10 X; AN 11 Y").Select(s => s.Kind));

    [Fact]
    public void CommaChain_IsExternal() =>
        Assert.Equal([StripStepKind.Annotate, StripStepKind.Offset], Externals("AN 10 X, STRIPO").Select(s => s.Kind));

    [Fact]
    public void FlightPlanThenStrip_IsExternal() => Assert.Equal(StripStepKind.Move, External("DA C172 055; STRIP OAK/Ground 1/2").Kind);

    [Fact]
    public void Scan_IsOther() => Assert.Equal(StripStepKind.Other, External("SCAN NCT/NCT/1").Kind);

    [Fact]
    public void Sep_IsOther() => Assert.Equal(StripStepKind.Other, External("SEP H OAK/Ground 1/1 HOLD").Kind);

    [Fact]
    public void RackSort_IsOther() => Assert.Equal(StripStepKind.Other, External("RACKSORT OAK/Ground/1 ON").Kind);

    [Fact]
    public void Blank_IsOther() => Assert.Equal(StripStepKind.Other, External("BLANK OAK/Ground 1/1").Kind);

    [Fact]
    public void Empty_IsNoStep() => AssertNoStep("");

    [Fact]
    public void Whitespace_IsNoStep() => AssertNoStep("   ");

    [Fact]
    public void NonStripCommand_IsNoStep() => AssertNoStep("FH 270");

    [Fact]
    public void IsArrival_ParkedAircraftFiledIntoTheAirport_ReadsBareDepartureForms()
    {
        ScenarioAircraft parked = Aircraft("KSEA", "KOAK", Parked, "ASA451");

        Assert.Null(StripCommandText.ArrivalStripId(parked, "OAK"));
        Assert.Equal(StripStepKind.Annotate, Owned("AN 10 X", parked).Kind);
        Assert.Equal(StripStepKind.Annotate, External("AN ARRIVAL_CS 10 X", parked).Kind);
    }

    [Fact]
    public void IsArrival_OnRunwayStart_ReadsBareDepartureForms()
    {
        ScenarioAircraft linedUp = Aircraft("KSEA", "KOAK", OnRunway, "ASA451");

        Assert.Null(StripCommandText.ArrivalStripId(linedUp, "OAK"));
        Assert.Equal(StripStepKind.Offset, Owned("STRIPO", linedUp).Kind);
    }

    [Fact]
    public void IsArrival_GroundCoordinateSpawn_ReadsBareDepartureForms()
    {
        ScenarioAircraft taxiing = Aircraft("KSEA", "KOAK", Ground, "ASA451");

        Assert.Null(StripCommandText.ArrivalStripId(taxiing, "OAK"));
        Assert.Equal(StripStepKind.Delete, Owned("STRIPD", taxiing).Kind);
    }

    [Fact]
    public void IsArrival_AirborneFiledIntoTheAirport_ReadsArrivalForms()
    {
        ScenarioAircraft arrival = Aircraft("KSEA", "KOAK", Airborne, "ASA451");

        Assert.Equal(AirborneArrivalId, StripCommandText.ArrivalStripId(arrival, "OAK"));
        Assert.Equal(StripStepKind.Annotate, Owned("AN ARRIVAL_ASA451 10 X", arrival).Kind);
        Assert.Equal(StripStepKind.Move, Owned("STRIP ARRIVAL_ASA451 OAK/Ground 1/2", arrival).Kind);
    }

    [Fact]
    public void IsArrival_AirborneFiledOutAndIntoTheAirport_ReadsArrivalForms()
    {
        ScenarioAircraft patternWork = Aircraft("KOAK", "KOAK", Airborne, "ASA451");

        Assert.Equal(AirborneArrivalId, StripCommandText.ArrivalStripId(patternWork, "OAK"));
        Assert.Equal(StripStepKind.Offset, Owned("STRIPO ARRIVAL_ASA451", patternWork).Kind);
    }

    [Fact]
    public void IsArrival_AirborneFiledOutOfTheAirport_ReadsBareDepartureForms()
    {
        ScenarioAircraft departure = Aircraft("KOAK", "KSEA", Airborne, "ASA451");

        Assert.Null(StripCommandText.ArrivalStripId(departure, "OAK"));
        Assert.Equal(StripStepKind.Offset, Owned("STRIPO", departure).Kind);
    }

    [Fact]
    public void IsArrival_NoFlightPlan_ReadsBareDepartureForms()
    {
        ScenarioAircraft coldCall = Aircraft("", "", Airborne, "ASA451");
        coldCall.FlightPlan = null;

        Assert.Null(StripCommandText.ArrivalStripId(coldCall, "OAK"));
        Assert.Equal(StripStepKind.Offset, Owned("STRIPO", coldCall).Kind);
    }

    [Fact]
    public void Read_WithNoPrimaryAirport_NoAircraftIsAnArrival()
    {
        ScenarioAircraft arrival = Arrival();

        Assert.Null(StripCommandText.ArrivalStripId(arrival, null));
        (IReadOnlyList<StripStep> owned, _) = Read("AN 10 X", arrival, primaryAirportId: null);
        Assert.Equal(StripStepKind.Annotate, Assert.Single(owned).Kind);

        List<PresetCommand> written = StripPresets.Write(Arrival(), null, [new StripStep(StripStepKind.Offset, 0)], () => "N1");
        Assert.Equal("STRIPO", Assert.Single(written).Command);
    }

    [Fact]
    public void IsArrivalCandidate_Shadow_IsNotAnArrival()
    {
        var sample = new LiveTrafficSample(0, 37.9, -122.4, 8000, 250, 340, null, LiveTrafficSource.Stars, null);
        AircraftState shadow = LiveTrafficKinematics.CreateShadow("ASA451", "B738", sample, new AircraftFlightPlan { Destination = "KOAK" });

        Assert.True(shadow.IsShadow);
        Assert.False(StripRequests.IsArrivalCandidate(shadow, "OAK"));
    }

    [Fact]
    public void Write_KeepsEveryNonOwnedPresetUntouchedInPlace()
    {
        using var extra = JsonDocument.Parse("{\"note\":1}");
        var extension = new Dictionary<string, JsonElement> { ["x"] = extra.RootElement.Clone() };
        var first = new PresetCommand
        {
            Id = "E1",
            Command = "FH 270",
            TimeOffset = 3,
            ExtensionData = extension,
        };
        var owned = new PresetCommand
        {
            Id = "O1",
            Command = "AN 10 X",
            TimeOffset = 20,
        };
        var keyed = new PresetCommand
        {
            Id = "E2",
            Command = "HSO KEY",
            TimeOffset = 9,
        };
        var chain = new PresetCommand
        {
            Id = "E3",
            Command = "WAIT 5 AN 10 X",
            TimeOffset = 1,
        };
        ScenarioAircraft aircraft = Departure();
        aircraft.PresetCommands = [first, owned, keyed, chain];
        (IReadOnlyList<StripStep> read, _) = StripPresets.Read(aircraft, "OAK", []);

        List<PresetCommand> result = StripPresets.Write(aircraft, "OAK", [read[0] with { Text = "Y" }], () => "NEW");

        Assert.Equal(4, result.Count);
        Assert.Same(first, result[0]);
        Assert.Same(keyed, result[2]);
        Assert.Same(chain, result[3]);
        Assert.Equal(("E1", "FH 270", 3), (first.Id, first.Command, first.TimeOffset));
        Assert.Same(extension, first.ExtensionData);
        Assert.Equal(("O1", "AN 10 Y", 20), (result[1].Id, result[1].Command, result[1].TimeOffset));

        Assert.Equal(4, aircraft.PresetCommands.Count);
        Assert.Same(first, aircraft.PresetCommands[0]);
        Assert.Same(owned, aircraft.PresetCommands[1]);
        Assert.Same(keyed, aircraft.PresetCommands[2]);
        Assert.Same(chain, aircraft.PresetCommands[3]);
    }

    // The case table of external steps: one step per strip command, its derived time (the preset's offset plus the WAIT
    // seconds before it), whether that time is only a lower bound, the condition text, and whether it targets this strip.

    private static IReadOnlyList<StripStep> Externals(string command, ScenarioAircraft? aircraft = null, int timeOffset = 42)
    {
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = Read(command, aircraft, timeOffset: timeOffset);
        Assert.Empty(owned);
        Assert.All(external, s => Assert.Equal(("P1", command, timeOffset), (s.PresetId, s.SourceText, s.TimeOffsetSeconds)));
        return external;
    }

    private static (StripStepKind Kind, int? Derived, bool AtOrAfter, string? Condition, bool Applies) Shape(StripStep step) =>
        (step.Kind, step.DerivedTimeSeconds, step.AtOrAfter, step.ConditionText, step.AppliesHere);

    private static (StripStepKind, int?, bool, string?, bool) Exact(StripStepKind kind, int time, bool applies = true) =>
        (kind, time, false, null, applies);

    private static (StripStepKind, int?, bool, string?, bool) Waited(StripStepKind kind, int time, string wait, bool applies = true) =>
        (kind, time, false, wait, applies);

    private static (StripStepKind, int?, bool, string?, bool) Earliest(StripStepKind kind, int time, string condition) =>
        (kind, time, true, condition, true);

    [Fact]
    public void Case01_TwoStripBlocks_GiveTwoStepsAtThePresetTime() =>
        Assert.Equal(
            [Exact(StripStepKind.Annotate, 30), Exact(StripStepKind.Annotate, 30)],
            Externals("AN 10 X; AN 11 Y", timeOffset: 30).Select(Shape)
        );

    [Fact]
    // A timed preset's WAIT payload fires in the wait's last counted second (SimulationEngine.WaitPayloadFiringSecond).
    public void Case02_Wait_AddsItsSeconds() =>
        Assert.Equal([Waited(StripStepKind.Annotate, 46, "after WAIT 5")], Externals("WAIT 5 AN 10 X").Select(Shape));

    // A WAIT payload fires in the wait's last counted second when its preset is dispatched in a tick's pre-physics (a timed
    // preset, or an offset-0 preset of an aircraft with a spawn delay), and at the wait for an offset-0 preset of an
    // aircraft loaded with the scenario.
    [Theory]
    [InlineData(true, 0, 0, 0)]
    [InlineData(true, 0, 5, 5)]
    [InlineData(true, 10, 5, 14)]
    [InlineData(false, 0, 0, 0)]
    [InlineData(false, 0, 5, 4)]
    [InlineData(false, 10, 5, 14)]
    [InlineData(false, 10, 0, 10)]
    public void WaitPayloadFiringSecond_FiresInTheEnginesSecond(bool spawnsAtLoad, int offset, int wait, int expected) =>
        Assert.Equal(expected, SimulationEngine.WaitPayloadFiringSecond(offset, wait, spawnsAtLoad));

    // An aircraft spawns at load unless the scenario loader queues it for a delayed spawn, which it does only for a
    // positive delay.
    [Theory]
    [InlineData(0, true)]
    [InlineData(10, false)]
    [InlineData(-5, true)]
    public void SpawnsAtLoad_UnlessTheLoaderQueuesADelayedSpawn(int spawnDelay, bool expected) =>
        Assert.Equal(expected, SimulationEngine.SpawnsAtLoad(new ScenarioAircraft { SpawnDelay = spawnDelay }));

    [Fact]
    public void Case03_Delay_AddsItsSeconds() =>
        Assert.Equal([Waited(StripStepKind.Annotate, 46, "after WAIT 5")], Externals("DELAY 5 AN 10 X").Select(Shape));

    [Fact]
    public void Case04_TwoWaits_AddTheirSum() =>
        Assert.Equal([Waited(StripStepKind.Annotate, 56, "after WAIT 15")], Externals("WAIT 5 WAIT 10 AN 10 X").Select(Shape));

    [Fact]
    public void Case05_WaitBlock_AddsItsSeconds() =>
        Assert.Equal([Waited(StripStepKind.Annotate, 46, "after WAIT 5")], Externals("WAIT 5; AN 10 X").Select(Shape));

    [Theory]
    [InlineData("WAIT 2NM AN 10 X")]
    [InlineData("WAITD 2 AN 10 X")]
    public void Case06_DistanceWait_IsAtOrAfterThePresetTime(string command) =>
        Assert.Equal([Earliest(StripStepKind.Annotate, 42, "after 2 nm")], Externals(command).Select(Shape));

    [Fact]
    public void Case07_AtFix_IsAtOrAfterThePresetTime() =>
        Assert.Equal([Earliest(StripStepKind.Annotate, 42, "at SUNOL")], Externals("AT SUNOL AN 10 X").Select(Shape));

    [Fact]
    public void Case08_AtFixThenWait_IsAtOrAfterThePresetTimePlusTheWait() =>
        Assert.Equal([Earliest(StripStepKind.Annotate, 46, "at SUNOL, then 5s")], Externals("AT SUNOL WAIT 5 AN 10 X").Select(Shape));

    [Fact]
    public void Case08_WaitThenAtFix_NamesTheWaitBeforeTheCondition() =>
        Assert.Equal([Earliest(StripStepKind.Annotate, 46, "after WAIT 5, at SUNOL")], Externals("WAIT 5; AT SUNOL AN 10 X").Select(Shape));

    [Fact]
    public void Case09_Level_IsAtOrAfterThePresetTime() =>
        Assert.Equal([Earliest(StripStepKind.Move, 42, "at 10000 ft")], Externals("LV 100 STRIP OAK/Ground 1/2").Select(Shape));

    [Fact]
    public void Case12_SpeedUntil_GatesTheNextBlock() =>
        Assert.Equal([Earliest(StripStepKind.Annotate, 42, StripPresets.EarlierBlockText)], Externals("SPD 210 UNTIL SUNOL; AN 10 X").Select(Shape));

    [Fact]
    public void Case13_HeadingBlock_GatesTheNextBlock() =>
        Assert.Equal([Earliest(StripStepKind.Annotate, 42, StripPresets.EarlierBlockText)], Externals("FH 270; AN 10 X").Select(Shape));

    [Fact]
    public void Case14_StripBlockFirst_IsExact() => Assert.Equal([Exact(StripStepKind.Annotate, 42)], Externals("AN 10 X; FH 270").Select(Shape));

    [Fact]
    public void Case15_ParallelWithAHeading_IsExact() =>
        Assert.Equal([Exact(StripStepKind.Annotate, 42)], Externals("FH 270, AN 10 X").Select(Shape));

    [Fact]
    public void Case16_TwoParallelStripCommands_GiveTwoSteps() =>
        Assert.Equal([Exact(StripStepKind.Annotate, 42), Exact(StripStepKind.Offset, 42)], Externals("AN 10 X, STRIPO").Select(Shape));

    [Fact]
    public void Case17_HsdKeyedByItsOwnCallsign_AppliesHere() =>
        Assert.Equal([Exact(StripStepKind.HalfDelete, 42)], Externals("HSD CS").Select(Shape));

    [Theory]
    [InlineData("HSO CS", StripStepKind.HalfOffset)]
    [InlineData("HSS CS", StripStepKind.HalfSlide)]
    public void Case18_HsoAndHssKeyedByItsOwnCallsign_ApplyHere(string command, StripStepKind kind) =>
        Assert.Equal([Exact(kind, 42)], Externals(command).Select(Shape));

    [Fact]
    public void Case19_HsmKeyedByItsOwnCallsign_AppliesHereWithItsDestination()
    {
        StripStep step = Assert.Single(Externals("HSM CS OAK/Local 1/1"));

        Assert.Equal(Exact(StripStepKind.HalfMove, 42), Shape(step));
        Assert.Equal(("OAK", "LOCAL 1", 1, (int?)null), (step.FacilityId, step.BayName, step.Rack, step.Slot));
    }

    [Fact]
    public void Case20_HsdKeyedByAnotherCallsign_DoesNotApplyHere() =>
        Assert.Equal([Exact(StripStepKind.HalfDelete, 42, applies: false)], Externals("HSD OTHER1").Select(Shape));

    [Theory]
    [InlineData("HSA OAK/Ground 1/1 KEY\\l2", StripStepKind.HalfAmend)]
    [InlineData("HSD HSTRIP_x", StripStepKind.HalfDelete)]
    [InlineData("HSO KEY", StripStepKind.HalfOffset)]
    public void Case21_BayScopedIdOrForeignKey_DoesNotApplyHere(string command, StripStepKind kind) =>
        Assert.Equal([Exact(kind, 42, applies: false)], Externals(command).Select(Shape));

    [Fact]
    public void Case22_ArrivalIdOnADeparture_DoesNotApplyHere() =>
        Assert.Equal([Exact(StripStepKind.Annotate, 42, applies: false)], Externals("AN ARRIVAL_CS 10 X").Select(Shape));

    [Fact]
    public void Case22_BareFormOnAnArrival_DoesNotApplyHere() =>
        Assert.Equal([Exact(StripStepKind.Annotate, 42, applies: false)], Externals("AN 10 X", Arrival()).Select(Shape));

    [Fact]
    public void Case22_OwnStripId_AppliesHere()
    {
        Assert.Equal([Exact(StripStepKind.Annotate, 42)], Externals("AN STRIP_CS 10 X").Select(Shape));
        Assert.Equal([Waited(StripStepKind.Annotate, 46, "after WAIT 5")], Externals("WAIT 5 AN ARRIVAL_CS 10 X", Arrival()).Select(Shape));
    }

    // The strip an external command names, and whether that is provably another strip than this aircraft's.
    [Theory]
    [InlineData("HSD OTHER1", "OTHER1", true)]
    [InlineData("HSO OAK/LOCAL/2 OTHER1", "OAK/LOCAL/2 OTHER1", true)]
    [InlineData("HSO OAK/LOCAL/1 SWA1822", "OAK/LOCAL/1 SWA1822", false)]
    [InlineData("HSS OAK/LOCAL/1 SWA1822", "OAK/LOCAL/1 SWA1822", false)]
    [InlineData("HSD OAK/LOCAL/1 SWA1822", "OAK/LOCAL/1 SWA1822", false)]
    [InlineData("HSM SWA1822 NOWHERE", "SWA1822", false)]
    [InlineData("HSM OTHER1 OAK/Local 1/1", "OTHER1", true)]
    [InlineData("AN STRIP_X 10 Y", "STRIP_X", true)]
    [InlineData("AN STRIP_SWA1822 10 X", "STRIP_SWA1822", false)]
    [InlineData("STRIPO STRIP_X", "STRIP_X", true)]
    [InlineData("HSA HSTRIP_x a\\b", "HSTRIP_x", false)]
    [InlineData("HSO HSTRIP_SWA1822", "HSTRIP_SWA1822", false)]
    [InlineData("HSO HSTRIP_OTHER1", "HSTRIP_OTHER1", false)]
    [InlineData("HSS HSTRIP_SWA1822", "HSTRIP_SWA1822", false)]
    [InlineData("HSS HSTRIP_OTHER1", "HSTRIP_OTHER1", false)]
    [InlineData("HSD HSTRIP_SWA1822", "HSTRIP_SWA1822", false)]
    [InlineData("HSD HSTRIP_OTHER1", "HSTRIP_OTHER1", false)]
    [InlineData("HSM HSTRIP_SWA1822 OAK/Local 1/1", "HSTRIP_SWA1822", false)]
    [InlineData("HSM HSTRIP_OTHER1 OAK/Local 1/1", "HSTRIP_OTHER1", false)]
    [InlineData("AN 10 X; FH 270", null, false)]
    public void TargetKey_NamesTheStrip_AndTargetsOtherStripOnlyWhenProvablyAnother(string command, string? key, bool other)
    {
        StripStep step = External(command, Aircraft("KOAK", "KSEA", Airborne, "SWA1822"));

        Assert.Equal((key, other), (step.TargetKey, step.TargetsOtherStrip));
    }

    [Theory]
    [InlineData("SCAN NCT/NCT/1")]
    [InlineData("SEP H OAK/Ground 1/1 HOLD")]
    [InlineData("RACKSORT OAK/Ground/1 ON")]
    [InlineData("BLANK OAK/Ground 1/1")]
    public void Case23_OtherKinds_NeverApply(string command) =>
        Assert.Equal([Exact(StripStepKind.Other, 42, applies: false)], Externals(command).Select(Shape));

    [Theory]
    [InlineData("ONHO AN 10 X", "on handoff")]
    [InlineData("ONHS AN 10 X", "on hold short")]
    [InlineData("OTG AN 10 X", "on the go")]
    public void Case24_EventConditions_AreAtOrAfterThePresetTime(string command, string condition) =>
        Assert.Equal([Earliest(StripStepKind.Annotate, 42, condition)], Externals(command).Select(Shape));

    [Fact]
    public void CaseD7_Until_DoesNotParse_AndGivesNoStep()
    {
        Assert.False(CommandParser.ParseCompound("UNTIL SUNOL AN 10 X").IsSuccess);
        AssertNoStep("UNTIL SUNOL AN 10 X");
    }

    // BEHIND before a verb that is not a ground verb is the standalone give-way command, which takes the rest of the text:
    // the preset parses, holds no strip command, and gives no step.
    [Fact]
    public void CaseD7_Behind_ParsesAsTheGiveWayCommand_AndGivesNoStep()
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("BEHIND SWA1 AN 10 X");

        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.DoesNotContain(parsed.Value!.Blocks.SelectMany(b => b.Commands), c => c is StripAnnotateCommand);
        AssertNoStep("BEHIND SWA1 AN 10 X");
    }

    [Fact]
    public void ExternalSteps_CarryTheirCommandsFields()
    {
        StripStep move = Assert.Single(Externals("WAIT 5 STRIP OAK/Ground 1/2"));
        StripStep annotate = Assert.Single(Externals("WAIT 5 AN 10 X"));
        StripStep create = Assert.Single(Externals("WAIT 5 HSC OAK/Local 1/1 A\\B"));
        StripStep amend = Assert.Single(Externals("WAIT 5 HSA RWY 30"));

        Assert.Equal(("OAK", "GROUND 1", 2, (int?)null), (move.FacilityId, move.BayName, move.Rack, move.Slot));
        Assert.Equal((((StripAnnotateCommand)ParseOne("AN 10 X")).Box, "X"), (annotate.Box?.Canonical, annotate.Text));
        Assert.Equal(("OAK", "LOCAL 1", 1), (create.FacilityId, create.BayName?.ToUpperInvariant(), create.Rack));
        Assert.Equal(["A", "B"], create.Lines!);
        Assert.Equal(["RWY 30"], amend.Lines!);
    }

    [Fact]
    public void OwnedSteps_AreNeitherAtOrAfterNorApplyingExternals()
    {
        StripStep step = Owned("AN 10 X");

        Assert.Equal((false, false, (int?)null), (step.AtOrAfter, step.AppliesHere, step.DerivedTimeSeconds));
    }

    [Fact]
    public void Write_KeepsEveryExternalPresetByteForByte_AfterTheNewReader()
    {
        string[] commands = ["AN 10 X; AN 11 Y", "AT SUNOL WAIT 5 AN 10 X", "HSD OTHER1", "SCAN NCT/NCT/1", "AN 10 X, STRIPO", "FH 270; AN 10 X"];
        List<PresetCommand> externals =
        [
            .. commands.Select(
                (c, i) =>
                    new PresetCommand
                    {
                        Id = $"E{i}",
                        Command = c,
                        TimeOffset = i * 7,
                    }
            ),
        ];
        var owned = new PresetCommand
        {
            Id = "O1",
            Command = "AN 10 X",
            TimeOffset = 20,
        };
        ScenarioAircraft aircraft = Departure();
        aircraft.PresetCommands = [externals[0], owned, .. externals.Skip(1)];
        string before = JsonSerializer.Serialize(externals);
        (IReadOnlyList<StripStep> read, IReadOnlyList<StripStep> external) = StripPresets.Read(aircraft, "OAK", []);

        List<PresetCommand> result = StripPresets.Write(aircraft, "OAK", [read[0] with { Text = "Y" }], () => "NEW");

        Assert.Equal(8, external.Count);
        Assert.Equal(externals, result.Where(p => p.Id != "O1"), ReferenceEqualityComparer.Instance);
        Assert.Equal(before, JsonSerializer.Serialize(result.Where(p => p.Id != "O1")));
    }

    [Fact]
    public void Fix_ExternalStripMoveWithNoRack_IsRackOne()
    {
        StripStep step = Assert.Single(Externals("WAIT 10 STRIP OAK/Ground 1"));

        Assert.Equal(("OAK", "GROUND 1", 1, true, false), (step.FacilityId, step.BayName, step.Rack, step.AppliesHere, step.CannotPreview));
    }

    [Fact]
    public void Fix_ExternalHalfCreateWithNoRack_IsRackOne()
    {
        StripStep step = Assert.Single(Externals("WAIT 10 HSC FAT/FRIANT RWY30"));

        Assert.Equal(("FAT", 1, true, false), (step.FacilityId, step.Rack, step.AppliesHere, step.CannotPreview));
    }

    [Fact]
    public void Fix_ApplyingExternalStepTheEditorCannotWrite_AppliesNowhere()
    {
        StripStep step = Assert.Single(Externals("WAIT 5 HSC OAK/Local 1/1 A\\B\\C\\D\\E\\F"));

        Assert.Equal((StripStepKind.HalfCreate, false, true), (step.Kind, step.AppliesHere, step.CannotPreview));
    }

    // YAAT's parser takes no fractional WAIT seconds in a block of its own (YAAT-3170), so no fractional sum is reachable.
    [Theory]
    [InlineData("WAIT 2.5; WAIT 2.5; AN 10 X")]
    [InlineData("WAIT 2.4; AN 10 X")]
    public void FractionalWaitBlocks_DoNotParse_AndGiveNoStep(string command) => AssertNoStep(command);

    // Before a command on the same block, the parser reads a WAIT whose argument is not a whole number as a fix name
    // (WAIT FIX cmd → AT FIX cmd), and a second such WAIT does not parse.
    [Fact]
    public void FractionalWaitBeforeACommand_ReadsAsAnAtFixCondition() =>
        Assert.Equal([Earliest(StripStepKind.Annotate, 42, "at 2.4")], Externals("WAIT 2.4 AN 10 X").Select(Shape));

    [Fact]
    public void TwoFractionalWaitsBeforeACommand_GiveNoStep() => AssertNoStep("WAIT 2.5 WAIT 2.5 AN 10 X");

    [Fact]
    public void OwnCallsignKey_IsCaseInsensitive() =>
        Assert.Equal([Exact(StripStepKind.HalfDelete, 42)], Externals("HSD swa1", Aircraft("KOAK", "KSEA", Airborne, "SWA1")).Select(Shape));

    /// <summary>
    /// A bare bay (<c>STRIP Local</c>, as vNAS scenarios write it) reads against the student position's bays the way the
    /// engine resolves it; a qualified one reads as typed.
    /// </summary>
    [Theory]
    [InlineData("WAIT 10 STRIP Local", 1)]
    [InlineData("STRIP Local/2", 2)]
    [InlineData("STRIP SFO/Local", 1)]
    public void BareAndQualifiedMove_ReadAsTheEngineResolvesThem(string command, int expectedRack)
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        ScenarioAircraft aircraft = Departure();
        aircraft.PresetCommands = [new PresetCommand { Id = "P1", Command = command }];

        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = StripPresets.Read(
            aircraft,
            "SFO",
            zoa.GetAllCommandTargetableStripBays("SFO_TWR")
        );

        Assert.Empty(owned);
        StripStep step = Assert.Single(external);
        Assert.Equal(StripStepKind.Move, step.Kind);
        Assert.False(step.CannotPreview);
        Assert.Equal(("SFO", "LOCAL", expectedRack), (step.FacilityId, step.BayName, step.Rack));
    }
}
