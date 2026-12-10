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
/// The strip checks on the real ZOA configuration and real positions (OAK ATCT tower and ground, NCT and FAT approach,
/// a ZOA center sector), one test per finding, with the exact texts the aviation rulings settled. The printer checks are
/// pinned against the bare engine's own handler: the check fails a step exactly when the handler refuses it.
/// </summary>
public class StripChecksTests
{
    private const string Departure = "SWA1234";
    private const string Arrival = "ASA451";

    /// <summary>A bay id the ZOA snapshot does not hold, as a bay deleted from the ARTCC leaves a scenario placement.</summary>
    private const string StaleBayId = "01KSTRIPCHECKSTALEBAY00";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();
    private int _ids;

    public StripChecksTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Annotate_InThePrinter_FailsWithTheHandlersMessage()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(0));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_GND", "GND"));

        Assert.Equal(ScenarioEditIssueSeverity.Error, issue.Severity);
        Assert.Equal(ScenarioEditFields.PresetCommand, issue.Field);
        Assert.Equal(aircraft.PresetCommands[0].Id, issue.PresetId);
        Assert.Equal($"Flight strip for {Departure} is still in the printer — move it to a bay first", issue.Message);
        CommandResult handler = HandleAtSpawn(OnGroundAt("OAK"), "OAK_GND", "GND", aircraft.PresetCommands[0].Command);
        Assert.False(handler.Success);
        Assert.Equal(issue.Message, handler.Message);
    }

    [Fact]
    public void Annotate_InTheTowersGroundBay_PassesAsTheHandlerDoes()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(0));

        Assert.Empty(Check(scenario, aircraft, "OAK_TWR", "TWR"));
        Assert.True(HandleAtSpawn(OnGroundAt("OAK"), "OAK_TWR", "TWR", aircraft.PresetCommands[0].Command).Success);
    }

    [Fact]
    public void Offset_InThePrinter_Fails()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), new StripStep(StripStepKind.Offset, 5));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_GND", "GND"));

        Assert.Equal(ScenarioEditIssueSeverity.Error, issue.Severity);
        Assert.Equal(HandleAtSpawn(OnGroundAt("OAK"), "OAK_GND", "GND", aircraft.PresetCommands[0].Command).Message, issue.Message);
    }

    [Fact]
    public void MoveThenAnnotate_FromThePrinter_Passes()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Move("Ground 1", 1, 0), Annotate(10));

        Assert.Empty(Check(scenario, aircraft, "OAK_GND", "GND"));
    }

    [Fact]
    public void Annotate_AfterDelete_Fails()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), new StripStep(StripStepKind.Delete, 5), Annotate(10));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal($"No flight strip for {Departure}", issue.Message);
    }

    [Fact]
    public void Move_RackTheBayDoesNotHave_FailsWithTheHandlersMessage()
    {
        if (_zoa is null)
        {
            return;
        }

        int racks = _zoa.GetAllCommandTargetableStripBays("OAK_TWR").First(b => b.Bay.Name == "Ground 1").Bay.NumberOfRacks;
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Move("Ground 1", racks + 1, 0));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(ScenarioEditIssueSeverity.Error, issue.Severity);
        Assert.Equal($"Rack {racks + 1} out of range (bay Ground 1 has {racks} racks)", issue.Message);
        Assert.Equal(issue.Message, HandleAtSpawn(OnGroundAt("OAK"), "OAK_TWR", "TWR", aircraft.PresetCommands[0].Command).Message);
    }

    [Fact]
    public void HalfCreate_UnknownBay_FailsWithTheHandlersMessage()
    {
        if (_zoa is null)
        {
            return;
        }

        var step = new StripStep(StripStepKind.HalfCreate, 0, FacilityId: "OAK", BayName: "Nowhere", Rack: 1, Lines: ["a"]);
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), step);

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(ScenarioEditIssueSeverity.Error, issue.Severity);
        Assert.StartsWith("Unknown strip bay", issue.Message, StringComparison.Ordinal);
        Assert.Equal(issue.Message, HandleAtSpawn(OnGroundAt("OAK"), "OAK_TWR", "TWR", aircraft.PresetCommands[0].Command).Message);
    }

    [Fact]
    public void HalfCreate_FiveUserLinesPass_TheLineCapCountsTheCallsignLine()
    {
        if (_zoa is null)
        {
            return;
        }

        var step = new StripStep(StripStepKind.HalfCreate, 0, FacilityId: "OAK", BayName: "Ground 1", Rack: 1, Lines: ["a", "b", "c", "d", "e"]);
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), step);

        Assert.Empty(Check(scenario, aircraft, "OAK_TWR", "TWR"));
        Assert.Null(StripPreconditions.LineCapError("HSC", StripPreconditions.HalfStripLineCount(Departure, 5)));
        Assert.Equal(
            "HSC supports at most 6 lines (got 7)",
            StripPreconditions.LineCapError("HSC", StripPreconditions.HalfStripLineCount(Departure, 6))
        );
    }

    [Fact]
    public void ApproachStudent_StepsBeforeTheTakeoffRoll_ErrorAtZero_WarningAfter()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("FAT"), Annotate(0), Annotate(30));

        IReadOnlyList<ScenarioEditIssue> issues = Check(scenario, aircraft, "FAT_F_APP", "APP");

        string text =
            "the strip appears in the FRIANT bay when the aircraft starts its takeoff roll. A step before then fails unless a spawn bay is set.";
        Assert.Equal(
            [(ScenarioEditIssueSeverity.Error, aircraft.PresetCommands[0].Id), (ScenarioEditIssueSeverity.Warning, aircraft.PresetCommands[1].Id)],
            issues.Select(i => (i.Severity, i.PresetId))
        );
        Assert.All(issues, i => Assert.Equal(text, i.Message));
    }

    [Fact]
    public void ApproachStudent_WithASpawnBay_HasNoTakeoffRollFinding()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("FAT"), Annotate(0));
        AccessibleBay other = _zoa.GetAllAccessibleStripBays("FAT_F_APP").First(b => (!b.IsExternal) && (b.Bay.Name != "FRIANT"));
        StripSpawnPlacement.Set(scenario, aircraft.Id, other.Owner.Id, other.Bay.Id, 0, NextId);

        Assert.Empty(Check(scenario, aircraft, "FAT_F_APP", "APP"));
    }

    [Fact]
    public void Arrival_StepsWarnThatTheStripPrintsLate()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(InboundToOak(), Move("NCT", 1, 0, "NCT"));

        IReadOnlyList<ScenarioEditIssue> issues = Check(scenario, aircraft, "OAK_APP", "APP");

        ScenarioEditIssue issue = Assert.Single(issues);
        Assert.Equal(ScenarioEditIssueSeverity.Warning, issue.Severity);
        Assert.Equal(aircraft.PresetCommands[0].Id, issue.PresetId);
        Assert.Equal("prints when airborne and less than 20 minutes from arrival (facility must enable arrival strips)", issue.Message);
    }

    [Fact]
    public void Arrival_FacilityWithArrivalStripsOff_Warns()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(InboundToOak(), Move("Ground 1", 1, 0));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"), i => i.Field == ScenarioEditFields.FlightStrip);

        Assert.Equal(ScenarioEditIssueSeverity.Warning, issue.Severity);
        Assert.Equal("no arrival strip will print automatically", issue.Message);
    }

    [Fact]
    public void Arrival_SpawnBayRow_Warns()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(InboundToOak());
        AccessibleBay nct = _zoa.GetAllAccessibleStripBays("OAK_APP").First(b => !b.IsExternal);
        scenario.FlightStripConfigurations.Add(
            new FlightStripConfiguration
            {
                Id = NextId(),
                FacilityId = nct.Owner.Id,
                BayId = nct.Bay.Id,
                Rack = 0,
                AircraftIds = [aircraft.Id],
            }
        );

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_APP", "APP"));

        Assert.Equal(ScenarioEditIssueSeverity.Warning, issue.Severity);
        Assert.Equal(ScenarioEditFields.StripSpawnBay, issue.Field);
        Assert.Equal("spawn bay is not used for arrival strips; they print to the arrival printer", issue.Message);
    }

    [Fact]
    public void Departure_StaleSpawnBay_WarnsThatItIsUnavailable()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"));
        StoreStaleBay(scenario, aircraft);

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal((ScenarioEditIssueSeverity.Warning, ScenarioEditFields.StripSpawnBay), (issue.Severity, issue.Field));
        Assert.Equal($"spawn bay {StaleBayId} is not available to OAK_TWR; YAAT default applies", issue.Message);
    }

    [Fact]
    public void Overflight_WithASpawnBay_WarnsThatNoStripPrints()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = OnGroundAt("OAK").Replace("\"departure\": \"KOAK\"", "\"departure\": \"KSJC\"", StringComparison.Ordinal);
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(json);
        AccessibleBay local = _zoa.GetAllAccessibleStripBays("OAK_TWR").First(b => b.Bay.Name == "Local 1");
        Assert.Null(StripSpawnPlacement.Set(scenario, aircraft.Id, local.Owner.Id, local.Bay.Id, 0, NextId));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(
            (ScenarioEditIssueSeverity.Warning, ScenarioEditFields.StripSpawnBay, StripChecks.NoSpawnStripText),
            (issue.Severity, issue.Field, issue.Message)
        );
    }

    [Fact]
    public void ApproachStudent_AirborneDeparture_WithAStaleSpawnBay_WarnsThatNoStripPrints()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(Airborne(OnGroundAt("FAT")));
        StoreStaleBay(scenario, aircraft);

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "FAT_F_APP", "APP"));

        Assert.Equal(
            (ScenarioEditIssueSeverity.Warning, ScenarioEditFields.StripSpawnBay, StripChecks.NoSpawnStripText),
            (issue.Severity, issue.Field, issue.Message)
        );
    }

    [Fact]
    public void Departure_WithAValidSpawnBay_HasNoSpawnBayFinding()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"));
        AccessibleBay local = _zoa.GetAllAccessibleStripBays("OAK_TWR").First(b => b.Bay.Name == "Local 1");
        Assert.Null(StripSpawnPlacement.Set(scenario, aircraft.Id, local.Owner.Id, local.Bay.Id, 0, NextId));

        Assert.Empty(Check(scenario, aircraft, "OAK_TWR", "TWR"));
    }

    [Fact]
    public void DroppedAircraft_WithASpawnBay_HasNoSpawnBayFinding()
    {
        if (_zoa is null)
        {
            return;
        }

        // The arrival fixture with no coordinates: the loader drops it, and the ground gate calls it airborne.
        string json = InboundToOak().Replace("\"coordinates\"", "\"unusedCoordinates\"", StringComparison.Ordinal);
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(json);
        StoreStaleBay(scenario, aircraft);

        Assert.True(ScenarioLoader.IsAirborneSpawn(aircraft, "OAK"));
        Assert.False(ScenarioLoader.WillLoad(aircraft));
        Assert.Empty(Check(scenario, aircraft, "OAK_APP", "APP"));
    }

    [Fact]
    public void StaleSpawnBay_WithNoConfig_IsNoSpawnBayFinding()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"));
        StoreStaleBay(scenario, aircraft);

        Assert.Empty(StripChecks.Check(scenario, aircraft, new StripCheckInputs(null, "", null, "OAK")));
    }

    // Pattern traffic filed from and to the primary airport takes the departure branch in StripSpawnDefault.Resolve, so
    // its stored bay is judged as a departure's: valid gives no finding, stale gives the unavailable-bay note.
    [Fact]
    public void AirbornePatternTraffic_WithAValidSpawnBay_HasNoSpawnBayFinding()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(AirbornePatternAtOak());
        AccessibleBay local = _zoa.GetAllAccessibleStripBays("OAK_TWR").First(b => b.Bay.Name == "Local 1");
        StoreBay(scenario, aircraft, local);

        Assert.DoesNotContain(Check(scenario, aircraft, "OAK_TWR", "TWR"), i => i.Field == ScenarioEditFields.StripSpawnBay);
    }

    [Fact]
    public void AirbornePatternTraffic_WithAStaleSpawnBay_WarnsThatItIsUnavailable()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(AirbornePatternAtOak());
        StoreStaleBay(scenario, aircraft);

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal((ScenarioEditIssueSeverity.Warning, ScenarioEditFields.StripSpawnBay), (issue.Severity, issue.Field));
        Assert.Equal($"spawn bay {StaleBayId} is not available to OAK_TWR; YAAT default applies", issue.Message);
    }

    // An arrival whose own bay the student position does not hold has no target, and still gets the arrangement note.
    [Fact]
    public void Arrival_WithNoResolvableTarget_AndASpawnBay_WarnsThatItIsUnused()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(InboundToOak());
        AccessibleBay nct = _zoa.GetAllAccessibleStripBays("OAK_APP").First(b => !b.IsExternal);
        scenario.FlightStripConfigurations.Add(
            new FlightStripConfiguration
            {
                Id = NextId(),
                FacilityId = nct.Owner.Id,
                BayId = nct.Bay.Id,
                Rack = 0,
                AircraftIds = [aircraft.Id],
            }
        );

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "ZZZ_APP", "APP"));

        Assert.Equal(
            (ScenarioEditIssueSeverity.Warning, ScenarioEditFields.StripSpawnBay, StripChecks.ArrivalPlacementText),
            (issue.Severity, issue.Field, issue.Message)
        );
    }

    [Fact]
    public void SpawnBayPlusAMoveAtZero_IsNoFinding()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Move("Ground 1", 1, 0), Annotate(5));
        AccessibleBay local = _zoa.GetAllAccessibleStripBays("OAK_TWR").Single(b => b.Bay.Name == "Local 1");
        StripSpawnPlacement.Set(scenario, aircraft.Id, local.Owner.Id, local.Bay.Id, 0, NextId);

        Assert.Empty(Check(scenario, aircraft, "OAK_GND", "GND"));
        Assert.Empty(Check(scenario, aircraft, "OAK_TWR", "TWR"));
    }

    [Fact]
    public void NoConfig_IsNotChecked_AndNeverThrows()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(0));

        ScenarioEditIssue noConfig = Assert.Single(StripChecks.Check(scenario, aircraft, new StripCheckInputs(null, "", null, "OAK")));
        ScenarioEditIssue noStudent = Assert.Single(StripChecks.Check(scenario, aircraft, new StripCheckInputs(_zoa, "", null, "OAK")));

        Assert.Equal(
            (ScenarioEditIssueSeverity.NotChecked, ScenarioEditFields.FlightStrip, "Not checked: no ARTCC config"),
            (noConfig.Severity, noConfig.Field, noConfig.Message)
        );
        Assert.Equal((ScenarioEditIssueSeverity.NotChecked, "Not checked: no student position"), (noStudent.Severity, noStudent.Message));
    }

    [Fact]
    public void LiveChecks_CarryTheStripFindings_KeyedToThePreset()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(0));
        scenario.StudentPositionId = "01GEAMCGAZ418Q26GEPYNXWZ4A"; // OAK_GND

        IReadOnlyList<ScenarioEditIssue> withConfig = ScenarioEditChecks.Run(
            scenario,
            new ScenarioEditInputs(() => true, null, null, _zoa, null, null)
        );
        IReadOnlyList<ScenarioEditIssue> withoutConfig = ScenarioEditChecks.Run(
            scenario,
            new ScenarioEditInputs(() => true, null, null, null, null, null)
        );

        ScenarioEditIssue issue = Assert.Single(withConfig, i => i.Field == ScenarioEditFields.PresetCommand);
        Assert.Equal(
            (ScenarioEditIssueSeverity.Error, aircraft.Id, aircraft.PresetCommands[0].Id),
            (issue.Severity, issue.AircraftId, issue.PresetId)
        );
        ScenarioEditIssue notChecked = Assert.Single(withoutConfig, i => i.Field == ScenarioEditFields.FlightStrip);
        Assert.Equal(ScenarioEditIssueSeverity.NotChecked, notChecked.Severity);
    }

    [Fact]
    public void Move_AfterDelete_FailsAsTheHandlerDoes()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Delete(0), Move("Ground 1", 1, 30));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(
            (ScenarioEditIssueSeverity.Error, aircraft.PresetCommands[1].Id, $"No flight strip for {Departure}"),
            (issue.Severity, issue.PresetId, issue.Message)
        );
    }

    [Fact]
    public void Delete_Twice_TheSecondFails()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Delete(0), Delete(30));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(
            (ScenarioEditIssueSeverity.Error, aircraft.PresetCommands[1].Id, $"No flight strip for {Departure}"),
            (issue.Severity, issue.PresetId, issue.Message)
        );
    }

    [Fact]
    public void Move_OnAnOverflightWithNoStrip_FailsWithTheHandlersMessage()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = OnGroundAt("OAK").Replace("\"departure\": \"KOAK\"", "\"departure\": \"KSJC\"", StringComparison.Ordinal);
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(json, Move("Ground 1", 1, 0));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal((ScenarioEditIssueSeverity.Error, $"No flight strip for {Departure}"), (issue.Severity, issue.Message));
        Assert.Equal(issue.Message, HandleAtSpawn(json, "OAK_TWR", "TWR", aircraft.PresetCommands[0].Command).Message);
    }

    [Fact]
    public void Move_OnAnArrivalWithArrivalStripsOff_Fails()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(InboundToOak(), Move("Ground 1", 1, 0));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"), i => i.Field == ScenarioEditFields.PresetCommand);

        Assert.Equal((ScenarioEditIssueSeverity.Error, $"No flight strip ARRIVAL_{Arrival}"), (issue.Severity, issue.Message));
    }

    [Fact]
    public void PatternTraffic_Airborne_ArrivalIdStep_IsNotChecked()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(AirbornePatternAtOak(), Annotate(0));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(
            (ScenarioEditIssueSeverity.NotChecked, aircraft.PresetCommands[0].Id, "Not checked: pattern traffic also gets an arrival strip"),
            (issue.Severity, issue.PresetId, issue.Message)
        );
    }

    [Fact]
    public void ApproachStudent_AirborneDeparture_StripStep_HasNoStrip()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay friant = _zoa.GetAllCommandTargetableStripBays("FAT_F_APP").First(b => b.Bay.Name == "FRIANT");
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(Airborne(OnGroundAt("FAT")), Move(friant.Bay.Name, 1, 0, friant.Owner.Id));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "FAT_F_APP", "APP"));

        Assert.Equal((ScenarioEditIssueSeverity.Error, $"No flight strip for {Departure}"), (issue.Severity, issue.Message));
    }

    [Theory]
    [InlineData(StripStepKind.HalfAmend)]
    [InlineData(StripStepKind.HalfMove)]
    [InlineData(StripStepKind.HalfOffset)]
    [InlineData(StripStepKind.HalfSlide)]
    [InlineData(StripStepKind.HalfDelete)]
    public void HalfStripVerb_WithNoHalfStrip_FailsWithTheHandlersMessage(StripStepKind kind)
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), HalfVerb(kind, 0));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal((ScenarioEditIssueSeverity.Error, $"No half-strip matching '{Departure}'"), (issue.Severity, issue.Message));
        Assert.Equal(issue.Message, HandleAtSpawn(OnGroundAt("OAK"), "OAK_TWR", "TWR", aircraft.PresetCommands[0].Command).Message);
    }

    [Theory]
    [InlineData(StripStepKind.HalfAmend)]
    [InlineData(StripStepKind.HalfMove)]
    [InlineData(StripStepKind.HalfOffset)]
    [InlineData(StripStepKind.HalfSlide)]
    [InlineData(StripStepKind.HalfDelete)]
    public void HalfStripVerb_AfterACreate_Passes(StripStepKind kind)
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), HalfCreate("Ground 1", 0), HalfVerb(kind, 10));

        Assert.Empty(Check(scenario, aircraft, "OAK_TWR", "TWR"));
    }

    [Fact]
    public void HalfStripVerb_AfterADelete_Fails()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(
            OnGroundAt("OAK"),
            HalfCreate("Ground 1", 0),
            new StripStep(StripStepKind.HalfDelete, 10),
            new StripStep(StripStepKind.HalfOffset, 20)
        );

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal((aircraft.PresetCommands[2].Id, $"No half-strip matching '{Departure}'"), (issue.PresetId, issue.Message));
    }

    [Fact]
    public void HalfMove_ToAnUnknownBay_FailsWithTheHandlersMessage()
    {
        if (_zoa is null)
        {
            return;
        }

        var move = new StripStep(StripStepKind.HalfMove, 10, FacilityId: "OAK", BayName: "Nowhere", Rack: 1);
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), HalfCreate("Ground 1", 0), move);

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal((ScenarioEditIssueSeverity.Error, aircraft.PresetCommands[1].Id), (issue.Severity, issue.PresetId));
        Assert.StartsWith("Unknown strip bay or invalid rack/index", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondHalfCreate_IsAnError_AndLaterHalfStepsFailAsTheHandlerWould()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(
            OnGroundAt("OAK"),
            HalfCreate("Ground 1", 0),
            HalfCreate("Local 1", 10),
            new StripStep(StripStepKind.HalfOffset, 20)
        );

        IReadOnlyList<ScenarioEditIssue> issues = Check(scenario, aircraft, "OAK_TWR", "TWR");

        Assert.Equal(
            [(ScenarioEditIssueSeverity.Error, aircraft.PresetCommands[1].Id), (ScenarioEditIssueSeverity.Error, aircraft.PresetCommands[2].Id)],
            issues.Select(i => (i.Severity, i.PresetId))
        );
        Assert.Equal(StripChecks.SecondHalfStripText, issues[0].Message);
        Assert.StartsWith($"Multiple half-strips match '{Departure}'", issues[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FullAndHalfStripSteps_OnOneAircraft_Warn()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(0), HalfCreate("Ground 1", 10));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal((ScenarioEditIssueSeverity.Warning, ScenarioEditFields.FlightStrip, null), (issue.Severity, issue.Field, issue.PresetId));
        Assert.Equal(StripChecks.MixedStripKindsText, issue.Message);
        Assert.Contains("full-strip", issue.Message, StringComparison.Ordinal);
        Assert.Contains("half-strip", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FullAndHalfStripSteps_WithNoConfigOrNoStudent_WarnAndReportNotChecked()
    {
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(0), HalfCreate("Ground 1", 10));

        IReadOnlyList<ScenarioEditIssue> noConfig = StripChecks.Check(scenario, aircraft, new StripCheckInputs(null, "", null, "OAK"));
        IReadOnlyList<ScenarioEditIssue> noStudent = StripChecks.Check(scenario, aircraft, new StripCheckInputs(_zoa, "", null, "OAK"));

        Assert.Equal(
            [(ScenarioEditIssueSeverity.Warning, StripChecks.MixedStripKindsText), (ScenarioEditIssueSeverity.NotChecked, StripChecks.NoConfigText)],
            noConfig.Select(i => (i.Severity, i.Message))
        );
        Assert.Equal(
            [(ScenarioEditIssueSeverity.Warning, StripChecks.MixedStripKindsText), (ScenarioEditIssueSeverity.NotChecked, StripChecks.NoStudentText)],
            noStudent.Select(i => (i.Severity, i.Message))
        );
    }

    [Fact]
    public void Arrival_HalfStripSteps_HaveNoPrinterNote()
    {
        if (_zoa is null)
        {
            return;
        }

        var create = new StripStep(StripStepKind.HalfCreate, 0, FacilityId: "NCT", BayName: "NCT", Rack: 1, Lines: ["A"]);
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(InboundToOak(), create, new StripStep(StripStepKind.HalfOffset, 10));

        Assert.Empty(Check(scenario, aircraft, "OAK_APP", "APP"));
    }

    [Fact]
    public void ApproachStudent_HalfStripStepsBeforeTheTakeoffRoll_HaveNoTakeoffRollFinding()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay friant = _zoa.GetAllCommandTargetableStripBays("FAT_F_APP").First(b => b.Bay.Name == "FRIANT");
        var create = new StripStep(StripStepKind.HalfCreate, 0, FacilityId: friant.Owner.Id, BayName: friant.Bay.Name, Rack: 1, Lines: ["A"]);
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("FAT"), create, new StripStep(StripStepKind.HalfSlide, 30));

        Assert.Empty(Check(scenario, aircraft, "FAT_F_APP", "APP"));
    }

    [Fact]
    public void ExternalOnlyAircraft_IsChecked_AsAnOwnedStepWouldBe()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"));
        aircraft.PresetCommands.Add(ExternalPreset("WAIT 5 AN 10 X"));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_GND", "GND"));

        Assert.Equal((ScenarioEditIssueSeverity.Error, ScenarioEditFields.PresetCommand, "E1"), (issue.Severity, issue.Field, issue.PresetId));
        Assert.Equal($"Flight strip for {Departure} is still in the printer — move it to a bay first", issue.Message);
    }

    [Fact]
    public void AtOrAfterExternalStep_NeverYieldsAnError()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"));
        aircraft.PresetCommands.Add(ExternalPreset("AT SUNOL AN 10 X"));

        IReadOnlyList<ScenarioEditIssue> issues = Check(scenario, aircraft, "OAK_GND", "GND");

        Assert.DoesNotContain(issues, i => i.Severity == ScenarioEditIssueSeverity.Error);
        ScenarioEditIssue issue = Assert.Single(issues);
        Assert.Equal(
            (ScenarioEditIssueSeverity.NotChecked, "E1", StripChecks.ConditionalStepText("at SUNOL")),
            (issue.Severity, issue.PresetId, issue.Message)
        );
    }

    [Fact]
    public void ExternalHalfStep_BesideOwnedFullSteps_Warns()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(0));
        aircraft.PresetCommands.Add(ExternalPreset("WAIT 10 HSC OAK/Ground 1/1 RWY 30"));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(
            (ScenarioEditIssueSeverity.Warning, ScenarioEditFields.FlightStrip, StripChecks.MixedStripKindsText),
            (issue.Severity, issue.Field, issue.Message)
        );
    }

    // A planless aircraft's DA preset prints its strip at the DA's time: a step before it finds no strip, as it does with
    // no DA at all, and a step from it finds the strip in the departure printer.
    [Fact]
    public void DaPreset_AStepBeforeTheDaHasNoStrip_AStepFromItPasses()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = StripTestJson.WithoutFlightPlan(OnGroundAt("OAK"));
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(json, Move("Ground 1", 1, 10), Move("Ground 1", 1, 30));
        Assert.Null(aircraft.FlightPlan);
        ScenarioEditIssue[] withoutDa = [.. Check(scenario, aircraft, "OAK_TWR", "TWR")];
        aircraft.PresetCommands.Add(
            new PresetCommand
            {
                Id = "DA1",
                Command = "DA C172 045",
                TimeOffset = 30,
            }
        );

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(2, withoutDa.Length);
        Assert.Equal(withoutDa[0], issue);
        Assert.Equal((ScenarioEditIssueSeverity.Error, $"No flight strip for {Departure}"), (issue.Severity, issue.Message));
        Assert.Equal(aircraft.PresetCommands[0].Id, issue.PresetId);
    }

    [Fact]
    public void Fix_ExternalMoveWithNoRack_ThenAnOwnedAnnotate_HasNoError()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(20));
        aircraft.PresetCommands.Add(ExternalPreset("WAIT 10 STRIP OAK/Ground 1"));

        Assert.Empty(Check(scenario, aircraft, "OAK_GND", "GND"));
    }

    /// <summary>
    /// The S2-SFO-1 shape: a departure whose only strip preset is <c>WAIT 30 STRIP Local</c>, a bare bay as vNAS scenarios
    /// write it. The checks read it the way the engine does, so it is checked rather than "Not checked".
    /// </summary>
    [Fact]
    public void ExternalBareBayMove_IsChecked()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("SFO"));
        aircraft.PresetCommands.Add(ExternalPreset("WAIT 30 STRIP Local"));

        Assert.DoesNotContain(Check(scenario, aircraft, "SFO_TWR", "TWR"), i => i.Severity == ScenarioEditIssueSeverity.NotChecked);
    }

    [Fact]
    public void ExternalTimeCertainMove_ThenAnOwnedAnnotate_HasNoError()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(10));
        aircraft.PresetCommands.Add(ExternalPreset("WAIT 5 STRIP OAK/Ground 1/1"));

        Assert.Empty(Check(scenario, aircraft, "OAK_GND", "GND"));
    }

    [Fact]
    public void Fix_ExternalHalfCreateWithNoRack_ThenAnOwnedAmend_HasNoError()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay friant = _zoa.GetAllAccessibleStripBays("FAT_F_APP").First(b => b.Bay.Name == "FRIANT");
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("FAT"), new StripStep(StripStepKind.HalfAmend, 20, Lines: ["IFR"]));
        aircraft.PresetCommands.Add(ExternalPreset($"WAIT 10 HSC {friant.Owner.Id}/FRIANT RWY30"));

        Assert.Empty(Check(scenario, aircraft, "FAT_F_APP", "APP"));
    }

    [Fact]
    public void ExternalStepBeforeTheTakeoffRoll_IsJudgedAtItsFiringTime_AsAnOwnedStepThere()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario ownedScenario, ScenarioAircraft ownedAircraft) = WithSteps(OnGroundAt("FAT"), Annotate(5));
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("FAT"));
        aircraft.PresetCommands.Add(ExternalPreset("WAIT 5 AN 10 X"));

        ScenarioEditIssue owned = Assert.Single(Check(ownedScenario, ownedAircraft, "FAT_F_APP", "APP"));
        ScenarioEditIssue external = Assert.Single(Check(scenario, aircraft, "FAT_F_APP", "APP"));

        Assert.Equal(ScenarioEditIssueSeverity.Warning, owned.Severity);
        Assert.Equal((owned.Severity, owned.Message, "E1"), (external.Severity, external.Message, external.PresetId));
    }

    [Fact]
    public void Fix_ApplyingExternalStepTheEditorCannotPreview_IsNotChecked()
    {
        if (_zoa is null)
        {
            return;
        }

        const string command = "WAIT 5 HSC OAK/Local 1/1 A\\B\\C\\D\\E\\F";
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"));
        aircraft.PresetCommands.Add(ExternalPreset(command));

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(
            (ScenarioEditIssueSeverity.NotChecked, "E1", StripChecks.CannotPreviewText(command)),
            (issue.Severity, issue.PresetId, issue.Message)
        );
    }

    // A conditional external step that targets this strip may fire before a later owned step and move the strip, so the
    // owned step's printer finding is a warning naming it.
    [Fact]
    public void ConditionalExternalMove_ThenAnOwnedAnnotateInThePrinter_Warns()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(60));
        aircraft.PresetCommands.Add(ExternalPreset("AT SUNOL STRIP OAK/Local 1/1"));

        IReadOnlyList<ScenarioEditIssue> issues = Check(scenario, aircraft, "OAK_GND", "GND");

        Assert.DoesNotContain(issues, i => i.Severity == ScenarioEditIssueSeverity.Error);
        ScenarioEditIssue owned = Assert.Single(issues, i => i.PresetId == aircraft.PresetCommands[0].Id);
        Assert.Equal(
            (
                ScenarioEditIssueSeverity.Warning,
                $"Flight strip for {Departure} is still in the printer — move it to a bay first"
                    + " (may differ: AT SUNOL STRIP OAK/Local 1/1 at or after T+0:00 may have changed the strip first)"
            ),
            (owned.Severity, owned.Message)
        );
    }

    // A destination error does not depend on where the strip is, so a conditional step before it leaves it an error.
    [Fact]
    public void ConditionalExternalMove_ThenAnOwnedMoveToARackTheBayDoesNotHave_StaysAnError()
    {
        if (_zoa is null)
        {
            return;
        }

        int racks = _zoa.GetAllCommandTargetableStripBays("OAK_TWR").First(b => b.Bay.Name == "Ground 1").Bay.NumberOfRacks;
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Move("Ground 1", racks + 1, 60));
        aircraft.PresetCommands.Add(ExternalPreset("AT SUNOL STRIP OAK/Local 1/1"));

        ScenarioEditIssue owned = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"), i => i.PresetId == aircraft.PresetCommands[0].Id);

        Assert.Equal(
            (ScenarioEditIssueSeverity.Error, $"Rack {racks + 1} out of range (bay Ground 1 has {racks} racks)"),
            (owned.Severity, owned.Message)
        );
    }

    // Only a conditional step of the same strip kind may change what a step depends on: a half-strip HSC does not move
    // the full strip.
    [Fact]
    public void ConditionalExternalHalfCreate_ThenAnOwnedAnnotateInThePrinter_StaysAnError()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(60));
        aircraft.PresetCommands.Add(ExternalPreset("AT SUNOL HSC OAK/Ground 1/1 RWY 30"));

        ScenarioEditIssue owned = Assert.Single(Check(scenario, aircraft, "OAK_GND", "GND"), i => i.PresetId == aircraft.PresetCommands[0].Id);

        Assert.Equal(
            (ScenarioEditIssueSeverity.Error, $"Flight strip for {Departure} is still in the printer — move it to a bay first"),
            (owned.Severity, owned.Message)
        );
    }

    [Fact]
    public void ConditionalExternalMove_ThenAnOwnedHalfMoveWithNoHalfStrip_StaysAnError()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), HalfVerb(StripStepKind.HalfMove, 60));
        aircraft.PresetCommands.Add(ExternalPreset("AT SUNOL STRIP OAK/Local 1/1"));

        ScenarioEditIssue owned = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"), i => i.PresetId == aircraft.PresetCommands[0].Id);

        Assert.Equal((ScenarioEditIssueSeverity.Error, $"No half-strip matching '{Departure}'"), (owned.Severity, owned.Message));
    }

    // A conditional step whose earliest time is after the owned step cannot have fired first.
    [Fact]
    public void ConditionalExternalMoveAfterTheOwnedStep_LeavesThePrinterError()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), Annotate(60));
        aircraft.PresetCommands.Add(ExternalPreset("WAIT 90 AT SUNOL STRIP OAK/Local 1/1"));

        ScenarioEditIssue owned = Assert.Single(Check(scenario, aircraft, "OAK_GND", "GND"), i => i.PresetId == aircraft.PresetCommands[0].Id);

        Assert.Equal(
            (ScenarioEditIssueSeverity.Error, $"Flight strip for {Departure} is still in the printer — move it to a bay first"),
            (owned.Severity, owned.Message)
        );
    }

    [Fact]
    public void ConditionalExternalHalfCreate_ThenAnOwnedHalfMove_Warns()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"), HalfVerb(StripStepKind.HalfMove, 60));
        aircraft.PresetCommands.Add(ExternalPreset("AT SUNOL HSC OAK/Local 1/1 RWY 30"));

        ScenarioEditIssue owned = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"), i => i.PresetId == aircraft.PresetCommands[0].Id);

        Assert.Equal(
            (
                ScenarioEditIssueSeverity.Warning,
                $"No half-strip matching '{Departure}'"
                    + " (may differ: AT SUNOL HSC OAK/Local 1/1 RWY 30 at or after T+0:00 may have changed the strip first)"
            ),
            (owned.Severity, owned.Message)
        );
    }

    [Fact]
    public void ConditionalExternalMove_ThenAnOwnedStepBeforeTheTakeoffRollAtZero_Warns()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("FAT"), Annotate(0));
        aircraft.PresetCommands.Add(ExternalPreset("AT SUNOL STRIP OAK/Local 1/1"));

        ScenarioEditIssue owned = Assert.Single(Check(scenario, aircraft, "FAT_F_APP", "APP"), i => i.PresetId == aircraft.PresetCommands[0].Id);

        Assert.Equal(
            (
                ScenarioEditIssueSeverity.Warning,
                "the strip appears in the FRIANT bay when the aircraft starts its takeoff roll. A step before then fails unless a spawn bay is set."
                    + " (may differ: AT SUNOL STRIP OAK/Local 1/1 at or after T+0:00 may have changed the strip first)"
            ),
            (owned.Severity, owned.Message)
        );
    }

    private static PresetCommand ExternalPreset(string command) =>
        new()
        {
            Id = "E1",
            Command = command,
            TimeOffset = 0,
        };

    private static StripStep HalfCreate(string bay, int time) =>
        new(StripStepKind.HalfCreate, time, FacilityId: "OAK", BayName: bay, Rack: 1, Lines: ["RWY 30"]);

    private static StripStep HalfVerb(StripStepKind kind, int time) =>
        kind switch
        {
            StripStepKind.HalfAmend => new(kind, time, Lines: ["IFR"]),
            StripStepKind.HalfMove => new(kind, time, FacilityId: "OAK", BayName: "Local 1", Rack: 1),
            _ => new(kind, time),
        };

    private IReadOnlyList<ScenarioEditIssue> Check(Scenario scenario, ScenarioAircraft aircraft, string callsign, string type) =>
        StripChecks.Check(scenario, aircraft, new StripCheckInputs(_zoa, callsign, type, scenario.PrimaryAirportId));

    private string NextId() => $"01KSTRIPCHECK{++_ids:D13}";

    // A stored spawn placement in a bay the configuration holds. Pattern traffic is written directly: the placement setter
    // refuses an aircraft StripCommandText.IsArrival calls an arrival, which airborne pattern traffic filed primary to
    // primary is.
    private void StoreBay(Scenario scenario, ScenarioAircraft aircraft, AccessibleBay bay) =>
        scenario.FlightStripConfigurations.Add(
            new FlightStripConfiguration
            {
                Id = NextId(),
                FacilityId = bay.Owner.Id,
                BayId = bay.Bay.Id,
                Rack = 0,
                AircraftIds = [aircraft.Id],
            }
        );

    // A stored spawn placement naming a bay the ZOA snapshot does not hold; the facility id is not read against it.
    private void StoreStaleBay(Scenario scenario, ScenarioAircraft aircraft) =>
        scenario.FlightStripConfigurations.Add(
            new FlightStripConfiguration
            {
                Id = NextId(),
                FacilityId = "OAK",
                BayId = StaleBayId,
                Rack = 0,
                AircraftIds = [aircraft.Id],
            }
        );

    private (Scenario, ScenarioAircraft) WithSteps(string json, params StripStep[] steps)
    {
        Scenario scenario = ScenarioDocument.Read(json).Scenario;
        ScenarioAircraft aircraft = scenario.Aircraft[0];
        aircraft.PresetCommands = StripPresets.Write(aircraft, scenario.PrimaryAirportId, steps, NextId);
        return (scenario, aircraft);
    }

    private static StripStep Delete(int time) => new(StripStepKind.Delete, time);

    // The on-ground fixture lifted into the air: an airborne Coordinates spawn over the field.
    private static string Airborne(string json) =>
        json.Replace("\"altitude\": 336,", "\"altitude\": 3000,", StringComparison.Ordinal)
            .Replace("\"altitude\": 9,", "\"altitude\": 1500,", StringComparison.Ordinal)
            .Replace("\"speed\": 0", "\"speed\": 180", StringComparison.Ordinal);

    // Pattern traffic: filed from and to OAK, airborne over the field.
    private static string AirbornePatternAtOak() =>
        Airborne(OnGroundAt("OAK")).Replace("\"destination\": \"KLAX\"", "\"destination\": \"KOAK\"", StringComparison.Ordinal);

    private static StripStep Annotate(int time) => new(StripStepKind.Annotate, time, Box: StripBox.FromCanonical("1"), Text: "X");

    private static StripStep Move(string bay, int rack, int time, string facility = "OAK") =>
        new(StripStepKind.Move, time, FacilityId: facility, BayName: bay, Rack: rack);

    // The step's command applied by the engine's own strip handler right after the aircraft's spawn print.
    private CommandResult HandleAtSpawn(string json, string positionCallsign, string positionType, string command)
    {
        SimulationEngine engine = AiTestFixture.Load(json, _zoa!, 7, []);
        SimScenarioState state = engine.Scenario!;
        state.StudentPosition = TrackOwner.CreateStars(positionCallsign, positionCallsign[..3], 3, "O");
        state.StudentPositionType = positionType;
        engine.InitializeFromArtcc();
        AircraftState aircraft = engine.FindAircraft(Departure)!;
        engine.AfterAircraftSpawned(aircraft);
        ParsedCommand parsed = CommandParser.ParseCompound(command, aircraft.FlightPlan.Route).Value!.Blocks[0].Commands[0];
        return StripCommandHandler.Handle(engine, parsed, Departure, null).Result;
    }

    private static string OnGroundAt(string primary) =>
        $$"""
            {
              "id": "strip-checks",
              "name": "Strip checks",
              "artccId": "ZOA",
              "primaryAirportId": "{{primary}}",
              "aircraft": [
                {
                  "id": "01KSTRIPCHECKAIRCRAFT00001",
                  "aircraftId": "{{Departure}}",
                  "aircraftType": "B738",
                  "transponderMode": "C",
                  "startingConditions": {
                    "type": "Coordinates",
                    "coordinates": { "lat": {{(primary == "FAT" ? "36.7762" : "37.7213")}}, "lon": {{(
                primary == "FAT" ? "-119.7181" : "-122.2208"
            )}} },
                    "altitude": {{(primary == "FAT" ? "336" : "9")}},
                    "heading": 290,
                    "speed": 0
                  },
                  "flightplan": {
                    "rules": "IFR",
                    "departure": "K{{primary}}",
                    "destination": "KLAX",
                    "cruiseAltitude": 24000,
                    "cruiseSpeed": 250,
                    "route": "",
                    "remarks": "",
                    "aircraftType": "B738"
                  },
                  "presetCommands": [],
                  "spawnDelay": 0,
                  "airportId": "{{primary}}",
                  "difficulty": "Easy"
                }
              ]
            }
            """;

    private static string InboundToOak() =>
        $$"""
            {
              "id": "strip-checks-arrival",
              "name": "Strip checks arrival",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "01KSTRIPCHECKAIRCRAFT00002",
                  "aircraftId": "{{Arrival}}",
                  "aircraftType": "B738",
                  "transponderMode": "C",
                  "startingConditions": {
                    "type": "Coordinates",
                    "coordinates": { "lat": 37.7213, "lon": -121.37 },
                    "altitude": 8000,
                    "heading": 270,
                    "speed": 250
                  },
                  "flightplan": {
                    "rules": "IFR",
                    "departure": "KSEA",
                    "destination": "KOAK",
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
}
