namespace Yaat.Sim.Commands;

/// <summary>
/// The airports a command-argument fix lookup may fall back to when NavData lacks the name: the destination's CIFP
/// terminal waypoints first, then the departure's. <see cref="None"/> (the default) is the answer for a parse with no
/// aircraft, and resolves exactly what <see cref="Data.NavigationDatabase.GetFixPosition(string)"/> resolves.
/// </summary>
/// <param name="Destination">The aircraft's destination airport, FAA or ICAO id; null or empty for none.</param>
/// <param name="Departure">The aircraft's departure airport, FAA or ICAO id; null or empty for none.</param>
public readonly record struct FixResolutionContext(string? Destination, string? Departure)
{
    /// <summary>No airport context: NavData (and the military route points) only.</summary>
    public static FixResolutionContext None => default;

    /// <summary>The context of an aircraft's flight plan, or <see cref="None"/> when there is no flight plan.</summary>
    public static FixResolutionContext From(AircraftFlightPlan? flightPlan) =>
        flightPlan is null ? None : new FixResolutionContext(flightPlan.Destination, flightPlan.Departure);

    /// <summary>
    /// Whether the parse refuses a radial, a distance or a fix-radial-distance off a navaid that cannot give it
    /// (<see cref="Data.NavaidCapabilities"/>). Set only for a command an RPO typed: the server's typed-command path, the
    /// client's pre-send parse and its VFR gate. Off (the default) for scenario presets, restore, deferred commands and
    /// CRC-originated commands, which keep resolving any anchor.
    /// </summary>
    public bool ChecksNavaidCapability { get; init; }

    /// <summary>
    /// Whether a flown-route alias (<c>&amp;nav2</c>) parses as a fix of that name, with no position of its own, for a part that
    /// waits: its command keeps its text (<see cref="ParsedCommand.AliasText"/>) and the fix is picked when the part runs. Off (the
    /// default) wherever nothing picks it later, scenario presets and speech included: there the alias is an unknown fix.
    /// </summary>
    public bool AcceptsFlownAliases { get; init; }

    /// <summary>
    /// The context for text that may hold a flown-route alias still to be picked: a line being dispatched, or kept text parsed
    /// again.
    /// </summary>
    public static FixResolutionContext ForKeptText(AircraftFlightPlan? flightPlan) => From(flightPlan) with { AcceptsFlownAliases = true };
}
