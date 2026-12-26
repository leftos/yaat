using Yaat.Sim.Speech;

namespace Yaat.Sim.Pilot;

/// <summary>
/// The seeded, replay-safe decisions that pick a readback's shortened spoken forms: the abbreviated N-number callsign and
/// the grouped contact frequency. Each draw is <see cref="VariantPick.Index"/> over the callsign, the scenario seed and the
/// whole second, against a percentage set by the pilot's trait or the band it speaks at.
/// </summary>
public static class SpokenFormDraws
{
    /// <summary>Percent of readbacks in which a terse pilot abbreviates its N-number.</summary>
    public const int TerseShortCallsignPercent = 80;

    /// <summary>Percent of readbacks in which a normal pilot abbreviates its N-number.</summary>
    public const int NormalShortCallsignPercent = 50;

    /// <summary>Percent of readbacks in which a chatty pilot abbreviates its N-number.</summary>
    public const int ChattyShortCallsignPercent = 15;

    /// <summary>Percent of contact readbacks that group the frequency when the pilot speaks at the busy band.</summary>
    public const int BusyGroupedFrequencyPercent = 75;

    /// <summary>Percent of contact readbacks that group the frequency when the pilot speaks at the normal band.</summary>
    public const int NormalGroupedFrequencyPercent = 15;

    /// <summary>Percent of contact readbacks that group the frequency when the pilot speaks at the quiet band.</summary>
    public const int QuietGroupedFrequencyPercent = 0;

    /// <summary>Percent of held second initial-contact check-ins whose pilot butts in after a first one the controller has not answered.</summary>
    public const int CheckInButtInPercent = 10;

    private const string CallsignFormBody = "callsign-form";
    private const string ContactFrequencyBody = "contact-frequency";
    private const string CheckInButtInBody = "check-in-butt-in";
    private const string CollisionBody = "collision";
    private const string RecallBody = "recall";
    private const string RecallReleaseBody = "recall-release";
    private const string StandByHoldBody = "stand-by-hold";

    /// <summary>The chance that one pair of waiting pilots keys together when the frequency goes quiet.</summary>
    public const double CollisionChancePerPair = 0.05;

    /// <summary>The ceiling on the collision chance, however many pilots are waiting.</summary>
    public const double CollisionChanceCap = 0.25;

    /// <summary>The shortest wait, after a garbled call's airtime, before its pilot calls again.</summary>
    public const double RecallMinSeconds = 3.0;

    /// <summary>The longest wait, after a garbled call's airtime, before its pilot calls again.</summary>
    public const double RecallMaxSeconds = 8.0;

    /// <summary>The shortest wait, after the controller's say again to a blocked pilot, before its pilot calls again.</summary>
    public const double RecallReleaseMinSeconds = 1.0;

    /// <summary>The longest wait, after the controller's say again to a blocked pilot, before its pilot calls again.</summary>
    public const double RecallReleaseMaxSeconds = 4.0;

    /// <summary>The shortest wait, after the controller's unaddressed stand by, before a held pilot calls again.</summary>
    public const double StandByHoldMinSeconds = 20.0;

    /// <summary>The longest wait, after the controller's unaddressed stand by, before a held pilot calls again.</summary>
    public const double StandByHoldMaxSeconds = 30.0;

    /// <summary>The draw resolution: one part in this many of the collision chance.</summary>
    private const int CollisionDrawScale = 1_000_000;

    /// <summary>Tenths of a second between <see cref="RecallMinSeconds"/> and <see cref="RecallMaxSeconds"/>, both ends included.</summary>
    private const int RecallTenthsSpan = 51;

    /// <summary>Tenths of a second from <see cref="RecallReleaseMinSeconds"/> to <see cref="RecallReleaseMaxSeconds"/>, both included.</summary>
    private const int RecallReleaseTenthsSpan = 31;

    /// <summary>Tenths of a second from <see cref="StandByHoldMinSeconds"/> to <see cref="StandByHoldMaxSeconds"/>, both included.</summary>
    private const int StandByHoldTenthsSpan = 101;

