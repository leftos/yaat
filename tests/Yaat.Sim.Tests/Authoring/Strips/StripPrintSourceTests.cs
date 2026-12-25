using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Authoring.Strips;

/// <summary>
/// The print source of a scenario aircraft: a filed plan's fields as the strip code builds them; for a planless aircraft
/// the DA preset the engine's scripted route runs (the matcher examples are the parser's and the engine's own), its strip
/// built by the engine's amendment code and pinned against a real engine run; else nothing.
/// </summary>
public class StripPrintSourceTests
{
    private const string Cold = "N123AB";

    /// <summary>ZOA's OAK_TWR ("LC1"), whose STARS TCP is 3O.</summary>
    private const string OakTwrPositionId = "01GEAMB98RKCPP9HCNPW5AVDA5";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public StripPrintSourceTests()
    {
        TestVnasData.EnsureInitialized();
    }

    // A planless C172 parked at Oakland carrying the given presets.
    private static string ColdAtOak(params (string Command, int Time)[] presets) =>
        $$"""
            {
              "id": "print-source",
              "name": "Print source",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "a1",
                  "aircraftId": "{{Cold}}",
                  "aircraftType": "C172",
                  "transponderMode": "C",
                  "startingConditions": { "type": "Parking", "parking": "NEW7" },
                  "presetCommands": [ {{string.Join(
                ", ",
                presets.Select((p, i) => $"{{ \"id\": \"p{i}\", \"command\": \"{p.Command}\", \"timeOffset\": {p.Time} }}")
            )}} ],
                  "spawnDelay": 0,
                  "airportId": "OAK"
                }
              ]
            }
            """;

    // The same aircraft with a filed VFR plan.
    private static string FiledAtOak(params (string Command, int Time)[] presets) =>
        ColdAtOak(presets)
            .Replace(
                "\"presetCommands\"",
                """
                "flightplan": { "rules": "VFR", "departure": "KOAK", "destination": "KSFO", "cruiseAltitude": 4500, "cruiseSpeed": 100,
                  "route": "", "remarks": "", "aircraftType": "C172/G" },
                "presetCommands"
                """,
                StringComparison.Ordinal
            );

    private static ScenarioAircraft Aircraft(string json) => ScenarioDocument.Read(json).Scenario.Aircraft[0];

    private static StripFilingPreset? Da(params (string Command, int Time)[] presets) =>
        StripPrintSource.FindFilingPreset(Aircraft(ColdAtOak(presets)));

    private static StripPrintResult Print(string json) => StripPrintSource.Resolve(Aircraft(json), "OAK", null, true, null);

    [Theory]
    [InlineData("DA C172 045", "C172", 4500, "VFR")]
    [InlineData("DA C172 055 .P", "C172", 5500, "OTP")]
    [InlineData("DA 4304 +VFF C182 065", "C182", 6500, "VFR")]
    [InlineData("DA B738/L 350 .E", "B738/L", 35000, "IFR")]
    public void DaPreset_IsTheDa_AtItsOffset(string command, string type, int altitude, string rules)
    {
        StripFilingPreset da = Assert.IsType<StripFilingPreset>(Da((command, 10)));
        CreateAbbreviatedFlightPlanCommand daCommand = Assert.IsType<CreateAbbreviatedFlightPlanCommand>(da.Command);

        Assert.Equal(("p0", command, 10), (da.PresetId, da.PresetText, da.FiringTimeSeconds));
        Assert.Equal((type, altitude, rules), (daCommand.AircraftType, daCommand.CruiseAltitude, daCommand.FlightRules));
    }

    [Fact]
    // The engine counts a timed preset's wait down in the second the preset fires: offset 10 plus WAIT 5 fires in second 14.
    public void WaitDa_FiresAtTheOffsetPlusTheWait() => Assert.Equal(14, Da(("WAIT 5 DA C172", 10))?.FiringTimeSeconds);

    [Fact]
    public void WaitDistanceDa_CountsAtItsOffset_TheEarliest() => Assert.Equal(10, Da(("WAITD 2 DA C172", 10))?.FiringTimeSeconds);

    [Fact]
    public void TwoDaPresets_TheEarlierWins() => Assert.Equal("p1", Da(("DA C172 045", 30), ("DA B738", 10))?.PresetId);

