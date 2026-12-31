namespace Yaat.Client.Services;

/// <summary>The ARTCC last picked in each window that offers a choice of them; never the person's own (<see cref="ArtccId"/>).</summary>
public sealed partial class UserPreferences
{
    /// <summary>The ARTCC last picked in the Scenario Editor's selector.</summary>
    public string? ScenarioEditorLastArtcc => _data.ScenarioEditorLastArtcc;

    /// <summary>The ARTCC last picked in the Load Scenario window's selector.</summary>
    public string? LoadScenarioLastArtcc => _data.LoadScenarioLastArtcc;

    /// <summary>Remembers the ARTCC picked in the Scenario Editor's selector.</summary>
    /// <param name="artccId">The ARTCC id, or null to forget it.</param>
    public void SetScenarioEditorLastArtcc(string? artccId)
    {
        _data.ScenarioEditorLastArtcc = artccId;
        Save();
    }

    /// <summary>Remembers the ARTCC picked in the Load Scenario window's selector.</summary>
    /// <param name="artccId">The ARTCC id, or null to forget it.</param>
    public void SetLoadScenarioLastArtcc(string? artccId)
    {
        _data.LoadScenarioLastArtcc = artccId;
        Save();
    }
}
