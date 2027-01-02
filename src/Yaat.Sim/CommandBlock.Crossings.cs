namespace Yaat.Sim;

public partial class CommandBlock
{
    /// <summary>
    /// The runways every <c>CROSS</c> applied ahead of this block in its transmission cleared
    /// (<see cref="Commands.DispatchContext.RunwaysCrossedInTransmission"/>), which a TAXI here clears on its new route; null when none.
    /// Set as those commands apply. Serialized; an older snapshot restores it as null.
    /// </summary>
    public IReadOnlyList<string>? RunwaysCrossedInTransmission { get; internal set; }

    /// <summary>
    /// Set by a <c>HOLD</c> given after this block was queued (<see cref="Commands.DispatchContext.GivenBeforeHold"/>), or as the block
    /// of a deferral so marked is queued; never taken back. Serialized; an older snapshot restores it false.
    /// </summary>
    public bool GivenBeforeHold { get; internal set; }

    /// <summary>
    /// Whether an <c>APT</c> ahead of this block in its transmission gave the destination
    /// (<see cref="Commands.DispatchContext.DestinationNamed"/>), so a pattern entry here is at the destination the aircraft has when
    /// it applies. Serialized; an older snapshot restores it false.
    /// </summary>
    public bool DestinationNamed { get; internal set; }
}
