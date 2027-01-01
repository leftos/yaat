using System.Text.Json.Serialization;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim;

/// <summary>A runway the controller told an aircraft to hold short of on its follow.</summary>
/// <param name="Runway">The runway.</param>
/// <param name="Lead">The callsign of the aircraft followed as it was given; null while none was.</param>
public readonly record struct RunwayHoldShort(RunwayIdentifier Runway, string? Lead);

/// <summary>Whether the aircraft's way on the ground is a <c>FOLLOWG</c> follow's, and the runways its controller told it to hold short of.</summary>
public partial class AircraftGroundOps
{
    /// <summary>
    /// Whether the aircraft's way on the ground is a follow's: from the <c>FOLLOWG</c> it was given, under way or queued, until a new
    /// movement is cleared (<see cref="EndFollowWay"/>). The one place that says so, since a HOLD, a crossing clearance or a lost lead
    /// replaces the follow's phase and leaves a taxi route behind that tells nothing of the way to come. Out of the plain JSON form; a
    /// snapshot carries it (<see cref="Simulation.Snapshots.AircraftGroundOpsDto.IsOnFollowWay"/>).
    /// </summary>
    [JsonIgnore]
    public bool IsOnFollowWay { get; private set; }

    /// <summary>
    /// The runways the controller told the aircraft, a <c>FOLLOWG</c> follower or one at rest with no taxi route, to hold short of
    /// (<c>HS 1R</c>), each once: auto-cross never takes a follower across one. Kept here and not by the follow, so it outlives a
    /// HOLD, a lead that is gone and a new <c>FOLLOWG</c> of the same lead; one of another aircraft ends those given under the lead
    /// before (<see cref="RunwayHoldShort.Lead"/>). A <c>CROSS</c> or <c>RES</c> naming a runway lifts it
    /// (<see cref="LiftRunwayHoldShort"/>); a new taxi clearance, a push, parking, a line-up or takeoff clearance and the takeoff drop
    /// them all (<see cref="EndFollowWay"/>). Under a taxi route it does nothing: the route has its own holds. Out of the
    /// plain JSON form; a snapshot carries it
    /// (<see cref="Simulation.Snapshots.AircraftGroundOpsDto.RunwayHoldShorts"/>).
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<RunwayHoldShort> RunwayHoldShorts { get; private set; } = [];

    /// <summary>Whether the controller told the aircraft's follow to hold short of <paramref name="runway"/>.</summary>
    /// <param name="runway">The runway, by either end.</param>
    public bool IsToldToHoldShortOf(RunwayIdentifier runway) => RunwayHoldShorts.Any(held => held.Runway.Overlaps(runway));

    /// <summary>
    /// Adds <paramref name="runway"/> to <see cref="RunwayHoldShorts"/>; given again it is the latest instruction, for the lead followed
    /// now.
    /// </summary>
    /// <param name="runway">The runway to hold short of.</param>
    /// <param name="lead">The callsign of the aircraft followed as it is given; null while none is.</param>
    internal void HoldShortOfRunway(RunwayIdentifier runway, string? lead)
    {
        var given = new RunwayHoldShort(runway, lead);
        RunwayHoldShorts = IsToldToHoldShortOf(runway)
            ? [.. RunwayHoldShorts.Select(held => held.Runway.Overlaps(runway) ? given : held)]
            : [.. RunwayHoldShorts, given];
    }

    /// <summary>The hold shorts given under a lead other than <paramref name="lead"/>, which a <c>FOLLOWG</c> of it ends.</summary>
    /// <param name="lead">The callsign of the aircraft to follow.</param>
    internal List<RunwayHoldShort> RunwayHoldShortsOfAnotherLead(string lead) =>
        [.. RunwayHoldShorts.Where(held => (held.Lead is { } given) && !string.Equals(given, lead, StringComparison.OrdinalIgnoreCase))];

    /// <summary>
    /// A <c>FOLLOWG</c> of <paramref name="lead"/> was accepted: the aircraft's way is a follow's (<see cref="IsOnFollowWay"/>), and every
    /// hold short kept is given under <paramref name="lead"/>.
    /// </summary>
    /// <param name="lead">The callsign of the aircraft followed.</param>
    internal void StartFollowWay(string lead)
    {
        IsOnFollowWay = true;
        RunwayHoldShorts = [.. RunwayHoldShorts.Select(held => held with { Lead = lead })];
    }

    /// <summary>Takes <paramref name="runway"/> out of <see cref="RunwayHoldShorts"/>.</summary>
    /// <param name="runway">The runway cleared, or no longer held short of, by either end.</param>
    internal void LiftRunwayHoldShort(RunwayIdentifier runway) =>
        RunwayHoldShorts = [.. RunwayHoldShorts.Where(held => !held.Runway.Overlaps(runway))];

    /// <summary>
    /// The movement the follow and the hold shorts were given for is over: the way is no follow's (<see cref="IsOnFollowWay"/>), and
    /// <see cref="RunwayHoldShorts"/> is empty.
    /// </summary>
    internal void EndFollowWay()
    {
        IsOnFollowWay = false;
        RunwayHoldShorts = [];
    }

    /// <summary>
    /// Forgets the way on the ground of an aircraft a warp puts elsewhere: its taxi route, the edges it drove, its follow's way
    /// and the runways it holds short of.
    /// </summary>
    internal void ForgetGroundWay()
    {
        AssignedTaxiRoute = null;
        TaxiEdgeTrail.Clear();
        EndFollowWay();
    }
}
