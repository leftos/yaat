namespace Yaat.Sim;

/// <summary>The clock a queued block reads when it fires.</summary>
public partial class CommandQueue
{
    /// <summary>
    /// The scenario second of the physics tick running now, set by the world's tick before anything can fire a block. A queued block keeps the
    /// clock of the dispatch that built it, so what must record when it took effect reads this. Null before the first tick. Transient: never
    /// snapshotted.
    /// </summary>
    internal double? PresentSecond { get; set; }
}
