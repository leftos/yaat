namespace Yaat.Sim.Authoring.Stamping;

/// <summary>What a stamp writes: the identity re-roll, the rest of the profile, or both; and what an empty callsign pool does.</summary>
[Flags]
public enum StampScope
{
    /// <summary>Nothing is written; the stamp only runs its checks.</summary>
    None = 0,

    /// <summary>The aircraft type and the callsign, re-rolled from the profile's pools (the type mirrored into the filed type).</summary>
    Callsigns = 1,

    /// <summary>Everything else the profile writes: airports, the route and flight plan, the starting conditions, presets, auto-track.</summary>
    Routes = 2,

    /// <summary>The whole stamp, as Apply Route writes it to one aircraft.</summary>
    Whole = Callsigns | Routes,

    /// <summary>
    /// With <see cref="Callsigns"/>, a re-roll that finds no free callsign skips the aircraft (<see cref="StampSkip.NoFreeCallsign"/>)
    /// instead of keeping its callsign with a warning.
    /// </summary>
    RequireFreeCallsign = 4,
}

/// <summary>Why a stamp left an aircraft unchanged.</summary>
public enum StampSkip
{
    /// <summary>The aircraft was stamped.</summary>
    None = 0,

    /// <summary>The profile stamps Heavy only and the aircraft's type is another wake class.</summary>
    NotHeavy,

    /// <summary>A callsign re-roll that had to find a free callsign found none in the profile's pools.</summary>
    NoFreeCallsign,
}
