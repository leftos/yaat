using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>An aircraft's half-strip as its owned steps leave it at a view time.</summary>
/// <param name="Exists">True when a half-strip exists.</param>
/// <param name="Lines">Its user lines, the callsign line not included; empty with none.</param>
/// <param name="FacilityId">Its bay's facility.</param>
/// <param name="BayName">Its bay's name, as the configuration names it.</param>
/// <param name="Rack">Its 1-based rack.</param>
/// <param name="Slot">The 1-based slot its last move named, or null.</param>
/// <param name="IsRight">True when it is slid right.</param>
/// <param name="IsOffset">True when it is offset.</param>
/// <param name="Description">Where it is, as the editor says it: "In OAK / Local 1, rack 2 · slid right", "No half-strip", ….</param>
public sealed record HalfStripView(
    bool Exists,
    IReadOnlyList<string> Lines,
    string? FacilityId,
    string? BayName,
    int? Rack,
    int? Slot,
    bool IsRight,
    bool IsOffset,
    string Description
);

/// <summary>
/// The strip editor's half-strip at a view time, a pure fold: an aircraft's owned half-strip steps, and its external ones
/// that target its half-strip at a certain time (<see cref="StripViewAtTime.Applied"/>), at or before the time,
/// in time order (ties as the engine fires them, <see cref="StripViewAtTime.Applied"/>), each applied as its handler would
/// (<see cref="HalfStripState"/>, the judge <see cref="StripChecks"/> uses too). Half-strips skip the printer, so where
/// the full strip starts does not matter, and full-strip steps do not touch the half-strip.
/// </summary>
public static class HalfStripViewAtTime
{
    private static readonly ILogger Log = SimLog.CreateLogger("HalfStripViewAtTime");

    /// <summary>The half-strip at a view time.</summary>
    /// <param name="owned">The aircraft's owned steps (<see cref="StripPresets.Read"/>).</param>
    /// <param name="external">The aircraft's external steps (<see cref="StripPresets.Read"/>).</param>
    /// <param name="inputs">The session's strip inputs, which judge a create's bay and a move's destination.</param>
    /// <param name="callsign">The aircraft's callsign, trimmed as <see cref="StripChecks"/> trims it: the half-strip's callsign line.</param>
    /// <param name="timeSeconds">The view time, in seconds after spawn.</param>
    /// <returns>The half-strip as the steps leave it.</returns>
    public static HalfStripView Fold(
        IReadOnlyList<StripStep> owned,
        IReadOnlyList<StripStep> external,
        StripCheckInputs inputs,
        string callsign,
        int timeSeconds
    )
    {
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(external);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(callsign);
        var state = new HalfStripState(inputs, callsign);
        foreach (StripStep step in StripViewAtTime.Applied(owned, external).Where(s => StripViewAtTime.FiringTime(s) <= timeSeconds))
        {
            state.Apply(step);
        }

        HalfStripView view = state.ToView();
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.HalfStripViewAtSOver(timeSeconds, owned.Count + external.Count, view.Description);
        }

        return view;
    }
}

internal static partial class HalfStripViewAtTimeLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Half-strip view at {Time}s over {Steps} steps: {Description}")]
    internal static partial void HalfStripViewAtSOver(this ILogger logger, int time, int steps, string description);
}
