using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Services.Speech;
using Yaat.Sim.Data;
using Yaat.Sim.Speech;
using Yaat.Sim.Speech.Context;

namespace Yaat.Client.Tests;

/// <summary>
/// The client turns a transcript's number words into digits before the rules read it. These drive that whole path, fast and
/// accurate, so "one zero zero zero" and "one thousand" still reach an altitude as different numbers.
/// </summary>
public sealed class SpeechPipelineSpokenAltitudeTests
{
    public SpeechPipelineSpokenAltitudeTests() => Yaat.Sim.Testing.TestVnasData.EnsureInitialized();

    public static TheoryData<string, string> Commands =>
        new()
        {
            { "climb and maintain one zero zero zero", "CM 10000" },
            { "climb and maintain one thousand", "CM 1000" },
            { "climb and maintain 1000", "CM 1000" },
            { "cross sunol at or above one zero zero zero", "CFIX SUNOL A10000" },
            { "squawk one zero zero zero climb and maintain one thousand", "SQ 1000, CM 1000" },
            { "cross sunol at one zero zero zero maintain one thousand", "CFIX SUNOL AT 10000, CM 1000" },
        };

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task Fast_Mode_Reads_The_Altitude_As_Spoken(string command, string expected)
    {
        foreach (string transcript in new[] { $"delta five twelve {command}", $"{command} delta five twelve", command })
        {
            TranscriptMapResult result = await SpeechRecognitionService.MapTranscriptAsync(
                transcript,
                Speech(["DAL512"]),
                new PhraseologyCommandMapper(),
                null,
                null,
                CancellationToken.None
            );

            Assert.Equal(expected, result.Canonical);
        }
    }

    [Theory]
    [InlineData("united one zero zero zero climb and maintain one thousand", "CM 1000")]
    [InlineData("climb and maintain one thousand united one zero zero zero", "CM 1000")]
    [InlineData("united ten hundred climb and maintain one zero zero zero", "CM 10000")]
    public async Task A_Callsign_Of_The_Same_Digits_Is_Not_The_Altitude(string transcript, string expected)
    {
        TranscriptMapResult result = await SpeechRecognitionService.MapTranscriptAsync(
            transcript,
            Speech(["UAL1000"]),
            new PhraseologyCommandMapper(),
            null,
            null,
            CancellationToken.None
        );

        Assert.Equal("UAL1000", result.Callsign);
        Assert.Equal(expected, result.Canonical);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task Accurate_Mode_Reads_The_Altitude_As_Spoken(string command, string expected)
    {
        TransmissionContext room = RoomContextFactory.Build(
            new RoomContextCache(),
            new RoomContextRequest("KOAK", false, null, [new RoomAircraftInput("DAL512", "B737", [], null)], []),
            NavigationDatabase.Instance,
            DecoderSettings.Default
        );
        var hypotheses = new SttHypotheses([new SttHypothesis($"delta five twelve {command}", [], [], null)], null, false);

        HypothesesMapResult mapped = await SpeechRecognitionService.MapHypothesesWithTraceAsync(
            hypotheses,
            new AccurateDecodeInput(room, DecoderSettings.Default),
            Speech(["DAL512"]),
            new SpeechMappers(new PhraseologyCommandMapper(), null, null),
            CancellationToken.None
        );

        Assert.Equal("DAL512", mapped.Result.Callsign);
        Assert.Equal(expected, mapped.Result.Canonical);
    }

    private static SpeechContext Speech(string[] activeCallsigns) => new(activeCallsigns, ["SUNOL"], string.Empty);
}
