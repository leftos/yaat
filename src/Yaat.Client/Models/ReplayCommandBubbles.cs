namespace Yaat.Client.Models;

/// <summary>Who issued a replayed command: the RPO (instructor) or the student's scope (CRC).</summary>
public enum ReplayCommandSource
{
    Rpo,
    Crc,
}

/// <summary>One command bubble: who issued the command and its text as the terminal shows it.</summary>
/// <param name="Source">Whether the RPO or the student's scope (CRC) issued the command.</param>
/// <param name="Text">The command text, as the terminal line shows it.</param>
public sealed record ReplayCommandBubble(ReplayCommandSource Source, string Text)
{
    /// <summary>The dim prefix the bubble shows before the text: "CRC" or "RPO".</summary>
    public string Prefix => Source == ReplayCommandSource.Crc ? "CRC" : "RPO";
}

/// <summary>
/// The command bubbles the Timeline Bar's replay shows at each aircraft. A command line revealed while the replay plays with the
/// toggle on gets a bubble at its aircraft for <see cref="Lifetime"/> of playing time (a pause freezes it), at any replay rate;
/// an aircraft keeps at most <see cref="MaxPerAircraft"/>, newest first. A jump (a seek, a rewind, any backward move) is a
/// <see cref="Clear"/>: the reveal at the jump's position bubbles only lines no more than <see cref="Lifetime"/> of scenario
/// time behind it, until the owner calls <see cref="EndJump"/>. Turning the gate off removes them without making a jump.
/// </summary>
public sealed class ReplayCommandBubbles
{
    /// <summary>How long a bubble stays up, in playing time; also how far behind the position a revealed line may be.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(4);

    /// <summary>How many bubbles one aircraft stacks before the oldest goes.</summary>
    public const int MaxPerAircraft = 3;

    /// <summary>The initials a command line carries when the student's scope (CRC) issued it.</summary>
    public const string CrcInitials = "CRC";

    /// <summary>The echo source a CRC flight-plan entry or track action writes before the position's code.</summary>
    public const string CrcEchoSource = "[CRC]";

    /// <summary>The echo source a YAAT Scope flight-plan entry or track action writes before the position's code.</summary>
    public const string ScopeEchoSource = "[SCOPE]";

    private readonly Dictionary<string, List<Slot>> _byCallsign = new(StringComparer.Ordinal);
    private bool _isReplaying;
    private bool _isEnabled;
    private bool _jumpPending;
    private bool _jumpEnded;

    /// <summary>Raised when a bubble appears or goes, so the views repaint.</summary>
    public event Action? Changed;

    /// <summary>Whether bubbles show at all: a replay is running and the Timeline Bar's toggle is on.</summary>
    public bool IsShowing => _isReplaying && _isEnabled;

    /// <summary>Whether the replay plays, so bubbles age; false while it is paused.</summary>
    public bool IsPlaying { get; private set; }

    /// <summary>Whether any aircraft has a bubble.</summary>
    public bool HasAny => _byCallsign.Count > 0;

    /// <summary>Sets whether a replay runs and whether the toggle is on; bubbles show only while both hold, and go when either stops.</summary>
    public void SetGate(bool isReplaying, bool isEnabled)
    {
        _isReplaying = isReplaying;
        _isEnabled = isEnabled;
        if (!IsShowing)
        {
            RemoveAll();
        }
    }

    /// <summary>Sets whether the replay plays; a paused replay's bubbles keep their remaining time.</summary>
    public void SetPlaying(bool isPlaying) => IsPlaying = isPlaying;

    /// <summary>
    /// Gives <paramref name="entry"/> a bubble at its aircraft when bubbles show and it is a command line with a callsign and
    /// initials; at a jump, only when it is no more than <see cref="Lifetime"/> of scenario time behind
    /// <paramref name="positionSeconds"/>.
    /// </summary>
    public void Reveal(TerminalEntry entry, double positionSeconds)
    {
        if (!Qualifies(entry, positionSeconds) || (SourceOf(entry.Initials) is not { } source))
        {
            return;
        }

        if (!_byCallsign.TryGetValue(entry.Callsign, out List<Slot>? slots))
        {
            slots = [];
            _byCallsign[entry.Callsign] = slots;
        }

        slots.Insert(0, new Slot(new ReplayCommandBubble(source, entry.Message)));
        if (slots.Count > MaxPerAircraft)
        {
            slots.RemoveAt(slots.Count - 1);
        }

        Changed?.Invoke();
    }

