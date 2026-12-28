namespace Yaat.ControllerAi.Picture;

/// <summary>What an aircraft other than a departure ahead does on the surface of the runway in use.</summary>
public enum SurfaceUseKind
{
    /// <summary>Lined up and not rolling, or cleared to line up or take off.</summary>
    LiningUp,

    /// <summary>Landed, not clear of the runway, and over its pavement.</summary>
    LanderOnPavement,

    /// <summary>Landed, not clear of the runway, and off its pavement.</summary>
    LanderOffPavement,

    /// <summary>On the runway, or about to touch down on it.</summary>
    OnSurface,

    /// <summary>Off the pavement with a part of it past the holding position marking.</summary>
    Fouling,

    /// <summary>Crossing the runway.</summary>
    Crossing,
}

/// <summary>One aircraft's use of the surface of the runway in use, as a departure from it sees it.</summary>
/// <param name="AircraftId">The aircraft.</param>
/// <param name="Kind">What it does there.</param>
/// <param name="TurningOff">
/// It has left the centreline and will not roll on to a later exit. Read for <see cref="SurfaceUseKind.LanderOnPavement"/> and
/// <see cref="SurfaceUseKind.LanderOffPavement"/>.
/// </param>
/// <param name="ClearSeconds">
/// Seconds until it is clear of the runway, its tail past the holding position marking; null when nothing says, or when something stops
/// it. Read for the same two kinds.
/// </param>
public sealed record SurfaceUse(string AircraftId, SurfaceUseKind Kind, bool TurningOff, double? ClearSeconds);
