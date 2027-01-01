using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases;

/// <summary>What a runway exit leaves of the crossing and the hold short it was given.</summary>
public sealed partial class PhaseList
{
    /// <summary>
    /// The exit is done with its pre-cleared crossing (<see cref="PreClearedCrossing"/>), moved onto the way across or dropped: the
    /// exit's hold short of that runway goes with it, so a later <c>FOLLOWG</c> does not read it back.
    /// </summary>
    internal void SpendPreClearedCrossing()
    {
        if (PreClearedCrossing is { } cleared)
        {
            LiftExitHoldShort(RunwayIdentifier.Parse(cleared));
        }

        PreClearedCrossing = null;
    }

    /// <summary>
    /// Takes the exit instruction's hold short (<see cref="ExitPreference.HoldShortRunway"/>) off when it is of
    /// <paramref name="runway"/>, in place, so no reader sees a new exit instruction.
    /// </summary>
    /// <param name="runway">The runway the aircraft was cleared across.</param>
    internal void LiftExitHoldShort(RunwayIdentifier runway)
    {
        if ((RequestedExit is { HoldShortRunway: { } held } exit) && runway.Overlaps(RunwayIdentifier.Parse(held)))
        {
            exit.HoldShortRunway = null;
        }
    }
}
