using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>
/// The wake turbulence a departure still has to wait for, and nothing else of the traffic: for a tower that judges the use of the runway in
/// its own way. <see cref="TakeoffGate"/> applies the same intervals.
/// </summary>
public static class WakeOwed
{
    /// <summary>
    /// The interval that ends last behind the leaders' departures, in either direction (<see cref="DepartureWake.BlockBehind"/>,
    /// <see cref="OppositeDirection.WakeBlockBy"/>). One with no opening time ends after any that has one; of two that end together the first
    /// found is given, in the order of the leaders.
    /// </summary>
    /// <param name="leaders">The other aircraft, in any order.</param>
    /// <param name="nowSeconds">The time now, on the host's clock.</param>
    /// <returns>The block, or null when no wake is owed.</returns>
    public static GateBlock? Behind(IEnumerable<LeaderWake> leaders, double nowSeconds)
    {
        GateBlock? longest = null;
        foreach (LeaderWake leader in leaders)
        {
            longest = EndingLater(longest, DepartureWake.BlockBehind(leader, nowSeconds));
            longest = EndingLater(longest, OppositeDirection.WakeBlockBy(leader, nowSeconds));
        }

        return longest;
    }

    private static GateBlock? EndingLater(GateBlock? held, GateBlock? candidate)
    {
        if ((held is null) || (candidate is null))
        {
            return held ?? candidate;
        }

        bool later = (held.OpensAtSeconds is { } heldOpens) && !(candidate.OpensAtSeconds <= heldOpens);
        return later ? candidate : held;
    }
}
