namespace Yaat.Sim;

public partial class CommandBlock
{
    /// <summary>
    /// The runways every <c>CROSS</c> applied ahead of this block in its transmission cleared
    /// (<see cref="Commands.DispatchContext.RunwaysCrossedInTransmission"/>), which a TAXI here clears on its new route; null when none.
    /// Set as those commands apply. Serialized; an older snapshot restores it as null.
    /// </summary>
    public IReadOnlyList<string>? RunwaysCrossedInTransmission { get; internal set; }
}