    /// <summary>Ages every bubble by <paramref name="elapsed"/> while the replay plays, dropping those past <see cref="Lifetime"/>.</summary>
    public void Advance(TimeSpan elapsed)
    {
        if (!IsPlaying || (_byCallsign.Count == 0))
        {
            return;
        }

        bool removed = false;
        foreach (string callsign in _byCallsign.Keys.ToList())
        {
            List<Slot> slots = _byCallsign[callsign];
            foreach (Slot slot in slots)
            {
                slot.Age += elapsed;
            }

            removed |= slots.RemoveAll(slot => slot.Age >= Lifetime) > 0;
            if (slots.Count == 0)
            {
                _byCallsign.Remove(callsign);
            }
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// A jump (a seek, a rewind, a backward move): removes every bubble, and the reveal at the jump's position bubbles only the
    /// last <see cref="Lifetime"/> of scenario time until <see cref="EndJump"/>.
    /// </summary>
    public void Clear()
    {
        _jumpPending = true;
        RemoveAll();
    }

    /// <summary>
    /// Another member's rewind or restart, which reaches this client in two parts, its position and its aircraft, in either
    /// order: removes every bubble, and arms the jump only when the position has not already moved as that jump (the last
    /// move ended a jump with no normal step since), so the next normal playback step is never limited.
    /// </summary>
    public void ClearAtRemoteJump()
    {
        if (!_jumpEnded)
        {
            _jumpPending = true;
        }

        RemoveAll();
    }

    /// <summary>The replay position has settled after a move: reveals are normal playback again.</summary>
    public void EndJump()
    {
        _jumpEnded = _jumpPending;
        _jumpPending = false;
    }

    private void RemoveAll()
    {
        if (_byCallsign.Count == 0)
        {
            return;
        }

        _byCallsign.Clear();
        Changed?.Invoke();
    }

    /// <summary>The bubbles <paramref name="callsign"/> shows, newest first; empty when it has none.</summary>
    public IReadOnlyList<ReplayCommandBubble> For(string callsign) =>
        _byCallsign.TryGetValue(callsign, out List<Slot>? slots) ? [.. slots.Select(slot => slot.Bubble)] : [];

    /// <summary>
    /// The source a command line's initials name: <see cref="CrcInitials"/>, or a <c>[CRC]</c> or <c>[SCOPE]</c> echo source
    /// (a flight-plan entry's or track action's "{echoSource} {tcp}"), is the student's scope; any other non-blank initials are the RPO; blank
    /// initials name no source.
    /// </summary>
    public static ReplayCommandSource? SourceOf(string initials)
    {
        if (string.IsNullOrWhiteSpace(initials))
        {
            return null;
        }

        bool isCrc =
            string.Equals(initials, CrcInitials, StringComparison.Ordinal)
            || initials.StartsWith(CrcEchoSource, StringComparison.Ordinal)
            || initials.StartsWith(ScopeEchoSource, StringComparison.Ordinal);
        return isCrc ? ReplayCommandSource.Crc : ReplayCommandSource.Rpo;
    }

    private bool Qualifies(TerminalEntry entry, double positionSeconds)
    {
        if (!IsShowing || (entry.Kind != TerminalEntryKind.Command) || string.IsNullOrWhiteSpace(entry.Callsign))
        {
            return false;
        }

        return !_jumpPending || ((entry.ElapsedSeconds is { } elapsed) && ((positionSeconds - elapsed) <= Lifetime.TotalSeconds));
    }

    private sealed class Slot(ReplayCommandBubble bubble)
    {
        public ReplayCommandBubble Bubble { get; } = bubble;

        public TimeSpan Age { get; set; }
    }
}
