using Yaat.Client.Services;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The key a scenario's Radar settings are kept under: the Scope's saved view, the favourite video maps and the favourite
/// METAR stations. A scenario with a student position the store accepts is keyed by that position's callsign, uppercased,
/// so every scenario of the position shares them; a scenario with none (or a callsign the store refuses) is keyed by its own
/// id, as before the settings moved to the position. <see cref="For"/> is the one place the key is made; never the acting
/// position.
/// </summary>
/// <param name="IsPosition">True when <paramref name="Value"/> is a student position key; false when it is a scenario id.</param>
/// <param name="Value">The uppercase student position key, or the scenario id as the server sent it.</param>
public sealed record RadarSettingsKey(bool IsPosition, string Value)
{
    /// <summary>The favourite video maps' scope this key reads and writes.</summary>
    public FavoriteMapScope MapScope => IsPosition ? FavoriteMapScope.Position : FavoriteMapScope.Scenario;

    /// <summary>The favourite METAR stations' scope this key reads and writes.</summary>
    public FavoriteMetarScope MetarScope => IsPosition ? FavoriteMetarScope.Position : FavoriteMetarScope.Scenario;

    /// <summary>The student position key, or null when the key is a scenario's.</summary>
    public string? Position => IsPosition ? Value : null;

    /// <summary>
    /// True when the key can name Scope state files: always for a position, and for a scenario whose id is safe as a file
    /// name (a live session's is not, so it keeps only the facility's state).
    /// </summary>
    public bool HasScopeState => IsPosition || ScopePrefSetStore.IsSafeScenarioId(Value);

    /// <summary>
    /// The student position key the store would file <paramref name="studentPositionCallsign"/> under: trimmed and
    /// uppercased, or null when it is empty or the store refuses it.
    /// </summary>
    /// <param name="studentPositionCallsign">The student position's callsign as the server sent it, or null.</param>
    public static string? NormalizePosition(string? studentPositionCallsign) =>
        ScopePrefSetStore.TryNormalizePositionId(studentPositionCallsign?.Trim(), out string? position) ? position : null;

    /// <summary>
    /// The key for a scenario whose student position has <paramref name="studentPositionCallsign"/>: the position's, else the
    /// scenario's; null with neither.
    /// </summary>
    /// <param name="studentPositionCallsign">The student position's callsign, or null.</param>
    /// <param name="scenarioId">The scenario's id, or null with no scenario.</param>
    public static RadarSettingsKey? For(string? studentPositionCallsign, string? scenarioId)
    {
        if (NormalizePosition(studentPositionCallsign) is { } position)
        {
            return new RadarSettingsKey(true, position);
        }

        return string.IsNullOrEmpty(scenarioId) ? null : new RadarSettingsKey(false, scenarioId);
    }

    /// <summary>The Scope state saved under this key in <paramref name="slot"/>, or null when it has none or none can be kept.</summary>
    /// <param name="store">The store to read.</param>
    /// <param name="slot">The Scope window's slot.</param>
    public ScopePrefSet? LoadScopeState(ScopePrefSetStore store, int slot)
    {
        if (IsPosition)
        {
            return store.LoadPositionCurrent(Value, slot);
        }

        return HasScopeState ? store.LoadScenarioCurrent(Value, slot) : null;
    }

    /// <summary>Saves <paramref name="state"/> as the Scope state under this key in <paramref name="slot"/>; nothing when none can be kept.</summary>
    /// <param name="store">The store to write.</param>
    /// <param name="slot">The Scope window's slot.</param>
    /// <param name="state">The state to save.</param>
    /// <exception cref="IOException">The file cannot be written.</exception>
    public void SaveScopeState(ScopePrefSetStore store, int slot, ScopePrefSet state)
    {
        if (IsPosition)
        {
            store.SavePositionCurrent(Value, slot, state);
        }
        else if (HasScopeState)
        {
            store.SaveScenarioCurrent(Value, slot, state);
        }
    }
}
