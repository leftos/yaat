namespace Yaat.ControllerAi.Coordination;

/// <summary>The host's traffic as a rule asks about it, one crossing at a time.</summary>
internal interface ICrossingChecks
{
    /// <summary>Whether the aircraft is in the traffic.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <returns>True when it is.</returns>
    bool IsThere(string aircraftId);

    /// <summary>Everything that decides whether the aircraft may cross at the bar now, but for the approvals.</summary>
    /// <param name="aircraftId">The aircraft; it is in the traffic.</param>
    /// <param name="barNode">The node of the crossing's bar.</param>
    /// <returns>Null when the bar is no longer an uncleared one ahead of the aircraft, or its runway is not known.</returns>
    CrossingCheck? CheckOf(string aircraftId, int barNode);
}
