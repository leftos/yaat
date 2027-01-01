using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Weather;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Every weather this client loads (live, a file, the vNAS API) reaches the server marked as holding true wind directions, with
/// its other fields kept, and the client still knows the room's echo of the marked text as its own load.
/// </summary>
public sealed class MainViewModelWeatherMarkTests : IDisposable
{
    private const string Metar = "METAR KSFO 161456Z 18018KT 10SM FEW010 18/11 A3000";

    private const string ProfileJson = """
        {"name":"Hand made","author":{"note":"kept"},"windLayers":[{"altitude":0,"direction":180,"speed":18,"color":"red"}]}
        """;

    private const string TimelineJson = """
        {"name":"Shift","author":"kept","periods":[
          {"startMinutes":0,"transitionMinutes":0,"windLayers":[{"altitude":0,"direction":180,"speed":10}]},
          {"startMinutes":10,"transitionMinutes":10,"windLayers":[{"altitude":0,"direction":220,"speed":20}]}
        ]}
        """;

    private const string OtherCasingJson = """
        {"name":"Hand made","WindDirectionsAreTrue":false,"windLayers":[{"altitude":0,"direction":180,"speed":18}]}
        """;

    private readonly string _filePath = Path.Combine(Path.GetTempPath(), $"yaat-weather-mark-{Guid.NewGuid():N}.json");
    private readonly List<string> _sent = [];

    public void Dispose() => File.Delete(_filePath);

    // The startup navigation-data load writes StatusText when it finishes, so no test may act before it has.
    private async Task<MainViewModel> ViewModelAsync(CommandResultDto answer)
    {
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            LoadWeatherSender = (json, _) =>
            {
                _sent.Add(json);
                return Task.FromResult(answer);
            },
        };
        await HangGuard.AwaitOrHangAsync(vm.NavDataInitialization, "the startup nav-data load");
        return vm;
    }

    private async Task<MainViewModel> LoadFileAsync(string json, CommandResultDto answer)
    {
        await File.WriteAllTextAsync(_filePath, json, TestContext.Current.CancellationToken);
        MainViewModel vm = await ViewModelAsync(answer);
        await vm.LoadWeatherCommand.ExecuteAsync(_filePath);
        return vm;
    }

    private static CommandResultDto Accepted => new(true, null);

    /// <summary>The sent text's root carries the mark once, true, and is otherwise <paramref name="source"/>.</summary>
    private static void AssertMarked(string source, string sent)
    {
        JsonObject expected = WithoutMark(source, out _);
        JsonObject actual = WithoutMark(sent, out List<JsonNode?> marks);
        Assert.True(Assert.Single(marks)!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(expected, actual), sent);
    }

    private static JsonObject WithoutMark(string json, out List<JsonNode?> marks)
    {
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        List<string> keys = [.. root.Select(p => p.Key).Where(k => k.Equals(WindFrameMark.PropertyName, StringComparison.OrdinalIgnoreCase))];
        marks = [.. keys.Select(k => root[k])];
        keys.ForEach(k => root.Remove(k));
        return root;
    }

    [AvaloniaTheory]
    [InlineData(ProfileJson)]
    [InlineData(TimelineJson)]
    [InlineData(OtherCasingJson)]
    public async Task FileLoad_SendsMarkedWeather(string json)
    {
        MainViewModel vm = await LoadFileAsync(json, Accepted);

        AssertMarked(json, Assert.Single(_sent));
        Assert.Equal(_sent[0], vm.ActiveWeatherJson);
    }

    [AvaloniaTheory]
    [InlineData(ProfileJson)]
    [InlineData(TimelineJson)]
    [InlineData(OtherCasingJson)]
    public async Task ApiLoad_SendsMarkedWeather(string json)
    {
        MainViewModel vm = await ViewModelAsync(Accepted);

        await vm.LoadWeatherFromJsonAsync(json, "From the API");

        AssertMarked(json, Assert.Single(_sent));
        Assert.Equal(_sent[0], vm.ActiveWeatherJson);
    }

    [AvaloniaFact]
    public async Task LiveLoad_SendsMarkedWeatherWithTheReportedDirections_AndKnowsItsEcho()
    {
        MainViewModel vm = await ViewModelAsync(Accepted);
        WeatherProfile profile = LiveWeatherService.BuildProfile(
            "ZOA",
            [new LiveWeatherService.MetarJson { RawOb = Metar }],
            [new StationWinds("SFO", [new WindAtLevel(6_000, 290, 25, IsLightVariable: false)])]
        );

        await vm.SendLiveWeatherAsync(profile, new WindGridOutcome(null, GfsGridFetcher.RequestFailed));

        WeatherProfile sent = WeatherTimelineParser.Parse(Assert.Single(_sent)).Profile!;
        Assert.Equal([180.0, 290.0], sent.WindLayers.Select(l => l.Direction));
        Assert.True(sent.WindDirectionsAreTrue);
        AssertKeepsItsLineOverTheEcho(vm, profile.Name);
    }

    /// <summary>
    /// A file whose embedded grid is refused has a line of its own to keep; the bytes never reach the server and the rest of the
    /// file does, marked.
    /// </summary>
    [AvaloniaFact]
    public async Task FileLoadWithAnEmbeddedGrid_SendsMarkedWeather_AndKnowsItsEcho()
    {
        string file = SavedWeatherGrid.Embed(ProfileJson, new byte[WindGridRegistry.MaxGridBytes + 1]);

        MainViewModel vm = await LoadFileAsync(file, Accepted);

        AssertMarked(ProfileJson, Assert.Single(_sent));
        AssertKeepsItsLineOverTheEcho(vm, "Hand made");
    }

    /// <summary>The server echoes the text it was sent; another text under the same name is other weather.</summary>
    private void AssertKeepsItsLineOverTheEcho(MainViewModel vm, string name)
    {
        string line = vm.WindsAloftLine!;
        Assert.Contains("GFS unavailable", line, StringComparison.Ordinal);

        vm.ApplyWeatherChanged(Echo(name, _sent[0]));
        Assert.Equal(line, vm.WindsAloftLine);

        vm.ApplyWeatherChanged(Echo(name, ProfileJson));
        Assert.NotEqual(line, vm.WindsAloftLine);
    }

    private static WeatherChangedDto Echo(string name, string sourceJson) =>
        new(name, [new WindLayerDto(0, 180, 18, null)], null, [Metar], sourceJson, null, null);

    /// <summary>Text that holds no weather object goes to the server as it stands, whose refusal is what the user reads.</summary>
    [AvaloniaTheory]
    [InlineData("not json")]
    [InlineData("[]")]
    public async Task TextThatIsNoObject_ShowsTheServersRefusal(string text)
    {
        var refusal = new CommandResultDto(false, "Invalid JSON: refused by the server");

        MainViewModel fromFile = await LoadFileAsync(text, refusal);
        MainViewModel fromApi = await ViewModelAsync(refusal);
        await fromApi.LoadWeatherFromJsonAsync(text, "From the API");

        Assert.Equal([text, text], _sent);
        Assert.Equal(refusal.Message, fromFile.StatusText);
        Assert.Equal(refusal.Message, fromApi.StatusText);
        Assert.Null(fromFile.ActiveWeatherJson);
    }
}
