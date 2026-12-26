using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Microsoft.AspNetCore.SignalR;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The layout overrides a Load Scenario window pick carries: each file is read again and uploaded after the last confirm
/// (the switch question, the setup dialog), before the load is sent naming the ids the uploads returned. Recent Scenarios,
/// --scenario and Test in Room send none even with a window pick parked behind the switch question, and cancelling that
/// question or the setup dialog drops the pick. A file over the size cap is never uploaded, and a refused upload reaches
/// the terminal with the file named; neither load is sent. The files are edited copies of the committed OAK layout.
/// </summary>
public sealed class MainViewModelLayoutOverrideLoadTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("yaat-layout-override-");

    public void Dispose() => _dir.Delete(recursive: true);

    [AvaloniaFact]
    public async Task WindowPick_UploadsEachFileBeforeTheLoad_AndTheLoadNamesTheIds()
    {
        MainViewModel room = MentorInRoom();
        List<string> calls = Record(room);
        string oak = WriteEditedOak("oak-edited.geojson", "ZZ99");

        await room.LoadScenarioFromJsonAsync(Scenario("O1", "Oscar"), "Oscar", "O1", [new LayoutOverrideFile("OAK", oak)]);

        Assert.Equal(["upload OAK oak-edited.geojson ZZ99", "send id-1"], calls);
    }

    [AvaloniaFact]
    public async Task WindowPick_SurvivesTheSwitchQuestion_AndUploadsOnlyAfterTheYes()
    {
        MainViewModel room = MentorInRoom();
        room.ActiveScenarioId = "scenario-1";
        List<string> calls = Record(room);
        string oak = WriteEditedOak("oak-edited.geojson", "ZZ99");

        await room.LoadScenarioFromJsonAsync(Scenario("O1", "Oscar"), "Oscar", "O1", [new LayoutOverrideFile("OAK", oak)]);
        Assert.True(room.ShowScenarioSwitchConfirmation);
        Assert.Empty(calls);
        await room.ConfirmScenarioSwitchCommand.ExecuteAsync(null);

        Assert.Equal(["upload OAK oak-edited.geojson ZZ99", "send id-1"], calls);
    }

    [AvaloniaFact]
    public async Task WindowPick_SurvivesTheSetupDialog_AndUploadsOnlyAfterItsLoad()
    {
        // MainViewModel's own UserPreferences reads the per-test file this instance wrote ([PreferencesFilePerTest]).
        new UserPreferences().SetSoloTrainingMode(true);
        MainViewModel room = MentorInRoom();
        List<string> calls = Record(room);
        string oak = WriteEditedOak("oak-edited.geojson", "ZZ99");

        await room.LoadScenarioFromJsonAsync(PacedScenario, "Paced", "P1", [new LayoutOverrideFile("OAK", oak)]);
        Assert.True(room.ShowScenarioSetup);
        Assert.Empty(calls);
        await room.ConfirmScenarioSetupCommand.ExecuteAsync(null);

        Assert.Equal(["upload OAK oak-edited.geojson ZZ99", "send id-1"], calls);
    }

    [AvaloniaFact]
    public async Task EachLoad_ReadsTheFileAgain()
    {
        MainViewModel room = MentorInRoom();
        List<string> calls = Record(room);
        string oak = WriteEditedOak("oak-edited.geojson", "ZZ98");
        LayoutOverrideFile[] picked = [new LayoutOverrideFile("OAK", oak)];

        await room.LoadScenarioFromJsonAsync(Scenario("O1", "Oscar"), "Oscar", "O1", picked);
        WriteEditedOak("oak-edited.geojson", "ZZ99");
        await room.LoadScenarioFromJsonAsync(Scenario("O1", "Oscar"), "Oscar", "O1", picked);

        Assert.Equal(["upload OAK oak-edited.geojson ZZ98", "send id-1", "upload OAK oak-edited.geojson ZZ99", "send id-2"], calls);
    }

    [AvaloniaFact]
    public async Task RecentScenario_AfterAWindowPickParkedAtTheSwitchQuestion_SendsNone()
    {
        MainViewModel room = await WithAWindowPickParkedAsync();
        List<string> calls = Record(room);
        string scenarioFile = Path.Combine(_dir.FullName, "oscar.json");
        File.WriteAllText(scenarioFile, Scenario("O1", "Oscar"));

        await room.LoadScenarioFileAsync(scenarioFile, []);
        await room.ConfirmScenarioSwitchCommand.ExecuteAsync(null);

        Assert.Equal(["send none"], calls);
    }

    [AvaloniaFact]
    public async Task ScenarioArgument_AfterAWindowPickParkedAtTheSwitchQuestion_SendsNone()
    {
        MainViewModel room = await WithAWindowPickParkedAsync();
        List<string> calls = Record(room);

        await room.AutoLoadScenarioFromJsonAsync(Scenario("O1", "Oscar"), "O1", "O1");

        Assert.Equal(["send none"], calls);
    }

    [AvaloniaFact]
    public async Task TestInRoom_AfterAWindowPickParkedAtTheSwitchQuestion_SendsNone()
    {
        MainViewModel room = await WithAWindowPickParkedAsync();
        List<string> calls = Record(room);

        await room.LoadTestScenarioAsync(Scenario("T1", "Tango"), "Tango", "A1", null);

        Assert.Equal(["send none"], calls);
    }

    [AvaloniaFact]
    public async Task CancelledSwitchQuestion_DropsThePick()
    {
        MainViewModel room = await WithAWindowPickParkedAsync();
        List<string> calls = Record(room);
        room.CancelScenarioSwitchCommand.Execute(null);
        room.ActiveScenarioId = null;
        room.ScenarioFilePath = Path.Combine(_dir.FullName, "oscar.json");
        File.WriteAllText(room.ScenarioFilePath, Scenario("O1", "Oscar"));

        await room.LoadScenarioCommand.ExecuteAsync(null);

        Assert.Equal(["send none"], calls);
    }

    [AvaloniaFact]
    public async Task CancelledSetupDialog_DropsThePick()
    {
        new UserPreferences().SetSoloTrainingMode(true);
        MainViewModel room = MentorInRoom();
        List<string> calls = Record(room);
        await room.LoadScenarioFromJsonAsync(
            PacedScenario,
            "Paced",
            "P1",
            [new LayoutOverrideFile("OAK", WriteEditedOak("oak-edited.geojson", "ZZ99"))]
        );
        Assert.True(room.ShowScenarioSetup);
        room.CancelScenarioSetupCommand.Execute(null);
        room.Preferences.SetSoloTrainingMode(false);
        room.ScenarioFilePath = Path.Combine(_dir.FullName, "oscar.json");
        File.WriteAllText(room.ScenarioFilePath, Scenario("O1", "Oscar"));

        await room.LoadScenarioCommand.ExecuteAsync(null);

        Assert.Equal(["send none"], calls);
    }

    [AvaloniaFact]
    public async Task FileOverTheSizeCap_IsNeverUploaded_AndNothingIsSent()
    {
        MainViewModel room = MentorInRoom();
        await room.CrcAliasLoad;
        List<string> calls = Record(room);
        string big = Path.Combine(_dir.FullName, "oak-huge.geojson");
        File.WriteAllText(big, "{\"pad\":\"" + new string('a', 900_001) + "\"}");

        await room.LoadScenarioFromJsonAsync(Scenario("O1", "Oscar"), "Oscar", "O1", [new LayoutOverrideFile("OAK", big)]);

        Assert.Empty(calls);
        Assert.Contains(
            room.TerminalEntries,
            e =>
                (e.Kind == TerminalEntryKind.Warning)
                && e.Message.Contains("oak-huge.geojson", StringComparison.Ordinal)
                && e.Message.Contains("900,000", StringComparison.Ordinal)
        );
    }

    [AvaloniaFact]
    public async Task RefusedUpload_ReachesTheTerminalWithTheFileNamed_AndNothingIsSent()
    {
        MainViewModel room = MentorInRoom();
        await room.CrcAliasLoad;
        List<string> calls = Record(room);
        room.UploadLayoutOverride = (_, _) =>
            throw new HubException(
                "An unexpected error occurred invoking 'UploadLayoutOverride' on the server. HubException: The layout file for OAK has no runway."
            );
        string oak = WriteEditedOak("oak-edited.geojson", "ZZ99");

        await room.LoadScenarioFromJsonAsync(Scenario("O1", "Oscar"), "Oscar", "O1", [new LayoutOverrideFile("OAK", oak)]);

        Assert.Empty(calls);
        TerminalEntry warning = Assert.Single(room.TerminalEntries, e => e.Kind == TerminalEntryKind.Warning);
        Assert.Contains("oak-edited.geojson", warning.Message, StringComparison.Ordinal);
        Assert.EndsWith(": The layout file for OAK has no runway.", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("HubException", warning.Message, StringComparison.Ordinal);
    }

    // A room running a scenario, with a window pick of one override parked behind the switch question.
    private async Task<MainViewModel> WithAWindowPickParkedAsync()
    {
        MainViewModel room = MentorInRoom();
        room.ActiveScenarioId = "scenario-1";
        string oak = WriteEditedOak("oak-edited.geojson", "ZZ99");
        await room.LoadScenarioFromJsonAsync(Scenario("O1", "Oscar"), "Oscar", "O1", [new LayoutOverrideFile("OAK", oak)]);
        Assert.True(room.ShowScenarioSwitchConfirmation);
        return room;
    }

    // Records each upload (airport, file name and the edit's stand name) and each send (the ids it names), in order; uploads
    // are answered id-1, id-2, ... and every load is answered as failed, so the room never runs a scenario.
    private static List<string> Record(MainViewModel room)
    {
        var calls = new List<string>();
        int uploads = 0;
        room.UploadLayoutOverride = (_, upload) =>
        {
            string stand = JsonNode.Parse(upload.GeoJson)!["yaatTestStand"]!.GetValue<string>();
            calls.Add($"upload {upload.AirportId} {upload.FileName} {stand}");
            uploads++;
            return Task.FromResult(new LayoutOverrideUploadResultDto($"id-{uploads}", []));
        };
        room.SendLoadScenario = (_, payload, _) =>
        {
            calls.Add(payload.LayoutOverrideIds.Count == 0 ? "send none" : $"send {string.Join(",", payload.LayoutOverrideIds)}");
            return Task.FromResult(Failed);
        };
        return calls;
    }

    // The committed OAK layout with the named edit: a marker naming a stand, so each upload shows which copy it read.
    private string WriteEditedOak(string fileName, string stand)
    {
        JsonNode map = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson")))!;
        map["yaatTestStand"] = stand;
        string path = Path.Combine(_dir.FullName, fileName);
        File.WriteAllText(path, map.ToJsonString());
        return path;
    }

    private static MainViewModel MentorInRoom() =>
        new(new FakeFilePickerService())
        {
            IsConnected = true,
            ActiveRoomId = "room-1",
            IsNonMentor = false,
        };

    private static string Scenario(string id, string name) => $$"""{"id":"{{id}}","name":"{{name}}","artccId":"ZOA"}""";

    private const string PacedScenario = """
        {
          "aircraftGenerators": [
            { "id": "G1", "runway": "30", "intervalTime": 300 }
          ],
          "aircraft": [
            { "callsign": "A1", "startingConditions": { "type": "Parking", "parking": "A1" } }
          ]
        }
        """;

    private static readonly LoadScenarioResultDto Failed = new(false, "Failed", "T1", 0, 0, true, 1, null, [], [], [], null, [], null);
}