    [Fact]
    public void WaitedDa_LosesToAnEarlierFiringDa()
    {
        StripFilingPreset? da = Da(("WAIT 30 DA C172", 0), ("DA B738", 20));

        Assert.Equal(("p1", 20), (da?.PresetId, da?.FiringTimeSeconds));
    }

    [Theory]
    [InlineData("KOAK*KAPC C172 045")]
    [InlineData("DA KOAK*KAPC C172 045")]
    [InlineData("FH 090; DA C172")]
    [InlineData("AT SUNOL DA C172")]
    [InlineData("DA C172 045; STRIP OAK/Ground 1/2")]
    public void PresetTheEngineDoesNotRunAsADa_IsNoDa(string command) => Assert.Null(Da((command, 0)));

    [Fact]
    public void DaPreset_OnAnAircraftWithAPlan_IsNoDa() => Assert.Null(StripPrintSource.FindFilingPreset(Aircraft(FiledAtOak(("DA C172 045", 0)))));

    // The engine splits the leading AS off and runs the rest by the scripted route; whether the TCP resolves is the
    // session's, which the editor does not have.
    [Fact]
    public void AsTcpDa_IsTheDa() =>
        Assert.Equal("C172", Assert.IsType<CreateAbbreviatedFlightPlanCommand>(Da(("AS 3O DA C172 045", 0))?.Command).AircraftType);

    [Fact]
    public void FiledAircraft_PrintsItsPlan_AsTheStripCodeBuildsIt()
    {
        ScenarioAircraft aircraft = Aircraft(FiledAtOak(("DA B738", 0)));
        AircraftState state = ScenarioLoader.CreateBaseState(aircraft, "OAK", null);

        StripPrintResult result = StripPrintSource.Resolve(aircraft, "OAK", null, true, null);

        Assert.Equal(
            (StripPrintSourceKind.FlightPlan, null, null, null),
            (result.Source, result.PresetId, result.PresetText, result.FiringTimeSeconds)
        );
        Assert.Equal(StripMutations.BuildDepartureStripFields(state, (DateTime?)null, true), result.Fields);
    }

    [Fact]
    public void FiledAircraft_WithAnEta_PrintsTheArrivalStrip()
    {
        ScenarioAircraft aircraft = Aircraft(FiledAtOak());
        AircraftState state = ScenarioLoader.CreateBaseState(aircraft, "OAK", null);

        StripPrintResult result = StripPrintSource.Resolve(aircraft, "OAK", null, false, 12);

        Assert.Equal(StripMutations.BuildArrivalStripFields(state, (DateTime?)null, 12), result.Fields);
    }

    [Fact]
    public void PlanlessAircraft_WithNoDa_PrintsNothing()
    {
        StripPrintResult result = Print(ColdAtOak(("FH 090; DA C172", 0)));

        Assert.Equal((StripPrintSourceKind.None, null), (result.Source, result.Fields));
    }

    [Fact]
    public void DaPreset_PrintsWhatTheEnginePrints_NoAirportsAndRevisionOne()
    {
        StripPrintResult result = Print(ColdAtOak(("DA 4304 C172 045", 30)));

        Assert.Equal(
            (StripPrintSourceKind.DaPreset, "p0", "DA 4304 C172 045", 30),
            (result.Source, result.PresetId, result.PresetText, result.FiringTimeSeconds)
        );
        IReadOnlyList<string> fields = Assert.IsType<IReadOnlyList<string>>(result.Fields, exactMatch: false);
        Assert.Equal("1", fields[StripMutations.FieldIdxRevision]);
        Assert.Equal("4304", fields[StripMutations.FieldIdxBeacon]);
        Assert.Equal(StripMutations.FormatRequestedAltitude(PlannedAltitude.Vfr(4500)), fields[StripMutations.FieldIdxReqAlt]);
        Assert.Equal(("", ""), (fields[StripMutations.FieldIdxDeparture], fields[StripMutations.FieldIdxRouteRemarks]));
    }

    [Fact]
    public void DaPreset_WithNoCode_ShowsTheUndrawnBeacon() =>
        Assert.Equal(StripPrintSource.UndrawnBeacon, Print(ColdAtOak(("DA B738/L 350 .E", 30))).Fields?[StripMutations.FieldIdxBeacon]);

