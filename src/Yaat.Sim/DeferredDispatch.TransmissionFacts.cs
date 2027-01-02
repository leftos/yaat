namespace Yaat.Sim;

public sealed partial class DeferredDispatch
{
    /// <summary>
    /// Set by a <c>HOLD</c> given after this (<see cref="Commands.DispatchContext.GivenBeforeHold"/>) and never taken back: whatever HOLD
    /// stands when it fires is later still. Snapshot-serialized.
    /// </summary>
    public bool GivenBeforeHold { get; set; }

    /// <summary>
    /// Whether an <c>APT</c> applied ahead of the gate gave the destination (<see cref="Commands.DispatchContext.DestinationNamed"/>), so
    /// a pattern entry in the payload is at the destination the aircraft has when it fires. Snapshot-serialized.
    /// </summary>
    public bool DestinationNamed { get; init; }
}
