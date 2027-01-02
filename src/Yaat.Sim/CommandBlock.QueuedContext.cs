using Yaat.Sim.Commands;

namespace Yaat.Sim;

public partial class CommandBlock
{
    /// <summary>
    /// The dispatch context <see cref="ApplyAction"/> was built with, for a block rebuilt from part of this one where no context
    /// is at hand. Transient like the action: never snapshotted, and set again when a restore rebuilds the action.
    /// </summary>
    internal DispatchContext? QueuedContext { get; set; }
}
