namespace Yaat.Sim.Pilot;

/// <summary>Withdrawing the read-backs of a refused or cancelled clearance.</summary>
public sealed partial class FrequencyState
{
    /// <summary>
    /// Drops <paramref name="callsign"/>'s read-backs of the line-up or takeoff clearance given in transmission <paramref name="clearance"/>
    /// (<see cref="PilotTransmission.TakeoffClearanceTransmission"/>) not said yet, queued here or only awaited: the clearance
    /// has been refused or taken back, and nobody waits for them any more.
    /// </summary>
    public void WithdrawTakeoffReadbacks(string callsign, int clearance)
    {
        _exchanges.RemoveAll(exchange =>
            (exchange.Phase == ExchangePhase.AwaitingReadback)
            && (exchange.ReadbackTransmission is { } readback)
            && (readback.TakeoffClearanceTransmission == clearance)
            && IsFrom(readback, callsign)
        );
        RemoveWhere(t => (t.TakeoffClearanceTransmission == clearance) && IsFrom(t, callsign));
    }
}
