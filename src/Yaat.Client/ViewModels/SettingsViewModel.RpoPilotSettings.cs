using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>The Scenario defaults section's checkboxes for an RPO room's pilots.</summary>
public partial class SettingsViewModel
{
    [ObservableProperty]
    private bool _rpoShowPilotSpeech;

    [ObservableProperty]
    private bool _pilotsSayWhenToDescendApp;

    [ObservableProperty]
    private bool _pilotsSayWhenToDescendCtr;

    private void SaveRpoPilotSettings()
    {
        _preferences.SetRpoShowPilotSpeech(RpoShowPilotSpeech);
        _preferences.SetPilotsSayWhenToDescend(PilotsSayWhenToDescendApp, PilotsSayWhenToDescendCtr);
    }

    private void ResetRpoPilotSettings(UserPreferences defaults)
    {
        RpoShowPilotSpeech = defaults.RpoShowPilotSpeech;
        PilotsSayWhenToDescendApp = defaults.PilotsSayWhenToDescendApp;
        PilotsSayWhenToDescendCtr = defaults.PilotsSayWhenToDescendCtr;
    }
}
