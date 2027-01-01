using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Session settings checkboxes for an RPO room's pilots: how their own reports show, and whether they say when they need to
/// start down. A change is sent to the room, and a scenario load sends this user's defaults,
/// the second one's for the student's position.
/// </summary>
public partial class MainViewModel
{
    [ObservableProperty]
    private bool _sessionRpoShowPilotSpeech;

    [ObservableProperty]
    private bool _sessionPilotsSayWhenToDescend;

    /// <summary>The flyout's start-down toggle, naming the student's position type as the landing toggle does.</summary>
    public string SessionPilotsSayWhenToDescendLabel => WithStudentPositionSuffix("Pilots say when they need to start down");

    /// <summary>
    /// Test seam: raised with the value each time this client sends the room whether pilots say when to descend (never while a
    /// server push is applied).
    /// </summary>
    internal event Action<bool>? PilotsSayWhenToDescendSending;

    partial void OnSessionRpoShowPilotSpeechChanged(bool value)
    {
        if (!_isApplyingSessionSettings)
        {
            _ = _connection.SetRpoShowPilotSpeechAsync(value);
        }
    }

    partial void OnSessionPilotsSayWhenToDescendChanged(bool value)
    {
        if (!_isApplyingSessionSettings)
        {
            _ = SendPilotsSayWhenToDescend(value);
        }
    }

    /// <summary>Sends the room this user's defaults for both settings.</summary>
    private Task SendRpoPilotSettings() => Task.WhenAll(SendRpoShowPilotSpeech(), SendPilotsSayWhenToDescendDefault());

    private async Task SendRpoShowPilotSpeech()
    {
        try
        {
            await _connection.SetRpoShowPilotSpeechAsync(_preferences.RpoShowPilotSpeech);
        }
        catch (Exception ex)
        {
            _log.FailedToSetRPOPilotSpeech(ex);
        }
    }

    /// <summary>
    /// Sends the room this user's default for the student's position, and shows it in the session checkbox at once: the room
    /// answers with no settings push when it already has that value.
    /// </summary>
    private Task SendPilotsSayWhenToDescendDefault()
    {
        bool value = _preferences.GetPilotsSayWhenToDescend(_studentPositionType);
        _isApplyingSessionSettings = true;
        SessionPilotsSayWhenToDescend = value;
        _isApplyingSessionSettings = false;
        return SendPilotsSayWhenToDescend(value);
    }

    private async Task SendPilotsSayWhenToDescend(bool value)
    {
        PilotsSayWhenToDescendSending?.Invoke(value);
        try
        {
            await _connection.SetPilotsSayWhenToDescendAsync(value);
        }
        catch (Exception ex)
        {
            _log.FailedToSetPilotsSayWhenToDescend(ex);
        }
    }
}

internal static partial class MainViewModelRpoPilotSettingsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to set whether pilots say when to descend")]
    internal static partial void FailedToSetPilotsSayWhenToDescend(this ILogger logger, Exception ex);
}
