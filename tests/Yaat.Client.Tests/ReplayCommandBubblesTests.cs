using Xunit;
using Yaat.Client.Models;

namespace Yaat.Client.Tests;

/// <summary>
/// The command bubbles the Timeline Bar's replay shows at each aircraft: one per command line revealed, its RPO or CRC prefix
/// from the line's initials, 4 s of playing time each, at most 3 per aircraft newest first, and none outside a replay with the
/// toggle on. Built over hand-made terminal lines.
/// </summary>
public class ReplayCommandBubblesTests
{
    private static readonly TimeSpan JustUnderLifetime = TimeSpan.FromSeconds(3.9);

    [Fact]
    public void Reveal_RpoInitials_GivesOneRpoBubbleWithTheCommandText()
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 10), 10);

        ReplayCommandBubble bubble = Assert.Single(bubbles.For("AAL123"));
        Assert.Equal(ReplayCommandSource.Rpo, bubble.Source);
        Assert.Equal("RPO", bubble.Prefix);
        Assert.Equal("FH 030", bubble.Text);
    }

    [Fact]
    public void Reveal_CrcInitials_GivesACrcBubble()
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Command("UAL456", "HO 2Y", "CRC", 10), 10);

        ReplayCommandBubble bubble = Assert.Single(bubbles.For("UAL456"));
        Assert.Equal(ReplayCommandSource.Crc, bubble.Source);
        Assert.Equal("CRC", bubble.Prefix);
    }

    [Fact]
    public void Reveal_ACrcTrackActionLine_GivesACrcBubbleWithTheCommandText()
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Command("UAL456", "HO 4U", "[CRC] 1M", 10), 10);

        ReplayCommandBubble bubble = Assert.Single(bubbles.For("UAL456"));
        Assert.Equal(ReplayCommandSource.Crc, bubble.Source);
        Assert.Equal("HO 4U", bubble.Text);
    }

    [Fact]
    public void Bubble_LastsFourSecondsOfPlayingTime()
    {
        ReplayCommandBubbles bubbles = Showing();
        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 10), 10);

        bubbles.Advance(JustUnderLifetime);
        Assert.Single(bubbles.For("AAL123"));

        bubbles.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Empty(bubbles.For("AAL123"));
        Assert.False(bubbles.HasAny);
    }

    [Fact]
    public void PausedTime_DoesNotCount()
    {
        ReplayCommandBubbles bubbles = Showing();
        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 10), 10);
        bubbles.Advance(TimeSpan.FromSeconds(3));

        bubbles.SetPlaying(false);
        bubbles.Advance(TimeSpan.FromSeconds(30));
        Assert.Single(bubbles.For("AAL123"));

        bubbles.SetPlaying(true);
        bubbles.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(bubbles.For("AAL123"));
    }

    [Fact]
    public void FourthCommandWithinTheLifetime_DropsTheOldest_NewestFirst()
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Command("SWA789", "DM 040", "LA", 9), 9);
        bubbles.Reveal(Command("SWA789", "SPD 180", "LA", 10), 10);
        bubbles.Reveal(Command("SWA789", "CVA 29R", "LA", 11), 11);
        bubbles.Reveal(Command("SWA789", "SQ 4512", "LA", 12), 12);

        Assert.Equal(["SQ 4512", "CVA 29R", "SPD 180"], bubbles.For("SWA789").Select(b => b.Text));
    }

    [Fact]
    public void TwoAircraft_AreIndependent()
    {
        ReplayCommandBubbles bubbles = Showing();
        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 10), 10);
        bubbles.Advance(TimeSpan.FromSeconds(2));
        bubbles.Reveal(Command("UAL456", "DM 040", "LA", 12), 12);
        bubbles.Reveal(Command("UAL456", "SPD 180", "LA", 12), 12);
        bubbles.Reveal(Command("UAL456", "SQ 4512", "LA", 12), 12);
        bubbles.Reveal(Command("UAL456", "CVA 29R", "LA", 12), 12);

        Assert.Single(bubbles.For("AAL123"));
        bubbles.Advance(TimeSpan.FromSeconds(2));

        Assert.Empty(bubbles.For("AAL123"));
        Assert.Equal(3, bubbles.For("UAL456").Count);
    }

    [Fact]
    public void Clear_OnASeekOrRewind_RemovesEveryBubble()
    {
        ReplayCommandBubbles bubbles = Showing();
        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 10), 10);
        bubbles.Reveal(Command("UAL456", "DM 040", "LA", 10), 10);

        bubbles.Clear();

        Assert.Empty(bubbles.For("AAL123"));
        Assert.Empty(bubbles.For("UAL456"));
        Assert.False(bubbles.HasAny);
    }

    [Fact]
    public void Reveal_InNormalPlayback_GivesABubbleHoweverFarBehindThePosition()
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 4), 20);

        Assert.Single(bubbles.For("AAL123"));
    }

    [Theory]
    [InlineData(15.9, false)]
    [InlineData(16.0, true)]
    [InlineData(20.0, true)]
    public void Reveal_AtAJump_GivesNoneMoreThanFourSecondsBehindThePosition(double elapsed, bool expected)
    {
        ReplayCommandBubbles bubbles = Showing();
        bubbles.Clear();

        bubbles.Reveal(Command("AAL123", "FH 030", "LA", elapsed), 20);

        Assert.Equal(expected, bubbles.HasAny);
    }

    [Fact]
    public void EndJump_ReturnsToNormalPlayback()
    {
        ReplayCommandBubbles bubbles = Showing();
        bubbles.Clear();
        bubbles.EndJump();

        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 4), 20);

        Assert.Single(bubbles.For("AAL123"));
    }

    [Fact]
    public void GateOffThenOn_IsNotAJump()
    {
        ReplayCommandBubbles bubbles = Showing();
        bubbles.SetGate(false, true);
        bubbles.SetGate(true, true);

        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 4), 20);

        Assert.Single(bubbles.For("AAL123"));
    }

    [Theory]
    [InlineData("CRC", ReplayCommandSource.Crc)]
    [InlineData("[CRC] 2A", ReplayCommandSource.Crc)]
    [InlineData("[SCOPE] 2A", ReplayCommandSource.Crc)]
    [InlineData("LA", ReplayCommandSource.Rpo)]
    [InlineData("CRCX", ReplayCommandSource.Rpo)]
    public void Reveal_TakesItsSourceFromTheInitials(string initials, ReplayCommandSource expected)
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Command("AAL123", "HO 2Y", initials, 10), 10);

        Assert.Equal(expected, Assert.Single(bubbles.For("AAL123")).Source);
    }

    [Fact]
    public void Reveal_WithNoInitials_GivesNone()
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Command("AAL123", "HO 2Y", "", 10), 10);

        Assert.False(bubbles.HasAny);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Reveal_WithNoCallsign_GivesNone(string callsign)
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Command(callsign, "PAUSE", "LA", 10), 10);

        Assert.False(bubbles.HasAny);
    }

    [Fact]
    public void Reveal_OfALineThatIsNotACommand_GivesNone()
    {
        ReplayCommandBubbles bubbles = Showing();

        bubbles.Reveal(Line(TerminalEntryKind.Response, "AAL123", "Fly heading 030", "LA", 10), 10);

        Assert.False(bubbles.HasAny);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Reveal_WithTheToggleOffOrOutsideReplay_GivesNone(bool isReplaying, bool isEnabled)
    {
        var bubbles = new ReplayCommandBubbles();
        bubbles.SetGate(isReplaying, isEnabled);
        bubbles.SetPlaying(true);

        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 10), 10);

        Assert.False(bubbles.HasAny);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void GateTurningOff_ClearsTheBubbles(bool isReplaying, bool isEnabled)
    {
        ReplayCommandBubbles bubbles = Showing();
        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 10), 10);

        bubbles.SetGate(isReplaying, isEnabled);

        Assert.False(bubbles.HasAny);
    }

    [Fact]
    public void Changed_IsRaised_WhenABubbleComesAndGoes()
    {
        ReplayCommandBubbles bubbles = Showing();
        int changes = 0;
        bubbles.Changed += () => changes++;

        bubbles.Reveal(Command("AAL123", "FH 030", "LA", 10), 10);
        bubbles.Advance(TimeSpan.FromSeconds(4));

        Assert.Equal(2, changes);
    }

    private static ReplayCommandBubbles Showing()
    {
        var bubbles = new ReplayCommandBubbles();
        bubbles.SetGate(true, true);
        bubbles.SetPlaying(true);
        return bubbles;
    }

    private static TerminalEntry Command(string callsign, string text, string initials, double elapsed) =>
        Line(TerminalEntryKind.Command, callsign, text, initials, elapsed);

    private static TerminalEntry Line(TerminalEntryKind kind, string callsign, string text, string initials, double elapsed) =>
        new()
        {
            Timestamp = DateTime.UnixEpoch,
            ElapsedSeconds = elapsed,
            Initials = initials,
            Kind = kind,
            Callsign = callsign,
            Message = text,
            PilotKind = null,
            Voiced = false,
            IsHistory = true,
        };
}
