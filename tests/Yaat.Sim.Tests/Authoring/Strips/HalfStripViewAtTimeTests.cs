using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring.Strips;

/// <summary>
/// The strip editor's half-strip at a view time: the owned half-strip steps at or before the time, folded as the half-strip
/// handlers apply them, on the real ZOA configuration's OAK bays from the OAK tower position. HSC creates it, HSA, HSM, HSO,
/// HSS and HSD need one, a refused step changes nothing, and a second HSC leaves the first one shown.
/// </summary>
public class HalfStripViewAtTimeTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    [Fact]
    public void Create_ShowsTheLinesAndTheBay_FromItsTime()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps = [Create(10, "Local 1", 2, "RWY 30", "IFR")];

        HalfStripView before = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 9);
        HalfStripView after = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 10);

        Assert.False(before.Exists);
        Assert.Equal("No half-strip", before.Description);
        Assert.Empty(before.Lines);
        Assert.True(after.Exists);
        Assert.Equal("In OAK / Local 1, rack 2", after.Description);
        Assert.Equal(["RWY 30", "IFR"], after.Lines);
        Assert.Equal(("OAK", "Local 1", 2), (after.FacilityId, after.BayName, after.Rack));
        Assert.False(after.IsRight);
        Assert.False(after.IsOffset);
    }

    [Fact]
    public void Amend_ReplacesTheLines()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps = [Create(0, "Local 1", 1, "RWY 30"), new(StripStepKind.HalfAmend, 20, Lines: ["RWY 28R", "VFR", "HOLD"])];

        Assert.Equal(["RWY 30"], HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 19).Lines);
        Assert.Equal(["RWY 28R", "VFR", "HOLD"], HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 20).Lines);
    }

    [Fact]
    public void Move_ToABayTheStudentCanTarget_MovesIt_WithItsSlot()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps = [Create(0, "Ground 1", 1), Move(30, "Local 1", 2, slot: 1)];

        HalfStripView view = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 30);

        Assert.Equal("In OAK / Local 1, rack 2, slot 1", view.Description);
        Assert.Equal(1, view.Slot);
    }

    [Fact]
    public void Move_ToAnUnknownBayOrARackTheBayLacks_LeavesItWhereItWas()
    {
        if (_zoa is null)
        {
            return;
        }

        int racks = Zoa().GetAllAccessibleStripBays("OAK_TWR").First(b => b.Bay.Name == "Ground 1").Bay.NumberOfRacks;
        StripStep[] steps = [Create(0, "Local 1", 1), Move(10, "NOSUCH", 1), Move(20, "Ground 1", racks + 1)];

        Assert.Equal("In OAK / Local 1, rack 1", HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 30).Description);
    }

    [Fact]
    public void OffsetAndSlide_EachToggle_AndTheDescriptionNamesTheState()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps =
        [
            Create(0, "Local 1", 2),
            new(StripStepKind.HalfSlide, 10),
            new(StripStepKind.HalfOffset, 20),
            new(StripStepKind.HalfSlide, 30),
            new(StripStepKind.HalfOffset, 40),
        ];

        HalfStripView slid = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 10);
        HalfStripView both = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 20);
        HalfStripView offsetOnly = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 30);
        HalfStripView neither = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 40);

        Assert.Equal((true, false), (slid.IsRight, slid.IsOffset));
        Assert.Equal("In OAK / Local 1, rack 2 \u00b7 slid right", slid.Description);
        Assert.Equal((true, true), (both.IsRight, both.IsOffset));
        Assert.Equal("In OAK / Local 1, rack 2 \u00b7 slid right \u00b7 offset", both.Description);
        Assert.Equal((false, true), (offsetOnly.IsRight, offsetOnly.IsOffset));
        Assert.Equal((false, false), (neither.IsRight, neither.IsOffset));
    }

    [Fact]
    public void Delete_EndsIt_AndACreateAfterMakesAFreshOne()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps =
        [
            Create(0, "Local 1", 1, "OLD"),
            new(StripStepKind.HalfSlide, 5),
            new(StripStepKind.HalfDelete, 10),
            Create(20, "Ground 1", 1, "NEW"),
        ];

        HalfStripView deleted = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 10);
        HalfStripView again = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 20);

        Assert.False(deleted.Exists);
        Assert.Equal("Half-strip deleted", deleted.Description);
        Assert.True(again.Exists);
        Assert.Equal(["NEW"], again.Lines);
        Assert.False(again.IsRight);
        Assert.Equal("In OAK / Ground 1, rack 1", again.Description);
    }

    [Fact]
    public void AmendMoveOffsetSlideOrDelete_WithNoHalfStrip_ChangeNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps =
        [
            new(StripStepKind.HalfAmend, 0, Lines: ["X"]),
            Move(5, "Ground 1", 1),
            new(StripStepKind.HalfOffset, 10),
            new(StripStepKind.HalfSlide, 15),
            new(StripStepKind.HalfDelete, 20),
        ];

        HalfStripView view = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 30);

        Assert.False(view.Exists);
        Assert.Equal("No half-strip", view.Description);
        Assert.False(view.IsOffset);
        Assert.False(view.IsRight);
    }

    [Fact]
    public void ASecondCreate_LeavesTheFirstShown()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps = [Create(0, "Local 1", 1, "FIRST"), Create(10, "Ground 1", 1, "SECOND")];

        HalfStripView view = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 10);

        Assert.Equal(["FIRST"], view.Lines);
        Assert.Equal("In OAK / Local 1, rack 1", view.Description);
    }

    [Fact]
    public void ACreateIntoAnUnknownBayOrARackTheBayLacks_CreatesNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        int racks = Zoa().GetAllAccessibleStripBays("OAK_TWR").First(b => b.Bay.Name == "Local 1").Bay.NumberOfRacks;

        Assert.False(HalfStripViewAtTime.Fold([Create(0, "NOSUCH", 1)], [], Inputs(), Callsign, 0).Exists);
        Assert.False(HalfStripViewAtTime.Fold([Create(0, "Local 1", racks + 1)], [], Inputs(), Callsign, 0).Exists);
        Assert.False(HalfStripViewAtTime.Fold([Create(0, "Local 1", 1)], [], new StripCheckInputs(null, "", null, "OAK"), Callsign, 0).Exists);
    }

    [Fact]
    public void FiveUserLines_AreCreated()
    {
        if (_zoa is null)
        {
            return;
        }

        HalfStripView view = HalfStripViewAtTime.Fold([Create(0, "Local 1", 1, "A", "B", "C", "D", "E")], [], Inputs(), Callsign, 0);

        Assert.Equal(["A", "B", "C", "D", "E"], view.Lines);
    }

    [Fact]
    public void SameTimeSteps_ApplyInPresetOrder()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep create = Create(10, "Local 1", 1, "CREATED");
        StripStep amend = new(StripStepKind.HalfAmend, 10, Lines: ["AMENDED"]);

        // Steps not yet written (no preset index) at one second apply in the given order, as Write writes them: the create
        // then the amend; the amend before the create is refused, then the create.
        Assert.Equal(["AMENDED"], HalfStripViewAtTime.Fold([create, amend], [], Inputs(), Callsign, 10).Lines);
        Assert.Equal(["CREATED"], HalfStripViewAtTime.Fold([amend, create], [], Inputs(), Callsign, 10).Lines);
    }

    [Fact]
    public void FullStripSteps_DoNotTouchTheHalfStrip()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps = [Create(0, "Local 1", 1), new(StripStepKind.Delete, 5), new(StripStepKind.Offset, 6)];

        HalfStripView view = HalfStripViewAtTime.Fold(steps, [], Inputs(), Callsign, 10);

        Assert.True(view.Exists);
        Assert.False(view.IsOffset);
    }

    // The two judges of a half-strip step agree: every half step StripChecks refuses leaves the folded half-strip as it was,
    // and every one it accepts changes it. Both read the steps as StripPresets writes and reads them.
    [Fact]
    public void StripChecksAndTheHalfFold_JudgeTheSameStepsAlike()
    {
        if (_zoa is null)
        {
            return;
        }

        TestVnasData.EnsureInitialized();
        Scenario scenario = ScenarioDocument.Read(OnGroundAtOak()).Scenario;
        scenario.StudentPositionId = "01GEAMB98RKCPP9HCNPW5AVDA5";
        ScenarioAircraft aircraft = scenario.Aircraft[0];
        StripStep[] written =
        [
            new(StripStepKind.HalfAmend, 5, Lines: ["EARLY"]),
            Create(10, "Local 1", 1, "RWY 30"),
            Move(20, "NOSUCH", 1),
            Move(30, "Local 1", 2),
            new(StripStepKind.HalfAmend, 40, Lines: ["RWY 28R"]),
            new(StripStepKind.HalfOffset, 45),
            new(StripStepKind.HalfDelete, 50),
            new(StripStepKind.HalfOffset, 55),
            Create(60, "Local 1", 1, "AGAIN"),
            Create(70, "Local 1", 2, "SECOND"),
            Move(80, "Local 1", 2),
            new(StripStepKind.HalfSlide, 90),
        ];
        int next = 0;
        aircraft.PresetCommands = StripPresets.Write(aircraft, "OAK", written, () => $"preset-{next++}");
        var inputs = StripCheckInputs.From(scenario, _zoa);
        IReadOnlyList<StripStep> owned = StripPresets.Read(aircraft, "OAK").Owned;
        IReadOnlyList<ScenarioEditIssue> issues = StripChecks.Check(scenario, aircraft, inputs);

        bool[] refused = [.. owned.Select(s => issues.Any(i => (i.PresetId == s.PresetId) && (i.Severity == ScenarioEditIssueSeverity.Error)))];
        bool[] changed = [.. owned.Select(s => Shown(owned, inputs, s.TimeOffsetSeconds) != Shown(owned, inputs, s.TimeOffsetSeconds - 1))];

        Assert.Equal([true, false, true, false, false, false, false, true, false, true, true, true], refused);
        Assert.Equal(refused.Select(r => !r), changed);
    }

    private static string Shown(IReadOnlyList<StripStep> owned, StripCheckInputs inputs, int time)
    {
        HalfStripView view = HalfStripViewAtTime.Fold(owned, [], inputs, Callsign, time);
        return $"{view.Exists} {view.Description} {string.Join('|', view.Lines)}";
    }

    [Fact]
    public void ExternalCreate_AppliesAtItsDerivedTime_NotBefore()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<StripStep> external = External(("WAIT 10 HSC OAK/Local 1/1 RWY 30", 0));

        Assert.False(HalfStripViewAtTime.Fold([], external, Inputs(), Callsign, 9).Exists);
        HalfStripView view = HalfStripViewAtTime.Fold([], external, Inputs(), Callsign, 10);
        Assert.Equal(("In OAK / Local 1, rack 1", "RWY 30"), (view.Description, string.Join('|', view.Lines)));
    }

    [Theory]
    [InlineData("WAIT 10 HSA AMENDED", 0, "In OAK / Local 1, rack 1 AMENDED")]
    [InlineData("HSM SWA1234 OAK/Local 1/2", 10, "In OAK / Local 1, rack 2 RWY 30")]
    [InlineData("WAIT 10 HSO", 0, "In OAK / Local 1, rack 1 \u00b7 offset RWY 30")]
    [InlineData("HSS SWA1234", 10, "In OAK / Local 1, rack 1 \u00b7 slid right RWY 30")]
    [InlineData("HSD SWA1234", 10, "Half-strip deleted ")]
    public void ExternalHalfStep_AppliesAtItsDerivedTime_NotBefore(string command, int time, string shownAt10)
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] owned = [Create(0, "Local 1", 1, "RWY 30")];
        IReadOnlyList<StripStep> external = External((command, time));

        Assert.Equal("In OAK / Local 1, rack 1 RWY 30", Seen(owned, external, 9));
        Assert.Equal(shownAt10, Seen(owned, external, 10));
    }

    [Fact]
    public void AtOrAfterAndForeignExternalSteps_ChangeNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] owned = [Create(0, "Local 1", 1, "RWY 30")];
        IReadOnlyList<StripStep> external = External(("AT SUNOL HSD", 0), ("HSD OTHER1", 0), ("HSO KEY", 0), ("FH 270; HSS", 0));

        Assert.Equal(4, external.Count);
        Assert.Equal("In OAK / Local 1, rack 1 RWY 30", Seen(owned, external, 1000));
    }

    private string Seen(IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external, int time)
    {
        HalfStripView view = HalfStripViewAtTime.Fold(owned, external, Inputs(), Callsign, time);
        return $"{view.Description} {string.Join('|', view.Lines)}";
    }

    // The external steps of the parked Oakland departure carrying the given presets.
    private static IReadOnlyList<StripStep> External(params (string Command, int Time)[] presets)
    {
        TestVnasData.EnsureInitialized();
        ScenarioAircraft aircraft = ScenarioDocument.Read(OnGroundAtOak()).Scenario.Aircraft[0];
        aircraft.PresetCommands =
        [
            .. presets.Select(
                (p, i) =>
                    new PresetCommand
                    {
                        Id = $"E{i}",
                        Command = p.Command,
                        TimeOffset = p.Time,
                    }
            ),
        ];
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = StripPresets.Read(aircraft, "OAK");
        Assert.Empty(owned);
        return external;
    }

    private static StripStep Create(int time, string bay, int rack, params string[] lines) =>
        new(StripStepKind.HalfCreate, time, FacilityId: "OAK", BayName: bay, Rack: rack, Lines: lines);

    private static StripStep Move(int time, string bay, int rack, int? slot = null) =>
        new(StripStepKind.HalfMove, time, FacilityId: "OAK", BayName: bay, Rack: rack, Slot: slot);

    private const string Callsign = "SWA1234";

    private StripCheckInputs Inputs() => new(_zoa, "OAK_TWR", "TWR", "OAK");

    private ArtccConfigRoot Zoa() => _zoa ?? throw new InvalidOperationException("No ZOA configuration.");

    // A departure parked at Oakland, filed to San Francisco.
    private static string OnGroundAtOak() =>
        """
            {
              "id": "half-strip-view",
              "name": "Half-strip view",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "01KHALFSTRIPVIEW0000000001",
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
                    "cruiseAltitude": 24000,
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

    [Fact]
    public void Fix_ExternalCreateWithNoRack_IsInRackOne_AndTheOwnedAmendAfterItApplies()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay friant = Zoa().GetAllAccessibleStripBays("FAT_F_APP").First(b => b.Bay.Name == "FRIANT");
        var inputs = new StripCheckInputs(_zoa, "FAT_F_APP", "APP", "FAT");
        IReadOnlyList<StripStep> external = External(($"WAIT 10 HSC {friant.Owner.Id}/FRIANT RWY30", 0));
        StripStep[] owned = [new(StripStepKind.HalfAmend, 20, Lines: ["AMENDED"])];

        HalfStripView created = HalfStripViewAtTime.Fold(owned, external, inputs, Callsign, 10);
        HalfStripView amended = HalfStripViewAtTime.Fold(owned, external, inputs, Callsign, 20);

        Assert.Equal(($"In {friant.Owner.Id} / FRIANT, rack 1", "RWY30"), (created.Description, string.Join('|', created.Lines)));
        Assert.Equal(["AMENDED"], amended.Lines);
    }
}
