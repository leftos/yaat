using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;

namespace Yaat.Client.ViewModels;

/// <summary>
/// An armed behind: <paramref name="Callsign"/>, the aircraft instructed, waits where it stands behind
/// <paramref name="Traffic"/> once the Ground view's next point menu gives it a taxi.
/// </summary>
public sealed record BehindArming(string Callsign, string Traffic);

public partial class GroundViewModel
{
    /// <summary>
    /// The armed behind the For section's "Behind {traffic}, then taxi…" set (<see cref="IMenuHost.ArmBehind"/>); null when
    /// none. Every Ground view showing this view model shows its banner and rings the traffic. Esc in such a view, the
    /// selection moving off the aircraft, either aircraft leaving the world, one command sent from the armed point menu or a
    /// drawn route, and arming again each end or replace it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBehindArmed))]
    [NotifyPropertyChangedFor(nameof(BehindBanner))]
    [NotifyPropertyChangedFor(nameof(ShownScopePreview))]
    private BehindArming? _armedBehind;

    /// <summary>Whether a behind is armed (<see cref="ArmedBehind"/>).</summary>
    public bool IsBehindArmed => ArmedBehind is not null;

    /// <summary>
    /// The Ground view's banner while a behind is armed: <c>{selected} behind {traffic}: right-click a destination · Esc cancels</c>.
    /// </summary>
    public string? BehindBanner =>
        (ArmedBehind is { } armed) ? $"{armed.Callsign} behind {armed.Traffic}: right-click a destination · Esc cancels" : null;

    /// <summary>
    /// What the canvas marks: the scope preview a pointed menu row shows (<see cref="ScopePreview"/>), else the armed traffic
    /// ringed, else nothing.
    /// </summary>
    public ScopePreview? ShownScopePreview =>
        ScopePreview ?? ((ArmedBehind is { } armed) ? new ScopePreview(armed.Traffic, null, null, null, null, null) : null);

    /// <summary>Arms <paramref name="callsign"/> behind <paramref name="traffic"/>, replacing any behind armed before.</summary>
    public void ArmBehind(string callsign, string traffic) => ArmedBehind = new BehindArming(callsign, traffic);

    /// <summary>Ends the armed behind; false when none was armed.</summary>
    public bool CancelBehind()
    {
        if (ArmedBehind is null)
        {
            return false;
        }

        ArmedBehind = null;
        return true;
    }

    /// <summary>Ends the armed behind when <paramref name="callsign"/>, which has left the aircraft list, is either of its aircraft.</summary>
    internal void CancelBehindFor(string callsign)
    {
        if ((ArmedBehind is { } armed) && (SameCallsign(armed.Callsign, callsign) || SameCallsign(armed.Traffic, callsign)))
        {
            ArmedBehind = null;
        }
    }

    /// <summary>The traffic <paramref name="callsign"/> is armed behind; null when it is not the armed aircraft.</summary>
    public string? BehindTrafficFor(string callsign) => ((ArmedBehind is { } armed) && SameCallsign(armed.Callsign, callsign)) ? armed.Traffic : null;

    /// <summary>
    /// <paramref name="command"/> for <paramref name="callsign"/> as the armed behind sends it
    /// (<see cref="MenuCatalog.BehindCommand"/>); as it is when the aircraft is not armed.
    /// </summary>
    public string WithBehind(string callsign, string command) =>
        (BehindTrafficFor(callsign) is { } traffic) ? MenuCatalog.BehindCommand(traffic, command) : command;

    /// <summary><paramref name="command"/> as <see cref="WithBehind"/> makes it, ending the arming when the aircraft was armed.</summary>
    public string TakeBehind(string callsign, string command)
    {
        string sent = WithBehind(callsign, command);
        if (BehindTrafficFor(callsign) is not null)
        {
            ArmedBehind = null;
        }

        return sent;
    }

    /// <summary>Sends a drawn taxi route's <paramref name="command"/>, waiting for the armed traffic when the aircraft is armed.</summary>
    public Task SendDrawnRouteAsync(string callsign, string initials, string command) =>
        SendRawCommandAsync(callsign, initials, TakeBehind(callsign, command));

    /// <summary>Ends the armed behind once the selection is no longer its aircraft.</summary>
    private void CancelBehindUnlessSelected(AircraftModel? selected)
    {
        if ((ArmedBehind is { } armed) && !SameCallsign(selected?.Callsign, armed.Callsign))
        {
            ArmedBehind = null;
        }
    }

    private static bool SameCallsign(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
