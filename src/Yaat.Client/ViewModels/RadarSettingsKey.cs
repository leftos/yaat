using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The key a scenario's Radar settings are kept under: the Scope's saved view, the favourite video maps and the favourite
/// METAR stations. It is the student position's callsign, uppercased, so every scenario of the position shares them; a
/// scenario with no student position (or a callsign the store refuses) has no key and keeps no Radar settings.
/// <see cref="For"/> is the one place the key is made; never the acting position.
/// </summary>
/// <param name="Position">The uppercase student position callsign.</param>
public sealed record RadarSettingsKey(string Position)
{
    /// <summary>
    /// The student position key the store would file <paramref name="studentPositionCallsign"/> under: trimmed and
    /// uppercased, or null when it is empty or the store refuses it.
    /// </summary>
    /// <param name="studentPositionCallsign">The student position's callsign as the server sent it, or null.</param>
    public static string? NormalizePosition(string? studentPositionCallsign) =>
        ScopePrefSetStore.TryNormalizePositionId(studentPositionCallsign?.Trim(), out string? position) ? position : null;

    /// <summary>The key for a scenario whose student position has <paramref name="studentPositionCallsign"/>; null with none.</summary>
    /// <param name="studentPositionCallsign">The student position's callsign, or null.</param>
    public static RadarSettingsKey? For(string? studentPositionCallsign) =>
        (NormalizePosition(studentPositionCallsign) is { } position) ? new RadarSettingsKey(position) : null;

    /// <summary>The Scope state saved under this key in <paramref name="slot"/>, or null when it has none.</summary>
    /// <param name="store">The store to read.</param>
    /// <param name="slot">The Scope window's slot.</param>
    public ScopePrefSet? LoadScopeState(ScopePrefSetStore store, int slot) => store.LoadPositionCurrent(Position, slot);

    /// <summary>Saves <paramref name="state"/> as the Scope state under this key in <paramref name="slot"/>.</summary>
    /// <param name="store">The store to write.</param>
    /// <param name="slot">The Scope window's slot.</param>
    /// <param name="state">The state to save.</param>
    /// <exception cref="IOException">The file cannot be written.</exception>
    public void SaveScopeState(ScopePrefSetStore store, int slot, ScopePrefSet state) => store.SavePositionCurrent(Position, slot, state);
}
