using Yaat.Client.Models;

namespace Yaat.Client.Views.Map;

/// <summary>
/// The inputs the radar visibility rule reads: the view's switches, the airport the user's ground view is
/// showing, and the clock an active speech bubble is measured against.
/// </summary>
public readonly record struct VisibilityContext(
    bool ShowTopDown,
    bool ShowSpeechBubbles,
    bool AlwaysShowGroundBubbles,
    string? GroundShownAirportId,
    DateTime NowUtc
);

/// <summary>
/// Which aircraft a radar-style view draws: the visibility rule the Scope and the Scope's minimum-separation
/// readout share.
/// </summary>
public static class AircraftVisibility
{
    /// <summary>
    /// Selects which aircraft the radar draws. Delayed aircraft are always hidden. On-ground
    /// aircraft are hidden in the normal (non-top-down) view, except when an aircraft has an
    /// active speech bubble whose airport isn't currently shown on the user's ground view — those
    /// are surfaced so a SAY / pilot / WARN prompt for a taxiing aircraft isn't missed (#169).
    /// Pure and static so it can be unit-tested without an Avalonia control instance.
    /// </summary>
    /// <param name="aircraft">The traffic to filter.</param>
    /// <param name="ctx">The view switches, the airport the ground view shows and the clock the rule reads.</param>
    public static IReadOnlyList<AircraftModel> FilterAircraft(IReadOnlyList<AircraftModel>? aircraft, in VisibilityContext ctx)
    {
        if (aircraft is null || aircraft.Count == 0)
        {
            return [];
        }

        var result = new List<AircraftModel>(aircraft.Count);
        foreach (AircraftModel ac in aircraft)
        {
            if (IsDrawable(ac, ctx))
            {
                result.Add(ac);
            }
        }

        return result;
    }

    /// <summary>The per-aircraft predicate behind <see cref="FilterAircraft"/>: true when the aircraft is drawn.</summary>
    private static bool IsDrawable(AircraftModel ac, in VisibilityContext ctx)
    {
        if (ac.IsDelayed)
        {
            return false;
        }

        if (ac.IsOnGround && !ctx.ShowTopDown && !ShouldSurfaceGroundBubble(ac, ctx))
        {
            return false;
        }

        // Airborne but the displayed altitude still rounds to 000 (below the acquisition floor):
        // withhold the target from the radar so it matches CRC STARS' coast/skip. The aircraft
        // remains on the ground view until it climbs above the floor. Top-down (ground) mode keeps
        // showing low traffic.
        if (!ac.IsOnGround && ac.BelowDisplayFloor && !ctx.ShowTopDown)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// True when a ground aircraft carries an active speech bubble the radar should surface. With
    /// <see cref="VisibilityContext.AlwaysShowGroundBubbles"/> on, any active bubble surfaces; otherwise only
    /// when no open ground view is already showing the aircraft's airport — i.e. its airport
    /// differs from <see cref="VisibilityContext.GroundShownAirportId"/> (or is unknown).
    /// </summary>
    private static bool ShouldSurfaceGroundBubble(AircraftModel ac, in VisibilityContext ctx)
    {
        if (!ctx.ShowSpeechBubbles || ac.SpeechBubble is not { } bubble || bubble.ExpiresAt <= ctx.NowUtc)
        {
            return false;
        }

        if (ctx.AlwaysShowGroundBubbles)
        {
            return true;
        }

        return string.IsNullOrEmpty(ac.GroundAirportId)
            || !string.Equals(ac.GroundAirportId, ctx.GroundShownAirportId, StringComparison.OrdinalIgnoreCase);
    }
}
