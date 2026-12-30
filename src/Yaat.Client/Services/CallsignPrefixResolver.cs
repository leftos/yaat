using Yaat.Client.Models;
using Yaat.Sim;
using Yaat.Sim.Commands;

namespace Yaat.Client.Services;

/// <summary>
/// Resolves the leading token of a command-input string as a full or partial
/// callsign. Used by <c>MainViewModel.SendCommandAsync</c> to peel off the
/// callsign prefix before the remainder is parsed as a command.
///
/// Returns a discriminated <see cref="Result"/> so the caller can distinguish
/// "ambiguous callsign prefix" from "input does not look like a callsign
/// prefix at all" — the previous nullable-tuple shape collapsed both cases
/// into <c>null</c>, which let the command parser's "is not a recognized
/// command" message overwrite the ambiguity warning.
/// </summary>
internal static class CallsignPrefixResolver
{
    internal abstract record Result;

    /// <summary>Unique aircraft match; caller continues with <see cref="Remainder"/> as the command text.</summary>
    internal sealed record Resolved(AircraftModel Aircraft, string Remainder) : Result;

    /// <summary>
    /// First token is callsign-shaped and matches multiple aircraft as a substring.
    /// <see cref="Match"/> has the aircraft and the token's span in the input; <see cref="Message"/> is what the user is told.
    /// </summary>
    internal sealed record Ambiguous(AmbiguousCallsign Match) : Result
    {
        internal string Message => Match.Message;
    }

    /// <summary>Input does not look like a callsign-prefixed command; caller should fall through to its normal parsing path.</summary>
    internal sealed record NotAPrefix : Result;

    private static readonly NotAPrefix NotAPrefixSingleton = new();

    /// <summary>
    /// Inspects <paramref name="input"/> as <c>&lt;callsign-prefix&gt; &lt;command&gt;</c>.
    /// A leading token that is a known command verb is never treated as a partial callsign
    /// (only an exact callsign match overrides it), so a bare command whose verb merely
    /// appears inside live callsigns falls through to the caller instead of reporting a
    /// spurious addressee ambiguity. Otherwise ambiguity is reported regardless of whether
    /// the remainder parses as a command — telling the user that the addressee is ambiguous
    /// is more useful than complaining about the command they tried to send to it.
    /// </summary>
    internal static Result Resolve(string input, CommandScheme scheme, IReadOnlyCollection<AircraftModel> aircraft)
    {
        string[] parts = input.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return NotAPrefixSingleton;
        }

        string token = parts[0].ToUpperInvariant();
        string remainder = parts[1].Trim();

        if (!Callsign.IsValid(token))
        {
            return NotAPrefixSingleton;
        }

        (AircraftModel? match, CallsignMatcher.Outcome outcome, IReadOnlyList<AircraftModel>? candidates) = CallsignMatcher.Match(token, aircraft);

        // A known command verb (e.g. "CM" = climb/maintain) must never be hijacked by a
        // *partial* (substring) callsign match. Only an exact callsign match may claim the
        // token as an addressee; otherwise treat the whole input as a command for the
        // already-selected aircraft. Mirrors the single-token guard in SendCommandAsync and
        // FindLeadingCallsignEnd's known-verb refusal.
        if (outcome != CallsignMatcher.Outcome.Exact && scheme.IsKnownVerb(token))
        {
            return NotAPrefixSingleton;
        }

        if (outcome == CallsignMatcher.Outcome.Ambiguous)
        {
            int start = input.IndexOf(parts[0], StringComparison.Ordinal);
            return new Ambiguous(new AmbiguousCallsign(token, start, start + token.Length, candidates));
        }

        if (match is null)
        {
            return NotAPrefixSingleton;
        }

        // Unique match: only claim the prefix if the remainder parses as a real command.
        // Otherwise inputs like `RTIS N17` where `N17` happens to be a callsign-shaped
        // arg would be hijacked — the argument-position resolver handles those.
        if (CommandSchemeParser.ParseCompound(remainder, scheme, out _, FixResolutionContext.ForKeptText(null)) is null)
        {
            return NotAPrefixSingleton;
        }

        return new Resolved(match, remainder);
    }
}
