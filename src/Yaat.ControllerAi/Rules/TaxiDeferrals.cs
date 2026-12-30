using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// The taxi requests one taxi rule passed over: its think time had run, but the position could not transmit. When such a request is
/// next reached and still cannot be answered, its crew gets a plain standby, once per asking, so that it knows it was heard. One
/// object per rule, kept by aircraft id and first ask.
/// </summary>
internal sealed class TaxiDeferrals
{
    private readonly Dictionary<string, double> _deferred = new(StringComparer.Ordinal);

    /// <summary>The asking (by first ask) each aircraft last got its plain standby for.</summary>
    private readonly Dictionary<string, double> _stoodBy = new(StringComparer.Ordinal);

    /// <summary>
    /// After an answer that did not go out: notes the request deferred when its think time had run and the position could not transmit.
    /// </summary>
    /// <param name="asker">The aircraft that asks, with its open request.</param>
    /// <param name="rule">The rule's name.</param>
    /// <param name="nowSeconds">The time.</param>
    /// <param name="canTransmit">The position may speak now.</param>
    public void NoteUnanswered(AircraftPicture asker, string rule, double nowSeconds, bool canTransmit)
    {
        PilotAsk ask = AskOf(asker);
        bool thought = nowSeconds >= ask.HeardAtSeconds + Pacing.ThinkSeconds(asker.Id, rule);
        if (thought && !canTransmit)
        {
            _deferred[asker.Id] = ask.FirstAskedAtSeconds;
        }
    }

    /// <summary>
    /// The plain standby owed to a deferred request that still cannot be answered. It stays owed until <see cref="NoteSaid"/>.
    /// </summary>
    /// <param name="asker">The aircraft that asks, with its open request.</param>
    /// <param name="rule">The rule's name.</param>
    /// <param name="why">Why the request cannot be answered, for the developer.</param>
    /// <returns>The standby; null when none is owed for this asking.</returns>
    public StandbyAnswer? StandbyIfDeferred(AircraftPicture asker, string rule, string why)
    {
        PilotAsk ask = AskOf(asker);
        if (ask.Answered || !IsKeptFor(_deferred, asker.Id, ask) || IsKeptFor(_stoodBy, asker.Id, ask))
        {
            return null;
        }

        return new StandbyAnswer(
            new Instruction.Standby(StandbyCause.NotSaid, []),
            new Reason(rule, $"taxi requested; standby: passed over earlier, {why}")
        );
    }

    /// <summary>Notes that the plain standby went out: this asking gets no other.</summary>
    /// <param name="asker">The aircraft that asks, with its open request.</param>
    public void NoteSaid(AircraftPicture asker) => _stoodBy[asker.Id] = AskOf(asker).FirstAskedAtSeconds;

    /// <summary>Forgets every aircraft the rule does not answer on this pass.</summary>
    /// <param name="answered">The ids of those it answers.</param>
    public void KeepOnly(IReadOnlySet<string> answered)
    {
        foreach (string id in _deferred.Keys.Concat(_stoodBy.Keys).Where(id => !answered.Contains(id)).ToList())
        {
            _deferred.Remove(id);
            _stoodBy.Remove(id);
        }
    }

    /// <summary>Whether a deferral, or the plain standby said for one, is still kept for the aircraft.</summary>
    public bool Remembers(string aircraftId) => _deferred.ContainsKey(aircraftId) || _stoodBy.ContainsKey(aircraftId);

    /// <summary>Forgets every deferral.</summary>
    public void Clear()
    {
        _deferred.Clear();
        _stoodBy.Clear();
    }

    private static bool IsKeptFor(Dictionary<string, double> asked, string aircraftId, PilotAsk ask) =>
        asked.TryGetValue(aircraftId, out double firstAsk) && (firstAsk == ask.FirstAskedAtSeconds);

    private static PilotAsk AskOf(AircraftPicture asker) =>
        asker.Ask ?? throw new ArgumentException($"{asker.Id} has no open taxi request to defer", nameof(asker));
}
