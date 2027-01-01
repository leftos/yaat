using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Sim.Speech;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// After an accurate say-again press the command box holds the raw transcript, which must not go to the solo natural-command
/// path on Enter — that path maps it to an aircraft again. Any edit hands the text back to the normal path.
/// </summary>
public class MainViewModelSayAgainEnterTests
{
    // A transcript the solo natural path maps to "UAL12 TL 270".
    private const string Staged = "united twelve turn left heading two seven zero";

    private const string SayAgain = "Say again: callsign unclear";

    [AvaloniaFact]
    public async Task Enter_OnTheStagedTranscript_SendsNothingAndKeepsTheSayAgainStatus()
    {
        MainViewModel vm = await ConnectedVmAsync();

        DeliverSayAgain(vm, Staged);

        CommandBoxOutcome outcome = await vm.SubmitCommandTextAsync(Staged);

        Assert.Null(outcome.Submission);
        Assert.Null(outcome.Refused);
        Assert.Equal(SayAgain, outcome.StatusText);
    }

    [AvaloniaFact]
    public async Task Enter_OnAnEditedStagedTranscript_TakesTheNormalPath()
    {
        MainViewModel vm = await ConnectedVmAsync();

        DeliverSayAgain(vm, Staged);

        CommandBoxOutcome outcome = await vm.SubmitCommandTextAsync("xnited twelve turn left heading two seven zero");

        Assert.NotEqual(SayAgain, outcome.StatusText);
    }

    [AvaloniaFact]
    public async Task Speech_AircraftCallingSayAgain_SelectedAircraft_SendsUnaddressedAgainU()
    {
        MainViewModel vm = await ConnectedVmAsync();
        vm.SelectedAircraft = Assert.Single(vm.Aircraft, a => a.Callsign == "UAL12");

        const string Transcript = "aircraft calling say again";
        TranscriptMapResult mapped = await SpeechRecognitionService.MapTranscriptAsync(
            Transcript,
            new SpeechContext([], []),
            new PhraseologyCommandMapper(),
            TestContext.Current.CancellationToken
        );
        Assert.Equal("AGAINU", mapped.Canonical);

        vm.HandleSpeechServiceCommandReady(new SpeechResult(Transcript, mapped.Canonical, mapped.Callsign, null));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("AGAINU", vm.CommandText);

        CommandBoxOutcome outcome = await vm.SubmitCommandTextAsync(vm.CommandText);

        // This view model has no server: the global path names its verb and the
        // addressed path does not, so the message proves the send was unaddressed.
        Assert.Contains("AGAINU", outcome.StatusText, StringComparison.Ordinal);
    }

    /// <summary>
    /// A plain-language line the rules do not take is answered with an error and nothing is sent, with speech on as with it
    /// off: the command box keeps the text to correct.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enter_OnATypedLineTheRulesMiss_SendsNothingAndKeepsTheText(bool speechEnabled)
    {
        const string Typed = "united twelve turn left hitting bravo";
        File.WriteAllText(
            UserPreferences.FilePath,
            new JsonObject { ["speechEnabled"] = speechEnabled, ["llmModelPath"] = "Z:/no-such-folder/no-such-model.gguf" }.ToJsonString()
        );
        MainViewModel vm = await ConnectedVmAsync();
        // Without a submitter a send throws for want of a server and leaves the same state as no send.
        var sent = new List<string>();
        vm.CommandSubmitter = (callsign, canonical) =>
        {
            sent.Add($"{callsign} {canonical}");
            return Task.FromResult(new CommandResultDto(true, null));
        };
        vm.CommandText = Typed;

        CommandBoxOutcome outcome = await vm.SubmitCommandTextAsync(Typed);

        Assert.Empty(sent);
        Assert.Null(outcome.Submission);
        // The parse error names the word it could not read.
        Assert.Contains("\"united\"", outcome.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Typed, vm.CommandText);
    }

    private static void DeliverSayAgain(MainViewModel vm, string transcript)
    {
        vm.HandleSpeechServiceCommandReady(new SpeechResult(transcript, null, null, SayAgain));
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<MainViewModel> ConnectedVmAsync()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        await HangGuard.AwaitOrHangAsync(vm.NavDataInitialization, "the startup nav-data load");
        await vm.CrcAliasLoad;
        vm.IsConnected = true;
        vm.ActiveRoomId = "room-1";
        vm.OnAircraftUpdated(IfrAircraft("UAL12"));
        vm.SessionSoloTrainingMode = true;
        Dispatcher.UIThread.RunJobs();
        return vm;
    }

    private static AircraftDto IfrAircraft(string callsign) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Latitude = 37.72,
            Longitude = -122.22,
            Heading = 280,
            Altitude = 3000,
            GroundSpeed = 180,
            BeaconCode = 4521,
            TransponderMode = "ModeC",
            IsIdenting = false,
            VerticalSpeed = 0,
            AssignedHeading = null,
            AssignedAltitude = null,
            AssignedSpeed = null,
            Departure = "SAN",
            Destination = "OAK",
            Route = "",
            FlightRules = "IFR",
            Status = "Active",
        };
}
