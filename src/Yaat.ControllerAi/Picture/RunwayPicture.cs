namespace Yaat.ControllerAi.Picture;

/// <summary>One runway of a field, both directions of the same pavement.</summary>
public sealed record RunwayPicture
{
    /// <summary>Its stable id, as normalised by the host.</summary>
    public required string Id { get; init; }

    /// <summary>
    /// The aircraft on the runway, over it or on final for it, sorted by <see cref="RunwayUser.AircraftId"/>, ordinal, each once.
    /// </summary>
    public required IReadOnlyList<RunwayUser> Users { get; init; }
}

/// <summary>What an aircraft is doing on or over a runway.</summary>
public enum RunwayUserKind
{
    /// <summary>
    /// On the runway and staying there as far as the host can tell: lining up, lined up and waiting, holding on it after a rejected
    /// takeoff.
    /// </summary>
    LinedUp,

    /// <summary>Rolling for takeoff, still on the ground.</summary>
    TakeoffRoll,

    /// <summary>Airborne after a takeoff, a touch-and-go or a stop-and-go, or going around.</summary>
    ClimbingOut,

    /// <summary>Flying low over the runway without landing on it: a low approach, or traffic passing over it.</summary>
    LowPass,

    /// <summary>Airborne over the runway, about to touch down.</summary>
    Landing,

    /// <summary>Landed and on the runway, down the centreline or stopped after the roll, its turn-off not begun.</summary>
    RollingOut,

    /// <summary>Landed and in the turn off the runway, not yet clear of it.</summary>
    TurningOff,

    /// <summary>Taxiing along the runway (a back-taxi), or standing on it in line with it.</summary>
    AlongRunway,

    /// <summary>Taxiing across the runway.</summary>
    Crossing,

    /// <summary>Off the pavement with a part of it past the holding position marking.</summary>
    Fouling,

    /// <summary>On final approach to the runway.</summary>
    ShortFinal,
}

/// <summary>One aircraft's use of a runway.</summary>
/// <param name="AircraftId">The aircraft.</param>
/// <param name="Kind">What it is doing.</param>
/// <param name="End">The runway end it operates from, or travels away from: the direction of every length along the runway here.</param>
/// <param name="AlongFt">Where it is, from the start of the pavement in <paramref name="End"/>'s direction; negative before it.</param>
/// <param name="LengthFt">Its length.</param>
/// <param name="HalfSpanFt">Half its wingspan.</param>
/// <param name="TurnedAway">
/// Airborne past the threshold, it has turned off the runway's course and moves away from the runway. Read for
/// <see cref="RunwayUserKind.TakeoffRoll"/>, <see cref="RunwayUserKind.ClimbingOut"/> and <see cref="RunwayUserKind.LowPass"/>.
/// </param>
/// <param name="RollComplete">
/// It has finished its landing roll: it can stop, or leave the runway. Read for <see cref="RunwayUserKind.RollingOut"/>.
/// </param>
/// <param name="MayTurnBack">
/// Nothing holds it to <paramref name="End"/>'s direction: it is coming back, may turn about on its own, or its way on is not known.
/// </param>
/// <param name="LeavesAhead">
/// Its taxi route leaves the runway ahead of it, without reversing on the runway. Read for <see cref="RunwayUserKind.AlongRunway"/>.
/// </param>
/// <param name="ExitAlongFt">
/// Where the holding position of the exit it takes is along the runway; null when not known. Read for
/// <see cref="RunwayUserKind.TurningOff"/>.
/// </param>
/// <param name="ToThresholdNm">How far it is from the landing threshold, while on final approach; null when it is not.</param>
/// <param name="ToThresholdSeconds">How long it needs to the landing threshold at its present speed; null when nothing says.</param>
public sealed record RunwayUser(
    string AircraftId,
    RunwayUserKind Kind,
    string End,
    double AlongFt,
    double LengthFt,
    double HalfSpanFt,
    bool TurnedAway,
    bool RollComplete,
    bool MayTurnBack,
    bool LeavesAhead,
    double? ExitAlongFt,
    double? ToThresholdNm,
    double? ToThresholdSeconds
);
