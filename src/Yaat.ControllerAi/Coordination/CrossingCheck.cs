using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Coordination;

/// <summary>Everything that decides whether one aircraft may cross one runway now, but for the approvals, which the ledger holds.</summary>
public sealed record CrossingCheck
{
    /// <summary>Who crosses, and where.</summary>
    public required CrossingQuestion Question { get; init; }

    /// <summary>The runway it crosses.</summary>
    public required RunwayPicture Runway { get; init; }

    /// <summary>The crosser is under a hold of its own.</summary>
    public required bool CrosserHeld { get; init; }

    /// <summary>
    /// How far along its route the crosser has to go to the bar it crosses from: 0 holding at it, null when it is not ahead of it.
    /// </summary>
    public required double? CrosserToBarFt { get; init; }

    /// <summary>
    /// The aircraft on the ground, not rolling yet, that hold a takeoff clearance for the crossed runway, sorted by
    /// <see cref="TakeoffHolder.AircraftId"/>, ordinal, each once.
    /// </summary>
    public required IReadOnlyList<TakeoffHolder> Holders { get; init; }

    /// <summary>The runways, other than the crossed one, that the crosser itself holds a takeoff clearance for.</summary>
    public required IReadOnlyList<OtherTakeoffRunway> OtherRunways { get; init; }

    /// <summary>The ids of the aircraft that wait on the crosser, directly or through others; sorted, ordinal, each once.</summary>
    public required IReadOnlyList<string> WaitingOnCrosser { get; init; }
}

/// <summary>An aircraft with a takeoff clearance for the crossed runway, and what may keep it from using it.</summary>
/// <param name="AircraftId">The aircraft.</param>
/// <param name="HeldForRelease">A hold for release still stops its takeoff.</param>
/// <param name="WaitsOnCrosser">It waits on the crosser, directly or through others.</param>
/// <param name="GoesStraightOnto">It stands at the runway's holding position or is lining up: nothing on its taxi route matters.</param>
/// <param name="CrossingLeft">It must still be cleared across another runway on its way.</param>
/// <param name="ToCrossersBarFt">
/// How far along its route it has to go to the crosser's bar: 0 holding at it, null when it is not ahead of it.
/// </param>
public sealed record TakeoffHolder(
    string AircraftId,
    bool HeldForRelease,
    bool WaitsOnCrosser,
    bool GoesStraightOnto,
    bool CrossingLeft,
    double? ToCrossersBarFt
);

/// <summary>A runway the crosser may take off from with no further clearance, once it is across.</summary>
/// <param name="Runway">The runway.</param>
/// <param name="CrosserHasAnotherCrossingFirst">The crosser must still be cleared across a third runway on its way there.</param>
/// <param name="Others">
/// Every aircraft there is, the crosser included or not, as it stands to the runway; sorted by its id, ordinal, each once.
/// </param>
public sealed record OtherTakeoffRunway(ClaimRunway Runway, bool CrosserHasAnotherCrossingFirst, IReadOnlyList<Claimant> Others);

/// <summary>An aircraft that may claim a runway the crosser would take off from, and what it is to the crosser.</summary>
/// <param name="Claim">What it is to the runway.</param>
/// <param name="WaitsOnCrosser">It waits on the crosser, directly or through others.</param>
/// <param name="ToCrossersBarFt">
/// How far along its route it has to go to the crosser's bar: 0 holding at it, null when it is not ahead of it.
/// </param>
/// <param name="OwnBar">Its next holding position of the runway; null when none is ahead.</param>
public sealed record Claimant(ClaimRow Claim, bool WaitsOnCrosser, double? ToCrossersBarFt, OwnBar? OwnBar);

/// <summary>The next holding position of a runway on an aircraft's route.</summary>
/// <param name="ToItFt">How far along its route the aircraft has to go to it: 0 holding at it, null when that is not known.</param>
/// <param name="ShortOfIt">The aircraft is on the bar's side of the runway and further from it than the bar.</param>
/// <param name="HeldBy">
/// The aircraft that hold there and have been given neither the crossing, a line-up nor a takeoff; sorted by id, ordinal, each once.
/// </param>
public sealed record OwnBar(double? ToItFt, bool ShortOfIt, IReadOnlyList<string> HeldBy);
