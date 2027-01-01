using Microsoft.AspNetCore.SignalR.Client;

namespace Yaat.Client.Services;

/// <summary>The hub calls that set the room's RPO-mode pilot settings.</summary>
public sealed partial class ServerConnection
{
    public async Task SetRpoShowPilotSpeechAsync(bool enabled)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetRpoShowPilotSpeech", enabled);
    }

    public async Task SetPilotsSayWhenToDescendAsync(bool enabled)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetPilotsSayWhenToDescend", enabled);
    }
}