    [Fact]
    public void DaPreset_WithACode_MatchesTheEnginesStrip() => AssertDaMatchesEngine("DA 4304 C172 045", checkBeacon: true);

    [Fact]
    public void DaPreset_WithNoCode_MatchesTheEnginesStripButBox5() => AssertDaMatchesEngine("DA B738/L 350 .E", checkBeacon: false);

    // Runs the DA preset at offset 30 in a real engine, reads the departure printer strip it prints and compares the
    // preview with it; the CID and the proposed time (box 6) are the session's, which no preview knows, so both sides
    // drop them, and box 5 too when the engine draws the code.
    private void AssertDaMatchesEngine(string command, bool checkBeacon)
    {
        if (_zoa is null)
        {
            return;
        }

        string json = ColdAtOak((command, 30));
        SimulationEngine engine = ColdEngine(json, _zoa);
        Tick(engine, 29);
        Assert.DoesNotContain(engine.Strips.Items.Values, s => s.AircraftId == Cold);

        Tick(engine, 1);
        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values, s => s.AircraftId == Cold);
        Assert.Contains(strip.Id, engine.Strips.DeparturePrinterQueue);
        if (!checkBeacon)
        {
            Assert.NotEqual("", strip.FieldValues[StripMutations.FieldIdxBeacon]);
        }

        bool showDest = _zoa.GetAllAccessibleStripBays("OAK_TWR")
            .First(b => !b.IsExternal)
            .Owner.FlightStripsConfiguration!.DisplayDestinationAirportIds;
        StripPrintResult preview = StripPrintSource.Resolve(Aircraft(json), "OAK", null, showDest, null);

