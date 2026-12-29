namespace Yaat.ControllerAi.Runways;

/// <summary>
/// What keeps a tower gate closed. The declaration order is the order <see cref="GateResult.Blocks"/> lists them in.
/// </summary>
public enum GateBlockKind
{
    /// <summary>The departure is held for release.</summary>
    HeldForRelease,

    /// <summary>A super or heavy departure still moving: a takeoff clearance now would imply a rolling takeoff.</summary>
    HeavyInMotion,

    /// <summary>Another aircraft is on the runway.</summary>
    RunwayOccupied,

    /// <summary>Another aircraft off the pavement is past the runway's holding position marking.</summary>
    RunwayFouled,

    /// <summary>A preceding departure has not yet reached the same-runway separation.</summary>
    PrecedingDeparture,

    /// <summary>A preceding departure's wake turbulence interval has not run.</summary>
    Wake,

    /// <summary>A departure from an intersection behind an aircraft that needs a wake turbulence interval.</summary>
    IntersectionDeparture,

    /// <summary>Traffic using the runway, or a close parallel, from the other end.</summary>
    OppositeDirection,

    /// <summary>An arrival to the runway.</summary>
    Arrival,

    /// <summary>Traffic on a runway whose pavement or flight path crosses this one's.</summary>
    IntersectingRunway,

    /// <summary>The departure's taxi route still has a runway crossing to make, cleared or not.</summary>
    CrossingUnmade,

    /// <summary>Another aircraft is crossing the runway, or is cleared or approved to cross it.</summary>
    CrossingInProgress,

    /// <summary>Another aircraft is lined up, or cleared to line up or take off, and is not rolling.</summary>
    LineUpOperation,

    /// <summary>An arrival holds a landing or option clearance for the runway.</summary>
    LandingClearanceOutstanding,

    /// <summary>The runway is delegated to another position.</summary>
    DelegatedRunway,
}

/// <summary>One reason a gate is closed.</summary>
/// <param name="Kind">What closes it.</param>
/// <param name="AircraftId">The other aircraft; null when the reason is the evaluated aircraft's own state.</param>
/// <param name="Rule">The 7110.65 paragraph, as <c>3-9-6.a</c>.</param>
/// <param name="OpensAtSeconds">The second on the host's clock at which this reason ends; null when it waits on an event, not on time.</param>
public sealed record GateBlock(GateBlockKind Kind, string? AircraftId, string Rule, double? OpensAtSeconds)
{
    /// <summary>
    /// Of this block and <paramref name="other"/> the one that ends later: one with no opening time ends after any that has one. This one
    /// when they end together.
    /// </summary>
    /// <param name="other">The other block.</param>
    /// <returns>The block.</returns>
    internal GateBlock OrLaterEnding(GateBlock other) => (OpensAtSeconds is { } opens) && !(other.OpensAtSeconds <= opens) ? other : this;
}

/// <summary>A gate's answer: every reason it is closed, and when it opens and closes. Times are seconds on the host's clock.</summary>
public sealed record GateResult
{
    /// <summary>Orders <paramref name="blocks"/> by kind, then ordinal aircraft id.</summary>
    /// <param name="blocks">Every reason the gate is closed; empty when it is open.</param>
    /// <param name="closesAtSeconds">The latest second an open gate stays open, or null when none is known.</param>
    public GateResult(IEnumerable<GateBlock> blocks, double? closesAtSeconds)
    {
        Blocks = [.. blocks.OrderBy(block => block.Kind).ThenBy(block => block.AircraftId, StringComparer.Ordinal)];
        ClosesAtSeconds = closesAtSeconds;
    }

    /// <summary>Every reason the gate is closed, in <see cref="GateBlockKind"/> order, then ordinal aircraft id.</summary>
    public IReadOnlyList<GateBlock> Blocks { get; }

    /// <summary>The latest second an open gate stays open; null when none is known.</summary>
    public double? ClosesAtSeconds { get; }

    /// <summary>
    /// The aircraft on crossing runways that the departure is told about with its clearance, and that are told about it (7110.65 3-9-8.a):
    /// those still to arrive there, those ahead that are not out of the way yet, and those lined up there with no takeoff clearance or landed
    /// and staying short. Sorted ordinal, each once; empty when the gate is closed.
    /// </summary>
    public IReadOnlyList<string> TrafficToTell { get; init; } = [];

    /// <summary>Whether nothing keeps the gate closed.</summary>
    public bool IsOpen => Blocks.Count == 0;

    /// <summary>The latest of the blocks' opening times; null when a block has none, or there is no block.</summary>
    public double? OpensAtSeconds => Blocks.Any(block => block.OpensAtSeconds is null) ? null : Blocks.Max(block => block.OpensAtSeconds);
}