    /// <summary>
    /// Whether a pilot may abbreviate its callsign in a readback (AIM 4-2-4.a.1-a.3, 7110.65 2-4-9): the callsign is an FAA
    /// N-number (<see cref="CallsignParser.ShortenedNNumberSpoken"/>), the controller has acknowledged the pilot's contact,
    /// the pilot is still on the student's frequency, and no other callsign in <paramref name="otherCallsigns"/> ends in
    /// the same last two characters.
    /// </summary>
    /// <param name="callsign">The pilot's own callsign.</param>
    /// <param name="acknowledged">Whether the controller had acknowledged the pilot's initial contact.</param>
    /// <param name="leftStudentFrequency">Whether the pilot has been sent off the student's frequency.</param>
    /// <param name="otherCallsigns">The callsigns of the other aircraft on the frequency; the pilot's own is ignored.</param>
    public static bool CanShortenCallsign(string callsign, bool acknowledged, bool leftStudentFrequency, IEnumerable<string> otherCallsigns)
    {
        if (!acknowledged || leftStudentFrequency || (CallsignParser.ShortenedNNumberSpoken(callsign) is null))
        {
            return false;
        }

        string own = callsign.Trim();
        string lastTwo = own[^2..];
        return !otherCallsigns.Any(other =>
            !string.Equals(other.Trim(), own, StringComparison.OrdinalIgnoreCase)
            && other.Trim().EndsWith(lastTwo, StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>
    /// Whether this readback, at <paramref name="elapsedSecond"/>, is one in which the pilot abbreviates its callsign: a
    /// terse pilot most of the time, a chatty one rarely (<see cref="PilotTraits.For"/>).
    /// </summary>
    public static bool DrawShortCallsign(string callsign, int rngSeed, int elapsedSecond)
    {
        int percent = PilotTraits.For(callsign, rngSeed) switch
        {
            PilotTrait.Terse => TerseShortCallsignPercent,
            PilotTrait.Normal => NormalShortCallsignPercent,
            PilotTrait.Chatty => ChattyShortCallsignPercent,
            _ => throw new InvalidOperationException($"{callsign}: unknown pilot trait."),
        };
        return VariantPick.Index(callsign, CallsignFormBody, elapsedSecond, rngSeed, 100) < percent;
    }

    /// <summary>
    /// Whether this contact readback, at <paramref name="elapsedSecond"/>, speaks its frequency grouped
    /// (<see cref="PhraseologyVerbalizer.FrequencyToWords(double, bool)"/>): mostly at the busy band, rarely at the normal
    /// band, never at the quiet band. <paramref name="effectiveBand"/> is the band the pilot's trait shifts the frequency to.
    /// </summary>
    public static bool DrawGroupedContactFrequency(string callsign, FrequencyLoadBand effectiveBand, int rngSeed, int elapsedSecond)
    {
        int percent = effectiveBand switch
        {
            FrequencyLoadBand.Busy => BusyGroupedFrequencyPercent,
            FrequencyLoadBand.Normal => NormalGroupedFrequencyPercent,
            FrequencyLoadBand.Quiet => QuietGroupedFrequencyPercent,
            _ => throw new ArgumentOutOfRangeException(nameof(effectiveBand), effectiveBand, "Unknown frequency load band."),
        };
        return VariantPick.Index(callsign, ContactFrequencyBody, elapsedSecond, rngSeed, 100) < percent;
    }

    /// <summary>
    /// Whether this pilot's initial-contact check-in, held while the controller-response gate waits on another pilot's
    /// check-in that ended at <paramref name="firstCallEndSecond"/>, may butt in three seconds later. One draw per
    /// candidate and first call: neither input changes tick to tick, so a held call draws the same answer every tick.
    /// </summary>
    public static bool DrawCheckInButtIn(string callsign, int firstCallEndSecond, int rngSeed) =>
        VariantPick.Index(callsign, CheckInButtInBody, firstCallEndSecond, rngSeed, 100) < CheckInButtInPercent;

    /// <summary>
    /// The chance that two of <paramref name="waitingCalls"/> pilot calls waiting on a frequency key together when it goes
    /// quiet: <see cref="CollisionChancePerPair"/> for each pair, 1 - 0.95^C(n,2), never above <see cref="CollisionChanceCap"/>.
    /// Zero for fewer than two calls.
    /// </summary>
    public static double CollisionProbability(int waitingCalls)
    {
        if (waitingCalls < 2)
        {
            return 0;
        }

        double pairs = waitingCalls * (waitingCalls - 1) / 2.0;
        return Math.Min(CollisionChanceCap, 1 - Math.Pow(1 - CollisionChancePerPair, pairs));
    }

    /// <summary>
    /// Whether the first two of the calls waiting on a frequency key together. <paramref name="pairKey"/> names the frequency
    /// and the two callers ("key|first|second"). One draw per pair and second the frequency became free
    /// (<paramref name="freeSecond"/>): neither changes tick to tick through one quiet spell, so a call that keyed cleanly is
    /// never re-rolled.
    /// </summary>
    public static bool DrawCollision(string pairKey, int freeSecond, int rngSeed, int waitingCalls)
    {
        int threshold = (int)Math.Round(CollisionProbability(waitingCalls) * CollisionDrawScale);
        return VariantPick.Index(pairKey, CollisionBody, freeSecond, rngSeed, CollisionDrawScale) < threshold;
    }

    /// <summary>
    /// How long after a garbled call's airtime its pilot waits before calling again: seeded per pilot and garble second,
    /// uniform in tenths from <see cref="RecallMinSeconds"/> to <see cref="RecallMaxSeconds"/>, so two blocked pilots rarely
    /// key together again.
    /// </summary>
    public static double DrawRecallDelaySeconds(string callsign, int garbleSecond, int rngSeed) =>
        RecallMinSeconds + (VariantPick.Index(callsign, RecallBody, garbleSecond, rngSeed, RecallTenthsSpan) / 10.0);

    /// <summary>
    /// How long after the controller's say again a blocked pilot waits before calling again: seeded per pilot and answer
    /// second, uniform in tenths from <see cref="RecallReleaseMinSeconds"/> to <see cref="RecallReleaseMaxSeconds"/>.
    /// </summary>
    /// <param name="callsign">The blocked pilot's callsign.</param>
    /// <param name="answerSecond">The whole second the controller's say again was sent.</param>
    /// <param name="rngSeed">The scenario seed.</param>
    public static double DrawRecallReleaseSeconds(string callsign, int answerSecond, int rngSeed) =>
        RecallReleaseMinSeconds + (VariantPick.Index(callsign, RecallReleaseBody, answerSecond, rngSeed, RecallReleaseTenthsSpan) / 10.0);

    /// <summary>
    /// How long after the controller's unaddressed stand by a held pilot waits before calling again: seeded per pilot and
    /// answer second, uniform in tenths from <see cref="StandByHoldMinSeconds"/> to <see cref="StandByHoldMaxSeconds"/>.
    /// </summary>
    /// <param name="callsign">The held pilot's callsign.</param>
    /// <param name="answerSecond">The whole second the controller's stand by was sent.</param>
    /// <param name="rngSeed">The scenario seed.</param>
    public static double DrawStandByHoldSeconds(string callsign, int answerSecond, int rngSeed) =>
        StandByHoldMinSeconds + (VariantPick.Index(callsign, StandByHoldBody, answerSecond, rngSeed, StandByHoldTenthsSpan) / 10.0);
}
