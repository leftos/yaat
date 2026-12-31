using Xunit;
using Yaat.Client.Services;
using Yaat.Sim.Speech;

namespace Yaat.Client.Tests;

/// <summary>
/// End-to-end integration tests for the speech mapping pipeline. Start with a literal transcript
/// (i.e. whatever Whisper produced in a real debug log) and run it through the full
/// <see cref="SpeechRecognitionService.MapTranscriptAsync"/> path: callsign extraction →
/// <see cref="PhraseologyCommandMapper"/> rule engine. Asserts the final (callsign, canonical) result
/// so a regression in the rules shows up as a clear failure tied to the exact transcript that
/// triggered the issue. The audio-to-text step is deliberately excluded: we want to verify "given
/// transcript X, the pipeline produces Y" without flaking on acoustic model variability.
/// </summary>
public sealed class SpeechPipelineTranscriptIntegrationTests
{
    private readonly PhraseologyCommandMapper _ruleMapper = new();

    /// <summary>
    /// Happy-path regression: clean Whisper output of a correctly-spoken phonetic callsign plus
    /// a textbook "turn left heading" command. Exercises the new digits + trailing-NATO-letter
    /// branch in <see cref="CallsignParser"/> and the unmodified rule mapper.
    /// </summary>
    [Fact]
    public async Task Transcript_CleanHeadingCommand_RuleEngineProducesTurnLeft()
    {
        SpeechContext ctx = BuildContext(["N346G"], EmptyRunways, EmptyDestinations);
        TranscriptMapResult result = await SpeechRecognitionService.MapTranscriptAsync(
            "november three four six golf turn left heading three one zero",
            ctx,
            _ruleMapper,
            CancellationToken.None
        );

        Assert.Equal("N346G", result.Callsign);
        Assert.Equal("TL 310", result.Canonical);
    }

    /// <summary>
    /// A transcript no rule takes ("turn left hitting bravo"): the pipeline must (a) extract the callsign via the rule
    /// parser and (b) surface the stripped command text so the user can correct it by hand without losing context.
    /// </summary>
    [Fact]
    public async Task Transcript_NoRuleTakes_SurfacesPartialFallback()
    {
        SpeechContext ctx = BuildContext(["N346G"], EmptyRunways, EmptyDestinations);
        TranscriptMapResult result = await SpeechRecognitionService.MapTranscriptAsync(
            "november three four six golf turn left hitting bravo",
            ctx,
            _ruleMapper,
            CancellationToken.None
        );

        Assert.Equal("N346G", result.Callsign);
        Assert.NotNull(result.Canonical);
        Assert.Contains("hitting", result.Canonical!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bravo", result.Canonical!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The raw-text fallback (the rules missed, a callsign was found) is flagged so a scorer
    /// can tell surfaced text from an executed command; a rule-mapped transcript is not flagged.
    /// </summary>
    [Fact]
    public async Task Only_The_Raw_Text_Fallback_Is_Flagged_As_One()
    {
        SpeechContext ctx = BuildContext(["N346G"], EmptyRunways, EmptyDestinations);
        TranscriptMapResult fallback = await SpeechRecognitionService.MapTranscriptAsync(
            "november three four six golf turn left hitting bravo",
            ctx,
            _ruleMapper,
            CancellationToken.None
        );
        TranscriptMapResult mapped = await SpeechRecognitionService.MapTranscriptAsync(
            "november three four six golf turn left heading three one zero",
            ctx,
            _ruleMapper,
            CancellationToken.None
        );

        Assert.True(fallback.IsRawTextFallback);
        Assert.Equal(fallback.CommandText.Trim(), fallback.Canonical);
        Assert.Equal("N346G", fallback.Callsign);
        Assert.Equal("TL 310", mapped.Canonical);
        Assert.False(mapped.IsRawTextFallback);
    }

    /// <summary>"Hitting" misheard for "heading" before a number is a rule match, not a fallback of either kind.</summary>
    [Fact]
    public async Task Transcript_WhisperHittingForHeading_RuleEngineProducesTurnLeft()
    {
        SpeechContext ctx = BuildContext(["N346G"], EmptyRunways, EmptyDestinations);
        TranscriptMapResult result = await SpeechRecognitionService.MapTranscriptAsync(
            "november three four six golf turn left hitting tree one zero",
            ctx,
            _ruleMapper,
            CancellationToken.None
        );

        Assert.Equal("N346G", result.Callsign);
        Assert.Equal("TL 310", result.Canonical);
        Assert.False(result.IsRawTextFallback);
    }

    /// <summary>
    /// Regression for the hybrid form: Whisper's <c>initial_prompt</c> seeded the ICAO form, so
    /// it emitted "november N9225L" rather than the fully phonetic version. Rule-layer callsign
    /// extraction handles this directly.
    /// </summary>
    [Fact]
    public async Task Transcript_HybridWhisperForm_RuleLayerRecoversCallsign()
    {
        SpeechContext ctx = BuildContext(["N9225L"], EmptyRunways, EmptyDestinations);
        TranscriptMapResult result = await SpeechRecognitionService.MapTranscriptAsync(
            "november N9225L climb and maintain 2000",
            ctx,
            _ruleMapper,
            CancellationToken.None
        );

        Assert.Equal("N9225L", result.Callsign);
        Assert.Equal("CM 2000", result.Canonical);
    }

    /// <summary>
    /// Regression for the user's reported "ERD 288" log: Whisper transcribed "right downwind for
    /// runway 28R" as "...for runway 288" because "right" rhymes with "eight". With the
    /// PhraseologyMapper.TryRecoverRunway fuzzy snap (3-digit runway with trailing 8 → ...R),
    /// the rule engine recovers this case deterministically. "November 9 or 225 lima" is beyond the
    /// callsign parser, so the command comes without a callsign.
    /// </summary>
    [Fact]
    public async Task Transcript_WhisperMisheardRunway_RuleEngineFuzzyRecoversErd28R()
    {
        string[] koakRunways = ["28R", "10L", "28L", "10R", "30", "12", "33", "15"];
        SpeechContext ctx = BuildContext(
            activeCallsigns: ["N9225L"],
            availableRunways: new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) { ["KOAK"] = koakRunways },
            aircraftDestinations: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["N9225L"] = "KOAK" }
        );

        const string rawTranscript = "okay we'll enter right downwind for runway 288 november 9 or 225 lima";

        TranscriptMapResult result = await SpeechRecognitionService.MapTranscriptAsync(rawTranscript, ctx, _ruleMapper, CancellationToken.None);

        Assert.Equal("ERD 28R", result.Canonical);
        Assert.Null(result.Callsign);
    }

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> EmptyRunways = new Dictionary<string, IReadOnlyList<string>>(
        StringComparer.OrdinalIgnoreCase
    );

    private static readonly IReadOnlyDictionary<string, string> EmptyDestinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private static SpeechContext BuildContext(
        string[] activeCallsigns,
        IReadOnlyDictionary<string, IReadOnlyList<string>> availableRunways,
        IReadOnlyDictionary<string, string> aircraftDestinations
    )
    {
        // Empty programmed fixes + empty initial prompt — callers above don't exercise fix-based
        // rules. The Whisper initial_prompt field is unused by MapTranscriptAsync (it's only
        // consumed by the transcribe stage), so any value works; empty keeps the test minimal.
        return new SpeechContext(activeCallsigns, [], string.Empty)
        {
            AvailableRunways = availableRunways,
            AircraftDestinations = aircraftDestinations,
        };
    }
}