        int[] dropped = checkBeacon
            ? [StripMutations.FieldIdxCid, StripMutations.FieldIdxPropDep]
            : [StripMutations.FieldIdxCid, StripMutations.FieldIdxPropDep, StripMutations.FieldIdxBeacon];
        Assert.Equal(Without(strip.FieldValues, dropped), Without(preview.Fields!, dropped));
    }

    [Fact]
    public void WaitDa_TheEnginePrintsInTheSecondThePreviewSays()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = ColdAtOak(("WAIT 5 DA C172", 10));
        int preview = Assert.IsType<StripFilingPreset>(StripPrintSource.FindFilingPreset(Aircraft(json))).FiringTimeSeconds;
        SimulationEngine engine = ColdEngine(json, _zoa);
        int printed = 0;
        for (int second = 1; (second <= 20) && (printed == 0); second++)
        {
            Tick(engine, 1);
            printed = engine.Strips.Items.Values.Any(s => s.AircraftId == Cold) ? second : 0;
        }

        Assert.Equal((14, 14), (preview, printed));
        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values, s => s.AircraftId == Cold);
        Assert.Contains(strip.Id, engine.Strips.DeparturePrinterQueue);
    }

    // An aircraft with a spawn delay runs its offset-0 presets at its spawn, before that second's physics counts the wait
    // down, so the DA fires in the wait's last counted second after the spawn.
    [Fact]
    public void WaitDa_OnADelayedAircraft_TheEnginePrintsInTheSecondThePreviewSays()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = ColdAtOak(("WAIT 5 DA C172", 0)).Replace("\"spawnDelay\": 0", "\"spawnDelay\": 10", StringComparison.Ordinal);
        int preview = Assert.IsType<StripFilingPreset>(StripPrintSource.FindFilingPreset(Aircraft(json))).FiringTimeSeconds;
        SimulationEngine engine = ColdEngine(json, _zoa);
        int spawned = -1;
        int printed = -1;
        for (int second = 1; (second <= 30) && (printed < 0); second++)
        {
            Tick(engine, 1);
            spawned = ((spawned < 0) && (engine.FindAircraft(Cold) is not null)) ? second : spawned;
            printed = ((spawned > 0) && engine.Strips.Items.Values.Any(s => s.AircraftId == Cold)) ? second - spawned : -1;
        }

        Assert.Equal((4, 4), (preview, printed));
        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values, s => s.AircraftId == Cold);
        Assert.Contains(strip.Id, engine.Strips.DeparturePrinterQueue);
    }

    // Timed presets due in one second fire later-listed first (the engine's preset order), so the later DA files the plan
    // and the earlier one is refused DUP NEW ID.
    [Fact]
    public void TwoTimedDasDueTogether_TheLaterListedFiles()
    {
        string json = ColdAtOak(("DA C172 045", 30), ("DA B738", 30));

        Assert.Equal("p1", StripPrintSource.FindFilingPreset(Aircraft(json))?.PresetId);
        AssertEngineFiles(json, 30, "B738");
    }

    // Offset-0 presets fire at spawn in list order, so the first DA files the plan.
    [Fact]
    public void TwoOffsetZeroDas_TheFirstListedFiles()
    {
        string json = ColdAtOak(("DA C172 045", 0), ("DA B738", 0));

        Assert.Equal("p0", StripPrintSource.FindFilingPreset(Aircraft(json))?.PresetId);
        AssertEngineFiles(json, 1, "C172");
    }

    // An earlier FP files the plan and prints the strip; the later DA answers DUP NEW ID and prints nothing.
    [Fact]
    public void FpPresetBeforeADa_IsThePrintSource_AtItsTime()
    {
        string json = ColdAtOak(("FP B738 220 KOAK KSFO", 30), ("DA C172", 60));

        StripPrintResult result = Print(json);

        Assert.Equal(
            (StripPrintSourceKind.FpPreset, "p0", "FP B738 220 KOAK KSFO", 30),
            (result.Source, result.PresetId, result.PresetText, result.FiringTimeSeconds)
        );
        Assert.Equal("FP", StripPrintSource.FindFilingPreset(Aircraft(json))?.Verb);
        AssertEngineFiles(json, 30, "B738");
    }

    // Offset-0 presets led by a CFIX and holding another command join into one compound, whose DA the dispatcher refuses.
    [Fact]
    public void OffsetZeroDaJoinedAfterACfix_IsNoDa()
    {
        string json = ColdAtOak(("CFIX GRUDG A110", 0), ("DA C172 045", 0));

        StripPrintResult result = Print(json);

        Assert.Equal((StripPrintSourceKind.None, null), (result.Source, result.Fields));
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = ColdEngine(json, _zoa);
        Tick(engine, 5);
        Assert.DoesNotContain(engine.Strips.Items.Values, s => s.AircraftId == Cold);
    }

    // A preset led by AS {tcp} never joins the CFIX compound, so its DA is still the print source.
    [Fact]
    public void AsTcpDaBesideAJoinedCfix_IsStillTheDa()
    {
        StripPrintResult result = Print(ColdAtOak(("CFIX GRUDG A110", 0), ("FH 090", 0), ("AS 3O DA C172 045", 0)));

        Assert.Equal((StripPrintSourceKind.DaPreset, "p2", "DA"), (result.Source, result.PresetId, result.Verb));
    }

    // A planless aircraft whose only filing preset is a VP prints the strip the VP files.
    [Fact]
    public void VpPresetAlone_IsThePrintSource_AndMatchesTheEnginesStripButBox5()
    {
        StripPrintResult result = Print(ColdAtOak(("VP C172 5500 KOAK KSFO", 30)));

        Assert.Equal((StripPrintSourceKind.FpPreset, "p0", 30), (result.Source, result.PresetId, result.FiringTimeSeconds));
        AssertDaMatchesEngine("VP C172 5500 KOAK KSFO", checkBeacon: false);
    }

    private void AssertEngineFiles(string json, int seconds, string type)
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = ColdEngine(json, _zoa);
        Tick(engine, seconds);

        Assert.Equal(type, engine.FindAircraft(Cold)!.FlightPlan.AircraftType);
    }

    // A bare engine over the scenario with the student at OAK_TWR, set as the server's load resolves it.
    private static SimulationEngine ColdEngine(string json, ArtccConfigRoot zoa)
    {
        SimulationEngine engine = AiTestFixture.Load(json, zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = zoa.ResolvePosition(OakTwrPositionId);
        scenario.StudentTcp = zoa.GetTcpForPosition(OakTwrPositionId);
        engine.InitializeFromArtcc();
        return engine;
    }

    private static string[] Without(IEnumerable<string?> fields, int[] dropped) => [.. fields.Select((f, i) => dropped.Contains(i) ? "" : (f ?? ""))];

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }
}
