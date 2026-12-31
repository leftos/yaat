using System.Collections.ObjectModel;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The two ARTCCs the client works with. The person's own (<c>UserPreferences.ArtccId</c>, the home ARTCC from sign-in)
/// decides what they may list and start: the scenario list, the live-session picker, the scenario editor's default. It is also
/// their ARTCC as a room member, which a join and the web clients' links send. The one in effect
/// (<see cref="ActiveArtccId"/>) serves what is on screen and follows the loaded scenario.
/// </summary>
public partial class MainViewModel
{
    private string? _scenarioArtccId;

    /// <summary>
    /// The ARTCCs whose scenarios this controller may list, load and start — the home ARTCC first, then its companions and
    /// any operator grants — as the server reports them on connect. Session state, not a preference: the home ARTCC can
    /// change on a token refresh and grants change per deployment.
    /// </summary>
    public ObservableCollection<string> PermittedArtccs { get; } = [];

    /// <summary>
    /// The ARTCC of the loaded scenario, else the person's own: what the scopes' maps, live weather, the CRC alias file and
    /// the presence line read. Joining a room that runs no scenario leaves it on the own one.
    /// </summary>
    public string ActiveArtccId => string.IsNullOrWhiteSpace(_scenarioArtccId) ? _preferences.ArtccId : _scenarioArtccId;

    /// <summary>Makes <paramref name="artccId"/> the person's own ARTCC. Blank is ignored.</summary>
    private void SetOwnArtcc(string? artccId)
    {
        if (!string.IsNullOrWhiteSpace(artccId) && !string.Equals(_preferences.ArtccId, artccId, StringComparison.OrdinalIgnoreCase))
        {
            ChangeArtcc(() => _preferences.SetArtccId(artccId));
        }
    }

    /// <summary>
    /// Records the ARTCC the server gave the room with a scenario; null or blank when none is loaded or the server named
    /// none, which leaves the own one in effect.
    /// </summary>
    private void SetScenarioArtcc(string? artccId) => ChangeArtcc(() => _scenarioArtccId = artccId);

    /// <summary>A scenario or recording arrived: the room title and the ARTCC in effect take its ARTCC.</summary>
    private void ApplyScenarioArtcc(string? artccId)
    {
        RelabelRoomTitle(artccId);
        SetScenarioArtcc(artccId);
    }

    // The ARTCC in effect picks which CRC alias file pairs with the personal one, so a change reloads them.
    private void ChangeArtcc(Action change)
    {
        string before = ActiveArtccId;
        change();
        if (!string.Equals(before, ActiveArtccId, StringComparison.OrdinalIgnoreCase))
        {
            CrcAliasLoad = LoadCrcAliasesAsync();
        }
    }

    /// <summary>
    /// Replaces an own ARTCC the server does not permit with the first one it does: a controller VATUSA knows no home for
    /// keeps the last session's stored one, which another server's grants may have named.
    /// </summary>
    private void KeepOwnArtccPermitted()
    {
        if ((PermittedArtccs.Count > 0) && !PermittedArtccs.Contains(_preferences.ArtccId, StringComparer.OrdinalIgnoreCase))
        {
            SetOwnArtcc(PermittedArtccs[0]);
        }
    }

    private async Task RefreshPermittedArtccsAsync()
    {
        List<string> permitted;
        try
        {
            permitted = await _connection.GetMyPermittedArtccsAsync();
        }
        catch (Exception ex)
        {
            _log.FailedToFetchThePermittedARTCCs(ex);
            permitted = string.IsNullOrWhiteSpace(_preferences.ArtccId) ? [] : [_preferences.ArtccId];
        }

        PermittedArtccs.Clear();
        foreach (string artcc in permitted)
        {
            PermittedArtccs.Add(artcc);
        }
    }
}
