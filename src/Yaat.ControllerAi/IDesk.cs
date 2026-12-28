namespace Yaat.ControllerAi;

/// <summary>
/// One controller's desk as one rule uses it. It keeps the clock, the pacing of the frequency and what the controller
/// remembers about each aircraft, so a rule keeps no state.
/// </summary>
internal interface IDesk
{
    /// <summary>
    /// Whether the rule may act for the aircraft now: it has not already done so, nothing is in flight, no refusal is backing
    /// off and the controller has not given up.
    /// </summary>
    bool CanAct(string aircraftId);

    /// <summary>The rule applies to the aircraft: its think time starts, or goes on.</summary>
    void Notice(string aircraftId);

    /// <summary>The rule does not apply to the aircraft: a think time it started is forgotten.</summary>
    void Forget(string aircraftId);

    /// <summary>Gives the instruction once the think time is over and the frequency is free.</summary>
    /// <returns>False when the rule must try again on a later tick.</returns>
    bool TryIssue(string aircraftId, Instruction instruction, Reason why);
}
