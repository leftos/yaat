using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Scenario Editor's YAAT-only chip in the status bar: "ATCTrainer-compatible" for a scenario with no YAAT-only setting,
/// otherwise "YAAT-only: N settings" counting each part the exporter's scan finds, recomputed on every edit, undo and redo;
/// its list's link to an aircraft field selects that aircraft. Real navdata.
/// </summary>
public sealed class ScenarioYaatOnlyTests : IDisposable
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(5);

    private const string Airborne =
        "{\"id\": \"01KAAL1\", \"aircraftId\": \"AAL1\", \"aircraftType\": \"B738\", "
        + "\"startingConditions\": {\"type\": \"FixOrFrd\", \"fix\": \"OAK\", \"altitude\": 5000}, \"presetCommands\": []}";

    private const string TaxiTimed =
        "{\"id\": \"01KSECOND\", \"aircraftId\": \"UAL2\", \"aircraftType\": \"B738\", \"airportId\": \"OAK\", "
        + "\"startingConditions\": {\"type\": \"Parking\", \"parking\": \"GA7\"}, \"presetCommands\": [], \"yaatTaxiSeconds\": 300}";

    private const string ArwyTrigger = "\"initializationTriggers\": [{\"id\": \"01KT1\", \"command\": \"ARWY 30\", \"timeOffset\": 0}]";

    private const string VfrGenerator =
        "{\"id\": \"01KV1\", \"bearingFrom\": 0, \"bearingTo\": 90, \"initialDistance\": 10, \"maxDistance\": 20, "
        + "\"altitudeMin\": 2000, \"altitudeMax\": 4000, \"intervalTime\": 300}";

    private const string Overflight =
        "{\"id\": \"01KO1\", \"fromBearingFrom\": 0, \"fromBearingTo\": 90, \"toBearingFrom\": 180, \"toBearingTo\": 270, "
        + "\"initialDistance\": 10, \"maxDistance\": 20, \"altitudeMin\": 5000, \"altitudeMax\": 9000, \"intervalTime\": 300}";

    private readonly ScenarioEditorFixture _fx = new();

    public ScenarioYaatOnlyTests() => TestVnasData.EnsureInitialized();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Chip_CompatibleScenario_SaysCompatible()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Plain", $"{ArwyTrigger}, \"aircraft\": [{Airborne}]");

        ScenarioYaatOnlyViewModel chip = Assert.IsType<ScenarioYaatOnlyViewModel>(editor.YaatOnly);
        Assert.True(chip.IsCompatible);
        Assert.Equal("ATCTrainer-compatible", chip.ChipText);
        Assert.Empty(chip.Rows);
    }

    [Fact]
    public async Task Chip_CountsEveryPart()
    {
        ScenarioEditorViewModel one = await OpenAsync(
            "S1-OAK One",
            $"{ArwyTrigger}, \"aircraft\": [{Airborne}], \"vfrArrivalGenerators\": [{VfrGenerator}]"
        );

        Assert.False(one.YaatOnly!.IsCompatible);
        Assert.Equal("YAAT-only: 1 setting", one.YaatOnly.ChipText);
        ScenarioYaatOnlyRow vfr = Assert.Single(one.YaatOnly.Rows);
        Assert.Equal(("VFR arrival generator", "01KV1", "General"), (vfr.Setting, vfr.Detail, vfr.Place));

        ScenarioEditorViewModel three = await OpenAsync(
            "S1-OAK Three",
            $"{ArwyTrigger}, \"aircraft\": [{Airborne}, {TaxiTimed}], \"vfrArrivalGenerators\": [{VfrGenerator}], "
                + $"\"overflightGenerators\": [{Overflight}]",
            "L2"
        );

        Assert.Equal("YAAT-only: 3 settings", three.YaatOnly!.ChipText);
        Assert.Equal(
            [("VFR arrival generator", "01KV1", "General"), ("Overflight generator", "01KO1", "General"), ("Taxi time", "UAL2", "Aircraft")],
            three.YaatOnly.Rows.Select(r => (r.Setting, r.Detail, r.Place))
        );
        Assert.All(three.YaatOnly.Rows, r => Assert.True(r.HasLink));
    }

    [Fact]
    public async Task Chip_RecomputesOnEditAndUndo()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Edits", $"{ArwyTrigger}, \"aircraft\": [{Airborne}]");
        Assert.True(editor.YaatOnly!.IsCompatible);

        editor.General!.AddVfrArrivalGeneratorCommand.Execute(null);

        Assert.Equal("YAAT-only: 1 setting", editor.YaatOnly.ChipText);
        Assert.False(editor.YaatOnly.IsCompatible);

        editor.UndoCommand.Execute(null);

        Assert.True(editor.YaatOnly.IsCompatible);
        Assert.Equal("ATCTrainer-compatible", editor.YaatOnly.ChipText);
    }

    [Fact]
    public async Task Chip_LinkToAircraftField_SelectsTheAircraft()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Link", $"{ArwyTrigger}, \"aircraft\": [{Airborne}, {TaxiTimed}]");
        editor.Aircraft!.Selected = editor.Aircraft.Rows[0];
        YaatOnlyTarget? requested = null;
        editor.GoToYaatOnlyPartRequested += (_, target) => requested = target;
        ScenarioYaatOnlyRow taxi = Assert.Single(editor.YaatOnly!.Rows);

        editor.YaatOnly.GoToCommand.Execute(taxi);

        Assert.Equal("01KSECOND", editor.Aircraft.Selected?.Id);
        Assert.Equal(new YaatOnlyTarget(ScenarioEditFields.Aircraft, 1, "01KSECOND", WorkingCopyExporter.AircraftTaxiSecondsKey), requested);
    }

    [Fact]
    public async Task Chip_FollowsTheOpenCopy_AndGoesWhenTheEditorCloses()
    {
        _fx.AddCopy("L1", "S1-OAK Plain", $"{ArwyTrigger}, \"aircraft\": [{Airborne}]");
        _fx.AddCopy("L2", "S1-OAK Vfr", $"{ArwyTrigger}, \"aircraft\": [{Airborne}], \"vfrArrivalGenerators\": [{VfrGenerator}]");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        await SettleAsync(editor);
        Assert.Equal("ATCTrainer-compatible", editor.YaatOnly!.ChipText);

        await _fx.OpenThrough(browser, editor, "L2");
        await SettleAsync(editor);

        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Equal("YAAT-only: 1 setting", editor.YaatOnly!.ChipText);

        editor.Dispose();

        Assert.Null(editor.YaatOnly);
    }

    private async Task<ScenarioEditorViewModel> OpenAsync(string name, string extra, string id = "L1")
    {
        _fx.AddCopy(id, name, extra);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(id);
        await SettleAsync(editor);
        return editor;
    }

    // Runs posted actions until the latest run is done, and again while a later run replaced it or a post is still queued.
    private async Task SettleAsync(ScenarioEditorViewModel editor)
    {
        ScenarioValidationViewModel validation = editor.Validation!;
        Task run;
        do
        {
            run = validation.Recomputed;
            await _fx.Ui.Run(run.WaitAsync(HangGuard, TestContext.Current.CancellationToken));
        } while ((!ReferenceEquals(run, validation.Recomputed)) || (_fx.Ui.Count > 0));
    }
}
