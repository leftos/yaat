using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;

namespace Yaat.Client.Tests;

/// <summary>
/// What the two callsign resolvers hand back for a word that matches several aircraft: every one of them, in the room's order,
/// and the span of the word in the text, so that one of the callsigns can take its place.
/// </summary>
public class AmbiguousCallsignTests
{
    private static readonly CommandScheme Scheme = CommandScheme.Default();

    private static IReadOnlyCollection<AircraftModel> Aircraft(params string[] callsigns) =>
        [.. callsigns.Select(callsign => new AircraftModel { Callsign = callsign })];

    [Theory]
    [InlineData("1225 fh 270", 0)]
    [InlineData("  1225  fh 270", 2)]
    public void LeadingToken_GivesTheCandidatesAndItsSpan(string input, int start)
    {
        CallsignPrefixResolver.Result result = CallsignPrefixResolver.Resolve(input, Scheme, Aircraft("ASA1225", "UAL88", "SWA1225"));

        AmbiguousCallsign match = Assert.IsType<CallsignPrefixResolver.Ambiguous>(result).Match;
        Assert.Equal(["ASA1225", "SWA1225"], match.Candidates.Select(a => a.Callsign));
        Assert.Equal((start, start + 4), (match.Start, match.End));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(10)]
    public void LeadingToken_GivesEveryCandidate(int count)
    {
        string[] callsigns = [.. Enumerable.Range(0, count).Select(i => $"{(char)('A' + i)}AL1225")];

        CallsignPrefixResolver.Result result = CallsignPrefixResolver.Resolve("1225 fh 270", Scheme, Aircraft(callsigns));

        Assert.Equal(callsigns, Assert.IsType<CallsignPrefixResolver.Ambiguous>(result).Match.Candidates.Select(a => a.Callsign));
    }

    [Theory]
    [InlineData("FOLLOW 1225")]
    [InlineData("FH 270; RTIS 1225")]
    [InlineData("FH 270 , RTIS  1225 ; CM 050")]
    [InlineData("RTIS UAL8; FOLLOW 1225")]
    [InlineData("CVA 28R FOLLOW 1225")]
    [InlineData("FH 270;  BEHIND 1225 TAXI C")]
    public void ArgumentToken_GivesTheCandidatesAndItsSpanInTheWholeText(string input)
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite(input, Scheme, Aircraft("ASA1225", "UAL88", "SWA1225"));

        AmbiguousCallsign match = Assert.IsType<AmbiguousCallsign>(result.Ambiguity);
        int start = input.IndexOf("1225", StringComparison.Ordinal);
        Assert.Equal(["ASA1225", "SWA1225"], match.Candidates.Select(a => a.Callsign));
        Assert.Equal((start, start + 4), (match.Start, match.End));
    }
}
