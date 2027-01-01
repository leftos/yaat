namespace Yaat.Client.Services;

/// <summary>The defaults for a new room's RPO-mode pilot settings.</summary>
public sealed partial class UserPreferences
{
    public bool RpoShowPilotSpeech => _data.RpoShowPilotSpeech;

    public bool PilotsSayWhenToDescendApp => _data.PilotsSayWhenToDescendApp;
    public bool PilotsSayWhenToDescendCtr => _data.PilotsSayWhenToDescendCtr;

    /// <summary>
    /// Whether a new room's pilots say when they need to start down, by the student's position. Only a radar student is asked
    /// for lower, so any other position, or none, reads false.
    /// </summary>
    public bool GetPilotsSayWhenToDescend(string? positionType) =>
        positionType?.ToUpperInvariant() switch
        {
            "APP" => PilotsSayWhenToDescendApp,
            "CTR" => PilotsSayWhenToDescendCtr,
            _ => false,
        };

    public void SetRpoShowPilotSpeech(bool enabled)
    {
        _data.RpoShowPilotSpeech = enabled;
        Save();
    }

    public void SetPilotsSayWhenToDescend(bool app, bool ctr)
    {
        _data.PilotsSayWhenToDescendApp = app;
        _data.PilotsSayWhenToDescendCtr = ctr;
        Save();
    }
}
