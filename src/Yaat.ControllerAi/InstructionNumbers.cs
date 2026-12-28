namespace Yaat.ControllerAi;

/// <summary>
/// Numbers instructions from 1 up. The positions of one run share one counter, and it is never set back, so a late report on an
/// instruction from before a reset matches nothing.
/// </summary>
public sealed class InstructionNumbers
{
    private long _last;

    /// <summary>Takes the next number.</summary>
    /// <returns>A number no instruction of the run has had.</returns>
    public long Next() => ++_last;
}
