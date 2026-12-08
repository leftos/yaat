using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.ViewModels;

public partial class MainViewModel
{
    /// <summary>
    /// Client mirror of the room's active conflict-alert pairs, STARS and ERAM, each with its kind, suppressed and
    /// acknowledged state, intruder and owner facilities (<see cref="ServerConnection.ConflictAlertsChanged"/> and the
    /// <c>RoomStateDto.ConflictAlerts</c> join seed). Server-authoritative and replaced wholesale on every broadcast.
    /// </summary>
    private List<ConflictAlertDto> _conflictAlerts = [];

    /// <summary>A snapshot of the room's conflict-alert pairs, STARS and ERAM, in broadcast order.</summary>
    public IReadOnlyList<ConflictAlertDto> ConflictAlerts => [.. _conflictAlerts];

    /// <summary>
    /// The ERAM pairs of <see cref="ConflictAlerts"/>, replaced with it: the Scope reads them each frame and applies its
    /// viewer's facility gate (<c>ScopeEramConflictGate</c>).
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<ConflictAlertDto> _eramConflictAlerts = [];

    /// <summary>
    /// The STARS pairs of <see cref="ConflictAlerts"/>, replaced with it: the Scope reads them each frame and draws the pairs its
    /// viewer's facility is shown (<c>ScopeStarsConflictGate</c>).
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<ConflictAlertDto> _starsConflictAlerts = [];

    /// <summary>Raised on the UI thread after <see cref="ApplyConflictAlerts"/> replaces the pairs.</summary>
    public event Action? ConflictAlertsApplied;

    private void OnConflictAlertsChanged(ConflictAlertsChangedDto dto) => Dispatcher.UIThread.Post(() => ApplyConflictAlerts(dto.Conflicts));

    /// <summary>
    /// Replace the conflict set from a server broadcast or the join-time room-state seed, then project
    /// its STARS pairs onto <see cref="Models.AircraftModel.ConflictPeerCallsign"/> for every aircraft, whoever views them (the
    /// automation readers rely on that). The Scope does not read that field: it draws from <see cref="StarsConflictAlerts"/> and
    /// <see cref="EramConflictAlerts"/> through its viewer's facility gates.
    /// <para>
    /// Every aircraft is visited, not just the conflicting ones: a cleared conflict has to blank the
    /// field on aircraft that are no longer in the list.
    /// </para>
    /// </summary>
    public void ApplyConflictAlerts(List<ConflictAlertDto>? conflicts)
    {
        List<ConflictAlertDto> pairs = conflicts ?? [];
        foreach (AircraftModel ac in Aircraft)
        {
            ProjectStarsPair(ac, ScopeStarsConflictGate.PairFor(ac.Callsign, pairs));
        }

        ReplaceConflictAlerts(pairs);
    }

    /// <summary>
    /// Writes <paramref name="pair"/> onto <paramref name="ac"/>, one of its members: the other member as the peer; a null pair
    /// clears it.
    /// </summary>
    private static void ProjectStarsPair(AircraftModel ac, ConflictAlertDto? pair) =>
        ac.ConflictPeerCallsign = (pair is null) ? null : ScopeStarsConflictGate.PeerOf(pair, ac.Callsign);

    /// <summary>
    /// The one writer of <see cref="_conflictAlerts"/>: replaces the pairs and raises <see cref="ConflictAlertsApplied"/>, so
    /// every listener (the Scope's LA/CA/MCI list) follows a broadcast and a scenario clear alike.
    /// </summary>
    private void ReplaceConflictAlerts(List<ConflictAlertDto> pairs)
    {
        _conflictAlerts = pairs;
        EramConflictAlerts = [.. pairs.Where(c => c.Kind == ConflictAlertKind.Eram)];
        StarsConflictAlerts = [.. pairs.Where(c => c.Kind == ConflictAlertKind.Stars)];
        ConflictAlertsApplied?.Invoke();
    }

    /// <summary>
    /// Re-applies the current conflict set to a single aircraft. Called when an aircraft is first added
    /// to <see cref="Aircraft"/>, since a conflict broadcast that arrived before the aircraft existed
    /// would otherwise never reach it.
    /// </summary>
    private void SeedConflictPeer(Models.AircraftModel ac)
    {
        if (ScopeStarsConflictGate.PairFor(ac.Callsign, _conflictAlerts) is { } pair)
        {
            ProjectStarsPair(ac, pair);
        }
    }
}
